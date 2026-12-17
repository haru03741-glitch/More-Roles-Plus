using System;
using System.IO;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 別の空間の水面の絵。空間の全景の絵と同じ画角で焼いた高さの地図 (画素ごとの高さ) を持ち、
// 船の水と同じシェーダ (MRP/Water の水たまり) に、部屋の水位と前線から出した 1 枚を渡す。
//   - 床マスク = 高さが床の画素 (ここだけ床の水が乗る)。
//   - 床より高い画素 (壁の面・祭壇・棺・座布団・天板) は、水位がその高さを越えた分だけ「面の上の水の厚さ」として覆う
//     (シェーダの壁の面の決まり)。水位が上がると、低い物から順に沈んで見える。
//   - 前線の外は乾いている。
// 高さの地図の書式: 'MRPH' + 幅 + 高さ + 1 単位の画素数 + 原点 (画素) + 画素ごとに 高さ × 64 (255 = 絵の無い所)・下の行から。
// 描き直すのは水位か前線が変わった時だけ (AnnexWater.Version・Redraw 秒に 1 回まで)。
internal static class AnnexWaterArt
{
    private const float Redraw = 0.1f;
    private const float FloorTop = 1.5f / 64f;   // これより低い画素は床
    private const float DeepScale = 1600f;       // R = 1 の深さ (Full 単位・シェーダの _RUnits と同じ)
    private const float FaceScale = 96f;         // A = 面の上の水の厚さ × FaceScale + 128
    private const float FrontSoft = 0.25f;       // 前線の縁のぼかし (単位)

    private sealed class Map
    {
        internal int W, H, Ppu, Ox, Oy;
        internal byte[] Z;
    }

    private sealed class Room
    {
        internal GameObject Go;
        internal SpriteRenderer Sr;
        internal Texture2D Tex, Floor;
        internal byte[] Px;
        internal MaterialPropertyBlock Block;
        internal float X, Y; // 絵の原点の世界の位置
        internal bool Shown;
    }

    private static readonly System.Collections.Generic.Dictionary<string, Map> Maps = new();
    private static Room[] _rooms = Array.Empty<Room>();
    private static Map _map;
    private static Texture2D _flow;
    private static int _version = -1;
    private static float _drawn = -10f, _alpha = 1f;
    internal static int Draws;

    private static readonly int MainTexId = Shader.PropertyToID("_MainTex"), FloorTexId = Shader.PropertyToID("_FloorMask"), FloorOnId = Shader.PropertyToID("_FloorOn");
    private static readonly int FlowTexId = Shader.PropertyToID("_FlowTex");

    private static Map Load(string name)
    {
        if (Maps.TryGetValue(name, out var m)) return m;
        m = null;
        try
        {
            using Stream s = typeof(AnnexWaterArt).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Annex.{name}.height");
            if (s != null)
            {
                using var r = new BinaryReader(s);
                if (new string(r.ReadChars(4)) == "MRPH")
                {
                    m = new Map { W = r.ReadUInt16(), H = r.ReadUInt16(), Ppu = r.ReadUInt16(), Ox = r.ReadUInt16(), Oy = r.ReadUInt16() };
                    m.Z = r.ReadBytes(m.W * m.H);
                    if (m.Z.Length != m.W * m.H || m.Ppu == 0) m = null;
                }
            }
        }
        catch (Exception e) { Plugin.Logger.LogError($"[AnnexWaterArt] {name}: {e.Message}"); m = null; }
        if (m == null) Plugin.Logger.LogWarning($"[AnnexWaterArt] no height map {name}");
        Maps[name] = m;
        return m;
    }

    // 空間の絵ができた時 (全員の端末で)。heights = 高さの地図の名前・centers = 部屋ごとの全景の絵の原点 (世界)
    internal static void Build(Transform root, string heights, Vector2[] centers, float z)
    {
        Clear();
        _map = Load(heights);
        if (_map == null || !MrpBundle.WaterMaterial) return;
        if (!_flow)
        {
            _flow = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "MrpAnnexFlow" };
            _flow.SetPixel(0, 0, new Color32(128, 128, 0, 255));
            _flow.Apply(false, false);
        }
        _rooms = new Room[centers.Length];
        for (int i = 0; i < centers.Length; i++)
        {
            var o = new Room { X = centers[i].x, Y = centers[i].y, Px = new byte[_map.W * _map.H * 4] };
            o.Tex = new Texture2D(_map.W, _map.H, TextureFormat.RGBA32, false) { name = "MrpAnnexWater", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            o.Floor = FloorMask(_map);
            var sp = Sprite.Create(o.Tex, new Rect(0, 0, _map.W, _map.H), FxMath.V2(_map.Ox / (float)_map.W, _map.Oy / (float)_map.H), _map.Ppu, 0, SpriteMeshType.FullRect);
            sp.name = "MrpAnnexWater";
            o.Go = FxRoot.New("MrpAnnexWater", 0, root);
            o.Go.transform.position = FxMath.V3(o.X, o.Y, z);
            o.Sr = o.Go.AddComponent<SpriteRenderer>();
            o.Sr.sprite = sp;
            o.Sr.sharedMaterial = StillPool ? StillPool : MrpBundle.WaterMaterial;
            o.Sr.enabled = false;
            o.Block = new MaterialPropertyBlock();
            o.Block.SetTexture(MainTexId, o.Tex);
            o.Block.SetTexture(FloorTexId, o.Floor);
            o.Block.SetFloat(FloorOnId, 1f);
            o.Block.SetTexture(FlowTexId, _flow);
            o.Sr.SetPropertyBlock(o.Block);
            _rooms[i] = o;
        }
        _version = -1;
        Paint();
    }

    // 船の水の色 (明るい船の照明の下の青いプール) は使わない。暗い部屋に流れ込んだ水は自分の色をほとんど持たず、
    // 浅い所は床が透け、深い所は暗く濁るだけで、色は部屋の灯りの映り込み (Tints を頂点の色で掛ける) から来る。
    // 青を下地にすると赤い灯りを掛けた時に紫になる。水面の揺れの映り込み (光の網) は水だと読める手がかりなので残し、直射の光が無いぶん弱める。
    // 色は船の水の材質を写した物に持たせる (Android の libunity には MaterialPropertyBlock の色を書く口が無い)
    private static Material _still, _stillWade;
    private static Material StillPool => _still ? _still : _still = Still(MrpBundle.WaterMaterial, "MrpAnnexWater");
    // 別の空間で泳ぐ体のまわりの水 (WaterWade が会場の中にいる間だけ差し替える)
    internal static Material StillWade => _stillWade ? _stillWade : _stillWade = Still(MrpBundle.WadeMaterial, "MrpAnnexWade");
    private static Material Still(Material ship, string name)
    {
        if (!ship) return null;
        var m = new Material(ship) { name = name, hideFlags = HideFlags.DontUnloadUnusedAsset };
        m.SetColor("_Shallow", FxMath.Rgba(0.42f, 0.45f, 0.45f, 0.5f));
        m.SetColor("_Deep", FxMath.Rgba(0.16f, 0.18f, 0.18f, 0.82f));
        m.SetColor("_Abyss", FxMath.Rgba(0.04f, 0.04f, 0.045f, 0.95f));
        m.SetColor("_Outline", FxMath.Rgba(0.08f, 0.08f, 0.08f, 0.85f));
        m.SetColor("_Rim", FxMath.Rgba(1f, 0.96f, 0.9f, 0.8f));
        m.SetFloat("_Caustic", 0.14f);
        m.SetFloat("_Shaft", 0.3f);
        return m;
    }

    private static Texture2D FloorMask(Map m)
    {
        var px = new Color32[m.W * m.H];
        byte top = (byte)(FloorTop * 64f);
        for (int i = 0; i < px.Length; i++)
        {
            byte v = m.Z[i] != 255 && m.Z[i] <= top ? (byte)255 : (byte)0;
            px[i] = new Color32(v, v, v, 255);
        }
        var t = new Texture2D(m.W, m.H, TextureFormat.RGBA32, false) { name = "MrpAnnexFloor", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        t.SetPixels32(px);
        t.Apply(false, false);
        return t;
    }

    // 空間の絵の出かた (溶ける間は水も一緒に薄れる)
    internal static void SetAlpha(float a)
    {
        if (a == _alpha) return;
        _alpha = a;
        Paint();
    }

    // 部屋ごとの灯りの色 (水は暗い部屋の灯りを映すだけで、自分では光らない)
    private static readonly Color[] Tints = { Color.white, Color.white, Color.white, Color.white };
    internal static void SetTint(int room, Color c)
    {
        if (room < 0 || room >= Tints.Length || Tints[room] == c) return;
        Tints[room] = c;
        Paint();
    }

    // その点の部屋の灯りの色 (体の水面を床の水と同じに染める)
    internal static Color TintAt(Vector2 p)
    {
        var v = Annex.Current;
        int r = v != null ? Annex.RoomAt(v, p.x, p.y) : -1;
        return r >= 0 && r < Tints.Length ? Tints[r] : Color.white;
    }

    private static void Paint()
    {
        for (int i = 0; i < _rooms.Length; i++)
        {
            var o = _rooms[i];
            if (!o?.Sr) continue;
            var t = Tints[FxMath.Min(i, Tints.Length - 1)];
            o.Sr.color = FxMath.Rgba(t.r, t.g, t.b, _alpha);
        }
    }

    private const float VaporPerSec = 6f;   // 部屋が水で覆われている時に 1 秒に立つ湯気の数 (浅いほど少ない)
    private static float _vaporAcc;
    private static readonly System.Random Rnd = new();

    // 毎 tick (空間の絵がある間・全員の端末で)
    internal static void Tick()
    {
        if (_map == null || _rooms.Length == 0) return;
        Vapor(Time.fixedDeltaTime);
        float now = Time.time;
        if (_version == AnnexWater.Version || now - _drawn < Redraw) return;
        _version = AnnexWater.Version;
        _drawn = now;
        for (int r = 0; r < _rooms.Length; r++) Draw(_rooms[r], r);
    }

    // 蒸発していく水面から湯気を立てる (見た目だけ・端末ごとに乱数)
    private static void Vapor(float dt)
    {
        var v = Annex.Current;
        if (v == null || !AnnexWater.Wet || _alpha < 0.5f) return;
        for (int r = 0; r < _rooms.Length && r < v.Rooms.Length; r++)
        {
            float level = AnnexWater.LevelOf(r), front = AnnexWater.FrontOf(r);
            if (level <= 0.02f) continue;
            _vaporAcc += VaporPerSec * FxMath.Clamp01(level / 0.3f) * dt;
            Vector2 o = AnnexWater.OriginOf(r);
            float cx = v.X + v.Rooms[r].x, cy = v.Y + v.Rooms[r].y;
            for (int tries = 0; _vaporAcc >= 1f && tries < 8; tries++)
            {
                float x = cx + ((float)Rnd.NextDouble() - 0.5f) * v.FloorW, y = cy + ((float)Rnd.NextDouble() - 0.5f) * v.FloorH;
                float dx = x - o.x, dy = y - o.y;
                if (dx * dx + dy * dy > front * front) continue; // まだ濡れていない所
                _vaporAcc -= 1f;
                Terrain.FireFx.Vapor.Add((x, y));
            }
            if (_vaporAcc > 4f) _vaporAcc = 4f;
        }
    }

    // 口の濡れ (部屋ごとに最大 Annex.MaxDoors 本): 口の内側の中心・内への向き・口の半分の幅・濡れる距離
    private static readonly float[] LipX = new float[Annex.MaxDoors], LipY = new float[Annex.MaxDoors], LipIx = new float[Annex.MaxDoors],
        LipIy = new float[Annex.MaxDoors], LipHalf = new float[Annex.MaxDoors], LipR = new float[Annex.MaxDoors];
    private static readonly float[] LipD = new float[Annex.MaxDoors]; // 口の際の深さ (外の深さ・先へ行くほど浅い)
    private const float LipSoft = 0.45f;   // 膜の先の縁のぼかし (単位)

    private static int Lips(int room)
    {
        var v = Annex.Current;
        if (v == null || !AnnexWater.AnyLip) return 0;
        var doors = Annex.OpenDoors;
        int n = 0;
        for (int i = 0; i < doors.Count && i < LipR.Length; i++)
        {
            float reach = AnnexWater.LipOf(i);
            if (doors[i].Room != room || reach <= 0f) continue;
            var m = Annex.Mouth(v, room, doors[i].Dir);
            Annex.Into(m.Dir, out float ix, out float iy);
            LipX[n] = m.X; LipY[n] = m.Y; LipIx[n] = ix; LipIy[n] = iy; LipHalf[n] = m.Half; LipR[n] = reach;
            LipD[n] = reach / AnnexWater.LipReach;
            n++;
        }
        return n;
    }

    // 口の濡れの濃さ (0〜1) と深さ: 口の幅の中は内へまっすぐ、脇は丸く広がる。際は外と同じ深さで、先へ行くほど浅い
    private static float LipWet(int n, float wx, float wy, out float depth)
    {
        float best = 0f;
        depth = 0f;
        for (int k = 0; k < n; k++)
        {
            float dx = wx - LipX[k], dy = wy - LipY[k];
            float b = dx * LipIx[k] + dy * LipIy[k];          // 内への距離
            if (b < -0.05f) continue;
            float a = FxMath.Abs(dx * LipIy[k] - dy * LipIx[k]) - LipHalf[k]; // 口の端からの横の距離
            float d = a > 0f ? System.MathF.Sqrt(a * a + b * b) : b;
            float w = FxMath.Clamp01((LipR[k] - d) / LipSoft);
            float dep = LipD[k] * FxMath.Clamp01(1f - d / LipR[k]);
            if (w > best) best = w;
            if (dep > depth) depth = dep;
        }
        return best;
    }

    private static unsafe void Draw(Room o, int room)
    {
        if (o?.Sr == null) return;
        float level = AnnexWater.LevelOf(room), front = AnnexWater.FrontOf(room);
        bool pool = level > 0f && front >= 0f;
        int lips = Lips(room);
        if (!pool && lips == 0)
        {
            if (o.Shown) { o.Sr.enabled = false; o.Shown = false; }
            return;
        }
        if (!pool) level = 0f;
        var m = _map;
        Vector2 from = AnnexWater.OriginOf(room);
        float inv = 1f / m.Ppu;
        byte rDepth = (byte)FxMath.Clamp(level * 1024f / DeepScale * 255f, 1f, 255f);
        float filmScale = 1024f / DeepScale * 255f;
        float lvl64 = level * 64f;
        float x0 = o.X - m.Ox * inv, y0 = o.Y - m.Oy * inv;
        bool covered = front >= AnnexWater.FrontCover; // 前線が部屋を覆いきった後は距離を測らない
        byte top = (byte)(FloorTop * 64f);
        fixed (byte* z = m.Z) fixed (byte* px = o.Px)
        {
            int i = 0;
            for (int y = 0; y < m.H; y++)
            {
                float wy = y0 + (y + 0.5f) * inv;
                for (int x = 0; x < m.W; x++, i++)
                {
                    byte h = z[i];
                    byte* p = px + i * 4;
                    if (h == 255) { p[0] = p[1] = p[2] = p[3] = 0; continue; }
                    float hz = h * (1f / 64f), wet = 0f;
                    if (pool && h < lvl64)
                    {
                        wet = 1f;
                        if (!covered)
                        {
                            // 床より高い画素は、その高さの分だけ奥 (画面の上) に描かれているので、足元の床の位置で前線と比べる
                            float wx = x0 + (x + 0.5f) * inv, fy = wy - hz * 0.815f - from.y, fx = wx - from.x;
                            wet = FxMath.Clamp01((front - System.MathF.Sqrt(fx * fx + fy * fy)) / FrontSoft + 0.5f);
                        }
                    }
                    if (lips > 0 && h <= top)
                    {
                        float lw = LipWet(lips, x0 + (x + 0.5f) * inv, wy, out float ld);
                        if (lw > 0f && (wet <= 0f || level < ld))
                        {
                            p[0] = (byte)FxMath.Clamp(FxMath.Max(ld, 0.02f) * filmScale, 1f, 255f);
                            p[1] = 255;
                            p[2] = (byte)(FxMath.Max(wet, lw) * 255f);
                            p[3] = 0;
                            continue;
                        }
                    }
                    if (wet <= 0f) { p[0] = p[1] = p[2] = p[3] = 0; continue; }
                    p[0] = rDepth;
                    p[1] = 255;
                    p[2] = (byte)(wet * 255f);
                    p[3] = hz <= FloorTop ? (byte)0 : (byte)FxMath.Clamp((level - hz) * FaceScale + 128f, 129f, 255f);
                }
            }
            o.Tex.LoadRawTextureData((IntPtr)px, o.Px.Length);
        }
        o.Tex.Apply(false, false);
        if (!o.Shown) { o.Sr.enabled = true; o.Shown = true; }
        Draws++;
    }

    internal static void Clear()
    {
        foreach (var o in _rooms)
        {
            if (o == null) continue;
            if (o.Tex) UnityEngine.Object.Destroy(o.Tex);
            if (o.Floor) UnityEngine.Object.Destroy(o.Floor);
            if (o.Go) UnityEngine.Object.Destroy(o.Go);
        }
        _rooms = Array.Empty<Room>();
        _version = -1;
        _alpha = 1f;
    }

    internal static string Describe() => $"map={(_map != null ? $"{_map.W}x{_map.H}" : "-")} rooms={_rooms.Length} draws={Draws} shown={(_rooms.Length > 0 && _rooms[0] != null && _rooms[0].Shown)}";
}
