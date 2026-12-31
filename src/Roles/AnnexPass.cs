using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 幕の口を越える線と範囲。空間はマップの外の別の所にあるので、光線・弾・爆発は座標のままでは口の向こうへ届かない。
// 口の線を越えた所で、対の口の同じ所へずらして続ける (口は向きが揃っているので、向きは変わらない)。
// どの端末も同じ入り口の一覧を持っているので、計算の結果も揃う
internal static partial class Annex
{
    // 線の 1 区間。O = その側から見た線の起点 (越えた先では、ずらした起点)・A0〜A1 = 起点から測った長さ・Wall = 壁で止まった
    internal readonly record struct Leg(Vector2 O, float A0, float A1, bool Wall);

    private const float PastLine = 0.02f;  // 越えた後、線からこれだけ先から続ける
    private const float LineEdge = 0.05f;  // 向こうの口が狭い時に、端からこの内側へ寄せる
    private const int MaxLegs = 3;

    // from から dir へ len 進む間に口を越えるか。at = 越えるまでの長さ・shift = 向こう側へのずれ
    internal static bool Crosses(Vector2 from, Vector2 dir, float len, out float at, out Vector2 shift)
    {
        at = len;
        shift = default;
        if (_phase != Phase.Open || Doors.Count == 0) return false;
        bool found = false;
        int room = RoomAt(_venue, from.x, from.y);
        if (room < 0)
        {
            if (_venue.ExitOnly) return false;
            for (int i = 0; i < Doors.Count; i++)
            {
                var d = Doors[i];
                if (Hits(d, from, dir, 1f, at, out float t, out float along)) { at = t; shift = Between(d, Mouth(_venue, d), along); found = true; }
            }
            return found;
        }
        for (int k = 0; k < _venue.Mouths.Length; k++)
        {
            var m = Mouth(_venue, room, k);
            if (!Hits(m, from, dir, -1f, at, out float t, out float along)) continue;
            int i = 0;
            while (i < Doors.Count && (MouthOf(Doors[i]) != k || Doors[i].Room != room)) i++;
            if (i == Doors.Count) continue;
            at = t;
            shift = Between(m, Doors[i], along);
            found = true;
        }
        return found;
    }

    // 線が口 d を越えるか。way = 1 で入る向き・-1 で出る向き
    private static bool Hits(in Door d, Vector2 from, Vector2 dir, float way, float len, out float t, out float along)
    {
        t = along = 0f;
        float depth = Depth(d, from.x, from.y) * way;
        if (depth >= 0f) return false;
        Into(d.Dir, out float ix, out float iy);
        float rate = (dir.x * ix + dir.y * iy) * way;
        if (rate < 0.0001f) return false;
        t = -depth / rate;
        if (t >= len) return false;
        along = Along(d, from.x + dir.x * t, from.y + dir.y * t);
        return along > -d.Half && along < d.Half;
    }

    // 口 a の線の along の所を、口 b の同じ所へ移すずれ
    private static Vector2 Between(in Door a, in Door b, float along)
    {
        Point(a, along, 0f, out float ax, out float ay);
        Point(b, FxMath.Clamp(along, LineEdge - b.Half, b.Half - LineEdge), 0f, out float bx, out float by);
        return FxMath.V2(bx - ax, by - ay);
    }

    // 線を口で折りながら壁まで辿る。wall = 起点・向き・長さから壁までの長さを返す (無ければ長さのまま)
    internal static void Trace(Vector2 from, Vector2 dir, float len, System.Func<Vector2, Vector2, float, float> wall, List<Leg> into)
    {
        into.Clear();
        Vector2 o = from;
        float a = 0f;
        for (int i = 0; i < MaxLegs; i++)
        {
            var at = FxMath.V2(o.x + dir.x * a, o.y + dir.y * a);
            float rest = len - a, w = wall(at, dir, rest);
            if (i < MaxLegs - 1 && Crosses(at, dir, w, out float t, out var shift))
            {
                into.Add(new Leg(o, a, a + t, false));
                a += t + PastLine;
                o = FxMath.V2(o.x + shift.x, o.y + shift.y);
                if (a < len) continue;
                return;
            }
            into.Add(new Leg(o, a, a + w, w < rest));
            return;
        }
    }

    // 線の along の所の点
    internal static Vector2 PointAt(List<Leg> legs, Vector2 dir, float along)
    {
        for (int i = legs.Count - 1; i >= 0; i--)
            if (along >= legs[i].A0 || i == 0) return FxMath.V2(legs[i].O.x + dir.x * along, legs[i].O.y + dir.y * along);
        return default;
    }

    // 爆心 at から radius の中に p がいるか。口の向こうの人は、口を通してまっすぐ届く時だけ
    internal static bool Within(Vector2 at, Vector2 p, float radius)
    {
        float dx = p.x - at.x, dy = p.y - at.y;
        if (dx * dx + dy * dy <= radius * radius) return true;
        if (_phase != Phase.Open) return false;
        int ra = RoomAt(_venue, at.x, at.y), rp = RoomAt(_venue, p.x, p.y);
        if (ra == rp || (ra >= 0 && rp >= 0)) return false;
        foreach (var d in Doors)
        {
            if (d.Room != (ra >= 0 ? ra : rp)) continue;
            var m = Mouth(_venue, d);
            // 人を爆心の側へ写して測る
            float sx = m.X - d.X, sy = m.Y - d.Y;
            float qx = ra >= 0 ? p.x + sx : p.x - sx, qy = ra >= 0 ? p.y + sy : p.y - sy;
            dx = qx - at.x; dy = qy - at.y;
            float dist = dx * dx + dy * dy;
            if (dist > radius * radius || dist < 0.0001f) continue;
            dist = FxMath.Sqrt(dist);
            if (Hits(ra >= 0 ? m : d, at, FxMath.V2(dx / dist, dy / dist), ra >= 0 ? -1f : 1f, dist, out _, out _)) return true;
        }
        return false;
    }

    // 片方だけが空間の中か (間の壁を座標のまままっすぐ調べても意味が無い)
    internal static bool Split(Vector2 a, Vector2 b) => _phase == Phase.Open && RoomAt(_venue, a.x, a.y) < 0 != RoomAt(_venue, b.x, b.y) < 0;

    // 2 点の間の距離の 2 乗。空間の中と外なら、口を通った道のりで測る (届く距離の確かめ用)
    internal static float Apart2(Vector2 a, Vector2 b)
    {
        float dx = a.x - b.x, dy = a.y - b.y, straight = dx * dx + dy * dy;
        if (_phase != Phase.Open) return straight;
        int ra = RoomAt(_venue, a.x, a.y), rb = RoomAt(_venue, b.x, b.y);
        if (ra == rb || (ra >= 0 && rb >= 0)) return straight;
        Vector2 hall = ra >= 0 ? a : b, ship = ra >= 0 ? b : a;
        float best = float.MaxValue;
        foreach (var d in Doors)
        {
            if (d.Room != (ra >= 0 ? ra : rb)) continue;
            var m = Mouth(_venue, d);
            float x0 = ship.x - d.X, y0 = ship.y - d.Y, x1 = hall.x - m.X, y1 = hall.y - m.Y;
            best = FxMath.Min(best, FxMath.Sqrt(x0 * x0 + y0 * y0) + FxMath.Sqrt(x1 * x1 + y1 * y1));
        }
        return best < 1e9f ? best * best : straight;
    }

    // 矢印の指す所。空間の中と外では座標がつながっていないので、間にある口を指す (同じ側にいればそのまま)。
    // 飛行船アサナシオス号では、別の階へのつなぎ目も同じに指す
    internal static Vector3 PointTo(Vector3 target)
    {
        if (_phase == Phase.None || Doors.Count == 0) return Deck(target);
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return target;
        int room = RoomAt(_venue, target.x, target.y), view = ViewRoom;
        if (room == view) return view < 0 ? Deck(target) : target;
        var eye = Eye(lp, lp.GetTruePosition());
        float best = float.MaxValue, x = target.x, y = target.y;
        foreach (var d in Doors)
        {
            if (d.Room != (view >= 0 ? view : room)) continue;
            var to = view >= 0 ? Mouth(_venue, d) : d;
            float dx = to.X - eye.x, dy = to.Y - eye.y, q = dx * dx + dy * dy;
            if (q >= best) continue;
            best = q; x = to.X; y = to.Y;
        }
        var at = FxMath.V3(x, y, target.z);
        return view < 0 ? Deck(at) : at;
    }

    private static Vector3 Deck(Vector3 target) => Maps.Athanasios.On ? Maps.SkyWays.PointTo(target) : target;
}

// 本編の矢印 (タスク・死体の知らせ・追跡) も、空間の口を指す。飛行船アサナシオス号では、別の階へのつなぎ目を指す
[HarmonyPatch(typeof(ArrowBehaviour), nameof(ArrowBehaviour.UpdatePosition))]
internal static class AnnexArrowPatch
{
    public static void Prefix(ArrowBehaviour __instance, out (bool on, Vector3 was) __state)
    {
        __state = default;
        if (!Annex.Busy && !Maps.Athanasios.On) return;
        var was = __instance.target;
        var to = Annex.PointTo(was);
        if (to.x == was.x && to.y == was.y) return;
        __state = (true, was);
        __instance.target = to;
    }

    public static void Postfix(ArrowBehaviour __instance, (bool on, Vector3 was) __state)
    {
        if (__state.on) __instance.target = __state.was;
    }
}
