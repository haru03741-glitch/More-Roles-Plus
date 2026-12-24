using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace MoreRolesPlus.Fx;

// 自分の画面だけの切り替え: 今の画面が溶けて暗くなり、液が引いて次の場所が見える (MRP/MapMelt)。
// 移る直前の画面を 1 枚止めて持つ: 移る前に Request を呼ぶと、メインカメラと同じ写り方のカメラを有効にして RenderTexture へ描かせる。
// 本編の Unity は Camera.Render が削られていて、Android では CommandBuffer.Blit も無いので、有効にしたカメラが次のコマで描くのを待つ
// (Captured が真になってから移る)。Play を呼んだ tick にそのカメラを止めるので、止めた 1 枚は移る直前のコマの絵になる。
// 位置・判定・通信には触らない (板を重ねるだけ)。HUD は別のカメラなので溶けない
internal static class ScreenMelt
{
    internal const float MeltSeconds = 1.35f, HoldSeconds = 0.12f, DrainSeconds = 0.85f;
    private const int ShotKeepFrames = 8; // 最後に頼まれてからこれだけ使われなければ写すのをやめる (写している間は画面を 2 回描く)

    private static RenderTexture _rt;
    private static GameObject _shotGo;
    private static Camera _shot, _shotOf;
    private static int _reqFrame = -1, _askFrame = -1;
    private static bool _rtHeld;   // 写し先を持っている (同上)
    private static bool _shooting; // 写すカメラを有効にしているか (毎フレームの確かめで Unity に触らない)

    private static GameObject _go;
    private static Material _mat;
    private static Mesh _quad;
    private static Camera _playCam;
    private static float _start, _melt;
    private static bool _playing;

    internal static bool Playing => _playing;
    internal static bool Available => MrpBundle.MapMeltMaterial;
    internal static bool Shooting => _shooting && _shot;
    // 写した 1 枚が出来ている (写すカメラを有効にした後に 1 コマ描かれた)
    internal static bool Captured => Shooting && _rt && Time.frameCount > _reqFrame;

    // 移る前に呼ぶ。次のコマから写し始める (呼び続けてよい・もう写していれば何もしない)
    internal static void Request()
    {
        if (_playing) return;
        _askFrame = Time.frameCount;
        if (_shooting && _shotOf) return;
        if (!Available) return;
        var cam = Camera.main;
        if (!cam) return;
        int w = Screen.width, h = Screen.height;
        if (_rt && (_rt.width != w || _rt.height != h)) Release();
        if (!_rt)
        {
            _rt = new RenderTexture(w, h, 24, RenderTextureFormat.Default)
            {
                name = "MrpScreenMelt",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            if (!_rt.Create()) { UnityEngine.Object.Destroy(_rt); _rt = null; return; }
            _rtHeld = true;
        }
        if (!_shot || _shotOf != cam)
        {
            if (_shotGo) UnityEngine.Object.Destroy(_shotGo);
            // メインカメラの子にして、同じ所・同じ向きを写す
            _shotGo = new GameObject("MrpScreenMeltShot");
            _shotGo.transform.SetParent(cam.transform, false);
            _shot = _shotGo.AddComponent<Camera>();
            _shot.enabled = false;
            _shotOf = cam;
        }
        var s = _shot;
        s.orthographic = cam.orthographic;
        s.orthographicSize = cam.orthographicSize;
        s.cullingMask = cam.cullingMask;
        s.clearFlags = cam.clearFlags;
        s.backgroundColor = cam.backgroundColor;
        s.nearClipPlane = cam.nearClipPlane;
        s.farClipPlane = cam.farClipPlane;
        s.depth = cam.depth - 1f;
        s.allowHDR = false;
        s.allowMSAA = false;
        s.targetTexture = _rt;
        s.enabled = true;
        _shooting = true;
        _reqFrame = Time.frameCount;
    }

    // 写すのをやめ、写し先も返す (演出の最中は写し先を残す)
    internal static void Release()
    {
        StopShot();
        if (!_playing) FreeRt();
    }

    private static void StopShot()
    {
        if (_shooting && _shot) _shot.enabled = false;
        _shooting = false;
    }

    private static void FreeRt()
    {
        _rtHeld = false;
        if (_shot) _shot.targetTexture = null;
        if (!_rt) { _rt = null; return; }
        _rt.Release();
        UnityEngine.Object.Destroy(_rt);
        _rt = null;
    }

    // 止めた 1 枚を溶かし始める。melt = 溶けて暗くなるまでの秒。写せていなければ何もしない (偽)
    internal static bool Play(float melt = MeltSeconds)
    {
        if (!Captured) return false;
        var cam = _shotOf;
        StopShot();
        if (!cam || !Build(cam)) { FreeRt(); return false; }
        _playCam = cam;
        _melt = FxMath.Max(0.05f, melt);
        _start = Time.time;
        _playing = true;
        _mat.SetFloat(SeedId, UnityEngine.Random.Range(0f, 97f));
        Plugin.Logger.LogInfo($"[ScreenMelt] play melt={_melt:F2}");
        Frame();
        return true;
    }

    // 階を抜ける: 止めた 1 枚が、沈む時は手前へ迫りながら、浮く時は遠ざかりながら薄れる。写せていなければ何もしない (偽)
    private const float PassSeconds = 0.5f, PassGrow = 0.45f, PassShrink = 0.3f, SolidAdd = 9f;
    private static bool _pass, _passDown;
    private static Material _passMat;

    internal static bool Pass(bool down)
    {
        if (!Captured) return false;
        var cam = _shotOf;
        var shader = Shader.Find("UI/Default");
        StopShot();
        if (!cam || !shader || !Build(cam)) { FreeRt(); return false; }
        if (!_passMat) _passMat = new Material(shader) { name = "MrpFloorPass", hideFlags = HideFlags.HideAndDontSave };
        _passMat.mainTexture = _rt;
        // 半透明の床の絵は写し先の透明度を下げるので、大きな数を足して均し、薄れ方は色の側だけで決める
        _passMat.SetVector("_TextureSampleAdd", new Vector4(0f, 0f, 0f, SolidAdd));
        _go.GetComponent<MeshRenderer>().sharedMaterial = _passMat;
        _playCam = cam;
        _start = Time.time;
        _playing = _pass = true;
        _passDown = down;
        PassFrame();
        return true;
    }

    private static void PassFrame()
    {
        float k = (Time.time - _start) / PassSeconds;
        if (k >= 1f) { Stop(); return; }
        float e = k * k * (3f - 2f * k), h = _playCam.orthographicSize * 2f;
        float grow = _passDown ? 1f + PassGrow * e : 1f;
        _go.transform.localScale = FxMath.V3(h * _playCam.aspect * grow, h * grow, 1f);
        // 浮く時は板を縮めず、絵の方を縮める (板の端が画面に出ない)
        float s = _passDown ? 1f : 1f + PassShrink * e;
        _passMat.mainTextureScale = FxMath.V2(s, s);
        _passMat.mainTextureOffset = FxMath.V2((1f - s) * 0.5f, (1f - s) * 0.5f);
        _passMat.color = FxMath.Rgba(1f, 1f, 1f, (1f - e) / (1f + SolidAdd));
    }

    internal static void Stop()
    {
        _playing = _pass = false;
        if (_go) UnityEngine.Object.Destroy(_go);
        _go = null;
        _playCam = null;
        FreeRt();
    }

    // 毎フレーム (Update)
    internal static void Tick()
    {
        if (!_playing)
        {
            // 使われなかった 1 枚と、カメラごと消えた (場面が替わった) 時の写し先を返す
            if (_shooting ? !_shot || Time.frameCount - _askFrame > ShotKeepFrames : _rtHeld) Release();
            return;
        }
        if (!_go || !_playCam || MeetingHud.Instance || !ShipStatus.Instance || Roles.RewindPlayback.Active) { Stop(); return; }
        if (_pass) PassFrame();
        else Frame();
    }

    private static readonly int TId = Shader.PropertyToID("_T"), RId = Shader.PropertyToID("_R"),
        AspectId = Shader.PropertyToID("_Aspect"), SeedId = Shader.PropertyToID("_Seed");

    private static void Frame()
    {
        float e = Time.time - _start, t, r = 0f;
        if (e < _melt) t = e / _melt;
        else
        {
            t = 1f;
            float d = (e - _melt - HoldSeconds) / DrainSeconds;
            if (d >= 1f) { Stop(); return; }
            if (d > 0f) r = 1f - (1f - d) * (1f - d);
        }
        _mat.SetFloat(TId, t);
        _mat.SetFloat(RId, r);
        var cam = _playCam;
        float h = cam.orthographicSize * 2f;
        _mat.SetFloat(AspectId, cam.aspect);
        _go.transform.localScale = FxMath.V3(h * cam.aspect, h, 1f);
    }

    // 画面いっぱいの板 (メインカメラの子・世界の何よりも後に描く)
    private static bool Build(Camera cam)
    {
        if (!_mat) _mat = new Material(MrpBundle.MapMeltMaterial) { name = "MrpScreenMelt", hideFlags = HideFlags.HideAndDontSave };
        _mat.mainTexture = _rt;
        if (!_quad)
        {
            _quad = new Mesh { name = "MrpScreenMeltQuad", hideFlags = HideFlags.HideAndDontSave };
            _quad.vertices = new Vector3[] { new(-0.5f, -0.5f, 0f), new(0.5f, -0.5f, 0f), new(0.5f, 0.5f, 0f), new(-0.5f, 0.5f, 0f) };
            _quad.uv = new Vector2[] { new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f) };
            _quad.colors = new Color[] { Color.white, Color.white, Color.white, Color.white };
            _quad.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            _quad.bounds = new Bounds(Vector3.zero, FxMath.V3(1f, 1f, 1f));
        }
        if (_go) UnityEngine.Object.Destroy(_go);
        _go = new GameObject("MrpScreenMelt") { layer = cam.gameObject.layer };
        _go.transform.SetParent(cam.transform, false);
        _go.transform.localPosition = FxMath.V3(0f, 0f, cam.nearClipPlane + 0.4f);
        _go.AddComponent<MeshFilter>().sharedMesh = _quad;
        var mr = _go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        // 並びは render queue より sorting layer と order が先に効く (灯りのにじみ order 150 が板の上に出た)。同じ Default の層の最後にする
        mr.sortingOrder = short.MaxValue;
        return true;
    }

    internal static string Describe() =>
        $"available={Available} shooting={Shooting} captured={Captured} playing={_playing} rt={(_rt ? $"{_rt.width}x{_rt.height}" : "-")}";
}
