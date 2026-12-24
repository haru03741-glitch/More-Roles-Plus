using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 広い別の空間 (格納庫) の床の水。空間の当たり判定から升を作り、船の水と同じ C++ の計算 (mrp_water_step) で流す。
//   - 壁と物の線は root の下の当たり判定から読むので、部屋の形を変えてもここは直さなくてよい。
//   - 階段や渡し板は Slope で床の高さを渡す。Drain の四角 (床の大扉) へ流れ込んだ水は外へ落ちて消える。
//   - 水は船とつながる口 (Annex.Door) の外の深さから流れ込む。船の水は減らさない (船の計算は全員の端末で同じ答えになる整数の計算なので)。
//   - 各端末が手元の船の水から計算する。電文は無い。溺れるかはホストだけが決める
internal static class AnnexPool
{
    // 床の高さが続けて変わる四角。H0 = 南 (下) の端・H1 = 北 (上) の端の高さ (単位)
    internal readonly record struct Slope(Rect Area, float H0, float H1);

    internal sealed class Spec
    {
        public Vector2[] Seeds;             // 床の上の点 (ここから歩ける所を塗る)
        public Slope[] Slopes = Array.Empty<Slope>();
        public Rect[] Drains = Array.Empty<Rect>();
        public GameObject[] Skip = Array.Empty<GameObject>(); // 一時的に塞いでいる当たり判定 (升を作る時に見ない)
        public Rect[] Blocks = Array.Empty<Rect>(); // 床の水を入れない所 (立体の水が流れる階段)
        public AnnexDrops.Fall[] Falls = Array.Empty<AnnexDrops.Fall>();
        public AnnexDrops.Fall[] Wells = Array.Empty<AnnexDrops.Fall>(); // 大扉の下へ落ちる水
        public float WellZ;                 // 大扉の下へ落ちる水の奥行き (床の絵より奥)
        public float Z;                     // 水面の絵の奥行き
    }

    internal const int Sub = 4, Tile = 16;
    internal const float Cell = 0.25f, Fine = Cell / Sub;
    internal const int Full = 1024;
    private const int SubN = 4, MinDepth = 6, ShipLayer = 9;
    private const sbyte Void = -2;
    private const float InFlow = 3f;        // 口から入る量 (幅 × 深さ × √深さ × これ・会場の水と同じ)
    private const int MaxSteps = 4;
    private const float ShockGain = 0.75f;
    internal const byte Wall = 1, Outer = 2; // Kind の印: 線の上・部屋の外 (どちらでもなく歩けない所 = 物の足元)

    internal static bool On { get; private set; }
    internal static bool Wet { get; private set; }
    internal static int W, H, Tw, Th;
    internal static float X0, Y0;
    internal static byte[] FineOpen, FineKind;  // 1/16 単位の升: 歩ける所・歩けない所の種類
    internal static byte[] Open;
    internal static sbyte[] Lvl;
    internal static int[] Hgt, Flux;
    internal static readonly List<int> Dirty = new();
    internal static byte[] TileDirty;

    private static byte[] _edge, _zero, _inList, _stir;
    private static short[] _bed, _zeroS;
    private static int[] _move, _act, _fo, _dirtyOut, _zeroI;
    private static int _actN;
    private static float _acc;
    private static long _ticks, _steps;
    private static bool _refused;
    private static readonly int[] InfK = new int[Annex.MaxDoors + 16], InfRate = new int[Annex.MaxDoors + 16];

    // 決まった所から注ぎ続ける水 (放水・浸水)
    private struct Tap { public int K, Rate; public float End; }
    private static readonly List<Tap> Taps = new();
    internal static long Poured, Drained;

    private static readonly int[] Nx = { 1, -1, 0, 0 }, Ny = { 0, 0, 1, -1 };

    // 空間の絵と当たり判定ができた後 (全員の端末で)
    internal static void Build(Transform root, Annex.Venue v, Spec s)
    {
        Clear();
        if (!Native.MrpNative.Loaded) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        X0 = FxMath.Floor((v.X - v.HalfW) / Cell) * Cell - Cell;
        Y0 = FxMath.Floor((v.Y - v.HalfH) / Cell) * Cell - Cell;
        W = (int)((v.X + v.HalfW - X0) / Cell) + 3;
        H = (int)((v.Y + v.HalfH - Y0) / Cell) + 3;
        Tw = (W + Tile - 1) / Tile; Th = (H + Tile - 1) / Tile;
        int n = W * H, fw = W * Sub, fh = H * Sub;
        FineOpen = new byte[fw * fh];
        FineKind = new byte[fw * fh];
        var segs = new List<Vector2>();
        var props = new List<Vector2>();
        foreach (var c in root.GetComponentsInChildren<EdgeCollider2D>(true))
        {
            if (c.isTrigger || c.gameObject.layer != ShipLayer || Skipped(c.transform, s.Skip)) continue;
            segs.Clear();
            SolidMap.Segments(c, segs);
            // 四角 1 つの輪 = 物の足元。壁の線をまたいで置いた物があるので、部屋の外を決めた後で引く
            if (c.pointCount == 5 && segs.Count == 8 && (segs[0] - segs[7]).sqrMagnitude < 1e-4f) { props.AddRange(segs); continue; }
            for (int i = 0; i + 1 < segs.Count; i += 2) Line(segs[i], segs[i + 1], fw, fh);
        }
        var stack = new int[fw * fh];
        Fill(FineKind, Outer, 0, fw, fh, stack);
        for (int i = 0; i + 1 < props.Count; i += 2) Line(props[i], props[i + 1], fw, fh);
        foreach (var p in s.Seeds)
        {
            int k = FineAt(p.x, p.y);
            if (k >= 0) Fill(FineOpen, 1, k, fw, fh, stack);
        }

        // 床の水を入れない所は部屋の外と同じ扱い (絵も描かない)
        foreach (var b in s.Blocks)
        {
            int x0 = (int)((b.xMin - X0) / Fine), x1 = (int)((b.xMax - X0) / Fine), y0 = (int)((b.yMin - Y0) / Fine), y1 = (int)((b.yMax - Y0) / Fine);
            for (int y = FxMath.Max(y0, 0); y < y1 && y < fh; y++)
                for (int x = FxMath.Max(x0, 0); x < x1 && x < fw; x++) { FineOpen[y * fw + x] = 0; FineKind[y * fw + x] = Outer; }
        }

        Open = new byte[n]; Lvl = new sbyte[n]; Hgt = new int[n]; Flux = new int[n * 4];
        _edge = new byte[n]; _bed = new short[n]; _move = new int[n * 4]; _act = new int[n]; _inList = new byte[n]; _stir = new byte[n];
        _zero = new byte[n]; _zeroS = new short[n]; _zeroI = new int[n]; _fo = new int[3];
        TileDirty = new byte[Tw * Th]; _dirtyOut = new int[Tw * Th];
        for (int y = 1; y < H - 1; y++)
            for (int x = 1; x < W - 1; x++)
            {
                int k = y * W + x, c = 0;
                for (int j = 0; j < Sub; j++) for (int i = 0; i < Sub; i++) c += FineOpen[(y * Sub + j) * fw + x * Sub + i];
                if (c < Sub) continue;
                Open[k] = 1;
                float px = X0 + (x + 0.5f) * Cell, py = Y0 + (y + 0.5f) * Cell;
                foreach (var d in s.Drains) if (px > d.xMin && px < d.xMax && py > d.yMin && py < d.yMax) Lvl[k] = Void;
                foreach (var o in s.Slopes)
                    if (px >= o.Area.xMin && px <= o.Area.xMax && py >= o.Area.yMin && py <= o.Area.yMax)
                        _bed[k] = (short)(FxMath.Lerp(o.H0, o.H1, (py - o.Area.yMin) / o.Area.height) * Full);
            }
        // 隣の升へは、境目の細かい升が両側とも歩ける所がある時だけ流れる (細い壁の線を越えない)
        for (int y = 1; y < H - 1; y++)
            for (int x = 1; x < W - 1; x++)
            {
                int k = y * W + x;
                if (Open[k] == 0) continue;
                for (int d = 0; d < 4; d++)
                {
                    if (Open[k + Nx[d] + Ny[d] * W] == 0) continue;
                    for (int i = 0; i < Sub; i++)
                    {
                        int fx = x * Sub + (d == 0 ? Sub - 1 : d == 1 ? 0 : i), fy = y * Sub + (d == 2 ? Sub - 1 : d == 3 ? 0 : i);
                        if (FineOpen[fy * fw + fx] == 0 || FineOpen[(fy + Ny[d]) * fw + fx + Nx[d]] == 0) continue;
                        _edge[k] |= (byte)(1 << d);
                        break;
                    }
                }
            }
        On = true;
        AnnexPoolArt.Build(root, s.Z);
        AnnexDrops.Build(root, s.Falls, s.Wells, s.Z - 0.001f, s.WellZ);
        int open = 0;
        foreach (byte b in Open) open += b;
        Plugin.Logger.LogInfo($"[AnnexPool] {W}x{H} open={open} ms={(System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0}");
    }

    private static bool Skipped(Transform t, GameObject[] skip)
    {
        foreach (var g in skip) if (g && (t == g.transform || t.IsChildOf(g.transform))) return true;
        return false;
    }

    internal static void Clear()
    {
        On = Wet = false;
        _actN = 0;
        _acc = 0f;
        Poured = Drained = 0;
        Taps.Clear();
        Dirty.Clear();
        AnnexPoolArt.Clear();
        AnnexDrops.Clear();
    }

    private static int FineAt(float x, float y)
    {
        int i = (int)FxMath.Floor((x - X0) / Fine), j = (int)FxMath.Floor((y - Y0) / Fine);
        return i < 0 || j < 0 || i >= W * Sub || j >= H * Sub ? -1 : j * W * Sub + i;
    }

    // 線の上の細かい升に壁の印を付ける (角を斜めに抜けないよう、升の半分ずつ進む)
    private static void Line(Vector2 a, Vector2 b, int fw, int fh)
    {
        float dx = b.x - a.x, dy = b.y - a.y;
        int steps = (int)(FxMath.Max(FxMath.Abs(dx), FxMath.Abs(dy)) / (Fine * 0.5f)) + 1;
        int px = -1, py = -1;
        for (int i = 0; i <= steps; i++)
        {
            float t = i / (float)steps;
            int x = (int)FxMath.Floor((a.x + dx * t - X0) / Fine), y = (int)FxMath.Floor((a.y + dy * t - Y0) / Fine);
            if (x >= 0 && y >= 0 && x < fw && y < fh)
            {
                Mark(y * fw + x);
                if (px >= 0 && py >= 0 && px < fw && x != px && y != py) Mark(y * fw + px);
            }
            px = x; py = y;
        }
    }

    private static void Mark(int k) { if (FineKind[k] == 0) FineKind[k] = Wall; }

    // from から、壁の線でつながりを切られるまで塗る
    private static void Fill(byte[] into, byte mark, int from, int fw, int fh, int[] stack)
    {
        if (FineKind[from] != 0 || FineOpen[from] != 0 || into[from] != 0) return;
        int n = 0;
        into[from] = mark;
        stack[n++] = from;
        while (n > 0)
        {
            int k = stack[--n], x = k % fw, y = k / fw;
            for (int d = 0; d < 4; d++)
            {
                int i = x + Nx[d], j = y + Ny[d];
                if (i < 0 || j < 0 || i >= fw || j >= fh) continue;
                int q = j * fw + i;
                if (FineKind[q] != 0 || FineOpen[q] != 0) continue;
                into[q] = mark;
                stack[n++] = q;
            }
        }
    }

    // 部屋の床か (部屋の外と大扉の口は偽・物の足元は真)
    internal static bool FloorAt(float x, float y)
    {
        int f = FineAt(x, y);
        if (f < 0 || FineKind[f] == Outer) return false;
        int k = CellAt(x, y);
        return k >= 0 && Lvl[k] != Void;
    }

    internal static int CellAt(float x, float y)
    {
        int i = (int)FxMath.Floor((x - X0) / Cell), j = (int)FxMath.Floor((y - Y0) / Cell);
        return i < 1 || j < 1 || i >= W - 1 || j >= H - 1 ? -1 : j * W + i;
    }

    // 点から一番近い、床のある升 (無ければ -1)
    internal static int FloorNear(float x, float y)
    {
        int k = CellAt(x, y);
        if (k < 0) return -1;
        int cx = k % W, cy = k / W;
        for (int r = 0; r <= 3; r++)
            for (int j = -r; j <= r; j++)
                for (int i = -r; i <= r; i++)
                {
                    if (FxMath.Max(FxMath.Abs(i), FxMath.Abs(j)) != r) continue;
                    int a = cx + i, b = cy + j;
                    if (a < 2 || b < 2 || a >= W - 2 || b >= H - 2) continue;
                    if (Open[b * W + a] != 0 && Lvl[b * W + a] != Void) return b * W + a;
                }
        return -1;
    }

    // 毎 tick (全員の端末で)
    internal static void Step(Annex.Venue v, IReadOnlyList<Annex.Door> doors, float dt)
    {
        if (!On) return;
        int inf = 0;
        for (int i = 0; i < doors.Count && inf < InfK.Length; i++)
        {
            float deep = AnnexWater.Outside(doors[i]);
            if (AnnexDrops.Feed(i, deep > 0.01f ? InFlow * doors[i].Half * 2f * deep * FxMath.Sqrt(deep) : 0f) || deep <= 0.01f) continue;
            var m = Annex.Mouth(v, doors[i]);
            Annex.Into(m.Dir, out float ix, out float iy);
            int k = FloorNear(m.X + ix * 0.2f, m.Y + iy * 0.2f);
            if (k < 0) continue;
            InfK[inf] = k;
            InfRate[inf++] = Rate(InFlow * m.Half * 2f * deep * FxMath.Sqrt(deep));
        }
        float now = Time.time;
        for (int i = Taps.Count - 1; i >= 0; i--)
        {
            if (now >= Taps[i].End) { Taps.RemoveAt(i); continue; }
            if (inf >= InfK.Length) continue;
            InfK[inf] = Taps[i].K;
            InfRate[inf++] = Taps[i].Rate;
        }
        AnnexDrops.Tick(dt);
        if (inf == 0 && _actN == 0 && !Wet && !AnnexDrops.Any) { _acc = 0f; return; }
        _acc = FxMath.Min(_acc + dt * GameClock.Hz, MaxSteps);
        for (; _acc >= 1f; _acc -= 1f) if (!Run(inf)) return;
        AnnexPoolArt.Tick();
    }

    // 量 (単位の体積/秒) → 1 刻みに入れる水の量
    private static int Rate(float q) => (int)(q / (Cell * Cell) * Full / GameClock.Hz);

    private static unsafe bool Run(int inf)
    {
        int left;
        fixed (int* hgt = Hgt, flux = Flux, move = _move, act = _act, fo = _fo, dirty = _dirtyOut, zi = _zeroI, ik = InfK, ir = InfRate)
        fixed (byte* open = Open, edge = _edge, zero = _zero, inList = _inList, stir = _stir, td = TileDirty)
        fixed (sbyte* lvl = Lvl)
        fixed (short* bed = _bed, zs = _zeroS)
        {
            var a = new WaterSim.StepArgs();
            ref var f = ref a.F;
            f.Hgt = hgt; f.Flux = flux; f.Move = move;
            f.Open = open; f.Edge = edge; f.Lvl = lvl; f.Bed = bed; f.Furn = zs;
            f.StepMask = f.FallMask = f.SeaMask = f.LipMask = zero;
            f.LipH = zs; f.BarB = zero; f.BarH = zs; f.StepTo = zi;
            f.Act = act; f.InList = inList; f.Fo = fo; f.TileDirty = td; f.DirtyOut = dirty;
            f.ActN = _actN;
            f.W = W; f.H = H; f.Tw = Tw; f.Th = Th; f.TileCells = Tile; f.SubN = SubN;
            f.Stir = stir; f.FoCap = 1; f.Slot = zi;
            a.InfK = ik; a.InfRate = ir; a.InfN = inf;
            a.DryStep = 1;
            a.FallStep = fo; a.FsCap = 1; a.FallAt = zi;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            int ok = Native.MrpNative.WaterStep(&a);
            _ticks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            _steps++;
            if (ok == 0)
            {
                if (!_refused) Plugin.Logger.LogError("[AnnexPool] native step refused");
                _refused = true;
                On = false;
                return false;
            }
            Poured += a.InflowAdd;
            Drained += f.VoidAdd;
            for (int i = 0; i < f.DirtyN; i++) { Dirty.Add(dirty[i]); td[dirty[i]] = 0; }
            left = f.ActN;
        }
        AnnexDrops.Spill();
        // 水も流れも無い升と、動いていない濡れた升を外す (隣が変わると計算が起こす)
        int o = 0;
        for (int i = 0; i < left; i++)
        {
            int k = _act[i], q = k * 4, h = Hgt[k];
            bool still = Flux[q] == 0 && Flux[q + 1] == 0 && Flux[q + 2] == 0 && Flux[q + 3] == 0
                && _move[q] == 0 && _move[q + 1] == 0 && _move[q + 2] == 0 && _move[q + 3] == 0;
            bool stir = _stir[k] != 0;
            _stir[k] = 0;
            if (still && (h == 0 || !stir && h >= MinDepth)) { _inList[k] = 0; continue; }
            _act[o++] = k;
        }
        _actN = o;
        Wet = o > 0 || AnnexDrops.Any || AnyWater();
        return true;
    }

    private static bool AnyWater()
    {
        foreach (int h in Hgt) if (h > 0) return true;
        return false;
    }

    // その点の深さ (単位) と流れ (単位/秒)
    internal static float CurrentAt(float x, float y, out float vx, out float vy)
    {
        vx = vy = 0f;
        int k = On && Wet ? CellAt(x, y) : -1;
        if (k < 0) return 0f;
        if (Open[k] == 0) return AnnexDrops.CurrentAt(x, y, out vx, out vy);
        if (Hgt[k] <= 0) return 0f;
        Speed(k, out vx, out vy);
        return Hgt[k] / (float)Full;
    }

    internal static void Speed(int k, out float vx, out float vy)
    {
        int qx = Flux[k * 4] - Flux[(k + 1) * 4 + 1] + Flux[(k - 1) * 4] - Flux[k * 4 + 1];
        int qy = Flux[k * 4 + 2] - Flux[(k + W) * 4 + 3] + Flux[(k - W) * 4 + 2] - Flux[k * 4 + 3];
        float f = 0.5f * Cell * GameClock.Hz / FxMath.Max(Hgt[k], Full / 8);
        vx = qx * f;
        vy = qy * f;
    }

    // 升 k へ水を足す (立体の水が床に着いた分)
    internal static void Pour(int k, int amount)
    {
        Hgt[k] += amount;
        _stir[k] = 1;
        if (_inList[k] == 0) { _inList[k] = 1; _act[_actN++] = k; }
        Poured += amount;
    }

    // 損傷の列から (全員の端末で同じ順に): 爆発と押しは水を外へ押す・放水と浸水は水を注ぐ
    internal static void Damaged(in ResolvedDamage r)
    {
        if (!On) return;
        float x = r.Position.x, y = r.Position.y;
        switch (r.Kind)
        {
            case DamageKind.Explosion: AnnexDrops.Blast(x, y, r.Size * 1.3f + 0.3f); Shock(x, y, r.Size * 1.6f + 0.5f, 0f, 0f, 1f); break;
            case DamageKind.Push: Shock(x, y, r.Size, r.Direction.x, r.Direction.y, r.Force); break;
            case DamageKind.Water: AddTap(x + r.Direction.x * 0.4f, y + r.Direction.y * 0.4f, 160, (WaterSim.FullSteps + WaterSim.FadeSteps * 0.5f) / GameClock.Hz); break;
            case DamageKind.Flood: AddTap(x, y, (int)(Full * 2 * r.Force), r.Size > 0f ? r.Size * 10f : 1e9f); break;
        }
    }

    private static void AddTap(float x, float y, int rate, float seconds)
    {
        int k = FloorNear(x, y);
        if (k >= 0 && rate > 0 && Taps.Count < 16) Taps.Add(new Tap { K = k, Rate = rate, End = Time.time + seconds });
    }

    // (dirX, dirY) = 押す向き (0,0 なら中心から外へ)
    private static void Shock(float x, float y, float radius, float dirX, float dirY, float force)
    {
        if (!Wet) return;
        bool aimed = dirX != 0f || dirY != 0f;
        for (int k = 0; k < Hgt.Length; k++)
        {
            int h = Hgt[k];
            if (h <= 0) continue;
            float dx = X0 + (k % W + 0.5f) * Cell - x, dy = Y0 + (k / W + 0.5f) * Cell - y, d = FxMath.Sqrt(dx * dx + dy * dy);
            if (d >= radius) continue;
            float ux = d > 0.01f ? dx / d : 0f, uy = d > 0.01f ? dy / d : 0f;
            if (aimed) { if (ux * dirX + uy * dirY < 0.85f && d > Cell) continue; ux = dirX; uy = dirY; }
            float q = h * ShockGain * force * (1f - d / radius);
            if (ux > 0f) Flux[k * 4] += (int)(q * ux); else Flux[k * 4 + 1] += (int)(-q * ux);
            if (uy > 0f) Flux[k * 4 + 2] += (int)(q * uy); else Flux[k * 4 + 3] += (int)(-q * uy);
            _stir[k] = 1;
            if (_inList[k] == 0) { _inList[k] = 1; _act[_actN++] = k; }
        }
    }

    internal static string Describe()
    {
        if (!On) return "off";
        long sum = 0; int wet = 0, at = 0;
        for (int k = 0; k < Hgt.Length; k++) if (Hgt[k] > 0) { sum += Hgt[k]; wet++; if (Hgt[k] > Hgt[at]) at = k; }
        return $"{W}x{H} act={_actN} wet={wet} vol={sum} max={Hgt[at] / (float)Full:0.00}@{X0 + (at % W + 0.5f) * Cell:0.0},{Y0 + (at / W + 0.5f) * Cell:0.0} in={Poured} out={Drained} taps={Taps.Count} step={(_steps > 0 ? _ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _steps : 0):0.000}ms {AnnexPoolArt.Describe()} {AnnexDrops.Describe()}";
    }
}
