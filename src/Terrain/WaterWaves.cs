using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Native;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 水面の波 (自分の画面の絵だけ。水の量と流れの計算には影響しない)。
// カメラの周りの升で波の式を解き (native/src/water_waves.cpp)、水面の傾きを絵にしてシェーダ MRP/Water へ渡す。
// 波の元 = 歩く人が押しのける水・落ちた滴・滝の着地・爆発。波は壁と家具で跳ね返り、浅い所ほど遅く進む。
// 元が無くなって平らに戻ったら、次の元が来るまで計算も絵の更新も止める
internal static class WaterWaves
{
    private const int W = 232, H = 152;             // 升の数 (1/16 単位の升で 14.5 × 9.5 単位 = 普段の画面 + 周りの余り)
    private const float Dt = 1f / 60f;
    private const int MaxSteps = 4;
    private const float Gravity = 9f;               // 深さ 0.12 で毎秒約 1 単位・0.5 で約 2.1 単位
    private const float MaxC2 = 7f;                 // 刻みと升の大きさから、これより速いと計算が発散する
    private const float Quiet = 0.0004f;            // これより低い波は見えない
    private const float MaxPush = 0.5f;             // 1 フレームにこれより動いた人は飛んだとみなす
    private const float BodyR = 0.15f, BodyMaxDepth = 0.35f;
    private const float Limit = 0.14f, LimitShare = 0.28f; // 元を足す時の波の高さの上限 (単位・水の深さに対する割合)

    // 波の勢いが半分になる秒数・歩く体が押しのける水の高さ (深さに対する割合)・滴の波の強さ・粘り
    internal static float HalfLife = 2f, BodyRise = 1.5f, DentGain = 1f, Sticky = 0.003f;

    internal static bool Enabled = true;
    private static float[] _h, _v, _c2;
    private static byte[] _px;
    private static Texture2D _tex;
    private static float _cell, _x0, _y0, _acc;
    private static int _ox, _oy;
    private static bool _placed, _live, _bound;
    private static float _top;
    internal static double LastMs { get; private set; }

    private struct Walker { public PlayerControl Pc; public float X, Y; public bool Seen; }
    private static readonly Dictionary<byte, Walker> Walkers = new();
    private static readonly List<byte> Ids = new();
    private static readonly int TexId = Shader.PropertyToID("_MrpWaveTex"), RectId = Shader.PropertyToID("_MrpWaveRect");

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private unsafe struct Args
    {
        public float* H, V, C2;
        public byte* Out;
        public int W, Rows, Steps;
        public float Dt, Cell, Keep;
        public int ShiftX, ShiftY;
        public int* Depth;
        public short* Furn;
        public byte* Open, Solid;
        public int Mw, Mh, Sub, Sw, Sh, Ox, Oy, MinDepth;
        public float Speed2, MaxC2, Sticky;
    }

    // 水に入っている人 (0.1 秒ごとに見直す)。見えない人の分は呼ばない
    internal static void Wade(PlayerControl pc, byte id, bool wet)
    {
        if (!wet) { Walkers.Remove(id); return; }
        if (!Walkers.ContainsKey(id)) Walkers[id] = new Walker { Pc = pc };
    }

    // 0.1 秒ごと: 升の窓をカメラに合わせ、水の深さと壁を読み直す
    internal static unsafe void Place()
    {
        if (!Enabled || Maps.SkyBath.On || !WaterSim.Ready || !WaterSim.Running || !SolidMap.Valid) { Calm(); _placed = false; return; }
        var cam = Camera.main;
        if (!cam) return;
        var at = cam.transform.position;
        var org = WaterSim.Origin;
        float cell = WaterSim.Cell / WaterSim.Sub;
        if (_h == null) { _h = new float[W * H]; _v = new float[W * H]; _c2 = new float[W * H]; _px = new byte[W * H * 4]; }
        int ox = (int)MathF.Floor((at.x - org.x) / cell) - W / 2, oy = (int)MathF.Floor((at.y - org.y) / cell) - H / 2;
        if (!_placed || cell != _cell) { Array.Clear(_h); Array.Clear(_v); _ox = ox; _oy = oy; _cell = cell; }
        var furn = WaterSim.FurnCells;
        fixed (float* h = _h) fixed (float* v = _v) fixed (float* c = _c2)
        fixed (int* depth = WaterSim.HeightCells) fixed (short* f = furn) fixed (byte* open = WaterSim.OpenCells) fixed (byte* solid = SolidMap.OpenCells)
        {
            var a = new Args
            {
                H = h, V = v, C2 = c, W = W, Rows = H, ShiftX = ox - _ox, ShiftY = oy - _oy,
                Depth = depth, Furn = f, Open = open, Solid = solid,
                Mw = WaterSim.W, Mh = WaterSim.H, Sub = WaterSim.Sub, Sw = SolidMap.W, Sh = SolidMap.H,
                Ox = ox, Oy = oy, MinDepth = WaterSim.TopFilm, Speed2 = Gravity / WaterSim.Full, MaxC2 = MaxC2,
            };
            MrpNative.WaveMove(&a);
        }
        bool moved = ox != _ox || oy != _oy || !_placed;
        _ox = ox; _oy = oy;
        _x0 = org.x + ox * cell; _y0 = org.y + oy * cell;
        _placed = true;
        if (moved && _live) Draw(0);
    }

    // 水面のその点をへこませる (滴・着地・爆発)。水の升でなければ false
    internal static bool Dent(float x, float y, float depth, float r)
    {
        if (!Enabled || !_placed || !Wet(x, y)) return false;
        Stamp(x, y, x, y, -depth * DentGain, 0f, r);
        _live = true;
        return true;
    }

    private static bool Wet(float x, float y)
    {
        int cx = (int)MathF.Floor((x - _x0) / _cell), cy = (int)MathF.Floor((y - _y0) / _cell);
        return cx > 0 && cy > 0 && cx < W - 1 && cy < H - 1 && _c2[cy * W + cx] > 0f;
    }

    // (x, y) の周りを add だけ、(px, py) の周りを back だけ動かす。2 つの差し引きを出してから足す (別々に足すと、上限で片方だけ切れて水が増減する)
    private static void Stamp(float x, float y, float px, float py, float add, float back, float r)
    {
        float fx = (x - _x0) / _cell - 0.5f, fy = (y - _y0) / _cell - 0.5f, gx = (px - _x0) / _cell - 0.5f, gy = (py - _y0) / _cell - 0.5f;
        float rx = MathF.Max(1.2f, r / _cell), ry = MathF.Max(1f, rx * 0.6f);
        int x0 = Math.Max(1, (int)(MathF.Min(fx, gx) - rx * 2f)), x1 = Math.Min(W - 2, (int)(MathF.Max(fx, gx) + rx * 2f) + 1);
        int y0 = Math.Max(1, (int)(MathF.Min(fy, gy) - ry * 2f)), y1 = Math.Min(H - 2, (int)(MathF.Max(fy, gy) + ry * 2f) + 1);
        for (int j = y0; j <= y1; j++)
        for (int i = x0; i <= x1; i++)
        {
            int k = j * W + i;
            if (_c2[k] <= 0f) continue;
            float d = add * Bump((i - fx) / rx, (j - fy) / ry);
            if (back != 0f) d += back * Bump((i - gx) / rx, (j - gy) / ry);
            if (d == 0f) continue;
            float old = _h[k], top = MathF.Min(Limit, _c2[k] * (LimitShare / Gravity));
            // もう上限を超えている波は切らず、それ以上は足さない
            _h[k] = d > 0f ? MathF.Max(old, MathF.Min(old + d, top)) : MathF.Min(old, MathF.Max(old + d, -top));
        }
    }

    private static float Bump(float dx, float dy)
    {
        float q = 1f - (dx * dx + dy * dy) * 0.25f;
        return q <= 0f ? 0f : q * q * q * q;
    }

    internal static void Tick(float dt)
    {
        if (!_placed) return;
        Push();
        if (!_live) return;
        _acc += dt;
        int steps = (int)(_acc / Dt);
        if (steps == 0) return;
        _acc -= steps * Dt;
        Draw(Math.Min(steps, MaxSteps));
        if (_top < Quiet) Calm();
    }

    // 水の中を (x0, y0) から (x1, y1) へ動いた物 (半径 r) が水を押しのける。share = 人の体と比べた強さ
    internal static void Shove(float x0, float y0, float x1, float y1, float r, float share)
    {
        if (!Enabled || !_placed) return;
        float dx = x1 - x0, dy = y1 - y0, d2 = dx * dx + dy * dy;
        if (d2 < 1e-6f || d2 >= MaxPush * MaxPush || !Wet(x1, y1)) return;
        int cx = (int)((x1 - _x0) / _cell), cy = (int)((y1 - _y0) / _cell);
        float rise = share * BodyRise * MathF.Min(BodyMaxDepth, _c2[cy * W + cx] / Gravity);
        Stamp(x1, y1, x0, y0, rise, -rise, r);
        _live = true;
    }

    // 歩いた分だけ、体のあった所の水が下がり、体の来た所の水が上がる (足し引きは 0)
    private static void Push()
    {
        if (Walkers.Count == 0) return;
        Ids.Clear();
        foreach (byte id in Walkers.Keys) Ids.Add(id);
        foreach (byte id in Ids)
        {
            var w = Walkers[id];
            if (!w.Pc) { Walkers.Remove(id); continue; }
            Vector2 p = w.Pc.GetTruePosition();
            float dx = p.x - w.X, dy = p.y - w.Y, d2 = dx * dx + dy * dy;
            if (w.Seen && d2 < 1e-6f) continue;
            if (w.Seen) Shove(w.X, w.Y, p.x, p.y, BodyR, 1f);
            w.X = p.x; w.Y = p.y; w.Seen = true;
            Walkers[id] = w;
        }
    }

    private static unsafe void Draw(int steps)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!_tex)
        {
            _tex = new Texture2D(W, H, TextureFormat.RGBA32, false, true) { name = "MrpWaves", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
            for (int i = 0; i < _px.Length; i += 4) { _px[i] = _px[i + 1] = _px[i + 2] = 128; _px[i + 3] = 255; }
            Shader.SetGlobalTexture(TexId, _tex);
        }
        fixed (float* h = _h) fixed (float* v = _v) fixed (float* c = _c2) fixed (byte* px = _px)
        {
            var a = new Args { H = h, V = v, C2 = c, Out = px, W = W, Rows = H, Steps = steps, Dt = Dt, Cell = _cell, Keep = MathF.Pow(0.5f, Dt / HalfLife), Sticky = Sticky };
            _top = MrpNative.WaveStep(&a);
            _tex.LoadRawTextureData((IntPtr)px, _px.Length);
        }
        _tex.Apply(false, false);
        Shader.SetGlobalVector(RectId, FxMath.V4(_x0, _y0, 1f / (W * _cell), 1f / (H * _cell)));
        _bound = true;
        LastMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    // 平らに戻す (静まった時・会議・時戻しの後)
    internal static void Calm()
    {
        if (_bound) { Shader.SetGlobalVector(RectId, FxMath.V4(0f, 0f, 0f, 0f)); _bound = false; }
        if (!_live) return;
        _live = false;
        _acc = 0f;
        _top = 0f;
        Array.Clear(_h);
        Array.Clear(_v);
    }

    internal static void Clear()
    {
        Calm();
        Walkers.Clear();
        _placed = false;
    }

    // 見た目の調整用: 名前と値
    internal static bool Tune(string s)
    {
        var q = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (q.Length != 2 || !float.TryParse(q[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) || !float.IsFinite(v)) return q.Length == 0;
        if (q[0] == "half") HalfLife = MathF.Max(0.05f, v);
        else if (q[0] == "body") BodyRise = v;
        else if (q[0] == "dent") DentGain = v;
        else if (q[0] == "sticky") Sticky = FxMath.Clamp(v, 0f, 0.05f);
        else return false;
        return true;
    }

    internal static string Describe() => $"waves={(Enabled ? _live ? "live" : "still" : "off")} waveTop={_top:0.0000} waveMs={LastMs:0.000} walkers={Walkers.Count} half={HalfLife} body={BodyRise} dent={DentGain} sticky={Sticky}";
}
