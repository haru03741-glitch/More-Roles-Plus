using System;
using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 壊れる瞬間の動き (崩れ落ちる塊・飛ぶ破片・土煙・火花・爆発の閃光)。
// 塊と破片は止まったらそのまま瓦礫として残し、土煙・火花・閃光は消える。
// 乱数は損傷イベントの種から作るので、全員が同じ散らばり方になる。
// 割れた塊と飛ぶ破片は残った壁の線 (WallSegments) に当たって跳ね返る (床の上の 2D + 高さの自前の動き)
internal static class TerrainFx
{
    private enum Kind { Fall, Fly, Puff, Spark, Flash, Piece, Junk }

    private sealed class Item
    {
        public Kind Kind;
        public Transform Tr;
        public SpriteRenderer Sr;
        public float T, Life;
        // 毎フレームの計算は managed の float だけで (Unity の Vector の演算子・コンストラクタは interop を通ってゴミを出す)
        public float Px, Py, Vx, Vy; // 床の上の位置と速さ
        public float Height, VH;   // 床からの高さ (3/4 視点なので画面では上にずれて見える)
        public float Rot, VRot;
        public float S0, S1, Z;
        public float ZS = 1f;     // z をずらす幅の倍率 (DamageMap.ZScale)
        public float SpriteW;     // 絵の幅 (土煙の倍率を毎フレーム出すため)
        public float H0;          // 塊: 落ち始めの高さ
        public float Sx, Sy, Sz;  // 塊: 元の倍率 (床に寝るにつれて縦を縮める)
        public float Lie;         // 塊: 今の寝かせ具合 (変わった時だけ倍率を書く)
        public float[] Walls;     // 跳ね返る壁の線 (WallSegments)。null なら壁を見ない
        public bool Hidden;       // 動き出すまで隠している (表示の切り替えは変わった時だけ書く)
        public bool Steer;        // 大きな瓦礫: ホストが決めた所 (Tx, Ty) へ放物線で飛んでそこで止まる (壁は見ない)
        public float Tx, Ty;
        public RubbleBlocks.Block Block; // 大きな瓦礫: 止まる所の当たり判定 (拾える試合では止まった絵を焼かずに渡す)
        public float Rest;        // 止まる高さ (瓦礫の山の上に乗る。0 = 床)
        public float PileX, PileY, PileRx, PileRy, PileH; // 落ちた所の山 (PileH = 0 なら山なし)
        public float Flip, VFlip; // 金属板: 空中で裏返る (横幅を cos で縮める)
        public float Roll;        // パイプ: 床を転がる (半径。0 = 転がらない)
        public int Bounces;
        public float HomeX, HomeY; // 爆心 / 叩いた側の床。壁の線の上から動き出す時は、この点と同じ側へだけ線を越えてよい
        public object Owner;       // 出した件 (時戻しで取り消されたら一緒に消す・TerrainUndo.Token)
        public bool OnBody;        // 人を覆う山の塊: 体より手前に描いたまま残す (床の板へ焼かない・山の高さで手前へずらさない)
    }

    private static readonly List<Item> Items = new();
    internal static int LiveCount => Items.Count;
    internal static bool HideJunk; // テスト用: 船の瓦礫を見えなくする (乱数の消費は変えない = 塊の割れ方は同じ)
    private static Sprite _flash;
    private static bool _flashSearched;
    private static long _lastMs;

    private const float Gravity = 9f;
    // 壁の面の高さ (3/4 視点で、壁の上面は床よりこれだけ上に描かれている)。崩れた塊はこの高さまでしか落ちない
    private const float WallHeight = 0.85f;
    // 床に落ちた塊は寝る: 縦をこの割合に、横をこの割合に縮める (重なって 1 枚の面に見えないよう、隙間が空く程度に小さく)
    private const float LieFlatY = 0.45f, LieFlatX = 0.75f;
    // 壁に当たった時: 壁に垂直な速さはこの割合で跳ね返り、沿う速さはこの割合に減る
    private const float WallBounce = 0.35f, WallSlide = 0.7f;

    // ── 発生 ───────────────────────────────────────────────────────────

    // 打撃で壁が崩れる: 壁の区間に沿って塊が上から落ちて山になり、根元に土煙。
    // axis = 抜けた向き (振った向き)・force = 振りの強さ。強いほど山が向こう側へ押し出される。
    // pieces = 壁の絵を割った塊 (元の場所に重なっている)。叩いた所から順に、壁の根元へ落ちて向こうへ寄る
    // from = 叩いた側の床 (塊の落ちる先は、ここから残った壁を越えずに届く所)。
    // given = 大きな瓦礫の止まる所 (客: ホストから届いた物 / null = ここで決める)。返り値 = 置いた瓦礫
    public static RubbleLanding[] Crumble(Vector2 center, Vector2 tangent, Vector2 normal, Vector2 axis, float force, float length, ushort seed,
        List<BreakPiece> pieces, List<Vector2> segs, float[] walls, Vector2 from, RubbleLanding[] given, bool burnt = false, bool shot = false)
    {
        // shot = 銃弾で撃ち抜かれた: 叩き崩すのでなく弾に押されるので、塊は小さく、破片は弾の向き (穴の向こう) へ遠くまで飛ぶ
        float push = shot ? 0.45f : 0f;
        var rnd = new System.Random(seed ^ Hash(center));
        int mat = burnt ? WallMat() : 0;
        Vector2 hit = center;
        center += axis * (force * 0.3f);
        int made = 0;
        var byRank = new Item[pieces?.Count ?? 0];
        if (pieces != null)
            for (int rank = 0; rank < pieces.Count; rank++)
            {
                var p = pieces[rank];
                Vector2 ground = Ground(p.Origin, segs, walls, from, out float h);
                // 崩れて落ちた先: 根元から振った向きへ少し (強いほど遠く)・壁に沿ってわずかに散る
                Vector2 rest = ground + axis * (0.1f + (float)rnd.NextDouble() * 0.5f + force * 0.3f + push)
                                      + tangent * (((float)rnd.NextDouble() - 0.5f) * 0.6f);
                var it = AddPiece(p, ground, h, walls, from);
                if (it == null) continue;
                // 高い所からは落ちるのに掛かる時間で、低い所 (横の壁) は小さく跳ねて、落ちた先へ滑る
                it.VH = h > 0.05f ? 0f : 0.9f;
                float flight = h > 0.05f ? MathF.Sqrt(2f * h / Gravity) : 2f * it.VH / Gravity;
                float k = 1f / (flight + 0.15f);
                it.Vx = (rest.x - ground.x) * k;
                it.Vy = (rest.y - ground.y) * k;
                it.VRot = ((float)rnd.NextDouble() - 0.5f) * 80f;
                it.T = -(0.04f + (p.Origin - hit).magnitude * 0.12f + (float)rnd.NextDouble() * 0.08f);
                byRank[rank] = it;
                made++;
            }
        int chunks = made >= 6 ? (shot ? 2 : 4) : (shot ? 8 : 16); // 絵の塊が出ない壁 (横の壁は枠線だけ) は手続きの塊で崩す
        for (int k = 0; k < chunks; k++)
        {
            float along = ((float)rnd.NextDouble() - 0.5f) * length;
            float across = ((float)rnd.NextDouble() - 0.4f) * 0.45f; // 壁の線に寄せて山にする (叩いた側の反対へ少し多め)
            Vector2 rest = center + tangent * along - normal * across;
            float size = (0.24f + (float)rnd.NextDouble() * 0.22f) * (shot ? 0.6f : 1f);
            if (shot) rest += axis * (0.1f + (float)rnd.NextDouble() * push);
            var it = Spawn(Kind.Fall, DebrisArt.Chunk(rnd.Next()), rest, size, keep: true);
            if (burnt) it.Sr.color = Charred(mat, rnd);
            it.Height = 0.35f + (float)rnd.NextDouble() * 0.45f; // 壁の高さから落ちる
            it.T = -(float)rnd.NextDouble() * 0.25f;            // 崩れ始めをずらす
            it.Rot = (float)rnd.NextDouble() * 360f;
            it.VRot = ((float)rnd.NextDouble() - 0.5f) * 200f;
        }
        for (int k = 0; k < (shot ? 34 : 22); k++)
        {
            Vector2 rest = center + tangent * (((float)rnd.NextDouble() - 0.5f) * length * 1.2f) - normal * (((float)rnd.NextDouble() - 0.4f) * 0.9f);
            if (shot) rest += axis * ((float)rnd.NextDouble() * 1.1f); // 撃ち抜かれた細かい破片は穴の向こうへ散る
            var it = Spawn(Kind.Fall, DebrisArt.Pebble, rest, 0.06f + (float)rnd.NextDouble() * 0.07f, keep: true);
            if (burnt) it.Sr.color = Ash(rnd);
            it.Height = 0.2f + (float)rnd.NextDouble() * 0.5f;
            it.T = -(float)rnd.NextDouble() * 0.35f;
        }
        for (int k = 0; k < 7; k++)
        {
            var puff = Dust(center + tangent * (((float)rnd.NextDouble() - 0.5f) * length), rnd, 0.55f, 1.3f);
            if (burnt) puff.Sr.color = SootPuff; // 焼けて崩れた所は土煙でなく煤けた煙
        }
        // 焼けて崩れた: 崩れた瞬間に火の粉が舞い、瓦礫の山がしばらく燻って煙と火の粉を上げる
        if (burnt) FireFx.AddSmolder(center.x, center.y, tangent.x, tangent.y, length * 0.5f, SmolderTime, true);
        // 船の中の瓦礫: 壁の根元に山 (真ん中ほど高く積もる) を作り、金属板・パイプ・配線・ナット・壁の中身を落とす
        var pile = new Pile { X = center.x + axis.x * 0.15f, Y = center.y + axis.y * 0.15f, Rx = length * 0.65f, Ry = 0.4f, H = 0.1f + force * 0.05f };
        Stain(new Vector2(pile.X, pile.Y), length * 1.5f, 0.35f);
        foreach (var it in byRank) if (it != null) SetPile(it, pile);
        foreach (var (art, count, size) in burnt ? BurnJunk[mat] : CrumbleJunk)
            for (int k = 0; k < count; k++)
            {
                Vector2 src = hit + tangent * (((float)rnd.NextDouble() - 0.5f) * length);
                // 3 つに 2 つは振った向きへ (穴の中と向こう)、残りは叩いた側へこぼれる
                Vector2 to = rnd.NextDouble() < (shot ? 0.85 : 0.66)
                    ? axis * (0.15f + (float)rnd.NextDouble() * 0.6f + force * 0.4f + push * 1.5f)
                    : -axis * (0.1f + (float)rnd.NextDouble() * 0.35f);
                to += tangent * (((float)rnd.NextDouble() - 0.5f) * 0.5f);
                var it = Junk(art, rnd, src, size, walls, pile);
                if (burnt)
                {
                    var c = art == JunkArt.Grit ? Ash(rnd) : Charred(mat, rnd); // 隠す時も乱数は同じだけ引く (端末ごとに続きの瓦礫がずれない)
                    if (!HideJunk) it.Sr.color = c;
                }
                it.Height = 0.15f + (float)rnd.NextDouble() * 0.6f;
                float flight = MathF.Sqrt(2f * it.Height / Gravity) + 0.25f;
                it.Vx = to.x / flight; it.Vy = to.y / flight;
                it.VH = 0.4f + (float)rnd.NextDouble() * 1.2f;
                it.T = -(0.03f + (float)rnd.NextDouble() * 0.35f);
            }
        return Settle(byRank, pieces, walls, given);
    }

    // 人が瓦礫の下敷きになる (全員の端末で)。塊は崩れた壁 (from = 抜けた所の床の点) から倒れる側 (axis) へ飛び、
    // 先頭の塊が立っている体の頭と肩に当たる。呼ぶ側はその時 (hit 秒後) に体を崩し、続く塊が崩れた体の上に積もって山になる。
    // wall = false (崩れた壁が分からない) の時は真上から落ちてくる。
    // slab = 壁が丸ごと崩れた: 先頭は大きな板で、倒れ込んで体にのしかかり、その上に塊が乗る。
    // 塊は体より手前 (足元の y の奥行きより手前) に描き、止まっても床の板へ焼かない (体を覆ったまま残る・当たり判定は無い)。
    // face = 体の向き (+1 右・-1 左)。潰れた体は足元から向いている側へ 1 単位ほど伸びるので、山はその真ん中に積もる。
    // 返り値 = 出した物 (時戻しで助かった時に消す)
    internal static List<GameObject> Bury(Vector2 feet, Vector2 from, bool wall, Vector2 axis, float face, ushort seed, bool slab, out float hit)
    {
        var made = new List<GameObject>();
        var rnd = new System.Random(seed ^ Hash(feet));
        float al = MathF.Sqrt(axis.x * axis.x + axis.y * axis.y);
        if (al < 1e-3f) { axis = new Vector2(0f, -1f); al = 1f; }
        float ax = axis.x / al, ay = axis.y / al;
        // 壁に沿う向き (塊が崩れた幅に散る)
        float wx = -ay, wy = ax;
        // 飛び出す所: 壁の抜けた所の床。壁際に立っていて体に重なるほど近い時は、体から壁の側へ 0.3 戻った所 (壁の上の方が倒れてくる)。
        // 壁が分からない時は倒れる側の手前の真上
        float sx = from.x, sy = from.y;
        float fdx = feet.x - sx, fdy = feet.y - sy;
        if (!wall || fdx * fdx + fdy * fdy < 0.3f * 0.3f) { sx = feet.x - ax * 0.3f; sy = feet.y - ay * 0.3f; }
        // 潰れた体の真ん中 (足元から向いている側へ 0.5・上へ 0.17)
        float cx = feet.x + face * 0.5f, cy = feet.y + 0.17f;
        var pile = new Pile { X = cx, Y = cy, Rx = 0.66f, Ry = 0.3f, H = slab ? 0.36f : 0.3f };
        float zBase = feet.y / 1000f - 0.0008f;
        int order = 0;
        // 壁の上の方 (穴より上の崩れた所) の高さ h から、(tx, ty) へ放物線で落ちる
        Item Drop(Sprite sp, float size, float ox, float oy, float tx, float ty, float h, float delay, float spin)
        {
            var it = Spawn(Kind.Junk, sp, new Vector2(ox, oy), size, keep: true);
            it.OnBody = true;
            it.Height = h;
            float flight = MathF.Sqrt(2f * h / Gravity) + 0.05f;
            it.Vx = (tx - ox) / flight; it.Vy = (ty - oy) / flight;
            it.VH = 0f;
            it.T = -delay;
            it.Rot = (float)rnd.NextDouble() * 360f;
            it.Tr.rotation = RotZ(it.Rot);
            it.VRot = spin;
            it.Bounces = 3; // 落ちた所でほとんど跳ねない (山に食い込む)
            // 遅く落ちた物ほど上に積もる
            it.Z = zBase - 0.00004f * order++;
            SetPile(it, pile);
            if (HideJunk) it.Sr.color = Color.clear;
            made.Add(it.Tr.gameObject);
            return it;
        }
        // 体に当てる塊: 飛び出す所から、立っている体の (px, py) を高さ hh で通り、その先へ落ちる。当たる時 (秒) を返す
        float Strike(Sprite sp, float size, float spread, float px, float py, float h, float hh, float delay, float spin, out Item it)
        {
            float ox = sx + wx * spread, oy = sy + wy * spread;
            float ts = MathF.Sqrt(2f * (h - hh) / Gravity), all = MathF.Sqrt(2f * h / Gravity) + 0.05f;
            float q = ts / all;
            it = Drop(sp, size, ox, oy, ox + (px - ox) / q, oy + (py - oy) / q, h, delay, spin);
            return delay + ts;
        }
        float t0 = 0.12f;
        float top = wall ? 0.95f : 1.4f; // 壁の上面より少し上 (崩れて傾いた上の方) / 真上の高い所
        float headY = 0.5f;              // 立っている体の肩から頭の高さ
        hit = float.MaxValue;
        if (slab)
        {
            // 大きな板: 壁の側から体を横切る向きで倒れ込み、体にのしかかる
            hit = Strike(DebrisArt.Plate(rnd.Next()), 1.05f, 0f, feet.x, feet.y, top + 0.05f, headY + 0.1f, t0, 0f, out var it);
            it.Rot = MathF.Atan2(ay, ax) * 57.29578f + 90f + ((float)rnd.NextDouble() - 0.5f) * 20f;
            it.Tr.rotation = RotZ(it.Rot);
            it.Bounces = 4;
            // 仕掛け壁の板の青みがかった灰に寄せる
            if (!HideJunk) it.Sr.color = new Color(0.74f, 0.8f, 0.94f, 1f);
        }
        // 先頭の大きな塊が 2 つ、頭と肩に続けて当たる
        for (int k = 0; k < 2; k++)
        {
            float side = (k == 0 ? -0.08f : 0.1f) + ((float)rnd.NextDouble() - 0.5f) * 0.06f;
            float at = Strike(DebrisArt.Chunk(rnd.Next()), 0.34f + (float)rnd.NextDouble() * 0.08f, side * 2f,
                feet.x + wx * side, feet.y + wy * side, top - (float)rnd.NextDouble() * 0.08f, headY + (float)rnd.NextDouble() * 0.15f,
                t0 + (slab ? 0.04f : 0f) + k * 0.07f, ((float)rnd.NextDouble() - 0.5f) * 240f, out _);
            if (at < hit) hit = at;
        }
        // 当たった所の粉 (体の高さ)
        for (int k = 0; k < 2; k++)
        {
            var puff = Dust(new Vector2(feet.x + ((float)rnd.NextDouble() - 0.5f) * 0.3f, feet.y), rnd, 0.32f, 0.7f);
            puff.Height = headY + 0.05f + (float)rnd.NextDouble() * 0.15f;
            puff.T = -(hit + k * 0.06f);
            puff.Z = zBase - 0.002f;
        }
        // 残りは崩れていく体の上に落ちて積もる (大きい塊から先に、小さい物が隙間を埋める)。
        // 壁から飛ぶ物は壁の幅に沿って散って飛び出す
        float lo = wall ? 0.5f : 0.9f, span = wall ? 0.45f : 0.6f;
        float o0 = hit + 0.02f - (wall ? 0.2f : 0.35f); // 当たってから少し後に落ち始めた物が届く
        if (o0 < t0) o0 = t0;
        void Rain(Sprite sp, float size, float tx, float ty, float h, float delay, float spin)
        {
            float u = ((float)rnd.NextDouble() - 0.5f) * 0.9f;
            float ox = wall ? sx + wx * u : tx - ax * 0.3f, oy = wall ? sy + wy * u : ty - ay * 0.3f;
            Drop(sp, size, ox, oy, tx, ty, h, delay, spin);
        }
        int big = slab ? 7 : 13;
        for (int k = 0; k < big; k++)
        {
            // 体の長さに沿って偏りなく並べ (帯ごとに 1 つ)、上下に散らす
            float u = (k + (float)rnd.NextDouble()) / big * 2f - 1f;
            float tx = cx + u * 0.52f, ty = cy + ((float)rnd.NextDouble() - 0.5f) * 0.3f * MathF.Sqrt(1f - u * u * 0.6f);
            Rain(DebrisArt.Chunk(rnd.Next()), 0.26f + (float)rnd.NextDouble() * 0.16f, tx, ty, lo + (float)rnd.NextDouble() * span,
                o0 + k * 0.045f + (float)rnd.NextDouble() * 0.05f, ((float)rnd.NextDouble() - 0.5f) * 240f);
        }
        for (int k = 0; k < 7; k++)
        {
            float tx = cx + ((float)rnd.NextDouble() - 0.5f) * 0.95f, ty = cy + ((float)rnd.NextDouble() - 0.5f) * 0.3f;
            Rain(k < 2 ? DebrisArt.Core(rnd.Next()) : DebrisArt.Plate(rnd.Next()), 0.14f + (float)rnd.NextDouble() * 0.1f, tx, ty,
                lo - 0.1f + (float)rnd.NextDouble() * span, o0 + 0.3f + k * 0.05f, ((float)rnd.NextDouble() - 0.5f) * 400f);
        }
        for (int k = 0; k < 24; k++)
        {
            float tx = cx + ((float)rnd.NextDouble() - 0.5f) * 1.4f, ty = cy + ((float)rnd.NextDouble() - 0.5f) * 0.5f;
            Rain(DebrisArt.Pebble, 0.05f + (float)rnd.NextDouble() * 0.06f, tx, ty, lo - 0.1f + (float)rnd.NextDouble() * span,
                o0 + 0.05f + (float)rnd.NextDouble() * 0.6f, 0f);
        }
        // 落ちた所の土煙 (山より手前)
        for (int k = 0; k < 6; k++)
        {
            var puff = Dust(new Vector2(cx + ((float)rnd.NextDouble() - 0.5f) * 1.1f, cy - 0.05f), rnd, 0.5f, 1.4f);
            puff.T = -(hit + 0.25f + k * 0.07f);
            puff.Z = zBase - 0.002f;
        }
        Stain(new Vector2(cx, cy - 0.05f), 1.5f, hit + 0.3f);
        return made;
    }

    // 打撃が当たったが崩れない: 小さな土煙と、欠けた小石が少しこぼれる
    public static void Chip(Vector2 at, Vector2 dir, ushort seed)
    {
        var rnd = new System.Random(seed ^ Hash(at));
        for (int k = 0; k < 4; k++)
        {
            Vector2 rest = at - dir * (0.05f + (float)rnd.NextDouble() * 0.3f) + new Vector2(0f, ((float)rnd.NextDouble() - 0.5f) * 0.3f);
            var it = Spawn(Kind.Fall, DebrisArt.Pebble, rest, 0.06f + (float)rnd.NextDouble() * 0.05f, keep: true);
            it.Height = 0.15f + (float)rnd.NextDouble() * 0.3f;
        }
        Dust(at - dir * 0.1f, rnd, 0.35f, 0.8f);
    }

    // 銃弾で削れた (まだ抜けない): 削れた所から細かい破片が撃った側へ跳ね、粉が薄く立つ。削れるほど多い (worn = 削れた回数 1..)。
    // 金属の壁 (ポーラスとファングル以外) は火花も散る
    public static void ShotSpall(Vector2 at, Vector2 dir, Vector2 normal, int worn, ushort seed)
    {
        var rnd = new System.Random(seed ^ Hash(at));
        int n = 3 + 2 * Math.Clamp(worn, 1, 3);
        for (int k = 0; k < n; k++)
        {
            Vector2 rest = at + normal * (0.08f + (float)rnd.NextDouble() * 0.45f) + new Vector2(-normal.y, normal.x) * (((float)rnd.NextDouble() - 0.5f) * 0.5f);
            var it = Spawn(Kind.Fall, DebrisArt.Pebble, rest, 0.035f + (float)rnd.NextDouble() * 0.04f, keep: true);
            it.Height = 0.2f + (float)rnd.NextDouble() * 0.3f;
        }
        var ship = ShipStatus.Instance;
        bool metal = ship && ship.Type != ShipStatus.MapType.Pb && ship.Type != ShipStatus.MapType.Fungle;
        if (metal)
            for (int k = 0; k < 4; k++)
            {
                float ang = ((float)rnd.NextDouble() - 0.5f) * 2.4f;
                float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
                var it = Spawn(Kind.Spark, DebrisArt.Spark, at, 0.05f + (float)rnd.NextDouble() * 0.04f, keep: false);
                float sp = 1.5f + (float)rnd.NextDouble() * 1.5f;
                it.Vx = (normal.x * ca - normal.y * sa) * sp; it.Vy = (normal.x * sa + normal.y * ca) * sp;
                it.Height = 0.25f;
                it.VH = 0.6f + (float)rnd.NextDouble();
                it.Life = 0.12f + (float)rnd.NextDouble() * 0.15f;
            }
        Dust(at + normal * 0.08f, rnd, 0.22f + 0.05f * worn, 0.7f);
    }

    // 物ごと壊れる家具を叩いた (まだ壊れない): 叩いた所から素材の細かい物が少し飛ぶ (金属 = 火花 / 木 = 木くず)
    public static void PropChip(Vector2 at, Vector2 dir, bool wood, ushort seed)
    {
        var rnd = new System.Random(seed ^ Hash(at));
        for (int k = 0; k < (wood ? 4 : 5); k++)
        {
            float ang = ((float)rnd.NextDouble() - 0.5f) * 2.2f;
            float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
            float vx = -dir.x * ca + dir.y * sa, vy = -dir.x * sa - dir.y * ca; // 叩いた側へ跳ね返る
            float sp = 1.2f + (float)rnd.NextDouble() * 1.4f;
            var it = wood
                ? Spawn(Kind.Junk, DebrisArt.Splinter(rnd.Next()), at, 0.07f + (float)rnd.NextDouble() * 0.05f, keep: true)
                : Spawn(Kind.Spark, DebrisArt.Spark, at, 0.06f + (float)rnd.NextDouble() * 0.04f, keep: false);
            it.Vx = vx * sp; it.Vy = vy * sp;
            it.Height = 0.25f;
            it.VH = 0.8f + (float)rnd.NextDouble() * 1.2f;
            if (wood) { it.Rot = (float)rnd.NextDouble() * 360f; it.VRot = ((float)rnd.NextDouble() - 0.5f) * 720f; }
            else it.Life = 0.15f + (float)rnd.NextDouble() * 0.15f;
        }
        if (wood) Dust(at - dir * 0.1f, rnd, 0.3f, 0.6f);
    }

    // 物ごと壊れる家具が壊れた: 家具の絵を割った欠片 (元の場所に重なって出る) が向き dir へ飛んで床に散らばる。
    // parts = 欠片の絵・元の真ん中 (ワールド)・床の高さ (その下の床の y)。sx, sy = 元の家具の倍率 (向きの反転を含む)。
    // 金属は欠片が空中で裏返り、火花が散る。木は木くずと、中の粉の煙 (dustTint) が出る。
    // 欠片は止まった所に残る (当たり判定なし)。home = 叩いた側の床 (壁の線の上から動き出す欠片が越えてよい側)
    // decide = 大きな欠片の止まる所をここで決めて拾える塊にする (ホスト)。given = 届いた止まる所 (客・null か空なら置かない)。
    // 返り値 = 置いた塊
    public static RubbleLanding[] Shatter(List<(Sprite Sp, Vector2 At, float FloorY)> parts, float sx, float sy, Vector2 center, Vector2 dir,
        bool wood, int sparks, Color dustTint, ushort seed, float[] walls, Vector2 home, bool decide = false, RubbleLanding[] given = null)
    {
        var rnd = new System.Random(seed ^ Hash(center));
        var items = decide || given is { Length: > 0 } ? new Item[parts.Count] : null;
        int idx = 0;
        foreach (var (sp, at, floorY) in parts)
        {
            float h = Math.Max(0f, at.y - floorY);
            var it = SpawnScaled(Kind.Junk, sp, new Vector2(at.x, floorY), sx, sy);
            if (items != null) items[idx] = it;
            idx++;
            it.Height = h;
            it.Walls = walls;
            it.HomeX = home.x; it.HomeY = home.y;
            // 向きから ±35° に散る。真ん中から外れた欠片ほど外へ開く
            float ang = ((float)rnd.NextDouble() - 0.5f) * 1.22f;
            float ox = at.x - center.x, oy = floorY - center.y;
            float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
            float vx = dir.x * ca - dir.y * sa + ox * 0.5f, vy = dir.x * sa + dir.y * ca + oy * 0.5f;
            float spd = 1f + (float)rnd.NextDouble();
            it.Vx = vx * spd; it.Vy = vy * spd;
            it.VH = 1f + (float)rnd.NextDouble() * 0.8f;
            it.VRot = ((float)rnd.NextDouble() - 0.5f) * 360f;
            if (!wood) it.VFlip = (rnd.NextDouble() < 0.5 ? -1f : 1f) * (5f + (float)rnd.NextDouble() * 5f);
        }
        if (wood)
        {
            for (int k = 0; k < 20; k++)
            {
                float ang = (float)(rnd.NextDouble() * Math.PI * 2);
                float sp = 0.5f + (float)rnd.NextDouble() * 1.3f;
                var it = Spawn(Kind.Junk, DebrisArt.Splinter(rnd.Next()), center, 0.07f + (float)rnd.NextDouble() * 0.09f, keep: true);
                it.Vx = (MathF.Cos(ang) + dir.x) * sp; it.Vy = (MathF.Sin(ang) + dir.y) * sp;
                it.Walls = walls;
                it.HomeX = home.x; it.HomeY = home.y;
                it.Height = 0.15f + (float)rnd.NextDouble() * 0.3f;
                it.VH = 1f + (float)rnd.NextDouble() * 1.6f;
                it.Rot = (float)rnd.NextDouble() * 360f;
                it.VRot = ((float)rnd.NextDouble() - 0.5f) * 900f;
                it.T = -(float)rnd.NextDouble() * 0.05f;
            }
            var puff = Dust(center, rnd, 0.55f, 0.9f);
            puff.Sr.color = dustTint;
        }
        for (int k = 0; k < sparks; k++)
        {
            float ang = ((float)rnd.NextDouble() - 0.5f) * 2.6f;
            float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
            float sp = 2f + (float)rnd.NextDouble() * 3f;
            var it = Spawn(Kind.Spark, DebrisArt.Spark, center, 0.07f + (float)rnd.NextDouble() * 0.05f, keep: false);
            it.Vx = (dir.x * ca - dir.y * sa) * sp; it.Vy = (dir.x * sa + dir.y * ca) * sp;
            it.Height = 0.3f;
            it.VH = 1f + (float)rnd.NextDouble() * 1.5f;
            it.Life = 0.25f;
        }
        return items == null ? Array.Empty<RubbleLanding>() : SettleParts(items, parts, sx, sy, walls, decide ? null : given);
    }

    // 絵を割った欠片を大きい順に並べて止まる所を決める (並びは全員で同じ: 欠片は種から決まり、同じ大きさなら元の順)
    private static RubbleLanding[] SettleParts(Item[] items, List<(Sprite Sp, Vector2 At, float FloorY)> parts, float sx, float sy, float[] walls, RubbleLanding[] given)
    {
        int n = items.Length;
        var size = new float[n];
        var order = new int[n];
        for (int i = 0; i < n; i++)
        {
            var r = parts[i].Sp.rect;
            float ppu = parts[i].Sp.pixelsPerUnit;
            size[i] = Math.Max(Math.Abs(r.width / ppu * sx), Math.Abs(r.height / ppu * sy));
            order[i] = i;
        }
        Array.Sort(order, (a, b) => size[a] != size[b] ? size[b].CompareTo(size[a]) : a.CompareTo(b));
        var byRank = new Item[n];
        var sizes = new float[n];
        for (int k = 0; k < n; k++) { byRank[k] = items[order[k]]; sizes[k] = size[order[k]]; }
        return Settle(byRank, sizes, walls, given);
    }

    // 剥げかけの表面が欠け落ちる: 細胞の絵 (元の場所に重なっている) が根元 (baseY) へ落ちて手前へ転がる
    public static void DropPeel(BreakPiece p, float baseY, Vector2 dir, int seed)
    {
        var rnd = new System.Random(seed);
        float h = Math.Max(0f, p.Origin.y - baseY);
        var it = AddPiece(p, new Vector2(p.Origin.x, p.Origin.y - h), h, null, p.Origin);
        if (it == null) return;
        float flight = MathF.Sqrt(2f * h / Gravity) + 0.15f;
        it.Vx = ((float)rnd.NextDouble() - 0.5f) * 0.3f / flight;
        it.Vy = -dir.y * (0.15f + (float)rnd.NextDouble() * 0.2f) / flight; // 叩いた側へ
        it.VRot = ((float)rnd.NextDouble() - 0.5f) * 120f;
        it.T = -(0.02f + (float)rnd.NextDouble() * 0.06f);
    }

    // 爆発: 本編の爆発の絵が一瞬 → 塊が外へ飛んで散らばる → 火花と煙。
    // 向きに偏った爆発 (force > 0) は塊と火花も向きの先へ多く飛ぶ
    public static RubbleLanding[] Explosion(Vector2 c, float radius, Vector2 dir, float force, ushort seed,
        List<BreakPiece> pieces, List<Vector2> segs, float[] walls, RubbleLanding[] given)
    {
        var rnd = new System.Random(seed ^ Hash(c));
        int made = 0;
        var byRank = new Item[pieces?.Count ?? 0];
        if (pieces != null)
            for (int rank = 0; rank < pieces.Count; rank++)
            {
                var p = pieces[rank];
                Vector2 ground = Ground(p.Origin, segs, walls, c, out float h);
                var it = AddPiece(p, ground, h, walls, c);
                if (it == null) continue;
                Vector2 away = p.Origin - c;
                float m = away.magnitude;
                away = m > 1e-3f ? away / m : new Vector2(MathF.Cos(seed), MathF.Sin(seed));
                // 爆心に近い塊ほど速く飛ぶ
                float sp = radius * (1.5f + (float)rnd.NextDouble() * 2f) * Math.Clamp(1.4f - m / (radius * 2f), 0.4f, 1.4f);
                it.Vx = (away.x + dir.x * force) * sp;
                it.Vy = (away.y + dir.y * force) * sp;
                it.VH = 1f + (float)rnd.NextDouble() * 1.5f;
                it.VRot = ((float)rnd.NextDouble() - 0.5f) * 300f;
                byRank[rank] = it;
                made++;
            }
        TerrainDamage.Mark("fxpieces");
        // 閃光・飛ぶ塊・染み・火花・煙は見た目だけ (止まる所の同期に使う塊は上で作った)。爆発のフレームを軽くするため次のフレームで出す
        Defer(() => ExplosionArt(c, radius, dir, force, made, rnd, walls));
        var res = Settle(byRank, pieces, walls, given);
        TerrainDamage.Mark("settle");
        return res;
    }

    // マップの外の別の空間の爆発: 閃光・火花・煙だけ (船の瓦礫と床の焦げは出さない・壁が無いので跳ね返らない)
    internal static string AnnexBlast(in ResolvedDamage r)
    {
        Vector2 c = r.Position, dir = r.Direction;
        float radius = r.Size, force = r.Force;
        var rnd = new System.Random(r.Seed ^ Hash(c));
        Defer(() =>
        {
            var flash = FlashSprite();
            if (flash)
            {
                var f = Spawn(Kind.Flash, flash, c, radius * 1.6f, keep: false);
                f.Life = 0.45f;
                f.Z -= 0.01f * f.ZS;
            }
            for (int k = 0; k < 18; k++)
            {
                float ang = (float)(rnd.NextDouble() * Math.PI * 2);
                float sp = 3f + (float)rnd.NextDouble() * 4f;
                var it = Spawn(Kind.Spark, DebrisArt.Spark, c, 0.08f + (float)rnd.NextDouble() * 0.06f, keep: false);
                it.Vx = (MathF.Cos(ang) + dir.x * force) * sp;
                it.Vy = (MathF.Sin(ang) + dir.y * force) * sp;
                it.VH = 1f + (float)rnd.NextDouble() * 2f;
                it.Life = 0.35f + (float)rnd.NextDouble() * 0.5f;
            }
            // 煙は自分では光らないので、空間の灯りの色で照らす (暗い部屋で灰白の煙だけが浮かない)。閃光と火花は自分で光るのでそのまま
            var lit = Roles.AnnexWaterArt.TintAt(c);
            lit.a = 1f;
            for (int k = 0; k < 6; k++)
            {
                float ang = (float)(rnd.NextDouble() * Math.PI * 2);
                Dust(c + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * radius * 0.5f * (float)rnd.NextDouble(), rnd, radius * 0.6f, 1.3f).Sr.color = lit;
            }
        });
        return "annex";
    }

    // 幕の向こうで起きた爆発のうち、入り口の線を越えてこちらへ抜けた分: 口から噴き出す火の玉の端・火花・押し出される煙。
    // at = 線のこちら側のすぐ前・dir = 噴き出す向き・half = 口の幅の半分・over = 火の玉が線を越えた割合 (0〜1)。
    // 爆心はこの場所に無いので、塊・染み・跳ね返りは出さない
    private static Sprite _throughLight;
    internal static void ThroughBlast(Vector2 at, Vector2 dir, float half, float over, float radius, ushort seed, bool annex)
    {
        var rnd = new System.Random(seed ^ Hash(at) ^ 0x5a17);
        var side = new Vector2(-dir.y, dir.x);
        Defer(() =>
        {
            var flash = FlashSprite();
            if (flash && over > 0.15f)
            {
                // 幕の陰に隠れないよう、越えた分だけ口の先へ押し出す
                var f = Spawn(Kind.Flash, flash, at + dir * (radius * (0.25f + 0.45f * over)), radius * (0.6f + 0.8f * over), keep: false);
                f.Life = 0.3f + 0.15f * over;
                f.Z -= 0.01f * f.ZS;
            }
            // 口から差し込む火の玉の光が床を照らす (幕の陰に火の玉が隠れても、向こうで何かが燃え上がったと分かる)
            if (!_throughLight) _throughLight = Fx.FxSprites.Rect(64, 64, Fx.FxSprites.Soft, "MrpThroughLight");
            var lightAt = at + dir * (radius * (0.35f + 0.4f * over));
            var l = Spawn(Kind.Flash, _throughLight, lightAt, radius * (1.4f + 1.6f * over), keep: false);
            l.Sr.color = new Color(1f, 0.5f, 0.17f, 1f);
            l.Life = 0.35f + 0.25f * over;
            l.Z -= 0.008f * l.ZS;
            int sparks = 4 + (int)(10f * over);
            for (int k = 0; k < sparks; k++)
            {
                // 口から扇に (真横へは出ない)
                float a = ((float)rnd.NextDouble() - 0.5f) * 1.6f;
                float ca = MathF.Cos(a), sa = MathF.Sin(a);
                var p = at + side * (((float)rnd.NextDouble() * 2f - 1f) * half * 0.7f);
                float sp = (2.5f + (float)rnd.NextDouble() * 3.5f) * (0.5f + 0.5f * over);
                var it = Spawn(Kind.Spark, DebrisArt.Spark, p, 0.07f + (float)rnd.NextDouble() * 0.05f, keep: false);
                it.Vx = (dir.x * ca + side.x * sa) * sp;
                it.Vy = (dir.y * ca + side.y * sa) * sp;
                it.VH = 0.6f + (float)rnd.NextDouble() * 1.4f;
                it.Life = 0.3f + (float)rnd.NextDouble() * 0.4f;
            }
            // 煙は布の裾と端から押し出され、こちらへ流れ込んで広がる (会場では灯りの色に照らす)
            var lit = annex ? Roles.AnnexWaterArt.TintAt(at) : Color.white;
            lit.a = 1f;
            int puffs = 2 + (int)(4f * over);
            for (int k = 0; k < puffs; k++)
            {
                var p = at + side * (((float)rnd.NextDouble() * 2f - 1f) * half * 0.9f);
                var it = Dust(p, rnd, radius * (0.35f + 0.3f * over), 1.4f);
                float sp = (0.6f + (float)rnd.NextDouble() * 0.9f) * (0.5f + over);
                float drift = ((float)rnd.NextDouble() - 0.5f) * 0.5f;
                it.Vx = dir.x * sp + side.x * drift;
                it.Vy = dir.y * sp + side.y * drift;
                if (annex) it.Sr.color = lit;
            }
        });
    }

    // 爆発の見た目だけの物 (rnd は塊の後の続きをそのまま使う)
    private static void ExplosionArt(Vector2 c, float radius, Vector2 dir, float force, int made, System.Random rnd, float[] walls)
    {
        var flash = FlashSprite();
        if (flash)
        {
            var f = Spawn(Kind.Flash, flash, c, radius * 1.6f, keep: false);
            f.Life = 0.45f;
            f.Z -= 0.01f * f.ZS;
        }
        int chunks = made >= 6 ? 4 : 12;
        for (int k = 0; k < chunks; k++)
        {
            float ang = (float)(rnd.NextDouble() * Math.PI * 2);
            float sp = radius * (2.5f + (float)rnd.NextDouble() * 3f);
            var it = Spawn(Kind.Fly, DebrisArt.Chunk(rnd.Next()), c, 0.12f + (float)rnd.NextDouble() * 0.14f, keep: true);
            it.Vx = (MathF.Cos(ang) + dir.x * force) * sp;
            it.Vy = (MathF.Sin(ang) + dir.y * force) * sp;
            it.Walls = walls;
            it.VH = 1.5f + (float)rnd.NextDouble() * 2f;
            it.VRot = ((float)rnd.NextDouble() - 0.5f) * 720f;
        }
        // 船の中の瓦礫が外へ飛び散る (爆発は山にしない)
        foreach (var (art, count, size) in BlastJunk)
            for (int k = 0; k < count; k++)
            {
                float ang = (float)(rnd.NextDouble() * Math.PI * 2);
                float sp = radius * (1.8f + (float)rnd.NextDouble() * 3.2f);
                var it = Junk(art, rnd, c, size, walls, default);
                it.Vx = (MathF.Cos(ang) + dir.x * force) * sp;
                it.Vy = (MathF.Sin(ang) + dir.y * force) * sp;
                it.Height = 0.1f;
                it.VH = 1.5f + (float)rnd.NextDouble() * 2.5f;
                it.T = -(float)rnd.NextDouble() * 0.06f;
            }
        Stain(c, radius * 1.6f, 0.2f);
        for (int k = 0; k < 18; k++)
        {
            float ang = (float)(rnd.NextDouble() * Math.PI * 2);
            float sp = 3f + (float)rnd.NextDouble() * 4f;
            var it = Spawn(Kind.Spark, DebrisArt.Spark, c, 0.08f + (float)rnd.NextDouble() * 0.06f, keep: false);
            it.Vx = (MathF.Cos(ang) + dir.x * force) * sp;
            it.Vy = (MathF.Sin(ang) + dir.y * force) * sp;
            it.VH = 1f + (float)rnd.NextDouble() * 2f;
            it.Life = 0.35f + (float)rnd.NextDouble() * 0.5f;
        }
        for (int k = 0; k < 6; k++)
        {
            float ang = (float)(rnd.NextDouble() * Math.PI * 2);
            Dust(c + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * radius * 0.5f * (float)rnd.NextDouble(), rnd, radius * 0.6f, 1.3f);
        }
    }

    // 破壊の見た目だけの後回し (次のフレームの頭か、次の破壊を適用する前に出す。船が替わっていたら捨てる)
    private static readonly List<Action> Deferred = new();
    private static int _deferGen;
    internal static void Defer(Action a)
    {
        if (Deferred.Count == 0) _deferGen = GameClock.TerrainGen;
        else if (_deferGen != GameClock.TerrainGen) { Deferred.Clear(); _deferGen = GameClock.TerrainGen; }
        var owner = TerrainUndo.Token;
        Deferred.Add(owner == null ? a : () => TerrainUndo.RunAs(owner, a));
    }

    internal static bool HasDeferred => Deferred.Count > 0;

    internal static void RunDeferred()
    {
        if (Deferred.Count == 0) return;
        if (_deferGen != GameClock.TerrainGen) { Deferred.Clear(); return; }
        // 走っている間に足された分も同じ回で出す (順は足した順)
        for (int i = 0; i < Deferred.Count; i++)
        {
            try { Deferred[i](); }
            catch (Exception e) { Plugin.Logger.LogError($"[TerrainFx] deferred: {e}"); }
        }
        Deferred.Clear();
    }

    // 大きな瓦礫: ホストは割れた塊の止まる所を先に計算して置ける物を選び (RubbleBlocks.Decide)、
    // 全員がその塊をその所へ飛ばして当たり判定を置く。客の塊の並びがホストと違っても当たり判定はホストの所に置く
    private const int PredictRanks = 8; // 止まる所を予測する塊の数 (大きい順)

    private static RubbleLanding[] Settle(Item[] byRank, List<BreakPiece> pieces, float[] walls, RubbleLanding[] given)
    {
        var sizes = new float[Math.Min(byRank.Length, PredictRanks)];
        for (int i = 0; i < sizes.Length; i++) sizes[i] = pieces[i].Size;
        return Settle(byRank, sizes, walls, given);
    }

    // sizes = 並びごとの塊の大きさ (決める時だけ使う)
    private static RubbleLanding[] Settle(Item[] byRank, float[] sizes, float[] walls, RubbleLanding[] given)
    {
        var landings = given;
        if (landings == null)
        {
            if (walls == null || byRank.Length == 0) return Array.Empty<RubbleLanding>();
            int n = Math.Min(byRank.Length, PredictRanks);
            var rest = new Vector2?[n];
            for (int i = 0; i < n; i++)
                if (byRank[i] != null) rest[i] = PredictRest(byRank[i]);
            landings = RubbleBlocks.Decide(rest, sizes, walls);
        }
        var blocks = RubbleBlocks.Place(landings);
        for (int i = 0; i < landings.Length; i++)
        {
            var l = landings[i];
            if (l.Rank >= byRank.Length || byRank[l.Rank] == null) continue;
            Steer(byRank[l.Rank], l.Position);
            byRank[l.Rank].Block = blocks[i];
        }
        return landings;
    }

    // 塊の止まる所を、同じ動き (固定の 1/60 秒刻み) で先に計算する。絵には触らない
    private static Vector2 PredictRest(Item src)
    {
        var it = new Item
        {
            Kind = Kind.Piece, Px = src.Px, Py = src.Py, Vx = src.Vx, Vy = src.Vy, Height = src.Height, VH = src.VH,
            H0 = src.H0, Walls = src.Walls, Life = 1f, HomeX = src.HomeX, HomeY = src.HomeY,
        };
        const float dt = 1f / 60f;
        for (int step = 0; step < 600; step++)
        {
            it.T += dt;
            float ox = it.Px, oy = it.Py;
            bool done = StepPiece(it, dt);
            if (it.Walls != null && Collide(it, ox, oy)) done = false;
            if (done) break;
        }
        return new Vector2(it.Px, it.Py);
    }

    // 止まる所が決まった塊: 今の高さと上向きの速さから床に着くまでの時間を出し、その時間でちょうど着く横の速さにする
    private static void Steer(Item it, Vector2 target)
    {
        it.Steer = true;
        it.Walls = null;
        it.Tx = target.x; it.Ty = target.y;
        float h = Math.Max(0f, it.Height), vh = it.VH;
        if (h < 0.05f && vh < 1.2f) vh = 1.2f; // 低い所の塊も少し跳ねて飛ぶ
        float tf = (vh + MathF.Sqrt(vh * vh + 2f * Gravity * h)) / Gravity;
        if (tf < 0.3f)
        {
            tf = 0.3f;
            vh = (0.5f * Gravity * tf * tf - h) / tf;
        }
        it.VH = vh;
        it.Vx = (target.x - it.Px) / tf;
        it.Vy = (target.y - it.Py) / tf;
    }

    // 塊の元の場所の真下の床 (3/4 視点)。壁の面 (手前の根元の線から上) は根元まで、壁の上面とその奥は
    // 壁の高さ (WallHeight) だけ下へ落ちる。根元の線 = 切った区間のうち、真下を横切る一番下の線。
    // 真下に線が無い (縦の壁) 時は壁の高さの半分。
    // そうして決めた床が、from (爆心・叩いた側) から残った壁を越えた先 (壊れていない壁の上面や向こう) になる時は、
    // その壁の手前に落とす (壊れていない壁の面の絵から切った塊が壁の中に落ち、そこから向こうへ飛んでいくのを防ぐ)
    private static Vector2 Ground(Vector2 o, List<Vector2> segs, float[] walls, Vector2 from, out float height)
    {
        float baseY = float.MaxValue;
        if (segs != null)
            for (int k = 0; k + 1 < segs.Count; k += 2)
            {
                Vector2 a = segs[k], b = segs[k + 1];
                float lo = Math.Min(a.x, b.x), hi = Math.Max(a.x, b.x);
                if (o.x < lo - 0.05f || o.x > hi + 0.05f || hi - lo < 1e-4f) continue;
                float y = a.y + (b.y - a.y) * Math.Clamp((o.x - a.x) / (b.x - a.x), 0f, 1f);
                if (y <= o.y + 0.05f && y < baseY) baseY = y;
            }
        height = baseY == float.MaxValue ? WallHeight * 0.5f : Math.Clamp(o.y - baseY, 0f, WallHeight);
        float gx = o.x, gy = o.y - height;
        if (walls != null)
        {
            float dx = gx - from.x, dy = gy - from.y;
            float t = FirstCross(from.x, from.y, dx, dy, walls, out _, out _);
            if (t <= 1f)
            {
                float len = MathF.Sqrt(dx * dx + dy * dy);
                t = Math.Max(0f, t - 0.03f / Math.Max(len, 1e-4f));
                gx = from.x + dx * t; gy = from.y + dy * t;
                height = Math.Max(0f, o.y - gy);
            }
        }
        return new Vector2(gx, gy);
    }

    // 元の場所に重なっている塊を動かし始める (遅れて動き出す間も消さない: 消すとその間だけ穴が見える)
    private static Item AddPiece(BreakPiece p, Vector2 ground, float height, float[] walls, Vector2 home)
    {
        if (!p.Tr) return null;
        Vector3 sc = p.Tr.localScale;
        var it = new Item
        {
            Kind = Kind.Piece, Tr = p.Tr, Sr = p.Sr, Px = ground.x, Py = ground.y, Height = height, H0 = height,
            Z = p.Tr.position.z, ZS = DamageMap.ZScale(p.Tr.position.z), Life = 1f, Sx = sc.x, Sy = sc.y, Sz = sc.z, Walls = walls,
        };
        it.HomeX = home.x; it.HomeY = home.y;
        it.Owner = TerrainUndo.Token;
        Items.Add(it);
        return it;
    }

    // 瓦礫の山: (X, Y) を中心に、横 Rx・縦 Ry の楕円の中ほど高く (最高 H) 積もる
    private struct Pile { public float X, Y, Rx, Ry, H; }

    private enum JunkArt { Plate, Pipe, Wire, Nut, Core, Grit, Splinter }

    // (絵, 数, 大きさ) 打撃で崩れた時 / 爆発
    private static readonly (JunkArt Art, int Count, float Size)[] CrumbleJunk =
        { (JunkArt.Plate, 3, 0.26f), (JunkArt.Pipe, 2, 0.26f), (JunkArt.Wire, 3, 0.2f), (JunkArt.Nut, 4, 0.06f), (JunkArt.Core, 4, 0.16f), (JunkArt.Grit, 14, 0.07f) };
    // 焼けて崩れた壁から出る物 (壁の材質 = 木 / 金属 / 岩)。木の壁は焦げた木っ端と炭、金属は煤けた部品、岩は砕けた石
    private static readonly (JunkArt Art, int Count, float Size)[][] BurnJunk =
    {
        new[] { (JunkArt.Splinter, 12, 0.17f), (JunkArt.Core, 3, 0.15f), (JunkArt.Grit, 14, 0.07f) },
        new[] { (JunkArt.Plate, 3, 0.26f), (JunkArt.Pipe, 1, 0.26f), (JunkArt.Wire, 2, 0.2f), (JunkArt.Nut, 3, 0.06f), (JunkArt.Grit, 14, 0.07f) },
        new[] { (JunkArt.Core, 4, 0.16f), (JunkArt.Grit, 18, 0.07f) },
    };
    private const float SmolderTime = 7f; // 焼けて崩れた瓦礫が燻る秒数
    private static readonly Color SootPuff = new(0.3f, 0.28f, 0.27f, 1f);

    // 壁の材質 (焼けた瓦礫の色): 0 = 木 (ファングル) / 1 = 金属 / 2 = 岩とコンクリート (ポーラス)
    private static int WallMat()
    {
        var ship = ShipStatus.Instance;
        if (!ship) return 1;
        return ship.Type == ShipStatus.MapType.Fungle ? 0 : ship.Type == ShipStatus.MapType.Pb ? 2 : 1;
    }

    // 焼けた塊の色: 木は芯まで炭 (黒に近い焦げ茶)・金属は煤けた灰・岩は煤で黒ずむ。1 つずつ少し明るさを散らす
    private static Color Charred(int mat, System.Random rnd)
    {
        float v = 0.85f + (float)rnd.NextDouble() * 0.3f;
        return mat switch
        {
            0 => new Color(0.2f * v, 0.14f * v, 0.1f * v, 1f),
            1 => new Color(0.42f * v, 0.39f * v, 0.37f * v, 1f),
            _ => new Color(0.36f * v, 0.33f * v, 0.31f * v, 1f),
        };
    }

    // 灰: 白っぽい灰と黒い炭のかけらが混ざる
    private static Color Ash(System.Random rnd)
    {
        float v = rnd.NextDouble() < 0.4 ? 0.62f + (float)rnd.NextDouble() * 0.15f : 0.16f + (float)rnd.NextDouble() * 0.1f;
        return new Color(v, v * 0.96f, v * 0.93f, 1f);
    }

    private static readonly (JunkArt Art, int Count, float Size)[] BlastJunk =
        { (JunkArt.Plate, 4, 0.26f), (JunkArt.Pipe, 2, 0.26f), (JunkArt.Wire, 5, 0.2f), (JunkArt.Nut, 6, 0.06f), (JunkArt.Core, 5, 0.16f), (JunkArt.Grit, 18, 0.07f) };

    private static Item Junk(JunkArt art, System.Random rnd, Vector2 at, float size, float[] walls, Pile pile)
    {
        float s = size * (0.7f + (float)rnd.NextDouble() * 0.6f);
        Sprite sp = art switch
        {
            JunkArt.Plate => DebrisArt.Plate(rnd.Next()),
            JunkArt.Pipe => DebrisArt.Pipe(rnd.Next()),
            JunkArt.Wire => DebrisArt.Wire(rnd.Next()),
            JunkArt.Nut => DebrisArt.Nut,
            JunkArt.Core => DebrisArt.Core(rnd.Next()),
            JunkArt.Splinter => DebrisArt.Splinter(rnd.Next()),
            _ => rnd.NextDouble() < 0.5 ? DebrisArt.Pebble : DebrisArt.Core(rnd.Next()),
        };
        var it = Spawn(Kind.Junk, sp, at, s, keep: true);
        it.Walls = walls;
        it.Rot = (float)rnd.NextDouble() * 360f;
        it.Tr.rotation = RotZ(it.Rot);
        it.VRot = ((float)rnd.NextDouble() - 0.5f) * (art == JunkArt.Plate ? 500f : 900f);
        if (art == JunkArt.Plate) it.VFlip = (rnd.NextDouble() < 0.5 ? -1f : 1f) * (8f + (float)rnd.NextDouble() * 8f);
        if (art == JunkArt.Pipe) it.Roll = s * 0.15f;
        SetPile(it, pile);
        if (HideJunk) it.Sr.color = Color.clear;
        return it;
    }

    private static void SetPile(Item it, Pile p)
    {
        it.PileX = p.X; it.PileY = p.Y; it.PileRx = p.Rx; it.PileRy = p.Ry; it.PileH = p.H;
    }

    // 落ちた所の山の高さ (山の上に乗って止まる)
    private static float PileHeight(Item it)
    {
        if (it.PileH <= 0f) return 0f;
        float dx = (it.Px - it.PileX) / it.PileRx, dy = (it.Py - it.PileY) / it.PileRy;
        float k = 1f - dx * dx - dy * dy;
        return k > 0f ? it.PileH * k : 0f;
    }

    // 床の土埃の染み (瓦礫の下・床のすぐ上)
    private static void Stain(Vector2 at, float width, float delay)
    {
        var it = Spawn(Kind.Fall, DebrisArt.Stain, at, width, keep: true);
        it.Z += 0.003f * it.ZS;
        it.T = -delay;
    }

    private static Item Dust(Vector2 at, System.Random rnd, float size, float life)
    {
        var it = Spawn(Kind.Puff, DebrisArt.Puff, at, size, keep: false);
        it.S0 = size * 0.4f;
        it.S1 = size * (1f + (float)rnd.NextDouble() * 0.4f);
        it.Life = life * (0.8f + (float)rnd.NextDouble() * 0.4f);
        it.VH = 0.4f + (float)rnd.NextDouble() * 0.4f;
        it.Vx = ((float)rnd.NextDouble() - 0.5f) * 0.6f;
        it.Z -= 0.005f * it.ZS; // 塊より手前
        return it;
    }

    private static Item Spawn(Kind kind, Sprite sprite, Vector2 pos, float worldSize, bool keep)
    {
        float w = Math.Max(0.0001f, sprite.bounds.size.x); // 絵の大きさは本編に聞くので 1 回だけ
        float s = worldSize / w;
        return SpawnScaled(kind, sprite, pos, s, s, keep, w);
    }

    private static Item SpawnScaled(Kind kind, Sprite sprite, Vector2 pos, float sx, float sy, bool keep = true, float spriteW = 0f)
    {
        Transform tr;
        SpriteRenderer sr;
        if (!keep && Rent(out tr, out sr))
        {
            sr.color = Color.white;
            tr.rotation = RotZ(0f);
            if (DamageMap.PropMaterial) sr.sharedMaterial = DamageMap.PropMaterial; // 作り置いた時にまだ無かった時のため
            sr.enabled = true;
        }
        else
        {
            var go = new GameObject("MrpDebris");
            tr = go.transform;
            sr = go.AddComponent<SpriteRenderer>();
            if (DamageMap.PropMaterial) sr.sharedMaterial = DamageMap.PropMaterial;
        }
        sr.sprite = sprite;
        float front = DamageMap.FrontZ(pos), zs = DamageMap.ZScale(front);
        float z = front - 0.004f * zs;
        tr.position = new Vector3(pos.x, pos.y, z);
        float sw = spriteW > 0f ? spriteW : Math.Max(0.0001f, sprite.bounds.size.x);
        tr.localScale = new Vector3(sx, sy, 1f);
        if (keep) DamageMap.Track(tr.gameObject);
        var it = new Item { Kind = kind, Tr = tr, Sr = sr, Px = pos.x, Py = pos.y, S0 = sx, S1 = sx, Sy = sy, Z = z, ZS = zs, Life = 1f, SpriteW = sw };
        it.HomeX = it.Px; it.HomeY = it.Py;
        it.Owner = TerrainUndo.Token;
        Items.Add(it);
        return it;
    }

    // 寿命の短い演出 (火花・閃光・煙) の GameObject は使い回す。爆発 1 回で 20 個以上を作って捨てており、
    // 作る (GameObject と SpriteRenderer の追加) のが爆発の処理の大きな割合だった。終わった物は描画を切って取っておく。
    // 船が替わると船の場面ごと消えるので、世代が変わったら持っている物は捨てる
    private const int PoolMax = 96;
    private static readonly Stack<(Transform Tr, SpriteRenderer Sr)> Pool = new();
    private static int _poolGen = -1;

    private static bool Rent(out Transform tr, out SpriteRenderer sr)
    {
        if (_poolGen != GameClock.TerrainGen) { Pool.Clear(); _poolGen = GameClock.TerrainGen; }
        while (Pool.Count > 0)
        {
            (tr, sr) = Pool.Pop();
            if (tr) return true;
        }
        tr = null;
        sr = null;
        return false;
    }

    private static void Release(Transform tr, SpriteRenderer sr)
    {
        if (_poolGen != GameClock.TerrainGen) { Pool.Clear(); _poolGen = GameClock.TerrainGen; }
        if (Pool.Count >= PoolMax) { UnityEngine.Object.Destroy(tr.gameObject); return; }
        sr.enabled = false;
        Pool.Push((tr, sr));
    }

    // 準備の段で使い回しの分を先に作っておく (最初の爆発で作らない)
    internal static void WarmPool(int n)
    {
        if (_poolGen != GameClock.TerrainGen) { Pool.Clear(); _poolGen = GameClock.TerrainGen; }
        while (Pool.Count < n)
        {
            var go = new GameObject("MrpDebris");
            var sr = go.AddComponent<SpriteRenderer>();
            if (DamageMap.PropMaterial) sr.sharedMaterial = DamageMap.PropMaterial;
            sr.enabled = false;
            Pool.Push((go.transform, sr));
        }
    }

    internal static void WarmFlash() => FlashSprite(); // 絵の検索は 10ms 級なので準備の段で
    private static Sprite FlashSprite()
    {
        if (_flashSearched) return _flash;
        _flashSearched = true;
        foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<Sprite>()))
        {
            var sp = o.TryCast<Sprite>();
            if (sp && sp.name == "weapons_explosion") { _flash = sp; break; }
        }
        return _flash;
    }

    // ── 更新 ───────────────────────────────────────────────────────────

    // テスト用: 動きを止める (止めている間の時間は飛ばす)
    public static bool Paused;
    // テスト用: 止まった瓦礫の数と、そのうち StrayProbe が真の所 (床でない所) に止まった数
    internal static Func<float, float, bool> StrayProbe;
    internal static int Settled, Stray;

    public static void Tick()
    {
        RunDeferred(); // 瓦礫の当たり判定を置く分を含むので、逆再生の間も回す
        // 逆再生の間は崩れる塊・破片を止める (取り消した破壊の物は TerrainUndo が消す・止めている間の時間は飛ばす)
        if (Items.Count == 0 || Paused || Roles.RewindPlayback.Active) { _lastMs = 0; return; }
        long now = Environment.TickCount64;
        float dt = _lastMs == 0 ? 0.016f : Math.Min(0.05f, (now - _lastMs) / 1000f);
        _lastMs = now;

        for (int i = Items.Count - 1; i >= 0; i--)
        {
            var it = Items[i];
            if (!it.Tr) { Items.RemoveAt(i); continue; }
            it.T += dt;
            if (it.T < 0f)
            {
                if (it.Kind != Kind.Piece && !it.Hidden) { it.Sr.enabled = false; it.Hidden = true; }
                continue;
            }
            if (it.Hidden) { it.Sr.enabled = true; it.Hidden = false; }

            float ox = it.Px, oy = it.Py;
            bool done = it.Kind switch
            {
                Kind.Fall => StepFall(it, dt),
                Kind.Fly => StepFly(it, dt),
                Kind.Puff => StepPuff(it, dt),
                Kind.Spark => StepSpark(it, dt),
                Kind.Piece => StepPiece(it, dt),
                Kind.Junk => StepJunk(it, dt),
                _ => StepFlash(it),
            };
            if (it.Walls != null && Collide(it, ox, oy)) done = false;

            it.Tr.position = V3(it.Px, it.Py + it.Height, it.Z);
            if (it.VRot != 0f) it.Tr.rotation = RotZ(it.Rot);

            if (done)
            {
                Items.RemoveAt(i);
                if (it.Kind is Kind.Puff or Kind.Spark or Kind.Flash) Release(it.Tr, it.Sr);
                else
                {
                    if (it.OnBody) continue; // 人を覆う山は描画物のまま残す (床の板へ焼くと体の奥になる)
                    // 山の上に乗った物ほど手前 (上に積もって見える)
                    if (it.Rest > 0f) { it.Z -= it.Rest * 0.02f * it.ZS; it.Tr.position = V3(it.Px, it.Py + it.Height, it.Z); }
                    if (!RubbleBlocks.KeepPiece(it.Block, it.Tr, it.Sr, it.Z, it.Kind == Kind.Piece))
                        RubbleBake.Add(it.Tr, it.Sr, it.Z, it.Kind == Kind.Piece, owner: it.Owner); // 止まった瓦礫は床の板へ焼く
                    ShadowPatch.MarkSettled(it.Px, it.Py + it.Rest); // 影の中の焼いた絵にも止まった瓦礫を描き込む
                    if (StrayProbe != null) { Settled++; if (StrayProbe(it.Px, it.Py)) Stray++; }
                }
            }
        }
    }

    private static bool StepFall(Item it, float dt)
    {
        it.VH -= Gravity * dt;
        it.Height += it.VH * dt;
        it.Rot += it.VRot * dt;
        if (it.Height > 0f) return false;
        // 床に着いたら 1 回だけ小さく跳ねて止まる
        if (it.VH < -1.2f) { it.Height = 0f; it.VH = -it.VH * 0.25f; it.VRot *= 0.4f; return false; }
        it.Height = 0f; it.VRot = 0f;
        return true;
    }

    // 割れた塊: 横へ動きながら落ち、床で小さく跳ねてから滑って止まる。落ちるにつれて床に寝る (縦が縮む)
    private static bool StepPiece(Item it, float dt)
    {
        it.Px += it.Vx * dt; it.Py += it.Vy * dt;
        it.Rot += it.VRot * dt;
        it.VH -= Gravity * dt;
        it.Height += it.VH * dt;
        float lie = it.H0 > 0.05f ? Math.Clamp(1f - it.Height / it.H0, 0f, 1f) : Math.Clamp(it.T / 0.25f, 0f, 1f);
        if (it.Height <= it.Rest) lie = 1f;
        if (lie != it.Lie && it.Tr is not null) // 予測 (PredictRest) の時は絵が無い
        {
            it.Lie = lie;
            it.Tr.localScale = V3(it.Sx * (1f - (1f - LieFlatX) * lie), it.Sy * (1f - (1f - LieFlatY) * lie), it.Sz);
        }
        if (!it.Steer) it.Rest = PileHeight(it);
        if (it.Height > it.Rest) return false;
        it.Height = it.Rest;
        if (it.Steer)
        {
            // 決まった所にぴたりと止める (当たり判定の位置と見た目を揃える)
            it.Px = it.Tx; it.Py = it.Ty;
            it.Vx = 0f; it.Vy = 0f; it.VH = 0f; it.VRot = 0f;
            return true;
        }
        if (it.VH < -1.2f) { it.VH = -it.VH * 0.2f; it.Vx *= 0.5f; it.Vy *= 0.5f; it.VRot *= 0.4f; return false; }
        it.VH = 0f;
        float f = MathF.Max(0f, 1f - 6f * dt);
        it.Vx *= f; it.Vy *= f;
        it.VRot *= f;
        if (it.Vx * it.Vx + it.Vy * it.Vy > 0.0004f) return false;
        it.VRot = 0f;
        return true;
    }

    private static bool StepFly(Item it, float dt)
    {
        it.Px += it.Vx * dt; it.Py += it.Vy * dt;
        float f = MathF.Max(0f, 1f - 3.5f * dt); // 床をこすって減速
        it.Vx *= f; it.Vy *= f;
        it.VH -= Gravity * dt;
        it.Height = MathF.Max(0f, it.Height + it.VH * dt);
        it.Rot += it.VRot * dt;
        it.VRot *= MathF.Max(0f, 1f - 3f * dt);
        if (it.Vx * it.Vx + it.Vy * it.Vy > 0.01f || it.Height > 0f) return false;
        it.VRot = 0f;
        return true;
    }

    // 船の中の瓦礫: 何度か跳ねて (跳ね返り 0.38)、床をこすって止まる。金属板は空中で裏返り、パイプは床を転がる。
    // 落ちた所に山があれば、その高さで止まる
    // 裏返りながら飛んでいた物は表か裏で寝る
    private static void LieFlip(Item it)
    {
        if (it.VFlip == 0f) return;
        it.VFlip = 0f;
        it.Flip = MathF.Round(it.Flip / MathF.PI) * MathF.PI;
        it.Tr.localScale = V3(it.S0 * MathF.Cos(it.Flip), it.Sy, 1f);
    }

    private static bool StepJunk(Item it, float dt)
    {
        it.Px += it.Vx * dt; it.Py += it.Vy * dt;
        it.VH -= Gravity * dt;
        it.Height += it.VH * dt;
        it.Rot += it.VRot * dt;
        if (!it.Steer) it.Rest = PileHeight(it);
        if (it.VFlip != 0f)
        {
            it.Flip += it.VFlip * dt;
            float cx = MathF.Cos(it.Flip);
            if (cx > -0.15f && cx < 0.15f) cx = cx < 0f ? -0.15f : 0.15f; // 真横でも線 1 本は残す
            it.Tr.localScale = V3(it.S0 * cx, it.Sy, 1f);
        }
        if (it.Height > it.Rest) return false;
        it.Height = it.Rest;
        if (it.Steer)
        {
            // 決まった所にぴたりと止める (当たり判定の位置と見た目を揃える)
            it.Px = it.Tx; it.Py = it.Ty;
            it.Vx = 0f; it.Vy = 0f; it.VH = 0f; it.VRot = 0f;
            LieFlip(it);
            return true;
        }
        if (it.VH < -0.8f && it.Bounces < 4)
        {
            it.Bounces++;
            it.VH = -it.VH * 0.38f;
            it.Vx *= 0.6f; it.Vy *= 0.6f;
            it.VRot *= -0.5f;
            it.VFlip *= 0.5f;
            return false;
        }
        it.VH = 0f;
        LieFlip(it);
        float f = MathF.Max(0f, 1f - (it.Roll > 0f ? 1.6f : 5f) * dt);
        it.Vx *= f; it.Vy *= f;
        // 転がる物は進んだ分だけ回る。他は床でこすれて回りが止まる
        it.VRot = it.Roll > 0f ? -it.Vx / it.Roll * 57.29578f : it.VRot * f;
        if (it.Vx * it.Vx + it.Vy * it.Vy > 0.0009f) return false;
        it.VRot = 0f;
        return true;
    }

    private static bool StepPuff(Item it, float dt)
    {
        float k = it.T / it.Life;
        float s = it.S0 + (it.S1 - it.S0) * (1f - (1f - k) * (1f - k));
        it.Tr.localScale = V3(s / it.SpriteW, s / it.SpriteW, 1f);
        it.Height += it.VH * dt;
        it.Px += it.Vx * dt; it.Py += it.Vy * dt;
        var c = it.Sr.color; c.a = k < 0.6f ? 1f : 1f - (k - 0.6f) / 0.4f; it.Sr.color = c;
        return k >= 1f;
    }

    private static bool StepSpark(Item it, float dt)
    {
        it.Px += it.Vx * dt; it.Py += it.Vy * dt;
        float f = MathF.Max(0f, 1f - 2f * dt);
        it.Vx *= f; it.Vy *= f;
        it.VH -= Gravity * dt;
        it.Height = MathF.Max(0f, it.Height + it.VH * dt);
        var c = it.Sr.color; c.a = 1f - it.T / it.Life; it.Sr.color = c;
        return it.T >= it.Life;
    }

    private static bool StepFlash(Item it)
    {
        float k = it.T / it.Life;
        float grow = k < 0.25f ? 0.6f + k / 0.25f * 0.5f : 1.1f + (k - 0.25f) * 0.2f;
        it.Tr.localScale = V3(it.S0 * grow, it.S0 * grow, 1f);
        var c = it.Sr.color; c.a = k < 0.5f ? 1f : 1f - (k - 0.5f) / 0.5f; it.Sr.color = c;
        return k >= 1f;
    }

    // 床の上を (ox, oy) から今の位置まで動いた間に壁の線を横切ったら、当たった所で止めて跳ね返す。
    // 壁は高さに関係なく塞ぐ (3/4 視点で壁の上を飛び越えて見えるのは不自然)。
    // 動き出した時に線の上にいる (壁の根元から落ちた塊) は、その線を横切ったとみなさない
    private static bool Collide(Item it, float ox, float oy)
    {
        float dx = it.Px - ox, dy = it.Py - oy;
        if (dx * dx + dy * dy < 1e-10f) return false;
        float bestT = FirstCross(ox, oy, dx, dy, it.Walls, out float bex, out float bey, it.HomeX, it.HomeY);
        if (bestT > 1f) return false;
        float len = MathF.Sqrt(bex * bex + bey * bey);
        float nx = -bey / len, ny = bex / len;
        if (nx * dx + ny * dy > 0f) { nx = -nx; ny = -ny; } // 来た側へ向ける
        it.Px = ox + dx * bestT + nx * 0.02f;
        it.Py = oy + dy * bestT + ny * 0.02f;
        float vn = it.Vx * nx + it.Vy * ny;
        if (vn < 0f)
        {
            float tx = it.Vx - vn * nx, ty = it.Vy - vn * ny;
            it.Vx = tx * WallSlide - vn * WallBounce * nx;
            it.Vy = ty * WallSlide - vn * WallBounce * ny;
            it.VRot *= -0.6f;
        }
        return true;
    }

    // (ox, oy) から (ox + dx, oy + dy) までの間で最初に横切る壁の線の割合 (無ければ 2) と、その線の向き。
    // 始めの点が線の上にある線 (壁の根元から落ちた塊) は横切ったとみなさない。ただし home を渡した時は、
    // 行き先が home (爆心 / 叩いた側) と同じ側の時だけ。いつでも許すと、根元の塊が壁の向こう (船体の隙間) へ抜け、
    // ゆっくり転がって壁に 0.005 未満まで寄った瓦礫も次のフレームで壁を抜ける
    private static float FirstCross(float ox, float oy, float dx, float dy, float[] w, out float bex, out float bey,
        float homeX = float.NaN, float homeY = float.NaN)
    {
        float bestT = 2f;
        bex = 0f; bey = 0f;
        for (int k = 0; k + 3 < w.Length; k += 4)
        {
            float ax = w[k], ay = w[k + 1], ex = w[k + 2] - ax, ey = w[k + 3] - ay;
            float den = dx * ey - dy * ex;
            if (den > -1e-9f && den < 1e-9f) continue;
            float wx = ax - ox, wy = ay - oy;
            float t = (wx * ey - wy * ex) / den, s = (wx * dy - wy * dx) / den;
            if (t < 0f || t > 1f || s < 0f || s > 1f || t >= bestT) continue;
            float cr = wx * ey - wy * ex; // 始めの点から線までの距離 × 線の長さ
            if (cr * cr < 0.005f * 0.005f * (ex * ex + ey * ey))
            {
                if (float.IsNaN(homeX)) continue;
                // 線のどちら側か (線の向きとの外積の符号)。行き先が home と同じ側なら線から離れるだけ
                float sEnd = (ox + dx - ax) * ey - (oy + dy - ay) * ex, sHome = (homeX - ax) * ey - (homeY - ay) * ex;
                if (sEnd * sHome >= 0f) continue;
            }
            bestT = t; bex = ex; bey = ey;
        }
        return bestT;
    }

    private static Vector3 V3(float x, float y, float z)
    {
        Vector3 v = default;
        v.x = x; v.y = y; v.z = z;
        return v;
    }

    private static Quaternion RotZ(float deg)
    {
        float h = deg * (MathF.PI / 360f);
        Quaternion q = default;
        q.z = MathF.Sin(h); q.w = MathF.Cos(h);
        return q;
    }

    private static int Hash(Vector2 p) => (int)(p.x * 73856.093f) ^ (int)(p.y * 19349.663f);

    public static void Clear() { Items.Clear(); Deferred.Clear(); }

    // 時戻しで取り消した件が出した物 (まだ動いている塊・破片・煙) を消す
    internal static void DropOwned(object owner)
    {
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            var it = Items[i];
            if (it.Owner != owner) continue;
            Items.RemoveAt(i);
            if (!it.Tr) continue;
            if (it.Kind is Kind.Puff or Kind.Spark or Kind.Flash) { Release(it.Tr, it.Sr); continue; }
            if (it.Block != null) RubbleBlocks.Undo(it.Block); // 当たり判定も (飛んでいる塊の絵は下で消す)
            if (!it.Tr) continue;
            if (it.Kind == Kind.Piece && it.Sr && it.Sr.sprite) UnityEngine.Object.Destroy(it.Sr.sprite); // 部屋の絵から切り出した絵
            it.Tr.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(it.Tr.gameObject);
        }
    }
}
