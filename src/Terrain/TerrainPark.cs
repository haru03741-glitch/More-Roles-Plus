using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Terrain;

// 試合の途中で船を替える間 (ShipSwap)、元の船の地形をまるごと預けて、戻した時にそのまま書き戻す。
// 地形の各部品は「今の船」が替わると static の中身を捨てて作り直し、前の物を Destroy する。替えた船の地形は今まで通り作らせ、
// 元の船の分は次のように守る:
// - 預ける (替える前): 地形の型の static を全部控える。配列は中身の写し・一覧/辞書は要素の写し・
//   この mod の型の入れ物は中の欄の写し・それ以外は参照。
//   控えから辿れる Unity の物 (絵・テクスチャ・GameObject) を覚え、替えている間はそれらの Destroy と RenderTexture.Release を止める。
//   親の無い GameObject (船の子でない水のタイルなど) は替えている間だけ隠す (元の船の子は船ごと隠れている)。
// - 戻す (元の船へ戻した時): 替えた船の分の親の無い GameObject と大きなテクスチャを消し、控えを書き戻し、地形の世代を預けた時の番号へ戻す。
//   配列と一覧は元の入れ物を使い続け、中身だけ戻す (水の計算の糸や C++ の部品が同じ配列を読む)。
// 水・火・減圧・物の計算は預けた刻みから続きを回し、今の刻みまで追いつく (どの端末も同じ道筋の上の点から始めるので結果は揃う)。
// 人の状態 (息・踏ん張り・つかまり・濡れ) と時計は船によらないので預けない。
internal static class TerrainPark
{
    private static readonly HashSet<string> Keep = new()
    {
        nameof(TerrainPark), nameof(GameClock), nameof(AirGauge), nameof(CrewBrace), nameof(CrewGrip), nameof(SmokeBodies),
        nameof(WaterWade), nameof(TerrainPermit), nameof(ShadowView), nameof(CliffDrops), nameof(PitDrops),
    };

    // 地形の名前空間の外で、船ごとの地形の状態を持つ型
    private static readonly HashSet<Type> Also = new() { typeof(Roles.TerrainDeath) };
    // 預けない欄 (人の状態: 替えている間に起きたことを戻した後も持ち越す)
    private static readonly HashSet<string> KeepFields = new()
    {
        "TerrainDeath.Doomed", "TerrainDeath.LocalDoom", "TerrainDeath.LocalDodge",
    };

    private sealed class Slot
    {
        public FieldInfo Field;
        public object Ref;   // 預けた時の値 (入れ物はその物)
        public object Copy;  // 配列・一覧の中身の写し (それ以外は null)
    }

    private static List<FieldInfo> _fields;
    private static readonly List<Slot> Slots = new();
    private static readonly HashSet<IntPtr> Parked = new();
    private static readonly List<GameObject> Hidden = new();
    private static readonly HashSet<object> Seen = new(ReferenceEqualityComparer.Instance);
    private static readonly List<Object> Found = new();
    private static int _homeGen;
    private static readonly List<MethodBase> Patched = new();

    // 預けている (替えている間)
    internal static bool Active { get; private set; }
    // 預けたが、替える船がまだ届いていない (客)。この間に元の船の計算を進めると、控えに入らない値 (噴き出し口の乱数など) だけが
    // 先へ進み、戻した後の結果が端末ごとにずれるので、刻みを止める (戻した時に今の刻みまで追いつく)
    internal static bool Waiting => Active && GameClock.TerrainGen == _homeGen;
    internal static string LastNote = "-";

    // ---- 預ける ----

    // 替える直前 (全員の端末で・home がまだ今の船の時)
    internal static void Park(ShipStatus home)
    {
        if (Active) return;
        GameClock.Tick();
        if (!home || ShipStatus.Instance != home)
        {
            LastNote = "park: home is not the current ship";
            Plugin.Logger.LogWarning("[TerrainPark] " + LastNote);
            return;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // 途中まで進めた水の刻みと、その刻みの火を終わらせる (途中のまま預けない)
        TerrainStep.Settle();
        WaterSim.EnsureIdle();
        // 絵の仕事 (作業スレッドで描いてメインで転送する) を済ませてから預ける。仕事の入れ物は使い回しで、途中のまま預けると
        // 替えている間に替えた船の仕事で中身が書き換わり、戻した時に描きかけのタイルを指さなくなる
        try { WaterArt.Settle(); FoamArt.Settle(); WaterFall.Settle(); }
        catch (Exception e) { Plugin.Logger.LogWarning($"[TerrainPark] settle: {e.Message}"); }
        Patch();
        _homeGen = GameClock.TerrainGen;
        Slots.Clear();
        Parked.Clear();
        Seen.Clear();
        Found.Clear();
        foreach (var f in Fields())
        {
            object v;
            try { v = f.GetValue(null); }
            catch { continue; }
            var slot = new Slot { Field = f, Ref = v, Copy = CopyOf(v) };
            Slots.Add(slot);
            Walk(v, 0);
        }
        foreach (var o in Found) if (o) Parked.Add(o.Pointer);
        // 親の無い GameObject は船と一緒に隠れないので、替えている間だけ隠す
        Hidden.Clear();
        foreach (var o in Found)
        {
            var go = o ? o.TryCast<GameObject>() : null;
            if (!go || !go.activeSelf || go.transform.parent || Asset(go)) continue;
            // 音を鳴らす係と焼き込み用のカメラは船の物でなく、替えた船でも使う (隠すと、替えている間の効果音が全部鳴らない)
            if (go.GetComponent<AudioSource>() || go.GetComponent<Camera>()) continue;
            go.SetActive(false);
            Hidden.Add(go);
        }
        Seen.Clear();
        Found.Clear();
        Active = true;
        LastNote = $"parked step={WaterSim.Step} fields={Slots.Count} objects={Parked.Count} hidden={Hidden.Count} gen={_homeGen} ms={sw.Elapsed.TotalMilliseconds:0.0}";
        Plugin.Logger.LogInfo("[TerrainPark] " + LastNote);
    }

    // ---- 戻す ----

    // 元の船を今の船へ戻した後 (全員の端末で)
    internal static void Restore(ShipStatus home)
    {
        if (!Active) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        WaterSim.EnsureIdle();
        Active = false;
        // 替えた船の分: 親の無い GameObject と大きなテクスチャは船と一緒に消えないので消す
        Seen.Clear();
        Found.Clear();
        foreach (var f in Fields())
        {
            try { Walk(f.GetValue(null), 0); }
            catch { }
        }
        int dropped = 0;
        foreach (var o in Found)
        {
            if (!o || Parked.Contains(o.Pointer)) continue;
            var go = o.TryCast<GameObject>();
            if (go)
            {
                if (Asset(go) || go.transform.parent) continue; // 船の子は船と一緒に消える
                // 水や火の部品は人と死体も控えている。人は船の物でなく、死体は HomeThings が片付ける
                if (go.GetComponent<PlayerControl>() || go.GetComponent<DeadBody>()) continue;
                Object.Destroy(go);
                dropped++;
                continue;
            }
            var tex = o.TryCast<Texture>();
            if (tex && !Asset(tex) && tex.width * tex.height >= 256 * 256)
            {
                var rt = tex.TryCast<RenderTexture>();
                if (rt) rt.Release();
                Object.Destroy(tex);
                dropped++;
            }
        }
        Seen.Clear();
        Found.Clear();
        int bad = 0;
        foreach (var s in Slots)
        {
            try { Put(s); }
            catch (Exception e)
            {
                bad++;
                Plugin.Logger.LogWarning($"[TerrainPark] restore {s.Field.DeclaringType?.Name}.{s.Field.Name}: {e.Message}");
            }
        }
        foreach (var go in Hidden) if (go) go.SetActive(true);
        Hidden.Clear();
        // 続く音は替えている間に止まっている。「鳴っている」という控えだけが戻ると、鳴らし直されずに黙る
        DecompSound.Forget();
        FireFx.ForgetLoop();
        Slots.Clear();
        Parked.Clear();
        Unpatch();
        // 時戻し用の刻みの記録は捨てる (枠を使い回すので、中身が替えた船の記録で書き換わっている。戦いの前へは戻さない)
        WaterSim.RewindClear();
        FireSim.RewindClear();
        Decompression.RewindClear();
        PropSim.RewindClear();
        GameClock.RestoreTerrain(home, _homeGen);
        DamageMap.Rebind();
        FractureSites.Rebind();
        SeaGlow.Bind();
        LastNote = $"restored dropped={dropped} bad={bad} gen={_homeGen} ms={sw.Elapsed.TotalMilliseconds:0.0}";
        Plugin.Logger.LogInfo("[TerrainPark] " + LastNote);
    }

    // 読み込んだ素材 (水越しに見せる本編の体の絵・本編の矢印の原本など)。控えていても船の物ではないので、隠しも消しもしない。
    // 実行中に作った物は番号が負になる
    private static bool Asset(Object o) => o.GetInstanceID() > 0;

    // 替えたまま試合が終わった (元の船ごと消える): 控えを捨てる
    internal static void Drop()
    {
        if (!Active) return;
        Active = false;
        Slots.Clear();
        Parked.Clear();
        Hidden.Clear();
        Unpatch();
        LastNote = "dropped";
    }

    // ---- 型と値 ----

    private static List<FieldInfo> Fields()
    {
        if (_fields != null) return _fields;
        _fields = new List<FieldInfo>();
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var t in AccessTools.GetTypesFromAssembly(typeof(TerrainPark).Assembly))
        {
            if ((t.Namespace != typeof(TerrainPark).Namespace && !Also.Contains(t)) || t.ContainsGenericParameters) continue;
            var top = t;
            while (top.DeclaringType != null) top = top.DeclaringType;
            if (Keep.Contains(top.Name)) continue;
            foreach (var f in t.GetFields(flags))
            {
                if (f.IsLiteral || f.FieldType.IsPointer || f.IsDefined(typeof(ThreadStaticAttribute), false)) continue;
                if (KeepFields.Contains(top.Name + "." + f.Name)) continue;
                _fields.Add(f);
            }
        }
        return _fields;
    }

    private static bool IsCollection(object v) => v is IList || v is IDictionary || HasClear(v.GetType());

    private static bool HasClear(Type t) =>
        t.IsGenericType && t.Namespace == "System.Collections.Generic" && t.GetMethod("Clear", Type.EmptyTypes) != null;

    // 入れ物の中身の写し (入れ物以外は null)
    private static object CopyOf(object v)
    {
        if (v == null || v is string || v.GetType().IsValueType) return null;
        if (v is Array a) return a.Clone();
        if (v is Object) return null;
        if (v is IDictionary d)
        {
            var keys = new object[d.Count];
            var vals = new object[d.Count];
            int i = 0;
            foreach (DictionaryEntry e in d) { keys[i] = e.Key; vals[i] = e.Value; i++; }
            return (keys, vals);
        }
        if (v is IList l)
        {
            var items = new object[l.Count];
            l.CopyTo(items, 0);
            return items;
        }
        if (HasClear(v.GetType()) && v is IEnumerable en)
        {
            var items = new List<object>();
            foreach (var x in en) items.Add(x);
            return items.ToArray();
        }
        return IsOwn(v.GetType()) ? InnerOf(v) : null;
    }

    // この mod の型の入れ物 (家具の計算の進んだ刻みと動いている物の一覧など)。1 個を使い回すので、中の欄まで控えないと、
    // 戻した後に替えた船の分の刻みから続けてしまい、端末ごとに結果がずれる
    private static bool IsOwn(Type t) =>
        t.IsClass && t.Namespace == typeof(TerrainPark).Namespace && !typeof(Delegate).IsAssignableFrom(t);

    private sealed class Inner
    {
        public readonly List<(FieldInfo Field, object Ref, object Copy)> Fields = new();
    }

    private static Inner InnerOf(object v)
    {
        var inner = new Inner();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var f in v.GetType().GetFields(flags))
        {
            if (f.FieldType.IsPointer) continue;
            object x = f.GetValue(v);
            inner.Fields.Add((f, x, x == null || IsOwn(x.GetType()) ? null : CopyOf(x)));
        }
        return inner;
    }

    private static void Put(Slot s)
    {
        var f = s.Field;
        object v = s.Ref;
        if (!f.IsInitOnly) f.SetValue(null, v);
        Refill(v, s.Copy);
    }

    // 入れ物の中身を控えへ戻す
    private static void Refill(object v, object copy)
    {
        if (v == null || copy == null) return;
        if (copy is Inner inner)
        {
            foreach (var (f, x, c) in inner.Fields)
            {
                if (!f.IsInitOnly) f.SetValue(v, x);
                Refill(x, c);
            }
            return;
        }
        if (v is Array a)
        {
            var c = (Array)copy;
            if (a.Length == c.Length) Array.Copy(c, a, a.Length);
            return;
        }
        if (v is IDictionary d)
        {
            var (keys, vals) = ((object[], object[]))copy;
            d.Clear();
            for (int i = 0; i < keys.Length; i++) d[keys[i]] = vals[i];
            return;
        }
        if (v is IList l)
        {
            l.Clear();
            foreach (var x in (object[])copy) l.Add(x);
            return;
        }
        var t = v.GetType();
        t.GetMethod("Clear", Type.EmptyTypes)?.Invoke(v, null);
        var add = t.GetMethod("Add") ?? t.GetMethod("Enqueue") ?? t.GetMethod("Push");
        if (add == null) return;
        var items = (object[])copy;
        if (add.Name == "Push") Array.Reverse(items);
        var arg = new object[1];
        foreach (var x in items) { arg[0] = x; add.Invoke(v, arg); }
    }

    // その型の値の中に、辿る先 (参照) があり得るか。数だけの構造体は false
    private static readonly Dictionary<Type, bool> Holding = new();
    private static bool Holds(Type t)
    {
        if (t.IsPrimitive || t.IsEnum || t.IsPointer || t == typeof(string) || t == typeof(decimal)) return false;
        if (!t.IsValueType) return true;
        if (Holding.TryGetValue(t, out bool h)) return h;
        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            if (Holds(f.FieldType)) { h = true; break; }
        return Holding[t] = h;
    }

    // 値から辿れる Unity の物を集める (入れ物の中・この mod の型の中は 3 段まで)
    private static void Walk(object v, int depth)
    {
        if (v == null || depth > 3) return;
        if (v is Object uo)
        {
            Found.Add(uo);
            // 部品 (Transform・SpriteRenderer など) はその持ち主の GameObject ごと守る・消す
            var comp = uo.TryCast<Component>();
            if (comp) Found.Add(comp.gameObject);
            return;
        }
        var t = v.GetType();
        if (t.IsPrimitive || t.IsEnum || v is string || v is Delegate || v is Type) return;
        if (!t.IsValueType && !Seen.Add(v)) return;
        if (v is Array a)
        {
            var et = t.GetElementType();
            if (!Holds(et)) return;
            int n = Math.Min(a.Length, 1 << 16);
            for (int i = 0; i < n; i++) Walk(a.GetValue(i), depth + 1);
            return;
        }
        // 数だけの入れ物 (升の番号の一覧など) は 1 つずつ箱に入れて見ても何も出ない
        if (t.IsGenericType && !t.IsValueType && t.Namespace == "System.Collections.Generic")
        {
            bool any = false;
            foreach (var g in t.GetGenericArguments()) any |= Holds(g);
            if (!any) return;
        }
        if (v is IDictionary d)
        {
            foreach (DictionaryEntry e in d) { Walk(e.Key, depth + 1); Walk(e.Value, depth + 1); }
            return;
        }
        if (v is IEnumerable en && HasClear(t))
        {
            foreach (var x in en) Walk(x, depth + 1);
            return;
        }
        // この mod の型と値の組 (ValueTuple など) の中
        bool ours = t.Namespace != null && t.Namespace.StartsWith("MoreRolesPlus", StringComparison.Ordinal);
        if (!ours && !(t.IsValueType && t.IsGenericType)) return;
        foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var ft = f.FieldType;
            if (ft.IsPrimitive || ft.IsEnum || ft.IsPointer) continue;
            object x;
            try { x = f.GetValue(v); }
            catch { continue; }
            Walk(x, depth + 1);
        }
    }

    // ---- 替えている間は預けた物を壊させない ----

    // 預けている間だけ当てる (普段の Destroy に余計な道を通さない)
    // 儀式や乗り込みの間に、1 フレームに 1 つずつ先に当てておく (まとめて当てると 70ms ほど止まり、船の入れ替えに重なる)
    internal static void Warm()
    {
        foreach (var m in Targets()) Fx.Preload.Step(() => PatchOne(m));
        Fx.Preload.Step(() => Fields());
    }

    // 預けないまま終わった (儀式が破れたなど): 先に当てた分を外す
    internal static void Cool()
    {
        if (!Active && Patched.Count > 0) Unpatch();
    }

    private static List<MethodInfo> Targets()
    {
        var list = new List<MethodInfo>();
        foreach (var m in typeof(Object).GetMethods(BindingFlags.Static | BindingFlags.Public))
            if ((m.Name == nameof(Object.Destroy) || m.Name == nameof(Object.DestroyImmediate)) && m.GetParameters().Length >= 1
                && m.GetParameters()[0].ParameterType == typeof(Object)) list.Add(m);
        list.Add(AccessTools.Method(typeof(RenderTexture), nameof(RenderTexture.Release)));
        return list;
    }

    private static void PatchOne(MethodInfo m)
    {
        if (Patched.Contains(m)) return;
        string keep = m.DeclaringType == typeof(RenderTexture) ? nameof(KeepTexture) : nameof(KeepObject);
        Plugin.Harmony.Patch(m, prefix: new HarmonyMethod(typeof(TerrainPark), keep) { priority = Priority.First });
        Patched.Add(m);
    }

    private static void Patch()
    {
        foreach (var m in Targets()) PatchOne(m);
    }

    private static void Unpatch()
    {
        if (Patched.Count == 0) return;
        var h = Plugin.Harmony;
        foreach (var m in Patched)
        {
            // 自分の前置きだけを外す (同じ関数のほかのパッチは残す)
            var mine = AccessTools.Method(typeof(TerrainPark), m.DeclaringType == typeof(RenderTexture) ? nameof(KeepTexture) : nameof(KeepObject));
            try { h.Unpatch(m, mine); }
            catch (Exception e) { Plugin.Logger.LogWarning($"[TerrainPark] unpatch {m.Name}: {e.Message}"); }
        }
        Patched.Clear();
    }

    private static bool KeepObject([HarmonyArgument(0)] Object obj) =>
        !Active || ReferenceEquals(obj, null) || !Parked.Contains(obj.Pointer);

    private static bool KeepTexture(RenderTexture __instance) =>
        !Active || ReferenceEquals(__instance, null) || !Parked.Contains(__instance.Pointer);

    internal static string Describe() => $"active={Active} fields={_fields?.Count ?? 0} slots={Slots.Count} parked={Parked.Count} hidden={Hidden.Count} note={LastNote}";
}
