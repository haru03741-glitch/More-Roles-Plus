using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;

namespace MoreRolesPlus.Fx;

// エモートを出せない人の判定。手に物を持っている・ほかの動作の途中の人は出せず、出している間にそうなったら終わる。
// 判定は全員の端末で同じ物 (役職の状態・出ている武器・体を動かしている演出) を見る
internal static class EmoteGate
{
    internal static bool Busy(PlayerControl p) => !p || Moving(p) || Holding(p) || Acting(p);

    // 本編が体を運ぶ動作の途中 (体の絵も本編が替えるので、始まったらすぐ譲る)
    internal static bool Moving(PlayerControl p) => p.inVent || p.walkingToVent || p.onLadder || p.inMovingPlat;

    // 体が見えていない人 (透明・本編のファントムの消えた姿)。手や影や音だけが出ると居場所が分かる
    internal static bool Unseen(PlayerControl p) => !p.Visible || Faded(p);

    private static bool Faded(PlayerControl p)
    {
        if (p.shouldAppearInvisible) return true;
        var form = p.cosmetics ? p.cosmetics.currentBodySprite : null;
        var body = form != null ? form.BodySprite : null;
        return !body || body.color.a < 0.5f;
    }

    // 手に物 (武器・道具・人) を持っている
    private static bool Holding(PlayerControl p)
    {
        byte id = p.PlayerId;
        if (HammerSwing.Swinging(id) || KunaiHand.Out(p) || GatlingFx.Out(p) || NovaFx.Out(p) || Rescue.Hauling(id)) return true;
        return RoleState.Of(id) switch
        {
            Roles.Neutral.Samurai { Drawn: true } => true,
            Roles.Neutral.RaccoonBase r => r.Grabbed != 255,
            Roles.Impostor.RocketLauncher l => l.Loaded,
            Roles.Impostor.RemoteController { IsOperating: true } => true,
            _ => false,
        };
    }

    // ほかの動作の途中 (体の絵を別の物が動かしている・本編の動作の途中・運ばれている・泳いでいる)
    private static bool Acting(PlayerControl p)
    {
        byte id = p.PlayerId;
        if (p.petting || p.shapeshifting || p.isKilling || Faded(p)) return true;
        if (CrewFlip.IsPlaying(id) || PullFree.Holds(id) || DrownFx.Sinking(id) || Overgrowth.Has(id)) return true;
        if (CrewBrace.Posed(id) || CrewGrip.Flying(id) || CrewGrip.Clinging(id) || CrewSwim.IsSwimming(p)) return true;
        if (ImpostorMaw.Playing(id) || CoffinRide.Busy(id) || DuelTumble.Posing(id) || DuelShade.On(id) || RocketCannon.Posing(id) || TerrainDeath.IsDying(id)) return true;
        if (PortKit.InHands(p) || Flight.Battle.Fixed(id)) return true;
        // 自分だけが知っている物: 作業・狙い・能力の画面
        return p.AmOwner && (Minigame.Instance || Placement.Aiming || CrewGrip.Active);
    }
}
