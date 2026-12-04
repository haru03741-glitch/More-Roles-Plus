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

// ビルにぶつかったへこみ (船ごとに 6 個 × 2 = (形の座標の位置 xyz・半径) (押し込む向き xyz・深さ))。_DentBase = この船の始まり (-1 = 無し)。
// 形は (1 - (r/R)^2)^2 の窪みに、縁ほど強いしわ (板が縮んで波打つ所) と縁の盛り上がりを足した物。頂点を押し込み、画素では同じ式の傾きで陰を付ける
float4 _MrpFltDents[96];
float _DentBase;

float DentHash(float3 p)
{
    p = frac(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return frac((p.x + p.y) * p.z);
}

float DentNoise(float3 p)
{
    float3 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = lerp(DentHash(i), DentHash(i + float3(1, 0, 0)), f.x);
    float b = lerp(DentHash(i + float3(0, 1, 0)), DentHash(i + float3(1, 1, 0)), f.x);
    float c = lerp(DentHash(i + float3(0, 0, 1)), DentHash(i + float3(1, 0, 1)), f.x);
    float d = lerp(DentHash(i + float3(0, 1, 1)), DentHash(i + float3(1, 1, 1)), f.x);
    return lerp(lerp(a, b, f.y), lerp(c, d, f.y), f.z);
}

// へこみ k の押し込みの量 (形の単位)。x = 中心からの距離 / 半径
float DentAmount(float3 p, float4 c, float depth, float k)
{
    float x = distance(p, c.xyz) / c.w;
    if (x >= 1.0) return 0.0;
    float g = 1.0 - x * x;
    float crumple = (DentNoise(p * (3.2 / c.w) + k * 7.31) - 0.5) * 4.0 * x * (1.0 - x);
    // 押しのけられた板が縁で少し盛り上がる (光を受けて輪郭が見える)
    float lip = exp(-((x - 0.88) * (x - 0.88)) / 0.006);
    return depth * (g * g + 0.28 * crumple - 0.16 * lip);
}

float3 DentDisp(float3 p)
{
    float3 o = 0;
    if (_DentBase < 0.0) return o;
    int b = (int)(_DentBase + 0.5);
    [loop] for (int k = 0; k < 6; k++)
    {
        float4 c = _MrpFltDents[b + k * 2];
        if (c.w < 0.01) continue;
        float4 a = _MrpFltDents[b + k * 2 + 1];
        o += a.xyz * DentAmount(p, c, a.w, k);
    }
    return o;
}

// 画素の法線をへこみの傾きで曲げる (形の座標)。stress = 板が伸ばされた強さ (塗装が割れて剥げる所)・fold = しわの尾根
float3 DentNormal(float3 p, float3 nl, out float stress, out float fold)
{
    stress = 0.0; fold = 0.0;
    if (_DentBase < 0.0) return nl;
    int b = (int)(_DentBase + 0.5);
    float3 n = nl;
    [loop] for (int k = 0; k < 6; k++)
    {
        float4 c = _MrpFltDents[b + k * 2];
        if (c.w < 0.01 || distance(p, c.xyz) >= c.w) continue;
        float4 a = _MrpFltDents[b + k * 2 + 1];
        float e = c.w * 0.02;
        float s0 = DentAmount(p, c, a.w, k);
        float3 g = float3(DentAmount(p + float3(e, 0, 0), c, a.w, k), DentAmount(p + float3(0, e, 0), c, a.w, k), DentAmount(p + float3(0, 0, e), c, a.w, k)) - s0;
        g /= e;
        g -= nl * dot(g, nl);
        n -= g * dot(a.xyz, nl);
        float sl = length(g);
        stress = max(stress, smoothstep(0.12, 0.5, sl));
        float x = distance(p, c.xyz) / c.w;
        float ridge = 1.0 - smoothstep(0.0, 0.07, abs(DentNoise(p * (3.2 / c.w) + k * 7.31) - 0.5));
        fold = max(fold, ridge * 4.0 * x * (1.0 - x) * saturate(a.w * 2.0));
    }
    return normalize(n);
}
