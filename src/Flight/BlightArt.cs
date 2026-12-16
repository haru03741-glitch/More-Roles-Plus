using UnityEngine;

namespace MoreRolesPlus.Flight;

// 戦いの間の根の侵食の絵 (一度に 1 か所)。絵そのものは CreepArt
internal static class BlightArt
{
    internal const string Sheet = CreepArt.Sheet;
    internal const int Frames = CreepArt.Frames, Rows = CreepArt.Rows;
    internal const float Ppu = CreepArt.Ppu, PivotX = CreepArt.PivotX, PivotY = CreepArt.PivotY, W = CreepArt.W, H = CreepArt.H;
    private static readonly CreepArt Art = new("MrpBlightCreep");

    internal static bool Ready => CreepArt.Ready;
    internal static void Grow(Vector2 at) => Art.Grow(at);
    internal static void Wither() => Art.Wither();
    internal static void Clear() => Art.Clear();
    // 毎フレーム (Battle.Tick の頭から)
    internal static void Tick() => Art.Tick();
    internal static string Stat() => Art.Stat();
}
