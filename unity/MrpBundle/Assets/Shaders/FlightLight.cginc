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
float4 _MrpFltSag;     // 化物が電気を吸う所 (一番外まで届いた前線): xy = 巣の世界の xz・z = 停電の前線の半径・w = 吸う深さ (0 = 何もない・1 = 前線の内側が全部消える)
float4 _MrpFltSag2;    // 2 本目の前線 (外の前線が戻っている内側で、新しい前線が深く沈めている所): x = 半径・y = 深さ

float4 _MrpFltGaze;    // 花が見開いた目の光: xyz = 目の世界の位置・w = 強さ (0 = 閉じている)
float4 _MrpFltGazeDir; // xy = 見ている向き (世界の xz・長さ 1)・z = 光の縁の cos・w = 届く距離
float4 _MrpFltHush;    // 船の気配: xy = 真ん中の世界の xz・z = 半径 (0 = 無し)・w = 灯りが揺らぐ深さ

float SagHash(float3 q)
{
    q = frac(q * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

// 1 本の前線での明るさの倍率。dist = 巣からの距離・h1 = 前線の届くずれ・tol = 耐える深さ (建物と区画で決まる)・fl = またたきの乱数。
// 前線のすぐ先では電圧が跳ねて一瞬明るくなり、前線の帯の中で暗くなりながら不揃いにまたたいて落ちる
float SagLayer(float dist, float r, float d, float h1, float tol, float fl)
{
    if (d <= 0.0) return 1.0;
    float f = (r - dist) / 260.0 + (h1 - 0.5) * 0.9;
    if (f <= -0.6) return 1.0;
    float x = (d - tol) / 0.12;
    if (x <= 0.0) return 1.0;
    if (f < 0.0)
    {
        // 前線の手前: 跳ねた電圧で明るくなりながら細かく揺らぐ
        float u = (f + 0.6) / 0.6;
        return 1.0 + saturate(x) * u * u * (0.9 + 0.9 * fl);
    }
    // 前線の帯の中と内側: 帯の中ほど暗く、点いている割合が減る。深さが耐える深さに近い建物は内側でもまたたき続ける
    float k = min(saturate(f), saturate(x));
    if (k >= 1.0) return 0.0;
    return step(0.3 + 0.65 * k, fl) * (1.0 - 0.6 * k);
}

// 気配のある所の灯りは、電圧が落ち着かずに不揃いに沈み、時々ぱっと明るく跳ねる (外の縁へ向かって薄れる)
float HushFlicker(float2 xz, float seed)
{
    if (_MrpFltHush.z <= 0.0) return 1.0;
    float d = length(xz - _MrpFltHush.xy) / _MrpFltHush.z;
    if (d >= 1.0) return 1.0;
    float t = _Time.y * 5.0 + SagHash(float3(seed * 0.37, seed * 0.71, 3.1)) * 9.0;
    float a = SagHash(float3(floor(t), seed * 0.53, 1.7)), b = SagHash(float3(floor(t) + 1.0, seed * 0.53, 1.7));
    float f = lerp(a, b, frac(t));
    float k = _MrpFltHush.w * smoothstep(1.0, 0.8, d);
    return max(0.0, 1.0 - k * smoothstep(0.35, 0.65, f)) + k * 3.5 * smoothstep(0.86, 0.97, f);
}

// 花の目の光: 見ている向きの扇の中を、低い所まで赤く照らす。扇の縁は少し明るい (光の幕の切れ目)。
// 間の棟で遮られる所は面の向きだけで暗くする (目へ向いた壁・屋根・路面が照る)
// 気配のある所の地面と壁は、そこだけ赤い息づかいのように明るくなったり沈んだりする (輪郭はぼけていて、線は引かない)
float3 HushGlow(float3 wp)
{
    if (_MrpFltHush.z <= 0.0) return 0;
    float d = length(wp.xz - _MrpFltHush.xy) / _MrpFltHush.z;
    if (d >= 1.0) return 0;
    float beat = 0.5 + 0.5 * sin(_Time.y * 2.6);
    return float3(1.0, 0.16, 0.1) * (_MrpFltHush.w * smoothstep(1.0, 0.55, d) * (0.5 + 3.0 * beat * beat));
}

// 扇の中のどこか: x = 扇に入っている割合・y = 真ん中ほど 1・z = 縁の明るみ・w = 目からの水平の距離
float4 GazeFan(float3 wp)
{
    float2 r = wp.xz - _MrpFltGaze.xz;
    float h = length(r) + 1e-3;
    float c = dot(r / h, _MrpFltGazeDir.xy);
    float e = _MrpFltGazeDir.z;
    return float4(smoothstep(e - 0.012, e + 0.012, c), smoothstep(e, 1.0, c), 1.0 - smoothstep(e + 0.004, e + 0.03, c), h);
}
// 強い光ほど真ん中が白く焼ける (気配の赤い明るみと見分けられる)
float3 GazeColor(float core) { return lerp(float3(1.0, 0.13, 0.09), float3(1.0, 0.60, 0.40), saturate(core * 1.4) * saturate(_MrpFltGaze.w / 14.0)); }

float3 GazeLight(float3 wp, float3 n)
{
    float3 hush = HushGlow(wp);
    if (_MrpFltGaze.w <= 0.0) return hush;
    float4 g = GazeFan(wp);
    if (g.x <= 0.0) return hush;
    float att = saturate(1.0 - g.w / _MrpFltGazeDir.w);
    float ndl = saturate(dot(n, normalize(_MrpFltGaze.xyz - wp)) * 0.8 + 0.2);
    // 目のすぐ前 (花の体) は照らさない
    return hush + GazeColor(g.y) * (_MrpFltGaze.w * g.x * (1.0 + 1.1 * g.z) * ndl * (0.35 + 0.65 * att) * smoothstep(60.0, 220.0, g.w) * (1.0 - 0.9 * smoothstep(1900.0, 3900.0, g.w)));
}

// 光の通り道の霞が明るむ分。街の端の手前で闇に溶かす (空まで掛けると、扇の縁が空に四角く切れて見える)
float3 GazeHaze(float3 wp)
{
    float w = _MrpFltGaze.w - 3.0; // 目を閉じている間の薄い光では霞まない (その間は計算もしない)
    if (w <= 0.0) return 0;
    float4 g = GazeFan(wp);
    if (g.x <= 0.0) return 0;
    float up = (wp.y - _MrpFltGaze.y) / g.w;
    return GazeColor(g.y * 0.6) * (w * 0.015 * g.x * (1.0 + 0.8 * g.z) * (1.0 - smoothstep(-0.12, -0.03, up)) * (1.0 - exp(-g.w / 1100.0)) * (1.0 - smoothstep(1500.0, 3700.0, g.w)));
}

// 化物に電気を吸われた明かりの明るさの倍率 (seed = 建物や灯の種)。前線が届いた建物から消える。
// 耐える深さは区画 (約 650 の升) と建物で決まるので、戻る時は区画ごとにまとまって、その中でばらばらに点き直す
float MonsterSag(float2 xz, float seed)
{
    float hush = HushFlicker(xz, seed);
    if (_MrpFltSag.w <= 0.0 && _MrpFltSag2.y <= 0.0) return hush;
    float h1 = SagHash(float3(seed * 0.731, seed * 0.173, seed * 0.419));
    float h2 = SagHash(float3(seed * 0.291, seed * 0.613, seed * 0.157));
    float hd = SagHash(float3(floor(xz / 650.0), 7.7));
    float tol = 0.05 + 0.8 * lerp(h2, hd, 0.65);
    float fl = SagHash(float3(seed * 0.537, floor(_Time.y * 13.0 + seed * 0.37), seed * 0.291));
    float dist = length(xz - _MrpFltSag.xy);
    return hush * min(SagLayer(dist, _MrpFltSag.z, _MrpFltSag.w, h1, tol, fl), SagLayer(dist, _MrpFltSag2.x, _MrpFltSag2.y, h1, tol, fl));
}

// 前線の内側の面の暗さ (0..1・壁や路面の照り返しを場所ごとに落とす。建物ごとの乱れは無い)
float MonsterShade(float2 xz)
{
    if (_MrpFltSag.w <= 0.0 && _MrpFltSag2.y <= 0.0) return 0.0;
    float dist = length(xz - _MrpFltSag.xy);
    return max(_MrpFltSag.w * saturate((_MrpFltSag.z - dist) / 500.0 + 0.3), _MrpFltSag2.y * saturate((_MrpFltSag2.x - dist) / 500.0 + 0.3));
}

// 化物の光に照らされる量 (反射の割合を掛ける前)。光へ向いた面ほど明るく、裏にも少しだけ回る
float3 BossDiffuse(float3 wp, float3 n)
{
    float3 gz = GazeLight(wp, n);
    if (_MrpFltBoss.w <= 0.0) return gz;
    float3 L = _MrpFltBoss.xyz - wp;
    float d2 = dot(L, L);
    float R2 = _MrpFltBossCol.a * _MrpFltBossCol.a;
    float att = R2 / (R2 + d2);
    float ndl = saturate(dot(n, L * rsqrt(d2 + 1e-4)) * 0.85 + 0.15);
    return gz + _MrpFltBossCol.rgb * (_MrpFltBoss.w * _MrpFltBossFx.w * att * ndl);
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
    float3 gz = GazeHaze(wp);
    if (_MrpFltBoss.w <= 0.0) return gz;
    float3 r = wp - _WorldSpaceCameraPos;
    float d = length(r);
    float3 v = r / max(d, 1e-3);
    float3 pc = _MrpFltBoss.xyz - _WorldSpaceCameraPos;
    float b = dot(pc, v);
    float h0 = _MrpFltBossFx.y;
    float h = sqrt(max(dot(pc, pc) - b * b, h0 * h0));
    // 霞は通る間に光を吸うので、光から離れた視線ほど届く量が減る (芯の半径の 2.5 倍ごとに 1/e)
    float I = (atan((d - b) / h) - atan(-b / h)) * (h0 / h) * exp((h0 - h) / (2.5 * h0));
    return gz + _MrpFltBossCol.rgb * (_MrpFltBoss.w * _MrpFltBossFx.x * I);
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
