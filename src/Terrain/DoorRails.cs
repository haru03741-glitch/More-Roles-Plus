using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 開いた扉の枠と敷居、電気室の扉。1 枚の絵の中に、床に埋まったレール (高さ 0)・足元から立つ柱と扉の面・壁の上面 (水の届かない高さ) が
// 混ざっているので、手すり (RailSubmerge.cs) と同じ画素ごとの高さの表で沈める。表は絵の画素の四角の並びから作る。
// 南北の壁に付いた扉が閉じている絵は、見えているのが扉の上面なので水の板を付けない
internal static partial class PropSim
{
    private const float DoorHMax = 2f;      // 扉の高さの表の 255
    private const int Floor = -1, Top = -2; // 四角の足元の代わり: 床の高さ / 壁と扉の上面

    private readonly struct DoorBox
    {
        public readonly int X0, Y0, X1, Y1, Foot; // 絵の画素 (左上が 0)・Foot = 足元の行
        public DoorBox(int x0, int y0, int x1, int y1, int foot) { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; Foot = foot; }
    }

    private static readonly DoorBox[] VertOpen = { new(0, 0, 64, 25, Top), new(0, 25, 64, 131, 131), new(0, 131, 64, 247, Floor), new(0, 247, 64, 273, Top) };
    private static readonly DoorBox[] HorizontalOpen = { new(0, 0, 189, 128, 128), new(10, 95, 179, 128, Floor) };
    private static readonly Dictionary<string, DoorBox[]> DoorArts = new()
    {
        ["doorsFrontOpen0008"] = new DoorBox[] { new(0, 0, 128, 95, 95) },
        ["doorSideOpen0008"] = new DoorBox[] { new(0, 0, 34, 91, 91) },
        ["door_vert0001"] = VertOpen,
        ["Door_VertOpen"] = VertOpen,
        ["door_vault"] = VertOpen,
        ["door_vault.png0001"] = VertOpen,
        ["door_horizontal0001"] = HorizontalOpen,
        ["doorsideOpen"] = HorizontalOpen,
        ["ElectircalDoorSideOpen"] = new DoorBox[] { new(0, 0, 300, 175, 173), new(0, 0, 60, 70, Top), new(239, 0, 300, 70, Top), new(76, 139, 223, 175, Floor) },
        ["ElectircalDoorSideClosed"] = new DoorBox[] { new(0, 0, 300, 175, 173), new(0, 0, 60, 70, Top), new(239, 0, 300, 70, Top) },
        ["ElectircalDoorTopOpen"] = new DoorBox[] { new(0, 0, 73, 35, Top), new(0, 35, 73, 155, 155), new(0, 155, 73, 233, Floor), new(0, 233, 73, 268, Top) },
    };

    // 開け閉めで絵が替わる扉の絵か (今の絵が表に無くても、開けば表の絵になる)
    private static bool DoorSprite(string sprite) =>
        sprite.StartsWith("doorsFront", StringComparison.Ordinal) || sprite.StartsWith("doorSide", StringComparison.Ordinal) || sprite.StartsWith("doorside", StringComparison.Ordinal)
        || sprite.StartsWith("door_", StringComparison.Ordinal) || sprite.StartsWith("Door_", StringComparison.Ordinal) || sprite.StartsWith("Electircal", StringComparison.Ordinal);

    // 南北の壁に付いた扉 (閉じた絵は上面だけが見える)
    private static bool DoorSideways(string sprite) =>
        sprite.StartsWith("doorSide", StringComparison.Ordinal) || sprite.StartsWith("door_v", StringComparison.Ordinal) || sprite.StartsWith("Door_V", StringComparison.Ordinal)
        || sprite.StartsWith("ElectircalDoorTop", StringComparison.Ordinal);

    private static readonly List<FrontArt> DoorFronts = new(); // FrontArts のうち扉の絵

    private static void DoorFrontAdd(SpriteRenderer sr)
    {
        var a = new FrontArt { Sr = sr, Door = true, Rim = true };
        FrontArts.Add(a);
        DoorFronts.Add(a);
    }

    // 開け閉めが始まったら古い形の板をすぐ片付ける (水位を見る順番は回ってくるまで間があるので、扉だけ毎回見る)
    private static void DoorFrontsTick()
    {
        foreach (var a in DoorFronts) DoorFrontReady(a);
    }

    // 絵が替わっていたら板を捨てて表を選び直す。板を付ける絵なら true
    private static bool DoorFrontReady(FrontArt a)
    {
        var sr = a.Sr;
        if (!sr) { SunkHide(a.S); a.Failed = true; return false; }
        a.Off = !sr.enabled || !sr.gameObject.activeInHierarchy;
        var sp = sr.sprite;
        var now = sp ? sp.Pointer : IntPtr.Zero;
        if (now == a.DoorSp) return a.Rail != null && !a.Failed;
        a.DoorSp = now;
        if (a.S != null) { PlateDestroy(a.S); a.S = null; }
        a.Failed = false;
        a.Rail = sp ? DoorMap(sp, sr) : null;
        if (a.Rail == null) return false;
        var b = sr.bounds;
        Vector3 mn = b.min, mx = b.max;
        a.Box = V4(mn.x, mn.y, mx.x, mx.y);
        // 床の水が扉より手前に描かれる所では、床の水がもう扉に掛かっている
        if (!(sr.transform.position.z < WaterArt.MaxTileZ(mn.x, mn.y, mx.x, mx.y))) { a.Rail = null; return false; }
        return true;
    }

    // 絵の高さの表 (同じ絵は使い回す・船が替わるとまとめて片付ける)
    private static RailMap DoorMap(Sprite sp, SpriteRenderer sr)
    {
        string name = sp.name;
        if (!DoorArts.TryGetValue(name, out var boxes)) return null;
        var known = RailOf(name);
        if (known != null) return known;
        var rect = sp.rect;
        int w = (int)MathF.Round(rect.width), h = (int)MathF.Round(rect.height);
        float unit = MathF.Abs(sr.transform.lossyScale.y) / sp.pixelsPerUnit;
        var m = new RailMap { Name = name, W = w, H = h, HMax = DoorHMax, High = new byte[w * h], Mask = new byte[w * h] };
        Array.Fill(m.High, (byte)255);
        foreach (var q in boxes)
            for (int y = q.Y0; y < q.Y1 && y < h; y++)
            {
                float z = q.Foot == Top ? DoorHMax : q.Foot == Floor ? 0f : Math.Max(0, q.Foot - y) * unit;
                byte v = (byte)Math.Clamp((int)MathF.Round(z / DoorHMax * 255f), 0, 255), on = (byte)(q.Foot == Top ? 0 : 255);
                int row = (h - 1 - y) * w; // 表は下の行から
                for (int x = q.X0; x < q.X1 && x < w; x++) { m.High[row + x] = v; m.Mask[row + x] = on; }
            }
        RailMaps.Add(m);
        return m;
    }
}
