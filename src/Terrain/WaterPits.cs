using System;
using System.IO;
using System.Runtime.InteropServices;

namespace MoreRolesPlus.Terrain;

// 足場の水と床下の穴 (スケルドの武器庫とシールド) をつなぐ。縁の内側の升から落ちた分だけ足場の水が減って穴に溜まり、
// 満ちた後は水面の高い方から低い方へ行き来する。
//   - 全員の端末が同じ刻みで同じ整数の計算をする (通信は無い)。穴の量は時戻し・指紋・水の総量に入る
//   - 縁の帯・手すりの柱と横棒の高さは Resources/Pits/<船>.pits (絵の側の PitDrops と同じ表) から
//   - 絵はここの水位を読むだけ (穴の中の流れと粒は PitDrops)
internal static partial class WaterSim
{
    private sealed class PitPlan
    {
        internal int Lips;
        internal int[] Cell;                     // 縁ごとに、水を見る升 3 つ (近い順・無ければ -1)
        internal int[] Len, Crest, Lo, Hi, Ox, Oy; // 長さ (/1024)・越え始める高さ・横棒の下と上 (水の量の物差し)・外向き (/1024)
        internal bool[] Post;
        internal int Cap, Cells;                 // 足場の高さまでの量・水面の広さ (底の升の数)
        internal int[] At;                       // 水位 1/100 ごとの量 (0〜1 単位。足場の高さは 1 単位)
        internal float Deep;
    }

    private const int PitRim = 9;                // .pits の縁ごとの値の数
    private const int PitWeir = 382;             // 縁を越える勢い: 長さ × 越えた高さの 1.5 乗に掛ける (/2^20)
    private const int PitDrown = 128;            // 穴の水面が縁からこの高さまで来たら、行き来の速さが上がり切る
    private const int PitPostLoss = 819;         // 柱の所で縁を抜ける割合 (/1024・残りは脇へ回って抜けられない)
    private const int PitSeep = 164;             // 足場が乾いた後に底の溝から引く速さ (底の升 1 万個・1 刻みあたり。1 秒に水位 0.012)
    private const int BedPerCell = 25;           // 水の升 1 つ (0.25 四方) に入る底の升 (0.05 四方) の数

    private static PitPlan[] _pits;
    private static int[] _pitVol = Array.Empty<int>();
    private static long[] _pitIn = Array.Empty<long>();  // 落ちた量の累計 (絵の粒の量に使うだけ・計算には戻らない)
    private static int[] _pitQ;                  // 升ごとに、縁へ向かう流れ x y (絵と人の流され方)
    private static int[] _pitTouched = Array.Empty<int>();
    private static int _pitTouchedN;

    private static void PitsReset() { _pits = null; _pitVol = Array.Empty<int>(); _pitIn = Array.Empty<long>(); _pitQ = null; _pitTouchedN = 0; }

    private static int Q1024(float v) => (int)MathF.Round(v * 1024f);

    private static void PitsBuild()
    {
        _pits = Array.Empty<PitPlan>();
        var ship = ShipStatus.Instance;
        if (!ship) { _pits = null; return; }
        using var st = typeof(WaterSim).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Pits.{ship.name.Replace("(Clone)", "")}.pits");
        if (st == null) return;
        using var r = new BinaryReader(st);
        if (new string(r.ReadChars(4)) != "MRPI") { Plugin.Logger.LogError("[WaterSim] pits: unknown format"); return; }
        var pits = new PitPlan[r.ReadUInt16()];
        // 升の番号は整数で決める (端末で小数の丸めが違っても同じ升になる)
        int ox = Q1024(_org.x), oy = Q1024(_org.y), cell = Q1024(_cell);
        int touched = 0;
        for (int i = 0; i < pits.Length; i++)
        {
            var p = pits[i] = new PitPlan { Deep = r.ReadSingle() };
            r.ReadSingle(); r.ReadSingle(); r.ReadSingle();
            int nx = r.ReadUInt16(), ny = r.ReadUInt16(), nz = r.ReadUInt16();
            st.Seek((long)nx * ny * nz + 12, SeekOrigin.Current);
            int w = r.ReadUInt16(), h = r.ReadUInt16();
            st.Seek((long)w * h * 4 + nz * 4, SeekOrigin.Current);
            int n = p.Lips = r.ReadUInt16();
            p.Cell = new int[n * 3]; p.Len = new int[n]; p.Crest = new int[n]; p.Lo = new int[n]; p.Hi = new int[n]; p.Ox = new int[n]; p.Oy = new int[n]; p.Post = new bool[n];
            var v = new float[PitRim];
            for (int k = 0; k < n; k++)
            {
                for (int j = 0; j < PitRim; j++) v[j] = r.ReadSingle();
                p.Len[k] = Q1024(v[4]); p.Crest[k] = Q1024(v[5]); p.Lo[k] = Q1024(v[6]); p.Hi[k] = Q1024(v[7]);
                p.Post[k] = ((int)v[8] & 1) != 0;
                p.Ox[k] = MapFlip.Flipped ? -Q1024(v[2]) : Q1024(v[2]); p.Oy[k] = Q1024(v[3]);
                for (int s = 0; s < 3; s++)
                {
                    // 縁のすぐ内側は当たり判定で升が閉じている所があるので、内へ順に見る
                    float x = v[0] - v[2] * 0.16f * (s + 1), y = v[1] - v[3] * 0.58f * 0.16f * (s + 1);
                    int cx = FloorDiv(Q1024(MapFlip.Flipped ? MapFlip.Mirror(x) : x) - ox, cell), cy = FloorDiv(Q1024(y) - oy, cell);
                    p.Cell[k * 3 + s] = cx < 1 || cy < 1 || cx >= _w - 1 || cy >= _h - 1 ? -1 : cy * _w + cx;
                }
            }
            touched += n;
            st.Seek((long)r.ReadUInt16() * 8, SeekOrigin.Current);
            int bx = r.ReadUInt16(), by = r.ReadUInt16();
            r.ReadSingle();
            // 水位ごとの量: 底の升の高さ (1/1000) から整数で
            // 段ごとに、そこで初めて沈む升の数と高さの和をためてから下から足す
            var num = new int[101]; var hsum = new long[101];
            for (int k = bx * by; k > 0; k--)
            {
                int z = r.ReadInt16();
                if (z > 8000) continue;
                p.Cells++;
                int l = z < 0 ? 0 : z / 10 + 1;
                if (l <= 100) { num[l]++; hsum[l] += z; }
            }
            p.At = new int[101];
            long cells = 0, zs = 0;
            for (int l = 0; l <= 100; l++)
            {
                cells += num[l]; zs += hsum[l];
                p.At[l] = (int)((cells * l * 10 - zs) * Full / 1000 / BedPerCell);
            }
            p.Cap = p.At[100];
        }
        _pitVol = new int[pits.Length];
        _pitIn = new long[pits.Length];
        _pitQ = new int[_w * _h * 2];
        _pitTouched = new int[touched * 2];
        _pitTouchedN = 0;
        _pits = pits;
    }

    // 越えた高さ e の 1.5 乗 (×16)
    private static long PitLift(int e) => e <= 0 ? 0 : (long)e * ISqrt((long)e << 8);

    // 水面が h の時に縁 k を抜ける量 (/1024・勢いの係数を掛ける前)。横棒の下を抜ける分と、横棒を越える分
    private static long PitOver(PitPlan p, int k, int h)
    {
        long under = PitLift(h - p.Crest[k]) - PitLift(h - p.Lo[k]);
        if (p.Post[k]) under = under * PitPostLoss >> 10;
        return p.Len[k] * (under + PitLift(h - p.Hi[k]));
    }

    // 満ちた後の、足場の床から測った穴の水面 (まだ満ちていなければ 0)
    private static int PitSurface(PitPlan p, int vol) => vol <= p.Cap ? 0 : (int)((long)(vol - p.Cap) * BedPerCell / Math.Max(1, p.Cells));

    // 1 刻みぶん、縁の升と穴の間で水を動かす (小刻みの前・メインスレッド)
    private static void StepPits(int step)
    {
        if (_pits == null) PitsBuild();
        if (_pits == null || _pits.Length == 0) return;
        for (int i = 0; i < _pitTouchedN; i++) _pitQ[_pitTouched[i]] = 0;
        _pitTouchedN = 0;
        for (int b = 0; b < _pits.Length; b++)
        {
            var p = _pits[b];
            int vol = _pitVol[b], surf = PitSurface(p, vol), cur = -1;
            long acc = 0, qx = 0, qy = 0;
            bool wet = false;
            for (int k = 0; k <= p.Lips; k++)
            {
                int c = -1;
                if (k < p.Lips)
                {
                    for (int s = 0; s < 3 && c < 0; s++) { int t = p.Cell[k * 3 + s]; if (t >= 0 && _open[t] != 0) c = t; }
                    if (c < 0) continue;
                }
                // 同じ升に面した縁はまとめて 1 回で動かす (縁ごとに切り捨てると量が足りなくなる)
                if (c != cur && cur >= 0)
                {
                    int amt = PitFlowOf(acc, step + cur), h0 = _hgt[cur], lim = Math.Abs(h0 - surf) / 4;
                    amt = Math.Clamp(amt, -Math.Min(lim, Math.Max(0, vol - p.Cap)), lim);
                    if (amt != 0)
                    {
                        _hgt[cur] = h0 - amt;
                        vol += amt;
                        if (amt > 0) _pitIn[b] += amt;
                        PitPull(cur, amt, qx, qy);
                        Wake(cur);
                        Mark(cur);
                    }
                    acc = qx = qy = 0;
                }
                cur = c;
                if (c < 0) break;
                int h = _hgt[c];
                if (h > p.Crest[k]) wet = true;
                if (h == surf) continue;
                // 高い方の水面で抜ける量を、低い方が近づくほど減らす
                int top = Math.Max(h, surf);
                long q = PitOver(p, k, top) * Math.Abs(h - surf) / top;
                // 縁が水面の下に入ると開口が広がり、すぐに水面がそろう
                q = q * (PitDrown + 6 * Math.Min(surf, PitDrown)) / PitDrown;
                acc += h > surf ? q : -q;
                qx += p.Ox[k] * (long)p.Len[k];
                qy += p.Oy[k] * (long)p.Len[k];
            }
            // 足場が乾いた後は、底の溝から少しずつ引く
            if (!wet && vol > 0)
            {
                int gone = Math.Min(vol, Math.Max(1, p.Cells * PitSeep / 10000));
                vol -= gone;
                VoidTotal += gone;
            }
            _pitVol[b] = vol;
        }
    }

    // 勢いの係数を掛けて整数の量へ。端数は刻みと升で決まる下駄を履かせて、長い間の平均を合わせる
    private static int PitFlowOf(long acc, int seed)
    {
        long v = Math.Abs(acc) * PitWeir >> 20;
        int amt = (int)Math.Min(int.MaxValue / 2, v + (seed * 619 & 1023) >> 10);
        return acc < 0 ? -amt : amt;
    }

    private static void PitPull(int k, int amt, long qx, long qy)
    {
        double l = Math.Sqrt((double)qx * qx + (double)qy * qy);
        if (l < 1.0) return;
        _pitQ[k * 2] += (int)(amt * (qx / l)); _pitQ[k * 2 + 1] += (int)(amt * (qy / l));
        if (_pitTouchedN + 2 > _pitTouched.Length) return;
        _pitTouched[_pitTouchedN++] = k * 2; _pitTouched[_pitTouchedN++] = k * 2 + 1;
    }

    // 絵の側へ: 穴の水面の高さ (底から・単位) と、落ちた量の累計 (単位の 3 乗)
    internal static float PitLevel(int b)
    {
        if (_pits == null || b >= _pits.Length) return 0f;
        var p = _pits[b];
        int v = _pitVol[b];
        if (v > p.Cap) return p.Deep + PitSurface(p, v) / (float)Full;
        int lo = 0, hi = 100;
        while (hi - lo > 1) { int m = (lo + hi) / 2; if (p.At[m] <= v) lo = m; else hi = m; }
        int span = p.At[hi] - p.At[lo];
        return Math.Max(0f, (lo + (span > 0 ? (v - p.At[lo]) / (float)span : 0f)) * 0.01f * p.Deep);
    }

    internal static double PitPoured(int b) => _pits == null || b >= _pits.Length ? 0.0 : _pitIn[b] * (double)(_cell * _cell) / Full;

    // 確認用 (自分の手元だけ): 全部の穴の水位をその高さに置く
    internal static void PitSet(float level)
    {
        EnsureIdle();
        if (!EnsureGrid()) return;
        if (_pits == null) PitsBuild();
        for (int b = 0; _pits != null && b < _pits.Length; b++)
        {
            var p = _pits[b];
            _pitVol[b] = level >= p.Deep ? p.Cap + (int)((level - p.Deep) * Full) * p.Cells / BedPerCell : p.At[Math.Clamp((int)(level / p.Deep * 100f), 0, 100)];
        }
    }

    private static long PitVolume()
    {
        long v = 0;
        foreach (int x in _pitVol) v += x;
        return v;
    }

    private static uint PitDigest()
    {
        uint acc = 0;
        for (int b = 0; b < _pitVol.Length; b++) acc += ((uint)b + 1) * 0x9E3779B1u * (uint)_pitVol[b];
        return acc;
    }

    private static void PitsSave(RewindRec s)
    {
        s.PitN = _pitVol.Length;
        Grow(ref s.Pit, s.PitN);
        Array.Copy(_pitVol, s.Pit, s.PitN);
    }

    private static void PitsLoad(RewindRec s)
    {
        for (int i = 0; i < _pitTouchedN; i++) _pitQ[_pitTouched[i]] = 0;
        _pitTouchedN = 0;
        Array.Clear(_pitVol);
        if (s != null) Array.Copy(s.Pit, _pitVol, Math.Min(s.PitN, _pitVol.Length));
    }
}
