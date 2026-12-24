using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using AmongUs.GameOptions;

namespace MoreRolesPlus.Roles;

// 時戻しで役職ごと戻す時に、役職の欄をそのまま残す印。
// 付けなくても残る物: Tracked・値だけの一覧 (HashSet<byte> など)。それ以外は付いた時の初めの値へ戻る
// (画面の状態や作った物への参照は、外れた時に片付いているので残さない)
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class CarryAttribute : Attribute { }

// 試合の途中で替わった役職 (サイドキックにされた・ジャッカルに上がったなど) を、時戻しで前の役職へ戻すための控え。
// 外した役職の実体を取っておいて同じ物を付け直す。塗った相手や相方のような中身も、先に積んだ取り消し (Rewind.Undo) が指す先も変わらない。
// どこまで戻すかは通し番号で決める: 付け替えは全員に同じ順で届くので番号が揃い、ホストが戻し先の番号を合図に入れて配る
// (端末ごとの時刻で決めると、境目で役職が食い違う)
internal static class RoleRewind
{
    private const long KeepMs = 26000; // RewindJournal と同じ

    internal sealed class Change
    {
        public int Seq;
        public long Ms;
        public byte Pid;
        public RoleBase Role;            // 替わる前の役職 (無ければ null)
        public List<AddonBase> Addons;   // 替わる前のアドオン
        public RoleBase[] Roles;         // 替わる前の全員の並び (能力の控えは並びの順に入っている)
        public AddonBase[] AllAddons;
        public RoleTypes? Base;          // 替わる前の本編の役職 (替わらなかった時は null)
        public int Abilities;            // 替わる前の役職の能力の数 (アドオンが後から足した分を外す)
    }

    private static readonly List<Change> Log = new();

    // 付け替えの通し番号 (全員の端末で同じ)
    internal static int Seq { get; private set; }

    // 役職を付け直している最中か。付いた直後に 1 回だけする事 (相方を作る・皿を並べる・タスクを配る) はこの間しない
    internal static bool Restoring { get; private set; }

    internal static int Reverted; // 確認用
    internal static int Count => Log.Count;

    internal static void Clear() => Log.Clear();

    internal static void Reset()
    {
        Log.Clear();
        Seq = 0;
    }

    // 付け替えの知らせを受けた (全員の端末で・相手の体がまだ無くても番号は進める)
    internal static void Note(byte pid, RoleTypes? was)
    {
        Seq++;
        if (!TimeRewind.On) return;
        long now = Environment.TickCount64;
        Log.RemoveAll(c => now - c.Ms > KeepMs);
        Log.Add(new Change
        {
            Seq = Seq, Ms = now, Pid = pid, Role = RoleState.Of(pid), Addons = new List<AddonBase>(RoleState.AddonsOf(pid)),
            Roles = System.Linq.Enumerable.ToArray(RoleState.All), AllAddons = System.Linq.Enumerable.ToArray(RoleState.AllAddons), Base = was,
            Abilities = RoleState.Of(pid)?.Abilities.Count ?? 0,
        });
    }

    // 逆再生が世界の時刻 worldMs まで来た: それより後の付け替えを、同じ頃の取り消し (Rewind.Undo) と起きた順の逆に混ぜて戻す
    // (役職の取り消しは、その役職が付いている時に当たる)。番号 seq 以前の付け替えには触らない
    internal static void PlayTo(long worldMs, int seq)
    {
        while (Log.Count > 0 && Log[Log.Count - 1] is var c && c.Seq > seq && c.Ms > worldMs)
        {
            RewindJournal.UndoAfter(c.Ms - 1);
            RevertTo(c.Seq - 1);
        }
    }

    // 番号 seq より後の付け替えを新しい順に戻す
    internal static void RevertTo(int seq)
    {
        while (Log.Count > 0 && Log[Log.Count - 1].Seq > seq)
        {
            var c = Log[Log.Count - 1];
            Log.RemoveAt(Log.Count - 1);
            Restoring = true;
            try { RoleState.Revert(c); }
            catch (Exception e) { Plugin.Logger.LogError($"role rewind {c.Pid}: {e}"); }
            finally { Restoring = false; }
            Reverted++;
        }
        if (Seq > seq) Seq = seq;
    }
}

// 役職の実体を付け直すための欄の扱い (型ごとに 1 回だけ調べる)
internal static class RoleFields
{
    private sealed class Plan
    {
        public FieldInfo[] Reset; // 初めの値へ戻す
        public FieldInfo[] Lists; // 入れ物はそのまま・中身を控えて入れ直す
        public FieldInfo[] Values; // 値を控えて書き戻す
    }

    private static readonly Dictionary<Type, Plan> ByType = new();

    private static Plan Of(Type type)
    {
        if (ByType.TryGetValue(type, out var plan)) return plan;
        List<FieldInfo> reset = new(), lists = new(), values = new();
        for (var t = type; t != null && t != typeof(RoleBase) && t != typeof(AddonBase) && t != typeof(Assignable); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (typeof(ITracked).IsAssignableFrom(f.FieldType)) continue;
                bool carry = Carried(t, f);
                if (IsList(f.FieldType) && (carry || Plain(f.FieldType))) lists.Add(f);
                else if (carry) values.Add(f);
                else reset.Add(f);
            }
        return ByType[type] = new Plan { Reset = reset.ToArray(), Lists = lists.ToArray(), Values = values.ToArray() };
    }

    private static bool Carried(Type t, FieldInfo f)
    {
        if (f.GetCustomAttribute<CarryAttribute>() != null) return true;
        // 自動プロパティの裏の欄は <名前>k__BackingField
        if (f.Name.Length < 2 || f.Name[0] != '<') return false;
        var p = t.GetProperty(f.Name.Substring(1, f.Name.IndexOf('>') - 1), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return p?.GetCustomAttribute<CarryAttribute>() != null;
    }

    private static bool IsList(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() is var g
        && (g == typeof(List<>) || g == typeof(HashSet<>) || g == typeof(Dictionary<,>) || g == typeof(Queue<>));

    private static bool Plain(Type list)
    {
        foreach (var a in list.GetGenericArguments()) if (!PlainValue(a)) return false;
        return true;
    }

    // 作った物への参照を含まない値か
    private static bool PlainValue(Type t)
    {
        if (t == typeof(string) || t.IsPrimitive || t.IsEnum) return true;
        if (!t.IsValueType) return false;
        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) if (!PlainValue(f.FieldType)) return false;
        return true;
    }

    // 外す前に中身を控える。戻り値を Refill へ渡すと、片付けで空にされた一覧と消された値が元に戻る
    internal static object[] Keep(Assignable a)
    {
        var plan = Of(a.GetType());
        var tracked = a.TrackedValues;
        var kept = new object[plan.Lists.Length + plan.Values.Length + tracked.Length];
        int k = 0;
        foreach (var f in plan.Lists)
        {
            var items = new List<object>();
            if (f.GetValue(a) is IEnumerable e) foreach (var x in e) items.Add(x);
            kept[k++] = items;
        }
        foreach (var f in plan.Values) kept[k++] = f.GetValue(a);
        foreach (var v in tracked) kept[k++] = v.Save();
        return kept;
    }

    internal static void Refill(Assignable a, object[] kept)
    {
        var plan = Of(a.GetType());
        int k = 0;
        foreach (var f in plan.Lists) Fill(f.GetValue(a), (List<object>)kept[k++]);
        foreach (var f in plan.Values) f.SetValue(a, kept[k++]);
        foreach (var v in a.TrackedValues) v.Load((long)kept[k++]);
    }

    private static void Fill(object list, List<object> items)
    {
        if (list == null) return;
        if (list is IDictionary d)
        {
            d.Clear();
            foreach (var x in items)
            {
                var t = x.GetType();
                d[t.GetProperty("Key").GetValue(x)] = t.GetProperty("Value").GetValue(x);
            }
            return;
        }
        if (list is IList l)
        {
            l.Clear();
            foreach (var x in items) l.Add(x);
            return;
        }
        var type = list.GetType();
        type.GetMethod("Clear").Invoke(list, null);
        var add = type.GetMethod("Add") ?? type.GetMethod("Enqueue");
        foreach (var x in items) add.Invoke(list, new[] { x });
    }

    // 残さない欄を、新しい実体の初めの値へ戻す
    internal static void ResetRest(Assignable a)
    {
        var fresh = Activator.CreateInstance(a.GetType());
        foreach (var f in Of(a.GetType()).Reset) f.SetValue(a, f.GetValue(fresh));
    }
}
