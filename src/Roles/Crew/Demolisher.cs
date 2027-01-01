using MoreRolesPlus.Options;
using MoreRolesPlus.Terrain;

namespace MoreRolesPlus.Roles.Crew;

// 見本の役職 (クルー・能力ボタン): ハンマーで向いている方向の壁を叩いて壊す
public sealed class Demolisher : RoleBase
{
    public override Team BaseTeam => Team.Crew;
    public override string Color => "#C9873A";
    public override bool OnAthanasios => false; // 飛行船の壁はまだ壊れない
    public override Text Name => new("Demolisher.Name");
    public override string Reading => "かいたいや";
    public override Text Blurb => new("Demolisher.Blurb");
    public override HelpSection[] HelpSections => new HelpSection[] { new("Demolisher.Hammer", "hammer") };

    public static readonly FloatOpt SmashCooldown = new("Demolisher.SmashCooldown", 20f, 2.5f, 60f, 2.5f, "s");
    public static readonly IntOpt SmashUses = new("Demolisher.SmashUses", 5, 0, 20);

    private const float Force = 0.5f;

    // ホストが客の叩く依頼を確かめる時も、ボタンと同じ待ち時間で見る
    public override TerrainPermit TerrainPermit => TerrainPermit.None.WithHammer(cooldown: SmashCooldown);

    public override void OnAssigned()
    {
        AddAbility(new Ability(new Text("Demolisher.Hammer"), "hammer")
        {
            Cooldown = () => SmashCooldown,
            MaxUses = () => SmashUses,
            OnUse = Smash,
        });
    }

    private static bool Smash()
    {
        var res = TerrainApi.Hammer(Force);
        if (!res.Ok)
        {
            Plugin.Logger.LogInfo($"Demolisher: {res.Why}");
            // 振った姿は出るが壊れない時は、なぜ壊れないかを画面にも出す (回数と待ち時間は使わない)
            if (res.Why == new Text("HammerSwing.OuterWall") || res.Why == new Text("HammerSwing.NoWallThatWay"))
            {
                var hud = Vanilla.Hud;
                if (hud && hud.Notifier) hud.Notifier.AddDisconnectMessage(res.Why);
            }
        }
        return res.Ok;
    }
}
