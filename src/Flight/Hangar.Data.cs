using UnityEngine;

namespace MoreRolesPlus.Flight;

// 格納庫の寸法と、立っている物の表 (中心が原点・ゲームの単位)。絵の切り出しは hangar_props.png の画素 (左上から)
internal static partial class Hangar
{
    private const float L = -16.6f, R = 9f, B = -4f, T = 3.4f, WallTop = 5.599f;
    // 船の区画 (L〜SplitX) は奥の壁が遠くて高い。機械の通路は SplitX〜R
    private const float SplitX = -1.9f, BayT = 7.1f, BayTop = 11.336f;
    // 船の後ろの口: 真ん中・半分の幅・敷居・船室の奥・渡し板が床に付く所・口の高さ (絵の上の長さ)
    private const float HatchX = -9.07f, HatchHalf = 2.465f, SillY = -0.26f, CabinBack = 1.48f, RampFoot = -2.551f, HatchHigh = 1.88f;
    // 蓋が下りきるまでに伸びる割合 (床に付いた時の長さ ÷ 口の高さ)
    private const float RampLong = 1.178f;
    private static readonly Vector2 OutPivot = new(0.5f, 0.034f), InPivot = new(0.499f, 0.976f);
    private const float LampLX = -15.89f, LampRX = -2.25f, LampY = 3.61f;
    // 折り返しの階段: 上の段と下の段の真ん中・半分の幅・上の段の上の端・踊り場の南と北の端・入り込みの奥・絵の左上
    private const float StairX = 7.2f, DownX = 5.5f, StairHalf = 0.66f, StairTop = -2.26f, LandS = -6.248f, LandN = -5.253f, AlcoveS = -7.45f, StairArtX = 4.363f, StairArtY = -1.512f;
    // 地図の絵: 1 単位の画素・部屋の真ん中の所 (左下から)
    private const float MapPpu = 24f, MapPivotX = 0.635f, MapPivotY = 0.553f;
    private const float ViewX0 = -17.2f, ViewY1 = 11.9f, CabinX = -11.537f, CabinY = 1.575f, PivotX = 0.642f, PivotY = 0.556f, BasePivotY = 0.275f;
    // 倉庫の床の昇降口: コマの数・穴の半分の幅と長さ・絵の基準点 (穴の北の縁の真ん中)
    private const int FloorFrames = 7;
    private const float FloorHalf = 0.66f, FloorLong = 1.3f, FloorPivotY = 0.76f;

    // 発着口 (床の大扉) と観測窓: 船の区画の手前の端・扉の四隅・窓・柵。絵の置き場 = 左下の角 (部屋の真ん中から)
    private const float Front = -14f, WellX0 = -15.27f, WellX1 = -2.87f, WellY0 = -11.3f, WellY1 = -4.5f;
    private const float PaneX0 = -13.9f, PaneX1 = -4.24f, PaneY0 = -13.25f, PaneY1 = -12.1f, PaneIn0 = -10.5f, PaneIn1 = -7.64f;
    private const float DockTop = -4.5f, LeafX = -15.57f, LeafY = -11.6f, ShutX = -14.2f, ShutY = -13.55f;
    private const float RailX = -15.57f, SideX = -15.57f, SideY = -11.6f;
    private const int RailFrames = 5;

    // 当たりの箱 (X0・X1・Y0・Y1・Solid が偽なら当たりなし)・並び順の足元・絵の左上 (Ax, Ay) と大きさ・全景での左上 (画素)・どちらの船の時に出すか (0 = いつも・1 = 普段・2 = 壊れた船)
    private readonly record struct Thing(string Name, float X0, float X1, float Y0, float Y1, bool Solid, float Sort, int Ax, int Ay, int W, int H, int Vx, int Vy, byte Only);
    private static readonly Thing[] Things =
    {
        new("landing", 4.74f, 7.96f, -6.268f, -6.248f, false, -6.268f, 149, 668, 258, 44, 1755, 1408, 0),
        new("sign", 4.42f, 4.72f, -3.96f, -3.82f, true, -3.96f, 483, 475, 64, 112, 1710, 1156, 0),
        new("ship", -15.07f, -3.07f, -1.05f, 6.3f, false, -0.26f, 0, 0, 987, 781, 157, 210, 1),
        new("armL", -16.39f, -15.39f, 0.35f, 1.25f, true, 0.35f, 395, 0, 120, 271, 66, 652, 0),
        new("armR", -2.75f, -1.75f, 0.35f, 1.25f, true, 0.35f, 517, 0, 121, 271, 1114, 652, 0),
        new("gen", -1.75f, 0f, -0.95f, 2.75f, true, -0.95f, 0, 0, 151, 473, 1231, 554, 0),
        new("tanks", 1.35f, 3.3f, -3.6f, -0.75f, true, -3.6f, 235, 0, 158, 299, 1483, 940, 0),
        new("core", 1.7f, 3.5f, 1.75f, 3.3f, true, 1.75f, 873, 0, 268, 224, 1450, 572, 0),
        new("cab1", 0.45f, 1.6f, 1.75f, 3.3f, true, 1.75f, 640, 0, 96, 271, 1411, 532, 0),
        new("cab2", 3.6f, 4.75f, 1.75f, 3.3f, true, 1.75f, 1187, 0, 94, 215, 1663, 588, 0),
        new("pumpL", 4.95f, 5.45f, 1.9f, 3.3f, true, 1.9f, 1143, 0, 42, 222, 1771, 578, 0),
        new("lock", 7.45f, 8.95f, 2.2f, 3.3f, true, 2.2f, 141, 475, 116, 176, 1974, 592, 0),
        new("rack", 8.1f, 8.95f, -2.3f, 1.2f, true, -2.3f, 153, 0, 80, 356, 2011, 772, 0),
        new("bench", 5.62f, 7.34f, 2.35f, 3.25f, true, 2.35f, 0, 475, 139, 191, 1825, 565, 0),
        new("drum", 3.95f, 4.75f, -1.5f, -0.95f, true, -1.5f, 1291, 475, 68, 81, 1690, 983, 0),
        new("crates", -16.45f, -15.1f, -3.6f, -2.75f, true, -3.6f, 716, 475, 102, 106, 63, 1126, 0),
        new("cart", -13.2f, -11.8f, -3.4f, -2.85f, true, -3.4f, 883, 475, 106, 98, 323, 1120, 0),
        new("bottles", -16.4f, -15.2f, -13.85f, -13.4f, true, -13.85f, 991, 475, 102, 90, 63, 1958, 0),
        new("ctlDoor", -5f, -4f, -2.61f, -2.25f, true, -2.61f, 549, 475, 82, 111, 975, 1050, 0),
        new("ctlPane", -9.57f, -8.57f, -12.96f, -12.6f, true, -12.96f, 633, 475, 81, 111, 610, 1878, 0),
        new("cargo", -4f, -2.2f, -13.85f, -13f, true, -13.85f, 343, 475, 138, 118, 1059, 1935, 0),
        new("scope", -11.27f, -10.67f, -13.75f, -13.4f, true, -13.75f, 820, 475, 61, 105, 468, 1945, 0),
        new("sigL", -14.82f, -14.42f, -3.37f, -3.13f, true, -3.37f, 259, 475, 40, 119, 186, 1104, 0),
        new("sigR", -3.72f, -3.32f, -3.37f, -3.13f, true, -3.37f, 301, 475, 40, 119, 1074, 1104, 0),
        new("barrels", -1.45f, -0.5f, -4f, -3.55f, true, -4f, 72, 668, 75, 62, 1259, 1199, 0),
        new("south", 3.3f, 4.25f, -4f, -3.5f, true, -4f, 0, 668, 70, 69, 1643, 1194, 0),
        new("engine", 5.75f, 7.35f, -1.75f, -0.75f, true, -1.75f, 738, 0, 133, 249, 1833, 948, 0),
        new("bridge", 0f, 1.6f, -0.95f, -0.6f, false, -0.95f, 1095, 475, 194, 89, 1351, 850, 0),
        new("ship_wreck", -15.07f, -3.07f, -1.05f, 6.3f, false, -0.26f, 0, 0, 987, 781, 157, 210, 2),
    };
}
