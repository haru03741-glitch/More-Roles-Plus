// マップが魔界の赤い街へ変わり果てる見た目 (部屋の絵の手前・家具と人より奥に敷く、マップ全体を覆う 1 枚の板)。
// _Mask (世界の座標・_MaskRect) = マップの形: R = 床 (ならした 0..1)・G = 面の中の高さ (0 = 床の線・1 = 面の上端)・
//   B = 面 (1 = 壁の面・0.5 = 床に立つ机などの側面)・A = 建物の中 (床・面・壁や机の上。0 = 建物の外)。
// _Melt (同じ範囲) = その場所が溶け始める時刻 (0..1)。_T がそこを越えた所から、焼けた縁を立てて入れ替わる。
// パス 1: 建物の外 = 足元の遥か下の 3D の街 (_City・画面と同じ形の絵を画面の位置で引く)。視界の暗さは受けない (本編の宇宙や空と同じ)。
// パス 2: 建物 = 屋上の床 (_Roof)・ビルの壁 (_Facade・縦は面の高さへ伸ばす)・壁の上は笠木。
//   床に立つ机などは、屋上に据えた設備の塊 (コンクリートの天面と、下へ暗くなる側面) にする。
//   部屋の絵と同じくステンシルへ _MaskLayer を書く。
// _Outside = 1 (エアシップ: 船ごと呼ばれる) は部屋の絵の奥に敷き、パス 1 の街だけを全面に描く (窓の外の空が街になる)。
Shader "MRP/MakaiGround"
{
    Properties
    {
        _Mask ("Map shape", 2D) = "black" {}
        _Melt ("Melt time", 2D) = "white" {}
        _MaskRect ("Mask rect (xy min, zw 1/size)", Vector) = (0,0,1,1)
        _Roof ("Roof tile", 2D) = "gray" {}
        _Facade ("Facade tile", 2D) = "gray" {}
        _Tile ("Tile periods (roof x, roof y, facade x, -)", Vector) = (6, 4.5, 4, 0)
        _City ("City below", 2D) = "black" {}
        _Noise ("Noise", 2D) = "gray" {}
        _T ("Progress", Float) = 0
        _Edge ("Front width", Float) = 0.045
        _Gain ("City exposure", Float) = 1.6
        _Outside ("Sky only (1 = behind the room art, city everywhere)", Float) = 0
        _MaskLayer ("Stencil Ref", Float) = 1
        _MaskComp ("Stencil Comp", Float) = 8
        _StencilPass ("Stencil Pass", Float) = 2
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
        Cull Off Lighting Off
        Blend SrcAlpha OneMinusSrcAlpha

        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _Mask, _Melt, _Roof, _Facade, _City, _Noise;
        float4 _MaskRect, _Tile, _City_TexelSize;
        float _T, _Edge, _Gain, _Outside;
        struct v2f { float4 pos : SV_POSITION; float4 sp : TEXCOORD0; float2 world : TEXCOORD1; };
        v2f vert(appdata_base v)
        {
            v2f o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.sp = ComputeScreenPos(o.pos);
            o.world = mul(unity_ObjectToWorld, v.vertex).xy;
            return o;
        }
        // 入れ替わりの進み (0 = 元のマップ・1 = 魔界) と焼けた縁の強さ
        float2 Front(float2 world, float2 uv)
        {
            float at = tex2D(_Melt, uv).r;
            float n = tex2D(_Noise, world * 0.11).r * 0.7 + tex2D(_Noise, world * 0.6).r * 0.3;
            float s = (_T - at - (n - 0.5) * 0.05) / _Edge;
            if (at > 0.995) s = -1; // 溶けない所 (乗り込む部屋)
            float a = saturate(s);
            float rim = saturate(1 - abs(s - 0.3) * 4.5);
            return float2(a, rim * rim * step(_T, 0.999));
        }
        float3 Ember(float rim, float2 world)
        {
            float f = tex2D(_Noise, world * 1.7 + _T * 3).r;
            // 燻った熾火 (暗い赤橙・場所でむら)。炎の帯に見えない明るさに抑える
            return float3(0.62, 0.13, 0.04) * rim * (0.45 + 0.75 * f * f);
        }
        float3 Bright(float2 uv) { float3 c = tex2D(_City, uv).rgb; return max(min(c, 6) - 0.45, 0); }
        ENDCG

        // 1: 建物の外 = 足元の 3D の街
        Pass
        {
            ZWrite On
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = (i.world - _MaskRect.xy) * _MaskRect.zw;
                float4 m = tex2D(_Mask, uv);
                float2 f = Front(i.world, uv);
                clip(f.x + f.y - 0.004);
                // エアシップ (部屋の絵の奥に敷く) は窓の外の空がどこでも街
                clip(max(0.5 - m.a, _Outside - 0.5));
                float2 suv = i.sp.xy / i.sp.w;
                float3 c = max(min(tex2D(_City, suv).rgb, 6), 0);
                float2 t = _City_TexelSize.xy;
                float3 b = Bright(suv + t * float2(2.5, 0.8)) + Bright(suv + t * float2(-2.5, -0.8)) + Bright(suv + t * float2(0.8, -2.5)) + Bright(suv + t * float2(-0.8, 2.5));
                c += b * 0.16;
                c = 1 - exp(-c * _Gain);
                // 建物の縁のすぐ外は、縁が落とす影で少し暗い
                float shade = saturate(m.a * 2.2) * (1 - _Outside);
                c *= 1 - shade * 0.55;
                c += Ember(f.y, i.world);
                return fixed4(c, max(f.x, f.y));
            }
            ENDCG
        }

        // 2: 建物 = 屋上の床・ビルの壁・笠木
        Pass
        {
            ZWrite On
            Stencil { Ref [_MaskLayer] Comp [_MaskComp] Pass [_StencilPass] }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = (i.world - _MaskRect.xy) * _MaskRect.zw;
                float4 m = tex2D(_Mask, uv);
                float2 f = Front(i.world, uv);
                clip(0.5 - _Outside);
                float aa = fwidth(m.a) * 0.75 + 1e-4;
                float inside = saturate((m.a - 0.5) / aa + 0.5);
                float a = max(f.x, f.y) * inside;
                clip(a - 0.02);
                float3 roof = tex2D(_Roof, i.world / _Tile.xy).rgb;
                // 壁の面: 横は世界の座標で巻き戻し、縦は面の中の高さ (下の水切りが床の線・上の笠木が面の上端)
                float3 wall = tex2D(_Facade, float2(i.world.x / _Tile.z, clamp(m.g, 0.02, 0.98))).rgb;
                // 壁や机の上 (床でも面でもない建物の中) = 笠木と設備の天面: 屋上の床より少し暗く、上からの赤い照りを足す
                float3 top = roof * 0.62 + float3(0.06, 0.014, 0.01);
                // 机などの側面: 天面の色から下へ暗くなる
                float3 side = roof * lerp(0.22, 0.48, saturate(m.g));
                float floorK = saturate((m.r - 0.5) * 6 + 0.5);
                float faceK = saturate(m.b * 8 - 0.5) * (1 - floorK);
                float wallK = saturate((m.b - 0.75) * 8 + 0.5);
                float3 c = lerp(lerp(top, lerp(side, wall, wallK), faceK), roof, floorK);
                // 床の端 (壁の面や建物の外へ落ちる所) は少し暗く沈める
                float edge = saturate((0.75 - m.r) * 3) * floorK;
                c *= 1 - edge * 0.35;
                c += Ember(f.y, i.world);
                return fixed4(c, a);
            }
            ENDCG
        }
    }
}
