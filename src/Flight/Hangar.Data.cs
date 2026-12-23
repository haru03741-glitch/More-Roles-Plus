using UnityEngine;

namespace MoreRolesPlus.Flight;

// 格納庫の寸法と、立っている物の表 (中心が原点・ゲームの単位)。絵の切り出しは hangar_props.png の画素 (左上から)
internal static partial class Hangar
{
    private const float L = -15.6f, R = 9f, B = -4f, T = 3.4f, WallTop = 5.599f;
    // 船の区画 (L〜SplitX) は奥の壁が遠くて高い。機械の通路は SplitX〜R
    private const float SplitX = -1.9f, BayT = 6.6f, BayTop = 10.836f;
    // 船の後ろの口: 真ん中・半分の幅・敷居・船室の奥・渡し板が床に付く所・口の高さ (絵の上の長さ)
    private const float HatchX = -8.6f, HatchHalf = 2.15f, SillY = -0.296f, CabinBack = 1.444f, RampFoot = -2.547f, HatchHigh = 1.701f;
    // 蓋が下りきるまでに伸びる割合 (床に付いた時の長さ ÷ 口の高さ)
    private const float RampLong = 1.279f;
    private static readonly Vector2 OutPivot = new(0.5f, 0.038f), InPivot = new(0.5f, 0.976f);
    private const float LampLX = -14.95f, LampRX = -2.25f, LampY = 3.61f;
    private const float StairX = 6.4f, StairHalf = 0.78f, StairY = 1.7f, StairTop = 4.215f;
    private const float ViewX0 = -16.2f, ViewY1 = 11.5f, PivotX = 0.628f, PivotY = 0.299f;
    private const int DoorFrames = 6;
    private const float DoorPivotY = 0.077f;

    // 当たりの箱 (X0・X1・Y0・Y1・Solid が偽なら当たりなし)・並び順の足元・絵の左上 (Ax, Ay) と大きさ・全景での左上 (画素)・どちらの船の時に出すか (0 = いつも・1 = 普段・2 = 壊れた船)
    private readonly record struct Thing(string Name, float X0, float X1, float Y0, float Y1, bool Solid, float Sort, int Ax, int Ay, int W, int H, int Vx, int Vy, byte Only);
    private static readonly Thing[] Things =
    {
        new("ship", -14.2f, -3f, -1.05f, 5.8f, false, -0.296f, 0, 0, 918, 743, 149, 233, 1),
        new("armL", -15.45f, -14.45f, 0.35f, 1.25f, true, 0.35f, 395, 0, 121, 271, 61, 620, 0),
        new("armR", -2.75f, -1.75f, 0.35f, 1.25f, true, 0.35f, 518, 0, 121, 271, 1034, 620, 0),
        new("gen", -1.75f, 0f, -0.95f, 2.75f, true, -0.95f, 0, 0, 151, 473, 1151, 522, 0),
        new("tanks", 1.35f, 3.3f, -3.6f, -0.75f, true, -3.6f, 235, 0, 158, 299, 1403, 908, 0),
        new("core", 1.7f, 3.5f, 1.75f, 3.3f, true, 1.75f, 874, 0, 268, 224, 1370, 540, 0),
        new("cab1", 0.45f, 1.6f, 1.75f, 3.3f, true, 1.75f, 641, 0, 96, 271, 1331, 500, 0),
        new("cab2", 3.6f, 4.75f, 1.75f, 3.3f, true, 1.75f, 1188, 0, 94, 215, 1583, 556, 0),
        new("pumpL", 4.95f, 5.45f, 1.9f, 3.3f, true, 1.9f, 1144, 0, 42, 222, 1691, 546, 0),
        new("lock", 7.45f, 8.95f, 2.2f, 3.3f, true, 2.2f, 1284, 0, 116, 176, 1894, 560, 0),
        new("rack", 8.1f, 8.95f, -2.3f, 1.2f, true, -2.3f, 153, 0, 80, 356, 1931, 740, 0),
        new("bench", 4.3f, 7.4f, -3.65f, -2.95f, true, -3.65f, 0, 475, 250, 116, 1639, 1088, 0),
        new("drum", 3.95f, 4.75f, -1.5f, -0.95f, true, -1.5f, 764, 475, 68, 81, 1610, 951, 0),
        new("crates", -15.45f, -14.1f, -3.6f, -2.75f, true, -3.6f, 252, 475, 102, 106, 63, 1094, 0),
        new("cart", -13.2f, -11.8f, -3.75f, -3.2f, true, -3.75f, 356, 475, 106, 98, 243, 1116, 0),
        new("bottles", -5.2f, -4f, -3.95f, -3.5f, true, -3.95f, 464, 475, 102, 90, 879, 1134, 0),
        new("barrels", -2.3f, -1.35f, -4f, -3.55f, true, -4f, 906, 475, 75, 62, 1111, 1167, 0),
        new("south", 3.3f, 4.25f, -4f, -3.5f, true, -4f, 834, 475, 70, 69, 1563, 1162, 0),
        new("engine", 5.75f, 7.35f, -1.75f, -0.75f, true, -1.75f, 739, 0, 133, 249, 1753, 916, 0),
        new("bridge", 0f, 1.6f, -0.95f, -0.6f, false, -0.95f, 568, 475, 194, 89, 1271, 818, 0),
        new("ship_wreck", -14.2f, -3f, -1.05f, 5.8f, false, -0.296f, 0, 0, 918, 743, 149, 233, 2),
    };
}
