// 化物との戦いの間、席の人の画面で本編のタスクの棒を埋めるヘドロ。化物の耐久が減ると、右の端から引いていく。
// 板は 2 枚で同じ材質を使う (頂点の色の b で分ける):
//   b = 1  棒の板  幅 8.08 × 高さ 0.75 (棒の枠の子の単位)。棒の中 (7.68 × 0.35) と、枠の上下へあふれた分
//   b = 0  滴の板  幅 8.08 × 高さ 1.5。上の辺が枠の下の縁の少し内側
// 値は全体の変数 _MrpSludge で受け取る: x = 耐久 (0〜1)・y = 引いた跡が残っている所の端 (0〜1)・z = 当たった直後の波 (1 → 0)・
//   w = 棒の底を汚れで塞ぐ (0 = 透かす: 這って埋める間は下の本編の棒が見える・1 = 塞ぐ)
// 長さの単位は棒の高さ (0.35)。面と滴の形は焼いた地図 (法線と高さ) から出し、ここでは流れと光と減り際だけを作る。
// 合成は乗算済みアルファ
Shader "MRP/FlightSludge"
{
    Properties
    {
        _MainTex ("Sprite", 2D) = "white" {}
        _Surf ("Surface (RG normal, B lobes, A height)", 2D) = "gray" {}
        _Drip ("Drips (RG normal, B thickness, A shape)", 2D) = "black" {}
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" "CanUseSpriteAtlas" = "False" }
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

            sampler2D _Surf;
            sampler2D _Drip;
            float4 _MrpSludge;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };

            static const float BarLen = 21.943;   // 棒の中の長さ (7.68 / 0.35)
            static const float SurfLen = 16.0;    // 面の地図 1 枚の横の長さ

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            // 濡れた泥の色。n = 面の傾き・h = 高さ (0〜1)
            float3 Mud(float2 n, float h)
            {
                float3 N = normalize(float3(n * 1.7, 1.0));
                float3 Ld = normalize(float3(-0.45, 0.62, 0.64));
                float dif = saturate(dot(N, Ld) * 0.6 + 0.4);
                float nh = saturate(dot(N, normalize(Ld + float3(0.0, 0.0, 1.0))));
                float spec = pow(nh, 70.0) * 1.15 + pow(nh, 12.0) * 0.22;
                float3 c = lerp(float3(0.028, 0.034, 0.015), float3(0.16, 0.145, 0.045), saturate(h * 1.15 - 0.1)) * (0.35 + 0.9 * dif);
                // 油の膜: 面が傾いた所にだけ紫と緑がにじむ
                float f = 1.0 - N.z;
                c += float3(0.11, 0.02, 0.13) * saturate(f * 3.0 - 0.3) * 0.5 + float3(0.02, 0.11, 0.06) * saturate(f * 5.0 - 1.6) * 0.5;
                return c + float3(0.86, 0.92, 0.62) * spec;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float t = _Time.y;
                float hpX = saturate(_MrpSludge.x) * BarLen, lagX = max(saturate(_MrpSludge.y) * BarLen, hpX), pulse = saturate(_MrpSludge.z);
                float xb = (i.uv.x * 8.08 - 0.2) / 0.35;
                float3 col = 0.0;
                float a = 0.0;

                if (i.color.b > 0.5)
                {
                    float yb = (i.uv.y * 0.75 - 0.2) / 0.35;
                    float v = (yb + 0.5) * 0.5;
                    // 2 枚を逆向きにゆっくり流して重ねる (面がうごめく)
                    float4 s1 = tex2D(_Surf, float2(xb / SurfLen - t * 0.010, v));
                    float4 s2 = tex2D(_Surf, float2(xb / SurfLen + 0.43 + t * 0.006, v));
                    float h = s1.a * 0.6 + s2.a * 0.4;
                    float2 n = (s1.rg - 0.5) * 1.2 + (s2.rg - 0.5) * 0.8;
                    float lobeB = tex2D(_Surf, float2(xb / SurfLen, 0.5)).b;
                    float lobeT = tex2D(_Surf, float2(xb / SurfLen + 0.21, 0.5)).b;

                    // 減り際: 高さの地図で不揃いに。当たった直後は波打つ
                    float rag = (h - 0.45) * 0.9 + pulse * 0.25 * sin(yb * 7.0 + t * 35.0);
                    // 満ちている時は右の端まで詰まる
                    float front = min(hpX + lerp(rag, 0.3, smoothstep(0.97, 1.0, _MrpSludge.x)), BarLen + 0.14);
                    float inX = smoothstep(0.06, -0.06, xb - front) * smoothstep(-0.16, -0.06, xb);
                    // 枠の上と下へあふれる所 (中身がある所だけ)
                    float fillHere = smoothstep(0.5, -0.5, xb - hpX);
                    float yMax = 1.0 + (0.42 * smoothstep(0.5, 0.8, lobeT) + (h - 0.5) * 0.12) * fillHere;
                    float yMin = -(0.5 * smoothstep(0.42, 0.7, lobeB) + (h - 0.5) * 0.12) * fillHere;
                    float inY = smoothstep(yMin - 0.04, yMin + 0.04, yb) * smoothstep(yMax + 0.04, yMax - 0.04, yb);
                    float cover = inX * inY;

                    // 縁は丸く盛り上がる (外へ傾ける)
                    float dR = front - xb, dB = yb - yMin, dT = yMax - yb;
                    float wR = exp(-dR * 9.0), wB = exp(-dB * 9.0), wT = exp(-dT * 9.0);
                    float2 nn = n + float2(wR, wT - wB) * 0.85;
                    float3 mud = Mud(nn, h);
                    // 当たった直後は減り際の近くがかき回されて、淡く濁る
                    mud += float3(0.30, 0.38, 0.09) * pulse * exp(-max(dR, 0.0) * 1.1) * 0.55;

                    // 棒の中の底: 引いた後に残る汚れ
                    float inTrough = step(0.0, xb) * step(xb, BarLen) * step(0.0, yb) * step(yb, 1.0);
                    float grime = 0.5 + 0.25 * lobeB;
                    col = float3(0.022, 0.024, 0.012) * grime;
                    a = grime * inTrough * saturate(_MrpSludge.w);

                    // 引いたばかりの所: 横へ糸を引く薄い膜が残り、少し遅れて消える
                    float lagFront = lagX + rag;
                    float span = max(lagFront - front, 1e-3);
                    float k = saturate((xb - front) / span);
                    float strand = tex2D(_Surf, float2(xb / 40.0 + 0.3, v * 0.9 + t * 0.004)).a;
                    float film = smoothstep(0.38, 0.62, strand + (1.0 - k) * 0.35) * (1.0 - k) * step(xb, lagFront) * inTrough;
                    float3 filmCol = Mud(n * 0.6, h * 0.5) * 0.8;
                    col = lerp(col, filmCol, film);
                    a = max(a, film * 0.9);

                    // 当たった直後に前へ飛ぶ粒
                    float ahead = xb - front;
                    float fleck = tex2D(_Surf, float2(xb / 5.0, yb / 1.3 + 0.2)).a;
                    float spl = smoothstep(0.0, 0.05, fleck - (1.0 - 0.42 * pulse * saturate(1.0 - ahead / 2.2))) * step(0.0, ahead) * inTrough;
                    col = lerp(col, Mud(n, 0.7), spl);
                    a = max(a, spl);

                    col = lerp(col, mud, cover);
                    a = max(a, cover);
                }
                else
                {
                    // 滴: 棒に中身がある所だけ垂れる。ゆっくり伸び縮みする
                    float sway = tex2D(_Surf, float2(xb / SurfLen + 0.6, 0.5)).b;
                    float stretch = 0.74 + 0.26 * (0.5 + 0.5 * sin(t * 0.45 + sway * 9.0));
                    // 引いたばかりの所の滴は、細く伸びて落ちていく
                    float k = saturate((xb - hpX) / max(lagX - hpX, 1e-3)) * step(hpX, xb);
                    stretch *= 1.0 + 0.6 * k;
                    float vv = 1.0 - (1.0 - i.uv.y) / stretch;
                    float4 d = tex2D(_Drip, float2(i.uv.x, vv));
                    float pres = smoothstep(lagX + 0.25, lagX - 0.25, xb) * (1.0 - k) * step(0.0, vv);
                    a = d.a * pres;
                    col = Mud((d.rg - 0.5) * 2.0, 0.6 + d.b * 0.4) * 1.25;
                }

                a *= i.color.a;
                return fixed4(col * a, a);
            }
            ENDCG
        }
    }
}
