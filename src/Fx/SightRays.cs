using HarmonyLib;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// スマホの視界の影 (本編が壁の角へ光線を 1 本ずつ飛ばして作る) で、くさび形の影が残るのを防ぐ。
// 立っている所が壁の線とぴったり一直線になると、その線の端へ飛ばした光線が距離 0 で当たったことになり、
// 角度が NaN の角が混ざって並び順が崩れる。壁も湧く所も切りのよい座標の船では、ふつうに起きる。
// 光の起点を、見て分からない幅だけ半端な方へずらして一直線にならないようにする (PC は別の計算なので通らない)
[HarmonyPatch(typeof(LightSourceRaycastRenderer), nameof(LightSourceRaycastRenderer.RaycastShadows))]
internal static class SightRays
{
    private const float NudgeX = 0.00037f, NudgeY = 0.00053f;

    public static void Prefix(ref Vector2 origin)
    {
        origin.x += NudgeX;
        origin.y += NudgeY;
    }
}
