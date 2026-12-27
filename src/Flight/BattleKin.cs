using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 眷属: 戦いが始まった時、棺に囚われているクルーの 1 人にだけ化物から取引が届き、応じた人は化物の側へ移る
// (化物が勝てば一緒に勝ち、退けられれば化物に与した人と同じく連れて行かれる = BattlePledge)。
// 役職は替えない (役職の付け直しは深淵の状態ごと作り直すので使わない)。知っているのはホストと本人だけで、
// 勝ちの判定 (GameEnd.TeamResult・ホスト) と PortKit.IsMad がここを見る。名前・色・タスクの数え方は変えない。
// 取引は 1 人にだけ出す (全員に出して先着にすると、断られた人がほかの眷属の有無を知る)。試合の終わりまで続く
internal static class BattleKin
{
    internal static float AnswerSec = 20f; // 取引に答えるまでの秒 (過ぎたら拒んだ扱い)

    // ホストと本人だけが知っている (ほかの端末では 255)
    internal static byte KinId { get; private set; } = 255;
    internal static bool Is(byte pid) => KinId != 255 && KinId == pid;
    internal static bool LocalIs => PlayerControl.LocalPlayer && Is(PlayerControl.LocalPlayer.PlayerId);

    private static byte _offeredTo = 255;     // ホスト: 取引を出した人
    private static double _offerEndsAt = -1;  // 本人: 答えの期限
    private static double _seenAt = -1;       // 本人: 最後に期限を見た時刻
    private static Lifespan _match;
    internal static string Last = "-";        // 確認用

    // ホスト → 選ばれた本人だけ: 取引が届いた
    private static readonly RemoteCall<byte> OfferCall = new("Kin.Offer", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnOffer(v));
    // 本人 → ホスト: 答え (true = 応じる)
    private static readonly RemoteCall<bool> AnswerCall = new("Kin.Answer", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadBoolean(), (s, v) => HostAnswer(s, v), perSecond: 2);
    // ホスト → 本人だけ: 眷属になった
    private static readonly RemoteCall<byte> BoundCall = new("Kin.Bound", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnBound(v));
    private const byte Pending = 255, Agreed = 254; // 名乗り直しの値: 取引にまだ答えていない・応じて返事を待っている
    private static bool _agreed; // 本人: 応じると答えて、返事を待っている
    // 本人 → 新しいホスト: 自分が眷属だ・まだ返事待ちだと名乗り直す (前のホストのメモリにしか無かった)
    private static readonly RemoteCall<byte> ClaimCall = new("Kin.Claim", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => HostClaim(s, v), perSecond: 1);

    private static bool _offeredHere; // この端末がホストとして取引を出した (この試合でホストは替わっていない)

    private static void Ensure()
    {
        if (ReferenceEquals(_match, RoleState.Match)) return;
        _match = RoleState.Match;
        _match.OnRelease(() =>
        {
            KinId = 255;
            _offeredTo = 255;
            _offerEndsAt = -1;
            _agreed = false;
            _offeredHere = false;
            DropButtons();
            _match = null;
        });
    }

    // ---- ホスト ----

    // 戦いが始まった: クルー側の囚われから 1 人を選んで取引を出す (囚われが居なければ出さない)
    internal static void HostOffer(byte abyss)
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || KinId != 255) return;
        Ensure();
        _offeredHere = true;
        var pick = new System.Collections.Generic.List<PlayerControl>();
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p && p.Data != null && !p.Data.Disconnected && p.PlayerId != abyss && Captive.Is(p.PlayerId) && PortKit.IsCrewSide(p) && !Spectate.IsWatching(p.PlayerId)) pick.Add(p);
        if (pick.Count == 0) { Last = "no captive"; return; }
        HostOfferTo(pick[Random.Range(0, pick.Count)]);
    }

    internal static void HostOfferTo(PlayerControl p)
    {
        if (!p) return;
        Ensure();
        _offeredTo = p.PlayerId;
        Last = $"offered {p.PlayerId}";
        Plugin.Logger.LogInfo($"kin: offer -> {p.PlayerId}");
        if (p.AmOwner) OnOffer(p.PlayerId);
        else if (!Dev.Dummy.Owns(p)) OfferCall.Send(p.PlayerId, p.OwnerId);
    }

    private static void HostAnswer(PlayerControl sender, bool yes)
    {
        if (!sender || sender.PlayerId != _offeredTo) return;
        _offeredTo = 255;
        byte who = sender.PlayerId;
        Rewind.Undo(_ => { KinId = 255; _offeredTo = who; BattlePledge.HostRecalc(); }); // 答える前へ戻れば、取引はまだ返事待ち
        Last = $"{(yes ? "accepted" : "refused")} {sender.PlayerId}";
        Plugin.Logger.LogInfo($"kin: {sender.PlayerId} {(yes ? "accepted" : "refused")}");
        if (!yes || KinId != 255 || !Battle.Active || !Captive.Is(sender.PlayerId)) return;
        KinId = sender.PlayerId;
        BattlePledge.HostRecalc();
        if (sender.AmOwner) OnBound(sender.PlayerId);
        else if (!Dev.Dummy.Owns(sender)) BoundCall.Send(sender.PlayerId, sender.OwnerId);
    }

    private static void HostClaim(PlayerControl sender, byte pid)
    {
        if (!sender || KinId != 255) return;
        if (pid is Pending or Agreed)
        {
            if (_offeredTo != 255 || !Battle.Active || !Captive.Is(sender.PlayerId)) return;
            Ensure();
            _offeredTo = sender.PlayerId;
            Plugin.Logger.LogInfo($"kin: {sender.PlayerId} {(pid == Agreed ? "agreed" : "still answering")} before host change");
            if (pid == Agreed) HostAnswer(sender, true);
            return;
        }
        // 名乗り直しが要るのは、戦いが始まった後に替わったホストだけ (自分で取引を出したホストは、誰が眷属かを知っている)
        if (sender.PlayerId != pid || _offeredHere || !BattlePledge.Started) return;
        Ensure();
        KinId = pid;
        BattlePledge.HostRecalc();
        Plugin.Logger.LogInfo($"kin: {pid} claimed after host change");
    }

    // ホスト: 時が戻った後、本人の画面をホストの控えに合わせる (答えが届くまでの間に境目が来ると食い違う)
    internal static void HostRewound()
    {
        if (!Battle.Active) return;
        byte id = KinId != 255 ? KinId : _offeredTo;
        var p = id == 255 ? null : PortKit.ById(id);
        if (!p || p.AmOwner || Dev.Dummy.Owns(p)) return;
        if (KinId != 255) BoundCall.Send(id, p.OwnerId);
        else OfferCall.Send(id, p.OwnerId);
    }

    // 確かめ用 (ホスト): ダミーの答えを出す
    internal static void DebugAnswer(PlayerControl p, bool yes)
    {
        if (p) HostAnswer(p, yes);
    }

    // 確かめ用 (本人): 取引のボタンを押したのと同じ道
    internal static void DebugPress(bool yes) => Answer(yes);

    // ---- 全員 ----

    internal static void OnHostChanged()
    {
        var c = AmongUsClient.Instance;
        if (!c || (!LocalIs && _offerEndsAt < 0 && !_agreed)) return;
        byte claim = LocalIs ? KinId : _agreed ? Agreed : Pending;
        if (!c.AmHost) ClaimCall.Send(claim);
        else if (!LocalIs) HostClaim(PlayerControl.LocalPlayer, claim);
    }

    // ---- 本人 ----

    private static void OnOffer(byte pid)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.PlayerId != pid) return;
        // 時が戻った後の配り直し: ホストでは返事待ちなのに、手元は境目のずれで眷属のまま
        if (KinId == pid && !AmongUsClient.Instance.AmHost) KinId = 255;
        if (KinId != 255 || _offerEndsAt >= 0) return;
        Ensure();
        _seenAt = -1;
        _offerEndsAt = FlightWire.Mono() + AnswerSec; // 中身はひとりでに開く窓に出る (知らせも出すと、同じ時に出る戦いの始まりの知らせと重なって読めない)
    }

    private static void OnBound(byte pid)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.PlayerId != pid) return;
        Ensure();
        _agreed = false;
        if (KinId == pid && _offerEndsAt < 0) { if (AmongUsClient.Instance.AmHost) { DropButtons(); PortKit.Notice(new Text("Kin.Bound")); } return; }
        if (!AmongUsClient.Instance.AmHost) Rewind.Undo(_ => KinId = 255); // ホストの分は答えを受けた所で積んでいる
        KinId = pid;
        _offerEndsAt = -1;
        DropButtons();
        PortKit.Notice(new Text("Kin.Bound"));
    }

    private static void Answer(bool yes)
    {
        if (_offerEndsAt < 0) return;
        double left = System.Math.Max(1.0, _offerEndsAt - FlightWire.Mono());
        Rewind.Undo(_ => { _offerEndsAt = FlightWire.Mono() + left; _agreed = false; }); // 答える前へ戻れば、答え直せる
        _offerEndsAt = -1;
        _agreed = yes;
        DropButtons();
        AnswerCall.Send(yes);
        if (!yes) PortKit.Notice(new Text("Kin.Refused"));
    }

    // 取引のボタン (RoleFrame の毎フレームの処理から・0.1 秒ごと)
    private static Lifespan _life;
    private static TaskNotice _line;
    private static int _check;

    private static UI.OfferWindow.Ask _ask;
    // 答えるまでの秒は問いのたびに読み直す
    private static UI.OfferWindow.Ask OfferAsk
    {
        get
        {
            _ask ??= new UI.OfferWindow.Ask
            {
                Plate = "Kin.OfferLine", Body = "Kin.Offer", Yes = "Kin.Accept", No = "Kin.Decline", Answer = Answer,
                AutoOpen = true, // 棺の中の人は誰にも見られていない
            };
            _ask.Total = AnswerSec;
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
        // 念押しの行は戦いの間だけ (打ち切りで終わっても眷属の印は試合の終わりまで残るので、印だけで決めない)
        if (_offerEndsAt < 0 && (!LocalIs || !Battle.Active)) { if (_life != null) DropButtons(); return; }
        if (++_check < 6) return;
        _check = 0;
        if (_offerEndsAt >= 0)
        {
            // 会議の間は窓を出せないので、答える時間を減らさない
            double now = FlightWire.Mono();
            if (MeetingHud.Instance && _seenAt > 0) _offerEndsAt += now - _seenAt;
            _seenAt = now;
            double left = _offerEndsAt - now;
            if (left <= 0 || !Battle.Active) { Answer(false); return; }
            UI.OfferWindow.Keep(OfferAsk, left);
            return;
        }
        // 眷属: 自分のタスク一覧にだけ出す行 (勝ち方の念押し)
        if (_life == null || _life.IsDead)
        {
            DropButtons();
            if (!Vanilla.Hud) return;
            _life = RoleState.Match.Child();
            _line = new TaskNotice(_life, new Color(0.95f, 0.3f, 0.35f));
        }
        _line?.Set(!Arena.Active, new Text("Kin.Line"));
    }

    internal static string Stat() => $"kin={KinId} offered={_offeredTo} answering={(_offerEndsAt >= 0)} last={Last}";
}
