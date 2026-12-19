using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace MoreRolesPlus.Flight;

// 戦いの間、2D のマップの船の外を、席の船が今飛んでいる 3D の街そのものにする (3D に入っていない人の画面だけ・見た目だけ)。
// 街を組み、席の船の位置と向きから見下ろすカメラで小さめの絵に描き、船体より奥の板に画面の位置のまま敷く。
// 操縦に合わせて街が流れ、曲がれば傾き、低く飛べばビルが船の脇をかすめる。電文は足さない (席の人の状態は全員に届いている)。
// 船の外が画面に映っていない間は描かない。街は 1 つしか持てないので、3D へ入る時は先に手放す (Arena.Enter)
internal static class OuterCity
{
    internal static bool Enabled = true;
    private const float PerUnit = 1.5f;        // 2D の 1 単位が 3D の何単位か (船の長さから)
    private const float Above = 9f;            // 船の面からカメラまで
    private const float TiltDeg = 30f;         // 真下から、船の左舷の側 (画面の上) へ起こす角度。マップの絵と同じ斜め上からの見え方
    private const float Follow = 0.5f;         // 機体の傾きをどれだけ景色へ映すか
    private const float ShowFor = 2.4f, HideFor = 1.5f;
    private static readonly Vector3 Start0 = new(0f, 40f, -1150f);

    internal static bool On { get; private set; }
    private static GameObject _root, _quad;
    private static Camera _cam;
    private static Transform _camT, _sky, _quadT;
    private static Material _mat;
    private static Mesh _mesh;
    private static RenderTexture _rt;
    private static int _sw, _sh, _gen = -1, _showId, _flipId, _frontId;
    private static float _show, _readyAt = -1f, _checkAt, _noseX, _tailX, _shownSent = -1f;
    private static bool _seen = true, _skip;
    private static double _recv;
    // 船の今の姿 (届いた状態の間を速さで進めて滑らかに追う)
    private static Vector3 _p, _v;
    private static float _yaw, _roll, _pitch, _tYaw, _tRoll, _tPitch;
    private static bool _has;
    internal static float BuildMs;

    private static bool Want => Enabled && Battle.Active && !Arena.Active && MrpBundle.HullMaterials[2] && MrpBundle.FlightReady && _gen == Terrain.GameClock.TerrainGen;

    internal static void Stop()
    {
        if (!On) return;
        On = false;
        FlightCity.Clear();
        if (_cam) _cam.targetTexture = null;
        if (_root) Object.Destroy(_root);
        if (_quad) Object.Destroy(_quad);
        if (_rt) { _rt.Release(); Object.Destroy(_rt); }
        _root = _quad = null;
        _cam = null;
        _camT = _sky = _quadT = null;
        _rt = null;
        _show = 0f;
        _shownSent = -1f;
        _readyAt = -1f;
    }

    // 毎フレーム (本編のカメラが人に付いた後・揺れを足す前)
    internal static void LateTick(float dt)
    {
        if (!On)
        {
            if (!Battle.Active || Arena.Active)
            {
                if (_readyAt >= 0f) FlightCity.DropPrepared();
                _readyAt = -1f;
                return;
            }
            _gen = Terrain.GameClock.TerrainGen;
            if (!Want || MeetingHud.Instance) return;
            // 3D から戻った直後の切り替わりに重ねない
            if (_readyAt < 0f) { _readyAt = Time.time + 0.6f; return; }
            // 形は裏で組む (できるまでは星空のまま)
            if (!FlightCity.Prepare() || Time.time < _readyAt) return;
            if (!Build()) { Enabled = false; return; }
        }
        if (_gen != Terrain.GameClock.TerrainGen || !_root || !_quad) { Stop(); return; }
        bool stay = Battle.Active;
        _show = FxMath.MoveTowards(_show, stay ? 1f : 0f, dt / (stay ? ShowFor : HideFor));
        if (!stay && _show <= 0f) { Stop(); return; }
        dt = FxMath.Min(dt, 0.05f);
        Fly(dt);
        FlightCity.Tick(dt);
        var cam = Camera.main;
        if (!cam) return;
        if (Time.time >= _checkAt)
        {
            _checkAt = Time.time + 0.2f;
            _seen = OutsideInView(cam);
            if (Screen.width != _sw || Screen.height != _sh) MakeTarget();
        }
        // スマホは 1 コマおきに描く
        _skip = !_skip;
        bool draw = _seen && !MeetingHud.Instance && (!_skip || !System.OperatingSystem.IsAndroid());
        if (_cam.enabled != draw) _cam.enabled = draw;
        if (_quad.activeSelf != _seen) _quad.SetActive(_seen);
        if (!_seen) return;
        Place(cam);
        if (_show != _shownSent)
        {
            _shownSent = _show;
            _mat.SetFloat(_showId, _show);
        }
    }

    private static bool Build()
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var ship = ShipStatus.Instance;
        if (!ship) return false;
        int layer = Arena.Layer;
        _root = new GameObject("MrpOuterCity") { layer = layer };
        _root.transform.position = Arena.OriginPos;
        Shader.SetGlobalVector(Shader.PropertyToID("_MrpFltOrg"), new Vector4(Arena.OriginPos.x, 0f, 0f, 0f));
        On = true;
        if (!FlightCity.Build(_root.transform, layer, 20261118u, System.IntPtr.Zero, true)) { Stop(); return false; }
        FlightCity.Raze(Battle.NestPos.x, Battle.NestPos.z, Battle.NestRadius);
        CitySync.ApplyAll();
        Arena.StageLight(true);
        Shader.SetGlobalVector(Shader.PropertyToID("_MrpFltBoss"), Vector4.zero);

        var camGo = new GameObject("MrpOuterCityCam") { layer = layer };
        camGo.transform.SetParent(_root.transform, false);
        _camT = camGo.transform;
        _cam = camGo.AddComponent<Camera>();
        _cam.cullingMask = 1 << layer;
        _cam.clearFlags = CameraClearFlags.SolidColor;
        _cam.backgroundColor = new Color(FlightCity.Sky.x, FlightCity.Sky.y, FlightCity.Sky.z, 1f);
        _cam.orthographic = false;
        _cam.nearClipPlane = 1f;
        _cam.farClipPlane = 2600f;
        _cam.fieldOfView = 58f;
        var main = Camera.main;
        _cam.depth = (main ? main.depth : 0f) - 20f;

        var sky = new GameObject("MrpOuterCitySky") { layer = layer };
        sky.transform.SetParent(_root.transform, false);
        sky.transform.localScale = new Vector3(2400f, 2400f, 2400f);
        sky.AddComponent<MeshFilter>().sharedMesh = Arena.SkyMesh();
        sky.AddComponent<MeshRenderer>().sharedMaterial = MrpBundle.FlightMaterials[6];
        _sky = sky.transform;

        if (!_mat)
        {
            _mat = new Material(MrpBundle.HullMaterials[2]) { name = "MrpOuterCity", hideFlags = HideFlags.HideAndDontSave };
            _showId = Shader.PropertyToID("_Show");
            _flipId = Shader.PropertyToID("_Flip");
            _frontId = Shader.PropertyToID("_Front");
        }
        if (!_mesh)
        {
            _mesh = new Mesh { name = "MrpOuterCityQuad", hideFlags = HideFlags.HideAndDontSave };
            _mesh.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f) };
            _mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        }
        // 星空のすぐ手前 (船体より奥)
        var stars = ship.GetComponentInChildren<StarGen>(true);
        float z = stars ? stars.transform.position.z - 0.05f : 19f;
        _quad = new GameObject("MrpOuterCityQuad");
        _quad.transform.SetParent(ship.transform, true);
        _quad.AddComponent<MeshFilter>().sharedMesh = _mesh;
        var mr = _quad.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _mat;
        if (stars)
        {
            var sr = stars.GetComponent<Renderer>();
            if (sr) { mr.sortingLayerID = sr.sortingLayerID; mr.sortingOrder = sr.sortingOrder; _mat.renderQueue = sr.sharedMaterial ? sr.sharedMaterial.renderQueue : 3000; }
        }
        _quadT = _quad.transform;
        _quadT.position = new Vector3(0f, 0f, z);
        float nose = ShipMotion.Nose;
        _noseX = 27f * nose;
        _tailX = -30f * nose;
        _mat.SetFloat(_flipId, nose < 0f ? 1f : 0f);
        _mat.SetVector(_frontId, new Vector4(_noseX, _tailX, 0f, 0f));
        _show = 0f;
        _has = false;
        MakeTarget();
        BuildMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000f / System.Diagnostics.Stopwatch.Frequency;
        Plugin.Logger.LogInfo($"outer city: built in {BuildMs:0}ms z={z:0.00} stars={(stars ? stars.gameObject.name : "-")} rt={(_rt ? _rt.width : 0)}x{(_rt ? _rt.height : 0)}");
        return _rt;
    }

    private static void MakeTarget()
    {
        _sw = Screen.width; _sh = Screen.height;
        float k = System.OperatingSystem.IsAndroid() ? 0.34f : 0.6f;
        int w = System.Math.Max(16, (int)(_sw * k)), h = System.Math.Max(16, (int)(_sh * k));
        var old = _rt;
        var fmt = SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, FormatUsage.Render) ? GraphicsFormat.B10G11R11_UFloatPack32 : GraphicsFormat.R8G8B8A8_UNorm;
        _rt = FlightPost.MakeRt("MrpOuterCityRt", w, h, fmt, GraphicsFormat.D24_UNorm_S8_UInt, System.OperatingSystem.IsAndroid() ? 1 : 2);
        _cam.targetTexture = _rt;
        _mat.SetTexture("_MainTex", _rt);
        if (old) { old.Release(); Object.Destroy(old); }
    }

    // 席の船の姿を進める。席が空いている間は、その場からゆっくり流される
    private static void Fly(float dt)
    {
        int seat = Battle.SeatPid;
        if (seat >= 0 && FlightWire.PilotMotion(seat, out _, out var v, out var q, out double recv) && FlightWire.PilotPos(seat, out var p, out _))
        {
            if (recv != _recv || !_has)
            {
                _recv = recv;
                float x = q.x, y = q.y, z = q.z, w = q.w;
                float fx = 2f * (x * z + w * y), fy = 2f * (y * z - w * x), fz = 1f - 2f * (x * x + y * y);
                float ry = 2f * (x * y + w * z), uy = 1f - 2f * (x * x + z * z);
                _tYaw = FxMath.Atan2(fx, fz);
                _tPitch = System.MathF.Asin(FxMath.Clamp(fy, -1f, 1f));
                _tRoll = FxMath.Atan2(ry, uy);          // 右舷が上がる向きが正
                _v = v;
                float ex = p.x - _p.x, ey = p.y - _p.y, ez = p.z - _p.z;
                if (!_has || ex * ex + ey * ey + ez * ez > 250f * 250f) { _p = p; _yaw = _tYaw; _pitch = _tPitch; _roll = _tRoll; _has = true; }
                else
                {
                    // 届いた位置とのずれは、次の状態までに少しずつ詰める
                    _err = FxMath.V3(ex, ey, ez);
                }
            }
        }
        else
        {
            if (!_has) { _p = Start0; _yaw = 0f; _has = true; }
            float want = 26f, c = FxMath.Cos(_yaw), s = FxMath.Sin(_yaw), k = FxMath.Min(1f, dt * 0.6f);
            _v = FxMath.V3(_v.x + (s * want - _v.x) * k, _v.y + (FxMath.Clamp(70f - _p.y, -8f, 8f) - _v.y) * k, _v.z + (c * want - _v.z) * k);
            _tYaw = _yaw + 0.05f;
            _tRoll = ShipMotion.Y * 0.35f;
            _tPitch = ShipMotion.X * ShipMotion.Nose * 0.2f;
            _err = default;
        }
        float e = FxMath.Min(1f, dt * 5f);
        _p = FxMath.V3(_p.x + _v.x * dt + _err.x * e, _p.y + _v.y * dt + _err.y * e, _p.z + _v.z * dt + _err.z * e);
        _err = FxMath.V3(_err.x * (1f - e), _err.y * (1f - e), _err.z * (1f - e));
        float r = FxMath.Min(1f, dt * 6f);
        _yaw = Wrap(_yaw + Wrap(_tYaw - _yaw) * r);
        _pitch += (_tPitch - _pitch) * r;
        _roll += Wrap(_tRoll - _roll) * r;
    }
    private static Vector3 _err;

    private static float Wrap(float a)
    {
        while (a > FxMath.PI) a -= 2f * FxMath.PI;
        while (a < -FxMath.PI) a += 2f * FxMath.PI;
        return a;
    }

    private static void Place(Camera main)
    {
        var mt = main.transform;
        Vector3 c = mt.position;
        float half = main.orthographicSize, aspect = main.aspect;
        // 板: 傾いた画面の隅まで覆う
        var qp = _quadT.position;
        _quadT.position = FxMath.V3(c.x, c.y, qp.z);
        float size = half * 2f * (aspect + 1f) * 1.1f;
        var ls = _quadT.parent ? _quadT.parent.lossyScale : Vector3.one;
        _quadT.localScale = FxMath.V3(size / FxMath.Max(0.01f, FxMath.Abs(ls.x)), size / FxMath.Max(0.01f, FxMath.Abs(ls.y)), 1f);
        // カメラ: 船の前 = 画面の右・左舷 = 画面の上。反転したマップでは絵を裏返すので、ここは裏返さない
        float yawDeg = _yaw * 57.29578f, pitch = -_pitch * 57.29578f * Follow, roll = _roll * 57.29578f * Follow;
        var body = Quaternion.Euler(pitch, yawDeg, roll);
        var view = body * ViewRest;
        float sx = c.x * ShipMotion.Nose * PerUnit, sy = c.y * PerUnit;
        // 船の中で見ている所の分だけ、前後と左右へずらす
        Vector3 at = _p + body * new Vector3(-sy, 0f, sx);
        at -= view * Vector3.forward * (Above + half * PerUnit * 1.6f);
        _camT.localPosition = at;
        // 画面の傾き (揺れ) を景色にも掛ける
        _camT.localRotation = view;
        _sky.localPosition = at;
        FlightCity.Props(at.x, at.z);
    }

    // 船の座標 (x = 右舷・y = 上・z = 前) で、右 = 前・上 = 左舷 + 上、を向くカメラ
    private static readonly Quaternion ViewRest = MakeRest();
    private static Quaternion MakeRest()
    {
        float t = TiltDeg * Mathf.Deg2Rad;
        var look = new Vector3(-Mathf.Sin(t), -Mathf.Cos(t), 0f);      // 下 + 左舷の側
        var up = new Vector3(-Mathf.Cos(t), Mathf.Sin(t), 0f);
        return Quaternion.LookRotation(look, up);
    }

    // 画面の中に船の外があるか (粗い格子で見る)
    private static bool OutsideInView(Camera cam)
    {
        if (!Terrain.SolidMap.Valid) return true;
        Vector3 c = cam.transform.position;
        float hh = cam.orthographicSize * 1.1f, hw = hh * cam.aspect;
        for (int i = 0; i <= 12; i++)
            for (int k = 0; k <= 8; k++)
                if (Terrain.SolidMap.BareSky(c.x - hw + hw * 2f * i / 12f, c.y - hh + hh * 2f * k / 8f)) return true;
        return false;
    }

    internal static string Stat() => $"outer(on={On} show={_show:0.00} seen={_seen} p=({_p.x:0},{_p.y:0},{_p.z:0}) yaw={_yaw * 57.3f:0} roll={_roll * 57.3f:0} build={BuildMs:0}ms)";
}
