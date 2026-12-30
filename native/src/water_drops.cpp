#include "mrp_native.h"
#include "simd.h"
#include <math.h>
#include <string.h>

// 立体の水。階段・滝・しぶきのように上下に重なる所の水を、粒の集まりとして動かして描く。
//   座標 = x・床の奥行き y (絵の縦 / Squash)・高さ z (どれも単位)。
//   動かし方 = 近くの粒どうしが決まった密さより詰まらないように押し合う (密度の拘束・粒は引き合わない)。
//   当たる形 = 面までの距離の格子 (立体の場面から焼いた物) と、人の体の筒。
//   絵 = 粒を斜め上からの向きに写して厚みと水面の向きを出し、光の照り返しと泡まで塗った色を返す。
//   手前にある段や手すりの陰は、焼いた奥行きの地図と比べて隠す。
// 見た目と、床の水へ渡す量だけに使う (端末ごとに少し違ってよい)

struct DropsArgs
{
    float* pos; float* vel;             // 粒ごと x y z 量 / vx vy vz 粒の番号 (0〜1・筋の模様を決める)
    int32_t n, substeps;
    float dt, spacing;
    const uint8_t* sdf; int32_t nx, ny, nz; float cell, ox, oy, oz;
    const float* body; int32_t bodyN;   // 人ごと x y z 半径 高さ
    float floor;                        // 格子の外の床の高さ
    float* crowd;                       // 出: 粒ごとの混み具合 (0 = 離れた滴 〜 1 = 水の中)
    float* tmp; int32_t tmpN;           // 仕事場 (粒 1 つに 12)
    int32_t* itmp; int32_t itmpN;       // 仕事場 (粒 1 つに 2 + 隣 Near + 1・升の数 + 1)
    float cling, drag, cohere;          // 岩肌を伝う水: 面へ引く強さ・面での粘り (1/秒)・粒どうしの引き合い (0 = 無し)
    float* skin;                        // 出: 粒ごとの、面を伝っている度合い (0〜1・cling が 0 なら触らない)
};

struct DropsDrawArgs
{
    const float* pos; const float* vel; const float* crowd; int32_t n;
    float spacing;
    const uint16_t* depth;              // 焼いた奥行きの地図 (無ければ null)
    int32_t w, h; float ppu, sx, sy;    // 絵の大きさ・1 単位の画素・左下 (絵の座標)
    float* tmp;                         // w × h × 6 + 霧の升 ((w / 4 + 2) × (h / 4 + 2))
    uint8_t* out;                       // w × h × 4 (下の行から)
    float mist;                         // 砕けた水の霧の濃さ (0 = 出さない)
    int32_t strands;                    // 速く落ちる粒を、この数の細い筋の束として描く (1 = そのまま)
    float fadeTop, fadeLow;             // この高さから下で薄れ、fadeLow で消える (同じ値 = 薄れない)
    int32_t drawn;                      // 出: 見えた粒の数
};

static const float Squash = 0.58f, Rise = 0.81462f, Gravity = 9.8f;
static const float SdfReach = 0.3f, ClingReach = 0.14f;
static const int Near = 32;             // 1 粒が見る隣の数の上限

static inline float minf(float a, float b) { return a < b ? a : b; }
static inline float maxf(float a, float b) { return a > b ? a : b; }
static inline float clamp01(float v) { return v < 0.0f ? 0.0f : v > 1.0f ? 1.0f : v; }

// 面までの距離 (外 = 正・格子の外は遠い扱い)。4 か所をまとめて引く
static inline F4 sdf_at4(const DropsArgs* a, F4 x, F4 y, F4 z)
{
    F4 fx = (x - a->ox) / a->cell, fy = (y - a->oy) / a->cell, fz = (z - a->oz) / a->cell;
    const F4 zero = f4(0.0f);
    const I4 out = (fx < zero) | (fy < zero) | (fz < zero) | (fx >= (float)(a->nx - 1)) | (fy >= (float)(a->ny - 1)) | (fz >= (float)(a->nz - 1));
    const int far_ = bits(out);
    if (far_ == 15) return f4(SdfReach);
    const I4 xi = to_i(fx), yi = to_i(fy), zi = to_i(fz);
    fx = fx - to_f(xi); fy = fy - to_f(yi); fz = fz - to_f(zi);
    int32_t i[4], j[4], k[4], c[4][4];
    store(i, xi); store(j, yi); store(k, zi);
    const int sy = a->nx, sz = a->nx * a->ny;
    for (int n = 0; n < 4; n++)
    {
        if (far_ >> n & 1) { c[0][n] = c[1][n] = c[2][n] = c[3][n] = 0; continue; }
        const uint8_t* p = a->sdf + k[n] * sz + j[n] * sy + i[n];
        c[0][n] = p[0] | p[1] << 16; c[1][n] = p[sy] | p[sy + 1] << 16;
        c[2][n] = p[sz] | p[sz + 1] << 16; c[3][n] = p[sz + sy] | p[sz + sy + 1] << 16;
    }
    F4 e[4];
    for (int n = 0; n < 4; n++)
    {
        const I4 v = load(c[n]);
        const F4 l = to_f(v & i4(0xffff)), r = to_f(shr<16>(v));
        e[n] = l + (r - l) * fx;
    }
    const F4 c0 = e[0] + (e[1] - e[0]) * fy, c1 = e[2] + (e[3] - e[2]) * fy;
    return pick(out, f4(SdfReach), (c0 + (c1 - c0) * fz - 128.0f) * (SdfReach / 127.0f));
}

// 面から離れる向き (長さはそろえていない)
static inline void slope(const DropsArgs* a, const float* p, float& gx, float& gy, float& gz)
{
    const float e = a->cell * 0.7f;
    float u[4], v[4];
    store(u, sdf_at4(a, f4(p[0] + e, p[0] - e, p[0], p[0]), f4(p[1], p[1], p[1] + e, p[1] - e), f4(p[2])));
    store(v, sdf_at4(a, f4(p[0]), f4(p[1]), f4(p[2] + e, p[2] - e, p[2] + e, p[2] - e)));
    gx = u[0] - u[1]; gy = u[2] - u[3]; gz = v[0] - v[1];
}

// 粒 i から 4 つぶん (最後は同じ粒で埋める) の面までの距離
static inline void sdf_of(const DropsArgs* a, const float* p, int i, int n, float* d)
{
    const float* p0 = p + i * 4; const float* p1 = i + 1 < n ? p0 + 4 : p0; const float* p2 = i + 2 < n ? p0 + 8 : p0; const float* p3 = i + 3 < n ? p0 + 12 : p0;
    F4 x = load(p0), y = load(p1), z = load(p2), w = load(p3);
    transpose(x, y, z, w);
    store(d, sdf_at4(a, x, y, z));
}

// 粒の中心を面と人の体から出す。動いた分の一部を面に沿って止める (床の水のねばり)
static inline void collide(const DropsArgs* a, const float* from, float* p, float r, float d)
{
    if (d < r)
    {
        float gx, gy, gz;
        slope(a, p, gx, gy, gz);
        float l = sqrtf(gx * gx + gy * gy + gz * gz);
        if (l > 1e-5f)
        {
            float q = (r - d) / l;
            p[0] += gx * q; p[1] += gy * q; p[2] += gz * q;
            float dx = p[0] - from[0], dy = p[1] - from[1], dz = p[2] - from[2];
            float nd = (dx * gx + dy * gy + dz * gz) / (l * l);
            const float Hold = 0.035f;
            p[0] -= (dx - gx * nd) * Hold; p[1] -= (dy - gy * nd) * Hold; p[2] -= (dz - gz * nd) * Hold;
        }
    }
    if (p[2] < a->floor + r) p[2] = a->floor + r; // 格子の外の床
    for (int b = 0; b < a->bodyN; b++)
    {
        const float* c = a->body + b * 5;
        if (p[2] < c[2] || p[2] > c[2] + c[4]) continue;
        float dx = p[0] - c[0], dy = p[1] - c[1], q = dx * dx + dy * dy, R = c[3] + r;
        if (q >= R * R || q < 1e-8f) continue;
        q = sqrtf(q);
        p[0] += dx * (R / q - 1.0f); p[1] += dy * (R / q - 1.0f);
    }
}

// 面の近くの水は面へ引かれて伝い、面から勢いよく離れる水 (棚の縁を飛び出した水) はそのまま落ちる
static inline float cling(const DropsArgs* a, const float* p, float* v, float dt, float d)
{
    if (d >= ClingReach) return 0.0f;
    float gx, gy, gz;
    slope(a, p, gx, gy, gz);
    float l = sqrtf(gx * gx + gy * gy + gz * gz);
    if (l < 1e-5f) return 0.0f;
    gx /= l; gy /= l; gz /= l;
    if (v[0] * gx + v[1] * gy + v[2] * gz > 1.1f) return 0.0f;
    float near_ = clamp01((ClingReach - d) / (ClingReach * 0.6f)), pull = a->cling * near_ * dt, keep = 1.0f / (1.0f + a->drag * near_ * dt);
    v[0] = (v[0] - gx * pull) * keep; v[1] = (v[1] - gy * pull) * keep; v[2] = (v[2] - gz * pull) * keep;
    return near_;
}

// 戻り = 1 (仕事場が足りなければ 0 で何もしない)
MRP_API int32_t mrp_drops_step(DropsArgs* a)
{
    int n = a->n;
    if (n <= 0) return 1;
    const float s = a->spacing, h = s * 1.9f, h2 = h * h, r = s * 0.42f;
    const int Hash = 4096;
    if (a->tmpN < n * 12 || a->itmpN < n * (3 + Near) + Hash + 1) return 0;
    float* q = a->tmp; float* lam = q + n * 4; float* dp = q + n * 5; float* nv = q + n * 8;
    int32_t* key = a->itmp; int32_t* order = key + n; int32_t* start = order + n; int32_t* cnt = start + Hash + 1; int32_t* near_ = cnt + n;
    // 決まった密さ = 間隔 s で並んだ時の重みの和
    float rest = 0, restG = 0;
    for (int k = -2; k <= 2; k++) for (int j = -2; j <= 2; j++) for (int i = -2; i <= 2; i++)
    {
        float d2 = (float)(i * i + j * j + k * k) * s * s;
        if (d2 >= h2) continue;
        float w = 1.0f - sqrtf(d2) / h;
        rest += w * w;
        restG += 4.0f * w * w / h2;
    }
    const float eps = restG / (rest * rest) * 0.3f;
    float dt = a->dt / (float)a->substeps;
    for (int step = 0; step < a->substeps; step++)
    {
        for (int b = 0; b < n; b += 4)
        {
            const int e = b + 4 < n ? b + 4 : n;
            float d[4];
            if (a->cling > 0.0f) sdf_of(a, a->pos, b, n, d);
            for (int i = b; i < e; i++)
            {
                float* p = a->pos + i * 4; float* v = a->vel + i * 4; float* t = q + i * 4;
                v[2] -= Gravity * dt;
                if (a->cling > 0.0f) a->skin[i] += (cling(a, p, v, dt, d[i - b]) - a->skin[i]) * 0.3f;
                float sp = sqrtf(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
                float cap = 0.2f / dt;      // 1 回に面の格子の届く距離より進まない
                if (sp > cap) { sp = cap / sp; v[0] *= sp; v[1] *= sp; v[2] *= sp; }
                t[0] = p[0] + v[0] * dt; t[1] = p[1] + v[1] * dt; t[2] = p[2] + v[2] * dt; t[3] = 0.0f;
            }
            sdf_of(a, q, b, n, d);
            for (int i = b; i < e; i++) collide(a, a->pos + i * 4, q + i * 4, r, d[i - b]);
        }
        // 升の番号は 3 つまとめて出す。x の隣の升は並びも隣なので、横の 3 升は続けて 1 回で見られる。
        // ROW_ID = 同じ y・z の列かを 1 回で比べる印 (並びが重なった別の列を除く)
        memset(start, 0, sizeof(int32_t) * (Hash + 1));
        #define CELL_OF(t, c) store(c, floor_i(load(t) / h) + i4(1024))
        #define KEY_OF(x, y, z) (((x) + (y) * 61 + (z) * 1543) & (Hash - 1))
        #define ROW_ID(y, z) (((y) & 0xffff) | (z) << 16)
        int32_t c0[4];
        for (int i = 0; i < n; i++)
        {
            CELL_OF(q + i * 4, c0);
            key[i] = KEY_OF(c0[0], c0[1], c0[2]);
            start[key[i] + 1]++;
        }
        for (int i = 0; i < Hash; i++) start[i + 1] += start[i];
        for (int i = n - 1; i >= 0; i--) order[--start[key[i] + 1]] = i;
        // 上の詰め方では start[k + 1] が升 k の先頭になる
        for (int i = 0; i < Hash; i++) start[i] = start[i + 1];
        start[Hash] = n;
        // 升の順に並べた写し (dp と nv はこの後で使うので、それまで置き場に借りる)。4 つずつ読むので後ろに 4 つ以上の余りが要る
        float* sx = dp; float* sy = sx + n; float* sz = sy + n;
        for (int m = 0; m < n; m++)
        {
            const float* t = q + order[m] * 4;
            CELL_OF(t, c0);
            sx[m] = t[0]; sy[m] = t[1]; sz[m] = t[2]; key[m] = ROW_ID(c0[1], c0[2]);
        }
        // 隣を 1 回だけ探して覚える (i < j の組は両方へ足す)
        memset(cnt, 0, sizeof(int32_t) * n);
        const F4 far2 = f4(h2), same2 = f4(1e-10f);
        for (int i = 0; i < n; i++)
        {
            const float* t = q + i * 4;
            const F4 tx = f4(t[0]), ty = f4(t[1]), tz = f4(t[2]);
            CELL_OF(t, c0);
            // 自分の升と右の升 → 残りの 4 列は横に 3 升ずつ。並びの終わりをまたぐ列は 2 回に分ける
            const int own = start[KEY_OF(c0[0], c0[1], c0[2]) + 1];
            for (int c = 4; c < 9; c++)
            {
                const int y = c0[1] + c % 3 - 1, z = c0[2] + c / 3 - 1, from = KEY_OF(c0[0] - (c > 4), y, z), to = from + (c > 4 ? 3 : 2);
                const I4 id = i4(ROW_ID(y, z));
                for (int part = 0; part < (to > Hash ? 2 : 1); part++)
                for (int m = part ? 0 : start[from], m1 = part ? start[to - Hash] : start[to > Hash ? Hash : to]; m < m1; m += 4)
                {
                    const F4 dx = tx - load(sx + m), dy = ty - load(sy + m), dz = tz - load(sz + m), d2 = dx * dx + dy * dy + dz * dz;
                    int hit = bits((d2 < far2) & (d2 >= same2) & (load(key + m) == id));
                    if (m1 - m < 4) hit &= (1 << (m1 - m)) - 1;
                    for (int k = m; hit; k++, hit >>= 1)
                    {
                        if (!(hit & 1)) continue;
                        int j = order[k];
                        if (c == 4 && part == 0 && k < own && j <= i) continue;
                        if (cnt[i] < Near) near_[i * Near + cnt[i]++] = j;
                        if (cnt[j] < Near) near_[j * Near + cnt[j]++] = i;
                    }
                }
            }
        }
        // 隣 4 つぶんの差をまとめて出し、足すのは並びの順に 1 つずつ (足す順で結果が変わらないように)
        #define NEAR4 \
            const int32_t* o = near_ + i * Near + m; const int left = cnt[i] - m; \
            const int j0 = o[0], j1 = left > 1 ? o[1] : j0, j2 = left > 2 ? o[2] : j0, j3 = left > 3 ? o[3] : j0; \
            const F4 e0 = t - load(q + j0 * 4), e1 = t - load(q + j1 * 4), e2 = t - load(q + j2 * 4), e3 = t - load(q + j3 * 4); \
            F4 dx = e0, dy = e1, dz = e2, dw = e3; \
            transpose(dx, dy, dz, dw); \
            const F4 d2 = dx * dx + dy * dy + dz * dz, d = vsqrt(d2), w = 1.0f - d / h;
        #define EACH4(X) X(0) if (left > 1) { X(1) } if (left > 2) { X(2) } if (left > 3) { X(3) }
        for (int i = 0; i < n; i++)
        {
            const F4 t = load(q + i * 4);
            F4 sum = f4(0.0f);              // x y z = 向きつきの和・w = 2 乗の和
            float den = 1.0f, gg = 0.0f;
            for (int m = 0; m < cnt[i]; m += 4)
            {
                NEAR4
                const F4 g = 2.0f * w / (h * d);
                float ww[4], g2[4];
                store(ww, w * w); store(g2, g * g * d2);
                #define ADD(L) den += ww[L]; gg += g2[L]; sum += e##L * splat<L>(g);
                EACH4(ADD)
                #undef ADD
            }
            float s3[4];
            store(s3, sum);
            const float gx = s3[0], gy = s3[1], gz = s3[2];
            float c = den / rest - 1.0f;
            a->crowd[i] += (clamp01((den - 1.0f) / (rest - 1.0f) * 1.5f) - a->crowd[i]) * 0.25f;
            lam[i] = c <= 0.0f && a->cohere <= 0.0f ? 0.0f : (c <= 0.0f ? c * a->cohere : c) / ((gg + gx * gx + gy * gy + gz * gz) / (rest * rest) + eps);
        }
        for (int i = 0; i < n; i++)
        {
            const F4 t = load(q + i * 4), v = load(a->vel + i * 4), li = f4(lam[i]);
            F4 push = f4(0.0f), flow = f4(0.0f);
            float ws = 0;
            for (int m = 0; m < cnt[i]; m += 4)
            {
                NEAR4
                const F4 g = (li + f4(lam[j0], lam[j1], lam[j2], lam[j3])) * 2.0f * w / (h * d) / rest;
                float w4[4];
                store(w4, w);
                #define ADD(L) push += e##L * splat<L>(g); flow += (load(a->vel + j##L * 4) - v) * splat<L>(w); ws += w4[L];
                EACH4(ADD)
                #undef ADD
            }
            float p3[4], v3[4];
            store(p3, push); store(v3, flow);
            float px = p3[0], py = p3[1], pz = p3[2];
            float l = sqrtf(px * px + py * py + pz * pz), lim = s * 0.35f;
            if (l > lim) { l = lim / l; px *= l; py *= l; pz *= l; }
            dp[i * 3] = px; dp[i * 3 + 1] = py; dp[i * 3 + 2] = pz;
            float k = ws > 0 ? 0.12f / maxf(ws, 1.0f) : 0.0f;  // まわりの粒と速さを揃える
            nv[i * 4] = v3[0] * k; nv[i * 4 + 1] = v3[1] * k; nv[i * 4 + 2] = v3[2] * k;
        }
        for (int b = 0; b < n; b += 4)
        {
            const int e = b + 4 < n ? b + 4 : n;
            for (int i = b; i < e; i++) { float* t = q + i * 4; t[0] += dp[i * 3]; t[1] += dp[i * 3 + 1]; t[2] += dp[i * 3 + 2]; }
            float d[4];
            sdf_of(a, q, b, n, d);
            for (int i = b; i < e; i++)
            {
                float* p = a->pos + i * 4; float* v = a->vel + i * 4; float* t = q + i * 4;
                collide(a, p, t, r, d[i - b]);
                for (int k = 0; k < 3; k++) { v[k] = (t[k] - p[k]) / dt + nv[i * 4 + k]; p[k] = t[k]; }
            }
        }
        #undef EACH4
        #undef NEAR4
        #undef ROW_ID
        #undef CELL_OF
        #undef KEY_OF
    }
    return 1;
}

static void blur(float* a, float* b, int w, int h)
{
    for (int y = 0; y < h; y++)
    {
        const float* s = a + y * w; float* o = b + y * w;
        for (int x = 0; x < w; x += 4)
        {
            const int n = w - x;
            const F4 c = load_n(s + x, n);
            F4 l = x > 0 ? load_n(s + x - 1, n) : prev(c), r;
            if (n > 4) r = load(s + x + 1);
            else { float e[4]; store(e, c); for (int i = n; i < 4; i++) e[i] = e[n - 1]; r = next1(load(e)); }
            store_n(o + x, (l + c * 2.0f + r) * 0.25f, n);
        }
    }
    for (int y = 0; y < h; y++)
    {
        const float* c = b + y * w; const float* d = y > 0 ? c - w : c; const float* u = y < h - 1 ? c + w : c; float* o = a + y * w;
        for (int x = 0; x < w; x += 4) { const int n = w - x; store_n(o + x, (load_n(d + x, n) + load_n(c + x, n) * 2.0f + load_n(u + x, n)) * 0.25f, n); }
    }
}

MRP_API void mrp_drops_draw(DropsDrawArgs* a)
{
    int w = a->w, h = a->h, m = w * h;
    float* thick = a->tmp; float* top = thick + m; float* foam = top + m; float* sum = foam + m; float* t2 = sum + m;
    memset(a->tmp, 0, sizeof(float) * m * 4);
    memset(a->out, 0, (size_t)m * 4);
    a->drawn = 0;
    int mw = w / 4 + 2, mh = h / 4 + 2;
    float* fog = a->tmp + m * 6;
    if (a->mist > 0.0f) memset(fog, 0, sizeof(float) * mw * mh);
    float fadeSpan = a->fadeTop - a->fadeLow;
    const float volume = a->spacing * a->spacing * a->spacing;
    for (int i = 0; i < a->n; i++)
    {
        const float* p = a->pos + i * 4; const float* v = a->vel + i * 4;
        float cx = (p[0] - a->sx) * a->ppu, cy = (p[1] * Squash + p[2] * Rise - a->sy) * a->ppu, big = a->spacing * a->ppu * 2.0f;
        if (cx < -big || cy < -big || cx > w + big || cy > h + big) continue;
        float z = p[2] / Squash;        // 視線に沿った手前の量 (足元の線から)
        float mob = a->crowd[i], lone = 1.0f - mob;
        float vx = v[0], vy = v[1] * Squash + v[2] * Rise, sp = sqrtf(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]), sv = sqrtf(vx * vx + vy * vy);
        float white = clamp01(clamp01((-v[2] - 1.2f) * 0.35f) * 0.6f + (sp - 2.2f) * 0.16f) * (0.3f + 0.3f * lone);
        float fade = fadeSpan > 0.0f ? clamp01((p[2] - a->fadeLow) / fadeSpan) : 1.0f;
        if (a->mist > 0.0f && fade > 0.0f)
        {
            // 速く落ちる離れた粒ほど細かく砕けて霧になる (粗い升へ広く足す)
            float gx = cx * 0.25f, gy = cy * 0.25f, amt = a->mist * lone * clamp01((sp - 1.8f) * 0.3f) * fade;
            const int Gr = 4;
            int ix = (int)floorf(gx), iy = (int)floorf(gy);
            const int xa = ix - Gr < 0 ? 0 : ix - Gr, xb = ix + Gr >= mw ? mw - 1 : ix + Gr, ya = iy - Gr < 0 ? 0 : iy - Gr, yb = iy + Gr >= mh ? mh - 1 : iy + Gr;
            if (amt > 0.0f) for (int yy = ya; yy <= yb; yy++)
            {
                const F4 ey = f4(yy + 0.5f - gy), ey2 = ey * ey;
                for (int xx = xa; xx <= xb; xx += 4)
                {
                    const int left = mw - xx;
                    const F4 ex = to_f(i4(xx) + i4(0, 1, 2, 3)) + 0.5f - gx, k2 = 1.0f - (ex * ex + ey2) / (float)(Gr * Gr);
                    float* f = fog + yy * mw + xx;
                    store_n(f, load_n(f, left) + only((k2 > 0.0f) & first(xb - xx + 1), amt * k2 * k2), left);
                }
            }
        }
        if (fade <= 0.0f) continue;
        float ux = sv > 1e-3f ? vx / sv : 0.0f, uy = sv > 1e-3f ? vy / sv : 1.0f;
        // 速く落ちる水は細い筋の束。ゆっくりの水は 1 つの丸い滴 (離れているほど小さく、動く向きへ伸びる)
        float rush = a->strands > 1 ? clamp01((sp - 1.0f) * 0.7f) : 0.0f;
        int parts = rush > 0.3f ? a->strands : 1;
        float R = a->spacing * (0.36f + 0.59f * mob) * (1.0f - 0.62f * rush), len = 1.0f + minf(sv * 0.22f, 1.6f) * lone + minf(sv * 0.95f, 7.0f) * rush;
        float pr = maxf(R * a->ppu, 0.9f), pl = pr * len;
        // 円の中の厚みの山の和が粒の体積になる高さ (山 = (1 - 半径の 2 乗)^2 → 面積平均 1/3)
        float peak = minf(volume * p[3] / (float)parts / (3.14159f * R * R * len / 3.0f), a->spacing * 1.2f);
        peak = maxf(peak, 0.011f * rush);
        bool seen = false;
        uint32_t hash = (uint32_t)(v[3] * 16777216.0f) * 2654435761u + 12345u;
        for (int q = 0; q < parts; q++)
        {
        float ox = 0.0f, oy = 0.0f, tone = white, body = peak;
        if (parts > 1)
        {
            hash = hash * 1664525u + 1013904223u; ox = ((float)(hash >> 16) * (1.0f / 65536.0f) - 0.5f) * a->spacing * 2.6f * a->ppu;
            hash = hash * 1664525u + 1013904223u; oy = ((float)(hash >> 16) * (1.0f / 65536.0f) - 0.5f) * a->spacing * 5.0f * a->ppu;
            // 筋ごとに、泡で白い物と透けた青い物が混ざる (粒ごとに決まった値なので、ちらつかない)
            hash = hash * 1664525u + 1013904223u;
            float u = (float)(hash >> 16) * (1.0f / 65536.0f);
            tone = clamp01(white * 0.4f + rush * (u * u * 1.5f - 0.1f));
            body = peak * (0.35f + 1.5f * u * u);
        }
        float qx = cx + ox, qy = cy + oy, tx = fabsf(ux) * pl + pr, ty = fabsf(uy) * pl + pr;
        int x0 = (int)maxf(0, qx - tx), x1 = (int)minf((float)w - 1, qx + tx), y0 = (int)maxf(0, qy - ty), y1 = (int)minf((float)h - 1, qy + ty);
        const F4 weight = f4(0.2f + tone);
        const Slant span(ux, uy, pl, pr);
        for (int y = y0; y <= y1; y++)
        {
            const float ey = y + 0.5f - qy;
            const F4 eyx = f4(ey * uy), eyy = f4(ey * ux), row = f4(z + (ey + oy) / a->ppu * (Rise / Squash));
            int xa = x0, xb = x1;
            span.Row(ey, qx, xa, xb);
            for (int x = xa; x <= xb; x += 4)
            {
                const int left = w - x, k = y * w + x; // 範囲の外の画素には 0 を足す (端数の分岐を避ける)
                const F4 ex = to_f(i4(x) + i4(0, 1, 2, 3)) + 0.5f - qx, along = (ex * ux + eyx) / pl, side = (ex * uy - eyy) / pr, d2 = along * along + side * side;
                I4 in = (d2 < 1.0f) & first(xb - x + 1);
                if (!bits(in)) continue;
                const F4 b = 1.0f - d2, here = row + b * R;
                if (a->depth)
                {
                    const I4 far_ = load_n(a->depth + k, left);
                    in = without(in, without(here < to_f(far_) * (1.0f / 800.0f) - 40.0f - 0.04f, far_ == i4(0)));
                    if (!bits(in)) continue;
                }
                const F4 g = only(in, b * b * fade), t0 = load_n(top + k, left);
                store_n(thick + k, load_n(thick + k, left) + g * body, left);
                store_n(foam + k, load_n(foam + k, left) + g * tone * weight, left);
                store_n(sum + k, load_n(sum + k, left) + g * weight, left);
                store_n(top + k, vmax(only(in, here + 50.0f), t0), left);
                seen = true;
            }
        }
        }
        if (seen) a->drawn++;
    }
    // 水面の高さをならす (濡れていない所は周りへ混ぜない)
    for (int i = 0; i < m; i += 4)
    {
        const I4 wet = load_n(sum + i, m - i) > 0.0f;
        store_n(t2 + i, only(wet, f4(1.0f)), m - i); store_n(top + i, only(wet, load_n(top + i, m - i)), m - i);
    }
    float* b = t2 + m;
    blur(top, b, w, h); blur(t2, b, w, h);
    blur(top, b, w, h); blur(t2, b, w, h);
    if (a->strands <= 1) blur(thick, b, w, h);
    // 画素ごとの水面の高さ (濡れていない画素は使わない)
    for (int i = 0; i < m; i += 4) { const F4 c = load_n(t2 + i, m - i); store_n(b + i, only(c >= 0.02f, load_n(top + i, m - i) / c), m - i); }
    for (int y = 0; y < h; y++) for (int x = 0; x < w; x += 4)
    {
        const int k = y * w + x, n = w - x;
        const F4 t = load_n(thick + k, n);
        const I4 on = without(without(first(n), t < 0.002f), load_n(t2 + k, n) < 0.02f);
        if (!bits(on)) continue;
        // 隣の高さ (隣が濡れていなければ自分)
        const F4 c = load_n(b + k, n);
        float lh[4], rh[4], ch[4];
        store(ch, c);
        for (int i = 0; i < 4; i++)
        {
            lh[i] = x + i > 0 && i < n && t2[k + i - 1] > 0.02f ? b[k + i - 1] : ch[i];
            rh[i] = x + i < w - 1 && t2[k + i + 1] > 0.02f ? b[k + i + 1] : ch[i];
        }
        const F4 dh = y > 0 ? pick(load_n(t2 + k - w, n) > 0.02f, load_n(b + k - w, n), c) : c, uh = y < h - 1 ? pick(load_n(t2 + k + w, n) > 0.02f, load_n(b + k + w, n), c) : c;
        const F4 gx = (load(rh) - load(lh)) * a->ppu * 0.5f, gy = (uh - dh) * a->ppu * 0.5f;
        const F4 inv = 1.0f / vsqrt(gx * gx + gy * gy + 1.0f), nx = (f4(-0.0f) - gx) * inv, ny = (f4(-0.0f) - gy) * inv, nz = inv;
        // 左上からの光と目の中間
        const F4 s = nx * -0.36f + ny * 0.5f + nz * 0.79f;
        F4 spec = only(s > 0.0f, s);
        spec = spec * spec; spec = spec * spec; spec = spec * spec; spec = spec * spec; spec = spec * spec; // 32 乗
        const F4 rim = 1.0f - nz, deep = 1.0f - exp_neg((f4(0.0f) - t) * 4.0f), sm = load_n(sum + k, n);
        const F4 f = sat(only(sm > 0.0f, load_n(foam + k, n) / sm) * 1.1f);
        F4 cr = 0.45f + (0.16f - 0.45f) * deep, cg = 0.72f + (0.42f - 0.72f) * deep, cb = 0.95f + (0.78f - 0.95f) * deep, al = 0.26f + 0.34f * deep;
        const F4 hi = sat(spec * 0.75f + rim * 0.22f), wh = f * 0.75f, mix = sat(hi + wh * (1.0f - hi));
        cr += (0.93f - cr) * mix; cg += (0.97f - cg) * mix; cb += (1.0f - cb) * mix;
        al = sat(al + mix * 0.45f) * sat((t - 0.002f) * 90.0f);
        store_rgba(a->out + k * 4, cr * 255.0f, cg * 255.0f, cb * 255.0f, al * 255.0f, on, n < 4 ? n : 4);
    }
    if (a->mist <= 0.0f) return;
    // 霧を滑らかに引き伸ばして上に重ねる (奥の物の陰は見ない・空気に浮いている)
    for (int y = 0; y < h; y++)
    {
        float fy = (y + 0.5f) * 0.25f - 0.5f; int iy = (int)floorf(fy); fy -= iy;
        int y0 = iy < 0 ? 0 : iy, y1 = iy + 1 >= mh ? mh - 1 : iy + 1;
        for (int x = 0; x < w; x++)
        {
            float fx = (x + 0.5f) * 0.25f - 0.5f; int ix = (int)floorf(fx); fx -= ix;
            int x0 = ix < 0 ? 0 : ix, x1 = ix + 1 >= mw ? mw - 1 : ix + 1;
            float v = (fog[y0 * mw + x0] * (1 - fx) + fog[y0 * mw + x1] * fx) * (1 - fy) + (fog[y1 * mw + x0] * (1 - fx) + fog[y1 * mw + x1] * fx) * fy;
            if (v < 0.004f) continue;
            float f = 0.5f * (1.0f - expf(-v));
            uint8_t* o = a->out + (y * w + x) * 4;
            float al = o[3] * (1.0f / 255.0f), na = f + al * (1.0f - f);
            const float fc[3] = { 214.0f, 230.0f, 244.0f };
            for (int k = 0; k < 3; k++) o[k] = (uint8_t)((fc[k] * f + o[k] * al * (1.0f - f)) / na);
            o[3] = (uint8_t)(na * 255.0f);
        }
    }
}
