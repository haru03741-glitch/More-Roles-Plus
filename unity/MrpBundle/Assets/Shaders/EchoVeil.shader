// 時のこだまの間の画面: メインカメラが描き上げた絵 (視界の影まで含む) を写し、少しずれた景色を重ねて描き直す。
// 外側ほど色が抜けて冷たくなり、同じ景色がわずかに離れて二重に見える。真ん中はほとんど元のまま (人の色を見分けられるように)。
//   _On = 効き (0〜1)・_Drift = 二重のずれの向き (x, y)・_WaveA / _WaveB = 波紋 (今の半径, 幅, 強さ, 使わない)。半径は画面の高さを 2 とした長さ
// 描く順番は Overlay: メインカメラの他の物を全部描いた後に写す。HUD は別のカメラなので掛からない
Shader "MRP/EchoVeil"
{
    Properties
    {
        _On ("On", Range(0,1)) = 0
        _Drift ("Drift", Vector) = (1,0,0,0)
        _WaveA ("Wave A", Vector) = (0,1,0,0)
        _WaveB ("Wave B", Vector) = (0,1,0,0)
        _Aspect ("Aspect", Float) = 1.78
    }

    SubShader
    {
        Tags { "Queue" = "Overlay" "IgnoreProjector" = "True" "RenderType" = "Overlay" "PreviewType" = "Plane" }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest Always

        GrabPass { "_MrpEchoGrab" }

        Pass
        {
            Blend Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MrpEchoGrab;
            float4 _Drift, _WaveA, _WaveB;
            float _On, _Aspect;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float4 grab : TEXCOORD0; float2 p : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.grab = ComputeGrabScreenPos(o.pos);
                o.p = (v.uv - 0.5) * float2(2.0 * _Aspect, 2.0);
                return o;
            }

            // 水面の波紋 1 つ: 山の斜面で景色が外と内へずれ、山の背がわずかに光る
            float Wave(float4 w, float r)
            {
                float x = (r - w.x) / w.y;
                return x * exp(-x * x) * w.z;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.grab.xy / i.grab.w;
                float r = length(i.p);
                float2 dir = i.p / max(r, 0.001);
                float edge = smoothstep(0.35, 1.7, r);
                float push = Wave(_WaveA, r) + Wave(_WaveB, r);
                // p の単位 → 写した絵の座標
                float2 k = float2(0.5 / _Aspect, 0.5);
                float2 at = uv + dir * push * k;
                float2 off = _Drift.xy * (0.010 + 0.040 * edge) * _On * k;
                half3 c = tex2D(_MrpEchoGrab, at).rgb;
                half3 a = tex2D(_MrpEchoGrab, at + off).rgb;
                half3 b = tex2D(_MrpEchoGrab, at - off * 1.7).rgb;
                half part = (0.16 + 0.34 * edge) * _On;
                half3 m = lerp(c, (a + b) * 0.5, part);
                half g = dot(m, half3(0.3, 0.59, 0.11));
                half3 cold = g * half3(0.80, 0.97, 1.14) + half3(0.006, 0.012, 0.022);
                m = lerp(m, cold, (0.14 + 0.66 * edge) * _On);
                m *= 1.0 - 0.28 * edge * edge * _On;
                m += half3(0.55, 0.75, 0.95) * max(push, 0.0) * (0.25 + g) * 1.6;
                return fixed4(m, 1);
            }
            ENDCG
        }
    }
}
