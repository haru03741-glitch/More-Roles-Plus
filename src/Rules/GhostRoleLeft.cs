using System;
using HarmonyLib;
using InnerNet;

namespace MoreRolesPlus.Rules;

// 本編のスピリットガイドの毎刻の処理は持ち主の体を確かめずに読むので、その人が部屋を抜けると、残った全員の端末で
// 試合が終わるまで 1 秒に 50 回例外を出し続ける。抜けた時に役職の部品を止める (持ち主がいないので、することは残っていない)
[HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft))]
internal static class GhostRoleLeftPatch
{
    public static void Prefix([HarmonyArgument(0)] ClientData data)
    {
        try
        {
            var p = data != null ? data.Character : null;
            var role = p && p.Data != null ? p.Data.Role : null;
            if (role && role.Role == AmongUs.GameOptions.RoleTypes.SpiritGuide) role.enabled = false;
        }
        catch (Exception e) { Plugin.Logger.LogError($"ghost role left: {e}"); }
    }
}
