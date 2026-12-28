using System;
using System.Collections.Generic;
using System.IO;
using MoreRolesPlus.Core;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 手すりと柵 (スケルドの武器庫・シールド・エンジン室、エアシップの倉庫、ファングルの高台) が、画素ごとの本当の高さで水に沈む。
// 横棒はどこでも床から同じ高さにあり、柱は足元から立つ。手前の絵の板は絵の列ごとに床の線を 1 本だけ持つので、斜めや南北に走る横棒は
// 床より下と見なされて浅い水でも沈む。ここでは絵から起こした高さの表 (Resources/Pits/<船>.rails) と、手すりに沿った場所ごとの水位を板に渡す。
// 足場の絵に描き込まれた手すりは、表の形を型にした板を足場の絵の手前に置く
internal static partial class PropSim
{
    private const int RailN = 8;             // 水位を見る点の数 (絵の横と縦に並べる)
    private const float RailHMax = 0.5f;     // 高さの表の 255
    private const float RailLvlMax = 2f;     // 水位の G = 255
    private const float RailUp = 0.13f;      // 絵の画素から足元までのおおよその下がり (横棒の高さの半分)
    private static readonly int HTexId = Shader.PropertyToID("_HTex"), HOnId = Shader.PropertyToID("_HOn"), HMaxId = Shader.PropertyToID("_HMax");

    private sealed class RailMap
    {
        public string Name;      // 手すりの絵の名前 (空 = 足場の絵に描き込まれている)
        public float X, Y;       // 描き込まれた手すりの左下 (反転前の世界)
        public int W, H;
        public byte[] High, Mask;
        public float HMax = RailHMax;
        public Texture2D Tex;    // R = 高さ・A = 形
        public Sprite Sp;
    }

    private static readonly List<RailMap> RailMaps = new();
    private static readonly List<int> RailScan = new();
    private static readonly byte[] RailLvl = new byte[RailN * RailN];

    // 表の無い船は何もしない (手すりは列ごとの床の線のまま)
    private static void RailLoad(string ship)
    {
        RailClear();
        using var st = typeof(PropSim).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Pits.{ship}.rails");
        if (st == null) return;
        using var r = new BinaryReader(st);
        if (new string(r.ReadChars(4)) != "MRPR") return;
        int n = r.ReadUInt16();
        for (int i = 0; i < n; i++)
        {
            var m = new RailMap { Name = r.ReadString(), X = r.ReadSingle(), Y = r.ReadSingle(), W = r.ReadUInt16(), H = r.ReadUInt16() };
            m.High = r.ReadBytes(m.W * m.H);
            m.Mask = r.ReadBytes(m.W * m.H);
            if (m.Mask.Length != m.W * m.H) throw new EndOfStreamException();
            RailMaps.Add(m);
        }
    }

    private static RailMap RailOf(string sprite)
    {
        foreach (var m in RailMaps) if (m.Name == sprite) return m;
        return null;
    }

    // 高さの表に載った家具のうち画素ごとの高さを持つ物は、家具の板をやめて手前の絵として扱う
    private static void RailFurniture(HashSet<int> skip)
    {
        if (RailMaps.Count == 0) return;
        foreach (var p in Furnished)
        {
            if (!p.Legs || !p.Tr) continue;
            var sr = p.Tr.GetComponent<SpriteRenderer>();
            if (!sr || !sr.sprite || RailOf(sr.sprite.name) == null) continue;
            p.Railed = true;
            SunkHide(p.Sk);
            skip.Remove(p.Tr.GetInstanceID());
        }
    }

    // 手前の絵に入らなかった物 (大きく傾けた絵など) は、家具の板に戻す (どちらの板も出ないと水を無視して見える)
    private static void RailReturn()
    {
        foreach (var p in Furnished)
        {
            if (!p.Railed || !p.Tr) continue;
            int id = p.Tr.GetInstanceID();
            p.Railed = false;
            foreach (var a in FrontArts) if (a.Sr && a.Sr.transform.GetInstanceID() == id) { p.Railed = true; break; }
        }
    }

    // 足場の絵に描き込まれた手すりを、手前の絵と同じ並びに足す
    private static void RailDrawn(ShipStatus ship)
    {
        const float Ppu = 100f / 1.2f; // 本編の絵の画素と同じ
        foreach (var m in RailMaps)
        {
            if (m.Name.Length > 0) continue;
            bool flip = MapFlip.Flipped;
            // 床の水が描く画素は型から外す (水が二重にならないように)
            for (int k = 0; k < m.Mask.Length; k++)
            {
                if (m.Mask[k] == 0) continue;
                float x = m.X + (k % m.W + 0.5f) / Ppu, y = m.Y + (k / m.W + 0.5f) / Ppu;
                if (FloorMask.VisibleFloor(flip ? MapFlip.Mirror(x) : x, y) == true) m.Mask[k] = 0;
            }
            RailTexture(m);
            m.Sp = Sprite.Create(m.Tex, new Rect(0, 0, m.W, m.H), Vector2.zero, Ppu, 0, SpriteMeshType.FullRect);
            m.Sp.name = "MrpRail";
            float w = m.W / Ppu, h = m.H / Ppu, mid = m.X + w * 0.5f;
            var go = new GameObject("MrpRail");
            var tr = go.transform;
            tr.SetParent(ship.transform, false);
            // 足場の絵のすぐ手前・人と手すりの絵の奥 (床下の穴の水と同じ奥行き)
            float z = DamageMap.FrontZ(FxMath.V2(flip ? MapFlip.Mirror(mid) : mid, m.Y + h * 0.5f)) - 0.116f;
            tr.position = FxMath.V3(flip ? MapFlip.Mirror(m.X) : m.X, m.Y, z);
            Vector3 own = tr.localScale, all = tr.lossyScale;
            tr.localScale = FxMath.V3(own.x / all.x * (flip ? -1f : 1f), own.y / all.y, 1f);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = m.Sp;
            sr.enabled = false; // 型と置き場所だけを使う
            float x0 = flip ? MapFlip.Mirror(m.X + w) : m.X;
            FrontArts.Add(new FrontArt { Sr = sr, Box = V4(x0, m.Y, x0 + w, m.Y + h), Rim = true, Rail = m, Drawn = true });
        }
    }

    private static unsafe void RailTexture(RailMap m)
    {
        if (m.Tex) return;
        var px = new byte[m.W * m.H * 4];
        for (int k = 0; k < m.High.Length; k++) { px[k * 4] = m.High[k]; px[k * 4 + 3] = m.Mask[k]; }
        m.Tex = new Texture2D(m.W, m.H, TextureFormat.RGBA32, false) { name = "MrpRail", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        FrontUpload(m.Tex, px);
    }

    // 板を作る (隠したまま)
    private static bool RailMake(FrontArt a, Sprite sp, Matrix4x4 m, float fx, float fy, float au, float bu, float av, float bv)
    {
        var map = a.Rail;
        float ppu = sp.pixelsPerUnit;
        Vector2 pivot = sp.pivot;
        var rect = sp.rect;
        if (MathF.Abs(rect.width - map.W) > 1.5f || MathF.Abs(rect.height - map.H) > 1.5f)
        {
            Plugin.Logger.LogWarning($"[PropSim] rail {sp.name} {rect.width}x{rect.height} != {map.W}x{map.H}");
            return false;
        }
        RailTexture(map);
        // 絵の四角全体の uv の範囲 (高さの表と水位の表はどちらもこの範囲の 0..1 で引く)
        float du = au * rect.width / ppu, dv = av * rect.height / ppu;
        a.Range = V4(bu - au * pivot.x / ppu, 1f / du, bv - av * pivot.y / ppu, dv);
        a.VPerUnit = av / fy;
        RailCells(a, map, m, fx, fy, pivot, ppu);
        a.Px = new byte[RailN * RailN * 4];
        for (int k = 0; k < RailN * RailN; k++) a.Px[k * 4 + 3] = 255;

        var s = a.S = new Sunk();
        var sr = a.Sr;
        SunkPlate(s, sr.transform, sp, FxMath.V3(0f, 0f, SunkFrontZ), FxMath.V3(1f, 1f, 1f), sr.flipX, sr.flipY, SpriteDrawMode.Simple, default, a.VPerUnit, a.Range.z, null, default);
        int order = sr.sortingOrder, layer = sr.sortingLayerID;
        if (order != 0 || layer != 0) { s.Sr.sortingLayerID = layer; s.Sr.sortingOrder = order; }
        var tex = s.Base = new Texture2D(RailN, RailN, TextureFormat.RGBA32, false) { name = "MrpRailLevel", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        FrontUpload(tex, a.Px);
        s.Block.SetTexture(BaseTexId, tex);
        s.Block.SetTexture(HTexId, map.Tex);
        s.Block.SetFloat(HOnId, 1f);
        s.Block.SetFloat(HMaxId, map.HMax);
        s.Block.SetFloat(BaseU0Id, a.Range.x);
        s.Block.SetFloat(BaseUsId, a.Range.y);
        s.Block.SetFloat(BaseV0Id, a.Range.z);
        s.Block.SetFloat(BaseVsId, a.Range.w);
        s.Block.SetFloat(LvlMaxId, RailLvlMax);
        s.Block.SetFloat(SilCutId, FrontDrawn);
        s.Block.SetFloat(SilRId, 0f);
        s.Block.SetFloat(RiseId, 1f);
        s.Block.SetFloat(FaceHId, DoorFaceH);
        s.Block.SetFloat(CoverId, 0f);
        s.Range = a.Range;
        return true;
    }

    // 点ごとに、一番近い手すりの画素の足元のまわりの升を控える。手すりの片側は床下の穴で水の升が無いので、まわりの一番深い升を水位にする
    private static void RailCells(FrontArt a, RailMap map, Matrix4x4 m, float fx, float fy, Vector2 pivot, float ppu)
    {
        a.RailCells = new int[RailN * RailN][];
        float cell = WaterSim.Cell;
        int skip = map.W * map.H > 20000 ? 4 : 2;
        for (int j = 0; j < RailN; j++) for (int i = 0; i < RailN; i++)
        {
            float px = (i + 0.5f) / RailN * map.W, py = (j + 0.5f) / RailN * map.H, best = float.MaxValue, bx = px, by = py;
            for (int y = 0; y < map.H; y += skip) for (int x = 0; x < map.W; x += skip)
            {
                float dx = x - px, dy = y - py, d = dx * dx + dy * dy;
                if (d >= best || map.Mask[y * map.W + x] == 0) continue;
                best = d; bx = x; by = y;
            }
            float wx = m.m03 + fx * (bx - pivot.x) / ppu, wy = m.m13 + fy * (by - pivot.y) / ppu;
            // 扉は背が高いので、その画素の真下の足元まで下ろして見る (扉の中ほどのまわりは壁で、水の升が無い)
            wy -= a.Door ? map.High[(int)by * map.W + (int)bx] / 255f * map.HMax : RailUp;
            RailScan.Clear();
            for (float oy = -RimReach; oy <= RimReach + 0.01f; oy += cell * 0.5f)
                for (float ox = -RimReach; ox <= RimReach + 0.01f; ox += cell * 0.5f)
                {
                    int c = WaterSim.CellOf(wx + ox, wy + oy);
                    if (!RailScan.Contains(c)) RailScan.Add(c);
                }
            a.RailCells[j * RailN + i] = RailScan.ToArray();
        }
    }

    // 点ごとの水位を書く。戻り値 = 一番深い所
    private static float RailLevels(FrontArt a, float full, ref bool dirty)
    {
        int top = 0;
        for (int k = 0; k < a.RailCells.Length; k++)
        {
            int best = 0;
            foreach (int c in a.RailCells[k]) best = Math.Max(best, WaterSim.DepthCell(c));
            top = Math.Max(top, best);
            RailLvl[k] = (byte)Math.Clamp((int)MathF.Round(best / full / RailLvlMax * 255f), 0, 255);
        }
        var px = a.Px;
        for (int j = 0; j < RailN; j++) for (int i = 0; i < RailN; i++)
        {
            // 升の境で水位が段にならないよう、隣とならす
            int k = j * RailN + i, l = i > 0 ? k - 1 : k, r = i < RailN - 1 ? k + 1 : k, d = j > 0 ? k - RailN : k, u = j < RailN - 1 ? k + RailN : k;
            int g = (RailLvl[k] * 4 + RailLvl[l] + RailLvl[r] + RailLvl[d] + RailLvl[u] + 4) >> 3, old = px[k * 4 + 1];
            if (g == old || Math.Abs(g - old) < 2 && g != 0 && old != 0) continue;
            px[k * 4 + 1] = (byte)g;
            dirty = true;
        }
        return top / full;
    }

    private static void RailClear()
    {
        foreach (var m in RailMaps)
        {
            if (m.Sp) UnityEngine.Object.Destroy(m.Sp);
            if (m.Tex) UnityEngine.Object.Destroy(m.Tex);
        }
        RailMaps.Clear();
    }
}
