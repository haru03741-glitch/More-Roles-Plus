// 揺さぶられた天井から落ちる物 (1 回の衝撃 = 1 枚の網目)。動きは全部ここで時刻から決める (毎フレームの書き換えは要らない)。
//   頂点: 床に落ちる点・NORMAL = 落ち始めの高さ / 大きさ / 種類 (0 = 欠片・1 = 粉・2 = 火花)・uv = 板の角 (-1..1)・uv2 = 落ち始める時刻 / 種
Shader "MRP/HullDust"
{
    Properties
    {
        _Noise ("Noise", 2D) = "gray" {}
        _MaskLayer ("Stencil Ref", Float) = 1
        _MaskComp ("Stencil Comp", Float) = 8
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
        Stencil { Ref [_MaskLayer] Comp [_MaskComp] Pass Keep }
        Cull Off Lighting Off ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _Noise;
            float4 _MrpHullLoad;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; float2 uv2 : TEXCOORD1; };
            struct v2f { float4 pos : SV_POSITION; float4 a : TEXCOORD0; float4 b : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                float t = _MrpHullLoad.w - v.uv2.x, h0 = v.normal.x, size = v.normal.y, kind = v.normal.z, seed = v.uv2.y;
                float r1 = frac(seed * 17.13), r2 = frac(seed * 31.7), r3 = frac(seed * 57.9);
                float3 p = v.vertex.xyz;
                float h, ang, alpha = 1, sx = size, sy = size;
                if (kind < 0.5)
                {
                    // 欠片: 重さで落ち、床で 1 度小さく跳ねて止まる
                    float g = 9.0, T = sqrt(2 * h0 / g), v1 = g * T * 0.24, T2 = 2 * v1 / g, u = t - T;
                    h = t < T ? h0 - 0.5 * g * t * t : (u < T2 ? v1 * u - 0.5 * g * u * u : 0);
                    float roll = min(t, T + T2);
                    p.xy += float2(r1 - 0.5, (r2 - 0.5) * 0.5) * 0.5 * roll;
                    ang = (r3 - 0.5) * 22 * roll + seed * 6.28;
                    alpha = 1 - smoothstep(T + 2.4, T + 3.4, t);
                }
                else if (kind < 1.5)
                {
                    // 粉: ゆっくり下りながら広がって薄れる
                    float k = saturate(t / (1.5 + r1));
                    h = h0 * (1 - k) * (1 - 0.4 * k);
                    sx = size * (0.55 + 1.5 * k); sy = sx * 0.8;
                    p.x += (r2 - 0.5) * 0.5 * k;
                    ang = seed * 6.28 + (r3 - 0.5) * t;
                    alpha = smoothstep(0, 0.12, k) * (1 - k) * 0.5;
                }
                else
                {
                    // 火花: 切れた配線から散り、落ちながら消える (流れた向きへ細長く)
                    float a0 = seed * 6.28, sp = 1.2 + 2.2 * r1;
                    float2 vel = float2(cos(a0) * sp, 0.9 + r2 * 1.6);
                    h = max(0, h0 + vel.y * t - 4.5 * t * t);
                    p.x += vel.x * t;
                    float vy = vel.y - 9 * t;
                    ang = atan2(vy, vel.x);
                    sx = size * 2.6; sy = size * 0.55;
                    alpha = 1 - smoothstep(0.25 + 0.25 * r3, 0.5 + 0.3 * r3, t);
                    if (h <= 0) alpha = 0;
                }
                if (t < 0) alpha = 0;
                float c = cos(ang), s = sin(ang);
                float2 q = float2(v.uv.x * sx, v.uv.y * sy);
                p.xy += float2(c * q.x - s * q.y, s * q.x + c * q.y);
                p.y += h;
                if (alpha <= 0) p.xy = v.vertex.xy;   // 出ていない間は面積 0
                o.pos = UnityObjectToClipPos(float4(p, 1));
                o.a = float4(v.uv, kind, alpha);
                o.b = float4(seed, r1, r2, t);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float kind = i.a.z, a = i.a.w;
                clip(a - 0.004);
                float2 u = i.a.xy;
                if (kind < 0.5)
                {
                    // 角ばった板の欠片: 縁の線 + 明るい面 + 一段の影
                    float2 q = abs(u + float2(0.12 * u.y, 0.2 * u.x) * (i.b.y - 0.5) * 4);
                    float m = max(q.x * (0.95 + 0.5 * i.b.z), q.y * (1.35 - 0.5 * i.b.y));
                    m = max(m, (q.x + q.y) * 0.78);
                    float aa = fwidth(m);
                    float cov = 1 - smoothstep(0.96 - aa, 0.96, m);
                    fixed3 c = u.y < -0.15 * u.x ? fixed3(0.34, 0.36, 0.41) : fixed3(0.5, 0.53, 0.58);
                    c = lerp(c, fixed3(0.086, 0.086, 0.094), smoothstep(0.6 - aa, 0.6, m));
                    return fixed4(c, cov * a);
                }
                if (kind < 1.5)
                {
                    float n = tex2D(_Noise, u * 0.28 + i.b.x * 3.7).r;
                    float r = length(u);
                    float cov = smoothstep(1, 0.35, r + (n - 0.5) * 0.9);
                    return fixed4(fixed3(0.56, 0.56, 0.58), cov * a);
                }
                float m2 = length(float2(u.x, u.y));
                float cov2 = smoothstep(1, 0.5, m2);
                return fixed4(lerp(fixed3(1, 0.5, 0.14), fixed3(1, 0.95, 0.8), smoothstep(0.6, 0.1, m2)), cov2 * a);
            }
            ENDCG
        }
    }
}
