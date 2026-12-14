namespace MoreRolesPlus.Roles;

// 棺の出入りの絵の並び (道具が書き出す。手で書き換えない): 絵の名前・列・行・コマ数・足元の点 (左下からの割合)
internal static partial class CoffinRide
{
    private const int Ppu = 225;
    private static readonly (string, int, int, int, float, float)[] Table =
    {
        ("abyss_ride_in", 8, 5, 37, 0.4105f, 0.2931f),
        ("abyss_ride_in_f", 5, 2, 10, 0.4488f, 0.2701f),
        ("abyss_ride_out", 8, 3, 24, 0.5025f, 0.3503f),
        ("abyss_ride_out_f", 7, 3, 19, 0.4419f, 0.4739f),
    };
}
