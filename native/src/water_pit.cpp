#include "mrp_native.h"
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

// 進む向き (ux, uy) へ伸びた楕円を足す。z = 粒の高さ (画素の行がずれた分だけ高さもずれる)
static inline void streak(const PitArgs* a, float* into, float* tint, float cx, float cy, float z, float ux, float uy, float pl, float pr, float amt, float tone)
{
    float rx = fabsf(ux) * pl + pr, ry = fabsf(uy) * pl + pr, up = 1.0f / (a->ppu * Rise);
    int x0 = maxi(0, (int)(cx - rx)), x1 = mini(a->w - 1, (int)(cx + rx)), y0 = maxi(0, (int)(cy - ry)), y1 = mini(a->h - 1, (int)(cy + ry));
    for (int y = y0; y <= y1; y++)
    {
        float ey = y + 0.5f - cy, here = z + ey * up;
        if (here < a->level - 0.03f) continue;
        for (int x = x0; x <= x1; x++)
        {
            int k = y * a->w + x;
            if (here + 0.09f < a->hit[k] * 0.001f) continue;
            float ex = x + 0.5f - cx, along = (ex * ux + ey * uy) / pl, side = (ex * uy - ey * ux) / pr, d2 = along * along + side * side;
            if (d2 >= 1.0f) continue;
            float g = (1.0f - d2) * amt;
            into[k] += g;
            if (tint) tint[k] += g * tone;
        }
    }
}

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
        if (sum > 0.0f) for (int k = 0; k < m; k++) d[k] += src[k];
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
        {
            int k = y * nx + x;
            for (int e = 0; e < 2; e++)
            {
                float* q = e == 0 ? qx : qy; int j = e == 0 ? k + 1 : k + nx;
                if ((e == 0 ? x == nx - 1 : y == ny - 1) || b[k] > 8.0f || b[j] > 8.0f) { q[k] = 0.0f; continue; }
                float ek = b[k] + d[k], ej = b[j] + d[j], deep = maxf(ek, ej) - maxf(b[k], b[j]);
                if (deep < 0.0015f) { q[k] = 0.0f; continue; }
                // 深い水は隣の流れと少しならす (床の引きずりがほとんど無く、升ごとに交互に振れ出すと止まらない)
                int st = e == 0 ? 1 : nx, at = e == 0 ? x : y; float was = q[k];
                if (deep > 0.15f && at > 0 && k + st < m) was += (0.5f * (q[k - st] + q[k + st]) - was) * 0.25f * minf(1.0f, (deep - 0.15f) * 3.0f);
                float v = was - G * deep * dt * (ej - ek) / dx;
                // 薄い水ほど床に引きずられる
                v /= 1.0f + dt * (0.5f + 0.012f * fabsf(q[k]) / (deep * deep) + 0.0006f / (deep * deep));
                float lim = cap * deep;
                q[k] = v > lim ? lim : v < -lim ? -lim : v;
            }
        }
        // 出て行く合計が今ある量を超えないように絞る
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
        {
            int k = y * nx + x;
            float o = maxf(qx[k], 0.0f) + maxf(qy[k], 0.0f) + (x > 0 ? maxf(-qx[k - 1], 0.0f) : 0.0f) + (y > 0 ? maxf(-qy[k - nx], 0.0f) : 0.0f);
            out[k] = o * dt / dx > d[k] ? d[k] * dx / (o * dt) : 1.0f;
        }
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
        {
            int k = y * nx + x;
            if (qx[k] != 0.0f) qx[k] *= qx[k] > 0.0f ? out[k] : out[k + 1];
            if (qy[k] != 0.0f) qy[k] *= qy[k] > 0.0f ? out[k] : out[k + nx];
        }
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++)
        {
            int k = y * nx + x;
            float o = qx[k] + qy[k] - (x > 0 ? qx[k - 1] : 0.0f) - (y > 0 ? qy[k - nx] : 0.0f);
            d[k] = maxf(0.0f, d[k] - o * dt / dx);
        }
    }
    // 足場より上まで盛り上がった分は足場へ戻る (狭い隙間に積み上がらないように)
    const float brim = maxf(a->level, a->rim) + 0.03f;
    for (int k = 0; k < m; k++) if (b[k] < 8.0f && b[k] + d[k] > brim) d[k] = maxf(0.0f, brim - b[k]);
    const float Wet = 0.002f;
    for (int k = 0; k < m; k++)
    {
        float sp = d[k] > 0.004f ? sqrtf(qx[k] * qx[k] + qy[k] * qy[k]) / maxf(d[k], 0.02f) : 0.0f;
        a->churn[k] += (clamp01((sp - 0.35f) * 0.9f) * clamp01(d[k] * 30.0f) - a->churn[k]) * 0.3f;
        // 物の上を流れ落ちる薄い水は水面と見なさない (筋の絵が受け持つ)
        a->eta[k] = d[k] > (b[k] > 0.15f ? 0.03f : Wet) ? b[k] + d[k] : -9.0f;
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
static inline float sample(const PitArgs* a, const float* v, float x, float y)
{
    float fx = (x - a->bx) / a->cell - 0.5f, fy = (y - a->by) / a->cell - 0.5f;
    fx = fx < 0.0f ? 0.0f : minf(fx, a->bw - 1.001f); fy = fy < 0.0f ? 0.0f : minf(fy, a->bh - 1.001f);
    int i = (int)fx, j = (int)fy; fx -= i; fy -= j;
    const float* p = v + j * a->bw + i;
    float c0 = p[0] + (p[1] - p[0]) * fx, c1 = p[a->bw] + (p[a->bw + 1] - p[a->bw]) * fx;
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
        while (fall < reach)
        {
            float t = fall, z = top - 4.9f * t * t, go = back + out * t, x = g[0] + g[2] * go, y = g[1] + g[3] * go;
            float vx = g[2] * out, vy = g[3] * out * Squash - 9.8f * t * Rise, sp = sqrtf(vx * vx + vy * vy);
            fall += 1.5f / (ppu * maxf(sp, 0.35f));
            float part = t / thin, n = rag(along, t * 5.0f - a->time * 3.0f) * 0.65f + rag(along * 2.2f + 40.0f, t * 8.0f - a->time * 5.0f) * 0.35f;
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
                    float line = rag(along * 3.1f + 90.0f, t * 2.2f - a->time * 3.4f), land = a->level > 0.04f ? clamp01((z - low) * 6.0f) : 1.0f;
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
    for (int k = 0; k < m; k++) { a->film[k] *= 0.84f; a->foam[k] *= 0.95f; a->thick[k] = 0.0f; a->white[k] = 0.0f; }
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
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                float ex = (x + 0.5f - cx) / r, ey = (y + 0.5f - low) / (r * Squash), d2 = ex * ex + ey * ey;
                if (d2 < 1.0f) { float* f = a->foam + y * w + x; *f = minf(*f + amt * (1.0f - d2), 1.1f); }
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
    for (int y = 1; y < h - 1; y++) for (int x = 1; x < w - 1; x++)
    {
        int k = y * w + x; const float* f = a->tmp;
        a->foam[k] = f[k] * 0.72f + (f[k - 1] + f[k + 1]) * 0.09f + (f[k - w] + f[k + w]) * 0.05f;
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
    for (int x = 0; x < w; x++)
    {
        int k = y * w + x;
        uint8_t* o = a->out + k * 4;
        float hit = a->hit[k] * 0.001f;
        if (hit > 5.0f) { o[0] = o[1] = o[2] = o[3] = 0; continue; }
        float f = a->film[k], t = a->thick[k];
        float lv = a->level, rough = 0.0f, pool = 0.0f;
        if (a->level > 0.001f)
        {
            // 視線が水面と交わる所の高さ。平らと見なした所から 2 回寄せる
            float gx = a->sx + (x + 0.5f) / ppu, line = (y + 0.5f) / ppu + a->sy, gy = (line - lv * Rise) / Squash;
            if (flat < 1.0f)
            {
                float e = sample(a, a->eta, gx, gy);
                gy = (line - e * Rise) / Squash;
                e = sample(a, a->eta, gx, gy);
                rough = sample(a, a->churn, gx, gy) * (1.0f - flat);
                lv = e + (lv - e) * flat;
            }
            lv += wave * (colA[x] + colS[x] * rowC - colC[x] * rowS) * clamp01((lv - hit) * 12.0f);
            pool = minf(lv, lv >= a->deep ? 9.0f : a->top[k] * 0.001f) - hit;
        }
        float full = clamp01((pool - 0.003f) * 60.0f);
        // 縁のすぐ上の画素 (足場の上) は、満ちた時に足場の水との継ぎ目を薄くまたぐだけ
        if (hit >= a->deep - 0.001f) full *= 0.75f;
        if (full <= 0.0f && f < 0.002f && t < 0.002f && a->wet[k] < 0.004f) { a->wet[k] = 0.0f; o[0] = o[1] = o[2] = o[3] = 0; continue; }
        float foam = a->foam[k] * full;
        float wet = a->wet[k] * 0.9965f, wt = maxf(clamp01(f * 6.0f), clamp01(t * 2.0f));
        if (full > 0.5f) wt = 1.0f;
        if (wt > wet) wet += (wt - wet) * 0.5f;
        a->wet[k] = wet;
        float gx = (a->film[x < w - 1 ? k + 1 : k] - a->film[x > 0 ? k - 1 : k]) * 1.6f;
        float cf = f > 0.002f ? 1.0f - expf(-f * 1.7f) : 0.0f, ct = t > 0.002f ? 1.0f - expf(-t * 1.6f) : 0.0f, cm = clamp01(foam * 1.1f + rough * 0.45f * full);
        float shine = clamp01(clamp01(gx * 1.1f) + clamp01((f - 0.8f) * 0.6f)) * cf * (1.0f - full);
        float brk = t > 0.0f ? clamp01(a->white[k] / t) * ct : 0.0f;
        // 物に当たる水際の細い明るい線
        float shore = full * clamp01(1.0f - pool * 14.0f) * 0.45f;
        float deep = maxf(maxf(pool, 0.0f), maxf(cf * 0.16f, ct * 0.24f));
        float all = 1.0f - (1.0f - cf) * (1.0f - ct) * (1.0f - full), wh = 1.0f - (1.0f - shine * 0.8f) * (1.0f - brk) * (1.0f - cm) * (1.0f - shore);
        o[0] = (uint8_t)(clamp01(deep / DepthFull) * 255.0f);
        o[1] = (uint8_t)(clamp01(wh) * 255.0f);
        float damp = minf(wet * 0.5f, 0.125f + a->stain[k] * (0.375f / 255.0f)); // 光る物は黒ずまない段 (0.125) まで
        o[2] = (uint8_t)((damp + full * (1.0f - damp)) * 255.0f);
        o[3] = (uint8_t)(clamp01(all) * 255.0f);
    }
    }
}
