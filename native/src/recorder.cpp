#include "mrp_native.h"
#include "pcm16.h"

// 録画 (PC だけ)。ゲームの画面とゲームの音を MP4 (H.264 + AAC) に書く。Windows の Media Foundation の Sink Writer を使う。
// - 画面: C# がカメラの最後に「画面を RT へ写す」+「この関数を呼ぶ」を積み、描画のスレッドで呼ばれる mrp_rec_render_event が
//   RT を GPU の映像用の変換器で NV12 (符号器がそのまま受ける形・1 画素 1.5 バイト) にして、読み出し用のテクスチャ (5 枚の輪) へ写す。
//   変換器が無い・使えない時は BGRA (1 画素 4 バイト) のまま写し、書き込みのスレッドで同じ色の式の NV12 にする。
//  読み出しは 2 回後の呼び出しで待たずに行う (GPU を待たせない)。
//   決めたフレームの速さより速く呼ばれた分は写さない
// - 音: C# がゲームの音の出口 (AudioListener) で受けた音 (小数) を渡し、ここで 16bit にする
// - 書き込み (符号化) は専用のスレッドで行い、溜まりすぎたら画面の方を捨てる
// - インスタントリプレイ (mrp_rec_start_buffer): 同じ書き方で、数秒ごとに別のファイル (区切り) に書き、Keep より古い区切りは消す。
//   mrp_rec_clip で今の区切りを閉じ、直前の区切りを符号のまま (作り直さずに) 1 本の MP4 につなぐ (別のスレッド)
//   mrp_rec_mark (試合の始まり) で区切りを切り替え、それより前の区切りは消す。秒を 0 で頼むと、試合の始まりからをつなぐ
// Android の作りは recorder_android.cpp (同じ関数の形)

#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <algorithm>
#include <atomic>
#include <cstdlib>
#include <condition_variable>
#include <cstring>
#include <deque>
#include <mutex>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#pragma comment(lib, "mfplat.lib")
#pragma comment(lib, "mfreadwrite.lib")
#pragma comment(lib, "mfuuid.lib")
#pragma comment(lib, "ole32.lib")

namespace
{
    const size_t MaxQueued = 400u * 1024u * 1024u; // 書き込み待ちの上限 (超えたら画面を捨てる)
    const int Ring = 5;
    const size_t MaxFree = 4; // 使い回しのために取っておく画面の入れ物の数
    const int64_t AudioSlip = 1500000; // 音がこれ (0.15 秒) より時計とずれたら合わせ直す
    std::atomic<int> g_segNo{0}; // 区切りの番号。前の録りためが後始末をしている間に次を始めても、同じ名前にしない

    struct Item
    {
        int Kind; // 0 = 画面 / 1 = 音
        std::vector<uint8_t> Data;
        int64_t Time, Dur;
    };

    struct Rec
    {
        std::wstring Path;
        int W, H, Fps, VideoBitrate, Rate, Channels;

        std::mutex M;
        std::condition_variable Cv;
        std::deque<Item> Q;
        size_t Bytes = 0;
        std::deque<std::vector<uint8_t>> Free; // 書き終えた画面の入れ物 (古い順・使い回す)。一番新しい物は確かめ用に残す
        bool Stop = false, AutoDelete = false;
        std::atomic<int> State{0}; // 0 = 準備中 / 1 = 書いている / 2 = 書き終えた / -1 = 失敗
        std::atomic<int> Frames{0}, Dropped{0}, AudioPeak{0};
        std::atomic<int64_t> AudioFrames{0};
        std::thread Th;

        // 描画のスレッドだけが触る
        ID3D11Texture2D* Src = nullptr; // C# の RT (借り物)
        ID3D11Texture2D* Stage[Ring] = {};
        bool Pending[Ring] = {};
        int64_t StageTime[Ring] = {};
        int Head = 0;
        bool Swap = false;
        // GPU で NV12 にする変換器
        ID3D11VideoDevice* Vd = nullptr;
        ID3D11VideoContext* Vc = nullptr;
        ID3D11VideoProcessorEnumerator* Ve = nullptr;
        ID3D11VideoProcessor* Vp = nullptr;
        ID3D11Texture2D *ConvIn = nullptr, *ConvOut = nullptr;
        ID3D11VideoProcessorInputView* ViewIn = nullptr;
        ID3D11VideoProcessorOutputView* ViewOut = nullptr;
        int64_t WorkTicks = 0; // 描画のスレッドで使った時間 (info で読む)
        int WorkCount = 0;
        std::atomic<int> WorkUs{0};
        int64_t NextFrame = 0, FrameDur = 0;

        LARGE_INTEGER T0{}, Freq{};
        int64_t AudioBase = -1; // 最初の音の時刻

        bool Flip = false, NoGpu = false;
        std::atomic<int> Fmt{-1}; // 読み出した画面の形: -1 = まだ (最初の画面で決まる) / 0 = BGRA / 1 = NV12
        HRESULT Error = S_OK;

        // インスタントリプレイ (SegLen > 0 の時だけ)
        int64_t SegLen = 0, Keep = 0; // 100ns
        std::wstring Dir;
        struct Seg
        {
            std::wstring Path;
            int64_t Start, End;
            int Use; // つないでいる最中の数 (0 になるまで消さない)
        };
        std::mutex SegM;
        std::deque<Seg> Segs; // 書き終えた区切り (古い順)
        // 保存の頼み (M の中で読み書き)
        bool ClipWant = false, MarkWant = false;
        std::wstring ClipPath;
        int64_t ClipLen = 0;
        int64_t Mark = -1; // 試合の始まり (書き手の時計)。まだ無ければ -1
        std::atomic<int> ClipState{0}; // 0 = 無し / 1 = つないでいる / 2 = 書けた / 負 = 失敗の HRESULT
        std::thread ClipTh;
    };

    std::mutex g_m;
    Rec* g_active = nullptr;

    int64_t Now100ns(Rec* r)
    {
        LARGE_INTEGER t;
        QueryPerformanceCounter(&t);
        return (int64_t)((double)(t.QuadPart - r->T0.QuadPart) * 1e7 / (double)r->Freq.QuadPart);
    }

    void Push(Rec* r, Item&& it, bool video)
    {
        {
            std::lock_guard<std::mutex> lk(r->M);
            if (r->Stop) return;
            if (video && r->Bytes + it.Data.size() > MaxQueued)
            {
                r->Dropped++;
                return;
            }
            r->Bytes += it.Data.size();
            r->Q.push_back(std::move(it));
            // 画面が 1 枚も来ない間は書き始められないので、音は新しい分 (約 20 秒) だけ持つ
            if (r->Fmt < 0 && r->Q.size() > 1000)
            {
                r->Bytes -= r->Q.front().Data.size();
                r->Q.pop_front();
            }
        }
        r->Cv.notify_one();
    }

    // 色の決まり: HD の標準 (BT.709・明るさ 16〜235)。付けないと見る側が SD の式で戻し、赤と緑がずれる
    void Tint(IMFMediaType* t)
    {
        t->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
        t->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
        t->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
        t->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
    }

    HRESULT Setup(Rec* r, const std::wstring& path, IMFSinkWriter** out, DWORD* vs, DWORD* as)
    {
        IMFAttributes* attr = nullptr;
        HRESULT hr = MFCreateAttributes(&attr, 3);
        if (SUCCEEDED(hr)) attr->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE);
        if (SUCCEEDED(hr)) attr->SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING, TRUE);
        IMFSinkWriter* w = nullptr;
        if (SUCCEEDED(hr)) hr = MFCreateSinkWriterFromURL(path.c_str(), nullptr, attr, &w);
        if (attr) attr->Release();

        IMFMediaType* t = nullptr;
        // 画面: 出口 H.264 / 入口 NV12
        if (SUCCEEDED(hr)) hr = MFCreateMediaType(&t);
        if (SUCCEEDED(hr)) hr = t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        if (SUCCEEDED(hr)) hr = t->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_H264);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AVG_BITRATE, (UINT32)r->VideoBitrate);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_MPEG2_PROFILE, 100); // High
        if (SUCCEEDED(hr)) hr = MFSetAttributeSize(t, MF_MT_FRAME_SIZE, (UINT32)r->W, (UINT32)r->H);
        if (SUCCEEDED(hr)) hr = MFSetAttributeRatio(t, MF_MT_FRAME_RATE, (UINT32)r->Fps, 1);
        if (SUCCEEDED(hr)) hr = MFSetAttributeRatio(t, MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
        if (SUCCEEDED(hr)) Tint(t);
        if (SUCCEEDED(hr)) hr = w->AddStream(t, vs);
        if (t) { t->Release(); t = nullptr; }
        if (SUCCEEDED(hr)) hr = MFCreateMediaType(&t);
        if (SUCCEEDED(hr)) hr = t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        if (SUCCEEDED(hr)) hr = t->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_DEFAULT_STRIDE, (UINT32)r->W);
        if (SUCCEEDED(hr)) hr = MFSetAttributeSize(t, MF_MT_FRAME_SIZE, (UINT32)r->W, (UINT32)r->H);
        if (SUCCEEDED(hr)) hr = MFSetAttributeRatio(t, MF_MT_FRAME_RATE, (UINT32)r->Fps, 1);
        if (SUCCEEDED(hr)) hr = MFSetAttributeRatio(t, MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
        if (SUCCEEDED(hr)) Tint(t);
        if (SUCCEEDED(hr)) hr = w->SetInputMediaType(*vs, t, nullptr);
        if (t) { t->Release(); t = nullptr; }

        // 音: 出口 AAC 192kbps / 入口 16bit PCM
        if (SUCCEEDED(hr)) hr = MFCreateMediaType(&t);
        if (SUCCEEDED(hr)) hr = t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
        if (SUCCEEDED(hr)) hr = t->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_AAC);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, (UINT32)r->Rate);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, (UINT32)r->Channels);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24000);
        if (SUCCEEDED(hr)) hr = w->AddStream(t, as);
        if (t) { t->Release(); t = nullptr; }
        if (SUCCEEDED(hr)) hr = MFCreateMediaType(&t);
        if (SUCCEEDED(hr)) hr = t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
        if (SUCCEEDED(hr)) hr = t->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, (UINT32)r->Rate);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, (UINT32)r->Channels);
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, (UINT32)(r->Channels * 2));
        if (SUCCEEDED(hr)) hr = t->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, (UINT32)(r->Rate * r->Channels * 2));
        if (SUCCEEDED(hr)) hr = w->SetInputMediaType(*as, t, nullptr);
        if (t) t->Release();

        if (SUCCEEDED(hr)) hr = w->BeginWriting();
        if (FAILED(hr))
        {
            if (w) w->Release();
            return hr;
        }
        *out = w;
        return S_OK;
    }

    // BGRA → NV12 (BT.709・明るさ 16〜235)。色は縦横 2 画素ずつの平均。W と H は偶数
    void ToNv12(const std::vector<uint8_t>& src, int W, int H, std::vector<uint8_t>& out)
    {
        out.resize((size_t)W * H * 3 / 2);
        const int half = 1 << 15;
        for (int y = 0; y < H; y++)
        {
            const uint8_t* s = &src[(size_t)y * W * 4];
            uint8_t* d = &out[(size_t)y * W];
            for (int x = 0; x < W; x++, s += 4) d[x] = (uint8_t)(16 + ((4064 * s[0] + 40254 * s[1] + 11966 * s[2] + half) >> 16));
        }
        for (int y = 0; y < H; y += 2)
        {
            const uint8_t *a = &src[(size_t)y * W * 4], *b = a + (size_t)W * 4;
            uint8_t* d = &out[(size_t)W * (H + y / 2)];
            for (int x = 0; x < W; x += 2, a += 8, b += 8)
            {
                int bl = a[0] + a[4] + b[0] + b[4], gr = a[1] + a[5] + b[1] + b[5], re = a[2] + a[6] + b[2] + b[6];
                d[x] = (uint8_t)(128 + ((28784 * bl - 22189 * gr - 6595 * re + half * 4) >> 18));
                d[x + 1] = (uint8_t)(128 + ((28784 * re - 26145 * gr - 2639 * bl + half * 4) >> 18));
            }
        }
    }

    HRESULT Write(IMFSinkWriter* w, DWORD stream, const Item& it)
    {
        IMFMediaBuffer* buf = nullptr;
        IMFSample* s = nullptr;
        HRESULT hr = MFCreateMemoryBuffer((DWORD)it.Data.size(), &buf);
        BYTE* p = nullptr;
        if (SUCCEEDED(hr)) hr = buf->Lock(&p, nullptr, nullptr);
        if (SUCCEEDED(hr))
        {
            memcpy(p, it.Data.data(), it.Data.size());
            buf->Unlock();
        }
        if (SUCCEEDED(hr)) hr = buf->SetCurrentLength((DWORD)it.Data.size());
        if (SUCCEEDED(hr)) hr = MFCreateSample(&s);
        if (SUCCEEDED(hr)) hr = s->AddBuffer(buf);
        if (SUCCEEDED(hr)) hr = s->SetSampleTime(it.Time);
        if (SUCCEEDED(hr)) hr = s->SetSampleDuration(it.Dur);
        if (SUCCEEDED(hr)) hr = w->WriteSample(stream, s);
        if (s) s->Release();
        if (buf) buf->Release();
        return hr;
    }

    // 区切りを 1 本の MP4 につなぐ (符号のまま・作り直さない)。segs = (ファイル, 録画の中の始まりの時刻)
    HRESULT Remux(const std::vector<std::pair<std::wstring, int64_t>>& segs, const std::wstring& out)
    {
        if (segs.empty()) return E_INVALIDARG;
        IMFAttributes* attr = nullptr;
        HRESULT hr = MFCreateAttributes(&attr, 1);
        if (SUCCEEDED(hr)) attr->SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING, TRUE);
        IMFSinkWriter* w = nullptr;
        if (SUCCEEDED(hr)) hr = MFCreateSinkWriterFromURL(out.c_str(), nullptr, attr, &w);
        if (attr) attr->Release();
        if (FAILED(hr)) return hr;
        DWORD outV = MAXDWORD, outA = MAXDWORD;
        bool begun = false;
        int64_t base = segs[0].second;
        int written = 0;
        for (auto& s : segs)
        {
            IMFSourceReader* rd = nullptr;
            HRESULT rhr = MFCreateSourceReaderFromURL(s.first.c_str(), nullptr, &rd);
            if (FAILED(rhr)) continue; // 壊れた区切りは飛ばす
            DWORD map[8];
            int streams = 0;
            for (DWORD i = 0; i < 8; i++)
            {
                map[i] = MAXDWORD;
                IMFMediaType* t = nullptr;
                if (FAILED(rd->GetNativeMediaType(i, 0, &t))) break;
                streams++;
                GUID major = GUID_NULL;
                t->GetMajorType(&major);
                rd->SetStreamSelection(i, TRUE);
                DWORD* slot = major == MFMediaType_Video ? &outV : major == MFMediaType_Audio ? &outA : nullptr;
                if (slot && !begun && *slot == MAXDWORD)
                {
                    DWORD o = 0;
                    if (SUCCEEDED(w->AddStream(t, &o))) *slot = o;
                }
                if (slot) map[i] = *slot;
                t->Release();
            }
            if (!begun)
            {
                hr = w->BeginWriting();
                if (FAILED(hr)) { rd->Release(); break; }
                begun = true;
            }
            int64_t off = s.second - base;
            int ended = 0;
            while (ended < streams)
            {
                DWORD si = 0, flags = 0;
                LONGLONG ts = 0;
                IMFSample* smp = nullptr;
                if (FAILED(rd->ReadSample(MF_SOURCE_READER_ANY_STREAM, 0, &si, &flags, &ts, &smp))) break;
                if (smp)
                {
                    if (si < 8 && map[si] != MAXDWORD)
                    {
                        // 読み出した物をそのまま渡すと、2 本目の区切りからの音が捨てられる (区切りの頭の印などが付いている)。
                        // 中身だけを新しい物に入れ直し、時刻・長さ・切り替えられる所かだけを付ける
                        IMFSample* n = nullptr;
                        IMFMediaBuffer* b = nullptr;
                        LONGLONG dur = 0;
                        UINT32 clean = 0;
                        HRESULT shr = MFCreateSample(&n);
                        if (SUCCEEDED(shr)) shr = smp->ConvertToContiguousBuffer(&b);
                        if (SUCCEEDED(shr)) shr = n->AddBuffer(b);
                        if (SUCCEEDED(shr)) shr = n->SetSampleTime(ts + off);
                        if (SUCCEEDED(shr) && SUCCEEDED(smp->GetSampleDuration(&dur))) n->SetSampleDuration(dur);
                        if (SUCCEEDED(shr) && SUCCEEDED(smp->GetUINT32(MFSampleExtension_CleanPoint, &clean))) n->SetUINT32(MFSampleExtension_CleanPoint, clean);
                        if (SUCCEEDED(shr) && SUCCEEDED(w->WriteSample(map[si], n))) written++;
                        if (b) b->Release();
                        if (n) n->Release();
                    }
                    smp->Release();
                }
                if (flags & MF_SOURCE_READERF_ENDOFSTREAM) ended++;
                if (flags & MF_SOURCE_READERF_ERROR) break;
            }
            rd->Release();
        }
        if (begun)
        {
            HRESULT fhr = w->Finalize();
            if (SUCCEEDED(hr)) hr = fhr;
        }
        w->Release();
        if (SUCCEEDED(hr) && written == 0) hr = E_FAIL;
        return hr;
    }

    void ClipWorker(Rec* r, std::vector<std::pair<std::wstring, int64_t>> segs, std::wstring out)
    {
        bool com = SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
        bool mf = SUCCEEDED(MFStartup(MF_VERSION));
        HRESULT hr = mf ? Remux(segs, out) : E_FAIL;
        if (FAILED(hr)) DeleteFileW(out.c_str());
        if (mf) MFShutdown();
        if (com) CoUninitialize();
        {
            std::lock_guard<std::mutex> lk(r->SegM);
            for (auto& s : r->Segs)
                for (auto& p : segs)
                    if (s.Path == p.first && s.Use > 0) s.Use--;
        }
        r->ClipState = SUCCEEDED(hr) ? 2 : (hr < 0 ? (int)hr : -1);
    }

    // 試合の始まりより前の区切りと、Keep より古い区切りを消す (つないでいる最中の物は残す)
    void Prune(Rec* r)
    {
        std::lock_guard<std::mutex> lk(r->SegM);
        while (!r->Segs.empty() && r->Mark >= 0 && r->Segs.front().End <= r->Mark && r->Segs.front().Use == 0)
        {
            DeleteFileW(r->Segs.front().Path.c_str());
            r->Segs.pop_front();
        }
        while (r->Segs.size() > 1 && r->Segs.back().End - r->Segs[1].Start >= r->Keep && r->Segs.front().Use == 0)
        {
            DeleteFileW(r->Segs.front().Path.c_str());
            r->Segs.pop_front();
        }
    }

    void Worker(Rec* r)
    {
        bool com = SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
        bool mf = SUCCEEDED(MFStartup(MF_VERSION));
        IMFSinkWriter* w = nullptr;
        DWORD vs = 0, as = 0;
        bool seg = r->SegLen > 0;
        int64_t segStart = 0, lastTime = 0;
        std::wstring segPath;
        auto open = [&](int64_t start) -> bool
        {
            segPath = seg ? r->Dir + L"\\seg_" + std::to_wstring(g_segNo++) + L".mp4" : r->Path;
            HRESULT hr = mf ? Setup(r, segPath, &w, &vs, &as) : E_FAIL;
            if (FAILED(hr))
            {
                w = nullptr;
                if (SUCCEEDED(r->Error)) r->Error = hr;
                r->State = -1;
                return false;
            }
            segStart = start;
            return true;
        };
        auto close = [&](int64_t end)
        {
            if (!w) return;
            HRESULT fhr = w->Finalize();
            if (FAILED(fhr) && SUCCEEDED(r->Error)) r->Error = fhr;
            w->Release();
            w = nullptr;
            if (seg)
            {
                if (SUCCEEDED(fhr))
                {
                    std::lock_guard<std::mutex> lk(r->SegM);
                    r->Segs.push_back({ segPath, segStart, end, 0 });
                }
                else DeleteFileW(segPath.c_str());
                Prune(r);
            }
        };
        // 1 本に書く時は、画面の形が決まったら開く (時刻は録り始めから)。区切る時は最初の画面で開く (区切りは画面から始める)
        if (r->State == 0) r->State = mf ? 1 : -1;
        bool opened = seg;
        int64_t lastVideo = -1;
        Item conv; // BGRA で読んだ画面を NV12 にする入れ物 (使い回す)
        while (true)
        {
            Item it;
            bool cut = false, newMark = false;
            std::wstring clipPath;
            int64_t clipLen = 0;
            {
                std::unique_lock<std::mutex> lk(r->M);
                r->Cv.wait(lk, [r] { return r->Stop || (!r->Q.empty() && r->Fmt >= 0); });
                if (r->Q.empty()) break; // 止める時は溜まった分を書き切ってから
                if (r->Fmt < 0) r->Fmt = 0; // 画面が 1 枚も来ないまま止まった
                it = std::move(r->Q.front());
                r->Q.pop_front();
                r->Bytes -= it.Data.size();
                if (it.Kind == 0 && r->ClipWant)
                {
                    r->ClipWant = false;
                    cut = true;
                    clipPath = r->ClipPath;
                    clipLen = r->ClipLen;
                }
                if (it.Kind == 0 && r->MarkWant)
                {
                    r->MarkWant = false;
                    newMark = true;
                }
            }
            if (r->State < 0) continue;
            if (!opened)
            {
                opened = true;
                if (!open(0)) continue;
            }
            if (seg && it.Kind == 0 && (cut || newMark || !w || it.Time - segStart >= r->SegLen))
            {
                close(it.Time);
                if (cut)
                {
                    // 今までの区切りのうち、直前 clipLen (0 なら試合の始まりから・始まりがまだ無ければ全部) にかかる物をつなぐ
                    int64_t from = clipLen > 0 ? it.Time - clipLen : r->Mark >= 0 ? r->Mark : INT64_MIN;
                    std::vector<std::pair<std::wstring, int64_t>> list;
                    {
                        std::lock_guard<std::mutex> lk(r->SegM);
                        for (auto& s : r->Segs)
                            if (s.End > from)
                            {
                                s.Use++;
                                list.push_back({ s.Path, s.Start });
                            }
                    }
                    if (r->ClipTh.joinable()) r->ClipTh.join();
                    if (list.empty()) r->ClipState = (int)E_FAIL;
                    else r->ClipTh = std::thread(ClipWorker, r, std::move(list), clipPath);
                }
                // 保存と同時に次の試合が始まった時に前の試合を消さないよう、保存する区切りを押さえた後で切り替える
                if (newMark)
                {
                    r->Mark = it.Time;
                    Prune(r);
                }
                if (!open(it.Time)) continue;
                lastVideo = -1;
            }
            if (!w) continue;
            int64_t t = it.Time - segStart;
            if (t < 0) continue; // 区切りより前の音
            if (it.Kind == 0)
            {
                if (t <= lastVideo) continue; // 時刻が戻る物は書けない
                lastVideo = t;
            }
            Item rel;
            rel.Kind = it.Kind;
            rel.Time = t;
            rel.Dur = it.Dur;
            rel.Data = std::move(it.Data);
            if (it.Kind == 0 && r->Fmt == 0)
            {
                ToNv12(rel.Data, r->W, r->H, conv.Data);
                conv.Kind = 0;
                conv.Time = rel.Time;
                conv.Dur = rel.Dur;
            }
            HRESULT whr = Write(w, it.Kind == 0 ? vs : as, it.Kind == 0 && r->Fmt == 0 ? conv : rel);
            if (FAILED(whr) && SUCCEEDED(r->Error)) r->Error = whr;
            lastTime = it.Time + it.Dur;
            if (it.Kind == 0)
            {
                std::lock_guard<std::mutex> lk(r->M);
                if (r->Free.size() >= MaxFree) r->Free.pop_front();
                r->Free.push_back(std::move(rel.Data));
            }
        }
        close(lastTime);
        if (!opened && r->State == 1) { r->Error = E_FAIL; r->State = -1; } // 何も届かず、ファイルを作っていない
        if (r->State == 1) r->State = 2;
        if (r->ClipTh.joinable()) r->ClipTh.join();
        if (seg)
        {
            // 録りためた物は保存しなければ捨てる
            std::lock_guard<std::mutex> lk(r->SegM);
            for (auto& s : r->Segs) DeleteFileW(s.Path.c_str());
            r->Segs.clear();
        }
        if (mf) MFShutdown();
        if (com) CoUninitialize();
        bool del;
        {
            std::lock_guard<std::mutex> lk(r->M);
            del = r->AutoDelete;
        }
        if (del) delete r;
    }

    void ReleaseConv(Rec* r);

    void ReleaseStages(Rec* r)
    {
        for (int i = 0; i < Ring; i++)
        {
            if (r->Stage[i]) r->Stage[i]->Release();
            r->Stage[i] = nullptr;
            r->Pending[i] = false;
        }
        ReleaseConv(r);
    }

    template <class T> void Drop(T*& p)
    {
        if (p) p->Release();
        p = nullptr;
    }

    void ReleaseConv(Rec* r)
    {
        Drop(r->ViewOut);
        Drop(r->ViewIn);
        Drop(r->ConvOut);
        Drop(r->ConvIn);
        Drop(r->Vp);
        Drop(r->Ve);
        Drop(r->Vc);
        Drop(r->Vd);
    }

    // 変換器を作る。どれかが使えなければ false (BGRA のまま写す)
    bool MakeConv(Rec* r, ID3D11Device* dev, ID3D11DeviceContext* ctx, DXGI_FORMAT in)
    {
        if (r->NoGpu || r->Flip || (r->W & 1) || (r->H & 1)) return false;
        HRESULT hr = dev->QueryInterface(__uuidof(ID3D11VideoDevice), (void**)&r->Vd);
        if (SUCCEEDED(hr)) hr = ctx->QueryInterface(__uuidof(ID3D11VideoContext), (void**)&r->Vc);
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC c{};
        c.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        c.InputWidth = c.OutputWidth = (UINT)r->W;
        c.InputHeight = c.OutputHeight = (UINT)r->H;
        c.InputFrameRate = c.OutputFrameRate = { (UINT)r->Fps, 1 };
        c.Usage = D3D11_VIDEO_USAGE_OPTIMAL_SPEED;
        if (SUCCEEDED(hr)) hr = r->Vd->CreateVideoProcessorEnumerator(&c, &r->Ve);
        UINT can = 0;
        if (SUCCEEDED(hr)) hr = r->Ve->CheckVideoProcessorFormat(in, &can);
        if (SUCCEEDED(hr) && !(can & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT)) hr = E_FAIL;
        if (SUCCEEDED(hr)) hr = r->Ve->CheckVideoProcessorFormat(DXGI_FORMAT_NV12, &can);
        if (SUCCEEDED(hr) && !(can & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT)) hr = E_FAIL;
        if (SUCCEEDED(hr)) hr = r->Vd->CreateVideoProcessor(r->Ve, 0, &r->Vp);
        // ゲームの RT は型の決まっていない形で作られていて変換器が受けないので、型の決まった絵へ 1 回写してから渡す
        D3D11_TEXTURE2D_DESC d{};
        d.Width = (UINT)r->W;
        d.Height = (UINT)r->H;
        d.MipLevels = d.ArraySize = d.SampleDesc.Count = 1;
        d.Usage = D3D11_USAGE_DEFAULT;
        d.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        d.Format = in;
        if (SUCCEEDED(hr)) hr = dev->CreateTexture2D(&d, nullptr, &r->ConvIn);
        d.BindFlags = D3D11_BIND_RENDER_TARGET;
        d.Format = DXGI_FORMAT_NV12;
        if (SUCCEEDED(hr)) hr = dev->CreateTexture2D(&d, nullptr, &r->ConvOut);
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC vi{};
        vi.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
        if (SUCCEEDED(hr)) hr = r->Vd->CreateVideoProcessorInputView(r->ConvIn, r->Ve, &vi, &r->ViewIn);
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC vo{};
        vo.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
        if (SUCCEEDED(hr)) hr = r->Vd->CreateVideoProcessorOutputView(r->ConvOut, r->Ve, &vo, &r->ViewOut);
        if (FAILED(hr)) { ReleaseConv(r); return false; }
        r->Vc->VideoProcessorSetStreamFrameFormat(r->Vp, 0, D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
        r->Vc->VideoProcessorSetStreamAutoProcessingMode(r->Vp, 0, FALSE); // 絵づくりの自動の手直し (輪郭・肌の色など) を掛けない
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE rgb{}, yuv{};
        rgb.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        yuv.YCbCr_Matrix = 1; // BT.709
        yuv.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
        r->Vc->VideoProcessorSetStreamColorSpace(r->Vp, 0, &rgb);
        r->Vc->VideoProcessorSetOutputColorSpace(r->Vp, &yuv);
        return true;
    }

    // 読み出し用のテクスチャから、待たずに読めた物を取り出して書き込みへ回す
    void Drain(Rec* r, ID3D11DeviceContext* ctx)
    {
        for (int k = 0; k < Ring; k++)
        {
            int i = (r->Head + k) % Ring; // 古い順
            if (!r->Pending[i]) continue;
            D3D11_MAPPED_SUBRESOURCE m{};
            HRESULT hr = ctx->Map(r->Stage[i], 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &m);
            if (hr == DXGI_ERROR_WAS_STILL_DRAWING) return; // 古い物がまだなら新しい物もまだ
            r->Pending[i] = false;
            if (FAILED(hr)) continue;
            Item it;
            it.Kind = 0;
            it.Time = r->StageTime[i];
            it.Dur = r->FrameDur;
            const bool nv = r->Fmt == 1;
            const size_t row = nv ? (size_t)r->W : (size_t)r->W * 4;
            const int rows = nv ? r->H + r->H / 2 : r->H; // NV12 = 明るさの行の後に、色の行が半分の数だけ続く
            // 1080p で 1 枚 8MB あり、毎回新しく取ると取り直しと 0 埋めだけで描画のスレッドが止まるので使い回す
            {
                std::lock_guard<std::mutex> lk(r->M);
                if (r->Free.size() > 1)
                {
                    it.Data = std::move(r->Free.front());
                    r->Free.pop_front();
                }
            }
            it.Data.resize(row * rows);
            const uint8_t* src = (const uint8_t*)m.pData;
            if (nv && m.RowPitch == row) memcpy(it.Data.data(), src, row * rows);
            else for (int y = 0; y < rows; y++)
            {
                const uint8_t* s = src + (size_t)m.RowPitch * (r->Flip ? (r->H - 1 - y) : y);
                uint8_t* d = it.Data.data() + row * y;
                if (!r->Swap) memcpy(d, s, row);
                else
                    for (int x = 0; x < r->W; x++)
                    {
                        d[x * 4 + 0] = s[x * 4 + 2];
                        d[x * 4 + 1] = s[x * 4 + 1];
                        d[x * 4 + 2] = s[x * 4 + 0];
                        d[x * 4 + 3] = 255;
                    }
            }
            ctx->Unmap(r->Stage[i], 0);
            r->Frames++;
            Push(r, std::move(it), true);
        }
    }

    void Capture(Rec* r)
    {
        ID3D11Device* dev = nullptr;
        r->Src->GetDevice(&dev);
        if (!dev) return;
        ID3D11DeviceContext* ctx = nullptr;
        dev->GetImmediateContext(&ctx);
        if (!ctx) { dev->Release(); return; }
        if (!r->Stage[0])
        {
            D3D11_TEXTURE2D_DESC d{};
            r->Src->GetDesc(&d);
            if ((int)d.Width != r->W || (int)d.Height != r->H) { ctx->Release(); dev->Release(); return; }
            DXGI_FORMAT in = DXGI_FORMAT_B8G8R8A8_UNORM;
            switch (d.Format)
            {
            case DXGI_FORMAT_R8G8B8A8_TYPELESS:
            case DXGI_FORMAT_R8G8B8A8_UNORM:
            case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
                r->Swap = true;
                in = DXGI_FORMAT_R8G8B8A8_UNORM;
                break;
            default:
                r->Swap = false;
                break;
            }
            // 途中で絵が作り直されても、始めに決めた形のまま続ける (書いているファイルの形は途中で変えられない)
            bool nv = r->Fmt != 0 && MakeConv(r, dev, ctx, in);
            if (r->Fmt == 1 && !nv) { r->Error = E_FAIL; r->State = -1; ctx->Release(); dev->Release(); return; }
            if (r->Fmt < 0)
            {
                std::lock_guard<std::mutex> lk(r->M);
                r->Fmt = nv ? 1 : 0;
                r->Cv.notify_one();
            }
            if (nv) { d.Format = DXGI_FORMAT_NV12; r->Swap = false; }
            d.Usage = D3D11_USAGE_STAGING;
            d.BindFlags = 0;
            d.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            d.MiscFlags = 0;
            d.MipLevels = 1;
            d.ArraySize = 1;
            d.SampleDesc.Count = 1;
            d.SampleDesc.Quality = 0;
            for (int i = 0; i < Ring; i++)
                if (FAILED(dev->CreateTexture2D(&d, nullptr, &r->Stage[i])))
                {
                    ReleaseStages(r);
                    r->State = -1;
                    ctx->Release();
                    dev->Release();
                    return;
                }
        }
        Drain(r, ctx);
        int64_t now = Now100ns(r);
        if (now >= r->NextFrame)
        {
            r->NextFrame += r->FrameDur;
            if (r->NextFrame < now) r->NextFrame = now + r->FrameDur; // 遅れた時は追いかけない
            int i = r->Head;
            if (!r->Pending[i]) // 輪が埋まっている (GPU が遅い) 時は、待つとゲームが止まるのでこの 1 枚を飛ばす
            {
                if (r->Fmt == 1)
                {
                    ctx->CopyResource(r->ConvIn, r->Src);
                    D3D11_VIDEO_PROCESSOR_STREAM s{};
                    s.Enable = TRUE;
                    s.pInputSurface = r->ViewIn;
                    HRESULT bhr = r->Vc->VideoProcessorBlt(r->Vp, r->ViewOut, 0, 1, &s);
                    if (FAILED(bhr)) { if (SUCCEEDED(r->Error)) r->Error = bhr; r->State = -1; }
                    ctx->CopyResource(r->Stage[i], r->ConvOut);
                }
                else ctx->CopyResource(r->Stage[i], r->Src);
                r->Pending[i] = true;
                // 時刻はフレームの格子にそろえる (書き出しの再生がなめらかになる)
                r->StageTime[i] = (now / r->FrameDur) * r->FrameDur;
                r->Head = (r->Head + 1) % Ring;
            }
            else r->Dropped++;
        }
        ctx->Release();
        dev->Release();
    }
}

static Rec* StartRec(const wchar_t* path, const wchar_t* dir, int32_t segSec, int32_t keepSec, int32_t w, int32_t h, int32_t fps, int32_t videoBitrate, int32_t rate, int32_t channels)
{
    if ((!path && !dir) || w <= 0 || h <= 0 || (w & 1) || (h & 1) || fps <= 0 || (rate != 44100 && rate != 48000) || channels < 1 || channels > 2) return nullptr;
    auto* r = new Rec();
    if (path) r->Path = path;
    if (dir)
    {
        r->Dir = dir;
        r->SegLen = (int64_t)(segSec > 0 ? segSec : 8) * 10000000LL;
        r->Keep = (int64_t)(keepSec > 0 ? keepSec : 60) * 10000000LL;
    }
    r->W = w;
    r->H = h;
    r->Fps = fps;
    r->VideoBitrate = videoBitrate;
    r->Rate = rate;
    r->Channels = channels;
    r->FrameDur = 10000000LL / fps;
    QueryPerformanceFrequency(&r->Freq);
    QueryPerformanceCounter(&r->T0);
    r->Th = std::thread(Worker, r);
    {
        std::lock_guard<std::mutex> lk(g_m);
        g_active = r;
    }
    return r;
}

// 録画を始める。path は UTF-16。戻り = 録画の手 (失敗は null)
MRP_API void* mrp_rec_start(const wchar_t* path, int32_t w, int32_t h, int32_t fps, int32_t videoBitrate, int32_t rate, int32_t channels)
{
    return StartRec(path, nullptr, 0, 0, w, h, fps, videoBitrate, rate, channels);
}

// インスタントリプレイを始める。dir = 区切りを置くフォルダー (UTF-16)・segSec 秒ごとに区切り、keepSec 秒より古い区切りを消す
MRP_API void* mrp_rec_start_buffer(const wchar_t* dir, int32_t segSec, int32_t keepSec, int32_t w, int32_t h, int32_t fps, int32_t videoBitrate, int32_t rate, int32_t channels)
{
    return StartRec(nullptr, dir, segSec, keepSec, w, h, fps, videoBitrate, rate, channels);
}

// 直前 seconds 秒を out (UTF-16) へ保存するよう頼む (次の画面で区切って、別のスレッドでつなぐ)。
// 戻り = 0 頼んだ / 1 前の保存がまだ / -1 区切って録っていない
MRP_API int32_t mrp_rec_clip(void* h, const wchar_t* out, int32_t seconds)
{
    auto* r = (Rec*)h;
    if (!r || !out || r->SegLen <= 0 || r->State < 0) return -1;
    if (r->ClipState == 1) return 1;
    std::lock_guard<std::mutex> lk(r->M);
    if (r->ClipWant) return 1;
    r->ClipState = 1;
    r->ClipWant = true;
    r->ClipPath = out;
    r->ClipLen = seconds > 0 ? (int64_t)seconds * 10000000LL : 0; // 0 = 試合の始まりから
    return 0;
}

// 試合が始まった: 次の画面で区切りを切り替え、それより前の区切りは消す
MRP_API void mrp_rec_mark(void* h)
{
    auto* r = (Rec*)h;
    if (!r || r->SegLen <= 0) return;
    std::lock_guard<std::mutex> lk(r->M);
    r->MarkWant = true;
}

// 保存の様子: 0 = 無し / 1 = つないでいる / 2 = 書けた / 負 = 失敗 (読むと 2 と失敗は 0 に戻す)
MRP_API int32_t mrp_rec_clip_state(void* h)
{
    auto* r = (Rec*)h;
    if (!r) return 0;
    int s = r->ClipState;
    if (s == 2 || s < 0) r->ClipState.compare_exchange_strong(s, 0);
    return s;
}

// 画面を写す元 (C# の RT の ID3D11Texture2D)。flip の 1 = 上下を入れ替えて読む・2 = GPU の変換を使わない (比べる時)
MRP_API void mrp_rec_texture(void* h, void* tex, int32_t flip)
{
    auto* r = (Rec*)h;
    if (!r) return;
    std::lock_guard<std::mutex> lk(g_m);
    if (r->Src != tex) ReleaseStages(r);
    r->Src = (ID3D11Texture2D*)tex;
    r->Flip = (flip & 1) != 0;
    r->NoGpu = (flip & 2) != 0;
}

// 描画のスレッドから (CommandBuffer.IssuePluginEvent)
static void __stdcall RenderEvent(int)
{
    std::lock_guard<std::mutex> lk(g_m);
    Rec* r = g_active;
    if (!r || !r->Src || r->State < 0) return;
    LARGE_INTEGER a, b;
    QueryPerformanceCounter(&a);
    Capture(r);
    QueryPerformanceCounter(&b);
    r->WorkTicks += b.QuadPart - a.QuadPart;
    if (++r->WorkCount >= 120)
    {
        r->WorkUs = (int)(r->WorkTicks * 1000000 / r->Freq.QuadPart / r->WorkCount);
        r->WorkTicks = r->WorkCount = 0;
    }
}

MRP_API void* mrp_rec_render_event() { return (void*)&RenderEvent; }

// ゲームの音 (小数・ch 本を交互に)。energy には左の 2 乗の和を足す。最初に届いた時刻を音の始まりにし、あとは数で進める。
// 場面の切り替えや音の機器の変更で届かない間があると、数だけでは後の音がその分ずっと早くなるので、時計から離れたら合わせ直す
MRP_API void mrp_rec_audio(void* h, const float* src, int32_t frames, int32_t ch, double* energy)
{
    auto* r = (Rec*)h;
    if (!r || !src || frames <= 0 || ch <= 0 || r->Channels != 2 || r->State < 0) return;
    int64_t now = Now100ns(r);
    if (r->AudioBase < 0) r->AudioBase = now;
    int64_t late = now - (r->AudioBase + r->AudioFrames * 10000000LL / r->Rate);
    if (late < -AudioSlip) return; // 音が先へ進みすぎた: 時計が追いつくまで捨てる
    if (late > AudioSlip)
    {
        // 届かなかった間を無音で埋める (長すぎる分は時刻だけ進める)
        const int64_t MaxFill = 100000000LL;
        if (late > MaxFill)
        {
            r->AudioBase += late - MaxFill;
            late = MaxFill;
        }
        int64_t fill = late * r->Rate / 10000000LL;
        Item gap;
        gap.Kind = 1;
        gap.Time = r->AudioBase + r->AudioFrames.fetch_add(fill) * 10000000LL / r->Rate;
        gap.Dur = fill * 10000000LL / r->Rate;
        gap.Data.resize((size_t)fill * r->Channels * 2);
        Push(r, std::move(gap), false);
    }
    int64_t done = r->AudioFrames.fetch_add(frames);
    Item it;
    it.Kind = 1;
    it.Time = r->AudioBase + done * 10000000LL / r->Rate;
    it.Dur = (int64_t)frames * 10000000LL / r->Rate;
    it.Data.resize((size_t)frames * r->Channels * 2);
    int peak = 0;
    double sum = 0;
    ToPcm16(src, frames, ch, (int16_t*)it.Data.data(), peak, sum);
    if (energy) *energy += sum;
    if (peak > r->AudioPeak) r->AudioPeak = peak;
    Push(r, std::move(it), false);
}

// 状態: out[0] = 状態 (0 準備中 / 1 書いている / 2 書き終えた / -1 失敗) / out[1] = 写したフレーム / out[2] = 捨てたフレーム /
// out[3] = 待ちの MB / out[4] = 音の一番大きな値 (読むと 0 に戻す) / out[5] = 失敗の HRESULT /
// out[6] = 画面の形 (1 = GPU で NV12 / 0 = BGRA) / out[7] = 描画のスレッドで 1 回に使った時間 (マイクロ秒・120 回の平均)
MRP_API void mrp_rec_info(void* h, int32_t* out)
{
    auto* r = (Rec*)h;
    if (!r || !out) return;
    out[0] = r->State;
    out[1] = r->Frames;
    out[2] = r->Dropped;
    {
        std::lock_guard<std::mutex> lk(r->M);
        out[3] = (int32_t)(r->Bytes / (1024 * 1024));
    }
    out[4] = r->AudioPeak.exchange(0);
    out[5] = (int32_t)r->Error;
    out[6] = r->Fmt;
    out[7] = r->WorkUs;
}

// 確かめ用: 最後に書いた画面 (BGRA・上から下) を out へ。戻り = 書いたバイト数
MRP_API int32_t mrp_rec_peek(void* h, uint8_t* out, int32_t size)
{
    auto* r = (Rec*)h;
    if (!r || !out) return 0;
    std::lock_guard<std::mutex> lk(r->M);
    if (r->Free.empty() || r->W * r->H * 4 > size) return 0;
    const auto& last = r->Free.back();
    if (r->Fmt == 1)
    {
        auto clip = [](float v) { return (uint8_t)(v < 0.f ? 0.f : v > 255.f ? 255.f : v + 0.5f); };
        for (int y = 0; y < r->H; y++)
            for (int x = 0; x < r->W; x++)
            {
                const uint8_t* c = &last[(size_t)r->W * (r->H + y / 2) + (x & ~1)];
                float l = 1.16438f * ((float)last[(size_t)r->W * y + x] - 16.f), u = (float)c[0] - 128.f, v = (float)c[1] - 128.f;
                uint8_t* o = out + ((size_t)r->W * y + x) * 4;
                o[0] = clip(l + 2.11240f * u);
                o[1] = clip(l - 0.21325f * u - 0.53291f * v);
                o[2] = clip(l + 1.79274f * v);
                o[3] = 255;
            }
        return r->W * r->H * 4;
    }
    memcpy(out, last.data(), last.size());
    return (int32_t)last.size();
}

// 止める。wait = 書き終えるまで待つ (待たない時は書き終えたら自分で片付く)。戻り = 待った時の結果 (0 = 書けた)
MRP_API int32_t mrp_rec_stop(void* h, int32_t wait)
{
    auto* r = (Rec*)h;
    if (!r) return -1;
    {
        std::lock_guard<std::mutex> lk(g_m);
        if (g_active == r) g_active = nullptr;
        ReleaseStages(r);
        r->Src = nullptr;
    }
    std::thread th = std::move(r->Th); // 待たない時は書き終えたスレッドが r を消すので、先に手元へ移す
    {
        std::lock_guard<std::mutex> lk(r->M);
        r->Stop = true;
        if (!wait) r->AutoDelete = true;
        r->Cv.notify_one(); // 待たない時は、鍵を離した後だと書き手が r を消し終えていることがある
    }
    if (!wait)
    {
        th.detach();
        return 0;
    }
    th.join();
    int32_t res = r->State == 2 && SUCCEEDED(r->Error) ? 0 : (int32_t)r->Error;
    delete r;
    return res;
}

#elif !defined(__ANDROID__) // Android は recorder_android.cpp

MRP_API void* mrp_rec_start(const char16_t*, int32_t, int32_t, int32_t, int32_t, int32_t, int32_t) { return nullptr; }
MRP_API void mrp_rec_texture(void*, void*, int32_t) {}
MRP_API void* mrp_rec_render_event() { return nullptr; }
MRP_API void mrp_rec_audio(void*, const float*, int32_t, int32_t, double*) {}
MRP_API void mrp_rec_info(void*, int32_t* out) { if (out) out[0] = -1; }
MRP_API int32_t mrp_rec_peek(void*, uint8_t*, int32_t) { return 0; }
MRP_API int32_t mrp_rec_stop(void*, int32_t) { return -1; }

#endif

#if !defined(_WIN32)
// インスタントリプレイは PC だけ
MRP_API void* mrp_rec_start_buffer(const char16_t*, int32_t, int32_t, int32_t, int32_t, int32_t, int32_t, int32_t, int32_t) { return nullptr; }
MRP_API int32_t mrp_rec_clip(void*, const char16_t*, int32_t) { return -1; }
MRP_API int32_t mrp_rec_clip_state(void*) { return 0; }
MRP_API void mrp_rec_mark(void*) { }
#endif
