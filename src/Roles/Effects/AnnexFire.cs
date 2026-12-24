using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 別の空間 (会場) の中の小さな火。会場は火の計算 (FireSim) の格子の外なので、火の点ごとに 1 枚のタイルを持ち、
// 船の火と同じ並びの絵 (FireArt のタイル: 1 画素 = 1 升・R 炎・G 熱・A 開いた升と焦げ) を同じシェーダ (MRP/Fire) で描く。
//   - 燃え広がらない: 火の点は決まった半径の中だけ燃え、燃える物 (油・紙・花) が尽きると消える。燃えた床には焦げが残る。
//   - 水で消える: 足元に水が来たら湯気を上げて消える (水位は端末ごとなので見た目だけ)。
//   - 近くの幕の布を焦がし続ける。
// 損傷の列から全員の端末で同じ点・同じ長さで出る。RPC は増やさない。
internal static class AnnexFire
{
    private const int MaxSpots = 8;
    private const float Redraw = 0.1f;
    private const float Grow = 0.5f, Fade = 2.2f, Quench = 0.6f;
    private const float QuenchDepth = 0.05f;   // この深さの水で消える

    private sealed class Spot
    {
        internal float X, Y, Radius, Life, Born, Strength, QuenchAt = -1f, LastDraw = -10f;
        internal int Seed;
        internal float[] Char;
        internal byte[] Px;
        internal Texture2D Tex;
        internal Sprite Sp;
        internal GameObject Floor;
        internal SpriteRenderer FloorSr, FloorShadow;
        internal GameObject[] Flame;
        internal SpriteRenderer[] FlameSr, FlameShadow;
        internal Sprite[] FlameSp;
        internal bool[] RowOn, RowShown;
        internal bool Burning = true;
    }

    private static readonly List<Spot> Spots = new();
    private static Transform _root;
    private static float _floorZ;
    private static bool _hidden;
    internal static int Made;

    // 会場ができた時 (全員の端末で)。floorZ = 火の床の板の奥行き (会場の床と水面の手前)
    internal static void Build(Transform root, float floorZ)
    {
        Clear();
        _root = root;
        _floorZ = floorZ;
    }

    // 火を付ける (損傷の列から・全員の端末で同じ値)。radius = 燃える範囲 (単位)・life = 燃える秒・strength = 炎の大きさ 0〜1
    internal static void Ignite(float x, float y, float radius, float life, float strength, int seed)
    {
        if (!_root || !FireArt.EnsureLayout() || WaterSim.Cell <= 0f) return;
        // 同じ所の火は燃え直す (重ねない)
        foreach (var o in Spots)
        {
            float dx = o.X - x, dy = o.Y - y;
            if (dx * dx + dy * dy > 0.25f * 0.25f) continue;
            o.Life = FxMath.Max(o.Life, Time.time - o.Born + life);
            o.Strength = FxMath.Max(o.Strength, strength);
            o.QuenchAt = -1f;
            o.Burning = true;
            return;
        }
        if (Spots.Count >= MaxSpots) { Drop(Spots[0]); Spots.RemoveAt(0); }
        int tc = FireSim.TileCells;
        var s = new Spot
        {
            X = x, Y = y, Radius = FxMath.Min(radius, tc * 0.5f * WaterSim.Cell * 0.9f), Life = life, Strength = strength,
            Born = Time.time, Seed = seed, Char = new float[tc * tc], Px = new byte[FireArt.TexW * FireArt.TexH * 4],
        };
        Spots.Add(s);
        Made++;
        FireFx.Ignited.Add((x, y));
    }

    // 毎 tick (会場の Frame から)
    internal static void Tick()
    {
        if (Spots.Count == 0 || RewindPlayback.Active) return;
        float now = Time.time;
        foreach (var s in Spots)
        {
            if (!s.Burning || now - s.LastDraw < Redraw) continue;
            float dt = s.LastDraw < 0f ? Redraw : FxMath.Min(0.5f, now - s.LastDraw);
            s.LastDraw = now;
            if (s.QuenchAt < 0f && WaterSim.CurrentAt(FxMath.V2(s.X, s.Y), out _, out _) > QuenchDepth)
            {
                s.QuenchAt = now;
                for (int k = 0; k < 4; k++) FireFx.Vapor.Add((s.X + (k - 1.5f) * 0.12f, s.Y));
            }
            float f = Fuel(s, now);
            if (f > 0f) FuneralHall.ScorchVeils(s.X, s.Y, s.Radius * 2.5f, 0.1f * f * dt);
            Draw(s, f, dt);
            if (f <= 0f && now - s.Born > Grow) { s.Burning = false; DropFlames(s); }
        }
    }

    // 燃える量 (0〜1): 付いてすぐ大きくなり、燃える物が尽きる前に小さくなって消える。水が来たら急に消える
    private static float Fuel(Spot s, float now)
    {
        float age = now - s.Born;
        float f = FxMath.Clamp01(age / Grow) * FxMath.Clamp01((s.Life - age) / Fade);
        if (s.QuenchAt >= 0f) f *= FxMath.Clamp01(1f - (now - s.QuenchAt) / Quench);
        return f * s.Strength;
    }

    private static unsafe void Draw(Spot s, float f, float dt)
    {
        int tc = FireSim.TileCells, tw = FireArt.TexW, th = FireArt.TexH, side = FireArt.Side;
        float cell = WaterSim.Cell, rc = s.Radius / cell;
        float cx = side + tc * 0.5f, cy = 1 + tc * 0.5f;
        int strips = tc / FireArt.StripRows;
        s.RowOn ??= new bool[strips];
        System.Array.Clear(s.RowOn, 0, s.RowOn.Length);
        bool flaming = false;
        fixed (byte* px = s.Px)
        {
            for (int py = 0; py < th; py++)
                for (int x = 0; x < tw; x++)
                {
                    byte* p = px + (py * tw + x) * 4;
                    bool own = x >= side && py >= 1 && x < tc + side && py <= tc;
                    if (!own) { p[0] = p[1] = p[2] = 0; p[3] = FireArt.OpenA; continue; }
                    int k = (py - 1) * tc + (x - side);
                    float dx = x + 0.5f - cx, dy = py + 0.5f - cy, d = System.MathF.Sqrt(dx * dx + dy * dy);
                    float w = 1f - d / rc;
                    // 広い空間では、壁の上と床の大扉の口へははみ出さない
                    if (AnnexPool.On && d < rc * 1.8f && !AnnexPool.FloorAt(s.X + dx * cell, s.Y + dy * cell)) { p[0] = p[1] = p[2] = 0; p[3] = FireArt.OpenA; continue; }
                    float burn = 0f, heat = 0f;
                    if (w > 0f && f > 0f)
                    {
                        // 升ごとの燃え方のばらつき (同じ火なら全員同じ)
                        float h = Hash(k, s.Seed);
                        burn = f * FxMath.Clamp01(w * 1.6f) * (0.55f + 0.45f * h);
                        if (burn < 0.08f) burn = 0f;
                    }
                    float wg = 1f - d / (rc * 1.8f);
                    if (wg > 0f && f > 0f) heat = f * wg;
                    if (burn > 0f) s.Char[k] = FxMath.Min(1f, s.Char[k] + burn * dt * 0.35f);
                    p[0] = (byte)(burn * 255f);
                    p[1] = (byte)(heat * 255f);
                    p[2] = 0;
                    p[3] = (byte)(FireArt.OpenA + s.Char[k] * (255 - FireArt.OpenA));
                    if (burn > 0f) { s.RowOn[(py - 1) / FireArt.StripRows] = true; flaming = true; }
                }
        }
        Ensure(s, flaming);
        fixed (byte* b = s.Px) s.Tex.LoadRawTextureData((System.IntPtr)b, s.Px.Length);
        s.Tex.Apply(false, false);
        Show(s);
    }

    private static void Ensure(Spot s, bool flaming)
    {
        int tc = FireSim.TileCells, tw = FireArt.TexW, th = FireArt.TexH, side = FireArt.Side;
        float cell = WaterSim.Cell;
        float wx = s.X - (side + tc * 0.5f) * cell, wy = s.Y - (1 + tc * 0.5f) * cell;
        if (!s.Floor)
        {
            s.Tex = new Texture2D(tw, th, TextureFormat.RGBA32, false) { name = "MrpAnnexFire", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            s.Sp = Sprite.Create(s.Tex, new Rect(0, 0, tw, th), Vector2.zero, 1f / cell, 0, SpriteMeshType.FullRect);
            s.Sp.name = "MrpAnnexFire";
            s.Floor = FxRoot.New("MrpAnnexFireFloor", 0, _root);
            s.Floor.transform.position = FxMath.V3(wx, wy, _floorZ);
            s.FloorSr = s.Floor.AddComponent<SpriteRenderer>();
            s.FloorSr.sprite = s.Sp;
            s.FloorSr.sharedMaterial = MrpBundle.FireFloorMaterial;
            s.FloorShadow = ShadowView.Copy(s.Floor, s.Sp, ShadowView.FireFloor, Color.white, 0f);
        }
        if (!flaming || s.Flame != null) return;
        // 炎の板: 行ごとに 1 枚。人と同じ奥行きの決まり (y / 1000) で帯の下の縁に立つ (船の火と同じ)
        int n = tc / FireArt.StripRows;
        s.Flame = new GameObject[n];
        s.FlameSr = new SpriteRenderer[n];
        s.FlameSp = new Sprite[n];
        s.FlameShadow = new SpriteRenderer[n];
        s.RowShown = new bool[n];
        for (int r = 0; r < n; r++)
        {
            var sp = Sprite.Create(s.Tex, new Rect(0, r * FireArt.StripRows, tw, FireArt.StripRows + 2 + FireArt.Up), Vector2.zero, 1f / cell, 0, SpriteMeshType.FullRect);
            sp.name = "MrpAnnexFlame";
            var go = FxRoot.New("MrpAnnexFlame", 0, _root);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.enabled = false;
            sr.sprite = sp;
            sr.sharedMaterial = MrpBundle.FlameMaterial;
            sr.color = FxMath.Rgba(1f, r / 16f, 1f, 1f);
            float by = wy + (r * FireArt.StripRows + 1) * cell;
            go.transform.position = FxMath.V3(wx, wy + r * FireArt.StripRows * cell, by / 1000f - 0.0005f);
            s.Flame[r] = go; s.FlameSr[r] = sr; s.FlameSp[r] = sp;
            s.FlameShadow[r] = ShadowView.Copy(go, sp, ShadowView.Flame, sr.color, 0.002f + (1000f - by) * 1e-4f);
        }
    }

    private static void Show(Spot s)
    {
        bool on = !_hidden;
        if (s.FloorSr && s.FloorSr.enabled != on)
        {
            s.FloorSr.enabled = on;
            if (s.FloorShadow) s.FloorShadow.enabled = on;
        }
        if (s.FlameSr == null) return;
        for (int r = 0; r < s.FlameSr.Length; r++)
        {
            bool v = on && s.RowOn[r];
            if (s.RowShown[r] == v) continue;
            s.RowShown[r] = v;
            s.FlameSr[r].enabled = v;
            if (s.FlameShadow[r]) s.FlameShadow[r].enabled = v;
        }
    }

    // 会場が溶ける間は隠す (溶ける絵に描いていない)
    internal static void Hide(bool hide)
    {
        if (_hidden == hide) return;
        _hidden = hide;
        foreach (var s in Spots) Show(s);
    }

    private static void DropFlames(Spot s)
    {
        if (s.Flame != null) foreach (var go in s.Flame) if (go) Object.Destroy(go);
        if (s.FlameSp != null) foreach (var sp in s.FlameSp) if (sp) Object.Destroy(sp);
        s.Flame = null; s.FlameSr = null; s.FlameSp = null; s.FlameShadow = null; s.RowShown = null;
    }

    private static void Drop(Spot s)
    {
        DropFlames(s);
        if (s.Floor) Object.Destroy(s.Floor);
        if (s.Sp) Object.Destroy(s.Sp);
        if (s.Tex) Object.Destroy(s.Tex);
    }

    internal static void Clear()
    {
        foreach (var s in Spots) Drop(s);
        Spots.Clear();
        _root = null;
        _hidden = false;
    }

    private static float Hash(int i, int s)
    {
        float x = FxMath.Sin(i * 12.9898f + s * 0.731f) * 43758.5453f;
        return x - (float)System.Math.Floor(x);
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder($"spots={Spots.Count} made={Made}");
        float now = Time.time;
        foreach (var s in Spots) sb.Append($" [{s.X:F1},{s.Y:F1} r={s.Radius:F2} f={Fuel(s, now):F2} burning={s.Burning} quench={s.QuenchAt >= 0f}]");
        return sb.ToString();
    }
}
