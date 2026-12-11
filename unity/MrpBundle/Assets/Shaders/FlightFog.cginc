// 3D の艦隊戦の地面に溜まる霧 (映像の間だけ出る)。濃さは高さで指数に薄まり、カメラから物までの視線に沿って積む
// (面の色を距離で寄せるだけでなく、間にある霧の量で霞む。低い所から水平に見るほど濃く、上から見下ろすと薄い)。
// 濃淡は地面に沿ってゆっくり流れ、視線の手前と奥の 2 か所で見るので、塊が重なって奥行きが出る。
// 式は世界の位置と時刻だけの連続な関数 (どのシェーダで描いた物にも同じ霧が掛かる)

float4 _MrpFltLowFog; // x = 濃さ (0 = 無し)・y = 厚み (濃さが 1/e になる高さ)

float LowFogBank(float2 xz)
{
    float t = _Time.y;
    float2 m = xz * 0.011 + t * float2(0.045, 0.021);
    float a = sin(m.x * 1.7 + sin(m.y * 2.3 + t * 0.11) * 1.3) * sin(m.y * 1.9 - sin(m.x * 1.1) * 1.1 + 0.7);
    float2 m2 = xz * 0.037 + t * float2(-0.06, 0.09);
    float b = sin(m2.x + sin(m2.y * 1.3) * 0.9) * sin(m2.y * 1.2 + 2.1);
    return saturate(0.62 + 0.42 * a + 0.2 * b);
}

// cam から wp までの間の霧の量 (0..1)。ground = 地面の高さ
float LowFog(float3 cam, float3 wp, float ground)
{
    if (_MrpFltLowFog.x <= 0.0) return 0.0;
    float H = max(_MrpFltLowFog.y, 1.0);
    float3 d = wp - cam;
    float L = length(d);
    float y0 = max((cam.y - ground) / H, -1.0), y1 = max((wp.y - ground) / H, -1.0);
    float dy = y1 - y0;
    float e0 = exp(-y0), e1 = exp(-y1);
    // 高さの指数を視線に沿って積んだ平均 (水平に近い時は両端の平均)
    float mean = abs(dy) > 0.02 ? (e0 - e1) / dy : 0.5 * (e0 + e1);
    float bank = 0.5 * (LowFogBank(cam.xz + d.xz * 0.35) + LowFogBank(cam.xz + d.xz * 0.8));
    return 1.0 - exp(-_MrpFltLowFog.x * mean * L * 0.012 * bank);
}

// 霧の色: 霞の色より少し明るい灰に、通りの灯 (店先・街灯) が霧に散った赤みを足す。
// shade = その場所の停電の暗さ (0..1)。灯の消えた所の霧は空の照り返しだけになる
float3 LowFogColor(float3 sky, float shade)
{
    return sky * 1.5 + float3(0.012, 0.011, 0.013) + float3(0.15, 0.062, 0.045) * (1.0 - shade);
}
