#pragma once
#include <stdint.h>

// ゲームの音 (小数・ch 本を交互に) を 16 ビットの 2 本にする。1 本だけなら左右へ同じ物・3 本目からは捨てる。
// peak = 一番大きな値・energy = 左の 2 乗の和 (録れているかの確かめに使う)
static inline void ToPcm16(const float* src, int frames, int ch, int16_t* dst, int& peak, double& energy)
{
    const int right = ch > 1 ? 1 : 0;
    float sum = 0.f;
    int top = 0;
    for (int i = 0; i < frames; i++, src += ch, dst += 2)
    {
        float l = src[0], r = src[right];
        l = l > -1.f ? (l < 1.f ? l : 1.f) : -1.f; // 数でない値は -1 になる
        r = r > -1.f ? (r < 1.f ? r : 1.f) : -1.f;
        sum += l * l;
        int a = (int)(l * 32767.f), b = (int)(r * 32767.f);
        dst[0] = (int16_t)a;
        dst[1] = (int16_t)b;
        if (a < 0) a = -a;
        if (b < 0) b = -b;
        if (a > top) top = a;
        if (b > top) top = b;
    }
    peak = top;
    energy = sum;
}
