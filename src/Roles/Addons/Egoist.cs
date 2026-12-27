// Ported from https://github.com/TeamUchuaddon/UchuAddon UchuAddon/Scripts/Role/Modifier/Egoist.cs (role idea and logic)
// The role is credited by UchuAddon to Town Of Us Mira (TOU-Mira)
namespace MoreRolesPlus.Roles.Addons;

// エゴイスト (アドオン・クルーだけ): クルーが負ければ勝ち、クルーが勝つと負ける。タスクはクルーの勝ちに数えない
public sealed class Egoist : AddonBase
{
    public override string Color => "#AA20C9";
    public override Text Name => new("Egoist.Name");
    public override string Reading => "えごいすと";
    public override Text Blurb => new("Egoist.Blurb");
    public override string Origin => "TOUMira";

    protected internal override bool DefaultOnImpostor => false;
    protected internal override bool DefaultOnMadmate => false;
    protected internal override bool DefaultOnNeutral => false;

    // クルーにだけ付く。試合の途中で別の陣営へ移ったら外れる
    public override bool CanAttach(Team team, RoleBase role) => team == Team.Crew && CrewWins(role) && base.CanAttach(team, role);
    public override bool StaysWith(RoleBase role) => CrewWins(role);

    public override bool AffectsWin => true;
    public override bool TasksCount => false;

    private static bool CrewWon(GameResult r) => r.Team == Team.Crew;

    // 化物の眷属になった人はインポスターとだけ勝つ (役職は替わらないので、ここで見る)
    public override bool AlsoWins(GameResult r) => !r.Draw && !CrewWon(r) && !Flight.BattleKin.Is(PlayerId);
    public override bool LosesWin(GameResult r) => CrewWon(r);
}
