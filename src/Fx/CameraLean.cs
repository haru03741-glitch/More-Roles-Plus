using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 自分のカメラを、自分から見せたい所へゆっくり寄せる (役職から切り離した部品・自分の画面だけの見た目)。
// 本編のカメラは人を追い続けるので、追う所のずれ (Offset) と映る広さだけを動かす。使い手は終わりに必ず Stop を呼ぶ。
// 本編の端に寄せた字とボタンは世界のカメラの広さで置き直されて真ん中へずれるので、寄せている間はその置き直しを止める
internal static class CameraLean
{
    private static FollowerCamera _follow;
    private static Camera _cam;
    private static Vector2 _baseOffset;
    private static float _baseSize, _setSize, _x, _y, _size, _from, _len;
    private static bool _on;
    private static readonly List<AspectPosition> Pinned = new();
    private static int _shipGen;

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
        _on = true;
        if (_size == 1f) return;
        foreach (var a in Object.FindObjectsOfType<AspectPosition>())
        {
            if (!a || !a.enabled) continue;
            a.enabled = false;
            Pinned.Add(a);
        }
    }

    internal static void Stop()
    {
        if (!_on) return;
        _on = false;
        if (_follow) _follow.Offset = _baseOffset;
        // 寄せた後に他の物が広さを書き換えていたら、そちらを残す
        if (_cam && FxMath.Abs(_cam.orthographicSize - _setSize) < 0.001f) _cam.orthographicSize = _baseSize;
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
        float k = FxMath.Clamp01((Time.time - _from) / _len);
        k = k * k * (3f - 2f * k);
        var p = lp.transform.position;
        _follow.Offset = FxMath.V2(_baseOffset.x + (_x - p.x) * k, _baseOffset.y + (_y - p.y) * k);
        if (_cam && _size != 1f)
        {
            _setSize = _baseSize * (1f + (_size - 1f) * k);
            _cam.orthographicSize = _setSize;
        }
    }
}
