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

// 壁で潰れた面 (潰れる船 2 隻 × 6 個 × 2 = (接触点 xyz・横に効く半径) (船体へ押し込む向き xyz・潰れた深さ))。_DentBase = この船の始まり (-1 = 潰れ無し)。
// 壁は平らなので、接触点から押し込む向きに深さ d の面より外へ出ている船体を面まで押し戻す (潰れた所は壁と同じ平らな面になり、
// 輪郭は船体の形で決まる)。押し戻した量に比例して板が座屈したしわと、横へはみ出す分を足す
float4 _MrpFltDents[24];
float _DentBase;
float _MrpFltDetail; // 見た目の細かさ (1 = PC・0 = 描画の余裕が小さい端末: しわの傾きを画素で求めない)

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

// 点 p が潰れた面より外へ出ている量 (横の端へ向かって 0 へ寄せる)。side = 接触点から横へのずれ
float CrushAt(float3 p, float4 c, float4 a, out float3 side)
{
    float3 o = p - c.xyz;
    float s = dot(o, a.xyz);
    side = o - a.xyz * s;
    float wt = 1.0 - smoothstep(0.7, 1.0, length(side) / c.w);
    return max(a.w - s, 0.0) * wt;
}

// 座屈したしわの高さ (押し込む向き・押し戻した量 cr に比例)
float CrushFold(float3 p, float cr, float k)
{
    return (DentNoise(p * 1.7 + k * 7.31) - 0.5) * min(cr, 1.5) * 0.5;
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
        float3 side;
        float cr = CrushAt(p, c, a, side);
        if (cr <= 0.0) continue;
        o += a.xyz * (cr + CrushFold(p, cr, k)) + side * (cr * 0.1 / max(length(side), 0.5));
    }
    return o;
}

// 画素の法線: 潰れた所は壁の面の向き (押し込む向きの逆) へ倒し、しわの傾きを足す (形の座標)。
// crush = 押し戻した量 (塗装が割れて剥げる)・fold = しわの尾根
float3 DentNormal(float3 p, float3 nl, out float crush, out float fold)
{
    crush = 0.0; fold = 0.0;
    if (_DentBase < 0.0) return nl;
    int b = (int)(_DentBase + 0.5);
    float3 n = nl;
    [loop] for (int k = 0; k < 6; k++)
    {
        float4 c = _MrpFltDents[b + k * 2];
        if (c.w < 0.01) continue;
        float4 a = _MrpFltDents[b + k * 2 + 1];
        float3 side;
        float cr = CrushAt(p, c, a, side);
        if (cr <= 0.0) continue;
        float flat = saturate(cr / 0.12);
        float3 wn = -a.xyz;
        // しわの傾き (壁の面の上の 2 方向)
        if (_MrpFltDetail > 0.5)
        {
            float e = 0.08;
            float3 t1 = normalize(cross(wn, abs(wn.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
            float3 t2 = cross(wn, t1);
            float f0 = CrushFold(p, cr, k);
            float g1 = (CrushFold(p + t1 * e, cr, k) - f0) / e, g2 = (CrushFold(p + t2 * e, cr, k) - f0) / e;
            wn = normalize(wn + t1 * g1 + t2 * g2);
        }
        n = normalize(lerp(n, wn, flat));
        crush = max(crush, saturate(cr / 0.6));
        float ridge = 1.0 - smoothstep(0.0, 0.06, abs(DentNoise(p * 1.7 + k * 7.31) - 0.5));
        fold = max(fold, ridge * saturate(cr / 0.4));
    }
    return n;
}
