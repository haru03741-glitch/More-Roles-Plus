using System;
using HarmonyLib;

namespace MoreRolesPlus.Rules;

// 試合のルールの入口: 船ができた時・毎 tick・会議が終わって歩けるようになった時
internal static class RulesHooks
{
    private static bool _meeting;
    private static int _quiet;
    private const int QuietTicks = 10; // 会議の画面と追放の演出が両方消えてから 0.2 秒 (入れ替わりの隙間を拾わない)

    internal static void OnShipStart()
    {
        _meeting = false;
        Net.SlowStart.Drop(); // 船が出たので、先に読み込んだ分は手放す (選ぶ画面などが同じ船を読み込む前に)
        MapRules.ShipMap = MapRules.MapId;
        Run("devices", Devices.OnShipStart);
        Run("sabotage rules", SabotageRules.OnShipStart);
        Run("map gimmicks", MapGimmicks.OnShipStart);
        Run("select spawn", SelectSpawn.OnShipStart);
        Run("first kill shield", VanillaTweaks.OnShipStart);
    }

    internal static void OnMeeting()
    {
        _meeting = true;
        _quiet = 0;
        Run("first kill shield", VanillaTweaks.OnMeeting);
    }

    // FixedUpdate
    internal static void Tick()
    {
        RandomSpawn.Tick();
        RandomSpawn.TickAirship();
        SelectSpawn.Tick();
        Net.SlowStart.Tick();
        Flight.ShipSwap.Tick();
        Flight.Voyage.Tick();
        MapGimmicks.Tick();
        NoMeetingsHudPatch.Tick();
        if (!_meeting) return;
        if (MeetingHud.Instance || ExileController.Instance) { _quiet = 0; return; }
        if (++_quiet < QuietTicks) return;
        _meeting = false;
        if (!ShipStatus.Instance) return;
        // 化物との戦いの間の会議は、自分で全員を元の所へ戻す
        if (!Flight.Battle.Active)
        {
            Run("random spawn", RandomSpawn.AfterMeeting);
            Run("select spawn", SelectSpawn.AfterMeeting);
        }
        Run("sky gates", Maps.SkyGates.AfterMeeting);
        if (!Flight.ShipSwap.Active) Run("map gimmicks", MapGimmicks.AfterMeeting); // 替えたスケルドに元のマップの設定を掛けない
    }

    private static void Run(string what, Action a)
    {
        try { a(); }
        catch (Exception e) { Plugin.Logger.LogError($"{what}: {e}"); }
    }
}

[HarmonyPatch(typeof(ShipStatus), nameof(ShipStatus.Start))]
internal static class RulesShipStartPatch
{
    // 化物との戦いのために試合の途中で替えたスケルドの Start は試合の始めではない
    // (走らせると初キルの盾が外れ、止めた端末の一覧がスケルドの端末で作り直されて、戻った後に元のマップの端末が使える)
    public static void Postfix()
    {
        if (Flight.ShipSwap.Active) return;
        RulesHooks.OnShipStart();
    }
}

[HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Start))]
internal static class RulesMeetingPatch
{
    public static void Postfix() => RulesHooks.OnMeeting();
}
