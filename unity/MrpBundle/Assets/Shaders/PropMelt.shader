// マップの物 (家具・機械・小物の絵) が溶けて崩れる (マップが魔界の街へ変わり果てる時)。葬儀場が溶けて消える時と同じ流れ:
// 高い所から柔らかくなって沈み (列ごとに遅れが違い、速い列が先に垂れる)、床の近くで横へ広がって溜まり、
// 魔界の黒赤い液の色になって濡れた筋が照り、最後は溜まりが床へ引いて消える。
// _Melt 0..1 = 溶けた割合。_U0.._V1 = 絵が図集のどこにあるか (uv の四角)。_Seed = 物ごとのむら。
// 部屋の絵と同じくステンシルへ書くので、視界の外は本編と同じに暗くなる。
Shader "MRP/PropMelt"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite", 2D) = "white" {}
        _Noise ("Noise", 2D) = "gray" {}
        _Melt ("Melt", Float) = 0
        _U0 ("uv min x", Float) = 0
        _V0 ("uv min y", Float) = 0
        _U1 ("uv max x", Float) = 1
        _V1 ("uv max y", Float) = 1
        _Seed ("Seed", Float) = 0
        _MaskLayer ("Stencil Ref", Float) = 1
        _MaskComp ("Stencil Comp", Float) = 8
        _StencilPass ("Stencil Pass", Float) = 2
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "CanUseSpriteAtlas" = "True" }
        Cull Off Lighting Off ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Stencil { Ref [_MaskLayer] Comp [_MaskComp] Pass [_StencilPass] }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _MainTex, _Noise;
            float _Melt, _U0, _V0, _U1, _V1, _Seed;
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                float2 r0 = float2(_U0, _V0), rs = max(float2(_U1 - _U0, _V1 - _V0), 1e-5);
                float2 l = (i.uv - r0) / rs; // 絵の中の位置 (0..1・下が床)
                float m = _Melt;
                // 列ごとの遅れ (ゆるいむら) と、細い筋の速さ
                float lag = tex2D(_Noise, float2(l.x * 1.3 + _Seed, _Seed * 0.7)).r;
                float fine = tex2D(_Noise, float2(l.x * 7.0 + _Seed * 3.1, 0.31)).r;
                float k = saturate(m * 1.45 - lag * 0.45);
                k = k * k * (3 - 2 * k);
                // 列の高さが沈む (上の物ほど下へ流れる)。細い筋は先に垂れて低くなる
                float top = 1 - k * (0.86 + 0.14 * fine);
                float vs = l.y / max(top, 0.03);
                clip(1.001 - vs);
                // 床の近くは横へ広がって溜まる
                float pool = saturate(1 - l.y * 4.5) * k;
                float us = 0.5 + (l.x - 0.5) / (1 + pool * 0.5);
                fixed4 c = tex2D(_MainTex, r0 + float2(us, saturate(vs)) * rs) * i.color;
                // 溶けた所は魔界の黒赤い液になる (流れた量が多いほど濃い)
                float liq = saturate(k * 1.5);
                c.rgb = lerp(c.rgb, c.rgb * 0.28 + float3(0.2, 0.024, 0.02), liq * 0.82);
                // 流れ落ちる濡れた筋の照り
                float st = tex2D(_Noise, float2(l.x * 17 + _Seed, l.y * 1.6 + m * 2.6)).r;
                c.rgb += float3(0.55, 0.14, 0.09) * smoothstep(0.6, 0.82, st) * liq * 0.38;
                // 溶けきる前に溜まりが床へ引く
                c.a *= 1 - saturate((m - 0.78) / 0.22);
                clip(c.a - 0.004);
                return c;
            }
            ENDCG
        }
    }
}
