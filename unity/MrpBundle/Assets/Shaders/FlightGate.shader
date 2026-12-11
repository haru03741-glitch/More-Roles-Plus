// 3D の艦隊戦の映像: 宇宙に張られた幕の合わせ目から覗く、向こう側の夜の街。
// 幕のずっと奥に置いた大きな面を窓として扱い、カメラの位置から画素へ引いた線で向こう側の景色を切る。
// 棟の列は幕からの奥行きが違う 3 枚の面、街の灯は低い地面の上にあるので、カメラが動くと手前の棟ほど大きくずれ、
// 奥へ伸びる通りの灯が 1 点へ集まって見える。空 (夕暮れの残り・雲・星・いちばん遠い棟の影) だけは向きで描く
Shader "MRP/FlightGate"
{
    Properties
    {
        _Noise ("Noise", 2D) = "gray" {}
    }

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _Noise;

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float3 op : TEXCOORD0; float3 ro : TEXCOORD1; };

            // 面は幕の DC 奥に置いてある (形の座標: x = 横・y = 高さ・z = 奥)。地面は幕の真ん中の高さから GROUND 下
            #define DC 3200.0
            #define GROUND -1500.0

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.op = v.vertex.xyz;
                o.ro = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1.0)).xyz;
                return o;
            }

            float hash1(float n) { return frac(sin(n * 12.9898) * 43758.5453); }
            float hash2(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

            // 遠い街の棟の列: 方位を幅ごとに区切り、区切りごとの高さまでを棟の影にする。返り = 影の中か (0/1)・窓の灯の明るさ
            float Skyline(float az, float e, float cols, float tall, float seed, out float lit)
            {
                float g = az * cols;
                float col = floor(g);
                float h = hash1(col + seed);
                // 高い棟はまばら (ほとんどは低く、時々高い)
                float top = tall * (0.12 + 0.88 * h * h * h) * step(0.18, hash1(col * 1.7 + seed + 5.0));
                float inside = step(0.0, e) * step(e, top);
                // 窓: 棟の中を縦横に区切り、まばらに灯す。棟の端の 1 列は壁
                float fx = frac(g);
                float2 w = float2(floor(fx * 4.0), floor(e / (tall * 0.035)));
                float on = step(0.8, hash2(w + float2(col * 3.1 + seed, 0.0)));
                float cell = step(0.15, frac(fx * 4.0)) * step(0.3, frac(e / (tall * 0.035)));
                lit = inside * on * cell * step(0.12, fx) * step(fx, 0.88);
                return inside;
            }

            // 幕から depth 奥に立つ棟の列を、カメラからの線で切る。棟は幅と同じ奥行きの箱で、正面のほかに、カメラの側を向いた
            // 側面も見える (横から覗くほど側面が広く見え、カメラが動くと正面との割合が変わる)。
            // 返り = 棟の中か (0/1)・lit = 窓の灯の明るさ・shade = 面の明るさ (正面 1・側面は暗い)・base = 足元からの高さ
            void Tower(float col, float colW, float tall, float seed, out float cx, out float hw, out float top)
            {
                float h = hash1(col + seed);
                // 棟ごとに幅と高さが違い、所々は空き地 (奥の列が覗く)
                top = GROUND + tall * (0.16 + 0.84 * h * h) * step(0.22, hash1(col * 1.7 + seed + 5.0));
                hw = colW * (0.28 + 0.16 * hash1(col * 2.3 + seed + 9.0));
                cx = (col + 0.5) * colW;
            }

            float Windows(float2 q, float col, float seed, float fine)
            {
                // 階ごとに灯っている割合が違う (明るい階と暗い階がある)。細かくなりすぎたら、まとまった明るさへ寄せる
                float2 id = floor(q);
                float floorOn = hash1(id.y * 1.31 + col * 7.7 + seed);
                float on = step(1.0 - 0.55 * floorOn * floorOn - 0.08, hash2(id + float2(col * 3.1 + seed, 0.0)));
                float cell = step(0.22, frac(q.x)) * step(0.4, frac(q.y));
                return lerp(on * cell, 0.09, fine);
            }

            float Row(float3 ro, float3 rd, float depth, float colW, float tall, float seed, out float lit, out float shade, out float base)
            {
                float zf = depth - DC;
                float3 P = ro + rd * ((zf - ro.z) / max(rd.z, 1e-4));
                float slope = rd.x / max(rd.z, 1e-4), rise = rd.y / max(rd.z, 1e-4);
                float g = P.x / colW;
                float col = floor(g);
                float cx, hw, top;
                Tower(col, colW, tall, seed, cx, hw, top);
                float fineY = saturate(fwidth(P.y) / 9.0 * 1.4);
                lit = 0.0; shade = 1.0; base = P.y - GROUND;
                // 正面
                if (abs(P.x - cx) < hw && P.y > GROUND && P.y < top)
                {
                    lit = Windows(float2((P.x - cx + hw) / 7.0, (P.y - GROUND) / 9.0), col, seed, fineY);
                    return 1.0;
                }
                // 側面: 線が正面の面を棟の外で抜けた後、奥へ進むうちに横の壁へ当たる。線の進む側にある棟 (この升か隣の升) を見る
                float side = slope > 0.0 ? 1.0 : -1.0;
                for (int k = 0; k < 2; k++)
                {
                    float c2 = col + side * k;
                    Tower(c2, colW, tall, seed, cx, hw, top);
                    float wall = cx - side * hw;
                    float dz = (wall - P.x) / (slope + side * 1e-5);
                    if (dz > 0.0 && dz < 2.0 * hw)
                    {
                        float y = P.y + rise * dz;
                        if (y > GROUND && y < top)
                        {
                            lit = Windows(float2(dz / 7.0, (y - GROUND) / 9.0), c2 + 0.5, seed, fineY) * 0.45;
                            shade = 0.45;
                            base = y - GROUND;
                            return 1.0;
                        }
                    }
                }
                return 0.0;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 ro = i.ro;
                float3 d = normalize(i.op - ro);
                float e = d.y;
                float az = atan2(d.x, d.z);
                float3 dusk = float3(1.0, 0.36, 0.10);
                float3 red = float3(0.42, 0.045, 0.05);
                float3 hazeC = dusk * 0.22 + red * 0.3;
                float3 c = float3(0.006, 0.003, 0.008);
                float up = max(e, 0.0);
                // 夕暮れの残り: 地平のすぐ上に細く明るい帯、その上に深い赤が広く残る
                c += dusk * (1.25 * exp(-up * 16.0)) + red * (0.55 * exp(-up * 3.2));
                if (e > 0.0)
                {
                    // 下から照らされた薄い雲の筋
                    float2 uv = d.xz / (e + 0.1) * 0.09 + float2(_Time.y * 0.0015, 0.0);
                    float n = tex2D(_Noise, uv).r * 0.65 + tex2D(_Noise, uv * 2.3 + 0.31).r * 0.35;
                    float cloud = smoothstep(0.5, 0.8, n) * exp(-e * 2.2);
                    c = c * (1.0 - cloud * 0.55) + (dusk * 0.5 + red) * (cloud * 0.5 * exp(-e * 4.0)) + float3(0.02, 0.006, 0.01) * cloud;
                    // 暗い星
                    float2 g = float2(az * 60.0, e * 90.0);
                    float h = hash2(floor(g));
                    float2 pos = float2(hash2(floor(g) + 7.0), hash2(floor(g) + 19.0));
                    float s = step(0.9, h) * saturate(1.0 - length(frac(g) - pos) / 0.09);
                    c += s * 0.5 * smoothstep(0.1, 0.4, e) * (1.0 - cloud);
                    // いちばん遠い棟の影 (地平に貼り付いて動かない)
                    float litF;
                    float far = Skyline(az, e, 420.0, 0.03, 3.0, litF);
                    c = lerp(c, hazeC * 0.6, far * 0.7);
                    c += float3(1.0, 0.66, 0.34) * (litF * 0.2);
                }
                // 地面: 見下ろした街の灯。線が地面に届いた所を升目で読む。奥へ伸びる大通りと横切る通りに灯が並ぶ
                if (d.y < -1e-4)
                {
                    float3 P = ro + d * ((GROUND - ro.y) / d.y);
                    float2 G = float2(P.x, max(P.z + DC, 0.0));
                    float dist = length(P - ro);
                    float haze = exp(-dist / 16000.0);
                    float2 cellp = G / 70.0;
                    float2 id = floor(cellp);
                    float2 f = frac(cellp) - 0.5;
                    float h2 = hash2(id);
                    float fine = saturate(max(fwidth(cellp.x), fwidth(cellp.y)) * 1.2);
                    float dot1 = step(0.5, h2) * saturate(1.0 - length(f - (float2(hash2(id + 3.0), hash2(id + 11.0)) - 0.5) * 0.6) / 0.18);
                    float ave = saturate(1.0 - abs(frac(G.x / 560.0) - 0.5) * 560.0 / 10.0) * step(0.45, frac(G.y / 64.0));
                    float cross_ = saturate(1.0 - abs(frac(G.y / 780.0) - 0.5) * 780.0 / 10.0) * step(0.45, frac(G.x / 64.0));
                    float3 lights = float3(1.0, 0.7, 0.36) * dot1 * 1.2 + float3(1.0, 0.52, 0.2) * (ave * 1.5 + cross_ * 1.1);
                    lights = lerp(lights, float3(1.0, 0.6, 0.3) * 0.16, fine);
                    float3 ground = float3(0.012, 0.005, 0.007) + lights;
                    c = lerp(hazeC * 1.6, ground, haze);
                }
                // 棟の列を奥から手前へ重ねる。奥ほど霞で夕暮れの色へ溶け、手前はほぼ黒い影に窓の灯。
                // 足元は街の灯の霞で明るく、上へ行くほど暗い (足元の霞に棟が沈む)。側面は正面より明るさが落ちる
                float l3, l2, l1, s3, s2, s1, b3, b2, b1;
                float r3 = Row(ro, d, 7600.0, 300.0, 4600.0, 71.0, l3, s3, b3);
                float r2 = Row(ro, d, 3900.0, 230.0, 3900.0, 23.0, l2, s2, b2);
                float r1 = Row(ro, d, 1700.0, 190.0, 3600.0, 41.0, l1, s1, b1);
                float3 glow = dusk * 0.30 + red * 0.25;
                float3 w3 = hazeC * (0.38 + 0.16 * s3) + glow * (0.9 * exp(-b3 / 900.0));
                float3 w2 = hazeC * (0.10 + 0.14 * s2) + float3(0.01, 0.005, 0.008) + glow * (0.6 * exp(-b2 / 700.0));
                float3 w1 = float3(0.008, 0.004, 0.007) + hazeC * (0.07 * s1) + glow * (0.4 * exp(-b1 / 500.0));
                c = lerp(c, w3, r3 * 0.9) + float3(1.0, 0.66, 0.34) * (l3 * 0.3);
                c = lerp(c, w2, r2 * 0.96) + float3(1.0, 0.68, 0.36) * (l2 * 0.5);
                c = lerp(c, w1, r1 * 0.985) + float3(1.0, 0.72, 0.42) * (l1 * 0.75);
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
