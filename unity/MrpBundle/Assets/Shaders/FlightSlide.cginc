// 3D の艦隊戦の街の帯のずれと升の上下。街は切る線 (x = ±(540 + 400 k)・z = ±(400 + 400 k)・k = 0..10) で帯に分かれていて、
// z の帯 (行) は x へ、x の帯 (列) は z へ帯ごとにずれ、真ん中に近い升 (帯の番号が ±4 まで) は上下にも動く。
// 街の面は作る時に切る線で割ってあり、頂点は線から少し自分の升の側へ寄せてあるので、頂点の位置だけで升が決まる。
// 帯は物の座標 (崩れたり揺れたりする前の頂点の位置) から出す。線の位置と数は flight.h の Seam* と同じ値

float4 _MrpSlide[24]; // 添字 = 帯の番号 + 12。x = 行 (z の帯) の x へのずれ・z = 列 (x の帯) の z へのずれ・y w = 動く前の予告 (0..1)
float4 _MrpLift[41];  // 升 = (z の帯 + 4) × 9 + (x の帯 + 4) を 2 つで 1 本: (高さ, 予告, 高さ, 予告)

float SlideBand(float v, float c0)
{
    float a = abs(v) - c0;
    float k = a < 0.0 ? 0.0 : min(floor(a / 400.0) + 1.0, 11.0);
    return v < 0.0 ? -k : k;
}

// 升を決めるために線から 0.01 寄せてある頂点を、描く時は線の上へ戻す (両側の頂点が同じ位置になり、止まっている街に隙間が出ない)。
// 線から 0.015 より近い頂点は作る時に全部 0.01 へ寄せてあるので、戻るのはその頂点だけ
float SlideSnap(float v, float c0)
{
    float a = abs(v) - c0;
    float k = floor(a / 400.0 + 0.5);
    float s = c0 + 400.0 * k;
    return (k >= 0.0 && k < 11.0 && abs(abs(v) - s) < 0.015) ? (v < 0.0 ? -s : s) : v;
}

// oxz = 物の座標の xz。返すのは世界でのずれ (場面の根は回っていない)
float3 SlideOffset(float2 oxz)
{
    float bx = SlideBand(oxz.x, 540.0), bz = SlideBand(oxz.y, 400.0);
    float3 o = float3(_MrpSlide[(int)(bz + 12.0)].x, 0.0, _MrpSlide[(int)(bx + 12.0)].z);
    if (abs(bx) < 4.5 && abs(bz) < 4.5)
    {
        float cell = (bz + 4.0) * 9.0 + (bx + 4.0);
        float4 l = _MrpLift[(int)floor(cell * 0.5)];
        o.y = frac(cell * 0.5) > 0.25 ? l.z : l.x;
    }
    return o;
}

// ---- 切る線の光 (画素) ----
// 最終形態の間は街じゅうの切る線がかすかに光って見え、動く前の帯と升は縁が白く強く光る (白い光 = これから動く)
float _MrpSeamOpen;

// 一番近い切る線までの距離
float SeamDist(float v, float c0)
{
    float a = abs(v) - c0;
    float k = clamp(floor(a / 400.0 + 0.5), 0.0, 10.0);
    return abs(a - 400.0 * k);
}

// oxz = 物の座標の xz (ずれる前の位置)
float3 SeamGlow(float2 oxz)
{
    float bx = SlideBand(oxz.x, 540.0), bz = SlideBand(oxz.y, 400.0);
    float dx = SeamDist(oxz.x, 540.0), dz = SeamDist(oxz.y, 400.0);
    float rowW = _MrpSlide[(int)(bz + 12.0)].y, colW = _MrpSlide[(int)(bx + 12.0)].w, liftW = 0.0;
    if (abs(bx) < 4.5 && abs(bz) < 4.5)
    {
        float cell = (bz + 4.0) * 9.0 + (bx + 4.0);
        float4 l = _MrpLift[(int)floor(cell * 0.5)];
        liftW = frac(cell * 0.5) > 0.25 ? l.w : l.y;
    }
    // 線のすぐ上の細い芯と、まわりへ滲む光
    float cx = exp(-dx * dx / 16.0), cz = exp(-dz * dz / 16.0);
    float hx = exp(-dx * dx / 900.0), hz = exp(-dz * dz / 900.0);
    // 行は z の線 (行の両縁)・列は x の線・升は四辺
    float core = max(rowW * cz, max(colW * cx, liftW * max(cx, cz)));
    float halo = max(rowW * hz, max(colW * hx, liftW * max(hx, hz)));
    float anyW = max(rowW, max(colW, liftW));
    float pulse = 0.8 + 0.2 * sin(_Time.y * 16.0);
    float3 warn = float3(1.0, 0.96, 0.88) * ((core * 2.4 + halo * 0.5) * pulse + anyW * 0.05);
    float3 open = float3(0.85, 0.8, 0.78) * (max(cx, cz) * 0.22 * _MrpSeamOpen);
    return warn + open;
}
