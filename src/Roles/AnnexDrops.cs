using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 階段のように上下に重なる所を流れ落ちる水・床の大扉から船の外へ落ちる水・爆発で跳ね上がる水。水を粒の集まりとして C++ で動かす (native/src/water_drops.cpp)。
//   - 当たる形は、階段の立体から焼いた「面までの距離」の格子 (Resources/Annex/*.solid)。段・手すり・踊り場・柱に 1 つずつ当たる。
//   - 上の口から入った水が粒になり、下の床に着いた粒はその量だけ床の水 (AnnexPool) へ渡って消える。床の水とは量でつながっている。
//   - 手前にある物の陰は、同じ立体から焼いた奥行きの地図で隠す。人は筒として水を押しのける。
//   - 計算と絵は作業スレッドで回し、描けた絵だけを次の tick に貼る。端末ごとの見た目なので電文は無い
internal static unsafe class AnnexDrops
{
    // 世界の座標 = (Dx + 立体の x × Flip, 立体の y + Dy)。Flip = 左右を裏返して置いた部屋なら -1 (計算は裏返す前の向きで回し、出し入れと絵だけ裏返す)。Door = 水が入る口の番号・Hole = 上の口の真ん中・Foot = 下の段の先の床 (立体の座標の絵の位置)
    internal readonly record struct Fall(string Solid, int Door, float Dx, float Dy, Vector2 Hole, Vector2 Foot, float Flip = 1f)
    {
        internal float Wx(float x) => Dx + x * Flip;
        internal float Lx(float wx) => (wx - Dx) * Flip;
    }

    private const int Cap = 3000, Hash = 4097, Near = 32;
    private const float Spacing = 0.13f, StepDt = 1f / 30f;
    private const float Squash = 0.58f, Rise = 0.81462f;
    private const float TopZ = 2.4f, HoleHalf = 0.55f;
    private const float MaxPerSec = 620f;        // 1 秒に出す粒の上限 (超える水は粒 1 つの量を増やす)
    private const float Rest = 0.6f, RestOut = 0.12f, Low = 0.13f; // 床に着いてから床の水へ渡すまで (階段の下・階段の外)
    private const int MaxBodies = 15;
    private const float UnitAmount = Spacing * Spacing * Spacing / (AnnexPool.Cell * AnnexPool.Cell) * AnnexPool.Full; // 粒 1 つの、床の水での量

    [StructLayout(LayoutKind.Sequential)]
    internal struct StepArgs
    {
        public float* Pos, Vel; public int N, Sub; public float Dt, Spacing;
        public byte* Sdf; public int Nx, Ny, Nz; public float Cell, Ox, Oy, Oz;
        public float* Body; public int BodyN; public float Floor; public float* Crowd;
        public float* Tmp; public int TmpN; public int* Itmp; public int ItmpN;
        public float Cling, Drag, Cohere; public float* Skin; // 岩肌を伝う水 (0 = 使わない)
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DrawArgs
    {
        public float* Pos, Vel, Crowd; public int N; public float Spacing;
        public ushort* Depth; public int W, H; public float Ppu, Sx, Sy;
        public float* Tmp; public byte* Out; public float Mist; public int Strands; public float FadeTop, FadeLow; public int Drawn;    }

    private enum Kind : byte { Stair, Well, Splash }

    private sealed class Solid
    {
        internal int Nx, Ny, Nz, W, H;
        internal float Cell, Ox, Oy, Oz, Ppu, Sx, Sy;
        internal byte[] Sdf;
        internal ushort[] Depth;
    }

    private sealed class Sheet
    {
        internal Kind K;
        internal float Floor;
        internal Fall F;
        internal Solid S;
        internal readonly float[] Pos = GC.AllocateArray<float>(Cap * 4, true), Vel = GC.AllocateArray<float>(Cap * 4, true), Crowd = GC.AllocateArray<float>(Cap, true);
        internal readonly float[] Tmp = GC.AllocateArray<float>(Cap * 12, true), Body = GC.AllocateArray<float>(MaxBodies * 5, true), Still = new float[Cap];
        internal readonly int[] Itmp = GC.AllocateArray<int>(Cap * (3 + Near) + Hash, true);
        internal float[] Paint;
        internal byte[] Out;
        internal int N, BodyN, Steps;
        internal float Acc, Emit, Mass, Clock;
        internal bool Shown;
        internal Texture2D Tex;
        internal SpriteRenderer Sr;
        // 作業スレッドが書く値: 計算中・描けた絵がまだ貼られていない・かかった時間・回数。
        // Sheet に書くと、計算の間に GC が動かした時に Android のエミュレーターで消えるので、動かない配列に置く
        internal readonly long[] Done = GC.AllocateArray<long>(4, true);
        internal bool Busy { get => Volatile.Read(ref Done[0]) != 0; set => Volatile.Write(ref Done[0], value ? 1 : 0); }
        internal bool Ready { get => Volatile.Read(ref Done[1]) != 0; set => Volatile.Write(ref Done[1], value ? 1 : 0); }
        internal long Ticks => Done[2];
        internal long Runs => Done[3];
    }

    private static readonly Dictionary<string, Solid> Solids = new();
    private static readonly List<Sheet> Sheets = new();
    private static delegate* unmanaged[Cdecl]<StepArgs*, int> _step;
    private static delegate* unmanaged[Cdecl]<DrawArgs*, void> _draw;
    private static readonly System.Random Rnd = new();

    // 床の大扉の縁 (床の升とそこから落ちる向き)。升から出た量が粒 1 つ分に溜まるたびに落とす
    private struct Lip { public int Cell, Dir; public float X, Y, Held; public Sheet To; }
    private static Lip[] _lips = Array.Empty<Lip>();
    private const float WellDeep = 6f, SplashPpu = 40f, SplashWide = 5.6f;
    private const int SplashMax = 520;
    // 滝の激しさ: 水 1 粒ぶんを何粒に砕くか・1 粒を何本の筋で描くか・縁から飛び出す速さ・霧の濃さ
    private const int WellSplit = 4, WellStrands = 4, LipMax = 12;
    private const float WellOut = 2.2f, WellMist = 0.16f, WellFade = 3.6f;
    private static Sheet _splash;
    private static Color _tint = Color.white;

    internal static bool Any { get; private set; }

    private static void Fill(Stream st, Span<byte> into)
    {
        while (into.Length > 0)
        {
            int n = st.Read(into);
            if (n <= 0) throw new EndOfStreamException();
            into = into[n..];
        }
    }

    private static Solid Load(string name)
    {
        if (Solids.TryGetValue(name, out var s)) return s;
        s = null;
        try
        {
            using var st = typeof(AnnexDrops).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Annex.{name}.solid");
            if (st != null)
            {
                using var r = new BinaryReader(st);
                if (new string(r.ReadChars(4)) == "MRPS")
                {
                    s = new Solid { Nx = r.ReadUInt16(), Ny = r.ReadUInt16(), Nz = r.ReadUInt16(), Cell = r.ReadSingle(), Ox = r.ReadSingle(), Oy = r.ReadSingle(), Oz = r.ReadSingle(),
                        W = r.ReadUInt16(), H = r.ReadUInt16(), Ppu = r.ReadSingle(), Sx = r.ReadSingle(), Sy = r.ReadSingle() };
                    s.Sdf = GC.AllocateArray<byte>(s.Nx * s.Ny * s.Nz, true);
                    s.Depth = GC.AllocateArray<ushort>(s.W * s.H, true);
                    Fill(st, s.Sdf);
                    Fill(st, MemoryMarshal.AsBytes(s.Depth.AsSpan()));
                }
            }
        }
        catch (Exception e) { Plugin.Logger.LogError($"[AnnexDrops] {name}: {e.Message}"); s = null; }
        if (s == null) Plugin.Logger.LogWarning($"[AnnexDrops] no solid {name}");
        return Solids[name] = s;
    }

    // 床の水の升ができた後 (全員の端末で)
    internal static void Build(Transform root, Fall[] falls, Fall[] wells, float z, float wellZ)
    {
        Clear();
        if (_step == null)
        {
            _step = (delegate* unmanaged[Cdecl]<StepArgs*, int>)Native.MrpNative.Export("mrp_drops_step");
            _draw = (delegate* unmanaged[Cdecl]<DrawArgs*, void>)Native.MrpNative.Export("mrp_drops_draw");
        }
        if (_step == null || _draw == null) return;
        foreach (var f in falls)
        {
            var s = Load(f.Solid);
            if (s == null) continue;
            Make(root, Kind.Stair, s, f, z);
        }
        var lips = new List<Lip>();
        foreach (var w in wells)
        {
            // 大扉の下は床の絵より奥に置くので、手前と左右の縁の下は床の絵が隠す
            var s = Load(w.Solid);
            if (s == null) continue;
            var o = Make(root, Kind.Well, s, w, wellZ);
            float a = w.Wx(s.Sx), b = w.Wx(s.Sx + s.W / s.Ppu), left = FxMath.Min(a, b), right = FxMath.Max(a, b), low = s.Sy + w.Dy, high = low + s.H / s.Ppu;
            o.Floor = -50f;
            for (int k = AnnexPool.W; k < AnnexPool.Open.Length - AnnexPool.W; k++)
            {
                if (AnnexPool.Open[k] == 0 || AnnexPool.Lvl[k] < 0) continue;
                for (int d = 0; d < 4; d++)
                {
                    int q = k + (d == 0 ? 1 : d == 1 ? -1 : d == 2 ? AnnexPool.W : -AnnexPool.W);
                    if (AnnexPool.Lvl[q] >= 0 || d == 2) continue; // 手前の縁から落ちる水は床の裏に隠れて見えない
                    float x = AnnexPool.X0 + (q % AnnexPool.W + 0.5f) * AnnexPool.Cell, y = AnnexPool.Y0 + (q / AnnexPool.W + 0.5f) * AnnexPool.Cell;
                    if (x < left - 0.3f || x > right + 0.3f || y < low - 0.3f || y > high + 0.3f) continue;
                    lips.Add(new Lip { Cell = k, Dir = d, X = w.Lx(x), Y = y - w.Dy, To = o });
                }
            }
        }
        _lips = lips.ToArray();
        _splash = Make(root, Kind.Splash, Empty(SplashWide, SplashWide, SplashPpu), new Fall(null, -1, 0f, 0f, default, default), z);
    }

    // 立体を持たない (床と空だけの) 場
    private static Solid Empty(float w, float h, float ppu) => new() { W = (int)(w * ppu), H = (int)(h * ppu), Ppu = ppu, Cell = 1f, Sdf = new byte[1] };

    private static Sheet Make(Transform root, Kind kind, Solid s, Fall f, float z)
    {
        var o = new Sheet { K = kind, F = f, S = s, Paint = GC.AllocateArray<float>(s.W * s.H * 6 + (s.W / 4 + 2) * (s.H / 4 + 2), true), Out = GC.AllocateArray<byte>(s.W * s.H * 4, true) };
        o.Tex = new Texture2D(s.W, s.H, TextureFormat.RGBA32, false) { name = "MrpDrops", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var sp = Sprite.Create(o.Tex, new Rect(0, 0, s.W, s.H), Vector2.zero, s.Ppu, 0, SpriteMeshType.FullRect);
        sp.name = "MrpDrops";
        var go = FxRoot.New("MrpDrops", 0, root);
        go.transform.position = FxMath.V3(f.Wx(s.Sx), s.Sy + f.Dy, z);
        if (f.Flip < 0f) go.transform.localScale = FxMath.V3(-1f, 1f, 1f);
        o.Sr = go.AddComponent<SpriteRenderer>();
        o.Sr.sprite = sp;
        o.Sr.color = _tint;
        o.Sr.enabled = false;
        Sheets.Add(o);
        return o;
    }

    // 床の水が 1 刻み進むたび: 大扉の縁を越えた量を縁ごとに溜める
    internal static void Spill()
    {
        for (int i = 0; i < _lips.Length; i++)
        {
            int f = AnnexPool.Flux[_lips[i].Cell * 4 + _lips[i].Dir];
            if (f > 0) _lips[i].Held += f / UnitAmount;
        }
    }

    // 溜まった量を粒にして落とす (粒の計算が休んでいる間に呼ぶ)
    private static void Drip(Sheet o)
    {
        for (int i = 0; i < _lips.Length; i++)
        {
            ref var l = ref _lips[i];
            if (l.Held < 1f || !ReferenceEquals(l.To, o)) continue;
            int n = FxMath.Min((int)(l.Held * WellSplit), LipMax);
            for (int k = 0; k < n; k++)
            {
                float ox = (l.Dir == 0 ? 1f : l.Dir == 1 ? -1f : 0f) * o.F.Flip, oy = l.Dir == 2 ? 1f : l.Dir == 3 ? -1f : 0f;
                float a = Roll(-0.125f, 0.125f), x = l.X - ox * 0.1f + (oy != 0f ? a : 0f), y = l.Y - oy * 0.1f + (ox != 0f ? a : 0f), sp = WellOut * Roll(0.5f, 1.25f);
                if (!Add(l.To, x, y / Squash, Roll(0.05f, 0.2f), ox * sp + Roll(-0.4f, 0.4f), oy * sp + Roll(-0.3f, 0.3f), Roll(-0.2f, 0.5f), l.Held / n)) break;
            }
            l.Held = 0f;
        }
    }

    // 爆発: 中心のまわりの床の水を跳ね上げる (上げた分は床から減り、落ちた所へ戻る)
    internal static void Blast(float x, float y, float radius)
    {
        var o = _splash;
        if (o == null || o.Busy || o.N > SplashMax) return;
        if (o.N == 0)
        {
            o.F = new Fall(null, -1, x - SplashWide * 0.5f, y - SplashWide * 0.45f, default, default);
            o.Sr.transform.position = FxMath.V3(o.F.Dx, o.F.Dy, y / 1000f - 0.0005f);
        }
        float total = 0f;
        for (int pass = 0; pass < 2; pass++)
        {
            float mass = FxMath.Max(1f, total / SplashMax);
            if (pass == 1 && total < 1f) return;
            for (int k = 0; k < AnnexPool.Hgt.Length; k++)
            {
                int h = AnnexPool.Hgt[k];
                if (h <= 0) continue;
                float cx = AnnexPool.X0 + (k % AnnexPool.W + 0.5f) * AnnexPool.Cell, cy = AnnexPool.Y0 + (k / AnnexPool.W + 0.5f) * AnnexPool.Cell;
                float dx = cx - x, dy = (cy - y) / Squash, d = FxMath.Sqrt(dx * dx + dy * dy);
                if (d >= radius) continue;
                float near = 1f - d / radius, units = h * 0.7f * near / UnitAmount;
                if (pass == 0) { total += units; continue; }
                float want = units / mass;
                int n = (int)(want + (float)Rnd.NextDouble());
                for (int i = 0; i < n; i++)
                {
                    float ux = d > 0.05f ? dx / d : Roll(-1f, 1f), uy = d > 0.05f ? dy / d : Roll(-1f, 1f), sp = (1f + 2.2f * near) * Roll(0.6f, 1.2f);
                    if (!Add(o, cx - o.F.Dx + Roll(-0.12f, 0.12f), (cy - o.F.Dy) / Squash + Roll(-0.2f, 0.2f), Roll(0.05f, 0.25f), ux * sp, uy * sp, Roll(1.6f, 4.2f) * (0.4f + 0.6f * near), mass)) return;
                    AnnexPool.Pour(k, -FxMath.Min(AnnexPool.Hgt[k], (int)(UnitAmount * mass)));
                }
            }
        }
    }

    private static bool Add(Sheet o, float x, float y, float z, float vx, float vy, float vz, float mass)
    {
        if (o.N >= Cap) return false;
        int k = o.N * 4;
        o.Pos[k] = x; o.Pos[k + 1] = y; o.Pos[k + 2] = z; o.Pos[k + 3] = mass;
        o.Vel[k] = vx; o.Vel[k + 1] = vy; o.Vel[k + 2] = vz; o.Vel[k + 3] = (float)Rnd.NextDouble();
        o.Still[o.N] = 0f;
        o.Crowd[o.N++] = 0.5f;
        return true;
    }

    internal static void Clear()
    {
        foreach (var o in Sheets)
        {
            // 作業スレッドが配列を触り終わるまで待つ (1 回は数 ms)
            while (o.Busy) Thread.Yield();
            if (o.Sr) { if (o.Sr.sprite) UnityEngine.Object.Destroy(o.Sr.sprite); UnityEngine.Object.Destroy(o.Sr.gameObject); }
            if (o.Tex) UnityEngine.Object.Destroy(o.Tex);
        }
        Sheets.Clear();
        _lips = Array.Empty<Lip>();
        _splash = null;
        Any = false;
    }

    internal static void SetTint(Color c)
    {
        if (_tint == c) return;
        _tint = c;
        foreach (var o in Sheets) if (o.Sr) o.Sr.color = c;
    }

    // 口 door から 1 秒に q (単位の体積) の水が入る。立体の階段へ流す口なら真
    internal static bool Feed(int door, float q)
    {
        foreach (var o in Sheets)
        {
            if (o.K != Kind.Stair || o.F.Door != door) continue;
            float n = q / (Spacing * Spacing * Spacing), per = FxMath.Min(n, MaxPerSec);
            o.Emit = per;
            o.Mass = per > 0f ? n / per : 1f;
            return true;
        }
        return false;
    }

    // 毎 tick (全員の端末で・Feed の後)
    internal static void Tick(float dt)
    {
        bool any = false;
        foreach (var o in Sheets)
        {
            o.Acc = FxMath.Min(o.Acc + dt, StepDt * 3f);
            if (o.Busy) { any = true; continue; }
            if (o.Ready) Show(o);
            if (o.K == Kind.Well) Drip(o);
            if (o.N == 0 && o.Emit <= 0f) { o.Acc = 0f; continue; }
            any = true;
            int steps = (int)(o.Acc / StepDt);
            if (steps == 0) continue;
            o.Acc -= steps * StepDt;
            float span = steps * StepDt;
            Settle(o, span);
            Pour(o, span);
            Bodies(o);
            o.Steps = steps;
            o.Busy = true;
            ThreadPool.UnsafeQueueUserWorkItem(static s => Work((Sheet)s), o);
        }
        Any = any;
    }

    private static void Work(Sheet o)
    {
        long[] done = o.Done;
        try
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var s = o.S;
            fixed (float* pos = o.Pos, vel = o.Vel, crowd = o.Crowd, tmp = o.Tmp, body = o.Body, paint = o.Paint)
            fixed (int* it = o.Itmp)
            fixed (byte* sdf = s.Sdf, px = o.Out)
            fixed (ushort* depth = s.Depth)
            {
                var a = new StepArgs { Pos = pos, Vel = vel, N = o.N, Sub = 2 * o.Steps, Dt = StepDt * o.Steps, Spacing = Spacing, Sdf = sdf, Nx = s.Nx, Ny = s.Ny, Nz = s.Nz,
                    Cell = s.Cell, Ox = s.Ox, Oy = s.Oy, Oz = s.Oz, Body = body, BodyN = o.BodyN, Floor = o.Floor, Crowd = crowd, Tmp = tmp, TmpN = o.Tmp.Length, Itmp = it, ItmpN = o.Itmp.Length };
                var d = new DrawArgs { Pos = pos, Vel = vel, Crowd = crowd, N = o.N, Spacing = Spacing, Depth = depth, W = s.W, H = s.H, Ppu = s.Ppu, Sx = s.Sx, Sy = s.Sy, Tmp = paint, Out = px, Strands = 1 };
                if (o.K == Kind.Well) { d.Mist = WellMist; d.Strands = WellStrands; d.FadeTop = -WellFade; d.FadeLow = -WellDeep; }
                else if (o.K == Kind.Splash) d.Strands = 3;
                // 計算の間に GC が o と s を動かすことがあるので、読むのはここまで
                _step(&a);
                _draw(&d);
            }
            done[2] += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            done[3]++;
            Volatile.Write(ref done[1], 1);
        }
        finally { Volatile.Write(ref done[0], 0); }
    }

    private static void Show(Sheet o)
    {
        o.Ready = false;
        if (!o.Tex || !o.Sr) return;
        bool on = o.N > 0;
        if (on)
        {
            fixed (byte* p = o.Out) o.Tex.LoadRawTextureData((IntPtr)p, o.Out.Length);
            o.Tex.Apply(false, false);
        }
        if (on != o.Shown) { o.Sr.enabled = on; o.Shown = on; }
    }

    // 床に着いた粒を床の水へ渡し、上の階の床の上へあふれた粒を外す
    private static void Settle(Sheet o, float dt)
    {
        int n = 0;
        var p = o.Pos; var v = o.Vel;
        for (int i = 0; i < o.N; i++)
        {
            int k = i * 4;
            float x = p[k], y = p[k + 1], z = p[k + 2];
            bool gone = o.K == Kind.Stair && z > TopZ - 0.06f && FxMath.Abs(x - o.F.Hole.x) > HoleHalf + 0.15f || !float.IsFinite(x + y + z);
            if (o.K == Kind.Well) gone = z < -WellDeep || !float.IsFinite(x + y + z);
            else if (o.K == Kind.Splash && !AnnexPool.FloorAt(o.F.Wx(x), y * Squash + o.F.Dy))
            {
                // 壁に当たって跳ね返る (床の大扉の上では、そのまま下へ消える)
                int c = AnnexPool.CellAt(o.F.Wx(x), y * Squash + o.F.Dy);
                if (c >= 0 && AnnexPool.Lvl[c] < 0) gone |= z < Low;
                else
                {
                    p[k] = x -= v[k] * dt * 1.5f; p[k + 1] = y -= v[k + 1] * dt * 1.5f;
                    v[k] *= -0.25f; v[k + 1] *= -0.25f;
                    o.Still[i] += dt;
                    gone |= o.Still[i] > Rest;
                }
            }
            else if (!gone && z < Low)
            {
                int cell = AnnexPool.CellAt(o.F.Wx(x), y * Squash + z * Rise + o.F.Dy);
                bool room = cell >= 0 && AnnexPool.Open[cell] != 0;
                o.Still[i] += dt;
                if (o.Still[i] > (room ? RestOut : Rest))
                {
                    int to = room ? cell : o.K == Kind.Splash ? AnnexPool.FloorNear(o.F.Wx(x), y * Squash + o.F.Dy) : AnnexPool.FloorNear(o.F.Wx(o.F.Foot.x) + Roll(-HoleHalf, HoleHalf), o.F.Foot.y + o.F.Dy); // 階段の下に溜まった水は、下の段の先の床へ
                    if (to >= 0) AnnexPool.Pour(to, (int)(UnitAmount * p[k + 3]));
                    gone = true;
                }
            }
            else o.Still[i] = 0f;
            if (gone) continue;
            if (n != i)
            {
                int q = n * 4;
                p[q] = x; p[q + 1] = y; p[q + 2] = z; p[q + 3] = p[k + 3];
                v[q] = v[k]; v[q + 1] = v[k + 1]; v[q + 2] = v[k + 2]; v[q + 3] = v[k + 3];
                o.Still[n] = o.Still[i];
                o.Crowd[n] = o.Crowd[i];
            }
            n++;
        }
        o.N = n;
    }

    private static float Roll(float a, float b) => a + (float)Rnd.NextDouble() * (b - a);

    private static void Pour(Sheet o, float dt)
    {
        o.Clock += o.Emit * dt;
        float y0 = (o.F.Hole.y - TopZ * Rise) / Squash;
        for (; o.Clock >= 1f; o.Clock -= 1f)
        {
            if (!Add(o, o.F.Hole.x + Roll(-HoleHalf, HoleHalf), y0 - Roll(0.12f, 0.4f), TopZ - Roll(0f, 0.1f), 0f, -1.2f, 0f, o.Mass)) { o.Clock = 0f; break; }
        }
    }

    // 階段にいる人 (足元の高さは、足元の画素に写っている面の高さ)
    private static void Bodies(Sheet o)
    {
        o.BodyN = 0;
        if (o.K != Kind.Stair) return;
        var s = o.S;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (o.BodyN >= MaxBodies) break;
            if (!p || !p.Data || p.Data.IsDead || p.inVent) continue;
            Vector2 at = p.GetTruePosition();
            if (!Under(o, at.x, at.y, out float y, out float z)) continue;
            int k = o.BodyN++ * 5;
            o.Body[k] = o.F.Lx(at.x); o.Body[k + 1] = y; o.Body[k + 2] = z - 0.05f; o.Body[k + 3] = 0.2f; o.Body[k + 4] = 0.85f;
        }
    }

    // 世界の点に写っている面の、床の奥行きと高さ
    private static bool Under(Sheet o, float wx, float wy, out float y, out float z)
    {
        var s = o.S;
        y = z = 0f;
        float sy = wy - o.F.Dy;
        int i = (int)FxMath.Floor((o.F.Lx(wx) - s.Sx) * s.Ppu), j = (int)FxMath.Floor((sy - s.Sy) * s.Ppu);
        if (i < 0 || j < 0 || i >= s.W || j >= s.H) return false;
        int d = s.Depth[j * s.W + i];
        if (d == 0) return false;
        z = (d / 800f - 40f) * Squash;
        y = (sy - z * Rise) / Squash;
        return true;
    }

    // 階段の上の点の水の深さと流れ (絵の向き・単位/秒)。まわりの粒の量から出す
    internal static float CurrentAt(float wx, float wy, out float vx, out float vy)
    {
        vx = vy = 0f;
        const float Reach = 0.32f;
        foreach (var o in Sheets)
        {
            if (o.K != Kind.Stair || o.N == 0 || o.Busy || !Under(o, wx, wy, out float y, out float z)) continue;
            float x = o.F.Lx(wx), sum = 0f;
            for (int i = 0; i < o.N; i++)
            {
                int k = i * 4;
                float dx = o.Pos[k] - x, dy = o.Pos[k + 1] - y, dz = o.Pos[k + 2] - z;
                if (dx * dx + dy * dy > Reach * Reach || dz < -0.25f || dz > 0.6f) continue;
                sum += o.Pos[k + 3];
                vx += o.Vel[k] * o.Pos[k + 3];
                vy += (o.Vel[k + 1] * Squash + o.Vel[k + 2] * Rise) * o.Pos[k + 3];
            }
            if (sum <= 0f) return 0f;
            vx *= o.F.Flip / sum; vy /= sum;
            return sum * (Spacing * Spacing * Spacing) / (3.14159f * Reach * Reach);
        }
        return 0f;
    }

    // 音の大きさ用: 階段を流れる水・大扉から落ちる水の勢い (0〜1)
    internal static float Stream(int door) => Force(Kind.Stair, 900f, door);
    internal static float Roar => Force(Kind.Well, 700f, -1);

    private static float Force(Kind k, float full, int door)
    {
        int n = 0;
        foreach (var o in Sheets) if (o.K == k && o.F.Door == door) n += o.N;
        return FxMath.Sqrt(FxMath.Clamp01(n / full));
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder("drops");
        foreach (var o in Sheets) sb.Append($"[{o.K} n={o.N} emit={o.Emit:0} mass={o.Mass:0.00} bodies={o.BodyN} {(o.Runs > 0 ? o.Ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / o.Runs : 0):0.00}ms]");
        return sb.ToString();
    }
}
