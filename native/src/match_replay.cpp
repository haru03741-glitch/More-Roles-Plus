#include "mrp_native.h"
#include <algorithm>
#include <cmath>
#include <cstring>
#include <vector>

// 試合のリプレイの控え。試合中は全員の位置と状態を一定の間隔で足していき、見る時は好きな時刻の姿を、はさむ 2 つの控えから作って返す。
// - 位置は 1/256 刻みの 16 ビット (±128 まで・本編の位置の同期が届く ±50 より広い)。1 人 1 回 5 バイトで、C# 側には配列を作らせない
// - 舞台 = どの船の上の位置か (0 = 試合の船 / 1 = 戦いの間だけ替えた船)。舞台が替わる所と大きく飛んだ所 (ベント・転送・階の移動) はなめらかに動かさない
// - 途中から入った人は、それより前の控えでは「いない」になる
// - 3D の戦いの様子 (耐久・残り時間・操縦席・船と化物の位置) は別の列に持つ

namespace
{
    const uint8_t Gone = 4, Meeting = 1;
    const float Unit = 256.f, JumpSq = 4.f, FightGap = 1.f; // FightGap = 戦いの控えがこれより離れていたら、戦いは続いていない
    const int FightN = 16, FightIds = 5; // 5〜7 = 操縦席の人・化物の人・印 (混ぜずに近い方をそのまま返す)

    struct Snap
    {
        float T;
        uint8_t Stage, Flags, Gates, N;
        uint32_t At; // Xy と F の中の始まり (人の数)
    };

    struct Fight { float T, V[FightN]; };

    struct Track
    {
        std::vector<Snap> S;
        std::vector<int16_t> Xy;
        std::vector<uint8_t> F;
        std::vector<Fight> Fights;
    };

    int16_t Pack(float v)
    {
        float q = std::floor(v * Unit + 0.5f);
        return (int16_t)(q >= 32767.f ? 32767.f : q > -32768.f ? q : -32768.f); // 数でない値は -32768 になる
    }

    // t 以上の最初の控え (無ければ最後)
    template <class V> int Above(const V& v, float t)
    {
        auto it = std::lower_bound(v.begin(), v.end(), t, [](const auto& s, float x) { return s.T < x; });
        return it == v.end() ? (int)v.size() - 1 : (int)(it - v.begin());
    }

    uint8_t FlagOf(const Track& k, const Snap& s, int i) { return i < s.N ? k.F[s.At + i] : Gone; }

    float Turn(float a, float b, float t)
    {
        float d = std::fmod(b - a + 540.f, 360.f);
        if (d < 0.f) d += 360.f;
        return a + (d - 180.f) * t;
    }
}

MRP_API void* mrp_mr_new() { return new Track(); }
MRP_API void mrp_mr_free(void* h) { delete (Track*)h; }

// 控えを 1 つ足す。xy = 人ごとの x, y・f = 人ごとの状態・flags の 1 = 会議中。戻り = 控えの数
MRP_API int32_t mrp_mr_add(void* h, float t, int32_t stage, int32_t flags, int32_t gates, int32_t n, const float* xy, const uint8_t* f)
{
    auto* k = (Track*)h;
    if (!k || n < 0 || n > 255 || (n > 0 && (!xy || !f))) return 0;
    if (!k->S.empty() && !(t >= k->S.back().T)) t = k->S.back().T; // 時刻は戻さない (探す時に並び順を使う)
    k->S.push_back({ t, (uint8_t)stage, (uint8_t)flags, (uint8_t)gates, (uint8_t)n, (uint32_t)k->F.size() });
    for (int i = 0; i < n; i++)
    {
        k->Xy.push_back(Pack(xy[i * 2]));
        k->Xy.push_back(Pack(xy[i * 2 + 1]));
        k->F.push_back(f[i]);
    }
    return (int32_t)k->S.size();
}

MRP_API float mrp_mr_duration(void* h)
{
    auto* k = (Track*)h;
    return k && !k->S.empty() ? k->S.back().T : 0.f;
}

// 時刻 t の姿。xyv = 人ごとの x, y, 速さ x, 速さ y・f = 人ごとの状態・head = 舞台 / 会議などの印 / 閉じた区画 / 控えの番号 (t 以上の最初の物)
MRP_API int32_t mrp_mr_at(void* h, float t, int32_t n, float* xyv, uint8_t* f, int32_t* head)
{
    auto* k = (Track*)h;
    if (!k || k->S.empty() || n < 0 || !xyv || !f || !head) return 0;
    int hi = Above(k->S, t), lo = hi > 0 ? hi - 1 : 0;
    const Snap &a = k->S[lo], &b = k->S[hi];
    float dt = b.T - a.T;
    float u = dt > 0.f ? (t - a.T) / dt : 1.f;
    u = u < 0.f ? 0.f : u > 1.f ? 1.f : u;
    bool first = u < 0.5f;
    const Snap& near = first ? a : b;
    head[0] = near.Stage;
    head[1] = near.Flags;
    head[2] = near.Gates;
    head[3] = hi;
    for (int i = 0; i < n; i++)
    {
        float* o = xyv + i * 4;
        f[i] = FlagOf(*k, near, i);
        if (i >= b.N) { o[0] = o[1] = o[2] = o[3] = 0.f; f[i] = Gone; continue; }
        const int16_t* q = &k->Xy[(b.At + i) * 2];
        float x1 = q[0] / Unit, y1 = q[1] / Unit, x0 = x1, y0 = y1;
        if (i < a.N)
        {
            const int16_t* p = &k->Xy[(a.At + i) * 2];
            x0 = p[0] / Unit;
            y0 = p[1] / Unit;
        }
        float dx = x1 - x0, dy = y1 - y0;
        if (a.Stage != b.Stage || dx * dx + dy * dy > JumpSq)
        {
            o[0] = first ? x0 : x1;
            o[1] = first ? y0 : y1;
            o[2] = o[3] = 0.f;
            continue;
        }
        o[0] = x0 + dx * u;
        o[1] = y0 + dy * u;
        o[2] = dt > 0.f ? dx / dt : 0.f;
        o[3] = dt > 0.f ? dy / dt : 0.f;
    }
    return 1;
}

// 時刻 t 以上の最初の控えの、人ごとの状態
MRP_API void mrp_mr_flags(void* h, float t, int32_t n, uint8_t* f)
{
    auto* k = (Track*)h;
    if (!k || k->S.empty() || !f) return;
    const Snap& s = k->S[Above(k->S, t)];
    for (int i = 0; i < n; i++) f[i] = FlagOf(*k, s, i);
}

// from に始まった会議が終わる時刻 (始まりの 1 秒は印がまだ付いていないことがあるので見ない)。終わらないまま試合が終わったら最後の時刻
MRP_API float mrp_mr_meet_end(void* h, float from)
{
    auto* k = (Track*)h;
    if (!k || k->S.empty()) return 0.f;
    for (size_t i = (size_t)Above(k->S, from); i < k->S.size(); i++)
        if (k->S[i].T > from + 1.f && !(k->S[i].Flags & Meeting)) return k->S[i].T;
    return k->S.back().T;
}

// その舞台で人がいた範囲 (out = 左・下・右・上)。戻り = 控えがあったか
MRP_API int32_t mrp_mr_area(void* h, int32_t stage, float* out)
{
    auto* k = (Track*)h;
    if (!k || !out) return 0;
    int x0 = 32767, y0 = 32767, x1 = -32768, y1 = -32768;
    for (const Snap& s : k->S)
    {
        if (s.Stage != stage) continue;
        for (int i = 0; i < s.N; i++)
        {
            if (k->F[s.At + i] & Gone) continue;
            int x = k->Xy[(s.At + i) * 2], y = k->Xy[(s.At + i) * 2 + 1];
            x0 = std::min(x0, x); y0 = std::min(y0, y); x1 = std::max(x1, x); y1 = std::max(y1, y);
        }
    }
    if (x1 < x0) return 0;
    out[0] = x0 / Unit; out[1] = y0 / Unit; out[2] = x1 / Unit; out[3] = y1 / Unit;
    return 1;
}

// 3D の戦いの様子を足す。v = 船体・船体の上限・化物・化物の上限・残り秒 / 操縦席の人・化物の人・印 / 船の x, y, z・化物の x, y, z・船の向き・化物の向き (度)
MRP_API void mrp_mr_fight_add(void* h, float t, const float* v)
{
    auto* k = (Track*)h;
    if (!k || !v) return;
    Fight f;
    f.T = k->Fights.empty() || t >= k->Fights.back().T ? t : k->Fights.back().T;
    memcpy(f.V, v, sizeof(f.V));
    k->Fights.push_back(f);
}

// 時刻 t の戦いの様子。戦いの最中でなければ 0
MRP_API int32_t mrp_mr_fight_at(void* h, float t, float* out)
{
    auto* k = (Track*)h;
    if (!k || k->Fights.empty() || !out) return 0;
    int hi = Above(k->Fights, t), lo = hi > 0 ? hi - 1 : 0;
    const Fight &a = k->Fights[lo], &b = k->Fights[hi];
    float dt = b.T - a.T;
    if (t < a.T || t > b.T || dt > FightGap) return 0;
    float u = dt > 0.f ? (t - a.T) / dt : 1.f;
    const Fight& near = u < 0.5f ? a : b;
    // どちらかで位置が分からない・操縦する人が替わった間は混ぜない
    bool mix = a.V[FightIds] == b.V[FightIds] && a.V[FightIds + 2] == b.V[FightIds + 2];
    for (int i = 0; i < FightN; i++)
    {
        if (i >= FightIds && (i < FightIds + 3 || !mix)) out[i] = near.V[i];
        else if (i >= FightN - 2) out[i] = Turn(a.V[i], b.V[i], u);
        else out[i] = a.V[i] + (b.V[i] - a.V[i]) * u;
    }
    return 1;
}

// 本編の地図の絵 (RGBA) を、部屋の塗りと縁の色に描き直す。本編の絵は部屋の形 (赤) だけで、色と縁は材質が付ける。
// 縁 = 自分から縦横 k 以内の四角に外 (部屋の外か絵の外) がある画素。横の帯 → 縦の帯の順に、外の数を窓で数えながら進める
MRP_API void mrp_mr_paint(uint8_t* px, int32_t w, int32_t h)
{
    if (!px || w <= 0 || h <= 0) return;
    const int k = std::max(1, std::min(w, h) / 220);
    std::vector<uint8_t> in((size_t)w * h), near((size_t)w * h);
    for (size_t i = 0, n = in.size(); i < n; i++) in[i] = px[i * 4 + 3] > 100 && px[i * 4] > 110;
    for (int y = 0; y < h; y++)
    {
        const uint8_t* r = &in[(size_t)y * w];
        uint8_t* o = &near[(size_t)y * w];
        int out = 0;
        for (int x = 0; x < k && x < w; x++) out += !r[x];
        for (int x = 0; x < w; x++)
        {
            if (x + k < w) out += !r[x + k];
            if (x - k - 1 >= 0) out -= !r[x - k - 1];
            o[x] = x < k || x + k >= w || out > 0;
        }
    }
    std::vector<int32_t> out(w, 0); // 縦の窓の中の「横に外がある」画素の数 (列ごと・行の順に進めてキャッシュを外さない)
    for (int y = 0; y < k && y < h; y++)
        for (int x = 0; x < w; x++) out[x] += near[(size_t)y * w + x];
    for (int y = 0; y < h; y++)
    {
        if (y + k < h) { const uint8_t* a = &near[(size_t)(y + k) * w]; for (int x = 0; x < w; x++) out[x] += a[x]; }
        if (y - k - 1 >= 0) { const uint8_t* a = &near[(size_t)(y - k - 1) * w]; for (int x = 0; x < w; x++) out[x] -= a[x]; }
        bool rim = y < k || y + k >= h;
        const uint8_t* r = &in[(size_t)y * w];
        uint8_t* o = px + (size_t)y * w * 4;
        for (int x = 0; x < w; x++, o += 4)
        {
            if (!r[x]) o[0] = o[1] = o[2] = o[3] = 0;
            else if (rim || out[x] > 0) { o[0] = 150; o[1] = 200; o[2] = 245; o[3] = 255; }
            else { o[0] = 38; o[1] = 72; o[2] = 118; o[3] = 255; }
        }
    }
}
