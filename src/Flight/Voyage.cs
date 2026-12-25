using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルド以外のマップ (ミラHQ・ポーラス・ファングル) で深淵の儀式が成った後、化物との戦いの前の乗り込み。
// マップが魔界の赤い街へ溶けていく間に、全員が小さな船 (ロビーの船が停まっている所) へ走る。
// 船の場所に入った人は乗った扱いになり、船の中の自分の場所まで自動で歩いて待つ (DropshipCrew・飛び立つ時も中に見える)。
// 時間までに乗れなかった人は体が粒になって消える (死体は残らない)。囚われの人・幽霊・深淵本人は受けない。
// 時間が来たら、ホストが旅の映像と化物との戦いを始める (戦いはスケルドへ船を替えて行う)。
// 乗り込みの間は会議・キル・サボタージュ・勝ち負けの判定を止める。決めるのはホストで、乗った人と乗り遅れた人はホストが配る
internal static class Voyage
{
    // 乗り込める時間 = 一番遠い所にいた人がすぐ走り出せば間に合う長さ (下の BoardTime)。短くてもこの秒
    private const float BoardMin = 20f, AirshipMin = 30f; // エアシップは広く、スケルドが横付けするまで乗れないので長め
    private const float BoardMax = 75f;
    private const float BoardSpare = 5f;   // 知らせを読んで走り出すまでと、道に迷う分
    // 乗り込む所までの道のりの一番長い所 (床の地図の最短の道を測った値・はしごとジップラインは歩く長さに直した)。
    // Gate = 除染室を通る所からの道のり (歩く分のほかに、扉が開くのを待つ)
    private const float MiraFar = 49.8f, MiraGate = 39.6f, PolusFar = 28.4f, PolusGate = 39f, FungleFar = 48.8f, AirshipFar = 71f;
    private const float SkyTurnSec = 15f;  // エアシップの空が魔界の街へ替わりきるまで (渡り始める頃には、足元を流れる街が見えている)
    private const double CloseSlack = 0.4; // 時間が来てから、ホストが締め切るまで
    private const float LostSec = 1.6f;    // 粒になって消え始めてから倒れるまで
    private const float AfterSec = 2.4f;   // 時間が来てから映像を始めるまで (乗り遅れた人が消えきる)
    private const float LiftWait = 2.4f;   // 小さな船のあるマップで、時間が来てから船が飛び立つ演出を始めるまで (乗り遅れた人が消えてから)
    private const float DockWait = 3.4f;   // エアシップで、時間が来てからスケルドが離れ始めるまで (締め切りの間際に乗った人が板を渡り切る)
    private const float LiftTail = 0.35f;  // 飛び立ち終えて暗くなってから、ホストが次へ進むまで (遅れて始まった端末を待つ)

    internal static bool On { get; private set; }
    private static byte _abyss;
    private static bool _byAbyss;          // 深淵の儀式から始まったか (全員の端末で持つ)
    private static Vector2 _husk;
    private static double _end;
    private static bool _closed, _lifted, _finished;
    private static float _liftSec;         // このマップの飛び立ちの演出の長さ (無ければ 0)
    private static SystemTypes _room;
    private static WorldArrow _arrow;
    private static int _shipGen;
    private static int _noticed;
    private static readonly HashSet<byte> Boarded = new();
    private static readonly HashSet<byte> Lost = new();
    private const double AskEvery = 0.4;   // 乗った扱いが届くまで申し出直す間隔
    private static double _askAt;
    private static bool _airship;
    private static float Wait => _airship ? DockWait : LiftWait;
    private static float Sec = BoardMin;

    // 足の速さの設定と除染の設定から決める (設定は全員の端末で同じ値なので、秒も同じになる)
    private static float BoardTime(ShipStatus ship)
    {
        var o = GameOptionsManager.Instance?.CurrentGameOptions;
        float speed = 2.5f * FxMath.Clamp(o != null ? o.GetFloat(AmongUs.GameOptions.FloatOptionNames.PlayerSpeedMod) : 1f, 0.25f, 5f);
        var (far, gate) = _airship ? (AirshipFar, 0f) : ship.Type switch
        {
            ShipStatus.MapType.Hq => (MiraFar, MiraGate),
            ShipStatus.MapType.Pb => (PolusFar, PolusGate),
            _ => (FungleFar, 0f),
        };
        float t = far / speed;
        if (gate > 0f)
        {
            float wait = 6f;
            foreach (var d in Object.FindObjectsOfType<DeconSystem>()) wait = FxMath.Max(wait, d.DeconTime + d.DoorOpenTime);
            t = FxMath.Max(t, gate / speed + wait + 1f);
        }
        return System.MathF.Ceiling(FxMath.Clamp(t + BoardSpare, _airship ? AirshipMin : BoardMin, BoardMax));
    }

    // 乗り込む所 (ロビーの船が停まっている部屋)。エアシップとスケルドには無い
    internal static bool Has(out SystemTypes room)
    {
        room = default;
        var ship = ShipStatus.Instance;
        if (!ship) return false;
        // エアシップは小さな船が無い: 船ごと魔界へ呼ばれ、展望デッキの外に横付けしたスケルドへ、自分で渡し板を歩いて乗り移る
        if (IsAirship(ship)) { room = SystemTypes.ViewingDeck; return true; }
        switch (ship.Type)
        {
            case ShipStatus.MapType.Hq: room = SystemTypes.Launchpad; return true;
            case ShipStatus.MapType.Pb: room = SystemTypes.Dropship; return true;
            case ShipStatus.MapType.Fungle: room = SystemTypes.Dropship; return true;
            default: return false;
        }
    }

    internal static bool IsAirship(ShipStatus ship) => ship && ship.TryCast<AirshipStatus>() != null;

    // ---- 電文 ----
    private static readonly RemoteCall<(byte abyss, float hx, float hy)> BeginCall = new("Voyage.Begin", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.hx); w.Write(m.hy); }, r => (r.ReadByte(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => Begin(m.abyss, new Vector2(m.hx, m.hy)));
    private const byte NoShip = 255; // 申し出の中身: 横付けの船を出せなかった端末 (渡し板を渡れないので、甲板の部屋にいれば乗せる)
    private static readonly RemoteCall<byte> BoardAsk = new("Voyage.BoardAsk", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (sender, v) => HostBoard(sender, v == NoShip));
    private static readonly RemoteCall<byte> BoardCall = new("Voyage.Board", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnBoard(v));
    private static readonly RemoteCall<byte> LostCall = new("Voyage.Lost", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnLost(v));

    // ホスト: 儀式が成った。乗り込みを始められたら null
    internal static string HostBegin(PlayerControl abyss, Vector2 husk)
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return "not host";
        if (On || Battle.Active) return "already";
        if (!ShipSwap.Needed || !Has(out _)) return "no small ship";
        BeginCall.Send((abyss.PlayerId, husk.x, husk.y));
        Begin(abyss.PlayerId, husk);
        return null;
    }

    private static void Begin(byte abyss, Vector2 husk)
    {
        if (On || !Has(out var room)) return;
        On = true;
        _abyss = abyss;
        _byAbyss = RoleState.Of(abyss) is Roles.Impostor.Abyss;
        _husk = husk;
        _room = room;
        _airship = IsAirship(ShipStatus.Instance);
        Sec = BoardTime(ShipStatus.Instance);
        _end = FlightWire.Mono() + Sec;
        _closed = _lifted = _finished = false;
        _liftSec = _airship ? SkeldDock.Length(ShipStatus.Instance) : DropshipLift.Length(ShipStatus.Instance);
        _askAt = 0;
        _noticed = 0;
        _shipGen = Terrain.GameClock.ShipGen;
        Boarded.Clear();
        Lost.Clear();
        if (Minigame.Instance) Minigame.Instance.Close();
        var lp = PlayerControl.LocalPlayer;
        if (Runs(lp))
        {
            _arrow = new WorldArrow(RoleState.Match, new Color(1f, 0.3f, 0.25f));
            PortKit.Notice(new Text(_airship ? "Voyage.RunAirship" : "Voyage.Run").With("room", RoomName(room)).With("s", (int)Sec).ToString());
        }
        // 乗らない人 (深淵・幽霊) にも、人が消えていく訳を知らせる
        else if (lp) PortKit.Notice(new Text(_airship ? "Voyage.WatchAirship" : "Voyage.Watch").With("room", RoomName(room)).With("s", (int)Sec).ToString());
        Hearing.Self("hall_orin", 0.7f);
        // マップが外側から魔界の街へ溶けていき、小さな船の所が最後に飲まれる
        var r = Room();
        // エアシップは船ごと呼ばれるので、床は溶けず窓の外の空が魔界の街になる
        if (r && r.roomArea) MapMelt.Begin(r.roomArea.bounds.center, _airship ? SkyTurnSec : Sec + 2.5f, outside: _airship);
        if (_airship) Fx.ShipLurch.Begin(1.6f);
        DropshipLift.Open();
        if (!_airship) DropshipCrew.Warm();
        if (_airship) SkeldDock.Begin();
        Plugin.Logger.LogInfo($"[Voyage] begin abyss={abyss} room={room} sec={Sec:0}");
    }

    // 船が出るまでの秒 (全員のタスク一覧)。先に乗って待つ人と、化物の人・囚われの人にも、いつ終わるかが分かるように出し続ける
    private static Lifespan _lineLife;
    private static TaskNotice _line;
    private static int _lineSec = -1;

    private static void TickLine(int left)
    {
        if (_line == null || _lineLife == null || _lineLife.IsDead)
        {
            _lineLife = RoleState.Match.Child();
            _line = new TaskNotice(_lineLife, new Color(1f, 0.86f, 0.5f));
            _lineSec = -1;
        }
        if (left < 0) left = 0;
        if (left == _lineSec) { _line.Keep(left > 0); return; }
        _lineSec = left;
        _line.Set(left > 0, left > 0 ? new Text(_airship ? "Voyage.LineAirship" : "Voyage.Line").With("s", left).ToString() : null);
    }

    private static void DropLine()
    {
        _lineLife?.Release();
        _lineLife = null;
        _line = null;
    }

    // 船へ走る人 (生きていて、深淵でない)
    private static bool Runs(PlayerControl p) => PortKit.Alive(p) && p.PlayerId != _abyss && !Captive.Is(p.PlayerId);

    private static PlainShipRoom Room() => ShipSwap.StageRoom(_room);

    // 乗り込めるようになったか (エアシップはスケルドが横付けして渡し板が掛かってから)
    private static bool Ready => !_airship || FlightWire.Mono() >= _end - Sec + SkeldDock.ReadySec;

    // 自分で渡し板を渡ってよい人か (エアシップ)
    internal static bool CanBoard(PlayerControl p) => On && Runs(p) && !Lost.Contains(p.PlayerId);
    internal static bool IsBoarded(byte id) => Boarded.Contains(id);

    private static bool Inside(PlayerControl p)
    {
        return _airship && p && !p.isDummy ? SkeldDock.Aboard(p) : InBoardRoom(p);
    }

    private static bool InBoardRoom(PlayerControl p)
    {
        var r = Room();
        return p && r && PortKit.InRoom(r, p);
    }

    // ---- ボット (ホストの端末だけで考える) ----
    // 乗り込みの間、船へ走る側のボットか (乗った後も true。普段の行動へは戻さない)
    internal static bool BotRuns(PlayerControl p) => On && Runs(p);

    // 乗り込む所に着いていれば乗せる。歩く必要がもう無ければ true
    internal static bool BotBoard(PlayerControl p)
    {
        if (_closed || Boarded.Contains(p.PlayerId)) return true;
        if (!InBoardRoom(p)) return false;
        HostBoard(p); // 渡し板がまだ掛かっていなければ断られるので、部屋の中で待つ
        return true;
    }

    // ボットの行き先: 乗り込む部屋の中の点 (一点に固まらないよう散らす)
    internal static bool BotSpot(System.Random rng, out Vector2 at)
    {
        at = default;
        var r = Room();
        if (!r || !r.roomArea) return false;
        var b = r.roomArea.bounds;
        Vector3 mn = b.min, size = b.size;
        for (int i = 0; i < 12; i++)
        {
            at = FxMath.V2(mn.x + size.x * (float)rng.NextDouble(), mn.y + size.y * (float)rng.NextDouble());
            if (r.roomArea.OverlapPoint(at)) return true;
        }
        at = b.center;
        return true;
    }

    private static string RoomName(SystemTypes room) =>
        TranslationController.Instance ? TranslationController.Instance.GetString(room) : room.ToString();

    // FixedUpdate (RulesHooks から)
    internal static void Tick()
    {
        MapMelt.Tick();
        SkeldDock.Walk();
        DropshipCrew.Walk();
        if (!On) return;
        if (_shipGen != Terrain.GameClock.ShipGen || !ShipStatus.Instance) { Stop(); DropshipLift.Stop(); SkeldDock.Stop(); MapMelt.Stop(); return; }
        double now = FlightWire.Mono();
        var lp = PlayerControl.LocalPlayer;
        // 時間が来る時に通気口の中にいると、替えたスケルドの同じ番号の通気口に入ったままになるので、その前に出す
        if (lp && lp.inVent && now >= _end - 0.5 && lp.MyPhysics && Vent.currentVent) lp.MyPhysics.RpcExitVent(Vent.currentVent.Id);
        // 自分が乗り込む所に入った: ホストへ申し出る (ホストが決めて配る)。
        // 入った瞬間は、ホストの画面の自分がまだ外にいて断られるので、乗った扱いが届くまで申し出直す
        if (lp && Runs(lp) && !Boarded.Contains(lp.PlayerId) && now >= _askAt && now < _end && Ready && (Inside(lp) || _airship && !SkeldDock.On && InBoardRoom(lp)))
        {
            _askAt = now + AskEvery;
            bool noShip = _airship && !SkeldDock.On;
            if (AmongUsClient.Instance.AmHost) HostBoard(lp, noShip);
            else BoardAsk.Send(noShip ? NoShip : lp.PlayerId);
        }
        if (_arrow != null)
        {
            var r = Room();
            if (!Runs(lp) || Boarded.Contains(lp.PlayerId) || !r) { _arrow.Destroy(); _arrow = null; }
            else if (_arrow.Alive) _arrow.Update(_airship ? SkeldDock.Goal : r.roomArea ? r.roomArea.bounds.center : r.transform.position);
        }
        // 残り 10 秒・5 秒の知らせ
        int left = (int)System.Math.Ceiling(_end - now);
        TickLine(left);
        if (lp && Runs(lp) && !Boarded.Contains(lp.PlayerId))
        {
            if (left <= 10 && _noticed < 1) { _noticed = 1; PortKit.Notice(new Text("Voyage.Left").With("s", left).ToString()); Hearing.Self("hall_orin", 0.5f); }
            else if (left <= 5 && _noticed < 2) { _noticed = 2; PortKit.Notice(new Text("Voyage.Left").With("s", left).ToString()); Hearing.Self("hall_orin", 0.5f); }
        }
        // 蓋が閉まって船が飛び立つ (全員の端末で・電文は要らない)
        if (!_lifted && _liftSec > 0f && now >= _end + Wait) { _lifted = true; if (_airship) SkeldDock.Leave(); else DropshipLift.Begin(); }
        if (!AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
        // ホスト: 深淵がいなくなった (切断など)。呼ぶ化物がいないので、乗り込みをやめてマップを元に戻す
        if (!Roles.Impostor.Abyss.Stands(_abyss, _byAbyss)) { HostCancel(); return; }
        // ホスト: 時間が来たら、乗っていない人を粒にする
        // (間際に入った人の申し出が届くまで少し待ってから締め切る)
        if (!_closed && now >= _end + CloseSlack)
        {
            _closed = true;
            foreach (var p in PlayerControl.AllPlayerControls)
            {
                if (!Runs(p) || Boarded.Contains(p.PlayerId)) continue;
                // 締め切りの間際に入って申し出が届いていない人も、船の中にいれば乗せる
                if (Inside(p) || _airship && !p.isDummy && SkeldDock.OnPlank(p)) { BoardCall.Send(p.PlayerId); OnBoard(p.PlayerId); continue; }
                LostCall.Send(p.PlayerId);
                OnLost(p.PlayerId);
            }
            PortKit.After(LostSec, HostVanishLost);
        }
        // 途中でホストが替わっても、新しいホストが同じ時刻に次へ進める
        if (_closed && !_finished && now >= _end + (_liftSec > 0f ? Wait + _liftSec + LiftTail : AfterSec)) { _finished = true; HostFinish(); }
    }

    // ホスト: 乗り込む所に入った人を乗せる (本当に入っているかを見る)
    private static void HostBoard(PlayerControl p, bool noShip = false)
    {
        if (!On || _closed || !Runs(p) || Boarded.Contains(p.PlayerId)) return;
        if (!Ready) return; // 申し出直しが次の間隔で届く
        if (!Inside(p) && !(noShip && InBoardRoom(p)) && !p.isDummy)
        {
            Plugin.Logger.LogInfo($"[Voyage] board refused {p.PlayerId}: outside on host");
            return;
        }
        BoardCall.Send(p.PlayerId);
        OnBoard(p.PlayerId);
    }

    private static void OnBoard(byte id)
    {
        if (!On || !Boarded.Add(id)) return;
        var p = PortKit.ById(id);
        if (!p) return;
        if (_airship) SkeldDock.Embark(p, FlightWire.Mono() > _end - 2.5); // 歩いて中へ入った人はそのまま船の中で待つ。板の途中の人は渡り切らせる
        else DropshipCrew.Board(p, FlightWire.Mono() > _end - 2.5);
        if (p.AmOwner)
        {
            if (!_airship) p.moveable = false;
            PortKit.Notice(new Text(_airship ? "Voyage.BoardedAirship" : "Voyage.Boarded").ToString());
            Hearing.Self("station_up", 0.5f);
            if (_airship && p == PlayerControl.LocalPlayer) SkeldDock.Watch();
        }
        Plugin.Logger.LogInfo($"[Voyage] boarded {id}");
    }

    // 乗り遅れた人の体が粒になって消える (全員の端末で)
    private static void OnLost(byte id)
    {
        if (!On || !Lost.Add(id)) return;
        var p = PortKit.ById(id);
        if (!p) return;
        AshFade.Play(p, LostSec);
        if (p.AmOwner)
        {
            p.moveable = false;
            PortKit.Notice(new Text("Voyage.Lost").ToString());
        }
        Plugin.Logger.LogInfo($"[Voyage] lost {id}");
    }

    private static void HostVanishLost()
    {
        foreach (byte id in Lost)
        {
            var p = PortKit.ById(id);
            if (PortKit.Alive(p)) PortKit.HostVanish(p, p, PortKit.Harm.Fated);
        }
    }

    // ホスト: 乗り込みが終わった。旅の映像を流し、終わったら化物との戦いへ (スケルドへ船を替えて全員を運ぶ)
    private static void HostFinish()
    {
        if (!On) return;
        var abyss = PortKit.ById(_abyss);
        var husk = _husk;
        // 締め切りの直後にホストを引き継いだ時は、乗り遅れた人を倒す予約がまだ来ていない (もう倒れた人は飛ばす)
        HostVanishLost();
        // 誰も乗れなかった: 戦う人がいないので、旅の映像と戦いを通さずに化物の勝ちで終える
        bool nobody = !GameEnd.Held && !Battle.AnyFighter(_abyss);
        FinishCall.Send(0);
        Stop();
        Annex.HostShut();
        if (nobody)
        {
            Plugin.Logger.LogInfo("[Voyage] nobody boarded -> monster wins");
            GameEnd.WinBySabotage(BattlePledge.MonsterResult());
            return;
        }
        if (VoyageFilm.HostBegin(_abyss, husk)) return;
        string no = abyss ? Battle.HostStart(abyss, husk) : "no abyss";
        if (no == null) return;
        // 映像も戦いも始められなかった: 溶けたマップのまま残さず、元の試合へ戻す
        Plugin.Logger.LogWarning($"[Voyage] battle refused: {no}");
        HostCancel();
    }

    private static readonly RemoteCall<byte> FinishCall = new("Voyage.Finish", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => { if (v == 1) Cancel(); else Stop(); });

    private static void HostCancel()
    {
        FinishCall.Send(1);
        Cancel();
        Annex.HostShut();
    }

    // 戦いへ進まずにやめる: 溶けたマップと小さな船も元に戻す
    private static void Cancel()
    {
        Stop();
        DropshipLift.Stop();
        SkeldDock.Stop();
        MapMelt.Stop();
        TimeRewind.Clear(); // 船の中へ歩いて入っていた間の位置へは戻さない
        Rules.GameRules.ShowReport();
        Plugin.Logger.LogInfo("[Voyage] canceled");
    }

    // 乗り込みを終える (戦いが始まる・試合が替わった)。乗った人の姿と動きを戻す (戦いは全員をスケルドへ運ぶ)
    internal static void Stop()
    {
        if (!On) return;
        On = false;
        DropLine();
        _arrow?.Destroy();
        _arrow = null;
        SkeldDock.Land();
        DropshipCrew.Land();
        foreach (byte id in Boarded)
        {
            var p = PortKit.ById(id);
            if (!p) continue;
            if (PortKit.Alive(p)) p.Visible = true;
            if (p.AmOwner) p.moveable = true;
        }
        var lp = PlayerControl.LocalPlayer;
        if (lp && Lost.Contains(lp.PlayerId)) lp.moveable = true;
        Boarded.Clear();
        Lost.Clear();
        Plugin.Logger.LogInfo("[Voyage] end");
    }

    internal static string Describe() =>
        $"on={On} room={_room} left={(On ? System.Math.Max(0, _end - FlightWire.Mono()) : 0):0.0} boarded=[{string.Join(",", Boarded)}] lost=[{string.Join(",", Lost)}] closed={_closed}";
}
