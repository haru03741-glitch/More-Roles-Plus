using UnityEngine;

namespace MoreRolesPlus.Flight;

// 格納庫の寸法と、立っている物の表 (中心が原点・ゲームの単位)。絵の切り出しは hangar_props.png の画素 (左上から)
internal static partial class Hangar
{
    private const float L = -16.6f, R = 6.3f, B = -4f, T = 3.4f, WallTop = 5.599f;
    // 船の区画 (L〜SplitX) は奥の壁が遠くて高い。機械の通路は SplitX〜R
    private const float SplitX = -1.9f, BayT = 7.1f, BayTop = 11.336f;
    // 船の後ろの口: 真ん中・半分の幅・敷居・船室の奥・渡し板が床に付く所・口の高さ (絵の上の長さ)
    private const float HatchX = -9.07f, HatchHalf = 2.465f, SillY = -0.26f, CabinBack = 1.48f, RampFoot = -2.551f, HatchHigh = 1.88f;
    // 蓋が下りきるまでに伸びる割合 (床に付いた時の長さ ÷ 口の高さ)
    private const float RampLong = 1.178f;
    private static readonly Vector2 OutPivot = new(0.5f, 0.034f), InPivot = new(0.499f, 0.976f);
    private const float LampLX = -15.89f, LampRX = -2.25f, LampY = 5.61f;
    // 折り返しの階段: 上の段と下の段の真ん中・半分の幅・上の段の上の端・踊り場の南と北の端・入り込みの奥・絵の左上
    private const float StairX = -8.97f, DownX = -10.67f, StairHalf = 0.66f, StairTop = -12.26f, LandS = -16.248f, LandN = -15.253f, AlcoveS = -17.45f, StairArtX = -11.812f, StairArtY = -11.513f;
    // 2 本目の階段 (食堂): 上の段と下の段の真ん中 (左右が逆)・1 本目からの高さのずれ・絵の左上
    private const float Stair2X = -2.17f, Down2X = -0.47f, Stair2Dy = 14.575f, Stair2ArtX = -3.475f, Stair2ArtY = 3.062f;
    // 左の壁の口 (乗船口への通路) の手前と奥の端・入り込みの左右の端
    private const float GateS = -3.28f, GateN = -1.92f, AlcoveX0 = -11.51f, AlcoveX1 = -8.12f;
    // 地図の絵: 1 単位の画素・部屋の真ん中の所 (左下から)
    private const float MapPpu = 24f, MapPivotX = 0.772f, MapPivotY = 0.596f;
    private const float ViewX0 = -17.2f, ViewY1 = 11.9f, CabinX = -11.537f, CabinY = 1.575f, PivotX = 0.714f, PivotY = 0.601f, BasePivotY = 0.275f;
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
        new("landing", -11.43f, -8.21f, -16.268f, -16.248f, false, -16.268f, 0, 491, 259, 44, 461, 2208, 0),
        new("sign", -11.96f, -11.66f, -13.96f, -13.82f, true, -13.96f, 140, 371, 64, 112, 399, 1956, 0),
        new("landing2", -2.93f, 0.29f, -1.693f, -1.673f, false, -1.693f, 261, 491, 259, 44, 1141, 1042, 0),
        new("sign2", 1.06f, 1.36f, 0.615f, 0.755f, true, 0.615f, 206, 371, 86, 112, 1430, 790, 0),
        new("ship", -15.07f, -3.07f, -1.05f, 6.3f, false, -0.26f, 0, 0, 987, 781, 157, 210, 1),
        new("armL", -16.39f, -15.39f, 2.35f, 3.25f, true, 2.35f, 313, 0, 120, 271, 66, 492, 0),
        new("armR", -2.75f, -1.75f, 2.35f, 3.25f, true, 2.35f, 435, 0, 121, 271, 1114, 492, 0),
        new("gen", 4.5f, 6.25f, -3.35f, 0.35f, true, -3.35f, 0, 0, 151, 369, 1731, 850, 0),
        new("tanks", 1.35f, 3.3f, -3.6f, -0.75f, true, -3.6f, 153, 0, 158, 299, 1483, 940, 0),
        new("core", 1.7f, 3.5f, 1.75f, 3.3f, true, 1.75f, 656, 0, 268, 224, 1450, 572, 0),
        new("cab1", 0.45f, 1.6f, 1.75f, 3.3f, true, 1.75f, 558, 0, 96, 271, 1411, 532, 0),
        new("cab2", 3.6f, 4.75f, 1.75f, 3.3f, true, 1.75f, 970, 0, 94, 215, 1663, 588, 0),
        new("pumpL", 4.95f, 5.45f, 1.9f, 3.3f, true, 1.9f, 926, 0, 42, 222, 1771, 578, 0),
        new("bench", -1.58f, 0.14f, 2.35f, 3.25f, true, 2.35f, 1066, 0, 139, 191, 1249, 565, 0),
        new("drum", 5.35f, 6.15f, 0.95f, 1.5f, true, 0.95f, 1036, 371, 68, 81, 1802, 787, 0),
        new("crates", -16.45f, -15.1f, -1.3f, -0.45f, true, -1.3f, 462, 371, 102, 106, 63, 942, 0),
        new("cart", -13.2f, -11.8f, -3.4f, -2.85f, true, -3.4f, 628, 371, 106, 98, 323, 1120, 0),
        new("bottles", -16.4f, -15.2f, -13.85f, -13.4f, true, -13.85f, 736, 371, 102, 90, 63, 1958, 0),
        new("ctlDoor", -5f, -4f, -2.61f, -2.25f, true, -2.61f, 294, 371, 82, 111, 975, 1050, 0),
        new("ctlPane", -3.8f, -2.8f, -12.66f, -12.3f, true, -12.66f, 378, 371, 82, 111, 1071, 1854, 0),
        new("cargo", -4f, -2.2f, -13.85f, -13f, true, -13.85f, 0, 371, 138, 118, 1059, 1935, 0),
        new("scope", -13.6f, -13f, -13.75f, -13.4f, true, -13.75f, 566, 371, 60, 105, 282, 1945, 0),
        new("sigL", -14.82f, -14.42f, -3.37f, -3.13f, true, -3.37f, 1207, 0, 40, 119, 186, 1104, 0),
        new("sigR", -3.72f, -3.32f, -3.37f, -3.13f, true, -3.37f, 1249, 0, 40, 119, 1074, 1104, 0),
        new("barrels", -1.45f, -0.5f, -4f, -3.55f, true, -4f, 1178, 371, 75, 62, 1259, 1199, 0),
        new("south", 3.3f, 4.25f, -4f, -3.5f, true, -4f, 1106, 371, 70, 69, 1643, 1194, 0),
        new("bridge", 3.1f, 4.7f, -0.95f, -0.6f, false, -0.95f, 840, 371, 194, 89, 1599, 850, 0),
        new("ship_wreck", -15.07f, -3.07f, -1.05f, 6.3f, false, -0.26f, 0, 0, 987, 781, 157, 210, 2),
    };

    // 低い物のすぐ奥の、立つと足が物の上の面に隠れて上に乗って見える所 (X0・X1・Y0・Y1)。当たりの箱に足す
    private static readonly Vector4[] Behind =
    {
        new(5.35f, 6.3f, 0.35f, 3.4f),        // 電線の巻き枠のまわりの行き止まり
        new(4.5f, 6.25f, 0.35f, 0.6f),        // gen
        new(1.35f, 3.3f, -0.75f, -0.1f),     // tanks
        new(3.3f, 4.25f, -3.5f, -3f),      // south
        new(-1.45f, -0.5f, -3.55f, -3.05f),    // barrels
        new(-13.2f, -11.8f, -2.85f, -2.2f),  // cart
        new(-5f, -4f, -2.25f, -1.05f),        // ctlDoor (船体まで)
        new(-3.8f, -2.8f, -12.3f, -11.9f),      // ctlPane
        new(-4f, -2.2f, -13f, -12.66f),       // cargo
        new(-16.4f, -15.2f, -13.4f, -12.7f), // bottles
    };
}
