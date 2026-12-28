#include "mrp_native.h"
#include <math.h>
#include <string.h>

// 崖を流れ落ちる水の絵。色は塗らず、水面と同じシェーダ (MRP/Water の _Mode 4) が読む値だけを描く:
//   R = 水の厚み (1 = DepthFull 単位)・G = 白さ (砕けた水と泡)・B = 岩の濡れ・A = 水のある割合
//   縁   = 列ごとに、台地の水面と同じ厚みのまま垂れて薄れていく帯 (水面と切れ目なくつながる)
//   岩   = 伝う粒は通った跡が残り、つながった細い流れになる
//   宙   = 棚を離れた粒は細い筋の束
//   着水 = 筋は下の水面で止まり、落ちた所の泡が水面の上へ広がって消える

struct CliffArgs
{
    const float* pos; const float* vel; const float* crowd; const float* skin; int32_t n;
    float spacing;
    int32_t w, h; float ppu, sx, sy;
    int32_t c0, c1;                     // 描く列の範囲 (外は前の絵のまま)
    float floor;                        // 下の水面の高さ
    const float* rim;                   // 列ごとの縁の線 (下からの画素)
    const float* lip; const float* lipDepth; // 列ごとの越える勢い (0〜1) と、縁の水の深さ (単位)
    float* film; float* wet; float* foam;    // 回をまたいで残る: 伝う水の厚み・岩の濡れ・水面の泡 (w × h)
    float* thick; float* white; float* tmp;  // 仕事場 (w × h)
    float wetKeep;
    uint8_t* out;                       // w × h × 4 (下の行から)
    const float* ground;                // 列ごとの、下の床の高さ (floor はその上の水面の高さ)
    const float* cut;                   // 列ごとの、水を隠す手前の物の輪郭 (下からの画素・0 = 無し)。ここより下には描かない。負 = 下に床の無い所で、その高さの手前から薄れて消える
    const float* still;                 // 粒ごとの、着いてからの秒 (0 = まだ着いた所を調べていない)
    const float* foot;                 // 列ごとの、見えている下の端 (下からの画素)。垂れる帯はここまで
    const float* bare;                  // 列ごとの、足場の板の下の角 (下からの画素)。ここより下は宙なので、濡れた跡を残さない (0 = 下まで岩や壁)
    float spray;                        // 1 = 外の風にさらされて、長く落ちた水が細かく散る (0 = 散らない)
};

static const float Squash = 0.58f, Rise = 0.81462f, DepthFull = 0.8f;
static const float FadeLen = 2.2f;      // 下に床の無い所で水が薄れていく長さ (単位)
static const float EndFade = 0.45f;     // 面の左右の端で濡れた色が薄れる幅 (単位)
static const float LipOver = 0.4f;      // 垂れる帯を台地の水面へかぶせる長さ (単位・水面の縁と崖の絵の間に岩を見せない)

static inline float minf(float a, float b) { return a < b ? a : b; }
static inline float maxf(float a, float b) { return a > b ? a : b; }
static inline int mini(int a, int b) { return a < b ? a : b; }
static inline int maxi(int a, int b) { return a > b ? a : b; }
static inline float clamp01(float v) { return v < 0.0f ? 0.0f : v > 1.0f ? 1.0f : v; }
static inline float next(uint32_t* s) { *s = *s * 1664525u + 1013904223u; return (float)(*s >> 16) * (1.0f / 65536.0f); }

// 進む向き (ux, uy) へ伸びた楕円を足す。y が low より下 (水面の下) と縁の線より上には描かない
static inline void streak(const CliffArgs* a, float* into, float* tint, float cx, float cy, float ux, float uy, float pl, float pr, float amt, float tone, float low)
{
    float rx = fabsf(ux) * pl + pr, ry = fabsf(uy) * pl + pr;
    int x0 = maxi(a->c0, (int)(cx - rx)), x1 = mini(a->c1 - 1, (int)(cx + rx)), y0 = maxi((int)maxf(low, 0.0f), (int)maxf(cy - ry, 0.0f)), y1 = mini(a->h - 1, (int)(cy + ry));
    for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
    {
        if ((float)y > a->rim[x] || (float)y < fabsf(a->cut[x])) continue;
        float ex = x + 0.5f - cx, ey = y + 0.5f - cy, along = (ex * ux + ey * uy) / pl, side = (ex * uy - ey * ux) / pr, d2 = along * along + side * side;
        if (d2 >= 1.0f) continue;
        float g = (1.0f - d2) * amt;
        into[y * a->w + x] += g;
        if (tint) tint[y * a->w + x] += g * tone;
    }
}

MRP_API void mrp_cliff_draw(CliffArgs* a)
{
    const int w = a->w, h = a->h, c0 = maxi(a->c0, 0), c1 = mini(a->c1, w);
    if (c1 - c0 < 3) return;
    a->c0 = c0; a->c1 = c1;
    for (int y = 0; y < h; y++)
    {
        int o = y * w;
        for (int x = c0; x < c1; x++) { a->film[o + x] *= 0.84f; a->foam[o + x] *= 0.925f; a->thick[o + x] = 0.0f; a->white[o + x] = 0.0f; }
    }
    const float s = a->spacing, ppu = a->ppu;
    int foamTop = 0;
    for (int i = 0; i < a->n; i++)
    {
        const float* p = a->pos + i * 4; const float* v = a->vel + i * 4;
        float cx = (p[0] - a->sx) * ppu, cy = (p[1] * Squash + p[2] * Rise - a->sy) * ppu, big = s * ppu * 8.0f;
        if (cx < c0 - big || cx > c1 + big || cy < -big || cy > h + big) continue;
        const int col = mini(maxi((int)cx, 0), w - 1);
        float flat = a->ground[col] + a->floor;
        float low = (p[1] * Squash + flat * Rise - a->sy) * ppu, size = maxf(cbrtf(p[3]), 0.8f);
        uint32_t hash = (uint32_t)(v[3] * 16777216.0f) * 2654435761u + 977u;
        if (p[2] < flat + 0.14f)
        {
            if (a->skin[i] < -0.5f || a->still[i] <= 0.0f || a->cut[col] != 0.0f) continue; // 水面の無い所 (機械や茂みの裏) に着いた・まだ調べていない
            // 着いた水: 水面に泡を残す (床に寝た楕円)。着いた所から広がりながら薄くなる
            const float grow = 0.7f + 1.1f * clamp01(a->still[i] * (1.0f / 0.3f));
            float r = s * ppu * (0.9f + 0.9f * next(&hash)) * size * grow, amt = 0.07f * size / (grow * grow);
            int x0 = maxi(c0, (int)(cx - r)), x1 = mini(c1 - 1, (int)(cx + r)), y0 = maxi(0, (int)(low - r * Squash)), y1 = mini(h - 1, (int)(low + r * Squash));
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                float ex = (x + 0.5f - cx) / r, ey = (y + 0.5f - low) / (r * Squash), d2 = ex * ex + ey * ey;
                if (d2 < 1.0f) { float* f = a->foam + y * w + x; *f = minf(*f + amt * (1.0f - d2), 1.2f); }
            }
            foamTop = maxi(foamTop, y1);
            continue;
        }
        float vx = v[0], vy = v[1] * Squash + v[2] * Rise, sv = sqrtf(vx * vx + vy * vy);
        float ux = sv > 1e-3f ? vx / sv : 0.0f, uy = sv > 1e-3f ? vy / sv : 1.0f;
        if (a->skin[i] > 0.45f)
        {
            float pr = s * 0.2f * ppu, pl = pr * (1.6f + minf(sv * 1.1f, 4.0f));
            for (int q = 0; q < 3; q++)
            {
                float off = (next(&hash) - 0.5f) * s * 1.5f * ppu, u = next(&hash), lag = (u - 0.5f) * s * 2.5f * ppu;
                streak(a, a->film, 0, cx + off * uy + lag * ux, cy - off * ux + lag * uy, ux, uy, pl, pr, (0.05f + 0.16f * u) * minf(p[3], 2.0f), 0.0f, low);
            }
            continue;
        }
        float mob = a->crowd[i], sp = sqrtf(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]), rush = clamp01((sp - 3.0f) * 0.5f);
        const float torn = a->spray * clamp01((sp - 4.0f) * 0.3f); // 風に裂かれて霧になっていく割合
        int parts = torn > 0.15f ? 8 : rush > 0.2f ? 5 : 1;
        float R = s * (0.17f + 0.5f * mob * mob) * minf(size, 1.4f) * (1.0f - 0.7f * rush), pr = maxf(R * ppu, 0.9f), pl = pr * (1.0f + minf(sv * 0.25f, 1.2f) + minf(sv, 8.0f) * rush);
        pl *= 1.0f + 0.8f * torn; pr = maxf(pr * (1.0f - 0.3f * torn), 0.8f);
        for (int q = 0; q < parts; q++)
        {
            float ox = 0.0f, oy = 0.0f, u = 0.5f;
            if (parts > 1) { ox = (next(&hash) - 0.5f) * s * (2.8f + 3.6f * torn) * ppu; oy = (next(&hash) - 0.5f) * s * (5.0f + 11.0f * torn) * ppu; u = next(&hash); }
            streak(a, a->thick, a->white, cx + ox, cy + oy, ux, uy, pl, pr, (0.35f + 0.5f * u * u) * (1.0f - 0.35f * torn), clamp01(rush * (0.25f + 0.75f * u * u)), low);
        }
    }
    // 水面の泡はまわりへ広がる
    int top = 0;
    for (int y = h - 1; y > 0 && !top; y--) for (int x = c0; x < c1; x++) if (a->foam[y * w + x] > 0.01f) { top = y; break; }
    top = mini(maxi(top, foamTop) + 2, h - 2);
    for (int y = 1; y <= top; y++) for (int x = c0 + 1; x < c1 - 1; x++)
    {
        int k = y * w + x; const float* f = a->foam;
        a->tmp[k] = f[k] * 0.72f + (f[k - 1] + f[k + 1]) * 0.09f + (f[k - w] + f[k + w]) * 0.05f;
    }
    for (int y = 1; y <= top; y++) memcpy(a->foam + y * w + c0 + 1, a->tmp + y * w + c0 + 1, sizeof(float) * (c1 - c0 - 2));

    const float over = LipOver * ppu;
    for (int y = 0; y < h; y++) for (int x = c0; x < c1; x++)
    {
        int k = y * w + x;
        float f = a->film[k], t = a->thick[k], foam = a->foam[k];
        float wet = a->wet[k] * a->wetKeep, wt = clamp01(f * 6.0f);
                // 縁から垂れる帯: 縁の線で台地の水面と同じ厚みと濃さ・下ほど薄れる
        float lip = 0.0f, under = a->rim[x] - (float)y;
        if (under >= -over && a->lip[x] > 0.01f && (float)y >= a->cut[x])
        {
            float len = minf((0.3f + 1.5f * a->lip[x]) * ppu, maxf(a->rim[x] - a->foot[x], 1.0f)), q = 1.0f - maxf(under, 0.0f) / len;
            if (q > 0.0f) lip = q * (0.6f + 0.4f * q) * minf(a->lip[x] * 5.0f, 1.0f) * clamp01((under + over) / (over * 0.6f));
        }
        // 水が触れた岩は濡れる (垂れる帯の下も・水面の泡の所は岩でない)
        if (under >= 0.0f) wt = maxf(wt, clamp01(lip * 4.0f));
        if (wt > wet) wet += (wt - wet) * 0.5f;
        const bool air = (float)y < a->bare[x];
        if (air) wet = 0.0f;
        a->wet[k] = wet;
        uint8_t* o = a->out + k * 4;
        if ((float)y < a->cut[x]) { o[0] = o[1] = o[2] = o[3] = 0; continue; } // 手前の物と部屋の絵の下には、広がった泡も濡れも出さない
        const float fade = a->cut[x] < 0.0f ? clamp01(((float)y + a->cut[x]) / (FadeLen * ppu)) : 1.0f;
        wet *= fade * clamp01(minf((float)x + 0.5f, (float)(w - x) - 0.5f) / (EndFade * ppu)); // 面の左右の端で、濡れた色が縦に切れないように
        if (f < 0.012f && t < 0.02f && foam < 0.02f && lip < 0.01f) { o[0] = o[1] = o[3] = 0; o[2] = (uint8_t)(wet * 255.0f); continue; }
        if (air) wet = 0.2f; // 宙の水も筋の形で描く (シェーダは濡れの無い所の水を水面の泡として描く)
        float gx = (a->film[x < c1 - 1 ? k + 1 : k] - a->film[x > c0 ? k - 1 : k]) * 1.6f;
        float cf = 1.0f - expf(-f * 1.7f), ct = 1.0f - expf(-t * 1.6f), cm = clamp01(foam * 1.1f);
        float shine = clamp01(clamp01(gx * 1.1f) + clamp01((f - 0.8f) * 0.6f)) * cf * (1.0f - lip);
        float brk = t > 0.0f ? clamp01(a->white[k] / t) * ct * (1.0f - 0.7f * lip) : 0.0f;
        float deep = maxf(maxf(sqrtf(lip) * minf(maxf(a->lipDepth[x], 0.27f), 0.6f), cf * 0.16f), maxf(ct * 0.24f, cm * 0.1f));
        float all = 1.0f - (1.0f - cf) * (1.0f - ct) * (1.0f - lip) * (1.0f - cm), wh = 1.0f - (1.0f - shine * 0.8f) * (1.0f - brk) * (1.0f - cm);
        o[0] = (uint8_t)(clamp01(deep / DepthFull) * 255.0f);
        o[1] = (uint8_t)(clamp01(wh) * 255.0f);
        o[2] = (uint8_t)(wet * 255.0f);
        o[3] = (uint8_t)(clamp01(all) * fade * 255.0f);
    }
}
