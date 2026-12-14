using System;

namespace MoreRolesPlus.Fx;

// 箱に巻き付いた根を剥がす時の動きと絵 (棺を開ける作業の窓が使う)。
// 根は「伸びない・曲げに粘る・重さのある」点の列で、箱・床・ほかの根にぶつかる。付け根から S までは箱に貼り付き、その先は自由に動く。
//   幹 1 本に枝と細い根毛が付く。枝は幹の付け根の所が剥がれると、一緒に離れる。根毛は剥がれた時に先がちぎれて残る
//   剥がれた所は、巻いていた時の曲がりを半分ほど覚えたまま (木の癖)
// 絵は 1 枚の網目にまとめ、細かい節ごとに手前の物ほど後に描く (深さを書くシェーダ無しで、根どうし・自分どうしの上下が合う)。
// 座標は場面の物: x = 箱の長手・y = 奥行き (奥が +)・z = 高さ。Unity の型には触らない (毎フレームの呼び出しを増やさない)
internal sealed class RootRig
{
    internal const int Main = 34;                                   // 幹の節の数 (点は +1)
    private const int Branches = 3, BranchN = 8, Hairs = 9, HairN = 3;
    private const int PerRoot = Main + 1 + Branches * BranchN + Hairs * HairN;
    private static readonly int[] Wide = { 2, 3, 5, 8 };            // 曲げの下限を見る幅 (節)
    private const float Bend = 0.082f;                              // 折れずに曲がれる半径
    private const int Cols = 4;                                     // 丸みを表す横の分け方
    private const int SegPerRoot = Main + Branches * BranchN + Hairs * HairN;
    private const int Splints = 8, Crumbs = 56;
    private const int SegV = 4 + 4 + (Cols + 1) * 2;                // 影・縁取り・表面
    private const float Lip = 0.13f;                                // 剥がれ口の手前で浮く幅 (長さの割合)
    private const float Gravity = 5.2f, Sub = 1f / 240f;

    // 見る向き (見下ろす角度) と光 (画面の左上の手前から)
    private readonly float _sin, _cos, _k;
    private readonly float _hx, _hy, _top;                          // 箱の半分の長さ・奥行き・上の面
    private const float Lx = -0.44f, Ly = 0.53f, Lz = 0.725f;

    private sealed class Strip
    {
        public int Root, Start, Count;                              // 点の番号の始まりと数
        public int Parent = -1;                                     // 枝の付け根 (幹の点)。幹は -1
        public float At;                                            // 付け根の割合
        public float R0, R1;                                        // 太さ (根元 → 先)
        public float U0, Uk;                                        // 樹皮の絵の始まりと進み
        public int Row;
        public bool Hair;
        public float Cut = 1f;                                      // 根毛の残っている割合
        public float[] D1, D2, D3;                                  // となり・1 つ飛ばし・2 つ飛ばしの元の距離
        public float[][] Min;                                       // Wide の数だけ先の点との最も近い距離 (これより急には曲がらない)
        public float G1, G2;                                        // 枝の角度を保つ、幹の前後の点までの距離
        public int Ga, Gb;
    }

    internal sealed class Root
    {
        internal float S = 1f, Strain, Crack;                       // まだ巻いている割合・張り具合・裂けかけ
        internal float Grow = 1f;                                   // 生えてきた割合
        internal bool Out, Gone, Held;
        internal float Hx, Hy, Hz;                                  // 掴んだ手
        internal int Cut = -1;                                      // ちぎれた節 (この点と次の点の間)
        internal float OutFor, Loose, Fade = 1f;
        internal float Let;                                         // 付け根までの残りが離れていく進み
        internal float Draw;                                        // ちぎれた残りが付け根の中へ引っ込んだ割合
        internal float Side = -1f;                                  // 剥がれた根が滑り落ちる側 (手前 -1・奥 1)
        internal bool Awake = true;
        internal float Mark;                                        // 跡の出ている割合 (1 = 根の通った所が全部)
        internal float Len;                                         // 長さ
    }

    internal readonly Root[] R;
    private readonly Strip[] _strips;
    private readonly int _n;
    private readonly float[] _x, _y, _z, _ox, _oy, _oz, _rx, _ry, _rz, _rad, _u;
    private readonly bool[] _free;
    private float _acc, _time;
    private readonly Random _rng;

    // 絵 (使う側が Unity の配列へ写す)
    internal readonly float[] V, Uv;                                // 点ごとに 2 つ
    internal readonly byte[] C;                                     // 点ごとに 4 つ
    internal readonly int[] Idx;
    internal readonly float[] MarkV, MarkUv;                        // 剥がれた跡 (蓋と一緒に動かすので別の網目)
    internal readonly byte[] MarkC;
    internal readonly int[] MarkIdx;
    // 前の絵から変わった物 (使う側が送り終えたら下ろす)
    internal bool UvNew = true, IdxNew = true, MarkNew = true;
    private readonly float[] _key;
    private readonly int[] _ord;
    private readonly int _segs;

    private struct Crumb { public float X, Y, Z, Vx, Vy, Vz, Size, Life, Rot, Spin; public byte Tone; }
    private readonly Crumb[] _crumbs = new Crumb[Crumbs];
    private int _nextCrumb;

    // 樹皮の絵の割り付け (縦): 4 段の樹皮・白い帯 (縁取り)・ぼけた帯 (影と跡)
    internal const float RowH = 0.2f, SolidV0 = 0.82f, SolidV1 = 0.88f, SoftV0 = 0.9f, SoftV1 = 0.995f;

    internal RootRig(int roots, float elevation, float scale, float halfX, float halfY, float top, int seed)
    {
        _sin = MathF.Sin(elevation);
        _cos = MathF.Cos(elevation);
        _k = scale;
        _hx = halfX; _hy = halfY; _top = top;
        _rng = new Random(seed);
        R = new Root[roots];
        _n = roots * PerRoot;
        _x = new float[_n]; _y = new float[_n]; _z = new float[_n];
        _ox = new float[_n]; _oy = new float[_n]; _oz = new float[_n];
        _rx = new float[_n]; _ry = new float[_n]; _rz = new float[_n];
        _rad = new float[_n]; _u = new float[_n];
        _free = new bool[_n];
        _strips = new Strip[roots * (1 + Branches + Hairs)];
        _segs = roots * SegPerRoot;
        int quads = roots * Splints + Crumbs, nv = _segs * SegV + quads * 4;
        V = new float[nv * 2]; Uv = new float[nv * 2]; C = new byte[nv * 4];
        Idx = new int[_segs * (6 + 6 + Cols * 6) + quads * 6];
        _key = new float[_segs * 2 + roots * Splints];
        _ord = new int[_key.Length];
        int mv = roots * (Main + 1) * 2;
        MarkV = new float[mv * 2]; MarkUv = new float[mv * 2]; MarkC = new byte[mv * 4];
        MarkIdx = new int[roots * Main * 6];
    }

    private float Rnd(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

    // 場面の点 → 窓の位置
    internal float Wx(float x) => x * _k;
    internal float Wy(float y, float z) => ((y + 0.005f) * _sin + (z - 0.12f) * _cos) * _k;
    // 窓の位置と高さ → 場面の奥行き
    internal float BackY(float wy, float z) => (wy / _k - (z - 0.12f) * _cos) / _sin - 0.005f;

    // ---- 組む ----

    // 道筋 (付け根 → 先の制御点 x,y,z の並び) から根を 1 本作る
    internal void Build(int i, float[] ctl, float r0, float r1, bool gone)
    {
        var root = R[i] = new Root { Out = gone, Gone = gone, Mark = gone ? 1f : 0f };
        int s0 = i * PerRoot, sb = i * (1 + Branches + Hairs);
        int nc = ctl.Length / 3;
        // 細かく刻んでから、同じ長さごとに点を置き直す
        const int fine = 400;
        var fx = new float[fine + 1]; var fy = new float[fine + 1]; var fz = new float[fine + 1]; var fl = new float[fine + 1];
        for (int q = 0; q <= fine; q++)
        {
            float u = q / (float)fine * (nc - 1);
            int a = Math.Min((int)u, nc - 2);
            float f = u - a;
            int p0 = Math.Max(a - 1, 0) * 3, p1 = a * 3, p2 = (a + 1) * 3, p3 = Math.Min(a + 2, nc - 1) * 3;
            fx[q] = Cat(ctl[p0], ctl[p1], ctl[p2], ctl[p3], f);
            fy[q] = Cat(ctl[p0 + 1], ctl[p1 + 1], ctl[p2 + 1], ctl[p3 + 1], f);
            fz[q] = Cat(ctl[p0 + 2], ctl[p1 + 2], ctl[p2 + 2], ctl[p3 + 2], f);
            if (q > 0) fl[q] = fl[q - 1] + Len(fx[q] - fx[q - 1], fy[q] - fy[q - 1], fz[q] - fz[q - 1]);
        }
        root.Len = fl[fine];
        var main = new Strip { Root = i, Start = s0, Count = Main + 1, R0 = r0, R1 = r1, Row = i % 4, U0 = 0.02f, Uk = 0.96f / Main };
        _strips[sb] = main;
        for (int k = 0, q = 0; k <= Main; k++)
        {
            float want = root.Len * k / Main;
            while (q < fine - 1 && fl[q + 1] < want) q++;
            float f = (want - fl[q]) / Math.Max(fl[q + 1] - fl[q], 1e-6f);
            int p = s0 + k;
            float u = k / (float)Main;
            _u[p] = u;
            // 節のある太さ。先はすっと細る
            float knot = 1f + 0.13f * MathF.Sin(k * 1.9f + i * 2.1f) * MathF.Sin(k * 0.73f + i);
            _rad[p] = (r0 + (r1 - r0) * u) * knot * (0.16f + 0.84f * MathF.Sqrt(Math.Min(1f, (1f - u) / 0.16f)));
            Put(p, fx[q] + (fx[q + 1] - fx[q]) * f, fy[q] + (fy[q + 1] - fy[q]) * f, fz[q] + (fz[q + 1] - fz[q]) * f);
            Settle(p);
        }
        Rest(main);
        Stiff(main);
    }

    // 幹が全部そろってから枝と根毛を生やす。ほかの根や枝に掛からない向きと長さを選ぶ
    internal void Grow()
    {
        for (int b = 0; b < Branches + Hairs; b++)
            for (int i = 0; i < R.Length; i++)
            {
                int sb = i * (1 + Branches + Hairs), start = i * PerRoot + Main + 1 + (b < Branches ? b * BranchN : Branches * BranchN + (b - Branches) * HairN);
                for (int t = 0; t < 40; t++)
                {
                    Sprout(i, b, sb + 1 + b, start, _strips[sb], t);
                    if (Clear(i, sb + 1 + b)) break;
                }
            }
    }

    // この枝が、ほかの根・先に生えた枝から離れているか
    private bool Clear(int i, int slot)
    {
        var s = _strips[slot];
        for (int o = 0; o < _strips.Length; o++)
        {
            var q = _strips[o];
            if (q == null || q == s || o == i * (1 + Branches + Hairs)) continue;
            for (int k = 0; k < s.Count; k++)
                for (int m = 0; m < q.Count; m++)
                {
                    int a = s.Start + k, c = q.Start + m;
                    if (Gap(a, c) < _rad[a] + _rad[c] + (q.Parent < 0 ? 0.016f : 0.011f)) return false;
                }
        }
        // 幹へ戻って重ならない
        for (int k = 2; k < s.Count; k++)
            for (int m = 0; m <= Main; m++)
                if (Gap(s.Start + k, i * PerRoot + m) < _rad[s.Start + k] + _rad[i * PerRoot + m]) return false;
        return true;
    }

    // 枝と根毛: 幹から斜め前へ出て、箱の面に沿って這う
    private void Sprout(int i, int b, int slot, int start, Strip main, int tries)
    {
        bool hair = b >= Branches;
        int n = hair ? HairN : BranchN;
        // 幹のどこから出るか (箱の上の面の範囲)
        int lo = 3, hi = Main - 4;
        float edge = hair ? 0.03f : 0.075f;
        while (lo < hi && (_rz[main.Start + lo] < _top || MathF.Abs(_ry[main.Start + lo]) > _hy - edge)) lo++;
        while (hi > lo && (_rz[main.Start + hi] < _top || MathF.Abs(_ry[main.Start + hi]) > _hy - edge)) hi--;
        float part = hair ? (b - Branches + 0.5f) / Hairs : (b + 0.5f) / Branches;
        int at = Math.Clamp(lo + (int)(part * (hi - lo) + Rnd(-0.8f, 0.8f)), lo, hi);
        int p = main.Start + at;
        float side = (b + i + tries) % 2 == 0 ? 1f : -1f, small = 1f - 0.016f * tries;
        float tx = _rx[p + 2] - _rx[p - 2], ty = _ry[p + 2] - _ry[p - 2], tz = _rz[p + 2] - _rz[p - 2], tl = Math.Max(Len(tx, ty, tz), 1e-5f);
        tx /= tl; ty /= tl;
        // 面の上で幹に直角な向き
        float qx = ty, qy = -tx, ql = Math.Max(MathF.Sqrt(qx * qx + qy * qy), 1e-5f);
        qx = qx / ql * side; qy = qy / ql * side;
        float ang = hair ? Rnd(0.5f, 1.25f) : Rnd(0.55f, 0.85f), step = (hair ? Rnd(0.014f, 0.024f) : Rnd(0.017f, 0.023f)) * small;
        float r0 = hair ? Rnd(0.0042f, 0.0066f) : _rad[p] * Rnd(0.46f, 0.58f), r1 = hair ? 0.0009f : 0.0022f;
        var s = new Strip
        {
            Root = i, Start = start, Count = n, Parent = p, At = at / (float)Main, R0 = r0, R1 = r1, Hair = hair,
            Row = (i + b + 1) % 4, U0 = Rnd(0.02f, 0.6f), Uk = step / 1.3f, Ga = p - 2, Gb = p + 2,
        };
        _strips[slot] = s;
        float x = _rx[p], y = _ry[p], z = _rz[p], bend = Rnd(-0.16f, 0.1f) * (hair ? 2f : 1f);
        for (int k = 0; k < n; k++)
        {
            float a = ang + bend * k + 0.1f * MathF.Sin(k * 1.7f + b * 2.3f), c = MathF.Cos(a), sn = MathF.Sin(a);
            x += (tx * c + qx * sn) * step;
            y += (ty * c + qy * sn) * step;
            int m = start + k;
            float u = (k + 1) / (float)n;
            _u[m] = u;
            _rad[m] = r0 + (r1 - r0) * u;
            // 面へ寝かせる (幹の太さの高さから、自分の太さの高さまで下りる)
            z += ((MathF.Abs(x) < _hx && MathF.Abs(y) < _hy ? _top : _top - 0.03f) + _rad[m] - z) * 0.5f;
            Put(m, x, y, z);
            Settle(m);
            x = _rx[m]; y = _ry[m]; z = _rz[m];
        }
        Rest(s);
        s.Ga = p - 2; s.Gb = p + 2;
        int tip = start + Math.Min(1, n - 1);
        s.G1 = Gap(tip, s.Ga); s.G2 = Gap(tip, s.Gb);
    }

    private void Put(int p, float x, float y, float z)
    {
        _x[p] = _ox[p] = _rx[p] = x;
        _y[p] = _oy[p] = _ry[p] = y;
        _z[p] = _oz[p] = _rz[p] = z;
    }

    // 元の姿が箱に食い込まないように面の外へ出す
    private void Settle(int p)
    {
        float z = _z[p];
        if (!Out(ref _x[p], ref _y[p], ref _z[p], _rad[p])) return;
        Put(p, _x[p], _y[p], _z[p] < _top ? z : _z[p]);
    }

    private void Rest(Strip s)
    {
        int n = s.Count;
        s.D1 = new float[n]; s.D2 = new float[n]; s.D3 = new float[n];
        for (int k = 0; k < n; k++)
        {
            int p = s.Start + k;
            if (k + 1 < n) s.D1[k] = Gap(p, p + 1);
            // 剥がれると癖が半分ほど抜ける: 巻いていた時の弦と、真っ直ぐな時の長さの間
            if (k + 2 < n) { float l = s.D1[k] + Gap(p + 1, p + 2); s.D2[k] = Mix(Gap(p, p + 2), l, 0.55f); }
            if (k + 3 < n) { float l = s.D1[k] + Gap(p + 1, p + 2) + Gap(p + 2, p + 3); s.D3[k] = Mix(Gap(p, p + 3), l, 0.55f); }
        }
    }

    private void Stiff(Strip s)
    {
        s.Min = new float[Wide.Length][];
        for (int w = 0; w < Wide.Length; w++)
        {
            var d = s.Min[w] = new float[s.Count];
            for (int k = 0; k + Wide[w] < s.Count; k++)
            {
                float l = 0f;
                for (int q = 0; q < Wide[w]; q++) l += s.D1[k + q];
                // 弧の長さ l を半径 Bend で曲げた時の弦 (半周より先は直径のまま)
                d[k] = Math.Min(Gap(s.Start + k, s.Start + k + Wide[w]), 2f * Bend * MathF.Sin(Math.Min(l / (2f * Bend), 1.5708f)));
            }
        }
    }

    private float Gap(int a, int b) => Len(_rx[a] - _rx[b], _ry[a] - _ry[b], _rz[a] - _rz[b]);
    private static float Len(float x, float y, float z) => MathF.Sqrt(x * x + y * y + z * z);
    private static float Mix(float a, float b, float t) => a + (b - a) * t;
    private static float Sat(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    private static float Cat(float a, float b, float c, float d, float t) =>
        0.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * t * t + (3f * b - a - 3f * c + d) * t * t * t);

    // ---- 使う側から ----

    // 元の道筋の点 (窓の位置)
    internal void Path(int i, int k, out float wx, out float wy)
    {
        int p = i * PerRoot + k;
        wx = Wx(_rx[p]);
        wy = Wy(_ry[p], _rz[p]);
    }

    private const int HoldAt = Main - 2;                            // 手が掴む節 (その先は手の外へ垂れる)

    internal void Tip(int i, out float wx, out float wy)
    {
        int p = i * PerRoot + HoldAt;
        wx = Wx(_x[p]);
        wy = Wy(_y[p], _z[p]);
    }

    // 手の位置 (窓の座標)。剥がれるほど高く持ち上がる
    internal void Hold(int i, float wx, float wy)
    {
        var r = R[i];
        r.Held = true;
        r.Awake = true;
        r.Hz = _top + 0.07f + 0.2f * Sat((1f - r.S) * 1.7f);
        r.Hx = wx / _k;
        r.Hy = BackY(wy, r.Hz);
    }

    internal void Drop(int i) => R[i].Held = false;

    // 剥がし終えた (付け根が抜ける)
    internal void Free(int i)
    {
        var r = R[i];
        if (r.Out) return;
        r.Out = true;
        r.OutFor = 0f;
        r.Let = r.S;
        r.Awake = true;
        r.Side = r.Hy > 0.05f ? 1f : -1f;
        Burst(i * PerRoot + Math.Clamp((int)(r.S * Main), 1, Main), 5, 0.5f);
    }

    // 引きちぎれた: 剥がれ口の少し先で切れ、手元の側は手に付いて跳ね、残りは力を失って剥がれ落ちる
    internal void Tear(int i)
    {
        var r = R[i];
        if (r.Out) return;
        r.Cut = Math.Clamp((int)(r.S * Main) + 2, 2, Main - 5);
        Free(i);
        int s0 = i * PerRoot, p = s0 + r.Cut;
        // 縮んでいた力が抜ける: 手元の側は手の方へ、残りは付け根の方へ跳ねる
        r.Let = r.S;
        float dx = r.Hx - _x[p], dy = r.Hy - _y[p], dz = r.Hz - _z[p], l = Math.Max(Len(dx, dy, dz), 1e-4f), kick = 1.7f * Sub;
        for (int k = r.Cut + 1; k <= Main; k++)
        {
            float f = kick * (1f - (k - r.Cut) / (float)(Main - r.Cut + 4));
            _ox[s0 + k] -= dx / l * f;
            _oy[s0 + k] -= dy / l * f;
            _oz[s0 + k] -= (dz / l + 0.5f) * f;
        }
        Burst(p, 16, 1.4f);
    }

    // 生え直す (付け根から伸びてくる)
    internal void Sprout(int i)
    {
        int s0 = i * PerRoot;
        for (int p = s0; p < s0 + PerRoot; p++)
        {
            _x[p] = _ox[p] = _rx[p];
            _y[p] = _oy[p] = _ry[p];
            _z[p] = _oz[p] = _rz[p];
        }
        for (int b = 0; b < 1 + Branches + Hairs; b++) _strips[i * (1 + Branches + Hairs) + b].Cut = 1f;
        float mark = R[i].Mark;
        R[i] = new Root { Grow = 0f, Len = R[i].Len, Mark = mark };
    }

    internal bool Busy
    {
        get
        {
            foreach (var r in R) if (r.Awake) return true;
            for (int i = 0; i < Crumbs; i++) if (_crumbs[i].Life > 0f) return true;
            return false;
        }
    }

    // ---- 動き ----

    internal void Step(float dt)
    {
        _time += dt;
        _acc = Math.Min(_acc + dt, 0.05f);
        for (int i = 0; i < R.Length; i++) Advance(i, dt);
        while (_acc >= Sub)
        {
            _acc -= Sub;
            for (int i = 0; i < R.Length; i++) if (R[i].Awake && !R[i].Gone) SubStep(i);
        }
        StepCrumbs(dt);
    }

    private void Advance(int i, float dt)
    {
        var r = R[i];
        if (r.Gone) { r.Awake = false; return; }
        if (r.Grow < 1f) { r.Grow = Math.Min(1f, r.Grow + dt / 1.6f); r.Mark = Math.Min(r.Mark, 1f - r.Grow); r.Awake = true; }
        if (r.Out)
        {
            r.OutFor += dt;
            // 残りの貼り付いている所が、口から付け根へ順に離れる
            if (r.Cut >= 0) { if (r.OutFor > 0.12f) r.Draw = Math.Min(1.15f, r.Draw + dt * (0.35f + 2.6f * r.Draw)); r.Let = Math.Min(r.Let, r.S * (1f - r.Draw)); }
            else if (r.Let > -0.1f) r.Let -= dt * 4f;
            r.Mark = Math.Max(r.Mark, 1f - Math.Max(r.Let, 0f));
            if (r.Held && r.OutFor > 1.1f) r.Held = false;
            if (!r.Held) r.Loose += dt;
            r.Fade = Sat((1.75f - r.Loose) / 0.45f);
            if (r.Fade <= 0f && (r.Cut < 0 || r.Draw >= 1.1f)) r.Gone = true;
        }
        else r.Mark = Math.Max(r.Mark, 1f - r.S);
        // 剥がれ口が節を越えるたびに、枝や根毛がちぎれて木屑がこぼれる
        float line = r.Out ? r.Let : r.S;
        int sb = i * (1 + Branches + Hairs);
        for (int b = 1 + Branches; b < 1 + Branches + Hairs; b++)
        {
            var s = _strips[sb + b];
            if (s.Cut >= 1f && line < s.At - 0.01f) { s.Cut = 0.55f; Burst(s.Start + 1, 2, 0.35f); }
            else if (!r.Out && s.Cut < 1f && line > s.At + 0.02f) s.Cut = Math.Min(1f, s.Cut + dt * 0.6f);
        }
        int tip = i * PerRoot + Main;
        if (!(MathF.Abs(_x[tip]) + MathF.Abs(_y[tip]) + MathF.Abs(_z[tip]) < 200f))
            for (int p = i * PerRoot; p < (i + 1) * PerRoot; p++) { _x[p] = _ox[p] = _rx[p]; _y[p] = _oy[p] = _ry[p]; _z[p] = _oz[p] = _rz[p]; }
        if (!r.Out && !r.Held && r.S >= 1f && r.Strain <= 0.001f && r.Grow >= 1f) r.Awake = !AtRest(i);
        else r.Awake = true;
    }

    private bool AtRest(int i)
    {
        int s0 = i * PerRoot;
        for (int p = s0; p < s0 + PerRoot; p += 2)
            if (MathF.Abs(_x[p] - _rx[p]) + MathF.Abs(_y[p] - _ry[p]) + MathF.Abs(_z[p] - _rz[p]) > 0.0012f) return false;
        return true;
    }

    private void SubStep(int i)
    {
        var r = R[i];
        int s0 = i * PerRoot, sb = i * (1 + Branches + Hairs);
        float line = r.Out ? r.Let : r.S;
        int front = Math.Clamp((int)(line * Main), 0, Main);
        // 張った時に剥がれ口の手前が引かれて浮く向き
        float px = 0f, py = 0f, pz = 0f;
        if (r.Strain > 0.01f && !r.Out)
        {
            int f = s0 + front;
            px = r.Hx - _rx[f]; py = r.Hy - _ry[f]; pz = r.Hz - _rz[f];
            float l = Math.Max(Len(px, py, pz), 1e-4f), m = 0.02f * r.Strain / l;
            px *= m; py *= m; pz = Math.Max(pz * m, 0.008f * r.Strain);
        }
        float glue = 1f - MathF.Exp(-Sub * 26f), damp = r.Out && !r.Held ? 0.9985f : 0.991f;
        for (int b = 0; b < 1 + Branches + Hairs; b++)
        {
            var s = _strips[sb + b];
            for (int k = 0; k < s.Count; k++)
            {
                int p = s.Start + k;
                float u = s.Parent < 0 ? _u[p] : s.At - 0.01f; // 枝は、付け根の幹が剥がれたら丸ごと離れる
                // ちぎれた残り (付け根の側) は、巻いていた道筋をたどって付け根の中へ縮む
                if (r.Cut >= 0 && s.Parent < 0 && k <= r.Cut)
                {
                    float at = k - r.Draw * (r.Cut + 1), c = Math.Max(at, 0f);
                    int q = Math.Min((int)c, Main - 1);
                    float f = c - q, g2 = 1f - MathF.Exp(-Sub * 40f), jump = 0.016f * MathF.Exp(-r.OutFor * 7f) * MathF.Sin(r.OutFor * 46f - k * 0.5f) * k / (r.Cut + 1f);
                    q += s.Start;
                    _ox[p] = _x[p]; _oy[p] = _y[p]; _oz[p] = _z[p];
                    _x[p] += (_rx[q] + (_rx[q + 1] - _rx[q]) * f + jump - _x[p]) * g2;
                    _y[p] += (_ry[q] + (_ry[q + 1] - _ry[q]) * f - _y[p]) * g2;
                    _z[p] += (_rz[q] + (_rz[q + 1] - _rz[q]) * f + MathF.Abs(jump) - 0.05f * Sat(-at) - _z[p]) * g2;
                    _free[p] = false;
                    continue;
                }
                bool free = u > line || line <= 0f || (r.Cut >= 0 && (s.Parent < 0 || s.Parent - s0 > r.Cut || r.Draw > 0f));
                _free[p] = free;
                // 剥がれ口のすぐ手前は、貼り付く力と曲がりの硬さが釣り合う所で浮く
                if (!free && r.S < 0.995f && !r.Out && s.Parent < 0 && u > line - Lip)
                {
                    float hold = (line - u) / Lip;
                    hold = 0.03f + 0.5f * hold * hold;
                    _ox[p] = _x[p]; _oy[p] = _y[p]; _oz[p] = _z[p];
                    _x[p] += (_rx[p] - _x[p]) * hold; _y[p] += (_ry[p] - _y[p]) * hold; _z[p] += (_rz[p] - _z[p]) * hold;
                    _free[p] = true;
                    continue;
                }
                if (!free)
                {
                    float near = u > line - 0.12f ? 1f - (line - u) / 0.12f : 0f;
                    near *= near;
                    _ox[p] = _x[p]; _oy[p] = _y[p]; _oz[p] = _z[p];
                    _x[p] += (_rx[p] + px * near - _x[p]) * glue;
                    _y[p] += (_ry[p] + py * near - _y[p]) * glue;
                    _z[p] += (_rz[p] + pz * near - _z[p]) * glue;
                    continue;
                }
                float vx = (_x[p] - _ox[p]) * damp, vy = (_y[p] - _oy[p]) * damp, vz = (_z[p] - _oz[p]) * damp;
                _ox[p] = _x[p]; _oy[p] = _y[p]; _oz[p] = _z[p];
                _x[p] += vx; _y[p] += vy; _z[p] += vz - Gravity * Sub * Sub;
                // 手を離れた根は箱の面を滑って縁から落ちる
                if (r.Loose > 1.25f) _z[p] -= 0.12f * Sub;
                if (r.Out && !r.Held && MathF.Abs(_y[p]) < _hy + 0.07f) _y[p] += r.Side * 4.2f * Sub * Sub;
                // 手を離した根は、剥がれ口に近い所から元の場所へ這い戻る
                if (!r.Out && !r.Held && u - line < 0.22f)
                {
                    float a = (1f - (u - line) / 0.22f) * 0.03f;
                    _x[p] += (_rx[p] - _x[p]) * a;
                    _y[p] += (_ry[p] - _y[p]) * a;
                    _z[p] += (_rz[p] - _z[p]) * a;
                }
            }
        }
        // 手: 根の長さより先へは行けない
        int h = s0 + HoldAt;
        float hx = 0f, hy = 0f, hz = 0f;
        if (r.Held)
        {
            float tx = r.Hx, ty = r.Hy, tz = r.Hz;
            if (!r.Out)
            {
                // まだ剥がれていない先は、少し浮くだけ
                int f = s0 + Math.Min(front, HoldAt - 1);
                float dx = tx - _x[f], dy = ty - _y[f], dz = tz - _z[f], l = Len(dx, dy, dz), max = Math.Max(HoldAt - front, 1f) * r.Len / Main * (0.985f + 0.012f * r.Strain);
                if (l > max) { float q = max / l; tx = _x[f] + dx * q; ty = _y[f] + dy * q; tz = _z[f] + dz * q; }
                // 張り詰めた根は震える
                if (r.Strain > 0.45f) { float w = MathF.Sin(_time * 83f) * 0.0035f * (r.Strain - 0.45f); tx += w; tz += w; }
            }
            float g = 1f - MathF.Exp(-Sub * 24f);
            hx = _ox[h] + (tx - _ox[h]) * g; hy = _oy[h] + (ty - _oy[h]) * g; hz = _oz[h] + (tz - _oz[h]) * g;
            _x[h] = hx; _y[h] = hy; _z[h] = hz;
        }
        for (int it = 0; it < 7; it++)
        {
            var main = _strips[sb];
            bool back = (it & 1) == 1;
            if (r.Held) { _x[h] += (hx - _x[h]) * 0.5f; _y[h] += (hy - _y[h]) * 0.5f; _z[h] += (hz - _z[h]) * 0.5f; }
            Links(main, main.D1, 1, 1f, back, r.Cut);
            Links(main, main.D2, 2, 0.5f, !back, r.Cut);
            Links(main, main.D3, 3, 0.34f, back, r.Cut);
            for (int w = 0; w < Wide.Length; w++) Links(main, main.Min[w], Wide[w], 0.7f, back, r.Cut, true);
        }
        // 手の先の垂れた所は、急に振っても伸びない
        if (r.Held) for (int k = HoldAt; k < Main; k++) Pull(s0 + k, s0 + k + 1, _strips[sb].D1[k], 1f, 0f);
        for (int b = 1; b < 1 + Branches + Hairs; b++)
        {
            var s = _strips[sb + b];
            if (!_free[s.Start + s.Count - 1]) continue;
            for (int it = 0; it < 3; it++)
            {
                // 付け根は幹に付いたまま。角度は幹の前後の点との距離で保つ
                Pull(s.Parent, s.Start, s.D1[0], 1f, 0.12f);
                int t = s.Start + Math.Min(1, s.Count - 1);
                if (Whole(s, r.Cut)) { Pull(s.Ga, t, s.G1, 0.85f, 0.06f); Pull(s.Gb, t, s.G2, 0.85f, 0.06f); }
                Links(s, s.D1, 1, 1f, false, -1);
                Links(s, s.D2, 2, 0.95f, false, -1);
                if (!s.Hair) Links(s, s.D3, 3, 0.8f, true, -1);
            }
        }
        for (int p = s0; p < s0 + PerRoot; p++)
        {
            if (!_free[p]) continue;
            if (Out(ref _x[p], ref _y[p], ref _z[p], _rad[p])) Rub(p, r.Out ? 0.012f : 0.3f);
        }
        // 終わった根はほかの根の下をくぐらせない (落ちる時も上を滑る)
        for (int o = 0; o < R.Length; o++)
            if (o != i && !R[o].Gone && !R[o].Out && R[o].Grow > 0.5f) Apart(i, o);
    }

    // 枝の付け根の前後の幹がつながっているか (ちぎれ目をまたぐ枝は角度を保たない)
    private bool Whole(Strip s, int cut) => cut < 0 || cut < (s.Ga - s.Root * PerRoot) || cut >= (s.Gb - s.Root * PerRoot);

    private void Links(Strip s, float[] d, int hop, float stiff, bool back, int cut, bool apart = false)
    {
        int n = s.Count - hop;
        for (int q = 0; q < n; q++)
        {
            int k = back ? n - 1 - q : q;
            if (cut >= 0 && k <= cut && k + hop > cut) continue;
            Pull(s.Start + k, s.Start + k + hop, d[k], stiff, 0.5f, apart);
        }
    }

    // 2 点の距離を元へ戻す。share = a が動く割合 (両方自由な時)
    private void Pull(int a, int b, float want, float stiff, float share, bool apart = false)
    {
        bool fa = _free[a], fb = _free[b];
        if (!fa && !fb) return;
        float dx = _x[b] - _x[a], dy = _y[b] - _y[a], dz = _z[b] - _z[a], l = Len(dx, dy, dz);
        if (l < 1e-6f || (apart && l >= want)) return;
        float m = (l - want) / l * stiff, wa = !fa ? 0f : !fb ? 1f : share, wb = !fb ? 0f : !fa ? 1f : 1f - share;
        dx *= m; dy *= m; dz *= m;
        _x[a] += dx * wa; _y[a] += dy * wa; _z[a] += dz * wa;
        _x[b] -= dx * wb; _y[b] -= dy * wb; _z[b] -= dz * wb;
    }

    // 箱と床の外へ押し出す
    private bool Out(ref float x, ref float y, ref float z, float r)
    {
        bool hit = false;
        float ax = _hx + r - MathF.Abs(x), ay = _hy + r - MathF.Abs(y), az = _top + r - z;
        if (ax > 0f && ay > 0f && az > 0f)
        {
            hit = true;
            if (az <= ax && az <= ay) z += az;
            else if (ay <= ax) y += y < 0f ? -ay : ay;
            else x += x < 0f ? -ax : ax;
        }
        if (z < r * 0.6f && !(MathF.Abs(x) < _hx && MathF.Abs(y) < _hy)) { z = r * 0.6f; hit = true; }
        return hit;
    }

    private void Rub(int p, float k)
    {
        _ox[p] += (_x[p] - _ox[p]) * k;
        _oy[p] += (_y[p] - _oy[p]) * k;
        _oz[p] += (_z[p] - _oz[p]) * k;
    }

    // 根 i の自由な点を、根 o の幹と枝の外へ出す (上へ逃がしやすくする)
    private void Apart(int i, int o)
    {
        int s0 = i * PerRoot, so = o * (1 + Branches + Hairs);
        for (int b = 0; b < 1 + Branches; b++)
        {
            var s = _strips[so + b];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int k = 0; k < s.Count; k += 2) { float v = _x[s.Start + k]; if (v < lo) lo = v; if (v > hi) hi = v; }
            lo -= 0.09f; hi += 0.09f;
            for (int p = s0; p < s0 + PerRoot - Hairs * HairN; p++)
            {
                if (!_free[p] || _x[p] < lo || _x[p] > hi) continue;
                for (int k = 0; k + 1 < s.Count; k++)
                {
                    int a = s.Start + k, c = a + 1;
                    float ex = _x[c] - _x[a], ey = _y[c] - _y[a], ez = _z[c] - _z[a];
                    float qx = _x[p] - _x[a], qy = _y[p] - _y[a], qz = _z[p] - _z[a];
                    float min = _rad[p] + _rad[a];
                    if (qx * qx + qy * qy + qz * qz > 0.0081f) continue;
                    float t = Sat((qx * ex + qy * ey + qz * ez) / Math.Max(ex * ex + ey * ey + ez * ez, 1e-8f));
                    qx -= ex * t; qy -= ey * t; qz -= ez * t;
                    float l = Len(qx, qy, qz);
                    if (l >= min) continue;
                    qz += 0.6f * min;
                    float n = Math.Max(Len(qx, qy, qz), 1e-5f), m = (min - l) / n;
                    _x[p] += qx * m; _y[p] += qy * m; _z[p] += qz * m;
                    Rub(p, 0.12f);
                }
            }
        }
    }

    // ---- 木屑 ----

    private void Burst(int p, int n, float speed)
    {
        for (int q = 0; q < n; q++)
        {
            ref var c = ref _crumbs[_nextCrumb];
            _nextCrumb = (_nextCrumb + 1) % Crumbs;
            float a = Rnd(0f, 6.283f), v = speed * Rnd(0.2f, 1f);
            c = new Crumb
            {
                X = _x[p] + Rnd(-0.01f, 0.01f), Y = _y[p] + Rnd(-0.01f, 0.01f), Z = _z[p] + 0.01f,
                Vx = MathF.Cos(a) * v * 0.6f, Vy = MathF.Sin(a) * v * 0.6f, Vz = Rnd(0.3f, 1f) * v + 0.25f,
                Size = Rnd(0.0035f, 0.0095f), Life = Rnd(0.7f, 1.3f), Rot = Rnd(0f, 6.28f), Spin = Rnd(-14f, 14f), Tone = (byte)Rnd(110f, 235f),
            };
        }
    }

    private void StepCrumbs(float dt)
    {
        for (int i = 0; i < Crumbs; i++)
        {
            ref var c = ref _crumbs[i];
            if (c.Life <= 0f) continue;
            c.Life -= dt;
            c.Vz -= Gravity * dt;
            c.X += c.Vx * dt; c.Y += c.Vy * dt; c.Z += c.Vz * dt;
            c.Rot += c.Spin * dt;
            if (!Out(ref c.X, ref c.Y, ref c.Z, c.Size * 0.5f)) continue;
            c.Vz = MathF.Abs(c.Vz) * 0.25f;
            c.Vx *= 0.5f; c.Vy *= 0.5f; c.Spin *= 0.4f;
        }
    }

    // ---- 絵 ----

    internal void Draw()
    {
        int v = 0, nk = 0;
        for (int i = 0; i < R.Length; i++)
        {
            int sb = i * (1 + Branches + Hairs);
            for (int b = 0; b < 1 + Branches + Hairs; b++) DrawStrip(_strips[sb + b], R[i], ref v, ref nk);
        }
        int splintV = v, splint0 = nk;
        for (int i = 0; i < R.Length; i++) DrawSplints(i, ref v, ref nk);
        Array.Sort(_key, _ord, 0, nk);
        int o = 0;
        // 影 → 奥の物から順に (縁取りと表面)
        for (int s = 0; s < _segs; s++) Quad(ref o, s * SegV);
        for (int q = 0; q < nk; q++)
        {
            int id = _ord[q];
            if (id >= _segs * 2) { Quad(ref o, splintV + (id - _segs * 2) * 4); continue; }
            int s = id >> 1, at = s * SegV;
            if ((id & 1) == 0) { Quad(ref o, at + 4); continue; }
            for (int c = 0; c < Cols; c++) Cell(ref o, at + 8 + c, Cols + 1);
        }
        for (int i = 0; i < Crumbs; i++) DrawCrumb(ref _crumbs[i], ref v, ref o);
        DrawMarks();
    }

    private void Quad(ref int o, int a) => Cell(ref o, a, 2);

    private void Cell(ref int o, int a, int row)
    {
        if (Idx[o] == a && Idx[o + 1] == a + row) { o += 6; return; }
        IdxNew = true;
        Idx[o++] = a; Idx[o++] = a + row; Idx[o++] = a + 1;
        Idx[o++] = a + 1; Idx[o++] = a + row; Idx[o++] = a + row + 1;
    }

    private void Vert(ref int v, float x, float y, float uu, float vv, byte r, byte g, byte b, float a)
    {
        int q = v * 2;
        V[q] = x; V[q + 1] = y;
        if (Uv[q] != uu || Uv[q + 1] != vv) { Uv[q] = uu; Uv[q + 1] = vv; UvNew = true; }
        q = v * 4;
        C[q] = r; C[q + 1] = g; C[q + 2] = b; C[q + 3] = (byte)(Sat(a) * 255f);
        v++;
    }

    // 節の端の姿 (窓の座標)
    private struct Node { public float X, Y, Nx, Ny, Tx, Ty, Tz, R, A, Pale, Lift, Sx, Sy, Sr, Sa, Sg, Wet, Snx, Sny; }

    private void DrawStrip(Strip s, Root r, ref int v, ref int nk)
    {
        int first = s.Parent < 0 ? 0 : -1, segs = s.Parent < 0 ? Main : s.Count;
        bool cutAt = r.Cut >= 0 && s.Parent < 0;
        int i0 = s.Root * PerRoot;
        for (int k = 0; k < segs; k++)
        {
            int a = first + k < 0 ? s.Parent : s.Start + first + k, b = s.Start + first + k + 1;
            int seg = v / SegV;
            bool sunk = r.Cut >= 0 && (s.Parent < 0 ? k < r.Cut && b - s.Start < r.Draw * (r.Cut + 1) : s.Parent - i0 <= r.Cut && s.Parent - i0 < r.Draw * (r.Cut + 1) + 1f);
            float shown = sunk ? 0f : s.Parent < 0 ? (r.Grow >= 1f ? 1f : Sat((r.Grow - _u[b]) * 9f)) : r.Grow >= 1f ? 1f : Sat((r.Grow - s.At - 0.08f) * 5f - _u[b]);
            if (s.Hair) shown *= _u[b] <= s.Cut + 0.02f ? 1f : 0f;
            if (r.Gone || shown <= 0f || (cutAt && k == r.Cut) || (_free[a] && _free[b] && Hidden(a, b)) || Off(a) || Off(b)) { Skip(ref v); continue; }
            int pa = s.Parent < 0 ? Math.Max(a - 1, s.Start) : k >= 2 ? a - 1 : k == 1 ? s.Parent : a;
            int nb = k + 1 < segs ? b + 1 : b;
            if (cutAt && k == r.Cut + 1) pa = a;
            if (cutAt && k + 1 == r.Cut) nb = b;
            Shape(a, pa, a, b, s, r, out var na);
            Shape(b, a, b, nb, s, r, out var nd);
            // 付け根の側の太さ (枝は幹の太さを引き継がない)
            if (s.Parent >= 0 && k == 0) { na.R = s.R0 * 1.25f; na.Sr = na.R; }
            if (s.Parent < 0 && r.Grow < 1f) { na.R *= Math.Max(0.12f, Sat((r.Grow - _u[a]) * 9f)); nd.R *= shown; }
            // 隣の節とつながらない急な折れでは、その節だけの向きを使う
            float sx = nd.X - na.X, sy = nd.Y - na.Y, sl = MathF.Sqrt(sx * sx + sy * sy);
            if (sl > 1e-5f)
            {
                float lx = -sy / sl, ly = sx / sl;
                // その時は端を少し延ばして、となりの節との間にすき間を作らない
                if (na.Nx * lx + na.Ny * ly < 0.3f) { na.Nx = lx; na.Ny = ly; na.X -= sx / sl * na.R * 0.45f; na.Y -= sy / sl * na.R * 0.45f; }
                if (nd.Nx * lx + nd.Ny * ly < 0.3f) { nd.Nx = lx; nd.Ny = ly; nd.X += sx / sl * nd.R * 0.45f; nd.Y += sy / sl * nd.R * 0.45f; }
            }
            float u0 = s.U0 + s.Uk * k, u1 = u0 + s.Uk;
            // 影 (光の反対へ、浮いているほど遠く薄く広く)
            if (na.Sg != nd.Sg || na.Snx * nd.Snx + na.Sny * nd.Sny < 0.2f) na.Sa = nd.Sa = 0f;
            if (s.Hair) { na.Sa /= 1f + na.Lift * 80f; nd.Sa /= 1f + nd.Lift * 80f; }
            Shadow(ref v, na); Shadow(ref v, nd);
            // 縁取り
            float w = s.Hair ? 0.011f : 0.0155f;
            Edge(ref v, na, w); Edge(ref v, nd, s.Parent >= 0 && k + 1 == segs ? w * 0.35f : w);
            Skin(ref v, na, s, u0); Skin(ref v, nd, s, u1);
            float depth = (-(_y[a] + _y[b]) * _cos + (_z[a] + _z[b]) * _sin) * 0.5f, rr = (_rad[a] + _rad[b]) * 0.5f;
            if (s.Parent >= 0) rr = s.R0;
            _key[nk] = depth - rr * 1.5f; _ord[nk++] = seg * 2;
            _key[nk] = depth + (s.Parent < 0 ? 0.0005f * _u[b] : -0.002f); _ord[nk++] = seg * 2 + 1;
        }
    }

    // 箱の後ろへ落ちて見えない所
    private bool Hidden(int a, int b) => Behind(a) && Behind(b);

    // 窓の枠の外 (枠の下に隠れる所で切る)
    internal float ClipX = 99f, ClipY = 99f;
    private bool Off(int p) => MathF.Abs(Wx(_x[p])) > ClipX - _rad[p] * _k || MathF.Abs(Wy(_y[p], _z[p])) > ClipY - _rad[p] * _k;

    private bool Behind(int p) => _y[p] > _hy && _z[p] < _top - 0.012f && MathF.Abs(_x[p]) < _hx && Wy(_y[p], _z[p]) < Wy(_hy, _top);

    private void Skip(ref int v)
    {
        Array.Clear(V, v * 2, SegV * 2);
        Array.Clear(C, v * 4, SegV * 4);
        v += SegV;
    }

    private void Shape(int p, int a, int m, int b, Strip s, Root r, out Node n)
    {
        n = default;
        n.X = Wx(_x[p]); n.Y = Wy(_y[p], _z[p]);
        // 見る向きの座標での接線 (x = 画面の右・y = 画面の上・z = 手前)
        float dx = _x[b] - _x[a], dy = _y[b] - _y[a], dz = _z[b] - _z[a], l = Math.Max(Len(dx, dy, dz), 1e-6f);
        n.Tx = dx / l; n.Ty = (dy * _sin + dz * _cos) / l; n.Tz = (dz * _sin - dy * _cos) / l;
        float t2 = MathF.Sqrt(n.Tx * n.Tx + n.Ty * n.Ty);
        if (t2 < 1e-4f) { n.Nx = 1f; n.Ny = 0f; } else { n.Nx = -n.Ty / t2; n.Ny = n.Tx / t2; }
        n.R = _rad[p] * _k * (1f - 0.1f * r.Strain);
        // 床やヘドロへ潜る所は消えていく
        bool floor = !(MathF.Abs(_x[p]) < _hx + 0.01f && MathF.Abs(_y[p]) < _hy + 0.01f);
        n.A = r.Fade * (floor ? Sat((_z[p] + 0.03f) * 70f) : 1f);
        n.Wet = floor && s.Parent < 0 && p - s.Start < 7 ? Sat(1.15f - _z[p] / 0.06f) : 0f;
        n.Wet = Math.Max(n.Wet, Sat(r.Loose - 0.95f) * 1.3f);
        if (n.Wet > 1f) n.Wet = 1f;
        // 裂けかけた所・ちぎれた口は中の白い木が見える
        if (s.Parent < 0)
        {
            int k = p - s.Start;
            if (r.Cut >= 0) { int d = k <= r.Cut ? r.Cut - k : k - r.Cut - 1; n.Pale = d == 0 ? 0.95f : d == 1 ? 0.3f : 0f; if (d == 0) n.R *= 0.72f; }
            else if (r.Crack > 0f) { float d = k - (r.S * Main + 2.5f); n.Pale = r.Crack * MathF.Exp(-d * d / 2.2f) * 0.8f; }
        }
        float ground = MathF.Abs(_x[p]) < _hx && MathF.Abs(_y[p]) < _hy + 0.004f ? _top : 0f;
        float lift = Math.Max(0f, _z[p] - ground - _rad[p]);
        n.Lift = lift;
        Cast(p, ground, out n.Sx, out n.Sy);
        Cast(a, ground, out float ax, out float ay);
        Cast(b, ground, out float bx, out float by);
        float sx = bx - ax, sy = by - ay, sl = MathF.Sqrt(sx * sx + sy * sy);
        if (sl < 0.012f) { n.Snx = n.Nx; n.Sny = n.Ny; } else { n.Snx = -sy / sl; n.Sny = sx / sl; }
        n.Sg = ground;
        if (ground <= 0f && _y[p] > 0f && MathF.Abs(n.Sx) < Wx(_hx) && n.Sy < Wy(_hy, _top) + 0.05f) lift = 99f;
        n.Sr = n.R * (1.4f + Math.Min(lift, 0.3f) * 2.6f);
        n.Sa = 0.62f * n.A / (1f + lift * 11f);
    }

    private void Cast(int p, float ground, out float x, out float y)
    {
        float lift = Math.Max(0f, _z[p] - ground - _rad[p]);
        x = Wx(_x[p] + lift * 0.42f + _rad[p] * 0.35f);
        y = Wy(_y[p] - lift * 0.4f - _rad[p] * 0.55f, ground);
    }

    private void Shadow(ref int v, in Node n)
    {
        float nx = n.Snx, ny = n.Sny;
        Vert(ref v, n.Sx + nx * n.Sr, n.Sy + ny * n.Sr, 0.5f, SoftV0, 10, 7, 14, n.Sa);
        Vert(ref v, n.Sx - nx * n.Sr, n.Sy - ny * n.Sr, 0.5f, SoftV1, 10, 7, 14, n.Sa);
    }

    private void Edge(ref int v, in Node n, float w)
    {
        float r = n.R + w;
        Vert(ref v, n.X + n.Nx * r, n.Y + n.Ny * r, 0.5f, SolidV0, 18, 10, 24, n.A);
        Vert(ref v, n.X - n.Nx * r, n.Y - n.Ny * r, 0.5f, SolidV1, 18, 10, 24, n.A);
    }

    private static readonly float[] ColSin = { 1f, 0.7071f, 0f, -0.7071f, -1f }, ColCos = { 0f, 0.7071f, 1f, 0.7071f, 0f };

    private void Skin(ref int v, in Node n, Strip s, float u)
    {
        // 手前を向く面の向き (接線に直角)
        float w = MathF.Sqrt(Math.Max(1f - n.Tz * n.Tz, 1e-3f)), fx = -n.Tx * n.Tz / w, fy = -n.Ty * n.Tz / w, fz = w;
        float v0 = s.Row * RowH + 0.004f, vh = RowH - 0.008f;
        for (int c = 0; c <= Cols; c++)
        {
            float sn = ColSin[c], cs = ColCos[c];
            float d = (n.Nx * sn + fx * cs) * Lx + (n.Ny * sn + fy * cs) * Ly + fz * cs * Lz;
            float lit = 0.3f + 0.72f * Math.Max(0f, d) + 0.16f * MathF.Pow(Math.Max(0f, d), 12f);
            // 濡れた焦げ茶。裂け口は白木
            float cr = Mix(0.86f, 1.5f, n.Pale), cg = Mix(0.78f, 1.42f, n.Pale), cb = Mix(0.74f, 1.22f, n.Pale);
            if (n.Wet > 0f) { cr = Mix(cr, 0.2f, n.Wet); cg = Mix(cg, 0.33f, n.Wet); cb = Mix(cb, 0.25f, n.Wet); }
            Vert(ref v, n.X + n.Nx * n.R * sn, n.Y + n.Ny * n.R * sn, u, v0 + vh * (0.5f - 0.5f * sn), B(lit * cr), B(lit * cg), B(lit * cb), n.A);
        }
    }

    private static byte B(float f) => (byte)(Sat(f) * 255f);

    // ちぎれた口のささくれ (両側に 4 本ずつ)
    private void DrawSplints(int i, ref int v, ref int nk)
    {
        var r = R[i];
        for (int q = 0; q < Splints; q++)
        {
            int at = v;
            if (r.Cut < 0 || r.Gone) { Array.Clear(V, v * 2, 8); Array.Clear(C, v * 4, 16); v += 4; continue; }
            bool far = q >= Splints / 2;
            int p = i * PerRoot + r.Cut + (far ? 1 : 0), o = far ? p + 1 : p - 1, e = q % (Splints / 2);
            float x = Wx(_x[p]), y = Wy(_y[p], _z[p]), dx = x - Wx(_x[o]), dy = y - Wy(_y[o], _z[o]), l = Math.Max(MathF.Sqrt(dx * dx + dy * dy), 1e-5f);
            dx /= l; dy /= l;
            float rr = _rad[p] * _k * 0.72f, off = (e - 1.5f) / 1.5f * 0.62f, ln = rr * (1.0f + 1.3f * MathF.Abs(MathF.Sin(q * 2.7f + i))), bend = off * 0.5f;
            float bx = x - dy * rr * off - dx * rr * 0.3f, by = y + dx * rr * off - dy * rr * 0.3f, hw = rr * 0.3f;
            float ex = x - dy * (rr * off + ln * bend) + dx * ln, ey = y + dx * (rr * off + ln * bend) + dy * ln;
            byte t = (byte)(200 + e * 14);
            float vv = (i % 4) * RowH;
            Vert(ref v, bx - dy * hw, by + dx * hw, 0.3f + 0.1f * e, vv + 0.06f, t, (byte)(t - 18), (byte)(t - 60), r.Fade);
            Vert(ref v, bx + dy * hw, by - dx * hw, 0.3f + 0.1f * e, vv + 0.12f, t, (byte)(t - 18), (byte)(t - 60), r.Fade);
            Vert(ref v, ex, ey, 0.33f + 0.1f * e, vv + 0.07f, 255, 240, 200, r.Fade);
            Vert(ref v, ex, ey, 0.33f + 0.1f * e, vv + 0.11f, 255, 240, 200, r.Fade);
            _key[nk] = -_y[p] * _cos + _z[p] * _sin + 0.004f;
            _ord[nk++] = _segs * 2 + i * Splints + q;
            _ = at;
        }
    }

    private void DrawCrumb(ref Crumb c, ref int v, ref int o)
    {
        int at = v;
        if (c.Life <= 0f) { Array.Clear(V, v * 2, 8); Array.Clear(C, v * 4, 16); v += 4; Quad(ref o, at); return; }
        float x = Wx(c.X), y = Wy(c.Y, c.Z), s = c.Size * _k, cs = MathF.Cos(c.Rot) * s, sn = MathF.Sin(c.Rot) * s, a = Sat(c.Life * 4f);
        byte t = c.Tone, g = (byte)(t * 0.86f), b = (byte)(t * 0.72f);
        Vert(ref v, x - cs - sn * 0.4f, y - sn + cs * 0.4f, 0.2f, 0.05f, t, g, b, a);
        Vert(ref v, x - cs + sn * 0.4f, y - sn - cs * 0.4f, 0.2f, 0.13f, t, g, b, a);
        Vert(ref v, x + cs - sn * 0.4f, y + sn + cs * 0.4f, 0.22f, 0.05f, t, g, b, a);
        Vert(ref v, x + cs + sn * 0.4f, y + sn - cs * 0.4f, 0.22f, 0.13f, t, g, b, a);
        Quad(ref o, at);
    }

    // 根の通っていた所に残る、湿った土の跡 (箱の上の面だけ)
    private void DrawMarks()
    {
        int v = 0, o = 0;
        for (int i = 0; i < R.Length; i++)
        {
            int s0 = i * PerRoot;
            for (int k = 0; k <= Main; k++)
            {
                int p = s0 + k, a = Math.Max(p - 1, s0), b = Math.Min(p + 1, s0 + Main);
                float dx = Wx(_rx[b]) - Wx(_rx[a]), dy = Wy(_ry[b], _rz[b]) - Wy(_ry[a], _rz[a]), l = Math.Max(MathF.Sqrt(dx * dx + dy * dy), 1e-5f);
                float r = _rad[p] * _k * (0.95f + 0.25f * MathF.Sin(k * 2.3f + i)), x = Wx(_rx[p]), y = Wy(_ry[p], _top);
                bool on = MathF.Abs(_ry[p]) < _hy - 0.004f && _rz[p] > _top - 0.01f;
                float al = on ? Sat((R[i].Mark - (1f - _u[p])) * 14f) * (0.36f + 0.06f * MathF.Sin(k * 1.3f + i * 2f)) : 0f;
                MarkVert(ref v, x - dy / l * r, y + dx / l * r, SoftV0, al);
                MarkVert(ref v, x + dy / l * r, y - dx / l * r, SoftV1, al);
                if (k == Main) continue;
                int q = v - 2;
                MarkIdx[o++] = q; MarkIdx[o++] = q + 2; MarkIdx[o++] = q + 1;
                MarkIdx[o++] = q + 1; MarkIdx[o++] = q + 2; MarkIdx[o++] = q + 3;
            }
        }
    }

    private void MarkVert(ref int v, float x, float y, float vv, float a)
    {
        MarkV[v * 2] = x; MarkV[v * 2 + 1] = y;
        MarkUv[v * 2] = 0.5f; MarkUv[v * 2 + 1] = vv;
        byte al = (byte)(Sat(a) * 255f);
        if (MarkC[v * 4 + 3] != al) MarkNew = true;
        MarkC[v * 4] = 52; MarkC[v * 4 + 1] = 40; MarkC[v * 4 + 2] = 24; MarkC[v * 4 + 3] = al;
        v++;
    }

    // 確かめ用: 一番遠い点の座標と、となりの点との距離の伸び (元の何倍か)
    internal float Worst(out float stretch, out string at)
    {
        at = "";
        float far = 0f;
        stretch = 0f;
        for (int p = 0; p < _n; p++) far = Math.Max(far, Math.Max(MathF.Abs(_x[p]), Math.Max(MathF.Abs(_y[p]), MathF.Abs(_z[p]))));
        foreach (var s in _strips)
        {
            if (R[s.Root].Gone) continue;
            for (int k = 0; k + 1 < s.Count; k++)
            {
                if (s.Parent < 0 && k == R[s.Root].Cut) continue;
                int p = s.Start + k;
                float l = Len(_x[p] - _x[p + 1], _y[p] - _y[p + 1], _z[p] - _z[p + 1]) / s.D1[k];
                if (l > stretch) { stretch = l; at = $"root {s.Root} {(s.Parent < 0 ? "main" : s.Hair ? "hair" : "branch")} {k} cut={R[s.Root].Cut}"; }
            }
        }
        return far;
    }

    internal string Describe(int i)
    {
        var r = R[i];
        return r.Gone ? "x" : $"{r.S:0.00}~{r.Strain:0.0}{(r.Held ? "h" : "")}{(r.Out ? $" out{r.OutFor:0.0}" : "")}{(r.Grow < 1f ? $" g{r.Grow:0.0}" : "")}";
    }
}
