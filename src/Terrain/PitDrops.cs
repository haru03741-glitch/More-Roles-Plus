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
//   - こぼれる量 = 縁の内側の升の水の深さから決める。穴が満ちると水面は足場の水とそろい、足場が乾いても穴の水は残って少しずつ引く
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
    private const float Weir = 0.35f, LipLen = 0.13f;          // 縁を越える勢い (深さの 1.5 乗に掛ける)・縁 1 つの長さ
    private const float Seep = 0.012f;                         // 足場が乾いた後に底の溝から引く速さ (1 秒)
    private const float Cling = 14f, Drag = 3f, Cohere = 0.1f, ViewPad = 0.5f;

    private sealed class Pit
    {
        internal float Deep, Cell, X0, Y0, Ppu, Sx, Sy;
        internal int Nx, Ny, Nz, W, H;
        internal byte[] Sdf;
        internal short[] Hit, Top;
        internal float[] Area, Rim, Head, Held;   // 縁ごと x・絵の縦・外向き x y / 縁の内側の水の深さ / 溜まった量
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
        public float Deep; public float* Lip; public int Lips; public byte* Out;
    }

    private static Pit[] _pits = Array.Empty<Pit>();
    private static int _gen = -1;
    private static float _fill;
    private static long _last, _ticks, _runs, _worst;
    private static delegate* unmanaged[Cdecl]<AnnexDrops.StepArgs*, int> _step;
    private static delegate* unmanaged[Cdecl]<PitArgs*, void> _draw;
    private static readonly System.Random Rnd = new();
    private static Material _mat;
    private static AudioSource _src;
    private static int _vol = -1, _soundWait;
    // 時戻しで水位も戻すための記録 (水の計算の刻み・穴ごとの水位)
    private static readonly int[] KeptAt = new int[Keep];
    private static float[] _keptLevel = Array.Empty<float>();
    private static int _kept;
    private static volatile int _rewindTo = -1;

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
        }
        if (_step == null || _draw == null) return;
        string name = ShipStatus.Instance.name.Replace("(Clone)", "");
        using var st = typeof(PitDrops).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Pits.{name}.pits");
        if (st == null) return;
        using var r = new BinaryReader(st);
        if (new string(r.ReadChars(4)) != "MRPH") return;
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
            p.Rim = new float[n * 4]; Fill(st, MemoryMarshal.AsBytes(p.Rim.AsSpan()));
            p.Head = new float[n]; p.Held = new float[n]; p.Lip = Pinned<float>(n * 5);
        }
        _keptLevel = new float[Keep * pits.Length];
        Array.Fill(KeptAt, int.MaxValue);
        if (_leftGen == _gen && _left.Length == pits.Length) for (int i = 0; i < pits.Length; i++) pits[i].Level = _left[i];
        _pits = pits;
    }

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
            _last = 0;
            if (_vol > 0 && _src) { _vol = 0; _src.volume = 0f; }
            return;
        }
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

    // 縁の内側の深さから、こぼれる量と穴の水位を進める
    private static void Pour(Pit p, float dt)
    {
        bool ready = WaterSim.Ready;
        if (!ready) { p.Level = 0f; p.Flow = 0f; Array.Clear(p.Head); Array.Clear(p.Held); return; }
        int n = p.Head.Length, wet = 0;
        float sum = 0f, over = FxMath.Max(0f, p.Level - p.Deep), into = 0f;
        for (int i = 0; i < n; i++)
        {
            float x = p.Rim[i * 4], y = p.Rim[i * 4 + 1], ox = p.Rim[i * 4 + 2], oy = p.Rim[i * 4 + 3] * Squash;
            int best = 0;
            // 縁のすぐ内側は当たり判定で升が閉じている所があるので、内へ順に見る
            for (int k = 1; k <= 3 && best <= 0; k++)
            {
                float lx = x - ox * 0.16f * k, wx = MapFlip.Flipped ? MapFlip.Mirror(lx) : lx;
                best = WaterSim.DepthCell(WaterSim.CellOf(wx, y - oy * 0.16f * k));
            }
            float h = best / (float)WaterSim.Full;
            p.Head[i] = h;
            if (h <= 0.004f) continue;
            wet++; sum += h;
            float net = h - over;
            if (net <= 0f) continue;
            float q = Weir * LipLen * net * FxMath.Sqrt(h) * dt;
            into += q;
            if (p.Seen) p.Held[i] += q / Unit;
        }
        p.Flow += (into / dt / Unit - p.Flow) * 0.3f;
        float top = p.Deep + (wet > 0 ? sum / wet : 0f);
        p.Level += into / FxMath.Max(0.5f, p.Area[FxMath.Clamp((int)(p.Level / p.Cell), 0, p.Nz - 1)]);
        // 満ちたら足場の水面とそろう (足場の水が引けば一緒に下がる)
        if (p.Level > p.Deep) p.Level += (top - p.Level) * FxMath.Min(1f, dt * 3f);
        if (wet == 0) p.Level = FxMath.Max(0f, FxMath.Min(p.Level, p.Deep) - Seep * dt);
    }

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
            Array.Clear(p.Held);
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
            p.N = 0; p.Acc = 0f; p.Dry = 0f;
            Array.Clear(p.Held);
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
        }
        p.Tex = new Texture2D(p.W, p.H, TextureFormat.RGBA32, false) { name = "MrpPit", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var sp = Sprite.Create(p.Tex, new Rect(0, 0, p.W, p.H), Vector2.zero, p.Ppu, 0, SpriteMeshType.FullRect);
        sp.name = "MrpPit";
        p.Sp = sp;
        var go = FxRoot.New("MrpPit");
        // 足場の絵と灯りの筒のすぐ手前・手すりの奥。足場の床の奥行きから決める
        int mid = p.Head.Length / 2;
        float rx = p.Rim[mid * 4] - p.Rim[mid * 4 + 2] * 0.3f, ry = p.Rim[mid * 4 + 1] - p.Rim[mid * 4 + 3] * 0.17f;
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
        return true;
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
        for (int i = 0; i < p.Head.Length; i++)
        {
            int l = i * 5;
            float want = full ? 0f : FxMath.Clamp01(p.Head[i] * 2.5f);
            p.Lip[l] = p.Rim[i * 4]; p.Lip[l + 1] = p.Rim[i * 4 + 1] / Squash; p.Lip[l + 2] = p.Rim[i * 4 + 2]; p.Lip[l + 3] = p.Rim[i * 4 + 3];
            p.Lip[l + 4] += (want - p.Lip[l + 4]) * 0.15f;
            if (full) { p.Held[i] = 0f; continue; }
            float ox = p.Rim[i * 4 + 2], oy = p.Rim[i * 4 + 3], sp = 0.25f + 1.2f * FxMath.Sqrt(p.Head[i]);
            while (p.Held[i] >= mass)
            {
                if (p.N >= Cap) { p.Held[i] = 0f; break; }
                float side = Roll(-0.07f, 0.07f), v = sp * Roll(0.7f, 1.25f);
                int k = p.N * 4;
                p.Pos[k] = p.Rim[i * 4] + ox * 0.03f - oy * side;
                p.Pos[k + 1] = p.Rim[i * 4 + 1] / Squash + oy * 0.03f + ox * side;
                p.Pos[k + 2] = p.Deep + Roll(0.07f, 0.09f + FxMath.Min(p.Head[i], 0.3f) * 0.5f);
                p.Pos[k + 3] = mass;
                p.Vel[k] = ox * v; p.Vel[k + 1] = oy * v; p.Vel[k + 2] = 0f; p.Vel[k + 3] = (float)Rnd.NextDouble();
                p.Age[p.N] = 0f; p.Skin[p.N] = 0f; p.Crowd[p.N++] = 0.5f;
                p.Held[i] -= mass;
            }
        }
    }

    private static void Work(Pit p)
    {
        try
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            fixed (float* pos = p.Pos, vel = p.Vel, crowd = p.Crowd, skin = p.Skin, tmp = p.Tmp, paint = p.Paint, kept = p.Kept, lip = p.Lip)
            fixed (int* it = p.Itmp)
            fixed (short* hit = p.Hit, top = p.Top)
            fixed (byte* sdf = p.Sdf, px = p.Out)
            {
                var a = new AnnexDrops.StepArgs { Pos = pos, Vel = vel, N = p.N, Sub = 2 * p.Steps, Dt = StepDt * p.Steps, Spacing = Spacing, Sdf = sdf, Nx = p.Nx, Ny = p.Ny, Nz = p.Nz,
                    Cell = p.Cell, Ox = p.X0, Oy = p.Y0, Oz = 0f, Floor = p.Level, Crowd = crowd, Tmp = tmp, TmpN = p.Tmp.Length, Itmp = it, ItmpN = p.Itmp.Length,
                    Cling = Cling, Drag = Drag, Cohere = Cohere, Skin = skin };
                if (p.N > 0) _step(&a);
                int m = p.W * p.H;
                var d = new PitArgs { Pos = pos, Vel = vel, Crowd = crowd, Skin = skin, N = p.N, Spacing = Spacing, W = p.W, H = p.H, Ppu = p.Ppu, Sx = p.Sx, Sy = p.Sy + p.Deep * Rise,
                    Level = p.Level, Time = p.Time, Hit = hit, Top = top, Film = kept, Wet = kept + m, Foam = kept + m * 2, Thick = paint, White = paint + m, Tmp = paint + m * 2, Deep = p.Deep, Lip = lip, Lips = p.Head.Length, Out = px };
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
        }
        _pits = Array.Empty<Pit>();
        if (_src) UnityEngine.Object.Destroy(_src.gameObject);
        _src = null; _vol = -1; _gen = -1; _kept = 0; _rewindTo = -1; _last = 0; _fill = 0f;
    }

    // 確認用: 全部の穴の水位をその高さに置く
    internal static void SetLevel(float level) { foreach (var p in _pits) p.Level = level; }

    internal static string Describe()
    {
        double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        string s = $"pits={_pits.Length} {(_runs > 0 ? _ticks * f / _runs : 0):0.00}ms worst={_worst * f:0.00}";
        for (int i = 0; i < _pits.Length; i++)
        {
            var p = _pits[i];
            int wet = 0; float h = 0f;
            foreach (float v in p.Head) if (v > 0.004f) { wet++; h = FxMath.Max(h, v); }
            s += $" [{i} seen={p.Seen} level={p.Level:0.00} flow={p.Flow:0} n={p.N} rim={wet}/{p.Head.Length} head={h:0.00} z={(p.Sr ? p.Sr.transform.position.z : 0f):0.000}]";
        }
        _ticks = _runs = _worst = 0;
        return s;
    }
}
