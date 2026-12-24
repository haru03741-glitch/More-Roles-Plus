using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 別の空間 (Annex) の中の水 (小さな部屋の分。広い空間は升で流す = AnnexPool)。空間は船の水の計算の格子の外にあるので、部屋ごとに 1 つの水位で持つ。
//   - 幕の向こうとはつながっている: 各入り口の幕の外 (船の側) の水の深さに、つながった部屋の水位が追いつく (連通管)。
//     外が深ければ口から流れ込み、外が引けば口から出ていく。入る速さは口の幅と水位の差で決まる。
//   - 最初に水が入った口から前線が広がり、前線の内側だけが濡れる (部屋が小さいので、水位は部屋で 1 つ)。
//   - 船の計算の水は減らさない (船の水は全員の端末で同じ答えになる整数の計算で、そこへ外から足し引きしない)。
//   - 深さの読み口は船と同じ WaterSim.CurrentAt / DepthAt (格子の外で空間の中なら、ここの値を返す)。
//     泳ぐ・体の水面・息・溺れる (ホストだけが決める) は、そのまま空間の中でも働く。
//   - 水位は各端末が自分の手元の船の水から出す。開いた時刻の差のぶん端末で少しずれるが、外の水位へ戻っていくので広がらない。
//   - 空間が閉じる時は、液に溶けて一緒に引く。
internal static class AnnexWater
{
    private const int MaxRooms = 4;
    private const float Probe = 0.45f;       // 幕の線から外へこれだけ出た所の深さを読む
    // 口の幅 1・水位の差 1 で 1 秒に入る量の係数 (堰の式: 幅 × 差 × √差)。外が深ければ、儀式の間に足が着かなくなるまで溜まる速さ
    private const float Flow = 3f;
    private const float FrontSpeed = 1.7f;   // 前線が広がる速さ (単位/秒)
    private const float Dry = 0.01f;         // これより浅くなったら乾いた扱い
    private const float RushNear = 1.4f;     // 口からこの距離の中は、流れ込む向きへ流れる
    private const float RushMax = 1.6f;      // 口の流れの速さの上限 (単位/秒)
    private const float CloseDrain = 2.5f;   // 閉じる間に引く速さ (1/秒)
    internal const float FrontCover = 12f;
    // 空間は入ってきた水を蒸発させ続ける (単位/秒)。流れ込みとの釣り合いで、外の水位より約 0.4 低い所で止まる:
    // 外を浅く濡らしただけでは溜まらず、外を人の背ほど水浸しにした時だけ足の着かない深さまで溜まる
    internal const float Evaporate = 0.02f;    // 前線がこれだけ広がれば部屋を覆いきる (部屋の対角より長い)

    private static readonly float[] Level = new float[MaxRooms];
    private static readonly float[] Front = { -1f, -1f, -1f, -1f }; // 前線の半径 (< 0 = 乾いている・部屋の数 = MaxRooms)
    private static readonly Vector2[] Origin = new Vector2[MaxRooms];
    private static readonly float[] DoorQ = new float[Annex.MaxDoors]; // 口ごとの今の流れ (量/秒・正 = 入る)
    private static readonly float[] Drawn = new float[MaxRooms]; // 最後に絵へ知らせた時の部屋ごとの水位
    // 口の際: 外が浅く濡れているだけだと、蒸発との釣り合いで部屋の水位はほとんど上がらないので、幕の線で水がぷつりと切れる。
    // 口のすぐ内側だけ、外の深さに応じた幅で、際は外と同じ深さ・奥へ行くほど浅い水を足す (幕を越えても足元の深さが続く)
    internal const float LipReach = 6f;      // 外の深さ 1 あたりの、口から内へ濡れる距離 (単位)
    internal const float LipMax = 1.6f;      // 濡れる距離の上限 (単位・人の 2 歩ほど)
    private const float LipEase = 0.8f;      // 濡れが外の深さに追いつく速さ (1/秒・乾く時も同じ)
    private static readonly float[] Lip = new float[Annex.MaxDoors]; // 口ごとの今の濡れの距離 (単位)
    private static readonly float[] LipDrawn = new float[Annex.MaxDoors];
    internal static float LipOf(int door) => door >= 0 && door < Lip.Length ? Lip[door] : 0f;
    internal static bool AnyLip;
    internal static bool LipOff; // 確かめ用: 口の際の水を出さない

    // どこかの部屋に水がある (読み口の前の早い判定)
    internal static bool Wet;
    internal static float LevelOf(int room) => room >= 0 && room < MaxRooms && Front[room] >= 0f ? Level[room] : 0f;
    internal static float FrontOf(int room) => room >= 0 && room < MaxRooms ? Front[room] : -1f;
    internal static Vector2 OriginOf(int room) => room >= 0 && room < MaxRooms ? Origin[room] : default;
    // 変わった回数 (絵の側が描き直すかを見る)
    internal static int Version;

    internal static void Reset()
    {
        for (int i = 0; i < MaxRooms; i++) { Level[i] = 0f; Front[i] = -1f; Drawn[i] = 0f; }
        System.Array.Clear(DoorQ, 0, DoorQ.Length);
        System.Array.Clear(Lip, 0, Lip.Length);
        System.Array.Clear(LipDrawn, 0, LipDrawn.Length);
        Wet = AnyLip = false;
        Version++;
    }

    // 毎 tick (開いている間と閉じている途中・全員の端末で)
    internal static void Step(Annex.Venue v, IReadOnlyList<Annex.Door> doors, bool closing, float dt)
    {
        if (AnnexPool.On)
        {
            AnnexPool.Step(v, doors, dt);
            Wet = AnnexPool.Wet;
            return;
        }
        if (v == null || v.FloorW <= 0f || v.FloorH <= 0f) return;
        int rooms = FxMath.Min(v.Rooms.Length, MaxRooms);
        float area = v.FloorW * v.FloorH;
        bool any = false, changed = false;
        bool lips = false;
        if (closing)
        {
            for (int r = 0; r < rooms; r++) Level[r] *= FxMath.Max(0f, 1f - CloseDrain * dt);
            for (int i = 0; i < Lip.Length; i++) { Lip[i] *= FxMath.Max(0f, 1f - CloseDrain * dt); lips |= Lip[i] > 0.02f; }
        }
        else
        {
            for (int r = 0; r < rooms; r++) if (Front[r] >= 0f) Level[r] = FxMath.Max(0f, Level[r] - Evaporate * dt);
            for (int i = 0; i < doors.Count && i < DoorQ.Length; i++)
            {
                var d = doors[i];
                int r = d.Room;
                DoorQ[i] = 0f;
                if (r >= rooms) continue;
                float outside = Outside(d);
                float reach = outside > Dry && !LipOff ? FxMath.Min(outside * LipReach, LipMax) : 0f;
                Lip[i] += (reach - Lip[i]) * FxMath.Min(1f, LipEase * dt);
                if (Lip[i] < 0.02f) Lip[i] = 0f;
                lips |= Lip[i] > 0f;
                if (outside <= Dry && Level[r] <= Dry) continue;
                float diff = outside - Level[r];
                float q = Flow * d.Half * 2f * diff * System.MathF.Sqrt(FxMath.Abs(diff));
                float add = q * dt / area;
                // 外より高くは入らない・底より下へは引かない
                if (add > 0f) add = FxMath.Min(add, diff);
                Level[r] = FxMath.Max(0f, Level[r] + add);
                DoorQ[i] = q;
                if (q > 0f && Front[r] < 0f && Level[r] > Dry * 0.5f)
                {
                    var m = Annex.Mouth(v, r, d.Dir);
                    Origin[r] = Inward(m, 0.15f);
                    Front[r] = 0f;
                }
            }
        }
        for (int r = 0; r < rooms; r++)
        {
            if (Front[r] < 0f) { changed |= Drawn[r] != 0f; Drawn[r] = 0f; continue; }
            if (Level[r] < Dry * 0.5f) { Front[r] = -1f; Level[r] = 0f; changed |= Drawn[r] != 0f; Drawn[r] = 0f; continue; }
            Front[r] += FrontSpeed * dt;
            any = true;
            // 前に絵へ知らせた水位から 1/64 単位動いたか、前線がまだ部屋を覆っていなければ描き直させる
            if (FxMath.Abs(Level[r] - Drawn[r]) > 1f / 64f) { Drawn[r] = Level[r]; changed = true; }
            if (Front[r] - FrontSpeed * dt < FrontCover) changed = true;
        }
        for (int i = 0; i < Lip.Length; i++)
            if (FxMath.Abs(Lip[i] - LipDrawn[i]) > 1f / 16f || Lip[i] == 0f && LipDrawn[i] != 0f) { LipDrawn[i] = Lip[i]; changed = true; }
        AnyLip = lips;
        Wet = any || lips;
        if (changed) Version++;
    }

    // 部屋 room の濡れている口を、際の水を読む前に配列へ写す (絵は画素ごとに読むので、口の割り出しは 1 回だけ)。口の数を返す
    private static readonly float[] LmX = new float[Annex.MaxDoors], LmY = new float[Annex.MaxDoors], LmIx = new float[Annex.MaxDoors],
        LmIy = new float[Annex.MaxDoors], LmHalf = new float[Annex.MaxDoors], LmReach = new float[Annex.MaxDoors];
    internal static int PrepLips(Annex.Venue v, int room)
    {
        if (!AnyLip || v == null) return 0;
        int n = 0;
        var doors = Annex.OpenDoors;
        for (int i = 0; i < doors.Count && i < Lip.Length; i++)
        {
            if (doors[i].Room != room || Lip[i] <= 0f) continue;
            var m = Annex.Mouth(v, room, doors[i].Dir);
            Annex.Into(m.Dir, out LmIx[n], out LmIy[n]);
            LmX[n] = m.X; LmY[n] = m.Y; LmHalf[n] = m.Half; LmReach[n] = Lip[i];
            n++;
        }
        return n;
    }

    // 口の際の水の深さ (際は外と同じ・奥へ行くほど浅い。口の幅の中は内へまっすぐ、脇は丸く広がる)。n = PrepLips の返した数
    internal static float LipAt(int n, float x, float y, out float wet)
    {
        wet = 0f;
        float depth = 0f;
        for (int k = 0; k < n; k++)
        {
            float dx = x - LmX[k], dy = y - LmY[k], reach = LmReach[k];
            float b = dx * LmIx[k] + dy * LmIy[k];
            if (b < -0.05f || b > reach + LipSoft) continue;
            float a = FxMath.Abs(dx * LmIy[k] - dy * LmIx[k]) - LmHalf[k];
            if (a > reach + LipSoft) continue;
            float d = a > 0f ? System.MathF.Sqrt(a * a + b * b) : FxMath.Max(b, 0f);
            float w = FxMath.Clamp01((reach - d) / LipSoft);
            float dep = reach / LipReach * FxMath.Clamp01(1f - d / reach);
            if (w > wet) wet = w;
            if (dep > depth) depth = dep;
        }
        return depth;
    }
    internal const float LipSoft = 0.45f; // 際の水の先の縁のぼかし (単位)

    // 空間の中の点の水の深さ (単位) と流れ (単位/秒)。部屋の外・乾いた所は 0
    internal static float CurrentAt(Vector2 p, out float vx, out float vy)
    {
        vx = vy = 0f;
        var v = Annex.Current;
        if (!Wet || v == null) return 0f;
        if (AnnexPool.On) return AnnexPool.CurrentAt(p.x, p.y, out vx, out vy);
        int r = Annex.RoomAt(v, p.x, p.y);
        if (r < 0 || r >= MaxRooms) return 0f;
        float lip = LipAt(PrepLips(v, r), p.x, p.y, out _);
        float depth = 0f;
        if (Front[r] >= 0f)
        {
            float dx = p.x - Origin[r].x, dy = p.y - Origin[r].y;
            if (dx * dx + dy * dy <= Front[r] * Front[r]) depth = Level[r];
        }
        if (lip > depth) depth = lip;
        if (depth <= 0f) return 0f;
        // 口の近くは、入る (出る) 向きへ流れる
        var doors = Annex.OpenDoors;
        for (int i = 0; i < doors.Count && i < DoorQ.Length; i++)
        {
            var d = doors[i];
            if (d.Room != r || DoorQ[i] == 0f) continue;
            var m = Annex.Mouth(v, r, d.Dir);
            float mx = p.x - m.X, my = p.y - m.Y, dist = System.MathF.Sqrt(mx * mx + my * my);
            if (dist > RushNear) continue;
            float speed = FxMath.Clamp(DoorQ[i] / (d.Half * 2f * FxMath.Max(depth, 0.1f)), -RushMax, RushMax) * (1f - dist / RushNear);
            Annex.Into(d.Dir, out float ix, out float iy);
            vx += ix * speed;
            vy += iy * speed;
        }
        return depth;
    }

    // 幕の外 (船の側) の水の深さ: 口に沿って 3 点の平均
    internal static float Outside(in Annex.Door d)
    {
        Annex.Into(d.Dir, out float ix, out float iy);
        float sum = 0f;
        for (int k = -1; k <= 1; k++)
        {
            float a = k * d.Half * 0.6f;
            float x = d.X - ix * Probe + iy * a, y = d.Y - iy * Probe + ix * a;
            sum += WaterSim.CurrentAt(FxMath.V2(x, y), out _, out _);
        }
        return sum / 3f;
    }

    private static Vector2 Inward(in Annex.Door m, float by)
    {
        Annex.Into(m.Dir, out float ix, out float iy);
        return FxMath.V2(m.X + ix * by, m.Y + iy * by);
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"wet={Wet}");
        if (AnnexPool.On) return sb.Append($" pool[{AnnexPool.Describe()}]").ToString();
        for (int r = 0; r < MaxRooms; r++)
            if (Front[r] >= 0f) sb.Append($" [room{r} level={Level[r]:F2} front={Front[r]:F1} from={Origin[r].x:F1},{Origin[r].y:F1}]");
        var doors = Annex.OpenDoors;
        for (int i = 0; i < doors.Count && i < DoorQ.Length; i++)
            if (DoorQ[i] != 0f || Lip[i] != 0f) sb.Append($" door{i}:q={DoorQ[i]:F2} lip={Lip[i]:F2}");
        return sb.ToString();
    }
}
