using HarmonyLib;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 地図に描いていない空間 (葬儀場) の中の人と死体を、アドミンでは空間へつながる部屋 (幕の掛かった部屋) の人数に足す。
// 本編は部屋の範囲に重なる当たり判定を数えるので、マップの外にいる人はどの部屋にも入らない。数える条件は本編と同じにする
[HarmonyPatch(typeof(CounterArea), nameof(CounterArea.UpdateCount))]
internal static class AnnexCountPatch
{
    public static void Prefix(CounterArea __instance, ref int cnt)
    {
        if (!Annex.CountsInRooms) return;
        var map = MapBehaviour.Instance;
        var overlay = map ? map.countOverlay : null;
        // 通信妨害と、地図を閉じる時の 0 は、そのまま 0 にする
        if (!overlay || overlay.isSab || !overlay.isActiveAndEnabled) return;
        cnt += Count(__instance.RoomType, overlay.showLivePlayerPosition, overlay.includeDeadBodies);
    }

    internal static int Count(SystemTypes room, bool self, bool bodies)
    {
        int n = 0;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || !p.Data || p.Data.Disconnected || p.Data.IsDead || (!self && p.AmOwner)) continue;
            if (Annex.RoomOf(p.PlayerId, p.GetTruePosition(), out var at) && at == room) n++;
        }
        if (!bodies) return n;
        foreach (var b in Object.FindObjectsOfType<DeadBody>())
        {
            if (!b) continue;
            Vector3 at3 = b.transform.position;
            if (Annex.RoomOf(b.ParentId, FxMath.V2(at3.x, at3.y), out var at, body: true) && at == room) n++;
        }
        return n;
    }
}
