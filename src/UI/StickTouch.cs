using System;
using HarmonyLib;
using UnityEngine;

namespace MoreRolesPlus.UI;

// スマホ: 移動スティックに置いた指が、スティックの下にあるマップの上の物 (端末・ベントなど) を掴まないようにする。
// 本編のボタンの管理役 (PassiveButtonManager) は、指が触れた瞬間 (TouchStart) に重なっていた物を 1 つだけ覚え、その指を離すまで
// 他のボタンを見ない (Controller.CheckDrag の amTouching)。スティックの下に端末が来る場所で歩き始めると、右手のボタンが
// 1 つも反応しなくなる (実測: 端末かベントの上で 9 回中 0 回・何も無ければ全部反応)。歩く場所で変わるので「時々反応しない」ように見える。
// 歩く操作は別の Controller が読むので変わらない。窓や HUD のボタンがスティックに重なっている時は、そちらを押せるままにする
[HarmonyPatch(typeof(Controller), nameof(Controller.Update))]
internal static class StickTouch
{
    internal static bool Off; // 確かめ用: 本編のまま

    public static bool Prepare() => OperatingSystem.IsAndroid();

    public static void Postfix(Controller __instance)
    {
        if (Off || Input.touchCount == 0 || !PassiveButtonManager.InstanceExists) return;
        var pm = PassiveButtonManager.Instance;
        if (pm.controller == null || pm.controller.Pointer != __instance.Pointer) return;
        foreach (var t in __instance.Touches)
        {
            if (t == null || !t.TouchStart || !OnStick(t.ScreenPosition)) continue;
            var top = PointerHit.TopAt(pm, t.Position);
            if (top && !top.transform.IsChildOf(Vanilla.Hud.transform)) t.TouchStart = false;
        }
    }

    // 触れた瞬間にだけ呼ぶ
    private static bool OnStick(Vector2 at)
    {
        var hud = Vanilla.Hud;
        var stick = hud && hud.joystick != null ? hud.joystick.TryCast<VirtualJoystick>() : null;
        var cam = Camera.main;
        if (!cam || !stick || !stick.Outer || !stick.isActiveAndEnabled) return false;
        var b = stick.Outer.bounds;
        Vector3 c = cam.WorldToScreenPoint(b.center), e = cam.WorldToScreenPoint(b.max);
        float dx = at.x - c.x, dy = at.y - c.y, r = e.x - c.x;
        return dx * dx + dy * dy <= r * r;
    }
}
