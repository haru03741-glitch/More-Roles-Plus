#include "mrp_native.h"
#include "digest.h"
#include "capture.h"

// 縁を越えた水の行き先を探す光線 (水の計算と確認のコマンドの両方がここを引く)。
// useZ = 0 は島の段の順位で「低い床」を決める (作った時の 1 回目で崖の面を測る)。useZ = 1 は床の本当の高さ
// (島の基準の高さ + 段 × 段差) で比べ、高さが決まらない升だけ段の順位で比べる

struct FallRayArgs
{
    const uint8_t* open; const uint8_t* door; const uint8_t* prop; const uint8_t* air; const int8_t* lvl;
    const uint8_t* isl; const int32_t* islBase;
    const int32_t* q;   // 縁の升 × 4 + 向き
    int32_t* out;       // 1 つにつき 5 個: 理由・落ちる先 (−1 = 空・INT32_MIN = 落ちない)・距離・最後に見た升の x・y
    int32_t n, w, h, islN, useZ;
    int32_t fallScan[4];
    int32_t sideScan, airLip;
};

// 理由 (C# の RayWhy と同じ並び)
enum { RScan, RBorder, RDoor, RProp, RFall, RSame, RNoLevel, RAir, RWall, RSide, RAirSide };

static const int NoLevel = -128, VoidLevel = -2, StepHeight = 1024 / 4;
static const int CellZ = 1024 / 4;     // 升 1 つの長さ (高さの単位)
static const int ShortFall = 1024;     // 着いた所が落差よりこれだけ手前に見えていたら、足もとを探し直す
static const int DeepScan = 40;        // 足もとを探す下の限り (升)
static const int32_t NoTo = INT32_MIN, NoZ = INT32_MIN;
static const int Nx[4] = { 1, -1, 0, 0 }, Ny[4] = { 0, 0, 1, -1 };

static inline int32_t base_z(const FallRayArgs* a, int k)
{
    int l = a->lvl[k];
    if (l == NoLevel || l == VoidLevel) return NoZ;
    int i = a->isl[k];
    if (i == 0 || i >= a->islN || a->islBase[i] == NoZ) return NoZ;
    return a->islBase[i] + l * StepHeight;
}

// 升 c の床が縁の升 k より低いか
static inline bool lower(const FallRayArgs* a, int k, int c)
{
    if (a->useZ)
    {
        int32_t zk = base_z(a, k), zc = base_z(a, c);
        if (zk != NoZ && zc != NoZ) return zc < zk;
    }
    int lc = a->lvl[c];
    return lc != NoLevel && lc < a->lvl[k];
}

static void side_air(const FallRayArgs* a, int x, int y, int d, int k, int& to, int& dist, int& tx, int& ty, bool& seen)
{
    const int w = a->w;
    int best = INT32_MAX, wall = 0, faceBest = INT32_MAX, faceDist = 0, faceX = 0, faceY = 0;
    for (int i = 1; i <= a->sideScan; i++)
    {
        int cx = x + Nx[d] * i;
        if (cx < 1 || cx >= w - 1 || i * i >= best) break;
        int row = y * w + cx;
        if (a->open[row] == 0 && a->air[row] == 0) wall++;
        for (int j = 1; j <= a->fallScan[3] && i * i + j * j < best; j++)
        {
            int cy = y - j;
            if (cy < 1) break;
            int c = cy * w + cx;
            if (a->door[c] != 0) break;
            if (a->open[c] == 0)
            {
                if (a->air[c] == 0) continue;
                if (wall > a->airLip) break;
                if (a->lvl[c] != VoidLevel)
                {
                    if (i * i + j * j < faceBest) { faceBest = i * i + j * j; faceDist = j; faceX = cx; faceY = cy; }
                    continue;
                }
                best = i * i + j * j; to = -1; dist = j; tx = cx; ty = cy;
                break;
            }
            seen = true;
            if (lower(a, k, c)) { best = i * i + j * j; to = c; dist = j; tx = cx; ty = cy; }
            break;
        }
    }
    if (to == NoTo && faceBest != INT32_MAX) { to = -1; dist = faceDist; tx = faceX; ty = faceY; }
}

// 横を向いた崖の、下の床までの落差を床の高さで確かめて探す。画面では落差のぶん下にずれて見えるので、
// 落差より手前に見えている低い床は崖の足もとではなく、奥の別の床。それを飛ばして、落差のぶん下がった所から先で
// 最初に着く床を、縁に近い列から探す (崖のくぼみを伝ってふもとまで下りる分だけ、落差より先も見る)。見つからなければ −2・
// 先に同じ高さの床へ下りたら −1 (台地の中の出っ張った物の横で、崖ではない)
static int side_foot(const FallRayArgs* a, int x, int y, int d, int k, int32_t zk, int& tx, int& ty)
{
    const int w = a->w;
    for (int i = 1; i <= a->sideScan; i++)
    {
        int cx = x + Nx[d] * i;
        if (cx < 1 || cx >= w - 1) break;
        for (int j = 0; j <= DeepScan && y - j >= 1; j++)
        {
            int c = (y - j) * w + cx;
            if (a->door[c] != 0 || a->lvl[c] == VoidLevel) break;
            if (a->open[c] == 0) continue;
            int32_t zc = base_z(a, c);
            if (zc != NoZ && zc >= zk) return -1;
            if (zc == NoZ) break;
            if ((j + 1) * CellZ < zk - zc) continue;
            tx = cx; ty = y - j;
            return j;
        }
    }
    return -2;
}

static int target_near(const FallRayArgs* a, int k, int d, int& to, int& dist, int& tx, int& ty)
{
    const int w = a->w, h = a->h;
    int x = k % w, y = k / w;
    to = NoTo; dist = 0; tx = x; ty = y;
    int wall = 0, airDist = 0, airX = 0, airY = 0;
    bool walled = false;
    for (int i = 1; i <= a->fallScan[d]; i++)
    {
        int cx = x + Nx[d] * i, cy = y + Ny[d] * i;
        if (cx < 1 || cy < 1 || cx >= w - 1 || cy >= h - 1) return RBorder;
        int c = cy * w + cx;
        if (a->door[c] != 0) return RDoor;
        if (i == 1 && a->prop[c] != 0 && a->open[c] == 0) return RProp;
        tx = cx; ty = cy; dist = i;
        if (a->open[c] == 0)
        {
            if (airDist != 0)
            {
                if (a->lvl[c] == VoidLevel) break;
                continue;
            }
            if (a->air[c] != 0)
            {
                if (wall > a->airLip) { walled = true; wall++; continue; }
                if (a->lvl[c] == VoidLevel) { to = -1; return RAir; }
                airDist = i; airX = cx; airY = cy;
                continue;
            }
            wall++;
            continue;
        }
        if (lower(a, k, c)) { to = c; return RFall; }
        if (airDist != 0) break;
        return a->lvl[c] == NoLevel ? RNoLevel : RSame;
    }
    if (airDist != 0 && Nx[d] == 0) { to = -1; dist = airDist; tx = airX; ty = airY; return RAir; }
    if (Nx[d] == 0) return walled ? RWall : RScan;
    bool seen = false;
    side_air(a, x, y, d, k, to, dist, tx, ty, seen);
    if (airDist != 0 && to < 0) { to = -1; dist = airDist; tx = airX; ty = airY; return RAir; }
    if (to >= 0) return RSide;
    if (to == -1) return RAirSide;
    return seen ? RSame : walled ? RWall : RScan;
}

static int target(const FallRayArgs* a, int k, int d, int& to, int& dist, int& tx, int& ty)
{
    int why = target_near(a, k, d, to, dist, tx, ty);
    if (!a->useZ || Nx[d] == 0 || to < 0) return why;
    int32_t zk = base_z(a, k), zc = base_z(a, to);
    int x = k % a->w, y = k / a->w;
    if (zk == NoZ || zc == NoZ || zk - zc - (y - to / a->w) * CellZ < ShortFall) return why;
    int fx, fy, j = side_foot(a, x, y, d, k, zk, fx, fy);
    if (j == -2) return why;
    if (j == -1) { to = NoTo; return RSame; }
    to = fy * a->w + fx; dist = j; tx = fx; ty = fy;
    return RSide;
}

MRP_API void mrp_fall_ray(FallRayArgs* a)
{
    for (int i = 0; i < a->n; i++)
    {
        int key = a->q[i], to, dist, tx, ty;
        int why = target(a, key >> 2, key & 3, to, dist, tx, ty);
        int32_t* o = a->out + i * 5;
        o[0] = why; o[1] = to; o[2] = dist; o[3] = tx; o[4] = ty;
    }
}

// 指紋を取る版 (digest.h)
MRP_API void mrp_dg_fall_ray(FallRayArgs* a)
{
    Dg d(DgFallRay);
    int64_t n = (int64_t)a->w * a->h;
    d.InV(a->n); d.InV(a->w); d.InV(a->h); d.InV(a->islN); d.InV(a->useZ); d.In(a->fallScan, 16); d.InV(a->sideScan); d.InV(a->airLip);
    d.In(a->q, (int64_t)a->n * 4);
    d.In(a->open, n); d.In(a->door, n); d.In(a->prop, n); d.In(a->air, n); d.In(a->lvl, n);
    if (a->useZ) { d.In(a->isl, n); d.In(a->islBase, (int64_t)a->islN * 4); }
    Cap c(DgFallRay);
    c.RawV(*a);
    c.Blob(a->q, (int64_t)a->n * 4);
    c.Blob(a->open, n); c.Blob(a->door, n); c.Blob(a->prop, n); c.Blob(a->air, n); c.Blob(a->lvl, n);
    c.Blob(a->useZ ? a->isl : nullptr, n); c.Blob(a->useZ ? a->islBase : nullptr, (int64_t)a->islN * 4);
    c.Blob(a->out, (int64_t)a->n * 20);
    mrp_fall_ray(a);
    d.Out(a->out, (int64_t)a->n * 20);
    d.Commit();
    c.Blob(a->out, (int64_t)a->n * 20);
    c.End();
}

#if defined(MRP_REPLAY)
// 長さを確かめて入力の塊を取る (書き換えてよい写し)
static void* rp_in(Rp& r, const char* what, int64_t want)
{
    int64_t len = 0;
    const void* b = r.Blob(&len);
    if (!r.ok) return nullptr;
    if (b ? len != want : want > 0) { r.Fail("%s is %lld bytes, want %lld", what, (long long)len, (long long)want); return nullptr; }
    return (void*)b;
}
// 出力の塊と今の中身を比べる
static void rp_post(Rp& r, const char* what, const void* got, int64_t bytes)
{
    int64_t len = 0;
    const void* b = r.Blob(&len);
    if (!r.ok || bytes <= 0 || !got) return;
    if (!b || len != bytes) { r.Fail("%s post is %lld bytes, want %lld", what, (long long)len, (long long)bytes); return; }
    r.Same(what, got, b, bytes);
}

// 記録した呼び出しを食わせ直す (塊の順は上の mrp_dg_fall_ray と同じ)
void rp_fall_ray(Rp& r)
{
    FallRayArgs a;
    r.RawV(a);
    if (!r.ok) return;
    int64_t n = (int64_t)a.w * a.h;
    a.q = (const int32_t*)rp_in(r, "q", (int64_t)a.n * 4);
    a.open = (const uint8_t*)rp_in(r, "open", n); a.door = (const uint8_t*)rp_in(r, "door", n);
    a.prop = (const uint8_t*)rp_in(r, "prop", n); a.air = (const uint8_t*)rp_in(r, "air", n);
    a.lvl = (const int8_t*)rp_in(r, "lvl", n);
    a.isl = (const uint8_t*)rp_in(r, "isl", a.useZ ? n : 0);
    a.islBase = (const int32_t*)rp_in(r, "islBase", a.useZ ? (int64_t)a.islN * 4 : 0);
    a.out = (int32_t*)rp_in(r, "out", (int64_t)a.n * 20);
    if (!r.ok) return;
    mrp_fall_ray(&a);
    rp_post(r, "out", a.out, (int64_t)a.n * 20);
}
static RpReg reg_fall_ray(DgFallRay, rp_fall_ray);
#endif
