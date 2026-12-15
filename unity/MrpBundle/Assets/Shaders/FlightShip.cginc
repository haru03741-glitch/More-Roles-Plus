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

// 張った布 (_Cloth.x > 0): 形の z を表裏の向きとして、大きくゆっくりした波と細かい波が布の面を渡っていく。
// _Cloth = 揺れの大きさ (形の単位)・波の細かさ (1 で波長がおよそ 3700・小さい布ほど大きく)・留めた辺 (形の x = 0) から揺れ切るまでの距離・速さ。
// 表・裏・縁の点が同じだけ動くので厚みは変わらない。留めた辺は動かず、離れるほど大きく揺れる。
// 法線も波の傾きへ倒す (光の当たり方でうねりが見える)
float4 _Cloth;
void ClothSway(inout float3 pos, inout float3 n1, inout float3 n2)
{
    float t = _Time.y * _Cloth.w, k = _Cloth.y;
    float2 q = pos.xy * k;
    float a1 = q.x * 0.0017 + q.y * 0.0008 - t * 0.50;
    float a2 = q.x * 0.0041 - q.y * 0.0026 + t * 0.85 + 1.7;
    float a3 = q.y * 0.0090 + q.x * 0.0015 - t * 1.40 + 0.6;
    float w = smoothstep(_Cloth.z * 0.136, _Cloth.z, abs(pos.x)) * _Cloth.x;
    pos.z += w * (0.57 * sin(a1) + 0.30 * sin(a2) + 0.13 * sin(a3));
    float2 g = w * k * float2(0.57 * 0.0017 * cos(a1) + 0.30 * 0.0041 * cos(a2) + 0.13 * 0.0015 * cos(a3),
                              0.57 * 0.0008 * cos(a1) - 0.30 * 0.0026 * cos(a2) + 0.13 * 0.0090 * cos(a3));
    float l1 = length(n1), l2 = length(n2);
    n1 = normalize(n1 - float3(g, 0) * n1.z + 1e-6) * l1;
    n2 = normalize(n2 - float3(g, 0) * n2.z + 1e-6) * l2;
}

// 焼け落ちていく布 (_ClothBurn.z > 0): 布の面 (形の x・y) の上で、点 (0, _ClothBurn.x) から半径 _ClothBurn.y までが焼け落ちている。
// 縁から幅 _ClothBurn.z の帯は縦の糸に裂けてほつれ (糸の束ごとに進みが違う)、縁に近いほど糸が間引かれて熾火の色に光る。
// 返す値が負の所は描かない。glow = 熾火の強さ 0..1
float4 _ClothBurn;
float ClothBurnCut(float3 lp, out float glow)
{
    float r = length(float2(lp.x, lp.y - _ClothBurn.x));
    float bundle = frac(sin(floor(lp.x / 14.0) * 12.9898) * 43758.5453);
    float thread = frac(sin(floor(lp.x / 3.5) * 78.233) * 43758.5453);
    float edge = r - _ClothBurn.y - bundle * _ClothBurn.z * 0.8;
    float k = saturate(edge / _ClothBurn.z);
    glow = (1.0 - k) * (1.0 - k) * (0.75 + 0.25 * sin(_Time.y * 31.0 + bundle * 40.0));
    return min(edge, k * 1.25 - thread);
}

// 液から固まってできる布 (_ClothPour.w > 0): 縞ごとに 4 本の筋が上から垂れ、太って繋がり、下から固まって布になる。
// _ClothPour = 垂れ始めてからの秒・固まり始める秒・垂れ始める高さ (形の縦)・1 なら液の間。
// 垂れた所だけを描く (返す値が負の所は描かない)。thick = 液の厚み 0..1 (筋の真ん中ほど厚い)
float4 _ClothPour;
float PourHash(float n) { return frac(sin(n * 12.9898 + 4.1) * 43758.5453); }
float PourField(float2 p, float side, float late, out float thick)
{
    float cell = floor(abs(p.x) / 170.0);
    float u = abs(p.x) - (cell + 0.5) * 170.0;
    // 左右の半分が鏡写しに見えないように、側ごとに別の縞として散らす
    float k = cell + (side > 0.0 ? 0.0 : 211.0);
    float best = 1000.0, t = _ClothPour.x;
    float lag = 0.75 * PourHash(k * 1.9 + 2.0) + late;
    [unroll] for (int j = 0; j < 4; j++)
    {
        float r = PourHash(k * 3.7 + j * 17.3), a = max(t - lag - 0.55 * r, 0.0);
        // 粘るので、先は伸びては溜まりながら落ちる
        float tip = _ClothPour.z - (900.0 + 700.0 * PourHash(k * 5.1 + j * 3.3)) * a * a * 0.62 - 620.0 * a - 70.0 * sin(a * 5.0 + r * 6.28) * saturate(a);
        float up = p.y - tip, above = max(up, 0.0);
        float x0 = (j - 1.5) * 42.0 + 28.0 * (PourHash(k * 2.3 + j * 7.9) - 0.5) + 9.0 * sin(p.y * 0.011 + j * 2.1 + k) * exp(-above / 900.0);
        float w = 5.0 + 6.0 * PourHash(k + j * 5.0) + 52.0 * smoothstep(60.0, 1900.0, up) + 3.0 * sin(p.y * 0.03 - t * 3.0 + j) * exp(-above / 800.0);
        float q = (up - 22.0) / 26.0;
        float d = up > 0.0 ? abs(u - x0) - w - 15.0 * exp(-q * q) : length(float2(u - x0, up));
        // 近い筋は粘って繋がる
        float m = saturate(0.5 + (best - d) / 32.0);
        best = lerp(best, d, m) - 16.0 * m * (1.0 - m);
    }
    best = max(best, abs(u) - 85.0);
    float e = 1.0 - saturate(-best / 34.0);
    thick = sqrt(saturate(1.0 - e * e));
    return -best;
}
// 固まり具合 0..1: 縞ごとに少しずつずれながら、下から上へ上がっていく
float PourSet(float2 p)
{
    float line_ = -_ClothPour.z + (_ClothPour.x - _ClothPour.y) * 4200.0 + 520.0 * (PourHash(floor(abs(p.x) / 170.0) * 9.1) - 0.5);
    return smoothstep(0.0, 620.0, line_ - p.y);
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

// 化物の大技 (弔いの儀)。_RiteAct = 狙いの世界の位置 xyz・w = 種類 × 100 + 始まってからの秒 (0 = 無し)。
// 時間割と寸法は C# の Rites と同じ値 (形は全員の画面で種類・狙い・秒だけから決まる)
float4 _RiteAct;
// 鯨幕が棟に掛かるための屋上の高さの地図 (r = 世界の高さ・棟の周りを少しふくらませてなだらかにした物)。
// Rect = 地図の世界の xz の始まり・1/幅・1/奥行き (z <= 0 = 地図が無い)
sampler2D _MrpCityTop;
float4 _MrpCityTopRect;
// 鯨幕を押す自分の船 (世界の位置・w = 半径・0 で押さない)
float4 _MrpRiteShip;
float RoofAt(float2 xz)
{
    if (_MrpCityTopRect.z <= 0.0) return -1e5;
    float2 uv = (xz - _MrpCityTopRect.xy) * _MrpCityTopRect.zw;
    if (uv.x < 0.0 || uv.y < 0.0 || uv.x > 1.0 || uv.y > 1.0) return -1e5;
    return tex2Dlod(_MrpCityTop, float4(uv, 0, 0)).r;
}
// 球 (真ん中 c・半径 r) の中へ入った点を外へ押し出す (縁ではそのまま・奥ほど強く押して、布が球のまわりへ寄る)
float3 PushOut(float3 p, float3 c, float r)
{
    float3 d = p - c;
    float l = length(d);
    if (l >= r || l < 1e-3) return p;
    float u = l / r;
    return c + d * ((r + (l - r) * u * u) / l);
}
#define RITE_ROOTS 1.0
#define RITE_CURTAIN 2.0
#define RITE_ENCOFFIN 3.0
#define RITE_PROCESSION 4.0
#define ROOT_CRAWL 2.2
#define ROOT_RISE 0.35
#define ROOT_HOLD 1.3
#define ROOT_FALL 1.0
#define ROOT_OVER 220.0
#define CUR_FALL 1.6
#define CUR_CLOSE 4.0
#define CUR_HOLD 0.8
#define CUR_LIFT 1.2
#define CUR_HALF0 560.0
#define CUR_HALF1 170.0
#define CUR_OVER 260.0
#define CF_GATHER 2.0
#define CF_CLOSE 1.8
#define CF_SEAL 0.7
#define CF_RETURN 1.6
#define CF_HALF0 700.0
#define CF_HALF1 330.0
#define CF_HALFH 130.0
#define CF_SCALE 2.2
#define PRO_FORM 1.8
#define PRO_CHARGE 2.6
#define PRO_RETURN 1.8
#define PRO_GAP 140.0
#define PRO_WIDE 90.0
#define PRO_OVER 900.0
#define PRO_RISE 300.0
#define PRO_SCALE 1.2
#define NEST_EDGE 520.0

float RiteKind() { return floor(_RiteAct.w / 100.0 + 0.001); }
float RiteT() { return _RiteAct.w - RiteKind() * 100.0; }
float Smooth01(float u) { u = saturate(u); return u * u * (3.0 - 2.0 * u); }

// 狙いの四角の向き: U = 化物から狙いへの水平の向き・V = その横
void RiteFrame(float3 org, out float3 U, out float3 V)
{
    float2 d = _RiteAct.xz - org.xz;
    float l = length(d);
    d = l > 1e-3 ? d / l : float2(0, 1);
    U = float3(d.x, 0, d.y);
    V = float3(-d.y, 0, d.x);
}

// 納棺と葬列の棺の場所 (化物の中心 org からの場面の単位)。w = 儀の形へ寄る重み (0 = 普段の編隊)・sk = 大きさの倍率・lid = 蓋の開き (度)
void RiteCoffin(float k, float3 org, out float3 P, out float3 L, out float3 N, out float w, out float sk, out float lid)
{
    P = 0; L = float3(1, 0, 0); N = float3(0, 1, 0); w = 0; sk = 1; lid = 0;
    float kind = RiteKind(), t = RiteT();
    if (kind < RITE_ENCOFFIN - 0.5) return;
    float3 U, V;
    RiteFrame(org, U, V);
    float3 T = _RiteAct.xyz - org;
    float stag = 0.6 * frac(k * 0.618034);
    if (kind < RITE_ENCOFFIN + 0.5)
    {
        // 狙いの四方に立つ棺 (蓋を内へ)・上に寝かせた蓋の棺 8 基。寄って隙間を閉じ、蓋の棺が下りて封じる
        float te = CF_GATHER + CF_CLOSE + CF_SEAL;
        w = Smooth01((t - stag) / (CF_GATHER - 0.6)) * (1.0 - Smooth01((t - te) / CF_RETURN));
        float c = Smooth01((t - CF_GATHER) / CF_CLOSE);
        float h = lerp(CF_HALF0, CF_HALF1, c);
        if (k < 35.5)
        {
            float wl = floor(k / 9.0), i = k - wl * 9.0;
            float along = (i - 4.0) * (2.0 * h / 9.0);
            float3 nw = wl < 0.5 ? U : (wl < 1.5 ? -U : (wl < 2.5 ? V : -V));
            float3 aw = wl < 1.5 ? V : U;
            P = T + nw * h + aw * along;
            L = float3(0, 1, 0); N = -nw;
        }
        else
        {
            float m = k - 36.0, row = floor(m / 4.0), cc = m - row * 4.0;
            P = T + U * ((row - 0.5) * 2.0 * 125.0 * h / CF_HALF1) + V * ((cc - 1.5) * 82.0 * h / CF_HALF1)
                + float3(0, CF_HALFH + 500.0 * (1.0 - c), 0);
            L = U; N = float3(0, -1, 0);
        }
        // 揺れながら寄り、封じた後は動かない
        P.y += 8.0 * sin(t * 2.3 + k * 1.3) * (1.0 - c);
        sk = CF_SCALE;
        lid = t < te - CF_SEAL ? 55.0 * (1.0 - Smooth01((t - (te - CF_SEAL - 0.35)) / 0.35)) : 0.0;
    }
    else
    {
        // 葬列: 化物の上から狙いを通って一列に行進する (頭を進む向きへ・蓋は上)
        float3 s0 = float3(0, PRO_RISE, 0);
        float3 d = T - s0;
        float Ld = max(length(d), 1e-3);
        d /= Ld;
        float u = Smooth01((t - PRO_FORM) / PRO_CHARGE);
        float run = (Ld + PRO_OVER) * u;
        w = Smooth01((t - stag) / (PRO_FORM - 0.6)) * (1.0 - Smooth01((t - PRO_FORM - PRO_CHARGE) / PRO_RETURN));
        // 2 列で並ぶ (棺の長さより間を空ける)
        float3 sd = normalize(cross(float3(0, 1, 0), d) + float3(1e-4, 0, 0));
        P = s0 + d * (run - PRO_GAP * floor(k / 2.0)) + sd * ((fmod(k, 2.0) - 0.5) * PRO_WIDE) + float3(0, 10.0 * sin(t * 3.0 + k * 0.7), 0);
        L = d; N = normalize(float3(0, 1, 0) - d * d.y + 1e-4);
        sk = PRO_SCALE;
    }
}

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
void CoffinPlace(float k, float t, float e, float3 fwd, float3 org, out float3 P, out float3 L, out float3 N, out float rw, out float rsk, out float rlid)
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
    // 大技 (納棺・葬列) の間は儀の形へ寄る
    float3 Pr, Lr, Nr;
    RiteCoffin(k, org, Pr, Lr, Nr, rw, rsk, rlid);
    if (rw > 0.0)
    {
        P = lerp(P, Pr, rw);
        L = normalize(lerp(L, Lr, rw) + 1e-4);
        N = normalize(lerp(N, Nr, rw) - L * dot(lerp(N, Nr, rw), L) + 1e-4);
    }
    rsk = lerp(1.0, rsk, rw);
}

void ApplyRiteProp(float pid, float4 c0, float4 c1, inout float3 pos, inout float3 n1, inout float3 n2);

void ApplyCoffin(float part, float2 uv, float4 nrm, float4 c0, float4 c1, float4 c2, inout float3 pos, inout float3 n1, inout float3 n2)
{
    if (!IsCoffin(part)) return;
    float pid = floor(part * 127.0 + 0.5);
    if (pid > COF_PART_BASE + 0.5) { ApplyRiteProp(pid, c0, c1, pos, n1, n2); return; }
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
    float3 org = mul(unity_ObjectToWorld, float4(0, 0, 0, 1)).xyz;
    float sc = length(unity_ObjectToWorld._m00_m10_m20);
    float3 fwd = normalize(unity_ObjectToWorld._m02_m12_m22);
    float3 P, L, N;
    float rw, rsk, rlid;
    CoffinPlace(k, t, e, fwd, org, P, L, N, rw, rsk, rlid);
    // 技で揃って蓋を開ける (大技の間は儀の開き)
    if (sub > 0.5)
    {
        float3 hinge = nn * (COF_H * 0.5 * s) + wy * ((COF_W * 0.5 + 2.5) * s);
        float th = radians(lerp(e * 35.0, rlid, rw));
        r = hinge + PlaneRot(r - hinge, nn, wy, th);
        n1 = PlaneRot(n1, nn, wy, th); n2 = PlaneRot(n2, nn, wy, th);
    }
    // 棺の向きの座標 (頭・横・蓋) → 場面の向き
    float3 q = float3(dot(r, lx), dot(r, wy), dot(r, nn));
    float3 a1 = float3(dot(n1, lx), dot(n1, wy), dot(n1, nn)), a2 = float3(dot(n2, lx), dot(n2, wy), dot(n2, nn));
    float3 W = cross(L, N);
    float3 cw = org + P;
    // カメラの近くの棺は脇へ (棺ごと動かす)。大技で狙いへ寄る棺はよけない (閉じ込める形が崩れる)
    float3 dc = cw - _WorldSpaceCameraPos;
    float dd = length(dc);
    cw += dc / max(dd, 1e-3) * max(COF_CAM_CLEAR - dd, 0.0) * (1.0 - rw);
    float3 wp = cw + (L * q.x + W * q.y + N * q.z) * (sc * rsk);
    pos = mul(unity_WorldToObject, float4(wp, 1)).xyz;
    float l1 = length(n1), l2 = length(n2);
    n1 = normalize(mul((float3x3)unity_WorldToObject, L * a1.x + W * a1.y + N * a1.z) + 1e-6) * l1;
    n2 = normalize(mul((float3x3)unity_WorldToObject, L * a2.x + W * a2.y + N * a2.z) + 1e-6) * l2;
}

// 大技の根・幕・白菊・割れた舗装 (別の形 rite.mrpm・巣の地面に置いた描き手)。形の座標は軸に沿って作ってあり、
// c0 = 物の基準の点 (根は付け根の狙いからのずれ・幕は上の辺の真ん中)・c1.w = 物の番号 / 127。種類の違う儀の間は 1 点に潰して描かない
#define RP_ROOT 65.0
#define RP_CURTAIN 66.0
#define RP_FLOWER 67.0
#define RP_SLAB 68.0
#define RP_FLOWERS 40.0
#define RP_SLABS 36.0
void ApplyRiteProp(float pid, float4 c0, float4 c1, inout float3 pos, inout float3 n1, inout float3 n2)
{
    float kind = RiteKind(), t = RiteT();
    float idx = floor(c1.w * 127.0 + 0.5);
    float3 org = mul(unity_ObjectToWorld, float4(0, 0, 0, 1)).xyz; // 巣の真ん中の地面
    float3 T = _RiteAct.xyz;
    float3 U, V;
    RiteFrame(org, U, V);
    float3 r = pos - c0.xyz;
    float3 wp = float3(0, -1e5, 0);
    float3 m1 = n1, m2 = n2;
    float g = org.y;
    if (pid < RP_ROOT + 0.5)
    {
        // 根の束: 地の下から突き上がり、先は束の真ん中へ寄る・ゆっくり身をよじる・戻る時は地へ沈む
        float u = (t - ROOT_CRAWL) / ROOT_RISE;
        float e = u < 1.0 ? 1.0 - (1.0 - saturate(u)) * (1.0 - saturate(u)) : 1.0;
        float tf = t - ROOT_CRAWL - ROOT_RISE - ROOT_HOLD;
        if (tf > 0.0) e *= 1.0 - Smooth01(tf / ROOT_FALL);
        if (kind > RITE_ROOTS - 0.5 && kind < RITE_ROOTS + 0.5 && e > 0.001)
        {
            float Hf = T.y - g + ROOT_OVER + 40.0 * frac(idx * 0.37);
            float3 A = float3(T.x + c0.x, g, T.z + c0.z);
            float3 B = float3(T.x + c0.x * 0.35, g + Hf, T.z + c0.z * 0.35);
            float3 D = B - A;
            float Ld = length(D);
            D /= Ld;
            // 形の (x, 上, z) をそのまま (X, D, Z) へ (向きを裏返さない並び: X = D × z・Z = X × D)
            float3 X = normalize(cross(D, float3(0, 0, 1)));
            float3 Z = cross(X, D);
            float s = r.y / 1000.0;
            // 断面をよじる (付け根ほど遅く)
            float tw = s * 2.2 + t * (0.5 + 0.2 * idx) + idx;
            float ct = cos(tw), st = sin(tw);
            float2 cs = float2(r.x * ct - r.z * st, r.x * st + r.z * ct);
            // 弓なりの曲がりと、突き上がった勢いの震え
            float3 bow = X * (sin(s * 3.1416) * (70.0 + 50.0 * sin(idx * 2.1))) + Z * (sin(s * 6.0 + t * 1.7 + idx) * 24.0 * s);
            wp = A + D * (s * Ld - (1.0 - e) * Ld * 1.05) + bow + X * cs.x + Z * cs.y;
            // 根の肉はカメラの中へ入らない (カメラのまわりへ寄る)
            wp = PushOut(wp, _WorldSpaceCameraPos, 40.0);
            float2 a1 = float2(n1.x * ct - n1.z * st, n1.x * st + n1.z * ct), a2 = float2(n2.x * ct - n2.z * st, n2.x * st + n2.z * ct);
            m1 = X * a1.x + D * n1.y + Z * a1.y;
            m2 = X * a2.x + D * n2.y + Z * a2.y;
        }
    }
    else if (pid < RP_CURTAIN + 0.5)
    {
        // 鯨幕: 狙いの四方に上から垂れ、四角が狭まる。裾ほど大きく波打つ
        if (kind > RITE_CURTAIN - 0.5 && kind < RITE_CURTAIN + 0.5)
        {
            float drop = Smooth01(t / CUR_FALL) * (1.0 - Smooth01((t - CUR_FALL - CUR_CLOSE - CUR_HOLD) / CUR_LIFT));
            float c = Smooth01((t - CUR_FALL) / CUR_CLOSE);
            float h = lerp(CUR_HALF0, CUR_HALF1, c);
            float top = T.y + CUR_OVER;
            float Hc = max(top - g, 1.0) * drop;
            float3 nw = idx < 0.5 ? U : (idx < 1.5 ? -U : (idx < 2.5 ? V : -V));
            // 形の (x, 上, z) = (aw, 上, nw) が裏返らない向き (aw = 上 × nw)
            float3 aw = float3(nw.z, 0, -nw.x);
            float a = r.x / 500.0 * (h + 30.0);
            float dep = saturate(-r.y / 1000.0);
            float ph = a * 0.011 + t * 1.4 + idx * 1.9;
            // 波は裾ほど大きい・閉じる間は内へはらむ
            float wav = (sin(ph) * 22.0 + sin(ph * 2.3 - t * 0.7) * 8.0) * (0.25 + dep) - 40.0 * dep * sin(c * 3.1416);
            float dw = (cos(ph) * 22.0 * 0.011 + cos(ph * 2.3 - t * 0.7) * 8.0 * 0.0253) * (0.25 + dep);
            wp = float3(T.x, top, T.z) + nw * (h + wav + r.z) + aw * a + float3(0, r.y / 1000.0 * Hc, 0);
            // 布は棟を突き抜けない: 屋上より低い所は屋上に掛かり、縁から垂れ下がる。船とカメラに触れた所は押されてたわむ
            wp.y = max(wp.y, RoofAt(wp.xz) + 3.0);
            if (_MrpRiteShip.w > 0.0) wp = PushOut(wp, _MrpRiteShip.xyz, _MrpRiteShip.w);
            wp = PushOut(wp, _WorldSpaceCameraPos, 32.0);
            float3 nn = normalize(nw - aw * dw);
            // 形の座標の法線 (z = 幕の表裏) を幕の向きへ
            m1 = aw * n1.x + float3(0, 1, 0) * n1.y + nn * n1.z;
            m2 = aw * n2.x + float3(0, 1, 0) * n2.y + nn * n2.z;
        }
    }
    else if (kind > RITE_ROOTS - 0.5 && kind < RITE_ROOTS + 0.5)
    {
        // 地の下を這う根の道: 巣の縁から狙いの真下へ。先が通ると舗装が割れて持ち上がり、少し遅れて白菊が咲く。儀の終わりに沈み・しおれる
        float n = pid < RP_FLOWER + 0.5 ? RP_FLOWERS : RP_SLABS;
        float sj = (idx + 0.5) / n;
        float3 S0 = float3(org.x, g, org.z) + U * NEST_EDGE;
        float3 S1 = float3(T.x, g, T.z);
        float f = t / ROOT_CRAWL;
        float tf = t - ROOT_CRAWL - ROOT_RISE - ROOT_HOLD;
        float fade = 1.0 - Smooth01(tf / ROOT_FALL);
        float3 Dp = S1 - S0;
        float3 Up = normalize(float3(Dp.x, 0, Dp.z) + float3(1e-4, 0, 0));
        float3 Vp = float3(Up.z, 0, -Up.x); // 上 × 道の向き (形の x・裏返らない並び)
        float3 at = S0 + Dp * sj + Vp * c0.x;
        float3 lr = float3(r.x, r.y, r.z);
        float sc = 1.0, lift = 0.0;
        if (pid < RP_FLOWER + 0.5) sc = Smooth01((f - sj - 0.04) * 9.0) * fade;
        else { float u = saturate((f - sj) * RP_SLABS * 0.5); lift = (u - 1.0) * 60.0 - (1.0 - fade) * 70.0; sc = u > 0.0 ? 1.0 : 0.0; }
        // 棟の下を通る所は、割れた舗装も白菊も出さない (棟の床や壁から生えて突き抜けない)
        if (RoofAt(at.xz) > g + 6.0) sc = 0.0;
        if (sc > 0.001)
        {
            // 道の向きに回す (形の x = 道の横・z = 道の先)
            wp = at + (Vp * lr.x + Up * lr.z) * sc + float3(0, lr.y * sc + lift, 0);
            m1 = Vp * n1.x + float3(0, 1, 0) * n1.y + Up * n1.z;
            m2 = Vp * n2.x + float3(0, 1, 0) * n2.y + Up * n2.z;
        }
    }
    pos = mul(unity_WorldToObject, float4(wp, 1)).xyz;
    float l1 = length(n1), l2 = length(n2);
    n1 = normalize(mul((float3x3)unity_WorldToObject, m1) + 1e-6) * l1;
    n2 = normalize(mul((float3x3)unity_WorldToObject, m2) + 1e-6) * l2;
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

// 化物の花のしなり。部品が動いた後の花の空間ごと曲げるので、重なった花びらや上に付いた遺影も一緒に動き、互いに刺さらない。
// 付け根の輪 (半径 48) から先へ一定の曲がりで反らす。先の角 (ラジアン) = 全体の反り x (正 = 背の側へ・負 = 顔の側へ)
// + 左右の差 y (形の右が顔の側へ・左が背の側へ) + 上下の差 z。w = 花を一周しながら先へ走る波の大きさ。
// 幹の通る真下と、花より後ろの飾りは曲げない
float4 _MrpBloom;
#define BLOOM_R0 48.0
#define BLOOM_L 175.0
void BloomBend(inout float3 pos, inout float3 n1, inout float3 n2)
{
    if (_Mirage <= 0 || dot(abs(_MrpBloom), 1.0) < 1e-4) return;
    float r = length(pos.xy);
    float s = r - BLOOM_R0;
    if (s <= 0.0 || s > 420.0) return;
    float2 d = pos.xy / r;
    float w = smoothstep(-0.92, -0.35, d.y) * smoothstep(-150.0, -60.0, pos.z);
    if (w <= 0.0) return;
    float th = atan2(d.y, d.x), t = _Time.y;
    float f = (_MrpBloom.x * (1.0 + 0.20 * sin(2.0 * th + t * 0.9) + 0.14 * sin(3.0 * th - t * 1.3)) - _MrpBloom.y * d.x - _MrpBloom.z * d.y)
        + _MrpBloom.w * sin(3.0 * th - t * 5.2) + 0.45 * _MrpBloom.w * sin(5.0 * th + t * 8.1 - s * 0.02);
    f = clamp(f * w, -1.05, 2.0);
    if (abs(f) < 1e-3) return;
    float k = f / BLOOM_L, a = k * min(s, BLOOM_L);
    float sa, ca;
    sincos(a, sa, ca);
    float over = max(s - BLOOM_L, 0.0);
    float rr = BLOOM_R0 + sa / k + over * ca + pos.z * sa;
    float zz = -(1.0 - ca) / k - over * sa + pos.z * ca;
    pos = float3(d * rr, zz);
    float a1 = dot(n1.xy, d), a2 = dot(n2.xy, d);
    n1 = float3(n1.xy + d * (a1 * ca + n1.z * sa - a1), n1.z * ca - a1 * sa);
    n2 = float3(n2.xy + d * (a2 * ca + n2.z * sa - a2), n2.z * ca - a2 * sa);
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
