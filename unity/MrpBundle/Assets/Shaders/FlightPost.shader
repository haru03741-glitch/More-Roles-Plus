// 3D の艦隊戦の画面の仕上げ。3D のカメラは画面へ直接描かず、明るさの幅の広い RenderTexture へ描き、ここで画面へ出す。
// 光のにじみ (ブルーム): 明るい所だけを取り出して縮めながらぼかし (縮めるごとに斜め 4 点 + 中心の dual filter)、
// 広げながら足し戻す。小さい画面で何段もぼかすので、広いにじみでも 1 画素あたりの読みは数回で済む (スマホ向けの作り)。
// 光の筋: 化物の光を霞と煙が散らす分を、化物より奥の明るさ (3D の描き先の α = 奥か手前か) を化物の画面の位置から
// 放射に集めて作る。手前の花びらや建物は α が 0 なので、光を遮った所が筋の影になる。
// 仕上げ: 低い解像度で描いた時は縁を立てて広げ (近くの 4 画素で上限と下限を挟み、輪郭が光らないようにする)、
// にじみと筋を足して、明るすぎる所だけをなだらかに白へ寄せる (暗い所と中くらいの色は元のまま)。
// 頂点はそのまま画面の座標 (0..1) で、行列を通さない。RenderTexture へ描く時に上下が返る環境では _ProjectionParams.x が -1。
Shader "MRP/FlightPost"
{
    Properties
    {
        _MainTex ("Source", 2D) = "black" {}
        _Base ("Same level", 2D) = "black" {}
        _Bloom ("Bloom", 2D) = "black" {}
        _Shafts ("Shafts", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "Queue" = "Overlay" "RenderType" = "Opaque" }
        ZTest Always
        ZWrite Off
        Cull Off

        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex, _Base, _Bloom, _Shafts;
        float4 _MainTex_TexelSize;
        float4 _Post;   // x = 取り出す明るさの境 / y = 境の前後のなだらかさ / z = にじみの強さ / w = 明るさの倍率
        float4 _Post2;  // xy = 化物の光の画面の位置 / z = 筋の強さ (画面の外・見えない時は 0) / w = 縁を立てる強さ
        float4 _Post3;  // x = 筋を集める長さ / y = 光の大きさ (画面の高さに対する割合) / z = 縦横比 / w = 筋の 1 歩ごとの減り
        float4 _SunCol; // 筋の色

        struct appdata { float4 vertex : POSITION; };
        struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

        v2f vert(appdata v)
        {
            v2f o;
            float2 p = v.vertex.xy * 2.0 - 1.0;
            o.pos = float4(p.x, p.y * _ProjectionParams.x, 0.0, 1.0);
            o.uv = v.vertex.xy;
            return o;
        }

        half Luma(half3 c) { return dot(c, half3(0.2126, 0.7152, 0.0722)); }

        // 画素ごとに決まった揺らぎ (0..1)。歩みの始まりと階調の段を散らす
        float Ign(float2 px) { return frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715)))); }
        ENDCG

        // 0: 明るい所を取り出して半分に縮める。4 点を明るさで重み付けして足し、1 画素だけ光る点 (細い縁の照り) が
        // 縮めた画面の上で点滅しないようにする
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            half4 frag(v2f i) : SV_Target
            {
                float2 t = _MainTex_TexelSize.xy;
                half3 a = tex2D(_MainTex, i.uv + t * float2(-1, -1)).rgb;
                half3 b = tex2D(_MainTex, i.uv + t * float2(1, -1)).rgb;
                half3 c = tex2D(_MainTex, i.uv + t * float2(-1, 1)).rgb;
                half3 d = tex2D(_MainTex, i.uv + t * float2(1, 1)).rgb;
                half wa = 1.0 / (1.0 + Luma(a)), wb = 1.0 / (1.0 + Luma(b)), wc = 1.0 / (1.0 + Luma(c)), wd = 1.0 / (1.0 + Luma(d));
                half3 s = (a * wa + b * wb + c * wc + d * wd) / (wa + wb + wc + wd);
                half br = max(s.r, max(s.g, s.b));
                half knee = _Post.y;
                half soft = clamp(br - _Post.x + knee, 0.0, 2.0 * knee);
                soft = soft * soft / (4.0 * knee + 1e-4);
                half k = max(soft, br - _Post.x) / max(br, 1e-4);
                return half4(s * k, 1.0);
            }
            ENDCG
        }

        // 1: 縮める (中心 4 + 斜め 4 点)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            half4 frag(v2f i) : SV_Target
            {
                float2 h = _MainTex_TexelSize.xy * 0.5;
                half3 s = tex2D(_MainTex, i.uv).rgb * 4.0;
                s += tex2D(_MainTex, i.uv - h).rgb;
                s += tex2D(_MainTex, i.uv + h).rgb;
                s += tex2D(_MainTex, i.uv + float2(h.x, -h.y)).rgb;
                s += tex2D(_MainTex, i.uv - float2(h.x, -h.y)).rgb;
                return half4(s * 0.125, 1.0);
            }
            ENDCG
        }

        // 2: 広げて、同じ大きさの段 (_Base) に足す
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            half4 frag(v2f i) : SV_Target
            {
                float2 h = _MainTex_TexelSize.xy * 0.5;
                half3 s = tex2D(_MainTex, i.uv + float2(-h.x * 2.0, 0)).rgb;
                s += tex2D(_MainTex, i.uv + float2(-h.x, h.y)).rgb * 2.0;
                s += tex2D(_MainTex, i.uv + float2(0, h.y * 2.0)).rgb;
                s += tex2D(_MainTex, i.uv + float2(h.x, h.y)).rgb * 2.0;
                s += tex2D(_MainTex, i.uv + float2(h.x * 2.0, 0)).rgb;
                s += tex2D(_MainTex, i.uv + float2(h.x, -h.y)).rgb * 2.0;
                s += tex2D(_MainTex, i.uv + float2(0, -h.y * 2.0)).rgb;
                s += tex2D(_MainTex, i.uv + float2(-h.x, -h.y)).rgb * 2.0;
                return half4(s / 12.0 + tex2D(_Base, i.uv).rgb, 1.0);
            }
            ENDCG
        }

        // 3: 光の筋。化物の光のまわり (化物の大きさの円) にある奥の明るさを、化物の位置から外へ流す。
        // 画素から化物へ向かって数歩ずつ読み、遠い歩ほど弱く足す (霞の中で光が散る量は光源から離れるほど減る)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            half4 frag(v2f i) : SV_Target
            {
                const int N = 20;
                float2 sun = _Post2.xy;
                float2 d = (i.uv - sun) * (_Post3.x / N);
                float2 p = i.uv - d * Ign(i.pos.xy);
                half3 acc = 0;
                half w = 1.0;
                [unroll] for (int k = 0; k < N; k++)
                {
                    p -= d;
                    float2 q = (p - sun) * float2(_Post3.z, 1.0);
                    half m = saturate(1.0 - length(q) / _Post3.y);
                    half4 sc = tex2D(_MainTex, p);
                    acc += sc.rgb * (sc.a * m * m * w);
                    w *= _Post3.w;
                }
                return half4(acc / N, 1.0);
            }
            ENDCG
        }

        // 4: 画面へ出す
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            half4 frag(v2f i) : SV_Target
            {
                half3 c = tex2D(_MainTex, i.uv).rgb;
                if (_Post2.w > 0.0)
                {
                    // 低い解像度で描いた時の縁を立てる: 十字の 4 画素との差を足し、4 画素の上限と下限の間に収める
                    float2 t = _MainTex_TexelSize.xy;
                    half3 n = tex2D(_MainTex, i.uv + float2(0, t.y)).rgb;
                    half3 s = tex2D(_MainTex, i.uv - float2(0, t.y)).rgb;
                    half3 e = tex2D(_MainTex, i.uv + float2(t.x, 0)).rgb;
                    half3 w = tex2D(_MainTex, i.uv - float2(t.x, 0)).rgb;
                    half3 lo = min(min(n, s), min(e, w)), hi = max(max(n, s), max(e, w));
                    c = clamp(c + (c * 4.0 - (n + s + e + w)) * (_Post2.w * 0.25), min(lo, c), max(hi, c));
                }
                c += tex2D(_Bloom, i.uv).rgb * _Post.z;
                c += tex2D(_Shafts, i.uv).rgb * _SunCol.rgb * _Post2.z;
                c *= _Post.w;
                // 0.75 を超えた分だけをなだらかに 1 へ寄せる (色ごと。明るすぎる色は白へ寄る)
                half3 over = max(c - 0.75, 0.0);
                c = min(c, 0.75) + 0.25 * (1.0 - exp(-over * 4.0));
                // 暗い霞の階調の段を散らす
                c += (Ign(i.pos.xy) - 0.5) / 255.0;
                return half4(c, 1.0);
            }
            ENDCG
        }
    }
}
