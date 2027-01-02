using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 揺さぶられた天井から、板の欠片と粉が落ちる・切れた配線から火花が散る (自分の画面に映る範囲だけ・見た目だけ)。
// 1 回 = 1 枚の網目で、動きはシェーダ (MRP/HullDust) が時刻から決める。歩ける床の上にだけ落とす
internal static class HullDust
{
    private const float Life = 5.2f;
    private static readonly List<(GameObject Go, Mesh M, float Until)> Live = new();
    private static readonly List<Vector3> Vs = new(), Ns = new();
    private static readonly List<Vector2> U0 = new(), U1 = new();
    private static readonly List<int> Tris = new();
    private static Material _mat;

    internal static bool Any => Live.Count > 0;

    // (cx, cy) を中心に横 hw・縦 hh の範囲へ。power 0..1 = 量・sparks = 火花の塊の数
    internal static void Drop(float cx, float cy, float hw, float hh, float power, int sparks)
    {
        var src = MrpBundle.HullMaterials[1];
        if (!src || Live.Count > 8) return;
        if (!_mat)
        {
            _mat = new Material(src) { name = "MrpHullDust" };
            var d = Terrain.DamageMap.DecalMaterial;
            if (d) _mat.renderQueue = d.renderQueue;
        }
        Vs.Clear(); Ns.Clear(); U0.Clear(); U1.Clear(); Tris.Clear();
        float now = Time.time;
        int grit = (int)(8 + 34 * power), puff = (int)(5 + 12 * power);
        for (int i = 0; i < grit; i++)
            if (Spot(cx, cy, hw, hh, out float x, out float y)) Quad(x, y, FxMath.Range(1.3f, 2.4f), FxMath.Range(0.018f, 0.05f) * (FxMath.Value < 0.12f ? 1.8f : 1f), 0f, now + FxMath.Range(0f, 0.5f));
        for (int i = 0; i < puff; i++)
            if (Spot(cx, cy, hw, hh, out float x, out float y)) Quad(x, y, FxMath.Range(0.9f, 2f), FxMath.Range(0.2f, 0.42f), 1f, now + FxMath.Range(0f, 0.35f));
        for (int s = 0; s < sparks; s++)
        {
            if (!Spot(cx, cy, hw * 0.8f, hh * 0.8f, out float x, out float y)) continue;
            float at = now + FxMath.Range(0.05f, 0.7f), h = FxMath.Range(1.1f, 1.9f);
            for (int i = 0; i < 14; i++) Quad(x, y, h, FxMath.Range(0.014f, 0.03f), 2f, at + (i % 5) * FxMath.Range(0f, 0.06f));
            Hearing.At("strain_spark", x, y, 9f, 0.4f, pitch: FxMath.Range(0.92f, 1.1f), delay: at - now);
        }
        if (Vs.Count == 0) return;
        var m = new Mesh { name = "MrpHullDust" };
        m.vertices = Vs.ToArray();
        m.normals = Ns.ToArray();
        m.uv = U0.ToArray();
        m.uv2 = U1.ToArray();
        m.triangles = Tris.ToArray();
        // 網の前後は頂点の z でなく範囲の中心の z で決まる
        m.bounds = new Bounds(new Vector3(cx, cy, cy / 1000f - 0.0004f), new Vector3(hw * 2f + 4f, hh * 2f + 6f, 40f));
        var go = Roles.FxRoot.New("MrpHullDust");
        go.AddComponent<MeshFilter>().sharedMesh = m;
        go.AddComponent<MeshRenderer>().sharedMaterial = _mat;
        Live.Add((go, m, now + Life));
    }

    private static bool Spot(float cx, float cy, float hw, float hh, out float x, out float y)
    {
        for (int k = 0; k < 5; k++)
        {
            x = cx + FxMath.Range(-hw, hw);
            y = cy + FxMath.Range(-hh, hh);
            // 船の外に足した部屋 (格納庫など) は床の地図に載っていない
            if (Roles.Annex.Covers(x, y) || (Terrain.SolidMap.Valid && !Terrain.SolidMap.Solid(x, y))) return true;
        }
        x = y = 0f;
        return false;
    }

    private static void Quad(float x, float y, float h, float size, float kind, float at)
    {
        int v = Vs.Count;
        // 奥行きは足元の高さから (人と同じ式・少し手前)。同じ所に立つ人の頭の上へ落ちてくる
        var p = FxMath.V3(x, y, y / 1000f - 0.0004f);
        var n = FxMath.V3(h, size, kind);
        var u = FxMath.V2(at, FxMath.Value);
        for (int i = 0; i < 4; i++)
        {
            Vs.Add(p); Ns.Add(n); U1.Add(u);
            U0.Add(FxMath.V2(i is 0 or 3 ? -1f : 1f, i < 2 ? -1f : 1f));
        }
        Tris.Add(v); Tris.Add(v + 1); Tris.Add(v + 2); Tris.Add(v); Tris.Add(v + 2); Tris.Add(v + 3);
    }

    internal static void Tick(bool all = false)
    {
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            if (!all && Time.time < Live[i].Until && Live[i].Go) continue;
            if (Live[i].Go) Object.Destroy(Live[i].Go);
            if (Live[i].M) Object.Destroy(Live[i].M);
            Live.RemoveAt(i);
        }
    }
}
