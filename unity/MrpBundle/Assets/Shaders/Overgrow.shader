// うずくまった体が、根と花に呑まれて木へ変わっていく重ね絵。体の絵のすぐ手前に置く板 1 枚。
// 進み _Grow だけで、根の先・花びらの先まで切れ目なく伸びる (絵の枚数を持たない)。組み方は Overgrow.cginc。
// _BodyTex = 体の今の絵 (不透明さだけを使う: 体の外へは表皮を描かず、床の根は体の奥へ隠す)。
// _Ash (0〜1) = 色と顔 (バイザー) が消えて、誰だか分からないただの木になる。
// _Dry (0〜1) = 枯れて色が抜ける・_Fade = 全体の濃さ・_Crumble (0〜1) = 乾いて崩れる (模様の薄い所から消える)。
Shader "MRP/Overgrow"
{
    Properties
    {
        _ColorTex ("Layers", 2D) = "black" {}
        _TimeTex ("Birth", 2D) = "white" {}
        _Noise ("Noise", 2D) = "gray" {}
        _BodyTex ("Body sprite", 2D) = "black" {}
        _BodyRect ("Body uv (offset, scale per unit)", Vector) = (0,0,1,1)
        _BodyMin ("Body uv bounds", Vector) = (0,0,1,1)
        _Cell ("Cell origin and scale", Vector) = (0.376,0.6,0.31,0.374)
        _Tint ("Body color", Color) = (1,1,1,1)
        _Grow ("Growth", Float) = 0
        _Dry ("Dry", Float) = 0
        _Ash ("Ash (no color, no visor)", Float) = 0
        _Fade ("Fade", Float) = 1
        _Crumble ("Crumble", Float) = 0
        _Shell ("Body is gone (1 = the empty shell)", Float) = 0
        _Skin ("Bark skin left on the body", Float) = 1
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
            #include "Overgrow.cginc"
            sampler2D _BodyTex, _Noise;
            float4 _BodyRect, _BodyMin;
            float _Dry, _Fade, _Crumble, _Shell, _Skin, _Ash;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 p : TEXCOORD0; fixed4 color : COLOR; };
            // 絵の座標は uv から (板は左右に返されることがあり、頂点はまとめ描きで世界の座標になる)
            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.p = (v.uv - _Cell.xy) / _Cell.zw; o.color = v.color; return o; }

            fixed4 frag(v2f i) : SV_Target
            {
                FragLod(i.p);
                float2 b = _BodyRect.xy + i.p * _BodyRect.zw;
                float2 q = step(_BodyMin.xy, b) * step(b, _BodyMin.zw);
                float ink = tex2Dlod(_BodyTex, float4(b, 0, 0)).a * q.x * q.y;
                ink = smoothstep(0.2, 0.8, ink);
                float4 d = Ground(i.p, ink);
                ClimbOut(d, i.p, ink, 1);
                // 体が抜けた後の殻: 体のあった所は暗いうろになる
                Over(d, float3(0.035, 0.024, 0.02), ink * _Shell * 0.8 * saturate(_Grow * 3));
                Skin(d, i.p, ink * _Skin);
                // 顔: 胴の樹皮と根が上へ張り出してきて、バイザーの所も塞ぐ (下から閉じていく)
                if (_Ash > 0)
                {
                    float2 up = float2(0.10, -0.30);
                    float4 bark = Layer(CellUv(i.p + up), 0, 0);
                    fixed4 vine = Layer(CellUv(i.p + up * float2(-0.6, 0.8)), 0, 1);
                    float nz = tex2Dlod(_Noise, float4(i.p * 1.7, 0, 0)).r;
                    float close = smoothstep(0, 0.16, _Ash * 1.5 - (i.p.y + 0.35) * 0.75 - nz * 0.3) * ink * step(1.05, TimeA(CellUv(i.p)).r);
                    Over(d, max(bark.rgb, 0.06) * 0.62, close);
                    Over(d, vine.rgb * 0.8, vine.a * close);
                }
                ClimbOut(d, i.p, ink, 0);
                Limbs(d, i.p, ink);
                d *= InCell(CellUv(i.p));
                d.rgb = lerp(d.rgb, dot(d.rgb, float3(0.3, 0.59, 0.11)) * float3(0.80, 0.77, 0.73), _Ash);
                d.rgb *= 1 - _Dry * float3(0.35, 0.42, 0.5);
                float n = tex2Dlod(_Noise, float4(i.p * 0.9, 0, 0)).r;
                d *= _Fade * smoothstep(_Crumble * 1.25 - 0.25, _Crumble * 1.25, n + 0.12 * (i.p.y + 0.4) * -1 + 0.1);
                return d * i.color.a;
            }
            ENDCG
        }
    }
}
