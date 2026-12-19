using System;
using System.IO;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// マップが魔界の赤い街へ溶けていく見た目 (スケルド以外のマップで儀式が成った後の乗り込みの間)。
// マップの床と壁の上 (家具と人より奥) に、魔界の街を上から見た絵を 1 枚敷き、溶けた所だけ見せる。
// 溶ける順は小さな船から遠い所 (マップの外側) から近い所へ。境目は焼けた縁のように赤く光る。
// 溶け具合は CPU で透明度の地図を作って毎秒数回だけ上げる (描くのは 1 枚の板だけ)
internal static class MapMelt
{
    private const int W = 384;           // 地図の横の画素
    private const float Margin = 4f;     // 部屋の外の余白 (世界の単位)
    private const float UpdateSec = 0.12f;
    private const float MinZ = 0.3f;     // 家具と人 (z ≈ 0) より奥
    private const float Edge = 0.045f;   // 溶けきるまでの時間の幅 (全体の長さに対する割合)

    private static GameObject _go;
    private static Texture2D _tex;
    private static byte[] _px, _city;
    private static float[] _at;
    private static int _h;
    private static float _start, _dur, _next;
    private static int _gen;
    // 溶けた所の家具と小物 (描き物・元の色・溶ける時刻)。止める時に元の色へ戻す
    private static readonly System.Collections.Generic.List<(SpriteRenderer sr, Color c, float at)> Props = new();
    private static Bounds _b;

    internal static bool On => _go;

    // outside = 部屋の絵の奥 (窓の外の空) だけを変える (エアシップ: 船ごと魔界へ呼ばれる)
    internal static void Begin(Vector2 keep, float seconds, bool outside = false)
    {
        Stop();
        var ship = ShipStatus.Instance;
        if (!ship || ship.AllRooms == null) return;
        // 範囲 = 部屋の範囲を全部まとめた四角
        bool any = false;
        Bounds b = default;
        foreach (var r in ship.AllRooms)
        {
            if (!r || !r.roomArea) continue;
            if (!any) { b = r.roomArea.bounds; any = true; } else b.Encapsulate(r.roomArea.bounds);
        }
        if (!any) return;
        b.Expand(Margin * 2f);
        _b = b;
        float wW = b.size.x, wH = b.size.y;
        _h = Math.Max(16, (int)(W * wH / wW));
        if (!LoadCity(W, _h)) return;
        _px = new byte[W * _h * 4];
        _at = new float[W * _h];
        // 溶ける時刻 (0〜1): 船から遠いほど早い・ゆらぎ付き
        float maxD = 1e-3f;
        for (int y = 0; y < _h; y++)
            for (int x = 0; x < W; x++)
            {
                float wx = b.min.x + (x + 0.5f) / W * wW, wy = b.min.y + (y + 0.5f) / _h * wH;
                maxD = Math.Max(maxD, (new Vector2(wx, wy) - keep).magnitude);
            }
        for (int y = 0; y < _h; y++)
            for (int x = 0; x < W; x++)
            {
                float wx = b.min.x + (x + 0.5f) / W * wW, wy = b.min.y + (y + 0.5f) / _h * wH;
                float d = (new Vector2(wx, wy) - keep).magnitude / maxD;
                float n = Noise(wx * 0.18f, wy * 0.18f) * 0.65f + Noise(wx * 0.55f + 13f, wy * 0.55f - 7f) * 0.35f;
                _at[y * W + x] = 0.04f + 0.86f * (1f - d) + 0.16f * (n - 0.5f);
            }
        _tex = new Texture2D(W, _h, TextureFormat.RGBA32, false) { name = "MrpMapMelt", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        _go = new GameObject("MrpMapMelt");
        var sr = _go.AddComponent<SpriteRenderer>();
        sr.sprite = Sprite.Create(_tex, new Rect(0, 0, W, _h), Vector2.zero, W / wW, 0, SpriteMeshType.FullRect);
        // 敷いた絵より手前の描き物 (家具・小物・手前の壁) も、その場所が溶ける時に薄れて消える
        float z = outside ? BackZ(ship) : FrontZ(ship);
        _go.transform.position = new Vector3(b.min.x, b.min.y, z);
        Props.Clear();
        if (!outside)
        foreach (var pr in ship.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (!pr || !pr.sprite) continue;
            if (pr.transform.position.z >= z) continue; // 敷いた絵の奥 (隠れる)
            var c = pr.bounds.center;
            int px = (int)((c.x - b.min.x) / wW * W), py = (int)((c.y - b.min.y) / wH * _h);
            if (px < 0 || py < 0 || px >= W || py >= _h) continue;
            Props.Add((pr, pr.color, _at[py * W + px]));
        }
        _start = Time.time;
        _dur = Math.Max(1f, seconds);
        _next = 0f;
        _gen = Terrain.GameClock.TerrainGen;
        Paint(0f);
    }

    internal static void Tick()
    {
        if (!_go) return;
        if (_gen != Terrain.GameClock.TerrainGen) { Stop(); return; }
        if (Time.time < _next) return;
        _next = Time.time + UpdateSec;
        Paint(Mathf.Clamp01((Time.time - _start) / _dur));
    }

    internal static void Stop()
    {
        foreach (var (sr, c, _) in Props) if (sr) sr.color = c;
        Props.Clear();
        if (_go) Object.Destroy(_go);
        if (_tex) Object.Destroy(_tex);
        _go = null;
        _tex = null;
        _px = null;
        _at = null;
    }

    private static unsafe void Paint(float t)
    {
        int n = W * _h;
        for (int i = 0; i < n; i++)
        {
            float a = (t - _at[i]) / Edge;
            a = a < 0f ? 0f : a > 1f ? 1f : a;
            float rim = a * (1f - a) * 4f;
            rim *= rim;
            int o = i * 4, c = i * 3;
            // 溶けた所は街の絵・境目は燻った熾火 (暗い赤で、明るさは場所でむらがある)
            float glow = rim * (0.55f + 0.45f * ((_at[i] * 97.13f) % 1f));
            _px[o] = (byte)Math.Min(255f, _city[c] * a + 168f * glow);
            _px[o + 1] = (byte)Math.Min(255f, _city[c + 1] * a + 38f * glow);
            _px[o + 2] = (byte)Math.Min(255f, _city[c + 2] * a + 14f * glow);
            _px[o + 3] = (byte)(255f * Math.Max(a, glow * 0.9f));
        }
        // 家具の色は溶けている途中の物だけ書く (溶ける前と溶けきった後は毎回書かない)
        foreach (var (sr, c, at) in Props)
        {
            if (!sr) continue;
            float a = (t - at) / Edge;
            if (a < 0f || a > 1f + UpdateSec / Math.Max(_dur, 1f) / Edge) continue;
            a = a > 1f ? 1f : a;
            var cc = c;
            cc.a = c.a * (1f - a);
            sr.color = cc;
        }
        fixed (byte* p = _px) _tex.LoadRawTextureData((IntPtr)p, _px.Length);
        _tex.Apply(false, false);
    }

    // 部屋の絵 (床と壁) のいちばん手前より少し手前 (マップごとに違う: スケルド 7〜8・ポーラス 2〜3)
    private static float FrontZ(ShipStatus ship)
    {
        float z = float.MaxValue;
        foreach (var r in ship.AllRooms)
        {
            if (!r) continue;
            foreach (var sr in r.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (!sr || !sr.sprite || sr.gameObject.layer != 9) continue;
                var bs = sr.bounds.size;
                if (bs.x * bs.y < 4f) continue; // 小物でなく部屋の絵
                float zz = sr.transform.position.z;
                if (zz > MinZ && zz < z) z = zz;
            }
        }
        return z == float.MaxValue ? 5.5f : Math.Max(MinZ, z - 0.1f);
    }

    // 部屋の絵のいちばん奥より少し奥 (部屋の外の空や雲より手前)
    private static float BackZ(ShipStatus ship)
    {
        float z = float.MinValue;
        foreach (var r in ship.AllRooms)
        {
            if (!r) continue;
            foreach (var sr in r.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (!sr || !sr.sprite || sr.gameObject.layer != 9) continue;
                var bs = sr.bounds.size;
                if (bs.x * bs.y < 4f) continue;
                z = Math.Max(z, sr.transform.position.z);
            }
        }
        return z == float.MinValue ? 9f : z + 0.3f;
    }

    // 魔界の街の絵を地図の大きさで読む (横 w × 縦 h へ引き伸ばす・RGB)
    private static unsafe bool LoadCity(int w, int h)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MoreRolesPlus.Resources.MapArt.makai_city.png");
        if (s == null) return false;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var bytes = ms.ToArray();
        var data = new Il2CppStructArray<byte>((long)bytes.Length);
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, Il2Array.Data(data), bytes.Length);
        var src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!src.LoadImage(data, false)) { Object.Destroy(src); return false; }
        int sw = src.width, sh = src.height;
        var pix = src.GetPixels32();
        var ptr = (Color32*)Il2Array.Data(pix);
        _city = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var c = ptr[Math.Min(sh - 1, y * sh / h) * sw + Math.Min(sw - 1, x * sw / w)];
                int o = (y * w + x) * 3;
                _city[o] = c.r; _city[o + 1] = c.g; _city[o + 2] = c.b;
            }
        Object.Destroy(src);
        return true;
    }

    private static float Hash(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return (h ^ (h >> 16)) / 4294967295f;
    }

    private static float Noise(float x, float y)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Hash(x0, y0), b = Hash(x0 + 1, y0), c = Hash(x0, y0 + 1), d = Hash(x0 + 1, y0 + 1);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }
}
