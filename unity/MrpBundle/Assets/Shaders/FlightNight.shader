// 3D の艦隊戦の夜の街の空。カメラに付いた内向きの球に向きだけから描く: ほぼ黒い空・地平の街明かりの赤いにじみ・
// 下から赤く照らされた薄い雲・まばらで暗い星。地平より下は霞の色 (街の遠くが溶ける色) にそろえる
Shader "MRP/FlightNight"
{
    Properties
    {
        _Noise ("Noise", 2D) = "gray" {}
    }

    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite Off
        ZTest LEqual

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _Noise;
            float4 _MrpFltSky;
            float4 _MrpCity;
            #include "FlightLight.cginc"

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            float hash(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            // 化物が力を使う間の空気の揺らめき: x = 化物のまわりの熱の揺らぎの強さ・y = 衝撃の殻の広がった角度 (化物の向きからのラジアン)・
            // z = 殻の強さ。揺らぎは空気の屈折で向きがずれるだけなので、見えるのは化物の光の霞と雲がゆらぐこと
            float4 _MrpFltHaze;

            fixed4 frag(v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float shimmer = 0.0;
                float3 bd = normalize(_MrpFltBoss.xyz - _WorldSpaceCameraPos);
                float cb = dot(d, bd);
                // 化物から 85° より離れた空には揺らぎがほぼ届かないので、殻が無ければ何もしない (空の全画素の固定費を減らす)
                if (_MrpFltBoss.w > 0.0 && (_MrpFltHaze.x > 0.0 || _MrpFltHaze.z > 0.0) && (cb > 0.08 || _MrpFltHaze.z > 0.0))
                {
                    float ang = acos(clamp(cb, -1.0, 1.0));
                    float t = _Time.y;
                    // 熱の揺らぎ: 化物のまわりほど強く、化物より上の空へ昇りながら流れる
                    float up = saturate((d.y - bd.y) * 4.0 + 0.5);
                    float hz = _MrpFltHaze.x * exp(-ang / 0.5) * (0.5 + 0.5 * up);
                    // 揺らぎの模様はノイズの絵を 2 つの大きさで読み、上へ流す (規則的な格子に見えないよう向きの面をずらして重ねる)
                    float2 hp = float2(d.x + d.z * 0.37, d.y - d.z * 0.21) * 2.2;
                    float n1 = tex2D(_Noise, hp + float2(0.13 * t, -0.31 * t)).r * 2.0 - 1.0;
                    float n2 = tex2D(_Noise, hp * 2.7 + float2(-0.21 * t, -0.53 * t) + 0.37).r * 2.0 - 1.0;
                    n1 = n1 * 0.65 + n2 * 0.35;
                    n2 = tex2D(_Noise, hp * 1.9 + float2(0.47, -0.41 * t)).r * 2.0 - 1.0;
                    // 衝撃の殻: 化物の向きから外へ広がる薄い殻で、空気の濃さの段が向きを外へ曲げる
                    float sh = (ang - _MrpFltHaze.y) / 0.05;
                    float ring = _MrpFltHaze.z * exp(-sh * sh) * saturate(1.0 - _MrpFltHaze.y / 2.2);
                    float3 side = normalize(d - bd * cb + float3(1e-4, 0.0, 0.0));
                    d = normalize(d + float3(n1, n2 * 0.6 + abs(n1) * up * 0.5, n2) * (0.012 * hz) + side * (sh * ring * 0.012));
                    shimmer = hz * (0.55 * n1 + 0.45 * n2) + ring * (0.8 - 0.5 * sh);
                }
                float e = d.y;
                float3 fogC = _MrpFltSky.rgb;
                float3 c = float3(0.004, 0.0015, 0.003);
                // 地平の赤いにじみ (街の明かりが低い空気を照らす)
                c += fogC * exp(-max(e + 0.02, 0.0) * 9.0) * 1.05;
                // 下から照らされた薄い雲 (地平に近いほど明るい)
                if (e > 0.0)
                {
                    float2 uv = d.xz / (e + 0.12) * 0.11 + float2(_Time.y * 0.002, 0.0);
                    float n = tex2D(_Noise, uv).r * 0.65 + tex2D(_Noise, uv * 2.3 + 0.31).r * 0.35;
                    float cloud = smoothstep(0.52, 0.8, n) * exp(-e * 2.5);
                    c += float3(0.28, 0.03, 0.035) * cloud * 0.45 * (1.0 - _MrpCity.x * 0.7); // 停電で下からの照り返しが消える
                    // まばらな暗い星 (雲の切れ間だけ)
                    float3 a = abs(d);
                    float2 suv = a.y >= max(a.x, a.z) ? d.xz / a.y : (a.x >= a.z ? d.yz / a.x : d.xy / a.z);
                    float2 g = suv * 70.0;
                    float h = hash(float3(floor(g), 3.0));
                    float2 pos = float2(hash(float3(floor(g), 9.0)), hash(float3(floor(g), 21.0)));
                    float s = step(0.86, h) * saturate(1.0 - length(frac(g) - pos) / 0.07);
                    c += s * 0.35 * smoothstep(0.08, 0.35, e) * (1.0 - cloud);
                }
                else c = lerp(c, fogC, saturate(-e * 20.0));
                // 化物の光が霞と低い雲に散る (視線は空の果てまで)
                // 揺らいだ空気を通る光は明るさがまたたく (熱の揺らぎ) / 殻の縁で集まって明るむ (屈折の縁)
                c += BossScatter(_WorldSpaceCameraPos + d * 20000.0) * max(1.0 + shimmer * 0.9, 0.2);
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
