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
// 雷神の装甲 (_Rai = 1): 体の枠の下の方に、暗い鎧下の上に垂らした独立した鋼の草摺 4 枚 (前ほど長く・裾は斜め・板ごとに光の溝) と、
// 炉の留め金の付いた鋼の帯・鋼のすね当て・背の肩当て、帯より上にはその人の色で塗った 3 段の装甲板 (継ぎ目から炉の光・
// 縁は擦れて鋼が出る・リベット) を描く。板のひびから漏れる光が、帯から頭へ脈打って昇る。
// 板は歩く (_RaiMove) と揺れる。2.4 秒ごとに頭から帯へ稲妻が 2 本駆け下り、
// 同じ通り道が戻りの光で 2 回光り直す (通り道は一撃ごとに変わる)。合間は帯に溜まった電気が短い弧で跳ねる。
// 光るのは体とバイザーの画素と、体のすぐ外の 3 画素だけ。体のすぐ外はいつも帯電した青紫の光が下から上へ揺らめき、一撃で強まる。
// _Rai = 3: 体の絵そのものが装甲の全身の絵に差し替わったコマ (立ち・歩き)。塗り分けは本編の式のまま、光の絵を重ねる。
// _Rai = 5: 弔いのヴェールの全身の絵。絵はそのままの色で出し、隣の絵の印 (G) の所だけ本編の式でその人の色に塗る。
//           隣の絵の R = ランタンの灯 (炎のように揺らぐ紫の光)・B = バイザーの星 (ゆっくりまたたく)。
// 時刻だけで動かすので CPU は着た時と歩き始め/止まりにしか書かない。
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
        _Rai ("Thunder garb (1 = all, 2 = lightning only, 3 = armor suit art, 4 = white silhouette of the suit art, 5 = mourning veil suit art)", Float) = 0
        _SuitGlowOfs ("Armor suit: u offset of the glow art", Float) = 0.5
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
            // 時刻は 600 秒 (稲妻の周期 2.4 秒の倍数) で畳む。起動から長いと乱数の入力が大きくなり float の精度が落ちる
            #define TW fmod(_Time.y, 600.0)
            float Sq(float x) { return x * x; }

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            fixed4 _BackColor, _BodyColor, _VisorColor, _OutlineColor, _BackColor2, _BodyColor2;
            float _Outline, _MrpMasked;
            float _GradX0, _GradY0, _GradSX, _GradSY, _GradWX, _GradWY, _GradW0, _GradPos, _GradSoft;
            float _Char, _Ember, _CharSeed;
            float _Rai, _RaiMove, _RaiSeed, _SuitGlowOfs;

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
                float flick = 0.75 + 0.25 * sin(TW * 9 + nz * 20);
                return col + fixed3(1.0, 0.38, 0.08) * glow * flick;
            }

            // ── 雷神の装甲 ──
            static const float RAI_PERIOD = 2.4;
            static const float RAI_BELT0 = 0.405, RAI_BELT1 = 0.47;
            static const float3 RAI_STEEL = float3(0.40, 0.42, 0.47), RAI_STEEL_D = float3(0.12, 0.13, 0.155);
            static const float3 RAI_NAVY = float3(0.0706, 0.0392, 0.1216);
            static const float3 RAI_ION = float3(0.45, 0.86, 1.0);
            static const float3 RAI_CORE = float3(0.92, 0.98, 1.0), RAI_GLOW = float3(0.42, 0.7, 1.0), RAI_GOLD = float3(0.55, 0.92, 1.0);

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
                float ph = TW / RAI_PERIOD + _RaiSeed;
                gen = floor(ph);
                float s = frac(ph) * RAI_PERIOD;
                float e = exp(-max(s - 0.015, 0) * 9) * saturate(s / 0.015);
                e += 0.85 * exp(-abs(s - 0.12) * 40) + 0.7 * exp(-abs(s - 0.24) * 45) + 0.45 * exp(-abs(s - 0.38) * 50);
                return min(e, 1.2);
            }

            // col = 本編の式で塗った色・u = 背中 0 → 顔 1・v = 足 0 → 頭 1・lit = 体の色の重みの割合 (影 0 → 光 1)
            fixed3 Raiment(fixed3 col, float u, float v, float paint, float visor, float lit)
            {
                float t = TW, seed = _RaiSeed, move = _RaiMove;
                float shade = 0.55 + 0.45 * lit;
                float aa = max(fwidth(v), 0.002) * 1.5;
                // _Rai = 2: 体の位置が絵の枠の中でずれるコマ (入室の飛び込みなど) は稲妻と光の筋だけ
                float full = step(_Rai, 1.5);
                // 帯より下は暗い鎧下。その上に独立した草摺の板 4 枚を隙間を空けて垂らす (前ほど長く・裾は斜め)。
                // 板は歩くと 1 枚ずつ揺れる。すねは鋼のすね当て
                float under = (1 - smoothstep(RAI_BELT1 - aa, RAI_BELT1 + aa, v)) * full;
                float lower = (1 - smoothstep(0.42 - aa, 0.42 + aa, v)) * under * paint;
                float down = saturate((RAI_BELT0 - v) / 0.4);
                float sway = 0.01 * sin(t * 1.3 + seed * 7);
                float uu0 = u + sway * down;
                float k = floor(uu0 * 2.4);
                float uu = uu0 + move * 0.02 * sin(t * 10.5 + k * 1.9) * down;
                float cu = frac(uu * 2.4);
                float vv = v;
                // 板ごとの裾の高さと斜め (板の番号から決める)
                float hemK = 0.03 + 0.06 * frac(sin(k * 12.9898) * 43758.5);
                float hem = hemK + (cu - 0.5) * (frac(k * 0.5) < 0.25 ? 0.08 : -0.08) - 0.04 * (1 - abs(cu - 0.5) * 2);
                float inPlate = smoothstep(0.03, 0.05, cu) * (1 - smoothstep(0.95, 0.97, cu));
                float cloth = smoothstep(hem - aa, hem + aa, vv) * inPlate * lower;
                float pv = saturate((vv - hem) / max(0.42 - hem, 0.05));
                // 板の面: 筒のような横の陰影・上ほど明るい・左の縁の面取りが光る・帯の下の影
                float cyl = 0.5 + 0.5 * sin(cu * 3.14159);
                float scratch = VNoise(float2(uu * 90, vv * 6)) * 0.14 - 0.07;
                float3 plate = lerp(RAI_STEEL_D, RAI_STEEL, 0.25 + 0.5 * pv + 0.35 * cyl) * (1 + scratch);
                plate += 0.3 * (1 - smoothstep(0.05, 0.12, cu)) + 0.25 * smoothstep(0.0, 0.025, vv - hem) * (1 - smoothstep(0.025, 0.05, vv - hem));
                plate *= 1 - 0.5 * smoothstep(0.36, 0.42, vv);
                // 鎧下 (板の間と腿) は暗い布
                float3 suit = float3(0.075, 0.075, 0.095) * (0.8 + 0.4 * lit) * (1 + VNoise(float2(u * 40, v * 40)) * 0.15);
                col = lerp(col, suit, lower);
                col = lerp(col, plate * shade, cloth);
                // 板ごとの光の溝 1 本 (真ん中・裾の上) と上の鋲 2 つ
                float throb = 0.6 + 0.4 * sin(t * 4.2 + seed * 9);
                float slit = (1 - smoothstep(0.012, 0.024, abs(cu - 0.5))) * smoothstep(hem + 0.04, hem + 0.06, vv) * (1 - smoothstep(hem + 0.17, hem + 0.19, vv)) * cloth;
                col += RAI_ION * slit * (0.7 + 0.6 * sin(t * 5.0 + k * 1.3));
                float rv = length(float2((abs(cu - 0.5) - 0.32) * 0.42, vv - 0.385));
                col = lerp(col, RAI_STEEL * 1.5, step(rv, 0.011) * cloth);
                // 板の縁の線 (左右と裾)
                float side = min(abs(cu - 0.04), abs(cu - 0.96)) * 0.42;
                float lh = (vv - hem) / 0.006;
                col = lerp(col, RAI_NAVY, saturate(exp(-lh * lh) * inPlate + (1 - smoothstep(0.002, 0.005, side)) * smoothstep(hem - aa, hem, vv)) * lower * 0.85);
                // すね当て: 膝より下は鋼。膝の所に光の筋
                float leg = (1 - smoothstep(-0.09 - aa, -0.09 + aa, v)) * paint * full;
                float lv = saturate((v + 0.32) / 0.23);
                float3 legC = lerp(RAI_STEEL_D, RAI_STEEL, 0.25 + 0.6 * lv) * (1 + VNoise(float2(u * 50, v * 30)) * 0.12 - 0.06);
                col = lerp(col, legC * shade, leg * (1 - cloth));
                float kq = (v + 0.1) / 0.006;
                col += RAI_ION * exp(-kq * kq) * paint * full * (1 - cloth) * (0.6 + 0.5 * throb);
                // 帯: 細い鋼の帯。上下の縁が光り、前に炉の留め金
                float belt = smoothstep(0.42 - aa, 0.42 + aa, v) * (1 - smoothstep(0.465 - aa, 0.465 + aa, v)) * paint * full;
                float bv = saturate((v - 0.42) / 0.045);
                float3 band = lerp(RAI_STEEL_D, RAI_STEEL * 1.2, 0.35 + 0.65 * sin(bv * 3.14159)) + (VNoise(float2(u * 70, bv * 4)) * 0.1 - 0.05);
                float2 bq = float2((u - 0.62) * 1.25, v - 0.4425);
                float bd = length(bq);
                float buckleRim = smoothstep(0.046, 0.04, bd) * paint * full;
                float buckleCore = smoothstep(0.03, 0.017, bd) * paint * full;
                col = lerp(col, band * (0.65 + 0.35 * lit), belt);
                col = lerp(col, RAI_STEEL_D * 0.8, buckleRim * (1 - buckleCore));
                col = lerp(col, RAI_CORE, buckleCore * (0.75 + 0.25 * throb));
                col += RAI_ION * saturate(buckleRim - buckleCore) * 0.25 * throb;
                float lb = (v - 0.465) / 0.005, lb0 = (v - 0.42) / 0.005;
                col = lerp(col, RAI_NAVY, saturate(exp(-lb * lb) + exp(-lb0 * lb0)) * paint * full * 0.85);
                // 背の装甲: 背負い物の所に鋼の板を当て、横の排気の溝から炉の光が漏れる
                float pack = (1 - smoothstep(0.19 - aa, 0.19 + aa, u)) * smoothstep(0.5, 0.52, v) * (1 - smoothstep(0.9, 0.92, v)) * paint * full;
                float pv2 = saturate((v - 0.5) / 0.42);
                float3 packCol = lerp(RAI_STEEL_D, RAI_STEEL, 0.3 + 0.5 * pv2 + 0.4 * smoothstep(0.12, 0.19, u)) * (1 + VNoise(float2(u * 60, v * 40)) * 0.12 - 0.06);
                float vent = step(0.55, frac(v * 26.0)) * smoothstep(0.03, 0.05, u) * (1 - smoothstep(0.13, 0.15, u)) * step(0.56, v) * step(v, 0.84);
                col = lerp(col, packCol * shade, pack);
                col += RAI_ION * vent * pack * (0.7 + 0.6 * throb);
                col = lerp(col, RAI_NAVY, exp(-Sq((u - 0.19) / 0.006)) * smoothstep(0.5, 0.52, v) * (1 - smoothstep(0.9, 0.92, v)) * paint * full * 0.8);
                // 胴: その人の色で塗った装甲板 (3 段)。上の板が下の板に重なり、継ぎ目から炉の光が漏れる。縁は擦れて鋼が出る
                float above = smoothstep(RAI_BELT1, RAI_BELT1 + 0.006, v) * paint * (1 - visor) * (1 - pack) * full;
                // 体の枠の v は膝 0 → バイザーの中ほど 1 (足は -0.3・頭のてっぺんは 1.4 ほど)
                float bow = 0.03 * sin(u * 3.14159);
                float s1 = 0.66 + bow, s2 = 0.86 + bow, s3 = 1.18 + bow;
                float bandI = v < s1 ? 0 : (v < s2 ? 1 : (v < s3 ? 2 : 3));
                float topE = bandI < 0.5 ? s1 : (bandI < 1.5 ? s2 : (bandI < 2.5 ? s3 : 9.0));
                float botE = bandI < 0.5 ? RAI_BELT1 : (bandI < 1.5 ? s1 : (bandI < 2.5 ? s2 : s3));
                float dtop = topE - v, dbot = v - botE;
                float vs = bandI < 0.5 ? min(abs(u - 0.42), abs(u - 0.78)) : (bandI < 1.5 ? abs(u - 0.6) : (bandI < 2.5 ? abs(u - 0.36) : 1.0));
                float3 pc = col * 0.9 * (1 + VNoise(float2(u * 80, v * 12)) * 0.12 - 0.06);
                // 金属の照り: 縦の光の筋・上の板の影・下の縁の照り返し
                pc += col * 0.6 * exp(-Sq((u - 0.6) / 0.08)) + 0.12 * exp(-Sq((u - 0.6) / 0.03));
                pc *= 1 - 0.6 * smoothstep(0.05, 0.0, dtop) * step(bandI, 2.5);
                pc += 0.45 * smoothstep(0.024, 0.004, dbot) * step(0.5, bandI);
                pc *= 1 - 0.45 * smoothstep(0.025, 0.0, vs);
                // 板の下の縁だけ、ところどころ塗りが擦れて鋼が出る
                float wear = smoothstep(0.02, 0.006, dbot) * step(0.5, bandI) * smoothstep(0.45, 0.6, VNoise(float2(u * 14, bandI * 7)));
                pc = lerp(pc, RAI_STEEL * 1.4, wear);
                float rq = length(float2((frac(u / 0.11) - 0.5) * 0.11 * 1.25, dbot - 0.03));
                float riv = step(rq, 0.011) * step(0.5, bandI) * step(bandI, 2.5);
                pc = lerp(pc, RAI_STEEL * 1.5 * (0.6 + 0.5 * saturate(1 - rq / 0.011)), riv);
                col = lerp(col, pc, above);
                float seamT = 1 - smoothstep(0.004, 0.009, min(min(min(abs(v - s1), abs(v - s2)), abs(v - s3)), vs));
                float pulse2 = 0.5 + 0.5 * sin(v * 20.0 - t * 6.0);
                col = lerp(col, RAI_NAVY, seamT * above * 0.7);
                col += RAI_ION * seamT * above * (0.6 + 0.8 * pulse2);
                // 背の肩当て: 背中の上に厚い鋼の板 (横の畝と光の溝)
                float eq = Sq((u - 0.17) / 0.27) + Sq((v - 1.0) / 0.14);
                float pa = smoothstep(1.0, 0.94, eq) * paint * (1 - visor) * smoothstep(RAI_BELT1, RAI_BELT1 + 0.01, v) * full;
                float ridge = 0.5 + 0.5 * cos((v - 1.0) * 60);
                float3 paC = lerp(RAI_STEEL_D, RAI_STEEL, 0.35 + 0.4 * ridge + 0.4 * (1 - (v - 0.86) / 0.28)) * (1 + VNoise(float2(u * 60, v * 60)) * 0.12 - 0.06);
                paC += 0.35 * smoothstep(0.8, 0.98, eq);
                col = lerp(col, paC * shade, pa);
                float gq = (v - 0.97) / 0.007;
                col += RAI_ION * exp(-gq * gq) * step(abs(u - 0.17), 0.2) * pa * (0.7 + 0.6 * throb);
                col = lerp(col, RAI_NAVY, smoothstep(0.9, 0.97, eq) * (1 - smoothstep(0.99, 1.0, eq)) * pa * 0.9);
                // 板のひびから漏れる光。帯から頭へ光の波が昇る
                float rid = 1 - abs(Fbm(float2(u * 3.2 + seed * 5, v * 2.6)) * 2 - 1);
                float vein = smoothstep(0.9, 0.97, rid) * above * (1 - pa);
                float wave = frac(t * 0.7 + seed);
                float rise = exp(-Sq((v - lerp(RAI_BELT1, 1.05, wave)) / 0.07));
                col += RAI_ION * vein * (0.45 + 1.2 * rise);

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
                // 装甲の絵の白い影絵 (入室の時の光る輪郭を装甲の形で出す・濃さは描画物の色)
                if (_Rai > 3.5 && _Rai < 4.5) return fixed4(1, 1, 1, c.a) * i.color;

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
                float suitGlow = 0;
                if (_Rai > 4.5)
                {
                    // 弔いのヴェール: 印の所だけ本編の式の色・他は絵の色。灯は 2 つの周期を掛けて揺らし、星は場所ごとにずらしてまたたかせる
                    float3 gx = tex2D(_MainTex, i.uv + float2(_SuitGlowOfs, 0)).rgb;
                    painted = lerp(c.rgb, painted, step(0.5, gx.g));
                    float fl = 0.78 + 0.22 * sin(TW * 7.3 + _RaiSeed * 9.0) * sin(TW * 2.9 + 1.3);
                    painted += float3(0.62, 0.38, 0.95) * gx.r * fl * 0.55;
                    float tw = sin(TW * 1.7 + i.uv.x * 2900.0 + i.uv.y * 1700.0) * 0.5 + 0.5;
                    painted += gx.b * (tw * tw - 0.35) * 0.5;
                    painted = saturate(painted);
                }
                else if (_Rai > 2.5)
                {
                    // 全身の装甲の絵: 塗り分けは本編と同じ式のまま。光る所・照り・くぼみの暗がりは隣の絵 (uv を半分ずらした所)。
                    // 炉はゆっくり脈打ち、噴射の炎は細かく揺らぎ、稲妻の一撃で白く灼ける
                    float gen;
                    raiEnv = RaiStrike(gen);
                    // 隣の絵: R = 光・G = 照り・B = くぼみの暗がり (立体感)
                    float3 gx = tex2D(_MainTex, i.uv + float2(_SuitGlowOfs, 0)).rgb;
                    float gm = gx.r;
                    painted = painted * (1 - 0.55 * gx.b) + gx.g * 0.6;
                    float fl = 0.7 + 0.3 * VNoise(float2(i.uv.x * 900.0, i.uv.y * 500.0 - TW * 18.0));
                    suitGlow = gm * (0.75 * fl + 0.25 * sin(TW * 4.2 + _RaiSeed * 9) + raiEnv * 0.9);
                    painted = lerp(painted, RAI_ION, saturate(suitGlow) * step(0.5, c.a) * 0.85) + RAI_CORE * saturate(suitGlow - 0.8) * 0.6;
                }
                else if (_Rai > 0.5)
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
                // 雷神の装甲: 体のすぐ外 (3 画素) をいつも帯電した青い光で縁取る。光は下から上へ揺らめき、放電の間は白く強まる
                float aura = 0;
                fixed3 auraCol = RAI_ION;
                if (_Rai > 0.5 && _Rai < 4.5)
                {
                    float fl = VNoise(float2(u * 14.0, v * 9.0 - TW * 3.2));
                    aura = saturate(around * 0.12) * (0.28 + 0.4 * fl + raiEnv * 0.6);
                    auraCol = lerp(RAI_ION, RAI_GLOW * 0.7 + RAI_CORE * 0.3, saturate(raiEnv + fl * 0.3));
                }
                outline = lerp(outline, fixed4(auraCol, 1), aura / max(outline.a + aura, 0.001));
                outline.a = saturate(outline.a + aura);
                // 弔いのヴェールの紗は半透明のまま出す (他は本編と同じく不透明度で縁と中を分ける)
                float inside = _Rai > 4.5 ? step(0.004, c.a) : round(c.a + 0.05);
                fixed4 res = lerp(outline, fixed4(painted, c.a), inside);
                // 装甲の絵の外へ出る光 (噴射の炎) は、透明な所にも光として出す
                float spill = saturate(suitGlow) * (1 - c.a);
                res.rgb = lerp(res.rgb, lerp(RAI_ION, RAI_CORE, saturate(suitGlow - 0.6)), spill / max(res.a + spill, 0.001));
                res.a = saturate(res.a + spill * 0.85);
                return res * i.color;
            }
            ENDCG
        }
    }
}
