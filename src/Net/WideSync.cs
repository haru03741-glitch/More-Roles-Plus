using HarmonyLib;

namespace MoreRolesPlus.Net;

// 位置の同期の範囲を、試合の間だけ全員の端末で広げる。
// 本編は位置を縦横 ±50 の範囲で 16 ビットに詰めて送る (NetHelpers.XRange/YRange)。範囲の外に置いた人は
// 他の人の画面で端に張り付くので、マップから遠く離れた場所 (別の空間・別の船) に人を置くには範囲を広げる。
// 値は送る側と受ける側で同じでないと位置が化ける。試合は全員が同じ版の MRP を入れている時しか始まらないので、
// 試合の始まりの知らせ (全員が同じ順で受け取る) で広げ、試合の終わりと部屋を出る時に本編の値へ戻す
// (ロビーには MOD なしの客がいることがある)。±150 で 1 刻みは約 0.0046 (画面の 0.5 ドット未満)。
internal static class WideSync
{
    internal const float Half = 150f;
    private const float VanillaHalf = 50f;

    internal static bool Wide { get; private set; }

    internal static void OnGameStart()
    {
        var c = AmongUsClient.Instance;
        if (!c) return;
        // MOD なしのホストの部屋では広げない (ホストと値が食い違う)
        if (c.AmHost || VersionCheck.HostSame) Set(Half);
    }

    internal static void Restore()
    {
        if (Wide) Set(VanillaHalf);
    }

    private static void Set(float half)
    {
        var x = NetHelpers.XRange;
        var y = NetHelpers.YRange;
        x.min = -half; x.max = half;
        y.min = -half; y.max = half;
        Wide = half > VanillaHalf;
        Plugin.Logger.LogInfo($"position sync range ±{half}");
    }
}

[HarmonyPatch(typeof(AmongUsClient), "CoStartGame")]
internal static class WideSyncStartPatch
{
    public static void Prefix() => WideSync.OnGameStart();
}

[HarmonyPatch(typeof(AmongUsClient), "OnGameEnd")]
internal static class WideSyncEndPatch
{
    public static void Prefix() => WideSync.Restore();
}

[HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.ExitGame))]
internal static class WideSyncExitPatch
{
    public static void Prefix() => WideSync.Restore();
}

[HarmonyPatch(typeof(AmongUsClient), "OnDisconnected")]
internal static class WideSyncDisconnectPatch
{
    public static void Prefix() => WideSync.Restore();
}
