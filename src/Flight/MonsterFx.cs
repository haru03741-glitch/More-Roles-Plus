using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物が力を使う時に街で起きること (どの画面でも技の出来事から同じに決まり、通信は増えない):
//   電気が化物へ吸われ、巣から外へ停電の前線が走って窓・街灯・看板が消えていく。前線のすぐ先では電圧が跳ねて明かりが一瞬
//   強まり、前線の帯の中で不揃いにまたたいて落ちる。柱と段上がりと大技では前線が数秒かけて街の端まで走り切り、端に届いてから
//   しばらく真っ暗なまま (空と霞の照り返しも落ちる)、区画ごとにばらばらに点き直す。化物の光は溜めの間ふっと弱まり、柱が出た瞬間に強く膨らむ。
// 技ごとに前線を 1 本ずつ持ち (前の前線は自分の時計で戻り続ける)、暗い間に次の技が出ても街が点き直さない。
// シェーダへは「一番外まで届いた前線」と「一番深い前線」の 2 本を全体の値 (_MrpFltSag・_MrpFltSag2) で渡し、明かりは 2 本の暗い方に従う。
// 前線の位置と強さは C++ (FlightNative.Sag) にも渡し、前線の建物の屋上から化物へ走る放電と、変電設備の閃光を出す
internal static class MonsterFx
{
    private static readonly int SagId = Shader.PropertyToID("_MrpFltSag");
    private static readonly int Sag2Id = Shader.PropertyToID("_MrpFltSag2");
    private const float Edge = 7200f;       // 巣から街の端 (角) までの距離。前線がここへ届いてから暗いままの秒を数える
    private const float CityReach = 6000f;  // 前線がここまで届くと街全体の空と霞も暗くなり切る (近くの窓が先に消えて見えるよう、空は遅れて落とす)
    private const float ArcReach = 2600f;   // 屋上から化物へ放電が走るのは前線がここより内の間 (それより先は変電設備の閃光だけ)

    // 前線 1 本: 年齢・始まりの半径・速さ (0 = 広がらない)・深さ・端に届いてから暗いままの秒・戻る秒
    private struct Wave { public float T, R0, Speed, Depth, Hold, Restore; public byte Kind; }
    private const byte KCharge = 1, KCue = 2, KSpread = 3;
    private static readonly Wave[] _w = new Wave[6];
    private static int _wn;

    private static Vector4 _sag, _sag2;
    private static float _written = -1f, _written2 = -1f;

    // 光の強さの倍率 (化物の光に掛ける)
    internal static float Light = 1f;
    // 画面の外から回り込む眩しさ (0..1): 溜めで高まり、柱・段上がり・大技の瞬間に強く光る
    internal static float Glare;
    // C++ へ渡す値: 放電の出る前線の半径と強さ (0..1)・溜めの強さ (0..1)・閃光の出る前線の半径と強さ (0..1)
    internal static float ArcR, Arc, Charge, Flash, FlashR;

    private static float _flare, _dim, _flareT = -1f;
    private static readonly float[] _front = new float[6];

    // 広がっている停電の前線が、巣から dist の所を今通っているか (席の船の電気も一瞬吸われる)
    internal static bool FrontAt(float dist)
    {
        for (int k = 0; k < _wn; k++)
            if (_front[k] >= 0f && Math.Abs(_front[k] - dist) < 240f) return true;
        return false;
    }

    private static void Add(byte kind, float r0, float speed, float depth, float hold, float restore)
    {
        int i = _wn;
        if (_wn >= _w.Length)
        {
            // 一番古い前線を捨てる
            i = 0;
            for (int k = 1; k < _wn; k++) if (_w[k].T > _w[i].T) i = k;
        }
        else _wn++;
        _w[i] = new Wave { T = 0f, R0 = r0, Speed = speed, Depth = depth, Hold = hold, Restore = restore, Kind = kind };
        _front[i] = -1f;
    }

    // 溜め (と大技の予告) の前線を取り除き、その半径を返す (続く技の前線がそこから広がる)
    private static float TakeCharge(byte kind)
    {
        float r = 0f;
        for (int k = _wn - 1; k >= 0; k--)
        {
            if (_w[k].Kind != kind) continue;
            r = Math.Max(r, ChargeR(_w[k]));
            _w[k] = _w[--_wn];
        }
        return r;
    }

    private static float ChargeR(in Wave w) => w.Kind == KCharge ? 1500f * w.T : 2500f * Math.Min(w.T / 1.2f, 1f);

    internal static void OnAbyss(int kind)
    {
        if (kind > 0) MournPhotos.Sway(kind == 2 ? 0.7f : 1f);
        MonsterQuake.OnAbyss(kind);
        MonsterWeather.OnAbyss(kind);
        switch (kind)
        {
            case 0: TakeCharge(KCharge); Add(KCharge, 0f, 0f, 1f, 0f, 0f); break;
            case 1:
            {
                // 柱: 前線が巣から 1 秒に 1000 ずつ街の端まで走り、端に届いてから 3.5 秒は真っ暗なまま、5 秒かけて区画ごとに点き直す
                float r = Math.Max(TakeCharge(KCharge), 600f);
                Add(KSpread, r, 1000f, 1f, 3.5f, 5f);
                _flareT = 0f;
                break;
            }
            // 噛む: 巣のまわりだけ深く沈む
            case 2: Add(KSpread, 900f, 0f, 0.75f, 0.3f, 1.4f); break;
            // 段が上がる: 巣から街の端まで吸い尽くす
            case 3: Add(KSpread, 0f, 1300f, 1f, 4f, 5f); _flareT = 0f; break;
        }
    }

    // 映像: 化物が吠える。技が出た時と同じ衝撃波・突風・雲の放電と体の光を出す (停電は映像の台本が別に持つ)
    internal static void CineRoar(int kind)
    {
        if (kind < 0 || kind > 3) return;
        if (kind > 0) MournPhotos.Sway(kind == 2 ? 0.7f : 1f);
        MonsterQuake.OnAbyss(kind);
        MonsterWeather.OnAbyss(kind);
        if (kind is 1 or 3) _flareT = 0f;
    }

    // 化物になった人が初めて吠える: 衝撃波と突風に、街の灯を呑んですぐに返す停電の前線を足す
    internal static void Wake()
    {
        CineRoar(3);
        Add(KSpread, 0f, 1300f, 1f, 0.3f, 2.5f);
    }

    // 映像: 巣から広がる停電の前線を 1 本だけにする (始まってから age 秒たった所から)。地響きと天気は動かさない
    internal static void CineFront(float age, float r0, float speed, float hold, float restore)
    {
        _wn = 0;
        Add(KSpread, r0, speed, 1f, hold, restore);
        _w[0].T = Math.Max(age, 0f);
    }

    // 映像: 広がっていた停電を、前線が r まで届いた所で止めて、restore 秒で街じゅうの灯を一気に戻す
    internal static void CineFrontEnd(float age, float r, float restore)
    {
        _wn = 0;
        if (age >= restore) return;
        Add(KSpread, r, 0f, 1f, 0f, Math.Max(restore, 0.01f));
        _w[0].T = Math.Max(age, 0f);
    }

    // 映像を前線の始まる前へ戻した: 前線を消す
    internal static void CineFrontOff() => _wn = 0;

    // 大技: cue 0 = 予告の始まり・それ以外 = 技が出た瞬間
    internal static void OnRite(int cue)
    {
        MonsterQuake.OnRite(cue);
        MonsterWeather.OnRite(cue, Rites.Kind);
        if (cue == 0) { TakeCharge(KCue); Add(KCue, 0f, 0f, 0.7f, 0f, 0f); }
        else
        {
            float r = TakeCharge(KCue);
            Add(KSpread, r, 1300f, 1f, 3.5f, 5f);
            _flareT = 0f;
        }
    }

    internal static void Reset()
    {
        MonsterQuake.Reset();
        _wn = 0;
        _flareT = -1f;
        Light = 1f;
        Glare = 0f;
        ArcR = Arc = Charge = Flash = FlashR = 0f;
        FlightCity.MonsterDark = 0f;
        if (_written != 0f || _written2 != 0f)
        {
            _written = _written2 = 0f;
            _sag.w = 0f; _sag2.y = 0f;
            Shader.SetGlobalVector(SagId, _sag);
            Shader.SetGlobalVector(Sag2Id, _sag2);
        }
    }

    // 前線の今の半径と深さ。false = 終わった
    private static bool Eval(ref Wave w, float dt, out float r, out float d, out bool spreading)
    {
        w.T += dt;
        float t = w.T;
        spreading = false;
        if (w.Kind == KCharge)
        {
            // 溜め: 巣のまわりから吸われ始める (柱が出るまでの 0.4 秒で 600 ほど)。柱が出なければ引いていく
            r = ChargeR(w);
            d = Math.Min(t / 0.12f, 1f) * Math.Clamp((1.4f - t) / 0.4f, 0f, 1f);
            spreading = true;
            return t < 1.4f;
        }
        if (w.Kind == KCue)
        {
            float u = Math.Min(t / 1.2f, 1f);
            r = ChargeR(w);
            d = w.Depth * u;
            spreading = u < 1f;
            return t < 2.6f;
        }
        r = Math.Min(w.R0 + w.Speed * t, 20000f);
        float edgeT = w.Speed > 0f ? Math.Max(0f, (Edge - w.R0) / w.Speed) : 0f;
        spreading = w.Speed > 0f && t < edgeT;
        float back = t - edgeT - w.Hold;
        d = back <= 0f ? w.Depth : w.Depth * (1f - back / w.Restore);
        return d > 0f;
    }

    // 毎フレーム (3D の場面の間だけ)。wx, wz = 化物の世界の位置 (いなければ found = false)
    internal static void Tick(float dt, bool found, float wx, float wz)
    {
        float rA = 0f, dA = 0f, rB = 0f, dB = 0f, city = 0f, charge = 0f, arcR = 0f, arc = 0f, flash = 0f, flashR = 0f;
        int a = -1;
        Span<float> rs = stackalloc float[6], ds = stackalloc float[6];
        for (int k = 0; k < _wn; k++)
        {
            if (!Eval(ref _w[k], dt, out float r, out float d, out bool spreading))
            {
                _w[k] = _w[--_wn];
                k--;
                continue;
            }
            rs[k] = r; ds[k] = d;
            _front[k] = spreading && _w[k].Kind == KSpread && d > 0.5f ? r : -1f;
            float cover = Math.Clamp(r / CityReach, 0f, 1f);
            city = Math.Max(city, d * cover * cover * (3f - 2f * cover));
            if (_w[k].Kind == KCharge) charge = Math.Max(charge, d);
            else if (_w[k].Kind == KCue) charge = Math.Max(charge, 0.7f * d);
            if (spreading && d > 0.5f && _w[k].Kind == KSpread)
            {
                // 広がっている前線: 放電は内の間だけ・閃光は端まで
                if (r < ArcReach) { arc = 1f; arcR = Math.Max(arcR, r); }
                flash = 1f;
                flashR = Math.Max(flashR, r);
            }
            // 1 本目 = 一番外まで届いた前線
            if (d > 0.01f && (a < 0 || r > rA)) { a = k; rA = r; dA = d; }
        }
        // 2 本目 = 残りのうち一番深い前線 (戻っている外の前線の内側で、新しい前線が深く沈めている所)
        for (int k = 0; k < _wn; k++)
            if (k != a && ds[k] > dB) { dB = ds[k]; rB = rs[k]; }

        // 化物の光: 溜めで弱まり、柱・段上がり・大技の瞬間に膨らむ
        _dim = 0.5f * charge;
        float flare = 0f;
        if (_flareT >= 0f)
        {
            float t = _flareT += dt;
            flare = (t < 0.1f ? t / 0.1f : 1f) * Math.Clamp((2.2f - t) / 1.6f, 0f, 1f);
            if (t > 2.2f) _flareT = -1f;
        }
        _flare = flare;
        Light = (1f - _dim) * (1f + 0.6f * _flare);
        Glare = found ? Math.Max(0.55f * charge, _flare) : 0f;

        if (!found) { dA = dB = 0f; city = 0f; charge = arc = flash = 0f; }
        if (dA < 0.01f) { dA = 0f; rA = 0f; }
        if (dB < 0.01f) { dB = 0f; rB = 0f; }
        ArcR = arcR; Arc = arc; Charge = charge; Flash = flash; FlashR = flashR;
        FlightCity.MonsterDark = city;

        bool moved = dA > 0f && (Math.Abs(wx - _sag.x) > 1f || Math.Abs(wz - _sag.y) > 1f || Math.Abs(rA - _sag.z) > 1f);
        if (moved || Math.Abs(dA - _written) >= 0.01f || (dA == 0f) != (_written == 0f))
        {
            _written = dA;
            _sag.x = wx; _sag.y = wz; _sag.z = rA; _sag.w = dA;
            Shader.SetGlobalVector(SagId, _sag);
        }
        bool moved2 = dB > 0f && Math.Abs(rB - _sag2.x) > 1f;
        if (moved2 || Math.Abs(dB - _written2) >= 0.01f || (dB == 0f) != (_written2 == 0f))
        {
            _written2 = dB;
            _sag2.x = rB; _sag2.y = dB;
            Shader.SetGlobalVector(Sag2Id, _sag2);
        }
    }
}
