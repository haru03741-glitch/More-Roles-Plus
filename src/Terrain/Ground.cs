using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Maps;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 役職が床を調べる窓口 (歩ける所か・近い床・同じ床の続きか)。本編の船では SolidMap へそのまま渡す。
// 飛行船アサナシオス号は、スケルドを隠した上に別の部屋を組んでいるので、SolidMap (スケルドの床) は使えない。
// 飛行船の壁と家具の線から別の地図を作り、同じ問いに答える。水・火・破壊の計算は船の大きさの表をほかにも持っているので、
// そちらは SolidMap を使い続ける (この地図へは切り替わらない)
internal static class Ground
{
    private const int ShipLayer = 9;
    private const float SkyPpu = 16f, Margin = 2f;

    private static byte[] _open, _was, _island; // 今の床・組んだ時の床・島の番号
    private static int _w, _h;
    private static Vector2 _org;
    private static bool _built, _on; // 飛行船の地図ができている・今の船が飛行船 (問い合わせのたびに船を確かめると重いので控える)

    // 飛行船の地図で答えているか
    internal static bool Sky => _on && _built;
    // 船を組んだ・替えた・片付けた時 (Athanasios.Tick)
    internal static void OnSky(bool on) => _on = on;

    internal static bool Valid => _on ? _built : SolidMap.Valid;
    internal static bool Ensure() => _on ? _built : SolidMap.Ensure();
    internal static int W => Sky ? _w : SolidMap.W;
    internal static int H => Sky ? _h : SolidMap.H;
    internal static float Ppu => Sky ? SkyPpu : SolidMap.Ppu;
    internal static Vector2 Org => Sky ? _org : SolidMap.Org;
    internal static byte[] OpenCells => Sky ? _open : SolidMap.OpenCells;
    // 地図が替わったかを見る番号
    internal static int Gen => GameClock.TerrainGen * 2 + (Sky ? 1 : 0);

    private static int Cell(float x, float y)
    {
        int cx = (int)MathF.Floor((x - _org.x) * SkyPpu), cy = (int)MathF.Floor((y - _org.y) * SkyPpu);
        return cx < 0 || cy < 0 || cx >= _w || cy >= _h ? -1 : cy * _w + cx;
    }

    internal static bool Solid(Vector2 p) => Solid(p.x, p.y);

    internal static bool Solid(float x, float y)
    {
        if (!Sky) return SolidMap.Solid(x, y);
        int k = Cell(x, y);
        return k < 0 || _open[k] == 0;
    }

    internal static bool SealedAt(float x, float y) => !Sky && SolidMap.SealedAt(x, y);

    internal static int IslandAt(float x, float y)
    {
        if (!Sky) return SolidMap.IslandAt(x, y);
        int k = Cell(x, y);
        return k < 0 ? 0 : _island[k];
    }

    internal static int IslandNear(float x, float y, float reach)
    {
        if (!Sky) return SolidMap.IslandNear(x, y, reach);
        int k = IslandAt(x, y);
        return k != 0 || !NearestFloor(x, y, reach, 0f, out var at) ? k : IslandAt(at.x, at.y);
    }

    // (x, y) から max 以内で、半径 clear の体が収まる一番近い床の升の中心
    internal static bool NearestFloor(float x, float y, float max, float clear, out Vector2 at)
    {
        if (!Sky) return SolidMap.NearestFloor(x, y, max, clear, out at);
        at = default;
        int cx = (int)MathF.Floor((x - _org.x) * SkyPpu), cy = (int)MathF.Floor((y - _org.y) * SkyPpu);
        int r = (int)MathF.Ceiling(max * SkyPpu), c = Math.Max(1, (int)MathF.Ceiling(clear * SkyPpu)), best = int.MaxValue, bx = 0, by = 0;
        for (int j = Math.Max(c, cy - r); j <= Math.Min(_h - 1 - c, cy + r); j++)
        for (int i = Math.Max(c, cx - r); i <= Math.Min(_w - 1 - c, cx + r); i++)
        {
            int d = (i - cx) * (i - cx) + (j - cy) * (j - cy), k = j * _w + i;
            if (d >= best || d > r * r || _open[k] == 0 || _open[k - c] == 0 || _open[k + c] == 0 || _open[k - c * _w] == 0 || _open[k + c * _w] == 0) continue;
            if (SkyGates.Shut(_org.x + (i + 0.5f) / SkyPpu, _org.y + (j + 0.5f) / SkyPpu)) continue; // 木戸の向こうは人の置き先にしない
            best = d; bx = i; by = j;
        }
        if (best == int.MaxValue) return false;
        at = FxMath.V2(_org.x + (bx + 0.5f) / SkyPpu, _org.y + (by + 0.5f) / SkyPpu);
        return true;
    }

    // 立っている仕掛け壁 1 枚が塞いだ升。継ぎ目は重なるので、升ごとに何枚が塞いでいるかを数え、0 になった升だけ床へ戻す
    private sealed class Wall { public float X, Y; public int[] Cells; }
    private static readonly List<Wall> Walls = new();
    private static byte[] _cover;

    // 仕掛け壁が立った所を歩けない所にする
    internal static int Fill(CutShape shape)
    {
        if (!Sky) return SolidMap.Fill(shape);
        var c = shape.Center;
        float r = shape.BoundRadius + 0.1f;
        int x0 = Math.Max(0, (int)MathF.Floor((c.x - r - _org.x) * SkyPpu)), x1 = Math.Min(_w - 1, (int)MathF.Floor((c.x + r - _org.x) * SkyPpu));
        int y0 = Math.Max(0, (int)MathF.Floor((c.y - r - _org.y) * SkyPpu)), y1 = Math.Min(_h - 1, (int)MathF.Floor((c.y + r - _org.y) * SkyPpu));
        var cells = new List<int>();
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
            if (_was[y * _w + x] != 0 && shape.SignedDistance(_org.x + (x + 0.5f) / SkyPpu, _org.y + (y + 0.5f) / SkyPpu) <= 0f) cells.Add(y * _w + x);
        var wall = new Wall { X = c.x, Y = c.y, Cells = cells.ToArray() };
        Stand(wall, true);
        TerrainUndo.OnUndo(() => Stand(wall, false));
        return cells.Count;
    }

    // 立っていた壁が壊れた: その壁だけが塞いでいた所を床へ戻す (shape = 壊れた物の形。真ん中は立てた時と同じ)
    internal static void Reopen(CutShape shape, Vector2 home)
    {
        if (!Sky) { SolidMap.Carve(shape, null, home); return; }
        var c = shape.Center;
        foreach (var w in Walls)
        {
            if (MathF.Abs(w.X - c.x) > 0.01f || MathF.Abs(w.Y - c.y) > 0.01f) continue;
            Stand(w, false);
            TerrainUndo.OnUndo(() => Stand(w, true));
            return;
        }
    }

    private static void Stand(Wall w, bool up)
    {
        if (_cover == null || Walls.Contains(w) == up) return; // 船を片付けた後・もうその状態
        if (up) Walls.Add(w); else Walls.Remove(w);
        foreach (int k in w.Cells)
        {
            if (up) _cover[k]++; else _cover[k]--;
            _open[k] = _cover[k] == 0 ? (byte)1 : (byte)0;
        }
    }

    // ---- 飛行船を組んだ時・消す時 ----

    // root = 飛行船の根 (壁・家具・鐘の足元の線)・floors = 床の上と分かっている点
    internal static void BuildSky(GameObject root, List<Vector2> floors)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        ClearSky();
        var all = new List<Vector2>();
        foreach (var c in root.GetComponentsInChildren<EdgeCollider2D>())
            if (c && c.gameObject.layer == ShipLayer && !c.isTrigger) SolidMap.Segments(c, all);
        if (all.Count == 0 || floors.Count == 0) return;
        float l = float.MaxValue, b = float.MaxValue, r = float.MinValue, t = float.MinValue;
        foreach (var p in all)
        {
            if (p.x < l) l = p.x;
            if (p.y < b) b = p.y;
            if (p.x > r) r = p.x;
            if (p.y > t) t = p.y;
        }
        _org = FxMath.V2(MathF.Floor(l - Margin), MathF.Floor(b - Margin));
        _w = (int)MathF.Ceiling((r + Margin - _org.x) * SkyPpu);
        _h = (int)MathF.Ceiling((t + Margin - _org.y) * SkyPpu);
        var grid = new byte[_w * _h];
        for (int i = 0; i + 1 < all.Count; i += 2) SolidMap.RasterAt(grid, _w, _h, _org, SkyPpu, all[i], all[i + 1]);
        SolidMap.FloodFloors(grid, _w, _h, _org, SkyPpu, floors, out _open, out _island, out int islands, out int leaked, out _built);
        _was = (byte[])_open.Clone();
        _cover = new byte[_open.Length];
        _on = true;
        int open = 0;
        foreach (byte v in _open) if (v != 0) open++;
        Plugin.Logger.LogInfo($"[Ground] sky valid={_built} {_w}x{_h} lines={all.Count / 2} seeds={floors.Count} leaked={leaked} islands={islands} floor={open / (SkyPpu * SkyPpu):0} ms={(System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0}");
    }

    // 確かめ用
    internal static string Describe()
    {
        int n = 0;
        if (_open != null) foreach (byte v in _open) if (v != 0) n++;
        return $"ground sky={Sky} floor={n} walls={Walls.Count}";
    }

    internal static void ClearSky()
    {
        _built = _on = false;
        _open = _was = _island = _cover = null;
        Walls.Clear();
    }
}
