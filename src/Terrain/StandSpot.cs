using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 人を置く・戻す・押し出す・着地させる先を決める。
// 歩ける所の地図 (SolidMap) は壁の線しか知らず、後から置かれた台・瓦礫・家具の当たりを知らないので、当たり判定でも確かめる
internal static class StandSpot
{
    // 足元の体の大きさ。壁際に立っていただけの所は塞がっていない扱いにするため、体と同じくらいで見る
    internal const float Body = 0.2f;
    private const int FurnitureLayer = 1 << 12; // 机・緊急ボタンの台 (本編の ShipAndObjectsMask に入っていない)
    private const float Step = 0.15f;
    private const int Around = 16;

    // その点に体が収まるか (壁・台・瓦礫・家具の当たりに掛からない)
    internal static bool Roomy(Vector2 at, float radius)
    {
        foreach (var c in Physics2D.OverlapCircleAll(at, radius, Constants.ShipAndObjectsMask | FurnitureLayer))
            if (c && !c.isTrigger) return false;
        return true;
    }

    // その点に人を置いてよいか (床の上で、閉じた扉・台・瓦礫・家具に体が掛からない)。
    // ベント・端末・死体の上は人が普通に立てる所なので断らない (断ると押し出しや戻りが要らず遠くなる)
    internal static bool Open(Vector2 at, float radius = Body) => SolidMap.Valid && !SolidMap.Solid(at.x, at.y) && Roomy(at, radius);

    // at から近い順に、人を置いてよく同じ島で、間を壁が仕切っていない所 (薄い仕切りの両側は同じ島なので、線の上も見る)。
    // 手前に無ければ仕切りの向こう、それも無ければ床の地図で探した所 (体が収まる時だけ)。
    // それも無ければ false。at が壁の中 (島 0) の時は島を問わない
    internal static bool TryNear(Vector2 at, float max, out Vector2 spot, float radius = Body)
    {
        spot = at;
        if (!SolidMap.Valid) return false;
        int island = SolidMap.IslandAt(at.x, at.y);
        bool beyond = false;
        for (float r = Step; r <= max + 1e-4f; r += Step)
            for (int i = 0; i < Around; i++)
            {
                float a = i * (FxMath.PI * 2f / Around);
                var q = FxMath.V2(at.x + FxMath.Cos(a) * r, at.y + FxMath.Sin(a) * r);
                if ((island != 0 && SolidMap.IslandAt(q.x, q.y) != island) || !Open(q, radius + 0.05f)) continue;
                if (!TrickWall.Between(at.x, at.y, q.x, q.y)) { spot = q; return true; }
                if (!beyond) { beyond = true; spot = q; }
            }
        if (beyond) return true;
        if (!SolidMap.NearestFloor(at.x, at.y, max, 0.3f, out var floor) || !Roomy(floor, radius)) return false;
        spot = floor;
        return true;
    }

    // 体の根 (transform.position) を置く先 root を、足元で確かめてずらした根。ずらせなければ root のまま
    internal static Vector2 ForRoot(PlayerControl p, Vector2 root, float max = 1.5f)
    {
        if (!p || !SolidMap.Valid && !Maps.Athanasios.On) return root;
        Vector2 off = p.Collider ? p.Collider.offset : Vector2.zero;
        var foot = FxMath.V2(root.x + off.x, root.y + off.y);
        if (!SolidMap.Valid)
        {
            // 飛行船は歩ける所の地図を持たない: 当たりに体が掛かる時だけ、近い順に空いた所を探す
            if (Maps.SkyGates.Clear(foot, foot, Body)) return root;
            for (float r = Step; r <= max + 1e-4f; r += Step)
                for (int i = 0; i < Around; i++)
                {
                    float a = i * (FxMath.PI * 2f / Around);
                    var s = FxMath.V2(foot.x + FxMath.Cos(a) * r, foot.y + FxMath.Sin(a) * r);
                    if (Maps.SkyGates.Clear(foot, s, Body)) return FxMath.V2(s.x - off.x, s.y - off.y);
                }
            return root;
        }
        if (Open(foot) || !TryNear(foot, max, out var q)) return root;
        return FxMath.V2(q.x - off.x, q.y - off.y);
    }
}
