using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物との戦いの間のサボタージュ。化物の技 (光の柱・噛みつき・大技) が席の船に当たった時にだけ起きる。
//   待ちが明けていれば、当たるたびに AutoChance で化物が自分で起こす。眷属は「次に当たった時に起こす」を仕掛けるだけ
//   (起きる物はいつも化物の技と同時なので、化物が起こしたのか眷属が仕掛けたのかを外から分けられない)。
// 根の侵食 = 部屋の床を割って根の芯が出て、根が這って広がる。その部屋のタスクと棺の作業と受け持ちが止まり、芯のそばで断つと戻る。
// 窓のヘドロ = 席の人の 3D の画面にヘドロがかかって見えにくくなる。航行の部屋にいる人 (席の人を除く) が拭くと戻る・拭かれなくても時間で薄れる。
// 決めるのはホスト。状態は全員が持つ (芯の場所・部屋・ヘドロの有無)。
internal static class BattleBlight
{
    internal const byte Sludge = 1, Creep = 2;

    internal static float AutoChance = 0.3f;   // 待ちが明けて化物の技が当たった時、化物が自分で起こす割合
    internal static float Cooldown = 35f;      // 起きてから次に起きるまで (化物と眷属で共用)
    internal static float CutSec = 5f;         // 1 人で根を断ち切るまで (2 人なら倍の速さ・それより多くても同じ)
    internal static float CutReach = 1.4f, CutLeave = 1.8f; // 根の広がり (横 ±1.2) の内側ならどこからでも
    internal static float WipeSec = 4f;        // 1 人で窓を拭き終えるまで (2 人なら倍の速さ)
    internal static float SludgeSec = 40f;     // 拭かれなければこれだけで薄れて消える

    // ---- 全員が持つ状態 ----
    internal static byte CreepRoom { get; private set; } = 255; // 255 = 無い
    private static PlainShipRoom _creepRoom;                      // その部屋 (始まった時に 1 回引く)
    internal static Vector2 CreepAt { get; private set; }
    internal static float CutProgress { get; private set; }     // 0..1 (ホストが配る)
    internal static int Cutters { get; private set; }
    internal static bool CreepOn => CreepRoom != 255;
    internal static bool SludgeOn { get; private set; }
    internal static float WipeProgress { get; private set; }
    internal static int Wipers { get; private set; }
    internal static string Last = "-";                          // 確認用

    // ---- ホスト ----
    private static double _readyAt;
    // 仕掛けた物 (仕掛けた人ごとに 1 つ・仕掛けた順)。与した人が何人いても互いの仕掛けを上書きしない (上書きの知らせはほかの仕掛け手の有無を漏らす)
    private static readonly List<(byte by, byte kind, byte room)> Arms = new();
    private static readonly HashSet<byte> Working = new(), Wiping = new();
    private static readonly List<byte> Drop = new();
    private static float _cut, _wipe;
    private static double _cutAt, _sentAt, _wipeSentAt, _sludgeEnds;
    private static int _sentPct = -1, _sentN = -1, _wipeSentPct = -1, _wipeSentN = -1;

    private static readonly RemoteCall<(byte kind, byte room, float x, float y)> StartCall = new("Blight.Start", Route.HostToAll,
        (w, m) => { w.Write(m.kind); w.Write(m.room); w.Write(m.x); w.Write(m.y); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadSingle(), r.ReadSingle()), (_, m) => OnStart(m.kind, m.room, new Vector2(m.x, m.y)));
    // 0 = 断たれた・拭き終えた / 1 = 時間で薄れた
    private static readonly RemoteCall<(byte kind, byte how)> EndCall = new("Blight.End", Route.HostToAll,
        (w, m) => { w.Write(m.kind); w.Write(m.how); }, r => (r.ReadByte(), r.ReadByte()), (_, m) => OnEnd(m.kind, m.how));
    // 断つ・拭く進み (0..100) と手を掛けている人数
    private static readonly RemoteCall<(byte kind, byte pct, byte n)> CutCall = new("Blight.Cut", Route.HostToAll,
        (w, m) => { w.Write(m.kind); w.Write(m.pct); w.Write(m.n); }, r => (r.ReadByte(), r.ReadByte(), r.ReadByte()), (_, m) => OnProgress(m.kind, m.pct, m.n));
    // 客 → ホスト: 断ち始める・拭き始める (true) / 手を離す (false)
    private static readonly RemoteCall<(byte kind, bool on)> WorkCall = new("Blight.Work", Route.ToHost,
        (w, m) => { w.Write(m.kind); w.Write(m.on); }, r => (r.ReadByte(), r.ReadBoolean()), (s, m) => HostWork(s, m.kind, m.on), perSecond: 6);
    // 眷属・与した人 → ホスト: 次に化物の技が当たった時に起こす物 (種類・部屋)
    private static readonly RemoteCall<(byte kind, byte room)> ArmCall = new("Blight.Arm", Route.ToHost,
        (w, m) => { w.Write(m.kind); w.Write(m.room); }, r => (r.ReadByte(), r.ReadByte()), (s, m) => HostArm(s, m.kind, m.room), perSecond: 4);   // 押す側は 0.3 秒に 1 回まで (KinSabotage)
    // ホスト → 仕掛けた人だけ: 仕掛けた物が起きた
    private static readonly RemoteCall<byte> FiredCall = new("Blight.Fired", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnFired(v));

    // 根が這える部屋と芯の置き場 (反転していないスケルドの座標・反転マップでは x を返す)。
    // 根 (横 ±1.2・縦 ±0.55) が家具や壁に隠れず、船の外へもはみ出さない所を、部屋ごとに実機で並べて選んだ。
    // 上下のエンジンは大きなエンジンの絵が床の大半を覆って根が隠れるので入れない
    private static readonly (SystemTypes room, float x, float y)[] Spots =
    {
        (SystemTypes.Nav, 17.42f, -5.40f), (SystemTypes.Weapons, 7.45f, 1.10f), (SystemTypes.Shields, 8.00f, -12.68f),
        (SystemTypes.LifeSupp, 6.27f, -3.76f), (SystemTypes.Cafeteria, -4.02f, 1.19f), (SystemTypes.Cafeteria, 2.20f, 1.44f),
        (SystemTypes.Admin, 3.50f, -8.00f), (SystemTypes.Storage, -0.70f, -15.65f), (SystemTypes.Storage, -3.51f, -10.88f),
        (SystemTypes.Comms, 2.63f, -16.06f), (SystemTypes.Electrical, -9.29f, -12.07f), (SystemTypes.MedBay, -6.96f, -4.22f),
        (SystemTypes.Security, -13.38f, -4.26f), (SystemTypes.Reactor, -21.10f, -6.00f),
    };
    private static readonly SystemTypes[] Rooms =
    {
        SystemTypes.Nav, SystemTypes.Weapons, SystemTypes.Shields, SystemTypes.LifeSupp, SystemTypes.Cafeteria, SystemTypes.Admin, SystemTypes.Storage,
        SystemTypes.Comms, SystemTypes.Electrical, SystemTypes.MedBay, SystemTypes.Security, SystemTypes.Reactor,
    };

    // 置き場の表はスケルドの物 (左右反転は船の向きで返す)。ほかのマップの船の上では使えない (戦いの間はスケルドへ替えるので使える)
    internal static bool HasSpots => Rules.MapRules.MapId == 0 || ShipSwap.Active;

    internal static bool CanCreepIn(SystemTypes room) => System.Array.IndexOf(Rooms, room) >= 0;
    internal static SystemTypes[] CreepRooms => Rooms;

    // その部屋の最初の芯の置き場 (今の船の向きで)
    internal static bool SpotOf(SystemTypes room, out Vector2 at)
    {
        foreach (var sp in Spots)
            if (sp.room == room) { at = new Vector2(sp.x * ShipMotion.Nose, sp.y); return true; }
        at = default;
        return false;
    }

    // ホスト: 戦いが始まった
    internal static void HostReset()
    {
        _readyAt = FlightWire.Mono() + Cooldown * 0.5;
        Arms.Clear();
        Working.Clear();
        Wiping.Clear();
        _cut = _wipe = 0f;
        _sentPct = _sentN = _wipeSentPct = _wipeSentN = -1;
    }

    // ホスト: 化物の技が席の船に当たった (Battle の当たりの確かめを通った後)
    internal static void HostOnHit()
    {
        var c = AmongUsClient.Instance;
        if (!Battle.Active || !c || !c.AmHost) return;
        double now = FlightWire.Mono();
        if (now < _readyAt) return;
        // 仕掛けた順に、今起こせる物を 1 つだけ起こす (同じ種類が起きている間の物は次の当たりまで残す)
        for (int i = 0; i < Arms.Count; i++)
        {
            var (by, kind, room) = Arms[i];
            if ((kind == Creep && CreepOn) || (kind == Sludge && SludgeOn)) continue;
            if (!BattlePledge.CanBlight(by)) { Arms.RemoveAt(i--); continue; }
            if (!(kind == Sludge ? HostStartSludge() : HostStartCreep((SystemTypes)room))) continue;
            Arms.RemoveAt(i);
            _readyAt = now + Cooldown;
            var kp = PortKit.ById(by);
            if (kp && kp.AmOwner) OnFired(by);
            else if (kp && !Dev.Dummy.Owns(kp)) FiredCall.Send(by, kp.OwnerId);
            return;
        }
        if (Random.value >= AutoChance) return;
        // 化物が自分で起こす: 起きていない方から選ぶ
        bool sludge = !SludgeOn && (CreepOn || Random.value < 0.5f);
        if (sludge ? HostStartSludge() : !CreepOn && HostStartAnyCreep()) _readyAt = now + Cooldown;
    }

    private static bool HostStartAnyCreep() => HostStartCreep(Rooms[Random.Range(0, Rooms.Length)]);

    // 確かめ用 (ホスト): 待ちを無視して席の窓にヘドロをかける
    internal static bool HostForceSludge() => Battle.Active && !SludgeOn && HostStartSludge();

    private static bool HostStartSludge()
    {
        _sludgeEnds = FlightWire.Mono() + SludgeSec;
        _wipe = 0f;
        Wiping.Clear();
        StartCall.Send((Sludge, 255, 0f, 0f));
        OnStart(Sludge, 255, default);
        return true;
    }

    // 確かめ用 (ホスト): 待ちを無視してその部屋に根を這わせる
    internal static bool HostForce(SystemTypes room) => Battle.Active && !CreepOn && HostStartCreep(room);

    private static bool HostStartCreep(SystemTypes room)
    {
        if (!CanCreepIn(room) || !CoreSpot(room, out var at)) return false;
        StartCall.Send((Creep, (byte)room, at.x, at.y));
        OnStart(Creep, (byte)room, at);
        return true;
    }

    // 芯を置く所: その部屋の置き場から選ぶ (壊れた床などで立てなければ次の置き場)
    private static bool CoreSpot(SystemTypes room, out Vector2 at)
    {
        at = default;
        int first = Random.Range(0, Spots.Length), found = 0;
        for (int i = 0; i < Spots.Length; i++)
        {
            var s = Spots[(first + i) % Spots.Length];
            if (s.room != room) continue;
            var p = new Vector2(s.x * ShipMotion.Nose, s.y);
            if (found++ == 0) at = p;
            if (Stand(p)) { at = p; return true; }
        }
        return found > 0;
    }

    // そばの芯の置き場 (全員の端末で同じ答え・乱数も床の状態も使わない)。
    // p が根の這える部屋の中ならその部屋の置き場から一番近い所、外 (廊下・エンジン) なら全部の置き場から一番近い所
    internal static bool SpotNear(Vector2 p, out SystemTypes room, out Vector2 at)
    {
        room = default;
        at = default;
        SystemTypes inside = default;
        bool hasInside = false;
        foreach (var r in Rooms)
        {
            var pr = RoomOf(r);
            if (pr && pr.roomArea.OverlapPoint(p)) { inside = r; hasInside = true; break; }
        }
        float best = float.MaxValue;
        foreach (var sp in Spots)
        {
            if (hasInside && sp.room != inside) continue;
            var q = new Vector2(sp.x * ShipMotion.Nose, sp.y);
            float d = (q - p).sqrMagnitude;
            if (d >= best) continue;
            best = d;
            room = sp.room;
            at = q;
        }
        return best < float.MaxValue;
    }

    // 立てる床か (部屋の範囲は船の外の宙まで含むので、歩ける床の島の上で、船の外の際でもない所だけ)
    private static bool Stand(Vector2 p) =>
        Terrain.SolidMap.IslandAt(p) != 0 && !Terrain.SolidMap.NearOutside(p.x, p.y) && Roles.Impostor.Pusher.CanStand(p);

    // 今の船 (スケルド以外のマップでは替えたスケルド) の部屋
    internal static PlainShipRoom RoomOf(SystemTypes room) => ShipSwap.StageRoom(room);

    private static void HostArm(PlayerControl sender, byte kind, byte room)
    {
        if (!sender || !Battle.Active || !BattlePledge.CanBlight(sender.PlayerId)) return;
        if (kind != 0 && kind != Sludge && (kind != Creep || !CanCreepIn((SystemTypes)room))) return;   // 0 = 取り消し
        byte by = sender.PlayerId;
        Arms.RemoveAll(a => a.by == by);
        if (kind != 0) Arms.Add((by, kind, room));
        Last = $"armed {by} {kind} {(SystemTypes)room}";
    }

    private static bool CanCut(PlayerControl p, float reach) =>
        CreepOn && PortKit.Alive(p) && p.PlayerId != Battle.AbyssId && p.PlayerId != Battle.SeatPid && !p.inVent
        && (p.GetTruePosition() - CreepAt).sqrMagnitude <= reach * reach;

    // 窓を拭ける人: 航行の部屋にいる・席の人でない
    private static bool CanWipe(PlayerControl p) =>
        SludgeOn && PortKit.Alive(p) && p.PlayerId != Battle.AbyssId && p.PlayerId != Battle.SeatPid && !p.inVent && Battle.InNav(p);

    private static void HostWork(PlayerControl sender, byte kind, bool on)
    {
        if (!sender || !Battle.Active) return;
        var set = kind == Sludge ? Wiping : Working;
        if (on && (kind == Sludge ? CanWipe(sender) : kind == Creep && CanCut(sender, CutLeave))) set.Add(sender.PlayerId);
        else if (!on) set.Remove(sender.PlayerId);
    }

    // ホスト: 0.1 秒ごと (Battle.HostTick から)
    internal static void HostTick(double now)
    {
        HostTickSludge(now);
        if (!CreepOn) { Working.Clear(); _cut = 0f; return; }
        Drop.Clear();
        foreach (byte id in Working) if (!CanCut(PortKit.ById(id), CutLeave)) Drop.Add(id);
        foreach (byte id in Drop) Working.Remove(id);
        float dt = Mathf.Clamp((float)(now - _cutAt), 0f, 0.25f);
        _cutAt = now;
        if (MeetingHud.Instance) dt = 0f;
        _cut = Mathf.Min(1f, _cut + dt * Mathf.Min(Working.Count, 2) / Mathf.Max(CutSec, 0.1f));
        if (_cut >= 1f)
        {
            Working.Clear();
            _cut = 0f;
            _readyAt = System.Math.Max(_readyAt, now + Cooldown * 0.5); // 断ち切った直後にすぐ次が出ないように
            EndCall.Send((Creep, 0));
            OnEnd(Creep, 0);
            return;
        }
        int pct = Mathf.FloorToInt(_cut * 100f), n = Working.Count;
        if ((pct == _sentPct && n == _sentN) || (now - _sentAt < 0.2 && n == _sentN)) return;
        _sentAt = now;
        _sentPct = pct;
        _sentN = n;
        CutCall.Send((Creep, (byte)pct, (byte)n));
        OnProgress(Creep, (byte)pct, (byte)n);
    }

    private static void HostTickSludge(double now)
    {
        if (!SludgeOn) { Wiping.Clear(); _wipe = 0f; return; }
        Drop.Clear();
        foreach (byte id in Wiping) if (!CanWipe(PortKit.ById(id))) Drop.Add(id);
        foreach (byte id in Drop) Wiping.Remove(id);
        float dt = MeetingHud.Instance ? 0f : 0.1f;
        _wipe = Mathf.Min(1f, _wipe + dt * Mathf.Min(Wiping.Count, 2) / Mathf.Max(WipeSec, 0.1f));
        if (_wipe >= 1f || now >= _sludgeEnds)
        {
            byte how = _wipe >= 1f ? (byte)0 : (byte)1;
            Wiping.Clear();
            _wipe = 0f;
            EndCall.Send((Sludge, how));
            OnEnd(Sludge, how);
            return;
        }
        int pct = Mathf.FloorToInt(_wipe * 100f), n = Wiping.Count;
        if ((pct == _wipeSentPct && n == _wipeSentN) || (now - _wipeSentAt < 0.2 && n == _wipeSentN)) return;
        _wipeSentAt = now;
        _wipeSentPct = pct;
        _wipeSentN = n;
        CutCall.Send((Sludge, (byte)pct, (byte)n));
        OnProgress(Sludge, (byte)pct, (byte)n);
    }

    // ---- 全員 ----

    // ホストが替わった: 新しいホストは待ちを数え直し、断つ進みは配られていた所から続ける。
    // 眷属の仕掛けと断っている人の手は、前のホストのメモリにしか無かったので本人が送り直す
    internal static void OnHostChanged()
    {
        if (!Battle.Active) return;
        LocalReadyAt = Time.time + Cooldown * 0.5f;   // 新しいホストと同じ数え直し (眷属の地図の待ちの塗り)
        var c = AmongUsClient.Instance;
        if (c && c.AmHost)
        {
            _readyAt = FlightWire.Mono() + Cooldown * 0.5;
            Arms.Clear();
            Working.Clear();
            Wiping.Clear();
            _cut = CutProgress;
            _wipe = WipeProgress;
            _sludgeEnds = FlightWire.Mono() + SludgeSec * 0.5;
            _sentPct = _sentN = _wipeSentPct = _wipeSentN = -1;
        }
        if (_armKindLocal != 0 && BattlePledge.LocalCanBlight) ArmCall.Send((_armKindLocal, _armed));
        if (_working) WorkCall.Send((Creep, true));
        if (_wiping) WorkCall.Send((Sludge, true));
    }

    // ---- 時戻し ----
    internal struct Saved { public byte Room; public float X, Y, Cut, SludgeLeft, Wipe, ReadyLeft; } // Room 255 = 根なし・SludgeLeft 0 = ヘドロなし

    internal static Saved HostSave()
    {
        double now = FlightWire.Mono();
        return new Saved
        {
            Room = CreepRoom, X = CreepAt.x, Y = CreepAt.y, Cut = _cut,
            SludgeLeft = SludgeOn ? (float)System.Math.Max(0.1, _sludgeEnds - now) : 0f, Wipe = _wipe, ReadyLeft = (float)System.Math.Max(0.0, _readyAt - now),
        };
    }

    // 全員: 根とヘドロを戻し先の姿に (知らせの字は出さない)
    internal static void Rewound(in Saved s)
    {
        double now = FlightWire.Mono();
        if (CreepOn && (s.Room != CreepRoom || s.X != CreepAt.x || s.Y != CreepAt.y)) OnEnd(Creep, 1);
        if (s.Room != 255 && !CreepOn) OnStart(Creep, s.Room, new Vector2(s.X, s.Y));
        if (SludgeOn && s.SludgeLeft <= 0f) OnEnd(Sludge, 1);
        else if (!SludgeOn && s.SludgeLeft > 0f) OnStart(Sludge, 255, default);
        LocalReadyAt = Time.time + s.ReadyLeft;
        if (CreepOn) CutProgress = s.Cut;
        if (SludgeOn) { WipeProgress = s.Wipe; SludgeArt.SetWipe(s.Wipe); }
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return;
        _readyAt = now + s.ReadyLeft;
        _cut = s.Cut;
        _wipe = s.Wipe;
        _sludgeEnds = now + s.SludgeLeft;
        _cutAt = now;
        _sentPct = _sentN = _wipeSentPct = _wipeSentN = -1;
    }

    private static void OnProgress(byte kind, byte pct, byte n)
    {
        if (kind == Sludge) { WipeProgress = pct / 100f; Wipers = n; SludgeArt.SetWipe(WipeProgress); }
        else { CutProgress = pct / 100f; Cutters = n; }
    }

    private static void OnStart(byte kind, byte room, Vector2 at)
    {
        if (!Battle.Active) return;
        LocalReadyAt = Time.time + Cooldown;
        if (kind == Sludge)
        {
            SludgeOn = true;
            WipeProgress = 0f;
            Wipers = 0;
            Last = "sludge";
            Plugin.Logger.LogInfo("blight: sludge");
            SludgeArt.Splat();
            // 窓に当たって潰れる音は操縦席のまわり (席の人と、航行の部屋にいる人) に聞こえる
            var chair = PilotChair.Floor;
            Hearing.At("blight_splat", chair.x, chair.y, 5f, 0.9f);
            return;
        }
        if (kind != Creep || !CanCreepIn((SystemTypes)room)) return;
        CreepRoom = room;
        _creepRoom = RoomOf((SystemTypes)room);
        CreepAt = at;
        CutProgress = 0f;
        Cutters = 0;
        Last = $"creep {(SystemTypes)room} {at.x:0.0},{at.y:0.0}";
        Plugin.Logger.LogInfo($"blight: {Last}");
        BlightArt.Grow(at);
        Hearing.At("rite_roots_crawl", at.x, at.y, 9f, 0.75f);
        if (UI.CasketWindow.Open && Captive.TrySite(UI.CasketWindow.Site, out var cs) && Blocks(cs)) UI.CasketWindow.Close();
    }

    private static void OnEnd(byte kind, byte how)
    {
        if (kind == Sludge)
        {
            if (!SludgeOn) return;
            SludgeOn = false;
            WipeProgress = 0f;
            Wipers = 0;
            _wiping = false;
            Last = how == 0 ? "wiped" : "faded";
            SludgeArt.Gone();
            return;
        }
        if (kind != Creep || !CreepOn) return;
        var at = CreepAt;
        CreepRoom = 255;
        CutProgress = 0f;
        Cutters = 0;
        Last = how == 0 ? "cut" : "ended";
        BlightArt.Wither();
        if (how == 0) Hearing.At("abyss_cut", at.x, at.y, 9f, 0.8f);
        _working = false;
    }

    // 戦いが終わった (全員の端末で): 根は枯れて消える
    internal static void OnBattleEnd()
    {
        if (CreepOn) BlightArt.Wither();
        CreepRoom = 255;
        CutProgress = 0f;
        Cutters = 0;
        _working = false;
        SludgeOn = false;
        WipeProgress = 0f;
        Wipers = 0;
        _wiping = false;
        SludgeArt.Gone();
        DropButtons();
        KinSabotage.Drop();
    }

    // 船が替わった・戦いが始まった: 配る物なしで手元を片付ける
    internal static void Reset()
    {
        LocalReadyAt = Time.time + Cooldown * 0.5f;   // 戦いの始まりはホストの待ちと同じ半分から
        CreepRoom = 255;
        CutProgress = 0f;
        Cutters = 0;
        _working = false;
        SludgeOn = false;
        WipeProgress = 0f;
        Wipers = 0;
        _wiping = false;
        BlightArt.Clear();
        SludgeArt.Clear();
        DropButtons();
        KinSabotage.Drop();
    }

    // その所が根の部屋の中か (タスク・棺の作業を止める)
    internal static bool Blocks(Vector2 at) => CreepOn && _creepRoom && _creepRoom.roomArea.OverlapPoint(at);

    internal static bool BlocksRoom(SystemTypes room) => CreepOn && (byte)room == CreepRoom;

    private static void OnFired(byte kin)
    {
        if (!BattlePledge.LocalCanBlight || PlayerControl.LocalPlayer.PlayerId != kin) return;
        var key = _armKindLocal == Sludge ? "Blight.FiredSludge" : "Blight.Fired";
        _armed = 255;
        _armKindLocal = 0;
        PortKit.Notice(new Text(key));
    }

    // ---- 自分の端末のボタン (0.1 秒ごと・Battle.Tick から) ----

    private static Lifespan _cutLife, _wipeLife, _lineLife;
    private static ModButton _cutButton, _wipeButton;
    private static TaskNotice _line;
    private static bool _working, _wiping;
    private static Vector2 _workAt, _wipeAt;
    private static byte _armed = 255;     // 眷属: 仕掛けた部屋 (根の時)
    private static byte _armKindLocal;    // 眷属: 仕掛けた種類 (0 = 無い)
    private static int _lineState = -1;
    private static bool _lineFixes;
    private static float _wipeSoundAt;

    private static void DropButtons()
    {
        _cutLife?.Release(); _cutLife = null; _cutButton = null;
        _wipeLife?.Release(); _wipeLife = null; _wipeButton = null;
        _lineLife?.Release(); _lineLife = null;
        _line = null;
        _lineState = -1;
        _armed = 255;
        _armKindLocal = 0;
    }

    internal static void TickLocal()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!Battle.Active || !lp) { if (_cutLife != null || _wipeLife != null) DropButtons(); return; }
        TickLine();
        // 拭いている間は、操縦席のまわりに拭く音
        if (SludgeOn && Wipers > 0 && !MeetingHud.Instance && Time.time >= _wipeSoundAt)
        {
            _wipeSoundAt = Time.time + 1.0f;
            var chair = PilotChair.Floor;
            Hearing.At("blight_wipe", chair.x, chair.y, 6f, 0.7f);
        }
        bool free = !MeetingHud.Instance && !Arena.Active;
        // 根を断つ: 芯のそばにいる人
        bool near = free && CanCut(lp, _working ? CutLeave : CutReach);
        if (_working && (!near || (lp.GetTruePosition() - _workAt).sqrMagnitude > 0.0625f)) SetWorking(Creep, false);
        TickHoldButton(ref _cutLife, ref _cutButton, near, "Blight.Cut", Creep, CutProgress, CutSec);
        // 窓を拭く: 航行の部屋にいる人 (席の人は 3D にいるので出ない)
        bool wipe = free && CanWipe(lp);
        if (_wiping && (!wipe || (lp.GetTruePosition() - _wipeAt).sqrMagnitude > 0.0625f)) SetWorking(Sludge, false);
        TickHoldButton(ref _wipeLife, ref _wipeButton, wipe, "Blight.Wipe", Sludge, WipeProgress, WipeSec);
        // 眷属: 本編のサボタージュのボタンから地図を開いて仕掛ける (囚われていても使える)
        KinSabotage.Tick();
    }

    private static void TickHoldButton(ref Lifespan life, ref ModButton button, bool show, string label, byte kind, float progress, float sec)
    {
        if (!show)
        {
            if (life != null) { life.Release(); life = null; button = null; }
            return;
        }
        if (life == null || life.IsDead)
        {
            life = RoleState.Match.Child();
            byte k = kind;
            button = ModButton.Create(life, ButtonIcons.Get("abyss_sacrifice"), new Text(label), 0f, () =>
            {
                SetWorking(k, k == Sludge ? !_wiping : !_working);
                return false;
            });
        }
        button?.ShowGauge(progress * sec, sec, null);
    }

    // ---- 眷属の仕掛け (地図のボタンから・KinSabotage) ----
    internal static float LocalReadyAt;   // この端末で数える共用の待ちの明け (Time.time)。起きた知らせを全員が受けるので、配らずに数えられる
    internal static byte ArmedKind => _armKindLocal;
    internal static byte ArmedRoom => _armed;

    // 押した: 何も仕掛けていなければ仕掛ける・同じ物なら取り消す・別の物なら付け替える
    internal static void KinPress(byte kind, byte room)
    {
        if (!BattlePledge.LocalCanBlight) return;
        bool same = _armKindLocal == kind && (kind == Sludge || _armed == room);
        if (same)
        {
            _armKindLocal = 0;
            _armed = 255;
            ArmCall.Send((0, 255));
            PortKit.Notice(new Text("Blight.Unarmed"));
            return;
        }
        _armKindLocal = kind;
        _armed = kind == Creep ? room : (byte)255;
        ArmCall.Send((kind, _armed));
        PortKit.Notice(kind == Creep
            ? new Text("Blight.Armed").With("room", RoomName((SystemTypes)room))
            : new Text("Blight.ArmedSludge"));
    }

    private static void SetWorking(byte kind, bool on)
    {
        var lp = PlayerControl.LocalPlayer;
        ref bool flag = ref kind == Sludge ? ref _wiping : ref _working;
        if (on == flag || !lp) return;
        flag = on;
        if (on)
        {
            if (lp.MyPhysics && lp.MyPhysics.body) lp.MyPhysics.body.velocity = Vector2.zero;
            if (kind == Sludge) _wipeAt = lp.GetTruePosition(); else _workAt = lp.GetTruePosition();
        }
        WorkCall.Send((kind, on));
    }

    // 全員のタスク一覧の行: 根の侵食と窓のヘドロがどこで起きているか (本編のサボタージュの行と同じ所)。
    // 直し方は、直せる人にだけ添える (囚われ・幽霊は直せない・化物に与した人は仕掛ける側)
    private static void TickLine()
    {
        bool creep = CreepOn && !Arena.Active, sludge = SludgeOn && !Arena.Active;
        int state = !creep && !sludge ? -1
            : (creep ? CreepRoom * 1000 + (Cutters > 0 ? 1 + Mathf.FloorToInt(CutProgress * 100f) : 0) : 0) * 1000
              + (sludge ? 1 + (Wipers > 0 ? 1 + Mathf.FloorToInt(WipeProgress * 100f) : 0) : 0);
        bool fixes = PortKit.Alive(PlayerControl.LocalPlayer) && !BattlePledge.LocalCanBlight;
        if (fixes != _lineFixes) { _lineFixes = fixes; _lineState = -1; }
        // 出す・隠すは毎回伝える (本編がタスクを配り直すと行が外れるので、その確かめも兼ねる)。字は変わった時だけ組む
        if (state < 0) { _lineState = -1; _line?.Keep(false); return; }
        if (_line == null || _lineLife == null || _lineLife.IsDead)
        {
            _lineLife = RoleState.Match.Child();
            _line = new TaskNotice(_lineLife, new Color(0.85f, 0.62f, 0.42f));
            _lineState = -1;
        }
        if (state == _lineState) { _line.Keep(true); return; }
        _lineState = state;
        string text = "";
        if (creep)
            text = Cutters > 0
                ? new Text("Blight.LineCutting").With("room", RoomName((SystemTypes)CreepRoom)).With("n", Mathf.FloorToInt(CutProgress * 100f))
                : new Text(fixes ? "Blight.Line" : "Blight.LineFoe").With("room", RoomName((SystemTypes)CreepRoom));
        if (sludge)
        {
            string w = Wipers > 0 ? new Text("Blight.SludgeWiping").With("n", Mathf.FloorToInt(WipeProgress * 100f)) : new Text(fixes ? "Blight.SludgeLine" : "Blight.SludgeLineFoe");
            text = text.Length > 0 ? text + "\n" + w : w;
        }
        _line.Set(true, text);
    }

    internal static string RoomName(SystemTypes room) =>
        TranslationController.Instance ? TranslationController.Instance.GetString(room) : room.ToString();

    // 確かめ用 (ホスト): その人に断たせる・拭かせる / 離させる
    internal static void DebugWork(PlayerControl p, byte kind, bool on) => HostWork(p, kind, on);
    // 確かめ用 (本人): 断つ・拭くボタンを押したのと同じ
    internal static void DebugToggle(byte kind) => SetWorking(kind, kind == Sludge ? !_wiping : !_working);

    internal static string Stat() =>
        $"blight(creep={(CreepOn ? ((SystemTypes)CreepRoom).ToString() : "-")} at={CreepAt.x:0.00},{CreepAt.y:0.00} cut={CutProgress:0.00}/{Cutters} working={_working} sludge={SludgeOn} wipe={WipeProgress:0.00}/{Wipers} wiping={_wiping} armed={_armKindLocal}/{_armed} hostArm={Arms.Count} ready={System.Math.Max(0, _readyAt - FlightWire.Mono()):0} last={Last}) {SludgeArt.Stat()}";
}

// 根の侵食の部屋のタスクの台は使えない (停電・通信などの直す台は使える)。
// 囚われの場から這い出した根 (SiteRoots) の部屋は、直す台も使えない
[HarmonyLib.HarmonyPatch(typeof(Console), nameof(Console.CanUse))]
internal static class BlightConsolePatch
{
    public static void Postfix(Console __instance, ref float __result, [HarmonyLib.HarmonyArgument(1)] ref bool canUse, [HarmonyLib.HarmonyArgument(2)] ref bool couldUse)
    {
        if (!canUse && !couldUse) return;
        if (Roles.SiteRoots.Any && Roles.SiteRoots.Blocks(__instance.Room))
        {
            canUse = couldUse = false;
            __result = float.MaxValue;
            return;
        }
        if (!BattleBlight.CreepOn || !BattleBlight.BlocksRoom(__instance.Room)) return;
        var types = __instance.TaskTypes;
        int n = types != null ? types.Length : 0;
        for (int i = 0; i < n; i++)
            if (types[i] is TaskTypes.FixLights or TaskTypes.FixComms or TaskTypes.ResetReactor or TaskTypes.RestoreOxy or TaskTypes.ResetSeismic or TaskTypes.StopCharles)
                return;
        canUse = couldUse = false;
        __result = float.MaxValue;
    }
}
