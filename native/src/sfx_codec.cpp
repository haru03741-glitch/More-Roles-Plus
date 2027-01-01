#include "mrp_native.h"
#include <opus.h>
#include <cmath>
#include <cstring>
#include <vector>

// 効果音の詰め物 (DLL を軽くするため)。Resources/Sounds の WAV (16bit PCM) をビルドの時に Opus にして埋め、鳴らす時に戻す。
// 形 (little endian): "MRPS" / u8 版 (1) / u8 ch / u16 先頭で捨てる点 (符号器の遅れ) / u32 点の数 (48kHz・1ch 分) / u32 元の速さ /
//   以後 20ms (960 点) ごとに u16 長さ + 包み
// Opus は 48kHz で扱うので、元の速さが違う時は窓つき sinc で 48kHz へ直す

namespace
{
    const int Rate = 48000;
    const int Frame = 960;

    float Sinc(double x)
    {
        if (std::fabs(x) < 1e-9) return 1.0f;
        double px = 3.14159265358979323846 * x;
        return (float)(std::sin(px) / px);
    }

    // in: ch 本が交互に並んだ frames 点 (rate) → 48kHz
    std::vector<float> Resample(const std::vector<float>& in, int ch, int frames, int rate, int* outFrames)
    {
        if (rate == Rate)
        {
            *outFrames = frames;
            return in;
        }
        const int Taps = 24; // 片側
        double step = (double)rate / Rate;
        double cut = step > 1.0 ? 1.0 / step : 1.0; // 下げる時は折り返しを防ぐため帯域を絞る
        int n = (int)((double)frames / step);
        std::vector<float> out((size_t)n * ch);
        for (int i = 0; i < n; i++)
        {
            double pos = i * step;
            int c0 = (int)std::floor(pos);
            for (int c = 0; c < ch; c++)
            {
                double acc = 0, wsum = 0;
                for (int k = c0 - Taps + 1; k <= c0 + Taps; k++)
                {
                    double d = pos - k;
                    double win = 0.5 + 0.5 * std::cos(3.14159265358979323846 * d / (Taps + 1)); // Hann
                    double w = cut * Sinc(d * cut) * win;
                    wsum += w;
                    if (k < 0 || k >= frames) continue;
                    acc += w * in[(size_t)k * ch + c];
                }
                out[(size_t)i * ch + c] = (float)(wsum != 0 ? acc / wsum : 0);
            }
        }
        *outFrames = n;
        return out;
    }

    bool ParseWav(const uint8_t* b, int32_t len, int* ch, int* rate, std::vector<float>* pcm, int* frames)
    {
        if (len < 44 || memcmp(b, "RIFF", 4) != 0 || memcmp(b + 8, "WAVE", 4) != 0) return false;
        int channels = 1, bits = 16, at = 12;
        *rate = 44100;
        while (at + 8 <= len)
        {
            int32_t clen;
            memcpy(&clen, b + at + 4, 4);
            if (clen < 0) return false;
            if (memcmp(b + at, "fmt ", 4) == 0 && at + 24 <= len)
            {
                int16_t c, bt;
                int32_t r;
                memcpy(&c, b + at + 10, 2);
                memcpy(&r, b + at + 12, 4);
                memcpy(&bt, b + at + 22, 2);
                channels = c;
                *rate = r;
                bits = bt;
            }
            else if (memcmp(b + at, "data", 4) == 0)
            {
                if (bits != 16 || channels < 1 || channels > 2 || *rate < 8000 || *rate > 192000) return false;
                int dataLen = clen < len - (at + 8) ? clen : len - (at + 8);
                int n = dataLen / (2 * channels);
                pcm->resize((size_t)n * channels);
                const uint8_t* p = b + at + 8;
                for (size_t i = 0; i < pcm->size(); i++)
                {
                    int16_t s;
                    memcpy(&s, p + i * 2, 2);
                    (*pcm)[i] = s / 32768.0f;
                }
                *ch = channels;
                *frames = n;
                return true;
            }
            at += 8 + clen + (clen & 1);
        }
        return false;
    }

    void Put16(std::vector<uint8_t>& o, uint32_t v) { o.push_back((uint8_t)v); o.push_back((uint8_t)(v >> 8)); }
    void Put32(std::vector<uint8_t>& o, uint32_t v) { Put16(o, v & 0xffff); Put16(o, v >> 16); }
}

// WAV を詰める。bitrate = 1ch あたり。戻り = 書いたバイト数 (0 以下 = 失敗・max が足りない時は要る大きさの負)
MRP_API int32_t mrp_sfx_pack(const uint8_t* wav, int32_t len, int32_t bitrate, uint8_t* out, int32_t max)
{
    if (!wav || len <= 0) return 0;
    int ch = 0, rate = 0, frames = 0;
    std::vector<float> pcm;
    if (!ParseWav(wav, len, &ch, &rate, &pcm, &frames)) return 0;
    int n = 0;
    std::vector<float> s = Resample(pcm, ch, frames, rate, &n);
    int err = 0;
    OpusEncoder* e = opus_encoder_create(Rate, ch, OPUS_APPLICATION_AUDIO, &err);
    if (err != OPUS_OK || !e) return 0;
    opus_encoder_ctl(e, OPUS_SET_BITRATE(bitrate * ch));
    opus_encoder_ctl(e, OPUS_SET_VBR(1));
    opus_encoder_ctl(e, OPUS_SET_COMPLEXITY(10));
    opus_encoder_ctl(e, OPUS_SET_SIGNAL(OPUS_SIGNAL_MUSIC));
    int32_t look = 0;
    opus_encoder_ctl(e, OPUS_GET_LOOKAHEAD(&look));

    std::vector<uint8_t> o;
    o.insert(o.end(), { 'M', 'R', 'P', 'S', 1, (uint8_t)ch });
    Put16(o, (uint32_t)look);
    Put32(o, (uint32_t)n);
    Put32(o, (uint32_t)rate);
    // 遅れの分も出し切るよう、後ろを無音で埋める
    int total = n + look;
    int packets = (total + Frame - 1) / Frame;
    std::vector<float> buf((size_t)Frame * ch);
    uint8_t pkt[4000];
    bool ok = true;
    for (int p = 0; p < packets && ok; p++)
    {
        for (int i = 0; i < Frame; i++)
            for (int c = 0; c < ch; c++)
            {
                int k = p * Frame + i;
                buf[(size_t)i * ch + c] = k < n ? s[(size_t)k * ch + c] : 0.0f;
            }
        int r = opus_encode_float(e, buf.data(), Frame, pkt, (int)sizeof(pkt));
        if (r < 0) { ok = false; break; }
        Put16(o, (uint32_t)r);
        o.insert(o.end(), pkt, pkt + r);
    }
    opus_encoder_destroy(e);
    if (!ok) return 0;
    if ((int32_t)o.size() > max || !out) return -(int32_t)o.size();
    memcpy(out, o.data(), o.size());
    return (int32_t)o.size();
}

// 詰めた物の形。戻り = 点の数 (1ch 分・48kHz)、ch に本数。違う物なら 0
MRP_API int32_t mrp_sfx_info(const uint8_t* pack, int32_t len, int32_t* ch)
{
    if (!pack || len < 16 || memcmp(pack, "MRPS", 4) != 0 || pack[4] != 1) return 0;
    if (ch) *ch = pack[5];
    uint32_t n;
    memcpy(&n, pack + 8, 4);
    return (int32_t)n;
}

// 戻す。out = ch 本が交互に並んだ (点の数 × ch) の float。戻り = 書いた点の数 (1ch 分)。失敗は負
// rate = 戻す細かさ (48000・24000・16000・12000・8000)。高い音の無い長い音は、粗く戻すとメモリが減る
MRP_API int32_t mrp_sfx_unpack_at(const uint8_t* pack, int32_t len, float* out, int32_t maxFrames, int32_t rate)
{
    int32_t ch = 0;
    int32_t n = mrp_sfx_info(pack, len, &ch);
    if (n <= 0 || !out || ch < 1 || ch > 2 || rate <= 0 || Rate % rate != 0) return -1;
    uint16_t look;
    memcpy(&look, pack + 6, 2);
    n /= Rate / rate;
    look = (uint16_t)(look / (Rate / rate));
    int err = 0;
    OpusDecoder* d = opus_decoder_create(rate, ch, &err);
    if (err != OPUS_OK || !d) return -1;
    std::vector<float> tmp((size_t)Frame * 6 * ch);
    int at = 16, skip = look, got = 0;
    while (at + 2 <= len && got < n && got < maxFrames)
    {
        uint16_t pl;
        memcpy(&pl, pack + at, 2);
        at += 2;
        if (at + pl > len) break;
        int r = opus_decode_float(d, pack + at, pl, tmp.data(), Frame * 6, 0);
        at += pl;
        if (r < 0) { opus_decoder_destroy(d); return -1; }
        int from = 0;
        if (skip > 0)
        {
            from = skip < r ? skip : r;
            skip -= from;
        }
        int take = r - from;
        if (take > n - got) take = n - got;
        if (take > maxFrames - got) take = maxFrames - got;
        if (take > 0) memcpy(out + (size_t)got * ch, tmp.data() + (size_t)from * ch, (size_t)take * ch * sizeof(float));
        got += take;
    }
    opus_decoder_destroy(d);
    return got;
}

MRP_API int32_t mrp_sfx_unpack(const uint8_t* pack, int32_t len, float* out, int32_t maxFrames) { return mrp_sfx_unpack_at(pack, len, out, maxFrames, Rate); }
