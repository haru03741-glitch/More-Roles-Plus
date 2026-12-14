// 3D の艦隊戦の街が溶けて無くなる (映像の間だけ)。中心から外へ溶け始めが広がり、街の物は濡れた絵の具のように下へ流れて、
// 黒い液になって落ち、その後ろの宇宙が見えてくる。空は丸天井に描いた絵が天頂から流れ落ちるように抜ける。
// 式は世界の位置 (空は向き) と溶けの進みだけで決まるので、どのシェーダで描いた物も同じ所から同じ時に溶ける

float4 _MrpFltMelt;  // xy = 溶け始める所の世界の xz・z = 溶け始めが届いた半径・w = 溶け始めてから溶け切るまでの幅 (0 = 溶けていない・
                     // 負 = 外から中心へ向かって溶ける。z より外が溶けていて、真ん中の島が残る)
float4 _MrpFltMelt2; // x = 空の抜け 0..1・y = 幕の流れ落ち 0..1・z = 地面の高さ・w = 溶けの時計 (秒)

float MeltHash(float2 p)
{
    float3 q = frac(p.xyx * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}
float MeltNoise(float2 p)
{
    float2 i = floor(p), f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(MeltHash(i), MeltHash(i + float2(1, 0)), f.x), lerp(MeltHash(i + float2(0, 1)), MeltHash(i + float2(1, 1)), f.x), f.y);
}

// その場所の溶け具合 0..1
float MeltAt(float2 xz)
{
    if (_MrpFltMelt.w == 0.0) return 0.0;
    float d = length(xz - _MrpFltMelt.xy);
    return saturate((_MrpFltMelt.z - d) / _MrpFltMelt.w);
}

// 頂点: 溶けた物は上から潰れ、終わりは奈落へ落ちていく (h = 地面からの高さ)
float3 MeltSink(float2 xz, float h)
{
    float k = MeltAt(xz);
    if (k <= 0.0) return float3(0, 0, 0);
    float fall = saturate((k - 0.45) / 0.55);
    return float3(0, -max(h, 0.0) * 0.45 * k * k - 900.0 * fall * fall * fall, 0);
}

// 面: 壁 (n.y が小さい) は縦の筋で流れ、屋根と地面は穴が広がる。返す値が負の所は描かない (もう流れ落ちた)。
// run = 模様を下へ流す量 (世界の単位)・black = 黒い液に覆われた割合・edge = 流れ落ちる縁の近さ (液の縁が光る)
float MeltSurface(float3 wp, float3 n, float k, out float run, out float black, out float edge)
{
    float wall = 1.0 - smoothstep(0.5, 0.8, abs(n.y));
    float u = dot(wp.xz, normalize(float2(-n.z, n.x) + 1e-4));
    float t = _MrpFltMelt2.w;
    // 筋: 太い流れの中に細い流れ
    float a = MeltNoise(float2(u * 0.10, 3.7)), b = MeltNoise(float2(u * 0.42, 11.3)), c = MeltNoise(float2(u * 1.7, 23.1));
    float col = a * 0.5 + b * 0.35 + c * 0.15;
    run = wall * k * k * (30.0 + 150.0 * col);
    float y = wp.y - _MrpFltMelt2.z;
    float streak = MeltNoise(float2(u * 0.42 + 0.35 * sin(y * 0.06 + a * 9.0), (y + run * 1.6 + t * 6.0) * 0.021)) * 0.6 + col * 0.4;
    float pool = MeltNoise(wp.xz * 0.017 + 7.0) * 0.55 + MeltNoise(wp.xz * 0.061 + t * 0.05) * 0.3 + MeltNoise(wp.xz * 0.23) * 0.15;
    float f = lerp(pool, streak, wall);
    black = smoothstep(0.0, 0.16, k * 1.75 - 0.12 - f);
    float open = f - (k * 2.1 - 1.02);
    edge = 1.0 - saturate(open / 0.10);
    return open;
}

// 黒い液の色: ほぼ黒で、縁の厚みと浅い角度だけが向こうの宇宙の光を返す
float3 MeltInk(float3 n, float3 V, float edge)
{
    float fr = pow(1.0 - saturate(abs(dot(n, V))), 4.0);
    float hi = pow(saturate(dot(n, normalize(V + float3(0.25, 0.9, -0.3)))), 60.0);
    return float3(0.006, 0.0052, 0.0085) + float3(0.15, 0.16, 0.25) * (fr * 0.8 + edge * edge * 0.75) + float3(0.6, 0.65, 0.8) * hi * 0.5;
}

// 溶けた後ろの宇宙 (FlightSky と同じ星と星雲)
float MeltStar(float3 d, float cells)
{
    float3 a = abs(d);
    float2 uv; float face;
    if (a.x >= a.y && a.x >= a.z) { uv = d.yz / a.x; face = sign(d.x); }
    else if (a.y >= a.z) { uv = d.xz / a.y; face = 2.0 + sign(d.y); }
    else { uv = d.xy / a.z; face = 4.0 + sign(d.z); }
    float2 g = uv * cells, cell = floor(g) + face * 37.0;
    float h = MeltHash(cell);
    float2 pos = float2(MeltHash(cell + 7.7), MeltHash(cell + 13.9));
    return step(0.72, h) * saturate(1.0 - length(frac(g) - pos) / (0.04 + h * 0.06)) * (0.4 + h);
}
float3 MeltSpace(float3 d, sampler2D noise)
{
    float n1 = tex2Dlod(noise, float4(d.xz * 0.35 + d.y * 0.2, 0, 0)).r;
    float n2 = tex2Dlod(noise, float4(d.yx * 0.6 + 0.37, 0, 0)).r;
    float neb = saturate((n1 * 0.65 + n2 * 0.35 - 0.42) * 2.4);
    float band = saturate(1.0 - abs(d.y + 0.15 * sin(d.x * 3.0)) * 2.2);
    float3 c = float3(0.01, 0.012, 0.03) + lerp(float3(0.04, 0.16, 0.3), float3(0.18, 0.08, 0.32), n2) * neb * (0.35 + band * 0.9) * 0.6;
    return c + (MeltStar(d, 90.0) + MeltStar(d.zxy, 37.0) * 1.3) * lerp(float3(0.7, 0.8, 1.0), float3(1.0, 0.9, 0.75), n1);
}

// 外から溶ける時の空の裾: 地面が先に無くなった地平の下へ、空の絵が滴になって垂れ下がる長さ (d.y の差)
float MeltHem(float3 d)
{
    float2 h = d.xz / max(length(d.xz), 1e-3);
    float b = MeltNoise(h * 15.0 + 40.0), c = MeltNoise(h * 52.0 + 90.0);
    return saturate(_MrpFltMelt2.x * 3.0) * (0.012 + 0.05 * b + 0.42 * b * c * c);
}

// 空: 向き d の絵が天頂から流れ落ちる。run = 絵を下へ流す量 (d.y の差)。返す値が負の所は宇宙
float MeltSky(float3 d, out float run, out float edge)
{
    float s = _MrpFltMelt2.x;
    run = 0.0; edge = 0.0;
    if (s <= 0.0) return 1.0;
    float2 h = d.xz / max(length(d.xz), 1e-3);
    // 方角ごとの筋 (円の上の点で読むので、一周して継ぎ目が出ない)
    float a = MeltNoise(h * 4.0 + 20.0), b = MeltNoise(h * 15.0 + 40.0), c = MeltNoise(h * 52.0 + 90.0);
    float col = a * 0.45 + b * 0.35 + c * 0.2;
    // 地平に残った夕暮れの帯は、縁が届くまで流れずに残る (空は上から無くなる)
    run = s * s * (0.15 + 0.9 * col) * smoothstep(0.0, 0.3, d.y);
    // 抜けた縁の高さ: 天頂 (1) から始まり、筋ごとに遅れて垂れ下がる
    float line_ = 1.08 - 2.4 * s * (0.62 + 0.38 * a) + (0.28 * s + 0.05) * (b - 0.5) - 0.55 * s * pow(c, 3.0);
    // 先の丸い滴: 筋の真ん中ほど長く残る
    float open = line_ - d.y;
    edge = 1.0 - saturate(open / (0.012 + 0.05 * c));
    return open;
}
