using System;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 席のスケルドの傷が、2D の船内の部屋ごとにひずみとして溜まり、床のひび → 壁のひび → 壁の崩れ、と進む (ホストだけが数え、結果は地形の件として配る)。
//   弾と技 = 当たった区画に溜まり、隣の部屋へも伝わる
//   無理な飛び方 = もうひびの入った部屋に掛かる力で、傷がさらに開く (傷ついた船は丁寧に飛ばすほど長く持つ)
//   席が空いた船 = どこかの部屋が順に傷む
// 溜まった分が割れる強さを超えると、前のひびの先端から次のひびが走り、壁に届けばその壁が割れ始める。
// 部屋が丸ごと吹き飛ぶのは今までどおり Battle.BlastRoom
internal static class HullStress
{
    private const int N = 14;
    private const float Crack = 5f, MaxRelease = 30f; // 割れ始める強さ・1 回で抜ける上限
    private const float Spread = 0.22f;               // 隣の部屋へ伝わる割合
    private const float BuckleFrom = 16f;             // ここまで割れた部屋では、壁に届いたひびが壁を割る
    private const double Gap = 0.5;                   // ひびとひびの間 (地形の件は 0.2 秒に 1 通)
    private const float ManeuverFrom = 0.85f, ManeuverRate = 5.5f;

    private static readonly float[] Load = new float[N], Cracked = new float[N];
    private static double _nextAt, _lastTick;
    private static int _randomRoom;
    private static readonly (double At, float X, float Y, float Dx, float Dy, float Force)[] Walls = new (double, float, float, float, float, float)[8];
    private static int _wallN;
    internal static int Released, Buckled;
    internal static float Scale = 1f; // 確かめ用: 傷の溜まり方の倍率 (0 = 割れない)

    // 区画 (Battle.RoomOf と同じ順: 0 航行 1 武器庫 2 シールド 3 O2 4 食堂 5 管理室 6 倉庫 7 通信 8 電気室 9 医務室 10 セキュリティ 11 上エンジン 12 下エンジン 13 原子炉) の隣
    private static readonly byte[][] Near =
    {
        new byte[] { 1, 2, 3 }, new byte[] { 0, 3, 4 }, new byte[] { 0, 7, 6 }, new byte[] { 0, 1, 5 }, new byte[] { 1, 9, 5 }, new byte[] { 4, 6, 3 }, new byte[] { 5, 7, 8 },
        new byte[] { 2, 6 }, new byte[] { 6, 12, 10 }, new byte[] { 4, 11, 10 }, new byte[] { 11, 12, 13 }, new byte[] { 13, 10, 9 }, new byte[] { 13, 10, 8 }, new byte[] { 11, 12, 10 },
    };

    internal static void Reset()
    {
        Array.Clear(Load, 0, N);
        Array.Clear(Cracked, 0, N);
        _wallN = 0;
        _nextAt = 0;
        _lastTick = 0;
        _randomRoom = FxMath.Range(0, N);
        Released = Buckled = 0;
    }

    // 時戻し: 溜まったひずみ
    internal static void Save(float[] load, float[] cracked)
    {
        Array.Copy(Load, load, N);
        Array.Copy(Cracked, cracked, N);
    }

    internal static void Restore(float[] load, float[] cracked)
    {
        Array.Copy(load, Load, N);
        Array.Copy(cracked, Cracked, N);
        _wallN = 0; // これから割れるはずだった壁
        _lastTick = 0;
    }

    // 席の船が傷んだ。区画の分からない傷は、続けて同じ辺りに溜まるように部屋を選ぶ
    internal static void Hit(int sector, float dmg)
    {
        dmg *= Scale;
        if (dmg <= 0f) return;
        if (sector is < 0 or >= N)
        {
            if (FxMath.Value < 0.3f) _randomRoom = FxMath.Range(0, N);
            sector = _randomRoom;
        }
        Load[sector] += dmg;
        foreach (byte k in Near[sector]) Load[k] += dmg * Spread;
    }

    // ホスト・0.1 秒ごと (Battle から)
    internal static void HostTick(double now)
    {
        if (MeetingHud.Instance || Roles.RewindPlayback.Active) return;
        float dt = _lastTick > 0 ? (float)Math.Min(0.3, now - _lastTick) : 0f;
        _lastTick = now;
        float over = ShipMotion.Goal - ManeuverFrom;
        if (over > 0f)
            for (int i = 0; i < N; i++)
                if (Cracked[i] > 0f) Load[i] += over * ManeuverRate * Math.Min(1f, Cracked[i] / 40f) * dt * Scale;
        for (int i = _wallN - 1; i >= 0; i--)
        {
            var w = Walls[i];
            if (now < w.At) continue;
            Walls[i] = Walls[--_wallN];
            var res = TerrainApi.WorldBuckle(new Vector2(w.X - w.Dx * 0.25f, w.Y - w.Dy * 0.25f), new Vector2(w.Dx, w.Dy), w.Force);
            if (res.Ok) Buckled++;
        }
        if (now < _nextAt) return;
        int best = -1;
        float most = Crack;
        for (int i = 0; i < N; i++) if (Load[i] >= most) { most = Load[i]; best = i; }
        if (best < 0) return;
        _nextAt = now + Gap;
        Release(best, now);
    }

    private static void Release(int s, double now)
    {
        float e = Math.Min(Load[s], MaxRelease);
        Load[s] -= e;
        var room = Battle.RoomOfSector(s);
        if (!room) return;
        if (!Start(s, room, out Vector2 at, out Vector2 dir)) return;
        float k = e / MaxRelease;
        int made = StrainCracks.Made;
        var res = TerrainApi.WorldStrain(at, dir, 1.5f + 5.2f * k, 0.22f + 0.78f * k);
        if (!res.Ok || StrainCracks.Made == made) { Plugin.Logger.LogInfo($"hull stress: {res.Why}"); return; }
        Released++;
        Cracked[s] += e;
        if (!StrainCracks.EndAtWall || Cracked[s] < BuckleFrom || _wallN >= Walls.Length) return;
        // 机などの家具で止まったひびは、そこを壊さない
        if (StrainCracks.OnFurniture(StrainCracks.EndX, StrainCracks.EndY, 0.45f)) return;
        Walls[_wallN++] = (now + StrainCracks.EndDelay + 0.05, StrainCracks.EndX, StrainCracks.EndY, StrainCracks.EndDx, StrainCracks.EndDy, k > 0.8f ? 0.9f : 0.4f);
    }

    // ひびの始まり: 前からあるひびの先端から、折り返して広い方へ。無ければ部屋の壁際から中へ
    private static bool Start(int s, PlainShipRoom room, out Vector2 at, out Vector2 dir)
    {
        at = dir = default;
        int zone = (int)room.RoomId;
        if (FxMath.Value < 0.62f && StrainCracks.Tip(zone, FxMath.Value, out float tx, out float ty, out float dx, out float dy))
        {
            at = new Vector2(tx, ty);
            dir = Widest(tx, ty, MathF.Atan2(dy, dx));
            return true;
        }
        var b = room.roomArea.bounds;
        Vector3 lo = b.min, hi = b.max;
        for (int i = 0; i < 24; i++)
        {
            float x = FxMath.Range(lo.x, hi.x), y = FxMath.Range(lo.y, hi.y);
            if (SolidMap.Solid(x, y) || StrainCracks.OnFurniture(x, y) || !room.roomArea.OverlapPoint(new Vector2(x, y))) continue;
            // いちばん近い壁まで寄り、そこから中へ走る
            float a = FxMath.Range(0f, 6.28f), far = Free(x, y, a, 4f);
            float wx = x + MathF.Cos(a) * (far - 0.1f), wy = y + MathF.Sin(a) * (far - 0.1f);
            if (SolidMap.Solid(wx, wy)) continue;
            at = new Vector2(wx, wy);
            dir = Widest(wx, wy, a + MathF.PI);
            return true;
        }
        return false;
    }

    // a の向きに近い中で、壁までいちばん長く走れる向き
    private static Vector2 Widest(float x, float y, float a)
    {
        float best = -1f, pick = a;
        for (int i = 0; i < 12; i++)
        {
            float off = FxMath.Range(-1f, 1f), t = a + off * (i < 6 ? 0.9f : 2.6f), d = Free(x, y, t, 5f) * (1f - 0.25f * Math.Abs(off));
            if (d <= best) continue;
            best = d;
            pick = t;
        }
        return new Vector2(MathF.Cos(pick), MathF.Sin(pick));
    }

    private static float Free(float x, float y, float a, float max)
    {
        float c = MathF.Cos(a) * 0.1f, s = MathF.Sin(a) * 0.1f;
        int n = (int)(max / 0.1f);
        for (int i = 1; i <= n; i++) if (SolidMap.Solid(x + c * i, y + s * i) || i % 4 == 0 && StrainCracks.OnFurniture(x + c * i, y + s * i)) return i * 0.1f;
        return max;
    }

    internal static string Stat()
    {
        var sb = new System.Text.StringBuilder($"stress(rel={Released} buckle={Buckled}");
        for (int i = 0; i < N; i++) if (Load[i] > 0.5f || Cracked[i] > 0f) sb.Append($" {i}:{Load[i]:0}/{Cracked[i]:0}");
        return sb.Append(')').ToString();
    }
}
