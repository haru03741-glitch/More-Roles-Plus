using System;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 窓の中の物を 1 本の指 (PC は左ボタン) で押す・引く時の読み方。
// スマホで Input.mousePosition を読むと、指が 2 本ある時は 2 本の真ん中になり、2 本目を押しても GetMouseButtonDown(0) は立たず、
// 代わりに右クリック (ボタン 1) が立つ。歩いてきた左の親指をスティックに置いたまま窓を触るとこれに当たるので、指を番号で追う。
// 窓を開いている間は毎フレーム Read を呼ぶ。開く前から置いてある指は、置き直すまで数えない
internal static class OneFinger
{
    private static readonly bool Touch = OperatingSystem.IsAndroid();
    private static int _frame = -10, _finger = -1, _next = -1;

    internal static bool Held { get; private set; }
    internal static bool Down { get; private set; }
    internal static bool Up { get; private set; }
    internal static Vector2 Pos { get; private set; } // 画面の座標

    // busy = 今の指で何かを掴んでいる・押し続けている (別の指が触れても移らない)。
    // そうでなければ、後から触れた指へ移る。移る時は、離した 1 フレームをはさんでから押した扱いにする
    internal static void Read(bool busy = false)
    {
        int f = Time.frameCount;
        if (f == _frame) return;
        bool fresh = f != _frame + 1;
        _frame = f;
        if (!Touch)
        {
            Held = Input.GetMouseButton(0);
            Down = Input.GetMouseButtonDown(0);
            Up = Input.GetMouseButtonUp(0);
            Vector3 m = Input.mousePosition;
            Pos = new Vector2(m.x, m.y);
            return;
        }
        if (fresh) { _finger = _next = -1; Held = false; }
        bool was = Held;
        Held = Down = Up = false;
        int began = -1;
        for (int i = 0, n = Input.touchCount; i < n; i++)
        {
            var t = Input.GetTouch(i);
            bool off = t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled;
            if (t.phase == TouchPhase.Began) began = t.fingerId;
            if (t.fingerId == _next && !off)
            {
                _finger = _next;
                Down = true;
            }
            if (t.fingerId != _finger) continue;
            Pos = t.position;
            Held = !off;
        }
        _next = -1;
        if (!Held)
        {
            _finger = -1;
            Down = false;
        }
        if (began >= 0 && began != _finger && !(busy && Held))
        {
            if (Held || was) { _next = began; Held = Down = false; _finger = -1; }
            else if (Pressed(out var at)) { _finger = began; Pos = at; Held = Down = true; }
        }
        Up = was && !Held;
    }

    // このフレームに押した所 (押した瞬間に 1 回だけ使う所。Read は要らない)
    internal static bool Pressed(out Vector2 at)
    {
        at = default;
        if (!Touch)
        {
            if (!Input.GetMouseButtonDown(0)) return false;
            Vector3 m = Input.mousePosition;
            at = new Vector2(m.x, m.y);
            return true;
        }
        bool any = false;
        for (int i = 0, n = Input.touchCount; i < n; i++)
        {
            var t = Input.GetTouch(i);
            if (t.phase != TouchPhase.Began) continue;
            at = t.position;
            any = true;
        }
        return any;
    }

    // 今触っている所。Read で追っている指 → このフレームに触れた指 → 1 本目の指 の順
    internal static Vector2 At
    {
        get
        {
            if (Touch)
            {
                if (_frame == Time.frameCount && Held) return Pos;
                if (Pressed(out var at)) return at;
                if (Input.touchCount > 0) return Input.GetTouch(0).position;
            }
            Vector3 m = Input.mousePosition;
            return new Vector2(m.x, m.y);
        }
    }
}
