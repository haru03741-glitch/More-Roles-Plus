using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物の突進: 根を引き抜き、体の向いている方へ街を割って滑り、また根を張る。
//   ボタンを押している間 = 溜め (長いほど遠くへ)・離す = 狙いが固まり (Lock)・突進 (Dash)・根を張り直す隙 (Land)。
// 危険と見返り: 溜め始めから根を張り終えるまで (Open) は、離れた弾もよく効き、傷が増える。目を撃たれると溜めが半分こぼれる。
//   離れるための突進は、減らされるはずの遠い弾を満額より重く受けるので、逃げ続けても得にならない。
// 進む速さは船の加速より速いが、線は固まってから動くので、離れているほど横へ抜けられる。
// 位置は、自分の化物なら C++ (FlightNative.Drive)、練習戦の相手の化物なら Spar が Vel を積んで動かす。
// 本番の戦い: 化物の人が段の変わり目ごとに全員へ知らせ (Battle.Lunge)、位置は状態の電文で届く。
//   ホストは知らせの控えから傷の倍率を決め、席の人は控えから予告を出し、当たりを自分の画面で決めてホストへ申告する
//   (化物の人の画面で決めると、席の人にはまだ離れて見える化物に当てられる)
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
    private const float ChargeTurn = 0.6f, ShipR = 22f, MinDist = 60f, BrakeDist = 90f, BrakeMin = 0.25f, TouchSlack = 14f;
    private const float TowerGap = 360f; // 電波塔の脚の台の角 (193) + 化物の胴
    private static readonly float[] DmgK = { 1f, 1.2f, 1.4f };

    internal static Step Now { get; private set; }
    internal static bool Usable => Enabled && Arena.MonsterRooted && (Spar.On || (Battle.Active && Battle.LocalIsAbyss));
    internal static bool Busy => Now != Step.None;
    // 根が抜けている (傷が増える)。本番の戦いでは、3D の外にいるホストも知らせの控えから同じに決める
    internal static bool Open => Spar.On ? Now != Step.None : NotedStep != Step.None;
    private static bool Own => Spar.On ? !Spar.Pilot : Battle.LocalIsAbyss; // 自分が化物 (音は真ん中から・カメラが揺れる)
    internal static bool Moving => Now == Step.Dash;
    internal static Vector3 Vel { get; private set; }
    internal static int Casts { get; private set; } // 溜め始めた回数 (避ける側が新しい突進に気づく印)
    internal static int Hits, Crushed;              // 確認用
    internal static bool Ready => Usable && Now == Step.None && FlightWire.Mono() >= _ready;

    private static double _at, _ready, _forceUntil;
    private static float _left, _total, _charge, _ripAcc, _px, _py, _pz, _fx, _fz = 1f;
    private static bool _prev, _hit, _driving;
    private static readonly System.Collections.Generic.HashSet<int> Broken = new(); // この突進で割った棟 (本番は崩れがホストから配られるまで立ったまま)
    private static Vector3? _home; // 本番の戦い: 最後に根を張った所 (化物の人が 3D へ入り直した時に出る所)
    internal static Vector3 Home => _home ?? Battle.NestPos;

    // ---- 本番の戦い: 全員が持つ、知らせの控え ----
    private static Step _nStep;
    private static double _nAt, _nLockAt = -1e9;
    private static float _nDir, _nDist;
    private static bool _nHit, _nOk;
    private static readonly double[] StepMax = { 0, HoldMax + 1.5, 2.0, 5.0, 2.5 }; // 次の知らせが届かなくても、この秒で終わった扱い
    private const float HoldMax = 3f; // 溜め切ってもこれより長くは持てない (勝手に飛び出す)
    internal static Step NotedStep => _nStep != Step.None && FlightWire.Mono() - _nAt <= StepMax[(int)_nStep] ? _nStep : Step.None;

    // 化物の人の知らせを控える (全員)。確かめは送り手だけ (Battle)
    internal static void Note(byte step, ushort dir, ushort dist)
    {
        if (step > (byte)Step.Land) return;
        double now = FlightWire.Mono();
        _nStep = (Step)step;
        _nAt = now;
        if (_nStep == Step.Charge) { if (!Own) Casts++; }
        else if (_nStep == Step.Lock)
        {
            _nDir = dir / 65536f * 2f * MathF.PI;
            _nDist = Math.Min((float)dist, Far);
            // 待ちより早い突進は当たりを数えない (電文の揺れの分だけ短く見る)
            _nOk = now - _nLockAt >= Wait * 0.8;
            _nLockAt = now;
            _nHit = false;
        }
    }

    // ホスト: 席の人の「当たった」を、今の突進で 1 回だけ通す
    internal static bool HostTakeHit()
    {
        var st = NotedStep;
        // 席の画面の化物は遅れて動くので、根を張り直した後も少しの間は当たりうる
        if (_nHit || !_nOk || st is not (Step.Dash or Step.Land)) return false;
        _nHit = true;
        return true;
    }

    internal static float DmgAt(int stage) => Dmg * DmgK[Math.Clamp(stage, 0, 2)];

    private static void Say(Step step)
    {
        if (Spar.On || !Battle.Active) return;
        float a = MathF.Atan2(_fx, _fz) / (2f * MathF.PI);
        Battle.SendLunge((byte)step, (ushort)((int)MathF.Round((a - MathF.Floor(a)) * 65536f) & 0xFFFF), (ushort)Math.Clamp((int)MathF.Round(_total), 0, 65535));
    }

    // 時戻し: 次に出せるまでの残り秒と、根を張っている所
    internal static float WaitLeft
    {
        get => (float)Math.Max(0.0, _ready - FlightWire.Mono());
        set => _ready = FlightWire.Mono() + value;
    }
    internal static void SetHome(Vector3? at) => _home = at;

    // 3D を出た: 手元の動きを止める (化物の人が突進の途中で出たら、全員にも終わりを知らせる)
    internal static void OnArenaExit()
    {
        if (Now != Step.None && Battle.Active && Battle.LocalIsAbyss) Say(Step.None);
        Halt();
        _driving = false; // C++ の場ごと消える
    }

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
        _charge = _left = _total = _ripAcc = FovAdd = LookK = 0f;
        Casts = Hits = Crushed = 0;
        _nStep = Step.None; _nLockAt = -1e9; _nHit = _nOk = false;
        _home = null;
        Broken.Clear();
    }

    // 目を撃たれた: 溜めが半分こぼれる。押した突進は必ず出す (根が抜けている間は傷も増えるので、消すと罰が重なる)
    internal static void Flinch()
    {
        if (Now != Step.Charge) return;
        _at = FlightWire.Mono() - Math.Min(_charge, TFar) * 0.5f;
        FlightSound.Lunge(4, _px, _py, _pz, Own);
    }

    // 毎フレーム (Monster.TickLocal から)。down = 突進のボタン・blocked = ほかの技の途中で始められない
    internal static void Tick(IntPtr world, int local, bool down, bool blocked, ref FlightNative.Input input, float dt)
    {
        double now = FlightWire.Mono();
        if (!Usable)
        {
            // 突進の途中で戦いが終わった時も、C++ に入れた速さを必ず 0 へ戻す
            Now = Step.None;
            if (_driving) Stop(world, local);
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
                    Say(Step.Charge);
                    Casts++;
                    FlightSound.Lunge(0, _px, _py, _pz, Own);
                }
                else if (down && !_prev) FlightSound.Lunge(4, _px, _py, _pz, Own);
                break;
            case Step.Charge:
                _charge = t;
                input.Yaw *= ChargeTurn;
                _total = Reach(DistOf(_charge));
                if (t > HoldMax) down = false;
                if (!down && _total < MinDist)
                {
                    // 場の端か電波塔の前で、その向きへは進めない: 隙も待ちも取らずに解ける
                    Now = Step.None;
                    Say(Step.None);
                    FlightSound.Lunge(4, _px, _py, _pz, Own);
                }
                else if (!down)
                {
                    Now = Step.Lock; _at = now;
                    Say(Step.Lock);
                    FlightSound.Lunge(1, _px, _py, _pz, Own);
                }
                break;
            case Step.Lock:
                input.Yaw = 0f;
                if (t >= LockSec)
                {
                    _left = _total;
                    _at = now;
                    _ripAcc = 0f;
                    Broken.Clear();
                    Now = Step.Dash;
                    Say(Step.Dash);
                    FlightSound.Lunge(2, _px, _py, _pz, Own);
                    if (Own) MonsterQuake.Kick(1f);
                }
                break;
            case Step.Dash:
                input.Yaw = 0f;
                Dash(world, local, dt);
                break;
            case Step.Land:
                input.Yaw *= 0.3f;
                if (t >= LandSec) { Now = Step.None; Say(Step.None); _ready = now + Wait; }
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
        if (!Spar.Pilot) { float* d = stackalloc float[3] { vel.x, 0f, vel.z }; FlightNative.Drive(world, local, d); _driving = true; }
        // 進む先の棟を割る。崩した高さの分だけ手前で止まる
        Vector3 from;
        from.x = _px; from.y = _py; from.z = _pz;
        Crushed += FlightCity.Crush(_px + _fx * CrushAhead, _pz + _fz * CrushAhead, CrushR, from, 30f, 3, Broken, out float tall);
        _left = Math.Max(0f, _left - tall * HeightCost);
        // 根が路面を割って進む跡
        Rip(move);
        if (Spar.On) Touch(world);
        if (_left > 0.5f) return;
        Now = Step.Land;
        _at = FlightWire.Mono();
        Stop(world, local);
        Say(Step.Land);
        if (!Spar.On) { Vector3 h; h.x = _px; h.y = _py; h.z = _pz; _home = h; }
        FlightSound.Lunge(3, _px, _py, _pz, Own);
        if (Own) MonsterQuake.Kick(1.3f);
        LandRip();
    }

    // 根が路面を割って進む跡 (move = 進んだ量)
    private static void Rip(float move)
    {
        _ripAcc += move;
        if (_ripAcc < 34f) return;
        _ripAcc = 0f;
        for (int i = -1; i <= 1; i++)
            Arena.CineRip(_px + _fx * 90f - _fz * i * 105f, FlightCity.Ground, _pz + _fz * 90f + _fx * i * 105f, _fx, 0f, _fz, i == 0 ? 2.2f : 1.5f);
    }

    // 根を張り直した所のまわりがめくれる
    private static void LandRip()
    {
        for (int i = 0; i < 8; i++)
        {
            float a = i * (MathF.PI / 4f), c = MathF.Cos(a), n = MathF.Sin(a);
            Arena.CineRip(_px + c * 150f, FlightCity.Ground, _pz + n * 150f, c, 0f, n, 1.8f);
        }
    }

    // 席の人の画面 (毎フレーム・Monster.TickLocal から): 知らせの控えと、状態で届く化物の位置から、予告・跡・当たりを出す
    internal static void TickForeign(IntPtr world)
    {
        var st = NotedStep;
        if (st == Step.None && Now == Step.None) return;
        float* s = stackalloc float[10];
        if (!Arena.SlotState(Arena.SlotOf(Battle.AbyssId), s)) { Now = Step.None; return; }
        float mx = s[0] - _px, mz = s[2] - _pz;
        _px = s[0]; _py = s[1]; _pz = s[2];
        float t = (float)(FlightWire.Mono() - _nAt);
        bool turned = st != Now;
        Now = st;
        _at = _nAt;
        if (turned && st == Step.Charge) _hit = false;
        switch (st)
        {
            case Step.Charge:
                float fx = 2f * (s[6] * s[8] + s[9] * s[7]), fz = 1f - 2f * (s[6] * s[6] + s[7] * s[7]), l = MathF.Sqrt(fx * fx + fz * fz);
                if (l > 1e-4f) { _fx = fx / l; _fz = fz / l; }
                _charge = t;
                _total = Reach(DistOf(_charge));
                if (turned) FlightSound.Lunge(0, _px, _py, _pz, false);
                break;
            case Step.Lock:
                if (turned)
                {
                    _hit = false;
                    _fx = MathF.Sin(_nDir); _fz = MathF.Cos(_nDir);
                    _total = _left = _nDist;
                    _ripAcc = 0f;
                    FlightSound.Lunge(1, _px, _py, _pz, false);
                }
                break;
            case Step.Dash:
                _left = Math.Max(0f, _left - MathF.Sqrt(mx * mx + mz * mz));
                Rip(MathF.Sqrt(mx * mx + mz * mz));
                Touch(world);
                if (turned) FlightSound.Lunge(2, _px, _py, _pz, false);
                break;
            case Step.Land:
                // 状態は遅れて届くので、体はもう少し進む
                if (t < 0.6f) { Rip(MathF.Sqrt(mx * mx + mz * mz)); Touch(world); }
                if (turned) { FlightSound.Lunge(3, _px, _py, _pz, false); LandRip(); }
                break;
        }
    }

    // 船との当たり: 線の幅の中で、見えている体が船に届いた時に 1 回
    private static void Touch(IntPtr world)
    {
        if (_hit) return;
        float x, y, z;
        if (Spar.On) { if (!Spar.BotState(out x, out y, out z, out _, out _, out _)) return; }
        else { var sp = Arena.LocalShipPos; x = sp.x; y = sp.y; z = sp.z; }
        float dx = x - _px, dz = z - _pz, a = dx * _fx + dz * _fz, b = dx * _fz - dz * _fx, h = y - _py;
        if (a < 0f || a > 450f || MathF.Abs(b) > HalfWidth + ShipR || h < -340f || h > 330f) return;
        // 線の幅の中でも、見えている体が船に届くまでは当たらない (体に押される船は表面のすぐ外にいるので、少し広く見る)
        float* c = stackalloc float[3] { x, y, z };
        int slot = !Spar.On ? Arena.SlotOf(Battle.AbyssId) : Spar.Pilot ? Spar.Slot : Arena.LocalSlot;
        // 自分で操る船は、船首でも翼でも触れた瞬間に当たる。中心からの近さだけで見ると、船首を押されたまま運ばれて当たりが遅れる
        bool hull = (!Spar.On || Spar.Pilot) && FlightNative.BodyTouching(world, Arena.LocalSlot) != 0;
        if (slot < 0 || (!hull && FlightNative.BodyNear(world, slot, c, ShipR + TouchSlack, null) <= 0f)) return;
        _hit = true;
        if (!Spar.On) { Battle.LungeTouched(); return; }
        if (!Spar.LungeHit(DmgAt(Battle.MonsterStage))) return;
        Hits++;
        Rites.Feed(1.5f);
    }

    // 突進に当たった船 (x, y, z) を飛ばす向き: 進む先へ押されながら、線の外と上へはね上がる。
    // 化物の中心から離れる向きだけで飛ばすと、突進の方が速いのですぐ追いつかれ、体に張り付いて見える
    internal static bool ThrowDir(float x, float y, float z, out float dx, out float dy, out float dz)
    {
        float px = x - _px, pz = z - _pz, b = px * _fz - pz * _fx;
        float side = b >= 0f ? 1f : -1f;
        dx = _fx + _fz * side * 0.8f; dy = y < _py - 60f ? 0.3f : 0.5f; dz = _fz - _fx * side * 0.8f;
        float l = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        dx /= l; dy /= l; dz /= l;
        return _fx * _fx + _fz * _fz > 0.5f;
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
        if (!_driving || world == IntPtr.Zero) return;
        _driving = false;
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
