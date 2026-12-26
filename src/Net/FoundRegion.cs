using HarmonyLib;

namespace MoreRolesPlus.Net;

// 本編は部屋コードを、選んでいる地域から順に全部の地域で探し、終わると見つかった所に関係なく元の地域を選び直す。
// そのままつなぐと「今の地域」と実際の接続先が食い違う: MRP のサーバーを選んだまま公式の部屋に入ると、認証を省いて公式に切られ、
// 部屋の中の判定 (公式か・MRP のサーバーか) も逆になる。
// つなぐ直前に見つかった地域を選び、メインメニューへ戻ったら元の地域へ戻す
[HarmonyPatch]
internal static class FoundRegion
{
    private const int CheckMs = 1000;
    private static IRegionInfo _home;    // 探し始めた時に選んでいた地域
    private static IRegionInfo _tried;   // 元の地域のほかで最後に探した所 (見つかった時はここ)
    private static bool _searching;
    private static int _homeCount;
    private static int _gameId;
    private static IRegionInfo _return;  // メインメニューで戻す地域
    private static string _joined;
    private static long _checkAt;

    private static bool _switching;

    internal static bool Away => _return != null;

    // 利用者が選んだのでなく、検索や入る時の切り替えで地域が変わっている間
    internal static bool Passing => _searching || _switching;

    [HarmonyPatch(typeof(HttpMatchmakerManager), nameof(HttpMatchmakerManager.CoFindGameInfo)), HarmonyPrefix]
    public static void Search(int gameId)
    {
        _home = ServerManager.Instance ? ServerManager.Instance.CurrentRegion : null;
        _tried = null;
        _homeCount = 0;
        _gameId = gameId;
        _searching = _home != null;
    }

    // 元の地域は最初に 1 回選ばれ、2 回目に選ばれた時が検索の終わり
    [HarmonyPatch(typeof(ServerManager), nameof(ServerManager.SetRegion)), HarmonyPostfix]
    public static void Tried(IRegionInfo region)
    {
        if (!_searching || region == null) return;
        NonceSkip.Mark(); // 返事の遅い地域があると、全部の地域を探し終わるまでに 1 回分の時間を超える
        if (region.Name != _home.Name) { _tried = region; return; }
        if (++_homeCount >= 2) _searching = false;
    }

    // 検索を通らない入り方。前の検索で見つからずに残った地域を使わない
    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.CoJoinOnlinePublicGame)), HarmonyPrefix]
    public static void JoinPublic() => _tried = null;

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.CoJoinOnlineGameFromCode)), HarmonyPrefix]
    public static void JoinFromCode() => _tried = null;

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.CoJoinOnlineGameDirect)), HarmonyPrefix]
    public static void Join(int gameId)
    {
        if (_tried == null || _searching || gameId != _gameId) return;
        var sm = ServerManager.Instance;
        if (!sm || sm.CurrentRegion == null || sm.CurrentRegion.Name == _tried.Name) return;
        _return ??= sm.CurrentRegion;
        _joined = _tried.Name;
        Switch(sm, _tried);
        Plugin.Logger.LogInfo($"found region: joining on {_joined} (was {_return.Name})");
    }

    // 部屋に入っている間・入る途中は busy。戻し終わったら true
    internal static bool TryReturn(System.Func<bool> busy)
    {
        long now = System.Environment.TickCount64;
        if (now < _checkAt) return false;
        _checkAt = now + CheckMs;
        if (busy()) return false;
        Return();
        return true;
    }

    internal static void Return()
    {
        var back = _return;
        _return = null;
        var sm = ServerManager.Instance;
        // 途中で利用者が別の地域を選んでいたら、そのままにする
        if (back == null || !sm || sm.CurrentRegion == null || sm.CurrentRegion.Name != _joined) return;
        Switch(sm, back);
        Plugin.Logger.LogInfo($"found region: back to {back.Name}");
    }

    private static void Switch(ServerManager sm, IRegionInfo region)
    {
        _switching = true;
        try { sm.SetRegion(region); }
        finally { _switching = false; }
    }
}
