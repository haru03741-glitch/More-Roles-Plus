using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 階段などで別の階へ移る所を、立っている所だけで決まる暗さでつなぐ (時間で進まないので、途中で引き返せば同じ道を戻る)。
// カメラは寄せない: 警報の赤い幕などの HUD は世界のカメラの広さで大きさを決めるので、寄せると画面の端に縁が出る。
// 世界の絵の手前に黒を重ね、一番濃い所で階を替える。HUD は別のカメラなので暗くならない
internal static class DepthFade
{
    private const float Dark = 0.96f; // 一番濃い時の黒
    private static GameObject _go;
    private static SpriteRenderer _sr;
    private static Camera _cam;
    private static float _fit;
    private static Sprite _art;
    internal static float Shown { get; private set; }

    // k = 0 (いつもの画面) 〜 1 (階の境目)
    internal static void Set(float k)
    {
        if (k <= 0f)
        {
            if (Shown == 0f) return;
            Shown = 0f;
            if (_go) Object.Destroy(_go);
            _go = null;
            return;
        }
        bool made = !_go;
        if (made && !Make()) return;
        Fit();
        if (k == Shown && !made) return;
        Shown = k;
        _sr.color = FxMath.Rgba(0f, 0f, 0f, Dark * k);
    }

    private static bool Make()
    {
        var cam = Camera.main;
        if (!cam) return false;
        if (!_art) _art = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpDepthFade");
        _go = FxRoot.NewOnCamera("MrpDepthFade", cam);
        _go.transform.localPosition = FxMath.V3(0f, 0f, cam.nearClipPlane + 0.45f);
        _sr = _go.AddComponent<SpriteRenderer>();
        _sr.sprite = _art;
        _sr.sortingOrder = 30000;
        _cam = cam;
        _fit = 0f;
        return true;
    }

    // 幽霊が引いて見ている時も画面の端まで覆う
    private static void Fit()
    {
        float size = _cam ? _cam.orthographicSize : 0f;
        if (size <= _fit) return;
        _fit = size * 1.2f;
        float h = _fit * 2.1f, u = _art.bounds.size.x;
        _go.transform.localScale = FxMath.V3(h * _cam.aspect / u, h / u, 1f);
    }
}
