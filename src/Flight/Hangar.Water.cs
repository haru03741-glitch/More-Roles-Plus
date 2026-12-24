using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 格納庫の中の水・火・爆発。倉庫や食堂が水浸しになると、昇降口から階段を伝って流れ落ち、床を広がって発着口から船の外へ落ちる。
// 壁は壊れない。爆発は水を押しのけ、床を焦がし、そばの燃える物 (ドラム缶・樽・ボンベ) に火を付ける
internal static partial class Hangar
{
    private const float CabinTall = 0.7f; // 船室の床の高さ
    private static readonly string[] Fuel = { "drum", "barrels", "bottles" };

    // 階段を流れる水の音の真ん中
    internal static Vector2 StreamAt(int i) => i == 0 ? new((StairX + DownX) * 0.5f, LandN) : new((Stair2X + Down2X) * 0.5f, LandN + Stair2Dy);

    private static AnnexPool.Spec PoolSpec()
    {
        Rect R4(float x0, float y0, float x1, float y1) => Rect.MinMaxRect(Cx + x0, Cy + y0, Cx + x1, Cy + y1);
        float half = StairHalf + 0.3f, wide = StairHalf + 0.2f, dy = Stair2Dy;
        return new AnnexPool.Spec
        {
            Seeds = new[] { FxMath.V2(Cx + 2.4f, Cy + 0.4f), FxMath.V2(Cx + HatchX, Cy + 0.4f) },
            Slopes = new AnnexPool.Slope[]
            {
                new(R4(HatchX - HatchHalf, RampFoot, HatchX + HatchHalf, SillY), 0f, CabinTall),
                new(R4(HatchX - HatchHalf, SillY, HatchX + HatchHalf, CabinBack), CabinTall, CabinTall),
            },
            // 階段は立体の水。段と踊り場の下には床の水を入れない
            Blocks = new[]
            {
                R4(DownX - half, AlcoveS, StairX + half, Front), R4(StairX - wide, Front - 0.1f, StairX + half, StairLine + 0.9f),
                R4(Stair2X - wide, LandS + dy - 0.6f, Down2X + half, Front + dy), R4(Stair2X - half, Front + dy - 0.1f, Stair2X + wide, StairTop + dy + 0.1f),
            },
            Falls = new AnnexDrops.Fall[]
            {
                new("hangar_stair", 0, Cx, Cy, FxMath.V2(StairX, StairTop), FxMath.V2(DownX, Front + 0.5f)),
                new("hangar_stair2", 1, Cx, Cy, FxMath.V2(Stair2X, StairTop + dy), FxMath.V2(Down2X, Front + dy + 0.2f)),
            },
            Drains = new[] { R4(WellX0, WellY0, WellX1, WellY1) },
            Skip = new[] { _gate, _guard, EntryRoom.Gate },
            Wells = new AnnexDrops.Fall[] { new("hangar_well", -1, Cx, Cy, default, default) },
            WellZ = FloorZ + (LeafZ + WellZ) * 0.5f,
            Z = FloorZ - 0.01f,
        };
    }

    private static void TerrainBuild(Transform root)
    {
        AnnexPool.Build(root, _venue, PoolSpec());
        AnnexFire.Build(root, FloorZ - 0.015f);
    }

    // 損傷の列の受け手 (全員の端末で同じ順に)。船の中の損傷も来るので、中の物だけを見る
    private static void OnDamaged(ResolvedDamage r)
    {
        Vector2 c = r.Position;
        if (!Annex.Covers(c.x, c.y)) return;
        AnnexPool.Damaged(r);
        if (r.Kind == DamageKind.Explosion)
        {
            AnnexFire.Ignite(c.x, c.y, FxMath.Clamp(r.Size * 0.35f, 0.2f, 0.45f), 3.5f + 2f * r.Force, 0.55f, r.Seed);
            float reach = r.Size * 1.2f + 0.3f;
            for (int i = 0; i < Things.Length; i++)
            {
                ref readonly var t = ref Things[i];
                if (System.Array.IndexOf(Fuel, t.Name) < 0) continue;
                float x = Cx + (t.X0 + t.X1) * 0.5f, y = Cy + t.Y1, dx = x - c.x, dy = y - c.y;
                if (dx * dx + dy * dy < reach * reach) AnnexFire.Ignite(x, y, 0.42f, 11f, 0.9f, r.Seed + i);
            }
        }
        else if (r.Kind == DamageKind.Ignite)
            AnnexFire.Ignite(c.x, c.y, FxMath.Clamp(r.Size, 0.25f, 0.6f), 7f + 5f * r.Force, 0.7f + 0.3f * r.Force, r.Seed);
    }
}
