namespace MoreRolesPlus.Flight;

// 乗船口の寸法と、立っている物の表 (食堂の側の扉の真ん中の足元が原点・ゲームの単位)。絵の切り出しは entry_props.png の画素 (左上から)
internal static partial class EntryRoom
{
    private const float Ppu = 100f, ViewX0 = -5.6f, ViewY1 = 8.4f, ViewY0 = -0.6f, BaseH = 8.4f;
    private const float HalfW = 4.3f, South = 1.75f, North = 5.4f, Corner = 0.75f, WallTop = 7.274f;
    internal const float PassHalf = 0.74f, HatchHalf = 0.92f, TunnelEnd = 7f;
    private const int Frames = 8;
    private const float HatchX0 = -1.1f, HatchY0 = 5.2f, DoorX0 = -0.9f, DoorY0 = -0.1f, PortX0 = -3.19f, PortY1 = 6.92f;

    // 当たりの箱 (Solid が偽なら当たりなし)・並び順の足元・絵の左上 (Ax, Ay) と大きさ・全景での左上 (画素)
    private readonly record struct Thing(string Name, float X0, float X1, float Y0, float Y1, bool Solid, float Sort, int Ax, int Ay, int W, int H, int Vx, int Vy);
    private static readonly Thing[] Things =
    {
        new("wall", -4.3f, 4.3f, 5.4f, 5.5f, false, 5.4f, 0, 0, 920, 256, 100, 73),
        new("frame", -1.08f, 1.08f, 0f, 0.1f, false, 0f, 0, 258, 226, 206, 447, 634),
        new("locker0", -4.3f, -3.55f, 4.57f, 5.12f, true, 4.57f, 686, 258, 72, 83, 131, 186),
        new("locker1", -4.3f, -3.55f, 3.79f, 4.34f, true, 3.79f, 760, 258, 72, 83, 131, 264),
        new("locker2", -4.3f, -3.55f, 3.01f, 3.56f, true, 3.01f, 228, 258, 72, 191, 131, 342),
        new("console", 3.1f, 4.25f, 4.5f, 5f, true, 4.5f, 422, 258, 112, 168, 871, 215),
        new("tanks", 3.6f, 4.3f, 3.05f, 3.65f, true, 3.05f, 536, 258, 64, 159, 920, 366),
        new("bench", -3.35f, -1.75f, 1.83f, 2.1f, true, 1.83f, 0, 466, 162, 58, 224, 594),
        new("crate", 1.9f, 2.75f, 1.85f, 2.2f, true, 1.85f, 602, 258, 82, 87, 751, 569),
        new("crate2", 2.82f, 3.35f, 1.95f, 2.25f, true, 1.95f, 834, 258, 50, 61, 843, 582),
        new("armL", -1.82f, -1.42f, 4.85f, 5.15f, true, 4.85f, 302, 258, 58, 175, 377, 179),
        new("armR", 1.42f, 1.82f, 4.85f, 5.15f, true, 4.85f, 362, 258, 58, 175, 685, 179),
    };
}
