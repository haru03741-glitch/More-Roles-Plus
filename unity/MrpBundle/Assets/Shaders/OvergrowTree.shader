// 根に呑まれた体のまわりを太い根がねじり上がり、1 本の木になる板。進み _Rise だけで、裾から梢まで切れ目なく伸びる。
// _TreeTex = 2×1 の升 (左 幹の芯より奥の半分 / 右 手前の半分)。_TreeTime = R 奥・G 手前 の、その画素が現れる進み。
// _Side: 0 = 奥の半分 (体の後ろに置く板・床の影も描く) / 1 = 手前の半分 (体の手前に置く板)
Shader "MRP/OvergrowTree"
{
    Properties
    {
        _TreeTex ("Trunk (back, front)", 2D) = "black" {}
        _TreeTime ("Birth (back, front)", 2D) = "white" {}
        _Side ("0 = back half, 1 = front half", Float) = 0
        _Rise ("Growth", Float) = 0
        _Fade ("Fade", Float) = 1
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _TreeTex, _TreeTime;
            float _Side, _Rise, _Fade;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.uv; o.color = v.color; return o; }

            // 升の縁の外の画素が混ざらないよう、内側へ寄せて引く
            fixed4 Half_(float2 c, float lod) { c = clamp(c, 0.004, 0.996); return tex2Dlod(_TreeTex, float4((c.x + _Side) * 0.5, c.y, 0, lod)); }
            float Born(float2 c, float soft)
            {
                float2 t = tex2Dlod(_TreeTime, float4(clamp(c, 0.004, 0.996), 0, 0)).rg * (255.0 / 250.0);
                return smoothstep(-soft, soft, _Rise - lerp(t.r, t.g, _Side));
            }
            void Over(inout float4 d, float3 c, float a) { d = float4(c * a + d.rgb * (1 - a), a + d.a * (1 - a)); }

            fixed4 frag(v2f i) : SV_Target
            {
                float lod = max(0, log2(max(length(ddx(i.uv)) , length(ddy(i.uv))) * 600.0) - 0.4);
                float4 d = 0;
                // 床へ落ちるぼやけた影 (奥の板だけ・裾のまわり)
                float2 f = i.uv + float2(-0.02, 0.035);
                Over(d, 0, Half_(f, 4.5).a * Born(f, 0.10) * 0.55 * (1 - _Side) * smoothstep(0.42, 0.22, i.uv.y));
                // 手前の根が後ろへ落とす影
                float2 s = i.uv + float2(-0.010, 0.012);
                Over(d, 0, Half_(s, lod + 1).a * Born(s, 0.02) * 0.40);
                fixed4 c = Half_(i.uv, lod);
                // 灰色の木 (呑まれた体と同じ色の抜け方)。奥の半分は暗い
                float g = dot(c.rgb, float3(0.3, 0.59, 0.11));
                float3 wood = lerp(c.rgb, g * float3(0.80, 0.77, 0.73), 0.75) * lerp(0.42, 0.72, _Side);
                Over(d, wood, c.a * Born(i.uv, 0.014));
                return d * _Fade * i.color.a;
            }
            ENDCG
        }
    }
}
