// 3D の艦隊戦の光弾。C++ が 1 発 4 頂点の板 (カメラへ向けた細長い四角) を書く。uv.x = 後ろ 0 → 前 1・uv.y = 幅。
// 色は頂点の色。頭は白く熱い芯で、後ろへ細く薄れる尾を引く (速く動く光る物が 1 コマの間に流れた跡)。
// 芯のまわりに色のにじみ。板は芯の 2.4 倍の幅がある。足し算で重ねる (暗い背景の宇宙なので足し算でもつぶれない)
Shader "MRP/FlightBolt"
{
    Properties { }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite Off
        ZTest LEqual
        Blend One One, Zero One

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            float _MrpFltHdr;      // 画面の仕上げが有効な時 1 (光る物を 1 より明るく書き、光のにじみに拾わせる)

            struct appdata { float4 vertex : POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                float x = i.uv.x;
                // 尾へ向かって細くなる (頭の太さの 3 割まで)
                float y = abs(i.uv.y * 2.0 - 1.0) * 2.4 / (0.3 + 0.7 * smoothstep(0.0, 0.8, x));
                // 頭は丸く閉じ、尾は後ろへなだらかに薄れる
                float along = pow(x, 1.4) * (1.0 - smoothstep(0.88, 1.0, x));
                float core = saturate(1.0 - y * 1.7);
                float halo = exp(-y * y * 1.3) * 0.55 + exp(-y * 1.1) * 0.2;
                halo *= saturate(2.4 - y) ;
                // 芯は画面の仕上げで強くにじむ明るさ (白く飛ぶ)・にじみは弾の色
                float3 c = i.color.rgb * halo * (1.0 + _MrpFltHdr) + (0.5 + 0.5 * i.color.rgb) * (core * core * (1.2 + 2.6 * _MrpFltHdr));
                return half4(c * along, 1);
            }
            ENDCG
        }
    }
}
