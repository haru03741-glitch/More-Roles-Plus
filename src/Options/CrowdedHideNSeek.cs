using HarmonyLib;

namespace MoreRolesPlus.Options;

// 15 人を超える部屋のかくれんぼ。
[HarmonyPatch]
internal static class CrowdedHideNSeek
{
    // かくれんぼでタスクを終えた時に減る残り時間。本編は部屋の人数 N から 短い・共通 = 10 - 0.5N 秒、長い = 20 - N 秒 と決めるので、
    // 15 人を超えると減り方が小さくなり、20 人で 0、21 人からは負 (タスクで残り時間が延びる) になる。
    // 人数を 15 人として数えた値に替える (15 人以下は本編と同じ)。計算は FinishTask の中にあるので、渡す先 (OnTaskComplete) で替える。
    // OnTaskComplete が FinishTask の中へ畳まれたビルドでは渡す先の前置きが走らないので、その時は終わった後に差を足し直す
    // (残り時間を減らす処理は「残り = max(残り - 差, 0)、0 をまたいだら後半戦」なので、2 回に分けても同じ結果になる)
    private static NormalPlayerTask.TaskLength finishingLength;
    private static bool replaced;
    private static bool loggedAfter;

    private static bool Crowded16(out int n)
    {
        var data = GameData.Instance;
        n = data ? data.PlayerCount : 0;
        return n > Crowded.VanillaMaxPlayers;
    }

    private static float Deduction(NormalPlayerTask.TaskLength length, int n) =>
        length == NormalPlayerTask.TaskLength.Long ? 20f - n : 10f - 0.5f * n;

    [HarmonyPatch(typeof(HideAndSeekManager), nameof(HideAndSeekManager.FinishTask)), HarmonyPrefix]
    public static void HnsFinishTask(PlayerTask task)
    {
        var normal = task ? task.TryCast<NormalPlayerTask>() : null;
        finishingLength = normal ? normal.Length : NormalPlayerTask.TaskLength.None;
        replaced = false;
    }

    [HarmonyPatch(typeof(LogicGameFlowHnS), nameof(LogicGameFlowHnS.OnTaskComplete)), HarmonyPrefix]
    public static void HnsTaskTime(ref float timeDeduction)
    {
        if (!Crowded16(out _)) return;
        timeDeduction = Deduction(finishingLength, Crowded.VanillaMaxPlayers);
        replaced = true;
    }

    [HarmonyPatch(typeof(HideAndSeekManager), nameof(HideAndSeekManager.FinishTask)), HarmonyPostfix]
    public static void HnsFinishTaskDone(HideAndSeekManager __instance, PlayerTask task)
    {
        if (replaced || !task || !Crowded16(out int n)) return;
        var normal = task.TryCast<NormalPlayerTask>();
        var flow = __instance.LogicFlowHnS;
        if (!normal || flow == null || __instance.LogicOptionsHnS == null) return;
        float extra = Deduction(normal.Length, Crowded.VanillaMaxPlayers) - Deduction(normal.Length, n);
        flow.AdjustEscapeTimer(extra, true);
        if (!loggedAfter)
        {
            loggedAfter = true;
            Plugin.Logger.LogInfo($"hns: task time corrected after FinishTask ({normal.Length} {Deduction(normal.Length, n):0.##}s -> +{extra:0.##}s)");
        }
    }
}
