using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MoreRolesPlus.Core;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 崖や足場の縁から流れ落ちる水。面ごとに (Resources/Cliffs/<船>.face に並ぶ)、縁を越えた量 (WaterSim.Falls) を粒にして、岩肌の出入りの上を C++ で流す (native/src/water_drops.cpp)。
//   - 岩に近い水は張りついて伝い、張り出した地層の棚で離れて落ちる。割れ目と草の房とはしごの柱で分かれる。
//   - 量と時間は水の計算が決める (縁を越えた水は、決まった時間の後に下の升へ入る)。ここは見た目だけで、計算へは何も返さない。
//     粒は端末ごとに少し違ってよい
//   - 計算と絵は作業スレッドで回し、描けた絵だけを次のフレームに貼る。崖が画面に無い間は回さない
// 岩肌の表が無い船と、表の範囲の外の縁は WaterFall の膜が描く
internal static unsafe class CliffDrops
{
    private const float Squash = 0.58f, Rise = 0.81462f, Spacing = 0.13f, StepDt = 1f / 30f;
#if ANDROID
    private const int Crowded = 3;             // これだけの面が同時に写っている間は、1 秒 15 回の描き直しに落とす
    private const int CapMax = 1400;
    private const float PerSecMax = 500f;      // 1 秒に出す粒の上限 (超える水は粒 1 つの量を増やす)
#else
    private const int Crowded = MaxFaces + 1;
    private const int CapMax = 3500;
    private const float PerSecMax = 1500f;
#endif
    private const int Near = 32, Hash = 4097, MaxBodies = 15, MaxFaces = 16;
    private const float MinDrop = 1.2f;        // これより低い段は粒にしない
    private const float WindDrag = 1.1f, WindFrom = 0.5f; // 縁から離れた水が外の風に押される速さ (毎秒)・縁からこれだけ下がった所から
    private const float UnitAmount = Spacing * Spacing * Spacing / (0.25f * 0.25f) * WaterSim.Full; // 粒 1 つの、水の升での量
    private const float FullWide = 13f, MinPart = 0.3f; // この幅より狭い面は、粒の上限も幅に合わせて減らす
    private const float SplitTo = 0.55f;       // 少ない流れは粒をこの量まで細かく分ける (筋が途切れない)
    private const float Cling = 20f, Drag = 4f, Cohere = 0.1f, WetKeep = 0.9925f;
    private const int Air = 4;                 // End の印: 足場の外 (縁が無いので、垂れる帯を描かない)
    private const float SideReach = 1f, SideMiss = 1.2f; // 横を向いた縁の線を外へ探す距離・縁の升との高さのずれの限り
    private const float GroundRest = 0.3f, ViewPad = 1.5f, ViewPadY = 1f, Below = 1.6f, Above = 0.7f, Reach = 0.3f, EndFade = 0.45f;
#if ANDROID
    private const float Ppu = 22f;
#else
    private const float Ppu = 34f;
#endif

    private struct Lip { public float X, Y, Held, Speed, Flow, Depth; public int Side; } // Side = 横を向いた縁の外の向き (−1 / 1・0 = 手前向き)・Y = 足場の横の縁の高さ (絵の縦)

    // 崖の面 1 つ
    private sealed class Rock
    {
        internal int Id, Nx, Ny, Nz, W, H, Cap;
        internal float Cell, X0, Y0, Top, Sx, Sy, RimHigh, MaxPerSec, Wind;
        internal float Anchor, Shift;           // 動く台の面: 表を作った時の台の x (0 = 動かない面) と、そこから今までに動いた分
        internal float[] Face, Rim, Ground, Foot; // 面の奥行き (x が速い・下から)・縁の線 (絵の縦)・下の床の高さ・見えている下の端 (絵の縦)
        internal byte[] Sdf, End;               // End = 列ごとの下の端: 0 = 床 / 1 = 手前の岩や機械に隠れる / 2 = 床が無く薄れて消える
        internal bool Slab;                     // 板の足場: 横が切り立っている (End の Air の印の列が足場の外)
        internal volatile bool Ready;
        internal readonly Dictionary<int, Lip> Lips = new(); // 升の列 → 溜まった量
        internal float[] Pos, Vel, Crowd, Skin, Tmp, Body, Paint, Wet, Still, RimPx, LipPx, LipDepth, GroundPx, CutPx, BarePx, FootPx, BinQ, BinD, BinIn;
        internal int[] Itmp;
        internal byte[] Out;
        internal bool[] Bare;                   // 着いた所に水面が無い
        internal int N, BodyN, Steps, Calls, Cx0, Cx1;
        internal int[] LipAt, LipCol;           // 縁の近くの点: 近さの絵の番号・いちばん近い列
        internal float[] LipNear;               // その点の縁への近さ (1 = 縁の線の上)
        internal float Acc, Floor, Dry, Want, PerSec;
        internal bool Lipping, Lipped;           // 縁に越える水がある・縁の近さの絵に塗ってある
        internal bool Seated;                   // 絵を台の今の位置へ置いた
        internal bool Car => Anchor != 0f;
        internal bool Shown;
        internal Texture2D Tex;
        internal Sprite Sp;
        internal SpriteRenderer Sr, Dark;       // Dark = 視界の外 (影の中) に出す写し
        internal float X1 => X0 + (Nx - 1) * Cell;
        internal float RimAt(float x) => Row(Rim, 0, x);
        internal float GroundAt(float x) => Row(Ground, 0, x);
        internal float FootAt(float x) => Row(Foot, 0, x);
        internal int EndAt(float x) => End[Col(x)] & 3;
        internal bool AirAt(float x) => (End[Col(x)] & Air) != 0;
        private int Col(float x) => FxMath.Clamp((int)((x - X0) / Cell), 0, Nx - 1);
        internal float EdgeAt(float x) => FaceAt(x, Top) * Squash + Top * Rise;   // 草の房を除いた縁の線
        internal float LowAt(float x) { float g = GroundAt(x); return FaceAt(x, g) * Squash + g * Rise; } // 崖の下の端 (絵の縦)
        internal float FaceAt(float x, float z) => Row(Face, FxMath.Clamp((int)(z / Cell), 0, Nz - 1) * Nx, x);
        // 足場の板の下の角 (絵の縦)。下まで壁なら面の下の端・足場の外の列は縁より上
        internal float Underside(float x)
        {
            if (AirAt(x)) return RimHigh + 1f;
            float lip = FaceAt(x, Top);
            for (float z = Top; z > 0f; z -= Cell) if (FaceAt(x, z) > lip + 0.2f) return lip * Squash + z * Rise;
            return float.MinValue;
        }
        private float Row(float[] a, int o, float x)
        {
            float f = FxMath.Clamp((x - X0) / Cell, 0f, Nx - 1.001f);
            int i = (int)f;
            return a[o + i] + (a[o + i + 1] - a[o + i]) * (f - i);
        }
    }

    private static Rock[] _rocks = Array.Empty<Rock>();
    private static int _gen = -1;
    private static readonly List<int> Keys = new();
    // 作業スレッドの進み具合 (面ごと)。面の物に書くと、計算の間に GC が動かした時に Android のエミュレーターで消えるので、動かない配列に置く
    private static readonly int[] Busy = GC.AllocateArray<int>(MaxFaces, true), Drawn = GC.AllocateArray<int>(MaxFaces, true);
    private static delegate* unmanaged[Cdecl]<AnnexDrops.StepArgs*, int> _step;
    private static delegate* unmanaged[Cdecl]<CliffArgs*, void> _draw;

    [StructLayout(LayoutKind.Sequential)]
    private struct CliffArgs
    {
        public float* Pos, Vel, Crowd, Skin; public int N; public float Spacing;
        public int W, H; public float Ppu, Sx, Sy; public int C0, C1; public float Floor;
        public float* Rim, Lip, LipDepth, Film, Wet, Foam, Thick, White, Tmp;
        public float WetKeep; public byte* Out;
        public float* Ground, Cut, Still;
        public float* Foot, Bare;
        public float Spray;
    }
    private static readonly System.Random Rnd = new();

    // 縁までの近さの絵 (全部の面で 1 枚・水のシェーダが台地の水面と崖の水の両方で読む)
    private const float LipPpu = 10f, LipUp = 1.3f, LipDown = 0.9f;
    private static readonly int LipTexId = Shader.PropertyToID("_MrpLipTex"), LipRectId = Shader.PropertyToID("_MrpLipRect"), LipBedId = Shader.PropertyToID("_MrpLipBed");
    private static readonly List<Vector4> Things = new(); // 縁の近くで水越しに見せる物の範囲 (x0 y0 x1 y1): はしごと、絵に描き込まれた縄など
    private static Texture2D _lipTex;
    private static byte[] _lipPx;
    private static float _lipX, _lipY;
    private static int _lipW, _lipH, _lipWait;
    private static bool _lipDirty;
    private static Vector4 _bed;               // 縁の近くで水の下に見える地の色

    private static long _last, _ticks, _runs, _worst;
    private static bool _viewed, _seen;        // このフレームでカメラを見たか・崖を描く場面か
    private static Vector4 _view;
    private static int _shown;                 // 今写っている面の数
    private static bool _asleep;               // 時戻しの逆再生の間
    private static Material _mat;
    private static AudioSource _src;
    private static int _vol = -1, _soundWait;

    internal static bool Enabled = true;

    private static float Local(float x) => MapFlip.Flipped ? MapFlip.Mirror(x) : x;
    private static float Roll(float a, float b) => a + (float)Rnd.NextDouble() * (b - a);

    // 船ごとに 1 回: 表を読み、面までの距離の格子を作業スレッドで作る
    private static void Load()
    {
        var ship = ShipStatus.Instance;
        string name = ship.name.Replace("(Clone)", "");
        if (_step == null)
        {
            _step = (delegate* unmanaged[Cdecl]<AnnexDrops.StepArgs*, int>)Native.MrpNative.Export("mrp_drops_step");
            _draw = (delegate* unmanaged[Cdecl]<CliffArgs*, void>)Native.MrpNative.Export("mrp_cliff_draw");
        }
        if (_step == null || _draw == null) return;
        using var st = typeof(CliffDrops).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Cliffs.{name}.face");
        if (st == null) return;
        using var r = new BinaryReader(st);
        if (new string(r.ReadChars(4)) != "MRPG") return;
        var rocks = new Rock[Math.Min((int)r.ReadUInt16(), MaxFaces)];
        Things.Clear();
        for (int i = 0; i < rocks.Length; i++) rocks[i] = Read(r, i, ship);
        for (int n = r.ReadUInt16(); n > 0; n--) { float x0 = r.ReadSingle(), x1 = r.ReadSingle(), y0 = r.ReadSingle(), y1 = r.ReadSingle(); Things.Add(FxMath.V4(x0, y0, x1, y1)); }
        _bed = FxMath.V4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), 1f);
        _rocks = rocks;
    }

    private static Rock Read(BinaryReader r, int id, ShipStatus ship)
    {
        var k = new Rock { Id = id, Nx = r.ReadUInt16(), Nz = r.ReadUInt16(), Cell = r.ReadSingle(), X0 = r.ReadSingle(), Top = r.ReadSingle(), Wind = r.ReadSingle(), Anchor = r.ReadSingle() };
        k.Face = Table(r, k.Nx * k.Nz);
        k.Rim = Table(r, k.Nx);
        k.Ground = Table(r, k.Nx);
        k.Foot = Table(r, k.Nx);
        k.End = r.ReadBytes(k.Nx);
        foreach (byte e in k.End) k.Slab |= (e & Air) != 0;
        float part = FxMath.Clamp((k.X1 - k.X0) / FullWide, MinPart, 1f);
        k.Cap = (int)(CapMax * part); k.MaxPerSec = PerSecMax * part;
        float bottom = float.MaxValue;
        k.RimHigh = float.MinValue;
        for (int i = 0; i < k.Nx; i++)
        {
            k.RimHigh = FxMath.Max(k.RimHigh, k.Rim[i]);
            bottom = FxMath.Min(bottom, k.Foot[i]);
        }
        // 部屋の絵が下の端で切れている面は、着いた水の泡もそこまで
        k.Sx = k.X0; k.Sy = k.Slab && Array.IndexOf(k.End, (byte)1) + Array.IndexOf(k.End, (byte)(1 | Air)) > -2 ? bottom - 0.02f : bottom - Below;
        k.W = (int)((k.X1 - k.X0) * Ppu); k.H = (int)((k.RimHigh + Above - k.Sy) * Ppu);
        var ladders = new List<float>();
        foreach (var (a, b) in ShipLadders.Of(ship))
        {
            float x = Local(a.x), lo = FxMath.Min(a.y, b.y), hi = FxMath.Max(a.y, b.y);
            if (x > k.X0 + 0.4f && x < k.X1 - 0.4f && lo < k.RimAt(x) - 1.2f && FxMath.Abs(hi - k.RimAt(x)) < 1.2f) ladders.Add(x);
        }
        var at = GC.AllocateArray<float>(ladders.Count, true);
        ladders.CopyTo(at);
        foreach (float x in at) Things.Add(FxMath.V4(x - 0.32f, k.RimAt(x) - 2f, x + 0.32f, k.RimAt(x) + 0.15f));
        ThreadPool.UnsafeQueueUserWorkItem(static s =>
        {
            // 表を書き込むのは呼び出し元で。長い計算の間に GC が k を動かすと、Android のエミュレーターでは計算側の k が古いまま残り、書いた値が消える
            try { var sdf = Carve(s.K, s.At); s.K.Sdf = sdf; s.K.Ready = true; }
            catch (Exception e) { Plugin.Logger.LogError($"[CliffDrops] {e}"); }
        }, (K: k, At: at), false);
        return k;
    }

    private static float[] Table(BinaryReader r, int n)
    {
        var a = GC.AllocateArray<float>(n, true);
        for (int i = 0; i < n; i++) a[i] = r.ReadInt16() / 500f;
        return a;
    }

    private static byte[] Carve(Rock k, float[] ladders)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (float v in k.Face) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
        k.Y0 = lo - 0.45f;
        k.Ny = (int)((hi + 0.35f - k.Y0) / k.Cell) + 1;
        // 長い計算の間に GC が k を動かすことがあるので、使う値は先に写す (面と床の表・はしごの表は動かない配列)
        float[] face = k.Face, ground = k.Ground;
        int nx = k.Nx, ny = k.Ny, nz = k.Nz;
        float cell = k.Cell, x0 = k.X0, y0 = k.Y0, top = k.Top;
        var d = GC.AllocateArray<byte>(nx * ny * nz, true);
        var stand = GC.AllocateArray<float>(ladders.Length, true);
        for (int i = 0; i < stand.Length; i++) { float g = k.GroundAt(ladders[i]); stand[i] = k.FaceAt(ladders[i], g + (k.Top - g) * 0.4f); }
        for (int z = 0; z < nz; z++)
        for (int x = 0; x < nx; x++)
        {
            int i = z * nx + x;
            int l = x > 0 ? i - 1 : i, r = x < nx - 1 ? i + 1 : i, b = z > 0 ? i - nx : i, t = z < nz - 1 ? i + nx : i;
            float gx = (face[r] - face[l]) / (cell * Math.Max(1, r - l)), gz = (face[t] - face[b]) / (cell * Math.Max(1, (t - b) / nx));
            float n = 1f / MathF.Sqrt(1f + gx * gx + gz * gz), up = z * cell - top, wx = x0 + x * cell, over = OverGround(ground, nx, cell, top, x, z * cell);
            for (int y = 0; y < ny; y++)
            {
                float wy = y0 + y * cell, v = (face[i] - wy) * n;
                if (up > 0f && v <= 0f) v = up;     // 台地の上
                v = Math.Min(v, over);
                for (int q = 0; q < ladders.Length; q++)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float dx = wx - ladders[q] - side * 0.2f, dy = wy - stand[q] + 0.14f;
                        v = Math.Min(v, MathF.Sqrt(dx * dx + dy * dy) - 0.04f);
                    }
                d[(z * ny + y) * nx + x] = (byte)Math.Clamp((int)MathF.Round(v / Reach * 127f + 128f), 0, 255);
            }
        }
        return d;
    }

    // 下の床までの距離 (床の中は負)。床の高さが列の間で段になる所は、横の壁としても測る
    private static float OverGround(float[] ground, int nx, float cell, float top, int x, float z)
    {
        float h = z - ground[x], best = Math.Abs(h);
        if (h > 0f && z > top) return h;
        int reach = (int)(Reach / cell) + 1;
        for (int i = Math.Max(0, x - reach); i <= Math.Min(nx - 1, x + reach); i++)
            if (z - ground[i] > 0f != h > 0f) best = Math.Min(best, Math.Abs(i - x) * cell);
        return h > 0f ? best : -best;
    }

    // 船が替わったら岩の形を用意する (試合の始めから。最初の水が落ちる時に間に合うように)
    internal static void Prepare()
    {
        if (_gen == GameClock.TerrainGen || !ShipStatus.Instance) return;
        Clear();
        _gen = GameClock.TerrainGen;
        _rocks = Array.Empty<Rock>();
        Load();
    }

    // 床の地図に落ちる縁の升を書き足す時に、使う低い縁の表。崖の水が覆う升は全部の向きを立てて、書き足さないようにする (書き足すと、升の四角のまま物の絵に水が乗る)
    private static bool[] _zone;               // 崖の水が覆う升 (船ごとに 1 回)
    private static byte[] _covered;
    private static int _zoneGen = -1;
    // 縁が変わった (壊れて測り直した)。作業スレッドが前の写しを読んでいるかもしれないので、次に使う時に新しく作る
    internal static void LipsMoved() { _covered = null; Routes.Clear(); }
    internal static byte[] LipArt(byte[] lip, int w, int h, float ox, float oy, float cell)
    {
        if (!Enabled || lip == null) return lip;
        Prepare();
        if (_rocks.Length == 0) return lip;
        if (_zoneGen != _gen || _zone.Length != lip.Length) { _zone = Zone(w, h, ox, oy, cell); _zoneGen = _gen; _covered = null; }
        if (_covered != null) return _covered;
        var a = (byte[])lip.Clone();
        for (int i = 0; i < a.Length; i++) if (_zone[i]) a[i] = 15;
        return _covered = a;
    }

    private static bool[] Zone(int w, int h, float ox, float oy, float cell)
    {
        var a = new bool[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float lx = Local(ox + (x + 0.5f) * cell), wy = oy + (y + 0.5f) * cell;
            foreach (var k in _rocks)
            {
                if (k.Car || wy > k.RimHigh + 2f || wy < k.Sy) continue;
                bool near = false;
                for (float t = -SideReach; t <= SideReach && !near; t += 0.2f)
                    near = lx + t > k.X0 && lx + t < k.X1 && FxMath.Abs(wy - k.EdgeAt(lx + t)) < SideMiss;
                if (near) { a[y * w + x] = true; break; }
            }
        }
        return a;
    }

    // 縁 (世界) を越えた量 (水の計算の 1 刻みごと)。dir = 縁の向き・gone = 着く床が無い。どの面の水でもなければ false
    // lip = 越えた低い壁の高さ (0 = 床の縁。y は壁の上の端)
    internal static bool Take(int cell, float x, float y, float drop, int dir, bool gone, float lip, int amount, float depth)
    {
        if (!Enabled || !gone && drop < MinDrop) return false;
        Prepare();
        if (_rocks.Length == 0) return false;
        // 縁の行き先は、縁か台が変わるまで同じなので覚えておく
        int edge = cell * 4 + dir;
        if (!Routes.TryGetValue(edge, out var to))
        {
            to = Find(x, y, dir, gone, lip);
            bool keep = to.Face == Hidden || to.Face >= 0 && !_rocks[to.Face].Car;
            foreach (var k in _rocks) keep &= k.Ready;
            if (keep) Routes[edge] = to;
        }
        if (to.Face >= 0) Pour(_rocks[to.Face], to.At, to.Side, amount, depth, to.Y);
        return to.Face != None;
    }

    private const int None = -1, Hidden = -2;
    private static readonly Dictionary<int, (int Face, float At, int Side, float Y)> Routes = new(); // 縁 → 面・面の x・横の向き・足場の横の縁の高さ (無ければ NaN)

    private static (int Face, float At, int Side, float Y) Find(float x, float y, int dir, bool gone, float lip)
    {
        float lx = Local(x);
        if (gone && Unseen(lx, y, dir)) return (Hidden, 0f, 0, 0f);
        if (gone && dir == 2) return (None, 0f, 0, 0f);       // 奥へ落ちる水は手前の崖の面を流れない
        int side = dir > 1 ? 0 : dir == 0 != MapFlip.Flipped ? 1 : -1;
        if (side != 0) return FindSide(lx, y, side, lip > 0f);
        foreach (var k in _rocks)
        {
            if (!k.Ready || lip > 0f && !k.Slab) continue;
            float cx = lx - k.Shift;
            if (k.Slab ? !FrontEdge(k, y, ref cx) : cx <= k.X0 + 0.1f || cx >= k.X1 - 0.1f || FxMath.Abs(y - k.EdgeAt(cx)) >= 1.2f) continue;
            return (k.Id, cx, 0, float.NaN);
        }
        return (None, 0f, 0, 0f);
    }

    // 足場の裏へ落ちる水 (奥の縁と、その外の柵の升) と、部屋の絵の下の端からこぼれる水は見えない (どこにも描かない)
    private static bool Unseen(float lx, float y, int dir)
    {
        foreach (var k in _rocks)
        {
            if (!k.Slab) continue;
            float cx = lx - k.Shift;
            if (cx < k.X0 - 0.2f || cx > k.X1 + 0.2f) continue;
            float edge = k.EdgeAt(cx);
            if (y < k.RimHigh + 1.2f && (y > k.RimHigh + 0.05f || dir == 2 && y > FxMath.Min(edge, FxMath.Min(k.EdgeAt(cx - 0.2f), k.EdgeAt(cx + 0.2f))) - 0.4f
                || dir == 3 && !k.AirAt(cx) && y > edge + 0.6f)) return true; // 縁より奥で手前へ落ちるのは、足場の中の升の隙間
            for (float t = -0.3f; t <= 0.3f; t += 0.3f) if (k.EndAt(cx + t) == 1 && FxMath.Abs(y - k.FootAt(cx + t)) < 0.45f) return true;
        }
        return false;
    }

    // 足場の手前の縁: 升の粗さの分だけ左右にずらして、同じ高さに縁のある列を探す
    private static bool FrontEdge(Rock k, float y, ref float cx)
    {
        for (int i = 0; i < 7; i++)
        {
            float x = cx + ((i & 1) == 0 ? -0.05f : 0.05f) * ((i + 1) / 2) * 2f;
            if (x <= k.X0 + 0.05f || x >= k.X1 - 0.05f || k.AirAt(x) || FxMath.Abs(y - k.EdgeAt(x)) > 0.55f) continue;
            cx = x;
            return true;
        }
        return false;
    }

    // 横を向いた縁: 縁の升から外へ進んで、絵の縁の線が同じ高さに来る列へ渡す
    private static (int Face, float At, int Side, float Y) FindSide(float lx, float y, int side, bool lip)
    {
        Rock to = null;
        float at = 0f, best = SideMiss;
        foreach (var k in _rocks)
        {
            if (!k.Ready) continue;
            if (k.Slab)
            {
                if (SlabEdge(k, lx - k.Shift, y, side, out float outer)) return (k.Id, outer, side, y);
                continue;
            }
            if (lip) continue;
            for (float t = -0.25f; t <= SideReach; t += 0.05f) // 縁が面の端に重なる所のため、少し内側から
            {
                float cx = lx + side * t;
                if (cx <= k.X0 + 0.1f || cx >= k.X1 - 0.1f) continue;
                float miss = FxMath.Abs(y - k.EdgeAt(cx));
                if (miss < best) { best = miss; to = k; at = cx; }
            }
        }
        return to == null ? (None, 0f, 0, 0f) : (to.Id, at, side, float.NaN);
    }

    // 足場の横の縁: 外へ進んで、縁の線がその高さより奥へ下がる最初の列 (そこから真下が空いている)
    private static bool SlabEdge(Rock k, float lx, float y, int side, out float at)
    {
        at = 0f;
        if (y > k.RimHigh + 0.3f || lx < k.X0 - SideReach || lx > k.X1 + SideReach) return false;
        for (float t = -0.3f; t <= 0.7f; t += k.Cell * 0.5f)
        {
            float cx = lx + side * t;
            if (cx <= k.X0 + 0.05f || cx >= k.X1 - 0.05f || k.EdgeAt(cx) < y - (k.AirAt(cx) ? 0.4f : 0.05f) || k.EdgeAt(cx - side * 0.2f) > y + 0.4f) continue;
            at = cx;
            return true;
        }
        return false;
    }

    private static void Pour(Rock k, float lx, int side, int amount, float depth, float y)
    {
        float add = amount / UnitAmount;
        bool slab = !float.IsNaN(y);
        int key = (int)FxMath.Floor(slab ? y * 4f : lx * (side == 0 ? 4f : 16f)) * 4 + side + 1; // 横を向いた縁は線が立っているので細かく分ける
        k.Lips.TryGetValue(key, out var l);
        l.X = lx;
        l.Y = y;
        l.Side = side;
        l.Held += add;
        l.Flow += add;
        l.Depth = depth;
        l.Speed = 0.35f + 1.3f * FxMath.Sqrt(FxMath.Max(0f, depth));
        k.Lips[key] = l;
        k.Want += add;
    }

    private static bool Add(Rock r, float x, float y, float z, float vx, float vy, float vz, float mass)
    {
        if (r.N >= r.Cap) return false;
        int k = r.N * 4;
        r.Pos[k] = x; r.Pos[k + 1] = y; r.Pos[k + 2] = z; r.Pos[k + 3] = mass;
        r.Vel[k] = vx; r.Vel[k + 1] = vy; r.Vel[k + 2] = vz; r.Vel[k + 3] = (float)Rnd.NextDouble();
        r.Still[r.N] = 0f; r.Skin[r.N] = 0f; r.Bare[r.N] = false;
        r.Crowd[r.N++] = 0.5f;
        return true;
    }

    // 毎フレーム (WaterFall が縁を渡した後)
    internal static void Tick()
    {
        if (_rocks.Length == 0) return;
        if (_gen != GameClock.TerrainGen) { Clear(); return; }
        if (RewindPlayback.Active)
        {
            _last = 0; _asleep = true;
            if (_vol > 0 && _src) { _vol = 0; _src.volume = 0f; }
            return;
        }
        if (_asleep) Wake();
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = _last == 0 ? 0f : FxMath.Min((float)((now - _last) / (double)System.Diagnostics.Stopwatch.Frequency), 0.1f);
        _last = now;
        _viewed = false;
        _shown = 0;
        foreach (var k in _rocks) if (k.Shown) _shown++;
        foreach (var k in _rocks) if (k.Ready) Run(k, dt);
        PaintLips();
        Sound();
    }

    // 逆再生は、戻った先より後に出た絵を物ごと隠し、鳴っていた音も止める。戻った後にまた使うので起こす
    private static void Wake()
    {
        _asleep = false;
        foreach (var k in _rocks) if (k.Sr) k.Sr.gameObject.SetActive(true);
        if (_src) { _src.gameObject.SetActive(true); if (!_src.isPlaying) _src.Play(); }
    }

    private static void Run(Rock k, float dt)
    {
        if (k.N == 0 && k.Lips.Count == 0 && k.Dry <= 0f && !k.Shown) { k.PerSec = 0f; k.Acc = 0f; return; }
        k.PerSec += (k.Want / FxMath.Max(dt, 0.001f) - k.PerSec) * FxMath.Min(1f, dt * 3f);
        k.Want = 0f;
        k.Acc = FxMath.Min(k.Acc + dt, StepDt * 3f);
        if (Volatile.Read(ref Busy[k.Id]) != 0) return;
        if (Drawn[k.Id] != 0) Show(k);
        int steps = (int)(k.Acc / StepDt);
        if (steps < (_shown >= Crowded ? 2 : 1)) return;
        if (k.Car) Ride(k);
        if (!InView(k, out float vx0, out float vx1))
        {
            // 画面に無い間は粒を持たない (戻ってきたら縁から流れ始める)
            k.N = 0; k.Lips.Clear(); k.Acc = 0f; k.Dry = 0f;
            if (k.LipAt != null) { Array.Clear(k.LipPx); Array.Clear(k.BinQ); k.Lipping = false; _lipDirty = true; }
            if (k.Shown && k.Sr) { k.Sr.enabled = false; if (k.Dark) k.Dark.enabled = false; }
            k.Shown = false;
            if (k.Wet != null) Array.Clear(k.Wet);
            return;
        }
        if (!Ensure(k)) return;
        k.Acc -= steps * StepDt;
        k.Steps = steps;
        k.Cx0 = (int)((vx0 - k.Sx) * Ppu); k.Cx1 = (int)FxMath.Max(1f, (vx1 - k.Sx) * Ppu);
        Settle(k, steps * StepDt);
        Brow(k, steps * StepDt);
        Emit(k, vx0, vx1);
        if (++k.Calls % 3 == 0) Bodies(k);
        k.Dry = k.N > 0 ? 12f : k.Dry - steps * StepDt;
        Volatile.Write(ref Busy[k.Id], 1);
        ThreadPool.UnsafeQueueUserWorkItem(static s => Work(s), k, false);
    }

    // 動く台に面を付いて行かせる。落ちている水は台に引かれないので、面が動いた分だけ戻す
    private static void Ride(Rock k)
    {
        if (!WaterSim.PlatformAt(out float wx, out float z)) return;
        float to = Local(wx) - k.Anchor, d = to - k.Shift;
        if (d == 0f && k.Seated) return;
        k.Shift = to; k.Seated = true;
        for (int i = 0; i < k.N; i++) if (k.Skin[i] < 0.45f) k.Pos[i * 4] -= d;
        if (k.Sr) k.Sr.transform.position = FxMath.V3(Local(k.Sx + to), k.Sy, z - 0.002f);
    }

    // 画面に写る範囲 (面の座標)。面が続けて聞くので、カメラを見るのは 1 フレームに 1 回
    private static bool InView(Rock k, out float x0, out float x1)
    {
        if (!_viewed)
        {
            _viewed = true;
            var cam = Camera.main;
            _seen = cam && !MeetingHud.Instance;
            if (_seen)
            {
                var p = cam.transform.position;
                float half = cam.orthographicSize, hh = half + ViewPadY, hw = half * cam.aspect + ViewPad, cx = Local(p.x);
                _view = FxMath.V4(cx - hw, p.y - hh, cx + hw, p.y + hh);
            }
        }
        x0 = _view.x - k.Shift; x1 = _view.z - k.Shift;
        return _seen && x1 > k.X0 && x0 < k.X1 && _view.w > k.Sy && _view.y < k.RimHigh + Above;
    }

    private static bool Ensure(Rock k)
    {
        if (k.Sr) return true;
        if (!MrpBundle.WaterMaterial) return false;
        if (k.Pos == null)
        {
            k.Pos = GC.AllocateArray<float>(k.Cap * 4, true); k.Vel = GC.AllocateArray<float>(k.Cap * 4, true);
            k.Crowd = GC.AllocateArray<float>(k.Cap, true); k.Skin = GC.AllocateArray<float>(k.Cap, true); k.Still = GC.AllocateArray<float>(k.Cap, true); k.Bare = new bool[k.Cap];
            k.Tmp = GC.AllocateArray<float>(k.Cap * 12, true); k.Itmp = GC.AllocateArray<int>(k.Cap * (3 + Near) + Hash, true);
            k.Body = GC.AllocateArray<float>(MaxBodies * 5, true);
        }
        k.Paint = GC.AllocateArray<float>(k.W * k.H * 3, true);
        k.Wet = GC.AllocateArray<float>(k.W * k.H * 3, true); // 伝う水・濡れ・泡
        k.RimPx = GC.AllocateArray<float>(k.W, true); k.LipPx = GC.AllocateArray<float>(k.W, true); k.LipDepth = GC.AllocateArray<float>(k.W, true);
        k.GroundPx = GC.AllocateArray<float>(k.W, true); k.CutPx = GC.AllocateArray<float>(k.W, true); k.BarePx = GC.AllocateArray<float>(k.W, true); k.FootPx = GC.AllocateArray<float>(k.W, true);
        for (int i = 0; i < k.W; i++)
        {
            // 長く垂れた草の房は、台地の水面が届く所から先を滝が覆う
            float x = k.Sx + (i + 0.5f) / Ppu;
            k.RimPx[i] = (FxMath.Max(k.RimAt(x), k.EdgeAt(x) - 0.47f) - k.Sy) * Ppu;
            k.GroundPx[i] = k.GroundAt(x);
            k.FootPx[i] = (k.FootAt(x) - k.Sy) * Ppu;
            if (k.Slab) k.BarePx[i] = (k.Underside(x) - k.Sy) * Ppu;
            int end = k.EndAt(x);
            if (end != 0) k.CutPx[i] = FxMath.Max(1f, k.FootPx[i]) * (end == 2 ? -1f : 1f);
        }
        if (!k.Car) NearLip(k); // 動く台の縁は、台地の水面とつなぐ絵に入れない
        k.Seated = false;
        int bins = (int)((k.X1 - k.X0) * 4f) + 2;
        k.BinQ = new float[bins]; k.BinD = new float[bins]; k.BinIn = new float[bins];
        k.Out = GC.AllocateArray<byte>(k.W * k.H * 4, true);
        k.Tex = new Texture2D(k.W, k.H, TextureFormat.RGBA32, false) { name = "MrpCliff", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var sp = Sprite.Create(k.Tex, new Rect(0, 0, k.W, k.H), Vector2.zero, Ppu, 0, SpriteMeshType.FullRect);
        sp.name = "MrpCliff";
        k.Sp = sp;
        var go = FxRoot.New("MrpCliff");
        // 縁と着地の床のうち一番手前よりわずかに手前 (崖の面の上に見える)。屋外の縁は遠くの絵の奥行きを拾うので上限を置く
        float z = 0.12f;
        for (float x = k.X0 + 1f; x < k.X1; x += 2f)
        {
            float wx = MapFlip.Flipped ? MapFlip.Mirror(x) : x, rim = k.RimAt(x);
            if (WaterSim.OnDeck(wx, rim + 0.4f)) z = FxMath.Min(z, WaterArt.DeckFallZ);
            z = FxMath.Min(z, FxMath.Min(DamageMap.FrontZ(FxMath.V2(wx, rim)), DamageMap.FrontZ(FxMath.V2(wx, k.LowAt(x)))));
        }
        go.transform.position = FxMath.V3(MapFlip.Flipped ? MapFlip.Mirror(k.Sx) : k.Sx, k.Sy, z - (0.003f + 0.0003f * k.Id) * DamageMap.ZScale(z));
        // 親 (船) が裏返っている時は、親の向きと合わせて世界で裏返しになるように
        Vector3 own = go.transform.localScale, all = go.transform.lossyScale;
        go.transform.localScale = FxMath.V3(own.x / all.x * (MapFlip.Flipped ? -1f : 1f), own.y / all.y, 1f);
        k.Sr = go.AddComponent<SpriteRenderer>();
        k.Sr.sprite = sp;
        if (!_mat && MrpBundle.WaterMaterial)
        {
            _mat = new Material(MrpBundle.WaterMaterial) { name = "MrpCliff", hideFlags = HideFlags.DontUnloadUnusedAsset };
            _mat.SetFloat("_Mode", 4f);
        }
        k.Sr.sharedMaterial = _mat;
        k.Sr.enabled = false;
        k.Dark = ShadowView.Copy(go, sp, ShadowView.Cliff, FxMath.Rgba(0.62f, 0.64f, 0.7f, 1f), 0.0015f);
        return true;
    }

    // 下に着いた粒・崖の裏へ抜けた粒を片づける
    private static void Settle(Rock k, float dt)
    {
        int n = 0;
        float sum = 0f; int hits = 0;
        for (int i = 0; i < k.N; i++)
        {
            int p = i * 4;
            float x = k.Pos[p], y = k.Pos[p + 1], z = k.Pos[p + 2];
            if (!float.IsFinite(x + y + z) || x < k.X0 || x > k.X1 || y > k.FaceAt(x, z) + 0.35f) continue;
            float ground = k.GroundAt(x);
            // 岩や板から離れた水は、外の風に流される
            if (k.Wind != 0f && k.Skin[i] < 0.45f && z < k.Top - WindFrom) k.Vel[p] += (k.Wind - k.Vel[p]) * FxMath.Min(1f, WindDrag * dt);
            if (z < ground + k.Floor + 0.12f)
            {
                var at = FxMath.V2(MapFlip.Flipped ? MapFlip.Mirror(x) : x, y * Squash + ground * Rise);
                bool first = k.Still[i] == 0f;
                k.Still[i] += dt;
                if (first) k.Bare[i] = k.EndAt(x) != 0 || WaterSim.DepthAt(at) <= 0;
                if (k.Bare[i]) k.Skin[i] = -10f;
                if (hits == 0 && !k.Bare[i]) { sum = FxMath.Min(WaterSim.DepthAt(at) / (float)WaterSim.Full, (k.Top - ground) * 0.8f); hits = 1; }
                if (k.Still[i] > GroundRest) continue;
            }
            if (n != i)
            {
                int q = n * 4;
                for (int j = 0; j < 4; j++) { k.Pos[q + j] = k.Pos[p + j]; k.Vel[q + j] = k.Vel[p + j]; }
                k.Still[n] = k.Still[i]; k.Crowd[n] = k.Crowd[i]; k.Skin[n] = k.Skin[i]; k.Bare[n] = k.Bare[i];
            }
            n++;
        }
        k.N = n;
        // 下が水浸しなら、粒はその水面で止まる
        if (hits != 0) k.Floor += (sum - k.Floor) * 0.1f;
    }

    // 縁を越える勢いと深さを列ごとにならす (台地の水面が縁で垂れ下がる帯)
    private static void Brow(Rock k, float dt)
    {
        Array.Clear(k.BinIn);
        foreach (var l in k.Lips.Values)
        {
            int b = FxMath.Clamp((int)((l.X - k.X0) * 4f), 0, k.BinIn.Length - 1);
            k.BinIn[b] += l.Flow;
            k.BinD[b] += (l.Depth - k.BinD[b]) * FxMath.Min(1f, dt * 6f);
        }
        Keys.Clear();
        foreach (int key in k.Lips.Keys) Keys.Add(key);
        foreach (int key in Keys) if (k.Lips.TryGetValue(key, out var l)) { l.Flow = 0f; k.Lips[key] = l; }
        for (int b = 0; b < k.BinQ.Length; b++) k.BinQ[b] += (k.BinIn[b] / dt - k.BinQ[b]) * FxMath.Min(1f, dt * 4f);
        // 流れの無い列との境が縦に切れて見えないように、となりへ少しならす
        int last = k.BinQ.Length - 1;
        for (int b = 0; b <= last; b++) k.BinIn[b] = (k.BinQ[b > 0 ? b - 1 : b] + k.BinQ[b] * 2f + k.BinQ[b < last ? b + 1 : b]) * 0.25f;
        bool any = false;
        for (int b = 0; b <= last && !any; b++) any = k.BinIn[b] > 0.01f;
        for (int i = 0; i < k.W; i++)
        {
            float f = FxMath.Clamp((k.Sx + (i + 0.5f) / Ppu - k.X0) * 4f - 0.5f, 0f, k.BinQ.Length - 1.001f);
            int b = (int)f;
            float t = f - b, q = k.BinIn[b] + (k.BinIn[b + 1] - k.BinIn[b]) * t * t * (3f - 2f * t);
            // 面の左右の端では薄れて終わる (帯が縦にまっすぐ切れて見えないように)
            float end = FxMath.Clamp01(FxMath.Min(i + 0.5f, k.W - i - 0.5f) / (Ppu * EndFade));
            float lip = FxMath.Sqrt(FxMath.Clamp01(q / 45f)), thin = FxMath.Min(lip, 0.2f);
            k.LipPx[i] = k.Slab && k.AirAt(k.Sx + (i + 0.5f) / Ppu) ? 0f : (thin + (lip - thin) * end * end * end) * end;
            k.LipDepth[i] = k.BinD[b] + (k.BinD[b + 1] - k.BinD[b]) * (f - b);
        }
        k.Lipping = any && !k.Car;
        _lipDirty |= k.Lipping || k.Lipped;
    }

    // 縁の近くの点ごとに、縁の線までの距離といちばん近い列を測る (面ごとに 1 回)
    private static void NearLip(Rock k)
    {
        if (!_lipTex)
        {
            float x1 = float.MinValue, y1 = float.MinValue;
            _lipX = _lipY = float.MaxValue;
            foreach (var r in _rocks)
            {
                if (r.Car) continue;
                _lipX = FxMath.Min(_lipX, r.X0 - LipUp); x1 = FxMath.Max(x1, r.X1 + LipUp);
                _lipY = FxMath.Min(_lipY, r.Sy); y1 = FxMath.Max(y1, r.RimHigh + LipUp + 0.6f);
            }
            _lipW = (int)((x1 - _lipX) * LipPpu) + 1; _lipH = (int)((y1 - _lipY) * LipPpu) + 1;
            _lipPx = new byte[_lipW * _lipH * 2]; // 縁への近さ・水越しに見せる物があるか
            _lipTex = new Texture2D(_lipW, _lipH, TextureFormat.RG16, false) { name = "MrpLip", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
            fixed (byte* p = _lipPx) _lipTex.LoadRawTextureData((IntPtr)p, _lipPx.Length);
            _lipTex.Apply(false, false);
            Bind();
        }
        const int Skip = 3;
        var at = new List<int>(); var col = new List<int>(); var near = new List<float>();
        int reach = (int)(LipUp * Ppu / Skip) + 1, last = (k.W - 1) / Skip - 1;
        for (int x = 0; x < _lipW; x++)
        {
            float px = _lipX + (x + 0.5f) / LipPpu;
            int c = (int)((px - k.Sx) * Ppu);
            if (c < 0 || c >= k.W) continue;
            int s0 = Math.Max(0, c / Skip - reach), s1 = Math.Min(last, c / Skip + reach);
            float lo = float.MaxValue, hi = float.MinValue;
            for (int s = s0; s <= s1 + 1; s++) { float v = k.RimPx[s * Skip]; lo = FxMath.Min(lo, v); hi = FxMath.Max(hi, v); }
            int y0 = Math.Max(0, (int)((k.Sy + lo / Ppu - LipDown - _lipY) * LipPpu)), y1 = Math.Min(_lipH - 1, (int)((k.Sy + hi / Ppu + LipUp - _lipY) * LipPpu) + 1);
            for (int y = y0; y <= y1; y++)
            {
                float py = _lipY + (y + 0.5f) / LipPpu, over = py - (k.Sy + k.RimPx[c] / Ppu), best = LipUp * LipUp;
                int bc = -1;
                for (int s = s0; s <= s1; s++)
                {
                    float ax = k.Sx + (s * Skip + 0.5f) / Ppu, ay = k.Sy + k.RimPx[s * Skip] / Ppu, ex = Skip / Ppu, ey = k.Sy + k.RimPx[(s + 1) * Skip] / Ppu - ay;
                    float t = FxMath.Clamp01(((px - ax) * ex + (py - ay) * ey) / (ex * ex + ey * ey)), dx = px - ax - ex * t, dy = py - ay - ey * t, d = dx * dx + dy * dy;
                    if (d < best) { best = d; bc = s * Skip; }
                }
                if (bc < 0) continue;
                float n = 1f - FxMath.Sqrt(best) / (over > 0f ? LipUp : LipDown);
                if (n <= 0f) continue;
                at.Add(y * _lipW + x); col.Add(bc); near.Add(n * n * (3f - 2f * n));
            }
        }
        foreach (int i in at)
        {
            float px = _lipX + (i % _lipW + 0.5f) / LipPpu, py = _lipY + (i / _lipW + 0.5f) / LipPpu;
            foreach (var t in Things) if (px > t.x && px < t.z && py > t.y && py < t.w) { _lipPx[i * 2 + 1] = 255; break; }
        }
        k.LipAt = at.ToArray(); k.LipCol = col.ToArray(); k.LipNear = near.ToArray();
    }

    private static void PaintLips()
    {
        if (!_lipDirty || !_lipTex || ++_lipWait < 3) return;
        _lipDirty = false; _lipWait = 0;
        // 絵はマップの広さだけあるので、塗った面の点だけ消す。水の無い面は、消した回の後は触らない
        foreach (var k in _rocks) if (k.LipAt != null && k.Lipped) foreach (int at in k.LipAt) _lipPx[at * 2] = 0;
        foreach (var k in _rocks)
        {
            if (k.LipAt == null) continue;
            k.Lipped = k.Lipping;
            if (!k.Lipping) continue;
            for (int i = 0; i < k.LipAt.Length; i++)
            {
                byte v = (byte)(FxMath.Min(k.LipPx[k.LipCol[i]] * 4f, 1f) * k.LipNear[i] * 255f);
                int o = k.LipAt[i] * 2;
                if (v > _lipPx[o]) _lipPx[o] = v;
            }
        }
        fixed (byte* p = _lipPx) _lipTex.LoadRawTextureData((IntPtr)p, _lipPx.Length);
        _lipTex.Apply(false, false);
    }

    private static void Bind()
    {
        if (!_lipTex) { Shader.SetGlobalVector(LipBedId, FxMath.V4(0f, 0f, 0f, 0f)); return; }
        float w = _lipW / LipPpu, h = _lipH / LipPpu;
        Shader.SetGlobalTexture(LipTexId, _lipTex);
        Shader.SetGlobalVector(LipRectId, MapFlip.Flipped ? FxMath.V4(MapFlip.Mirror(_lipX), _lipY, -1f / w, 1f / h) : FxMath.V4(_lipX, _lipY, 1f / w, 1f / h));
        Shader.SetGlobalVector(LipBedId, _bed);
    }

    private static void Emit(Rock k, float vx0, float vx1)
    {
        float mass = FxMath.Max(SplitTo, k.PerSec / k.MaxPerSec);
        Keys.Clear();
        foreach (int key in k.Lips.Keys) Keys.Add(key);
        foreach (int key in Keys)
        {
            var l = k.Lips[key];
            if (l.X < vx0 || l.X > vx1) { k.Lips.Remove(key); continue; }
            while (l.Held >= mass)
            {
                // 横を向いた縁は、線が立っている所ほど列をまたがせない (またぐと縁に沿って遠くへ出る)
                float wide = l.Side == 0 ? 0.14f : FxMath.Clamp(0.014f / FxMath.Max(0.001f, FxMath.Abs(k.EdgeAt(l.X + 0.05f) - k.EdgeAt(l.X - 0.05f))), 0.03f, 0.14f), run = l.Speed * Roll(0.7f, 1.2f);
                float x = FxMath.Clamp(l.X + Roll(-wide, wide), k.X0 + 0.05f, k.X1 - 0.05f), y = k.FaceAt(x, k.Top);
                float vx = Roll(-0.1f, 0.1f), vy = -run;
                if (l.Side != 0) { vx = l.Side * run; vy = -0.4f * run; }
                if (k.Slab && l.Side != 0)
                {
                    x = FxMath.Clamp(l.X + l.Side * Roll(0f, 0.05f), k.X0 + 0.05f, k.X1 - 0.05f);
                    y = FxMath.Min(y, (l.Y + Roll(-0.14f, 0.14f) - k.Top * Rise) / Squash) - 0.18f;
                    vy = Roll(-0.1f, 0.1f);
                }
                if (!Add(k, x, y + Roll(0f, 0.18f), k.Top + Roll(0.07f, 0.14f), vx, vy, 0f, mass)) { l.Held = 0f; break; }
                l.Held -= mass;
            }
            if (l.Held <= 0.001f) k.Lips.Remove(key); else k.Lips[key] = l;
        }
    }

    // 崖の下とはしごにいる人は水をさえぎる
    private static void Bodies(Rock k)
    {
        k.BodyN = 0;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (k.BodyN >= MaxBodies) break;
            if (!p || !p.Data || p.Data.IsDead || p.inVent) continue;
            Vector2 at = p.GetTruePosition();
            float x = Local(at.x) - k.Shift;
            if (x < k.X0 || x > k.X1) continue;
            float rim = k.RimAt(x), low = k.LowAt(x), foot = k.GroundAt(x), y = (at.y - foot * Rise) / Squash;
            if (at.y > rim - 0.2f || at.y < low - Below) continue;
            if (at.y > low + 0.3f) { foot += (at.y - low) / Rise; y = k.FaceAt(x, foot) - 0.25f; } // はしごの途中
            int o = k.BodyN++ * 5;
            k.Body[o] = x; k.Body[o + 1] = y; k.Body[o + 2] = foot - 0.05f; k.Body[o + 3] = 0.24f; k.Body[o + 4] = 0.95f;
        }
    }

    private static void Work(Rock k)
    {
        int id = k.Id;
        try
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            fixed (float* pos = k.Pos, vel = k.Vel, crowd = k.Crowd, skin = k.Skin, tmp = k.Tmp, body = k.Body, paint = k.Paint, wet = k.Wet, rim = k.RimPx, lip = k.LipPx, lipDepth = k.LipDepth, ground = k.GroundPx, cut = k.CutPx, still = k.Still, bare = k.BarePx, foot = k.FootPx)
            fixed (int* it = k.Itmp)
            fixed (byte* sdf = k.Sdf, px = k.Out)
            {
                // 計算の間に GC が k を動かすことがあるので、k を読むのはここまで
                var a = new AnnexDrops.StepArgs { Pos = pos, Vel = vel, N = k.N, Sub = 2 * k.Steps, Dt = StepDt * k.Steps, Spacing = Spacing, Sdf = sdf, Nx = k.Nx, Ny = k.Ny, Nz = k.Nz,
                    Cell = k.Cell, Ox = k.X0, Oy = k.Y0, Oz = 0f, Body = body, BodyN = k.BodyN, Floor = k.Floor, Crowd = crowd, Tmp = tmp, TmpN = k.Tmp.Length, Itmp = it, ItmpN = k.Itmp.Length,
                    Cling = Cling, Drag = Drag, Cohere = Cohere, Skin = skin };
                int m = k.W * k.H;
                var d = new CliffArgs { Pos = pos, Vel = vel, Crowd = crowd, Skin = skin, N = k.N, Spacing = Spacing, W = k.W, H = k.H, Ppu = Ppu, Sx = k.Sx, Sy = k.Sy, C0 = k.Cx0, C1 = k.Cx1, Floor = k.Floor,
                    Rim = rim, Lip = lip, LipDepth = lipDepth, Film = wet, Wet = wet + m, Foam = wet + m * 2, Thick = paint, White = paint + m, Tmp = paint + m * 2, WetKeep = WetKeep, Out = px, Ground = ground, Cut = cut, Still = still, Foot = foot, Bare = bare, Spray = k.Wind != 0f ? 1f : 0f };
                _step(&a);
                _draw(&d);
            }
            long t = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            Interlocked.Add(ref _ticks, t); Interlocked.Increment(ref _runs);
            if (t > _worst) _worst = t;
            Volatile.Write(ref Drawn[id], 1);
        }
        catch (Exception e) { Plugin.Logger.LogError($"[CliffDrops] {e}"); }
        finally { Volatile.Write(ref Busy[id], 0); }
    }

    private static void Show(Rock k)
    {
        Drawn[k.Id] = 0;
        if (!k.Tex || !k.Sr) return;
        bool on = k.N > 0 || k.Dry > 0f;
        if (on)
        {
            fixed (byte* p = k.Out) k.Tex.LoadRawTextureData((IntPtr)p, k.Out.Length);
            k.Tex.Apply(false, false);
        }
        if (on != k.Shown) { k.Sr.enabled = on; if (k.Dark) k.Dark.enabled = on; k.Shown = on; }
    }

    // 流れの音: いちばんよく聞こえる面から、量に合わせて
    private static void Sound()
    {
        if (++_soundWait < 6) return;
        _soundWait = 0;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        float best = 0f, mx = 0f, my = 0f;
        bool heard = false;
        foreach (var k in _rocks)
        {
            if (k.N == 0) continue;
            if (!heard) { Vector2 me = Watch.Ear(lp); mx = Local(me.x); my = me.y; heard = true; }
            float x = FxMath.Clamp(mx - k.Shift, k.X0, k.X1), rim = k.RimAt(x), low = k.LowAt(x);
            float dx = mx - k.Shift - x, dy = my > rim ? my - rim : my < low ? low - my : 0f, near = FxMath.Max(0f, 1f - FxMath.Sqrt(dx * dx + dy * dy) / 9f);
            best = FxMath.Max(best, near * near * FxMath.Sqrt(FxMath.Clamp01(k.N / 1800f)));
        }
        if (!_src)
        {
            if (best <= 0f) return;
            var clip = Hearing.Clip("hangar_stream");
            if (!clip) return;
            _src = FxRoot.New("MrpCliffSound").AddComponent<AudioSource>();
            _src.playOnAwake = false; _src.clip = clip; _src.loop = true; _src.spatialBlend = 0f; _src.volume = 0f;
            _src.Play();
            _vol = -1;
        }
        int q = (int)(0.7f * best * AmongUs.Data.DataManager.Settings.Audio.SfxVolume * 128f + 0.5f);
        if (q != _vol) { _vol = q; _src.volume = q / 128f; }
    }

    internal static void Clear()
    {
        Routes.Clear();
        foreach (var k in _rocks)
        {
            // 作業スレッドが配列を触り終わるまで待つ (1 回は数 ms)
            while (Volatile.Read(ref Busy[k.Id]) != 0) Thread.Yield();
            Drawn[k.Id] = 0;
            k.LipAt = null; k.Lipping = k.Lipped = false; // 絵を作り直すまで、前の縁を水面に塗らない
            k.N = 0; k.Shown = false; k.Dry = 0f; k.Floor = 0f; k.PerSec = 0f; k.Want = 0f; k.Acc = 0f;
            k.Lips.Clear();
            if (k.Sp) UnityEngine.Object.Destroy(k.Sp);
            if (k.Sr) UnityEngine.Object.Destroy(k.Sr.gameObject);
            if (k.Tex) UnityEngine.Object.Destroy(k.Tex);
            k.Sp = null; k.Sr = null; k.Dark = null; k.Tex = null;
        }
        if (_lipTex) { UnityEngine.Object.Destroy(_lipTex); _lipTex = null; Bind(); }
        _lipDirty = false;
        if (_src) UnityEngine.Object.Destroy(_src.gameObject);
        _src = null; _vol = -1; _last = 0;
    }

    internal static string Describe()
    {
        double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        string s = $"cliffs={_rocks.Length} {(_runs > 0 ? _ticks * f / _runs : 0):0.00}ms worst={_worst * f:0.00}";
        foreach (var k in _rocks)
            s += $" [{k.Id} {(k.Ready ? $"{k.Nx}x{k.Ny}x{k.Nz} {k.W}x{k.H}" : "carving")} shown={k.Shown} z={(k.Sr ? k.Sr.transform.position.z : 0f):0.0000} n={k.N}/{k.Cap} perSec={k.PerSec:0} floor={k.Floor:0.00} bodies={k.BodyN}]";
        _ticks = _runs = _worst = 0;
        return s;
    }
}
