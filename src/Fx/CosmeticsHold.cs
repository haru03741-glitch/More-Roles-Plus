namespace MoreRolesPlus.Fx;

// 着せ替え (帽子・バイザー・服) を隠す演出どうしの取り決め。
// 1 人に重なることがあるので、自分の分を終えて出す前に、ほかの演出がまだ隠していないかを聞く。
// 隠していれば出さずに終わり、最後に終わる演出が出す (どの順に始まってどの順に終わっても、残らず・早く出ない)
internal static class CosmeticsHold
{
    internal enum By { None, Flip, Maw, Shade, Vine, Night }

    internal static bool Others(byte id, By me) =>
        me != By.Maw && Roles.ImpostorMaw.HidesCosmetics(id)
        || me != By.Shade && Roles.DuelShade.On(id)
        || me != By.Flip && CrewFlip.HidesCosmetics(id)
        || me != By.Vine && Overgrowth.HidesCosmetics(id)
        || me != By.Night && Rules.NightVisionCams.HidesCosmetics(id);
}
