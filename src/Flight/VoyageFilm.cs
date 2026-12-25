using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルド以外のマップで、小さな船へ乗り込んだ後の旅の映像。全員に全画面で流す:
// マップから飛び去った船を見下ろした絵から、船の後ろへ降りて棟の谷を抜け、化物の前を逃げる。根に巻かれて引き戻され、締め上げられて噴射が止まり、
// 化物がのしかかって口を開いた所へ、スケルドが撃ちながら割って入る。化物がのけぞって根がちぎれ、
// 小さな船はスケルドと並んで離れ、腹の下へ収まる。
// ファングルの壊れた船は飛べない: 化物の幹にさらわれ、噴射で抗いながら後ろ向きに引きずられていく。壁に叩きつけられ、締め上げられ、
// 口元まで運ばれた所でスケルドが幹を撃ち切り、落ちる船を腹の下に受け止める。
// エアシップからはもうスケルドに乗っている: 自動操縦の船が撃ちながら突っ込むが、弾は花びらに弾かれ、光の柱に追われて棟の谷へ逃げ込む。
// 折れた棟の土煙に紛れ、高い棟の裏の横道で噴射を切って隠れる。終わるとホストが化物との戦いを始める (スケルドへ船を替える)
internal static class VoyageFilm
{
    private const float RunLen = 22.6f, SnatchLen = 24.0f, SkeldLen = 25.0f;    // 表の長さ (小さな船・ファングルの船・エアシップから渡ったスケルド)
    private const float CoverSec = 0.35f;   // 画面が暗くなるまで
    private const float Margin = 1.0f;      // 場面の読み込みの遅れ

    internal static bool On { get; private set; }
    private static byte _abyss = 255;
    private static bool _byAbyss;           // 深淵の儀式から始まったか (全員の端末で持つ)
    private static int _kind;
    private static Vector2 _husk;
    private static bool _entered, _staged, _left, _practice;
    private static bool _dark;              // 飛び立ちの演出が暗く終えた所から続ける
    private static double _start, _end;
    private static int _shipGen;

    internal static bool HoldsArena => On && _entered && !_left;

    // 0 = 普段の小さな船・1 = ファングルの幹にさらわれる船・2 = エアシップから渡ったスケルド (小さな船は無い)
    internal static int KindOf(ShipStatus ship) =>
        !ship ? 0 : ship.Type == ShipStatus.MapType.Fungle ? 1 : Voyage.IsAirship(ship) ? 2 : 0;

    private static readonly RemoteCall<(byte abyss, byte kind, float hx, float hy)> BeginCall = new("VoyageFilm.Begin", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.kind); w.Write(m.hx); w.Write(m.hy); }, r => (r.ReadByte(), r.ReadByte(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => Begin(m.abyss, m.kind, new Vector2(m.hx, m.hy), false));

    // ホスト → 全員: 深淵がいなくなった (切断など)。戦う相手がいないので、映像をやめて元のマップへ戻る
    private static readonly RemoteCall<byte> AbortCall = new("VoyageFilm.Abort", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, _) => Abort());
    private static void Abort()
    {
        if (!On) return;
        Stop();
        Fx.DropshipLift.Stop();
        Fx.SkeldDock.Stop();
        Fx.MapMelt.Stop();
        Rules.GameRules.ShowReport();
        Plugin.Logger.LogInfo("[VoyageFilm] aborted (no abyss)");
    }

    // ホスト: 乗り込みが終わった。映像を流し、終わったら戦いを始める
    internal static bool HostBegin(byte abyss, Vector2 husk)
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return false;
        byte kind = (byte)KindOf(ShipStatus.Instance);
        BeginCall.Send((abyss, kind, husk.x, husk.y));
        return Begin(abyss, kind, husk, false);
    }

    // 確かめ用: 自分の端末だけで流す (戦いは始めない)。table を渡すと埋め込みの表の代わりにそれを流す
    internal static bool Practice(int kind, byte[] table = null)
    {
        _testTable = table;
        return Begin(255, kind, default, true);
    }
    private static byte[] _testTable;

    private static bool Begin(byte abyss, int kind, Vector2 husk, bool practice)
    {
        Stop();
        var lp = PlayerControl.LocalPlayer;
        if (!lp || !ShipStatus.Instance) return false;
        _dark = Fx.DropshipLift.Holding || Fx.SkeldDock.Holding;
        if (!_dark) { Fx.DropshipLift.Stop(); Fx.SkeldDock.Stop(); } // 遅れて始まった端末: 飛び立ちの途中でも映像へ移る
        On = true;
        _abyss = abyss;
        _byAbyss = RoleState.Of(abyss) is Roles.Impostor.Abyss;
        _kind = kind;
        _husk = husk;
        _practice = practice;
        _entered = _staged = _left = false;
        _shipGen = Terrain.GameClock.ShipGen;
        _start = FlightWire.Mono();
        _end = _start + CoverSec + (kind == 2 ? SkeldLen : kind == 1 ? SnatchLen : RunLen) + Margin;
        if (Minigame.Instance) Minigame.Instance.Close();
        if (Vanilla.Chat is { } chat && chat.IsOpenOrOpening) chat.ForceClosed();
        if (MapBehaviour.Instance && MapBehaviour.Instance.IsOpen) MapBehaviour.Instance.Close();
        Fx.MrpBundle.WantBossSkin(4, true);
        Fx.MrpBundle.WantHull();
        Arena.HoldHud(true);
        FilmKit.VoteBegin(Skip, solo: practice);
        Plugin.Logger.LogInfo($"[VoyageFilm] begin abyss={abyss} kind={kind} practice={practice}");
        return true;
    }

    internal static void Stop()
    {
        if (!On) return;
        On = false;
        FlightCineChain.Stop();
        Leave();
        Battle.Voyaging = false;
        Arena.HoldHud(false);
        FilmKit.Black(0f);
        FilmKit.VoteEnd();
        Fx.MrpBundle.WantBossSkin(4, false);
        Plugin.Logger.LogInfo("[VoyageFilm] end");
    }

    private static void Leave()
    {
        if (_staged && !_left) Battle.LeaveFilm();
        _left = true;
    }

    internal static void Tick()
    {
        if (!On) return;
        var lp = PlayerControl.LocalPlayer;
        if (!ShipStatus.Instance || _shipGen != Terrain.GameClock.ShipGen || !lp) { Stop(); return; }
        double now = FlightWire.Mono();
        float t = (float)(now - _start);
        if (!_practice && AmongUsClient.Instance && AmongUsClient.Instance.AmHost && !Roles.Impostor.Abyss.Stands(_abyss, _byAbyss))
        {
            AbortCall.Send(0);
            Abort();
            return;
        }
        if (now >= _end)
        {
            // ホストが戦いを始める (客は戦いの始まりが届くまで暗いまま待ち、届かなければ自分で終える)
            if (!_practice && AmongUsClient.Instance && AmongUsClient.Instance.AmHost) { HostFinish(); return; }
            if (_practice || now >= _end + FilmKit.HostLostSec) { Stop(); return; }
            FilmKit.Black(1f);
            return;
        }
        if (!_entered)
        {
            FilmKit.Black(_dark ? 1f : t / (CoverSec * 0.8f));
            if (t >= CoverSec) Enter();
        }
        else if (!_left && !FlightCineChain.On) { Back(); FilmKit.VoteWithout(); } // 表が終わった・途中で出された
        FilmKit.VoteTick(_entered && !_left);
    }

    private static void Enter()
    {
        _entered = true;
        FilmKit.Black(1f);
        Fx.MapMelt.Stop(); // 溶けたマップは暗くなった所で片付ける
        byte[] table = _practice && _testTable != null ? _testTable : FilmKit.Table(_kind == 1 ? "voyage_snatch" : _kind == 2 ? "voyage_airship" : "voyage");
        Battle.Voyaging = true;
        _staged = true;
        string r = table == null ? "no table" : Battle.EnterFilm(false, true);
        if (r == "ok")
        {
            MonsterWeather.ForceStage = 0;
            if (FlightCineChain.One(table, Back)) { FilmKit.Black(0f); return; }
            r = "cine";
        }
        // 3D に入れない端末: 暗いまま待たせず、船の中を見せて戦いの始まりを待つ
        Plugin.Logger.LogWarning($"[VoyageFilm] stage failed {r}");
        Leave();
        FilmKit.Black(0f);
        FilmKit.VoteWithout();
    }

    // 表を見終えた: 暗いまま戦いの始まりを待つ
    private static void Back()
    {
        Leave();
        FilmKit.Black(1f);
    }

    private static void HostFinish()
    {
        byte abyss = _abyss;
        var husk = _husk;
        Stop();
        var p = PortKit.ById(abyss);
        string no = p ? Battle.HostStart(p, husk) : "no abyss";
        if (no == null) return;
        // 戦いを始められなかった: 客を暗いまま待たせず、全員を元のマップへ戻す
        Plugin.Logger.LogWarning($"[VoyageFilm] battle refused: {no}");
        AbortCall.Send(0);
        Rules.GameRules.ShowReport();
    }

    // 全員が飛ばした
    private static void Skip()
    {
        Plugin.Logger.LogInfo("[VoyageFilm] skipped by all");
        FlightCineChain.Stop();
        _entered = true;
        Leave();
        FilmKit.Black(1f);
        _end = FlightWire.Mono() + 0.3;
    }

    internal static string Stat() => $"on={On} kind={_kind} entered={_entered} left={_left} t={(On ? FlightWire.Mono() - _start : 0):0.0} {FilmKit.VoteStat}";
}
