// 3D の艦隊戦の火花・炎・煙・宇宙の塵。C++ が 1 枚 4 頂点の板を書く。
// uv.x < 1.5 = 丸いにじみ (uv 0〜1 の中心からの距離で形)・uv.x >= 2 = 速さの向きに伸びる筋 (uv.x - 2 = 後ろ 0 → 前 1・uv.y = 幅)・
// uv.x >= 4.5 = 噴射口の炎 (uv.x - 5 = 根元 0 → 先 1・uv.y の小数 = 横・uv.y の 2 ごとが出力の段 0..7)・uv.x 6.5..9.5 = 放電の線 (uv.x - 7 = 通り道に沿った位置)・uv.x >= 9.5 = 化物の光の柱 (板)・uv.x >= 12.5 = 化物の光の柱の筒の殻 (uv.x - 13 = 目からの距離 / 4096・uv.y の小数 = 軸のまわり・2 ごとが層)・
// uv.x < -7.5 = 街の低い所に漂う霧の塊 (uv.x + 10 と uv.y が板の中)・uv.x < -1.5 = 画面の中で回る固い欠片の板 (今は書く側が使っていない・立体の欠片は下の uv.x < -15.5。岩・ゴミ・外板の破片 (形 4〜6)・ちぎれた花びら (形 7)。uv.x + 4 と uv.y の小数が板の中・uv.y の 2 ごとが形の番号。縁はくっきり・左上から光が当たった濃淡)。
// uv.x < -15.5 = 立体の欠片の面 (uv.x + 17 と uv.y の小数が面の中・uv.y の 2 ごとが形の番号・8 = 面いっぱい。C++ が世界の中で回る箱と薄い板の面を書き、
// 陰は面の本当の向きと、その場の光 (場所の光・化物の光・一瞬の光) から出す。頂点の a = 自分で光る割合 (焼けた塊)。見る向きを変えると形も陰も変わる)・
// uv.x < -11.5 = 光を受ける煙と灰 (uv.x + 14 と uv.y の小数が板の中・uv.y の 2 ごとが粒の番号。板を球として扱い、その場の光の向きで明るい側と陰の側を分ける。
// こぶの模様は球の面の世界での向きから読むので、見る向きを変えると球を回り込んだように模様も陰も動く。頂点の色 = 煙の色 × 隠す量)・
// uv.x < -18.5 = 火の塊 (uv.x + 20 と uv.y の小数が板の中・uv.y の 2 ごとが粒の番号。煙と同じ球の扱いで、沸き立つ熱い筋と煤の殻を球の面に描く。
// 頂点の色 = 炎の色・a = 煤が後ろを隠す量)・
// uv.x < -41.5 = 流体シミュレーションを焼いた火の玉の連番・uv.x -41.5..-21.5 = 同じく煙と土煙の連番 (uv.x の 2 ごとの帯 = 次のコマへ混ぜる段・uv.y の 2 ごと = コマ + 32 × 種 + 64 × 向き)・
// uv.x 15.5..18 = 噴射口の炎の殻 (uv.x - 16 = 根元 0 → 先 1・uv.y の小数 = 軸のまわり・2 ごとが段: 0..7 = 外の炎の出力・8..15 = 白い芯)。
// 色は乗算済み: rgb = 足す光・a = 後ろを隠す量。炎は光りながら少し隠し、黒煙は光らずに隠す (One / OneMinusSrcAlpha)。
// 丸い板はノイズで縁を崩して、きれいな円に見せない
Shader "MRP/FlightFx"
{
    Properties
    {
        _Noise ("Noise", 2D) = "gray" {}
        _SmokeA ("Smoke six-way A (right, top, back, alpha)", 2D) = "black" {}
        _SmokeB ("Smoke six-way B (left, bottom, front)", 2D) = "black" {}
        _FireA ("Fire six-way A (right, top, back, alpha)", 2D) = "black" {}
        _FireB ("Fire six-way B (left, bottom, front, flame)", 2D) = "black" {}
    }

    SubShader
    {
        Tags { "Queue" = "Transparent+1" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite Off
        ZTest LEqual
        Blend One OneMinusSrcAlpha, Zero One

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            // MRP_LITE = 描画の余裕が小さいスマホ: 煙と火の玉が受ける光を頂点で配り、連番は 1 コマだけ読む (選ぶのは FlightCity.PickShader)
            #pragma multi_compile _ MRP_LITE
            #include "UnityCG.cginc"

            sampler2D _Noise;
            sampler2D _SmokeA, _SmokeB; // 流体シミュレーションを焼いた煙の連番 (8 × 8 コマ・2 つの煙 × 32 コマ)
            sampler2D _FireA, _FireB;   // 同じ形の火の玉の連番 (B の a = 手前の煙に隠された後の炎の光)
            float _MrpFltHdr;      // 画面の仕上げが有効な時 1 (光る物を 1 より明るく書き、光のにじみに拾わせる)
            float4 _MrpCity; // 夜の街 (x = 停電の暗さ 0..1・FlightCity が書く)
            float4 _MrpFltAmb;       // 場所の光の色
            float4 _MrpFltLights[8]; // 一瞬だけ照らす光 4 つ = (位置・届く距離) (色 × 明るさ・0)
            float4 _MrpFltBoss;      // 化物の光の位置・強さ
            float4 _MrpFltBossCol;   // 化物の光の色・届く距離
            float4 _MrpMatK3;        // y = 周りの光のうち霞の明るい向きから来る割合 (瓦礫の材質と共通)
            float4 _MrpMatKey;       // xyz = 化物がいない時に霞が明るい向き

            struct appdata { float4 vertex : POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; float2 wn : TEXCOORD1; float3 wp : TEXCOORD2; };
            #ifdef MRP_LITE
            #define V2F v2fLite
            struct v2fLite
            {
                float4 pos : SV_POSITION; fixed4 color : COLOR; float2 uv : TEXCOORD0; float2 wn : TEXCOORD1; float3 wp : TEXCOORD2;
                half4 px : TEXCOORD3; half4 nx : TEXCOORD4; half4 py : TEXCOORD5; half3 ny : TEXCOORD6; half3 pz : TEXCOORD7; half3 nz : TEXCOORD8; // 6 方向の光・w = 塊の中の火
            };
            #else
            #define V2F v2f
            #endif

            // その場の光を面の向き n で受けた明るさ。場所の光 (上からの空の分を少し多く)・化物の光・一瞬の光 4 つ (柱・当たり所・熾火・爆発)。
            // wrap = 光に背いた側へどれだけ回り込むか (煙は 0.45・固い面は 0.15)。
            // through = 一瞬の光が塊を透かして届く割合 (煙だけ。爆発の火を包んだ煙が、火の側を向いていない面でも内から照らされる)
            float3 FxLight(float3 wp, float3 n, float wrap, float through)
            {
                float3 l = _MrpFltAmb.rgb * (0.34 + 0.2 * n.y) * (1.0 - 0.6 * saturate(_MrpCity.x));
                float3 Lb = _MrpFltBoss.xyz - wp;
                float db = dot(Lb, Lb);
                float rb = max(_MrpFltBossCol.w, 1.0) * 2.2;
                l += _MrpFltBossCol.rgb * (_MrpFltBoss.w * 0.5 / (1.0 + db / (rb * rb)) * saturate(dot(n, Lb * rsqrt(db + 1e-4)) * (1.0 - wrap) + wrap));
                [unroll] for (int k = 0; k < 4; k++)
                {
                    float3 L = _MrpFltLights[k * 2].xyz - wp;
                    float r = _MrpFltLights[k * 2].w;
                    float d2 = dot(L, L);
                    float att = saturate(1.0 - d2 / (r * r + 1e-3));
                    l += _MrpFltLights[k * 2 + 1].rgb * (att * att * max(saturate(dot(n, L * rsqrt(d2 + 1e-4)) * (1.0 - wrap) + wrap), through));
                }
                return l;
            }

            // 6 方向の光の地図で煙を照らす時の、光ごとの足し込み: dir = 光の来る向き (単位)・tr/tu/tf = 地図の右・上・手前の世界の向き
            void SixAdd(inout float3 px, inout float3 nx, inout float3 py, inout float3 ny, inout float3 pz, inout float3 nz, float3 col, float3 dir, float3 tr, float3 tu, float3 tf)
            {
                float x = dot(dir, tr), y = dot(dir, tu), z = dot(dir, tf);
                px += col * max(x, 0.0); nx += col * max(-x, 0.0);
                py += col * max(y, 0.0); ny += col * max(-y, 0.0);
                pz += col * max(z, 0.0); nz += col * max(-z, 0.0);
            }

            // その場の光 (FxLight と同じ光源) を 6 方向の地図 a = (右, 上, 奥, -)・b = (左, 下, 手前, -) で受けた明るさ。
            // 地図は流体の中の影 (自分の塊に遮られる分) と散乱を焼いてあるので、光に背いた側やこぶの谷が暗くなる
            void SixGather(float3 wp, float3 tr, float3 tu, float3 tf, out float3 px, out float3 nx, out float3 py, out float3 ny, out float3 pz, out float3 nz, out float3 inner)
            {
                px = 0; nx = 0; py = 0; ny = 0; pz = 0; nz = 0;
                float3 amb = _MrpFltAmb.rgb * (1.0 - 0.6 * saturate(_MrpCity.x));
                // 場所の光: 周りから均等に来る分・霞が一番明るい所 (化物のいる方・いなければ焔の明るい方) から低く来る分・上からの空の分。
                // 瓦礫の材質と同じ向きと割合にする (同じ画面の中で煙と瓦礫の明るい側が揃う)
                float ks = _MrpMatK3.y;
                float3 kd = dot(_MrpMatKey.xyz, _MrpMatKey.xyz) > 0.01 ? _MrpMatKey.xyz : float3(0.6, 0.45, -0.66);
                if (_MrpFltBoss.w > 0.0)
                {
                    float3 tb = _MrpFltBoss.xyz - wp;
                    kd = float3(tb.x, 0.0, tb.z) * rsqrt(max(dot(tb.xz, tb.xz), 1.0));
                    kd = normalize(kd + float3(0.0, clamp(tb.y * rsqrt(max(dot(tb, tb), 1.0)), 0.25, 0.7), 0.0));
                }
                float3 even = amb * (0.34 / 3.0) * (1.0 - ks);
                px += even; nx += even; py += even; ny += even; pz += even; nz += even;
                SixAdd(px, nx, py, ny, pz, nz, amb * (0.68 * ks), kd, tr, tu, tf);
                SixAdd(px, nx, py, ny, pz, nz, amb * 0.2, float3(0, 1, 0), tr, tu, tf);
                float3 Lb = _MrpFltBoss.xyz - wp;
                float db = dot(Lb, Lb);
                float rb = max(_MrpFltBossCol.w, 1.0) * 2.2;
                SixAdd(px, nx, py, ny, pz, nz, _MrpFltBossCol.rgb * (_MrpFltBoss.w * 0.5 / (1.0 + db / (rb * rb))), Lb * rsqrt(db + 1e-4), tr, tu, tf);
                inner = 0;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    float3 L = _MrpFltLights[k * 2].xyz - wp;
                    float r = _MrpFltLights[k * 2].w;
                    float d2 = dot(L, L);
                    float att = saturate(1.0 - d2 / (r * r + 1e-3));
                    float3 c = _MrpFltLights[k * 2 + 1].rgb * (att * att);
                    SixAdd(px, nx, py, ny, pz, nz, c, L * rsqrt(d2 + 1e-4), tr, tu, tf);
                    // 塊の中の火 (爆発) は、光に背いた側も内から照らす
                    inner += c * 0.15;
                }
            }

            float3 SixLight(float3 wp, float4 a, float4 b, float3 tr, float3 tu, float3 tf)
            {
                float3 px, nx, py, ny, pz, nz, inner;
                SixGather(wp, tr, tu, tf, px, nx, py, ny, pz, nz, inner);
                return px * a.r + nx * b.r + py * a.g + ny * b.g + pz * b.b + nz * a.b + inner;
            }

            #ifdef MRP_LITE
            float3 SixLit(v2fLite i, float4 a, float4 b)
            {
                return i.px.rgb * a.r + i.nx.rgb * b.r + i.py.rgb * a.g + i.ny * b.g + i.pz * b.b + i.nz * a.b + float3(i.px.w, i.nx.w, i.py.w);
            }
            #endif

            // 連番の地図を読む。uv.x の 2 ごとの帯 = 次のコマへ混ぜる段 (0..7・帯の頭が head)・uv.y の 2 ごと = コマ + 32 × 種 + 64 × 向き。
            // 粒ごとに 45° ずつ回して半分は裏返し、地図の右と上の世界の向き (tr・tu) も同じだけ回す。inside = 回した板の角の外は 0
            // gx/gy = 板の uv の画素ごとの変化 (分かれ道の外で取る: 分かれ道の中で微分の要る読みをすると、分かれ道ごと畳まれる)
            void SixRead(float2 uv, float2 gx, float2 gy, float head, sampler2D sa, sampler2D sb, out float4 a, out float4 b, out float3 tr, out float3 tu, out float inside)
            {
                float mix = floor((head + 1.0 - uv.x) * 0.5);
                float cell = floor(uv.y * 0.5);
                float2 d = float2(uv.x - head + 2.0 * mix, uv.y - cell * 2.0) - 0.5;
                float f0 = fmod(cell, 32.0), sp = floor(fmod(cell, 64.0) / 32.0), turn = floor(cell / 64.0);
                float fx = 1.0 - 2.0 * fmod(turn, 2.0); // -1 = 裏返す
                float ang = floor(turn * 0.5) * 0.7853982 + 0.3;
                float ca = cos(ang), sa_ = sin(ang);
                float2 tc = float2((ca * d.x + sa_ * d.y) * fx, -sa_ * d.x + ca * d.y);
                inside = step(abs(tc.x), 0.5) * step(abs(tc.y), 0.5);
                tc = clamp(tc, -0.49, 0.49) + 0.5;
                float fa = f0 + 32.0 * sp, fb = fa + step(f0, 30.5);
                float2 ua = (float2(fmod(fa, 8.0), 7.0 - floor(fa / 8.0)) + tc) * 0.125;
                float2 ub = (float2(fmod(fb, 8.0), 7.0 - floor(fb / 8.0)) + tc) * 0.125;
                float k = mix * 0.125;
                // 地図の上の変化 = 板の uv の変化を同じだけ回して 1/8 にした物
                float2 dx = float2((ca * gx.x + sa_ * gx.y) * fx, -sa_ * gx.x + ca * gx.y) * 0.125;
                float2 dy = float2((ca * gy.x + sa_ * gy.y) * fx, -sa_ * gy.x + ca * gy.y) * 0.125;
                #ifdef MRP_LITE
                float2 un = k < 0.5 ? ua : ub;
                a = tex2Dgrad(sa, un, dx, dy);
                b = tex2Dgrad(sb, un, dx, dy);
                #else
                a = lerp(tex2Dgrad(sa, ua, dx, dy), tex2Dgrad(sa, ub, dx, dy), k);
                b = lerp(tex2Dgrad(sb, ua, dx, dy), tex2Dgrad(sb, ub, dx, dy), k);
                #endif
                float3 cr = UNITY_MATRIX_V[0].xyz, cu = UNITY_MATRIX_V[1].xyz;
                tr = (cr * ca + cu * sa_) * fx;
                tu = cu * ca - cr * sa_;
            }

            V2F vert(appdata v)
            {
                V2F o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                o.uv = v.uv;
                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.wn = wp.xz * 0.03 + wp.y * 0.02;
                o.wp = wp;
                #ifdef MRP_LITE
                o.px = 0; o.nx = 0; o.py = 0; o.ny = 0; o.pz = 0; o.nz = 0;
                if (v.uv.x < -21.5)
                {
                    // 地図の右と上の向きは SixRead と同じ式 (粒ごとの回しと裏返し)。uv.y は 2 ごとの帯なので、四隅のどこでも同じ粒の番号になる
                    float turn = floor(floor(v.uv.y * 0.5) / 64.0), fx = 1.0 - 2.0 * fmod(turn, 2.0), ang = floor(turn * 0.5) * 0.7853982 + 0.3;
                    float ca = cos(ang), sa_ = sin(ang);
                    float3 cr = UNITY_MATRIX_V[0].xyz, cu = UNITY_MATRIX_V[1].xyz, px, nx, py, ny, pz, nz, inner;
                    SixGather(wp, (cr * ca + cu * sa_) * fx, cu * ca - cr * sa_, normalize(_WorldSpaceCameraPos - wp), px, nx, py, ny, pz, nz, inner);
                    o.px = half4(px, inner.r); o.nx = half4(nx, inner.g); o.py = half4(py, inner.b); o.ny = ny; o.pz = pz; o.nz = nz;
                }
                #endif
                return o;
            }

            half4 frag(V2F i) : SV_Target
            {
                float m;
                float2 uvdx = ddx(i.uv), uvdy = ddy(i.uv);
                if (i.uv.x >= 15.5)
                {
                    // 噴射口の炎の殻 (軸のまわりの筒の面)。輪郭への薄れと先への薄れは頂点の色に入っている。
                    // ここでは噴き出す向きへ速く流れる濃淡を乗せる (軸のまわりでは継ぎ目なく回る)。芯はほぼ一定の白
                    float a = i.uv.x - 16.0;
                    float lv = floor(i.uv.y * 0.5);
                    float ang = i.uv.y - lv * 2.0;
                    float n1 = tex2D(_Noise, float2(a * 1.6 - _Time.y * 6.0, ang * 2.0 + lv * 0.13)).r;
                    float n2 = tex2D(_Noise, float2(a * 3.7 - _Time.y * 9.5, ang * 3.0 + 0.4)).r;
                    m = lv > 7.5 ? 0.8 + 0.4 * n1 : 0.3 + 0.9 * n1 + 0.7 * n1 * n2;
                    return half4(i.color.rgb * m * (1.0 + _MrpFltHdr), 0);
                }
                if (i.uv.x >= 12.5)
                {
                    // 化物の光の柱の殻 (軸のまわりの筒の面): d = 目からの距離・ang = 軸のまわり 0..1・lv = 層。
                    // 輪郭への薄れ・両端の薄れ・消える時の薄れは頂点の色に入っている。ここでは殻ごとに速さの違う流れを乗せる:
                    // 模様は目から先へ押し出されて流れ (内の殻ほど速い)、見る向きを変えると殻どうしの模様がずれて奥行きが見える。
                    // 模様の細かさは距離で決めるので、柱が長くても短くても同じ。軸のまわりでは継ぎ目なく回る
                    float d = (i.uv.x - 13.0) * 4096.0;
                    float lv = floor(i.uv.y * 0.5);
                    float ang = i.uv.y - lv * 2.0;
                    float sp = lv > 2.5 ? 0.5 : 1.0 + lv * 0.45;
                    float n1 = tex2D(_Noise, float2(d * 0.0035 - _Time.y * 4.6 * sp, ang * 2.0 + lv * 0.21)).r;
                    float n2 = tex2D(_Noise, float2(d * 0.0085 - _Time.y * 7.3 * sp, ang * 3.0 + 0.5 + lv * 0.37)).r;
                    // 焼けた空気はまだらに沸く・血の色の殻は筋になって濃淡が流れる・象牙色の殻は濃淡が流れる・白い芯はほぼ一定
                    if (lv > 2.5) m = 0.2 + 2.4 * n1 * n2;
                    else if (lv > 1.5) m = 0.85 + 0.3 * n1;
                    else if (lv > 0.5) m = 0.55 + 0.6 * n1 + 0.3 * n2;
                    else m = 0.3 + 1.1 * n1 * n1 + 0.5 * n2;
                    return half4(i.color.rgb * m * (1.0 + _MrpFltHdr * (lv > 1.5 && lv < 2.5 ? 0.9 : 0.0)), 0);
                }
                if (i.uv.x >= 9.5)
                {
                    // 化物の光の柱: a = 根元 (目) 0 → 先 1・y = 軸からの横 (-1..1)・lv = 層 (0 外の淡い光・1 中の光・2 白い芯・3 焼けた空気)。
                    // 柱の中の明るさの濃淡は先から目へ流れる (捕らえた物を引き寄せる向き)。先は溶けるように消える。
                    // 焼けた空気の層は縁が大きく沸き立ち、まだらに揺らぐ (熱で空気が膨らむ)
                    float a = saturate(i.uv.x - 10.0);
                    float lv = floor(i.uv.y * 0.5);
                    float y = abs((i.uv.y - lv * 2.0) * 2.0 - 1.0);
                    float n1 = tex2D(_Noise, float2(a * 2.2 + _Time.y * 2.6, y * 0.3 + lv * 0.21 + i.wn.x * 0.2)).r;
                    float n2 = tex2D(_Noise, float2(a * 5.3 + _Time.y * 4.1, y * 0.6 + 0.5 + lv * 0.37)).r;
                    float flow = 0.65 + 0.5 * n1 + 0.25 * n2;
                    float env = 0.8 + 0.2 * n2;
                    float prof;
                    if (lv > 2.5)
                    {
                        float n3 = tex2D(_Noise, float2(a * 1.3 - _Time.y * 0.9, y * 0.45 + i.wn.y * 0.3)).r;
                        float edge = 0.45 + 0.75 * n3 * n1;
                        prof = pow(saturate(1.0 - y / edge), 2.6) * (0.55 + 0.9 * n3);
                    }
                    // 中の光は縁のはっきりした熱い束・白い芯は太さの揃った棒 (縁だけ細くぼける) にして、重い光の量を見せる
                    else prof = lv < 0.5 ? pow(saturate(1.0 - y / env), 2.2) : (lv < 1.5 ? pow(saturate(1.0 - y / env), 0.9) : 1.0 - smoothstep(0.5 * env, 0.85 * env, y));
                    float along = smoothstep(0.0, 0.03, a) * (1.0 - smoothstep(0.9 + 0.05 * n1, 1.0, a));
                    m = prof * along * (lv > 1.5 && lv < 2.5 ? 0.85 + 0.3 * n1 : flow);
                    // 白い芯は画面の仕上げで強くにじむほど明るく (光の量の重さ)
                    return half4(i.color.rgb * m * (1.0 + _MrpFltHdr * (lv > 1.5 && lv < 2.5 ? 2.4 : 1.0)), 0);
                }
                if (i.uv.x < -41.5)
                {
                    // 流体シミュレーションを焼いた火の玉: 煤の煙はその場の光を受け、炎は手前の煙に隠された後の光を自分で出す。
                    // 頂点の色 = 炎の色 (白熱 → 橙 → 赤へ冷める)・a = 煤が後ろを隠す量
                    float4 a, b; float3 tr, tu; float inside;
                    SixRead(i.uv, uvdx, uvdy, -44.0, _FireA, _FireB, a, b, tr, tu, inside);
                    #ifdef MRP_LITE
                    float3 lit = SixLit(i, a, b);
                    #else
                    float3 tf = normalize(_WorldSpaceCameraPos - i.wp);
                    float3 lit = SixLight(i.wp, a, b, tr, tu, tf);
                    #endif
                    float al = a.a * inside;
                    float cover = i.color.a * al;
                    float e = b.a * inside;
                    // 炎の色は温度で決める: 炎の光の強さ (塊の芯ほど強い) × 粒の熱さ (頂点の色の緑と赤の比。白熱から赤へ冷めると下がる)。
                    // 温度の低い所は暗い赤・中は橙・芯は黄白 (炎の色の並び)。明るさは頂点の色の一番明るい成分 (寿命で薄れる) に合わせる
                    float pk = max(i.color.r, max(i.color.g, i.color.b));
                    float heat = saturate(i.color.g / max(i.color.r, 0.004));
                    // 地図の炎の光は 1 つのコマの中で差が小さい (0.45〜0.8 ほど) ので、差を引き伸ばしてから温度にする
                    float tmp = saturate((e - 0.22) * 2.0) * (0.55 + 0.5 * heat);
                    float3 ramp = lerp(float3(0.55, 0.06, 0.01), float3(1.0, 0.36, 0.05), smoothstep(0.05, 0.35, tmp));
                    ramp = lerp(ramp, float3(1.0, 0.72, 0.3), smoothstep(0.35, 0.65, tmp));
                    ramp = lerp(ramp, float3(1.0, 0.95, 0.82), smoothstep(0.65, 0.95, tmp));
                    float3 flame = ramp * (pk * pow(e, 0.8) * 1.4);
                    return half4(0.08 * lit * cover + flame * (1.0 + _MrpFltHdr * 0.6 * e), cover);
                }
                if (i.uv.x < -21.5)
                {
                    // 流体シミュレーションを焼いた煙と土煙
                    float4 a, b; float3 tr, tu; float inside;
                    SixRead(i.uv, uvdx, uvdy, -24.0, _SmokeA, _SmokeB, a, b, tr, tu, inside);
                    #ifdef MRP_LITE
                    float3 lit = SixLit(i, a, b);
                    #else
                    float3 tf = normalize(_WorldSpaceCameraPos - i.wp);
                    float3 lit = SixLight(i.wp, a, b, tr, tu, tf);
                    #endif
                    float al = a.a * inside;
                    // 頂点の色は乗算済み。寿命の終わりは隠す量が 0 で色だけが残る作りなので、そのまま使うと薄れた煙が後ろを隠さず
                    // 光だけを足し、大きな粒が重なって光る塊になる。煙は光らないので、隠す量あたりの色 (光を返す割合) に戻して
                    // 上限を付け、薄れる時は返す光も一緒に薄れる。上限は一番明るい成分で掛ける (成分ごとに切ると色味が灰色へ揃う)。
                    // 地図の光は塊の中の影と散乱まで含むので、前の球の描き方 (2.4) より受ける光の和が大きい。同じ明るさの場面で揃う倍率
                    float cover = i.color.a;
                    float3 alb = i.color.rgb / max(cover, 0.004);
                    alb *= min(1.0, 0.45 / max(max(alb.r, max(alb.g, alb.b)), 1e-4));
                    return half4(alb * lit * (1.5 * al * cover), cover * al);
                }
                if (i.uv.x < -18.5)
                {
                    // 火の塊: 板を球として扱い、球の面の世界での向き n0 から模様を読む (見る向きを変えると、球を回り込んだように模様が動く)。
                    // 模様は上へ昇りながら沸く。濃淡の高い所が熱い筋 (白へ寄る)・低い所は冷めた煤の殻で、頂点の a の分だけ後ろを隠す。
                    // 縁は同じ模様で崩す (向きを変えると輪郭の形も変わる)
                    float k = floor(i.uv.y * 0.5);
                    float2 d = float2(i.uv.x + 20.0, i.uv.y - k * 2.0) * 2.0 - 1.0;
                    float r2 = dot(d, d);
                    float z = sqrt(saturate(1.0 - r2));
                    float3 cr = UNITY_MATRIX_V[0].xyz, cu = UNITY_MATRIX_V[1].xyz;
                    float3 vdir = normalize(_WorldSpaceCameraPos - i.wp);
                    float3 n0 = cr * d.x + cu * d.y + vdir * z;
                    float sd = k * 0.173;
                    float n1 = tex2D(_Noise, n0.xz * 0.42 + float2(n0.y * 0.3 + sd, sd * 1.7 - n0.y * 0.25 - _Time.y * 0.32)).r;
                    float n2 = tex2D(_Noise, n0.zx * 0.95 + float2(sd * 2.3 - _Time.y * 0.55, n0.y * 0.8 + sd)).r;
                    float r = sqrt(r2) * (0.74 + 0.55 * n1);
                    float mk = 1.0 - smoothstep(0.62, 0.98, r);
                    float heat = saturate(n1 * n2 * 3.2 + z * 0.3 - 0.3);
                    float3 hot = i.color.rgb + 0.35 * max(i.color.r, max(i.color.g, i.color.b)) * float3(1.0, 0.9, 0.7);
                    float3 c = lerp(i.color.rgb * 0.16, hot, heat * heat) * (0.4 + 0.9 * heat);
                    return half4(c * mk * (1.0 + _MrpFltHdr * 0.6 * heat), i.color.a * mk * (1.0 - 0.5 * heat));
                }
                if (i.uv.x < -15.5)
                {
                    // 立体の欠片の面: 形の番号で輪郭を切り (8 = 面いっぱい・7 = 花びらの欠片・4〜6 = 裂けた板・1〜3 = いびつな塊・0 = 四角寄り)、
                    // 面の本当の向き (世界の位置の微分) でその場の光を受ける。薄い板は裏から見ても同じに受ける
                    float k = floor(i.uv.y * 0.5);
                    float2 d = float2(i.uv.x + 17.0, i.uv.y - k * 2.0) * 2.0 - 1.0;
                    float r = 0.0;
                    if (k < 7.5)
                    {
                        float a = atan2(d.y, d.x);
                        r = k < 0.5 ? max(abs(d.x) * 1.15, abs(d.y) * 1.6)
                                    : length(d) / (0.8 + 0.06 * sin(a * 2.0 + k * 1.7) + 0.045 * sin(a * 3.0 + k * 4.1) + 0.03 * sin(a * 5.0 + k * 2.3));
                        if (k > 3.5 && k < 6.5)
                        {
                            float nn = 3.0 + fmod(k, 3.0);
                            r = 0.0;
                            for (int e = 0; e < 5; e++)
                            {
                                if (e < nn)
                                {
                                    float th = k * 1.3 + e * 6.2831853 / nn + 0.35 * sin(k * 3.1 + e * 1.7);
                                    float hh = 0.55 + 0.3 * frac(sin(k * 7.3 + e * 3.1) * 43758.5);
                                    r = max(r, dot(d, float2(cos(th), sin(th))) / hh * 0.92);
                                }
                            }
                        }
                        else if (k > 6.5)
                        {
                            float2 q = float2(d.x - 0.1 * d.y * d.y, d.y);
                            r = length(q / float2(0.5 * (0.55 + 0.45 * saturate(d.y * 0.5 + 0.5)), 1.0));
                        }
                    }
                    float aa = fwidth(r) * 1.5 + 1e-4;
                    float mk = k > 7.5 ? 1.0 : 1.0 - smoothstep(0.92 - aa, 0.92 + aa, r);
                    float3 fn = cross(ddy(i.wp), ddx(i.wp));
                    float3 n = fn * rsqrt(max(dot(fn, fn), 1e-12));
                    float3 vdir = normalize(_WorldSpaceCameraPos - i.wp);
                    // 縁から見て面積がほぼ無い面は向きが出ないので、カメラへ向いた面として扱う
                    if (dot(fn, fn) < 1e-12) n = vdir;
                    if (dot(n, vdir) < 0.0) n = -n;
                    float3 lit = FxLight(i.wp, n, 0.15, 0.0);
                    // 頂点の a = 自分で光る割合 (焼けて赤い塊は光を受けなくても見える)
                    float glow = i.color.a;
                    float3 c = i.color.rgb * (lit * (1.0 - glow) * 2.4 + glow * 1.6);
                    return half4(c * mk, mk);
                }
                if (i.uv.x < -11.5)
                {
                    // 光を受ける煙と灰: 板を球のふくらみとして扱う。ノイズで縁を崩し、同じノイズでふくらみの向きもずらして
                    // こぶのある塊にする。板はカメラを向いているので、ふくらみの向きはカメラの右・上・手前から作る。
                    // その場の光へ向いた側が明るく、背いた側は陰になる (柱や熾火のそばを通ると、塊の片側だけが照らされる)
                    float k = floor(i.uv.y * 0.5);
                    float2 d = float2(i.uv.x + 14.0, i.uv.y - k * 2.0) * 2.0 - 1.0;
                    float3 cr = UNITY_MATRIX_V[0].xyz, cu = UNITY_MATRIX_V[1].xyz;
                    float3 vdir = normalize(_WorldSpaceCameraPos - i.wp);
                    // 球の面の世界での向き。こぶの模様はここから読む (カメラが回ると、球の別の側の模様が見えてくる)
                    float z0 = sqrt(saturate(1.0 - dot(d, d)));
                    float3 n0 = cr * d.x + cu * d.y + vdir * z0;
                    float sd = k * 0.173;
                    float n1 = tex2D(_Noise, n0.xz * 0.38 + float2(n0.y * 0.27 + sd, sd * 1.7 - n0.y * 0.21) + i.wn * 0.15).r;
                    float n2 = tex2D(_Noise, n0.zx * 0.8 + float2(sd * 2.3, n0.y * 0.7 + sd) - i.wn * 0.2).r;
                    float r = length(d) * (0.8 + n1 * 0.42);
                    float m = saturate(1.0 - r);
                    m = m * m * (3.0 - 2.0 * m);
                    float2 db = d + (float2(n1, n2) - 0.5) * 1.1;
                    float z = z0 + 0.3;
                    float3 n = normalize(cr * db.x + cu * db.y + vdir * z);
                    float3 lit = FxLight(i.wp, n, 0.45, 0.3);
                    // こぶの谷は少し暗い (塊の中で光が届きにくい所)
                    float occ = 0.7 + 0.3 * n2;
                    return half4(i.color.rgb * lit * occ * 2.4 * m, i.color.a * m);
                }
                if (i.uv.x < -7.5)
                {
                    // 低く漂う霧の塊: 横長の楕円を 2 つの大きさのノイズで崩し、ゆっくり形を変える。縁ほど薄い
                    float2 q = float2(i.uv.x + 10.0, i.uv.y) * 2.0 - 1.0;
                    float r = length(q * float2(1.0, 1.15));
                    float body = saturate(1.0 - r);
                    body = body * body * (3.0 - 2.0 * body);
                    float n1 = tex2D(_Noise, q * float2(0.32, 0.22) + i.wn * 0.08 + _Time.y * float2(0.011, 0.004)).r;
                    float n2 = tex2D(_Noise, q * float2(0.8, 0.55) + i.wn * 0.15 - _Time.y * float2(0.017, 0.006)).r;
                    m = body * saturate((n1 * 0.75 + n2 * 0.45) * 1.7 - 0.55);
                    // 霧の光は下の街の明かりの照り返しなので、停電で街が暗くなると一緒に暗くなる (隠す量はそのまま)
                    return fixed4(i.color.rgb * m * (1.0 - 0.85 * saturate(_MrpCity.x)), i.color.a * m);
                }
                if (i.uv.x < -1.5)
                {
                    float k = floor(i.uv.y * 0.5);
                    float2 d = float2(i.uv.x + 4.0, i.uv.y - k * 2.0) * 2.0 - 1.0;
                    float a = atan2(d.y, d.x);
                    // いびつな輪郭 (形ごとに位相を変えた小さな揺らぎを重ねる。揺らぎを大きくすると星や花の記号に見える)。0 は板の切れ端らしく四角寄り
                    float r = k < 0.5 ? max(abs(d.x) * 1.15, abs(d.y) * 1.6)
                                      : length(d) / (0.8 + 0.06 * sin(a * 2.0 + k * 1.7) + 0.045 * sin(a * 3.0 + k * 4.1) + 0.03 * sin(a * 5.0 + k * 2.3));
                    if (k > 3.5 && k < 6.5)
                    {
                        // 裂けた外板の破片: 形ごとに向きと距離の違う 3〜5 本の直線で切った角ばった板
                        float n = 3.0 + fmod(k, 3.0);
                        r = 0.0;
                        for (int e = 0; e < 5; e++)
                        {
                            if (e < n)
                            {
                                float th = k * 1.3 + e * 6.2831853 / n + 0.35 * sin(k * 3.1 + e * 1.7);
                                float hh = 0.55 + 0.3 * frac(sin(k * 7.3 + e * 3.1) * 43758.5);
                                r = max(r, dot(d, float2(cos(th), sin(th))) / hh * 0.92);
                            }
                        }
                    }
                    else if (k > 6.5)
                    {
                        // ちぎれた花びら: 根元が細く先が丸い涙形で、少し反る
                        float2 q = float2(d.x - 0.1 * d.y * d.y, d.y);
                        r = length(q / float2(0.5 * (0.55 + 0.45 * saturate(d.y * 0.5 + 0.5)), 1.0));
                    }
                    float aa = fwidth(r) * 1.5 + 1e-4;
                    m = 1.0 - smoothstep(0.92 - aa, 0.92 + aa, r);
                    float lit = 0.62 + 0.38 * saturate(dot(d, float2(-0.55, 0.65)) * 0.8 + 0.5);
                    lit *= 1.0 - 0.25 * smoothstep(0.55, 0.92, r);
                    return fixed4(i.color.rgb * lit * m, i.color.a * m);
                }
                if (i.uv.x >= 6.5)
                {
                    // 放電の線の 1 区切り (uv.x - 7 = 通り道に沿った位置・uv.y = 横)。細く白い芯と、空気が光る青白いにじみ。
                    // 芯は画面の仕上げで強くにじむほど明るく (一瞬の強い光)
                    float y = abs(i.uv.y * 2.0 - 1.0);
                    float core = 1.0 - smoothstep(0.05, 0.15, y);
                    float glow = exp(-y * y * 16.0) * 0.55 + exp(-y * 4.5) * 0.18;
                    float3 hot = i.color.rgb + 0.7 * max(i.color.r, max(i.color.g, i.color.b));
                    return half4((i.color.rgb * glow + hot * core) * (1.0 + 1.5 * _MrpFltHdr), 0);
                }
                if (i.uv.x >= 4.5)
                {
                    // 噴射口の炎: a = 根元 0 → 先 1・y = 軸からの横 (-1..1)・h = 出力の段 (0..1)。
                    // 根元の白い芯 (出力で伸びる)・外へ広がって先で消える炎・加速の時だけ芯の後ろに並ぶ菱形の節。ノイズが軸に沿って流れて揺らす
                    float a = saturate(i.uv.x - 5.0);
                    float lv = floor(i.uv.y * 0.5);
                    float h = lv / 7.0;
                    float y = abs((i.uv.y - lv * 2.0) * 2.0 - 1.0);
                    float n = tex2D(_Noise, float2(a * 1.3 - _Time.y * 5.0, y * 0.35 + lv * 0.13 + i.wn.x)).r;
                    float env = (0.55 + 0.45 * pow(a, 0.7)) * (0.9 + 0.2 * n);
                    float body = pow(saturate(1.0 - y / env), 1.4) * pow(saturate(1.0 - a), 0.7 + 1.2 * (1.0 - h)) * smoothstep(0.0, 0.04, a);
                    float glow = pow(saturate(1.0 - y), 3.0) * pow(saturate(1.0 - a), 1.6) * 0.22 * smoothstep(0.0, 0.04, a);
                    float coreL = 0.14 + 0.18 * h;
                    float coreW = 0.42 * saturate(1.0 - a / coreL);
                    float core = pow(saturate(1.0 - y / max(coreW, 1e-3)), 1.4) * step(a, coreL) * smoothstep(0.0, 0.03, a);
                    float d = abs(frac((a - coreL) * (3.5 + 2.0 * h)) - 0.5) * 2.0;
                    float dia = saturate(1.0 - (d / 0.8 + y / (0.4 * env)));
                    dia = pow(dia, 1.3) * smoothstep(0.5, 0.9, h) * saturate(1.0 - a * 1.3) * step(coreL, a);
                    // 芯と節は白へ寄せる (足す白も頂点の明るさに比例させる: 軸を正面から見て薄めた板が白く残らない)
                    float3 hot = i.color.rgb + 0.35 * max(i.color.r, max(i.color.g, i.color.b));
                    float3 c = i.color.rgb * ((body * 0.5 + glow) * (0.85 + 0.3 * n)) + core * 0.75 * hot + dia * 0.9 * hot;
                    return half4(c * (1.0 + _MrpFltHdr), 0);
                }
                if (i.uv.x >= 1.5)
                {
                    float x = i.uv.x - 2.0;
                    float y = abs(i.uv.y * 2.0 - 1.0);
                    m = saturate(1.0 - y) * smoothstep(0.0, 0.5, x);
                    m *= m;
                }
                else
                {
                    float2 d = i.uv * 2.0 - 1.0;
                    float n = tex2D(_Noise, i.uv * 0.6 + i.wn).r;
                    float r = length(d) * (0.85 + n * 0.35);
                    m = saturate(1.0 - r);
                    m = m * m * (3.0 - 2.0 * m);
                }
                return fixed4(i.color.rgb * m, i.color.a * m);
            }
            ENDCG
        }
    }
}
