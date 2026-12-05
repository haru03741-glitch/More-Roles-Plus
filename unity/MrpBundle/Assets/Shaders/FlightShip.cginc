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

// 化物の上に浮かぶ棺の編隊 (部品の番号 COF_PART_BASE)。棺ごとの値は頂点に入っている:
// c0 (TEXCOORD3) = 形の上の棺の中心 xyz・大きさ / c1 (TEXCOORD4) = 頭の向き xyz・棺の番号 / 127 / c2 (TEXCOORD5) = 蓋の向き xyz。
// 部品の配列 (48 で満杯) も uniform も使わない (頂点の uniform は GLES の保証 256 に近い)。技の高まり _Rite (0..1・船ごと) だけを受ける。
// 棺の中の部分 (0 = 身・1 = 蓋) と布の印は、模様の座標を持たない面の座標 y (部分 × 2 + 布) に入る。
// 編隊は化物の向きに付かず、巣の真上の場面の軸で組む (化物の位置だけを追う)。同じ大きさの棺が、
// 安置の棚 (4 列 × 11 段) → 巨大な棺の骨組み (稜に沿って並ぶ) → 墓標の柱 (六角の 7 段) を 20 秒ごとに組み替え、
// 組み替えは棺ごとに出だしをずらして外へ膨らむ道を通る。技が出ると全部の棺が技の向きへ蓋を向け、揃って蓋を開ける。
// 見ている人のカメラの近くの棺は脇へよける (化物の人のカメラは化物の後ろの上にあり、下を向くと編隊の高さへ上がる)
#define COF_PART_BASE 64.0
#define COF_L 120.0
#define COF_W 38.0
#define COF_H 28.0
#define COF_LID_TOP 18.8
#define COF_N 44.0
#define COF_CYCLE 20.0
#define COF_HOLD 14.0
#define COF_CAM_CLEAR 420.0
float _Rite;

float3 PlaneRot(float3 r, float3 a, float3 b, float ang)
{
    float u = dot(r, a), v = dot(r, b);
    float c = cos(ang), s = sin(ang);
    return r + a * (u * c - v * s - u) + b * (u * s + v * c - v);
}

bool IsCoffin(float part) { return floor(part * 127.0 + 0.5) > COF_PART_BASE - 0.5; }

// 棺の向きの 3 本 (8 ビットに詰めた向きを直交に戻す)。wy = 横 (Blender で組んだ n × lx を Unity の軸へ入れ替えた物)
void CoffinFrame(float4 c1, float4 c2, out float3 lx, out float3 nn, out float3 wy)
{
    nn = normalize(c2.xyz);
    lx = normalize(c1.xyz - nn * dot(c1.xyz, nn));
    wy = cross(lx, nn);
}

// 編隊 f の席 j の場所 (化物の中心からの場面の単位・回す前)・頭の向き L・蓋の向き N
void CoffinSlot(float f, float j, out float3 P, out float3 L, out float3 N)
{
    if (f < 0.5)
    {
        // 安置の棚: 寝かせた棺を横に 4 列・上へ 11 段に積む (平らな格子は横から見ると 1 本の線になった)
        float r = floor(j / 4.0), c = j - r * 4.0;
        P = float3((c - 1.5) * 130.0, 760.0 + r * 52.0, 0);
        L = float3(1, 0, 0); N = float3(0, 1, 0);
    }
    else if (f < 1.5)
    {
        // 巨大な棺の骨組み (1000 × 230 × 300): 長い稜 4 本に 8 基ずつ・短い稜 4 本に 2 基ずつ・縦の稜 4 本に 1 基ずつ立てる。蓋は外へ
        if (j < 31.5)
        {
            float e = floor(j / 8.0), i = j - e * 8.0;
            float sy = fmod(e, 2.0) < 0.5 ? -1.0 : 1.0, sz = e < 1.5 ? -1.0 : 1.0;
            P = float3((i - 3.5) * 118.0, 1000.0 + sy * 115.0, sz * 150.0);
            L = float3(1, 0, 0); N = normalize(float3(0, sy, sz));
        }
        else if (j < 39.5)
        {
            float m = j - 32.0, e = floor(m / 2.0), i = m - e * 2.0;
            float sx = fmod(e, 2.0) < 0.5 ? -1.0 : 1.0, sy = e < 1.5 ? -1.0 : 1.0;
            P = float3(sx * 500.0, 1000.0 + sy * 115.0, (i - 0.5) * 144.0);
            L = float3(0, 0, 1); N = normalize(float3(sx, sy, 0));
        }
        else
        {
            float m = j - 40.0;
            float sx = fmod(m, 2.0) < 0.5 ? -1.0 : 1.0, sz = m < 1.5 ? -1.0 : 1.0;
            P = float3(sx * 500.0, 1000.0, sz * 150.0);
            L = float3(0, 1, 0); N = normalize(float3(sx, 0, sz));
        }
    }
    else
    {
        // 墓標の柱: 六角に 6 基を立てて 7 段・上に 2 基を寝かせて蓋をする。蓋は外へ
        if (j < 41.5)
        {
            float tier = floor(j / 6.0), a = (j - tier * 6.0) * 1.0472;
            P = float3(cos(a) * 76.0, 700.0 + tier * 125.0, sin(a) * 76.0);
            L = float3(0, 1, 0); N = float3(cos(a), 0, sin(a));
        }
        else
        {
            P = float3(0, 700.0 + 7.0 * 125.0 - 40.0, (j - 42.5) * 46.0);
            L = float3(1, 0, 0); N = float3(0, 1, 0);
        }
    }
}

// 棺 k の今の場所 P (化物の中心からの場面の単位)・頭の向き L・蓋の向き N
void CoffinPlace(float k, float t, float e, float3 fwd, out float3 P, out float3 L, out float3 N)
{
    float tau = fmod(t, COF_CYCLE * 3.0);
    float idx = floor(tau / COF_CYCLE), loc = tau - idx * COF_CYCLE;
    float fa = idx, fb = fmod(idx + 1.0, 3.0);
    // 組み替えの出だしは棺ごとに 0〜2.5 秒ずらし、3.5 秒で渡る
    float u = loc < COF_HOLD ? 0.0 : saturate((loc - COF_HOLD - 2.5 * frac(k * 0.618034)) / 3.5);
    u = u * u * (3.0 - 2.0 * u);
    // 席の割り当ては編隊ごとに入れ替える (隣の棺が隣の席へ行かない)
    float3 Pa, La, Na, Pb, Lb, Nb;
    CoffinSlot(fa, fmod(k * (fa < 0.5 ? 1.0 : (fa < 1.5 ? 7.0 : 13.0)), COF_N), Pa, La, Na);
    CoffinSlot(fb, fmod(k * (fb < 0.5 ? 1.0 : (fb < 1.5 ? 7.0 : 13.0)), COF_N), Pb, Lb, Nb);
    // 編隊ごとにゆっくり回す (向きと速さを変える)
    float ra = t * (fa < 0.5 ? 0.05 : (fa < 1.5 ? -0.04 : 0.07)), rb = t * (fb < 0.5 ? 0.05 : (fb < 1.5 ? -0.04 : 0.07));
    Pa = PlaneRot(Pa, float3(1, 0, 0), float3(0, 0, 1), ra); La = PlaneRot(La, float3(1, 0, 0), float3(0, 0, 1), ra); Na = PlaneRot(Na, float3(1, 0, 0), float3(0, 0, 1), ra);
    Pb = PlaneRot(Pb, float3(1, 0, 0), float3(0, 0, 1), rb); Lb = PlaneRot(Lb, float3(1, 0, 0), float3(0, 0, 1), rb); Nb = PlaneRot(Nb, float3(1, 0, 0), float3(0, 0, 1), rb);
    P = lerp(Pa, Pb, u);
    // 渡る間は外と上へ膨らむ道を通る (棺どうしが真ん中ですれ違わない)
    float bul = sin(u * 3.1416);
    P += normalize(float3(P.x, 0, P.z) + float3(1e-3, 0, 0)) * (160.0 * bul) + float3(0, 70.0 * bul, 0);
    L = lerp(La, Lb, u); N = lerp(Na, Nb, u);
    // 渡る途中で向きが打ち消し合う時のため、少し頭を上げる
    L = normalize(L + float3(0, 0.15 * bul, 0) + 1e-4);
    N = normalize(N - L * dot(N, L) + 1e-4);
    // 技: 編隊ごと 1.25 倍に開き、全部の棺が技の向きへ蓋を向ける
    float hc = 1000.0;
    P = float3(P.x * (1.0 + 0.25 * e), hc + (P.y - hc) * (1.0 + 0.25 * e), P.z * (1.0 + 0.25 * e));
    N = normalize(lerp(N, fwd, e) + 1e-4);
    float3 Lu = float3(0, 1, 0) - fwd * fwd.y;
    L = normalize(lerp(L, Lu, e) - N * dot(lerp(L, Lu, e), N) + 1e-4);
    // ごくわずかに浮き沈みする
    P.y += 4.0 * sin(t * 0.8 + k * 1.7);
}

void ApplyCoffin(float part, float2 uv, float4 nrm, float4 c0, float4 c1, float4 c2, inout float3 pos, inout float3 n1, inout float3 n2)
{
    if (!IsCoffin(part)) return;
    float sub = 1, cloth = 0;
    if (floor(nrm.w * 127.0 + 0.5) < 31.5)
    {
        float code = floor(uv.y * 128.0 + 0.5);
        cloth = fmod(code, 2.0);
        sub = floor(code / 2.0 + 0.01);
    }
    float3 lx, nn, wy;
    CoffinFrame(c1, c2, lx, nn, wy);
    float s = c0.w, t = _Time.y, k = floor(c1.w * 127.0 + 0.5);
    float e = saturate(_Rite);
    e = e * e * (3.0 - 2.0 * e);
    float3 r = pos - c0.xyz;
    // 棺掛けの裾がかすかに揺れる (内へは入らない)
    if (cloth > 0.5)
    {
        float hang = saturate((COF_LID_TOP * s - dot(r, nn)) / ((COF_H + 4.0) * s));
        float side = dot(r, wy) >= 0 ? 1.0 : -1.0;
        r += wy * (side * hang * s * (0.6 + 0.6 * sin(t * 1.3 + dot(r, lx) * 0.1 / s + k)) * (1.0 + 2.0 * e));
    }
    // 技で揃って蓋を開ける
    if (sub > 0.5)
    {
        float3 hinge = nn * (COF_H * 0.5 * s) + wy * ((COF_W * 0.5 + 2.5) * s);
        float th = radians(e * 35.0);
        r = hinge + PlaneRot(r - hinge, nn, wy, th);
        n1 = PlaneRot(n1, nn, wy, th); n2 = PlaneRot(n2, nn, wy, th);
    }
    // 棺の向きの座標 (頭・横・蓋) → 場面の向き
    float3 q = float3(dot(r, lx), dot(r, wy), dot(r, nn));
    float3 a1 = float3(dot(n1, lx), dot(n1, wy), dot(n1, nn)), a2 = float3(dot(n2, lx), dot(n2, wy), dot(n2, nn));
    float3 org = mul(unity_ObjectToWorld, float4(0, 0, 0, 1)).xyz;
    float sc = length(unity_ObjectToWorld._m00_m10_m20);
    float3 fwd = normalize(unity_ObjectToWorld._m02_m12_m22);
    float3 P, L, N;
    CoffinPlace(k, t, e, fwd, P, L, N);
    float3 W = cross(L, N);
    float3 cw = org + P;
    // カメラの近くの棺は脇へ (棺ごと動かす)
    float3 dc = cw - _WorldSpaceCameraPos;
    float dd = length(dc);
    cw += dc / max(dd, 1e-3) * max(COF_CAM_CLEAR - dd, 0.0);
    float3 wp = cw + (L * q.x + W * q.y + N * q.z) * sc;
    pos = mul(unity_WorldToObject, float4(wp, 1)).xyz;
    float l1 = length(n1), l2 = length(n2);
    n1 = normalize(mul((float3x3)unity_WorldToObject, L * a1.x + W * a1.y + N * a1.z) + 1e-6) * l1;
    n2 = normalize(mul((float3x3)unity_WorldToObject, L * a2.x + W * a2.y + N * a2.z) + 1e-6) * l2;
}

// 部品の動きを位置と向き (法線 2 本) に掛ける。返り値 = 部品の大きさ (縁取りの太さにも掛ける)
float ApplyPart(float part, inout float4 pos, inout float3 n1, inout float3 n2)
{
    part = floor(part * 127.0 + 0.5);
    if (part < 0.5 || part > COF_PART_BASE - 0.5 || _PartBase < 0) return 1.0;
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
