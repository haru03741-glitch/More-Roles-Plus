using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 宇宙の化物との戦い: 3D の艦隊戦を試合の中の出来事にする芯 (呼ぶ役職からは HostStart を呼ぶだけ)。
// 呼んだ人の体はその場に抜け殻で残り、本人は 3D で化物 (形 1・チーム 1) を操る。全員に警報が鳴り、制限時間の間は会議を呼べない。
// クルーは航行の部屋の席に着いて 3D でスケルドを操る / 抜け殻を探して触る。終わり方:
//   化物の耐久 0・抜け殻に触る → 呼んだ人は体へ戻って少しの間動けない (触った人にだけ呼んだ人が分かる)
//   時間切れ・スケルドの船体の耐久 0 → インポスターの勝ち
// 始まり・席・終わりはホストが決めて配る。全員が同じ状態 (残り時間・席・耐久) を持つので、ホストが替わっても続く
internal static class Battle
{
    internal enum EndReason : byte { MonsterDown, Touched, Timeout, HullDestroyed, AbyssGone, Aborted }

    // 値 (確かめ用に flight battle set で替える)
    internal static float DurationSec = 75f;   // 戦いの制限時間
    internal static float StunSec = 5f;        // 体へ戻った後の動けない秒
    internal static float HullMax = 300f;      // スケルドの船体の耐久 (席を替わっても続く)
    internal static float MonsterMax = 400f;   // 化物の耐久
    internal static float TouchReach = 1f;     // 抜け殻に触れる距離
    internal static float BlastEvery = 30f;    // 同じ区画にこれだけ当たるたびに、2D のその部屋が壊れる
    private const float BlastRadius = 1.6f;
    private const float NearHusk = 3f;         // 触るボタンを出す距離

    internal static bool Active { get; private set; }
    internal static byte AbyssId { get; private set; } = 255;
    internal static int SeatPid { get; private set; } = -1;
    private static double _endsAt;
    private static int _shipGen;
    // 全員が持つ耐久の写し (ホストが配った値・ホストが替わったら新しいホストがここから持ち直す)
    internal static float HullHp { get; private set; }
    internal static float MonsterHp { get; private set; }
    private static readonly float[] SectorDmg = new float[14]; // 区画 0..13 (RoomOf と同じ順)
    internal static int Blasts; // 確認用: 2D の部屋を壊した数
    internal static string LastEnd = "-";

    // 3D に入る前の値 (出たら戻す)
    private static int _savedStage, _savedModel, _savedTeam;
    private static bool _inArena; // 自分がこの戦いで 3D に入っている
    private static double _alarmAt;
    private static readonly Color AlarmRed = new(1f, 0f, 0f, 0.37254903f); // 本編の原子炉の点滅と同じ色
    private const string HuskKey = "BattleHusk", StunKey = "BattleStun";

    internal static bool LocalIsAbyss => Active && PlayerControl.LocalPlayer && PlayerControl.LocalPlayer.PlayerId == AbyssId;
    internal static bool LocalSeated => Active && PlayerControl.LocalPlayer && PlayerControl.LocalPlayer.PlayerId == SeatPid;
    // 化物を操っている間は 3D から自分で出られない (抜け殻を見つけられるか・倒されるか・時間切れまで)
    internal static bool LocksLeave => LocalIsAbyss;
    internal static float Left => Active ? Mathf.Max(0f, (float)(_endsAt - FlightWire.Mono())) : 0f;

    internal static float MaxHp(int model) => model == 0 ? HullMax : MonsterMax;

    // ホストが耐久を持ち始める時の値 (戦いの間は船体と化物の今の耐久・外では満タン)
    internal static float SeedHp(int model, float full)
    {
        if (!Active) return full;
        return model == 0 ? HullHp : MonsterHp;
    }

    // ---- 電文 ----
    private static readonly RemoteCall<(byte abyss, float x, float y, float sec)> StartCall = new("Battle.Start", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.x); w.Write(m.y); w.Write(m.sec); },
        r => (r.ReadByte(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), (_, m) => OnStart(m.abyss, m.sec));
    private static readonly RemoteCall<byte> SeatCall = new("Battle.Seat", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnSeat(v == 255 ? -1 : v));
    private static readonly RemoteCall<(byte reason, byte who)> EndCall = new("Battle.End", Route.HostToAll,
        (w, m) => { w.Write(m.reason); w.Write(m.who); }, r => (r.ReadByte(), r.ReadByte()), (_, m) => OnEnd((EndReason)m.reason, m.who));
    // 客 → ホスト: 0 = 席に着く・1 = 席を立つ・2 = 抜け殻に触る・3 = 化物の人が 3D に入れなかった (戦いを打ち切る)
    private static readonly RemoteCall<byte> AskCall = new("Battle.Ask", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => HostAsk(s, v), perSecond: 6);

    // ---- ホスト ----
    // abyss が化物を呼ぶ。断る時は理由を返す
    internal static string HostStart(PlayerControl abyss)
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return "not host";
        if (Active) return "already";
        var ship = ShipStatus.Instance;
        if (!ship || MeetingHud.Instance) return "no game";
        if (ship.Type != ShipStatus.MapType.Ship) return "skeld only";
        if (!PortKit.Alive(abyss)) return "not alive";
        Vector2 at = abyss.GetTruePosition();
        StartCall.Send((abyss.PlayerId, at.x, at.y, DurationSec));
        OnStart(abyss.PlayerId, DurationSec);
        return null;
    }

    private static void HostAsk(PlayerControl sender, byte kind)
    {
        if (!Active || !sender) return;
        switch (kind)
        {
            case 0: if (CanSit(sender)) HostSeat(sender.PlayerId); break;
            case 1: if (SeatPid == sender.PlayerId) HostSeat(-1); break;
            case 2: if (CanTouch(sender)) HostEnd(EndReason.Touched, sender.PlayerId); break;
            case 3: if (sender.PlayerId == AbyssId) HostEnd(EndReason.Aborted); break;
        }
    }

    private static void HostSeat(int pid)
    {
        SeatCall.Send(pid < 0 ? (byte)255 : (byte)pid);
        OnSeat(pid);
    }

    internal static void HostEnd(EndReason why, int who = 255)
    {
        var c = AmongUsClient.Instance;
        if (!Active || !c || !c.AmHost) return;
        EndCall.Send(((byte)why, (byte)who));
        OnEnd(why, (byte)who);
        if (why is EndReason.Timeout or EndReason.HullDestroyed) GameEnd.WinTeamBySabotage(Team.Impostor);
    }

    // ホスト: 撃った人の報告で耐久を減らした後 (FlightWire.OnHit から)
    internal static void HostDamaged(int pid, int model, float hp, float dmg, int sector)
    {
        if (!Active) return;
        if (pid == AbyssId && model == 1)
        {
            MonsterHp = hp;
            if (hp <= 0) HostEnd(EndReason.MonsterDown);
            return;
        }
        if (model != 0 || pid != SeatPid) return;
        HullHp = hp;
        if (sector >= 0 && sector < SectorDmg.Length)
        {
            SectorDmg[sector] += dmg;
            if (SectorDmg[sector] >= BlastEvery) { SectorDmg[sector] = 0; BlastRoom(sector); }
        }
        if (hp <= 0) HostEnd(EndReason.HullDestroyed);
    }

    // 3D の船の区画 → 2D のスケルドの部屋
    private static readonly SystemTypes[] RoomOf =
    {
        SystemTypes.Nav, SystemTypes.Weapons, SystemTypes.Shields, SystemTypes.LifeSupp, SystemTypes.Cafeteria, SystemTypes.Admin, SystemTypes.Storage,
        SystemTypes.Comms, SystemTypes.Electrical, SystemTypes.MedBay, SystemTypes.Security, SystemTypes.UpperEngine, SystemTypes.LowerEngine, SystemTypes.Reactor,
    };

    private static void BlastRoom(int sector)
    {
        var ship = ShipStatus.Instance;
        if (!ship || sector >= RoomOf.Length) return;
        var want = RoomOf[sector];
        PlainShipRoom room = null;
        foreach (var r in ship.AllRooms) if (r && r.RoomId == want && r.roomArea) { room = r; break; }
        if (!room) return;
        var b = room.roomArea.bounds;
        Vector2 at = b.center;
        for (int i = 0; i < 8; i++)
        {
            var p = new Vector2(Random.Range(b.min.x, b.max.x), Random.Range(b.min.y, b.max.y));
            if (room.roomArea.OverlapPoint(p)) { at = p; break; }
        }
        var res = Terrain.TerrainApi.WorldBlast(at, BlastRadius);
        if (!res.Ok) { Plugin.Logger.LogInfo($"battle: room blast refused ({res.Why})"); return; }
        Terrain.TerrainApi.WorldIgnite(at, 0.5f, 0.6f);
        Blasts++;
    }

    private static bool CanSit(PlayerControl p) =>
        SeatPid < 0 && PortKit.Alive(p) && p.PlayerId != AbyssId && !p.inVent && InNav(p.GetTruePosition());

    private static bool CanTouch(PlayerControl p)
    {
        if (!PortKit.Alive(p) || p.PlayerId == AbyssId || p.PlayerId == SeatPid || p.inVent) return false;
        if (PortKit.IsImpostor(p) || PortKit.IsMad(p)) return false;
        var husk = PortKit.ById(AbyssId);
        return husk && Vector2.Distance(p.GetTruePosition(), husk.GetTruePosition()) <= TouchReach + 0.25f;
    }

    private static PlainShipRoom _nav;
    private static bool InNav(Vector2 at)
    {
        var ship = ShipStatus.Instance;
        if (!ship) return false;
        if (!_nav || _nav.RoomId != SystemTypes.Nav)
        {
            _nav = null;
            foreach (var r in ship.AllRooms) if (r && r.RoomId == SystemTypes.Nav && r.roomArea) { _nav = r; break; }
        }
        return _nav && _nav.roomArea.OverlapPoint(at);
    }

    // ---- 全員 ----
    private static void OnStart(byte abyss, float sec)
    {
        if (Active || !ShipStatus.Instance) return;
        Active = true;
        AbyssId = abyss;
        SeatPid = -1;
        _endsAt = FlightWire.Mono() + Mathf.Clamp(sec, 5f, 600f);
        _shipGen = Terrain.GameClock.ShipGen;
        HullHp = HullMax;
        MonsterHp = MonsterMax;
        System.Array.Clear(SectorDmg, 0, SectorDmg.Length);
        Blasts = 0;
        LastEnd = "-";
        Plugin.Logger.LogInfo($"battle: start abyss={abyss} sec={sec}");
        _alarmAt = 0;
        PortKit.Notice(new Text("Battle.Started"));
        var lp = PlayerControl.LocalPlayer;
        if (lp && lp.PlayerId == abyss)
        {
            MoveSpeed.Add(HuskKey, 0f, 9999f);
            EnterArena(1, 1);
        }
    }

    private static void OnSeat(int pid)
    {
        if (!Active) return;
        int was = SeatPid;
        SeatPid = pid;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        if (pid == lp.PlayerId && was != pid)
        {
            MoveSpeed.Add(HuskKey, 0f, 9999f);
            EnterArena(0, 0);
        }
        else if (was == lp.PlayerId && pid != was)
        {
            MoveSpeed.Remove(HuskKey);
            LeaveArena();
        }
    }

    private static void OnEnd(EndReason why, byte who)
    {
        if (!Active) return;
        Active = false;
        LastEnd = why.ToString();
        Plugin.Logger.LogInfo($"battle: end {why} who={who}");
        var lp = PlayerControl.LocalPlayer;
        bool wasAbyss = lp && lp.PlayerId == AbyssId;
        bool wasSeat = lp && lp.PlayerId == SeatPid;
        SeatPid = -1;
        _readoutLife?.Release();
        _readoutLife = null;
        _readout = null;
        if (wasAbyss || wasSeat)
        {
            MoveSpeed.Remove(HuskKey);
            LeaveArena();
        }
        if (wasAbyss && why is EndReason.MonsterDown or EndReason.Touched) MoveSpeed.Add(StunKey, 0f, StunSec);
        if (lp && who == lp.PlayerId && why == EndReason.Touched)
        {
            var abyss = PortKit.ById(AbyssId);
            string name = abyss && abyss.Data != null ? abyss.Data.PlayerName : "?";
            PortKit.Notice(new Text("Battle.TouchedYou").With("name", name));
        }
        else if (why is EndReason.MonsterDown or EndReason.Touched) PortKit.Notice(new Text(why == EndReason.Touched ? "Battle.Severed" : "Battle.Repelled"));
        // 会議を止めていた間に隠した通報のボタンを戻す (生きていて会議ありの試合なら)
        var hud = Vanilla.Hud;
        if (hud && hud.ReportButton && lp && lp.Data != null && !lp.Data.IsDead && !Rules.GameRules.MeetingsOff && !Arena.Active)
            hud.ReportButton.gameObject.SetActive(true);
    }

    // 全員: 1 秒ごとに原子炉と同じ赤い点滅と警報音 (本編の点滅は原子炉が止まっていると続かないので自分で回す)。
    // 光や音を切る端末の設定はサボタージュの警報と同じ物に従う
    private static void TickAlarm(double now)
    {
        if (now < _alarmAt || MeetingHud.Instance) return;
        _alarmAt = now + 1.0;
        if (Menu.ClientOptions.SabotageFlash.Value) PortKit.Flash(AlarmRed, 0.9f);
        var ship = ShipStatus.Instance;
        if (Menu.ClientOptions.SabotageAlarm.Value && ship && ship.SabotageSound && SoundManager.Instance)
            SoundManager.Instance.PlaySound(ship.SabotageSound, false, 1f, null);
    }

    private static void EnterArena(int model, int team)
    {
        if (Arena.Active) Arena.Exit();
        _savedStage = Arena.Stage; _savedModel = Arena.LocalModel; _savedTeam = Arena.LocalTeam;
        Arena.Stage = 0; // 戦場は軌道の上の宇宙
        Arena.LocalModel = model;
        Arena.LocalTeam = team;
        string r;
        try { r = Arena.Enter(0); }
        catch (System.Exception e) { Plugin.Logger.LogError($"battle: enter {e}"); Arena.Exit(); r = e.GetType().Name; }
        _inArena = r == "ok";
        if (_inArena) return;
        Plugin.Logger.LogWarning($"battle: enter failed {r}");
        RestoreArena();
        // 化物を操れないまま抜け殻で時間切れを待つことにならないよう、戦いを打ち切ってもらう。席の人は席を立つ
        if (model == 1) DebugAsk(3);
        else { MoveSpeed.Remove(HuskKey); DebugAsk(1); }
    }

    private static void LeaveArena()
    {
        if (Arena.Active) Arena.Exit();
        if (_inArena) RestoreArena();
        _inArena = false;
    }

    private static void RestoreArena()
    {
        Arena.Stage = _savedStage; Arena.LocalModel = _savedModel; Arena.LocalTeam = _savedTeam;
    }

    // 全員: ホストが配った耐久の写し (FlightWire.OnHp から)
    internal static void NoteHp(int pid, float hp)
    {
        if (!Active) return;
        if (pid == AbyssId) MonsterHp = hp;
        else if (pid == SeatPid) HullHp = hp;
    }

    private static double _checkAt;
    private static Lifespan _readoutLife;
    private static HudReadout _readout;
    private static int _shownSec = -1, _shownHull = -1, _shownMonster = -1;

    // 毎フレーム (Plugin の Update から)
    internal static void Tick()
    {
        if (!Active) return;
        var lp = PlayerControl.LocalPlayer;
        // 船が替わった (試合の終わり・ロビー) は配る物なしで片付ける
        if (!ShipStatus.Instance || _shipGen != Terrain.GameClock.ShipGen || !lp) { Reset(); return; }
        // 席の人・化物の人が 3D を出た (Esc・会議・失敗): 席は立つ。化物の人は入り直す
        if (_inArena && !Arena.Active)
        {
            _inArena = false;
            RestoreArena();
            if (LocalSeated)
            {
                MoveSpeed.Remove(HuskKey);
                if (AmongUsClient.Instance.AmHost) HostSeat(-1); else AskCall.Send(1);
            }
            else if (LocalIsAbyss && !MeetingHud.Instance && PortKit.Alive(lp)) EnterArena(1, 1);
        }
        // 席の人が 2D で倒された
        if (_inArena && LocalSeated && !PortKit.Alive(lp)) LeaveArena();

        double now = FlightWire.Mono();
        if (now >= _checkAt)
        {
            _checkAt = now + 0.1;
            TickAlarm(now);
            TickReadout();
            if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostTick(now);
        }
    }

    private static void HostTick(double now)
    {
        if (MeetingHud.Instance) { HostEnd(EndReason.Aborted); return; }
        if (!PortKit.Alive(PortKit.ById(AbyssId))) { HostEnd(EndReason.AbyssGone); return; }
        if (SeatPid >= 0 && !PortKit.Alive(PortKit.ById((byte)SeatPid))) HostSeat(-1);
        if (now >= _endsAt) HostEnd(EndReason.Timeout);
    }

    private static void TickReadout()
    {
        if (!Vanilla.Hud) return;
        if (_readout == null)
        {
            _readoutLife = RoleState.Match.Child();
            _readout = new HudReadout(_readoutLife, null, new Color(1f, 0.25f, 0.2f));
            _shownSec = -1;
        }
        int sec = Mathf.CeilToInt(Left);
        int hull = Mathf.CeilToInt(HullHp / HullMax * 100f), monster = Mathf.CeilToInt(MonsterHp / MonsterMax * 100f);
        if (sec == _shownSec && hull == _shownHull && monster == _shownMonster) return;
        _shownSec = sec; _shownHull = hull; _shownMonster = monster;
        _readout.Set(true, new Text("Battle.Readout").With("sec", sec).With("hull", hull).With("monster", monster), Left / Mathf.Max(DurationSec, 1f));
    }

    // 船が替わった・試合を抜けた: 配る物なしで手元を片付ける
    internal static void Reset()
    {
        if (!Active && !_inArena) return;
        bool wasMine = LocalIsAbyss || LocalSeated;
        Active = false;
        SeatPid = -1;
        AbyssId = 255;
        _readoutLife?.Release();
        _readoutLife = null;
        _readout = null;
        if (wasMine || _inArena) { MoveSpeed.Remove(HuskKey); LeaveArena(); }
    }

    // ---- 自分の端末: 席に着く / 抜け殻に触るボタン (RoleFrame.Tick から) ----
    private static Lifespan _buttonLife;
    private static ModButton _button;
    private static int _buttonCheck;
    private static int _buttonKind = -1; // 0 = 席・2 = 触る

    internal static void TickButton()
    {
        if (!Active && _buttonLife == null) return;
        if (++_buttonCheck < 6) return;
        _buttonCheck = 0;
        int kind = Active ? WantButton() : -1;
        if (kind != _buttonKind || (kind >= 0 && (_buttonLife == null || _buttonLife.IsDead)))
        {
            _buttonLife?.Release();
            _buttonLife = null;
            _button = null;
            _buttonKind = kind;
            if (kind < 0 || !Vanilla.Hud) { _buttonKind = -1; return; }
            byte k = (byte)kind;
            _buttonLife = RoleState.Match.Child();
            _button = ModButton.Create(_buttonLife, ButtonIcons.Get("rescue_pull"), new Text(kind == 0 ? "Battle.Sit" : "Battle.Touch"), 0f, () =>
            {
                if (!Active) return false;
                if (AmongUsClient.Instance.AmHost) HostAsk(PlayerControl.LocalPlayer, k); else AskCall.Send(k);
                return true;
            });
        }
    }

    private static int WantButton()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!PortKit.Alive(lp) || lp.inVent || Arena.Active || MeetingHud.Instance) return -1;
        if (lp.PlayerId == AbyssId) return -1;
        Vector2 me = lp.GetTruePosition();
        if (!PortKit.IsImpostor(lp) && !PortKit.IsMad(lp))
        {
            var husk = PortKit.ById(AbyssId);
            if (husk && Vector2.Distance(me, husk.GetTruePosition()) <= NearHusk) return 2;
        }
        if (SeatPid < 0 && InNav(me)) return 0;
        return -1;
    }

    // 確認用
    internal static string Stat() =>
        $"active={Active} abyss={AbyssId} seat={SeatPid} left={Left:0.0} hull={HullHp:0.0}/{HullMax} monster={MonsterHp:0.0}/{MonsterMax} blasts={Blasts} inArena={_inArena} last={LastEnd} button={_buttonKind}";

    // 確かめ用: 自分の端末から頼む (0 = 席・1 = 立つ・2 = 触る)
    internal static void DebugAsk(byte kind)
    {
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostAsk(PlayerControl.LocalPlayer, kind); else AskCall.Send(kind);
    }
}
