using System;
using BepInEx.Configuration;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の戦いの見え方の好み (自分の端末だけ)。速く飛ぶ画面は目の動きの情報と体の感覚 (加速が無い) が食い違って酔いやすいので、
// 画面の動きを減らす値と、画面そのものは動いていないと示す固定の枠線・中央の印を選べるようにする。
// 値は入る時と変えた時に調整の値 (FlightParams) の既定の上へ重ねる (表の既定は書き換えない)
internal static class FlightView
{
    internal static ConfigEntry<int> Fov, SpeedFx, Frame;
    internal static ConfigEntry<bool> Tilt, Shake, Center;

    private static readonly float[] FovAdd = { -6f, 0f, 8f };       // 狭め・普通・広め
    private static readonly float[] SpeedFxK = { 0f, 0.5f, 1f };    // OFF・弱・強 (加速の画角の広がりと流れる霧の濃さ)

    // まとめて選ぶ組: なし・弱め・強め (視界・傾き・揺れ・加速の演出・枠線・中央の印)
    private static readonly (int fov, bool tilt, bool shake, int fx, int frame, bool center)[] Presets =
    {
        (1, true, true, 2, 0, false),
        (2, false, true, 1, 1, true),
        (2, false, false, 0, 3, true),
    };

    internal static void Bind(ConfigFile cfg)
    {
        Fov = cfg.Bind("Client", "FlightFov", 1, "3D の戦いの視界の広さ (0 狭め / 1 普通 / 2 広め)");
        Tilt = cfg.Bind("Client", "FlightTilt", true, "3D の戦いでカメラが船の横転に合わせて少し傾く");
        Shake = cfg.Bind("Client", "FlightShake", true, "3D の戦いでカメラが揺れる");
        SpeedFx = cfg.Bind("Client", "FlightSpeedFx", 2, "3D の戦いの加速の演出 (0 OFF / 1 弱 / 2 強)");
        Frame = cfg.Bind("Client", "FlightFrame", 0, "3D の戦いの画面の枠線 (0 なし / 1 外枠 / 2 外枠と中央線 / 3 全部)");
        Center = cfg.Bind("Client", "FlightCenter", false, "3D の戦いで画面の中央に印を出す");
    }

    internal static float FxK => SpeedFxK[Math.Clamp(SpeedFx?.Value ?? 2, 0, 2)];

    // 調整の値へ重ねる (場面に入る時・設定を変えた時)
    internal static void Apply()
    {
        if (Fov == null) return;
        Set("fov", Def("fov") + FovAdd[Math.Clamp(Fov.Value, 0, 2)]);
        Set("fovBoost", Def("fovBoost") * FxK);
        // 傾く設定でも地平線はほぼ水平のまま (船の傾きの 2 割だけ付いていく)。船は左右の回転を自分で戻せないので、
        // 船の天地にそのまま付けると、曲がるたびに傾いた地平線が残って向きが分からなくなる。船そのものは画面の中で傾いて見える
        Set("camTilt", Tilt.Value ? 0.2f : 0f);
        Set("shakeK", Shake.Value ? 1f : 0f);
        Set("mist", FlightParams.Get("groundY") > -1e5f ? FxK * FlightQuality.FxScale : 0f); // 霧は街の場面だけ (スマホは粒と同じく薄く)
    }

    private static float Def(string name)
    {
        foreach (var (n, v) in FlightParams.Table)
            if (n == name) return v;
        return 0f;
    }

    private static void Set(string name, float v)
    {
        int i = FlightParams.Find(name);
        if (i >= 0) FlightParams.Values[i] = v;
    }

    // 設定を変えた時: 戦いの最中なら今すぐ効かせる
    internal static void Changed()
    {
        Apply();
        Arena.PushParams();
        Arena.RefreshGuide();
    }

    internal static int PresetIndex()
    {
        if (Fov == null) return 0;
        for (int i = 0; i < Presets.Length; i++)
        {
            var p = Presets[i];
            if (p.fov == Fov.Value && p.tilt == Tilt.Value && p.shake == Shake.Value && p.fx == SpeedFx.Value && p.frame == Frame.Value && p.center == Center.Value) return i;
        }
        return -1;
    }

    internal static void NextPreset()
    {
        int i = (PresetIndex() + 1) % Presets.Length;
        var p = Presets[i];
        Fov.Value = p.fov; Tilt.Value = p.tilt; Shake.Value = p.shake; SpeedFx.Value = p.fx; Frame.Value = p.frame; Center.Value = p.center;
        Changed();
    }

    internal static string PresetLabel()
    {
        int i = PresetIndex();
        return new Text(i switch { 0 => "FlightView.PresetNone", 1 => "FlightView.PresetWeak", 2 => "FlightView.PresetStrong", _ => "FlightView.PresetCustom" }).ToString();
    }

    internal static void NextFov() { Fov.Value = (Fov.Value + 1) % 3; Changed(); }
    internal static string FovLabel() => new Text(Fov.Value switch { 0 => "FlightView.FovNarrow", 2 => "FlightView.FovWide", _ => "FlightView.FovNormal" }).ToString();
    internal static void NextSpeedFx() { SpeedFx.Value = (SpeedFx.Value + 2) % 3; Changed(); } // 強 → 弱 → OFF
    internal static string SpeedFxLabel() => new Text(SpeedFx.Value switch { 0 => "FlightView.Off", 1 => "FlightView.Weak", _ => "FlightView.Strong" }).ToString();
    internal static void NextFrame() { Frame.Value = (Frame.Value + 1) % 4; Changed(); }
    internal static string FrameLabel() => new Text(Frame.Value switch { 1 => "FlightView.FrameOuter", 2 => "FlightView.FrameCross", 3 => "FlightView.FrameAll", _ => "FlightView.FrameNone" }).ToString();

    // ---- 画面に固定の枠線と中央の印 (カメラの子・縦の半分を 1 とした座標で組み、画角が変わったら倍率だけ直す) ----
    private const float GuideDist = 0.6f; // カメラの手前 (近くの切り 0.5 のすぐ先・壁に押し込まれても隠れない)
    private static Transform _guide;
    private static bool _hasGuide;              // 枠線を出しているか (無い時は Unity の生存確認もしない)
    private static float _guideFov, _guideAspect; // 最後に合わせた画角と縦横比
    private static Sprite _white;

    // 作り直す (場面に入った時・設定を変えた時)。cam = 3D のカメラ
    internal static void BuildGuide(Camera cam, int layer, float fov)
    {
        DestroyGuide();
        if (!cam || Fov == null) return;
        int frame = Math.Clamp(Frame.Value, 0, 3);
        if (frame == 0 && !Center.Value) return;
        var root = new GameObject("MrpFlightGuide") { layer = layer };
        root.transform.SetParent(cam.transform, false);
        root.transform.localPosition = new Vector3(0f, 0f, GuideDist);
        _guide = root.transform;
        float a = _guideAspect = cam.aspect;
        _hasGuide = true;
        _guideFov = -1f;
        const float t = 0.0048f; // 線の太さ (縦の半分 = 1・1080 の画面で約 2.6 画素)
        var line = new Color(1f, 1f, 1f, 0.32f);
        if (frame >= 1) Box(a * 0.94f, 0.92f, t, line);
        if (frame >= 3) Box(a * 0.45f, 0.42f, t, new Color(1f, 1f, 1f, 0.22f));
        if (frame >= 2)
        {
            var thin = new Color(1f, 1f, 1f, 0.2f);
            Bar(0f, 0f, a * 0.94f * 2f, t, thin);
            Bar(0f, 0f, t, 0.92f * 2f, thin);
        }
        if (Center.Value)
        {
            var mark = new Color(1f, 1f, 1f, 0.55f);
            Bar(0f, 0f, 0.07f, t * 1.6f, mark);
            Bar(0f, 0f, t * 1.6f, 0.07f, mark);
        }
        SetFov(fov);
    }

    // 画角が変わった時: 縦の半分の高さ = 距離 × tan(画角/2) に倍率を合わせる (画面の上で同じ位置に留まる)
    internal static void SetFov(float fov)
    {
        if (!_hasGuide || Math.Abs(fov - _guideFov) < 0.05f) return;
        if (!_guide) { _hasGuide = false; return; }
        _guideFov = fov;
        float k = GuideDist * (float)Math.Tan(fov * 0.5 * Math.PI / 180.0);
        _guide.localScale = new Vector3(k, k, 1f);
    }

    // 画面の縦横比が変わった時 (窓の大きさを変えた) は横の位置が合わなくなるので作り直す。数秒に 1 回だけ呼ぶ
    internal static void CheckAspect(Camera cam, int layer, float fov)
    {
        if (!_hasGuide || !cam) return;
        if (Math.Abs(cam.aspect - _guideAspect) > 0.01f) BuildGuide(cam, layer, fov);
    }

    internal static void DestroyGuide()
    {
        if (_guide) UnityEngine.Object.Destroy(_guide.gameObject);
        _guide = null;
        _hasGuide = false;
    }

    private static void Box(float hw, float hh, float t, Color c)
    {
        Bar(0f, hh, hw * 2f + t, t, c);
        Bar(0f, -hh, hw * 2f + t, t, c);
        Bar(-hw, 0f, t, hh * 2f - t, c);
        Bar(hw, 0f, t, hh * 2f - t, c);
    }

    private static void Bar(float x, float y, float w, float h, Color c)
    {
        if (!_white)
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[16];
            for (int i = 0; i < 16; i++) px[i] = new Color32(255, 255, 255, 255);
            tex.SetPixels32(px);
            tex.Apply(false, true);
            tex.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            _white = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f, 0, SpriteMeshType.FullRect);
            _white.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        }
        var go = new GameObject("Line") { layer = _guide.gameObject.layer };
        go.transform.SetParent(_guide, false);
        go.transform.localPosition = new Vector3(x, y, 0f);
        go.transform.localScale = new Vector3(w, h, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = _white;
        sr.color = c;
        sr.sortingOrder = 200;
    }
}
