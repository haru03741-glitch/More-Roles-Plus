// 3D の艦隊戦の光の共通部品 (船・街・車・空の各シェーダが使う)。
// 光線を追わずに、光源が 1 つの点と見なせる物だけを式で解く:
// ・化物の光: 冠の真ん中を点の光源とし、近くの面を照らす (拡散と照り)。
// ・霞の中の散乱: 視線が化物の光の近くを通るほど、霞が光を目へ散らす。視線上の積分は閉じた式 (atan 2 つ) で求まるので、
//   画素ごとに 1 回で済む。手前に建物があれば視線がそこで止まるので、建物の向こうの光の霞は隠れる。
// ・周りの映り込み: 夜の空・地平の街明かり・化物の光の方向を、向きだけの式で返す。粗い面ほど広くぼかす。
// 使う側は _MrpFltSky (rgb = 霞の色・a = 霞む距離) を先に宣言しておく。

float4 _MrpFltBoss;    // xyz = 化物の光の世界の位置・w = 強さ (0 = 化物がいない)
float4 _MrpFltBossCol; // rgb = 光の色・a = 光の届く半径
float4 _MrpFltBossFx;  // x = 霞の散乱の強さ・y = 光の芯の半径・z = 照りの強さ・w = 照らす強さ
float4 _MrpFltSag;     // 化物が力を使う間に電気が吸われる所: xy = 巣の世界の xz・z = 半径・w = 沈みの深さ (0 = 何もない)

// 化物に電気を吸われた明かりの明るさの倍率 (seed = 建物や灯の種)。巣に近いほど深く沈み、蛍光灯のように不揃いにまたたく
float MonsterSag(float2 xz, float seed)
{
    float sg = _MrpFltSag.w * saturate(1.0 - length(xz - _MrpFltSag.xy) / max(_MrpFltSag.z, 1.0));
    float3 q = frac(float3(seed * 0.731, floor(_Time.y * 11.0 + seed * 0.37), seed * 0.173) * 0.1031);
    q += dot(q, q.yzx + 33.33);
    float fl = frac((q.x + q.y) * q.z);
    return 1.0 - sg * (0.4 + 0.6 * step(fl, sg * 0.65));
}

// 化物の光に照らされる量 (反射の割合を掛ける前)。光へ向いた面ほど明るく、裏にも少しだけ回る
float3 BossDiffuse(float3 wp, float3 n)
{
    if (_MrpFltBoss.w <= 0.0) return 0;
    float3 L = _MrpFltBoss.xyz - wp;
    float d2 = dot(L, L);
    float R2 = _MrpFltBossCol.a * _MrpFltBossCol.a;
    float att = R2 / (R2 + d2);
    float ndl = saturate(dot(n, L * rsqrt(d2 + 1e-4)) * 0.85 + 0.15);
    return _MrpFltBossCol.rgb * (_MrpFltBoss.w * _MrpFltBossFx.w * att * ndl);
}

// 化物の光の照り (鏡面)。power = 照りの鋭さ (滑らかな面ほど大きい)。鋭いほど山が高く狭い (光の量は同じ)
float3 BossSpec(float3 wp, float3 n, float3 v, float power)
{
    if (_MrpFltBoss.w <= 0.0) return 0;
    float3 L = _MrpFltBoss.xyz - wp;
    float d2 = dot(L, L);
    float3 l = L * rsqrt(d2 + 1e-4);
    float R2 = _MrpFltBossCol.a * _MrpFltBossCol.a;
    float att = R2 / (R2 + d2);
    float3 h = normalize(l + v);
    float s = pow(saturate(dot(n, h)), power) * (power + 8.0) * 0.04;
    return _MrpFltBossCol.rgb * (_MrpFltBoss.w * _MrpFltBossFx.z * att * s * saturate(dot(n, l) * 4.0));
}

// 霞の中で化物の光が目へ散る量 (カメラから wp までの視線の分)。
// 光からの距離の 2 乗で弱まる光を視線に沿って足すと、視線と光の最短距離 h・光の手前までの長さ b から
// (atan((d - b) / h) - atan(-b / h)) / h になる。光の芯 (y) より内側は芯の距離で止め、無限に明るくしない。
float3 BossScatter(float3 wp)
{
    if (_MrpFltBoss.w <= 0.0) return 0;
    float3 r = wp - _WorldSpaceCameraPos;
    float d = length(r);
    float3 v = r / max(d, 1e-3);
    float3 pc = _MrpFltBoss.xyz - _WorldSpaceCameraPos;
    float b = dot(pc, v);
    float h0 = _MrpFltBossFx.y;
    float h = sqrt(max(dot(pc, pc) - b * b, h0 * h0));
    // 霞は通る間に光を吸うので、光から離れた視線ほど届く量が減る (芯の半径の 2.5 倍ごとに 1/e)
    float I = (atan((d - b) / h) - atan(-b / h)) * (h0 / h) * exp((h0 - h) / (2.5 * h0));
    return _MrpFltBossCol.rgb * (_MrpFltBoss.w * _MrpFltBossFx.x * I);
}

// 周りの映り込み (向き r・粗さ 0..1・映す点 wp)。夜空は暗く、地平は街明かりで赤く明るい帯、下は街の灯の海。
// 化物の光の方向には光の玉と、霞に散った広い明るみ
float3 EnvRefl(float3 r, float rough, float3 wp)
{
    float spread = 1.0 + rough * 5.0;
    float e = r.y;
    float3 fogC = _MrpFltSky.rgb;
    float3 c = lerp(fogC * 0.25, fogC * 0.08, saturate(e * 2.0));
    c += fogC * 1.6 * exp(-abs(e) * 9.0 / spread);
    c += fogC * 1.1 * saturate(-e * 3.0);
    if (_MrpFltBoss.w > 0.0)
    {
        float3 L = _MrpFltBoss.xyz - wp;
        float d2 = dot(L, L);
        float3 l = L * rsqrt(d2 + 1e-4);
        float R2 = _MrpFltBossCol.a * _MrpFltBossCol.a;
        float near = saturate(R2 * 6.0 / (R2 + d2));
        float rl = saturate(dot(r, l));
        float p = lerp(300.0, 10.0, rough);
        c += _MrpFltBossCol.rgb * _MrpFltBoss.w * (pow(rl, p) * (p + 8.0) * 0.004 + pow(rl, 4.0 / spread) * 0.12) * (0.35 + 0.65 * near);
    }
    return c;
}

// 画面の α に書く値: この画素が化物の光より奥 (1) か手前 (0) か。画面の仕上げが、奥の明るさだけを化物の位置から
// 放射に集めて光の筋にする (手前の花びらや建物が光を遮った所が筋の影になる)。芯の半径の幅でなだらかに切り替える
float BossOcc(float3 wp)
{
    if (_MrpFltBoss.w <= 0.0) return 0.0;
    float db = distance(_WorldSpaceCameraPos, _MrpFltBoss.xyz);
    float d = distance(_WorldSpaceCameraPos, wp);
    return saturate((d - db) / _MrpFltBossFx.y + 0.5);
}

// 浅い角度ほど強く映る割合 (Schlick)。f0 = 正面から見た時の割合
float Fresnel(float ndv, float f0)
{
    float m = 1.0 - saturate(ndv);
    float m2 = m * m;
    return f0 + (1.0 - f0) * m2 * m2 * m;
}
