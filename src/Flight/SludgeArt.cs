using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 席の窓にかかったヘドロ (立体で描いた 26 段・Resources/Icons/abyss_blight_window.png)。席の人の 3D の画面いっぱいに重ねる。
// ぶつかって広がる (0.3 秒) → 垂れる (6 秒) → そのまま残る。拭かれると進みに合わせて左から消え、拭き跡が薄れて消える。
// 拭かれずに長く残った時は、垂れた後にゆっくり薄れる (FadeFrom から)。
internal static class SludgeArt
{
    private const string Sheet = "abyss_blight_window";
    private const int Cols = 6, Rows = 5, Count = 26;
    private const int Splat0 = 0, NSplat = 6, Drip0 = 6, NDrip = 10, Wipe0 = 16, NWipe = 10;
    private const float SplatSec = 0.35f, DripSec = 6f, GoneSec = 0.8f;
    private const float WipeFollow = 6f; // 届いた拭く進みへ毎秒どれだけ寄せるか (届くのは 0.2 秒ごとなので、間を滑らかにつなぐ)

    private static Sprite[] _frames;
    private static GameObject _go;
    private static SpriteRenderer _a, _b;
    private static float _from;
    private static float _wipe;        // 拭いた進み 0..1 (ホストが配る)
    private static float _wipeShown;   // 見せている拭いた進み (_wipe へ滑らかに寄せる)
    private static float _fade = 1f;   // 薄れ (時間切れ・拭き終わり)
    private static bool _on, _gone;
    private static float _goneFrom;
    private static int _shownA = -1, _shownB = -1;

    internal static bool On => _on;

    internal static void Splat()
    {
        _on = true;
        _gone = false;
        _from = Time.time;
        _wipe = _wipeShown = 0f;
        _fade = 1f;
    }

    internal static void SetWipe(float k) => _wipe = FxMath.Clamp01(k);
    internal static void SetFade(float k) => _fade = FxMath.Clamp01(k);

    // 拭き終わった・時間切れ・戦いの終わり: 残りを薄れさせて消す
    internal static void Gone()
    {
        if (!_on || _gone) return;
        _gone = true;
        _goneFrom = Time.time;
    }

    internal static void Clear()
    {
        _on = _gone = false;
        if (_go) Object.Destroy(_go);
        _go = null;
        _a = _b = null;
        _shownA = _shownB = -1;
    }

    private static bool Ensure()
    {
        if (_go) return true;
        var hud = Vanilla.Hud;
        if (!hud) return false;
        if (_frames == null)
        {
            var sheet = ButtonIcons.Load(Sheet, 100f, FxMath.V2(0.5f, 0.5f));
            if (!sheet) return false;
            var tex = sheet.texture;
            int w = tex.width / Cols, h = tex.height / Rows;
            _frames = new Sprite[Count];
            for (int i = 0; i < Count; i++)
            {
                int cx = i % Cols, cy = Rows - 1 - i / Cols;
                _frames[i] = Sprite.Create(tex, new Rect(cx * w, cy * h, w, h), FxMath.V2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
                _frames[i].hideFlags = HideFlags.HideAndDontSave;
            }
        }
        _go = FxRoot.NewHud("MrpWindowSludge");
        if (!_go) return false;
        // HUD のボタンや字より奥・3D の景色より手前。画面いっぱいに広げる
        _go.transform.localPosition = FxMath.V3(0f, 0f, 1f);
        float hgt = hud.UICamera ? hud.UICamera.orthographicSize * 2f : 6f, aspect = hud.UICamera ? hud.UICamera.aspect : 1.78f;
        var size = _frames[0].bounds.size;
        float k = System.Math.Max(hgt * aspect / size.x, hgt / size.y);
        _go.transform.localScale = FxMath.V3(k, k, 1f);
        _a = Layer("a", 0f);
        _b = Layer("b", -0.01f);
        return true;
    }

    private static SpriteRenderer Layer(string name, float z)
    {
        var go = new GameObject(name) { layer = _go.layer };
        go.transform.SetParent(_go.transform, false);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sortingOrder = -50;
        return sr;
    }

    // 毎フレーム (Battle.Tick の頭から)。見せるのは席の人が 3D にいる間だけ
    internal static void Tick()
    {
        if (!_on) return;
        bool show = Battle.LocalSeated && Arena.Active;
        if (!show)
        {
            if (_go && _go.activeSelf) _go.SetActive(false);
            if (_gone && Time.time - _goneFrom > GoneSec) Clear();
            return;
        }
        if (!Ensure()) return;
        if (!_go.activeSelf) _go.SetActive(true);
        float t = Time.time - _from;
        _wipeShown += (_wipe - _wipeShown) * FxMath.Min(1f, Time.deltaTime * WipeFollow);
        int a, b;
        float mix;
        if (_wipeShown > 0.002f)
            // 拭いた進みで拭き取りの段を重ねる (0 = 垂れきった姿 → 1 = 拭き跡だけ)
            Pick(_wipeShown, Wipe0, NWipe, Drip0 + NDrip - 1, out a, out b, out mix);
        else if (t < SplatSec)
        {
            // ぶつかった直後ほど速く広がる
            float u = t / SplatSec;
            Pick(1f - (1f - u) * (1f - u), Splat0, NSplat, -1, out a, out b, out mix);
        }
        else
            Pick(FxMath.Clamp01((t - SplatSec) / DripSec), Drip0, NDrip, Splat0 + NSplat - 1, out a, out b, out mix);
        if (a != _shownA) { _shownA = a; _a.sprite = _frames[a]; }
        if (b != _shownB) { _shownB = b; _b.sprite = _frames[b]; }
        float alpha = _fade * (_gone ? 1f - FxMath.Clamp01((Time.time - _goneFrom) / GoneSec) : 1f);
        _a.color = FxMath.Rgba(1f, 1f, 1f, alpha);
        _b.color = FxMath.Rgba(1f, 1f, 1f, alpha * mix);
        if (_gone && Time.time - _goneFrom > GoneSec) Clear();
    }

    // 進み k (0..1) を、n 段 (first から) の間の 2 枚と重ね具合へ。before = 最初の段の前の絵 (-1 なら最初の段)
    private static void Pick(float k, int first, int n, int before, out int a, out int b, out float mix)
    {
        float f = FxMath.Clamp01(k) * n;
        int i = FxMath.Min((int)f, n);
        if (i >= n) { a = b = first + n - 1; mix = 1f; return; }
        a = i == 0 ? (before >= 0 ? before : first) : first + i - 1;
        b = first + i;
        mix = f - i;
    }

    internal static string Stat() => $"sludge(on={_on} gone={_gone} wipe={_wipe:0.00} fade={_fade:0.00} frames={_shownA}/{_shownB})";
}
