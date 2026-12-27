using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物との戦い: 3D の艦隊戦を試合の中の出来事にする芯 (呼ぶ役職からは HostStart を呼ぶだけ)。
// 呼んだ人の体はその場に抜け殻で残り、本人は 3D で化物 (形 1・チーム 1) を操る。戦場は夜の街のど真ん中で、化物はそこに根を張って向きだけを回す。全員に警報が鳴る。制限時間の間の会議は戦いを止めない (BattleMeeting)。
// クルーは航行の部屋の席に着いて 3D でスケルドを操る / 抜け殻を探して触る。終わり方:
//   化物の耐久 0・抜け殻に触る → 呼んだ人は体へ戻って少しの間動けない (触った人にだけ呼んだ人が分かる)
//   時間切れ・スケルドの船体の耐久 0 → インポスターの勝ち
// 始まり・席・終わりはホストが決めて配る。全員が同じ状態 (残り時間・席・耐久) を持つので、ホストが替わっても続く
internal static class Battle
{
    internal enum EndReason : byte { MonsterDown, Touched, Timeout, HullDestroyed, AbyssGone, Aborted }

    // 値 (確かめ用に flight battle set で替える)
    internal static float DurationSec = 150f;   // 戦いの制限時間
    internal static float StunSec = 10f;       // 体へ戻った後の動けない秒
    internal static float HullMax = 480f;      // スケルドの船体の耐久 (席を替わっても続く)
    internal static float MonsterBase = 1250f; // 化物の耐久の基準 (スケルドの間近の連射は毎秒約 57。間近で胴を撃ち続けて約 22 秒)
    // 化物の耐久は、戦いが始まった時のクルーのタスクの進みで決まる (進み 0 で基準の TaskNone 倍・全部済みで TaskAll 倍)。戦いの間に終えたタスクも同じ割合で削る
    internal static float TaskNone = 1.3f, TaskAll = 0.7f;
    private static float _monsterFull;
    internal static float MonsterMax => Active && _monsterFull > 0f ? _monsterFull : MonsterBase;
    // 棺 (明かされた生贄の場) が残っている間に耐久が尽きると、1 度だけ最終形態で立ち直る。棺が残っている間は、口を閉じた花に傷が通りにくい
    internal static float FinalHp = 0.33f, FinalSec = 30f, FinalArmor = 0.5f;
    internal static bool Final { get; private set; }
    internal static float KillGraceMax = 25f;  // 始まりに入れ直すキルの待ち時間の上限 (設定の待ち時間がこれより短ければ、その秒数)
    internal static float TouchReach = 1f;     // 抜け殻に触れる距離
    internal static float EmptyDrain = 0.01f;  // 席が空いている間に 1 秒で減る船体 (上限に対する割合)
    internal static float BlastEvery = 48f;    // 同じ区画にこれだけ当たるたびに、2D のその部屋が壊れる
    internal static float MouthMul = 2.5f;     // 開いた口の中に当たった時の倍率
    internal static float EyeMul = 1.5f;       // 閉じた顔の目に当たった時の倍率 (怯ませる)
    // スケルドの弾は化物から離れるほど効かない (近づくほど危ないが削れる)。中心からの距離が RangeFull までは満額・RangeFar から先は RangeFarMul 倍
    internal static float RangeFull = 600f, RangeFar = 1000f, RangeFarMul = 0.4f;
    internal static float RangeDim => (RangeFull + RangeFar) * 0.5f; // 船の照準が薄くなる距離 (効きが 6 割ほどまで落ちる所)
    internal static float RangeMul(float dist) => dist <= RangeFull ? 1f : dist >= RangeFar ? RangeFarMul : 1f + (RangeFarMul - 1f) * (dist - RangeFull) / (RangeFar - RangeFull);
    internal static float SpitMul = 0.5f;      // 化物の吐く弾の倍率 (主な攻め手は舌と噛みつき。そのままだと間近の連射で船体が約 10 秒で落ちる)
    private const float BlastRadius = 1.6f;
    private const float StrikeSlack = 90f;     // 技の届く距離の確かめに足す分 (状態の遅れ・スケルドの大きさ)
    private const float NearHusk = 3f;         // 触るボタンを出す距離
    // 戦場 = 夜の街のど真ん中。化物は高層の谷に根を張り (向きだけ回る)、周りの棟は巣として崩れている。席のスケルドは街の外れから向かう
    internal static float MonsterScale = 2.2f;
    internal static Vector3 NestPos = new(0f, 80f, 0f);
    internal static float NestRadius = 380f;
    private static readonly Vector3 SeatSpawn = new(0f, 40f, -1150f);
    private const float ArenaRadius = 1500f;   // 飛べる場の半径 (化物の冠の周りを回れる広さ)
    internal const float BoltLife = 2.5f;      // 戦いの間の弾の寿命 (大きな化物の芯へ花びらの外から届く距離 = 速さ 260 × 2.5)
    private const int TownStage = 2;

    internal static bool Active { get; private set; }
    // 旅の映像 (スケルド以外のマップ) を流している間: 3D の場面に入る時に小さな船の型も読む
    internal static bool Voyaging;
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
    private static float _savedArena, _savedBoltLife;
    private static bool _inArena; // 自分がこの戦いで 3D に入っている
    private static double _alarmAt;
    private const int AlarmTimes = 3;
    private static int _alarms;          // これから鳴らす警報の残り
    private static bool _alarmFlash;     // 次の 1 回は画面も赤く光らせる (始まりの合図)
    // 残りわずか (短い戦いでは全体の 3 割)
    internal static float LateSec => System.Math.Min(20f, _sec * 0.3f);
    internal static bool Late { get; private set; }
    private static readonly Color AlarmRed = new(1f, 0f, 0f, 0.37254903f); // 本編の原子炉の点滅と同じ色
    private const string HuskKey = "BattleHusk", StunKey = "BattleStun";

    internal static bool LocalIsAbyss => Active && PlayerControl.LocalPlayer && PlayerControl.LocalPlayer.PlayerId == AbyssId;
    internal static bool LocalSeated => Active && PlayerControl.LocalPlayer && PlayerControl.LocalPlayer.PlayerId == SeatPid;
    // 船の中にいる (席の人と 2D の人・化物でない)。船の中の音を聞く人
    internal static bool LocalInShip => Active && PlayerControl.LocalPlayer && PlayerControl.LocalPlayer.PlayerId != AbyssId;
    // 化物を操っている間は 3D から自分で出られない (抜け殻を見つけられるか・倒されるか・時間切れまで)
    internal static bool LocksLeave => LocalIsAbyss || FilmKit.HoldsArena || RetreatFilm.On || DefeatFilm.On;
    internal static float Left => Active ? Mathf.Max(0f, (float)(_endsAt - FlightWire.Mono())) : 0f;

    internal static float MaxHp(int model) => model == 0 ? HullMax : MonsterMax;
    // 戦いの値で動いているか (本番の戦い・手元だけの練習戦)
    internal static bool Fighting => Active || Spar.On;

    // 化物の段 (0 蕾・1 開花・2 裏返り)。全員が持つ耐久の写しから出す (C++ の AbyssStage と同じ境目)
    internal static int MonsterStage
    {
        get
        {
            if (Spar.On) return Spar.Stage;
            if (!Active || MonsterMax <= 0f) return 0;
            if (Final) return 2;
            float f = MonsterHp / MonsterMax;
            return f > 0.66f ? 0 : (f > 0.33f ? 1 : 2);
        }
    }

    // ホストが耐久を持ち始める時の値 (戦いの間は船体と化物の今の耐久・外では満タン)
    internal static float SeedHp(int model, float full)
    {
        if (!Active) return full;
        return model == 0 ? HullHp : MonsterHp;
    }

    // ---- 電文 ----
    private static readonly RemoteCall<(byte abyss, float x, float y, float sec, float full)> StartCall = new("Battle.Start", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.x); w.Write(m.y); w.Write(m.sec); w.Write(m.full); },
        r => (r.ReadByte(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), (_, m) => OnStart(m.abyss, m.sec, m.full, new Vector2(m.x, m.y)));
    // 化物が最終形態で立ち直った (耐久は HpCall で届く)
    private static readonly RemoteCall<float> FinalCall = new("Battle.Final", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadSingle(), (_, v) => OnFinal(v));
    // 席の人の腕前: 直近 GunWindow 秒に化物へ与えた傷 (耐久に対する %)・今当たったか
    private static readonly RemoteCall<(byte pct, bool hit)> GunCall = new("Battle.Gun", Route.HostToAll,
        (w, m) => { w.Write(m.pct); w.Write(m.hit); }, r => (r.ReadByte(), r.ReadBoolean()), (_, m) => OnGun(m.pct, m.hit));
    private static readonly RemoteCall<byte> SeatCall = new("Battle.Seat", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnSeat(v == 255 ? -1 : v));
    private static readonly RemoteCall<(byte reason, byte who)> EndCall = new("Battle.End", Route.HostToAll,
        (w, m) => { w.Write(m.reason); w.Write(m.who); }, r => (r.ReadByte(), r.ReadByte()), (_, m) => OnEnd((EndReason)m.reason, m.who));
    // ホスト → 触った人だけ: 抜け殻の正体 (戦いは終わらない)
    private static readonly RemoteCall<byte> RevealCall = new("Battle.Reveal", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, who) => OnReveal(who));
    // 客 → ホスト: 0 = 席に着く・1 = 席を立つ・2 = 抜け殻に触る (触った人にだけ正体が分かる)・3 = 化物の人が 3D に入れなかった (戦いを打ち切る)
    private static readonly RemoteCall<byte> AskCall = new("Battle.Ask", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => HostAsk(s, v), perSecond: 6);

    // 化物の人 → ホスト: 技が当たった (0 = 舌・1 = 噛みつき)
    private static readonly RemoteCall<byte> StrikeCall = new("Battle.Strike", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => HostStrike(s, v), perSecond: 4);
    // 席の人 → ホスト: 自分の船がビルにぶつかって傷んだ量 (×10)・一番深く当たった区画 (255 = 無し)
    private static readonly RemoteCall<(ushort dmg10, byte sector)> CrashCall = new("Battle.Crash", Route.ToHost,
        (w, m) => { w.Write(m.dmg10); w.Write(m.sector); }, r => (r.ReadUInt16(), r.ReadByte()), (s, m) => HostCrash(s, m.dmg10 / 10f, m.sector), perSecond: 6);
    // 席の人 → 全員: 自分の船が壁で潰れた面 (形の座標の接触点 ×100・押し込む向き ×127・その面の合計の体積 ×10)。
    // 3D の中の他の人 (化物の人) の画面に同じ潰れを出す (深さは同じ船の形から各自が解く)。合計を送るので、届く順や重なりで形は変わらない
    private static readonly RemoteCall<(short x, short y, short z, sbyte ax, sbyte ay, sbyte az, ushort vol10)> DentCall = new("Battle.Dent", Route.Anyone,
        // Hazel に short の書き手は無い (int の 4 バイトになる)。読み手の ReadInt16 と合わせて 2 バイトで書く
        (w, m) => { w.Write((ushort)m.x); w.Write((ushort)m.y); w.Write((ushort)m.z); w.Write(m.ax); w.Write(m.ay); w.Write(m.az); w.Write(m.vol10); },
        r => (r.ReadInt16(), r.ReadInt16(), r.ReadInt16(), r.ReadSByte(), r.ReadSByte(), r.ReadSByte(), r.ReadUInt16()),
        (s, m) => OnDent(s, m), Delivery.Queued, perSecond: 6);
    // 席の人 → 全員: ぶつけた壁のひび (場面の位置・壁の法線 ×127・壁に垂直な速さ ×10・棟・模様の種)
    private static readonly RemoteCall<(float x, float y, float z, sbyte nx, sbyte ny, sbyte nz, ushort imp10, ushort bld, ushort seed)> CrackCall = new("Battle.Crack", Route.Anyone,
        (w, m) => { w.Write(m.x); w.Write(m.y); w.Write(m.z); w.Write(m.nx); w.Write(m.ny); w.Write(m.nz); w.Write(m.imp10); w.Write(m.bld); w.Write(m.seed); },
        r => (r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSByte(), r.ReadSByte(), r.ReadSByte(), r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16()),
        (s, m) => OnCrack(s, m), Delivery.Queued, perSecond: 6);
    // ホスト → 全員: 席の船が舌に捕まった (席の人が自分の船を引く)
    private static readonly RemoteCall<byte> GrabCall = new("Battle.Grab", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnGrab(v));
    // 化物の人 → 全員: 大技 (弔いの儀) を出した (種類・狙いの場面の位置)。受け手は受け取った時から同じ形を出す
    private static readonly RemoteCall<(byte kind, float x, float y, float z)> RiteCall = new("Battle.Rite", Route.Anyone,
        (w, m) => { w.Write(m.kind); w.Write(m.x); w.Write(m.y); w.Write(m.z); },
        r => (r.ReadByte(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()), (s, m) => OnRite(s, m.kind, new Vector3(m.x, m.y, m.z)), perSecond: 2);
    // 席の人 → ホスト: 大技が自分の船に触れた (当たりは避ける側の画面で決める)
    private static readonly RemoteCall<byte> RiteHitCall = new("Battle.RiteHit", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => HostRiteHit(s, v), perSecond: 2);
    // 化物の人 → 全員: 突進の段が変わった (段・固まった向き 1/65536 周・移動量)
    private static readonly RemoteCall<(byte step, ushort dir, ushort dist)> LungeCall = new("Battle.Lunge", Route.Anyone,
        (w, m) => { w.Write(m.step); w.Write(m.dir); w.Write(m.dist); }, r => (r.ReadByte(), r.ReadUInt16(), r.ReadUInt16()),
        (s, m) => { if (Active && s && s.PlayerId == AbyssId) Lunge.Note(m.step, m.dir, m.dist); }, perSecond: 6);
    // 席の人 → ホスト: 突進が自分の船に当たった (当たりは避ける側の画面で決める)
    private static readonly RemoteCall<byte> LungeHitCall = new("Battle.LungeHit", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, _) => HostLungeHit(s), perSecond: 2);
    // ホスト → 全員: 化物が目を撃たれて怯んだ (化物の人が技を止める)
    private static readonly RemoteCall<byte> FlinchCall = new("Battle.Flinch", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnFlinch(v));

    // ---- ホスト ----
    // abyss が化物を呼ぶ。断る時は理由を返す
    // at = 抜け殻を残す所 (渡さなければ今いる所)
    internal static string HostStart(PlayerControl abyss, Vector2? husk = null)
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return "not host";
        if (Active) return "already";
        var ship = ShipStatus.Instance;
        if (!ship || MeetingHud.Instance) return "no game";
        if (!PortKit.Alive(abyss)) return "not alive";
        // スケルド以外のマップでは、抜け殻はスケルドの複製の倉庫に置く (儀式の所は元のマップにある)
        // スケルド以外のマップでは、ここで試合の船を本物のスケルドへ替え、抜け殻はスケルドの倉庫に置く (儀式の所は元のマップにある)
        if (!ShipSwap.HostBegin()) return "swap failed";
        Vector2 at = ShipSwap.Needed ? HuskSkeld : husk ?? abyss.GetTruePosition();
        float done = TaskShare(), full = MonsterBase * (TaskNone + (TaskAll - TaskNone) * done) * Roles.Impostor.Abyss.StrengthMul;
        Plugin.Logger.LogInfo($"battle: tasks {done:0.00} -> monster {full:0}");
        Roles.Duel.HostLeave(abyss.PlayerId);
        StartCall.Send((abyss.PlayerId, at.x, at.y, DurationSec, full));
        OnStart(abyss.PlayerId, DurationSec, full, at);
        if (Active) Roles.CasketPry.HostSeed();
        if (Active) BattleKin.HostOffer(abyss.PlayerId);
        return null;
    }

    private static void HostAsk(PlayerControl sender, byte kind)
    {
        if (!Active || !sender || (TimeRewind.Playing && kind is 0 or 2)) return;
        switch (kind)
        {
            case 0: if (CanSit(sender) && !BattleSeat.Banned(sender.PlayerId)) HostSeat(sender.PlayerId); break;
            case 1: if (SeatPid == sender.PlayerId) HostSeat(-1); break;
            case 2:
                if (!CanTouch(sender)) break;
                if (sender.AmOwner) OnReveal(sender.PlayerId);
                else RevealCall.Send(sender.PlayerId, sender.OwnerId);
                break;
            case 3: if (sender.PlayerId == AbyssId) HostEnd(EndReason.Aborted); break;
        }
    }

    // 確かめ用 (ホスト): その人を席に着かせる
    internal static void DebugSeat(int pid) { if (Active) HostSeat(pid); }
    // ホスト: 席の人を降ろす
    internal static void HostVacate() { if (Active && SeatPid >= 0) HostSeat(-1); }
    // 自分の端末: 席を立つ
    internal static void AskStand() { if (AmongUsClient.Instance.AmHost) HostAsk(PlayerControl.LocalPlayer, 1); else AskCall.Send(1); }

    private static void HostSeat(int pid)
    {
        if (pid >= 0) Roles.Duel.HostLeave((byte)pid); // 2D の斬り合いは置いていく (体力のバーを操縦の画面へ持ち込まない)
        SeatCall.Send(pid < 0 ? (byte)255 : (byte)pid);
        OnSeat(pid);
        if (pid >= 0 && SeatPid == pid) Hide.HostSeated(); // 3D に入れずに、その場で席を立っていることがある
        else if (SeatPid < 0) Hide.HostVacated();
    }

    internal static void HostEnd(EndReason why, int who = 255)
    {
        var c = AmongUsClient.Instance;
        if (!Active || !c || !c.AmHost) return;
        // 化物を退けた時は、後の映像を短い版にするか (全員が見たことがあるか) を一緒に配る
        // 化物が勝った時は、後の映像を流すか・短い版にするかを配る
        if (why == EndReason.MonsterDown) who = RetreatFilm.HostBrief ? 1 : 0;
        else if (why is EndReason.Timeout or EndReason.HullDestroyed) who = DefeatFilm.HostWho();
        EndCall.Send(((byte)why, (byte)who));
        OnEnd(why, (byte)who);
        // 化物の勝ち: 与した人も一緒に勝ち、己の道を選んだ人は負け。映像があれば映像の後に、その時のホストが終える (DefeatFilm)
        if (why is EndReason.Timeout or EndReason.HullDestroyed && !DefeatFilm.On) GameEnd.WinBySabotage(BattlePledge.MonsterResult());
    }

    // ホスト: 生贄の場が断たれた。化物は怯む
    internal static void HostSever()
    {
        var c = AmongUsClient.Instance;
        if (!Active || !c || !c.AmHost || MonsterHp <= 0) return;
        FlinchCall.Send(AbyssId);
        OnFlinch(AbyssId);
    }

    // ホスト: 2D の側から化物の耐久を削る (とどめは刺さない = 落とすのは席の人)
    private static void HostChip(float dmg)
    {
        dmg = System.Math.Min(dmg / BattlePledge.HpDiv, MonsterHp - 1f);
        if (dmg > 0f && !FlightWire.HostHurtMonster(AbyssId, dmg)) FlightWire.HostSetHp(AbyssId, MonsterHp - dmg);
    }

    // ---- タスク ----

    // クルーのタスクの進み (0..1)。タスクの無い試合は半分として扱う
    private static float TaskShare()
    {
        var gd = GameData.Instance;
        return !gd || gd.TotalTasks <= 0 ? 0.5f : Mathf.Clamp01((float)gd.CompletedTasks / gd.TotalTasks);
    }

    private static int _tasksDone;

    // 戦いの間にタスクを 1 つ終えた (全員の端末で呼ばれる・決めるのはホスト)。数は全員が持つ (ホストが替わった時に、前の分をまとめて数えない)
    internal static void OnTask(PlayerControl p)
    {
        var c = AmongUsClient.Instance;
        var gd = GameData.Instance;
        if (!Active || !gd) return;
        int n = gd.CompletedTasks - _tasksDone;
        _tasksDone = gd.CompletedTasks;
        if (n <= 0 || gd.TotalTasks <= 0 || !c || !c.AmHost) return;
        HostChip(MonsterBase * (TaskNone - TaskAll) * n / gd.TotalTasks);
        BattleStations.HostTask(p);
    }

    // ---- 最終形態 ----

    // ホスト: 化物の耐久が尽きる一撃 (FlightWire.ApplyHost から)。立ち直るなら、張り直す耐久を返す
    internal static bool HostRevive(int pid, int model, out float hp)
    {
        hp = 0f;
        if (!Active || Final || model != 1 || pid != AbyssId || Captive.ShownBy(AbyssId) == 0) return false;
        hp = MonsterMax * FinalHp;
        FinalCall.Send(FinalSec);
        OnFinal(FinalSec);
        return true;
    }

    private static void OnFinal(float sec)
    {
        if (!Active || Final) return;
        Final = true;
        _endsAt += Mathf.Clamp(sec, 0f, 120f);
        Plugin.Logger.LogInfo($"battle: final left={Left:0}");
        PortKit.Notice(new Text(LocalIsAbyss ? "Battle.FinalAbyss" : "Battle.Final"));
        // 濡れた肉が膨らんで張り直す (化物と向き合っている席の人と化物は大きく・船の中の他の人は遠く)
        var lp = PlayerControl.LocalPlayer;
        bool facing = lp && (lp.PlayerId == AbyssId || lp.PlayerId == SeatPid);
        Fx.Hearing.Self("monster_final_rise", facing ? 0.75f : 0.3f);
    }

    // ---- 席の人の腕前 (全員が見られる) ----

    internal const int GunWindow = 20;
    private static readonly float[] GunSec = new float[GunWindow]; // ホスト: 1 秒ごとの与えた傷
    private static int _gunAt;
    private static double _gunTick;
    private static bool _gunHit;
    private static float _gunHitAt = -1f;
    internal static int GunPct { get; private set; }
    internal static float GunAgo => _gunHitAt < 0f ? -1f : Time.time - _gunHitAt; // 最後に当ててからの秒 (負 = まだ当てていない)

    private static void ClearGun()
    {
        System.Array.Clear(GunSec, 0, GunWindow);
        _gunHit = false;
        _gunHitAt = -1f;
        GunPct = 0;
    }

    private static void OnGun(byte pct, bool hit)
    {
        if (!Active) return;
        GunPct = pct;
        if (hit) _gunHitAt = Time.time;
    }

    // ホスト: 1 秒ごとに数え、変わった時だけ配る
    private static void HostGun(double now)
    {
        if (now < _gunTick) return;
        _gunTick = now + 1.0;
        float sum = 0f;
        for (int i = 0; i < GunWindow; i++) sum += GunSec[i];
        byte pct = (byte)Mathf.Clamp(Mathf.RoundToInt(sum / Mathf.Max(MonsterMax, 1f) * 100f), 0, 255);
        bool hit = _gunHit;
        _gunHit = false;
        _gunAt = (_gunAt + 1) % GunWindow;
        GunSec[_gunAt] = 0f;
        if (!hit && pct == GunPct) return;
        GunCall.Send((pct, hit));
        OnGun(pct, hit);
    }

    // 自分の端末: 戦いが始まった瞬間に倒されないよう、キルの待ち時間を入れ直す (今の待ちの方が長ければそのまま)
    private static void RestartKillWait(bool abyssToo = false)
    {
        // ホストが動かすボットの分
        foreach (var bot in Dev.Dummy.All)
            if (PortKit.Alive(bot) && (abyssToo || bot.PlayerId != AbyssId)) Dev.DummyBrain.HoldKill(bot, Mathf.Min(KillAbility.CooldownOf(bot), KillGraceMax));
        var lp = PlayerControl.LocalPlayer;
        if (!PortKit.Alive(lp) || (!abyssToo && lp.PlayerId == AbyssId) || !GameManager.Instance || GameManager.Instance.LogicOptions == null) return;
        float sec = Mathf.Min(GameManager.Instance.LogicOptions.GetKillCooldown(), KillGraceMax);
        if (lp.killTimer >= sec) return;
        if (PortKit.IsImpostor(lp)) lp.SetKillTimer(sec);
        else KillAbility.HoldFor(sec);
    }

    // ホスト: 化物の弱点の倍率 (FlightWire.OnHit で申告を確かめた後)。開けば口の中・閉じれば目が弱い
    private static double _flinchSentAt;
    internal static readonly float[] MonsterSectorDmg = new float[3]; // 確認用: 化物の区画ごとに受けた量 (倍率の前)
    internal static int Flinches;
    internal static float HostScale(int pid, int model, int sector, float dmg, int shooter, float dist)
    {
        if (!Active) return dmg;
        if (model == 0 && shooter == AbyssId) return dmg * SpitMul * Roles.Impostor.Abyss.StrengthMul;
        if (model != 1 || pid != AbyssId) return dmg;
        dmg *= Hide.HostAmbush() * Lunge.DamageMul(dist) * BattleStations.GunMul / BattlePledge.HpDiv; // 与した人の数だけ化物は傷を受けにくい
        if (Final && Captive.ShownBy(AbyssId) > 0 && !FlightWire.PilotJawWithin(pid, true, 1.0)) dmg *= FinalArmor;
        if (sector is >= 0 and < 3) MonsterSectorDmg[sector] += dmg;
        // 口か目かは撃った人の画面の顎で決めて送られる (届いた時のホストの顎で決めると、短い噛みつきの間の当たりが閉じた後に届く)。
        // ホストは直前にその形だったかだけを確かめる
        if (sector == 1 && FlightWire.PilotJawWithin(pid, true, 1.0)) return dmg * MouthMul;
        if (sector == 2 && FlightWire.PilotJawWithin(pid, false, 1.0))
        {
            double now = FlightWire.Mono();
            if (now - _flinchSentAt >= 1.5)
            {
                _flinchSentAt = now;
                Flinches++;
                FlinchCall.Send(AbyssId);
                OnFlinch(AbyssId);
            }
            return dmg * EyeMul;
        }
        return dmg;
    }

    // 自分 (化物の人) の技が当たった
    internal static void SendStrike(byte kind)
    {
        if (Spar.On) { Spar.Strike(kind); return; }
        if (!Active) return;
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostStrike(PlayerControl.LocalPlayer, kind); else StrikeCall.Send(kind);
    }

    // 技の待ちはホストの手元だけで数える (ホストが替わると新しいホストは 0 から数える = 替わった直後の 1 回は待ちなしで通る。
    // 正しい技を捨てない側に倒している)
    private static double _hostTongueAt = -1e9, _hostBiteAt = -1e9;
    public static int StrikesRefused;
    private static void HostStrike(PlayerControl sender, byte kind)
    {
        if (SeatPid < 0 && Hide.Chasing) { HostChaseStrike(sender, kind); return; }
        // 席の人は下の 7 ビットで配るので 128 以上は扱えない
        if (!Active || !sender || sender.PlayerId != AbyssId || SeatPid < 0 || SeatPid >= 0x80 || MonsterHp <= 0 || kind > 1) { StrikesRefused++; return; }
        double now = FlightWire.Mono();
        // 待ちは手元より少し短く見る (電文の揺れで正しい技を捨てないように)
        int stage = MonsterStage;
        // 柱は押した時から待ちを数え、当たりは柱が出ている間のどこでも申告されるので、その幅を引いて確かめる (段が上がると柱が長い)
        if (kind == 0 ? now - _hostTongueAt < Monster.TongueWaitAt(stage) * 0.8 - Monster.BeamHitSpanAt(stage) : now - _hostBiteAt < Monster.BiteWaitAt(stage) * 0.8) { StrikesRefused++; return; }
        if (!FlightWire.HostPilotPos(AbyssId, out var mp) || !FlightWire.HostPilotPos(SeatPid, out var sp)) { StrikesRefused++; return; }
        // 噛みつきは口を開いてから (状態は 8Hz で届くので、開き始めの状態が届いてから 1 秒まで見る)
        if (kind == 1 && !FlightWire.PilotJawWithin(AbyssId, true, 1.0)) { StrikesRefused++; return; }
        // 技は見えている体 (のけぞり・突き出し込み) から出るので、余裕も形の倍率で広げる
        float reach = Monster.StrikeRange(kind) + StrikeSlack * Mathf.Max(1f, Arena.DrawScale(1));
        if ((mp - sp).sqrMagnitude > reach * reach) { StrikesRefused++; return; }
        if (!FlightWire.HostStrike((byte)SeatPid, (kind == 0 ? Monster.TongueDmgAt(stage) : Monster.BiteDmgAt(stage)) * Roles.Impostor.Abyss.StrengthMul)) { StrikesRefused++; return; }
        // 当たった技を全員へ (下の 7 ビット = 席の人・上の 1 ビット = 噛みつき)。受けた船の裂ける様子と押し出しは各自の画面で出す
        byte hit = (byte)(SeatPid | (kind == 1 ? 0x80 : 0));
        GrabCall.Send(hit);
        OnGrab(hit);
        BattleBlight.HostOnHit();
        if (kind == 0) _hostTongueAt = now;
        else
        {
            _hostBiteAt = now;
            // 噛まれた所の部屋が大きく裂ける。棺を開けている人がいれば、その部屋が揺れて手が離れる (部屋の壊れる所は棺から離す)
            if (CasketWork.HostShake(out var casket)) BlastRoom(SectorAt(casket), casket);
            else BlastRoom(Random.Range(0, RoomOf.Length));
        }
    }

    // 自動操縦で逃げる船に技が当たった。船は化物の人の端末が動かしているので、待ちと段だけを確かめる
    private static void HostChaseStrike(PlayerControl sender, byte kind)
    {
        if (!Active || !sender || sender.PlayerId != AbyssId || MonsterHp <= 0 || kind > 1) { StrikesRefused++; return; }
        double now = FlightWire.Mono();
        int stage = MonsterStage;
        if (kind == 0 ? now - _hostTongueAt < Monster.TongueWaitAt(stage) * 0.8 - Monster.BeamHitSpanAt(stage) : now - _hostBiteAt < Monster.BiteWaitAt(stage) * 0.8) { StrikesRefused++; return; }
        if (kind == 1 && !FlightWire.PilotJawWithin(AbyssId, true, 1.0)) { StrikesRefused++; return; }
        if (!FlightWire.HostPilotPos(AbyssId, out var mp) || !Hide.ShipWithin(mp, Monster.StrikeRange(kind) + StrikeSlack * Mathf.Max(1f, Arena.DrawScale(1)))) { StrikesRefused++; return; }
        if (kind == 0) _hostTongueAt = now; else _hostBiteAt = now;
        float dmg = (kind == 0 ? Monster.TongueDmgAt(stage) : Monster.BiteDmgAt(stage)) * Roles.Impostor.Abyss.StrengthMul;
        HullHp = Mathf.Max(0f, HullHp - dmg);
        HullStress.Hit(-1, dmg);
        HullCall.Send((ushort)Mathf.RoundToInt(HullHp * 10f));
        BlastRoom(Random.Range(0, RoomOf.Length));
        if (HullHp <= 0f) HostEnd(EndReason.HullDestroyed);
    }

    // 自分 (化物の人) が大技を出した。狙いは場面の座標
    internal static void SendRite(byte kind, Vector3 target)
    {
        if (!Active) return;
        RiteCall.Send((kind, target.x, target.y, target.z));
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostNoteRite(kind, target);
    }

    private static void OnRite(PlayerControl sender, byte kind, Vector3 target)
    {
        if (!Active || !sender || sender.PlayerId != AbyssId || kind < Rites.Roots || kind > Rites.Procession) return;
        if (!float.IsFinite(target.x) || !float.IsFinite(target.y) || !float.IsFinite(target.z)
            || System.Math.Abs(target.x) > 1e5f || System.Math.Abs(target.y) > 1e5f || System.Math.Abs(target.z) > 1e5f) return;
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostNoteRite(kind, target);
        var lp = PlayerControl.LocalPlayer;
        if (Arena.Active && lp && lp.PlayerId != AbyssId) Rites.Begin(kind, target);
    }

    // 自分 (席の人) の船に大技が触れた
    internal static void SendRiteHit(byte kind)
    {
        if (!Active) return;
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostRiteHit(PlayerControl.LocalPlayer, kind); else RiteHitCall.Send(kind);
    }

    internal static void SendLunge(byte step, ushort dir, ushort dist)
    {
        if (!Active || !LocalIsAbyss) return;
        Lunge.Note(step, dir, dist);
        LungeCall.Send((step, dir, dist));
    }

    // 自分 (席の人) の船に突進が届いた。横転していれば抜ける
    internal static void LungeTouched()
    {
        if (!Active || !LocalSeated) return;
        if (Arena.LocalDodging)
        {
            var p = Arena.LocalShipPos;
            FlightSound.Whiz(p.x, p.y, p.z, 1f, true);
            return;
        }
        // 自分の船はここではね飛ばす。ホストの返事を待つと、その間は化物が船にめり込んで進む (傷はホストが決める)
        Monster.Released();
        _rammedAt = FlightWire.Mono();
        Arena.StrikeImpact(SeatPid, AbyssId, RamPower, true, 2, true);
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostLungeHit(PlayerControl.LocalPlayer); else LungeHitCall.Send(0);
    }

    private const float RamPower = 1.3f;
    private static double _rammedAt = -1e9; // 自分の船を先にはね飛ばした時刻 (ホストの返事で 2 回飛ばさない)
    public static int LungesTaken, LungesRefused; // 確認用
    private const float LungeReach = 900f; // 体の前の面 (450) + 状態の遅れの間に化物と船が動く分
    private static void HostLungeHit(PlayerControl sender)
    {
        if (!Active || !sender || sender.PlayerId != SeatPid || SeatPid < 0 || SeatPid >= 0x80 || MonsterHp <= 0 || HullHp <= 0f
            || !FlightWire.HostPilotPos(AbyssId, out var mp) || !FlightWire.HostPilotPos(SeatPid, out var sp)
            || (mp - sp).sqrMagnitude > LungeReach * LungeReach || !Lunge.HostTakeHit()) { LungesRefused++; return; }
        if (!FlightWire.HostStrike((byte)SeatPid, Lunge.DmgAt(MonsterStage) * Roles.Impostor.Abyss.StrengthMul)) { LungesRefused++; return; }
        LungesTaken++;
        byte hit = (byte)(SeatPid | 0x80); // 弾き飛ばす (噛みつきと同じ印)
        GrabCall.Send(hit);
        OnGrab(hit);
        BattleBlight.HostOnHit();
    }

    // ホストが覚える最後の大技 (1 回の大技で当たりは 1 回まで)
    private static double _hostRiteAt = -1e9;
    private static int _hostRiteKind;
    private static bool _hostRiteHit = true;
    private static Vector3 _hostRiteTarget;
    public static int RitesRefused;
    private const float RiteSlack = 260f; // 狙いからの距離の確かめに足す分 (状態の遅れ・席の船の速さ × 遅れ)

    private static void HostNoteRite(byte kind, Vector3 target)
    {
        double now = FlightWire.Mono();
        // 待ちは手元より少し短く見る (電文の揺れで正しい技を捨てないように)
        // まだ出せない段の種類は当たりを数えない
        bool stageOk = Rites.StageAllows(MonsterStage, kind);
        if (!stageOk || now - _hostRiteAt < Rites.Wait * 0.8f * 0.85f) { _hostRiteHit = true; RitesRefused++; return; }
        _hostRiteAt = now;
        _hostRiteKind = kind;
        _hostRiteTarget = target;
        _hostRiteHit = false;
    }

    private static void HostRiteHit(PlayerControl sender, byte kind)
    {
        if (!Active || !sender || sender.PlayerId != SeatPid || SeatPid < 0 || SeatPid >= 0x80 || MonsterHp <= 0 || HullHp <= 0f) { RitesRefused++; return; }
        double now = FlightWire.Mono();
        // 届いた大技と同じ種類で、形が出ている間 (+ 電文の遅れ) だけ
        double el = now - _hostRiteAt;
        if (_hostRiteHit || kind != _hostRiteKind || el > Rites.Total(kind) + 1.5f || el < Rites.Earliest(kind) - 0.6f) { RitesRefused++; return; }
        if (kind != Rites.Procession && FlightWire.HostPilotPos(SeatPid, out var sp))
        {
            float r = Rites.Reach(kind) + RiteSlack;
            if ((sp - _hostRiteTarget).sqrMagnitude > r * r) { RitesRefused++; return; }
        }
        _hostRiteHit = true;
        if (!FlightWire.HostStrike((byte)SeatPid, Rites.Dmg(kind) * Roles.Impostor.Abyss.StrengthMul)) { RitesRefused++; return; }
        // 納棺は口へ運ぶ (引き寄せ)・ほかは弾き飛ばす (噛みつきの印)
        byte hit = (byte)(SeatPid | (kind == Rites.Encoffin ? 0 : 0x80));
        GrabCall.Send(hit);
        OnGrab(hit);
        BattleBlight.HostOnHit();
    }

    // 席の船がビルにぶつかった傷 (当たりは席の人の画面で決まる)。溜めて決まった間隔で送る
    private const float CrashFlushSec = 0.25f;
    private const float CrashMaxPerSecond = 60f; // 正面衝突は 0.3 秒に 1 回まで (1 回で最大 22) + 擦れ (毎秒 2 前後)
    private static float _crashDmg;
    private static int _crashSector = 255;
    private static double _crashFlushAt, _crashWindowAt;
    private static float _crashWindow;
    internal static int CrashSent, CrashTaken, CrashRefused; // 確認用

    internal static void NoteCrash(float dmg, int sector)
    {
        if (!LocalSeated || dmg <= 0f) return;
        _crashDmg += dmg;
        if (sector is >= 0 and < 14) _crashSector = sector;
    }

    private static void TickCrash(double now)
    {
        if (_crashDmg <= 0f || now < _crashFlushAt) return;
        _crashFlushAt = now + CrashFlushSec;
        float d = _crashDmg;
        byte sec = (byte)_crashSector;
        _crashDmg = 0f;
        _crashSector = 255;
        CrashSent++;
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostCrash(PlayerControl.LocalPlayer, d, sec);
        else CrashCall.Send(((ushort)System.Math.Clamp((int)System.MathF.Round(d * 10f), 0, 65535), sec));
    }

    private static void HostCrash(PlayerControl sender, float dmg, byte sector)
    {
        if (!Active || !sender || sender.PlayerId != SeatPid || dmg <= 0f || HullHp <= 0f) { CrashRefused++; return; }
        double now = FlightWire.Mono();
        if (now - _crashWindowAt >= 1.0) { _crashWindowAt = now; _crashWindow = 0f; }
        dmg = System.Math.Min(dmg, CrashMaxPerSecond - _crashWindow);
        if (dmg <= 0f) { CrashRefused++; return; }
        _crashWindow += dmg;
        if (!FlightWire.HostStrike((byte)SeatPid, dmg, sector < 14 ? sector : -1)) { CrashRefused++; return; }
        CrashTaken++;
    }

    private static sbyte S8(float v) => (sbyte)System.Math.Clamp((int)System.MathF.Round(v * 127f), -127, 127);

    // 自分の船がビルにぶつかってへこんだ / 壁にひびを入れた (Arena の出来事から)。戦いの間の席の人だけが送る
    internal static void NoteDent(UnityEngine.Vector3 lp, UnityEngine.Vector3 dir, float vol)
    {
        if (!LocalSeated) return;
        short Q(float v) => (short)System.Math.Clamp((int)System.MathF.Round(v * 100f), -32767, 32767);
        DentCall.Send((Q(lp.x), Q(lp.y), Q(lp.z), S8(dir.x), S8(dir.y), S8(dir.z), (ushort)System.Math.Clamp((int)System.MathF.Round(vol * 10f), 1, 65535)));
    }

    internal static void NoteCrack(UnityEngine.Vector3 at, UnityEngine.Vector3 n, float impact, int bld, int seed)
    {
        if (!LocalSeated || bld < 0 || bld > 65535) return;
        CrackCall.Send((at.x, at.y, at.z, S8(n.x), S8(n.y), S8(n.z), (ushort)System.Math.Clamp((int)System.MathF.Round(impact * 10f), 1, 65535), (ushort)bld, (ushort)(seed & 0xFFFF)));
    }

    private static void OnDent(PlayerControl sender, (short x, short y, short z, sbyte ax, sbyte ay, sbyte az, ushort vol10) m)
    {
        if (!Active || !sender || sender.PlayerId != SeatPid || m.vol10 == 0) return;
        JoltDent(m.ax / 127f, m.ay / 127f, m.az / 127f);
        Arena.RemoteDent(sender.PlayerId, new UnityEngine.Vector3(m.x / 100f, m.y / 100f, m.z / 100f),
            new UnityEngine.Vector3(m.ax / 127f, m.ay / 127f, m.az / 127f), m.vol10 / 10f);
    }

    // ビルにぶつかった: 1 回の衝突で何面も届くので、間を空けて 1 回の衝撃にする
    private static double _dentJoltAt;
    private static void JoltDent(float ax, float ay, float az)
    {
        double now = FlightWire.Mono();
        if (now < _dentJoltAt) return;
        _dentJoltAt = now + 0.35;
        ShipMotion.JoltShip(ax, ay, az, 0.7f);
    }

    private static void OnCrack(PlayerControl sender, (float x, float y, float z, sbyte nx, sbyte ny, sbyte nz, ushort imp10, ushort bld, ushort seed) m)
    {
        if (!Active || !sender || sender.PlayerId != SeatPid || m.imp10 == 0) return;
        if (!float.IsFinite(m.x) || !float.IsFinite(m.y) || !float.IsFinite(m.z) || System.Math.Abs(m.x) > 1e5f || System.Math.Abs(m.y) > 1e5f || System.Math.Abs(m.z) > 1e5f) return;
        // 立っている棟の番号だけ (崩れた棟・無い番号のひびは置かない)
        if (FlightCity.Active && FlightCity.HpMax(m.bld) <= 0f) return;
        Arena.RemoteCrack(new UnityEngine.Vector3(m.x, m.y, m.z), new UnityEngine.Vector3(m.nx / 127f, m.ny / 127f, m.nz / 127f), m.imp10 / 10f, m.bld, m.seed);
    }

    private static void OnGrab(byte v)
    {
        int pid = v & 0x7F;
        bool bite = (v & 0x80) != 0;
        var lp = PlayerControl.LocalPlayer;
        bool mine = Active && lp && lp.PlayerId == pid && Arena.Active && Arena.LocalModel == 0;
        bool lunge = Rites.Kind == 0 && bite && Lunge.NotedStep is Lunge.Step.Dash or Lunge.Step.Land;
        if (Active) ShipMotion.Struck(pid, AbyssId, lunge ? 1.5f : bite ? 1f : 0.75f);
        if (!Active || !Arena.Active) return;
        if (LocalIsAbyss) { Monster.HitConfirm(bite ? 1f : 0.6f); if (lunge) Rites.Feed(1.5f); }
        // 突進で先に飛ばした船には、ホストの返事でもう一度は当てない (返事が遅れると突進の段は終わっているので、段では見分けない)
        if (mine && bite && FlightWire.Mono() - _rammedAt < 2.0) { _rammedAt = -1e9; return; }
        // 噛まれた船は引き寄せを切って弾き飛ばす (引き寄せは毎フレーム押す速さを入れ直すので、残すと押し出しが消える)
        if (mine) { if (bite) Monster.Released(); else Monster.Grabbed(); }
        // 音の種類は受けた側で決める: 大技の最中なら叩かれる音・噛みつきは噛み砕かれる音・柱は焼かれる音
        int kind = Rites.Kind != 0 || lunge ? 2 : bite ? 1 : 0;
        Arena.StrikeImpact(pid, AbyssId, lunge ? RamPower : bite ? 1.2f : 0.4f, mine && bite, kind, lunge);
    }

    private static void OnFlinch(byte pid)
    {
        var lp = PlayerControl.LocalPlayer;
        if (Active && lp && lp.PlayerId == pid && Arena.Active && Arena.LocalModel == 1) Monster.Flinch();
    }

    // ホスト: 撃った人の報告で耐久を減らした後 (FlightWire.OnHit から)
    internal static void HostDamaged(int pid, int model, float hp, float dmg, int sector, bool shot)
    {
        if (!Active) return;
        if (pid == AbyssId && model == 1)
        {
            MonsterHp = hp;
            if (shot) { GunSec[_gunAt] += dmg; _gunHit = true; }
            if (hp <= 0) HostEnd(EndReason.MonsterDown);
            return;
        }
        if (model != 0 || pid != SeatPid) return;
        HullHp = hp;
        HullStress.Hit(sector, dmg);
        if (sector >= 0 && sector < SectorDmg.Length)
        {
            SectorDmg[sector] += dmg;
            if (SectorDmg[sector] >= BlastEvery) { SectorDmg[sector] = 0; BlastRoom(sector); }
        }
        if (hp <= 0) HostEnd(EndReason.HullDestroyed);
    }

    private static readonly Vector2 HuskSkeld = new(-0.70f, -15.65f); // スケルドの倉庫の床 (反転していない座標)

    // 3D の船の区画 → 2D のスケルドの部屋
    private static readonly SystemTypes[] RoomOf =
    {
        SystemTypes.Nav, SystemTypes.Weapons, SystemTypes.Shields, SystemTypes.LifeSupp, SystemTypes.Cafeteria, SystemTypes.Admin, SystemTypes.Storage,
        SystemTypes.Comms, SystemTypes.Electrical, SystemTypes.MedBay, SystemTypes.Security, SystemTypes.UpperEngine, SystemTypes.LowerEngine, SystemTypes.Reactor,
    };

    // 今の船 (スケルド以外のマップでは替えたスケルド) の部屋
    internal static PlainShipRoom RoomOfSector(int sector) =>
        sector < 0 || sector >= RoomOf.Length ? null : ShipSwap.StageRoom(RoomOf[sector]);

    // その所の区画 (部屋の外なら -1)
    private static int SectorAt(Vector2 at)
    {
        for (int i = 0; i < RoomOf.Length; i++)
        {
            var r = RoomOfSector(i);
            if (r && r.roomArea.OverlapPoint(at)) return i;
        }
        return -1;
    }

    private static void BlastRoom(int sector, Vector2? away = null)
    {
        var room = RoomOfSector(sector);
        if (!room) return;
        var b = room.roomArea.bounds;
        Vector2 at = b.center;
        for (int i = 0; i < 8; i++)
        {
            var p = new Vector2(Random.Range(b.min.x, b.max.x), Random.Range(b.min.y, b.max.y));
            if (!room.roomArea.OverlapPoint(p) || (away is { } a && (p - a).sqrMagnitude < 6.5f)) continue;
            at = p;
            break;
        }
        if (away is { } keep && (at - keep).sqrMagnitude < 6.5f) return; // 部屋が狭くて離せない時は壊さない (揺れだけ)
        var res = Terrain.TerrainApi.WorldBlast(at, BlastRadius);
        if (!res.Ok) { Plugin.Logger.LogInfo($"battle: room blast refused ({res.Why})"); return; }
        Terrain.TerrainApi.WorldIgnite(at, 0.5f, 0.6f);
        Blasts++;
    }

    // 他の人の能力や流れで動かしてはいけない人: 根を張った深淵 (儀式・抜け殻) と、操縦席に着いている人。
    // どちらも本人は別の場面を見ているので、体だけが動くと戻せない。
    // 小さな船へ走る間 (掴まれたままだと乗り遅れて倒れる) と全員で見る映像の間は、全員
    internal static bool Fixed(byte id) =>
        Voyage.On || FilmKit.On || (Active && id == SeatPid) || (Roles.Impostor.Abyss.AnyInMatch && RoleState.Of(PortKit.ById(id)) is Roles.Impostor.Abyss { Planted: true });
    // 自分の端末: 2D の体を動かせない場面にいる (3D の席と化物・小さな船の中・映像)。止まっている秒や猶予を数える役職はこの間を数えない
    internal static bool LocalAway => Arena.Active || FilmKit.On || Voyage.On;
    internal static bool Fixed(PlayerControl p) => p && Fixed(p.PlayerId);
    // その人を動かしている端末で: 2D の体を動かせない場面にいるか (自分とホストが動かすボットのどちらにも使える)
    internal static bool Away(PlayerControl p) => p && p.AmOwner ? LocalAway : Fixed(p);

    private static bool CanSit(PlayerControl p) =>
        SeatPid < 0 && PortKit.Alive(p) && p.PlayerId != AbyssId && !p.inVent && InNav(p);

    private static bool CanTouch(PlayerControl p)
    {
        if (!PortKit.Alive(p) || p.PlayerId == AbyssId || p.PlayerId == SeatPid || p.inVent) return false;
        // 眷属は触れる (触れない差から眷属だと試されないように。正体はもう知っている)
        if (PortKit.IsImpostor(p) || (PortKit.IsMad(p) && !BattleKin.Is(p.PlayerId))) return false;
        var husk = PortKit.ById(AbyssId);
        return husk && Vector2.Distance(p.GetTruePosition(), husk.GetTruePosition()) <= TouchReach + 0.25f;
    }

    private static PlainShipRoom _nav;
    private static int _navKey = -1;
    internal static bool InNav(PlayerControl p) => InNav(p.GetTruePosition()) || (!p.AmOwner && _nav && PortKit.InRoom(_nav, p));
    internal static bool InNav(Vector2 at)
    {
        // 舞台 (本物の船か複製) が替わった時だけ探し直す
        int key = ShipSwap.StageKey;
        if (key != _navKey || !_nav)
        {
            _navKey = key;
            _nav = ShipSwap.StageRoom(SystemTypes.Nav);
        }
        return _nav && _nav.roomArea.OverlapPoint(at);
    }

    // 航行の部屋の中の、体が立てる所 (席の人を追放した後の始まりの位置)。
    // 部屋の範囲は船の外の宙まで含むので、席の人がいた所 from から壁を挟まずに届く所だけを選ぶ
    internal static bool SeatRoomSpot(Vector2 from, out Vector2 root)
    {
        root = default;
        InNav(default(Vector2));
        if (!_nav) return false;
        var b = _nav.roomArea.bounds;
        for (int i = 0; i < 40; i++)
        {
            var at = new Vector2(Random.Range(b.min.x, b.max.x), Random.Range(b.min.y, b.max.y));
            if (!_nav.roomArea.OverlapPoint(at) || !Roles.Impostor.Pusher.CanStand(at)
                || PhysicsHelpers.AnythingBetween(from, at, Constants.ShipAndObjectsMask, false)) continue;
            root = at + new Vector2(0f, BodyLift);
            return true;
        }
        root = from + new Vector2(0f, BodyLift);
        return InNav(from);
    }
    private const float BodyLift = 0.3636f; // 体の根は足元よりこれだけ上

    // ---- 全員 ----
    private static void OnStart(byte abyss, float sec, float full, Vector2 husk)
    {
        if (Active || !ShipStatus.Instance) return;
        RiteFilm.Stop(); // 前の映像がまだ残っていれば (遅れている端末) 打ち切って揃える
        VoyageFilm.Stop();
        Fx.MapMelt.Stop();
        // 練習戦の最中に本番の戦いが始まったら、練習戦を先に片付ける
        if (Spar.On) Spar.Stop();
        RetreatFilm.Stop();
        DefeatFilm.Stop();
        Active = true;
        TimeRewind.Clear(); // 戦いの始まりより前へは戻さない
        Fx.MrpBundle.WantBossSkin(2, true);
        AbyssId = abyss;
        _byAbyss = RoleState.Of(abyss) is Roles.Impostor.Abyss;
        SeatPid = -1;
        _sec = Mathf.Clamp(sec, 5f, 600f);
        StartClock();
        _shipGen = Terrain.GameClock.ShipGen;
        HullHp = HullMax;
        _monsterFull = Mathf.Clamp(full, 1f, 1e5f);
        MonsterHp = MonsterMax;
        Final = false;
        _tasksDone = GameData.Instance ? GameData.Instance.CompletedTasks : 0;
        ClearGun();
        BattleStations.Reset();
        CabinView.Reset();
        RetreatFilm.ReportSeen();
        DefeatFilm.ReportSeen();
        RestartKillWait();
        System.Array.Clear(SectorDmg, 0, SectorDmg.Length);
        Blasts = 0;
        LastEnd = "-";
        _hostTongueAt = _hostBiteAt = _flinchSentAt = -1e9;
        _hostRiteAt = -1e9; _hostRiteKind = 0; _hostRiteHit = true;
        RitesRefused = 0;
        System.Array.Clear(MonsterSectorDmg, 0, MonsterSectorDmg.Length);
        Flinches = 0;
        Monster.Reset();
        Rites.Reset();
        Lunge.Reset();
        LungesTaken = LungesRefused = 0;
        _rammedAt = -1e9;
        CitySync.Clear();
        ShowMourned(abyss);
        _crashDmg = 0f; _crashSector = 255; _crashWindow = 0f;
        CrashSent = CrashTaken = CrashRefused = 0;
        BattleMeeting.OnBattleStart();
        BattleSeat.Reset();
        HullStress.Reset();
        BattleBlight.Reset();
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) BattleBlight.HostReset();
        Roles.SiteRoots.OnBattleStart();
        BattlePledge.OnStart(abyss);
        ShipMotion.Reset();
        // スケルド以外のマップ: 替えたスケルドへ全員が移る (抜け殻はホストが決めた所)
        ShipSwap.OnBattleStart(abyss, husk);
        Fx.MrpBundle.WantHull();
        Terrain.SolidMap.Ensure(); // ひびの道筋と落ちる欠片が歩ける所の地図を見る
        _drainAt = FlightWire.Mono() + DrainGrace + (Hangar.Used ? Hangar.WalkSec : 0f);
        _emptyAt = FlightWire.Mono() + DrainGrace;
        Plugin.Logger.LogInfo($"battle: start abyss={abyss} sec={sec}");
        _alarmAt = 0;
        _alarms = AlarmTimes;
        _alarmFlash = true;
        Late = false;
        var lp = PlayerControl.LocalPlayer;
        bool mine = lp && lp.PlayerId == abyss;
        if (!mine) PortKit.Notice(StartText(lp));
        if (mine)
        {
            MoveSpeed.Add(HuskKey, 0f, 9999f);
            if (Hide.Hides) _fromRot = Quaternion.Euler(0f, Hide.SearchYaw, 0f); // 隠れる段はこの後で始まる
            EnterArena(1, 1);
            _fromRot = null;
            FilmKit.Black(0f); // ここから先の明け方は始まりの演出が持つ
            // 知らせの字は、演出が明けてから出す
            if (_inArena) Awaken.Begin(() => { if (Active) PortKit.Notice(StartText(PlayerControl.LocalPlayer)); });
            else PortKit.Notice(StartText(lp));
        }
        else Rules.GameRules.ShowReport();
        if (Active) Hide.OnBattleStart(); // 化物の人が 3D に入れず、始まってすぐ打ち切ったことがある
    }

    // 始まりの知らせ。できる事は人によって違うので (化物の本人・囚われ・幽霊・敵)、その人にできる事だけを伝える
    private static Text StartText(PlayerControl lp)
    {
        if (LocalIsAbyss) return new Text("Battle.StartedAbyss");
        string goal = Captive.LocalHeld ? "Battle.Goal.Held"
            : !PortKit.Alive(lp) ? PortKit.IsCrewSide(lp) && !Spectate.IsWatching(lp.PlayerId) ? "Battle.Goal.Ghost" : "Battle.Goal.Watch"
            : BattlePledge.LocalAsked ? "Battle.Goal.Foe" : "Battle.Goal.Crew";
        // 格納庫と乗船口から始まる人には、船内への道も同じ知らせで伝える
        return new Text(!Hangar.StartsHere(lp) ? "Battle.Started" : EntryRoom.Used ? "Entry.Started" : "Hangar.Started").With("goal", new Text(goal));
    }

    // 化物を退けた知らせ (mine = 化物だった本人・与した人は一緒に連れて行かれる)
    private static Text RepelledText(bool mine, bool talk) => new(mine
        ? talk ? "Battle.RepelledAbyssMeeting" : "Battle.RepelledAbyss"
        : BattlePledge.LocalCanBlight ? "Battle.RepelledAllied" : talk ? "Battle.RepelledMeeting" : "Battle.Repelled");

    // 残り時間を頭から数え始める / 隠れている間は止めておく
    private static float _sec;
    internal static void StartClock() => _endsAt = FlightWire.Mono() + _sec;
    internal static void HoldClock() => StartClock();

    private static void OnSeat(int pid)
    {
        if (!Active) return;
        int was = SeatPid;
        SeatPid = pid;
        Hide.NoteSeat(pid);
        ClearGun();
        PilotChair.Sit(pid);
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        if (pid == lp.PlayerId && was != pid)
        {
            MoveSpeed.Add(HuskKey, 0f, 9999f);
            // 体の本当の位置は椅子の手前の床 (立った時にそのまま歩ける所)
            Teleport.Self(PilotChair.Floor + new Vector2(0f, BodyLift));
            // 船が隠れている・逃げている間は、その姿から操縦を継ぐ
            if (Hide.ShipPose(out var sp, out _, out var sq, out _)) { _fromAt = sp; _fromRot = sq; }
            EnterArena(0, 0);
            _fromAt = null;
            _fromRot = null;
        }
        else if (was == lp.PlayerId && pid != was)
        {
            MoveSpeed.Remove(HuskKey);
            LeaveArena();
        }
    }

    // 戦いが終わった (全員の端末で・理由と化物だった人)
    internal static event System.Action<EndReason, byte> Ended;

    private static void OnReveal(byte who)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!Active || !lp || lp.PlayerId != who) return;
        var abyss = PortKit.ById(AbyssId);
        string name = abyss && abyss.Data != null ? abyss.Data.PlayerName : "?";
        PortKit.Notice(new Text("Battle.TouchedYou").With("name", name));
    }

    // 化物の遺影: 真ん中の大きな写真 = 儀式で木になった人・小さい写真 = 生贄にされた人。戦いの途中で戻った人の写真もそのまま残る
    private static readonly System.Collections.Generic.List<(byte id, Vector2 at)> MournSites = new();
    private static readonly System.Collections.Generic.List<byte> MournIds = new();
    internal static void ShowMourned(byte abyss, bool pin = false)
    {
        Captive.Sites(abyss, MournSites);
        MournIds.Clear();
        MournIds.Add(abyss);
        for (int i = MournSites.Count - 1; i >= 0; i--) MournIds.Add(MournSites[i].id);
        MournPhotos.Show(MournIds, pin);
    }

    private static void OnEnd(EndReason why, byte who)
    {
        if (!Active) return;
        Active = false;
        Hide.OnBattleEnd();
        byte endedAbyss = AbyssId;
        Final = false;
        CabinView.Reset();
        Fx.MrpBundle.WantBossSkin(2, false);
        LastEnd = why.ToString();
        Plugin.Logger.LogInfo($"battle: end {why} who={who}");
        var lp = PlayerControl.LocalPlayer;
        bool wasAbyss = lp && lp.PlayerId == AbyssId;
        bool wasSeat = lp && lp.PlayerId == SeatPid;
        int pilot = SeatPid;
        SeatPid = -1;
        BattleSeat.Reset();
        // 戦いの間には戻れない (抜け殻・席の人の体と戦いの状態が食い違う)。会議と同じく、終わった時に時戻しの記録を捨てる
        Roles.TimeRewind.Abort();
        PilotChair.Leave();
        BattleComms.Reset();
        BattleBlight.OnBattleEnd();
        BattlePledge.OnBattleEnd(why == EndReason.MonsterDown);
        _readoutLife?.Release();
        _readoutLife = null;
        _readout = null;
        // 化物を退けた時は、全員に化物が退いていく映像を流す (3D にいた人はそのまま続けて見る)
        bool film = why == EndReason.MonsterDown && RetreatFilm.Begin(endedAbyss, who == 1);
        // 化物が勝った時は、全員に船が葬儀の場になって弾ける映像を流す (3D にいた人は暗転して船の中へ戻ってから)
        bool lost = why is EndReason.Timeout or EndReason.HullDestroyed && who != DefeatFilm.None && DefeatFilm.Begin(endedAbyss, who == 1);
        // 映像が無ければ今、与した人を連れて行き、己の道の敵がいなければクルーの勝ち (映像があれば映像の後 = AfterRetreat)
        if (why == EndReason.MonsterDown && !film && AmongUsClient.Instance && AmongUsClient.Instance.AmHost) BattlePledge.HostRepelled(endedAbyss);
        // 映像と、囚われの人が棺から出てくるのを見終えたら会議を開く。それまで誰も倒されないようにする
        bool talk = why == EndReason.MonsterDown && BattleAftermath.Wanted;
        if (talk) { BattleAftermath.Plan(pilot, film ? RetreatFilm.Total(who == 1) : 0); RestartKillWait(true); }
        if (!film && !lost && (wasAbyss || wasSeat)) LeaveForFilm();
        // スケルド以外のマップ: 映像が無ければ今、元のマップへ戻る (退く映像があれば映像の後 = AfterRetreat)
        if (!film && !lost) ShipSwap.ReturnHome();
        Monster.Reset();
        Rites.Reset();
        Lunge.Reset();
        var stunned = PortKit.ById(endedAbyss);
        if (stunned && !film && why is EndReason.MonsterDown or EndReason.Touched) MoveSpeed.Add(StunKey, 0f, StunSec, stunned);
        if (lp && who == lp.PlayerId && why == EndReason.Touched)
        {
            var abyss = PortKit.ById(AbyssId);
            string name = abyss && abyss.Data != null ? abyss.Data.PlayerName : "?";
            PortKit.Notice(new Text("Battle.TouchedYou").With("name", name));
        }
        else if (!film && !lost && why is not (EndReason.Timeout or EndReason.HullDestroyed)) PortKit.Notice(why != EndReason.MonsterDown ? new Text("Battle.Severed") : RepelledText(wasAbyss, talk));
        if (!film) Rules.GameRules.ShowReport();
        try { Ended?.Invoke(why, endedAbyss); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Battle.Ended: {e}"); }
    }

    // 戦いの 3D を出る (動けない印を外す)。化物が退く映像は、同じ街に入り直して流す
    internal static void LeaveForFilm()
    {
        MoveSpeed.Remove(HuskKey);
        LeaveArena();
    }

    // 化物が退く映像が終わった (全員の端末で)
    internal static void AfterRetreat(byte abyss)
    {
        ShipSwap.ReturnHome();
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) BattlePledge.HostRepelled(abyss);
        var lp = PlayerControl.LocalPlayer;
        var stunned = PortKit.ById(abyss);
        if (PortKit.Alive(stunned)) MoveSpeed.Add(StunKey, 0f, StunSec, stunned);
        PortKit.Notice(RepelledText(lp && lp.PlayerId == abyss, BattleAftermath.Planned));
        RestartKillWait(true);
        Rules.GameRules.ShowReport();
    }

    // 全員: 始まりと残りわずかになった時に、原子炉と同じ警報音を数回だけ鳴らす。赤く光るのは始まりの 1 回だけ
    // (戦いは長いので、光らせ続けると目に負担になる。その間の様子は ShipLamps の灯りと船体の軋みで伝える)。
    // 光や音を切る端末の設定はサボタージュの警報と同じ物に従う
    private static void TickAlarm(double now)
    {
        // 臨時会議や時戻しで残りが増えたら、次にわずかになった時にまた鳴らす
        if (!Late && Left <= LateSec) { Late = true; _alarms = AlarmTimes; }
        else if (Late && Left > LateSec + 3f) Late = false;
        if (_alarms <= 0 || now < _alarmAt || MeetingHud.Instance) return;
        _alarmAt = now + 1.0;
        if (Hide.Hidden) return; // 息を潜めている間は鳴らさず、出てきてから鳴らす
        _alarms--;
        // 3D の間は全画面を赤く光らせない (照準と的が読めなくなる・残り時間は 3D の画面の上に出る)
        if (_alarmFlash && Menu.ClientOptions.SabotageFlash.Value && !Arena.Active) PortKit.Flash(AlarmRed, 0.9f);
        _alarmFlash = false;
        var ship = ShipStatus.Instance;
        if (Menu.ClientOptions.SabotageAlarm.Value && ship && ship.SabotageSound && SoundManager.Instance)
            SoundManager.Instance.PlaySound(ship.SabotageSound, false, 1f, null);
    }

    // ---- 時戻し (BattleRewind) ----

    internal static void SaveSectors(float[] to) => System.Array.Copy(SectorDmg, to, SectorDmg.Length);
    internal static void LoadSectors(float[] from) => System.Array.Copy(from, SectorDmg, SectorDmg.Length);

    // 逆再生の間の見た目の数字
    internal static void ShowPast(float hull, float monster, float left)
    {
        HullHp = hull;
        MonsterHp = monster;
        _endsAt = FlightWire.Mono() + left;
    }

    internal static void Rewound(float hull, float monster, float left, bool final)
    {
        ShowPast(hull, monster, left);
        Final = final;
        ClearGun();
        _crashDmg = 0f;
        _crashSector = 255;
        _hostTongueAt = _hostBiteAt = _flinchSentAt = _hostRiteAt = -1e9;
        _hostRiteHit = true;
        TasksRewound();
        if (Arena.Active) Arena.LocalHpFromHost(LocalIsAbyss ? monster : hull);
    }

    // タスクが戻った分だけ数え直す (やり直したタスクも化物を削る)
    internal static void TasksRewound()
    {
        if (Active && GameData.Instance) _tasksDone = System.Math.Min(_tasksDone, GameData.Instance.CompletedTasks);
    }

    // ホスト: 耐久を配り直し、席を戻し先の人に合わせる
    internal static void HostRewound(int seat)
    {
        double now = FlightWire.Mono();
        _drainAt = now + 1.0;
        _emptyAt = now + EmptyGrace;
        if (seat >= 0 && !PortKit.Alive(PortKit.ById((byte)seat))) seat = -1; // 戻し先の人が抜けていれば空席
        if (seat != SeatPid) HostSeat(seat);
        FlightWire.HostSetHp(AbyssId, MonsterHp);
        if (SeatPid >= 0) FlightWire.HostSetHp((byte)SeatPid, HullHp);
    }

    // 今の街と船を捨て、戻し先の所から 3D に入り直す
    internal static void Reenter(Vector3? at, Quaternion? rot, Vector3? home)
    {
        if (!Active || !_inArena) return;
        if (LocalIsAbyss) Lunge.SetHome(home);
        _fromAt = at;
        _fromRot = rot;
        EnterArena(LocalIsAbyss ? 1 : 0, LocalIsAbyss ? 1 : 0);
        _fromAt = null;
        _fromRot = null;
    }
    private static Vector3? _fromAt;
    private static Quaternion? _fromRot;

    private static void EnterArena(int model, int team)
    {
        if (Arena.Active) Arena.Exit();
        // 入り直し: 前の入りで書き換えた値を先に戻す (戦いの値を「入る前の値」として控えない)
        if (_inArena) { RestoreArena(); _inArena = false; }
        SaveArena();
        FlightParams.Values[FlightParams.Find("arena")] = ArenaRadius;
        FlightParams.Values[FlightParams.Find("boltLife")] = BoltLife;
        Arena.Stage = TownStage;
        Arena.LocalModel = model;
        Arena.LocalTeam = team;
        Arena.MonsterScale = MonsterScale;
        Arena.MonsterAnchored = true;
        Arena.SpawnAt = _fromAt ?? (model == 1 ? Lunge.Home : SeatSpawn); // 入り直した化物は、突進で動いた先から
        Arena.SpawnRot = _fromRot ?? (model == 1 ? Quaternion.Euler(0f, Hide.StartYaw, 0f) : Quaternion.identity);
        string r;
        try { r = Arena.Enter(0); }
        catch (System.Exception e) { Plugin.Logger.LogError($"battle: enter {e}"); Arena.Exit(); r = e.GetType().Name; }
        _inArena = r == "ok";
        if (_inArena)
        {
            int razed = FlightCity.Raze(NestPos.x, NestPos.z, NestRadius);
            CitySync.ApplyAll();
            Plugin.Logger.LogInfo($"battle: nest razed {razed} buildings city={FlightCity.Active}");
            return;
        }
        Plugin.Logger.LogWarning($"battle: enter failed {r}");
        RestoreArena();
        // 化物を操れないまま抜け殻で時間切れを待つことにならないよう、戦いを打ち切ってもらう。席の人は席を立つ
        if (model == 1) DebugAsk(3);
        else { MoveSpeed.Remove(HuskKey); DebugAsk(1); }
    }

    // 宇宙の幕の奥に、根を張った化物を置いて入る (化物の側から見た映像の場面。映像の表の花の芯の位置と揃える)
    private static readonly Vector3 GateNestPos = new(0f, 150f, 6200f);
    // nest = 化物を置く (船の側の映像は、幕の奥に何も置かない)
    internal static string EnterGateNest(bool nest = true)
    {
        if (Active) return "battle active";
        if (Arena.Active) Arena.Exit();
        Arena.Stage = 0;
        Arena.LocalModel = Arena.LocalTeam = 0;
        Arena.MonsterScale = MonsterScale;
        Arena.MonsterAnchored = true;
        Arena.TargetAt = GateNestPos;
        string r;
        try { r = Arena.Enter(nest ? 1 : 0); }
        catch (System.Exception e) { Plugin.Logger.LogError($"battle gate nest: {e}"); Arena.Exit(); r = e.GetType().Name; }
        Arena.TargetAt = null;
        return r;
    }

    // 確かめ用: 戦いを始めずに、戦いと同じ街と巣に入る (model 1 = 自分が化物・0 = 自分は席のスケルドで化物は的)
    // target = 自分が船の時に、巣へ的の化物を置く (練習戦は相手の化物を自分で置くので置かない)
    internal static string DebugNest(int model, bool target = true)
    {
        if (Active) return "battle active";
        if (Arena.Active) Arena.Exit();
        Arena.Stage = TownStage;
        Arena.LocalModel = model;
        Arena.LocalTeam = model == 1 ? 1 : 0;
        Arena.MonsterScale = MonsterScale;
        Arena.MonsterAnchored = true;
        Arena.SpawnAt = model == 1 ? NestPos : SeatSpawn;
        Arena.SpawnRot = model == 1 ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;
        Arena.TargetAt = NestPos;
        FlightParams.Values[FlightParams.Find("arena")] = ArenaRadius;
        FlightParams.Values[FlightParams.Find("boltLife")] = BoltLife;
        string r;
        try { r = Arena.Enter(model == 1 || !target ? 0 : 1); }
        catch (System.Exception e) { Plugin.Logger.LogError($"battle nest: {e}"); Arena.Exit(); r = e.GetType().Name; }
        Arena.TargetAt = null;
        if (r != "ok") return r;
        return $"ok razed={FlightCity.Raze(NestPos.x, NestPos.z, NestRadius)}";
    }

    // 儀式が成った後の映像の場面に入る (戦いとは別・自分は船の役)。gate = 宇宙の幕の場面 (nest = その奥に化物を置く)・偽 = 夜の街の巣
    private static bool _inFilm;
    internal static string EnterFilm(bool gate, bool nest)
    {
        if (Active) return "battle active";
        if (!_inFilm) SaveArena();
        _inFilm = true;
        if (gate) return EnterGateNest(nest);
        string r = DebugNest(0);
        return r.StartsWith("ok") ? "ok" : r;
    }

    internal static void LeaveFilm()
    {
        if (!_inFilm) return;
        _inFilm = false;
        if (Arena.Active) Arena.Exit();
        RestoreArena();
    }

    private static void SaveArena()
    {
        _savedStage = Arena.Stage; _savedModel = Arena.LocalModel; _savedTeam = Arena.LocalTeam;
        _savedArena = FlightParams.Values[FlightParams.Find("arena")];
        _savedBoltLife = FlightParams.Values[FlightParams.Find("boltLife")];
    }

    private static void LeaveArena()
    {
        if (Arena.Active) Arena.Exit();
        if (_inArena) RestoreArena();
        _inArena = false;
    }

    private static void RestoreArena()
    {
        BattleStations.RestoreSpeed();
        Arena.Stage = _savedStage; Arena.LocalModel = _savedModel; Arena.LocalTeam = _savedTeam;
        FlightParams.Values[FlightParams.Find("arena")] = _savedArena;
        FlightParams.Values[FlightParams.Find("boltLife")] = _savedBoltLife;
        Arena.MonsterScale = 1f;
        Arena.MonsterAnchored = false;
        Arena.SpawnAt = null;
        Arena.SpawnRot = null;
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
    private static TaskNotice _readout, _stationsOut, _gunOut, _todoOut;
    private static int _shownSec = -1, _shownHull = -1, _shownMonster = -1;
    private static bool _shownOn;

    // 毎フレーム (Plugin の Update から)
    internal static void Tick()
    {
        BlightArt.Tick();   // 戦いの後も枯れる動きを最後まで
        SludgeArt.Tick();
        KinSabotage.Frame();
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

        if (_inArena) CitySync.Tick();
        Hide.Tick(Time.deltaTime);
        CabinView.Draw();
        double now = FlightWire.Mono();
        if (_inArena) TickCrash(now);
        if (now >= _checkAt)
        {
            _checkAt = now + 0.1;
            TickAlarm(now);
            BattleStations.Tick(now);
            CabinView.Scan();
            TickReadout();
            BattleSeat.TickLocal();
            Hide.NotePilot();
            BattleComms.Tick();
            BattleBlight.TickLocal();
            if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostTick(now);
        }
    }

    private static bool _byAbyss; // 深淵が始めた戦いか (全員の端末で持つ)
    private static void HostTick(double now)
    {
        if (TimeRewind.Playing) return;
        if (!Roles.Impostor.Abyss.Stands(AbyssId, _byAbyss)) { HostEnd(EndReason.AbyssGone); return; }
        if (SeatPid >= 0 && !PortKit.Alive(PortKit.ById((byte)SeatPid))) HostSeat(-1);
        if (now >= _endsAt) { HostEnd(EndReason.Timeout); return; }
        // 戦える人が 1 人もいなくなったら、船体が尽きるのを待たずに化物の勝ち (棺から起き上がる途中の人がいる間は待つ)
        if (GameEnd.Held || MeetingHud.Instance || Captive.AnyRising || AnyFighter(AbyssId)) _emptyAt = now + EmptyGrace;
        else if (now >= _emptyAt) { HostEnd(EndReason.HullDestroyed); return; }
        Hide.HostTick(now);
        BattleSeat.HostTick();
        BattleBlight.HostTick(now);
        HullStress.HostTick(now);
        HostDrain(now);
        HostGun(now);
    }

    private static double _emptyAt;
    private const double EmptyGrace = 3.0;

    // 化物と戦える人 (生きていて、深淵でも化物に与した人でもない) がいるか
    internal static bool AnyFighter(byte abyss)
    {
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p && p.PlayerId != abyss && PortKit.Alive(p) && !BattlePledge.IsAllied(p.PlayerId)) return true;
        return false;
    }

    // ホスト: 誰も操縦していない船は傷み続ける (席を空けておくのが得にならないように)
    private static double _drainAt;
    private const double DrainGrace = 10.0; // 始まってから航行の部屋へ走る間
    private static readonly RemoteCall<ushort> HullCall = new("Battle.Hull", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadUInt16(), (_, v) => { if (Active) { HullHp = v / 10f; EmptyCreak(); } });
    private static void HostDrain(double now)
    {
        if (SeatPid >= 0 || Hide.HoldsDrain(now)) { _drainAt = now + 1.0; return; }
        if (now < _drainAt) return;
        _drainAt = now + 1.0;
        HullHp = Mathf.Max(0f, HullHp - HullMax * EmptyDrain);
        HullStress.Hit(-1, HullMax * EmptyDrain);
        HullCall.Send((ushort)Mathf.RoundToInt(HullHp * 10f));
        EmptyCreak();
        if (HullHp <= 0f) HostEnd(EndReason.HullDestroyed);
    }

    // 誰も操縦していない船が傷んでいく (船体が配られるたび・3 回に 1 回だけ軋む)。船の中の人だけ
    private static int _creakN;
    private static void EmptyCreak()
    {
        if (SeatPid >= 0 || !LocalInShip || (_creakN++ % 3) != 0) return;
        Fx.Hearing.Self("battle_hull_creak", 0.45f, Fx.FxMath.Range(0.9f, 1.05f));
    }

    // 操縦の腕前の 1 行: 誰が操縦しているか・最後に当てた時刻・直近に与えた傷
    private static string GunLine()
    {
        var pilot = SeatPid < 0 ? null : PortKit.ById((byte)SeatPid);
        if (!pilot || pilot.Data == null) return new Text("Battle.Meeting.SeatEmpty").ToString();
        string name = pilot.Data.PlayerName;
        float ago = GunAgo;
        return ago < 0f ? new Text("Battle.Gun.None").With("name", name).ToString()
            : new Text("Battle.Gun.Line").With("name", name).With("ago", Mathf.FloorToInt(ago)).With("sec", GunWindow).With("n", GunPct).ToString();
    }

    private static void TickReadout()
    {
        if (!Vanilla.Hud) return;
        if (_readout == null || _readoutLife == null || _readoutLife.IsDead)
        {
            _readoutLife = RoleState.Match.Child();
            _readout = new TaskNotice(_readoutLife, new Color(1f, 0.3f, 0.25f));
            _stationsOut = new TaskNotice(_readoutLife, new Color(0.45f, 0.95f, 0.75f));
            _gunOut = new TaskNotice(_readoutLife, new Color(0.95f, 0.8f, 0.4f));
            _todoOut = new TaskNotice(_readoutLife, new Color(1f, 0.86f, 0.5f));
            _shownSec = -1;
        }
        int sec = Mathf.CeilToInt(Left);
        int hull = Mathf.CeilToInt(HullHp / HullMax * 100f), monster = Mathf.CeilToInt(MonsterHp / MonsterMax * 100f);
        // 本編のタスク一覧の頭に行で出す。3D の間は 3D の画面 (FlightHud) が同じ物を出すので隠す
        bool show = !Arena.Active && !Hide.Hidden;
        _stationsOut.Set(show, show ? BattleStations.Line() : null);
        bool gun = show && !_todoSeat && !(Hide.On && SeatPid < 0); // 席が空いている事は「今できる事」と逃げる船の行が言う
        _gunOut.Set(gun, gun ? GunLine() : null);
        if (sec == _shownSec && hull == _shownHull && monster == _shownMonster && show == _shownOn) { _readout.Keep(show); _todoOut.Keep(_todoShown); return; }
        var todo = show ? Todo() : null;
        _todoShown = todo != null;
        _todoOut.Set(_todoShown, todo);
        _shownSec = sec; _shownHull = hull; _shownMonster = monster; _shownOn = show;
        _readout.Set(show, new Text("Battle.Readout").With("sec", sec).With("hull", hull).With("monster", monster));
    }

    // 今できる事の 1 行 (見ている人の立場と残っている仕事で変わる)。仕事を全部終えた人にも、何もない時間を残さない。
    // 船が隠れている・逃げている間は Hide の行が、化物に与した人には BattlePledge の行が出る
    private static bool _todoShown, _todoSeat;
    private static string Todo()
    {
        _todoSeat = false;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || Hide.On || LocalIsAbyss || LocalSeated || BattlePledge.LocalCanBlight || BattlePledge.LocalAsked) return null;
        bool crew = PortKit.IsCrewSide(lp), tasks = crew && TasksLeft(lp);
        if (Captive.LocalHeld) return new Text(tasks ? "Battle.Todo.HeldTasks" : "Hide.IdleHeld");
        if (!PortKit.Alive(lp)) return crew && !Spectate.IsWatching(lp.PlayerId) ? new Text(tasks ? "Battle.Goal.Ghost" : "Battle.Todo.Watch") : null;
        if (SeatPid < 0) { _todoSeat = true; return new Text("Battle.Todo.Seat"); }
        int caskets = crew ? Captive.ShownBy(AbyssId) : 0;
        if (caskets > 0) return new Text(Final ? "Battle.Todo.CasketFinal" : "Battle.Todo.Casket").With("n", caskets).ToString();
        return new Text(tasks ? "Battle.Goal.Ghost" : "Battle.Todo.Guard");
    }

    internal static bool TasksLeft(PlayerControl p)
    {
        var list = p.Data != null ? p.Data.Tasks : null;
        if (list == null) return false;
        for (int i = 0; i < list.Count; i++) if (list[i] != null && !list[i].Complete) return true;
        return false;
    }

    // 船が替わった・試合を抜けた: 配る物なしで手元を片付ける
    internal static void Reset()
    {
        if (!Active && !_inArena) return;
        bool wasMine = LocalIsAbyss || LocalSeated;
        Active = false;
        Hide.Clear();
        Final = false;
        CabinView.Reset();
        Fx.MrpBundle.WantBossSkin(2, false);
        SeatPid = -1;
        BattleSeat.Reset();
        PilotChair.Leave();
        BattleBlight.Reset();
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
    private static int _buttonKind = -1; // 0 = 席・2 = 触る・3 = 席の人を引き下ろす

    internal static void TickButton()
    {
        if (!Active && _buttonLife == null) return;
        if (++_buttonCheck < 6) return;
        _buttonCheck = 0;
        int kind = Active ? WantButton() : -1;
        bool fresh = kind != _buttonKind || (kind >= 0 && (_buttonLife == null || _buttonLife.IsDead));
        if (fresh)
        {
            _buttonLife?.Release();
            _buttonLife = null;
            _button = null;
            _buttonKind = kind;
            if (kind < 0 || !Vanilla.Hud) { _buttonKind = -1; return; }
            byte k = (byte)kind;
            _buttonLife = RoleState.Match.Child();
            _button = ModButton.Create(_buttonLife, ButtonIcons.Get("rescue_pull"), new Text(kind == 0 ? "Battle.Sit" : kind == 3 ? "Battle.Seat.Pull" : "Battle.Touch"), 0f, () =>
            {
                if (!Active) return false;
                if (k == 3) { BattleSeat.Toggle(); return false; }
                if (AmongUsClient.Instance.AmHost) HostAsk(PlayerControl.LocalPlayer, k); else AskCall.Send(k);
                return true;
            });
        }
        if (kind == 3 && _button != null) BattleSeat.Dress(_button, fresh);
    }

    private static int WantButton()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!PortKit.Alive(lp) || lp.inVent || Arena.Active || MeetingHud.Instance) return -1;
        if (lp.PlayerId == AbyssId) return -1;
        Vector2 me = lp.GetTruePosition();
        if (!PortKit.IsImpostor(lp) && (!PortKit.IsMad(lp) || BattleKin.Is(lp.PlayerId)))
        {
            var husk = PortKit.ById(AbyssId);
            if (husk && Vector2.Distance(me, husk.GetTruePosition()) <= NearHusk) return 2;
        }
        if (SeatPid < 0 && InNav(me)) return 0;
        if (BattleSeat.LocalNear) return 3;
        return -1;
    }

    // 確認用
    internal static string Stat() =>
        $"active={Active} abyss={AbyssId} seat={SeatPid} left={Left:0.0} hull={HullHp:0.0}/{HullMax} monster={MonsterHp:0.0}/{MonsterMax} blasts={Blasts} inArena={_inArena} last={LastEnd} button={_buttonKind} refused={StrikesRefused} {BattleMeeting.Stat()} after={BattleAftermath.Last} {BattleSeat.Stat()} {PilotChair.Stat()} final={Final} gun={GunPct}/{GunAgo:0} {BattleStations.Stat()} {CabinView.Stat()} sec(body/mouth/eye)={MonsterSectorDmg[0]:0}/{MonsterSectorDmg[1]:0}/{MonsterSectorDmg[2]:0} flinches={Flinches} crash(sent/taken/refused)={CrashSent}/{CrashTaken}/{CrashRefused} rite(refused)={RitesRefused} lunge={LungesTaken}/{LungesRefused} {Lunge.Stat()} noted={Lunge.NotedStep} {Monster.Stat()} {Rites.Stat()}";

    // 確かめ用: 自分の端末から頼む (0 = 席・1 = 立つ・2 = 触る)
    internal static void DebugAsk(byte kind)
    {
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostAsk(PlayerControl.LocalPlayer, kind); else AskCall.Send(kind);
    }
}
