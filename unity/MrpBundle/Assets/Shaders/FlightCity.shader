// 3D の艦隊戦の夜の街 (ビル・地面・格子の塔・高架の道路)。窓・道・街灯の光は絵を持たず、位置と頂点の値から描く。
// 頂点: NORMAL = 法線 xyz + w (材質 + 8 × 壁の種類) / 127・COLOR = r 建物の種・g 壁の作り × 16 + 8・b 窓の点く割合・a ちらつきの組・
// TEXCOORD0 = 壁に沿った長さ・地面からの高さ (単位)。
// 遠くで窓や道の線が画素より細くなったら、線と窓の平均の明るさへ寄せる (ちらつきとモアレを出さない)。
// _MrpCity = x 停電の暗さ (街全体・0..1)・y 地面の高さ・z 街の明るさ・w 停電で車が止まっていた秒の合計
// _MrpFltLights の奇数番の w = 場面の時計 (秒)・自分の船の街の x・z・地面からの高さ
// _MrpCityAlarm = x 警報が鳴ってからの秒 (鳴っていない間は大きな負)・y 明かりが戻り始める秒・zw 停電が広がり始める点 (世界の xz)
// 警報の間は電気が止まる: 塔から外へ停電が広がり、建物ごとに数回またたいて消える。残るのは非常灯の窓がわずかと、
// ゆっくり脈打つ航空障害灯だけ。戻る時は建物ごとにばらばらに点き直す
Shader "MRP/FlightCity"
{
    Properties
    {
        _Noise ("Noise", 2D) = "gray" {}
        _RubA ("Rubble albedo+height", 2D) = "gray" {}
        _RubN ("Rubble normal+rough+ao", 2D) = "bump" {}
        _SlabA ("Slab albedo+height", 2D) = "gray" {}
        _SlabN ("Slab normal+rough+ao", 2D) = "bump" {}
    }

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Cull Back
        ZWrite On
        ZTest LEqual

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            // 1 本に全部の描き方が入っているので、使っていない計算も画素ごとの重さになる。場面に合わせて抜いた物を使い分ける
            // (選ぶのは FlightCity.PickShader)。無印 = 全部入り・MRP_SOLID = 街が溶けていない間 (絵は同じ。画素を捨てる命令が
            // 無いので、手前の棟に隠れた画素を描かずに済む)・MRP_LITE = 描画の余裕が小さいスマホ (SOLID に加えて、窓の奥の部屋・
            // 瓦礫の写真の材質・断面の細かい模様・ひびの枝を省く)
            #pragma multi_compile _ MRP_SOLID MRP_LITE
            #if defined(MRP_SOLID) || defined(MRP_LITE)
            #define MRP_NOMELT
            #endif
            #include "UnityCG.cginc"

            sampler2D _Noise;
            float4 _MrpFltSky;       // rgb = 霞の色・a = 霞む距離
            float4 _MrpFltLights[8];
            float4 _MrpCity;
            float4 _MrpCityAlarm;
            float4 _MrpCityOrg;      // xy = 街の原点の世界の xz (区画の格子はここから測る)
            float _MrpCityClock;     // 崩れの時計 (秒・崩れている棟がある間だけ進む)
            float4 _MrpCityCracks[24]; // 船がぶつかった壁のひび 12 個 × 2 = (場面の原点から測った位置 xyz・半径) (壁の法線 xyz・種 + 強さ 0..0.99)
            float _MrpCityCrackN;      // 回すひびの数 (後ろの空きは回さない)
            float4 _MrpFltOrg;         // 場面の原点 (シムの座標 = 世界 - これ)
            float _MrpFltDetail;       // 見た目の細かさ (1 = PC・0 = 描画の余裕が小さい端末: ひびの枝と同心のひびを描かない)
            #include "FlightLight.cginc"
            sampler2D _RubA, _RubN, _SlabA, _SlabN; // 瓦礫と床版の写真測量の材質 (色+高さ / 法線+粗さ+くぼみ)
            #include "FlightMat.cginc"
            #include "FlightQuake.cginc"
            #include "FlightFog.cginc"
            #include "FlightMelt.cginc"
            #include "FlightTower.cginc"
            #include "FlightSlide.cginc"

            // k = 崩れ (崩れ始めた時刻 (0 = 立っている)・棟の中心 x・z・棟の高さ)
            struct appdata { float4 vertex : POSITION; float4 normal : NORMAL; fixed4 color : COLOR; float2 uv : TEXCOORD0; float4 k : TEXCOORD1; };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 n : TEXCOORD0;   // xyz = 法線・w = 材質
                float3 wp : TEXCOORD1;
                float4 col : TEXCOORD2;
                float2 uv : TEXCOORD3;
                float power : TEXCOORD4; // 建物の電気 (1 = 点いている・0 = 停電)
                float2 ruin : TEXCOORD5; // x = 電気が落ちた (崩れ始め 0.6 秒で 1)・y = 崩れ落ちた (落ちきって 1 秒で 1)
                float3 rel : TEXCOORD6;  // カメラから見た位置 (場面の原点が遠いので、画素ごとの差はこちらで取る)
                float wcls : TEXCOORD7;  // 壁の種類 (0 表・1 隣と接する窓の無い壁・2 妻)
                float4 rp : TEXCOORD8;   // xyz = 動く前の位置 (材質の模様を貼る)・w = 割れた塊 (1)
            };

            float Hash12(float2 p)
            {
                float3 q = frac(float3(p.xyx) * 0.1031);
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            // 警報の間の電気 (seed = 建物や灯の種)。停電の前線が届くと 0.45 秒またたいて消え、戻る時も 0.35 秒またたいて点く
            float Power(float2 xz, float seed)
            {
                float s = _MrpCityAlarm.x;
                float cut = s - length(xz - _MrpCityAlarm.zw) / 900.0 - Hash12(float2(seed, 5.1)) * 0.3;
                float back = s - _MrpCityAlarm.y - Hash12(float2(seed, 8.7)) * 2.5;
                float blink = step(Hash12(float2(seed * 3.3, floor(_Time.y * 15.0))), 0.5);
                float on = cut < 0.0 ? 1.0 : (cut < 0.45 ? blink : 0.0);
                float re = back < 0.0 ? 0.0 : (back < 0.35 ? blink : 1.0);
                return max(on, re) * MonsterSag(xz, seed);
            }

            // 崩れの重力 (場面の 1 = 1 m)。土煙を出す側 (flight_sim の StepRuins・StepTopple) と C# の FlightCity も同じ値
            #define COLLAPSE_G 9.8

            // 倒立振り子の分離線の解の角から時刻の側へ (flight_city の topple と同じ式)
            float ToppleX(float th) { return log(tan((3.14159265 + th) * 0.25)); }

            // 折れて倒れる棟の上の塊 (k.w ≤ -1)。根元の縁 (軸 = k.yz・高さ = 折れた所) を軸に倒れる剛体の棒として傾き、
            // 先が地面に着く角で砕け、その場から重力で落ちて低い瓦礫になる
            float4 Topple(float4 pos, float4 k, float s, float seed, inout float3 nrm, out float2 ruin)
            {
                float G = _MrpCity.y;
                float P = -k.w - 1.0;
                float dirI = P - floor(P / 16.0) * 16.0;
                float Q = floor(P / 16.0);
                float H = floor(Q / 1024.0);
                float hb = Q - H * 1024.0;
                float L = max(H - hb, 1.0);
                float ang = dirI * (6.2831853 / 16.0);
                float2 d = float2(cos(ang), sin(ang));
                float3 rel = pos.xyz - float3(k.y, G + hb, k.z);
                float a = dot(rel.xz, d);
                float2 perp = rel.xz - a * d;
                float om = sqrt(1.5 * COLLAPSE_G / L);
                float thc = min(acos(clamp(-hb / L, -1.0, 1.0)), 1.9);
                float x0 = ToppleX(0.06);
                float tc = (ToppleX(thc) - x0) / om;
                float tf = max(s - 0.35, 0.0);
                float th = 4.0 * atan(exp(om * min(tf, tc) + x0)) - 3.14159265;
                th -= 0.06 * (1.0 - saturate(tf / 0.3)); // 震えの後に 0 から傾き始める (最初の傾きへ飛ばない)
                float cs = cos(th), sn = sin(th);
                float a2 = a * cs + rel.y * sn;
                float y2 = -a * sn + rel.y * cs;
                float under = step(nrm.y, -0.5); // 上の塊の底 = 折れた断面
                float na = dot(nrm.xz, d);
                float2 np = nrm.xz - na * d;
                float na2 = na * cs + nrm.y * sn;
                nrm = float3(np + na2 * d, -na * sn + nrm.y * cs);
                // 砕けた後: その場から真下へ落ち、瓦礫の山 (高さ R) へ潰れる
                // 落ち着く高さは頂点ごとにばらつかせて山にする (元の位置の種なので、面の境で重なる角は同じ高さ = 割れ目が開かない)
                float tau = max(tf - tc, 0.0);
                float h = hb + y2;
                float R = min(0.08 * L + 4.0, 28.0);
                float rest = min(h, R * (0.3 + 0.7 * Hash12(rel.xz * 0.21 + rel.y * 0.13)));
                // 着いた瞬間の重心の速さ (角速度 2ω sin(θ/2) × 重心までの L/2) を初速として引き継いで落ちる (止まった所から落ち直さない)
                float v0 = 2.0 * om * sin(thc * 0.5) * L * 0.5;
                float fall = v0 * tau + 0.5 * COLLAPSE_G * tau * tau;
                float y = tau > 0.0 ? max(h - fall, rest) : h;
                // 落ちながら倒れた向きへ少し崩れ広がる
                float spread = tau > 0.0 ? saturate(fall / max(h, 1.0)) * 0.12 * max(a2, 0.0) : 0.0;
                pos.xz = k.yz + d * (a2 + spread) + perp;
                pos.y = G + max(y, 0.0);
                float fallT = (sqrt(v0 * v0 + 2.0 * COLLAPSE_G * max(h, 1.0)) - v0) / COLLAPSE_G;
                // 倒れていく間は窓の明かりがまたたきながら減っていき (傾くほど消えている時が長い)、地面を打った瞬間に消える
                float blink = step(Hash12(float2(seed + 11.0, floor(s * 9.0))), 0.15 + 0.6 * saturate(tf / tc));
                float dark = tau > 0.0 ? 1.0 : blink * saturate((s - 0.35) / 0.2);
                // 断面は折れた時から焼けた瓦礫の色 (屋根の明るい色のままだと白く浮く)
                float rubble = tau > 0.0 ? saturate(tau - fallT * 0.5) : 0.0;
                ruin = float2(max(dark, 0.001), max(rubble, under * saturate((s - 0.35) / 0.3))); // x > 0 = 動いた塊に壁のひびを描かない
                return pos;
            }

            // 崩れ: 一瞬震え → 足元から沈み込みながら種の向きへ少し傾く → 地面より下へ行った分は低い瓦礫の山に潰れて外へ広がる。
            // 落ちる速さと瓦礫の高さは土煙を出す側 (flight_sim の StepRuins・flight_city の RubbleTop) と同じ式。
            // k.w < 0 は折れる棟: -1 < k.w < 0 = 根元の切り株 (震えて電気が落ち、折れ口が欠ける)・k.w ≤ -1 = 倒れる上の塊
            float4 Collapse(float4 pos, float4 k, float seed, inout float3 nrm, out float2 ruin)
            {
                ruin = 0.0;
                // 塊 (k.x < 0): -0.9 より上は窓が点いたまま・それより下は窓が消え、-1 より下の分だけ焼けた瓦礫の色 (割れ目と底は 1)。
                // 塊の yzw は動く前の位置なので、下の棟の印より先に見る
                if (k.x < 0.0) { ruin = k.x > -0.9 ? 0.0 : float2(1.0, saturate(-k.x - 1.0)); return pos; }
                // 塊に割れた棟の元の形 (k.w = -0.75) は地面の下へ隠す (塊の網目が代わりに描く)
                if (k.w < -0.6 && k.w > -0.9) { pos.y = _MrpCity.y - 4000.0; ruin = 1.0; return pos; }
                float s = _MrpCityClock - k.x;
                if (k.x <= 0.0 || s <= 0.0) return pos;
                float G = _MrpCity.y;
                float2 xz0 = pos.xz; // 震える前の位置 (頂点ごとの種はこれで取る)
                float jt = floor(s * 30.0);
                float sh = saturate(s / 0.05) * (1.0 - saturate((s - 0.25) / 0.3));
                pos.xz += (float2(Hash12(float2(seed, jt)), Hash12(float2(seed + 7.0, jt))) - 0.5) * 1.6 * sh;
                if (k.w <= -1.0) return Topple(pos, k, s, seed, nrm, ruin);
                if (k.w < 0.0)
                {
                    // 切り株: 折れ口の縁の頂点を種ごとにばらばらに欠き下げ、断面 (蓋) は焼けた瓦礫の色に
                    float hbS = -k.w * 2048.0 - 0.5;
                    float top = step(hbS - 1.0, pos.y - G);
                    float chip = Hash12(xz0 * 0.37 + seed) * min(0.06 * hbS + 2.0, 14.0);
                    pos.y -= top * chip * saturate((s - 0.35) / 0.4);
                    ruin = float2(saturate(s / 0.6), top * step(0.5, nrm.y) * saturate((s - 0.35) / 0.6));
                    return pos;
                }
                float H = max(k.w, 1.0);
                float h = pos.y - G;
                float tf = max(s - 0.35, 0.0);
                float fall = min(0.5 * COLLAPSE_G * tf * tf, H);
                float R = min(0.08 * H + 4.0, 28.0);
                float hn = h - fall;
                float y = hn > R ? hn : min(R * exp((hn - R) / (0.5 * H)), h); // 元の高さより上へは持ち上げない (足元が浮かない)
                float spread = saturate((R - hn) / H) * 0.3;
                float ang = Hash12(float2(seed, 3.3)) * 6.2832;
                float lean = 0.12 * saturate(tf / 2.0) * saturate((hn - R) * 4.0 / H);
                float2 rel = (pos.xz - k.yz) * (1.0 + spread);
                pos.xz = k.yz + rel + float2(cos(ang), sin(ang)) * (y * lean);
                pos.y = G + y;
                float fallT = sqrt(2.0 * H / COLLAPSE_G) + 0.35;
                ruin = float2(saturate(s / 0.6), saturate(s - fallT));
                return pos;
            }

            v2f vert(appdata v)
            {
                v2f o;
                float2 ruin;
                float3 nrm = v.normal.xyz;
                // 升は寄せたままの位置から決め (下の SlideOffset)、形は線の上へ戻した位置で描く
                float4 vin = v.vertex;
                vin.x = SlideSnap(vin.x, 540.0);
                vin.z = SlideSnap(vin.z, 400.0);
                float4 pos = Collapse(vin, v.k, v.color.r * 255.0, nrm, ruin);
                o.ruin = ruin;
                o.wp = mul(unity_ObjectToWorld, pos).xyz;
                // 焼いた街の地面の面 (色 g = 区分 + 1) は区分の順に少しだけカメラ側へ寄せる。
                // 同じ高さに近い面どうしが遠くで深さの細かさを超えてちらつかないように (距離に比例して寄せる)
                float gcls = floor(v.color.g * 255.0 + 0.5);
                // 法線の w = 材質 + 8 × 壁の種類 (0 表・1 隣と接する窓の無い壁・2 妻)
                float code = floor(v.normal.w * 127.0 + 0.5);
                float wcls = floor(code / 8.0);
                float mat = code - wcls * 8.0;
                float3 wp = o.wp;
                if (mat == 3.0 && gcls > 0.5) wp += (_WorldSpaceCameraPos - wp) * (gcls * 4e-5);
                // 鉄骨は遠くで画素より細くなると途切れてちらつく: 太さを 1.5 画素まで広げ、本来の太さとの比で暗くする (覆う割合の近似)
                // 軸からのずれ = (k.y, k.w - 64, k.z) (flight_city.cpp の Beam)
                if (mat == 2.0 && v.k.x == 0.0 && v.k.w > 32.0) // 崩れの印 (k.x ≠ 0) を持つ棟の頂点と取り違えない
                {
                    float3 ko = float3(v.k.y, v.k.w - 64.0, v.k.z);
                    float r = max(length(ko), 1e-4);
                    float px = length(o.wp - _WorldSpaceCameraPos) * 2.0 / (abs(UNITY_MATRIX_P[1][1]) * _ScreenParams.y);
                    float rr = max(r, 0.75 * px);
                    wp += mul((float3x3)unity_ObjectToWorld, ko) * (rr / r - 1.0);
                    o.ruin.y = r / rr;
                }
                // 帯のずれと升の上下: 描く位置だけを動かす (模様は元の位置 o.wp で描くので、動いても壁や路面の柄が滑らない)
                float3 slide = SlideOffset(v.vertex.xz);
                wp += QuakeOffset(o.wp, pos.y - _MrpCity.y) + slide;
                if (InTower(o.wp, _MrpCity.y)) wp += TowerOffset(o.wp, _MrpCity.y, nrm);
                else if (_MrpFltMelt.w != 0.0) wp += MeltSink(o.wp.xz, pos.y - _MrpCity.y);
                o.pos = UnityWorldToClipPos(wp);
                o.rel = (_MrpTowerAt.w > 0.5 ? wp : o.wp + slide) - _WorldSpaceCameraPos;
                o.n = float4(normalize(mul((float3x3)unity_ObjectToWorld, nrm)), mat);
                o.wcls = wcls;
                o.col = v.color;
                o.uv = v.uv;
                o.rp = v.k.x < 0.0 ? float4(v.k.yzw, 1.0) : float4(v.vertex.xyz, 0.0);
                o.power = Power(o.wp.xz, v.color.r * 255.0) * (1.0 - ruin.x);
                // 倒れる塔は、足元の投光器の光から外れていく
                if (InTower(o.wp, _MrpCity.y) && o.wp.y - _MrpCity.y > _MrpTowerAt.z) o.power *= 1.0 - 0.6 * saturate(_MrpTower.z);
                return o;
            }

            // 升目の線の覆う割合 (幅 w・升 1 つの単位)。画素が升より粗くなると線の平均 (w) へ寄せる
            float Lines(float2 g, float2 w, float2 fw)
            {
                float2 d = abs(frac(g + 0.5) - 0.5);
                float2 m = 1.0 - smoothstep(w * 0.5 - fw, w * 0.5 + fw, d);
                m = lerp(m, w, saturate(fw * 2.0 - 0.4));
                return 1.0 - (1.0 - m.x) * (1.0 - m.y);
            }

            // 屋上の仕上げ (頂点は増やさない)。棟ごとに コンクリートの平板・緑の防水・灰のシート・白の塗り のどれか。
            // 勾配屋根 (法線が傾いた面) は瓦か板金の列。どれも夜の空の赤い照り返しを受け、明るい仕上げほど強く返す
            float3 Roof(float3 wp, float3 n, float seed, float dist)
            {
                float2 q = wp.xz - _MrpCityOrg.xy;
                float f = Hash12(float2(seed, 2.0));
                float2 fw = fwidth(q);
                float3 base; float refl;
                if (n.y < 0.97)
                {
                    // 瓦/板金: 軒と平行な列 (高さで刻む)。色は いぶし銀・茶・黒
                    float3 tile = f < 0.45 ? float3(0.028, 0.032, 0.042) : (f < 0.75 ? float3(0.048, 0.028, 0.02) : float3(0.022, 0.022, 0.024));
                    float row = Lines(float2(wp.y / 0.45, 0.0), float2(0.18, 0.0), float2(fwidth(wp.y / 0.45), 1.0));
                    base = tile * (1.0 - 0.35 * row);
                    refl = 0.8;
                }
                else
                {
                    float grid;
                    if (f < 0.4) { base = float3(0.046, 0.04, 0.04); grid = Lines(q / 1.8, 0.07, fw / 1.8); refl = 0.9; }        // コンクリートの平板
                    else if (f < 0.62) { base = float3(0.022, 0.045, 0.034); grid = 0.0; refl = 0.7; }                            // 緑の防水
                    else if (f < 0.84) { base = float3(0.04, 0.042, 0.046); grid = Lines(float2(q.x / 3.0, 0.0), float2(0.05, 0.0), float2(fw.x / 3.0, 1.0)); refl = 1.0; } // 灰のシートの継ぎ目
                    else { base = float3(0.085, 0.08, 0.08); grid = Lines(q / 6.0, 0.03, fw / 6.0); refl = 1.8; }                   // 白い塗り
                    base *= 1.0 - 0.3 * grid;
                    // 雨の染み: 粗い升ごとの濃淡
                    float st = Hash12(floor(q / 9.0) + seed * 0.37);
                    base *= 0.82 + 0.3 * st;
                }
                // 屋上は空の赤い照り返しを受ける (停電で街明かりが消えると、照り返しも落ちる)
                float md = MonsterShade(wp.xz);
                return base * 1.5 * (1.0 - 0.6 * md) + float3(0.075, 0.009, 0.016) * refl * (0.55 + 0.45 * saturate(n.y)) * (1.0 - 0.6 * max(_MrpCity.x, md));
            }

            // ふだんの蛍光灯の小さなちらつき
            float Flicker(float seed, float cls)
            {
                return Hash12(float2(seed * 91.7, floor(_Time.y * 14.0 + cls * 3.1))) < 0.012 ? 0.35 : 1.0;
            }

            // 帯 [a, b] の中か (縁は e でぼかす)
            float Span(float x, float a, float b, float e) { return smoothstep(a - e, a + e, x) * (1.0 - smoothstep(b - e, b + e, x)); }

            // 窓の奥の部屋。窓の並びの奥に箱の部屋 (幅・高さ・奥行きを 0..1 にした升) があるとして、目からの線が最初に当たる面
            // (手前の家具・天井・床・横の壁・奥の壁) の照らされ方を返す (部屋の明かり 1 あたり・平均は 0.5 前後)。
            // p = 部屋の手前の面での位置・d = 部屋の升で測った視線 (z が奥)・nw = 部屋の横に並ぶ窓の数・
            // kind = 0 事務所 / 1 住まい / 2 倉庫・rh = 部屋の種・e = 模様の縁のぼかし (遠いほど広い)
            float Room(float2 p, float3 d, float nw, float kind, float rh, float e)
            {
                d.xy = (d.xy >= 0.0 ? 1.0 : -1.0) * max(abs(d.xy), 1e-4);
                float3 o = float3(p, 0.0);
                float3 tb = (step(0.0, d) - o) / d;
                float tm = min(min(tb.x, tb.y), tb.z);
                float3 q = o + d * tm;
                float wx = q.x * nw; // 窓 1 つを 1 とした横の位置 (灯や机は窓ごとに並ぶ)
                float v;
                if (tm == tb.y && d.y > 0.0)
                {
                    // 天井: 灯の近くほど明るい。事務所 = 窓ごとの蛍光灯の列・住まい = 真ん中の吊り下げの灯・倉庫 = 裸の電球
                    float cx = frac(wx) - 0.5, cz = q.z - 0.5;
                    v = 0.3 + 0.45 * exp(-(cx * cx + cz * cz) * 6.0);
                    if (kind < 0.5) v += 2.2 * Span(abs(cx), -1.0, 0.07, e) * Span(q.z, 0.2, 0.8, e);
                    else v += (kind < 1.5 ? 2.6 : 1.6) * exp(-(cx * cx * nw * nw + cz * cz) / (0.006 + e * e));
                }
                else if (tm == tb.y)
                {
                    // 床: 灯の下に光が溜まる。住まいは敷物の濃い四角
                    float cx = frac(wx) - 0.5, cz = q.z - 0.55;
                    v = 0.09 + 0.3 * exp(-(cx * cx + cz * cz) * 5.0);
                    if (kind > 0.5 && kind < 1.5) v *= 1.0 - 0.45 * Span(q.x, 0.2, 0.8, e) * Span(q.z, 0.3, 0.8, e);
                }
                else if (tm == tb.x)
                {
                    // 横の壁: 天井に近いほど明るく、奥へ行くほど灯から離れて暗い
                    v = (0.16 + 0.2 * q.y) * (1.05 - 0.4 * abs(q.z - 0.5));
                    // 住まい・事務所の横の壁の棚や扉の暗い影
                    float sh = Hash12(float2(rh, q.x * 3.0));
                    v *= 1.0 - 0.5 * step(0.55, sh) * Span(q.z, 0.35 + 0.3 * sh, 0.6 + 0.3 * sh, e) * Span(q.y, -1.0, 0.75, e);
                }
                else
                {
                    // 奥の壁: 上ほど明るい。扉 (どこへ続くか分からない暗い戸口)・事務所は掲示板、住まいは額と棚
                    v = 0.44 * (0.55 + 0.45 * q.y);
                    float dx = 0.1 + 0.7 * frac(rh * 7.3);
                    float door = Span(q.x, dx, dx + 0.2 / nw, e) * Span(q.y, -1.0, 0.72, e);
                    float open = step(0.5, frac(rh * 3.1));
                    v *= 1.0 - door * (open > 0.5 ? 0.92 : 0.45);
                    float fx = frac(wx + rh * 5.0);
                    float art = Span(fx, 0.3, 0.7, e) * Span(q.y, 0.45, 0.72, e) * (1.0 - door);
                    v += art * (kind < 0.5 ? 0.12 : (kind < 1.5 ? -0.12 : 0.0));
                }
                // 隅は光が届かず暗い (面の縁ほど暗くする)
                float3 m = min(q, 1.0 - q);
                float edge = tm == tb.x ? min(m.y, m.z) : (tm == tb.y ? min(m.x, m.z) : min(m.x * nw, m.y));
                v *= 0.6 + 0.4 * smoothstep(0.0, 0.15, edge);
                // 手前の家具 (机・仕切り・ソファの背・棚)。奥の面より手前で当たれば、上から照らされた暗い影の形
                float zm = kind < 0.5 ? 0.38 : (kind < 1.5 ? 0.55 : 0.5);
                float tf = zm / d.z;
                if (tf < tm)
                {
                    float2 f = o.xy + d.xy * tf;
                    float fx = frac(f.x * nw + rh * 3.0);
                    float top = kind < 0.5 ? 0.3 + 0.12 * step(0.5, frac(fx * 2.0 + rh)) : (kind < 1.5 ? 0.27 : 0.78);
                    float body = Span(f.y, -1.0, top, e);
                    if (kind > 0.5 && kind < 1.5) body *= Span(fx, 0.15, 0.85, e); // ソファは窓の幅より短い
                    if (kind > 1.5) body *= max(Span(frac(f.y * 4.0), 0.0, 0.1, e * 4.0), Span(frac(fx * 2.0), 0.0, 0.12, e * 2.0)); // 棚の板と柱
                    v = lerp(v, 0.07 + 0.25 * Span(f.y, top - 0.03, top, e), body);
                }
                return v;
            }

            // 幅 w の帯 (x = 帯の中心からの距離) を 1 画素の幅 f で平均した覆う割合。画素より細い線は薄く広がり、ちらつかない
            float Band(float x, float w, float f)
            {
                return saturate((min(x + f * 0.5, w * 0.5) - max(x - f * 0.5, -w * 0.5)) / f);
            }

            // 間隔 p で並ぶ長さ L の帯 (破線・縞)。画素が間隔より粗くなると平均 (L / p) へ寄せる
            float Dashes(float a, float L, float p, float f)
            {
                float x = a - floor(a / p + 0.5) * p;
                return lerp(Band(x, L, f), L / p, saturate(f / p * 2.0 - 0.5));
            }

            // 壁の作りごとの窓の並び (壁の作りの番号は flight_city.cpp の Fac と同じ)。uv の 1 階 = 3.8。
            // 東京の下町の実物の壁に合わせた: 全面ガラスは高い事務所だけ・大きな商業は窓のほとんど無い壁・
            // 雑居や住まいは壁の間に小さな窓・マンションはベランダ側が手すりの帯で廊下側は夜通し灯る共用廊下。
            // bw = 窓の升の横の幅 (uv)・r = 升の中の窓の範囲 (x0 x1 y0 y1)・pr = 窓のある升の割合・nw = 部屋が横にまたぐ升の数・
            // kind = 部屋の種類 (0 事務所 / 1 住まい / 2 倉庫)・ln = 窓枠の線の強さ (ガラスの壁だけ)
            void FacLayout(float fac, out float bw, out float4 r, out float pr, out float nw, out float kind, out float ln)
            {
                bw = 3.0; r = float4(0.18, 0.82, 0.25, 0.78); pr = 0.85; nw = 1.0; kind = 0.0; ln = 0.0; // 雑居・小さな事務所 (5)
                if (fac < 0.5) { bw = 3.4; r = float4(0.05, 0.95, 0.24, 0.93); pr = 1.0; nw = 2.0; ln = 0.6; }              // 事務所 (横長の窓と腰壁)
                else if (fac < 1.5) { bw = 2.1; r = float4(0.05, 0.95, 0.04, 0.96); pr = 1.0; nw = 3.0; ln = 0.55; }       // 高い事務所の全面ガラス
                else if (fac < 2.5) { bw = 4.4; r = float4(0.06, 0.94, 0.03, 0.8); pr = 1.0; kind = 1.0; }                  // マンション
                else if (fac < 3.5) { bw = 3.0; r = float4(0.26, 0.74, 0.32, 0.74); pr = 0.4; kind = 1.0; }                 // 戸建て
                else if (fac < 4.5) { kind = 1.0; }                                                                        // 店と住まい (上の階)
                else if (fac < 5.5) { }
                else if (fac < 6.5) { bw = 4.0; r = float4(0.0, 1.0, 0.36, 0.7); pr = 1.0; nw = 3.0; }                     // 大きな商業 (窓は一部の階の帯だけ)
                else if (fac < 7.5) { bw = 4.0; r = float4(0.1, 0.9, 0.7, 0.88); pr = 0.3; nw = 4.0; kind = 2.0; }          // 工場・倉庫
                else if (fac < 8.5) { bw = 3.4; r = float4(0.0, 1.0, 0.3, 0.8); pr = 1.0; nw = 3.0; ln = 0.25; }            // 学校・役所 (横に続く窓)
                else { bw = 2.6; r = float4(0.22, 0.78, 0.3, 0.75); pr = 1.0; kind = 1.0; }                                // 宿
            }

            // 窓の無い壁の面 (打ち放し・タイル・板)。床の縁の帯は街明かりを受けて明るく、縦の継ぎ目は暗い。
            // g = 升の位置 (横は窓の升・縦は階)・fw = 画素の幅 (升の単位)・tone = 棟ごとの明るさ
            // 窓の無い壁 (blank = 1) は床の縁が外に出ないので、目地は淡い打ち継ぎの線だけ
            float WallFace(float2 g, float2 fw, float tone, float blank)
            {
                float joint = 1.0 + lerp(0.8, 0.18, blank) * Band(frac(g.y + 0.5) - 0.5, 0.07, fw.y) - 0.25 * Band(frac(g.x * 0.5 + 0.5) - 0.5, 0.04, fw.x * 0.5);
                return tone * joint;
            }

            float3 Facade(v2f i, float fac, float wcls, float seed, float litRatio, float isDeck, float crackZone)
            {
                float bw; float4 r; float pr, nw, kind, ln;
                FacLayout(fac, bw, r, pr, nw, kind, ln);
                // 化物に吸われた所は前線の内側から照り返しも消える (街全体の暗さより先に、巣に近い所から)
                float md = MonsterShade(i.wp.xz);
                float cdk = max(_MrpCity.x, md);
                float3 nn = normalize(i.n.xyz);
                float hb = Hash12(float2(seed * 3.7, 11.3));
                // マンションの面の向き: ベランダは南寄り (棟ごとに ±40°)・反対が共用廊下・残りの面は小さな窓
                float side = 0.0; // 1 = ベランダ・-1 = 共用廊下
                if (fac > 1.5 && fac < 2.5 && isDeck < 0.5)
                {
                    float a = (hb - 0.5) * 1.4;
                    float b = dot(nn.xz, float2(sin(a), -cos(a)));
                    side = b > 0.5 ? 1.0 : (b < -0.5 ? -1.0 : 0.0);
                    if (side == 0.0) { bw = 3.0; r = float4(0.3, 0.7, 0.34, 0.72); pr = 0.7; }
                    if (side < 0.0) { r = float4(0.58, 0.86, 0.46, 0.82); }
                }
                // 妻: 小さな窓が縦に少しだけ並ぶ
                if (wcls > 1.5) { bw = 3.0; r = float4(0.36, 0.64, 0.4, 0.7); pr = 0.22; nw = 1.0; ln = 0.0; }
                float2 cell = float2(bw, 3.8);
                if (isDeck > 0.5) { cell = float2(2.3, 3.2); r = float4(0.05, 0.95, 0.06, 0.94); pr = 1.0; nw = 3.0; kind = 1.0; ln = 0.55; }
                float2 g = i.uv / cell;
                float2 fw = max(fwidth(g), 1e-4);
                float2 id = floor(g);
                float2 f = frac(g);
                float far = saturate(max(fw.x, fw.y) * 1.6 - 0.35);
                float blank = (wcls > 0.5 && wcls < 1.5) ? 1.0 : 0.0;
                // 1 階: 店の間口・入口 (表の面だけ)
                float ground = (id.y < 0.5 && blank < 0.5 && wcls < 1.5 && isDeck < 0.5) ? 1.0 : 0.0;
                float shopRow = ground * ((fac < 1.5 || (fac > 3.5 && fac < 6.5) || fac > 8.5) ? 1.0 : 0.0);
                if (fac > 4.5 && fac < 5.5) shopRow *= step(hb, 0.55);
                // 1 階を店や入口に使う棟は、1 階に上の階と同じ窓を並べない
                float groundUse = max(shopRow, ground * ((fac > 1.5 && fac < 3.5) ? 1.0 : 0.0));
                // 窓のある升か (升ごと・大きな商業は階ごとの帯)
                float hc = Hash12(float2(id.x * 1.31 + 7.0, id.y * 0.73) + seed * 0.913);
                float has = step(hc, pr);
                if (fac > 5.5 && fac < 6.5 && isDeck < 0.5) has = step(Hash12(float2(id.y, seed * 5.1)), 0.16);
                if (wcls > 1.5) has = step(Hash12(float2(id.x * 2.1, seed * 0.37)), pr * 1.6) * step(0.25, Hash12(id + seed * 0.21));
                has *= (1.0 - blank) * (1.0 - groundUse);
                float bright = 0.6 + 0.6 * Hash12(float2(seed * 37.1, 4.2));
                // 部屋は横に nw 個の升をまたぐ。点くか・色は部屋ごと。時々 1 つの階が丸ごと点いている
                float2 rid = float2(floor(g.x / nw), id.y);
                float h = Hash12(rid + seed * 113.7);
                float h2 = Hash12(rid * 1.37 + seed * 17.3);
                // 壁に沿った向き t と、uv の 1 が世界のいくつか (ku・kv)。壁の uv は位置の一次式なので、隣の画素との差の比から出る
                // (格子の街と焼いた街で u の進む向きが逆でも ku の符号がそれを持つ)
                float3 t = float3(-nn.z, 0.0, nn.x);
                float3 rx = ddx(i.rel), ry = ddy(i.rel);
                float2 at = float2(dot(rx, t), dot(ry, t)), ay = float2(rx.y, ry.y);
                float ku = dot(float2(ddx(i.uv.x), ddy(i.uv.x)), at) / max(dot(at, at), 1e-10);
                float kv = dot(float2(ddx(i.uv.y), ddy(i.uv.y)), ay) / max(dot(ay, ay), 1e-10);
                float floorLit = step(Hash12(float2(id.y, seed * 71.3)), 0.05);
                float lit = max(step(h, litRatio), floorLit);
                // ぶつかった所の近くの部屋は窓が割れて明かりが消える (中心ほど多く・部屋ごと)
                if (crackZone > 0.0) lit *= 1.0 - step(0.62, crackZone + Hash12(rid * 3.1 + seed * 0.7) * 0.45);
                float3 red = float3(1.0, 0.1, 0.07), warm = float3(1.0, 0.6, 0.34), pale = float3(1.0, 0.78, 0.82);
                float3 pane = h2 < 0.68 ? red : (h2 < 0.9 ? warm : pale);
                if (isDeck > 0.5) { lit = 1.0; pane = lerp(warm, red, 0.35); }
                                float paneMask = Span(f.x, r.x, r.y, fw.x) * Span(f.y, r.z, r.w, fw.y) * has;
                float3 V = normalize(i.rel);
                float Vn = max(-dot(V, nn), 0.02);
                // 部屋の照らされ方 (遠くで窓が画素に近いほど小さくなったら平均の 0.5 のまま)。
                // 消えている部屋はほぼ黒なので描かない (壁が画面を覆う時の重さを点いた窓の分だけにする)
                float rv = 0.5;
                #ifdef MRP_LITE
                rv = lerp(0.16 + 0.38 * f.y, 0.5, far); // 天井に近いほど明るい (平均は部屋を描いた時に揃える)
                #else
                [branch] if (far < 0.999 && paneMask > 0.001 && lit > 0.5)
                {
                    float depth = (0.9 + 0.8 * Hash12(rid * 0.53 + seed * 2.9)) * (nw > 1.5 ? 1.6 : 1.0); // 奥行き (窓 1 つの幅を 1)
                    float3 d = float3(dot(V, t) * ku / (cell.x * nw), V.y * kv / cell.y, Vn * abs(ku) / (cell.x * depth));
                    float e = max(fw.x, fw.y) * 1.5 + 0.01;
                    float2 pr2 = float2(frac(g.x / nw), f.y);
                    rv = Room(pr2, d, nw, kind, h2 * 17.0 + h, e);
                    // 窓の内側のブラインドとカーテン (後ろから照らされた布)。窓の中の位置で測る
                    float2 pp = float2((f.x - r.x) / max(r.y - r.x, 0.01), (f.y - r.z) / max(r.w - r.z, 0.01));
                    float cb = Hash12(rid * 2.71 + seed * 0.37);
                    float cov = 0.0, cloth = 0.55;
                    if (kind < 0.5 && cb < 0.2)
                    {
                        float yb = 1.0 - (0.2 + 0.8 * frac(cb * 13.0));
                        cov = smoothstep(yb - e, yb + e, pp.y);
                        cloth = 0.45 + 0.2 * lerp(smoothstep(0.3, 0.7, abs(frac(pp.y * 14.0) - 0.5) * 2.0), 0.5, saturate(fw.y * 28.0 - 0.5));
                    }
                    else if (kind > 0.5 && kind < 1.5 && cb < 0.45)
                    {
                        float cwid = 0.1 + 0.25 * frac(cb * 7.0);
                        cov = cb < 0.12 ? 0.8 : 1.0 - Span(pp.x, cwid, 1.0 - cwid, e);
                        cloth = 0.5 + 0.12 * sin(pp.x * 45.0 + cb * 20.0) * (1.0 - saturate(fw.x * 10.0));
                    }
                    rv = lerp(rv, cloth, cov);
                }
                #endif
                float3 near = pane * lit * paneMask * (0.45 + 0.6 * frac(h2 * 7.31)) * rv * 1.7;
                // 消えている部屋も外の赤い街明かりで天井や壁がわずかに見える。ガラスには赤黒い空が浅い角度ほど映る
                near += (float3(0.045, 0.007, 0.01) * rv * (1.0 - lit) * (1.0 - 0.75 * cdk) + _MrpFltSky.rgb * (0.05 + 0.6 * pow(1.0 - Vn, 5.0))) * paneMask;
                // マンションのベランダ: 窓の下は手すりの板 (中の明かりを遮る)・上の床の縁は街明かりを受けて淡く光る
                float rail = 0.0;
                if (side > 0.5 && isDeck < 0.5)
                {
                    rail = Span(f.y, -1.0, 0.36, fw.y) * (1.0 - groundUse);
                    near *= 1.0 - 0.85 * rail;
                }
                // 停電の間も非常灯の窓がわずかに残る (暗い赤のまま点きっぱなし)
                float emergency = step(frac(h2 * 13.7), 0.07) * lit;
                float pw = i.power;
                near *= max(pw, emergency * 0.75);
                // 共用廊下: 腰の高さの壁の上に、夜通し点く天井の灯の列と玄関の扉
                float3 extra = 0.0;
                float extraAvg = 0.0;
                if (side < -0.5 && isDeck < 0.5 && ground < 0.5)
                {
                    float open = Span(f.y, 0.4, 0.97, fw.y);
                    float lamp = exp(-((f.x - 0.3) * (f.x - 0.3) * 14.0 + (f.y - 0.95) * (f.y - 0.95) * 30.0));
                    float door = Span(f.x, 0.1, 0.34, fw.x) * Span(f.y, 0.4, 0.92, fw.y);
                    float3 hall = pale * (0.06 + 0.22 * lamp) * (1.0 - 0.7 * door) + pale * 1.4 * Band(f.y - 0.955, 0.035, fw.y) * Band(f.x - 0.3, 0.12, fw.x);
                    extra = lerp(hall * open, pale * 0.07, far) * max(pw, 0.12 * step(Hash12(float2(seed, 9.1)), 0.5));
                }
                // 1 階の店: 開いている店は明るいガラスと看板・閉まった店はシャッター
                if (shopRow > 0.5)
                {
                    float sid = floor(g.x / 2.0);
                    float hs = Hash12(float2(sid, seed * 3.3));
                    float openShop = step(hs, 0.45);
                    float sf = frac(g.x / 2.0);
                    float glass = Span(sf, 0.03, 0.97, fw.x * 0.5) * Span(f.y, 0.05, 0.8, fw.y);
                    float hasSign = step(frac(hs * 7.7), 0.6);
                    float signI = Span(sf, 0.05, 0.95, fw.x * 0.5) * Span(f.y, 0.84, 0.96, fw.y) * hasSign;
                    float3 sc = frac(hs * 13.1) < 0.55 ? red : (frac(hs * 13.1) < 0.8 ? warm : pale);
                    float shelves = 0.75 + 0.25 * Band(frac(sf * 6.0) - 0.5, 0.12, fw.x * 3.0);
                    float shutter = 0.55 + 0.45 * Band(frac(f.y * 14.0) - 0.5, 0.35, fw.y * 14.0);
                    float3 shop = glass * (openShop * sc * 0.75 * shelves + (1.0 - openShop) * float3(0.05, 0.03, 0.035) * shutter) + signI * sc * 0.9;
                    // 遠くの平均: 開いた店のガラス (面積 0.71 × 明るさ 0.75 × 棚) + 看板 (面積 0.11)
                    extra += lerp(shop, sc * (openShop * 0.47 + hasSign * 0.1), far) * max(pw, 0.05);
                }
                else if (ground > 0.5 && (fac > 1.5 && fac < 3.5))
                {
                    // マンション・戸建ての 1 階: 入口だけ灯る
                    float ent = step(Hash12(float2(id.x, seed * 2.7)), fac < 2.5 ? 0.18 : 0.3) * Span(f.x, 0.3, 0.7, fw.x) * Span(f.y, 0.05, 0.75, fw.y);
                    extra += lerp(pale * 0.35 * ent, pale * 0.03, far) * max(pw, 0.1);
                }
                // 遠くの平均: 点く割合 × 平均の色 × 窓の面積 (窓の無い壁は 0)
                float area = (r.y - r.x) * (r.w - r.z) * pr * (1.0 - blank);
                if (fac > 5.5 && fac < 6.5 && isDeck < 0.5) area = (r.y - r.x) * (r.w - r.z) * 0.16;
                if (wcls > 1.5) area = 0.08 * 0.3 * 0.75;
                area *= 1.0 - groundUse;
                if (side > 0.5) area *= 0.7;
                float3 avg = (red * 0.68 + warm * 0.22 + pale * 0.1) * (litRatio + 0.05) * area * 0.67 * 0.85;
                if (isDeck > 0.5) avg = pane * 0.55 * 0.85;
                avg *= max(pw, 0.07 * 0.75);
                float3 win = lerp(near, avg, far) + extra;
                // 窓枠の線 (ガラスの壁だけ)。窓の無い壁と小さな窓の壁には描かない
                float2 lw = fac < 0.5 ? float2(0.07, 0.11) : float2(0.1, 0.05);
                if (fac > 7.5 && fac < 8.5) lw = float2(0.05, 0.0);
                float lineCov = 0.0;
                [branch] if (ln > 0.0 && blank < 0.5) lineCov = Lines(g, lw, fw) * step(0.5, has + step(fac, 1.5));
                float lineI = ln * bright * (1.0 - groundUse);
                float3 lineCol = float3(1.0, 0.5, 0.56);
                float flags = floor(i.col.a * 255.0 + 0.5);
                float fl = Flicker(seed, fmod(flags, 8.0));
                // 窓の無い所の壁の面: 棟ごとの明るさの違いと目地
                float tone = 0.8 + 0.6 * Hash12(float2(seed * 1.9, 2.6));
                float wallI = WallFace(g, fw, tone, blank);
                // ベランダの床の縁 (帯) は少し明るい
                if (side > 0.5) wallI *= 1.0 + 0.5 * Span(f.y, 0.8, 1.0, fw.y) * (1.0 - far * 0.6);
                // 窓のある壁は床の縁の帯が淡く光る (窓の並びの階が読める)
                float slab = Band(frac(g.y + 0.5) - 0.5, 0.05, fw.y) * (1.0 - blank) * (1.0 - step(0.5, ln)) * 0.09 * (1.0 - far * 0.5);
                // 壁の面: 赤黒い空と街明かりの照り返し (停電で暗くなる)
                float3 wallC = (float3(0.032, 0.011, 0.015) + float3(0.03, 0.003, 0.006) * (1.0 - 0.75 * cdk)) * (1.0 - 0.7 * md);
                float3 c = wallC * wallI + (win + lineCol * (lineCov * lineI + slab) * pw) * fl * _MrpCity.z;
                // 燃えている棟: 一部の窓の奥で火が揺れ、枠は煤けて暗い
                if (flags >= 64.0 && isDeck < 0.5)
                {
                    float fire = step(Hash12(id * 0.71 + seed * 5.3), 0.16) * max(has, ground);
                    float flick = 0.55 + 0.45 * sin(_Time.y * (9.0 + 7.0 * h) + h2 * 40.0) * sin(_Time.y * 4.3 + h * 17.0);
                    float3 fireC = float3(1.0, 0.42, 0.1) * flick;
                    float fm = max(paneMask, ground * Span(f.y, 0.05, 0.8, fw.y));
                    c = lerp(c, c * 0.45, 0.6) + lerp(fireC * fire * fm, fireC * 0.16 * 0.55 * saturate(area * 2.0 + 0.2), far) * (1.0 - i.ruin.x);
                }
                // 下の街明かりで足元ほど赤く照らされる
                float hgt = i.wp.y - _MrpCity.y;
                c += float3(0.05, 0.006, 0.008) * exp(-hgt / 90.0) * (1.0 - 0.75 * cdk) * (1.0 - 0.7 * md) * (0.8 + 0.4 * tone);
                return c;
            }

            // 車線の標示 (lat = 道の中心からの横の距離・a = 道に沿った位置・rw = 車道の半分の幅)。
            // 細い道 = 中央の破線と外側線。広い通り = 中央分離帯の縁・片側 6 車線の破線・外側線
            float RoadMarks(float lat, float a, float fl, float fa, float wide, float rw)
            {
                float d = abs(lat);
                float edge = Band(d - (rw - 0.7), 0.25, fl);
                if (wide < 0.5) return max(edge, Band(lat, 0.3, fl) * Dashes(a, 6.0, 12.0, fa));
                float t = (d - 5.0) / 5.6;
                float k = clamp(floor(t + 0.5), 1.0, 5.0);
                float lane = Band((t - k) * 5.6, 0.3, fl) * Dashes(a, 8.0, 20.0, fa);
                return max(max(edge, lane), Band(d - 5.6, 0.25, fl));
            }

            // 0 から x 秒までに ramp (0→1 を 3 秒) が積もる量。車が止まっていた秒の計算に使う (FlightCity.cs の CarLost と同じ式)
            float Ramp2(float x) { return x <= 0.0 ? 0.0 : (x < 3.0 ? x * x / 6.0 : x - 1.5); }

            // 小さな灯 (半径 r)。画素より小さくなったら画素の大きさへ広げて同じだけの光にする (遠くでちらつかない)
            float Dot(float2 p, float r, float f)
            {
                float g = max(r, f * 0.8);
                return exp(-dot(p, p) / (g * g)) * (r * r) / (g * g);
            }

            // 車線ごとの止まりの表 (FlightCars.cs が書く・8 × 1536 を点で引く)。1 車線に 1 行:
            // 0 = 止まりのある区間の番号 2 つ (道に沿った位置 / 192 の切り捨て・無ければ大きな負)、1〜2 と 3〜4 = 区間ごとの
            // (止まる所 pb・長さ・始まった車の時計 Tb・1 = 燃えた車が道をふさぐ / 0 = ビルの前で止まるだけ)
            // (撃たれた車の印 24 個 = ふさいだ車の 18 升後ろから 5 升先まで・最後に撃たれた時計・ふさいだ車が撃たれた時計・0)
            sampler2D _MrpCarTex;
            float _MrpCarOn;
            float4 _MrpCarAlm[4]; // 防犯アラームが鳴っている所 (街の xz・半径・鳴り始めた時計)
            float4 _MrpCarJam[8]; // 車の立体が描く渋滞 (車線の行・区間の枠)。ここに無い渋滞の車は近くでも絵で描く
            float _MrpCar3D;      // 車の立体が出ている (0 = 高く飛んでいる間・作れなかった時は近くも絵で描く)

            float JamIn3D(float row, float slot)
            {
                float hit = 0;
                [unroll] for (int i = 0; i < 8; i++) hit = max(hit, step(abs(_MrpCarJam[i].x - row) + abs(_MrpCarJam[i].y - slot), 0.1));
                return hit;
            }

            float4 CarTexel(float lane, float k)
            {
                return tex2Dlod(_MrpCarTex, float4((k + 0.5) / 8.0, (lane + 0.5) / 1536.0, 0, 0));
            }

            // 印 m の i 番目 (0..23) が立っているか
            float Bit(float m, float i) { return fmod(floor(m / exp2(i)), 2.0); }

            // 1 台を描く。y = 車の後ろから前へ (0..4.6 が車体)・x = 車線の中心からの横・tone = 色の種・brake = ブレーキ灯 (0..1)・
            // haz = 非常点滅灯 (0..1)・burn = 燃えた殻 (0 = 普通の車・1 = 燃えている・小さいほど冷めた)・
            // w = 絵で描く割合 (カメラの近くは車の立体 (FlightCar) が描くので 0。路面には車の下の影と前照灯が照らす光だけを残す)
            float3 CarLook(float y, float x, float tone, float brake, float haz, float burn, float w, float fl, float fa, inout float alb)
            {
                float body = Band(y - 2.3, 4.6, fa) * Band(x, 1.85, fl);
                // 車の下の影 (車体より少し広くぼかす)
                float shade = saturate(1.0 - abs(y - 2.3) / 2.75) * saturate(1.0 - abs(x) / 1.15);
                alb *= 1.0 - (1.0 - w) * 0.8 * saturate(shade * 2.5);
                body *= w;
                if (burn > 0.0)
                {
                    // 焼けた殻: 煤けた黒と、まだ燃えている所の揺らぐ火
                    alb = lerp(alb, 0.012, body);
                    float2 g = floor(float2(y * 1.6, x * 2.2));
                    float f = Hash12(g + tone * 31.0);
                    float flick = 0.55 + 0.45 * sin(_MrpFltLights[1].w * (7.0 + 6.0 * f) + f * 6.3);
                    float heat = step(1.0 - (0.25 + 0.6 * burn), f) * flick * (0.08 + 1.8 * burn * burn);
                    return float3(1.0, 0.32, 0.06) * heat * body;
                }
                alb = lerp(alb, tone < 0.35 ? 0.03 : (tone < 0.7 ? 0.32 : (tone < 0.9 ? 0.18 : 0.09)), body);
                float ax = abs(x) - 0.65;
                float3 e = float3(1.0, 0.92, 0.8) * 3.0 * Dot(float2(ax, y - 4.5), 0.28, max(fl, fa));
                e += float3(1.0, 0.05, 0.03) * 1.6 * (1.0 + 2.2 * brake) * Dot(float2(ax, y - 0.1), 0.24 + 0.06 * brake, max(fl, fa));
                float ox = abs(x) - 0.85;
                e += float3(1.0, 0.45, 0.05) * 2.2 * haz * (Dot(float2(ox, y - 4.4), 0.2, max(fl, fa)) + Dot(float2(ox, y - 0.2), 0.2, max(fl, fa)));
                e *= w;
                // 前照灯が前の路面を照らす (前へ 18・先ほど広がる)
                float ahead = y - 4.6;
                float bw = 1.1 + ahead * 0.12;
                e += float3(1.0, 0.9, 0.75) * 0.07 * step(0.0, ahead) * saturate(1.0 - ahead / 18.0) * exp(-x * x / (bw * bw));
                return e;
            }

            // 車線を走る車 (左側通行)。lat = 道の中心からの横の距離・a = 道に沿った位置・id = 道の番号。
            // 車体は地面の色を差し替え (alb)、前照灯・尾灯・前照灯が路面を照らす光は自ら光る分として返す。
            // 時計は _MrpFltLights[1].w (場面の秒)。停電: 前線が届くと 3 秒で止まって非常点滅灯を点け、明かりが戻る頃に走り出す。
            // 止まっていた分は警報の後に _MrpCity.w が引き継ぐので、走りが飛ばない。
            // 燃えた車やビルの崩れで道がふさがると、その区間では後ろの車が前から順に詰めて止まり (車間 1.5〜3)、
            // 区間が埋まった後に来た車は手前の交差点で曲がって来なくなる。式は FlightCars.cs と同じ
            float3 Cars(float lat, float a, float fl, float fa, float wide, float id, float2 wxz, inout float alb)
            {
                float d = abs(lat);
                float dir = lat > 0.0 ? -1.0 : 1.0;
                float k = wide > 0.5 ? clamp(floor((d - 5.0) / 5.6), 0.0, 5.0) : 0.0;
                float x = d - (wide > 0.5 ? 5.0 + 5.6 * (k + 0.5) : 4.75);
                if (abs(x) > 2.4) return 0;
                // 車線の種は整数 (どの端末でも同じ値)。速さは時刻で何百倍にもなるので、端数の計算の誤差が増えない式で出す
                float lane = id * 13.0 + k + (dir > 0.0 ? 0.0 : 7.0) + wide * 8000.0;
                float v = (wide > 0.5 ? 14.0 : 9.0) + 6.0 * frac(lane * 0.618034);
                float clk = _MrpFltLights[1].w;
                float s = _MrpCityAlarm.x;
                float cut = min(length(wxz - _MrpCityAlarm.zw) / 900.0, 2.0);
                float B = _MrpCityAlarm.y - 1.0;
                float stopped = saturate((s - cut) / 3.0) * (1.0 - saturate((s - cut - B) / 3.0));
                float T = clk - _MrpCity.w - (Ramp2(s - cut) - Ramp2(s - cut - B));
                const float Lc = 24.0;
                const float L = 4.6;
                float p = a * dir;
                float tone = 0, y = -100, brake = 0, burn = 0;
                float lo = -1e9; // 描いてよい車の識別 (時刻 0 の道に沿った位置) の下限
                bool free = true;
                float jamPaint = 0; // 立体の渋滞の枠に載っていない渋滞の車 (近くでも絵で描く)
                if (_MrpCarOn > 0.5)
                {
                    float axis = id > 300.0 ? 1.0 : 0.0;
                    float li = id - axis * 517.0;
                    float row = ((axis * 64.0 + li + 32.0) * 2.0 + (dir > 0.0 ? 0.0 : 1.0)) * 6.0 + k;
                    float4 hd = CarTexel(row, 0);
                    float seg = floor(p / 192.0);
                    float slot = hd.x == seg ? 0.0 : (hd.y == seg ? 1.0 : -1.0);
                    if (slot >= 0.0)
                    {
                        float4 A = CarTexel(row, 1.0 + slot * 2.0);
                        float4 Bk = CarTexel(row, 2.0 + slot * 2.0);
                        float pb = A.x, len = A.y, Tb = A.z, crush = A.w;
                        float u0 = pb - v * Tb;
                        float c0 = floor(u0 / Lc) - 18.0;
                        jamPaint = 1.0 - JamIn3D(row, slot);
                        if (p < pb)
                        {
                            free = false;
                            // 区間の中で止まる車: 前から順に、詰めて止まる所 st へ向けてブレーキを踏む
                            float dT = max(T - Tb, 0.0);
                            float K = max(v * v / 20.0, 1.0);
                            float gap0 = crush > 0.5 ? 2.5 : 4.0;
                            float cf = floor((u0 - L) / Lc);
                            // 並ぶのは手前の交差点の横断歩道より先まで (交差点はふさがない)
                            float edge = seg * 192.0 + (fmod(abs(seg), 4.0) < 0.5 ? 48.0 : 15.0) + 1.0;
                            float st = 0, idx = 0;
                            // 後ろから来た車も、区間が埋まるまで (印 18 升 = 平均 7 台ほど) は交差点を抜けて並ぶ
                            [loop] for (int j = 0; j < 18; j++)
                            {
                                float c = cf - j;
                                if (Hash12(float2(c, lane)) > 0.42) continue;
                                float r = c * Lc + 1.0 + Hash12(float2(c + 1291.0, lane)) * 16.0;
                                if (r > u0 - L) continue;
                                float xtb = pb + r - u0;
                                st = idx < 0.5 ? pb - L - min(gap0, max(pb - xtb - L, 0.0)) : st - L - (1.5 + 1.5 * Hash12(float2(c + 3637.0, lane)));
                                if (st < edge) break;
                                idx += 1.0;
                                float kk = max(min(min(K, st - xtb), st - seg * 192.0 + 0.5), 0.05); // 交差点の手前ではまだ踏まない (絵が途切れない)
                                float f = xtb + v * dT;
                                float z = f - st;
                                float xc = f - (z <= -kk ? 0.0 : (z < kk ? (z + kk) * (z + kk) / (4.0 * kk) : z));
                                float yy = p - xc;
                                if (yy >= -1.0 && yy <= L + 1.0)
                                {
                                    y = yy;
                                    tone = Hash12(float2(c + 2477.0, lane));
                                    brake = saturate((z + kk) / (2.0 * kk));
                                    float bi = c - c0;
                                    if (bi >= 0.0 && bi < 24.0 && Bit(Bk.x, bi) > 0.5) burn = saturate(1.0 - (clk - Bk.y) / 40.0) + 0.02;
                                    break;
                                }
                                if (xc + L < p - 2.0) break;
                            }
                        }
                        else
                        {
                            // ふさいだ所より先: 抜けていった車だけ (燃えた車がふさいだ時はその車と重なっていた車は描かない)
                            lo = crush > 0.5 ? u0 + len : u0 - L;
                            if (crush > 0.5 && p < pb + L + 1.0)
                            {
                                free = false;
                                y = p - pb;
                                tone = Hash12(float2(floor(u0 / Lc) + 2477.0, lane));
                                burn = saturate(1.0 - (clk - Bk.z) / 40.0) + 0.02;
                            }
                        }
                    }
                }
                if (free)
                {
                    float u = p - v * T;
                    float cell = floor(u / Lc);
                    if (Hash12(float2(cell, lane)) > 0.42) return 0;
                    float off = 1.0 + Hash12(float2(cell + 1291.0, lane)) * 16.0;
                    if (cell * Lc + off <= lo) return 0;
                    y = u - cell * Lc - off;
                    tone = Hash12(float2(cell + 2477.0, lane));
                }
                if (y < -1.0 || y > L + 1.0) return 0;
                // 防犯アラーム: 近くで爆発があると、止まっている車も走っている車も 7 割が非常点滅灯を速く点滅させる
                float2 lq = wxz - _MrpCityOrg.xy;
                float alarm = 0;
                [unroll] for (int m = 0; m < 4; m++)
                {
                    float2 dd = lq - _MrpCarAlm[m].xy;
                    float age = clk - _MrpCarAlm[m].w;
                    alarm = max(alarm, step(dot(dd, dd), _MrpCarAlm[m].z * _MrpCarAlm[m].z) * step(0.0, age) * step(age, 38.0) * step(Hash12(float2(tone * 57.0, m)), 0.7));
                }
                // 船が真上を低く抜けると、運転手がブレーキを踏む
                float2 sd = lq - float2(_MrpFltLights[3].w, _MrpFltLights[5].w);
                brake = max(brake, saturate(1.0 - length(sd) / 60.0) * saturate(1.0 - _MrpFltLights[7].w / 90.0));
                float blink = step(frac(clk * 1.5 + tone * 7.0), 0.5) * saturate(stopped * 3.0 - 2.0);
                blink = max(blink, step(frac(clk * 2.4 + tone * 3.0), 0.5) * alarm);
                // カメラの近くの車は立体 (FlightCar) が描く。遠くへ向けて同じ距離で絵へ渡す (FlightCarCommon の CAR_FAR_R・CAR_FLAT)
                float w = saturate((distance(_WorldSpaceCameraPos, float3(wxz.x, _MrpCity.y + 0.7, wxz.y)) - 130.0) / 30.0);
                if (!free) w = max(w, jamPaint);
                w = max(w, 1.0 - _MrpCar3D);
                float3 e = CarLook(y, x, tone, burn > 0.0 ? 0.0 : brake, burn > 0.0 ? 0.0 : blink, burn, w, fl, fa, alb);
                return e * _MrpCity.z;
            }

            // 雨に濡れた車道と歩道。地の色が沈み、水の膜が空の残り明かりと街灯を映す (低い所から見るほど強く映る)。
            // 窪みの水たまりは鏡に近く、雨粒が叩いた所から輪が広がる。街灯の映りは見る人の方へ縦に伸びる
            float4 _MrpFltWx;          // z = 雨 (0..1)
            static float gWetSurf = 0.0, gWetLamp = 0.0, gWetPool = 0.0; // 濡れる面か・その場所の街灯の強さ (停電で消える分も入る)・光の溜まり

            float VNoise(float2 p)
            {
                float2 i = floor(p), f = p - i;
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash12(i), Hash12(i + float2(1.0, 0.0)), f.x), lerp(Hash12(i + float2(0.0, 1.0)), Hash12(i + float2(1.0, 1.0)), f.x), f.y);
            }

            // 濡れた路面に映る街灯 1 つ (GroundReal と同じ升と位置の灯・高さ 9)。映りの真ん中は、カメラと灯を結ぶ線の上の
            // 「カメラの高さと灯の高さで分けた点」。水面の細かい波で、その線に沿って長く伸び、横には細い
            float LampStreak(float2 q, float2 camQ, float h, float2 probe)
            {
                float2 cell = floor(probe / 32.0);
                float2 lp = (cell + 0.5 + (float2(Hash12(cell + 1.7), Hash12(cell + 9.3)) - 0.5) * 0.6) * 32.0;
                float2 toL = lp - camQ;
                float dl = max(length(toL), 1e-3);
                float2 dir = toL / dl;
                float k = h / (h + 9.0);
                float2 r = q - (camQ + toL * k);
                float along = dot(r, dir), lat = dot(r, float2(-dir.y, dir.x));
                float sl = 0.45 + 0.012 * dl, sa = 2.0 + 0.3 * dl * k;
                return step(Hash12(cell * 1.37 + 2.1), 0.6) * exp(-lat * lat / (sl * sl) - along * along / (sa * sa));
            }

            float3 WetGround(float3 c, float3 wp, float2 q, float fm, bool real)
            {
                float wet = _MrpFltWx.z * gWetSurf;
                float3 tv = _WorldSpaceCameraPos - wp;
                float hd = length(tv.xz), h = max(tv.y, 0.5);
                float3 V = tv / max(length(tv), 1e-3);
                float2 away = -tv.xz / max(hd, 1e-3);
                float fres = 0.04 + 0.96 * pow(1.0 - saturate(V.y), 5.0);
                float pud = smoothstep(0.5, 0.68, VNoise(wp.xz / 6.5) * 0.65 + VNoise(wp.xz / 1.9 + 11.0) * 0.35);
                pud = lerp(pud, 0.35, saturate(fm / 3.0 - 0.2));
                float film = wet * lerp(0.4, 1.0, pud);
                // 高さ 9 の灯は、見ている地面の点より奥にある灯が映る (カメラが低いほど遠くの灯)。水面の細かい波で奥行きの向きに伸びる
                float streak = gWetPool * 0.2;
                if (real)
                {
                    // 見ている点に映る灯は、その点より奥にある (カメラが低いほど遠くの灯)。その辺りの升の灯を 3 つ調べる
                    float d0 = min(9.0 * hd / h, 160.0);
                    float2 camQ = q + tv.xz;
                    streak = max(LampStreak(q, camQ, h, q + away * d0), max(LampStreak(q, camQ, h, q + away * d0 * 0.65), LampStreak(q, camQ, h, q + away * d0 * 1.45)));
                }
                // 雨粒が水面を叩く: 近くは輪が広がり (落ちた瞬間に小さく跳ねる)、離れると細かいまたたきになる
                float near = saturate(1.0 - fm / 0.1);
                float ring = 0.0;
                if (near > 0.0)
                {
                    float2 g = wp.xz / 0.55;
                    float2 id = floor(g);
                    float2 f = g - id - 0.5;
                    float hh = Hash12(id);
                    float ph = frac(_Time.y * (1.1 + 0.6 * hh) + hh * 7.0);
                    float r = length(f - (float2(Hash12(id + 3.1), Hash12(id + 8.7)) - 0.5) * 0.5);
                    ring = (1.0 - smoothstep(0.0, 0.05, abs(r - ph * 0.42))) * (1.0 - ph) * (1.0 - ph);
                    ring += (1.0 - smoothstep(0.0, 0.05, r)) * saturate(1.0 - ph * 9.0) * 2.0;
                    ring *= near * _MrpFltWx.z;
                }
                float shimmer = 0.8 + 0.4 * Hash12(floor(wp.xz / max(0.35, fm * 2.0)) + floor(_Time.y * 14.0));
                shimmer = lerp(shimmer, 1.0, saturate(fm / 1.5));
                float3 sky = _MrpFltSky.rgb * 2.2;
                float3 lampR = float3(1.0, 0.24, 0.12) * (3.2 * gWetLamp * streak * shimmer);
                c *= 1.0 - 0.45 * wet;
                return c + (sky * (1.0 + 2.5 * ring) + lampR * (1.0 + ring)) * (fres * film);
            }

            // 地面 = 車道 (アスファルト・車線・横断歩道・停止線)・歩道 (敷石と縁石)・敷地 (舗装)。
            // 色は反射の割合で決め、空の照り返しと街灯の溜まりに照らされた分だけ見える (標示は自ら光らないので停電で消える)。
            // alb = 砲口の閃光や爆発に照らされる時の反射の割合
            float3 Ground(float3 wp, float dist, out float alb)
            {
                // 区画の間隔と道の半分の幅 (flight_city.cpp の Pitch・RoadW と同じ値)
                const float P = 192.0;
                float2 q = wp.xz - _MrpCityOrg.xy;
                float2 li = floor(q / P + 0.5);
                float2 s = q - li * P;              // 道の中心からの距離 (x = z に沿う道・y = x に沿う道)
                float2 d = abs(s);
                float2 wide = step(fmod(abs(li), 4.0), 0.5);
                float2 hw = lerp(15.0, 48.0, wide); // 歩道の外まで
                float2 rw = lerp(9.5, 39.0, wide);  // 車道
                float2 fw = max(fwidth(q), 1e-3);
                float fm = max(fw.x, fw.y);
                float2 band = 1.0 - smoothstep(hw - fw, hw + fw, d);
                float2 road = 1.0 - smoothstep(rw - fw, rw + fw, d);
                float onBand = max(band.x, band.y);
                float onRoad = max(road.x, road.y);
                float walk = onBand * (1.0 - onRoad);
                // 地面は画面の多くを占めるので、道の外 (敷地) では標示を計算しない
                float med = 0.0;
                float3 emis = 0;
                if (onBand <= 0.0) alb = 0.12 * (1.0 - 0.3 * Lines(q / 4.0, 0.03, fw / 4.0));
                else
                {
                    // 車線は交差点の外 (相手の道の歩道より外) だけ
                    float outA = smoothstep(hw.y + 0.5, hw.y + 1.5, d.y);
                    float outB = smoothstep(hw.x + 0.5, hw.x + 1.5, d.x);
                    float marks = max(road.x * outA * RoadMarks(s.x, q.y, fw.x, fw.y, wide.x, rw.x),
                                      road.y * outB * RoadMarks(s.y, q.x, fw.y, fw.x, wide.y, rw.y));
                    // 横断歩道: 相手の道の歩道の続き。縞は道に沿う向き (幅 0.9・間隔 1.8)
                    float cwA = Band(d.y - (rw.y + hw.y) * 0.5, hw.y - rw.y - 1.6, fw.y) * Band(s.x, 2.0 * rw.x - 2.0, fw.x) * Dashes(s.x, 0.9, 1.8, fw.x);
                    float cwB = Band(d.x - (rw.x + hw.x) * 0.5, hw.x - rw.x - 1.6, fw.x) * Band(s.y, 2.0 * rw.y - 2.0, fw.y) * Dashes(s.y, 0.9, 1.8, fw.y);
                    // 停止線: 横断歩道の手前・交差点へ向かう側の車線だけ (左側通行)
                    float stA = Band(d.y - (hw.y + 2.0), 0.6, fw.y) * road.x * step(lerp(0.3, 5.6, wide.x), d.x) * step(0.0, s.x * s.y);
                    float stB = Band(d.x - (hw.x + 2.0), 0.6, fw.x) * road.y * step(lerp(0.3, 5.6, wide.y), d.y) * step(s.x * s.y, 0.0);
                    marks = max(max(marks, max(cwA, cwB)), max(stA, stB));
                    // 広い通りの中央分離帯 (高架の橋脚が立つ)
                    med = max(wide.x * (1.0 - smoothstep(5.0 - fw.x, 5.0 + fw.x, d.x)) * outA,
                              wide.y * (1.0 - smoothstep(5.0 - fw.y, 5.0 + fw.y, d.y)) * outB);
                    // 縁石: 車道と歩道の境 (相手の車道の中では切れる)
                    float curb = max(Band(d.x - rw.x, 0.4, fw.x) * step(rw.y, d.y), Band(d.y - rw.y, 0.4, fw.y) * step(rw.x, d.x));
                    // 素材: アスファルトは 3 の升ごとのむらと補修の跡・歩道は 1.5 の敷石
                    float grain = lerp(Hash12(floor(q / 3.0)), 0.5, saturate(fm / 3.0 * 2.0 - 0.5));
                    float patch = step(Hash12(floor(q / 11.0) + 7.3), 0.12);
                    float asph = 0.065 * (0.85 + 0.3 * grain) * (1.0 - 0.25 * patch);
                    float walkA = 0.17 * (1.0 - 0.35 * Lines(q / 1.5, 0.06, fw / 1.5));
                    alb = lerp(lerp(0.12, walkA, walk), asph, onRoad);
                    alb = lerp(alb, 0.1, med);
                    alb = lerp(alb, 0.3, curb * (1.0 - med));
                    alb = lerp(alb, 0.55, marks * onRoad * (1.0 - med));
                    if (road.x > 0.0) emis += Cars(s.x, q.y, fw.x, fw.y, wide.x, li.x, wp.xz, alb);
                    if (road.y > 0.0) emis += Cars(s.y, q.x, fw.y, fw.x, wide.y, li.y + 517.0, wp.xz, alb);
                }
                // 街灯: 縁石の 1.2 外に 32 ごと (交差点の中には立たない)
                float2 lc = floor(q.yx / 32.0 + 0.5) * 32.0;          // 一番近い灯の道に沿った位置 (x = z に沿う道の灯の z)
                float2 lo = q.yx - lc;
                float2 e = d - (rw + 1.2);
                float2 ok = step(hw.yx, abs(lc - li.yx * P));
                float pool = max(exp(-(e.x * e.x + lo.x * lo.x) / 110.0) * ok.x, exp(-(e.y * e.y + lo.y * lo.y) / 110.0) * ok.y);
                // 広い通りは中央分離帯にも背の高い灯 (光の輪が広い)
                pool = max(pool, max(wide.x * ok.x * exp(-(d.x * d.x + lo.x * lo.x) / 300.0), wide.y * ok.y * exp(-(d.y * d.y + lo.y * lo.y) / 300.0)));
                // 遠くでは溜まりの点が見分けられないので、道の上の平均の明るさに寄せる
                float far = saturate(fm / 8.0 - 0.3);
                pool = lerp(pool, onBand * 0.15, far);
                // 停電: 街灯は消える。ごく一部だけ電気が残り、切れかけて不規則にまたたく
                float2 lamp = floor(q / 32.0 + 0.5);
                float pw = Power(wp.xz, Hash12(lamp) * 97.0);
                // 化物は残った電気まで吸うので、切れかけの灯も前線の内側では残らない
                float md = MonsterShade(wp.xz);
                float alive = step(Hash12(lamp * 1.91 + 3.7), 0.04) * step(Hash12(lamp + floor(_Time.y * 9.0)), 0.7) * (1.0 - md);
                float3 lampL = float3(1.0, 0.16, 0.07) * 2.2 * pool * _MrpCity.z * Flicker(li.x * 7.0 + li.y * 3.0, 0) * max(pw, lerp(alive * 0.8, 0.02, far));
                // 空の照り返し (停電で暗くなる)
                float3 amb = float3(0.24, 0.11, 0.12) * min(1.0 - 0.6 * _MrpCity.x, 1.0 - 0.9 * md) * _MrpCity.z;
                gWetSurf = max(onRoad, walk);
                gWetPool = pool;
                gWetLamp = _MrpCity.z * max(pw, lerp(alive * 0.8, 0.02, far));
                // 濡れた車道は灯の光を鈍く照り返す
                return alb * (amb + lampL) + lampL * onRoad * (1.0 - med) * 0.05 + emis;
            }

            // 焼いた街の地面 (区分ごとの面)。cls = 焼く道具の区分の番号・q = 街の中心からの位置 (ゲームの単位)。
            // 色は反射の割合で決め、空の照り返しと街灯の溜まりに照らされた分だけ見える (Ground と同じ光)
            float3 GroundReal(float3 wp, float cls, float2 q, float seed, float dist, out float alb)
            {
                float2 fw = max(fwidth(q), 1e-3);
                float fm = max(fw.x, fw.y);
                float grain = lerp(Hash12(floor(q / 3.0)), 0.5, saturate(fm / 3.0 * 2.0 - 0.5));
                float isRoad = 0.0, isWalk = 0.0, water = 0.0;
                if (cls > 8.5)                      // 車道・交差点の中 (細かい車線の面がある所)
                {
                    float patch = step(Hash12(floor(q / 11.0) + 7.3), 0.12);
                    alb = (cls > 9.5 ? 0.075 : 0.065) * (0.85 + 0.3 * grain) * (1.0 - 0.25 * patch);
                    isRoad = 1.0;
                }
                else if (cls > 7.5)                 // 中央分離帯・島: 植え込み
                {
                    float shrub = Hash12(floor(q / 2.2)) * 0.5 + Hash12(floor(q / 0.9) + 3.1) * 0.5;
                    alb = 0.05 + 0.05 * lerp(shrub, 0.5, saturate(fm / 2.0 - 0.3));
                }
                else if (cls > 6.5)                 // 歩道: 敷石の目地
                {
                    alb = 0.17 * (0.9 + 0.2 * grain) * (1.0 - 0.35 * Lines(q / 1.8, 0.06, fw / 1.8));
                    isWalk = 1.0;
                }
                else if (cls > 5.5)                 // 車線の面の無い所の道路全体
                {
                    alb = 0.07 * (0.85 + 0.3 * grain);
                    isRoad = 1.0;
                }
                else if (cls > 4.5)                 // 水面
                {
                    alb = 0.02;
                    water = 1.0;
                }
                else if (cls > 2.5)                 // 平面駐車場: アスファルトに区画の白線 (7.5 ごと・奥行 15 で区切り)
                {
                    float stall = Band(abs(frac(q.x / 7.5 + 0.5) - 0.5) * 7.5, 0.35, fw.x) * step(frac(q.y / 15.0), 0.85);
                    alb = 0.07 * (0.85 + 0.3 * grain);
                    alb = lerp(alb, 0.4, stall * (1.0 - saturate(fm / 2.0)));
                    isRoad = 0.5;
                }
                else if (cls > 1.5)                 // 公園・緑地: 芝と木立の濃淡
                {
                    float canopy = Hash12(floor(q / 9.0)) * 0.6 + Hash12(floor(q / 3.3) + 5.7) * 0.4;
                    alb = lerp(0.045, 0.085, lerp(canopy, 0.5, saturate(fm / 6.0 - 0.3)));
                }
                else if (cls > 0.5)                 // 空き地: 砂利
                    alb = 0.13 * (0.75 + 0.5 * lerp(Hash12(floor(q / 0.8)), 0.5, saturate(fm - 0.5)));
                else                                // 敷地の地面 (建物の間)
                    alb = 0.1 * (0.85 + 0.3 * grain);
                // 街灯: 道と歩道の上だけ、32 ごとの升に 1 つ (升の中で少しずれる)。灯の無い所もある
                float2 cell = floor(q / 32.0);
                float2 lp = (cell + 0.5 + (float2(Hash12(cell + 1.7), Hash12(cell + 9.3)) - 0.5) * 0.6) * 32.0;
                float2 dl = q - lp;
                float has = step(Hash12(cell * 1.37 + 2.1), 0.6);
                float pool = exp(-dot(dl, dl) / 160.0) * has;
                float far = saturate(fm / 8.0 - 0.3);
                pool = lerp(pool, 0.12, far) * max(isRoad, isWalk);
                float pw = Power(wp.xz, Hash12(cell) * 97.0);
                float md = MonsterShade(wp.xz);
                float alive = step(Hash12(cell * 1.91 + 3.7), 0.04) * step(Hash12(cell + floor(_Time.y * 9.0)), 0.7) * (1.0 - md);
                float3 lampL = float3(1.0, 0.16, 0.07) * 2.2 * pool * _MrpCity.z * max(pw, lerp(alive * 0.8, 0.02, far));
                float3 amb = float3(0.24, 0.11, 0.12) * min(1.0 - 0.6 * _MrpCity.x, 1.0 - 0.9 * md) * _MrpCity.z;
                float3 c = alb * (amb + lampL) + lampL * isRoad * 0.05;
                gWetSurf = max(isRoad, isWalk);
                gWetPool = pool;
                gWetLamp = _MrpCity.z * max(pw, lerp(alive * 0.8, 0.02, far));
                if (water > 0.5)
                {
                    // 川面: さざ波に揺れる空の照り返しと、岸の明かりの縦に伸びた映り (遠いほど鏡に近い)
                    float3 V = normalize(_WorldSpaceCameraPos - wp);
                    float2 rp = q * 0.05 + _Time.y * float2(0.03, 0.017);
                    float rip = sin(rp.x * 7.1 + sin(rp.y * 5.3)) * sin(rp.y * 6.7 + 1.3) + 0.5 * sin(q.x * 0.9 + _Time.y * 1.7) * sin(q.y * 0.7 - _Time.y * 1.1);
                    float fres = pow(1.0 - saturate(V.y), 4.0);
                    float glint = step(0.92, Hash12(floor(float2(q.x / 6.0, q.y / 1.2 + _Time.y * 0.6)))) * (0.6 + 0.4 * rip);
                    c = _MrpFltSky.rgb * (0.4 + 1.8 * fres) * (0.85 + 0.15 * rip) + float3(1.0, 0.25, 0.12) * glint * 0.09 * _MrpCity.z * (1.0 - far);
                    alb = 0.04;
                }
                return c;
            }

            // 高架の上の標示 (中央の黄色い 2 本・片側 3 車線の破線・外側線)。広い通りの真上にあるので、同じ格子から横の距離を出す
            float DeckMarks(float3 wp, out float yellow)
            {
                const float P = 192.0;
                float2 q = wp.xz - _MrpCityOrg.xy;
                float2 li = floor(q / P + 0.5);
                float2 s = q - li * P;
                float2 fw = max(fwidth(q), 1e-3);
                bool alongX = fmod(abs(li.y), 4.0) < 0.5 && abs(s.y) < 23.0;
                float lat = alongX ? s.y : s.x, a = alongX ? q.x : q.y;
                float fl = alongX ? fw.y : fw.x, fa = alongX ? fw.x : fw.y;
                float d = abs(lat);
                yellow = Band(d - 0.45, 0.3, fl);
                float t = d / 6.8;
                float k = clamp(floor(t + 0.5), 1.0, 2.0);
                float lane = Band((t - k) * 6.8, 0.3, fl) * Dashes(a, 8.0, 20.0, fa);
                return max(max(lane, Band(d - 20.6, 0.25, fl)), yellow);
            }

            // 地面を這う霧: 地面に近く・遠いほど濃い。ゆっくり流れて濃淡が動く (FlightLamp と同じ式)
            float GroundMist(float3 wp, float dist)
            {
                float h = max(wp.y - _MrpCity.y, 0.0);
                float2 m = wp.xz * 0.004 + _Time.y * float2(0.011, 0.006);
                float drift = 0.7 + 0.3 * sin(m.x * 6.3 + sin(m.y * 4.1)) * sin(m.y * 5.3 + 1.7);
                return (1.0 - exp(-dist / 900.0)) * exp(-h / 70.0) * 0.75 * drift;
            }

            // 街の小物 (街灯・木・自販機・ベンチ・車)。色 rgb = 地の色・a = 自ら光る強さ (自販機の窓)・uv = 電波塔からの位置。
            // 地面と同じ空の照り返しと、地面の街灯の溜まり (GroundReal と同じ 32 ごとの升) に照らされる。上を向く面ほど灯を受ける
            float3 PropColor(float3 wp, float3 n, float4 col, float2 q, float power)
            {
                float2 cell = floor(q / 32.0);
                float2 lp = (cell + 0.5 + (float2(Hash12(cell + 1.7), Hash12(cell + 9.3)) - 0.5) * 0.6) * 32.0;
                float2 dl = q - lp;
                float pool = exp(-dot(dl, dl) / 160.0) * step(Hash12(cell * 1.37 + 2.1), 0.6);
                float pw = Power(wp.xz, Hash12(cell) * 97.0);
                float3 lampL = float3(1.0, 0.16, 0.07) * 1.2 * pool * _MrpCity.z * pw * (0.3 + 0.7 * saturate(n.y));
                // 地面より明るめに受ける (店先や窓の明かりが回り込む分・暗い路面の上で形が読めるように)
                float3 amb = float3(0.24, 0.11, 0.12) * 1.8 * min(1.0 - 0.6 * _MrpCity.x, 1.0 - 0.9 * MonsterShade(wp.xz)) * _MrpCity.z * (0.6 + 0.4 * saturate(n.y * 0.5 + 0.5));
                float3 c = col.rgb * (amb + lampL);
                c += col.rgb * col.a * 2.6 * power;
                return c;
            }

            // 割れて開いた部屋の内装の色 (塗った壁・羽目板・壁紙)。部屋ごとに 1 つ
            float3 InteriorPaint(float h)
            {
                return h < 0.3 ? float3(0.78, 0.75, 0.69) : h < 0.48 ? float3(0.74, 0.64, 0.52) : h < 0.6 ? float3(0.56, 0.63, 0.53)
                     : h < 0.72 ? float3(0.53, 0.58, 0.66) : h < 0.82 ? float3(0.75, 0.58, 0.57) : float3(0.47, 0.32, 0.21);
            }

            // なめらかな値ノイズ (升の角の値を滑らかにつなぐ・升目の四角が見えない)
            float RubbleNoise(float2 p)
            {
                float2 g = floor(p), f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash12(g), Hash12(g + float2(1.0, 0.0)), u.x), lerp(Hash12(g + float2(0.0, 1.0)), Hash12(g + 1.0), u.x), u.y);
            }

            // 不揃いな多角形の網: 一番近い点と 2 番目に近い点までの距離・一番近い点の升
            void Voro(float2 p, out float f1, out float f2, out float2 id)
            {
                float2 g = floor(p), f = frac(p);
                f1 = 8.0; f2 = 8.0; id = g;
                for (int y = -1; y <= 1; y++)
                    for (int x = -1; x <= 1; x++)
                    {
                        float2 o = float2(x, y);
                        float2 r = o + float2(Hash12(g + o), Hash12(g + o + 17.3)) * 0.85 + 0.075 - f;
                        float d = dot(r, r);
                        if (d < f1) { f2 = f1; f1 = d; id = g + o; }
                        else if (d < f2) f2 = d;
                    }
                f1 = sqrt(f1); f2 = sqrt(f2);
            }

            // 砕けたコンクリートの面 (瓦礫・塊の割れ口)。c = 照らした後の色。
            // 粉をかぶった灰色が夜の街の赤い照り返しを受けた明るさに、3 つの大きさのなめらかなむら (割れた面の起伏 3 m・
            // 汚れ 0.8 m・骨材の粒 0.25 m)。1.4 m ほどの不揃いな多角形の縁のところどころに細いひびが走り、
            // 多角形のいくつかは建物の中身のかけら (塗った漆喰・タイル・木・布・紙) になる。遠くは細かい物から平均へ寄せる
            float3 RubbleConcrete(float3 c, float3 wp, float3 n, float dist)
            {
                float3 an = abs(n);
                float2 p = an.y > 0.6 ? wp.xz : (an.x > an.z ? wp.zy : wp.xy);
                float far = saturate(dist / 900.0);
                float n1 = RubbleNoise(p * 0.33), n2 = RubbleNoise(p * 1.25 + 5.1), n3 = RubbleNoise(p * 4.0 + 9.7);
                float tone = (0.66 + 0.5 * n1) * lerp(0.8 + 0.4 * n2, 1.0, far) * lerp(0.84 + 0.32 * n3, 1.0, saturate(far * 3.0));
                float3 light = c * 0.25 + float3(0.12, 0.075, 0.075) * (0.75 + 0.35 * saturate(n.y));
                float3 dusty = light * tone;
                if (far > 0.999) return dusty;
                float f1, f2; float2 id;
                Voro(p / 1.4, f1, f2, id);
                float edge = f2 - f1;
                float crack = (1.0 - smoothstep(0.0, 0.03, edge)) * step(0.72, Hash12(id + 1.9)) * (1.0 - far);
                float hk = Hash12(id + 4.4);
                // かけらは多角形の芯だけ・輪郭はむらで崩す (平らな面に貼った模様に見えないように少なく)
                float frag = step(Hash12(id + 11.3), 0.05) * smoothstep(0.16, 0.26, edge + 0.12 * (n2 - 0.5) + 0.08 * (n3 - 0.5)) * (1.0 - far);
                float3 alb = hk < 0.3 ? InteriorPaint(Hash12(id + 1.7)) : hk < 0.5 ? float3(0.62, 0.6, 0.56) * (0.8 + 0.3 * Hash12(id + 3.2))
                           : hk < 0.68 ? float3(0.42, 0.27, 0.16) : hk < 0.86 ? float3(0.42, 0.12, 0.1) * (0.6 + 0.8 * Hash12(id + 7.1)) + float3(0.0, 0.05, 0.12) * step(0.5, Hash12(id + 5.5))
                           : float3(0.85, 0.83, 0.78);
                dusty = lerp(dusty, (alb * 0.8 + 0.12) * light * 2.6 * (0.85 + 0.3 * n3), frag);
                return dusty * (1.0 - 0.55 * crack);
            }

            // 崩れた時にまかれた細かい欠片と鉄筋 (材質 7 + 壁の種類 3・色 = 頂点の色)。瓦礫と同じ夜の照り返しを受け、粉で少し白っぽい。
            // 面ごとに少し明るさを変えて (欠片の割れた面の向き)、遠くでは平均へ寄せる
            float3 RubbleBit(v2f i, float3 n, float dist, out float alb)
            {
                float3 light = float3(0.12, 0.075, 0.075) * (0.75 + 0.35 * saturate(n.y)) * 2.6;
                float far = saturate(dist / 900.0);
                float face = lerp(0.78 + 0.44 * Hash12(n.xz * 13.1 + n.y * 7.3), 1.0, far); // 平らな面ごとに 1 つの明るさ
                face *= 0.85 + 0.3 * RubbleNoise(i.wp.xz * 1.7 + i.wp.y);
                float3 c = lerp(i.col.rgb, float3(0.6, 0.58, 0.55), 0.22) * light * face;
                alb = 0.3;
                return c;
            }

            #ifdef MRP_LITE
            // 断面と塊の割れ口の軽い版: 床の板と間仕切りの筋・灯の点いた部屋・地面の層だけ
            float3 CutFaceLite(v2f i, float seed, float litRatio, float open)
            {
                float3 amb = float3(0.24, 0.11, 0.12) * min(1.0 - 0.6 * _MrpCity.x, 1.0 - 0.9 * MonsterShade(i.wp.xz)) * _MrpCity.z;
                float2 q = i.uv;
                if (i.col.g * 255.0 < 4.0)
                {
                    float d = max(-q.y, 0.0) + sin(q.x * 0.021 + 1.3) * 1.6;
                    float3 e = d < 2.2 ? float3(0.3, 0.28, 0.27) : (d < 21.0 ? float3(0.22, 0.145, 0.11) : (d < 34.0 ? float3(0.24, 0.21, 0.19) : float3(0.115, 0.105, 0.115)));
                    return e * (0.8 + 0.4 * Hash12(floor(float2(q.x * 0.3, d * 0.6)))) * amb * (2.4 * exp(-max(-q.y, 0.0) / 150.0) + 0.25);
                }
                float2 g = q / float2(3.4, 3.8), fw = max(fwidth(g), 1e-4), f = frac(g), id = floor(g);
                float conc = max(1.0 - Span(f.y, -1.0, 0.86, fw.y), 1.0 - Span(f.x, 0.035, 0.965, fw.x));
                float h = Hash12(id + seed * 113.7);
                float lit = step(h, litRatio) * i.power;
                float3 room = (h * 7.3 - floor(h * 7.3) < 0.7 ? float3(1.0, 0.1, 0.07) : float3(1.0, 0.66, 0.44)) * lit * 0.35 * _MrpCity.z + amb * (open > 0.5 ? 0.5 : 0.12);
                return lerp(room, 0.32 * amb * 1.5, conc);
            }
            #endif

            // open = 割れて外れた塊の割れ口 (電気は切れているが、壁が無くなった部屋に外の明かりと火の照り返しが差し込み、内装と家具が見える)
            float3 CutFace(v2f i, float fac, float seed, float litRatio, float open, out float alb)
            {
                float md = MonsterShade(i.wp.xz);
                float3 amb = float3(0.24, 0.11, 0.12) * min(1.0 - 0.6 * _MrpCity.x, 1.0 - 0.9 * md) * _MrpCity.z;
                float2 q = i.uv;
                alb = 0.3;
                if (i.col.g * 255.0 < 4.0)
                {
                    float x = q.x, dpt = max(-q.y, 0.0);
                    float e = max(fwidth(q.y), 0.02);
                    float far = saturate(e * 0.5 - 0.1);
                    // 層の境はゆるくうねる (深いほど大きく)
                    float wav = (sin(x * 0.021 + 1.3) * 1.6 + sin(x * 0.057 + 4.0) * 0.7) * saturate(dpt / 6.0);
                    float d = dpt + wav;
                    float g1 = Hash12(floor(float2(x, dpt) * 1.7));
                    float g2 = Hash12(floor(float2(x * 0.3, d * 2.4)));
                    float g3 = Hash12(floor(float2(x * 0.11 + floor(d * 0.17) * 3.7, d * 0.17)));
                    g1 = lerp(g1, 0.5, far); g2 = lerp(g2, 0.5, far);
                    float3 c = float3(0.05, 0.047, 0.05);                                                                  // 舗装
                    c = lerp(c, float3(0.34, 0.32, 0.3) * (0.7 + 0.6 * g1), smoothstep(0.45 - e, 0.45 + e, dpt));          // 路盤の砕石
                    c = lerp(c, float3(0.27, 0.17, 0.12) * (0.75 + 0.5 * g2), smoothstep(2.2 - e, 2.2 + e, dpt));          // 埋め土
                    c = lerp(c, float3(0.17, 0.115, 0.095) * (0.8 + 0.4 * g2), smoothstep(9.0 - e, 9.0 + e, d));           // 粘土
                    c = lerp(c, float3(0.24, 0.21, 0.19) * (0.6 + 0.8 * g1), smoothstep(21.0 - e, 21.0 + e, d));           // 砂礫
                    c = lerp(c, float3(0.115, 0.105, 0.115) * (0.7 + 0.6 * g3), smoothstep(34.0 - e, 34.0 + e, d));        // 岩盤
                    // 岩盤の割れ目 (斜めの暗い筋)
                    float jt = abs(frac((x * 0.045 + d * 0.11) + g3 * 0.2) - 0.5);
                    c *= 1.0 - 0.45 * smoothstep(34.0, 40.0, d) * (1.0 - smoothstep(0.0, 0.03 + e * 0.02, jt)) * (1.0 - far);
                    // 杭: 棟の下へ伸びるコンクリートの柱と、その上の基礎の塊
                    float pc = floor(x / 22.0);
                    float px = (pc + 0.2 + 0.6 * Hash12(float2(pc, 3.1))) * 22.0;
                    float plen = 18.0 + 44.0 * Hash12(float2(pc, 7.7));
                    float pile = step(Hash12(float2(pc, 5.3)), 0.72) * (1.0 - smoothstep(0.9 - e, 0.9 + e, abs(x - px))) * Span(dpt, 2.0, plen, e);
                    float foot = step(Hash12(float2(pc, 5.3)), 0.72) * (1.0 - smoothstep(3.2 - e, 3.2 + e, abs(x - px))) * Span(dpt, 1.6, 4.6, e);
                    c = lerp(c, float3(0.36, 0.345, 0.335) * (0.85 + 0.3 * g1), max(pile, foot));
                    // 埋設管: 浅い所に並ぶ輪 (中は暗い)。共同溝: ところどころの四角い空洞
                    float tc = floor(x / 31.0);
                    float2 tp = float2((tc + 0.3 + 0.4 * Hash12(float2(tc, 1.9))) * 31.0, 3.6 + 5.0 * Hash12(float2(tc, 8.2)));
                    float tr = 0.55 + 0.9 * Hash12(float2(tc, 4.4));
                    float rr = length(float2(x, dpt) - tp);
                    float ring = (1.0 - smoothstep(tr - e, tr + e, rr)) * (1.0 - far);
                    float bore = (1.0 - smoothstep(tr - 0.2 - e, tr - 0.2 + e, rr)) * (1.0 - far);
                    c = lerp(c, float3(0.2, 0.17, 0.16), ring);
                    c = lerp(c, float3(0.012, 0.01, 0.011), bore);
                    float dc = floor(x / 97.0);
                    float2 dp = abs(float2(x, dpt) - float2((dc + 0.5) * 97.0, 8.5 + 3.0 * Hash12(float2(dc, 6.1))));
                    float duct = step(Hash12(float2(dc, 2.2)), 0.5) * (1.0 - far);
                    c = lerp(c, float3(0.33, 0.315, 0.305), duct * (1.0 - smoothstep(3.3 - e, 3.3 + e, dp.x)) * (1.0 - smoothstep(2.4 - e, 2.4 + e, dp.y)));
                    c = lerp(c, float3(0.012, 0.01, 0.011), duct * (1.0 - smoothstep(2.8 - e, 2.8 + e, dp.x)) * (1.0 - smoothstep(1.9 - e, 1.9 + e, dp.y)));
                    // 街の明かりは上から届く: 深いほど暗い
                    return c * amb * (2.4 * exp(-dpt / 150.0) + 0.25);
                }
                float bw; float4 r; float pr, nw, kind, ln;
                FacLayout(fac, bw, r, pr, nw, kind, ln);
                float3 nn = normalize(i.n.xyz);
                float2 cell = float2(3.4, 3.8);
                float2 g = q / cell;
                float2 fw = max(fwidth(g), 1e-4);
                float2 id = floor(g);
                float2 f = frac(g);
                float far = saturate(max(fw.x, fw.y) * 1.6 - 0.35);
                // 床の板 (升の上 12%)・その下の天井裏・間仕切り
                float slab = 1.0 - Span(f.y, -1.0, 0.88, fw.y);
                float void_ = Span(f.y, 0.8, 0.88, fw.y);
                float part = 1.0 - Span(f.x, 0.035, 0.965, fw.x);
                float h = Hash12(id + seed * 113.7);
                float h2 = Hash12(id * 1.37 + seed * 17.3);
                float lit = max(step(h, litRatio), step(Hash12(float2(id.y, seed * 71.3)), 0.05));
                float3 red = float3(1.0, 0.1, 0.07), warm = float3(1.0, 0.6, 0.34), pale = float3(1.0, 0.78, 0.82);
                float3 pane = h2 < 0.68 ? red : (h2 < 0.9 ? warm : pale);
                float bright = 0.6 + 0.6 * Hash12(float2(seed * 37.1, 4.2));
                float rv = 0.5;
                // 断面に沿った向き t と、uv の 1 が世界のいくつか (壁の窓の奥の部屋と同じ出し方)。隣の画素との差は分岐の外で取る
                float3 t = float3(-nn.z, 0.0, nn.x);
                float3 rx = ddx(i.rel), ry = ddy(i.rel);
                float2 at = float2(dot(rx, t), dot(ry, t)), ay = float2(rx.y, ry.y);
                float ku = dot(float2(ddx(q.x), ddy(q.x)), at) / max(dot(at, at), 1e-10);
                float kv = dot(float2(ddx(q.y), ddy(q.y)), ay) / max(dot(ay, ay), 1e-10);
                [branch] if (far < 0.999)
                {
                    float3 V = normalize(i.rel);
                    float Vn = max(-dot(V, nn), 0.02);
                    float depth = 1.1 + 0.9 * Hash12(id * 0.53 + seed * 2.9);
                    float3 d = float3(dot(V, t) * ku / (cell.x * 0.93), V.y * kv / (cell.y * 0.8), Vn * abs(ku) / (cell.x * depth));
                    float2 rp = float2(saturate((f.x - 0.035) / 0.93), saturate(f.y / 0.8));
                    rv = lerp(Room(rp, d, 1.0, kind, h2 * 17.0 + h, max(fw.x, fw.y) * 1.5 + 0.01), 0.5, far);
                }
                // 部屋: 点いていれば灯の色で奥まで見え、消えていれば街の明かりが浅く差すだけ
                float3 room = pane * rv * 0.8 * bright * lit * i.power * _MrpCity.z + amb * 0.22 * rv * (1.0 - lit * i.power);
                if (open > 0.5) room = InteriorPaint(Hash12(id * 0.71 + seed * 5.3)) * rv * (amb * 1.7 + float3(0.05, 0.02, 0.012) * (0.6 + 0.4 * h));
                // 天井裏: 暗い隙間に配管の点
                float pipe = step(0.78, Hash12(float2(floor(q.x * 2.2), id.y + seed)));
                float3 gap = amb * (0.06 + 0.5 * pipe * (1.0 - far));
                // 切られたコンクリート: 部屋の明かりが縁に回る
                float grain = lerp(Hash12(floor(q * 3.1) + seed), 0.5, far);
                float3 conc = float3(0.33, 0.31, 0.3) * (0.85 + 0.3 * grain) * (amb * 1.5 + pane * lit * i.power * 0.035 * _MrpCity.z);
                float3 c = lerp(room, gap, void_);
                return lerp(c, conc, max(slab, part));
            }

            float CrackN1(float x, float s)
            {
                float i = floor(x), f = frac(x);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(Hash12(float2(i, s)), Hash12(float2(i + 1.0, s)), f);
            }

            // ぶつかった所から割れが走る: 中心はコンクリートが剥がれ落ちて鉄筋が覗き、そこから放射状のひびが枝分かれしながら伸び、
            // 途中で同心のひびが部分的につなぐ (脆い板に硬い物が当たった時の割れ方)。ひびの太さは中心ほど太く、先へ細る。
            // crk = ひびの濃さ・crater = 剥がれた所・zone = 割れの広がりの中 (1 = 中心)・rebar = 覗く鉄筋
            void Cracks(float3 q, float3 n, float fw, out float crk, out float crater, out float zone, out float rebar)
            {
                crk = 0.0; crater = 0.0; zone = 0.0; rebar = 0.0;
                [loop] for (int k = 0; k < (int)_MrpCityCrackN; k++)
                {
                    float4 a = _MrpCityCracks[k * 2];
                    if (a.w < 0.01) continue;
                    float3 d = q - a.xyz;
                    float R = a.w;
                    if (dot(d, d) > R * R * 1.1) continue;
                    float4 b = _MrpCityCracks[k * 2 + 1];
                    // 同じ面の上だけ (隣の棟・角を回った面へ漏らさない)
                    if (dot(n, b.xyz) < 0.6 || abs(dot(d, n)) > 2.5) continue;
                    float seed = floor(b.w), str = b.w - seed;
                    float3 t = normalize(cross(n, abs(n.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
                    float2 p = float2(dot(d, t), dot(d, cross(n, t)));
                    float r = length(p), ru = r / R;
                    float ang = atan2(p.y, p.x);
                    // 放射のひび: 腕ごとに長さとずれが違い、進むほどぎざぎざに曲がる
                    float arms = floor(5.0 + 5.0 * str);
                    float off = (CrackN1(r * 0.7, seed) - 0.5) * 1.8 + (CrackN1(r * 2.9, seed + 4.0) - 0.5) * 0.5;
                    float sec = (ang + off / max(r, 0.6)) / 6.2832 * arms + Hash12(float2(seed, 1.1));
                    float id = floor(sec);
                    float ctr = 0.5 + (Hash12(float2(id, seed)) - 0.5) * 0.4;
                    float L = R * (0.55 + 0.45 * Hash12(float2(id, seed + 3.0)));
                    float dw = abs(frac(sec) - ctr) * 6.2832 / arms * r;
                    float w = (0.08 + 0.3 * str) * saturate(1.0 - r / L) + 0.04;
                    float m = (1.0 - smoothstep(w, w + fw, dw)) * step(r, L);
                    float rc = R * (0.13 + 0.09 * str) * (1.0 + (CrackN1(ang * 4.0, seed + 31.0) - 0.5) * 0.5);
                    float cr = 1.0 - smoothstep(rc * 0.85, rc * 0.85 + fw, r);
                    #ifndef MRP_LITE
                    if (_MrpFltDetail > 0.5)
                    {
                        // 枝: 細かい腕が途中から生える
                        float arms2 = arms * 2.3;
                        float off2 = (CrackN1(r * 1.3, seed + 9.0) - 0.5) * 2.2;
                        float sec2 = (ang + off2 / max(r, 0.6)) / 6.2832 * arms2 + Hash12(float2(seed, 7.7));
                        float id2 = floor(sec2);
                        float L0 = R * (0.2 + 0.3 * Hash12(float2(id2, seed + 5.0))), L1 = L0 + R * (0.15 + 0.3 * Hash12(float2(id2, seed + 6.0)));
                        float dw2 = abs(frac(sec2) - 0.5) * 6.2832 / arms2 * r;
                        float w2 = 0.6 * w;
                        m = max(m, (1.0 - smoothstep(w2, w2 + fw, dw2)) * step(L0, r) * step(r, L1));
                        // 同心のひび (ところどころ切れる)
                        [unroll] for (int j = 0; j < 2; j++)
                        {
                            float rr = R * (j == 0 ? 0.3 : 0.6) * (1.0 + (CrackN1(ang * 3.0, seed + j * 13.0) - 0.5) * 0.18);
                            float on = step(0.45, CrackN1(ang * 2.2 + j * 5.0, seed + 21.0));
                            m = max(m, (1.0 - smoothstep(w2, w2 + fw, abs(r - rr))) * on * step(0.25 + 0.35 * j, str + 0.4));
                        }
                    }
                    #endif
                    // 剥がれ: 縁がぎざぎざの穴 (rc・cr は上で求めた)
                    float2 g = abs(frac(p / 0.9) - 0.5);
                    rebar = max(rebar, cr * (1.0 - smoothstep(0.06, 0.06 + fw / 0.9, min(g.x, g.y))) * step(0.35, str) * smoothstep(0.2, 0.6, r / rc));
                    crk = max(crk, m * (1.0 - cr));
                    // 穴の深さ (縁 0 → 中心 1)。縁は割れたての明るいコンクリート、奥ほど暗い
                    crater = max(crater, cr * (0.35 + 0.65 * saturate(1.0 - r / rc)));
                    zone = max(zone, saturate(1.0 - ru + (CrackN1(ang * 5.0, seed + 41.0) - 0.5) * 0.3));
                }
            }

            // 瓦礫の中でくすぶる熾火: 面に沿った 1.6 m の升のところどころに、小さな丸い赤い火が残る。
            // 戻り = 火の熱さ (0 = その升に火は無い・ゆっくり明滅する)・ctr = 火の中心 (面の座標)・er = 火の半径
            float EmberCell(float2 cell, out float2 ctr, out float er)
            {
                ctr = (cell + 0.25 + 0.5 * float2(Hash12(cell + 3.7), Hash12(cell + 8.1))) * 1.6;
                er = 0.15 + 0.3 * Hash12(cell + 5.9);
                float flick = 0.55 + 0.45 * sin(_Time.y * (1.3 + 2.0 * Hash12(cell + 3.1)) + Hash12(cell + 9.2) * 6.3);
                return step(Hash12(cell), 0.045) * flick;
            }

            // 熾火の升を並べる面の座標 (面の向きで 2 軸を選ぶ)。eu/ev = 面の座標の 2 軸の世界の向き
            float2 EmberPlane(float3 wp, float3 n, out float3 eu, out float3 ev)
            {
                float3 an = abs(n);
                if (an.y > 0.6) { eu = float3(1, 0, 0); ev = float3(0, 0, 1); return wp.xz; }
                if (an.x > an.z) { eu = float3(0, 0, 1); ev = float3(0, 1, 0); return wp.zy; }
                eu = float3(1, 0, 0); ev = float3(0, 1, 0); return wp.xy;
            }

            // 熾火がまわりの凹凸を照らす分 (明るさに比例する値)。火は面から少し浮いた所の点の光で、届くのは 1.2 m まで。
            // 火の中心は升の中の 1/4〜3/4 にあるので、画素に近い側の隣の升まで (2 × 2) を見れば届く火を全部拾える
            float3 EmberLight(MatSample s, float3 wp, float3 n, float3 v)
            {
                float3 eu, ev;
                float2 ep = EmberPlane(wp, n, eu, ev);
                float2 f = ep / 1.6, b = floor(f), o = step(0.5, frac(f)) * 2.0 - 1.0;
                float3 sum = 0.0;
                [unroll] for (int j = 0; j < 4; j++)
                {
                    float2 cell = b + float2(j == 1 || j == 3 ? o.x : 0.0, j >= 2 ? o.y : 0.0);
                    float2 ctr;
                    float er;
                    float hot = EmberCell(cell, ctr, er);
                    UNITY_BRANCH
                    if (hot > 0.0)
                    {
                        float2 d = ctr - ep;
                        float3 L = eu * d.x + ev * d.y + n * (0.12 + er * 0.5);
                        // 大きな火ほど明るく遠くまで照らす
                        sum += MatPointLight(s, v, L, float3(1.0, 0.22, 0.04) * (hot * (0.6 + er * 2.0)), 1.2);
                    }
                }
                return sum * _MrpMatK3.z;
            }

            half4 frag(v2f i) : SV_Target
            {
                float mat = i.n.w;
                float3 n = normalize(i.n.xyz);
                // 補間された色は画素ごとにわずかにずれるので、種は整数へ丸めてから乱数に入れる (丸めないと窓が画素ごとの点々になる)
                float seed = floor(i.col.r * 255.0 + 0.5);
                float fac = floor(floor(i.col.g * 255.0 + 0.5) / 16.0); // 壁の作り (色 g = 作り × 16 + 8)
                float litRatio = i.col.b;
                float dist = length(i.rel); // 帯ごとにずれた分を含む (模様は元の位置 i.wp のまま)
                // 写真の材質の模様と法線に使う微分 (分かれ道の外で取る: 分かれ道の中では隣の画素の値が揃わない)
                float3 dpx = ddx(i.rel), dpy = ddy(i.rel), drx = ddx(i.rp.xyz), dry = ddy(i.rp.xyz);
                float3 c;
                // 街が溶ける間: 流れ落ちた所は描かず、残りは模様を筋に沿って下へ流す
                #ifdef MRP_NOMELT
                const float melt = 0.0, mBlack = 0.0, mEdge = 0.0;
                #else
                float melt = MeltAt(i.wp.xz), mBlack = 0.0, mEdge = 0.0;
                if (InTower(i.wp, _MrpCity.y)) melt = max(melt, TowerMelt(i.wp.y - _MrpCity.y));
                if (melt > 0.0)
                {
                    float mRun;
                    clip(MeltSurface(i.wp, n, melt, mRun, mBlack, mEdge));
                    i.uv.y += mRun;
                }
                #endif
                float albedo = 0.35;
                // 船がぶつかった壁のひび (崩れ始めた棟には描かない)
                float cl = 0.0, cc = 0.0, cz = 0.0, rb = 0.0;
                float3 cq = 0;
                // ひびが 1 つも無い間は何も計算しない (条件は全画素で同じ値なので、中の画素の微分も揃う)
                if (_MrpCityCrackN > 0.5)
                {
                    cq = i.wp - _MrpFltOrg.xyz;
                    float cfw = max(length(fwidth(cq)) * 0.7, 0.01);
                    if (i.ruin.x <= 0.0 && (mat < 1.5 || (mat > 3.5 && mat < 4.5))) Cracks(cq, n, cfw, cl, cc, cz, rb);
                }
                if (mat < 0.5 || (mat > 3.5 && mat < 4.5)) c = Facade(i, fac, i.wcls, seed, litRatio, mat > 3.5 ? 1.0 : 0.0, cz);
                else if (mat < 1.5)
                {
                    c = Roof(i.wp, n, seed, dist);
                }
                else if (mat < 2.5)
                {
                    // 塔の鉄骨: 下から照らされて自ら光って見える (上へ行くほど少し暗い)
                    float hgt = i.wp.y - _MrpCity.y;
                    // a = 1 は架空の街の電波塔 (高さ約 1300・上まで照らされる)
                    float grad = 1.25 - hgt / 780.0;
                    float form = 0.75 + 0.25 * n.y * n.y;
                    if (i.col.a > 0.002)
                    {
                        // 足元の外に並ぶ投光器が斜め下から照らす: 外と下を向く面が明るく、内側と上を向く面は空の照り返しだけ
                        float2 rd = i.wp.xz - _MrpCityOrg.xy - float2(380.0, 560.0);
                        float2 od = rd * rsqrt(dot(rd, rd) + 1.0);
                        float3 toL = float3(od.x * 0.55, -0.83, od.y * 0.55);
                        // ライトアップは塔の上までほぼ同じ明るさで、内側の部材にも中から光が回る。1 を超える分は遠くの霞を抜けて残る
                        form = 0.55 + 1.0 * saturate(dot(n, toL)) + 0.12 * saturate(n.y);
                        grad = 1.45 - 0.4 * saturate(hgt / 1300.0);
                    }
                    c = i.col.rgb * grad * form;
                    // 停電の間は下からの光が消え、てっぺんと展望台の障害灯の脈にだけ赤く浮かぶ
                    float p = frac((_MrpCityAlarm.x > -100.0 ? max(_MrpCityAlarm.x, 0.0) : _Time.y) / 2.2) * 2.2;
                    float beat = smoothstep(0.0, 0.08, p) * exp(-p / 0.8);
                    c *= lerp(0.08 + 0.4 * beat * saturate(hgt / 300.0), 1.0, i.power);
                    // 細い鉄骨は覆う割合だけ暗く。塔は格子が重なって不透明の一番手前だけが残るので根を取って明るめに、
                    // 橋の欄干や吊り材 (重ならない 1 本の線) は割合そのまま
                    float cov = i.ruin.y > 0.0 ? i.ruin.y : 1.0;
                    c *= i.col.a > 0.002 ? sqrt(cov) : cov;
                    albedo = 0.1;
                }
                else if (mat < 3.5)
                {
                    float gcls = floor(i.col.g * 255.0 + 0.5) - 1.0;
                    #ifdef MRP_LITE
                    c = GroundReal(i.wp, max(gcls, 0.0), i.uv, seed, dist, albedo); // 焼いた街で雨に濡れていない時だけ選ばれる
                    #else
                    if (gcls >= 0.0) c = GroundReal(i.wp, gcls, i.uv, seed, dist, albedo);
                    else c = Ground(i.wp, dist, albedo);
                    float2 gfw = fwidth(i.wp.xz);
                    UNITY_BRANCH
                    if (_MrpFltWx.z > 0.0) c = WetGround(c, i.wp, i.uv, max(max(gfw.x, gfw.y), 1e-3), gcls >= 0.0);
                    #endif
                    albedo *= 2.0; // 閃光は近くの強い光なので、暗い路面でも照らされた形が分かる程度に
                }
                // 塊の割れ口も同じ断面の描き方。割れた棟の部屋は電気が切れて暗く、床版の筋と空洞だけが見える
                else if (mat > 6.5 && i.wcls > 2.5) c = RubbleBit(i, n, dist, albedo);
                #ifdef MRP_LITE
                else if (mat > 6.5) { c = CutFaceLite(i, seed, i.ruin.x > 0.5 ? 0.0 : litRatio, i.ruin.x > 0.5 ? 1.0 : 0.0); albedo = 0.3; }
                #else
                else if (mat > 6.5) c = CutFace(i, fac, seed, i.ruin.x > 0.5 ? 0.0 : litRatio, i.ruin.x > 0.5 ? 1.0 : 0.0, albedo);
                #endif
                else if (mat > 5.5) c = PropColor(i.wp, n, i.col, i.uv, i.power);
                else
                {
                    // 高架の道路のコンクリート (縁の灯に下から照らされる)
                    c = float3(0.05, 0.035, 0.04) + float3(0.12, 0.03, 0.015) * saturate(n.y) * i.power;
                    if (n.y > 0.9)
                    {
                        float yellow;
                        float m = DeckMarks(i.wp, yellow);
                        float3 paint = lerp(float3(1.0, 1.0, 1.0), float3(1.0, 0.75, 0.2), yellow);
                        c += paint * m * (float3(0.06, 0.04, 0.045) + float3(0.3, 0.07, 0.035) * i.power);
                    }
                }
                if (cz > 0.0)
                {
                    // 粉が白っぽく積もり、中心は剥がれて鉄筋が覗き、ひびが走る
                    c += float3(0.016, 0.014, 0.014) * smoothstep(0.0, 0.6, cz) * (1.0 - cc);
                    float tex = Hash12(floor(cq.xz * 1.4) + floor(cq.y * 1.4) * 7.1);
                    float3 broken = lerp(float3(0.11, 0.1, 0.098), float3(0.02, 0.018, 0.018), smoothstep(0.35, 1.0, cc)) * (0.75 + 0.5 * tex);
                    c = lerp(c, broken, step(0.01, cc));
                    c = lerp(c, float3(0.2, 0.085, 0.04), rb * 0.9);
                    c = lerp(c, c * 0.12, cl);
                }
                // 砲口の閃光・爆発が照らす
                float3 fl = 0;
                UNITY_BRANCH
                if (dot(_MrpFltLights[1].rgb + _MrpFltLights[3].rgb + _MrpFltLights[5].rgb + _MrpFltLights[7].rgb, 1.0) > 0.0)
                [unroll] for (int k = 0; k < 4; k++)
                {
                    float3 L = _MrpFltLights[k * 2].xyz - i.wp;
                    float r = _MrpFltLights[k * 2].w;
                    float d2 = dot(L, L);
                    float att = saturate(1.0 - d2 / (r * r));
                    fl += _MrpFltLights[k * 2 + 1].rgb * (att * att * saturate(dot(n, L * rsqrt(d2 + 1e-4)) * 0.85 + 0.15));
                }
                c += fl * albedo;
                // 化物の光: 近くの棟と地面を照らす。ガラスの壁は鋭く、濡れた地面は縦に滲んで照り、屋根は鈍く照る
                {
                    c += BossDiffuse(i.wp, n) * albedo * 0.6;
                    float3 vd = -normalize(i.rel);
                    float glassy = mat < 0.5 || (mat > 3.5 && mat < 4.5) ? (fac < 1.5 ? 1.0 : 0.45) : (mat > 2.5 && mat < 3.5 ? 0.7 : 0.18);
                    float pw = mat > 2.5 && mat < 3.5 ? 40.0 : (glassy > 0.9 ? 260.0 : 90.0);
                    c += BossSpec(i.wp, n, vd, pw) * glassy * (1.0 - i.ruin.y);
                }
                // 崩れた瓦礫は粉をかぶって暗く鈍い色。割れたコンクリートの面には、砕けた骨材の大小のむらと細いひびが出る
                // (塊の割れ口 = 材質 7 で塊の印 ruin.x を持つ面も同じ)
                float rubbleK = i.ruin.y * (mat < 1.5 || (mat > 6.5 && i.wcls < 2.5 && i.ruin.x > 0.5) ? 1.0 : 0.0);
                #ifdef MRP_LITE
                // 粉をかぶったコンクリートの塊: 塊ごとの石の明るさと面の向きだけ
                if (max(rubbleK, mat > 6.5 && i.wcls > 2.5 ? 1.0 : 0.0) > 0.0)
                {
                    float3 cid = floor(i.rp.xyz / 13.0);
                    float3 amb = float3(0.24, 0.11, 0.12) * min(1.0 - 0.6 * _MrpCity.x, 1.0 - 0.9 * MonsterShade(i.wp.xz)) * _MrpCity.z;
                    float low = lerp(0.5, 1.0, saturate((i.wp.y - _MrpCity.y) / 14.0));
                    float3 m = (0.72 + 0.5 * Hash12(cid.xz + cid.y * 3.7)) * (0.8 + 0.4 * Hash12(floor(i.rp.xz * 0.9) + floor(i.rp.y * 0.9) * 5.1))
                        * low * (amb * (0.75 + 0.55 * saturate(n.y)) + 0.45 * (fl + BossDiffuse(i.wp, n)));
                    c = lerp(c, m, max(rubbleK, mat > 6.5 && i.wcls > 2.5 ? 1.0 : 0.0));
                }
                #else
                if (_MrpMatK.w > 0.5)
                {
                    // 写真測量の材質
                    bool bit = mat > 6.5 && i.wcls > 2.5;
                    float newK = bit ? 1.0 : rubbleK;
                    UNITY_BRANCH
                    if (newK > 0.0)
                    {
                        float3 nr = cross(drx, dry);
                        float2 uv = MatProject(i.rp.xyz, nr), dux = MatProject(drx, nr), duy = MatProject(dry, nr);
                        // 割れた塊はどの面もコンクリートの塊 (型枠の面と割れ口)。砕けた砂利は崩れて沈んだ棟の山と細かい欠片
                        bool slab = i.rp.w > 0.5 && !bit;
                        MatSample ms;
                        // 砂利の写真は大きく貼る: 遊ぶ距離 (数十〜数百 m) では cm の砂利は縮小で均されて消えるので、
                        // 1 つ 1 つを数十 cm の欠片として見せ、崩れた山を細かい瓦礫の層に見せる
                        if (slab) ms = MatRead(_SlabA, _SlabN, uv, dux, duy, n, dpx, dpy, 4.0, 2.0);
                        else ms = MatRead(_RubA, _RubN, uv, dux, duy, n, dpx, dpy, 12.0, 1.9);
                        // 鉄筋や中身の欠片は頂点の色を写真の色に掛ける (粉をかぶった分だけ灰へ寄る)
                        if (bit) ms.alb *= lerp(i.col.rgb * i.col.rgb / 0.25, 1.0, 0.35);
                        MatDust(ms, n, _MrpMatK.z * saturate(i.ruin.y + (bit ? 0.4 : 0.0)));
                        // 塊ごとに石の明るさと汚れが少しずつ違う (同じ写真の面が並んで 1 枚の板に見えないように)
                        float3 cid = floor(i.rp.xyz / 13.0);
                        ms.alb *= 0.72 + 0.5 * Hash12(cid.xz + cid.y * 3.7);
                        // 積み重なった瓦礫の低い所ほど周りの塊に覆われて光が届かない。地面に接する横と下向きの面は特に暗い
                        float hg = i.wp.y - _MrpCity.y;
                        ms.ao *= lerp(0.3, 1.0, saturate(hg / 14.0)) * lerp(1.0, saturate(0.35 + hg / 5.0), saturate(1.0 - n.y));
                        float md = MonsterShade(i.wp.xz);
                        float3 amb = float3(0.24, 0.11, 0.12) * min(1.0 - 0.6 * _MrpCity.x, 1.0 - 0.9 * md) * _MrpCity.z;
                        float3 vd = -normalize(i.rel);
                        // 熾火は崩れ終わってから点く (下の描く所と同じ条件)・遠くでは見分けられないので照らさない
                        float3 emb = 0.0;
                        UNITY_BRANCH
                        if (_MrpMatK3.z > 0.0 && !bit && i.ruin.y > 0.0 && dist < 1200.0) emb = EmberLight(ms, i.wp, n, vd) * (i.ruin.y * saturate(1.0 - dist / 1200.0));
                        float3 m = MatShade(ms, i.wp, vd, amb, emb);
                        c = lerp(c, m, newK);
                    }
                }
                else
                {
                    UNITY_BRANCH
                    if (rubbleK > 0.0) c = lerp(c, RubbleConcrete(c, i.wp, n, dist), rubbleK);
                }
                #endif
                // 瓦礫の中でくすぶる火 (崩れ終わってから点き、ゆっくり明滅する)
                if (i.ruin.y > 0.0 && (mat < 1.5 || (mat > 6.5 && i.wcls < 2.5 && i.ruin.x > 0.5)))
                {
                    // 熾火 (中心ほど明るく、縁は暗く冷める)
                    float3 eu, ev;
                    float2 ep = EmberPlane(i.wp, n, eu, ev);
                    float2 ctr;
                    float er;
                    float hot = EmberCell(floor(ep / 1.6), ctr, er);
                    float e2 = dot(ep - ctr, ep - ctr) / (er * er);
                    hot *= exp(-e2 * 2.2);
                    c += lerp(float3(0.7, 0.08, 0.02), float3(1.0, 0.42, 0.1), saturate(1.0 - e2)) * hot * 0.8 * i.ruin.y * saturate(1.0 - dist / 1200.0);
                }
                // 切る線の光 (最終形態の間だけ)
                UNITY_BRANCH
                if (_MrpSeamOpen > 0.0) c += SeamGlow(mul(unity_WorldToObject, float4(i.wp, 1.0)).xz) * (1.0 - i.ruin.x);
                // 霞: 遠いほど赤黒い霞へ。地面の近くは街の明かりを受けて少し明るい霧が這う
                // 流れる絵の具のように、残った窓の灯が濡れて滲む
                if (melt > 0.0) c = lerp(c * (1.0 + 1.6 * melt) + float3(0.004, 0.003, 0.006) * melt, MeltInk(n, -normalize(i.rel), mEdge), mBlack);
                float fog = (1.0 - exp(-dist / max(_MrpFltSky.a, 1.0))) * (1.0 - mBlack * 0.9);
                // 霧は地面から 320 より上ではほぼ 0 なので計算しない (ビルの上の方の画素の分を省く)
                if (i.wp.y - _MrpCity.y < 320.0) c =lerp(c, _MrpFltSky.rgb * 1.35, GroundMist(i.wp, dist) * (1.0 - melt));
                c = lerp(c, _MrpFltSky.rgb, fog);
                if (_MrpFltLowFog.x > 0.0) c = lerp(c, LowFogColor(_MrpFltSky.rgb, max(_MrpCity.x, MonsterShade(i.wp.xz))), LowFog(_WorldSpaceCameraPos, i.wp, _MrpCity.y));
                c += BossScatter(i.wp);
                return half4(c, BossOcc(i.wp));
            }
            ENDCG
        }
    }
}
