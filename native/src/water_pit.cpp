#include "mrp_native.h"
#include <math.h>
#include <string.h>

// 足場から床下の穴へこぼれる水の絵。色は塗らず、水面と同じシェーダ (MRP/Water の _Mode 5) が読む値だけを描く:
//   R = 水の厚み (1 = DepthFull 単位)・G = 白さ (砕けた水と泡)・B = 0〜0.5 は物の濡れ、1 は溜まった水・A = 水のある割合
//   溜まった水 = 画素ごとに、水面の高さから穴の中の物の高さを引いた厚み (低い配管から沈み、太い胴は水の上に残る)
//   落ちる水   = 宙の粒は細い筋の束・物の上を伝う粒は跡の残る流れ。画素の物より奥の粒は描かない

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
    const float* lip; int32_t lips;     // 縁ごと x・奥行き・外向き x y・勢い (0〜1)
    uint8_t* out;                       // w × h × 4 (下の行から)
};

static const float Squash = 0.58f, Rise = 0.81462f, DepthFull = 0.8f;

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
    // 縁を越えて垂れる膜: 飛び出した水の通り道に沿って、縁ごとに少しずつ揺れる筋を並べる
    for (int i = 0; i < a->lips; i++)
    {
        const float* l = a->lip + i * 5;
        if (l[4] < 0.02f) continue;
        uint32_t hash = (uint32_t)i * 2654435761u + 77u;
        for (int q = 0; q < 6; q++)
        {
            float side = (next(&hash) - 0.5f) * 0.34f, u = next(&hash), sway = 0.6f + 0.4f * sinf(a->time * (5.0f + 6.0f * u) + u * 40.0f), out = 0.25f + 0.7f * l[4];
            float reach = (0.1f + 0.16f * l[4]) * (0.7f + 0.6f * u);
            for (float t = 0.0f; t < reach; t += 0.03f)
            {
                float z = a->deep + 0.05f - 4.9f * t * t, x = l[0] + l[2] * out * t - l[3] * side, y = l[1] + l[3] * out * t + l[2] * side;
                float dx = l[2] * out, dy = l[3] * out * Squash - 9.8f * t * Rise, dl = sqrtf(dx * dx + dy * dy) + 1e-4f, thin = 1.0f - t / reach;
                streak(a, a->thick, a->white, (x - a->sx) * ppu, (y * Squash + z * Rise - a->sy) * ppu, z, dx / dl, dy / dl, (0.05f + 0.04f * u) * ppu, 0.035f * ppu, (0.25f + 0.45f * l[4]) * sway * (0.3f + 0.7f * thin), 0.12f + 0.5f * u * u * (1.0f - thin));
            }
        }
    }
    // 水面の泡はまわりへ広がる
    memcpy(a->tmp, a->foam, sizeof(float) * m);
    for (int y = 1; y < h - 1; y++) for (int x = 1; x < w - 1; x++)
    {
        int k = y * w + x; const float* f = a->tmp;
        a->foam[k] = f[k] * 0.72f + (f[k - 1] + f[k + 1]) * 0.09f + (f[k - w] + f[k + w]) * 0.05f;
    }
    const float t0 = a->time, wave = 0.012f * clamp01(a->level * 6.0f);
    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
    {
        int k = y * w + x;
        uint8_t* o = a->out + k * 4;
        float hit = a->hit[k] * 0.001f;
        if (hit > 5.0f) { o[0] = o[1] = o[2] = o[3] = 0; continue; }
        float f = a->film[k], t = a->thick[k];
        float lv = a->level + wave * (sinf(x * 0.21f + t0 * 1.7f) + sinf(x * 0.11f - y * 0.17f - t0 * 1.2f)), lid = lv >= a->deep ? 9.0f : a->top[k] * 0.001f;
        float pool = a->level > 0.012f ? minf(lv, lid) - hit : 0.0f, full = clamp01(pool * 40.0f);
        // 縁のすぐ上の画素 (足場の上) は、満ちた時に足場の水との継ぎ目を薄くまたぐだけ
        if (hit >= a->deep - 0.001f) full *= 0.75f;
        float foam = a->foam[k] * full;
        float wet = a->wet[k] * 0.9965f, wt = maxf(clamp01(f * 6.0f), clamp01(t * 2.0f));
        if (full > 0.5f) wt = 1.0f;
        if (wt > wet) wet += (wt - wet) * 0.5f;
        a->wet[k] = wet;
        float gx = (a->film[x < w - 1 ? k + 1 : k] - a->film[x > 0 ? k - 1 : k]) * 1.6f;
        float cf = 1.0f - expf(-f * 1.7f), ct = 1.0f - expf(-t * 1.6f), cm = clamp01(foam * 1.1f);
        float shine = clamp01(clamp01(gx * 1.1f) + clamp01((f - 0.8f) * 0.6f)) * cf * (1.0f - full);
        float brk = t > 0.0f ? clamp01(a->white[k] / t) * ct : 0.0f;
        // 物に当たる水際の細い明るい線
        float shore = full * clamp01(1.0f - pool * 14.0f) * 0.45f;
        float deep = maxf(maxf(pool, 0.0f), maxf(cf * 0.16f, ct * 0.24f));
        float all = 1.0f - (1.0f - cf) * (1.0f - ct) * (1.0f - full), wh = 1.0f - (1.0f - shine * 0.8f) * (1.0f - brk) * (1.0f - cm) * (1.0f - shore);
        o[0] = (uint8_t)(clamp01(deep / DepthFull) * 255.0f);
        o[1] = (uint8_t)(clamp01(wh) * 255.0f);
        o[2] = (uint8_t)((wet * 0.5f + full * (1.0f - wet * 0.5f)) * 255.0f);
        o[3] = (uint8_t)(clamp01(all) * 255.0f);
    }
}
