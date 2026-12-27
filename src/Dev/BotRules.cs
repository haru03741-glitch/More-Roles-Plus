using MoreRolesPlus.Flight;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Rules;

namespace MoreRolesPlus.Dev;

// ボットに本物の人と同じ決まりを守らせる確かめ。
// 人は会議の画面・ボタン・CanMove で止められるが、ボットの行動はホストが直に送るのでどれも通らない。送る前にここで聞く
internal static class BotRules
{
    internal const byte Skip = 253;

    // ---- 会議 ----

    // 人を選ばないボットの票。スキップできない設定では自分に入れる
    // (入れないと時間切れまで会議が終わらず、ほかの人に入れると勝手に追い出してしまう)
    internal static byte PassVote(PlayerControl bot) => GameRules.NoSkip ? bot.PlayerId : Skip;

    // 今、票を入れられるか (入れ終えた人・名札が死んでいる人・会議に出ていない人は入れられない)
    internal static bool CanVote(MeetingHud hud, PlayerControl bot)
    {
        if (!PortKit.Alive(bot) || bot == DummyPilot.Voter || BattleMeeting.Absent(bot.PlayerId)) return false;
        foreach (var pva in hud.playerStates)
            if (pva && pva.PlayerId.Value == bot.PlayerId) return !pva.AmDead && !pva.DidVote;
        return false;
    }

    // ---- 動ける・狙える ----

    // 人なら体が動かない間か。動けない印 (CanMove) は本人の端末にしか付かないので、持ち主のいないボットは出来事の側から見る
    internal static bool Held(PlayerControl bot)
    {
        byte id = bot.PlayerId;
        return Dummy.Held(id) || FilmKit.On                                    // 全員に映像を見せている
            || DuelTumble.Down(id)                                             // 吹っ飛ばされた・倒れている
            || ChickenFx.BotFrozen(id)                                         // 怖くて震えている・発作
            || Terrain.CrewGrip.Clinging(id) || Terrain.CrewGrip.Flying(id)    // 外壁の穴の縁にしがみついている・吸い出された
            || Fx.CrewFlip.ClipOf(id) == "dodge"                               // 瓦礫を避けて伏せている
            || RoleState.Of(id) is Roles.Impostor.Abyss { Planted: true };     // 儀式の間と、化物になっている間の抜け殻
    }

    // 「立っているだけ」のボットか。能力を試す的なので、止まっていると死ぬ・時間切れで死ぬといった役職の決まりは掛けない
    internal static bool Idle(byte id) => BotPlay.Current == BotPlay.Mode.Stand && BotPlay.Handles(id);

    // 自分の意思で歩ける時か (湧く場所を選ぶ間は人も動けない)
    internal static bool CanStir(PlayerControl bot) =>
        !Held(bot) && bot.CanMove && !bot.inVent && (!BotPlay.IsOurs(bot.PlayerId) || BotRound.Ready(bot.PlayerId));

    // 止まっていると死ぬ人か (台の前にいる間は数えない決まりなら、その間は止まってよい)
    internal static bool Restless(PlayerControl bot)
    {
        bool atConsole = DummyBrain.AtConsole(bot.PlayerId);
        if (RoleState.Of(bot) is Roles.Neutral.Tuna) return !atConsole;
        foreach (var a in RoleState.AddonsOf(bot.PlayerId))
            if (a is Roles.Addons.TunaMod) return !atConsole || Roles.Addons.TunaMod.CountInTask;
        return false;
    }

    // 味方と分かっている相手か (インポスター同士・同じ第三陣営・恋人)。人は名前の色や印で分かるので、狙いも投票もしない
    internal static bool Mates(PlayerControl a, PlayerControl b)
    {
        if (SuddenDeath.Active) return false; // 全員が敵
        if (PortKit.IsImpostor(a) && PortKit.IsImpostor(b)) return true;
        string faction = RoleState.Of(a)?.Faction;
        if (faction != null && faction == RoleState.Of(b)?.Faction) return true;
        return AddonGroups.PartnerOf(a.PlayerId) == b.PlayerId;
    }

    // 近くにいれば見える、味方でない人か
    internal static bool Foe(PlayerControl bot, PlayerControl p) =>
        p && p != bot && PortKit.Alive(p) && !p.inVent && !Mates(bot, p);

    // そのボットの立場の人から見えない相手か (透明・インポスター以外から見えない役職やアドオン)
    internal static bool Unseen(PlayerControl bot, PlayerControl p) =>
        Cloak.IsOn(p.PlayerId) || (UchuKit.Hidden.IsOn(p.PlayerId) && !PortKit.IsImpostor(bot));

    // 人のキルボタンや能力ボタンで狙える相手か (距離と壁は別に見る)
    internal static bool CanAim(PlayerControl bot, PlayerControl p) => Foe(bot, p) && !p.inMovingPlat && !Unseen(bot, p);

    // ---- タスク ----

    // その部屋の台が根で塞がれていて使えないか (Console.CanUse で人を止めているのと同じ)
    internal static bool RoomShut(SystemTypes room) => SiteRoots.Blocks(room) || BattleBlight.BlocksRoom(room);
}
