// 3D の艦隊戦の映像: 宇宙に張られた幕の合わせ目から覗く、向こう側の夜の街。
// 幕の奥に置いた面を窓として扱い、カメラから画素への向きだけで遠くの景色を描く (面に絵を貼らないので、カメラが動くと
// 窓の向こうの景色がずれて見える): 夕暮れの残る地平・下から赤く照らされた雲・暗い星・遠い街の棟の影と窓の灯・地平の下に広がる街の灯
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
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = mul(unity_ObjectToWorld, v.vertex).xyz - _WorldSpaceCameraPos;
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

            fixed4 frag(v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float e = d.y;
                float az = atan2(d.x, d.z);
                float3 dusk = float3(1.0, 0.36, 0.10);
                float3 red = float3(0.42, 0.045, 0.05);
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
                    // 遠い棟の列 (奥) と近い棟の列 (手前)。奥は霞で地平の色へ溶け、手前はほぼ黒
                    float litF, litN;
                    float far = Skyline(az, e, 420.0, 0.045, 3.0, litF);
                    float near_ = Skyline(az, e, 150.0, 0.11, 41.0, litN);
                    float3 hazeC = dusk * 0.22 + red * 0.3;
                    c = lerp(c, hazeC * 0.55, far * 0.82);
                    c += float3(1.0, 0.66, 0.34) * (litF * 0.3);
                    c = lerp(c, float3(0.012, 0.006, 0.01), near_ * 0.96);
                    c += float3(1.0, 0.7, 0.4) * (litN * 0.6);
                }
                else
                {
                    // 地平より下: 見下ろした街の灯。視線を低い面へ落として升目で読む。遠いほど霞に溶ける
                    float2 P = d.xz / max(-e, 0.004) * 500.0;
                    float dist = length(P);
                    float haze = saturate(exp(-dist / 14000.0));
                    float3 ground = float3(0.01, 0.004, 0.006);
                    float2 cellp = P / 55.0;
                    float2 id = floor(cellp);
                    float2 f = frac(cellp) - 0.5;
                    float h2 = hash2(id);
                    // 家々の灯 (まばらな点) と通りの灯 (升目の線に沿って並ぶ)
                    float dot1 = step(0.55, h2) * saturate(1.0 - length(f - (float2(hash2(id + 3.0), hash2(id + 11.0)) - 0.5) * 0.6) / 0.16);
                    float street = saturate(1.0 - abs(f.x) / 0.05) * step(0.5, frac(cellp.y * 3.0)) * step(0.7, hash1(id.x + 2.0));
                    float3 lights = float3(1.0, 0.7, 0.36) * dot1 * 1.3 + float3(1.0, 0.5, 0.2) * street * 0.9;
                    // 遠くでは点が画素より小さくなるので、まとまった明るさへ寄せる
                    float fine = saturate(dist / 9000.0);
                    lights = lerp(lights, float3(1.0, 0.62, 0.3) * 0.12, fine);
                    float3 hz = dusk * 0.5 + red * 0.5;
                    c = lerp(hz * 0.9, ground + lights, haze * saturate(-e * 40.0 + 0.15));
                }
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
