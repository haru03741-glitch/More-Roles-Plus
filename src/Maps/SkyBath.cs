using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の庭園大浴場: 動く湯 (先に描いたコマを重ねて送る)・湯気・歩いて入れる湯船の深さ。
// 湯は溜まったままなので、船の水の計算は使わず、間取りの湯船の形 (楕円と四角の重なり) から足元の深さと流れを出す。
// 読み口は船に流れ込んだ水と同じ (WaterSim.CurrentAt・DepthAt) なので、足を取られる・泳ぐ・流される・波紋・濡れた足跡もそのまま働く。
// 体の覆いは船の水と同じ物 (WaterWade・BodyCover) が、この深さと乳青色の材質で描く
internal static class SkyBath
{
    private const float Deep = 0.34f, Slope = 0.75f;  // 小さな湯船と湯の川の深さ (足を取られる・泳ぐ手前)・縁からこの幅で深くなる
    private const float PoolDeep = 0.5f, PoolSlope = 2.4f, PoolMin = 2.5f; // 滝を受ける大きな湯船は、真ん中ほど深く泳ぐ (足の着かない深さにはしない = 溺れない)
    private const float Stream = 0.45f, Plunge = 0.55f, PlungeFar = 1.7f;  // 湯の川の速さ・滝つぼから押し出される速さとその届く所 (単位/秒・単位)
    private const float FrameSec = 0.16f, FloorZ = 4.99f;
    private const int Puffs = 34, LeakPuffs = 9; // LeakPuffs = 湯の無い所で、管から漏れる蒸気だけの時の数
    private const float SeeX = 8.5f, SeeY = 5.5f; // 自分からこれより離れた湯は画面に映らない
    private const float PuffAlpha = 0.19f;

    private struct Tub { public bool Oval; public float A, B, C, D; }

    private sealed class Reel
    {
        public Sprite[] Frames;
        public SpriteRenderer Now, Next;
        public float X0, Y0, X1, Y1; // 絵の範囲
        public bool Shown;
        public bool Cover; // 不透明の湯面 (次のコマだけを重ねて送る)。そうでなければ 2 枚を入れ替わりに薄くする
        public int At = -1;
    }

    private struct Puff { public Transform T; public SpriteRenderer Sr; public float X, Y, Born, Life, Size, Drift; }

    private static readonly List<Tub> Tubs = new();
    private static readonly List<Rect> Dry = new();
    private struct Arc { public float X0, X1, Y, W, H; }
    private static readonly List<Arc> Arcs = new();
    private static readonly List<Vector3> Sprays = new();
    private static readonly List<Vector2> Leaks = new();
    private static readonly List<Reel> Reels = new();
    private static readonly Dictionary<string, Texture2D> Sheets = new();
    private static readonly Puff[] Steam = new Puff[Puffs];
    private static readonly System.Random Rng = new();
    private static Material _wade, _cover;
    private static float _x0, _y0, _x1, _y1;
    private static bool _steam;
    private static bool _bath, _calm; // 湯の近くにいるか・湯気を全部しまってあるか
    private static float _sx, _sy;

    internal static bool On => Tubs.Count > 0 && Athanasios.On;

    internal static void AddTub(bool oval, float a, float b, float c, float d)
    {
        if (Tubs.Count == 0) { _x0 = _y0 = float.MaxValue; _x1 = _y1 = float.MinValue; }
        Tubs.Add(new Tub { Oval = oval, A = a, B = b, C = c, D = d });
        _x0 = FxMath.Min(_x0, oval ? a - c : a); _x1 = FxMath.Max(_x1, oval ? a + c : c);
        _y0 = FxMath.Min(_y0, oval ? b - d : b); _y1 = FxMath.Max(_y1, oval ? b + d : d);
    }

    internal static void AddDry(float x0, float y0, float x1, float y1) => Dry.Add(new Rect(x0, y0, x1 - x0, y1 - y0));

    // 東西に渡る太鼓橋 (床は真ん中が h だけ高い弧)
    internal static void AddArc(float x0, float x1, float y, float w, float h) => Arcs.Add(new Arc { X0 = x0, X1 = x1, Y = y, W = w, H = h });

    // 滝の落ち口 (真ん中の x, y, 幅)。しぶきの霧が立つ
    internal static void AddSpray(float x, float y, float w) => Sprays.Add(FxMath.V3(x, y, w));

    // 排水溝の蓋や配管の継ぎ目。細い湯気が漏れる
    internal static void AddLeak(float x, float y) => Leaks.Add(FxMath.V2(x, y));

    // 足元の湯の深さ (湯の外・橋と中の島の上は 0)
    internal static float Depth(Vector2 p)
    {
        if (!On || p.x < _x0 || p.x > _x1 || p.y < _y0 || p.y > _y1) return 0f;
        float inner = 0f, pool = 0f;
        for (int i = 0; i < Tubs.Count; i++)
        {
            var t = Tubs[i];
            float d;
            if (t.Oval)
            {
                float u = (p.x - t.A) / t.C, v = (p.y - t.B) / t.D;
                d = (1f - MathF.Sqrt(u * u + v * v)) * FxMath.Min(t.C, t.D);
                if (d > pool && t.C > PoolMin && t.D > PoolMin) pool = d;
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
        for (int i = 0; i < Arcs.Count; i++)
        {
            var a = Arcs[i];
            if (p.x < a.X0 || p.x > a.X1) continue;
            float u = (2f * p.x - a.X0 - a.X1) / (a.X1 - a.X0);
            if (p.y > a.Y && p.y < a.Y + a.W + a.H * (1f - u * u)) return 0f;
        }
        float deep = Deep * FxMath.Min(1f, 0.25f + inner / Slope);
        return SkyGears.Shallow(p.x, p.y, pool > Slope ? deep + (PoolDeep - Deep) * FxMath.Min(1f, (pool - Slope) / PoolSlope) : deep);
    }

    // 船の水と同じ読み口 (WaterSim.CurrentAt)。湯の川は滝の落ち口へ流れ、滝つぼは外へ押し出す
    internal static float CurrentAt(Vector2 p, out float vx, out float vy)
    {
        vx = vy = 0f;
        float d = Depth(p);
        if (d <= 0f) return 0f;
        for (int i = 0; i < Tubs.Count; i++)
        {
            var t = Tubs[i];
            if (t.Oval || t.C - t.A < 15f || p.x < t.A || p.x > t.C || p.y < t.B || p.y > t.D) continue;
            float lip = Lip(t);
            vx = Stream * FxMath.Clamp(lip - p.x, -1f, 1f);
            return d;
        }
        for (int i = 0; i < Sprays.Count; i++)
        {
            var s = Sprays[i];
            float side = p.x - s.x, down = s.y - p.y;
            if (FxMath.Abs(side) > s.z * 0.5f + 0.3f || down < -0.3f || down > PlungeFar) continue;
            float k = Plunge * (1f - FxMath.Max(0f, down) / PlungeFar);
            vx = k * side / (s.z * 0.5f + 0.3f);
            vy = -k;
            return d;
        }
        return d;
    }

    // 湯の川が落ちる所: 川の範囲の中にある、川より下の滝の真ん中
    private static float Lip(in Tub t)
    {
        float sum = 0f, n = 0f;
        for (int i = 0; i < Sprays.Count; i++)
        {
            var s = Sprays[i];
            if (s.x < t.A || s.x > t.C || s.y > t.B) continue;
            sum += s.x * s.z;
            n += s.z;
        }
        return n > 0f ? sum / n : (t.A + t.C) * 0.5f;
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
        // 同じ絵を何か所にも置く物 (風車・灯) は、1 枚を分け合う
        if (!Sheets.TryGetValue(a[1], out var sheet))
        {
            var sp = ButtonIcons.Decode("MapArt", a[1], ppu, FxMath.V2(0f, 0f), pack: true);
            Sheets[a[1]] = sheet = sp ? Athanasios.Keep(sp) : null;
        }
        if (!sheet) return;
        int n = (int)num(a[2]), cols = (int)num(a[3]);
        float w = num(a[4]), h = num(a[5]);
        bool floor = a[9] == "F";
        var r = new Reel { Frames = new Sprite[n], Cover = floor };
        for (int i = 0; i < n; i++)
            r.Frames[i] = Sprite.Create(sheet, new Rect(i % cols * w, sheet.height - (i / cols + 1) * h, w, h), FxMath.V2(0f, 0f), ppu, 0, SpriteMeshType.FullRect);
        float z = floor ? FloorZ : num(a[9]) / 1000f;
        r.Now = Plate(root, a[1], num(a[6]), num(a[7]), z, mat);
        r.Next = Plate(root, a[1], num(a[6]), num(a[7]), z - 0.00005f, mat);
        r.X0 = num(a[6]); r.Y0 = num(a[7]); r.X1 = r.X0 + w / ppu; r.Y1 = r.Y0 + h / ppu;
        r.Now.enabled = r.Next.enabled = false;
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
            Birth(ref Steam[i], SkyClock.Now - (float)Rng.NextDouble() * 5f);
        }
        _steam = true;
    }

    private static void Birth(ref Puff p, float now)
    {
        if (_bath && Sprays.Count > 0 && Rng.NextDouble() < 0.4)
        {
            var s = Sprays[Rng.Next(Sprays.Count)];
            if (FxMath.Abs(s.x - _sx) < SeeX && FxMath.Abs(s.y - _sy) < SeeY)
            {
                p.X = s.x + ((float)Rng.NextDouble() - 0.5f) * s.z;
                p.Y = s.y;
                p.Born = now;
                p.Life = 1.6f + (float)Rng.NextDouble() * 1.2f;
                p.Size = 0.8f + (float)Rng.NextDouble() * 0.7f;
                p.Drift = -0.15f + (float)Rng.NextDouble() * 0.3f;
                return;
            }
        }
        if (Leaks.Count > 0 && (!_bath || Rng.NextDouble() < 0.3))
        {
            var s = Leaks[Rng.Next(Leaks.Count)];
            if (FxMath.Abs(s.x - _sx) < SeeX && FxMath.Abs(s.y - _sy) < SeeY)
            {
                p.X = s.x + ((float)Rng.NextDouble() - 0.5f) * 0.3f;
                p.Y = s.y - 0.2f;
                p.Born = now;
                p.Life = 1.8f + (float)Rng.NextDouble() * 1.2f;
                p.Size = 0.45f + (float)Rng.NextDouble() * 0.35f;
                p.Drift = -0.1f + (float)Rng.NextDouble() * 0.2f;
                return;
            }
        }
        if (!_bath) // 機関区画: 管の漏れ口からだけ、まばらに立つ
        {
            p.X = -999f;
            p.Born = now;
            p.Life = 0.5f + (float)Rng.NextDouble();
            return;
        }
        // 湯の上のどこかから立つ
        for (int k = 0; k < 12; k++)
        {
            // 自分の周りだけで立てる (広い湯の全部に撒くと、目の前が薄くなる)
            p.X = _sx + ((float)Rng.NextDouble() - 0.5f) * 2f * SeeX;
            p.Y = _sy + ((float)Rng.NextDouble() - 0.5f) * 2f * SeeY;
            if (Depth(FxMath.V2(p.X, p.Y)) > 0f) break;
            if (k == 11) p.X = -999f; // 近くに湯が無い
        }
        p.Born = now;
        p.Life = 4.5f + (float)Rng.NextDouble() * 3f;
        p.Size = 1.5f + (float)Rng.NextDouble() * 1.4f;
        p.Drift = -0.12f + (float)Rng.NextDouble() * 0.3f;
    }

    // Athanasios.Tick から。見える所にいる時だけ動かす
    internal static void Tick(float x, float y)
    {
        if (Reels.Count == 0) return;
        _sx = x; _sy = y;
        float now = SkyClock.Now, t = now / FrameSec;
        int at = (int)t;
        float f = t - at;
        foreach (var r in Reels)
        {
            bool see = x > r.X0 - SeeX && x < r.X1 + SeeX && y > r.Y0 - SeeY && y < r.Y1 + SeeY;
            if (see != r.Shown) { r.Shown = see; r.Now.enabled = r.Next.enabled = see; }
            if (!see) continue;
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
        bool bath = x > _x0 - 8f && x < _x1 + 8f && y > _y0 - 6f && y < _y1 + 6f;
        bool near = bath || LeakNear(x, y);
        if (!near)
        {
            if (_calm) return;
            _calm = true;
            for (int i = 0; i < Puffs; i++) { Steam[i].Born = -999f; Steam[i].Sr.color = new Color(1f, 1f, 1f, 0f); }
            return;
        }
        if (bath != _bath || _calm)
        {
            _bath = bath;
            _calm = false;
            for (int i = 0; i < Puffs; i++) { Steam[i].Born = -999f; Steam[i].Sr.color = new Color(1f, 1f, 1f, 0f); }
        }
        int live = bath ? Puffs : LeakPuffs;
        for (int i = 0; i < live; i++)
        {
            ref var p = ref Steam[i];
            float u = (now - p.Born) / p.Life;
            if (SkyClock.Back && (u < 0f || u >= 1f)) { p.Sr.color = new Color(1f, 1f, 1f, 0f); continue; } // 逆再生の間は、今ある粒が出た所へ吸い込まれるだけ
            if (u < 0f) u = 1f; // 戻した時刻より後に立つはずだった粒は、立て直す
            if (p.X < -900f && u < 1f) continue; // 近くに出る所が無かった粒は、寿命まで休む
            if (!SkyClock.Back && (u >= 1f || FxMath.Abs(p.X - x) > SeeX * 1.6f || FxMath.Abs(p.Y - y) > SeeY * 1.8f)) { Birth(ref p, now); u = 0f; }
            float s = p.Size * (0.6f + 0.9f * u);
            p.T.localPosition = FxMath.V3(p.X + p.Drift * u * p.Life, p.Y + 0.3f + 1.5f * u, (p.Y - 0.4f) / 1000f);
            p.T.localScale = FxMath.V3(s * 1.5f, s, 1f);
            float a = 4f * u * (1f - u);
            p.Sr.color = new Color(0.95f, 0.99f, 1f, PuffAlpha * a);
        }
    }

    private static bool LeakNear(float x, float y)
    {
        foreach (var q in Leaks) if (FxMath.Abs(q.x - x) < SeeX && FxMath.Abs(q.y - y) < SeeY) return true;
        return false;
    }

    internal static void Clear()
    {
        _bath = _calm = false;
        foreach (var r in Reels) foreach (var s in r.Frames) if (s) UnityEngine.Object.Destroy(s);
        Reels.Clear();
        Sheets.Clear();
        Tubs.Clear();
        Dry.Clear();
        Arcs.Clear();
        Sprays.Clear();
        Leaks.Clear();
        _steam = false;
    }
}
