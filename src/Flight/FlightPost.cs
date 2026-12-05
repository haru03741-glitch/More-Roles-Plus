using System;
using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の画面の仕上げ (光のにじみ・化物の光の筋・低い解像度で描いた時の拡大)。
// 3D のカメラの描き先を明るさの幅の広い RenderTexture にし、描き終わった後に同じカメラに積んだ CommandBuffer で
// にじみの段を作る。画面へは、3D のカメラのすぐ後の順番の空のカメラが、自分の描き終わりに全画面の板を 1 枚描いて出す
// (本編の HUD のカメラはその上に重なる)。
// Android の削られた Unity には Graphics.Blit / CommandBuffer.Blit / 一時 RT が無いので、RT は自前で持ち、
// 1 段ごとに「描き先を替える + 全画面の板を描く」で回す (どちらの口も Android に有る)。
// 使える口が無い・作れない時は何もしない (3D のカメラは今までどおり画面へ直接描く)。
internal static class FlightPost
{
    private const int Levels = 5;               // にじみの段 (半分ずつ)
    private static Camera _cam, _out;
    private static CommandBuffer _chain, _present;
    private static RenderTexture _scene, _shafts;
    private static readonly RenderTexture[] _down = new RenderTexture[Levels], _up = new RenderTexture[Levels];
    private static Material[] _mats;
    private static Material _composite, _shaftMat;
    private static Mesh _quad;
    private static int _w, _h, _levels;
    private static float _nextCheck;
    internal static bool On { get; private set; }
    internal static string Info = "";

    // 描く解像度の倍率 (1 = 画面と同じ)。スマホは 0.8 で描いて縁を立てて広げる
    internal static float Override = -1f;
    internal static float Scale => Override > 0f ? Math.Min(Override, 1f) : (OperatingSystem.IsAndroid() ? 0.8f : 1f);
    internal static bool Enabled = true; // 確かめ用 (bridge の flight post off)

    // 光の筋の元 (化物の光)。毎フレーム Arena が入れる。w = 0 なら筋を出さない
    internal static Vector4 SunWorld;

    internal static void Begin(Camera cam)
    {
        End();
        if (!Enabled || !cam || !MrpBundle.FlightMaterials[10]) return;
        _cam = cam;
        try
        {
            if (!Build()) { Plugin.Logger.LogWarning("flight post: could not create the render targets, drawing straight to the screen"); End(); return; }
            On = true;
            Shader.SetGlobalFloat(_hdrId, 1f);
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"flight post: {e}");
            End();
        }
    }

    private static bool Build()
    {
        int sw = Math.Max(Screen.width, 16), sh = Math.Max(Screen.height, 16);
        _w = sw; _h = sh;
        float k = Scale;
        int w = Math.Max((int)(sw * k), 16), h = Math.Max((int)(sh * k), 16);
        // 3D の描き先は α (化物の光より奥か手前か) も持つ形式。にじみの段は色だけ
        var sceneFmt = PickSceneFormat();
        var fmt = PickFormat(sceneFmt);
        _scene = MakeRt("MrpFlightScene", w, h, sceneFmt, GraphicsFormat.D24_UNorm_S8_UInt, OperatingSystem.IsAndroid() ? 1 : 4);
        if (!_scene) return false;
        // にじみの段: 1/2 から半分ずつ。小さい画面では段を減らす (最後の段が 8 画素を割らない)
        _levels = 0;
        int lw = w / 2, lh = h / 2;
        for (int i = 0; i < Levels && lw >= 8 && lh >= 8; i++, lw /= 2, lh /= 2)
        {
            _down[i] = MakeRt("MrpFlightDown" + i, lw, lh, fmt, GraphicsFormat.None, 1);
            _up[i] = MakeRt("MrpFlightUp" + i, lw, lh, fmt, GraphicsFormat.None, 1);
            _levels++;
        }
        if (_levels < 2) return false;
        _shafts = MakeRt("MrpFlightShafts", Math.Max(w / 4, 8), Math.Max(h / 4, 8), fmt, GraphicsFormat.None, 1);
        _quad ??= Quad();

        var src = MrpBundle.FlightMaterials[10];
        // 段ごとに材質を分け、元の絵 (_MainTex) と同じ大きさの段 (_Base) は作る時に 1 回だけ渡す
        // (CommandBuffer の大域の絵の口に頼らない)
        _mats = new Material[_levels * 2 - 1];
        int m = 0;
        Material Mat(Texture main, Texture b = null)
        {
            var x = new Material(src) { hideFlags = HideFlags.HideAndDontSave };
            x.SetTexture("_MainTex", main);
            if (b) x.SetTexture("_Base", b);
            _mats[m++] = x;
            return x;
        }
        _chain = new CommandBuffer { name = "MrpFlightBloom" };
        // 0: 取り出し (scene → down0)
        Draw(_chain, _down[0], Mat(_scene), 0);
        for (int i = 1; i < _levels; i++) Draw(_chain, _down[i], Mat(_down[i - 1]), 1);
        // 一番小さい段は up に写さず、そのまま 1 つ上の段の広げる元にする
        for (int i = _levels - 2; i >= 0; i--) Draw(_chain, _up[i], Mat(i == _levels - 2 ? _down[i + 1] : _up[i + 1], _down[i]), 2);
        _shaftMat = new Material(src) { hideFlags = HideFlags.HideAndDontSave };
        _shaftMat.SetTexture("_MainTex", _scene);
        Draw(_chain, _shafts, _shaftMat, 3);
        _composite = new Material(src) { hideFlags = HideFlags.HideAndDontSave };
        _composite.SetTexture("_MainTex", _scene);
        _composite.SetTexture("_Bloom", _up[0]);
        _composite.SetTexture("_Shafts", _shafts);
        ApplyLook();

        _cam.targetTexture = _scene;
        _cam.AddCommandBuffer(CameraEvent.AfterEverything, _chain);

        var go = new GameObject("MrpFlightPostCam") { layer = Arena.Layer };
        go.transform.SetParent(_cam.transform.parent, false);
        _out = go.AddComponent<Camera>();
        _out.cullingMask = 0;
        _out.clearFlags = CameraClearFlags.Nothing;
        _out.depth = _cam.depth + 0.5f;
        _out.useOcclusionCulling = false;
        _present = new CommandBuffer { name = "MrpFlightPresent" };
        _present.DrawMesh(_quad, Matrix4x4.identity, _composite, 0, 4);
        _out.AddCommandBuffer(CameraEvent.AfterEverything, _present);
        Info = $"{w}x{h} {sceneFmt}/{fmt} levels={_levels}";
        Plugin.Logger.LogInfo($"flight post: {Info}");
        return true;
    }

    // 3D の描き先: 明るさの幅の広い 16 ビットの小数 (α つき)。無い端末は 8 ビット (明るすぎる所の取り出しは 1 を超えない範囲で効く)
    private static GraphicsFormat PickSceneFormat()
    {
        if (SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, FormatUsage.Render)) return GraphicsFormat.R16G16B16A16_SFloat;
        return GraphicsFormat.R8G8B8A8_UNorm;
    }

    // にじみの段: 色だけの 11/11/10 ビットの小数 (読み書きの量が半分) があればそれ、無ければ描き先と同じ
    private static GraphicsFormat PickFormat(GraphicsFormat scene)
    {
        if (SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, FormatUsage.Render)) return GraphicsFormat.B10G11R11_UFloatPack32;
        return scene;
    }

    private static RenderTexture MakeRt(string name, int w, int h, GraphicsFormat fmt, GraphicsFormat depth, int msaa)
    {
        var d = new RenderTextureDescriptor(w, h, fmt, depth) { msaaSamples = msaa };
        var rt = new RenderTexture(d) { name = name, hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        if (!rt.Create()) { UnityEngine.Object.Destroy(rt); return null; }
        return rt;
    }

    private static void Draw(CommandBuffer cb, RenderTexture dst, Material mat, int pass)
    {
        cb.SetRenderTarget(Target(dst));
        cb.DrawMesh(_quad, Matrix4x4.identity, mat, 0, pass);
    }

    // RenderTargetIdentifier を中身から作る (ゲームの Unity は RenderTexture から作るコンストラクターが削られている)
    private static RenderTargetIdentifier Target(RenderTexture rt) => new()
    {
        m_Type = BuiltinRenderTextureType.RenderTexture,
        m_NameID = -1,
        m_InstanceID = rt.GetInstanceID(),
        m_BufferPointer = IntPtr.Zero,
        m_MipLevel = 0,
        m_CubeFace = CubemapFace.Unknown,
        m_DepthSlice = 0,
    };

    private static Mesh Quad()
    {
        var q = new Mesh { name = "MrpFlightPostQuad", hideFlags = HideFlags.HideAndDontSave };
        q.vertices = new Vector3[] { new(0f, 0f, 0f), new(1f, 0f, 0f), new(1f, 1f, 0f), new(0f, 1f, 0f) };
        q.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        q.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
        return q;
    }

    // 見た目の値 (入る時と確かめ用の上書きの時だけ)
    internal static float Threshold = 1f, Knee = 0.5f, Bloom = 0.55f, Exposure = 1f, ShaftK = 1.2f, Sharpen = 0.6f;

    internal static void ApplyLook()
    {
        if (!_composite) return;
        float sharp = Scale < 0.99f ? Sharpen : 0f;
        foreach (var m in _mats) m.SetVector("_Post", new Vector4(Threshold, Knee, Bloom, Exposure));
        _composite.SetVector("_Post", new Vector4(Threshold, Knee, Bloom / _levels, Exposure));
        _sharp = sharp;
        _composite.SetVector(_sunColId, SunColor);
        _aspect = (float)_w / _h;
    }

    private static float _sharp, _aspect;
    // 光る物を 1 より明るく書くか (明るさの幅の広い描き先の時だけ。画面へ直接描く時は 1 で切れるので書かない)
    private static readonly int _hdrId = Shader.PropertyToID("_MrpFltHdr");
    private static readonly int _post2Id = Shader.PropertyToID("_Post2"), _post3Id = Shader.PropertyToID("_Post3"), _sunColId = Shader.PropertyToID("_SunCol");

    // 毎フレーム (3D のカメラを動かした後)。化物の光の画面の位置を、カメラの位置・向き・画角から自前で投影する
    // (Unity の行列の読みを避ける)。cq はカメラの向き (四元数の成分)
    internal static void Tick(float cx, float cy, float cz, float qx, float qy, float qz, float qw, float fov)
    {
        if (!On) return;
        if (Time.time >= _nextCheck)
        {
            _nextCheck = Time.time + 1f;
            if (Screen.width != _w || Screen.height != _h) { var cam = _cam; Begin(cam); if (!On) return; }
        }
        float sx = 0.5f, sy = 0.5f, k = 0f, rad = 0.3f;
        if (SunWorld.w > 0f)
        {
            float dx = SunWorld.x - cx, dy = SunWorld.y - cy, dz = SunWorld.z - cz;
            // カメラの向きの逆で回す (共役の四元数)
            Rot(-qx, -qy, -qz, qw, ref dx, ref dy, ref dz);
            if (dz > 1f)
            {
                float t = (float)Math.Tan(fov * 0.5 * Math.PI / 180.0);
                sx = 0.5f + dx / (dz * t * _aspect) * 0.5f;
                sy = 0.5f + dy / (dz * t) * 0.5f;
                // 画面の外へ出ても少しの間は筋が残る (光の円が画面にかかっている間)
                float ex = Math.Max(Math.Abs(sx - 0.5f) - 0.5f, Math.Abs(sy - 0.5f) - 0.5f);
                k = SunWorld.w * Math.Clamp(1f - ex / 0.35f, 0f, 1f);
                // 筋を集める円 = 化物の大きさの円 (画面の高さに対する割合)。遠いほど小さい
                rad = Math.Clamp(ShaftRadius * BossScale / (dz * t), 0.08f, 0.9f);
            }
        }
        _shaftMat.SetVector(_post2Id, new Vector4(sx, sy, k, 0f));
        _shaftMat.SetVector(_post3Id, new Vector4(ShaftLen, rad, _aspect, 0.93f));
        _composite.SetVector(_post2Id, new Vector4(sx, sy, k * ShaftK, _sharp));
    }

    internal static Vector4 SunColor = new(1f, 0.9f, 0.92f, 1f);
    internal static float ShaftRadius = 700f, ShaftLen = 0.6f, BossScale = 1f; // 筋を集める化物の大きさ (世界の単位・描く倍率を掛ける前)・集める長さ

    private static void Rot(float x, float y, float z, float w, ref float vx, ref float vy, ref float vz)
    {
        // v' = v + 2w(q×v) + 2 q×(q×v)
        float tx = 2f * (y * vz - z * vy), ty = 2f * (z * vx - x * vz), tz = 2f * (x * vy - y * vx);
        float ox = vx + w * tx + (y * tz - z * ty);
        float oy = vy + w * ty + (z * tx - x * tz);
        float oz = vz + w * tz + (x * ty - y * tx);
        vx = ox; vy = oy; vz = oz;
    }

    internal static void End()
    {
        On = false;
        Shader.SetGlobalFloat(_hdrId, 0f);
        if (_cam)
        {
            if (_chain != null) _cam.RemoveCommandBuffer(CameraEvent.AfterEverything, _chain);
            _cam.targetTexture = null;
        }
        // 合成のカメラは Destroy だとこのフレームの描画には残るので、先に止めて CommandBuffer を外してから RT を放す
        if (_out)
        {
            _out.enabled = false;
            if (_present != null) _out.RemoveCommandBuffer(CameraEvent.AfterEverything, _present);
            UnityEngine.Object.Destroy(_out.gameObject);
        }
        _out = null;
        _chain?.Release(); _chain = null;
        _present?.Release(); _present = null;
        if (_scene) { _scene.Release(); UnityEngine.Object.Destroy(_scene); }
        _scene = null;
        if (_shafts) { _shafts.Release(); UnityEngine.Object.Destroy(_shafts); }
        _shafts = null;
        for (int i = 0; i < Levels; i++)
        {
            if (_down[i]) { _down[i].Release(); UnityEngine.Object.Destroy(_down[i]); }
            if (_up[i]) { _up[i].Release(); UnityEngine.Object.Destroy(_up[i]); }
            _down[i] = _up[i] = null;
        }
        if (_mats != null) foreach (var m in _mats) if (m) UnityEngine.Object.Destroy(m);
        _mats = null;
        if (_composite) UnityEngine.Object.Destroy(_composite);
        if (_shaftMat) UnityEngine.Object.Destroy(_shaftMat);
        _composite = _shaftMat = null;
        _cam = null;
    }
}
