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
    private const float ScorchReach = 1.4f;   // 爆発の半径 × これの中の布が焦げる
    private const float GlowReach = 1.8f;     // 爆発の半径 × これ + 0.5 の中の布が火の玉に照らされる
    private const float GlowFade = 3.2f;      // 照らされた明るさが引く速さ (1/秒)
    private const float SoakDark = 0.42f;     // 吸った所の暗さ
    private const float SoakEvery = 0.4f;     // 足元の水を読む間隔 (秒)
    private const float SoakRise = 0.6f, SoakDry = 0.012f; // 吸い上げる速さ・乾く速さ (単位/秒)
    private static readonly Color CharColor = new(0.12f, 0.085f, 0.07f, 1f);
    private static float _soakAt;
    private static readonly float[] SoakDepth = new float[64];

    // 損傷の列の受け手 (Annex.Venue.Damaged)
    private static void OnDamaged(ResolvedDamage r)
    {
        Vector2 c = r.Position;
        switch (r.Kind)
        {
            case DamageKind.Explosion:
                Gust(c, r.Size, 0.6f + 0.4f * r.Force, r.Seed, true);
                GlowVeils(c.x, c.y, r.Size, 1f);
                ScorchVeils(c.x, c.y, r.Size * ScorchReach, 0.75f);
                if (Annex.Covers(c.x, c.y)) BlastFire(c, r.Size, r.Force, r.Seed);
                Through(r);
                break;
            case DamageKind.Push:
                Gust(c, FxMath.Max(0.4f, r.Size * 0.3f), 0.5f * r.Force, r.Seed, false);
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

    // 光線が口 (at) を通り抜けた: 両側の幕を煽って焦がす (見た目だけ・全員の端末で)
    internal static void BeamThrough(Vector2 at, float size)
    {
        if (!Annex.Open || Annex.Current != _venue) return;
        float r = 0.5f + 0.3f * size;
        foreach (var d in Annex.OpenDoors)
        {
            var m = Annex.Mouth(_venue, d);
            if (!Near(d, at) && !Near(m, at)) continue;
            BeamAt(FxMath.V2(d.X, d.Y), r);
            BeamAt(FxMath.V2(m.X, m.Y), r);
            return;
        }
    }

    private static bool Near(in Annex.Door d, Vector2 at)
    {
        Annex.LineOf(d, at.x, at.y, out float along, out float depth);
        return FxMath.Abs(depth) < 0.1f && FxMath.Abs(along) <= d.Half + 0.1f;
    }

    private static void BeamAt(Vector2 c, float r)
    {
        Gust(c, r, 1f, 0, true);
        GlowVeils(c.x, c.y, r, 1f);
        ScorchVeils(c.x, c.y, r, 0.6f);
    }

    // 爆風: 爆心から離れる向きへ裾を押し、持ち上げる (近い点ほど強い・距離ぶん遅れて着く)
    private static void Gust(Vector2 c, float radius, float strength, ushort seed, bool blast)
    {
        float reach = radius * GustReach + 1f;
        foreach (var v in Veils) GustOne(v, c.x, c.y, reach, strength, seed, blast);
    }

    private static void GustOne(Veil v, float cx, float cy, float reach, float strength, ushort seed, bool blast)
    {
        if (v.Vel == null || v.Drop > 0f || v.Shown < 1f) return;
        float ax = v.X - cx, ay = v.Y - cy, lim = reach + v.Half + 1f;
        if (ax * ax + ay * ay > lim * lim) return;
        AddGust(v, cx, cy, reach, strength, seed, blast);
        v.Dirty = true;
    }

    // 火の玉の光: 近くの布を、線に沿って爆心に近い所ほど明るく照らす (向こう側から照らされた布は透けて赤く光る)
    private static void GlowVeils(float x, float y, float radius, float amount)
    {
        foreach (var v in Veils) GlowOne(v, x, y, radius, amount);
    }

    private static void GlowOne(Veil v, float x, float y, float radius, float amount)
    {
        if (v.Burn == null || v.Drop > 0f || v.Shown <= 0f) return;
        float reach = radius * GlowReach + 0.5f;
        float along = v.Across ? x - v.X : y - v.Y, depth = v.Across ? y - v.Y : x - v.X;
        float off = FxMath.Max(0f, FxMath.Abs(along) - v.Half);
        float d = FxMath.Sqrt(depth * depth + off * off);
        if (d >= reach) return;
        float g = amount * (1f - d / reach);
        if (g <= v.Glow) return;
        v.Glow = g;
        v.GlowAlong = FxMath.Clamp(along, -v.Half, v.Half);
        v.GlowWide = radius * 1.2f + 0.4f;
        Paint(v);
        if (v.Mesh) v.Mesh.colors32 = v.C;
    }

    private static void TickGlow(float dt)
    {
        foreach (var v in Veils)
        {
            bool painted = v.Painted;
            v.Painted = false;
            if (v.Glow <= 0f) continue;
            v.Glow -= GlowFade * dt * (0.4f + v.Glow);
            if (v.Glow < 0.02f) v.Glow = 0f;
            // 布が動いてこの tick に塗り直した幕は、次の tick の塗り直しで引いた光も入る
            if (painted && v.Glow > 0f) continue;
            Paint(v);
            if (v.Mesh) v.Mesh.colors32 = v.C;
        }
    }

    // 爆風は幕の向こうへも抜ける。入り口の線の近くの爆発を、対の口の同じ所 (線に沿う量と深さが同じ点) へ写し、
    // 向こう側の布を煽り・照らし・焦がし、線を越えた火の玉の分を向こうの部屋へ噴き出させ、こもった音を鳴らす。
    // 見た目と音だけ: 当たり・火・儀式の遅れは爆心の側だけで起きる (損傷の列は増やさない)
    private const float ThroughNear = 0.35f;  // 線の向こう側へこれ以上入った爆発は写さない (向こう側で起きた物として扱う)
    private static void Through(in ResolvedDamage r)
    {
        var doors = Annex.OpenDoors;
        if (doors.Count == 0 || _venue == null) return;
        Vector2 c = r.Position;
        bool inside = Annex.Covers(c.x, c.y);
        int room = inside ? Annex.RoomAt(_venue, c.x, c.y) : -1;
        if (inside && room < 0) return;
        float reach = r.Size * GustReach + 1f;
        var lp = PlayerControl.LocalPlayer;
        Vector2 ear = lp ? lp.GetTruePosition() : default;
        float bestEar = float.MaxValue, soundK = 0f;
        Vector2 soundAt = default;
        int outside = _roomN * 4;
        for (int i = 0; i < doors.Count; i++)
        {
            var d = doors[i];
            if (inside && d.Room != room) continue;
            var m = Annex.Mouth(_venue, d);
            var src = inside ? m : d;
            var dst = inside ? d : m;
            Annex.LineOf(src, c.x, c.y, out float along, out float depth);
            // 爆心の側 (会場なら内側・船なら外側) で起きた物だけ
            if (inside ? depth < -ThroughNear : depth > ThroughNear) continue;
            float off = FxMath.Max(0f, FxMath.Abs(along) - src.Half);
            float dist = FxMath.Sqrt(depth * depth + off * off);
            if (dist >= reach) continue;
            Vector2 vc = Annex.OnLine(dst, along, depth);
            int far = inside ? outside + i : d.Room * 4 + d.Dir;
            if (far < Veils.Count)
            {
                var v = Veils[far];
                GustOne(v, vc.x, vc.y, reach, 0.6f + 0.4f * r.Force, r.Seed, true);
                GlowOne(v, vc.x, vc.y, r.Size, 1f);
                ScorchOne(v, vc.x, vc.y, r.Size * ScorchReach, 0.75f);
            }
            // 火の玉が線を越えた分: 口から向こうの部屋へ噴き出す (向きは爆心から離れる側)
            float over = FxMath.Clamp01((r.Size - dist) / r.Size);
            Annex.Into(d.Dir, out float ix, out float iy);
            float sgn = inside ? -1f : 1f;
            if (over > 0f)
            {
                float a = FxMath.Clamp(along, -(dst.Half - 0.1f), dst.Half - 0.1f);
                Vector2 at = Annex.OnLine(dst, a, sgn * 0.12f);
                TerrainFx.ThroughBlast(at, FxMath.V2(ix * sgn, iy * sgn), dst.Half, over, r.Size, r.Seed, !inside);
            }
            // 音は聞く人に一番近い口から 1 回だけ (会場と船は離れた所にあるので、爆心の側の人には届かない)
            float ex = vc.x - ear.x, ey = vc.y - ear.y, e2 = ex * ex + ey * ey;
            if (e2 < bestEar) { bestEar = e2; soundAt = vc; soundK = 0.35f + 0.65f * FxMath.Clamp01(1f - dist / reach); }
        }
        if (soundK > 0f) Hearing.At("noise_boom", soundAt.x, soundAt.y, 18f, 0.9f * soundK, muffle: 0f, pitch: 0.94f);
    }

    // 焦げ: (x, y) から range の中の布の点に amount を足す (濡れた布は焦げにくい)。火が燃え続ける間も呼ばれる
    internal static void ScorchVeils(float x, float y, float range, float amount)
    {
        if (range <= 0f || amount <= 0f) return;
        foreach (var v in Veils) ScorchOne(v, x, y, range, amount);
    }

    private static void ScorchOne(Veil v, float x, float y, float range, float amount)
    {
        if (v.Burn == null || v.Drop > 0f) return;
        float ax = v.X - x, ay = v.Y - y, lim = range + v.Half + 1f;
        if (ax * ax + ay * ay > lim * lim) return;
        float dry = 1f - 0.8f * FxMath.Clamp01(v.Soak / 0.3f);
        bool changed = false;
        for (int i = 0; i < v.Along; i++)
        {
            ClothPoint(v, i, out float px, out float py);
            float dx = px - x, dy = py - y, d2 = dx * dx + dy * dy;
            if (d2 >= range * range) continue;
            float add = amount * dry * (1f - System.MathF.Sqrt(d2) / range);
            float b = FxMath.Min(1f, v.Burn[i] + add);
            if (b - v.Burn[i] > 0.004f) { v.Burn[i] = b; changed = true; }
        }
        if (changed) { Paint(v); if (v.Mesh) v.Mesh.colors32 = v.C; }
    }

    // 毎 tick (Frame から): 幕の足元の水を読み、裾から吸い上げる・乾く
    private static void TickSoak(float now)
    {
        if (now - _soakAt < SoakEvery) return;
        float dt = now - _soakAt;
        _soakAt = now;
        if (dt > 2f) dt = SoakEvery;
        int nv = FxMath.Min(Veils.Count, SoakDepth.Length);
        for (int k = 0; k < nv; k++) SoakDepth[k] = Veils[k].Burn == null || Veils[k].Drop > 0f ? 0f : DepthBy(Veils[k]);
        // 入り口の幕と会場の口の幕は同じ 1 枚の布の両面: どちらかの側の水を吸えば両面とも濡れる
        var doors = Annex.OpenDoors;
        int outside = _roomN * 4;
        for (int i = 0; i < doors.Count; i++)
        {
            int a = outside + i, b = doors[i].Room * 4 + doors[i].Dir;
            if (a >= nv || b >= nv) continue;
            float m = FxMath.Max(SoakDepth[a], SoakDepth[b]);
            SoakDepth[a] = m; SoakDepth[b] = m;
        }
        for (int k = 0; k < nv; k++)
        {
            var v = Veils[k];
            if (v.Burn == null || v.Drop > 0f) continue;
            float depth = SoakDepth[k];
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
        if (v.Soak > 0f || v.Folded || v.Glow > 0f) return true;
        if (v.Burn == null) return false;
        for (int i = 0; i < v.Burn.Length; i++) if (v.Burn[i] > 0f) return true;
        return false;
    }

    // 点ごとの色: 吸い上げた高さより下は沈め、焦げた所は裾ほど炭の色へ
    private static void PaintMarks(Veil v, Color32 c)
    {
        int cols = v.Across ? v.Along : v.Other, rows = v.Across ? v.Other : v.Along;
        float dxs = v.Across ? v.W / (v.Along - 1) : v.H / (v.Along - 1);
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
            // 襞: 上は留め具で平らなまま、下ほど寄った所の暗さが出る
            if (v.Folded && a < v.Fold.Length)
            {
                float h = (idx / cols) / (float)(rows - 1), loose = (1f - h) * FxMath.Sqrt(1f - h);
                float f = 1f + (v.Fold[a] - 1f) * (0.35f + 0.65f * loose);
                r *= f; g *= f; b *= f;
            }
            // 火の玉の光: 布を透かして赤く (黒い布は熾火の色・白い布は黄色がかった白)
            if (v.Glow > 0f)
            {
                float along = v.Across ? v.Left + a * dxs : v.Bottom + a * dxs;
                float gl = v.Glow * FxMath.Clamp01(1f - FxMath.Abs(along - v.GlowAlong) / v.GlowWide);
                if (gl > 0f)
                {
                    r = FxMath.Min(1f, r + gl * (0.75f + 0.25f * r));
                    g = FxMath.Min(1f, g + gl * (0.32f + 0.4f * g));
                    b = FxMath.Min(1f, b + gl * 0.12f * b);
                }
            }
            v.C[idx] = FxMath.Rgba32((byte)(r * 255f), (byte)(g * 255f), (byte)(b * 255f), c.a);
        }
    }

    internal static string DescribeVeils()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var v in Veils)
        {
            float burn = 0f, off = 0f, hem = 0f, lift = 0f;
            if (v.Burn != null) foreach (float b in v.Burn) burn = FxMath.Max(burn, b);
            for (int i = 0; v.Off != null && i < v.Along; i++)
            {
                off = FxMath.Max(off, FxMath.Abs(v.Off[i])); hem = FxMath.Max(hem, FxMath.Abs(v.Hem[i])); lift = FxMath.Max(lift, v.HemLift[i]);
            }
            sb.Append($" [{v.X:F1},{v.Y:F1} hall={v.InHall} live={v.Live} soak={v.Soak:F2} burn={burn:F2} off={off:F3} hem={hem:F3} lift={lift:F3} gust={v.GustN} glow={v.Glow:F2} fold={v.Folded}{(v.Leak ? $" leak={(v.Leak.enabled ? v.Leak.color.a : 0f):F2} plate={(v.Plate ? v.Plate.color.a : -1f):F2}" : "")}]");
        }
        return sb.ToString();
    }
}
