#include "mrp_native.h"
#include <stdlib.h>
#include <string.h>

#define STBI_ONLY_JPEG
#define STBI_ONLY_PNG
#define STBI_NO_STDIO
#define STBI_NO_LINEAR
#define STBI_NO_HDR
#include "third_party/stb_image.h"

#define STB_DXT_IMPLEMENTATION
#define STB_DXT_STATIC
#include "third_party/stb_dxt.h"

// マップの大きな絵を、展開から GPU の圧縮形式 (BC1 / BC3) までひと続きで作る。作業スレッドから何枚でも同時に呼べる。
// 主スレッドに残るのは出来た中身の転送だけで、展開した画素 (1 画素 4 バイト) はここで捨てる。
// 並びは Unity のテクスチャと同じ (下の行から)。縦か横が 4 の倍数でない絵は扱わない (null)。
// alpha = 透けを持つ絵か (0 = BC1・1 画素 0.5 バイト / 1 = BC3・1 バイト)。返り値は mrp_img_free で放す
MRP_API uint8_t* mrp_img_pack(const uint8_t* data, int32_t len, int32_t* w, int32_t* h, int32_t* alpha, int32_t* size)
{
    int iw, ih, n;
    if (!data || len <= 0 || !stbi_info_from_memory(data, len, &iw, &ih, &n) || iw % 4 != 0 || ih % 4 != 0) return nullptr;
    uint8_t* px = stbi_load_from_memory(data, len, &iw, &ih, &n, 4);
    if (!px) return nullptr;
    const bool clear = n == 2 || n == 4;
    const int unit = clear ? 16 : 8;
    const size_t bytes = (size_t)(iw / 4) * (ih / 4) * unit;
    uint8_t* out = (uint8_t*)malloc(bytes);
    if (!out) { stbi_image_free(px); return nullptr; }
    const size_t row = (size_t)iw * 4;
    uint8_t* d = out;
    uint8_t block[64];
    for (int by = 0; by < ih; by += 4)
        for (int bx = 0; bx < iw; bx += 4, d += unit)
        {
            for (int y = 0; y < 4; y++) memcpy(block + y * 16, px + (size_t)(ih - 1 - by - y) * row + (size_t)bx * 4, 16);
            if (clear)
            {
                // 全部が透けている区画は色を選ぶまでもない (絵の余白は広い)
                int seen = 0;
                for (int i = 3; i < 64; i += 4) seen |= block[i];
                if (!seen) { memset(d, 0, 16); continue; }
            }
            stb_compress_dxt_block(d, block, clear ? 1 : 0, STB_DXT_HIGHQUAL);
        }
    stbi_image_free(px);
    *w = iw; *h = ih; *alpha = clear ? 1 : 0; *size = (int32_t)bytes;
    return out;
}
