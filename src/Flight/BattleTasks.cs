using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルド以外のマップで化物と戦う間 (本物のスケルドへ船を替えている間) も、自分のタスクを進められるようにする。
// 自分の残りのタスクを、それぞれスケルドの台 1 つに割り当てる (同じ種類の台 → 同じ部屋の台 → まだ割り当てていない台の順)。
// 割り当てた台を使うと、そのタスクの本編の画面が開く (台がタスクを探す所 Console.FindTask で、本編が見つけられなかった時だけ足す)。
// 終えたタスクは本物のタスクとして数える (戦いの間に終えたタスクは化物を削る)。矢印と一覧の部屋の名前は割り当てた台へ向ける。
// 割り当ては自分の端末だけで決める (台を使う判定も画面も自分の端末の中で済む)
internal static class BattleTasks
{
    private static readonly Dictionary<System.IntPtr, Console> Map = new(); // タスク → 台 (タスクの番号は役職のタスクと重なることがあるので参照で)
    private static int _key = int.MinValue;

    private static readonly TaskTypes[] Fixes =
    {
        TaskTypes.FixLights, TaskTypes.FixComms, TaskTypes.ResetReactor, TaskTypes.RestoreOxy, TaskTypes.ResetSeismic, TaskTypes.StopCharles,
        TaskTypes.VentCleaning, // 通気口の台 (通気口に重なっていて、別のタスクの画面を開くと紛らわしい)
    };

    // 船を替えている間だけ割り当てる
    internal static bool On => ShipSwap.Swapped;

    // その台に割り当てた自分のタスク (無ければ null)
    internal static PlayerTask TaskAt(Console console, PlayerControl pc)
    {
        if (!On || !pc || !pc.AmOwner || !console) return null;
        Ensure(pc);
        var tasks = pc.myTasks;
        if (tasks == null) return null;
        for (int i = 0; i < tasks.Count; i++)
        {
            var t = tasks[i];
            if (!t || t.IsComplete) continue;
            if (Map.TryGetValue(t.Pointer, out var c) && c && c.Pointer == console.Pointer) return t;
        }
        return null;
    }

    // そのタスクに割り当てた台 (無ければ null)
    internal static Console ConsoleOf(PlayerTask task)
    {
        if (!On || !task) return null;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return null;
        Ensure(lp);
        return Map.TryGetValue(task.Pointer, out var c) && c ? c : null;
    }

    private static void Ensure(PlayerControl pc)
    {
        int key = ShipSwap.StageKey;
        if (key == _key) return;
        _key = key;
        Map.Clear();
        var ship = ShipStatus.Instance;
        var tasks = pc.myTasks;
        if (!ship || tasks == null || ship.AllConsoles == null) return;
        var free = new List<Console>();
        foreach (var c in ship.AllConsoles)
            if (c && Usable(c)) free.Add(c);
        if (free.Count == 0) return;
        var used = new HashSet<System.IntPtr>();
        int next = 0;
        for (int i = 0; i < tasks.Count; i++)
        {
            var t = tasks[i];
            if (!t || t.IsComplete || !t.TryCast<NormalPlayerTask>()) continue;
            Console pick = null;
            // 同じ種類の台 → 同じ部屋の台 → まだ使っていない台
            foreach (var c in free) if (!used.Contains(c.Pointer) && Has(c, t.TaskType)) { pick = c; break; }
            if (!pick) foreach (var c in free) if (!used.Contains(c.Pointer) && c.Room == t.StartAt) { pick = c; break; }
            for (int k = 0; !pick && k < free.Count; k++)
            {
                var c = free[(next + k) % free.Count];
                if (!used.Contains(c.Pointer)) { pick = c; next = (next + k + 1) % free.Count; }
            }
            pick ??= free[i % free.Count];
            used.Add(pick.Pointer);
            Map[t.Pointer] = pick;
        }
        Plugin.Logger.LogInfo($"[BattleTasks] mapped {Map.Count} tasks to the Skeld consoles");
    }

    // タスクの台 (直す台・種類の無い台は除く)
    private static bool Usable(Console c)
    {
        var types = c.TaskTypes;
        if (types == null || types.Length == 0) return false;
        foreach (var f in Fixes) if (Has(c, f)) return false;
        return true;
    }

    private static bool Has(Console c, TaskTypes type)
    {
        var types = c.TaskTypes;
        if (types == null) return false;
        for (int i = 0; i < types.Length; i++) if (types[i] == type) return true;
        return false;
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder($"on={On} mapped={Map.Count}");
        var lp = PlayerControl.LocalPlayer;
        if (lp && lp.myTasks != null)
            for (int i = 0; i < lp.myTasks.Count; i++)
            {
                var t = lp.myTasks[i];
                if (t && Map.TryGetValue(t.Pointer, out var c) && c)
                    sb.Append($" [{t.TaskType}->{c.Room} {c.name} ({c.transform.position.x:0.0},{c.transform.position.y:0.0}) done={t.IsComplete}]");
            }
        return sb.ToString();
    }
}

// 割り当てた台を使うと、割り当てたタスクが見つかる (本編が見つけた時はそのまま)
[HarmonyPatch(typeof(Console), nameof(Console.FindTask))]
internal static class BattleTasksFindPatch
{
    public static void Postfix(Console __instance, [HarmonyArgument(0)] PlayerControl pc, ref PlayerTask __result)
    {
        if (__result || !BattleTasks.On) return;
        var t = BattleTasks.TaskAt(__instance, pc);
        if (t) __result = t;
    }
}

// 矢印を割り当てた台へ向ける
[HarmonyPatch(typeof(NormalPlayerTask), nameof(NormalPlayerTask.UpdateArrowAndLocation))]
internal static class BattleTasksArrowPatch
{
    public static void Postfix(NormalPlayerTask __instance)
    {
        if (!BattleTasks.On || !__instance || __instance.IsComplete || !__instance.Arrow) return;
        var c = BattleTasks.ConsoleOf(__instance);
        if (!c) return;
        __instance.Arrow.target = c.transform.position;
        __instance.Arrow.gameObject.SetActive(true);
    }
}

// タスク一覧の部屋の名前を割り当てた台の部屋にする
[HarmonyPatch(typeof(NormalPlayerTask), nameof(NormalPlayerTask.AppendTaskText))]
internal static class BattleTasksTextPatch
{
    public static void Prefix(NormalPlayerTask __instance, out SystemTypes? __state)
    {
        __state = null;
        if (!BattleTasks.On || !__instance) return;
        var c = BattleTasks.ConsoleOf(__instance);
        if (!c) return;
        __state = __instance.StartAt;
        __instance.StartAt = c.Room;
    }

    public static void Postfix(NormalPlayerTask __instance, SystemTypes? __state)
    {
        if (__state.HasValue && __instance) __instance.StartAt = __state.Value;
    }
}
