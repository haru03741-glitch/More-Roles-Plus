// Ported from https://github.com/ykundesu/SuperNewRoles SuperNewRoles/Roles/Neutral/Jackal.cs, Roles/Ability/JSidekickAbility.cs (GPL-3.0)
using System.Collections.Generic;
using MoreRolesPlus.Options;

namespace MoreRolesPlus.Roles.Neutral;

// ジャッカル (第三陣営・キル役): キルボタンを持ち、ジャッカルの仲間だけが残れば勝ち。
// 1 度だけ近くの人を仲間にできる。仲間の種類 (サイドキック / ジャッカルフレンズ) は設定で選ぶ。
// キルの待ち時間・視界・キルの距離は第三陣営のキル役の共通設定 (待ち時間だけは、設定でジャッカルだけの秒にできる)
public sealed class Jackal : RoleBase
{
    public const string Pack = "Jackal";
    public const string PackColor = "#00B4EB";

    public override Team BaseTeam => Team.Neutral;
    public override string Color => PackColor;
    public override Text Name => new("Jackal.Name");
    public override string Reading => "じゃっかる";
    public override Text Blurb => new("Jackal.Blurb");
    public override string Origin => "TOR";
    public override HelpSection[] HelpSections => new HelpSection[] { new("Jackal.Kill"), new("Jackal.Sidekick", "snr_sidekick") };
    public override bool IsKiller => true;
    public override string Faction => Pack;

    public static readonly BoolOpt OwnKillCooldown = new("Jackal.OwnKillCooldown", false);
    public static readonly FloatOpt KillCooldown = new("Jackal.KillCooldown", 30f, 2.5f, 60f, 2.5f, "s") { When = () => OwnKillCooldown };
    public static readonly BoolOpt Vent = new("Jackal.CanVent", true);
    public static readonly BoolOpt CanSidekick = new("Jackal.CanSidekick", true);
    public static readonly FloatOpt SidekickCooldown = new("Jackal.SidekickCooldown", 30f, 0f, 120f, 2.5f, "s") { When = () => CanSidekick };
    // 原作の JackalSidekickType (既定はサイドキック)。波動砲サイドキックは作らない
    public static readonly ChoiceOpt SidekickKind = new("Jackal.SidekickKind", 0, new Text("Jackal.SidekickKind.Sidekick"), new Text("Jackal.SidekickKind.Friends")) { When = () => CanSidekick };
    public static readonly BoolOpt Infinite = new("Jackal.Infinite", true) { When = () => CanSidekick };

    // サイドキックから上がったジャッカル (Infinite でなければもう仲間を作れない)。全員の端末で同じように付ける
    internal static readonly HashSet<byte> Promoted = new();

    public override bool? CanVent => Vent;

    public override void ModifyKillCooldown(ref float seconds)
    {
        if (OwnKillCooldown) seconds = KillCooldown;
    }

    public override void OnAssigned()
    {
        if (!CanSidekick || (Promoted.Contains(PlayerId) && !Infinite)) return;
        AddAbility(new Ability(new Text("Jackal.Sidekick"), "snr_sidekick")
        {
            Target = AbilityTarget.Player,
            Cooldown = () => SidekickCooldown,
            MaxUses = () => 1,
            CanTarget = (_, t) => !InPack(t),
            OnUsed = (_, target) =>
            {
                if (!AmongUsClient.Instance.AmHost) return;
                if (SidekickKind.Value == 1) RoleState.Change(target, RoleState.Proto<JackalFriends>());
                else RoleState.Change(target, RoleState.Proto<Sidekick>());
            },
        });
    }

    // ジャッカルとサイドキック。原作の IsJackalTeam で、ジャッカルフレンズは入らない
    // (ジャッカルはフレンズを倒せるし仲間にもできる。ジャッカルからはフレンズは分からない)
    public static bool InPack(PlayerControl p) => RoleState.Of(p) is { } r && r.Faction == Pack;

    // ジャッカルが仲間を倒すキルは通さない
    [HostOnly]
    private void OnBeforeMurder(BeforeMurderEvent e)
    {
        if (e.Canceled || !e.Killer || e.Killer.PlayerId != PlayerId || e.Target.PlayerId == PlayerId) return;
        if (InPack(e.Target)) e.Cancel("jackal pack");
    }

    public override string NameMark(PlayerControl seen) =>
        seen.PlayerId != PlayerId && InPack(seen) ? $"<color={PackColor}>◆</color>" : null;

    // 全員の端末で: 上がった印を付ける。倒れた出来事の中で付けると、ホストでは倒れた知らせより先に役職の知らせが出るので、
    // ほかの端末では印の無いまま OnAssigned が走り、使えないボタンが出る
    internal static void NotePromoted(byte up)
    {
        if (Promoted.Count == 0) RoleState.Match.OnRelease(Promoted.Clear);
        if (Promoted.Add(up)) Rewind.Undo(_ => Promoted.Remove(up));
    }

    // 生きているジャッカルがいなければ、生きているサイドキックをジャッカルに上げる (決めて配るのはホスト)
    internal static void PromoteIfLeaderless()
    {
        if (!AmongUsClient.Instance.AmHost) return;
        foreach (var r in RoleState.All)
            if (r is Jackal && PortKit.Counted(r.Player)) return; // 囚われのジャッカルは戻るので、いる扱い
        foreach (var r in RoleState.All)
        {
            if (r is not Sidekick || !PortKit.Alive(r.Player)) continue;
            RoleState.Change(r.Player, RoleState.Proto<Jackal>());
            return; // 上げるのは 1 人だけ
        }
    }
}
