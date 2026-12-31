using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 囚われ: 試合から一時的に外された人。本編の死んだ人と同じに扱われる (狙えない・見えない・投票できない・通報されない) が、
// 倒された出来事は起こさず、人数の勝敗には生きている人として数え、後で同じ場所へ生きて戻せる。
// 決めるのはホストだけ。役職は HostTake で囚え、HostFree / HostFreeBy で戻す。囚えた人が部屋を抜けたら自動で戻る。
//
// 戻る人が持ち帰れる物を減らすため、囚われの間は幽霊の役職表示を見せず、幽霊のチャットとも分け、視界を自分のまわりだけにする。
// 使う役職は OnFixedUpdate から Tick を呼ぶ (囚われた本人の端末で視界の影を保つ)
public static class Captive
{
    // 囚われの人の視界の広さ
    private const float Vision = 1.15f;
    private const long TickMs = 250;

    private sealed class Entry
    {
        public byte By;
        public Vector2 At;    // 囚われた場所 (囚えた時に全員の端末で控え、明かされた時にホストの値へ揃える)
        public bool HasAt;
        public bool Shown;    // 場所が全員に明かされた
        public string Role;   // 囚えた時の、囚えた人の役職
        public float LostFor; // ホスト: 囚えた人がいなくなってからの秒
        public bool Due;      // 囚われた後に会議が 1 回終わった (ホストが替わっても、明かし残しを新しいホストが明かせる)
        public float Waited;  // 囚われてから歩ける間に過ぎた秒 (全員の端末で数える)
    }

    private static readonly Dictionary<byte, Entry> Taken = new();
    private static object _match;
    private static long _nextTick;

    public static bool Any => Taken.Count > 0;
    public static bool Is(byte playerId) => Taken.Count > 0 && Taken.ContainsKey(playerId);

    // 本物の幽霊か (幽霊だけに見せる・聞かせる物はこれで分ける。囚われの人は戻るので、幽霊の見聞きを持ち帰らせない)
    public static bool TrueGhost(PlayerControl p) => p && p.Data != null && p.Data.IsDead && !Is(p.PlayerId);

    // 本当に死んでいる (囚われでも切断でもない)
    public static bool TrulyDead(PlayerControl p) => p && p.Data != null && p.Data.IsDead && !p.Data.Disconnected && !Is(p.PlayerId);

    // ホストの端末でだけ: 囚われている間に相方が倒れていた人に、戻って出てくる演出の後で後を追わせる
    internal static void HostFollowAfterRise(PlayerControl who)
    {
        if (!AmHost || !who) return;
        PortKit.After(RiseSec + 0.3f, () =>
        {
            if (!PortKit.Alive(who)) return;
            if (MeetingHud.Instance || ExileController.Instance) PortKit.HostVanish(who, who, PortKit.Harm.Fated);
            else PortKit.HostSuicide(who);
        });
    }

    internal static string HeaderText => new Text("Captive.Header").ToString();

    // 自分が囚われている
    public static bool LocalHeld { get; private set; }

    // 自分が囚われる途中で動けない (囚える演出の間。囚える役職が立てて、囚われた時か時間で下ろす)
    public static bool LocalStill { get; private set; }

    // 自分の端末で: seconds 秒の間動けなくする (囚える演出の間、その場に留める)
    public static void HoldLocalStill(float seconds)
    {
        Ensure(); // 下ろす予定は試合の終わりで捨てられるので、試合の終わりでも必ず下ろす
        LocalStill = true;
        PortKit.After(seconds, () => LocalStill = false);
    }

    // その人を囚えた人 (囚われていなければ 255)
    internal static byte CaptorOf(byte id) => Taken.TryGetValue(id, out var e) ? e.By : (byte)255;

    // by が囚えている人数
    public static int CountBy(byte by)
    {
        int n = 0;
        foreach (var e in Taken.Values) if (e.By == by) n++;
        return n;
    }

    // 囚われた / 場所が明かされた / 戻った (全員の端末で)。場所を絵にする物が受ける
    public static event System.Action<byte, byte> OnTaken;        // (囚えた人, 囚われた人)
    public static event System.Action<byte, Vector2> OnSiteShown; // (囚われた人, 場所)
    public static event System.Action<byte, Vector2> OnFreed;     // (囚われた人, 戻った場所)

    // 戻る人が立つ所 (囚われた場所 → 立つ所・ホストが決めて配る)。場所を絵にする物が、絵から出てくる所を返す
    public static System.Func<Vector2, Vector2> StepOut;
    // 戻った人が出てくる演出の長さ (秒)。この間は本人は動けず、誰にも倒されない
    public const float RiseSec = CoffinRide.FreeAt;
    private static readonly Dictionary<byte, float> Rising = new();
    public static bool IsRising(byte id) => Rising.Count > 0 && Rising.TryGetValue(id, out float t) && Time.time < t;
    public static bool AnyRising
    {
        get
        {
            foreach (var t in Rising.Values) if (Time.time < t) return true;
            return false;
        }
    }
    // 演出なしで戻したか (時戻し・蘇生の命令)。OnFreed を受ける側が見る
    public static bool Quiet { get; private set; }

    // 明かされた場所 (id = 囚われた人)
    public static bool TrySite(byte id, out Vector2 at)
    {
        if (Taken.TryGetValue(id, out var e) && e.Shown) { at = Flight.ShipSwap.Site(id, e.At); return true; }
        at = default;
        return false;
    }

    // 明かされた場所を順に (by = 囚えた人・255 で全員の分)。化物との戦いでスケルドへ船を替えている間は、棺を運んだ先
    public static void Sites(byte by, List<(byte id, Vector2 at)> into)
    {
        into.Clear();
        foreach (var kv in Taken)
            if (kv.Value.Shown && (by == 255 || kv.Value.By == by)) into.Add((kv.Key, Flight.ShipSwap.Site(kv.Key, kv.Value.At)));
    }

    // 明かされた場所を元のマップの座標のまま (船を替えている間も)
    internal static void HomeSites(List<(byte id, Vector2 at)> into)
    {
        into.Clear();
        foreach (var kv in Taken)
            if (kv.Value.Shown) into.Add((kv.Key, kv.Value.At));
    }

    // by が囚えた人のうち、場所が明かされている人数
    public static int ShownBy(byte by)
    {
        int n = 0;
        foreach (var e in Taken.Values) if (e.By == by && e.Shown) n++;
        return n;
    }

    private static bool AmHost => AmongUsClient.Instance && AmongUsClient.Instance.AmHost;

    // 確認用の 1 行
    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"n={Taken.Count} localHeld={LocalHeld} still={LocalStill} {PaceStat()}");
        foreach (var kv in Taken)
        {
            if (!Holds(kv.Value)) sb.Append($" lost={kv.Value.LostFor:0.0}/{Busy() ?? "-"}");
            sb.Append($" [{kv.Key} by={kv.Value.By} shown={kv.Value.Shown} at={(kv.Value.HasAt ? $"{kv.Value.At.x:F2},{kv.Value.At.y:F2}" : "-")}");
            if (kv.Value.Shown && Flight.ShipSwap.Active)
            {
                var st = Flight.ShipSwap.Site(kv.Key, kv.Value.At);
                sb.Append($" stage={st.x:F2},{st.y:F2}");
            }
            sb.Append(']');
        }
        return sb.ToString();
    }

    private static void Ensure()
    {
        if (ReferenceEquals(_match, RoleState.Match)) return;
        _match = RoleState.Match;
        var life = RoleState.Match;
        life.OnRelease(() =>
        {
            Taken.Clear();
            FreeLater.Clear();
            Rising.Clear();
            LocalHeld = false;
            LocalStill = false;
            RestorePace();
            _match = null;
        });
        RoleFrame.AddExtraMark(life, seen => MeetingHud.Instance && Is(seen.PlayerId) ? MissingMark() : null);
        Events<MeetingStartEvent>.Subscribe(_ => MarkPlates(), life, owner: "Captive.Plates");
        Events<MeetingEndEvent>.Subscribe(_ => { foreach (var e in Taken.Values) e.Due = true; HostShowSites(); }, life, owner: "Captive.Sites");
        Events<BeforeMurderEvent>.Subscribe(e => { if (!e.Canceled && e.Target && IsRising(e.Target.PlayerId)) e.Cancel("rising"); }, life, owner: "Captive.Rising");
    }

    // ---- 囚われの人の足: 幽霊の速さを落とす (壁を抜けて速くタスクを回せる分を削る)。本人の端末でだけ・戻ると元へ ----
    internal const float HeldPace = 0.75f;
    private static PlayerPhysics _paced;
    private static float _paceFrom;

    private static void SlowPace(PlayerControl me)
    {
        var ph = me ? me.MyPhysics : null;
        if (!ph || _paced) return;
        _paced = ph;
        _paceFrom = ph.GhostSpeed;
        ph.GhostSpeed = _paceFrom * HeldPace;
    }

    private static void RestorePace()
    {
        if (!_paced) { _paced = null; return; }
        _paced.GhostSpeed = _paceFrom;
        _paced = null;
    }

    internal static string PaceStat() => _paced ? $"pace={_paced.GhostSpeed:0.00}/{_paceFrom:0.00}" : "pace=-";

    private static string MissingMark() => $" <size=70%><color=#B8B0C8>{new Text("Captive.Missing")}</color></size>";

    // ---- 囚える ----

    // ホストの端末でだけ: by が target を囚える (会議・追放の最中は囚えない)。囚えたら true
    public static bool HostTake(PlayerControl by, PlayerControl target)
    {
        if (!AmHost || PortKit.HostBarred || !by || !PortKit.Alive(target) || MeetingHud.Instance || ExileController.Instance) return false;
        Vector2 at = target.GetTruePosition();
        TakeCall.Send((by.PlayerId, target.PlayerId));
        OnTake(by.PlayerId, target.PlayerId);
        if (Taken.TryGetValue(target.PlayerId, out var e)) { e.At = at; e.HasAt = true; }
        return true;
    }

    private static readonly RemoteCall<(byte by, byte target)> TakeCall = new("Captive.Take", Route.HostToAll,
        (w, m) => { w.Write(m.by); w.Write(m.target); }, r => (r.ReadByte(), r.ReadByte()),
        (_, m) => OnTake(m.by, m.target));

    private static void OnTake(byte by, byte id)
    {
        var t = PortKit.ById(id);
        if (!t || t.Data == null)
        {
            Plugin.Logger.LogWarning($"[Captive] take {id} by {by} ignored: body={(t ? 1 : 0)}");
            return;
        }
        // 死んだ印が知らせより先に届いていても受ける (囚えるかはホストが決め終えている。捨てると、この端末がホストを継いだ時に戻せない)
        bool down = t.Data.IsDead;
        Ensure();
        // 場所は全員が控える (ホストが途中で替わっても、囚われた所に棺が出て、そこへ戻れる)
        Taken[id] = new Entry { By = by, Role = RoleState.Of(by)?.Id, At = t.GetTruePosition(), HasAt = true };
        // 本編の追放の死に方を借りる (死体が出ない)。倒された出来事も追放の出来事も起こさない
        if (!down)
        {
            PortKit.Vanishing = id;
            try { t.Exiled(); }
            finally { PortKit.Vanishing = -1; }
        }
        // 会議の始まりと行き違って届いた時は、会議中に死んだ人と同じに名札と HUD を合わせる
        if (MeetingHud.Instance)
        {
            PortKit.MeetingDeath(t);
            if (t.AmOwner) PortKit.HideDeadHud();
            MarkPlates();
        }
        if (t.AmOwner)
        {
            LocalHeld = true;
            LocalStill = false;
            SlowPace(t);
            _nextTick = 0;
            PortKit.Notice(new Text("Captive.Taken").ToString());
        }
        Plugin.Logger.LogInfo($"[Captive] take {id} by {by}{(down ? " (already down)" : "")}");
        try { OnTaken?.Invoke(by, id); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Captive.OnTaken: {e}"); }
    }

    // ---- 場所を明かす (会議が終わるたびに、まだの分を。役職が早く明かすこともできる) ----

    internal static void HostShowSites()
    {
        if (!AmHost) return;
        if (FreeLater.Count > 0)
        {
            var later = FreeLater.ToArray();
            FreeLater.Clear();
            foreach (byte by in later) HostFreeBy(by);
        }
        if (Taken.Count == 0) return;
        foreach (var kv in Taken) HostShow(kv.Key, kv.Value);
    }

    private static void HostShow(byte id, Entry e)
    {
        if (e.Shown) return;
        Vector2 at = e.HasAt ? e.At : Fallback(id);
        SiteCall.Send((id, e.By, at.x, at.y));
        OnSite(id, e.By, at);
    }

    // 死体が残らないので会議がなかなか開かれない事がある。次の会議の後か、この秒が過ぎた時の早い方で明かす
    // (会議なしの設定・緊急ボタン 0 回の試合は会議を待てないので短め)
    internal static float WaitSec => NoMeetingGame ? 60f : 90f;
    // by が囚えた人の場が need か所そろうまでの秒 (会議が開かれなかった時)。そろっているか、囚えた数が足りなければ 0
    internal static int SitesReadyIn(byte by, int need)
    {
        WaitBuf.Clear();
        foreach (var e in Taken.Values) if (e.By == by) WaitBuf.Add(e.Shown ? 0f : System.Math.Max(0f, WaitSec - e.Waited));
        if (need <= 0 || WaitBuf.Count < need) return 0;
        WaitBuf.Sort();
        return (int)System.MathF.Ceiling(WaitBuf[need - 1]);
    }
    private static readonly List<float> WaitBuf = new();

    internal static bool NoMeetingGame
    {
        get
        {
            if (Rules.GameRules.NoMeetings) return true;
            var o = GameOptionsManager.Instance?.CurrentGameOptions;
            return o != null && o.GetInt(AmongUs.GameOptions.Int32OptionNames.NumEmergencyMeetings) <= 0;
        }
    }

    // 場所を知らないホスト (途中でホストになった) は、その人の今の所を場所にする
    private static Vector2 Fallback(byte id)
    {
        var p = PortKit.ById(id);
        return p ? p.GetTruePosition() : default;
    }

    private static readonly RemoteCall<(byte id, byte by, float x, float y)> SiteCall = new("Captive.Site", Route.HostToAll,
        (w, m) => { w.Write(m.id); w.Write(m.by); w.Write(m.x); w.Write(m.y); }, r => (r.ReadByte(), r.ReadByte(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => OnSite(m.id, m.by, new Vector2(m.x, m.y)));

    private static void OnSite(byte id, byte by, Vector2 at)
    {
        // 囚えた知らせがこの端末に抜けていたら、ここで補う
        if (!Taken.ContainsKey(id)) OnTake(by, id);
        if (!Taken.TryGetValue(id, out var e) || e.Shown) return;
        e.At = at;
        e.HasAt = true;
        e.Shown = true;
        Plugin.Logger.LogInfo($"[Captive] site {id} at {at.x:F2},{at.y:F2}");
        try { OnSiteShown?.Invoke(id, at); }
        catch (System.Exception ex) { Plugin.Logger.LogError($"Captive.OnSiteShown: {ex}"); }
    }

    // ---- アサナシオス号の木戸: 閉じた区画の場は、一番近い戸の前へ運び出す ----

    private static readonly List<Vector2> CarryBuf = new();

    // ホスト: 閉じた所に残った場を運ぶ。まだ明かしていない場は、明かす時の場所だけを変える
    internal static void HostCarry()
    {
        if (!AmHost || Taken.Count == 0 || Impostor.Abyss.RiteOn) return;
        foreach (var kv in Taken)
        {
            var e = kv.Value;
            if (!e.HasAt || !Maps.SkyGates.Shut(e.At.x, e.At.y)) continue;
            CarryBuf.Clear();
            foreach (var o in Taken.Values) if (o != e && o.HasAt) CarryBuf.Add(o.At);
            var to = Maps.SkyGates.Carry(e.At, CarryBuf);
            if (to == e.At) continue;
            CarryCall.Send((kv.Key, to.x, to.y));
            OnCarry(kv.Key, to);
        }
    }

    private static readonly RemoteCall<(byte id, float x, float y)> CarryCall = new("Captive.Carry", Route.HostToAll,
        (w, m) => { w.Write(m.id); w.Write(m.x); w.Write(m.y); }, r => (r.ReadByte(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => OnCarry(m.id, new Vector2(m.x, m.y)));

    private static void OnCarry(byte id, Vector2 at)
    {
        if (!Taken.TryGetValue(id, out var e)) return;
        e.At = at;
        e.HasAt = true;
        Plugin.Logger.LogInfo($"[Captive] carry {id} to {at.x:F2},{at.y:F2} shown={e.Shown}");
        if (!e.Shown) return;
        try { OnSiteShown?.Invoke(id, at); } // 棺は新しい所でもう一度せり上がり、根の部屋もホストが決め直す
        catch (System.Exception ex) { Plugin.Logger.LogError($"Captive.OnCarry: {ex}"); }
    }

    // ---- 戻す ----

    // ホストの端末でだけ: その人を囚われた場所へ生きて戻す
    public static void HostFree(byte id)
    {
        if (!AmHost || !Taken.TryGetValue(id, out var e)) return;
        Vector2 at = e.HasAt ? e.At : Fallback(id);
        // 化物との戦いでスケルドへ船を替えている間は、運んだ先の棺から出る
        if (e.Shown) at = Flight.ShipSwap.Site(id, at);
        if (e.Shown && StepOut != null) at = StepOut(at);
        // 囚われている間に、戻る所へ壁や台や瓦礫が置かれていたら、近くの歩ける所へずらす
        if (Terrain.SolidMap.Valid && !Terrain.StandSpot.Open(at) && Terrain.StandSpot.TryNear(at, 1.5f, out var open)) at = open;
        FreeCall.Send((id, at.x, at.y));
        OnFree(id, at);
        // ダミーには自分で立ち位置を決める端末が無い
        var p = PortKit.ById(id);
        if (p && p.isDummy) p.NetTransform.RpcSnapTo(new Vector2(at.x, at.y + 0.3636f));
    }

    // 会議・追放の最中に戻すと名札や票と生死が食い違うので、歩けるようになってから戻す分 (囚えた人の番号)
    private static readonly List<byte> FreeLater = new();

    // ホストの端末でだけ: by が囚えた人を全員戻す (会議・追放の最中なら、会議が終わってから)
    public static void HostFreeBy(byte by)
    {
        if (!AmHost || Taken.Count == 0) return;
        if (MeetingHud.Instance || ExileController.Instance)
        {
            if (!FreeLater.Contains(by)) FreeLater.Add(by);
            Plugin.Logger.LogInfo($"[Captive] free by {by} after meeting");
            return;
        }
        var ids = new List<byte>();
        foreach (var kv in Taken) if (kv.Value.By == by) ids.Add(kv.Key);
        foreach (var id in ids) HostFree(id);
    }

    private static readonly RemoteCall<(byte id, float x, float y)> FreeCall = new("Captive.Free", Route.HostToAll,
        (w, m) => { w.Write(m.id); w.Write(m.x); w.Write(m.y); }, r => (r.ReadByte(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => OnFree(m.id, new Vector2(m.x, m.y)));

    private static void OnFree(byte id, Vector2 at)
    {
        if (!Taken.Remove(id, out var held)) return;
        Rewind.Undo(_ => Retake(id, held)); // 戻る前へ時を戻したら、もう一度囚われる
        // 元のマップへ戻る時に立つ所 (元の棺の所・場所を知らなければ今戻った所)
        Flight.ShipSwap.Freed(id, held.HasAt ? held.At : at);
        var p = PortKit.ById(id);
        if (p && p.Data != null && !p.Data.Disconnected)
        {
            if (p.AmOwner) { LocalHeld = false; RestorePace(); }
            Dev.DevCommands.ReviveLocal(id);
            bool rise = !MeetingHud.Instance;
            if (rise) Rising[id] = Time.time + RiseSec;
            if (p.AmOwner)
            {
                Teleport.Self(at);
                if (rise) HoldLocalStill(RiseSec);
                PortKit.Notice(new Text("Captive.Freed").ToString());
            }
        }
        Plugin.Logger.LogInfo($"[Captive] free {id} at {at.x:F2},{at.y:F2}");
        try { OnFreed?.Invoke(id, at); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Captive.OnFreed: {e}"); }
        if (PortKit.Alive(p)) Events<CaptiveFreedEvent>.Run(new CaptiveFreedEvent { PlayerId = id });
    }

    // 全員の端末で: 時戻しで、戻る前の時刻になった。演出も知らせも出さずに囚われた姿へ
    private static void Retake(byte id, Entry held)
    {
        var p = PortKit.ById(id);
        if (Taken.ContainsKey(id) || !p || p.Data == null || p.Data.Disconnected) return;
        Taken[id] = held;
        Rising.Remove(id);
        TimeRewind.ClearBody(id); // 出てきた後に倒されていた時の体
        if (!p.Data.IsDead)
        {
            PortKit.Vanishing = id;
            try { p.Exiled(); }
            finally { PortKit.Vanishing = -1; }
        }
        if (p.AmOwner)
        {
            LocalHeld = true;
            LocalStill = false;
            SlowPace(p);
            _nextTick = 0;
        }
        Plugin.Logger.LogInfo($"[Captive] retake {id}");
        Quiet = true;
        try
        {
            OnTaken?.Invoke(held.By, id);
            if (held.Shown) OnSiteShown?.Invoke(id, held.At);
        }
        catch (System.Exception e) { Plugin.Logger.LogError($"Captive.Retake: {e}"); }
        finally { Quiet = false; }
    }

    // ホストの端末でだけ: 囚われの人を戻さずに、死んだまま記録を外す (化物に与した人が棺ごと連れて行かれる)
    public static void HostKeep(byte id)
    {
        if (!AmHost || !Taken.ContainsKey(id)) return;
        KeepCall.Send(id);
        OnKeep(id);
    }

    private static readonly RemoteCall<byte> KeepCall = new("Captive.Keep", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnKeep(v));

    // 囚われた時には倒された出来事を起こしていないので、ここで本当に死んだことを知らせる (恋人などが後を追う)
    private static void OnKeep(byte id)
    {
        if (!Taken.ContainsKey(id)) return;
        Forget(id);
        var p = PortKit.ById(id);
        if (!p || RoleState.All.Count == 0) return;
        MatchLog.OnMurder(p, p);
        Keeping = true;
        try { Events<PlayerMurderedEvent>.Run(new PlayerMurderedEvent { Killer = p, Target = p }); }
        finally { Keeping = false; }
    }

    // 今の倒された出来事は、囚われの人が連れて行かれた分 (その場で倒れたのではないので、場所に反応する役職は受けない)
    internal static bool Keeping { get; private set; }

    // 全員の端末で: 囚われの人が別の道で生き返った (時戻し・蘇生の命令)。記録を外し、場を片付けさせる
    internal static void Forget(byte id)
    {
        if (Taken.Count == 0 || !Taken.Remove(id, out var e)) return;
        var p = PortKit.ById(id);
        if (p && p.AmOwner) { LocalHeld = false; RestorePace(); }
        Plugin.Logger.LogInfo($"[Captive] forget {id}");
        Quiet = true;
        try { OnFreed?.Invoke(id, e.At); }
        catch (System.Exception ex) { Plugin.Logger.LogError($"Captive.OnFreed: {ex}"); }
        finally { Quiet = false; }
    }

    // ホスト: 囚えた人がもういない (倒れた・抜けた・生きたまま別の役職へ替えられた) のに残っている囚われを戻す。
    // 倒れた時と抜けた時はその場で戻すが、会議の後へ回した分はホストが抜けると予定ごと消える。いつもの戻しより後に見る
    private const float LostWait = 5f;
    private const int WatchEvery = 25;
    private static int _watch;

    internal static void HostWatch()
    {
        if (Taken.Count == 0 || ++_watch < WatchEvery) return;
        _watch = 0;
        bool busy = Busy() != null;
        bool still = busy || Impostor.Abyss.RiteOn; // 儀式の間は場を増やさない (掛かっている幕の部屋・要る人数と食い違う)
        if (!still) foreach (var e in Taken.Values) e.Waited += WatchEvery * Time.fixedDeltaTime;
        if (!AmHost) return;
        float wait = WaitSec;
        if (!still)
            foreach (var kv in Taken)
                if (!kv.Value.Shown && (kv.Value.Due || kv.Value.Waited >= wait)) HostShow(kv.Key, kv.Value);
        int lost = -1;
        foreach (var e in Taken.Values)
        {
            if (busy || Holds(e)) { e.LostFor = 0f; continue; }
            e.LostFor += WatchEvery * Time.fixedDeltaTime;
            if (e.LostFor >= LostWait) lost = e.By;
        }
        if (lost >= 0) HostFreeBy((byte)lost);
    }

    // 戻すのを待つ訳 (null = 待たない)
    private static string Busy() => MeetingHud.Instance ? "meeting" : ExileController.Instance ? "exile" : Flight.Battle.Active ? "battle" : Flight.FilmKit.On ? "film" : Flight.Voyage.On ? "voyage" : TimeRewind.Playing ? "rewind" : null;

    private static bool Holds(Entry e)
    {
        var by = PortKit.ById(e.By);
        return by && by.Data != null && !by.Data.Disconnected && !TrulyDead(by) && RoleState.Of(e.By)?.Id == e.Role;
    }

    // 囚えた人が健在で、まだ戻る見込みが無いか (倒れた・抜けた後は、会議の後などに戻ってくる)
    internal static bool HeldFast(byte id) => Taken.TryGetValue(id, out var e) && Holds(e);

    // 囚えた人が部屋を抜けた: その人が囚えた全員を戻す。囚われの人が抜けた分は記録を残す (場所は残る)
    internal static void HostOnLeft(byte leaver)
    {
        if (Taken.Count > 0) HostFreeBy(leaver);
    }

    // ---- 会議の名札: 死亡の × を出さない (行方不明の印は名前の後ろに付く) ----

    private static void MarkPlates()
    {
        var mh = MeetingHud.Instance;
        if (!mh || Taken.Count == 0) return;
        foreach (var pva in mh.playerStates)
        {
            if (!pva || !Is(pva.PlayerId.Value)) continue;
            if (pva.XMark) pva.XMark.gameObject.SetActive(false);
        }
    }

    // ---- 囚われた本人の端末: 視界の影を保つ ----

    // 本編は死んだ人の視界の影を外す。囚われの間は付けたままにして、視界を自分のまわりだけにする
    public static void Tick()
    {
        if (!LocalHeld) return;
        long now = System.Environment.TickCount64;
        if (now < _nextTick) return;
        _nextTick = now + TickMs;
        var hud = Vanilla.Hud;
        if (!hud || MeetingHud.Instance || ExileController.Instance) return;
        var q = hud.ShadowQuad;
        if (q && !q.gameObject.activeSelf) q.gameObject.SetActive(true);
        // 本編の幽霊のボタン (他の人に憑いて見て回る) は使わせない
        var haunt = hud.AbilityButton;
        if (haunt && haunt.gameObject.activeSelf) haunt.gameObject.SetActive(false);
    }

    internal static bool NarrowVision(byte playerId, ref float radius)
    {
        if (!LocalHeld || !Is(playerId)) return false;
        radius = Vision;
        return true;
    }
}

[HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft))]
internal static class CaptiveLeftPatch
{
    public static void Prefix([HarmonyArgument(0)] InnerNet.ClientData data)
    {
        if (!Captive.Any || data == null || !AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
        var pc = data.Character;
        if (pc) Captive.HostOnLeft(pc.PlayerId);
    }
}

// 幽霊のチャットを囚われの人と分ける (本物の幽霊は役職を知っているので、戻る人に読ませない)。
// 生きている人の発言は本編のまま囚われの人にも見える
[HarmonyPatch(typeof(ChatController), nameof(ChatController.AddChat))]
internal static class CaptiveChatPatch
{
    public static bool Prefix([HarmonyArgument(0)] PlayerControl sourcePlayer)
    {
        if (!Captive.Any || !sourcePlayer || sourcePlayer.Data == null || !sourcePlayer.Data.IsDead) return true;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.Data == null || !lp.Data.IsDead || lp.PlayerId == sourcePlayer.PlayerId) return true;
        return Captive.Is(lp.PlayerId) == Captive.Is(sourcePlayer.PlayerId);
    }
}

// 囚われの人には、本編が死んだ人へ配る幽霊の役職 (守護天使) を付けない (囚われの間に守りを使えてしまう)
[HarmonyPatch(typeof(RoleManager), nameof(RoleManager.AssignRoleOnDeath))]
internal static class CaptiveGhostRolePatch
{
    public static void Prefix([HarmonyArgument(0)] PlayerControl player, [HarmonyArgument(1)] ref bool specialRolesAllowed)
    {
        if (Captive.Any && player && Captive.Is(player.PlayerId)) specialRolesAllowed = false;
    }
}

// 囚われの人のタスク欄の見出しを、本編の「死亡した。タスクを完了して…」から囚われの文へ替える (戻れるので、死んだとは伝えない)
[HarmonyPatch(typeof(CrewmateGhostRole), nameof(CrewmateGhostRole.SpawnTaskHeader))]
internal static class CaptiveTaskHeaderPatch
{
    public static void Postfix([HarmonyArgument(0)] PlayerControl playerControl)
    {
        if (!Captive.Any || !playerControl || !playerControl.AmOwner || !Captive.Is(playerControl.PlayerId) || playerControl.myTasks == null) return;
        string dead = TranslationController.Instance.GetString(StringNames.GhostDoTasks);
        foreach (var t in playerControl.myTasks)
        {
            var it = t ? t.TryCast<ImportantTextTask>() : null;
            if (it != null && it.Text != null && it.Text.Contains(dead)) it.Text = it.Text.Replace(dead, Captive.HeaderText);
        }
    }
}
