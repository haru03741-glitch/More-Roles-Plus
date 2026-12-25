using System;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物の練習戦: 戦いと同じ夜の街の巣に 1 人で入り、自動で飛ぶスケルドと戦う。手元だけで回し、何も送らない (船の状態も配らない)
// (2D の船内・警報・試合の勝敗には触らない)。耐久・段・技の値は本番の戦い (Battle / Monster / Rites) と同じ物を使う。
//   相手の船: 巣のまわりを回り、機首を化物へ向けて撃ちながら寄り、近づいたら離れる。溜めが見えると横へ逃げ、大技の予告からは離れる。
//   船の弾は見た目だけで、当たりは「機首が化物を向いている・届く・間に棟が無い」時に斉射ごとに数える
//   (口が開いていれば口の中・閉じていれば目に当たることがある = 本番と同じ倍率と怯み)。
//   腕前 Skill (0..1) で、よける割合・反応の速さ・弱点に当てる割合が変わる。
// 船の練習戦 (Pilot): 立場を入れ替え、自分が本物のスケルドを操って自動の化物と戦う。化物は遠くの船の枠に置き、
//   技は化物の人の手元と同じ処理 (Monster / Rites / Bloom / CityGrip) を枠の番号で進めるので、時間割・当たり・見た目が同じになる。
//   自分の弾はシムの当たり (区画つき) をそのまま数える。MonsterSkill (0..1) で化物の技の間隔と狙いの先読みが変わる。
//   PilotAuto = 確かめ用: 自分の船も自動で飛ばす (本物の船のシムへ入力を入れる = よけられるかを測る)
internal static unsafe class Spar
{
    internal const int BotPid = 200; // 相手の船の番号の印 (本物の PlayerId と重ならない値)

    internal static bool On { get; private set; }
    internal static float HullHp { get; private set; }
    internal static float MonsterHp { get; private set; }
    internal static float Skill = 0.6f;
    internal static float Duration = 0f; // 0 = 本番の制限時間
    // 役職の設定の頁から始めた練習: 本番の戦いで使える技だけにし、耐久が尽きたらそこで終わる
    internal static bool Lesson { get; private set; }

    // 練習を始める (pilot = 船を操る・偽 = 化物になる)。ロビーかフリープレイだけ。始められなければ理由の字を返す
    internal static string Practice(bool pilot)
    {
        if (!CanPractice) return new Text("Spar.NotHere");
        Skill = MonsterSkill = 0.5f;
        Duration = 0f;
        PilotAuto = false;
        Auto = false;
        Lesson = true;
        string no = Start(pilot);
        if (no == null) return null;
        Lesson = false;
        Plugin.Logger.LogWarning($"spar practice: {no}");
        return new Text("Spar.NotReady");
    }

    internal static bool CanPractice => !Battle.Active && !FilmKit.On && PlayerControl.LocalPlayer && InPlace;
    // 練習していてよい所か (練習の間に試合が始まったら、すぐ 3D を出る)
    internal static bool InPlace => LobbyBehaviour.Instance || TutorialManager.InstanceExists;
    internal static bool Trace;
    internal static bool Auto;           // 確かめ用: 化物も自動で動かす (釣り合いを測る)
    internal static bool AimOnly;        // 確かめ用: 自動の化物は船を狙うだけで、技は出さない
    internal static bool AutoBloom = true; // 確かめ用: 自動の化物が花の弾幕も使う (切ると前の打ち方)
    internal static bool AutoLunge = true; // 確かめ用: 自動の化物が突進も使う
    internal static int Slot { get; private set; } = -1; // 相手の番号 (化物の練習戦 = 相手の船・船の練習戦 = 相手の化物)
    internal static bool Pilot { get; private set; }     // 船の練習戦 (自分がスケルド)
    internal static bool PilotAuto;                      // 確かめ用: 船の練習戦で自分の船も自動で飛ばす
    internal static float MonsterSkill = 0.6f;           // 船の練習戦の化物の腕前
    internal static Vector3 MonsterPos { get; private set; } // 化物の体の真ん中 (突進で巣から動く)
    internal static int ShipSlot => Pilot ? Arena.LocalSlot : Slot;
    // 最終形態: 耐久が尽きても倒れず、街を動かす姿で立ち直る (耐久を張り直し、残り時間を延ばす)
    internal static bool Final { get; private set; }
    internal static float FinalHp = 0.35f, FinalSec = 30f, FinalArmor = 0.5f;
    internal static float GripWall = 110f, GripLift = 60f; // 動く棟・突き上がる街区に当たった傷
    internal static float Left => On ? MathF.Max(0f, (float)(_endsAt - FlightWire.Mono())) : 0f;
    internal static int Stage
    {
        get
        {
            if (Final) return 2;
            float f = Battle.MonsterMax > 0f ? MonsterHp / Battle.MonsterMax : 1f;
            return f > 0.66f ? 0 : (f > 0.33f ? 1 : 2);
        }
    }

    // 相手の船の値 (本物の船と同じ速さ・曲がり)
    private const float Cruise = 42f, Boost = 88f, TurnRate = 80f, SpeedResp = 2.6f;
    private const float VolleySec = 1f / 7.5f, VolleyDmg = 7.6f; // 実測: 斉射は毎秒 7.5 回・間近の連射は毎秒約 57
    private const float ChargeDmg = 48f, ChargeAfter = 1.45f;    // 撃たずにいると溜まる (chargeDelay + chargeTime)
    private const float FireCone = 0.951f;                       // 機首と化物の向きの差 18 度以内で撃つ (体は 600 離れても半分の角度が約 29 度ある)
    private const float OrbitR = 760f, FireDist = 820f;

    private enum Phase { Orbit, Run, Break }
    private static Phase _phase;
    private static Vector3 _p, _f, _push; // 位置・機首の向き・技で押される速さ
    private static float _speed, _boost, _phaseT, _orbitSide, _breakAt, _alt;
    private static double _endsAt, _startAt, _volleyAt, _lastFireAt, _pullUntil, _stunUntil, _evadeUntil, _flinchAt, _endShownAt = -1;
    private static Vector3 _evadeDir;
    private static int _beamSeen, _riteSeen, _riteHit, _bloomSeen;
    private static bool _beamDodge, _riteDodge, _bloomDodge;
    private static double _bloomReactAt;
    private static System.Random _rnd = new();
    private static TaskNotice _readout;
    private static Lifespan _readoutLife;
    private static int _shownSec = -1, _shownHull = -1, _shownMonster = -1;

    // 測る物 (stat)
    private static float _dBeam, _dBite, _dRite, _dBloom, _dBody, _dMouth, _dEye, _fireT, _distSum, _distN;
    private static int _nBeam, _nBite, _nRite, _nBloom, _nFlinch, _beams, _bites, _blooms, _grips;
    private static readonly float[] _phT = new float[3];
    private static float _tEvade, _tHeld, _tUp;
    internal static string LastResult = "-";
    private static int _savedStage, _savedModel, _savedTeam;
    private static float _savedArena, _savedBoltLife;

    internal static string Stat()
    {
        float el = On ? (float)(FlightWire.Mono() - _startAt) : 0f;
        return $"struck={FlightSound.Strucks} on={(On ? 1 : 0)} pilot={(Pilot ? 1 : 0)}{(Pilot ? $" pauto={(PilotAuto ? 1 : 0)} mskill={MonsterSkill:0.00} dodges={_dodges} slips={_slips}" : "")} t={el:0.0} left={Left:0.0} hull={HullHp:0} monster={MonsterHp:0} stage={Stage} phase={_phase} dist={Dist():0} skill={Skill:0.00} last={LastResult} auto[beams={_beams} bites={_bites} blooms={_blooms} grips={_grips}] " +
               $"dealt[beam={_dBeam:0}/{_nBeam} bite={_dBite:0}/{_nBite} grip={_dGrip:0}/{_gripHits} rite={_dRite:0}/{_nRite} bloom={_dBloom:0}/{_nBloom} lunge={_dLunge:0}/{_nLunge}] taken[body={_dBody:0} mouth={_dMouth:0} eye={_dEye:0} flinch={_nFlinch}] fire={(el > 0 ? _fireT / el : 0):0.00} ph[orbit={_phT[0]:0} run={_phT[1]:0} break={_phT[2]:0} evade={_tEvade:0} held={_tHeld:0} pullup={_tUp:0}] avgDist={(_distN > 0 ? _distSum / _distN : 0):0}";
    }

    private static float Dist()
    {
        var m = MonsterPos;
        float dx = _p.x - m.x, dy = _p.y - m.y, dz = _p.z - m.z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    // 始める (既に 3D の中なら出てから入り直す)。断る時は理由を返す
    internal static string Start(bool pilot = false)
    {
        if (Battle.Active) return "battle active";
        if (On) { bool lesson = Lesson; Stop(); Lesson = lesson; }
        HullHp = Battle.HullMax;
        MonsterHp = Battle.MonsterMax;
        // 前の 3D を先に出る (出る時に練習戦の印が下りるので、印はその後に立てる)
        if (Arena.Active) Arena.Exit();
        // 巣へ入る時に書き換わる値を控える (出る時に戻す)
        _savedStage = Arena.Stage; _savedModel = Arena.LocalModel; _savedTeam = Arena.LocalTeam;
        _savedArena = FlightParams.Get("arena"); _savedBoltLife = FlightParams.Get("boltLife");
        On = true; // 入る時に耐久の上限 (Arena.MaxHp) が本番の値になる
        Pilot = pilot;
        string r = Battle.DebugNest(pilot ? 0 : 1, false);
        if (!r.StartsWith("ok")) { On = false; Pilot = false; return r; }
        Monster.Reset();
        Rites.Reset();
        Bloom.Reset();
        Final = false;
        CityGrip.Reset();
        Lunge.Reset();
        MonsterPos = Battle.NestPos;
        _lungeSeen = 0; _lungeRollAt = 0; _lungeDodge = false; _nLunge = 0; _dLunge = 0f;
        _gripSeen = 0; _gripHitAt = -1e9; _gripHits = 0; _dGrip = 0f; _prevOk = false;
        _rnd = new System.Random(Environment.TickCount);
        _orbitSide = _rnd.Next(2) == 0 ? -1f : 1f;
        _p = new Vector3(0f, Battle.NestPos.y + 120f, -OrbitR - 200f);
        _f = new Vector3(0f, 0f, 1f);
        _push = default;
        _speed = Cruise; _boost = 1f; _alt = 120f;
        _phase = Phase.Orbit; _phaseT = 2.5f;
        double now = FlightWire.Mono();
        _startAt = now;
        _endsAt = now + (Duration > 0f ? Duration : Battle.DurationSec);
        _volleyAt = _lastFireAt = now;
        _pullUntil = _stunUntil = _evadeUntil = _flungUntil = 0; _flinchAt = -1e9;
        _endShownAt = -1;
        _beamSeen = _riteSeen = _riteHit = _bloomSeen = 0;
        _dBeam = _dBite = _dRite = _dBloom = _dBody = _dMouth = _dEye = _fireT = _distSum = _distN = 0f;
        _nBeam = _nBite = _nRite = _nBloom = _nFlinch = _beams = _bites = _blooms = _grips = 0;
        _phT[0] = _phT[1] = _phT[2] = _tEvade = _tHeld = _tUp = 0f;
        LastResult = "-";
        _mYaw = MathF.PI; _mPitch = 0f; _mYawV = 0f; // 化物は席の船の出る側 (南) を向いて始まる
        _autoAtkAt = now + (pilot ? 4.0 : 0.0);       // 船の練習戦: 飛び方に慣れる間は撃ってこない
        _dodgedBeam = 0; _dodges = 0; _slips = 0; _dodgePlan = -1;
        Slot = pilot ? Arena.RemoteSlot(BotPid, 1, 1, Battle.NestPos, LookRot(new Vector3(0f, 0f, -1f))) : Arena.RemoteSlot(BotPid, 0, 0, _p, Quaternion.identity);
        if (Slot < 0) { Stop(); return "no slot"; }
        if (pilot) Arena.RemoteHp(Slot, MonsterHp);
        else { Arena.RemoteHp(Slot, HullHp); Arena.SparLocalHp(MonsterHp); }
        Plugin.Logger.LogInfo($"spar: start pilot={(pilot ? 1 : 0)} skill={Skill:0.00} monster={MonsterSkill:0.00} sec={_endsAt - now:0}");
        return null;
    }

    internal static void Stop()
    {
        if (!On) return;
        if (Arena.Active) Arena.Exit(); else OnArenaExit();
    }

    // 3D を出た (Esc・会議・自分で止めた): 手元を片付ける
    internal static void OnArenaExit()
    {
        if (!On) return;
        On = false;
        Lesson = false;
        Pilot = false;
        FlightInput.ForcedT = 0f; // 自動で入れていた入力を、次に入る 3D へ持ち越さない
        Slot = -1;
        _readoutLife?.Release();
        _readoutLife = null;
        _readout = null;
        _endShownAt = -1;
        Monster.Reset();
        Bloom.Reset();
        CityGrip.Reset();
        Lunge.Reset();
        Arena.ChaseBot = false;
        Final = false;
        Arena.Stage = _savedStage; Arena.LocalModel = _savedModel; Arena.LocalTeam = _savedTeam;
        FlightParams.Values[FlightParams.Find("arena")] = _savedArena;
        FlightParams.Values[FlightParams.Find("boltLife")] = _savedBoltLife;
    }

    // 毎フレーム (Arena.Tick のシムの前)。3D を出ていたら片付ける
    internal static void Tick(IntPtr world, float dt)
    {
        if (!On) return;
        double now = FlightWire.Mono();
        if (_endShownAt >= 0)
        {
            // 決着の後は少し眺めてから出る
            if (now - _endShownAt > 5.0) Stop();
            return;
        }
        if (Slot < 0 || !Arena.SlotIs(Slot, BotPid)) { Stop(); return; }
        TickReadout();
        if (Pilot) { TickPilot(world, now, dt); return; }
        {
            float* ms = stackalloc float[10];
            FlightNative.Get(world, Arena.LocalSlot, ms);
            Vector3 mp;
            mp.x = ms[0]; mp.y = ms[1]; mp.z = ms[2];
            MonsterPos = mp;
        }
        if (Auto) AutoMonster(world, now, out _);
        Fly(world, now, dt);
        Shoot(world, now, dt);
        TickRite(now);
        if (now >= _endsAt) End("timeout");
    }

    // ---- 相手の船 ----
    private static void Fly(IntPtr world, double now, float dt)
    {
        // 船の練習戦の自動操縦: 位置と向きは本物の船 (TickPilot が _p・_f・_speed へ読んである)。決めるのは向けたい向きと加速だけ
        var m = MonsterPos;
        float rx = _p.x - m.x, ry = _p.y - m.y, rz = _p.z - m.z;
        float dist = MathF.Sqrt(rx * rx + ry * ry + rz * rz);
        float h = MathF.Sqrt(rx * rx + rz * rz);
        float hx = h > 1e-3f ? rx / h : 0f, hz = h > 1e-3f ? rz / h : -1f; // 化物から船への水平の向き
        _distSum += dist; _distN += 1f;
        bool boost = false;
        Vector3 want;

        _phaseT -= dt;
        _phT[(int)_phase] += dt;
        switch (_phase)
        {
            case Phase.Orbit:
            {
                // 巣のまわりを回る (接線 + 半径を保つ向き)
                float tx = -hz * _orbitSide, tz = hx * _orbitSide;
                float pull = Math.Clamp((OrbitR - h) / 200f, -1f, 1f);
                want = Unit(tx + hx * pull, AltSteer(m.y + _alt), tz + hz * pull);
                if (_phaseT <= 0f)
                {
                    _phase = Phase.Run;
                    // 寄る深さ: 噛みつきの届く所 (中心から 450 ほど) の少し外で切り返す。腕前が低いと時々踏み込みすぎる
                    _breakAt = 465f + 90f * (float)_rnd.NextDouble() - (_rnd.NextDouble() > 0.35 + 0.6 * Skill ? 90f : 0f);
                    _alt = 40f + 200f * (float)_rnd.NextDouble();
                }
                break;
            }
            case Phase.Run:
            {
                // 化物の顔 (中心より少し上) へ機首を向けて寄る
                want = Unit(-rx, m.y + 30f - _p.y, -rz);
                if (dist < _breakAt || _phaseT < -14f)
                {
                    _phase = Phase.Break;
                    _phaseT = 0.9f + 0.7f * (float)_rnd.NextDouble();
                    _orbitSide = _rnd.Next(2) == 0 ? -1f : 1f;
                }
                break;
            }
            default:
            {
                // 横へ切って離れる (加速)
                float tx = -hz * _orbitSide, tz = hx * _orbitSide;
                want = Unit(tx * 0.8f + hx, AltSteer(m.y + _alt + 60f), tz * 0.8f + hz);
                boost = true;
                if (_phaseT <= 0f && h > 680f) { _phase = Phase.Orbit; _phaseT = 0.8f + 2f * (float)_rnd.NextDouble(); }
                break;
            }
        }

        // 柱の溜めが見えた: 柱の線から横へ逃げる (腕前で割合と反応の速さが変わる)
        if (Monster.Tongue > 0.02f && Monster.Tongue < 0.3f)
        {
            if (_beamSeen == 0)
            {
                _beamSeen = 1;
                _beamDodge = _rnd.NextDouble() < 0.3 + 0.65 * Skill;
                _evadeUntil = now + 0.25 + (1f - Skill) * 0.45; // 反応するまでの間
            }
            else if (_beamSeen == 1 && _beamDodge && now >= _evadeUntil)
            {
                _beamSeen = 2;
                _evadeUntil = now + 1.5;
                // 柱の線 (化物 → 自分) に垂直で、今の機首に近い向き
                var side = Cross(Unit(rx, ry, rz), new Vector3(0f, 1f, 0f));
                if (Dot(side, _f) < 0f) side = new Vector3(-side.x, -side.y, -side.z);
                // 化物から離れる向きも混ぜる (近くで横へ逃げて体の中を突っ切らない)
                _evadeDir = Unit(side.x + hx * 0.6f, 0.35f * (_rnd.Next(2) == 0 ? -1f : 1f), side.z + hz * 0.6f);
            }
        }
        else if (Monster.Tongue <= 0.02f) _beamSeen = 0;
        if (_beamSeen == 2 && now < _evadeUntil) { want = _evadeDir; boost = true; _tEvade += dt; }

        // 大技の予告: 狙われた所から離れる
        if (Rites.Kind != 0)
        {
            if (_riteSeen != Rites.Casts) { _riteSeen = Rites.Casts; _riteDodge = _rnd.NextDouble() < 0.25 + 0.6 * Skill; }
            if (_riteDodge && Rites.Elapsed < Rites.Earliest(Rites.Kind) + 0.5f)
            {
                var t = Rites.Target;
                float ax = _p.x - t.x, az = _p.z - t.z;
                // 狙いの真上にいる時は今の機首のまま抜ける
                if (ax * ax + az * az < 400f) { ax = _f.x; az = _f.z; }
                want = Unit(ax, 0.5f, az);
                boost = true;
            }
        }

        // 突進の線の上にいる: 線の近い縁へ横に抜ける (腕前で割合と反応の速さが変わる)
        if (Lunge.Drawing)
        {
            if (_lungeSeen != Lunge.Casts)
            {
                _lungeSeen = Lunge.Casts;
                _lungeDodge = _rnd.NextDouble() < 0.35 + 0.6 * Skill;
                _lungeReactAt = now + 0.25 + (1f - Skill) * 0.5;
            }
            if (_lungeDodge && now >= _lungeReactAt && Lunge.Threat(_p.x, _p.z, 130f, out float side))
            {
                float g = side >= 0f ? 1f : -1f;
                want = Unit(Lunge.SideX * g + hx * 0.2f, 0.15f, Lunge.SideZ * g + hz * 0.2f);
                boost = true;
                _tEvade += dt;
            }
        }

        // 花の弾幕: 花びらの来ない筋へ寄る・蕾や落ちる花から離れる (腕前で割合と反応の速さが変わる)
        if (Bloom.Any)
        {
            if (_bloomSeen != Bloom.Casts)
            {
                _bloomSeen = Bloom.Casts;
                _bloomDodge = _rnd.NextDouble() < 0.25 + 0.65 * Skill;
                _bloomReactAt = now + 0.3 + (1f - Skill) * 0.5;
            }
            if (_bloomDodge && now >= _bloomReactAt && Bloom.Avoid(_p.x, _p.y, _p.z, out float bx, out float by, out float bz))
            {
                // 今の進む向きも残す (横へ切りすぎて止まらない)
                want = Unit(bx + want.x * 0.35f, by + want.y * 0.35f, bz + want.z * 0.35f);
                boost = true;
                _tEvade += dt;
            }
        }

        // 街を掴む技: 光った街区・帯の上にいたら、棟の届かない高さへ上がる (腕前で割合と反応の速さが変わる)
        if (CityGrip.ThreatKind != 0)
        {
            if (_gripSeen != CityGrip.Casts)
            {
                _gripSeen = CityGrip.Casts;
                _gripDodge = _rnd.NextDouble() < 0.25 + 0.65 * Skill;
                _gripReactAt = now + 0.3 + (1f - Skill) * 0.5;
            }
            if (_gripDodge && now >= _gripReactAt && FlightCity.Unslide(_p.x, _p.z, out float gox, out float goz, out _))
            {
                int gbx = FlightCity.BandOf(gox, true), gbz = FlightCity.BandOf(goz, false);
                bool inIt = CityGrip.ThreatKind == 1 ? gbx == CityGrip.ThreatBx && gbz == CityGrip.ThreatBz : CityGrip.ThreatKind == 2 ? gbz == CityGrip.ThreatBz : gbx == CityGrip.ThreatBx;
                float safe = FlightCity.FloorY + (CityGrip.ThreatKind == 1 ? CityGrip.LiftHeight + 120f : 240f);
                if (inIt && _p.y < safe) { want = Unit(want.x * 0.5f, 1f, want.z * 0.5f); boost = true; _tEvade += dt; }
            }
        }

        // 前に棟があれば引き起こす
        {
            float* a = stackalloc float[3] { _p.x, _p.y, _p.z };
            float* b = stackalloc float[3] { _p.x + _f.x * 140f, _p.y + _f.y * 140f, _p.z + _f.z * 140f };
            int bld;
            if (FlightNative.Seg(world, a, b, 26f, &bld) >= 0f) { want = Unit(want.x * 0.4f, 1f, want.z * 0.4f); _tUp += dt; }
        }
        // 化物の体 (花びらの外) へは入らない
        if (dist < 400f && _phase != Phase.Break) { _phase = Phase.Break; _phaseT = 1.2f; }

        if (Pilot) { PilotSteer(world, want, boost, now); return; }
        bool stunned = now < _stunUntil;
        if (stunned || now < _pullUntil) _tHeld += dt;
        if (!stunned)
        {
            // 機首を want へ、曲がれる速さまで回す
            float c = Math.Clamp(Dot(_f, want), -1f, 1f);
            float ang = MathF.Acos(c), max = TurnRate * (boost ? 0.8f : 1f) * (MathF.PI / 180f) * dt;
            if (ang > 1e-4f)
            {
                float k = Math.Min(1f, max / ang);
                _f = Unit(_f.x + (want.x - _f.x) * k, _f.y + (want.y - _f.y) * k, _f.z + (want.z - _f.z) * k);
            }
        }
        if (boost && _boost > 0.05f) _boost = Math.Max(0f, _boost - 0.42f * dt);
        else { boost = false; _boost = Math.Min(1f, _boost + 0.3f * dt); }
        _speed += ((boost ? Boost : Cruise) - _speed) * Math.Min(1f, SpeedResp * dt);

        // 柱に捕まっている間は口へ引かれる・噛まれた後は弾かれる
        if (now < _pullUntil)
        {
            var mouth = MouthPoint(world);
            float px = mouth.x - _p.x, py = mouth.y - _p.y, pz = mouth.z - _p.z;
            float pd = MathF.Sqrt(px * px + py * py + pz * pz);
            float sc = Arena.DrawScale(1);
            if (pd < 45f * sc) _pullUntil = 0;
            else { float k = Monster.PullSpeed * sc / pd; _push = new Vector3(px * k, py * k, pz * k); }
        }
        else
        {
            float d = Math.Max(0f, 1f - (now < _flungUntil ? FlightParams.Get("ramDrag") : 2.2f) * dt);
            _push = new Vector3(_push.x * d, _push.y * d, _push.z * d);
        }
        // 化物の体 (見えている花びらと幹) に触れたら、触れた所から押し返す (本物の船は C++ が同じ形で当てる)
        {
            float* c = stackalloc float[3] { _p.x, _p.y, _p.z };
            float* n = stackalloc float[3];
            float deep = FlightNative.BodyNear(world, Arena.LocalSlot, c, 22f, n);
            if (deep > 0f)
            {
                float step = Math.Min(deep, 600f * dt);
                _p = new Vector3(_p.x + n[0] * step, _p.y + n[1] * step, _p.z + n[2] * step);
                var mv = Lunge.Vel;
                float k = Cruise + Math.Max(0f, -(_f.x * n[0] + _f.y * n[1] + _f.z * n[2]) * _speed);
                if (now >= _flungUntil) _push = new Vector3(mv.x + n[0] * k, mv.y + n[1] * k, mv.z + n[2] * k);
                _pullUntil = 0;
            }
        }
        _p = new Vector3(_p.x + (_f.x * _speed + _push.x) * dt, _p.y + (_f.y * _speed + _push.y) * dt, _p.z + (_f.z * _speed + _push.z) * dt);
        float floor = FlightCity.FloorY + 20f;
        if (_p.y < floor) _p.y = floor;
        if (CityGrip.Open) GripHit(world, now);

        if (Trace && (int)(now * 2) != (int)((now - dt) * 2)) Plugin.Logger.LogInfo($"spar-trace {_phase} pt={_phaseT:0.0} h={h:0} d={dist:0} y={_p.y:0} sp={_speed:0} f=({_f.x:0.00},{_f.y:0.00},{_f.z:0.00}) want=({want.x:0.00},{want.y:0.00},{want.z:0.00}) brk={_breakAt:0} push={MathF.Sqrt(_push.x*_push.x+_push.y*_push.y+_push.z*_push.z):0}");
        var vel = new Vector3(_f.x * _speed + _push.x, _f.y * _speed + _push.y, _f.z * _speed + _push.z);
        Arena.RemoteSnap(Slot, now, _p, vel, LookRot(_f));
    }

    // 高さを保つ向きの上下の成分
    private static float AltSteer(float y) => Math.Clamp((y - _p.y) / 150f, -0.6f, 0.6f);

    private static void Shoot(IntPtr world, double now, float dt)
    {
        if (now < _stunUntil || now < _pullUntil) return;
        var m = MonsterPos;
        float rx = m.x - _p.x, ry = m.y + 30f - _p.y, rz = m.z - _p.z;
        float dist = MathF.Sqrt(rx * rx + ry * ry + rz * rz);
        if (dist < 1f || dist > FireDist) return;
        if ((_f.x * rx + _f.y * ry + _f.z * rz) / dist < FireCone) return;
        _fireT += dt;
        if (now < _volleyAt) return;
        bool big = now - _lastFireAt >= ChargeAfter;
        _volleyAt = now + VolleySec;
        _lastFireAt = now;
        Arena.RemoteFire(Slot, big);
        // 間に棟があれば届かない
        float* a = stackalloc float[3] { _p.x, _p.y, _p.z };
        float* b = stackalloc float[3] { m.x, m.y + 30f, m.z };
        int bld;
        float hit = FlightNative.Seg(world, a, b, 2f, &bld);
        if (hit >= 0f && hit * dist < dist - 420f) return;
        float dmg = (big ? ChargeDmg : VolleyDmg) * Lunge.DamageMul(dist);
        // 化物の正面 (顔の見える側) にいる時だけ弱点に当たりうる
        float* s = stackalloc float[10];
        FlightNative.Get(world, Arena.LocalSlot, s);
        float qx = s[6], qy = s[7], qz = s[8], qw = s[9];
        float fx = 2f * (qx * qz + qw * qy), fz = 1f - 2f * (qx * qx + qy * qy);
        float fl = MathF.Sqrt(fx * fx + fz * fz), hl = MathF.Sqrt(rx * rx + rz * rz);
        bool front = fl > 1e-4f && hl > 1e-3f && (fx * -rx + fz * -rz) / (fl * hl) > 0.5f;
        // 最終形態: 口を閉じている間は花が固く閉じていて、傷が通りにくい (街を大きく動かして口が開いた時が攻め時)
        if (Final && Monster.Jaw < 0.5f) dmg *= FinalArmor;
        if (front && Monster.Jaw >= 0.5f && _rnd.NextDouble() < 0.35 + 0.45 * Skill) { dmg *= Battle.MouthMul; _dMouth += dmg; }
        else if (front && Monster.Jaw < FlightWire.JawShutMax && _rnd.NextDouble() < 0.1 + 0.3 * Skill)
        {
            dmg *= Battle.EyeMul; _dEye += dmg;
            if (now - _flinchAt >= 1.5) { _flinchAt = now; _nFlinch++; Monster.Flinch(); }
        }
        else _dBody += dmg;
        MonsterHp = Math.Max(0f, MonsterHp - dmg);
        if (MonsterHp <= 0f && !Final && !Lesson) { EnterFinal(now); return; }
        if (MonsterHp <= 0f) End("monster down"); else ShowMonsterHp();
    }

    // 動く街との当たり (粗い): 船を「元の街の座標」へ戻して見る。
    //   突き上がった街区の地面より下にいる = 下から突き上げられた。
    //   街区が動いた分だけ元の街の中を動いたことになるので、その線の上に棟があれば、動く棟に当たった
    private static int _gripSeen, _gripHits;
    private static bool _gripDodge, _prevOk;
    private static double _gripReactAt, _gripHitAt;
    private static float _dGrip;
    private static Vector3 _prevOrig, _prevP;
    private static void GripHit(IntPtr world, double now)
    {
        bool ok = FlightCity.Unslide(_p.x, _p.z, out float ox, out float oz, out float lift);
        var orig = new Vector3(ox, _p.y - lift, oz);
        if (ok && _prevOk && now - _gripHitAt >= 1.2)
        {
            // 街区そのものが動いた分 = 元の座標での動き − 船が自分で動いた分
            float mx = (orig.x - _prevOrig.x) - (_p.x - _prevP.x), my = (orig.y - _prevOrig.y) - (_p.y - _prevP.y), mz = (orig.z - _prevOrig.z) - (_p.z - _prevP.z);
            bool moved = mx * mx + my * my + mz * mz > 1e-4f && mx * mx + mz * mz < 400f * 400f;
            if (lift > 1f && orig.y < FlightCity.FloorY + 20f)
            {
                // 突き上がる地面: 上へ弾かれる
                _gripHitAt = now; _gripHits++; _dGrip += GripLift;
                _p.y = FlightCity.FloorY + lift + 30f;
                _push = new Vector3(_push.x, 140f, _push.z);
                Monster.HitConfirm(0.8f);
                Hurt(GripLift, 1.0f, false, 2);
            }
            else if (moved)
            {
                float* a = stackalloc float[3] { _prevOrig.x + (_p.x - _prevP.x), _prevOrig.y + (_p.y - _prevP.y), _prevOrig.z + (_p.z - _prevP.z) };
                float* b = stackalloc float[3] { orig.x, orig.y, orig.z };
                int bld;
                if (FlightNative.Seg(world, a, b, 24f, &bld) >= 0f)
                {
                    // 動く棟: 棟の動く向きへ押され、上へ逃がす
                    _gripHitAt = now; _gripHits++; _dGrip += GripWall;
                    float ml = MathF.Sqrt(mx * mx + mz * mz);
                    float k = ml > 1e-3f ? 120f / ml : 0f;
                    _push = new Vector3(-mx * k, 90f, -mz * k);
                    _stunUntil = now + 0.5;
                    Monster.HitConfirm(1f);
                    Hurt(GripWall, 1.2f, false, 2);
                }
            }
        }
        _prevOk = ok; _prevOrig = orig; _prevP = _p;
    }

    // 化物 (自分) の技が当たった (Battle.SendStrike から)。0 = 光の柱・1 = 噛みつき
    internal static void Strike(int kind)
    {
        if (!On || _endShownAt >= 0 || Slot < 0) return;
        double now = FlightWire.Mono();
        // 船の練習戦の試し: 柱が届いた瞬間に横転していれば、すり抜ける (その柱はもう当たらない)。
        // 「かわす」のボタンが化物の一番の攻め手に効くようにする。早すぎる横転は待ち (dodgeCool) の間に柱を受ける
        if (Pilot && kind == 0 && SlipBeam && Arena.LocalDodging)
        {
            _slips++;
            FlightSound.Whiz(_p.x, _p.y, _p.z, 1f, true);
            return;
        }
        int st = Stage;
        float dmg = kind == 0 ? Monster.TongueDmgAt(st) : Monster.BiteDmgAt(st);
        if (kind == 0) { _dBeam += dmg; _nBeam++; if (Pilot) Monster.Grabbed(); else _pullUntil = now + Monster.PullSec; }
        else { _dBite += dmg; _nBite++; if (Pilot) Monster.Released(); else Knock(now, 150f); }
        Monster.HitConfirm(kind == 1 ? 1f : 0.6f);
        Hurt(dmg, kind == 1 ? 1.2f : 0.4f, kind == 1, kind == 1 ? 1 : 0);
    }

    private static int _lungeSeen, _nLunge;
    private static bool _lungeDodge;
    private static double _lungeReactAt, _lungeRollAt;
    private static float _dLunge;
    private static double _flungUntil; // 突進にはね飛ばされている間 (勢いがゆっくり減る)

    // 突進の口が船に届いた (Lunge.Touch から)。横転でかわしていれば偽
    internal static bool LungeHit(float dmg)
    {
        if (!On || _endShownAt >= 0 || Slot < 0) return false;
        if (Pilot && Arena.LocalDodging)
        {
            _slips++;
            FlightSound.Whiz(_p.x, _p.y, _p.z, 1f, true);
            return false;
        }
        _dLunge += dmg; _nLunge++;
        if (Pilot) Monster.Released();
        else
        {
            double now = FlightWire.Mono();
            Knock(now, 0f);
            if (Lunge.ThrowDir(_p.x, _p.y, _p.z, out float tx, out float ty, out float tz))
            {
                float v = FlightParams.Get("ramLaunch") * 1.3f;
                _push = new Vector3(tx * v, ty * v, tz * v);
                _flungUntil = now + FlightParams.Get("ramTime");
                _stunUntil = _flungUntil;
            }
        }
        Monster.HitConfirm(1f);
        Hurt(dmg, 1.3f, true, 2, true);
        return true;
    }

    internal static void EnterFinal(double now)
    {
        if (!On || Final || _endShownAt >= 0) return;
        Final = true;
        MonsterHp = FinalHp * Battle.MonsterMax;
        _endsAt += FinalSec;
        ShowMonsterHp();
        CityGrip.Begin();
        PortKit.Notice(new Text("Spar.Final"));
        Plugin.Logger.LogInfo($"spar: final t={now - _startAt:0.0} left={_endsAt - now:0}");
    }

    // 確かめ用: 化物の耐久を割合で決める (段を変える)
    internal static void DebugMonsterHp(float frac)
    {
        if (!On || _endShownAt >= 0) return;
        MonsterHp = Math.Clamp(frac, 0.02f, 1f) * Battle.MonsterMax;
        ShowMonsterHp();
    }

    // 相手の船の位置と速さ (花の弾幕の狙いと当たり)。船の練習戦では自分の船 (TickPilot が毎フレーム読んだ値)
    internal static bool BotState(out float x, out float y, out float z, out float vx, out float vy, out float vz)
    {
        x = _p.x; y = _p.y; z = _p.z;
        vx = _f.x * _speed; vy = _f.y * _speed; vz = _f.z * _speed;
        return On && Slot >= 0 && _endShownAt < 0;
    }

    // 花の弾幕が相手の船に当たった (Bloom.Tick から)。軽い傷で、弾かれも引かれもしない
    internal static void BloomHit(int kind, float dmg)
    {
        if (!On || _endShownAt >= 0 || Slot < 0) return;
        _dBloom += dmg; _nBloom++;
        Monster.HitConfirm(0.35f);
        Rites.Feed(0.6f);
        Hurt(dmg, 0.3f, false, 3);
    }

    private static void TickRite(double now)
    {
        if (Rites.Kind == 0 || _riteHit == Rites.Casts || now < _stunUntil - 10) return;
        if (!Rites.TouchesAt(_p, Rites.Elapsed)) return;
        _riteHit = Rites.Casts;
        float dmg = Rites.Dmg(Rites.Kind);
        _dRite += dmg; _nRite++;
        bool grab = Rites.Kind == Rites.Encoffin;
        if (Pilot) { if (grab) Monster.Grabbed(); }
        else if (grab) _pullUntil = now + Monster.PullSec;
        else Knock(now, 120f);
        Monster.HitConfirm(0.8f);
        Hurt(dmg, 0.9f, !grab, 2);
    }

    private static void Knock(double now, float speed)
    {
        var m = MonsterPos;
        var away = Unit(_p.x - m.x, _p.y - m.y + 40f, _p.z - m.z);
        _push = new Vector3(away.x * speed, away.y * speed, away.z * speed);
        _pullUntil = 0;
        _stunUntil = now + 0.6;
        if (_phase != Phase.Break) { _phase = Phase.Break; _phaseT = 1.2f; }
    }

    // push = 船の練習戦で、自分の船を化物から離れる向きへ本当に押し出す (噛みつき・大技)
    private static void Hurt(float dmg, float power, bool push, int kind, bool ram = false)
    {
        if (Pilot)
        {
            HullHp = Math.Max(0f, Arena.LocalHp - dmg);
            Arena.SparStruck(Slot, power, push, kind, ram);
            if (HullHp > 0f) Arena.SparLocalHp(HullHp);
            else End("hull destroyed");
            return;
        }
        HullHp = Math.Max(0f, HullHp - dmg);
        Arena.SparImpact(Slot, power, kind, ram);
        Arena.RemoteHp(Slot, HullHp);
        if (HullHp <= 0f) End("hull destroyed");
    }

    // 化物の耐久を見た目へ (化物の練習戦 = 自分・船の練習戦 = 相手の枠)。0 で沈む
    private static void ShowMonsterHp()
    {
        if (Pilot) Arena.RemoteHp(Slot, MonsterHp); else Arena.SparLocalHp(MonsterHp);
    }

    private static void End(string why)
    {
        if (_endShownAt >= 0) return;
        _endShownAt = FlightWire.Mono();
        if (Pilot) Lunge.Halt();
        LastResult = $"{why} t={_endShownAt - _startAt:0.0} hull={HullHp:0} monster={MonsterHp:0}";
        Plugin.Logger.LogInfo($"spar: end {LastResult} | {Stat()}");
        // 化物は倒れず、本番と同じ退く映像へ続く (3D を出るので練習戦もここで片付く)
        if (why == "monster down" && !Lesson && RetreatFilm.Practice()) return;
        PortKit.Notice(new Text(why == "monster down" ? "Spar.Lost" : why == "timeout" ? "Spar.WonTime" : Pilot ? "Spar.PilotHull" : "Spar.WonHull"));
        if (why == "monster down") { MonsterHp = 0f; ShowMonsterHp(); }
        else if (Pilot && why == "hull destroyed") Arena.SparLocalHp(0f);
    }

    private static void TickReadout()
    {
        if (!Vanilla.Hud) return;
        if (_readout == null)
        {
            _readoutLife = RoleState.Match.Child();
            _readout = new TaskNotice(_readoutLife, new Color(1f, 0.3f, 0.25f));
            _shownSec = -1;
        }
        int sec = Mathf.CeilToInt(Left);
        int hull = Mathf.CeilToInt(HullHp / Battle.HullMax * 100f), monster = Mathf.CeilToInt(MonsterHp / Battle.MonsterMax * 100f);
        if (sec == _shownSec && hull == _shownHull && monster == _shownMonster) { _readout.Keep(!Arena.Active); return; }
        _shownSec = sec; _shownHull = hull; _shownMonster = monster;
        float span = Duration > 0f ? Duration : Battle.DurationSec;
        // 練習戦は 3D の中だけなので、2D のタスク一覧の行は出さない (3D の画面 FlightHud が出す)
        _readout.Set(!Arena.Active, new Text("Battle.Readout").With("sec", sec).With("hull", hull).With("monster", monster));
    }

    // ---- 確かめ用: 化物も自動で動かす (同じ相手に同じ打ち方を当てて、値を変えた前後を比べる) ----
    private static double _autoAtkAt;
    private static float _autoLead = 0.9f; // 狙いの先読みの秒 (技ごとに振り直す = 人の狙いのばらつき)
    // i = 決めた向きの入力 (化物の練習戦では FlightInput へも置く・船の練習戦では呼んだ側が相手の化物へ入れる)
    private static void AutoMonster(IntPtr world, double now, out FlightNative.Input i)
    {
        i = default;
        float* s = stackalloc float[10];
        float fx, fz;
        if (Pilot)
        {
            // 相手の化物の向きは手元で持っている (枠の向きは見た目の遅れが乗る)
            var np = MonsterPos;
            s[0] = np.x; s[1] = np.y; s[2] = np.z;
            fx = MathF.Sin(_mYaw); fz = MathF.Cos(_mYaw);
        }
        else
        {
            FlightNative.Get(world, Arena.LocalSlot, s);
            float qx = s[6], qy = s[7], qz = s[8], qw = s[9];
            // 化物の前 (水平)
            fx = 2f * (qx * qz + qw * qy); fz = 1f - 2f * (qx * qx + qy * qy);
            float fl = MathF.Sqrt(fx * fx + fz * fz);
            if (fl < 1e-4f) return;
            fx /= fl; fz /= fl;
        }
        // 相手の少し先 (柱の溜めの間に進む分) を狙う
        float lead = _autoLead;
        float tx = _p.x + _f.x * _speed * lead - s[0], ty = _p.y + _f.y * _speed * lead - s[1], tz = _p.z + _f.z * _speed * lead - s[2];
        float th = MathF.Sqrt(tx * tx + tz * tz), td = MathF.Sqrt(th * th + ty * ty);
        if (th < 1e-3f) return;
        float cross = fx * tz - fz * tx, dot = (fx * tx + fz * tz) / th; // 右が正の向きは実機で合わせる
        float yawErr = MathF.Atan2(-cross, dot * th) * (180f / MathF.PI);
        float pitch = MathF.Atan2(ty, th) * (180f / MathF.PI);
        i = new FlightNative.Input
        {
            Yaw = Math.Clamp(yawErr / 12f, -1f, 1f),
            Pitch = pitch >= 0f ? Math.Clamp(pitch / FlightParams.Get("anchorPitchMax"), 0f, 1f) : Math.Clamp(pitch / FlightParams.Get("anchorPitchDown"), -1f, 0f),
        };
        if (!Pilot)
        {
            FlightInput.Forced = i;
            FlightInput.ForcedT = 0.2f;
        }
        if (AimOnly || now < _autoAtkAt) return;
        double before = _autoAtkAt;
        AutoAttack(now, td, yawErr);
        // 船の練習戦: 腕前が低い化物ほど技の間が空く
        if (Pilot && _autoAtkAt != before) _autoAtkAt += (1f - MonsterSkill) * 2.0;
    }

    private static void AutoAttack(double now, float td, float yawErr)
    {
        if (Final)
        {
            // 最終形態: 船の 1.4 秒先の街を動かす (帯と突き上げを半々)
            float lx = _p.x + _f.x * _speed * 1.4f, lz = _p.z + _f.z * _speed * 1.4f;
            float amt = (_rnd.Next(2) == 0 ? -1f : 1f) * (_rnd.Next(2) == 0 ? 400f : 800f);
            if (CityGrip.AutoCast(lx, lz, _f.x, _f.z, _rnd.Next(2) == 0, amt)) { _grips++; _autoAtkAt = now + 1.0; }
            return;
        }
        bool aimed = MathF.Abs(yawErr) < 7f;
        if (Rites.Gauge >= 1f && !Rites.Casting) { Rites.Press = true; _autoAtkAt = now + 1.0; return; }
        if (!aimed || Lunge.Busy) return;
        // 船が噛めないほど遠い: 半分は突進で詰める
        if (AutoLunge && Lunge.Ready && now >= _lungeRollAt && td > 640f && Monster.Tongue <= 0f)
        {
            _lungeRollAt = now + 3.0; // 外れたら少し間を空けて選び直す (毎フレーム引くとほぼ必ず出る)
            if (_rnd.Next(2) == 0) goto attack;
            float hold = Lunge.HoldFor(td - 380f);
            Lunge.Press(hold);
            _autoAtkAt = now + hold + 0.6;
            return;
        }
        attack:
        // 噛める所にいれば噛む・柱の届く所なら柱
        if (td < Monster.StrikeRange(1)) { Monster.PressAttack(0.15f); _bites++; _autoAtkAt = now + 1.2; }
        else if (AutoBloom && Bloom.Cool >= 1f && Monster.BeamCool < 1f) { Monster.PressAttack(0.15f); _blooms++; _autoAtkAt = now + 1.0; }
        else if (td < Monster.AimRange + 60f) { Monster.PressAttack(0.6f); _beams++; _autoAtkAt = now + 2.5; }
        else return;
        // 船の練習戦: 腕前が高い化物ほど、船の速さに合った先読み (0.9 秒前後) に寄る
        _autoLead = Pilot ? 0.9f + (1f - MonsterSkill) * (float)(_rnd.NextDouble() * 2.0 - 1.0) * 1.1f : 0.2f + 1.3f * (float)_rnd.NextDouble();
    }

    // ---- 船の練習戦 ----
    private static float _mYaw, _mPitch, _mYawV; // 相手の化物の向き (ラジアン・左右は z から x へ回る向きが正)・左右の回る速さ (度/秒)
    private static double _flinchPilotAt = -1e9;
    private static int _dodgedBeam, _dodges, _slips;
    internal static bool SlipBeam = true; // 船の練習戦: 横転で柱をすり抜けられる
    internal static bool HumanDodge = true; // 自動の船の横転に人の手のずれを入れる (切ると毎回ちょうどの時に押す)
    private static int _dodgePlan = -1;
    private static bool _dodgePanic;
    private static double _dodgeLate, _dodgeDue;

    private static void TickPilot(IntPtr world, double now, float dt)
    {
        // 自分の船の今 (花の弾幕の狙い・大技の当たり・化物の狙い・自動操縦が使う)
        float* s = stackalloc float[10];
        FlightNative.Get(world, Arena.LocalSlot, s);
        _p = new Vector3(s[0], s[1], s[2]);
        float sp = MathF.Sqrt(s[3] * s[3] + s[4] * s[4] + s[5] * s[5]);
        _speed = sp;
        _f = sp > 1e-3f ? new Vector3(s[3] / sp, s[4] / sp, s[5] / sp) : new Vector3(0f, 0f, 1f);
        // ビルや動く街にぶつけた傷は船のシムが減らしている
        HullHp = Math.Max(0f, Arena.LocalHp);
        _distSum += Dist(); _distN += 1f;

        // 相手の化物: 狙いを決め、化物の人の手元と同じ処理で技を進め、向きを回す
        AutoMonster(world, now, out var mi);
        float up = FlightParams.Get("anchorPitchMax"), down = FlightParams.Get("anchorPitchDown");
        float pitchDeg = _mPitch * (180f / MathF.PI);
        float target = mi.Pitch >= 0f ? mi.Pitch * up : mi.Pitch * down;
        float pitchRate = MathF.Max(FlightParams.Get("anchorPitch"), 1f);
        mi.Pitch = Math.Clamp((target - pitchDeg) * FlightParams.Get("anchorAimResp") / pitchRate, -1f, 1f);
        Monster.TickLocal(world, Slot, 1, ref mi, dt);
        if (Lunge.Moving)
        {
            var mv = Lunge.Vel;
            var mp = MonsterPos;
            mp.x += mv.x * dt; mp.z += mv.z * dt;
            MonsterPos = mp;
        }
        float wantV = Math.Clamp(mi.Yaw, -1f, 1f) * FlightParams.Get("anchorTurn");
        float acc = FlightParams.Get("anchorAccel") * dt;
        _mYawV = acc <= 0f ? wantV : _mYawV + Math.Clamp(wantV - _mYawV, -acc, acc);
        _mYaw += _mYawV * (MathF.PI / 180f) * dt;
        pitchDeg = Math.Clamp(pitchDeg + Math.Clamp(mi.Pitch, -1f, 1f) * pitchRate * dt, -down, up);
        _mPitch = pitchDeg * (MathF.PI / 180f);
        float cp = MathF.Cos(_mPitch);
        Arena.RemoteSnap(Slot, now, MonsterPos, Lunge.Vel, LookRot(new Vector3(MathF.Sin(_mYaw) * cp, MathF.Sin(_mPitch), MathF.Cos(_mYaw) * cp)));
        Arena.RemoteMonster(Slot, Monster.Jaw, Monster.Tongue);

        if (PilotAuto) Fly(world, now, dt);
        TickRite(now);
        if (_endShownAt >= 0) return;
        if (HullHp <= 0f) End("hull destroyed");
        else if (now >= _endsAt) End("timeout");
    }

    // 自分の弾が相手の化物に当たった (Arena の当たりの出来事から)。倍率は本番のホストと同じ (距離・口・目・最終形態の固さ)
    internal static void PilotHit(float dmg, int sector)
    {
        if (!On || !Pilot || _endShownAt >= 0) return;
        double now = FlightWire.Mono();
        dmg *= Lunge.DamageMul(Dist());
        // 口は開いている時・目は閉じている時だけ (目は口の真ん中にあるので、開いている時に当たれば口)
        if (sector == 1 && Monster.Jaw < 0.5f) sector = 0;
        else if (sector == 2 && Monster.Jaw >= FlightWire.JawShutMax) sector = Monster.Jaw >= 0.5f ? 1 : 0;
        if (Final && Monster.Jaw < 0.5f) dmg *= FinalArmor;
        if (sector == 1) { dmg *= Battle.MouthMul; _dMouth += dmg; }
        else if (sector == 2)
        {
            dmg *= Battle.EyeMul; _dEye += dmg;
            if (now - _flinchPilotAt >= 1.5) { _flinchPilotAt = now; _nFlinch++; Monster.Flinch(); }
        }
        else _dBody += dmg;
        MonsterHp = Math.Max(0f, MonsterHp - dmg);
        if (MonsterHp <= 0f && !Final && !Lesson) { EnterFinal(now); return; }
        if (MonsterHp <= 0f) End("monster down"); else ShowMonsterHp();
    }

    // 自動操縦: 向けたい向き want (場面の向き) を、本物の船の操縦桿へ (右と上が正)
    private static void PilotSteer(IntPtr world, Vector3 want, bool boost, double now)
    {
        float* s = stackalloc float[10];
        FlightNative.Get(world, Arena.LocalSlot, s);
        // 場面の向きを船の中の向きへ (逆向きの四元数で回す)
        float qx = -s[6], qy = -s[7], qz = -s[8], qw = s[9];
        float tx = 2f * (qy * want.z - qz * want.y), ty = 2f * (qz * want.x - qx * want.z), tz = 2f * (qx * want.y - qy * want.x);
        float lx = want.x + qw * tx + (qy * tz - qz * ty), ly = want.y + qw * ty + (qz * tx - qx * tz), lz = want.z + qw * tz + (qx * ty - qy * tx);
        const float Full = 25f * MathF.PI / 180f; // この角度ずれていれば操縦桿を倒し切る
        float yaw = MathF.Atan2(lx, lz), pitch = MathF.Atan2(ly, MathF.Sqrt(lx * lx + lz * lz));
        var i = new FlightNative.Input
        {
            Yaw = Math.Clamp(yaw / Full, -1f, 1f),
            Pitch = Math.Clamp(pitch / Full, -1f, 1f),
            Boost = boost ? 1 : 0,
        };
        // 機首が化物の顔を向いていて届く間は撃つ
        var m = MonsterPos;
        float rx = m.x - _p.x, ry = m.y + 30f - _p.y, rz = m.z - _p.z;
        float dist = MathF.Sqrt(rx * rx + ry * ry + rz * rz);
        float fwx = 2f * (s[6] * s[8] + s[9] * s[7]), fwy = 2f * (s[7] * s[8] - s[9] * s[6]), fwz = 1f - 2f * (s[6] * s[6] + s[7] * s[7]);
        if (dist > 1f && dist < FireDist && (fwx * rx + fwy * ry + fwz * rz) / dist >= FireCone) { i.Fire = 1; _fireT += Time.deltaTime; }
        // 柱が伸び始めたら横転でかわす (溜めを見て逃げると決めていた時だけ・柱ごとに 1 回)
        if (_beamSeen == 2 && _dodgedBeam != _beams)
        {
            // 人の手のずれ: 柱が伸び始めてから押すまでの遅れは腕前が低いほど長くばらつき、慌てて溜めの間に押してしまうこともある
            if (_dodgePlan != _beams)
            {
                _dodgePlan = _beams;
                _dodgePanic = HumanDodge && _rnd.NextDouble() < (1f - Skill) * 0.35;
                _dodgeLate = HumanDodge ? _rnd.NextDouble() * (0.04 + 0.4 * (1f - Skill)) : 0.0;
                _dodgeDue = -1;
            }
            bool press = _dodgePanic;
            if (!press && Monster.Tongue >= 0.3f)
            {
                if (_dodgeDue < 0) _dodgeDue = now + _dodgeLate;
                press = now >= _dodgeDue;
            }
            if (press)
            {
                _dodgedBeam = _beams;
                _dodges++;
                i.Dodge = yaw >= 0f ? 1 : -1;
            }
        }
        FlightInput.Forced = i;
        FlightInput.ForcedT = 0.2f;
    }

    // 見えている口 (噛む点)
    private static Vector3 MouthPoint(IntPtr world)
    {
        float* g = stackalloc float[3];
        if (FlightNative.AbyssBite(world, Arena.LocalSlot, g) != 0) return new Vector3(g[0], g[1], g[2]);
        return MonsterPos;
    }

    private static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
    private static Vector3 Cross(Vector3 a, Vector3 b) => Unit(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
    private static Vector3 Unit(float x, float y, float z)
    {
        float l = MathF.Sqrt(x * x + y * y + z * z);
        Vector3 v;
        if (l < 1e-5f) { v.x = 0f; v.y = 0f; v.z = 1f; return v; }
        v.x = x / l; v.y = y / l; v.z = z / l;
        return v;
    }

    // 前 f を向く向き (上は場面の上)
    private static Quaternion LookRot(Vector3 f)
    {
        float yaw = MathF.Atan2(f.x, f.z), pitch = -MathF.Asin(Math.Clamp(f.y, -1f, 1f));
        float cy = MathF.Cos(yaw * 0.5f), sy = MathF.Sin(yaw * 0.5f), cp = MathF.Cos(pitch * 0.5f), sp = MathF.Sin(pitch * 0.5f);
        // yaw (y 軸) の後に pitch (x 軸)。欄へ直接書く (毎フレーム通るので Unity の作り方を呼ばない)
        Quaternion q;
        q.x = cy * sp; q.y = sy * cp; q.z = -sy * sp; q.w = cy * cp;
        return q;
    }
}
