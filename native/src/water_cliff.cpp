#include "mrp_native.h"
#include "simd.h"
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

// 残った水を減らす。見えないほど薄い水は 0 にする (いつまでも小さくなり続ける値は、計算が遅く、空の画素として飛ばせない)
static inline void fade_out(float* p, float keep, int n)
{
    const F4 v = load_n(p, n);
    if (!bits(v > 0.0f)) return;
    const F4 k = v * keep;
    store_n(p, only(k > 1e-4f, k), n);
}

// 進む向き (ux, uy) へ伸びた楕円を足す。y が low より下 (水面の下) と縁の線より上には描かない
static inline void streak(const CliffArgs* a, float* into, float* tint, float cx, float cy, float ux, float uy, float pl, float pr, float amt, float tone, float low)
{
    float rx = fabsf(ux) * pl + pr, ry = fabsf(uy) * pl + pr;
    const Slant span(ux, uy, pl, pr);
    int x0 = maxi(a->c0, (int)(cx - rx)), x1 = mini(a->c1 - 1, (int)(cx + rx)), y0 = maxi((int)maxf(low, 0.0f), (int)maxf(cy - ry, 0.0f)), y1 = mini(a->h - 1, (int)(cy + ry));
    for (int y = y0; y <= y1; y++)
    {
        const float ey = y + 0.5f - cy;
        const F4 eyx = f4(ey * uy), eyy = f4(ey * ux), fy = f4((float)y);
        int xa = x0, xb = x1;
        span.Row(ey, cx, xa, xb);
        for (int x = xa; x <= xb; x += 4)
        {
            const int k = y * a->w + x, n = a->w - x; // 範囲の外の画素には 0 を足す (端数の分岐を避ける)
            const F4 ex = to_f(i4(x) + i4(0, 1, 2, 3)) + 0.5f - cx, along = (ex * ux + eyx) / pl, side = (ex * uy - eyy) / pr, d2 = along * along + side * side;
            const I4 in = without(without((d2 < 1.0f) & first(xb - x + 1), fy > load_n(a->rim + x, n)), fy < vabs(load_n(a->cut + x, n)));
            const F4 g = only(in, (1.0f - d2) * amt);
            store_n(into + k, load_n(into + k, n) + g, n);
            if (tint) store_n(tint + k, load_n(tint + k, n) + g * tone, n);
        }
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
        for (int x = c0; x < c1; x += 4) { fade_out(a->film + o + x, 0.84f, c1 - x); fade_out(a->foam + o + x, 0.925f, c1 - x); }
        memset(a->thick + o + c0, 0, sizeof(float) * (c1 - c0)); memset(a->white + o + c0, 0, sizeof(float) * (c1 - c0));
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
            for (int y = y0; y <= y1; y++)
            {
                const F4 ey = f4((y + 0.5f - low) / (r * Squash)), ey2 = ey * ey;
                for (int x = x0; x <= x1; x += 4)
                {
                    const int c = w - x;
                    const F4 ex = (to_f(i4(x) + i4(0, 1, 2, 3)) + 0.5f - cx) / r, d2 = ex * ex + ey2;
                    float* f = a->foam + y * w + x;
                    const F4 was = load_n(f, c);
                    store_n(f, pick((d2 < 1.0f) & first(x1 - x + 1), vmin(was + amt * (1.0f - d2), 1.2f), was), c);
                }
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
    for (int y = h - 1; y > 0 && !top; y--) for (int x = c0; x < c1; x += 4) if (bits(load_n(a->foam + y * w + x, c1 - x) > 0.01f)) { top = y; break; }
    top = mini(maxi(top, foamTop) + 2, h - 2);
    for (int y = 1; y <= top; y++) for (int x = c0 + 1; x < c1 - 1; x += 4)
    {
        const int n = c1 - 1 - x; const float* f = a->foam + y * w + x;
        const F4 side = load_n(f - 1, n) + load_n(f + 1, n), up = load_n(f - w, n) + load_n(f + w, n);
        store_n(a->tmp + y * w + x, load_n(f, n) * 0.72f + side * 0.09f + up * 0.05f, n);
    }
    for (int y = 1; y <= top; y++) memcpy(a->foam + y * w + c0 + 1, a->tmp + y * w + c0 + 1, sizeof(float) * (c1 - c0 - 2));

    const float over = LipOver * ppu;
    // 列 4 つごとの、縁から垂れる帯が届く一番下の行 (仕事場 tmp はもう空いている)
    float* reach = a->tmp;
    for (int x = c0; x < c1; x += 4)
    {
        float low = 1e9f;
        for (int i = x; i < mini(x + 4, c1); i++)
            if (a->lip[i] > 0.01f) low = minf(low, a->rim[i] - minf((0.3f + 1.5f * a->lip[i]) * ppu, maxf(a->rim[i] - a->foot[i], 1.0f)) - 1.0f);
        reach[(x - c0) >> 2] = low;
    }
    for (int y = 0; y < h; y++) for (int x = c0; x < c1; x += 4)
    {
        const int k = y * w + x, n = mini(c1 - x, 4);
        const F4 fy = f4((float)y), xs = to_f(i4(x) + i4(0, 1, 2, 3));
        const F4 f = load_n(a->film + k, n), t = load_n(a->thick + k, n), foam = load_n(a->foam + k, n), was = load_n(a->wet + k, n);
        const bool hung = (float)y >= reach[(x - c0) >> 2];
        if (!hung && !bits(f + t + foam + was > 0.0f)) { memset(a->out + k * 4, 0, (size_t)n * 4); continue; } // 水も濡れも無い
        F4 wet = was * a->wetKeep, wt = sat(f * 6.0f);
        wet = only(wet > 0.002f, wet);
        // 縁から垂れる帯: 縁の線で台地の水面と同じ厚みと濃さ・下ほど薄れる
        const F4 rim = load_n(a->rim + x, n), cut = load_n(a->cut + x, n), lp = load_n(a->lip + x, n), under = rim - fy;
        const I4 hang = first(n) & (under >= -over) & (lp > 0.01f) & (fy >= cut);
        F4 lip = f4(0.0f);
        if (hung && bits(hang))
        {
            const F4 len = vmin((0.3f + 1.5f * lp) * ppu, vmax(rim - load_n(a->foot + x, n), 1.0f)), q = 1.0f - vmax(under, 0.0f) / len;
            lip = only(hang & (q > 0.0f), q * (0.6f + 0.4f * q) * vmin(lp * 5.0f, 1.0f) * sat((under + over) / (over * 0.6f)));
        }
        // 水が触れた岩は濡れる (垂れる帯の下も・水面の泡の所は岩でない)
        wt = pick(under >= 0.0f, vmax(wt, sat(lip * 4.0f)), wt);
        wet = pick(wt > wet, wet + (wt - wet) * 0.5f, wet);
        const I4 air = fy < load_n(a->bare + x, n);
        wet = pick(air, f4(0.0f), wet);
        store_n(a->wet + k, wet, n);
        uint8_t* o = a->out + k * 4;
        const I4 on = without(first(n), fy < cut); // 手前の物と部屋の絵の下には、広がった泡も濡れも出さない
        if (!bits(on)) { memset(o, 0, (size_t)n * 4); continue; }
        const F4 fade = pick(cut < 0.0f, sat((fy + cut) / (FadeLen * ppu)), f4(1.0f));
        wet = wet * (fade * sat(vmin(xs + 0.5f, to_f(i4(w) - (i4(x) + i4(0, 1, 2, 3))) - 0.5f) / (EndFade * ppu))); // 面の左右の端で、濡れた色が縦に切れないように
        const I4 dry = (f < 0.012f) & (t < 0.02f) & (foam < 0.02f) & (lip < 0.01f), draw = without(on, dry);
        const F4 zero = f4(0.0f);
        if (!bits(draw)) { store_rgba(o, zero, zero, wet * 255.0f, zero, on, n); continue; }
        wet = pick(without(air, dry), f4(0.2f), wet); // 宙の水も筋の形で描く (シェーダは濡れの無い所の水を水面の泡として描く)
        const F4 left = x > c0 ? load_n(a->film + k - 1, n) : prev(f);
        F4 right;
        if (c1 - x > 4) right = load(a->film + k + 1);
        else { float e[4]; store(e, f); for (int i = n; i < 4; i++) e[i] = e[n - 1]; right = next1(load(e)); }
        const F4 gx = (right - left) * 1.6f;
        const F4 cf = 1.0f - exp_neg((f4(0.0f) - f) * 1.7f), ct = 1.0f - exp_neg((f4(0.0f) - t) * 1.6f), cm = sat(foam * 1.1f);
        const F4 shine = sat(sat(gx * 1.1f) + sat((f - 0.8f) * 0.6f)) * cf * (1.0f - lip);
        const F4 brk = only(t > 0.0f, sat(load_n(a->white + k, n) / t) * ct * (1.0f - 0.7f * lip));
        const F4 deep = vmax(vmax(vsqrt(lip) * vmin(vmax(load_n(a->lipDepth + x, n), 0.27f), 0.6f), cf * 0.16f), vmax(ct * 0.24f, cm * 0.1f));
        const F4 all = 1.0f - (1.0f - cf) * (1.0f - ct) * (1.0f - lip) * (1.0f - cm), wh = 1.0f - (1.0f - shine * 0.8f) * (1.0f - brk) * (1.0f - cm);
        store_rgba(o, only(draw, sat(deep / DepthFull) * 255.0f), only(draw, sat(wh) * 255.0f), wet * 255.0f, only(draw, sat(all) * fade * 255.0f), on, n);
    }
}
