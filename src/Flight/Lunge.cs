using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物の突進: 根を引き抜き、体の向いている方へ街を割って滑り、また根を張る。
//   ボタンを押している間 = 溜め (長いほど遠くへ)・離す = 狙いが固まり (Lock)・突進 (Dash)・根を張り直す隙 (Land)。
// 危険と見返り: 溜め始めから根を張り終えるまで (Open) は、離れた弾もよく効き、傷が増える。目を撃たれると溜めが半分こぼれる。
//   離れるための突進は、減らされるはずの遠い弾を満額より重く受けるので、逃げ続けても得にならない。
// 進む速さは船の加速より速いが、線は固まってから動くので、離れているほど横へ抜けられる。
// 今は練習戦だけ (何も送らない)。位置は、自分の化物なら C++ (FlightNative.Drive)、相手の化物なら Spar が Vel を積んで動かす
internal static unsafe class Lunge
{
    internal enum Step { None, Charge, Lock, Dash, Land }

    // 値 (確かめ用に flight battle set で替える)
    internal static bool Enabled = true;
    internal static float Speed = 350f;                                  // 突進の速さ (毎秒)
    internal static float Near = 250f, Mid = 500f, Far = 800f;            // 溜めの長さごとの移動量
    private const float TNear = 0.3f, TMid = 0.9f, TFar = 1.6f;
    internal static float LockSec = 0.5f, LandSec = 1f, Wait = 6f;
    internal static float Dmg = 40f, HalfWidth = 120f;                   // 当たった傷・当たる幅の片側 (口の幅)
    internal static float OpenMul = 1.5f;                                // 根が抜けている間に受ける傷の倍率
    internal static float FieldR = 800f;                                 // 巣の真ん中からこれより外へは出ない
    internal static float CrushR = 230f, CrushAhead = 170f, HeightCost = 0.12f; // 棟を割る円・崩した棟の高さ 1 につき減る移動量
    private const float ChargeTurn = 0.6f, ShipR = 22f, MinDist = 60f, BrakeDist = 90f, BrakeMin = 0.25f;
    private const float TowerGap = 360f; // 電波塔の脚の台の角 (193) + 化物の胴
    private static readonly float[] DmgK = { 1f, 1.2f, 1.4f };

    internal static Step Now { get; private set; }
    internal static bool Usable => Enabled && Spar.On && Arena.MonsterRooted;
    internal static bool Busy => Now != Step.None;
    internal static bool Open => Now != Step.None;
    internal static bool Moving => Now == Step.Dash;
    internal static Vector3 Vel { get; private set; }
    internal static int Casts { get; private set; } // 溜め始めた回数 (避ける側が新しい突進に気づく印)
    internal static int Hits, Crushed;              // 確認用
    internal static bool Ready => Usable && Now == Step.None && FlightWire.Mono() >= _ready;

    private static double _at, _ready, _forceUntil;
    private static float _left, _total, _charge, _ripAcc, _px, _py, _pz, _fx, _fz = 1f;
    private static bool _prev, _hit;

    // 確かめ用と自動の化物: ボタンを sec 秒押す
    internal static void Press(float sec) => _forceUntil = FlightWire.Mono() + sec;

    // 溜めた秒 → 移動量
    private static float DistOf(float t) =>
        t <= TNear ? Near : t <= TMid ? Near + (Mid - Near) * (t - TNear) / (TMid - TNear) : t < TFar ? Mid + (Far - Mid) * (t - TMid) / (TFar - TMid) : Far;

    // 移動量 → 溜める秒 (自動の化物が距離から決める)
    internal static float HoldFor(float d) =>
        d <= Near ? 0.1f : d <= Mid ? TNear + (TMid - TNear) * (d - Near) / (Mid - Near) : TMid + (TFar - TMid) * Math.Min(1f, (d - Mid) / (Far - Mid));

    // 押している長さの目盛り (3 つの区切り = 近い・中くらい・遠い)。溜めていなければ負
    internal static float Meter => Now != Step.Charge ? -1f
        : (_charge <= TNear ? _charge / TNear : _charge <= TMid ? 1f + (_charge - TNear) / (TMid - TNear) : 2f + Math.Min(1f, (_charge - TMid) / (TFar - TMid))) / 3f;

    // 船の弾の効き: 根が抜けている間は距離で減らず、傷が増える
    internal static float DamageMul(float dist) => Open ? OpenMul : Battle.RangeMul(dist);

    // 体の傾き (度・正 = のけぞる): 溜めで身を引き、突進で前へ倒し、根を張る時に起きる
    internal static float BodyRear
    {
        get
        {
            float t = (float)(FlightWire.Mono() - _at);
            switch (Now)
            {
                case Step.Charge: { float e = Math.Min(1f, _charge / TMid); return 9f * (1f - (1f - e) * (1f - e)); }
                case Step.Lock: { float e = Math.Min(1f, t / LockSec); return 9f + 5f * e; }
                case Step.Dash: { float e = Math.Min(1f, t / 0.12f); return 14f - 30f * e; }
                case Step.Land: { float e = Math.Min(1f, t / Math.Max(LandSec, 0.1f)); return -16f * (1f - e) * (1f - e); }
                default: return 0f;
            }
        }
    }

    // 化物の人のカメラ: 画角の広がり (度)・根を張った時の沈み (減っていく上下の揺れ)
    internal static float FovAdd { get; private set; }
    internal static float CamDip
    {
        get
        {
            if (Now != Step.Land) return 0f;
            float t = (float)(FlightWire.Mono() - _at);
            return t > 0.8f ? 0f : -26f * MathF.Exp(-6f * t) * MathF.Cos(t * 26f);
        }
    }

    // 化物の人のカメラが溜めの間に見る所 (止まる所の少し上) と、そこへ寄せる割合
    internal static float LookK { get; private set; }
    internal static bool LookAt(out float x, out float y, out float z)
    {
        x = _px + _fx * _total; y = FlightCity.Ground + 60f; z = _pz + _fz * _total;
        return LookK > 0.01f;
    }

    internal static string Stat() => $"lunge={Now} left={_left:0}/{_total:0} casts={Casts} hits={Hits} crushed={Crushed}";

    internal static void Reset()
    {
        Now = Step.None;
        Vel = default;
        _ready = _forceUntil = 0;
        _prev = _hit = false;
        _charge = _left = _total = FovAdd = LookK = 0f;
        Casts = Hits = Crushed = 0;
    }

    // 目を撃たれた: 溜めが半分こぼれる。押した突進は必ず出す (根が抜けている間は傷も増えるので、消すと罰が重なる)
    internal static void Flinch()
    {
        if (Now != Step.Charge) return;
        _at = FlightWire.Mono() - Math.Min(_charge, TFar) * 0.5f;
        FlightSound.Lunge(4, _px, _py, _pz, !Spar.Pilot);
    }

    // 毎フレーム (Monster.TickLocal から)。down = 突進のボタン・blocked = ほかの技の途中で始められない
    internal static void Tick(IntPtr world, int local, bool down, bool blocked, ref FlightNative.Input input, float dt)
    {
        double now = FlightWire.Mono();
        if (!Usable)
        {
            if (Now != Step.None) { Now = Step.None; Stop(world, local); }
            _prev = false;
            FovAdd = 0f;
            return;
        }
        down |= now < _forceUntil;
        float* s = stackalloc float[10];
        FlightNative.Get(world, local, s);
        if (Spar.Pilot) { var mp = Spar.MonsterPos; _px = mp.x; _py = mp.y; _pz = mp.z; }
        else { _px = s[0]; _py = s[1]; _pz = s[2]; }
        if (Now is Step.None or Step.Charge or Step.Lock)
        {
            float fx = 2f * (s[6] * s[8] + s[9] * s[7]), fz = 1f - 2f * (s[6] * s[6] + s[7] * s[7]), l = MathF.Sqrt(fx * fx + fz * fz);
            if (l > 1e-4f && Now != Step.Lock) { _fx = fx / l; _fz = fz / l; }
        }
        float t = (float)(now - _at);
        switch (Now)
        {
            case Step.None:
                // 待ちの間に押したまま待てば、明けた所から溜まる。待ちの間の押し始めは鈍い音だけ返す
                if (down && !blocked && now >= _ready)
                {
                    Now = Step.Charge; _at = now; _charge = 0f; _hit = false;
                    Casts++;
                    FlightSound.Lunge(0, _px, _py, _pz, !Spar.Pilot);
                }
                else if (down && !_prev) FlightSound.Lunge(4, _px, _py, _pz, !Spar.Pilot);
                break;
            case Step.Charge:
                _charge = t;
                input.Yaw *= ChargeTurn;
                _total = Reach(DistOf(_charge));
                if (!down && _total < MinDist)
                {
                    // 場の端か電波塔の前で、その向きへは進めない: 隙も待ちも取らずに解ける
                    Now = Step.None;
                    FlightSound.Lunge(4, _px, _py, _pz, !Spar.Pilot);
                }
                else if (!down)
                {
                    Now = Step.Lock; _at = now;
                    FlightSound.Lunge(1, _px, _py, _pz, !Spar.Pilot);
                }
                break;
            case Step.Lock:
                input.Yaw = 0f;
                if (t >= LockSec)
                {
                    _left = _total;
                    _at = now;
                    _ripAcc = 0f;
                    Now = Step.Dash;
                    FlightSound.Lunge(2, _px, _py, _pz, !Spar.Pilot);
                    if (!Spar.Pilot) MonsterQuake.Kick(1f);
                }
                break;
            case Step.Dash:
                input.Yaw = 0f;
                Dash(world, local, dt);
                break;
            case Step.Land:
                input.Yaw *= 0.3f;
                if (t >= LandSec) { Now = Step.None; _ready = now + Wait; }
                break;
        }
        _prev = down;
        LookK += ((Now is Step.Charge or Step.Lock ? 1f : 0f) - LookK) * Math.Min(1f, 5f * dt);
        float want = Now == Step.Dash ? 14f : Now == Step.Charge ? -4f * Math.Min(1f, _charge / TMid) : Now == Step.Lock ? -4f : 0f;
        FovAdd += (want - FovAdd) * Math.Min(1f, (Now == Step.Dash ? 9f : 4f) * dt);
    }

    private static void Dash(IntPtr world, int local, float dt)
    {
        if (dt <= 0f) return;
        // 頭は一気に出て、終わりの手前だけ踏ん張って緩む
        float v = Speed * Math.Clamp(_left / BrakeDist, BrakeMin, 1f);
        float move = Math.Min(v * dt, _left);
        v = move / dt;
        _left -= move;
        Vector3 vel;
        vel.x = _fx * v; vel.y = 0f; vel.z = _fz * v;
        Vel = vel;
        if (!Spar.Pilot) { float* d = stackalloc float[3] { vel.x, 0f, vel.z }; FlightNative.Drive(world, local, d); }
        // 進む先の棟を割る。崩した高さの分だけ手前で止まる
        Vector3 from;
        from.x = _px; from.y = _py; from.z = _pz;
        Crushed += FlightCity.Crush(_px + _fx * CrushAhead, _pz + _fz * CrushAhead, CrushR, from, 30f, 3, out float tall);
        _left = Math.Max(0f, _left - tall * HeightCost);
        // 根が路面を割って進む跡
        _ripAcc += move;
        if (_ripAcc >= 34f)
        {
            _ripAcc = 0f;
            for (int i = -1; i <= 1; i++)
                Arena.CineRip(_px + _fx * 90f - _fz * i * 105f, FlightCity.Ground, _pz + _fz * 90f + _fx * i * 105f, _fx, 0f, _fz, i == 0 ? 2.2f : 1.5f);
        }
        Touch();
        if (_left > 0.5f) return;
        Now = Step.Land;
        _at = FlightWire.Mono();
        Stop(world, local);
        FlightSound.Lunge(3, _px, _py, _pz, !Spar.Pilot);
        if (!Spar.Pilot) MonsterQuake.Kick(1.3f);
        for (int i = 0; i < 8; i++)
        {
            float a = i * (MathF.PI / 4f), c = MathF.Cos(a), n = MathF.Sin(a);
            Arena.CineRip(_px + c * 150f, FlightCity.Ground, _pz + n * 150f, c, 0f, n, 1.8f);
        }
    }

    // 船との当たり: 線の幅の中で、体の前の面に届いた時に 1 回
    private static void Touch()
    {
        if (_hit || !Spar.BotState(out float x, out float y, out float z, out _, out _, out _)) return;
        float dx = x - _px, dz = z - _pz, a = dx * _fx + dz * _fz, b = dx * _fz - dz * _fx, h = y - _py;
        if (a < 0f || a > 450f || MathF.Abs(b) > HalfWidth + ShipR || h < -340f || h > 330f) return;
        _hit = true;
        if (!Spar.LungeHit(Dmg * DmgK[Math.Clamp(Battle.MonsterStage, 0, 2)])) return;
        Hits++;
        Rites.Feed(1.5f);
    }

    // 決着がついた: その場で止める (船の練習戦では、決着の後に突進の処理が呼ばれない)
    internal static void Halt()
    {
        Now = Step.None;
        Vel = default;
        _forceUntil = 0;
        LookK = FovAdd = 0f;
    }

    private static void Stop(IntPtr world, int local)
    {
        Vel = default;
        if (Spar.Pilot || world == IntPtr.Zero) return;
        float* z = stackalloc float[3] { 0f, 0f, 0f };
        FlightNative.Drive(world, local, z);
    }

    // 巣の真ん中から FieldR の円を出ない所までに縮める
    private static float Reach(float want)
    {
        var c = Battle.NestPos;
        float ox = _px - c.x, oz = _pz - c.z, b = ox * _fx + oz * _fz, q = b * b - (ox * ox + oz * oz - FieldR * FieldR);
        if (q <= 0f) return 0f;
        float d = Math.Clamp(-b + MathF.Sqrt(q), 0f, want);
        // 電波塔は割れない: 体が脚に届く手前で止まる
        if (FlightCity.TowerStands(out float tx, out float tz))
        {
            float ax = tx - _px, az = tz - _pz, along = ax * _fx + az * _fz, side = ax * _fz - az * _fx, h = TowerGap * TowerGap - side * side;
            if (along > 0f && h > 0f) d = Math.Clamp(along - MathF.Sqrt(h), 0f, d);
        }
        return d;
    }

    // 避ける側が読む線: 突進の線の横へのずれ (符号つき)・前へどれだけ離れているか。線の上でなければ偽
    internal static bool Threat(float x, float z, float margin, out float side)
    {
        side = 0f;
        if (Now is not (Step.Charge or Step.Lock or Step.Dash)) return false;
        float dx = x - _px, dz = z - _pz, a = dx * _fx + dz * _fz;
        side = dx * _fz - dz * _fx;
        return a > 0f && a < _total + 520f && MathF.Abs(side) < HalfWidth + margin;
    }
    internal static float SideX => _fz;
    internal static float SideZ => -_fx;

    // 予告の線と、止まる所の輪 (Bloom の光の筋を借りる)。溜めるほど輪が先へ伸び、固まると明るくなる
    internal static bool Drawing => Now is Step.Charge or Step.Lock or Step.Dash;
    internal static void Draw(ref int rn)
    {
        float len = Now == Step.Dash ? _left : _total;
        float k = Now == Step.Charge ? 0.55f : 1f;
        float ex = _px + _fx * len, ez = _pz + _fz * len;
        // 線は進む向きに切り、それぞれ下の棟の屋上へ載せる (地面に置くと街の棟に隠れて見えない)
        const int Cuts = 5;
        float step = (len + 200f) / Cuts;
        for (int c = 0; c < Cuts; c++)
        {
            float a = c * step, mx = _px + _fx * (a + step * 0.5f), mz = _pz + _fz * (a + step * 0.5f);
            float y = Roof(mx, mz, HalfWidth);
            for (int i = -1; i <= 1; i += 2)
                Bloom.PutRay(ref rn, _px + _fx * a + _fz * i * HalfWidth, y, _pz + _fz * a - _fx * i * HalfWidth, _fx, 0f, _fz, step, 6f, k * 0.7f, 0);
        }
        const int N = 12;
        const float R = 190f;
        float seg = 2f * R * MathF.Sin(MathF.PI / N), ry = Roof(ex, ez, R);
        for (int i = 0; i < N; i++)
        {
            float a0 = i * 2f * MathF.PI / N, am = a0 + MathF.PI / N + MathF.PI / 2f;
            Bloom.PutRay(ref rn, ex + MathF.Cos(a0) * R, ry, ez + MathF.Sin(a0) * R, MathF.Cos(am), 0f, MathF.Sin(am), seg * 1.15f, 9f, k, 2);
        }
        // 低い所から見ても止まる所が分かるよう、細い筋を 1 本立てる (飛び出した後は化物の目の前を横切るので出さない)
        if (Now != Step.Dash) Bloom.PutRay(ref rn, ex, FlightCity.Ground, ez, 0f, 1f, 0f, 520f, 6f, k * 0.6f, 2);
    }

    private static float Roof(float x, float z, float r) => Math.Min(FlightCity.TopIn(x - r, z - r, x + r, z + r), FlightCity.Ground + 260f) + 8f;
}
