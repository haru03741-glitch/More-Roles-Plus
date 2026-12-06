// 3D の艦隊戦の地面の揺れ (見た目だけ・当たりは動かさない)。化物の技で巣から外へ地面を伝わる波と、巣のまわりの震え。
// 地面に付いた物 (街・灯・車) が同じ式でずれるので、建物と路面と車の間に隙間が出ない。式は世界の xz と時刻だけの連続な関数
// (頂点ごとの乱数を使うと面が割れる)。高い物ほど上が大きく揺れる (建物が根元から揺さぶられる)。
// 波は地表を伝わる波のように、縦と外向きの横が楕円を描いて回り、前線の後ろ 700 ほどで減っていく。

float4 _MrpFltQuake;  // xy = 巣の世界の xz・z = 波の前線の半径・w = 前線の揺れの強さ (世界の単位・0 = 波なし)
float4 _MrpFltQuake2; // x = 巣のまわりの震えの強さ・y = 震えの届く半径・z = 揺らさない巣の半径 (化物の根元と巣に置いた物が浮かない)

// h = 地面からの高さ
float3 QuakeOffset(float3 wp, float h)
{
    if (_MrpFltQuake.w <= 0.0 && _MrpFltQuake2.x <= 0.0) return float3(0, 0, 0);
    float2 rel = wp.xz - _MrpFltQuake.xy;
    float dist = length(rel) + 1e-3;
    float2 radial = rel / dist;
    float t = _Time.y;
    // 前線の波: 届いた所から後ろへ減っていく。巣から離れるほど弱い
    float behind = _MrpFltQuake.z - dist;
    float a1 = _MrpFltQuake.w * saturate(behind / 80.0) * exp(-max(behind, 0.0) / 700.0) / (1.0 + dist / 4000.0);
    float ph = t * 16.3 - dist * 0.011;
    float v = a1 * cos(ph);
    float r = a1 * sin(ph);
    // 巣のまわりの震え: 細かく不規則に (2 つの周期を重ねる)。場所による違いは 1500 ほどの長い波だけにして、
    // 1 つの建物や塔はまとまって揺れる (短い波にすると鉄骨が曲がって見える)
    float a2 = _MrpFltQuake2.x * saturate(1.0 - dist / max(_MrpFltQuake2.y, 1.0));
    v += a2 * (0.6 * sin(t * 71.0 + dist * 0.004) + 0.4 * sin(t * 43.0 - dist * 0.003));
    r += a2 * (0.6 * sin(t * 59.0 + dist * 0.0035 + 1.7) + 0.4 * sin(t * 37.0 + 0.9));
    // 巣の中 (化物の根元・大技の根と幕・焼け跡) は動かさず、縁から 250 で揺れへつなぐ
    float nest = saturate((dist - _MrpFltQuake2.z) / 250.0);
    v *= nest; r *= nest;
    // 横のずれは高さで大きくなる (路面はほぼ縦だけ・高い棟の上は大きく振れる)
    float sway = 0.25 + 1.6 * saturate(h / 180.0);
    return float3(radial.x * r * sway, v * 0.5, radial.y * r * sway);
}
