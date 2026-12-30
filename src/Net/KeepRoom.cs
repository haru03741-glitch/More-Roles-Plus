using System;
using System.IO;
using InnerNet;

namespace MoreRolesPlus.Net;

// 別のアプリを見ている間も部屋から切れないようにする。
// - スマホ: オンラインの部屋にいる間、ランチャーとの約束のファイルを置く。ランチャーはそれがある間だけ、別のアプリへ移った時に
//   ゲームを小さな窓にして動かし続け、通知を出して Android に終了・凍結されにくくする (古いランチャーは何もしない)。
// - 小さな窓も閉じてゲームが止まった時: 本編は 30 秒で自分から切断する (通信のスレッドは止まっていなくても)。その秒数を延ばす。
//   ホストが止まると全員の試合が止まるので、ホストだけは本編の 30 秒のままにして、次の人へ引き継がせる
internal static class KeepRoom
{
    private const int GuestSuspendSeconds = 600;
    private const int HostSuspendSeconds = 30; // 本編の値
    private const string MarkerName = "OpenHost.KeepRoom"; // ランチャーの HostKeepAlive.MARKER_NAME と同じ名前

    private static long _nextAt;
    private static bool _marked;

    private static bool InOnlineRoom()
    {
        var c = AmongUsClient.Instance;
        return c && c.NetworkMode == NetworkModes.OnlineGame && c.GameState != InnerNetClient.GameStates.NotJoined && c.AmConnected;
    }

    public static void Tick()
    {
        if (!OperatingSystem.IsAndroid()) return;
        long now = Environment.TickCount64;
        if (now < _nextAt) return;
        _nextAt = now + 1000;
        bool want = Menu.ClientOptions.KeepRoom.Value && InOnlineRoom();
        if (want != _marked) Mark(want);
        Limit();
    }

    private static void Mark(bool on)
    {
        _marked = on; // 書けなくても毎秒は繰り返さない
        try
        {
            if (Environment.GetEnvironmentVariable("FUSION_APP_DATA_DIR") is not { Length: > 0 } dir) return;
            string path = Path.Combine(dir, MarkerName);
            if (on) File.WriteAllText(path, "1");
            else File.Delete(path);
            Plugin.Logger.LogInfo($"keep room: {(on ? "on" : "off")}");
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"keep room: {e.Message}"); }
    }

    // 本編は止まっていた所から戻るたびに秒数を 30 へ書き戻すので、変わっていたら書き直す
    private static void Limit()
    {
        var c = AmongUsClient.Instance;
        int want = !c || c.AmHost ? HostSuspendSeconds : GuestSuspendSeconds;
        if (InnerNetClient.SecondsSuspendedBeforeDisconnect == want) return;
        InnerNetClient.SecondsSuspendedBeforeDisconnect = want;
        Plugin.Logger.LogInfo($"keep room: suspend limit {want}s");
    }

    internal static string Describe() =>
        $"OK keeproom option={Menu.ClientOptions.KeepRoom.Value} marked={_marked} online={InOnlineRoom()} limit={InnerNetClient.SecondsSuspendedBeforeDisconnect}";
}
