namespace MoreRolesPlus.Flight;

// 乗船口の寸法と、立っている物の表 (食堂の側の扉の真ん中の足元が原点・ゲームの単位)。絵の切り出しは entry_props.png の画素 (左上から)
internal static partial class EntryRoom
{
    private const float Ppu = 100f, ViewX0 = -4.4f, ViewY1 = 7.2f, ViewY0 = -0.6f, BaseH = 7.2f;
    internal const float HalfW = 3.2f, South = 1.45f, North = 4.3f, VentX = 1.9f, VentY = 2.2f, ArmLamp = 4.988f, Corner = 0.6f, WallTop = 6.174f;
    internal const float PassHalf = 0.74f, HatchHalf = 0.92f, TunnelEnd = 5.9f;
    private const int Frames = 8;
    internal const float HallX0 = -1.58f, HallX1 = 3.62f, HallY1 = 1.75f, HallS = -1.5f, HallW = -1.08f; // 格納庫への通路: 絵の左右の端と上の端・床の手前と左の端
    private const float HatchX0 = -1.1f, HatchY0 = 4.1f, DoorX0 = -0.9f, DoorY0 = -0.1f, PortX0 = -2.82f, PortY1 = 5.82f;

    // 当たりの箱 (Solid が偽なら当たりなし)・並び順の足元・絵の左上 (Ax, Ay) と大きさ・全景での左上 (画素)
    private readonly record struct Thing(string Name, float X0, float X1, float Y0, float Y1, bool Solid, float Sort, int Ax, int Ay, int W, int H, int Vx, int Vy);
    private static readonly Thing[] Things =
    {
        new("wall", -3.2f, 3.2f, 4.3f, 4.4f, false, 4.3f, 0, 0, 700, 256, 90, 63),
        new("frame", -1.08f, 1.08f, 0f, 0.1f, false, 0f, 702, 0, 226, 206, 327, 514),
        new("locker0", -3.2f, -2.45f, 3.5f, 4.05f, true, 3.5f, 370, 258, 72, 83, 121, 173),
        new("locker1", -3.2f, -2.45f, 2.72f, 3.27f, true, 2.72f, 930, 0, 72, 191, 121, 251),
        new("console", 2.05f, 3.15f, 3.42f, 3.92f, true, 3.42f, 120, 258, 112, 168, 641, 203),
        new("tanks", 2.55f, 3.2f, 2.3f, 2.9f, true, 2.3f, 234, 258, 64, 159, 692, 321),
        new("bench", -2.45f, -1.2f, 1.53f, 1.8f, true, 1.53f, 488, 258, 127, 58, 194, 504),
        new("crate", 1.25f, 1.95f, 1.55f, 1.9f, true, 1.55f, 300, 258, 68, 84, 566, 482),
        new("crate2", 2f, 2.45f, 1.62f, 1.92f, true, 1.62f, 444, 258, 42, 59, 641, 497),
        new("armL", -1.82f, -1.42f, 3.75f, 4.05f, true, 3.75f, 0, 258, 58, 175, 257, 169),
        new("armR", 1.42f, 1.82f, 3.75f, 4.05f, true, 3.75f, 60, 258, 58, 175, 565, 169),
    };

    // 低い物のすぐ奥の、立つと足が物の上の面に隠れて上に乗って見える所 (X0・X1・Y0・Y1)。当たりの箱に足す
    private static readonly UnityEngine.Vector4[] Behind =
    {
        new(2.55f, 3.2f, 2.9f, 3.42f),   // tanks (奥の机まで)
        new(-2.45f, -1.2f, 1.8f, 2.17f), // bench
        new(1.25f, 2.45f, 1.9f, 2.37f),  // crate・crate2
    };
}
