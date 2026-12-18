// 床の上に置いた厚みのある絵 (床を這う根・ポータルの台座など) を、人と画素ごとに前後させて描くシェーダ。
// 色は Sprites/Default と同じに描き、同じ画素に奥行きを書く。奥行きは画素ごとに「その画素が床のどこに立っているか」
// (画面の y - 高さ) から、人と同じ決め方 ((床の y + 0.3636) / 1000) で出す。人の絵は奥行きを比べて描くので、
// 絵より奥に立つ人の足は絵に隠れ、手前に立つ人は絵の上に出る。
// 絵どうしの重なりは描く順 (板の z) のままにするため、色は既定では奥行きと比べない (_ZTest = Always)。
// 板の z は床の物 (部屋の絵・水・家具) より手前・人より奥にする (床の物が後から描かれると、書いた奥行きに隠れる)。
//   _DepthTex の R = 画面の y から床の位置までの長さ (R * _DScale + _DBias・地図の単位)。無ければ _DBias だけ
//   _DepthTex の G = 床からの高さ (G * _HScale)。水位 _Water より低い画素は描かない (奥行きだけを書く板で、沈んだ所の人を隠さない)
// _ColorMask = 0 で奥行きだけを書く (色は別の板が描く)。
Shader "MRP/FloorDepth"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _DepthTex ("Depth (R = offset to floor, G = height)", 2D) = "black" {}
        _DScale ("Offset scale", Float) = 0.5
        _DBias ("Offset bias", Float) = 0
        _HScale ("Height scale", Float) = 0.5
        _Water ("Water level (-1 = none)", Float) = -1
        _ColorMask ("Color mask", Float) = 15
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("ZTest", Float) = 8
        [HideInInspector] _RendererColor ("RendererColor", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
        [HideInInspector] _AlphaTex ("External Alpha", 2D) = "white" {}
        [HideInInspector] _EnableExternalAlpha ("Enable External Alpha", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" "CanUseSpriteAtlas" = "True" }
        Cull Off
        Lighting Off
        ZWrite On
        ZTest [_ZTest]
        ColorMask [_ColorMask]
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_instancing
            #pragma multi_compile _ ETC1_EXTERNAL_ALPHA
            // _MainTex・_Color・_RendererColor・_Flip (左右の反転) は本編の Sprites/Default と同じ物を使う
            #include "UnitySprites.cginc"

            sampler2D _DepthTex;
            float _DScale, _DBias, _HScale, _Water;

            struct v2fd { float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; float3 world : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };

            v2fd vert(appdata_t v)
            {
                v2fd o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float4 p = UnityFlipSprite(v.vertex, _Flip);
                o.world = mul(unity_ObjectToWorld, p).xyz;
                o.pos = UnityObjectToClipPos(p);
                o.uv = v.texcoord;
                o.color = v.color * _Color * _RendererColor;
                return o;
            }

            fixed4 frag(v2fd i, out float depth : SV_Depth) : SV_Target
            {
                fixed4 c = SampleSpriteTexture(i.uv) * i.color;
                // 透明な所は奥行きも書かない (縁の薄い所は書く: 人の輪郭に床の色の隙間を作らない)
                clip(c.a - 0.02);
                float4 d = tex2D(_DepthTex, i.uv);
                if (_Water >= 0.0) clip(d.g * _HScale - _Water);
                float floorY = i.world.y - (d.r * _DScale + _DBias);
                float4 q = mul(UNITY_MATRIX_VP, float4(i.world.x, i.world.y, (floorY + 0.3636) / 1000.0, 1.0));
                depth = q.z / q.w;
                #if !defined(UNITY_REVERSED_Z)
                depth = depth * 0.5 + 0.5;
                #endif
                c.rgb *= c.a;
                return c;
            }
            ENDCG
        }
    }
}
