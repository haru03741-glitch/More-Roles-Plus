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

    // 部屋を探す問い合わせ・接続を始めてから、部屋に入り終わるまでかもしれない間。
    // 問い合わせた地域と、つなぐ時に選んでいる地域が変わらないように、MrpRegion はこの間は地域を替えない
    internal static bool Connecting => System.Environment.TickCount64 - _connectAt < ConnectMs;

    // コードやリンクから入る時は、画面を何も開かずに問い合わせから接続まで進む
    [HarmonyPatch(typeof(HttpMatchmakerManager), nameof(HttpMatchmakerManager.CoFindGameInfo)), HarmonyPrefix]
    public static void FindInfo() => Mark();

    [HarmonyPatch(typeof(HttpMatchmakerManager), nameof(HttpMatchmakerManager.CoFindGameCode)), HarmonyPrefix]
    public static void FindCode() => Mark();

    [HarmonyPatch(typeof(HttpMatchmakerManager), nameof(HttpMatchmakerManager.CoFindHostServer)), HarmonyPrefix]
    public static void FindHost() => Mark();

    [HarmonyPatch(typeof(InnerNet.InnerNetClient), nameof(InnerNet.InnerNetClient.SetEndpoint)), HarmonyPrefix]
    public static void Endpoint() => Mark();

    internal static void Mark() => _connectAt = System.Environment.TickCount64;

    // 認証サーバーへつなぐ時に 1 回だけ決め、合言葉を待つ時も同じ答えを使う (途中で選んでいる地域が変わっても食い違わない)
    private static bool Decide()
    {
        Mark();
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
