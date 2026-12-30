#include "mrp_native.h"
#include "simd.h"
#include <string.h>

// 水面の波 (絵だけ。水の量の計算には返さない)。
// カメラの周りの升で浅い水の波の式 h_tt = div(c² grad h) を解く。c² = 重力 × 深さなので、浅い所では遅く、深い所では速い。
// 水の無い升・壁・水から出ている家具との境目は流れを 0 にする (波が跳ね返る)。升の外周は少しずつ弱めて、端での跳ね返りを消す。
// 床は斜めに見下ろした絵なので、縦は横の Squash 倍の速さで進める (輪が横長の楕円になる)

struct WaveArgs
{
    float* h; float* v; float* c2;      // 高さ・上下の速さ・波の速さの 2 乗 (0 = 水が無い)。どれも w × rows
    uint8_t* out;                       // w × rows × 4: RG = 傾き・B = 曲がり (底に集まる光)・A = 255
    int32_t w, rows, steps;
    float dt, cell, keep;               // keep = 1 刻みに残る速さの割合
    int32_t shiftX, shiftY;             // 升の窓を動かした数 (mrp_wave_move だけ)
    // 水の地図 (mrp_wave_move だけ): 水の升 (sub × sub 個の小升) と小升の壁
    const int32_t* depth; const int16_t* furn; const uint8_t* open; const uint8_t* solid;
    int32_t mw, mh, sub, sw, sh;
    int32_t ox, oy;                     // 窓の左下の小升
    int32_t minDepth;
    float speed2, maxC2;                // 深さ 1 (1024 分の 1 単位) あたりの c²・上限
    float sticky;                       // 水の粘り (単位²/秒): 升の数個ぶんしかない細かい波ほど早く消える
};

static const float Squash2 = 0.36f;
static const int Border = 10, MaxW = 512;
static const float SlopeScale = 212.0f, BendScale = 24.0f; // 傾き ±0.6・曲がり ±5.3 で 8 ビットいっぱい

// 窓を動かして中身をずらし、波の速さを水の地図から作り直す
MRP_API void mrp_wave_move(WaveArgs* a)
{
    const int w = a->w, n = a->rows, sx = a->shiftX, sy = a->shiftY;
    if (sx != 0 || sy != 0)
    {
        float* const maps[2] = { a->h, a->v };
        for (int r = 0; r < n; r++)
        {
            const int y = sy >= 0 ? r : n - 1 - r, from = y + sy; // 読む行をまだ書いていない順に回す
            for (float* p : maps)
            {
                float* d = p + y * w;
                if (from < 0 || from >= n || sx >= w || sx <= -w) { memset(d, 0, sizeof(float) * w); continue; }
                const float* s = p + from * w;
                const int len = w - (sx < 0 ? -sx : sx);
                if (sx >= 0) { memmove(d, s + sx, sizeof(float) * len); memset(d + len, 0, sizeof(float) * (w - len)); }
                else { memmove(d - sx, s, sizeof(float) * len); memset(d, 0, sizeof(float) * (w - len)); }
            }
        }
    }
    for (int y = 0; y < n; y++)
    {
        const int gy = a->oy + y, my = gy >= 0 ? gy / a->sub : -1;
        for (int x = 0; x < w; x++)
        {
            const int i = y * w + x, gx = a->ox + x, mx = gx >= 0 ? gx / a->sub : -1;
            float c = 0.0f;
            if (mx >= 0 && my >= 0 && mx < a->mw && my < a->mh && gx < a->sw && gy < a->sh)
            {
                const int k = my * a->mw + mx, d = a->depth[k];
                if (d >= a->minDepth && a->open[k] && (a->solid[gy * a->sw + gx] || (a->furn && a->furn[k])))
                {
                    c = (float)d * a->speed2;
                    if (c > a->maxC2) c = a->maxC2;
                }
            }
            a->c2[i] = c;
            // 外周の升は速さを書き換えないので、窓を動かして入ってきた波を残すと湧き続ける
            if (c == 0.0f || x == 0 || y == 0 || x == w - 1 || y == n - 1) { a->h[i] = 0.0f; a->v[i] = 0.0f; }
        }
    }
}

// steps 刻み進める。返り値 = 残っている波の一番大きい高さ
MRP_API float mrp_wave_step(WaveArgs* a)
{
    const int w = a->w, n = a->rows;
    const float k = a->dt / (a->cell * a->cell), kv = k * a->sticky;
    if (w > MaxW) return 0.0f;
    float below[MaxW], here[MaxW]; // この刻みで書き換える前の速さ (下の行と今の行)
    for (int s = 0; s < a->steps; s++)
    {
        memcpy(here, a->v, sizeof(float) * w);
        for (int y = 1; y < n - 1; y++)
        {
            const float* h = a->h + y * w; const float* c = a->c2 + y * w; float* v = a->v + y * w;
            const int by = y < n - 1 - y ? y : n - 1 - y;
            const float rowKeep = a->keep * (by < Border ? 0.8f + 0.2f * (float)by / Border : 1.0f);
            memcpy(below, here, sizeof(float) * w);
            memcpy(here, v, sizeof(float) * w);
            int x = 1;
            for (; x + 4 <= w - 1; x += 4)
            {
                const F4 hc = load(h + x), cc = load(c + x);
                const F4 e = vmin(cc, load(c + x + 1)) * (load(h + x + 1) - hc) + vmin(cc, load(c + x - 1)) * (load(h + x - 1) - hc);
                const F4 f = vmin(cc, load(c + x + w)) * (load(h + x + w) - hc) + vmin(cc, load(c + x - w)) * (load(h + x - w) - hc);
                const F4 vc = load(here + x);
                const F4 g = load(here + x + 1) + load(here + x - 1) + load(below + x) + load(v + x + w) - vc * 4.0f;
                store(v + x, only(cc > f4(0.0f), (vc + (e + f * Squash2) * k + g * kv) * rowKeep));
            }
            for (; x < w - 1; x++)
            {
                const float hc = h[x], cc = c[x];
                #define LOW(q) (cc < (q) ? cc : (q))
                const float e = LOW(c[x + 1]) * (h[x + 1] - hc) + LOW(c[x - 1]) * (h[x - 1] - hc);
                const float f = LOW(c[x + w]) * (h[x + w] - hc) + LOW(c[x - w]) * (h[x - w] - hc);
                #undef LOW
                const float vc = here[x], g = here[x + 1] + here[x - 1] + below[x] + v[x + w] - vc * 4.0f;
                v[x] = cc > 0.0f ? (vc + (e + f * Squash2) * k + g * kv) * rowKeep : 0.0f;
            }
            for (int b = 1; b < Border; b++)
            {
                const float t = 0.8f + 0.2f * (float)b / Border;
                v[b] *= t; v[w - 1 - b] *= t;
            }
        }
        // 平らへ戻る向きの弱い引き (押しのけた量の端数がたまり続けない)
        const F4 dt = f4(a->dt), rest = f4(1.0f - 0.35f * a->dt);
        for (int i = 0, m = w * n; i + 4 <= m; i += 4) store(a->h + i, (load(a->h + i) + load(a->v + i) * dt) * rest);
    }

    float top = 0.0f;
    const float gs = SlopeScale * 0.5f / a->cell, bs = BendScale / (a->cell * a->cell);
    for (int y = 1; y < n - 1; y++)
    {
        const float* h = a->h + y * w; const float* c = a->c2 + y * w; uint8_t* o = a->out + y * w * 4;
        F4 best = f4(0.0f);
        for (int x = 1; x < w - 1; x += 4)
        {
            const int left = w - 1 - x, q = left < 4 ? w - 5 : x; // 行の終わりは 4 つぶん戻って重ねて書く
            const F4 hc = load(h + q), z = f4(0.0f);
            // 水の無い隣は自分と同じ高さとみなす
            const F4 e = pick(load(c + q + 1) > z, load(h + q + 1), hc), l = pick(load(c + q - 1) > z, load(h + q - 1), hc);
            const F4 u = pick(load(c + q + w) > z, load(h + q + w), hc), d = pick(load(c + q - w) > z, load(h + q - w), hc);
            best = vmax(best, vabs(hc));
            const F4 lo = z, hi = f4(255.0f), mid = f4(128.0f);
            const F4 r = vmin(hi, vmax(lo, (e - l) * gs + mid)), g = vmin(hi, vmax(lo, (u - d) * gs + mid));
            const F4 b = vmin(hi, vmax(lo, (hc * 4.0f - e - l - u - d) * bs + mid));
            store((int32_t*)(o + q * 4), to_i(r) | shl<8>(to_i(g)) | shl<16>(to_i(b)) | i4((int32_t)0xff000000));
        }
        float t[4]; store(t, best);
        for (float q : t) if (q > top) top = q;
    }
    return top;
}
