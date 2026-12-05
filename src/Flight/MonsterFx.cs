using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物が力を使う時に街で起きること (どの画面でも技の出来事から同じに決まり、通信は増えない):
//   電気が化物へ吸われ、巣から外へ停電の前線が走って窓・街灯・看板が消えていく。溜めで巣のまわりが消え、柱と段上がりと
//   大技では前線が街の端まで走り切って街じゅうが真っ暗になる (空と霞の照り返しも落ちる)。吸い尽くした後しばらく暗いまま、
//   建物ごとにばらばらにまたたきながら点き直す。化物の光は溜めの間ふっと弱まり、柱が出た瞬間に強く膨らむ。
// 値は巣の位置・前線の半径・吸う深さを 1 本の全体の値 (_MrpFltSag) にまとめ、変わった時だけ書く。街全体の暗さは FlightCity へ渡す
internal static class MonsterFx
{
    private static readonly int SagId = Shader.PropertyToID("_MrpFltSag");
    private const float Front = 9000f;   // 吸い尽くす時の前線の速さ (毎秒・街の端まで 1 秒あまり)
    private const float CityReach = 4000f; // 前線がここまで届くと街全体の空と霞も暗くなり切る

    // 各出来事からの秒 (< 0 = 起きていない)
    private static float _charge = -1f, _beam = -1f, _bite = -1f, _rage = -1f, _riteCue = -1f, _riteHit = -1f;
    private static Vector4 _sag;
    private static float _written = -1f;

    // 光の強さの倍率 (化物の光に掛ける)
    internal static float Light = 1f;

    internal static void OnAbyss(int kind)
    {
        switch (kind)
        {
            case 0: _charge = 0f; break;
            case 1: _beam = 0f; _charge = -1f; break;
            case 2: _bite = 0f; break;
            case 3: _rage = 0f; break;
        }
    }

    // 大技: cue 0 = 予告の始まり・それ以外 = 技が出た瞬間
    internal static void OnRite(int cue)
    {
        if (cue == 0) _riteCue = 0f;
        else { _riteHit = 0f; _riteCue = -1f; }
    }

    internal static void Reset()
    {
        _charge = _beam = _bite = _rage = _riteCue = _riteHit = -1f;
        Light = 1f;
        FlightCity.MonsterDark = 0f;
        if (_written != 0f) { _written = 0f; _sag.w = 0f; Shader.SetGlobalVector(SagId, _sag); }
    }

    private static float Age(ref float t, float dt, float life)
    {
        if (t < 0f) return -1f;
        t += dt;
        if (t > life) { t = -1f; return -1f; }
        return t;
    }

    private static float _r, _d;
    private static void Take(float r, float d)
    {
        if (d <= 0f) return;
        if (d > _d) _d = d;
        if (r > _r) _r = r;
    }

    // 毎フレーム (3D の場面の間だけ)。wx, wz = 化物の世界の位置 (いなければ found = false)
    internal static void Tick(float dt, bool found, float wx, float wz)
    {
        float dim = 0f, flare = 0f;
        _r = 0f; _d = 0f;
        float t = Age(ref _charge, dt, 1.4f);
        if (t >= 0f)
        {
            // 溜め: 巣のまわりから吸われ始める (柱が出るまでの 0.4 秒で 600 ほど)
            float u = Math.Min(t / 0.12f, 1f) * Math.Clamp((1.4f - t) / 0.4f, 0f, 1f);
            Take(1500f * t, u);
            dim = Math.Max(dim, 0.5f * u);
        }
        t = Age(ref _beam, dt, 6.4f);
        if (t >= 0f)
        {
            // 柱: 前線が街の端まで走り切り、3.4 秒は真っ暗なまま、3 秒かけてばらばらに点き直す
            Take(600f + Front * t, t < 3.4f ? 1f : 1f - (t - 3.4f) / 3f);
            flare = Math.Max(flare, (t < 0.1f ? t / 0.1f : 1f) * Math.Clamp((2.2f - t) / 1.6f, 0f, 1f));
        }
        t = Age(ref _bite, dt, 1.2f);
        if (t >= 0f) Take(900f, 0.6f * (1f - t / 1.2f));
        t = Age(ref _rage, dt, 6.6f);
        if (t >= 0f)
        {
            Take(Front * 0.6f * t, t < 3.6f ? 1f : 1f - (t - 3.6f) / 3f);
            flare = Math.Max(flare, 0.6f * Math.Min(t / 0.3f, 1f) * Math.Clamp((3.6f - t) / 1.4f, 0f, 1f));
        }
        t = Age(ref _riteCue, dt, 2.6f);
        if (t >= 0f) { float u = Math.Min(t / 1.2f, 1f); Take(2500f * u, 0.7f * u); dim = Math.Max(dim, 0.3f * u); }
        t = Age(ref _riteHit, dt, 4.6f);
        if (t >= 0f)
        {
            Take(Front * t, t < 1.6f ? 1f : 1f - (t - 1.6f) / 3f);
            flare = Math.Max(flare, 0.7f * Math.Clamp((3.0f - t) / 2.0f, 0f, 1f));
        }

        Light = (1f - dim) * (1f + 0.6f * flare);
        float s = found ? _d : 0f;
        if (s < 0.01f) s = 0f;
        float r = s > 0f ? Math.Min(_r, 20000f) : 0f;
        // 街全体の暗さ (空と霞・壁の照り返し): 前線が街の中ほどまで届いた割合と深さ
        float cover = Math.Clamp(r / CityReach, 0f, 1f);
        FlightCity.MonsterDark = s * cover * cover * (3f - 2f * cover);
        bool moved = s > 0f && (Math.Abs(wx - _sag.x) > 1f || Math.Abs(wz - _sag.y) > 1f || Math.Abs(r - _sag.z) > 1f);
        if (!moved && Math.Abs(s - _written) < 0.01f && (s == 0f) == (_written == 0f)) return;
        _written = s;
        _sag.x = wx; _sag.y = wz; _sag.z = r; _sag.w = s;
        Shader.SetGlobalVector(SagId, _sag);
    }
}
