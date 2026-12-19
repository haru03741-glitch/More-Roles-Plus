using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 船が力を受けてひしんだ時に、床を走る大きなひび (DamageKind.Strain の見た目)。
// 起点から向きの先へ、折れ曲がり・枝分かれしながら壁に当たるまで進む。道筋は種から全員が同じ物を作る。
// 1 回のひび = 1 枚の網目。進む時刻を頂点に持たせ、開き方と光はシェーダ (MRP/HullCrack) が決めるので、毎フレーム書くのは船の力 1 つだけ。
// 同じ部屋にひびが増えるほど、前からあるひびも広がり、底から船の外の明かりが漏れる。時戻しは件の持ち物 (TerrainUndo) として消える。
internal static class StrainCracks
{
    private const float Step = 0.115f;         // 折れ曲がりの 1 区間
    private const float Speed = 15f;           // 先端が走る速さ (世界の単位/秒)
    private const int MaxBranches = 5, MaxLive = 140;
    private const float WidenPer = 0.13f, GlowFrom = 0.6f;

    private sealed class Crack
    {
        public GameObject Go;
        public MeshRenderer R;
        public Mesh Mesh;
        public int Zone;
        public float Was, Now, At;             // 広がり (前・今・変わった時刻)
        public float X, Y, Dx, Dy;             // 先端と、その向き
    }

    private struct Node { public float X, Y, W, T; }

    private static readonly List<Crack> Live = new();
    private static readonly Dictionary<int, float> ZoneStress = new(); // 部屋ごとのひずみ (0..)
    private static readonly List<Node> Path = new();
    private static readonly List<Vector3> Vs = new(), Ns = new();
    private static readonly List<Vector2> U0 = new(), U1 = new();
    private static readonly List<int> Tris = new();
    private static MaterialPropertyBlock _mpb;
    private static Material _mat;
    private static int _wasId, _nowId, _atId, _glowId, _loadId, _gen = -1;
    private static Vector4 _load;

    // 直前のひびの先端 (ホストが壁を割る所を決める)
    internal static float EndX, EndY, EndDx, EndDy, EndDelay;
    internal static bool EndAtWall;
    internal static int Made;
    // ひびが走った (真ん中の位置・強さ)。船の揺れの側が受ける
    internal static Action<float, float, float> Ran;

    internal static int Count => Live.Count;
    private static float StressOf(int zone) => ZoneStress.TryGetValue(zone, out float s) ? s : 0f;

    // 船内の物が押される力 (世界の 2D) と大きさ。毎フレーム呼ぶ (ひびの開き具合と時刻がここから決まる)
    internal static void SetLoad(float x, float y, float mag)
    {
        if (_loadId == 0) _loadId = Shader.PropertyToID("_MrpHullLoad");
        _load.x = x; _load.y = y; _load.z = mag; _load.w = Time.time;
        Shader.SetGlobalVector(_loadId, _load);
    }

    // その部屋で、いちばん新しいひびの先端 (次のひびはここから伸びる)。pick = 0..1 の乱数
    internal static bool Tip(int zone, float pick, out float x, out float y, out float dx, out float dy)
    {
        x = y = dx = dy = 0f;
        Sync();
        int n = 0;
        foreach (var c in Live) if (c.Zone == zone) n++;
        if (n == 0) return false;
        int k = Math.Min(n - 1, (int)(pick * n));
        foreach (var c in Live)
        {
            if (c.Zone != zone || k-- > 0) continue;
            x = c.X; y = c.Y; dx = c.Dx; dy = c.Dy;
            return true;
        }
        return false;
    }

    // その点の部屋の番号 (廊下はいちばん近い部屋)
    internal static int ZoneAt(float x, float y)
    {
        var ship = ShipStatus.Instance;
        if (!ship) return 0;
        int best = 0;
        float bestD = float.MaxValue;
        foreach (var r in ship.AllRooms)
        {
            if (!r || !r.roomArea || r.RoomId == SystemTypes.Hallway) continue;
            var b = r.roomArea.bounds;
            Vector3 lo = b.min, hi = b.max;
            float dx = Math.Max(0f, Math.Max(lo.x - x, x - hi.x)), dy = Math.Max(0f, Math.Max(lo.y - y, y - hi.y)), d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = (int)r.RoomId; }
        }
        return best;
    }

    private static void Sync()
    {
        if (_gen == GameClock.TerrainGen) return;
        _gen = GameClock.TerrainGen;
        Clear();
    }

    internal static void Clear()
    {
        foreach (var c in Live) Scrap(c);
        Live.Clear();
        ZoneStress.Clear();
    }

    private static void Scrap(Crack c)
    {
        if (c.Go) UnityEngine.Object.Destroy(c.Go);
        if (c.Mesh) UnityEngine.Object.Destroy(c.Mesh);
    }

    // 決まったひび 1 回を床に置く (全員の端末で同じ順に)
    // (壊す件の配る順の中で呼ばれるので、ここで投げると連番だけが進んで全員の地形が止まる)
    internal static string Place(in ResolvedDamage r)
    {
        int made = Made;
        string res;
        try { res = PlaceCore(r); }
        catch (Exception e) { Plugin.Logger.LogError($"[StrainCracks] {e}"); res = "strain error"; }
        if (Made == made) EndAtWall = false; // 描けなかったひびの先の壁は割らない
        return res;
    }

    private static string PlaceCore(in ResolvedDamage r)
    {
        Sync();
        if (!DamageMap.Usable) return "strain no map";
        float ang = MathF.Atan2(r.Direction.y, r.Direction.x);
        int zone = ZoneAt(r.Position.x, r.Position.y);
        float add = WidenPer * (0.5f + r.Force), was = StressOf(zone), now = Math.Min(1.6f, was + add);
        ZoneStress[zone] = now;
        TerrainUndo.OnUndo(() =>
        {
            // 同じ部屋に残るひびも、この件の前の開き方へ戻す
            ZoneStress[zone] = was;
            foreach (var o in Live) if (o.Zone == zone) { o.Was = o.Now; o.Now = was; o.At = Time.time; Push(o); }
        });

        var rnd = new System.Random(r.Seed * 7919 + 17);
        Vs.Clear(); Ns.Clear(); U0.Clear(); U1.Clear(); Tris.Clear();
        float width = 0.012f + 0.021f * r.Force, seed = r.Seed % 97 * 0.137f, born = Time.time;
        int branches = 0;
        Walk(rnd, r.Position.x, r.Position.y, ang, r.Size, width, 0f, 0, seed, born, ref branches);
        if (Vs.Count < 6) return "strain blocked";

        var mat = Mat();
        if (!mat) return "strain no material";
        var mesh = new Mesh { name = "MrpStrainCrack" };
        mesh.vertices = Vs.ToArray();
        mesh.normals = Ns.ToArray();
        mesh.uv = U0.ToArray();
        mesh.uv2 = U1.ToArray();
        mesh.triangles = Tris.ToArray();
        mesh.RecalculateBounds();
        var b = mesh.bounds;
        b.Expand(1f); // 帯は頂点を横へ広げて描く
        mesh.bounds = b;
        var go = Roles.FxRoot.New("MrpStrainCrack");
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        var c = new Crack { Go = go, R = mr, Mesh = mesh, Zone = zone, Was = was, Now = now, At = born, X = EndX, Y = EndY, Dx = EndDx, Dy = EndDy };
        Live.Add(c);
        TerrainUndo.OnUndo(() => { Live.Remove(c); Scrap(c); });
        foreach (var o in Live)
        {
            if (o.Zone != zone) continue;
            if (o != c) { o.Was = o.Now; o.Now = now; o.At = born; }
            Push(o);
        }
        if (Live.Count > MaxLive) { Scrap(Live[0]); Live.RemoveAt(0); }
        Made++;
        float mx = (r.Position.x + EndX) * 0.5f, my = (r.Position.y + EndY) * 0.5f;
        Hearing.At(r.Force > 0.55f ? "strain_crack_big" : (r.Seed & 1) == 0 ? "strain_crack_1" : "strain_crack_2", mx, my, 13f, 0.45f + 0.4f * r.Force,
            pitch: 0.94f + rnd.Next(13) * 0.01f);
        Ran?.Invoke(mx, my, r.Force);
        return $"strain zone={zone} stress={now:0.00} verts={Vs.Count} wall={EndAtWall}";
    }

    private static void Push(Crack c)
    {
        if (!c.R) return;
        _mpb ??= new MaterialPropertyBlock();
        if (_wasId == 0)
        {
            _wasId = Shader.PropertyToID("_StressWas");
            _nowId = Shader.PropertyToID("_StressNow");
            _atId = Shader.PropertyToID("_StressAt");
            _glowId = Shader.PropertyToID("_Glow");
        }
        _mpb.SetFloat(_wasId, c.Was);
        _mpb.SetFloat(_nowId, c.Now);
        _mpb.SetFloat(_atId, c.At);
        _mpb.SetFloat(_glowId, FxMath.Clamp01((c.Now - GlowFrom) / 0.75f));
        c.R.SetPropertyBlock(_mpb);
    }

    private static Material Mat()
    {
        var src = MrpBundle.HullMaterials[0];
        var decal = DamageMap.DecalMaterial;
        if (!src || !decal) return null;
        if (!_mat) _mat = new Material(src) { name = "MrpStrainCrack" };
        // 影の板の掛かり方はマップごとに違う (ひびの板と同じにする)
        _mat.SetFloat("_MaskLayer", decal.GetFloat("_MaskLayer"));
        _mat.SetFloat("_MaskComp", decal.GetFloat("_MaskComp"));
        _mat.renderQueue = decal.renderQueue;
        return _mat;
    }

    // 1 本の道筋: 折れ曲がりながら、壁に当たるか長さを使い切るまで。所々で枝を出す。先端が着く時刻は、途切れ途切れに走るように遅れを足す
    private static void Walk(System.Random rnd, float x, float y, float ang, float len, float width, float t, int depth, float seed, float born, ref int branches)
    {
        int steps = Math.Max(3, (int)(len / Step));
        int start = Path.Count;
        float heading = ang, zig = rnd.NextDouble() < 0.5 ? -1f : 1f, x0 = x, y0 = y, t0 = t;
        bool wall = false;
        Span<float> bx = stackalloc float[MaxBranches], by = stackalloc float[MaxBranches], ba = stackalloc float[MaxBranches], bt = stackalloc float[MaxBranches], bw = stackalloc float[MaxBranches], bl = stackalloc float[MaxBranches];
        int bn = 0;
        Path.Add(new Node { X = x, Y = y, W = depth == 0 ? width * 0.75f : width, T = t });
        for (int i = 1; i <= steps; i++)
        {
            float k = i / (float)steps;
            // 大きな向きはゆっくり曲がり、細かくは左右に折れる (時々大きく折れる)
            heading += ((float)rnd.NextDouble() - 0.5f) * 0.22f + (ang - heading) * 0.06f;
            zig = rnd.NextDouble() < 0.72 ? -zig : zig;
            float a = heading + zig * (0.14f + 0.5f * (float)(rnd.NextDouble() * rnd.NextDouble()));
            float s = Step * (0.7f + 0.7f * (float)rnd.NextDouble());
            float nx = x + MathF.Cos(a) * s, ny = y + MathF.Sin(a) * s * 0.88f;
            if (Blocked(nx, ny))
            {
                // 机や壁の角は脇へ逸れて走り続ける。どちらにも抜けられなければそこで止まる
                bool turned = false;
                for (int q = 1; q <= 6 && !turned; q++)
                {
                    float b = a + (q % 2 == 1 ? zig : -zig) * 0.38f * ((q + 1) / 2);
                    nx = x + MathF.Cos(b) * s; ny = y + MathF.Sin(b) * s * 0.88f;
                    if (Blocked(nx, ny)) continue;
                    turned = true;
                    heading = b;
                }
                if (!turned) { wall = true; break; }
            }
            x = nx; y = ny;
            t += s / Speed + (rnd.NextDouble() < 0.1 ? 0.03f + 0.09f * (float)rnd.NextDouble() : 0f);
            float w = width * (0.28f + 0.72f * MathF.Pow(1f - k, 0.7f)) * (0.8f + 0.45f * (float)rnd.NextDouble());
            Path.Add(new Node { X = x, Y = y, W = w, T = t });
            if (depth < 2 && bn < MaxBranches && branches < MaxBranches && i > 2 && i < steps - 3 && rnd.NextDouble() < (depth == 0 ? 0.1 : 0.06))
            {
                float side = rnd.NextDouble() < 0.5 ? -1f : 1f;
                bx[bn] = x; by[bn] = y; bt[bn] = t; bw[bn] = w * 0.7f;
                ba[bn] = heading + side * (0.45f + 0.6f * (float)rnd.NextDouble());
                bl[bn] = (len * (1f - k) + 0.4f) * (0.35f + 0.4f * (float)rnd.NextDouble());
                bn++;
                branches++;
            }
        }
        if (depth == 0)
        {
            float ex = x - x0, ey = y - y0, d = MathF.Sqrt(ex * ex + ey * ey);
            EndX = x; EndY = y; EndAtWall = wall; EndDelay = t - t0;
            if (d > 0.05f) { EndDx = ex / d; EndDy = ey / d; } else { EndDx = MathF.Cos(ang); EndDy = MathF.Sin(ang); }
        }
        Ribbon(start, seed + depth * 0.31f, born);
        Path.RemoveRange(start, Path.Count - start);
        for (int i = 0; i < bn; i++) Walk(rnd, bx[i], by[i], ba[i], bl[i], bw[i], bt[i], depth + 1, seed + i * 0.17f, born, ref branches);
    }

    // 机などの家具の上か。家具は床の地図では歩ける所に入っているので、家具の当たり判定で見る (絵は判定より少し外まである)
    internal static bool OnFurniture(float x, float y, float r = 0.16f) => Physics2D.OverlapCircleAll(FxMath.V2(x, y), r, 1 << 12).Length > 0;

    // 進めない所 (壁・家具) と、そのすぐ手前
    private static bool Blocked(float x, float y) => OnFurniture(x, y) || SolidMap.Valid &&
        (SolidMap.Solid(x, y) || SolidMap.Solid(x + 0.1f, y) || SolidMap.Solid(x - 0.1f, y) || SolidMap.Solid(x, y + 0.06f) || SolidMap.Solid(x, y - 0.06f));

    // 道筋を帯の頂点にする (1 点につき左右 2 つ。横へ広げるのはシェーダ)
    private static void Ribbon(int start, float seed, float born)
    {
        int n = Path.Count - start;
        if (n < 3) return;
        int v0 = Vs.Count;
        float dist = 0f, z = 0f;
        for (int i = 0; i < n; i++)
        {
            var p = Path[start + i];
            var a = Path[start + Math.Max(0, i - 1)];
            var b = Path[start + Math.Min(n - 1, i + 1)];
            float tx = b.X - a.X, ty = b.Y - a.Y, l = MathF.Sqrt(tx * tx + ty * ty);
            if (l < 1e-5f) { tx = 1f; ty = 0f; } else { tx /= l; ty /= l; }
            if (i > 0) { float sx = p.X - a.X, sy = p.Y - a.Y; dist += MathF.Sqrt(sx * sx + sy * sy); }
            if (i % 5 == 0) z = DamageMap.FloorZ(p.X, p.Y); // 部屋ごとに床の奥行きが違う
            // 先端は尖らせ、始まりも細くしてから太らせる
            float w = i == n - 1 ? 0.001f : p.W * FxMath.Min(1f, 0.15f + i * 0.28f);
            var at = FxMath.V3(p.X, p.Y, z);
            var nr = FxMath.V3(-ty, tx, w);
            Vs.Add(at); Vs.Add(at);
            Ns.Add(nr); Ns.Add(nr);
            U0.Add(FxMath.V2(-1f, dist)); U0.Add(FxMath.V2(1f, dist));
            var u = FxMath.V2(born + p.T, seed);
            U1.Add(u); U1.Add(u);
            if (i == 0) continue;
            int k = v0 + i * 2;
            Tris.Add(k - 2); Tris.Add(k - 1); Tris.Add(k);
            Tris.Add(k); Tris.Add(k - 1); Tris.Add(k + 1);
        }
    }

    internal static string Stat()
    {
        var sb = new System.Text.StringBuilder($"cracks={Live.Count} made={Made} end=({EndX:0.0},{EndY:0.0}) wall={EndAtWall}");
        foreach (var kv in ZoneStress) sb.Append($" {(SystemTypes)kv.Key}={kv.Value:0.00}");
        return sb.ToString();
    }
}
