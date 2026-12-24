using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 自分のカメラを、自分から見せたい所へゆっくり寄せる (役職から切り離した部品・自分の画面だけの見た目)。
// 本編のカメラは人を追い続けるので、追う所のずれ (Offset) と映る広さだけを動かす。使い手は終わりに必ず Stop を呼ぶ。
// 本編の端に寄せた字とボタンは世界のカメラの広さで置き直されて真ん中へずれるので、寄せている間はその置き直しを止める。
// 視界の影の板 (ShadowQuad) はカメラの子で元の広さに合わせた大きさなので、引いた分だけ一緒に拡げる (拡げないと画面の中に板の四角い縁が出る)。
// 影のカメラの写す広さも合わせる (ShadowView.Widen)
internal static class CameraLean
{
    private static FollowerCamera _follow;
    private static Camera _cam;
    private static Vector2 _baseOffset;
    private static float _baseSize, _setSize, _x, _y, _size, _from, _len;
    private static float _x0, _y0, _size0, _k0;      // 狙いを替えた時に居た所 (そこから滑らかに移る)
    private static bool _on;
    internal static bool On => _on;
    private static readonly List<AspectPosition> Pinned = new();
    private static int _shipGen;
    private static Transform _shadow;
    private static Vector3 _shadowBase;

    // (x, y) を画面の真ん中へ。zoom = 終わりに映る広さ (1 = そのまま・小さいほど寄る)
    internal static void Begin(float x, float y, float zoom, float seconds)
    {
        Stop();
        var hud = Vanilla.Hud;
        _follow = hud ? hud.PlayerCam : null;
        if (!_follow) return;
        _cam = _follow.GetComponent<Camera>();
        _baseOffset = _follow.Offset;
        _baseSize = _setSize = _cam ? _cam.orthographicSize : 0f;
        _size = Zoom.Zoomed ? 1f : zoom; // 広く見ている人の広さには触らない
        _x = x; _y = y;
        _from = Time.time;
        _len = FxMath.Max(0.01f, seconds);
        _shipGen = Terrain.GameClock.ShipGen;
        _x0 = _y0 = _k0 = 0f;
        _size0 = 1f;
        _on = true;
        if (_size == 1f) return;
        _shadow = hud.ShadowQuad ? hud.ShadowQuad.transform : null;
        if (_shadow) _shadowBase = _shadow.localScale;
        foreach (var a in Object.FindObjectsOfType<AspectPosition>())
        {
            if (!a || !a.enabled) continue;
            a.enabled = false;
            Pinned.Add(a);
        }
    }

    // 寄せている途中で狙いを替える。zoom は元の広さに対する比 (1 より大きければ引く)
    internal static void Aim(float x, float y, float zoom, float seconds)
    {
        if (!_on) return;
        float k = Ease();
        _x0 = _x0 * (1f - k) + _x * k;
        _y0 = _y0 * (1f - k) + _y * k;
        _size0 += (_size - _size0) * k;
        _k0 += (1f - _k0) * k;
        if (_size != 1f) _size = zoom; // 広さに触らない人はそのまま
        _x = x; _y = y;
        _from = Time.time;
        _len = FxMath.Max(0.01f, seconds);
    }

    private static float Ease()
    {
        float k = FxMath.Clamp01((Time.time - _from) / _len);
        return k * k * (3f - 2f * k);
    }

    internal static void Stop()
    {
        if (!_on) return;
        _on = false;
        if (_follow) _follow.Offset = _baseOffset;
        // 寄せた後に他の物が広さを書き換えていたら、そちらを残す
        if (_cam && FxMath.Abs(_cam.orthographicSize - _setSize) < 0.001f) _cam.orthographicSize = _baseSize;
        if (_shadow) _shadow.localScale = _shadowBase;
        Terrain.ShadowView.Widen(Terrain.ShadowView.ByLean, 1f);
        _shadow = null;
        _follow = null;
        _cam = null;
        // 広さを戻してから置き直しを再開する
        foreach (var a in Pinned) if (a) a.enabled = true;
        Pinned.Clear();
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (!_on) return;
        var lp = PlayerControl.LocalPlayer;
        if (!_follow || !lp || MeetingHud.Instance || _shipGen != Terrain.GameClock.ShipGen || (_size != 1f && Zoom.Zoomed)) { Stop(); return; }
        float k = Ease();
        var p = lp.transform.position;
        // x0・y0 は「狙い × 効き」で持つ: 効きの残り (k0) の分だけ自分の位置を引く
        float hold = _k0 + (1f - _k0) * k;
        _follow.Offset = FxMath.V2(_baseOffset.x + _x0 * (1f - k) + _x * k - p.x * hold, _baseOffset.y + _y0 * (1f - k) + _y * k - p.y * hold);
        if (_cam && _size != 1f)
        {
            float mul = _size0 + (_size - _size0) * k;
            _setSize = _baseSize * mul;
            _cam.orthographicSize = _setSize;
            if (_shadow)
            {
                _shadow.localScale = FxMath.V3(_shadowBase.x * mul, _shadowBase.y * mul, _shadowBase.z);
                Terrain.ShadowView.Widen(Terrain.ShadowView.ByLean, mul);
            }
        }
    }
}
