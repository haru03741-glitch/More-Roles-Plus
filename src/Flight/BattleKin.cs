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
    // 本人 → 新しいホスト: 自分が眷属だと名乗り直す (前のホストのメモリにしか無かった)
    private static readonly RemoteCall<byte> ClaimCall = new("Kin.Claim", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => HostClaim(s, v), perSecond: 1);

    private static void Ensure()
    {
        if (ReferenceEquals(_match, RoleState.Match)) return;
        _match = RoleState.Match;
        _match.OnRelease(() =>
        {
            KinId = 255;
            _offeredTo = 255;
            _offerEndsAt = -1;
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
        if (!sender || sender.PlayerId != pid || KinId != 255) return;
        Ensure();
        KinId = pid;
        BattlePledge.HostRecalc();
        Plugin.Logger.LogInfo($"kin: {pid} claimed after host change");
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
        if (!LocalIs || (AmongUsClient.Instance && AmongUsClient.Instance.AmHost)) return;
        ClaimCall.Send(KinId);
    }

    // ---- 本人 ----

    private static void OnOffer(byte pid)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.PlayerId != pid || KinId != 255) return;
        Ensure();
        _offerEndsAt = FlightWire.Mono() + AnswerSec;
        PortKit.Notice(new Text("Kin.Offer"));
    }

    private static void OnBound(byte pid)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.PlayerId != pid) return;
        Ensure();
        KinId = pid;
        _offerEndsAt = -1;
        DropButtons();
        PortKit.Notice(new Text("Kin.Bound"));
    }

    private static void Answer(bool yes)
    {
        if (_offerEndsAt < 0) return;
        _offerEndsAt = -1;
        DropButtons();
        AnswerCall.Send(yes);
        if (!yes) PortKit.Notice(new Text("Kin.Refused"));
    }

    // 取引のボタン (RoleFrame の毎フレームの処理から・0.1 秒ごと)
    private static Lifespan _life;
    private static HudReadout _line;
    private static int _check;

    private static void DropButtons()
    {
        _life?.Release();
        _life = null;
        _line = null;
    }

    internal static void TickLocal()
    {
        if (_offerEndsAt < 0 && !LocalIs) { if (_life != null) DropButtons(); return; }
        if (++_check < 6) return;
        _check = 0;
        if (_offerEndsAt >= 0)
        {
            double left = _offerEndsAt - FlightWire.Mono();
            if (left <= 0 || !Battle.Active) { Answer(false); return; }
            if (_life == null || _life.IsDead)
            {
                DropButtons();
                if (!Vanilla.Hud) return;
                _life = RoleState.Match.Child();
                ModButton.Create(_life, ButtonIcons.Get("abyss_sacrifice"), new Text("Kin.Accept"), 0f, () => { Answer(true); return false; }, ghost: true);
                ModButton.Create(_life, ButtonIcons.Get("rescue_pull"), new Text("Kin.Decline"), 0f, () => { Answer(false); return false; }, ghost: true);
                _line = new HudReadout(_life, null, new Color(0.75f, 0.2f, 0.25f));
            }
            _line?.Set(true, new Text("Kin.OfferLine").With("sec", Mathf.CeilToInt((float)left)), (float)(left / AnswerSec));
            return;
        }
        // 眷属: 自分にだけ見える札 (勝ち方の念押し)
        if (_life == null || _life.IsDead)
        {
            DropButtons();
            if (!Vanilla.Hud) return;
            _life = RoleState.Match.Child();
            _line = new HudReadout(_life, null, new Color(0.75f, 0.2f, 0.25f));
        }
        _line?.Set(!Arena.Active, new Text("Kin.Line"));
    }

    internal static string Stat() => $"kin={KinId} offered={_offeredTo} answering={(_offerEndsAt >= 0)} last={Last}";
}
