// Based on https://github.com/tukasa0001/TownOfHost, https://github.com/EnhancedNetwork/TownofHost-Enhanced
// and https://github.com/Gurge44/EndlessHostRoles (GPL-3.0)
using System;
using HarmonyLib;
using MoreRolesPlus.Options;
using MoreRolesPlus.Roles;

namespace MoreRolesPlus.Rules;

// 本編の「ゲーム設定」タブの項目の終わりに 1 行ずつ足すルール (GameTabRows)。
// - クルー: 全員がベントを使える (各端末が自分の本編の役職にベントを許す)
// - 会議: 会議を無くす (緊急ボタンも死体の通報も。押す側で止め、ホストも断る)・スキップできない・
//   投票しなかった人は自分に入れた扱い (MeetingVotes)
// - タスク: タスクで勝てなくする (いつも / クルーが全員死んだ時だけ)
// - 終わり方: 人数 (キル・追放) やサボタージュで勝ち負けを決めない・死んでも生き返る (タブの終わりの組)
[Settings(Tab.General, "GameRules.Title", order: -55)]
public static class GameRules
{
    public static readonly BoolOpt EveryoneVents = new("GameRules.EveryoneVents", false) { OffTab = true };
    public static readonly BoolOpt NoMeetings = new("GameRules.NoMeetings", false) { OffTab = true };
    public static readonly BoolOpt NoSkip = new("GameRules.NoSkip", false) { OffTab = true };
    public static readonly BoolOpt SelfVoteIfNone = new("GameRules.SelfVoteIfNone", false) { OffTab = true };
    // 会議の頭に生きている人の陣営ごとの人数を出す (TeamCount)
    public static readonly BoolOpt TeamCountInMeeting = new("GameRules.TeamCountInMeeting", true) { OffTab = true };
    public static readonly ChoiceOpt TaskWin = new("GameRules.TaskWin", 0,
        new Text("GameRules.TaskWinOn"), new Text("GameRules.TaskWinNever"), new Text("GameRules.TaskWinNotIfCrewDead")) { OffTab = true };

    // 試合の終わり方を止める (ホストの終わりの判定で見る)。タスクの勝ちは上の TaskWin
    public static readonly BoolOpt NoCountWin = new("GameRules.NoCountWin", false) { OffTab = true };
    public static readonly BoolOpt NoSabotageWin = new("GameRules.NoSabotageWin", false) { OffTab = true };
    // 死んでも数秒で生き返る (ホストが生き返らせる・Respawn)
    public static readonly BoolOpt Respawn = new("GameRules.Respawn", false) { OffTab = true };
    public static readonly IntOpt RespawnSeconds = new("GameRules.RespawnSeconds", 5, 1, 60, 1, "s") { OffTab = true, Parent = Respawn };

    internal static readonly Opt[] EndRows = { NoCountWin, NoSabotageWin, Respawn, RespawnSeconds };

    // 本編の終わりの判定の代わりに MRP の判定で見る必要があるルールが入っているか
    internal static bool EndRuleOn => TaskWin.Value != 0 || NoCountWin || NoSabotageWin;

    // 会議が無いか (設定か、サドンデスの間か、深淵の儀式の間か、化物との戦いで会議を使い切った後)
    internal static bool MeetingsOff => NoMeetings || SuddenDeath.Active || Roles.Impostor.Abyss.RiteOn || Flight.FilmKit.On || Flight.Voyage.On || (Flight.Battle.Active && !Flight.BattleMeeting.Allowed);

    // 緊急ボタンが使えないか (化物との戦いの間は、通報より先にボタンの回数が尽きる)
    internal static bool ButtonOff => MeetingsOff || (Flight.Battle.Active && !Flight.BattleMeeting.ButtonAllowed);

    // 会議を止めていた間に隠した通報のボタンを戻す (生きていて会議ありの試合なら)
    internal static void ShowReport()
    {
        var lp = PlayerControl.LocalPlayer;
        var hud = Vanilla.Hud;
        if (!ShipStatus.Instance || MeetingsOff || MeetingHud.Instance) return;
        // 止まる直前に押した通報はホストが捨てている。手元の「通報済み」の印だけが残らないように外す
        foreach (var body in UnityEngine.Object.FindObjectsOfType<DeadBody>())
            if (body && body.Reported && !Roles.PortKit.Dissolved(body)) body.Reported = false;
        if (hud && hud.ReportButton && lp && lp.Data != null && !lp.Data.IsDead && !Flight.Arena.Active)
            hud.ReportButton.gameObject.SetActive(true);
    }

    // タスクで勝つのを止めているか (ホストの終わりの判定で見る)。サドンデスではいつも止める。
    // 化物との戦いの間は、タスクは化物を弱らせる物になる (全部済んでいれば、化物を落とした後の判定で勝つ)
    internal static bool TaskWinBlocked()
    {
        if (SuddenDeath.Active || Flight.Battle.Active || Flight.FilmKit.On || Flight.Voyage.On) return true;
        switch (TaskWin.Value)
        {
            case 1: return true;
            case 2: return !AnyCrewAlive();
            default: return false;
        }
    }

    private static bool AnyCrewAlive()
    {
        var gd = GameData.Instance;
        if (!gd) return true;
        var all = gd.AllPlayers;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p == null || p.Disconnected || (p.IsDead && !Roles.Captive.Is(p.PlayerId))) continue; // 囚われの人は戻るので生きている扱い
            if (p.Role && p.Role.IsImpostor) continue;
            // クルーとして勝たない人 (第三陣営・マッドメイト・ジャッカルフレンズ・化物の眷属) だけが残っても、クルーは全滅
            if (RoleState.Of(p.PlayerId) is { } r && (r.Team != Team.Crew || r.WinsWithTeam != null || r.WinsWithFaction != null) || Flight.BattleKin.Is(p.PlayerId)) continue;
            return true;
        }
        return false;
    }

    // 自分の本編の役職にベントを許す (役職が付いた時)
    internal static void OnRoleSet(PlayerControl p)
    {
        if (p && Roles.RoleState.Of(p) is { CanVent: not null } mrp) { ApplyRoleVent(mrp); return; }
        if (!(EveryoneVents || SuddenDeath.Active && SuddenDeath.Vent) || !p || !p.AmOwner || p.Data == null) return;
        var role = p.Data.Role;
        if (!role || role.CanVent || RoleManager.IsGhostRole(role.Role)) return;
        role.CanVent = true;
        var hud = Vanilla.Hud;
        if (hud && hud.ImpostorVentButton && ShipStatus.Instance) hud.ImpostorVentButton.ToggleVisible(true);
    }

    // MRP の役職が決めたベントの可否を本編の役職へ写す (役職が付いた時と、本編の役職が後から届いた時)
    internal static void ApplyRoleVent(Roles.RoleBase mrp)
    {
        var p = mrp.Player;
        if (mrp.CanVent is not bool can || !p || p.Data == null) return;
        var role = p.Data.Role;
        if (!role || RoleManager.IsGhostRole(role.Role)) return;
        SetVent(p, role, can);
    }

    // ベントの可否を決めていた役職が試合の途中で外れた: 本編の役職の初めの値へ戻す (残すと、替わった後のクルーがベントに入れる)
    internal static void DropRoleVent(PlayerControl p)
    {
        var role = p && p.Data != null ? p.Data.Role : null;
        if (!role || RoleManager.IsGhostRole(role.Role)) return;
        bool can = role.IsImpostor;
        foreach (var r in RoleManager.Instance.AllRoles)
            if (r && r.Role == role.Role) { can = r.CanVent; break; }
        SetVent(p, role, can);
        OnRoleSet(p); // 全員がベントを使えるルール
    }

    private static void SetVent(PlayerControl p, RoleBehaviour role, bool can)
    {
        role.CanVent = can;
        if (!p.AmOwner) return;
        var hud = Vanilla.Hud;
        if (hud && hud.ImpostorVentButton && ShipStatus.Instance) hud.ImpostorVentButton.ToggleVisible(can && !p.Data.IsDead);
    }
}

[HarmonyPatch(typeof(RoleManager), nameof(RoleManager.SetRole))]
internal static class EveryoneVentsPatch
{
    public static void Postfix([HarmonyArgument(0)] PlayerControl targetPlayer)
    {
        try { GameRules.OnRoleSet(targetPlayer); }
        catch (Exception e) { Plugin.Logger.LogError($"everyone vents: {e}"); }
    }
}

// 本編のクルーの役職 (技術者のほか) は、CanVent が立っていてもベントを「使える物」に数えない (RoleBehaviour.CanUse が断る)。
// ベントを許した人の分は、本編の残りの条件 (掃除中・動ける・距離・壁) をここで見て通す
[HarmonyPatch(typeof(Vent), nameof(Vent.CanUse))]
internal static class CrewVentPatch
{
    public static void Postfix(Vent __instance, ref float __result, [HarmonyArgument(0)] NetworkedPlayerInfo pc,
        [HarmonyArgument(1)] ref bool canUse, [HarmonyArgument(2)] ref bool couldUse)
    {
        if (couldUse || pc == null || pc.IsDead || !Options.GameModeSwitch.IsNormal) return;
        var role = pc.Role;
        if (!role || !role.CanVent || role.IsImpostor || role.Role == AmongUs.GameOptions.RoleTypes.Engineer) return;
        var p = pc.Object;
        if (!p || !(p.CanMove || p.inVent)) return;
        bool inThis = p.inVent && Vent.currentVent && Vent.currentVent.Id == __instance.Id;
        if (!inThis && p.MustCleanVent(__instance.Id)) return;
        var ship = ShipStatus.Instance;
        if (ship && ship.Systems.TryGetValue(SystemTypes.Ventilation, out var sys))
        {
            var vs = sys.TryCast<VentilationSystem>();
            if (vs != null && vs.IsVentCurrentlyBeingCleaned(__instance.Id)) return;
        }
        couldUse = true;
        UnityEngine.Vector2 from = p.Collider.bounds.center, at = __instance.transform.position;
        __result = UnityEngine.Vector2.Distance(from, at);
        canUse = __result <= __instance.UsableDistance && !PhysicsHelpers.AnythingBetween(p.Collider, from, at, Constants.ShipOnlyMask, false);
    }
}

// 本編は HUD を出し直す時 (地図を閉じた時・会議の後) にベントのボタンをインポスターにしか出さない
[HarmonyPatch(typeof(HudManager), nameof(HudManager.SetHudActive), typeof(PlayerControl), typeof(RoleBehaviour), typeof(bool))]
internal static class CrewVentButtonPatch
{
    public static void Postfix(HudManager __instance, PlayerControl localPlayer, RoleBehaviour role, bool isActive)
    {
        if (!isActive || !role || !role.CanVent || role.IsImpostor || role.Role == AmongUs.GameOptions.RoleTypes.Engineer) return;
        if (!Options.GameModeSwitch.IsNormal || !ShipStatus.Instance || !localPlayer || localPlayer.Data == null || localPlayer.Data.IsDead) return;
        if (__instance.ImpostorVentButton) __instance.ImpostorVentButton.ToggleVisible(true);
    }
}

// タスクで勝てなくするルールの間と、配られたタスクが 1 つも無い試合 (クルーがいない) では、本編のタスクの勝ちの判定に「まだ」と答える
// (本編はタスクの総数 0 を「全部済んだ」と数える)。
// 本編は通報の時にもこれを見て、済んでいれば会議を開かずにタスクの勝ちで終わらせようとする (止めると会議が開けないまま残る)
[HarmonyPatch(typeof(GameManager), nameof(GameManager.CheckTaskCompletion))]
internal static class TaskWinRulePatch
{
    public static bool Prefix(ref bool __result)
    {
        if (!Options.GameModeSwitch.IsNormal) return true;
        var gd = GameData.Instance;
        if (!GameRules.TaskWinBlocked() && !(gd && gd.TotalTasks <= 0)) return true;
        __result = false;
        return false;
    }
}

// 会議を無くす: 緊急ボタンの画面はすぐ閉じる・通報は送らない (自分) / 受けない (ホスト)
[HarmonyPatch(typeof(EmergencyMinigame), nameof(EmergencyMinigame.Begin))]
internal static class NoMeetingsButtonPatch
{
    // 出撃前の会議では、替えたばかりの船の「始まって 15 秒は押せない」を待たせない (その間に船が見つかってしまう)
    public static void Prefix()
    {
        var ship = ShipStatus.Instance;
        if (!ship || !Flight.Battle.Active || !Flight.BattleMeeting.PreReady) return;
        if (ship.Timer < EmergencyMinigame.MinEmergencyTime) ship.Timer = EmergencyMinigame.MinEmergencyTime;
        ship.EmergencyCooldown = 0f;
    }

    public static void Postfix(EmergencyMinigame __instance)
    {
        if (!GameRules.ButtonOff || !ShipStatus.Instance) return;
        __instance.Close();
        if (Roles.Impostor.Abyss.RiteOn) Roles.PortKit.Notice(new Text("Abyss.NoMeeting").ToString());
        else if (Flight.Battle.Active && !GameRules.NoMeetings) Roles.PortKit.Notice(new Text(GameRules.MeetingsOff ? "Battle.Meeting.Spent" : "Battle.Meeting.ButtonSpent").ToString());
    }
}

[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.CmdReportDeadBody))]
internal static class NoMeetingsReportPatch
{
    public static bool Prefix(NetworkedPlayerInfo __0)
    {
        if (!(__0 == null ? GameRules.ButtonOff : GameRules.MeetingsOff) || !ShipStatus.Instance) return true;
        // 本編は死体を押した時に、送る前から「通報済み」の印を付ける。止めた分は外して、会議が戻った後に通報できるようにする
        if (__0 != null)
            foreach (var body in UnityEngine.Object.FindObjectsOfType<DeadBody>())
                if (body && body.ParentId == __0.PlayerId) body.Reported = false;
        return false;
    }
}

[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.ReportDeadBody))]
internal static class NoMeetingsHostPatch
{
    public static bool Prefix(NetworkedPlayerInfo __0) => !((__0 == null ? GameRules.ButtonOff : GameRules.MeetingsOff) && ShipStatus.Instance && AmongUsClient.Instance.AmHost);
}

// 通報のボタンを出さない (HUD を出し入れした時。本編は両方の入口から出し直す)
[HarmonyPatch(typeof(HudManager))]
internal static class NoMeetingsHudPatch
{
    [HarmonyPatch(nameof(HudManager.SetHudActive), typeof(PlayerControl), typeof(RoleBehaviour), typeof(bool)), HarmonyPostfix]
    public static void Full(HudManager __instance) => Hide(__instance);

    [HarmonyPatch(nameof(HudManager.SetHudActive), typeof(bool)), HarmonyPostfix]
    public static void Short(HudManager __instance) => Hide(__instance);

    // 本編が後から出し直すことがある (役職が届いた時など) ので、毎 FixedUpdate も見る
    internal static void Tick()
    {
        if (!GameRules.MeetingsOff) return; // 会議ありの間はボタンを読まない
        var hud = Vanilla.Hud;
        if (hud && hud.ReportButton && hud.ReportButton.gameObject.activeSelf) Hide(hud);
    }

    private static void Hide(HudManager hud)
    {
        if (GameRules.MeetingsOff && ShipStatus.Instance && hud.ReportButton) hud.ReportButton.gameObject.SetActive(false);
    }
}
