using MoreRolesPlus.Roles;

namespace MoreRolesPlus.Rules;

// 会議の頭に、生きている人の陣営ごとの人数を自分の画面へ出す (GameRules の行)。
// 陣営は試合の始まりに配られた時の物で数える。途中で陣営が変わる人 (サイドキック・化物の眷属など) を
// 今の陣営で数えると、変わった直後の会議で人数が動いて誰が変わったかがすぐ分かるため。
// 役職は全員の端末が知っているので、各端末が手元で数える (送る物は無い)
internal static class TeamCount
{
    private enum Side : byte { Unknown, Crew, Madmate, Impostor, Neutral }

    private static readonly Side[] Dealt = new Side[256];

    // RoleState.Assign から: 試合で最初に付いた役職の陣営だけを覚える (役職の入れ替えも Assign を通るので、2 回目からは無視)
    internal static void Record(byte playerId, RoleBase role)
    {
        if (Dealt[playerId] != Side.Unknown || role == null) return;
        Dealt[playerId] = SideOf(role);
    }

    internal static void Clear() => System.Array.Clear(Dealt, 0, Dealt.Length);

    private static Side SideOf(RoleBase role)
    {
        var team = role.Team;
        if (team == Team.Impostor) return Side.Impostor;
        if (team == Team.Neutral || role.WinsWithFaction != null) return Side.Neutral;
        if (team == Team.Madmate || role.WinsWithTeam == Team.Impostor) return Side.Madmate;
        return Side.Crew;
    }

    internal static void OnMeetingStart()
    {
        if (!GameRules.TeamCountInMeeting || !GameData.Instance) return;
        int crew = 0, mad = 0, imp = 0, neutral = 0;
        var all = GameData.Instance.AllPlayers;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            // 囚われの人は後で戻るので、人数の勝敗と同じく生きている人として数える
            if (p == null || p.Disconnected || (p.IsDead && !Captive.Is(p.PlayerId))) continue;
            var side = Dealt[p.PlayerId];
            // 役職が配られていない試合は本編の役で
            if (side == Side.Unknown) side = p.Role && p.Role.IsImpostor ? Side.Impostor : Side.Crew;
            switch (side)
            {
                case Side.Impostor: imp++; break;
                case Side.Madmate: mad++; break;
                case Side.Neutral: neutral++; break;
                default: crew++; break;
            }
        }
        PortKit.Notice(new Text("TeamCount.Line").With("crew", crew).With("mad", mad).With("imp", imp).With("neutral", neutral).ToString());
    }
}
