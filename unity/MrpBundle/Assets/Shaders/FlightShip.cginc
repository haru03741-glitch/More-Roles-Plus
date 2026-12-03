// 3D の艦隊戦の船の形の動き (動く部品・花びらの震え・化物のかげろうの揺れ)。FlightToon と FlightMirage で同じ物を使う
#include "UnityCG.cginc"
float4 _MrpFltParts[192];
float _PartBase;

float3 QRot(float4 q, float3 v)
{
    float3 t = 2.0 * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

// 花びら (材質 14 + 模様の座標の印 32) の先と縁が細かく震える。表と裏の点が同じ向きに動くので厚みは変わらない。
// 根元は動かず、先と縁ほど大きく (模様の座標 = 横 -1..1・根元 0 → 先 64/128)
float3 Flutter(float3 pos, float4 nrm, float2 uv)
{
    if (abs(floor(nrm.w * 127.0 + 0.5) - 46.0) > 0.5) return pos;
    float wgt = saturate(uv.y * 2.0) * (0.4 + 0.6 * abs(uv.x * 128.0));
    float ph = _Time.y * 3.1 + dot(pos, float3(0.07, 0.05, 0.06));
    pos.z += (sin(ph) * 0.9 + sin(ph * 2.3 + 1.1) * 0.35) * wgt * wgt;
    return pos;
}

// 姿の定まらない化物 (_Mirage > 0): 形の座標でゆっくり流れる低い揺れが、かげろうのように輪郭を波打たせる。
// 揺れは時々強まって通り過ぎる (熱の波が抜けるように)。本体と縁取りに同じ揺れを掛けるので縁は離れない。
// ph をずらすと別の揺れになる (残像は本体と違う揺れ方をする)
float _Mirage;
float3 MirageWarp(float3 pos, float t, float amt, float ph)
{
    float3 q = pos * 0.018;
    float3 w;
    w.x = sin(q.y * 2.1 + t * 1.3 + ph + sin(q.z * 1.7 + t * 0.7) * 1.5);
    w.y = sin(q.z * 1.9 + t * 1.1 + ph * 1.7 + sin(q.x * 2.3 - t * 0.9) * 1.5);
    w.z = sin(q.x * 2.4 + t * 1.5 + ph * 0.6 + sin(q.y * 1.3 + t * 0.6) * 1.5);
    float surge = 0.45 + 0.55 * smoothstep(0.55, 1.0, sin(t * 0.43 - pos.y * 0.012 + ph));
    return pos + w * (amt * surge);
}

// 部品の動きを位置と向き (法線 2 本) に掛ける。返り値 = 部品の大きさ (縁取りの太さにも掛ける)
float ApplyPart(float part, inout float4 pos, inout float3 n1, inout float3 n2)
{
    part = floor(part * 127.0 + 0.5);
    if (part < 0.5 || _PartBase < 0) return 1.0;
    int i = (int)(_PartBase + (part - 1.0) * 2.0 + 0.5);
    float4 q = _MrpFltParts[i];
    float4 t = _MrpFltParts[i + 1];
    pos.xyz = QRot(q, pos.xyz * t.w) + t.xyz;
    n1 = QRot(q, n1);
    n2 = QRot(q, n2);
    return t.w;
}
