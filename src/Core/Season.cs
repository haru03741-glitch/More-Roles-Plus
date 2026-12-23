namespace MoreRolesPlus.Core;

// シーズンの間だけの物の入り切り。シーズンが変わったらここだけを直す
internal static class Season
{
    // シーズン 1: ロビーは飛んでいる船ではなく、スケルドの格納庫に停まっている小さな船
    internal static readonly bool LobbyInHangar = true;
}
