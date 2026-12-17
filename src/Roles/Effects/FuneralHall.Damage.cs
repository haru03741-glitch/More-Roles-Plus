using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 会場が開いている間の損傷への反応 (全員の端末で同じ順に・損傷の列から)。
// 地形の地図は会場に届かないので、会場の物の反応はここで持つ。見た目だけで、RPC は増やさない。
//   幕の布: 爆風・押しに煽られて裾が舞い、ばねで戻る。爆発と火で裾から焦げ (残る)。水に浸かると裾から吸い上げて色が沈む (乾くとゆっくり戻る)。
//   入り口の幕 (船の側) も同じ: 船の中の爆発や水でも反応する。
internal static partial class FuneralHall
{
    private const float GustReach = 2.6f;     // 爆発の半径 × これ + 1 の距離まで布が煽られる
    private const float GustKick = 3.2f;      // 布の点に与える速さ (単位/秒・爆心のすぐ脇)
    private const float ScorchReach = 1.4f;   // 爆発の半径 × これの中の布が焦げる
    private const float SoakDark = 0.42f;     // 吸った所の暗さ
    private const float SoakEvery = 0.4f;     // 足元の水を読む間隔 (秒)
    private const float SoakRise = 0.6f, SoakDry = 0.012f; // 吸い上げる速さ・乾く速さ (単位/秒)
    private static readonly Color CharColor = new(0.12f, 0.085f, 0.07f, 1f);
    private static float _soakAt;

    // 損傷の列の受け手 (Annex.Venue.Damaged)
    private static void OnDamaged(ResolvedDamage r)
    {
        Vector2 c = r.Position;
        switch (r.Kind)
        {
            case DamageKind.Explosion:
                Gust(c, r.Size, 0.6f + 0.4f * r.Force, r.Seed);
                ScorchVeils(c.x, c.y, r.Size * ScorchReach, 0.75f);
                if (Annex.Covers(c.x, c.y)) BlastFire(c, r.Size, r.Force, r.Seed);
                break;
            case DamageKind.Push:
                Gust(c, FxMath.Max(0.4f, r.Size * 0.3f), 0.5f * r.Force, r.Seed);
                break;
            default:
                if (!r.Kind.IsFire() || r.Kind == DamageKind.Spill) break;
                ScorchVeils(c.x, c.y, FxMath.Max(0.5f, r.Size), 0.45f);
                // 会場の中の火: 付くが燃え広がらない (燃える範囲は狭く、燃える物が尽きたら消える)
                if (Annex.Covers(c.x, c.y)) AnnexFire.Ignite(c.x, c.y, FxMath.Clamp(r.Size, 0.25f, 0.6f), 7f + 5f * r.Force, 0.7f + 0.3f * r.Force, r.Seed);
                break;
        }
    }

    // 爆発で倒れた行灯の中の火が紙と畳に移る (和室)。畳は爆心でも焦げて少し燃える
    private const int FirstLantern = 5;      // 和室の立つ物の並びで、行灯が始まる番号
    private static void BlastFire(Vector2 c, float radius, float force, ushort seed)
    {
        if (_style != 0) return;
        var props = Props[_style];
        int room = Annex.RoomAt(_venue, c.x, c.y);
        if (room < 0) return;
        float ox = Cx + _venue.Rooms[room].x, oy = Cy;
        for (int i = FirstLantern; i < props.Length; i++)
        {
            float px = ox + props[i].X, py = oy + props[i].Y, dx = px - c.x, dy = py - c.y;
            float reach = radius * 1.3f + 0.3f;
            if (dx * dx + dy * dy > reach * reach) continue;
            AnnexFire.Ignite(px, py - 0.05f, 0.38f, 11f, 0.85f, seed + i);
        }
        AnnexFire.Ignite(c.x, c.y, FxMath.Clamp(radius * 0.35f, 0.2f, 0.45f), 3.5f + 2f * force, 0.55f, seed);
    }

    // 爆風: 爆心から離れる向きへ裾を押し、持ち上げる (近い点ほど強い)
    private static void Gust(Vector2 c, float radius, float strength, ushort seed)
    {
        float reach = radius * GustReach + 1f;
        foreach (var v in Veils)
        {
            if (v.Vel == null || v.Drop > 0f || v.Shown < 1f) continue;
            float ax = v.X - c.x, ay = v.Y - c.y;
            if (ax * ax + ay * ay > (reach + v.Half + 1f) * (reach + v.Half + 1f)) continue;
            bool any = false;
            for (int i = 0; i < v.Along; i++)
            {
                float px, py;
                if (v.Across) { px = v.X + v.Left + i * (v.W / (v.Along - 1)); py = v.Y; }
                else { px = v.X; py = v.Y + v.Bottom + i * (v.H / (v.Along - 1)); }
                float dx = px - c.x, dy = py - c.y, d = System.MathF.Sqrt(dx * dx + dy * dy);
                if (d >= reach) continue;
                float k = strength * (1f - d / reach);
                k *= k;
                // 同じ爆発なら全員の端末で同じ揺れ (点ごとのばらつきは損傷の種から)
                float jit = 0.8f + 0.4f * Hash(i, seed * 0.01f);
                if (v.Across)
                {
                    v.Vel[i] += (dx >= 0f ? 1f : -1f) * FxMath.Min(1f, FxMath.Abs(dx) / 0.6f) * GustKick * k * jit;
                    v.LiftVel[i] += GustKick * 1.2f * k * jit;
                }
                else v.Vel[i] += (ax >= 0f ? 1f : -1f) * GustKick * k * jit;
                any = true;
            }
            if (any) v.Dirty = true;
        }
    }

    // 焦げ: (x, y) から range の中の布の点に amount を足す (濡れた布は焦げにくい)。火が燃え続ける間も呼ばれる
    internal static void ScorchVeils(float x, float y, float range, float amount)
    {
        if (range <= 0f || amount <= 0f) return;
        foreach (var v in Veils)
        {
            if (v.Burn == null || v.Drop > 0f) continue;
            float ax = v.X - x, ay = v.Y - y, lim = range + v.Half + 1f;
            if (ax * ax + ay * ay > lim * lim) continue;
            float dry = 1f - 0.8f * FxMath.Clamp01(v.Soak / 0.3f);
            bool changed = false;
            for (int i = 0; i < v.Along; i++)
            {
                float px, py;
                if (v.Across) { px = v.X + v.Left + i * (v.W / (v.Along - 1)); py = v.Y; }
                else { px = v.X; py = v.Y + v.Bottom + i * (v.H / (v.Along - 1)); }
                float dx = px - x, dy = py - y, d2 = dx * dx + dy * dy;
                if (d2 >= range * range) continue;
                float add = amount * dry * (1f - System.MathF.Sqrt(d2) / range);
                float b = FxMath.Min(1f, v.Burn[i] + add);
                if (b - v.Burn[i] > 0.004f) { v.Burn[i] = b; changed = true; }
            }
            if (changed) { Paint(v); if (v.Mesh) v.Mesh.colors32 = v.C; }
        }
    }

    // 毎 tick (Frame から): 幕の足元の水を読み、裾から吸い上げる・乾く
    private static void TickSoak(float now)
    {
        if (now - _soakAt < SoakEvery) return;
        float dt = now - _soakAt;
        _soakAt = now;
        if (dt > 2f) dt = SoakEvery;
        foreach (var v in Veils)
        {
            if (v.Burn == null || v.Drop > 0f) continue;
            float depth = DepthBy(v);
            // 水面より上へも少し吸い上げる
            float want = depth > 0.02f ? depth * 1.35f + 0.1f : 0f;
            float s = v.Soak;
            if (want > s) s = FxMath.Min(want, s + SoakRise * dt);
            else if (s > 0f) s = FxMath.Max(want, s - SoakDry * dt);
            v.Soak = s;
            if (FxMath.Abs(s - v.SoakShown) > 0.03f || s == 0f && v.SoakShown != 0f)
            {
                Paint(v);
                if (v.Mesh) v.Mesh.colors32 = v.C;
            }
        }
    }

    // 幕の線の両側の深い方 (船の水・会場の水のどちらでも同じ読み口)
    private static float DepthBy(Veil v)
    {
        float nx = v.Across ? 0f : 0.35f, ny = v.Across ? 0.35f : 0f;
        float a = WaterSim.CurrentAt(FxMath.V2(v.X + nx, v.Y + ny), out _, out _);
        float b = WaterSim.CurrentAt(FxMath.V2(v.X - nx, v.Y - ny), out _, out _);
        return FxMath.Max(a, b);
    }

    private static bool Marked(Veil v)
    {
        if (v.Soak > 0f) return true;
        if (v.Burn == null) return false;
        for (int i = 0; i < v.Burn.Length; i++) if (v.Burn[i] > 0f) return true;
        return false;
    }

    // 点ごとの色: 吸い上げた高さより下は沈め、焦げた所は裾ほど炭の色へ
    private static void PaintMarks(Veil v, Color32 c)
    {
        int cols = v.Across ? v.Along : v.Other;
        float r0 = c.r / 255f, g0 = c.g / 255f, b0 = c.b / 255f;
        float wetTop = v.Bottom + v.Soak;
        // 横から見る幕は布の高さが見えないので、濡れは全体を浅く沈める
        float sideWet = SoakDark * 0.6f * FxMath.Clamp01(v.Soak / 0.5f);
        for (int idx = 0; idx < v.C.Length; idx++)
        {
            int a = v.Across ? idx % cols : idx / cols;
            float y = v.V[idx].y;
            float k = 1f;
            if (v.Soak > 0f) k -= v.Across ? SoakDark * FxMath.Clamp01((wetTop - y) / 0.12f + 0.5f) : sideWet;
            float r = r0 * k, g = g0 * k, b = b0 * k;
            float burn = v.Burn != null && a < v.Burn.Length ? v.Burn[a] : 0f;
            if (burn > 0f)
            {
                float hem = v.Across ? 1f - 0.65f * FxMath.Clamp01((y - v.Bottom) / (v.H * 0.75f)) : 1f;
                float bb = FxMath.Clamp01(burn * hem * 1.15f);
                r += (CharColor.r - r) * bb; g += (CharColor.g - g) * bb; b += (CharColor.b - b) * bb;
            }
            v.C[idx] = FxMath.Rgba32((byte)(r * 255f), (byte)(g * 255f), (byte)(b * 255f), c.a);
        }
    }

    internal static string DescribeVeils()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var v in Veils)
        {
            float burn = 0f;
            if (v.Burn != null) foreach (float b in v.Burn) burn = FxMath.Max(burn, b);
            sb.Append($" [{v.X:F1},{v.Y:F1} hall={v.InHall} live={v.Live} soak={v.Soak:F2} burn={burn:F2}]");
        }
        return sb.ToString();
    }
}
