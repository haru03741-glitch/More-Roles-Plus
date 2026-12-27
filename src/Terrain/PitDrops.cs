using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MoreRolesPlus.Core;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 足場から床下の穴へこぼれて溜まる水 (スケルドの武器庫とシールド)。穴ごとの立体 (Resources/Pits/<船>.pits・配管や太い胴の形) の上を粒で流し、
// 底に溜まった水の高さを物の高さと画素ごとに比べて描く (native/src/water_drops.cpp・water_pit.cpp)。
//   - こぼれる量 = 縁を約 0.05 ずつに区切り、内側の升の水の深さと、縁の帯・手すりの高さから決める。浅いうちは帯の低い所から柱の間を抜け、
//     横棒の下端に届くと下から押し出され、上端を越えると棒の上からも落ちる。柱に当たる分は両脇へ回る
//   - 穴の底では、升ごとの底の高さ (溝・細い配管・太い胴) に沿って浅い水として流れる (mrp_pit_flow)。量の合計は穴の水位から決める
//   - 穴が満ちると水面は足場の水とそろい、足場が乾いても穴の水は残って少しずつ引く
//   - 見た目だけ。水の計算の量は変えない (穴へ落ちた分は足場から減らない)。粒は端末ごとに少し違ってよい
//   - 溜まる計算は画面の外でも続け、粒と絵は画面に入っている穴だけ作業スレッドで回す
internal static unsafe class PitDrops
{
    private const float Squash = 0.58f, Rise = 0.81462f, Spacing = 0.13f, StepDt = 1f / 30f, FillDt = 0.1f;
#if ANDROID
    private const int Cap = 380;
    private const float MaxPerSec = 260f;      // 1 つの穴に 1 秒に出す粒の上限 (超える水は粒 1 つの量を増やす)
#else
    private const int Cap = 900;
    private const float MaxPerSec = 620f;
#endif
    private const int Near = 32, Hash = 4097, Keep = 160, KeepEvery = 10;
    private const float Unit = Spacing * Spacing * Spacing, SplitTo = 0.16f;
    private const float Weir = 0.35f;                          // 縁を越える勢い (越えた高さの 1.5 乗に掛ける)
    private const int RimN = 9, LipN = 9;                      // 縁ごとの値の数: 表 / 絵へ渡す分
    private const float PostR = 0.045f, Inset = 0.06f;         // 手すりの柱の半径・粒を出す所 (縁から内へ)
    private const float Side = 0.2f;                           // 外向きの奥行きがこれより小さい縁 (手前向き・横向き) は、越えた水を手すりの手前に描く (water_pit.cpp と同じ)
    private const float LinkMax = 0.13f;                       // 隣り合う縁とみなす距離
    private const float Seep = 0.012f;                         // 足場が乾いた後に底の溝から引く速さ (1 秒)
    private const float Cling = 14f, Drag = 3f, Cohere = 0.1f, ViewPad = 0.5f;

    private sealed class Pit
    {
        internal float Deep, Cell, X0, Y0, Ppu, Sx, Sy;
        internal int Nx, Ny, Nz, W, H;
        internal byte[] Sdf;
        internal short[] Hit, Top;
        // 縁ごと: 表 (x・絵の縦・外向き x y・長さ・越え始める高さ・横棒の下・横棒の上・柱の所なら 1 + 足場の絵に描き込まれた手すりなら 2) / 内側の水の深さ / 横棒の下と上の、まだ粒にしていない量と勢い
        internal float[] Area, Rim, Head, Raw, Under, Over, Rate, RateOver;
        internal int[] Prev, Next, Left, Right, Cells; // 隣の縁・柱に当たる水が回る先 (無ければ -1)・深さを見る升
        internal float[] Posts;                   // 柱ごと x・奥行き・足元の高さ・半径・高さ
        internal int Bx, By, PostN;               // 底の升
        internal float Bed;
        internal float[] BedZ, BedD, BedQx, BedQy, Eta, Churn, BedTmp;
        internal volatile bool Fresh;
        internal bool Fore, ForeShown, HasFore;
        internal byte[] ForeOut;
        internal Texture2D ForeTex;
        internal Sprite ForeSp;
        internal SpriteRenderer ForeSr, ForeDark;
        internal float Level, Acc, Flow, Dry, Time;
        internal bool Seen, Shown;
        internal volatile bool Busy, Ready;
        internal int N, Steps;
        internal float[] Pos, Vel, Crowd, Skin, Tmp, Age, Paint, Kept, Lip;
        internal int[] Itmp;
        internal byte[] Out;
        internal Texture2D Tex;
        internal Sprite Sp;
        internal SpriteRenderer Sr, Dark;
        internal float X1 => Sx + W / Ppu;
        internal float Y1 => Sy + H / Ppu;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PitArgs
    {
        public float* Pos, Vel, Crowd, Skin; public int N; public float Spacing;
        public int W, H; public float Ppu, Sx, Sy, Level, Time;
        public short* Hit, Top; public float* Film, Wet, Foam, Thick, White, Tmp;
        public float Deep; public float* Lip; public int Lips; public byte* Out, Front;
        public float* Eta, Churn; public int Bw, Bh; public float Cell, Bx, By;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlowArgs
    {
        public float* Bed, Depth, Qx, Qy, Eta, Churn, Tmp;
        public int Nx, Ny; public float Cell, Ox, Oy, Level, Dt; public int Steps, Fresh;
        public float* Pos; public int N; public float* Lip; public int Lips; public float Rim;
    }

    private static Pit[] _pits = Array.Empty<Pit>();
    private static int _gen = -1;
    private static float _fill;
    private static long _last, _ticks, _runs, _worst;
    private static delegate* unmanaged[Cdecl]<AnnexDrops.StepArgs*, int> _step;
    private static delegate* unmanaged[Cdecl]<PitArgs*, void> _draw;
    private static delegate* unmanaged[Cdecl]<FlowArgs*, void> _flow;
    private static readonly System.Random Rnd = new();
    private static Material _mat;
    private static AudioSource _src;
    private static int _vol = -1, _soundWait;
    // 時戻しで水位も戻すための記録 (水の計算の刻み・穴ごとの水位)
    private static readonly int[] KeptAt = new int[Keep];
    private static float[] _keptLevel = Array.Empty<float>();
    private static int _kept;
    private static volatile int _rewindTo = -1;
    private static bool _asleep;
    private static readonly System.Collections.Generic.List<(Vector4 Box, float Z)> Rails = new(); // 人と同じか手前の奥行きに立つ手すりの絵 (反転前の範囲と z)

    // 片づけた時の水位。船を替えて元の船へ戻ると、足場の水と一緒に続きから
    private static float[] _left = Array.Empty<float>();
    private static int _leftGen = -1;

    internal static bool Enabled = true;

    private static float Local(float x) => MapFlip.Flipped ? MapFlip.Mirror(x) : x;
    private static float Roll(float a, float b) => a + (float)Rnd.NextDouble() * (b - a);

    // 船が替わったら穴の立体を読む (表の無い船は何もしない)
    internal static void Prepare()
    {
        if (_gen == GameClock.TerrainGen || !ShipStatus.Instance) return;
        Clear();
        _gen = GameClock.TerrainGen;
        if (_step == null)
        {
            _step = (delegate* unmanaged[Cdecl]<AnnexDrops.StepArgs*, int>)Native.MrpNative.Export("mrp_drops_step");
            _draw = (delegate* unmanaged[Cdecl]<PitArgs*, void>)Native.MrpNative.Export("mrp_pit_draw");
            _flow = (delegate* unmanaged[Cdecl]<FlowArgs*, void>)Native.MrpNative.Export("mrp_pit_flow");
        }
        if (_step == null || _draw == null || _flow == null) return;
        string name = ShipStatus.Instance.name.Replace("(Clone)", "");
        using var st = typeof(PitDrops).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Pits.{name}.pits");
        if (st == null) return;
        using var r = new BinaryReader(st);
        if (new string(r.ReadChars(4)) != "MRPI") return;
        var pits = new Pit[r.ReadUInt16()];
        for (int i = 0; i < pits.Length; i++)
        {
            var p = pits[i] = new Pit { Deep = r.ReadSingle(), Cell = r.ReadSingle(), X0 = r.ReadSingle(), Y0 = r.ReadSingle(), Nx = r.ReadUInt16(), Ny = r.ReadUInt16(), Nz = r.ReadUInt16() };
            p.Sdf = Pinned<byte>(p.Nx * p.Ny * p.Nz);
            Fill(st, p.Sdf);
            p.Ppu = r.ReadSingle(); p.Sx = r.ReadSingle(); p.Sy = r.ReadSingle(); p.W = r.ReadUInt16(); p.H = r.ReadUInt16();
            p.Hit = Pinned<short>(p.W * p.H); Fill(st, MemoryMarshal.AsBytes(p.Hit.AsSpan()));
            p.Top = Pinned<short>(p.W * p.H); Fill(st, MemoryMarshal.AsBytes(p.Top.AsSpan()));
            p.Area = new float[p.Nz]; Fill(st, MemoryMarshal.AsBytes(p.Area.AsSpan()));
            int n = r.ReadUInt16();
            p.Rim = new float[n * RimN]; Fill(st, MemoryMarshal.AsBytes(p.Rim.AsSpan()));
            p.Head = new float[n]; p.Raw = new float[n]; p.Under = new float[n]; p.Over = new float[n]; p.Rate = new float[n]; p.RateOver = new float[n];
            p.Lip = Pinned<float>(n * LipN);
            Link(p, n);
            p.PostN = r.ReadUInt16();
            p.Posts = Pinned<float>(p.PostN * 5 + 1);
            for (int k = 0; k < p.PostN; k++)
            {
                p.Posts[k * 5] = r.ReadSingle(); p.Posts[k * 5 + 1] = r.ReadSingle() / Squash;
                p.Posts[k * 5 + 2] = p.Deep - 0.05f; p.Posts[k * 5 + 3] = PostR; p.Posts[k * 5 + 4] = 0.38f;
            }
            p.Bx = r.ReadUInt16(); p.By = r.ReadUInt16(); p.Bed = r.ReadSingle();
            int m = p.Bx * p.By;
            var bed = new short[m]; Fill(st, MemoryMarshal.AsBytes(bed.AsSpan()));
            p.BedZ = Pinned<float>(m);
            for (int k = 0; k < m; k++) p.BedZ[k] = bed[k] * 0.001f;
            p.Fresh = true;
#if ANDROID
            Coarser(p);
#endif
        }
        _keptLevel = new float[Keep * pits.Length];
        Array.Fill(KeptAt, int.MaxValue);
        if (_leftGen == _gen && _left.Length == pits.Length) for (int i = 0; i < pits.Length; i++) pits[i].Level = _left[i];
        _pits = pits;
    }

    // 縁の並びのつながりと、柱に当たる水が回る先
    private static void Link(Pit p, int n)
    {
        p.Prev = new int[n]; p.Next = new int[n]; p.Left = new int[n]; p.Right = new int[n];
        for (int i = 0; i < n; i++) { p.Prev[i] = i > 0 && Beside(p, i - 1, i) ? i - 1 : i; p.Next[i] = i < n - 1 && Beside(p, i, i + 1) ? i + 1 : i; }
        for (int i = 0; i < n; i++) { p.Left[i] = Past(p, i, p.Prev); p.Right[i] = Past(p, i, p.Next); p.HasFore |= p.Rim[i * RimN + 3] < -0.7f && p.Rim[i * RimN + 7] < 8f; }
    }

    private static bool Beside(Pit p, int a, int b)
    {
        float dx = p.Rim[a * RimN] - p.Rim[b * RimN], dy = (p.Rim[a * RimN + 1] - p.Rim[b * RimN + 1]) / Squash;
        return dx * dx + dy * dy < LinkMax * LinkMax;
    }

    private static bool IsPost(Pit p, int i) => ((int)p.Rim[i * RimN + 8] & 1) != 0;

    private static int Past(Pit p, int i, int[] way)
    {
        for (int k = way[i], last = i; k != last; last = k, k = way[k]) if (!IsPost(p, k)) return k;
        return -1;
    }

#if ANDROID
    // 端末では絵の画素を 1.5 倍粗くする (描く画素が半分以下になる)
    private static void Coarser(Pit p)
    {
        const float K = 1.5f;
        int w = (int)(p.W / K), h = (int)(p.H / K);
        var hit = Pinned<short>(w * h); var top = Pinned<short>(w * h);
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int k = (int)((y + 0.5f) * K) * p.W + (int)((x + 0.5f) * K);
            hit[y * w + x] = p.Hit[k]; top[y * w + x] = p.Top[k];
        }
        p.Hit = hit; p.Top = top; p.W = w; p.H = h; p.Ppu /= K;
    }
#endif

    private static T[] Pinned<T>(int n) => GC.AllocateArray<T>(n, true);

    private static void Fill(Stream st, Span<byte> into)
    {
        while (into.Length > 0)
        {
            int n = st.Read(into);
            if (n <= 0) throw new EndOfStreamException();
            into = into[n..];
        }
    }

    // 水の計算が時戻しで刻み at の記録へ戻った
    internal static void NoteRewind(int at) => _rewindTo = at;

    internal static void Tick()
    {
        if (_pits.Length == 0 || !Enabled) return;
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
        if (_rewindTo >= 0) Rewound();
        _fill += dt;
        if (_fill >= FillDt)
        {
            foreach (var p in _pits) Pour(p, _fill);
            _fill = 0f;
            Remember();
            Look();
        }
        foreach (var p in _pits) Run(p, dt);
        Sound();
    }

    // 逆再生は、戻った先より後に出た絵を物ごと隠し、鳴っていた音も止める。戻った後にまた使うので起こす
    private static void Wake()
    {
        _asleep = false;
        foreach (var p in _pits)
        {
            if (p.Sr) p.Sr.gameObject.SetActive(true);
            if (p.ForeSr) p.ForeSr.gameObject.SetActive(true);
        }
        if (_src) { _src.gameObject.SetActive(true); if (!_src.isPlaying) _src.Play(); }
    }

    private static float Lift(float e) => e <= 0f ? 0f : e * FxMath.Sqrt(e);

    // 縁の内側で深さを見る升。縁のすぐ内側は当たり判定で升が閉じている所があるので、内へ順に 3 つ
    private static void FindCells(Pit p)
    {
        int n = p.Head.Length;
        p.Cells = new int[n * 3];
        for (int i = 0; i < n; i++) for (int k = 0; k < 3; k++)
        {
            float lx = p.Rim[i * RimN] - p.Rim[i * RimN + 2] * 0.16f * (k + 1), y = p.Rim[i * RimN + 1] - p.Rim[i * RimN + 3] * Squash * 0.16f * (k + 1);
            p.Cells[i * 3 + k] = WaterSim.CellOf(MapFlip.Flipped ? MapFlip.Mirror(lx) : lx, y);
        }
    }

    // 縁の内側の深さと手すりの形から、こぼれる量と穴の水位を進める
    private static void Pour(Pit p, float dt)
    {
        bool ready = WaterSim.Ready;
        if (!ready) { p.Level = 0f; p.Flow = 0f; p.Cells = null; Array.Clear(p.Head); Drop(p); return; }
        if (p.Cells == null) FindCells(p);
        int n = p.Head.Length, wet = 0;
        float sum = 0f, back = FxMath.Max(0f, p.Level - p.Deep), into = 0f;
        for (int i = 0; i < n; i++)
        {
            int best = 0;
            for (int k = 0; k < 3 && best <= 0; k++) best = WaterSim.DepthCell(p.Cells[i * 3 + k]);
            p.Raw[i] = best / (float)WaterSim.Full;
            p.Rate[i] = 0f;
        }
        for (int i = 0; i < n; i++)
        {
            // 深さの升は縁の区切りより粗いので、隣とならす
            float h = p.Raw[i] * 0.5f + (p.Raw[p.Prev[i]] + p.Raw[p.Next[i]]) * 0.25f;
            p.Head[i] = h;
            p.RateOver[i] = 0f;
            if (h > 0.004f) { wet++; sum += h; }
            float net = h - back;
            if (net <= 0f || h <= p.Rim[i * RimN + 5]) continue;
            // 穴の水面が足場まで来ると、その分だけ押し返される
            float q = Weir * p.Rim[i * RimN + 4] * net / h * dt;
            float under = q * (Lift(h - p.Rim[i * RimN + 5]) - Lift(h - p.Rim[i * RimN + 6])), over = q * Lift(h - p.Rim[i * RimN + 7]);
            p.RateOver[i] = over;
            if (!IsPost(p, i)) { p.Rate[i] += under; continue; }
            // 柱に当たる水は両脇へ回り、そこだけ勢いが増す
            int l = p.Left[i], r = p.Right[i];
            if (l >= 0) p.Rate[l] += r >= 0 ? under * 0.4f : under * 0.8f;
            if (r >= 0) p.Rate[r] += l >= 0 ? under * 0.4f : under * 0.8f;
        }
        for (int i = 0; i < n; i++)
        {
            into += p.Rate[i] + p.RateOver[i];
            if (p.Seen) { p.Under[i] += p.Rate[i] / Unit; p.Over[i] += p.RateOver[i] / Unit; }
        }
        p.Flow += (into / dt / Unit - p.Flow) * 0.3f;
        float top = p.Deep + (wet > 0 ? sum / wet : 0f);
        p.Level += into / FxMath.Max(0.5f, p.Area[FxMath.Clamp((int)(p.Level / p.Cell), 0, p.Nz - 1)]);
        // 満ちたら足場の水面とそろう (足場の水が引けば一緒に下がる)
        if (p.Level > p.Deep) p.Level += (top - p.Level) * FxMath.Min(1f, dt * 3f);
        if (wet == 0) p.Level = FxMath.Max(0f, FxMath.Min(p.Level, p.Deep) - Seep * dt);
    }

    private static void Drop(Pit p) { Array.Clear(p.Under); Array.Clear(p.Over); }

    private static void Remember()
    {
        int step = WaterSim.Step;
        if (_kept > 0 && step - KeptAt[(_kept - 1) % Keep] < KeepEvery) return;
        int at = _kept++ % Keep;
        KeptAt[at] = step;
        for (int i = 0; i < _pits.Length; i++) _keptLevel[at * _pits.Length + i] = _pits[i].Level;
    }

    private static void Rewound()
    {
        int to = _rewindTo;
        _rewindTo = -1;
        int best = -1;
        for (int i = 0; i < FxMath.Min(_kept, Keep); i++)
            if (KeptAt[i] <= to && KeptAt[i] >= 0 && (best < 0 || KeptAt[i] > KeptAt[best])) best = i;
        for (int i = 0; i < _pits.Length; i++)
        {
            var p = _pits[i];
            p.Level = best < 0 ? 0f : _keptLevel[best * _pits.Length + i];
            Drop(p);
            p.Fresh = true;
            if (!p.Busy) p.N = 0;
        }
        // 戻った先より前の記録は残す (続けてもっと前へ戻ることがある)
        while (_kept > 0 && KeptAt[(_kept - 1) % Keep] > to) { KeptAt[(_kept - 1) % Keep] = int.MaxValue; _kept--; }
    }

    private static void Look()
    {
        var cam = Camera.main;
        bool any = cam && !MeetingHud.Instance;
        float cx = 0f, cy = 0f, hh = 0f, hw = 0f;
        if (any)
        {
            var c = cam.transform.position;
            cx = Local(c.x); cy = c.y; hh = cam.orthographicSize + ViewPad; hw = cam.orthographicSize * cam.aspect + ViewPad;
        }
        foreach (var p in _pits) p.Seen = any && p.X1 > cx - hw && p.Sx < cx + hw && p.Y1 > cy - hh && p.Sy < cy + hh;
    }

    private static void Run(Pit p, float dt)
    {
        if (p.Busy) { p.Acc = FxMath.Min(p.Acc + dt, StepDt * 3f); return; }
        if (p.Ready) Show(p);
        if (!p.Seen)
        {
            p.N = 0; p.Acc = 0f; p.Dry = 0f; p.Fresh = true;
            Drop(p);
            if (p.Shown) Hide(p);
            return;
        }
        if (p.N > 0 || p.Flow > 0.5f || p.Level > 0f) p.Dry = 10f;
        else if ((p.Dry -= dt) <= 0f) { if (p.Shown) Hide(p); return; }
        p.Acc = FxMath.Min(p.Acc + dt, StepDt * 3f);
        int steps = (int)(p.Acc / StepDt);
        if (steps == 0 || !Ensure(p)) return;
        p.Acc -= steps * StepDt;
        p.Steps = steps;
        p.Time += steps * StepDt;
        Settle(p, steps * StepDt);
        Emit(p);
        p.Busy = true;
        ThreadPool.UnsafeQueueUserWorkItem(static s => Work(s), p, false);
    }

    private static void Hide(Pit p)
    {
        p.Shown = false;
        if (p.Sr) p.Sr.enabled = false;
        if (p.Dark) p.Dark.enabled = false;
        ShowFore(p, false);
        if (p.Kept != null) Array.Clear(p.Kept);
    }

    private static bool Ensure(Pit p)
    {
        if (p.Sr) return true;
        if (!MrpBundle.WaterMaterial) return false;
        if (p.Pos == null)
        {
            p.Pos = Pinned<float>(Cap * 4); p.Vel = Pinned<float>(Cap * 4); p.Crowd = Pinned<float>(Cap); p.Skin = Pinned<float>(Cap); p.Age = new float[Cap];
            p.Tmp = Pinned<float>(Cap * 12); p.Itmp = Pinned<int>(Cap * (3 + Near) + Hash);
            p.Paint = Pinned<float>(p.W * p.H * 3); p.Kept = Pinned<float>(p.W * p.H * 3); p.Out = Pinned<byte>(p.W * p.H * 4);
            int m = p.Bx * p.By;
            p.BedD = Pinned<float>(m); p.BedQx = Pinned<float>(m); p.BedQy = Pinned<float>(m); p.Eta = Pinned<float>(m); p.Churn = Pinned<float>(m); p.BedTmp = Pinned<float>(m * 2);
            if (p.HasFore) p.ForeOut = Pinned<byte>(p.W * p.H * 4);
        }
        p.Tex = new Texture2D(p.W, p.H, TextureFormat.RGBA32, false) { name = "MrpPit", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var sp = Sprite.Create(p.Tex, new Rect(0, 0, p.W, p.H), Vector2.zero, p.Ppu, 0, SpriteMeshType.FullRect);
        sp.name = "MrpPit";
        p.Sp = sp;
        var go = FxRoot.New("MrpPit");
        // 足場の絵と灯りの筒のすぐ手前・手すりの奥。足場の床の奥行きから決める
        int mid = p.Head.Length / 2;
        float rx = p.Rim[mid * RimN] - p.Rim[mid * RimN + 2] * 0.3f, ry = p.Rim[mid * RimN + 1] - p.Rim[mid * RimN + 3] * 0.17f;
        float z = DamageMap.FrontZ(FxMath.V2(MapFlip.Flipped ? MapFlip.Mirror(rx) : rx, ry));
        go.transform.position = FxMath.V3(MapFlip.Flipped ? MapFlip.Mirror(p.Sx) : p.Sx, p.Sy, z - 0.115f);
        // 親 (船) が裏返っている時は、親の向きと合わせて世界で裏返しになるように
        Vector3 own = go.transform.localScale, all = go.transform.lossyScale;
        go.transform.localScale = FxMath.V3(own.x / all.x * (MapFlip.Flipped ? -1f : 1f), own.y / all.y, 1f);
        p.Sr = go.AddComponent<SpriteRenderer>();
        p.Sr.sprite = sp;
        if (!_mat)
        {
            _mat = new Material(MrpBundle.WaterMaterial) { name = "MrpPit", hideFlags = HideFlags.DontUnloadUnusedAsset };
            _mat.SetFloat("_Mode", 5f);
        }
        p.Sr.sharedMaterial = _mat;
        p.Sr.enabled = false;
        p.Dark = ShadowView.Copy(go, sp, ShadowView.Pit, Color.white, 0.0015f);
        if (p.HasFore) MakeFore(p, go);
        return true;
    }

    // 手前向きの縁で横棒を越えた水は、手すりの絵の手前に重ねる
    private static void MakeFore(Pit p, GameObject back)
    {
        if (Rails.Count == 0) FindRails();
        float z = float.MaxValue;
        foreach (var (b, rz) in Rails)
            if (b.z > p.Sx && b.x < p.X1 && b.w > p.Sy && b.y < p.Y1) z = FxMath.Min(z, rz);
        if (z == float.MaxValue) { p.HasFore = false; return; }
        p.ForeTex = new Texture2D(p.W, p.H, TextureFormat.RGBA32, false) { name = "MrpPitFore", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        p.ForeSp = Sprite.Create(p.ForeTex, new Rect(0, 0, p.W, p.H), Vector2.zero, p.Ppu, 0, SpriteMeshType.FullRect);
        p.ForeSp.name = "MrpPitFore";
        var go = FxRoot.New("MrpPitFore");
        var at = back.transform.position;
        go.transform.position = FxMath.V3(at.x, at.y, z - 0.0002f);
        go.transform.localScale = back.transform.localScale;
        p.ForeSr = go.AddComponent<SpriteRenderer>();
        p.ForeSr.sprite = p.ForeSp;
        p.ForeSr.sharedMaterial = _mat;
        p.ForeSr.enabled = false;
        p.ForeDark = ShadowView.Copy(go, p.ForeSp, ShadowView.Pit, Color.white, 0.0016f);
    }

    private static void FindRails()
    {
        foreach (var sr in ShipStatus.Instance.GetComponentsInChildren<SpriteRenderer>(false))
        {
            if (!sr) continue;
            // 人より奥の手すりは、手前向きの縁には立っていない
            float z = sr.transform.position.z;
            if (z >= 1f) continue;
            var sp = sr.sprite;
            if (!sp || !PropSim.RimArt(sp.name)) continue;
            var b = sr.bounds;
            Vector3 mn = b.min, mx = b.max;
            float x0 = Local(mn.x), x1 = Local(mx.x);
            Rails.Add((FxMath.V4(FxMath.Min(x0, x1), mn.y, FxMath.Max(x0, x1), mx.y), z));
        }
    }

    private static void ShowFore(Pit p, bool on)
    {
        if (p.ForeShown == on) return;
        p.ForeShown = on;
        if (p.ForeSr) p.ForeSr.enabled = on;
        if (p.ForeDark) p.ForeDark.enabled = on;
    }

    // 着いて少し経った粒を片づける (水が溜まっていれば水面ですぐ・乾いた底では流れてから)
    private static void Settle(Pit p, float dt)
    {
        int n = 0;
        float rest = p.Level > 0.05f ? 0.16f : 1.1f, low = p.Level + 0.12f;
        for (int i = 0; i < p.N; i++)
        {
            int a = i * 4;
            float x = p.Pos[a], y = p.Pos[a + 1], z = p.Pos[a + 2];
            if (!float.IsFinite(x + y + z) || x < p.X0 || x > p.X0 + p.Nx * p.Cell || y < p.Y0 || y > p.Y0 + p.Ny * p.Cell) continue;
            if (z < low && (p.Age[i] += dt) > rest) continue;
            if (z >= p.Deep && (p.Age[i] += dt) > 2f) continue; // 足場の上へ戻った粒
            if (n != i)
            {
                int b = n * 4;
                for (int j = 0; j < 4; j++) { p.Pos[b + j] = p.Pos[a + j]; p.Vel[b + j] = p.Vel[a + j]; }
                p.Age[n] = p.Age[i]; p.Crowd[n] = p.Crowd[i]; p.Skin[n] = p.Skin[i];
            }
            n++;
        }
        p.N = n;
    }

    private static void Emit(Pit p)
    {
        float mass = FxMath.Max(SplitTo, p.Flow / MaxPerSec);
        bool full = p.Level > p.Deep - 0.05f; // 満ちた後は水面がつながっているので粒を出さない
        p.Fore = false;
        for (int i = 0; i < p.Head.Length; i++)
        {
            int l = i * LipN, a = i * RimN;
            float h = p.Head[i], lo = p.Rim[a + 6], hi = p.Rim[a + 7], thick = FxMath.Min(h, lo);
            bool post = IsPost(p, i);
            float want = full || post ? 0f : FxMath.Clamp01((h - p.Rim[a + 5]) * 2.5f), above = full ? 0f : FxMath.Clamp01((h - hi) * 6f);
            p.Lip[l] = p.Rim[a]; p.Lip[l + 1] = p.Rim[a + 1] / Squash; p.Lip[l + 2] = p.Rim[a + 2]; p.Lip[l + 3] = p.Rim[a + 3];
            p.Lip[l + 4] += (want - p.Lip[l + 4]) * 0.15f; p.Lip[l + 5] += (above - p.Lip[l + 5]) * 0.15f;
            p.Lip[l + 6] = thick / Rise; p.Lip[l + 7] = p.Deep + hi / Rise;
            p.Lip[l + 8] = p.Rim[a + 8] > 1.5f ? FxMath.Clamp01((h - lo) / (hi - lo)) : 0f;
            if (p.HasFore && p.Lip[l + 8] > 0.02f) p.Fore = true;
            if (p.HasFore && p.Lip[l + 5] > 0.02f && p.Rim[a + 3] < Side) p.Fore = true;
            if (full) { p.Under[i] = p.Over[i] = 0f; continue; }
            // 横棒の下端まで水が来ると、棒の下から押し出されて勢いが増す
            Throw(p, a, ref p.Under[i], mass, 0.25f + 1.2f * FxMath.Sqrt(h) + 1.6f * FxMath.Max(0f, h - lo), Inset, p.Deep + 0.07f, FxMath.Max(0.02f, thick / Rise - 0.09f));
            Throw(p, a, ref p.Over[i], mass, 0.25f + 1.2f * FxMath.Sqrt(FxMath.Max(0f, h - hi)), 0.02f, p.Lip[l + 7] + 0.05f, 0.04f);
        }
    }

    private static void Throw(Pit p, int a, ref float held, float mass, float sp, float inset, float z, float span)
    {
        while (true)
        {
            float m = mass * Roll(0.6f, 1.4f); // 縁が一斉に出して脈を打たないように
            if (held < m) return;
            if (p.N >= Cap) { held = 0f; return; }
            float ox = p.Rim[a + 2], oy = p.Rim[a + 3], side = Roll(-0.03f, 0.03f), v = sp * Roll(0.7f, 1.25f);
            int k = p.N * 4;
            p.Pos[k] = p.Rim[a] - ox * inset - oy * side;
            p.Pos[k + 1] = p.Rim[a + 1] / Squash - oy * inset + ox * side;
            p.Pos[k + 2] = z + Roll(0f, span);
            p.Pos[k + 3] = m;
            p.Vel[k] = ox * v; p.Vel[k + 1] = oy * v; p.Vel[k + 2] = 0f; p.Vel[k + 3] = (float)Rnd.NextDouble();
            p.Age[p.N] = 0f; p.Skin[p.N] = 0f; p.Crowd[p.N++] = 0.5f;
            held -= m;
        }
    }

    private static void Work(Pit p)
    {
        try
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            fixed (float* pos = p.Pos, vel = p.Vel, crowd = p.Crowd, skin = p.Skin, tmp = p.Tmp, paint = p.Paint, kept = p.Kept, lip = p.Lip, posts = p.Posts)
            fixed (float* bed = p.BedZ, bd = p.BedD, qx = p.BedQx, qy = p.BedQy, eta = p.Eta, churn = p.Churn, bt = p.BedTmp)
            fixed (int* it = p.Itmp)
            fixed (short* hit = p.Hit, top = p.Top)
            fixed (byte* sdf = p.Sdf, px = p.Out, fore = p.ForeOut)
            {
                var a = new AnnexDrops.StepArgs { Pos = pos, Vel = vel, N = p.N, Sub = 2 * p.Steps, Dt = StepDt * p.Steps, Spacing = Spacing, Sdf = sdf, Nx = p.Nx, Ny = p.Ny, Nz = p.Nz,
                    Cell = p.Cell, Ox = p.X0, Oy = p.Y0, Oz = 0f, Body = posts, BodyN = p.PostN, Floor = p.Level, Crowd = crowd, Tmp = tmp, TmpN = p.Tmp.Length, Itmp = it, ItmpN = p.Itmp.Length,
                    Cling = Cling, Drag = Drag, Cohere = Cohere, Skin = skin };
                if (p.N > 0) _step(&a);
                bool fresh = p.Fresh;
                p.Fresh = false; // 計算の間に付いた印は次の回へ残す
                var f = new FlowArgs { Bed = bed, Depth = bd, Qx = qx, Qy = qy, Eta = eta, Churn = churn, Tmp = bt, Nx = p.Bx, Ny = p.By, Cell = p.Bed, Ox = p.X0, Oy = p.Y0,
                    Level = p.Level, Dt = StepDt * p.Steps, Steps = 4 * p.Steps, Fresh = fresh ? 1 : 0, Pos = pos, N = p.N, Lip = lip, Lips = p.Head.Length, Rim = p.Deep };
                _flow(&f);
                int m = p.W * p.H;
                var d = new PitArgs { Pos = pos, Vel = vel, Crowd = crowd, Skin = skin, N = p.N, Spacing = Spacing, W = p.W, H = p.H, Ppu = p.Ppu, Sx = p.Sx, Sy = p.Sy + p.Deep * Rise,
                    Level = p.Level, Time = p.Time, Hit = hit, Top = top, Film = kept, Wet = kept + m, Foam = kept + m * 2, Thick = paint, White = paint + m, Tmp = paint + m * 2, Deep = p.Deep, Lip = lip, Lips = p.Head.Length, Out = px,
                    Front = p.Fore ? fore : null, Eta = eta, Churn = churn, Bw = p.Bx, Bh = p.By, Cell = p.Bed, Bx = p.X0, By = p.Y0 };
                _draw(&d);
            }
            long t = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            Interlocked.Add(ref _ticks, t); Interlocked.Increment(ref _runs);
            if (t > _worst) _worst = t;
            p.Ready = true;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[PitDrops] {e}"); }
        finally { p.Busy = false; }
    }

    private static void Show(Pit p)
    {
        p.Ready = false;
        if (!p.Tex || !p.Sr || !p.Seen) return;
        fixed (byte* b = p.Out) p.Tex.LoadRawTextureData((IntPtr)b, p.Out.Length);
        p.Tex.Apply(false, false);
        if (p.Fore && p.ForeTex && p.ForeSr)
        {
            fixed (byte* b = p.ForeOut) p.ForeTex.LoadRawTextureData((IntPtr)b, p.ForeOut.Length);
            p.ForeTex.Apply(false, false);
        }
        ShowFore(p, p.Fore);
        if (p.Shown) return;
        p.Shown = p.Sr.enabled = true;
        if (p.Dark) p.Dark.enabled = true;
    }

    // 流れの音: いちばんよく聞こえる穴から、落ちている量に合わせて
    private static void Sound()
    {
        if (++_soundWait < 6) return;
        _soundWait = 0;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        float best = 0f, mx = 0f, my = 0f;
        bool heard = false;
        foreach (var p in _pits)
        {
            if (p.Flow < 1f || p.Level > p.Deep - 0.05f || !p.Seen) continue;
            if (!heard) { Vector2 me = Watch.Ear(lp); mx = Local(me.x); my = me.y; heard = true; }
            float dx = mx - FxMath.Clamp(mx, p.Sx, p.X1), dy = my - FxMath.Clamp(my, p.Sy, p.Y1), near = FxMath.Max(0f, 1f - FxMath.Sqrt(dx * dx + dy * dy) / 6f);
            best = FxMath.Max(best, near * near * FxMath.Sqrt(FxMath.Clamp01(p.Flow / 400f)));
        }
        if (!_src)
        {
            if (best <= 0f) return;
            var clip = Hearing.Clip("hangar_stream");
            if (!clip) return;
            _src = FxRoot.New("MrpPitSound").AddComponent<AudioSource>();
            _src.playOnAwake = false; _src.clip = clip; _src.loop = true; _src.spatialBlend = 0f; _src.volume = 0f;
            _src.Play();
            _vol = -1;
        }
        int q = (int)(0.5f * best * AmongUs.Data.DataManager.Settings.Audio.SfxVolume * 128f + 0.5f);
        if (_vol > 0) q = FxMath.Clamp(q, _vol - 8, _vol + 8); // 満ちた時にぷつりと切れないように
        if (q != _vol) { _vol = q; _src.volume = q / 128f; }
    }

    internal static void Clear()
    {
        if (_pits.Length > 0)
        {
            _left = new float[_pits.Length];
            for (int i = 0; i < _left.Length; i++) _left[i] = _pits[i].Level;
            _leftGen = _gen;
        }
        foreach (var p in _pits)
        {
            // 作業スレッドが配列を触り終わるまで待つ (1 回は数 ms)
            while (p.Busy) Thread.Yield();
            if (p.Sp) UnityEngine.Object.Destroy(p.Sp);
            if (p.Sr) UnityEngine.Object.Destroy(p.Sr.gameObject);
            if (p.Tex) UnityEngine.Object.Destroy(p.Tex);
            if (p.ForeSp) UnityEngine.Object.Destroy(p.ForeSp);
            if (p.ForeSr) UnityEngine.Object.Destroy(p.ForeSr.gameObject);
            if (p.ForeTex) UnityEngine.Object.Destroy(p.ForeTex);
        }
        _pits = Array.Empty<Pit>();
        Rails.Clear();
        if (_src) UnityEngine.Object.Destroy(_src.gameObject);
        _src = null; _vol = -1; _gen = -1; _kept = 0; _rewindTo = -1; _last = 0; _fill = 0f;
    }

    // 確認用: 全部の穴の水位をその高さに置く
    internal static void SetLevel(float level) { foreach (var p in _pits) { p.Level = level; p.Fresh = true; } }

    internal static string Describe()
    {
        double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        string s = $"pits={_pits.Length} {(_runs > 0 ? _ticks * f / _runs : 0):0.00}ms worst={_worst * f:0.00}";
        for (int i = 0; i < _pits.Length; i++)
        {
            var p = _pits[i];
            int wet = 0; float h = 0f;
            float under = 0f, over = 0f, lo = 9f, hi = -9f;
            foreach (float v in p.Head) if (v > 0.004f) { wet++; h = FxMath.Max(h, v); }
            for (int k = 0; k < p.Rate.Length; k++) { under += p.Rate[k]; over += p.RateOver[k]; }
            for (int k = 0; p.BedD != null && k < p.BedD.Length; k++) if (p.BedD[k] > 0.004f) { float e = p.BedZ[k] + p.BedD[k]; lo = FxMath.Min(lo, e); hi = FxMath.Max(hi, e); }
            s += $" [{i} seen={p.Seen} level={p.Level:0.00} flow={p.Flow:0} n={p.N} rim={wet}/{p.Head.Length} head={h:0.00} under={under:0.0000} over={over:0.0000} surf={lo:0.00}..{hi:0.00} fore={p.ForeShown} z={(p.Sr ? p.Sr.transform.position.z : 0f):0.000}]";
        }
        _ticks = _runs = _worst = 0;
        return s;
    }
}
