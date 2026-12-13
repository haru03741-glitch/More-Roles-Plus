// 3D の艦隊戦の映像: 幕の奥の化物を囲む、魔界の夜の街。
// 画面いっぱいの板から画素ごとに線を引き、升目に立つ箱の棟へ本当に当てる (どこから見回しても、正面・側面・屋上と隣の棟の重なりが正しい)。
// 当たった所の奥行きを書くので、花・幕・機体とは前後が正しく重なる。
// 置き物の位置 = 花の真下の地面・横の大きさ = 花から幕までの距離。幕より手前の側には街を描かない (合わせ目からは外の宇宙が見える)
Shader "MRP/FlightGateCity"
{
    Properties
    {
        _Noise ("Noise", 2D) = "gray" {}
    }

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite On
        ZTest LEqual

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _Noise;

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float3 rd : TEXCOORD0; };

            #define CELL 430.0
            #define MAXH 1500.0
            #define STEPS 34
            #define PLAZA 1050.0   // 花のまわりの、棟の無い所の半径
            #define AVENUE 480.0   // 花から幕へ伸びる大通りの半分の幅

            v2f vert(appdata v)
            {
                v2f o;
                // 板の角を画面の角へ。線の向きは画角と向きから作る
                float2 s = float2(v.vertex.x > 0.0 ? 1.0 : -1.0, v.vertex.y > 0.0 ? 1.0 : -1.0);
                o.pos = float4(s, 0.5, 1.0);
                float3 vd = float3(s.x / UNITY_MATRIX_P[0][0], s.y / UNITY_MATRIX_P[1][1], -1.0);
                o.rd = mul((float3x3)UNITY_MATRIX_I_V, vd);
                return o;
            }

            float H1(float2 p) { float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973)); q += dot(q, q.yzx + 33.33); return frac((q.x + q.y) * q.z); }
            float3 H3(float2 p) { float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973)); q += dot(q, q.yxz + 33.33); return frac((q.xxy + q.yzz) * q.zyx); }

            static const float3 DUSK = float3(1.0, 0.36, 0.10);
            static const float3 RED = float3(0.42, 0.045, 0.05);

            // 空: 地平の夕暮れの残りと、下から照らされた雲
            float3 Sky(float3 d)
            {
                float up = max(d.y, 0.0);
                // 奥 (幕の反対側) の方が明るい
                float side = 0.55 + 0.45 * d.z / max(length(d.xz), 1e-3);
                float3 c = float3(0.006, 0.003, 0.008) + DUSK * (0.95 * side * exp(-up * 13.0)) + RED * (0.5 * exp(-up * 3.0));
                float2 uv = d.xz / (up + 0.12) * 0.09 + float2(_Time.y * 0.0015, 0.0);
                float n = tex2Dlod(_Noise, float4(uv, 0, 0)).r * 0.65 + tex2Dlod(_Noise, float4(uv * 2.3 + 0.31, 0, 0)).r * 0.35;
                float cloud = smoothstep(0.45, 0.8, n) * exp(-up * 1.8);
                return c * (1.0 - cloud * 0.5) + (DUSK * 0.35 + RED) * (cloud * 0.45 * exp(-up * 3.0));
            }

            // 箱 (真ん中 c・半分の大きさ h) に線が入る距離と面の向き。当たらなければ -1
            float Box(float3 ro, float3 inv, float3 c, float3 h, out float3 n)
            {
                float3 a = (c - h - ro) * inv, b = (c + h - ro) * inv;
                float3 lo = min(a, b), hi = max(a, b);
                float t0 = max(max(lo.x, lo.y), lo.z), t1 = min(min(hi.x, hi.y), hi.z);
                n = step(lo.yzx, lo.xyz) * step(lo.zxy, lo.xyz) * -sign(inv);
                return (t0 > 0.0 && t0 < t1) ? t0 : -1.0;
            }

            fixed4 frag(v2f i, out float depth : SV_Depth) : SV_Target
            {
                float3 org = float3(unity_ObjectToWorld._m03, unity_ObjectToWorld._m13, unity_ObjectToWorld._m23);
                float gate = length(float3(unity_ObjectToWorld._m00, unity_ObjectToWorld._m10, unity_ObjectToWorld._m20));
                float3 ro = _WorldSpaceCameraPos - org;
                float3 d = normalize(i.rd);
                d += step(abs(d), 1e-5) * 1e-5;
                float3 inv = 1.0 / d;
                float px = length(fwidth(d)) * 0.7;   // 1 画素の開き (遠い窓を平均へ寄せるのに使う)
                // 線が幕の面に届く距離。そこから先は描かない
                float tGate = d.z < 0.0 ? (-gate - ro.z) * inv.z : 1e9;
                if (tGate < 0.0) tGate = 0.0;
                float tFloor = d.y < 0.0 ? -ro.y * inv.y : 1e9;
                float tMax = min(min(tFloor, tGate), 15000.0);

                float3 col = 0;
                float hit = -1.0;
                float3 hn = float3(0, 1, 0), bc = 0, bh = 0;
                float3 hr = 0;
                float beacon = 0.0;
                // 升を順に進む
                float2 id = floor(ro.xz / CELL), st = sign(d.xz);
                float2 dt = abs(CELL * inv.xz);
                float2 nt = ((id + max(st, 0.0)) * CELL - ro.xz) * inv.xz;
                float t = 0.0;
                [loop] for (int k = 0; k < STEPS; k++)
                {
                    if (t > tMax || (d.y > 0.0 && ro.y + d.y * t > MAXH)) break;
                    float2 c = (id + 0.5) * CELL;
                    float clear = max(step(dot(c, c), PLAZA * PLAZA), step(abs(c.x), AVENUE) * step(c.y, 0.0));
                    if (clear < 0.5)
                    {
                        float3 r = H3(id + 17.0);
                        float r4 = H1(id * 1.7 + 5.0);
                        // 低い棟が多く、時々高い。大通りに面した列は高め
                        float tall = 170.0 + 620.0 * r.x * r.x + 620.0 * step(0.8, r4) * r.y;
                        tall += 140.0 * step(abs(c.x), AVENUE + CELL) * step(c.y, 0.0);
                        float3 h = float3(CELL * (0.25 + 0.13 * r.y), tall * 0.5, CELL * (0.25 + 0.13 * r.z));
                        float3 n;
                        float3 cc = float3(c.x, h.y, c.y);
                        // 高い棟は途中から一回り細くなる
                        float low = r4 > 0.55 ? 0.62 : 1.0;
                        float3 h0 = float3(h.x, h.y * low, h.z), c0 = float3(c.x, h.y * low, c.y);
                        float a = Box(ro, inv, c0, h0, n);
                        if (a > 0.0 && a < tMax) { hit = a; hn = n; bc = c0; bh = h0; }
                        if (low < 1.0)
                        {
                            float3 h2 = float3(h.x * 0.66, h.y, h.z * 0.7);
                            float3 n2;
                            float b = Box(ro, inv, cc, h2, n2);
                            if (b > 0.0 && b < tMax && (hit < 0.0 || b < hit)) { hit = b; hn = n2; bc = cc; bh = h2; }
                        }
                        // 屋上の設備の箱
                        float3 n3;
                        float3 h3 = float3(h.x * 0.22, 16.0, h.z * 0.18), c3 = float3(c.x + h.x * 0.2 * (r.z - 0.5), tall + 14.0, c.y);
                        float e = Box(ro, inv, c3, h3, n3);
                        if (e > 0.0 && e < tMax && (hit < 0.0 || e < hit)) { hit = e; hn = n3; bc = c3; bh = h3; }
                        // 高い棟の上の赤い障害灯
                        if (tall > 620.0)
                        {
                            float3 p = float3(c.x, tall + 46.0, c.y) - ro;
                            float along = dot(p, d);
                            if (along > 0.0 && (hit < 0.0 || along < hit) && along < tMax)
                            {
                                float off = length(p - d * along), rad = 7.0 + along * px * 1.5;
                                beacon += exp(-off * off / (rad * rad)) * (0.35 + 0.65 * step(0.5, frac(_Time.y * 0.45 + r4))) * 49.0 / (rad * rad) * 12.0;
                            }
                        }
                        hr = r;
                        if (hit > 0.0) break;
                    }
                    if (nt.x < nt.y) { t = nt.x; nt.x += dt.x; id.x += st.x; }
                    else { t = nt.y; nt.y += dt.y; id.y += st.y; }
                }

                float3 sky = Sky(d);
                float3 hazeC = DUSK * 0.13 + RED * 0.22 + float3(0.012, 0.014, 0.022);
                float dist;
                if (hit > 0.0)
                {
                    dist = hit;
                    float3 P = ro + d * hit;
                    // 面ごとの光: 夕暮れの側は暖かく、幕の側は白い布の照り返しで冷たく、横の面はその間で暗い
                    float3 lit = DUSK * (0.17 * saturate(hn.z) + 0.02 * abs(hn.x)) + float3(0.42, 0.46, 0.55) * (0.085 * saturate(-hn.z) + 0.065 * abs(hn.x)) + RED * 0.03 + 0.006;
                    float3 wall = lerp(float3(0.62, 0.55, 0.5), float3(0.4, 0.42, 0.46), hr.y) * (0.75 + 0.5 * hr.z);
                    col = wall * lit;
                    if (hn.y > 0.5)
                    {
                        // 屋上: 立ち上がりの縁と、ところどころの汚れ
                        float2 e = bh.xz - abs(P.xz - bc.xz);
                        col = wall * (RED * 0.10 + 0.012) * (0.6 + 0.5 * H1(floor(P.xz / 24.0))) * (1.0 + 0.8 * step(min(e.x, e.y), 5.0));
                    }
                    else if (bh.y > 20.0)
                    {
                        float sideX = step(0.5, abs(hn.x));
                        float u = lerp(P.x - bc.x + bh.x, P.z - bc.z + bh.z, sideX);
                        float w = lerp(bh.x, bh.z, sideX) * 2.0;
                        float seed = dot(floor(bc.xz), float2(0.013, 0.037)) + hn.x * 3.0 + hn.z * 7.0;
                        // 棟ごとの型: 0 壁に穴の窓 / 1 横に続く窓の帯 / 2 縦の柱が通った硝子張り
                        float kind = floor(H1(floor(bc.xz) * 0.31 + 3.0) * 3.0);
                        float bay = kind < 0.5 ? 15.0 : (kind < 1.5 ? 26.0 : 19.0), flr = kind < 0.5 ? 15.0 : 18.0;
                        float nx = max(floor(w / bay), 3.0);
                        float2 q = float2(u / w * nx, P.y / flr);
                        float2 wi = floor(q), f = frac(q);
                        float2 m0 = kind < 0.5 ? float2(0.24, 0.32) : (kind < 1.5 ? float2(0.03, 0.36) : float2(0.1, 0.12));
                        float2 m1 = kind < 0.5 ? float2(0.76, 0.84) : (kind < 1.5 ? float2(0.97, 0.86) : float2(0.9, 0.97));
                        float edge = step(0.5, wi.x) * step(wi.x, nx - 1.5);
                        float glass = step(m0.x, f.x) * step(f.x, m1.x) * step(m0.y, f.y) * step(f.y, m1.y) * edge;
                        float area = (m1.x - m0.x) * (m1.y - m0.y) * edge;
                        float far = saturate((hit * px) / 9.0 - 0.35);
                        // 灯り: 階ごとに割合が違い、ほとんど真っ暗な棟もある。帯の窓は数間続けて灯る
                        float fl = H1(float2(wi.y, seed));
                        float busy = hr.x * hr.x;
                        float pr = 0.025 + busy * (0.10 + 0.75 * fl * fl * fl);
                        float2 room = kind > 0.5 && kind < 1.5 ? float2(floor(wi.x / 3.0), wi.y) : wi;
                        float3 hw = H3(room + seed * 11.0);
                        float on = step(1.0 - pr, hw.x);
                        float3 lamp = hw.y < 0.74 ? float3(1.0, 0.62, 0.30) : (hw.y < 0.93 ? float3(0.86, 0.9, 0.82) : float3(1.0, 0.13, 0.06));
                        // 灯った部屋: 天井の灯は上が明るく、ところどころ家具や人の影の高さで暗い
                        float inside = (0.35 + 0.65 * smoothstep(m0.y, m1.y, f.y)) * (0.7 + 0.3 * step(0.35 + 0.3 * hw.z, f.y));
                        // 灯っていない硝子: 映り込んだ空 (上の階ほど明るい)。窓の上の縁は影
                        float3 rf = reflect(d, hn);
                        float fres = 0.12 + 0.5 * pow(1.0 - saturate(dot(-d, hn)), 3.0);
                        float3 dark = float3(0.004, 0.004, 0.007) + Sky(float3(rf.x, abs(rf.y) * 0.4 + 0.02, rf.z)) * fres * (0.35 + 0.65 * saturate(P.y / 700.0));
                        dark *= 0.45 + 0.55 * smoothstep(m1.y, m1.y - 0.12, f.y);
                        float3 pane = lerp(dark, lamp * (0.35 + 0.75 * hw.z) * inside, on);
                        // 壁: 階の境の庇の影と、柱の縁
                        float3 skin = col * (1.0 - 0.45 * smoothstep(0.12, 0.0, f.y)) * (1.0 + 0.35 * step(0.93, f.y));
                        if (kind > 1.5) skin *= 1.25;
                        float3 farC = lerp(col, dark * 0.8 + lamp * 0.0 + float3(1.0, 0.62, 0.34) * pr * 0.55, area);
                        col = lerp(lerp(skin, pane, glass), farC, far);
                        // 地上の階の店の明かり (シャッターの下りた所が多い)
                        if (P.y < 22.0 && bh.y > 60.0)
                        {
                            float sh = step(0.74, H1(float2(floor(u / 34.0), seed + 1.7)));
                            col = lerp(col * 0.7, float3(1.0, 0.55, 0.24) * 0.7, sh * step(3.0, P.y) * step(P.y, 17.0) * (1.0 - far * 0.5));
                        }
                    }
                    // 足元は通りの灯りを受けて明るい
                    col += float3(1.0, 0.45, 0.16) * 0.10 * exp(-P.y / 70.0) * wall;
                }
                else if (tFloor < tGate && tFloor < 15000.0)
                {
                    dist = tFloor;
                    float3 P = ro + d * tFloor;
                    float2 r = abs(frac(P.xz / CELL + 0.5) - 0.5) * CELL;   // 通りの真ん中からの離れ
                    float n = tex2Dlod(_Noise, float4(P.xz * 0.0021, 0, 0)).r, n2 = tex2Dlod(_Noise, float4(P.xz * 0.0093, 0, 0)).r;
                    col = (RED * 0.045 + DUSK * 0.010 + 0.005) * (0.45 + 0.6 * n + 0.5 * n2);
                    float open = step(dot(P.xz, P.xz), PLAZA * PLAZA);
                    float ave = step(abs(P.x), AVENUE) * step(P.z, 0.0);
                    float fine = saturate(tFloor * px / 30.0 - 0.3);
                    // 街灯の光の溜まり: 普通の通りは両脇に互い違い・大通りは両端の歩道に沿って並ぶ。交差点と広場には無い
                    float2 pu = frac(P.zx / 150.0) - 0.5;
                    float2 pool = exp(-pu * pu * 34.0) * exp(-pow(r - 34.0, 2.0) / 700.0) * smoothstep(40.0, 110.0, r.yx);
                    float lampG = lerp(pool.x + pool.y, (exp(-r.x * r.x / 3000.0) + exp(-r.y * r.y / 3000.0)) * 0.26, fine) * (1.0 - open) * (1.0 - ave);
                    float ax = abs(P.x);
                    float row = exp(-pow(ax - 372.0, 2.0) / 2600.0);
                    lampG += row * lerp(exp(-pu.x * pu.x * 26.0), 0.45, fine) * ave * (1.0 - open) * 1.15;
                    col += float3(1.0, 0.5, 0.18) * 0.40 * lampG * (0.45 + 0.5 * n + 0.3 * n2);
                    // 白線と歩道の縁石
                    float lane = abs(frac(ax / 62.0 + 0.5) - 0.5) * 62.0;
                    float dash = step(lane, 1.6) * step(ax, 290.0) * step(0.55, frac(P.z / 72.0)) + step(abs(ax - 318.0), 2.5);
                    float small = (step(r.x, 2.0) * step(0.5, frac(P.z / 40.0)) + step(r.y, 2.0) * step(0.5, frac(P.x / 40.0))) * (1.0 - ave);
                    col += 0.06 * (dash * ave + small) * (1.0 - fine) * (1.0 - open);
                    // 濡れた路面: 浅い角度ほど、正面の幕の縞と空がにじんで映る
                    float fres = 0.04 + 0.75 * pow(1.0 - saturate(-d.y), 5.0);
                    float wet = smoothstep(0.35, 0.65, n * 0.6 + n2 * 0.4) * (ave + 0.4 * open);
                    float3 rd2 = float3(d.x + (n2 - 0.5) * 0.05, -d.y, d.z);
                    float3 mir = Sky(rd2) * 0.5;
                    if (d.z < 0.0)
                    {
                        float gx = P.x + rd2.x * ((-gate - P.z) / d.z);
                        float stripe = smoothstep(150.0, 190.0, fmod(abs(gx), 340.0)) * (1.0 - smoothstep(320.0, 340.0, fmod(abs(gx), 340.0)));
                        mir = float3(0.5, 0.5, 0.52) * stripe * 1.5;
                    }
                    col += mir * fres * wet;
                }
                else
                {
                    if (tGate < 1e8) discard;   // 幕の向こうは宇宙
                    dist = 1e6;
                    col = sky;
                }
                // 霞: 遠いほど地平の色へ溶ける。地面の近くほど濃い
                float y = ro.y + d.y * min(dist, 15000.0);
                float hz = 1.0 - exp(-dist / (4200.0 + 4.0 * max(y, 0.0)));
                if (dist < 1e5) col = lerp(col, lerp(hazeC, sky, 0.35), hz);
                col += float3(1.0, 0.06, 0.03) * beacon;
                float4 cp = mul(UNITY_MATRIX_VP, float4(_WorldSpaceCameraPos + d * min(dist, 60000.0), 1.0));
                float z = cp.z / cp.w;
                #if defined(UNITY_REVERSED_Z)
                depth = clamp(z, 1e-7, 1.0);
                #else
                depth = clamp(z * 0.5 + 0.5, 0.0, 0.9999999);
                #endif
                return fixed4(col, 1);
            }
            ENDCG
        }
    }
}
