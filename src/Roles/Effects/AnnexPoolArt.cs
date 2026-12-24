using System;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// AnnexPool の水面の絵。船の水と同じシェーダ (MRP/Water の水たまり) に、16 升四方のタイルごとの絵を渡す。
// 絵の端の画素はタイルの境目ちょうどの値なので、隣のタイルと継ぎ目なくつながる。
// 描き直すのは水の動いたタイルだけ (Redraw 秒に 1 回まで)。水の縁を越えて大扉へ落ちる所は、扉の縁から下へ伸びる水の幕を足す
internal static class AnnexPoolArt
{
    private const float Redraw = 0.066f;
    private const int Px = AnnexPool.Tile * AnnexPool.Sub + 1, Fw = AnnexPool.Tile + 2;
    private const float RUnits = 1600f / 1024f, FlowMax = 4f; // シェーダの _RUnits・_FlowMax と同じ
    private const float FallLong = 1.7f, FallSpeed = 3.6f;
    private const float WetDepth = 0.012f;

    private sealed class Pane
    {
        internal GameObject Go;
        internal SpriteRenderer Sr;
        internal Texture2D Tex, Mask, Flow;
        internal bool Shown, Queued;
        internal float Drawn;
    }

    private static Pane[] _panes = Array.Empty<Pane>();
    private static readonly byte[] Buf = new byte[Px * Px * 4], FlowBuf = new byte[Fw * Fw * 4];
    private static readonly System.Collections.Generic.List<int> Queue = new();
    private static Transform _root;
    private const int PerTick = 2, RestEvery = 8;
    private static float _z;
    private static int _tick;
    private static long Ticks;
    private static Color _tint = Color.white;
    private static int[] _near;     // 歩けない升 → 一番近い床の升 (物の足元と壁際の水の深さ)
    private static float[] _fall;   // 大扉の升 → 上の縁からの距離 (-1 = 水の幕の届かない所)
    private static int[] _lip;      // 大扉の升 → 水の落ちてくる床の升
    internal static int Draws;

    private static readonly int MainTexId = Shader.PropertyToID("_MainTex"), FloorTexId = Shader.PropertyToID("_FloorMask"), FloorOnId = Shader.PropertyToID("_FloorOn"), FlowTexId = Shader.PropertyToID("_FlowTex");

    internal static void Build(Transform root, float z)
    {
        Clear();
        _root = root;
        _z = z;
        _panes = new Pane[AnnexPool.Tw * AnnexPool.Th];
        int w = AnnexPool.W, n = w * AnnexPool.H;
        _near = new int[n];
        var q = new int[n];
        int head = 0, tail = 0;
        for (int k = 0; k < n; k++)
        {
            bool floor = AnnexPool.Open[k] != 0 && AnnexPool.Lvl[k] >= 0;
            _near[k] = floor ? k : -1;
            if (floor) q[tail++] = k;
        }
        while (head < tail)
        {
            int k = q[head++], x = k % w;
            if (x > 0) Reach(k - 1, k); if (x < w - 1) Reach(k + 1, k);
            if (k >= w) Reach(k - w, k); if (k < n - w) Reach(k + w, k);
        }
        void Reach(int to, int from) { if (_near[to] < 0) { _near[to] = _near[from]; q[tail++] = to; } }
        // 大扉の縁: 奥 (北) の縁からは、見えている船底の壁を伝って水が落ちる (左右と手前の縁の下は見えない)
        _fall = new float[n];
        _lip = new int[n];
        Array.Fill(_fall, -1f);
        for (int k = w; k < n - w; k++)
        {
            if (AnnexPool.Lvl[k] >= 0) continue;
            for (int d = 1; d * AnnexPool.Cell <= FallLong + AnnexPool.Cell && k + d * w < n; d++)
            {
                int up = k + d * w;
                if (AnnexPool.Lvl[up] < 0) continue;
                if (AnnexPool.Open[up] != 0) { _fall[k] = (d - 0.5f) * AnnexPool.Cell; _lip[k] = up; }
                break;
            }
        }
    }

    internal static void Clear()
    {
        foreach (var p in _panes)
        {
            if (p == null) continue;
            if (p.Tex) UnityEngine.Object.Destroy(p.Tex);
            if (p.Mask) UnityEngine.Object.Destroy(p.Mask);
            if (p.Flow) UnityEngine.Object.Destroy(p.Flow);
            if (p.Sr && p.Sr.sprite) UnityEngine.Object.Destroy(p.Sr.sprite);
            if (p.Go) UnityEngine.Object.Destroy(p.Go);
        }
        _panes = Array.Empty<Pane>();
        Queue.Clear();
        _root = null;
    }

    // 部屋の灯りの明るさ (体の水面も同じ色にする)
    internal static void SetTint(Color c)
    {
        AnnexWaterArt.SetTint(0, c);
        if (_tint == c) return;
        _tint = c;
        foreach (var p in _panes) if (p?.Sr) p.Sr.color = c;
    }

    internal static void Tick()
    {
        foreach (int t in AnnexPool.Dirty)
        {
            Add(t);
            if (t >= AnnexPool.Tw) Add(t - AnnexPool.Tw); // 縁から下へ伸びる水の幕は、下のタイルに掛かることがある
        }
        AnnexPool.Dirty.Clear();
        if (Queue.Count == 0) return;
        // 画面に映っている所だけをすぐ描き、ほかは少しずつ追いつかせる (古い順)
        var cam = Camera.main;
        float now = Time.time, cx = 0f, cy = 0f, hw = 0f, hh = 0f;
        if (cam && Annex.LocalInside)
        {
            var c = cam.transform.position;
            cx = c.x; cy = c.y; hh = cam.orthographicSize + 0.5f; hw = hh * cam.aspect;
        }
        int budget = PerTick;
        bool rest = ++_tick % RestEvery == 0;
        const float Size = AnnexPool.Tile * AnnexPool.Cell;
        for (int i = 0; i < Queue.Count && budget > 0; i++)
        {
            int t = Queue[i];
            var p = _panes[t];
            float x = AnnexPool.X0 + t % AnnexPool.Tw * Size, y = AnnexPool.Y0 + t / AnnexPool.Tw * Size;
            bool seen = x < cx + hw && x + Size > cx - hw && y < cy + hh && y + Size > cy - hh;
            if (seen ? now - p.Drawn < Redraw : !rest) continue;
            if (!seen) rest = false;
            Queue.RemoveAt(i--);
            p.Queued = false;
            p.Drawn = now;
            budget--;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Draw(t);
            Ticks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }
    }

    private static void Add(int t)
    {
        var p = _panes[t] ??= new Pane();
        if (p.Queued) return;
        p.Queued = true;
        Queue.Add(t);
    }

    private static Texture2D NewTex(int w, string name) => new(w, w, TextureFormat.RGBA32, false, true) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };

    private static void Make(Pane p, int tx, int ty)
    {
        p.Tex = NewTex(Px, "MrpPool");
        p.Mask = NewTex(Px, "MrpPoolFloor");
        p.Flow = NewTex(Fw, "MrpPoolFlow");
        int fw = AnnexPool.W * AnnexPool.Sub, fh = AnnexPool.H * AnnexPool.Sub;
        for (int y = 0; y < Px; y++)
            for (int x = 0; x < Px; x++)
            {
                // 画素は細かい升の角にあるので、周りの 4 升の平均
                int on = 0, gx = tx * AnnexPool.Tile * AnnexPool.Sub + x, gy = ty * AnnexPool.Tile * AnnexPool.Sub + y;
                for (int j = -1; j <= 0; j++)
                    for (int i = -1; i <= 0; i++) if (Floor(gx + i, gy + j, fw, fh)) on++;
                int o = (y * Px + x) * 4;
                Buf[o] = Buf[o + 1] = Buf[o + 2] = (byte)(on * 255 / 4);
                Buf[o + 3] = 255;
            }
        Load(p.Mask, Buf);
        float size = AnnexPool.Tile * AnnexPool.Cell;
        var sp = Sprite.Create(p.Tex, new Rect(0, 0, Px, Px), Vector2.zero, Px / size, 0, SpriteMeshType.FullRect);
        sp.name = "MrpPool";
        p.Go = FxRoot.New("MrpPool", 0, _root);
        p.Go.transform.position = FxMath.V3(AnnexPool.X0 + tx * size, AnnexPool.Y0 + ty * size, _z);
        p.Sr = p.Go.AddComponent<SpriteRenderer>();
        p.Sr.sprite = sp;
        p.Sr.sharedMaterial = MrpBundle.WaterMaterial;
        p.Sr.color = _tint;
        p.Sr.enabled = false;
        var b = new MaterialPropertyBlock();
        b.SetTexture(MainTexId, p.Tex);
        b.SetTexture(FloorTexId, p.Mask);
        b.SetFloat(FloorOnId, 1f);
        b.SetTexture(FlowTexId, p.Flow);
        p.Sr.SetPropertyBlock(b);
    }

    // 水を描いてよい所: 床・壁の線の上・物の足元 (物の絵は水より手前)・大扉の縁の下
    private static bool Floor(int x, int y, int fw, int fh)
    {
        if (x < 0 || y < 0 || x >= fw || y >= fh) return false;
        int k = y * fw + x;
        return AnnexPool.FineOpen[k] != 0 || AnnexPool.FineKind[k] != AnnexPool.Outer;
    }

    private static unsafe void Load(Texture2D t, byte[] b)
    {
        fixed (byte* p = b) t.LoadRawTextureData((IntPtr)p, b.Length);
        t.Apply(false, false);
    }

    private static void Draw(int t)
    {
        if (!_root || !MrpBundle.WaterMaterial) return;
        int tx = t % AnnexPool.Tw, ty = t / AnnexPool.Tw, w = AnnexPool.W, h = AnnexPool.H;
        const int S = AnnexPool.Sub, T = AnnexPool.Tile;
        bool any = false;
        for (int y = 0; y < Px; y++)
        {
            // 升の真ん中を結ぶ双線形
            float cy = ty * T + y / (float)S - 0.5f;
            int y0 = (int)FxMath.Floor(cy);
            float fy = cy - y0;
            for (int x = 0; x < Px; x++)
            {
                float cx = tx * T + x / (float)S - 0.5f;
                int x0 = (int)FxMath.Floor(cx);
                float fx = cx - x0, dep = 0f, wet = 0f, see = 0f, sum = 0f;
                for (int c = 0; c < 4; c++)
                {
                    int i = x0 + (c & 1), j = y0 + (c >> 1);
                    if (i < 0 || j < 0 || i >= w || j >= h) continue;
                    float a = ((c & 1) == 0 ? 1f - fx : fx) * (c < 2 ? 1f - fy : fy);
                    int k = j * w + i;
                    float d, on;
                    if (AnnexPool.Lvl[k] < 0)
                    {
                        if (_fall[k] < 0f) { sum += a; continue; }
                        // 縁の升は薄い水が出たり切れたりするので、両隣と深い方をとる
                        int e = _lip[k];
                        d = FxMath.Max(AnnexPool.Hgt[e], FxMath.Max(AnnexPool.Hgt[e - 1], AnnexPool.Hgt[e + 1])) / (float)AnnexPool.Full;
                        on = d > WetDepth ? 1f : 0f;
                        d *= 0.6f;
                        // 落ちるほど散って薄れる (長さは列ごとに少し違う)。濡れた所の縁 (B) で切ると濃い輪郭が付くので、見せてよいか (G) で薄める
                        see += a * FxMath.Clamp01(0.75f - 0.4f * _fall[k] / (FallLong * (0.85f + 0.15f * FxMath.Sin(i * 1.3f + FxMath.Sin(i * 0.7f) * 2f))));
                    }
                    else
                    {
                        int from = _near[k];
                        d = from < 0 ? 0f : AnnexPool.Hgt[from] / (float)AnnexPool.Full;
                        on = d > WetDepth ? 1f : 0f;
                        see += a;
                    }
                    dep += d * a; wet += on * a; sum += a;
                }
                int o = (y * Px + x) * 4;
                if (sum <= 0f || wet <= 0f) { Buf[o] = Buf[o + 1] = Buf[o + 2] = Buf[o + 3] = 0; continue; }
                any = true;
                Buf[o] = (byte)FxMath.Clamp(dep / sum / RUnits * 255f, 1f, 255f);
                Buf[o + 1] = (byte)(FxMath.Clamp01(see / sum) * 255f);
                Buf[o + 2] = (byte)(wet / sum * 255f);
                Buf[o + 3] = 0;
            }
        }
        var p = _panes[t] ??= new Pane();
        if (!any)
        {
            if (p.Shown) { p.Sr.enabled = false; p.Shown = false; }
            return;
        }
        if (!p.Go) Make2(p, tx, ty);
        Load(p.Tex, Buf);
        for (int y = 0; y < Fw; y++)
            for (int x = 0; x < Fw; x++)
            {
                int i = tx * T + x - 1, j = ty * T + y - 1, o = (y * Fw + x) * 4;
                float vx = 0f, vy = 0f;
                if (i > 0 && j > 0 && i < w - 1 && j < h - 1)
                {
                    int k = j * w + i;
                    if (AnnexPool.Lvl[k] < 0) vy = _fall[k] >= 0f ? -FallSpeed : 0f;
                    else if (AnnexPool.Hgt[k] > 0) AnnexPool.Speed(k, out vx, out vy);
                }
                FlowBuf[o] = (byte)FxMath.Clamp(128f + vx / FlowMax * 127f, 0f, 255f);
                FlowBuf[o + 1] = (byte)FxMath.Clamp(128f + vy / FlowMax * 127f, 0f, 255f);
                FlowBuf[o + 2] = 0;
                FlowBuf[o + 3] = 255;
            }
        Load(p.Flow, FlowBuf);
        if (!p.Shown) { p.Sr.enabled = true; p.Shown = true; }
        Draws++;
    }

    // 型の絵も同じ画素の控えを使うので、描きかけの水を退けてから作る
    private static readonly byte[] Keep = new byte[Px * Px * 4];
    private static void Make2(Pane p, int tx, int ty)
    {
        Buffer.BlockCopy(Buf, 0, Keep, 0, Buf.Length);
        Make(p, tx, ty);
        Buffer.BlockCopy(Keep, 0, Buf, 0, Buf.Length);
    }

    internal static string Describe()
    {
        int n = 0;
        foreach (var p in _panes) if (p != null && p.Shown) n++;
        return $"tiles={n}/{_panes.Length} draws={Draws} avg={(Draws > 0 ? Ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Draws : 0):0.000}ms";
    }
}
