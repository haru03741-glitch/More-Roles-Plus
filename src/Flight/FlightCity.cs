using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Rendering;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の夜の街 (飛ぶ範囲の下の景色)。形は C++ (native/src/flight_city.cpp) が種から作り、
// ここは区画ごとの静的なメッシュに詰めて場面の子に置くだけ (毎フレームの仕事は警報の間の値 2 つ)。
// 街の当たりの表は C++ の街が持つので、街は場面を出るまで消さずにシムへ貸す
internal static unsafe class FlightCity
{
    internal const float Ground = -300f;   // 地面の高さ (飛ぶ場の中心から)
    internal const float FloorY = Ground + 14f; // 飛べる高さの下限 (地面のすぐ上・ビルとは当たりで当たる)
    internal const float FloorMargin = 20f;     // 地面に近づくと引き起こしを始める高さ (塔の弓の下 約 54 を抜けられる低さ)
    private const int Stride = 44;

    private static delegate* unmanaged[Cdecl]<uint, float, IntPtr> _create;
    private static delegate* unmanaged[Cdecl]<byte*, int, float, IntPtr> _createReal;
    private static delegate* unmanaged[Cdecl]<IntPtr, int> _count;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, int*, int*, float*, int> _info;
    private static delegate* unmanaged[Cdecl]<IntPtr, int*, void> _props;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, byte*, int*, void> _fill;
    private static delegate* unmanaged[Cdecl]<IntPtr, int*, int, int> _reset;
    private static delegate* unmanaged[Cdecl]<IntPtr, void> _destroy;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _col;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> _lend;
    private static delegate* unmanaged[Cdecl]<IntPtr, int> _bldCount;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, int*, float*, int> _bldInfo;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, byte*> _verts;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, int, float, int> _mark;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, float, int> _flatten;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, float, float, int, float*, int> _topple;
    private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, float, int, int> _shatter;
    private static delegate* unmanaged[Cdecl]<IntPtr, int*, void> _cut;
    private static delegate* unmanaged[Cdecl]<int, void> _cutOn;
    private static delegate* unmanaged[Cdecl]<IntPtr, byte*, int, int*, int, int> _debrisVerts;
    private static delegate* unmanaged[Cdecl]<IntPtr, int, float> _debrisTop;
    private static delegate* unmanaged[Cdecl]<IntPtr, float*, void> _debrisStat;
    private static delegate* unmanaged[Cdecl]<IntPtr, byte*, int, int*, int> _debrisBake;
    private static delegate* unmanaged[Cdecl]<int> _debrisVpc;
    private static delegate* unmanaged[Cdecl]<IntPtr, float*, float, float, float, int, float*, void> _ruin;
    private static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, int, void> _burn;
    private static int _state;
    private static IntPtr _city;

    private static readonly System.Collections.Generic.List<Mesh> Meshes = new();
    private static int _cityId;
    private const float TowerX = 380f, TowerZ = 560f; // 停電が広がり始める点 (電波塔・native と同じ値)
    private const float SirenAt = 1.2f, SpinUp = 4f, WindDown = 5f;
    internal static readonly Vector4 Sky = new(0.075f, 0.006f, 0.012f, 4500f); // 街の霞の色 (停電で暗くする)
    internal static readonly Vector4 Rim = new(1f, 0.22f, 0.24f, 0.42f);         // 船の縁に当たる街の赤い照り返し (w = 強さ・停電で弱める)
    internal const float DustAlpha = 0.45f;                                         // 街の明かりを受けた塵の濃さ (停電で薄める)
    private static Transform _root;
    private static int _alarmId, _skyId;
    private static float _alarmS = -1f, _alarmD, _nextAlarm, _dark;
    private static bool _sirenOn;
    internal static bool Active { get; private set; }
    // 焼いた街 (川・運河・橋のある街並み) か、種から作る格子の街か
    internal static bool Real { get; private set; }

    // 埋め込んだ焼いた街 (deflate) をほどく。無ければ null
    private static byte[] LoadRealData()
    {
        using var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("MoreRolesPlus.Resources.City.city.mrpcity");
        if (s == null) return null;
        using var z = new System.IO.Compression.DeflateStream(s, System.IO.Compression.CompressionMode.Decompress);
        using var ms = new System.IO.MemoryStream();
        z.CopyTo(ms);
        return ms.ToArray();
    }

    private static bool Ready()
    {
        if (_state != 0) return _state == 1;
        try
        {
            _create = (delegate* unmanaged[Cdecl]<uint, float, IntPtr>)Need("mrp_flt_city_create");
            _createReal = (delegate* unmanaged[Cdecl]<byte*, int, float, IntPtr>)Need("mrp_flt_city_create_real");
            _count = (delegate* unmanaged[Cdecl]<IntPtr, int>)Need("mrp_flt_city_count");
            _info = (delegate* unmanaged[Cdecl]<IntPtr, int, int*, int*, float*, int>)Need("mrp_flt_city_info");
            _props = (delegate* unmanaged[Cdecl]<IntPtr, int*, void>)Need("mrp_flt_city_props");
            _fill = (delegate* unmanaged[Cdecl]<IntPtr, int, byte*, int*, void>)Need("mrp_flt_city_fill");
            _destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)Need("mrp_flt_city_destroy");
            _col = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Need("mrp_flt_city_col");
            _lend = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Need("mrp_flt_city");
            _bldCount = (delegate* unmanaged[Cdecl]<IntPtr, int>)Need("mrp_flt_city_blds");
            _bldInfo = (delegate* unmanaged[Cdecl]<IntPtr, int, int*, float*, int>)Need("mrp_flt_city_bld");
            _verts = (delegate* unmanaged[Cdecl]<IntPtr, int, byte*>)Need("mrp_flt_city_verts");
            _mark = (delegate* unmanaged[Cdecl]<IntPtr, int, int, float, int>)Need("mrp_flt_city_mark");
            _flatten = (delegate* unmanaged[Cdecl]<IntPtr, int, float, int>)Need("mrp_flt_city_flatten");
            _topple = (delegate* unmanaged[Cdecl]<IntPtr, int, float, float, int, float*, int>)Need("mrp_flt_city_topple");
            _shatter = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, float, int, int>)Need("mrp_flt_city_shatter");
            _cut = (delegate* unmanaged[Cdecl]<IntPtr, int*, void>)Need("mrp_flt_city_cut");
            _cutOn = (delegate* unmanaged[Cdecl]<int, void>)Need("mrp_flt_city_cut_on");
            _reset = (delegate* unmanaged[Cdecl]<IntPtr, int*, int, int>)Need("mrp_flt_city_reset");
            _debrisVerts = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int, int*, int, int>)Need("mrp_flt_debris_verts");
            _debrisTop = (delegate* unmanaged[Cdecl]<IntPtr, int, float>)Need("mrp_flt_debris_top");
            _debrisStat = (delegate* unmanaged[Cdecl]<IntPtr, float*, void>)Need("mrp_flt_debris_stat");
            _debrisBake = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int, int*, int>)Need("mrp_flt_debris_bake");
            _debrisVpc = (delegate* unmanaged[Cdecl]<int>)Need("mrp_flt_debris_vpc");
            _vpc = _debrisVpc();
            _faceV = ((delegate* unmanaged[Cdecl]<int>)Need("mrp_flt_debris_facev"))();
            _ruin = (delegate* unmanaged[Cdecl]<IntPtr, float*, float, float, float, int, float*, void>)Need("mrp_flt_ruin");
            _burn = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, int, void>)Need("mrp_flt_burn");
            _state = 1;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"flight city native: {e.Message}");
            _state = 2;
        }
        return _state == 1;
    }

    // 確かめ用: 次に作る焼いた街を切る線で割るか (割らない街と見比べる)
    internal static bool SetCut(bool on)
    {
        if (!Ready()) return false;
        _cutOn(on ? 1 : 0);
        return true;
    }

    // ---- 帯のずれと升の上下 ----
    // 街は切る線で帯に分かれていて、z の帯 (行) は x へ、x の帯 (列) は z へずれ、真ん中に近い升は上下にも動く (描く位置だけ・FlightSlide.cginc)。
    // 真ん中の行と列はずらさず、真ん中の升は上下させない (化物の巣がある)。動きは等速で、着いたらその場で止まる
    internal const int SlideBands = 11, LiftR = 4;
    internal const float MaxSlide = 800f, MaxLift = 460f;
    private const int LiftSide = LiftR * 2 + 1;
    private static readonly System.Collections.Generic.List<(Mesh mesh, Bounds rest)> SlideMeshes = new();
    private static Il2CppStructArray<Vector4> _slideArr, _liftArr;
    private static readonly float[] _rowNow = new float[24], _rowTo = new float[24], _colNow = new float[24], _colTo = new float[24];
    private static readonly float[] _liftNow = new float[LiftSide * LiftSide], _liftTo = new float[LiftSide * LiftSide];
    private const float SlideSpeed0 = 120f, LiftSpeed0 = 60f;
    private const int LiftVecs = (LiftSide * LiftSide + 1) / 2;
    private static float _slideSpeed = SlideSpeed0, _liftSpeed = LiftSpeed0;
    private static bool _slideBusy, _slideWide, _slideReal, _slideDirty;
    private static readonly float[] _rowWarn = new float[24], _colWarn = new float[24], _liftWarn = new float[LiftSide * LiftSide];
    private static float _seamOpen;
    private static int _seamId;
    private static int _slideId, _liftId;

    // 全部を元の位置へ戻す (動かさずにその場で)
    internal static void SlideReset()
    {
        Array.Clear(_rowNow); Array.Clear(_rowTo); Array.Clear(_colNow); Array.Clear(_colTo);
        Array.Clear(_liftNow); Array.Clear(_liftTo);
        Array.Clear(_rowWarn); Array.Clear(_colWarn); Array.Clear(_liftWarn);
        _slideDirty = false;
        if (_seamOpen != 0f) SeamOpen(0f);
        _slideSpeed = SlideSpeed0; _liftSpeed = LiftSpeed0;
        _slideBusy = false;
        _idleOn = _idleAny = false;
        Array.Clear(_rowIdle); Array.Clear(_colIdle);
        SlidePush();
    }

    // 行 (z の帯) を x へ・列 (x の帯) を z へ amount までずらす。speed ≤ 0 は今の速さのまま
    internal static bool SlideBand(bool row, int band, float amount, float speed)
    {
        if (!Active || band == 0 || band < -SlideBands || band > SlideBands || !float.IsFinite(amount)) return false;
        (row ? _rowTo : _colTo)[band + 12] = Math.Clamp(amount, -MaxSlide, MaxSlide);
        if (speed > 0f && float.IsFinite(speed)) _slideSpeed = speed;
        _slideBusy = true;
        return true;
    }

    // 升 (x の帯, z の帯) を height まで上下させる (負 = 沈む)
    internal static bool SlideLift(int bx, int bz, float height, float speed)
    {
        if (!Active || (bx == 0 && bz == 0) || Math.Abs(bx) > LiftR || Math.Abs(bz) > LiftR || !float.IsFinite(height)) return false;
        _liftTo[(bz + LiftR) * LiftSide + bx + LiftR] = Math.Clamp(height, -MaxLift, MaxLift);
        if (speed > 0f && float.IsFinite(speed)) _liftSpeed = speed;
        _slideBusy = true;
        return true;
    }

    // 当たりの側 (C++) へ今のずれを渡す (毎フレーム・シムの前)。どれも 0 に戻ったら 1 回だけ「全部 0」を渡して止める
    private static bool _nativeSlide;
    internal static void SlideToNative(IntPtr world, float dt)
    {
        if (!_slideReal)
        {
            if (_nativeSlide) { _nativeSlide = false; FlightNative.CitySlide(world, null, null, null, 0f); }
            return;
        }
        _nativeSlide = true;
        fixed (float* r = _rowNow, c = _colNow, l = _liftNow) FlightNative.CitySlide(world, r, c, l, dt);
    }

    // 切る線の番号 (シェーダの SlideBand と同じ式)。x = true は x の帯 (列)・false は z の帯 (行)
    internal static int BandOf(float v, bool x)
    {
        float a = MathF.Abs(v) - (x ? 540f : 400f);
        int k = a < 0f ? 0 : Math.Min((int)MathF.Floor(a / 400f) + 1, SlideBands);
        return v < 0f ? -k : k;
    }

    // 技が自分で動かす時の口: 今の値をその場で決める (等速で追わない)
    internal static void SlideSet(bool row, int band, float value)
    {
        if (band == 0 || band < -SlideBands || band > SlideBands || !float.IsFinite(value)) return;
        value = Math.Clamp(value, -MaxSlide, MaxSlide);
        var now = row ? _rowNow : _colNow;
        if (now[band + 12] == value) return;
        now[band + 12] = value; (row ? _rowTo : _colTo)[band + 12] = value;
        _slideDirty = true;
    }

    // 動く前の予告 (0..1): その帯の切る線が白く光る
    internal static void SlideWarn(bool row, int band, float warn)
    {
        if (band == 0 || band < -SlideBands || band > SlideBands) return;
        var w = row ? _rowWarn : _colWarn;
        if (w[band + 12] == warn) return;
        w[band + 12] = warn;
        _slideDirty = true;
    }

    internal static void LiftSet(int bx, int bz, float height, float warn)
    {
        if ((bx == 0 && bz == 0) || Math.Abs(bx) > LiftR || Math.Abs(bz) > LiftR || !float.IsFinite(height)) return;
        int i = (bz + LiftR) * LiftSide + bx + LiftR;
        height = Math.Clamp(height, -MaxLift, MaxLift);
        if (_liftNow[i] == height && _liftWarn[i] == warn) return;
        _liftNow[i] = _liftTo[i] = height; _liftWarn[i] = warn;
        _slideDirty = true;
    }

    // 切る線の溝を開く (最終形態の間だけ街じゅうの線が見える)
    internal static void SeamOpen(float k)
    {
        if (_seamId == 0) _seamId = Shader.PropertyToID("_MrpSeamOpen");
        _seamOpen = k;
        Shader.SetGlobalFloat(_seamId, k);
    }

    internal static float RowNow(int band) => band < -SlideBands || band > SlideBands ? 0f : _rowNow[band + 12];
    internal static float ColNow(int band) => band < -SlideBands || band > SlideBands ? 0f : _colNow[band + 12];
    internal static float LiftNow(int bx, int bz) => Math.Abs(bx) > LiftR || Math.Abs(bz) > LiftR ? 0f : _liftNow[(bz + LiftR) * LiftSide + bx + LiftR];
    internal static bool SlideAny => _slideReal;

    // 今の位置 (ずれた街) の点が、元の街のどこに当たるか。どの升にも入らない隙間 (帯がずれて空いた所) なら false。
    // 行と列が同時にずれていると逆向きには一意に決まらないので、升を総当たりして「ずらすとこの点に来る升」を探す
    internal static bool Unslide(float x, float z, out float ox, out float oz, out float lift)
    {
        ox = x; oz = z; lift = 0f;
        if (!_slideReal) return true;
        for (int bz = -SlideBands; bz <= SlideBands; bz++)
        {
            float rx = x - _rowNow[bz + 12];
            int bx = BandOf(rx, true);
            float rz = z - _colNow[bx + 12];
            if (BandOf(rz, false) != bz) continue;
            ox = rx; oz = rz;
            lift = LiftNow(bx, bz);
            return true;
        }
        return false;
    }

    private static bool SlideStep(float[] now, float[] to, float step)
    {
        bool moving = false;
        for (int i = 0; i < now.Length; i++)
        {
            float d = to[i] - now[i];
            if (d == 0f) continue;
            now[i] = Math.Abs(d) <= step ? to[i] : now[i] + Math.Sign(d) * step;
            moving |= now[i] != to[i];
        }
        return moving;
    }

    // 最終形態の間、戦場の外の帯 (番号が IdleFrom 以上) は掴まれていなくても勝手に動き続ける: 待つ → 等速でずれる → 止まる → 等速で戻る。
    // 描く位置だけに足し、当たりの側へは渡さない (飛べる場の外なので、船も弾も柱も届かない)。帯ごとに時間割がずれている
    internal const int IdleFrom = 6;
    private const float IdleSpeed = 70f, IdleHold = 2.5f, IdleBack = 110f;
    private static readonly float[] _rowIdle = new float[24], _colIdle = new float[24];
    private static bool _idleOn, _idleAny;
    private static double _idleAt, _idleNext;
    internal static void IdleDrift(bool on)
    {
        if (_idleOn == on) return;
        _idleOn = on;
        if (on) { _idleAt = FlightWire.Mono(); _idleNext = 0; }
    }

    private static uint IdleHash(uint x)
    {
        x ^= x >> 16; x *= 0x7FEB352Du; x ^= x >> 15; x *= 0x846CA68Bu; x ^= x >> 16;
        return x;
    }

    // 帯 band (row = 行) の、始まってから t 秒の勝手なずれ
    private static float IdleAt(int band, bool row, float t)
    {
        uint h = IdleHash((uint)(band + 12) * 2u + (row ? 1u : 0u) + 0x51EDu);
        float c = t - (h & 1023) * (9f / 1023f);
        if (c < 0f) return 0f;
        float T = 22f + ((h >> 10) & 255) * (8f / 255f);
        int cyc = (int)(c / T);
        float x = c - cyc * T;
        uint g = IdleHash(h + (uint)cyc * 0x9E3779B9u);
        float d = 220f + (g & 1023) * (380f / 1023f), sign = (g & 1024) != 0 ? 1f : -1f, tm = d / IdleSpeed;
        float v = x < tm ? IdleSpeed * x : x < tm + IdleHold ? d : x < 2f * tm + IdleHold ? d - IdleSpeed * (x - tm - IdleHold) : 0f;
        return sign * v;
    }

    private static void TickIdle(float dt)
    {
        double now = FlightWire.Mono();
        if (_idleOn)
        {
            // 遠くのゆっくりした動きなので、毎秒 30 回だけ書く
            if (now < _idleNext) return;
            _idleNext = now + 1.0 / 30.0;
            float t = (float)(now - _idleAt);
            for (int b = -SlideBands; b <= SlideBands; b++)
            {
                if (b > -IdleFrom && b < IdleFrom) continue;
                float r = IdleAt(b, true, t), c = IdleAt(b, false, t);
                if (r != _rowIdle[b + 12]) { _rowIdle[b + 12] = r; _slideDirty = true; }
                if (c != _colIdle[b + 12]) { _colIdle[b + 12] = c; _slideDirty = true; }
            }
            _idleAny = true;
            return;
        }
        // 終わった後は等速で元の位置へ戻す
        bool any = false;
        float step = IdleBack * dt;
        for (int i = 0; i < 24; i++)
        {
            float r = _rowIdle[i], c = _colIdle[i];
            if (r != 0f) { _rowIdle[i] = Math.Abs(r) <= step ? 0f : r - Math.Sign(r) * step; any = true; }
            if (c != 0f) { _colIdle[i] = Math.Abs(c) <= step ? 0f : c - Math.Sign(c) * step; any = true; }
        }
        _idleAny = any;
        _slideDirty = true;
    }

    private static void TickSlide(float dt)
    {
        if (_idleOn || _idleAny) TickIdle(dt);
        if (!_slideBusy)
        {
            if (_slideDirty) SlidePush();
            return;
        }
        bool moving = SlideStep(_rowNow, _rowTo, _slideSpeed * dt);
        moving |= SlideStep(_colNow, _colTo, _slideSpeed * dt);
        moving |= SlideStep(_liftNow, _liftTo, _liftSpeed * dt);
        _slideBusy = moving;
        SlidePush();
    }

    private static void SlidePush()
    {
        if (_slideArr == null)
        {
            _slideArr = new Il2CppStructArray<Vector4>((long)24);
            _liftArr = new Il2CppStructArray<Vector4>((long)LiftVecs);
            _slideId = Shader.PropertyToID("_MrpSlide");
            _liftId = Shader.PropertyToID("_MrpLift");
        }
        bool any = false, idle = false;
        _slideDirty = false;
        // 値は使い回しの構造体の欄へ書いて渡す (動いている間は毎フレーム通るので、構造体を作り直さない)
        Vector4 v = default;
        for (int i = 0; i < 24; i++)
        {
            v.x = _rowNow[i] + _rowIdle[i]; v.z = _colNow[i] + _colIdle[i]; v.y = _rowWarn[i]; v.w = _colWarn[i];
            _slideArr[i] = v;
            any |= _rowNow[i] != 0f || _colNow[i] != 0f;
            idle |= _rowIdle[i] != 0f || _colIdle[i] != 0f;
        }
        for (int i = 0; i < LiftVecs; i++)
        {
            v.x = _liftNow[i * 2]; v.y = _liftWarn[i * 2];
            if (i * 2 + 1 < _liftNow.Length) { v.z = _liftNow[i * 2 + 1]; v.w = _liftWarn[i * 2 + 1]; } else { v.z = 0f; v.w = 0f; }
            _liftArr[i] = v;
            any |= v.x != 0f || v.z != 0f;
        }
        Shader.SetGlobalVectorArray(_slideId, _slideArr);
        Shader.SetGlobalVectorArray(_liftId, _liftArr);
        // 動いている間だけ網目の範囲を広げる (普段は広げない: 画面の外の区画を描かずに済ませる)
        _slideReal = any;
        any |= idle;
        if (any == _slideWide) return;
        _slideWide = any;
        ApplyBounds();
    }

    // 網目の描く範囲: 帯が動いている間は帯のずれの分、倒れた塔の網目は倒れた先まで広げる (両方を 1 か所で決める)
    private static void ApplyBounds()
    {
        var grow = _slideWide ? new Vector3(MaxSlide * 2f, MaxLift * 2f, MaxSlide * 2f) : Vector3.zero;
        var fallen = new Vector3(2800f, 200f, 2800f);
        foreach (var (mesh, rest) in SlideMeshes)
            if (mesh) mesh.bounds = new Bounds(rest.center, rest.size + grow + (_towerMesh && mesh == _towerMesh ? fallen : Vector3.zero));
    }

    internal static string SlideInfo()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 1; i < 24; i++)
        {
            if (_rowNow[i] != 0f || _rowTo[i] != 0f) sb.Append($" row{i - 12}={_rowNow[i]:0}/{_rowTo[i]:0}");
            if (_colNow[i] != 0f || _colTo[i] != 0f) sb.Append($" col{i - 12}={_colNow[i]:0}/{_colTo[i]:0}");
        }
        for (int i = 0; i < _liftNow.Length; i++)
            if (_liftNow[i] != 0f || _liftTo[i] != 0f) sb.Append($" lift{i % LiftSide - LiftR},{i / LiftSide - LiftR}={_liftNow[i]:0}/{_liftTo[i]:0}");
        return $"busy={_slideBusy} wide={_slideWide}{sb}";
    }

    private static IntPtr Need(string name)
    {
        IntPtr p = Native.MrpNative.Export(name);
        if (p == IntPtr.Zero) throw new InvalidOperationException($"export not found: {name}");
        return p;
    }

    // ---- 焼いた街の先の準備と使い回し ----
    // 街は 1 本の流れ (マップが溶ける → 旅の映像 → 戦いの船外 → 席に着く…) の中で何度も出し入れされる。
    // 組むのは 1 回だけにして、片付ける時は壊した棟を元へ戻して控えておき、次の Build がそのまま使う。
    // 最初の 1 回も、形は裏の作業で、メッシュは数フレームに分けて先に作る
    private struct Spare { public Mesh M; public Bounds Rest; public float X, Z; public int Kind, Verts; }
    private static System.Threading.Tasks.Task<IntPtr> _prep;
    private static IntPtr _spare;                   // 控えの街 (無傷)
    private static Spare[] _spareMesh = Array.Empty<Spare>();
    private static int _spareNext;                  // ここまでメッシュを作ってある
    private static float _spareIdle;
    private const double WarmMs = 2.0;              // 1 フレームにメッシュを作る時間
    private const float SpareKeep = 8f;             // 使う予定が無くなってから捨てるまで

    // 焼いた街を先に組む (画面を止めない)。使えるようになるまで毎フレーム呼ぶ。戻り値 = もう使える
    internal static bool Prepare()
    {
        if (!Ready()) return true; // 作れない時は Build が理由を出す
        _spareIdle = 0f;
        if (_spare == IntPtr.Zero)
        {
            _prep ??= System.Threading.Tasks.Task.Run(() =>
            {
                byte[] data = LoadRealData();
                if (data == null) return IntPtr.Zero;
                fixed (byte* dp = data) return _createReal(dp, data.Length, Ground);
            });
            if (!_prep.IsCompleted) return false;
            IntPtr c = TakePrepared();
            if (c == IntPtr.Zero) return true; // Build が作り直して理由を出す
            SetSpare(c);
        }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(), max = (long)(WarmMs * 0.001 * System.Diagnostics.Stopwatch.Frequency);
        while (_spareNext < _spareMesh.Length)
        {
            MakeSpare(_spareNext++);
            if (System.Diagnostics.Stopwatch.GetTimestamp() - t0 > max) break;
        }
        return _spareNext >= _spareMesh.Length;
    }

    private static void SetSpare(IntPtr c)
    {
        _spare = c;
        _spareMesh = new Spare[_count(c)];
        _spareNext = 0;
        _spareIdle = 0f;
    }

    // 控えの街の区画 k のメッシュを作る
    private static void MakeSpare(int k)
    {
        float* b = stackalloc float[6];
        int vn, inN;
        int kind = _info(_spare, k, &vn, &inN, b);
        if (kind < 0 || vn == 0 || inN == 0) return;
        // 16 ビットの添字に収める (超えた区画は描かない・作る側で収まるよう升を切ってある)
        if (vn > 65535) { Plugin.Logger.LogError($"flight city chunk {k} too big: {vn}"); return; }
        var idx = new Il2CppStructArray<int>((long)inN);
        _fill(_spare, k, null, (int*)Il2Array.Data(idx));
        var mesh = new Mesh { name = "MrpFlightCity" + k };
        // 控えの間は場面のどこからも指されないので、船の入れ替えの時の片付けで消されないようにする
        mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
        _cityLayout ??= CityLayout();
        mesh.SetVertexBufferParamsFromArray(vn, _cityLayout);
        mesh.InternalSetVertexBufferData(0, (IntPtr)_verts(_spare, k), 0, 0, vn, Stride, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        mesh.triangles = idx;
        // 崩れる棟は傾いて瓦礫が外へ広がり、高い棟は折れて上の塊が最大で約 330 先まで倒れるので、横に余白を足す
        // (区画の端の棟の倒れた塊が、区画が画面の外にある時に消えないように)
        // 小物 (種類 2 = 形・3 = 灯の板) は崩れないので余白は要らない
        var mn = new Vector3(b[0], b[1], b[2]);
        var mx = new Vector3(b[3], b[4], b[5]);
        var rest = new Bounds((mn + mx) * 0.5f, mx - mn + (kind >= 2 ? new Vector3(8f, 8f, 8f) : new Vector3(700f, 2f, 700f)));
        _spareMesh[k] = new Spare { M = mesh, Rest = rest, X = (b[0] + b[3]) * 0.5f, Z = (b[2] + b[5]) * 0.5f, Kind = kind, Verts = vn };
    }

    private static Il2CppStructArray<VertexAttributeDescriptor> _cityLayout;
    private static Il2CppStructArray<VertexAttributeDescriptor> CityLayout()
    {
        var attrs = new Il2CppStructArray<VertexAttributeDescriptor>((long)5);
        attrs[0] = new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0);
        attrs[1] = new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4, 0);
        attrs[2] = new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4, 0);
        attrs[3] = new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 0);
        attrs[4] = new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 4, 0);
        return attrs;
    }

    // 先に組んだ街を受け取る (組んでいる途中なら終わりを待つ)。無ければ 0
    private static IntPtr TakePrepared()
    {
        var t = _prep;
        _prep = null;
        if (t == null) return IntPtr.Zero;
        try { return t.GetAwaiter().GetResult(); }
        catch (Exception e) { Plugin.Logger.LogError($"flight city prepare: {e.Message}"); return IntPtr.Zero; }
    }

    // 街を片付ける時: 壊した棟を元へ戻して控えにする。戻せなければ false (呼ぶ側が捨てる)
    private static bool Recycle()
    {
        if (!Real || _spare != IntPtr.Zero || _live.Length != _chunk.Length) return false;
        int n = _reset(_city, null, 0);
        if (n > 0)
        {
            var ids = new int[n];
            fixed (int* p = ids) _reset(_city, p, n);
            foreach (int k in ids) Rewrite(k, true);
        }
        foreach (var s in _live)
            if (s.Verts > 0 && !s.M) return false; // メッシュが場面ごと消えていた
        _spare = _city;
        _spareMesh = _live;
        _spareNext = _live.Length;
        _spareIdle = 0f;
        _live = Array.Empty<Spare>();
        return true;
    }
    private static Spare[] _live = Array.Empty<Spare>(); // 今出している街の区画 (焼いた街だけ)

    // 毎フレーム: 使う予定が無くなった控えを捨てる。soon = この後に街を使う
    internal static void TickSpare(bool soon, float dt)
    {
        if (soon || Active) { _spareIdle = 0f; return; }
        if (_spare == IntPtr.Zero && _prep == null) return;
        _spareIdle += dt;
        if (_spareIdle >= SpareKeep) DropPrepared();
    }

    // 組んだまま使わなかった街を捨てる (まだ組んでいる途中なら、次の Build が使うので残す)
    private static void DropPrepared()
    {
        if (_prep is { IsCompleted: true })
        {
            var c = TakePrepared();
            if (c != IntPtr.Zero) _destroy(c);
        }
        if (_spare == IntPtr.Zero) return;
        _destroy(_spare);
        _spare = IntPtr.Zero;
        foreach (var s in _spareMesh) if (s.M) UnityEngine.Object.Destroy(s.M);
        _spareMesh = Array.Empty<Spare>();
        _spareNext = 0;
    }

    // 場面の root の子に街を作る。layer = 3D の場面の層
    internal static bool Build(Transform root, int layer, uint seed, IntPtr world, bool real = false)
    {
        Clear();
        if (!Ready() || !MrpBundle.FlightMaterials[4] || !MrpBundle.FlightMaterials[5]) return false;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_spare == IntPtr.Zero)
        {
            IntPtr c0 = TakePrepared(); // 使わない時も、組んでいる途中の物を残さない
            if (real && c0 == IntPtr.Zero)
            {
                byte[] data = LoadRealData();
                if (data == null) { Plugin.Logger.LogError("flight city: real city data missing"); return false; }
                fixed (byte* dp = data) c0 = _createReal(dp, data.Length, Ground);
            }
            else if (!real)
            {
                if (c0 != IntPtr.Zero) _destroy(c0);
                c0 = _create(seed, Ground);
            }
            if (c0 == IntPtr.Zero) return false;
            SetSpare(c0);
        }
        else if (!real)
        {
            DropPrepared();
            IntPtr c0 = _create(seed, Ground);
            if (c0 == IntPtr.Zero) return false;
            SetSpare(c0);
        }
        double nativeMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        IntPtr c = _spare;
        int warm = _spareNext;
        int n = _spareMesh.Length, verts = 0, chunks = 0;
        try
        {
            while (_spareNext < n) MakeSpare(_spareNext++);
            _chunk = new Mesh[n];
            _lampChunk = n - 1;
            for (int k = 0; k < n; k++)
            {
                var s = _spareMesh[k];
                if (s.Verts == 0) continue;
                var mesh = s.M;
                mesh.bounds = s.Rest;
                SlideMeshes.Add((mesh, s.Rest));
                _chunk[k] = mesh;
                var go = new GameObject("MrpFlightCity") { layer = layer };
                go.transform.SetParent(root, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = MrpBundle.FlightMaterials[s.Kind == 1 || s.Kind == 3 ? 5 : 4];
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                if (s.Kind >= 2) PropSlots.Add(new PropSlot { R = mr, X = s.X, Z = s.Z, Lamp = s.Kind == 3, On = true });
                verts += s.Verts;
                chunks++;
            }
        }
        catch
        {
            DropPrepared();
            throw;
        }
        // 控えから出す
        _live = _spareMesh;
        _spareMesh = Array.Empty<Spare>();
        _spare = IntPtr.Zero;
        _spareNext = 0;
        _city = c;
        if (world != IntPtr.Zero) _lend(world, _col(c));
        _world = world;
        LoadBuildings();
        _cityId = Shader.PropertyToID("_MrpCity");
        _alarmId = Shader.PropertyToID("_MrpCityAlarm");
        _skyId = Shader.PropertyToID("_MrpFltSky");
        _root = root;
        _layer = layer;
        // 地面のシェーダは道の格子を街の原点から測る (場面の原点は区画の間隔の倍数とは限らない)
        Vector3 org = root.position;
        Shader.SetGlobalVector(Shader.PropertyToID("_MrpCityOrg"), new Vector4(org.x, org.z, 0f, 0f));
        _roofOrg = org;
        _roofDirty = true;
        _roofForce = true;
        _roofAt = 0f;
        _nextAlarm = 70f + (float)(seed % 50);
        _carLost = 0f;
        ResetAlarm();
        // 車は格子の道の式で走るので、焼いた街ではまだ出さない (道の網の上を走らせるまで)
        Real = real;
        PickShader();
        if (!real)
        {
            FlightCars.Begin();
            FlightCarMesh.Build(root, layer);
        }
        Active = true;
        SlideReset();
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        int* pn = stackalloc int[18];
        _props(c, pn);
        for (int k = 0; k < 6; k++) PropFirst[k] = new Vector2(pn[6 + k * 2], pn[7 + k * 2]);
        Plugin.Logger.LogInfo($"flight city: chunks={chunks} verts={verts} props={PropSlots.Count} lamp/tree/vend/bench/park/car={pn[0]}/{pn[1]}/{pn[2]}/{pn[3]}/{pn[4]}/{pn[5]} warm={warm}/{n} native={nativeMs:0.0}ms total={ms:0.0}ms");
        // 焼いた街は切る線で割ってある: 割った回数・断面の板・頂点の数 (前 → 後)・一番大きい網目・棟の範囲を付け替えられなかった面 (0 のはず)
        if (real)
        {
            int* cs = stackalloc int[8];
            _cut(c, cs);
            if (cs[5] != 0 || cs[4] > 65535) Plugin.Logger.LogError($"flight city cut: order={cs[5]} biggest={cs[4]}");
            else Plugin.Logger.LogInfo($"flight city cut: cuts={cs[0]} caps={cs[1]} verts={cs[2]}->{cs[3]} biggest={cs[4]} faces={cs[6]}");
        }
        return true;
    }

    // 毎フレーム (街の場面の間だけ): 時々警報が鳴り、街が停電する。塔から外へ明かりが消えていき、
    // サイレンはモーターが回り出すように高さを上げ、明かりが戻る頃に回転が落ちて下がりながら止む
    internal static void Tick(float dt)
    {
        if (!Active) return;
        TickClock(dt);
        TickDebris(dt);
        TickRoofMap(dt);
        TickSlide(dt);
        if (!Real) FlightCars.Tick(dt);
        if (_alarmS < 0f)
        {
            ApplyDark(0f);
            // 映像の間は、時々の警報を始めない (停電とサイレンが台本と関係なく入る)
            if (!FlightCine.On && !CityLens.On) _nextAlarm -= dt;
            if (_nextAlarm <= 0f) StartAlarm(20f);
            return;
        }
        float s = _alarmS += dt;
        float end = _alarmD + WindDown;
        if (s >= end)
        {
            FlightSound.Siren(false, 0f, 1f);
            _sirenOn = false;
            _nextAlarm = 80f + UnityEngine.Random.value * 70f;
            _carLost += CarLost(s);
            ResetAlarm();
            return;
        }
        // 街全体の暗さ (空と霞): 前線が街の中ほどへ届く 6 秒で暗くなり、戻り始めて 3 秒で明るさを返す
        float dark = Math.Min(1f, s / 6f) * (1f - Math.Clamp((s - _alarmD) / 3f, 0f, 1f));
        dark = dark * dark * (3f - 2f * dark);
        ApplyDark(dark);
        // 毎フレーム書く値は構造体のフィールドだけを変えて渡す (Vector4 の生成は interop)
        _alarmV.x = s;
        Shader.SetGlobalVector(_alarmId, _alarmV);
        if (s >= SirenAt)
        {
            float up = Math.Min(1f, (s - SirenAt) / SpinUp);
            float down = Math.Clamp((s - (_alarmD - 1f)) / WindDown, 0f, 1f);
            float spin = (1f - (1f - up) * (1f - up)) * (1f - down * down);
            FlightSound.Siren(true, 0.6f * spin, 0.5f + 0.5f * spin);
            _sirenOn = true;
        }
    }

    private static Vector4 _alarmV;

    // sec = 停電が続く秒 (その後 5 秒でサイレンが止む)
    internal static void StartAlarm(float sec)
    {
        if (!Active) return;
        if (_sirenOn) FlightSound.Siren(false, 0f, 1f);
        _sirenOn = false;
        if (_alarmS >= 0f) _carLost += CarLost(_alarmS);
        _alarmS = 0f;
        _alarmD = Math.Max(sec, 2f);
        Vector3 o = _root ? _root.position : Vector3.zero;
        _alarmV.x = 0f;
        _alarmV.y = _alarmD;
        _alarmV.z = o.x + TowerX;
        _alarmV.w = o.z + TowerZ;
        FlightSound.Blackout();
    }

    // 停電の間に車が止まっていた秒 (シェーダの Cars と同じ式・前線が届く時刻は 0 と見なす)。
    // 警報が終わると車の時計 (_MrpCity.w) へ足し、走りの続きを途切れさせない
    private static float _carLost;

    private static float CarLost(float s)
    {
        static float R(float x) => x <= 0f ? 0f : (x < 3f ? x * x / 6f : x - 1.5f);
        return R(s) - R(s - (_alarmD - 1f));
    }

    // 場所 (世界の xz) ごとの、車の時計から引く秒 (シェーダの Cars と同じ式)
    internal static float CarLostAt(float wx, float wz)
    {
        if (_alarmS < 0f) return _carLost;
        float dx = wx - _alarmV.z, dz = wz - _alarmV.w;
        float cut = Math.Min((float)Math.Sqrt(dx * dx + dz * dz) / 900f, 2f);
        float b = _alarmV.y - 1f;
        static float R(float x) => x <= 0f ? 0f : (x < 3f ? x * x / 6f : x - 1.5f);
        return _carLost + R(_alarmV.x - cut) - R(_alarmV.x - cut - b);
    }

    private static void ResetAlarm()
    {
        _alarmS = -1f;
        _dark = 0f;
        _monsterDark = 0f;
        Shader.SetGlobalVector(_cityId, new Vector4(0f, Ground, 1f, _carLost));
        Shader.SetGlobalVector(_alarmId, new Vector4(-1000f, 0f, 0f, 0f));
        Shader.SetGlobalVector(_skyId, Sky);
        Lit(1f);
    }

    // 化物が電気を吸っている間の街全体の暗さ (0..1・MonsterFx が毎フレーム書く)
    internal static float MonsterDark;
    private static float _monsterDark;

    // 街全体の暗さ (空と霞・壁の照り返し・縁の光) を、警報の停電と化物の吸い込みの暗い方で書く (変わった時だけ)。
    // 警報は非常の電気が残る暗さ、化物は街じゅうの電気を吸い尽くすので空の照り返しまでほぼ落とす
    // 化物の力の天気 (MonsterWeather が書く): 夕暮れの色・霧雨 (0..1)。街の霞の色と霞む距離を動かす
    // (霞の色は空・壁の照り返し・映り込み・霧の全部が読むので、ここで変えれば街全体が同じ空の下になる)
    private static float _wDusk, _wRain;
    // 映像の雨: 霞む距離はカットごとの霧の値に任せ、霞の色だけを冷たい灰へ寄せる
    private static bool _wRainCine;
    internal static float FogDist = 520f;
    private static bool _wDirty;

    internal static void Weather(float dusk, float rain, bool cine = false)
    {
        if (cine == _wRainCine && Math.Abs(dusk - _wDusk) <= 0.004f && Math.Abs(rain - _wRain) <= 0.004f
            && (dusk == 0f) == (_wDusk == 0f) && (rain == 0f) == (_wRain == 0f)) return;
        _wDusk = dusk; _wRain = rain; _wRainCine = cine;
        PickShader();
        _wDirty = true;
        if (Active) ApplyDark(_dark);
    }

    // 映像の霧 (0..1): 街ごと近くから霞ませ、霞の色を夕方の灰へ寄せる。濃い間は遠くの物が霞に沈んで見えない。
    // start = 船や化物に掛かり始める距離・range = そこから掛かり切るまでの距離・dist = 街の霞む距離
    private static float _wFog, _wFogDist = 520f;
    private static Vector4 _veilV;
    private static readonly int _veilId = Shader.PropertyToID("_MrpFltVeil");
    internal static void Fog(float k) => Fog(k, 260f, FogDist, FogDist);
    // カメラから d 離れた物に掛かる映像の霧 (0..1)
    internal static float VeilAt(float d) => _wFog <= 0f ? 0f : _wFog * Math.Clamp((d - _veilV.y) / Math.Max(_veilV.z, 1f), 0f, 1f);
    // 地面に溜まる霧 (映像の間だけ): x = 濃さ (0 = 無し)・y = 厚み (濃さが 1/e になる高さ)
    private static Vector4 _lowV;
    private static readonly int _lowId = Shader.PropertyToID("_MrpFltLowFog");
    private static void LowFog(float k, float h)
    {
        if (Math.Abs(k - _lowV.x) <= 0.004f && (k == 0f) == (_lowV.x == 0f) && (k == 0f || Math.Abs(h - _lowV.y) <= 0.5f)) return;
        _lowV.x = k; _lowV.y = Math.Max(h, 1f);
        Shader.SetGlobalVector(_lowId, _lowV);
    }

    internal static void Fog(float k, float start, float range, float dist, float low = 0f, float lowH = 60f)
    {
        LowFog(low, lowH);
        if (Math.Abs(k - _wFog) <= 0.004f && (k == 0f) == (_wFog == 0f)
            && (k == 0f || (Math.Abs(start - _veilV.y) <= 1f && Math.Abs(range - _veilV.z) <= 1f && Math.Abs(dist - _wFogDist) <= 1f))) return;
        _wFog = k;
        _wFogDist = dist;
        _veilV.x = k; _veilV.y = start; _veilV.z = range;
        Shader.SetGlobalVector(_veilId, _veilV);
        _wDirty = true;
        if (Active) ApplyDark(_dark);
    }

    // 空間が溶けて無くなる (映像の間だけ・見た目だけ): radius = 巣から溶け始めが届いた所・band = 溶け切るまでの幅 (0 = 溶けていない・
    // 負 = 外から巣へ向かって溶ける。radius より外が溶けていて、巣のまわりの島が残る)・
    // sky = 空の抜け 0..1・cloth = 幕の流れ落ち 0..1・clock = 流れの時計 (秒)
    private static Vector4 _meltV, _melt2V;
    private static float _meltSky;
    private static readonly int _meltId = Shader.PropertyToID("_MrpFltMelt"), _melt2Id = Shader.PropertyToID("_MrpFltMelt2");
    internal static void Melt(float radius, float band, float sky, float cloth, float clock)
    {
        if (band >= 0f && radius <= 0f) radius = band = 0f;
        if (radius == _meltV.z && band == _meltV.w && sky == _melt2V.x && cloth == _melt2V.y && (clock == _melt2V.w || band == 0f)) return;
        _meltV.x = Battle.NestPos.x + Arena.OriginPos.x; _meltV.y = Battle.NestPos.z; _meltV.z = radius; _meltV.w = band;
        _melt2V.x = sky; _melt2V.y = cloth; _melt2V.z = Ground; _melt2V.w = clock;
        Shader.SetGlobalVector(_meltId, _meltV);
        Shader.SetGlobalVector(_melt2Id, _melt2V);
        PickShader();
        // 街の照り返しの霞も、空が抜けるのに合わせて宇宙の暗さへ
        if (sky == _meltSky) return;
        _meltSky = sky;
        _wDirty = true;
        if (Active) ApplyDark(_dark);
    }

    // 街のシェーダから、今の場面で使わない計算を抜いた物を選ぶ (FlightCity.shader の multi_compile)。
    // 0 = 全部入り・1 = 溶けない (絵は同じ)・2 = 描画の余裕が小さいスマホ
    private static int _variant;
    internal static void PickShader()
    {
        bool solid = _meltV.w == 0f && (_twAt.w <= 0f || (_twV.w == 0f && _tw2.x == 0f));
        int v = !solid ? 0 : FlightQuality.Lite && Real && !(_wRainCine && _wRain > 0f) ? 2 : 1;
        if (v == _variant) return;
        _variant = v;
        if (v == 1) Shader.EnableKeyword("MRP_SOLID"); else Shader.DisableKeyword("MRP_SOLID");
        if (v == 2) Shader.EnableKeyword("MRP_LITE"); else Shader.DisableKeyword("MRP_LITE");
    }

    // 電波塔が折れて倒れる (描く形だけ・当たりの箱は立ったまま)。戦いの間に倒れた塔は TowerDown が持ち、
    // 映像は塔に当たる音や破片を飛ばして、倒れたままの塔を溶かす
    private const float TowerRestAngle = 1.62f, TowerRestDir = -48f, TowerHinge = 168f;
    private static Vector4 _twAt, _twV, _tw2;
    private static Mesh _towerMesh;
    private static readonly int _twAtId = Shader.PropertyToID("_MrpTowerAt"), _twId = Shader.PropertyToID("_MrpTower"), _tw2Id = Shader.PropertyToID("_MrpTower2");
    internal static bool TowerDown { get; private set; }
    // 立っている電波塔の足元 (地面を行く化物が避ける・倒れていれば偽)
    internal static bool TowerStands(out float x, out float z) { x = TowerX; z = TowerZ; return Active && !TowerDown; }

    internal static void SetTowerDown(bool down)
    {
        TowerDown = down;
        TowerReset();
    }

    // dir = 倒れる向き (度・+x から +z へ)・hinge = 折れ目の高さ (地面から)
    internal static void TowerFall(float angle, float meltTop, float meltLow, float dir, float hinge)
    {
        if (!Active) return;
        if (TowerDown) PoseTower(TowerRestAngle, meltTop, meltLow, TowerRestDir, TowerHinge, true);
        else PoseTower(angle, meltTop, meltLow, dir, hinge, true);
    }

    internal static void TowerReset()
    {
        if (TowerDown && Active) PoseTower(TowerRestAngle, 0f, 0f, TowerRestDir, TowerHinge, true);
        else PoseTower(0f, 0f, 0f, 0f, 1f, false);
    }

    private static void PoseTower(float angle, float meltTop, float meltLow, float dir, float hinge, bool on)
    {
        bool was = _twAt.w > 0f;
        if (!on && !was) return;
        if (on == was && angle == _twV.z && meltTop == _twV.w && meltLow == _tw2.x && hinge == _twAt.z) return;
        if (!was)
        {
            // 場面の根は倒れている間に動かないので、足元の位置は倒れ始めにだけ読む
            Vector3 o = _root ? _root.position : Vector3.zero;
            _twAt.x = o.x + TowerX; _twAt.y = o.z + TowerZ;
        }
        float r = dir * (MathF.PI / 180f);
        _twAt.z = hinge;
        _twV.x = MathF.Cos(r); _twV.y = MathF.Sin(r); _twV.z = angle; _twV.w = meltTop;
        _tw2.x = meltLow;
        _twAt.w = on ? 1f : 0f;
        Shader.SetGlobalVector(_twAtId, _twAt);
        Shader.SetGlobalVector(_twId, _twV);
        Shader.SetGlobalVector(_tw2Id, _tw2);
        PickShader();
        if (was == on) return;
        // 倒れた塔は立っていた時の範囲の外へ出るので、塔の網目 (街で一番高い網目) だけ描く範囲を広げる
        _towerMesh = null;
        if (on)
        {
            float top = float.NegativeInfinity;
            foreach (var (mesh, rest) in SlideMeshes)
                if (rest.size.y > top && rest.size.x < 1200f) { top = rest.size.y; _towerMesh = mesh; }
        }
        ApplyBounds();
    }

    private static void ApplyDark(float alarm)
    {
        float m = MonsterDark;
        if (!_wDirty && Math.Abs(alarm - _dark) <= 0.004f && Math.Abs(m - _monsterDark) <= 0.004f
            && (alarm == 0f) == (_dark == 0f) && (m == 0f) == (_monsterDark == 0f)) return;
        _wDirty = false;
        _dark = alarm;
        _monsterDark = m;
        float dark = Math.Max(alarm, m);
        // 化物の前線が走る間は毎フレーム変わるので、書く値は構造体のフィールドだけを変えて渡す (Vector4 の生成は interop)
        _cityV.x = dark; _cityV.y = Ground; _cityV.z = 1f; _cityV.w = _carLost;
        Shader.SetGlobalVector(_cityId, _cityV);
        float k = Math.Min(1f - 0.45f * alarm, 1f - 0.95f * m);
        // 夕暮れ = 赤い霞が少し琥珀へ・霧雨 = 色が灰へ沈み遠くが早く霞む (停電の暗さはその上に掛ける)
        float sr = Sky.x, sg = Sky.y, sb = Sky.z, sd = Sky.w;
        sr += (0.07f - sr) * _wDusk; sg += (0.02f - sg) * _wDusk; sb += (0.013f - sb) * _wDusk;
        sr += (0.055f - sr) * _wRain * 0.5f; sg += (0.024f - sg) * _wRain * 0.5f; sb += (0.024f - sb) * _wRain * 0.5f;
        if (!_wRainCine) sd += (3600f - sd) * _wRain;
        sr += (0.17f - sr) * _wFog; sg += (0.12f - sg) * _wFog; sb += (0.11f - sb) * _wFog;
        sd += (_wFogDist - sd) * _wFog;
        if (_wRainCine)
        {
            // 雨に煙る夜: 霧の暖かい灰から赤みを抜いて、冷たい青みの灰へ
            float kr = _wRain * 0.85f;
            sr += (0.082f - sr) * kr; sg += (0.098f - sg) * kr; sb += (0.125f - sb) * kr;
        }
        if (_meltSky > 0f) { float mk = 1f - 0.97f * Math.Min(_meltSky * 1.6f, 1f); sr *= mk; sg *= mk; sb *= mk; }
        _skyV.x = sr * k; _skyV.y = sg * k; _skyV.z = sb * k; _skyV.w = sd;
        Shader.SetGlobalVector(_skyId, _skyV);
        // 縁の光と塵は 0.02 刻みで変わった時だけ (シムへ値を渡し直すのは重い)
        float lit = (float)Math.Round(Math.Min(1f - 0.85f * alarm, 1f - 0.95f * m) * 50f) / 50f;
        if (lit != _lit) Lit(lit);
    }
    private static Vector4 _cityV, _skyV, _rimV;
    private static float _lit = 1f;
    private static int _rimId, _dustIdx = -2;

    // 街の明かりの照り返しで光る物 (船の縁の赤・塵) を停電の暗さに合わせる。lit = 1 普段・小さいほど暗い
    private static void Lit(float lit)
    {
        _lit = lit;
        if (_rimId == 0) _rimId = Shader.PropertyToID("_MrpFltRim");
        _rimV.x = Rim.x; _rimV.y = Rim.y; _rimV.z = Rim.z; _rimV.w = Rim.w * lit;
        Shader.SetGlobalVector(_rimId, _rimV);
        if (_dustIdx == -2) _dustIdx = FlightParams.Find("dustAlpha");
        if (_dustIdx >= 0) FlightParams.Values[_dustIdx] = DustAlpha * lit;
        Arena.PushParams();
    }

    // 世界を消す前に呼ぶ (シムが街の当たりを指したまま街を消さない)
    internal static void Unlend(IntPtr world)
    {
        if (_state == 1 && world != IntPtr.Zero) _lend(world, IntPtr.Zero);
    }

    // ---- 壊れるビル ----
    // 棟ごとの耐久は C# が持つ (今は自分の画面だけで決める)。半分を切ると燃え、0 で崩れる。
    // 状態が変わった時だけ、その棟の頂点の範囲を C++ の街の控えからメッシュへ書き直す (毎フレームの書き込みは無い)
    private static Mesh[] _chunk = Array.Empty<Mesh>();
    private static int _lampChunk;
    private static IntPtr _world;
    internal static IntPtr WorldPtr => _world;
    private static int[] _range = Array.Empty<int>();   // 棟ごとに 5 個 (区画・頂点の始め・終わり・灯の始め・終わり)
    private static float[] _box = Array.Empty<float>(); // 棟ごとに 6 個 (足元の最小 xyz・最大 xyz)
    private static float[] _hp = Array.Empty<float>(), _hpMax = Array.Empty<float>();
    private static byte[] _bstate = Array.Empty<byte>(); // 0 立っている・1 燃えている・2 崩れた
    // 棟ごとの最後に当たった所 (HitCode の形: 高さの割合 1..255 (0 = 分からない)・向き 0..255)。高い棟はこの高さで折れて、この向きへ倒れる
    private static byte[] _hitH = Array.Empty<byte>(), _hitDir = Array.Empty<byte>();
    private static float _clock, _clockUntil = -1f, _clockScale = 1f;
    // 崩れ落ちるのを待って当たりを下げる棟 (落ちている間は見えているビルに弾も船も当たる)
    // Cut = 折れた棟の切り株の高さ (それより上の当たりを消す・0 = 足元から崩れた棟は瓦礫の高さへ)
    private static readonly System.Collections.Generic.List<(int Bld, float At, float Cut)> Flatten = new();
    // 折れて倒れた塊が地面に着く時刻と所 (その時に崩れの音を鳴らす)
    private static readonly System.Collections.Generic.List<(float At, Vector3 P, float L)> Impacts = new();
    private static int _clockId;
    internal static int Collapsed { get; private set; }

    private static void LoadBuildings()
    {
        int n = _bldCount(_city);
        _range = new int[n * 5];
        _box = new float[n * 6];
        _hp = new float[n];
        _hpMax = new float[n];
        _bstate = new byte[n];
        _hitH = new byte[n];
        _hitDir = new byte[n];
        fixed (int* r = _range)
        fixed (float* b = _box)
            for (int k = 0; k < n; k++)
            {
                _bldInfo(_city, k, r + k * 5, b + k * 6);
                float w = b[k * 6 + 3] - b[k * 6], d = b[k * 6 + 5] - b[k * 6 + 2], h = b[k * 6 + 4] - b[k * 6 + 1];
                // 大きな棟ほど硬い (高さ 300・足元 60 四方で約 210)
                _hp[k] = _hpMax[k] = 30f + w * d * h / 6000f;
            }
        _clock = 0f;
        _clockUntil = -1f;
        Flatten.Clear();
        Impacts.Clear();
        _clockScale = 1f;
        Collapsed = 0;
        _clockId = Shader.PropertyToID("_MrpCityClock");
        Shader.SetGlobalFloat(_clockId, 0f);
    }

    // 崩れの時計: 崩れている棟がある間だけ進めてシェーダへ渡す (止まっている間は書かない)
    private static void TickClock(float dt)
    {
        if (_clockUntil < 0f) return;
        _clock += dt * _clockScale;
        Shader.SetGlobalFloat(_clockId, _clock);
        for (int i = Flatten.Count - 1; i >= 0; i--)
            if (_clock >= Flatten[i].At) { _flatten(_city, Flatten[i].Bld, Flatten[i].Cut); Flatten.RemoveAt(i); }
        for (int i = Impacts.Count - 1; i >= 0; i--)
            if (_clock >= Impacts[i].At) { FlightSound.BuildingCollapse(Volume(Impacts[i].P), Impacts[i].L, Impacts[i].P.x, Impacts[i].P.y, Impacts[i].P.z); Impacts.RemoveAt(i); }
        if (_clock > _clockUntil) _clockUntil = -1f;
    }

    // 確かめ用: 崩れの時計の速さ (0.1 = 10 倍ゆっくり)
    internal static void SetClockScale(float k) => _clockScale = Math.Max(0f, k);

    internal static int BuildingCount => _bstate.Length;

    // 確かめ用: 棟 k の足元と高さ (x0 z0 x1 z1 底 上)
    internal static string BoxText(int k) => k < 0 || k >= _bstate.Length ? "-" :
        $"{_box[k * 6]:0} {_box[k * 6 + 2]:0} {_box[k * 6 + 3]:0} {_box[k * 6 + 5]:0} {_box[k * 6 + 1]:0} {_box[k * 6 + 4]:0} hp={_hp[k]:0}/{_hpMax[k]:0}";

    // 確かめ用: (cx, cz) からの水平の距離 step ごとの輪に入る立っている棟の上の高さの最大 (地面からではなく地面から)
    internal static string Skyline(float cx, float cz, float step, int rings)
    {
        var top = new float[rings];
        for (int k = 0; k < _bstate.Length; k++)
        {
            if (_bstate[k] == 2) continue;
            float nx = Math.Clamp(cx, _box[k * 6], _box[k * 6 + 3]), nz = Math.Clamp(cz, _box[k * 6 + 2], _box[k * 6 + 5]);
            int r = (int)(MathF.Sqrt((nx - cx) * (nx - cx) + (nz - cz) * (nz - cz)) / step);
            if (r < rings) top[r] = Math.Max(top[r], _box[k * 6 + 4] - Ground);
        }
        var sb = new System.Text.StringBuilder();
        for (int r = 0; r < rings; r++) sb.Append($" {r * step:0}:{top[r]:0}");
        return sb.ToString();
    }

    // p (場面の中の位置) に一番近い立っている棟 (無ければ -1)
    internal static int Nearest(Vector3 p, float maxDist)
    {
        int best = -1;
        float bd = maxDist * maxDist;
        for (int k = 0; k < _bstate.Length; k++)
        {
            if (_bstate[k] == 2) continue;
            float cx = Math.Clamp(p.x, _box[k * 6], _box[k * 6 + 3]), cy = Math.Clamp(p.y, _box[k * 6 + 1], _box[k * 6 + 4]), cz = Math.Clamp(p.z, _box[k * 6 + 2], _box[k * 6 + 5]);
            float d = (p.x - cx) * (p.x - cx) + (p.y - cy) * (p.y - cy) + (p.z - cz) * (p.z - cz);
            if (d < bd) { bd = d; best = k; }
        }
        return best;
    }

    // 棟 k の足元から点 (x, z) までの水平の距離
    internal static float GapTo(int k, float x, float z)
    {
        if (k < 0 || k >= _bstate.Length) return float.MaxValue;
        float dx = Math.Clamp(x, _box[k * 6], _box[k * 6 + 3]) - x, dz = Math.Clamp(z, _box[k * 6 + 2], _box[k * 6 + 5]) - z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    // 当たった所を棟 k の中の高さの割合 (1..255・0 = 分からない) と、撃った所から当たった所への水平の向き (0..255) に詰める。
    // 戦いの間はこの 2 つをホストへ送り、崩れを配る時に全員へ同じ値を渡す (どの高さで折れてどちらへ倒れるかを揃える)
    internal static void HitCode(int k, Vector3 hit, Vector3 from, out byte h, out byte dir)
    {
        h = 0; dir = 0;
        if (k < 0 || k >= _bstate.Length) return;
        float y0 = _box[k * 6 + 1], y1 = _box[k * 6 + 4];
        float f = y1 > y0 ? Math.Clamp((hit.y - y0) / (y1 - y0), 0f, 1f) : 0.5f;
        h = (byte)(1 + (int)MathF.Round(f * 254f));
        float dx = hit.x - from.x, dz = hit.z - from.z;
        if (dx * dx + dz * dz < 1e-4f) { dx = hit.x - (_box[k * 6] + _box[k * 6 + 3]) * 0.5f; dz = hit.z - (_box[k * 6 + 2] + _box[k * 6 + 5]) * 0.5f; dx = -dx; dz = -dz; }
        // 倒れる向きは 16 方位に丸めてから送る (受け手は三角関数を通さず整数で方位を取る)
        float a = MathF.Atan2(dz, dx) / (2f * MathF.PI);
        dir = (byte)((((int)MathF.Round(a * 16f)) & 15) * 16);
    }

    // 棟 k を dmg 削る (hit = 当たった所・from = 撃った所 (場面の中))。燃え始めた/崩れ始めたら true
    internal static bool Damage(int k, float dmg, Vector3 hit, Vector3 from)
    {
        if (!Active || _city == IntPtr.Zero || k < 0 || k >= _bstate.Length || _bstate[k] == 2) return false;
        HitCode(k, hit, from, out _hitH[k], out _hitDir[k]);
        _hp[k] -= dmg;
        if (_hp[k] <= 0f) { Collapse(k); return true; }
        if (_bstate[k] == 0 && _hp[k] < _hpMax[k] * 0.5f)
        {
            _bstate[k] = 1;
            _mark(_city, k, 1, 0f);
            Rewrite(k, false);
            // 火元は当たった所の一番近い壁の上に置く
            float* n = stackalloc float[3];
            float* p = stackalloc float[3];
            p[0] = hit.x; p[1] = hit.y; p[2] = hit.z;
            WallNormal(k, hit, n);
            if (_world != IntPtr.Zero) _burn(_world, p, n, k);
            FlightSound.BuildingBurn(Volume(hit), hit.x, hit.y, hit.z);
            return true;
        }
        return false;
    }

    // 崩れの重力 (場面の 1 = 1 m)。シェーダの Collapse と C++ の StepRuins と同じ値
    private const float CollapseG = 9.8f;

    // 高い棟を最後に当たった高さで折り、当たった向きへ倒す (折れない棟は false)。tp = mrp_flt_city_topple の out (9 個)
    private static bool Topple(int k, float t0, float* tp)
    {
        byte hc = _hitH[k];
        float hf = hc == 0 ? -1f : (hc - 1) / 254f;
        int dir16 = hc == 0 ? -1 : ((_hitDir[k] + 8) >> 4) & 15;
        return _topple(_city, k, t0, hf, dir16, tp) != 0;
    }

    private static void Collapse(int k)
    {
        _bstate[k] = 2;
        _roofDirty = true;
        Collapsed++;
        if (Shatter(k)) return;
        float t0 = _clock + 0.001f;
        float* tp = stackalloc float[9];
        bool topple = Topple(k, t0, tp);
        if (!topple) _mark(_city, k, 1, t0);
        Rewrite(k, true);
        float h = _box[k * 6 + 4] - _box[k * 6 + 1];
        float fallT = topple ? tp[7] : MathF.Sqrt(2f * h / CollapseG) + 0.35f;
        _clockUntil = Math.Max(_clockUntil, t0 + fallT + 1.5f); // 瓦礫の粉とくすぶりは落ちきって 1 秒で出揃う
        // 折れた棟は上の塊が傾き始めたら切り株の高さへ (倒れていく塊には当たらない)。
        // 足元から沈む棟は見た目の頂上 (H - g t² / 2) を追って 3 段で下げ、最後に瓦礫の高さへ (沈んだ所に見えない壁を残さない)
        if (topple) Flatten.Add((k, t0 + 0.35f + tp[6] * 0.35f, tp[0]));
        else
        {
            float y0 = _box[k * 6 + 1];
            for (int i = 1; i <= 3; i++)
            {
                float drop = h * i * 0.25f; // 頂上がこれだけ沈んだ時刻に、その高さで切る
                Flatten.Add((k, t0 + 0.35f + MathF.Sqrt(2f * drop / CollapseG), y0 + h - drop));
            }
            Flatten.Add((k, t0 + fallT, 0f));
        }
        Shader.SetGlobalFloat(_clockId, _clock);
        float* c = stackalloc float[3];
        c[0] = (_box[k * 6] + _box[k * 6 + 3]) * 0.5f; c[1] = _box[k * 6 + 1]; c[2] = (_box[k * 6 + 2] + _box[k * 6 + 5]) * 0.5f;
        if (_world != IntPtr.Zero) _ruin(_world, c, (_box[k * 6 + 3] - _box[k * 6]) * 0.5f, (_box[k * 6 + 5] - _box[k * 6 + 2]) * 0.5f, h, k, topple ? tp : null);
        // 折れる棟は折れた時に小さく鳴り、倒れた塊が地面を打つ時に大きく鳴る
        FlightSound.BuildingCollapse(Volume(new Vector3(c[0], c[1] + h * 0.3f, c[2])) * (topple ? 0.45f : 1f), h, c[0], c[1] + h * 0.3f, c[2]);
        FlightCars.OnCollapse(_box[k * 6], _box[k * 6 + 2], _box[k * 6 + 3], _box[k * 6 + 5]);
        if (topple)
        {
            CarsUnderFall(tp);
            Impacts.Add((t0 + 0.35f + tp[6], new Vector3(tp[1] + tp[3] * tp[5] * 0.6f, c[1], tp[2] + tp[4] * tp[5] * 0.6f), tp[5]));
        }
    }

    // ---- 塊に割れて崩れる棟 ----
    // 棟を当たりの箱ごとに升目の塊に割り、C++ の剛体で落とす (撃たれた所が砕けて支えを失った塊から外れ、落ちた塊が下の塊を潰していく)。
    // 塊ごとに _vpc 頂点 (面の枠 × 扇) を C++ が書き、動いた塊があるフレームだけその範囲を上げる。
    // 16 ビットの添字に収めるため、網目は MeshChunks 個の塊ごとに分ける。
    // 塊の動きは端末ごとの物理なので、どの塊がどこへ落ちるかは画面ごとに少し違う (当たりの箱は残った切り株の高さへ下げるだけ)
    private const int DebrisCap = 1536; // C++ の MaxChunks と同じ
    private const int DebrisRuns = 32;  // 1 フレームに分けて上げる区間の数
    // 1 枚の網目の塊の数 (塊 1 つの頂点の数は C++ が決める・16 ビットの添字に収まる 65535 頂点まで)
    private static int MeshChunks => 65535 / _vpc;
    private static int _vpc, _faceV; // 塊 1 つの頂点の数・面 1 枚の枠の頂点の数 (C++ が決める)
    private static Mesh[] _debrisMeshes;
    private static byte* _debrisBuf;
    private static int _layer;
    private static readonly System.Collections.Generic.List<(int Bld, float Cut)> Shattered = new();
    private static float _debrisCutT, _bakeT;
    private static readonly float[] _stat4 = new float[4];
    // 塊の枠の端末の格 (C++ の DebrisDetail と同じ・見た目の粒の倍率)
    private static float DebrisDetailK => Math.Clamp(FlightQuality.FxScale, 0.3f, 1f);

    private static bool Shatter(int k)
    {
        if (_world == IntPtr.Zero || _city == IntPtr.Zero) return false;
        byte hc = _hitH[k];
        float hf = hc == 0 ? -1f : (hc - 1) / 254f;
        int dir16 = hc == 0 ? -1 : ((_hitDir[k] + 8) >> 4) & 15;
        // 塊の枠が足りなければ (-1)、崩れ終わった棟の塊を瓦礫の網目へ移して空けてからもう一度 (何棟目でも塊で崩れる)
        int r = _shatter(_city, _world, k, hf, dir16);
        if (r < 0 && BakeDebris() > 0) r = _shatter(_city, _world, k, hf, dir16);
        if (r <= 0) return false;
        EnsureDebrisMesh();
        Rewrite(k, true);
        Shattered.Add((k, 1e9f));
        float h = _box[k * 6 + 4] - _box[k * 6 + 1];
        var c = new Vector3((_box[k * 6] + _box[k * 6 + 3]) * 0.5f, _box[k * 6 + 1] + h * 0.3f, (_box[k * 6 + 2] + _box[k * 6 + 5]) * 0.5f);
        FlightSound.BuildingCollapse(Volume(c) * 0.6f, h, c.x, c.y, c.z);
        FlightCars.OnCollapse(_box[k * 6] - h * 0.3f, _box[k * 6 + 2] - h * 0.3f, _box[k * 6 + 3] + h * 0.3f, _box[k * 6 + 5] + h * 0.3f);
        return true;
    }

    // 塊が打った音: 壁に当たった時の音を大きさと遠さで鳴らす (C++ が 0.12 秒に 1 回までに間引く)
    internal static void OnRubble(float x, float y, float z, float k)
    {
        float v = Volume(new Vector3(x, y, z)) * Math.Clamp(0.35f + 0.5f * k, 0f, 1f);
        if (v > 0.03f) FlightSound.BuildingHit(v);
    }

    internal static bool DebrisStat(float[] dst)
    {
        if (_world == IntPtr.Zero || dst.Length < 4) return false;
        fixed (float* d = dst) _debrisStat(_world, d);
        return true;
    }

    private static void EnsureDebrisMesh()
    {
        if (_debrisMeshes != null || !_root) return;
        _debrisBuf = (byte*)System.Runtime.InteropServices.NativeMemory.AllocZeroed((nuint)(DebrisCap * _vpc * Stride));
        int n = (DebrisCap + MeshChunks - 1) / MeshChunks;
        _debrisMeshes = new Mesh[n];
        for (int m = 0; m < n; m++)
        {
            int c0 = m * MeshChunks, cn = Math.Min(MeshChunks, DebrisCap - c0);
            _debrisMeshes[m] = NewDebrisObject("MrpFlightDebris", cn, _debrisBuf + (long)c0 * _vpc * Stride, true);
        }
    }

    // 塊 cn 個分の網目と、それを描く物を作る (中身は buf から・動く塊の網目は dynamic)
    private static Mesh NewDebrisObject(string name, int cn, byte* buf, bool dynamic)
    {
        // 場面を出る時に Clear が壊す (Meshes)。それまでは Unity に捨てさせない (配列で覚えるので生死を見ずに使う)
        var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
        if (dynamic) mesh.MarkDynamic();
        var attrs = new Il2CppStructArray<VertexAttributeDescriptor>((long)5);
        attrs[0] = new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0);
        attrs[1] = new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4, 0);
        attrs[2] = new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4, 0);
        attrs[3] = new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 0);
        attrs[4] = new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 4, 0);
        mesh.SetVertexBufferParamsFromArray(cn * _vpc, attrs);
        mesh.InternalSetVertexBufferData(0, (IntPtr)buf, 0, 0, cn * _vpc, Stride, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        mesh.triangles = DebrisIndices(cn);
        // 塊は街のどこにでも落ちるので、街全体を囲う範囲 (毎フレーム計り直さない)
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 12000f);
        Meshes.Add(mesh);
        var go = new GameObject(name) { layer = _layer };
        go.transform.SetParent(_root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = MrpBundle.FlightMaterials[4];
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        return mesh;
    }

    // 毎フレーム: 動いた塊があれば頂点を上げる・0.25 秒ごとに割れた棟の当たりを残った切り株の高さへ
    private static void TickDebris(float dt)
    {
        if (_debrisMeshes == null || _world == IntPtr.Zero) return;
        // 変わった塊の区間だけを、かかる網目ごとに上げる (止まった塊と建った塊の頂点は上げ直さない)
        int* runs = stackalloc int[DebrisRuns * 2];
        int rn = _debrisVerts(_world, _debrisBuf, DebrisCap, runs, DebrisRuns);
        for (int r = 0; r < rn; r++)
        {
            int lo = runs[r * 2], hi = runs[r * 2 + 1];
            for (int m = lo / MeshChunks; m < _debrisMeshes.Length && m * MeshChunks < hi; m++)
            {
                int c0 = m * MeshChunks, a = Math.Max(lo, c0), b = Math.Min(hi, c0 + MeshChunks);
                _debrisMeshes[m].InternalSetVertexBufferData(0, (IntPtr)(_debrisBuf + (long)a * _vpc * Stride), 0, (a - c0) * _vpc, (b - a) * _vpc, Stride,
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds);
            }
        }
        _debrisCutT -= dt;
        if (_debrisCutT > 0f) return;
        _debrisCutT = 0.25f;
        if (Shattered.Count > 0) FlattenShattered();
        // 枠が 7 割を超えたら、崩れ終わった棟を早めに瓦礫の網目へ移す (次に崩れる棟が前の崩れ方へ戻らない・1 秒に 1 回)
        _bakeT -= 0.25f;
        if (_bakeT <= 0f && DebrisStat(_stat4) && _stat4[2] > DebrisCap * 0.7f * DebrisDetailK) { _bakeT = 1f; BakeDebris(); }
    }

    private static void FlattenShattered()
    {
        for (int i = Shattered.Count - 1; i >= 0; i--)
        {
            var (k, cut) = Shattered[i];
            float top = _debrisTop(_world, k);
            // 瓦礫の網目へ移した棟 (塊が無い) は、移す前に下げた高さのまま
            if (top > 1e8f) { Shattered.RemoveAt(i); continue; }
            if (top >= cut - 0.5f) continue;
            // 建った塊が無くなれば瓦礫の高さ (0 = 地面からの決まった高さ)
            _flatten(_city, k, top > _box[k * 6 + 1] + 1f ? top : 0f);
            if (top <= _box[k * 6 + 1] + 1f) Shattered.RemoveAt(i); else Shattered[i] = (k, top);
        }
    }

    // ---- 瓦礫の網目 ----
    // 崩れ終わった棟の塊を移す動かない網目。1 枚に MeshChunks 個の塊まで (16 ビットの添字に収まる)・足りなければ次の 1 枚
    private static Mesh _rubbleMesh;
    private static int _rubbleUsed;
    private static byte* _bakeBuf;

    // 空いた枠の数を返す
    private static int BakeDebris()
    {
        if (_world == IntPtr.Zero || !_root) return 0;
        // 移す前に、切り株の当たりを今の高さへ
        FlattenShattered();
        // 1 棟は今の 1 枚の残りと、その先の RubbleSpill 枚にまたがって移せる (1 枚に入る塊の数より大きな棟も動く枠に残さない)
        if (_bakeBuf == null) _bakeBuf = (byte*)System.Runtime.InteropServices.NativeMemory.AllocZeroed((nuint)((1 + RubbleSpill) * MeshChunks * _vpc * Stride));
        if (!_rubbleMesh) NewRubbleMesh();
        int freed = 0;
        int n = _debrisBake(_world, _bakeBuf, MeshChunks - _rubbleUsed + RubbleSpill * MeshChunks, &freed);
        if (n <= 0) return freed;
        // 1 枚を使い切るまで詰め、あふれた分は新しい 1 枚へ
        for (int off = 0; off < n;)
        {
            if (_rubbleUsed >= MeshChunks) NewRubbleMesh();
            int take = Math.Min(n - off, MeshChunks - _rubbleUsed);
            _rubbleMesh.InternalSetVertexBufferData(0, (IntPtr)(_bakeBuf + (long)off * _vpc * Stride), 0, _rubbleUsed * _vpc, take * _vpc, Stride,
                MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds);
            _rubbleUsed += take;
            off += take;
        }
        Plugin.Logger.LogInfo($"flight debris bake: moved={n} freed={freed} rubble={_rubbleUsed}");
        return freed;
    }

    private const int RubbleSpill = 2;
    private static byte* _rubbleZero; // 新しい 1 枚の初めの中身 (全部 0 = 描かれない)

    private static void NewRubbleMesh()
    {
        if (_rubbleZero == null) _rubbleZero = (byte*)System.Runtime.InteropServices.NativeMemory.AllocZeroed((nuint)(MeshChunks * _vpc * Stride));
        _rubbleMesh = NewDebrisObject("MrpFlightRubble", MeshChunks, _rubbleZero, false);
        _rubbleUsed = 0;
    }

    // 塊 n 個分の三角: 塊ごとに _vpc / _faceV 面 × 扇 (_faceV - 2) 枚 (面の枠の 0 番を要にする・使わない角は前の角と同じ点)
    private static int[] DebrisIndices(int n)
    {
        int faces = _vpc / _faceV, fan = _faceV - 2;
        var idx = new int[n * faces * fan * 3];
        int t = 0;
        for (int f = 0; f < n * faces; f++)
        {
            int v = f * _faceV;
            for (int k = 1; k <= fan; k++) { idx[t++] = v; idx[t++] = v + k; idx[t++] = v + k + 1; }
        }
        return idx;
    }

    // 倒れた塊が落ちる筋 (軸から向きの方へ上の塊の長さ) にかかる道の車も止める
    private static void CarsUnderFall(float* tp)
    {
        float ax = tp[1], az = tp[2], ux = tp[3], uz = tp[4], L = tp[5];
        float ex = ax + ux * L, ez = az + uz * L;
        float w = tp[8] * 0.5f + 10f;
        FlightCars.OnCollapse(Math.Min(ax, ex) - w, Math.Min(az, ez) - w, Math.Max(ax, ex) + w, Math.Max(az, ez) + w);
    }

    // 四角 (x0..x1, z0..z1) に足元が掛かる、崩れていない棟のいちばん高い所 (無ければ地面)
    internal static float TopIn(float x0, float z0, float x1, float z1)
    {
        float top = Ground;
        for (int k = 0; k < _bstate.Length; k++)
        {
            if (_bstate[k] == 2 || _box[k * 6 + 3] < x0 || _box[k * 6] > x1 || _box[k * 6 + 5] < z0 || _box[k * 6 + 2] > z1) continue;
            top = Math.Max(top, _box[k * 6 + 4]);
        }
        return top;
    }

    // 足元が (cx, cz) から半径 r にかかる立っている棟を、その場で崩す (化物の突進)。土煙も音も普段の崩れと同じ。
    // 本番の戦いでは自分では崩さず、削りをホストへ申告する (崩れは全員に配られる・broken = もう申告した棟)。
    // 1 回に崩すのは max 棟まで (残りは次のフレーム)。minH より低い棟は数えずに残す。tall = 崩した棟の高さの合計
    internal static int Crush(float cx, float cz, float r, Vector3 from, float minH, int max, System.Collections.Generic.HashSet<int> broken, out float tall)
    {
        tall = 0f;
        if (!Active || _city == IntPtr.Zero) return 0;
        int n = 0;
        for (int k = 0; k < _bstate.Length && n < max; k++)
        {
            if (_bstate[k] == 2) continue;
            float nx = Math.Clamp(cx, _box[k * 6], _box[k * 6 + 3]), nz = Math.Clamp(cz, _box[k * 6 + 2], _box[k * 6 + 5]);
            if ((nx - cx) * (nx - cx) + (nz - cz) * (nz - cz) > r * r) continue;
            float h = _box[k * 6 + 4] - _box[k * 6 + 1];
            if (h < minH || !broken.Add(k)) continue;
            Vector3 hit;
            hit.x = nx; hit.y = _box[k * 6 + 1] + h * 0.35f; hit.z = nz;
            if (Battle.Active)
            {
                HitCode(k, hit, from, out byte hh, out byte hd);
                CitySync.Note(k, Math.Min(_hpMax[k] * 1.1f + 5f, 4999f), hh, hd);
                CitySync.Hurry();
            }
            else Damage(k, 1e6f, hit, from);
            tall += h;
            n++;
        }
        return n;
    }

    // 足元が (cx, cz) から半径 r にかかる棟を、初めから崩れ落ちた瓦礫にする (化物が根を張った巣・土煙も音も出さない)。
    // 街は全員が同じ形なので、同じ値で呼べば全員の街が同じに崩れる。崩した棟の数を返す
    internal static int Raze(float cx, float cz, float r)
    {
        if (!Active || _city == IntPtr.Zero) return 0;
        // 崩れの時計を先へ送り、時刻 0.001 に崩れ始めた棟が落ちきった姿で出るようにする
        const float Settled = 60f;
        if (_clock < Settled) { _clock = Settled; Shader.SetGlobalFloat(_clockId, _clock); }
        int n = 0;
        for (int k = 0; k < _bstate.Length; k++)
        {
            if (_bstate[k] == 2) continue;
            float nx = Math.Clamp(cx, _box[k * 6], _box[k * 6 + 3]), nz = Math.Clamp(cz, _box[k * 6 + 2], _box[k * 6 + 5]);
            if ((nx - cx) * (nx - cx) + (nz - cz) * (nz - cz) > r * r) continue;
            Settle(k, false);
            n++;
        }
        return n;
    }

    // 棟 k を落ちきった瓦礫にする (土煙も音も無し)。崩れの時計は Raze か ApplyState が先へ送ってある。
    // topple = 高い棟は折れて倒れた姿に (化物の巣はどの棟も足元から崩れた瓦礫の原にする)
    private static void Settle(int k, bool topple = true)
    {
        _bstate[k] = 2;
        _roofDirty = true;
        _hp[k] = 0f;
        float* tp = stackalloc float[9];
        topple = topple && Topple(k, 0.001f, tp);
        if (!topple) _mark(_city, k, 1, 0.001f);
        Rewrite(k, true);
        _flatten(_city, k, topple ? tp[0] : 0f);
        FlightCars.OnCollapse(_box[k * 6], _box[k * 6 + 2], _box[k * 6 + 3], _box[k * 6 + 5]);
        Collapsed++;
    }

    internal static float HpMax(int k) => k >= 0 && k < _hpMax.Length ? _hpMax[k] : 0f;
    // 棟 k が崩れた (崩れ始めも含む)
    internal static bool Down(int k) => k >= 0 && k < _bstate.Length && _bstate[k] == 2;

    // ---- 屋上の高さの地図 (鯨幕が棟に掛かる) ----
    // 立っている棟の足元の範囲に屋上の世界の高さを書き、1 升ふくらませてなだらかにした地図 (RoofN × RoofN・浮動小数)。
    // 布が屋上より 1 升外まで掛かって縁から垂れるように、元の高さより低くはしない。
    // 作り直しは数 ms かかるので、街を作った時の 1 回と、鯨幕が出ている間に棟が崩れた時 (0.5 秒に 1 回まで) だけ
    private const int RoofN = 256;
    private static Texture2D _roofTex;
    private static float[] _roofData = Array.Empty<float>(), _roofTmp = Array.Empty<float>();
    private static bool _roofDirty, _roofForce;
    private static float _roofAt;
    private static Vector3 _roofOrg;
    private static int _roofTexId, _roofRectId;

    private static void TickRoofMap(float dt)
    {
        _roofAt -= dt;
        if (!_roofDirty || _roofAt > 0f || _bstate.Length == 0) return;
        if (!_roofForce && Rites.Kind != Rites.Curtain) return;
        _roofForce = false;
        _roofDirty = false;
        _roofAt = 0.5f;
        if (!SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat)) return; // 持てない端末では幕は棟を抜ける (前の見た目)
        if (_roofTexId == 0) { _roofTexId = Shader.PropertyToID("_MrpCityTop"); _roofRectId = Shader.PropertyToID("_MrpCityTopRect"); }
        // 範囲 = 棟の足元の全体
        float x0 = 1e9f, z0 = 1e9f, x1 = -1e9f, z1 = -1e9f;
        for (int k = 0; k < _bstate.Length; k++)
        {
            x0 = Math.Min(x0, _box[k * 6]); z0 = Math.Min(z0, _box[k * 6 + 2]);
            x1 = Math.Max(x1, _box[k * 6 + 3]); z1 = Math.Max(z1, _box[k * 6 + 5]);
        }
        if (x1 <= x0 || z1 <= z0) return;
        float sx = (x1 - x0) / RoofN, sz = (z1 - z0) / RoofN;
        int n = RoofN * RoofN;
        if (_roofTmp.Length != n) { _roofTmp = new float[n]; _roofData = new float[n * 4]; }
        float gw = _roofOrg.y + Ground;
        Array.Fill(_roofTmp, gw);
        for (int k = 0; k < _bstate.Length; k++)
        {
            // 崩れた棟は瓦礫の低い山 (地面 + 25)
            float top = _roofOrg.y + (_bstate[k] == 2 ? Ground + 25f : _box[k * 6 + 4]);
            int i0 = Math.Max(0, (int)((_box[k * 6] - x0) / sx)), i1 = Math.Min(RoofN - 1, (int)((_box[k * 6 + 3] - x0) / sx));
            int j0 = Math.Max(0, (int)((_box[k * 6 + 2] - z0) / sz)), j1 = Math.Min(RoofN - 1, (int)((_box[k * 6 + 5] - z0) / sz));
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                    if (_roofTmp[j * RoofN + i] < top) _roofTmp[j * RoofN + i] = top;
        }
        // 1 升ふくらませ (周りの一番高い所)、なだらかにして (3×3 の平均)、元より低くはしない
        for (int j = 0; j < RoofN; j++)
            for (int i = 0; i < RoofN; i++)
            {
                float m = gw;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int ii = Math.Clamp(i + di, 0, RoofN - 1), jj = Math.Clamp(j + dj, 0, RoofN - 1);
                        m = Math.Max(m, _roofTmp[jj * RoofN + ii]);
                    }
                _roofData[(j * RoofN + i) * 4] = m;
            }
        for (int j = 0; j < RoofN; j++)
            for (int i = 0; i < RoofN; i++)
            {
                float sum = 0f;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int ii = Math.Clamp(i + di, 0, RoofN - 1), jj = Math.Clamp(j + dj, 0, RoofN - 1);
                        sum += _roofData[(jj * RoofN + ii) * 4];
                    }
                _roofData[(j * RoofN + i) * 4 + 1] = Math.Max(sum / 9f, _roofTmp[j * RoofN + i]);
            }
        for (int c = 0; c < n; c++) { _roofData[c * 4] = _roofData[c * 4 + 1]; _roofData[c * 4 + 1] = 0f; }
        if (!_roofTex)
            _roofTex = new Texture2D(RoofN, RoofN, TextureFormat.RGBAFloat, false, true)
            {
                name = "MrpCityTop",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontUnloadUnusedAsset,
            };
        fixed (float* p = _roofData) _roofTex.LoadRawTextureData((IntPtr)p, _roofData.Length * 4);
        _roofTex.Apply(false, false);
        Shader.SetGlobalTexture(_roofTexId, _roofTex);
        Shader.SetGlobalVector(_roofRectId, new Vector4(_roofOrg.x + x0, _roofOrg.z + z0, 1f / (x1 - x0), 1f / (z1 - z0)));
    }

    // ---- 大技が棟を突き破る ----
    // 化物の大技の硬く重い物 (根・棺) が通った棟を、当たった所から崩す。戦いの間は化物の人の画面だけが決めてホストへ送る
    // (形は全員の画面で同じ式なので、誰が決めても同じ棟)・一人の時はその場で。from = 化物の中心 (倒れる向きの元)
    internal static bool CrushOwner => !Battle.Active || Battle.LocalIsAbyss;

    private static void CrushOne(int k, Vector3 hit, Vector3 from)
    {
        float dmg = Math.Min(_hpMax[k] * 2f + 10f, 4999f);
        if (Battle.Active) { HitCode(k, hit, from, out byte hh, out byte hd); CitySync.Note(k, dmg, hh, hd); }
        else Damage(k, dmg, hit, from);
    }

    // 線分 a→b (太さ r) にかかる立っている棟を崩す。崩した数
    internal static int CrushCapsule(Vector3 a, Vector3 b, float r, Vector3 from)
    {
        if (!Active || _city == IntPtr.Zero || !CrushOwner) return 0;
        float lx = Math.Min(a.x, b.x) - r, hx = Math.Max(a.x, b.x) + r, ly = Math.Min(a.y, b.y) - r, hy = Math.Max(a.y, b.y) + r, lz = Math.Min(a.z, b.z) - r, hz = Math.Max(a.z, b.z) + r;
        float dx = b.x - a.x, dy = b.y - a.y, dz = b.z - a.z, len = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        int steps = Math.Max(1, (int)(len / Math.Max(r * 0.5f, 4f)));
        int n = 0;
        for (int k = 0; k < _bstate.Length; k++)
        {
            if (_bstate[k] == 2) continue;
            float x0 = _box[k * 6], y0 = _box[k * 6 + 1], z0 = _box[k * 6 + 2], x1 = _box[k * 6 + 3], y1 = _box[k * 6 + 4], z1 = _box[k * 6 + 5];
            if (x1 < lx || x0 > hx || y1 < ly || y0 > hy || z1 < lz || z0 > hz) continue;
            for (int s = 0; s <= steps; s++)
            {
                float u = s / (float)steps;
                float px = a.x + dx * u, py = a.y + dy * u, pz = a.z + dz * u;
                float cx = Math.Clamp(px, x0, x1) - px, cy = Math.Clamp(py, y0, y1) - py, cz = Math.Clamp(pz, z0, z1) - pz;
                if (cx * cx + cy * cy + cz * cz > r * r) continue;
                Vector3 hit; hit.x = px + cx; hit.y = py + cy; hit.z = pz + cz;
                CrushOne(k, hit, from);
                n++;
                break;
            }
        }
        return n;
    }

    // 水平の向き (ux, uz) の箱 (真ん中 c・横の半分 ha (u の向き)・hb (u に直交)・縦の範囲 ylo..yhi) にかかる立っている棟を崩す
    internal static int CrushBox(Vector3 c, float ux, float uz, float ha, float hb, float ylo, float yhi, Vector3 from)
    {
        if (!Active || _city == IntPtr.Zero || !CrushOwner) return 0;
        float ex = MathF.Abs(ux) * ha + MathF.Abs(uz) * hb, ez = MathF.Abs(uz) * ha + MathF.Abs(ux) * hb;
        int n = 0;
        for (int k = 0; k < _bstate.Length; k++)
        {
            if (_bstate[k] == 2) continue;
            float x0 = _box[k * 6], y0 = _box[k * 6 + 1], z0 = _box[k * 6 + 2], x1 = _box[k * 6 + 3], y1 = _box[k * 6 + 4], z1 = _box[k * 6 + 5];
            if (y1 < ylo || y0 > yhi) continue;
            if (x1 < c.x - ex || x0 > c.x + ex || z1 < c.z - ez || z0 > c.z + ez) continue;
            // 箱の向きの軸でも分ける (棟の足元の 4 角を u と v へ写した範囲と、箱の範囲が重なるか)
            float bx = (x0 + x1) * 0.5f - c.x, bz = (z0 + z1) * 0.5f - c.z, wx = (x1 - x0) * 0.5f, wz = (z1 - z0) * 0.5f;
            float pa = bx * ux + bz * uz, ra = wx * MathF.Abs(ux) + wz * MathF.Abs(uz);
            float pb = -bx * uz + bz * ux, rb = wx * MathF.Abs(uz) + wz * MathF.Abs(ux);
            if (MathF.Abs(pa) > ha + ra || MathF.Abs(pb) > hb + rb) continue;
            Vector3 hit; hit.x = Math.Clamp(c.x, x0, x1); hit.y = Math.Clamp((ylo + yhi) * 0.5f, y0, y1); hit.z = Math.Clamp(c.z, z0, z1);
            CrushOne(k, hit, from);
            n++;
        }
        return n;
    }

    // 化物の光の柱が棟を削る速さ (毎秒)。柱は棟で少し止まる: 中くらいの棟 (耐久 60) は【BeamBase】で約 1.5 秒持ち、
    // 大きな棟もどれも【BeamSlowest】秒で崩れる (大きさに比例させると一番大きな棟が 25 秒も柱を止める)
    private const float BeamBase = 40f, BeamSlowest = 8f;
    internal static float BeamRate(int k) => Math.Max(BeamBase, HpMax(k) / BeamSlowest);

    // ホストが決めた棟の状態 (1 燃える・2 崩れる) を当てる。animate = その場で燃え始め/崩れ始める (土煙と音)・
    // false = 後から入った人の街へ、もうそうなっている姿で
    // hitH / hitDir = 崩れを決めた当たりの高さと向き (HitCode の形・0 0 = 分からない)
    internal static void ApplyState(int k, byte st, bool animate, byte hitH = 0, byte hitDir = 0)
    {
        if (!Active || _city == IntPtr.Zero || k < 0 || k >= _bstate.Length || _bstate[k] >= st) return;
        if (st >= 2)
        {
            if (hitH != 0) { _hitH[k] = hitH; _hitDir[k] = hitDir; }
            if (animate) { Collapse(k); return; }
            const float Settled = 60f;
            if (_clock < Settled) { _clock = Settled; Shader.SetGlobalFloat(_clockId, _clock); }
            Settle(k);
            return;
        }
        _bstate[k] = 1;
        _hp[k] = Math.Min(_hp[k], _hpMax[k] * 0.5f);
        _mark(_city, k, 1, 0f);
        Rewrite(k, false);
        // 火元は棟の壁の真ん中の高さ (どこに当たったかは撃った人の画面にしか無い)
        float* n = stackalloc float[3];
        float* p = stackalloc float[3];
        var at = new Vector3((_box[k * 6] + _box[k * 6 + 3]) * 0.5f, _box[k * 6 + 1] + (_box[k * 6 + 4] - _box[k * 6 + 1]) * 0.6f, _box[k * 6 + 2]);
        p[0] = at.x; p[1] = at.y; p[2] = at.z;
        n[0] = 0f; n[1] = 0f; n[2] = -1f;
        if (_world != IntPtr.Zero) _burn(_world, p, n, k);
        if (animate) FlightSound.BuildingBurn(Volume(at), at.x, at.y, at.z);
    }

    // 自分の船からの距離で音の大きさ (1500 で聞こえなくなる)
    // 2D の船内から見ている時 (OuterCity) は、街の音を鳴らさない
    private static float Volume(Vector3 p) => CityLens.On ? 0f : Math.Clamp(1f - Vector3.Distance(p, Arena.LocalShipPos) / 1500f, 0f, 1f);

    private static void WallNormal(int k, Vector3 p, float* n)
    {
        float* b = stackalloc float[6];
        for (int i = 0; i < 6; i++) b[i] = _box[k * 6 + i];
        float dx0 = Math.Abs(p.x - b[0]), dx1 = Math.Abs(p.x - b[3]), dz0 = Math.Abs(p.z - b[2]), dz1 = Math.Abs(p.z - b[5]), dy = Math.Abs(p.y - b[4]);
        float m = Math.Min(Math.Min(Math.Min(dx0, dx1), Math.Min(dz0, dz1)), dy);
        n[0] = m == dx0 ? -1f : (m == dx1 ? 1f : 0f);
        n[1] = m == dy && n[0] == 0f ? 1f : 0f;
        n[2] = n[0] == 0f && n[1] == 0f ? (m == dz0 ? -1f : 1f) : 0f;
    }

    // 棟 k の頂点 (と崩れたなら障害灯) をメッシュへ書き直す
    private static void Rewrite(int k, bool lamps)
    {
        int mi = _range[k * 5], v0 = _range[k * 5 + 1], v1 = _range[k * 5 + 2];
        WriteRange(mi, v0, v1);
        if (lamps) WriteRange(_lampChunk, _range[k * 5 + 3], _range[k * 5 + 4]);
    }

    private static void WriteRange(int mi, int v0, int v1)
    {
        if (v1 <= v0 || mi < 0 || mi >= _chunk.Length || !_chunk[mi]) return;
        byte* src = _verts(_city, mi);
        if (src == null) return;
        _chunk[mi].InternalSetVertexBufferData(0, (IntPtr)(src + (long)v0 * Stride), 0, v0, v1 - v0, Stride,
            MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds);
    }

    // ---- 小物の升の出し入れ ----
    // 形 (ベンチ・木・車…) は近くの升だけ描く (遠くでは画素より小さく、頂点の処理だけが残る)。灯の板はもっと遠くまで。
    // カメラが 40 動くたびに見直し、変わった升の enabled だけを書く
    private struct PropSlot { public MeshRenderer R; public float X, Z; public bool Lamp, On; }
    private static readonly System.Collections.Generic.List<PropSlot> PropSlots = new();
    private static float _propX = 1e9f, _propZ = 1e9f;
    internal static readonly Vector2[] PropFirst = new Vector2[6]; // 種類ごとの最初の 1 つの位置 (街の座標・確かめ用)
    private const float PropHalfDiag = 283f; // 升 (400) の中心から角まで

    internal static void Props(float camX, float camZ)
    {
        if (PropSlots.Count == 0) return;
        float mx = camX - _propX, mz = camZ - _propZ;
        if (mx * mx + mz * mz < 40f * 40f) return;
        _propX = camX; _propZ = camZ;
        bool phone = !FlightQuality.FarProps;
        float rGeo = (phone ? 650f : 950f) + PropHalfDiag, rLamp = (phone ? 1700f : 2600f) + PropHalfDiag;
        for (int i = 0; i < PropSlots.Count; i++)
        {
            var s = PropSlots[i];
            float dx = s.X - camX, dz = s.Z - camZ, r = s.Lamp ? rLamp : rGeo;
            bool on = dx * dx + dz * dz < r * r;
            if (on == s.On || !s.R) continue;
            s.On = on;
            s.R.enabled = on;
            PropSlots[i] = s;
        }
    }

    internal static void Clear()
    {
        if (_roofRectId != 0) Shader.SetGlobalVector(_roofRectId, Vector4.zero);
        SetTowerDown(false);
        if (_city != IntPtr.Zero && !Recycle())
        {
            _destroy(_city);
            foreach (var s in _live) if (s.M) UnityEngine.Object.Destroy(s.M);
            _live = Array.Empty<Spare>();
        }
        _city = IntPtr.Zero;
        _world = IntPtr.Zero;
        _chunk = Array.Empty<Mesh>();
        _bstate = Array.Empty<byte>();
        _clockUntil = -1f;
        foreach (var m in Meshes) if (m) UnityEngine.Object.Destroy(m);
        Meshes.Clear();
        SlideMeshes.Clear();
        if (Active) SlideReset();
        PropSlots.Clear();
        _propX = _propZ = 1e9f;
        _debrisMeshes = null;
        if (_debrisBuf != null) { System.Runtime.InteropServices.NativeMemory.Free(_debrisBuf); _debrisBuf = null; }
        _rubbleMesh = null;
        _rubbleUsed = 0;
        if (_bakeBuf != null) { System.Runtime.InteropServices.NativeMemory.Free(_bakeBuf); _bakeBuf = null; }
        if (_rubbleZero != null) { System.Runtime.InteropServices.NativeMemory.Free(_rubbleZero); _rubbleZero = null; }
        Shattered.Clear();
        FlightCarMesh.Clear();
        if (Active)
        {
            FlightSound.Siren(false, 0f, 1f);
            ResetAlarm();
        }
        _sirenOn = false;
        _root = null;
        Active = false;
        FlightCars.End();
    }
}
