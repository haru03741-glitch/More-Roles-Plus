namespace MoreRolesPlus.Flight;

// 格納庫の寸法と、立っている物の表 (中心が原点・ゲームの単位)。絵の切り出しは hangar_props.png の画素 (左上から)
internal static partial class Hangar
{
    private const float L = -9f, R = 9f, B = -4f, T = 3.4f, WallTop = 5.599f;
    private const float StairX = 6.4f, StairHalf = 0.78f, StairY = 1.7f, StairTop = 4.215f;
    private const float ViewX0 = -9.6f, ViewY1 = 6.1f, WreckX = -5.3f, WreckY = 1.4f;
    private const int DoorFrames = 6;
    private const float DoorPivotY = 0.077f;

    // 当たりの箱 (X0・X1・Y0・Y1・Solid が偽なら当たりなし)・並び順の足元・絵の左上 (Ax, Ay) と大きさ・全景での左上 (画素)・どちらの船の時に出すか (0 = いつも・1 = 普段・2 = 壊れた船)
    private readonly record struct Thing(string Name, float X0, float X1, float Y0, float Y1, bool Solid, float Sort, int Ax, int Ay, int W, int H, int Vx, int Vy, byte Only);
    private static readonly Thing[] Things =
    {
        new("ship", -8.05f, -2.55f, -0.95f, 2.85f, true, -0.95f, 190, 0, 538, 488, 161, 187, 1),
        new("armL", -8.83f, -8.17f, 0.5f, 1.2f, true, 0.5f, 998, 594, 127, 242, 76, 317, 0),
        new("armR", -2.43f, -1.77f, 0.5f, 1.2f, true, 0.5f, 1127, 594, 127, 242, 657, 317, 0),
        new("gen", -1.75f, 0f, -0.95f, 2.75f, true, -0.95f, 0, 0, 188, 592, 779, 112, 0),
        new("tanks", 1.35f, 3.3f, -3.6f, -0.75f, true, -3.6f, 0, 594, 197, 374, 1094, 595, 0),
        new("core", 1.7f, 3.5f, 1.75f, 3.3f, true, 1.75f, 489, 594, 334, 279, 1053, 135, 0),
        new("cab1", 0.45f, 1.6f, 1.75f, 3.3f, true, 1.75f, 199, 594, 120, 339, 1004, 85, 0),
        new("cab2", 3.6f, 4.75f, 1.75f, 3.3f, true, 1.75f, 879, 594, 117, 269, 1319, 155, 0),
        new("pumpL", 4.95f, 5.45f, 1.9f, 3.3f, true, 1.9f, 825, 594, 52, 277, 1454, 143, 0),
        new("lock", 7.45f, 8.95f, 2.2f, 3.3f, true, 2.2f, 0, 970, 146, 220, 1707, 160, 0),
        new("rack", 8.1f, 8.95f, -2.3f, 1.2f, true, -2.3f, 1270, 0, 100, 445, 1754, 385, 0),
        new("bench", 4.3f, 7.4f, -3.65f, -2.95f, true, -3.65f, 148, 970, 312, 145, 1389, 820, 0),
        new("drum", 3.95f, 4.75f, -1.5f, -0.95f, true, -1.5f, 1235, 970, 86, 101, 1352, 649, 0),
        new("crates", -8.85f, -7.5f, -3.6f, -2.75f, true, -3.6f, 462, 970, 127, 132, 79, 828, 0),
        new("barrels", -2.3f, -1.35f, -4f, -3.55f, true, -4f, 89, 1192, 94, 77, 729, 919, 0),
        new("south", 3.3f, 4.25f, -4f, -3.5f, true, -4f, 0, 1192, 87, 87, 1294, 912, 0),
        new("engine", 5.75f, 7.35f, -1.75f, -0.75f, true, -1.75f, 321, 594, 166, 311, 1532, 605, 0),
        new("bridge", 0f, 1.6f, -0.95f, -0.6f, false, -0.95f, 991, 970, 242, 110, 929, 483, 0),
        new("crane", -8.7f, -2f, -1.2f, -1f, false, -1.35f, 591, 970, 398, 129, 226, 438, 0),
        new("ship_wreck", -8.05f, -2.55f, -0.95f, 2.85f, true, -0.95f, 730, 0, 538, 488, 161, 187, 2),
    };
}
