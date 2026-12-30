using HarmonyLib;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace MoreRolesPlus.Net;

// 試合の始まりに、マップの読み込みが遅い端末がいても切れないようにする。
// 本編の客は、始まりの知らせから 15 秒 (エアシップとファングルは 20 秒) 以内にホストの船が出ないと自分から部屋を抜ける。
// ホストも、船を出してから同じ秒数だけ客の読み込みを待ち、終わらない客を切る。
// メモリの少ない機械では、船の読み込みだけでこの秒数を超えることがあり、試合の始まりに人が消える。
// - 開始の数えの間に、全員の端末で船を先に読み込んでおく (船が出たら手放す)。
// - それでも遅れた時は、両側の待ち時間を延ばす (抜けた人は待たないので、普段の始まりは変わらない)。
internal static class SlowStart
{
    internal static float ClientLimit = 60f; // 客がホストの船と全員の読み込みを待つ秒数
    internal static float HostExtra = 30f;   // ホストが本編の待ちに足す秒数
    private const double Held = 5.0;         // 足している間、本編の数えをこの秒で止めておく

    private static int _map = -1;
    internal static bool Counting => _map >= 0; // 開始の数えの間 (ホストも客も)

    // 開始の数えが動いている: 今のマップの船を裏で読み込む
    internal static void Want()
    {
        var c = AmongUsClient.Instance;
        var opts = GameOptionsManager.Instance?.CurrentGameOptions;
        if (!c || opts == null || ShipStatus.Instance || c.NetworkMode == NetworkModes.FreePlay) return;
        var prefabs = c.ShipPrefabs;
        int map = opts.MapId;
        if (map == _map || prefabs == null || map >= prefabs.Count) return;
        Drop();
        if (prefabs[map].IsValid()) return; // ほかの部品が読み込んでいる
        prefabs[map].LoadAssetAsync<GameObject>();
        _map = map;
        Plugin.Logger.LogInfo($"slow start: preloading map {map}");
    }

    // 船が出た・数えが止まった・部屋を出た
    internal static void Drop()
    {
        if (_map < 0) return;
        int map = _map;
        _map = -1;
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        if (prefabs != null && map < prefabs.Count && prefabs[map].IsValid()) prefabs[map].ReleaseAsset();
    }

    // FixedUpdate: 数えの途中で部屋を抜けた
    internal static void Tick()
    {
        if (_map < 0) return;
        var c = AmongUsClient.Instance;
        if (!c || c.GameState == InnerNet.InnerNetClient.GameStates.NotJoined) Drop();
    }

    private static System.IntPtr _host;
    private static long _since;
    private static bool _told;

    // ホストの待ち: 足した秒数が過ぎるまで、待ち始めた時刻をずらして本編の数えを進めない
    internal static void HoldHost(AmongUsClient._CoStartGameHost_d__28 co)
    {
        long begun = co._start_5__2.Ticks;
        if (begun == 0) return; // まだ船を読み込んでいる
        long ms = System.Environment.TickCount64;
        if (_host != co.Pointer) { _host = co.Pointer; _since = ms; _told = false; }
        if (ms - _since > HostExtra * 1000f) return;
        var now = Il2CppSystem.DateTime.Now;
        if (now.Ticks - begun <= (long)(Held * System.TimeSpan.TicksPerSecond)) return;
        co._start_5__2 = now.AddSeconds(-Held);
        if (_told) return;
        _told = true;
        Plugin.Logger.LogInfo("slow start: waiting longer for players still loading");
    }
}

[HarmonyPatch(typeof(AmongUsClient._CoStartGameHost_d__28), nameof(AmongUsClient._CoStartGameHost_d__28.MoveNext))]
internal static class SlowStartHostPatch
{
    public static void Prefix(AmongUsClient._CoStartGameHost_d__28 __instance) => SlowStart.HoldHost(__instance);
}

[HarmonyPatch(typeof(AmongUsClient._CoStartGameClient_d__30), nameof(AmongUsClient._CoStartGameClient_d__30.MoveNext))]
internal static class SlowStartClientPatch
{
    // 待つ秒数は最初の 1 回で本編が入れるので、その後に延ばす
    public static void Postfix(AmongUsClient._CoStartGameClient_d__30 __instance)
    {
        float limit = __instance._timeOut_5__5;
        if (limit > 0f && limit < SlowStart.ClientLimit) __instance._timeOut_5__5 = SlowStart.ClientLimit;
    }
}

// 数えは、ホストは自分で始め、客は残りの秒をホストから受け取る (-1 = 取りやめ)
[HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.SetStartCounter))]
internal static class SlowStartCounterPatch
{
    public static void Postfix([HarmonyArgument(0)] sbyte sec)
    {
        if (sec >= 0) SlowStart.Want(); else SlowStart.Drop();
    }
}

[HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.ReallyBegin))]
internal static class SlowStartBeginPatch
{
    public static void Postfix(GameStartManager __instance)
    {
        if (__instance.startState == GameStartManager.StartingStates.Countdown) SlowStart.Want();
    }
}

[HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.ResetStartState))]
internal static class SlowStartCancelPatch
{
    public static void Postfix() => SlowStart.Drop();
}
