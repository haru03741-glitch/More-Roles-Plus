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

// 崖を流れ落ちる水。崖の縁を越えた量 (WaterSim.Falls) を粒にして、岩肌の出入り (Resources/Cliffs/<船>.face) の上を C++ で流す (native/src/water_drops.cpp)。
//   - 岩に近い水は張りついて伝い、張り出した地層の棚で離れて落ちる。割れ目と草の房とはしごの柱で分かれる。
//   - 量と時間は水の計算が決める (縁を越えた水は、決まった時間の後に下の升へ入る)。ここは見た目だけで、計算へは何も返さない。
//     粒は端末ごとに少し違ってよい
//   - 計算と絵は作業スレッドで回し、描けた絵だけを次のフレームに貼る。崖が画面に無い間は回さない
// 岩肌の表が無い船と、表の範囲の外の縁は WaterFall の膜が描く
internal static unsafe class CliffDrops
{
    private const float Squash = 0.58f, Rise = 0.81462f, Spacing = 0.13f, StepDt = 1f / 30f;
#if ANDROID
    private const int Cap = 1400;
    private const float MaxPerSec = 500f;      // 1 秒に出す粒の上限 (超える水は粒 1 つの量を増やす)
#else
    private const int Cap = 3500;
    private const float MaxPerSec = 1500f;
#endif
    private const int Near = 32, Hash = 4097, MaxBodies = 15, FaceTop = 4;
    private const float UnitAmount = Spacing * Spacing * Spacing / (0.25f * 0.25f) * WaterSim.Full; // 粒 1 つの、水の升での量
    private const float SplitTo = 0.55f;       // 少ない流れは粒をこの量まで細かく分ける (筋が途切れない)
    private const float Cling = 20f, Drag = 4f, Cohere = 0.1f, WetKeep = 0.9925f;
    private const float GroundRest = 0.3f, ViewPad = 1.5f, Below = 1.6f, Above = 0.7f, Reach = 0.3f;
#if ANDROID
    private const float Ppu = 22f;
#else
    private const float Ppu = 34f;
#endif

    private sealed class Rock
    {
        internal int Nx, Ny, Nz, W, H;
        internal float Cell, X0, Y0, Top, Sx, Sy, RimLow, RimHigh;
        internal float[] Face, Rim;     // 面の奥行き (x が速い・下から)・縁の線 (絵の縦)
        internal byte[] Sdf;
        internal volatile bool Ready;
        internal float X1 => X0 + (Nx - 1) * Cell;
        internal float RimAt(float x) => Row(Rim, 0, x);
        internal float EdgeAt(float x) => FaceAt(x, Top) * Squash + Top * Rise;   // 草の房を除いた縁の線
        internal float FaceAt(float x, float z) => Row(Face, FxMath.Clamp((int)(z / Cell), 0, Nz - 1) * Nx, x);
        private float Row(float[] a, int o, float x)
        {
            float f = FxMath.Clamp((x - X0) / Cell, 0f, Nx - 1.001f);
            int i = (int)f;
            return a[o + i] + (a[o + i + 1] - a[o + i]) * (f - i);
        }
    }

    private struct Lip { public float X, Held, Speed, Flow, Depth; }

    private static Rock _rock;
    private static string _rockShip;
    private static int _gen = -1;
    private static readonly Dictionary<int, Lip> Lips = new(); // 升の列 → 溜まった量
    private static readonly List<int> Keys = new();
    private static delegate* unmanaged[Cdecl]<AnnexDrops.StepArgs*, int> _step;
    private static delegate* unmanaged[Cdecl]<CliffArgs*, void> _draw;

    [StructLayout(LayoutKind.Sequential)]
    private struct CliffArgs
    {
        public float* Pos, Vel, Crowd, Skin; public int N; public float Spacing;
        public int W, H; public float Ppu, Sx, Sy; public int C0, C1; public float Floor;
        public float* Rim, Lip, LipDepth, Film, Wet, Foam, Thick, White, Tmp;
        public float WetKeep; public byte* Out;
    }
    private static readonly System.Random Rnd = new();

    private static float[] _pos, _vel, _crowd, _skin, _tmp, _body, _paint, _wet, _still, _rimPx, _lip, _lipDepth, _binQ, _binD, _binIn;
    private static int[] _itmp;
    private static byte[] _out;
    private static bool[] _bare;    // 着いた所に水面が無い
    private static int _n, _bodyN, _steps, _calls, _cx0, _cx1;
    private static float _acc, _floor, _dry, _want, _perSec, _bodyAcc;
    private static volatile bool _busy;
    private static bool _ready, _shown, _seen;
    private static long _last, _ticks, _runs, _worst;
    private static Texture2D _tex;
    private static Sprite _sp;
    private static bool _asleep;               // 時戻しの逆再生の間
    private static SpriteRenderer _sr, _dark;  // _dark = 視界の外 (影の中) に出す写し
    private static Material _mat;
    private static AudioSource _src;
    private static int _vol = -1;

    internal static bool Enabled = true;

    private static float Local(float x) => MapFlip.Flipped ? MapFlip.Mirror(x) : x;
    private static float Roll(float a, float b) => a + (float)Rnd.NextDouble() * (b - a);

    // 船ごとに 1 回: 表を読み、面までの距離の格子を作業スレッドで作る
    private static void Load()
    {
        var ship = ShipStatus.Instance;
        string name = ship ? ship.name.Replace("(Clone)", "") : "";
        if (name == _rockShip) return;
        _rockShip = name;
        _rock = null;
        if (_step == null)
        {
            _step = (delegate* unmanaged[Cdecl]<AnnexDrops.StepArgs*, int>)Native.MrpNative.Export("mrp_drops_step");
            _draw = (delegate* unmanaged[Cdecl]<CliffArgs*, void>)Native.MrpNative.Export("mrp_cliff_draw");
        }
        if (_step == null || _draw == null) return;
        using var st = typeof(CliffDrops).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Cliffs.{name}.face");
        if (st == null) return;
        using var r = new BinaryReader(st);
        if (new string(r.ReadChars(4)) != "MRPC") return;
        var k = new Rock { Nx = r.ReadUInt16(), Nz = r.ReadUInt16(), Cell = r.ReadSingle(), X0 = r.ReadSingle(), Top = r.ReadSingle() };
        k.Face = new float[k.Nx * k.Nz];
        k.Rim = new float[k.Nx];
        for (int i = 0; i < k.Face.Length; i++) k.Face[i] = r.ReadInt16() / 1000f;
        for (int i = 0; i < k.Nx; i++) k.Rim[i] = r.ReadInt16() / 1000f;
        k.RimLow = float.MaxValue; k.RimHigh = float.MinValue;
        foreach (float v in k.Rim) { k.RimLow = FxMath.Min(k.RimLow, v); k.RimHigh = FxMath.Max(k.RimHigh, v); }
        k.Sx = k.X0; k.Sy = k.RimLow - k.Top * Rise - Below;
        k.W = (int)((k.X1 - k.X0) * Ppu); k.H = (int)((k.RimHigh + Above - k.Sy) * Ppu);
        var ladders = new List<Vector2>();
        foreach (var (a, b) in ShipLadders.Of(ship))
        {
            float x = Local(a.x), lo = FxMath.Min(a.y, b.y), hi = FxMath.Max(a.y, b.y);
            if (x > k.X0 + 0.4f && x < k.X1 - 0.4f && lo < k.RimAt(x) - 2f && FxMath.Abs(hi - k.RimAt(x)) < 1.2f) ladders.Add(new Vector2(x, 0f));
        }
        float[] at = new float[ladders.Count];
        for (int i = 0; i < at.Length; i++) at[i] = ladders[i].x;
        _rock = k;
        ThreadPool.UnsafeQueueUserWorkItem(static s =>
        {
            // 表を書き込むのは呼び出し元で。長い計算の間に GC が k を動かすと、Android のエミュレーターでは計算側の k が古いまま残り、書いた値が消える
            try { var sdf = Carve(s.K, s.At); s.K.Sdf = sdf; s.K.Ready = true; }
            catch (Exception e) { Plugin.Logger.LogError($"[CliffDrops] {e}"); }
        }, (K: k, At: at), false);
    }

    private static byte[] Carve(Rock k, float[] ladders)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (float v in k.Face) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
        k.Y0 = lo - 0.45f;
        k.Ny = (int)((hi + 0.35f - k.Y0) / k.Cell) + 1;
        var d = GC.AllocateArray<byte>(k.Nx * k.Ny * k.Nz, true);
        for (int z = 0; z < k.Nz; z++)
        for (int x = 0; x < k.Nx; x++)
        {
            int i = z * k.Nx + x;
            int l = x > 0 ? i - 1 : i, r = x < k.Nx - 1 ? i + 1 : i, b = z > 0 ? i - k.Nx : i, t = z < k.Nz - 1 ? i + k.Nx : i;
            float gx = (k.Face[r] - k.Face[l]) / (k.Cell * Math.Max(1, r - l)), gz = (k.Face[t] - k.Face[b]) / (k.Cell * Math.Max(1, (t - b) / k.Nx));
            float n = 1f / MathF.Sqrt(1f + gx * gx + gz * gz), up = z * k.Cell - k.Top, wx = k.X0 + x * k.Cell;
            for (int y = 0; y < k.Ny; y++)
            {
                float wy = k.Y0 + y * k.Cell, v = (k.Face[i] - wy) * n;
                if (up > 0f && v <= 0f) v = up;     // 台地の上
                foreach (float q in ladders)
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float dx = wx - q - side * 0.2f, dy = wy - k.FaceAt(q, k.Top * 0.4f) + 0.14f;
                        v = Math.Min(v, MathF.Sqrt(dx * dx + dy * dy) - 0.04f);
                    }
                d[(z * k.Ny + y) * k.Nx + x] = (byte)Math.Clamp((int)MathF.Round(v / Reach * 127f + 128f), 0, 255);
            }
        }
        return d;
    }

    // 船が替わったら岩の形を用意する (試合の始めから。最初の水が落ちる時に間に合うように)
    internal static void Prepare()
    {
        if (_gen == GameClock.TerrainGen || !ShipStatus.Instance) return;
        Clear();
        _gen = GameClock.TerrainGen;
        _rockShip = null;
        Load();
    }

    // 縁 (世界) から落ちる水をここが描くか
    internal static bool Takes(float x, float y, float drop)
    {
        if (!Enabled) return false;
        Prepare();
        var k = _rock;
        if (k == null || !k.Ready) return false;
        float lx = Local(x);
        return lx > k.X0 + 0.1f && lx < k.X1 - 0.1f && drop > 1.5f && FxMath.Abs(y - k.EdgeAt(lx)) < 1.2f;
    }

    // 縁を越えた量 (水の計算の 1 刻みごと)
    internal static void Feed(float x, int amount, float depth)
    {
        float lx = Local(x);
        int key = (int)FxMath.Floor(lx * 4f);
        Lips.TryGetValue(key, out var l);
        l.X = lx;
        l.Held += amount / UnitAmount;
        l.Flow += amount / UnitAmount;
        l.Depth = depth;
        l.Speed = 0.35f + 1.3f * FxMath.Sqrt(FxMath.Max(0f, depth));
        Lips[key] = l;
        _want += amount / UnitAmount;
    }

    private static bool Add(float x, float y, float z, float vx, float vy, float vz, float mass)
    {
        if (_n >= Cap) return false;
        int k = _n * 4;
        _pos[k] = x; _pos[k + 1] = y; _pos[k + 2] = z; _pos[k + 3] = mass;
        _vel[k] = vx; _vel[k + 1] = vy; _vel[k + 2] = vz; _vel[k + 3] = (float)Rnd.NextDouble();
        _still[_n] = 0f; _skin[_n] = 0f; _bare[_n] = false;
        _crowd[_n++] = 0.5f;
        return true;
    }

    // 毎フレーム (WaterFall が縁を渡した後)
    internal static void Tick()
    {
        var k = _rock;
        if (k == null || !k.Ready) return;
        if (_gen != GameClock.TerrainGen) { Clear(); return; }
        if (RewindPlayback.Active) _asleep = true;
        else if (_asleep)
        {
            // 逆再生は、戻った先より後に出た絵を物ごと隠し、鳴っていた音も止める。戻った後にまた使うので起こす
            _asleep = false;
            if (_sr) _sr.gameObject.SetActive(true);
            if (_src && !_src.isPlaying) _src.Play();
        }
        if (_n == 0 && Lips.Count == 0 && _dry <= 0f && !_shown) { _last = 0; return; }
        if (RewindPlayback.Active)
        {
            _last = 0;
            if (_vol > 0 && _src) { _vol = 0; _src.volume = 0f; }
            return;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = _last == 0 ? 0f : FxMath.Min((float)((now - _last) / (double)System.Diagnostics.Stopwatch.Frequency), 0.1f);
        _last = now;
        _perSec += (_want / FxMath.Max(dt, 0.001f) - _perSec) * FxMath.Min(1f, dt * 3f);
        _want = 0f;
        _acc = FxMath.Min(_acc + dt, StepDt * 3f);
        Sound(k);
        if (_busy) return;
        if (_ready) Show();
        int steps = (int)(_acc / StepDt);
        if (steps == 0) return;
        if (!InView(k, out float vx0, out float vx1))
        {
            // 画面に無い間は粒を持たない (戻ってきたら縁から流れ始める)
            _n = 0; Lips.Clear(); _acc = 0f; _dry = 0f;
            if (_shown && _sr) { _sr.enabled = false; if (_dark) _dark.enabled = false; _shown = false; }
            if (_wet != null) Array.Clear(_wet);
            return;
        }
        if (!Ensure(k)) return;
        _acc -= steps * StepDt;
        _steps = steps;
        _cx0 = (int)((vx0 - k.Sx) * Ppu); _cx1 = (int)FxMath.Max(1f, (vx1 - k.Sx) * Ppu);
        Settle(k, steps * StepDt);
        Brow(k, steps * StepDt);
        Emit(k, vx0, vx1);
        if (++_calls % 3 == 0) Bodies(k);
        _dry = _n > 0 ? 12f : _dry - steps * StepDt;
        _busy = true;
        ThreadPool.UnsafeQueueUserWorkItem(static _ => Work(), null);
    }

    private static bool InView(Rock k, out float x0, out float x1)
    {
        x0 = x1 = 0f;
        var cam = Camera.main;
        if (!cam || MeetingHud.Instance) return false;
        var p = cam.transform.position;
        float hh = cam.orthographicSize + ViewPad, hw = cam.orthographicSize * cam.aspect + ViewPad, cx = Local(p.x), cy = p.y;
        x0 = cx - hw; x1 = cx + hw;
        return x1 > k.X0 && x0 < k.X1 && cy + hh > k.Sy && cy - hh < k.RimHigh + Above;
    }

    private static bool Ensure(Rock k)
    {
        if (_sr) return true;
        if (!MrpBundle.WaterMaterial) return false;
        if (_pos == null)
        {
            _pos = GC.AllocateArray<float>(Cap * 4, true); _vel = GC.AllocateArray<float>(Cap * 4, true);
            _crowd = GC.AllocateArray<float>(Cap, true); _skin = GC.AllocateArray<float>(Cap, true); _still = new float[Cap]; _bare = new bool[Cap];
            _tmp = GC.AllocateArray<float>(Cap * 12, true); _itmp = GC.AllocateArray<int>(Cap * (3 + Near) + Hash, true);
            _body = GC.AllocateArray<float>(MaxBodies * 5, true);
        }
        _paint = GC.AllocateArray<float>(k.W * k.H * 3, true);
        _wet = GC.AllocateArray<float>(k.W * k.H * 3, true); // 伝う水・濡れ・泡
        _rimPx = GC.AllocateArray<float>(k.W, true); _lip = GC.AllocateArray<float>(k.W, true); _lipDepth = GC.AllocateArray<float>(k.W, true);
        for (int i = 0; i < k.W; i++) 
        {
            // 長く垂れた草の房は、台地の水面が届く所から先を滝が覆う
            float x = k.Sx + (i + 0.5f) / Ppu;
            _rimPx[i] = (FxMath.Max(k.RimAt(x), k.EdgeAt(x) - 0.47f) - k.Sy) * Ppu;
        }
        int bins = (int)((k.X1 - k.X0) * 4f) + 2;
        _binQ = new float[bins]; _binD = new float[bins]; _binIn = new float[bins];
        _out = GC.AllocateArray<byte>(k.W * k.H * 4, true);
        _tex = new Texture2D(k.W, k.H, TextureFormat.RGBA32, false) { name = "MrpCliff", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var sp = Sprite.Create(_tex, new Rect(0, 0, k.W, k.H), Vector2.zero, Ppu, 0, SpriteMeshType.FullRect);
        sp.name = "MrpCliff";
        _sp = sp;
        var go = FxRoot.New("MrpCliff");
        // 縁と着地の床のうち一番手前よりわずかに手前 (崖の面の上に見える)。屋外の縁は遠くの絵の奥行きを拾うので上限を置く
        float z = 0.12f;
        for (float x = k.X0 + 1f; x < k.X1; x += 2f)
        {
            float wx = MapFlip.Flipped ? MapFlip.Mirror(x) : x, rim = k.RimAt(x);
            z = FxMath.Min(z, FxMath.Min(DamageMap.FrontZ(FxMath.V2(wx, rim)), DamageMap.FrontZ(FxMath.V2(wx, rim - k.Top * Rise))));
        }
        go.transform.position = FxMath.V3(MapFlip.Flipped ? MapFlip.Mirror(k.Sx) : k.Sx, k.Sy, z - 0.003f * DamageMap.ZScale(z));
        // 親 (船) が裏返っている時は、親の向きと合わせて世界で裏返しになるように
        Vector3 own = go.transform.localScale, all = go.transform.lossyScale;
        go.transform.localScale = FxMath.V3(own.x / all.x * (MapFlip.Flipped ? -1f : 1f), own.y / all.y, 1f);
        _sr = go.AddComponent<SpriteRenderer>();
        _sr.sprite = sp;
        if (!_mat && MrpBundle.WaterMaterial)
        {
            _mat = new Material(MrpBundle.WaterMaterial) { name = "MrpCliff", hideFlags = HideFlags.DontUnloadUnusedAsset };
            _mat.SetFloat("_Mode", 4f);
        }
        _sr.sharedMaterial = _mat;
        _sr.enabled = false;
        _dark = ShadowView.Copy(go, sp, ShadowView.Cliff, FxMath.Rgba(0.62f, 0.64f, 0.7f, 1f), 0.0015f);
        return true;
    }

    // 下に着いた粒・崖の裏へ抜けた粒を片づける
    private static void Settle(Rock k, float dt)
    {
        int n = 0;
        float sum = 0f; int hits = 0;
        for (int i = 0; i < _n; i++)
        {
            int p = i * 4;
            float x = _pos[p], y = _pos[p + 1], z = _pos[p + 2];
            if (!float.IsFinite(x + y + z) || x < k.X0 || x > k.X1 || y > k.FaceAt(x, z) + 0.35f) continue;
            if (z < _floor + 0.12f)
            {
                bool first = _still[i] == 0f;
                _still[i] += dt;
                if (first) _bare[i] = WaterSim.DepthAt(FxMath.V2(MapFlip.Flipped ? MapFlip.Mirror(x) : x, y * Squash)) <= 0;
                if (_bare[i]) _skin[i] = -10f;
                if (hits == 0) { sum = WaterSim.DepthAt(FxMath.V2(MapFlip.Flipped ? MapFlip.Mirror(x) : x, y * Squash)) / (float)WaterSim.Full; hits = 1; }
                if (_still[i] > GroundRest) continue;
            }
            if (n != i)
            {
                int q = n * 4;
                for (int j = 0; j < 4; j++) { _pos[q + j] = _pos[p + j]; _vel[q + j] = _vel[p + j]; }
                _still[n] = _still[i]; _crowd[n] = _crowd[i]; _skin[n] = _skin[i]; _bare[n] = _bare[i];
            }
            n++;
        }
        _n = n;
        // 下が水浸しなら、粒はその水面で止まる
        if (hits != 0) _floor += (FxMath.Min(sum, k.Top * 0.8f) - _floor) * 0.1f;
    }

    // 縁を越える勢いと深さを列ごとにならす (台地の水面が縁で垂れ下がる帯)
    private static void Brow(Rock k, float dt)
    {
        Array.Clear(_binIn);
        foreach (var l in Lips.Values)
        {
            int b = FxMath.Clamp((int)((l.X - k.X0) * 4f), 0, _binIn.Length - 1);
            _binIn[b] += l.Flow;
            _binD[b] += (l.Depth - _binD[b]) * FxMath.Min(1f, dt * 6f);
        }
        Keys.Clear();
        foreach (int key in Lips.Keys) Keys.Add(key);
        foreach (int key in Keys) if (Lips.TryGetValue(key, out var l)) { l.Flow = 0f; Lips[key] = l; }
        for (int b = 0; b < _binQ.Length; b++) _binQ[b] += (_binIn[b] / dt - _binQ[b]) * FxMath.Min(1f, dt * 4f);
        // 流れの無い列との境が縦に切れて見えないように、となりへ少しならす
        int last = _binQ.Length - 1;
        for (int b = 0; b <= last; b++) _binIn[b] = (_binQ[b > 0 ? b - 1 : b] + _binQ[b] * 2f + _binQ[b < last ? b + 1 : b]) * 0.25f;
        for (int i = 0; i < k.W; i++)
        {
            float f = FxMath.Clamp((k.Sx + (i + 0.5f) / Ppu - k.X0) * 4f - 0.5f, 0f, _binQ.Length - 1.001f);
            int b = (int)f;
            float t = f - b, q = _binIn[b] + (_binIn[b + 1] - _binIn[b]) * t * t * (3f - 2f * t);
            _lip[i] = FxMath.Sqrt(FxMath.Clamp01(q / 45f));
            _lipDepth[i] = _binD[b] + (_binD[b + 1] - _binD[b]) * (f - b);
        }
    }

    private static void Emit(Rock k, float vx0, float vx1)
    {
        float mass = FxMath.Max(SplitTo, _perSec / MaxPerSec);
        Keys.Clear();
        foreach (int key in Lips.Keys) Keys.Add(key);
        foreach (int key in Keys)
        {
            var l = Lips[key];
            if (l.X < vx0 || l.X > vx1) { Lips.Remove(key); continue; }
            while (l.Held >= mass)
            {
                float x = FxMath.Clamp(l.X + Roll(-0.14f, 0.14f), k.X0 + 0.05f, k.X1 - 0.05f), y = k.FaceAt(x, k.Top);
                if (!Add(x, y + Roll(0f, 0.18f), k.Top + Roll(0.07f, 0.14f), Roll(-0.1f, 0.1f), -l.Speed * Roll(0.7f, 1.2f), 0f, mass)) { l.Held = 0f; break; }
                l.Held -= mass;
            }
            if (l.Held <= 0.001f) Lips.Remove(key); else Lips[key] = l;
        }
    }

    // 崖の下とはしごにいる人は水をさえぎる
    private static void Bodies(Rock k)
    {
        _bodyN = 0;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (_bodyN >= MaxBodies) break;
            if (!p || !p.Data || p.Data.IsDead || p.inVent) continue;
            Vector2 at = p.GetTruePosition();
            float x = Local(at.x), foot = 0f, y = at.y / Squash;
            if (x < k.X0 || x > k.X1) continue;
            float rim = k.RimAt(x), low = rim - k.Top * Rise;
            if (at.y > rim - 0.2f || at.y < low - Below) continue;
            if (at.y > low + 0.3f) { foot = (at.y - low) / Rise; y = k.FaceAt(x, foot) - 0.25f; } // はしごの途中
            int o = _bodyN++ * 5;
            _body[o] = x; _body[o + 1] = y; _body[o + 2] = foot - 0.05f; _body[o + 3] = 0.24f; _body[o + 4] = 0.95f;
        }
    }

    private static void Work()
    {
        try
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var k = _rock;
            fixed (float* pos = _pos, vel = _vel, crowd = _crowd, skin = _skin, tmp = _tmp, body = _body, paint = _paint, wet = _wet, rim = _rimPx, lip = _lip, lipDepth = _lipDepth)
            fixed (int* it = _itmp)
            fixed (byte* sdf = k.Sdf, px = _out)
            {
                var a = new AnnexDrops.StepArgs { Pos = pos, Vel = vel, N = _n, Sub = 2 * _steps, Dt = StepDt * _steps, Spacing = Spacing, Sdf = sdf, Nx = k.Nx, Ny = k.Ny, Nz = k.Nz,
                    Cell = k.Cell, Ox = k.X0, Oy = k.Y0, Oz = 0f, Body = body, BodyN = _bodyN, Floor = _floor, Crowd = crowd, Tmp = tmp, TmpN = _tmp.Length, Itmp = it, ItmpN = _itmp.Length,
                    Cling = Cling, Drag = Drag, Cohere = Cohere, Skin = skin };
                _step(&a);
                int m = k.W * k.H;
                var d = new CliffArgs { Pos = pos, Vel = vel, Crowd = crowd, Skin = skin, N = _n, Spacing = Spacing, W = k.W, H = k.H, Ppu = Ppu, Sx = k.Sx, Sy = k.Sy, C0 = _cx0, C1 = _cx1, Floor = _floor,
                    Rim = rim, Lip = lip, LipDepth = lipDepth, Film = wet, Wet = wet + m, Foam = wet + m * 2, Thick = paint, White = paint + m, Tmp = paint + m * 2, WetKeep = WetKeep, Out = px };
                _draw(&d);
            }
            long t = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            _ticks += t; _runs++;
            if (t > _worst) _worst = t;
            _ready = true;
        }
        catch (Exception e) { Plugin.Logger.LogError($"[CliffDrops] {e}"); }
        finally { _busy = false; }
    }

    private static void Show()
    {
        _ready = false;
        if (!_tex || !_sr) return;
        bool on = _n > 0 || _dry > 0f;
        if (on)
        {
            fixed (byte* p = _out) _tex.LoadRawTextureData((IntPtr)p, _out.Length);
            _tex.Apply(false, false);
        }
        if (on != _shown) { _sr.enabled = on; if (_dark) _dark.enabled = on; _shown = on; }
    }

    // 流れの音: 近い所の崖から、量に合わせて
    private static void Sound(Rock k)
    {
        if (!_sr) return;
        if (!_src)
        {
            var clip = Hearing.Clip("hangar_stream");
            if (!clip) return;
            _src = _sr.gameObject.AddComponent<AudioSource>();
            _src.playOnAwake = false; _src.clip = clip; _src.loop = true; _src.spatialBlend = 0f; _src.volume = 0f;
            _src.Play();
            _vol = -1;
        }
        _bodyAcc += 1f;
        if (_bodyAcc < 6f) return;
        _bodyAcc = 0f;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        Vector2 me = Watch.Ear(lp);
        float x = FxMath.Clamp(Local(me.x), k.X0, k.X1), rim = k.RimAt(x), low = rim - k.Top * Rise;
        float dx = Local(me.x) - x, dy = me.y > rim ? me.y - rim : me.y < low ? low - me.y : 0f, near = FxMath.Max(0f, 1f - FxMath.Sqrt(dx * dx + dy * dy) / 9f);
        float vol = 0.7f * near * near * FxMath.Sqrt(FxMath.Clamp01(_n / 1800f)) * AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
        int q = (int)(vol * 128f + 0.5f);
        if (q != _vol) { _vol = q; _src.volume = q / 128f; }
    }

    internal static void Clear()
    {
        // 作業スレッドが配列を触り終わるまで待つ (1 回は数 ms)
        while (_busy) Thread.Yield();
        _n = 0; _ready = false; _shown = false; _dry = 0f; _floor = 0f; _perSec = 0f; _want = 0f; _last = 0;
        Lips.Clear();
        if (_sp) UnityEngine.Object.Destroy(_sp);
        if (_sr) UnityEngine.Object.Destroy(_sr.gameObject);
        if (_tex) UnityEngine.Object.Destroy(_tex);
        _sp = null; _sr = null; _dark = null; _tex = null; _src = null; _vol = -1;
    }

    internal static string Describe()
    {
        double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        string s = $"cliff[sx={(_sr ? _sr.transform.lossyScale.x : 0f):0.0} {(_rock == null ? "none" : _rock.Ready ? $"{_rock.Nx}x{_rock.Ny}x{_rock.Nz} {_rock.W}x{_rock.H}" : "carving")} z={(_sr ? _sr.transform.position.z : 0f):0.0000} n={_n} perSec={_perSec:0} floor={_floor:0.00} bodies={_bodyN} {(_runs > 0 ? _ticks * f / _runs : 0):0.00}ms worst={_worst * f:0.00}]";
        _ticks = _runs = _worst = 0;
        return s;
    }
}
