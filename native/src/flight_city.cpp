#include "mrp_native.h"
#include "flight.h"
#include <math.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <algorithm>
#include <vector>

// 3D の艦隊戦の夜の街 (飛ぶ範囲の下に広がる景色)。種から区画・ビル・格子の電波塔・高架の道路・航空障害灯を組み、
// 区画ごとの静的なメッシュの頂点と添字を作る (作るのは場面に入る時の 1 回だけ)。
// 同時に当たりの箱 (ビル・塔・高架) を区画の升の表に詰めて持ち、場面の間はシムが借りる (flt::CityCol)。
// 棟ごとに頂点の範囲を覚えておく (壊れた棟だけ書き直すため)。形は種と整数の hash だけで決まり、どの端末でも同じ並びになる。
//
// 頂点 (44 バイト) = 位置 f32x3・法線 i8x3 + 材質 i8・色 u8x4・uv f32x2・崩れ f32x4
//   材質: 0 = ビルの壁 (uv = 壁に沿った長さ・地面からの高さ)・1 = 屋上・2 = 光る鉄骨 (塔)・3 = 地面・4 = 展望台 (uv は壁と同じ)・5 = 高架の道路
//   色: r = 建物の種・g = 様式 (0 事務所 / 1 ガラスの塔 / 2 住まい / 3 消えた建物)・b = 窓の点く割合・a = ちらつきの組 (下 3 ビット) + 0x40 燃えている
//   崩れ: (崩れ始めた時刻 (0 = 立っている)・棟の中心 x・z・棟の高さ)。時刻は C# の街の時計 (_MrpCityClock)
// 灯の頂点 (同じ 44 バイト) = 位置 (灯の中心)・法線 xy = 板の角 (-1/1)・色 = 灯の色 + a = 点滅の組・uv = (大きさ (0 = 消えた), 位相)

namespace
{
struct V { float p[3]; int8_t n[4]; uint8_t c[4]; float uv[2]; float k[4]; };
static_assert(sizeof(V) == 44, "city vertex");

enum Mat { MWall = 0, MRoof = 1, MBeam = 2, MGround = 3, MDeck = 4, MRoad = 5, MProp = 6, MCut = 7 }; // MProp = 街の小物・MCut = 切る線の断面
// 壁の作り (シェーダの Facade が窓の大きさ・並び・1 階の作りを変える)。色 g = 種類 × 16 + 8
enum Fac { FOffice = 0, FCurtain, FMansion, FHouse, FShopHouse, FPunched, FBigBox, FFactory, FSchool, FHotel };
inline uint8_t FacG(int f) { return (uint8_t)(f * 16 + 8); }

// 船 (幅 44・長さ 48) が大通りを抜けられる縮尺。S = 建物と塔の大きさの倍率
const float S = 3.0f;
const float Pitch = 192.0f;     // 区画の間隔 (道の中心から中心)
const float Extent = 4800.0f;   // 街の広さ (中心からの半分)
const float InnerR = 1500.0f;   // ここより内は区画を細かく分けて密に建てる
const float TileSize = 1200.0f; // メッシュを分ける升 (見えない升は描かれない)
const int Tiles = 8;            // 升の数 (片側)
const float TowerX = 380.0f, TowerZ = 560.0f; // 電波塔の位置
const float TowerK = 2.4f;      // 電波塔の実寸からの縦の倍率 (横は 1.25 倍 = 3.0・脚の台の角 193 が足元の公園 (生成器の 68 m × 横 3 = 204) に収まる)
const float MaxH = 450.0f;      // 建物の高さの上限

inline uint32_t H(uint32_t x)
{
    x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
    return x;
}
inline uint32_t H3(int a, int b, uint32_t s) { return H((uint32_t)a * 73856093u ^ H((uint32_t)b * 19349663u ^ s)); }
inline float U(uint32_t h) { return (float)(h & 0xffffff) * (1.0f / 16777216.0f); }

// 粗い升の値をなめらかにつないだ雑音 (0..1)。高い建物の集まる地区を決める
float Noise2(float x, float z, uint32_t s)
{
    int ix = (int)floorf(x), iz = (int)floorf(z);
    float fx = x - ix, fz = z - iz;
    fx = fx * fx * (3 - 2 * fx); fz = fz * fz * (3 - 2 * fz);
    float a = U(H3(ix, iz, s)), b = U(H3(ix + 1, iz, s)), c = U(H3(ix, iz + 1, s)), d = U(H3(ix + 1, iz + 1, s));
    return (a + (b - a) * fx) * (1 - fz) + (c + (d - c) * fx) * fz;
}

struct Mesh
{
    std::vector<V> v;
    std::vector<int32_t> i;
    float mn[3] = { 1e30f, 1e30f, 1e30f }, mx[3] = { -1e30f, -1e30f, -1e30f };
    int kind = 0; // 0 = 街の形・1 = 灯の板
};

// 棟 1 つ: 区画のメッシュの中の頂点の範囲・障害灯の範囲・形の範囲
// seam = 折れる継ぎ目 (0 無し・1 動かせる (上下 2 つの箱の境目を撃たれた高さへ動かす)・2 段の境目で決まっている)。
// vUp = 上の塊の頂点の始め (v0..vUp が根元の切り株)・seamY = 継ぎ目の今の高さ・wallTop = 壁の上の端・u = 上の塊の足元 (x0 z0 x1 z1)
// sup = 上の塊の足元の中心 (u の中心) から 16 方位へ測った足跡の一番遠い所までの距離 (回った足跡でも倒れる軸が棟の縁に乗る)
struct Bld { int32_t mesh, v0, v1, l0, l1; float mn[3], mx[3]; int32_t seam = 0, vUp = 0; float seamY = 0, wallTop = 0, u[4] = { 0, 0, 0, 0 }, sup[16] = {}, vs = 1; }; // vs = 窓の縦の升の倍率 (焼いた街は階の数に合わせる)

// 足跡の点 (xz の並び・n 個) から 16 方位の支持距離を b.sup へ (中心は b.u の中心)
void FillSup(Bld& b, const float* xz, int n)
{
    float cx = (b.u[0] + b.u[2]) * 0.5f, cz = (b.u[1] + b.u[3]) * 0.5f;
    for (int d = 0; d < 16; d++)
    {
        float a = d * (6.2831853f / 16.0f), ux = cosf(a), uz = sinf(a), best = 0;
        for (int k = 0; k < n; k++) { float v = (xz[k * 2] - cx) * ux + (xz[k * 2 + 1] - cz) * uz; if (v > best) best = v; }
        b.sup[d] = best;
    }
}

struct City
{
    float ground;
    std::vector<Mesh> mesh;
    Mesh* tile[Tiles][Tiles];
    Mesh* lampMesh;
    std::vector<flt::CityBox> box;
    std::vector<Bld> bld;
    std::vector<int32_t> start, item;
    flt::CityCol col;
    // 川の水面の升 (焼いた街だけ・橋の上は 0)
    std::vector<uint8_t> wet;
    int32_t wetNx = 0, wetNz = 0;
    float wetOrg[2] = { 0, 0 }, wetCell = 8.0f, wetDip = 0;
    int32_t propN[6] = {}; // 小物の数 (街灯・街路樹・自販機・ベンチ・公園の灯と木・車)
    float propAt[6][2] = {}; // 種類ごとの最初の 1 つの位置 (確かめ用)
    int32_t towerMesh = -1;  // 電波塔の網目 (焼いた街だけ)
    int32_t cutStat[8] = {}; // 切る線で割った結果 (割った回数・断面の板・前の頂点・後の頂点・一番大きい網目・順の崩れ・割った面)
    // 壊した棟の元の姿 (棟ごとに最初に触る時に 1 回だけ控える)。mrp_flt_city_reset がこれで無傷の街へ戻す
    struct Saved { int32_t k; Bld bld; std::vector<V> v, lamp; std::vector<std::pair<int32_t, flt::CityBox>> box; };
    std::vector<Saved> saved;
    std::vector<uint8_t> touched;
};

// 棟 k を書き換える前に呼ぶ
void Touch(City& c, int32_t k)
{
    if (c.touched.size() != c.bld.size()) c.touched.assign(c.bld.size(), 0);
    if (c.touched[k]) return;
    c.touched[k] = 1;
    City::Saved s;
    s.k = k;
    s.bld = c.bld[k];
    const std::vector<V>& v = c.mesh[s.bld.mesh].v;
    s.v.assign(v.begin() + s.bld.v0, v.begin() + s.bld.v1);
    if (s.bld.l1 > s.bld.l0) s.lamp.assign(c.lampMesh->v.begin() + s.bld.l0, c.lampMesh->v.begin() + s.bld.l1);
    for (int32_t i = 0; i < (int32_t)c.box.size(); i++)
        if (c.box[i].bld == k) s.box.push_back({ i, c.box[i] });
    c.saved.push_back(std::move(s));
}

void AddBox(City& c, float x0, float z0, float x1, float z1, float y0, float y1, int bld)
{
    flt::CityBox b;
    b.mn[0] = x0 < x1 ? x0 : x1; b.mx[0] = x0 < x1 ? x1 : x0;
    b.mn[1] = y0 < y1 ? y0 : y1; b.mx[1] = y0 < y1 ? y1 : y0;
    b.mn[2] = z0 < z1 ? z0 : z1; b.mx[2] = z0 < z1 ? z1 : z0;
    b.bld = bld; b.rc = 1; b.rs = 0; b.pv[0] = b.pv[1] = 0; b.pad = 0;
    c.box.push_back(b);
}

// 向きの付いた箱 (中心 cx cz・半幅 hw (向き a の方向)・半奥行 hd)
void AddOBox(City& c, float cx, float cz, float hw, float hd, float a, float y0, float y1, int bld)
{
    flt::CityBox b;
    b.rc = cosf(a); b.rs = sinf(a); b.pv[0] = cx; b.pv[1] = cz;
    b.mn[0] = -hw; b.mx[0] = hw; b.mn[2] = -hd; b.mx[2] = hd;
    b.mn[1] = y0 < y1 ? y0 : y1; b.mx[1] = y0 < y1 ? y1 : y0;
    b.bld = bld; b.pad = 0;
    c.box.push_back(b);
}

// 箱を囲む世界の軸に沿った範囲 (xz)
void BoxWorldXZ(const flt::CityBox& b, float& x0, float& z0, float& x1, float& z1)
{
    x0 = z0 = 1e30f; x1 = z1 = -1e30f;
    for (int k = 0; k < 4; k++)
    {
        float lx = (k & 1) ? b.mx[0] : b.mn[0], lz = (k & 2) ? b.mx[2] : b.mn[2];
        float x = b.pv[0] + b.rc * lx - b.rs * lz, z = b.pv[1] + b.rs * lx + b.rc * lz;
        x0 = fminf(x0, x); x1 = fmaxf(x1, x); z0 = fminf(z0, z); z1 = fmaxf(z1, z);
    }
}

// 細い角柱 (a→b・太さ r) を包む箱。斜めの柱は 1 つの箱で包むと何も無い所まで塞ぐので、
// 2 番目に長い軸の伸びが太さと同じくらいになるまで短く分ける
void AddBeamBox(City& c, const float* a, const float* b, float r)
{
    float ex = fabsf(b[0] - a[0]), ey = fabsf(b[1] - a[1]), ez = fabsf(b[2] - a[2]);
    float mid = fmaxf(fminf(ex, ey), fminf(fmaxf(ex, ey), ez));
    int n = r > 0 ? (int)ceilf(mid / (2.0f * r)) : 1;
    n = n < 1 ? 1 : n > 16 ? 16 : n;
    for (int i = 0; i < n; i++)
    {
        float p[3], q[3];
        for (int e = 0; e < 3; e++) { p[e] = a[e] + (b[e] - a[e]) * i / n; q[e] = a[e] + (b[e] - a[e]) * (i + 1) / n; }
        AddBox(c, fminf(p[0], q[0]) - r, fminf(p[2], q[2]) - r, fmaxf(p[0], q[0]) + r, fmaxf(p[2], q[2]) + r,
               fminf(p[1], q[1]) - r, fmaxf(p[1], q[1]) + r, -1);
    }
}

void Grow(Mesh& m, const float* p)
{
    for (int k = 0; k < 3; k++) { if (p[k] < m.mn[k]) m.mn[k] = p[k]; if (p[k] > m.mx[k]) m.mx[k] = p[k]; }
}

int8_t Sn(float x) { float v = x * 127.0f; return (int8_t)(v > 127 ? 127 : (v < -127 ? -127 : (v < 0 ? v - 0.5f : v + 0.5f))); }

// wcls = 壁の種類 (0 表・1 隣の棟と接する窓の無い壁・2 妻)。シェーダが窓の並べ方を変える。材質の番号の上の位に入れる (材質 + 8 × 種類)
void Quad(Mesh& m, const float* a, const float* b, const float* c, const float* d, const float* n, int mat, const uint8_t* col,
          float u0, float v0, float u1, float v1, int wcls = 0)
{
    int base = (int)m.v.size();
    const float* ps[4] = { a, b, c, d };
    float uvs[4][2] = { { u0, v0 }, { u1, v0 }, { u1, v1 }, { u0, v1 } };
    for (int k = 0; k < 4; k++)
    {
        V vx;
        memcpy(vx.p, ps[k], 12);
        vx.n[0] = Sn(n[0]); vx.n[1] = Sn(n[1]); vx.n[2] = Sn(n[2]); vx.n[3] = (int8_t)(mat + 8 * wcls);
        memcpy(vx.c, col, 4);
        vx.uv[0] = uvs[k][0]; vx.uv[1] = uvs[k][1];
        vx.k[0] = vx.k[1] = vx.k[2] = vx.k[3] = 0;
        m.v.push_back(vx);
        Grow(m, ps[k]);
    }
    // Unity は画面で時計回りが表 = cross(b - a, c - a) が法線の向き。法線に合わせて巡りを決める
    float e1[3] = { b[0] - a[0], b[1] - a[1], b[2] - a[2] }, e2[3] = { c[0] - a[0], c[1] - a[1], c[2] - a[2] };
    float cx = e1[1] * e2[2] - e1[2] * e2[1], cy = e1[2] * e2[0] - e1[0] * e2[2], cz = e1[0] * e2[1] - e1[1] * e2[0];
    bool fwd = cx * n[0] + cy * n[1] + cz * n[2] > 0;
    int32_t t[6] = { base, base + 1, base + 2, base, base + 2, base + 3 };
    if (!fwd) { t[1] = base + 2; t[2] = base + 1; t[4] = base + 3; t[5] = base + 2; }
    m.i.insert(m.i.end(), t, t + 6);
}

// 軸に沿った箱 (底は描かない)。壁の uv = 壁に沿った長さ・地面からの高さ
// wc = 南・東・北・西の壁の種類 (Quad の wcls・省略は全部表)
void Box(Mesh& m, float x0, float z0, float x1, float z1, float y0, float y1, float ground, int wallMat, int roofMat, const uint8_t* col, bool roof = true,
         const uint8_t* wc = nullptr)
{
    static const uint8_t none[4] = { 0, 0, 0, 0 };
    if (!wc) wc = none;
    float h0 = y0 - ground, h1 = y1 - ground;
    float p[8][3] = {
        { x0, y0, z0 }, { x1, y0, z0 }, { x1, y0, z1 }, { x0, y0, z1 },
        { x0, y1, z0 }, { x1, y1, z0 }, { x1, y1, z1 }, { x0, y1, z1 } };
    float nS[3] = { 0, 0, -1 }, nE[3] = { 1, 0, 0 }, nN[3] = { 0, 0, 1 }, nW[3] = { -1, 0, 0 }, nU[3] = { 0, 1, 0 };
    float wx = x1 - x0, wz = z1 - z0;
    // 南 (z0)・東 (x1)・北 (z1)・西 (x0)。面の巡りは Quad が法線から決める
    Quad(m, p[1], p[0], p[4], p[5], nS, wallMat, col, 0, h0, wx, h1, wc[0]);
    Quad(m, p[2], p[1], p[5], p[6], nE, wallMat, col, 0, h0, wz, h1, wc[1]);
    Quad(m, p[3], p[2], p[6], p[7], nN, wallMat, col, 0, h0, wx, h1, wc[2]);
    Quad(m, p[0], p[3], p[7], p[4], nW, wallMat, col, 0, h0, wz, h1, wc[3]);
    if (roof) Quad(m, p[7], p[6], p[5], p[4], nU, roofMat, col, x0, z0, x1, z1);
}

// 箱の底の面 (下向き)。高い棟の上の塊の底: 立っている間は箱の中に隠れ、折れて倒れると断面になる
void Bottom(Mesh& m, float x0, float z0, float x1, float z1, float y, int mat, const uint8_t* col)
{
    float a[3] = { x0, y, z0 }, b[3] = { x1, y, z0 }, cc[3] = { x1, y, z1 }, d[3] = { x0, y, z1 }, n[3] = { 0, -1, 0 };
    Quad(m, a, b, cc, d, n, mat, col, x0, z0, x1, z1);
}

// 2 点を結ぶ細い角柱 (塔の鉄骨)。4 面だけ (端は塞がない)
void Beam(Mesh& m, const float* a, const float* b, float r, const uint8_t* col)
{
    float d[3] = { b[0] - a[0], b[1] - a[1], b[2] - a[2] };
    float L = sqrtf(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
    if (L < 1e-4f) return;
    for (int k = 0; k < 3; k++) d[k] /= L;
    float up[3] = { 0, 1, 0 };
    if (fabsf(d[1]) > 0.9f) { up[0] = 1; up[1] = 0; }
    float s[3] = { d[1] * up[2] - d[2] * up[1], d[2] * up[0] - d[0] * up[2], d[0] * up[1] - d[1] * up[0] };
    float sl = sqrtf(s[0] * s[0] + s[1] * s[1] + s[2] * s[2]);
    for (int k = 0; k < 3; k++) s[k] /= sl;
    float t[3] = { d[1] * s[2] - d[2] * s[1], d[2] * s[0] - d[0] * s[2], d[0] * s[1] - d[1] * s[0] };
    float dirs[4][3];
    for (int k = 0; k < 3; k++) { dirs[0][k] = s[k]; dirs[1][k] = t[k]; dirs[2][k] = -s[k]; dirs[3][k] = -t[k]; }
    for (int f = 0; f < 4; f++)
    {
        const float* e0 = dirs[f];
        const float* e1 = dirs[(f + 1) & 3];
        float n[3] = { e0[0] + e1[0], e0[1] + e1[1], e0[2] + e1[2] };
        float nl = sqrtf(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
        for (int k = 0; k < 3; k++) n[k] /= nl;
        float p0[3], p1[3], p2[3], p3[3];
        for (int k = 0; k < 3; k++)
        {
            p0[k] = a[k] + e0[k] * r; p1[k] = a[k] + e1[k] * r;
            p2[k] = b[k] + e1[k] * r; p3[k] = b[k] + e0[k] * r;
        }
        int v0 = (int)m.v.size();
        Quad(m, p1, p0, p3, p2, n, MBeam, col, 0, 0, 1, L);
        // 軸から頂点へのずれ (k.y = x・k.z = z・k.w = 64 + y)。遠くで画素より細くなった鉄骨をシェーダが画素の幅まで太らせる。
        // k.x = 0 は崩れない印・k.w は 32 より上に置く (負の k.w は崩れの式が折れる棟/割れた棟の印として読む)
        const float* off[4] = { e1, e0, e0, e1 };
        for (int q = 0; q < 4; q++)
        {
            V& vx = m.v[v0 + q];
            vx.k[1] = off[q][0] * r; vx.k[2] = off[q][2] * r; vx.k[3] = 64.0f + off[q][1] * r;
        }
    }
}

// 灯 1 つ = カメラへ向ける板 (シェーダが角を広げる)。cls = 点滅の組 (0 点きっぱなし・1 高い建物の同期した点滅・2 ゆっくり明滅)
void Lamp(Mesh& m, float x, float y, float z, float size, uint8_t r, uint8_t g, uint8_t b, int cls, float phase)
{
    int base = (int)m.v.size();
    static const int8_t cx[4] = { -127, 127, 127, -127 }, cy[4] = { -127, -127, 127, 127 };
    for (int k = 0; k < 4; k++)
    {
        V vx;
        vx.p[0] = x; vx.p[1] = y; vx.p[2] = z;
        vx.n[0] = cx[k]; vx.n[1] = cy[k]; vx.n[2] = 0; vx.n[3] = 0;
        vx.c[0] = r; vx.c[1] = g; vx.c[2] = b; vx.c[3] = (uint8_t)cls;
        vx.uv[0] = size; vx.uv[1] = phase;
        vx.k[0] = vx.k[1] = vx.k[2] = vx.k[3] = 0;
        m.v.push_back(vx);
    }
    float p[3] = { x, y, z };
    float lo[3] = { x - size, y - size, z - size }, hi[3] = { x + size, y + size, z + size };
    Grow(m, lo); Grow(m, hi); (void)p;
    int32_t t[6] = { base, base + 3, base + 2, base, base + 2, base + 1 };
    m.i.insert(m.i.end(), t, t + 6);
}

Mesh& TileOf(City& c, float x, float z)
{
    int i = (int)floorf((x + Extent) / TileSize), j = (int)floorf((z + Extent) / TileSize);
    i = i < 0 ? 0 : (i >= Tiles ? Tiles - 1 : i);
    j = j < 0 ? 0 : (j >= Tiles ? Tiles - 1 : j);
    return *c.tile[i][j];
}

// 区画の道の幅: 4 本ごとに広い通り
float RoadW(int line) { return (line % 4 == 0) ? 96.0f : 30.0f; }

void Building(City& c, uint32_t seed, float x0, float z0, float x1, float z1, float cx, float cz, uint32_t h)
{
    float G = c.ground;
    float r = sqrtf(cx * cx + cz * cz);
    // 高い建物の集まる地区 (雑音) と、中心から離れるほど低く疎らに
    float district = Noise2(cx / 1400.0f, cz / 1400.0f, seed ^ 0x51ed);
    float tallP = district > 0.62f ? (district - 0.62f) * 2.6f : 0.0f;
    // 飛ぶ場の真ん中は高層の谷 (どの種でも低く飛べば高い建物の間を抜けられる)
    if (r < 1300) tallP += 0.45f * (1.0f - r / 1300.0f);
    float fall = r < 2400 ? 1.0f : 1.0f - (r - 2400) / 3600.0f;
    if (fall < 0.25f) fall = 0.25f;
    float u = U(h);
    int fac;
    float hgt;
    if (U(H(h ^ 0x1234)) < tallP * fall)
    {
        hgt = (70.0f + 70.0f * U(H(h ^ 0x77))) * S;
        float su = U(H(h ^ 0x99));
        fac = su < 0.5f ? FCurtain : (su < 0.8f ? FOffice : (su < 0.92f ? FMansion : FHotel));
    }
    else
    {
        float mid = 14.0f + 26.0f * u * u;
        hgt = (mid * (0.55f + 0.45f * fall) + 4.0f) * S;
        float su = U(H(h ^ 0x99));
        fac = su < 0.3f ? FMansion : (su < 0.45f ? FShopHouse : (su < 0.62f ? FPunched : (su < 0.74f ? FOffice : (su < 0.8f ? FHotel : (su < 0.88f ? FBigBox : FFactory)))));
    }
    if (hgt > MaxH) hgt = MaxH;
    float lit = fac == FFactory ? 0.03f : (fac == FBigBox ? 0.04f + 0.1f * U(H(h ^ 0x4242)) : 0.06f + 0.3f * U(H(h ^ 0x4242)));
    uint8_t col[4] = { (uint8_t)(h >> 8), FacG(fac), (uint8_t)(lit * 255), (uint8_t)(H(h ^ 0xabc) & 7) };
    // 壁の種類: 低い棟は街区の中で隣と背中合わせの面がある (窓の無い壁)。細長い住まいの短い面は妻 (小窓がまばら)
    uint8_t wc[4] = { 0, 0, 0, 0 };
    {
        bool slab = (fac == FMansion || fac == FHotel) && ((x1 - x0) > 1.8f * (z1 - z0) || (z1 - z0) > 1.8f * (x1 - x0));
        bool longX = (x1 - x0) > (z1 - z0);
        for (int f = 0; f < 4; f++)
        {
            bool shortFace = (f & 1) ? longX : !longX; // 東西の面は z の幅・南北の面は x の幅
            if (hgt < 45 * S && U(H(h ^ (0x3131 + f))) < 0.3f) wc[f] = 1;
            else if (slab && shortFace) wc[f] = 2;
        }
    }
    Mesh& m = TileOf(c, cx, cz);
    int id = (int)c.bld.size();
    Bld b;
    b.mesh = (int32_t)(&m - c.mesh.data());
    b.v0 = (int32_t)m.v.size();
    b.l0 = (int32_t)c.lampMesh->v.size();
    b.mn[0] = x0; b.mn[1] = G; b.mn[2] = z0;
    b.mx[0] = x1; b.mx[1] = G + hgt; b.mx[2] = z1;
    // 高い建物の一部は上で一段細くなる (段の上の小さな塔)
    float w = x1 - x0, d = z1 - z0;
    if (hgt > 60 * S && U(H(h ^ 0x5151)) < 0.35f)
    {
        float t = 0.55f + 0.25f * U(H(h ^ 0x6161));
        float hb = hgt * t;
        Box(m, x0, z0, x1, z1, G, G + hb, G, MWall, MRoof, col, true, wc);
        AddBox(c, x0, z0, x1, z1, G, G + hb, id);
        float ix = w * 0.18f, iz = d * 0.18f;
        b.vUp = (int32_t)m.v.size();
        Box(m, x0 + ix, z0 + iz, x1 - ix, z1 - iz, G + hb, G + hgt, G, MWall, MRoof, col, true, wc);
        Bottom(m, x0 + ix, z0 + iz, x1 - ix, z1 - iz, G + hb, MRoof, col);
        AddBox(c, x0 + ix, z0 + iz, x1 - ix, z1 - iz, G + hb, G + hgt, id);
        x0 += ix; x1 -= ix; z0 += iz; z1 -= iz;
        // 段の上の細い塔は段の境目で折れる
        b.seam = 2; b.seamY = G + hb;
    }
    else if (hgt >= 50 * S && hgt >= 1.4f * (w < d ? w : d))
    {
        // 細長く高い棟は上下 2 つの箱で作り、境目 (下の箱の蓋と上の箱の底・どちらも立っている間は中に隠れる) を
        // 崩れる時に撃たれた高さへ動かす (mrp_flt_city_topple)。窓の並びは uv が続くので見た目は 1 つの箱と同じ
        float hs = hgt * 0.5f;
        Box(m, x0, z0, x1, z1, G, G + hs, G, MWall, MRoof, col, true, wc);
        AddBox(c, x0, z0, x1, z1, G, G + hs, id);
        b.vUp = (int32_t)m.v.size();
        Box(m, x0, z0, x1, z1, G + hs, G + hgt, G, MWall, MRoof, col, true, wc);
        Bottom(m, x0, z0, x1, z1, G + hs, MRoof, col);
        AddBox(c, x0, z0, x1, z1, G + hs, G + hgt, id);
        b.seam = 1; b.seamY = G + hs;
    }
    else
    {
        Box(m, x0, z0, x1, z1, G, G + hgt, G, MWall, MRoof, col, true, wc);
        AddBox(c, x0, z0, x1, z1, G, G + hgt, id);
    }
    b.wallTop = G + hgt;
    b.u[0] = x0; b.u[1] = z0; b.u[2] = x1; b.u[3] = z1;
    { const float corners[8] = { x0, z0, x1, z0, x1, z1, x0, z1 }; FillSup(b, corners, 4); }
    // 屋上の機械室
    if (U(H(h ^ 0x7171)) < 0.45f && w > 8 * S && d > 8 * S)
    {
        float mx0 = x0 + w * 0.25f, mz0 = z0 + d * 0.3f;
        // 機械室は窓の無い箱
        uint8_t mc[4] = { col[0], FacG(FFactory), 0, col[3] };
        static const uint8_t blank[4] = { 1, 1, 1, 1 };
        Box(m, mx0, mz0, mx0 + w * 0.3f, mz0 + d * 0.3f, G + hgt, G + hgt + 2.2f * S, G, MWall, MRoof, mc, true, blank);
        AddBox(c, mx0, mz0, mx0 + w * 0.3f, mz0 + d * 0.3f, G + hgt, G + hgt + 2.2f * S, id);
        b.mx[1] = G + hgt + 2.2f * S;
    }
    // 航空障害灯: 高い建物は屋上の四隅で揃って点滅・中ほどの高さにも並ぶ。低い建物は時々屋上に 1 つ
    float top = G + hgt + 0.6f * S;
    float ph = 0.0f;
    if (hgt > 55 * S)
    {
        Lamp(*c.lampMesh, x0, top, z0, 3.2f, 255, 30, 22, 1, ph);
        Lamp(*c.lampMesh, x1, top, z0, 3.2f, 255, 30, 22, 1, ph);
        Lamp(*c.lampMesh, x1, top, z1, 3.2f, 255, 30, 22, 1, ph);
        Lamp(*c.lampMesh, x0, top, z1, 3.2f, 255, 30, 22, 1, ph);
        if (hgt > 95 * S)
        {
            float mh = G + hgt * 0.5f;
            Lamp(*c.lampMesh, x0 - 0.3f * S, mh, z0 - 0.3f * S, 2.2f, 255, 40, 30, 0, 0);
            Lamp(*c.lampMesh, x1 + 0.3f * S, mh, z1 + 0.3f * S, 2.2f, 255, 40, 30, 0, 0);
        }
    }
    else if (U(H(h ^ 0x8181)) < 0.18f)
        Lamp(*c.lampMesh, (x0 + x1) * 0.5f, top, (z0 + z1) * 0.5f, 2.0f, 255, 36, 26, 2, U(H(h ^ 0x9191)) * 6.28f);
    b.v1 = (int32_t)m.v.size();
    b.l1 = (int32_t)c.lampMesh->v.size();
    c.bld.push_back(b);
}

void RadioTower(City& c, Mesh& m, float X, float Z, float k);

// 高架の道路 (広い通りの上・橋脚と縁の灯の列)
void Highway(City& c, bool alongX, float at, float from, float to)
{
    float G = c.ground;
    const float Y = 11.0f * S, Hw = 7.5f * S, Th = 1.6f * S, Wall = 1.2f * S, Thin = 0.5f * S;
    uint8_t col[4] = { 30, FacG(FFactory), 0, 0 };
    for (float s = from; s < to; s += 480.0f)
    {
        float e = s + 480.0f < to ? s + 480.0f : to;
        float x0 = alongX ? s : at - Hw, x1 = alongX ? e : at + Hw;
        float z0 = alongX ? at - Hw : s, z1 = alongX ? at + Hw : e;
        Mesh& m = TileOf(c, (x0 + x1) * 0.5f, (z0 + z1) * 0.5f);
        Box(m, x0, z0, x1, z1, G + Y - Th, G + Y, G, MRoad, MRoad, col);
        AddBox(c, x0, z0, x1, z1, G + Y - Th, G + Y + Wall, -1);
        // 防音壁の低い縁
        if (alongX)
        {
            Box(m, x0, z0, x1, z0 + Thin, G + Y, G + Y + Wall, G, MRoad, MRoad, col);
            Box(m, x0, z1 - Thin, x1, z1, G + Y, G + Y + Wall, G, MRoad, MRoad, col);
        }
        else
        {
            Box(m, x0, z0, x0 + Thin, z1, G + Y, G + Y + Wall, G, MRoad, MRoad, col);
            Box(m, x1 - Thin, z0, x1, z1, G + Y, G + Y + Wall, G, MRoad, MRoad, col);
        }
        for (float q = s + 60.0f; q < e; q += 120.0f)
        {
            float px = alongX ? q : at, pz = alongX ? at : q;
            float pr = 1.6f * S;
            Box(m, px - pr, pz - pr, px + pr, pz + pr, G, G + Y - Th, G, MRoad, MRoad, col, false);
            AddBox(c, px - pr, pz - pr, px + pr, pz + pr, G, G + Y - Th, -1);
        }
        for (float q = s + 18.0f; q < e; q += 72.0f)
        {
            float ax = alongX ? q : at - Hw + Thin, az = alongX ? at - Hw + Thin : q;
            float bx = alongX ? q : at + Hw - Thin, bz = alongX ? at + Hw - Thin : q;
            Lamp(*c.lampMesh, ax, G + Y + 4.0f * S, az, 1.8f, 255, 70, 34, 0, 0);
            Lamp(*c.lampMesh, bx, G + Y + 4.0f * S, bz, 1.8f, 255, 70, 34, 0, 0);
        }
    }
}

void Build(City& c, uint32_t seed)
{
    float G = c.ground;
    // 地面 = 1 枚の大きな板 (道と街灯の光はシェーダが位置から描く)
    {
        Mesh& m = c.mesh[0];
        float E = Extent + 2400.0f;
        float a[3] = { -E, G, -E }, b[3] = { E, G, -E }, cc[3] = { E, G, E }, d[3] = { -E, G, E };
        float n[3] = { 0, 1, 0 };
        uint8_t col[4] = { 0, 0, 0, 0 };
        Quad(m, d, cc, b, a, n, MGround, col, 0, 0, 1, 1);
    }
    int N = (int)(Extent / Pitch);
    for (int i = -N; i < N; i++)
        for (int j = -N; j < N; j++)
        {
            float bx0 = i * Pitch + RoadW(i) * 0.5f, bx1 = (i + 1) * Pitch - RoadW(i + 1) * 0.5f;
            float bz0 = j * Pitch + RoadW(j) * 0.5f, bz1 = (j + 1) * Pitch - RoadW(j + 1) * 0.5f;
            float cx = (bx0 + bx1) * 0.5f, cz = (bz0 + bz1) * 0.5f;
            float r = sqrtf(cx * cx + cz * cz);
            if (r > Extent) continue;
            float tdx = cx - TowerX, tdz = cz - TowerZ;
            if (tdx * tdx + tdz * tdz < 95.0f * S * 95.0f * S) continue; // 塔の足元の公園
            uint32_t h = H3(i, j, seed);
            if (r > InnerR && U(h) > 0.55f) continue;
            // 内側は区画を 1〜2 × 1〜2 の敷地に分ける
            int nx = 1, nz = 1;
            if (r <= InnerR)
            {
                uint32_t k = H(h ^ 0x2468) & 3;
                nx = (k & 1) ? 2 : 1; nz = (k & 2) ? 2 : 1;
            }
            float lw = (bx1 - bx0) / nx, ld = (bz1 - bz0) / nz;
            for (int a = 0; a < nx; a++)
                for (int b = 0; b < nz; b++)
                {
                    uint32_t hl = H(h ^ (uint32_t)(a * 31 + b * 7 + 1));
                    float set = (1.5f + 2.5f * U(H(hl ^ 0x1111))) * S;
                    float x0 = bx0 + lw * a + set, x1 = bx0 + lw * (a + 1) - set;
                    float z0 = bz0 + ld * b + set, z1 = bz0 + ld * (b + 1) - set;
                    // 細い塔は敷地の一部だけを使う
                    float sh = 0.75f + 0.25f * U(H(hl ^ 0x2222));
                    float mxw = (x1 - x0) * (1 - sh) * 0.5f, mzw = (z1 - z0) * (1 - sh) * 0.5f;
                    x0 += mxw; x1 -= mxw; z0 += mzw; z1 -= mzw;
                    if (x1 - x0 < 5 * S || z1 - z0 < 5 * S) continue;
                    Building(c, seed, x0, z0, x1, z1, (x0 + x1) * 0.5f, (z0 + z1) * 0.5f, hl);
                }
        }
    RadioTower(c, c.mesh[1 + Tiles * Tiles], TowerX, TowerZ, TowerK);
    Highway(c, true, 4 * Pitch * -1, -3600.0f, 3600.0f);
    Highway(c, false, 4 * Pitch, -3600.0f, 2700.0f);
}

// 箱を区画の升の表へ (箱の覆う升ぜんぶに入れる)
void MakeGrid(City& c)
{
    flt::CityCol& g = c.col;
    g.cell = Pitch;
    g.org[0] = g.org[1] = -Extent - Pitch;
    g.nx = g.nz = (int32_t)((2 * Extent + 2 * Pitch) / Pitch) + 1;
    int cells = g.nx * g.nz;
    std::vector<int32_t> cnt(cells + 1, 0);
    float top = c.ground;
    auto span = [&](const flt::CityBox& b, int& i0, int& j0, int& i1, int& j1)
    {
        float x0, z0, x1, z1; BoxWorldXZ(b, x0, z0, x1, z1);
        i0 = (int)floorf((x0 - g.org[0]) / g.cell); i1 = (int)floorf((x1 - g.org[0]) / g.cell);
        j0 = (int)floorf((z0 - g.org[1]) / g.cell); j1 = (int)floorf((z1 - g.org[1]) / g.cell);
        i0 = i0 < 0 ? 0 : i0; j0 = j0 < 0 ? 0 : j0;
        i1 = i1 >= g.nx ? g.nx - 1 : i1; j1 = j1 >= g.nz ? g.nz - 1 : j1;
    };
    for (const flt::CityBox& b : c.box)
    {
        int i0, j0, i1, j1; span(b, i0, j0, i1, j1);
        for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) cnt[j * g.nx + i]++;
        if (b.mx[1] > top) top = b.mx[1];
    }
    c.start.assign(cells + 1, 0);
    for (int k = 0; k < cells; k++) c.start[k + 1] = c.start[k] + cnt[k];
    c.item.assign(c.start[cells], 0);
    std::vector<int32_t> fill(c.start.begin(), c.start.end() - 1);
    for (int32_t n = 0; n < (int32_t)c.box.size(); n++)
    {
        int i0, j0, i1, j1; span(c.box[n], i0, j0, i1, j1);
        for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) c.item[fill[j * g.nx + i]++] = n;
    }
    g.top = top;
    g.box = c.box.data(); g.boxN = (int32_t)c.box.size();
    g.start = c.start.data(); g.item = c.item.data();
    g.wet = c.wet.empty() ? nullptr : c.wet.data();
    g.wetNx = c.wetNx; g.wetNz = c.wetNz;
    g.wetOrg[0] = c.wetOrg[0]; g.wetOrg[1] = c.wetOrg[1];
    g.wetCell = c.wetCell; g.wetDip = c.wetDip;
}

// ---- 焼いた街 (自前の生成器が組んだ .mrpcity から組む・川と運河と橋のある街並み) ----
// データは中心 (電波塔) からの東 x・北 z (m)。横を RS・高さを RH 倍し、中心を電波塔の場所 (TowerX, TowerZ) へ置く。
// 棟は足跡の角柱 (壁は辺ごとの板・屋根は焼いた三角)・当たりは焼いた向き付きの箱。地面は区分ごとの面 (色 g = 区分 + 1)。
const float RS = 3.0f, RH = 1.5f;
const int ChunkCap = 60000; // 1 つの網目の頂点の上限 (C# は 16 ビットの添字で描く)
const float WaterDip = 4.5f * RH;  // 川の水面は岸の地面より低い (護岸の壁が立つ)
const float Parapet = 1.1f * RH;   // 護岸と橋の欄干の地面からの高さ

// 地面の区分 (焼く道具と同じ番号)
enum GCls { GLot = 0, GVacant, GPark, GParking, GRail, GWater, GRoad1, GWalk, GIsland, GRoad, GCross, GExpwy };

struct Rd
{
    const uint8_t* p; const uint8_t* e; bool ok = true;
    template <class T> T Get()
    {
        T v{};
        if (!ok || p + sizeof(T) > e) { ok = false; return v; }
        memcpy(&v, p, sizeof(T)); p += sizeof(T);
        return v;
    }
    const uint8_t* Take(size_t n)
    {
        if (!ok || p + n > e) { ok = false; return nullptr; }
        const uint8_t* q = p; p += n;
        return q;
    }
};

// 升ごとに今詰めている網目。頂点が上限を超えたら同じ升に新しい網目を足す
struct Chunks
{
    City* c;
    int cur[Tiles * Tiles];
    Mesh& At(float x, float z, int need)
    {
        int i = (int)floorf((x + Extent) / TileSize), j = (int)floorf((z + Extent) / TileSize);
        i = i < 0 ? 0 : (i >= Tiles ? Tiles - 1 : i);
        j = j < 0 ? 0 : (j >= Tiles ? Tiles - 1 : j);
        int& k = cur[i * Tiles + j];
        if (k < 0 || ((int)c->mesh[k].v.size() + need > ChunkCap && c->mesh.size() + 2 < c->mesh.capacity()))
        {
            c->mesh.emplace_back();
            k = (int)c->mesh.size() - 1;
        }
        return c->mesh[k];
    }
};

void Tri(Mesh& m, const float* a, const float* b, const float* cc, const float* n, int mat, const uint8_t* col, const float* uva, const float* uvb, const float* uvc)
{
    int base = (int)m.v.size();
    const float* ps[3] = { a, b, cc };
    const float* uvs[3] = { uva, uvb, uvc };
    for (int k = 0; k < 3; k++)
    {
        V vx;
        memcpy(vx.p, ps[k], 12);
        vx.n[0] = Sn(n[0]); vx.n[1] = Sn(n[1]); vx.n[2] = Sn(n[2]); vx.n[3] = (int8_t)mat;
        memcpy(vx.c, col, 4);
        vx.uv[0] = uvs[k][0]; vx.uv[1] = uvs[k][1];
        vx.k[0] = vx.k[1] = vx.k[2] = vx.k[3] = 0;
        m.v.push_back(vx);
        Grow(m, ps[k]);
    }
    float e1[3] = { b[0] - a[0], b[1] - a[1], b[2] - a[2] }, e2[3] = { cc[0] - a[0], cc[1] - a[1], cc[2] - a[2] };
    float cy = e1[2] * e2[0] - e1[0] * e2[2];
    bool fwd = cy * n[1] > 0;
    m.i.push_back(base);
    m.i.push_back(fwd ? base + 1 : base + 2);
    m.i.push_back(fwd ? base + 2 : base + 1);
}

// 区分ごとの高さ (地面からの差)。遠くの重なりはシェーダが深さを区分の順にずらして防ぐ
float GLift(int g)
{
    switch (g)
    {
    case GWalk: return 0.3f;    // 縁石の分だけ上
    case GIsland: return 0.4f;
    case GRoad: case GCross: return 0.06f;
    case GRoad1: return 0.04f;
    case GWater: return -WaterDip;
    default: return 0.02f;
    }
}

// 用途 (焼く道具の番号)・高さ・階・足跡の面積 (m²) から壁の作りと窓の点く割合。
// 東京の下町の実物の作り: 高い事務所だけが全面ガラス・大きな商業は窓がほとんど無い壁・
// 小さな事務所や雑居は間を空けた小さな窓・住まいは窓がまばら・マンションはベランダ側が手すりの帯
void RealStyle(int usage, float hReal, int storeys, float area, uint32_t h, int& fac, float& lit)
{
    float r = U(H(h ^ 0x4242));
    switch (usage)
    {
    case 1: fac = hReal > 45 ? FCurtain : (hReal > 20 ? FOffice : FPunched); lit = 0.08f + 0.25f * r; break; // 業務
    case 3: fac = FHotel; lit = 0.15f + 0.3f * r; break;                                                        // 宿泊
    case 2: fac = area > 1500 ? FBigBox : (hReal > 45 ? FCurtain : FShopHouse); lit = 0.05f + 0.2f * r; break; // 商業
    case 8: fac = FSchool; lit = 0.05f + 0.15f * r; break;                                                     // 公共・学校
    case 4: fac = (hReal < 12 || (storeys > 0 && storeys <= 3)) ? FHouse : FMansion; lit = 0.3f + 0.35f * r; break; // 住宅
    case 5: fac = FMansion; lit = 0.28f + 0.35f * r; break;                                                   // 共同住宅
    case 6: fac = FShopHouse; lit = 0.28f + 0.35f * r; break;                                                 // 店舗併用
    case 7: fac = hReal < 12 ? FHouse : FPunched; lit = 0.22f + 0.33f * r; break;                              // 作業所併用
    case 9: case 10: fac = FFactory; lit = 0.03f; break;                                                      // 倉庫・工場
    default: fac = hReal > 30 ? FOffice : FPunched; lit = 0.15f + 0.25f * r; break;
    }
}

// ---- 川・護岸・橋 ----
enum BridgeKind { BGirder = 0, BArch, BTruss, BCable };

// 水面の三角を升へ塗る (升の中心が三角の中なら水)
void WetFill(City& c, const std::vector<float>& gv, const uint8_t* ip, uint32_t ni, uint32_t nv)
{
    if (c.wet.empty()) c.wet.assign((size_t)c.wetNx * c.wetNz, 0);
    const float cs = c.wetCell;
    for (uint32_t t = 0; t + 2 < ni; t += 3)
    {
        uint32_t i3[3]; memcpy(i3, ip + t * 4, 12);
        if (i3[0] >= nv || i3[1] >= nv || i3[2] >= nv) continue;
        float ax = gv[i3[0] * 2], az = gv[i3[0] * 2 + 1], bx = gv[i3[1] * 2], bz = gv[i3[1] * 2 + 1], cx = gv[i3[2] * 2], cz = gv[i3[2] * 2 + 1];
        float area = (bx - ax) * (cz - az) - (bz - az) * (cx - ax);
        if (fabsf(area) < 1e-6f) continue;
        int i0 = (int)floorf((fminf(ax, fminf(bx, cx)) - c.wetOrg[0]) / cs), i1 = (int)floorf((fmaxf(ax, fmaxf(bx, cx)) - c.wetOrg[0]) / cs);
        int j0 = (int)floorf((fminf(az, fminf(bz, cz)) - c.wetOrg[1]) / cs), j1 = (int)floorf((fmaxf(az, fmaxf(bz, cz)) - c.wetOrg[1]) / cs);
        i0 = i0 < 0 ? 0 : i0; j0 = j0 < 0 ? 0 : j0; i1 = i1 >= c.wetNx ? c.wetNx - 1 : i1; j1 = j1 >= c.wetNz ? c.wetNz - 1 : j1;
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                float px = c.wetOrg[0] + (i + 0.5f) * cs, pz = c.wetOrg[1] + (j + 0.5f) * cs;
                float w0 = ((bx - px) * (cz - pz) - (bz - pz) * (cx - px)) / area;
                float w1 = ((cx - px) * (az - pz) - (cz - pz) * (ax - px)) / area;
                if (w0 >= 0 && w1 >= 0 && w0 + w1 <= 1) c.wet[(size_t)j * c.wetNx + i] = 1;
            }
    }
}

// 橋の上 (a→b・半幅 hw) の升は水でない (弾は橋の路面で止まる)
void WetClear(City& c, const float* a, const float* b, float hw)
{
    if (c.wet.empty()) return;
    float dx = b[0] - a[0], dz = b[1] - a[1], L = sqrtf(dx * dx + dz * dz);
    if (L < 1e-3f) return;
    dx /= L; dz /= L;
    const float cs = c.wetCell;
    int i0 = (int)floorf((fminf(a[0], b[0]) - hw - c.wetOrg[0]) / cs), i1 = (int)floorf((fmaxf(a[0], b[0]) + hw - c.wetOrg[0]) / cs);
    int j0 = (int)floorf((fminf(a[1], b[1]) - hw - c.wetOrg[1]) / cs), j1 = (int)floorf((fmaxf(a[1], b[1]) + hw - c.wetOrg[1]) / cs);
    i0 = i0 < 0 ? 0 : i0; j0 = j0 < 0 ? 0 : j0; i1 = i1 >= c.wetNx ? c.wetNx - 1 : i1; j1 = j1 >= c.wetNz ? c.wetNz - 1 : j1;
    for (int j = j0; j <= j1; j++)
        for (int i = i0; i <= i1; i++)
        {
            float px = c.wetOrg[0] + (i + 0.5f) * cs - a[0], pz = c.wetOrg[1] + (j + 0.5f) * cs - a[1];
            float t = px * dx + pz * dz, s = -px * dz + pz * dx;
            if (t >= 0 && t <= L && fabsf(s) <= hw) c.wet[(size_t)j * c.wetNx + i] = 0;
        }
}

bool WetAt(const City& c, float x, float z)
{
    if (c.wet.empty()) return false;
    int i = (int)floorf((x - c.wetOrg[0]) / c.wetCell), j = (int)floorf((z - c.wetOrg[1]) / c.wetCell);
    return i >= 0 && j >= 0 && i < c.wetNx && j < c.wetNz && c.wet[(size_t)j * c.wetNx + i];
}

// 護岸: 水面から岸の上の欄干まで立つコンクリートの壁 (水側の面・岸側の欄干の面・欄干の天端)
void Bank(City& c, Chunks& ch, const float* p, int np, uint32_t seed)
{
    float G = c.ground;
    const float T = 0.5f * RS; // 欄干の厚み
    uint8_t col[4] = { (uint8_t)(H(seed * 7919u + 3) >> 8), FacG(FFactory), 0, 0 };
    float run = 0, side = 1;
    for (int k = 0; k + 1 < np; k++)
    {
        float ax = p[k * 2], az = p[k * 2 + 1], bx = p[k * 2 + 2], bz = p[k * 2 + 3];
        float dx = bx - ax, dz = bz - az, L = sqrtf(dx * dx + dz * dz);
        if (L < 1e-3f) continue;
        float nx = dz / L, nz = -dx / L, mx = (ax + bx) * 0.5f, mz = (az + bz) * 0.5f;
        // 水のある側へ向ける (どちらにも水が無い所は前の辺の向きのまま)
        if (WetAt(c, mx + nx * 6, mz + nz * 6)) side = 1;
        else if (WetAt(c, mx - nx * 6, mz - nz * 6)) side = -1;
        nx *= side; nz *= side;
        Mesh& m = ch.At(mx, mz, 12);
        float yb = G - WaterDip - 0.5f, yt = G + Parapet;
        float n1[3] = { nx, 0, nz }, n2[3] = { -nx, 0, -nz }, up[3] = { 0, 1, 0 };
        float a0[3] = { ax, yb, az }, b0[3] = { bx, yb, bz }, b1[3] = { bx, yt, bz }, a1[3] = { ax, yt, az };
        float u0 = run / RS, u1 = (run + L) / RS;
        Quad(m, a0, b0, b1, a1, n1, MWall, col, u0, (yb - G) / RH, u1, (yt - G) / RH, 1);
        float ox = -nx * T, oz = -nz * T;
        float c0[3] = { ax + ox, G, az + oz }, d0[3] = { bx + ox, G, bz + oz }, d1[3] = { bx + ox, yt, bz + oz }, c1[3] = { ax + ox, yt, az + oz };
        Quad(m, c0, d0, d1, c1, n2, MWall, col, u0, 0, u1, Parapet / RH, 1);
        Quad(m, a1, b1, d1, c1, up, MRoof, col, ax, az, bx, bz);
        run += L;
    }
}

// 向きの付いた箱の網目 (中心・向き d・半長 hl・半幅 hw)。底は描かない
void OBoxMesh(Mesh& m, float cx, float cz, const float* d, float hl, float hw, float y0, float y1, int mat, const uint8_t* col, bool top = true)
{
    float n[2] = { -d[1], d[0] };
    float P[4][2];
    for (int k = 0; k < 4; k++)
    {
        float su = (k == 0 || k == 3) ? -1.0f : 1.0f, sv = (k < 2) ? -1.0f : 1.0f;
        P[k][0] = cx + d[0] * hl * su + n[0] * hw * sv; P[k][1] = cz + d[1] * hl * su + n[1] * hw * sv;
    }
    for (int k = 0; k < 4; k++)
    {
        int k1 = (k + 1) & 3;
        float ex = P[k1][0] - P[k][0], ez = P[k1][1] - P[k][1], el = sqrtf(ex * ex + ez * ez);
        if (el < 1e-4f) continue;
        float fn[3] = { ez / el, 0, -ex / el };
        float mx = (P[k][0] + P[k1][0]) * 0.5f - cx, mz = (P[k][1] + P[k1][1]) * 0.5f - cz;
        if (fn[0] * mx + fn[2] * mz < 0) { fn[0] = -fn[0]; fn[2] = -fn[2]; }
        float a[3] = { P[k][0], y0, P[k][1] }, b[3] = { P[k1][0], y0, P[k1][1] }, cc[3] = { P[k1][0], y1, P[k1][1] }, dd[3] = { P[k][0], y1, P[k][1] };
        Quad(m, a, b, cc, dd, fn, mat, col, 0, 0, el, y1 - y0);
    }
    if (top)
    {
        float up[3] = { 0, 1, 0 };
        float a[3] = { P[0][0], y1, P[0][1] }, b[3] = { P[1][0], y1, P[1][1] }, cc[3] = { P[2][0], y1, P[2][1] }, dd[3] = { P[3][0], y1, P[3][1] };
        Quad(m, a, b, cc, dd, up, mat, col, 0, 0, 1, 1);
    }
}

// 橋: 路面は地面の面 (道・歩道) が水の上へ続いて描かれる。ここで組むのは桁の側面と裏・欄干・街灯・橋脚と、
// 作りごとの上の構造 (アーチ = 両側の弓と吊り材・トラス = 両側の三角の骨組み・斜張 = 中央の主塔と斜めの索)
void Bridge(City& c, Mesh& m, int kind, const float* A, const float* B, float W, uint32_t seed)
{
    float G = c.ground;
    float dx = B[0] - A[0], dz = B[1] - A[1], L = sqrtf(dx * dx + dz * dz);
    if (L < 1.0f || W < 1.0f) return;
    float d[2] = { dx / L, dz / L }, n[2] = { -d[1], d[0] };
    float hw = W * 0.5f;
    float Lr = L / RS; // 実寸の長さ
    auto P = [&](float t, float s, float y, float* o) { o[0] = A[0] + d[0] * t + n[0] * s; o[1] = y; o[2] = A[1] + d[1] * t + n[1] * s; };
    const float girder = (kind == BGirder ? 2.2f : 1.4f) * RH;
    uint8_t conc[4] = { (uint8_t)(H(seed ^ 0x77) >> 8), 0, 0, 0 };
    uint8_t rail[4] = { 70, 72, 80, 0 };
    // 桁の側面と裏
    for (int sd = -1; sd <= 1; sd += 2)
    {
        float a0[3], b0[3], b1[3], a1[3];
        P(0, sd * hw, G - girder, a0); P(L, sd * hw, G - girder, b0); P(L, sd * hw, G + 0.15f, b1); P(0, sd * hw, G + 0.15f, a1);
        float fn[3] = { n[0] * sd, 0, n[1] * sd };
        Quad(m, a0, b0, b1, a1, fn, MRoad, conc, 0, 0, L, girder);
    }
    {
        float a[3], b[3], cc[3], dd[3];
        P(0, -hw, G - girder, a); P(L, -hw, G - girder, b); P(L, hw, G - girder, cc); P(0, hw, G - girder, dd);
        float dn[3] = { 0, -1, 0 };
        Quad(m, a, b, cc, dd, dn, MRoad, conc, 0, 0, 1, 1);
    }
    // 欄干: 上と中の手すり・支柱
    for (int sd = -1; sd <= 1; sd += 2)
    {
        float s = sd * (hw - 0.3f);
        float a[3], b[3];
        P(0, s, G + Parapet, a); P(L, s, G + Parapet, b); Beam(m, a, b, 0.22f, rail);
        P(0, s, G + Parapet * 0.5f, a); P(L, s, G + Parapet * 0.5f, b); Beam(m, a, b, 0.12f, rail);
        int posts = (int)(L / 9.0f);
        for (int k = 0; k <= posts; k++)
        {
            float t = L * k / (posts > 0 ? posts : 1);
            P(t, s, G + 0.1f, a); P(t, s, G + Parapet, b); Beam(m, a, b, 0.14f, rail);
        }
    }
    // 街灯: 両側に実寸 25 m ごと (柱と、道へ張り出した腕の先の灯)
    {
        int lamps = (int)(Lr / 25.0f);
        if (lamps < 1) lamps = 1;
        for (int k = 0; k < lamps; k++)
        {
            float t = L * (k + 0.5f) / lamps;
            for (int sd = -1; sd <= 1; sd += 2)
            {
                float s = sd * (hw - 0.8f);
                float a[3], b[3], e[3];
                P(t, s, G, a); P(t, s, G + 9.0f * RH, b); Beam(m, a, b, 0.3f, rail);
                P(t, s - sd * 2.2f * RS, G + 9.2f * RH, e); Beam(m, b, e, 0.2f, rail);
                Lamp(*c.lampMesh, e[0], e[1] - 0.4f, e[2], 1.6f, 255, 196, 140, 0, 0);
            }
        }
    }
    // 橋脚: 長い桁橋は実寸 45 m ほどごと・トラスは 3 径間・アーチと斜張は両端の岸で支える
    {
        int spans = kind == BGirder ? (int)(Lr / 45.0f) + 1 : (kind == BTruss ? 3 : 1);
        if (Lr < 50) spans = 1;
        for (int k = 1; k < spans; k++)
        {
            float t = L * k / spans, ctr[3];
            P(t, 0, 0, ctr);
            OBoxMesh(m, ctr[0], ctr[2], d, 1.3f * RS, hw * 0.78f, G - WaterDip - 0.5f, G - girder, MRoad, conc, false);
        }
    }
    uint8_t steel[4];
    if (kind == BArch)
    {
        // 両側の弓 (放物線・実寸の高さ = 長さの 14%)・吊り材・上の横つなぎ。弓の頂に障害灯
        steel[0] = 112; steel[1] = 142; steel[2] = 178; steel[3] = 0;
        const int Seg = 20;
        float Hh = 0.14f * Lr * RH;
        float s0 = hw - 0.6f;
        float prev[2][3];
        for (int k = 0; k <= Seg; k++)
        {
            float t = L * k / Seg, u = 2.0f * k / Seg - 1.0f, y = G + 0.3f + Hh * (1 - u * u);
            for (int sd = 0; sd < 2; sd++)
            {
                float p[3]; P(t, sd ? s0 : -s0, y, p);
                if (k > 0)
                {
                    Beam(m, prev[sd], p, 1.5f, steel);
                    AddBeamBox(c, prev[sd], p, 1.5f);
                }
                memcpy(prev[sd], p, 12);
            }
            if (k > 0 && k < Seg)
            {
                for (int sd = 0; sd < 2; sd++)
                {
                    float a[3]; P(t, sd ? s0 : -s0, G + 0.2f, a);
                    Beam(m, a, prev[sd], 0.22f, steel);
                }
                if (1 - u * u > 0.55f)
                {
                    Beam(m, prev[0], prev[1], 0.8f, steel);
                    AddBeamBox(c, prev[0], prev[1], 0.8f);
                    if (k % 2 == 0 && k + 2 <= Seg)
                    {
                        float t2 = L * (k + 2) / Seg, u2 = 2.0f * (k + 2) / Seg - 1.0f, y2 = G + 0.3f + Hh * (1 - u2 * u2);
                        float q[3]; P(t2, s0, y2, q);
                        Beam(m, prev[0], q, 0.45f, steel);
                    }
                }
            }
        }
        float top[3]; P(L * 0.5f, 0, G + 0.3f + Hh + 1.5f, top);
        Lamp(*c.lampMesh, top[0], top[1], top[2], 2.6f, 255, 30, 22, 1, 0);
    }
    else if (kind == BTruss)
    {
        // 両側の三角の骨組み (上弦・下弦・斜材・垂直材)・上の横つなぎ。端の格間は斜めの端柱
        steel[0] = 96; steel[1] = 128; steel[2] = 116; steel[3] = 0;
        float Ht = 11.0f * RH;
        int panels = (int)(Lr / 11.0f); if (panels < 4) panels = 4;
        float s0 = hw - 0.6f;
        for (int sd = 0; sd < 2; sd++)
        {
            float s = sd ? s0 : -s0;
            for (int k = 0; k < panels; k++)
            {
                float t0 = L * k / panels, t1 = L * (k + 1) / panels;
                float b0[3], b1[3], u0[3], u1[3];
                P(t0, s, G + 0.3f, b0); P(t1, s, G + 0.3f, b1); P(t0, s, G + Ht, u0); P(t1, s, G + Ht, u1);
                Beam(m, b0, b1, 0.7f, steel);
                if (k == 0) { Beam(m, b0, u1, 1.0f, steel); AddBeamBox(c, b0, u1, 1.0f); continue; }
                if (k == panels - 1) { Beam(m, u0, b1, 1.0f, steel); AddBeamBox(c, u0, b1, 1.0f); continue; }
                Beam(m, u0, u1, 1.0f, steel);
                Beam(m, b0, u0, 0.5f, steel);
                if (k < panels / 2) Beam(m, u0, b1, 0.6f, steel); else Beam(m, b0, u1, 0.6f, steel);
            }
            float a[3], b[3];
            P(L / panels, s, G, a); P(L * (panels - 1) / panels, s, G + Ht, b);
            AddOBox(c, (a[0] + b[0]) * 0.5f, (a[2] + b[2]) * 0.5f, L * (panels - 2) / panels * 0.5f, 0.9f, atan2f(d[1], d[0]), G, G + Ht + 1.0f, -1);
        }
        for (int k = 1; k < panels; k++)
        {
            float t = L * k / panels, a[3], b[3];
            P(t, -s0, G + Ht, a); P(t, s0, G + Ht, b);
            Beam(m, a, b, 0.5f, steel);
            if (k + 1 < panels)
            {
                float e[3]; P(L * (k + 1) / panels, s0, G + Ht, e);
                Beam(m, a, e, 0.3f, steel);
            }
        }
        for (int e = 0; e < 2; e++)
        {
            float p[3]; P(e ? L * (panels - 1) / panels : L / panels, 0, G + Ht + 0.8f, p);
            Lamp(*c.lampMesh, p[0], p[1], p[2], 2.0f, 255, 30, 22, 1, 0);
        }
    }
    else if (kind == BCable)
    {
        // 中央の主塔 (A 字の 2 本の脚が上で合う) と、両側へ扇に張る斜めの索
        steel[0] = 176; steel[1] = 182; steel[2] = 196; steel[3] = 0;
        float Hp = 0.3f * Lr * RH + 6.0f * RH;
        float tm = L * 0.5f;
        float top[3]; P(tm, 0, G + Hp, top);
        for (int sd = -1; sd <= 1; sd += 2)
        {
            float foot[3]; P(tm, sd * (hw + 0.8f), G - girder, foot);
            Beam(m, foot, top, 1.6f, steel);
            AddBeamBox(c, foot, top, 1.6f);
        }
        {
            float a[3], b[3]; P(tm, -(hw + 0.8f), G - girder - 0.2f, a); P(tm, hw + 0.8f, G - girder - 0.2f, b);
            Beam(m, a, b, 1.2f, steel);
        }
        const int Cables = 9;
        for (int dir = -1; dir <= 1; dir += 2)
            for (int k = 0; k < Cables; k++)
            {
                float f = (k + 1.0f) / Cables;
                float t = tm + dir * f * (L * 0.5f - 2.0f * RS);
                for (int sd = -1; sd <= 1; sd += 2)
                {
                    float anchor[3], high[3];
                    P(t, sd * (hw - 0.9f), G + 0.4f, anchor);
                    float hy = Hp * (0.72f + 0.25f * (1 - f));
                    float sh = sd * (hw + 0.8f) * (1 - hy / Hp) * 0.95f; // 脚の上の位置
                    P(tm + dir * 0.6f, sh, G + hy, high);
                    Beam(m, anchor, high, 0.18f, steel);
                }
            }
        Lamp(*c.lampMesh, top[0], top[1] + 1.5f, top[2], 3.0f, 255, 30, 22, 1, 0);
    }
}

// 下面も描く箱 (台の床板: 下をくぐる船から裏が見える)
void SlabBox(Mesh& m, float x0, float z0, float x1, float z1, float y0, float y1, float ground, int mat, const uint8_t* col)
{
    Box(m, x0, z0, x1, z1, y0, y1, ground, mat, mat, col, true);
    float a[3] = { x0, y0, z0 }, b[3] = { x1, y0, z0 }, cc[3] = { x1, y0, z1 }, d[3] = { x0, y0, z1 };
    float dn[3] = { 0, -1, 0 };
    Quad(m, a, b, cc, d, dn, mat, col, x0, z0, x1, z1);
}

// 電波塔 (実寸で高さ 545 m)。四角い 4 本脚の鉄骨の格子が上へ指数的に細る。下の太い所の脚は 4 本の弦材を綴り材で
// つないだ角柱・面ごとに X の筋交いと、交点から脚へ渡す補剛材・広い面は格間を小さな X の副材で割る (部材の細かさが
// 塔の大きさを伝える: 大きな格間に X が 1 つだけだと送電鉄塔の大きさに見える)・3 段ごとに水平の筋交い。高さ 70 m の第一の台より下は
// 脚の間が開いた門 (船がくぐれる・当たりは脚だけ)。第一の台から展望台まではコンクリートのエレベーターの芯。
// 200 m に 2 層の八角の展望台・290 m に小さな展望台・250 m と 330 m の台にマイクロ波の円筒のアンテナ。
// 380 m から上は円筒のマストとパネルアンテナの段。高光度の航空障害灯を付けるので赤白には塗らず、鉄骨は下から照らされた白銀。
// k = 実寸からゲームの単位への縦の倍率 (横は kx)
void RadioTower(City& c, Mesh& m, float X, float Z, float k)
{
    const float kx = k * 1.25f; // 横の倍率 (街の横の縮尺 3 に合わせる・縦は k)
    const float G = c.ground;
    const float Hl = 380.0f, Plat = 70.0f, Deck = 200.0f;
    // 半幅。上の 6 割が船の幅ほどの棒にならないよう、細り方をゆるめにする (展望台の高さで根元の 35 %)
    auto W = [](float h) { return 3.5f + 37.0f * expf(-h / 160.0f); };
    static const uint8_t steel[4] = { 198, 210, 228, 1 }, mast[4] = { 182, 190, 204, 1 }, radome[4] = { 214, 214, 218, 1 };
    auto BandCol = [&](float) -> const uint8_t* { return steel; };
    const float sx[4] = { -1, 1, 1, -1 }, sz[4] = { -1, -1, 1, 1 };
    auto Pt = [&](int j, float h, float f, float* o) { float w = W(h) * f; o[0] = X + sx[j] * w * kx; o[1] = G + h * k; o[2] = Z + sz[j] * w * kx; };
    auto B = [&](const float* a, const float* b, float r) { Beam(m, a, b, r * kx, BandCol(((a[1] + b[1]) * 0.5f - G) / k)); };
    // 段の高さ: 面の幅に合わせた格間 (下は大きく上は細かく)。台と展望台の高さは段の境にそろえる
    std::vector<float> hs;
    for (float h = 0; h < Hl - 3.0f;)
    {
        hs.push_back(h);
        float st = 1.3f * W(h); st = st < 7 ? 7 : (st > 45 ? 45 : st);
        float nh = h + st;
        static const float marks[] = { Plat, Deck, 250.0f, 290.0f, 330.0f };
        for (float mk : marks) if (h < mk - 3.0f && nh > mk - 3.0f) { nh = mk; break; }
        h = nh;
    }
    hs.push_back(Hl);
    for (size_t i = 0; i + 1 < hs.size(); i++)
    {
        float h0 = hs[i], h1 = hs[i + 1], w0 = W(h0);
        float rl = 0.6f + 0.035f * w0;
        const float Col = 0.16f; // 角柱の脚の幅 (半幅に対する割合)
        for (int j = 0; j < 4; j++)
        {
            float a[3], b[3];
            Pt(j, h0, 1, a); Pt(j, h1, 1, b);
            float rc = rl * 0.7f;
            if (w0 > 14.0f)
            {
                // 角柱の脚: 外の角・面に沿って内へ寄せた 2 本・対角の内の 4 本の弦材。柱の 4 面を綴り材のジグザグでつなぐ。
                // 2 本だけだと正面から離れた細い 2 本の線に見え、いちばん太いはずの根元の脚が上の脚より細く見える
                float ch[4][2][3];
                for (int s = 0; s < 4; s++)
                    for (int e = 0; e < 2; e++)
                    {
                        float h = e ? h1 : h0, w = W(h) * kx, d = Col * W(h) * kx;
                        float ix = (s == 1 || s == 3) ? 1.0f : 0.0f, iz = (s == 2 || s == 3) ? 1.0f : 0.0f;
                        ch[s][e][0] = X + sx[j] * (w - d * ix); ch[s][e][1] = G + h * k; ch[s][e][2] = Z + sz[j] * (w - d * iz);
                    }
                for (int s = 0; s < 4; s++) B(ch[s][0], ch[s][1], s == 0 ? rc : rc * 0.85f);
                // 柱の面 = 隣り合う弦材の組 (外-x 寄せ・外-z 寄せ・x 寄せ-内・z 寄せ-内)
                static const int fp[4][2] = { { 0, 1 }, { 0, 2 }, { 1, 3 }, { 2, 3 } };
                float seg = (h1 - h0) * k, dw = Col * w0 * kx;
                int lace = (int)(seg / (dw * 1.6f) + 0.5f); lace = lace < 3 ? 3 : (lace > 10 ? 10 : lace);
                for (int f = 0; f < 4; f++)
                {
                    const float (*p)[3] = ch[fp[f][0]], (*q)[3] = ch[fp[f][1]];
                    for (int z = 0; z < lace; z++)
                    {
                        float t0 = (float)z / lace, t1 = (float)(z + 1) / lace, p0[3], p1[3];
                        const float (*u)[3] = (z & 1) ? q : p, (*v)[3] = (z & 1) ? p : q;
                        for (int e = 0; e < 3; e++) { p0[e] = u[0][e] + (u[1][e] - u[0][e]) * t0; p1[e] = v[0][e] + (v[1][e] - v[0][e]) * t1; }
                        B(p0, p1, 0.28f);
                    }
                }
            }
            else B(a, b, rl);
            if (h1 <= Plat)
            {
                // 門の中は脚だけに当たる (斜めの脚を 3 つの箱で包む・箱は角柱の真ん中の線に沿う)
                float ca[3], cb[3];
                Pt(j, h0, 1 - Col * 0.5f, ca); Pt(j, h1, 1 - Col * 0.5f, cb);
                for (int q = 0; q < 3; q++)
                {
                    float pa[3], pb[3];
                    for (int e = 0; e < 3; e++) { pa[e] = ca[e] + (cb[e] - ca[e]) * q / 3.0f; pb[e] = ca[e] + (cb[e] - ca[e]) * (q + 1) / 3.0f; }
                    AddBeamBox(c, pa, pb, (Col * 0.75f * w0 + rc + 1.0f) * kx);
                }
            }
        }
        if (h1 > Plat) AddBox(c, X - w0 * 0.85f * kx, Z - w0 * 0.85f * kx, X + w0 * 0.85f * kx, Z + w0 * 0.85f * kx, G + h0 * k, G + h1 * k, -1);
        if (h0 < Plat) continue; // 門: 面は開いたまま
        for (int j = 0; j < 4; j++)
        {
            int jn = (j + 1) & 3;
            float a[3], b[3], an[3], bn[3];
            Pt(j, h0, 1, a); Pt(j, h1, 1, b); Pt(jn, h0, 1, an); Pt(jn, h1, 1, bn);
            B(a, an, 0.3f + 0.014f * w0);
            float rd = 0.3f + 0.014f * w0;
            B(a, bn, rd); B(an, b, rd);
            // 広い面は格間を n 列 × rows 段の小さな X で割る (升はほぼ正方形)。段の境に横材
            int n = (int)(2.0f * w0 / 11.0f + 0.5f); n = n > 6 ? 6 : n;
            if (n >= 2)
            {
                int rows = (int)((h1 - h0) * k / (2.0f * w0 * kx / n) + 0.5f); rows = rows < 1 ? 1 : (rows > 4 ? 4 : rows);
                float rs = 0.14f + 0.006f * w0;
                auto F = [&](float u, float v, float* o)
                {
                    for (int e = 0; e < 3; e++)
                    {
                        float lo = a[e] + (an[e] - a[e]) * u, hi = b[e] + (bn[e] - b[e]) * u;
                        o[e] = lo + (hi - lo) * v;
                    }
                };
                for (int r = 0; r < rows; r++)
                {
                    float v0 = (float)r / rows, v1 = (float)(r + 1) / rows;
                    if (r > 0) { float p[3], q[3]; F(0, v0, p); F(1, v0, q); B(p, q, rs * 1.15f); }
                    for (int cI = 0; cI < n; cI++)
                    {
                        float u0 = (float)cI / n, u1 = (float)(cI + 1) / n, p00[3], p11[3], p10[3], p01[3];
                        F(u0, v0, p00); F(u1, v1, p11); F(u1, v0, p10); F(u0, v1, p01);
                        B(p00, p11, rs); B(p10, p01, rs);
                    }
                }
            }
            else if (w0 > 5.0f)
            {
                // 副材で割らない細い面: 交点から両脚の中ほどへ渡す補剛材 (菱形)
                float cp[3], ma[3], mb[3];
                for (int e = 0; e < 3; e++) { cp[e] = (a[e] + b[e] + an[e] + bn[e]) * 0.25f; ma[e] = (a[e] + b[e]) * 0.5f; mb[e] = (an[e] + bn[e]) * 0.5f; }
                B(cp, ma, 0.15f); B(cp, mb, 0.15f);
            }
        }
        if (i % 3 == 0)
        {
            float p0[3], p2[3], p1[3], p3[3];
            Pt(0, h0, 1, p0); Pt(2, h0, 1, p2); Pt(1, h0, 1, p1); Pt(3, h0, 1, p3);
            B(p0, p2, 0.25f); B(p1, p3, 0.25f);
        }
    }
    // 円柱と八角柱 (Sides 面・rot = 最初の面の向き)。側面は傾きのぶん法線を上下へ寄せる
    auto Cyl = [&](float r0, float r1, float h0, float h1, int sides, float rot, int mat, const uint8_t* col, bool capTop, bool capBot)
    {
        float vs = mat == MDeck ? 7.6f / (h1 - h0) : k; // 展望台の窓は 1 層 = 2 段の窓
        float slope = (r0 - r1) / (h1 - h0);
        for (int s = 0; s < sides; s++)
        {
            float t0 = rot + 6.2831853f * s / sides, t1 = rot + 6.2831853f * (s + 1) / sides, tm = (t0 + t1) * 0.5f;
            float a[3] = { X + cosf(t0) * r0 * kx, G + h0 * k, Z + sinf(t0) * r0 * kx };
            float b[3] = { X + cosf(t1) * r0 * kx, G + h0 * k, Z + sinf(t1) * r0 * kx };
            float d[3] = { X + cosf(t1) * r1 * kx, G + h1 * k, Z + sinf(t1) * r1 * kx };
            float e[3] = { X + cosf(t0) * r1 * kx, G + h1 * k, Z + sinf(t0) * r1 * kx };
            float nl = sqrtf(1 + slope * slope);
            float n[3] = { cosf(tm) / nl, slope / nl, sinf(tm) / nl };
            float arc = 2.0f * r0 * sinf(3.14159265f / sides);
            Quad(m, a, b, d, e, n, mat, col, arc * vs * s, 0, arc * vs * (s + 1), (h1 - h0) * vs);
            float uv0[2] = { 0, 0 };
            if (capTop)
            {
                float ctr[3] = { X, G + h1 * k, Z }, up[3] = { 0, 1, 0 };
                Tri(m, ctr, e, d, up, mat == MDeck ? MRoof : mat, col, uv0, uv0, uv0);
            }
            if (capBot)
            {
                float ctr[3] = { X, G + h0 * k, Z }, dn[3] = { 0, -1, 0 };
                Tri(m, ctr, a, b, dn, mat == MDeck ? MRoof : mat, col, uv0, uv0, uv0);
            }
        }
        float rr = (r0 > r1 ? r0 : r1) * kx;
        AddBox(c, X - rr, Z - rr, X + rr, Z + rr, G + h0 * k, G + h1 * k, -1);
    };
    // 横向きの円筒 (マイクロ波のアンテナ: 白い覆いの付いた太鼓)。中心 p・水平の向き (dx, dz)
    auto Drum = [&](const float* p, float dx, float dz, float r, float len)
    {
        const int Sides = 12;
        float u[3] = { -dz, 0, dx }, up[3] = { 0, 1, 0 };
        float f[3] = { p[0] + dx * len * 0.5f * kx, p[1], p[2] + dz * len * 0.5f * kx }, bk[3] = { p[0] - dx * len * 0.5f * kx, p[1], p[2] - dz * len * 0.5f * kx };
        float uv0[2] = { 0, 0 };
        float fn[3] = { dx, 0, dz }, bn[3] = { -dx, 0, -dz };
        for (int s = 0; s < Sides; s++)
        {
            float t0 = 6.2831853f * s / Sides, t1 = 6.2831853f * (s + 1) / Sides, tm = (t0 + t1) * 0.5f;
            float o0[3], o1[3], n[3];
            for (int e = 0; e < 3; e++)
            {
                o0[e] = (u[e] * cosf(t0) + up[e] * sinf(t0)) * r * kx;
                o1[e] = (u[e] * cosf(t1) + up[e] * sinf(t1)) * r * kx;
                n[e] = u[e] * cosf(tm) + up[e] * sinf(tm);
            }
            float a[3] = { bk[0] + o0[0], bk[1] + o0[1], bk[2] + o0[2] }, b[3] = { bk[0] + o1[0], bk[1] + o1[1], bk[2] + o1[2] };
            float d[3] = { f[0] + o1[0], f[1] + o1[1], f[2] + o1[2] }, e[3] = { f[0] + o0[0], f[1] + o0[1], f[2] + o0[2] };
            Quad(m, a, b, d, e, n, MBeam, radome, 0, 0, 1, 1);
            Tri(m, f, e, d, fn, MBeam, radome, uv0, uv0, uv0);
            Tri(m, bk, b, a, bn, MBeam, radome, uv0, uv0, uv0);
        }
    };
    // 足元: 脚ごとの台座と小さな建物 (入口と券売所)
    {
        uint8_t hall[4] = { 141, FacG(FShopHouse), 140, 3 };
        uint8_t conc[4] = { 90, 0, 0, 0 };
        for (int j = 0; j < 4; j++)
        {
            float cx = X + sx[j] * W(0) * kx, cz = Z + sz[j] * W(0) * kx;
            Box(m, cx - 5 * kx, cz - 5 * kx, cx + 5 * kx, cz + 5 * kx, G, G + 4 * k, G, MRoad, MRoad, conc);
            // 入口の建物は面の真ん中の内側 (脚の外の角へ置くと足元の公園からはみ出す)
            float dx = j == 0 ? 0.0f : (j == 1 ? 1.0f : (j == 2 ? 0.0f : -1.0f)), dz = j == 0 ? -1.0f : (j == 2 ? 1.0f : 0.0f);
            float rr = (W(0) - 9.0f) * kx, hw = 7.0f * kx, hd = 4.5f * kx;
            float ox = X + dx * rr, oz = Z + dz * rr;
            float ex = dx != 0 ? hd : hw, ez = dx != 0 ? hw : hd;
            Box(m, ox - ex, oz - ez, ox + ex, oz + ez, G, G + 8 * k, G, MWall, MRoof, hall);
            AddBox(c, ox - ex, oz - ez, ox + ex, oz + ez, G, G + 8 * k, -1);
        }
    }
    // 第一の台 (70 m): 鉄骨の床板と手すり
    {
        float w = W(Plat) * 1.02f * kx;
        SlabBox(m, X - w, Z - w, X + w, Z + w, G + (Plat - 4) * k, G + Plat * k, G, MBeam, BandCol(Plat - 1));
        AddBox(c, X - w, Z - w, X + w, Z + w, G + (Plat - 4) * k, G + Plat * k, -1);
        for (int j = 0; j < 4; j++)
        {
            int jn = (j + 1) & 3;
            float a[3] = { X + sx[j] * w, G + (Plat + 1.1f) * k, Z + sz[j] * w }, b[3] = { X + sx[jn] * w, G + (Plat + 1.1f) * k, Z + sz[jn] * w };
            B(a, b, 0.12f);
        }
    }
    // エレベーターの芯 (第一の台から展望台の下まで)
    uint8_t core[4] = { 77, 0, 0, 0 };
    Cyl(4.2f, 4.2f, Plat, Deck - 8, 12, 0, MRoad, core, false, false);
    // 展望台 (200 m): 下の受け・2 層の八角のガラス・それぞれの屋根の縁 (格子の角 (半幅 × √2 ≈ 20) を包む大きさ)
    uint8_t glass[4] = { 91, FacG(FCurtain), 255, 0 };
    uint8_t roofc[4] = { 60, 0, 0, 0 };
    const float oct = 3.14159265f / 8;
    Cyl(16, 26, Deck - 8, Deck - 1, 8, oct, MRoad, core, false, true);
    Cyl(26, 26, Deck - 1, Deck + 8, 8, oct, MDeck, glass, false, false);
    Cyl(26.8f, 26.8f, Deck + 8, Deck + 9.5f, 8, oct, MRoof, roofc, true, true);
    Cyl(21.5f, 21.5f, Deck + 9.5f, Deck + 16.5f, 8, oct, MDeck, glass, false, false);
    Cyl(22.5f, 19.5f, Deck + 16.5f, Deck + 19, 8, oct, MRoof, roofc, true, false);
    // 小さな展望台 (290 m・格子の角 ≈ 13.4 を包む)
    Cyl(9, 15, 285, 290, 8, oct, MRoad, core, false, true);
    Cyl(15, 15, 290, 296, 8, oct, MDeck, glass, false, false);
    Cyl(15.6f, 13.5f, 296, 297.5f, 8, oct, MRoof, roofc, true, false);
    // マイクロ波の台 (250 m・330 m): 格子の外へ張り出した床と、四方を向く円筒のアンテナ
    for (int lv = 0; lv < 2; lv++)
    {
        float h = lv == 0 ? 250.0f : 330.0f;
        float w = (W(h) + 3.0f) * kx;
        SlabBox(m, X - w, Z - w, X + w, Z + w, G + (h - 1.2f) * k, G + h * k, G, MBeam, BandCol(h - 1));
        AddBox(c, X - w, Z - w, X + w, Z + w, G + (h - 1.2f) * k, G + (h + 6) * k, -1);
        float r = lv == 0 ? 2.3f : 1.6f, len = lv == 0 ? 1.7f : 1.2f;
        int per = lv == 0 ? 2 : 1;
        for (int j = 0; j < 4; j++)
            for (int q = 0; q < per; q++)
            {
                // 面の向き (0 = -z・1 = +x・2 = +z・3 = -x) に少しずつ振る
                float th = -1.5707963f + 1.5707963f * j + (per == 2 ? (q ? 0.3f : -0.25f) : 0.15f * (j - 1.5f));
                float dx = cosf(th), dz = sinf(th);
                float along = per == 2 ? (q ? 0.45f : -0.45f) * W(h) : 0;
                float p[3] = { X + dx * (W(h) + 1.4f) * kx - dz * along * kx, G + (h + r + 0.4f) * k, Z + dz * (W(h) + 1.4f) * kx + dx * along * kx };
                Drum(p, dx, dz, r, len);
                float foot[3] = { p[0], G + h * k, p[2] };
                B(foot, p, 0.15f);
            }
    }
    // 格子のてっぺんの台 (380 m)
    {
        float w = (W(Hl) + 1.5f) * kx;
        SlabBox(m, X - w, Z - w, X + w, Z + w, G + (Hl - 1.5f) * k, G + Hl * k, G, MBeam, steel);
    }
    // マスト: 10 m ごとの継ぎ目 (継ぎ手ごとに少し明るさが違う)・途中に細くなる段・最後は細い避雷の竿
    for (int s = 0; s < 14; s++)
    {
        float h0 = Hl + s * 10.0f, h1 = h0 + 10.0f;
        float r = h0 < 470 ? 2.6f : 1.7f;
        Cyl(r, r, h0, h1, 10, 0, MBeam, (s & 1) ? steel : mast, s == 8 || s == 13, false);
    }
    {
        float a[3] = { X, G + 520 * k, Z }, b[3] = { X, G + 545 * k, Z };
        Beam(m, a, b, 0.45f * kx, steel);
        AddBeamBox(c, a, b, 0.6f * kx);
    }
    // パネルアンテナ: 3 段 × 8 枚 (392〜425 m)
    for (int t = 0; t < 3; t++)
        for (int s = 0; s < 8; s++)
        {
            float th = 6.2831853f * s / 8 + t * 0.2f;
            float cx = X + cosf(th) * 3.4f * kx, cz = Z + sinf(th) * 3.4f * kx;
            float d[2] = { -sinf(th), cosf(th) };
            float y0 = G + (392 + t * 11.5f) * k;
            OBoxMesh(m, cx, cz, d, 0.75f * kx, 0.25f * kx, y0, y0 + 8.5f * k, MBeam, radome);
        }
    // 航空障害灯: てっぺん・マストの段・格子のてっぺんの四隅・台と展望台・中ほどの脚
    Lamp(*c.lampMesh, X, G + 546 * k, Z, 4.2f, 255, 30, 22, 1, 0);
    for (int s = 0; s < 3; s++)
    {
        float th = 6.2831853f * s / 3 + 0.4f;
        Lamp(*c.lampMesh, X + cosf(th) * 2.3f * kx, G + 471 * k, Z + sinf(th) * 2.3f * kx, 3.0f, 255, 30, 22, 1, 0);
    }
    for (int j = 0; j < 4; j++)
    {
        float hs4[4] = { Hl + 0.6f, 330.6f, 250.6f, Plat + 0.6f };
        for (float h : hs4)
        {
            float w = (W(h) + (h == 330.6f || h == 250.6f ? 3.0f : 0.5f)) * kx;
            Lamp(*c.lampMesh, X + sx[j] * w, G + h * k, Z + sz[j] * w, 2.8f, 255, 30, 22, 1, 0);
        }
        float hm = 135.0f;
        Lamp(*c.lampMesh, X + sx[j] * (W(hm) + 0.8f) * kx, G + hm * k, Z + sz[j] * (W(hm) + 0.8f) * kx, 2.6f, 255, 30, 22, 1, 0);
    }
    for (int s = 0; s < 8; s++)
    {
        float th = oct + 6.2831853f * s / 8;
        Lamp(*c.lampMesh, X + cosf(th) * 22.6f * kx, G + (Deck + 19.3f) * k, Z + sinf(th) * 22.6f * kx, 2.4f, 255, 30, 22, 1, 0);
        if (s % 2 == 0) Lamp(*c.lampMesh, X + cosf(th) * 15.2f * kx, G + 297.8f * k, Z + sinf(th) * 15.2f * kx, 2.2f, 255, 30, 22, 1, 0);
    }
}

// 屋上の物の箱 (向き d・半幅 hl × hw・窓の無い壁と屋根)
void OPropBox(Mesh& m, float cx, float cz, const float* d, float hl, float hw, float y0, float y1, const uint8_t* col)
{
    float n[2] = { -d[1], d[0] };
    float P[4][2];
    for (int k = 0; k < 4; k++)
    {
        float su = (k == 0 || k == 3) ? -1.0f : 1.0f, sv = (k < 2) ? -1.0f : 1.0f;
        P[k][0] = cx + d[0] * hl * su + n[0] * hw * sv; P[k][1] = cz + d[1] * hl * su + n[1] * hw * sv;
    }
    for (int k = 0; k < 4; k++)
    {
        int k1 = (k + 1) & 3;
        float ex = P[k1][0] - P[k][0], ez = P[k1][1] - P[k][1], el = sqrtf(ex * ex + ez * ez);
        if (el < 1e-4f) continue;
        float fn[3] = { ez / el, 0, -ex / el };
        float mx = (P[k][0] + P[k1][0]) * 0.5f - cx, mz = (P[k][1] + P[k1][1]) * 0.5f - cz;
        if (fn[0] * mx + fn[2] * mz < 0) { fn[0] = -fn[0]; fn[2] = -fn[2]; }
        float a[3] = { P[k][0], y0, P[k][1] }, b[3] = { P[k1][0], y0, P[k1][1] }, cc[3] = { P[k1][0], y1, P[k1][1] }, dd[3] = { P[k][0], y1, P[k][1] };
        Quad(m, a, b, cc, dd, fn, MWall, col, 0, 0, el, y1 - y0, 1);
    }
    float up[3] = { 0, 1, 0 };
    float a[3] = { P[0][0], y1, P[0][1] }, b[3] = { P[1][0], y1, P[1][1] }, cc[3] = { P[2][0], y1, P[2][1] }, dd[3] = { P[3][0], y1, P[3][1] };
    Quad(m, a, b, cc, dd, up, MRoof, col, a[0], a[2], cc[0], cc[2]);
}

// 屋上の円筒 (水槽・冷却塔)。側面は窓の無い壁・上は屋根
void PropCyl(Mesh& m, float cx, float cz, float r0, float r1, float y0, float y1, int sides, const uint8_t* col)
{
    float slope = (r0 - r1) / fmaxf(y1 - y0, 1e-3f), nl = sqrtf(1 + slope * slope);
    float uv0[2] = { 0, 0 }, up[3] = { 0, 1, 0 };
    for (int s = 0; s < sides; s++)
    {
        float t0 = 6.2831853f * s / sides, t1 = 6.2831853f * (s + 1) / sides, tm = (t0 + t1) * 0.5f;
        float a[3] = { cx + cosf(t0) * r0, y0, cz + sinf(t0) * r0 }, b[3] = { cx + cosf(t1) * r0, y0, cz + sinf(t1) * r0 };
        float d[3] = { cx + cosf(t1) * r1, y1, cz + sinf(t1) * r1 }, e[3] = { cx + cosf(t0) * r1, y1, cz + sinf(t0) * r1 };
        float n[3] = { cosf(tm) / nl, slope / nl, sinf(tm) / nl };
        float arc = 2.0f * r0 * sinf(3.14159265f / sides);
        Quad(m, a, b, d, e, n, MWall, col, arc * s, 0, arc * (s + 1), y1 - y0, 1);
        float ctr[3] = { cx, y1, cz };
        Tri(m, ctr, e, d, up, MRoof, col, uv0, uv0, uv0);
    }
}

// ---- 街の小物 (街灯・街路樹・自販機・公園の木とベンチと灯・駐車場の車) ----
// 飛ぶ場の周り (PropR) だけに置き、PropCell の升ごとの網目に分ける。升の網目は C# が船から近い升だけ描く (遠くでは画素より小さい)。
// 灯の板は升ごとの別の網目 (種類 3) に入れ、形より遠くまで描く (夜の街で遠くから見えるのは形より光)。
// 置き場所は地面の区分を細かい升に写した表から決める (歩道・公園・駐車場)。当たりの箱は持たない (船は抜ける)
const float PropR = 2400.0f, PropCell = 400.0f;
const int PropN = 12;                // 升の数 (片側)・PropN × PropCell = 2 × PropR
const float GC = 3.0f;               // 地面の区分を写す升の大きさ
const float PH = RH, PS = 2.0f;      // 小物の高さの倍率 (背の高い物は街と同じ・小さな物は少し高めにして平たく見せない)

// 区分の升の表 (区分 + 1・0 = 地面の面が無い)。重なる面は番号の大きい区分が上に見える (シェーダが寄せる順) ので大きい方を残す
struct GroundGrid
{
    int n = 0;
    float org = 0;
    std::vector<uint8_t> v;
    int At(float x, float z) const
    {
        int i = (int)floorf((x - org) / GC), j = (int)floorf((z - org) / GC);
        if (i < 0 || j < 0 || i >= n || j >= n) return 0;
        return v[(size_t)j * n + i];
    }
    // 三角を升へ塗る。行ごとに三角と交わる x の範囲だけをなめる (細長い三角の外接矩形を全部なめない)
    void Fill(const float* a, const float* b, const float* cc, uint8_t val)
    {
        float z0 = fminf(a[2], fminf(b[2], cc[2])), z1 = fmaxf(a[2], fmaxf(b[2], cc[2]));
        int j0 = (int)floorf((z0 - org) / GC), j1 = (int)floorf((z1 - org) / GC);
        if (j1 < 0 || j0 >= n) return;
        j0 = j0 < 0 ? 0 : j0; j1 = j1 >= n ? n - 1 : j1;
        const float* P[3] = { a, b, cc };
        for (int j = j0; j <= j1; j++)
        {
            float pz = org + (j + 0.5f) * GC, lo = 1e30f, hi = -1e30f;
            for (int e = 0; e < 3; e++)
            {
                const float* p = P[e]; const float* q = P[(e + 1) % 3];
                if ((p[2] <= pz && q[2] > pz) || (q[2] <= pz && p[2] > pz))
                {
                    float x = p[0] + (pz - p[2]) / (q[2] - p[2]) * (q[0] - p[0]);
                    lo = fminf(lo, x); hi = fmaxf(hi, x);
                }
            }
            if (hi < lo) continue;
            // 升の中心が [lo, hi] に入る升
            int i0 = (int)ceilf((lo - org) / GC - 0.5f), i1 = (int)floorf((hi - org) / GC - 0.5f);
            i0 = i0 < 0 ? 0 : i0; i1 = i1 >= n ? n - 1 : i1;
            uint8_t* row = &v[(size_t)j * n];
            for (int i = i0; i <= i1; i++)
                if (val > row[i]) row[i] = val;
        }
    }
};

inline float Frac(float x) { return x - floorf(x); }
// シェーダの Hash12 と同じ式 (地面の街灯の光の溜まりと同じ所に柱を立てる)
inline float Hash12f(float px, float py)
{
    float qx = Frac(px * 0.1031f), qy = Frac(py * 0.1031f), qz = qx;
    float d = qx * (qy + 33.33f) + qy * (qz + 33.33f) + qz * (qx + 33.33f);
    qx += d; qy += d; qz += d;
    return Frac((qx + qy) * qz);
}

struct Props
{
    City* c;
    const GroundGrid* g;
    int geo[PropN * PropN], lamp[PropN * PropN];
    int Slot(float x, float z) const
    {
        int i = (int)floorf((x + PropR) / PropCell), j = (int)floorf((z + PropR) / PropCell);
        if (i < 0 || j < 0 || i >= PropN || j >= PropN) return -1;
        return j * PropN + i;
    }
    Mesh* Geo(float x, float z)
    {
        int s = Slot(x, z);
        if (s < 0) return nullptr;
        if (geo[s] < 0) { c->mesh.emplace_back(); geo[s] = (int)c->mesh.size() - 1; c->mesh.back().kind = 2; }
        Mesh& m = c->mesh[geo[s]];
        return m.v.size() + 400 > (size_t)ChunkCap ? nullptr : &m;
    }
    Mesh* Lamps(float x, float z)
    {
        int s = Slot(x, z);
        if (s < 0) return nullptr;
        if (lamp[s] < 0) { c->mesh.emplace_back(); lamp[s] = (int)c->mesh.size() - 1; c->mesh.back().kind = 3; }
        Mesh& m = c->mesh[lamp[s]];
        return m.v.size() + 4 > (size_t)ChunkCap ? nullptr : &m;
    }
    bool Is(float x, float z, int cls) const { return g->At(x, z) == cls + 1; }
    bool IsRoad(float x, float z) const { int v = g->At(x, z) - 1; return v == GRoad || v == GRoad1 || v == GCross; }
};

// 小物の面: 材質 6・uv = 電波塔からの位置 (シェーダが地面の街灯の溜まりと同じ光を当てる)・色 a = 自ら光る強さ
void PQuad(Mesh& m, const float* a, const float* b, const float* cc, const float* d, const float* n, const uint8_t* col)
{
    int base = (int)m.v.size();
    const float* ps[4] = { a, b, cc, d };
    for (int k = 0; k < 4; k++)
    {
        V vx;
        memcpy(vx.p, ps[k], 12);
        vx.n[0] = Sn(n[0]); vx.n[1] = Sn(n[1]); vx.n[2] = Sn(n[2]); vx.n[3] = (int8_t)MProp;
        memcpy(vx.c, col, 4);
        vx.uv[0] = ps[k][0] - TowerX; vx.uv[1] = ps[k][2] - TowerZ;
        vx.k[0] = vx.k[1] = vx.k[2] = vx.k[3] = 0;
        m.v.push_back(vx);
        Grow(m, ps[k]);
    }
    float e1[3] = { b[0] - a[0], b[1] - a[1], b[2] - a[2] }, e2[3] = { cc[0] - a[0], cc[1] - a[1], cc[2] - a[2] };
    float cx = e1[1] * e2[2] - e1[2] * e2[1], cy = e1[2] * e2[0] - e1[0] * e2[2], cz = e1[0] * e2[1] - e1[1] * e2[0];
    bool fwd = cx * n[0] + cy * n[1] + cz * n[2] > 0;
    int32_t t[6] = { base, base + 1, base + 2, base, base + 2, base + 3 };
    if (!fwd) { t[1] = base + 2; t[2] = base + 1; t[4] = base + 3; t[5] = base + 2; }
    m.i.insert(m.i.end(), t, t + 6);
}

// 向きの付いた箱 (中心 cx cz・向き (dx, dz) に沿って半長 hl・横に半幅 hw・底は描かない)。front = 前 (+d) の面だけの色 (null = 同じ)
void PBox(Mesh& m, float cx, float cz, float dx, float dz, float hl, float hw, float y0, float y1, const uint8_t* col, const uint8_t* front = nullptr, bool top = true)
{
    float nx = -dz, nz = dx;
    float P[4][2];
    for (int k = 0; k < 4; k++)
    {
        float su = (k == 0 || k == 3) ? -1.0f : 1.0f, sv = (k < 2) ? -1.0f : 1.0f;
        P[k][0] = cx + dx * hl * su + nx * hw * sv; P[k][1] = cz + dz * hl * su + nz * hw * sv;
    }
    for (int k = 0; k < 4; k++)
    {
        int k1 = (k + 1) & 3;
        float ex = P[k1][0] - P[k][0], ez = P[k1][1] - P[k][1], el = sqrtf(ex * ex + ez * ez);
        if (el < 1e-5f) continue;
        float fn[3] = { ez / el, 0, -ex / el };
        float mx = (P[k][0] + P[k1][0]) * 0.5f - cx, mz = (P[k][1] + P[k1][1]) * 0.5f - cz;
        if (fn[0] * mx + fn[2] * mz < 0) { fn[0] = -fn[0]; fn[2] = -fn[2]; }
        float a[3] = { P[k][0], y0, P[k][1] }, b[3] = { P[k1][0], y0, P[k1][1] }, cc[3] = { P[k1][0], y1, P[k1][1] }, dd[3] = { P[k][0], y1, P[k][1] };
        bool isFront = front && fn[0] * dx + fn[2] * dz > 0.7f;
        PQuad(m, a, b, cc, dd, fn, isFront ? front : col);
    }
    if (!top) return;
    float up[3] = { 0, 1, 0 };
    float a[3] = { P[0][0], y1, P[0][1] }, b[3] = { P[1][0], y1, P[1][1] }, cc[3] = { P[2][0], y1, P[2][1] }, dd[3] = { P[3][0], y1, P[3][1] };
    PQuad(m, a, b, cc, dd, up, col);
}

// 角錐台 (木の葉の塊・sides 面)。上の半径 0 で尖る。上と下の面は描かない (下から見上げる位置へは飛べない)
void PCone(Mesh& m, float cx, float cz, float r0, float r1, float y0, float y1, int sides, float rot, const uint8_t* col)
{
    float slope = (r0 - r1) / fmaxf(y1 - y0, 1e-3f), nl = sqrtf(1 + slope * slope);
    for (int s = 0; s < sides; s++)
    {
        float t0 = rot + 6.2831853f * s / sides, t1 = rot + 6.2831853f * (s + 1) / sides, tm = (t0 + t1) * 0.5f;
        float a[3] = { cx + cosf(t0) * r0, y0, cz + sinf(t0) * r0 }, b[3] = { cx + cosf(t1) * r0, y0, cz + sinf(t1) * r0 };
        float d[3] = { cx + cosf(t1) * r1, y1, cz + sinf(t1) * r1 }, e[3] = { cx + cosf(t0) * r1, y1, cz + sinf(t0) * r1 };
        float n[3] = { cosf(tm) / nl, slope / nl, sinf(tm) / nl };
        PQuad(m, a, b, d, e, n, col);
    }
}

// 道へ向かう向き (近くに車道があれば、その向きの単位ベクトル)。無ければ false
bool RoadDir(const Props& pr, float x, float z, float reach, float& dx, float& dz)
{
    float best = 1e9f;
    for (int k = 0; k < 16; k++)
    {
        float a = k * (6.2831853f / 16.0f), ux = cosf(a), uz = sinf(a);
        for (float r = GC; r <= reach; r += GC)
            if (pr.IsRoad(x + ux * r, z + uz * r)) { if (r < best) { best = r; dx = ux; dz = uz; } break; }
    }
    return best < 1e8f;
}

// 区分 cls でない所までの向き (公園の縁・歩道の建物側)。一番近い向きの単位ベクトル
bool EdgeDir(const Props& pr, float x, float z, int cls, float reach, float& dx, float& dz, float& dist)
{
    dist = 1e9f;
    for (int k = 0; k < 16; k++)
    {
        float a = k * (6.2831853f / 16.0f), ux = cosf(a), uz = sinf(a);
        for (float r = GC; r <= reach; r += GC)
            if (!pr.Is(x + ux * r, z + uz * r, cls)) { if (r < dist) { dist = r; dx = ux; dz = uz; } break; }
    }
    return dist < 1e8f;
}

void Tree(Mesh& m, float x, float z, float G, float k, uint32_t h)
{
    float ht = (2.2f + 1.2f * U(H(h ^ 0x11))) * PH * k, cr = (1.6f + 0.8f * U(H(h ^ 0x22))) * RS * k;
    uint8_t trunk[4] = { 52, 38, 30, 0 };
    float g = U(H(h ^ 0x33));
    uint8_t leaf[4] = { (uint8_t)(16 + 10 * g), (uint8_t)(34 + 16 * g), (uint8_t)(18 + 6 * g), 0 };
    uint8_t leaf2[4] = { (uint8_t)(leaf[0] + 6), (uint8_t)(leaf[1] + 10), (uint8_t)(leaf[2] + 4), 0 };
    PBox(m, x, z, 1, 0, 0.18f * RS * k, 0.18f * RS * k, G, G + ht + 0.4f, trunk, nullptr, false);
    float rot = U(H(h ^ 0x44)) * 6.28f, top = G + ht + cr * 1.5f;
    // 葉の塊: 下へ広がる台 + 上へすぼまる錐 (4 面ずつ・継ぎ目で角を揃える)
    PCone(m, x, z, cr * 0.55f, cr, G + ht, G + ht + cr * 0.55f, 4, rot, leaf);
    PCone(m, x, z, cr, 0.0f, G + ht + cr * 0.55f, top, 4, rot, leaf2);
}

// 小物を置かない所: 化物の巣 (戦いが始まると巣の周りは瓦礫の平地になる・中心 0,0 の半径 380) と電波塔の脚の台の周り
inline bool PropFree(float x, float z)
{
    float tx = x - TowerX, tz = z - TowerZ;
    return x * x + z * z > 430.0f * 430.0f && tx * tx + tz * tz > 215.0f * 215.0f;
}

inline void PropNote(City& c, int k, float x, float z)
{
    if (c.propN[k]++ == 0) { c.propAt[k][0] = x; c.propAt[k][1] = z; }
}

// 地面の区分の表から小物を組む (BuildReal の地面を読んだ後)
void BuildProps(City& c, const GroundGrid& g)
{
    Props pr;
    pr.c = &c; pr.g = &g;
    for (int i = 0; i < PropN * PropN; i++) pr.geo[i] = pr.lamp[i] = -1;
    const float G = c.ground;
    // 1) 街灯: 地面のシェーダが光の溜まりを描く所 (32 ごとの升に 1 つ) のうち、歩道の上だけに柱を立て、腕を車道へ伸ばす
    for (float qz = -PropR - TowerZ; qz < PropR - TowerZ; qz += 32.0f)
        for (float qx = -PropR - TowerX; qx < PropR - TowerX; qx += 32.0f)
        {
            float cx = floorf(qx / 32.0f), cz = floorf(qz / 32.0f);
            if (Hash12f(cx * 1.37f + 2.1f, cz * 1.37f + 2.1f) > 0.6f) continue;
            float lx = (cx + 0.5f + (Hash12f(cx + 1.7f, cz + 1.7f) - 0.5f) * 0.6f) * 32.0f + TowerX;
            float lz = (cz + 0.5f + (Hash12f(cx + 9.3f, cz + 9.3f) - 0.5f) * 0.6f) * 32.0f + TowerZ;
            if (lx * lx + lz * lz > PropR * PropR || !PropFree(lx, lz) || !pr.Is(lx, lz, GWalk)) continue;
            Mesh* m = pr.Geo(lx, lz);
            if (!m) continue;
            float dx = 1, dz = 0;
            bool arm = RoadDir(pr, lx, lz, 15.0f, dx, dz);
            float y = G + GLift(GWalk), top = y + 8.0f * PH;
            uint8_t pole[4] = { 70, 70, 74, 0 }, headC[4] = { 40, 40, 44, 0 };
            PBox(*m, lx, lz, 1, 0, 0.14f * RS, 0.14f * RS, y, top, pole);
            float hx = lx, hz = lz;
            if (arm)
            {
                float L = 1.6f * RS;
                PBox(*m, lx + dx * L * 0.5f, lz + dz * L * 0.5f, dx, dz, L * 0.5f, 0.06f * RS, top - 0.25f, top, pole);
                hx = lx + dx * L; hz = lz + dz * L;
            }
            PBox(*m, hx, hz, dx, dz, 0.35f * RS, 0.16f * RS, top - 0.55f, top - 0.1f, headC);
            if (Mesh* lm = pr.Lamps(hx, hz)) Lamp(*lm, hx, top - 0.7f, hz, 2.4f, 255, 120, 62, 0, 0);
            PropNote(c, 0, lx, lz);
        }
    // 2) 街路樹: 車道に面した歩道に 22 ごと (街灯から離す・建物の際には植えない)
    for (float z = -PropR; z < PropR; z += 22.0f)
        for (float x = -PropR; x < PropR; x += 22.0f)
        {
            uint32_t h = H3((int)floorf(x / 22.0f), (int)floorf(z / 22.0f), 0x7EE5);
            if (U(h) > 0.55f) continue;
            float tx = x + 22.0f * U(H(h ^ 1)), tz = z + 22.0f * U(H(h ^ 2));
            if (tx * tx + tz * tz > PropR * PropR || !PropFree(tx, tz) || !pr.Is(tx, tz, GWalk)) continue;
            float dx, dz, ex, ez, ed;
            if (!RoadDir(pr, tx, tz, 9.0f, dx, dz)) continue;
            if (EdgeDir(pr, tx, tz, GWalk, 6.0f, ex, ez, ed) && ed < 4.0f && !pr.IsRoad(tx + ex * (ed + 1), tz + ez * (ed + 1))) continue;
            Mesh* m = pr.Geo(tx, tz);
            if (m) { Tree(*m, tx, tz, G + GLift(GWalk), 1.0f, h); PropNote(c, 1, tx, tz); }
        }
    // 3) 自販機: 建物の敷地に背を付けた歩道の際に 1〜3 台並ぶ。前面が白く光る (遠くでも点に見えるよう灯の板も小さく置く)
    for (float z = -PropR; z < PropR; z += 34.0f)
        for (float x = -PropR; x < PropR; x += 34.0f)
        {
            uint32_t h = H3((int)floorf(x / 34.0f), (int)floorf(z / 34.0f), 0xD21C);
            if (U(h) > 0.32f) continue;
            float vx = x + 34.0f * U(H(h ^ 1)), vz = z + 34.0f * U(H(h ^ 2));
            if (vx * vx + vz * vz > PropR * PropR || !PropFree(vx, vz) || !pr.Is(vx, vz, GWalk)) continue;
            // 背 (敷地) の向き: 歩道の外の一番近い所が敷地 (車道でない)
            float bx, bz, bd;
            if (!EdgeDir(pr, vx, vz, GWalk, 9.0f, bx, bz, bd)) continue;
            int back = g.At(vx + bx * (bd + 1.5f), vz + bz * (bd + 1.5f)) - 1;
            if (back != GLot && back != GVacant && back != GParking) continue;
            // 際に寄せる・前 = 背の逆・並ぶ向き = 際に沿う
            float fx = -bx, fz = -bz, sx = -fz, sz = fx;
            float hd = 0.38f * RS, hw = 0.5f * RS;
            float px = vx + bx * (bd - GC * 0.5f - hd), pz = vz + bz * (bd - GC * 0.5f - hd);
            int n = 1 + (int)(U(H(h ^ 3)) * 2.99f);
            Mesh* m = pr.Geo(px, pz);
            if (!m) continue;
            float y = G + GLift(GWalk);
            for (int k = 0; k < n; k++)
            {
                uint32_t hk = H(h ^ (0x100 + k));
                float o = (k - (n - 1) * 0.5f) * hw * 2.05f;
                float mx = px + sx * o, mz = pz + sz * o;
                float u = U(hk);
                // 箱の色 (白・赤・青・黒)・前面は飲み物の並ぶ明るい窓 (色 a = 光る強さ)
                uint8_t body[4] = { 200, 200, 204, 0 };
                if (u < 0.3f) { body[0] = 170; body[1] = 28; body[2] = 30; }
                else if (u < 0.5f) { body[0] = 30; body[1] = 70; body[2] = 160; }
                else if (u < 0.6f) { body[0] = 30; body[1] = 30; body[2] = 34; }
                uint8_t face[4] = { 235, 240, 255, 200 };
                if (U(H(hk ^ 7)) < 0.25f) { face[0] = 255; face[1] = 230; face[2] = 200; }
                PBox(*m, mx, mz, fx, fz, hd, hw, y, y + 1.83f * PS, body, face);
                PropNote(c, 2, mx, mz);
            }
            if (Mesh* lm = pr.Lamps(px, pz)) Lamp(*lm, px + fx * (hd + 0.6f), y + 1.1f * PS, pz + fz * (hd + 0.6f), 1.1f, 200, 220, 255, 0, 0);
        }
    // 4) 公園: 木立 (20 ごと)・縁の園路に沿ったベンチ (公園の内側を向く)・低い灯
    const float PG = 20.0f;
    for (float z = -PropR; z < PropR; z += PG)
        for (float x = -PropR; x < PropR; x += PG)
        {
            uint32_t h = H3((int)floorf(x / PG), (int)floorf(z / PG), 0xBA12);
            float px = x + PG * U(H(h ^ 1)), pz = z + PG * U(H(h ^ 2));
            if (px * px + pz * pz > PropR * PropR || !PropFree(px, pz) || !pr.Is(px, pz, GPark)) continue;
            float ex, ez, ed;
            EdgeDir(pr, px, pz, GPark, 14.0f, ex, ez, ed);
            float u = U(h);
            Mesh* m = pr.Geo(px, pz);
            if (!m) continue;
            float y = G + GLift(GPark);
            if (ed > 5.0f && ed < 13.0f && u < 0.3f)
            {
                // ベンチ: 公園の縁から内側へ 1 列入った所に、縁と平行に置き内側を向く
                float fx = -ex, fz = -ez, sx = -fz, sz = fx;
                uint8_t wood[4] = { 92, 58, 34, 0 }, iron[4] = { 34, 34, 38, 0 };
                float L = 0.9f * RS, D = 0.22f * RS;
                PBox(*m, px, pz, sx, sz, L, D, y + 0.40f * PS, y + 0.46f * PS, wood);                        // 座面
                PBox(*m, px - fx * D, pz - fz * D, sx, sz, L, 0.03f * RS, y + 0.5f * PS, y + 0.85f * PS, wood); // 背もたれ
                for (int s = -1; s <= 1; s += 2)
                    PBox(*m, px + sx * L * 0.85f * s, pz + sz * L * 0.85f * s, fx, fz, D, 0.04f * RS, y, y + 0.85f * PS, iron, nullptr, false); // 脚と肘掛け
                PropNote(c, 3, px, pz);
            }
            else if (ed > 4.0f && u < 0.37f)
            {
                // 園路の灯: 細い柱の上の丸い灯
                uint8_t pole[4] = { 46, 48, 50, 0 };
                float top = y + 4.0f * PH;
                PBox(*m, px, pz, 1, 0, 0.08f * RS, 0.08f * RS, y, top, pole);
                if (Mesh* lm = pr.Lamps(px, pz)) Lamp(*lm, px, top + 0.3f, pz, 1.3f, 255, 205, 160, 0, 0);
            }
            else if (u < 0.85f && ed > 2.5f)
            {
                Tree(*m, px, pz, y, 0.9f + 0.35f * U(H(h ^ 5)), h);
                PropNote(c, 4, px, pz);
            }
        }
    // 5) 平面駐車場の車: 地面の白線の区画 (横 7.5・奥 15) に合わせて、夜なので半分ほど
    for (float qz = -PropR - TowerZ; qz < PropR - TowerZ; qz += 15.0f)
        for (float qx = -PropR - TowerX; qx < PropR - TowerX; qx += 7.5f)
        {
            float sx = (floorf(qx / 7.5f) + 0.5f) * 7.5f, sz = (floorf(qz / 15.0f) + 0.425f) * 15.0f;
            float x = sx + TowerX, z = sz + TowerZ;
            if (x * x + z * z > PropR * PropR || !PropFree(x, z)) continue;
            uint32_t h = H3((int)floorf(qx / 7.5f), (int)floorf(qz / 15.0f), 0xCA25);
            if (U(h) > 0.45f) continue;
            const float hl = 2.2f * RS * 0.82f, hw = 0.85f * RS * 0.88f;
            if (!pr.Is(x, z - hl, GParking) || !pr.Is(x, z + hl, GParking) || !pr.Is(x - hw, z, GParking) || !pr.Is(x + hw, z, GParking)) continue;
            Mesh* m = pr.Geo(x, z);
            if (!m) continue;
            float u = U(H(h ^ 9));
            uint8_t body[4] = { 210, 210, 214, 0 };
            if (u < 0.22f) { body[0] = 24; body[1] = 24; body[2] = 28; }
            else if (u < 0.42f) { body[0] = 130; body[1] = 134; body[2] = 140; }
            else if (u < 0.52f) { body[0] = 140; body[1] = 26; body[2] = 26; }
            else if (u < 0.6f) { body[0] = 30; body[1] = 48; body[2] = 110; }
            uint8_t glass[4] = { 14, 16, 20, 0 };
            float fwd = U(H(h ^ 4)) < 0.5f ? 1.0f : -1.0f, y = G + GLift(GParking);
            PBox(*m, x, z, 0, fwd, hl, hw, y + 0.18f * PS, y + 0.8f * PS, body);
            PBox(*m, x, z - fwd * hl * 0.12f, 0, fwd, hl * 0.55f, hw * 0.88f, y + 0.8f * PS, y + 1.42f * PS, glass);
            PropNote(c, 5, x, z);
        }
}

bool BuildReal(City& c, const uint8_t* data, int32_t len)
{
    Rd r{ data, data + len };
    const uint8_t* magic = r.Take(4);
    uint32_t ver = r.Get<uint32_t>();
    if (!magic || memcmp(magic, "MRPC", 4) != 0 || (ver != 4 && ver != 5)) return false;
    r.Get<double>(); r.Get<double>();
    float half = r.Get<float>();
    uint32_t nb = r.Get<uint32_t>(), ng = r.Get<uint32_t>();
    if (!r.ok || !(half > 10 && half < 5000)) return false;
    float G = c.ground;
    Chunks ch; ch.c = &c;
    for (int k = 0; k < Tiles * Tiles; k++) ch.cur[k] = -1;
    // 地面の下敷き (敷地の色): 焼いた広さの外だけを囲む 4 枚 (中は敷地の面があり、川の所は穴になっている)
    float sx0 = TowerX - half * RS, sx1 = TowerX + half * RS, sz0 = TowerZ - half * RS, sz1 = TowerZ + half * RS;
    {
        Mesh& m = c.mesh[0];
        float E = Extent + 2400.0f;
        float n[3] = { 0, 1, 0 };
        uint8_t col[4] = { 0, GLot + 1, 0, 0 };
        float rects[4][4] = { { -E, -E, E, sz0 }, { -E, sz1, E, E }, { -E, sz0, sx0, sz1 }, { sx1, sz0, E, sz1 } };
        for (auto& q : rects)
        {
            if (q[2] <= q[0] || q[3] <= q[1]) continue;
            float a[3] = { q[0], G, q[1] }, b[3] = { q[2], G, q[1] }, cc[3] = { q[2], G, q[3] }, d[3] = { q[0], G, q[3] };
            Quad(m, d, cc, b, a, n, MGround, col, d[0] - TowerX, d[2] - TowerZ, cc[0] - TowerX, a[2] - TowerZ);
        }
    }
    c.wetCell = 8.0f;
    c.wetOrg[0] = sx0; c.wetOrg[1] = sz0;
    c.wetNx = (int32_t)ceilf((sx1 - sx0) / c.wetCell); c.wetNz = (int32_t)ceilf((sz1 - sz0) / c.wetCell);
    c.wetDip = WaterDip;
    std::vector<float> xz, txz;
    // ver 5 の段 (足跡・高さ・三角・当たりの箱) と屋上の物
    struct Tier { int np, ntri, nbox; float top; const uint8_t* pts; const uint8_t* tri; const uint8_t* bx; };
    struct Prop { int kind; float x, z, a, sx, sz, sy, top; };
    for (uint32_t bi = 0; bi < nb && r.ok; bi++)
    {
        uint16_t np = r.Get<uint16_t>();
        int16_t base = r.Get<int16_t>();
        uint16_t hgt = r.Get<uint16_t>();
        uint8_t usage = r.Get<uint8_t>(), storeys = r.Get<uint8_t>(), nbox = r.Get<uint8_t>(), ntri = r.Get<uint8_t>();
        const uint8_t* pts = r.Take((size_t)np * 4);
        const uint8_t* wcl = r.Take((size_t)np); // 辺ごとの壁の種類
        const uint8_t* tri = r.Take((size_t)ntri * 3);
        const uint8_t* bx = r.Take((size_t)nbox * 10);
        int roofKind = 0, ntier = 0, nprop = 0;
        float parapet = 0, ridge = 0, mainTop = hgt * 0.1f;
        Tier tiers[4]; Prop props[12];
        if (ver >= 5)
        {
            roofKind = r.Get<uint8_t>();
            parapet = r.Get<uint8_t>() * 0.1f;
            ridge = r.Get<uint8_t>() * 0.25f;
            mainTop = r.Get<uint16_t>() * 0.1f;
            int nt = r.Get<uint8_t>();
            for (int t = 0; t < nt && r.ok; t++)
            {
                Tier T;
                T.np = r.Get<uint8_t>(); T.top = r.Get<uint16_t>() * 0.1f; T.ntri = r.Get<uint8_t>(); T.nbox = r.Get<uint8_t>();
                T.pts = r.Take((size_t)T.np * 4); T.tri = r.Take((size_t)T.ntri * 3); T.bx = r.Take((size_t)T.nbox * 10);
                if (ntier < 4 && T.np >= 3) tiers[ntier++] = T;
            }
            int npr = r.Get<uint8_t>();
            for (int k = 0; k < npr && r.ok; k++)
            {
                Prop P;
                P.kind = r.Get<uint8_t>();
                int16_t qx = r.Get<int16_t>(), qz = r.Get<int16_t>(), qa = r.Get<int16_t>();
                P.sx = r.Get<uint8_t>() * 0.25f; P.sz = r.Get<uint8_t>() * 0.25f; P.sy = r.Get<uint8_t>() * 0.25f;
                P.top = r.Get<uint16_t>() * 0.1f;
                P.x = TowerX + qx * 0.1f * RS; P.z = TowerZ + qz * 0.1f * RS; P.a = qa * 1e-4f;
                if (nprop < 12) props[nprop++] = P;
            }
        }
        if (!r.ok || np < 3) break;
        xz.resize((size_t)np * 2);
        float mn[2] = { 1e30f, 1e30f }, mx[2] = { -1e30f, -1e30f };
        for (int k = 0; k < np; k++)
        {
            int16_t q[2]; memcpy(q, pts + k * 4, 4);
            xz[k * 2] = TowerX + q[0] * 0.1f * RS;
            xz[k * 2 + 1] = TowerZ + q[1] * 0.1f * RS;
            for (int a = 0; a < 2; a++) { mn[a] = fminf(mn[a], xz[k * 2 + a]); mx[a] = fmaxf(mx[a], xz[k * 2 + a]); }
        }
        float hReal = hgt * 0.1f;
        // 地面の起伏はならして平らな地面に建てる (足元は少し埋める)
        (void)base;
        float y0 = G - 1.0f, y1 = G + hReal * RH, yMain = G + fminf(mainTop, hReal) * RH;
        uint32_t h = H(bi * 2654435761u ^ 0x5eed);
        float area = 0; // 足跡の面積 (実寸の m²)
        for (int k = 0; k < np; k++)
        {
            int k1 = (k + 1) % np;
            area += xz[k * 2] * xz[k1 * 2 + 1] - xz[k1 * 2] * xz[k * 2 + 1];
        }
        area = fabsf(area) * 0.5f / (RS * RS);
        int fac; float lit;
        RealStyle(usage, hReal, storeys, area, h, fac, lit);
        uint8_t col[4] = { (uint8_t)(h >> 8), FacG(fac), (uint8_t)(lit * 255), (uint8_t)(H(h ^ 0xabc) & 7) };
        // 屋上の物と勾配屋根の妻: 窓の無い壁 (工場の作り・明かり 0)
        uint8_t blank[4] = { col[0], FacG(FFactory), 0, col[3] };
        float cx = (mn[0] + mx[0]) * 0.5f, cz = (mn[1] + mx[1]) * 0.5f;
        // 細長く高い棟は壁を上下 2 段に分け、継ぎ目に蓋 (下の段) と底 (上の段) を張る (Building と同じ・mrp_flt_city_topple で折る)。
        // 段のある棟は 1 段目の上の境目が 30〜72 % の高さにある時だけそこで折れる (継ぎ目は動かない)
        float tallH = y1 - G, minW = fminf(mx[0] - mn[0], mx[1] - mn[1]);
        bool split = ntier == 0 && tallH >= 150.0f && tallH >= 1.4f * minW;
        float ys = split ? G + tallH * 0.5f : yMain;
        int need = np * 20 + ntri * 6 + nprop * 72 + 64;
        for (int t = 0; t < ntier; t++) need += tiers[t].np * 20 + tiers[t].ntri * 9;
        Mesh& m = ch.At(cx, cz, need);
        Bld b;
        b.mesh = (int32_t)(&m - c.mesh.data());
        b.v0 = (int32_t)m.v.size();
        b.l0 = (int32_t)c.lampMesh->v.size();
        b.mn[0] = mn[0]; b.mn[1] = G; b.mn[2] = mn[1];
        b.mx[0] = mx[0]; b.mx[1] = y1; b.mx[2] = mx[1];
        // 窓の升: 横は高さの縮尺にそろえ (縦横の比を実物のまま)・縦は階の数があれば 1 階 = 3.8 に合わせる
        float vs = storeys > 0 ? 3.8f * storeys / ((y1 - G) > 1 ? (y1 - G) : 1) : 1.0f;
        float us = RH / RS;
        // 壁の段 (ya..yb・足跡 P の n 点・辺の種類 wc (無ければ表)・force = 全部この種類)
        auto walls = [&](const float* P, int n, const uint8_t* wc, float ya, float yb, int force) {
            float run = 0;
            for (int k = 0; k < n; k++)
            {
                int k1 = (k + 1) % n;
                float ax = P[k * 2], az = P[k * 2 + 1], bxp = P[k1 * 2], bzp = P[k1 * 2 + 1];
                float dx = bxp - ax, dz = bzp - az, L = sqrtf(dx * dx + dz * dz);
                if (L < 1e-3f) continue;
                float nn[3] = { dz / L, 0, -dx / L }; // 反時計回りの足跡の外向き
                float p0[3] = { ax, ya, az }, p1[3] = { bxp, ya, bzp }, p2[3] = { bxp, yb, bzp }, p3[3] = { ax, yb, az };
                int wk = force >= 0 ? force : (wc && wc[k] <= 2 ? wc[k] : 0);
                Quad(m, p0, p1, p2, p3, nn, MWall, col, run * us, (ya - G) * vs, (run + L) * us, (yb - G) * vs, wk);
                run += L;
            }
        };
        // 足跡の三角で張る水平の面 (y・上向きか下向きか)
        auto flat = [&](const float* P, int n, const uint8_t* T, int nt, float y, float ny) {
            float nn[3] = { 0, ny, 0 };
            for (int t = 0; t < nt; t++)
            {
                int i0 = T[t * 3], i1 = T[t * 3 + 1], i2 = T[t * 3 + 2];
                if (i0 >= n || i1 >= n || i2 >= n) continue;
                float a[3] = { P[i0 * 2], y, P[i0 * 2 + 1] }, bb[3] = { P[i1 * 2], y, P[i1 * 2 + 1] }, cc[3] = { P[i2 * 2], y, P[i2 * 2 + 1] };
                float ua[2] = { a[0], a[2] }, ub[2] = { bb[0], bb[2] }, uc[2] = { cc[0], cc[2] };
                Tri(m, a, bb, cc, nn, MRoof, col, ua, ub, uc);
            }
        };
        // パラペット: 屋上の縁の低い壁 (外は窓の無い壁の続き・内側の面・天端)
        auto rim = [&](const float* P, int n, float y, float hp) {
            if (hp <= 0.05f) return;
            float y2 = y + hp * RH, t = 0.35f * RS;
            walls(P, n, nullptr, y, y2, 1);
            float up[3] = { 0, 1, 0 };
            for (int k = 0; k < n; k++)
            {
                int k1 = (k + 1) % n, k0 = (k + n - 1) % n, k2 = (k + 2) % n;
                // 頂点を内へ寄せる (両隣の辺の内向きの和の向き・角が鋭い所は寄せ過ぎない)
                auto inner = [&](int i, int ip, int in_, float* o) {
                    float e0x = P[i * 2] - P[ip * 2], e0z = P[i * 2 + 1] - P[ip * 2 + 1], e1x = P[in_ * 2] - P[i * 2], e1z = P[in_ * 2 + 1] - P[i * 2 + 1];
                    float l0 = sqrtf(e0x * e0x + e0z * e0z) + 1e-6f, l1 = sqrtf(e1x * e1x + e1z * e1z) + 1e-6f;
                    float nx = -(e0z / l0 + e1z / l1), nz = (e0x / l0 + e1x / l1); // 反時計回りの内向き
                    float nl = sqrtf(nx * nx + nz * nz);
                    if (nl < 1e-4f) { nx = -e1z / l1; nz = e1x / l1; nl = 1; }
                    float cosh = fmaxf((nx * -e1z / l1 + nz * e1x / l1) / nl, 0.5f);
                    o[0] = P[i * 2] + nx / nl * t / cosh; o[1] = P[i * 2 + 1] + nz / nl * t / cosh;
                };
                float ia[2], ib[2];
                inner(k, k0, k1, ia); inner(k1, k, k2, ib);
                float ax = P[k * 2], az = P[k * 2 + 1], bxp = P[k1 * 2], bzp = P[k1 * 2 + 1];
                float dx = bxp - ax, dz = bzp - az, L = sqrtf(dx * dx + dz * dz);
                if (L < 1e-3f) continue;
                float nin[3] = { -dz / L, 0, dx / L };
                float q0[3] = { ib[0], y, ib[1] }, q1[3] = { ia[0], y, ia[1] }, q2[3] = { ia[0], y2, ia[1] }, q3[3] = { ib[0], y2, ib[1] };
                Quad(m, q0, q1, q2, q3, nin, MWall, col, 0, (y - G) * vs, L * us, (y2 - G) * vs, 1);
                float c0[3] = { ax, y2, az }, c1[3] = { bxp, y2, bzp }, c2[3] = { ib[0], y2, ib[1] }, c3[3] = { ia[0], y2, ia[1] };
                Quad(m, c0, c1, c2, c3, up, MRoof, col, ax, az, bxp, bzp);
            }
        };
        walls(xz.data(), np, wcl, y0, ys, -1);
        if (split)
        {
            flat(xz.data(), np, tri, ntri, ys, 1);
            b.vUp = (int32_t)m.v.size();
            walls(xz.data(), np, wcl, ys, y1, -1);
            flat(xz.data(), np, tri, ntri, ys, -1);
            b.seam = 1; b.seamY = ys;
        }
        float yTop = split ? y1 : yMain;
        const float* topP = xz.data(); int topN = np;
        const uint8_t* topB = bx; int topNB = nbox;
        if (roofKind == 1 || roofKind == 2)
        {
            // 勾配屋根: 当たりの箱 (向き付きの長方形) の上に、長い向きに棟を通す。軒は少し外へ出す
            int16_t q[5]; memcpy(q, bx, 10);
            float ocx = TowerX + q[0] * 0.1f * RS, ocz = TowerZ + q[1] * 0.1f * RS, hw = q[2] * 0.1f * RS + 0.4f * RS, hd = q[3] * 0.1f * RS + 0.4f * RS, a = q[4] * 1e-4f;
            float ux = cosf(a), uz = sinf(a);
            if (hd > hw) { float tt = hw; hw = hd; hd = tt; float tx = ux; ux = -uz; uz = tx; }
            float vx = -uz, vz = ux, yr = yTop + ridge * RH, ye = yTop;
            float hip = roofKind == 2 ? fminf(hd, hw * 0.45f) : 0.0f;
            auto Pt = [&](float s, float t, float y, float* o) { o[0] = ocx + ux * s + vx * t; o[1] = y; o[2] = ocz + uz * s + vz * t; };
            float A[3], B[3], C[3], D[3], R0[3], R1[3];
            Pt(-hw, -hd, ye, A); Pt(hw, -hd, ye, B); Pt(hw, hd, ye, C); Pt(-hw, hd, ye, D);
            Pt(-hw + hip, 0, yr, R0); Pt(hw - hip, 0, yr, R1);
            float sl = sqrtf(hd * hd + (yr - ye) * (yr - ye)) + 1e-6f;
            float n0[3] = { -vx * (yr - ye) / sl, hd / sl, -vz * (yr - ye) / sl }, n1[3] = { vx * (yr - ye) / sl, hd / sl, vz * (yr - ye) / sl };
            Quad(m, A, B, R1, R0, n0, MRoof, col, A[0], A[2], B[0], B[2]);
            Quad(m, C, D, R0, R1, n1, MRoof, col, C[0], C[2], D[0], D[2]);
            float uv0[2] = { 0, 0 };
            if (roofKind == 2)
            {
                float sh = sqrtf(hip * hip + (yr - ye) * (yr - ye)) + 1e-6f;
                float ne[3] = { ux * (yr - ye) / sh, hip / sh, uz * (yr - ye) / sh }, nw[3] = { -ux * (yr - ye) / sh, hip / sh, -uz * (yr - ye) / sh };
                Tri(m, B, C, R1, ne, MRoof, col, uv0, uv0, uv0);
                Tri(m, D, A, R0, nw, MRoof, col, uv0, uv0, uv0);
            }
            else
            {
                // 妻の三角 (壁)
                float ne[3] = { ux, 0, uz }, nw[3] = { -ux, 0, -uz };
                float ua[2] = { 0, (ye - G) * vs }, ur[2] = { hd * us, (yr - G) * vs }, ub[2] = { 2 * hd * us, (ye - G) * vs };
                Tri(m, B, C, R1, ne, MWall, blank, ua, ub, ur);
                Tri(m, D, A, R0, nw, MWall, blank, ua, ub, ur);
            }
            b.mx[1] = yr;
        }
        else
        {
            flat(xz.data(), np, tri, ntri, yMain, 1);
            if (ntier == 0) rim(xz.data(), np, yTop, parapet);
            else rim(xz.data(), np, yMain, fminf(parapet, 1.2f));
        }
        // 段: 下の段の屋上から上へ。最初の段の境目で折れる
        float yPrev = yMain;
        for (int t = 0; t < ntier; t++)
        {
            Tier& T = tiers[t];
            txz.resize((size_t)T.np * 2);
            for (int k = 0; k < T.np; k++)
            {
                int16_t q[2]; memcpy(q, T.pts + k * 4, 4);
                txz[k * 2] = TowerX + q[0] * 0.1f * RS; txz[k * 2 + 1] = TowerZ + q[1] * 0.1f * RS;
            }
            float yT = G + T.top * RH;
            // 段の境目が高さの 30〜72 % にある時だけそこで折れる (低い基壇の上で折ると棒のように倒れ、上の 1〜2 階だけでは折れて見えない)
            float sf = (yPrev - G) / fmaxf(tallH, 1.0f);
            if (t == 0 && sf >= 0.3f && sf <= 0.72f)
            {
                b.vUp = (int32_t)m.v.size();
                b.seam = 2; b.seamY = yPrev;
                flat(txz.data(), T.np, T.tri, T.ntri, yPrev, -1);
                float umn[2] = { 1e30f, 1e30f }, umx[2] = { -1e30f, -1e30f };
                for (int k = 0; k < T.np; k++) for (int a = 0; a < 2; a++) { umn[a] = fminf(umn[a], txz[k * 2 + a]); umx[a] = fmaxf(umx[a], txz[k * 2 + a]); }
                b.u[0] = umn[0]; b.u[1] = umn[1]; b.u[2] = umx[0]; b.u[3] = umx[1];
                FillSup(b, txz.data(), T.np);
            }
            walls(txz.data(), T.np, nullptr, yPrev, yT, -1);
            flat(txz.data(), T.np, T.tri, T.ntri, yT, 1);
            rim(txz.data(), T.np, yT, t == ntier - 1 ? parapet : fminf(parapet, 1.2f));
            for (int k = 0; k < T.nbox; k++)
            {
                int16_t q[5]; memcpy(q, T.bx + k * 10, 10);
                AddOBox(c, TowerX + q[0] * 0.1f * RS, TowerZ + q[1] * 0.1f * RS, q[2] * 0.1f * RS, q[3] * 0.1f * RS, q[4] * 1e-4f, yPrev, yT, (int)c.bld.size());
            }
            yPrev = yT;
            if (T.nbox > 0) { topB = T.bx; topNB = T.nbox; }
        }
        // 屋上の物 (当たりの箱は持たない: 割る時の箱の上限を食わない)
        for (int k = 0; k < nprop; k++)
        {
            const Prop& P = props[k];
            float py0 = G + P.top * RH, py1 = py0 + P.sy * RH;
            float d[2] = { cosf(P.a), sinf(P.a) };
            if (P.kind == 0 || P.kind == 3)
            {
                // 機械室・室外機の群れ: 窓の無い箱 (室外機は低い箱を 2〜3 つ並べる)
                if (P.kind == 0)
                {
                    OPropBox(m, P.x, P.z, d, P.sx * 0.5f * RS, P.sz * 0.5f * RS, py0, py1, blank);
                    // 階段室の戸口の灯 (暖かい白・半分ほど)。停電で消える組
                    uint32_t lh = H(h ^ (0x6e6e + k));
                    if (U(lh) < 0.55f)
                    {
                        float sd = (lh & 256) ? 1.0f : -1.0f;
                        float nx = -d[1] * sd, nz = d[0] * sd, off = P.sz * 0.5f * RS + 0.6f;
                        Lamp(*c.lampMesh, P.x + nx * off, py0 + (py1 - py0) * 0.75f, P.z + nz * off, 1.7f, 255, 196, 128, 0, 0);
                    }
                }
                else
                {
                    int nu = P.sx > 4.5f ? 3 : 2;
                    float seg = P.sx * RS / nu;
                    for (int u = 0; u < nu; u++)
                    {
                        float off = (u - (nu - 1) * 0.5f) * seg;
                        OPropBox(m, P.x + d[0] * off, P.z + d[1] * off, d, seg * 0.42f, P.sz * 0.5f * RS, py0, py1, blank);
                    }
                }
            }
            else if (P.kind == 1 || P.kind == 2)
            {
                // 水槽 (台に載った円筒)・冷却塔 (上が少し細い太い円筒)
                float rr = P.sx * 0.5f * RS;
                float yb = P.kind == 1 ? py0 + 0.6f * RH : py0;
                if (P.kind == 1) OPropBox(m, P.x, P.z, d, rr * 0.9f, rr * 0.9f, py0, yb, blank);
                PropCyl(m, P.x, P.z, rr, P.kind == 2 ? rr * 0.82f : rr, yb, py1, P.kind == 2 ? 10 : 8, blank);
            }
            else if (P.kind == 4)
            {
                static const uint8_t mastc[4] = { 120, 124, 132, 0 };
                float a3[3] = { P.x, py0, P.z }, b3[3] = { P.x, py1, P.z };
                Beam(m, a3, b3, 0.35f * RH, mastc);
                Lamp(*c.lampMesh, P.x, py1 + 0.4f, P.z, 2.4f, 255, 30, 22, 1, 0);
            }
        }
        b.wallTop = yPrev > y1 ? yPrev : y1;
        if (b.seam != 2)
        {
            b.u[0] = mn[0]; b.u[1] = mn[1]; b.u[2] = mx[0]; b.u[3] = mx[1];
            FillSup(b, xz.data(), np);
        }
        b.vs = vs;
        for (int k = 0; k < nbox; k++)
        {
            int16_t q[5]; memcpy(q, bx + k * 10, 10);
            AddOBox(c, TowerX + q[0] * 0.1f * RS, TowerZ + q[1] * 0.1f * RS, q[2] * 0.1f * RS, q[3] * 0.1f * RS, q[4] * 1e-4f, G, ntier > 0 ? yMain : y1, (int)c.bld.size());
        }
        // 航空障害灯: 60 m を超える棟は一番上の段の一つ目の箱の四隅
        if (hReal > 60 && topNB > 0)
        {
            int16_t q[5]; memcpy(q, topB, 10);
            float ca = cosf(q[4] * 1e-4f), sa = sinf(q[4] * 1e-4f);
            float qx = TowerX + q[0] * 0.1f * RS, qz = TowerZ + q[1] * 0.1f * RS, hw = q[2] * 0.1f * RS * 0.9f, hd = q[3] * 0.1f * RS * 0.9f;
            float ly = y1 + (parapet > 0 ? parapet * RH : 0) + 1.5f;
            for (int s = 0; s < 4; s++)
            {
                float u = (s & 1) ? hw : -hw, v = (s & 2) ? hd : -hd;
                Lamp(*c.lampMesh, qx + ca * u - sa * v, ly, qz + sa * u + ca * v, 3.2f, 255, 30, 22, 1, 0);
            }
        }
        else if (U(H(h ^ 0x8181)) < 0.04f)
            Lamp(*c.lampMesh, cx, b.mx[1] + 1.2f, cz, 2.0f, 255, 36, 26, 2, U(H(h ^ 0x9191)) * 6.28f);
        (void)topP; (void)topN;
        b.v1 = (int32_t)m.v.size();
        b.l1 = (int32_t)c.lampMesh->v.size();
        c.bld.push_back(b);
    }
    // 地面の面: 区分ごと (区分 u8・頂点の数・添字の数・頂点 i16x2 dm・添字 u32)
    std::vector<float> gv;
    GroundGrid gg; // 小物の置き場所を決める区分の升 (飛ぶ場の周りだけ)
    gg.n = (int)(2.0f * PropR / GC);
    gg.org = -PropR;
    gg.v.assign((size_t)gg.n * gg.n, 0);
    for (uint32_t gi = 0; gi < ng && r.ok; gi++)
    {
        uint8_t g = r.Get<uint8_t>();
        uint32_t nv = r.Get<uint32_t>(), ni = r.Get<uint32_t>();
        const uint8_t* vp = r.Take((size_t)nv * 4);
        const uint8_t* ip = r.Take((size_t)ni * 4);
        if (!r.ok) break;
        if (g == GExpwy) continue;
        gv.resize((size_t)nv * 2);
        for (uint32_t k = 0; k < nv; k++)
        {
            int16_t q[2]; memcpy(q, vp + k * 4, 4);
            gv[k * 2] = TowerX + q[0] * 0.1f * RS; gv[k * 2 + 1] = TowerZ + q[1] * 0.1f * RS;
        }
        float y = G + GLift(g);
        if (g == GWater) WetFill(c, gv, ip, ni, nv);
        float up[3] = { 0, 1, 0 };
        for (uint32_t t = 0; t + 2 < ni; t += 3)
        {
            uint32_t i3[3]; memcpy(i3, ip + t * 4, 12);
            if (i3[0] >= nv || i3[1] >= nv || i3[2] >= nv) continue;
            float a[3] = { gv[i3[0] * 2], y, gv[i3[0] * 2 + 1] }, b[3] = { gv[i3[1] * 2], y, gv[i3[1] * 2 + 1] }, cc[3] = { gv[i3[2] * 2], y, gv[i3[2] * 2 + 1] };
            float ua[2] = { a[0] - TowerX, a[2] - TowerZ }, ub[2] = { b[0] - TowerX, b[2] - TowerZ }, uc[2] = { cc[0] - TowerX, cc[2] - TowerZ };
            uint8_t col[4] = { (uint8_t)(H(t ^ (g << 24)) >> 24), (uint8_t)(g + 1), 0, 0 };
            Mesh& m = ch.At((a[0] + b[0] + cc[0]) / 3, (a[2] + b[2] + cc[2]) / 3, 3);
            Tri(m, a, b, cc, up, MGround, col, ua, ub, uc);
            gg.Fill(a, b, cc, (uint8_t)(g + 1));
        }
    }
    // 護岸: 水の縁の線 (点の数 u16・点 i16x2 dm)
    uint32_t nl = r.Get<uint32_t>();
    std::vector<float> lp;
    for (uint32_t li = 0; li < nl && r.ok; li++)
    {
        uint16_t np = r.Get<uint16_t>();
        const uint8_t* pp = r.Take((size_t)np * 4);
        if (!r.ok) break;
        lp.resize((size_t)np * 2);
        for (int k = 0; k < np; k++)
        {
            int16_t q[2]; memcpy(q, pp + k * 4, 4);
            lp[k * 2] = TowerX + q[0] * 0.1f * RS; lp[k * 2 + 1] = TowerZ + q[1] * 0.1f * RS;
        }
        Bank(c, ch, lp.data(), np, li);
    }
    // 橋: 作り u8・予備 u8・幅 u16 dm・両端 i16x4 dm。水の升から橋の上を抜いてから組む
    uint32_t nbr = r.Get<uint32_t>();
    const uint8_t* bp = r.Take((size_t)nbr * 12);
    if (bp)
    {
        for (uint32_t k = 0; k < nbr; k++)
        {
            const uint8_t* e = bp + k * 12;
            uint16_t w; int16_t q[4]; memcpy(&w, e + 2, 2); memcpy(q, e + 4, 8);
            float a[2] = { TowerX + q[0] * 0.1f * RS, TowerZ + q[1] * 0.1f * RS }, b[2] = { TowerX + q[2] * 0.1f * RS, TowerZ + q[3] * 0.1f * RS };
            WetClear(c, a, b, w * 0.1f * RS * 0.5f + 1.0f);
        }
        for (uint32_t k = 0; k < nbr; k++)
        {
            const uint8_t* e = bp + k * 12;
            uint16_t w; int16_t q[4]; memcpy(&w, e + 2, 2); memcpy(q, e + 4, 8);
            float a[2] = { TowerX + q[0] * 0.1f * RS, TowerZ + q[1] * 0.1f * RS }, b[2] = { TowerX + q[2] * 0.1f * RS, TowerZ + q[3] * 0.1f * RS };
            Bridge(c, ch.At((a[0] + b[0]) * 0.5f, (a[1] + b[1]) * 0.5f, 8000), e[0], a, b, w * 0.1f * RS, k);
        }
    }
    {
        c.mesh.emplace_back();
        c.towerMesh = (int32_t)c.mesh.size() - 1;
        RadioTower(c, c.mesh.back(), TowerX, TowerZ, TowerK);
    }
    BuildProps(c, gg);
    return true;
}

// ---- 街を切る線で割る ----
// 街は切る線 (flt::SeamX0 / SeamZ0 から SeamW ごと) で帯に分かれ、帯ごとにずれたり升ごとに上下したりする。
// 頂点シェーダは頂点の位置から帯を決めるので、作る時に面を切る線で割って、1 つの面が 1 つの升に収まるようにする。
// 切る線の上の頂点は自分の升の側へ Eps だけ寄せる (位置から帯を決める時に隣と取り違えない)。
// 線から Eps × 1.5 より近い頂点は全部ちょうど Eps へ寄せる (シェーダは描く時にその頂点だけを線の上へ戻す: FlightSlide.cginc の SlideSnap)。
// 棟をまたぐ切る線では、屋根の切り口から棟の根元まで断面の板 (材質 MCut) を両側に張る (ずれた時に中が空洞に見えない)。
// 切る線に触れない面は頂点も添字もそのまま写す。棟ごとの頂点の範囲は割った後の並びへ付け替える
namespace cut
{
const float Eps = 0.01f;
struct Poly { V v[12]; int n; };

inline float Base(int ax) { return ax == 0 ? flt::SeamX0 : flt::SeamZ0; }

// v より小さい切る線の数 (v が大きいほど増える)
inline int Below(float v, int ax)
{
    float c0 = Base(ax);
    int pos = 0, neg = flt::SeamBands;
    if (v > c0) { pos = (int)floorf((v - c0) / flt::SeamW) + 1; if (pos > flt::SeamBands) pos = flt::SeamBands; }
    if (-v >= c0) { int k = (int)floorf((-v - c0) / flt::SeamW) + 1; neg = flt::SeamBands - (k > flt::SeamBands ? flt::SeamBands : k); }
    return pos + neg;
}

// lo..hi の間 (端から Eps より内) にある切る線を 1 本返す (無ければ false)
bool Seam(float lo, float hi, int ax, float& out)
{
    float c0 = Base(ax);
    for (int sg = -1; sg <= 1; sg += 2)
        for (int k = 0; k < flt::SeamBands; k++)
        {
            float s = sg * (c0 + k * flt::SeamW);
            if (s > lo + Eps && s < hi - Eps) { out = s; return true; }
        }
    return false;
}

// v のすぐそば (tol 以内) にある切る線
bool Near(float v, int ax, float tol, float& out)
{
    float a = fabsf(v) - Base(ax);
    float k = floorf(a / flt::SeamW + 0.5f);
    if (k < 0 || k >= flt::SeamBands) return false;
    if (fabsf(a - k * flt::SeamW) > tol) return false;
    out = (v < 0 ? -1.0f : 1.0f) * (Base(ax) + k * flt::SeamW);
    return true;
}

inline V Mix(const V& a, const V& b, float t)
{
    V o = a;
    for (int k = 0; k < 3; k++) o.p[k] = a.p[k] + (b.p[k] - a.p[k]) * t;
    for (int k = 0; k < 3; k++) { float f = a.n[k] + (b.n[k] - a.n[k]) * t; o.n[k] = (int8_t)(f < 0 ? f - 0.5f : f + 0.5f); }
    for (int k = 0; k < 2; k++) o.uv[k] = a.uv[k] + (b.uv[k] - a.uv[k]) * t;
    for (int k = 0; k < 4; k++) o.k[k] = a.k[k] + (b.k[k] - a.k[k]) * t;
    return o;
}

void Split(const Poly& in, int ax, float s, Poly& lo, Poly& hi)
{
    lo.n = hi.n = 0;
    for (int i = 0; i < in.n; i++)
    {
        const V& a = in.v[i];
        const V& b = in.v[(i + 1) % in.n];
        float da = a.p[ax] - s, db = b.p[ax] - s;
        if (da <= 0 && lo.n < 12) lo.v[lo.n++] = a;
        if (da >= 0 && hi.n < 12) hi.v[hi.n++] = a;
        if ((da < 0 && db > 0) || (da > 0 && db < 0))
        {
            // 同じ辺を逆向きにたどる隣の面と同じ点になるよう、小さい側の端から測る
            V m = da < 0 ? Mix(a, b, da / (da - db)) : Mix(b, a, db / (db - da));
            m.p[ax] = s;
            if (lo.n < 12) lo.v[lo.n++] = m;
            if (hi.n < 12) hi.v[hi.n++] = m;
        }
    }
}

// 断面の板の控え: 屋根の切り口 1 本 (切る線 ax = s の side の側・升 cell・線に沿って u0..u1・上の端の高さ y0 / y1・根元 yb)
// g・vs = 棟の地面の高さと窓の縦の倍率 (断面の uv の縦を壁と同じ「地面からの高さ × 倍率」にして、床の線を窓の段に合わせる)
struct CapSeg { int ax, side, cell; float s, yb, u0, u1, y0, y1, g, vs; V proto; };
struct CapRoot { float yb, g, vs; };
const float CapU = 0.5f; // 断面の uv の横 = 線に沿った長さ × これ (壁の uv の横と同じ縮尺)

struct Out
{
    std::vector<V> v;
    std::vector<int32_t> i;
    std::vector<CapSeg> pend;
    int cuts = 0, caps = 0;
};

// 断面の板: 屋根の切り口 a→b (切る線の上) から根元 yb まで。side = 升のある側 (-1 = 線より小さい側)。板は線の外 (隣の升) を向く
void Cap(Out& o, const V& a, const V& b, int ax, float s, int side, const CapRoot& root)
{
    float yb = root.yb;
    float pos = s + side * Eps;
    int oa = ax == 0 ? 2 : 0;
    V q[4] = { a, b, b, a };
    q[2].p[1] = yb; q[3].p[1] = yb;
    float mid = (a.p[oa] + b.p[oa]) * 0.5f;
    for (int k = 0; k < 4; k++)
    {
        float s2;
        if (Near(q[k].p[oa], oa, Eps * 1.5f, s2)) q[k].p[oa] = s2 + (mid < s2 ? -Eps : Eps);
        q[k].p[ax] = pos;
        q[k].n[0] = q[k].n[1] = q[k].n[2] = 0;
        q[k].n[ax] = (int8_t)(-side * 127);
        q[k].n[3] = (int8_t)MCut;
        q[k].uv[0] = q[k].p[oa] * CapU;
        q[k].uv[1] = (q[k].p[1] - root.g) * root.vs;
        q[k].k[0] = q[k].k[1] = q[k].k[2] = q[k].k[3] = 0;
    }
    if (fabsf(q[0].p[oa] - q[1].p[oa]) < 1e-3f) return;
    // 面の巡りを法線の向きに合わせる (Quad と同じ決め方)
    float e1[3] = { q[1].p[0] - q[0].p[0], q[1].p[1] - q[0].p[1], q[1].p[2] - q[0].p[2] }, e2[3] = { q[2].p[0] - q[0].p[0], q[2].p[1] - q[0].p[1], q[2].p[2] - q[0].p[2] };
    float cr[3] = { e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0] };
    bool fwd = cr[ax] * (float)(-side) > 0;
    int base = (int)o.v.size();
    for (int k = 0; k < 4; k++) o.v.push_back(q[k]);
    int32_t t[6] = { base, base + 1, base + 2, base, base + 2, base + 3 };
    if (!fwd) { t[1] = base + 2; t[2] = base + 1; t[4] = base + 3; t[5] = base + 2; }
    o.i.insert(o.i.end(), t, t + 6);
    o.caps++;
}

// 控えた断面の板を張る。同じ線・同じ側・同じ升の水平な切り口は、線に沿った区間ごとに一番高い物だけを残してつなぐ
// (屋根の三角 2 枚・縁の低い壁・屋上の物の切り口が同じ面で重なるので、重なりを 1 枚にする)。傾いた切り口 (勾配屋根) はそのまま張る
void Flush(Out& o)
{
    std::vector<CapSeg>& P = o.pend;
    if (P.empty()) return;
    std::sort(P.begin(), P.end(), [](const CapSeg& x, const CapSeg& y) {
        if (x.ax != y.ax) return x.ax < y.ax;
        if (x.s != y.s) return x.s < y.s;
        if (x.side != y.side) return x.side < y.side;
        if (x.cell != y.cell) return x.cell < y.cell;
        return x.yb < y.yb;
    });
    const float Tol = 2e-3f;
    std::vector<float> cutU;
    for (size_t g0 = 0; g0 < P.size();)
    {
        size_t g1 = g0 + 1;
        while (g1 < P.size() && P[g1].ax == P[g0].ax && P[g1].s == P[g0].s && P[g1].side == P[g0].side && P[g1].cell == P[g0].cell && P[g1].yb == P[g0].yb) g1++;
        int ax = P[g0].ax, oa = ax == 0 ? 2 : 0;
        // 板の色 (棟の種・壁の作り・明かりの割合) は一番長い切り口 = 棟の主な屋根の物にそろえる
        // (屋上の機械室は窓の無い暗い作りなので、その下の板まで暗い帯にしない)
        size_t wide = g0;
        for (size_t k = g0 + 1; k < g1; k++) if (P[k].u1 - P[k].u0 > P[wide].u1 - P[wide].u0) wide = k;
        for (size_t k = g0; k < g1; k++) if (k != wide) memcpy(P[k].proto.c, P[wide].proto.c, 4);
        cutU.clear();
        for (size_t k = g0; k < g1; k++)
        {
            const CapSeg& g = P[k];
            if (fabsf(g.y0 - g.y1) > 1e-3f)
            {
                V a = g.proto, b = g.proto;
                a.p[oa] = g.u0; a.p[1] = g.y0; b.p[oa] = g.u1; b.p[1] = g.y1;
                Cap(o, a, b, ax, g.s, g.side, CapRoot{ g.yb, g.g, g.vs });
                continue;
            }
            cutU.push_back(g.u0); cutU.push_back(g.u1);
        }
        std::sort(cutU.begin(), cutU.end());
        // 区間ごとに一番高い切り口を選び、同じ高さの続きはつなぐ
        float runU0 = 0, runU1 = 0, runY = 0;
        const CapSeg* runG = nullptr;
        auto put = [&]() {
            if (!runG) return;
            V a = runG->proto, b = runG->proto;
            a.p[oa] = runU0; a.p[1] = runY; b.p[oa] = runU1; b.p[1] = runY;
            Cap(o, a, b, ax, runG->s, runG->side, CapRoot{ runG->yb, runG->g, runG->vs });
            runG = nullptr;
        };
        for (size_t e = 0; e + 1 < cutU.size(); e++)
        {
            float e0 = cutU[e], e1 = cutU[e + 1];
            if (e1 - e0 < Tol) continue;
            const CapSeg* best = nullptr;
            for (size_t k = g0; k < g1; k++)
            {
                const CapSeg& g = P[k];
                if (fabsf(g.y0 - g.y1) > 1e-3f || g.u0 > e0 + Tol || g.u1 < e1 - Tol) continue;
                if (!best || g.y0 > best->y0) best = &g;
            }
            if (!best) { put(); continue; }
            if (runG && fabsf(runY - best->y0) < 1e-3f && e0 - runU1 < Tol) { runU1 = e1; continue; }
            put();
            runG = best; runU0 = e0; runU1 = e1; runY = best->y0;
        }
        put();
        g0 = g1;
    }
    P.clear();
}

// 1 つの升に収まった面を書く。root があれば、切る線に乗った辺から根元まで断面の板を控える (張るのは Flush)
void Emit(Out& o, Poly& p, const CapRoot* root)
{
    float capY = root ? root->yb : -1e30f;
    if (p.n < 3) return;
    float c[3] = { 0, 0, 0 };
    for (int i = 0; i < p.n; i++) for (int k = 0; k < 3; k++) c[k] += p.v[i].p[k];
    for (int k = 0; k < 3; k++) c[k] /= p.n;
    if (root)
        for (int i = 0; i < p.n; i++)
        {
            const V& a = p.v[i];
            const V& b = p.v[(i + 1) % p.n];
            for (int ax = 0; ax <= 2; ax += 2)
            {
                float s;
                if (fabsf(a.p[ax] - b.p[ax]) > 1e-4f || !Near(a.p[ax], ax, 1e-3f, s)) continue;
                if (a.p[1] - capY < 0.05f && b.p[1] - capY < 0.05f) continue;
                int oa = ax == 0 ? 2 : 0;
                if (fabsf(a.p[oa] - b.p[oa]) < 1e-3f) continue;
                bool fw = a.p[oa] < b.p[oa];
                const V& lo = fw ? a : b;
                const V& hi = fw ? b : a;
                CapSeg g;
                g.ax = ax; g.side = c[ax] < s ? -1 : 1; g.s = s; g.yb = capY; g.g = root->g; g.vs = root->vs;
                g.cell = flt::SeamBand((lo.p[oa] + hi.p[oa]) * 0.5f, Base(oa));
                g.u0 = lo.p[oa]; g.u1 = hi.p[oa]; g.y0 = lo.p[1]; g.y1 = hi.p[1];
                g.proto = a;
                o.pend.push_back(g);
            }
        }
    for (int i = 0; i < p.n; i++)
        for (int ax = 0; ax <= 2; ax += 2)
        {
            float s;
            if (Near(p.v[i].p[ax], ax, Eps * 1.5f, s)) p.v[i].p[ax] = s + (c[ax] < s ? -Eps : Eps);
        }
    int base = (int)o.v.size();
    for (int i = 0; i < p.n; i++) o.v.push_back(p.v[i]);
    for (int i = 1; i + 1 < p.n; i++) { o.i.push_back(base); o.i.push_back(base + i); o.i.push_back(base + i + 1); }
}

void Slice(Out& o, Poly& p, int ax, const CapRoot* root)
{
    float lo = 1e30f, hi = -1e30f;
    for (int i = 0; i < p.n; i++) { lo = fminf(lo, p.v[i].p[ax]); hi = fmaxf(hi, p.v[i].p[ax]); }
    float s;
    if (Seam(lo, hi, ax, s))
    {
        Poly a, b;
        Split(p, ax, s, a, b);
        o.cuts++;
        if (a.n >= 3) Slice(o, a, ax, root);
        if (b.n >= 3) Slice(o, b, ax, root);
        return;
    }
    if (ax == 0) Slice(o, p, 2, root);
    else Emit(o, p, root);
}

// 面が切る線をまたぐか、線のすぐそばに頂点があるか
inline bool Touches(const V* const* v, int n)
{
    for (int ax = 0; ax <= 2; ax += 2)
    {
        float lo = 1e30f, hi = -1e30f;
        for (int i = 0; i < n; i++) { lo = fminf(lo, v[i]->p[ax]); hi = fmaxf(hi, v[i]->p[ax]); }
        if (Below(hi + Eps * 2, ax) != Below(lo - Eps * 2, ax)) return true;
    }
    return false;
}

// a, b, c, d が同じ向きを向いた平らな凸の四角か (Quad が書いた面)。屋根の三角の並びがたまたま四角の形に見える時は false
bool FlatQuad(const V& a, const V& b, const V& c, const V& d)
{
    if (memcmp(a.n, b.n, 4) != 0 || memcmp(a.n, c.n, 4) != 0 || memcmp(a.n, d.n, 4) != 0) return false;
    const V* q[4] = { &a, &b, &c, &d };
    float nn[3] = { 0, 0, 0 }, e[4][3];
    for (int i = 0; i < 4; i++) for (int k = 0; k < 3; k++) e[i][k] = q[(i + 1) & 3]->p[k] - q[i]->p[k];
    float cr[4][3];
    for (int i = 0; i < 4; i++)
    {
        const float* u = e[i]; const float* w = e[(i + 1) & 3];
        cr[i][0] = u[1] * w[2] - u[2] * w[1]; cr[i][1] = u[2] * w[0] - u[0] * w[2]; cr[i][2] = u[0] * w[1] - u[1] * w[0];
        for (int k = 0; k < 3; k++) nn[k] += cr[i][k];
    }
    float len2 = nn[0] * nn[0] + nn[1] * nn[1] + nn[2] * nn[2];
    if (len2 < 1e-12f) return false;
    for (int i = 0; i < 4; i++)
    {
        float d0 = cr[i][0] * nn[0] + cr[i][1] * nn[1] + cr[i][2] * nn[2];
        if (d0 < -1e-4f * len2) return false;
        // 平らか: 角ごとの向きが全体の向きから外れていない
        float c2 = cr[i][0] * cr[i][0] + cr[i][1] * cr[i][1] + cr[i][2] * cr[i][2];
        if (c2 > 1e-12f && d0 * d0 < 0.999f * c2 * len2) return false;
    }
    return true;
}

// 網目 mi を割る。棟の頂点の範囲 (v0・vUp・v1) は、割った後の並びへ付け替える (面は元の順のまま書くので、棟ごとのまとまりと上下の塊の順は変わらない)
void SliceMesh(City& c, int mi, int32_t* st)
{
    Mesh& m = c.mesh[mi];
    if (m.kind != 0 && m.kind != 2) return;
    size_t n = m.i.size();
    // 割る面が 1 つも無ければ触らない
    bool any = false;
    for (size_t k = 0; k + 2 < n && !any; k += 3)
    {
        const V* t[3] = { &m.v[m.i[k]], &m.v[m.i[k + 1]], &m.v[m.i[k + 2]] };
        any = Touches(t, 3);
    }
    if (!any) return;
    // この網目の棟と、頂点の番号の境 (付け替える所)
    std::vector<int32_t> blds;
    for (int32_t b = 0; b < (int32_t)c.bld.size(); b++) if (c.bld[b].mesh == mi) blds.push_back(b);
    std::sort(blds.begin(), blds.end(), [&](int32_t x, int32_t y) { return c.bld[x].v0 < c.bld[y].v0; });
    std::vector<int32_t> edge;
    for (int32_t b : blds)
    {
        edge.push_back(c.bld[b].v0); edge.push_back(c.bld[b].v1);
        if (c.bld[b].seam != 0) edge.push_back(c.bld[b].vUp);
    }
    std::sort(edge.begin(), edge.end());
    edge.erase(std::unique(edge.begin(), edge.end()), edge.end());
    std::vector<int32_t> moved(edge.size(), -1);
    std::vector<int32_t> remap(m.v.size(), -1);
    size_t ei = 0, bi = 0;
    Out o;
    o.v.reserve(m.v.size() + m.v.size() / 8);
    o.i.reserve(n + n / 8);
    for (size_t k = 0; k + 2 < n;)
    {
        // 四角 (Quad が書いた 2 枚の三角) は四角のまま割る (対角線の途中に頂点を作らない: 棟の継ぎ目の高さの頂点を保つ)
        int32_t a = m.i[k];
        int32_t q[4]; int qn = 3; size_t step = 3;
        q[0] = m.i[k]; q[1] = m.i[k + 1]; q[2] = m.i[k + 2];
        if (k + 5 < n && m.i[k + 3] == a && a + 3 < (int32_t)m.v.size())
        {
            bool fwd = m.i[k + 1] == a + 1 && m.i[k + 2] == a + 2 && m.i[k + 4] == a + 2 && m.i[k + 5] == a + 3;
            bool rev = m.i[k + 1] == a + 2 && m.i[k + 2] == a + 1 && m.i[k + 4] == a + 3 && m.i[k + 5] == a + 2;
            if (fwd && FlatQuad(m.v[a], m.v[a + 1], m.v[a + 2], m.v[a + 3])) { q[1] = a + 1; q[2] = a + 2; q[3] = a + 3; qn = 4; step = 6; }
            else if (rev && FlatQuad(m.v[a], m.v[a + 3], m.v[a + 2], m.v[a + 1])) { q[1] = a + 3; q[2] = a + 2; q[3] = a + 1; qn = 4; step = 6; }
        }
        int32_t first = q[0];
        for (int u = 1; u < qn; u++) if (q[u] < first) first = q[u];
        // 面は頂点の順に並んでいる前提 (棟の範囲を割った後の並びへ付け替える)。崩れていたら数える
        if (ei > 0 && first < edge[ei - 1]) st[5]++;
        // 棟 (と上下の塊) の境を越える前に、控えた断面の板を張る (板はその塊の頂点の範囲に入る)
        if (ei < edge.size() && edge[ei] <= first) Flush(o);
        while (ei < edge.size() && edge[ei] <= first) moved[ei++] = (int32_t)o.v.size();
        const V* pv[4];
        for (int u = 0; u < qn; u++) pv[u] = &m.v[q[u]];
        if (!Touches(pv, qn))
        {
            // そのまま写す (頂点は元の順)
            int32_t s4[4];
            for (int u = 0; u < qn; u++) s4[u] = q[u];
            std::sort(s4, s4 + qn);
            for (int u = 0; u < qn; u++)
                if (remap[s4[u]] < 0) { remap[s4[u]] = (int32_t)o.v.size(); o.v.push_back(m.v[s4[u]]); }
            for (size_t u = 0; u < step; u++) o.i.push_back(remap[m.i[k + u]]);
            k += step;
            continue;
        }
        st[6]++;
        Poly p;
        p.n = qn;
        for (int u = 0; u < qn; u++) p.v[u] = *pv[u];
        // 面の持ち主の棟 (上を向いた屋根や蓋なら断面を張る)
        while (bi < blds.size() && c.bld[blds[bi]].v1 <= first) bi++;
        CapRoot root;
        bool roofed = bi < blds.size() && c.bld[blds[bi]].v0 <= first && p.v[0].n[1] > 38 && (p.v[0].n[3] & 7) <= MRoof;
        if (roofed)
        {
            const Bld& b = c.bld[blds[bi]];
            root.yb = (b.seam != 0 && first >= b.vUp) ? b.seamY : b.mn[1];
            root.g = b.mn[1]; root.vs = b.vs;
        }
        Slice(o, p, 0, roofed ? &root : nullptr);
        k += step;
    }
    Flush(o);
    while (ei < edge.size()) moved[ei++] = (int32_t)o.v.size();
    auto at = [&](int32_t old) { return moved[std::lower_bound(edge.begin(), edge.end(), old) - edge.begin()]; };
    for (int32_t b : blds)
    {
        Bld& B = c.bld[b];
        if (B.seam != 0) B.vUp = at(B.vUp);
        B.v0 = at(B.v0); B.v1 = at(B.v1);
    }
    st[0] += o.cuts; st[1] += o.caps;
    m.v.swap(o.v);
    m.i.swap(o.i);
}

// 升の側面: 升が上下した時に見える地面の断面。升ごとの箱の横の面 4 枚 (上は地面の面が覆う・底は見えない深さ)
void Skirts(City& c)
{
    const int R = flt::LiftR + 1;
    const float Depth = 460.0f;
    c.mesh.emplace_back();
    Mesh& m = c.mesh.back();
    static const uint8_t col[4] = { 0, 0, 0, 0 };
    auto edgeAt = [](int b, int ax, bool hi)
    {
        // 帯 b の小さい側 / 大きい側の端
        float c0 = Base(ax);
        if (b == 0) return hi ? c0 : -c0;
        float in = c0 + (abs(b) - 1) * flt::SeamW, out = in + flt::SeamW;
        return b > 0 ? (hi ? out : in) : (hi ? -in : -out);
    };
    float G = c.ground;
    for (int bz = -R; bz <= R; bz++)
        for (int bx = -R; bx <= R; bx++)
        {
            float x0 = edgeAt(bx, 0, false) + Eps, x1 = edgeAt(bx, 0, true) - Eps;
            float z0 = edgeAt(bz, 2, false) + Eps, z1 = edgeAt(bz, 2, true) - Eps;
            float y0 = G - Depth, y1 = G;
            float p[8][3] = {
                { x0, y0, z0 }, { x1, y0, z0 }, { x1, y0, z1 }, { x0, y0, z1 },
                { x0, y1, z0 }, { x1, y1, z0 }, { x1, y1, z1 }, { x0, y1, z1 } };
            float nS[3] = { 0, 0, -1 }, nE[3] = { 1, 0, 0 }, nN[3] = { 0, 0, 1 }, nW[3] = { -1, 0, 0 };
            Quad(m, p[1], p[0], p[4], p[5], nS, MCut, col, x1, -Depth, x0, 0);
            Quad(m, p[2], p[1], p[5], p[6], nE, MCut, col, z1, -Depth, z0, 0);
            Quad(m, p[3], p[2], p[6], p[7], nN, MCut, col, x0, -Depth, x1, 0);
            Quad(m, p[0], p[3], p[7], p[4], nW, MCut, col, z0, -Depth, z1, 0);
        }
}

int g_on = 1; // 0 = 割らない (確かめ用: 割る前の街と見比べる)

// 街の全部の網目を割る (skip = 割らない網目: 電波塔は丸ごと 1 つの升に入っている)。灯の板は割らない (4 つの角が同じ位置にあり、位置で帯が決まる)
void Run(City& c, int skip)
{
    int32_t* st = c.cutStat;
    int n = (int)c.mesh.size();
    for (int k = 0; k < n; k++)
    {
        st[2] += (int32_t)c.mesh[k].v.size();
        if (k != skip) SliceMesh(c, k, st);
        st[3] += (int32_t)c.mesh[k].v.size();
        if ((int32_t)c.mesh[k].v.size() > st[4]) st[4] = (int32_t)c.mesh[k].v.size();
    }
    Skirts(c);
}
}
}

// 焼いた街 (.mrpcity の中身・ほどいた後) から作る。形が読めなければ null
MRP_API void* mrp_flt_city_create_real(const uint8_t* data, int32_t len, float ground)
{
    if (!data || len < 32) return nullptr;
    City* c = new City();
    c->ground = ground;
    // 網目は升ごとに必要なだけ足す (足しても動かないよう先に枠を取る)。0 = 地面の下敷き・最後 = 灯
    c->mesh.reserve(4096);
    c->mesh.resize(1);
    for (int i = 0; i < Tiles; i++)
        for (int j = 0; j < Tiles; j++) c->tile[i][j] = nullptr;
    Mesh lamps;
    lamps.kind = 1;
    c->lampMesh = &lamps;
    if (!BuildReal(*c, data, len)) { delete c; return nullptr; }
    if (cut::g_on) cut::Run(*c, c->towerMesh);
    c->mesh.push_back(std::move(lamps));
    c->lampMesh = &c->mesh.back();
    MakeGrid(*c);
    return c;
}

MRP_API void* mrp_flt_city_create(uint32_t seed, float ground)
{
    City* c = new City();
    c->ground = ground;
    // 先に全部の枠を作る (後から足すと vector が伸びて升の指す先が動く)。0 = 地面・升ごと・電波塔・最後 = 灯
    c->mesh.resize(3 + Tiles * Tiles);
    for (int i = 0; i < Tiles; i++)
        for (int j = 0; j < Tiles; j++) c->tile[i][j] = &c->mesh[1 + i * Tiles + j];
    c->lampMesh = &c->mesh[2 + Tiles * Tiles];
    c->lampMesh->kind = 1;
    Build(*c, seed);
    MakeGrid(*c);
    return c;
}

// 区画 k の頂点の先頭 (壊れた棟の範囲を C# がそのままメッシュへ書き直す)
MRP_API const uint8_t* mrp_flt_city_verts(void* p, int32_t k)
{
    City* c = (City*)p;
    if (!c || k < 0 || k >= (int32_t)c->mesh.size()) return nullptr;
    return (const uint8_t*)c->mesh[k].v.data();
}

// 崩れた瓦礫の山の高さ (棟の高さ H から)。シェーダの式と同じ
inline float RubbleTop(float H) { float r = 0.08f * H + 4.0f; return r < 28.0f ? r : 28.0f; }

// 棟 k の状態を頂点へ書く。burn = 燃えている (窓の一部が火・残りは消える)・t0 > 0 = その時刻に崩れ始めた
// (障害灯を消す)。書いた後は C# が mrp_flt_city_bld の範囲をメッシュへ写す。当たりの箱は崩れ落ちた後に mrp_flt_city_flatten で下げる
MRP_API int32_t mrp_flt_city_mark(void* p, int32_t k, int32_t burn, float t0)
{
    City* c = (City*)p;
    if (!c || k < 0 || k >= (int32_t)c->bld.size()) return 0;
    Touch(*c, k);
    const Bld& b = c->bld[k];
    Mesh& m = c->mesh[b.mesh];
    float cx = (b.mn[0] + b.mx[0]) * 0.5f, cz = (b.mn[2] + b.mx[2]) * 0.5f, H = b.mx[1] - b.mn[1];
    for (int32_t i = b.v0; i < b.v1; i++)
    {
        V& v = m.v[i];
        if (burn && !(v.c[3] & 0x40)) { v.c[3] |= 0x40; v.c[2] = (uint8_t)(v.c[2] / 3); }
        if (t0 > 0) { v.k[0] = t0; v.k[1] = cx; v.k[2] = cz; v.k[3] = H; }
    }
    if (t0 > 0)
        for (int32_t i = b.l0; i < b.l1; i++) c->lampMesh->v[i].uv[0] = 0;
    return 1;
}

// 折れて倒れる棟の動き (シェーダの Collapse と同じ式)。上の塊は根元の縁を軸に倒れる剛体の棒として、
// 倒立振り子の分離線の解 θ(t) = 4 atan(e^(ωt + x0)) - π で傾く (ω² = 3g / 2L・θ0 = 爆発で押された最初の傾き)。
// 先が地面に着く角 (cos θ = -折れた高さ / L・最大 1.9 rad) で砕け、そこから重力で落ちて瓦礫になる
namespace topple
{
const float G = 9.8f;       // 重力 (場面の 1 = 1 m)
const float Shake = 0.35f;  // 崩れる前に震える秒
const float Theta0 = 0.06f; // 最初の傾き (rad)
inline float X(float th) { return logf(tanf((3.14159265f + th) * 0.25f)); }
inline float Omega(float L) { return sqrtf(1.5f * G / (L > 1 ? L : 1)); }
inline float ThetaC(float hb, float L) { float c = -hb / (L > 1 ? L : 1); float a = acosf(c < -1 ? -1 : c); return a < 1.9f ? a : 1.9f; }
// 倒れ始めから先が地面に着くまでの秒
inline float Tc(float hb, float L) { return (X(ThetaC(hb, L)) - X(Theta0)) / Omega(L); }
}

// 棟 k を折って倒す (t0 = 崩れ始めた時刻・hfrac = 撃たれた高さの割合 (負 = 分からない)・dir16 = 倒れる向きの 16 方位 (負 = 棟の種で決める))。
// 向きは呼ぶ側が整数で渡す (三角関数の往復は端末ごとに最後の桁がずれ、方位の境目で隣へ倒れる)。
// 継ぎ目の頂点を折れる高さへ動かし、切り株と上の塊に印を書く。折れない棟は 0 を返す (呼ぶ側は mrp_flt_city_mark で沈み込ませる)。
// out = 折れた高さ (世界の y)・軸 x・軸 z・向き x・向き z・上の塊の長さ・先が着くまでの秒・落ちきるまでの秒・軸からの奥行き
MRP_API int32_t mrp_flt_city_topple(void* p, int32_t k, float t0, float hfrac, int32_t dir16, float* out)
{
    City* c = (City*)p;
    if (!c || k < 0 || k >= (int32_t)c->bld.size()) return 0;
    Bld& b = c->bld[k];
    if (b.seam == 0) return 0;
    Touch(*c, k);
    Mesh& m = c->mesh[b.mesh];
    float G = b.mn[1];
    float hb = b.seamY;
    if (b.seam == 1)
    {
        float hw = b.wallTop - G;
        float f = hfrac < 0 ? 0.5f : (hfrac < 0.3f ? 0.3f : (hfrac > 0.72f ? 0.72f : hfrac));
        hb = G + floorf(hw * f);
        // 継ぎ目 (下の箱の上の縁と蓋・上の箱の下の縁と底) を折れる高さへ
        for (int32_t i = b.v0; i < b.v1; i++)
        {
            V& v = m.v[i];
            if (fabsf(v.p[1] - b.seamY) > 0.01f) continue;
            // 壁の uv の縦は地面からの高さに比例する (焼いた街は階の倍率が掛かる) ので比で動かす。蓋と底の uv は xz
            if (v.n[1] == 0 && b.seamY - G > 1e-3f) v.uv[1] *= (hb - G) / (b.seamY - G);
            v.p[1] = hb;
        }
        b.seamY = hb;
    }
    // 向きは 16 方位 (シェーダへ 4 ビットで渡す)
    int dir = dir16 < 0 ? (int)(H((uint32_t)k * 2654435761u) & 15) : (dir16 & 15);
    float ang = dir * (6.2831853f / 16.0f), ux = cosf(ang), uz = sinf(ang);
    // 軸 = 上の塊の足跡を向きの方へ測った一番遠い所 (角なら角を通る)。上の塊の点はみな軸より後ろにあるので切り株へ食い込まない
    float ucx = (b.u[0] + b.u[2]) * 0.5f, ucz = (b.u[1] + b.u[3]) * 0.5f;
    float sup = b.sup[dir];
    float hx = ucx + ux * sup, hz = ucz + uz * sup;
    // 高さと折れた高さはシェーダへ 10 ビットずつの整数で渡すので、動きの計算も同じ丸めた値で (土煙と音の時刻をそろえる)
    float Ht = fminf(floorf(b.mx[1] - G + 0.5f), 1023.0f), hbr = fminf(floorf(hb - G + 0.5f), 1022.0f), L = Ht - hbr;
    if (L < 4) return 0;
    float cx = (b.mn[0] + b.mx[0]) * 0.5f, cz = (b.mn[2] + b.mx[2]) * 0.5f;
    // 印: 上の塊 = (t0・軸 x z・-(向き + 16 (折れた高さ + 1024 高さ)) - 1)・切り株 = (t0・中心・-(折れた高さ + 0.5) / 2048)
    float code = -((float)dir + 16.0f * (hbr + 1024.0f * Ht)) - 1.0f;
    float stump = -(hbr + 0.5f) / 2048.0f;
    for (int32_t i = b.v0; i < b.v1; i++)
    {
        V& v = m.v[i];
        if (i < b.vUp) { v.k[0] = t0; v.k[1] = cx; v.k[2] = cz; v.k[3] = stump; }
        else { v.k[0] = t0; v.k[1] = hx; v.k[2] = hz; v.k[3] = code; }
    }
    for (int32_t i = b.l0; i < b.l1; i++) c->lampMesh->v[i].uv[0] = 0;
    float tc = topple::Tc(hbr, L), thc = topple::ThetaC(hbr, L);
    float hmax = hbr + 2 * sup * sinf(thc);
    if (out)
    {
        out[0] = hb; out[1] = hx; out[2] = hz; out[3] = ux; out[4] = uz; out[5] = L;
        // 先が着いた後は重心の速さ (2ω sin(θc/2) × L/2) を初速に落ちる (シェーダと同じ)
        float v0 = 2 * topple::Omega(L) * sinf(thc * 0.5f) * L * 0.5f;
        out[6] = tc; out[7] = topple::Shake + tc + (sqrtf(v0 * v0 + 2 * topple::G * hmax) - v0) / topple::G; out[8] = 2 * sup;
    }
    return 1;
}

// 棟 k を塊に割って崩す (w = シム・hfrac = 撃たれた高さの割合 (負 = 分からない)・dir16 = 撃った向きの 16 方位 (負 = 種で決める))。
// 当たりの箱ごとに横 1〜3 × 縦の層 (高さ 10〜18) の升目に割り、塊をシムの剛体の表へ足して、棟の元の形は隠す。
// 撃たれた所の塊を砕いて支えを外すのはシム (StepDebris) が次の刻みでする。塊の枠が足りない・割れる箱が無い棟は 0 を返す
MRP_API int32_t mrp_flt_city_shatter(void* p, flt::World* w, int32_t k, float hfrac, int32_t dir16)
{
    City* c = (City*)p;
    if (!c || !w || k < 0 || k >= (int32_t)c->bld.size()) return 0;
    Bld& b = c->bld[k];
    float G = b.mn[1], Hb = b.mx[1] - G;
    if (Hb < 6) return 0;
    int si = -1;
    for (int i = 0; i < flt::MaxShatters; i++) if (!w->shatter[i].alive) { si = i; break; }
    // -1 = 枠が足りない (崩れ終わった塊を瓦礫へ移せば割れるかもしれない)・0 = この棟は割らない
    if (si < 0) return -1;
    // 層の厚さ (余裕の小さい端末は厚く = 塊が少ない)
    float ds = flt::DebrisDetail(w);
    float layerH = Hb / 20.0f; layerH = layerH < 10 ? 10 : (layerH > 18 ? 18 : layerH);
    layerH /= ds;
    // 割る箱と塊の数を先に数える (足りなければ割らない)
    struct Part { int box, nx, ny, nz, c0; };
    Part parts[16]; int pn = 0, total = 0;
    for (int i = 0; i < (int)c->box.size() && pn < 16; i++)
    {
        const flt::CityBox& bx = c->box[i];
        if (bx.bld != k) continue;
        float wx = bx.mx[0] - bx.mn[0], wz = bx.mx[2] - bx.mn[2], hy = bx.mx[1] - bx.mn[1];
        if (wx < 1 || wz < 1 || hy < 1) continue;
        int nx = (int)floorf(wx / 26.0f + 0.5f), nz = (int)floorf(wz / 26.0f + 0.5f), ny = (int)floorf(hy / layerH + 0.5f);
        nx = nx < 1 ? 1 : (nx > 3 ? 3 : nx); nz = nz < 1 ? 1 : (nz > 3 ? 3 : nz); ny = ny < 1 ? 1 : (ny > 40 ? 40 : ny);
        parts[pn++] = { i, nx, ny, nz, total };
        total += nx * ny * nz;
    }
    if (pn == 0) return 0;
    if (w->chunkN + total > flt::ChunkCap(w)) return -1;
    const Mesh& m = c->mesh[b.mesh];
    uint8_t col[4] = { 0, 0, 0, 0 };
    if (b.v1 > b.v0) memcpy(col, m.v[b.v0].c, 4);
    // 燃えている印 (0x40) と減らした窓の割合はそのまま塊へ (割れた瞬間に燃えた窓が普通の窓へ戻らない)
    int base = w->chunkN;
    float sx = 0, sz = 0;
    for (int pi = 0; pi < pn; pi++)
    {
        const Part& pt = parts[pi];
        const flt::CityBox& bx = c->box[pt.box];
        float hx = (bx.mx[0] - bx.mn[0]) / pt.nx * 0.5f, hy = (bx.mx[1] - bx.mn[1]) / pt.ny * 0.5f, hz = (bx.mx[2] - bx.mn[2]) / pt.nz * 0.5f;
        // 箱の中の軸 x は世界の (rc, 0, rs)。Hamilton の四元数で y 軸まわりに θ (x → (cos θ, 0, -sin θ)) なので θ = atan2(-rs, rc)
        float th = atan2f(-bx.rs, bx.rc);
        float qy = sinf(th * 0.5f), qw = cosf(th * 0.5f);
        float vol = 8 * hx * hy * hz;
        for (int iy = 0; iy < pt.ny; iy++)
            for (int iz = 0; iz < pt.nz; iz++)
                for (int ix = 0; ix < pt.nx; ix++)
                {
                    int ci = base + pt.c0 + (iy * pt.nz + iz) * pt.nx + ix;
                    flt::Chunk& ch = w->chunk[ci];
                    memset(&ch, 0, sizeof(ch));
                    float lx = bx.mn[0] + hx * (2 * ix + 1), ly = bx.mn[1] + hy * (2 * iy + 1), lz = bx.mn[2] + hz * (2 * iz + 1);
                    float wx = bx.pv[0] + bx.rc * lx - bx.rs * lz, wz = bx.pv[1] + bx.rs * lx + bx.rc * lz;
                    ch.p[0] = wx; ch.p[1] = ly; ch.p[2] = wz;
                    ch.p0[0] = wx; ch.p0[1] = ly; ch.p0[2] = wz;
                    sx += wx; sz += wz;
                    ch.q[1] = qy; ch.q[3] = qw;
                    ch.h[0] = hx; ch.h[1] = hy; ch.h[2] = hz;
                    ch.rc = bx.rc; ch.rs = bx.rs;
                    // 重さは体積に比例 (密度 1)。箱の回りにくさ I = m (b² + c²) / 3 (半分の大きさ)
                    ch.invM = 1.0f / vol;
                    ch.invI[0] = 3.0f / (vol * (hy * hy + hz * hz));
                    ch.invI[1] = 3.0f / (vol * (hx * hx + hz * hz));
                    ch.invI[2] = 3.0f / (vol * (hx * hx + hy * hy));
                    ch.vs = b.vs; ch.ground = G;
                    ch.state = 0; ch.shatter = si; ch.bld = k;
                    memcpy(ch.col, col, 4);
                    { uint32_t hs = H((uint32_t)ci * 2654435761u ^ (uint32_t)k * 40503u); ch.seed[0] = (uint8_t)hs; ch.seed[1] = (uint8_t)(hs >> 8); ch.seed[2] = (uint8_t)(hs >> 16); }
                    ch.faces = (uint8_t)((ix == 0 ? 1 : 0) | (ix == pt.nx - 1 ? 2 : 0) | (iy == 0 ? 4 : 0) | (iy == pt.ny - 1 ? 8 : 0) | (iz == 0 ? 16 : 0) | (iz == pt.nz - 1 ? 32 : 0));
                    // 下の塊: 箱の中は 1 つ下の層・一番下の層は地面 (-1) か、下にある別の箱の塊
                    ch.below = iy > 0 ? ci - pt.nz * pt.nx : -1;
                    ch.nb[0] = ix > 0 ? ci - 1 : -1;
                    ch.nb[1] = ix < pt.nx - 1 ? ci + 1 : -1;
                    ch.nb[2] = iz > 0 ? ci - pt.nx : -1;
                    ch.nb[3] = iz < pt.nz - 1 ? ci + pt.nx : -1;
                }
    }
    // 地面より上から始まる箱 (段の上の塔・屋上の機械室) の一番下の層は、真下にある塊に載る
    for (int pi = 0; pi < pn; pi++)
    {
        const flt::CityBox& bx = c->box[parts[pi].box];
        if (bx.mn[1] < G + 0.5f) continue;
        for (int i = 0; i < parts[pi].nx * parts[pi].nz; i++)
        {
            flt::Chunk& ch = w->chunk[base + parts[pi].c0 + i];
            float best = 1e30f; int bi = -1;
            for (int j = base; j < base + total; j++)
            {
                const flt::Chunk& o = w->chunk[j];
                if (o.p[1] >= ch.p[1]) continue;
                float top = o.p[1] + o.h[1];
                float dx = o.p[0] - ch.p[0], dz = o.p[2] - ch.p[2];
                float d = fabsf(top - (ch.p[1] - ch.h[1])) * 4 + sqrtf(dx * dx + dz * dz);
                if (d < best) { best = d; bi = j; }
            }
            ch.below = bi;
        }
    }
    w->chunkN = base + total;
    flt::MarkChunks(w, base, base + total);
    flt::Shatter& sh = w->shatter[si];
    memset(&sh, 0, sizeof(sh));
    float hf = hfrac < 0 ? 0.5f : (hfrac < 0.12f ? 0.12f : (hfrac > 0.9f ? 0.9f : hfrac));
    sh.c[0] = sx / total; sh.c[1] = sz / total;
    sh.hit[0] = sh.c[0]; sh.hit[1] = G + Hb * hf; sh.hit[2] = sh.c[1];
    int dir = dir16 < 0 ? (int)(H((uint32_t)k * 2654435761u) & 15) : (dir16 & 15);
    float ang = dir * (6.2831853f / 16.0f);
    sh.dir[0] = cosf(ang); sh.dir[1] = sinf(ang);
    sh.layerH = layerH; sh.bld = k; sh.c0 = base; sh.c1 = base + total; sh.alive = 1; sh.splitLeft = (int)(total * 2.5f * ds); // 割れて増えるのは最初の数まで (余裕の小さい端末は減らす)
    sh.bitsLeft = (int)(total * 1.5f * ds);   // 地面を打った塊がまく細かい欠片と鉄筋の数の上限
    Touch(*c, k);
    // 棟の元の形は隠す (k.w = -0.75 の頂点をシェーダが地面の下へ送る)・障害灯も消す
    for (int32_t i = b.v0; i < b.v1; i++) { V& v = c->mesh[b.mesh].v[i]; v.k[0] = 1; v.k[3] = -0.75f; }
    for (int32_t i = b.l0; i < b.l1; i++) c->lampMesh->v[i].uv[0] = 0;
    return total;
}

// 崩れ落ちた棟 k の当たりの箱を瓦礫の高さへ下げる (上の段は地面の下へ)。cut > 地面 = 折れた棟の切り株の高さ (それより上を消す)
MRP_API int32_t mrp_flt_city_flatten(void* p, int32_t k, float cut)
{
    City* c = (City*)p;
    if (!c || k < 0 || k >= (int32_t)c->bld.size()) return 0;
    Touch(*c, k);
    const Bld& b = c->bld[k];
    float H = b.mx[1] - b.mn[1];
    {
        float top = cut > b.mn[1] ? cut : b.mn[1] + RubbleTop(H);
        for (flt::CityBox& bx : c->box)
            if (bx.bld == k)
            {
                if (bx.mn[1] >= top) { bx.mn[1] = bx.mx[1] = b.mn[1] - 1000.0f; bx.bld = -2; } // 上の段は消える (地面の下へ)
                else if (bx.mx[1] > top) bx.mx[1] = top;
            }
    }
    return 1;
}

// シムへ貸す当たりの表 (街を消すまで有効)
MRP_API const flt::CityCol* mrp_flt_city_col(void* p) { return p ? &((City*)p)->col : nullptr; }

// 棟の数と、棟 k の頂点の範囲 (区画の番号・始め・終わり・障害灯の始め・終わり) と形の範囲 6 個
MRP_API int32_t mrp_flt_city_blds(void* p) { return p ? (int32_t)((City*)p)->bld.size() : 0; }
MRP_API int32_t mrp_flt_city_bld(void* p, int32_t k, int32_t* r5, float* b6)
{
    City* c = (City*)p;
    if (!c || k < 0 || k >= (int32_t)c->bld.size()) return 0;
    const Bld& b = c->bld[k];
    r5[0] = b.mesh; r5[1] = b.v0; r5[2] = b.v1; r5[3] = b.l0; r5[4] = b.l1;
    memcpy(b6, b.mn, 12); memcpy(b6 + 3, b.mx, 12);
    return 1;
}

// 作った区画の数。mesh 0 = 地面、続いて升ごとの街、最後に灯
MRP_API int32_t mrp_flt_city_count(void* p) { return p ? (int32_t)((City*)p)->mesh.size() : 0; }

// 区画 k の大きさ (頂点の数・添字の数・種類・範囲 6 個)
MRP_API int32_t mrp_flt_city_info(void* p, int32_t k, int32_t* vn, int32_t* in, float* bounds)
{
    City* c = (City*)p;
    if (!c || k < 0 || k >= (int32_t)c->mesh.size()) return -1;
    Mesh& m = c->mesh[k];
    *vn = (int32_t)m.v.size(); *in = (int32_t)m.i.size();
    memcpy(bounds, m.mn, 12); memcpy(bounds + 3, m.mx, 12);
    return m.kind;
}

// 小物の数 (6 つ) と種類ごとの最初の 1 つの位置 (x z × 6・整数に丸める)。確かめ用
MRP_API void mrp_flt_city_props(void* p, int32_t* out)
{
    City* c = (City*)p;
    for (int k = 0; k < 6; k++)
    {
        out[k] = c ? c->propN[k] : 0;
        out[6 + k * 2] = c ? (int32_t)c->propAt[k][0] : 0;
        out[7 + k * 2] = c ? (int32_t)c->propAt[k][1] : 0;
    }
}

MRP_API void mrp_flt_city_fill(void* p, int32_t k, uint8_t* verts, int32_t* idx)
{
    City* c = (City*)p;
    if (!c || k < 0 || k >= (int32_t)c->mesh.size()) return;
    Mesh& m = c->mesh[k];
    if (verts) memcpy(verts, m.v.data(), m.v.size() * sizeof(V));
    if (idx) memcpy(idx, m.i.data(), m.i.size() * sizeof(int32_t));
}

// 切る線で割った結果 (8 個: 割った回数・断面の板・前の頂点の数・後の頂点の数・一番大きい網目の頂点の数・順の崩れた面・割った面・予備)。確かめ用
MRP_API void mrp_flt_city_cut(void* p, int32_t* out)
{
    City* c = (City*)p;
    for (int k = 0; k < 8; k++) out[k] = c ? c->cutStat[k] : 0;
}

// 確かめ用: 次に作る焼いた街を切る線で割るか (0 = 割らない)
MRP_API void mrp_flt_city_cut_on(int32_t on) { cut::g_on = on != 0; }

// 壊した棟を全部元の姿へ戻す (街を組み直さずに使い回す)。out = 戻した棟の番号 (max 個まで)・戻り値 = 戻した棟の数。
// 呼ぶ側は out の棟の頂点の範囲をメッシュへ写し直す。out が null なら数だけ返して何もしない
MRP_API int32_t mrp_flt_city_reset(void* p, int32_t* out, int32_t max)
{
    City* c = (City*)p;
    if (!c) return 0;
    int32_t n = (int32_t)c->saved.size();
    if (!out || max < n) return n;
    for (int32_t i = 0; i < n; i++)
    {
        City::Saved& s = c->saved[i];
        c->bld[s.k] = s.bld;
        std::copy(s.v.begin(), s.v.end(), c->mesh[s.bld.mesh].v.begin() + s.bld.v0);
        std::copy(s.lamp.begin(), s.lamp.end(), c->lampMesh->v.begin() + s.bld.l0);
        for (auto& b : s.box) c->box[b.first] = b.second;
        c->touched[s.k] = 0;
        out[i] = s.k;
    }
    c->saved.clear();
    return n;
}

MRP_API void mrp_flt_city_destroy(void* p) { delete (City*)p; }
