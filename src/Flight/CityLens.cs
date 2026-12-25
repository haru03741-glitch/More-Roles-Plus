using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace MoreRolesPlus.Flight;

// 3D の夜の街を、2D のマップの板へ映すための部品: 街・見下ろすカメラ・空・画面と同じ形の描き先。
// 街は 1 つしか持てないので、使い手 (船の外の街・魔界へ溶けるマップ) は 1 つずつ。3D の場面へ入る時は先に手放す (Arena.Enter)。
// 使い手は Open → 毎フレーム Aim (カメラの置き場) と Draw → Close。描き先が作り直されたら Target が変わる
internal static class CityLens
{
    internal static bool On { get; private set; }
    internal static object Owner { get; private set; }
    internal static RenderTexture Target { get; private set; }
    internal static float BuildMs;
    private static GameObject _root;
    private static Camera _cam;
    private static Transform _camT, _sky;
    private static int _sw, _sh;
    private static bool _skip, _half, _stale;
    private static float _checkIn;
    private static bool _drawing = true; // カメラの enabled の控え (毎フレーム本編側を読まない)

    // 使える (素材と、裏で組む街ができている)。できていなければ組み始める
    internal static bool Ready => MrpBundle.FlightReady && FlightCity.Prepare();

    internal static bool Open(object owner, float fov)
    {
        Close(Owner);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        int layer = Arena.Layer;
        _root = new GameObject("MrpCityLens") { layer = layer };
        _root.transform.position = Arena.OriginPos;
        Shader.SetGlobalVector(Shader.PropertyToID("_MrpFltOrg"), new Vector4(Arena.OriginPos.x, 0f, 0f, 0f));
        On = true;
        Owner = owner;
        FlightQuality.EnterView();
        if (!FlightCity.Build(_root.transform, layer, 20261118u, System.IntPtr.Zero, true)) { Close(owner); return false; }
        Arena.StageLight(true);
        Shader.SetGlobalVector(Shader.PropertyToID("_MrpFltBoss"), Vector4.zero);

        var camGo = new GameObject("MrpCityLensCam") { layer = layer };
        camGo.transform.SetParent(_root.transform, false);
        _camT = camGo.transform;
        _cam = camGo.AddComponent<Camera>();
        _cam.cullingMask = 1 << layer;
        _cam.clearFlags = CameraClearFlags.SolidColor;
        _cam.backgroundColor = new Color(FlightCity.Sky.x, FlightCity.Sky.y, FlightCity.Sky.z, 1f);
        _cam.orthographic = false;
        _cam.nearClipPlane = 1f;
        _cam.farClipPlane = 2600f;
        _cam.fieldOfView = fov;
        var main = Camera.main;
        _cam.depth = (main ? main.depth : 0f) - 20f;
        _drawing = true;
        _checkIn = 0f;

        var sky = new GameObject("MrpCityLensSky") { layer = layer };
        sky.transform.SetParent(_root.transform, false);
        sky.transform.localScale = new Vector3(2400f, 2400f, 2400f);
        sky.AddComponent<MeshFilter>().sharedMesh = Arena.SkyMesh();
        sky.AddComponent<MeshRenderer>().sharedMaterial = MrpBundle.FlightMaterials[6];
        _sky = sky.transform;
        MakeTarget();
        BuildMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000f / System.Diagnostics.Stopwatch.Frequency;
        return Target;
    }

    // owner が持っている時だけ手放す (別の使い手へ移った後に古い使い手が閉じても消さない)。null = 誰が持っていても手放す
    internal static void Close(object owner)
    {
        if (!On || owner != null && !ReferenceEquals(owner, Owner)) return;
        On = false;
        Owner = null;
        FlightCity.Clear();
        if (_cam) _cam.targetTexture = null;
        if (_root) Object.Destroy(_root);
        if (Target) { Target.Release(); Object.Destroy(Target); }
        _root = null;
        _cam = null;
        _camT = _sky = null;
        Target = null;
    }

    // 3D の場面の座標 (街の root から) でカメラを置く。空はカメラに付いて回る
    internal static void Aim(Vector3 at, Quaternion rot)
    {
        if (!On) return;
        _camT.localPosition = at;
        _camT.localRotation = rot;
        _sky.localPosition = at;
        FlightCity.Props(at.x, at.z);
    }

    internal static float Fov { set { if (_cam) _cam.fieldOfView = value; } }

    // この フレームに描くか。画質が低い時は 1 コマおきに描く。画面の大きさが変わったら描き先を作り直す (戻り値 = 作り直した)。
    // 画面の大きさは 0.2 秒ごとにだけ読む
    internal static bool Draw(bool want, float dt)
    {
        if (!On) return false;
        FlightQuality.TickView(want);
        bool remade = false;
        _checkIn -= dt;
        if (_checkIn <= 0f)
        {
            _checkIn = 0.2f;
            if (_stale || Screen.width != _sw || Screen.height != _sh) { MakeTarget(); remade = true; }
        }
        _skip = !_skip;
        bool draw = want && (!_skip || !_half);
        if (draw != _drawing) { _drawing = draw; _cam.enabled = draw; }
        return remade;
    }

    // 画質が変わった: 次に描く時に描き先を作り直す (使い手へは Draw の戻り値で伝わる)
    internal static void Resize()
    {
        _stale = true;
        _checkIn = 0f;
    }

    private static void MakeTarget()
    {
        _stale = false;
        _half = FlightQuality.OuterHalfRate;
        _sw = Screen.width; _sh = Screen.height;
        float k = FlightQuality.OuterScale;
        int w = System.Math.Max(16, (int)(_sw * k)), h = System.Math.Max(16, (int)(_sh * k));
        var old = Target;
        var fmt = SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, FormatUsage.Render) ? GraphicsFormat.B10G11R11_UFloatPack32 : GraphicsFormat.R8G8B8A8_UNorm;
        Target = FlightPost.MakeRt("MrpCityLensRt", w, h, fmt, GraphicsFormat.D24_UNorm_S8_UInt, FlightQuality.OuterMsaa);
        _cam.targetTexture = Target;
        if (old) { old.Release(); Object.Destroy(old); }
    }
}
