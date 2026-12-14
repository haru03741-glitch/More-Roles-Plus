// マップの船の外に、3D の街を映した絵 (_MainTex・画面と同じ形) を敷く。板は船体より奥に置き、絵は画面の位置でそのまま引く。
// _Flip = 1 でマップの左右反転に合わせて絵を裏返す。現れる時・消える時は、船首の側から燃え広がるように入れ替わる (_Show 0..1)
Shader "MRP/OuterCity"
{
    Properties
    {
        _MainTex ("City", 2D) = "black" {}
        _Noise ("Noise", 2D) = "gray" {}
        _Flip ("Flip x", Float) = 0
        _Show ("Shown", Float) = 1
        _Front ("Reveal line: x at 0, x at 1", Vector) = (0,0,0,0)
        _Gain ("Exposure", Float) = 1.5
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
        Cull Off Lighting Off ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex, _Noise;
            float4 _MainTex_TexelSize, _Front;
            float _Flip, _Show, _Gain;
            struct v2f { float4 pos : SV_POSITION; float4 sp : TEXCOORD0; float2 world : TEXCOORD1; };
            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.sp = ComputeScreenPos(o.pos);
                o.world = mul(unity_ObjectToWorld, v.vertex).xy;
                return o;
            }
            float3 Bright(float2 uv) { float3 c = tex2D(_MainTex, uv).rgb; return max(min(c, 6) - 0.45, 0); }
            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.sp.xy / i.sp.w;
                if (_Flip > 0.5) uv.x = 1 - uv.x;
                float3 c = max(min(tex2D(_MainTex, uv).rgb, 6), 0);
                // 灯のにじみ
                float2 t = _MainTex_TexelSize.xy;
                float3 b = 0;
                b += Bright(uv + t * float2(2.5, 0.8)) + Bright(uv + t * float2(-2.5, -0.8)) + Bright(uv + t * float2(0.8, -2.5)) + Bright(uv + t * float2(-0.8, 2.5));
                b += (Bright(uv + t * float2(6, -3)) + Bright(uv + t * float2(-6, 3)) + Bright(uv + t * float2(3, 6)) + Bright(uv + t * float2(-3, -6))) * 0.6;
                c += b * 0.16;
                c = 1 - exp(-c * _Gain);
                // 入れ替わりの前線
                float p = (i.world.x - _Front.x) / (_Front.y - _Front.x);
                float n = tex2D(_Noise, i.world * 0.09).r * 0.75 + tex2D(_Noise, i.world * 0.5).r * 0.25;
                float s = _Show * 1.6 - (p + (n - 0.5) * 0.7 + 0.3);
                clip(s);
                float rim = saturate(1 - s * 9) * step(_Show, 0.999);
                c = lerp(c, float3(1, 0.3, 0.12), rim * rim);
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
