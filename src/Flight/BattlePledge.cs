using System.Collections.Generic;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 与する / 己の道: 化物との戦いが始まった時、生きている敵 (インポスター・マッドメイト・キルで勝つ第三陣営。化物の本人を除く) の各自が、
// 化物に与するか、自分の勝ち筋を守るかを選ぶ。答えは本人にしか見えず、誰が選んだかは誰にも出さない。
//   与した人: 化物が勝てば一緒に勝つ (自分の勝ち筋は捨てる)。退けられたら化物と一緒に連れて行かれる (体を残さず死ぬ)。
//             眷属と同じ根の侵食・窓のヘドロを仕掛けられる。1 人ごとに化物は傷を受けにくく (ホストが割り引く)、技の待ちが短くなる。
//   己の道:   化物の勝ちを分け合わない (インポスターでも負け)。退けた後も残り、試合を続ける。
// 答えなければ、もともとインポスターと勝つ人 (インポスター・マッドメイト) は与する・第三陣営は己の道
// 化物を退けた時、己の道の敵が 1 人も残っていなければ、その場でクルーの勝ち。
// 聞いた人は全員の端末が戦いの始まりに同じように数える (役職は全員が知っている)。与した人はホストと本人だけが知っている。
// 眷属 (棺の中の取引に応じた人) は与した人と同じ扱い
internal static class BattlePledge
{
    internal static float AnswerSec = 20f;   // 答えるまでの秒 (過ぎたら DefaultSide)
    internal static float HpPer = 0.10f;     // 与した 1 人ごとの化物の耐久 (傷を 1/(1 + n × これ) にする)
    internal static float WaitPer = 0.05f;   // 与した 1 人ごとに縮める化物の技の待ち
    private const float WaitFloor = 0.8f;    // 待ちの倍率の下限 (ホストの確かめの余白と同じ)

    private const byte None = 0, Sided = 1, Own = 2, Waiting = 3;

    // 全員: 戦いの始まりに生きていた敵 (聞いた人)
    private static readonly HashSet<byte> Asked = new();
    // ホスト: 与した人 (眷属は BattleKin が持つ)
    private static readonly HashSet<byte> Allied = new();
    private static bool _repelled;            // 全員: この試合で化物を退けた (与した人は勝ち筋を捨てて連れて行かれる)
    private static bool _resolved;            // 全員: 退けた後の始末を、その時のホストが済ませた
    private static readonly RemoteCall<byte> ResolvedCall = new("Pledge.Resolved", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, _) => _resolved = true);
    private static byte _local;               // 本人の答え
    private static double _endsAt = -1;       // 本人: 答えの期限
    private static byte _abyss = 255;
    private static Lifespan _match;
    internal static string Last = "-";        // 確認用

    // 化物の技の待ちの倍率 (ホストと化物の本人で使う・ほかの端末では 1)
    internal static float WaitMul { get; private set; } = 1f;

    // 本人 → ホスト: 与する
    private static readonly RemoteCall<byte> AnswerCall = new("Pledge.Answer", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, _) => HostAnswer(s), perSecond: 2);
    // ホスト → 本人だけ: 与したのを受けた
    private static readonly RemoteCall<byte> BoundCall = new("Pledge.Bound", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnBound(v));
    // 本人 → 新しいホスト: 与した (または与すると答えて返事を待っている) と名乗り直す
    private static readonly RemoteCall<byte> ClaimCall = new("Pledge.Claim", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, _) => HostClaim(s), perSecond: 1);
    // ホスト → 化物の本人だけ: 技の待ちの倍率 (百分率)
    private static readonly RemoteCall<byte> MightCall = new("Pledge.Might", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnMight(v));

    private static void Ensure()
    {
        if (ReferenceEquals(_match, RoleState.Match)) return;
        _match = RoleState.Match;
        _match.OnRelease(() =>
        {
            Asked.Clear();
            Allied.Clear();
            _repelled = _resolved = false;
            _local = None;
            _endsAt = -1;
            _abyss = 255;
            WaitMul = 1f;
            DropButtons();
            _match = null;
        });
    }

    // この試合で戦いが始まったことがあるか (全員の端末で同じ)
    internal static bool Started => _abyss != 255;

    // 聞く相手: 化物の本人でない、生きている敵
    private static bool Eligible(PlayerControl p, byte abyss)
    {
        if (!p || p.Data == null || p.Data.Disconnected || p.Data.IsDead || p.PlayerId == abyss || Spectate.IsWatching(p.PlayerId)) return false;
        if (PortKit.IsImpostor(p)) return true;
        var role = RoleState.Of(p);
        return role != null && (role.WinsWithTeam == Team.Impostor || role is { Team: Team.Neutral, IsKiller: true });
    }

    // 答えなかった時に与するか: もともと化物と同じ陣営で勝つ人は、見落としただけで味方の勝ちに負けないようにする
    private static bool DefaultSide(PlayerControl p) => p && (PortKit.IsImpostor(p) || RoleState.Of(p)?.WinsWithTeam == Team.Impostor);

    // キルで試合を続けられる敵か (退けた後に「己の道の敵が残っているか」を数える)
    private static bool Hostile(PlayerControl p) =>
        PortKit.IsImpostor(p) || RoleState.Of(p) is { Team: Team.Neutral, IsKiller: true };

    // ---- 全員: 戦いの始まりと終わり ----

    internal static void OnStart(byte abyss)
    {
        Ensure();
        Asked.Clear();
        Allied.Clear();
        _repelled = _resolved = false;
        _abyss = abyss;
        WaitMul = 1f;
        DropButtons();
        foreach (var p in PlayerControl.AllPlayerControls)
            if (Eligible(p, abyss)) Asked.Add(p.PlayerId);
        var lp = PlayerControl.LocalPlayer;
        _local = None;
        _endsAt = -1;
        if (lp && Asked.Contains(lp.PlayerId) && !lp.isDummy)
        {
            _seenAt = -1;
            _endsAt = FlightWire.Mono() + AnswerSec; // 選べることは戦いの始まりの知らせ (Battle.StartText) が一緒に伝える
        }
        Last = $"asked {Asked.Count}";
        Plugin.Logger.LogInfo($"pledge: asked [{string.Join(",", Asked)}]");
    }

    internal static void OnBattleEnd(bool repelled)
    {
        if (repelled) _repelled = true;
        WaitMul = 1f;
        if (_endsAt >= 0) { _endsAt = -1; _local = Own; }
        if (_local == Waiting) _local = Own; // 返事が届く前に終わった
        DropButtons();
    }

    // ---- 読む口 ----

    // ホスト: 化物に与した人 (眷属を含む)
    internal static bool IsAllied(byte pid) => pid != 255 && (Allied.Contains(pid) || BattleKin.Is(pid));
    // ホスト: 聞かれて与さなかった人 (化物の勝ちを分け合わない)
    internal static bool IsOwnPath(byte pid) => Asked.Contains(pid) && !IsAllied(pid);
    // ホスト: 根とヘドロを仕掛けてよいか
    internal static bool CanBlight(byte pid) => Battle.Active && IsAllied(pid);
    // 本人: 根とヘドロを仕掛けられる
    internal static bool LocalCanBlight => BattleKin.LocalIs || _local == Sided;
    // 本人: 与するかを聞かれていて、まだ答えていない
    internal static bool LocalAsked => _endsAt >= 0;
    // ホスト: 退けた後、与した人は勝ちに入らない
    internal static bool Forfeit(byte pid) => _repelled && IsAllied(pid);

    private static int Count => Allied.Count + (BattleKin.KinId != 255 ? 1 : 0);
    // ホスト: 化物が受ける傷の割り引き (耐久 +10% / 人と同じ)
    internal static float HpDiv => 1f + HpPer * Count;

    // ---- ホスト ----

    private static void HostAnswer(PlayerControl sender)
    {
        if (!sender || !Battle.Active || !Asked.Contains(sender.PlayerId)) return;
        // 答える前に倒れたインポスターも、与したと数える (倒れた時に聞かれていなければ、化物の勝ちに入るのと同じ)
        if (!PortKit.Alive(sender) && !DefaultSide(sender)) return;
        if (!Allied.Add(sender.PlayerId)) return;
        byte who = sender.PlayerId;
        Rewind.Undo(_ => { Allied.Remove(who); HostRecalc(); });
        Last = $"sided {sender.PlayerId}";
        Plugin.Logger.LogInfo($"pledge: {sender.PlayerId} sided with the monster");
        HostRecalc();
        if (sender.AmOwner) OnBound(sender.PlayerId);
        else if (!Dev.Dummy.Owns(sender)) BoundCall.Send(sender.PlayerId, sender.OwnerId);
    }

    // 名乗り直し: 前のホストが受けていなかった答えもここで受ける (どちらも「与する」)。
    // 戦いの後 (退く映像の間・退けた後の試合) も受ける: 連れて行く相手と、勝ちから外す相手を新しいホストが知るため
    private static void HostClaim(PlayerControl sender)
    {
        Ensure();
        if (!sender || !Asked.Contains(sender.PlayerId)) return;
        if (Battle.Active && PortKit.Alive(sender)) { HostAnswer(sender); return; }
        if (!Allied.Add(sender.PlayerId)) return;
        Last = $"claimed {sender.PlayerId}";
        Plugin.Logger.LogInfo($"pledge: {sender.PlayerId} claimed after host change");
    }

    // ホスト: 与した人数が変わった (眷属が応じた時も)。化物の本人へ技の待ちを送る
    internal static void HostRecalc()
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || !Battle.Active) return;
        WaitMul = Mathf.Max(WaitFloor, 1f - WaitPer * Count);
        byte pct = (byte)Mathf.RoundToInt(WaitMul * 100f);
        var abyss = PortKit.ById(Battle.AbyssId);
        if (!abyss || abyss.AmOwner) return;
        if (!Dev.Dummy.Owns(abyss)) MightCall.Send(pct, abyss.OwnerId);
    }

    private static void OnMight(byte pct)
    {
        if (!Battle.LocalIsAbyss) return;
        WaitMul = Mathf.Clamp(pct / 100f, WaitFloor, 1f);
    }

    // 化物が勝った (時間切れ・船体 0): インポスター陣営の勝ちから己の道の人を除き、与した人 (第三陣営・眷属も) を足す。
    // 陣営は Impostor のまま (保留した勝ちは「化物が勝てば消える」で見分ける)
    internal static GameResult MonsterResult()
    {
        var r = GameEnd.TeamResult(Team.Impostor);
        r.Winners.RemoveWhere(IsOwnPath);
        foreach (var id in Allied) r.Winners.Add(id);
        if (BattleKin.KinId != 255) r.Winners.Add(BattleKin.KinId);
        return r;
    }

    // 化物を退けた (映像の後・映像が無ければ戦いの終わりに。囚われを戻す前): 与した人を連れて行き、
    // 己の道の敵が残っていなければクルーの勝ち
    internal static void HostRepelled(byte abyss)
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || _resolved) return;
        ResolvedCall.Send(0);
        _resolved = true; // 退けた印 (_repelled) は全員が戦いの終わり (Battle.End) で立てている
        var taken = new List<byte>(Allied);
        if (BattleKin.KinId != 255) taken.Add(BattleKin.KinId);
        foreach (var id in taken)
        {
            if (Captive.Is(id)) { Captive.HostKeep(id); continue; } // 棺ごと連れて行かれる (戻さない)
            var p = PortKit.ById(id);
            if (PortKit.Alive(p)) PortKit.HostVanish(p, p, PortKit.Harm.Fated);
        }
        // 棺の中の敵も数える (退けると棺から戻ってくる・ほかの勝ちの判定も囚われを生きている扱いにする)
        int left = 0;
        foreach (var p in PlayerControl.AllPlayerControls)
            if ((PortKit.Alive(p) || (p && Captive.Is(p.PlayerId))) && p.PlayerId != abyss && !IsAllied(p.PlayerId) && Hostile(p)) left++;
        Last = $"repelled taken={taken.Count} left={left}";
        Plugin.Logger.LogInfo($"pledge: {Last}");
        if (left == 0) GameEnd.WinTeamBySabotage(Team.Crew);
    }

    // ---- 全員 ----

    // 戦いの間だけでなく、退けた後も試合の終わりまで名乗り直す (連れて行かれた人を勝ちから外すため)
    internal static void OnHostChanged()
    {
        var c = AmongUsClient.Instance;
        if (!c) return;
        // 退く映像の終わり際に前のホストが落ちた: 映像はもう終わっているので、残った始末 (元のマップへ戻す・連れて行く) は自分がする。
        // 船は、囚われの人が戻る前に戻す。連れて行くのは、与した人の名乗り直しが届いてから
        if (c.AmHost && LeftOver)
        {
            Plugin.Logger.LogInfo("pledge: finishing after host change");
            ShipSwap.HostEnd();
            BattleAftermath.Hold(FlightWire.Mono() + ClaimWait);
            PortKit.After(ClaimWait, () => { if (AmongUsClient.Instance.AmHost && LeftOver) HostRepelled(_abyss); });
        }
        if (Asked.Count == 0) return;
        if (c.AmHost)
        {
            RetreatFilm.HoldEnd(ClaimWait); // 映像の終わる直前に替わった時も、名乗り直しが届いてから始末する
            // 自分が新しいホスト: 前のホストの控えは無い。自分の答えは自分で受け直す (ほかの人の分は名乗り直しで届く)
            Allied.Clear();
            var lp = PlayerControl.LocalPlayer;
            if (lp && (_local == Sided || _local == Waiting)) HostClaim(lp);
            HostRecalc();
            return;
        }
        if (_local == Sided || _local == Waiting) ClaimCall.Send(0);
    }

    private const float ClaimWait = 1.5f; // 与した人の名乗り直しが届くのを待つ

    // 化物を退けた後の始末が残っている (映像がまだ続いているなら、終わった時にいつもの道で始末する)
    internal static bool LeftOver => _repelled && !_resolved && !Battle.Active && !RetreatFilm.On;

    // ---- 本人 ----

    private const byte NotBound = 255; // 時が戻った後: ホストは与するの答えを受けていない

    private static void OnBound(byte pid)
    {
        var lp = PlayerControl.LocalPlayer;
        if (pid == NotBound)
        {
            // 答えが届くまでの間に境目が来て、手元だけ与したままになっていた: 答え直せるようにする
            if (_local != Sided) return;
            _local = None;
            _endsAt = FlightWire.Mono() + 5.0;
            DropButtons();
            return;
        }
        if (!lp || lp.PlayerId != pid || _local == Sided) return;
        _local = Sided;
        _endsAt = -1;
        DropButtons();
        PortKit.Notice(new Text(PortKit.IsImpostor(lp) ? "Pledge.Bound" : "Pledge.BoundBlight")); // 与したインポスターは本編のサボタージュの地図のまま
    }

    private static void Answer(bool yes)
    {
        if (_endsAt < 0) return;
        double left = System.Math.Max(1.0, _endsAt - FlightWire.Mono());
        Rewind.Undo(_ => { _local = None; _endsAt = FlightWire.Mono() + left; DropButtons(); }); // 答える前へ戻れば、答え直せる
        _endsAt = -1;
        DropButtons();
        if (!yes)
        {
            _local = Own;
            PortKit.Notice(new Text(Hostile(PlayerControl.LocalPlayer) ? "Pledge.OwnPath" : "Pledge.OwnPathMad")); // マッドメイトだけが残っても試合は続かない
            return;
        }
        _local = Waiting;
        if (AmongUsClient.Instance.AmHost) HostAnswer(PlayerControl.LocalPlayer);
        else AnswerCall.Send(0);
    }

    // ホスト: 時が戻った後、聞いた人の画面をホストの控えに合わせる
    internal static void HostRewound()
    {
        if (!Battle.Active) return;
        foreach (var id in Asked)
        {
            var p = PortKit.ById(id);
            if (p && !p.AmOwner && !Dev.Dummy.Owns(p)) BoundCall.Send(Allied.Contains(id) ? id : NotBound, p.OwnerId);
        }
    }

    // 確かめ用 (本人): 窓のボタンを押したのと同じ道
    internal static void DebugPress(bool yes) => Answer(yes);
    // 確かめ用 (ホスト): ダミーが与する
    internal static void DebugSide(PlayerControl p) { if (p && AmongUsClient.Instance.AmHost) HostAnswer(p); }

    // 窓のボタン (RoleFrame の毎フレームの処理から・0.1 秒ごと)
    private static Lifespan _life;
    private static TaskNotice _line;
    private static int _check;
    private static double _seenAt = -1; // 最後に期限を見た時刻

    private static UI.OfferWindow.Ask _ask;
    // 答えるまでの秒は問いのたびに読み直す
    private static UI.OfferWindow.Ask OfferAsk
    {
        get
        {
            _ask ??= new UI.OfferWindow.Ask
            {
                Plate = "Pledge.OfferLine", Body = "Pledge.Offer", Yes = "Pledge.Side", No = "Pledge.Own", Answer = Answer,
                AutoOpen = false, // 開いている間は歩けないので、問われた人だと周りに分からないよう本人が開く
            };
            _ask.Total = AnswerSec;
            _ask.Plate = DefaultSide(PlayerControl.LocalPlayer) ? "Pledge.OfferLineSide" : "Pledge.OfferLine";
            return _ask;
        }
    }

    private static void DropButtons()
    {
        if (_ask != null) UI.OfferWindow.Drop(_ask);
        _life?.Release();
        _life = null;
        _line = null;
    }

    internal static void TickLocal()
    {
        if (_endsAt < 0 && (_local != Sided || !Battle.Active)) { if (_life != null) DropButtons(); return; }
        if (++_check < 6) return;
        _check = 0;
        if (_endsAt >= 0)
        {
            // 会議の間は窓を出せないので、答える時間を減らさない
            double now = FlightWire.Mono();
            if (MeetingHud.Instance && _seenAt > 0) _endsAt += now - _seenAt;
            _seenAt = now;
            double left = _endsAt - now;
            if (left <= 0 || !Battle.Active) { Answer(Battle.Active && DefaultSide(PlayerControl.LocalPlayer)); return; }
            UI.OfferWindow.Keep(OfferAsk, left);
            return;
        }
        // 与した: 自分のタスク一覧にだけ出す行 (勝ち方の念押し・戦いの間だけ)
        if (_life == null || _life.IsDead)
        {
            DropButtons();
            if (!Vanilla.Hud) return;
            _life = RoleState.Match.Child();
            _line = new TaskNotice(_life, new Color(0.95f, 0.3f, 0.35f));
        }
        _line?.Set(!Arena.Active, new Text("Pledge.Line"));
    }

    internal static string Stat() => $"asked=[{string.Join(",", Asked)}] allied=[{string.Join(",", Allied)}] local={_local} answering={(_endsAt >= 0)} waitMul={WaitMul:0.00} hpDiv={HpDiv:0.00} repelled={_repelled} last={Last}";
}
