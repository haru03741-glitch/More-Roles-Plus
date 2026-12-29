using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の庭園大浴場: 動く湯 (先に描いたコマを重ねて送る)・湯気・歩いて入れる湯船の深さ。
// 湯は溜まったままで流れないので、船の水の計算は使わず、間取りの湯船の形 (楕円と四角の重なり) から足元の深さを出す。
// 体の覆いは船の水と同じ物 (WaterWade・BodyCover) が、この深さと乳青色の材質で描く
internal static class SkyBath
{
    private const float Deep = 0.36f, Slope = 0.75f;  // 一番深い所 (腰まで)・縁からこの幅で深くなる
    private const float FrameSec = 0.16f, FloorZ = 4.99f;
    private const int Puffs = 22;
    private const float PuffAlpha = 0.34f;

    private struct Tub { public bool Oval; public float A, B, C, D; }

    private sealed class Reel
    {
        public Sprite[] Frames;
        public SpriteRenderer Now, Next;
        public bool Cover; // 不透明の湯面 (次のコマだけを重ねて送る)。そうでなければ 2 枚を入れ替わりに薄くする
        public int At = -1;
    }

    private struct Puff { public Transform T; public SpriteRenderer Sr; public float X, Y, Born, Life, Size, Drift; }

    private static readonly List<Tub> Tubs = new();
    private static readonly List<Rect> Dry = new();
    private static readonly List<Reel> Reels = new();
    private static readonly Puff[] Steam = new Puff[Puffs];
    private static readonly System.Random Rng = new();
    private static Material _wade, _cover;
    private static float _x0, _y0, _x1, _y1;
    private static bool _steam;

    internal static bool On => Tubs.Count > 0 && Athanasios.On;

    internal static void AddTub(bool oval, float a, float b, float c, float d)
    {
        if (Tubs.Count == 0) { _x0 = _y0 = float.MaxValue; _x1 = _y1 = float.MinValue; }
        Tubs.Add(new Tub { Oval = oval, A = a, B = b, C = c, D = d });
        _x0 = FxMath.Min(_x0, oval ? a - c : a); _x1 = FxMath.Max(_x1, oval ? a + c : c);
        _y0 = FxMath.Min(_y0, oval ? b - d : b); _y1 = FxMath.Max(_y1, oval ? b + d : d);
    }

    internal static void AddDry(float x0, float y0, float x1, float y1) => Dry.Add(new Rect(x0, y0, x1 - x0, y1 - y0));

    // 足元の湯の深さ (湯の外・桟橋と中の島の上は 0)
    internal static float Depth(Vector2 p)
    {
        if (!On || p.x < _x0 || p.x > _x1 || p.y < _y0 || p.y > _y1) return 0f;
        float inner = 0f;
        for (int i = 0; i < Tubs.Count; i++)
        {
            var t = Tubs[i];
            float d;
            if (t.Oval)
            {
                float u = (p.x - t.A) / t.C, v = (p.y - t.B) / t.D;
                d = (1f - MathF.Sqrt(u * u + v * v)) * FxMath.Min(t.C, t.D);
            }
            else d = FxMath.Min(FxMath.Min(p.x - t.A, t.C - p.x), FxMath.Min(p.y - t.B, t.D - p.y));
            if (d > inner) inner = d;
        }
        if (inner <= 0f) return 0f;
        for (int i = 0; i < Dry.Count; i++)
        {
            var r = Dry[i];
            if (p.x > r.xMin && p.x < r.xMax && p.y > r.yMin && p.y < r.yMax) return 0f;
        }
        return Deep * FxMath.Min(1f, 0.25f + inner / Slope);
    }

    internal static Material Wade => _wade ? _wade : _wade = Milky(MrpBundle.WadeMaterial, 2f);
    internal static Material Cover => _cover ? _cover : _cover = Milky(MrpBundle.WadeMaterial, 3f);

    // 体の覆いを、描いた湯と同じ乳青色にする
    private static Material Milky(Material src, float mode)
    {
        if (!src) return null;
        var m = new Material(src) { name = "MrpBath", hideFlags = HideFlags.DontUnloadUnusedAsset };
        m.SetFloat("_Mode", mode);
        m.SetColor("_Shallow", FxMath.Rgba(0.70f, 0.88f, 0.86f, 0.80f));
        m.SetColor("_Deep", FxMath.Rgba(0.68f, 0.85f, 0.83f, 0.95f));
        m.SetColor("_Abyss", FxMath.Rgba(0.65f, 0.82f, 0.80f, 0.97f));
        m.SetColor("_Outline", FxMath.Rgba(0.22f, 0.45f, 0.45f, 0.7f));
        m.SetColor("_Rim", FxMath.Rgba(0.93f, 1f, 0.98f, 0.8f));
        m.SetFloat("_Caustic", 0.04f);
        m.SetFloat("_Shaft", 0f);
        return m;
    }

    // A <絵> <コマ数> <横の数> <幅> <高さ> <x> <y> <1 単位の画素> <足元の y か F (床)>
    internal static void AddReel(GameObject root, string[] a, Func<string, float> num, Material mat)
    {
        float ppu = num(a[8]);
        var sheet = ButtonIcons.Decode("MapArt", a[1], ppu, FxMath.V2(0f, 0f));
        if (!sheet) return;
        int n = (int)num(a[2]), cols = (int)num(a[3]);
        float w = num(a[4]), h = num(a[5]);
        bool floor = a[9] == "F";
        var r = new Reel { Frames = new Sprite[n], Cover = floor };
        for (int i = 0; i < n; i++)
            r.Frames[i] = Sprite.Create(sheet.texture, new Rect(i % cols * w, sheet.texture.height - (i / cols + 1) * h, w, h), FxMath.V2(0f, 0f), ppu, 0, SpriteMeshType.FullRect);
        float z = floor ? FloorZ : num(a[9]) / 1000f;
        r.Now = Plate(root, a[1], num(a[6]), num(a[7]), z, mat);
        r.Next = Plate(root, a[1], num(a[6]), num(a[7]), z - 0.00005f, mat);
        Reels.Add(r);
    }

    private static SpriteRenderer Plate(GameObject root, string name, float x, float y, float z, Material mat)
    {
        var go = new GameObject(name) { layer = root.layer };
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3(x, y, z);
        var sr = go.AddComponent<SpriteRenderer>();
        if (mat) sr.sharedMaterial = mat;
        return sr;
    }

    internal static void BuildSteam(GameObject root, Material mat)
    {
        if (Tubs.Count == 0) return;
        var soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpBathSteam");
        for (int i = 0; i < Puffs; i++)
        {
            var sr = Plate(root, "Steam", 0f, 0f, 0f, mat);
            sr.sprite = soft;
            Steam[i] = new Puff { T = sr.transform, Sr = sr };
            Birth(ref Steam[i], Time.time - (float)Rng.NextDouble() * 5f);
        }
        _steam = true;
    }

    private static void Birth(ref Puff p, float now)
    {
        // 湯の上のどこかから立つ
        for (int k = 0; k < 12; k++)
        {
            p.X = _x0 + (float)Rng.NextDouble() * (_x1 - _x0);
            p.Y = _y0 + (float)Rng.NextDouble() * (_y1 - _y0);
            if (Depth(FxMath.V2(p.X, p.Y)) > 0f) break;
        }
        p.Born = now;
        p.Life = 4.5f + (float)Rng.NextDouble() * 3f;
        p.Size = 1.5f + (float)Rng.NextDouble() * 1.4f;
        p.Drift = -0.12f + (float)Rng.NextDouble() * 0.3f;
    }

    // Athanasios.Tick から。見える所にいる時だけ動かす
    internal static void Tick(float x, float y)
    {
        if (Reels.Count == 0 || x < _x0 - 8f || x > _x1 + 8f || y < _y0 - 6f || y > _y1 + 6f) return;
        float now = Time.time, t = now / FrameSec;
        int at = (int)t;
        float f = t - at;
        foreach (var r in Reels)
        {
            if (r.At != at)
            {
                r.At = at;
                r.Now.sprite = r.Frames[at % r.Frames.Length];
                r.Next.sprite = r.Frames[(at + 1) % r.Frames.Length];
            }
            r.Next.color = new Color(1f, 1f, 1f, f);
            if (!r.Cover) r.Now.color = new Color(1f, 1f, 1f, 1f - f * f);
        }
        if (!_steam) return;
        for (int i = 0; i < Puffs; i++)
        {
            ref var p = ref Steam[i];
            float u = (now - p.Born) / p.Life;
            if (u >= 1f) { Birth(ref p, now); u = 0f; }
            float s = p.Size * (0.6f + 0.9f * u);
            p.T.position = FxMath.V3(p.X + p.Drift * u * p.Life, p.Y + 0.3f + 1.5f * u, (p.Y - 0.4f) / 1000f);
            p.T.localScale = FxMath.V3(s * 1.5f, s, 1f);
            float a = 4f * u * (1f - u);
            p.Sr.color = new Color(0.95f, 0.99f, 1f, PuffAlpha * a);
        }
    }

    internal static void Clear()
    {
        foreach (var r in Reels) foreach (var s in r.Frames) if (s) UnityEngine.Object.Destroy(s);
        Reels.Clear();
        Tubs.Clear();
        Dry.Clear();
        _steam = false;
    }
}
