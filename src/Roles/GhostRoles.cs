using System.Linq;
using HarmonyLib;

namespace MoreRolesPlus.Roles;

// 幽霊役職 (AddonBase.Ghost) を、死んだ人にホストが付ける。1 人に 1 つまで。
// 出現率を引き、人数の上限 (その試合で付いた数) と付く陣営を見る
internal static class GhostRoles
{
    internal static void Init()
    {
        Events<PlayerMurderedEvent>.Subscribe(e => OnDeath(e.Target), Lifespan.Forever, owner: "GhostRoles");
        Events<PlayerExiledEvent>.Subscribe(e => OnDeath(e.Player), Lifespan.Forever, owner: "GhostRoles");
        // 船外へ吸い出された人は、倒された出来事も追放の出来事も起きない
        Events<TerrainKilledEvent>.Subscribe(e => { if (e.Kind == MatchLog.Kind.Spaced) OnDeath(e.Target); }, Lifespan.Forever, owner: "GhostRoles");
    }

    // 幽霊役職の出る試合か (役職もアドオンも配られていない試合でも、倒れた人に付ける)
    internal static bool On => Options.Registry.Addons.Any(a => a.Ghost && a.Chance > 0);

    private static void OnDeath(PlayerControl dead)
    {
        if (!dead || !AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
        byte id = dead.PlayerId;
        PortKit.After(0.5f, () => Give(id));
    }

    private static void Give(byte id)
    {
        if (TimeRewind.Playing) { PortKit.After(0.5f, () => Give(id)); return; } // 生き返るかが決まってから
        var p = PortKit.ById(id);
        if (!p || p.Data == null || !p.Data.IsDead || p.Data.Disconnected || Captive.Is(id)) return; // 囚われの人は死んでいない
        var role = PortKit.RoleOrPlain(p);
        if (role == null) return;
        // 化物の取引に応じた眷属は、役職を替えずにインポスターと勝つので、陣営をマッドメイトとして見る
        var team = role.Team == Team.Crew && PortKit.IsMad(p) ? Team.Madmate : role.Team;
        if (RoleState.AddonsOf(id).Any(a => a.Ghost)) return;
        var pool = Options.Registry.Addons.Where(a => a.Ghost && a.Chance > 0).ToList();
        foreach (var ap in pool.OrderBy(_ => UnityEngine.Random.value))
        {
            int have = RoleState.AllAddons.Count(a => a.GetType() == ap.GetType());
            if (have >= ap.Count.Value) continue;
            if (!ap.CanAttach(team, role)) continue;
            if (UnityEngine.Random.Range(0, 100) >= ap.Chance) continue;
            // 能力のボタンは役職が持つので、役職の付かなかった人には先に素のクルーの役職を付ける (無いと「救う」が出ない)
            if (RoleState.Of(p) == null) RoleState.Change(p, role);
            RoleState.AddAddon(p, ap);
            return;
        }
    }
}

// 本編の幽霊役職 (守護天使・インフルエンサー) は、クルーとして勝つ人だけに付ける。
// 本編の抽選はインポスターかどうかしか見ないので、クルーの体を持つ第三陣営・マッドメイト・第三陣営と勝つ役職にも当たり、人数の枠も使う
[HarmonyPatch(typeof(RoleManager), nameof(RoleManager.AssignRoleOnDeath))]
internal static class CrewGhostRolePatch
{
    public static void Prefix([HarmonyArgument(0)] PlayerControl player, [HarmonyArgument(1)] ref bool specialRolesAllowed)
    {
        if (PortKit.IsNeutral(player) || PortKit.IsMad(player) || PortKit.IsFriend(player)) specialRolesAllowed = false;
    }
}
