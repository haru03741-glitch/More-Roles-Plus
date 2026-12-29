#include "mrp_native.h"
#include "simd.h"
#include <math.h>
#include <string.h>

// 足場から床下の穴へこぼれる水の絵。色は塗らず、水面と同じシェーダ (MRP/Water の _Mode 5) が読む値だけを描く:
//   R = 水の厚み (1 = DepthFull 単位)・G = 白さ (砕けた水と泡)・B = 0〜0.5 は物の濡れ、1 は溜まった水・A = 水のある割合
//   溜まった水 = 画素ごとに、水面の高さから穴の中の物の高さを引いた厚み (低い配管から沈み、太い胴は水の上に残る)
//   溜まった水の高さは場所ごとに違う (mrp_pit_flow が底の升の上で流した水面)
//   落ちる水   = 宙の粒は細い筋の束・物の上を伝う粒は跡の残る流れ。画素の物より奥の粒は描かない

static const float Squash = 0.58f, Rise = 0.81462f, DepthFull = 0.8f;
static const int Lip = 8;           // 縁ごとの値の数 (PitDrops.LipN)
static const float Side = 0.2f;     // 外向きの奥行きがこれより小さい縁 (手前向き・横向き) の越えた水は手すりの手前

struct PitArgs
{
    const float* pos; const float* vel; const float* crowd; const float* skin; int32_t n;
    float spacing;
    int32_t w, h; float ppu, sx, sy;    // sy = 高さ 0 の所の絵の縦
    float level, time;                  // 水面の高さ・波の時計 (秒)
    const int16_t* hit; const int16_t* top; // 画素ごとの物の高さと、水が入れる一番高い所 (1/1000 単位・視線の上で測る)
    float* film; float* wet; float* foam;   // 回をまたいで残る: 伝う水の厚み・物の濡れ・水面の泡 (w × h)
    float* thick; float* white; float* tmp; // 仕事場 (w × h)
    float deep;                         // 足場の高さ
    const float* lip; int32_t lips;     // 縁ごと x・奥行き・外向き x y・横棒の下の勢い・横棒を越える勢い (0〜1)・下を抜ける水の厚み・横棒の上端 (高さ)
    uint8_t* out;                       // w × h × 4 (下の行から)
    uint8_t* front;                     // 手すりの手前に重ねる絵 (手前向きの縁で横棒を越えた水・null = 描かない)
    const float* eta; const float* churn; int32_t bw, bh; float cell, bx, by; // 底の升ごとの水面の高さと荒れ具合
    const uint8_t* stain;               // 画素ごとの、濡れて黒ずむ割合 (灯りの筒は 0)
};

// 底の升の上を流れる浅い水。升の底の高さ (溝・細い配管・太い胴) に沿って流れ、越えるまでは堰き止まる。
// 量の合計は、穴の水位 level で平らに溜めた時の量にそろえる (増えた分は粒の着いた所へ足す)
struct PitFlow
{
    const float* bed;                   // 升ごとの底の高さ (8 より上 = 壁)
    float* depth; float* qx; float* qy; // 水の深さ・右の升へ / 奥の升への流れ (1 秒・幅 1 あたり)
    float* eta; float* churn;           // 出: 水面の高さ (乾いた升は隣から延ばす)・荒れ具合
    float* tmp;                         // 仕事場 (升 × 2)
    int32_t nx, ny; float cell, ox, oy;
    float level, dt; int32_t steps, fresh; // fresh = 1: 平らに溜め直す
    const float* pos; int32_t n; const float* lip; int32_t lips;
    float rim;                          // 足場の高さ
};


static inline float minf(float a, float b) { return a < b ? a : b; }
static inline float maxf(float a, float b) { return a > b ? a : b; }
static inline int mini(int a, int b) { return a < b ? a : b; }
static inline int maxi(int a, int b) { return a > b ? a : b; }
static inline float clamp01(float v) { return v < 0.0f ? 0.0f : v > 1.0f ? 1.0f : v; }
static inline float next(uint32_t* s) { *s = *s * 1664525u + 1013904223u; return (float)(*s >> 16) * (1.0f / 65536.0f); }

// 残った水を減らす。見えないほど薄い水は 0 にする (いつまでも小さくなり続ける値は、計算が遅く、空の画素として飛ばせない)
static inline void fade_out(float* p, float keep, int n)
{
    const F4 v = load_n(p, n);
    if (!bits(v > 0.0f)) return;
    const F4 k = v * keep;
    store_n(p, only(k > 1e-4f, k), n);
}

// 進む向き (ux, uy) へ伸びた楕円を足す。z = 粒の高さ (画素の行がずれた分だけ高さもずれる)
static inline void streak(const PitArgs* a, float* into, float* tint, float cx, float cy, float z, float ux, float uy, float pl, float pr, float amt, float tone)
{
    float rx = fabsf(ux) * pl + pr, ry = fabsf(uy) * pl + pr, up = 1.0f / (a->ppu * Rise);
    const Slant span(ux, uy, pl, pr);
    int x0 = maxi(0, (int)(cx - rx)), x1 = mini(a->w - 1, (int)(cx + rx)), y0 = maxi(0, (int)(cy - ry)), y1 = mini(a->h - 1, (int)(cy + ry));
    for (int y = y0; y <= y1; y++)
    {
        float ey = y + 0.5f - cy, here = z + ey * up;
        if (here < a->level - 0.03f) continue;
        const F4 eyx = f4(ey * uy), eyy = f4(ey * ux), top = f4(here + 0.09f);
        int xa = x0, xb = x1;
        span.Row(ey, cx, xa, xb);
        for (int x = xa; x <= xb; x += 4)
        {
            const int k = y * a->w + x, n = a->w - x; // 範囲の外の画素には 0 を足す (端数の分岐を避ける)
            const F4 ex = to_f(i4(x) + i4(0, 1, 2, 3)) + 0.5f - cx, along = (ex * ux + eyx) / pl, side = (ex * uy - eyy) / pr, d2 = along * along + side * side;
            const I4 in = without((d2 < 1.0f) & first(xb - x + 1), top < to_f(load_n(a->hit + k, n)) * 0.001f);
            const F4 g = only(in, (1.0f - d2) * amt);
            store_n(into + k, load_n(into + k, n) + g, n);
            if (tint) store_n(tint + k, load_n(tint + k, n) + g * tone, n);
        }
    }
}

// 隣り合う升 4 組の間の流れを決める値。on = 流れる組 (壁でなく、つながるだけの深さがある)
struct FlowTerm
{
    F4 deep, pull, drag, lim; I4 on;
    FlowTerm(F4 bk, F4 bj, F4 dk, F4 dj, F4 q, float dt, float dx, float cap, float g)
    {
        const F4 ek = bk + dk, ej = bj + dj;
        deep = vmax(ek, ej) - vmax(bk, bj);
        on = without(without(without(i4(-1), bk > 8.0f), bj > 8.0f), deep < 0.0015f);
        pull = g * deep * dt * (ej - ek) / dx;
        // 薄い水ほど床に引きずられる
        const F4 d2 = deep * deep;
        drag = 1.0f + dt * (0.5f + 0.012f * vabs(q) / d2 + 0.0006f / d2);
        lim = cap * deep;
    }
    F4 Solve(F4 was) const
    {
        const F4 v = (was - pull) / drag, low = f4(-0.0f) - lim;
        return only(on, pick(v > lim, lim, pick(v < low, low, v)));
    }
};
// 1 つ右へずらし、左端に 0 を入れる
static inline F4 shift_in(F4 a) { return only(i4(0, -1, -1, -1), prev(a)); }

MRP_API void mrp_pit_flow(PitFlow* a)
{
    const int nx = a->nx, ny = a->ny, m = nx * ny;
    const float* b = a->bed; float* d = a->depth; float* qx = a->qx; float* qy = a->qy; float* src = a->tmp; float* out = src + m;
    float want = 0.0f, have = 0.0f;
    for (int k = 0; k < m; k++) if (b[k] < 8.0f) { want += maxf(0.0f, a->level - b[k]); have += d[k]; }
    // 足場まで満ちた後は水面が平らにつながる。流れは解かない (深い水の波は 1 回の刻みで升を越え、計算が暴れる)
    const bool full = a->level > a->rim + 0.08f;
    if (a->fresh || full || !(have < 1e9f))
    {
        for (int k = 0; k < m; k++) { d[k] = b[k] < 8.0f ? maxf(0.0f, a->level - b[k]) : 0.0f; qx[k] = qy[k] = a->churn[k] = 0.0f; }
        have = want;
    }
    float add = want - have, sum = 0.0f;
    if (add < 0.0f && have > 0.0f) { float keep = want / have; for (int k = 0; k < m; k++) d[k] *= keep; add = 0.0f; }
    memset(src, 0, sizeof(float) * m);
    if (add > 0.0f)
    {
        // 着いた粒のまわりへ。まだ 1 つも着いていなければ、流れている縁の真下へ
        for (int pass = 0; pass < 2 && sum <= 0.0f; pass++)
        {
            int count = pass == 0 ? a->n : a->lips;
            for (int i = 0; i < count; i++)
            {
                const float* p = pass == 0 ? a->pos + i * 4 : a->lip + i * Lip;
                float x = pass == 0 ? p[0] : p[0] + p[2] * 0.2f, y = pass == 0 ? p[1] : p[1] + p[3] * 0.2f, amt = pass == 0 ? p[3] : p[4] + p[5];
                int cx = (int)((x - a->ox) / a->cell), cy = (int)((y - a->oy) / a->cell);
                if (amt <= 0.0f || cx < 1 || cy < 1 || cx >= nx - 1 || cy >= ny - 1) continue;
                int k = cy * nx + cx;
                if (b[k] > 8.0f || (pass == 0 && p[2] > b[k] + d[k] + 0.14f)) continue;
                for (int yy = -1; yy <= 1; yy++) for (int xx = -1; xx <= 1; xx++)
                {
                    int j = k + yy * nx + xx;
                    if (b[j] > 8.0f || (b[j] > 0.15f && d[j] < 0.03f)) continue; // 物の上に落ちた分は、伝って下の床へ
                    float g = amt * (xx == 0 ? 2.0f : 1.0f) * (yy == 0 ? 2.0f : 1.0f);
                    src[j] += g; sum += g;
                }
            }
        }
        // 1 回に全部足すと水面が脈を打つので、少しずつ追い付かせる
        if (sum > 0.0f) { float g = add * minf(1.0f, a->dt * 9.0f) / sum / (float)a->steps; for (int k = 0; k < m; k++) src[k] *= g; }
    }
    const int steps = full ? 0 : a->steps;
    const float dt = a->dt / (float)a->steps, dx = a->cell, G = 9.8f, cap = 0.25f * dx / dt;
    for (int s = 0; s < steps; s++)
    {
        if (sum > 0.0f) for (int k = 0; k < m; k += 4) store_n(d + k, load_n(d + k, m - k) + load_n(src + k, m - k), m - k);
        // 右の升への流れ。深い水は左右の流れとならすので、その 4 升だけは左から順に計算する
        for (int y = 0; y < ny; y++)
        {
            const int row = y * nx, last = nx - 1;
            for (int x = 0; x < last; x += 4)
            {
                const int k = row + x, n = last - x;
                const FlowTerm t(load_n(b + k, n), load_n(b + k + 1, n), load_n(d + k, n), load_n(d + k + 1, n), load_n(qx + k, n), dt, dx, cap, G);
                if (!bits(t.on & first(n) & (t.deep > 0.15f))) { store_n(qx + k, t.Solve(load_n(qx + k, n)), n); continue; }
                float deep[4], pull[4], drag[4], lim[4];
                store(deep, t.deep); store(pull, t.pull); store(drag, t.drag); store(lim, t.lim);
                const int on = bits(t.on);
                for (int i = 0; i < 4 && i < n; i++)
                {
                    float* q = qx + k + i;
                    if (!(on >> i & 1)) { *q = 0.0f; continue; }
                    float was = *q;
                    if (deep[i] > 0.15f && x + i > 0) was += (0.5f * (q[-1] + q[1]) - was) * 0.25f * minf(1.0f, (deep[i] - 0.15f) * 3.0f);
                    const float v = (was - pull[i]) / drag[i];
                    *q = v > lim[i] ? lim[i] : v < -lim[i] ? -lim[i] : v;
                }
            }
            qx[row + last] = 0.0f;
        }
        // 奥の升への流れ (ならす相手は前と次の行なので、4 升まとめて計算できる)
        for (int y = 0; y < ny - 1; y++) for (int x = 0; x < nx; x += 4)
        {
            const int k = y * nx + x, n = nx - x;
            const F4 q = load_n(qy + k, n);
            const FlowTerm t(load_n(b + k, n), load_n(b + k + nx, n), load_n(d + k, n), load_n(d + k + nx, n), q, dt, dx, cap, G);
            F4 was = q;
            if (y > 0) was = pick(t.deep > 0.15f, was + (0.5f * (load_n(qy + k - nx, n) + load_n(qy + k + nx, n)) - was) * 0.25f * vmin(f4(1.0f), (t.deep - 0.15f) * 3.0f), was);
            store_n(qy + k, t.Solve(was), n);
        }
        memset(qy + (ny - 1) * nx, 0, sizeof(float) * nx);
        // 出て行く合計が今ある量を超えないように絞る
        const F4 zero = f4(0.0f);
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x += 4)
        {
            const int k = y * nx + x, n = nx - x;
            const F4 left = x > 0 ? load_n(qx + k - 1, n) : shift_in(load_n(qx + k, n)), down = y > 0 ? load_n(qy + k - nx, n) : zero, w = load_n(d + k, n);
            const F4 o = vmax(load_n(qx + k, n), zero) + vmax(load_n(qy + k, n), zero) + vmax(zero - left, zero) + vmax(zero - down, zero);
            store_n(out + k, pick(o * dt / dx > w, w * dx / (o * dt), f4(1.0f)), n);
        }
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x += 4)
        {
            const int k = y * nx + x, n = nx - x;
            const F4 own = load_n(out + k, n), right = n > 4 ? load(out + k + 1) : next1(own), far_ = y < ny - 1 ? load_n(out + k + nx, n) : own;
            const F4 h = load_n(qx + k, n), v = load_n(qy + k, n);
            store_n(qx + k, pick(h > zero, h * own, pick(h < zero, h * right, h)), n);
            store_n(qy + k, pick(v > zero, v * own, pick(v < zero, v * far_, v)), n);
        }
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x += 4)
        {
            const int k = y * nx + x, n = nx - x;
            const F4 left = x > 0 ? load_n(qx + k - 1, n) : shift_in(load_n(qx + k, n)), down = y > 0 ? load_n(qy + k - nx, n) : zero;
            const F4 o = load_n(qx + k, n) + load_n(qy + k, n) - left - down;
            store_n(d + k, vmax(zero, load_n(d + k, n) - o * dt / dx), n);
        }
    }
    // 足場より上まで盛り上がった分は足場へ戻る (狭い隙間に積み上がらないように)
    const float brim = maxf(a->level, a->rim) + 0.03f;
    for (int k = 0; k < m; k++) if (b[k] < 8.0f && b[k] + d[k] > brim) d[k] = maxf(0.0f, brim - b[k]);
    const float Wet = 0.002f;
    for (int k = 0; k < m; k += 4)
    {
        const int n = m - k;
        const F4 w = load_n(d + k, n), h = load_n(qx + k, n), v = load_n(qy + k, n), z = load_n(b + k, n), c = load_n(a->churn + k, n);
        const F4 sp = only(w > 0.004f, vsqrt(h * h + v * v) / vmax(w, 0.02f));
        store_n(a->churn + k, c + (sat((sp - 0.35f) * 0.9f) * sat(w * 30.0f) - c) * 0.3f, n);
        // 物の上を流れ落ちる薄い水は水面と見なさない (筋の絵が受け持つ)
        store_n(a->eta + k, pick(w > pick(z > 0.15f, f4(0.03f), f4(Wet)), z + w, f4(-9.0f)), n);
    }
    // 乾いた升と壁へ、隣の水面を 2 升ぶん延ばす (水際が升の形に欠けないように)
    for (int pass = 0; pass < 2; pass++)
    {
        memcpy(out, a->eta, sizeof(float) * m);
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
        {
            int k = y * nx + x;
            if (out[k] > -8.0f) continue;
            float e = 0.0f; int c = 0;
            for (int yy = maxi(y - 1, 0); yy <= mini(y + 1, ny - 1); yy++) for (int xx = maxi(x - 1, 0); xx <= mini(x + 1, nx - 1); xx++)
                if (out[yy * nx + xx] > -8.0f) { e += out[yy * nx + xx]; c++; }
            if (c > 0) a->eta[k] = b[k] > 8.0f ? e / c : minf(e / c, b[k]);
        }
    }
    for (int k = 0; k < m; k++) if (a->eta[k] < -8.0f) a->eta[k] = b[k] > 8.0f ? a->level : b[k] > 0.15f ? -1.0f : b[k] - 0.02f; // 物の斜面では、升の一番高い所が画素の物より上に出る
}

// 底の升の値を x・奥行きで引く
static inline F4 sample(const PitArgs* a, const float* v, F4 x, F4 y)
{
    F4 fx = (x - a->bx) / a->cell - 0.5f, fy = (y - a->by) / a->cell - 0.5f;
    fx = only(fx >= 0.0f, vmin(fx, a->bw - 1.001f)); fy = only(fy >= 0.0f, vmin(fy, a->bh - 1.001f));
    const I4 ix = to_i(fx), iy = to_i(fy);
    fx = fx - to_f(ix); fy = fy - to_f(iy);
    int32_t i[4], j[4]; store(i, ix); store(j, iy);
    const float* p[4];
    for (int n = 0; n < 4; n++) p[n] = v + j[n] * a->bw + i[n];
    F4 p0, p1, q0, q1;
    pairs(p[0], p[1], p[2], p[3], p0, p1);
    pairs(p[0] + a->bw, p[1] + a->bw, p[2] + a->bw, p[3] + a->bw, q0, q1);
    const F4 c0 = p0 + (p1 - p0) * fx, c1 = q0 + (q1 - q0) * fx;
    return c0 + (c1 - c0) * fy;
}

// 手すりの手前の絵へ重ねる (濃い方を残す)
static inline void lay(const PitArgs* a, int x, int y, float cover, float white, float depth)
{
    uint8_t* o = a->front + (y * a->w + x) * 4;
    o[0] = (uint8_t)maxi(o[0], (int)(clamp01(depth) * 255.0f));
    o[1] = (uint8_t)maxi(o[1], (int)(clamp01(white) * 255.0f));
    o[2] = (uint8_t)maxi(o[2], (int)(clamp01(cover * 3.0f) * 110.0f));
    o[3] = (uint8_t)maxi(o[3], (int)(clamp01(cover) * 255.0f));
}

// 膜の裂け目と筋の模様 (0〜1)。縁に沿った位置 s は細かく、流れる向きへは長く伸びる
static inline float rag(float s, float v)
{
    int i = (int)floorf(s), j = (int)floorf(v); float fs = s - i, fv = v - j;
    fs = fs * fs * (3.0f - 2.0f * fs); fv = fv * fv * (3.0f - 2.0f * fv);
    #define RAG(x, y) ((float)((((uint32_t)(x) * 374761393u + (uint32_t)(y) * 668265263u) * 1274126177u) >> 16 & 1023u) * (1.0f / 1023.0f))
    float c0 = RAG(i, j) + (RAG(i + 1, j) - RAG(i, j)) * fs, c1 = RAG(i, j + 1) + (RAG(i + 1, j + 1) - RAG(i, j + 1)) * fs;
    #undef RAG
    return c0 + (c1 - c0) * fv;
}

// rag を同じ s のまま v だけ進めて引く (格子の行が変わった時だけ乱数を引き直す・値は rag と同じ)
struct RagLine
{
    int i, j; float fs, c0, c1; bool any;
    explicit RagLine(float s) { i = (int)floorf(s); fs = s - i; fs = fs * fs * (3.0f - 2.0f * fs); j = 0; c0 = c1 = 0.0f; any = false; }
    float Row(int y) const
    {
        const float l = At(i, y), r = At(i + 1, y);
        return l + (r - l) * fs;
    }
    static float At(int x, int y) { return (float)((((uint32_t)x * 374761393u + (uint32_t)y * 668265263u) * 1274126177u) >> 16 & 1023u) * (1.0f / 1023.0f); }
    float operator()(float v)
    {
        int n = (int)v;
        if ((float)n > v) n--;
        if (!any || n != j) { c0 = any && n == j + 1 ? c1 : Row(n); c1 = Row(n + 1); j = n; any = true; }
        float fv = v - n;
        fv = fv * fv * (3.0f - 2.0f * fv);
        return c0 + (c1 - c0) * fv;
    }
};

static void curtain(const PitArgs* a, const float* l, const float* r, float gap, int over)
{
    const float ppu = a->ppu;
    const int across = maxi(1, (int)(gap * ppu * 0.8f));
    for (int c = 0; c < across; c++)
    {
        float f = (c + 0.5f) / across, g[Lip];
        for (int k = 0; k < Lip; k++) g[k] = l[k] + (r[k] - l[k]) * f;
        float push = g[4 + over];
        if (push < 0.02f) continue;
        bool fore = over && a->front && g[3] < Side;
        // 位置そのものから模様を引く (縁の並びの番号で引くと、区切りごとに同じ形が並ぶ)
        float along = g[0] * 6.5f + g[1] * 7.5f, out = 0.25f + 0.7f * push, thin = (over ? 0.26f : 0.12f) + 0.16f * push + 0.45f * push * push;
        float top = over ? g[7] - 0.03f : a->deep + 0.03f + g[6] * 0.6f, back = over ? -0.09f : 0.0f;
        // 量が多いほど膜は裂けずに長く続き、水面まで届けばそこで切れる
        // 着く線は水面のうねりでそろわない
        const float low = maxf(a->level, 0.0f) + (a->level > 0.04f ? 0.16f * rag(along * 1.7f + 20.0f, a->time * 2.3f) : 0.0f), reach = minf(thin, sqrtf(maxf(top - low, 0.01f) / 4.9f)), tear = 1.05f - 0.6f * push;
        float fall = 0.0f, foot = 0.0f, solid = clamp01(push * 3.0f);
        RagLine wide(along), fine(along * 2.2f + 40.0f), thread(along * 3.1f + 90.0f);
        while (fall < reach)
        {
            float t = fall, z = top - 4.9f * t * t, go = back + out * t, x = g[0] + g[2] * go, y = g[1] + g[3] * go;
            float vx = g[2] * out, vy = g[3] * out * Squash - 9.8f * t * Rise, sp = sqrtf(vx * vx + vy * vy);
            fall += 1.5f / (ppu * maxf(sp, 0.35f));
            float part = t / thin, n = wide(t * 5.0f - a->time * 3.0f) * 0.65f + fine(t * 8.0f - a->time * 5.0f) * 0.35f;
            // 上は一続き・下ほど、模様の濃い所だけが残る
            float cover = clamp01((n - part * tear + 0.3f) * 2.4f) * solid;
            foot = cover;
            if (cover <= 0.01f) continue;
            float white = clamp01(part * 1.3f - 0.15f) * clamp01(n * 1.8f - 0.55f) + (over ? 0.10f * clamp01(1.0f - part * 6.0f) : 0.0f);
            int px = (int)((x - a->sx) * ppu), py = (int)((y * Squash + z * Rise - a->sy) * ppu);
            for (int yy = py; yy <= py + 1; yy++) for (int xx = px; xx <= px + 1; xx++)
            {
                if (xx < 0 || yy < 0 || xx >= a->w || yy >= a->h) continue;
                int k = yy * a->w + xx;
                float hit = a->hit[k] * 0.001f;
                if (fore)
                {
                    // 縁より下では、穴の見えている所だけ (外の壁へはみ出さない)
                    if ((hit > 5.0f && z < a->deep) || z < a->level) continue;
                    // 落ちるほど速く薄くなり、筋に分かれて向こうが透ける。水面に入る所は泡に溶ける
                    float line = thread(t * 2.2f - a->time * 3.4f), land = a->level > 0.04f ? clamp01((z - low) * 6.0f) : 1.0f;
                    lay(a, xx, yy, cover * (0.66f - 0.3f * part + 0.34f * (line - 0.5f)) * land, maxf(white * 0.9f, clamp01(line * 2.4f - 1.45f) * clamp01(part * 3.0f)), 0.34f + 0.2f * push - 0.12f * part);
                    continue;
                }
                if (z < a->level - 0.03f || z + 0.09f < hit) continue;
                a->thick[k] = maxf(a->thick[k], cover * 0.85f);
                a->white[k] = maxf(a->white[k], cover * 0.85f * white);
            }
        }
        // 水面に着いた膜の足元は泡立つ
        if (c % 3 == 0 && foot > 0.05f && a->level > 0.04f && reach < thin)
        {
            float go = back + out * reach, x = g[0] + g[2] * go, y = g[1] + g[3] * go;
            int px = (int)((x - a->sx) * ppu), py = (int)((y * Squash + a->level * Rise - a->sy) * ppu);
            const float puff = rag(along * 1.3f + 60.0f, a->time * 1.6f);
            for (int yy = maxi(py - 2, 0); yy <= mini(py + 2, a->h - 1); yy++) for (int xx = maxi(px - 3, 0); xx <= mini(px + 3, a->w - 1); xx++)
            {
                float* f = a->foam + yy * a->w + xx;
                *f = minf(*f + 0.012f * foot * push * puff, 1.1f);
            }
        }
    }
}

MRP_API void mrp_pit_draw(PitArgs* a)
{
    const int w = a->w, h = a->h, m = w * h;
    const float s = a->spacing, ppu = a->ppu;
    memset(a->thick, 0, sizeof(float) * m); memset(a->white, 0, sizeof(float) * m);
    for (int k = 0; k < m; k += 4) { fade_out(a->film + k, 0.84f, m - k); fade_out(a->foam + k, 0.95f, m - k); }
    for (int i = 0; i < a->n; i++)
    {
        const float* p = a->pos + i * 4; const float* v = a->vel + i * 4;
        float cx = (p[0] - a->sx) * ppu, cy = (p[1] * Squash + p[2] * Rise - a->sy) * ppu, big = s * ppu * 6.0f;
        if (cx < -big || cx > w + big || cy < -big || cy > h + big) continue;
        float size = maxf(cbrtf(p[3]), 0.7f);
        uint32_t hash = (uint32_t)(v[3] * 16777216.0f) * 2654435761u + 977u;
        if (a->level > 0.04f && p[2] < a->level + 0.12f)
        {
            // 着いた水: 水面に泡を残す (床に寝た楕円)
            float low = (p[1] * Squash + a->level * Rise - a->sy) * ppu, r = s * ppu * (0.7f + 0.8f * next(&hash)) * size, amt = 0.08f * size;
            int x0 = maxi(0, (int)(cx - r)), x1 = mini(w - 1, (int)(cx + r)), y0 = maxi(0, (int)(low - r * Squash)), y1 = mini(h - 1, (int)(low + r * Squash));
            for (int y = y0; y <= y1; y++)
            {
                const F4 ey = f4((y + 0.5f - low) / (r * Squash)), ey2 = ey * ey;
                for (int x = x0; x <= x1; x += 4)
                {
                    const int c = w - x;
                    const F4 ex = (to_f(i4(x) + i4(0, 1, 2, 3)) + 0.5f - cx) / r, d2 = ex * ex + ey2;
                    float* f = a->foam + y * w + x;
                    const F4 was = load_n(f, c);
                    store_n(f, pick((d2 < 1.0f) & first(x1 - x + 1), vmin(was + amt * (1.0f - d2), 1.1f), was), c);
                }
            }
            continue;
        }
        float vx = v[0], vy = v[1] * Squash + v[2] * Rise, sv = sqrtf(vx * vx + vy * vy);
        float ux = sv > 1e-3f ? vx / sv : 0.0f, uy = sv > 1e-3f ? vy / sv : 1.0f;
        if (a->skin[i] > 0.45f)
        {
            float pr = s * 0.24f * ppu, pl = pr * (1.4f + minf(sv * 1.1f, 3.5f));
            for (int q = 0; q < 3; q++)
            {
                float off = (next(&hash) - 0.5f) * s * 1.3f * ppu, u = next(&hash), lag = (u - 0.5f) * s * 2.2f * ppu;
                streak(a, a->film, 0, cx + off * uy + lag * ux, cy - off * ux + lag * uy, p[2], ux, uy, pl, pr, (0.05f + 0.15f * u) * minf(p[3], 2.0f), 0.0f);
            }
            continue;
        }
        // 低い所から落ちるので、崖の滝より遅い速さから白くなる
        float mob = a->crowd[i], sp = sqrtf(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]), rush = clamp01((sp - 1.5f) * 0.5f);
        int parts = rush > 0.2f ? 4 : 1;
        float R = s * (0.2f + 0.45f * mob * mob) * minf(size, 1.4f) * (1.0f - 0.6f * rush), pr = maxf(R * ppu, 0.9f), pl = pr * (1.0f + minf(sv * 0.25f, 1.2f) + minf(sv, 5.0f) * rush);
        for (int q = 0; q < parts; q++)
        {
            float ox = 0.0f, oy = 0.0f, u = 0.5f;
            if (parts > 1) { ox = (next(&hash) - 0.5f) * s * 2.0f * ppu; oy = (next(&hash) - 0.5f) * s * 3.0f * ppu; u = next(&hash); }
            streak(a, a->thick, a->white, cx + ox, cy + oy, p[2], ux, uy, pl, pr, 0.35f + 0.5f * u * u, clamp01(rush * (0.2f + 0.7f * u * u)));
        }
    }
    // 縁を越えて垂れる膜: 隣り合う縁の間を飛び出した水の通り道に沿って埋め、下へ行くほど指の形に裂く。
    // 横棒の下を抜ける水と、横棒を越える水は、別の高さから別の速さで出る。柱の所は勢いが 0 なので、膜がそこで割れる
    if (a->front) memset(a->front, 0, (size_t)m * 4);
    for (int i = 0; i < a->lips; i++)
    {
        const float* l = a->lip + i * Lip;
        if (i == a->lips - 1) break;
        const float* r = l + Lip;
        float gx = r[0] - l[0], gy = r[1] - l[1], gap = sqrtf(gx * gx + gy * gy);
        if (gap > 0.13f) continue;
        if (l[4] + r[4] > 0.04f) curtain(a, l, r, gap, 0);
        if (l[5] + r[5] > 0.04f) curtain(a, l, r, gap, 1);
    }
    // 水面の泡はまわりへ広がる
    memcpy(a->tmp, a->foam, sizeof(float) * m);
    for (int y = 1; y < h - 1; y++) for (int x = 1; x < w - 1; x += 4)
    {
        const int n = w - 1 - x; const float* f = a->tmp + y * w + x;
        store_n(a->foam + y * w + x, load_n(f, n) * 0.72f + (load_n(f - 1, n) + load_n(f + 1, n)) * 0.09f + (load_n(f - w, n) + load_n(f + w, n)) * 0.05f, n);
    }
    const float t0 = a->time, wave = 0.006f * clamp01(a->level * 6.0f), flat = clamp01((a->level - a->deep + 0.05f) * 20.0f);
    // さざ波 = sin(x の波) + sin(x の波 − 縦の波)。列ごと・行ごとの値を先に出しておく (仕事場 tmp はもう空いている)
    float* colA = a->tmp; float* colS = colA + w; float* colC = colS + w;
    for (int x = 0; x < w; x++)
    {
        float gx = a->sx + (x + 0.5f) / ppu;
        colA[x] = sinf(gx * 11.8f + t0 * 1.7f); colS[x] = sinf(gx * 6.2f - t0 * 1.2f); colC[x] = cosf(gx * 6.2f - t0 * 1.2f);
    }
    for (int y = 0; y < h; y++)
    {
        const float rowAt = ((y + 0.5f) / ppu + a->sy) * 9.5f, rowS = sinf(rowAt), rowC = cosf(rowAt);
    const float line = (y + 0.5f) / ppu + a->sy;
    for (int x = 0; x < w; x += 4)
    {
        const int k = y * w + x, n = mini(w - x, 4);
        uint8_t* o = a->out + k * 4;
        const F4 hit = to_f(load_n(a->hit + k, n)) * 0.001f;
        I4 on = without(first(n), hit > 5.0f);
        if (!bits(on)) { memset(o, 0, (size_t)n * 4); continue; }
        const F4 f = load_n(a->film + k, n), t = load_n(a->thick + k, n);
        F4 rough = f4(0.0f), pool = f4(0.0f);
        if (a->level > 0.001f)
        {
            // 視線が水面と交わる所の高さ。平らと見なした所から 2 回寄せる
            F4 lv = f4(a->level);
            if (flat < 1.0f)
            {
                const F4 gx = a->sx + (to_f(i4(x) + i4(0, 1, 2, 3)) + 0.5f) / ppu;
                F4 e = sample(a, a->eta, gx, f4((line - a->level * Rise) / Squash));
                const F4 gy = (line - e * Rise) / Squash;
                e = sample(a, a->eta, gx, gy);
                rough = sample(a, a->churn, gx, gy) * (1.0f - flat);
                lv = e + (lv - e) * flat;
            }
            lv += wave * (load_n(colA + x, n) + load_n(colS + x, n) * rowC - load_n(colC + x, n) * rowS) * sat((lv - hit) * 12.0f);
            pool = vmin(lv, pick(lv >= a->deep, f4(9.0f), to_f(load_n(a->top + k, n)) * 0.001f)) - hit;
        }
        F4 full = sat((pool - 0.003f) * 60.0f);
        // 縁のすぐ上の画素 (足場の上) は、満ちた時に足場の水との継ぎ目を薄くまたぐだけ
        full = pick(hit >= a->deep - 0.001f, full * 0.75f, full);
        F4 wet = load_n(a->wet + k, n);
        const F4 was = wet;
        const I4 bare = on & (full <= 0.0f) & (f < 0.002f) & (t < 0.002f) & (wet < 0.004f); // 何も無い画素
        const I4 draw = without(on, bare);
        if (!bits(draw)) { store_n(a->wet + k, pick(bare, f4(0.0f), was), n); memset(o, 0, (size_t)n * 4); continue; }
        const F4 foam = load_n(a->foam + k, n) * full;
        wet = wet * 0.9965f;
        wet = only(wet > 0.002f, wet);
        const F4 wt = pick(full > 0.5f, f4(1.0f), vmax(sat(f * 6.0f), sat(t * 2.0f)));
        wet = pick(wt > wet, wet + (wt - wet) * 0.5f, wet);
        store_n(a->wet + k, pick(draw, wet, pick(bare, f4(0.0f), was)), n);
        const F4 left = x > 0 ? load_n(a->film + k - 1, n) : prev(f);
        F4 right;
        if (w - x > 4) right = load(a->film + k + 1);
        else { float e[4]; store(e, f); for (int i = n; i < 4; i++) e[i] = e[n - 1]; right = next1(load(e)); }
        const F4 gx = (right - left) * 1.6f;
        const I4 mf = draw & (f > 0.002f), mt = draw & (t > 0.002f);
        const F4 cf = only(mf, 1.0f - exp_neg((f4(0.0f) - f) * 1.7f)), ct = only(mt, 1.0f - exp_neg((f4(0.0f) - t) * 1.6f)), cm = sat(foam * 1.1f + rough * 0.45f * full);
        const F4 shine = sat(sat(gx * 1.1f) + sat((f - 0.8f) * 0.6f)) * cf * (1.0f - full);
        const F4 brk = only(t > 0.0f, sat(load_n(a->white + k, n) / t) * ct);
        // 物に当たる水際の細い明るい線
        const F4 shore = full * sat(1.0f - pool * 14.0f) * 0.45f;
        const F4 deep = vmax(vmax(pool, 0.0f), vmax(cf * 0.16f, ct * 0.24f));
        const F4 all = 1.0f - (1.0f - cf) * (1.0f - ct) * (1.0f - full), wh = 1.0f - (1.0f - shine * 0.8f) * (1.0f - brk) * (1.0f - cm) * (1.0f - shore);
        const F4 damp = vmin(wet * 0.5f, 0.125f + to_f(load_n(a->stain + k, n)) * (0.375f / 255.0f)); // 光る物は黒ずまない段 (0.125) まで
        store_rgba(o, sat(deep / DepthFull) * 255.0f, sat(wh) * 255.0f, (damp + full * (1.0f - damp)) * 255.0f, sat(all) * 255.0f, draw, n);
    }
    }
}
