// 画面が溶けて暗くなり、液が引いて次の場所が見える切り替え (別の空間へ移る時の手元の画面)。
// _MainTex = 移る直前にメインカメラが描き上げた画面を止めた 1 枚。板はメインカメラの子で画面いっぱい、HUD は別のカメラなので溶けない。
//   _T (0→1) 溶ける: 上から液の面が降り、面の縁から丸い頭の雫が垂れる。液の中は止めた画面がその色のまま縁へ向かって流れ、
//     古い (縁から上へ離れた) 所ほど黒へ沈む。乾いた所も縁に引かれて少し垂れる。_T = 1 で画面全体が黒になる。
//   _R (0→1) 引く: 黒い液が下へ流れ落ち、上から今の画面 (移った先) が見える。上には切れて縮む糸が残る。
// 色は前もって掛け合わせた形で返す (Blend One OneMinusSrcAlpha)。溶ける間は不透明、引く間は液の所だけ。
Shader "MRP/MapMelt"
{
    Properties
    {
        _MainTex ("Captured screen", 2D) = "black" {}
        _T ("Melt (0..1)", Float) = 0
        _R ("Drain (0..1)", Float) = 0
        _Aspect ("Screen aspect (w/h)", Float) = 1.7778
        _Seed ("Seed", Float) = 3.7
    }

    SubShader
    {
        Tags { "Queue" = "Overlay" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest Always
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _T, _R, _Aspect, _Seed;

            static const float3 Black = float3(0.020, 0.004, 0.007);
            static const float3 Red = float3(0.22, 0.02, 0.03);
            static const float Cells = 19.0;   // 雫の升 (画面の横幅あたり)
            static const float Threads = 9.0;  // 引く時の糸の升

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            // 升の番号と種類から 0..1 (sin を使わない・携帯の精度でも崩れない)
            float h1(float i, float k)
            {
                float3 p = frac(float3(i, k, _Seed) * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float vn(float x)
            {
                float i = floor(x), f = x - i;
                float u = f * f * (3.0 - 2.0 * f);
                return lerp(h1(i, 0.0), h1(i + 1.0, 0.0), u);
            }

            float smin(float a, float b, float k)
            {
                float h = saturate(0.5 + 0.5 * (b - a) / k);
                return lerp(b, a, h) - k * h * (1.0 - h);
            }

            float3 Grab(float2 uv)
            {
                return tex2D(_MainTex, saturate(uv)).rgb;
            }

            // ---- 溶ける ----

            // 液の面の縁 (画面の高さ)。上の外から始まり、終わりには下の外
            float Front(float x, float t)
            {
                float wave = 0.045 * (vn(x * 2.2 + 3.0) + 0.5 * vn(x * 6.1 + 11.0) - 0.75);
                return 1.08 - pow(t, 1.7) * 1.25 + wave;
            }

            // 縁から垂れる雫 (細い首・丸い頭)。中が負の距離
            float Drips(float x, float y, float t)
            {
                float cw = _Aspect / Cells;
                float ci = floor(x / cw);
                float best = 9.0;
                for (int o = -1; o <= 1; o++)
                {
                    float i = ci + o;
                    if (h1(i, 1.0) <= 0.35) continue;
                    float cx = (i + 0.2 + 0.6 * h1(i, 2.0)) * cw;
                    float rn = cw * (0.07 + 0.16 * h1(i, 3.0));
                    float rh = rn * (1.35 + 0.45 * h1(i, 4.0));
                    float s = 0.30 * h1(i, 5.0);
                    float g = saturate((t - s) / (1.0 - s));
                    float len = pow(g, 1.25) * (0.10 + 0.55 * h1(i, 6.0));
                    float top = Front(cx, t) + 0.01;
                    float yh = top - len - rh * 0.3;
                    float cy = clamp(y, yh, top);
                    float k = saturate((top - cy) / max(top - yh, 1e-4));
                    float r = (rn + (rh - rn) * smoothstep(0.55, 1.0, k)) * smoothstep(0.0, 0.04, g);
                    best = min(best, length(float2(x - cx, y - cy)) - r);
                }
                return best;
            }

            float MeltSdf(float x, float y, float t) { return smin(Front(x, t) - y, Drips(x, y, t), 0.018); }

            // ---- 引く ----

            float DrainTop(float x, float r)
            {
                float wave = 0.05 * (vn(x * 1.9 + 21.0) + 0.5 * vn(x * 5.3 + 2.0) - 0.75);
                return 1.06 - pow(r, 1.5) * 1.3 + wave;
            }

            // 上に残って細くなり、切れる糸
            float Threads1(float x, float y, float r)
            {
                float cw = _Aspect / Threads;
                float ci = floor(x / cw);
                float best = 9.0;
                for (int o = -1; o <= 1; o++)
                {
                    float i = ci + o;
                    if (h1(i, 7.0) <= 0.35) continue;
                    float thin = saturate(1.0 - r / (0.45 + 0.4 * h1(i, 9.0)));
                    if (thin <= 0.0) continue;
                    float cx = (i + 0.3 + 0.4 * h1(i, 8.0)) * cw;
                    float rad = cw * 0.05 * pow(thin, 1.2);
                    float top = 1.05, bot = DrainTop(cx, r);
                    float cy = clamp(y, bot, top);
                    best = min(best, length(float2(x - cx, y - cy)) - rad * (0.6 + 0.4 * saturate((top - cy) / 0.08)));
                }
                return best;
            }

            float DrainSdf(float x, float y, float r) { return smin(y - DrainTop(x, r), Threads1(x, y, r), 0.02); }

            // 厚みのある照った液: 縁からの深さを高さにして、その傾きで光を返す
            float3 Gloss(float sd, float gx, float gy)
            {
                float depth = saturate(-sd / 0.022);
                float dh = (sd < 0.0 && sd > -0.022) ? -0.5 / max(sqrt(depth), 0.05) / 0.022 : 0.0;
                float3 n = normalize(float3(-dh * gx, -dh * gy, 1.0));
                float3 l = normalize(float3(-0.35, 0.55, 0.76));
                float3 hv = normalize(l + float3(0.0, 0.0, 1.0));
                float spec = pow(saturate(dot(n, hv)), 60.0) * 0.9;
                float rim = pow(saturate(dot(n.xy, l.xy)), 2.0) * 0.10;
                return (spec + rim) * float3(1.0, 0.85, 0.85);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float u = i.uv.x, v = i.uv.y, x = u * _Aspect;
                float aa = 1.5 / _ScreenParams.y;
                const float e = 0.0015;

                if (_R > 0.0)
                {
                    float sd = DrainSdf(x, v, _R);
                    float gx = (DrainSdf(x + e, v, _R) - sd) / e;
                    float gy = (DrainSdf(x, v + e, _R) - sd) / e;
                    float ia = smoothstep(aa, -aa, sd);
                    float depth = saturate(-sd / 0.022);
                    float3 ink = lerp(Red, Black, pow(depth, 0.45)) + Gloss(sd, gx, gy);
                    // 縁のすぐ上はまだ濡れて暗い
                    float wet = saturate(1.0 - max(sd, 0.0) / 0.05) * 0.5 * (1.0 - ia);
                    return fixed4(ink * ia, ia + wet);
                }

                float t = _T;
                float sd = MeltSdf(x, v, t);
                float fr = Front(x, t);

                // 乾いた所: 縁に引かれて少し垂れる
                float nearInk = saturate(1.0 - max(sd, 0.0) / 0.16);
                float f = pow(t, 2.2) * 0.07 * (1.0 + 0.8 * nearInk);
                float3 dry = Grab(float2(u, (v + f) / (1.0 + 0.5 * f)));
                dry *= 1.0 - 0.30 * saturate(1.0 - max(sd, 0.0) / 0.03);

                // 液: 止めた画面が色のまま縁へ向かって流れる (縁ほど速い・雫は縁の色を運ぶ)。古いほど黒い
                float above = max(v - fr, 0.0);
                float flow = (0.06 + 0.30 * t) * exp(-above / 0.38) + max(fr - v, 0.0);
                float age = saturate(above / 0.6 + t * t * 0.55 + smoothstep(0.75, 1.0, t));
                float3 lc = Grab(float2(u + 0.0025 * sin(v * 27.0 + x * 3.0) * t, v + flow));
                lc = lc * 0.85 + dot(lc, float3(0.3, 0.59, 0.11)) * 0.15;
                lc = lerp(lc * 0.85, Black, pow(age, 0.8));
                float gx = (MeltSdf(x + e, v, t) - sd) / e;
                float gy = (MeltSdf(x, v + e, t) - sd) / e;
                lc = lc * (0.75 + 0.25 * saturate(-sd / 0.022)) + Gloss(sd, gx, gy) * 0.6;

                float ia = smoothstep(aa, -aa, sd);
                return fixed4(lerp(dry, lc, ia), 1.0);
            }
            ENDCG
        }
    }
}
