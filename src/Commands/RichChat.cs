using System;
using HarmonyLib;
using Hazel;
using MoreRolesPlus.Net;

namespace MoreRolesPlus.Commands;

// チャットのタグ (色・太字など) を相手まで届ける。
// 本編の RpcSendChat は送る前に < … > を全部消すので、許すタグが入った文の時だけ同じ手順を自分で行う
// (タグを消した字が空なら送らない → 自分の画面に出す → 全員へ送る)。受け取る側の本編は消さないので、
// MOD なしの人の画面でも色が付く。受け取った文は、MRP の端末で同じ決まりに整えてから出す
[HarmonyPatch]
internal static class RichChat
{
    [ThreadStatic] private static bool _fromNet;

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.RpcSendChat)), HarmonyPrefix]
    public static bool Send(PlayerControl __instance, [HarmonyArgument(0)] string chatText, ref bool __result)
    {
        try
        {
            if (!RichText.HasTag(chatText)) return true;
            string text = RichText.Chat(chatText);
            if (string.IsNullOrWhiteSpace(RichText.Visible(text))) { __result = false; return false; }
            var client = AmongUsClient.Instance;
            if (!client) return true;
            if (client.AmClient && Vanilla.Chat) Vanilla.Chat.AddChat(__instance, text, true);
            if (!Rpc.Cut(client))
            {
                var w = client.StartRpcImmediately(__instance.NetId, (byte)RpcCalls.SendChat, SendOption.Reliable, -1);
                w.Write(text);
                client.FinishRpcImmediately(w);
            }
            __result = true;
            return false;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"rich chat send: {e.Message}");
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc)), HarmonyPrefix]
    public static void RecvStart([HarmonyArgument(0)] byte callId) => _fromNet = callId == (byte)RpcCalls.SendChat;

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc)), HarmonyFinalizer]
    public static void RecvEnd() => _fromNet = false;

    // ほかの MRP の AddChat の前置より先に整える (禁止語の判定などが整えた後の字を見るように)
    [HarmonyPatch(typeof(ChatController), nameof(ChatController.AddChat)), HarmonyPrefix, HarmonyPriority(Priority.First)]
    public static void Show([HarmonyArgument(1)] ref string chatText)
    {
        if (!_fromNet || string.IsNullOrEmpty(chatText) || chatText.IndexOf('<') < 0) return;
        try { chatText = RichText.Chat(chatText); }
        catch (Exception e) { Plugin.Logger.LogError($"rich chat show: {e.Message}"); }
    }
}
