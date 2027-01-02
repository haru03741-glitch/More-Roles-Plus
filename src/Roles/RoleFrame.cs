using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 役職の OnFixedUpdate と NameMark を呼ぶ所。上書きした型だけを一覧に入れるので、書いていない役職の分は何も回らない
internal static class RoleFrame
{
    internal const string MarkName = "MrpNameMark";
    private const float MarkSeconds = 0.25f;
    private static int _markEvery; // MarkSeconds に当たる FixedUpdate の回数 (間隔は本編の設定で決まるので初めて要る時に測る)

    private struct Caps
    {
        public bool Frame, FrameLocal, FrameDriven, FrameHost, Mark, Public;
    }

    private static readonly Dictionary<Type, Caps> ByType = new();
    private static readonly List<Assignable> Frame = new();
    private static readonly List<bool> FrameHost = new();
    private static readonly List<bool> FrameBot = new(); // [DrivenOnly] で自分の役職でない物 (この端末が動かすボットの時だけ呼ぶ)
    private static readonly List<Assignable> Marks = new();
    private static readonly List<Assignable> Publics = new(); // 全員の画面で名前に印が付く役職とアドオン (MarkSeenBy)
    // 役職の持ち主でない人の画面にも出す印 (スカーレットに誑かされた人が自分の名前に見る ♡ など)。寿命が切れると外れる
    private static readonly List<(Lifespan life, Func<PlayerControl, string> fn)> ExtraMarks = new();

    // 自分の端末で: seen の名前の後ろに fn(seen) の印を足す (寿命の間)
    internal static void AddExtraMark(Lifespan life, Func<PlayerControl, string> fn)
    {
        ExtraMarks.Add((life, fn));
        if (_markEvery == 0) _markEvery = Math.Max(1, (int)(MarkSeconds / Time.fixedDeltaTime + 0.5f));
    }

    public static void OnAssigned(Assignable role)
    {
        var c = CapsOf(role.GetType());
        if (c.Frame && (!c.FrameLocal || role.IsLocal))
        {
            Frame.Add(role);
            FrameHost.Add(c.FrameHost);
            FrameBot.Add(c.FrameDriven && !role.IsLocal);
        }
        if ((c.Mark || role is RoleBase { Madden: true }) && role.IsLocal)
        {
            Marks.Add(role);
            if (_markEvery == 0) _markEvery = Math.Max(1, (int)(MarkSeconds / Time.fixedDeltaTime + 0.5f));
        }
        if (c.Public)
        {
            Publics.Add(role);
            if (_markEvery == 0) _markEvery = Math.Max(1, (int)(MarkSeconds / Time.fixedDeltaTime + 0.5f));
        }
    }

    private static Caps CapsOf(Type t)
    {
        if (ByType.TryGetValue(t, out var c)) return c;
        const BindingFlags F = BindingFlags.Instance | BindingFlags.Public;
        var frame = t.GetMethod(nameof(Assignable.OnFixedUpdate), F, Type.EmptyTypes);
        var mark = t.GetMethod(nameof(Assignable.NameMark), F, new[] { typeof(PlayerControl) });
        c.Frame = frame != null && frame.DeclaringType != typeof(Assignable);
        if (c.Frame)
        {
            c.FrameLocal = frame.GetCustomAttribute<LocalOnlyAttribute>() != null;
            c.FrameDriven = frame.GetCustomAttribute<DrivenOnlyAttribute>() != null;
            c.FrameHost = frame.GetCustomAttribute<HostOnlyAttribute>() != null;
        }
        c.Mark = mark != null && mark.DeclaringType != typeof(Assignable) && mark.DeclaringType != typeof(RoleBase); // RoleBase の分はマッドメイトとして配られた時だけ
        var pub = t.GetProperty(nameof(RoleBase.PublicMark), F);
        var seenBy = t.GetMethod(nameof(RoleBase.MarkSeenBy), F, new[] { typeof(PlayerControl) });
        c.Public = (pub != null && pub.DeclaringType != typeof(RoleBase)) || (seenBy != null && seenBy.DeclaringType != typeof(RoleBase) && seenBy.DeclaringType != typeof(AddonBase));
        return ByType[t] = c;
    }

    private static int _tick;

    private static readonly Steps All = new("RoleFrame",
        () => { if (Frame.Count > 0) RunFrame(); },
        PortKit.TickLater,
        UchuKit.Tick,
        Cloak.Tick,
        TerrainDeath.Tick,
        Rescue.Tick,
        Impostor.Architect.CrumbleTick,
        Captive.HostWatch,
        () => { if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) Duel.HostTick(); }, // 立ち合いの途中でサムライが別の役職へ替えられても、組を畳む (0.25 秒に 1 回)
        Flight.Battle.TickButton,
        Flight.BattleKin.TickLocal,
        Flight.BattlePledge.TickLocal,
        Impostor.TriggerHappy.TickGuards, // 守りの絵は弾以外 (地形の死) からも出るので、役職がいなくても止める
        ViewScale.Tick,
        TickMarks);

    public static void Tick() => All.Run();

    private static void TickMarks()
    {
        if ((Marks.Count == 0 && Publics.Count == 0 && ExtraMarks.Count == 0) || ++_tick < _markEvery) return;
        _tick = 0;
        try { RefreshMarks(); }
        catch (Exception e) { Plugin.Logger.LogWarning($"name mark: {e.Message}"); }
    }

    private static void RunFrame()
    {
        bool? host = null;
        for (int i = 0; i < Frame.Count; i++)
        {
            var r = Frame[i];
            if (FrameBot[i] && !Dev.Dummy.OwnsId(r.PlayerId)) continue;
            if (FrameHost[i])
            {
                host ??= AmongUsClient.Instance && AmongUsClient.Instance.AmHost;
                if (!host.Value) continue;
            }
            try { r.OnFixedUpdate(); }
            catch (Exception e)
            {
                // 毎フレーム同じ例外を書くとログだけで重くなるので、その役職の分はこの試合の間止める
                Plugin.Logger.LogError($"{r.Id}.OnFixedUpdate (stopped for this match): {e}");
                Frame.RemoveAt(i);
                FrameHost.RemoveAt(i);
                FrameBot.RemoveAt(i);
                i--;
            }
        }
    }

    // ---- 名前の後ろの印 ----

    private sealed class Slot
    {
        public GameObject Go;
        public TextMeshPro Tmp;
        public string Mark, Name;
        public float Shift; // 名札からはみ出す分だけ名前ごと左へ寄せた量 (名札の中の長さ)
    }

    private static readonly Slot[] InGame = new Slot[256];
    private static readonly Slot[] InMeeting = new Slot[256];
    private static readonly PlayerControl[] ById = new PlayerControl[256];
    private static readonly StringBuilder Sb = new();

    private static void RefreshMarks()
    {
        Array.Clear(ById, 0, ById.Length);
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || !p.cosmetics) continue;
            ById[p.PlayerId] = p;
            if (Apply(InGame, p.PlayerId, p.cosmetics.nameText, MarkFor(p))) Menu.NameTaskTag.Place(p.cosmetics.nameText);
        }
        // 名札は会議ごとに作り直される (前の会議の分は名札ごと消えているので Apply が作り直す)
        var mh = MeetingHud.Instance;
        if (!mh) return;
        foreach (var pva in mh.playerStates)
        {
            if (!pva) continue;
            byte pid = pva.PlayerId.Value;
            var seen = ById[pid];
            if (!seen) continue;
            if (Apply(InMeeting, pid, pva.NameText, MarkFor(seen))) KeepInPlate(InMeeting[pid], pva);
        }
    }

    private static string MarkFor(PlayerControl seen)
    {
        Sb.Clear();
        for (int i = 0; i < Marks.Count; i++)
        {
            string m;
            try { m = Marks[i].NameMark(seen); }
            catch (Exception e)
            {
                Plugin.Logger.LogError($"{Marks[i].Id}.NameMark (stopped for this match): {e}");
                Marks.RemoveAt(i);
                i--;
                continue;
            }
            if (!string.IsNullOrEmpty(m)) Sb.Append(m);
        }
        for (int i = 0; i < Publics.Count; i++)
        {
            if (Publics[i].PlayerId != seen.PlayerId) continue;
            string m = Publics[i] switch
            {
                RoleBase r => r.MarkSeenBy(PlayerControl.LocalPlayer),
                AddonBase a => a.MarkSeenBy(PlayerControl.LocalPlayer),
                _ => null,
            };
            if (!string.IsNullOrEmpty(m)) Sb.Append(m);
        }
        for (int i = 0; i < ExtraMarks.Count; i++)
        {
            var (life, fn) = ExtraMarks[i];
            if (life.IsDead) { ExtraMarks.RemoveAt(i--); continue; }
            string m = fn(seen);
            if (!string.IsNullOrEmpty(m)) Sb.Append(m);
        }
        return Sb.Length == 0 ? null : Sb.ToString();
    }

    // 名前の文字を複製して、見えない「印 + 名前」の後ろに見える印を置く。真ん中揃えのまま、
    // 名前の位置が本物の名前と重なり、印がそのすぐ後ろに来る
    // 印を書き換えたら true
    private static bool Apply(Slot[] slots, byte pid, TextMeshPro name, string mark)
    {
        var s = slots[pid];
        if (mark == null)
        {
            if (s != null && s.Mark != null)
            {
                s.Mark = null;
                if (s.Go) s.Go.SetActive(false);
                return true;
            }
            return false;
        }
        if (!name) return false;
        string nameText = name.text;
        if (s != null && s.Go && s.Mark == mark && s.Name == nameText) return false;
        if (s == null || !s.Go)
        {
            s ??= slots[pid] = new Slot();
            s.Shift = 0f;
            var go = UnityEngine.Object.Instantiate(name.gameObject, name.transform);
            go.name = MarkName;
            for (int i = go.transform.childCount - 1; i >= 0; i--)
            {
                var child = go.transform.GetChild(i).gameObject;
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = Vector3.one;
            s.Go = go;
            s.Tmp = go.GetComponent<TextMeshPro>();
            s.Tmp.enableWordWrapping = false;
        }
        s.Mark = mark;
        s.Name = nameText;
        s.Tmp.text = "<alpha=#00>" + Plain(mark) + Plain(nameText) + "<alpha=#FF>" + mark;
        if (!s.Go.activeSelf) s.Go.SetActive(true);
        return true;
    }

    // 印は名前の後ろに付くので、長い印 (行方不明など) は名札の右端を越える。越える分だけ名前と役職名を左へ寄せる
    private static void KeepInPlate(Slot s, PlayerVoteArea pva)
    {
        if (!s.Go || !pva.Background) return;
        var name = s.Go.transform.parent;
        float unit = Mathf.Abs(name.parent.lossyScale.x);
        if (unit < 1e-4f) { s.Name = null; return; } // 会議の窓が開く途中。次の回に測り直す
        float over = 0f;
        if (s.Mark != null)
        {
            float half = s.Tmp.GetPreferredValues(s.Tmp.text).x * 0.5f * Mathf.Abs(s.Go.transform.lossyScale.x);
            // 耳打ちのボタンが付く名札では、その手前まで
            float right = pva.Background.bounds.max.x, button = Commands.Whisper.PlateLeft(pva);
            if (!float.IsInfinity(button)) right = Mathf.Min(right, pva.transform.TransformPoint(new Vector3(button, 0f, 0f)).x);
            over = Mathf.Max(0f, (name.position.x + half - right) / unit + s.Shift + PlateMargin);
        }
        float move = s.Shift - over;
        if (Mathf.Abs(move) < 0.001f) return;
        s.Shift = over;
        Slide(name, move);
    }

    private static void Slide(Transform name, float move)
    {
        if (!name) return;
        name.localPosition += new Vector3(move, 0f, 0f);
        var role = name.parent ? name.parent.Find("MrpMeetingRole") : null;
        if (role) role.localPosition += new Vector3(move, 0f, 0f);
    }

    private const float PlateMargin = 0.06f;

    // 書式の札 (<color=...> など) を除いた文字 (見えない分の幅を見える分と揃えるため。札があると色が戻って見えてしまう)
    private static string Plain(string s)
    {
        if (s.IndexOf('<') < 0) return s;
        var sb = new StringBuilder(s.Length);
        bool tag = false;
        foreach (char ch in s)
        {
            if (ch == '<') tag = true;
            else if (ch == '>') tag = false;
            else if (!tag) sb.Append(ch);
        }
        return sb.ToString();
    }

    // 試合の途中で役職が外れた時 (RoleState.Replace)。外れた役職の毎フレームの処理と名前の印を止める
    public static void Remove(Assignable role)
    {
        int i = Frame.IndexOf(role);
        if (i >= 0)
        {
            Frame.RemoveAt(i);
            FrameHost.RemoveAt(i);
            FrameBot.RemoveAt(i);
        }
        if (Marks.Remove(role) | Publics.Remove(role))
        {
            ClearSlots(InGame);
            ClearSlots(InMeeting);
        }
    }

    public static void Clear()
    {
        Frame.Clear();
        FrameHost.Clear();
        FrameBot.Clear();
        Marks.Clear();
        Publics.Clear();
        ExtraMarks.Clear();
        _tick = 0;
        ClearSlots(InGame);
        ClearSlots(InMeeting);
        Array.Clear(ById, 0, ById.Length);
    }

    private static void ClearSlots(Slot[] slots)
    {
        for (int i = 0; i < slots.Length; i++)
        {
            var s = slots[i];
            if (s == null) continue;
            if (s.Go)
            {
                if (s.Shift != 0f) Slide(s.Go.transform.parent, s.Shift); // 寄せた名前を元の所へ
                UnityEngine.Object.Destroy(s.Go);
            }
            slots[i] = null;
        }
    }
}
