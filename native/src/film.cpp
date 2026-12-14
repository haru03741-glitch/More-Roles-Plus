#include "mrp_native.h"

// 全画面の映像 (mp4 = H.264 + AAC) を 1 コマずつ画素に開く。作業スレッドから呼ぶ (Unity には触らない)。
// PC は Windows の Media Foundation の Source Reader、Android は端末の MediaExtractor + MediaCodec を使う
// (本編の Android 版は VideoPlayer が削られているので、両方とも OS の部品で開く)。
// 開く・進める・閉じるは同じスレッドで呼ぶ。出力は Unity の LoadRawTextureData にそのまま渡せる RGBA32 (下の行から)

#include <stdint.h>
#include <string.h>
#include <string>
#include <vector>

struct FilmInfo
{
    int32_t w, h;          // 絵の大きさ
    int32_t fps1000;       // 1 秒あたりのコマ数 × 1000 (分からなければ 0)
    int32_t ms;            // 長さ (ミリ秒・分からなければ 0)
};

#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <propvarutil.h>

namespace
{
    struct Film
    {
        IMFSourceReader* Reader = nullptr;
        int W = 0, H = 0, Stride = 0, Rows = 0; // Rows = 置き場の行の数 (16 の倍数に埋めてあることがある)
        bool Com = false, Mf = false;
    };

    template <class T> void Drop(T*& p) { if (p) { p->Release(); p = nullptr; } }

    std::wstring Wide(const char* s)
    {
        int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, nullptr, 0);
        std::wstring w((size_t)(n > 0 ? n - 1 : 0), L'\0');
        if (n > 1) MultiByteToWideChar(CP_UTF8, 0, s, -1, &w[0], n);
        return w;
    }

    void Close(Film* f)
    {
        Drop(f->Reader);
        if (f->Mf) MFShutdown();
        if (f->Com) CoUninitialize();
        delete f;
    }

    Film* OpenReader(const char* path, bool video)
    {
        Film* f = new Film();
        HRESULT co = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        f->Com = SUCCEEDED(co);
        if (FAILED(MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET))) { Close(f); return nullptr; }
        f->Mf = true;
        IMFAttributes* at = nullptr;
        MFCreateAttributes(&at, 2);
        if (at && video) at->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
        HRESULT hr = MFCreateSourceReaderFromURL(Wide(path).c_str(), at, &f->Reader);
        Drop(at);
        if (FAILED(hr) || !f->Reader) { Close(f); return nullptr; }
        DWORD want = video ? (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM : (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM;
        f->Reader->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE);
        if (FAILED(f->Reader->SetStreamSelection(want, TRUE))) { Close(f); return nullptr; }
        return f;
    }

    // 今の絵の大きさと行の歩幅。開いた後に、右と下を 16 の倍数まで埋めた大きさへ変わることがある (見せるのは左上の元の大きさ)
    bool ReadLayout(Film* f)
    {
        IMFMediaType* t = nullptr;
        if (FAILED(f->Reader->GetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, &t)) || !t) return false;
        UINT32 w = 0, h = 0, st = 0;
        MFGetAttributeSize(t, MF_MT_FRAME_SIZE, &w, &h);
        f->Stride = SUCCEEDED(t->GetUINT32(MF_MT_DEFAULT_STRIDE, &st)) ? (int)(INT32)st : (int)w * 4;
        Drop(t);
        if (w == 0 || h == 0 || w > 4096 || h > 4096) return false;
        if (f->W != 0 && ((int)w < f->W || (int)h < f->H)) return false;
        if (f->W == 0) { f->W = (int)w; f->H = (int)h; }
        f->Rows = (int)h;
        return true;
    }
}

MRP_API void* mrp_film_open(const char* path, FilmInfo* info)
{
    memset(info, 0, sizeof(*info));
    Film* f = OpenReader(path, true);
    if (!f) return nullptr;
    IMFMediaType* t = nullptr;
    MFCreateMediaType(&t);
    if (!t) { Close(f); return nullptr; }
    t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    t->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
    HRESULT hr = f->Reader->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, t);
    Drop(t);
    if (FAILED(hr) || !ReadLayout(f)) { Close(f); return nullptr; }
    UINT32 n = 0, d = 0;
    if (SUCCEEDED(f->Reader->GetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, &t)) && t) MFGetAttributeRatio(t, MF_MT_FRAME_RATE, &n, &d);
    Drop(t);
    info->w = f->W;
    info->h = f->H;
    info->fps1000 = d ? (int32_t)((uint64_t)n * 1000 / d) : 0;
    PROPVARIANT v;
    PropVariantInit(&v);
    if (SUCCEEDED(f->Reader->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &v)) && v.vt == VT_UI8)
        info->ms = (int32_t)(v.uhVal.QuadPart / 10000);
    PropVariantClear(&v);
    return f;
}

// 次の 1 コマ。戻り = 1 組めた・0 終わり・-1 失敗。sec = そのコマの時刻
MRP_API int32_t mrp_film_next(void* h, uint8_t* out, int32_t cap, double* sec)
{
    Film* f = (Film*)h;
    if (!f || cap < f->W * f->H * 4) return -1;
    for (int tries = 0; tries < 64; tries++)
    {
        DWORD flags = 0;
        LONGLONG ts = 0;
        IMFSample* s = nullptr;
        if (FAILED(f->Reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, nullptr, &flags, &ts, &s))) return -1;
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) { Drop(s); return 0; }
        if (flags & MF_SOURCE_READERF_ERROR) { Drop(s); return -1; }
        // 1 コマ目を開いた所で行の並びが決まり直すことがある
        if ((flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) && !ReadLayout(f)) { Drop(s); return -1; }
        if (!s) continue;
        IMFMediaBuffer* b = nullptr;
        BYTE* p = nullptr;
        DWORD len = 0;
        bool ok = SUCCEEDED(s->ConvertToContiguousBuffer(&b)) && b && SUCCEEDED(b->Lock(&p, nullptr, &len));
        if (ok)
        {
            int pitch = f->Stride < 0 ? -f->Stride : f->Stride;
            if (pitch < f->W * 4 || (int64_t)len < (int64_t)pitch * f->Rows) ok = false;
            else
                for (int y = 0; y < f->H; y++)
                {
                    // 歩幅が負 = 下の行から入っている
                    int row = f->H - 1 - y;
                    const uint8_t* src = p + (size_t)(f->Stride < 0 ? f->Rows - 1 - row : row) * pitch;
                    uint8_t* dst = out + (size_t)y * f->W * 4;
                    for (int x = 0; x < f->W; x++)
                    {
                        dst[x * 4] = src[x * 4 + 2];
                        dst[x * 4 + 1] = src[x * 4 + 1];
                        dst[x * 4 + 2] = src[x * 4];
                        dst[x * 4 + 3] = 255;
                    }
                }
            b->Unlock();
        }
        Drop(b);
        Drop(s);
        if (!ok) return -1;
        *sec = ts / 1e7;
        return 1;
    }
    return -1;
}

MRP_API void mrp_film_close(void* h)
{
    if (h) Close((Film*)h);
}

// 音を頭から全部 16bit で開く。戻り = 書いた数 (チャンネルを合わせた数)・-1 失敗
MRP_API int32_t mrp_film_audio(const char* path, int16_t* out, int32_t cap, int32_t* rate, int32_t* channels)
{
    *rate = *channels = 0;
    Film* f = OpenReader(path, false);
    if (!f) return -1;
    IMFMediaType* t = nullptr;
    MFCreateMediaType(&t);
    if (!t) { Close(f); return -1; }
    t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
    t->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
    t->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
    HRESULT hr = f->Reader->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, nullptr, t);
    Drop(t);
    if (FAILED(hr) || FAILED(f->Reader->GetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, &t)) || !t) { Close(f); return -1; }
    UINT32 r = 0, c = 0;
    t->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &r);
    t->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &c);
    Drop(t);
    *rate = (int32_t)r;
    *channels = (int32_t)c;
    int32_t n = 0;
    for (int empty = 0; n < cap && empty < 1000;)
    {
        DWORD flags = 0;
        IMFSample* s = nullptr;
        if (FAILED(f->Reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, nullptr, &flags, nullptr, &s))) { n = n > 0 ? n : -1; break; }
        if (flags & (MF_SOURCE_READERF_ENDOFSTREAM | MF_SOURCE_READERF_ERROR)) { Drop(s); break; }
        if (!s) { empty++; continue; }
        IMFMediaBuffer* b = nullptr;
        BYTE* p = nullptr;
        DWORD len = 0;
        if (SUCCEEDED(s->ConvertToContiguousBuffer(&b)) && b && SUCCEEDED(b->Lock(&p, nullptr, &len)))
        {
            int32_t k = (int32_t)(len / 2);
            if (k > cap - n) k = cap - n;
            memcpy(out + n, p, (size_t)k * 2);
            n += k;
            b->Unlock();
        }
        Drop(b);
        Drop(s);
    }
    Close(f);
    return n;
}

#elif defined(__ANDROID__)
#include <dlfcn.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <sys/types.h>
#include <unistd.h>

namespace
{
    struct AMediaCodec;
    struct AMediaFormat;
    struct AMediaExtractor;
    struct BufferInfo { int32_t offset, size; int64_t us; uint32_t flags; };
    const uint32_t EndOfStream = 4;
    const ssize_t TryAgain = -1, FormatChanged = -2, BuffersChanged = -3;

    struct Nd
    {
        AMediaExtractor* (*ExNew)();
        int (*ExDelete)(AMediaExtractor*);
        int (*ExSourceFd)(AMediaExtractor*, int, off64_t, off64_t);
        size_t (*ExTracks)(AMediaExtractor*);
        AMediaFormat* (*ExFormat)(AMediaExtractor*, size_t);
        int (*ExSelect)(AMediaExtractor*, size_t);
        ssize_t (*ExRead)(AMediaExtractor*, uint8_t*, size_t);
        int64_t (*ExTime)(AMediaExtractor*);
        bool (*ExAdvance)(AMediaExtractor*);
        int (*FmDelete)(AMediaFormat*);
        bool (*FmInt32)(AMediaFormat*, const char*, int32_t*);
        bool (*FmInt64)(AMediaFormat*, const char*, int64_t*);
        bool (*FmString)(AMediaFormat*, const char*, const char**);
        void (*FmSetInt32)(AMediaFormat*, const char*, int32_t);
        AMediaCodec* (*CoDecoder)(const char*);
        int (*CoConfigure)(AMediaCodec*, const AMediaFormat*, void*, void*, uint32_t);
        int (*CoStart)(AMediaCodec*);
        int (*CoStop)(AMediaCodec*);
        int (*CoDelete)(AMediaCodec*);
        ssize_t (*CoDequeueIn)(AMediaCodec*, int64_t);
        uint8_t* (*CoIn)(AMediaCodec*, size_t, size_t*);
        int (*CoQueueIn)(AMediaCodec*, size_t, off_t, size_t, uint64_t, uint32_t);
        ssize_t (*CoDequeueOut)(AMediaCodec*, BufferInfo*, int64_t);
        uint8_t* (*CoOut)(AMediaCodec*, size_t, size_t*);
        int (*CoRelease)(AMediaCodec*, size_t, bool);
        AMediaFormat* (*CoOutFormat)(AMediaCodec*);
    } nd;
    bool g_tried, g_ok;

    bool LoadNd()
    {
        if (g_tried) return g_ok;
        g_tried = true;
        void* lib = dlopen("libmediandk.so", RTLD_NOW);
        if (!lib) return false;
        bool ok = true;
#define S(field, name) ok = ok && (*(void**)&nd.field = dlsym(lib, name)) != nullptr
        S(ExNew, "AMediaExtractor_new"); S(ExDelete, "AMediaExtractor_delete"); S(ExSourceFd, "AMediaExtractor_setDataSourceFd");
        S(ExTracks, "AMediaExtractor_getTrackCount"); S(ExFormat, "AMediaExtractor_getTrackFormat"); S(ExSelect, "AMediaExtractor_selectTrack");
        S(ExRead, "AMediaExtractor_readSampleData"); S(ExTime, "AMediaExtractor_getSampleTime"); S(ExAdvance, "AMediaExtractor_advance");
        S(FmDelete, "AMediaFormat_delete"); S(FmInt32, "AMediaFormat_getInt32"); S(FmInt64, "AMediaFormat_getInt64"); S(FmString, "AMediaFormat_getString");
        S(FmSetInt32, "AMediaFormat_setInt32");
        S(CoDecoder, "AMediaCodec_createDecoderByType"); S(CoConfigure, "AMediaCodec_configure"); S(CoStart, "AMediaCodec_start");
        S(CoStop, "AMediaCodec_stop"); S(CoDelete, "AMediaCodec_delete"); S(CoDequeueIn, "AMediaCodec_dequeueInputBuffer");
        S(CoIn, "AMediaCodec_getInputBuffer"); S(CoQueueIn, "AMediaCodec_queueInputBuffer"); S(CoDequeueOut, "AMediaCodec_dequeueOutputBuffer");
        S(CoOut, "AMediaCodec_getOutputBuffer"); S(CoRelease, "AMediaCodec_releaseOutputBuffer"); S(CoOutFormat, "AMediaCodec_getOutputFormat");
#undef S
        g_ok = ok;
        return ok;
    }

    struct Film
    {
        int Fd = -1;
        AMediaExtractor* Ex = nullptr;
        AMediaCodec* Co = nullptr;
        bool Started = false, InputDone = false, Eos = false;
        int W = 0, H = 0, Stride = 0, Slice = 0, Color = 0, CropX = 0, CropY = 0;
    };

    void Close(Film* f)
    {
        if (f->Co) { if (f->Started) nd.CoStop(f->Co); nd.CoDelete(f->Co); }
        if (f->Ex) nd.ExDelete(f->Ex);
        if (f->Fd >= 0) close(f->Fd);
        delete f;
    }

    void ReadLayout(Film* f, AMediaFormat* m)
    {
        int32_t v;
        if (nd.FmInt32(m, "stride", &v) && v > 0) f->Stride = v;
        if (nd.FmInt32(m, "slice-height", &v) && v > 0) f->Slice = v;
        if (nd.FmInt32(m, "color-format", &v)) f->Color = v;
        if (nd.FmInt32(m, "crop-left", &v) && v >= 0) f->CropX = v;
        if (nd.FmInt32(m, "crop-top", &v) && v >= 0) f->CropY = v;
    }

    // kind = "video/" か "audio/"。選んだ列の形を fmt に返す (呼ぶ側が消す)
    Film* OpenTrack(const char* path, const char* kind, AMediaFormat** fmt)
    {
        *fmt = nullptr;
        if (!LoadNd()) return nullptr;
        Film* f = new Film();
        f->Fd = open(path, O_RDONLY | O_CLOEXEC);
        struct stat st;
        if (f->Fd < 0 || fstat(f->Fd, &st) != 0) { Close(f); return nullptr; }
        f->Ex = nd.ExNew();
        if (!f->Ex || nd.ExSourceFd(f->Ex, f->Fd, 0, st.st_size) != 0) { Close(f); return nullptr; }
        size_t n = nd.ExTracks(f->Ex);
        for (size_t i = 0; i < n; i++)
        {
            AMediaFormat* m = nd.ExFormat(f->Ex, i);
            const char* mime = nullptr;
            if (m && nd.FmString(m, "mime", &mime) && mime && strncmp(mime, kind, strlen(kind)) == 0)
            {
                std::string type(mime);
                nd.ExSelect(f->Ex, i);
                if (kind[0] == 'v') nd.FmSetInt32(m, "color-format", 21); // NV12 で出してもらう (聞かない端末は出てきた形を見て読む)
                f->Co = nd.CoDecoder(type.c_str());
                if (!f->Co || nd.CoConfigure(f->Co, m, nullptr, nullptr, 0) != 0 || nd.CoStart(f->Co) != 0) { nd.FmDelete(m); Close(f); return nullptr; }
                f->Started = true;
                *fmt = m;
                return f;
            }
            if (m) nd.FmDelete(m);
        }
        Close(f);
        return nullptr;
    }

    // 読めるだけ入れる
    void Feed(Film* f)
    {
        while (!f->InputDone)
        {
            ssize_t i = nd.CoDequeueIn(f->Co, 0);
            if (i < 0) return;
            size_t cap = 0;
            uint8_t* b = nd.CoIn(f->Co, (size_t)i, &cap);
            ssize_t n = b ? nd.ExRead(f->Ex, b, cap) : -1;
            if (n < 0)
            {
                nd.CoQueueIn(f->Co, (size_t)i, 0, 0, 0, EndOfStream);
                f->InputDone = true;
                return;
            }
            int64_t us = nd.ExTime(f->Ex);
            nd.CoQueueIn(f->Co, (size_t)i, 0, (size_t)n, (uint64_t)(us < 0 ? 0 : us), 0);
            nd.ExAdvance(f->Ex);
        }
    }

    inline uint8_t Cl(int v) { return (uint8_t)(v < 0 ? 0 : v > 255 ? 255 : v); }

    // YUV 4:2:0 (BT.709・狭い範囲) → RGBA32。下の行から
    bool Convert(const Film* f, const uint8_t* p, size_t size, uint8_t* out)
    {
        int st = f->Stride > 0 ? f->Stride : f->W, sl = f->Slice > 0 ? f->Slice : f->H;
        bool planar = f->Color == 19 || f->Color == 20;                 // I420
        // NV12 と、中身が NV12 の汎用の形だけを読む。タイル状などの端末独自の形は、崩れた絵を出さずに失敗にする
        if (!planar && f->Color != 0 && f->Color != 21 && f->Color != 39 && f->Color != 0x7F420888) return false;
        size_t ysz = (size_t)st * sl, need = ysz + (planar ? ysz / 2 : (size_t)st * ((size_t)(f->CropY + f->H + 1) / 2));
        if (size < need - (size_t)(st - f->W)) return false;
        const uint8_t* uv = p + ysz;
        int cs = planar ? (st + 1) / 2 : st;
        const uint8_t* u1 = uv;
        const uint8_t* v1 = planar ? uv + (size_t)cs * ((sl + 1) / 2) : nullptr;
        for (int y = 0; y < f->H; y++)
        {
            int sy = y + f->CropY;
            const uint8_t* yr = p + (size_t)sy * st + f->CropX;
            const uint8_t* ur = u1 + (size_t)(sy / 2) * cs + (planar ? f->CropX / 2 : (f->CropX & ~1));
            const uint8_t* vr = planar ? v1 + (size_t)(sy / 2) * cs + f->CropX / 2 : nullptr;
            uint8_t* d = out + (size_t)(f->H - 1 - y) * f->W * 4;
            for (int x = 0; x < f->W; x++)
            {
                int c = (yr[x] - 16) * 1192;
                int u = (planar ? ur[x >> 1] : ur[x & ~1]) - 128;
                int v = (planar ? vr[x >> 1] : ur[(x & ~1) + 1]) - 128;
                d[x * 4] = Cl((c + 1836 * v + 512) >> 10);
                d[x * 4 + 1] = Cl((c - 218 * u - 546 * v + 512) >> 10);
                d[x * 4 + 2] = Cl((c + 2163 * u + 512) >> 10);
                d[x * 4 + 3] = 255;
            }
        }
        return true;
    }
}

MRP_API void* mrp_film_open(const char* path, FilmInfo* info)
{
    memset(info, 0, sizeof(*info));
    AMediaFormat* m = nullptr;
    Film* f = OpenTrack(path, "video/", &m);
    if (!f) return nullptr;
    int32_t v = 0;
    int64_t us = 0;
    if (nd.FmInt32(m, "width", &v)) f->W = v;
    if (nd.FmInt32(m, "height", &v)) f->H = v;
    if (nd.FmInt32(m, "frame-rate", &v)) info->fps1000 = v * 1000;
    if (nd.FmInt64(m, "durationUs", &us)) info->ms = (int32_t)(us / 1000);
    nd.FmDelete(m);
    if (f->W <= 0 || f->H <= 0 || f->W > 4096 || f->H > 4096) { Close(f); return nullptr; }
    info->w = f->W;
    info->h = f->H;
    return f;
}

// 次の 1 コマ。戻り = 1 組めた・0 終わり・-1 失敗。sec = そのコマの時刻
MRP_API int32_t mrp_film_next(void* h, uint8_t* out, int32_t cap, double* sec)
{
    Film* f = (Film*)h;
    if (!f || cap < f->W * f->H * 4) return -1;
    if (f->Eos) return 0;
    for (int idle = 0; idle < 500;)
    {
        Feed(f);
        BufferInfo bi;
        ssize_t i = nd.CoDequeueOut(f->Co, &bi, 10000);
        if (i == FormatChanged)
        {
            if (AMediaFormat* m = nd.CoOutFormat(f->Co)) { ReadLayout(f, m); nd.FmDelete(m); }
            continue;
        }
        if (i == BuffersChanged) continue;
        if (i < 0)
        {
            if (i != TryAgain) return -1;
            idle++;
            continue;
        }
        // 終わりの印は、最後のコマと一緒に来る端末と、空の出力で来る端末がある
        if (bi.flags & EndOfStream) f->Eos = true;
        if (bi.size <= 0)
        {
            nd.CoRelease(f->Co, (size_t)i, false);
            if (f->Eos) return 0;
            continue;
        }
        size_t n = 0;
        uint8_t* p = nd.CoOut(f->Co, (size_t)i, &n);
        bool ok = p && Convert(f, p + bi.offset, (size_t)bi.size, out);
        nd.CoRelease(f->Co, (size_t)i, false);
        if (!ok) return -1;
        *sec = bi.us / 1e6;
        return 1;
    }
    return -1;
}

MRP_API void mrp_film_close(void* h)
{
    if (h) Close((Film*)h);
}

// 音を頭から全部 16bit で開く。戻り = 書いた数 (チャンネルを合わせた数)・-1 失敗
MRP_API int32_t mrp_film_audio(const char* path, int16_t* out, int32_t cap, int32_t* rate, int32_t* channels)
{
    *rate = *channels = 0;
    AMediaFormat* m = nullptr;
    Film* f = OpenTrack(path, "audio/", &m);
    if (!f) return -1;
    nd.FmInt32(m, "sample-rate", rate);
    nd.FmInt32(m, "channel-count", channels);
    nd.FmDelete(m);
    int32_t n = 0;
    for (int idle = 0; idle < 200 && n < cap;)
    {
        Feed(f);
        BufferInfo bi;
        ssize_t i = nd.CoDequeueOut(f->Co, &bi, 10000);
        if (i == FormatChanged)
        {
            if (AMediaFormat* o = nd.CoOutFormat(f->Co))
            {
                nd.FmInt32(o, "sample-rate", rate);
                nd.FmInt32(o, "channel-count", channels);
                nd.FmDelete(o);
            }
            continue;
        }
        if (i == BuffersChanged) continue;
        if (i < 0) { idle++; continue; }
        size_t sz = 0;
        uint8_t* p = nd.CoOut(f->Co, (size_t)i, &sz);
        int32_t k = bi.size / 2;
        if (k > cap - n) k = cap - n;
        if (p && k > 0) { memcpy(out + n, p + bi.offset, (size_t)k * 2); n += k; }
        nd.CoRelease(f->Co, (size_t)i, false);
        if (bi.flags & EndOfStream) break;
        idle = 0;
    }
    Close(f);
    return n > 0 ? n : -1;
}
#endif
