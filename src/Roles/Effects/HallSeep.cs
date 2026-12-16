using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Roles;

// 船の床と壁が、源 (入り口や足元) に近い所から順に葬儀場へ替わっていく (自分の画面だけ・当たり判定と通信には触らない)。
//   床の画素 (FloorMask) には畳を、壁の面の画素には鯨幕を敷いた 1 枚を、始まりの数フレームに分けて焼く。
//   それを細かい網目に貼り、源からの距離 (に少しのむらを足した値) より前線が先へ進んだ頂点から、濡れた染みがにじんで乾くように見せる。
//   源の脇には行灯と供花が足元から立ち上がる。
// 使い手は Begin → 毎フレーム Tick(始めてからの秒) → Stop。root を壊せば絵も消える。
internal static class HallSeep
{
    private const float Ppu = 64f;
    private const string TatamiArt = "abyss_ship_tatami", DrapeArt = "abyss_ship_drape";
    private const int TileW = 288, TileH = 208;        // 畳 5 × 3 枚 = 4.5 × 3.25 単位 (世界の座標で巻き戻して敷く)
    private const int DrapeW = 160, DrapeH = 96;       // 鯨幕の縞 8 本 = 2.5 単位 (横は巻き戻し、縦は壁の高さへ伸ばす)
    private const int Square = 256;                    // 床の地図を読む四角の画素
    private const int SquaresPerFrame = 3, RowsPerFrame = 160, ColsPerFrame = 512;
    private const int Grid = 16;                       // 網目の間隔 (画素)。頂点の色は時戻しの履歴にも写るので、5 千頂点ほどに抑える
    private const int Ready = 8;                       // 焼き終えた段
    private const float Z = 3.98f;                     // 床の層 (z 4 以上) のすぐ手前・机・人・幕より奥
    private const float Soft = 0.5f;                   // 前線の縁のぼけ (単位)
    private const float DryLag = 0.3f, DryLen = 1.4f;  // 前線のこれだけ後ろから乾き始め、これだけで乾ききる
    private const float WetR = 0.3f, WetG = 0.09f, WetB = 0.08f; // にじんだばかりの濡れた染みの色 (掛ける色)
    private const float Uneven = 1.1f;                 // 前線のむら (単位)
    private const float StandSec = 0.7f;               // 置き物が立ち上がるまで
    private const int ShipLayer = 9;

    private sealed class Stand { public GameObject Go; public SpriteRenderer Sr; public float At; public float Shown = -1f; }

    private static bool _on, _done;
    private static Transform _root;
    private static Material _roomMat, _mat;
    private static float _speed, _far;
    private static float _t0 = -1f;          // 焼き終えた時の s (前線はここと 0 の遅い方から進む: 遅い端末でも途中から急に現れない)
    private static int _gx0, _gy0, _w, _h;   // 焼く範囲 (世界の画素の座標で左下・幅・高さ)
    private static int _stage, _next;
    private static byte[] _mask, _face, _out, _tatami, _drape;
    private static bool[] _wallOf;           // 面のかたまりごとに、壁 (外の闇か画角の端につながる) か
    private static int[] _comp;
    private static Texture2D _tex;
    private static Mesh _mesh;
    private static Il2CppStructArray<Color32> _c;
    private static float[] _d;               // 頂点ごとの、前線が届く距離
    private static readonly List<Vector2> Sources = new();
    private static readonly List<(Vector2 at, bool lantern, float delay)> StandPlan = new();
    private static readonly List<Stand> Stands = new();
    private static byte[] _sq, _sqFace;

    // center ± half を焼く。sources = 広がり始める所・speed = 前線の速さ (単位/秒)・stands = 置き物の足元と種類と遅れ
    internal static bool Begin(Transform root, Vector2 center, float halfW, float halfH, List<Vector2> sources, float speed,
        List<(Vector2 at, bool lantern, float delay)> stands)
    {
        Stop();
        if (!root || !FloorMask.Active) return false;
        _root = root;
        _roomMat = FuneralHall.ShipRoomMaterial();
        _speed = FxMath.Max(0.5f, speed);
        int sqW = (int)MathF.Ceiling(halfW * 2f * Ppu / Square), sqH = (int)MathF.Ceiling(halfH * 2f * Ppu / Square);
        _w = sqW * Square; _h = sqH * Square;
        _gx0 = (int)MathF.Floor(center.x * Ppu) - _w / 2;
        _gy0 = (int)MathF.Floor(center.y * Ppu) - _h / 2;
        _mask = new byte[_w * _h];
        _face = new byte[_w * _h];
        Sources.Clear();
        Sources.AddRange(sources);
        StandPlan.Clear();
        StandPlan.AddRange(stands);
        _stage = 0;
        _next = 0;
        _t0 = -1f;
        _done = false;
        _on = true;
        return true;
    }

    internal static void Stop()
    {
        if (!_on) return;
        _on = false;
        Stands.Clear();
        if (_tex) Object.Destroy(_tex);
        if (_mat) Object.Destroy(_mat);
        if (_mesh) Object.Destroy(_mesh);
        _tex = null; _mat = null; _mesh = null; _c = null; _d = null;
        _mask = _face = _out = null;
        _comp = null; _wallOf = null; _big = null;
        _root = null;
    }

    // s = 始めてからの秒。焼き終えるまでは焼くのを進めるだけ
    internal static void Tick(float s)
    {
        if (!_on) return;
        if (_stage < Ready) { Bake(); return; }
        if (_t0 < 0f) _t0 = FxMath.Max(0f, s);
        s -= _t0;
        float front = FxMath.Max(0f, s) * _speed;
        if (!_done && _mesh && front > 0f)
        {
            for (int i = 0; i < _d.Length; i++)
            {
                float k = (front - _d[i]) / Soft;
                if (k <= 0f) { _c[i] = default; continue; }
                float a = FxMath.Clamp01(k);
                float dry = FxMath.Clamp01((front - _d[i] - DryLag) / DryLen);
                dry = dry * dry * (3f - 2f * dry);
                _c[i] = FxMath.Rgba32((byte)(255f * (WetR + (1f - WetR) * dry)), (byte)(255f * (WetG + (1f - WetG) * dry)),
                    (byte)(255f * (WetB + (1f - WetB) * dry)), (byte)(255f * a));
            }
            _mesh.colors32 = _c;
            _done = front > _far + DryLag + DryLen;
        }
        for (int i = 0; i < Stands.Count; i++)
        {
            var t = Stands[i];
            float k = FxMath.Clamp01((s - t.At) / StandSec);
            if (k == t.Shown || !t.Sr) continue;
            t.Shown = k;
            if (t.Sr.enabled != k > 0f) t.Sr.enabled = k > 0f;
            if (k <= 0f) continue;
            // 足元から押し上がって固まる (止まる所で行き過ぎない)
            float up = 1f - (1f - k) * (1f - k) * (1f - k);
            t.Go.transform.localScale = FxMath.V3(1f, 0.04f + 0.96f * up, 1f);
            float d = FxMath.Clamp01((k - 0.35f) / 0.65f);
            t.Sr.color = FxMath.Rgba(WetR + (1f - WetR) * d, WetG + (1f - WetG) * d, WetB + (1f - WetB) * d, FxMath.Clamp01(k * 3f));
        }
    }

    // ---- 焼く (数フレームに分ける) ----
    private static void Bake()
    {
        int sqW = _w / Square, sqH = _h / Square;
        switch (_stage)
        {
            case 0:
                _tatami ??= Pixels(TatamiArt, TileW, TileH);
                _drape ??= Pixels(DrapeArt, DrapeW, DrapeH);
                if (_tatami == null || _drape == null) { Stop(); return; }
                FuneralHall.StandSprite(true); // 置き物の絵もここで読んでおく (最後のフレームに重ねない)
                _stage = 1;
                return;
            case 1:
                // 床の地図と壁の面を四角ごとに読む (隣の四角と端の画素を重ねるので n = Square + 1 で読み、最後の画素は捨てる)
                int n = Square + 1;
                if (_sq == null) { _sq = new byte[n * n]; _sqFace = new byte[n * n]; }
                for (int k = 0; k < SquaresPerFrame && _next < sqW * sqH; k++, _next++)
                {
                    int ax = _next % sqW, ay = _next / sqW;
                    float x = (_gx0 + ax * Square) / Ppu, y = (_gy0 + ay * Square) / Ppu, size = Square / Ppu;
                    FloorMask.Fill(x, y, size, n, _sq);
                    bool face = FloorMask.FaceHeights(x, y, size, n, _sqFace);
                    for (int j = 0; j < Square; j++)
                    {
                        Buffer.BlockCopy(_sq, j * n, _mask, (ay * Square + j) * _w + ax * Square, Square);
                        if (face) Buffer.BlockCopy(_sqFace, j * n, _face, (ay * Square + j) * _w + ax * Square, Square);
                        else Fill255(_face, (ay * Square + j) * _w + ax * Square, Square);
                    }
                }
                if (_next >= sqW * sqH) _stage = 2;
                return;
            case 2:
                _comp = new int[_w * _h];
                _big = new List<bool> { false };
                FloodVoids();
                _stage = 3;
                return;
            case 3:
                FloodFaces();
                _out = new byte[_w * _h * 4];
                _next = 0;
                _stage = 4;
                return;
            case 4:
                Walls(_next, Math.Min(_w, _next + ColsPerFrame));
                _next += ColsPerFrame;
                if (_next >= _w) { _comp = null; _wallOf = null; _next = 0; _stage = 5; }
                return;
            case 5:
                Floors(_next, Math.Min(_h, _next + RowsPerFrame));
                _next += RowsPerFrame;
                if (_next >= _h) _stage = 6;
                return;
            case 6:
                Upload();
                _stage = 7;
                return;
            case 7:
                MakeMesh();
                MakeStands();
                _mask = _face = _out = null;
                _stage = Ready;
                return;
        }
    }

    private static void Fill255(byte[] a, int at, int len)
    {
        for (int i = 0; i < len; i++) a[at + i] = 255;
    }

    // 面の画素をつながったかたまりに分け、外の闇か画角の端に触れるかたまりだけを壁にする。
    // 外の闇 = 床でも面でもない画素のかたまりのうち、画角の端に触れるか VoidMin より広い物。机の上の物の所 (部屋の絵が抜けた小さな穴) は闇に数えない。
    // 床の上に立つ物 (食堂の机など) の面は、まわりが床と小さな穴だけなので壁にならない
    private const int VoidMin = 4096; // 画素 (= 1 単位四方)

    private static List<bool> _big;

    // 先に床でも面でもない所のかたまり (闇か、机の上の物の所の小さな穴か)
    private static void FloodVoids()
    {
        var stack = new Stack<int>();
        for (int i = 0; i < _face.Length; i++)
        {
            if (_face[i] != 255 || _comp[i] != 0) continue;
            int id = _big.Count, size = 0;
            bool edge = false;
            _comp[i] = id;
            stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), x = p % _w, y = p / _w;
                size++;
                if (x == 0 || y == 0 || x == _w - 1 || y == _h - 1) edge = true;
                if (x > 0) Same(p - 1, 255, id, stack);
                if (x < _w - 1) Same(p + 1, 255, id, stack);
                if (y > 0) Same(p - _w, 255, id, stack);
                if (y < _h - 1) Same(p + _w, 255, id, stack);
            }
            _big.Add(edge || size >= VoidMin);
        }
    }

    // 面のかたまり: 闇か画角の端に触れる物だけを壁にする
    private static void FloodFaces()
    {
        var stack = new Stack<int>();
        for (int i = 0; i < _face.Length; i++)
        {
            if (_face[i] > FloorMask.FaceTop || _comp[i] != 0) continue;
            int id = _big.Count;
            bool touches = false;
            _comp[i] = id;
            stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), x = p % _w, y = p / _w;
                if (x == 0 || y == 0 || x == _w - 1 || y == _h - 1) touches = true;
                if (x > 0) Visit(p - 1, id, stack, _big, ref touches);
                if (x < _w - 1) Visit(p + 1, id, stack, _big, ref touches);
                if (y > 0) Visit(p - _w, id, stack, _big, ref touches);
                if (y < _h - 1) Visit(p + _w, id, stack, _big, ref touches);
            }
            _big.Add(touches);
        }
        _wallOf = _big.ToArray();
        _big = null;
    }

    private static void Same(int j, byte v, int id, Stack<int> stack)
    {
        if (_face[j] == v && _comp[j] == 0) { _comp[j] = id; stack.Push(j); }
    }

    private static void Visit(int j, int id, Stack<int> stack, List<bool> big, ref bool touches)
    {
        byte f = _face[j];
        if (f <= FloorMask.FaceTop)
        {
            if (_comp[j] == 0) { _comp[j] = id; stack.Push(j); }
        }
        else if (f == 255 && big[_comp[j]]) touches = true;
    }

    // 壁の面: 列ごとに床の真上から続く面の画素の並びを見つけ、並びの一番上を幕の上端にして、縦に伸ばして掛ける
    private static void Walls(int x0, int x1)
    {
        for (int x = x0; x < x1; x++)
        {
            int u = Mod(_gx0 + x, DrapeW);
            int y = 0;
            while (y < _h)
            {
                int i0 = y * _w + x;
                byte f = _face[i0];
                if (f > FloorMask.FaceTop || !_wallOf[_comp[i0]]) { y++; continue; }
                int y0 = y, top = f;
                while (y < _h)
                {
                    byte g = _face[y * _w + x];
                    if (g > FloorMask.FaceTop || g + 2 < top) break; // 面が途切れた・下がった (次の並び)
                    if (g > top) top = g;
                    y++;
                }
                top = Math.Max(1, top);
                for (int j = y0; j < y; j++)
                {
                    int h = _face[j * _w + x];
                    int v = Math.Min(DrapeH - 1, h * (DrapeH - 1) / top);
                    int si = (v * DrapeW + u) * 4, di = (j * _w + x) * 4;
                    _out[di] = _drape[si]; _out[di + 1] = _drape[si + 1]; _out[di + 2] = _drape[si + 2]; _out[di + 3] = 255;
                }
            }
        }
    }

    // 床の画素: 畳を世界の座標で巻き戻して敷く (縁は床の地図のならした値をそのまま透け具合に)
    private static void Floors(int y0, int y1)
    {
        for (int y = y0; y < y1; y++)
        {
            int v = Mod(_gy0 + y, TileH);
            for (int x = 0; x < _w; x++)
            {
                int i = y * _w + x;
                byte m = _mask[i];
                if (m == 0 || _out[i * 4 + 3] != 0) continue;
                int si = (v * TileW + Mod(_gx0 + x, TileW)) * 4, di = i * 4;
                _out[di] = _tatami[si]; _out[di + 1] = _tatami[si + 1]; _out[di + 2] = _tatami[si + 2]; _out[di + 3] = m;
            }
        }
    }

    private static int Mod(int a, int m) { int r = a % m; return r < 0 ? r + m : r; }

    private static unsafe void Upload()
    {
        _tex = new Texture2D(_w, _h, TextureFormat.RGBA32, false) { name = "MrpHallSeep", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        fixed (byte* p = _out) _tex.LoadRawTextureData((IntPtr)p, _out.Length);
        _tex.Apply(false, true);
        _tex.hideFlags = HideFlags.HideAndDontSave;
    }

    // 焼いた 1 枚を細かい網目に貼る。頂点ごとに前線が届く距離を決めておき、透け具合と色だけを毎フレーム書く
    private static void MakeMesh()
    {
        int cols = _w / Grid + 1, rows = _h / Grid + 1, n = cols * rows;
        var v = new Il2CppStructArray<Vector3>((long)n);
        var uv = new Il2CppStructArray<Vector2>((long)n);
        _c = new Il2CppStructArray<Color32>((long)n);
        _d = new float[n];
        _far = 0f;
        float wx0 = _gx0 / Ppu, wy0 = _gy0 / Ppu;
        for (int j = 0; j < rows; j++)
        for (int i = 0; i < cols; i++)
        {
            int k = j * cols + i;
            float px = i * Grid, py = j * Grid;
            v[k] = FxMath.V3(px / Ppu, py / Ppu, 0f);
            uv[k] = FxMath.V2(px / _w, py / _h);
            float wx = wx0 + px / Ppu, wy = wy0 + py / Ppu;
            float d = Nearest(wx, wy) + Uneven * (Noise(wx * 1.25f, wy * 1.25f) * 0.7f + Noise(wx * 4f + 17f, wy * 4f) * 0.3f);
            _d[k] = d;
            if (d > _far) _far = d;
        }
        var idx = new Il2CppStructArray<int>((long)((cols - 1) * (rows - 1) * 6));
        int o = 0;
        for (int j = 0; j < rows - 1; j++)
        for (int i = 0; i < cols - 1; i++)
        {
            int a = j * cols + i, b = a + 1, c = a + cols, e = c + 1;
            idx[o++] = a; idx[o++] = c; idx[o++] = b;
            idx[o++] = b; idx[o++] = c; idx[o++] = e;
        }
        _mesh = new Mesh { name = "MrpHallSeep" };
        _mesh.vertices = v;
        _mesh.uv = uv;
        _mesh.colors32 = _c;
        _mesh.triangles = idx;
        _mesh.bounds = new Bounds(FxMath.V3(_w * 0.5f / Ppu, _h * 0.5f / Ppu, 0f), FxMath.V3(_w / Ppu + 1f, _h / Ppu + 1f, 1f));
        var go = FxRoot.New("MrpHallSeep", ShipLayer, _root);
        go.transform.position = FxMath.V3(wx0, wy0, Z);
        go.AddComponent<MeshFilter>().mesh = _mesh;
        // 部屋の絵と同じ材質にして、視界の外は本編の部屋と同じに暗くなるようにする
        _mat = _roomMat ? new Material(_roomMat) : new Material(Shader.Find("Sprites/Default"));
        _mat.hideFlags = HideFlags.HideAndDontSave;
        _mat.mainTexture = _tex;
        go.AddComponent<MeshRenderer>().sharedMaterial = _mat;
        FxRoot.Track(_mesh, v, _c);
    }

    // 0..1 のなめらかなむら (格子の値を補間)
    private static float Noise(float x, float y)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
        float a = Hash(ix * 157 + iy * 31), b = Hash((ix + 1) * 157 + iy * 31), c = Hash(ix * 157 + (iy + 1) * 31), d = Hash((ix + 1) * 157 + (iy + 1) * 31);
        return (a + (b - a) * fx) + ((c + (d - c) * fx) - (a + (b - a) * fx)) * fy;
    }

    private static float Nearest(float x, float y)
    {
        float best = 1e9f;
        foreach (var p in Sources)
        {
            float dx = p.x - x, dy = p.y - y, d = dx * dx + dy * dy;
            if (d < best) best = d;
        }
        return FxMath.Sqrt(best);
    }

    // 行灯と供花: 足元のまわりが床の所だけに立てる (壁や机にめり込ませない)。前線が足元へ届いて乾いてから立ち上がる
    private static void MakeStands()
    {
        Stands.Clear();
        foreach (var (at, lantern, delay) in StandPlan)
        {
            if (!FloorAround(at.x, at.y)) continue;
            var sp = FuneralHall.StandSprite(lantern);
            if (!sp) continue;
            var go = FxRoot.New("MrpHallSeepStand", ShipLayer, _root);
            go.transform.position = FxMath.V3(at.x, at.y, (at.y + FuneralHall.BodyLiftOf) / 1000f);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sp;
            if (_roomMat) sr.sharedMaterial = _roomMat;
            sr.enabled = false;
            Stands.Add(new Stand { Go = go, Sr = sr, At = (Nearest(at.x, at.y) + Soft + DryLag) / _speed + delay });
        }
    }

    private static bool FloorAround(float x, float y)
    {
        foreach (var (dx, dy) in new[] { (0f, 0f), (-0.18f, -0.06f), (0.18f, -0.06f), (-0.18f, 0.1f), (0.18f, 0.1f) })
        {
            int px = (int)((x + dx) * Ppu) - _gx0, py = (int)((y + dy) * Ppu) - _gy0;
            if (px < 0 || py < 0 || px >= _w || py >= _h || _mask[py * _w + px] < 250) return false;
        }
        return true;
    }

    // 埋め込みの PNG を読み、生の RGBA (下の行から) を取り出す。読めない・大きさが違えば null
    private static byte[] Pixels(string name, int w, int h)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"MoreRolesPlus.Resources.Icons.{name}.png");
        if (s == null) { Plugin.Logger.LogError($"[HallSeep] missing {name}"); return null; }
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var bytes = ms.ToArray();
        var data = new Il2CppStructArray<byte>((long)bytes.Length);
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, Il2Array.Data(data), bytes.Length);
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        try
        {
            if (!tex.LoadImage(data, false) || tex.width != w || tex.height != h) { Plugin.Logger.LogWarning($"[HallSeep] {name} is not {w}x{h}"); return null; }
            var fmt = tex.format;
            var raw = tex.GetRawTextureData();
            var px = new byte[w * h * 4];
            if (raw.Length < px.Length) { Plugin.Logger.LogWarning($"[HallSeep] {name} format {fmt} is not 4 bytes a pixel"); return null; }
            System.Runtime.InteropServices.Marshal.Copy(Il2Array.Data(raw), px, 0, px.Length);
            // PNG は ARGB32 で読まれることがある: RGBA の並びへ直す
            if (fmt == TextureFormat.ARGB32)
                for (int i = 0; i < px.Length; i += 4) { byte a = px[i]; px[i] = px[i + 1]; px[i + 1] = px[i + 2]; px[i + 2] = px[i + 3]; px[i + 3] = a; }
            return px;
        }
        finally { Object.Destroy(tex); }
    }

    private static float Hash(int i)
    {
        float x = FxMath.Sin(i * 12.9898f + 4.1f) * 43758.5453f;
        return x - (float)Math.Floor(x);
    }

    internal static string Stat() => _on ? $"seep stage={_stage} done={_done} stands={Stands.Count} px={_w}x{_h}" : "seep off";
}
