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
}
