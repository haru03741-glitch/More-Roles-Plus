using System;
using HarmonyLib;
using Hazel;

namespace MoreRolesPlus.Net;

// 本編の RPC 番号のうち MRP が使う 2 つ。本編の RpcCalls と重ならない高い所を使う。
// MRP の電文は全部 Bus の中に入れて送る (足し方は RemoteCall)。
// Hello だけは版が違う相手とも読み合える必要があるので、Bus に入れず番号を固定する。
internal static class Rpc
{
    public const byte Hello = 210; // 全員 → ホスト: 版と指紋
    public const byte Bus = 211;   // MRP の電文の束 ([指紋][電文]...)
    public const byte FlightState = 213; // 3D の艦隊戦の船の状態 (信頼なし・速い頻度で送るので Bus と分ける)

    public static MessageWriter Start(byte id, int target = -1) =>
        AmongUsClient.Instance.StartRpcImmediately(PlayerControl.LocalPlayer.NetId, id, SendOption.Reliable, target);

    // 部屋を出た直後のコマは、本編の物がまだ残っているのに接続だけ先に切れていて、送ると本編の中で例外になる
    public static bool Cut(AmongUsClient c) => c.NetworkMode != NetworkModes.FreePlay && !c.AmConnected;

    public static void Finish(MessageWriter w)
    {
        var c = AmongUsClient.Instance;
        if (!c || Cut(c)) w.Recycle();
        else c.FinishRpcImmediately(w);
    }

    // その人本人か、代わりに送るホストからか (ホストは練習の相手や抜けた人の分も送る)
    public static bool By(PlayerControl sender, byte id) => sender && (sender.PlayerId == id || FromHost(sender));

    // 会議の始まりや、送った人が倒れた知らせとすれ違って後から届いた物か。送った人の手元ではもう終わっているので、始める側の知らせは捨てる
    // (捨てないと、送った人は「始める → 会議で終わる」、ほかの人は「会議で終わる → 始める」になり、ほかの人の画面でだけ続く)
    public static bool Crossed(PlayerControl sender) => MeetingHud.Instance || !Roles.PortKit.Alive(sender);

    public static bool FromHost(PlayerControl sender) => sender && sender.OwnerId == AmongUsClient.Instance.HostId;
}

[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc))]
internal static class RpcPatch
{
    public static bool Prefix(PlayerControl __instance, [HarmonyArgument(0)] byte callId, [HarmonyArgument(1)] MessageReader reader)
    {
        if (Voice.VoiceChat.IsVoice(callId))
        {
            try { Voice.VoiceChat.Receive(__instance, reader); }
            catch (Exception ex) { Plugin.Logger.LogError($"rpc voice: {ex.Message}"); }
            return false;
        }
        if (callId == Rpc.FlightState)
        {
            try { Flight.FlightWire.Receive(__instance, reader); }
            catch (Exception ex) { Plugin.Logger.LogError($"rpc flight: {ex.Message}"); }
            return false;
        }
        if (callId != Rpc.Hello && callId != Rpc.Bus)
        {
            // 本編のホストは設定の同期 (2 番) も送るが、今の本編はこれを送り手の役職の処理へ回すだけ (役職があっても何もしない)。
            // 部屋に入った直後や終わりの画面の後は送り手の役職がまだ無く、本編の中で例外になるので、その時は本編へ渡さない
            if (callId == (byte)RpcCalls.SyncSettings && (__instance.Data == null || !__instance.Data.Role)) return false;
            return true;
        }
        try
        {
            if (callId == Rpc.Hello) VersionCheck.Receive(__instance, reader);
            else Remote.Receive(__instance, reader);
        }
        catch (Exception ex) { Plugin.Logger.LogError($"rpc {callId}: {ex}"); }
        return false;
    }
}
