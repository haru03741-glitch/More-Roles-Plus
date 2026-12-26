using System.Collections;
using BepInEx.Unity.IL2CPP.Utils.Collections;
using HarmonyLib;

namespace MoreRolesPlus.Net;

// 本編は DTLS を使わないオンラインのサーバーへつなぐ前に、別の口 (ポート + 2) の認証サーバーへつないで合言葉 (nonce) を受け取り、
// 届くまで最大 5 秒待つ。MRP のサーバー (Impostor) には認証サーバーが無いので、部屋を作る・入るたびに 5 秒待ってからつながっていた。
// MRP のサーバーは合言葉を読まないので、MRP のサーバーへつなぐ時だけどちらも飛ばす
// (公式のサーバーは合言葉が無いと切る。ほかの非公式のサーバーは持っているか分からないので本編のまま)
[HarmonyPatch]
internal static class NonceSkip
{
    private const int ConnectMs = 20000;
    private static bool _skip;
    private static long _connectAt = long.MinValue / 2;

    // 接続を始めてから、部屋に入り終わるまでかもしれない間
    internal static bool Connecting => System.Environment.TickCount64 - _connectAt < ConnectMs;

    // 認証サーバーへつなぐ時に 1 回だけ決め、合言葉を待つ時も同じ答えを使う (途中で選んでいる地域が変わっても食い違わない)
    private static bool Decide()
    {
        _connectAt = System.Environment.TickCount64;
        var client = AmongUsClient.Instance;
        return _skip = client && !client.useDtls && client.NetworkMode == NetworkModes.OnlineGame && MrpRegion.IsCurrent();
    }

    [HarmonyPatch(typeof(AuthManager), nameof(AuthManager.CoConnect)), HarmonyPrefix]
    public static bool Connect(ref Il2CppSystem.Collections.IEnumerator __result)
    {
        if (!Decide()) return true;
        __result = Done().WrapToIl2Cpp();
        return false;
    }

    [HarmonyPatch(typeof(AuthManager), nameof(AuthManager.CoWaitForNonce)), HarmonyPrefix]
    public static bool Wait(ref Il2CppSystem.Collections.IEnumerator __result)
    {
        if (!_skip) return true;
        __result = Done().WrapToIl2Cpp();
        return false;
    }

    private static IEnumerator Done()
    {
        yield break;
    }
}
