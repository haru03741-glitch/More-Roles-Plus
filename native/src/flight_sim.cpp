#include "mrp_native.h"
#include "flight.h"
#include <math.h>
#include <string.h>
#include <stdlib.h>
#include <new>
#include <chrono>
#include <algorithm>

// 3D の艦隊戦のシム。固定刻み (60Hz) で自分の船・弾・当たりを進め、フレームの終わりに描く物を詰める。
// 遠くの船は時刻付きの状態の列を少し過去で補間する (切れたら外挿)。弾は撃った時の位置と速さだけで決まるので、通信は発射の出来事だけ

using namespace flt;

namespace
{
const float Step = 1.0f / 60.0f;
const int MaxSteps = 5;
const float Pi = 3.14159265358979f;
const float Deg = Pi / 180.0f;

struct V3 { float x, y, z; };
struct Q4 { float x, y, z, w; };

inline V3 v3(float x, float y, float z) { return { x, y, z }; }
inline V3 ld(const float* p) { return { p[0], p[1], p[2] }; }
inline void st(float* p, V3 v) { p[0] = v.x; p[1] = v.y; p[2] = v.z; }
inline Q4 ldq(const float* p) { return { p[0], p[1], p[2], p[3] }; }
inline void stq(float* p, Q4 q) { p[0] = q.x; p[1] = q.y; p[2] = q.z; p[3] = q.w; }
inline V3 operator+(V3 a, V3 b) { return { a.x + b.x, a.y + b.y, a.z + b.z }; }
inline V3 operator-(V3 a, V3 b) { return { a.x - b.x, a.y - b.y, a.z - b.z }; }
inline V3 operator*(V3 a, float s) { return { a.x * s, a.y * s, a.z * s }; }
inline float dot(V3 a, V3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
inline V3 cross(V3 a, V3 b) { return { a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x }; }
inline float len(V3 a) { return sqrtf(dot(a, a)); }
inline V3 norm(V3 a, V3 fb = { 0, 0, 1 })
{
    float l = len(a);
    return l > 1e-6f ? a * (1.0f / l) : fb;
}
inline V3 lerp(V3 a, V3 b, float t) { return a + (b - a) * t; }
inline float clampf(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }
inline float approach(float cur, float target, float rate, float dt) { return cur + (target - cur) * (1.0f - expf(-rate * dt)); }

inline Q4 qmul(Q4 a, Q4 b)
{
    return { a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
             a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z,
             a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x,
             a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z };
}
inline Q4 qaxis(V3 axis, float ang)
{
    float s = sinf(ang * 0.5f);
    return { axis.x * s, axis.y * s, axis.z * s, cosf(ang * 0.5f) };
}
inline Q4 qnorm(Q4 q)
{
    float l = sqrtf(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
    if (l < 1e-8f) return { 0, 0, 0, 1 };
    float k = 1.0f / l;
    return { q.x * k, q.y * k, q.z * k, q.w * k };
}
// Unity の Quaternion * Vector3 と同じ
inline V3 rot(Q4 q, V3 v)
{
    float x = q.x * 2, y = q.y * 2, z = q.z * 2;
    float xx = q.x * x, yy = q.y * y, zz = q.z * z, xy = q.x * y, xz = q.x * z, yz = q.y * z;
    float wx = q.w * x, wy = q.w * y, wz = q.w * z;
    return { (1 - (yy + zz)) * v.x + (xy - wz) * v.y + (xz + wy) * v.z,
             (xy + wz) * v.x + (1 - (xx + zz)) * v.y + (yz - wx) * v.z,
             (xz - wy) * v.x + (yz + wx) * v.y + (1 - (xx + yy)) * v.z };
}
inline Q4 qslerp(Q4 a, Q4 b, float t)
{
    float d = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    if (d < 0) { b = { -b.x, -b.y, -b.z, -b.w }; d = -d; }
    if (d > 0.9995f)
        return qnorm({ a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t });
    float th = acosf(d), s = sinf(th);
    float wa = sinf((1 - t) * th) / s, wb = sinf(t * th) / s;
    return { a.x * wa + b.x * wb, a.y * wa + b.y * wb, a.z * wa + b.z * wb, a.w * wa + b.w * wb };
}
// Unity の Quaternion.LookRotation と同じ (前 = fwd・上はなるべく up)
Q4 qlook(V3 fwd, V3 up)
{
    V3 f = norm(fwd);
    V3 r = cross(up, f);
    if (len(r) < 1e-5f) r = cross(v3(0, 1, 0), f);
    if (len(r) < 1e-5f) r = v3(1, 0, 0);
    r = norm(r);
    V3 u = cross(f, r);
    float m00 = r.x, m01 = u.x, m02 = f.x;
    float m10 = r.y, m11 = u.y, m12 = f.y;
    float m20 = r.z, m21 = u.z, m22 = f.z;
    float tr = m00 + m11 + m22;
    Q4 q;
    if (tr > 0)
    {
        float s = sqrtf(tr + 1.0f) * 2;
        q = { (m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25f * s };
    }
    else if (m00 > m11 && m00 > m22)
    {
        float s = sqrtf(1.0f + m00 - m11 - m22) * 2;
        q = { 0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s };
    }
    else if (m11 > m22)
    {
        float s = sqrtf(1.0f + m11 - m00 - m22) * 2;
        q = { (m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m02 - m20) / s };
    }
    else
    {
        float s = sqrtf(1.0f + m22 - m00 - m11) * 2;
        q = { (m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m10 - m01) / s };
    }
    return qnorm(q);
}

inline float rnd(World* w)
{
    w->rng = w->rng * 1664525u + 1013904223u;
    return (float)(w->rng >> 8) * (1.0f / 16777216.0f);
}

void Emit(World* w, int kind, int a, int b, int c, V3 p, float f)
{
    if (w->evN >= MaxEvents) return;
    w->ev[w->evN++] = { kind, a, b, c, p.x, p.y, p.z, f };
}

void SpawnBolt(World* w, int owner, V3 p, V3 v, float life, float dmg, int mine, int kind = 0, float size = 1.0f)
{
    // 輪の中で空いた所を探す (全部埋まっていれば一番古い所を上書き)
    int k = w->boltNext;
    for (int i = 0; i < MaxBolts; i++)
    {
        int j = (w->boltNext + i) % MaxBolts;
        if (!w->bolt[j].alive) { k = j; break; }
    }
    w->boltNext = (k + 1) % MaxBolts;
    Bolt& b = w->bolt[k];
    st(b.p, p); st(b.v, v);
    b.age = 0; b.life = life; b.owner = owner; b.alive = 1; b.mine = mine; b.dmg = dmg; b.kind = kind; b.size = size; b.whiz = 0;
}

inline float rr(World* w, float a, float b) { return a + (b - a) * rnd(w); }
inline V3 rdir(World* w)
{
    for (int i = 0; i < 8; i++)
    {
        V3 d = v3(rr(w, -1, 1), rr(w, -1, 1), rr(w, -1, 1));
        float l = len(d);
        if (l > 0.05f && l <= 1.0f) return d * (1.0f / l);
    }
    return v3(0, 1, 0);
}

Particle* Emit(World* w, int kind, V3 p, V3 v, float life, float s0, float s1, float drag, const uint8_t* c0, const uint8_t* c1, float delay = 0)
{
    int k = w->partNext;
    for (int i = 0; i < MaxParticles; i++)
    {
        int j = (w->partNext + i) % MaxParticles;
        if (!w->part[j].alive) { k = j; break; }
    }
    w->partNext = (k + 1) % MaxParticles;
    Particle& q = w->part[k];
    st(q.p, p); st(q.v, v);
    q.age = -delay; q.life = life; q.s0 = s0; q.s1 = s1; q.drag = drag; q.kind = kind; q.alive = 1; q.g = 0;
    memcpy(q.c0, c0, 4); memcpy(q.c1, c1, 4);
    return &q;
}

// 一瞬だけ周りを照らす光を置く。同じ key の前の光は置き換える (連射で光が積み上がらない)。
// 空きが無ければ一番明るさの残りが少ない光を上書きする
void AddLight(World* w, V3 p, float r, float cr, float cg, float cb, float life, int ship = -1, V3 lp = { 0, 0, 0 }, int key = -1)
{
    int k = -1;
    float worst = 1e30f;
    for (int i = 0; i < MaxLights; i++)
    {
        FlashLight& L = w->light[i];
        if (key >= 0 && L.alive && L.key == key) { k = i; break; }
        float left = L.alive ? (1.0f - L.age / L.life) * L.r : -1.0f;
        if (left < worst) { worst = left; k = i; }
    }
    FlashLight& L = w->light[k];
    st(L.p, p); st(L.lp, lp);
    L.c[0] = cr; L.c[1] = cg; L.c[2] = cb;
    L.r = r; L.age = 0; L.life = life; L.ship = ship; L.alive = 1; L.key = key;
}

// 弾が当たった所: 白い閃き → 当たった向きの逆へ跳ねる火花の筋 → 薄い煙
void FxHit(World* w, V3 p, V3 boltV)
{
    static const uint8_t flash0[4] = { 255, 250, 225, 0 }, flash1[4] = { 255, 160, 60, 0 };
    static const uint8_t spark0[4] = { 255, 225, 160, 0 }, spark1[4] = { 255, 90, 30, 0 };
    static const uint8_t smoke0[4] = { 60, 58, 62, 110 }, smoke1[4] = { 20, 20, 24, 0 };
    AddLight(w, p, 22.0f, 1.0f, 0.7f, 0.4f, 0.14f);
    V3 back = norm(boltV * -1.0f);
    Emit(w, 0, p, v3(0, 0, 0), 0.11f, 3.2f, 1.2f, 0, flash0, flash1);
    for (int i = 0; i < 10; i++)
    {
        V3 d = norm(back + rdir(w) * 0.9f);
        Emit(w, 1, p, d * rr(w, 28, 75), rr(w, 0.18f, 0.42f), 0.5f, 0.2f, 3.5f, spark0, spark1);
    }
    for (int i = 0; i < 2; i++)
        Emit(w, 7, p + rdir(w) * 0.6f, back * rr(w, 2, 5) + rdir(w), rr(w, 0.5f, 0.8f), 1.4f, 4.5f, 1.5f, smoke0, smoke1, 0.05f);
}

// 弾が路面に当たった所: 閃き → 路面に沿って低く跳ねる火花 → 舞い上がる細かいアスファルトの粉
void FxGround(World* w, V3 p, V3 boltV)
{
    static const uint8_t flash0[4] = { 255, 245, 215, 0 }, flash1[4] = { 255, 150, 60, 0 };
    static const uint8_t spark0[4] = { 255, 215, 150, 0 }, spark1[4] = { 255, 80, 25, 0 };
    static const uint8_t dust0[4] = { 58, 46, 48, 150 }, dust1[4] = { 20, 16, 18, 0 };
    AddLight(w, p + v3(0, 2, 0), 24.0f, 1.0f, 0.68f, 0.38f, 0.14f);
    Emit(w, 0, p + v3(0, 0.3f, 0), v3(0, 0, 0), 0.1f, 3.0f, 1.0f, 0, flash0, flash1);
    // 跳ね返りは入ってきた向きのまま上へ折れる (路面に沿った成分を残す)
    V3 bv = norm(boltV);
    V3 out = norm(v3(bv.x, fabsf(bv.y) * 0.6f + 0.25f, bv.z), v3(0, 1, 0));
    for (int i = 0; i < 8; i++)
        Emit(w, 1, p + v3(0, 0.2f, 0), (out + rdir(w) * 0.45f) * rr(w, 25, 70), rr(w, 0.18f, 0.4f), 0.45f, 0.15f, 1.6f, spark0, spark1);
    for (int i = 0; i < 3; i++)
        Emit(w, 7, p + rdir(w) * 0.8f + v3(0, 0.6f, 0), v3(rr(w, -3, 3), rr(w, 3, 7), rr(w, -3, 3)), rr(w, 0.9f, 1.6f), rr(w, 1.2f, 2.0f), rr(w, 4, 7), 1.2f, dust0, dust1, rr(w, 0, 0.05f));
}

// 弾が川面に当たった所: 水中で光る閃き → 打ち込まれた所から立つ水柱 (太い弾ほど高い) → 輪に広がる飛沫 → 落ちる細かいしぶきの霧
void FxWater(World* w, V3 p, V3 boltV, bool big)
{
    static const uint8_t flash0[4] = { 255, 230, 200, 0 }, flash1[4] = { 255, 120, 60, 0 };
    // 水は夜の街の赤い照り返しを受けた暗い色。粒は重なると明るさが足されるので、連射で同じ所に重なっても白く飽和しない暗さにする
    static const uint8_t spray0[4] = { 44, 37, 41, 140 }, spray1[4] = { 14, 10, 12, 0 };
    static const uint8_t mist0[4] = { 30, 25, 28, 110 }, mist1[4] = { 8, 6, 7, 0 };
    // 船 (幅 44) の大きさに見合う水柱: 普通の弾で高さ 15 ほど・太い弾はその 1.8 倍
    float k = big ? 4.5f : 2.5f;
    AddLight(w, p + v3(0, 1, 0), 9.0f * k, 1.0f, 0.62f, 0.4f, 0.1f);
    Emit(w, 0, p + v3(0, 0.2f, 0), v3(0, 0, 0), 0.08f, 2.4f * k, 0.8f, 0, flash0, flash1);
    V3 bv = norm(boltV);
    // 水柱: 粒を少しずつ遅らせて出し、先に出た粒ほど高く上がって縦に伸びた柱になる
    for (int i = 0; i < 6; i++)
        Emit(w, 7, p + v3(rr(w, -0.3f, 0.3f), 0.3f, rr(w, -0.3f, 0.3f)), v3(bv.x * 2 + rr(w, -1, 1), rr(w, 12, 26) * k, bv.z * 2 + rr(w, -1, 1)),
             rr(w, 0.7f, 1.1f), rr(w, 0.35f, 0.6f) * k, rr(w, 1.0f, 1.8f) * k, 3.2f, spray0, spray1, i * 0.025f);
    for (int i = 0; i < 6; i++)
    {
        float a = rr(w, 0, 6.2831853f);
        Emit(w, 7, p + v3(0, 0.2f, 0), v3(cosf(a) * rr(w, 6, 12), rr(w, 3, 7), sinf(a) * rr(w, 6, 12)) * k,
             rr(w, 0.5f, 0.9f), 0.5f, 1.4f * k, 2.4f, spray0, spray1, 0.0f);
    }
    // 粒に重力は無いので、水柱の頂から落ちる粒は遅らせて上から下向きに出す
    for (int i = 0; i < 4; i++)
        Emit(w, 7, p + v3(rr(w, -1.5f, 1.5f), rr(w, 4, 6.5f) * k, rr(w, -1.5f, 1.5f)), v3(rr(w, -2, 2), -rr(w, 9, 14) * k * 0.7f, rr(w, -2, 2)),
             0.55f, 0.8f * k, 0.5f * k, 0.0f, spray0, spray1, rr(w, 0.3f, 0.45f));
    for (int i = 0; i < 1; i++)
        Emit(w, 7, p + rdir(w) * 1.2f + v3(0, 1.5f, 0), v3(rr(w, -2, 2), rr(w, 1, 3), rr(w, -2, 2)), rr(w, 1.6f, 2.6f), rr(w, 2.0f, 3.0f) * k, rr(w, 5, 8) * k, 0.4f, mist0, mist1, rr(w, 0, 0.05f));
}

void AddFrag(World* w, V3 p, V3 v, float life, float size, int model, const uint8_t* c0, const uint8_t* c1, int kind);

// 爆発 (船が落ちる・弾薬や燃料に火が回る)。閃光 → 火が一気に噴き出して勢いを失う → 中から火が湧き直しながら膨らみ、外側から冷めて黒煙に変わる →
// 焼けた破片が煙の尾を引いて飛び、火の粉が遠くまで散る。火は丸く均等には広がらない: 裂け目の向き (3 つ) へ多く噴き、形がいびつになる。
// ship: 1 = 船が落ちた爆発 (大きければ少し遅れて小さな爆発が 2〜3 つ続く・音の出来事を出す) / 2 = その遅れて続く爆発 / 0 = それ以外 (車・ビル・被弾)。
// 距離での揺れ・遠くへ散る火の粉・燃え続ける光は船の爆発だけ (街を薙ぐ時の小さな爆発で枠と揺れを埋めない)。vel = 爆ぜた物の速さ (火と煙が少し流れる)。
// 粒の数は大きさに関わらずほぼ同じ (小さい爆発は連なって出る)。尾を引く破片と遠くへ散る火の粉は大きい爆発だけ
void FxExplode(World* w, V3 p, float sc, int ship, V3 vel)
{
    static const uint8_t flash0[4] = { 255, 255, 240, 0 }, flash1[4] = { 255, 190, 90, 0 };
    static const uint8_t fire0[4] = { 255, 235, 170, 150 }, fire1[4] = { 200, 60, 20, 210 }; // 火の塊は後ろの塊を隠す (重ねて白く飛ばさず、塊の形を残す)
    static const uint8_t core0[4] = { 255, 250, 225, 90 }, core1[4] = { 255, 150, 60, 170 };  // 噴き出した直後の白く熱い火
    static const uint8_t late0[4] = { 255, 200, 120, 170 }, late1[4] = { 150, 40, 14, 220 };  // 中から湧き直す火 (煤が混じって暗い)
    static const uint8_t smoke0[4] = { 72, 66, 64, 210 }, smoke1[4] = { 10, 9, 10, 30 }; // 光を受ける黒煙 (爆発の火に照らされる)
    static const uint8_t deb0[4] = { 255, 220, 150, 0 }, deb1[4] = { 255, 80, 20, 0 };
    static const uint8_t char0[4] = { 58, 52, 48, 240 }, char1[4] = { 26, 24, 22, 220 };
    bool big = sc >= 0.45f;
    V3 toCam = p - ld(w->camP);
    float camD = sqrtf(dot(toCam, toCam));
    // カメラが火の玉の中に入ると画面が一色で埋まる。火の玉の半径より近い爆発は、見ている向きの先へ半径の分だけ離して出す
    float clear = 30.0f * sc;
    if (camD < clear)
    {
        V3 away = camD > 1e-3f ? toCam * (1.0f / camD) : rot(ldq(w->camQ), v3(0, 0, 1));
        p = ld(w->camP) + away * clear;
        camD = clear;
    }
    // 近い爆発ほど画面が揺れる (大きい爆発ほど遠くまで届く)
    float near_ = clampf(1.0f - camD / (650.0f * (sc < 0.4f ? 0.4f : sc)), 0, 1);
    if (ship) w->shake += 1.7f * (sc < 1.5f ? sc : 1.5f) * near_ * near_;
    if (ship == 1) Emit(w, EvBoom, -1, 0, 1, p, sc);
    Emit(w, 0, p, v3(0, 0, 0), 0.12f, 34 * sc, 15 * sc, 0, flash0, flash1);
    AddLight(w, p, 190.0f * sc, 1.0f, 0.72f, 0.42f, 0.45f);
    // 燃え続ける火が周りを照らし続ける
    if (big && ship) AddLight(w, p, 120.0f * sc, 1.0f, 0.5f, 0.2f, 1.6f + 0.6f * (sc < 1.5f ? sc : 1.5f));
    V3 lobe[3] = { rdir(w), rdir(w), rdir(w) };
    V3 drift = vel * 0.6f;
    // 白く熱い火: 裂け目から速く噴き出し、0.1 秒ほどで止まる (速さ ÷ 抵抗 = 届く距離)
    for (int i = 0; i < 6; i++)
    {
        V3 d = norm(rdir(w) * 0.5f + lobe[i % 3] * rr(w, 0.6f, 1.3f), lobe[i % 3]);
        Emit(w, 8, p + d * rr(w, 0, 2 * sc), drift + d * rr(w, 70, 150) * sc, rr(w, 0.22f, 0.4f), rr(w, 3, 5) * sc, rr(w, 8, 12) * sc, 9.0f, core0, core1);
    }
    for (int i = 0; i < 14; i++)
    {
        V3 d = norm(rdir(w) + lobe[i % 3] * rr(w, 0.0f, 1.2f), lobe[i % 3]);
        Emit(w, 8, p + d * rr(w, 0, 4 * sc), drift + d * rr(w, 40, 110) * sc, rr(w, 0.7f, 1.3f), rr(w, 4, 7) * sc, rr(w, 12, 20) * sc, 6.5f, fire0, fire1, rr(w, 0, 0.08f));
    }
    // 中から湧き直す火: 最初の火が勢いを失った後、少し遅れて内側から膨らむ (火の玉が沸き返って長く燃える)
    for (int i = 0; i < (big && ship ? 9 : 4); i++)
    {
        V3 d = norm(rdir(w) + lobe[i % 3] * rr(w, 0.0f, 0.8f), lobe[i % 3]);
        Emit(w, 8, p + d * rr(w, 2, 9) * sc, drift + d * rr(w, 14, 46) * sc, rr(w, 0.8f, 1.5f), rr(w, 5, 8) * sc, rr(w, 13, 21) * sc, 3.2f, late0, late1, rr(w, 0.12f, 0.55f));
    }
    for (int i = 0; i < 14; i++)
    {
        V3 d = norm(rdir(w) + lobe[i % 3] * rr(w, 0.0f, 1.0f), lobe[i % 3]);
        // 黒煙は火の玉が冷めた外側から出て (火の真ん中に黒い塊を置かない)、火が消えた後も数秒その場に残ってゆっくり広がる
        Emit(w, 7, p + d * rr(w, 5, 12) * sc, drift + d * rr(w, 22, 60) * sc, rr(w, 2.8f, 5.0f), rr(w, 5, 8) * sc, rr(w, 16, 27) * sc, 4.5f, smoke0, smoke1, rr(w, 0.25f, 0.7f));
    }
    for (int i = 0; i < 40; i++)
    {
        V3 d = rdir(w);
        Emit(w, 1, p + d * rr(w, 0, 3 * sc), drift + d * rr(w, 50, 170) * sc, rr(w, 0.35f, 1.0f), 0.9f * sc, 0.3f * sc, 1.6f, deb0, deb1);
    }
    // 遠くまで散る火の粉: 抵抗が小さく、冷めながら長く飛ぶ
    if (big && ship)
        for (int i = 0; i < 22; i++)
        {
            V3 d = norm(rdir(w) + lobe[i % 3] * rr(w, 0.0f, 0.7f), lobe[i % 3]);
            Emit(w, 1, p + d * rr(w, 0, 4 * sc), drift + d * rr(w, 70, 240) * sc, rr(w, 1.1f, 2.4f), 0.75f * sc, 0.12f * sc, 0.55f, deb0, deb1, rr(w, 0, 0.05f));
        }
    // 柱が街を薙ぐ時などは爆発が続けて起きる。破片は 0.3 秒に 1 回の爆発だけが出す (船が落ちる大きい爆発は必ず出す)
    if (big && (sc >= 1.0f || w->time - w->fragBurstAt >= 0.3))
    {
        w->fragBurstAt = w->time;
        int frags = 3 + (int)(3.0f * (sc < 1.5f ? sc : 1.5f));
        for (int i = 0; i < frags; i++)
        {
            V3 d = norm(rdir(w) + lobe[i % 3] * rr(w, 0.3f, 1.0f), lobe[i % 3]);
            AddFrag(w, p + d * (3.0f * sc), drift + d * rr(w, 28, 70) * sc, rr(w, 1.5f, 2.6f), rr(w, 0.7f, 1.3f) * sc, 0, char0, char1, 2);
        }
    }
    // 弾薬や燃料に火が回る: 少し遅れて、ずれた所で小さな爆発が続く
    if (ship == 1 && sc >= 1.0f)
    {
        int n = 2 + (rnd(w) < 0.5f ? 1 : 0);
        double at = w->time;
        for (int i = 0; i < n; i++)
        {
            at += rr(w, 0.13f, 0.34f);
            for (int k = 0; k < MaxLateBooms; k++)
            {
                auto& b = w->lateBoom[k];
                if (b.alive) continue;
                V3 d = norm(rdir(w) + lobe[i % 3] * 0.8f, lobe[i % 3]);
                st(b.p, p + d * rr(w, 7, 16) * sc + drift * (float)(at - w->time) * 0.3f);
                st(b.v, drift * 0.4f);
                b.at = at; b.sc = sc * rr(w, 0.38f, 0.6f); b.alive = 1;
                break;
            }
        }
    }
}

void StepLateBooms(World* w)
{
    for (int k = 0; k < MaxLateBooms; k++)
    {
        auto& b = w->lateBoom[k];
        if (!b.alive || w->time < b.at) continue;
        b.alive = 0;
        FxExplode(w, ld(b.p), b.sc, 2, ld(b.v));
    }
}

// 砲台の光線が届いた所で小惑星が砕ける: 短い閃き → 灰褐色の岩の欠片が光線の向きへ散って回る → 細かい砂の雲 (岩は光らない)
void FxRock(World* w, V3 p, V3 dir)
{
    static const uint8_t flash0[4] = { 255, 230, 190, 0 }, flash1[4] = { 255, 120, 60, 0 };
    static const uint8_t rock0[4] = { 92, 84, 76, 235 }, rock1[4] = { 52, 48, 46, 200 };
    static const uint8_t rockb0[4] = { 120, 108, 92, 235 }, rockb1[4] = { 66, 60, 54, 200 };
    static const uint8_t ember0[4] = { 255, 170, 90, 0 }, ember1[4] = { 200, 50, 20, 0 };
    static const uint8_t dust0[4] = { 38, 35, 33, 110 }, dust1[4] = { 16, 15, 15, 0 };
    Emit(w, 0, p, v3(0, 0, 0), 0.12f, 9.0f, 4.0f, 0, flash0, flash1);
    for (int i = 0; i < 18; i++)
    {
        V3 d = norm(dir * 0.6f + rdir(w));
        float s = rr(w, 0.7f, 2.0f);
        Emit(w, 2, p + d * rr(w, 0, 1.5f), d * rr(w, 6, 22), rr(w, 1.6f, 3.2f), s, s * 0.8f, 0.25f, (i & 1) ? rock0 : rockb0, (i & 1) ? rock1 : rockb1);
    }
    for (int i = 0; i < 10; i++)
    {
        V3 d = norm(dir * 0.4f + rdir(w));
        Emit(w, 1, p, d * rr(w, 30, 70), rr(w, 0.2f, 0.45f), 0.45f, 0.15f, 3.0f, ember0, ember1);
    }
    for (int i = 0; i < 6; i++)
    {
        V3 d = rdir(w);
        Emit(w, 7, p + d * rr(w, 0, 2), d * rr(w, 2, 6) + dir * 3.0f, rr(w, 1.8f, 3.0f), rr(w, 3, 5), rr(w, 8, 12), 0.6f, dust0, dust1, rr(w, 0.03f, 0.15f));
    }
}

// ゴミの口から捨てたゴミ: 箱の紙・袋・水色の容器・暗い屑が口の向きへ押し出され、船の速さを持ったまま回りながら後ろへ離れていく
void FxGarbage(World* w, V3 p, V3 dir, V3 shipV)
{
    static const uint8_t box0[4] = { 196, 158, 106, 245 }, box1[4] = { 150, 120, 84, 235 };
    static const uint8_t bag0[4] = { 96, 98, 106, 245 }, bag1[4] = { 66, 68, 74, 235 };
    static const uint8_t can0[4] = { 120, 210, 230, 245 }, can1[4] = { 80, 150, 170, 235 };
    static const uint8_t junk0[4] = { 72, 58, 52, 245 }, junk1[4] = { 48, 40, 38, 235 };
    static const uint8_t puff0[4] = { 34, 34, 36, 60 }, puff1[4] = { 12, 12, 14, 0 };
    const uint8_t* c0[4] = { box0, bag0, can0, junk0 };
    const uint8_t* c1[4] = { box1, bag1, can1, junk1 };
    for (int i = 0; i < 26; i++)
    {
        V3 d = norm(dir + rdir(w) * 0.45f);
        int k = i % 4;
        float s = rr(w, 0.3f, k == 1 ? 0.75f : 0.55f);
        Emit(w, 3, p + d * rr(w, 0, 0.4f), shipV + d * rr(w, 3.5f, 9.0f), rr(w, 3.0f, 5.0f), s, s, 0.05f, c0[k], c1[k], rr(w, 0, 0.25f));
    }
    // 中の空気が抜ける薄い白いもや (すぐ散る)
    for (int i = 0; i < 4; i++)
    {
        V3 d = norm(dir + rdir(w) * 0.3f);
        Emit(w, 7, p, shipV + d * rr(w, 4, 8), rr(w, 0.5f, 0.9f), 0.8f, 2.6f, 1.5f, puff0, puff1);
    }
}

// 化物の力が起こす風 (場面の座標の点 p での速さ m/秒)。巣を回る渦・巣へ吸い込む/吹き出す流れ・外へ走る突風の前線・
// 巣のまわりの吹き下ろし (地面に当たって外へ広がる)。ビルの谷 (低い所) は弱い。乱れは時刻と場所の正弦の和
// (乱数を使わないので、どの画面でも同じ場所は同じ風)。合計を上限で切る (逆らえば必ず進める)
V3 WindAt(const World* w, V3 p)
{
    const float* x = w->wx;
    if (x[11] <= 0) return v3(0, 0, 0);
    float dx = p.x - x[0], dz = p.z - x[1];
    float r = sqrtf(dx * dx + dz * dz) + 1e-3f;
    float ux = dx / r, uz = dz / r;
    float rp = x[3] > 1 ? x[3] : 1;
    float vt = x[2] * (r / rp) * expf(1.0f - r / rp);
    float vr = x[4] / (1.0f + r / 1500.0f) * clampf(r / 250.0f, 0, 1);
    if (x[5] > 0 && x[7] > 1)
    {
        float f = (r - x[5]) / x[7];
        vr += x[6] * expf(-f * f);
    }
    float G = w->prm[PGroundY] > -1e5f ? w->prm[PGroundY] : 0.0f;
    float hgt = p.y - G > 0 ? p.y - G : 0;
    float db = x[8] * expf(-r / 2200.0f);
    float vy = -db * clampf(hgt / 150.0f, 0, 1);
    vr += db * 1.2f * expf(-hgt / 250.0f) * clampf(r / 400.0f, 0, 1);
    float low = 0.45f + 0.55f * clampf(hgt / 300.0f, 0, 1);
    V3 v = v3((ux * vr - uz * vt) * low, vy, (uz * vr + ux * vt) * low);
    if (x[9] > 0)
    {
        float t = (float)fmod(w->time, 3600.0);
        float a = x[9] * len(v) * 0.35f;
        v.x += a * (sinf(t * 1.7f + p.z * 0.004f) + 0.5f * sinf(t * 4.3f + p.x * 0.011f));
        v.y += a * 0.5f * sinf(t * 2.3f + p.x * 0.005f + 0.7f);
        v.z += a * (sinf(t * 1.3f + p.x * 0.003f + 1.1f) + 0.5f * sinf(t * 3.7f + p.z * 0.009f + 2.0f));
    }
    float L = len(v);
    if (L > x[11]) v = v * (x[11] / L);
    return v;
}

void StepParticles(World* w, float dt)
{
    bool wind = w->wx[11] > 0;
    for (int i = 0; i < MaxParticles; i++)
    {
        Particle& q = w->part[i];
        if (!q.alive) continue;
        q.age += dt;
        if (q.age < 0) continue;
        if (q.age >= q.life) { q.alive = 0; continue; }
        V3 v = ld(q.v);
        V3 p = ld(q.p) + v * dt;
        // 軽い物 (煙・もや・火の粉・花びら) は風に流される (重い欠片は流されない)
        if (wind && q.g <= 0) p = p + WindAt(w, p) * dt;
        v = v * expf(-q.drag * dt);
        // 重さのある欠片は放物線で落ち、路面で跳ねて転がり止まる (跳ね返りは 0.25・路面に沿う速さは半分に)
        if (q.g > 0)
        {
            v.y -= q.g * dt;
            float gy = w->prm[PGroundY];
            if (gy > -1e5f && p.y < gy)
            {
                p.y = gy;
                if (v.y < 0) v = v3(v.x * 0.5f, v.y < -3.0f ? -v.y * 0.25f : 0.0f, v.z * 0.5f);
            }
        }
        st(q.p, p);
        st(q.v, v);
    }
}

inline void PutQuad(uint8_t* out, int n, const V3* vs, const uint8_t* col, const float (*uv)[2])
{
    for (int k = 0; k < 4; k++)
    {
        uint8_t* o8 = out + (size_t)(n * 4 + k) * BoltStride;
        float f3[3] = { vs[k].x, vs[k].y, vs[k].z };
        memcpy(o8, f3, 12);
        memcpy(o8 + 12, col, 4);
        memcpy(o8 + 16, uv[k], 8);
    }
}

// 頂点ごとに色の違う板 (立体の殻の面: 面の向きで決まる明るさを頂点の間で滑らかにつなぐ)
inline void PutQuadC(uint8_t* out, int n, const V3* vs, const uint8_t (*col)[4], const float (*uv)[2])
{
    for (int k = 0; k < 4; k++)
    {
        uint8_t* o8 = out + (size_t)(n * 4 + k) * BoltStride;
        float f3[3] = { vs[k].x, vs[k].y, vs[k].z };
        memcpy(o8, f3, 12);
        memcpy(o8 + 12, col[k], 4);
        memcpy(o8 + 16, uv[k], 8);
    }
}

// 火花・炎・煙と宇宙の塵の板を書く。丸い板の uv は 0〜1、筋の板は uv.x に 2 を足して形をシェーダへ伝える。
// 固い欠片 (kind 2 = 岩・3 = ゴミ) は uv.x から 4 を引き、uv.y に形の番号 × 2 を足す (シェーダが角ばった形を選ぶ・0 の四角い切れ端はゴミだけ)。板は粒ごとの速さで回す
int WriteFlames(World* w, FrameArgs* a, V3 cam, V3 cr, V3 cu);
int WriteMuzzle(World* w, FrameArgs* a, int n, V3 cam, V3 cr, V3 cu);
int WriteAbyss(World* w, FrameArgs* a, int n, V3 cam, V3 cr, V3 cu);
int WriteFreeBeams(World* w, FrameArgs* a, int n, V3 cam, V3 cu);
int WriteBloom(World* w, FrameArgs* a, int n, V3 cam, V3 cu);
int WriteSag(World* w, FrameArgs* a, int n, V3 cam, V3 cr, V3 cu);

static inline uint32_t Hash32(uint32_t x);

// 街の低い所に漂う霧の塊。升ごとに種から決まる (状態を持たない・どの端末でも同じ所)。
// 動かない霧の横を抜けると、近い塊ほど速く後ろへ流れて自分の速さが分かる。カメラが塊の中に入る前に薄れて消える (画面を幕で埋めない)
static int WriteMist(World* w, FrameArgs* a, int n, V3 cam, V3 cr)
{
    const float* P = w->prm;
    float k = P[PMist];
    if (k < 0.01f || P[PGroundY] < -1e5f) return n;
    const float C = 120.0f, R = 560.0f, G = P[PGroundY];
    static const float uvMist[4][2] = { { -10, 0 }, { -9, 0 }, { -9, 1 }, { -10, 1 } };
    float tm = (float)fmod(w->time, 3600.0);
    // 化物の風で霧の場ごと流れる (流れた量だけ升をずらして読む)
    float ox = w->windAcc[0], oz = w->windAcc[2];
    int x0 = (int)floorf((cam.x - ox - R) / C), x1 = (int)floorf((cam.x - ox + R) / C);
    int z0 = (int)floorf((cam.z - oz - R) / C), z1 = (int)floorf((cam.z - oz + R) / C);
    uint8_t* out = a->fxVerts;
    for (int ly = 0; ly < 3; ly++)
    {
        // 低いほど多い (地面を這う層・ビルの谷の中ほど・低い屋上の高さ)
        float base = G + 6.0f + ly * 70.0f, dens = ly == 0 ? 0.7f : (ly == 1 ? 0.4f : 0.2f);
        if (cam.y - base > R) continue;
        for (int ix = x0; ix <= x1; ix++)
            for (int iz = z0; iz <= z1 && n < a->fxCap; iz++)
            {
                uint32_t h = Hash32((uint32_t)ix * 73856093u ^ (uint32_t)iz * 19349663u ^ (uint32_t)(ly + 1) * 83492791u ^ 0x5eedu);
                if ((h & 0xffff) * (1.0f / 65536.0f) > dens) continue;
                uint32_t h2 = Hash32(h ^ 0x9e3779b9u), h3 = Hash32(h2 ^ 0x85ebca6bu);
                float u1 = (h2 & 0xffff) * (1.0f / 65536.0f), u2 = (h2 >> 16) * (1.0f / 65536.0f), u3 = (h3 & 0xffff) * (1.0f / 65536.0f), u4 = (h3 >> 16) * (1.0f / 65536.0f);
                float hw = (ly == 0 ? 28.0f : 45.0f) + (ly == 0 ? 40.0f : 70.0f) * u4, hh = hw * (0.3f + 0.15f * u3); // 地面の層は道の幅に収まる大きさ
                // 風でゆっくり流れる (升の中を行き来する)
                V3 p = v3((ix + u1) * C + 18.0f * sinf(tm * 0.045f + u3 * 6.28f) + ox, base + hh * 0.6f + 45.0f * u3 * u3, (iz + u2) * C + 14.0f * sinf(tm * 0.037f + u4 * 6.28f) + oz);
                V3 rel = p - cam;
                float dist = len(rel);
                float far = clampf(1.0f - (dist - R * 0.55f) / (R * 0.45f), 0, 1);
                float near = clampf((dist - hw * 0.45f) / (hw * 0.9f), 0, 1);
                float al = fminf(far * near * k, 1.0f);
                if (al < 0.02f) continue;
                // 横は水平に保つ (カメラが傾いても霧の層は傾かない)・縦はカメラへ向ける
                V3 tc = rel * (-1.0f / (dist + 1e-3f));
                V3 rx = norm(cross(v3(0, 1, 0), tc), cr);
                V3 uy = norm(cross(tc, rx), v3(0, 1, 0));
                V3 r = rx * hw, u = uy * hh;
                V3 vs[4] = { p - r - u, p + r - u, p + r + u, p - r + u };
                // 下の街の赤い明かりを受けて少し光り、後ろを薄く隠す (乗算済み)
                uint8_t col[4] = { (uint8_t)(84 * al), (uint8_t)(23 * al), (uint8_t)(26 * al), (uint8_t)(150 * al) };
                PutQuad(out, n++, vs, col, uvMist);
            }
    }
    return n;
}

void WriteFx(World* w, FrameArgs* a, V3 cam, Q4 camQ, V3 shipV)
{
    const float* P = w->prm;
    uint8_t* out = a->fxVerts;
    V3 cr = rot(camQ, v3(1, 0, 0)), cu = rot(camQ, v3(0, 1, 0));
    // 噴射口の炎を先に書く (粒が枠を使い切っても炎は欠けない)
    int n = WriteFlames(w, a, cam, cr, cu);
    n = WriteMuzzle(w, a, n, cam, cr, cu);
    n = WriteAbyss(w, a, n, cam, cr, cu);
    n = WriteFreeBeams(w, a, n, cam, cu);
    n = WriteBloom(w, a, n, cam, cu);
    n = WriteSag(w, a, n, cam, cr, cu);
    n = WriteMist(w, a, n, cam, cr);
    static const float uvRound[4][2] = { { 0, 0 }, { 1, 0 }, { 1, 1 }, { 0, 1 } };
    static const float uvStreak[4][2] = { { 2, 0 }, { 2, 1 }, { 3, 1 }, { 3, 0 } };
    static const float uvFace[4][2] = { { -17, 16 }, { -16, 16 }, { -16, 17 }, { -17, 17 } }; // 立体の欠片の面 (形 8 = 面いっぱい)
    // 粒は遠い物から書く (深さを書かないので、書いた順に重なる。火の塊と煙は後ろを隠すので、手前の物を後に書く)
    static int order[MaxParticles];
    static float key[MaxParticles];
    int on = 0, solid = 0;
    for (int i = 0; i < MaxParticles; i++)
    {
        const Particle& q = w->part[i];
        if (!q.alive || q.age < 0) continue;
        V3 rel = ld(q.p) - cam;
        key[i] = dot(rel, rel);
        order[on++] = i;
        if (q.kind == 2) solid++;
    }
    // 塊を箱で書くのは近い 256 個まで (1 個で面が 3 枚。枠を使い切ると粒の後に書く塵が欠ける)。それより遠い塊は薄い板 1 枚で書く
    int plates = solid > 256 ? solid - 256 : 0;
    std::sort(order, order + on, [](int x, int y) { return key[x] > key[y]; });
    for (int oi = 0; oi < on && n < a->fxCap; oi++)
    {
        int i = order[oi];
        const Particle& q = w->part[i];
        float t = q.age / q.life;
        float g = 1.0f - (1.0f - t) * (1.0f - t);
        float size = q.s0 + (q.s1 - q.s0) * g;
        float fade = t < 0.6f ? 1.0f : (1.0f - t) / 0.4f;
        V3 p = ld(q.p) + ld(q.v) * w->acc;
        // カメラのすぐ前を抜ける噴射のガスは薄くする (近い板は画面を埋めて白い幕になる・爆発の閃光は撃墜した船を隠すので薄くしない)
        if (q.kind == 4) fade *= clampf((len(p - cam) - size - 4.0f) / 14.0f, 0, 1);
        // 煙と土煙も、カメラが中へ入ると画面を覆う板になるので、近いほど薄くする
        if (q.kind == 7) fade *= clampf((len(p - cam) - size * 0.6f - 2.0f) / (size * 0.8f + 10.0f), 0, 1);
        if (fade <= 0) continue;
        // 噴射のガスは球として描くと 1 つずつが明るく重なるので、色を半分にする
        if (q.kind == 4) fade *= 0.5f;
        uint8_t col[4];
        for (int k = 0; k < 4; k++) col[k] = (uint8_t)((q.c0[k] + (q.c1[k] - q.c0[k]) * t) * fade);
        V3 vs[4];
        if (q.kind == 0)
        {
            V3 r = cr * size, u = cu * size;
            vs[0] = p - r - u; vs[1] = p + r - u; vs[2] = p + r + u; vs[3] = p - r + u;
            PutQuad(out, n++, vs, col, uvRound);
        }
        else if (q.kind == 7 || q.kind == 8 || q.kind == 4)
        {
            // 光を受ける煙と灰 (7)・火の塊 (8)・噴射のガス (4): 板はカメラへ向けるが、シェーダが板を球として扱い、
            // 球の面の世界での向きから模様と陰を出す (見る向きを変えると、球を回り込んだように模様も陰も動く)。
            // uv.y の 2 ごとが粒の番号 (粒ごとに模様を変える)。
            // 路面より下へは潜らせない (板が地面に刺さった直線の切れ目を出さない): 中心を路面の上へ持ち上げる。
            // 川の上では水面 (路面より低い) を地面として扱う
            float gy = P[PGroundY];
            if (gy > -1e5f)
            {
                if (CityWet(w->city, p.x, p.z)) gy -= w->city->wetDip;
                if (p.y < gy + size * 0.55f) p.y = gy + size * 0.55f;
            }
            // 煙は板をカメラの方へ大きさの半分だけ寄せる (真ん中が壁のすぐ外の煙も、板の面が壁の手前に来て刺さった直線が出ない)
            if (q.kind == 7)
            {
                V3 tc = cam - p;
                float dl = len(tc);
                if (dl > 1e-3f) p = p + tc * (fminf(size * 0.5f, dl * 0.4f) / dl);
            }
            float sd = (float)(i & 31) * 2.0f, ux = q.kind == 7 ? -14.0f : -20.0f;
            float uvp[4][2] = { { ux, sd }, { ux + 1.0f, sd }, { ux + 1.0f, sd + 1.0f }, { ux, sd + 1.0f } };
            if ((q.kind == 7 || q.kind == 8) && P[PSmokeLook] > 0.5f)
            {
                // 流体シミュレーションを焼いた煙の連番: 寿命の割合でコマを選ぶ (1 つの煙に 32 コマ・次のコマへは 8 段で混ぜる)。
                // uv.y の 2 ごと = コマ + 32 × 煙の種 (2 つ) + 64 × 向き (16 通り: 45° ずつ回す × 裏返し)・uv.x の 2 ごとの帯 = 混ぜの段。
                // 煙の塊は枠の 9 割ほどにしか広がらないので、板を少し大きくして前の球と同じ大きさに見せる
                // 火の玉 (8) も同じ形の連番 (帯の頭が違う)。
                // 同じ時に出た粒が同じコマで重なると 1 つの丸い塊に見えるので、粒ごとに 0〜6 コマ先から始める
                uint32_t hs = Hash32((uint32_t)i * 2246822519u + 0x165667b1u);
                float fr = t * 25.0f + (float)((hs >> 8) & 255) * (6.0f / 255.0f);
                int f0 = (int)fr;
                if (f0 > 30) f0 = 30;
                int mix = (int)((fr - (float)f0) * 8.0f);
                if (mix > 7) mix = 7;
                float cell = (float)(f0 + 32 * (int)(hs & 1) + 64 * (int)((hs >> 1) & 15)) * 2.0f, u0 = (q.kind == 8 ? -44.0f : -24.0f) - 2.0f * (float)mix;
                float uvs[4][2] = { { u0, cell }, { u0 + 1.0f, cell }, { u0 + 1.0f, cell + 1.0f }, { u0, cell + 1.0f } };
                memcpy(uvp, uvs, sizeof(uvp));
                size *= q.kind == 8 ? 1.1f : 1.25f;
            }
            V3 r = cr * size, u = cu * size;
            vs[0] = p - r - u; vs[1] = p + r - u; vs[2] = p + r + u; vs[3] = p - r + u;
            PutQuad(out, n++, vs, col, uvp);
        }
        else if (q.kind == 2 || q.kind == 3 || q.kind == 5 || q.kind == 6)
        {
            // 固い欠片は世界の中で回る立体: 番号から決まる軸のまわりに粒ごとの速さで回す (重い塊ほど遅い)。
            // 見る向きや回る向きで形と陰が変わる。陰はシェーダが面の本当の向きとその場の光から付ける
            uint32_t h = (uint32_t)i * 2654435761u;
            uint32_t h2 = Hash32(h ^ 0x68bc21ebu);
            float u1 = (float)(h2 & 1023) / 1023.0f, u2 = (float)((h2 >> 10) & 1023) / 1023.0f, u3 = (float)((h2 >> 20) & 1023) / 1023.0f;
            float az = u1 * 6.2831853f, ay = u2 * 2.0f - 1.0f, ar = sqrtf(1.0f - ay * ay);
            V3 axis = v3(ar * cosf(az), ay, ar * sinf(az));
            float ph = (float)(h & 1023) * (6.2831853f / 1024.0f);
            float spin = ((float)((h >> 10) & 1023) / 511.5f - 1.0f) * (q.kind == 2 ? 1.4f : (q.kind == 6 ? 0.9f : 2.2f)) * 6.2831853f / (1.0f + size * 0.05f);
            // 路面で止まった欠片は回り続けない
            float moving = clampf(dot(ld(q.v), ld(q.v)) / 4.0f, 0, 1);
            Q4 rq = qaxis(axis, ph + spin * q.age * (0.15f + 0.85f * moving));
            // 固い物は薄れない: 色は寿命の薄れを掛けずに使い、終わりの 15% で縮んで消える
            float cr0 = q.c0[0] + (q.c1[0] - q.c0[0]) * t, cg0 = q.c0[1] + (q.c1[1] - q.c0[1]) * t, cb0 = q.c0[2] + (q.c1[2] - q.c0[2]) * t;
            size *= clampf((1.0f - t) / 0.15f, 0, 1);
            // 自分で光る割合 (焼けて赤い塊): 赤が緑と青より強く出ている分
            float mx = cg0 > cb0 ? cg0 : cb0;
            float glow = clampf((cr0 - mx * 1.7f) / 255.0f * 2.0f, 0, 1);
            uint8_t cs[4] = { (uint8_t)cr0, (uint8_t)cg0, (uint8_t)cb0, (uint8_t)(glow * 255.0f) };
            if (q.kind == 2 && plates-- <= 0)
            {
                // 壁や岩の塊: 角を大きくずらした箱 (割れた塊は直方体にならない)。3 つに 1 つは片側をすぼめた楔、
                // 3 つに 1 つは薄い板 (剥がれた外壁)。カメラへ向いた面 (多くて 3 つ) だけを書く
                int form = (int)((h >> 22) % 3);
                float ky = form == 2 ? 0.18f + 0.12f * u2 : 0.4f + 0.5f * u2, kz = 0.3f + 0.6f * u3;
                V3 ex = rot(rq, v3(1, 0, 0)) * size, ey = rot(rq, v3(0, 1, 0)) * (size * ky), ez = rot(rq, v3(0, 0, 1)) * (size * kz);
                V3 c8[8];
                // 角ごとのずらしは 3 つの乱数の桁を 4 ビットずつ切って使う (角ごとに乱数を引かない)
                uint32_t hx = Hash32(h2 ^ 0x2545f491u), hy = Hash32(hx), hz = Hash32(hy);
                for (int k = 0; k < 8; k++)
                {
                    float jx = 0.55f + 0.6f * (float)((hx >> (k * 4)) & 15) / 15.0f, jy = 0.6f + 0.55f * (float)((hy >> (k * 4)) & 15) / 15.0f, jz = 0.55f + 0.6f * (float)((hz >> (k * 4)) & 15) / 15.0f;
                    if (form == 1 && (k & 2)) { jx *= 0.3f; jz *= 0.55f; } // 楔: 上の面をすぼめる
                    c8[k] = p + ex * ((k & 1) ? jx : -jx) + ey * ((k & 2) ? jy : -jy) + ez * ((k & 4) ? jz : -jz);
                }
                static const int F[6][4] = { { 1, 3, 7, 5 }, { 0, 4, 6, 2 }, { 2, 6, 7, 3 }, { 0, 1, 5, 4 }, { 4, 5, 7, 6 }, { 0, 2, 3, 1 } };
                const V3 fn[6] = { ex, ex * -1.0f, ey, ey * -1.0f, ez, ez * -1.0f };
                V3 toCam = cam - p;
                for (int f = 0; f < 6 && n < a->fxCap; f++)
                {
                    if (dot(fn[f], toCam) <= 0) continue;
                    V3 fv[4] = { c8[F[f][0]], c8[F[f][1]], c8[F[f][2]], c8[F[f][3]] };
                    PutQuad(out, n++, fv, cs, uvFace);
                }
            }
            else
            {
                // 薄い板 (外板の破片・ゴミ・花びらの欠片): 世界の中で回る 1 枚の面。縁から見ると細くなる
                // 形: ゴミ 0〜3 / 外板の破片 4〜6 / 花びら 7
                int shp = q.kind == 2 ? 1 + (h >> 20) % 3 : q.kind == 5 ? 4 + (h >> 20) % 3 : q.kind == 6 ? 7 : (h >> 20) & 3;
                float sh = (float)shp * 2.0f;
                V3 r = rot(rq, v3(1, 0, 0)) * size, u = rot(rq, v3(0, 0, 1)) * (size * (q.kind == 6 ? 1.0f : 0.7f + 0.3f * u3));
                vs[0] = p - r - u; vs[1] = p + r - u; vs[2] = p + r + u; vs[3] = p - r + u;
                float uvc[4][2] = { { -17, sh }, { -16, sh }, { -16, sh + 1 }, { -17, sh + 1 } };
                PutQuad(out, n++, vs, cs, uvc);
            }
        }
        else
        {
            V3 v = ld(q.v);
            float sp = len(v);
            V3 dir = norm(v, cu);
            float L = sp * 0.05f + size;
            V3 side = norm(cross(dir, cam - p), cr) * (size * 0.35f);
            V3 tail = p - dir * L;
            vs[0] = tail - side; vs[1] = tail + side; vs[2] = p + side; vs[3] = p - side;
            PutQuad(out, n++, vs, col, uvStreak);
        }
    }
    // 宇宙の塵: カメラの周りの箱の中で巻き戻る点。自分の船の速さの分だけ後ろへ伸ばす (遠いほど薄く)
    float D = P[PDustCell];
    if (D > 1)
    {
        // 塵は化物の風に乗って流れる: 見かけの流れ = 自分の速さ − 風 (向かい風では筋が長く、追い風では短くなる)
        V3 windV = v3(0, 0, 0), off = ld(w->windAcc);
        if (w->wx[11] > 0) windV = WindAt(w, cam);
        V3 app = shipV - windV;
        float sp = len(app);
        V3 dir = norm(app, rot(camQ, v3(0, 0, 1)));
        float L = sp * P[PDustStreak] + 0.25f;
        // 雨: 塵の一部を、カメラのまわりの箱で巻き戻る雨粒にする (風に流されながら 1 秒に RainFall m 落ちる)。
        // 筋の長さ = 見る側から見た雨粒の速さ × シャッターの開いている時間。映像の間はカメラが船から離れるので、カメラの動きで測る
        float rain = clampf(w->wx[10], 0, 1);
        int rainN = (int)(MaxDust * 0.85f * rain);
        // 近くの太い粒・中ほど・遠くの細かい粒の 3 層 (箱の大きさは巻き戻しの周期 8280 の約数)。余裕の小さい端末は層を減らす
        static const float RainBox[3] = { 46.0f, 18.0f, 120.0f }, RainWide[3] = { 0.03f, 0.016f, 0.075f },
            RainNear[3] = { 2.0f, 0.8f, 24.0f }, RainAlpha[3] = { 0.62f, 0.4f, 0.5f }, RainLen[3] = { 1.0f, 0.8f, 1.7f };
        int rainLayers = w->fxScale > 0.7f ? 3 : (w->fxScale > 0.4f ? 2 : 1);
        V3 rainV = windV - v3(0, RainFall, 0);
        V3 rapp = (w->cineCam ? ld(w->rainCamV) : shipV) - rainV;
        V3 rdir = norm(rapp, v3(0, 1, 0));
        // 速く動くカメラからは筋が長く伸びるが、長すぎると画面を横切る傷に見えるので 2.4 m で頭を打ち、その分だけ薄くする
        float rL0 = len(rapp) * 0.033f + 0.12f, rL = rL0 < 2.4f ? rL0 : 2.4f;
        float rFast = rL0 > 2.4f ? 2.4f / rL0 : 1.0f;
        for (int i = 0; i < MaxDust && n < a->fxCap; i++)
        {
            bool drop = i < rainN;
            if (drop)
            {
                V3 d0 = ld(w->dust[i]);
                // 粒ごとの明るさの違い (同じ粒はいつも同じ値)
                float var = 0.55f + 0.45f * (i * 0.6180339f - floorf(i * 0.6180339f));
                for (int l = 0; l < rainLayers && n < a->fxCap; l++)
                {
                    float B = RainBox[l];
                    // 層ごとに座標の並びを入れ替えて、同じ粒が層の間で重ならないようにする
                    V3 d = (l == 0 ? d0 : l == 1 ? v3(d0.z + 7.3f, d0.x + 3.1f, d0.y) : v3(d0.y + 41.0f, d0.z + 17.0f, d0.x)) + off;
                    d.y -= w->rainAcc;
                    V3 rel = d - cam;
                    rel.x -= B * floorf(rel.x / B + 0.5f);
                    rel.y -= B * floorf(rel.y / B + 0.5f);
                    rel.z -= B * floorf(rel.z / B + 0.5f);
                    float dist = len(rel);
                    float near = clampf((dist - RainNear[l]) / (RainNear[l] * 2.5f), 0, 1), far = clampf(1.0f - (dist - B * 0.25f) / (B * 0.25f), 0, 1);
                    float al = near * far * RainAlpha[l] * rain * var * rFast;
                    if (al < 0.02f) continue;
                    V3 p = cam + rel;
                    // 雨粒は空の残り明かりを通す冷たい灰の筋
                    uint8_t col[4] = { (uint8_t)(138 * al), (uint8_t)(150 * al), (uint8_t)(172 * al), 0 };
                    V3 side = norm(cross(rdir, rel * -1.0f), cr) * RainWide[l];
                    V3 tail = p - rdir * (rL * RainLen[l]);
                    V3 vs[4] = { tail - side, tail + side, p + side, p - side };
                    PutQuad(out, n++, vs, col, uvStreak);
                }
                continue;
            }
            float B = D;
            V3 d = ld(w->dust[i]) + off;
            V3 rel = d - cam;
            rel.x -= B * floorf(rel.x / B + 0.5f);
            rel.y -= B * floorf(rel.y / B + 0.5f);
            rel.z -= B * floorf(rel.z / B + 0.5f);
            float dist = len(rel);
            float near = clampf((dist - 4.0f) / 10.0f, 0, 1), far = clampf(1.0f - (dist - B * 0.25f) / (B * 0.25f), 0, 1);
            float al = near * far * P[PDustAlpha];
            if (al < 0.02f) continue;
            V3 p = cam + rel;
            // 宇宙は星明かりの青白・夜の街は下の赤い明かりを受けた色
            float dr = P[PDustRed];
            uint8_t col[4] = { (uint8_t)((170 + 70 * dr) * al), (uint8_t)((190 - 120 * dr) * al), (uint8_t)((230 - 150 * dr) * al), 0 };
            V3 side = norm(cross(dir, rel * -1.0f), cr) * 0.09f;
            V3 tail = p - dir * L;
            V3 vs[4] = { tail - side, tail + side, p + side, p - side };
            PutQuad(out, n++, vs, col, uvStreak);
        }
    }
    for (int i = n; i < a->fxPrev && i < a->fxCap; i++)
        memset(out + (size_t)i * 4 * BoltStride, 0, 4 * BoltStride);
    a->fxN = n;
}

// 部品の動き = 船の中の座標で p' = rot(q, p * s) + t
struct Xf { Q4 q; V3 t; float s; };

// 生き物の揺れの形 (x = 周期の数)。1 = 正弦・2 = 息 (0..1・吸うのはゆっくり)・3 = 不規則な揺れ・4 = 時々の小さなひきつり・
// 5 = 花びら (息に合わせた開け閉めに、1 枚ごとに違って見える遅いうねりを重ねる。位相を輪の角度でずらすと波が輪を回る)
static float IdleWave(int kind, float x)
{
    const float T = 6.2831853f;
    switch (kind)
    {
    case 1: return sinf(T * x);
    case 2: { float c = 0.5f - 0.5f * cosf(T * x); return c * c * (3.0f - 2.0f * c); }
    case 3: return 0.6f * sinf(T * x) + 0.25f * sinf(T * x * 2.31f + 1.3f) + 0.3f * sinf(T * x * 0.43f + 0.7f);
    case 4:
    {
        float cyc = floorf(x), f = x - cyc;
        uint32_t h = (uint32_t)(int32_t)cyc * 2654435761u;
        if ((h >> 28) < 9 || f > 0.12f) return 0.0f;   // 周期のおよそ半分だけ
        return sinf(f / 0.12f * 3.1415927f) * (((h >> 20) & 1) ? 1.0f : -1.0f);
    }
    case 5:
    {
        float c = 0.5f - 0.5f * cosf(T * x);
        return (c * c * (3.0f - 2.0f * c) - 0.5f) * 1.1f + 0.3f * sinf(T * x * 0.37f + 0.9f) + 0.22f * sinf(T * x * 0.83f + 2.1f);
    }
    }
    return 0.0f;
}

// 船の部品を全部計算する (親が先に並ぶ)。値は partV・回り続ける分は世界の時刻から。
// 動き方の上の桁 = 揺れ (4..7 ビット = 形・8..15 = 周波数 × 100・16..23 = 位相 × 256)。揺れる部品の spin は揺れの大きさ
// (時刻だけで決まるので、どの画面でも同じに揺れて通信は要らない)
void PartXfs(const World* w, const Ship& s, Xf* out)
{
    const Model& m = w->model[s.model];
    float tm = (float)fmod(w->time, 3600.0);
    for (int i = 0; i < m.partN; i++)
    {
        const Part& pt = m.part[i];
        V3 pv = ld(pt.pivot), ax = ld(pt.axis);
        float v = s.partV[i];
        int mode = pt.mode & 3, wave = (pt.mode >> 4) & 15;
        float spin = pt.spin;
        if (wave)
        {
            v += spin * IdleWave(wave, tm * (float)((pt.mode >> 8) & 255) * 0.01f + (float)((pt.mode >> 16) & 255) / 256.0f);
            spin = 0;
        }
        // 強い流れの中のはためき: 部品ごとに速さと位相の違う 2 本の揺れ (5〜9 Hz)。大きさは船の状態から (世界の時刻なのでどの画面でも同じ)
        if ((pt.mode & PmFlutter) && s.flutter > 0.01f)
        {
            float fi = (float)i;
            v += s.flutter * (0.6f * sinf(tm * (31.0f + 3.7f * (float)(i % 5)) + fi * 2.4f) + 0.4f * sinf(tm * (47.0f + 2.9f * (float)(i % 7)) + fi * 1.3f));
        }
        Xf x = { { 0, 0, 0, 1 }, { 0, 0, 0 }, 1.0f };
        if (mode == PmRotate)
        {
            x.q = qaxis(ax, (v + spin * tm) * Deg);
            x.t = pv - rot(x.q, pv);
        }
        else if (mode == PmScale)
        {
            x.s = v;
            x.t = pv - pv * v;
        }
        else x.t = ax * (v * (m.drawK > 0 ? m.drawK : 1.0f));
        if ((pt.mode & PmTrunk) && s.aux[AxTrunk] > 0.5f) { x.s = 0.0f; x.t = pv; } // 軸の点へ縮めて隠す
        int pa = pt.parent;
        if (pa >= 0 && pa < i)
        {
            const Xf& P = out[pa];
            x = { qmul(P.q, x.q), rot(P.q, x.t * P.s) + P.t, P.s * x.s };
        }
        out[i] = x;
    }
}

// 部品を動かす信号を船の状態から出す (自分の船は操作の溜まり・遠くの船は向きの差から)
void Signals(World* w, Ship& s, float dt)
{
    const float* P = w->prm;
    float pr = P[PPitchRate] * Deg, yr = P[PYawRate] * Deg, rr_ = P[PRollRate] * Deg;
    float pitchV = s.pitchV, yawV = s.yawV, rollV = s.rollV;
    if (s.remote)
    {
        s.speed = dot(ld(s.v), rot(ldq(s.q), v3(0, 0, 1))); // 遠くの船の速さは届いた速度の前向きの分 (回避の横の速さを加速と読まない)
        // 前の向きからの回りを船の中の軸で測る (StepLocal の回し方の逆: x = -pitch・y = yaw・z = -roll)
        Q4 q = ldq(s.q);
        if (s.prevInit && dt > 1e-4f)
        {
            Q4 a = ldq(s.prevQ);
            Q4 d = qmul({ -a.x, -a.y, -a.z, a.w }, q);
            if (d.w < 0) d = { -d.x, -d.y, -d.z, -d.w };
            float k = 2.0f / dt;
            pitchV = -d.x * k; yawV = d.y * k; rollV = -d.z * k;
        }
        else pitchV = yawV = rollV = 0;
        stq(s.prevQ, q);
        s.prevInit = 1;
    }
    if (s.anchored) s.speed = P[PCruise]; // 根を張った形は動かないが、部品は巡航と同じ姿で待つ (手元と遠くの画面で揃える)
    s.sig[SgPitch] = pr > 0 ? clampf(pitchV / pr, -1, 1) : 0;
    s.sig[SgYaw] = yr > 0 ? clampf(yawV / yr, -1, 1) : 0;
    s.sig[SgRoll] = rr_ > 0 ? clampf(rollV / rr_, -1, 1) : 0;
    s.sig[SgBank] = P[PBankMax] > 0 ? clampf(s.bank / (P[PBankMax] * Deg), -1, 1) : 0;
    // 曲がっている間に落ちる速さ (StepLocal の turnBleed と同じ式) は減速として見せない (噴射を絞らず、画角も狭めない)
    s.cruiseK = s.anchored ? 1.0f : 1.0f - P[PTurnBleed] * clampf(sqrtf(s.sig[SgPitch] * s.sig[SgPitch] + s.sig[SgYaw] * s.sig[SgYaw]), 0, 1);
    float cr = P[PCruise] * s.cruiseK;
    s.sig[SgBoost] = P[PBoost] > cr ? clampf((s.speed - cr) / (P[PBoost] - cr), 0, 1) : 0;
    s.sig[SgBrake] = cr > P[PBrake] ? clampf((cr - s.speed) / (cr - P[PBrake]), 0, 1) : 0;
    s.sig[SgFire] = s.firePulse;
    float dg = 0;
    if (s.dodgeT > 0 && P[PDodgeTime] > 0) dg = (float)s.dodgeDir * sinf((1.0f - s.dodgeT / P[PDodgeTime]) * Pi);
    s.sig[SgDodge] = dg;
    s.sig[SgOne] = 1;
    s.sig[SgAimYaw] = s.aux[AxAimYaw];
    // 根を張った化物には砲塔が無いので、左右の狙いの欄に描く姿の上下の角度 (-1..1 = -90..90 度) を入れる。
    // 化物の後ろの大きな飾りをこれで逆へ回し、化物が上を向いても飾りを街の中へ振り下ろさない (遠くの画面も向きから出る)
    if (s.anchored)
    {
        V3 f = rot(ldq(s.poseQ), v3(0, 0, 1));
        s.sig[SgAimYaw] = asinf(clampf(f.y, -1, 1)) / (Pi * 0.5f);
    }
    s.sig[SgAimPitch] = s.aux[AxAimPitch];
    s.sig[SgShotA] = s.shotPulse[0];
    s.sig[SgShotB] = s.shotPulse[1];
    s.sig[SgHatch] = s.aux[AxHatch];
    // 根を張った化物は船の信号 (加速・減速・撃つ・回避・砲身) を使わないので、同じ欄を体の動きの合図に使う。
    // どれも状態で届く技の値・顎・耐久から各自の画面で出る (通信は増えない)
    if (s.anchored && s.model == 1)
    {
        float v = s.abyssV, c = clampf(v / 0.3f, 0, 1), e = clampf((v - 0.3f) / 0.7f, 0, 1);
        s.sig[SgBoost] = c * (1.0f - e);   // 溜め: 外の花びらが反り返り、内の花びらが光を囲む
        s.sig[SgRoll] = e;                 // 柱を吐いている間: 流れに押されて後ろへ倒れたまま踏ん張る
        s.sig[SgFire] = s.recoilP;         // 吐いた瞬間の反動
        s.sig[SgBrake] = s.spentP;         // 吐き終えた後のしおれ
        s.sig[SgDodge] = s.snapP;          // 噛んだ瞬間
        s.sig[SgShotA] = s.flinchP;        // 撃たれた怯み
        s.sig[SgShotB] = s.roarP;          // 段が上がった時の咆哮
    }
}

// 減衰のあるばね (半陰的)。姿勢を保つ噴射が機体の慣性を受け止める動き (既定の減衰は行き過ぎない値)
static inline void Spring(float& x, float& v, float target, float freq, float damp, float dt)
{
    v += ((target - x) * freq * freq - v * 2.0f * damp * freq) * dt;
    x += v * dt;
}

// 部品の値を信号へ寄せる (固定刻みごと)
void StepParts(World* w, Ship& s, float dt)
{
    s.firePulse *= expf(-10.0f * dt);
    s.shotPulse[0] *= expf(-8.0f * dt);
    s.shotPulse[1] *= expf(-8.0f * dt);
    // 化物の体の動きの合図: 反動は 0.5 秒・噛みは 0.2 秒・しおれは 1.3 秒・怯みは 0.25 秒・咆哮は 1.4 秒ほどで抜ける
    s.recoilP *= expf(-2.2f * dt);
    s.snapP *= expf(-5.0f * dt);
    s.spentP *= expf(-0.75f * dt);
    s.flinchP *= expf(-4.0f * dt);
    s.roarP *= expf(-0.7f * dt);
    const Model& m = w->model[s.model];
    for (int i = 0; i < m.partN; i++)
    {
        const Part& pt = m.part[i];
        float t = 0;
        for (int k = 0; k < SgCount; k++) t += pt.w[k] * s.sig[k];
        t = clampf(t, pt.lo, pt.hi);
        int damp = (pt.mode >> 24) & 255;
        if (damp > 0 && pt.resp > 0) Spring(s.partV[i], s.partW[i], t, pt.resp, (float)damp * 0.01f, dt);
        else s.partV[i] = pt.resp > 0 ? approach(s.partV[i], t, pt.resp, dt) : t;
    }
}

// 噴射口 (印の種類 MkEngine) の今の位置と向き (首を振る鐘に付いていればその動きの後)。id 1 = 原子炉の小さな噴射口
static int Nozzles(const World* w, const Ship& s, V3 p, Q4 q, V3* outP, V3* outD, int* outId, int cap)
{
    const Model& m = w->model[s.model];
    Xf xf[MaxParts];
    bool have = false;
    int n = 0;
    for (int i = 0; i < m.mkN && n < cap; i++)
    {
        const Marker& mk = m.mk[i];
        if (mk.kind != MkEngine) continue;
        V3 lp = ld(mk.p), ldv = ld(mk.d);
        int pi = m.mkPart[i];
        if (pi >= 0 && pi < m.partN)
        {
            if (!have) { PartXfs(w, s, xf); have = true; }
            lp = rot(xf[pi].q, lp * xf[pi].s) + xf[pi].t;
            ldv = rot(xf[pi].q, ldv);
        }
        outP[n] = p + rot(q, lp);
        outD[n] = norm(rot(q, ldv), rot(q, v3(0, 0, -1)));
        outId[n] = mk.id;
        n++;
    }
    return n;
}

// 噴射の色 (味方の主エンジン = 青白・原子炉 = 橙・敵 = 赤紫)
// 船へ回りの揺れを足す (船の中の軸・rad/秒)
static inline void Jolt(Ship& s, V3 localAxis)
{
    s.joltV[0] += localAxis.x; s.joltV[1] += localAxis.y; s.joltV[2] += localAxis.z;
}

static void FlameColor(const Ship& s, int id, float* c)
{
    if (s.team != 0) { c[0] = 1.0f; c[1] = 0.32f; c[2] = 0.5f; }
    else if (id == 1) { c[0] = 1.0f; c[1] = 0.68f; c[2] = 0.38f; }
    else { c[0] = 0.45f; c[1] = 0.8f; c[2] = 1.0f; }
}

// 噴射の出力と、噴射口から後ろへ流れて冷める熱いガスの粒 (全部の船・固定刻みごと)。
// 出力は速さの信号から決める (加速 = 1・巡航 = 0.45・減速 = 絞る)。加速の出力が上がり始めた刻みで点火の光と粒の塊
void StepExhaust(World* w, Ship& s, int idx, bool local, float dt)
{
    const float* P = w->prm;
    float b = s.sig[SgBoost], br = s.sig[SgBrake];
    if (s.anchored && s.model == 1) b = br = 0; // 根を張った化物はこの欄を体の動きの合図に使う (噴射は無い)
    float target = clampf(0.45f + 0.55f * b - 0.37f * br, 0.08f, 1.0f);
    if (s.cineThrOn) target = s.cineThr;
    bool lit = b > 0.06f && s.boostPrev <= 0.06f;
    s.boostPrev = b;
    if (lit)
    {
        s.ignite = 1;
        if (local) w->shake += P[PIgniteShake];
        Emit(w, EvIgnite, idx, 0, 0, ld(s.p), 0);
        Jolt(s, v3(-P[PKickBoost], 0, 0)); // 押し出す力が重心の下に掛かり、機首が持ち上がる
    }
    if (br > 0.06f && s.brakePrev <= 0.06f) Jolt(s, v3(P[PKickBoost] * 0.6f, 0, 0)); // 逆噴射で前へつんのめる
    s.brakePrev = br;
    s.thr = approach(s.thr, target, s.cineThrOn ? 22.0f : 8.0f, dt);
    if (s.cineThrOn && s.thr < 0.04f) return; // 火が消えている間は粒も出さない
    s.ignite *= expf(-3.2f * dt);
    float rate = P[PExhRate] * (0.3f + s.thr) * (1.0f + 1.5f * s.ignite);
    s.exhAcc += rate * dt;
    int cnt = (int)s.exhAcc;
    s.exhAcc -= (float)cnt;
    if (cnt > 4) cnt = 4;
    if (cnt == 0 && !lit) return;
    V3 np[8], nd[8]; int nid[8];
    int nn = Nozzles(w, s, ld(s.p), ldq(s.drawQ), np, nd, nid, 8);
    V3 sv = ld(s.v);
    float fw = P[PFlameWidth];
    for (int j = 0; j < nn; j++)
    {
        float R = (nid[j] == 1 ? 0.55f : 1.0f) * fw;
        float c[3]; FlameColor(s, nid[j], c);
        float hot = 0.55f + 0.45f * s.thr + 0.5f * s.ignite;
        // 出た直後は白に近い熱い色 → 冷めると暗い元の色へ (足す光だけ・後ろは隠さない)
        uint8_t c0[4], c1[4];
        for (int k = 0; k < 3; k++)
        {
            c0[k] = (uint8_t)clampf((0.45f + 0.55f * c[k]) * 52.0f * hot, 0, 255);
            c1[k] = (uint8_t)clampf(c[k] * 10.0f, 0, 255);
        }
        c0[3] = 0; c1[3] = 0;
        float sp = P[PExhSpeed] * (0.55f + 0.45f * s.thr);
        for (int i = 0; i < cnt; i++)
        {
            // 刻みの中で出た時刻をずらす (速く飛ぶ間に粒が数珠つなぎにならない)
            float adv = ((float)i + rnd(w)) / (float)cnt * dt;
            V3 v = sv + nd[j] * (sp * rr(w, 0.8f, 1.05f)) + rdir(w) * (R * 2.5f);
            V3 at = np[j] + nd[j] * (R * 0.6f + sp * adv) + rdir(w) * (R * 0.2f);
            float life = P[PExhLife] * rr(w, 0.7f, 1.1f) * (0.55f + 0.55f * s.thr);
            Emit(w, 4, at, v, life, R * 0.75f, R * 2.4f, 0.6f, c0, c1, -adv);
        }
        if (lit)
        {
            // 点火: 溜まっていた燃料が一度に燃えて、太く明るいガスが勢いよく抜ける
            static const uint8_t f1[4] = { 10, 10, 12, 0 };
            static const uint8_t f0[4] = { 95, 95, 92, 0 };
            for (int i = 0; i < 6; i++)
            {
                V3 v = sv + nd[j] * (P[PExhSpeed] * rr(w, 0.7f, 1.1f)) + rdir(w) * (R * 4.0f);
                Emit(w, 4, np[j] + nd[j] * (R * rr(w, 0.5f, 2.0f)), v, rr(w, 0.3f, 0.5f), R * 1.1f, R * 3.2f, 1.5f, f0, f1, rr(w, 0, 0.06f));
            }
        }
    }
}

// 姿勢制御の噴射口 (印の種類 MkRcs・乗る部品の値 = 噴く強さ 0..1) から、冷たいガスが白く吹き出してすぐ散る。
// 曲がる・転ぶ・回避・減速 (前向きの口) の操作と同じ口が噴く (遠くの船も向きの差の信号から)
void StepRcs(World* w, Ship& s, float dt)
{
    const float* P = w->prm;
    const Model& m = w->model[s.model];
    if (P[PRcsRate] <= 0 || m.partN == 0) return;
    if (s.cineThrOn && s.thr < 0.04f) return; // 映像で噴射を切っている間は、姿勢制御のガスも吹かない
    Q4 q = ldq(s.drawQ);
    V3 sp = ld(s.p), sv = ld(s.v);
    static const uint8_t g0[4] = { 120, 124, 132, 70 }, g1[4] = { 26, 27, 30, 0 };
    for (int i = 0; i < m.mkN; i++)
    {
        const Marker& mk = m.mk[i];
        if (mk.kind != MkRcs) continue;
        int pi = m.mkPart[i];
        if (pi < 0 || pi >= m.partN) continue;
        float v = s.partV[pi];
        if (v < 0.12f) continue;
        // 口ごとの端数は持たず、刻みごとの確率で出す (14 口 × 端数を船に持たせない)
        float want = P[PRcsRate] * v * dt;
        int cnt = (int)want;
        if (rnd(w) < want - (float)cnt) cnt++;
        if (cnt == 0) continue;
        // 口の部品は口を軸の点にして大きさだけ変わるので、口の位置と向きは動かない
        V3 lp = ld(mk.p), ld_ = ld(mk.d);
        V3 at = sp + rot(q, lp);
        V3 d = norm(rot(q, ld_), rot(q, v3(0, 1, 0)));
        for (int k = 0; k < cnt; k++)
        {
            float adv = rnd(w) * dt;
            V3 vel = sv + d * (P[PRcsSpeed] * rr(w, 0.7f, 1.1f)) + rdir(w) * 2.5f;
            Emit(w, 4, at + d * (0.5f + P[PRcsSpeed] * adv), vel, rr(w, 0.3f, 0.5f), 0.35f, 1.9f * (0.6f + 0.4f * v), 3.0f, g0, g1, -adv);
        }
    }
}

static inline float ss01(float a, float b, float x)
{
    float t = clampf((x - a) / (b - a), 0, 1);
    return t * t * (3 - 2 * t);
}

// 炎の殻: 噴き出す向きを軸にした、先で閉じる筒の面。外の炎と中の白い芯の 2 層を、軸のまわりの面で書く。
// どの向きから見ても同じ太さの立体に見え、真後ろから覗くと筒の奥まで光が詰まって見える (板のように潰れない)。
// 明るさは、見る線が炎を横切る長さ (面が目へ向くほど長く、軸に沿って覗くほど長い) で決め、輪郭へ向かって薄れる。
// uv.x = 16 + 根元 0 → 先 1・uv.y = 軸のまわり (0..1) + 段 × 2 (段 0..7 = 外の炎の出力・8..15 = 芯)。
// h = 出力 (0..1)・far = 遠い船 (面を減らす)
static int PutFlameShell(uint8_t* out, int n, int cap, V3 cam, V3 cu, V3 base, V3 dir, float L, float R, const float* c, float I, float h, bool far)
{
    V3 u0 = norm(cross(dir, fabsf(dir.y) < 0.9f ? V3{ 0, 1, 0 } : V3{ 1, 0, 0 }), cu);
    V3 v0 = cross(dir, u0);
    int hl = (int)clampf(h * 7.0f + 0.5f, 0, 7);
    // 芯は根元から短く尖る。出力が高いと、その先に菱形の節 (衝撃の節) が並ぶ所まで伸ばす
    float coreL = 0.14f + 0.18f * h;
    bool dia = h > 0.55f;
    for (int l = 0; l < 2; l++)
    {
        int S = l == 0 ? (far ? 6 : 8) : (far ? 5 : 6), G = l == 0 ? (far ? 3 : 5) : (far ? 2 : (dia ? 6 : 3));
        if (n + S * G > cap) break;
        float lv = (float)(l == 0 ? hl : hl + 8) * 2.0f;
        float span = l == 0 ? 1.0f : (dia ? 0.72f : coreL);
        // 輪の頂点の向きは層ごとに 1 回だけ作る (輪ごとに三角関数を引かない)
        V3 ringN[8];
        for (int q = 0; q < S; q++)
        {
            float ang = 6.2831853f * q / S;
            ringN[q] = u0 * cosf(ang) + v0 * sinf(ang);
        }
        V3 ringP[2][8];
        float ringW[2][8];
        float fa = 0;
        for (int j = 0; j <= G; j++)
        {
            float f = span * (float)j / G;
            float wr, br;
            if (l == 0)
            {
                // 外の炎: 噴射口の幅から外へ広がり、先の 2 割ですぼまって閉じる。明るさは先へ向かって落ちる (出力が低いほど早く)
                wr = R * 1.7f * (0.5f + 0.5f * powf(f, 0.7f)) * clampf((1.0f - f) / 0.2f, 0.12f, 1.0f);
                br = powf(1.0f - f, 0.7f + 1.2f * (1.0f - h)) * clampf(f / 0.04f, 0, 1) * 0.42f;
            }
            else if (f <= coreL)
            {
                wr = R * 0.72f * (1.0f - f / coreL) + R * 0.06f;
                br = 0.7f * clampf(f / 0.03f, 0, 1);
            }
            else
            {
                // 節: 太さが周期で膨らんでは絞られる (絞られた所は暗い)
                float ph = (f - coreL) * (3.5f + 2.0f * h);
                float sw = fabsf(sinf(3.1415927f * ph));
                wr = R * (0.06f + 0.3f * sw) * clampf(1.0f - f * 1.3f, 0, 1) + R * 0.03f;
                br = (0.2f + 0.8f * sw) * clampf(1.0f - f * 1.3f, 0, 1) * clampf((h - 0.5f) / 0.4f, 0, 1);
            }
            V3 pc = base + dir * (L * f);
            V3* rp = ringP[j & 1];
            float* rw = ringW[j & 1];
            float pw = l == 0 ? 1.5f : 0.6f;
            for (int q = 0; q < S; q++)
            {
                V3 nq = ringN[q];
                rp[q] = pc + nq * wr;
                V3 vd = norm(cam - rp[q], cu);
                V3 vp = vd - dir * dot(vd, dir);
                float sn = len(vp);
                float nv = sn > 1e-3f ? fabsf(dot(nq, vp)) / sn : 1.0f;
                float thick = 1.0f / (sn > 0.5f ? sn : 0.5f);
                // 手前と奥の壁の 2 枚が重なって足されるので半分ずつ
                rw[q] = powf(nv, pw) * I * br * 0.5f * thick * 255.0f;
            }
            if (j > 0)
            {
                const V3* pp = ringP[(j - 1) & 1];
                const float* pv = ringW[(j - 1) & 1];
                for (int q = 0; q < S; q++)
                {
                    int q1 = (q + 1) % S;
                    V3 vs[4] = { pp[q], pp[q1], rp[q1], rp[q] };
                    const float ws[4] = { pv[q], pv[q1], rw[q1], rw[q] };
                    uint8_t col[4][4];
                    for (int c4 = 0; c4 < 4; c4++)
                    {
                        // 芯は白へ寄せる
                        float k0 = l == 0 ? 0.0f : 0.6f;
                        col[c4][0] = (uint8_t)clampf((k0 + (1.0f - k0) * c[0]) * ws[c4], 0, 255);
                        col[c4][1] = (uint8_t)clampf((k0 + (1.0f - k0) * c[1]) * ws[c4], 0, 255);
                        col[c4][2] = (uint8_t)clampf((k0 + (1.0f - k0) * c[2]) * ws[c4], 0, 255);
                        col[c4][3] = 0;
                    }
                    float ua = (float)q / S, ub = (float)(q + 1) / S;
                    float uv[4][2] = { { 16.0f + fa, lv + ua }, { 16.0f + fa, lv + ub }, { 16.0f + f, lv + ub }, { 16.0f + f, lv + ua } };
                    PutQuadC(out, n++, vs, col, uv);
                }
            }
            fa = f;
        }
    }
    return n;
}

const int FlameQuads = 1536; // 噴射口の炎の殻が使ってよい板の数 (船が多い時に粒と塵の枠を残す)

// 噴射口に付いた炎 (毎フレーム・描く位置から)。軸のまわりの殻 (外の炎と芯) を立体で書く
int WriteFlames(World* w, FrameArgs* a, V3 cam, V3 cr, V3 cu)
{
    const float* P = w->prm;
    uint8_t* out = a->fxVerts;
    int n = 0;
    int cap = a->fxCap < FlameQuads ? a->fxCap : FlameQuads;
    V3 cf = cross(cr, cu);
    for (int k = 0; k < w->shipN; k++)
    {
        const Ship& s = w->ship[k];
        if (!s.alive) continue;
        // カメラの後ろにいる船の炎は書かない (枠を画面に映る船へ残す)
        if (dot(ld(s.drawP) - cam, cf) < -(w->model[s.model].bound + P[PFlameLen] * 2.0f)) continue;
        V3 np[8], nd[8]; int nid[8];
        int nn = Nozzles(w, s, ld(s.drawP), ldq(s.drawQ), np, nd, nid, 8);
        float out01 = s.cineThrOn ? clampf((s.thr - 0.03f) / 0.2f, 0, 1) : 1.0f; // 映像で火が消えかける間は炎ごと縮む
        if (out01 <= 0.0f) continue;
        for (int j = 0; j < nn; j++)
        {
            float R = (nid[j] == 1 ? 0.55f : 1.0f) * P[PFlameWidth];
            float c[3]; FlameColor(s, nid[j], c);
            float I = (0.5f + 0.5f * s.thr + 0.6f * s.ignite) * P[PFlameGlow] * out01;
            float L = P[PFlameLen] * (0.3f + 0.9f * s.thr + 0.35f * s.ignite) * (nid[j] == 1 ? 0.6f : 1.0f) * (0.25f + 0.75f * out01);
            float h = clampf(s.thr + s.ignite * 0.3f, 0, 1);
            V3 rel = np[j] - cam;
            n = PutFlameShell(out, n, cap, cam, cu, np[j], nd[j], L, R, c, I, h, dot(rel, rel) > 700.0f * 700.0f);
        }
    }
    return n;
}

static void BoltColor(const World* w, int team, bool big, float* c);

static inline uint32_t Hash32(uint32_t x)
{
    x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
    return x;
}

// 砲口の閃光 1 つ: 砲口から前へ短く噴く光 (炎と同じ軸の板・出力の段 0 = 芯と広がる炎だけ)・砲口の白い芯・周りのにじみ。
// age = 撃ってからの秒・dur で消える。h1/h2 = 撃つごとに変わる長さと芯の大きさ (毎回同じ形に見せない)
static int PutMuzzleFlash(uint8_t* out, int n, int cap, V3 cam, V3 cr, V3 cu, V3 mp, V3 d, const float* c, float S, float age, float dur, float h1, float h2)
{
    static const float uvRound[4][2] = { { 0, 0 }, { 1, 0 }, { 1, 1 }, { 0, 1 } };
    if (age >= dur || n + 3 > cap) return n;
    float u = age / dur;
    float e = (1.0f - u) * (1.0f - u);
    {
        // 砲口から前へ噴く光は炎と同じ殻で書く (どの向きから見ても立体)。出た直後に伸び切り (最初の 1/4 で)、あとは明るさだけが落ちる
        float L = S * (7.0f + 5.0f * h1) * (0.55f + 0.45f * clampf(u * 4.0f, 0, 1));
        V3 rel = mp - cam;
        n = PutFlameShell(out, n, cap - 2, cam, cu, mp, d, L, S * 0.94f, c, e * 1.3f, 0.0f, dot(rel, rel) > 500.0f * 500.0f);
    }
    V3 at = mp + d * (0.5f * S);
    float hs = S * 6.0f * (1.0f + 0.3f * u);
    float gh = e * 110.0f;
    uint8_t halo[4] = { (uint8_t)clampf(c[0] * gh, 0, 255), (uint8_t)clampf(c[1] * gh, 0, 255), (uint8_t)clampf(c[2] * gh, 0, 255), 0 };
    V3 r = cr * hs, up = cu * hs;
    V3 vh[4] = { at - r - up, at + r - up, at + r + up, at - r + up };
    PutQuad(out, n++, vh, halo, uvRound);
    float cs = S * (1.5f + 0.8f * h2) * (1.0f + 0.5f * u);
    float gc = e * 255.0f;
    uint8_t core[4] = { (uint8_t)clampf((0.65f + 0.35f * c[0]) * gc, 0, 255), (uint8_t)clampf((0.65f + 0.35f * c[1]) * gc, 0, 255), (uint8_t)clampf((0.65f + 0.35f * c[2]) * gc, 0, 255), 0 };
    r = cr * cs; up = cu * cs;
    V3 vc[4] = { at - r - up, at + r - up, at + r + up, at - r + up };
    PutQuad(out, n++, vc, core, uvRound);
    return n;
}

// 主砲と砲台の砲口の閃光 (毎フレーム・描く姿から。速く飛んでも砲口に付いたまま)
int WriteMuzzle(World* w, FrameArgs* a, int n, V3 cam, V3 cr, V3 cu)
{
    uint8_t* out = a->fxVerts;
    // 砲口の閃光が使ってよい板は 512 枚まで (船が多く同時に撃っても、後から書く粒と塵の枠を残す)
    int cap = a->fxCap < n + 512 ? a->fxCap : n + 512;
    for (int k = 0; k < w->shipN; k++)
    {
        const Ship& s = w->ship[k];
        if (!s.alive) continue;
        float tm = s.mzAge + w->acc, t0 = s.tzAge[0] + w->acc, t1 = s.tzAge[1] + w->acc;
        bool big = s.mzBig > 0.5f;
        float dur = big ? 0.16f : 0.075f;
        if (tm >= dur && t0 >= 0.07f && t1 >= 0.07f) continue;
        const Model& m = w->model[s.model];
        Xf xf[MaxParts];
        PartXfs(w, s, xf);
        V3 sp = ld(s.drawP);
        Q4 q = ldq(s.drawQ);
        float c[3]; BoltColor(w, s.team, big, c);
        static const float red[3] = { 1.0f, 0.22f, 0.16f }; // 本編の武器庫の砲台と同じ赤い光線
        for (int i = 0; i < m.mkN; i++)
        {
            const Marker& mk = m.mk[i];
            bool main = mk.kind == MkMuzzle && mk.id == 0;
            bool tur = mk.kind == MkTurret && (mk.id == 0 || mk.id == 1);
            if (!main && !tur) continue;
            float age = main ? tm : (mk.id == 0 ? t0 : t1);
            float du = main ? dur : 0.07f;
            if (age >= du) continue;
            V3 lp = ld(mk.p), ldv = ld(mk.d);
            int pi = m.mkPart[i];
            if (pi >= 0 && pi < m.partN) { lp = rot(xf[pi].q, lp * xf[pi].s) + xf[pi].t; ldv = rot(xf[pi].q, ldv); }
            V3 mp = sp + rot(q, lp);
            V3 d = norm(rot(q, ldv), rot(q, v3(0, 0, 1)));
            uint32_t h = Hash32((main ? s.mzSeed : 0x9e3779b9u * (uint32_t)(mk.id + 1)) + (uint32_t)i * 7919u + (uint32_t)k * 104729u);
            float h1 = (float)(h & 1023) / 1023.0f, h2 = (float)((h >> 10) & 1023) / 1023.0f;
            n = PutMuzzleFlash(out, n, cap, cam, cr, cu, mp, d, main ? c : red, main ? (big ? 2.2f : 1.0f) : 0.8f, age, du, h1, h2);
        }
    }
    return n;
}

// 照らす光をシェーダへ (明るい順に OutLights 個)。船に付いた光は描く姿から位置を出す。使わない枠は届く距離 1・色 0
void WriteLights(World* w, float* o)
{
    float score[MaxLights];
    for (int i = 0; i < MaxLights; i++)
    {
        FlashLight& L = w->light[i];
        score[i] = -1;
        if (!L.alive) continue;
        if (L.ship >= 0 && L.ship < MaxShips && w->ship[L.ship].alive)
            st(L.p, ld(w->ship[L.ship].drawP) + rot(ldq(w->ship[L.ship].drawQ), ld(L.lp)));
        float u = clampf((L.age + w->acc) / L.life, 0, 1);
        score[i] = (1.0f - u) * (1.0f - u) * L.r;
    }
    for (int j = 0; j < OutLights; j++)
    {
        int best = -1;
        for (int i = 0; i < MaxLights; i++) if (score[i] > 0 && (best < 0 || score[i] > score[best])) best = i;
        float* d = o + j * 8;
        if (best < 0) { d[0] = d[1] = d[2] = 0; d[3] = 1; d[4] = d[5] = d[6] = d[7] = 0; continue; }
        const FlashLight& L = w->light[best];
        float u = clampf((L.age + w->acc) / L.life, 0, 1);
        float k = (1.0f - u) * (1.0f - u);
        d[0] = L.p[0]; d[1] = L.p[1]; d[2] = L.p[2]; d[3] = L.r;
        d[4] = L.c[0] * k; d[5] = L.c[1] * k; d[6] = L.c[2] * k; d[7] = 0;
        score[best] = -1;
    }
}

// 溜めの見た目 (主砲の砲口ごと): 溜まる間は周りから光の粒が吸い込まれ、満ちたら砲口が脈打って光り続ける
void FxCharge(World* w, const Ship& s, V3 p, Q4 q, V3 v, bool burst)
{
    static const uint8_t in0[4] = { 120, 255, 220, 0 }, in1[4] = { 200, 255, 245, 0 };
    static const uint8_t glow0[4] = { 235, 255, 250, 0 }, glow1[4] = { 110, 255, 210, 0 };
    const Model& m = w->model[s.model];
    bool full = s.charge >= 1;
    if (!full && !burst && rnd(w) > 0.35f + 0.65f * s.charge) return;
    Xf xf[MaxParts];
    bool xfReady = false;
    for (int i = 0; i < m.mkN; i++)
    {
        const Marker& mk = m.mk[i];
        if (mk.kind != MkMuzzle || mk.id != 0) continue;
        V3 lp = ld(mk.p);
        int pi = m.mkPart[i];
        if (pi >= 0 && pi < m.partN)
        {
            if (!xfReady) { PartXfs(w, s, xf); xfReady = true; }
            lp = rot(xf[pi].q, lp * xf[pi].s) + xf[pi].t;
        }
        V3 mp = p + rot(q, lp);
        if (burst)
        {
            // 満ちた瞬間: 砲口で一度大きくはじける (溜まったことを目の端でも分かるように)
            Emit(w, 0, mp, v, 0.22f, 9.0f, 3.0f, 0, glow0, glow1);
            for (int k = 0; k < 6; k++)
                Emit(w, 1, mp, v + rdir(w) * rr(w, 25, 45), rr(w, 0.15f, 0.25f), 0.5f, 0.15f, 3.0f, glow0, in0);
        }
        if (full)
        {
            float pulse = 1.0f + 0.3f * sinf((float)w->time * 18.0f);
            Emit(w, 0, mp, v, 0.06f, 3.6f * pulse, 3.0f * pulse, 0, glow0, glow1);
        }
        else
        {
            const float life = 0.18f;
            V3 from = mp + rdir(w) * (3.5f + 4.0f * (1.0f - s.charge));
            Emit(w, 0, from, v + (mp - from) * (1.0f / life), life, 0.8f, 0.3f, 0, in0, in1);
        }
    }
}

// 化物の光の柱。技の値 (aimpitch) 0..0.3 = 柱頭の裂片が反り返り、目に光が溜まる (周りから光の粒が吸い込まれる)・
// 0.3..1 = 目から光の柱が伸びる (伸びは印 7 の Id)。柱の中を光の粒が目へ流れ戻る (捕らえた物を引き寄せる向き)。
// 値は状態で全員に届くので、どの画面でも同じ所に出る。印 7 = 柱の付け根・印 8 = 柱頭の目の前 (柱の出る所)
const int MkAbyssBase = 7, MkAbyssTip = 8, MkAbyssBite = 9;
// 根を張った形の体の向き = 狙い (s.q) の左右だけ (上下を除いて水平にした物)
static Q4 AnchorBodyQ(const Ship& s)
{
    V3 f = rot(ldq(s.q), v3(0, 0, 1));
    return qlook(norm(v3(f.x, 0, f.z), v3(0, 0, 1)), v3(0, 1, 0));
}
// 化物の印 (種類 kind・番号は問わない) の今の位置と向き (描く姿から)。無ければ false
static bool AbyssMarker(World* w, const Ship& s, int kind, V3& pos, V3& dir)
{
    const Model& m = w->model[s.model];
    for (int i = 0; i < m.mkN; i++)
    {
        if (m.mk[i].kind != kind) continue;
        V3 lp = ld(m.mk[i].p), ldv = ld(m.mk[i].d);
        int pi = m.mkPart[i];
        if (pi >= 0 && pi < m.partN)
        {
            Xf xf[MaxParts];
            PartXfs(w, s, xf);
            lp = rot(xf[pi].q, lp * xf[pi].s) + xf[pi].t;
            ldv = rot(xf[pi].q, ldv);
        }
        Q4 q = ldq(s.drawQ);
        pos = ld(s.drawP) + rot(q, lp);
        dir = norm(rot(q, ldv), rot(q, v3(0, 0, 1)));
        return true;
    }
    return false;
}
// 柱の出る所 (印 8) の今の位置と向き。根を張った形は、出る所だけ描く姿 (のけぞり・震え・身を引く動き込み) から取り、
// 向きは狙い (s.q) そのものにする: 体がどう動いても柱は照準の向きへまっすぐ出て、重い光が体の震えで振れない。
// s.q は状態で全員に届くので、遠くの画面でも同じ向きに出る
static bool AbyssTip(World* w, const Ship& s, V3& pos, V3& dir)
{
    if (!AbyssMarker(w, s, MkAbyssTip, pos, dir)) return false;
    if (s.anchored) dir = rot(ldq(s.q), v3(0, 0, 1));
    return true;
}
float CitySeg(const CityCol* c, V3 a, V3 b, float r, int* hitBox, V3* nOut);
void FxHit(World* w, V3 p, V3 boltV);
void FxExplode(World* w, V3 p, float sc, int ship = 0, V3 vel = { 0, 0, 0 });

// 光の柱がビルの壁を抉る所 (0.08 秒ごと): 熱で赤く焼けた外壁の塊が壁から剥がれて重力で落ちながら冷め、
// 割れた窓のガラスが光って降り、砕けた粉が壁に沿って噴き出す。K = 化物の大きさの倍率 (棟は幅 40〜100 なので、
// 数百離れた席から見えるよう塊は数 m・粉は数十 m の大きさで出す)
static void FxGouge(World* w, V3 p, V3 n, V3 beamDir, float K)
{
    static const uint8_t hot0[4] = { 210, 70, 25, 245 }, hot1[4] = { 44, 36, 36, 225 };
    static const uint8_t cold0[4] = { 100, 94, 92, 240 }, cold1[4] = { 68, 64, 64, 215 };
    static const uint8_t glass0[4] = { 215, 225, 255, 0 }, glass1[4] = { 120, 70, 90, 0 };
    static const uint8_t dust0[4] = { 86, 74, 72, 190 }, dust1[4] = { 14, 12, 12, 30 };
    static const uint8_t fire0[4] = { 255, 200, 120, 40 }, fire1[4] = { 200, 50, 15, 0 };
    V3 out = norm(n - beamDir * 0.35f, n);
    // 遠く (1200 より先) では細かいガラスを出さない (粒の枠を船の爆発や煙に残す)
    bool nearCam = dot(p - ld(w->camP), p - ld(w->camP)) < 1200.0f * 1200.0f;
    Emit(w, 8, p + out * (2.0f * K), out * 4.0f, rr(w, 0.25f, 0.4f), 6.0f * K, 11.0f * K, 1.5f, fire0, fire1);
    for (int i = 0; i < 4; i++)
    {
        V3 d = norm(out + rdir(w) * 0.75f, out);
        float sz = rr(w, 1.5f, 4.0f) * K;
        bool hot = i < 2; // 焼けて赤い塊は一部だけ (残りは冷えたコンクリートの灰色)
        Emit(w, 2, p + d * rr(w, 0, 4.0f), d * rr(w, 25, 70) + v3(0, -rr(w, 0, 15), 0), rr(w, 2.5f, 4.0f), sz, sz * 0.85f, 0.1f,
             hot ? hot0 : cold0, hot ? hot1 : cold1)->g = Gravity;
    }
    for (int i = 0; nearCam && i < 4; i++)
    {
        V3 d = norm(out + rdir(w) * 0.9f, out);
        Emit(w, 1, p + rdir(w) * (10.0f * K), d * rr(w, 15, 40) + v3(0, -rr(w, 0, 10), 0), rr(w, 1.2f, 2.2f), 0.9f * K, 0.5f * K, 0.3f, glass0, glass1)->g = Gravity;
    }
    Emit(w, 7, p + out * 6.0f + rdir(w) * 4.0f, out * rr(w, 8, 20) + v3(rr(w, -5, 5), rr(w, -4, 8), rr(w, -5, 5)), rr(w, 3.0f, 5.0f),
         rr(w, 9, 14) * K, rr(w, 28, 44) * K, 0.6f, dust0, dust1);
}

// 当たり所が深く抉れて爆ぜる (0.3 秒前後ごと): 抉れた奥の閃きと、壁の大きな塊・噴き出す黒煙。
// fire = false (光の柱) は火の玉を上げず、塊だけ飛ばす (灰は呼ぶ側が出す)
static void FxGougeBurst(World* w, V3 p, V3 n, float K, bool fire = true)
{
    static const uint8_t slab0[4] = { 150, 62, 30, 245 }, slab1[4] = { 40, 34, 34, 225 };
    static const uint8_t wall0[4] = { 104, 98, 96, 245 }, wall1[4] = { 70, 66, 66, 225 }; // 焼けていない外壁の灰色
    if (fire) FxExplode(w, p + n * (3.0f * K), 0.5f * K);
    for (int i = 0; i < 6; i++)
    {
        V3 d = norm(n + rdir(w) * 0.8f, n);
        float sz = rr(w, 4.0f, 12.0f) * K * 0.7f;
        bool hot = i < 2;
        Emit(w, 2, p + d * rr(w, 0, 6.0f), d * rr(w, 30, 75) + v3(0, -rr(w, 0, 10), 0), rr(w, 3.0f, 4.5f), sz, sz * 0.9f, 0.08f, hot ? slab0 : wall0, hot ? slab1 : wall1)->g = Gravity;
    }
}

// 焼け跡に火元を置く (近くに火元があれば置かない)。焼け跡の火は 18 秒でくすぶって消える (棟が燃え始めたかはホストが決めて
// 本物の火元を置くので、焼け跡は見た目だけ)。空きが無ければ一番古い焼け跡を使い、燃えている棟の火元は押し出さない
void AddCrack(World* w, V3 p, V3 n, float impact, int bld, int32_t seed);

static void AbyssScorch(World* w, V3 p, V3 n, int bld)
{
    int k = -1;
    float oldest = -1;
    for (int i = 0; i < MaxBurns; i++)
    {
        const Burn& b = w->burn[i];
        if (b.alive && dot(ld(b.p) - p, ld(b.p) - p) < 70.0f * 70.0f) return;
        if (!b.alive) { if (k < 0 || w->burn[k].alive) k = i; }
        else if (b.life > 0 && (k < 0 || w->burn[k].alive) && b.age > oldest) { oldest = b.age; k = i; }
    }
    if (k < 0) return;
    Burn& b = w->burn[k];
    st(b.p, p); st(b.n, n); b.age = 0; b.life = 18.0f; b.bld = bld; b.alive = 1;
}

static float AbyssK(const World* w, const Ship& s) { float k = w->model[s.model].drawK; return k > 0 ? k : 1.0f; }
// 根を張った化物の段 (耐久の 2/3・1/3 を切るたびに技が激しくなる)。C# の Battle.MonsterStage と同じ境目
static int AbyssStage(const Ship& s)
{
    if (!s.anchored || s.hpMax <= 0) return 0;
    float f = s.hp / s.hpMax;
    return f > 0.66f ? 0 : (f > 0.33f ? 1 : 2);
}
static float AbyssReach(const World* w, const Ship& s)
{
    static const float StageK[3] = { 1.0f, 1.35f, 1.7f }; // C# の Monster.ReachK と同じ
    const Model& m = w->model[s.model];
    float k = StageK[AbyssStage(s)];
    for (int i = 0; i < m.mkN; i++)
        if (m.mk[i].kind == MkAbyssBase && m.mk[i].id > 0) return (float)m.mk[i].id * k;
    return 160.0f * AbyssK(w, s) * k;
}

const float AbyssBiteDmg = 260.0f; // 顎がビルに噛みついた時に削る量 (中くらいの棟は 1 回で崩れる)

// 顎が閉じた瞬間: 口の先にビルがあれば、壁を食いちぎる (塊と粉が飛び、棟が大きく削れる)。
// どの画面でも同じ顎の動きで起きるので、見た目は全員・削りは化物の人の手元から出来事で渡す
static void AbyssBiteCity(World* w, Ship& s, int idx, Q4 q)
{
    if (!w->city) return;
    float K = AbyssK(w, s);
    // 見えている顎 (描く姿: のけぞり・突き出し込み) の噛む点から前へ。印が無ければ向きの値から
    V3 c = ld(s.drawP), fwd = rot(ldq(s.drawQ), v3(0, 0, 1)), bp, bd;
    if (!AbyssMarker(w, s, MkAbyssBite, bp, bd))
    {
        c = ld(s.p); fwd = rot(q, v3(0, 0, 1));
        bp = c + rot(q, v3(0, 0, 124.0f * K));
    }
    V3 a = lerp(c, bp, 0.5f), b = bp + fwd * (70.0f * K);
    int cb = -1; V3 cn;
    float t = CitySeg(w->city, a, b, 30.0f * K, &cb, &cn);
    if (t < 0 || cb < 0) return;
    V3 hp = lerp(a, b, t);
    V3 n = norm(cn, fwd * -1.0f);
    FxGougeBurst(w, hp, n, K);
    for (int i = 0; i < 3; i++) FxGouge(w, hp + rdir(w) * (15.0f * K), n, fwd, K);
    int bld = w->city->box[cb].bld;
    if (bld >= 0) AbyssScorch(w, hp + n * 4.0f, n, bld);
    if (bld >= 0 && !s.remote) Emit(w, EvBuilding, idx, bld, 0x10000, hp, AbyssBiteDmg);
}

static void FxAsh(World* w, V3 p, V3 n, float K, float amt);
// 柱が当たり続けている所 (0.08 秒ごと・どの画面でも同じ柱から出る): 当たり所は白く焼け、溶けた滴が弧を描いて飛んで冷めながら落ち、
// 焼かれた物は炎を上げずに灰になって舞い、白っぽい煙が太く立ちのぼる。路面なら砕けた舗装の塊が跳ね、
// 熱で膨らんだ空気が灰を地面に沿って押し広げる。遠く (1500 より先) では細かい滴と塊を出さない (粒の枠を船の爆発や煙に残す)
static void FxBeamImpact(World* w, V3 p, V3 n, V3 td, float K, bool ground)
{
    static const uint8_t white0[4] = { 255, 252, 246, 0 }, white1[4] = { 255, 150, 130, 0 };
    static const uint8_t melt0[4] = { 255, 235, 210, 0 }, melt1[4] = { 220, 45, 20, 0 };
    static const uint8_t smoke0[4] = { 92, 86, 84, 185 }, smoke1[4] = { 15, 14, 14, 30 };
    static const uint8_t surge0[4] = { 88, 82, 80, 165 }, surge1[4] = { 15, 14, 14, 28 };
    static const uint8_t glow0[4] = { 255, 96, 60, 0 }, glow1[4] = { 60, 6, 4, 0 };
    static const uint8_t tar0[4] = { 200, 80, 30, 245 }, tar1[4] = { 30, 26, 26, 225 };
    V3 out = norm(n - td * 0.3f, n);
    bool nearCam = dot(p - ld(w->camP), p - ld(w->camP)) < 1500.0f * 1500.0f;
    Emit(w, 0, p + n * (2.0f * K), v3(0, 0, 0), 0.14f, 36.0f * K, 56.0f * K, 0, white0, white1);
    for (int i = 0; nearCam && i < 3; i++)
    {
        V3 d = norm(out + rdir(w) * 0.7f + v3(0, 0.45f, 0), out);
        Emit(w, 1, p + d * (3.0f * K), d * rr(w, 18, 42), rr(w, 1.6f, 2.6f), 1.1f * K, 0.5f * K, 0.05f, melt0, melt1)->g = Gravity;
    }
    // 焼けた所が赤く光ったまま残り、ゆっくり冷めて暗くなる (消えた街の中で壊れた跡が見える)
    if (rnd(w) < 0.5f)
        Emit(w, 0, p + n * (1.5f * K) + rdir(w) * (8.0f * K), v3(0, 0, 0), rr(w, 5.0f, 7.0f), rr(w, 16, 24) * K, rr(w, 9, 14) * K, 0, glow0, glow1);
    // 灰と白い欠片が舞い続け、焼けた所から白っぽい煙が太く昇る
    FxAsh(w, p + out * (4.0f * K), out, K, 0.05f);
    if (rnd(w) < 0.45f)
        Emit(w, 7, p + out * (8.0f * K) + rdir(w) * (4.0f * K), out * rr(w, 4, 10) + v3(rr(w, -3, 3), rr(w, 16, 28), rr(w, -3, 3)),
             rr(w, 5.0f, 7.5f), rr(w, 12, 18) * K, rr(w, 40, 64) * K, 0.25f, smoke0, smoke1, rr(w, 0.05f, 0.2f));
    if (!ground) return;
    for (int i = 0; i < 2; i++)
    {
        float a = rr(w, 0, 6.2831853f);
        V3 d = v3(cosf(a), 0.08f, sinf(a));
        Emit(w, 7, p + d * (6.0f * K) + v3(0, 3.0f * K, 0), d * rr(w, 30, 70), rr(w, 2.0f, 3.2f), rr(w, 10, 16) * K, rr(w, 30, 48) * K, 1.1f, surge0, surge1);
    }
    for (int i = 0; nearCam && i < 2; i++)
    {
        V3 d = norm(v3(0, 1, 0) + rdir(w) * 0.8f - td * 0.3f, v3(0, 1, 0));
        float sz = rr(w, 1.5f, 3.5f) * K;
        Emit(w, 2, p + d * (2.0f * K), d * rr(w, 20, 45), rr(w, 2.5f, 3.5f), sz, sz * 0.9f, 0.1f, tar0, tar1)->g = Gravity;
    }
}

// 柱の線が街の物に当たる所 (0..1・当たらなければ -1)。長い柱を 1 本の線で調べると広い範囲の升を読むので、
// 手前から区切って調べ、当たった区切りで止める
static float AbyssCitySeg(const CityCol* c, V3 a, V3 d, float L, float r, int* hitBox, V3* nOut)
{
    const float Chunk = 260.0f;
    if (L < 1e-3f) return -1;
    for (float t0 = 0; t0 < L; t0 += Chunk)
    {
        float t1 = t0 + Chunk < L ? t0 + Chunk : L;
        float t = CitySeg(c, a + d * t0, a + d * t1, r, hitBox, nOut);
        if (t >= 0) return (t0 + (t1 - t0) * t) / L;
    }
    return -1;
}

// 柱に焼かれた所から舞う灰と白い花びら。焼かれた物は炎を上げる前に白く灰になり、灰の雲がゆっくり広がって沈み、
// 白い欠片が長いあいだ降り続け、熾火が赤く昇る。n = 噴き出す向き・amt = 量 (1 = 当たり始めの大きな噴き出し)。
// 遠く (1800 より先) では細かい欠片を出さない (粒の枠を近くの物に残す)
static void FxAsh(World* w, V3 p, V3 n, float K, float amt)
{
    // 灰は自分では光らない (光を受ける粒): 色は灰そのものの色 × 隠す量で、明るさはその場の光から付く。
    // 柱と熾火に照らされた側だけが明るく、柱が消えると暗い街の中の濃い灰色へ沈む。
    // 薄れる時は隠す量と色を同じ割合で落とす (隠す量だけ先に 0 へ寄せると、重なった灰が足す光になって白く飛ぶ)
    static const uint8_t ash0[4] = { 46, 44, 43, 74 }, ash1[4] = { 11, 10, 10, 18 };
    static const uint8_t pale0[4] = { 50, 48, 47, 64 }, pale1[4] = { 13, 12, 12, 16 };
    static const uint8_t petal0[4] = { 232, 224, 210, 240 }, petal1[4] = { 96, 90, 86, 220 };
    static const uint8_t ember0[4] = { 255, 150, 90, 0 }, ember1[4] = { 150, 20, 10, 0 };
    bool nearCam = dot(p - ld(w->camP), p - ld(w->camP)) < 1800.0f * 1800.0f;
    // 遠くでは灰の雲も半分にする (粒の枠は船の爆発や煙と共用)
    int clouds = (int)((1.5f + 14.0f * amt) * (nearCam ? 1.0f : 0.5f)), petals = nearCam ? (int)(1.5f + 22.0f * amt) : 0, embers = nearCam ? (int)(1.5f + 9.0f * amt) : 0;
    // 灰は面に沿って広い範囲から噴き、面の外へ流れ出てから重さで沈む (1 つの丸い塊にせず、裾を引いて垂れる幕にする)。
    // 小さな雲を数多く、出る所と速さをばらして重ねる。半分は沈み、半分は風に乗って漂う
    V3 t1 = norm(cross(n, fabsf(n.y) < 0.9f ? V3{ 0, 1, 0 } : V3{ 1, 0, 0 }), v3(1, 0, 0)), t2 = cross(n, t1);
    for (int i = 0; i < clouds; i++)
    {
        V3 at = p + (t1 * rr(w, -1, 1) + t2 * rr(w, -1, 1)) * ((14.0f + 22.0f * amt) * K);
        V3 vel = n * (rr(w, 12, 55) * (0.5f + amt)) + (t1 * rr(w, -1, 1) + t2 * rr(w, -1, 1)) * (rr(w, 6, 26) * (0.5f + amt)) + v3(0, rr(w, -3, 9), 0);
        Particle* q = Emit(w, 7, at, vel, rr(w, 5.0f, 8.5f), rr(w, 7, 13) * K, rr(w, 22, 44) * K * (0.7f + 0.3f * amt), 0.8f,
                           (i & 1) ? ash0 : pale0, (i & 1) ? ash1 : pale1, rr(w, 0, 0.35f));
        if (i & 1) q->g = 2.2f;
    }
    // 白い欠片は柱に照らされて白く散り、暗い街の中をゆっくり降りて路面に積もる
    for (int i = 0; i < petals; i++)
    {
        V3 d = norm(n + rdir(w) * 1.1f + v3(0, 0.5f, 0), n);
        float sz = rr(w, 2.8f, 5.6f) * K;
        Emit(w, 6, p + rdir(w) * (12.0f * K), d * (rr(w, 18, 60) * (0.6f + 0.6f * amt)), rr(w, 7.0f, 11.0f), sz, sz, 1.3f, petal0, petal1)->g = 4.5f;
    }
    for (int i = 0; i < embers; i++)
    {
        V3 d = norm(n + rdir(w) * 0.8f, n);
        Emit(w, 1, p + d * (rr(w, 0, 6.0f) * K), d * rr(w, 10, 35) + v3(0, rr(w, 5, 20), 0), rr(w, 1.5f, 3.5f), rr(w, 0.8f, 1.4f) * K, 0.3f * K, 0.5f, ember0, ember1);
    }
}

// 柱が物に届いた瞬間: 冷たい白の閃きが薄紅へ冷め、赤い残光が広がり、焼かれた物が灰と白い欠片になって噴き出す (火の玉は上げない)
static void FxCremate(World* w, V3 p, V3 n, float K)
{
    static const uint8_t fl0[4] = { 255, 252, 246, 0 }, fl1[4] = { 255, 150, 130, 0 };
    static const uint8_t red0[4] = { 120, 30, 28, 0 }, red1[4] = { 0, 0, 0, 0 };
    Emit(w, 0, p, v3(0, 0, 0), 0.22f, 40.0f * K, 75.0f * K, 0, fl0, fl1);
    Emit(w, 0, p, v3(0, 0, 0), 0.9f, 40.0f * K, 130.0f * K, 0, red0, red1);
    FxAsh(w, p, n, K, 1.0f);
}

// 柱が出た瞬間: 目の前が白く弾け、火の粉が柱の向きへ扇に噴き、灰の輪が柱のまわりへ押し広げられ、巣の足元の土煙が外へ走る
static void FxBeamLaunch(World* w, const Ship& s, V3 tp, V3 td, float K)
{
    static const uint8_t fl0[4] = { 255, 252, 246, 0 }, fl1[4] = { 255, 150, 130, 0 };
    static const uint8_t red0[4] = { 150, 36, 30, 0 }, red1[4] = { 0, 0, 0, 0 };
    static const uint8_t sp0[4] = { 255, 244, 232, 0 }, sp1[4] = { 220, 60, 44, 0 };
    static const uint8_t ash0[4] = { 52, 49, 47, 84 }, ash1[4] = { 11, 10, 10, 18 };
    V3 cam = ld(w->camP);
    float dc = len(tp - cam);
    bool nearCam = dc < 2600.0f * K;
    Emit(w, 0, tp, v3(0, 0, 0), 0.2f, 50.0f * K, 150.0f * K, 0, fl0, fl1);
    Emit(w, 0, tp, v3(0, 0, 0), 0.9f, 60.0f * K, 190.0f * K, 0, red0, red1);
    AddLight(w, tp + td * (30.0f * K), 520.0f * K, 3.0f, 2.4f, 2.2f, 0.45f);
    w->shake += 1.3f * clampf(1.0f - dc / (2600.0f * K), 0, 1);
    V3 t1 = norm(cross(td, fabsf(td.y) < 0.9f ? V3{ 0, 1, 0 } : V3{ 1, 0, 0 }), v3(1, 0, 0)), t2 = cross(td, t1);
    int sparks = nearCam ? 72 : 24, ring = nearCam ? 30 : 12;
    for (int i = 0; i < sparks; i++)
    {
        V3 d = norm(td + rdir(w) * 0.42f, td);
        Emit(w, 1, tp + d * (rr(w, 0, 20.0f) * K), d * (rr(w, 260, 760) * K), rr(w, 0.25f, 0.75f), rr(w, 1.4f, 3.2f) * K, 0.4f * K, 0.9f, sp0, sp1);
    }
    for (int i = 0; i < ring; i++)
    {
        float a = 6.2831853f * (i + rr(w, 0, 1)) / ring;
        V3 o = t1 * cosf(a) + t2 * sinf(a);
        Particle* q = Emit(w, 7, tp + o * (rr(w, 18, 34) * K) + td * (rr(w, 0, 30) * K), o * (rr(w, 110, 240) * K) + td * (rr(w, 20, 90) * K),
                           rr(w, 1.6f, 2.8f), rr(w, 10, 16) * K, rr(w, 34, 60) * K, 1.6f, ash0, ash1);
        q->g = 1.5f;
    }
    float gy = w->prm[PGroundY];
    if (gy > -1e5f && nearCam)
    {
        V3 base = ld(s.p);
        for (int i = 0; i < 28; i++)
        {
            float a = 6.2831853f * (i + rr(w, 0, 1)) / 28.0f, r0 = rr(w, 150, 230) * K;
            V3 o = v3(cosf(a), 0, sinf(a));
            Emit(w, 7, v3(base.x + o.x * r0, gy + rr(w, 2, 14), base.z + o.z * r0), o * rr(w, 120, 260) + v3(0, rr(w, 6, 28), 0),
                 rr(w, 2.4f, 4.2f), rr(w, 18, 30), rr(w, 60, 110), 1.1f, ash0, ash1)->g = 0.8f;
        }
    }
}

// 噛んだ瞬間: 噛み合った歯の間が白く弾け、火の粉と唾の飛沫が前と横へ飛び、灰が前へ吐き出される
static void FxBiteSnap(World* w, V3 bp, V3 fwd, float K)
{
    static const uint8_t fl0[4] = { 255, 250, 244, 0 }, fl1[4] = { 255, 120, 100, 0 };
    static const uint8_t sp0[4] = { 255, 240, 226, 0 }, sp1[4] = { 200, 50, 40, 0 };
    static const uint8_t ash0[4] = { 52, 49, 47, 84 }, ash1[4] = { 11, 10, 10, 18 };
    V3 cam = ld(w->camP);
    float dc = len(bp - cam);
    Emit(w, 0, bp, v3(0, 0, 0), 0.14f, 26.0f * K, 80.0f * K, 0, fl0, fl1);
    AddLight(w, bp, 300.0f * K, 2.2f, 1.5f, 1.3f, 0.3f);
    w->shake += 1.0f * clampf(1.0f - dc / (1800.0f * K), 0, 1);
    if (dc > 2600.0f * K) return;
    V3 t1 = norm(cross(fwd, fabsf(fwd.y) < 0.9f ? V3{ 0, 1, 0 } : V3{ 1, 0, 0 }), v3(1, 0, 0)), t2 = cross(fwd, t1);
    for (int i = 0; i < 44; i++)
    {
        // 歯の並びに沿って横へ広く、前へ少し (閉じる顎に押し出される)
        float a = rr(w, 0, 6.2831853f);
        V3 d = norm(fwd * rr(w, 0.1f, 0.9f) + (t1 * cosf(a) + t2 * sinf(a)) * rr(w, 0.5f, 1.0f), fwd);
        Emit(w, 1, bp + d * (rr(w, 4, 22) * K), d * (rr(w, 120, 420) * K), rr(w, 0.2f, 0.6f), rr(w, 1.2f, 2.6f) * K, 0.3f * K, 1.0f, sp0, sp1);
    }
    for (int i = 0; i < 16; i++)
    {
        V3 d = norm(fwd + rdir(w) * 0.7f, fwd);
        Emit(w, 7, bp + d * (rr(w, 6, 26) * K), d * (rr(w, 40, 130) * K), rr(w, 1.4f, 2.6f), rr(w, 8, 14) * K, rr(w, 26, 46) * K, 1.4f, ash0, ash1)->g = 1.5f;
    }
}

void StepAbyss(World* w, Ship& s, int idx, float dt)
{
    static const uint8_t fleck0[4] = { 240, 232, 224, 0 }, fleck1[4] = { 200, 60, 50, 0 };
    static const uint8_t suck0[4] = { 196, 190, 186, 0 }, suck1[4] = { 255, 250, 245, 0 }; // 吸い寄せられる灰が、目に近づくほど白く照らされる
    if (s.model != 1) { s.abyssV = 0; return; }
    // 消えた柱の通り道の煙は 6 秒で消える
    if (s.trailAge > 0) { s.trailAge += dt; if (s.trailAge > 6.0f) s.trailAge = 0; }
    float target = s.sig[SgAimPitch];
    s.abyssV = s.remote ? approach(s.abyssV, target, 18.0f, dt) : target;
    float v = s.abyssV;
    if (v < 0.01f) { s.abyssEmit = 0; s.abyssHit = 0; s.abyssPeak = 0; return; }
    float c = clampf(v / 0.3f, 0, 1), e = clampf((v - 0.3f) / 0.7f, 0, 1);
    // 柱は伸び切ったら縮まない: 伸びの値が山から下がり始めたら、長さは山のまま細く薄れて消える (live = 山に対する今の割合)
    if (e > s.abyssPeak) s.abyssPeak = e;
    float full = s.abyssPeak;
    float live = full > 0.001f ? clampf(e / full, 0, 1) : 0;
    bool strong = live > 0.5f; // 薄れ切る前の柱だけが物を焼く
    V3 tp, td;
    if (!AbyssTip(w, s, tp, td)) return;
    float reach = AbyssReach(w, s), K = AbyssK(w, s);
    // 柱はビルで止まる (棟を盾にできる)。当たった棟は焼けて崩れていく (削りは化物の人の手元から出来事で渡す)
    float want = full * reach;
    s.abyssLen = want;
    if (e > 0 && w->city)
    {
        int cb = -1; V3 cn;
        float t = AbyssCitySeg(w->city, tp, td, want, 6.0f * K, &cb, &cn);
        // 路面 (川なら水面) でも止まる: 下を向いた柱が地面の下へ抜けない
        float tg = -1;
        float gy = w->prm[PGroundY];
        V3 te = tp + td * want;
        if (gy > -1e5f && tp.y > gy && te.y <= gy) tg = (tp.y - gy) / (tp.y - te.y);
        bool ground = tg >= 0 && (t < 0 || tg < t);
        if (ground) t = tg;
        if (t >= 0)
        {
            s.abyssLen = t * want;
            V3 hp = tp + td * s.abyssLen;
            int bld = !ground && cb >= 0 ? w->city->box[cb].bld : -1;
            V3 n = ground ? v3(0, 1, 0) : norm(cn, td * -1.0f);
            if (strong)
            {
                // 当たり所の近くにいるほど画面が揺れる (焼き切る重さ・どの画面でも自分のカメラからの距離で)
                float dc = len(hp - ld(w->camP));
                float near_ = clampf(1.0f - dc / (1400.0f * K), 0, 1);
                w->shake += dt * 2.4f * near_ * near_;
                s.abyssBurn += dt;
                s.abyssBlast -= dt;
                bool wet = ground && CityWet(w->city, hp.x, hp.z);
                // 当たり始め: 当たり所が白く閃いて、焼かれた物が灰になって噴き出し、壁の塊が四方へ飛ぶ (水面は水柱だけ)
                if (s.abyssHit <= 0 && !wet)
                {
                    FxCremate(w, hp + n * (6.0f * K), n, K);
                    FxGougeBurst(w, hp, n, K, false);
                    AddLight(w, hp + n * (20.0f * K), 280.0f * K, 2.4f, 1.9f, 1.7f, 2.2f);
                }
                s.abyssHit += dt;
                if (s.abyssBurn > 0.08f)
                {
                    FxHit(w, hp, td * (-120.0f * K));
                    if (wet) FxWater(w, hp, td * (120.0f * K), true);
                    else
                    {
                        if (ground) FxGround(w, hp, td * (120.0f * K));
                        else FxGouge(w, hp, n, td, K);
                        FxBeamImpact(w, hp, n, td, K, ground);
                    }
                    // 削る量は棟の大きさで決まるので、当てていた秒だけを送る (C# が棟ごとの速さを掛ける)
                    if (bld >= 0 && !s.remote) Emit(w, EvBuilding, idx, bld, 0x50000, hp, s.abyssBurn);
                    s.abyssBurn = 0;
                }
                if (s.abyssBlast <= 0)
                {
                    s.abyssBlast = rr(w, 0.28f, 0.42f);
                    // 川面: 水柱と水の音だけ。路面: 爆ぜて周りの車を巻き込む (車は各自の画面で決める・撃った人の印は立てない)
                    if (wet) Emit(w, EvGround, idx, 0, 2, hp, 0);
                    else
                    {
                        FxGougeBurst(w, hp, n, K, false);
                        FxAsh(w, hp + n * (4.0f * K), n, K, 0.3f);
                        // 薙いだ跡が燃え残る (路面の焼け跡も 18 秒くすぶる)
                        AbyssScorch(w, hp + n * 4.0f, n, bld);
                        if (ground) Emit(w, EvGround, idx, 0, 1, hp, 0);
                        // 棟の壁は当てた所からひびが走り、当て続けるほど広がる (柱が棟で止まっている間に削れていくのが見える)
                        else if (bld >= 0) AddCrack(w, hp, n, rr(w, 40.0f, 70.0f), bld, (int32_t)(rnd(w) * 65535.0f));
                    }
                }
            }
        }
        else { s.abyssBlast = 0; s.abyssHit = 0; }
    }
    else s.abyssHit = 0;
    // 消えた後に漂う煙のために、力のある間の柱の通り道を控える。薄れ始めたら煙の時計を回し始める
    if (e > 0)
    {
        if (live >= 0.97f) { st(s.trailP, tp); st(s.trailD, td); s.trailL = s.abyssLen; s.trailAge = 0; }
        else if (s.trailAge <= 0 && s.trailL > 1.0f) s.trailAge = 1e-3f;
    }
    V3 sv = ld(s.v);
    float I = 0.5f * c + 1.3f * e;
    AddLight(w, tp + td * (8.0f * K + (s.abyssLen < 300.0f ? s.abyssLen : 300.0f) * 0.3f), (90.0f + 200.0f * e) * K, 1.15f * I, 0.82f * I, 0.74f * I, 0.1f, -1, v3(0, 0, 0), 760 + idx);
    // 柱の先が届いた所も照らす (捕らえられる船が光に包まれる・受ける側からは柱が自分の船の陰になるので、これが一番の合図)。
    // 物に当たっていれば当たり所が白く焼けて周りの壁を強く照らす。もう 1 つの光は柱の上でカメラに一番近い所に置く
    // (長い柱が頭の上や横を通ると、見ている人のまわりの街が柱の色に照らされる)
    if (e > 0)
    {
        bool hit = s.abyssLen < want - 1.0f;
        AddLight(w, tp + td * (s.abyssLen - (hit ? 10.0f * K : 0.0f)), ((hit ? 170.0f : 90.0f) * e + 30.0f) * K, 2.2f * e, 1.7f * e, 1.5f * e, 0.1f, -1, v3(0, 0, 0), 770 + idx);
        float u = clampf(dot(ld(w->camP) - tp, td), 0, s.abyssLen);
        AddLight(w, tp + td * u, (170.0f * e) * K, 1.0f * e, 0.62f * e, 0.56f * e, 0.1f, -1, v3(0, 0, 0), 780 + idx);
    }
    s.abyssEmit -= dt;
    int guard = 0;
    while (s.abyssEmit <= 0 && guard++ < 8)
    {
        s.abyssEmit += e > 0 ? 1.0f / 140.0f : 1.0f / (30.0f + 60.0f * c);
        if (e > 0)
        {
            if (!strong) continue;
            // 柱の縁を先へ流される灰と熾火: 柱の上でカメラに近い辺りに出す (長い柱の全部には撒かない)
            float L = s.abyssLen;
            V3 side = rdir(w);
            side = norm(side - td * dot(side, td), cross(td, v3(0, 1, 0)));
            float u0 = clampf(dot(ld(w->camP) - tp, td), 0, L);
            float u = clampf(u0 + rr(w, -520.0f, 420.0f), 0, L);
            V3 p = tp + td * u + side * (rr(w, 22.0f, 62.0f) * K);
            V3 vel = sv + td * (rr(w, 500, 900) * K * 0.5f) + side * (rr(w, 4, 22) * K);
            Emit(w, 1, p, vel, rr(w, 0.3f, 0.6f), rr(w, 1.2f, 2.6f) * K, 0.4f, 0.3f, fleck0, fleck1);
            // 柱の肌から外へ弾ける火の粉 (2 回に 1 回): 焼けた空気が柱の縁で爆ぜ続ける
            if (rr(w, 0, 1) < 0.5f)
            {
                V3 sp = tp + td * u + side * (rr(w, 6.0f, 14.0f) * K);
                Emit(w, 1, sp, sv + side * (rr(w, 90, 260) * K) + td * (rr(w, 60, 240) * K), rr(w, 0.18f, 0.42f), rr(w, 1.0f, 2.0f) * K, 0.3f * K, 0.8f, fleck0, fleck1);
            }
        }
        else
        {
            // 溜め: 前の広い所から灰が目へ吸い込まれる
            V3 from = tp + rdir(w) * (rr(w, 60.0f, 170.0f) * K) + td * (rr(w, 20.0f, 90.0f) * K);
            float life = rr(w, 0.35f, 0.6f);
            Emit(w, 1, from, sv + (tp - from) * (1.0f / life), life, rr(w, 1.0f, 1.8f) * K, 0.4f, 0, suck0, suck1);
            // 巣のまわりの地面から灰の塊が巻き上がり、縮みながら目へ集まる (光を受ける粒: 目の光に近づくほど片側が照らされ、
            // 遠くからは花の足元から暗い幕が立ちのぼって真ん中へ吸い込まれて見える)
            static const uint8_t gat0[4] = { 60, 57, 56, 100 }, gat1[4] = { 104, 98, 96, 170 };
            float gy = w->prm[PGroundY];
            float ga = rr(w, 0, 6.2831853f), gr = rr(w, 140.0f, 360.0f) * K;
            V3 gf = tp + v3(cosf(ga) * gr, 0, sinf(ga) * gr);
            gf.y = gy > -1e5f ? gy + rr(w, 4.0f, 70.0f) : tp.y + rr(w, -120.0f, 120.0f) * K;
            float gl = rr(w, 0.7f, 1.05f);
            Emit(w, 7, gf, sv + (tp - gf) * (1.0f / gl), gl, rr(w, 9.0f, 16.0f) * K, rr(w, 3.0f, 5.0f) * K, 0, gat0, gat1);
        }
    }
}

// 化物の周りを漂う光の花粉 (気配)。粒の枠を使わず、番号と時刻だけで位置を決める (爆発や噴射の粒の枠を奪わない)。
// 花の冠の周りに生まれ、ゆっくり漂いながら後ろ (根の向き) へ流れて薄れる。近くでカメラを塞がないよう、近い粒は薄くする
static int WriteAbyssMotes(World* w, FrameArgs* a, int n, const Ship& s, V3 cam, V3 cr, V3 cu)
{
    const int Motes = 56;
    uint8_t* out = a->fxVerts;
    static const float uvRound[4][2] = { { 0, 0 }, { 1, 0 }, { 1, 1 }, { 0, 1 } };
    Q4 q = ldq(s.drawQ);
    V3 c = ld(s.drawP);
    float tm = (float)w->time, K = AbyssK(w, s);
    for (int i = 0; i < Motes && n < a->fxCap; i++)
    {
        uint32_t h = Hash32((uint32_t)i * 2654435761u + 977u);
        float h1 = (float)(h & 1023) / 1023.0f, h2 = (float)((h >> 10) & 1023) / 1023.0f, h3 = (float)((h >> 20) & 1023) / 1023.0f;
        float period = 7.0f + 6.0f * h3;
        float ph = tm / period + h1;
        float f = ph - floorf(ph);
        float cyc = floorf(ph);
        // 生まれる所は周期ごとに変える (同じ所に湧き続けない)
        uint32_t g = Hash32(h ^ (uint32_t)(int)cyc * 40503u);
        float g1 = (float)(g & 1023) / 1023.0f, g2 = (float)((g >> 10) & 1023) / 1023.0f;
        float ang = g1 * 6.2831853f, rad = ((i & 7) == 0 ? 60.0f : 110.0f) + 110.0f * g2;
        // 前 = +z (化物の向き)。冠の周り (前寄り) に生まれ、後ろへ流れる
        V3 lp = v3(cosf(ang) * rad, sinf(ang) * rad, 60.0f - 50.0f * h2 - f * (220.0f + 120.0f * h3));
        lp.x += sinf(tm * 0.7f + h1 * 12.0f) * 14.0f;
        lp.y += sinf(tm * 0.53f + h2 * 9.0f) * 14.0f;
        V3 p = c + rot(q, lp * K);
        float life = sinf(3.1415927f * f);
        float dist = len(p - cam);
        float nearFade = clampf((dist - 30.0f) / 60.0f, 0, 1);
        float tw = 0.75f + 0.25f * sinf(tm * (2.0f + 3.0f * h2) + h3 * 20.0f);
        float I = life * life * nearFade * tw;
        if (I < 0.02f) continue;
        // 8 つに 1 つは大きく淡い光の霞 (冠を包む気配)・残りは光の花粉
        bool haze = (i & 7) == 0;
        float sz = (haze ? 70.0f + 70.0f * h2 : 4.0f + 6.0f * h2) * K;
        float warm = h3;
        float gain = haze ? 0.16f : 1.0f;
        uint8_t col[4] = { (uint8_t)clampf((170 + 85 * warm) * I * gain, 0, 255), (uint8_t)clampf((120 + 100 * warm) * I * gain, 0, 255), (uint8_t)clampf((240 - 80 * warm) * I * gain, 0, 255), 0 };
        V3 r = cr * sz, u = cu * sz;
        V3 vs[4] = { p - r - u, p + r - u, p + r + u, p - r + u };
        PutQuad(out, n++, vs, col, uvRound);
    }
    // 線香の煙: 萼に挿した線香の束の先 (形の線香の位置・化物の局所) から、化物の向きに関わらず真上へ昇る。
    // 下の方は細くまっすぐ (静かな部屋の線香の煙)・上へ行くほど崩れて渦を巻き、広がって薄れる
    // 後ろの 2 つは上の花びらの付け根の燃え残りから昇る煙 (線香より太く濃く、速く昇って大きく崩れる・煤の茶を帯びる)
    static const float incense[5][3] = { { -6.4f, 94.1f, -39.7f }, { -36.3f, 87.5f, -36.3f }, { 6.0f, 91.8f, -40.2f }, { -46.0f, 46.0f, 8.0f }, { 50.0f, 40.0f, 4.0f } };
    const int Puffs = 40;
    for (int b = 0; b < 5; b++)
    {
        V3 base = c + rot(q, v3(incense[b][0], incense[b][1], incense[b][2]) * K);
        bool fire = b >= 3;
        for (int j = 0; j < Puffs && n < a->fxCap; j++)
        {
            float ph = tm * (fire ? 0.06f + 0.008f * b : 0.035f + 0.006f * b) + ((float)j + 0.37f * b) / Puffs;
            float f = ph - floorf(ph);
            float curl = clampf((f - (fire ? 0.08f : 0.18f)) / 0.6f, 0, 1);
            curl = curl * curl;
            float A = (fire ? 90.0f : 46.0f) * curl * K;
            float ox = sinf(f * 9.0f + tm * 0.31f + b * 2.1f) * A + sinf(f * 23.0f + tm * 0.9f + b) * A * 0.25f;
            float oz = cosf(f * 7.0f - tm * 0.23f + b * 1.3f) * A * 0.8f;
            V3 p = base + v3(ox, f * (fire ? 520.0f : 300.0f) * K, oz);
            float dist = len(p - cam);
            float nearFade = clampf((dist - 40.0f) / 80.0f, 0, 1);
            float in = clampf(f / 0.04f, 0, 1);
            float out_ = (1.0f - f) * (1.0f - f);
            float I = in * out_ * nearFade * (0.8f + 0.2f * sinf(tm * 1.7f + j * 2.3f));
            if (I < 0.02f) continue;
            float sz = (fire ? 6.0f + 70.0f * powf(f, 1.1f) : 1.8f + 30.0f * powf(f, 1.3f)) * K;
            float tall = fire ? 1.6f - 0.5f * curl : 3.6f - 2.6f * curl;
            // どちらもその場の光を受ける塊 (色 = 煙の色 × 覆う割合・a = 覆う割合)。燃える煙は煤で濃く、線香の煙は薄い。
            // 縦は世界の上へ伸ばす (カメラの上へ伸ばすと、機体を傾けた時に煙の柱ごと傾く)
            float A_ = (fire ? 0.5f : 0.2f) * I;
            uint8_t col[4] = { (uint8_t)clampf((fire ? 46.0f : 150.0f) * A_, 0, 255), (uint8_t)clampf((fire ? 36.0f : 146.0f) * A_, 0, 255), (uint8_t)clampf((fire ? 32.0f : 158.0f) * A_, 0, 255), (uint8_t)clampf(255.0f * A_, 0, 255) };
            V3 tc = (cam - p) * (1.0f / (dist + 1e-3f));
            V3 rx = norm(cross(v3(0, 1, 0), tc), cr);
            V3 uy = norm(cross(tc, rx), v3(0, 1, 0));
            V3 r = rx * sz, u = uy * (sz * tall);
            V3 vs[4] = { p - r - u, p + r - u, p + r + u, p - r + u };
            float sd = (float)((j + b * 7) & 31) * 2.0f;
            float uvp[4][2] = { { -14, sd }, { -13, sd }, { -13, sd + 1 }, { -14, sd + 1 } };
            PutQuad(out, n++, vs, col, uvp);
        }
    }
    return n;
}

const int AbyssSegs = 14;  // 柱の殻を軸に沿って区切る数 (太さを区切りごとに揺らす・目の近くほど細かい)
const int AbyssSoot = 22;  // 柱の縁を先へ引かれていく煤の筋
const int AbyssTrail = 36; // 消えた柱の通り道に残る煙の塊 (C# の MaxFx の枠もこの数で取る)
// 光の柱の殻の輪の半径 (目の所 → 1500 先)。外から 焼けた空気・血の色の外の光・象牙色の中の光・白い芯
static const float BeamR0[4] = { 62.0f, 40.0f, 20.0f, 8.0f }, BeamR1[4] = { 135.0f, 78.0f, 34.0f, 12.0f };

// 光の柱の殻 4 層を書く (化物の技の柱と、船に付かない柱が同じ物を使う)。tp = 出どころ・td = 向き・L = 長さ・kk = 太さの倍率・
// g0 = 明るさ・hitting = 先が物に当たっている (切り口のまま終える)。戻り = 書いた後の板の数
// soften = 柱の中にいるカメラのまわりを薄くする (自分の出した柱と、台本の映像の柱には掛けない)
static int WriteBeamShells(uint8_t* out, int n, int cap, V3 tp, V3 td, float L, float kk, float g0, bool hitting, float tm, V3 cam, V3 cu, bool soften)
{
    static const float Cr[4][3] = { { 0.42f, 0.05f, 0.06f }, { 0.95f, 0.14f, 0.12f }, { 1.0f, 0.60f, 0.50f }, { 1.0f, 0.98f, 0.96f } };
    // 白く飛ぶのは芯だけにする: 中の殻は芯より暗い薄紅・外の殻は濃い血の色 (重ねて白へ届かない明るさ)
    static const float Gain[4] = { 14.0f, 30.0f, 26.0f, 96.0f };
    static const float Pw[4] = { 2.4f, 1.7f, 1.1f, 0.45f };  // 輪郭への薄れ方 (外の殻ほどやわらかい)
    static const int Lv[4] = { 3, 0, 1, 2 };   // シェーダの層 (0 外の光・1 中の光・2 白い芯・3 焼けた空気)
    static const int Sides[4] = { 12, 10, 10, 6 };
    V3 u0 = norm(cross(td, fabsf(td.y) < 0.9f ? V3{ 0, 1, 0 } : V3{ 1, 0, 0 }), cu);
    V3 v0 = cross(td, u0);
    // 柱に呑まれた側 (狙われた船) のカメラは柱の軸の上にいる: そのままだと殻の中から軸に沿って覗く形になり、画面の全部が白く飛んで
    // 何も見えなくなる (よける手がかりも、当たった後の自分の船も)。カメラが柱の中 (出どころから離れた先) にいる分だけ、
    // 軸に沿って覗く時の明るさの足しを止め、カメラの近くの殻を薄くする。柱を外から見る画面 (化物を操る人・横から見る人) は変わらない
    float insideK = 0;
    if (soften)
    {
        V3 cv = cam - tp;
        float ca = dot(cv, td);
        if (ca > 120.0f * kk && ca < L + 200.0f)
        {
            float wid = BeamR0[0] + (BeamR1[0] - BeamR0[0]) * clampf(ca / 1500.0f, 0, 1.3f);
            insideK = clampf(1.6f - len(cv - td * ca) / (wid * kk), 0, 1);
        }
    }
    float thickMin = 0.28f + 0.72f * insideK;
    for (int l = 0; l < 4; l++)
    {
        int S = Sides[l];
        if (n + S * AbyssSegs > cap) break;
        float lv = (float)Lv[l] * 2.0f;
        float g = Gain[l] * g0;
        // 付け根は細く暗い所から立ち上がる (写真の面から光が絞り出される)。
        // 輪の頂点 (位置と明るさ) は輪ごとに 1 回だけ作り、前の輪と今の輪をつないで面にする
        V3 ringP[2][12];
        float ringW[2][12];
        float da = 0;
        for (int j = 0; j <= AbyssSegs; j++)
        {
            float f = powf((float)j / AbyssSegs, 1.5f), dist = L * f;
            // 目から先へ流れる塊 (620 ごと・1 秒に 1400 進む) と、縁の細かい沸き
            float ph = dist / 620.0f - tm * 2.3f;
            float lump = sinf(6.2831853f * (ph - floorf(ph)));
            lump = lump > 0 ? lump * lump : 0;
            float boil = 0.06f * sinf(dist * 0.031f - tm * 29.0f + l * 1.7f) + 0.04f * sinf(dist * 0.057f - tm * 43.0f + l);
            float wid = BeamR0[l] + (BeamR1[l] - BeamR0[l]) * clampf(dist / 1500.0f, 0, 1.3f);
            // 塊で膨らみ縁が沸くのは外の 2 層 (光に焼かれた空気) だけ。光そのもの (中の光と白い芯) は太さを保って真っすぐ通る
            float wob = l < 2 ? (l == 0 ? 0.08f : 0.12f) * lump + boil : 0.0f;
            float wr = j == 0 ? BeamR0[l] * kk * 0.5f : wid * kk * (1.0f + wob);
            // 物に当たっている時は、外の殻を先の手前で芯の太さまで絞る (太い筒が壁や地面に食い込んだ直線の切り口を出さない・
            // 光は当たり所の閃光の中へ絞り込まれる)
            if (hitting && l != 3 && j > 0)
            {
                float core = (BeamR0[3] + (BeamR1[3] - BeamR0[3]) * clampf(dist / 1500.0f, 0, 1.3f)) * kk;
                float e = clampf((L - dist) / (wid * kk * 1.5f + 1.0f), 0, 1);
                wr = core + (wr - core) * sqrtf(e);
            }
            // 先: 物に当たっていれば切り口のまま・当たっていなければ先の 1 割で溶けて消える
            float gr = j == 0 ? 0.0f : (hitting ? 1.0f : clampf((1.0f - f) / 0.12f, 0, 1));
            V3 pc = tp + td * dist;
            V3* rp = ringP[j & 1];
            float* rw = ringW[j & 1];
            for (int q = 0; q < S; q++)
            {
                float ang = 6.2831853f * q / S;
                V3 nq = u0 * cosf(ang) + v0 * sinf(ang);
                rp[q] = pc + nq * wr;
                // 見る線を軸に沿う分と横切る分に分ける。輪郭への薄れは横切る分と面の向きから、
                // 明るさは軸とのなす角から: 軸に沿って覗くほど見る線が光の中を長く通るので明るい (上限 3.5 倍)。
                // 化物を操る人は柱をほぼ真後ろから見るので、これが無いと自分の柱が細く暗い筋にしか見えない
                V3 vd = norm(cam - rp[q], cu);
                V3 vp = vd - td * dot(vd, td);
                float sn = len(vp);
                float nv = sn > 1e-3f ? fabsf(dot(nq, vp)) / sn : 1.0f;
                float thick = 1.0f / (sn > thickMin ? sn : thickMin);
                // 手前と奥の壁の 2 枚が重なって足されるので半分ずつ
                rw[q] = powf(nv, Pw[l]) * g * 0.5f * thick * gr;
                if (insideK > 0)
                {
                    // カメラから 60 以内の殻は消し、380 先で元の明るさへ。柱の中にいても、先 (化物の側) の光と街は見える
                    V3 cd = cam - rp[q];
                    float nearK = clampf((len(cd) - 60.0f) / 320.0f, 0, 1);
                    rw[q] *= 1.0f - insideK * (1.0f - 0.5f * nearK);
                }
            }
            if (j > 0)
            {
                const V3* pp = ringP[(j - 1) & 1];
                const float* pw = ringW[(j - 1) & 1];
                float xa = 13.0f + da / 4096.0f, xb = 13.0f + dist / 4096.0f;
                for (int q = 0; q < S; q++)
                {
                    int q1 = (q + 1) % S;
                    V3 vs[4] = { pp[q], pp[q1], rp[q1], rp[q] };
                    const float ws[4] = { pw[q], pw[q1], rw[q1], rw[q] };
                    uint8_t col[4][4];
                    for (int c4 = 0; c4 < 4; c4++)
                    {
                        col[c4][0] = (uint8_t)clampf(Cr[l][0] * ws[c4], 0, 255);
                        col[c4][1] = (uint8_t)clampf(Cr[l][1] * ws[c4], 0, 255);
                        col[c4][2] = (uint8_t)clampf(Cr[l][2] * ws[c4], 0, 255);
                        col[c4][3] = 0;
                    }
                    float ua = (float)q / S, ub = (float)(q + 1) / S;
                    float uv[4][2] = { { xa, lv + ua }, { xa, lv + ub }, { xb, lv + ub }, { xb, lv + ua } };
                    PutQuadC(out, n++, vs, col, uv);
                }
            }
            da = dist;
        }
    }
    return n;
}

// 船に付かない光の柱 (毎フレーム)。太さと明るさは置いた側の半径から: 外の光の半径が化物の柱 (40) の何倍か。
// 細い間 (撃つ前の狙いの線・消え際) は暗い。柱の上でカメラに一番近い所に光を置き、そばを通る船や街を柱の色で照らす
int WriteFreeBeams(World* w, FrameArgs* a, int n, V3 cam, V3 cu)
{
    float tm = (float)fmod(w->time, 3600.0);
    for (int i = 0; i < MaxFreeBeams; i++)
    {
        FreeBeam& b = w->freeBeam[i];
        if (!b.on || b.len < 1.0f || b.r < 0.05f) continue;
        V3 tp = ld(b.p), td = ld(b.d);
        float flick = 1.0f + 0.05f * sinf(tm * 37.0f + i * 2.1f) + 0.03f * sinf(tm * 23.0f + 1.3f);
        float kk = b.r / BeamR0[1], e = clampf(b.r / 12.0f, 0, 1);
        n = WriteBeamShells(a->fxVerts, n, a->fxCap, tp, td, b.len, kk * flick, 0.15f + 0.85f * e * e, false, tm, cam, cu, false);
        float u = clampf(dot(cam - tp, td), 0, b.len);
        AddLight(w, tp + td * u, 170.0f * kk + 60.0f, 1.6f * e, 1.0f * e, 0.9f * e, 0.1f, -1, v3(0, 0, 0), 790 + i);
    }
    return n;
}

// 花の弾幕 (毎フレーム)。細い光の筋は柱と同じ筒の殻を 2 層 (色の付いた外の光と白い芯) だけ書く。
// 花びらは世界の中で向きを持つ薄い板を中の筋で折った 2 枚: 両側の面が別の向きで光を受けるので、回ると陰が変わる。
// 深さを書かないので、花びらは遠い物から書く
int WriteBloom(World* w, FrameArgs* a, int n, V3 cam, V3 cu)
{
    uint8_t* out = a->fxVerts;
    float tm = (float)fmod(w->time, 3600.0);
    static const float RayCr[3][3] = { { 0.95f, 0.14f, 0.12f }, { 1.0f, 0.86f, 0.74f }, { 1.0f, 0.42f, 0.30f } };
    static const float RayF[4] = { 0.0f, 0.1f, 0.82f, 1.0f }, RayG[4] = { 0.35f, 1.0f, 1.0f, 0.0f };
    int lit = -1;
    float litK = 0, litU = 0;
    for (int i = 0; i < w->rayN; i++)
    {
        const float* it = w->ray + i * RayStride;
        float L = it[6], R = it[7], br = it[8];
        if (L < 1.0f || R < 0.05f || br < 0.01f) continue;
        if (n + RayQuads > a->fxCap) break;
        V3 tp = ld(it), td = ld(it + 3);
        int tint = (int)it[9];
        if (tint < 0 || tint > 2) tint = 0;
        V3 u0 = norm(cross(td, fabsf(td.y) < 0.9f ? V3{ 0, 1, 0 } : V3{ 1, 0, 0 }), cu);
        V3 v0 = cross(td, u0);
        float flick = 1.0f + 0.06f * sinf(tm * 41.0f + i * 2.7f);
        for (int l = 0; l < 2; l++)
        {
            int S = l == 0 ? 6 : 5;
            float wr = (l == 0 ? R : R * 0.3f) * flick, g = (l == 0 ? 70.0f : 230.0f) * br, pw = l == 0 ? 1.7f : 0.45f;
            float lv = l == 0 ? 0.0f : 4.0f;
            const float* cr = l == 0 ? RayCr[tint] : RayCr[1];
            V3 ringP[2][6];
            float ringW[2][6];
            for (int j = 0; j < 4; j++)
            {
                float dist = L * RayF[j];
                V3 pc = tp + td * dist;
                V3* rp = ringP[j & 1];
                float* rw = ringW[j & 1];
                for (int q = 0; q < S; q++)
                {
                    float ang = 6.2831853f * q / S;
                    V3 nq = u0 * cosf(ang) + v0 * sinf(ang);
                    rp[q] = pc + nq * (j == 3 ? wr * 0.4f : wr);
                    V3 vd = norm(cam - rp[q], cu);
                    V3 vp = vd - td * dot(vd, td);
                    float sn = len(vp);
                    float nv = sn > 1e-3f ? fabsf(dot(nq, vp)) / sn : 1.0f;
                    float thick = 1.0f / (sn > 0.28f ? sn : 0.28f);
                    rw[q] = powf(nv, pw) * g * 0.5f * thick * RayG[j];
                }
                if (j == 0) continue;
                const V3* pp = ringP[(j - 1) & 1];
                const float* pwt = ringW[(j - 1) & 1];
                float xa = 13.0f + L * RayF[j - 1] / 4096.0f, xb = 13.0f + dist / 4096.0f;
                for (int q = 0; q < S; q++)
                {
                    int q1 = (q + 1) % S;
                    V3 vs[4] = { pp[q], pp[q1], rp[q1], rp[q] };
                    const float ws[4] = { pwt[q], pwt[q1], rw[q1], rw[q] };
                    uint8_t col[4][4];
                    for (int c4 = 0; c4 < 4; c4++)
                    {
                        col[c4][0] = (uint8_t)clampf(cr[0] * ws[c4], 0, 255);
                        col[c4][1] = (uint8_t)clampf(cr[1] * ws[c4], 0, 255);
                        col[c4][2] = (uint8_t)clampf(cr[2] * ws[c4], 0, 255);
                        col[c4][3] = 0;
                    }
                    float ua = (float)q / S, ub = (float)(q + 1) / S;
                    float uv[4][2] = { { xa, lv + ua }, { xa, lv + ub }, { xb, lv + ub }, { xb, lv + ua } };
                    PutQuadC(out, n++, vs, col, uv);
                }
            }
        }
        // そばを通る船や街を照らす光は、カメラに一番近く明るい 1 本にだけ置く
        float u = clampf(dot(cam - tp, td), 0, L);
        float k = br * R / (40.0f + len(cam - (tp + td * u)));
        if (k > litK) { litK = k; lit = i; litU = u; }
    }
    if (lit >= 0)
    {
        const float* it = w->ray + lit * RayStride;
        float e = clampf(it[8], 0, 1);
        if (e > 0.3f) AddLight(w, ld(it) + ld(it + 3) * litU, 120.0f + it[7] * 6.0f, 1.5f * e, 0.5f * e, 0.42f * e, 0.1f, -1, v3(0, 0, 0), 795);
    }

    int pn = w->petalN;
    if (pn <= 0) return n;
    static int order[MaxPetals];
    static float key[MaxPetals];
    for (int i = 0; i < pn; i++)
    {
        V3 d = ld(w->petal + i * PetalStride) - cam;
        key[i] = dot(d, d);
        order[i] = i;
    }
    // 遠い順 (挿し込み: 花びらは前のフレームとほぼ同じ並びなので速い)
    for (int i = 1; i < pn; i++)
    {
        int o = order[i];
        float kv = key[o];
        int j = i - 1;
        while (j >= 0 && key[order[j]] < kv) { order[j + 1] = order[j]; j--; }
        order[j + 1] = o;
    }
    // 色: 象牙色に血の差した花びら・白菊・彼岸花
    static const float PetalCr[3][3] = { { 236, 208, 190 }, { 244, 242, 234 }, { 214, 22, 30 } };
    for (int oi = 0; oi < pn && n + 2 <= a->fxCap; oi++)
    {
        int i = order[oi];
        const float* it = w->petal + i * PetalStride;
        float size = it[7];
        if (size < 0.01f) continue;
        V3 p = ld(it);
        Q4 q = ldq(it + 3);
        float wide = size * it[8], curl = it[9];
        int tint = (int)it[11];
        if (tint < 0 || tint > 2) tint = 0;
        V3 ex = rot(q, v3(1, 0, 0)), en = rot(q, v3(0, 1, 0)), ey = rot(q, v3(0, 0, 1)) * size;
        float cc = cosf(curl) * wide, sc = sinf(curl) * wide;
        V3 wl = ex * -cc + en * sc, wr = ex * cc + en * sc;
        // 枚ごとの色の違い (同じ花びらはいつも同じ色)
        uint32_t h = Hash32((uint32_t)i * 2654435761u);
        float var = 0.82f + 0.18f * (float)(h & 255) / 255.0f;
        // 象牙色の花びらは付け根の側の血の色が枚ごとに違う
        float gk = tint == 0 ? 1.0f - 0.22f * (float)((h >> 8) & 255) / 255.0f : 1.0f;
        uint8_t cs[4] = { (uint8_t)(PetalCr[tint][0] * var), (uint8_t)(PetalCr[tint][1] * var * gk), (uint8_t)(PetalCr[tint][2] * var * gk), (uint8_t)(clampf(it[10], 0, 1) * 255.0f) };
        V3 b0 = p - ey, b1 = p + ey;
        V3 vl[4] = { b0 + wl, b0, b1, b1 + wl };
        V3 vr[4] = { b0, b0 + wr, b1 + wr, b1 };
        static const float uvl[4][2] = { { -17, 14 }, { -16.5f, 14 }, { -16.5f, 15 }, { -17, 15 } };
        static const float uvr[4][2] = { { -16.5f, 14 }, { -16, 14 }, { -16, 15 }, { -16.5f, 15 } };
        PutQuad(out, n++, vl, cs, uvl);
        PutQuad(out, n++, vr, cs, uvr);
    }
    return n;
}

// 光の柱と目の光 (毎フレーム・描く位置から)。柱は本物の筒: 同じ軸の殻 4 層 (焼けた空気・血の色の外の光・象牙色の中の光・白い芯) を、
// 軸のまわりの面で書く。uv.x = 13 + 目からの距離 / 4096 (模様の細かさを柱の長さに関わらず揃える)・uv.y = 軸のまわり (0..1) + 層 × 2。
// 両端の薄れと、消える時の細り・薄れは頂点の色と太さに入れる
int WriteAbyss(World* w, FrameArgs* a, int n, V3 cam, V3 cr, V3 cu)
{
    uint8_t* out = a->fxVerts;
    static const float uvRound[4][2] = { { 0, 0 }, { 1, 0 }, { 1, 1 }, { 0, 1 } };
    static const float uvStreak[4][2] = { { 2, 0 }, { 2, 1 }, { 3, 1 }, { 3, 0 } };
    static const float uvLit[4][2] = { { -14, 0 }, { -13, 0 }, { -13, 1 }, { -14, 1 } };
    for (int k = 0; k < w->shipN; k++)
    {
        const Ship& s = w->ship[k];
        if (!s.alive || s.model != 1) continue;
        n = WriteAbyssMotes(w, a, n, s, cam, cr, cu);
        float tm = (float)fmod(w->time, 3600.0), K = AbyssK(w, s);
        // 消えた柱の通り道に残る煙: 柱の太さの中に生まれ、初めは焼けた空気が薄紅に光り、冷めると光を遮る灰色の煙になって
        // ゆっくり昇りながら崩れて広がる (線香の煙が部屋に残るように、柱の通った線が数秒そのまま空に残る)
        if (s.trailAge > 0 && s.trailL > 1.0f)
        {
            float ta = s.trailAge;
            V3 bp = ld(s.trailP), bd = ld(s.trailD);
            V3 bu = norm(cross(bd, fabsf(bd.y) < 0.9f ? V3{ 0, 1, 0 } : V3{ 1, 0, 0 }), cu);
            V3 bv = cross(bd, bu);
            float in = clampf(ta / 0.5f, 0, 1), left = clampf(1.0f - ta / 6.0f, 0, 1);
            float hot = clampf(1.0f - ta / 1.2f, 0, 1);
            hot *= hot;
            for (int j = 0; j < AbyssTrail && n < a->fxCap; j++)
            {
                uint32_t h = Hash32((uint32_t)j * 2654435761u + 4099u);
                float h1 = (float)(h & 1023) / 1023.0f, h2 = (float)((h >> 10) & 1023) / 1023.0f, h3 = (float)((h >> 20) & 1023) / 1023.0f;
                float dist = ((float)j + h1) / AbyssTrail * s.trailL;
                float ang = h2 * 6.2831853f;
                V3 p = bp + bd * dist + (bu * cosf(ang) + bv * sinf(ang)) * ((8.0f + 16.0f * h3) * K)
                     + v3(sinf(ta * 0.4f + h1 * 9.0f) * 1.8f * ta, (4.0f + 7.0f * h2) * ta, cosf(ta * 0.33f + h3 * 7.0f) * 1.8f * ta);
                float sz = (24.0f + 16.0f * h3 + (9.0f + 6.0f * h1) * ta) * K;
                float nearFade = clampf((len(p - cam) - sz * 0.6f) / sz, 0, 1);
                float I = in * left * left * nearFade * (0.7f + 0.3f * h2);
                if (I < 0.02f) continue;
                // 光を受ける煙 (色 = 煙の色 × 隠す量)。焼けた空気が冷めるまでは濃くしない
                float A = 0.6f * I * (1.0f - 0.6f * hot);
                uint8_t col[4] = { (uint8_t)clampf(150.0f * A, 0, 255), (uint8_t)clampf(140.0f * A, 0, 255),
                                   (uint8_t)clampf(140.0f * A, 0, 255), (uint8_t)clampf(255.0f * A, 0, 255) };
                // 煙の塊は通り道に沿って長く伸びた形 (隣の塊とつながって 1 本の筋に見える)。軸を正面から見る時は丸へ戻す
                V3 along = bd - norm(cam - p, cu) * dot(bd, norm(cam - p, cu));
                float al = len(along);
                V3 r = al > 0.2f ? along * (sz * 1.9f / al) : cr * sz;
                V3 u = al > 0.2f ? norm(cross(bd, cam - p), cu) * sz : cu * sz;
                V3 vs[4] = { p - r - u, p + r - u, p + r + u, p - r + u };
                PutQuad(out, n++, vs, col, uvLit);
            }
        }
        if (s.abyssV < 0.01f) continue;
        float v = s.abyssV;
        float c = clampf(v / 0.3f, 0, 1), e = clampf((v - 0.3f) / 0.7f, 0, 1);
        V3 tp, td;
        if (!AbyssTip(w, s, tp, td)) continue;
        float flick = 1.0f + 0.05f * sinf(tm * 37.0f) + 0.03f * sinf(tm * 23.0f + 1.3f);
        float full = s.abyssPeak, live = full > 0.001f ? clampf(e / full, 0, 1) : 0;
        // 点き際の蛍光灯のような途切れ (溜まるほど点いている間が長い)。溜めの芽と目の光で同じ値を使う
        float stut = 1.0f;
        if (e <= 0 && c < 0.999f)
        {
            uint32_t hh = Hash32((uint32_t)(int)(tm * 24.0f) * 2246822519u + (uint32_t)k);
            stut = (float)(hh & 1023) / 1023.0f < 0.25f + 0.75f * c * c ? 1.0f : 0.18f;
        }
        // 溜めの芽: 柱を吐く前から、遺影の前に柱と同じ筒の殻が短く立ち、途切れながら太く長く育つ
        // (溜まった光が抑えきれずに漏れ出す。板でなく殻なので、どの向きから見ても前へ突き出た立体に見える)。
        // 吐き終えた後の閉じる間 (伸びの山が残っている) は出さない
        bool bud = e <= 0.001f && c > 0.04f && full <= 0.001f;
        if (((e > 0.001f && full > 0.001f) || bud) && n + 4 <= a->fxCap)
        {
            float reach = AbyssReach(w, s);
            if (bud) full = 0.6f; // 芽の明るさと先のにじみの基準 (芽の間は伸びの山が無い。この先 full は描く強さにだけ使う)
            bool hitting = !bud && s.abyssLen < full * reach - 1.0f;
            float L = bud ? (26.0f + 150.0f * c * c) * K : (hitting ? s.abyssLen : full * reach);
            // 消える時は長さを保ったまま細く薄れる (光が途切れるのではなく、出どころが絞られて痩せていく)
            float thin = bud ? 0.3f + 0.45f * c : powf(live, 0.6f);
            float dim = bud ? (0.25f + 0.6f * c * c) * (0.5f + 0.5f * stut) : live;
            // 殻の明るさは、見る線が光の量を横切る長さ (面が目へ向くほど長い) で決める。輪郭へ向かって薄れるので筒の角は見えず、
            // どこから見ても同じ太さの立体で、建物と交わる所は筒の切り口になる。
            // 太さは区切りごとに揺らす: 目から先へ押し出される光の塊が太く膨らんで流れ、縁は沸き立つ
            V3 u0 = norm(cross(td, fabsf(td.y) < 0.9f ? V3{ 0, 1, 0 } : V3{ 1, 0, 0 }), cu);
            V3 v0 = cross(td, u0);
            float kk = flick * K * thin;
            n = WriteBeamShells(out, n, a->fxCap, tp, td, L, kk, (0.6f + 0.4f * full) * dim, hitting, tm, cam, cu, k != a->local);
            // 柱の縁を先へ引かれていく煤の筋: 焼けた空気の煤が流れに巻き込まれて、白い柱のまわりを黒い筋になって走る (光を遮る)
            if (!bud)
            {
                float span = full * reach + 300.0f;
                for (int j = 0; j < AbyssSoot && n < a->fxCap; j++)
                {
                    uint32_t h = Hash32((uint32_t)j * 2654435761u + 0x51edu);
                    float h1 = (float)(h & 1023) / 1023.0f, h2 = (float)((h >> 10) & 1023) / 1023.0f, h3 = (float)((h >> 20) & 1023) / 1023.0f;
                    float ph = (tm * (700.0f + 700.0f * h1) + h2 * 4000.0f) / span;
                    ph -= floorf(ph);
                    float head = ph * span - 150.0f;
                    float d0 = clampf(head - (140.0f + 200.0f * h3) * K * 0.5f, 0, L), d1 = clampf(head, 0, L);
                    if (d1 - d0 < 4.0f) continue;
                    float ang = h3 * 6.2831853f + 0.35f * sinf(tm * 0.9f + (float)j);
                    float rad = (BeamR0[1] + (BeamR1[1] - BeamR0[1]) * clampf(head / 1500.0f, 0, 1.3f)) * kk * (0.5f + 0.5f * h2);
                    V3 off = (u0 * cosf(ang) + v0 * sinf(ang)) * rad;
                    V3 pH = tp + td * d1 + off, pT = tp + td * d0 + off;
                    V3 side = norm(cross(td, cam - pH), cr) * ((7.0f + 10.0f * h1) * K * thin);
                    float A = 0.45f * dim * (0.6f + 0.4f * h2);
                    uint8_t col[4] = { (uint8_t)(10.0f * A), (uint8_t)(6.0f * A), (uint8_t)(6.0f * A), (uint8_t)(255.0f * A) };
                    V3 vs[4] = { pT - side, pT + side, pH + side, pH - side };
                    PutQuad(out, n++, vs, col, uvStreak);
                }
            }
            // 軸に沿って覗き込む時の柱: 軸に直交する輪切りの光 (軸の向きから見るほど濃い)。受ける側からは光の束が迫って見える
            V3 toCam = norm(cam - (tp + td * (L * 0.5f)), cu);
            float head = fabsf(dot(td, toCam));
            head = ss01(0.75f, 0.98f, head);
            if (head > 0.02f)
            {
                float Ls = L < 900.0f ? L : 900.0f; // 輪切りは目の近くに並べる (長い柱の先まで広げると薄くなる)
                for (int j = 0; j < 5 && n < a->fxCap; j++)
                {
                    float f = (j + 0.5f) / 5.0f;
                    V3 at = tp + td * (Ls * f * 0.85f);
                    float rs = (30.0f + 45.0f * f) * kk;
                    float gk = head * (0.95f - 0.35f * f) * (0.6f + 0.4f * full) * dim;
                    uint8_t gc[4] = { (uint8_t)clampf(255 * gk, 0, 255), (uint8_t)clampf(205 * gk, 0, 255), (uint8_t)clampf(190 * gk, 0, 255), 0 };
                    V3 r = u0 * rs, u = v0 * rs;
                    V3 vs[4] = { at - r - u, at + r - u, at + r + u, at - r + u };
                    PutQuad(out, n++, vs, gc, uvRound);
                }
            }
            // 柱の先のにじみ。物に当たっている時は当たり所が白く焼けて目を焼く (広い熱のにじみ + 白い芯)
            if (n + 2 <= a->fxCap)
            {
                float ek = full * dim;
                float rs = (hitting ? 95.0f : 70.0f) * ek * K * flick;
                V3 at = tp + td * (L - (hitting ? 8.0f : 30.0f) * K);
                float gk = hitting ? 0.85f : 0.47f;
                uint8_t gc[4] = { (uint8_t)clampf(255 * gk * ek, 0, 255), (uint8_t)clampf(150 * gk * ek, 0, 255), (uint8_t)clampf(130 * gk * ek, 0, 255), 0 };
                V3 r = cr * rs, u = cu * rs;
                V3 vs[4] = { at - r - u, at + r - u, at + r + u, at - r + u };
                PutQuad(out, n++, vs, gc, uvRound);
                if (hitting)
                {
                    float cs = 30.0f * ek * K * flick;
                    uint8_t wc[4] = { (uint8_t)(255 * ek), (uint8_t)(250 * ek), (uint8_t)(244 * ek), 0 };
                    r = cr * cs; u = cu * cs;
                    V3 vc[4] = { at - r - u, at + r - u, at + r + u, at - r + u };
                    PutQuad(out, n++, vc, wc, uvRound);
                }
            }
        }
        if (n + 2 <= a->fxCap)
        {
            // 目の光: 溜めの間は点き際の蛍光灯のように途切れながら強まり、柱が出ている間は白く大きい。
            // 吐き終えた後も、消え際に同じように途切れる
            float I = (0.55f * c + 0.45f * e) * flick * stut;
            V3 at = tp - td * (3.0f * K);
            float hs = (24.0f + 40.0f * c + 55.0f * e) * K;
            uint8_t halo[4] = { (uint8_t)clampf(170 * I, 0, 255), (uint8_t)clampf(72 * I, 0, 255), (uint8_t)clampf(70 * I, 0, 255), 0 };
            V3 r = cr * hs, u = cu * hs;
            V3 vs[4] = { at - r - u, at + r - u, at + r + u, at - r + u };
            PutQuad(out, n++, vs, halo, uvRound);
            float cs = (7.0f + 8.0f * c + 16.0f * e) * K;
            uint8_t core[4] = { (uint8_t)clampf(255 * I, 0, 255), (uint8_t)clampf(244 * I, 0, 255), (uint8_t)clampf(236 * I, 0, 255), 0 };
            r = cr * cs; u = cu * cs;
            V3 vc[4] = { at - r - u, at + r - u, at + r + u, at - r + u };
            PutQuad(out, n++, vc, core, uvRound);
        }
    }
    return n;
}

// ---- 化物が電気を吸う時の放電と変電設備の閃光 ----
// 本当の放電と同じに、通り道 (太い曲がり) は 1 回の放電の間は変わらず、細かい折れだけが毎コマ揺らぐ。
// 明るさは 2〜3 回の打ち返し (一瞬強く光ってすぐ減る) を重ねる。色は空気中の放電の青白さ (化物の光の赤紫と分ける)。
// 閃光は前線で過負荷になった変電設備が弾ける青緑の光で、霞の中に広がって数回またたく

static float SagU(uint32_t h) { return (float)(h & 0xffffu) * (1.0f / 65536.0f); }

// (x, z) の升で一番高い箱の屋上の真ん中 (無ければ false)
static bool SagRoof(const CityCol* c, float x, float z, V3& top)
{
    if (!c) return false;
    int i = (int)floorf((x - c->org[0]) / c->cell), j = (int)floorf((z - c->org[1]) / c->cell);
    if (i < 0 || j < 0 || i >= c->nx || j >= c->nz) return false;
    int cell = j * c->nx + i;
    float best = -1e30f;
    for (int k = c->start[cell]; k < c->start[cell + 1]; k++)
    {
        const CityBox& b = c->box[c->item[k]];
        if (b.mx[1] <= best) continue;
        float lx = (b.mn[0] + b.mx[0]) * 0.5f, lz = (b.mn[2] + b.mx[2]) * 0.5f;
        best = b.mx[1];
        top = v3(b.pv[0] + b.rc * lx - b.rs * lz, b.mx[1], b.pv[1] + b.rs * lx + b.rc * lz);
    }
    return best > -1e29f;
}

static bool SagMonster(World* w, V3& eye, float& K)
{
    for (int k = 0; k < w->shipN; k++)
    {
        const Ship& s = w->ship[k];
        if (!s.alive || s.model != 1) continue;
        V3 td;
        if (!AbyssTip(w, s, eye, td)) eye = ld(s.drawP);
        K = AbyssK(w, s);
        return true;
    }
    return false;
}

static int SagSlot(World* w)
{
    int best = 0;
    float worst = -1.0f;
    for (int i = 0; i < MaxSagArcs; i++)
    {
        const SagArc& a = w->sagArc[i];
        float left = a.life > 0 && a.age < a.life ? a.age / a.life : 2.0f;
        if (left > worst) { worst = left; best = i; }
    }
    return best;
}

// 打ち返しを重ねた放電の明るさ (t = 放電からの秒)
static float SagStroke(const SagArc& a, float t)
{
    if (a.kind == 1) return clampf(1.0f - t / a.life, 0, 1);
    float I = 0;
    for (int k = 0; k < 3; k++)
    {
        float tk = k == 0 ? 0.0f : (k == 1 ? 0.06f + 0.05f * SagU(a.seed >> 3) : 0.15f + 0.08f * SagU(a.seed >> 7));
        if (t >= tk) I += expf(-(t - tk) / 0.04f) * (k == 0 ? 1.0f : 0.8f);
    }
    // 通り道に残る淡い光 (打ち返しの間も消え切らない)
    I += 0.22f * clampf(1.0f - t / a.life, 0, 1);
    return fminf(I, 1.4f);
}

static void SagSparks(World* w, V3 p)
{
    static const uint8_t sp0[4] = { 200, 225, 255, 0 }, sp1[4] = { 255, 150, 60, 0 };
    int n = 2 + (int)(4.0f * w->fxScale);
    for (int i = 0; i < n; i++)
    {
        V3 d = norm(rdir(w) + v3(0, 0.6f, 0), v3(0, 1, 0));
        Particle* q = Emit(w, 1, p, d * rr(w, 18.0f, 55.0f), rr(w, 0.5f, 1.1f), rr(w, 1.2f, 2.6f), 0.6f, 0.2f, sp0, sp1);
        if (q) q->g = Gravity;
    }
}

// 毎フレーム (刻みの後): 前線の強さから放電と閃光を生み、光を置く
void StepSag(World* w, float dt)
{
    const float* g = w->sag;
    V3 eye; float K = 1.0f;
    bool on = SagMonster(w, eye, K) && w->city;
    float tm = (float)w->time;
    // 生まれる数 (毎秒): 前線の屋上からの放電・溜めの間の屋上からの放電と冠のまわりの放電・前線の閃光
    float arcRate = on ? 12.0f * g[3] + 18.0f * g[4] : 0.0f;
    float crownRate = on ? 28.0f * g[4] : 0.0f;
    float flashRate = on && g[5] < 7600.0f ? 5.0f * g[6] : 0.0f;
    w->sagArcAcc += arcRate * dt;
    for (int guard = 0; w->sagArcAcc >= 1.0f && guard < 4; guard++)
    {
        w->sagArcAcc -= 1.0f;
        // 溜めの間は巣のまわり、柱の前線では前線のすぐ内側の屋上から
        bool charge = g[4] > 0.05f && (g[3] <= 0.0f || rnd(w) < 0.6f);
        float rho = charge ? rr(w, 250.0f, 1100.0f) : fmaxf(g[2] - rr(w, 0.0f, 350.0f), 250.0f);
        V3 top;
        bool got = false;
        for (int tries = 0; tries < 3 && !got; tries++)
        {
            float th = rr(w, 0.0f, 6.2831853f);
            got = SagRoof(w->city, g[0] + cosf(th) * rho, g[1] + sinf(th) * rho, top);
        }
        if (!got) continue;
        SagArc& a = w->sagArc[SagSlot(w)];
        a.age = 0; a.life = charge ? rr(w, 0.25f, 0.4f) : rr(w, 0.35f, 0.6f);
        st(a.a, top); a.kind = 0;
        a.seed = (uint32_t)(rnd(w) * 4294967040.0f) | 1u;
        SagSparks(w, top);
    }
    w->sagCrownAcc += crownRate * dt;
    for (int guard = 0; w->sagCrownAcc >= 1.0f && guard < 4; guard++)
    {
        w->sagCrownAcc -= 1.0f;
        // 冠のまわりの放電: 目のまわりの空気から目へ短く走る
        SagArc& a = w->sagArc[SagSlot(w)];
        a.age = 0; a.life = rr(w, 0.1f, 0.2f); a.kind = 1;
        V3 off = rdir(w) * (rr(w, 70.0f, 170.0f) * K);
        st(a.a, off);
        a.seed = (uint32_t)(rnd(w) * 4294967040.0f) | 1u;
    }
    w->sagFlashAcc += flashRate * dt;
    for (int guard = 0; w->sagFlashAcc >= 1.0f && guard < 3; guard++)
    {
        w->sagFlashAcc -= 1.0f;
        int k = 0;
        float worst = -1.0f;
        for (int i = 0; i < MaxSagFlashes; i++)
        {
            const SagFlash& f = w->sagFlash[i];
            float left = f.life > 0 && f.age < f.life ? f.age / f.life : 2.0f;
            if (left > worst) { worst = left; k = i; }
        }
        float th = rr(w, 0.0f, 6.2831853f), rho = fmaxf(g[5] - rr(w, 0.0f, 350.0f), 300.0f);
        SagFlash& f = w->sagFlash[k];
        f.age = 0; f.life = rr(w, 0.7f, 1.2f);
        st(f.p, v3(g[0] + cosf(th) * rho, w->prm[PGroundY] + rr(w, 6.0f, 30.0f), g[1] + sinf(th) * rho));
        f.seed = (uint32_t)(rnd(w) * 4294967040.0f) | 1u;
    }
    if (!on) { w->sagArcAcc = w->sagCrownAcc = w->sagFlashAcc = 0; }
    // 年を取らせ、一番明るい放電と閃光に光を置く (光の枠は 8 しかないので 1 つずつ)
    float bestA = 0.0f, bestF = 0.0f;
    V3 pa = v3(0, 0, 0), pf = v3(0, 0, 0);
    for (int i = 0; i < MaxSagArcs; i++)
    {
        SagArc& a = w->sagArc[i];
        if (a.life <= 0 || a.age >= a.life) continue;
        a.age += dt;
        float I = a.kind == 0 ? SagStroke(a, a.age) : 0.0f;
        if (I > bestA) { bestA = I; pa = ld(a.a); }
    }
    for (int i = 0; i < MaxSagFlashes; i++)
    {
        SagFlash& f = w->sagFlash[i];
        if (f.life <= 0 || f.age >= f.life) continue;
        f.age += dt;
        float u = f.age / f.life;
        float I = (1.0f - u) * (Hash32(f.seed ^ (uint32_t)(int)(tm * 24.0f)) & 0xff) * (1.0f / 255.0f);
        if (I > bestF) { bestF = I; pf = ld(f.p); }
    }
    if (bestA > 0.05f) AddLight(w, pa + v3(0, 20, 0), 380.0f, 0.55f * 2.6f * bestA, 0.65f * 2.6f * bestA, 1.0f * 2.6f * bestA, 0.1f, -1, v3(0, 0, 0), 800);
    if (bestF > 0.05f) AddLight(w, pf + v3(0, 40, 0), 650.0f, 0.35f * 3.2f * bestF, 0.95f * 3.2f * bestF, 1.0f * 3.2f * bestF, 0.1f, -1, v3(0, 0, 0), 801);
}

// 放電の線の 1 区切り (カメラへ向けた細長い板)。uv.x = 7 + 道に沿った位置 (0..1)・uv.y = 横 (0..1)。hw = 板の半分の幅
static int SagSeg(uint8_t* out, int n, int cap, V3 p0, V3 p1, float hw, V3 cam, const uint8_t* col, float a0, float a1)
{
    if (n >= cap) return n;
    V3 d = p1 - p0, mid = (p0 + p1) * 0.5f;
    V3 side = norm(cross(d, cam - mid), v3(0, 1, 0)) * hw;
    // 継ぎ目に隙間が出ないよう、区切りを幅の分だけ前後へ伸ばす
    V3 ext = norm(d, v3(0, 1, 0)) * (hw * 0.25f);
    V3 vs[4] = { p0 - ext - side, p0 - ext + side, p1 + ext + side, p1 + ext - side };
    float uv[4][2] = { { 7.0f + a0, 0 }, { 7.0f + a0, 1 }, { 7.0f + a1, 1 }, { 7.0f + a1, 0 } };
    PutQuad(out, n, vs, col, uv);
    return n + 1;
}

const int SagPts = 17; // 放電の通り道の点 (中点を 4 回ずらす)

// 放電の通り道: 太い曲がり (seed) は放電の間変わらず、細かい折れ (flut) は毎コマ揺らぐ
static void SagPath(V3 A, V3 B, uint32_t seed, uint32_t flut, float amp, V3* P)
{
    P[0] = A; P[SagPts - 1] = B;
    V3 D = B - A;
    float L = len(D);
    V3 dn = D * (1.0f / fmaxf(L, 1e-3f));
    V3 e1 = norm(cross(dn, v3(0, 1, 0)), v3(1, 0, 0)), e2 = cross(dn, e1);
    for (int step = SagPts - 1; step >= 2; step >>= 1)
    {
        uint32_t base = step >= 8 ? seed : (seed ^ flut);
        float k = amp * L * powf((float)step / (SagPts - 1), 0.85f) * 0.5f;
        for (int i = step / 2; i < SagPts; i += step)
        {
            uint32_t h = Hash32(base ^ (uint32_t)(i * 2654435761u) ^ (uint32_t)step * 97u);
            float u = SagU(h) * 2.0f - 1.0f, v = SagU(h >> 16) * 2.0f - 1.0f;
            P[i] = (P[i - step / 2] + P[i + step / 2]) * 0.5f + e1 * (u * k) + e2 * (v * k);
        }
    }
}

int WriteSag(World* w, FrameArgs* a, int n, V3 cam, V3 cr, V3 cu)
{
    uint8_t* out = a->fxVerts;
    int cap = a->fxCap;
    static const float uvRound[4][2] = { { 0, 0 }, { 1, 0 }, { 1, 1 }, { 0, 1 } };
    V3 eye; float K = 1.0f;
    bool mon = SagMonster(w, eye, K);
    float tm = (float)w->time;
    uint32_t flut = (uint32_t)(int)(tm * 30.0f);
    for (int i = 0; i < MaxSagArcs && mon; i++)
    {
        const SagArc& s = w->sagArc[i];
        if (s.life <= 0 || s.age >= s.life) continue;
        float I = SagStroke(s, s.age) * (0.85f + 0.3f * SagU(Hash32(s.seed ^ flut)));
        if (I < 0.03f) continue;
        bool crown = s.kind == 1;
        V3 A = crown ? eye + ld(s.a) : ld(s.a);
        // 屋上の放電は目の少し手前で終える (目の光の中へ吸い込まれる)
        V3 B = eye + norm(A - eye, v3(0, 1, 0)) * ((crown ? 6.0f : 30.0f) * K);
        V3 P[SagPts];
        SagPath(A, B, s.seed, flut * 7919u + (uint32_t)i, crown ? 0.28f : 0.14f, P);
        float dist = len((A + B) * 0.5f - cam);
        float hw = crown ? fmaxf(2.5f * K, dist * 0.005f) : fmaxf(6.0f, dist * 0.0065f);
        uint8_t col[4] = { (uint8_t)clampf(150 * I, 0, 255), (uint8_t)clampf(170 * I, 0, 255), (uint8_t)clampf(255 * I, 0, 255), 0 };
        for (int k = 0; k + 1 < SagPts; k++)
        {
            float d0 = len(P[k] - cam), d1 = len(P[k + 1] - cam);
            float hk = crown ? hw : fmaxf(6.0f, (d0 + d1) * 0.5f * 0.0065f);
            n = SagSeg(out, n, cap, P[k], P[k + 1], hk, cam, col, (float)k / (SagPts - 1), (float)(k + 1) / (SagPts - 1));
        }
        if (crown) continue;
        // 枝: 通り道の途中から先へ向かって細く短く分かれ、先ほど暗い
        for (int b = 0; b < 3; b++)
        {
            uint32_t h = Hash32(s.seed ^ (uint32_t)(b * 40503u + 11u));
            int at = 2 + (int)(SagU(h) * 11.0f);
            V3 dir = norm(P[at + 1] - P[at], v3(0, 1, 0));
            uint32_t h2 = Hash32(h ^ 0x51ed27u);
            V3 r = norm(v3(SagU(h2) - 0.5f, SagU(h2 >> 8) - 0.5f, SagU(h2 >> 16) - 0.5f), v3(1, 0, 0));
            V3 bdir = norm(dir + r * 1.1f, dir);
            float bl = len(B - A) * (0.05f + 0.07f * SagU(h >> 16));
            V3 Q[SagPts];
            SagPath(P[at], P[at] + bdir * bl, h, flut * 31u + (uint32_t)b, 0.22f, Q);
            float bI = I * (0.45f + 0.25f * SagU(h >> 24));
            for (int k = 0; k + 1 < SagPts; k += 4)
            {
                float fade = 1.0f - (float)k / (SagPts - 1);
                uint8_t bc[4] = { (uint8_t)clampf(150 * bI * fade, 0, 255), (uint8_t)clampf(170 * bI * fade, 0, 255), (uint8_t)clampf(255 * bI * fade, 0, 255), 0 };
                float bh = fmaxf(3.0f, len(Q[k] - cam) * 0.003f);
                n = SagSeg(out, n, cap, Q[k], Q[k + 4], bh, cam, bc, 0.25f, 0.75f);
            }
        }
    }
    // 変電設備の閃光: 地面の白い芯と、霞に広がる青緑の光
    for (int i = 0; i < MaxSagFlashes && n + 2 <= cap; i++)
    {
        const SagFlash& f = w->sagFlash[i];
        if (f.life <= 0 || f.age >= f.life) continue;
        float u = f.age / f.life;
        uint32_t h = Hash32(f.seed ^ (uint32_t)(int)(tm * 24.0f));
        // 弾けた瞬間が一番強く、残りは過負荷で不規則にまたたく
        float I = (u < 0.06f ? 1.0f : (0.25f + 0.75f * SagU(h)) * (1.0f - u)) * (SagU(h >> 16) < 0.18f ? 0.15f : 1.0f);
        V3 p = ld(f.p);
        float hs = (230.0f + 160.0f * SagU(f.seed)) * (0.8f + 0.4f * I);
        uint8_t haze[4] = { (uint8_t)clampf(45 * I, 0, 255), (uint8_t)clampf(140 * I, 0, 255), (uint8_t)clampf(165 * I, 0, 255), 0 };
        V3 r = cr * hs, uu = cu * hs, c = p + v3(0, hs * 0.35f, 0);
        V3 vs[4] = { c - r - uu, c + r - uu, c + r + uu, c - r + uu };
        PutQuad(out, n++, vs, haze, uvRound);
        float cs = fmaxf(10.0f, len(p - cam) * 0.006f);
        uint8_t core[4] = { (uint8_t)clampf(190 * I, 0, 255), (uint8_t)clampf(255 * I, 0, 255), (uint8_t)clampf(255 * I, 0, 255), 0 };
        r = cr * cs; uu = cu * cs;
        V3 vc[4] = { p - r - uu, p + r - uu, p + r + uu, p - r + uu };
        PutQuad(out, n++, vc, core, uvRound);
    }
    return n;
}

// 回避の最中に敵の弾がすぐ横を抜けた: 弾の向きに流れる白い筋と、抜けた所の短い閃き
void FxGraze(World* w, V3 p, V3 boltV, V3 shipV)
{
    static const uint8_t flash0[4] = { 255, 255, 255, 0 }, flash1[4] = { 140, 255, 220, 0 };
    static const uint8_t streak0[4] = { 230, 255, 250, 0 }, streak1[4] = { 90, 220, 200, 0 };
    Emit(w, 0, p, shipV, 0.18f, 10.0f, 3.0f, 0, flash0, flash1);
    V3 d = norm(boltV);
    for (int i = 0; i < 16; i++)
        Emit(w, 1, p + rdir(w) * 2.0f, shipV + norm(d + rdir(w) * 0.4f) * rr(w, 60, 130), rr(w, 0.2f, 0.4f), 0.8f, 0.2f, 2.5f, streak0, streak1);
}

// 弾の色 (光の筋・砲口の閃光・照らす光で揃える)。0..1
// 敵の弾は宇宙では赤紫・赤い夜の街では赤に埋もれるので琥珀色の白熱 (PEnemyWarm)
static void BoltColor(const World* w, int team, bool big, float* c)
{
    if (big) { c[0] = 0.88f; c[1] = 1.0f; c[2] = 0.96f; }
    else if (team == 0) { c[0] = 0.47f; c[1] = 1.0f; c[2] = 0.78f; }
    else if (w->prm[PEnemyWarm] > 0.5f) { c[0] = 1.0f; c[1] = 0.8f; c[2] = 0.4f; }
    else { c[0] = 1.0f; c[1] = 0.27f; c[2] = 0.47f; }
}

// 砲口から出て残る物 (撃った瞬間に 1 回): 砲口の先で膨らんで冷める薄いガス・前へ散る短い火花。
// どれも船の速さを持って出る (砲口の前に留まって見え、置き去りにならない)。閃光そのものは毎フレーム砲口の位置から書く (WriteMuzzle)
void FxMuzzle(World* w, int team, V3 mp, V3 dir, V3 shipV, bool big)
{
    float c[3]; BoltColor(w, team, big, c);
    float S = big ? 2.2f : 1.0f;
    uint8_t gas0[4] = { (uint8_t)(c[0] * 70), (uint8_t)(c[1] * 70), (uint8_t)(c[2] * 70), 36 }, gas1[4] = { 10, 12, 14, 0 };
    uint8_t sp0[4] = { (uint8_t)(150 + c[0] * 105), (uint8_t)(150 + c[1] * 105), (uint8_t)(150 + c[2] * 105), 0 };
    uint8_t sp1[4] = { (uint8_t)(c[0] * 120), (uint8_t)(c[1] * 120), (uint8_t)(c[2] * 120), 0 };
    int gasN = big ? 5 : 2, spN = big ? 10 : 3;
    for (int i = 0; i < gasN; i++)
        Emit(w, 4, mp + dir * rr(w, 0.6f, 1.6f) * S, shipV + dir * rr(w, 5, 14) * S + rdir(w) * 2.0f, rr(w, 0.25f, 0.4f) * (big ? 1.6f : 1.0f),
             0.5f * S, rr(w, 2.0f, 3.0f) * S, 3.0f, gas0, gas1);
    for (int i = 0; i < spN; i++)
        Emit(w, 1, mp + dir * 0.5f, shipV + norm(dir + rdir(w) * 0.55f) * rr(w, 35, 80) * (big ? 1.4f : 1.0f), rr(w, 0.08f, 0.18f), 0.35f * S, 0.1f, 4.0f, sp0, sp1);
}

// ---- 街の当たり (CityCol の箱の表) ----
// 升の番号の範囲 (x0..x1, z0..z1 を覆う升)。表の外には箱が無い
inline bool CityCells(const CityCol* c, float x0, float z0, float x1, float z1, int& i0, int& j0, int& i1, int& j1)
{
    i0 = (int)floorf((x0 - c->org[0]) / c->cell); i1 = (int)floorf((x1 - c->org[0]) / c->cell);
    j0 = (int)floorf((z0 - c->org[1]) / c->cell); j1 = (int)floorf((z1 - c->org[1]) / c->cell);
    if (i1 < 0 || j1 < 0 || i0 >= c->nx || j0 >= c->nz) return false;
    if (i0 < 0) i0 = 0;
    if (j0 < 0) j0 = 0;
    if (i1 >= c->nx) i1 = c->nx - 1;
    if (j1 >= c->nz) j1 = c->nz - 1;
    return true;
}

// 線分 a→b (太さ r) が最初に当たる箱。返り値 = 0..1 の位置 (当たらなければ -1)・n = 当たった面の向き
float CitySeg(const CityCol* c, V3 a, V3 b, float r, int* hitBox, V3* nOut)
{
    if (!c || fminf(a.y, b.y) - r > c->top) return -1;
    int i0, j0, i1, j1;
    if (!CityCells(c, fminf(a.x, b.x) - r, fminf(a.z, b.z) - r, fmaxf(a.x, b.x) + r, fmaxf(a.z, b.z) + r, i0, j0, i1, j1)) return -1;
    float best = 2.0f; int bestBox = -1, bestAx = 1; float bestSg = 1;
    for (int j = j0; j <= j1; j++)
        for (int i = i0; i <= i1; i++)
        {
            int cell = j * c->nx + i;
            for (int k = c->start[cell]; k < c->start[cell + 1]; k++)
            {
                const CityBox& bx = c->box[c->item[k]];
                float pa[3], pb[3];
                CityToBox(bx, a.x, a.z, pa[0], pa[2]); CityToBox(bx, b.x, b.z, pb[0], pb[2]);
                pa[1] = a.y; pb[1] = b.y;
                float d[3] = { pb[0] - pa[0], pb[1] - pa[1], pb[2] - pa[2] };
                float te = -1e30f, tx = 1e30f; int ax = 1; float sg = 1;
                bool miss = false;
                for (int q = 0; q < 3 && !miss; q++)
                {
                    float lo = bx.mn[q] - r, hi = bx.mx[q] + r;
                    if (fabsf(d[q]) < 1e-8f)
                    {
                        if (pa[q] < lo || pa[q] > hi) miss = true;
                        continue;
                    }
                    float inv = 1.0f / d[q];
                    float t0 = (lo - pa[q]) * inv, t1 = (hi - pa[q]) * inv;
                    float s0 = -1;
                    if (t0 > t1) { float tt = t0; t0 = t1; t1 = tt; s0 = 1; }
                    if (t0 > te) { te = t0; ax = q; sg = s0; }
                    if (t1 < tx) tx = t1;
                    if (te > tx) miss = true;
                }
                if (miss || tx < 0 || te > 1) continue;
                float t = te < 0 ? 0 : te;
                if (t < best) { best = t; bestBox = c->item[k]; bestAx = ax; bestSg = sg; }
            }
        }
    if (bestBox < 0) return -1;
    if (hitBox) *hitBox = bestBox;
    if (nOut)
    {
        float n[3] = { 0, 0, 0 }; n[bestAx] = bestSg;
        const CityBox& bx = c->box[bestBox];
        *nOut = v3(bx.rc * n[0] - bx.rs * n[2], n[1], bx.rs * n[0] + bx.rc * n[2]);
    }
    return best;
}

// 球 (中心 p・半径 r) と一番深く重なる候補の箱。返り値 = 重なりの深さ (0 = 重ならない)・n = 押し出す向き
float CitySphere(const CityCol* c, V3 p0, float r, const int* cand, int candN, V3* nOut, int* hitBox)
{
    float best = 0;
    for (int k = 0; k < candN; k++)
    {
        const CityBox& bx = c->box[cand[k]];
        float lx, lz; CityToBox(bx, p0.x, p0.z, lx, lz);
        V3 p = v3(lx, p0.y, lz);
        V3 q = v3(clampf(p.x, bx.mn[0], bx.mx[0]), clampf(p.y, bx.mn[1], bx.mx[1]), clampf(p.z, bx.mn[2], bx.mx[2]));
        V3 d = p - q;
        float d2 = dot(d, d);
        if (d2 >= r * r) continue;
        float depth; V3 n;
        if (d2 > 1e-8f) { float dl = sqrtf(d2); n = d * (1.0f / dl); depth = r - dl; }
        else
        {
            // 中心が箱の中: 一番近い面から出す
            float pen[6] = { p.x - bx.mn[0], bx.mx[0] - p.x, p.y - bx.mn[1], bx.mx[1] - p.y, p.z - bx.mn[2], bx.mx[2] - p.z };
            int m = 0;
            for (int f = 1; f < 6; f++) if (pen[f] < pen[m]) m = f;
            float nn[3] = { 0, 0, 0 }; nn[m >> 1] = (m & 1) ? 1.0f : -1.0f;
            n = v3(nn[0], nn[1], nn[2]); depth = pen[m] + r;
        }
        // 押し出す向きを箱の向きから世界へ戻す
        if (depth > best) { best = depth; *nOut = v3(bx.rc * n.x - bx.rs * n.z, n.y, bx.rs * n.x + bx.rc * n.z); *hitBox = cand[k]; }
    }
    return best;
}

float SegSphere(V3 a, V3 b, V3 c, float r);

// スケルドに対する形の大きさの比 (化物の傷や破片を体に見合う大きさにする)
static float SizeK(const World* w, const Ship& s)
{
    float b0 = w->model[0].bound, b = w->model[s.model].bound;
    return (s.model > 0 && b0 > 1.0f && b > b0) ? b / b0 : 1.0f;
}

// 撃たれた跡を船の中の位置で覚える (近い跡があれば広げて熱を戻す・枠が埋まっていれば古い物から置き換える)
void AddScar(World* w, Ship& s, V3 hit, float r)
{
    Q4 q = ldq(s.q), inv = { -q.x, -q.y, -q.z, q.w };
    V3 lp = rot(inv, hit - ld(s.p));
    for (int i = 0; i < s.scarN; i++)
    {
        if (len(lp - ld(s.scarP[i])) < s.scarR[i] * 0.7f)
        {
            s.scarR[i] = fminf(s.scarR[i] + r * 0.3f, fmaxf(r, 9.0f));
            s.scarHeat[i] = 1.0f;
            return;
        }
    }
    int k = s.scarN < MaxScars ? s.scarN++ : ((s.scarNext++ & 0x7fffffff) % MaxScars);
    st(s.scarP[k], lp);
    s.scarR[k] = r; s.scarHeat[k] = 1.0f;
}

// 壁のひびと一緒に飛ぶ物: 割れた窓のガラスの破片・剥がれたコンクリートの塊 (重力で落ちて路面で跳ねる)・砕けた粉。
// 数は見た目の細かさ (w->fxScale・端末ごと) で減らす (当たりや同期には関わらない)
static void FxCrackDebris(World* w, V3 p, V3 n, float k)
{
    static const uint8_t glass0[4] = { 205, 215, 245, 0 }, glass1[4] = { 110, 60, 80, 0 };
    static const uint8_t slab0[4] = { 70, 64, 62, 245 }, slab1[4] = { 38, 34, 34, 225 };
    static const uint8_t dust0[4] = { 72, 62, 60, 170 }, dust1[4] = { 20, 16, 17, 0 };
    float fx = w->fxScale;
    bool nearCam = dot(p - ld(w->camP), p - ld(w->camP)) < 900.0f * 900.0f;
    int glass = nearCam ? (int)((10.0f + 26.0f * k) * fx) : 0;
    for (int i = 0; i < glass; i++)
    {
        // 窓の高さに散らばって割れ、外へ少し押し出されてから落ちる (細い破片は空気で回りながら遅れる)
        V3 at = p + rdir(w) * rr(w, 2.0f, 6.0f + 10.0f * k);
        V3 v = n * rr(w, 2, 10 + 18 * k) + v3(rr(w, -4, 4), rr(w, -2, 6), rr(w, -4, 4));
        Particle* q = Emit(w, 1, at, v, rr(w, 2.5f, 4.5f), rr(w, 0.35f, 0.7f), 0.25f, 0.35f, glass0, glass1, rr(w, 0.0f, 0.25f));
        q->g = Gravity;
    }
    int slabs = (int)((3.0f + 8.0f * k) * fx + 0.5f);
    for (int i = 0; i < slabs; i++)
    {
        V3 d = norm(n + rdir(w) * 0.7f, n);
        float sz = rr(w, 0.8f, 2.2f + 2.5f * k);
        Particle* q = Emit(w, 2, p + d * rr(w, 0.5f, 3.0f), d * rr(w, 6, 16 + 22 * k), rr(w, 4.0f, 6.0f), sz, sz * 0.9f, 0.05f, slab0, slab1);
        q->g = Gravity;
    }
    for (int i = 0; i < (int)(3.0f * fx + 1.0f); i++)
        Emit(w, 7, p + n * rr(w, 1, 4) + rdir(w) * 3.0f, n * rr(w, 3, 9) + v3(rr(w, -3, 3), rr(w, -1, 3), rr(w, -3, 3)), rr(w, 3.0f, 5.0f),
             rr(w, 6, 10), rr(w, 22, 34) * (0.6f + 0.6f * k), 0.5f, dust0, dust1);
}

// 壁のひび: 広がる半径は衝突の運動エネルギーの 1/3 乗に比例 (割れる面積はエネルギーより遅く広がる・速さ 26 で 9・88 で約 20)。
// 同じ棟の同じ面の近くに当たったら、面積を足して広げ、強くする。ひびは当たった瞬間から CrackGrowSec かけて中心から走る
const float CrackGrowSec = 0.35f;
void AddCrack(World* w, V3 p, V3 n, float impact, int bld, int32_t seed)
{
    float r = clampf(9.0f * powf(fmaxf(impact, 1.0f) / 26.0f, 2.0f / 3.0f), 6.0f, 24.0f);
    float k = clampf(impact / 88.0f, 0.1f, 0.99f);
    FxCrackDebris(w, p, n, k);
    for (int i = 0; i < MaxCracks; i++)
    {
        Crack& c = w->crack[i];
        if (!c.alive || c.bld != bld || dot(ld(c.n), n) < 0.8f || len(ld(c.p) - p) > c.r * 0.5f) continue;
        c.r = fminf(sqrtf(c.r * c.r + r * r * 0.5f), 30.0f);
        c.k = fminf(c.k + k * 0.5f, 0.99f);
        return;
    }
    Crack& c = w->crack[w->crackNext];
    w->crackNext = (w->crackNext + 1) % MaxCracks;
    st(c.p, p); st(c.n, n);
    c.r = r; c.k = k; c.bld = bld; c.seed = seed & 0xFFFF; c.alive = 1;
    c.born = (float)w->time;
}

// 船体が壁で潰れる (塑性変形): 壁は平らな面なので、潰れた所は壁と同じ平らな面になり、その輪郭は船体の形で決まる。
// 潰れる深さ d は、船体の当たりの球が「接触点から d 奥の面」で欠ける体積の合計 (球冠 πh²(3r - h)/3 の和) が、
// 受けた運動エネルギー (壁に垂直な速さの 2 乗) に比例するように解く。船首の広い所に当たるほど同じ速さでも浅い。
// 同じ面への重ね当て・擦りは体積を足して深くする。シェーダは「面より外へ出た船体を面まで押し戻す」だけ (頂点 1 つに内積 1 回)
const float CrushPerE = 4.5f / (26.0f * 26.0f); // 正面衝突になる下限の速さ (26) でスケルドの船首が約 0.75 潰れる (88 で約 2.3)
const float CrushScrape = 0.12f;                 // 擦り 0.1 秒ごとの体積 (速いほど多い)
const float CrushSendStep = 0.12f;               // 他の人へ送るのは深さがこれだけ進んだ時だけ
const float CrushMaxD = 6.0f;

// 接触点 P・押し込む向き a の深さ d の面で欠ける球の体積の合計 (形の座標)。lat = 欠けた所の横の広がり
static float CrushVol(const Model& m, float dk, V3 P, V3 a, float d, float* lat)
{
    float v = 0.0f, L = 0.0f;
    for (int j = 0; j < m.sphN; j++)
    {
        V3 c = ld(m.sph[j].c) * (1.0f / dk);
        float r = m.sph[j].r / dk;
        V3 o = c - P;
        float h = clampf(d - (dot(o, a) - r), 0.0f, 2.0f * r);
        if (h <= 0.0f) continue;
        v += 3.14159265f * h * h * (3.0f * r - h) / 3.0f;
        if (lat) L = fmaxf(L, len(o - a * dot(o, a)) + sqrtf(fmaxf(2.0f * r * h - h * h, 0.0f)));
    }
    if (lat) *lat = L;
    return v;
}

static float CrushDepth(const Model& m, float dk, V3 P, V3 a, float vol)
{
    float lo = 0.0f, hi = CrushMaxD;
    if (CrushVol(m, dk, P, a, hi, nullptr) <= vol) return hi;
    for (int i = 0; i < 22; i++)
    {
        float mid = 0.5f * (lo + hi);
        if (CrushVol(m, dk, P, a, mid, nullptr) < vol) lo = mid; else hi = mid;
    }
    return 0.5f * (lo + hi);
}

// 形の座標の接触点 lp・押し込む向き la の面に、体積 vol を持たせる (add = true なら足す・false なら合計として大きい方)。
// 同じ向きの面で横に近ければ同じ面として育てる。返り値 = 面の番号
static int CrushSet(const Model& m, float dk, Ship& s, V3 lp, V3 la, float vol, bool add)
{
    if (!(vol > 0.0f)) return -1;
    int k = -1;
    for (int i = 0; i < s.dentN; i++)
    {
        V3 pi = ld(s.dentP[i]), ai = ld(s.dentA[i]);
        if (dot(ai, la) < 0.85f) continue;
        V3 off = lp - pi;
        if (len(off - ai * dot(off, ai)) < fmaxf(s.dentR[i] * 0.6f, 2.0f)) { k = i; break; }
    }
    if (k < 0)
    {
        k = s.dentN;
        if (k >= MaxDents)
        {
            k = 0;
            for (int i = 1; i < MaxDents; i++) if (s.dentV[i] < s.dentV[k]) k = i;
        }
        else s.dentN++;
        st(s.dentP[k], lp); st(s.dentA[k], la);
        s.dentV[k] = 0.0f; s.dentSent[k] = 0.0f;
    }
    else if (add)
    {
        // 重ね当ては体積の重みで接触点と向きを寄せる
        float v0 = s.dentV[k], vt = v0 + vol;
        st(s.dentP[k], (ld(s.dentP[k]) * v0 + lp * vol) * (1.0f / vt));
        st(s.dentA[k], norm(ld(s.dentA[k]) * v0 + la * vol, la));
    }
    else if (vol >= s.dentV[k])
    {
        // 届いた合計の方が新しい: 送り手が寄せた接触点と向きもそのまま使う (送り手と同じ面になる)
        st(s.dentP[k], lp); st(s.dentA[k], la);
    }
    s.dentV[k] = add ? s.dentV[k] + vol : fmaxf(s.dentV[k], vol);
    V3 P = ld(s.dentP[k]), A = ld(s.dentA[k]);
    s.dentD[k] = CrushDepth(m, dk, P, A, s.dentV[k]);
    float lat = 0.0f;
    CrushVol(m, dk, P, A, s.dentD[k], &lat);
    s.dentR[k] = lat + 1.0f;
    return k;
}

static int32_t PackDir(V3 d)
{
    int x = (int)lrintf(clampf(d.x, -1, 1) * 127.0f), y = (int)lrintf(clampf(d.y, -1, 1) * 127.0f), z = (int)lrintf(clampf(d.z, -1, 1) * 127.0f);
    return (x & 0xFF) | ((y & 0xFF) << 8) | ((z & 0xFF) << 16);
}

// 船が壁に当たった: 船体が潰れる (正面衝突は速さの 2 乗・擦りは少しずつ) と壁のひび (正面衝突だけ)。
// hp = 当たった点・n = 壁の外向きの法線・impact = 壁に垂直な速さ。
// 他の人へ送るのは潰れが CrushSendStep 進んだ時だけ (面の合計の体積を送るので、届く順や重なりで形が変わらない)
void CrashMarks(World* w, Ship& s, int idx, V3 hp, V3 n, float impact, int bld, bool scrape)
{
    Q4 q = ldq(s.q), inv = { -q.x, -q.y, -q.z, q.w };
    float dk = w->model[s.model].drawK > 0 ? w->model[s.model].drawK : 1.0f;
    V3 lp = rot(inv, hp - ld(s.p)) * (1.0f / dk);
    V3 la = norm(rot(inv, n), v3(0, 0, -1));
    float vol = scrape ? CrushScrape * (0.3f + clampf(impact / 26.0f, 0, 1)) : CrushPerE * impact * impact;
    int k = idx < PartShips ? CrushSet(w->model[s.model], dk, s, lp, la, vol / (dk * dk * dk), true) : -1;
    if (k >= 0 && s.dentD[k] - s.dentSent[k] >= CrushSendStep)
    {
        s.dentSent[k] = s.dentD[k];
        Emit(w, EvDent, idx, PackDir(ld(s.dentA[k])), 0, ld(s.dentP[k]), s.dentV[k]);
    }
    if (bld >= 0 && !scrape)
    {
        int32_t seed = (int32_t)(rnd(w) * 65535.0f);
        AddCrack(w, hp, n, impact, bld, seed);
        Emit(w, EvCrack, bld, PackDir(n), seed, hp, impact);
    }
}

// ちぎれた破片: 同じ動き (速さ・抵抗・寿命) の欠片の粒を 1 つ出し、破片の枠は後ろに煙と火を引く
void AddFrag(World* w, V3 p, V3 v, float life, float size, int model, const uint8_t* c0, const uint8_t* c1, int kind)
{
    int k = w->fragNext;
    for (int i = 0; i < MaxFrags; i++)
    {
        int j = (w->fragNext + i) % MaxFrags;
        if (!w->frag[j].alive) { k = j; break; }
    }
    w->fragNext = (k + 1) % MaxFrags;
    Frag& f = w->frag[k];
    const float drag = 0.2f;
    st(f.p, p); st(f.v, v);
    f.age = 0; f.life = life; f.drag = drag; f.emitT = 0; f.alive = 1; f.model = model;
    Emit(w, kind, p, v, life, size, size * 0.9f, drag, c0, c1);
}

// 外板の欠片の色 (白い外板・紺の帯・焦げ) と化物の欠片 (花びら・肉)。光らない (a が大きい) 暗めの色 = 陰の側の明るさ
static const uint8_t DebHull0[4] = { 176, 180, 188, 240 }, DebHull1[4] = { 96, 98, 104, 220 };
static const uint8_t DebNavy0[4] = { 70, 82, 124, 240 }, DebNavy1[4] = { 36, 40, 60, 220 };
static const uint8_t DebChar0[4] = { 58, 52, 48, 240 }, DebChar1[4] = { 26, 24, 22, 220 };
static const uint8_t DebPetal0[4] = { 196, 176, 192, 230 }, DebPetal1[4] = { 130, 40, 64, 170 };
static const uint8_t DebFlesh0[4] = { 120, 70, 64, 235 }, DebFlesh1[4] = { 60, 24, 22, 220 };

// 返り値 = 粒の種類 (5 = 外板の破片・6 = 花びら・2 = 肉の塊)
static int DebColor(World* w, int model, const uint8_t*& c0, const uint8_t*& c1)
{
    float u = rnd(w);
    if (model == 1)
    {
        if (u < 0.6f) { c0 = DebPetal0; c1 = DebPetal1; return 6; }
        c0 = DebFlesh0; c1 = DebFlesh1; return 2;
    }
    if (u < 0.55f) { c0 = DebHull0; c1 = DebHull1; }
    else if (u < 0.8f) { c0 = DebNavy0; c1 = DebNavy1; }
    else { c0 = DebChar0; c1 = DebChar1; }
    return 5;
}

// 重い一撃で機体がきりもみになる (描く姿だけ)。d = 押された向き (船の中の軸)・w = 角速度 (rad/秒)・hold = 勢いのまま回る秒。
// 押された向きへ前後につんのめる回りを主に、横転を混ぜる (1 本の軸で回ると、投げられた物でなく技の回転に見える)
static void Ragdoll(World* w, Ship& s, V3 d, float spin, float hold)
{
    V3 ax = norm(cross(v3(0, 1, 0), d), v3(1, 0, 0));
    float side = d.x >= 0 ? 1.0f : -1.0f;
    V3 a = norm(ax * 0.8f + v3(0, 0, side * 0.75f) + v3(rr(w, -0.25f, 0.25f), rr(w, -0.35f, 0.35f), rr(w, -0.2f, 0.2f)), ax);
    V3 v = ld(s.ragW) + a * spin;
    float l = len(v);
    if (l > 22.0f) v = v * (22.0f / l);
    st(s.ragW, v);
    if (!s.ragOn) { s.ragOn = 1; s.ragQ[0] = s.ragQ[1] = s.ragQ[2] = 0; s.ragQ[3] = 1; }
    s.ragT = fmaxf(s.ragT, hold);
}

// 大きな一撃 (化物の噛みつき・舌) を受けた船: 当たった側で外板が裂けて欠片が飛び、中の空気が白く噴き出し、
// ちぎれた破片が燃えながら離れる。船は当たった向きへ押されて大きく揺れる (push = 自分の船なら本当に押し出す・
// 4 のビット = 突進にはね飛ばされた (dir は飛ばす向き))
void FxBreach(World* w, int idx, V3 dir, float power, int push)
{
    Ship& s = w->ship[idx];
    if (!s.alive) return;
    static const uint8_t flash0[4] = { 255, 245, 220, 0 }, flash1[4] = { 255, 140, 60, 0 };
    static const uint8_t spark0[4] = { 255, 225, 160, 0 }, spark1[4] = { 255, 90, 30, 0 };
    static const uint8_t vent0[4] = { 170, 176, 188, 120 }, vent1[4] = { 60, 64, 72, 0 };
    static const uint8_t gold0[4] = { 255, 228, 160, 0 }, gold1[4] = { 255, 150, 50, 0 };
    static const uint8_t blood0[4] = { 96, 12, 16, 220 }, blood1[4] = { 40, 4, 6, 0 };
    const Model& m = w->model[s.model];
    dir = norm(dir, v3(0, 0, 1));
    V3 c = ld(s.p), sv = ld(s.v);
    // 当たった所 = 押してきた側の外板 (外から中心へ向かう線が最初に当たりの球に触れる所)
    V3 hp = c - dir * (m.bound * 0.4f);
    {
        Q4 q0 = ldq(s.q);
        V3 a0 = c - dir * (m.bound * 1.2f);
        float best = 2.0f;
        for (int j = 0; j < m.sphN; j++)
        {
            float t = SegSphere(a0, c, c + rot(q0, ld(m.sph[j].c)), m.sph[j].r);
            if (t >= 0 && t < best) best = t;
        }
        if (best <= 1.0f) hp = lerp(a0, c, best);
    }
    V3 out = dir * -1.0f;
    float k = clampf(power, 0.2f, 2.0f);
    float sk = SizeK(w, s);
    // 受けた本人の画面ではカメラのすぐ前で光るので、閃光と爆ぜを小さくする (画面が白く飛ぶと吹き飛ぶ姿が見えない)
    float nearK = (push & 3) != 0 ? 0.45f : 1.0f;
    AddLight(w, hp, 80.0f * k * sk * nearK, 1.0f, 0.66f, 0.36f, 0.45f);
    Emit(w, 0, hp, sv, 0.18f, 14.0f * k * nearK, 4.0f, 0, flash0, flash1);
    if (s.model != 1) FxExplode(w, hp, 0.22f * k * nearK);
    int deb = (int)(16 + 26 * k);
    for (int i = 0; i < deb; i++)
    {
        const uint8_t *c0, *c1; int dk = DebColor(w, s.model, c0, c1);
        // 欠片は当たった側だけでなく横と上へも散る (後ろから追うカメラにも見える)
        V3 d = norm(out * 0.35f + rdir(w) + v3(0, 0.35f, 0));
        float sz = rr(w, 0.7f, 2.6f) * (0.7f + 0.3f * k) * sk;
        Emit(w, dk, hp + rdir(w) * 1.5f * sk, sv * 0.6f + d * rr(w, 12, 55) * k * sk, rr(w, 1.5f, 3.2f), sz, sz * 0.85f, 0.3f, c0, c1);
    }
    for (int i = 0; i < (int)(14 * k) + 6; i++)
    {
        V3 d = norm(out + rdir(w) * 0.9f);
        Emit(w, 1, hp, sv * 0.5f + d * rr(w, 30, 90), rr(w, 0.2f, 0.5f), 0.55f, 0.2f, 3.0f, spark0, spark1);
    }
    if (s.model == 1)
    {
        // 化物の傷: 光が漏れ出し、黒ずんだ血が散る
        for (int i = 0; i < (int)(16 * k); i++)
            Emit(w, 0, hp + rdir(w) * 2.0f * sk, sv * 0.5f + norm(out + rdir(w) * 0.7f) * rr(w, 6, 22) * sk, rr(w, 0.6f, 1.3f), rr(w, 1.2f, 2.4f) * sk, 0.3f * sk, 1.2f, gold0, gold1);
        for (int i = 0; i < (int)(10 * k); i++)
            Emit(w, 0, hp + rdir(w) * 1.5f * sk, sv * 0.6f + norm(out + rdir(w) * 0.6f) * rr(w, 8, 26) * sk, rr(w, 0.8f, 1.6f), rr(w, 1.0f, 2.0f) * sk, rr(w, 2.5f, 4.0f) * sk, 1.0f, blood0, blood1);
    }
    else
    {
        // 裂けた所から中の空気が噴き出す (白く膨らんで冷める)
        for (int i = 0; i < (int)(6 * k) + 3; i++)
            Emit(w, 7, hp, sv * 0.7f + norm(out + rdir(w) * 0.35f) * rr(w, 10, 26), rr(w, 0.6f, 1.1f), rr(w, 1.5f, 2.5f), rr(w, 6, 11) * k, 1.6f, vent0, vent1, rr(w, 0, 0.15f));
    }
    int frags = power >= 0.8f ? 3 : 1;
    for (int i = 0; i < frags; i++)
    {
        const uint8_t *c0, *c1; int dk = DebColor(w, s.model, c0, c1);
        AddFrag(w, hp, sv * 0.6f + norm(out * 0.8f + rdir(w) * 0.6f) * rr(w, 22, 45) * sk, rr(w, 2.0f, 3.2f), rr(w, 1.6f, 2.8f) * sk, s.model, c0, c1, dk);
    }
    AddScar(w, s, hp, (4.0f + 3.0f * k) * sk);
    // 当たった向きへ押され、横向きの軸で大きく回される (描く姿)。自分の船は本当に押し出す
    Q4 q = ldq(s.q), inv = { -q.x, -q.y, -q.z, q.w };
    V3 ld_ = rot(inv, dir);
    V3 ax = norm(cross(v3(0, 1, 0), ld_), v3(1, 0, 0));
    Jolt(s, (ax * 1.0f + v3(rr(w, -0.4f, 0.4f), rr(w, -0.4f, 0.4f), rr(w, -1.0f, 1.0f))) * (10.0f * k));
    st(s.knockV, ld(s.knockV) + dir * (18.0f * k));
    const float* P = w->prm;
    bool launch = (push & 1) != 0, mine = (push & 3) != 0;
    bool heavy = power >= 0.8f, ram = (push & 4) != 0;
    // 重い一撃は機体がきりもみになる (右へ押されたら右へ転がる)。自分の船は止めの後に入れる
    float side = dot(ld_, v3(1, 0, 0)) >= 0 ? 1.0f : -1.0f;
    if (heavy && !launch && s.model != 1) Ragdoll(w, s, ld_, P[PStrikeSpin] * k, ram ? P[PRamTime] : 0.35f);
    if (heavy && s.model != 1)
    {
        // 剥がれた外板と火花が、押された向きへ尾を引いて散る
        for (int i = 0; i < (int)(18 * k); i++)
            Emit(w, 1, hp, sv * 0.4f + norm(dir + rdir(w) * 0.55f) * rr(w, 60, 150), rr(w, 0.35f, 0.8f), 0.6f, 0.2f, 2.2f, spark0, spark1);
        for (int i = 0; i < 3; i++)
        {
            const uint8_t *c0, *c1; int dk = DebColor(w, s.model, c0, c1);
            AddFrag(w, hp, sv * 0.5f + norm(dir * 0.7f + rdir(w) * 0.7f) * rr(w, 30, 70) * sk, rr(w, 2.4f, 3.8f), rr(w, 2.0f, 3.4f) * sk, s.model, c0, c1, dk);
        }
    }
    if (launch)
    {
        // 当たった瞬間は震えて止まり、その後に押し出す (押す速さは毎秒 5 の割合で減るので、動く距離 = 速さ / 5)
        st(s.strikeV, dir * ((ram ? P[PRamLaunch] : P[PStrikeLaunch]) * k));
        s.ramNext = ram ? 1 : 0;
        s.strikeK = k * side;
        s.strikeT = fmaxf(P[PStrikeStop], 1e-3f);
        w->shake += (ram ? 1.6f : 0.9f) * k;
    }
    else if (mine)
    {
        // 押し出さない技 (掴まれた・焼かれた) でも、受けた本人の画面は揺れて傾く
        float ck = clampf(P[PShakeK], 0, 1) * P[PStrikeCam];
        w->shake += 0.7f * k;
        w->camRollV += side * 2.0f * k * ck;
        st(w->camKickV, ld(w->camKickV) + dir * (150.0f * k * ck));
    }
}

// 船が落ちた時: 大きな破片が燃えながら散り、細かい欠片が飛ぶ (爆発の火の玉と煙は FxExplode)。化物は花びらと光と血
void FxWreck(World* w, int idx)
{
    Ship& s = w->ship[idx];
    if (!s.alive) return;
    static const uint8_t gold0[4] = { 255, 232, 170, 0 }, gold1[4] = { 255, 140, 40, 0 };
    const Model& m = w->model[s.model];
    V3 c = ld(s.p), sv = ld(s.v);
    float R = m.bound, sk = SizeK(w, s);
    st(w->wreckV, sv * 0.5f); w->wreckAt = w->time;
    int big = s.model == 1 ? 8 : 6;
    for (int i = 0; i < big; i++)
    {
        const uint8_t *c0, *c1; int dk = DebColor(w, s.model, c0, c1);
        V3 d = rdir(w);
        AddFrag(w, c + d * (R * 0.3f), sv * 0.5f + d * rr(w, 18, 50) * sk, rr(w, 3.0f, 4.5f), rr(w, 2.6f, 5.0f) * sk, s.model, c0, c1, dk);
    }
    for (int i = 0; i < 46; i++)
    {
        const uint8_t *c0, *c1; int dk = DebColor(w, s.model, c0, c1);
        V3 d = rdir(w);
        float sz = rr(w, 0.6f, 2.2f) * sk;
        Emit(w, dk, c + d * rr(w, 0, R * 0.4f), sv * 0.5f + d * rr(w, 15, 70) * sk, rr(w, 2.0f, 4.5f), sz, sz * 0.8f, s.model == 1 ? 0.9f : 0.25f, c0, c1);
    }
    if (s.model == 1)
        for (int i = 0; i < 40; i++)
        {
            V3 d = rdir(w);
            Emit(w, 0, c + d * rr(w, 0, R * 0.5f), sv * 0.4f + d * rr(w, 5, 30) * sk, rr(w, 1.0f, 2.2f), rr(w, 2.0f, 4.5f) * sk, 0.4f * sk, 0.8f, gold0, gold1, rr(w, 0, 0.3f));
        }
}

// 傷んだ船: 耐久が減るほど撃たれた跡から煙 → 火と黒煙 → 火花。化物は傷から光が漏れ、血がしたたる。跡の熱は冷める
void StepDamage(World* w, float dt)
{
    // 燃えた油と樹脂の煙なので暗い (明るい灰だと船体に貼り付いた白いまだらに見える)。傷が深いほど黒く濃い
    static const uint8_t smokeA0[4] = { 58, 54, 54, 150 }, smokeA1[4] = { 16, 15, 16, 0 };
    static const uint8_t smokeB0[4] = { 30, 27, 27, 215 }, smokeB1[4] = { 8, 7, 8, 0 };
    static const uint8_t fire0[4] = { 255, 220, 150, 30 }, fire1[4] = { 200, 70, 20, 90 };
    static const uint8_t spark0[4] = { 255, 220, 150, 0 }, spark1[4] = { 255, 90, 30, 0 };
    static const uint8_t gold0[4] = { 255, 226, 160, 0 }, gold1[4] = { 255, 140, 40, 0 };
    static const uint8_t blood0[4] = { 90, 10, 14, 210 }, blood1[4] = { 36, 4, 6, 0 };
    for (int k = 0; k < w->shipN; k++)
    {
        Ship& s = w->ship[k];
        if (!s.alive) continue;
        for (int i = 0; i < s.scarN; i++) s.scarHeat[i] = fmaxf(0.0f, s.scarHeat[i] - dt * 0.35f);
        float frac = s.hpMax > 0 ? s.hp / s.hpMax : 1.0f;
        if (s.scarN == 0 || frac >= 0.75f) continue;
        s.smokeT -= dt;
        if (s.smokeT > 0) continue;
        float hurt = clampf((0.75f - frac) / 0.75f, 0, 1);
        s.smokeT = 0.07f - 0.045f * hurt;
        int j = (int)(rnd(w) * s.scarN) % s.scarN;
        Q4 q = ldq(s.q);
        V3 lp = ld(s.scarP[j]);
        V3 n = rot(q, norm(lp, v3(0, 1, 0)));
        V3 p = ld(s.p) + rot(q, lp) + n * 1.0f;
        V3 sv = ld(s.v);
        if (s.model == 1)
        {
            float sk = SizeK(w, s);
            Emit(w, 0, p, sv * 0.85f + (n * rr(w, 3, 9) + rdir(w) * 2.0f) * sk, rr(w, 0.6f, 1.2f), rr(w, 0.8f, 1.6f) * (1.0f + hurt) * sk, 0.3f * sk, 1.0f, gold0, gold1);
            if (rnd(w) < 0.5f + hurt * 0.5f)
                Emit(w, 0, p, sv * 0.9f + (n * rr(w, 2, 6) + v3(0, -rr(w, 4, 10), 0)) * sk, rr(w, 0.8f, 1.4f), rr(w, 0.6f, 1.2f) * sk, rr(w, 1.6f, 2.6f) * sk, 0.6f, blood0, blood1);
            continue;
        }
        // 煙は穴から細く噴き、船の速さをほとんど残さずその場に置いていかれて、後ろへ筋になって広がる
        bool heavy = frac < 0.45f;
        Emit(w, 7, p, sv * 0.25f + n * rr(w, 4, 9) + rdir(w) * 1.5f, rr(w, 1.8f, 2.8f) * (1.0f + hurt), rr(w, 0.9f, 1.4f), rr(w, 7, 11) * (1.0f + hurt * 0.6f), 1.0f,
             heavy ? smokeB0 : smokeA0, heavy ? smokeB1 : smokeA1);
        if (frac < 0.45f)
        {
            Emit(w, 8, p + n * 0.6f, sv * 0.8f + n * rr(w, 3, 8), rr(w, 0.25f, 0.45f), rr(w, 2.4f, 3.4f) * (1.0f + hurt), rr(w, 1.0f, 1.6f), 2.0f, fire0, fire1);
            AddLight(w, p + n * 2.0f, 26.0f, 1.0f, 0.5f, 0.2f, 0.12f, k, lp + norm(lp, v3(0, 1, 0)) * 2.0f, 700 + k);
        }
        if (frac < 0.3f && rnd(w) < 0.25f)
            Emit(w, 1, p, sv * 0.8f + norm(n + rdir(w) * 0.8f) * rr(w, 20, 45), rr(w, 0.15f, 0.35f), 0.4f, 0.15f, 3.0f, spark0, spark1);
    }
}

// ちぎれた破片を動かし、後ろに煙と火 (化物は光) を引く。火は寿命の 6 割で消え、あとは煙だけ
void StepFrags(World* w, float dt)
{
    static const uint8_t smoke0[4] = { 80, 78, 84, 160 }, smoke1[4] = { 22, 22, 26, 0 };
    static const uint8_t fire0[4] = { 255, 215, 140, 30 }, fire1[4] = { 210, 70, 20, 100 };
    static const uint8_t gold0[4] = { 255, 226, 160, 0 }, gold1[4] = { 255, 140, 40, 0 };
    for (int i = 0; i < MaxFrags; i++)
    {
        Frag& f = w->frag[i];
        if (!f.alive) continue;
        f.age += dt;
        if (f.age >= f.life) { f.alive = 0; continue; }
        V3 v = ld(f.v);
        st(f.p, ld(f.p) + v * dt);
        st(f.v, v * expf(-f.drag * dt));
        f.emitT -= dt;
        if (f.emitT > 0) continue;
        f.emitT = 0.035f;
        V3 p = ld(f.p);
        float t = f.age / f.life;
        if (f.model == 1)
        {
            Emit(w, 0, p, v * 0.2f + rdir(w), rr(w, 0.5f, 0.9f), rr(w, 0.9f, 1.5f) * (1.0f - t), 0.2f, 1.2f, gold0, gold1);
            continue;
        }
        Emit(w, 7, p, v * 0.15f + rdir(w) * 1.2f, rr(w, 1.0f, 1.7f), rr(w, 0.8f, 1.3f), rr(w, 3.5f, 5.5f) * (1.0f - t * 0.5f), 1.2f, smoke0, smoke1);
        if (t < 0.6f) Emit(w, 8, p, v * 0.3f, rr(w, 0.18f, 0.3f), rr(w, 1.2f, 1.8f), 0.5f, 1.5f, fire0, fire1);
    }
}

// 擦った所の火花: 進む向きへ流れる短い筋と、壁の粉
void FxScrape(World* w, V3 p, V3 n, V3 v, float k)
{
    static const uint8_t spark0[4] = { 255, 230, 170, 0 }, spark1[4] = { 255, 100, 35, 0 };
    static const uint8_t dust0[4] = { 58, 50, 52, 120 }, dust1[4] = { 20, 18, 20, 0 };
    V3 t = v - n * dot(v, n);
    int sparks = 3 + (int)(5 * k);
    for (int i = 0; i < sparks; i++)
    {
        V3 d = norm(n * 0.6f + rdir(w) * 0.7f);
        Emit(w, 1, p, t * 0.55f + d * rr(w, 20, 60), rr(w, 0.15f, 0.35f), 0.45f, 0.15f, 3.0f, spark0, spark1);
    }
    if (rnd(w) < 0.5f + k)
        Emit(w, 7, p + rdir(w) * 1.5f, n * rr(w, 2, 6) + t * 0.2f, rr(w, 0.8f, 1.4f), 3.0f, 9.0f, 1.2f, dust0, dust1);
    AddLight(w, p, 30.0f, 1.0f, 0.6f, 0.3f, 0.08f, -1, v3(0, 0, 0), 900);
}

// 自分の船とビル: 部品の球ごとに重なりを見て押し出す。浅い角度は擦って減速し機首が壁に沿う、正面からは大きく削れて跳ね返る
// 街の切る線 (シェーダの SlideBand・C# の FlightCity.BandOf と同じ式)
static int SlideBandOf(float v, float c0)
{
    float a = fabsf(v) - c0;
    int k = a < 0 ? 0 : (int)floorf(a / 400.0f) + 1;
    if (k > 11) k = 11;
    return v < 0 ? -k : k;
}
// 帯の範囲 (元の街の座標)
static void SlideBandRange(int b, float c0, float& lo, float& hi)
{
    if (b == 0) { lo = -c0; hi = c0; return; }
    int k = b < 0 ? -b : b;
    float a = c0 + 400.0f * (k - 1), e = k >= 11 ? 1e9f : a + 400.0f;
    if (b > 0) { lo = a; hi = e; } else { lo = -e; hi = -a; }
}

// 球と、動く升の地面の塊 (rect = x0 x1 z0 z1・上の面 top・下は底なし)。返り値 = 重なりの深さ
static float PrismSphere(const float* rect, float top, V3 p, float r, bool rising, V3* nOut)
{
    V3 q = v3(clampf(p.x, rect[0], rect[1]), fminf(p.y, top), clampf(p.z, rect[2], rect[3]));
    V3 d = p - q;
    float d2 = dot(d, d);
    if (d2 >= r * r) return 0;
    if (d2 > 1e-8f) { float dl = sqrtf(d2); *nOut = d * (1.0f / dl); return r - dl; }
    // 中心が塊の中: 上の面か、一番近い横の面から出す
    float pen[5] = { top - p.y, p.x - rect[0], rect[1] - p.x, p.z - rect[2], rect[3] - p.z };
    int m = 0;
    // 上がってくる地面に飲まれた時は、浅ければ上へ出す (横の面が近くても、下から突き上げられた形にする)
    if (!(rising && pen[0] < 4.0f * r))
        for (int f = 1; f < 5; f++) if (pen[f] < pen[m]) m = f;
    *nOut = m == 0 ? v3(0, 1, 0) : m == 1 ? v3(-1, 0, 0) : m == 2 ? v3(1, 0, 0) : m == 3 ? v3(0, 0, -1) : v3(0, 0, 1);
    return pen[m] + r;
}

// 動く街に当たった時の傷の倍率 (止まった壁の全速の正面 22 に対して。船体の 2 割弱 = 1 回で落ちない)
const float SlideCrashMul = 4.0f;
const float SlideHitGap = 1.0f;

static void CityShipAt(World* w, Ship& s, int idx, V3& p, Q4& q, float dt, V3 wallV, const float* rect, float prismTop);

// 自分の船とビル。街が動いている間は、近くの升ごとに「元の街の座標」へ戻して同じ処理を回す (升の動く速さを壁の速さとして渡す)
void CityShip(World* w, Ship& s, int idx, V3& p, Q4& q, float dt)
{
    s.scrapeT -= dt;
    s.touchT -= dt;
    if (s.slideHitT > 0) s.slideHitT -= dt;
    if (!w->city) return;
    if (!w->slideOn) { CityShipAt(w, s, idx, p, q, dt, v3(0, 0, 0), nullptr, -1e9f); return; }
    float R = w->model[s.model].bound;
    for (int bz = -11; bz <= 11; bz++)
    {
        float z0, z1; SlideBandRange(bz, 400.0f, z0, z1);
        for (int bx = -11; bx <= 11; bx++)
        {
            float dz = w->slideCol[bx + 12];
            if (p.z - dz + R < z0 || p.z - dz - R > z1) continue;
            float x0, x1; SlideBandRange(bx, 540.0f, x0, x1);
            float dx = w->slideRow[bz + 12];
            if (p.x - dx + R < x0 || p.x - dx - R > x1) continue;
            bool lifts = bx >= -4 && bx <= 4 && bz >= -4 && bz <= 4;
            int li = (bz + 4) * 9 + bx + 4;
            float dy = lifts ? w->slideLift[li] : 0.0f;
            V3 D = v3(dx, dy, dz), V = v3(w->slideRowV[bz + 12], lifts ? w->slideLiftV[li] : 0.0f, w->slideColV[bx + 12]);
            float rect[4] = { x0, x1, z0, z1 };
            V3 pl = p - D;
            // 上がった升は地面の塊としても当たる (横の壁と上の面)
            float G = w->prm[PGroundY] > -1e5f ? w->prm[PGroundY] : -1e9f;
            CityShipAt(w, s, idx, pl, q, dt, V, rect, dy > 0.5f ? G : -1e9f);
            p = pl + D;
        }
    }
}

// rect = この升の範囲 (null = 街の全部)・wallV = 升の動く速さ・prismTop = 升の地面の高さ (-1e9 = 地面の塊は当てない)。p は升と一緒に動く座標
static void CityShipAt(World* w, Ship& s, int idx, V3& p, Q4& q, float dt, V3 wallV, const float* rect, float prismTop)
{
    const CityCol* c = w->city;
    const float* P = w->prm;
    const Model& m = w->model[s.model];
    float R = m.bound;
    bool prism = rect && prismTop > -1e8f;
    if (!c || (p.y - R > c->top && !prism)) return;
    int i0, j0, i1, j1;
    if (!CityCells(c, p.x - R, p.z - R, p.x + R, p.z + R, i0, j0, i1, j1)) { if (!prism) return; i0 = j0 = 0; i1 = j1 = -1; }
    // 粗い球に届く箱だけを候補に (同じ箱が隣の升にも入っているので重ねない)
    int cand[96], candN = 0;
    for (int j = j0; j <= j1; j++)
        for (int i = i0; i <= i1; i++)
        {
            int cell = j * c->nx + i;
            for (int k = c->start[cell]; k < c->start[cell + 1] && candN < 96; k++)
            {
                int b = c->item[k];
                const CityBox& bx = c->box[b];
                // 升ごとに回す時は、この升に建っている箱だけ (箱の軸の位置で決める)
                if (rect)
                {
                    float mx = (bx.mn[0] + bx.mx[0]) * 0.5f, mz = (bx.mn[2] + bx.mx[2]) * 0.5f;
                    float wx = bx.pv[0] + bx.rc * mx - bx.rs * mz, wz = bx.pv[1] + bx.rs * mx + bx.rc * mz;
                    if (wx < rect[0] || wx > rect[1] || wz < rect[2] || wz > rect[3]) continue;
                }
                float lx, lz; CityToBox(bx, p.x, p.z, lx, lz);
                V3 lp = v3(lx, p.y, lz);
                V3 qp = v3(clampf(lx, bx.mn[0], bx.mx[0]), clampf(p.y, bx.mn[1], bx.mx[1]), clampf(lz, bx.mn[2], bx.mx[2]));
                if (dot(lp - qp, lp - qp) > R * R) continue;
                bool dup = false;
                for (int u = 0; u < candN; u++) if (cand[u] == b) { dup = true; break; }
                if (!dup) cand[candN++] = b;
            }
        }
    if (candN == 0 && !prism) return;
    bool moving = dot(wallV, wallV) > 1e-4f;
    for (int iter = 0; iter < 2; iter++)
    {
        float deep = 0; V3 n = v3(0, 1, 0), hp = p; int box = -1, sec = -1;
        bool ground = false;
        for (int j = 0; j < m.sphN; j++)
        {
            V3 sc = p + rot(q, ld(m.sph[j].c));
            V3 sn = v3(0, 1, 0); int sb = -1;
            float d = candN > 0 ? CitySphere(c, sc, m.sph[j].r, cand, candN, &sn, &sb) : 0.0f;
            if (d > deep) { deep = d; n = sn; box = sb; hp = sc - sn * (m.sph[j].r - d); sec = m.sph[j].sector; ground = false; }
            if (prism)
            {
                d = PrismSphere(rect, prismTop, sc, m.sph[j].r, wallV.y > 0, &sn);
                if (d > deep) { deep = d; n = sn; box = -1; hp = sc - sn * (m.sph[j].r - d); sec = m.sph[j].sector; ground = true; }
            }
        }
        // 船がぶつかった傷: 区画 = 一番深く当たった球の区画 (無ければ 0xFF)・自分の弾の印 (0x10000) は立てない
        int hitC = sec >= 0 && sec < 0xFF ? sec : 0xFF;
        if (deep <= 0 || (box < 0 && !ground)) break;
        p = p + n * deep;
        if (iter > 0) continue;
        // 新しくぶつかったか (触れ続けている間は跳ね返りと回りを出さず、壁に沿って擦る)
        bool fresh = s.touchT <= 0;
        s.touchT = 0.25f;
        V3 fwd = rot(q, v3(0, 0, 1));
        // 壁と一緒に動く目で見た速さ (止まった船に壁が来ても当たる)
        V3 v = fwd * s.speed + ld(s.bumpV) + ld(s.slipV) - wallV;
        float vn = dot(v, n);
        if (vn >= 0) continue;
        float impact = -vn;
        int bld = box >= 0 ? c->box[box].bld : -1;
        float k = clampf(impact / (P[PBoost] > 1 ? P[PBoost] : 1), 0, 1);
        // 壁が押し返す撃力 (質量 1 あたり): 垂直な速さを打ち消して係数の分だけ跳ね返る。
        // 斜めに当たった分は摩擦で壁に沿う速さが減る (撃力 × 摩擦係数まで)。触れ続けている間は跳ね返らない
        // はね飛ばされた勢いで当たった船は、擦って止まらずに跳ねてまた回る
        bool flung = s.ramT > 0;
        float e = fresh ? (flung ? 0.45f : P[PCrashBounce]) : 0.0f;
        float jn = (1.0f + e) * impact;
        V3 vt = v - n * vn;
        float vtl = len(vt);
        V3 J = n * jn;
        if (fresh && vtl > 1e-4f) J = J - vt * (fminf(P[PCrashFriction] * (flung ? 0.3f : 1.0f) * jn, vtl) / vtl);
        if (flung && fresh && impact > P[PCrashSpeed]) Ragdoll(w, s, rot(Q4{ -q.x, -q.y, -q.z, q.w }, n), 9.0f * k, 0.5f);
        V3 v2 = v + J + wallV; // 世界の速さへ戻す (壁に押された分が残る)
        if (fresh)
        {
            // 当たった所が重心からずれていれば向きが回る (腕 × 撃力・慣性は半径 0.4 R の塊)。
            // 回りの撃力は腕で回りにくくなる分だけ小さい (1 + |r×n|²/I で割る)。操作を奪いすぎないよう 3 rad/s まで
            V3 r = hp - p;
            float invI = 1.0f / fmaxf(0.16f * R * R, 1e-3f);
            V3 rn = cross(r, n);
            V3 dw = cross(r, J) * (invI * P[PCrashSpin] / (1.0f + dot(rn, rn) * invI));
            V3 dl = rot(Q4{ -q.x, -q.y, -q.z, q.w }, dw);
            float dm = len(dl);
            if (dm > 3.0f) dl = dl * (3.0f / dm);
            s.pitchV -= dl.x; s.yawV += dl.y; s.rollV -= dl.z;
        }
        // 速さへ戻す: 機首の向きの成分が新しい速さ (増やさない)・残りは跳ね返る速さ (すぐ減る)
        s.speed = clampf(dot(v2, fwd), 0, s.speed);
        st(s.bumpV, v2 - fwd * s.speed);
        s.slipV[0] = s.slipV[1] = s.slipV[2] = 0; // 横滑りは跳ね返りの速さへ入れた
        if (fresh && impact > 2.0f)
        {
            // 傷みは垂直な速さの 2 乗 (かすりは軽く、全速の正面は重い)
            // 動く街の大きな傷は 1 秒に 1 回まで (突き上げる地面に乗って何度も弾んでも、1 回の技で落ちない)。その間は止まった壁と同じ傷
            bool heavy = moving && s.slideHitT <= 0;
            if (heavy) s.slideHitT = SlideHitGap;
            float dmg = P[PCrashDamage] * k * k * (heavy ? SlideCrashMul : moving ? 0.0f : 1.0f);
            // 吹き飛ばされて叩きつけられた分は軽くする (技の傷に衝突の傷が丸ごと重なると、1 回の技で落ちる)
            if (s.thrownT > 0) dmg *= clampf(P[PStrikeCrash], 0, 1);
            bool crash = impact > P[PCrashSpeed];
            if (crash)
            {
                Jolt(s, v3(rnd(w) - 0.5f, rnd(w) - 0.5f, (rnd(w) - 0.5f) * 2.0f) * (6.0f * k));
                FxExplode(w, hp, 0.18f + 0.25f * k);
                w->shake += P[PShakeHurt] * (1.0f + 2.0f * k);
                // 全速に近い衝突だけは曲がりきらずに外板が裂ける
                if (k > 0.85f) AddScar(w, s, hp, 2.0f + 8.0f * (k - 0.85f));
            }
            else w->shake += P[PShakeHit] * (0.5f + 2.0f * k);
            FxScrape(w, hp, n, v, crash ? 1.0f : k * 2.0f);
            CrashMarks(w, s, idx, hp, n, impact, bld, !crash);
            Emit(w, EvHit, -1, idx, hitC, hp, dmg);
            Emit(w, EvScrape, idx, 0, crash ? 1 : 0, hp, crash ? k : fminf(k * 2.0f, 1.0f));
            if (bld >= 0) Emit(w, EvBuilding, idx, bld, 0x30000, hp, dmg * 2.0f);
            s.scrapeT = 0.1f;
        }
        else if (!fresh)
        {
            // 触れ続けている: 機首を壁に沿う向きへ回し、壁へ押しつける速さに比べて擦れて減速する
            float ks = clampf(impact / (P[PCrashSpeed] > 1 ? P[PCrashSpeed] : 1), 0, 1);
            V3 tf = fwd - n * dot(fwd, n);
            // ほぼ正面から当たった時の沿う向きは上下に寄る (壁を這い上がる)。横の壁なら水平に、右か左の近い方へ逸らす
            if (fabsf(n.y) < 0.5f && tf.x * tf.x + tf.z * tf.z < 0.16f * dot(tf, tf) + 1e-6f)
            {
                V3 side = norm(cross(v3(0, 1, 0), n), v3(1, 0, 0));
                if (dot(side, rot(q, v3(1, 0, 0))) < 0) side = side * -1.0f;
                tf = side + v3(0, tf.y * 0.2f, 0);
            }
            tf = norm(tf, fwd);
            float ang = acosf(clampf(dot(fwd, tf), -1, 1));
            float turn = fminf(ang, P[PScrapeTurn] * Deg * dt);
            if (ang > 1e-4f) q = qnorm(qmul(qaxis(norm(cross(fwd, tf), v3(0, 1, 0)), turn), q));
            // 摩擦: 押しつける速さ (垂直な成分) を 0.25 秒で受ける力とみて、壁に沿う速さを減らす。
            // 噴射で押し続けるので減速の速さより下へは落とさない (壁に張り付いて止まらない)
            if (s.speed > P[PBrake]) s.speed = fmaxf(P[PBrake], s.speed - P[PCrashFriction] * impact * 4.0f * dt);
            if (s.scrapeT <= 0)
            {
                s.scrapeT = 0.1f;
                FxScrape(w, hp, n, v, ks);
                // 擦った所は少しずつ削れて平らになる
                CrashMarks(w, s, idx, hp, n, impact, bld, true);
                float dmg = P[PScrapeDamage] * 0.1f * (0.3f + ks);
                Emit(w, EvHit, -1, idx, hitC, hp, dmg);
                Emit(w, EvScrape, idx, 0, 0, hp, ks);
                if (bld >= 0) Emit(w, EvBuilding, idx, bld, 0x30000, hp, dmg);
                w->shake += P[PShakeHit] * (0.5f + ks);
            }
        }
    }
}

// ビルが崩れる間: 地面を這って外へ広がる土煙と、崩れていく上の縁から落ちる欠片。窓の明かりに下から照らされた色
// 崩れの重力 (場面の 1 = 1 m)。シェーダの Collapse・C# の FlightCity と同じ値
const float CollapseG = 9.8f;

// 折れて倒れる棟の粉と欠片: 倒れている間は折れ口から欠片がこぼれて粉が噴き、先が地面に着くと倒れた筋に沿って
// 土煙の壁が立ち、塊が跳ねる (tp = 折れた高さ y・軸 x z・向き x z・上の塊の長さ・先が着く秒・落ちきる秒・奥行き)
void StepTopple(World* w, Ruin& r, float dt)
{
    static const uint8_t dust0[4] = { 62, 44, 46, 200 }, dust1[4] = { 22, 15, 17, 0 };
    static const uint8_t puff0[4] = { 80, 60, 60, 170 }, puff1[4] = { 26, 19, 21, 0 };
    static const uint8_t rock0[4] = { 70, 60, 60, 235 }, rock1[4] = { 40, 34, 36, 200 };
    const float* t = r.tp;
    float hbY = t[0], ax = t[1], az = t[2], ux = t[3], uz = t[4], L = t[5], tc = t[6], tEnd = t[7], depth = t[8];
    float vx = -uz, vz = ux; // 軸の向き (倒れる向きに直角)
    float half = r.half[0] * fabsf(vx) + r.half[1] * fabsf(vz); // 上の塊の横の半分の幅
    float tf = r.age - 0.35f;
    float T = tEnd + 2.5f; // StepRuins が fallT (= tEnd) + 2.5 で終える
    auto onAxis = [&](float y) { float s = rr(w, -half, half); return v3(ax + vx * s - ux * rr(w, 0, depth), y, az + vz * s - uz * rr(w, 0, depth)); };
    if (tf < tc)
    {
        // 折れ口: 割れていく所から欠片がこぼれ、粉が噴く (傾くほど多い)
        float k = tf < 0 ? 0.3f : 1.0f;
        if (rnd(w) < 40.0f * k * dt)
        {
            V3 p = onAxis(hbY);
            Emit(w, 2, p, v3(ux, 0, uz) * rr(w, 2, 10) + v3(0, -rr(w, 4, 20), 0), rr(w, 1.0f, 2.2f), rr(w, 1.5f, 4.5f), rr(w, 1.5f, 4.5f), 0.2f, rock0, rock1);
        }
        if (rnd(w) < 22.0f * k * dt)
        {
            V3 p = onAxis(hbY);
            Emit(w, 7, p, v3(ux, 0, uz) * rr(w, 6, 18) + v3(0, rr(w, 0, 8), 0), rr(w, 1.6f, 2.8f), rr(w, 8, 14), rr(w, 26, 42), 0.9f, puff0, puff1);
        }
        return;
    }
    // 先が着いた後: 倒れた筋 (軸から向きの方へ L) の上で土煙が立ち、外へ這って広がる
    float since = tf - tc;
    float rate = since < 1.5f ? 160.0f : 160.0f * fmaxf(0.0f, 1.0f - (since - 1.5f) / (T - 0.35f - tc - 1.5f));
    if (rnd(w) < rate * dt)
    {
        float a = rr(w, 0, L), s = rr(w, -half, half);
        V3 p = v3(ax + ux * a + vx * s, r.c[1] + rr(w, 2, 14), az + uz * a + vz * s);
        float side = s >= 0 ? 1.0f : -1.0f;
        V3 out = v3(vx * side + ux * 0.3f, 0, vz * side + uz * 0.3f);
        Emit(w, 7, p, out * rr(w, 14, 40) + v3(0, rr(w, 3, 14), 0), rr(w, 3.0f, 5.5f), rr(w, 14, 26), rr(w, 50, 90), 0.7f, dust0, dust1);
    }
    // 着いた瞬間の 0.6 秒: 塊が筋から跳ねる
    if (since < 0.6f && rnd(w) < 90.0f * dt)
    {
        float a = rr(w, 0, L), s = rr(w, -half, half);
        V3 p = v3(ax + ux * a + vx * s, r.c[1] + rr(w, 4, 20), az + uz * a + vz * s);
        Emit(w, 2, p, v3(vx * rr(w, -12, 12) + ux * rr(w, 0, 10), rr(w, 6, 22), vz * rr(w, -12, 12) + uz * rr(w, 0, 10)), rr(w, 1.4f, 2.6f), rr(w, 2.0f, 5.0f), rr(w, 2.0f, 5.0f), 0.2f, rock0, rock1);
    }
}

void StepRuins(World* w, float dt)
{
    static const uint8_t dust0[4] = { 62, 44, 46, 200 }, dust1[4] = { 22, 15, 17, 0 };
    static const uint8_t puff0[4] = { 80, 60, 60, 170 }, puff1[4] = { 26, 19, 21, 0 };
    static const uint8_t rock0[4] = { 70, 60, 60, 235 }, rock1[4] = { 40, 34, 36, 200 };
    for (int i = 0; i < MaxRuins; i++)
    {
        Ruin& r = w->ruin[i];
        if (!r.alive) continue;
        r.age += dt;
        float T = r.fallT + 2.5f;
        if (r.age > T) { r.alive = 0; continue; }
        if (r.topple) { StepTopple(w, r, dt); continue; }
        float hx = r.half[0], hz = r.half[1];
        float fall = 0.5f * CollapseG * fmaxf(r.age - 0.35f, 0) * fmaxf(r.age - 0.35f, 0);
        float top = r.c[1] + fmaxf(r.H - fall, 0);
        // 縁を回る点 (周の上の一様な位置)
        auto edge = [&](float y) {
            float u = rnd(w) * 4.0f;
            float x, z;
            if (u < 1) { x = -hx + 2 * hx * u; z = -hz; }
            else if (u < 2) { x = hx; z = -hz + 2 * hz * (u - 1); }
            else if (u < 3) { x = hx - 2 * hx * (u - 2); z = hz; }
            else { x = -hx; z = hz - 2 * hz * (u - 3); }
            return v3(r.c[0] + x, y, r.c[2] + z);
        };
        bool falling = r.age < r.fallT;
        // 土煙: 足元の周りから外へ (崩れている間は濃く、終わると薄れていく)
        float rate = falling ? 70.0f : 70.0f * (1.0f - (r.age - r.fallT) / 2.5f);
        if (rnd(w) < rate * dt)
        {
            V3 p = edge(r.c[1] + rr(w, 2, 12));
            V3 out = norm(v3(p.x - r.c[0], 0, p.z - r.c[2]), v3(1, 0, 0));
            Emit(w, 7, p, out * rr(w, 18, 45) + v3(0, rr(w, 2, 10), 0), rr(w, 3.0f, 5.0f), rr(w, 14, 24), rr(w, 50, 80), 0.7f, dust0, dust1);
        }
        if (falling)
        {
            // 崩れていく上の縁: 欠片が外へこぼれて落ち、粉が噴く
            if (rnd(w) < 30.0f * dt)
            {
                V3 p = edge(top);
                V3 out = norm(v3(p.x - r.c[0], 0, p.z - r.c[2]), v3(1, 0, 0));
                Emit(w, 2, p, out * rr(w, 4, 14) + v3(0, -rr(w, 20, 50), 0), rr(w, 1.0f, 2.0f), rr(w, 1.5f, 4.0f), rr(w, 1.5f, 4.0f), 0.2f, rock0, rock1);
            }
            if (rnd(w) < 18.0f * dt)
            {
                V3 p = edge(top);
                V3 out = norm(v3(p.x - r.c[0], 0, p.z - r.c[2]), v3(1, 0, 0));
                Emit(w, 7, p, out * rr(w, 8, 20) + v3(0, rr(w, 0, 8), 0), rr(w, 1.5f, 2.6f), rr(w, 8, 14), rr(w, 26, 40), 0.9f, puff0, puff1);
            }
        }
    }
}

// ---- 塊に割れたビル (剛体) ----
// 支えの数え上げで「まだ建っている」塊を外していき、外れた塊は向きのある箱の剛体として重力で落とす。
// 接触は箱の角が相手の箱 (塊・隣のビルの当たりの箱) と地面に入ったかで取り、撃力で返す (跳ね返りは小さく摩擦は大きい)。
// 落ちてきた塊が建っている塊を強く打つとそれも外れるので、上から潰れていく崩れ方が式を決めずに出てくる
const float DebrisRest = 0.08f, DebrisMu = 0.75f, DebrisCrush = 3.5f, DebrisCell = 40.0f;
const int DebrisHash = 2048;

inline Q4 qconj(Q4 q) { return { -q.x, -q.y, -q.z, q.w }; }

// 塊の回りにくさの逆数を世界の向きで掛ける
inline V3 InvIWorld(const Chunk& c, V3 x)
{
    Q4 q = ldq(c.q);
    V3 l = rot(qconj(q), x);
    l = v3(l.x * c.invI[0], l.y * c.invI[1], l.z * c.invI[2]);
    return rot(q, l);
}

// 点 pt で法線 n (b から a へ) の接触。b が動かない (bStatic) なら a だけに返す。返り値 = 閉じる速さ (正 = ぶつかった)
float DebrisImpulse(Chunk& a, Chunk* b, V3 pt, V3 n, float pen)
{
    V3 ra = pt - ld(a.p);
    V3 va = ld(a.v) + cross(ld(a.w), ra);
    V3 rb = v3(0, 0, 0), vb = v3(0, 0, 0);
    bool dyn = b && b->state == 1;
    if (dyn) { rb = pt - ld(b->p); vb = ld(b->v) + cross(ld(b->w), rb); }
    V3 vr = va - vb;
    float vn = dot(vr, n);
    // 重なりは少しずつ押し戻す (一度に全部戻すと跳ねる)
    float push = fmaxf(pen - 0.05f, 0) * 0.4f;
    float ma = a.invM, mb = dyn ? b->invM : 0;
    if (push > 0)
    {
        float s = push / (ma + mb);
        st(a.p, ld(a.p) + n * (s * ma));
        if (dyn) st(b->p, ld(b->p) - n * (s * mb));
    }
    if (vn >= 0) return 0;
    float kn = ma + mb + dot(n, cross(InvIWorld(a, cross(ra, n)), ra));
    if (dyn) kn += dot(n, cross(InvIWorld(*b, cross(rb, n)), rb));
    float e = vn < -2.0f ? DebrisRest : 0.0f;
    float j = -(1 + e) * vn / kn;
    V3 J = n * j;
    // 摩擦 (クーロン): 接線の速さを止める向きに、法線の撃力 × μ まで
    V3 vt = vr - n * vn;
    float vtl = len(vt);
    if (vtl > 1e-4f)
    {
        V3 t = vt * (1.0f / vtl);
        float kt = ma + mb + dot(t, cross(InvIWorld(a, cross(ra, t)), ra));
        if (dyn) kt += dot(t, cross(InvIWorld(*b, cross(rb, t)), rb));
        float jt = fminf(vtl / kt, DebrisMu * j);
        J = J - t * jt;
    }
    st(a.v, ld(a.v) + J * ma);
    st(a.w, ld(a.w) + InvIWorld(a, cross(ra, J)));
    if (dyn)
    {
        st(b->v, ld(b->v) - J * mb);
        st(b->w, ld(b->w) - InvIWorld(*b, cross(rb, J)));
    }
    return -vn;
}

// 刻みの初めに控えた塊ごとの 8 つの角 (接触を調べるたびに回し直さない)
static V3 g_corner[MaxChunks][8];
// 塊ごとの控え: 軸に沿った囲いの箱 (最小 xyz・最大 xyz) と向きの 3 本の軸 (世界)。向きは動いた時と割った時だけ変わる
static float g_aabb[MaxChunks][6];
static V3 g_axis[MaxChunks][3];

// 塊の 8 つの角 (世界)
inline void Corners(const Chunk& c, V3* out)
{
    Q4 q = ldq(c.q);
    V3 p = ld(c.p);
    for (int i = 0; i < 8; i++)
        out[i] = p + rot(q, v3((i & 1) ? c.h[0] : -c.h[0], (i & 2) ? c.h[1] : -c.h[1], (i & 4) ? c.h[2] : -c.h[2]));
}

// 塊 i の角・囲いの箱・軸を控え直す
inline void CacheChunk(const Chunk& c, int i)
{
    V3* cs = g_corner[i];
    Corners(c, cs);
    float* b = g_aabb[i];
    b[0] = b[3] = cs[0].x; b[1] = b[4] = cs[0].y; b[2] = b[5] = cs[0].z;
    for (int k = 1; k < 8; k++)
    {
        b[0] = fminf(b[0], cs[k].x); b[1] = fminf(b[1], cs[k].y); b[2] = fminf(b[2], cs[k].z);
        b[3] = fmaxf(b[3], cs[k].x); b[4] = fmaxf(b[4], cs[k].y); b[5] = fmaxf(b[5], cs[k].z);
    }
    Q4 q = ldq(c.q);
    g_axis[i][0] = rot(q, v3(1, 0, 0)); g_axis[i][1] = rot(q, v3(0, 1, 0)); g_axis[i][2] = rot(q, v3(0, 0, 1));
}

// 点 x が塊 bi の中なら、出る向き (世界) と深さ (向きは控えた軸から・位置は今の値)
inline bool InChunkAt(const World* w, int bi, V3 x, V3& n, float& pen)
{
    const Chunk& b = w->chunk[bi];
    const V3* ax = g_axis[bi];
    V3 d = x - ld(b.p);
    float lx = dot(ax[0], d), ly = dot(ax[1], d), lz = dot(ax[2], d);
    float px = b.h[0] - fabsf(lx), py = b.h[1] - fabsf(ly), pz = b.h[2] - fabsf(lz);
    if (px <= 0 || py <= 0 || pz <= 0) return false;
    if (px <= py && px <= pz) { n = ax[0] * (lx > 0 ? 1.0f : -1.0f); pen = px; }
    else if (py <= pz) { n = ax[1] * (ly > 0 ? 1.0f : -1.0f); pen = py; }
    else { n = ax[2] * (lz > 0 ? 1.0f : -1.0f); pen = pz; }
    return true;
}

// 強く打った大きな塊を、一番長い軸で 2 つに割る (落ちるほど大小の欠片に砕けていく)。割れ目の面は瓦礫の色になる。
// 割れた 2 つは少し離れる向きに押し出す。枠が足りない・小さい塊は割らない
const float DebrisSplitSpeed = 9.0f, DebrisMinVol = 200.0f; // 実物の瓦礫は大小の欠片が混ざるので、打てば割れやすく小さくまで割る
void DebrisSplit(World* w, int ai, V3 at)
{
    if (w->chunkN >= ChunkCap(w) * 85 / 100 || w->splitN >= 3) return; // 割れて増えるのは枠の 85% まで (次に崩れる棟の分を残す)
    Chunk& a = w->chunk[ai];
    if (8 * a.h[0] * a.h[1] * a.h[2] < DebrisMinVol * 2) return;
    Shatter& sh = w->shatter[a.shatter];
    if (sh.splitLeft <= 0) return;
    sh.splitLeft--;
    int ax = a.h[0] >= a.h[1] && a.h[0] >= a.h[2] ? 0 : (a.h[1] >= a.h[2] ? 1 : 2);
    // 割る所は真ん中から少しずらす (同じ大きさに揃わない)
    float f = rr(w, 0.35f, 0.65f);
    float L = a.h[ax] * 2, l1 = L * f, l2 = L - l1;
    w->splitN++;
    int bi = w->chunkN++;
    Chunk& b = w->chunk[bi];
    b = a;
    // 割れた 2 つは形の種も別にする (同じ欠け方が並ばない)
    b.seed[0] ^= 0x5a; b.seed[1] += 0x3d; b.seed[2] ^= (uint8_t)bi;
    V3 axis = rot(ldq(a.q), v3(ax == 0 ? 1.0f : 0, ax == 1 ? 1.0f : 0, ax == 2 ? 1.0f : 0));
    // a は負の側 (長さ l1)・b は正の側 (長さ l2)
    float ca = -L * 0.5f + l1 * 0.5f, cb = L * 0.5f - l2 * 0.5f;
    st(a.p, ld(a.p) + axis * ca); st(b.p, ld(b.p) + axis * cb);
    // 窓の uv の元 (割れた時の姿勢での中心) も同じだけずらす。軸は割れた時の向き (yaw だけ) で測る
    V3 ax0 = ax == 1 ? v3(0, 1, 0) : (ax == 0 ? v3(a.rc, 0, a.rs) : v3(-a.rs, 0, a.rc));
    st(a.p0, ld(a.p0) + ax0 * ca); st(b.p0, ld(b.p0) + ax0 * cb);
    a.h[ax] = l1 * 0.5f; b.h[ax] = l2 * 0.5f;
    CacheChunk(a, ai); CacheChunk(b, bi);
    MarkChunks(w, ai, ai + 1); MarkChunks(w, bi, bi + 1);
    // 割れ目の面は外ではない (正の側の面 = a / 負の側の面 = b)
    a.faces &= (uint8_t)~(2 << (ax * 2)); b.faces &= (uint8_t)~(1 << (ax * 2));
    Chunk* both[2] = { &a, &b };
    for (Chunk* c : both)
    {
        float hx = c->h[0], hy = c->h[1], hz = c->h[2], vol = 8 * hx * hy * hz;
        c->invM = 1.0f / vol;
        c->invI[0] = 3.0f / (vol * (hy * hy + hz * hz));
        c->invI[1] = 3.0f / (vol * (hx * hx + hz * hz));
        c->invI[2] = 3.0f / (vol * (hx * hx + hy * hy));
        c->still = 0;
    }
    float kick = rr(w, 1.5f, 4.0f);
    st(a.v, ld(a.v) - axis * kick); st(b.v, ld(b.v) + axis * kick);
    st(b.w, ld(b.w) + v3(rr(w, -0.6f, 0.6f), rr(w, -0.6f, 0.6f), rr(w, -0.6f, 0.6f)));
    // 割れ目から粉と小さな欠片
    static const uint8_t d0[4] = { 78, 62, 60, 200 }, d1[4] = { 26, 20, 21, 0 };
    static const uint8_t r0[4] = { 70, 60, 60, 235 }, r1[4] = { 40, 34, 36, 200 };
    Emit(w, 7, at, v3(rr(w, -5, 5), rr(w, 1, 6), rr(w, -5, 5)), rr(w, 3.0f, 5.0f), rr(w, 6, 12), rr(w, 24, 40), 0.8f, d0, d1);
    for (int i = 0; i < 3; i++)
        Emit(w, 2, at, v3(rr(w, -9, 9), rr(w, 2, 12), rr(w, -9, 9)), rr(w, 1.0f, 2.2f), rr(w, 1.2f, 3.0f), rr(w, 1.2f, 3.0f), 0.2f, r0, r1);
}

// 塊 a と b の接触 (a は動く)。角が相手に入った所を撃力で返す。建っている b を強く打てば外す
void DebrisPair(World* w, int ai, int bi)
{
    Chunk& a = w->chunk[ai];
    Chunk& b = w->chunk[bi];
    // 囲いの箱が重ならなければ当たらない (球より細長い塊の隣を早く落とせる)
    const float* ba = g_aabb[ai];
    const float* bb = g_aabb[bi];
    if (ba[0] > bb[3] || bb[0] > ba[3] || ba[1] > bb[4] || bb[1] > ba[4] || ba[2] > bb[5] || bb[2] > ba[5]) return;
    const V3* ca = g_corner[ai];
    const V3* cb = g_corner[bi];
    float hit = 0; V3 hp = ld(a.p);
    for (int i = 0; i < 8; i++)
    {
        V3 n; float pen;
        // 相手の囲いの箱の外の角は中に入りえない (軸へ測る前に落とす)
        if (ca[i].x > bb[0] && ca[i].x < bb[3] && ca[i].y > bb[1] && ca[i].y < bb[4] && ca[i].z > bb[2] && ca[i].z < bb[5] && InChunkAt(w, bi, ca[i], n, pen)) { float v = DebrisImpulse(a, &b, ca[i], n, pen); if (v > hit) { hit = v; hp = ca[i]; } }
        if (cb[i].x > ba[0] && cb[i].x < ba[3] && cb[i].y > ba[1] && cb[i].y < ba[4] && cb[i].z > ba[2] && cb[i].z < ba[5] && InChunkAt(w, ai, cb[i], n, pen)) { float v = DebrisImpulse(a, &b, cb[i], n * -1.0f, pen); if (v > hit) { hit = v; hp = cb[i]; } }
    }
    if (hit > DebrisCrush && b.state == 0) { b.state = 1; b.unsup = 0; MarkChunks(w, bi, bi + 1); }
    if (hit > DebrisSplitSpeed)
    {
        V3 at = hp;
        bool bMoving = b.state == 1;
        DebrisSplit(w, ai, at);
        if (bMoving && hit > DebrisSplitSpeed * 1.3f) DebrisSplit(w, bi, at);
    }
    if (hit > 6.0f && rnd(w) < 0.25f)
    {
        static const uint8_t d0[4] = { 70, 55, 55, 190 }, d1[4] = { 24, 18, 19, 0 };
        Emit(w, 7, hp, v3(rr(w, -6, 6), rr(w, 1, 6), rr(w, -6, 6)), rr(w, 3.0f, 5.0f), rr(w, 8, 14), rr(w, 26, 46), 0.8f, d0, d1);
    }
}

// 地面や瓦礫を強く打った塊は、打った所に細かい欠片と鉄筋をまく (実物の瓦礫の大半は細かいかけらで、建物の中身が混ざる)。
// まいた欠片は初めから止まった塊として置く (物理を回さない・崩れ終わると棟の塊と一緒に瓦礫の網目へ移る)
static const uint8_t BitColors[][3] = {
    { 150, 146, 140 }, { 128, 124, 118 }, { 168, 162, 152 }, { 112, 108, 104 }, // コンクリート
    { 198, 190, 176 }, { 184, 160, 134 }, { 150, 166, 140 }, { 142, 152, 172 }, // 塗った漆喰と壁紙
    { 110, 72, 44 }, { 138, 98, 62 },                                           // 木 (床・家具)
    { 112, 36, 32 }, { 40, 56, 96 }, { 70, 70, 74 },                            // 布 (カーテン・ソファ・敷物)
    { 176, 172, 160 }, { 216, 212, 200 },                                       // タイルと紙
};
static void DebrisBits(World* w, int ai, V3 at, float k)
{
    Chunk& a = w->chunk[ai];
    if (a.shatter < 0 || a.shatter >= MaxShatters) return;
    Shatter& sh = w->shatter[a.shatter];
    // 細かい欠片は枠の 3/4 まで (棟そのものの塊の枠を食わない)
    if (sh.bld != a.bld || sh.bitsLeft <= 0 || w->chunkN > ChunkCap(w) * 3 / 4) return;
    int n = 1 + (int)(3.0f * k * w->fxScale);
    for (int i = 0; i < n && sh.bitsLeft > 0 && w->chunkN < ChunkCap(w); i++)
    {
        sh.bitsLeft--;
        int bi = w->chunkN++;
        Chunk& b = w->chunk[bi];
        memset(&b, 0, sizeof(b));
        bool rebar = rnd(w) < 0.22f;
        float s = rebar ? 0.0f : rr(w, 0.4f, 1.0f);
        if (rebar) { b.h[0] = rr(w, 0.09f, 0.14f); b.h[1] = b.h[0]; b.h[2] = rr(w, 1.4f, 3.2f); }
        else { b.h[0] = rr(w, 0.5f, 2.6f) * s + 0.35f; b.h[1] = rr(w, 0.25f, 1.0f) * s + 0.15f; b.h[2] = rr(w, 0.5f, 2.6f) * s + 0.35f; }
        // 瓦礫の山の上を打った時はその場に散り、地面を打った時は山の下に埋もれないよう棟の真ん中から外へこぼす
        bool onPile = at.y > a.ground + 3.0f;
        V3 out = norm(v3(at.x - sh.c[0], 0, at.z - sh.c[1]), v3(1, 0, 0));
        V3 side = v3(-out.z, 0, out.x);
        V3 p = onPile ? at + v3(rr(w, -5, 5), 0, rr(w, -5, 5)) : at + out * rr(w, 6.0f, 18.0f + 12.0f * k) + side * rr(w, -10.0f, 10.0f);
        float g = a.ground;
        // 打った所 (山の上) か外の道の地面に、半ば埋まって置く
        p.y = (onPile ? at.y : g) + b.h[1] * rr(w, -0.3f, 0.5f);
        st(b.p, p); st(b.p0, p);
        V3 ax = norm(v3(rr(w, -1, 1), rr(w, -1, 1) * (rebar ? 1.5f : 0.35f), rr(w, -1, 1)), v3(0, 1, 0));
        stq(b.q, qaxis(ax, rr(w, 0, 6.2831853f)));
        b.rc = 1; b.rs = 0;
        float vol = 8 * b.h[0] * b.h[1] * b.h[2];
        b.invM = 1.0f / vol; b.invI[0] = b.invI[1] = b.invI[2] = 1.0f / vol;
        b.vs = a.vs; b.ground = g;
        b.state = 2; b.still = 1; b.shatter = a.shatter; b.bld = a.bld; b.below = -1;
        b.nb[0] = b.nb[1] = b.nb[2] = b.nb[3] = -1;
        uint32_t hs = (uint32_t)(rnd(w) * 16777215.0f);
        b.seed[0] = (uint8_t)hs; b.seed[1] = (uint8_t)(hs >> 8); b.seed[2] = (uint8_t)(hs >> 16);
        if (rebar) { b.col[0] = 92; b.col[1] = 54; b.col[2] = 38; b.faces = 64 | 128 | 63; }
        else
        {
            // 半分ほどはコンクリート、残りは建物の中身
            int ci = rnd(w) < 0.5f ? (int)(rnd(w) * 4) : 4 + (int)(rnd(w) * 11);
            if (ci > 14) ci = 14;
            b.col[0] = BitColors[ci][0]; b.col[1] = BitColors[ci][1]; b.col[2] = BitColors[ci][2]; b.faces = 64;
        }
        b.col[3] = 255;
        CacheChunk(b, bi);
        MarkChunks(w, bi, bi + 1);
    }
}

// 塊が隣の棟を削る: 打った速さがこれより上の時だけ (載っているだけでは削らない)・削る量 (棟の耐久と同じ体積の目盛り × 速さ/10)・1 刻みの出来事の数
const float DebrisBldSpeed = 3.0f, DebrisBldDmg = 6.0f;
// 欠けた側へ倒れ込む横の速さ (欠けた所から落ちた高さの速さに掛ける)
const float DebrisLean = 0.22f;
const int DebrisBldEvMax = 8; // 出来事の枠 (128) を船の傷などと取り合うので少なめに

// 地面と隣のビル (崩れた棟の箱と消えた箱は除く)
void DebrisWorld(World* w, int ai)
{
    Chunk& a = w->chunk[ai];
    V3 cs[8]; Corners(a, cs);
    float hit = 0; V3 hp = ld(a.p);
    // 一番低い角が地面より十分上で、隣のビルの箱の高さも超えていれば何もしない
    for (int i = 0; i < 8; i++)
    {
        float pen = a.ground - cs[i].y;
        if (pen > 0) { float v = DebrisImpulse(a, nullptr, cs[i], v3(0, 1, 0), pen); if (v > hit) { hit = v; hp = cs[i]; } }
    }
    const CityCol* c = w->city;
    int nbBld = -1; float nbHit = 0; V3 nbP = hp;
    if (c)
    {
        float R = len(ld(a.h));
        // 角 cs は元の中心 o から R の所にある: 中心が箱から R より離れていれば、どの角も箱に入らない (少し余裕を足して丸めの分を逃がす)
        const V3 o = (cs[0] + cs[7]) * 0.5f;
        const float far = R * 1.001f + 0.05f;
        int i0, j0, i1, j1;
        if (a.p[1] - R < c->top && CityCells(c, a.p[0] - R, a.p[2] - R, a.p[0] + R, a.p[2] + R, i0, j0, i1, j1))
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    int cell = j * c->nx + i;
                    for (int t = c->start[cell]; t < c->start[cell + 1]; t++)
                    {
                        const CityBox& bx = c->box[c->item[t]];
                        if (bx.bld == a.bld || bx.bld == -2) continue;
                        if (bx.mx[1] < a.p[1] - R) continue;
                        float ox, oz; CityToBox(bx, o.x, o.z, ox, oz);
                        if (ox < bx.mn[0] - far || ox > bx.mx[0] + far || oz < bx.mn[2] - far || oz > bx.mx[2] + far || o.y < bx.mn[1] - far || o.y > bx.mx[1] + far) continue;
                        for (int q = 0; q < 8; q++)
                        {
                            float lx, lz; CityToBox(bx, cs[q].x, cs[q].z, lx, lz);
                            float pen[6] = { lx - bx.mn[0], bx.mx[0] - lx, cs[q].y - bx.mn[1], bx.mx[1] - cs[q].y, lz - bx.mn[2], bx.mx[2] - lz };
                            if (pen[0] <= 0 || pen[1] <= 0 || pen[2] <= 0 || pen[3] <= 0 || pen[4] <= 0 || pen[5] <= 0) continue;
                            int m = 0;
                            for (int f = 1; f < 6; f++) if (pen[f] < pen[m]) m = f;
                            if (m == 2) continue; // 箱の底から押し下げない
                            float nn[3] = { 0, 0, 0 }; nn[m >> 1] = (m & 1) ? 1.0f : -1.0f;
                            V3 n = v3(bx.rc * nn[0] - bx.rs * nn[2], nn[1], bx.rs * nn[0] + bx.rc * nn[2]);
                            float v = DebrisImpulse(a, nullptr, cs[q], n, pen[m]);
                            if (v > hit) { hit = v; hp = cs[q]; }
                            if (bx.bld >= 0 && v > nbHit) { nbHit = v; nbBld = bx.bld; nbP = cs[q]; }
                        }
                    }
                }
    }
    // 隣の棟を打った塊はその棟を削る (重さ × 打った速さ・崩れが隣へ広がる)。出来事は 1 刻みに決まった数まで
    if (nbBld >= 0 && nbHit > DebrisBldSpeed && w->debrisBldEv < DebrisBldEvMax)
    {
        float vol = 8 * a.h[0] * a.h[1] * a.h[2];
        Emit(w, EvBuilding, -1, nbBld, 0x80000, nbP, DebrisBldDmg * vol / 6000.0f * nbHit / 10.0f);
        w->debrisBldEv++;
    }
    // 地面を打った塊: 粉が噴き、大きく打てば音の出来事
    if (hit > 5.0f)
    {
        static const uint8_t d0[4] = { 72, 56, 56, 200 }, d1[4] = { 24, 18, 19, 0 };
        static const uint8_t r0[4] = { 70, 60, 60, 235 }, r1[4] = { 40, 34, 36, 200 };
        float vol = 8 * a.h[0] * a.h[1] * a.h[2];
        float k = clampf(hit / 20.0f, 0, 1) * clampf(vol / 3000.0f, 0.3f, 1.5f);
        int n = (int)(1 + 3 * k * w->fxScale);
        for (int i = 0; i < n; i++)
            Emit(w, 7, hp + v3(rr(w, -4, 4), 1, rr(w, -4, 4)), v3(rr(w, -14, 14), rr(w, 2, 10), rr(w, -14, 14)), rr(w, 3.5f, 6.0f), rr(w, 10, 18), rr(w, 40, 80), 0.75f, d0, d1);
        if (rnd(w) < 0.5f * k)
            Emit(w, 2, hp + v3(0, 2, 0), v3(rr(w, -10, 10), rr(w, 6, 16), rr(w, -10, 10)), rr(w, 1.2f, 2.4f), rr(w, 1.5f, 4.0f), rr(w, 1.5f, 4.0f), 0.2f, r0, r1);
        if (hit > 9.0f && w->rubbleT <= 0) { Emit(w, EvRubble, -1, a.bld, 0, hp, k); w->rubbleT = 0.12f; }
        if (hit > 7.0f) DebrisBits(w, ai, hp, k);
        if (hit > DebrisSplitSpeed) DebrisSplit(w, ai, hp);
    }
}

void StepDebris(World* w, float dt)
{
    if (w->chunkN == 0) return;
    w->debrisBldEv = 0;
    // 30 Hz で回す (60 Hz の刻みを 2 つ溜めて 1 回)
    w->debrisAcc += dt;
    if (w->debrisAcc < Step * 1.5f) return;
    // 崩れが全部終わった後は回さない (崩れの途中の棟・動く塊・下を失った建った塊のどれも無い)。
    // 止まった塊と建った塊は動かない当たりとして残るだけ
    bool live = false;
    for (int s = 0; s < MaxShatters && !live; s++) live = w->shatter[s].alive != 0;
    for (int i = 0; i < w->chunkN && !live; i++)
    {
        const Chunk& c = w->chunk[i];
        live = c.state == 1 || (c.state == 0 && c.below >= 0 && w->chunk[c.below].state != 0);
    }
    if (!live) { w->debrisAcc = 0; w->debrisMs = 0; return; }
    dt = w->debrisAcc;
    w->debrisAcc = 0;
    auto tStart = std::chrono::steady_clock::now();
    w->rubbleT -= dt;
    w->splitN = 0;
    // 撃たれた所を砕く (割れた次の刻み): 撃たれた層の撃った側と、上下の層の撃った側の一部
    for (int s = 0; s < MaxShatters; s++)
    {
        Shatter& sh = w->shatter[s];
        if (!sh.alive) continue;
        sh.age += dt;
        if (sh.started) continue;
        sh.started = 1;
        float ext = 1;
        for (int i = sh.c0; i < sh.c1; i++) ext = fmaxf(ext, fabsf((w->chunk[i].p[0] - sh.c[0]) * sh.dir[0] + (w->chunk[i].p[2] - sh.c[1]) * sh.dir[1]) + w->chunk[i].h[0]);
        static const uint8_t r0[4] = { 72, 62, 60, 235 }, r1[4] = { 40, 34, 36, 200 };
        for (int i = sh.c0; i < sh.c1; i++)
        {
            Chunk& c = w->chunk[i];
            float dy = fabsf(c.p[1] - sh.hit[1]) / sh.layerH;
            // 撃った人は -dir の側にいる: その側ほど負
            float side = ((c.p[0] - sh.c[0]) * sh.dir[0] + (c.p[2] - sh.c[1]) * sh.dir[1]) / ext;
            bool gone = (dy < 0.6f && side < 0.35f) || (dy < 1.6f && side < -0.2f && rnd(w) < 0.45f);
            if (!gone) continue;
            c.state = 3;
            MarkChunks(w, i, i + 1);
            V3 p = ld(c.p);
            FxExplode(w, p, 0.25f);
            int n = (int)(4 * w->fxScale) + 1;
            for (int k = 0; k < n; k++)
                Emit(w, 2, p + v3(rr(w, -c.h[0], c.h[0]), rr(w, -c.h[1], c.h[1]), rr(w, -c.h[2], c.h[2])),
                     v3(-sh.dir[0] * rr(w, 4, 18) + rr(w, -6, 6), rr(w, -2, 10), -sh.dir[1] * rr(w, 4, 18) + rr(w, -6, 6)),
                     rr(w, 1.5f, 3.0f), rr(w, 2.0f, 5.0f), rr(w, 2.0f, 5.0f), 0.2f, r0, r1);
        }
    }
    // 支え: 建っている塊は、下の塊が建っていれば (一番下は地面) 立ったまま。下を失っても横の 2 つ以上に支えられていれば
    // 少しの間 (0.15〜0.6 秒) は持ちこたえ、その後外れる
    for (int i = 0; i < w->chunkN; i++)
    {
        Chunk& c = w->chunk[i];
        if (c.state != 0) continue;
        bool sup = c.below < 0 || w->chunk[c.below].state == 0;
        if (sup) { c.unsup = 0; continue; }
        // 横の支え = 建っていて、自分も下に支えのある隣 (隣も宙に浮いているなら支えにならない = 上の塊は同じ刻みで一緒に外れる)
        int side = 0;
        for (int k = 0; k < 4; k++)
        {
            if (c.nb[k] < 0) continue;
            const Chunk& o = w->chunk[c.nb[k]];
            if (o.state == 0 && (o.below < 0 || w->chunk[o.below].state == 0)) side++;
        }
        c.unsup += dt;
        float hold = side >= 2 ? 0.15f + 0.45f * (float)((uint32_t)(i * 2654435761u) >> 8) / 16777216.0f : 0.0f;
        if (c.unsup > hold)
        {
            c.state = 1;
            MarkChunks(w, i, i + 1);
            // 外れる時の小さな揺れ (割れて離れる時のずれ)
            st(c.w, v3(rr(w, -0.15f, 0.15f), rr(w, -0.1f, 0.1f), rr(w, -0.15f, 0.15f)));
            // 撃たれて欠けた側 (撃った人の側) へ倒れ込む: 欠けた所より上の塊ほど、支えを失った側への横の速さを持って外れる
            // (木を切る時の受け口と同じ向き・崩れた塊が隣の棟へかかる)
            const Shatter& sh = w->shatter[c.shatter];
            float up = c.p[1] - sh.hit[1];
            if (sh.bld == c.bld && up > 0)
            {
                float vh = DebrisLean * sqrtf(2.0f * Gravity * up) * rr(w, 0.7f, 1.15f);
                st(c.v, v3(-sh.dir[0] * vh + rr(w, -0.15f, 0.15f) * vh, 0, -sh.dir[1] * vh + rr(w, -0.15f, 0.15f) * vh));
            }
        }
    }
    // 角を控える: 新しい塊と動く塊だけ (動かない塊の角は変わらない・割った塊は割った時に控え直す・動く塊は動いた後にも控え直す)
    for (int i = w->cornerN; i < w->chunkN; i++) CacheChunk(w->chunk[i], i);
    w->cornerN = w->chunkN;
    for (int i = 0; i < w->chunkN; i++) if (w->chunk[i].state == 1) CacheChunk(w->chunk[i], i);
    // 近くの塊の表 (升ごとの鎖)
    static int head[DebrisHash], next[MaxChunks], cell[MaxChunks][3]; // cell = 表に入れた時の升 (同じ鎖に入った別の升の塊を見分ける)
    for (int i = 0; i < DebrisHash; i++) head[i] = -1;
    auto key = [](int x, int y, int z) { return (int)(((uint32_t)x * 73856093u ^ (uint32_t)y * 19349663u ^ (uint32_t)z * 83492791u) % DebrisHash); };
    for (int i = 0; i < w->chunkN; i++)
    {
        Chunk& c = w->chunk[i];
        if (c.state == 3) continue;
        cell[i][0] = (int)floorf(c.p[0] / DebrisCell); cell[i][1] = (int)floorf(c.p[1] / DebrisCell); cell[i][2] = (int)floorf(c.p[2] / DebrisCell);
        int h = key(cell[i][0], cell[i][1], cell[i][2]);
        next[i] = head[h]; head[h] = i;
    }
    // 動く塊: 重力・接触・止まり
    for (int i = 0; i < w->chunkN; i++)
    {
        Chunk& a = w->chunk[i];
        if (a.state != 1) continue;
        MarkChunks(w, i, i + 1);
        st(a.v, ld(a.v) + v3(0, -Gravity * dt, 0));
        st(a.v, ld(a.v) * expf(-0.03f * dt));
        st(a.w, ld(a.w) * expf(-0.25f * dt));
        float sp = len(ld(a.v));
        if (sp > 90) st(a.v, ld(a.v) * (90 / sp));
        st(a.p, ld(a.p) + ld(a.v) * dt);
        V3 wv = ld(a.w);
        Q4 q = ldq(a.q);
        Q4 dq = qmul({ wv.x, wv.y, wv.z, 0 }, q);
        stq(a.q, qnorm({ q.x + dq.x * 0.5f * dt, q.y + dq.y * 0.5f * dt, q.z + dq.z * 0.5f * dt, q.w + dq.w * 0.5f * dt }));
        CacheChunk(a, i);
        int cx = (int)floorf(a.p[0] / DebrisCell), cy = (int)floorf(a.p[1] / DebrisCell), cz = (int)floorf(a.p[2] / DebrisCell);
        const int span = 1; // 升 40 > 塊 2 つ分の半径 (一番大きな塊の対角の半分は約 20)
        for (int z = cz - span; z <= cz + span; z++)
            for (int y = cy - span; y <= cy + span; y++)
                for (int x = cx - span; x <= cx + span; x++)
                    for (int j = head[key(x, y, z)]; j >= 0; j = next[j])
                    {
                        if (j == i) continue;
                        // 囲いの箱が重ならない塊 (ほとんど) を、塊の中身を読む前に落とす。a の箱は割れると変わるので毎回読む
                        const float* ba = g_aabb[i];
                        const float* bb = g_aabb[j];
                        if (ba[0] > bb[3] || bb[0] > ba[3] || ba[1] > bb[4] || bb[1] > ba[4] || ba[2] > bb[5] || bb[2] > ba[5]) continue;
                        Chunk& b = w->chunk[j];
                        // 動く塊どうしは片方 (番号の小さい方) からだけ見る
                        if (b.state == 1 && j < i) continue;
                        // まいた細かい欠片は落ちてくる塊を受け止めない (小さな欠片に大きな塊が引っかかって浮かない)
                        if (b.faces & 64) continue;
                        if (cell[j][0] != x || cell[j][1] != y || cell[j][2] != z) continue;
                        DebrisPair(w, i, j);
                    }
        DebrisWorld(w, i);
        if (a.p[1] < a.ground - 60) { a.state = 3; continue; }
        // 低く速さの小さい塊は止める (積もった山の小さな揺れを回し続けない)
        if (len(ld(a.v)) < 0.8f && len(ld(a.w)) < 0.4f) a.still += dt; else a.still = 0;
        if (a.still > 0.5f) { a.state = 2; st(a.v, v3(0, 0, 0)); st(a.w, v3(0, 0, 0)); }
    }
    w->debrisMs = std::chrono::duration<float, std::milli>(std::chrono::steady_clock::now() - tStart).count();
    // 全部の塊が止まった (または建ったまま) 崩れは終わり
    for (int s = 0; s < MaxShatters; s++)
    {
        Shatter& sh = w->shatter[s];
        if (!sh.alive || !sh.started || sh.age < 1.0f) continue;
        bool moving = false;
        for (int i = sh.c0; i < sh.c1 && !moving; i++) moving = w->chunk[i].state == 1;
        if (!moving) sh.alive = 0;
    }
}

// 燃えている所: 黒い煙が立ちのぼり、時々火の粉が散る
void StepBurns(World* w, float dt)
{
    static const uint8_t smoke0[4] = { 34, 28, 30, 200 }, smoke1[4] = { 10, 9, 10, 0 };
    static const uint8_t fire0[4] = { 255, 170, 70, 30 }, fire1[4] = { 180, 40, 10, 0 };
    static const uint8_t ember0[4] = { 255, 190, 90, 0 }, ember1[4] = { 255, 70, 20, 0 };
    for (int i = 0; i < MaxBurns; i++)
    {
        Burn& b = w->burn[i];
        if (!b.alive) continue;
        b.age += dt;
        if (b.life > 0 && b.age > b.life) { b.alive = 0; continue; }
        V3 p = ld(b.p), n = ld(b.n);
        bool nearCam = dot(p - ld(w->camP), p - ld(w->camP)) < 900.0f * 900.0f;
        if (rnd(w) < 5.0f * dt)
            Emit(w, 7, p + n * 3.0f + rdir(w) * 2.0f, n * rr(w, 3, 8) + v3(rr(w, -2, 2), rr(w, 10, 18), rr(w, -2, 2)), rr(w, 3.0f, 4.5f), rr(w, 7, 11), rr(w, 30, 46), 0.3f, smoke0, smoke1);
        if (nearCam && rnd(w) < 6.0f * dt)
            Emit(w, 8, p + n * 1.5f + rdir(w) * 2.5f, n * rr(w, 2, 5) + v3(0, rr(w, 4, 9), 0), rr(w, 0.3f, 0.6f), rr(w, 4, 7), rr(w, 2, 3), 1.0f, fire0, fire1);
        if (nearCam && rnd(w) < 2.0f * dt)
            Emit(w, 1, p + n * 2.0f, (n + rdir(w) * 0.6f + v3(0, 1, 0)) * rr(w, 12, 26), rr(w, 0.5f, 1.1f), 0.35f, 0.12f, 1.2f, ember0, ember1);
    }
}

// 燃えている車: 最初の 25 秒は炎と黒い煙、その後 50 秒かけて煙だけが細くなって収まる
void StepCarFires(World* w, float dt)
{
    static const uint8_t smoke0[4] = { 30, 25, 27, 200 }, smoke1[4] = { 9, 8, 9, 0 };
    static const uint8_t fire0[4] = { 255, 175, 75, 30 }, fire1[4] = { 190, 45, 10, 0 };
    for (int i = 0; i < MaxCarFires; i++)
    {
        CarFire& c = w->carFire[i];
        if (!c.alive) continue;
        c.age += dt;
        if (c.age > 75.0f) { c.alive = 0; continue; }
        V3 p = ld(c.p);
        float k = c.age < 25.0f ? 1.0f : 1.0f - (c.age - 25.0f) / 50.0f;
        bool nearCam = dot(p - ld(w->camP), p - ld(w->camP)) < 700.0f * 700.0f;
        if (rnd(w) < 4.0f * k * dt)
            Emit(w, 7, p + v3(rr(w, -1.5f, 1.5f), 1.5f, rr(w, -1.5f, 1.5f)), v3(rr(w, -1.5f, 1.5f), rr(w, 7, 13), rr(w, -1.5f, 1.5f)), rr(w, 3.0f, 4.5f), rr(w, 2.5f, 3.5f), rr(w, 16, 26) * (0.6f + 0.4f * k), 0.3f, smoke0, smoke1);
        if (nearCam && c.age < 25.0f && rnd(w) < 9.0f * dt)
            Emit(w, 8, p + v3(rr(w, -1.8f, 1.8f), rr(w, 0.5f, 1.5f), rr(w, -1.8f, 1.8f)), v3(0, rr(w, 3, 6), 0), rr(w, 0.3f, 0.55f), rr(w, 1.6f, 2.6f), rr(w, 0.8f, 1.4f), 1.0f, fire0, fire1);
    }
}

// 主砲の 1 斉射 (砲口の印 id 0 から全部同時に)。mine = 自分の画面で当たりを決める弾 (遠くの船の弾は見た目だけ = 0)
static void FireMain(World* w, Ship& s, int idx, V3 p, Q4 q, V3 v, V3 fwd, bool big, int mine)
{
    const float* P = w->prm;
    float size = big ? P[PChargeScale] : 1.0f;
    if (big) Jolt(s, v3(-P[PKickCharge], 0, 0)); // 太い弾の反動で機首が跳ね上がる
    const Model& m = w->model[s.model];
    int shots = 0;
    // 照準の線の上に船があれば、その距離へ集める (無ければ PConverge)。翼の先の 2 門が遠くの的の左右へ外れないように
    float range = P[PBoltSpeed] * P[PBoltLife];
    float best = 1e30f;
    for (int k = 0; k < w->shipN; k++)
    {
        const Ship& o = w->ship[k];
        if (k == idx || !o.alive) continue;
        V3 rel = ld(o.p) - p;
        float along = dot(rel, fwd);
        if (along < 10 || along > range) continue;
        if (len(rel - fwd * along) < w->model[o.model].bound && along < best) best = along;
    }
    float conv = best < 1e29f ? best : P[PConverge];
    Xf xf[MaxParts];
    PartXfs(w, s, xf);
    s.firePulse = 1;
    int muzN = 0;
    for (int i = 0; i < m.mkN; i++) if (m.mk[i].kind == MkMuzzle && m.mk[i].id == 0) muzN++;
    // 溜め撃ちの威力は砲口の数で割る (砲口の多い船ほど強くならない)
    float dmg = big ? P[PChargeDamage] / (float)(muzN > 0 ? muzN : 1) : P[PBoltDamage];
    s.mzAge = 0; s.mzBig = big ? 1.0f : 0.0f; s.mzSeed = w->rng;
    for (int i = 0; i < m.mkN; i++)
    {
        const Marker& mk = m.mk[i];
        if (mk.kind != MkMuzzle || mk.id != 0) continue;
        // 砲口が動く部品 (翼) に付いていれば、その動きの後の位置から撃つ
        V3 lp = ld(mk.p), ld_ = ld(mk.d);
        int pi = m.mkPart[i];
        if (pi >= 0 && pi < m.partN) { lp = rot(xf[pi].q, lp * xf[pi].s) + xf[pi].t; ld_ = rot(xf[pi].q, ld_); }
        V3 mp = p + rot(q, lp);
        // 砲口は離れて付いているので、照準の距離 (PConverge) の 1 点へ向けて撃つ
        V3 dir = conv > 1 ? norm(p + fwd * conv - mp, fwd) : norm(rot(q, ld_), fwd);
        V3 bv = dir * P[PBoltSpeed] + v;
        SpawnBolt(w, idx, mp, bv, P[PBoltLife], dmg, mine, 0, size);
        Emit(w, EvFire, idx, i, big ? 1 : 0, mp, 0);
        FxMuzzle(w, s.team, mp, dir, v, big);
        // 砲口の閃光が周りの船体を照らす (砲口の少し前・船と一緒に動く。船体の中に置くと外板を裏から照らして効かない)
        float bc[3]; BoltColor(w, s.team, big, bc);
        V3 llp = lp + ld_ * (big ? 3.0f : 1.5f);
        AddLight(w, p + rot(q, llp), big ? 70.0f : 40.0f, bc[0] * 1.8f, bc[1] * 1.8f, bc[2] * 1.8f, big ? 0.2f : 0.09f, idx, llp, 1000 + idx * MaxMarkers + i);
        shots++;
    }
    if (shots == 0)
    {
        SpawnBolt(w, idx, p + fwd * 2.0f, fwd * P[PBoltSpeed] + v, P[PBoltLife], dmg, mine, 0, size);
        Emit(w, EvFire, idx, -1, big ? 1 : 0, p, 0);
    }
}

// 撃つ (主砲の連射と溜め撃ち)。自分の船の刻みの最後に、動いた後の位置と向きで
static void StepGuns(World* w, Ship& s, int idx, const Input& in, V3 p, Q4 q, V3 v, V3 fwd, float dt)
{
    const float* P = w->prm;
    // 溜め: 撃たずにいると少し待ってから溜まる。満ちた所で押した最初の 1 発が溜め撃ち (同じ砲口から太い弾)。
    // 溜まり切る前に撃つと溜めは捨てる (連射を続けるか、手を止めて一撃を待つか)
    s.fireCd = s.fireCd > 0 ? s.fireCd - dt : 0;
    bool press = in.fire && !s.firePrev;
    s.firePrev = in.fire;
    if (!in.fire && s.uturnT <= 0)
    {
        if (s.chargeWait > 0) s.chargeWait -= dt;
        else if (s.charge < 1)
        {
            s.charge = P[PChargeTime] > 0 ? clampf(s.charge + dt / P[PChargeTime], 0, 1) : 1;
            if (s.charge >= 1) s.chargeBurst = 1;
        }
    }
    if (s.charge > 0) FxCharge(w, s, p, q, v, s.chargeBurst != 0);
    s.chargeBurst = 0;
    // 撃つ: 砲口の印 (id 0 = 主砲) から全部同時に
    if (in.fire && s.fireCd <= 0 && s.uturnT <= 0)
    {
        bool big = press && s.charge >= 1;
        s.fireCd = big ? P[PChargeRecover] : P[PBoltInterval];
        s.charge = 0;
        s.chargeWait = P[PChargeDelay];
        FireMain(w, s, idx, p, q, v, fwd, big, 1);
    }
}

// 根を張った形の刻み: 位置は動かず、左右 (世界の上の軸の周り) と上下 (上限まで) だけ回る。大きな物の重さとしてゆっくり回る
static void StepAnchored(World* w, Ship& s, int idx, const Input& in, float dt)
{
    const float* P = w->prm;
    float inPitch = clampf(in.pitch, -1, 1), inYaw = clampf(in.yaw, -1, 1);
    // 回り始めと止まりに重さを出す: 角速度の変わる速さに上限 (度/秒²)。0 なら上限なし
    float cap = P[PAnchorAccel] > 0 ? P[PAnchorAccel] * Deg * dt : 1e9f;
    float pv = approach(s.pitchV, inPitch * P[PAnchorPitch] * Deg, P[PTurnResp] * 0.4f, dt);
    float yv = approach(s.yawV, inYaw * P[PAnchorTurn] * Deg, P[PTurnResp] * 0.4f, dt);
    s.pitchV += clampf(pv - s.pitchV, -cap, cap);
    s.yawV += clampf(yv - s.yawV, -cap, cap);
    s.rollV = 0;
    s.anchorYaw += s.yawV * dt;
    if (s.anchorYaw > Pi) s.anchorYaw -= 2 * Pi; else if (s.anchorYaw < -Pi) s.anchorYaw += 2 * Pi;
    float up = P[PAnchorPitchMax] * Deg, down = P[PAnchorPitchDown] * Deg;
    s.anchorPitch = clampf(s.anchorPitch + s.pitchV * dt, -down, up);
    if (s.anchorPitch >= up - 1e-4f || s.anchorPitch <= -down + 1e-4f) s.pitchV = 0;
    Q4 q = qnorm(qmul(qaxis(v3(0, 1, 0), s.anchorYaw), qaxis(v3(1, 0, 0), -s.anchorPitch)));
    V3 v = ld(s.driveV), p = ld(s.p) + v * dt;
    st(s.p, p);
    s.speed = P[PCruise];
    s.dodgeT = s.uturnT = 0;
    s.bumpV[0] = s.bumpV[1] = s.bumpV[2] = 0;
    s.slipV[0] = s.slipV[1] = s.slipV[2] = 0;
    st(s.v, v); stq(s.q, q);
    StepGuns(w, s, idx, in, p, q, v, rot(q, v3(0, 0, 1)), dt);
}

// 落ちてくる塊が船に当たる: 船は押されて傷み、塊は跳ね返る。塊の動きは画面ごとに違うので、自分の画面の自分の船だけで当てる
// (傷は衝突と同じ出来事で、戦いの間は席の人が送る)
const float DebrisShipDmg = 14.0f;  // 塊 (26×26×14 ほど) が船へ 15 m/s で当たった時の傷
const float DebrisShipGap = 0.2f;   // 続けて傷むまでの間
static float g_debrisShipT[MaxShips];

static void DebrisShip(World* w, Ship& s, int idx, V3& p, Q4 q, V3 v, float dt)
{
    if (g_debrisShipT[idx] > 0) g_debrisShipT[idx] -= dt;
    if (w->chunkN == 0 || s.anchored) return;
    const Model& m = w->model[s.model];
    float R = m.bound;
    for (int i = 0; i < w->chunkN; i++)
    {
        Chunk& c = w->chunk[i];
        if (c.state != 1) continue;
        V3 cp = ld(c.p);
        float cr = len(ld(c.h));
        V3 dc = p - cp;
        if (dot(dc, dc) > (R + cr) * (R + cr)) continue;
        // 船の球ごとに塊の箱の一番近い所を測り、一番深い所を取る
        Q4 cq = ldq(c.q), ci = { -cq.x, -cq.y, -cq.z, cq.w };
        float deep = 0; V3 n = v3(0, 1, 0), hp = cp; int sec = 0xFF;
        for (int j = 0; j < m.sphN; j++)
        {
            V3 sc = p + rot(q, ld(m.sph[j].c));
            V3 l = rot(ci, sc - cp);
            V3 cl = v3(clampf(l.x, -c.h[0], c.h[0]), clampf(l.y, -c.h[1], c.h[1]), clampf(l.z, -c.h[2], c.h[2]));
            V3 d = l - cl;
            float dl = len(d), r = m.sph[j].r;
            if (dl >= r) continue;
            V3 nl = dl > 1e-3f ? d * (1.0f / dl) : norm(l, v3(0, 1, 0));
            float pen = r - dl;
            if (pen > deep) { deep = pen; n = rot(cq, nl); hp = cp + rot(cq, cl); sec = m.sph[j].sector >= 0 && m.sph[j].sector < 0xFF ? m.sph[j].sector : 0xFF; }
        }
        if (deep <= 0) continue;
        // n = 塊から船へ。重なりは船の側を押し出す
        p = p + n * deep;
        float approach = dot(ld(c.v) - v, n);
        if (approach <= 1.0f) continue;
        // 塊は船で跳ね返る (少しだけ)
        st(c.v, ld(c.v) - n * (approach * 1.2f));
        float vol = 8 * c.h[0] * c.h[1] * c.h[2];
        float mk = clampf(vol / 9500.0f, 0.3f, 2.5f), sk = clampf(approach / 15.0f, 0.2f, 2.0f);
        // 重い塊ほど船を押す (操作を奪いすぎないよう 30 まで)
        st(s.bumpV, ld(s.bumpV) + n * fminf(approach * 0.35f * mk, 30.0f));
        if (g_debrisShipT[idx] > 0) continue;
        g_debrisShipT[idx] = DebrisShipGap;
        float k = clampf(mk * sk * 0.5f, 0, 1);
        Jolt(s, v3(rnd(w) - 0.5f, rnd(w) - 0.5f, (rnd(w) - 0.5f) * 2.0f) * (5.0f * k));
        w->shake += w->prm[PShakeHurt] * (0.5f + 1.5f * k);
        FxScrape(w, hp, n, v, 0.5f + k);
        Emit(w, EvHit, -1, idx, sec, hp, DebrisShipDmg * mk * sk);
        Emit(w, EvScrape, idx, 0, 1, hp, k);
    }
}

// ---- 化物の体の当たり ----
// 体の面を小さな升に分け、面の通る升ごとに球を 1 つ置く。球は面の付いた部品と一緒に動くので、花びらが開いても閉じても、
// 見えている形にぶつかる (大きな球や円柱で包むと、離れて飛んでいる船まで弾かれる)
const float SolidCell = 10.0f;   // 升の大きさ (形のファイルの長さ)
const float SolidR = 5.0f;       // 球の半径
const float SolidReach = 260.0f; // 中心からこれより遠い所には置かない (後ろの大きな飾りと棺の編隊は体ではない)
const int MaxSolids = 9000;
const float BodyPushMax = 10.0f; // 1 刻みに押し出す量の上限 (深く重なっても船が飛ばない)
struct Solid { V3 c; };
struct SolidPart { int first, n; V3 c; float r; }; // 0 = 体・k = 部品 k-1。c と r = その部品の球を全部包む球
static Solid g_solid[MaxSolids];
static SolidPart g_solidPart[MaxParts + 1];
static int g_solidN;

static int BuildSolids(const uint8_t* verts, int stride, int vn, const uint32_t* idx, int inN)
{
    struct Slot { uint64_t key; V3 sum; int n; };
    const int Cap = 1 << 15;
    Slot* tab = (Slot*)calloc(Cap, sizeof(Slot));
    g_solidN = 0;
    memset(g_solidPart, 0, sizeof(g_solidPart));
    if (!tab) return 0;
    int used = 0;
    for (int i = 0; i + 2 < inN && used < MaxSolids; i += 3)
    {
        if (idx[i] >= (uint32_t)vn || idx[i + 1] >= (uint32_t)vn || idx[i + 2] >= (uint32_t)vn) continue;
        const uint8_t* rec = verts + (size_t)idx[i] * stride;
        int part = (int8_t)rec[23];
        if (part < 0 || part > MaxParts) continue;
        V3 t[3];
        for (int k = 0; k < 3; k++) { float f[3]; memcpy(f, verts + (size_t)idx[i + k] * stride, 12); t[k] = ld(f); }
        float e = fmaxf(len(t[0] - t[1]), fmaxf(len(t[1] - t[2]), len(t[2] - t[0])));
        int m = (int)ceilf(e / (SolidCell * 0.5f));
        m = m < 1 ? 1 : m > 24 ? 24 : m;
        for (int a = 0; a <= m; a++)
            for (int b = 0; a + b <= m; b++)
            {
                V3 p = (t[0] * (float)a + t[1] * (float)b + t[2] * (float)(m - a - b)) * (1.0f / m);
                if (dot(p, p) > SolidReach * SolidReach) continue;
                uint64_t cx = (uint64_t)((int)floorf(p.x / SolidCell) + 64), cy = (uint64_t)((int)floorf(p.y / SolidCell) + 64), cz = (uint64_t)((int)floorf(p.z / SolidCell) + 64);
                uint64_t key = ((uint64_t)part << 24 | cx << 16 | cy << 8 | cz) + 1;
                uint32_t h = (uint32_t)((key * 0x9E3779B97F4A7C15ull) >> 49);
                while (tab[h].n && tab[h].key != key) h = (h + 1) & (Cap - 1);
                if (!tab[h].n) { if (used >= MaxSolids) continue; used++; tab[h].key = key; }
                tab[h].sum = tab[h].sum + p;
                tab[h].n++;
            }
    }
    // 部品ごとに並べ、包む球を付ける
    for (int part = 0; part <= MaxParts; part++)
    {
        SolidPart& sp = g_solidPart[part];
        sp.first = g_solidN;
        V3 sum = v3(0, 0, 0);
        for (int h = 0; h < Cap; h++)
            if (tab[h].n && (int)((tab[h].key - 1) >> 24) == part) { V3 c = tab[h].sum * (1.0f / tab[h].n); g_solid[g_solidN++].c = c; sum = sum + c; sp.n++; }
        if (!sp.n) continue;
        sp.c = sum * (1.0f / sp.n);
        for (int i = 0; i < sp.n; i++) sp.r = fmaxf(sp.r, len(g_solid[sp.first + i].c - sp.c) + SolidR);
    }
    free(tab);
    return g_solidN;
}

// 船 (中心 p・包む半径 R・球 sc/sr を n 個) が、描いている化物 o の体に重なっているか。
// deep = 一番深い重なり・nOut = 体から船への向き・at = 触れた所
static bool BodyTouch(const World* w, const Ship& o, V3 p, float R, const V3* sc, const float* sr, int n, float& deep, V3& nOut, V3& at)
{
    const Model& m = w->model[o.model];
    float k = m.drawK > 0 ? m.drawK : 1.0f;
    V3 dp = ld(o.drawP), rel = p - dp;
    float far_ = SolidReach * k * 1.3f + R; // 部品の動きで外へ出る分
    if (g_solidN == 0 || dot(rel, rel) > far_ * far_) return false;
    Q4 dq = ldq(o.drawQ), di = { -dq.x, -dq.y, -dq.z, dq.w };
    V3 l = rot(di, rel);
    deep = 0;
    // 体の芯の中 (船の真ん中が入った): 一番近い外へ出す。芯は軸の上の球だけ (花びらの球は部品と一緒に動かない)
    for (int j = 0; j < m.sphN; j++)
    {
        if (m.sph[j].sector != 0 || fabsf(m.sph[j].c[0]) + fabsf(m.sph[j].c[1]) > k) continue;
        V3 d = l - ld(m.sph[j].c);
        float in = m.sph[j].r - len(d);
        if (in > deep) { deep = in; nOut = rot(dq, norm(d, v3(0, 1, 0))); at = p; }
    }
    if (deep > 0) return true;
    Xf xf[MaxParts];
    PartXfs(w, o, xf);
    V3 near_[256]; float nr[256]; int nn = 0;
    for (int pi = 0; pi <= m.partN && pi <= MaxParts; pi++)
    {
        const SolidPart& sp = g_solidPart[pi];
        if (!sp.n) continue;
        Xf x = { { 0, 0, 0, 1 }, { 0, 0, 0 }, 1.0f };
        if (pi > 0) x = xf[pi - 1];
        if (x.s < 0.01f) continue; // 縮めて隠した部品
        Q4 xi = { -x.q.x, -x.q.y, -x.q.z, x.q.w };
        V3 pl = rot(xi, l - x.t) * (1.0f / (x.s * k)); // 船を部品の、形のファイルの長さの座標へ
        float rl = R / (x.s * k);
        V3 dc = pl - sp.c;
        if (dot(dc, dc) > (sp.r + rl) * (sp.r + rl)) continue;
        float lim = (SolidR + rl) * (SolidR + rl);
        for (int i = 0; i < sp.n && nn < 256; i++)
        {
            V3 c = g_solid[sp.first + i].c, d = pl - c;
            if (dot(d, d) > lim) continue;
            near_[nn] = dp + rot(dq, rot(x.q, c * (k * x.s)) + x.t);
            nr[nn++] = SolidR * k * x.s;
        }
    }
    // 向きは重なりの深さで重みを付けた平均 (球の凸凹で跳ね返る向きが散らない)
    V3 sum = v3(0, 0, 0), hit = p;
    for (int i = 0; i < nn; i++)
        for (int j = 0; j < n; j++)
        {
            V3 d = sc[j] - near_[i];
            float r = nr[i] + sr[j], d2 = dot(d, d);
            if (d2 >= r * r) continue;
            float dl = sqrtf(d2), pen = r - dl;
            sum = sum + (dl > 1e-3f ? d * (1.0f / dl) : norm(rel, v3(0, 1, 0))) * pen;
            if (pen > deep) { deep = pen; hit = near_[i]; }
        }
    if (deep <= 0) return false;
    // 薄い花びらを挟んで両側から押された時は、触れた所から船の真ん中への向き
    nOut = norm(sum, v3(0, 1, 0));
    V3 c2 = norm(p - hit, norm(rel, v3(0, 1, 0)));
    if (dot(nOut, c2) < 0.1f) nOut = c2;
    at = hit;
    return true;
}

// 自分の船と化物の体: 見えている花びらや幹に触れた時だけ、触れた所から押し返す。
// 正面からは軽く跳ね返り、浅い角度は体に沿って滑る (傷は付かない。傷は噛みつき・柱・突進が決める)
static void BodyShip(World* w, Ship& s, int idx, V3& p, Q4& q, float dt)
{
    if (s.bodyT > 0) s.bodyT -= dt;
    if (s.bodyFxT > 0) s.bodyFxT -= dt;
    int bi = w->bodyShip - 1;
    if (bi < 0 || bi >= MaxShips || bi == idx || !w->ship[bi].alive) return;
    const Ship& o = w->ship[bi];
    const Model& m = w->model[s.model];
    const float* P = w->prm;
    float far_ = SolidReach * 1.3f * fmaxf(w->model[o.model].drawK, 1.0f) + m.bound;
    V3 rel = p - ld(o.drawP);
    if (dot(rel, rel) > far_ * far_) return;
    V3 sc[MaxSpheres]; float sr[MaxSpheres];
    for (int j = 0; j < m.sphN; j++) { sc[j] = p + rot(q, ld(m.sph[j].c)); sr[j] = m.sph[j].r; }
    float deep; V3 n, hp;
    if (!BodyTouch(w, o, p, m.bound, sc, sr, m.sphN, deep, n, hp)) return;
    bool fresh = s.bodyT <= 0, flung = s.ramT > 0 || s.strikeT > 0;
    s.bodyT = 0.25f;
    p = p + n * fminf(deep, BodyPushMax);
    V3 fwd = rot(q, v3(0, 0, 1)), bodyV = ld(o.v);
    V3 v = fwd * s.speed + ld(s.bumpV) + ld(s.slipV) - bodyV; // 突進してくる体から見た速さ
    float vn = dot(v, n);
    if (vn >= 0) return;
    float impact = -vn, k = clampf(impact / (P[PBoost] > 1 ? P[PBoost] : 1), 0, 1);
    float jn = (1.0f + (fresh ? P[PCrashBounce] : 0.0f)) * impact;
    V3 vt = v - n * vn;
    float vtl = len(vt);
    V3 J = n * jn;
    if (fresh && !flung && vtl > 1e-4f) J = J - vt * (fminf(P[PCrashFriction] * jn, vtl) / vtl);
    V3 v2 = v + J + bodyV;
    // 突進してくる体に押された船は、正面に張り付いたまま運ばれず横へこぼれる
    float bl = len(bodyV);
    if (bl > 100.0f)
    {
        V3 bd = bodyV * (1.0f / bl), out = rel - bd * dot(rel, bd);
        v2 = v2 + norm(out, rot(q, v3(1, 0, 0))) * (900.0f * dt);
    }
    s.speed = clampf(dot(v2, fwd), 0, s.speed);
    st(s.bumpV, v2 - fwd * s.speed);
    s.slipV[0] = s.slipV[1] = s.slipV[2] = 0;
    // 触れている間は機首が体に沿う向きへ回る (押しつけたまま止まらない)
    V3 tf = fwd - n * dot(fwd, n);
    if (!flung && dot(fwd, n) < 0)
    {
        if (dot(tf, tf) < 0.01f) tf = rot(q, v3(0, 1, 0)) - n * dot(rot(q, v3(0, 1, 0)), n);
        tf = norm(tf, fwd);
        float ang = acosf(clampf(dot(fwd, tf), -1, 1));
        if (ang > 1e-3f) q = qnorm(qmul(qaxis(norm(cross(fwd, tf), v3(0, 1, 0)), fminf(ang, P[PScrapeTurn] * Deg * dt)), q));
    }
    if (fresh && impact > 2.0f)
    {
        bool hard = impact > P[PCrashSpeed];
        Jolt(s, v3(rnd(w) - 0.5f, rnd(w) - 0.5f, (rnd(w) - 0.5f) * 2.0f) * (3.0f * k));
        w->shake += P[PShakeHit] * (0.5f + 2.5f * k);
        FxScrape(w, hp, n, v, k);
        Emit(w, EvScrape, idx, 0, hard ? 1 : 0, hp, hard ? k * 0.7f : k);
        s.bodyFxT = 0.2f;
    }
    else if (s.bodyFxT <= 0 && impact > 1.0f)
    {
        s.bodyFxT = 0.1f;
        FxScrape(w, hp, n, v, k * 0.5f);
        Emit(w, EvScrape, idx, 0, 0, hp, k);
    }
}

// 船とカメラの間に化物の花びらや幹があれば、その手前までカメラを寄せる (花びらの間を飛ぶと自分の船が隠れる)
static V3 BodyCamera(const World* w, V3 from, V3 cam)
{
    const float R = 5.0f, Near = 34.0f, StepL = 8.0f; // カメラの周りの余裕・これより船へ寄せない・調べる刻み
    int bi = w->bodyShip - 1;
    if (bi < 0 || bi >= MaxShips || !w->ship[bi].alive) return cam;
    const Ship& o = w->ship[bi];
    V3 d = cam - from, mid = (from + cam) * 0.5f, n, at;
    float L = len(d), r = L * 0.5f + R, deep;
    if (L <= Near || !BodyTouch(w, o, mid, r, &mid, &r, 1, deep, n, at)) return cam;
    d = d * (1.0f / L);
    for (float t = Near; t < L + StepL; t += StepL)
    {
        V3 c = from + d * fminf(t, L);
        if (BodyTouch(w, o, c, R, &c, &R, 1, deep, n, at)) return from + d * fmaxf(t - StepL, Near);
    }
    return cam;
}

// 花の真下は柱も噛みつきも届かないので、柱の届く角度より下にいる間だけ外へ流す (深いほど強く、縁では 0 = 弾かれた手応えは出さない)
static V3 UnderFlow(const World* w, V3 p)
{
    int bi = w->bodyShip - 1;
    if (bi < 0 || bi >= MaxShips || !w->ship[bi].alive || !w->ship[bi].anchored) return v3(0, 0, 0);
    V3 d = p - ld(w->ship[bi].p);
    float h = sqrtf(d.x * d.x + d.z * d.z);
    float below = atan2f(-d.y, h) / Deg - (w->prm[PAnchorPitchDown] + 8.0f);
    if (below <= 0) return v3(0, 0, 0);
    float u = clampf(below / 20.0f, 0, 1);
    float k = 120.0f * u * u * (3.0f - 2.0f * u) * clampf((620.0f - h) / 100.0f, 0, 1);
    return h > 1e-3f ? v3(d.x / h * k, 0, d.z / h * k) : v3(0, 0, k);
}

void StepLocal(World* w, Ship& s, int idx, const Input& in, float dt)
{
    if (s.anchored) { StepAnchored(w, s, idx, in, dt); return; }
    const float* P = w->prm;
    Q4 q = ldq(s.q);
    V3 p = ld(s.p);
    V3 fwd = rot(q, v3(0, 0, 1)), up = rot(q, v3(0, 1, 0)), right = rot(q, v3(1, 0, 0));

    float inPitch = clampf(in.pitch, -1, 1), inYaw = clampf(in.yaw, -1, 1), inRoll = clampf(in.roll, -1, 1);
    if (s.thrownT > 0) s.thrownT -= dt;
    if (s.ramT > 0) s.ramT -= dt;
    if (s.strikeT > 0)
    {
        s.strikeT -= dt;
        if (s.strikeT <= 0)
        {
            float k = fabsf(s.strikeK), side = s.strikeK >= 0 ? 1.0f : -1.0f;
            bool ram = s.ramNext != 0;
            s.ramNext = 0;
            // 突進: 推力が途切れ、体に押されていた速さごと飛ばす向きへ入れ替わる
            st(s.bumpV, ram ? ld(s.strikeV) : ld(s.bumpV) + ld(s.strikeV));
            if (ram) { s.ramT = P[PRamTime]; s.speed *= 0.2f; s.slipV[0] = s.slipV[1] = s.slipV[2] = 0; }
            Ragdoll(w, s, rot(Q4{ -q.x, -q.y, -q.z, q.w }, norm(ld(s.strikeV), v3(0, 0, 1))), P[PStrikeSpin] * k, ram ? P[PRamTime] : 0.35f);
            // 機首も本当に振られる (狙いが外れる)。舵を奪いすぎないよう 3 rad/s まで
            s.yawV = clampf(s.yawV + side * 1.5f * k, -3.0f, 3.0f);
            s.pitchV = clampf(s.pitchV + (rnd(w) - 0.5f) * 1.6f * k, -3.0f, 3.0f);
            s.stagger = fmaxf(P[PStrikeStagger] * k, s.ramT);
            s.thrownT = 1.2f + s.ramT;
            float ck = clampf(P[PShakeK], 0, 1) * P[PStrikeCam];
            V3 d = norm(ld(s.strikeV), v3(0, 0, 1));
            st(w->camKickV, ld(w->camKickV) + d * (150.0f * k * ck));
            w->camRollV += side * 1.5f * k * ck;
            w->camLoose = (ram ? 1.1f : 0.55f) * (ck > 0 ? 1.0f : 0.0f);
            w->camFov += 7.0f * k * ck;
            w->shake += 1.2f * k;
        }
    }
    if (s.stagger > 0)
    {
        // 吹き飛ばされた直後は舵が効きにくい (終わりの 0.2 秒で戻る)
        float a = 0.25f + 0.75f * clampf(1.0f - s.stagger / 0.2f, 0, 1);
        inPitch *= a; inYaw *= a; inRoll *= a;
        s.stagger -= dt;
    }
    // はね飛ばされた船は姿勢制御で水平へ戻る (上下を見失ったまま操縦を返さない)
    if (s.ramT > 0) inRoll = clampf(right.y * 1.5f + (up.y < 0 ? (right.y >= 0 ? 0.6f : -0.6f) : 0.0f), -1, 1);
    // 場の外に出たら中へ向けて自動で曲げる (操作は効かない)
    float distC = len(p);
    if (distC > P[PArena])
    {
        V3 toC = norm(p * -1.0f);
        float lx = dot(toC, right), ly = dot(toC, up), lz = dot(toC, fwd);
        float k = P[PArenaTurn];
        inYaw = clampf(lx * k + (lz < 0 ? (lx >= 0 ? 1.0f : -1.0f) : 0), -1, 1);
        inPitch = clampf(ly * k, -1, 1);
        inRoll = 0;
    }
    // 下限 (地面) に近づいたら機首を上げて引き起こす (近いほど操作より強く)
    if (P[PFloorY] > -1e5f && p.y < P[PFloorY] + P[PFloorMargin])
    {
        float k = clampf((P[PFloorY] + P[PFloorMargin] - p.y) / P[PFloorMargin], 0, 1);
        V3 want = norm(v3(fwd.x, 0, fwd.z) + v3(0, 0.7f, 0), v3(0, 1, 0));
        float lx = dot(want, right), ly = dot(want, up);
        inPitch = inPitch + (clampf(ly * 3.0f, -1, 1) - inPitch) * k;
        inYaw = inYaw + (clampf(lx * 3.0f, -1, 1) - inYaw) * k * 0.5f;
    }

    // 加速している間は曲がりにくい (速く飛ぶほど大回り = 逃げるか、回り込むかの選択)
    float boostN = P[PBoost] > P[PCruise] ? clampf((s.speed - P[PCruise]) / (P[PBoost] - P[PCruise]), 0, 1) : 0;
    float turnK = 1.0f + (P[PBoostTurn] - 1.0f) * boostN;
    s.pitchV = approach(s.pitchV, inPitch * P[PPitchRate] * turnK * Deg, P[PTurnResp], dt);
    s.yawV = approach(s.yawV, inYaw * P[PYawRate] * turnK * Deg, P[PTurnResp], dt);
    s.rollV = approach(s.rollV, inRoll * P[PRollRate] * Deg, P[PTurnResp], dt);

    s.uturnCd = s.uturnCd > 0 ? s.uturnCd - dt : 0;
    s.dodgeCd = s.dodgeCd > 0 ? s.dodgeCd - dt : 0;
    // 後ろに敵が付いている (近くて真後ろ寄り) か。付かれている時の回避は宙返りになり、追ってくる相手へ向き直る
    s.tailed = 0;
    for (int k = 0; k < w->shipN; k++)
    {
        const Ship& o = w->ship[k];
        if (k == idx || !o.alive || o.team == s.team) continue;
        V3 rel = ld(o.p) - p;
        float d = len(rel);
        if (d > 1e-3f && d < P[PTailDist] && dot(rel, fwd) < -P[PTailCone] * d) { s.tailed = 1; break; }
    }
    int wantUTurn = in.uturn;
    int wantDodge = in.dodge;
    if (wantDodge && s.tailed && s.uturnCd <= 0) { wantUTurn = 1; wantDodge = 0; }
    if (wantUTurn && s.uturnT <= 0 && s.uturnCd <= 0 && s.dodgeT <= 0)
    {
        s.uturnT = P[PUTurnTime];
        stq(s.uturnQ0, q);
        Emit(w, EvUTurn, idx, 0, 0, p, 0);
    }
    if (wantDodge && s.dodgeT <= 0 && s.dodgeCd <= 0 && s.uturnT <= 0)
    {
        s.dodgeT = P[PDodgeTime];
        // 吹き飛ばされている最中の横転は立て直し (舵が戻り、回りが収まる)
        s.stagger = 0; s.ragT = 0; st(s.ragW, ld(s.ragW) * 0.25f);
        s.ramT = 0; // 勢いも殺す (飛ばされる距離が縮む)
        s.dodgeDir = wantDodge > 0 ? 1 : -1;
        s.grazed = 0;
        s.dodgeCd = P[PDodgeCool];
        Emit(w, EvDodge, idx, s.dodgeDir, 0, p, 0);
    }

    if (s.uturnT > 0)
    {
        // 宙返りの半分で上へ回って向きを変え、残りで半ひねりして天地を戻す
        float T = P[PUTurnTime];
        s.uturnT -= dt;
        float u = clampf(1.0f - s.uturnT / T, 0, 1);
        float a = clampf(u / 0.7f, 0, 1), b = clampf((u - 0.7f) / 0.3f, 0, 1);
        a = a * a * (3 - 2 * a); b = b * b * (3 - 2 * b);
        Q4 q0 = ldq(s.uturnQ0);
        q = qmul(q0, qmul(qaxis(v3(1, 0, 0), -Pi * a), qaxis(v3(0, 0, 1), Pi * b)));
        if (s.uturnT <= 0) s.uturnCd = P[PUTurnCool];
        s.pitchV = s.yawV = s.rollV = 0;
    }
    else
    {
        q = qmul(q, qaxis(v3(1, 0, 0), -s.pitchV * dt));
        q = qmul(q, qaxis(v3(0, 1, 0), s.yawV * dt));
        q = qmul(q, qaxis(v3(0, 0, 1), -s.rollV * dt));
    }
    q = qnorm(q);
    V3 fwdOld = fwd;
    fwd = rot(q, v3(0, 0, 1)); right = rot(q, v3(1, 0, 0));

    // 横滑り: 曲がっても今までの速さはすぐには機首の向きへ揃わず、横の摩擦 (PGrip) で揃っていく。
    // 宙返りは向きを丸ごと入れ替える技なので滑りを持ち越さない
    V3 slip = ld(s.slipV);
    if (P[PGrip] > 0 && s.uturnT <= 0)
    {
        V3 carried = fwdOld * s.speed;
        slip = slip + (carried - fwd * dot(carried, fwd));
        slip = slip * expf(-P[PGrip] * dt);
        slip = slip - fwd * dot(slip, fwd);
    }
    else slip = v3(0, 0, 0);

    // 速さ: 加速と減速は同じ溜めを使い、離して少し待つと戻る
    float target = P[PCruise];
    bool using_ = false;
    if (s.boost > 0 && s.uturnT <= 0)
    {
        if (in.boost) { target = P[PBoost]; using_ = true; }
        else if (in.brake) { target = P[PBrake]; using_ = true; }
    }
    if (using_)
    {
        s.boost -= P[PBoostDrain] * dt;
        if (s.boost < 0) s.boost = 0;
        s.boostWait = P[PBoostDelay];
    }
    else if (s.boostWait > 0) s.boostWait -= dt;
    else s.boost = clampf(s.boost + P[PBoostRegen] * dt, 0, P[PBoostMax]);
    // 急に曲がると速さが落ちる (曲がりきってから戻る)
    {
        float pr = P[PPitchRate] * Deg, yr = P[PYawRate] * Deg;
        float tp = pr > 0 ? s.pitchV / pr : 0, ty = yr > 0 ? s.yawV / yr : 0;
        target *= 1.0f - P[PTurnBleed] * clampf(sqrtf(tp * tp + ty * ty), 0, 1);
    }
    s.speed = approach(s.speed, target, P[PSpeedResp], dt);

    V3 v = fwd * s.speed + slip;
    if (s.dodgeT > 0)
    {
        float T = P[PDodgeTime];
        float u = 1.0f - s.dodgeT / T;
        float shape = sinf(u * Pi) * (Pi * 0.5f); // 横へずれる量の時間微分 (合計で PDodgeSide)
        v = v + right * ((float)s.dodgeDir * P[PDodgeSide] / T * shape);
        s.dodgeT -= dt;
    }
    // ぶつかって跳ね返る速さ (すぐ減る)
    V3 bump = ld(s.bumpV);
    v = v + bump;
    st(s.bumpV, bump * expf(-(s.ramT > 0 ? P[PRamDrag] : 5.0f) * dt));
    st(s.slipV, slip);
    // 化物の力の風: 船を流し、乱れで機体を揺さぶる。速さ (s.speed) へは入れない = 壁への当たりの強さと傷みは風で増えない。
    // 動きの速さ (s.v) には入る (遠くの画面の先読みと弾の初速は実際の動きに合わせる)
    if (w->wx[11] > 0)
    {
        V3 wv = WindAt(w, p);
        v = v + wv;
        float cr = P[PCruise] > 1 ? P[PCruise] : 1;
        float bf = w->wx[9] * clampf(len(wv) / cr, 0, 1);
        if (bf > 0)
        {
            float t = (float)fmod(w->time, 3600.0) + idx * 1.7f;
            s.rollV += bf * 0.35f * (sinf(t * 2.7f) + 0.6f * sinf(t * 6.1f + 1.3f)) * dt * 9.0f;
            s.pitchV += bf * 0.15f * (sinf(t * 3.3f + 0.4f) + 0.5f * sinf(t * 7.9f + 2.1f)) * dt * 9.0f;
        }
    }
    if (w->bodyShip) v = v + UnderFlow(w, p);
    p = p + v * dt;
    if (w->bodyShip) BodyShip(w, s, idx, p, q, dt);
    if (w->city) CityShip(w, s, idx, p, q, dt);
    DebrisShip(w, s, idx, p, q, v, dt);
    // 下限 (街の地面のすぐ上) を抜けない
    if (P[PFloorY] > -1e5f && p.y < P[PFloorY]) p.y = P[PFloorY];
    st(s.p, p); st(s.v, v); stq(s.q, q);

    StepGuns(w, s, idx, in, p, q, v, fwd, dt);
}

// 遠くの船: now - 遅れ の時刻を補間 (位置は速さ付きのエルミート・向きは球面補間)。列が切れたら外挿
void PoseRemote(World* w, Ship& s, double now)
{
    if (s.snapN == 0) return;
    double t = now - w->prm[PInterpDelay];
    int n = s.snapN;
    const Snap* a = nullptr; const Snap* b = nullptr;
    for (int i = 0; i + 1 < n; i++)
        if (s.snap[i].t <= t && t <= s.snap[i + 1].t) { a = &s.snap[i]; b = &s.snap[i + 1]; break; }
    if (a)
    {
        float span = (float)(b->t - a->t);
        float u = span > 1e-5f ? (float)((t - a->t) / span) : 1.0f;
        float u2 = u * u, u3 = u2 * u;
        float h00 = 2 * u3 - 3 * u2 + 1, h10 = u3 - 2 * u2 + u, h01 = -2 * u3 + 3 * u2, h11 = u3 - u2;
        V3 p = ld(a->p) * h00 + ld(a->v) * (h10 * span) + ld(b->p) * h01 + ld(b->v) * (h11 * span);
        st(s.p, p);
        st(s.v, lerp(ld(a->v), ld(b->v), u));
        stq(s.q, qslerp(ldq(a->q), ldq(b->q), u));
        return;
    }
    const Snap& last = s.snap[n - 1];
    if (t < s.snap[0].t)
    {
        st(s.p, ld(s.snap[0].p)); st(s.v, ld(s.snap[0].v)); stq(s.q, ldq(s.snap[0].q));
        return;
    }
    float ex = (float)(t - last.t);
    if (ex > w->prm[PExtrapMax]) ex = w->prm[PExtrapMax];
    st(s.p, ld(last.p) + ld(last.v) * ex);
    st(s.v, ld(last.v));
    stq(s.q, ldq(last.q));
}

// 線分 a→b と球の最初の交点の割合 (無ければ -1)
float SegSphere(V3 a, V3 b, V3 c, float r)
{
    V3 d = b - a, m = a - c;
    float A = dot(d, d);
    if (A < 1e-10f) return dot(m, m) <= r * r ? 0.0f : -1.0f;
    float B = dot(m, d), C = dot(m, m) - r * r;
    if (C <= 0) return 0.0f;
    float disc = B * B - A * C;
    if (disc < 0) return -1.0f;
    float t = (-B - sqrtf(disc)) / A;
    return (t >= 0 && t <= 1) ? t : -1.0f;
}

const float WhizDist = 48.0f; // 弾の風切りが聞こえる距離
void StepBolts(World* w, int local, float dt)
{
    for (int i = 0; i < MaxBolts; i++)
    {
        Bolt& b = w->bolt[i];
        if (!b.alive) continue;
        V3 a = ld(b.p), e = a + ld(b.v) * dt;
        float best = 2.0f; int hitShip = -1, hitSector = -1;
        // 他の船の弾が聞く所のすぐ脇を抜けた (一番近づく点をこの刻みでまたいだ時に 1 回だけ)
        if (w->earOn && !b.whiz && b.kind == 0 && b.owner != local)
        {
            V3 ear = ld(w->ear), bd = e - a;
            float bl = dot(bd, bd);
            float bt = bl > 1e-8f ? dot(ear - a, bd) / bl : -1.0f;
            if (bt >= 0 && bt < 1)
            {
                V3 cp = a + bd * bt;
                float r2 = dot(cp - ear, cp - ear);
                b.whiz = 1;
                if (r2 < WhizDist * WhizDist) Emit(w, EvWhiz, b.owner, 0, 0, cp, sqrtf(r2));
            }
        }
        for (int k = 0; k < w->shipN && b.kind == 0; k++)
        {
            Ship& s = w->ship[k];
            if (!s.alive || k == b.owner) continue;
            const Model& m = w->model[s.model];
            // 根を張った大きな形は、見えている体 (のけぞり・突き出し・震え込みの描く姿) で当てる。腕が長く、向きの値の体とは大きくずれる
            V3 sp = s.anchored ? ld(s.drawP) : ld(s.p);
            if (s.dodgeT > 0)
            {
                // 横転の回避の間は弾を弾く。敵の弾がすぐ横を抜けたら溜めが満ちる (1 回の回避で 1 度だけ)
                bool foe = b.owner < 0 || b.owner >= w->shipN || w->ship[b.owner].team != s.team;
                if (foe && !s.grazed && SegSphere(a, e, sp, m.bound + w->prm[PGrazeDist]) >= 0)
                {
                    s.grazed = 1;
                    s.charge = 1; s.chargeWait = 0; s.chargeBurst = 1;
                    V3 gp = lerp(a, e, 0.5f);
                    Emit(w, EvGraze, k, b.owner, 0, gp, 0);
                    FxGraze(w, gp, ld(b.v), ld(s.v));
                    if (k == local) w->shake += w->prm[PShakeHit];
                }
                continue;
            }
            float br = (b.size - 1.0f) * w->prm[PBoltWidth]; // 太い弾は当たりも太い
            if (SegSphere(a, e, sp, m.bound + br) < 0) continue;
            Q4 sq = s.anchored ? ldq(s.drawQ) : ldq(s.q);
            for (int j = 0; j < m.sphN; j++)
            {
                V3 c = sp + rot(sq, ld(m.sph[j].c));
                float t = SegSphere(a, e, c, m.sph[j].r + br);
                if (t >= 0 && t < best) { best = t; hitShip = k; hitSector = m.sph[j].sector; }
            }
        }
        // 地面 (街の場面だけ): 道路や車に当たって止まる
        // 川の上は路面の高さを抜けて、下の水面で止まる
        float tg = 2.0f;
        float gy = w->prm[PGroundY];
        bool wetHit = false;
        if (gy > -1e5f)
        {
            if (a.y > gy && e.y <= gy)
            {
                float t = (a.y - gy) / (a.y - e.y);
                V3 p = lerp(a, e, t);
                if (!CityWet(w->city, p.x, p.z)) tg = t;
            }
            float wy = w->city && w->city->wet ? gy - w->city->wetDip : -1e30f;
            if (tg > 1.0f && a.y > wy && e.y <= wy)
            {
                float t = (a.y - wy) / (a.y - e.y);
                V3 p = lerp(a, e, t);
                // 川の上で路面の高さを抜けた弾が、水面の高さに届く前に岸の下へ入った: 護岸に当たったとして岸の縁で止める
                // (止めないと地面の下を寿命まで飛ぶ)
                if (CityWet(w->city, p.x, p.z)) { tg = t; wetHit = true; gy = wy; }
                else tg = t;
            }
            // 川の谷の中 (路面より低く水面より高い) を横へ飛んで岸の下へ入った弾も、護岸に当たったとして止める
            if (tg > 1.0f && w->city && w->city->wet && a.y <= gy && e.y > wy && !CityWet(w->city, e.x, e.z)) tg = 1.0f;
        }
        // ビル: 船より手前で当たれば弾はそこで止まり、当たった棟が削れる
        if (w->city)
        {
            int cb = -1; V3 cn;
            float br = (b.size - 1.0f) * w->prm[PBoltWidth];
            float t = CitySeg(w->city, a, e, br, &cb, &cn);
            if (t >= 0 && t < best && t <= tg)
            {
                V3 hp = lerp(a, e, t);
                FxHit(w, hp, ld(b.v));
                if (b.size > 1.5f) FxExplode(w, hp, 0.35f);
                int bld = w->city->box[cb].bld;
                // 普段の弾は棟を少しだけ削る (撃ち合いで自分の盾がすぐ消えない)・溜め撃ちはそのまま
                if (bld >= 0 && b.kind == 0) Emit(w, EvBuilding, b.owner, bld, b.mine ? 0x10000 : 0, hp, b.dmg * (b.size > 1.5f ? 1.0f : w->prm[PBoltBldMul]));
                b.alive = 0;
                continue;
            }
        }
        if (tg <= 1.0f && tg < best)
        {
            V3 hp = lerp(a, e, tg);
            hp.y = gy + 0.05f;
            if (wetHit) FxWater(w, hp, ld(b.v), b.size > 1.5f);
            else
            {
                FxGround(w, hp, ld(b.v));
                if (b.size > 1.5f) FxExplode(w, hp, 0.35f);
            }
            if (b.kind == 0) Emit(w, EvGround, b.owner, 0, (b.mine ? 0x10000 : 0) | (b.size > 1.5f ? 1 : 0) | (wetHit ? 2 : 0), hp, b.dmg);
            b.alive = 0;
            continue;
        }
        if (hitShip >= 0)
        {
            V3 hp = lerp(a, e, best);
            Emit(w, EvHit, b.owner, hitShip, (hitSector < 0 ? 0 : hitSector) | (b.mine ? 0x10000 : 0), hp, b.dmg); // 区画の無い球 (-1) で印のビットが立たないように
            FxHit(w, hp, ld(b.v));
            if (b.size > 1.5f) FxExplode(w, hp, 0.35f);
            AddScar(w, w->ship[hitShip], hp, 1.6f + b.size * 0.9f);
            if (w->ship[hitShip].model != 1)
            {
                // 弾に削られた塗装と外板の小さな欠片が、弾の来た側へ跳ねて回りながら散る
                Ship& cs = w->ship[hitShip];
                V3 back = norm(ld(b.v) * -1.0f), sv = ld(cs.v);
                int chips = b.size > 1.5f ? 4 : 2;
                for (int i = 0; i < chips; i++)
                {
                    const uint8_t *c0, *c1; int dk = DebColor(w, cs.model, c0, c1);
                    float sz = rr(w, 0.25f, 0.6f);
                    Emit(w, dk, hp, sv * 0.7f + norm(back + rdir(w) * 0.8f) * rr(w, 14, 38), rr(w, 0.9f, 1.6f), sz, sz * 0.85f, 0.4f, c0, c1);
                }
            }
            {
                // 当たった所と弾の向きから回りの揺れ (撃たれた船が当たった側から押される)
                Ship& hs = w->ship[hitShip];
                Q4 hq = ldq(hs.q), inv = { -hq.x, -hq.y, -hq.z, hq.w };
                float bd = w->model[hs.model].bound;
                V3 r = rot(inv, hp - ld(hs.p)) * (bd > 1e-3f ? 1.0f / bd : 1.0f);
                V3 f = rot(inv, norm(ld(b.v)));
                Jolt(hs, cross(r, f) * (w->prm[PJoltHit] * b.size));
                V3 kv = ld(hs.knockV) + norm(ld(b.v)) * (w->prm[PKnock] * b.size);
                st(hs.knockV, kv);
            }
            if (hitShip == local) w->shake += w->prm[PShakeHurt];
            else if (b.owner == local) w->shake += w->prm[PShakeHit];
            b.alive = 0;
            continue;
        }
        st(b.p, e);
        b.age += dt;
        if (b.age >= b.life)
        {
            b.alive = 0;
            if (b.kind == 1) FxRock(w, e, norm(ld(b.v)));
        }
    }
}

void Camera(World* w, int local, float dt)
{
    const float* P = w->prm;
    int idx = local >= 0 ? local : 0;
    if (idx >= w->shipN) return;
    Ship& s = w->ship[idx];
    Q4 q = ldq(s.q);
    V3 p = ld(s.drawP); // 描く位置 (刻みの余りを含む) に合わせないと船がカメラに対して揺れる
    V3 fwd = rot(q, v3(0, 0, 1)), up = rot(q, v3(0, 1, 0)), right = rot(q, v3(1, 0, 0));
    // カメラの台が向かう先。宙返りの間は始めの天地を保ったまま横へ回り込み (真上や真下を通らない)、
    // 終わりの向き (始めの逆向き・天地は同じ) へつなぐ。少し引いて輪の全体を見せる
    V3 tf = fwd, tu = up;
    // 大きな形 (化物) はスケルドとの大きさの比で引く (カメラが体の中に入らないように)
    float sizeK = (s.model > 0 && s.model < MaxModels && w->model[0].bound > 1.0f) ? w->model[s.model].bound / w->model[0].bound : 1.0f;
    if (sizeK < 1.0f) sizeK = 1.0f;
    float distK = sizeK;
    if (s.uturnT > 0 && P[PUTurnTime] > 0)
    {
        float u = clampf(1.0f - s.uturnT / P[PUTurnTime], 0, 1);
        float e = u * u * (3 - 2 * u);
        Q4 q0 = ldq(s.uturnQ0);
        V3 u0 = rot(q0, v3(0, 1, 0));
        tf = rot(qaxis(u0, Pi * e), rot(q0, v3(0, 0, 1)));
        tu = u0;
        distK = sizeK * (1.0f + P[PUTurnCamBack] * sinf(u * Pi));
    }
    else if (P[PCamTilt] < 0.999f)
    {
        // 地平線を水平に保つ (横転しても画面が回らない)。機首が真上/真下に近いと水平の上向きが決まらないので船の上向きへ戻す
        V3 wu = v3(0, 1, 0) - tf * tf.y;
        float wl = sqrtf(dot(wu, wu));
        if (wl > 1e-3f)
        {
            wu = wu * (1.0f / wl);
            float t = clampf(P[PCamTilt], 0, 1), fade = clampf((wl - 0.15f) / 0.25f, 0, 1);
            float mix = 1.0f - (1.0f - t) * fade; // 船の上向きを使う割合 (真上/真下の近くでは 1 へ)
            tu = norm(lerp(wu, tu, mix), tu);
        }
    }
    V3 cf = ld(w->camF), cu = ld(w->camU);
    if (!w->camInit) { cf = tf; cu = tu; }
    else
    {
        // 台の向きは船の向きを遅れて追う (曲がると船の横顔と傾きが見える)
        float k = 1.0f - expf(-P[PCamTurn] * dt);
        cf = norm(lerp(cf, tf, k), tf);
        cu = norm(lerp(cu, tu, k), tu);
    }
    st(w->camF, cf); st(w->camU, cu);
    // 化物 (前を向いた花) は蕾の先と開いた花びらの向こうに近くの船が隠れるので、高い所から見下ろす
    // (間近 180 の船を見る線が蕾の先の上を通る高さ)。開くと花びらが広がるので開きに合わせてさらに上がる
    float jawK = s.model > 0 ? clampf(s.aux[AxHatch], 0, 1) : 0.0f;
    // 根を張った形は街の上にそびえるので、見下ろさずに肩越しの低い所から前を見る (高くすると狙う先の低い船が冠に隠れる)
    // 船 (形 0): 少し引いて高い所から見下ろし、注視点を遠くへ送る。真後ろの低い所からだと、自分の船が画面の真ん中で
    // 照準と狙う相手 (化物の顔 = 弱点と技の予告) を隠す。船は画面の下 1/3 に収まり、照準はその上に出る
    const float ShipUp = 1.71f, ShipBack = 1.23f, ShipLook = 1.58f;
    float heightK = distK * (s.anchored ? 3.9f + 1.2f * jawK : (s.model > 0 ? 6.0f + 2.0f * jawK : ShipUp));
    float backK = distK * (s.anchored ? 1.55f : (s.model > 0 ? 1.0f : ShipBack));
    // 根を張った形: カメラの台は左右の向きにだけ付き、上下は狙いの一部 (anchorCam) だけ回す。地平線は水平のまま。
    // 体の前と上に全部付くと、仰げば巣より下 (街の中) へ、俯けば真上へ回り込み、どちらも化物が下を向いた絵になる
    V3 ou = cu, of = cf;
    if (s.anchored && P[PAnchorCam] < 0.999f)
    {
        V3 hf = norm(v3(cf.x, 0, cf.z), v3(0, 0, 1)), wu = v3(0, 1, 0);
        float a = asinf(clampf(cf.y, -1, 1)) * clampf(P[PAnchorCam], 0, 1);
        of = hf * cosf(a) + wu * sinf(a);
        ou = wu * cosf(a) - hf * sinf(a);
    }
    V3 want = p - of * (P[PCamDist] * backK) + ou * (P[PCamHeight] * heightK);
    // 根を張った化物が光の柱を溜めて吐く間、カメラを斜め後ろへ回り込ませて少し下げる: 真後ろからだと自分の柱は軸に沿って覗く
    // 細い筋にしか見えないので、柱が街を渡っていく長さと、反動で吹き倒される花びらが見える角度へ寄せる。
    // 溜めのたびに左右を替える。画面の揺れを切る設定 (shakeK = 0) では回り込まない
    float lookK = s.model == 0 ? ShipLook : 1.0f;
    if (s.anchored && s.model == 1)
    {
        float v = s.abyssV, c = clampf(v / 0.3f, 0, 1), e = clampf((v - 0.3f) / 0.7f, 0, 1);
        float tgt = s.abyssPeak > 0.001f ? clampf(e / s.abyssPeak, 0, 1) : c;
        w->camSide = approach(w->camSide, tgt * (float)(s.chargeSide >= 0 ? 1 : -1), 2.5f, dt);
        float k = w->camSide * clampf(P[PShakeK], 0, 1);
        V3 hr = norm(cross(v3(0, 1, 0), of), right);
        want = want + hr * (k * 0.6f * P[PCamDist] * backK) - ou * (fabsf(k) * 0.28f * P[PCamHeight] * heightK);
        lookK = 1.0f + 1.7f * fabsf(k); // 注視点を遠くへ送って、照準の先を画面の真ん中の近くに保つ
    }
    else w->camSide = 0;
    V3 cp = ld(w->camP);
    if (!w->camInit) { cp = want; w->camInit = 1; w->camFov = P[PFov]; }
    else
    {
        // 吹き飛ばされた直後はカメラが置いていかれ、船が画面の中を飛んでいく
        float loose = clampf(w->camLoose / 0.55f, 0, 1);
        cp = lerp(cp, want, 1.0f - expf(-P[PCamLag] * (1.0f - 0.8f * loose) * dt));
        // 突進にはね飛ばされた船は速いので、置いていかれても船の姿が読める距離までにする
        if (loose > 0 || s.ramT > 0)
        {
            V3 gap = cp - want;
            float gl = len(gap), gm = P[PCamDist] * 1.5f;
            if (gl > gm) cp = want + gap * (gm / gl);
            // 手前へ飛んできた船がカメラを突き抜けない
            V3 sep = cp - p;
            float sl = len(sep), sm = P[PCamDist] * 0.9f;
            if (sl < sm) cp = p + norm(sep, want - p) * sm;
        }
    }
    if (w->camLoose > 0) w->camLoose -= dt;
    for (int k = 0; k < 3; k++) Spring(w->camKick[k], w->camKickV[k], 0, 9.0f, 0.5f, dt);
    Spring(w->camRoll, w->camRollV, 0, 7.0f, 0.45f, dt);
    if (w->city && !s.anchored) // 根を張った形のカメラは巣の上 (ビルより高い) にあり、押し込むと冠の中へ入る
    {
        V3 from = p + cu * 4.0f;
        float t = CitySeg(w->city, from, cp, 3.0f, nullptr, nullptr);
        if (t >= 0) cp = lerp(from, cp, fmaxf(t - 0.04f, 0.05f));
        if (P[PFloorY] > -1e5f && cp.y < P[PFloorY] - 10.0f) cp.y = P[PFloorY] - 10.0f;
    }
    if (w->bodyShip && !s.anchored) cp = BodyCamera(w, p + cu * 4.0f, cp);
    // 曲がる向きへ注視点を少しずらす (狙う先を見せる)
    float steerX = s.sig[SgYaw], steerY = s.sig[SgPitch];
    V3 lu = (s.anchored && P[PAnchorCam] < 0.999f) ? v3(0, 1, 0) : cu;
    V3 cr = norm(cross(lu, cf), right);
    // 突進にはね飛ばされた間は、前でなく飛んでいく船そのものを見る (前を見たままだと船が画面の外へ出る)
    if (s.ramT > 0 || w->camRam > 0.001f)
    {
        w->camRam = approach(w->camRam, s.ramT > 0.25f ? 1.0f : 0.0f, s.ramT > 0.25f ? 14.0f : 4.0f, dt);
        lookK *= 1.0f - 0.92f * w->camRam * clampf(P[PShakeK], 0, 1);
    }
    V3 look = p + cf * (P[PCamLook] * sizeK * lookK) + (cr * steerX + lu * steerY) * (P[PCamSteer] * sizeK);
    Q4 cq = qlook(look - cp, lu);
    st(w->camP, cp);
    stq(w->camQ, cq);
    float fovT = P[PFov];
    if (s.boost > 0 && s.speed > P[PCruise] + 1) fovT += P[PFovBoost] * clampf((s.speed - P[PCruise]) / (P[PBoost] - P[PCruise] + 1e-3f), 0, 1);
    float crNow = P[PCruise] * (s.cruiseK > 0 ? s.cruiseK : 1.0f); // 曲がって落ちた分は減速の画角にしない
    if (s.speed < crNow - 1) fovT -= P[PFovBoost] * 0.4f * clampf((crNow - s.speed) / (P[PCruise] - P[PBrake] + 1e-3f), 0, 1);
    // 根を張った化物: 溜めの間は画角を絞って力が一点に集まる感じを出し、吐いた瞬間に広げて反動を見せる (揺れを切る設定では動かさない)
    if (s.anchored && s.model == 1)
    {
        float v = s.abyssV, c = clampf(v / 0.3f, 0, 1), e = clampf((v - 0.3f) / 0.7f, 0, 1);
        fovT += (-6.0f * c * (e > 0 ? 0.0f : 1.0f) + 5.0f * s.recoilP) * clampf(P[PShakeK], 0, 1);
    }
    w->camFov = approach(w->camFov, fovT, P[PFovResp], dt);
    w->shake *= expf(-P[PShakeDecay] * dt);
    if (w->shake > 3) w->shake = 3;
}

// 描く姿 (見た目だけ・当たりと位置は s.q のまま)。固定刻みごと
// dt = 0 は姿だけ今の向きへ合わせ直す (遠くの船で刻みが回らなかったフレーム)
void DrawPose(World* w, Ship& s, int idx, float dt)
{
    const float* P = w->prm;
    Q4 q = s.anchored ? AnchorBodyQ(s) : ldq(s.q);
    // 曲がる向きへ傾け、機首を引く向きへ少し寄せる。遠くの船も向きの差の信号から同じに動く
    float yawN = s.sig[SgYaw], pitchN = s.sig[SgPitch];
    float bankT = -yawN * P[PBankMax] * Deg;
    if (s.anchored)
    {
        // 根を張った形: 船のように大きく傾けず、回る向きへ首を少し傾けるだけ。体は狙いに遅れて付いてくる (重い物を回す)。
        // 角速度は信号から戻す (遠くの画面でも向きの差から同じに出る)
        float yawVel = yawN * P[PYawRate] * Deg, pitchVel = pitchN * P[PPitchRate] * Deg;
        float at = P[PAnchorTurn] * Deg;
        bankT = at > 0 ? -clampf(yawVel / at, -1, 1) * P[PAnchorBank] * Deg : 0;
        Spring(s.lagYaw, s.lagYawV, -yawVel * P[PAnchorLag], 5.0f, 1.0f, dt);
        Spring(s.lagPitch, s.lagPitchV, -pitchVel * P[PAnchorLag], 5.0f, 1.0f, dt);
    }
    Spring(s.bank, s.bankV, bankT, P[PBankResp], P[PBankDamp], dt);
    Spring(s.lean, s.leanV, pitchN * P[PPitchLean] * Deg, P[PBankResp], P[PBankDamp], dt);
    for (int k = 0; k < 3; k++)
    {
        Spring(s.jolt[k], s.joltV[k], 0, P[PJoltFreq], P[PJoltDamp], dt);
        Spring(s.knock[k], s.knockV[k], 0, P[PJoltFreq], P[PJoltDamp] > 1 ? P[PJoltDamp] : 1.0f, dt);
    }
    if (s.ragOn && dt > 0)
    {
        V3 rw = ld(s.ragW);
        float av = len(rw);
        Q4 rq = ldq(s.ragQ);
        if (av > 1e-4f) rq = qnorm(qmul(qaxis(rw * (1.0f / av), av * dt), rq));
        // 勢いのある間はほとんど減らずに回り、その後は姿勢制御が効いて収まる
        s.ragT = s.ragT > dt ? s.ragT - dt : 0;
        rw = rw * expf(-(s.ragT > 0 ? 0.6f : 3.5f) * dt);
        if (av > 3.0f)
        {
            // 回っている間は裂け目から火花が散り、黒い煙を引き続ける (煙の筋で飛ばされた道が読める)
            static const uint8_t tr0[4] = { 255, 215, 150, 0 }, tr1[4] = { 255, 90, 30, 0 };
            static const uint8_t sm0[4] = { 46, 42, 44, 150 }, sm1[4] = { 20, 18, 20, 0 };
            s.trailAcc += dt * 3.0f * av;
            V3 tp = ld(s.p), tv = ld(s.v);
            float tb = w->model[s.model].bound;
            while (s.trailAcc >= 1.0f)
            {
                s.trailAcc -= 1.0f;
                Emit(w, 1, tp + rdir(w) * (tb * 0.35f), tv * 0.3f + rdir(w) * rr(w, 20, 60), rr(w, 0.3f, 0.7f), 0.5f, 0.2f, 2.5f, tr0, tr1);
                if (rnd(w) < 0.6f)
                    Emit(w, 7, tp + rdir(w) * (tb * 0.25f), tv * 0.12f + rdir(w) * rr(w, 2, 8), rr(w, 0.9f, 1.7f), rr(w, 2.5f, 4.0f), rr(w, 8, 14), 1.2f, sm0, sm1, rr(w, 0, 0.12f));
            }
        }
        else
        {
            // 遅くなったら近い方の回りで元の姿へ戻す
            Q4 id = { 0, 0, 0, 1 };
            if (rq.w < 0) rq = Q4{ -rq.x, -rq.y, -rq.z, -rq.w };
            rq = qslerp(rq, id, 1.0f - expf(-5.0f * dt));
            rw = rw * expf(-6.0f * dt);
            if (rq.w > 0.99999f && av < 0.05f) { s.ragOn = 0; rw = v3(0, 0, 0); s.trailAcc = 0; }
        }
        st(s.ragW, rw);
        stq(s.ragQ, rq);
    }
    // 真っすぐの間も姿勢を保つ噴射の小さなぶれ (曲がっている間は消える)
    s.idleT += dt;
    float calm = 1.0f - clampf(fabsf(yawN) + fabsf(pitchN), 0, 1);
    float sw = P[PIdleSway] * Deg * calm, ph = (float)idx * 1.7f;
    float swayR = sw * (sinf(s.idleT * 1.13f + ph) * 0.7f + sinf(s.idleT * 2.71f + ph * 2.0f) * 0.3f);
    float swayP = sw * 0.6f * sinf(s.idleT * 0.87f + ph * 0.5f);
    if (SizeK(w, s) > 1.0f)
    {
        // 大きな生き物 (化物): 息づかいに合わせて体がゆっくりうねる (花びらの息と同じ周期・世界の時刻なのでどの画面でも同じ)
        float tm = (float)fmod(w->time, 3600.0);
        swayP += (IdleWave(2, tm * 0.16f) - 0.5f) * 3.2f * Deg + sw * 0.5f * sinf(s.idleT * 0.41f + ph);
        swayR += sw * 0.8f * IdleWave(3, tm * 0.09f + 0.3f) + 1.8f * Deg * IdleWave(3, tm * 0.047f + 0.6f);
    }
    float rearRad = 0, headYaw = 0;
    if (s.anchored && s.model == 1)
    {
        // 根を張った化物: 溜めでのけぞり、柱を吐くと反動で押し戻され、顎を開くと身を引き、噛むと前へ突き出す。
        // 傷むほど体が震える。どれも状態で届く顎と技の値・耐久から出すので、通信は増えない。
        // 刻みの回らなかったフレーム (dt = 0) も同じ姿を出す (変わり目の合図とばねだけ進めない)
        const Model& m = w->model[s.model];
        V3 fwd = rot(q, v3(0, 0, 1));
        float v = s.abyssV, c = clampf(v / 0.3f, 0, 1), e = clampf((v - 0.3f) / 0.7f, 0, 1);
        float jaw = clampf(s.aux[AxHatch], 0, 1);
        float rage = s.hpMax > 0 ? clampf(1.0f - s.hp / s.hpMax, 0, 1) : 0;
        // 構えの流れ (度・正 = のけぞる): 溜めで大きく身を引いて反り、吐いている間は流れに逆らって前へ踏ん張り、
        // 吐き終えるとうなだれてからゆっくり戻る。顎を開くと身を引き、段が上がると天を仰いで吠える
        // 大技の構えの間 (C# が反りを入れている) は、口を開けたままでも噛みつきの溜めの反りを足さない
        float jawRear = (fabsf(s.aux[AxRear]) > 0.01f ? 0.0f : 13.0f) * jaw * (1.0f - c);
        float target = 15.0f * c * (1.0f - e) - 5.0f * e + jawRear - 8.0f * s.spentP + 14.0f * s.roarP - 9.0f * s.snapP;
        if (dt > 0)
        {
            Spring(s.rear, s.rearV, target, 4.5f, 0.75f, dt);
            // 体の前後: 溜めで後ろへ引き、柱の間は前へ乗り出す (形の大きさに対する割合)
            Spring(s.pull, s.pullV, -0.11f * c * (1.0f - e) + 0.035f * e - 0.03f * s.spentP - jawRear * (0.07f / 13.0f), 5.0f, 0.85f, dt);
            V3 headP = ld(s.p) + fwd * (m.bound * 0.6f);
            if (c > 0.02f && s.chargePrev <= 0.02f && e <= 0)
            {
                Emit(w, EvAbyss, idx, 0, 0, headP, 0);
                s.chargeSide = s.chargeSide > 0 ? -1 : 1;
            }
            s.chargePrev = c;
            {
                int st = AbyssStage(s);
                if (st > s.stagePrev && s.idleT > 3.0f)
                {
                    Emit(w, EvAbyss, idx, 0, 3, headP, (float)st); // 出た直後に耐久が届いた分は鳴らさない
                    s.roarP = 1;
                }
                s.stagePrev = st;
            }
            // 撃たれた怯み: 耐久が減った刻みに、減った量に応じて身をすくめる (花びらが一瞬すぼまり、頭が弾かれる)
            if (s.hp < s.hpPrev - 0.01f && s.idleT > 1.0f && s.hpMax > 0)
            {
                float k = clampf(0.35f + (s.hpPrev - s.hp) / s.hpMax * 40.0f, 0, 1);
                if (s.flinchP < 0.3f) s.joltV[0] -= 0.9f * k;
                s.flinchP = s.flinchP > k ? s.flinchP : k;
            }
            s.hpPrev = s.hp;
            // 柱が出た瞬間: 吐き出す反動で頭が後ろへ弾かれ、そこから踏ん張る姿へ押し戻す
            if (e > 0.05f && s.beamPrev <= 0.05f)
            {
                Emit(w, EvAbyss, idx, 0, 1, headP, 0);
                {
                    V3 ltp, ltd;
                    if (AbyssTip(w, s, ltp, ltd)) FxBeamLaunch(w, s, ltp, ltd, AbyssK(w, s));
                }
                V3 kv = ld(s.knockV);
                st(s.knockV, kv - fwd * (m.bound * 3.0f));
                s.rearV += 55.0f;
                s.recoilP = 1;
            }
            // 柱を吐き終えた: 力を出し切ってしおれる
            if (e <= 0.05f && s.beamPrev > 0.05f) s.spentP = 1;
            // 噛む: 開いた顎が一気に閉じたら、引いていた頭ごと前へ打ち込む (速い突き出しの後に、体が遅れて大きく乗り出して戻る)
            if (jaw < s.jawPrev - 2.0f * dt && s.jawPrev > 0.45f && !s.snapped)
            {
                V3 kv = ld(s.knockV);
                st(s.knockV, kv + fwd * (m.bound * 6.0f));
                s.pullV += 3.0f;
                s.rearV -= 80.0f;
                s.joltV[0] += 2.2f;
                s.snapped = 1;
                s.snapP = 1;
                Emit(w, EvAbyss, idx, 0, 2, headP, 0);
                {
                    V3 sbp, sbd;
                    if (!AbyssMarker(w, s, MkAbyssBite, sbp, sbd)) sbp = headP;
                    FxBiteSnap(w, sbp, fwd, AbyssK(w, s));
                }
                AbyssBiteCity(w, s, idx, q);
            }
            if (jaw < 0.1f) s.snapped = 0;
            s.jawPrev = jaw; s.beamPrev = e;
            // 花びらのはためき (度): 柱の流れ・反動・咆哮で強まり、傷むほど普段も震える
            s.flutter = 1.2f * e + 1.6f * s.recoilP + 1.4f * s.roarP + 0.4f * c + 0.5f * rage * rage;
        }
        // 震え: 何本かの速い揺れを重ね、溜め・傷みで強める (どの画面でも世界の時刻で同じ形)。柱を吐いている間は速い震えを抑え、
        // 重い流れを抑え込む遅いうねり (1.3 Hz) にする
        float tm = (float)fmod(w->time, 3600.0);
        float amp = (0.15f + 1.4f * rage * rage + 0.3f * e + 0.6f * c + 1.2f * s.roarP) * Deg;
        swayP += amp * (0.6f * sinf(tm * 61.0f) + 0.4f * sinf(tm * 83.0f + 1.7f));
        swayR += amp * (0.5f * sinf(tm * 71.0f + 0.4f) + 0.5f * sinf(tm * 97.0f + 2.9f));
        swayP += e * 0.9f * Deg * sinf(tm * 8.2f);
        swayR += e * 1.3f * Deg * sinf(tm * 6.1f + 0.9f);
        // 傷むほど息が荒くなる (うねりを足す)
        swayP += rage * 2.0f * Deg * sinf(tm * (1.4f + 1.6f * rage));
        // 溜めの間は首を片側へ傾けて力を溜め、吐く時に戻す。普段は頭がゆっくり辺りを見回す
        swayR += 5.0f * Deg * c * (1.0f - e) * (float)(s.chargeSide >= 0 ? 1 : -1);
        headYaw = 2.4f * Deg * IdleWave(3, tm * 0.061f + 0.15f) * calm * (1.0f - clampf(c + e, 0, 1));
        rearRad = (s.rear + s.aux[AxRear]) * Deg; // 大技の構えの反りは、どの画面でも大技の経過時間から C# が入れる
    }
    // 横転の回避: 押した瞬間に一番速く回り、終わりへ向けて止める (ease-out)・機首を逃げる向きへ振る
    float spin = 0, dyaw = 0;
    if (s.dodgeT > 0 && P[PDodgeTime] > 0)
    {
        float u = clampf(1.0f - s.dodgeT / P[PDodgeTime], 0, 1);
        float e = 1.0f - powf(1.0f - u, P[PDodgeEase] > 1 ? P[PDodgeEase] : 1.0f);
        spin = -(float)s.dodgeDir * 2 * Pi * e;
        dyaw = (float)s.dodgeDir * P[PDodgeYaw] * Deg * sinf(u * Pi) * (1.0f - u * 0.5f);
    }
    float lean = s.anchored ? 0.0f : s.lean; // 根を張った形の体は上下を向かない (上下は照準と技の向きだけ)
    Q4 d = qmul(qaxis(v3(0, 1, 0), dyaw + s.jolt[1] + s.lagYaw + headYaw), qaxis(v3(1, 0, 0), -lean + swayP + s.jolt[0] - rearRad));
    d = qmul(d, qaxis(v3(0, 0, 1), s.bank + spin + swayR + s.jolt[2]));
    if (s.ragOn) d = qmul(ldq(s.ragQ), d);
    stq(s.poseQ, qnorm(qmul(q, d)));
    stq(s.drawQ, ldq(s.poseQ));
}


void WriteBolts(World* w, FrameArgs* a, V3 cam)
{
    const float* P = w->prm;
    int n = 0;
    uint8_t* out = a->boltVerts;
    for (int i = 0; i < MaxBolts && n < a->boltCap; i++)
    {
        const Bolt& b = w->bolt[i];
        if (!b.alive) continue;
        V3 v = ld(b.v), p = ld(b.p) + v * w->acc;
        float sp = len(v);
        V3 dir = norm(v);
        float L = P[PBoltLen] * (b.size > 1 ? 0.5f + 0.5f * b.size : 1.0f);
        // 速い弾は 1 コマの間に進む分だけ尾を引いて写る (短いままだと、コマごとに離れた点が並んで見える)。
        // 主砲の弾は速さが遅いので長さは変わらない
        if (b.kind == 0 && sp * 0.02f > L) L = sp * 0.02f;
        if (b.age * sp < L) L = b.age * sp + 0.2f;
        // 板は芯の太さの 2.4 倍の幅で書く (芯のまわりの光のにじみの分)。
        // 真後ろや真正面から見ると板は軸に沿って潰れて見えなくなるので、見る線に直交する分が幅より短い時は、
        // 画面の上で幅と同じ長さの尾になるように伸ばす (遠ざかる弾・向かってくる弾が丸い光の点に見える)
        float W = P[PBoltWidth] * b.size * 2.4f;
        V3 vd = norm(cam - p, v3(0, 0, 1));
        V3 ap = dir * L - vd * (dot(dir, vd) * L);
        float apl = len(ap);
        V3 tail = apl >= W * 2.0f ? p - dir * L : p - dir * L - (apl > 1e-3f ? ap * ((W * 2.0f - apl) / apl) : norm(cross(vd, v3(0, 1, 0)), v3(1, 0, 0)) * (W * 2.0f));
        V3 side = norm(cross(p - tail, cam - p), v3(1, 0, 0)) * W;
        const Ship& o = w->ship[b.owner < 0 ? 0 : b.owner];
        uint8_t col[4];
        if (b.kind == 1) { col[0] = 255; col[1] = 50; col[2] = 40; col[3] = 255; } // 本編の武器庫の砲台と同じ赤い光線
        else if (b.size > 1.5f) { col[0] = 225; col[1] = 255; col[2] = 245; col[3] = 255; } // 溜め撃ちは芯が白く見える明るさ
        else if (o.team == 0) { col[0] = 120; col[1] = 255; col[2] = 200; col[3] = 255; }
        else if (w->prm[PEnemyWarm] > 0.5f) { col[0] = 255; col[1] = 205; col[2] = 105; col[3] = 255; }
        else { col[0] = 255; col[1] = 70; col[2] = 120; col[3] = 255; }
        V3 vs[4] = { tail - side, tail + side, p + side, p - side };
        float uv[4][2] = { { 0, 0 }, { 0, 1 }, { 1, 1 }, { 1, 0 } };
        for (int k = 0; k < 4; k++)
        {
            uint8_t* o8 = out + (size_t)(n * 4 + k) * BoltStride;
            float f3[3] = { vs[k].x, vs[k].y, vs[k].z };
            memcpy(o8, f3, 12);
            memcpy(o8 + 12, col, 4);
            memcpy(o8 + 16, uv[k], 8);
        }
        n++;
    }
    // 前のフレームより減った分は面積 0 の四角にする
    for (int i = n; i < a->boltPrev && i < a->boltCap; i++)
        memset(out + (size_t)i * 4 * BoltStride, 0, 4 * BoltStride);
    a->boltN = n;
}
}

MRP_API World* mrp_flt_create(uint32_t seed)
{
    World* w = new (std::nothrow) World;
    if (!w) return nullptr;
    memset(w, 0, sizeof(World));
    static uint32_t worlds = 0;
    w->debrisId = ++worlds;
    w->rng = seed ? seed : 1u;
    w->camQ[3] = 1;
    w->fxScale = 1.0f;
    for (int i = 0; i < MaxDust; i++)
        for (int k = 0; k < 3; k++) w->dust[i][k] = (rnd(w) - 0.5f) * 1000.0f;
    return w;
}

MRP_API void mrp_flt_destroy(World* w) { if (w) free(w->cine); delete w; }

// ビルが崩れ始めた (c = 足元の中心・half = 足元の半分の幅 x/z・H = 高さ)。その棟の火元は消す
// tp = 折れて倒れる棟の動き (mrp_flt_city_topple の out・null = 足元から沈む)。折れる棟の hx hz は上の塊の足元の半分の幅
MRP_API void mrp_flt_ruin(World* w, const float* c, float hx, float hz, float H, int32_t bld, const float* tp)
{
    int k = 0;
    for (int i = 0; i < MaxRuins; i++) if (!w->ruin[i].alive) { k = i; break; } else if (w->ruin[i].age > w->ruin[k].age) k = i;
    Ruin& r = w->ruin[k];
    memcpy(r.c, c, 12); r.half[0] = hx; r.half[1] = hz; r.H = H; r.age = 0; r.alive = 1;
    r.fallT = sqrtf(2.0f * H / CollapseG) + 0.35f;
    r.topple = tp ? 1 : 0;
    if (tp) { memcpy(r.tp, tp, sizeof(r.tp)); r.fallT = tp[7]; }
    for (int i = 0; i < MaxBurns; i++) if (w->burn[i].bld == bld) w->burn[i].alive = 0;
}

// 塊の頂点を街の頂点と同じ 44 バイトの形で書く (1 塊 6 面 × 4 頂点・添字は C# が四角ごとに 0 1 2 0 2 3 で張る)。
// 外に面した壁は窓の壁 (uv = 割れた時の向きで測った壁に沿った長さ・地面からの高さ × 窓の縦の倍率)・屋上は屋上・
// 割れ目と底は焼けた瓦礫の色 (崩れ k.x = -2)。窓は建っている塊と落ちている塊で点き (k.x = -0.5)、止まると消える (-1.2)。
// 塊 1 つの頂点 (街と同じ 44 バイト)。面の枠 DebrisFaces 個 × 頂点 DebrisFaceV 個で、各面は枠の 0 番を要にした扇で描く
// (添字は決まった形なので毎フレーム書き直さない・使わない枠の頂点は最後の頂点に重ねて潰す)。
// 建っている塊は箱のまま (割れる前の棟と見た目がつながる)。外れた塊は、内側だった面 (棟の中に面していた面) の側を
// 傾いた面で最大 3 枚欠いて描く: 割れ口は不揃いな斜めの面になり、外壁の面は平らなまま縁だけが欠ける。
// 割れ口の縦の面は街の断面と同じ描き方 (階の床と部屋)・横の面は粉をかぶったコンクリート。当たりは箱のまま
struct DebrisCV { float p[3]; int8_t n[4]; uint8_t c[4]; float uv[2]; float k[4]; };
static_assert(sizeof(DebrisCV) == 44, "city vertex");
// 面の数 = 箱の 6 面 + 割れ口 3 + 欠けた角 4。1 回切るごとに面の角は多くて 1 つ増えるので、箱の面は 4 + 7 = 11 角まで・
// 切った面は今ある面の数 (12) までの角になる
const int DebrisCutMax = 7, DebrisFaces = 6 + DebrisCutMax, DebrisFaceV = 12, DebrisVPC = DebrisFaces * DebrisFaceV;

struct DebrisPoly { int n; V3 p[DebrisFaceV]; V3 nrm; int face; }; // 塊の中の座標を半分の大きさで割った値 (箱 = [-1,1]^3)・face = 箱の面 0..5 か切った面 6..12

// 箱の面の 4 角 (cross(t1, t2) = n の順で表が外を向く)
static const float DebrisF[6][9] = {
    { -1, 0, 0, 0, 0, 1, 0, 1, 0 }, { 1, 0, 0, 0, 1, 0, 0, 0, 1 },
    { 0, -1, 0, 1, 0, 0, 0, 0, 1 }, { 0, 1, 0, 0, 0, 1, 1, 0, 0 },
    { 0, 0, -1, 0, 1, 0, 1, 0, 0 }, { 0, 0, 1, 1, 0, 0, 0, 1, 0 } };
static const float DebrisS[4][2] = { { -1, -1 }, { 1, -1 }, { 1, 1 }, { -1, 1 } };

// 割れ口の面: 内側だった面の向きを少し傾け、面の真ん中から 12〜45% の深さで欠く
static int DebrisCuts(const Chunk& c, V3* nrm, float* off)
{
    uint32_t s = (uint32_t)c.seed[0] | ((uint32_t)c.seed[1] << 8) | ((uint32_t)c.seed[2] << 16);
    s = s * 2654435761u + 0x9e3779b9u;
    auto R = [&s]() { s = s * 1664525u + 1013904223u; return (float)(s >> 8) * (1.0f / 16777216.0f); };
    int cand[6], cn = 0;
    for (int f = 0; f < 6; f++) if (!((c.faces >> f) & 1)) cand[cn++] = f;
    for (int i = cn - 1; i > 0; i--) { int j = (int)(R() * (i + 1)); if (j > i) j = i; int t = cand[i]; cand[i] = cand[j]; cand[j] = t; }
    int n = 0;
    for (int i = 0; i < cn && n < 3; i++)
    {
        int f = cand[i];
        V3 ax = v3(DebrisF[f][0], DebrisF[f][1], DebrisF[f][2]);
        V3 t1 = v3(DebrisF[f][3], DebrisF[f][4], DebrisF[f][5]), t2 = v3(DebrisF[f][6], DebrisF[f][7], DebrisF[f][8]);
        nrm[n] = ax + t1 * ((R() * 2 - 1) * 0.6f) + t2 * ((R() * 2 - 1) * 0.6f);
        off[n] = 1.0f - (0.12f + 0.33f * R()); // n·x <= off を残す (面の真ん中では n·x = 1)
        n++;
    }
    // 角の欠け: 外れて転がった塊の 8 つの角のうち 4 つを、角の向きに近い面で欠く (真っすぐな箱の角を残さない)。
    // 欠ける深さは角から辺の 12〜38%。外壁の角も欠ける (落ちた衝撃で割れる)
    int corners[8] = { 0, 1, 2, 3, 4, 5, 6, 7 };
    for (int i = 7; i > 0; i--) { int j = (int)(R() * (i + 1)); if (j > i) j = i; int t = corners[i]; corners[i] = corners[j]; corners[j] = t; }
    for (int i = 0; i < 4 && n < DebrisCutMax; i++)
    {
        int k = corners[i];
        V3 d = v3((k & 1) ? 1.0f : -1.0f, (k & 2) ? 1.0f : -1.0f, (k & 4) ? 1.0f : -1.0f);
        V3 jn = v3(d.x * (0.75f + 0.5f * R()), d.y * (0.75f + 0.5f * R()), d.z * (0.75f + 0.5f * R()));
        float l = sqrtf(jn.x * jn.x + jn.y * jn.y + jn.z * jn.z);
        nrm[n] = jn * (1.0f / l);
        // 角 (d) での n·d から、欠ける深さの分だけ内へ
        float at = (fabsf(jn.x) + fabsf(jn.y) + fabsf(jn.z)) / l;
        off[n] = at - (0.12f + 0.26f * R()) * at;
        n++;
    }
    return n;
}

static int DebrisShape(const Chunk& c, DebrisPoly* out)
{
    int pn = 0;
    for (int f = 0; f < 6; f++)
    {
        DebrisPoly& P = out[pn++];
        V3 nl = v3(DebrisF[f][0], DebrisF[f][1], DebrisF[f][2]), t1 = v3(DebrisF[f][3], DebrisF[f][4], DebrisF[f][5]), t2 = v3(DebrisF[f][6], DebrisF[f][7], DebrisF[f][8]);
        P.n = 4; P.nrm = nl; P.face = f;
        for (int k = 0; k < 4; k++) P.p[k] = nl + t1 * DebrisS[k][0] + t2 * DebrisS[k][1];
    }
    if (c.state == 0) return pn;
    V3 cn[DebrisCutMax]; float co[DebrisCutMax];
    int cuts = DebrisCuts(c, cn, co);
    for (int ci = 0; ci < cuts; ci++)
    {
        V3 n = cn[ci]; float o = co[ci];
        V3 cap[2 * DebrisFaces]; int capN = 0;
        int keep = 0;
        for (int i = 0; i < pn; i++)
        {
            DebrisPoly& P = out[i];
            V3 q[DebrisFaceV + 2]; int qn = 0;
            for (int k = 0; k < P.n; k++)
            {
                V3 a = P.p[k], b = P.p[(k + 1) % P.n];
                float da = dot(n, a) - o, db = dot(n, b) - o;
                if (da <= 0 && qn < DebrisFaceV) q[qn++] = a;
                if ((da < 0) != (db < 0) && fabsf(da - db) > 1e-6f)
                {
                    V3 x = a + (b - a) * (da / (da - db));
                    if (qn < DebrisFaceV) q[qn++] = x;
                    if (capN < 2 * DebrisFaces) cap[capN++] = x;
                }
            }
            if (qn < 3) continue;
            DebrisPoly& K = out[keep++];
            K = P; K.n = qn;
            for (int k = 0; k < qn; k++) K.p[k] = q[k];
        }
        pn = keep;
        if (capN < 3 || pn >= DebrisFaces) continue;
        // 割れ口の面: 切った点を重ねて (同じ点は 1 つに)、面の法線のまわりに左回りに並べる
        V3 u = norm(cross(n, fabsf(n.y) < 0.9f ? v3(0, 1, 0) : v3(1, 0, 0)), v3(1, 0, 0)), w = cross(norm(n, v3(0, 1, 0)), u);
        V3 ctr = v3(0, 0, 0);
        int un = 0; V3 uq[2 * DebrisFaces];
        for (int i = 0; i < capN; i++)
        {
            bool dup = false;
            for (int j = 0; j < un && !dup; j++) dup = dot(uq[j] - cap[i], uq[j] - cap[i]) < 1e-6f;
            if (!dup) { uq[un++] = cap[i]; ctr = ctr + cap[i]; }
        }
        if (un < 3) continue;
        ctr = ctr * (1.0f / un);
        float ang[2 * DebrisFaces];
        for (int i = 0; i < un; i++) ang[i] = atan2f(dot(uq[i] - ctr, w), dot(uq[i] - ctr, u));
        for (int i = 1; i < un; i++) for (int j = i; j > 0 && ang[j] < ang[j - 1]; j--) { float t = ang[j]; ang[j] = ang[j - 1]; ang[j - 1] = t; V3 tv = uq[j]; uq[j] = uq[j - 1]; uq[j - 1] = tv; }
        DebrisPoly& C = out[pn++];
        C.n = un < DebrisFaceV ? un : DebrisFaceV; C.nrm = n; C.face = 6 + ci;
        for (int k = 0; k < C.n; k++) C.p[k] = uq[k];
    }
    return pn;
}

// 塊の形の控え: 落ちている塊は位置と向きしか変わらないので、欠け方・模様の座標・材質は作り直さない。
// key = 頂点の中身を決める値のうち位置と向き以外の全部。同じなら、前に書いた頂点の位置と法線だけを書き直す
struct DebrisKey { float h[3], p0[3], rc, rs, vs, ground; int32_t state; uint8_t col[4], faces, seed[3]; };
static_assert(sizeof(DebrisKey) == 52, "no padding (memcmp)");
struct DebrisForm { DebrisKey key; uint8_t valid, pn, n[DebrisFaces]; V3 nl[DebrisFaces], lc[DebrisFaces][DebrisFaceV]; };
static DebrisForm g_form[MaxChunks];
static uint32_t g_formOwner = 0;

static DebrisKey KeyOf(const Chunk& c)
{
    DebrisKey k;
    memcpy(k.h, c.h, 12); memcpy(k.p0, c.p0, 12);
    k.rc = c.rc; k.rs = c.rs; k.vs = c.vs; k.ground = c.ground; k.state = c.state;
    memcpy(k.col, c.col, 4); k.faces = c.faces; memcpy(k.seed, c.seed, 3);
    return k;
}

// 控えの形を今の位置と向きへ置く (計算は ChunkVerts と同じ式)
static void MoveVerts(const Chunk& c, const DebrisForm& f, DebrisCV* v)
{
    Q4 q = ldq(c.q);
    V3 p = ld(c.p);
    for (int fi = 0; fi < f.pn; fi++)
    {
        DebrisCV* fv = v + fi * DebrisFaceV;
        V3 nw = rot(q, f.nl[fi]), wp = p;
        int8_t nx = (int8_t)(nw.x * 127), ny = (int8_t)(nw.y * 127), nz = (int8_t)(nw.z * 127);
        for (int k = 0; k < DebrisFaceV; k++)
        {
            if (k < f.n[fi]) wp = p + rot(q, f.lc[fi][k]); // 使わない枠は最後の角に重ねる
            DebrisCV& x = fv[k];
            x.p[0] = wp.x; x.p[1] = wp.y; x.p[2] = wp.z;
            x.n[0] = nx; x.n[1] = ny; x.n[2] = nz;
        }
    }
}

static void ChunkVerts(const Chunk& c, DebrisCV* v, DebrisForm* form = nullptr)
{
    if (c.state == 3) { memset(v, 0, sizeof(DebrisCV) * DebrisVPC); return; }
    DebrisPoly poly[DebrisFaces + 3];
    int pn = DebrisShape(c, poly);
    if (form) form->pn = (uint8_t)(pn < DebrisFaces ? pn : DebrisFaces);
    Q4 q = ldq(c.q);
    V3 p = ld(c.p), h = ld(c.h);
    bool loose = c.state != 0, still = c.state == 2;
    for (int fi = 0; fi < DebrisFaces; fi++)
    {
        DebrisCV* fv = v + fi * DebrisFaceV;
        if (fi >= pn) { memset(fv, 0, sizeof(DebrisCV) * DebrisFaceV); continue; }
        const DebrisPoly& P = poly[fi];
        if (form) form->n[fi] = (uint8_t)P.n;
        // 面の向き (塊の中・割れた時の向き)。大きさで割った座標の面なので、法線は大きさで割り戻す
        V3 nl = norm(v3(P.nrm.x / h.x, P.nrm.y / h.y, P.nrm.z / h.z), v3(0, 1, 0));
        V3 nw = rot(q, nl);
        if (form) form->nl[fi] = nl;
        V3 np = v3(c.rc * nl.x - c.rs * nl.z, nl.y, c.rs * nl.x + c.rc * nl.z);
        bool outside = P.face < 6 && ((c.faces >> P.face) & 1);
        bool flat = fabsf(nl.y) > 0.7f;
        int mat; float kx;
        if (c.faces & 64) { mat = 7 + 8 * 3; kx = -2.0f; }                           // 細かい欠片・鉄筋 (断面の材質 + 壁の種類 3・色 = col)
        else if (outside && P.face == 2) { mat = 1; kx = -2.0f; }                         // 地面に着いていた底
        // 建っている間は窓が点いたまま (割れる前の棟とつながる)。外れると電気が切れて窓が消え、止まると粉をかぶる
        else if (outside && P.face == 3) { mat = 1; kx = still ? -1.7f : (loose ? -0.95f : -0.5f); }    // 屋上
        else if (outside) { mat = 0; kx = still ? -1.7f : (loose ? -0.95f : -0.5f); }                   // 外壁 (窓)
        else if (!loose) { mat = flat ? 1 : 0; kx = -2.0f; }                         // 建っている塊の内側 (棟の中に隠れている)
        else if (flat) { mat = 1; kx = still ? -2.0f : -1.6f; }                      // 折れた床版の上下: 粉をかぶったコンクリート
        else { mat = 7; kx = still ? -1.8f : -1.25f; }                               // 割れ口の縦の面: 階の床と部屋の断面
        // 壁に沿った向き (割れた時の姿勢で測る・窓や階の段が塊どうしでつながる)
        float tx = -np.z, tz = np.x, tl = sqrtf(tx * tx + tz * tz);
        if (tl > 1e-4f) { tx /= tl; tz /= tl; } else { tx = 1; tz = 0; }
        for (int k = 0; k < DebrisFaceV; k++)
        {
            V3 lc = P.p[k < P.n ? k : P.n - 1];
            lc = v3(lc.x * h.x, lc.y * h.y, lc.z * h.z);
            if (form) form->lc[fi][k] = lc;
            V3 wp = p + rot(q, lc);
            V3 c0 = v3(c.p0[0] + c.rc * lc.x - c.rs * lc.z, c.p0[1] + lc.y, c.p0[2] + c.rs * lc.x + c.rc * lc.z);
            DebrisCV& x = fv[k];
            x.p[0] = wp.x; x.p[1] = wp.y; x.p[2] = wp.z;
            x.n[0] = (int8_t)(nw.x * 127); x.n[1] = (int8_t)(nw.y * 127); x.n[2] = (int8_t)(nw.z * 127); x.n[3] = (int8_t)mat;
            memcpy(x.c, c.col, 4);
            float along = c0.x * tx + c0.z * tz;
            if (mat == 0) { x.uv[0] = along; x.uv[1] = (c0.y - c.ground) * c.vs; }
            else if (mat == 7) { x.uv[0] = along * 0.5f; x.uv[1] = (c0.y - c.ground) * c.vs; } // 割れ口 (欠片は 31 で uv を使わない)
            else { x.uv[0] = c0.x; x.uv[1] = c0.z; }
            // yzw = 割れる前の位置 (材質の模様を塊に貼り付けたまま動かす)。塊の中心を 512 で折って、場面の原点が遠くても
            // 模様の細かさを保つ (頂点ごとに折ると、折り目をまたぐ面の模様が引き伸ばされる)
            x.k[0] = kx;
            x.k[1] = fmodf(c.p0[0], 512.0f) + (c0.x - c.p0[0]);
            x.k[2] = fmodf(c.p0[1], 512.0f) + (c0.y - c.p0[1]);
            x.k[3] = fmodf(c.p0[2], 512.0f) + (c0.z - c.p0[2]);
        }
    }
}

MRP_API int32_t mrp_flt_debris_vpc() { return DebrisVPC; }
MRP_API int32_t mrp_flt_debris_facev() { return DebrisFaceV; }

// 変わった塊の頂点だけを out へ書き、書いた区間を runs へ [始め, 終わり) の組で返す (間が狭い区間はまとめる・maxRuns 組まで)。
// 戻り値 = 区間の数 (変わった塊が無ければ 0)。out は場面の間ずっと同じ場所を渡す (書かない塊は前の中身のまま使う)
MRP_API int32_t mrp_flt_debris_verts(World* w, uint8_t* out, int32_t cap, int32_t* runs, int32_t maxRuns)
{
    if (!w || !w->chunkDirty || maxRuns < 1) return 0;
    w->chunkDirty = 0;
    int i0 = w->dirtyLo < 0 ? 0 : w->dirtyLo, i1 = w->dirtyHi;
    w->dirtyLo = MaxChunks; w->dirtyHi = 0;
    DebrisCV* o = (DebrisCV*)out;
    int n = w->chunkN < cap ? w->chunkN : cap;
    // 瓦礫へ移して詰めた後は、空いた後ろの枠も消す (範囲は前の数まで)
    if (i1 > cap) i1 = cap;
    if (g_formOwner != w->debrisId)
    {
        g_formOwner = w->debrisId;
        for (DebrisForm& f : g_form) f.valid = 0;
    }
    const int Gap = 6; // 1 区間の転送の手間は、塊いくつか分の転送と同じくらい
    int rn = 0;
    for (int i = i0; i < i1; i++)
    {
        if (!w->dirty[i]) continue;
        w->dirty[i] = 0;
        DebrisCV* v = o + i * DebrisVPC;
        DebrisForm& f = g_form[i];
        if (i >= n) { memset(v, 0, sizeof(DebrisCV) * DebrisVPC); f.valid = 0; }
        else
        {
            const Chunk& c = w->chunk[i];
            DebrisKey key = KeyOf(c);
            if (f.valid && memcmp(&key, &f.key, sizeof(key)) == 0) MoveVerts(c, f, v);
            else
            {
                ChunkVerts(c, v, &f);
                f.key = key;
                f.valid = c.state != 3;
            }
        }
        if (rn > 0 && (i - runs[rn * 2 - 1] < Gap || rn == maxRuns)) runs[rn * 2 - 1] = i + 1;
        else { runs[rn * 2] = i; runs[rn * 2 + 1] = i + 1; rn++; }
    }
    return rn;
}

// 崩れ終わった棟の塊を、動かない瓦礫の網目へ移して枠を空ける。棟のどの塊も落ちていない (止まった・建ったまま・地面の下へ消えた)
// 棟だけを丸ごと移す。out に移した塊の頂点 (DebrisVPC ずつ) を書いて、移した数を返す (cap に収まる棟だけ)。
// freed = 空いた枠の数 (地面の下へ消えた塊も含む)。
// 残った塊は順を保ったまま前へ詰める (下の塊・隣の塊・崩れの範囲の番号を付け替える)。
// 移した塊は後から落ちてくる塊を受け止めない (地面と切り株の高さで止まる)
MRP_API int32_t mrp_flt_debris_bake(World* w, uint8_t* out, int32_t cap, int32_t* freed)
{
    if (freed) *freed = 0;
    if (!w || w->chunkN == 0) return 0;
    int n = w->chunkN;
    static uint8_t busy[65536];
    static int32_t remap[MaxChunks + 1];
    // 落ちている途中の塊がある棟・まだ崩れている棟は移さない
    for (int i = 0; i < n; i++)
    {
        const Chunk& c = w->chunk[i];
        if (c.bld < 0 || c.bld > 65535) continue;
        busy[c.bld] = 0;
    }
    for (int s = 0; s < MaxShatters; s++)
        if (w->shatter[s].alive && w->shatter[s].bld >= 0 && w->shatter[s].bld <= 65535) busy[w->shatter[s].bld] = 1;
    for (int i = 0; i < n; i++)
    {
        const Chunk& c = w->chunk[i];
        if (c.bld < 0 || c.bld > 65535) continue;
        bool loose = c.state == 1 || (c.state == 0 && c.below >= 0 && w->chunk[c.below].state != 0);
        if (loose) busy[c.bld] = 1;
    }
    // 移す棟を cap に収まる所まで選ぶ (busy = 2 は移す)
    int take = 0;
    DebrisCV* o = (DebrisCV*)out;
    for (int i = 0; i < n; i++)
    {
        const Chunk& c = w->chunk[i];
        if (c.bld < 0 || c.bld > 65535 || busy[c.bld] != 0) continue;
        int cnt = 0;
        for (int j = i; j < n; j++) if (w->chunk[j].bld == c.bld && w->chunk[j].state != 3) cnt++;
        if (take + cnt > cap) { busy[c.bld] = 1; continue; }
        busy[c.bld] = 2;
        for (int j = i; j < n; j++)
            if (w->chunk[j].bld == c.bld && w->chunk[j].state != 3) ChunkVerts(w->chunk[j], o + (take++) * DebrisVPC);
    }
    // 詰める
    int m = 0;
    for (int i = 0; i < n; i++)
    {
        const Chunk& c = w->chunk[i];
        bool gone = c.bld >= 0 && c.bld <= 65535 && busy[c.bld] == 2;
        remap[i] = gone ? -1 : m;
        if (!gone) m++;
    }
    if (m == n) return 0;
    for (int i = 0, k = 0; i < n; i++)
    {
        if (remap[i] < 0) continue;
        if (k != i) w->chunk[k] = w->chunk[i];
        Chunk& c = w->chunk[k++];
        if (c.below >= 0) c.below = remap[c.below];
        for (int q = 0; q < 4; q++) if (c.nb[q] >= 0) c.nb[q] = remap[c.nb[q]];
    }
    // 崩れの範囲の番号: 前にある残った塊の数
    for (int s = 0; s < MaxShatters; s++)
    {
        Shatter& sh = w->shatter[s];
        int c0 = 0, c1 = 0;
        for (int i = 0; i < n; i++) { if (remap[i] < 0) continue; if (i < sh.c0) c0++; if (i < sh.c1) c1++; }
        sh.c0 = c0; sh.c1 = c1;
    }
    if (freed) *freed = n - m;
    w->chunkN = m;
    w->cornerN = 0;
    MarkChunks(w, 0, n);
    return take;
}

// 確かめ用: 最後の刻みの塊の物理の ms・動く塊・使った塊・建ったままの塊
MRP_API void mrp_flt_debris_stat(World* w, float* out)
{
    int act = 0, fix = 0;
    for (int i = 0; i < w->chunkN; i++) { act += w->chunk[i].state == 1; fix += w->chunk[i].state == 0; }
    out[0] = w->debrisMs; out[1] = (float)act; out[2] = (float)w->chunkN; out[3] = (float)fix;
}

// 棟 bld の建ったままの塊の一番上 (当たりの箱をここまで下げる)。建った塊が無ければ地面より下、割れていない棟は 1e9
MRP_API float mrp_flt_debris_top(World* w, int32_t bld)
{
    if (!w) return 1e9f;
    bool found = false; float top = -1e9f;
    for (int i = 0; i < w->chunkN; i++)
    {
        const Chunk& c = w->chunk[i];
        if (c.bld != bld) continue;
        found = true;
        if (c.state == 0) top = fmaxf(top, c.p[1] + c.h[1]);
    }
    return found ? top : 1e9f;
}

// 燃え始めた所 (p = 壁の上の点・n = 壁の外向き)。いっぱいなら古い火元を置き換える
MRP_API void mrp_flt_burn(World* w, const float* p, const float* n, int32_t bld)
{
    Burn& b = w->burn[w->burnNext];
    w->burnNext = (w->burnNext + 1) % MaxBurns;
    memcpy(b.p, p, 12); memcpy(b.n, n, 12); b.age = 0; b.life = 0; b.bld = bld; b.alive = 1;
}

// 街の当たりを貸す (null = 外す)。街は場面を出るまで生きている
MRP_API void mrp_flt_city(World* w, const CityCol* c) { if (w) { w->city = c; w->slideOn = 0; } }

// 動く街の土煙と瓦礫: 上がっていく街区の四方の崖から土煙が噴き、縁から塊がこぼれ落ち、止まった瞬間に大きく舞う。
// 横へ動く帯は、切る線に沿ってカメラの近くで土煙を引く
static void FxCityMove(World* w, float dt)
{
    static const uint8_t du0[4] = { 58, 54, 51, 92 }, du1[4] = { 12, 11, 10, 18 };
    static const uint8_t rk0[4] = { 104, 98, 96, 245 }, rk1[4] = { 70, 66, 66, 225 };
    float gy = w->prm[PGroundY];
    if (gy < -1e5f || dt <= 0) return;
    V3 cam = ld(w->camP);
    w->slideFxAcc += dt;
    int ticks = (int)(w->slideFxAcc * 60.0f);
    w->slideFxAcc -= ticks / 60.0f;
    if (ticks > 3) ticks = 3;
    for (int bz = -4; bz <= 4; bz++)
        for (int bx = -4; bx <= 4; bx++)
        {
            int li = (bz + 4) * 9 + bx + 4;
            float v = w->slideLiftV[li], h = w->slideLift[li];
            bool rising = v > 20.0f, stopped = w->slideRise[li] && v <= 1.0f && h > 30.0f;
            w->slideRise[li] = rising ? 1 : 0;
            if (!rising && !stopped) continue;
            float x0, x1, z0, z1;
            SlideBandRange(bx, 540.0f, x0, x1); SlideBandRange(bz, 400.0f, z0, z1);
            float ox = w->slideRow[bz + 12], oz = w->slideCol[bx + 12];
            x0 += ox; x1 += ox; z0 += oz; z1 += oz;
            V3 mid = v3((x0 + x1) * 0.5f, gy + h, (z0 + z1) * 0.5f);
            float dc = len(mid - cam);
            if (dc > 4200.0f) continue;
            int puffs = stopped ? 44 : 3 * ticks, rocks = stopped ? 16 : (rr(w, 0, 1) < 0.5f ? ticks : 0);
            for (int i = 0; i < puffs + rocks; i++)
            {
                // 四方の崖のどこか (上がった分の高さの中)。塊は崖の上の縁からこぼれる
                int side = (int)rr(w, 0, 3.999f);
                float u = rr(w, 0, 1);
                V3 o = side == 0 ? v3(-1, 0, 0) : side == 1 ? v3(1, 0, 0) : side == 2 ? v3(0, 0, -1) : v3(0, 0, 1);
                V3 at = side < 2 ? v3(side == 0 ? x0 : x1, 0, z0 + (z1 - z0) * u) : v3(x0 + (x1 - x0) * u, 0, side == 2 ? z0 : z1);
                if (i < puffs)
                {
                    at.y = gy + h * rr(w, 0, 1) * (stopped ? 1.0f : 0.5f);
                    V3 vel = o * rr(w, 14, 60) + v3(0, rr(w, 6, 34) + (stopped ? rr(w, 10, 50) : 0.0f), 0);
                    Particle* q = Emit(w, 7, at + o * rr(w, 2, 12), vel, rr(w, 3.0f, 5.5f), rr(w, 14, 26), rr(w, 44, 90), 0.7f, du0, du1, rr(w, 0, 0.2f));
                    q->g = 1.2f;
                }
                else
                {
                    at.y = gy + h;
                    float sz = rr(w, 3.0f, 9.0f);
                    Emit(w, 2, at, o * rr(w, 8, 45) + v3(0, rr(w, 4, 30), 0), rr(w, 3.0f, 4.5f), sz, sz * 0.9f, 0.08f, rk0, rk1)->g = Gravity;
                }
            }
            if (stopped) w->shake += 0.9f * clampf(1.0f - dc / 2200.0f, 0, 1);
        }
    if (ticks <= 0) return;
    for (int b = -11; b <= 11; b++)
        for (int axis = 0; axis < 2; axis++)
        {
            // axis 0 = 行 (x へ動く・切る線は z が一定)・1 = 列 (z へ動く・切る線は x が一定)
            float v = axis == 0 ? w->slideRowV[b + 12] : w->slideColV[b + 12];
            if (fabsf(v) < 10.0f) continue;
            float lo, hi;
            SlideBandRange(b, axis == 0 ? 400.0f : 540.0f, lo, hi);
            for (int i = 0; i < 2 * ticks; i++)
            {
                float edge = rr(w, 0, 1) < 0.5f ? lo : hi;
                if (fabsf(edge) > 1e8f) continue;
                float along = (axis == 0 ? cam.x : cam.z) + rr(w, -1100, 1100);
                V3 at = axis == 0 ? v3(along, gy + rr(w, 0, 8), edge) : v3(edge, gy + rr(w, 0, 8), along);
                V3 vel = (axis == 0 ? v3(v * 0.25f, 0, rr(w, -18, 18)) : v3(rr(w, -18, 18), 0, v * 0.25f)) + v3(0, rr(w, 8, 30), 0);
                Emit(w, 7, at, vel, rr(w, 2.5f, 4.5f), rr(w, 10, 18), rr(w, 34, 64), 0.7f, du0, du1)->g = 1.0f;
            }
        }
}

// 街の帯のずれと升の上下を渡す (row / col = 24 個・lift = 81 個・描く側と同じ値)。速さは前に渡した値との差から出す。
// row = null で全部 0 に戻す
MRP_API void mrp_flt_city_slide(World* w, const float* row, const float* col, const float* lift, float dt)
{
    if (!w) return;
    if (!row || !col || !lift)
    {
        memset(w->slideRow, 0, sizeof(w->slideRow)); memset(w->slideCol, 0, sizeof(w->slideCol)); memset(w->slideLift, 0, sizeof(w->slideLift));
        memset(w->slideRowV, 0, sizeof(w->slideRowV)); memset(w->slideColV, 0, sizeof(w->slideColV)); memset(w->slideLiftV, 0, sizeof(w->slideLiftV));
        memset(w->slideRise, 0, sizeof(w->slideRise));
        w->slideOn = 0;
        return;
    }
    float inv = dt > 1e-4f ? 1.0f / dt : 0.0f;
    int on = 0;
    for (int i = 0; i < 24; i++)
    {
        float r = row[i] == row[i] ? row[i] : 0.0f, cl = col[i] == col[i] ? col[i] : 0.0f;
        w->slideRowV[i] = clampf((r - w->slideRow[i]) * inv, -400.0f, 400.0f); w->slideRow[i] = r;
        w->slideColV[i] = clampf((cl - w->slideCol[i]) * inv, -400.0f, 400.0f); w->slideCol[i] = cl;
        if (r != 0 || cl != 0) on = 1;
    }
    for (int i = 0; i < 81; i++)
    {
        float l = lift[i] == lift[i] ? lift[i] : 0.0f;
        w->slideLiftV[i] = clampf((l - w->slideLift[i]) * inv, -400.0f, 400.0f); w->slideLift[i] = l;
        if (l != 0) on = 1;
    }
    w->slideOn = on;
    FxCityMove(w, dt);
}

MRP_API void mrp_flt_view(World* w, const float* v6) { memcpy(w->view, v6, sizeof(float) * 6); }
// 聞く所 (null = 無し)
MRP_API void mrp_flt_ear(World* w, const float* p3) { w->earOn = p3 != nullptr; if (p3) memcpy(w->ear, p3, sizeof(float) * 3); }

// 船が落ちた所の爆発 (撃墜を決めた側が呼ぶ)
MRP_API void mrp_flt_explode(World* w, const float* p, float scale)
{
    // 直前に落とした船の速さを少し引き継ぐ (火の玉と煙が船の進んでいた向きへ流れる)
    V3 v = w->wreckAt == w->time ? ld(w->wreckV) : v3(0, 0, 0);
    FxExplode(w, ld(p), scale, 1, v);
}

// 撃たれた車 (p = 路面の上の車の真ん中)。kind 1 = 燃料に火が回って爆ぜ、燃え続ける・0 = 確かめ用の印 (短い光だけ)
MRP_API void mrp_flt_car(World* w, const float* p, int32_t kind)
{
    V3 c = ld(p);
    if (kind == 0)
    {
        static const uint8_t m0[4] = { 120, 255, 140, 0 }, m1[4] = { 40, 160, 60, 0 };
        Emit(w, 0, c + v3(0, 1.0f, 0), v3(0, 0, 0), 2.5f, 2.2f, 2.2f, 0, m0, m1);
        return;
    }
    FxExplode(w, c + v3(0, 1.2f, 0), 0.5f);
    AddLight(w, c + v3(0, 3, 0), 70.0f, 1.0f, 0.55f, 0.22f, 1.6f);
    V3 d = c - ld(w->camP);
    w->shake += 0.35f * clampf(1.0f - sqrtf(dot(d, d)) / 350.0f, 0, 1);
    CarFire& f = w->carFire[w->carFireNext];
    w->carFireNext = (w->carFireNext + 1) % MaxCarFires;
    st(f.p, c); f.age = 0; f.alive = 1;
}

MRP_API int32_t mrp_flt_size() { return (int32_t)sizeof(FrameArgs); }
MRP_API int32_t mrp_flt_part_size() { return (int32_t)sizeof(Part); }

MRP_API void mrp_flt_params(World* w, const float* v, int32_t n)
{
    if (n > MaxParams) n = MaxParams;
    memcpy(w->prm, v, sizeof(float) * n);
}

MRP_API int32_t mrp_flt_model(World* w, int32_t id, const Sphere* sph, int32_t n, const Marker* mk, int32_t m)
{
    if (id < 0 || id >= MaxModels) return 0;
    Model& md = w->model[id];
    md.sphN = n < MaxSpheres ? n : MaxSpheres;
    md.mkN = m < MaxMarkers ? m : MaxMarkers;
    memcpy(md.sph, sph, sizeof(Sphere) * md.sphN);
    memcpy(md.mk, mk, sizeof(Marker) * md.mkN);
    md.partN = 0;
    for (int i = 0; i < MaxMarkers; i++) md.mkPart[i] = -1;
    float b = 0;
    for (int i = 0; i < md.sphN; i++)
    {
        float d = len(ld(md.sph[i].c)) + md.sph[i].r;
        if (d > b) b = d;
    }
    md.bound = b;
    md.drawK = 1.0f;
    return md.sphN;
}

// 形 id を k 倍の大きさで使う (mrp_flt_model と mrp_flt_parts の後に 1 回)。当たりの球・印・部品の軸を k 倍にし、
// 長さを持つ印 (光の柱の届く距離など) も合わせる。描く側は Transform を k 倍にし、部品の動きと跡は形のファイルの大きさで受け取る
MRP_API void mrp_flt_model_scale(World* w, int32_t id, float k)
{
    if (!w || id < 0 || id >= MaxModels || !(k > 0.01f && k < 100.0f)) return;
    Model& md = w->model[id];
    float r = k / (md.drawK > 0 ? md.drawK : 1.0f);
    for (int i = 0; i < md.sphN; i++) { for (int a = 0; a < 3; a++) md.sph[i].c[a] *= r; md.sph[i].r *= r; }
    for (int i = 0; i < md.mkN; i++)
    {
        for (int a = 0; a < 3; a++) md.mk[i].p[a] *= r;
        if (md.mk[i].kind == 7 || md.mk[i].kind == 9) md.mk[i].id = (int32_t)(md.mk[i].id * r + 0.5f);
    }
    for (int i = 0; i < md.partN; i++) for (int a = 0; a < 3; a++) md.part[i].pivot[a] *= r;
    md.bound *= r;
    md.drawK = k;
}

// 化物の体の当たりを、描く形の頂点と面から作る (形を読んだ時に 1 回)。戻り = 置いた球の数
MRP_API int32_t mrp_flt_body_build(const uint8_t* verts, int32_t stride, int32_t vn, const uint32_t* idx, int32_t inN)
{
    return verts && idx && stride >= 24 ? BuildSolids(verts, stride, vn, idx, inN) : 0;
}

// 船がぶつかる化物の番号 (-1 = 体に当たりを持たない)
MRP_API void mrp_flt_body(World* w, int32_t idx)
{
    if (w) w->bodyShip = idx >= 0 && idx < MaxShips ? idx + 1 : 0;
}

// 船 idx が化物の体に触れている (または触れたばかり) か
MRP_API int32_t mrp_flt_body_touching(World* w, int32_t idx)
{
    return w && idx >= 0 && idx < MaxShips && w->ship[idx].bodyT > 0 ? 1 : 0;
}

// 点 p の周り r の球が、描いている化物 idx の体にどれだけ重なるか (0 = 触れていない)。n = 体から外への向き
MRP_API float mrp_flt_body_near(World* w, int32_t idx, const float* p, float r, float* n)
{
    if (!w || idx < 0 || idx >= MaxShips || !w->ship[idx].alive) return 0;
    V3 c = ld(p), nn = v3(0, 1, 0), at;
    float deep;
    if (!BodyTouch(w, w->ship[idx], c, r, &c, &r, 1, deep, nn, at)) return 0;
    if (n) st(n, nn);
    return deep;
}

// 線分 a→b (太さ r) が街の物に当たる所 (0..1・当たらなければ -1)。bld = 当たった棟 (-1 = 壊れない物か無し)
MRP_API float mrp_flt_seg(World* w, const float* a, const float* b, float r, int32_t* bld)
{
    if (bld) *bld = -1;
    if (!w || !w->city) return -1;
    int cb = -1; V3 cn;
    float t = CitySeg(w->city, ld(a), ld(b), r, &cb, &cn);
    if (t >= 0 && bld && cb >= 0) *bld = w->city->box[cb].bld;
    return t;
}

// 化物の光の柱の今の線 (描いている物と同じ: 出る所 3・向き 3・ビルや地面で止まった長さ 1)。柱が出ていなければ 0
MRP_API int32_t mrp_flt_abyss_seg(World* w, int32_t idx, float* out)
{
    if (!w || idx < 0 || idx >= MaxShips) return 0;
    Ship& s = w->ship[idx];
    if (!s.alive || s.model != 1 || s.abyssV <= 0.3f) return 0;
    V3 tp, td;
    if (!AbyssTip(w, s, tp, td)) return 0;
    st(out, tp); st(out + 3, td);
    out[6] = s.abyssLen;
    return 1;
}

// 船に付かない光の柱を置く・動かす (消すまで出続ける)。p = 出どころ・d = 向き・r = 外の光の半径 (0 以下で消す)
MRP_API void mrp_flt_free_beam(World* w, int32_t slot, const float* p, const float* d, float len, float r)
{
    if (!w || slot < 0 || slot >= MaxFreeBeams) return;
    FreeBeam& b = w->freeBeam[slot];
    if (r <= 0 || len <= 0 || !p || !d) { b.on = 0; return; }
    st(b.p, ld(p)); st(b.d, norm(ld(d), v3(0, 0, 1)));
    b.len = len; b.r = r; b.on = 1;
}

// 花の弾幕の花びら・光の筋を入れ替える (n = 0 で消す)。並びは flight.h の PetalStride / RayStride
MRP_API void mrp_flt_petals(World* w, const float* items, int32_t n)
{
    if (!w) return;
    if (n < 0 || !items) n = 0;
    if (n > MaxPetals) n = MaxPetals;
    if (n > 0) memcpy(w->petal, items, sizeof(float) * PetalStride * n);
    w->petalN = n;
}

MRP_API void mrp_flt_rays(World* w, const float* items, int32_t n)
{
    if (!w) return;
    if (n < 0 || !items) n = 0;
    if (n > MaxRays) n = MaxRays;
    if (n > 0) memcpy(w->ray, items, sizeof(float) * RayStride * n);
    w->rayN = n;
}

// 出ている船に付かない柱のうち一番太い物の線 (out = 出どころ 3・向き 3・長さ・外の光の半径)。無ければ 0
MRP_API int32_t mrp_flt_free_beam_seg(World* w, float* out)
{
    if (!w) return 0;
    int best = -1;
    for (int i = 0; i < MaxFreeBeams; i++)
        if (w->freeBeam[i].on && w->freeBeam[i].r > 2.0f && (best < 0 || w->freeBeam[i].r > w->freeBeam[best].r)) best = i;
    if (best < 0) return 0;
    const FreeBeam& b = w->freeBeam[best];
    out[0] = b.p[0]; out[1] = b.p[1]; out[2] = b.p[2]; out[3] = b.d[0]; out[4] = b.d[1]; out[5] = b.d[2];
    out[6] = b.len; out[7] = b.r;
    return 1;
}

// 化物の見えている顎の噛む点 (描く姿)。印が無ければ 0
MRP_API int32_t mrp_flt_abyss_bite(World* w, int32_t idx, float* out)
{
    if (!w || idx < 0 || idx >= MaxShips) return 0;
    Ship& s = w->ship[idx];
    if (!s.alive || s.model != 1) return 0;
    V3 p, d;
    if (!AbyssMarker(w, s, MkAbyssBite, p, d)) return 0;
    st(out, p);
    return 1;
}

// 根を張った化物が根を抜いて動く速さ (突進)。止める時は 0 を入れる (入れた値のまま動き続ける)
MRP_API void mrp_flt_drive(World* w, int32_t idx, const float* v)
{
    if (!w || idx < 0 || idx >= MaxShips) return;
    memcpy(w->ship[idx].driveV, v, 12);
}

// 船 idx を今の位置に根付かせる (on = 0 で外す)。向きは今の向きから始め、左右と上下だけ回る
MRP_API void mrp_flt_anchor(World* w, int32_t idx, int32_t on)
{
    if (!w || idx < 0 || idx >= MaxShips) return;
    Ship& s = w->ship[idx];
    s.anchored = on ? 1 : 0;
    V3 f = rot(ldq(s.q), v3(0, 0, 1));
    s.anchorYaw = atan2f(f.x, f.z);
    s.anchorPitch = asinf(clampf(f.y, -1, 1));
    s.v[0] = s.v[1] = s.v[2] = 0;
    s.bumpV[0] = s.bumpV[1] = s.bumpV[2] = 0;
    s.slipV[0] = s.slipV[1] = s.slipV[2] = 0;
    s.driveV[0] = s.driveV[1] = s.driveV[2] = 0;
    s.lagYaw = s.lagYawV = s.lagPitch = s.lagPitchV = 0;
}

// 動く部品と、印が乗る部品 (mkPart は印の数だけ・無ければ null)。mrp_flt_model の後に呼ぶ
MRP_API int32_t mrp_flt_parts(World* w, int32_t id, const Part* parts, int32_t n, const int32_t* mkPart, int32_t mkN)
{
    if (id < 0 || id >= MaxModels) return 0;
    Model& md = w->model[id];
    md.partN = n < 0 ? 0 : (n < MaxParts ? n : MaxParts);
    if (md.partN > 0) memcpy(md.part, parts, sizeof(Part) * md.partN);
    for (int i = 0; i < MaxMarkers; i++) md.mkPart[i] = (mkPart && i < mkN) ? mkPart[i] : -1;
    return md.partN;
}

MRP_API void mrp_flt_spawn(World* w, int32_t idx, int32_t model, int32_t team, int32_t remote, const float* p, const float* q, float hp)
{
    if (idx < 0 || idx >= MaxShips) return;
    Ship& s = w->ship[idx];
    memset(&s, 0, sizeof(Ship));
    s.alive = 1; s.model = model; s.team = team; s.remote = remote;
    memcpy(s.p, p, 12); memcpy(s.q, q, 16);
    memcpy(s.drawP, p, 12); memcpy(s.drawQ, q, 16); memcpy(s.poseQ, q, 16);
    s.hp = s.hpMax = hp;
    s.speed = w->prm[PCruise];
    s.boost = w->prm[PBoostMax];
    s.mzAge = s.tzAge[0] = s.tzAge[1] = 9.0f; // 出た瞬間に砲口が光らない
    // いつも掛かっている信号だけで決まる姿 (開いた花びらなど) から始める。0 から追わせると、出た瞬間に組んだままの姿が見える
    if (model >= 0 && model < MaxModels)
    {
        const Model& m = w->model[model];
        for (int i = 0; i < m.partN; i++) s.partV[i] = clampf(m.part[i].w[SgOne], m.part[i].lo, m.part[i].hi);
    }
    if (idx >= w->shipN) w->shipN = idx + 1;
}

MRP_API void mrp_flt_despawn(World* w, int32_t idx)
{
    if (idx < 0 || idx >= MaxShips) return;
    w->ship[idx].alive = 0;
}

MRP_API void mrp_flt_snap(World* w, int32_t idx, double t, const float* p, const float* v, const float* q)
{
    if (idx < 0 || idx >= MaxShips) return;
    Ship& s = w->ship[idx];
    if (s.snapN > 0 && t <= s.snap[s.snapN - 1].t) return; // 遅れて届いた古い状態は捨てる
    if (s.snapN == MaxSnaps)
    {
        memmove(&s.snap[0], &s.snap[1], sizeof(Snap) * (MaxSnaps - 1));
        s.snapN--;
    }
    Snap& sn = s.snap[s.snapN++];
    sn.t = t; memcpy(sn.p, p, 12); memcpy(sn.v, v, 12); memcpy(sn.q, q, 16);
}

MRP_API void mrp_flt_bolt(World* w, int32_t owner, const float* p, const float* v, float life, float dmg)
{
    SpawnBolt(w, owner, ld(p), ld(v), life, dmg, 0);
    // 遠くの船が撃った弾も砲口が光る (主砲は全部の砲口から同時に撃つので船ごとの時刻 1 つ)
    if (owner >= 0 && owner < MaxShips && w->ship[owner].alive && w->ship[owner].mzAge > 0.03f)
    {
        Ship& s = w->ship[owner];
        s.mzAge = 0; s.mzBig = 0; s.mzSeed = w->rng;
    }
}

// 遠くの船が主砲を撃った: 今描いている姿の砲口から、見た目だけの弾 (当たりは撃った人の画面で決める) を出す
MRP_API void mrp_flt_fire(World* w, int32_t idx, int32_t big)
{
    if (idx < 0 || idx >= MaxShips) return;
    Ship& s = w->ship[idx];
    if (!s.alive) return;
    // 砲口は見えている姿の位置から、向きは本当の弾道 (撃った人の画面で当たりを決める向き) へ
    FireMain(w, s, idx, ld(s.drawP), ldq(s.drawQ), ld(s.v), rot(ldq(s.q), v3(0, 0, 1)), big != 0, 0);
}

// 横転の回避の残り (向き付き: 右 = 正・左 = 負・回避していなければ 0)。遠くの船へ送る
MRP_API float mrp_flt_get_dodge(World* w, int32_t idx)
{
    if (idx < 0 || idx >= MaxShips) return 0;
    const Ship& s = w->ship[idx];
    return s.dodgeT > 0 ? (float)s.dodgeDir * s.dodgeT : 0.0f;
}

// 遠くの船の回避の残りを入れる (届いた値)。回避の間は弾を弾き、回る姿も出る
MRP_API void mrp_flt_set_dodge(World* w, int32_t idx, float signedT)
{
    if (idx < 0 || idx >= MaxShips) return;
    Ship& s = w->ship[idx];
    if (!s.alive || !s.remote) return;
    float t = signedT < 0 ? -signedT : signedT;
    if (t <= 0) return;
    if (s.dodgeT <= 0) s.grazed = 0;
    s.dodgeT = t;
    s.dodgeDir = signedT < 0 ? -1 : 1;
}

// 船の中から決める部品の目標 (which = Aux の番号)
MRP_API void mrp_flt_aux(World* w, int32_t idx, int32_t which, float v)
{
    if (idx < 0 || idx >= MaxShips || which < 0 || which >= AuxCount) return;
    w->ship[idx].aux[which] = v;
}

// 外から押す速さ (世界の向き・ぶつかった跳ね返りと同じ所へ入れて、すぐ減る)。化物の舌に引かれる間は毎フレーム入れ直す
MRP_API void mrp_flt_bump(World* w, int32_t idx, const float* v)
{
    if (idx < 0 || idx >= MaxShips) return;
    memcpy(w->ship[idx].bumpV, v, 12);
}

// 印 (kind, id) の今の位置と向き (動く部品に乗っていればその動きの後)。無ければ 0
static int MarkerNow(World* w, const Ship& s, int kind, int id, V3& pos, V3& dir)
{
    const Model& m = w->model[s.model];
    for (int i = 0; i < m.mkN; i++)
    {
        const Marker& mk = m.mk[i];
        if (mk.kind != kind || mk.id != id) continue;
        V3 lp = ld(mk.p), ldv = ld(mk.d);
        int pi = m.mkPart[i];
        if (pi >= 0 && pi < m.partN)
        {
            Xf xf[MaxParts];
            PartXfs(w, s, xf);
            lp = rot(xf[pi].q, lp * xf[pi].s) + xf[pi].t;
            ldv = rot(xf[pi].q, ldv);
        }
        Q4 q = ldq(s.drawQ);
        pos = ld(s.drawP) + rot(q, lp);
        dir = norm(rot(q, ldv), rot(q, v3(0, 0, 1)));
        return 1;
    }
    return 0;
}

// 砲台の砲身 barrel から、砲口の向きへ小惑星を撃つ光線を出す (range 先で小惑星が砕ける)。砲身が後ろへ揺れる
MRP_API int32_t mrp_flt_turret(World* w, int32_t idx, int32_t barrel, float range)
{
    if (idx < 0 || idx >= MaxShips || barrel < 0 || barrel > 1) return 0;
    Ship& s = w->ship[idx];
    if (!s.alive) return 0;
    V3 p, d;
    if (!MarkerNow(w, s, MkTurret, barrel, p, d)) return 0;
    float sp = w->prm[PBoltSpeed] * 0.8f;
    if (sp < 1) sp = 1;
    float travel = range / sp;
    SpawnBolt(w, idx, p, d * sp + ld(s.v), travel, 0, 0, 1);
    s.shotPulse[barrel] = 1;
    s.tzAge[barrel] = 0;
    // 狙った小惑星 (光線が届くまで見えている大きな岩。消え始めが光線の届く時と重なるよう寿命を延ばし、残りは砕けた砂に隠れる)
    static const uint8_t rockA[4] = { 118, 106, 94, 252 }, rockB[4] = { 118, 106, 94, 252 };
    V3 at = p + (d * sp + ld(s.v)) * travel;
    float rs = rr(w, 3.6f, 5.0f);
    Emit(w, 2, at, rdir(w) * 0.8f, travel / 0.6f, rs, rs, 0, rockA, rockB);
    return 1;
}

// ゴミの口からゴミを捨てる
MRP_API int32_t mrp_flt_garbage(World* w, int32_t idx)
{
    if (idx < 0 || idx >= MaxShips) return 0;
    Ship& s = w->ship[idx];
    if (!s.alive) return 0;
    V3 p, d;
    if (!MarkerNow(w, s, MkHatch, 0, p, d)) return 0;
    FxGarbage(w, p, d, ld(s.v));
    return 1;
}

// 大きな一撃を受けた船 (dir = 押す向き・世界)。push = 1 なら自分の船として本当に押し出す
MRP_API void mrp_flt_breach(World* w, int32_t idx, const float* dir, float power, int32_t push)
{
    if (idx < 0 || idx >= MaxShips) return;
    FxBreach(w, idx, ld(dir), power, push);
}

// 落ちた船を散らす (消す前に呼ぶ)
MRP_API void mrp_flt_wreck(World* w, int32_t idx)
{
    if (idx < 0 || idx >= MaxShips) return;
    FxWreck(w, idx);
}

// 船体と街の傷をシェーダの配列へ (変わった配列のビットを返す: 1 = 撃たれた跡・2 = 潰れ・4 = ひび)。
//   撃たれた跡: 船ごとに MaxScars 個 × 4 = 船の中の位置 xyz・w = 半径の整数部 + 熱 (0..0.99)。跡の無い枠は半径 0
//   潰れ: 番号 0..PartShips-1 の船ごとに MaxDents 個 × 2 = (接触点 xyz・欠けた所の横の広がり) (押し込む向き xyz・深さ)。無い枠は半径 0
//   ひび: MaxCracks 個 × 2 = (場面の原点から測った位置 xyz・今の半径) (壁の法線 xyz・種 + 強さ 0..0.99)。半径は当たってから広がる
static bool Put(float* o, const float* v, int n)
{
    bool ch = false;
    for (int j = 0; j < n; j++) { if (o[j] != v[j]) ch = true; o[j] = v[j]; }
    return ch;
}

MRP_API int32_t mrp_flt_marks(World* w, float* scarOut, float* dentOut, float* crackOut)
{
    int bits = 0;
    for (int k = 0; scarOut && k < MaxShips; k++)
        for (int i = 0; i < MaxScars; i++)
        {
            const Ship& s = w->ship[k];
            float v[4] = { 0, 0, 0, 0 };
            if (s.alive && i < s.scarN)
            {
                float dk = w->model[s.model].drawK > 0 ? w->model[s.model].drawK : 1.0f;
                v[0] = s.scarP[i][0] / dk; v[1] = s.scarP[i][1] / dk; v[2] = s.scarP[i][2] / dk;
                v[3] = floorf(s.scarR[i] / dk + 0.5f) + fminf(s.scarHeat[i], 0.99f);
            }
            if (Put(scarOut + (k * MaxScars + i) * 4, v, 4)) bits |= 1;
        }
    for (int k = 0; dentOut && k < PartShips; k++)
        for (int i = 0; i < MaxDents; i++)
        {
            const Ship& s = w->ship[k];
            float v[8] = { 0, 0, 0, 0, 0, 0, 0, 0 };
            if (s.alive && i < s.dentN && s.dentD[i] > 0.01f)
            {
                v[0] = s.dentP[i][0]; v[1] = s.dentP[i][1]; v[2] = s.dentP[i][2]; v[3] = s.dentR[i];
                v[4] = s.dentA[i][0]; v[5] = s.dentA[i][1]; v[6] = s.dentA[i][2]; v[7] = s.dentD[i];
            }
            if (Put(dentOut + (k * MaxDents + i) * 8, v, 8)) bits |= 2;
        }
    for (int i = 0; crackOut && i < MaxCracks; i++)
    {
        const Crack& c = w->crack[i];
        float v[8] = { 0, 0, 0, 0, 0, 0, 0, 0 };
        if (c.alive)
        {
            // ひびは中心から走る (速さは落ちていく)
            float g = clampf(((float)w->time - c.born) / CrackGrowSec, 0.0f, 1.0f);
            float grow = 1.0f - (1.0f - g) * (1.0f - g);
            v[0] = c.p[0]; v[1] = c.p[1]; v[2] = c.p[2]; v[3] = c.r * fmaxf(grow, 0.05f);
            v[4] = c.n[0]; v[5] = c.n[1]; v[6] = c.n[2]; v[7] = (float)c.seed + c.k;
        }
        if (Put(crackOut + i * 8, v, 8)) bits |= 4;
    }
    return bits;
}

// 他の人の船の潰れ (届いた電文から)。lp = 形の座標の接触点・a = 押し込む向き・vol = その面の合計の体積 (深さは同じ形の球から解く)
MRP_API void mrp_flt_add_dent(World* w, int32_t idx, const float* lp, const float* a, float vol)
{
    if (idx < 0 || idx >= PartShips || !w->ship[idx].alive) return;
    if (!(vol > 0.0f) || vol > 5000.0f) return;
    Ship& s = w->ship[idx];
    float dk = w->model[s.model].drawK > 0 ? w->model[s.model].drawK : 1.0f;
    CrushSet(w->model[s.model], dk, s, v3(lp[0], lp[1], lp[2]), norm(v3(a[0], a[1], a[2]), v3(0, 0, -1)), vol, false);
}

// 他の人がぶつけた壁のひび (届いた電文から)。p = 場面の原点から測った位置
MRP_API void mrp_flt_add_crack(World* w, const float* p, const float* n, float impact, int32_t bld, int32_t seed)
{
    if (!(impact > 0.0f) || impact > 400.0f) return;
    AddCrack(w, v3(p[0], p[1], p[2]), norm(v3(n[0], n[1], n[2]), v3(0, 1, 0)), impact, bld, seed);
}

// 根が路面を押し割って進む所 (映像・見た目だけ): 剥がれた舗装の板と下の土が両脇へめくれ上がって転がり、砕けた粉が根の後ろへ巻き上がる。
// dir = 根の進む向き・k = 強さ (1 = 太い根が走っている・2 以上 = 持ち上げた先を叩き付けた一撃)
MRP_API void mrp_flt_ground_rip(World* w, const float* p, const float* dir, float k)
{
    if (!w || !(k > 0.0f) || k > 4.0f) return;
    static const uint8_t slab0[4] = { 60, 56, 58, 245 }, slab1[4] = { 34, 31, 33, 225 };
    static const uint8_t soil0[4] = { 62, 44, 36, 240 }, soil1[4] = { 30, 22, 20, 220 };
    static const uint8_t dust0[4] = { 92, 80, 76, 150 }, dust1[4] = { 26, 22, 22, 0 };
    V3 c = ld(p), d = norm(ld(dir), v3(0, 0, -1));
    V3 side = norm(cross(v3(0, 1, 0), d), v3(1, 0, 0));
    float fx = w->fxScale;
    int slabs = (int)((1.5f + 3.0f * k) * fx + 0.5f);
    for (int i = 0; i < slabs; i++)
    {
        float sgn = (i & 1) ? 1.0f : -1.0f;
        V3 out = norm(side * (sgn * rr(w, 0.5f, 1.2f)) + v3(0, rr(w, 0.7f, 1.6f), 0) + d * rr(w, -0.2f, 0.7f), v3(0, 1, 0));
        float sz = rr(w, 1.0f, 2.8f) * (0.7f + 0.45f * k);
        bool soil = i % 3 == 0;
        Emit(w, 2, c + side * (sgn * rr(w, 2.0f, 9.0f)) + v3(0, rr(w, 0.5f, 2.0f), 0), out * rr(w, 12.0f, 26.0f + 22.0f * k), rr(w, 3.0f, 5.0f),
             sz, sz * 0.9f, 0.05f, soil ? soil0 : slab0, soil ? soil1 : slab1)->g = Gravity;
    }
    int puffs = (int)(1.0f * fx + 0.8f * k + 0.5f);
    for (int i = 0; i < puffs; i++)
        Emit(w, 7, c + side * rr(w, -8.0f, 8.0f) + v3(0, rr(w, 1.0f, 5.0f), 0) - d * rr(w, 0.0f, 10.0f),
             d * rr(w, -12.0f, -3.0f) + v3(rr(w, -4.0f, 4.0f), rr(w, 3.0f, 8.0f + 5.0f * k), rr(w, -4.0f, 4.0f)), rr(w, 2.5f, 4.5f),
             rr(w, 5.0f, 9.0f) * (0.7f + 0.4f * k), rr(w, 20.0f, 32.0f) * (0.6f + 0.45f * k), 0.5f, dust0, dust1);
}

// 太い根に締められた船体 (映像・見た目だけ): 擦れた所から火花が散り、剥がれた塗装と樹皮の欠片が落ちる。
// p = 場面の位置・dir = 船体から外への向き・k = 強さ
MRP_API void mrp_flt_hull_grip(World* w, const float* p, const float* dir, float k)
{
    if (!w || !(k > 0.0f) || k > 4.0f) return;
    static const uint8_t sp0[4] = { 255, 236, 190, 0 }, sp1[4] = { 255, 96, 30, 0 };
    static const uint8_t chip0[4] = { 120, 138, 140, 250 }, chip1[4] = { 52, 58, 62, 230 };
    static const uint8_t bark0[4] = { 92, 66, 64, 250 }, bark1[4] = { 40, 28, 30, 230 };
    static const uint8_t dust0[4] = { 120, 104, 100, 110 }, dust1[4] = { 34, 28, 30, 0 };
    V3 c = ld(p), d = norm(ld(dir), v3(0, 1, 0));
    float fx = w->fxScale;
    int sparks = (int)(16.0f * k * fx + 2.0f);
    for (int i = 0; i < sparks; i++)
    {
        V3 u = norm(d * rr(w, 0.2f, 1.0f) + rdir(w), d);
        Particle* q = Emit(w, 1, c + rdir(w) * rr(w, 0.0f, 1.0f), u * rr(w, 7.0f, 24.0f), rr(w, 0.18f, 0.5f), rr(w, 0.18f, 0.42f), 0.08f, 0.8f, sp0, sp1);
        if (q) q->g = Gravity;
    }
    int chips = (int)(5.0f * k * fx + 1.0f);
    for (int i = 0; i < chips; i++)
    {
        V3 u = norm(d + rdir(w) * 0.8f, d);
        float sz = rr(w, 0.08f, 0.22f);
        bool bark = (i & 1) != 0;
        Particle* q = Emit(w, 2, c, u * rr(w, 3.0f, 9.0f), rr(w, 1.0f, 2.0f), sz, sz * 0.9f, 0.1f, bark ? bark0 : chip0, bark ? bark1 : chip1);
        if (q) q->g = Gravity;
    }
    int puffs = (int)(1.5f * k * fx + 0.5f);
    for (int i = 0; i < puffs; i++)
        Emit(w, 7, c, d * rr(w, 3.0f, 9.0f) + rdir(w) * 3.0f, rr(w, 0.7f, 1.4f), rr(w, 0.7f, 1.3f), rr(w, 2.2f, 4.0f), 0.8f, dust0, dust1);
}

// 縒った太い根を、芯の点の並びに沿った 1 本のつながった網で書く (曲げても節の切れ目が出ない)。
// 芯の点の間は滑らかな曲線で 2 つに分け、輪ごとに 3 本の蔓の断面を置く。頂点は船の形と同じ並び (28 バイト)。
// pts = n 個 (2..RootMaxPts) × 4 (位置 3・太さ)・k = 太さの倍率・out = 頂点。返り値 = 頂点の数 (輪の数 × RootRing)
const int RootMaxPts = 96, RootSub = 2, RootCores = 3, RootSides = 11, RootRing = RootCores * RootSides;
MRP_API int32_t mrp_flt_root_ring() { return RootRing; }
MRP_API int32_t mrp_flt_root_tube(const float* pts, int32_t n, float rk, uint8_t* out, int32_t cap)
{
    if (!pts || !out || n < 2 || n > RootMaxPts) return 0;
    const int rings = (n - 1) * RootSub + 1;
    if (rings * RootRing > cap) return 0;
    static thread_local V3 line[(RootMaxPts - 1) * RootSub + 1];
    auto at = [&](int i) { return ld(pts + (i < 0 ? 0 : i > n - 1 ? n - 1 : i) * 4); };
    for (int i = 0; i < n - 1; i++)
    {
        V3 a = at(i - 1), b = at(i), c = at(i + 1), d = at(i + 2);
        line[i * RootSub] = b;
        // 中点 (前後の点の向きを引き継ぐ曲線)
        line[i * RootSub + 1] = (b + c) * 0.5625f - (a + d) * 0.0625f;
    }
    line[rings - 1] = at(n - 1);
    V3 tip = line[rings - 1];
    V3 t = norm(line[1] - line[0], v3(0, 1, 0));
    V3 u = norm(cross(fabsf(t.y) < 0.9f ? v3(0, 1, 0) : v3(1, 0, 0), t), v3(1, 0, 0));
    float turn = 0.0f;   // 太さで割った道のり (蔓の縒りと節の間隔は太さに合わせる)
    const float tipR = fmaxf(pts[(n - 1) * 4 + 3] * rk, 1e-3f);
    float ca[RootSides], sa[RootSides];
    for (int j = 0; j < RootSides; j++) { ca[j] = cosf(6.2831853f * j / RootSides); sa[j] = sinf(6.2831853f * j / RootSides); }
    uint8_t* o = out;
    auto s8 = [](float x) { return (uint8_t)(int8_t)clampf(x * 127.0f, -127.0f, 127.0f); };
    for (int i = 0; i < rings; i++)
    {
        V3 nt = norm(line[i + 1 < rings ? i + 1 : i] - line[i > 0 ? i - 1 : 0], t);
        const float* rp = pts + (i / RootSub) * 4;
        float r = fmaxf(((i % RootSub) ? (rp[3] + rp[7]) * 0.5f : rp[3]) * rk, 1e-3f);
        if (i > 0) turn += len(line[i] - line[i - 1]) / r;
        t = nt;
        u = norm(u - t * dot(u, t), u); // 前の輪の向きを引き継いで、捩れを出さない
        V3 v = cross(t, u);
        float toTip = len(line[i] - tip) / (tipR * 5.0f);
        // 伸び切っていない間は、先に重なった点の分だけ先を尖らせる
        float rad = r * (toTip >= 1.0f ? 1.0f : sqrtf(clampf(toTip, 0.0004f, 1.0f)));
        for (int q = 0; q < RootCores; q++)
        {
            float an = turn * 0.48f + 2.0943951f * q, ac = cosf(an), as = sinf(an);
            V3 off = u * ac + v * as;             // 束の芯から蔓の芯への向き
            float knot = sinf(turn * 0.43f + q * 2.1f);
            knot = knot > 0 ? knot * knot * knot : 0;
            float cr = rad * (0.56f + 0.10f * knot + 0.05f * sinf(turn * 1.1f + q * 4.0f));
            V3 cc = line[i] + off * (rad * 0.48f);
            float tone = 0.5f + 0.5f * sinf(turn * 0.32f + q * 1.9f);
            for (int j = 0; j < RootSides; j++)
            {
                // 樹皮の縦の筋: 角ごとに決まった太さと色が、長さに沿ってゆっくり変わる。つやは出さない
                float f0 = sinf(j * 2.4f + q * 1.7f), f1 = sinf(turn * (0.21f + 0.05f * (j % 3)) + j * 4.1f + q);
                V3 nn = u * ca[j] + v * sa[j];
                V3 p = cc + nn * (cr * (1.0f + 0.10f * f0 + 0.05f * f1));
                float bark = 0.86f + 0.24f * f0 * (0.6f + 0.4f * f1);
                float open = clampf(0.62f + 0.38f * dot(nn, off), 0, 1); // 蔓どうしの谷は暗い
                memcpy(o, &p, 12);
                V3 sn = norm(nn + (v * ca[j] - u * sa[j]) * (0.30f * f0), nn);
                o[12] = s8(sn.x); o[13] = s8(sn.y); o[14] = s8(sn.z); o[15] = 0; // 材質 0 = つやの無い面
                o[16] = (uint8_t)((86.0f + 30.0f * tone) * open * bark);
                o[17] = (uint8_t)((60.0f + 24.0f * tone) * open * bark);
                o[18] = (uint8_t)((58.0f + 22.0f * tone) * open * bark);
                o[19] = 255;
                o[20] = s8(nn.x * 0.75f); o[21] = s8(nn.y * 0.75f); o[22] = s8(nn.z * 0.75f); o[23] = 0;
                memset(o + 24, 0, 4);
                o += 28;
            }
        }
    }
    return rings * RootRing;
}

// 見た目だけの粒の数の倍率 (端末ごと)。当たり・潰れ・ひびの大きさは変えない
MRP_API void mrp_flt_fx_scale(World* w, float s) { w->fxScale = clampf(s, 0.1f, 1.0f); }

// 化物が電気を吸う前線 (8 個: 巣の xz・放電の前線の半径・放電の強さ・溜めの強さ・閃光の前線の半径・閃光の強さ・空き)
MRP_API void mrp_flt_sag(World* w, const float* v8) { memcpy(w->sag, v8, sizeof(float) * 8); }

// 化物の力が起こす風の場 (12 個・並びは World::wx)
MRP_API void mrp_flt_wind(World* w, const float* v12) { memcpy(w->wx, v12, sizeof(float) * 12); }

// 確かめ用: 点 p (場面の座標) の風
MRP_API void mrp_flt_wind_at(World* w, const float* p, float* out)
{
    V3 v = WindAt(w, v3(p[0], p[1], p[2]));
    out[0] = v.x; out[1] = v.y; out[2] = v.z;
}

MRP_API void mrp_flt_hp(World* w, int32_t idx, float hp)
{
    if (idx < 0 || idx >= MaxShips) return;
    w->ship[idx].hp = hp;
}

// 船の今の状態 (送る用): 位置 3・速さ 3・四元数 4
MRP_API void mrp_flt_get(World* w, int32_t idx, float* out)
{
    if (idx < 0 || idx >= MaxShips) return;
    Ship& s = w->ship[idx];
    memcpy(out, s.p, 12); memcpy(out + 3, s.v, 12); memcpy(out + 6, s.q, 16);
}

// ---- 台本どおりの映像 ----
// 軌道の表 (.mrpa・小さい方から):
//   'MRPA'・版 (1)・刻み (Hz)・コマ数・軌道の数・出来事の数
//   軌道ごと: 種類 (0 = カメラ / 1 = 船)・相手 (船の番号・-1 = 自分の船)・足す数値の数 → コマ数 × (位置 3 + 向き 4 + 足す数値)
//     カメラの足す数値: 0 = 縦の画角 (度)・1 = このコマがカットの頭なら 1 (前のコマとの間を補わない)
//     船の足す数値 (無くてもよい): 0 = 噴射の強さ (0..1・0 で火が消える・負 = 速さの信号に任せる)
//   出来事ごと: 時刻 (秒)・番号
// 船は 1 本の続いた飛行として動かし、切り替わるのはカメラだけ (炎・軌跡・部品のばねがカットをまたいで飛ばない)
struct CineHead { uint32_t magic, ver; float rate; int32_t frames, tracks, events; };
struct CineTrack { int32_t kind, target, extra; };

static bool CineOk(const uint8_t* d, int32_t len)
{
    if (!d || len < (int32_t)sizeof(CineHead)) return false;
    CineHead h; memcpy(&h, d, sizeof(h));
    if (h.magic != 0x4150524Du || h.ver != 1 || !(h.rate >= 1.0f && h.rate <= 240.0f)) return false;
    if (h.frames < 2 || h.frames > 100000 || h.tracks < 0 || h.tracks > 16 || h.events < 0 || h.events > 1024) return false;
    int64_t at = sizeof(CineHead);
    for (int i = 0; i < h.tracks; i++)
    {
        if (at + (int64_t)sizeof(CineTrack) > len) return false;
        CineTrack t; memcpy(&t, d + at, sizeof(t));
        if (t.extra < 0 || t.extra > 16) return false;
        at += sizeof(CineTrack) + (int64_t)h.frames * (7 + t.extra) * 4;
    }
    at += (int64_t)h.events * 8;
    return at <= len;
}

static void CineStop(World* w)
{
    w->cineOn = 0; w->cineCam = 0; w->cineShip = 0;
}

// 表の今の時刻の姿勢を当てる (フレームの頭・刻みの前)。動かしている船の番号のビットを返す (0 = 無し)
static int CineApply(World* w, int local, float dt)
{
    w->cineCam = 0; w->cineShip = 0;
    if (!w->cineOn || !w->cine) return 0;
    CineHead h; memcpy(&h, w->cine, sizeof(h));
    float end = (float)(h.frames - 1) / h.rate;
    if (w->cineOn == 1) w->cineT += dt;
    bool done = w->cineT >= end;
    float t = clampf(w->cineT, 0, end);
    float f = t * h.rate;
    int i0 = (int)f; if (i0 > h.frames - 2) i0 = h.frames - 2;
    float u = clampf(f - (float)i0, 0, 1);
    const uint8_t* at = w->cine + sizeof(CineHead);
    for (int k = 0; k < h.tracks; k++)
    {
        CineTrack tr; memcpy(&tr, at, sizeof(tr));
        int stride = 7 + tr.extra;
        const uint8_t* rows = at + sizeof(CineTrack);
        at = rows + (size_t)h.frames * stride * 4;
        float a[23], b[23];
        memcpy(a, rows + (size_t)i0 * stride * 4, (size_t)stride * 4);
        memcpy(b, rows + (size_t)(i0 + 1) * stride * 4, (size_t)stride * 4);
        if (tr.kind == 0)
        {
            float uu = (tr.extra >= 2 && b[8] > 0.5f) ? 0.0f : u; // 次のコマがカットの頭なら、今のコマのまま持つ
            st(w->cineCamP, lerp(ld(a), ld(b), uu));
            stq(w->cineCamQ, qslerp(ldq(a + 3), ldq(b + 3), uu));
            w->cineFov = tr.extra >= 1 ? a[7] + (b[7] - a[7]) * uu : w->prm[PFov];
            w->cineCam = 1;
        }
        else if (tr.kind == 1)
        {
            int idx = tr.target < 0 ? local : tr.target;
            if (idx < 0 || idx >= w->shipN || !w->ship[idx].alive) continue;
            Ship& s = w->ship[idx];
            V3 p = lerp(ld(a), ld(b), u);
            V3 v = (ld(b) - ld(a)) * h.rate;
            st(s.p, p);
            st(s.v, w->cineOn == 1 ? v : v3(0, 0, 0));
            stq(s.q, qslerp(ldq(a + 3), ldq(b + 3), u));
            s.speed = len(v);
            // 向きは表が全部決める: 操縦の回る速さ・回避・宙返りの残りを消して、描く姿が勝手に傾かないようにする
            s.yawV = s.pitchV = s.rollV = 0; s.dodgeT = 0; s.uturnT = 0;
            s.cineThrOn = tr.extra >= 1 && a[7] >= 0.0f ? 1 : 0;
            if (s.cineThrOn) s.cineThr = clampf(a[7] + (b[7] - a[7]) * u, 0, 1);
            w->cineShip |= 1 << idx;
        }
    }
    // 出来事: 前に出し終えた時刻から今までの分を出す (止めている間と巻き戻しでは出さない)
    if (w->cineOn == 1)
    {
        for (int i = 0; i < h.events; i++)
        {
            float et; int32_t id;
            memcpy(&et, at + (size_t)i * 8, 4); memcpy(&id, at + (size_t)i * 8 + 4, 4);
            if (et > w->cinePrevT && et <= w->cineT) Emit(w, EvCine, id, 0, 0, ld(w->cineCamP), et);
        }
        w->cinePrevT = w->cineT;
    }
    int ship = w->cineShip;
    if (done && w->cineOn == 1)
    {
        // 終わり: カメラを普段の追う形へ返す。-1 の出来事で C# に知らせる
        Emit(w, EvCine, -1, 0, 0, ld(w->cineCamP), end);
        w->cineOn = 0;
    }
    return ship;
}

MRP_API int32_t mrp_flt_cine_load(World* w, const uint8_t* d, int32_t len)
{
    if (!w) return 0;
    CineStop(w);
    free(w->cine); w->cine = nullptr; w->cineLen = 0;
    if (!CineOk(d, len)) return 0;
    w->cine = (uint8_t*)malloc((size_t)len);
    if (!w->cine) return 0;
    memcpy(w->cine, d, (size_t)len);
    w->cineLen = len;
    return 1;
}

// op: 0 = やめる / 1 = t から再生 / 2 = t で止めて見せ続ける / 3 = 今の時刻で止める・続ける
MRP_API float mrp_flt_cine_ctl(World* w, int32_t op, float t)
{
    if (!w || !w->cine) return -1.0f;
    if (op == 0) CineStop(w);
    else if (op == 1) { w->cineOn = 1; w->cineT = t; w->cinePrevT = t - 1e-4f; }
    else if (op == 2) { w->cineOn = 2; w->cineT = t; w->cinePrevT = t; }
    else if (op == 3 && w->cineOn) { w->cineOn = w->cineOn == 1 ? 2 : 1; w->cinePrevT = w->cineT; }
    return w->cineOn ? w->cineT : -1.0f;
}

MRP_API void mrp_flt_frame(FrameArgs* a)
{
    World* w = a->w;
    // 出来事はフレームの間 (mrp_flt_fire など) に積んだ物も返すので、ここでは消さず返した後に消す
    float dt = a->dt;
    if (dt > 0.1f) dt = 0.1f;
    if (dt < 0) dt = 0;
    if (w->prm[PTimeScale] > 0) dt *= w->prm[PTimeScale];
    w->acc += dt;
    w->quakeT += dt;
    if (w->quakeT > 600.0f) w->quakeT -= 600.0f;
    int steps = 0;
    for (int k = 0; k < w->shipN; k++)
        if (w->ship[k].alive && w->ship[k].remote)
        {
            PoseRemote(w, w->ship[k], a->now);
            Signals(w, w->ship[k], dt);
        }
    int cineShip = CineApply(w, a->local, dt);
    if (a->in.dodge) w->latchDodge = a->in.dodge;
    if (a->in.uturn) w->latchUTurn = a->in.uturn;
    while (w->acc >= Step && steps < MaxSteps)
    {
        a->in.dodge = w->latchDodge; a->in.uturn = w->latchUTurn;
        w->acc -= Step;
        w->time += Step;
        for (int k = 0; k < w->shipN; k++)
        {
            Ship& s = w->ship[k];
            if (!s.alive || s.remote || ((cineShip >> k) & 1)) continue; // 映像が動かす船は表の姿勢のまま
            Input none = {};
            StepLocal(w, s, k, k == a->local ? a->in : none, Step);
        }
        StepBolts(w, a->local, Step);
        StepRuins(w, Step);
        StepDebris(w, Step);
        StepBurns(w, Step);
        StepCarFires(w, Step);
        StepDamage(w, Step);
        StepFrags(w, Step);
        StepLateBooms(w);
        StepParticles(w, Step);
        for (int k = 0; k < w->shipN; k++)
        {
            Ship& s = w->ship[k];
            if (!s.alive) continue;
            if (s.remote && s.dodgeT > 0) s.dodgeT -= Step; // 遠くの船の回避の残り (自分の船は StepLocal で減る)
            DrawPose(w, s, k, Step);
            if (!s.remote) Signals(w, s, Step);
            StepParts(w, s, Step);
            StepExhaust(w, s, k, k == a->local, Step);
            StepRcs(w, s, Step);
            StepAbyss(w, s, k, Step);
            s.mzAge += Step; s.tzAge[0] += Step; s.tzAge[1] += Step;
        }
        for (int i = 0; i < MaxLights; i++)
        {
            FlashLight& L = w->light[i];
            if (L.alive && (L.age += Step) >= L.life) L.alive = 0;
        }
        steps++;
        // 押した瞬間の入力 (回避・宙返り) は 1 刻みで使い切る (刻みが 0 回のフレームでは次のフレームまで持つ)
        w->latchDodge = 0; w->latchUTurn = 0;
    }
    if (steps == MaxSteps) w->acc = 0;
    // 霧と塵を流す量: 自分の船の所の風を積む (場ごと平行に流す・遠くの風の違いは見た目では追わない)。霧雨は 1 秒に 7 m 落ちる
    if (w->wx[11] > 0 && a->local >= 0 && a->local < w->shipN)
    {
        V3 wv = WindAt(w, ld(w->ship[a->local].p));
        float d3[3] = { wv.x, wv.y, wv.z };
        // 巻き戻しの周期は霧の升 120・塵の箱 180・雨の箱 18 / 46 / 120 の公倍数 (巻き戻した瞬間に模様が跳ばない)
        for (int k = 0; k < 3; k++) w->windAcc[k] = (float)fmod(w->windAcc[k] + d3[k] * dt, 8280.0);
    }
    if (w->wx[10] > 0) w->rainAcc = (float)fmod(w->rainAcc + RainFall * dt, 8280.0);
    a->steps = steps;
    // 描く位置 = 最後の刻み + 刻みの余りの分だけ進めた所 (画面の更新が刻みと合わない時のがたつきを消す)
    for (int k = 0; k < w->shipN; k++)
    {
        Ship& s = w->ship[k];
        if (!s.alive) continue;
        if (steps == 0 && s.remote) DrawPose(w, s, k, 0);
        st(s.drawP, s.remote ? ld(s.p) : ld(s.p) + ld(s.v) * w->acc);
        Q4 pq = ldq(s.poseQ);
        bool posed = pq.x * pq.x + pq.y * pq.y + pq.z * pq.z + pq.w * pq.w > 0.5f; // 最初の刻みの前は未設定
        if (!s.remote && posed) stq(s.drawQ, pq);
        if (!s.remote && posed && s.uturnT <= 0 && w->acc > 0)
        {
            // 描く向きも刻みの余りの分だけ回して進める (画面の更新が刻みより速いと、遅れて追うカメラは滑らかで船の回りだけが段になる)
            // 根を張った形の体は上下を向かない (描く姿は水平の向きから作っている) ので、差もその向きから取る
            Q4 q = s.anchored ? AnchorBodyQ(s) : ldq(s.q), dq = qmul({ -q.x, -q.y, -q.z, q.w }, ldq(s.poseQ));
            Q4 e = qmul(qmul(q, qaxis(v3(1, 0, 0), s.anchored ? 0.0f : -s.pitchV * w->acc)), qaxis(v3(0, 1, 0), s.yawV * w->acc));
            e = qmul(e, qaxis(v3(0, 0, 1), -s.rollV * w->acc));
            stq(s.drawQ, qnorm(qmul(e, dq)));
        }
    }
    StepSag(w, dt);
    Camera(w, a->local, dt);
    // 被弾で押されたずれはカメラが追わない所で足す (カメラごと動くと押されたように見えない)
    for (int k = 0; k < w->shipN; k++)
    {
        Ship& s = w->ship[k];
        if (!s.alive) continue;
        V3 off = ld(s.knock);
        if (s.strikeT > 0)
        {
            // 当たった瞬間: 押し出される前に船体が細かく大きく震える (当たりは動かさない)
            float a = 2.4f * fabsf(s.strikeK), t = s.strikeT * 400.0f;
            off = off + v3(sinf(t * 1.9f), sinf(t * 2.7f + 1.1f), sinf(t * 1.3f + 2.3f)) * a;
        }
        // 根を張った化物が身を引く / 乗り出す分 (水平の体の向きに沿って)
        if (s.anchored && s.pull != 0) off = off + rot(AnchorBodyQ(s), v3(0, 0, 1)) * (s.pull * w->model[s.model].bound);
        st(s.drawP, ld(s.drawP) + off);
    }

    for (int k = 0; k < MaxShips; k++)
    {
        float* o = a->shipOut + k * 8;
        const Ship& s = w->ship[k];
        memcpy(o, s.drawP, 12); memcpy(o + 3, s.drawQ, 16);
        o[7] = (k < w->shipN && s.alive) ? 1.0f : 0.0f;
    }
    if (a->partOut)
    {
        // 部品の動きをシェーダの配列の形 (部品ごとに 8 個) で書く。部品の無い所は動かない形
        for (int k = 0; k < PartShips; k++)
        {
            float* o = a->partOut + (size_t)k * MaxParts * 8;
            const Ship& s = w->ship[k];
            int pn = (k < w->shipN && s.alive) ? w->model[s.model].partN : 0;
            Xf xf[MaxParts];
            if (pn > 0) PartXfs(w, s, xf);
            for (int i = 0; i < MaxParts; i++, o += 8)
            {
                Xf x = i < pn ? xf[i] : Xf{ { 0, 0, 0, 1 }, { 0, 0, 0 }, 1.0f };
                o[0] = x.q.x; o[1] = x.q.y; o[2] = x.q.z; o[3] = x.q.w;
                // シェーダは形のファイルの大きさの座標で部品を動かす (大きさの倍率は Transform が持つ)
                float ik = (pn > 0 && w->model[s.model].drawK > 0) ? 1.0f / w->model[s.model].drawK : 1.0f;
                o[4] = x.t.x * ik; o[5] = x.t.y * ik; o[6] = x.t.z * ik; o[7] = x.s;
            }
        }
    }
    V3 cp = ld(w->camP);
    float sh = w->shake * clampf(w->prm[PShakeK], 0, 2); // 揺れを切っても乱数を引く回数は変えない (同じ並びを保つ)
    V3 jit = v3((rnd(w) - 0.5f) * sh, (rnd(w) - 0.5f) * sh, 0);
    Q4 cq = ldq(w->camQ);
    V3 cpo = cp + rot(cq, jit) + ld(w->camKick);
    if (w->camRoll != 0) cq = qmul(cq, qaxis(v3(0, 0, 1), w->camRoll));
    if (w->view[2] != 0 && a->local >= 0 && a->local < w->shipN)
    {
        // 確かめ用: 自分の船の周りの決めた角度から見る。板を向ける先も同じカメラにする (炎や粒が横から潰れない)。
        // 距離を負で渡すと船の向きに付けず、場面の軸に固定して見る (船が回った時の姿を外から比べる)
        const Ship& vs = w->ship[a->local];
        Q4 sq = w->view[2] < 0 ? Q4{ 0, 0, 0, 1 } : ldq(vs.q); // 描く姿 (横転・傾き) に付けると回っても見えないので、当たりの向きに付ける
        V3 center = ld(vs.drawP) + rot(sq, v3(w->view[3], w->view[4], w->view[5]));
        Q4 rq = qmul(sq, qmul(qaxis(v3(0, 1, 0), w->view[0] * Deg), qaxis(v3(1, 0, 0), w->view[1] * Deg)));
        cpo = center + rot(rq, v3(0, 0, -fabsf(w->view[2])));
        cq = qlook(center - cpo, rot(sq, v3(0, 1, 0)));
    }
    if (w->cineCam && w->view[2] == 0)
    {
        // 映像: 表のカメラをそのまま使い (確かめ用の視点を決めている間は、そちらから外の姿を見る)、追うカメラの台も同じ所へ置く (終わった時にそこから追い始める)
        cpo = ld(w->cineCamP); cq = ldq(w->cineCamQ);
        w->camFov = w->cineFov;
        st(w->camP, cpo); stq(w->camQ, cq);
    }
    // 地面の揺れ (化物の技の波・巣のまわりの震え・空気の殻): 2〜3 Hz の低い揺れで縦と横転に揺さぶる。
    // 時刻の式で作る (乱数の並びを変えない)。確かめ用の固定の視点にも掛ける。重い揺れは位置のずれでは遠くが動かないので、向きを回して画面全体を揺らす
    float qk = clampf(w->sag[7], 0, 3) * clampf(w->prm[PShakeK], 0, 2);
    if (qk > 0.001f)
    {
        float t = w->quakeT;
        float pitch = (0.6f * sinf(t * 15.1f) + 0.4f * sinf(t * 23.7f + 1.3f)) * qk * 0.55f * Deg;
        float roll = (0.6f * sinf(t * 12.3f + 0.4f) + 0.4f * sinf(t * 19.9f + 2.1f)) * qk * 0.8f * Deg;
        float yaw = 0.3f * sinf(t * 9.7f + 0.8f) * qk * 0.3f * Deg;
        cq = qmul(cq, qmul(qaxis(v3(0, 1, 0), yaw), qmul(qaxis(v3(1, 0, 0), pitch), qaxis(v3(0, 0, 1), roll))));
        cpo = cpo + rot(cq, v3(0.3f * sinf(t * 17.3f), sinf(t * 14.1f + 0.7f), 0) * (qk * 0.9f));
    }
    st(a->camOut, cpo);
    stq(a->camOut + 3, cq);
    a->camOut[7] = w->camFov;
    WriteBolts(w, a, cpo);
    {
        int li0 = a->local >= 0 && a->local < w->shipN ? a->local : 0;
        // 表のカメラの速さ (雨の筋の向きと長さに使う)。カットの切り替わり (1 フレームに大きく跳ぶ) は前の値のまま
        if (w->cineCam)
        {
            V3 cp = ld(w->cineCamP), dv = cp - ld(w->rainCamP);
            if (w->rainCamOk && dt > 1e-4f && len(dv) < 400.0f * dt + 2.0f) st(w->rainCamV, dv * (1.0f / dt));
            st(w->rainCamP, cp);
            w->rainCamOk = 1;
        }
        else w->rainCamOk = 0;
        WriteFx(w, a, cpo, cq, ld(w->ship[li0].v));
    }
    if (a->lightOut) WriteLights(w, a->lightOut);

    int en = w->evN < a->evCap ? w->evN : a->evCap;
    memcpy(a->evOut, w->ev, sizeof(Event) * en);
    a->evN = en;
    w->evN = 0;

    int li = a->local >= 0 && a->local < w->shipN ? a->local : 0;
    const Ship& s = w->ship[li];
    a->hud[0] = s.speed; a->hud[1] = w->prm[PBoostMax] > 0 ? s.boost / w->prm[PBoostMax] : 0;
    a->hud[2] = s.hpMax > 0 ? s.hp / s.hpMax : 0;
    a->hud[3] = w->prm[PDodgeCool] > 0 ? s.dodgeCd / w->prm[PDodgeCool] : 0;
    a->hud[4] = w->prm[PUTurnCool] > 0 ? s.uturnCd / w->prm[PUTurnCool] : 0;
    a->hud[5] = sh;
    a->hud[6] = s.charge;
    a->hud[7] = (float)s.tailed;
    a->hud[8] = s.thr;
    // 姿勢制御の噴射の強さ = 噴いている口の値の大きい方 (音の大きさ)
    float rcs = 0;
    const Model& lm = w->model[s.model];
    for (int i = 0; i < lm.mkN; i++)
    {
        int pi = lm.mkPart[i];
        if (lm.mk[i].kind == MkRcs && pi >= 0 && pi < lm.partN && s.partV[pi] > rcs) rcs = s.partV[pi];
    }
    a->hud[9] = rcs;
    // 根を張った化物が体を回す強さ (化物の体の軋みの音の大きさ)
    a->hud[10] = s.anchored ? clampf(fabsf(s.sig[SgYaw]) + fabsf(s.sig[SgPitch]), 0, 1) : 0;
}
