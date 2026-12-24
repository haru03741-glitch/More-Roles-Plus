// 3D の艦隊戦の船。頂点の色 (a < 1 = 光る強さ) を 3 段の明暗で塗り、太い縁取りを付ける (本編の物と同じ「太い縁 + 段の陰」の様式)。
// Android の削られた Unity では Light の設定が使えないので、光の向きと色は global の値 (_MrpFltLight・_MrpFltSky) で受ける。
// 縁取りは面を裏返して外へ押し出す 2 つ目の描き方。押し出す向きは頂点の TEXCOORD1 (同じ位置の面の法線を足したなめらかな法線) で、
// 画面の上で同じ太さになるよう奥行き (w) を掛ける。遠いほど空の色へ寄せて奥行きを出す。
// 動く部品 (翼・舵・噴射口など): 頂点の TEXCOORD1.w が部品の番号 (0 = 船体)。部品の姿は global の配列 _MrpFltParts に
// 部品ごとに 2 つ (四元数・ずれ xyz と大きさ w) で入り、船ごとの始まりは _PartBase (-1 = 動かさない)。
// 頂点は 8 ビットに詰めてある: NORMAL = 陰の法線 xyz + 材質の番号 w (番号 / 127)・TEXCOORD1 = 縁取りを押し出す向き xyz
// (長さ = 太さの割合。細い部品の縁取りを細くする) + 部品の番号 w (番号 / 127)。
// 材質の番号: 0 = 無地 / 1 = 外板 (継ぎ目と点検口) / 2 = 細かい塗装 / 3 = 耐熱タイル / 4 = 放熱板 /
// 5 = 金色の断熱材 (しわの照り) / 6 = 太陽電池 / 7 = 金属 / 8 = 窓のガラス / 9 = 光る物 /
// 10 = 装甲帯 (縦のヘアラインの厚い板・継ぎ目を押さえる帯金とボルト・横に長く伸びる照り)。
// 11 = シールドの光 (頂点の色の a で決めた光る強さに、船ごとの _Shield を掛ける。消えている時は無地)。
// 12 = 肉 (まだらと透ける血管・湿った照り・陰の側に血の色が透ける) / 13 = 目 (黒目は見ている人の方を向く・濡れた照り) /
// 14 = 真珠層の花びら (模様の座標 = 横 -1..1 と根元からの長さ。見る角度で色のずれる膜・筋・成長の縞・縁へにじむ血の色・逆光で透ける) /
// 15 = 呑んだ星空 (見ている向きの先に瞬く星と星雲・光を受けず自ら光る) /
// 16 = 花びらの内の肉 (血の気の引いた白い肉に、根元から扇に広がる赤い脈と長さの揃わない血の筋・根元の血の溜まり・
// 縮れた皺・血の滲んだ縁・乾いて透ける先・根元へ誘う淡く光る筋) /
// 17 = 桐の白木・18 = 金襴 (棺) / 19 = 褪せた遺影の写真 (模様の座標の横に写真の番号)。
// 番号に 32 を足した面は、投影でなく頂点の TEXCOORD2 (模様の座標 × 1/128) で模様を描く (船体の丸い肩: 縁に沿って巻く座標)。
// その座標は一周 U_PERIOD で戻るので、板やタイルの番号は一周の個数で折り返して、戻った所で模様をつなげる。
// 模様は部品が動く前の位置 (形の座標) で描くので、動く部品に貼り付いたまま動く。
// 細かい物 (線・板の濃淡・凹凸) は画面の上で 1 画素より細かくなる距離で、消すのでなく平均の見え方へ寄せる
// (線は面積の割合の暗さ・板の濃淡は 1・凹凸は照りの広がり)。遠目でも表面の粗さは同じで、見分けられなくなるだけにする。
// ギザギザ消しが無いので、細かい物をそのまま描くとちらつく。
Shader "MRP/FlightToon"
{
    Properties
    {
        _Outline ("Outline width", Float) = 0.0035
        _OutlineColor ("Outline color", Color) = (0.05, 0.05, 0.08, 1)
        _BossTex ("Boss skin color", 2D) = "white" {}
        _BossNrm ("Boss skin normal", 2D) = "bump" {}
        _PartBase ("Part base", Float) = -1
        _ScarBase ("Scar base", Float) = -1
        _DentBase ("Dent base", Float) = -1
        _Shield ("Shield lamps", Float) = 0
        _Mirage ("Mirage", Float) = 0
        _Rite ("Coffin surge", Float) = 0
        _Cloth ("Cloth sway", Vector) = (0, 1, 1, 1)
        _ClothBurn ("Cloth burn", Vector) = (0, 0, 0, 0)
        _ClothPour ("Cloth pour", Vector) = (0, 0, 0, 0)
        _ClothDim ("Cloth brightness", Float) = 1
    }

    CGINCLUDE
    #include "FlightShip.cginc"
    ENDCG

    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" "IgnoreProjector" = "True" }

        Pass
        {
            Cull Back
            ZWrite On
            ZTest LEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local _ MRP_CLOTH // 葬儀の幕の材質だけ (焼け落ちる・流れ落ちる。画素を捨てる命令は、有るだけで隠れた画素まで描かせる)
            #include "UnityCG.cginc"

            float4 _MrpFltLight;   // xyz = 光の来る向き (世界)・w = 強さ
            float4 _MrpFltSky;     // rgb = 遠くの色・a = 霞む距離
            float4 _MrpFltVeil;    // 映像の霧: x = 濃さ (0 = 無し)・y = 掛かり始める距離・z = そこから掛かり切るまでの距離
            float4 _MrpFltRim;     // rgb = 縁の照り返しの色・a = 強さ
            float4 _MrpFltAmb;     // rgb = 場所の光の色 (宇宙 = 白・夜の街 = 赤みの暗さ) を掛ける
            float4 _MrpFltLights[8]; // 一瞬だけ照らす光 4 つ = (位置・届く距離) (色 × 明るさ・0)
            float4 _MrpFltCharge;  // 化物の光の柱の溜め (x = 溜まり 0..1・y = 柱の伸び 0..1)
            float _ClothDim;       // 布の明るさ (1 = そのまま)
            float _Shield;   // シールドの光 (0 = 消えている・1 = 点いている)。材質 11 の光る強さに掛ける
            float4 _MrpFltScars[32]; // 撃たれた跡 (船ごとに 4 つ = 形の座標の位置 xyz・w = 半径の整数部 + 熱 0..0.99)
            float _ScarBase;         // この船の跡の始まり (-1 = 跡を描かない)
            #include "FlightLight.cginc"
            #include "FlightFog.cginc"
            #include "FlightMelt.cginc"
            float4 _MrpCity;       // y = 街の地面の高さ
            float _MrpFltHdr;      // 画面の仕上げが有効な時 1 (光る物を 1 より明るく書き、光のにじみに拾わせる)
            sampler2D _BossTex;    // 化物の肌の地図: rgb = 色・a = 厚み (0 薄い..1 厚い)
            sampler2D _BossNrm;    // rg = 面に沿った法線・b = 濡れ・a = くぼみの陰
            sampler2D _MrpMournTex; // 遺影に写す人の写真を横 1 列に並べた絵 (MournPrint が現像した明るさ)
            float4 _MrpMournSway;   // 真ん中の写真の頭の振れ: x = 大きさ・y = 振れの真ん中のずれ
            float _MrpMournN;       // 並んでいる人数 (0 = 誰でもない人を描く)
            #define SKIN_UV 0.01   // 肌の地図の座標は 100 倍で書き出してある

            #define UV_FLAG 32.0
            #define U_PERIOD 105.4
            #define PANEL_W 3.4
            #define PANEL_H 2.1
            #define TILE 0.62
            #define BELT_L 1.7     // 装甲帯の板の長さ (外板の板の半分・一周 62 枚)
            #define BELT_C 2.4     // 装甲帯の段の高さ (船体の帯の壁では、段の継ぎ目が窓のすぐ下とすぐ上に来る)
            #define STRAP 0.13     // 段の継ぎ目を押さえる帯金の幅の半分
            #define BOLT 0.425     // 帯金のボルトの間隔 (一周 248 本)

            struct appdata { float4 vertex : POSITION; float4 normal : NORMAL; fixed4 color : COLOR; float4 smooth : TEXCOORD1; float2 uv : TEXCOORD2; float4 c0 : TEXCOORD3; float4 c1 : TEXCOORD4; float4 c2 : TEXCOORD5; };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 n : TEXCOORD0;      // xyz = 世界の法線・w = 材質の番号
                float3 wp : TEXCOORD1;
                float3 lp : TEXCOORD2;     // 形の座標 (部品が動く前)
                float3 ln : TEXCOORD3;     // 形の座標の法線
                float2 uv : TEXCOORD4;     // 書き出した模様の座標 (形の単位)
                float3 cq : TEXCOORD5;     // 棺の向きの座標 (頭の向き・横・蓋の向き / 大きさ・動く前)。棺でなければ 0
                float3 cn : TEXCOORD6;     // 棺の向きで見た形の座標の法線
                fixed4 color : COLOR;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.lp = v.vertex.xyz;
                o.ln = v.normal.xyz;
                float3 dummy = v.smooth.xyz, nrm = v.normal.xyz;
                // 船体 (部品の番号 0) だけをへこませる。模様は lp (へこむ前) に貼るので、塗装は板と一緒に曲がる
                if (abs(v.smooth.w) < 0.004) v.vertex.xyz += DentDisp(v.vertex.xyz);
                v.vertex.xyz = Flutter(v.vertex.xyz, v.normal, v.uv);
                if (_Cloth.x > 0) ClothSway(v.vertex.xyz, nrm, dummy);
                ApplyCoffin(v.smooth.w, v.uv, v.normal, v.c0, v.c1, v.c2, v.vertex.xyz, nrm, dummy);
                if (_Mirage > 0) v.vertex.xyz = MirageWarp(v.vertex.xyz, _Time.y, 2.6 * _Mirage, 0.0);
                ApplyPart(v.smooth.w, v.vertex, nrm, dummy);
                BloomBend(v.vertex.xyz, nrm, dummy);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.n = float4(UnityObjectToWorldNormal(nrm), floor(v.normal.w * 127.0 + 0.5));
                o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.color = v.color;
                o.uv = v.uv * 128.0;
                o.cq = 0; o.cn = 0;
                if (IsCoffin(v.smooth.w))
                {
                    float3 clx, cnn, cwy;
                    CoffinFrame(v.c1, v.c2, clx, cnn, cwy);
                    float3 q = (o.lp - v.c0.xyz) / v.c0.w;
                    o.cq = float3(dot(q, clx), dot(q, cwy), dot(q, cnn));
                    o.cn = float3(dot(o.ln, clx), dot(o.ln, cwy), dot(o.ln, cnn));
                }
                return o;
            }

            float Hash12(float2 p)
            {
                float3 q = frac(p.xyx * 0.1031);
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            float3 Hash33(float3 p)
            {
                p = frac(p * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.xxy + p.yxx) * p.zyx);
            }

            // 滑らかな乱れ (3 成分・0..1)
            float3 Noise3(float3 p)
            {
                float3 i = floor(p), f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float3 a = lerp(Hash33(i), Hash33(i + float3(1, 0, 0)), f.x);
                float3 b = lerp(Hash33(i + float3(0, 1, 0)), Hash33(i + float3(1, 1, 0)), f.x);
                float3 c = lerp(Hash33(i + float3(0, 0, 1)), Hash33(i + float3(1, 0, 1)), f.x);
                float3 d = lerp(Hash33(i + float3(0, 1, 1)), Hash33(i + float3(1, 1, 1)), f.x);
                return lerp(lerp(a, b, f.y), lerp(c, d, f.y), f.z);
            }

            // 一周 U_PERIOD の座標で、横の番号を一周の個数 n で折り返す (戻った所で同じ番号になる)
            float2 WrapId(float2 id, float n) { return float2(id.x - n * floor(id.x / n), id.y); }

            // 升目の線 (uv の整数の所に幅 w の線)。fw = uv の 1 画素あたりの変化 (ずらした座標は飛ぶので、ずらす前の座標で測って渡す)。
            // 線が 1 画素より細くなると、線が占める面積の割合 (平均の濃さ) へ寄せる
            float GridLineFw(float2 uv, float2 w, float2 fw)
            {
                float2 d = abs(frac(uv + 0.5) - 0.5);
                float2 on = step(1e-4, w);
                float2 m = (1.0 - smoothstep(w, w + fw * 1.5, d)) * on;
                float2 ww = max(w, 1e-4);
                m = lerp(m, min(2.0 * w, 1.0) * on, smoothstep(ww, ww * 4.0, fw));
                return 1.0 - (1.0 - m.x) * (1.0 - m.y);
            }

            float GridLine(float2 uv, float2 w)
            {
                return GridLineFw(uv, w, max(fwidth(uv), 1e-5));
            }

            // 外板: 段ごとに継ぎ目の位置が違う板・板ごとの明るさの差・まれに点検口の枠。
            // 返り値 x = 明るさの掛け算・y = 継ぎ目の濃さ・z = 継ぎ目の下の縁の明るさ (彫った線の片側が光る)
            float3 Panels(float2 p, float2 size)
            {
                float2 uv0 = p / size;
                float2 fw = max(fwidth(uv0), 1e-5);
                float row = floor(uv0.y);
                float2 uv = float2(uv0.x + Hash12(float2(row, 3.7)), uv0.y);
                float h = Hash12(WrapId(floor(uv), U_PERIOD / PANEL_W));
                float2 w = float2(0.012, 0.02);
                float seam = GridLineFw(uv, w, fw);
                float fade = 1.0 - smoothstep(0.12, 0.3, max(fw.x, fw.y));
                // 横の継ぎ目の下側に細い光る縁 (細くなったら面積の割合へ)
                float dy = frac(uv.y + 0.5) - 0.5;
                float lip = 1.0 - smoothstep(w.y * 1.6, w.y * 1.6 + fw.y * 1.5, abs(dy - w.y * 2.4));
                lip = lerp(lip, w.y * 3.2, smoothstep(w.y * 1.6, w.y * 6.4, fw.y));
                float hatch = 0;
                if (h > 0.93)
                {
                    float2 f = frac(uv) - 0.5;
                    float2 hs = float2(0.16, 0.2);
                    float2 e = abs(abs(f) - hs);
                    float2 inside = step(abs(f), hs + 0.01);
                    float2 m = (1.0 - smoothstep(0.008, 0.008 + fw * 1.5, e)) * inside.yx;
                    hatch = max(m.x, m.y) * (1.0 - smoothstep(0.06, 0.15, max(fw.x, fw.y)));
                }
                // 板の濃淡は、板が数画素より小さくなってから平均 (1) へ
                float plateFade = 1.0 - smoothstep(0.15, 0.4, max(fw.x, fw.y));
                return float3(1.0 + (h - 0.5) * 0.06 * plateFade, max(seam, hatch * 0.7), lip);
            }

            // 外板の凹凸の高さ (形の単位)。板の並びは Panels と同じ。板は縁を面取りして少し盛り上がり、1 枚ずつ傾きが違う。
            // 縁の内側にリベットが並び、半分ほどの板には小さな箱の出っ張りが乗る
            float PanelH(float2 p, float2 size)
            {
                float2 uv0 = p / size;
                float2 uv = float2(uv0.x + Hash12(float2(floor(uv0.y), 3.7)), uv0.y);
                float2 id = WrapId(floor(uv), U_PERIOD / PANEL_W), f = frac(uv);
                float h1 = Hash12(id), h2 = Hash12(id + 19.1), h3 = Hash12(id + 41.7);
                float2 fe = min(f, 1.0 - f) * size;
                float e = min(fe.x, fe.y);
                float plate = smoothstep(0.0, 0.1, e);
                float hgt = plate * (0.02 + 0.03 * h1 + dot(f - 0.5, float2(h2, h3) - 0.5) * 0.07);
                float along = fe.x < fe.y ? uv.y * size.y : uv.x * size.x;
                const float rs = PANEL_W / 11.0;   // リベットの間隔 (板の幅も一周も割り切る)
                float rv = length(float2((frac(along / rs) - 0.5) * rs, e - 0.09));
                hgt += (1.0 - smoothstep(0.018, 0.032, rv)) * 0.012;
                if (h1 > 0.5 && e > 0.18)
                {
                    float2 g = float2(6.0, 3.0);
                    float2 sf = f * g;
                    float hs = Hash12(floor(sf) + id * 13.1);
                    float2 ce = min(frac(sf), 1.0 - frac(sf)) * size / g;
                    if (hs > 0.45) hgt += smoothstep(0.04, 0.07, min(ce.x, ce.y)) * (0.012 + 0.03 * hs);
                }
                return hgt;
            }

            // 耐熱タイルの凹凸: 目地で下がり、1 枚ずつ少し浮き沈みと傾きがある
            float TileH(float2 p)
            {
                float2 uv = p / TILE;
                float2 id = WrapId(floor(uv), U_PERIOD / TILE), f = frac(uv);
                float h1 = Hash12(id + 7.0), h2 = Hash12(id + 23.3), h3 = Hash12(id + 51.9);
                float2 fe = min(f, 1.0 - f) * TILE;
                float plate = smoothstep(0.0, 0.05, min(fe.x, fe.y));
                return plate * (0.012 + 0.014 * h1 + dot(f - 0.5, float2(h2, h3) - 0.5) * 0.03);
            }

            // 装甲帯の板: 段ごとに半枚ずらす。xy = 板の番号 (一周で折り返し済み)・zw = 板の中の位置 (0..1)・
            // 段の継ぎ目からの縦の距離は BeltSeam で
            float4 BeltCell(float2 p)
            {
                float2 uv = p / float2(BELT_L, BELT_C);
                uv.x += frac(floor(uv.y) * 0.5);
                return float4(WrapId(floor(uv), U_PERIOD / BELT_L), frac(uv));
            }

            float BeltSeam(float y) { return (frac(y / BELT_C + 0.5) - 0.5) * BELT_C; }

            // 装甲帯の凹凸の高さ (形の単位): 板は縁を面取りして浮き、1 枚ずつ少し傾く。
            // 段の継ぎ目の上に厚い帯金がかぶさり、その上下の縁寄りにボルトが互い違いに 2 列並ぶ
            float ArmorH(float2 p)
            {
                float4 c = BeltCell(p);
                float2 fe = min(c.zw, 1.0 - c.zw) * float2(BELT_L, BELT_C);
                float h1 = Hash12(c.xy + 3.1), h2 = Hash12(c.xy + 17.7);
                float hgt = smoothstep(0.0, 0.05, min(fe.x, fe.y)) * (0.025 + 0.01 * h1 + (c.z - 0.5) * (h2 - 0.5) * 0.03);
                float dv = BeltSeam(p.y);
                float se = STRAP - abs(dv);
                if (se > -0.01)
                {
                    float strap = 0.05 + smoothstep(-0.01, 0.025, se) * 0.03;
                    float bx = (frac(p.x / BOLT + (dv > 0.0 ? 0.5 : 0.0)) - 0.5) * BOLT;
                    float rb = length(float2(bx, abs(dv) - 0.07)) / 0.03;
                    strap += sqrt(saturate(1.0 - rb * rb)) * 0.016;
                    hgt = se > 0.0 ? strap : max(hgt, strap * saturate(1.0 + se / 0.01));
                }
                return hgt;
            }

            half4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.n.xyz);
                float3 l = normalize(_MrpFltLight.xyz);
                float3 vdir = normalize(_WorldSpaceCameraPos - i.wp);
                float mat = i.n.w;
                bool baked = mat > UV_FLAG - 0.5;
                if (baked) mat -= UV_FLAG;
                float3 base = i.color.rgb;
                float3 lp = i.lp;
                // 幕の縞 (幅 170) が遠くで画素より細かくなる所は、白と黒の間の色へ寄せる (細い縞が画面の上でちらつかない)
                if (_Cloth.x > 0) base = lerp(base, float3(0.47, 0.47, 0.46), smoothstep(0.3, 0.7, fwidth(lp.x) / 170.0));
                // 模様を貼る向き: 上か下を向いた面は真上から、横を向いた面は船の周りを巻く円筒で
                // (前後と左右の軸で貼り分けると、丸い角で向きが何度も切り替わって格子が乱れる)。継ぎ目は切り替わる所で途切れる
                // 船体の丸い肩は書き出した座標 (縁に沿って巻く) で貼る
                bool topProj = abs(i.ln.y) >= 0.55 * length(i.ln);
                float2 uvp = baked ? i.uv : (topProj ? lp.xz : float2(atan2(lp.x, lp.z) * 14.0, lp.y));
                // 模様の座標の 2 本の向き (形の座標の面の上での u と v の勾配・凹凸の法線を作る)。
                // 画面の上の微分から出すので、どの貼り方でも面に乗った向きになる (2x2 画素ごとに一定)
                float3 dp1 = ddx(lp), dp2 = ddy(lp);
                float2 du1 = ddx(uvp), du2 = ddy(uvp);
                float3 nl = normalize(i.ln);
                float3 c2 = cross(dp2, nl), c1 = cross(nl, dp1);
                float det = dot(dp1, c2);
                float3 tu = 0, tv = 0;
                if (abs(det) > 1e-12)
                {
                    tu = (c2 * du1.x + c1 * du2.x) / det;
                    tv = (c2 * du1.y + c1 * du2.y) / det;
                }
                // 凹凸は寄った時だけ (1 画素が形の 0.05 より大きくなると消える = 遠目はつるつる)
                float2 fwp = fwidth(uvp);
                float near = 1.0 - smoothstep(0.015, 0.05, max(fwp.x, fwp.y));
                // 板ごとの傾きは板が数画素になるまで残す (1 画素が形の 0.2〜0.6)
                float tiltAmt = 1.0 - smoothstep(0.2, 0.6, max(fwp.x, fwp.y));
                // 見分けられなくなった凹凸の分だけ表面を粗く扱う (0 = 凹凸を描いている・1 = 平均だけ)
                float rough = 1.0 - near;
                // 壁で潰れた所は法線を壁の面の向きへ倒し、しわの傾きを足す
                float dentStress = 0.0, dentFold = 0.0;
                if (_DentBase >= 0.0)
                {
                    float3 nlD = DentNormal(lp, nl, dentStress, dentFold);
                    float3 dn = mul((float3x3)unity_ObjectToWorld, nlD - nl);
                    n = normalize(n + dn / max(length(unity_ObjectToWorld._m00_m10_m20), 1e-4));
                }
                float3 ns = n;   // 照りに使う法線 (しわは照りにだけ強く効かせる)
                float3 n0 = n;   // 凹凸を足す前の法線 (縁の照り返しと浅い角度の映り込み。凹凸の急な斜面に線が出ないように)
                float specAmt = 0.0, specLo = 0.955, specHi = 0.975, metal = 0.0, seamDark = 0.0, gloss = 0.0;
                float aniso = 0.0;   // 縦のヘアラインの照り (横に長く伸びる) の強さ
                float sss = 0.0;     // 陰の側に透ける血の色 (肉・花びら)
                float nap = 0.0;     // 布の毛羽の浅い角度の光 (棺掛けの地)
                float eyeGlow = 0.0; // 目の虹彩の光 (陰に関係なく見える)
                float starGlow = 0.0; // 喉の星空 (光を受けず自ら光る)
                float slick = 0.0;   // 粘液の膜の照り (化物の肉・花びら・目。なめらかな広い照り + 鋭い照り + 浅い角度の映り込み)
                float pearlGlint = 0.0; // 真珠層の花びらの細かい照り返しの粒
                float veinLight = 0.0;  // 花びらの筋を上る淡い光
                // 焼いた肌 (材質 20): 細かく作った形から焼いた地図で、しわ・血の溜まり・薄さを面に乗せる。
                // 面に沿った 2 本の向きは画面の上の微分から出す (部品が回っても面に乗ったまま・裏の面でも向きが合う)
                bool skin = mat > 19.5 && mat < 20.5;
                float skinThin = 0.0, skinAo = 1.0;
                float2 suv = i.uv * SKIN_UV;
                float2 sdx = ddx(suv), sdy = ddy(suv);
                float3 wdx = ddx(i.wp), wdy = ddy(i.wp);

                if (mat < 0.5) { }
                else if (skin)
                {
                    half4 ta = tex2Dgrad(_BossTex, suv, sdx, sdy);
                    half4 tn = tex2Dgrad(_BossNrm, suv, sdx, sdy);
                    base = ta.rgb * i.color.rgb * 1.12;
                    float3 p2 = cross(wdy, n), p1 = cross(n, wdx);
                    float3 tw = p2 * sdx.x + p1 * sdy.x;
                    float3 bw = p2 * sdx.y + p1 * sdy.y;
                    float inv = rsqrt(max(max(dot(tw, tw), dot(bw, bw)), 1e-20));
                    float2 nxy = tn.rg * 2.0 - 1.0;
                    n = normalize(n + (tw * nxy.x + bw * nxy.y) * inv * 2.1);
                    ns = n;
                    skinAo = tn.a;
                    skinThin = 1.0 - ta.a;
                    slick = tn.b * 1.15;
                    sss = 1.0;
                }
                else if (mat < 1.5)
                {
                    // 外板: 板の明るさ・継ぎ目・ごく低い周波数のくすみ
                    float3 pn = Panels(uvp, float2(PANEL_W, PANEL_H));
                    float grime = Noise3(lp * 0.18).x;
                    base *= pn.x * (0.95 + grime * 0.1) * (1.0 + pn.z * 0.12);
                    seamDark = pn.y * 0.2;
                    if (tiltAmt > 0.0)
                    {
                        // 板の傾き (板の中で一定なので高さの関数を呼ばずに出す・PanelH の傾きの項と同じ)
                        float2 uv0 = uvp / float2(PANEL_W, PANEL_H);
                        float2 pid = WrapId(floor(float2(uv0.x + Hash12(float2(floor(uv0.y), 3.7)), uv0.y)), U_PERIOD / PANEL_W);
                        float2 gr = (float2(Hash12(pid + 19.1), Hash12(pid + 41.7)) - 0.5) * 0.07 / float2(PANEL_W, PANEL_H);
                        if (near > 0.0)
                        {
                            const float eps = 0.012;
                            float h0 = PanelH(uvp, float2(PANEL_W, PANEL_H));
                            float2 grF = float2(PanelH(uvp + float2(eps, 0), float2(PANEL_W, PANEL_H)) - h0, PanelH(uvp + float2(0, eps), float2(PANEL_W, PANEL_H)) - h0) / eps;
                            gr = lerp(gr, grF, near);
                        }
                        float3 dn = mul((float3x3)unity_ObjectToWorld, -(gr.x * tu + gr.y * tv) * tiltAmt);
                        n = normalize(n + dn);
                        // 塗装の細かいざらつき (寄った時だけ見える)。照りにだけ効かせる (陰の段を揺らすと斑の迷彩になる)
                        float3 grain = (Noise3(lp * 9.0) - 0.5) * 0.12 * near;
                        ns = normalize(n + mul((float3x3)unity_ObjectToWorld, grain));
                    }
                    gloss = 1.0;
                }
                else if (mat < 2.5)
                {
                    // 細かい塗装 (帯・小さな部品): くすみと細い照りだけ
                    float grime = Noise3(lp * 0.25).x;
                    base *= 0.96 + grime * 0.08;
                    specAmt = 0.12; specLo = 0.97; specHi = 0.985;
                }
                else if (mat < 3.5)
                {
                    // 耐熱タイル: 小さな四角・タイルごとの濃淡・目地
                    float2 uv = uvp / TILE;
                    float h = Hash12(WrapId(floor(uv), U_PERIOD / TILE) + 7.0);
                    float2 tfw = fwidth(uv);
                    // 1 枚ずつの濃淡はタイルが数画素より小さくなると平均 (0.98) へ・目地は線の面積の割合の暗さへ
                    float tFar = 1.0 - smoothstep(0.15, 0.4, max(tfw.x, tfw.y));
                    base *= lerp(0.98, 0.86 + h * 0.26 - step(0.94, h) * 0.18, tFar);
                    seamDark = GridLine(uv, float2(0.035, 0.035)) * 0.45;
                    if (near > 0.0)
                    {
                        const float eps = 0.01;
                        float h0 = TileH(uvp);
                        float2 gr = float2(TileH(uvp + float2(eps, 0)) - h0, TileH(uvp + float2(0, eps)) - h0) / eps;
                        n = normalize(n + mul((float3x3)unity_ObjectToWorld, -(gr.x * tu + gr.y * tv)) * near);
                        ns = n;
                    }
                }
                else if (mat < 4.5)
                {
                    // 放熱板: 前後に走る細い筋
                    float rib = GridLine(float2(uvp.x / (U_PERIOD / 330.0), 0.5), float2(0.09, 0.0));
                    base *= 1.0 - rib * 0.1;
                    specAmt = 0.25; specLo = 0.9; specHi = 0.95;
                    metal = 0.25;
                }
                else if (mat < 5.5)
                {
                    // 金色の断熱材: しわで法線を揺らし、細かい照りを散らす (遠くでは揺れを弱めてちらつかせない)
                    float3 q = lp * 5.5;
                    float fade = 1.0 - smoothstep(0.15, 0.45, length(fwidth(q)));
                    float3 wr = (Noise3(q) - 0.5) * 2.0 + (Noise3(q * 2.7 + 11.0) - 0.5) * 1.1;
                    float3 ww = mul((float3x3)unity_ObjectToWorld, wr) * fade;
                    ns = normalize(n + ww * 0.6);
                    n = normalize(n + ww * 0.15);
                    base *= 0.92 + wr.x * 0.08 * fade;
                    specAmt = 0.55; specLo = 0.86; specHi = 0.93;
                    metal = 0.5;
                }
                else if (mat < 6.5)
                {
                    // 太陽電池: 小さな升 (銀の線) と 4 升ごとの太い区切り
                    float2 uv = uvp / 0.42;
                    float cell = GridLine(uv, float2(0.04, 0.04));
                    float panel = GridLine(uv * 0.25, float2(0.02, 0.02));
                    base = lerp(base, float3(0.62, 0.66, 0.74), cell * 0.55);
                    base = lerp(base, float3(0.75, 0.62, 0.32), panel * 0.8);
                    specAmt = 0.45; specLo = 0.93; specHi = 0.97;
                    metal = 0.35;
                }
                else if (mat < 7.5)
                {
                    // 金属: 細い照り・映り込み
                    specAmt = 0.5; specLo = 0.965; specHi = 0.985;
                    metal = 0.8;
                }
                else if (mat > 16.5 && mat < 18.5)
                {
                    // 棺 (模様の座標 x = 棺の番号・y = 部分 × 2 + 布): 棺の向きの座標 (長さ ±60・幅 ±19・高さ ±14 + 蓋) で描く。
                    // 17 = 桐の白木: 板ごとに色の違う矧ぎ板 (銀白〜淡い飴色)・長さの向きに流れる柾目の濃淡の筋と細い年輪の線・
                    //   板の継ぎ目・蓋の張り出しの下の陰と台輪との境の暗がり・下ほど付く薄いくすみ・頭の側の小窓の観音開きの扉と摘み。
                    //   塗らない白木なので照りは広く弱い絹のような光だけ。
                    // 18 = 金襴の棺掛け: 紫の地に金の丸紋・金糸の綾の筋・裾と端の金の縁取り・浅い角度で光る布の毛羽
                    float qa = i.cq.x, qb = i.cq.y, qc = i.cq.z;
                    float3 lnn = normalize(i.cn + 1e-5);
                    const float3 clx = float3(1, 0, 0), cwy = float3(0, 1, 0), cn = float3(0, 0, 1);
                    float fw = max(fwidth(qa) + fwidth(qb) + fwidth(qc), 1e-4);
                    float cid = floor(i.uv.x + 0.5);
                    float sub = floor(floor(i.uv.y + 0.5) / 2.0 + 0.01);
                    bool side = abs(dot(lnn, cn)) < 0.5;
                    if (mat < 17.5)
                    {
                        float endGrain = smoothstep(0.6, 0.85, abs(dot(lnn, clx)));
                        float across = abs(dot(lnn, cn)) > 0.6 ? qb : qc + qb * 0.15;
                        // 矧ぎ板: 幅 9.5 の板ごとに色を変える (遠くからも板の並びが読める大きさ)
                        float bid = floor(across / 9.5 + 0.5);
                        float hb = Hash12(float2(bid + cid * 7.13, sub * 3.1 + 1.7));
                        base *= lerp(float3(1.04, 1.03, 1.0), float3(0.93, 0.88, 0.8), hb * hb);
                        float fade = 1.0 - smoothstep(0.25, 0.9, fw * 1.7);
                        float midFade = 1.0 - smoothstep(1.5, 5.0, fw);
                        // 柾目の濃淡の筋 (幅 1〜3 の帯が長さの向きに流れて少しずつ揺らぐ・中くらいの距離まで残る)
                        float streak = Noise3(float3(qa * 0.012 + bid * 1.7, across * 0.42 + bid * 3.1, cid * 0.37)).x;
                        base *= 1.0 - (streak - 0.5) * 0.16 * midFade * (1.0 - endGrain);
                        // 年輪の細い線 (夏の柔らかい層と冬の締まった線)・間隔が不揃いに揺らぐ
                        float g = across * 1.7 + sin(qa * 0.045 + across * 0.3) * 0.9 + (Noise3(float3(qa * 0.02, across * 0.4, bid)).x - 0.5) * 1.6;
                        float grainL = 1.0 - smoothstep(0.0, 0.18 + fw * 1.7, abs(frac(g) - 0.5) * 2.0 - 0.78);
                        // 板の継ぎ目 (細い暗い溝・遠くでは面積の割合の暗さ)
                        float sd = abs(frac(across / 9.5 + 0.5) - 0.5) * 9.5;
                        float seam = 1.0 - smoothstep(0.08, 0.08 + fw * 1.2, sd);
                        seam = lerp(seam, 0.03, smoothstep(0.3, 1.2, fw));
                        base *= 1.0 - (grainL * 0.09 * fade + seam * 0.35) * (1.0 - endGrain);
                        // 木口: 年輪の細かい輪と、切り口の暗さ
                        float ring = 1.0 - smoothstep(0.0, 0.2 + fw * 2.0, abs(frac(length(float2(qb, qc) - float2(9.0, -30.0)) * 0.8) - 0.5) * 2.0 - 0.7);
                        base *= lerp(1.0, 0.82 - ring * 0.07 * fade, endGrain);
                        // 箱の稜: 削って丸めた角が光を受けて明るい細い線になる (箱ごとの寸法は形の作りと同じ)。
                        // 蓋の下の板の上面は、上の板との段の際が暗い
                        float2 hab = sub < 0.5 ? (qc < -11.6 ? float2(62.5, 21.0) : float2(60.0, 19.0))
                                               : (qc < 16.6 ? float2(63.0, 21.5) : (qc < 18.85 ? float2(60.5, 19.0) : float2(12.0, 9.0)));
                        float2 zr = sub < 0.5 ? (qc < -11.6 ? float2(-14.0, -11.6) : float2(-11.6, 14.0))
                                              : (qc < 16.6 ? float2(14.0, 16.6) : (qc < 18.85 ? float2(16.6, 18.8) : float2(18.8, 19.4)));
                        float qa2 = qc > 18.85 ? qa - 36.0 : qa;
                        float3 ed = float3(hab.x - abs(qa2), hab.y - abs(qb), min(qc - zr.x, zr.y - qc));
                        float3 an = abs(lnn);
                        float edge = an.x > 0.6 ? min(ed.y, ed.z) : (an.y > 0.6 ? min(ed.x, ed.z) : min(ed.x, ed.y));
                        float bev = (1.0 - smoothstep(0.15, 0.55 + fw, edge)) * (1.0 - smoothstep(0.6, 2.0, fw));
                        base *= 1.0 + 0.22 * bev;
                        if (sub > 0.5 && qc < 16.6 && an.z > 0.6)
                        {
                            float ds = max(abs(qb) - 19.0, abs(qa) - 60.5);
                            base *= 1.0 - 0.4 * (1.0 - smoothstep(0.0, 1.6, ds)) * step(0.0, ds);
                        }
                        if (sub < 0.5 && side)
                        {
                            // 身の横: 蓋の張り出しの下は光が回らず暗い・台輪との境に溜まる暗がり・下ほど手垢と埃で薄くくすむ
                            float under = smoothstep(9.0, 13.8, qc);
                            float foot = 1.0 - smoothstep(-11.6, -9.0, qc);
                            base *= (1.0 - 0.45 * under) * (1.0 - 0.3 * foot * step(-11.7, qc)) * (1.0 - 0.1 * saturate(-qc / 14.0));
                        }
                        if (sub > 0.5 && !side)
                        {
                            // 頭の側の小窓: 一段高い板を真ん中で割る観音開きの扉・扉ごとの縁の線・真ん中の小さな摘み
                            float wa = qa - 36.0;
                            float inWin = step(abs(wa), 12.0) * step(abs(qb), 9.0) * step(18.7, qc);
                            float split = 1.0 - smoothstep(0.12, 0.12 + fw * 1.2, abs(qb));
                            float rim = 1.0 - smoothstep(0.1, 0.1 + fw * 1.2, min(12.0 - abs(wa), 9.0 - abs(qb)) - 1.0);
                            float knob = 1.0 - smoothstep(0.7, 0.7 + fw, length(float2(wa, abs(qb) - 1.4)));
                            float wf = 1.0 - smoothstep(0.4, 1.5, fw);
                            base *= 1.0 - inWin * (split * 0.5 + rim * 0.25) * wf;
                            base = lerp(base, float3(0.16, 0.13, 0.1), inWin * knob * wf);
                            metal = inWin * knob * wf * 0.8;
                        }
                        specAmt = 0.05; specLo = 0.93; specHi = 0.99;
                        gloss = 0.28 * (1.0 - endGrain * 0.7);
                    }
                    else
                    {
                        // 布の上の座標: 面の向きに沿った 2 本 (足の端の垂れ = 横 × 高さ・両脇 = 長さ × 高さ・上 = 長さ × 横)。
                        // 1 本の座標に 2 つの向きを混ぜると、丸紋が斜めの縞に潰れる
                        float2 cp = abs(dot(lnn, clx)) > 0.6 ? float2(qb, qc) : (abs(dot(lnn, cwy)) > 0.6 ? float2(qa, qc) : float2(qa, qb));
                        float2 cell = cp / 11.0;
                        float2 f = frac(cell + float2(floor(cell.y) * 0.5, 0.0)) - 0.5;
                        float rd = length(f) * 11.0;
                        float fwc = fw * 1.2;
                        float ang = atan2(f.y, f.x);
                        float ringM = 1.0 - smoothstep(0.0, 0.35 + fwc, abs(rd - 3.6) - 0.45);
                        // 十六の花びらの菊 (細い花びらの間に地が見える)
                        float petal = 1.0 - smoothstep(0.0, 0.35 + fwc, rd - (1.6 + 0.55 * abs(cos(ang * 8.0))));
                        float gold = saturate(ringM + petal * (0.55 + 0.45 * smoothstep(0.2, 0.9, abs(cos(ang * 8.0)))));
                        // 裾と端の金の縁取り (幅 3・中に細い地の線が 2 本)
                        // 縁までの距離: 垂れの裾 (高さ -13)・頭の側の端 (長さ 21・足の端の垂れには無い)
                        float bd = min(qc + 13.0, abs(dot(lnn, clx)) > 0.6 ? 1e3 : 21.0 - qa);
                        float border = 1.0 - smoothstep(3.0, 3.0 + fwc, bd);
                        float bline = (1.0 - smoothstep(0.15, 0.15 + fwc, abs(bd - 0.9))) + (1.0 - smoothstep(0.15, 0.15 + fwc, abs(bd - 2.1)));
                        gold = max(gold, border * (1.0 - 0.8 * saturate(bline)));
                        // 細くて見分けられない距離では、金の面積の割合で混ぜる
                        gold = lerp(gold, lerp(0.3, 0.75, border), smoothstep(0.3, 1.2, fwc));
                        // 金糸の綾 (斜めに走る細い畝)・地の織りの細かい筋
                        float twill = 0.9 + 0.1 * sin((cp.x + cp.y) * 6.0) * (1.0 - smoothstep(0.1, 0.4, fwc));
                        float weave = 0.94 + 0.06 * sin(cp.x * 9.0) * sin(cp.y * 9.0) * (1.0 - smoothstep(0.1, 0.4, fwc));
                        base = lerp(base * weave, float3(0.74, 0.56, 0.24) * twill, gold * 0.85);
                        specAmt = gold * 0.5; specLo = 0.95; specHi = 0.985;
                        metal = gold * 0.5;
                        // 布の毛羽: 浅い角度で地の色が明るく光る (照らし方で足す)
                        nap = 1.0 - gold;
                    }
                }
                else if (mat > 18.5 && mat < 19.5)
                {
                    // 19 = 褪せた遺影の写真 (模様の座標 x = 横 -1..1 + 4 × 写真の番号・y = 下 0 → 上 1)。
                    // 写す人が渡されていれば、番号ごとにその中の 1 人の写真を使う (番号 0 = 真ん中の大きな遺影 = 先頭の人)。
                    // いなければ誰でもない人の上半身 (髪・顔の陰影・襟元・黒い服) が色の抜けた写真の中でにじむ。目鼻ははっきり描かない。
                    // にじみの幅は画面の 1 画素の大きさより狭くしない (遠目でちらつかない)
                    float sd = floor((uvp.x + 2.0) / 4.0);
                    float x = uvp.x - 4.0 * sd, y = uvp.y;
                    float h1 = Hash12(float2(sd, 3.7)), h2 = Hash12(float2(sd, 8.1)), h3 = Hash12(float2(sd, 1.3));
                    float g = 0.74 + 0.1 * y - 0.18 * dot(float2(x, y - 0.5), float2(x, y - 0.5));
                    float grain = (Noise3(float3(uvp * 60.0, sd)).x - 0.5) * 0.1 * near;
                    float scratch = (1.0 - smoothstep(0.0, 0.03, abs(frac(x * 3.1 + y * 0.7 + h1 * 5.0) - 0.5))) * step(0.75, Noise3(float3(x * 2.0, y * 9.0, sd)).y) * near;
                    if (_MrpMournN > 0.5)
                    {
                        // 番号 0 は並びの先頭の人だけ。残りの写真は 2 人目からに割り振る (1 人しかいなければその人)
                        float who = sd < 0.5 || _MrpMournN < 1.5 ? 0.0 : 1.0 + floor(fmod(sd - 1.0, _MrpMournN - 1.0) + 0.5);
                        // 写真ごとに寄りと位置を少し変える (同じ人の写真が並んでも焼き増しに見えない)。真ん中は変えない
                        float vary = step(0.5, sd);
                        float zoom = 1.0 - 0.16 * h2 * vary;
                        float2 pp = float2(0.5 + (x + (h1 - 0.5) * 0.12 * vary) * 0.5 * zoom, 0.5 + (y - 0.5) * zoom + (h3 - 0.5) * 0.04 * vary);
                        float2 mk = float2(0.5 * zoom / _MrpMournN, zoom);
                        float2 d1 = du1 * mk, d2 = du2 * mk;
                        // 長い露光の間に頭だけが振れた写真: 小さい写真の 3 枚に 1 枚ほどと、化物が技を出した時の真ん中の写真。胸から下は止まっている
                        float sway = lerp(_MrpMournSway.x, step(0.64, h2) * (0.45 + 0.4 * h3), vary) * smoothstep(0.05, 0.4, pp.y);
                        float ph = 0.0;
                        if (sway > 0.01)
                        {
                            // 露光の長さの中で、振れの両端と途中の 2 か所に少し長く留まる (頭が何重にも見える)
                            float ws = 0.0;
                            d1.x += sway * 0.02 / _MrpMournN;
                            float jit = Hash12(uvp * 411.0) - 0.5;
                            for (int k = 0; k < 14; k++)
                            {
                                float t = (k + 0.5 + jit) / 7.0 - 1.0;
                                float w = 0.35 + 0.65 * abs(t * t * t) + 1.4 * exp(-pow((t + 0.62) * 9.0, 2.0)) + 1.0 * exp(-pow((t - 0.45) * 9.0, 2.0));
                                float2 q = float2(clamp(pp.x + (t + _MrpMournSway.y * (1.0 - vary)) * sway * 0.105, 0.01, 0.99), pp.y - abs(t) * sway * 0.02);
                                ph += w * tex2Dgrad(_MrpMournTex, float2((who + q.x) / _MrpMournN, q.y), d1, d2).r;
                                ws += w;
                            }
                            ph /= ws;
                        }
                        else ph = tex2Dgrad(_MrpMournTex, float2((who + clamp(pp.x, 0.01, 0.99)) / _MrpMournN, pp.y), d1, d2).r;
                        // 焼き付け: 明暗を締め、周りを沈ませ、黒を少し浮かせる。しみと粒子と傷
                        ph = lerp(ph, ph * ph * (3.0 - 2.0 * ph), 0.5);
                        ph *= 1.0 - 0.42 * pow(saturate((x * x + (y * 2.0 - 1.0) * (y * 2.0 - 1.0)) * 0.55), 1.4);
                        float stain = smoothstep(0.55, 0.85, Noise3(float3(x * 2.2, y * 2.8, sd + 4.0)).x);
                        float fine = (Noise3(float3(x * 26.0, y * 66.0, sd)).x - 0.5) * 0.07 * near;
                        ph = 0.045 + 1.06 * ph + 0.035 * stain + fine + scratch * 0.2;
                        base *= saturate(ph) * float3(1.0, 0.955, 0.88);
                    }
                    else
                    {
                        float bl = 0.05 + 0.05 * h3 + max(fwidth(x), fwidth(y)) * 1.5;
                        float cx = x - (h1 - 0.5) * 0.12;
                        float hx = cx / (0.26 + 0.05 * h2), hy = (y - 0.6) / (0.2 + 0.03 * h1);
                        float head = 1.0 - smoothstep(1.0 - bl * 3.0, 1.0 + bl * 3.0, length(float2(hx, hy)));
                        float hair = 1.0 - smoothstep(1.0 - bl * 3.0, 1.0 + bl * 3.0, length(float2(hx / 1.13, (hy - 0.16 - 0.1 * h2) / 1.1)));
                        float hairline = smoothstep(0.7 + 0.06 * h2 - bl, 0.7 + 0.06 * h2 + bl, y + abs(cx) * (0.35 + 0.4 * h3));
                        float sw = 0.8 * sqrt(saturate((0.43 - y) / 0.2));
                        float body = (1.0 - smoothstep(sw - bl, sw + bl, abs(cx))) * (1.0 - smoothstep(0.4, 0.46, y));
                        float neck = (1.0 - smoothstep(0.08, 0.08 + bl, abs(cx))) * smoothstep(0.34, 0.38, y) * (1.0 - smoothstep(0.46, 0.5, y));
                        float collar = (1.0 - smoothstep(0.0, bl * 2.0, abs(cx) - (0.42 - y) * 0.55)) * smoothstep(0.18, 0.26, y) * body;
                        float socket = exp(-(pow((abs(cx) - 0.1) / (0.06 + bl), 2.0) + pow((y - 0.62) / (0.035 + bl * 0.5), 2.0)));
                        g = lerp(g, 0.16 + 0.08 * h1, saturate(hair));
                        float facev = 0.72 + 0.12 * (cx / 0.26) * (h2 - 0.5) - 0.24 * socket;
                        g = lerp(g, facev, head * (1.0 - hairline));
                        g = lerp(g, 0.42, neck);
                        g = lerp(g, 0.1 + 0.06 * h3, saturate(body));
                        g = lerp(g, 0.7, collar);
                        // 褪せ・粒子・細かい傷 (寄った時だけ)
                        g = saturate(lerp(g, 0.62, 0.2) + grain + scratch * 0.3);
                        base *= g * float3(1.0, 0.95, 0.86);
                    }
                }
                else if (mat > 9.5 && mat < 10.5)
                {
                    // 装甲帯: 段ごとにずらした厚い板 (縦の継ぎ目)・段の継ぎ目にかぶさる帯金 (縁は塗装が擦れて地の金属が出る)・
                    // 帯金のボルト・縦のヘアライン。線と濃淡は 1 画素より細くなると面積の割合へ寄せる
                    float2 uv0 = uvp / float2(BELT_L, BELT_C);
                    float2 bfw = max(fwidth(uv0), 1e-5);   // ずらす前の座標で測る (段の境で飛ばない)
                    float4 cell = BeltCell(uvp);
                    float h = Hash12(cell.xy + 3.1);
                    float plateFar = 1.0 - smoothstep(0.15, 0.4, max(bfw.x, bfw.y));
                    base *= 1.0 + (h - 0.5) * 0.08 * plateFar;
                    float dv = BeltSeam(uvp.y);
                    float fwv = max(fwp.y, 1e-5);
                    // 帯金の面 (少し明るい・金属寄り)
                    float onStrap = 1.0 - smoothstep(STRAP - fwv * 0.75, STRAP + fwv * 0.75, abs(dv));
                    onStrap = lerp(onStrap, saturate(STRAP * 2.0 / BELT_C), smoothstep(STRAP, STRAP * 4.0, fwv));
                    // 板の縦の継ぎ目 (帯金の下には出ない)
                    float joint = GridLineFw(float2(uv0.x + frac(floor(uv0.y) * 0.5), 0.5), float2(0.006, 0.0), bfw) * (1.0 - onStrap);
                    // 帯金の縁の擦れ (細い明るい線・遠くでは面積の割合)
                    const float wl = 0.014;
                    float edge = 1.0 - smoothstep(wl, wl + fwv * 1.5, abs(abs(dv) - STRAP + wl));
                    edge = lerp(edge, wl * 2.0 * 2.0 / BELT_C, smoothstep(wl, wl * 4.0, fwv));
                    // ボルトの頭 (鋼の灰・寄った時だけ)
                    float bx = (frac(uvp.x / BOLT + (dv > 0.0 ? 0.5 : 0.0)) - 0.5) * BOLT;
                    float bolt = (1.0 - smoothstep(0.024, 0.024 + max(fwp.x, fwv) * 1.5, length(float2(bx, abs(dv) - 0.07)))) * onStrap;
                    bolt *= 1.0 - smoothstep(0.02, 0.06, max(fwp.x, fwv));
                    // 縦のヘアライン (1 本ずつ明るさが違う・線が 1 画素より細くなると平均へ)
                    float hx = uvp.x * 70.0;
                    float hair = (Hash12(float2(floor(hx), floor(uvp.y / BELT_C) + 5.3)) - 0.5) * (1.0 - smoothstep(0.3, 0.9, fwidth(hx)));
                    base *= (1.0 + hair * 0.07) * (1.0 + onStrap * 0.1);
                    base = lerp(base, float3(0.55, 0.6, 0.7), edge * 0.55 + bolt * 0.6);
                    seamDark = joint * 0.5;
                    if (tiltAmt > 0.0)
                    {
                        // 板の傾き (ArmorH の傾きの項と同じ) と、寄った時は面取り・帯金・ボルトの凹凸
                        float2 gr = float2((Hash12(cell.xy + 17.7) - 0.5) * 0.03 / BELT_L, 0.0) * (1.0 - onStrap);
                        if (near > 0.0)
                        {
                            const float eps = 0.008;
                            float h0 = ArmorH(uvp);
                            float2 grF = float2(ArmorH(uvp + float2(eps, 0)) - h0, ArmorH(uvp + float2(0, eps)) - h0) / eps;
                            gr = lerp(gr, grF, near);
                        }
                        n = normalize(n + mul((float3x3)unity_ObjectToWorld, -(gr.x * tu + gr.y * tv) * tiltAmt));
                        ns = n;
                    }
                    metal = 0.3 + onStrap * 0.2;
                    aniso = 1.0 - bolt;
                }
                else if ((mat > 11.5 && mat < 12.5) || (mat > 15.5 && mat < 16.5))
                {
                    // 肉: 大きなまだら → 透ける太い血管 → 細い毛細血管 (細かい物は 1 画素より細くなると平均の色へ)。
                    // しわは照りにだけ強く効かせる (陰の段を揺らすと斑の迷彩になる)
                    float m1 = Noise3(lp * 0.045).x, m2 = Noise3(lp * 0.19 + 7.3).y;
                    base *= 0.88 + 0.14 * m1 + 0.06 * m2;
                    float3 vq = lp * 0.085;
                    float vfw = length(fwidth(vq));
                    float vn = Noise3(vq).x * 0.62 + Noise3(vq * 2.1 + 5.1).y * 0.38;
                    float vw = 0.028;
                    float vein = (1.0 - smoothstep(vw, vw + vfw * 1.5, abs(vn - 0.5)));
                    vein = lerp(vein, vw * 2.0, smoothstep(vw, vw * 4.0, vfw));
                    float3 cq = lp * 0.33;
                    float cfw = length(fwidth(cq));
                    float cn = Noise3(cq + 13.7).z;
                    float cap = (1.0 - smoothstep(0.02, 0.02 + cfw * 1.5, abs(cn - 0.5))) * (1.0 - smoothstep(0.02, 0.08, cfw));
                    // 血管は鼓動に合わせて血を送られて黒ずむ (1 分に約 50 回・脈は根元から先へ流れる)
                    float beat = frac(_Time.y * 0.82 - dot(lp, float3(0.004, 0.003, 0.006)));
                    float pulse = exp(-beat * 9.0) + 0.45 * exp(-abs(beat - 0.2) * 14.0);
                    // 白い花びらの肉では血管は紫でなく赤く透ける
                    float3 veinTint = mat > 15.5 ? float3(0.8, 0.36, 0.34) : float3(0.55, 0.42, 0.62);
                    base = lerp(base, base * veinTint, saturate(vein * 0.35 + cap * 0.3) * (mat > 15.5 ? 0.45 : 1.0));
                    base = lerp(base, float3(0.22, 0.01, 0.04), vein * pulse * 0.4);
                    // 大きなうねり (肉のこぶ) は陰にも効かせ、細かいしわは照りにだけ
                    float3 bq = lp * 0.11;
                    float3 br = (Noise3(bq + 31.0) - 0.5) * 2.0;
                    float3 wq = lp * 0.55;
                    float wf = 1.0 - smoothstep(0.2, 0.6, length(fwidth(wq)));
                    float3 wr = (Noise3(wq) - 0.5) * 2.0 + (Noise3(wq * 2.4 + 3.3) - 0.5);
                    float3 ww = mul((float3x3)unity_ObjectToWorld, wr) * wf;
                    float3 bw = mul((float3x3)unity_ObjectToWorld, br);
                    ns = normalize(n + bw * 0.55 + ww * 0.25);
                    n = normalize(n + bw * 0.15 + ww * 0.05);
                    // 粘液: 垂れた筋 (花びらは根元から先へ・ほかは前後に長い) の所は膜が厚く、地の色が濃く暗く見える
                    float2 dq = baked ? float2(uvp.x * 5.0, uvp.y * 0.05) : float2(lp.x * 0.12 + lp.y * 0.09, lp.z * 0.018);
                    float drip = smoothstep(0.5, 0.75, Noise3(float3(dq, 4.2)).x);
                    float wet = smoothstep(0.35, 0.75, Noise3(lp * 0.06 + 2.0).z);
                    slick = 0.45 + 0.35 * wet + 0.4 * drip;
                    base *= 1.0 - 0.22 * drip;
                    specAmt = 0.0;
                    sss = 0.8;
                    if (mat > 15.5 && baked)
                    {
                        // 花びらの内: 横 u = -1..1・根元 0 → 先 1 の v で、本物の花びらの作りを描く
                        float u = uvp.x, au = abs(u), v = saturate(uvp.y / 64.0);
                        // 色: 血の気の引いた白い肉。根元は血が溜まって赤黒く、先は乾いて薄い象牙色へ抜ける
                        float3 deep = float3(0.3, 0.025, 0.04);
                        float3 tipc = lerp(base, float3(0.9, 0.82, 0.74), 0.4);
                        base = lerp(deep, base, smoothstep(0.03, 0.26, v + (Noise3(lp * 0.07 + 5.0).x - 0.5) * 0.12));
                        base = lerp(base, tipc, smoothstep(0.55, 1.0, v) * (0.6 + 0.4 * au));
                        // 葉脈: 根元から扇に開く太い脈 7 本と、間を枝分かれして先へ向かう細い脈 (1 画素より細くなると平均)
                        float fan = u / (0.18 + 0.82 * v);
                        float ph1 = fan * 3.5 + (Noise3(lp * 0.05 + 3.3).x - 0.5) * 0.5;
                        float f1 = max(fwidth(ph1), 1e-4);
                        float v1 = 1.0 - smoothstep(0.05, 0.05 + f1 * 1.5, abs(frac(ph1) - 0.5) * (1.1 - 0.5 * v));
                        v1 = lerp(v1, 0.1, smoothstep(0.2, 0.6, f1));
                        float ph2 = fan * 11.0 + sin(v * 14.0 + fan * 3.0) * 0.35 + (Noise3(lp * 0.11).y - 0.5) * 0.8;
                        float f2 = max(fwidth(ph2), 1e-4);
                        float v2 = (1.0 - smoothstep(0.06, 0.06 + f2 * 1.5, abs(frac(ph2) - 0.5))) * smoothstep(0.15, 0.5, v);
                        v2 = lerp(v2, 0.08, smoothstep(0.2, 0.6, f2));
                        float3 blood = float3(0.46, 0.05, 0.06);
                        base = lerp(base, blood, saturate(v1 * (0.12 + 0.3 * Noise3(lp * 0.05 + 7.7).z) + v2 * 0.1));
                        // 血の筋: 根元から太い脈に沿って、筋ごとに違う長さまで血が染みて先へ細る (乾いた所は茶に褪せる)
                        float lane = floor(ph1);
                        float reach = 0.22 + 0.55 * Hash12(float2(lane, 5.3));
                        float lw = abs(frac(ph1) - 0.5);
                        // 筋は一部の脈だけ (全部の脈に出すと縞の布に見える)・幅は場所ごとに揺らす
                        float lwid = (0.03 + 0.16 * (1.0 - v / reach)) * (0.5 + Noise3(lp * 0.21 + 6.1).x);
                        float streak = (1.0 - smoothstep(lwid, lwid + f1 + 0.02, lw)) * (1.0 - smoothstep(reach * 0.7, reach, v));
                        streak *= step(0.55, Hash12(float2(lane, 9.1))) * (0.55 + 0.45 * Noise3(lp * 0.16 + 2.7).y);
                        base = lerp(base, lerp(blood, float3(0.34, 0.12, 0.08), smoothstep(0.2, 0.7, v)), saturate(streak) * 0.85);
                        // 皺: 薄い花びらが縮れて寄った細かい折れ (脈に沿って長く・所々で横に折れる)。陰にも効かせて紙のような手触りに
                        float3 tuw = mul((float3x3)unity_ObjectToWorld, tu);
                        float tl = length(tuw);
                        tuw = tl > 1e-6 ? tuw / tl : 0;
                        float3 tvw2 = mul((float3x3)unity_ObjectToWorld, tv);
                        float tvl2 = length(tvw2);
                        tvw2 = tvl2 > 1e-6 ? tvw2 / tvl2 : 0;
                        float rd = sin(6.2831853 * ph1) * (1.0 - smoothstep(0.15, 0.45, f1));
                        // 規則的な波にすると縞の布に見えるので、長さの向きに引き伸ばしたノイズで不揃いに寄せる
                        float3 cq2 = float3(fan * 5.0, v * 2.2, 1.7);
                        float crw = (1.0 - smoothstep(0.2, 0.6, length(fwidth(cq2)) * 0.5));
                        float crumple = ((Noise3(cq2).x - 0.5) * 1.6 + (Noise3(cq2 * 2.3 + 4.1).y - 0.5) * 0.8) * crw;
                        float fold = (Noise3(float3(fan * 2.0, v * 9.0, 3.3)).z - 0.5) * 2.0 * crw;
                        ns = normalize(ns + tuw * (rd * 0.18 + crumple * 0.22) + tvw2 * fold * 0.18);
                        n = normalize(n + tuw * crumple * 0.16 + tvw2 * fold * 0.12);
                        base *= 0.93 + 0.07 * crumple;
                        // 縁: 両脇の縁は血が滲んで赤く、先の縁は乾いて薄く透ける
                        float rim0 = smoothstep(0.86, 0.99, au) + smoothstep(0.9, 1.0, v);
                        float edgeBlood = smoothstep(0.72, 0.97, au) * (0.5 + 0.5 * Noise3(lp * 0.12 + 8.0).x) * (1.0 - smoothstep(0.8, 1.0, v));
                        base = lerp(base, blood * 1.1, edgeBlood * 0.6);
                        base = lerp(base, float3(0.92, 0.8, 0.74), saturate(rim0) * 0.3);
                        // 根元へ誘う光る筋: 太い脈の根元側だけが淡い金に光り、光はゆっくり根元へ吸い込まれる
                        float pull = frac(v * 1.6 + _Time.y * 0.35 + Hash12(float2(floor(ph1), 4.1)));
                        veinLight = v1 * (1.0 - smoothstep(0.1, 0.55, v)) * (0.35 + 0.65 * smoothstep(0.6, 1.0, pull)) * 0.6;
                        // 濡れは根元の血の溜まりと筋だけ (先へ行くほど乾いた花びらの鈍い照り)
                        slick *= 0.25 + 0.6 * saturate(streak + 1.0 - smoothstep(0.05, 0.3, v));
                        sss = 0.95;
                    }
                }
                else if (mat > 12.5 && mat < 13.5)
                {
                    // 目: 眼球の陰の法線は中心からの向きなので、法線が見ている人へ向く所に黒目を描く (どの目も見ている人を見る)。
                    // 黒目 = 金の虹彩 (放射の筋・縁の暗い輪) と瞳。白目の縁は赤い毛細血管
                    // 目ごとの種 (書き出した模様の座標の横)。視線は時々ぱっと別の所へ動き (半分ほどは見ている人を見る)、
                    // 時々みんなで一斉に見ている人を見る。瞬きは目ごとに違う間で
                    float seed = uvp.x / 64.0;
                    float tt = _Time.y;
                    float rate = 0.3 + 0.35 * seed;
                    float gx = tt * rate + seed * 17.0;
                    float cyc = floor(gx), cf = gx - cyc;
                    float2 o1 = (float2(Hash12(float2(cyc, seed * 91.0)), Hash12(float2(cyc + 3.1, seed * 57.0))) - 0.5) * 0.9;
                    float2 o0 = (float2(Hash12(float2(cyc - 1.0, seed * 91.0)), Hash12(float2(cyc + 2.1, seed * 57.0))) - 0.5) * 0.9;
                    o1 *= step(0.45, Hash12(float2(cyc, seed * 13.0)));
                    o0 *= step(0.45, Hash12(float2(cyc - 1.0, seed * 13.0)));
                    float2 gaze = lerp(o0, o1, smoothstep(0.0, 0.06, cf));
                    gaze *= smoothstep(0.08, 0.1, frac(tt * 0.071));   // 約 14 秒に 1 回、1 秒ほど全部の目が見ている人へ
                    float3 look = normalize(vdir + UNITY_MATRIX_V[0].xyz * gaze.x + UNITY_MATRIX_V[1].xyz * gaze.y);
                    float bp = frac(tt * (0.19 + 0.16 * seed) + seed * 5.3);
                    float blink = bp < 0.05 ? sin(bp / 0.05 * 3.1415927) : 0.0;
                    float cv = dot(n0, look);
                    float3 px = n0 - look * cv;
                    float ang = atan2(dot(px, UNITY_MATRIX_V[1].xyz), dot(px, UNITY_MATRIX_V[0].xyz));
                    float cfw = max(fwidth(cv), 1e-4);
                    float pr = 0.958 - 0.008 * sin(_Time.y * 1.3 + dot(lp, float3(0.37, 0.21, 0.29)));
                    float iris = smoothstep(0.862 - cfw, 0.862 + cfw, cv);
                    float pupil = smoothstep(pr - cfw, pr + cfw, cv);
                    float limbal = iris * (1.0 - smoothstep(0.87, 0.9, cv));
                    // 角度は円周の上の座標で渡す (角度のままだと ±π の所で筋が切れる)
                    float fib = Noise3(float3(cos(ang) * 6.0, sin(ang) * 6.0, cv * 35.0)).x;
                    float3 irisC = lerp(float3(0.78, 0.46, 0.08), float3(1.0, 0.82, 0.38), fib) * (0.75 + 0.5 * smoothstep(0.88, 0.95, cv));
                    float3 eq = lp * 1.4;
                    float red = (1.0 - smoothstep(0.03, 0.03 + length(fwidth(eq)) * 1.5, abs(Noise3(eq).x - 0.5))) * (1.0 - smoothstep(0.2, 0.7, cv));
                    base = lerp(base, float3(0.7, 0.16, 0.14), red * 0.6 * (1.0 - smoothstep(0.1, 0.4, length(fwidth(eq)))));
                    base = lerp(base, irisC * (1.0 - limbal * 0.65), iris);
                    base = lerp(base, float3(0.015, 0.01, 0.01), pupil);
                    eyeGlow = iris * (1.0 - pupil) * (1.0 - limbal * 0.7);
                    specAmt = 1.1; specLo = 0.985; specHi = 0.993;
                    slick = 0.8;
                    // 瞬き: まぶたが画面の上から下りて眼球を覆う
                    float lid = blink > 0.0 ? smoothstep(-0.04, 0.04, dot(n0, UNITY_MATRIX_V[1].xyz) - (1.0 - 2.2 * blink)) : 0.0;
                    base = lerp(base, float3(0.78, 0.67, 0.63), lid);
                    eyeGlow *= 1.0 - lid; specAmt *= 1.0 - lid * 0.8; slick *= 1.0 - lid * 0.5;
                }
                else if (mat > 13.5 && mat < 14.5)
                {
                    // 真珠層の花びら (外の面): 見る角度と場所で色がずれる薄い膜の虹色・根元から先へ走る筋・
                    // 幅に沿った成長の縞 (1 画素より細くなると平均)・縁と先へ血の色がにじむ・薄い所は光が透ける
                    float u = uvp.x, au = abs(u), v = uvp.y / 64.0;
                    float ndv0 = saturate(dot(n0, vdir));
                    float film = v * 1.6 + (1.0 - ndv0) * 1.8 + Noise3(lp * 0.025).x * 1.2;
                    float3 irid = 0.5 + 0.5 * cos(6.2831853 * (film + float3(0.0, 0.33, 0.67)));
                    base = lerp(base, base * (0.8 + 0.36 * irid), 0.14);
                    float vph = u * 5.0 + 0.25 * sin(v * 9.0 + u * 2.0) + (Noise3(lp * 0.045 + 1.7).x - 0.5) * 1.6;
                    float vfw = max(fwidth(vph), 1e-4);
                    float vein = 1.0 - smoothstep(0.06, 0.06 + vfw * 1.5, abs(frac(vph) - 0.5) * (1.0 - v * 0.4));
                    vein = lerp(vein, 0.12, smoothstep(0.2, 0.6, vfw));
                    float gph = v * 26.0 + Noise3(lp * 0.06).y * 2.0;
                    float gfw = max(fwidth(gph), 1e-4);
                    float band = 1.0 - smoothstep(0.1, 0.1 + gfw * 1.5, abs(frac(gph) - 0.5));
                    band = lerp(band, 0.2, smoothstep(0.2, 0.6, gfw));
                    base *= 1.0 - 0.035 * band;
                    // 筋は薄い膜の下に透ける血管 (血の気の引いた肌に赤く)。枝分かれした細い血管が筋から横へにじむ
                    float3 cq = lp * 0.2;
                    float cfw = length(fwidth(cq));
                    float capv = (1.0 - smoothstep(0.025, 0.025 + cfw * 1.5, abs(Noise3(cq + 9.1).y - 0.5))) * (1.0 - smoothstep(0.03, 0.1, cfw));
                    base = lerp(base, base * float3(0.72, 0.36, 0.36), saturate(vein * (0.12 + 0.3 * Noise3(lp * 0.03 + 6.0).y) + capv * 0.35));
                    float bleed = smoothstep(0.7, 1.0, au) * 0.5 + smoothstep(0.75, 1.0, v) * 0.6;
                    bleed *= 0.6 + 0.4 * Noise3(lp * 0.08 + 4.0).z;
                    base = lerp(base, float3(0.45, 0.04, 0.1), saturate(bleed));
                    // 根元は濃い血の色が透け、先へ行くほど真珠の白へ抜ける (本物の花びらの根元の色の溜まり)
                    base = lerp(base * float3(0.78, 0.44, 0.42), base, smoothstep(0.0, 0.22, v));
                    // 筋と成長の縞は凹凸として照りを割る (筋は盛り上がった稜線・縞は細かい段)。
                    // 見分けられない距離では平らに戻し、照りの広がりで受ける
                    float3 tuw = mul((float3x3)unity_ObjectToWorld, tu);
                    float3 tvw = mul((float3x3)unity_ObjectToWorld, tv);
                    float tul = length(tuw), tvl = length(tvw);
                    tuw = tul > 1e-6 ? tuw / tul : 0;
                    tvw = tvl > 1e-6 ? tvw / tvl : 0;
                    float vfade = 1.0 - smoothstep(0.15, 0.45, vfw);
                    float gfade = 1.0 - smoothstep(0.15, 0.45, gfw);
                    float ridge = sin(6.2831853 * vph) * vfade;
                    float step_ = sin(6.2831853 * gph) * gfade;
                    float3 bump = tuw * (ridge * 0.13) + tvw * (step_ * 0.06);
                    ns = normalize(n0 + bump);
                    n = normalize(n0 + bump * 0.35);
                    // ビロードの照り: 花びらの表の細かい毛羽 (円錐の細胞) が浅い角度の光を柔らかく返す
                    float ndvp = saturate(dot(n, vdir));
                    float velvet = pow(1.0 - ndvp, 2.2) * (0.6 + 0.4 * saturate(dot(n, l) + 0.5));
                    base += base * float3(1.0, 0.82, 0.9) * velvet * 0.45;
                    // 真珠層の小さな板の照り返し: 寄った時だけ、見る向きで瞬く細かい粒
                    float2 gc = floor(float2(uvp.x * 46.0, uvp.y * 0.7));
                    float gh = Hash12(gc + floor(dot(vdir, float3(5.1, 3.7, 4.3)) * 2.0) * 7.31);
                    pearlGlint = step(0.988, gh) * near * (0.4 + 0.6 * Hash12(gc + 11.3));
                    // 筋の中を、根元から先へ淡い光がゆっくり上る (筋ごとに時刻をずらす)
                    float lane = floor(vph);
                    float rise = frac(v * 0.9 - _Time.y * (0.11 + 0.05 * Hash12(float2(lane, 2.9))) + Hash12(float2(lane, 7.7)));
                    veinLight = vein * vfade * exp(-pow((rise - 0.5) * 12.0, 2.0)) * (0.3 + 0.7 * v) * 0.5;
                    specAmt = 0.0;
                    slick = 0.75;
                    sss = 0.7;
                }
                else if (mat > 14.5 && mat < 15.5)
                {
                    // 喉の奥 = 呑んだ星空: 面の模様でなく見ている向きの先に星を置く (覗くと奥行きの無い別の空が続いて見える)。
                    // 星は向きの格子ごとに 1 つ・瞬く・薄い星雲の色。光を受けず自ら光る
                    float3 dir = normalize(mul((float3x3)unity_WorldToObject, -vdir));
                    float3 q = dir * 70.0;
                    float3 cell = floor(q);
                    float hs = Hash12(cell.xy + cell.z * float2(17.31, -29.73));
                    float3 cp = cell + 0.5 + (float3(Hash12(cell.yz), Hash12(cell.zx), Hash12(cell.xy + 3.7)) - 0.5) * 0.6;
                    float sd = length(q - cp);
                    float tw = 0.65 + 0.35 * sin(_Time.y * (1.5 + hs * 4.0) + hs * 40.0);
                    float star = step(0.93, hs) * (1.0 - smoothstep(0.04, 0.14, sd)) * tw;
                    float neb = Noise3(dir * 3.0 + _Time.y * 0.01).x;
                    float3 sky = lerp(float3(0.03, 0.01, 0.07), float3(0.22, 0.05, 0.2), smoothstep(0.45, 0.8, neb));
                    base = sky + star * lerp(float3(1.0, 0.85, 0.65), float3(0.7, 0.8, 1.0), hs);
                    starGlow = 0.4;
                }

                // 撃たれた跡: 外から 塗装の剥げた地金の縁 → ぎざぎざな焦げ → 真ん中の裂けた穴。新しい跡は穴の縁の地金だけが
                // 焼けて光り、白っぽい黄 → 橙 → 暗い赤と冷めていく (船体の全部は光らせない)。
                // 化物 (肉・花びら・目) は焦げでなく赤黒い傷で、光るのは傷から漏れる金の光
                float scarGlow = 0.0, scarHeat = 0.0, bare = 0.0, scarBurn = 0.0;
                bool flesh = mat > 11.5;
                if (_ScarBase >= 0.0)
                {
                    float burn = 0.0, hole = 0.0;
                    [unroll] for (int sk = 0; sk < 4; sk++)
                    {
                        float4 sc = _MrpFltScars[(int)(_ScarBase + 0.5) + sk];
                        float sr = floor(sc.w);
                        // 跡の中心は当たり判定の球の上にあり、船体の面から浮いたり沈んだりしている。面からのずれが小さい間だけ
                        // 面に沿った距離で測り、中心が面から外れていても穴と焼けた縁まで出るようにする。ずれが 2.5 を超える面
                        // (船体の反対側・別の部品) は元の球の距離のままなので、跡が広がっても他の面へは写らない。化物の傷は球の距離だけ
                        float3 sv = lp - sc.xyz;
                        float along = dot(sv, nl);
                        float flat = flesh ? 0.0 : 0.9 * (1.0 - smoothstep(1.5, 2.5, abs(along)));
                        float d0 = length(sv - nl * (along * flat)) / max(sr, 0.5);
                        // ぎざぎざの揺れ (最大 ±0.48) が届く所だけノイズを計算する
                        if (sr > 0.5 && d0 < 1.5)
                        {
                            float heat = sc.w - sr;
                            float jag = (Noise3(lp * (2.2 / sr) + sk * 7.1).x - 0.5) * 0.7 + (Noise3(lp * (6.0 / sr) + 3.0).y - 0.5) * 0.25;
                            float dd = d0 + jag;
                            burn = max(burn, 1.0 - smoothstep(0.45, 1.0, dd));
                            hole = max(hole, 1.0 - smoothstep(0.2, 0.28, dd));
                            float rim = (1.0 - smoothstep(flesh ? 0.22 : 0.26, flesh ? 0.5 : 0.36, dd)) * smoothstep(flesh ? 0.12 : 0.18, 0.24, dd);
                            if (heat * rim > scarGlow) { scarGlow = heat * rim; scarHeat = heat; }
                            // 焦げの外の縁: 塗装が細かく欠けて飛び、下地の鋼が覗く (欠け方は細かいノイズで不揃いに)
                            bare = max(bare, smoothstep(0.78, 0.95, dd) * (1.0 - smoothstep(1.02, 1.3, dd)) * smoothstep(0.35, 0.6, Noise3(lp * (9.0 / sr) + 5.0).z + jag));
                        }
                    }
                    if (bare > 0.0 && !flesh)
                    {
                        base = lerp(base, float3(0.46, 0.47, 0.5), bare * 0.85);
                        metal = max(metal, bare); specAmt = max(specAmt, bare); seamDark *= 1.0 - bare;
                    }
                    scarBurn = burn;
                    if (burn > 0.0)
                    {
                        float3 soot = flesh ? float3(0.24, 0.04, 0.05) : base * 0.1 + 0.015;
                        base = lerp(base, soot, burn * 0.88);
                        base = lerp(base, flesh ? float3(0.05, 0.005, 0.01) : float3(0.012, 0.01, 0.01), hole);
                        specAmt *= 1.0 - burn; gloss *= 1.0 - burn; metal *= 1.0 - burn; aniso *= 1.0 - burn;
                        seamDark *= 1.0 - burn; eyeGlow *= 1.0 - burn; slick *= 1.0 - burn * 0.7;
                    }
                }
                // 潰れた所: 押し潰された分だけ塗装が細かく割れて剥げ、下地の鋼が覗く。しわの尾根は折れて暗い筋になる
                if (dentStress + dentFold > 0.0 && !flesh)
                {
                    float chip = Noise3(lp * 7.0).x * 0.7 + Noise3(lp * 23.0).y * 0.3;
                    float flake = dentStress * smoothstep(0.62, 0.38, chip - dentStress * 0.25);
                    base = lerp(base * (1.0 - 0.15 * dentStress), float3(0.46, 0.47, 0.5), flake * 0.9);
                    metal = max(metal, flake); specAmt = max(specAmt, flake); gloss *= 1.0 - dentStress * 0.4;
                    seamDark *= 1.0 - dentStress;
                    base *= 1.0 - 0.4 * dentFold;
                }

                float ndl = dot(n, l);
                // 3 段: 明・中・暗 (段の境は少しだけぼかす)
                float lit = smoothstep(0.38, 0.5, ndl);
                float mid = smoothstep(-0.16, -0.04, ndl);
                float3 shade = base * float3(0.42, 0.45, 0.6);
                // 化物の肉・花びら・目は段を切らずになめらかに丸みを出し、陰を深く (濡れて重い肉の塊に見せる)
                bool organic = (mat > 11.5 && mat < 14.5) || (mat > 15.5 && mat < 16.5);
                if (organic)
                {
                    lit = smoothstep(0.0, 0.8, ndl);
                    mid = smoothstep(-0.55, 0.1, ndl);
                    // 白い花びらの陰は赤茶へ沈む (紫に沈めると血の気の引いた白が灰紫の斑に見える)
                    shade = base * (mat > 13.5 ? float3(0.26, 0.12, 0.11) : float3(0.16, 0.1, 0.17));
                }
                else if (skin)
                {
                    // 段を切らずに丸みを出す。陰は少しだけ赤へ寄せる (赤へ沈め過ぎると象牙色の花びらが橙の花に見える)
                    lit = smoothstep(0.0, 0.72, ndl);
                    mid = smoothstep(-0.55, 0.18, ndl);
                    shade = base * float3(0.42, 0.34, 0.33);
                }
                else if (mat > 16.5 && mat < 19.5)
                {
                    // 棺の木と布・遺影の写真は段を切らずになめらかに (箱の面ごとの明暗の差で立体を見せる)
                    lit = smoothstep(-0.05, 0.85, ndl);
                    mid = smoothstep(-0.6, 0.05, ndl);
                    shade = base * float3(0.3, 0.29, 0.36);
                }
                float3 c = lerp(shade, base * 0.8, mid);
                c = lerp(c, base * 1.06, lit);
                // 硬い面 (船・機体・置き物) は、段の中にもなだらかな明暗を残す: 光へ向くほど明るく、背くほど暗く、下を向いた面は
                // 沈んで冷たい色を帯びる。段だけで塗ると広い面が 1 色のべた塗りになり、丸みと面の向きが読めない
                if (!organic && !skin && !(mat > 16.5 && mat < 19.5))
                {
                    float wrap = ndl * 0.5 + 0.5;
                    c *= 0.84 + 0.34 * wrap * wrap;
                    c *= lerp(float3(0.78, 0.8, 0.9), float3(1.03, 1.02, 1.0), smoothstep(0.0, 1.0, n.y * 0.5 + 0.5));
                }
                c *= 1.0 - seamDark;
                // 遺影の写真は祭壇の灯りを受けたように、陰の側でも写っている人が読める明るさを残す
                if (mat > 18.5 && mat < 19.5) c = max(c, base * 0.62);
                // 白い花びらの内の面は陰でも象牙色が残る (薄い肉を通った光が内から照らす)。血の筋と脈は base に入っているので沈まない
                if (mat > 15.5 && mat < 16.5) c = max(c, base * 0.48);
                // 焼いた肌: くぼみは陰るが、薄い所は内から明るむので沈み切らない
                if (skin) c = max(c, base * (0.30 + 0.22 * skinThin)) * (0.35 + 0.65 * skinAo);
                // 縁の照り返し (光の反対側の縁を空の色で)
                float ndv = saturate(dot(n0, vdir));
                float rim = pow(1.0 - ndv, 3.0);
                c += _MrpFltRim.rgb * _MrpFltRim.a * rim * (1.0 - lit * 0.6) * (1.0 + metal);
                // 金属の映り込み: 光の側を映す向きは明るく、反対は暗く (段に分けて絵の様式に合わせる)
                float3 r = reflect(-vdir, ns);
                float rl = dot(r, l);
                float env = smoothstep(-0.1, 0.1, rl) * 0.6 + smoothstep(0.6, 0.7, rl) * 0.4;
                c = lerp(c, c * (0.55 + env * 0.9), metal * 0.6);
                // 周りの映り込み: 下の街明かり・暗い空・化物の光が、金属には色付きで、塗装には浅い角度ほど白く映る
                float3 envC = EnvRefl(r, rough, i.wp);
                c += envC * base * metal * (0.5 + 0.5 * Fresnel(ndv, 0.5));
                c += envC * gloss * Fresnel(ndv, 0.04) * 1.2;
                // 布の毛羽: 浅い角度ほど繊維の先が光を受けて地の色が明るむ
                if (nap > 0.0) c += pow(1.0 - ndv, 2.5) * nap * (base * 1.4 + 0.03) * saturate(ndl + 0.7);
                // 照り (金属・断熱材・電池は強く、広い塗装面は弱く細く)
                float3 h = normalize(l + vdir);
                c += smoothstep(specLo, specHi, dot(ns, h)) * lit * specAmt;
                // 粘液の膜: 段で切らない広い照り (膜の下の肉の丸み) と、こぶで割れた鋭い照り (膜の表面)。
                // 浅い角度では膜が空と縁の光を映す (陰の側でも縁が濡れて光る)
                if (slick > 0.0)
                {
                    float nh = saturate(dot(ns, h));
                    float wl = saturate(ndl * 0.8 + 0.3);
                    c += (pow(nh, 20.0) * 0.24 + pow(nh, 160.0) * 1.7 * (1.0 - rough * 0.6)) * slick * wl * float3(1.0, 0.94, 0.95);
                    // 膜は周りの空 (画面の上の側) も映す: 光の向きに関係なく、上を向いた丸みに冷たい照りが乗る
                    float3 hv = normalize(UNITY_MATRIX_V[1].xyz * 0.7 + vdir);
                    float sv = saturate(dot(ns, hv));
                    c += (pow(sv, 70.0) * 0.32 + pow(sv, 400.0) * 0.6 * (1.0 - rough * 0.6)) * slick * float3(0.62, 0.68, 0.85);
                    float fr = pow(1.0 - ndv, 4.0);
                    c += fr * slick * (_MrpFltRim.rgb * 0.5 + float3(0.16, 0.12, 0.16)) * 0.6;
                }
                // 塗装の光沢 (外板): 段に切らずになめらかに変わる広い照りと、浅い角度での映り込み。
                // 段で切った照りは広い面で斑に見えるので使わない。寄ると凹凸の法線で照りが板ごとに割れる
                if (gloss > 0.0)
                {
                    // 寄った時は凹凸とざらつきの法線が照りを割る。遠くでそれが見分けられなくなった分は、
                    // 照りの山を低く広げて同じ量の光を返す (粗い面を遠くから見た平均の照り)
                    float nh = saturate(dot(ns, h));
                    float sp = lerp(32.0, 12.0, rough);
                    float sheen = pow(nh, sp) * 0.3 * (sp + 2.0) / 34.0 + pow(nh, 6.0) * 0.06;
                    c += sheen * saturate(ndl * 2.0 + 0.2) * gloss * float3(1.0, 0.97, 0.92);
                    // 浅い角度の映り込みは粗い面なのでぼやけて弱い
                    float fr = pow(1.0 - ndv, 5.0);
                    float sky = smoothstep(-0.5, 1.0, dot(r, l));
                    c += fr * gloss * lerp(_MrpFltRim.rgb * 0.25, float3(0.75, 0.8, 0.9), sky * 0.5) * 0.35;
                }
                // 縦のヘアラインの照り: 溝と直角 (横) へは広く、溝に沿って (縦) は狭く散るので、横に長い光の帯になる。
                // 帯は光と目の向きで決まり、船が回ると帯の上を滑る。遠くでも面の性質なので消えない
                if (aniso > 0.0)
                {
                    float3 tw = mul((float3x3)unity_ObjectToWorld, tv);
                    tw -= ns * dot(tw, ns);
                    if (dot(tw, tw) > 1e-12)
                    {
                        tw = normalize(tw);
                        float3 bw = cross(ns, tw);
                        float ht = dot(h, tw), hb = dot(h, bw), hn = saturate(dot(h, ns));
                        float ex = (ht * ht * 500.0 + hb * hb * 10.0) / max(1.0 - hn * hn, 1e-4);
                        float glint = pow(hn, min(ex, 2000.0)) * 0.45 + pow(hn, min(ex * 0.15, 400.0)) * 0.08;
                        c += glint * aniso * saturate(ndl * 2.0 + 0.2) * float3(0.82, 0.88, 1.0);
                    }
                }
                // 光る所 (a < 1) は陰を付けず明るく
                // 焦げた所は窓や灯りも煤けて光らない
                float glow = (1.0 - i.color.a) * (1.0 - scarBurn * 0.95);
                if (mat > 10.5 && mat < 11.5)
                {
                    // シールドの光: 点いている間は管の中の光がゆっくり揺らぐ (管ごとに位相をずらす)。消えている時は普通の面
                    float flick = 0.82 + 0.18 * sin(_Time.y * 7.0 + dot(lp, float3(1.7, 0.9, 2.3)));
                    glow *= saturate(_Shield) * flick;
                }
                // 肉と花びらは薄い所から光が透ける: 陰の側と縁に血の色 (肉) / 淡い桃色の光 (真珠層) / 温かい象牙色の光 (白い花びらの内)
                if (sss > 0.0)
                {
                    float back = saturate(-ndl * 0.6 + 0.4) * (1.0 - lit);
                    float3 tint = mat < 13.0 ? float3(0.7, 0.12, 0.08) : (skin ? float3(0.80, 0.70, 0.65) : (mat > 15.5 ? float3(0.82, 0.64, 0.54) : float3(0.62, 0.42, 0.5)));
                    c += base * tint * (back * 0.35 + rim * 0.25) * sss;
                    // 焼いた肌の薄い所 (縁・ひだの山) は、向こうからの光が血の色で抜けてくる
                    if (skin) c += base * float3(1.0, 0.5, 0.4) * (back * 0.4 + rim * 0.2) * skinThin;
                }
                glow = max(max(glow, eyeGlow * 0.3), starGlow);
                c = lerp(c, base * (1.0 + glow * 0.9) * (1.0 + glow * _MrpFltHdr * 1.5), saturate(glow * 3.0));
                c += pearlGlint * float3(1.0, 0.95, 0.9) * 0.9 + veinLight * float3(1.0, 0.8, 0.55) * 0.4;
                if (mat > 7.5 && mat < 8.5)
                {
                    // 窓のガラス: 浅い角度ほど空を映し、斜めの照りの帯を流す
                    float fres = 0.12 + 0.6 * pow(1.0 - ndv, 4.0);
                    float sw = frac(dot(lp, float3(0.35, 0.6, 0.25)) * 0.9);
                    float streak = smoothstep(0.84, 0.88, sw) * (1.0 - smoothstep(0.9, 0.96, sw));
                    c = lerp(c, _MrpFltRim.rgb * 0.5 + 0.2, fres);
                    c += streak * 0.22 * (1.0 - smoothstep(0.1, 0.3, length(fwidth(lp))));
                    c *= 0.85 + 0.25 * saturate(i.ln.y * 0.5 + 0.5);
                }
                float3 amb = _MrpFltAmb.rgb;
                // 白い花びらの内と遺影の写真は、環境光の色を半分ほど暖かい白へ寄せて受ける (明るさは同じ)。
                // 赤い空の色をそのまま掛けると、象牙色が赤紫に沈んで白い花に見えない
                if ((mat > 15.5 && mat < 16.5) || (mat > 18.5 && mat < 19.5) || skin)
                    amb = skin ? lerp(amb, dot(amb, float3(0.3, 0.59, 0.11)) * float3(1.02, 0.995, 0.96), 0.9)
                               : lerp(amb, dot(amb, float3(0.3, 0.59, 0.11)) * float3(1.08, 0.97, 0.86), 0.55);
                c *= lerp(amb, float3(1, 1, 1), saturate(glow * 3.0));
                // 焼けた地金の色は温度で変わる: 熱いうちは白っぽい黄、冷めるにつれ橙 → 暗い赤になり、明るさも急に落ちる
                float3 hotCol = lerp(float3(0.55, 0.05, 0.01), lerp(float3(1.0, 0.36, 0.08), float3(1.0, 0.82, 0.5), smoothstep(0.7, 1.0, scarHeat)), smoothstep(0.15, 0.7, scarHeat));
                c += flesh ? scarGlow * float3(1.0, 0.78, 0.36) * 1.4 : scarGlow * scarHeat * hotCol * 1.6;
                // 花びらに溜まる光: 溜めの間、花びらの先から付け根へ光の帯が流れ込み (花そのものが力を真ん中へ集める)、
                // 帯の通り過ぎた先の側は吸い尽くされて少し暗くなる。柱を吐いている間は付け根の側が熱を持って光る。
                // 肌の地図の花びらの升 (上の段と、下の段の右端 = 内の小さな花びら) だけ。縦の座標が付け根 0 → 先 1
                if (skin && (_MrpFltCharge.x > 0.001 || _MrpFltCharge.y > 0.001) && (suv.y > 0.5 || suv.x > 0.75))
                {
                    float sp = frac(suv.y * 2.0);
                    float cg = _MrpFltCharge.x, eg = _MrpFltCharge.y;
                    float front = 1.05 - 1.15 * cg;
                    float band = exp(-(sp - front) * (sp - front) / 0.012) * cg * (1.0 - eg);
                    float drained = smoothstep(front, front + 0.25, sp) * cg * (1.0 - eg);
                    float held = cg * cg * (1.0 - eg) * (1.0 - smoothstep(0.0, 0.4, sp)) * 0.5;
                    float hot = eg * (1.0 - smoothstep(0.0, 0.55, sp));
                    c *= 1.0 - 0.3 * drained;
                    c += (float3(1.0, 0.86, 0.8) * (band * 1.5 + held) + float3(1.0, 0.42, 0.34) * hot * 0.9) * (0.55 + 0.45 * skinAo);
                }
                // 砲口の閃光・当たり・爆発が近くの面を照らす (光へ向いた面ほど明るく・裏も少しだけ)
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
                c += base * fl * (1.0 + metal * 0.5);
                // 化物の光: 化物の体は自分の光を受けない (霞の散乱だけ)。他の船は近いほど照らされ、なめらかな面ほど鋭く照る
                if (_Mirage <= 0.0)
                {
                    c += base * BossDiffuse(i.wp, n) * (1.0 - saturate(glow * 3.0));
                    float smooth = saturate(gloss + metal + slick);
                    c += BossSpec(i.wp, ns, vdir, lerp(12.0, 90.0, smooth) * (1.0 - rough * 0.5)) * (0.12 + smooth);
                }
                // 幕のひだ: 縞の境の谷は陰り、手前へ出た山は明るい (形の z = ひだの出。平らに塗ると、どれだけ寄っても板に見える)。
                // ひだを作っていない遠くの縞 (合わせ目から 88 縞より先) は平均の明るさのまま
                #ifdef MRP_CLOTH
                if (_Cloth.x > 0 && abs(lp.x) < 14960.0) c *= 0.7 + 0.42 * smoothstep(0.0, 1.0, saturate(-lp.z / 38.0));
                // 夜の街に下りる幕: 街の明かりは足元だけを照らし、上は闇に沈む
                if (_Cloth.x > 0 && _ClothDim < 1.0) c *= _ClothDim * (0.55 + 0.75 * exp(-max(lp.y, 0.0) / 420.0));
                // 液から固まっていく幕: 垂れた所だけを描く。濡れている間は厚みの傾きで光り、固まった所から布のひだへ変わる
                if (_ClothPour.w > 0)
                {
                    float side = unity_ObjectToWorld[0][0], white = step(0.25, base.g), late = white * 0.55, th, tx, ty;
                    clip(PourField(lp.xy, side, late, th));
                    float wet = 1.0 - PourSet(lp.xy);
                    if (wet > 0.001)
                    {
                        PourField(lp.xy + float2(2.0, 0.0), side, late, tx);
                        PourField(lp.xy + float2(0.0, 2.0), side, late, ty);
                        float3 ln = float3(13.0 * (th - tx), 13.0 * (th - ty), 1.0);
                        // 太って 1 枚になった後も、表を次の液が伝って落ちる (縦に長いうねりが下へ流れる)
                        float pt = _ClothPour.x, q1 = lp.y * 0.0060 + pt * 5.2 + lp.x * 0.013, q2 = lp.y * 0.0170 + pt * 9.0 - lp.x * 0.031, q3 = lp.x * 0.052 + 1.6 * sin(lp.y * 0.0035 + pt * 1.7);
                        ln.xy += float2(0.30 * cos(q3) + 0.16 * cos(q1) - 0.10 * cos(q2), 0.14 * cos(q1) + 0.16 * cos(q2)) * th;
                        float face = dot(UnityObjectToWorldDir(float3(0, 0, 1)), vdir) > 0.0 ? 1.0 : -1.0;
                        ln.z *= face;
                        float3 wn = normalize(mul((float3x3)unity_ObjectToWorld, ln));
                        float nv = saturate(dot(wn, vdir)), fr = 1.0 - nv;
                        fr = 0.04 + 0.96 * fr * fr * fr * fr * fr;
                        float3 rf = reflect(-vdir, wn);
                        // 映り込み: 上は暗い宇宙・横は星雲の紫
                        float3 env = float3(0.10, 0.07, 0.19) * (0.35 + 0.65 * saturate(1.0 - abs(rf.y) * 1.6));
                        float3 hv = normalize(l + vdir);
                        float sp = pow(saturate(dot(wn, hv)), 90.0), sh = pow(saturate(dot(wn, hv)), 14.0);
                        float3 wc = c * lerp(1.0, 0.45 + 0.75 * saturate(dot(wn, l) * 0.7 + 0.3), white);
                        wc += env * (fr * 2.2 + 0.05) * lerp(1.0, 0.5, white) + float3(0.9, 0.93, 1.0) * (sp * (0.9 + 1.2 * _MrpFltHdr) + sh * 0.07) * lerp(1.0, 0.6, white);
                        c = lerp(c, wc, wet);
                    }
                }
                // 焼け落ちていく幕: 焼けた所と間引かれた糸は描かず、縁は熾火の色に光る
                if (_ClothBurn.z > 0)
                {
                    float ember;
                    clip(ClothBurnCut(lp, ember));
                    c = lerp(c, float3(1.0, 0.36, 0.08) * (1.0 + 1.6 * _MrpFltHdr), ember);
                    glow = max(glow, ember);
                }
                // 役目を終えた幕が上から流れ落ちる: 染めの黒が白い縞へ伝い、垂れた筋を残しながら消える
                if (_Cloth.x > 0 && _MrpFltMelt2.y > 0)
                {
                    float ms = _MrpFltMelt2.y, mu = lp.x + (unity_ObjectToWorld[0][0] > 0.0 ? 0.0 : 5000.0);
                    float m1 = MeltNoise(float2(mu * 0.0045, 2.0)), m2 = MeltNoise(float2(mu * 0.019, 5.0)), m3 = MeltNoise(float2(mu * 0.07 + 0.3 * sin(lp.y * 0.012), 9.0));
                    float top = 3600.0 - 5200.0 * ms * (0.6 + 0.4 * m1) - 700.0 * (m2 - 0.5) * saturate(ms * 4.0) - 1500.0 * ms * m3 * m3 * m3;
                    float left = top - lp.y;
                    clip(left);
                    float dye = smoothstep(0.0, 0.25, ms * 1.9 - 0.25 - (m2 * 0.6 + MeltNoise(float2(mu * 0.05, (lp.y + ms * 2600.0) * 0.0016)) * 0.4));
                    c = lerp(c, float3(0.006, 0.005, 0.008), dye * 0.94);
                    float rimL = 1.0 - saturate(left / (26.0 + 60.0 * m3));
                    c += float3(0.13, 0.14, 0.2) * rimL * rimL;
                }
                #endif
                // 奥行きの霞
                float d = distance(_WorldSpaceCameraPos, i.wp);
                float fog = saturate(d / max(_MrpFltSky.a, 1.0));
                c = lerp(c, _MrpFltSky.rgb, fog * fog * 0.7 * (1.0 - glow));
                if (_MrpFltLowFog.x > 0.0) c = lerp(c, LowFogColor(_MrpFltSky.rgb, MonsterShade(i.wp.xz)), LowFog(_WorldSpaceCameraPos, i.wp, _MrpCity.y));
                c += BossScatter(i.wp);
                // 映像の霧は光る所も散る光も一緒に霞へ沈める (遠くの物を霧の向こうへ隠す)
                // 沈む先の色は、その向きの空の色 (地平は霞の色・上へ行くほど夜空)。掛かり切った物は空と見分けが付かない
                float veil = _MrpFltVeil.x * saturate((d - _MrpFltVeil.y) / max(_MrpFltVeil.z, 1.0));
                if (veil > 0.0)
                {
                    float ve = (i.wp.y - _WorldSpaceCameraPos.y) / max(d, 1.0);
                    c = lerp(c, float3(0.004, 0.0015, 0.003) + _MrpFltSky.rgb * (exp(-max(ve + 0.02, 0.0) * 9.0) * 1.05), veil);
                }
                return half4(c, BossOcc(i.wp));
            }
            ENDCG
        }

        Pass
        {
            Cull Front
            ZWrite On
            ZTest LEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local _ MRP_CLOTH // 葬儀の幕の材質だけ (焼け落ちる・流れ落ちる。画素を捨てる命令は、有るだけで隠れた画素まで描かせる)
            #include "UnityCG.cginc"

            float _Outline;
            fixed4 _OutlineColor;
            float4 _MrpFltSky;
            float4 _MrpFltVeil;
            float4 _MrpCity;
            #include "FlightFog.cginc"
            #include "FlightMelt.cginc"

            struct appdata { float4 vertex : POSITION; float4 normal : NORMAL; float4 smooth : TEXCOORD1; float2 uv : TEXCOORD2; float4 c0 : TEXCOORD3; float4 c1 : TEXCOORD4; float4 c2 : TEXCOORD5; };
            struct v2f { float4 pos : SV_POSITION; float4 fog : TEXCOORD0; float3 lp : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                float3 sn = v.smooth.xyz, dummy = sn;
                float wgt = length(sn);
                o.lp = v.vertex.xyz;
                if (abs(v.smooth.w) < 0.004) v.vertex.xyz += DentDisp(v.vertex.xyz);
                v.vertex.xyz = Flutter(v.vertex.xyz, v.normal, v.uv);
                if (_Cloth.x > 0) ClothSway(v.vertex.xyz, sn, dummy);
                ApplyCoffin(v.smooth.w, v.uv, v.normal, v.c0, v.c1, v.c2, v.vertex.xyz, sn, dummy);
                // 表裏 2 枚の薄い幕には縁取りを描かない (押し出すと裏の 1 枚の縁取りが表を覆い、押し出さなくても遠くで表と奥行きが競って黒く斑になる)
                bool maku = abs(floor(v.smooth.w * 127.0 + 0.5) - 66.0) < 0.5;
                if (_Mirage > 0) v.vertex.xyz = MirageWarp(v.vertex.xyz, _Time.y, 2.6 * _Mirage, 0.0);
                // 大きさ 0 に縮めた部品 (止まっている噴射の光) に縁取りの点を残さない
                float ps = ApplyPart(v.smooth.w, v.vertex, sn, dummy);
                BloomBend(v.vertex.xyz, sn, dummy);
                float4 clip = UnityObjectToClipPos(v.vertex);
                float3 nw = UnityObjectToWorldNormal(sn);
                float2 nc = normalize(mul((float3x3)UNITY_MATRIX_VP, nw).xy + 1e-5);
                // 画面の縦横比を戻して、どの向きにも同じ太さ
                nc.x *= _ScreenParams.y / _ScreenParams.x;
                clip.xy += nc * _Outline * clip.w * 2.0 * saturate(ps) * wgt;
                o.pos = maku ? float4(0, 0, 0, 1) : clip;
                float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                float wd = distance(_WorldSpaceCameraPos, wp);
                o.fog.x = saturate(wd / max(_MrpFltSky.a, 1.0));
                o.fog.y = _MrpFltVeil.x * saturate((wd - _MrpFltVeil.y) / max(_MrpFltVeil.z, 1.0));
                o.fog.z = exp(-max((wp.y - _WorldSpaceCameraPos.y) / max(wd, 1.0) + 0.02, 0.0) * 9.0) * 1.05;
                o.fog.w = LowFog(_WorldSpaceCameraPos, wp, _MrpCity.y);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // 液の間の幕は縁取りを描かない (垂れていない所に縁だけが残る)
                #ifdef MRP_CLOTH
                if (_ClothPour.w > 0 || (_Cloth.x > 0 && _MrpFltMelt2.y > 0)) discard;
                // 焼け落ちた所とほつれる縁には縁取りを残さない (縦に長い 1 枚の面も、焼けた所だけが消える)
                if (_ClothBurn.z > 0) clip(length(float2(i.lp.x, i.lp.y - _ClothBurn.x)) - _ClothBurn.y - _ClothBurn.z * 1.8);
                #endif
                float3 c = lerp(lerp(_OutlineColor.rgb, _MrpFltSky.rgb, i.fog.x * i.fog.x * 0.7), LowFogColor(_MrpFltSky.rgb, 1.0), i.fog.w);
                return fixed4(lerp(c, float3(0.004, 0.0015, 0.003) + _MrpFltSky.rgb * i.fog.z, i.fog.y), 0);
            }
            ENDCG
        }
    }
}
