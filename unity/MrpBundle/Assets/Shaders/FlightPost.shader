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
        float4 _Post4;  // 化物の柱の画面の線: xy = 始まり / zw = 終わり
        float4 _Post5;  // x = 柱のまわりの熱の揺らぎの強さ / y = 揺らぐ幅 (画面の高さに対する割合) / z = 衝撃の殻の半径 (同) / w = 殻の強さ
        float4 _Post6;  // xy = 殻の真ん中 (化物の画面の位置) / zw = 化物のいる向き (画面の上の単位の向き)
        float4 _Post7;  // x = 化物の方から回り込む眩しさ / y = 縁から回り込む割合 (化物が画面の外にいるほど 1) / z = 縦横比
        float4 _Mb;     // 動きのぼけ: x = シャッターの開いている割合 (0 = ぼかさない) / y = ぼかす長さの上限 (画面の高さに対する割合) / z = tan(画角 / 2) / w = 縦横比
        float4 _MbR0, _MbR1, _MbR2;             // 今のカメラの向きの線を前のコマのカメラへ写す回転 (w = カメラの進んだ分 / 景色までの距離)
        float4 _MbS0, _MbS1, _MbS2, _MbS3;      // 機体: xy = 画面の位置 / z = 半径 (画面の高さに対する割合・0 = 無し)
        float4 _MbV0, _MbV1, _MbV2, _MbV3;      // その機体が前のコマから画面の上を動いた分
        float4 _Fx;     // 映像の演出: x = 真ん中から外へ流れるぼけ / y = レンズの色ずれ / z = 白飛び / w = 上下の黒い帯 (画面の高さに対する片側の割合)
        float4 _Fx2;    // x = 周りの暗がり / y = 色を抜く / z = 縦横比
        float4 _Rain;   // 雨の幕: xyz = カメラから見た雨粒の速さ (落ちる速さ = 1・x 右 y 上 z 奥) / w = 降り方 (0 = 無し)
        float4 _Rain2;  // y = tan(画角 / 2) / z = 縦横比
        float4 _Tone;   // 階調の圧縮: x = 掛ける (0 = 前の仕上げ)・y = コントラスト a・z = b・w = c (曲線 y = x^a / ((x^a)^d · b + c))
        float4 _Tone2;  // x = 肩 d・y = 露出・z = 明るい所が白へ寄る強さ・w = 輪郭の段をならす (1 = する)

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
        // 数でない値は 0 に、大きすぎる値は上限に (max を先に掛けると、数でない値が 0 の側へ落ちる)
        half3 Sane(half3 c) { return min(max(c, 0.0), 64.0); }

        // 遠くの雨の幕 1 枚: 筋の向きに長い升を流し、升ごとに 1 本の細い筋を置く (升の半分は空ける)
        half RainSheet(float2 p, float2 dir, float dens, float lenK, float speed, float seed)
        {
            float2 g = float2(dot(p, float2(-dir.y, dir.x)) * dens, dot(p, dir) * dens * lenK - _Time.y * speed);
            float2 id = floor(g);
            float2 f = g - id;
            float h = frac(sin(dot(id + seed, float2(127.1, 311.7))) * 43758.5453);
            float l = saturate(1.0 - abs(f.x - 0.5 - (h - 0.5) * 0.7) * 9.0);
            return l * smoothstep(0.0, 0.25, f.y) * smoothstep(1.0, 0.5, f.y) * step(0.45, frac(h * 13.7));
        }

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
                // 壊れた値 (無限大・数でない値) の画素が 1 つでもあると、にじみが段ごとに広げて大きな多角形になる。入口で絞る
                half3 a = Sane(tex2D(_MainTex, i.uv + t * float2(-1, -1)).rgb);
                half3 b = Sane(tex2D(_MainTex, i.uv + t * float2(1, -1)).rgb);
                half3 c = Sane(tex2D(_MainTex, i.uv + t * float2(-1, 1)).rgb);
                half3 d = Sane(tex2D(_MainTex, i.uv + t * float2(1, 1)).rgb);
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
                    acc += Sane(sc.rgb) * (saturate(sc.a) * m * m * w);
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
            // 空気の揺らぎで画面の向こうがずれる量。柱の熱い空気は昇りながら細かく揺れ、衝撃の殻は縁で外へ曲げる。
            // 柱の揺らぎは軸の上では 0 にする (光っている柱そのものは曲がらず、まわりの熱い空気の向こうだけがちらつく)。
            // ずれは 1 画素ほどの細かいちらつきにとどめる: 波を粗く大きくすると、真っすぐな縁がのこぎりの歯の形に見える
            float2 Warp(float2 uv)
            {
                float2 o = float2(0, 0);
                float asp = _Post7.z;
                // 時刻は 20π 秒で折る (どの波の速さでも位相がつながる長さ)。長く遊んだ後に sin の中の値が大きくなって筋が粗くならない
                float tm = fmod(_Time.y, 62.83185307);
                if (_Post5.x > 0.0)
                {
                    float2 a = _Post4.xy * float2(asp, 1.0), ab = (_Post4.zw - _Post4.xy) * float2(asp, 1.0);
                    float2 p = uv * float2(asp, 1.0) - a;
                    float h = saturate(dot(p, ab) / max(dot(ab, ab), 1e-6));
                    float dd = length(p - ab * h);
                    float x = dd / _Post5.y;
                    float m = _Post5.x * exp(-x) * smoothstep(0.06, 0.4, x);
                    float2 q = uv * float2(asp, 1.0);
                    // 大きな塊がゆっくり昇り、その中で細かい筋が速く揺れる (塊で筋の位相をずらして、格子の模様に見せない)
                    float lump = sin(q.y * 53.0 - tm * 2.6 + 1.9 * sin(q.x * 41.0 + tm * 1.3));
                    float n1 = sin(q.x * 470.0 + q.y * 140.0 - tm * 19.0 + 2.6 * lump);
                    float n2 = sin(q.y * 560.0 - q.x * 90.0 - tm * 27.0 + 2.2 * sin(q.x * 170.0 - tm * 6.0));
                    o += float2(n1 * (0.65 + 0.35 * lump), n2 * 0.6) * (0.0018 * m);
                }
                if (_Post5.w > 0.0)
                {
                    float2 q = (uv - _Post6.xy) * float2(asp, 1.0);
                    float r = length(q);
                    float x = (r - _Post5.z) / (0.02 + 0.08 * _Post5.z);
                    float k = _Post5.w * x * exp(-x * x);
                    o -= q / max(r, 1e-4) / float2(asp, 1.0) * (k * 0.014);
                }
                return o;
            }

            float SubMask(float2 uv, float4 sub)
            {
                float2 q = (uv - sub.xy) * float2(_Mb.w, 1.0);
                return sub.z > 0.0 ? 1.0 - smoothstep(0.7 * sub.z, 1.15 * sub.z, length(q)) : 0.0;
            }

            float SubAny(float2 uv)
            {
                return max(max(SubMask(uv, _MbS0), SubMask(uv, _MbS1)), max(SubMask(uv, _MbS2), SubMask(uv, _MbS3)));
            }

            // この画素がシャッターの開いている間に画面の上を流れた分 (画面の座標)
            float2 Motion(float2 uv)
            {
                float2 half_ = float2(_Mb.w * _Mb.z, _Mb.z);
                float3 ray = float3((uv * 2.0 - 1.0) * half_, 1.0);
                float3 p = float3(dot(_MbR0.xyz, ray) + _MbR0.w, dot(_MbR1.xyz, ray) + _MbR1.w, dot(_MbR2.xyz, ray) + _MbR2.w);
                float2 v = uv - (p.xy / max(p.z, 1e-3) / half_ * 0.5 + 0.5);
                v = lerp(v, _MbV0.xy, SubMask(uv, _MbS0));
                v = lerp(v, _MbV1.xy, SubMask(uv, _MbS1));
                v = lerp(v, _MbV2.xy, SubMask(uv, _MbS2));
                v = lerp(v, _MbV3.xy, SubMask(uv, _MbS3));
                v *= _Mb.x;
                float l = length(v * float2(_Mb.w, 1.0));
                return v * min(1.0, _Mb.y / max(l, 1e-5));
            }

            // 明るさの幅を 0..1 に畳んだ色 (1 画素だけの強い光が、まわりの平均を引きずらない)。戻すのは Unfold
            half3 Fold(float2 uv) { half3 c = Sane(tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb); return c / (1.0 + Luma(c)); }
            half3 Unfold(half3 c) { return c / max(1.0 - Luma(c), 0.015); }

            // 輪郭の段を画面の上でならす: 斜め 4 点の明るさの差から輪郭の向きを求め、その向きに沿って平均する。
            // 差が小さい所 (壁の模様・霞) は元のまま返す。edge = 1 なら輪郭 (縁を立てない)
            half3 Soften(float2 uv, half3 c0, out half edge)
            {
                float2 t = _MainTex_TexelSize.xy;
                half lm = Luma(c0) / (1.0 + Luma(c0));
                half nw = Luma(Fold(uv + t * float2(-0.5, -0.5))), ne = Luma(Fold(uv + t * float2(0.5, -0.5)));
                half sw = Luma(Fold(uv + t * float2(-0.5, 0.5))), se = Luma(Fold(uv + t * float2(0.5, 0.5)));
                half lo = min(lm, min(min(nw, ne), min(sw, se))), hi = max(lm, max(max(nw, ne), max(sw, se)));
                edge = 0.0;
                if (hi - lo < max(0.012, hi * 0.11)) return c0;
                edge = 1.0;
                float2 d = float2((sw + se) - (nw + ne), (nw + sw) - (ne + se));
                float inv = 1.0 / (min(abs(d.x), abs(d.y)) + max((nw + ne + sw + se) * 0.03, 0.002));
                d = clamp(d * inv, -8.0, 8.0) * t;
                half3 a = (Fold(uv - d / 6.0) + Fold(uv + d / 6.0)) * 0.5;
                half3 b = a * 0.5 + (Fold(uv - d * 0.5) + Fold(uv + d * 0.5)) * 0.25;
                half lb = Luma(b);
                return Unfold(lb < lo || lb > hi ? a : b);
            }

            half4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                half edge = 0.0;
                if (_Post5.x > 0.0 || _Post5.w > 0.0) uv += Warp(uv);
                half3 c;
                float2 mv = _Mb.x > 0.0 ? Motion(uv) : float2(0.0, 0.0);
                // 真ん中からの向きと遠さ (画面の高さの半分 = 1)
                float2 rc = (uv - 0.5) * float2(_Fx2.z, 1.0) * 2.0;
                float rr = dot(rc, rc);
                // 速さで景色が外へ流れる: 真ん中は流れず、縁ほど長く流れる
                if (_Fx.x > 0.0)
                {
                    mv += (uv - 0.5) * (min(_Fx.x, 1.0) * 0.11 * smoothstep(0.02, 1.2, rr));
                    // 8 点の間が開いて縞に見えない長さまで
                    mv *= min(1.0, 0.07 / max(length(mv * float2(_Fx2.z, 1.0)), 1e-5));
                }
                bool blur = length(mv * _MainTex_TexelSize.zw) > 1.0;
                if (blur)
                {
                    // 流れた向きに 8 点。景色の画素は機体の上の点を拾わない (追っている機体の色が景色へ尾を引かない)
                    float own = SubAny(uv), j = Ign(i.pos.xy), ws = 0.0;
                    half3 acc = half3(0, 0, 0);
                    for (int k = 0; k < 8; k++)
                    {
                        float2 q = uv + mv * ((k + j) / 8.0 - 0.5);
                        float w = 1.0 - 0.95 * saturate(SubAny(q) - own);
                        acc += Sane(tex2Dlod(_MainTex, float4(q, 0, 0)).rgb) * w;
                        ws += w;
                    }
                    c = acc / ws;
                }
                else
                {
                    c = Sane(tex2D(_MainTex, uv).rgb);
                    if (_Tone2.w > 0.5) c = Soften(uv, c, edge);
                }
                if (_Fx.y > 0.0)
                {
                    // 強い衝撃でレンズの色がずれる: 赤は外へ、青は内へ (縁ほど大きい)
                    float2 d = (uv - 0.5) * (_Fx.y * 0.006 * (0.35 + rr));
                    half r2 = Sane(tex2Dlod(_MainTex, float4(uv - d, 0, 0)).rgb).r;
                    half b2 = Sane(tex2Dlod(_MainTex, float4(uv + d, 0, 0)).rgb).b;
                    c = half3(lerp(c.r, r2, 0.7), c.g, lerp(c.b, b2, 0.7));
                }
                if (_Post2.w > 0.0 && !blur && edge < 0.5)
                {
                    // 低い解像度で描いた時の縁を立てる: 十字の 4 画素との差を足し、4 画素の上限と下限の間に収める
                    float2 t = _MainTex_TexelSize.xy;
                    half3 n = Sane(tex2D(_MainTex, uv + float2(0, t.y)).rgb);
                    half3 s = Sane(tex2D(_MainTex, uv - float2(0, t.y)).rgb);
                    half3 e = Sane(tex2D(_MainTex, uv + float2(t.x, 0)).rgb);
                    half3 w = Sane(tex2D(_MainTex, uv - float2(t.x, 0)).rgb);
                    half3 lo = min(min(n, s), min(e, w)), hi = max(max(n, s), max(e, w));
                    c = clamp(c + (c * 4.0 - (n + s + e + w)) * (_Post2.w * 0.25), min(lo, c), max(hi, c));
                }
                c += tex2D(_Bloom, uv).rgb * _Post.z;
                c += Sane(tex2D(_Shafts, uv).rgb) * _SunCol.rgb * _Post2.z;
                if (_Post7.x > 0.0)
                {
                    // 化物の方の画面の縁から光が回り込み (覗き窓の縁に強い光が差す)、画面全体も薄く白む
                    float2 q = (i.uv - 0.5) * float2(_Post7.z, 1.0);
                    float side = dot(q, _Post6.zw) / (0.5 * max(_Post7.z, 1.0));
                    c += _SunCol.rgb * _Post7.x * (0.5 * _Post7.y * exp((side - 1.0) * 3.2) + 0.05);
                }
                if (_Rain.w > 0.0)
                {
                    // 雨粒が画面の上を動く向き (見下ろすほど 1 点へ集まる)。視線が雨の向きに近い所は筋にならないので薄める
                    float2 tp = (i.uv - 0.5) * 2.0 * float2(_Rain2.z, 1.0) * _Rain2.y;
                    float2 dv = _Rain.xy - tp * _Rain.z;
                    float sp = length(dv);
                    float2 dir = dv / max(sp, 1e-4);
                    float2 q = tp / _Rain2.y;
                    half r = RainSheet(q, dir, 34.0, 0.1, 2.4 * sp, 3.1) * 0.5 + RainSheet(q, dir, 62.0, 0.085, 1.9 * sp, 17.7) * 0.36
                        + RainSheet(q, dir, 110.0, 0.075, 1.5 * sp, 41.3) * 0.24;
                    // 風で雨の濃い所と薄い所が流れる
                    half gust = 0.65 + 0.35 * sin(dot(q, float2(1.7, 0.6)) * 1.3 + _Time.y * 0.7) * sin(q.x * 0.9 - _Time.y * 0.43 + 1.0);
                    // 筋は後ろの明かりを通して光る (暗い所の前ではほとんど見えない)
                    c += half3(0.55, 0.62, 0.75) * (r * gust * _Rain.w * smoothstep(0.15, 0.6, sp) * (0.07 + 0.6 * Luma(c)));
                    // 雨の夜の色: 少し色が抜け、冷たい方へ寄る
                    c = lerp(c, Luma(c) * half3(0.88, 0.98, 1.12), 0.38 * _Rain.w);
                }
                c *= _Post.w;
                if (_Fx2.y > 0.0) c = lerp(c, Luma(c).xxx, _Fx2.y);
                if (_Fx2.x > 0.0) c *= 1.0 - 0.9 * _Fx2.x * smoothstep(0.0, 3.6, rr);
                // 白飛び: 強い光でフィルムが焼ける (明るい所から先に飛ぶ)
                if (_Fx.z > 0.0) c += half3(1.0, 0.96, 0.9) * (_Fx.z * (0.6 + 1.2 * Luma(c)));
                if (_Tone.x > 0.5)
                {
                    // 階調の圧縮 (フィルムの曲線): 明るさに比例する値へ戻し、一番明るい色の成分を曲線で畳んで色の比を保つ。
                    // 暗い所は沈み、明るい所は肩でなだらかに止まり、強い光ほど色が抜けて白へ寄る (飽和した色のまま切れない)
                    float3 lin = (float3)c * (float3)c * _Tone2.y;
                    float pk = max(max(lin.r, lin.g), max(lin.b, 1e-6));
                    float pa = pow(pk, _Tone.y);
                    float tm = saturate(pa / (pow(pa, _Tone2.x) * _Tone.z + _Tone.w));
                    float3 ratio = lin / pk;
                    ratio = lerp(ratio, 1.0, saturate(_Tone2.z * tm * tm * tm));
                    c = (half3)sqrt(ratio * tm);
                }
                else
                {
                    // 0.75 を超えた分だけをなだらかに 1 へ寄せる (色ごと。明るすぎる色は白へ寄る)
                    half3 over = max(c - 0.75, 0.0);
                    c = min(c, 0.75) + 0.25 * (1.0 - exp(-over * 4.0));
                }
                // 暗い霞の階調の段を散らす
                c += (Ign(i.pos.xy) - 0.5) / 255.0;
                // 上下の黒い帯 (横長の映画の画面)
                if (_Fx.w > 0.0) c *= step(abs(i.uv.y - 0.5), 0.5 - _Fx.w);
                return half4(c, 1.0);
            }
            ENDCG
        }
    }
}
