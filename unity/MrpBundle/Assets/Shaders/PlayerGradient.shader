// クルーの体を 2 色のグラデーションで塗るシェーダ。描き方はゲームの Unlit/PlayerShader と同じ
// (絵の R = 体の色・G = バイザーの色・B = 影の色の重み / 灰色の画素は元の色のまま / 透明な所の周り 1〜3 画素に輪郭線 /
//  半透明の合成・深度は書かない・ステンシルは _MaskLayer 以上の所だけ)。
// 会議の名札などの枠で切り抜く人形 (Unlit/SimpleMaskedPlayer) にも使う: その時は _MrpMasked = 1 で
// 輪郭線を描かず、ステンシルが _MaskLayer と同じ所だけ描く (本編のそのシェーダと同じ)。
// 違うのは体の色と影の色を、人形の自分の座標の位置で 1 色目 → 2 色目へ移すことだけ。
//   r = u * _GradWX + v * _GradWY + _GradW0  (u, v = 人形の絵の左下 0 → 右上 1)
//   t = saturate((r - _GradPos) / _GradSoft + 0.5)  (境目の位置と、ぼかしの幅。幅 0 でも 1 画素ぶんは滑らかにする)
// 自分の座標を使うので、動きのコマが変わっても色の位置は体に付いたまま。まとめて描く (batching) と自分の座標が
// 世界の座標に変わるので止める。
// 左を向いた人形は絵の頂点ごと左右が入れ替わる (自分の座標の x と絵の u が逆に進む) ので、その時は u を裏返して
// 色を体 (背中側・顔側) に付けたままにする。
// 焼けた体: _Char (0〜1) が大きいほど、体に付いたまだらの模様の低い所から煤の色に変わり (塗った色の 16% が残る)、
// バイザーは煤で曇る。焦げの境目と細かいひびは _Ember の強さで赤く光る (燠火)。模様は自分の座標なので体に付いたまま。
// 雷神の装い (_Rai = 1): 体の枠の下の方に、はちみつの地にチョコの縞の毛皮の腰布と、虹と白をねじった飴の縄の帯を描く。
// 裾は毛の房の形で揺れ、歩く (_RaiMove) とはためく。2.4 秒ごとに頭から帯へ稲妻が 2 本駆け下り、
// 同じ通り道が戻りの光で 2 回光り直す (通り道は一撃ごとに変わる)。合間は帯に溜まった電気が短い弧で跳ねる。
// 光るのは体とバイザーの画素と、体のすぐ外の 3 画素だけ。時刻だけで動かすので CPU は着た時と歩き始め/止まりにしか書かない。
Shader "MRP/PlayerGradient"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _BackColor ("Shadow Color", Color) = (1,0,0,1)
        _BodyColor ("Body Color", Color) = (1,1,0,1)
        _VisorColor ("VisorColor", Color) = (0,1,1,1)
        _Outline ("Outline", Range(0, 1)) = 0.0
        _OutlineColor ("OutlineColor", Color) = (1,1,1,1)
        _Desaturate ("Desaturate", Range(0, 1)) = 0.0
        _MaskLayer ("Mask Layer", Float) = 1.0
        _BackColor2 ("Shadow Color 2", Color) = (1,0,0,1)
        _BodyColor2 ("Body Color 2", Color) = (1,1,0,1)
        _GradX0 ("Body left (object x)", Float) = -0.5
        _GradY0 ("Body bottom (object y)", Float) = -0.5
        _GradSX ("1 / body width", Float) = 1
        _GradSY ("1 / body height", Float) = 1
        _GradWX ("Weight of u", Float) = 1
        _GradWY ("Weight of v", Float) = 0
        _GradW0 ("Offset", Float) = 0
        _GradPos ("Boundary position", Float) = 0.5
        _GradSoft ("Boundary softness", Float) = 1
        _MrpMasked ("Masked player (no outline)", Float) = 0
        _Char ("Charred amount", Range(0, 1)) = 0
        _Ember ("Ember glow", Range(0, 1)) = 0
        _CharSeed ("Char pattern offset", Float) = 0
        _Rai ("Thunder garb (1 = all, 2 = lightning only)", Float) = 0
        _RaiMove ("Thunder garb walking (0..1)", Float) = 0
        _RaiSeed ("Thunder garb phase", Float) = 0
        [Enum(UnityEngine.Rendering.CompareFunction)] _MrpStencilComp ("Stencil comp", Float) = 7
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "DisableBatching" = "True" }

        Pass
        {
            Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
            Stencil
            {
                Ref [_MaskLayer]
                Comp [_MrpStencilComp]
                Pass Keep
            }
            ZWrite Off
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            fixed4 _BackColor, _BodyColor, _VisorColor, _OutlineColor, _BackColor2, _BodyColor2;
            float _Outline, _MrpMasked;
            float _GradX0, _GradY0, _GradSX, _GradSY, _GradWX, _GradWY, _GradW0, _GradPos, _GradSoft;
            float _Char, _Ember, _CharSeed;
            float _Rai, _RaiMove, _RaiSeed;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; float2 body : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                o.body = v.vertex.xy;
                return o;
            }

            // 上下左右に d 画素ずらした 4 点の不透明さの和
            float Ring(float2 uv, float2 d)
            {
                return tex2D(_MainTex, uv + float2(0, d.y)).a + tex2D(_MainTex, uv + float2(d.x, 0)).a
                     + tex2D(_MainTex, uv - float2(0, d.y)).a + tex2D(_MainTex, uv - float2(d.x, 0)).a;
            }

            float Hash(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float VNoise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3 - 2 * f);
                return lerp(lerp(Hash(c), Hash(c + float2(1, 0)), f.x), lerp(Hash(c + float2(0, 1)), Hash(c + 1), f.x), f.y);
            }

            float Fbm(float2 p)
            {
                return VNoise(p) * 0.65 + VNoise(p * 2.1 + 1.7) * 0.25 + VNoise(p * 4.3 + 3.1) * 0.1;
            }

            // 焼けた体の色 (painted = 塗った色・paint = 塗る画素か・visor = バイザーの重み)
            fixed3 Charred(fixed3 painted, float2 p, float paint, float visor)
            {
                float2 q = p * 1.5 + _CharSeed;
                float nz = Fbm(q);
                float k = _Char * 1.1 - nz;
                float m = smoothstep(-0.05, 0.05, k) * paint;
                // 炭になる手前の帯は焦げ茶に。焦げていない所も熱で少しくすむ
                float scorch = smoothstep(-0.12, 0.0, k) * paint;
                fixed3 brown = painted * fixed3(0.38, 0.27, 0.2) + fixed3(0.05, 0.025, 0.01);
                fixed3 col = lerp(painted * (1 - 0.2 * _Char * paint), brown, scorch * 0.85);
                // 炭: ほぼ黒。所々に灰の白っぽい斑
                float ash = smoothstep(0.66, 0.74, Fbm(q * 2.2 + 9.1));
                fixed3 soot = painted * 0.05 + fixed3(0.035, 0.033, 0.032);
                soot = lerp(soot, fixed3(0.3, 0.29, 0.28), ash * 0.45);
                soot = lerp(soot, fixed3(0.12, 0.12, 0.13) + painted * 0.05, visor);
                col = lerp(col, soot, m);
                // 燠火は炭の境目の細い線と、炭の中の少ないひびだけ
                float edge = smoothstep(0.55, 1.0, 1 - abs(m * 2 - 1)) * paint;
                float crack = smoothstep(0.71, 0.75, Fbm(q * 3.1 + 5.3)) * m;
                float glow = saturate(edge * 0.8 + crack * 0.8) * _Ember;
                float flick = 0.75 + 0.25 * sin(_Time.y * 9 + nz * 20);
                return col + fixed3(1.0, 0.38, 0.08) * glow * flick;
            }

            // ── 雷神の装い ──
            static const float RAI_PERIOD = 2.4;
            static const float RAI_HEM = 0.15, RAI_BELT0 = 0.405, RAI_BELT1 = 0.47;
            static const float3 RAI_HONEY = float3(1.0, 0.788, 0.361), RAI_HONEY_D = float3(0.851, 0.525, 0.184);
            static const float3 RAI_CHOCO = float3(0.239, 0.114, 0.078), RAI_NAVY = float3(0.0706, 0.0392, 0.1216);
            static const float3 RAI_CORE = float3(1.0, 0.984, 0.918), RAI_GLOW = float3(0.663, 0.545, 1.0), RAI_GOLD = float3(1.0, 0.843, 0.376);

            float3 RaiHue(float h, float s, float v)
            {
                float3 c = saturate(abs(frac(h + float3(0.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0);
                return v * lerp(float3(1, 1, 1), c, s);
            }

            // 折れ線の揺れ (整数ごとの乱数を直線でつなぐ・-0.5〜0.5)
            float Jag(float x)
            {
                float c = floor(x);
                return lerp(Hash(float2(c, 3.3)), Hash(float2(c + 1, 3.3)), x - c) - 0.5;
            }

            // 上 (vt) から下 (vb) へ走る 1 本の稲妻。x = 芯・y = にじみ
            float2 Bolt(float u, float v, float us, float ue, float vt, float vb, float hk, float width)
            {
                float s = saturate((vt - v) / (vt - vb));
                float path = us + (ue - us) * s + Jag(v * 9 + hk) * 0.10 + Jag(v * 26 + hk * 1.7) * 0.035;
                float taper = pow(sin(s * 3.14159), 0.3) * step(vb, v) * step(v, vt);
                float d = abs(u - path) * 0.8;
                float c = d / (0.014 * width), h = d / (0.06 * width);
                return float2(exp(-c * c), exp(-h * h)) * taper;
            }

            // 放電の明るさ (主の一撃 + 戻りの 2 回) と、何回目の一撃か
            float RaiStrike(out float gen)
            {
                float ph = _Time.y / RAI_PERIOD + _RaiSeed;
                gen = floor(ph);
                float s = frac(ph) * RAI_PERIOD;
                float e = exp(-max(s - 0.015, 0) * 9) * saturate(s / 0.015);
                e += 0.85 * exp(-abs(s - 0.12) * 40) + 0.7 * exp(-abs(s - 0.24) * 45) + 0.45 * exp(-abs(s - 0.38) * 50);
                return min(e, 1.2);
            }

            // col = 本編の式で塗った色・u = 背中 0 → 顔 1・v = 足 0 → 頭 1・lit = 体の色の重みの割合 (影 0 → 光 1)
            fixed3 Raiment(fixed3 col, float u, float v, float paint, float visor, float lit)
            {
                float t = _Time.y, seed = _RaiSeed, move = _RaiMove;
                float shade = 0.62 + 0.38 * lit;
                // 腰布: 帯から下。裾は毛の房で揺れ、歩くとはためく
                float sway = 0.018 * sin(t * 1.7 + seed * 7) + move * 0.05 * sin(t * 10.5);
                float uu = u + sway * saturate((RAI_BELT0 - v) / (RAI_BELT0 - RAI_HEM));
                float tuft = abs(frac(uu * 9.0 + 0.3) - 0.5) * 2;
                float hem = RAI_HEM - 0.045 * (1 - tuft) + 0.01 * sin(uu * 23 + t * 2.3) + move * 0.02 * sin(t * 10.5 + uu * 8);
                float aa = max(fwidth(v), 0.002) * 1.5;
                // _Rai = 2: 体の位置が絵の枠の中でずれるコマ (入室の飛び込みなど) は稲妻だけ
                float under = (1 - smoothstep(RAI_BELT1 - aa, RAI_BELT1 + aa, v)) * step(_Rai, 1.5);
                float cloth = smoothstep(hem - aa, hem + aa, v) * under * paint;
                // 虎の毛皮をお菓子の色に (はちみつの地にチョコの縞)。縞は縦に流れ、先が細る
                float st = sin((uu * 5.2 + Fbm(float2(uu * 3.0 + seed, v * 4.0)) * 0.7) * 6.2831853);
                float taper = 0.35 + 0.5 * smoothstep(RAI_HEM, RAI_BELT0, v);
                float stripe = smoothstep(1 - taper * 0.55, 1 - taper * 0.55 + 0.08, st);
                float3 base = lerp(RAI_HONEY, RAI_HONEY_D, smoothstep(0.7, 0.0, v - RAI_HEM) * 0.6);
                float3 pelt = lerp(base, RAI_CHOCO, stripe) * (1 + VNoise(float2(uu * 60, v * 9)) * 0.12 - 0.06);
                // 帯 = ねじった飴の縄 (虹と白の斜めの縞・真ん中が明るい丸み)
                float belt = smoothstep(RAI_BELT0 - aa, RAI_BELT0 + aa, v) * under * paint;
                float bv = saturate((v - RAI_BELT0) / (RAI_BELT1 - RAI_BELT0));
                float tw = frac(u * 7.0 + bv * 1.6 - t * 0.35);
                float3 rope = tw < 0.5 ? RaiHue(u * 0.8 + t * 0.06 + seed, 0.55, 1.0) : float3(0.98, 0.98, 0.98);
                float dtw = abs(tw - 0.5);
                rope *= (0.62 + 0.38 * sin(bv * 3.14159)) * (1 - 0.35 * (smoothstep(0.42, 0.5, dtw) + smoothstep(0.0, 0.06, 0.04 - dtw)));
                col = lerp(col, pelt * shade, cloth);
                col = lerp(col, rope * (0.7 + 0.3 * lit), belt);
                // 縁の線 (帯の上下と裾)
                float lb = (v - RAI_BELT1) / 0.006, lb0 = (v - RAI_BELT0) / 0.005, lh = (v - hem) / 0.006;
                float edgeLine = saturate(exp(-lb * lb) + exp(-lb0 * lb0) * 0.8 + exp(-lh * lh)) * paint * step(_Rai, 1.5);
                col = lerp(col, RAI_NAVY, edgeLine * 0.85);

                // 放電: 頭から帯へ駆け下りる稲妻 2 本 (枝つき)。通り道は一撃の間は同じ
                float gen;
                float env = RaiStrike(gen);
                float on = paint + visor * 0.6;
                float core = 0, halo = 0;
                if (env > 0.003)
                {
                    [unroll] for (int k = 0; k < 2; k++)
                    {
                        float hk = gen * 3.1 + k * 7.7 + seed * 11;
                        float us = 0.25 + 0.5 * Hash(float2(hk, 1.3));
                        float ue = 0.15 + 0.7 * Hash(float2(hk, 2.9));
                        float2 b = Bolt(u, v, us, ue, 1.02, RAI_BELT0 - 0.02, hk, 1.0);
                        core += b.x; halo += b.y;
                        [unroll] for (int j = 0; j < 2; j++)
                        {
                            float hb = hk + j * 5.3;
                            float vb = 0.55 + 0.3 * Hash(float2(hb, 4.1));
                            float ub = us + (ue - us) * (1.02 - vb) / (1.02 - RAI_BELT0) + Jag(vb * 7 + hb) * 0.07;
                            float2 c2 = Bolt(u, v, ub, ub + (Hash(float2(hb, 6.6)) - 0.5) * 0.6, vb, vb - 0.12 - 0.12 * Hash(float2(hb, 8.8)), hb + 2.0, 0.6);
                            core += c2.x * 0.7; halo += c2.y * 0.5;
                        }
                    }
                    float vis = env * on;
                    col += RAI_GLOW * min(halo, 1.5) * vis * 0.55 + RAI_CORE * saturate(core) * vis * 1.15;
                    col = lerp(col, float3(0.92, 0.88, 1.0), env * 0.10 * on);
                }
                // 合間: 帯に溜まった電気が短い弧で跳ねる (1/8 秒ごとに場所が変わる)
                [unroll] for (int q = 0; q < 3; q++)
                {
                    float hs = floor(t * 8 + q * 0.37 + seed * 5) * 1.7 + q * 9.1;
                    if (Hash(float2(hs, 0.5)) >= 0.45)
                    {
                        float cu = 0.1 + 0.8 * Hash(float2(hs, 1.5));
                        float cv = RAI_BELT0 + 0.03 + (Hash(float2(hs, 2.5)) - 0.3) * 0.25;
                        float2 c3 = Bolt(u, v, cu, cu + (Hash(float2(hs, 3.5)) - 0.5) * 0.25, cv + 0.08, cv - 0.04, hs, 0.5);
                        float fl = 0.6 + 0.4 * sin(t * 90 + q);
                        col += (RAI_GOLD * 0.8 + RAI_CORE * 0.4) * saturate(c3.x) * paint * fl + RAI_GLOW * c3.y * paint * 0.25;
                    }
                }
                return saturate(col);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 c = tex2D(_MainTex, i.uv);

                float3 n = normalize(c.rgb);
                float gray = floor(saturate(dot(n, float3(0.57735, 0.57735, 0.57735)) + 0.01));
                float mixed = ceil(1 - saturate(dot(n.zxy, n.xyz) * 0.5));

                // 絵の u と自分の座標の x が逆に進む = 左を向いている (頂点の x が裏返っているので戻してから測る)
                float x = ddx(i.uv.x) * ddx(i.body.x) < 0 ? -i.body.x : i.body.x;
                float u = (x - _GradX0) * _GradSX;
                float v = (i.body.y - _GradY0) * _GradSY;
                float r = u * _GradWX + v * _GradWY + _GradW0;
                float soft = max(_GradSoft, fwidth(r) * 1.5);
                float t = saturate((r - _GradPos) / soft + 0.5);
                fixed3 body = lerp(_BodyColor.rgb, _BodyColor2.rgb, t);
                fixed3 back = lerp(_BackColor.rgb, _BackColor2.rgb, t);
                fixed3 col = c.r * body + c.g * _VisorColor.rgb + c.b * back;
                col = lerp(col, c.rgb, gray);
                fixed3 painted = c.rgb + mixed * (col - c.rgb);
                if (_Char > 0.001) painted = Charred(painted, float2(x, i.body.y), mixed * (1 - gray), saturate(c.g - c.r - c.b));
                float raiEnv = 0;
                if (_Rai > 0.5)
                {
                    float paint = mixed * (1 - gray) * step(0.9, c.a);
                    painted = Raiment(painted, u, v, paint, saturate(c.g - c.r - c.b), c.r / max(c.r + c.b, 0.001));
                    float gen;
                    raiEnv = RaiStrike(gen);
                }
                if (_MrpMasked > 0.5) return fixed4(painted, c.a) * i.color;

                float2 px = _MainTex_TexelSize.xy;
                float around = Ring(i.uv, px) + Ring(i.uv, px * 2) + Ring(i.uv, px * 3);

                fixed4 outline = fixed4(_OutlineColor.rgb, saturate(_Outline) * (around + c.a));
                // 雷神の装いの放電の間は、体のすぐ外 (3 画素) を淡い紫の光で縁取る
                float aura = raiEnv * saturate(around * 0.12) * 0.55;
                outline = lerp(outline, fixed4(RAI_GLOW * 0.7 + RAI_CORE * 0.3, 1), aura / max(outline.a + aura, 0.001));
                outline.a = saturate(outline.a + aura);
                fixed4 res = lerp(outline, fixed4(painted, c.a), round(c.a + 0.05));
                return res * i.color;
            }
            ENDCG
        }
    }
}
