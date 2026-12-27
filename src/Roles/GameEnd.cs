using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Hazel;
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 試合の結果。陣営の勝ちなら Team、第三陣営の役職の勝ちなら Role が入る (誰も勝たない時は両方 null)
public sealed class GameResult
{
    public Team? Team { get; internal set; }
    public RoleBase Role { get; internal set; }
    public bool Draw { get; internal set; } // 廃村 (ホストが打ち切った・勝者なし)
    public readonly HashSet<byte> Winners = new();

    // 本編の終わり方 (ホストの端末の相乗り・横取りの判定でだけ入っている)
    public GameOverReason Reason { get; internal set; }
    public bool BySabotage => Reason is GameOverReason.ImpostorsBySabotage;
    public bool ByTasks => Reason is GameOverReason.CrewmatesByTask;
}

// 試合の終わりに、決まった結果を別の結果に替える役職・アドオン。ホストの端末で呼ぶ。
// 替えなければ null を返す
public interface IWinOverride
{
    GameResult OverrideWin(GameResult result);
}

// 第三陣営がいる試合の勝敗。全員が MRP を入れている前提なので、ホストが勝者を決めて 1 通で配り、
// 各端末は終了画面の勝者を差し替えるだけ。第三陣営がいない試合は本編の判定のまま (何も足さない)。
//
// 生き残りの数え方: インポスター / 第三陣営のキル役 (役職ごとに 1 陣営) / それ以外 (クルーとキルしない第三陣営)。
// - キル役がいない: 本編と同じ (インポスター ≥ 残り でインポスター・インポスター 0 でクルー)
// - キル役がいる: インポスターが全滅し、キル役が 1 種類だけ残り、残りがその人数以下ならその役職の勝ち。
//   それまではインポスターの人数勝ちもクルーの全滅勝ちも起きない
public static class GameEnd
{
    private const int CheckIntervalMs = 250;
    private static readonly SystemTypes[] CriticalSystems = { SystemTypes.Reactor, SystemTypes.Laboratory, SystemTypes.HeliSabotage };

    private static GameResult _pending;   // ホストが決めた結果 (RpcEndGame の前置で配る)
    private static bool _announced;
    internal static GameResult Last;       // 配られた結果 (終了画面で使う)
    internal static bool LocalWon;
    internal static bool LocalNeutral;
    internal static bool LocalSpectating; // 終了画面ではキャラが消えているので、結果を受けた時に写す
    private static string _localColor;   // 終了画面では役職の情報が消えているので、結果を受けた時に写す
    private static long _nextCheckMs;
    private static IntPtr _ship;
    private static LifeSuppSystemType _lifeSupp;
    private static ICriticalSabotage _critical;
    private static readonly Dictionary<string, int> Killers = new();
    internal static readonly HashSet<byte> TestKillers = new(); // テスト用: キル役として数える人
    internal static int Blocked;                                 // 止めた本編の終わりの数 (確認用)

    // 役職から: role の持ち主だけの勝ちで試合を終わらせる。ホストの端末で呼ばれた時だけ効く
    public static void Win(RoleBase role)
    {
        if (role == null || !AmongUsClient.Instance.AmHost || _pending != null) return;
        var r = new GameResult { Role = role };
        r.Winners.Add(role.PlayerId);
        End(r, GameOverReason.ImpostorsByKill);
    }

    // 役職から: role とその仲間 (winners) の勝ちで試合を終わらせる (三匹の仔豚など)。ホストの端末で呼ばれた時だけ効く
    public static void WinWith(RoleBase role, System.Collections.Generic.IEnumerable<byte> winners)
    {
        if (role == null || !AmongUsClient.Instance.AmHost || _pending != null) return;
        var r = new GameResult { Role = role };
        foreach (var id in winners) r.Winners.Add(id);
        End(r, GameOverReason.ImpostorsByKill);
    }

    // ホスト: 全員の負けで今すぐ終える (ジャンボの追放など)
    public static void DrawAll()
    {
        if (!AmongUsClient.Instance.AmHost || _pending != null) return;
        End(new GameResult { Draw = true }, GameOverReason.ImpostorDisconnect);
    }

    // ホスト: その陣営の勝ちで今すぐ終える (マッドてるてるの追放など)
    public static void WinTeam(Team team)
    {
        if (!AmongUsClient.Instance.AmHost || _pending != null) return;
        End(TeamResult(team), team == Team.Impostor ? GameOverReason.ImpostorsByVote : GameOverReason.CrewmatesByVote);
    }

    // ホスト: その陣営の勝ちで今すぐ終える (サボタージュの勝ちとして・宇宙の化物との戦いの時間切れなど)
    public static void WinTeamBySabotage(Team team)
    {
        if (!AmongUsClient.Instance.AmHost || _pending != null) return;
        End(TeamResult(team), team == Team.Impostor ? GameOverReason.ImpostorsBySabotage : GameOverReason.CrewmatesByTask);
    }

    // ホスト: 中身を決めた結果を、インポスターのサボタージュの勝ちとして今すぐ終える (化物との戦いの化物の勝ち)
    internal static void WinBySabotage(GameResult r)
    {
        if (!AmongUsClient.Instance.AmHost || _pending != null) return;
        End(r, GameOverReason.ImpostorsBySabotage);
    }

    internal static void Reset()
    {
        _noImpUntil = 0;
        _pending = null;
        _deferred.Clear();
        DeferredNotified.Clear();
        _announced = false;
        Last = null;
        LocalWon = LocalNeutral = LocalSpectating = false;
        _ship = IntPtr.Zero;
        _lifeSupp = null;
        _critical = null;
    }

    // 廃村: 勝者なしで試合を打ち切る (ホストのみ)
    internal static bool Abort()
    {
        if (!AmongUsClient.Instance.AmHost || !GameData.Instance || !ShipStatus.Instance || _pending != null) return false;
        _deferred.Clear(); // 廃村は戦いの途中でもすぐ終える
        DeferredNotified.Clear();
        _pending = new GameResult { Draw = true };
        GameManager.Instance.RpcEndGame(GameOverReason.ImpostorsByKill, false);
        return true;
    }

    // 結果を替える役職・アドオンがいる (本編の終わりでも結果を配る)
    internal static bool AnyOverride => RoleState.All.Any(r => r is IWinOverride) || RoleState.AllAddons.Any(a => a is IWinOverride || a.AffectsWin);

    // 結果がもう決まっている (MRP が決めた終わりの途中)
    internal static bool Decided => _pending != null;

    internal static void End(GameResult r, GameOverReason reason)
    {
        if (!AmongUsClient.Instance.AmHost) return;
        // 化物との戦い (と前後の映像) の間に満たした単独・第三陣営の勝ちは、戦いを途中で切らずに保留して、戦いが終わってから通す。
        // 陣営の勝ちは戦いの結末で決まるので保留しない。化物に与した人の勝ちは数えない (勝ち筋を捨てている)
        if (BattleBusy && r.Team == null)
        {
            if (r.Draw) return;
            r.Winners.RemoveWhere(Flight.BattlePledge.IsAllied);
            bool fresh = false;
            foreach (var id in r.Winners) if (!DeferredNotified.Contains(id)) fresh = true;
            if (!fresh) return; // 同じ勝ちを満たし続けている
            if (_deferred.Count == 0) _deferredReason = reason;
            _deferred.Add(r);
            Plugin.Logger.LogInfo($"win deferred: role={r.Role?.Id ?? "-"} winners=[{string.Join(",", r.Winners)}]");
            foreach (var id in r.Winners)
            {
                if (!DeferredNotified.Add(id)) continue;
                // 本人にだけ送る (誰が保留しているかを、ほかの端末に渡さない)
                var p = PortKit.ById(id);
                if (p && p.AmOwner) OnDeferred(id);
                else if (p && !Dev.Dummy.Owns(p)) DeferredCall.Send(id, p.OwnerId);
            }
            return;
        }
        // 保留した勝ちは「化物を退けること」が条件: 化物の側が勝てば消え、クルーが勝てば一緒に勝ち、
        // 退けた後も試合が続く時 (Check から) は、その時に保留した勝ちで終える。
        // 戦いの終わりに勝者の誰も生きていない結果は消える (誰が保留しているかは本人しか知らない = 狩るなら推理で)。
        // 生きている人がいれば、その結果の死んだ仲間 (第三陣営) も一緒に勝つ
        if (_deferred.Count > 0)
        {
            bool own = false;
            var kept = new List<GameResult>();
            foreach (var d in _deferred)
            {
                if (ReferenceEquals(d, r)) own = true;
                d.Winners.RemoveWhere(Flight.BattlePledge.IsAllied);
                foreach (var id in d.Winners) if (AliveForDeferred(id)) { kept.Add(d); break; }
            }
            _deferred.Clear();
            DeferredNotified.Clear();
            if (kept.Count == 0) { if (own) return; }
            else if (r.Draw || r.Team == Team.Impostor) { if (own) return; }
            else if (r.Team == Team.Crew) foreach (var d in kept) r.Winners.UnionWith(d.Winners);
            else
            {
                // 通そうとした保留が生き残りの条件で消えたら、残った保留で終える
                if (own && !kept.Contains(r)) { r = kept[0]; reason = _deferredReason; }
                // 第三陣営・単独の勝ち同士は一緒に勝つ (保留を通す時でも、後から来た勝ちを捨てない)
                foreach (var d in kept) if (!ReferenceEquals(d, r)) r.Winners.UnionWith(d.Winners);
            }
        }
        _pending = r;
        GameManager.Instance.RpcEndGame(reason, false);
    }

    // 保留した勝ちを通す時に生きているか (囚われは生きている扱い・棺から戻る)
    private static bool AliveForDeferred(byte id)
    {
        var p = GameData.Instance ? GameData.Instance.GetPlayerById(id) : null;
        return p != null && !p.Disconnected && (!p.IsDead || Captive.Is(id));
    }

    // 化物との戦いか、その前後の映像の途中
    internal static bool BattleBusy => Flight.Battle.Active || Flight.FilmKit.On || Flight.Voyage.On;
    // ホスト: 戦いの間に満たして保留している勝ち (満たした順・結果ごとに生き残りを見る)
    private static readonly List<GameResult> _deferred = new();
    private static readonly HashSet<byte> DeferredNotified = new(); // 字を出した人 (同じ勝ちを満たし続けても 1 回だけ)
    private static GameOverReason _deferredReason;
    internal static bool HasDeferred => _deferred.Count > 0;

    // ホスト → 満たした本人だけ: 勝ち条件を満たしたが、戦いが終わるまで待つ
    private static readonly RemoteCall<byte> DeferredCall = new("GameEnd.Deferred", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnDeferred(v));
    private static void OnDeferred(byte pid)
    {
        var lp = PlayerControl.LocalPlayer;
        if (lp && lp.PlayerId == pid) PortKit.Notice(new Text("GameEnd.DeferredWin"));
    }

    // ---- ホスト: 終了判定 (本編の CheckEndCriteria の代わり。第三陣営がいる試合だけ) ----

    internal static void Check()
    {
        // 毎 FixedUpdate 呼ばれるので、本編への問い合わせは間引きを通った後だけ
        long now = Environment.TickCount64;
        if (_pending != null || now < _nextCheckMs) return;
        _nextCheckMs = now + CheckIntervalMs;
        if (!AmongUsClient.Instance.AmHost || TutorialManager.InstanceExists || !GameData.Instance || !ShipStatus.Instance) return;
        // 戦いの間は人数・タスク・サボタージュで終えない (戦いが終わった後にもう一度数える)。保留した勝ちは戦いが終わったら通す
        if (BattleBusy) return;
        if (_deferred.Count > 0) { End(_deferred[0], _deferredReason); return; }

        // 時間切れのサボタージュは止めて片付ける (サボタージュで勝てないルールでも、警報を鳴らしたままにしない)
        if (SabotageExpired() && !Rules.GameRules.NoSabotageWin)
        {
            End(TeamResult(Team.Impostor), GameOverReason.ImpostorsBySabotage);
            return;
        }
        if (!Rules.GameRules.TaskWinBlocked() && GameManager.Instance.CheckTaskCompletion())
        {
            End(TeamResult(Team.Crew), GameOverReason.CrewmatesByTask);
            return;
        }
        if (Rules.GameRules.NoCountWin) return;
        var r = Decide(out var reason, out _);
        if (r != null) End(r, reason);
    }

    // 生き残りの数から勝者を決める (決まらなければ null)。info は確認用の内訳 (withInfo の時だけ作る)
    internal static GameResult Decide(out GameOverReason reason, out string info, bool withInfo = false)
    {
        reason = GameOverReason.ImpostorsByKill;
        if (Rules.SuddenDeath.Active)
        {
            info = null;
            return Rules.SuddenDeath.Decide();
        }
        var loversWin = Addons.Lovers.SoloResult();
        if (loversWin != null) { info = null; return loversWin; }
        int imp = 0, crew = 0, nk = 0, heldCrew = 0, heldKillers = 0;
        Killers.Clear();
        LiveFactions.Clear();
        var all = GameData.Instance.AllPlayers;
        // 先にキル役が生きている陣営を集める (キルしない仲間はその陣営が生きている間だけ陣営として数える)
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p == null || p.Disconnected || (p.IsDead && !Captive.Is(p.PlayerId))) continue;
            var role = RoleState.Of(p.PlayerId);
            if (role is { Team: Team.Neutral, IsKiller: true } && role.Faction != null) LiveFactions.Add(role.Faction);
        }
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            // 囚われの人は後で戻るので、生きている人として数える
            bool held = p != null && p.IsDead && Captive.Is(p.PlayerId);
            if (p == null || p.Disconnected || (p.IsDead && !held)) continue;
            var role = RoleState.Of(p.PlayerId);
            string killer = TestKillers.Contains(p.PlayerId) ? "test"
                : role is { Team: Team.Neutral } && role.Faction != null && LiveFactions.Contains(role.Faction) ? role.Faction : null;
            if (killer != null)
            {
                Killers.TryGetValue(killer, out int c);
                Killers[killer] = c + 1;
                nk++;
                if (held && Captive.HeldFast(p.PlayerId)) heldKillers++;
            }
            else if (IsImpostor(p)) imp++;
            else
            {
                crew++;
                if (held && Captive.HeldFast(p.PlayerId)) heldCrew++; // 囚えた人が倒れた後は、まもなく戻るので自由な人と同じに見る
            }
        }
        info = !withInfo ? null : $"imp={imp} crew={crew} killers=[{string.Join(",", Killers.Select(k => $"{k.Key}:{k.Value}"))}]";

        // 残っているキル役が全員囚われている: 誰も倒せないので、囚われのクルーと同じに数える
        // (囚えた人が倒れた後は、戻ってくるキル役として数える)
        if (imp > 0 && nk > 0 && heldKillers == nk)
        {
            crew += nk;
            heldCrew += nk;
            nk = 0;
        }
        if (nk == 0)
        {
            if (crew == 0 && imp == 0) return new GameResult();
            // 囚われでないクルーが 1 人もいなければ、囚われの人が何人いてもインポスターの勝ち (戻せる人がいない)
            if (imp > 0 && heldCrew > 0 && crew == heldCrew) return Addons.Lovers.BlocksImpostorCount(imp) ? null : TeamResult(Team.Impostor);
            if (crew <= imp) return Addons.Lovers.BlocksImpostorCount(imp) ? null : TeamResult(Team.Impostor);
            // インポスターの居ない試合 (0 人で始めた) は数では終わらない (タスクか第三陣営で終わる)
            if (imp == 0 && NoImpostorGame()) return Neutral.Survivor.EndResult();
            if (imp == 0)
            {
                reason = GameOverReason.CrewmatesByVote;
                return TeamResult(Team.Crew);
            }
            return null;
        }
        if (imp > 0 || crew > nk || Killers.Count != 1) return null;

        string id = Killers.Keys.First();
        if (Addons.Lovers.BlocksFactionCount(id, Killers[id])) return null;
        return FactionResult(id);
    }

    // インポスターが 1 人も配られていない試合か (死んだ人・抜けた人も含めて見る)
    // 本編の終わりの判定の前置きごとに呼ばれるので、答えは 0.5 秒使い回す
    private static IntPtr _noImpData;
    private static long _noImpUntil;
    private static bool _noImp;
    internal static void ForgetImpostorCount() => _noImpUntil = 0; // 役職が替わった時
    internal static bool NoImpostorGame()
    {
        var gd = GameData.Instance;
        if (!gd) return false;
        long now = Environment.TickCount64;
        if (gd.Pointer == _noImpData && now < _noImpUntil) return _noImp;
        _noImpData = gd.Pointer;
        _noImpUntil = now + 500;
        return _noImp = NoImpostorGameNow(gd);
    }

    private static bool NoImpostorGameNow(GameData gd)
    {
        var all = gd.AllPlayers;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p != null && p.Role && p.Role.IsImpostor) return false;
        }
        return all.Count > 0;
    }

    // 第三陣営の陣営の勝ち: その陣営の全員 (死んだ人も) と、その陣営と一緒に勝つ役職
    internal static GameResult FactionResult(string faction)
    {
        var r = new GameResult { Role = Registry.Roles.FirstOrDefault(x => x.Id == faction) ?? Registry.Roles.FirstOrDefault(x => x.Faction == faction) };
        foreach (var role in RoleState.All)
        {
            if (Flight.BattlePledge.Forfeit(role.PlayerId)) continue; // 化物に与して連れて行かれた
            if (role.Faction == faction || role.WinsWithFaction == faction) r.Winners.Add(role.PlayerId);
        }
        foreach (byte pid in TestKillers) r.Winners.Add(pid);
        return r;
    }

    private static readonly HashSet<string> LiveFactions = new();

    private static bool IsImpostor(NetworkedPlayerInfo p)
    {
        var rb = p.Role;
        return rb && rb.IsImpostor;
    }

    // 陣営の勝ち: その陣営の全員 (死んだ人も)。第三陣営は入れない。
    // 別の陣営と勝つ役職 (マッドメイトなど) は、その陣営の勝ちの時だけ入れる
    internal static GameResult TeamResult(Team team)
    {
        var r = new GameResult { Team = team };
        var all = GameData.Instance.AllPlayers;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p == null || p.Disconnected) continue;
            // 化物を退けた後: 化物に与した人 (眷属も) は勝ち筋を捨てて連れて行かれた
            if (Flight.BattlePledge.Forfeit(p.PlayerId)) continue;
            var role = RoleState.Of(p.PlayerId);
            // 戦いの間に化物の取引に応じた眷属は、役職によらずインポスターと勝つ
            if (Flight.BattleKin.Is(p.PlayerId))
            {
                if (team == Team.Impostor) r.Winners.Add(p.PlayerId);
                continue;
            }
            if (role?.WinsWithTeam != null)
            {
                if (role.WinsWithTeam == team) r.Winners.Add(p.PlayerId);
                continue;
            }
            if (role != null && (role.Team == Team.Neutral || role.WinsWithFaction != null)) continue;
            if (IsImpostor(p) == (team == Team.Impostor)) r.Winners.Add(p.PlayerId);
        }
        return r;
    }

    // 酸素・原子炉 (各マップの同じ役目の物) の時間切れ。システムの取り出しは船ごとに 1 回
    private static bool SabotageExpired()
    {
        var ship = ShipStatus.Instance;
        if (_ship != ship.Pointer)
        {
            _ship = ship.Pointer;
            _lifeSupp = null;
            _critical = null;
            var sys = ship.Systems;
            if (sys.ContainsKey(SystemTypes.LifeSupp)) _lifeSupp = sys[SystemTypes.LifeSupp].TryCast<LifeSuppSystemType>();
            foreach (var t in CriticalSystems)
            {
                if (!sys.ContainsKey(t)) continue;
                _critical = sys[t].TryCast<ICriticalSabotage>();
                break;
            }
        }
        if (_lifeSupp != null && _lifeSupp.Countdown <= 0f)
        {
            _lifeSupp.Countdown = LifeSuppSystemType.CountdownStopped;
            return true;
        }
        if (_critical != null && _critical.Countdown <= 0f)
        {
            _critical.ClearSabotage();
            return true;
        }
        return false;
    }

    // ---- ホスト: 終わる直前に結果を配る (本編の判定で終わる時もここを通る) ----

    // 自動の終わりを止めている (ホストの設定・テスト用の noend)
    internal static bool Held => Commands.HostSettings.NoGameEnd || Bridge.LobbyCommands.NoGameEnd;

    // 本編が出した終わりを通すか (MRP が決めた終わりは常に通す)
    internal static bool Allows(GameOverReason reason)
    {
        if (_pending != null) return true;
        if (GameEnd.Held) return false;
        if (Rules.GameRules.NoSabotageWin && reason is GameOverReason.ImpostorsBySabotage) return false;
        if (Rules.GameRules.NoCountWin && reason is GameOverReason.ImpostorsByKill or GameOverReason.ImpostorsByVote or GameOverReason.CrewmatesByVote) return false;
        if (!RoleState.AnyNeutral) return true;
        return reason switch
        {
            // 人数での勝ちは本編の数え方 (第三陣営をクルーとして数える) なので止め、Check の判定に任せる
            GameOverReason.ImpostorsByKill or GameOverReason.ImpostorsByVote or GameOverReason.CrewmatesByVote => false,
            _ => true,
        };
    }

    internal static void Announce(GameOverReason reason)
    {
        if (_announced) return;
        _announced = true;
        var r = _pending ?? FromReason(reason);
        r.Reason = reason;
        if (!r.Draw)
        {
            foreach (var a in RoleState.All.Cast<Assignable>().Concat(RoleState.AllAddons))
            {
                if (a is not IWinOverride o) continue;
                try
                {
                    var nr = o.OverrideWin(r);
                    if (nr != null) { nr.Reason = reason; r = nr; break; }
                }
                catch (Exception e) { Plugin.Logger.LogError($"{a.Id}.OverrideWin: {e}"); }
            }
        }
        _pending = r;
        Plugin.Logger.LogInfo($"end reason={reason}");
        foreach (var role in RoleState.All)
        {
            if (r.Draw || r.Winners.Contains(role.PlayerId)) continue;
            try
            {
                if (role.AlsoWins(r)) r.Winners.Add(role.PlayerId);
            }
            catch (Exception e) { Plugin.Logger.LogError($"{role.Id}.AlsoWins: {e}"); }
        }
        // 横取り: 条件を満たした人がいれば、その人たちだけの勝ちにする
        if (!r.Draw)
        {
            var thieves = new List<RoleBase>();
            foreach (var role in RoleState.All)
            {
                try
                {
                    if (role.StealsWin(r)) thieves.Add(role);
                }
                catch (Exception e) { Plugin.Logger.LogError($"{role.Id}.StealsWin: {e}"); }
            }
            var addonThieves = new List<byte>();
            foreach (var addon in RoleState.AllAddons)
            {
                try
                {
                    if (addon.StealsWin(r) && !addonThieves.Contains(addon.PlayerId)) addonThieves.Add(addon.PlayerId);
                }
                catch (Exception e) { Plugin.Logger.LogError($"{addon.Id}.StealsWin: {e}"); }
            }
            if (thieves.Count > 0 || addonThieves.Count > 0)
            {
                r.Winners.Clear();
                r.Team = null;
                r.Role = thieves.Count > 0 ? thieves[0] : RoleState.Of(addonThieves[0]);
                foreach (var t in thieves)
                {
                    r.Winners.Add(t.PlayerId);
                    var with = t.StealsWith;
                    if (with != null) foreach (var id in with) r.Winners.Add(id);
                }
                foreach (var id in addonThieves) r.Winners.Add(id);
                // 奪った勝ちに乗る役職 (キューピッドなど) をもう一度見る
                foreach (var role in RoleState.All)
                {
                    if (r.Winners.Contains(role.PlayerId)) continue;
                    try
                    {
                        if (role.AlsoWins(r)) r.Winners.Add(role.PlayerId);
                    }
                    catch (Exception e) { Plugin.Logger.LogError($"{role.Id}.AlsoWins: {e}"); }
                }
            }
        }
        if (!r.Draw)
            foreach (var role in RoleState.All)
            {
                try { r.Winners.RemoveWhere(id => role.BlocksWinOf(id, r)); }
                catch (Exception e) { Plugin.Logger.LogError($"{role.Id}.BlocksWinOf: {e}"); }
            }
        if (!r.Draw)
        {
            foreach (var addon in RoleState.AllAddons)
            {
                try
                {
                    if (!r.Winners.Contains(addon.PlayerId) && addon.AlsoWins(r)) r.Winners.Add(addon.PlayerId);
                }
                catch (Exception e) { Plugin.Logger.LogError($"{addon.Id}.AlsoWins: {e}"); }
            }
            foreach (var addon in RoleState.AllAddons)
            {
                try
                {
                    if (addon.LosesWin(r)) r.Winners.Remove(addon.PlayerId);
                }
                catch (Exception e) { Plugin.Logger.LogError($"{addon.Id}.LosesWin: {e}"); }
            }
        }
        r.Winners.RemoveWhere(Spectate.IsWatching); // 観戦の人は勝敗に入らない

        Result.Send(r);
        Accept(r);
    }

    private static readonly RemoteCall<GameResult> Result = new("GameEnd.Result", Route.HostToAll,
        (w, r) =>
        {
            w.Write((byte)(r.Draw ? 3 : r.Team == Team.Crew ? 1 : r.Team == Team.Impostor ? 2 : 0));
            w.WritePacked(r.Role == null ? -1 : Registry.Roles.FindIndex(x => x.Id == r.Role.Id));
            w.Write((byte)r.Winners.Count);
            foreach (byte pid in r.Winners) w.Write(pid);
        },
        reader =>
        {
            var r = new GameResult();
            int team = reader.ReadByte();
            if (team == 1) r.Team = Team.Crew;
            else if (team == 2) r.Team = Team.Impostor;
            else if (team == 3) r.Draw = true;
            int idx = reader.ReadPackedInt32();
            if (idx >= 0 && idx < Registry.Roles.Count) r.Role = Registry.Roles[idx];
            int n = reader.ReadByte();
            for (int i = 0; i < n; i++) r.Winners.Add(reader.ReadByte());
            return r;
        },
        (_, r) => Accept(r));

    private static GameResult FromReason(GameOverReason reason) => reason switch
    {
        GameOverReason.CrewmatesByVote or GameOverReason.CrewmatesByTask or GameOverReason.ImpostorDisconnect
            or GameOverReason.HideAndSeek_CrewmatesByTimer => TeamResult(Team.Crew),
        _ => TeamResult(Team.Impostor),
    };

    private static void Accept(GameResult r)
    {
        Last = r;
        var lp = PlayerControl.LocalPlayer;
        LocalWon = lp && r.Winners.Contains(lp.PlayerId);
        LocalNeutral = RoleState.Local?.Team == Team.Neutral;
        LocalSpectating = lp && Spectate.IsWatching(lp.PlayerId);
        _localColor = RoleState.Local?.ShownColor;
        UI.EpithetEnd.Capture(r);
        Plugin.Logger.LogInfo($"win: draw={r.Draw} team={r.Team?.ToString() ?? "-"} role={r.Role?.Id ?? "-"} winners=[{string.Join(",", r.Winners)}] localWon={LocalWon}");
    }

    // ---- 全員: 終了画面の勝者を差し替える ----

    // 終了画面の場面では試合の情報が消えているので、試合が終わった瞬間に勝者の写しを作っておく
    private static Il2CppSystem.Collections.Generic.List<CachedPlayerData> _winners;

    internal static void CaptureWinners()
    {
        _winners = null;
        if (Last == null || !GameData.Instance) return;
        _winners = new Il2CppSystem.Collections.Generic.List<CachedPlayerData>();
        var all = GameData.Instance.AllPlayers;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p != null && Last.Winners.Contains(p.PlayerId)) _winners.Add(new CachedPlayerData(p));
        }
    }

    internal static void ApplyWinners()
    {
        if (Last == null || _winners == null) return;
        EndGameResult.CachedWinners = _winners;
        _winners = null;
    }

    internal static void ApplyText(EndGameManager egm)
    {
        if (Last == null || !egm) return;
        if (Last.Draw)
        {
            egm.WinText.text = new Text("GameEnd.GameAborted");
            egm.WinText.color = Color.white;
            egm.BackgroundBar.material.color = Color.gray;
            AddSubText(egm, new Text("GameEnd.TheHostEndedTheGame"), Color.gray);
            return;
        }
        if (LocalSpectating) { ApplySpectatorText(egm); return; }
        if (Last.Role == null && !LocalNeutral) return; // 陣営の勝ちでクルー / インポスターから見る時は本編の表示が合っている

        var color = Last.Role != null ? RoleDisplay.ParseColor(Last.Role.Color)
            : LocalWon && _localColor != null ? RoleDisplay.ParseColor(_localColor) : Palette.ImpostorRed;
        egm.WinText.text = LocalWon ? new Text("GameEnd.Victory") : new Text("GameEnd.Defeat");
        egm.WinText.color = LocalWon || Last.Role != null ? color : Palette.ImpostorRed;
        if (Last.Role == null) return;

        egm.BackgroundBar.material.color = color;
        AddSubText(egm, new Text("GameEnd.RoleWins").With("name", Last.Role.Name).ToString(), color);
    }

    private static readonly Color NeutralYellow = new Color32(255, 214, 64, 255);

    // 観戦の人には勝ち負けでなく、どちらが勝ったかを出す。色は陣営の色 (第三陣営はまとめて黄色)
    private static void ApplySpectatorText(EndGameManager egm)
    {
        Color color;
        string text;
        if (Last.Role != null)
        {
            color = NeutralYellow;
            text = new Text("GameEnd.RoleWins").With("name", Last.Role.Name).ToString();
        }
        else if (Last.Team == Team.Impostor)
        {
            color = Palette.ImpostorRed;
            text = new Text("GameEnd.ImpostorsWin");
        }
        else
        {
            color = Palette.CrewmateBlue;
            text = new Text("GameEnd.CrewmatesWin");
        }
        egm.WinText.text = text;
        egm.WinText.color = color;
        egm.BackgroundBar.material.color = color;
        // 「勝利」の 2 文字より長いので、左上の結果の一覧 (右端 x≈-2.1) にかからない大きさへ縮める
        var tr = egm.WinText.transform;
        float half = egm.WinText.GetPreferredValues(text).x * 0.5f * tr.localScale.x;
        tr.localScale *= half > 0f ? Math.Min(0.7f, 1.9f / half) : 0.7f;
        AddSubText(egm, new Text("GameEnd.Spectating"), Color.gray, 0.7f);
    }

    // 観戦の人には本編の勝ち / 負けの曲の代わりに、見ていた中継が途切れる音を鳴らす
    internal static void ApplySpectatorSound(EndGameManager egm)
    {
        if (!LocalSpectating || Last == null || Last.Draw || !egm) return;
        var sm = SoundManager.Instance;
        if (!sm) return;
        if (egm.CrewStinger) sm.StopSound(egm.CrewStinger);
        if (egm.ImpostorStinger) sm.StopSound(egm.ImpostorStinger);
        if (egm.DisconnectStinger) sm.StopSound(egm.DisconnectStinger);
        var clip = Fx.Hearing.Clip("spectate_end");
        if (clip) sm.PlaySound(clip, false, 1f, sm.SfxChannel);
        Plugin.Logger.LogInfo($"end sound: spectator clip={(bool)clip}");
    }

    // 勝ち負けの文字の下に足した行を、左上の結果の一覧に掛からないようにずらす (一覧を置いた後に呼ぶ)
    internal static void AvoidSummary(EndGameManager egm)
    {
        if (!egm || !egm.WinText) return;
        var parent = egm.WinText.transform.parent;
        for (int i = 0; i < parent.childCount; i++)
        {
            var ch = parent.GetChild(i);
            if (ch.name != "MrpWinner") continue;
            float shift = Menu.EndSummary.Avoid(egm, ch.GetComponent<TMPro.TextMeshPro>());
            if (shift > 0f) Plugin.Logger.LogInfo($"end sub text shifted {shift:F2}");
        }
    }

    // 勝ち負けの文字の下に小さく 1 行足す
    private static void AddSubText(EndGameManager egm, string text, Color color, float scale = 0.45f)
    {
        var sub = UnityEngine.Object.Instantiate(egm.WinText.gameObject, egm.WinText.transform.parent);
        sub.name = "MrpWinner";
        sub.transform.localPosition = egm.WinText.transform.localPosition + new Vector3(0f, -0.9f, 0f);
        sub.transform.localScale = egm.WinText.transform.localScale * scale;
        var tmp = sub.GetComponent<TMPro.TextMeshPro>();
        tmp.text = text;
        tmp.color = color;
    }
}

[HarmonyPatch(typeof(LogicGameFlowNormal), nameof(LogicGameFlowNormal.CheckEndCriteria))]
internal static class CheckEndCriteriaPatch
{
    public static bool Prefix()
    {
        if (GameEnd.Held) return false;
        // 終わり方を止めるルールの試合も MRP の判定で見る (本編の判定は終わり方ごとに止められない)
        if (!RoleState.AnyNeutral && !Rules.GameRules.EndRuleOn && !GameEnd.NoImpostorGame() && !Captive.Any && !GameEnd.BattleBusy && !GameEnd.HasDeferred) return true;
        GameEnd.Check();
        return false;
    }
}

// 本編は会議を開く前などに「死者の数で試合が終わっているか」を見て、終わっていれば会議を断る。
// 第三陣営がいる試合では本編の数え方 (第三陣営をクルーとして数える) が合わないので、MRP の判定で答える
[HarmonyPatch(typeof(LogicGameFlowNormal), nameof(LogicGameFlowNormal.IsGameOverDueToDeath))]
internal static class GameOverDueToDeathPatch
{
    public static bool Prefix(ref bool __result)
    {
        bool held = GameEnd.Held || Rules.GameRules.NoCountWin || GameEnd.BattleBusy; // 戦いの間は数で終えない (戦いの後に数え直す)
        if (!RoleState.AnyNeutral && !held && !GameEnd.NoImpostorGame() && !Captive.Any) return true;
        __result = !held && GameData.Instance && GameEnd.Decide(out _, out _) != null;
        return false;
    }
}

// 試合の終わりは必ずここを通る。第三陣営がいる試合では勝者を配ってから終わらせる。
// 本編の数え方が合わない終わりは上の問いの側で起きないようにしてあるので、ここで止めるのは取りこぼしの安全網
[HarmonyPatch(typeof(GameManager), nameof(GameManager.RpcEndGame))]
internal static class RpcEndGamePatch
{
    public static bool Prefix([HarmonyArgument(0)] GameOverReason endReason)
    {
        if (!AmongUsClient.Instance.AmHost || !Options.GameModeSwitch.IsNormal) return true;
        if (!GameEnd.Allows(endReason))
        {
            if (GameEnd.Blocked++ == 0) Plugin.Logger.LogInfo($"end blocked: {endReason}");
            return false;
        }
        // 第三陣営がいない試合は本編の判定のまま。廃村など MRP が決めた終わりは常に配る
        // (化物の取引に応じた眷属がいれば配る。本編の判定では体の陣営で勝者を決めるので、クルーと一緒に勝ってしまう)
        if (!RoleState.AnyNeutral && Flight.BattleKin.KinId == 255 && !GameEnd.Decided && !GameEnd.AnyOverride) return true;
        try { GameEnd.Announce(endReason); }
        catch (Exception e) { Plugin.Logger.LogError($"win announce: {e}"); }
        return true;
    }
}

[HarmonyPatch(typeof(AmongUsClient), "OnGameEnd")]
internal static class OnGameEndPatch
{
    public static void Postfix()
    {
        if (Options.GameModeSwitch.IsNormal) GameEnd.CaptureWinners();
    }
}

// 本編の勝ち / 負けの曲は SetEverythingUp の後、Start の中で鳴り始めるので、差し替えは Start の後で
[HarmonyPatch(typeof(EndGameManager), nameof(EndGameManager.Start))]
internal static class EndSoundPatch
{
    public static void Postfix(EndGameManager __instance)
    {
        try { GameEnd.ApplySpectatorSound(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"end sound: {e.Message}"); }
    }
}

[HarmonyPatch(typeof(EndGameManager), "SetEverythingUp")]
internal static class EndScreenPatch
{
    public static void Prefix() => GameEnd.ApplyWinners();

    public static void Postfix(EndGameManager __instance)
    {
        try { GameEnd.ApplyText(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"end screen: {e.Message}"); }
        // 結果の一覧を先に置く (二つ名の見出しは一覧の右端を見てよける)
        try { Menu.EndSummary.Show(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"end summary: {e.Message}"); }
        try { GameEnd.AvoidSummary(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"end sub text: {e.Message}"); }
        try { UI.EpithetEnd.Show(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"end epithet: {e.Message}"); }
        try { Menu.MatchReplay.EndButton(__instance); }
        catch (Exception e) { Plugin.Logger.LogWarning($"end replay button: {e.Message}"); }
    }
}

// 第三陣営のタスクはクルーのタスク勝利に数えない (偽のタスク)。数え直しの直前に、その人の役職の印を外す
// (死ぬと本編の役職が幽霊に入れ替わって印が戻るので、毎回外す)。
// 数えるタスクが 0 個 (クルー以外が第三陣営だけ) になると、本編は 0 ≦ 0 でタスク完了とみなして終わらせる。
// その判定は会議の前・投票の後など何か所もあり (呼び出し元に埋め込まれていてパッチが届かない所もある)、
// どれもこの合計を読むので、その時は合計を 1 (誰も終えられない分) にしておく
[HarmonyPatch(typeof(GameData), nameof(GameData.RecomputeTaskCounts))]
internal static class NeutralTaskPatch
{
    public static void Prefix()
    {
        // 前の役職で外した印を戻す (第三陣営からクルーへ替わっても、本編の役職が同じなら入れ物が作り直されず、数えないままになる)
        foreach (var role in RoleState.All)
        {
            if (!role.TasksCount || !role.Player) continue;
            var rb = role.Player.Data?.Role;
            if (rb && rb.TeamType == RoleTeamTypes.Crewmate) rb.TasksCountTowardProgress = true;
        }
        foreach (var role in RoleState.All)
        {
            if (role.TasksCount || !role.Player) continue;
            var rb = role.Player.Data?.Role;
            if (rb) rb.TasksCountTowardProgress = false;
        }
        foreach (var addon in RoleState.AllAddons)
        {
            if (addon.TasksCount || !addon.Player) continue;
            var rb = addon.Player.Data?.Role;
            if (rb) rb.TasksCountTowardProgress = false;
        }
        foreach (var role in RoleState.All)
        {
            var ids = role.IgnoresTasksOf;
            if (ids == null) continue;
            foreach (var id in ids)
            {
                var rb = PortKit.ById(id)?.Data?.Role;
                if (rb) rb.TasksCountTowardProgress = false;
            }
        }
    }

    public static void Postfix(GameData __instance)
    {
        if (RoleState.AnyNeutral && __instance.TotalTasks == 0) __instance.TotalTasks = 1;
    }
}

