#pragma once
#include <stdint.h>
#include <math.h>

// 小数と整数を 4 つずつまとめて計算する口。x64 は SSE2・arm64 は NEON (どちらもその CPU なら必ずある命令だけ)。
// 四則・平方根・比較は、1 つずつ計算した時と 1 ビットも違わない (逆数の近似と縮約は使わない)。
// 比べた結果は、成り立つ所が全部 1 の整数。vmin / vmax は a < b ? a : b / a > b ? a : b と同じ

#if defined(_MSC_VER)
#define SIMD_FN static __forceinline
#else
#define SIMD_FN static inline __attribute__((always_inline))
#endif

#if defined(_M_X64) || defined(__x86_64__)
#include <emmintrin.h>
struct F4 { __m128 v; };
struct I4 { __m128i v; };
SIMD_FN F4 f4(float a) { return { _mm_set1_ps(a) }; }
SIMD_FN F4 f4(float a, float b, float c, float d) { return { _mm_setr_ps(a, b, c, d) }; }
SIMD_FN I4 i4(int32_t a) { return { _mm_set1_epi32(a) }; }
SIMD_FN I4 i4(int32_t a, int32_t b, int32_t c, int32_t d) { return { _mm_setr_epi32(a, b, c, d) }; }
SIMD_FN F4 load(const float* p) { return { _mm_loadu_ps(p) }; }
SIMD_FN I4 load(const int32_t* p) { return { _mm_loadu_si128((const __m128i*)p) }; }
SIMD_FN void store(float* p, F4 a) { _mm_storeu_ps(p, a.v); }
SIMD_FN void store(int32_t* p, I4 a) { _mm_storeu_si128((__m128i*)p, a.v); }
SIMD_FN F4 operator+(F4 a, F4 b) { return { _mm_add_ps(a.v, b.v) }; }
SIMD_FN F4 operator-(F4 a, F4 b) { return { _mm_sub_ps(a.v, b.v) }; }
SIMD_FN F4 operator*(F4 a, F4 b) { return { _mm_mul_ps(a.v, b.v) }; }
SIMD_FN F4 operator/(F4 a, F4 b) { return { _mm_div_ps(a.v, b.v) }; }
SIMD_FN I4 operator<(F4 a, F4 b) { return { _mm_castps_si128(_mm_cmplt_ps(a.v, b.v)) }; }
SIMD_FN I4 operator<=(F4 a, F4 b) { return { _mm_castps_si128(_mm_cmple_ps(a.v, b.v)) }; }
SIMD_FN I4 operator+(I4 a, I4 b) { return { _mm_add_epi32(a.v, b.v) }; }
SIMD_FN I4 operator-(I4 a, I4 b) { return { _mm_sub_epi32(a.v, b.v) }; }
SIMD_FN I4 operator&(I4 a, I4 b) { return { _mm_and_si128(a.v, b.v) }; }
SIMD_FN I4 operator|(I4 a, I4 b) { return { _mm_or_si128(a.v, b.v) }; }
SIMD_FN I4 operator==(I4 a, I4 b) { return { _mm_cmpeq_epi32(a.v, b.v) }; }
SIMD_FN I4 more(I4 a, I4 b) { return { _mm_cmpgt_epi32(a.v, b.v) }; } // a > b
SIMD_FN I4 without(I4 a, I4 b) { return { _mm_andnot_si128(b.v, a.v) }; } // a のうち b でない所
SIMD_FN F4 only(I4 m, F4 a) { return { _mm_and_ps(_mm_castsi128_ps(m.v), a.v) }; } // m の所だけ残し、ほかは 0
SIMD_FN F4 pick(I4 m, F4 a, F4 b) { __m128 k = _mm_castsi128_ps(m.v); return { _mm_or_ps(_mm_and_ps(k, a.v), _mm_andnot_ps(k, b.v)) }; }
SIMD_FN F4 vmin(F4 a, F4 b) { return { _mm_min_ps(a.v, b.v) }; }
SIMD_FN F4 vmax(F4 a, F4 b) { return { _mm_max_ps(a.v, b.v) }; }
SIMD_FN F4 vsqrt(F4 a) { return { _mm_sqrt_ps(a.v) }; }
SIMD_FN F4 vabs(F4 a) { return { _mm_and_ps(a.v, _mm_castsi128_ps(_mm_set1_epi32(0x7fffffff))) }; }
SIMD_FN F4 to_f(I4 a) { return { _mm_cvtepi32_ps(a.v) }; }
SIMD_FN F4 bits_f(I4 a) { return { _mm_castsi128_ps(a.v) }; } // ビットの並びをそのまま小数と読む
SIMD_FN I4 to_i(F4 a) { return { _mm_cvttps_epi32(a.v) }; } // 0 の側へ切り捨て
template <int N> SIMD_FN I4 shl(I4 a) { return { _mm_slli_epi32(a.v, N) }; }
template <int N> SIMD_FN I4 shr(I4 a) { return { _mm_srli_epi32(a.v, N) }; }
SIMD_FN int bits(I4 m) { return _mm_movemask_ps(_mm_castsi128_ps(m.v)); } // 成り立つ所を下位 4 ビットへ
template <int N> SIMD_FN F4 splat(F4 a) { return { _mm_shuffle_ps(a.v, a.v, _MM_SHUFFLE(N, N, N, N)) }; }
SIMD_FN void transpose(F4& a, F4& b, F4& c, F4& d) { _MM_TRANSPOSE4_PS(a.v, b.v, c.v, d.v); }
SIMD_FN F4 prev(F4 a) { return { _mm_shuffle_ps(a.v, a.v, _MM_SHUFFLE(2, 1, 0, 0)) }; }  // 1 つ左 (左端は自分)
SIMD_FN F4 next1(F4 a) { return { _mm_shuffle_ps(a.v, a.v, _MM_SHUFFLE(3, 3, 2, 1)) }; } // 1 つ右 (右端は自分)
SIMD_FN I4 load_s16(const int16_t* p) { __m128i a = _mm_loadl_epi64((const __m128i*)p); return { _mm_srai_epi32(_mm_unpacklo_epi16(a, a), 16) }; }
SIMD_FN I4 load_u16(const uint16_t* p) { return { _mm_unpacklo_epi16(_mm_loadl_epi64((const __m128i*)p), _mm_setzero_si128()) }; }
SIMD_FN I4 load_u8(const uint8_t* p) { int32_t t = (int32_t)(p[0] | p[1] << 8 | p[2] << 16 | (uint32_t)p[3] << 24); __m128i z = _mm_setzero_si128(); return { _mm_unpacklo_epi16(_mm_unpacklo_epi8(_mm_cvtsi32_si128(t), z), z) }; }
// 続いた 2 つの値を 4 か所から取る: a = p[k]・b = p[k + 1]
SIMD_FN void pairs(const float* p0, const float* p1, const float* p2, const float* p3, F4& a, F4& b)
{
    __m128 l = _mm_loadh_pi(_mm_loadl_pi(_mm_setzero_ps(), (const __m64*)p0), (const __m64*)p1), h = _mm_loadh_pi(_mm_loadl_pi(_mm_setzero_ps(), (const __m64*)p2), (const __m64*)p3);
    a.v = _mm_shuffle_ps(l, h, _MM_SHUFFLE(2, 0, 2, 0)); b.v = _mm_shuffle_ps(l, h, _MM_SHUFFLE(3, 1, 3, 1));
}
SIMD_FN F4 load_n(const float* p, int n)
{
    if (n >= 4) return load(p);
    if (n == 1) return { _mm_load_ss(p) };
    __m128 a = _mm_loadl_pi(_mm_setzero_ps(), (const __m64*)p);
    return { n == 2 ? a : _mm_movelh_ps(a, _mm_load_ss(p + 2)) };
}
SIMD_FN void store_n(float* p, F4 a, int n)
{
    if (n >= 4) { store(p, a); return; }
    if (n == 1) { _mm_store_ss(p, a.v); return; }
    _mm_storel_pi((__m64*)p, a.v);
    if (n == 3) _mm_store_ss(p + 2, _mm_movehl_ps(a.v, a.v));
}
#else
#include <arm_neon.h>
struct F4 { float32x4_t v; };
struct I4 { int32x4_t v; };
SIMD_FN F4 f4(float a) { return { vdupq_n_f32(a) }; }
SIMD_FN F4 f4(float a, float b, float c, float d) { float32x4_t r = { a, b, c, d }; return { r }; }
SIMD_FN I4 i4(int32_t a) { return { vdupq_n_s32(a) }; }
SIMD_FN I4 i4(int32_t a, int32_t b, int32_t c, int32_t d) { int32x4_t r = { a, b, c, d }; return { r }; }
SIMD_FN F4 load(const float* p) { return { vld1q_f32(p) }; }
SIMD_FN I4 load(const int32_t* p) { return { vld1q_s32(p) }; }
SIMD_FN void store(float* p, F4 a) { vst1q_f32(p, a.v); }
SIMD_FN void store(int32_t* p, I4 a) { vst1q_s32(p, a.v); }
SIMD_FN F4 operator+(F4 a, F4 b) { return { vaddq_f32(a.v, b.v) }; }
SIMD_FN F4 operator-(F4 a, F4 b) { return { vsubq_f32(a.v, b.v) }; }
SIMD_FN F4 operator*(F4 a, F4 b) { return { vmulq_f32(a.v, b.v) }; }
SIMD_FN F4 operator/(F4 a, F4 b) { return { vdivq_f32(a.v, b.v) }; }
SIMD_FN I4 operator<(F4 a, F4 b) { return { vreinterpretq_s32_u32(vcltq_f32(a.v, b.v)) }; }
SIMD_FN I4 operator<=(F4 a, F4 b) { return { vreinterpretq_s32_u32(vcleq_f32(a.v, b.v)) }; }
SIMD_FN I4 operator+(I4 a, I4 b) { return { vaddq_s32(a.v, b.v) }; }
SIMD_FN I4 operator-(I4 a, I4 b) { return { vsubq_s32(a.v, b.v) }; }
SIMD_FN I4 operator&(I4 a, I4 b) { return { vandq_s32(a.v, b.v) }; }
SIMD_FN I4 operator|(I4 a, I4 b) { return { vorrq_s32(a.v, b.v) }; }
SIMD_FN I4 operator==(I4 a, I4 b) { return { vreinterpretq_s32_u32(vceqq_s32(a.v, b.v)) }; }
SIMD_FN I4 more(I4 a, I4 b) { return { vreinterpretq_s32_u32(vcgtq_s32(a.v, b.v)) }; }
SIMD_FN I4 without(I4 a, I4 b) { return { vbicq_s32(a.v, b.v) }; }
SIMD_FN F4 only(I4 m, F4 a) { return { vreinterpretq_f32_s32(vandq_s32(m.v, vreinterpretq_s32_f32(a.v))) }; }
SIMD_FN F4 pick(I4 m, F4 a, F4 b) { return { vbslq_f32(vreinterpretq_u32_s32(m.v), a.v, b.v) }; }
SIMD_FN F4 vmin(F4 a, F4 b) { return { vbslq_f32(vcltq_f32(a.v, b.v), a.v, b.v) }; }
SIMD_FN F4 vmax(F4 a, F4 b) { return { vbslq_f32(vcgtq_f32(a.v, b.v), a.v, b.v) }; }
SIMD_FN F4 vsqrt(F4 a) { return { vsqrtq_f32(a.v) }; }
SIMD_FN F4 vabs(F4 a) { return { vabsq_f32(a.v) }; }
SIMD_FN F4 to_f(I4 a) { return { vcvtq_f32_s32(a.v) }; }
SIMD_FN F4 bits_f(I4 a) { return { vreinterpretq_f32_s32(a.v) }; }
SIMD_FN I4 to_i(F4 a) { return { vcvtq_s32_f32(a.v) }; }
template <int N> SIMD_FN I4 shl(I4 a) { return { vshlq_n_s32(a.v, N) }; }
template <int N> SIMD_FN I4 shr(I4 a) { return { vreinterpretq_s32_u32(vshrq_n_u32(vreinterpretq_u32_s32(a.v), N)) }; }
SIMD_FN int bits(I4 m) { const int32x4_t w = { 1, 2, 4, 8 }; return vaddvq_s32(vandq_s32(m.v, w)); }
template <int N> SIMD_FN F4 splat(F4 a) { return { vdupq_laneq_f32(a.v, N) }; }
SIMD_FN void transpose(F4& a, F4& b, F4& c, F4& d)
{
    float32x4x2_t p = vzipq_f32(a.v, c.v), q = vzipq_f32(b.v, d.v), l = vzipq_f32(p.val[0], q.val[0]), h = vzipq_f32(p.val[1], q.val[1]);
    a.v = l.val[0]; b.v = l.val[1]; c.v = h.val[0]; d.v = h.val[1];
}
SIMD_FN F4 prev(F4 a) { return { vextq_f32(vdupq_laneq_f32(a.v, 0), a.v, 3) }; }
SIMD_FN F4 next1(F4 a) { return { vextq_f32(a.v, vdupq_laneq_f32(a.v, 3), 1) }; }
SIMD_FN I4 load_s16(const int16_t* p) { return { vmovl_s16(vld1_s16(p)) }; }
SIMD_FN I4 load_u16(const uint16_t* p) { return { vreinterpretq_s32_u32(vmovl_u16(vld1_u16(p))) }; }
SIMD_FN I4 load_u8(const uint8_t* p) { uint32_t t; __builtin_memcpy(&t, p, 4); return { vreinterpretq_s32_u32(vmovl_u16(vget_low_u16(vmovl_u8(vreinterpret_u8_u32(vdup_n_u32(t)))))) }; }
SIMD_FN void pairs(const float* p0, const float* p1, const float* p2, const float* p3, F4& a, F4& b)
{
    float32x4_t l = vcombine_f32(vld1_f32(p0), vld1_f32(p1)), h = vcombine_f32(vld1_f32(p2), vld1_f32(p3));
    a.v = vuzp1q_f32(l, h); b.v = vuzp2q_f32(l, h);
}
SIMD_FN F4 load_n(const float* p, int n)
{
    if (n >= 4) return load(p);
    float32x4_t z = vdupq_n_f32(0.0f);
    if (n == 1) return { vld1q_lane_f32(p, z, 0) };
    float32x4_t a = vcombine_f32(vld1_f32(p), vdup_n_f32(0.0f));
    return { n == 2 ? a : vld1q_lane_f32(p + 2, a, 2) };
}
SIMD_FN void store_n(float* p, F4 a, int n)
{
    if (n >= 4) { store(p, a); return; }
    if (n == 1) { vst1q_lane_f32(p, a.v, 0); return; }
    vst1_f32(p, vget_low_f32(a.v));
    if (n == 3) vst1q_lane_f32(p + 2, a.v, 2);
}
#endif

SIMD_FN F4 operator+(F4 a, float b) { return a + f4(b); }
SIMD_FN F4 operator-(F4 a, float b) { return a - f4(b); }
SIMD_FN F4 operator*(F4 a, float b) { return a * f4(b); }
SIMD_FN F4 operator/(F4 a, float b) { return a / f4(b); }
SIMD_FN F4 operator+(float a, F4 b) { return f4(a) + b; }
SIMD_FN F4 operator-(float a, F4 b) { return f4(a) - b; }
SIMD_FN F4 operator*(float a, F4 b) { return f4(a) * b; }
SIMD_FN F4 operator/(float a, F4 b) { return f4(a) / b; }
SIMD_FN I4 operator<(F4 a, float b) { return a < f4(b); }
SIMD_FN I4 operator<=(F4 a, float b) { return a <= f4(b); }
SIMD_FN I4 operator>(F4 a, F4 b) { return b < a; }
SIMD_FN I4 operator>=(F4 a, F4 b) { return b <= a; }
SIMD_FN I4 operator>(F4 a, float b) { return f4(b) < a; }
SIMD_FN I4 operator>=(F4 a, float b) { return f4(b) <= a; }
SIMD_FN F4& operator+=(F4& a, F4 b) { a = a + b; return a; }
SIMD_FN F4 vmin(F4 a, float b) { return vmin(a, f4(b)); }
SIMD_FN F4 vmax(F4 a, float b) { return vmax(a, f4(b)); }
SIMD_FN F4 sat(F4 a) { return vmin(f4(1.0f), vmax(f4(0.0f), a)); } // 0〜1 に収める
SIMD_FN I4 floor_i(F4 a) { I4 t = to_i(a); return t + (a < to_f(t)); }
SIMD_FN I4 first(int n) { return more(i4(n), i4(0, 1, 2, 3)); } // 前から n 個
SIMD_FN I4 load_n(const int16_t* p, int n) { if (n >= 4) return load_s16(p); return i4(n > 0 ? p[0] : 0, n > 1 ? p[1] : 0, n > 2 ? p[2] : 0, 0); }
SIMD_FN I4 load_n(const uint16_t* p, int n) { if (n >= 4) return load_u16(p); return i4(n > 0 ? p[0] : 0, n > 1 ? p[1] : 0, n > 2 ? p[2] : 0, 0); }
SIMD_FN I4 load_n(const uint8_t* p, int n) { if (n >= 4) return load_u8(p); return i4(n > 0 ? p[0] : 0, n > 1 ? p[1] : 0, n > 2 ? p[2] : 0, 0); }
// 0〜255 の 4 色を n 画素ぶん書く (小数は切り捨て)
SIMD_FN void store_rgba(uint8_t* o, F4 r, F4 g, F4 b, F4 a, I4 keep, int n)
{
    I4 c = (to_i(r) | shl<8>(to_i(g)) | shl<16>(to_i(b)) | shl<24>(to_i(a))) & keep;
    int32_t t[4];
    store(t, c);
    for (int i = 0; i < n; i++) { uint8_t* q = o + i * 4; q[0] = (uint8_t)t[i]; q[1] = (uint8_t)(t[i] >> 8); q[2] = (uint8_t)(t[i] >> 16); q[3] = (uint8_t)(t[i] >> 24); }
}
// 向き (ux, uy) へ伸びた楕円 (長さ pl・幅 pr の半径) が、中心から縦に ey 離れた行で占める横の範囲。
// 描く画素を選ぶためだけに使うので、丸めの分だけ広めに返す
struct Slant
{
    float lean, tall, wide;
    Slant(float ux, float uy, float pl, float pr)
    {
        const float il = 1.0f / (pl * pl), ir = 1.0f / (pr * pr), A = ux * ux * il + uy * uy * ir, B = ux * uy * (il - ir), C = uy * uy * il + ux * ux * ir;
        lean = -B / A; tall = C - B * B / A; wide = 1.0f / A;
    }
    // 中心の x が cx の時の、行の左右の端の画素 (x0〜x1 をさらに狭める)。かからない行は x0 > x1
    void Row(float ey, float cx, int& x0, int& x1) const
    {
        const float q = 1.002f - tall * ey * ey;
        if (q <= 0.0f) { x1 = x0 - 1; return; }
        const float half = sqrtf(q * wide) + 0.02f, mid = cx - 0.5f + lean * ey;
        const int a = (int)(mid - half), b = (int)(mid + half) + 1;
        if (a > x0) x0 = a;
        if (b < x1) x1 = b;
    }
};

// 0 以下の値の指数関数 (誤差は 1 千万分の 2 ほど・PC とスマホで同じ値)。-80 より下は -80 とみなす
SIMD_FN F4 exp_neg(F4 a)
{
    a = vmax(a, -80.0f);
    const I4 n = floor_i(a * 1.44269504f + 0.5f);
    const F4 k = to_f(n), r = a - k * 0.693359375f + k * 2.12194440e-4f;
    F4 p = r * 1.9875691500e-4f + 1.3981999507e-3f;
    p = p * r + 8.3334519073e-3f; p = p * r + 4.1665795894e-2f; p = p * r + 1.6666665459e-1f; p = p * r + 5.0000001201e-1f;
    return (p * r * r + r + 1.0f) * bits_f(shl<23>(n + i4(127)));
}
