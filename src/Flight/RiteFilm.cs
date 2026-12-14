using System;
using System.Collections.Generic;
using System.IO;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 儀式が成ってから化物との戦いが始まるまでの映像。全員に全画面で流し、その間は誰も動けず、会議もキルも起きない。
//   深淵: 会場の中で木になって床の下へ落ちる絵 (RiteCut) → 真っ暗で音の無い間 → 化物の側から見た船との追いかけ合い → 街での咆哮
//   会場の中の人: 目の前で、同じ時刻に同じ木になるのをマップの上で見る (Overgrowth.Rise) → 宇宙 → …
//   ほかの人: 船が大きく揺れる (2D) → 液が固まって幕になる宇宙 → 船の側から見た追いかけ合い → 街での咆哮
// どちらも同じ時刻に終わる。まだ見ていない人が 1 人でもいれば全部、全員が見ていれば短い版。全部流す時も、全員が押せば飛ばせる。
// 3D の場面は戦いとは別に入る (船の位置や傷の電文は送らない)。戦いはホストが映像の後に始める (ホストが替わっていれば新しいホスト)
internal static class RiteFilm
{
    private const byte Version = 2;             // 映像を作り直したら上げる (見た人にも、もう一度全部流す)
    private const float CutLen = 7.58f;         // 深淵の絵の長さ
    private const float CutFade = 0.4f;         // 絵の終わりを暗くする秒
    private const float CutOpen = 1f;           // 暗い間の後、花が暗がりから現れる秒
    internal static float Gap = 2f;             // 深淵の絵が終わってから、花が映り始めるまでの真っ暗な間
    private const float ShipFirst = 50.87f, AbyssFirst = 47.67f, SecondLen = 20.33f; // 3D の 1 本目 (船の側・化物の側) と 2 本目の長さ
    private const float BriefGate = 5.8f, BriefEye = 2.6f, RoarFrom = 14.9f, RoarLen = 2.4f; // 短い版: 1 本目の頭 (船の側・化物の側) と、2 本目の咆哮の所
    private const float Margin = 1.6f;          // 場面の読み込みの遅れと、3D から戻って明けるまで
    private const float VoteAfter = 2f;
    private const float LurchSec = 5.1f;        // 船の揺れの長さ。3D に入る時刻までの残りは、揺れ出す前の静けさ
    // 会場の中の人の時間割 (深淵の絵と同じ時計): 顔が塞がる 0〜 → 会場が揺れ出す → 幹がねじり上がる
    private const float HallLurch = 1.2f, TreeFrom = 1.7f, TreeSec = 3.1f, HallMelt = 0.95f;

    private static float CutSec => CutLen + Gap;                            // 深淵が 3D に入る時刻
    private static float ShipSec => CutSec + AbyssFirst - ShipFirst;        // ほかの人が 3D に入る時刻 (どちらも同じ時刻に 2 本目へ移る)
    internal static float HallShutAt => ShipSec + 0.4f;                     // 会場を閉じる時刻 (中の人の画面が 3D に覆われてから)

    internal static bool On { get; private set; }
    internal static byte AbyssId { get; private set; } = 255;
    private static bool _brief, _mine, _entered, _cutPlayed, _left, _voted, _melting, _inHall, _pulled;
    private static double _start, _end;
    private static Vector2 _husk;
    private static int _shipGen;

    private static GameObject _black;
    private static SpriteRenderer _blackSr;
    private static Sprite _white;
    private static float _blackA = -1f;

    private static byte _votes, _voters;
    private static TextMeshPro _skipText;
    private static readonly HashSet<byte> Seen = new();
    private static readonly HashSet<byte> Votes = new();

    private static float FullLen => ShipSec + ShipFirst + SecondLen;
    private static float BriefLen => ShipSec + BriefGate + RoarLen;

    // 3D の中にいるのが映像のためか (自分からは出られない・位置の電文を送らない)
    internal static bool HoldsArena => On && _entered && !_left;

    // ---- 電文 ----
    private static readonly RemoteCall<byte> SeenAsk = new("RiteFilm.Seen", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => { if (s && v >= Version) Seen.Add(s.PlayerId); }, perSecond: 2);
    private static readonly RemoteCall<(byte abyss, bool brief, float x, float y)> BeginCall = new("RiteFilm.Begin", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.brief); w.Write(m.x); w.Write(m.y); },
        r => (r.ReadByte(), r.ReadBoolean(), r.ReadSingle(), r.ReadSingle()), (_, m) => Begin(m.abyss, m.brief, new Vector2(m.x, m.y)));
    private static readonly RemoteCall<byte> VoteAsk = new("RiteFilm.Vote", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, _) => HostVote(s), perSecond: 2);
    // 飛ばすと決めた人数 (n / 全員)。揃ったら cut = 全員が映像を終える
    private static readonly RemoteCall<(byte n, byte all, bool cut)> VoteCall = new("RiteFilm.Votes", Route.HostToAll,
        (w, m) => { w.Write(m.n); w.Write(m.all); w.Write(m.cut); }, r => (r.ReadByte(), r.ReadByte(), r.ReadBoolean()), (_, m) => OnVotes(m.n, m.all, m.cut));
    private static readonly RemoteCall<byte> AbortCall = new("RiteFilm.Abort", Route.HostToAll, (w, v) => w.Write(v), r => r.ReadByte(), (_, _) => Stop());

    // ---- 見た記録 ----
    // 儀式が始まった時に、自分が最後まで見たことのある映像の番号をホストへ届ける (届いていない人は見ていないと数える)
    internal static void ReportSeen()
    {
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) { Seen.Clear(); Votes.Clear(); }
        SeenAsk.Send((byte)Math.Clamp(Plugin.RiteFilmSeen.Value, 0, 255));
    }

    private static bool Counts(PlayerControl p) => p && !p.isDummy && p.Data != null && !p.Data.Disconnected;

    private static int CountPeople(HashSet<byte> among)
    {
        int n = 0;
        foreach (var p in PlayerControl.AllPlayerControls) if (Counts(p) && (among == null || among.Contains(p.PlayerId))) n++;
        return n;
    }

    // ---- 始める (ホスト) ----
    // 始められなければ理由を返す (使い手はすぐ戦いへ移る)
    internal static string HostBegin(PlayerControl abyss, Vector2 husk, int force = -1)
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return "not host";
        if (On || Battle.Active) return "already";
        if (!ShipStatus.Instance || ShipStatus.Instance.Type != ShipStatus.MapType.Ship || MeetingHud.Instance || !PortKit.Alive(abyss)) return "no game";
        bool brief = force >= 0 ? force == 1 : CountPeople(Seen) >= CountPeople(null);
        Votes.Clear();
        BeginCall.Send((abyss.PlayerId, brief, husk.x, husk.y));
        Begin(abyss.PlayerId, brief, husk);
        return null;
    }

    private static void Begin(byte abyss, bool brief, Vector2 husk)
    {
        if (!ShipStatus.Instance) return;
        Stop();
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        On = true;
        AbyssId = abyss;
        _brief = brief;
        _husk = husk;
        _mine = lp.PlayerId == abyss;
        _entered = _cutPlayed = _left = _voted = _melting = false;
        _votes = 0;
        _voters = (byte)CountPeople(null);
        _shipGen = Terrain.GameClock.ShipGen;
        _start = FlightWire.Mono();
        _end = _start + (brief ? BriefLen : FullLen) + Margin;
        _inHall = !_mine && Annex.LocalRoom == FuneralHall.RiteRoom;
        if (Arena.Active) Arena.Exit();
        if (Minigame.Instance) Minigame.Instance.Close();
        if (Vanilla.Chat is { } chat && chat.IsOpenOrOpening) chat.ForceClosed();
        var hud = Vanilla.Hud;
        if (hud && hud.MatchInfoButton && MapBehaviour.Instance && MapBehaviour.Instance.IsOpen) MapBehaviour.Instance.Close();
        Battle.ShowMourned(abyss, pin: true);
        MrpBundle.WantBossSkin(4, true);
        MrpBundle.WantHull(); // 映像の後の戦いで使う絵を先に読む
        if (_mine)
        {
            _cutPlayed = RiteCut.Play(FuneralHall.StyleName, lp.Data.DefaultOutfit.ColorId);
            if (_cutPlayed) Hearing.Self("abyss_cut", 1f);
            else Black(1f);
            Arena.HoldHud(true); // 絵が覆っている間に隠しておく
        }
        else if (_inHall)
        {
            // 影に隠れた祭壇の前まで見せ、木へ寄る。深淵の絵と違って、マップの上の出来事として見せる
            Arena.HoldHud(true);
            CameraLean.Begin(FuneralHall.RiteX, FuneralHall.RiteY + 0.2f, 0.7f, 1.7f);
            _pulled = false;
            Hearing.Self("abyss_tree", 0.95f);
        }
        else ShipLurch.Begin(ShipSec + 0.3f, LurchSec - ShipSec);
        Plugin.Logger.LogInfo($"[RiteFilm] begin abyss={abyss} brief={brief} mine={_mine} hall={_inHall}");
    }

    // ---- 片付ける (どの道で終わっても呼ぶ) ----
    internal static void Stop()
    {
        if (!On) return;
        On = false;
        FlightCineChain.Stop();
        LeaveStage();
        RiteCut.Stop();
        ShipLurch.Stop();
        LeaveHall();
        Arena.HoldHud(false); // 3D に入らずに終わった時
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) Annex.HostShutReturning(); // 会場を閉じる時刻より前に終わった時
        if (!_entered && _melting) ScreenMelt.Stop(); // 3D へ入る前に打ち切られた: 溶けて暗いまま残さない
        Black(0f);
        HideSkip();
        MrpBundle.WantBossSkin(4, false);
        if (!Battle.Active) MournPhotos.Clear();
        AbyssId = 255;
        Roles.Impostor.Abyss.FilmEnded();
        Plugin.Logger.LogInfo("[RiteFilm] end");
    }

    // 会場の中の人に見せていた物を片付ける
    private static void LeaveHall()
    {
        if (!_inHall) return;
        _inHall = false;
        CameraLean.Stop();
        Annex.SightMul = 1f;
        FuneralHall.SetDrain(0f);
        Overgrowth.Rise(AbyssId, 0f);
    }

    private static void LeaveStage()
    {
        if (_entered && !_left) Battle.LeaveFilm();
        _left = true;
    }

    // ---- 毎フレーム ----
    internal static void Tick()
    {
        if (!On) return;
        var lp = PlayerControl.LocalPlayer;
        if (!ShipStatus.Instance || _shipGen != Terrain.GameClock.ShipGen || !lp || MeetingHud.Instance) { Stop(); return; }
        double now = FlightWire.Mono();
        float t = (float)(now - _start);
        bool host = AmongUsClient.Instance.AmHost;
        if (host)
        {
            var abyss = PortKit.ById(AbyssId);
            if (!PortKit.Alive(abyss)) { AbortCall.Send(0); Stop(); return; }
            if (now >= _end) { HostFinish(abyss); return; }
        }
        else if (now >= _end + 4.0) { Stop(); return; } // 戦いの始まりが届かない (切れた・捨てられた) 時に、止まったまま残さない
        // ホストが替わった・遅れた: 会場が開いたままなら閉じる
        if (host && t > HallShutAt + 0.5f && Annex.Open) Annex.HostShutReturning();
        RiteCut.Tick();
        // 2 本目の場面へ入れ替えられなかった: 3D に取り残さず、暗くして船へ戻る
        if (_entered && !_left && !FlightCineChain.On)
        {
            Plugin.Logger.LogWarning("[RiteFilm] chain stopped early");
            Back(false);
        }
        if (!_entered) Before(t);
        if (t > VoteAfter) TickVote();
    }

    // 3D へ入るまで
    private static void Before(float t)
    {
        if (_mine)
        {
            // 床の下へ落ちきった所で暗くなり、音も絵も無い間を置いてから花を映す
            if (RiteCut.On)
            {
                RiteCut.SetLight((CutLen - t) / CutFade);
                if (t >= CutLen) { Black(1f); RiteCut.Stop(); }
            }
            if (t >= CutSec) EnterStage();
            return;
        }
        if (_inHall)
        {
            Annex.SightMul = 1f + 2f * FxMath.Clamp01(t / 1.2f);
            if (!ShipLurch.On && t >= HallLurch && t < ShipSec) ShipLurch.Begin(ShipSec - t + 0.3f, 0f, 0.3f, 2.2f);
            // 顔が塞がる所まで寄った後、木に押されるように引いて見上げる
            if (!_pulled && t >= TreeFrom + 0.15f) { _pulled = true; CameraLean.Aim(FuneralHall.RiteX, FuneralHall.RiteY + 2.1f, 1.06f, TreeSec * 0.85f); }
            float k = FxMath.Clamp01((t - TreeFrom) / TreeSec);
            Overgrowth.Rise(AbyssId, k * (0.45f + 0.55f * k), FuneralHall.Wash); // 裾はゆっくり、幹から上は一気に
            FuneralHall.SetDrain((t - TreeFrom) / (TreeSec * 0.9f));
        }
        float melt = _inHall ? HallMelt : 1.2f;
        if (t < ShipSec - melt) return;
        // 画面が溶けて暗くなってから 3D へ
        if (!_melting)
        {
            if (ScreenMelt.Available && !ScreenMelt.Captured && t < ShipSec - melt + 0.3f) { ScreenMelt.Request(); return; }
            _melting = true;
            if (!ScreenMelt.Play(ShipSec - t - 0.05f)) Plugin.Logger.LogInfo("[RiteFilm] no melt");
        }
        Black(FxMath.Clamp01((t - ShipSec + 0.35f) / 0.3f));
        if (t >= ShipSec) EnterStage();
    }

    private static void EnterStage()
    {
        _entered = true;
        ShipLurch.Stop();
        ScreenMelt.Stop();
        LeaveHall();
        string who = _mine ? "abyss" : "ship";
        byte[] first = Table($"rite_{who}_1"), second = Table($"rite_{who}_2");
        string r = first == null || second == null ? "no table" : Battle.EnterFilm(true, _mine);
        if (r == "ok")
        {
            float end1 = _brief ? (_mine ? BriefEye : BriefGate) : 0f;
            bool ok = FlightCineChain.Start(first, second, () => Battle.EnterFilm(false, true) == "ok", () => Back(true),
                firstEnd: end1, secondFrom: _brief ? RoarFrom : 0f, secondEnd: _brief ? RoarFrom + RoarLen : 0f, fadeIn: _mine ? CutOpen : 0.5f);
            if (ok)
            {
                RiteCut.Stop();
                Black(0f);
                return;
            }
            r = "chain";
        }
        // 3D に入れない端末: 暗いまま待たせず、船の中へ戻して戦いの始まりを待つ
        Plugin.Logger.LogWarning($"[RiteFilm] stage failed {r}");
        LeaveStage();
        RiteCut.Stop();
        Black(0f);
    }

    // 2 本目が終わって暗くなった
    private static void Back(bool whole)
    {
        LeaveStage();
        if (On && _mine) Black(1f); // 化物の人は、戦いの 3D に入るまで暗いまま待つ (途中で船の中を見せない)
        if (whole && On && !_brief && Plugin.RiteFilmSeen.Value < Version) Plugin.RiteFilmSeen.Value = Version;
    }

    private static byte[] Table(string name)
    {
        using Stream s = typeof(RiteFilm).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Cinema.{name}.mrpa");
        if (s == null) return null;
        var d = new byte[s.Length];
        for (int n = 0; n < d.Length;)
        {
            int k = s.Read(d, n, d.Length - n);
            if (k <= 0) return null;
            n += k;
        }
        return d;
    }

    // ホスト: 映像が終わった → 戦いを始める
    private static void HostFinish(PlayerControl abyss)
    {
        var husk = _husk;
        string no = Battle.HostStart(abyss, husk); // 始まると全員の端末で OnStart が映像を片付ける
        if (no != null)
        {
            Plugin.Logger.LogWarning($"[RiteFilm] battle refused: {no}");
            AbortCall.Send(0);
        }
        Stop();
    }

    // ---- 飛ばす ----
    private static bool Watching => _entered || _mine || _inHall; // 船の中が見えている間は本編のボタンと重なるので出さない

    private static void TickVote()
    {
        if (!_voted && !_left && Watching && Pressed())
        {
            _voted = true;
            VoteAsk.Send(0);
        }
        if (_left || !Watching) { HideSkip(); return; }
        // 人数か自分の押した印が変わった時だけ作り直す
        int key = _votes | _voters << 8 | (_voted ? 1 << 16 : 0);
        if (key == _skipKey && _skipText) return;
        _skipKey = key;
        ShowSkip(new Text(_voted ? "RiteFilm.Skipping" : OperatingSystem.IsAndroid() ? "RiteFilm.SkipTouch" : "RiteFilm.Skip").With("n", _votes).With("max", _voters).ToString());
    }

    private static bool Pressed()
    {
        var chat = Vanilla.Chat;
        if ((chat && chat.IsOpenOrOpening) || UI.TextField.Typing) return false;
        if (!OperatingSystem.IsAndroid()) return Input.GetKeyDown(KeyCode.Space);
        for (int i = 0; i < Input.touchCount; i++) if (Input.GetTouch(i).phase == TouchPhase.Began) return true;
        return false;
    }

    internal static void TestVote() => VoteAsk.Send(0);

    private static void HostVote(PlayerControl s)
    {
        if (!On || !Counts(s)) return;
        Votes.Add(s.PlayerId);
        int all = CountPeople(null), n = CountPeople(Votes);
        bool cut = n >= all;
        VoteCall.Send(((byte)n, (byte)all, cut));
        OnVotes((byte)n, (byte)all, cut);
    }

    private static void OnVotes(byte n, byte all, bool cut)
    {
        if (!On) return;
        _votes = n;
        _voters = all;
        if (!cut) return;
        // 全員が飛ばした: 暗くして 2D へ戻り、すぐ戦いへ (見た記録は付けない)
        Plugin.Logger.LogInfo("[RiteFilm] skipped by all");
        FlightCineChain.Stop();
        _entered = true;
        LeaveStage();
        RiteCut.Stop();
        ShipLurch.Stop();
        ScreenMelt.Stop();
        LeaveHall();
        if (AmongUsClient.Instance.AmHost) Annex.HostShutReturning();
        HideSkip();
        Black(1f);
        _end = FlightWire.Mono() + 0.6;
    }

    private static int _skipKey = -1;

    private static void HideSkip()
    {
        if (_skipKey < 0) return;
        _skipKey = -1;
        if (_skipText) UnityEngine.Object.Destroy(_skipText.transform.parent.gameObject);
        _skipText = null;
    }

    private static void ShowSkip(string s)
    {
        if (!_skipText) _skipText = FlightHud.Caption("MrpFilmSkip");
        if (_skipText) _skipText.text = s;
    }

    // 画面を覆う黒 (0 = 片付ける)
    private static void Black(float a)
    {
        a = FxMath.Clamp01(a);
        if (a == _blackA && (a <= 0f || _blackSr)) return;
        _blackA = a;
        if (a <= 0f)
        {
            if (_black) UnityEngine.Object.Destroy(_black);
            _black = null;
            _blackSr = null;
            return;
        }
        if (!_black)
        {
            var hud = Vanilla.Hud;
            _black = FxRoot.NewHud("MrpFilmBlack");
            if (!_black) return;
            _black.transform.localPosition = FxMath.V3(0f, 0f, -400f);
            _blackSr = _black.AddComponent<SpriteRenderer>();
            if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpFilmWhite");
            _blackSr.sprite = _white;
            _blackSr.sortingOrder = 31000;
            float h = hud.UICamera ? hud.UICamera.orthographicSize * 2f : 6f, aspect = hud.UICamera ? hud.UICamera.aspect : 1.78f;
            var b = _white.bounds.size;
            _black.transform.localScale = FxMath.V3((h * aspect + 1f) / b.x, (h + 1f) / b.y, 1f);
        }
        _blackSr.color = FxMath.Rgba(0f, 0f, 0f, a);
    }

    internal static string Stat() => $"on={On} abyss={AbyssId} brief={_brief} mine={_mine} entered={_entered} left={_left} t={(On ? FlightWire.Mono() - _start : 0):0.0}/{(On ? _end - _start : 0):0.0} hall={_inHall} votes={_votes}/{_voters} seen={Plugin.RiteFilmSeen.Value} gap={Gap:0.0} heard={Seen.Count} cut={RiteCut.On} lurch={ShipLurch.On}";
}
