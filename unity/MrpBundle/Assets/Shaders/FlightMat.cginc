// 3D の艦隊戦の写真測量の材質 (瓦礫・床版など) の共通部品。どのシェーダからも使える。
// 地図 2 枚: A = 色 (rgb)・高さ (a) / N = 接線の向きの法線 xy (rg)・粗さ (b)・くぼみの陰 (a)。
// 模様は「動く前の位置」rp に貼る (崩れて動いても模様が面の上を滑らない)。面ごとに 1 つの向きから投影する
// (塊や崩れた棟の面は平らなので、3 方向を混ぜなくても継ぎ目は面の境にしか出ない)。
// 法線は画素ごとの微分から作る接線の枠で世界へ戻す (頂点に接線を持たせない)。
// 光は物理の式: 拡散 = 色 × 届く光、照り = GGX の山 × Schlick の反射率。計算は明るさに比例する値 (2 乗で戻す近似) で行い、
// 最後に画面の値へ戻す。使う側は FlightLight.cginc と _MrpFltLights を先に宣言しておく。

float4 _MrpMatK;  // x = 周りの光の強さ・y = 照りの強さ・z = 粉の量・w = 新しい材質を使う (0 = 前の描き方)
float4 _MrpMatK2; // x = 凹凸の強さ・y = 粉の明るさ・z = 粉が凹凸を埋める割合・w = 模様の大きさの倍率
float4 _MrpMatK3; // x = 上から当たる冷たい空の光の強さ・y = 周りの光のうち焔の向きから来る割合・z = 熾火がまわりを照らす強さ・w = 粗い層の凹凸の強さ
float4 _MrpMatKey; // xyz = 化物がいない時に焔が明るい向き (地面から上へ向く単位の向き)・w = 向きの光の芯の強さ

struct MatSample
{
    float3 alb;   // 色 (明るさに比例する値)
    float h;      // 高さ 0..1
    float3 n;     // 世界の法線 (地図の凹凸込み)
    float rough;  // 粗さ 0..1
    float ao;     // くぼみの陰 1..0
};

// 面の向き (動く前の位置の微分から) で投影する 2 軸を選ぶ
float2 MatProject(float3 rp, float3 nr)
{
    float3 a = abs(nr);
    return a.y >= a.x && a.y >= a.z ? rp.xz : (a.x >= a.z ? rp.zy : rp.xy);
}

// 微分から作る接線の枠で、地図の法線 (xy) を世界へ戻す。drel = カメラから見た位置の微分・duv = 模様の座標の微分
float3 MatPerturb(float3 N, float3 dpx, float3 dpy, float2 dux, float2 duy, float2 nxy, float k)
{
    float3 dp2perp = cross(dpy, N);
    float3 dp1perp = cross(N, dpx);
    float3 T = dp2perp * dux.x + dp1perp * duy.x;
    float3 B = dp2perp * dux.y + dp1perp * duy.y;
    float inv = rsqrt(max(max(dot(T, T), dot(B, B)), 1e-20));
    // 傾きは 0.96 で頭打ちにする (強く掛けた時に面が真横を向き切って、光を受ける向きがなくならないように)
    float2 q = nxy * k;
    q *= min(1.0, 0.96 * rsqrt(max(dot(q, q), 1e-8)));
    float z = sqrt(saturate(1.0 - dot(q, q)));
    return normalize(T * (q.x * inv) + B * (q.y * inv) + N * z);
}

// 地図を読む。uv = 模様の座標 (m)・dux/duy = その微分・N = 世界の面の法線・dpx/dpy = 位置の微分
// period = 模様 1 枚の大きさ (m)・bump = 凹凸の強さの倍率 (写真ごとの起伏の深さの違い)。
// 遠くの繰り返しを崩すため、7 倍の大きさで回した 2 枚目を重ねる
MatSample MatRead(sampler2D ta, sampler2D tn, float2 uv, float2 dux, float2 duy, float3 N, float3 dpx, float3 dpy, float period, float bump)
{
    MatSample s;
    period *= _MrpMatK2.w;
    float2 q = uv / period, qx = dux / period, qy = duy / period;
    float4 a = tex2Dgrad(ta, q, qx, qy);
    float4 nn = tex2Dgrad(tn, q, qx, qy);
    // 2 枚目: 大きく回して、写真の濃淡のむらを大きな範囲に広げる (同じ模様が並んで見えない)
    const float2x2 R = float2x2(0.8, -0.6, 0.6, 0.8);
    float2 q2 = mul(R, q) * 0.143 + 0.37;
    float4 a2 = tex2Dgrad(ta, q2, mul(R, qx) * 0.143, mul(R, qy) * 0.143);
    float macro = dot(a2.rgb, float3(0.3, 0.5, 0.2)) / 0.5;
    float3 c = a.rgb * lerp(1.0, macro, 0.55);
    s.alb = c * c;
    s.h = saturate(lerp(a.a, a2.a, 0.35));
    // 凹凸も 2 枚目から大きな起伏を足す。遠くでは 1 枚目の細かい凹凸が縮小で平らに均されるので、
    // 2 枚目の起伏だけが残って面の向きのむらになる。2 枚目は回してあるので、傾きを 1 枚目の向きへ回し戻す
    float2 nxy = nn.rg * 2.0 - 1.0;
    UNITY_BRANCH
    if (_MrpMatK3.w > 0.0)
    {
        float4 nn2 = tex2Dgrad(tn, q2, mul(R, qx) * 0.143, mul(R, qy) * 0.143);
        nxy += mul(nn2.rg * 2.0 - 1.0, R) * _MrpMatK3.w;
    }
    s.n = MatPerturb(N, dpx, dpy, dux / period, duy / period, nxy, _MrpMatK2.x * bump);
    s.rough = nn.b;
    s.ao = nn.a * nn.a;
    return s;
}

// 崩れた所に積もる粉: 上を向いた面と、くぼみ (高さの低い所) から先に白っぽい灰に覆われる。amount 0..1
void MatDust(inout MatSample s, float3 Ngeo, float amount)
{
    float up = saturate(Ngeo.y * 0.8 + 0.35);
    float d = saturate(amount * up * 1.6 - s.h * 0.9 + (amount - 0.5) * 0.6);
    d = smoothstep(0.15, 0.85, d);
    // 粉は下の石の明るさのむらを少し残す (一様な灰の板にしない)
    float3 dust = float3(1.0, 0.97, 0.92) * _MrpMatK2.y * (0.75 + 0.5 * saturate(s.h));
    s.alb = lerp(s.alb, dust * dust, d * 0.85);
    s.rough = lerp(s.rough, 0.97, d);
    s.n = normalize(lerp(s.n, Ngeo, d * _MrpMatK2.z));
}

// GGX の山 (粗さ r)・見る向きと光の向きの遮り (Smith の近似) をまとめた照りの量
float MatGgx(float3 n, float3 v, float3 l, float r)
{
    float3 h = normalize(l + v);
    float nh = saturate(dot(n, h)), nl = saturate(dot(n, l)), nv = saturate(dot(n, v)) + 1e-4;
    float a = max(r * r, 0.002), a2 = a * a;
    float d = nh * nh * (a2 - 1.0) + 1.0;
    float D = a2 / (3.14159 * d * d);
    float k = a * 0.5;
    float G = 1.0 / ((nl * (1.0 - k) + k) * (nv * (1.0 - k) + k));
    return D * G * 0.25 * nl;
}

// 照らす。v = 目への向き・amb = 街の周りの光 (画面の値・停電の暗さ込み)・ember = 自分で光る分 (明るさに比例する値)。戻りは画面の値
float3 MatShade(MatSample s, float3 wp, float3 v, float3 amb, float3 ember)
{
    float3 n = s.n;
    float nv = saturate(dot(n, v));
    float F = Fresnel(nv, 0.04);
    // 周り: 街の明かりは横 (地平の窓と灯) と下 (路面の照り返し) から多く来て、上 (夜空) からは少ない。
    // 向きで差が出ないと、凹凸が光を受けずに色のむらだけになる
    float3 env = EnvRefl(n, 1.0, wp);
    float side = 1.0 - abs(n.y);
    // その一部は向きを持つ: 霞が一番明るく光っている所 (化物のいる方・いなければ焔の明るい方) から低い角度で来る。
    // 全方向から同じ明るさだと面の凹凸が光を受けず、写真の起伏が色のむらとしてしか見えない
    float3 kd = _MrpMatKey.xyz;
    if (_MrpFltBoss.w > 0.0)
    {
        float3 tb = _MrpFltBoss.xyz - wp;
        kd = float3(tb.x, 0.0, tb.z) * rsqrt(max(dot(tb.xz, tb.xz), 1.0));
        // 化物の高さによらず、地平の霞から来る低い光にする (真上や真下からは来ない)
        kd = normalize(kd + float3(0.0, clamp(tb.y * rsqrt(max(dot(tb, tb), 1.0)), 0.25, 0.7), 0.0));
    }
    float ks = _MrpMatK3.y;
    float wrap = saturate((dot(n, kd) + 0.25) / 1.25);
    float3 irr = amb * amb * ((0.45 + 0.75 * side + 0.35 * saturate(-n.y)) * (1.0 - ks) + wrap * wrap * ks * _MrpMatKey.w) * _MrpMatK.x + env * env * 0.35;
    // 曇った夜空の明るさは上から冷たい色で届く (街の赤い光と混ざって、上を向いた面だけがコンクリートの灰に戻る)。
    // 停電で街が暗くなった分だけ弱める (空を照らしていた街の明かりも消える)
    float3 sky = float3(0.105, 0.115, 0.135) * (_MrpMatK3.x * dot(amb, 0.333) / 0.157);
    irr += sky * sky * saturate(n.y * 0.6 + 0.4);
    float3 c = s.alb * irr * s.ao;
    // 映り込み (粗さでぼかす)。くぼみの中は映らない
    float3 r = reflect(-v, n);
    float3 refl = EnvRefl(r, s.rough, wp);
    c += refl * refl * (F * s.ao * s.ao * _MrpMatK.y * (1.0 - s.rough * 0.6));
    // 化物の光: 拡散と GGX の照り
    if (_MrpFltBoss.w > 0.0)
    {
        float3 L = _MrpFltBoss.xyz - wp;
        float d2 = dot(L, L);
        float3 l = L * rsqrt(d2 + 1e-4);
        float R2 = _MrpFltBossCol.a * _MrpFltBossCol.a;
        float3 bc = _MrpFltBossCol.rgb * (_MrpFltBoss.w * R2 / (R2 + d2));
        bc *= bc;
        float nl = saturate(dot(n, l));
        c += bc * (_MrpFltBossFx.w * (s.alb * nl * (1.0 - F) + _MrpMatK.y * F * MatGgx(n, v, l, s.rough) * 3.14159));
    }
    // 砲口の閃光と爆発
    [unroll] for (int k = 0; k < 4; k++)
    {
        float3 L = _MrpFltLights[k * 2].xyz - wp;
        float rr = _MrpFltLights[k * 2].w;
        float d2 = dot(L, L);
        float att = saturate(1.0 - d2 / (rr * rr));
        att *= att;
        float3 l = L * rsqrt(d2 + 1e-4);
        float3 lc = _MrpFltLights[k * 2 + 1].rgb;
        lc *= lc * att;
        c += lc * (s.alb * saturate(dot(n, l)) + _MrpMatK.y * F * MatGgx(n, v, l, s.rough) * 3.14159);
    }
    c += ember;
    return sqrt(max(c, 0.0));
}

// 近くの小さな光 (熾火など) が当たる分。L = 画素から光への向き (長さ込み)・lc = 光の色 (明るさに比例する値)・r = 届く半径。
// 戻りは明るさに比例する値 (MatShade の ember に足して渡す)
float3 MatPointLight(MatSample s, float3 v, float3 L, float3 lc, float r)
{
    float d2 = dot(L, L);
    float att = saturate(1.0 - d2 / (r * r));
    float3 l = L * rsqrt(d2 + 1e-4);
    float F = Fresnel(saturate(dot(s.n, v)), 0.04);
    return lc * (att * att) * (s.alb * saturate(dot(s.n, l)) * s.ao + _MrpMatK.y * F * MatGgx(s.n, v, l, s.rough) * 3.14159);
}
