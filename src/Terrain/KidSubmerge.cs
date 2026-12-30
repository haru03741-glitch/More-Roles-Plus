using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 家具の子に付いた絵 (机の端末・緊急ボタン・ベッドの覆い・燃料缶・マネキンの帽子)。家具の水面の板は家具の絵の形しか覆わないので、
// 子の絵の形の板を別に重ねる。高さは家具の絵に描き込まれているのと同じに測る: 真下の家具の床の線からの高さを、家具の天板の高さで頭打ちにする。
// 板は家具の板の子に置くので、出し入れと片付け・家具の動きには何もしなくてよい
internal static partial class PropSim
{
    private sealed class Kid
    {
        public Sunk S;
        public SpriteRenderer Sr;
        public IntPtr Sp; // 板を作った時の絵 (コマ送りで替わったら作り直す)
        public bool On;
    }

    private static void KidsFind(Prop p, Sunk s, SpriteRenderer own, byte[] baseCol, Vector4 baseUv)
    {
        if (baseCol == null || own.drawMode != SpriteDrawMode.Simple || !UvMap(own.sprite, out s.Au, out s.Bu, out s.Av, out s.Bv)) return;
        s.Line = baseCol;
        s.LineUv = baseUv;
        if (_frontGen != GameClock.TerrainGen) FrontCollect();
        HashSet<int> others = null;
        foreach (var sr in p.Tr.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (!sr || sr.Pointer == own.Pointer || !sr.sprite || sr.drawMode != SpriteDrawMode.Simple || sr.name.StartsWith("Mrp", StringComparison.Ordinal)
                || sr.sprite.name.Contains("shadow", StringComparison.OrdinalIgnoreCase)) continue;
            if (others == null)
            {
                others = new HashSet<int>();
                foreach (var q in Furnished) if (q != p && q.Tr) others.Add(q.Tr.GetInstanceID());
                foreach (var f in FrontArts) if (f.Sr && !f.Drawn) others.Add(f.Sr.transform.GetInstanceID()); // 机の上の端末として板を持つ絵
            }
            // 自分の板を持つ別の家具の中の絵は、その家具が受け持つ
            bool taken = false;
            for (var t = sr.transform; t && t.Pointer != p.Tr.Pointer; t = t.parent) if (others.Contains(t.GetInstanceID())) { taken = true; break; }
            if (!taken) (s.Kids ??= new List<Kid>()).Add(new Kid { Sr = sr });
        }
    }

    // 分けて動かす箱の山は、箱を抜いた跡を子の絵 (名前の末尾が -patch) でふさいである。家具の絵だけを見ると跡の所だけ床の線が高くなり、
    // 水際が山形に盛り上がるので、ふさいだ絵の下の縁まで床の線を下げる
    private static void PatchLine(Prop p, SpriteRenderer own, byte[] line, Vector4 uv)
    {
        if (line == null || own.flipY || !UvMap(own.sprite, out float au, out float bu, out float av, out float bv)) return;
        float px = own.flipX ? -1f : 1f;
        foreach (var sr in p.Tr.GetComponentsInChildren<SpriteRenderer>(false))
        {
            if (!sr || !sr.enabled || sr.flipY || !sr.sprite || !sr.sprite.name.EndsWith("-patch", StringComparison.Ordinal)) continue;
            var low = SpriteFloorLine(sr.sprite, false, 1f, out _, out _, out var kuv);
            if (low == null || !UvMap(sr.sprite, out float kau, out float kbu, out float kav, out float kbv)) continue;
            var rel = p.Tr.worldToLocalMatrix * sr.transform.localToWorldMatrix;
            for (int c = 0; c < BaseCols; c++)
            {
                float x = (kuv.x + (c + 0.5f) / BaseCols / kuv.y - kbu) / kau * (sr.flipX ? -1f : 1f), y = (kuv.z + low[c] / 255f * kuv.w - kbv) / kav;
                float qx = rel.m00 * x + rel.m01 * y + rel.m03, qy = rel.m10 * x + rel.m11 * y + rel.m13;
                int at = (int)((au * qx * px + bu - uv.x) * uv.y * BaseCols);
                if (at < 0 || at >= BaseCols) continue;
                line[at] = Math.Min(line[at], (byte)Math.Clamp((int)MathF.Round((av * qy + bv - uv.z) / uv.w * 255f), 0, 255));
            }
        }
    }

    // 家具の板と同じ水位にする (家具の板が出ている間だけ呼ぶ)
    private static void KidsLevel(Prop p, Sunk s, float lvl, float cover, float top, bool moved)
    {
        if (s.Kids == null) return;
        foreach (var k in s.Kids)
        {
            var sr = k.Sr;
            // 帽子などは持ち去られると家具の子でなくなる
            bool on = sr && sr.enabled && sr.gameObject.activeInHierarchy && sr.color.a >= FrontDrawn && sr.transform.IsChildOf(p.Tr);
            var sp = on ? sr.sprite : null;
            if (!sp)
            {
                if (k.On && k.S.Go) k.S.Go.SetActive(false);
                k.On = false;
                continue;
            }
            bool fresh = k.S == null || k.Sp != sp.Pointer;
            if (fresh)
            {
                if (k.S != null) PlateDestroy(k.S);
                k.Sp = sp.Pointer;
                k.S = KidMake(p, s, sr, sp);
                k.On = false;
            }
            if (k.S.Failed) continue;
            bool back = !k.On;
            // 手前の家具が動いたら、出ている間でも抜き型を作り直す
            if (back || k.S.OccDirty)
            {
                k.S.Go.SetActive(true);
                k.On = true;
                // 影の中: 家具の写しは手前にある子の形を抜いてあるので、そこを子の写しが描く
                if (k.S.OccDirty)
                {
                    var b = k.S.Sr.bounds;
                    Vector3 mn = b.min, mx = b.max;
                    OccSrs.Clear();
                    FrontSprites(Rect.MinMaxRect(mn.x, mn.y, mx.x, mx.y), sr.transform.position.z, OccSrs, p);
                    SunkOccFill(k.S);
                }
                SunkShadow(k.S);
            }
            if (!fresh && !moved && !back) continue;
            k.S.Block.SetFloat(LvlId, lvl);
            k.S.Block.SetFloat(CoverId, cover);
            k.S.Block.SetFloat(FaceHId, top);
            k.S.Sr.SetPropertyBlock(k.S.Block);
            if (k.S.Shadow) k.S.Shadow.SetPropertyBlock(k.S.Block);
        }
    }

    private static Sunk KidMake(Prop p, Sunk s, SpriteRenderer sr, Sprite sp)
    {
        var k = new Sunk { Failed = true };
        var own = p.Tr.GetComponent<SpriteRenderer>();
        if (!own || !UvMap(sp, out float au, out float bu, out float av, out float bv)) return k;
        var mesh = SpriteFloorLine(sp, sr.flipY, sr.transform.lossyScale.y, out float vPerUnit, out _, out var uv);
        if (mesh == null) return k;
        var rel = p.Tr.worldToLocalMatrix * sr.transform.localToWorldMatrix;
        // 逆の写しは x, y だけで出す (奥行きの倍率が 0 の絵では 4x4 の逆が無い)
        float det = rel.m00 * rel.m11 - rel.m01 * rel.m10;
        if (MathF.Abs(det) < 1e-9f) return k;
        float fx = sr.flipX ? -1f : 1f, fy = sr.flipY ? -1f : 1f, px = own.flipX ? -1f : 1f, py = own.flipY ? -1f : 1f;
        float midY = (uv.z + uv.w * 0.5f - bv) / av * fy;
        var vs = new float[BaseCols];
        float lo = float.MaxValue, hi = float.MinValue;
        for (int c = 0; c < BaseCols; c++)
        {
            // 列の真ん中 → 家具の絵の列 → その列の床の線 → 子の絵の v
            float x = (uv.x + (c + 0.5f) / BaseCols / uv.y - bu) / au * fx;
            float qx = rel.m00 * x + rel.m01 * midY + rel.m03;
            int line = Math.Clamp((int)((s.Au * qx * px + s.Bu - s.LineUv.x) * s.LineUv.y * BaseCols), 0, BaseCols - 1);
            float qy = (s.LineUv.z + s.Line[line] / 255f * s.LineUv.w - s.Bv) / s.Av * py;
            float y = (rel.m00 * (qy - rel.m13) - rel.m10 * (qx - rel.m03)) / det;
            vs[c] = av * y * fy + bv;
            // 家具より手前の床に立つ物は、自分の下の縁が床
            if (fy > 0f) vs[c] = Math.Min(vs[c], uv.z + mesh[c] / 255f * uv.w);
            lo = Math.Min(lo, vs[c]);
            hi = Math.Max(hi, vs[c]);
        }
        // 範囲は影の写しの抜き型 (_FrontMask) にも使うので、床の線だけでなく子の絵の全体を入れる
        lo = Math.Min(lo, uv.z);
        hi = Math.Max(hi, uv.z + uv.w);
        float dv = Math.Max(hi - lo, 1e-4f);
        var col = new byte[BaseCols];
        for (int c = 0; c < BaseCols; c++) col[c] = (byte)Math.Clamp((int)MathF.Round((vs[c] - lo) / dv * 255f), 0, 255);
        k.Failed = false;
        SunkPlate(k, s.Go.transform, sp, FxMath.V3(0f, 0f, 0f), FxMath.V3(1f, 1f, 1f), sr.flipX, sr.flipY, SpriteDrawMode.Simple, default, vPerUnit, lo, col, V4(uv.x, uv.y, lo, dv));
        // 子の絵とぴったり同じ場所・すぐ手前
        var tr = k.Go.transform;
        tr.localScale = FxMath.V3(MathF.Sqrt(rel.m00 * rel.m00 + rel.m10 * rel.m10), (det < 0f ? -1f : 1f) * MathF.Sqrt(rel.m01 * rel.m01 + rel.m11 * rel.m11), 1f);
        tr.localRotation = Quaternion.Euler(0f, 0f, MathF.Atan2(rel.m10, rel.m00) * 57.29578f);
        var at = sr.transform.position;
        tr.position = FxMath.V3(at.x, at.y, at.z + SunkFrontZ);
        k.Sr.sortingLayerID = sr.sortingLayerID;
        k.Sr.sortingOrder = sr.sortingOrder;
        k.Block.SetFloat(SilRId, 0f);
        k.Block.SetFloat(SilCutId, FrontDrawn);
        if (p.Upright) k.Block.SetFloat(RiseId, 1f);
        if (p.Deep) k.Block.SetFloat(FlatTopId, 1f);
        return k;
    }

    // 奥行きの倍率が 0 の絵 (壁の端末に多い) の子は、どこに置いても同じ奥行きになり、絵の手前に出せない。
    // 倍率だけを 1 に直す (子の奥行きは元のまま)
    private static void DeepenZ(Transform tr)
    {
        for (var t = tr; t; t = t.parent)
        {
            Vector3 s = t.localScale;
            if (MathF.Abs(s.z) > 0.001f) continue;
            // 親から順に並ぶので、直した順に下の絵の奥行きが決まる
            var all = t.GetComponentsInChildren<Transform>(true);
            int n = all.Length;
            var zs = new float[n];
            for (int i = 0; i < n; i++) zs[i] = all[i].position.z;
            t.localScale = FxMath.V3(s.x, s.y, 1f);
            for (int i = 0; i < n; i++)
            {
                Vector3 p = all[i].position;
                if (p.z != zs[i]) all[i].position = FxMath.V3(p.x, p.y, zs[i]);
            }
        }
    }
}
