using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 段々の床の高低差を、空気の遠近で見せる。自分より下の段は、間の空気の分だけ霞んで見え、石段を下りるにつれて晴れる。
// 段の境ごとに 1 組の霞の板があり、その境より下の全部を覆う。境を越えて高い所にいるほど濃い。
// 2 段下は板が 2 枚重なるので、深いほど濃くなる
internal static class Terraces
{
    private const float PerStep = 0.2f, Follow = 2.2f; // 1 段下の霞の濃さ・濃さが追いつく速さ (毎秒)
    private const float FrontZ = 0.002f;                // 段の上の人と屋根より手前

    private sealed class Band
    {
        public float Y0, Y1, Now, Drawn = -1f;           // 境の崖の下と上
        public bool Edge;
        public readonly List<SpriteRenderer> Plates = new();
    }

    private static readonly Band[] Bands = { new(), new(), new() };
    private static readonly List<Rect> Stages = new();
    private static bool _on;

    // level = 境の下の段の番号 (0 が一番下)・top = 崖の上の縁 (0 = ぼかす縁の無い板)
    internal static void AddBand(GameObject root, int level, float x0, float y0, float x1, float y1, float top)
    {
        if (level < 0 || level >= Bands.Length) return;
        var b = Bands[level];
        Plate(b, root, x0, y0, x1, y1, false);
        if (top > y1)
        {
            b.Y0 = y1; b.Y1 = top; b.Edge = true;
            Plate(b, root, x0, y1, x1, top, true);
        }
        _on = true;
    }

    // 張り出した舞台は、崖の途中にあっても上の段の高さ
    internal static void AddStage(float x0, float y0, float x1, float y1) => Stages.Add(new Rect(x0, y0, x1 - x0, y1 - y0));

    private static void Plate(Band b, GameObject root, float x0, float y0, float x1, float y1, bool fade)
    {
        var sp = fade ? FxSprites.Rect(4, 64, (_, y) => 0.5f - y, "MrpTerraceFade") : FxSprites.Rect(4, 4, (_, _) => 1f, "MrpTerraceFlat");
        var go = new GameObject("Haze") { layer = root.layer };
        go.transform.SetParent(root.transform, false);
        var size = sp.bounds.size;
        go.transform.position = FxMath.V3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, FrontZ);
        go.transform.localScale = FxMath.V3((x1 - x0) / size.x, (y1 - y0) / size.y, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.enabled = false;
        b.Plates.Add(sr);
    }

    internal static void Tick(float x, float y, Material mat)
    {
        if (!_on) return;
        for (int i = 0; i < Stages.Count; i++)
        {
            var r = Stages[i];
            if (x > r.xMin && x < r.xMax && y > r.yMin && y < r.yMax) { y = r.yMax + 0.2f; break; }
        }
        float step = Time.fixedDeltaTime * Follow;
        foreach (var b in Bands)
        {
            if (!b.Edge) continue;
            float want = FxMath.Clamp01((y - b.Y0) / (b.Y1 - b.Y0));
            b.Now = b.Now < want ? FxMath.Min(want, b.Now + step) : FxMath.Max(want, b.Now - step);
            if (MathF.Abs(b.Now - b.Drawn) < 0.004f) continue;
            b.Drawn = b.Now;
            var c = new Color(0.60f, 0.74f, 0.80f, PerStep * b.Now);
            foreach (var sr in b.Plates)
            {
                if (mat && sr.sharedMaterial != mat) sr.sharedMaterial = mat;
                sr.enabled = b.Now > 0.004f;
                sr.color = c;
            }
        }
    }

    internal static void Clear()
    {
        foreach (var b in Bands) { b.Plates.Clear(); b.Now = 0f; b.Drawn = -1f; b.Edge = false; }
        Stages.Clear();
        _on = false;
    }
}
