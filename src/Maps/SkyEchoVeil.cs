using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 時のこだまの間の画面 (MRP/EchoVeil)。鐘と一緒に波紋が 1 つ広がり、外側から色が抜けて景色が二重にずれる。終わりは波紋が真ん中へ戻る。
// どれが本物かの手がかりにならないよう、画面全体に同じだけ掛ける。メインカメラの絵だけに掛かり、HUD と監視カメラには掛からない
internal static class SkyEchoVeil
{
    private const float InSec = 1.6f, OutSec = 1.4f, WaveSec = 1.7f, WaveSpeed = 1.5f, WaveWide = 0.24f, Bell2 = 2.5f;
    private const float WaveBig = 0.11f, WaveSmall = 0.045f, WaveBack = 0.075f, Reach = 2.5f;

    private static GameObject _go;
    private static Camera _cam;
    private static Material _mat;
    private static Mesh _quad;
    private static bool _on;
    private static float _t, _length, _w, _h;
    private static int _onId, _driftId, _aId, _bId, _aspectId;
    internal static int Shown; // 計器

    // length = こだまが消え終わるまでの秒
    internal static void Begin(float length)
    {
        Stop();
        var cam = Camera.main;
        var hud = Vanilla.Hud;
        var src = MrpBundle.EchoVeilMaterial;
        if (!src || !cam || !hud || !hud.ShadowQuad) return;
        _cam = cam;
        _go = FxRoot.NewOnCamera("MrpEchoVeil", cam, hud.ShadowQuad.gameObject.layer); // 視界の影の板と同じ層は、ほかのカメラに写らない
        _go.transform.localPosition = FxMath.V3(0f, 0f, cam.nearClipPlane + 0.3f);
        _mat = new Material(src) { name = "MrpEchoVeil" };
        _quad = new Mesh { name = "MrpEchoVeil" };
        _quad.vertices = new Vector3[] { new(-0.5f, -0.5f, 0f), new(0.5f, -0.5f, 0f), new(0.5f, 0.5f, 0f), new(-0.5f, 0.5f, 0f) };
        _quad.uv = new Vector2[] { new(0f, 0f), new(1f, 0f), new(1f, 1f), new(0f, 1f) };
        _quad.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        _go.AddComponent<MeshFilter>().sharedMesh = _quad;
        _go.AddComponent<MeshRenderer>().sharedMaterial = _mat;
        _onId = Shader.PropertyToID("_On");
        _driftId = Shader.PropertyToID("_Drift");
        _aId = Shader.PropertyToID("_WaveA");
        _bId = Shader.PropertyToID("_WaveB");
        _aspectId = Shader.PropertyToID("_Aspect");
        _t = _w = _h = 0f;
        _length = length;
        _on = true;
        Shown++;
        Show();
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (!_on) return;
        _t += Time.deltaTime;
        if (!_go || !_cam || _t >= _length) { Stop(); return; }
        Show();
    }

    private static void Show()
    {
        float h = _cam.orthographicSize * 2f, w = h * _cam.aspect;
        if (h != _h || w != _w) // 引いて見ている間も画面いっぱいに
        {
            _h = h;
            _w = w;
            _go.transform.localScale = FxMath.V3(w * 1.02f, h * 1.02f, 1f);
            _mat.SetFloat(_aspectId, w / h);
        }
        float left = _length - _t;
        _mat.SetFloat(_onId, Smooth(_t / InSec) * Smooth(left / OutSec));
        _mat.SetVector(_driftId, new Vector4(FxMath.Cos(_t * 0.55f), 0.7f * FxMath.Sin(_t * 0.38f + 0.4f), 0f, 0f));
        // 前の波が消えてから次の波が始まるので、2 つの欄を順に使い回せる
        _mat.SetVector(_aId, left < OutSec ? Back(left / OutSec) : Out(_t, WaveBig));
        _mat.SetVector(_bId, Out(_t - Bell2, WaveSmall));
    }

    private static Vector4 Out(float t, float big)
    {
        float u = t / WaveSec;
        return u <= 0f || u >= 1f ? new Vector4(0f, 1f, 0f, 0f) : new Vector4(t * WaveSpeed, WaveWide * (1f + u), big * (1f - u) * (1f - u), 0f);
    }

    // 終わり: 外から真ん中へ戻る (u = 残り 1〜0)
    private static Vector4 Back(float u) => new(Reach * u, WaveWide * 1.4f, -WaveBack * 4f * u * (1f - u), 0f);

    private static float Smooth(float u)
    {
        u = FxMath.Clamp01(u);
        return u * u * (3f - 2f * u);
    }

    internal static void Stop()
    {
        if (!_on) return;
        _on = false;
        if (_go) Object.Destroy(_go);
        if (_mat) Object.Destroy(_mat);
        if (_quad) Object.Destroy(_quad);
        _go = null;
        _mat = null;
        _quad = null;
        _cam = null;
    }

    internal static string Describe() => $"veil={(_on ? 1 : 0)} shown={Shown} vt={_t:0.0}";
}
