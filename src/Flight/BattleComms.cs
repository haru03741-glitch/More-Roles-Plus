using MoreRolesPlus.Roles;

namespace MoreRolesPlus.Flight;

// 化物との戦いの間の通信のサボタージュ: 起こせる (原子炉と酸素は化物の根が絡みついて起こせない)。
// 通信が落ちている間、席の人の画面は照準の補助 (遠くて弾が効きにくい合図) が消えて照準がまたたき、
// タスクの棒の場所の化物の耐久の棒が止まる (当たったかが分からない)。本編の通信のサボタージュがタスクの棒を止めるのと同じ型
internal static class BattleComms
{
    private static bool _down;

    // 通信が落ちていて、戦いの最中
    internal static bool Down => _down && Battle.Active;

    // 0.1 秒ごと (戦いの間・Battle.Tick から)
    internal static void Tick()
    {
        bool d = CommsActive();
        if (d == _down) return;
        _down = d;
        if (d && Battle.LocalSeated) PortKit.Notice(new Text("Battle.CommsDown"));
    }

    internal static void Reset() => _down = false;

    internal static string Stat() => $"comms(down={Down} blinks={Arena.CommsBlinks} bar={FlightHijack.Shown:0.00})";

    private static bool CommsActive()
    {
        var ship = ShipStatus.Instance;
        if (!ship || !ship.Systems.TryGetValue(SystemTypes.Comms, out var sys) || sys == null) return false;
        var hud = sys.TryCast<HudOverrideSystemType>();
        if (hud != null) return hud.IsActive;
        var hq = sys.TryCast<HqHudSystemType>();
        return hq != null && hq.IsActive;
    }
}
