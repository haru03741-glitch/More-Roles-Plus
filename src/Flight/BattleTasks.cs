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

    // 船を替えている間に段が進んだタスク (元のマップへ戻ったら、次の台と部屋の名前を本編に探させる)
    private static readonly List<NormalPlayerTask> Moved = new();
    internal static void Later(NormalPlayerTask t)
    {
        if (!t) return;
        foreach (var m in Moved) if (m && m.Pointer == t.Pointer) return;
        Moved.Add(t);
    }

    // 元のマップへ戻った (今の船が元の船になった後)
    internal static void OnHome()
    {
        foreach (var t in Moved)
        {
            if (!t || t.IsComplete) continue;
            try { t.UpdateArrowAndLocation(); }
            catch (System.Exception e) { Plugin.Logger.LogWarning($"[BattleTasks] {t.TaskType}: {e.Message}"); }
        }
        Moved.Clear();
    }

    // 船が替わった・戻った: 本編がタスクごとに覚えている台の位置 (地図の印) を探し直させる
    internal static void Refresh()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.myTasks == null) return;
        for (int i = 0; i < lp.myTasks.Count; i++)
        {
            var t = lp.myTasks[i];
            if (t && t.TryCast<NormalPlayerTask>()) t.LocationDirty = true;
        }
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

// 矢印を割り当てた台へ向ける。本編は、段が進むと次の台を今の船の中から探して部屋の名前まで書き換える (スケルドには無い台なら落ちる)。
// 船を替えている間は探させず、元のマップへ戻った時に改めて探させる
[HarmonyPatch]
internal static class BattleTasksArrowPatch
{
    public static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        yield return AccessTools.DeclaredMethod(typeof(NormalPlayerTask), nameof(NormalPlayerTask.UpdateArrowAndLocation));
        yield return AccessTools.DeclaredMethod(typeof(AirshipUploadTask), nameof(AirshipUploadTask.UpdateArrowAndLocation));
    }

    public static bool Prefix(NormalPlayerTask __instance)
    {
        if (!BattleTasks.On) return true;
        BattleTasks.Later(__instance);
        if (!__instance || __instance.IsComplete || !__instance.Arrow) return false;
        var c = BattleTasks.ConsoleOf(__instance);
        if (!c) return false;
        __instance.Arrow.target = c.transform.position;
        __instance.Arrow.gameObject.SetActive(true);
        return false;
    }
}

// 地図の印を割り当てた台に出す。本編は元のマップの台をスケルドの中から探し、見つからないと例外で残りの印まで出さない
[HarmonyPatch(typeof(PlayerTask), nameof(PlayerTask.FindConsolesPos))]
internal static class BattleTasksMapPatch
{
    public static bool Prefix(PlayerTask __instance, ref Il2CppSystem.Collections.Generic.List<Vector2> __result)
    {
        if (!BattleTasks.On || !__instance) return true;
        var c = BattleTasks.ConsoleOf(__instance);
        if (!c) return true;
        __result = new Il2CppSystem.Collections.Generic.List<Vector2>();
        __result.Add(c.transform.position);
        return false;
    }
}

// タスク一覧の部屋の名前を割り当てた台の部屋にする (自分で文を作る種類のタスクも)
[HarmonyPatch]
internal static class BattleTasksTextPatch
{
    public static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        foreach (var t in new[] { typeof(NormalPlayerTask), typeof(AirshipUploadTask), typeof(DivertPowerTask), typeof(TowelTask), typeof(UploadDataTask), typeof(WeatherNodeTask) })
            yield return AccessTools.DeclaredMethod(t, nameof(NormalPlayerTask.AppendTaskText));
    }

    // 戻す値: 始めの部屋・後の段の部屋 (電力の送り先・データの送り先)
    public static bool Prefix(NormalPlayerTask __instance, [HarmonyArgument(0)] Il2CppSystem.Text.StringBuilder sb, out (SystemTypes Start, SystemTypes End)? __state)
    {
        __state = null;
        if (!BattleTasks.On || !__instance) return true;
        var c = BattleTasks.ConsoleOf(__instance);
        if (!c) return true;
        // 気象ノードは部屋でなくノードの名前を書くので、行ごと書く (色は本編と同じ: 途中 = 黄・済み = 緑)
        if (__instance.TryCast<WeatherNodeTask>() && TranslationController.Instance)
        {
            var tr = TranslationController.Instance;
            string line = $"{tr.GetString(c.Room)}: {tr.GetString(__instance.TaskType)} ({__instance.TaskStep}/{__instance.MaxStep})";
            sb.AppendLine(__instance.IsComplete ? $"<color=#00DD00FF>{line}</color>" : __instance.TaskStep > 0 ? $"<color=#FFFF00FF>{line}</color>" : line);
            return false;
        }
        var end = __instance.StartAt;
        if (__instance.TaskStep > 0)
        {
            if (__instance.TryCast<DivertPowerTask>() is { } power) { end = power.TargetSystem; power.TargetSystem = c.Room; }
            else if (__instance.TryCast<UploadDataTask>() is { } data) { end = data.EndAt; data.EndAt = c.Room; }
        }
        __state = (__instance.StartAt, end);
        __instance.StartAt = c.Room;
        return true;
    }

    public static void Postfix(NormalPlayerTask __instance, (SystemTypes Start, SystemTypes End)? __state)
    {
        if (!__state.HasValue || !__instance) return;
        __instance.StartAt = __state.Value.Start;
        if (__instance.TaskStep <= 0) return;
        if (__instance.TryCast<DivertPowerTask>() is { } power) power.TargetSystem = __state.Value.End;
        else if (__instance.TryCast<UploadDataTask>() is { } data) data.EndAt = __state.Value.End;
    }
}
