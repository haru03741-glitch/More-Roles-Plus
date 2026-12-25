using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 戦いの始まり (エアシップ。ほかのマップは隠れず、逃げている所から始まる): スケルドは街のどこかの棟の裏に隠れていて、クルーは操縦席へ向かい、化物は目の光で街を照らして探す。
//   隠れている間 (Hidden): 照らされている間に動いた人は気配を漏らし、足を取られて赤い花びらが体に残る。1 人が段を進めるのは 1 回だけ。
//     船の噴射も決まった間隔で咳き込んで気配を漏らすので、誰も動かなくても、いつかは見つかる。
//     気配の段が進むほど、化物の人の画面で灯りの揺らぐ範囲が狭くなる。怪しい棟は崩せる (外れると少し動けない)。
//   見つかった (Chase): 船が飛び出して自動操縦で逃げる。化物は光の柱と噛みつきを当てる。誰かが席に着けば、その場から操縦を継ぐ。
//   戦いの途中で席が空いた時も、船はその場から自動操縦で逃げる (Chase)。攻撃する相手がいない時間を作らない。
//   先に席へ着いた: 着いてからの最初の命中が不意打ちになり、化物が長く怯む (段が残っているほど長い)。
// 隠れている間は戦いの残り時間も、空席の船の傷みも止まる。
// 決めるのはホスト (段・漏らした人の印・見つかったか)。全員が同じ写しを持つので、ホストが替わっても続く。
// 逃げる船は化物の人の端末が動かして配る (技の当たりがその端末で決まるため)。化物が抜ければ戦いごと終わる
internal static unsafe class Hide
{
    internal enum Step : byte { Off, Hidden, Chase }

    // 値 (確かめ用に hide set で替える)
    internal static bool Wanted = true;
    // 隠れるのは、戦いの前の映像が船の隠れる所で終わるマップ (エアシップ) だけ。ほかのマップの映像は逃げている所で終わるので、
    // 戦いも、自動操縦で逃げている所から始める。EveryMap = どのマップでも隠れる (確かめ用)
    internal static bool EveryMap;
    private const int AirshipMap = 4;
    internal static bool Hides => Wanted && (EveryMap || Rules.MapRules.MapId == AirshipMap);
    internal static float TotalSec = 35f;       // 誰も動かなくても見つかるまで
    internal static float SafeSec = 8f;         // 始まりから、見つからないと決めてある秒
    internal static float OpenSec = 3f, BlinkSec = 1.2f, WarnSec = 0.18f; // 見開いていられる秒・次までの秒・見開き切るまで
    internal static float CountMin = 1.6f, CountMax = 2.6f, FeintSec = 0.6f; // 見開く前にサイレンが巻き上がる秒 (毎回変わる)・途中でやめた後の秒
    internal static float MissSec = 4f, DustSec = 6f;   // 違う棟を崩した時に動けない秒・土煙でその方角を照らせない秒
    internal static float RootSec = 1.5f, StainSec = 20f; // 動いた人が足を取られる秒・花びらが体に残る秒
    internal static float AmbushIn = 5f, AmbushLong = 3f, AmbushShort = 1.5f, AmbushMul = 1.5f;
    internal static float ChaseFree = 12f;       // 見つかってから、空席の傷みが始まるまで (席を立った後は待たない)
    private const float CoughGap = 4f;          // 人が漏らしてから、船が咳き込むまでの最短
    private const float Slack = 0.4f;           // 照らされてから数え始めるまで (届くまでの遅れの分)
    private const float ConeCos = 0.94f;        // 光の扇の半分の角 (約 20 度)
    private const float BehindLine = 70f;       // 棟を崩した線が船からここまで外れていても見つかる
    private const float LitOpen = 0.9f;         // 目がここまで開いたら照らしている
    private const int BotPid = 201;             // 逃げる船の番号の印 (本物の PlayerId と重ならない値)

    // 隠れ場所 (場面の x・z・船の向き)。どれも化物から見て高い棟の裏で、前へ抜けられる
    private static readonly (float x, float z, float yaw)[] Spots =
    {
        (240f, -1013f, 90f), (750f, 490f, 0f), (790f, 90f, 180f), (610f, -330f, 90f), (-350f, -570f, 90f), (-850f, -430f, 0f), (-530f, 850f, 0f), (10f, 810f, 90f),
    };
    private const float SpotY = -276f;

    internal static Step Now { get; private set; }
    internal static bool On => Now != Step.Off;
    internal static bool Hidden => Now == Step.Hidden;
    internal static bool Chasing => Now == Step.Chase;
    internal static int Left { get; private set; }     // 気配の段の残り
    internal static int Steps { get; private set; }
    private static int _spot;
    private static uint _mask;                          // 段を進めた人 (PlayerId のビット)
    private static double _t0, _nextCough, _chaseAt;    // 手元の時計
    internal static int Movers => System.Numerics.BitOperations.PopCount(_mask);
    private static int _moversToTell, _tellGen;
    private static bool _again;                         // 戦いの途中で席が空いて逃げている (見つかって逃げ始めたのではない)
    internal static bool Again => Chasing && _again;
    private static bool _fromStart;                     // 隠れずに、戦いの始まりから逃げている
    private static int _lastSeat = -1;                  // 最後に席にいた人 (逃げる船は、その人の船のいた所から続ける)
    private static bool _hasStart;
    private static Vector3 _startP;
    private static Quaternion _startQ = Quaternion.identity;
    private static void KeepMovers() { _moversToTell = Movers; _tellGen = Terrain.GameClock.ShipGen; }

    // ---- 電文 ----
    private static readonly RemoteCall<(byte step, byte spot, byte left, byte steps, uint mask, ushort ago, byte amb)> StateCall = new("Hide.State", Route.HostToAll,
        (w, m) => { w.Write(m.step); w.Write(m.spot); w.Write(m.left); w.Write(m.steps); w.Write(m.mask); w.Write(m.ago); w.Write(m.amb); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadUInt32(), r.ReadUInt16(), r.ReadByte()), (_, m) => OnState(m));
    // 照らされている間に動いた本人 → ホスト
    private static readonly RemoteCall<byte> MovedCall = new("Hide.Moved", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, _) => HostMoved(s), perSecond: 3);
    // ホスト → 全員: この人の体に花びらが残る
    private static readonly RemoteCall<byte> StainCall = new("Hide.Stain", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnStain(v));
    // 化物の人 → ホスト: 船の隠れている棟を崩した
    private static readonly RemoteCall<byte> FoundCall = new("Hide.Found", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, _) => HostFound(s), perSecond: 2);
    // 化物の人 → 全員: 違う棟を崩した (その方角は土煙でしばらく照らせない)
    private static readonly RemoteCall<ushort> MissCall = new("Hide.Miss", Route.Anyone,
        (w, v) => w.Write(v), r => r.ReadUInt16(), (s, v) => { if (s && s.PlayerId == Battle.AbyssId) OnMiss(v); }, perSecond: 2);
    // 化物の人 → 全員: 見開く前の数えが始まった (ミリ秒・0 = 途中でやめた)
    private static readonly RemoteCall<ushort> CountCall = new("Hide.Count", Route.Anyone,
        (w, v) => w.Write(v), r => r.ReadUInt16(), (s, v) =>
        {
            if (!s || s.PlayerId != Battle.AbyssId || !Hidden) return;
            if (v == 0) HideShow.Cancel(); else HideShow.Count(Math.Min(v, (ushort)5000) / 1000f);
        }, perSecond: 6);
    // 化物の人 → 全員: 逃げる船の姿 (位置 ×10・向き・上下・傾き)
    private static readonly RemoteCall<(short x, short y, short z, ushort yaw, sbyte pitch, sbyte roll)> ShipCall = new("Hide.Ship", Route.Anyone,
        (w, m) => { w.Write((ushort)m.x); w.Write((ushort)m.y); w.Write((ushort)m.z); w.Write(m.yaw); w.Write(m.pitch); w.Write(m.roll); },
        r => (r.ReadInt16(), r.ReadInt16(), r.ReadInt16(), r.ReadUInt16(), r.ReadSByte(), r.ReadSByte()),
        (s, m) => { if (s && s.PlayerId == Battle.AbyssId) OnShip(m); }, perSecond: 14);
    // ホスト → 全員: 不意打ちが決まった (怯む秒 ×10)
    private static readonly RemoteCall<byte> AmbushCall = new("Hide.Ambush", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnAmbush(v));

    private static bool AmHost => AmongUsClient.Instance && AmongUsClient.Instance.AmHost;

    // ---- 始まりと終わり ----
    // 全員: 戦いが始まった。隠れ場所はホストの知らせで決まる (届くまでは隠れているとだけ扱う)
    internal static void OnBattleStart()
    {
        Clear();
        if (!Wanted) return;
        if (!Hides)
        {
            // 全員が自分の端末で同じ形から始める (知らせは要らない)
            Now = Step.Chase;
            _fromStart = true;
            Steps = Left = 3;
            _spot = 0;
            _t0 = FlightWire.Mono();
            _chaseAt = _t0 + Walk; // 船内へ上がるまでは、空席の傷みを始めない
            return;
        }
        Now = Step.Hidden;
        _placed = AmHost;
        Steps = Left = 3;
        _spot = 0;
        _t0 = FlightWire.Mono();
        _nextCough = double.MaxValue;
        if (!AmHost) return;
        var opts = GameOptionsManager.Instance?.CurrentGameOptions;
        int imps = opts != null ? opts.NumImpostors : 1;
        Steps = Left = 2 + Math.Clamp(imps, 1, 6);
        _spot = UnityEngine.Random.Range(0, Spots.Length);
        _nextCough = _t0 + Walk + TotalSec / Steps;
        SendState(0);
        HideShow.SetLeft(Steps, Left);
    }

    // 格納庫や乗船口から始まる時は、船内へ上がるまでの分だけ全部を後ろへずらす
    private static float Walk => Hangar.Used ? Hangar.WalkSec : 0f;

    internal static void Clear()
    {
        OnBattleEnd();
        _moversToTell = 0;
    }

    // 戦いが終わった (動いた人の数だけは、この後の会議まで持つ)
    internal static void OnBattleEnd()
    {
        bool was = On;
        if (Hidden) KeepMovers();
        Now = Step.Off;
        _mask = 0;
        _ambLevel = 0; _ambUntil = _ambEnd = 0;
        _seen = false; _seenSince = -1;
        _litSince = -1; _moved = false; _usedOpening = _paused = false;
        _missUntil = _missDustUntil = 0;
        _openUntil = _openNext = _countEnd = 0;
        HideShow.Clear();
        _jaw = 0f; _shown = -1f;
        _hasShip = _again = _hasStart = _fromStart = false;
        _lastSeat = -1;
        DropShip();
        ClearStains();
        ShowLight(0f, 0f, 1f, 0f);
        ShowHush(0);
        DropText();
        HideGuide.Clear();
        OnTower = false;
        DropArrow();
        if (was) MoveSpeed.Remove(RootKey);
    }

    private static void SendState(byte amb)
    {
        double now = FlightWire.Mono();
        var m = ((byte)Now, (byte)_spot, (byte)Left, (byte)Steps, _mask, (ushort)Math.Clamp((now - _t0) * 10.0, 0, 65535), amb);
        StateCall.Send(m);
    }

    private static void OnState((byte step, byte spot, byte left, byte steps, uint mask, ushort ago, byte amb) m)
    {
        if (!Battle.Active || m.step > (byte)Step.Chase || m.spot >= Spots.Length) return;
        var was = Now;
        int left0 = Left;
        uint mask0 = _mask;
        _placed = true;
        _spot = m.spot; Left = m.left; Steps = Math.Max(1, (int)m.steps); _mask = m.mask;
        _t0 = FlightWire.Mono() - m.ago / 10.0;
        Now = (Step)m.step;
        _leakMoved = _mask != mask0;
        Changed(was, left0, m.amb);
    }

    // 段が変わった後の手元の出来事 (ホストは決めた時・ほかの人は届いた時)
    private static void Changed(Step was, int left0, byte amb)
    {
        double now = FlightWire.Mono();
        if (was == Step.Hidden && Now == Step.Hidden && Left < left0) Leaked();
        if (Now == Step.Hidden) HideShow.SetLeft(Steps, Left);
        else if (was == Step.Hidden) HideShow.LeaveEye(Now == Step.Chase);
        if (was == Step.Hidden && Now != Step.Hidden)
        {
            Battle.StartClock();      // ここから残り時間が動く
            KeepMovers();
            ShowLight(0f, 0f, 1f, 0f);
            ShowHush(0);
        }
        if (was != Step.Chase && Now == Step.Chase)
        {
            _chaseAt = now;
            _hasShip = false;
            _again = was == Step.Off;
            if (_again && Battle.LocalIsAbyss) Arena.RemoteGone(Arena.SlotOf(_lastSeat)); // 降りた人の船と二重に見せない
            // 立ったり座ったりを繰り返されても、咆哮を鳴らし続けない
            if (!_again || now - _rageAt > 8.0) Hearing.Self("abyss_rage", Battle.LocalIsAbyss ? 0.8f : 0.5f);
            _rageAt = now;
            Hearing.Self("ship_lurch_creak", 0.8f);
        }
        if (was != Step.Off && Now == Step.Off)
        {
            // 不意打ちの権利は全員が持つ (この 5 秒の間にホストが替わっても消えない)
            if (amb > 0) { _ambLevel = amb; _ambUntil = now + AmbushIn; }
            if (amb > 0) PortKit.Notice(new Text(Battle.LocalIsAbyss ? "Hide.SeatedAbyss" : "Hide.SeatedCrew"));
            DropShip();
            DropText();
            HideGuide.Clear();        // ここから先は毎フレームの処理が呼ばれないので、出した物はここで片付ける
            DropArrow();
            OnTower = false;
            if (!_again) TimeRewind.Clear(); // 隠れていた所より前へは戻さない
            _again = _fromStart = false;
        }
    }

    // ---- ホスト ----
    // 0.1 秒ごと (Battle.HostTick から)
    internal static void HostTick(double now)
    {
        double gone = _tickAt > 0 ? Math.Clamp(now - _tickAt, 0.0, 1.0) : 0.0;
        _tickAt = now;
        // 席が空いているのに逃げ始めていない = 前のホストが席だけ配って抜けた
        if (!On) { if (Battle.SeatPid < 0) HostVacated(); return; }
        // 席が埋まっているのに隠れたまま = 前のホストが席だけ配って抜けた
        if (Battle.SeatPid >= 0) { HostSeated(); return; }
        if (!Hidden) return;
        // 会議の間は半分の速さで進む (話すほど隠れていられる時間が減る)。ただし最後の 1 段は、会議の間は船の咳では減らない (HostDrop)
        bool talk = MeetingHud.Instance || ExileController.Instance;
        if (talk) { _t0 += gone * TalkSlow; if (_nextCough < double.MaxValue) _nextCough += gone * TalkSlow; if (!_paused || now >= _talkSend) { _talkSend = now + 1.0; SendState(0); } _paused = true; }
        else if (_paused)
        {
            _paused = false;
            // 会議が明けたとたんに見つからないよう、次の咳までは 1 段分あける (席まで歩く間)
            if (_nextCough < double.MaxValue) _nextCough = Math.Max(_nextCough, now + TotalSec / Steps);
            SendState(0); // 会議で延びた分を、棟を崩してよい時刻を数える化物の人へ合わせる
        }
        // 替わったばかりのホストは、次の咳の時刻を持っていない
        if (_nextCough == double.MaxValue) _nextCough = Math.Max(now, _t0 + Walk) + TotalSec / Steps;
        if (LookOf(out _, out float jaw) && jaw < 0.2f) _usedOpening = false;
        if (now >= _nextCough) { _nextCough = now + TotalSec / Steps; HostDrop(now, -1); }
    }

    private const double TalkSlow = 0.5; // 会議の間に止まる割合
    private static double _talkSend;     // 会議の間、遅れた時計を次に配る時刻 (化物の人の「もう崩せる」と、替わったホストの続きを合わせる)
    private static bool _paused;
    private static double _tickAt; // 前に見た時刻 (会議の間に過ぎた分を数える)
    private static bool _usedOpening; // この見開きで、もう段が進んだ

    private static void HostMoved(PlayerControl p)
    {
        if (!Hidden || !p || !Counts(p) || p.PlayerId >= 32) return;
        double now = FlightWire.Mono();
        if (!Lit(0.12f, 0.3f)) return;     // 照らしていない時の申し出は数えない (向きと開きは少し緩く見る)
        StainCall.Send(p.PlayerId);
        OnStain(p.PlayerId);
        uint bit = 1u << p.PlayerId;
        if ((_mask & bit) != 0 || _usedOpening) return;
        _usedOpening = true;
        _mask |= bit;
        _leakMoved = true;
        HostDrop(now, p.PlayerId);
        _leakMoved = false; // 段が残って進まなかった時に、次のきしみを人のせいにしない
        _nextCough = Math.Max(_nextCough, now + CoughGap); // 動いた人の直後に船の咳が重なって、目が 2 段いっぺんに開かないように
    }

    // 段を 1 つ進める。始まってすぐは最後の 1 段を残す
    private static void HostDrop(double now, int by)
    {
        if (!Hidden) return;
        if (Left <= 1 && (now - _t0 < SafeSec + Walk || MeetingHud.Instance)) { SendState(0); return; }
        int left0 = Left;
        Left = Math.Max(0, Left - 1);
        Plugin.Logger.LogInfo($"hide: leak by={by} left={Left}/{Steps} t={now - _t0:0.0}");
        if (Left == 0) Now = Step.Chase;
        SendState(0);
        Changed(Step.Hidden, left0, 0);
    }

    private static void HostFound(PlayerControl p)
    {
        if (!Hidden || !p || p.PlayerId != Battle.AbyssId || FlightWire.Mono() - _t0 < SafeSec + Walk - 1.0) return;
        Plugin.Logger.LogInfo($"hide: found by strike left={Left}/{Steps}");
        Left = 0;
        Now = Step.Chase;
        SendState(0);
        Changed(Step.Hidden, 0, 0);
    }

    // 誰かが席に着いた (Battle.HostSeat の後)
    internal static void HostSeated()
    {
        if (!On || !AmHost) return;
        var was = Now;
        byte amb = (byte)(was != Step.Hidden ? 0 : Left * 2 > Steps ? 2 : 1);
        Now = Step.Off;
        Plugin.Logger.LogInfo($"hide: seated from={was} left={Left}/{Steps} ambush={amb} movers={Movers}");
        SendState(amb);
        Changed(was, Left, amb);
    }

    private static double _rageAt = -1e9;

    // 席の人の船の姿を控えておく (全員の端末で・0.1 秒ごと)。席が空いた時に、自動操縦の船をそこから続ける。
    // 空いてから聞くと、切断で姿が途切れていたり、本人の船がもう片付いていたりする
    internal static void NotePilot()
    {
        if (Battle.SeatPid < 0) return;
        if (Battle.LocalSeated ? Arena.LocalMotionPose(out var p, out var q) : FlightWire.PilotPos(Battle.SeatPid, out p, out q)) { _startP = p; _startQ = q; _hasStart = true; }
    }

    // ホスト: 自動操縦の船に技が届く所か (化物の人の申告だけで船を落とさせない)
    internal static bool ShipWithin(Vector3 from, float reach) => !_hasShip || (from - _sp).sqrMagnitude <= reach * reach;

    // 席の人が替わった (全員の端末で・Battle.OnSeat から)
    internal static void NoteSeat(int pid) { if (pid >= 0) _lastSeat = pid; }

    // 戦いの途中で席が空いた (Battle.HostSeat の後)
    internal static void HostVacated()
    {
        if (!Wanted || On || !AmHost || !Battle.Active || Battle.HullHp <= 0f || Battle.MonsterHp <= 0f) return;
        Now = Step.Chase;
        Plugin.Logger.LogInfo($"hide: seat empty -> autopilot (last={_lastSeat})");
        SendState(0);
        Changed(Step.Off, Left, 0);
    }

    // 空席の船の傷みを止めている間か
    internal static bool HoldsDrain(double now) => Hidden || (Chasing && !_again && now - _chaseAt < ChaseFree);

    // ---- 不意打ち ----
    private static int _ambLevel;
    private static double _ambUntil, _ambEnd;
    // ホスト: 化物に弾が当たった時の倍率。待ち構えている間の最初の命中で怯ませる
    internal static float HostAmbush()
    {
        if (_ambLevel == 0 && _ambEnd <= 0) return 1f;
        double now = FlightWire.Mono();
        if (_ambLevel > 0)
        {
            if (now <= _ambUntil)
            {
                float sec = _ambLevel == 2 ? AmbushLong : AmbushShort;
                _ambEnd = now + sec;
                byte v = (byte)Math.Clamp((int)(sec * 10f), 1, 255);
                AmbushCall.Send(v);
                OnAmbush(v);
            }
            _ambLevel = 0;
        }
        if (now < _ambEnd) return AmbushMul;
        _ambEnd = 0;
        return 1f;
    }

    private static void OnAmbush(byte v)
    {
        if (!Battle.Active) return;
        _ambLevel = 0;
        if (Battle.LocalIsAbyss) { Monster.Stun(v / 10f); PortKit.Notice(new Text("Hide.AmbushedAbyss")); }
        else PortKit.Notice(new Text("Hide.AmbushedCrew"));
        Hearing.Self("abyss_flinch", 0.7f);
    }

    // ---- 化物の目 ----
    // 化物の向き (世界の水平の角・ラジアン) と口の開き。隠れている間は口の開き = 目の見開き
    private static bool LookOf(out float yaw, out float jaw)
    {
        yaw = 0f; jaw = 0f;
        Quaternion q;
        if (Battle.LocalIsAbyss)
        {
            if (!Arena.Active || !Arena.LocalMotion(out _, out q)) return false;
            jaw = Monster.Jaw;
        }
        else
        {
            if (!FlightWire.PilotMotion(Battle.AbyssId, out _, out _, out q, out _)) return false;
            jaw = FlightWire.PilotJaw(Battle.AbyssId);
        }
        yaw = MathF.Atan2(2f * (q.x * q.z + q.w * q.y), 1f - 2f * (q.x * q.x + q.y * q.y));
        return true;
    }

    // 船が照らされているか。more = 扇を広げる分 (cos)・loose = 開きを緩く見る分
    private static bool Lit(float more = 0f, float loose = 0f) =>
        LookOf(out float yaw, out float jaw) && jaw >= LitOpen - loose && Faces(yaw, ConeCos - more) && !Dusty(yaw);

    private static bool Faces(float yaw, float cos)
    {
        var s = Spots[_spot];
        float r = MathF.Sqrt(s.x * s.x + s.z * s.z);
        return (MathF.Sin(yaw) * s.x + MathF.Cos(yaw) * s.z) / r >= cos;
    }

    private static double _missUntil, _missDustUntil;
    private static float _missYaw;
    private static bool Dusty(float yaw) => FlightWire.Mono() < _missDustUntil && MathF.Cos(yaw - _missYaw) > 0.96f;

    private static void OnMiss(ushort v)
    {
        if (!Hidden) return;
        _missYaw = v / 65535f * 2f * MathF.PI;
        _missDustUntil = FlightWire.Mono() + DustSec;
    }

    // 化物の人の手元 (Monster.TickLocal の代わり)。攻撃を押している間は目を見開き、大技のボタンで狙った棟を崩す。
    // 口の開きを返す (技は出さない)
    private static double _openUntil, _openNext, _countEnd;
    private static float _jaw;
    private static bool _firePrev;
    internal static float FlowerTick(IntPtr world, int local, ref FlightNative.Input input, float dt)
    {
        double now = FlightWire.Mono();
        bool fire = input.Fire != 0;
        bool heavy = Rites.TakePress();
        bool pressed = fire;
        // 会議の間は探せない (数えの途中なら、やめた扱いにする)。船を探している間なら、次に照らす所へ印を付けられる
        bool talk = MeetingHud.Instance || ExileController.Instance;
        if (talk)
        {
            if (HideMark.Open && LookOf(out float at, out _)) HideMark.TickMeeting(fire, at);
            fire = heavy = false;
        }
        input.Fire = 0; input.Dodge = 0; input.UTurn = 0; input.Boost = 0;
        bool stuck = now < _missUntil;
        // 押すと数え始め、数え切ると目が開く。数えている途中で離せば、見開かずにやめられる
        if (fire && !_firePrev && !stuck && _countEnd <= 0 && now >= _openNext && now >= _openUntil)
        {
            float len = HideMark.Has ? CountMin : CountMin + UnityEngine.Random.value * (CountMax - CountMin);
            _countEnd = now + len;
            CountCall.Send((ushort)(len * 1000f));
            HideShow.Count(len);
        }
        if (_countEnd > 0)
        {
            if (stuck || !fire || now > _countEnd + 0.5) { _countEnd = 0; _openNext = now + FeintSec; CountCall.Send(0); HideShow.Cancel(); }
            else if (now >= _countEnd) { _countEnd = 0; _openUntil = now + OpenSec + WarnSec; Hearing.Self("retreat_look", 0.6f); }
        }
        _firePrev = pressed;
        // 離すか、開いていられる秒が過ぎたら閉じる
        bool open = now < _openUntil && !stuck;
        if (open && !fire && _openUntil - now < OpenSec) open = false;
        if (!open && _openUntil > 0) { _openUntil = 0; _openNext = now + BlinkSec; HideMark.Spend(); }
        _jaw = Math.Clamp(_jaw + (open ? dt / WarnSec : -dt / 0.25f), 0f, 1f);
        if (Time.time >= _aimNext) { _aimNext = Time.time + 0.1f; OnTower = !stuck && BreakIn <= 0f && Judge(world, out _, out _, out _) >= 0; }
        if (stuck) { input.Yaw = 0f; input.Pitch = 0f; }
        else if (heavy && now - _t0 >= SafeSec + Walk) { HideMark.Spend(); Strike(world, now); }
        if (!stuck && !talk && LookOf(out float yaw, out _)) HideMark.Steer(ref input, yaw);
        return _jaw;
    }

    // 今の照準で棟を崩したらどうなるか: 当たる棟 (-1 = 無し)・当たる所・そこに船がいるか
    private static int Judge(IntPtr world, out Vector3 from, out Vector3 hit, out bool found)
    {
        hit = default; found = false;
        // 画面で照準の輪に重なって見える棟に当てる (体から前へ撃つと、肩越しの見え方では隣の棟に当たる)
        if (!Arena.AimLine(out from, out var dir)) return -1;
        const float Reach = 1800f;
        float* a = stackalloc float[3] { from.x, from.y, from.z };
        float* b = stackalloc float[3] { a[0] + dir.x * Reach, a[1] + dir.y * Reach, a[2] + dir.z * Reach };
        int bld = -1;
        float t = FlightNative.Seg(world, a, b, 4f, &bld);
        if (t < 0f || bld < 0) return -1;
        hit = from + dir * (Reach * t);
        // 船を遮っている棟は船から離れていることもあるので、崩した棟の向こう (照準の線のそば) に船がいれば見つかる
        var s = Spots[_spot];
        var to = new Vector3(s.x, SpotY, s.z) - from;
        float along = Vector3.Dot(to, dir);
        bool behind = along > Reach * t - 60f && (to - dir * along).sqrMagnitude < BehindLine * BehindLine;
        found = behind || FlightCity.GapTo(bld, s.x, s.z) < 60f;
        return bld;
    }

    private static void Strike(IntPtr world, double now)
    {
        int bld = Judge(world, out var from, out var hit, out bool found);
        if (bld < 0) return;
        FlightCity.HitCode(bld, hit, from, out byte h, out byte side);
        CitySync.Note(bld, Math.Min(FlightCity.HpMax(bld) * 1.1f + 5f, 4999f), h, side);
        CitySync.Hurry();
        MonsterFx.CineRoar(1);
        Hearing.Self("abyss_beam", 0.7f);
        if (found)
        {
            FoundCall.Send(0);
            return;
        }
        _missUntil = now + MissSec;
        ushort v = (ushort)(Wrap01(MathF.Atan2(hit.x, hit.z) / (2f * MathF.PI)) * 65535f);
        MissCall.Send(v);
        OnMiss(v);
    }

    private static float Wrap01(float v) => v - MathF.Floor(v);

    // ---- 照らされる側 (自分の端末) ----
    private const string RootKey = "HideRoot";
    private static double _litSince = -1;
    private static bool _moved;
    internal static bool LocalLit { get; private set; }

    private static bool Counts(PlayerControl p) =>
        PortKit.Alive(p) && p.PlayerId != Battle.AbyssId && p.PlayerId != Battle.SeatPid && !Captive.Is(p.PlayerId);

    // ---- 化物の人の画面の案内 (HideGuide・FlightTouch) が読む値 ----
    internal enum EyeStep { Ready, Count, Open, Wait }
    internal static EyeStep Eye
    {
        get
        {
            double now = FlightWire.Mono();
            return _countEnd > 0 ? EyeStep.Count : now < _openUntil ? EyeStep.Open : now < _openNext ? EyeStep.Wait : EyeStep.Ready;
        }
    }
    internal static float OpenLeft => (float)Math.Clamp((_openUntil - FlightWire.Mono()) / OpenSec, 0.0, 1.0);
    internal static float MissLeft => (float)Math.Max(0.0, _missUntil - FlightWire.Mono());
    internal static float BreakIn => (float)Math.Max(0.0, _t0 + SafeSec + Walk - FlightWire.Mono()); // 棟を崩せるようになるまでの秒
    internal static bool OnTower { get; private set; } // 照準が、崩せる棟に重なっている
    internal static float ChaseSec => Chasing ? (float)(FlightWire.Mono() - _chaseAt) : 0f;
    private static float _aimNext;

    // もう 1 回漏らした人か (1 人が段を進めるのは 1 回だけ)
    internal static bool HasLeaked(byte id) => id < 32 && (_mask & (1u << id)) != 0;

    // 自分が隠れる側として遊んでいるか (囚われと死んだ人は、席にも着けず、動いても数えられない)
    internal static bool LocalPlays => PlayerControl.LocalPlayer && Counts(PlayerControl.LocalPlayer);

    // 自分で動こうとしたか (水や揺れに流された分は数えない)
    internal static bool FakeMove; // 確かめ用: 動こうとしている扱いにする
    private static bool Moving(PlayerControl p)
    {
        if (p.inVent || !p.CanMove) return false;
        if (FakeMove) return true;
        var hud = Vanilla.Hud;
        var d = hud && hud.joystick != null ? hud.joystick.DeltaL : default;
        return d.x * d.x + d.y * d.y > 0.04f;
    }

    private static float _textAt;
    private static int _textKey = -1;
    // 毎フレーム (全員・Battle.Tick から)
    internal static void Tick(float dt)
    {
        TickStains();
        if (!On) { HideShow.Tick(dt, false, false, false); return; }
        double now = FlightWire.Mono();
        bool look = LookOf(out float yaw, out float jaw);
        if (Hidden && !MeetingHud.Instance)
        {
            Battle.HoldClock();
            // 目の光は全員の街 (3D と、船の外の街) に出る
            // 数えている間の花の人には、これから照らす向きが細い筋で見える
            int beat = Battle.LocalIsAbyss ? HideShow.BeatNow : 0;
            if (look && beat > 0 && jaw < 0.05f) ShowLight(yaw, 0.40f + 0.014f * beat + 0.16f * HideShow.Pulse, 1f, 0.9985f - 0.0012f * beat);
            // 目を閉じている間も、花の人にだけは、照らす幅が薄く見える (どこを照らすのかを押す前に選べる)
            else if (look) ShowLight(yaw, Battle.LocalIsAbyss && MissLeft <= 0f ? MathF.Max(jaw, AimFan) : jaw, 1f, ConeCos); else ShowLight(0f, 0f, 1f, 0f);
            if (Battle.LocalIsAbyss) ShowHush(Glow);
        }
        else if (Hidden) ShowLight(0f, 0f, 1f, 0f); // 会議の間は照らせない (化物の人は会議中も街が見えている)
        if (Battle.LocalIsAbyss) HideGuide.Tick(); else TickArrow();
        var lp = PlayerControl.LocalPlayer;
        bool faces = Hidden && look && !MeetingHud.Instance && Faces(yaw, ConeCos) && !Dusty(yaw);
        bool lit = faces && jaw >= LitOpen;
        LocalLit = lit;
        if (Battle.LocalIsAbyss) TickSeen(lit && _placed, now);
        HideShow.Tick(dt, Hidden, look && jaw >= 0.5f, lit);
        if (!Battle.LocalIsAbyss && lp && Hidden)
        {
            if (lit)
            {
                if (_litSince < 0) { _litSince = now; _moved = false; }
                if (!_moved && now - _litSince >= Slack && Counts(lp) && Moving(lp))
                {
                    _moved = true;
                    MoveSpeed.Add(RootKey, 0f, RootSec);
                    MovedCall.Send(0);
                }
                // 足を取られ終わってまた動けば、もう一度取られる (段は進まない)
                else if (_moved && now - _litSince >= Slack && MoveSpeed.Factor() > 0f && Moving(lp)) MoveSpeed.Add(RootKey, 0f, RootSec);
            }
            else _litSince = -1;
        }
        // 字は 0.2 秒ごと (段が変わった時はすぐ)
        int key = (int)Now | Left << 2;
        if (key == _textKey && Time.time < _textAt) return;
        _textKey = key;
        _textAt = Time.time + 0.2f;
        TickNotice();
    }

    private static bool _leakMoved; // 今の漏れは、光の中で動いた人のせいか (違えば船のきしみ)
    private static void Leaked()
    {
        if (Battle.LocalIsAbyss) HideGuide.Leak(_leakMoved);
        _leakMoved = false;
        if (Battle.LocalIsAbyss) { Hearing.Self("retreat_call", 0.35f); _hushAt = Time.time; }
        else { Hearing.Self("flight_bank_1", 0.7f, 0.7f); ShipMotion.Jolt(0f, 1f, 0.35f); }
    }

    // ---- 光と、灯りの揺らぎ (街のシェーダの値) ----
    private static readonly int GazeId = Shader.PropertyToID("_MrpFltGaze"), GazeDirId = Shader.PropertyToID("_MrpFltGazeDir"), HushId = Shader.PropertyToID("_MrpFltHush");
    private static float _shown = -1f, _shownYaw;
    internal static float GazePower = 20f, AimFan = 0.3f; // 見開いた目の光の強さ・閉じている間に見える幅の濃さ
    private static void ShowLight(float yaw, float k, float reach, float cos)
    {
        if (k <= 0.001f) { if (_shown == 0f) return; _shown = 0f; Shader.SetGlobalVector(GazeId, Vector4.zero); return; }
        // 向きと強さがほとんど同じなら書かない
        if (_shown > 0f && MathF.Abs(k - _shown) < 0.002f && MathF.Abs(yaw - _shownYaw) < 0.0005f) return;
        _shown = k; _shownYaw = yaw;
        var o = Arena.OriginPos;
        Shader.SetGlobalVector(GazeDirId, FxMath.V4(MathF.Sin(yaw), MathF.Cos(yaw), cos, 2400f * reach));
        Shader.SetGlobalVector(GazeId, FxMath.V4(o.x + Battle.NestPos.x, o.y + Battle.NestPos.y + 160f, o.z + Battle.NestPos.z, GazePower * k * k));
    }

    // 最初から広い範囲を光らせるか (確かめ用)。普段は、目の光が船に掛かるか、気配が漏れるまで手がかりは出ない
    internal static bool FirstGlow;
    private static bool _seen;        // 目の光が一度でも船に掛かった (化物の人の手元だけ)
    private const float SeenSec = 0.3f; // 光が掛かり続けて、船体の照り返しに気付くまで
    private static double _seenSince = -1;
    // 化物の人: 照らした光が船に掛かった → そのあたりが光って、探す範囲が絞れる
    private static void TickSeen(bool lit, double now)
    {
        if (!lit) { _seenSince = -1; return; }
        if (_seenSince < 0) _seenSince = now;
        if (now - _seenSince < SeenSec) return;
        if (!_seen && !HasGlow) { _hushAt = Time.time; Hearing.Self("ship_lurch_creak", 0.45f); HideGuide.Glint(); }
        _seen = true;
    }
    // 化物が 3D に出る時の向き (度)。どの隠れ場所も最初の光の扇に入らない 2 つの方角から選ぶ
    internal static float StartYaw => Hidden ? SearchYaw : 180f;
    internal static float SearchYaw => UnityEngine.Random.value < 0.7f ? UnityEngine.Random.Range(268f, 303f) : UnityEngine.Random.Range(23f, 34f);
    private static bool _placed; // 隠れ場所がホストから届いた (届くまでは、仮の場所を光らせない)
    private static int Glow => _placed && (FirstGlow || _seen || Left < Steps) ? Steps - Left + 1 : 0;
    internal static bool HasGlow => Glow > 0;
    // 光っている所の真ん中 (画面の外にある時に、縁の矢印で向きを示す)
    internal static bool GlowAt(out float x, out float y, out float z)
    {
        x = z = 0f; y = SpotY;
        if (!Hidden || Glow <= 0) return false;
        HushArea(Glow, out x, out z, out _);
        return true;
    }
    // 気配が漏れるほど、揺らぐ範囲が狭くなる (化物の人の画面だけ)。真ん中は段ごとにずらし、範囲の真ん中が答えにならないようにする
    internal static float HushPower = 2.2f; // 範囲の明るさ (暗い街の中で、ひと目で見つかる強さ)
    private static int _hush = -1;
    private static float _hushAt = -9f, _hushFlare;
    private static void ShowHush(int n)
    {
        int key = n <= 0 ? 0 : n * 16 + _spot;
        // 漏れた瞬間は、船のいるあたりが強く光ってから落ち着く
        float flare = FxMath.Clamp01(1f - (Time.time - _hushAt) / 1.3f);
        if (key == _hush && flare <= 0f && _hushFlare <= 0f) return;
        _hush = key; _hushFlare = flare;
        if (n <= 0) { Shader.SetGlobalVector(HushId, Vector4.zero); return; }
        HushArea(n, out float x, out float z, out float r);
        var o = Arena.OriginPos;
        Shader.SetGlobalVector(HushId, new Vector4(o.x + x, o.z + z, r, HushPower + 2.6f * flare * flare));
    }
    private static void HushArea(int n, out float x, out float z, out float r)
    {
        var s = Spots[_spot];
        int last = Steps - 1; // いちばん狭くなるまでの段
        r = 760f - 590f * (last <= 0 ? 1f : Math.Clamp((n - 1f) / last, 0f, 1f));
        float a = (_spot * 2.399f + n * 1.7f) % (2f * MathF.PI), off = r * 0.55f;
        x = s.x + MathF.Cos(a) * off;
        z = s.z + MathF.Sin(a) * off;
    }

    // ---- 逃げる船 (化物の人の端末が動かす) ----
    private static int _slot = -1;
    private static Vector3 _p, _f, _out; // 位置・機首・隠れ場所から出る向き
    private static float _speed, _side, _beamDodge;
    private static double _sendAt;
    internal static int ShipSlot => Chasing ? _slot : -1;

    private static void DropShip()
    {
        if (_slot >= 0 && Arena.SlotIs(_slot, BotPid)) Arena.RemoteGone(_slot);
        _slot = -1;
    }

    // 毎フレーム (Arena.Tick のシムの前)
    internal static void TickShip(IntPtr world, float dt)
    {
        if (!Chasing || !Battle.LocalIsAbyss) return;
        double now = FlightWire.Mono();
        if (_slot < 0 || !Arena.SlotIs(_slot, BotPid))
        {
            if (!_hasShip)
            {
                Quaternion q0;
                ShipPose(out _p, out _, out q0, out _);
                _f = _out = q0 * Vector3.forward;
                _speed = 60f;
                // 化物の向いている側から離れる回り
                _side = LookOf(out float y, out _) && MathF.Sin(y) * _p.z - MathF.Cos(y) * _p.x > 0f ? 1f : -1f;
                _hasShip = true;
            }
            _slot = Arena.RemoteSlot(BotPid, 0, 0, _p, Look(_f));
            if (_slot < 0) return;
            Arena.RemoteHp(_slot, Battle.HullHp);
        }
        var c = Battle.NestPos;
        float rx = _p.x - c.x, rz = _p.z - c.z, h = MathF.Max(1f, MathF.Sqrt(rx * rx + rz * rz));
        float hx = rx / h, hz = rz / h, t = (float)(now - _chaseAt);
        Vector3 want;
        // まず屋根の高さまで、向きを変えずに昇る (路地の中で曲がると棟に当たる)
        if (_p.y < -70f && t < 6f) want = Unit(_out.x * 0.55f, 1f, _out.z * 0.55f);
        else
        {
            float pull = Math.Clamp((820f - h) / 220f, -1f, 1f), alt = 10f + 90f * MathF.Sin(t * 0.7f);
            want = Unit(-hz * _side + hx * pull, Math.Clamp((alt - _p.y) / 150f, -0.6f, 0.6f), hx * _side + hz * pull);
        }
        // 光の柱の溜めが見えたら、上か下へ外す (いつも避け切れるわけではない)
        if (Monster.Tongue > 0.05f)
        {
            if (_beamDodge == 0f) _beamDodge = UnityEngine.Random.value < 0.6f ? (_p.y > 40f ? -1f : 1f) : 0.01f;
            want = Unit(want.x, want.y + _beamDodge * 0.9f, want.z);
        }
        else _beamDodge = 0f;
        // 今の機首の先か、これから向かう先に棟があれば引き起こす
        float* a = stackalloc float[3] { _p.x, _p.y, _p.z };
        float* b = stackalloc float[3] { _p.x + _f.x * 150f, _p.y + _f.y * 150f, _p.z + _f.z * 150f };
        float* e = stackalloc float[3] { _p.x + want.x * 110f, _p.y + want.y * 110f, _p.z + want.z * 110f };
        int bld;
        if (FlightNative.Seg(world, a, b, 27f, &bld) >= 0f || FlightNative.Seg(world, a, e, 24f, &bld) >= 0f) want = Unit(want.x * 0.25f, 1f, want.z * 0.25f);
        float dot = Math.Clamp(_f.x * want.x + _f.y * want.y + _f.z * want.z, -1f, 1f), ang = MathF.Acos(dot);
        if (ang > 1e-4f)
        {
            float k = Math.Min(1f, 78f * MathF.PI / 180f * dt / ang);
            _f = Unit(_f.x + (want.x - _f.x) * k, _f.y + (want.y - _f.y) * k, _f.z + (want.z - _f.z) * k);
        }
        _speed += (72f - _speed) * Math.Min(1f, 1.5f * dt);
        _p = new Vector3(_p.x + _f.x * _speed * dt, Math.Max(FlightCity.FloorY + 10f, _p.y + _f.y * _speed * dt), _p.z + _f.z * _speed * dt);
        var q = Look(_f);
        Arena.RemoteSnap(_slot, now, _p, new Vector3(_f.x * _speed, _f.y * _speed, _f.z * _speed), q);
        Keep(_p, q, now);
        if (now < _sendAt) return;
        _sendAt = now + 0.125;
        ShipCall.Send(((short)Math.Clamp(_p.x * 10f, -32000f, 32000f), (short)Math.Clamp(_p.y * 10f, -32000f, 32000f), (short)Math.Clamp(_p.z * 10f, -32000f, 32000f),
            (ushort)(Wrap01(MathF.Atan2(_f.x, _f.z) / (2f * MathF.PI)) * 65535f), (sbyte)Math.Clamp(MathF.Asin(Math.Clamp(_f.y, -1f, 1f)) * 80f, -127f, 127f), 0));
    }

    // 全員が持つ逃げる船の姿 (船の外の街・船内の揺れ・席に着いた人の出る所)
    private static bool _hasShip;
    private static Vector3 _sp, _sv;
    private static Quaternion _sq = Quaternion.identity;
    private static double _sAt;
    private static void Keep(Vector3 p, Quaternion q, double now)
    {
        float dt = (float)(now - _sAt);
        if (_sAt > 0 && dt > 0.005f && dt < 1f) _sv = new Vector3((p.x - _sp.x) / dt, (p.y - _sp.y) / dt, (p.z - _sp.z) / dt);
        else if (dt >= 1f) _sv = Vector3.zero;
        _sp = p; _sq = q; _sAt = now;
        _hasShip = true;
    }

    private static void OnShip((short x, short y, short z, ushort yaw, sbyte pitch, sbyte roll) m)
    {
        if (!Chasing || Battle.LocalIsAbyss) return;
        float y = m.yaw / 65535f * 2f * MathF.PI, e = m.pitch / 80f, c = MathF.Cos(e);
        Keep(new Vector3(m.x / 10f, m.y / 10f, m.z / 10f), Look(new Vector3(MathF.Sin(y) * c, MathF.Sin(e), MathF.Cos(y) * c)), FlightWire.Mono());
    }

    private static void Pose(out Vector3 p, out Quaternion q)
    {
        var s = Spots[_spot];
        p = new Vector3(s.x, SpotY, s.z);
        q = Quaternion.Euler(0f, s.yaw, 0f);
    }

    // 隠れている・逃げている船の姿 (いなければ false)
    internal static bool ShipPose(out Vector3 p, out Vector3 v, out Quaternion q, out double at)
    {
        p = v = default; q = Quaternion.identity; at = 0;
        if (!On) return false;
        if (Chasing && _hasShip) { p = _sp; v = _sv; q = _sq; at = _sAt; return true; }
        if (_again || _fromStart) { if (_hasStart) { p = _startP; q = _startQ; } else p = new Vector3(0f, 40f, -1150f); return true; }
        Pose(out p, out q);
        return true;
    }

    private static Vector3 Unit(float x, float y, float z)
    {
        float l = MathF.Sqrt(x * x + y * y + z * z);
        return l < 1e-5f ? new Vector3(0f, 0f, 1f) : new Vector3(x / l, y / l, z / l);
    }
    private static Quaternion Look(Vector3 f) => Quaternion.LookRotation(f, Vector3.up);

    // ---- 体に残る赤い花びら ----
    private sealed class Stain { public PlayerControl P; public float Until, Alpha = -1f, Flip; public bool Shown = true; public readonly List<(SpriteRenderer r, Transform t, Vector3 at)> Bits = new(); }
    private static readonly List<Stain> Stains = new();
    private static readonly Color StainColor = new(0.62f, 0.03f, 0.05f, 1f);

    private static void OnStain(byte id)
    {
        if (!Battle.Active) return;
        var p = PortKit.ById(id);
        if (!p) return;
        var s = Stains.Find(x => x.P == p);
        HideShow.Caught(p);
        if (s != null) { s.Until = Time.time + StainSec; return; }
        s = new Stain { P = p, Until = Time.time + StainSec };
        for (int i = 0; i < 9; i++)
        {
            var go = new GameObject("MrpHideStain") { layer = p.gameObject.layer };
            go.transform.SetParent(p.transform, false);
            var r = go.AddComponent<SpriteRenderer>();
            r.sprite = CoffinRide.PetalArtOf(i);
            r.color = StainColor;
            var at = new Vector2(FxMath.Range(-0.24f, 0.24f), FxMath.Range(-0.26f, 0.34f));
            var pos = new Vector3(at.x, at.y, -0.02f - i * 0.0005f);
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.Euler(0f, 0f, FxMath.Range(0f, 360f));
            float k = FxMath.Range(0.55f, 0.95f);
            go.transform.localScale = new Vector3(k, k, 1f);
            s.Bits.Add((r, go.transform, pos));
        }
        Stains.Add(s);
    }

    private static void TickStains()
    {
        for (int i = Stains.Count - 1; i >= 0; i--)
        {
            var s = Stains[i];
            float left = s.Until - Time.time;
            if (!s.P || left <= 0f || MeetingHud.Instance || !Battle.Active) { Drop(s); Stains.RemoveAt(i); continue; }
            var body = s.P.cosmetics && s.P.cosmetics.currentBodySprite != null ? s.P.cosmetics.currentBodySprite.BodySprite : null;
            bool show = s.P.Visible && !s.P.inVent && body && body.enabled;
            float flip = body && body.flipX ? -1f : 1f, a = Math.Min(1f, left / 3f) * (body ? body.color.a : 0f);
            // 変わった物だけを書く (付いている 20 秒のほとんどは、向きも濃さも変わらない)
            bool falling = left < 3f, fade = show && MathF.Abs(a - s.Alpha) > 0.01f, move = show && (falling || flip != s.Flip);
            if (show == s.Shown && !fade && !move) continue;
            foreach (var (r, t, at) in s.Bits)
            {
                if (!r) continue;
                if (show != s.Shown) r.enabled = show;
                if (fade) r.color = new Color(StainColor.r, StainColor.g, StainColor.b, a);
                // 消える間際は、体から剥がれて落ちていく
                if (move) t.localPosition = new Vector3(at.x * flip, at.y - (falling ? (3f - left) * 0.09f : 0f), at.z);
            }
            s.Shown = show;
            if (fade) s.Alpha = a;
            if (move) s.Flip = falling ? 0f : flip; // 落ちかけでまた付いた時は、元の位置へ戻す
        }
    }
    private static void Drop(Stain s) { foreach (var (r, _, _) in s.Bits) if (r) UnityEngine.Object.Destroy(r.gameObject); }
    private static void ClearStains() { foreach (var s in Stains) Drop(s); Stains.Clear(); }

    // ---- 字 ----
    private static void DropText()
    {
        _noticeLife?.Release();
        _noticeLife = null; _notice = null; _noticeText = null;
        _textKey = -1;
    }

    private static Lifespan _noticeLife;
    private static TaskNotice _notice;
    private static string _noticeText;
    private static void TickNotice()
    {
        if (Battle.LocalIsAbyss) return;
        if (_notice == null || _noticeLife == null || _noticeLife.IsDead)
        {
            _noticeLife = RoleState.Match.Child();
            _notice = new TaskNotice(_noticeLife, new Color(1f, 0.86f, 0.5f));
            _noticeText = null;
        }
        // 行き先と、見つかる条件 (止まる・動くは、上の目の下に出す)
        bool show = !Arena.Active;
        string s = new Text(_fromStart ? LocalPlays ? "Hide.LineFlee" : "Hide.LineFleeIdle" : Chasing ? _again ? LocalPlays ? "Hide.LineAgain" : "Hide.LineAgainIdle" : LocalPlays ? "Hide.LineChase" : "Hide.LineChaseIdle" : LocalPlays ? "Hide.LineHidden" : "Hide.LineHiddenIdle");
        // 席に着けない人にも、この間にできる事を添える
        if (Captive.LocalHeld) s += "\n" + new Text("Hide.IdleHeld");
        else if (!LocalPlays && PlayerControl.LocalPlayer && PortKit.IsCrewSide(PlayerControl.LocalPlayer) && !Spectate.IsWatching(PlayerControl.LocalPlayer.PlayerId)) s += "\n" + new Text(Battle.TasksLeft(PlayerControl.LocalPlayer) ? "Battle.Goal.Ghost" : "Battle.Todo.Watch");
        if (s != _noticeText || !show) { _noticeText = s; _notice.Set(show, s); }
        else _notice.Keep(show);
    }

    // 操縦席への矢印 (隠れている・逃げている間、席が空いていて、自分が席に着ける時だけ。見られている間は動かないので消す)
    private static WorldArrow _arrow;
    private static Lifespan _arrowLife;
    private static void TickArrow()
    {
        bool show = LocalPlays && Battle.SeatPid < 0 && !Arena.Active && !FilmKit.On && !MeetingHud.Instance && !HideShow.Staring;
        if (!show) { if (_arrow != null && _arrow.Alive) _arrow.SetActive(false); return; }
        if (_arrow == null || !_arrow.Alive)
        {
            _arrowLife?.Release();
            _arrowLife = RoleState.Match.Child();
            _arrow = new WorldArrow(_arrowLife, new Color(0.55f, 1f, 0.78f));
        }
        _arrow.SetActive(true);
        var f = PilotChair.Floor;
        _arrow.Update(new Vector3(f.x, f.y, 0f), PlayerControl.LocalPlayer);
    }
    private static void DropArrow() { _arrowLife?.Release(); _arrowLife = null; _arrow = null; }

    // 戦いの後の会議で 1 回だけ: 光の中で動いた人の数 (名前は出さない)
    internal static bool HasMovers => _moversToTell > 0 && _tellGen == Terrain.GameClock.ShipGen; // 戦いで終わった試合の人数を、次の試合の会議へ持ち越さない
    internal static void TellMovers()
    {
        if (!HasMovers) return;
        PortKit.Notice(new Text("Hide.Movers").With("n", _moversToTell));
        _moversToTell = 0;
    }

    // ---- 確認用 ----
    internal static string Stat() => $"hide {Now} spot={_spot} left={Left}/{Steps} mask={_mask:X} t={(On ? FlightWire.Mono() - _t0 : 0):0.0} lit={LocalLit} jaw={(LookOf(out float y, out float j) ? j : -1):0.00} yaw={y * 57.3f:0} " +
        $"bearing={MathF.Atan2(Spots[_spot].x, Spots[_spot].z) * 57.3f:0} ship={(_hasShip ? $"{_sp.x:0},{_sp.y:0},{_sp.z:0}" : "-")} slot={_slot} amb={_ambLevel} stains={Stains.Count} tell={(HasMovers ? _moversToTell : 0)} judge={JudgeText()} {HideShow.Stat()}";
    private static string JudgeText()
    {
        if (!Hidden || !Battle.LocalIsAbyss || !Arena.AimLine(out var f, out var d)) return "-";
        int bld = Judge(Arena.WorldPtr, out _, out _, out bool found);
        var s = Spots[_spot];
        var t = new Vector3(s.x, SpotY, s.z) - f;
        return $"{(bld < 0 ? "none" : found ? "FOUND" : "miss")} b{bld} off={(t - d * Vector3.Dot(t, d)).magnitude:0}";
    }
    // 化物を自動で動かす (2 窓の確かめ用): 船のいる方を間を置いて照らし、逃げる船には光の柱を先読みして撃つ
    internal static bool Bot;
    internal static bool BotBlind; // 船の場所を使わず、画面の手がかりだけで動く
    internal static float BotOff; // 照らす向きを船からずらす (度)
    private static int _botSpot = -1;
    private static float _botFor, _botYaw, _botPitch;
    private static float Turn(float a) => MathF.Atan2(MathF.Sin(a), MathF.Cos(a));
    internal static void BotInput(ref FlightNative.Input input)
    {
        if (!Bot || !On || !LookOf(out float yaw, out _)) return;
        double now = FlightWire.Mono();
        if (BotBlind && Hidden)
        {
            // 船の場所を知らない人の代わり: 画面に出ている手がかりだけで向きを決める。無ければ街を見回す
            float turn = GlowAt(out float gx, out _, out float gz) ? Turn(MathF.Atan2(gx, gz) - yaw) : 0.12f;
            input.Yaw = Math.Clamp(turn * 4f, -1f, 1f);
            input.Pitch = Arena.LocalMotion(out _, out var bq) ? Math.Clamp((-0.3f - MathF.Asin(Math.Clamp(2f * (bq.w * bq.x - bq.y * bq.z) * -1f, -1f, 1f))) * 4f, -1f, 1f) : 0f;
            input.Fire = now % 7.0 < 5.8 ? 1 : 0;
            return;
        }
        ShipPose(out var p, out var v, out _, out _);
        if (Chasing) p = new Vector3(p.x + v.x * 0.9f, p.y + v.y * 0.9f, p.z + v.z * 0.9f);
        float d = Turn(MathF.Atan2(p.x, p.z) - yaw);
        // 隠れている間は、照準の輪が船の所に重なるように上下も合わせる (カメラは体に遅れて付いてくるので、ずれは少しずつ足す)
        if (Hidden && Arena.AimLine(out var from, out var dir) && Arena.LocalMotion(out _, out var q))
        {
            float tx = p.x - from.x, tz = p.z - from.z, dt = Time.deltaTime, off = BotOff * MathF.PI / 180f;
            if (_botSpot != _spot || _botFor != BotOff) { _botSpot = _spot; _botFor = BotOff; _botYaw = MathF.Atan2(p.x, p.z) + off; _botPitch = -0.3f; }
            if (MathF.Abs(Turn(_botYaw - yaw)) < 0.1f)
            {
                _botYaw += Turn(MathF.Atan2(tx, tz) + off - MathF.Atan2(dir.x, dir.z)) * dt * 1.2f;
                _botPitch += (MathF.Atan2(p.y - from.y, MathF.Sqrt(tx * tx + tz * tz)) - MathF.Asin(Math.Clamp(dir.y, -1f, 1f))) * dt * 1.2f;
            }
            d = Turn(_botYaw - yaw);
            input.Pitch = Math.Clamp((_botPitch - MathF.Asin(Math.Clamp(2f * (q.w * q.x - q.y * q.z) * -1f, -1f, 1f))) * 4f, -1f, 1f);
        }
        input.Yaw = Math.Clamp(d * 4f, -1f, 1f);
        input.Fire = MathF.Abs(d) < 0.12f && (Chasing ? now % 6.0 < 2.6 : now % 8.0 < 6.2) ? 1 : 0;
    }
    internal static void DebugSpot(int k) { if (AmHost && Hidden) { _spot = Math.Clamp(k, 0, Spots.Length - 1); SendState(0); } }
    internal static void DebugDrop() { if (AmHost) HostDrop(FlightWire.Mono(), -2); }
    internal static void DebugMoved(PlayerControl p) { if (AmHost && p) HostMoved(p); }
}
