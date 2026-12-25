using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 根を張った化物の花の弾幕。攻撃のボタンを短く押した時、船が噛める所にいなければ出る (段が上がるほど種類が増える)。
//   1 散華:       冠の花びらが一斉に浮き、風の帯になって狙いへ押し寄せる。帯には花びらの来ない筋が 2 本あり、そこを縫って抜ける。
//   2 彼岸花:     船の行く手に赤い蕾がいくつか結び、蕊の向きに細い筋が先に見えてから、蕊が光の筋になって四方へ弾ける。
//   3 白菊の献花: 白菊の花が弧を描いて投げられ、落ちた所でほどけて花びらの殻が広がる。
// 花びらと筋の位置は「種類・種・始まりの値・始まってからの秒」だけの閉じた式で決まる (物理を回さない)。
// 描く値と当たりの値を同じ式から出すので、見えている物と当たりがずれない。描くのは C++ (FlightNative.Petals / Rays)。
// 傷は軽い: 遠くに居座る船を動かす役で、重い一撃は柱と噛みつきが持つ
// 花びらと筋は棟で止まる: 放った時に 1 本ずつ通り道を街の当たりで引いて止まる所を控え、式はそこより先へ進まない
// (花びらは壁に貼り付いてずり落ち、筋はそこで切れる)。棟に届いた時にその棟を少し削る (棟の陰に入れば防げるが、盾は削れていく)
internal static unsafe class Bloom
{
    internal const int Sange = 1, Higan = 2, Kiku = 3;
    internal const int MaxPetals = 640, PetalStride = 12, MaxRays = 64, RayStride = 10, RayQuads = 33;
    private const float ShipR = 22f;
    private const float Pi2 = 6.2831853f;

    // 待ちと傷 (確かめ用に flight battle set で替える)
    internal static float Wait = 5.5f;
    internal static float SangeDmg = 5f, HiganDmg = 10f, KikuDmg = 8f, KikuHeadDmg = 12f;
    private static readonly float[] WaitK = { 1f, 0.85f, 0.7f };
    private const float HitGap = 0.5f;      // 続けて当たるまでの間 (花びらの帯の中で毎フレーム傷まない)
    private const int SangeMaxHits = 3;

    // 散華
    private const int SangeN = 220;
    private const float SangeTele = 0.8f, SangeStream = 1.6f, SangeWide = 340f, SangeHigh = 190f, SangeGap = 70f, SangePast = 450f;
    private const float SangeSize = 21f;
    // 彼岸花
    private const int HiganBlooms = 5, HiganRays = 12, HiganPetals = 20;
    private const float HiganStep = 0.12f, HiganBud = 1.2f, HiganFlash = 0.3f, HiganFade = 0.25f, HiganAfter = 2.6f;
    private const float HiganLen = 380f, HiganR = 7f, HiganSpread = 260f;
    // 白菊の献花
    private const int KikuHeads = 3, KikuPetals = 56;
    private const float KikuStep = 0.4f, KikuFly = 1.4f, KikuArc = 140f, KikuShell = 300f, KikuOpen = 0.9f, KikuAfter = 3.4f, KikuHeadR = 26f;

    // 棟で止まる所 (放った時に引く・弾の枠ごと)。並び: 散華 = 花びら i / 彼岸花 = 筋 k×12+j・花びら 64+k×20+j・芯 200+3k /
    // 白菊 = 頭の止まる割合 k・殻の花びら 4+k×56+j・落ちる所 200+3k・元の落ちる所 210+3k
    private const int ClipN = 256, ClipAt = 200, ClipRaw = 210;
    private static readonly float[][] _stop = { new float[ClipN], new float[ClipN], new float[ClipN] };
    private static readonly int[][] _stopBld = { new int[ClipN], new int[ClipN], new int[ClipN] };
    // 棟を削る量: 散華の花びら 1 枚・彼岸花の筋 1 本・白菊の殻の花びら 1 枚・白菊の頭が当たった時
    internal static float SangeBldDmg = 0.4f, HiganBldDmg = 6f, KikuBldDmg = 0.4f, KikuHeadBldDmg = 20f;
    private const float StuckLife = 1.4f;   // 壁に貼り付いた花びらがずり落ちて消えるまで

    private struct Volley
    {
        public int Kind, Hits, Mask, Slot;
        public float PrevT;                      // 前のフレームの経過 (棟に届いた瞬間を拾う)
        public uint Seed;
        public double At, HitAt;
        public float Ox, Oy, Oz, Tx, Ty, Tz;     // 出どころ (化物の顔)・狙い
        public float Fx, Fy, Fz, Rx, Ry, Rz, Ux, Uy, Uz, D; // 狙いへの向き・右・上・狙いまでの距離
        public float G1, G2;                     // 散華: 花びらの来ない筋 (狙いの面での横の位置)
        public float End;
    }
    private static readonly Volley[] _v = new Volley[3];
    private static float* _petal, _ray;
    private static bool _pushed;
    private static double _ready, _castAt = -1e9;
    private static int _turn;
    internal static int Casts, Hits;        // 確認用
    internal static int Force;              // 確かめ用: 種類を選んで待ちを無視して出す

    internal static bool Usable => Spar.On && !Spar.Lesson && Arena.MonsterRooted;
    internal static bool Any => _v[0].Kind != 0 || _v[1].Kind != 0 || _v[2].Kind != 0;
    // また出せるまでの割合 (0..1)
    internal static float Cool
    {
        get
        {
            float w = Wait * WaitK[Math.Clamp(Battle.MonsterStage, 0, 2)];
            return w > 1e-3f ? (float)Math.Clamp(1.0 - (_ready - FlightWire.Mono()) / w, 0.0, 1.0) : 1f;
        }
    }
    // 出した直後は口が半分開く (花びらを吐く間 = 口の弱点が見える)
    internal static float JawFloor
    {
        get
        {
            float t = (float)(FlightWire.Mono() - _castAt);
            return t < 0f || t > 0.7f ? 0f : (t < 0.12f ? t / 0.12f * 0.5f : 0.5f);
        }
    }

    // 時戻し: 次に出せるまでの残り秒
    internal static float WaitLeft
    {
        get => (float)Math.Max(0.0, _ready - FlightWire.Mono());
        set => _ready = FlightWire.Mono() + value;
    }

    internal static string Stat()
    {
        double now = FlightWire.Mono();
        return $"bloom=[{_v[0].Kind}:{(_v[0].Kind != 0 ? now - _v[0].At : 0):0.0} {_v[1].Kind}:{(_v[1].Kind != 0 ? now - _v[1].At : 0):0.0} {_v[2].Kind}:{(_v[2].Kind != 0 ? now - _v[2].At : 0):0.0}] casts={Casts} hits={Hits} cool={Cool:0.00}";
    }

    internal static void Reset()
    {
        for (int i = 0; i < _v.Length; i++) _v[i].Kind = 0;
        _ready = 0; _castAt = -1e9; _turn = 0;
        Force = 0;
        // 3D に残ったまま止めた時も、次のフレームに C++ の側の花びらと筋を消す
        _pushed = true;
    }

    // 段で出せる種類。押すたびに新しい段の物から順に回す
    private static int StageKind(int stage)
    {
        int n = Math.Clamp(stage, 0, 2) + 1;
        int pick = n - 1 - (_turn++ % n);
        return pick switch { 0 => Sange, 1 => Higan, _ => Kiku };
    }

    // 化物の人の手元 (Monster.TickLocal から): 短押しを離した時。出したら真
    internal static bool TapCast(IntPtr world, int local)
    {
        if (!Usable || FlightWire.Mono() < _ready) return false;
        return Cast(world, local, StageKind(Battle.MonsterStage));
    }

    // 確かめ用の入口 (毎フレーム・Monster.TickLocal から)
    internal static void TickCaster(IntPtr world, int local)
    {
        int f = Force;
        if (f == 0) return;
        Force = 0;
        if (f is >= Sange and <= Kiku && Arena.MonsterRooted) Cast(world, local, f);
    }

    private static bool Cast(IntPtr world, int local, int kind)
    {
        double now = FlightWire.Mono();
        float* m = stackalloc float[10];
        FlightNative.Get(world, local, m);
        int slot = -1;
        for (int i = 0; i < _v.Length; i++) if (_v[i].Kind == 0) { slot = i; break; }
        if (slot < 0)
        {
            slot = 0;
            for (int i = 1; i < _v.Length; i++) if (_v[i].At < _v[slot].At) slot = i;
        }
        ref Volley v = ref _v[slot];
        v = default;
        v.Slot = slot;
        v.Kind = kind;
        v.At = now;
        v.HitAt = -1e9;
        v.Seed = Hash((uint)(now * 1000.0) ^ (uint)(Casts * 7919 + 17));
        float sc = Arena.DrawScale(1);
        v.Ox = m[0]; v.Oy = m[1] + 18f * sc; v.Oz = m[2];
        // 狙い = 相手の船 (いなければ化物の前)。船の速さの分だけ先へ置く
        float tx, ty, tz, vx = 0f, vy = 0f, vz = 0f;
        if (!Spar.BotState(out tx, out ty, out tz, out vx, out vy, out vz))
        {
            float qx = m[6], qy = m[7], qz = m[8], qw = m[9];
            float hx = 2f * (qx * qz + qw * qy), hz = 1f - 2f * (qx * qx + qy * qy);
            float hl = MathF.Sqrt(hx * hx + hz * hz);
            if (hl < 1e-4f) { hx = 0f; hz = 1f; hl = 1f; }
            tx = v.Ox + hx / hl * 760f; ty = v.Oy + 60f; tz = v.Oz + hz / hl * 760f;
        }
        float lead = kind == Sange ? 1.4f : (kind == Higan ? 1.5f : KikuFly);
        tx += vx * lead; ty += vy * lead; tz += vz * lead;
        float floor = FlightCity.Ground + 90f;
        if (ty < floor) ty = floor;
        v.Tx = tx; v.Ty = ty; v.Tz = tz;
        float dx = tx - v.Ox, dy = ty - v.Oy, dz = tz - v.Oz;
        float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (d < 1f) { dx = 0f; dy = 0f; dz = 1f; d = 1f; }
        v.Fx = dx / d; v.Fy = dy / d; v.Fz = dz / d;
        v.D = Math.Clamp(d, 520f, 1400f);
        // 右 = 上 × 前・上 = 前 × 右
        float rx = v.Fz, rz = -v.Fx, rl = MathF.Sqrt(rx * rx + rz * rz);
        if (rl < 1e-4f) { rx = 1f; rz = 0f; rl = 1f; }
        v.Rx = rx / rl; v.Ry = 0f; v.Rz = rz / rl;
        v.Ux = v.Fy * v.Rz - v.Fz * v.Ry; v.Uy = v.Fz * v.Rx - v.Fx * v.Rz; v.Uz = v.Fx * v.Ry - v.Fy * v.Rx;
        v.G1 = -SangeWide * (0.6f - 0.45f * U(v.Seed, 0, 90));
        v.G2 = SangeWide * (0.12f + 0.45f * U(v.Seed, 1, 90));
        v.End = kind switch
        {
            Sange => SangeTele + SangeStream + (v.D + 380f + SangePast) / 210f,
            Higan => HiganStep * (HiganBlooms - 1) + HiganBud + HiganAfter,
            _ => KikuStep * (KikuHeads - 1) + KikuFly + KikuAfter,
        };
        Clip(world, ref v);
        _ready = now + Wait * WaitK[Math.Clamp(Battle.MonsterStage, 0, 2)];
        _castAt = now;
        Casts++;
        FlightSound.Bloom(kind, 0, 1f);
        MonsterQuake.Kick(0.5f); // 花びらを吐き出す反動
        return true;
    }

    // 毎フレーム (Arena.Tick・シムの前)。花びらと筋を閉じた式から出して C++ へ渡し、練習戦では相手の船の当たりを見る
    internal static void Tick(IntPtr world)
    {
        bool lunge = Lunge.Drawing;
        if (!Any && !lunge)
        {
            if (_pushed) { FlightNative.Petals(world, null, 0); FlightNative.Rays(world, null, 0); _pushed = false; }
            return;
        }
        if (_petal == null)
        {
            _petal = (float*)NativeMemory.AllocZeroed((nuint)(MaxPetals * PetalStride * sizeof(float)));
            _ray = (float*)NativeMemory.AllocZeroed((nuint)(MaxRays * RayStride * sizeof(float)));
        }
        double now = FlightWire.Mono();
        bool foe = Spar.BotState(out float sx, out float sy, out float sz, out _, out _, out _);
        // 花びらは船を突き抜けず (船の球の外へ寄る)、カメラのすぐ前では小さくなって消える
        _shOn = foe; _shX = sx; _shY = sy; _shZ = sz;
        _camOn = Arena.CamXyz(out _camX, out _camY, out _camZ);
        int pn = 0, rn = 0;
        for (int i = 0; i < _v.Length; i++)
        {
            ref Volley v = ref _v[i];
            if (v.Kind == 0) continue;
            float t = (float)(now - v.At);
            if (t >= v.End) { v.Kind = 0; continue; }
            float dmg = v.Kind switch
            {
                Sange => FillSange(ref v, t, ref pn, ref rn, foe, sx, sy, sz),
                Higan => FillHigan(ref v, t, ref pn, ref rn, foe, sx, sy, sz),
                _ => FillKiku(ref v, t, ref pn, ref rn, foe, sx, sy, sz),
            };
            v.PrevT = t;
            if (dmg > 0f && now - v.HitAt >= HitGap)
            {
                v.HitAt = now;
                v.Hits++;
                Hits++;
                Spar.BloomHit(v.Kind, dmg * DmgK(Battle.MonsterStage));
            }
        }
        if (lunge) Lunge.Draw(ref rn);
        FlightNative.Petals(world, _petal, pn);
        FlightNative.Rays(world, _ray, rn);
        _pushed = true;
        FlightSound.PetalsNear(_petal, pn, PetalStride);
    }

    private static float DmgK(int st) => st <= 0 ? 1f : (st == 1 ? 1.2f : 1.4f);

    // ---- 棟で止まる ----
    // a から向き d へ len の線 (太さ r) が棟に当たるまでの長さ (当たらなければ float.MaxValue)・棟 (壊れない物は -1)
    private static float SegLen(IntPtr world, float ax, float ay, float az, float dx, float dy, float dz, float len, float r, out int bld)
    {
        float* a = stackalloc float[3];
        float* b = stackalloc float[3];
        a[0] = ax; a[1] = ay; a[2] = az;
        b[0] = ax + dx * len; b[1] = ay + dy * len; b[2] = az + dz * len;
        int k = -1;
        float t = FlightNative.Seg(world, a, b, r, &k);
        bld = t >= 0f ? k : -1;
        return t >= 0f ? t * len : float.MaxValue;
    }

    // 放った時に 1 回: 花びらと筋の通り道を引いて止まる所を控える
    private static void Clip(IntPtr world, ref Volley v)
    {
        float[] st = _stop[v.Slot];
        int[] sb = _stopBld[v.Slot];
        for (int i = 0; i < ClipN; i++) { st[i] = float.MaxValue; sb[i] = -1; }
        if (world == IntPtr.Zero || !FlightCity.Active) { ClipCenters(ref v, null); return; }
        if (v.Kind == Sange)
        {
            for (int i = 0; i < SangeN; i++)
            {
                SangeLane(v, i, out float sx, out float sy, out float sz, out float dx, out float dy, out float dz, out float L, out _, out _);
                st[i] = SegLen(world, sx, sy, sz, dx, dy, dz, L + SangePast, 5f, out sb[i]);
            }
            return;
        }
        ClipCenters(ref v, world);
        if (v.Kind == Higan)
        {
            for (int k = 0; k < HiganBlooms; k++)
            {
                HiganCenter(v, k, out float cx, out float cy, out float cz);
                for (int j = 0; j < HiganRays; j++)
                {
                    Fib(j, HiganRays, v.Seed, k, out float nx, out float ny, out float nz);
                    st[k * HiganRays + j] = SegLen(world, cx, cy, cz, nx, ny, nz, HiganLen, HiganR * 0.5f, out sb[k * HiganRays + j]);
                }
                for (int j = 0; j < HiganPetals; j++)
                {
                    Fib(j, HiganPetals, v.Seed ^ 0x51ed27u, k, out float nx, out float ny, out float nz);
                    st[64 + k * HiganPetals + j] = SegLen(world, cx, cy, cz, nx, ny, nz, 190f, 3f, out _) - 4f;
                }
            }
            return;
        }
        for (int k = 0; k < KikuHeads; k++)
        {
            KikuLand(v, k, out float lx, out float ly, out float lz);
            // 殻は開いた時の向きのまま広がる (開いた後は全体を回さない)
            float turn = 1.7f * KikuFly * st[k];
            float ct = MathF.Cos(turn), sn = MathF.Sin(turn);
            for (int j = 0; j < KikuPetals; j++)
            {
                Fib(j, KikuPetals, v.Seed ^ 0x2c1b3c6du, k, out float nx, out float ny, out float nz);
                float qx = nx * ct + nz * sn, qz = -nx * sn + nz * ct;
                int i = 4 + k * KikuPetals + j;
                st[i] = SegLen(world, lx, ly, lz, qx, ny, qz, KikuShell + KikuHeadR, 3f, out sb[i]) - 4f;
            }
        }
    }

    // 彼岸花の芯と白菊の落ちる所を決めて控える。芯は狙いから見て棟の中に入るなら手前へ・白菊の頭は弧の途中で棟に当たればそこで開く
    private static void ClipCenters(ref Volley v, IntPtr? world)
    {
        float[] st = _stop[v.Slot];
        int[] sb = _stopBld[v.Slot];
        bool city = world.HasValue && world.Value != IntPtr.Zero;
        if (v.Kind == Higan)
            for (int k = 0; k < HiganBlooms; k++)
            {
                HiganCenterRaw(v, k, out float x, out float y, out float z);
                if (city && k > 0)
                {
                    float dx = x - v.Tx, dy = y - v.Ty, dz = z - v.Tz, d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (d > 1f)
                    {
                        float hit = SegLen(world.Value, v.Tx, v.Ty, v.Tz, dx / d, dy / d, dz / d, d, 8f, out _);
                        if (hit < d) { float keep = Math.Max(0f, hit - 30f) / d; x = v.Tx + dx * keep; y = v.Ty + dy * keep; z = v.Tz + dz * keep; }
                    }
                }
                st[ClipAt + 3 * k] = x; st[ClipAt + 3 * k + 1] = y; st[ClipAt + 3 * k + 2] = z;
            }
        else if (v.Kind == Kiku)
            for (int k = 0; k < KikuHeads; k++)
            {
                KikuLandRaw(v, k, out float lx, out float ly, out float lz);
                st[ClipRaw + 3 * k] = lx; st[ClipRaw + 3 * k + 1] = ly; st[ClipRaw + 3 * k + 2] = lz;
                float eHit = 1f;
                if (city)
                {
                    const int Steps = 12;
                    KikuArcAt(v, lx, ly, lz, 0f, out float px, out float py, out float pz);
                    for (int s = 1; s <= Steps && eHit >= 1f; s++)
                    {
                        float e1 = s / (float)Steps;
                        KikuArcAt(v, lx, ly, lz, e1, out float qx, out float qy, out float qz);
                        float dx = qx - px, dy = qy - py, dz = qz - pz, d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                        if (d > 1e-3f)
                        {
                            float hit = SegLen(world.Value, px, py, pz, dx / d, dy / d, dz / d, d, KikuHeadR * 0.5f, out sb[k]);
                            if (hit < d) eHit = Math.Max(0.05f, (s - 1 + Math.Max(0f, hit - 6f) / d) / Steps);
                        }
                        px = qx; py = qy; pz = qz;
                    }
                }
                if (eHit >= 1f) sb[k] = -1;
                st[k] = eHit;
                KikuArcAt(v, lx, ly, lz, eHit, out float hx, out float hy, out float hz);
                st[ClipAt + 3 * k] = hx; st[ClipAt + 3 * k + 1] = hy; st[ClipAt + 3 * k + 2] = hz;
            }
    }

    // 棟 bld を削る (花びらや筋が届いた所 x y z)。戦いの間はホストへ送る
    private static void Chip(int bld, float dmg, float x, float y, float z, in Volley v)
    {
        if (bld < 0 || dmg <= 0f || !FlightCity.Active || FlightCity.Down(bld)) return;
        var hit = new Vector3(x, y, z);
        var from = new Vector3(v.Ox, v.Oy, v.Oz);
        if (Battle.Active) { FlightCity.HitCode(bld, hit, from, out byte hh, out byte hd); CitySync.Note(bld, dmg, hh, hd); }
        else FlightCity.Damage(bld, dmg, hit, from);
    }

    // ---- 散華 ----
    // 花びら i の出どころ・行き先・出る時刻・速さ
    private static void SangeLane(in Volley v, int i, out float sx, out float sy, out float sz, out float dx, out float dy, out float dz, out float L, out float tau, out float sp)
    {
        float a = (U(v.Seed, i, 1) * 2f - 1f) * SangeWide, b = (U(v.Seed, i, 2) * 2f - 1f) * SangeHigh;
        // 筋の中に来る花びらは筋の縁へ寄せる (縁が厚く、筋がはっきり空く)
        float e1 = a - v.G1, e2 = a - v.G2;
        if (MathF.Abs(e1) < SangeGap) a = v.G1 + (e1 < 0f ? -1f : 1f) * (SangeGap + 30f * U(v.Seed, i, 3));
        else if (MathF.Abs(e2) < SangeGap) a = v.G2 + (e2 < 0f ? -1f : 1f) * (SangeGap + 30f * U(v.Seed, i, 3));
        tau = SangeTele + U(v.Seed, i, 4) * SangeStream;
        sp = 210f + 50f * U(v.Seed, i, 5);
        float th = Pi2 * U(v.Seed, i, 6), rc = 250f + 80f * U(v.Seed, i, 7);
        float c = MathF.Cos(th) * rc, s = MathF.Sin(th) * rc;
        sx = v.Ox + v.Rx * c + v.Ux * s; sy = v.Oy + v.Ry * c + v.Uy * s; sz = v.Oz + v.Rz * c + v.Uz * s;
        float ex = v.Ox + v.Fx * v.D + v.Rx * a + v.Ux * b, ey = v.Oy + v.Fy * v.D + v.Ry * a + v.Uy * b, ez = v.Oz + v.Fz * v.D + v.Rz * a + v.Uz * b;
        dx = ex - sx; dy = ey - sy; dz = ez - sz;
        L = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        dx /= L; dy /= L; dz /= L;
    }

    private static float FillSange(ref Volley v, float t, ref int pn, ref int rn, bool foe, float fx, float fy, float fz)
    {
        float dmg = 0f;
        float hitR = ShipR + SangeSize * 0.75f, hitR2 = hitR * hitR;
        bool canHit = foe && v.Hits < SangeMaxHits;
        for (int i = 0; i < SangeN && pn < MaxPetals; i++)
        {
            SangeLane(v, i, out float sx, out float sy, out float sz, out float dx, out float dy, out float dz, out float L, out float tau, out float sp);
            float ph = Pi2 * U(v.Seed, i, 8), size;
            float x, y, z;
            if (t < tau)
            {
                // 冠から浮いて震える (溜め)
                float lift = Math.Min(1f, t / 0.5f), tr = 3f * MathF.Sin(t * 31f + ph);
                x = sx + v.Fx * (14f * lift) + v.Rx * tr; y = sy + v.Fy * (14f * lift) + v.Ry * tr; z = sz + v.Fz * (14f * lift) + v.Rz * tr;
                size = SangeSize * 0.75f * lift;
            }
            else
            {
                float run = sp * (t - tau);
                float stop = _stop[v.Slot][i];
                if (run >= stop)
                {
                    int sb = _stopBld[v.Slot][i];
                    // 先に棟が崩れていれば、その先へ抜ける
                    if (sb >= 0 && FlightCity.Down(sb) && v.PrevT < tau + stop / sp) { _stop[v.Slot][i] = float.MaxValue; stop = float.MaxValue; }
                    else
                    {
                        // 壁に貼り付いてずり落ちながら消える (船には当たらない)
                        float tStick = tau + stop / sp, since = t - tStick;
                        if (since >= StuckLife) continue;
                        float back = stop - 3f;
                        x = sx + dx * back; y = sy + dy * back - 16f * since * since; z = sz + dz * back;
                        if (v.PrevT < tStick) Chip(sb, SangeBldDmg, x, y, z, v);
                        PutPetalSpin(ref pn, x, y, z, v.Seed, i, ph + 0.4f * since, SangeSize * 0.8f * (1f - since / StuckLife), 1.15f, 0.55f, 0.25f, 0);
                        continue;
                    }
                }
                float left = L + SangePast - run;
                if (left <= 0f) continue;
                float w = ph + (2.4f + 1.6f * U(v.Seed, i, 9)) * (t - tau), amp = 9f * Math.Min(1f, run / 150f);
                float c = MathF.Cos(w) * amp, s = MathF.Sin(w) * amp;
                x = sx + dx * run + v.Rx * c + v.Ux * s; y = sy + dy * run + v.Ry * c + v.Uy * s; z = sz + dz * run + v.Rz * c + v.Uz * s;
                size = SangeSize * Math.Min(1f, left / 120f);
                if (canHit && dmg <= 0f)
                {
                    float ex = x - fx, ey = y - fy, ez = z - fz;
                    if (ex * ex + ey * ey + ez * ez < hitR2) dmg = SangeDmg;
                }
            }
            float spin = (U(v.Seed, i, 10) * 2f - 1f) * 3.2f;
            PutPetalSpin(ref pn, x, y, z, v.Seed, i, ph + spin * t, size, 1.15f, 0.55f, 0.5f, 0);
        }
        // 予告: 花びらの帯の通り道に、細い光の筋が冠から狙いの先へ伸びる (筋と筋の間の暗い所が抜け道)
        float env = t < 0.3f ? t / 0.3f : (t < SangeTele + 0.4f ? 1f : Math.Max(0f, 1f - (t - SangeTele - 0.4f) / 0.6f));
        if (env > 0.01f)
        {
            float c0 = (-SangeWide + v.G1 - SangeGap) * 0.5f, c1 = (v.G1 + v.G2) * 0.5f, c2 = (v.G2 + SangeGap + SangeWide) * 0.5f;
            float grow = Math.Min(1f, t / 0.6f);
            for (int k = 0; k < 6 && rn < MaxRays; k++)
            {
                float a = k % 3 == 0 ? c0 : (k % 3 == 1 ? c1 : c2), b = (k < 3 ? -0.45f : 0.45f) * SangeHigh;
                float px = v.Ox + v.Rx * a * 0.3f + v.Ux * b * 0.3f, py = v.Oy + v.Ry * a * 0.3f + v.Uy * b * 0.3f, pz = v.Oz + v.Rz * a * 0.3f + v.Uz * b * 0.3f;
                float ex = v.Ox + v.Fx * (v.D + SangePast) + v.Rx * a + v.Ux * b - px, ey = v.Oy + v.Fy * (v.D + SangePast) + v.Ry * a + v.Uy * b - py, ez = v.Oz + v.Fz * (v.D + SangePast) + v.Rz * a + v.Uz * b - pz;
                float l = MathF.Sqrt(ex * ex + ey * ey + ez * ez);
                PutRay(ref rn, px, py, pz, ex / l, ey / l, ez / l, l * grow, 6f, 0.4f * env, 1);
            }
        }
        return dmg;
    }

    // ---- 彼岸花 ----
    // 芯 k の所 (放った時に棟の外へ寄せて控えた値)
    private static void HiganCenter(in Volley v, int k, out float x, out float y, out float z)
    {
        float[] st = _stop[v.Slot];
        x = st[ClipAt + 3 * k]; y = st[ClipAt + 3 * k + 1]; z = st[ClipAt + 3 * k + 2];
    }

    private static void HiganCenterRaw(in Volley v, int k, out float x, out float y, out float z)
    {
        x = v.Tx; y = v.Ty; z = v.Tz;
        if (k > 0)
        {
            // 狙いのまわり (前後左右に広く・上下は浅く)
            float az = Pi2 * (k / 4f + 0.25f * U(v.Seed, k, 20)), r = HiganSpread * (0.75f + 0.35f * U(v.Seed, k, 21));
            x += MathF.Cos(az) * r; z += MathF.Sin(az) * r; y += (U(v.Seed, k, 22) * 2f - 1f) * 90f;
        }
        float floor = FlightCity.Ground + 70f;
        if (y < floor) y = floor;
    }

    private static float FillHigan(ref Volley v, float t, ref int pn, ref int rn, bool foe, float fx, float fy, float fz)
    {
        float dmg = 0f;
        for (int k = 0; k < HiganBlooms; k++)
        {
            float tk = t - k * HiganStep;
            if (tk < 0f) continue;
            HiganCenter(v, k, out float cx, out float cy, out float cz);
            float burst = tk - HiganBud; // 0 から先 = 弾けた後
            // 蕊: 先に暗い細い筋が伸び、弾ける時に光の筋になる
            float len, rad, bright;
            if (burst < 0f) { float e = tk / HiganBud; len = HiganLen * (0.15f + 0.85f * e * e); rad = 2.5f; bright = 0.10f + 0.10f * e; }
            else if (burst < HiganFlash) { len = HiganLen; rad = HiganR * (1f + 0.5f * (1f - burst / HiganFlash)); bright = 1f; }
            else if (burst < HiganFlash + HiganFade) { float e = (burst - HiganFlash) / HiganFade; len = HiganLen; rad = HiganR * (1f - 0.7f * e); bright = (1f - e) * (1f - e); }
            else { len = 0f; rad = 0f; bright = 0f; }
            bool hot = burst >= 0f && burst < HiganFlash;
            float hr = ShipR + HiganR + 6f;
            if (bright > 0f)
                for (int j = 0; j < HiganRays && rn < MaxRays; j++)
                {
                    Fib(j, HiganRays, v.Seed, k, out float nx, out float ny, out float nz);
                    // 棟に当たった筋はそこで切れる
                    float lj = RayToShip(cx, cy, cz, nx, ny, nz, Math.Min(len, _stop[v.Slot][k * HiganRays + j]));
                    PutRay(ref rn, cx, cy, cz, nx, ny, nz, lj, rad, bright, 0);
                    if (hot && foe && dmg <= 0f && (v.Mask & (1 << k)) == 0 && SegDist2(fx, fy, fz, cx, cy, cz, nx, ny, nz, lj) < hr * hr)
                    {
                        dmg = HiganDmg;
                        v.Mask |= 1 << k;
                    }
                }
            // 弾けた瞬間: 棟で止まった筋がその棟を削る
            if (burst >= 0f && v.PrevT - k * HiganStep - HiganBud < 0f)
                for (int j = 0; j < HiganRays; j++)
                {
                    int i = k * HiganRays + j, sb = _stopBld[v.Slot][i];
                    if (sb < 0) continue;
                    Fib(j, HiganRays, v.Seed, k, out float nx, out float ny, out float nz);
                    float c = _stop[v.Slot][i];
                    Chip(sb, HiganBldDmg, cx + nx * c, cy + ny * c, cz + nz * c, v);
                }
            // 花びら: 蕾の間は芯に細く固まり、弾けると蕊の向きへ反り返って散り、落ちながら消える
            float life = HiganAfter;
            if (burst >= life) continue;
            for (int j = 0; j < HiganPetals && pn < MaxPetals; j++)
            {
                Fib(j, HiganPetals, v.Seed ^ 0x51ed27u, k, out float nx, out float ny, out float nz);
                float dist, size, drop = 0f;
                if (burst < 0f) { float e = tk / HiganBud; dist = 5f + 9f * e; size = 13f * e; }
                else
                {
                    dist = 14f + (110f + 60f * U(v.Seed, k * 32 + j, 23)) * (1f - MathF.Exp(-2.4f * burst));
                    drop = 9f * burst * burst;
                    size = 13f * Math.Min(1f, (life - burst) / 0.5f);
                }
                dist = Math.Min(dist, Math.Max(0f, _stop[v.Slot][64 + k * HiganPetals + j]));
                float ph = Pi2 * U(v.Seed, k * 32 + j, 24);
                if (burst < 0f) PutPetalDir(ref pn, cx + nx * dist, cy + ny * dist, cz + nz * dist, nx, ny, nz, ph, size, 0.55f, 0.9f, 0.5f, 2);
                else PutPetalSpin(ref pn, cx + nx * dist, cy + ny * dist - drop, cz + nz * dist, v.Seed, k * 32 + j, ph + 2.2f * burst, size, 0.55f, 0.9f, 0.35f, 2);
            }
        }
        return dmg;
    }

    // ---- 白菊の献花 ----
    // 頭 k が開く所 (放った時に、弧の途中で棟に当たればそこへ縮めて控えた値)
    private static void KikuLand(in Volley v, int k, out float x, out float y, out float z)
    {
        float[] st = _stop[v.Slot];
        x = st[ClipAt + 3 * k]; y = st[ClipAt + 3 * k + 1]; z = st[ClipAt + 3 * k + 2];
    }

    private static void KikuLandRaw(in Volley v, int k, out float x, out float y, out float z)
    {
        float az = Pi2 * U(v.Seed, k, 30), r = k == 0 ? 0f : 150f + 90f * U(v.Seed, k, 31);
        x = v.Tx + MathF.Cos(az) * r; z = v.Tz + MathF.Sin(az) * r; y = v.Ty + (U(v.Seed, k, 32) * 2f - 1f) * 60f;
        float floor = FlightCity.Ground + 70f;
        if (y < floor) y = floor;
    }

    // 弧の上の所 (e = 飛んだ割合 0..1・出だしが速く、落ちる所へ緩む)。lx ly lz = 元の落ちる所
    private static void KikuArcAt(in Volley v, float lx, float ly, float lz, float e, out float x, out float y, out float z)
    {
        float u = 1f - (1f - e) * (1f - e), arc = KikuArc * 4f * e * (1f - e);
        x = v.Ox + (lx - v.Ox) * u; y = v.Oy + 40f + (ly - v.Oy - 40f) * u + arc; z = v.Oz + (lz - v.Oz) * u;
    }

    private static float FillKiku(ref Volley v, float t, ref int pn, ref int rn, bool foe, float fx, float fy, float fz)
    {
        float dmg = 0f;
        float[] st = _stop[v.Slot];
        int[] sb = _stopBld[v.Slot];
        for (int k = 0; k < KikuHeads; k++)
        {
            float tk = t - k * KikuStep;
            if (tk < 0f) continue;
            KikuLand(v, k, out float lx, out float ly, out float lz);
            // 弧の途中で棟に当たった頭は、そこまでの時間で開く
            float flyT = KikuFly * st[k];
            float open = tk - flyT, openPrev = v.PrevT - k * KikuStep - flyT;
            if (open >= KikuAfter) continue;
            float hx, hy, hz, shell = 0f, drop = 0f, size = 12f;
            if (open < 0f)
            {
                KikuArcAt(v, st[ClipRaw + 3 * k], st[ClipRaw + 3 * k + 1], st[ClipRaw + 3 * k + 2], tk / KikuFly, out hx, out hy, out hz);
                // 落ちる所に細い筋が立つ (予告)
                if (rn < MaxRays) PutRay(ref rn, lx, ly - 260f, lz, 0f, 1f, 0f, 520f, 4f, 0.12f + 0.16f * (tk / flyT), 1);
                if (foe && dmg <= 0f && (v.Mask & (1 << k)) == 0)
                {
                    float ex = hx - fx, ey = hy - fy, ez = hz - fz, r = KikuHeadR + ShipR;
                    if (ex * ex + ey * ey + ez * ez < r * r) { dmg = KikuHeadDmg; v.Mask |= 1 << k; }
                }
            }
            else
            {
                hx = lx; hy = ly; hz = lz;
                if (openPrev < 0f) Chip(sb[k], KikuHeadBldDmg, lx, ly, lz, v);
                shell = KikuShell * (1f - MathF.Exp(-3.2f * open));
                drop = 7f * open * open;
                size = 12f * Math.Min(1f, (KikuAfter - open) / 0.6f);
                if (foe && dmg <= 0f && open < KikuOpen && (v.Mask & (1 << k)) == 0)
                {
                    float ex = hx - fx, ey = hy - fy, ez = hz - fz, d = MathF.Sqrt(ex * ex + ey * ey + ez * ez);
                    // 開いた所との間に棟があれば殻は届かない
                    if (MathF.Abs(d - shell) < ShipR + 14f && (d < 1f || !Blocked(hx, hy, hz, ex, ey, ez, d)))
                    { dmg = KikuDmg; v.Mask |= 1 << k; }
                }
            }
            // 花は飛ぶ間ゆっくり回り、開いた時の向きのまま殻が広がる
            float turn = 1.7f * Math.Min(tk, flyT);
            float ct = MathF.Cos(turn), sn = MathF.Sin(turn);
            float shellPrev = openPrev > 0f ? KikuShell * (1f - MathF.Exp(-3.2f * openPrev)) : 0f;
            for (int j = 0; j < KikuPetals && pn < MaxPetals; j++)
            {
                Fib(j, KikuPetals, v.Seed ^ 0x2c1b3c6du, k, out float nx, out float ny, out float nz);
                float qx = nx * ct + nz * sn, qz = -nx * sn + nz * ct;
                nx = qx; nz = qz;
                float ph = Pi2 * U(v.Seed, k * 64 + j, 33);
                if (open < 0f) PutPetalDir(ref pn, hx + nx * KikuHeadR * 0.6f, hy + ny * KikuHeadR * 0.6f, hz + nz * KikuHeadR * 0.6f, nx, ny, nz, ph, size, 0.85f, 0.6f, 0.5f, 1);
                else
                {
                    float f = 0.86f + 0.14f * U(v.Seed, k * 64 + j, 34);
                    float rr = KikuHeadR * 0.6f + shell * f;
                    // 棟に届いた花びらはそこで止まり、届いた瞬間にその棟を削る
                    int i = 4 + k * KikuPetals + j;
                    float lim = Math.Max(0f, st[i]);
                    if (rr >= lim)
                    {
                        if (KikuHeadR * 0.6f + shellPrev * f < lim) Chip(sb[i], KikuBldDmg, hx + nx * lim, hy + ny * lim, hz + nz * lim, v);
                        rr = lim;
                    }
                    // 殻が開いている間は危ない物として明るく、開き切ったら光を落として漂う
                    float glow = open < KikuOpen ? 0.5f : Math.Max(0.12f, 0.5f - (open - KikuOpen) * 0.6f);
                    PutPetalSpin(ref pn, hx + nx * rr, hy + ny * rr - drop, hz + nz * rr, v.Seed, k * 64 + j, ph + 1.8f * open, size, 0.85f, 0.6f, glow, 1);
                }
            }
        }
        return dmg;
    }

    // 点 (x y z) から向き (dx dy dz)/d へ d 進む間に棟があるか
    private static bool Blocked(float x, float y, float z, float dx, float dy, float dz, float d)
    {
        IntPtr w = FlightCity.WorldPtr;
        return w != IntPtr.Zero && FlightCity.Active && SegLen(w, x, y, z, -dx / d, -dy / d, -dz / d, d, 2f, out _) < d;
    }

    // ---- 相手の船 (練習戦の自動の船) が避ける向き ----
    // p にいる船が今の弾幕から逃げるなら真と向き
    internal static bool Avoid(float px, float py, float pz, out float ax, out float ay, out float az)
    {
        ax = ay = az = 0f;
        double now = FlightWire.Mono();
        for (int i = 0; i < _v.Length; i++)
        {
            ref Volley v = ref _v[i];
            if (v.Kind == 0) continue;
            float t = (float)(now - v.At);
            if (v.Kind == Sange)
            {
                float qx = px - v.Ox, qy = py - v.Oy, qz = pz - v.Oz;
                float along = qx * v.Fx + qy * v.Fy + qz * v.Fz;
                if (along < 80f || t > SangeTele + SangeStream + (along + 80f) / 210f) continue; // 帯はもう通り過ぎた
                float k = v.D / along, a = (qx * v.Rx + qy * v.Ry + qz * v.Rz) * k;
                if (MathF.Abs(a) > SangeWide + 60f) continue;
                float g = MathF.Abs(a - v.G1) < MathF.Abs(a - v.G2) ? v.G1 : v.G2;
                float move = (g - a) / k;
                if (MathF.Abs(move) < 10f) continue;
                float s = move < 0f ? -1f : 1f;
                ax = v.Rx * s; ay = v.Ry * s; az = v.Rz * s;
                return true;
            }
            for (int k = 0; k < (v.Kind == Higan ? HiganBlooms : KikuHeads); k++)
            {
                float cx, cy, cz, reach;
                if (v.Kind == Higan)
                {
                    if (t - k * HiganStep > HiganBud + HiganFlash) continue;
                    HiganCenter(v, k, out cx, out cy, out cz);
                    reach = HiganLen + 50f;
                }
                else
                {
                    if (t - k * KikuStep > KikuFly + KikuOpen) continue;
                    KikuLand(v, k, out cx, out cy, out cz);
                    reach = KikuShell + 50f;
                }
                float dx = px - cx, dy = py - cy, dz = pz - cz, d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > reach * reach) continue;
                float d = MathF.Sqrt(d2);
                if (d < 1f) { dx = 0f; dy = 1f; dz = 0f; d = 1f; }
                ax += dx / d; ay += dy / d; az += dz / d;
            }
        }
        float l = MathF.Sqrt(ax * ax + ay * ay + az * az);
        if (l < 1e-3f) return false;
        ax /= l; ay /= l; az /= l;
        return true;
    }

    // ---- 書き込み ----
    private static bool _shOn, _camOn;
    private static float _shX, _shY, _shZ, _camX, _camY, _camZ;
    private const float PetalShipR = ShipR + 10f, PetalCamNear = 8f, PetalCamFade = 30f;

    // 花びら 1 枚の置き場を直す: 船の球に入ったら外へ押し出し、カメラに近いほど小さく (size を返す)
    private static float PetalPlace(ref float x, ref float y, ref float z, float size)
    {
        if (_shOn)
        {
            float dx = x - _shX, dy = y - _shY, dz = z - _shZ, d2 = dx * dx + dy * dy + dz * dz;
            if (d2 < PetalShipR * PetalShipR && d2 > 1e-4f)
            {
                float k = PetalShipR / MathF.Sqrt(d2);
                x = _shX + dx * k; y = _shY + dy * k; z = _shZ + dz * k;
            }
        }
        if (_camOn)
        {
            float dx = x - _camX, dy = y - _camY, dz = z - _camZ;
            float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            size *= Math.Clamp((d - PetalCamNear) / PetalCamFade, 0f, 1f);
        }
        return size;
    }

    // 光の筋 (a から向き d) が船の球に入るまでの長さ (入らなければ len)
    private static float RayToShip(float ax, float ay, float az, float dx, float dy, float dz, float len)
    {
        if (!_shOn) return len;
        float ox = _shX - ax, oy = _shY - ay, oz = _shZ - az;
        float t = ox * dx + oy * dy + oz * dz;
        if (t < 0f) return len;
        float c2 = ox * ox + oy * oy + oz * oz - t * t, r2 = ShipR * ShipR;
        if (c2 > r2) return len;
        float hit = t - MathF.Sqrt(r2 - c2);
        return hit > 0f && hit < len ? hit : len;
    }

    // 回りながら飛ぶ花びら: 番号から決まる軸のまわりに ang だけ回した向き
    private static void PutPetalSpin(ref int pn, float x, float y, float z, uint seed, int i, float ang, float size, float wide, float curl, float glow, int tint)
    {
        size = PetalPlace(ref x, ref y, ref z, size);
        if (pn >= MaxPetals || size < 0.05f) return;
        float cz = U(seed, i, 40) * 2f - 1f, a = Pi2 * U(seed, i, 41), cr = MathF.Sqrt(Math.Max(0f, 1f - cz * cz));
        float s = MathF.Sin(ang * 0.5f);
        float* o = _petal + pn++ * PetalStride;
        o[0] = x; o[1] = y; o[2] = z;
        o[3] = cr * MathF.Cos(a) * s; o[4] = cz * s; o[5] = cr * MathF.Sin(a) * s; o[6] = MathF.Cos(ang * 0.5f);
        o[7] = size; o[8] = wide; o[9] = curl; o[10] = glow; o[11] = tint;
    }

    // 向きの決まった花びら: 長い軸が n を向き、そのまわりに roll だけ回る (花の中に並ぶ花びら)
    private static void PutPetalDir(ref int pn, float x, float y, float z, float nx, float ny, float nz, float roll, float size, float wide, float curl, float glow, int tint)
    {
        size = PetalPlace(ref x, ref y, ref z, size);
        if (pn >= MaxPetals || size < 0.05f) return;
        // 板の右 = 上 × n (n が真上・真下なら x 軸)・板の表 = n × 右
        float rx = nz, ry = 0f, rz = -nx, rl = MathF.Sqrt(rx * rx + rz * rz);
        if (rl < 1e-3f) { rx = 1f; rz = 0f; rl = 1f; }
        rx /= rl; rz /= rl;
        float ux = ny * rz - nz * ry, uy = nz * rx - nx * rz, uz = nx * ry - ny * rx;
        float c = MathF.Cos(roll), s = MathF.Sin(roll);
        float ax = rx * c + ux * s, ay = ry * c + uy * s, az = rz * c + uz * s;
        float bx = ny * az - nz * ay, by = nz * ax - nx * az, bz = nx * ay - ny * ax;
        float* o = _petal + pn++ * PetalStride;
        o[0] = x; o[1] = y; o[2] = z;
        BasisQuat(ax, ay, az, bx, by, bz, nx, ny, nz, o + 3);
        o[7] = size; o[8] = wide; o[9] = curl; o[10] = glow; o[11] = tint;
    }

    internal static void PutRay(ref int rn, float x, float y, float z, float dx, float dy, float dz, float len, float r, float bright, int tint)
    {
        if (rn >= MaxRays || len < 1f || bright < 0.01f) return;
        float* o = _ray + rn++ * RayStride;
        o[0] = x; o[1] = y; o[2] = z; o[3] = dx; o[4] = dy; o[5] = dz;
        o[6] = len; o[7] = r; o[8] = bright; o[9] = tint;
    }

    // 列が (x 軸, y 軸, z 軸) の回転を四元数へ
    private static void BasisQuat(float xx, float xy, float xz, float yx, float yy, float yz, float zx, float zy, float zz, float* q)
    {
        float tr = xx + yy + zz;
        if (tr > 0f)
        {
            float s = MathF.Sqrt(tr + 1f) * 2f;
            q[3] = 0.25f * s; q[0] = (yz - zy) / s; q[1] = (zx - xz) / s; q[2] = (xy - yx) / s;
        }
        else if (xx > yy && xx > zz)
        {
            float s = MathF.Sqrt(1f + xx - yy - zz) * 2f;
            q[3] = (yz - zy) / s; q[0] = 0.25f * s; q[1] = (yx + xy) / s; q[2] = (zx + xz) / s;
        }
        else if (yy > zz)
        {
            float s = MathF.Sqrt(1f + yy - xx - zz) * 2f;
            q[3] = (zx - xz) / s; q[0] = (yx + xy) / s; q[1] = 0.25f * s; q[2] = (zy + yz) / s;
        }
        else
        {
            float s = MathF.Sqrt(1f + zz - xx - yy) * 2f;
            q[3] = (xy - yx) / s; q[0] = (zx + xz) / s; q[1] = (zy + yz) / s; q[2] = 0.25f * s;
        }
    }

    // 球の上にむらなく並ぶ n 個の向きの j 番目 (種と組ごとに全体を回す)
    private static void Fib(int j, int n, uint seed, int group, out float x, out float y, out float z)
    {
        float yy = 1f - (j + 0.5f) * 2f / n, r = MathF.Sqrt(Math.Max(0f, 1f - yy * yy));
        float a = j * 2.3999632f + Pi2 * U(seed, group, 50);
        float x0 = MathF.Cos(a) * r, z0 = MathF.Sin(a) * r;
        // 軸を少し傾ける (どの花も同じ向きに並ばない)
        float tilt = (U(seed, group, 51) - 0.5f) * 1.4f, c = MathF.Cos(tilt), s = MathF.Sin(tilt);
        x = x0; y = yy * c - z0 * s; z = yy * s + z0 * c;
    }

    // 点 p と線分 (a から向き d へ len) の距離の 2 乗
    private static float SegDist2(float px, float py, float pz, float ax, float ay, float az, float dx, float dy, float dz, float len)
    {
        float u = Math.Clamp((px - ax) * dx + (py - ay) * dy + (pz - az) * dz, 0f, len);
        float cx = ax + dx * u - px, cy = ay + dy * u - py, cz = az + dz * u - pz;
        return cx * cx + cy * cy + cz * cz;
    }

    private static uint Hash(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
        return x;
    }
    // 種・番号・用途から決まる 0..1 の値
    private static float U(uint seed, int i, int k) => (Hash(seed + (uint)i * 0x9E3779B9u + (uint)k * 0x85EBCA6Bu) >> 8) * (1f / 16777216f);
}
