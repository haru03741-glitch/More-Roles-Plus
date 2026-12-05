using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物が力を使う時に周りの街で起きること (どの画面でも技の出来事から同じに決まり、通信は増えない):
//   電気が吸われて巣のまわりの窓と街灯が暗くなり、蛍光灯のようにまたたく (溜めで沈み、柱と段上がりで一番深く落ちる)・
//   化物の光は溜めの間ふっと弱まり、柱が出た瞬間に強く膨らむ。
// 値は巣の位置・半径・沈みの深さを 1 本の全体の値 (_MrpFltSag) にまとめ、変わった時だけ書く
internal static class MonsterFx
{
    private static readonly int SagId = Shader.PropertyToID("_MrpFltSag");
    private const float Radius = 1200f; // 電気が吸われる範囲 (巣の中心から・化物の大きさの倍率を掛ける)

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
        if (_written != 0f) { _written = 0f; _sag.w = 0f; Shader.SetGlobalVector(SagId, _sag); }
    }

    private static float Age(ref float t, float dt, float life)
    {
        if (t < 0f) return -1f;
        t += dt;
        if (t > life) { t = -1f; return -1f; }
        return t;
    }

    // 毎フレーム (3D の場面の間だけ)。wx, wz = 化物の世界の位置 (いなければ found = false)
    internal static void Tick(float dt, bool found, float wx, float wz)
    {
        float s = 0f, dim = 0f, flare = 0f;
        float t = Age(ref _charge, dt, 1.4f);
        if (t >= 0f) { float u = Math.Min(t / 0.45f, 1f) * Math.Clamp((1.4f - t) / 0.4f, 0f, 1f); s = Math.Max(s, 0.7f * u); dim = Math.Max(dim, 0.5f * u); }
        t = Age(ref _beam, dt, 2.6f);
        if (t >= 0f)
        {
            // 出た瞬間に一番深く落ち、柱を吐く間は深いまま揺れ、引くと戻る
            float u = t < 0.12f ? 1f : (t < 1.4f ? 0.8f : 0.8f * (2.6f - t) / 1.2f);
            s = Math.Max(s, u);
            flare = Math.Max(flare, (t < 0.1f ? t / 0.1f : 1f) * Math.Clamp((2.2f - t) / 1.6f, 0f, 1f));
        }
        t = Age(ref _bite, dt, 0.8f);
        if (t >= 0f) s = Math.Max(s, 0.55f * (1f - t / 0.8f));
        t = Age(ref _rage, dt, 3.6f);
        if (t >= 0f) { float u = Math.Min(t / 0.3f, 1f) * Math.Clamp((3.6f - t) / 1.4f, 0f, 1f); s = Math.Max(s, u); flare = Math.Max(flare, 0.6f * u); }
        t = Age(ref _riteCue, dt, 2.6f);
        if (t >= 0f) { float u = Math.Min(t / 1.2f, 1f); s = Math.Max(s, 0.45f * u); dim = Math.Max(dim, 0.3f * u); }
        t = Age(ref _riteHit, dt, 3.0f);
        if (t >= 0f) { float u = Math.Clamp((3.0f - t) / 2.0f, 0f, 1f); s = Math.Max(s, 0.9f * u); flare = Math.Max(flare, 0.7f * u); }

        Light = (1f - dim) * (1f + 0.6f * flare);
        if (!found) s = 0f;
        if (s < 0.01f) s = 0f;
        float r = Radius * Arena.DrawScale(1);
        bool moved = s > 0f && (Math.Abs(wx - _sag.x) > 1f || Math.Abs(wz - _sag.y) > 1f || Math.Abs(r - _sag.z) > 1f);
        if (!moved && Math.Abs(s - _written) < 0.01f && (s == 0f) == (_written == 0f)) return;
        _written = s;
        _sag.x = wx; _sag.y = wz; _sag.z = r; _sag.w = s;
        Shader.SetGlobalVector(SagId, _sag);
    }
}
