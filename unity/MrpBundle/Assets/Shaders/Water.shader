// 水 (床の水たまり・噴き出し) を描くシェーダ。CPU はスプライトの絵に「水の量」だけを書き、見た目はここで決める。
// 絵は双線形で引くので、粗い升の値でも縁はなめらかな線で切れる (fwidth で 1 画素ぶんぼかす)。
//
// _Mode = 0 (水たまり): R = 深さ (1 = _RUnits 単位)・G = 見せてよいか (壁の中・家具の上 = 0)・B = 濡れた升をならした値 (_WetLevel の線が水の縁)。_FloorMask = 床の画素 (0.5 の線が床の縁)。
//   深いほど濃く不透明・浅いほど床が透ける。縁の内側に細い濃い輪郭とその内に明るい縁 (表面張力の盛り上がり)。
//   水面の揺れ = ノイズ 2 枚を逆向きに流して、その傾きで光の照り返し (きらめき) と浅い所の明暗 (光の網) を出す。
//   _FlowTex = 升ごとの流れ (RG = 128 + 速さ / _FlowMax × 127・周りに隣のタイルの升を 1 列)。流れの向きに伸びた明るい筋を流す (決まった 8 つの
//   向きの模様を混ぜるので、流れが曲がる所でも歪まない)。速い所ほど筋が濃く、白く泡立つ。
//   A = 壁の面の上の水の厚さ (単位 × _FaceScale / 255 + 0.5・壁の面でない所 = 0)。斜め上から見た絵では深い水は奥の壁を這い上がって見えるので、
//   床マスクの外 (壁の面) は A の 0.5 の線を水面の線にして、その下を水で覆う。
// _Mode = 2 (体の水面): クルー・小物の手前に置く板。板の原点 = 足元。_Depth = 足元の水の深さ (単位)・_Body = (半幅, 体の高さ, 沈んだ時に足す頭の上, 水面の輪の縦の半径)。
//   板は _Quad (幅, 高さ, 足元の UV の高さ)。体の形は上の角を丸めた縦長の四角で近似し、その中の水面の線より下を周りと同じ水の色で覆う (覆いの厚さ = 線からの深さ)。
//   頭まで沈んだら覆いを _SubMax までにして体を水越しの影として残し、頭の上から泡を昇らせる。
// _Mode = 3 (家具の水面): 家具の絵の手前に、家具と同じ絵 (持ち上げた家具は形の白黒) を型にした板。_SilR = 型を R で見る (1) か A で見る (0)。
//   斜めに見下ろした絵では高さ h の所が床から画面で h × _Rise だけ上に描かれる (本編の絵は高さを縮めて描く)。絵の下の縁を床とし、
//   画素の高さ h = (下からの距離 / _Rise) を天板の高さ _FaceH で頭打ちにする。_FaceH × _Rise より下が前面 (脚・側面)・その上が天板。
//   _Lvl = 床から測った水位で、h < _Lvl の画素を水の厚さ (_Lvl - h) の色で覆う。
//   床の線は列ごと (_BaseTex・_BaseOn) で、無い時は絵全体の一番下 (_VBase)。
//   _Cover = 天板に乗った水がまだらに広がる具合 (0..1)。_VPerUnit = 世界の 1 単位が型の v でいくつか (上下反転なら負)。
//   _RoomOn = 1: 持ち上げた家具の型 (当たり判定を広げた形) のうち、家具の画素だけに描く。床の画素と、当たり判定 (型の G) の外で
//   家具が床に落とす影の画素は床の水が描く (切り抜きの絵と同じ見分け方。型の uv = 元の場所の四角 _ShX.._ShH・床の模様 = _FlX.._FlTy)。
//   _FlatTop = 1: 奥行きのある低い机。絵の縦の広がりは高さでなく奥行きなので、床の画素以外は全部天板の高さ (_FaceH) とし、
//   水が天板を越えるまで描かず、越えたら家具ごとまだらに沈める (下から水面の線を這い上がらせない)。
//   _SilCut > 0: 型をその不透明度で 0/1 に切る (床マスクが床の水を抜いた画素と同じ所だけに描く)。
//   _HOn = 1: 高さを式でなく画素ごとの表 (_HTex の R × _HMax) から引き、水位も場所ごとの表 (_BaseTex の G × _LvlMax) から引く。
//   どちらも型の uv の範囲 _BaseU0.._BaseVS の 0..1 (床の縁の手すり: 横棒はどこでも同じ高さ・柱は足元から立つ)。
//   _LvlCols = 1: 水位も列ごと (_BaseTex の G × _LvlMax)・床の線は R と B の 16 ビット。幅の広い手前の絵 (機関・壁の端末の並び) は片側だけ水に浸かる。G = 0 の列は描かない。
// _Mode = 1 (噴き出し・滝): R = 水の濃さ (粒が通った量)・G = 泡 (空気を含んで白い)・B = 水の深さ (1 = 2 単位)・A = 1 - 水たまりの色の割合。
//   水たまりの色の割合の所 (縁を越えたばかりの水) は B の深さの水たまりと同じ色の作りで塗り、割合が下がるほど噴き出しの透けた水色へ移る。その所は縁の線・筋・泡を引かない (水たまりとつながる)。
//   落ちた後も地の色は B の深さの水たまりの色を主にする (水たまりと滝の色がそろう)。噴き出し (A = 1・B = 0) は割合 0。
//   頂点の色の RGB を掛ける (船の水は白。暗い別の空間では、そこの灯りの色を渡す)。
// _Mode = 4 (崖の水): 厚み・白さ・岩の濡れ・水の割合の絵から、水たまりと同じ色の作りで塗る。
// _Mode = 5 (床下の穴の水): 4 と同じ値に、溜まった水の印を足した絵。
// 影の中の写し (_ShadowOnly = 1) は影の板の手前にあって家具より手前になるので、_FrontOn の時は _FrontMask (水より手前の家具の絵の形) の所を抜く。
//   _Flow (xy = 流れの向き) に沿って伸びる筋を流し、筋の明るい所と泡は白、それ以外は透けた水色。
Shader "MRP/Water"
{
    Properties
    {
        [PerRendererData] _MainTex ("Water data", 2D) = "black" {}
        _Noise ("Noise", 2D) = "gray" {}
        _ShadowOnly ("Only where the view shadow is (copy in front of the shadow)", Float) = 0
        _ShadowGain ("Opacity in the shadow", Float) = 1
        _Mode ("Mode (0 puddle / 1 spray / 2 wade)", Float) = 0
        _CrestLine ("Falling streaks at the cliff lip", Float) = 0.3
        _CrestCover ("Opacity at the cliff lip", Float) = 0.92
        _CrestThing ("Opacity over ropes and ladders crossing the lip", Float) = 0.5
        _CrestDark ("Brightness at the cliff lip in the shadow", Float) = 0.74
        _WetLevel ("Puddle edge on the wet coverage (B)", Float) = 0.35
        [PerRendererData] _FloorMask ("Floor mask", 2D) = "white" {}
        [PerRendererData] _FloorOn ("Floor mask on", Float) = 0
        [PerRendererData] _FrontMask ("Furniture in front of the water (shadow copy)", 2D) = "black" {}
        [PerRendererData] _FrontOn ("Front mask on", Float) = 0
        _Shallow ("Shallow color", Color) = (0.45, 0.72, 0.95, 0.38)
        _Deep ("Deep color", Color) = (0.16, 0.42, 0.78, 0.78)
        _Outline ("Outline color", Color) = (0.11, 0.27, 0.5, 0.9)
        _OutlinePx ("Outline width (px)", Float) = 1.6
        _Rim ("Rim color", Color) = (0.86, 0.95, 1.0, 0.85)
        _RimPx ("Rim width (px)", Float) = 2.5
        _Flow ("Flow dir (spray)", Vector) = (1, 0, 0, 0)
        [PerRendererData] _FlowTex ("Current per cell (puddle)", 2D) = "gray" {}
        _FlowMax ("Speed (units/s) at full scale of the current", Float) = 4
        _FlowStreak ("Streak strength", Float) = 0.4
        _FlowFoam ("Foam where fast", Float) = 0.3
        _SprayEdge ("Spray edge level", Float) = 0.3
        _FaceScale ("Face water thickness scale (A)", Float) = 96
        _RUnits ("Depth (units) at R = 1", Float) = 1.5625
        _ShallowDepth ("Depth (units) to the deep color", Float) = 0.35
        _Fog ("Murk per unit of depth", Float) = 1.3
        _Abyss ("Deep murk color", Color) = (0.05, 0.22, 0.38, 0.95)
        _Caustic ("Caustic net strength", Float) = 0.18
        _CausticThin ("Caustic line thinness", Float) = 9
        _Glint ("Glint of the still surface", Float) = 0.06
        _WaveShade ("Light and dark sides of the waves", Float) = 2.7
        _WaveGlint ("Glint on the waves", Float) = 0.6
        _WaveFocus ("Light gathered on the floor by the waves", Float) = 0.1
        _WaveBend ("Pattern bent by the waves (units)", Float) = 0.9
        _LineWave ("Wall waterline wave (units)", Float) = 0.05
        _FaceView ("Extra thickness seen on the wall face (units)", Float) = 0.1
        _FoamW ("Foam band under the wall waterline (units)", Float) = 0.06
        _Shaft ("Light shafts when deep", Float) = 1.0
        [PerRendererData] _Depth ("Water depth at the feet (units, wade)", Float) = 0
        _Body ("Half width, height, extra top when sunk, ring radius (wade)", Vector) = (0.25, 0.7, 0, 0.1)
        _SubMax ("Max cover over a sunk body (wade)", Float) = 0.72
        [PerRendererData] _Lvl ("Water level above the feet (units, furniture)", Float) = -1
        [PerRendererData] _Cover ("Water spread over the top (furniture)", Float) = 0
        [PerRendererData] _FaceH ("Top height (units, furniture)", Float) = 0.35
        [PerRendererData] _VPerUnit ("Silhouette v per world unit (furniture)", Float) = 0.01
        [PerRendererData] _VBase ("Silhouette v of the floor line (furniture)", Float) = 0
        [PerRendererData] _BaseTex ("Floor line per column (furniture)", 2D) = "black" {}
        [PerRendererData] _BaseU0 ("Floor line columns: u0 (furniture)", Float) = 0
        [PerRendererData] _BaseUS ("Floor line columns: 1/du (furniture)", Float) = 1
        [PerRendererData] _BaseV0 ("Floor line columns: v0 (furniture)", Float) = 0
        [PerRendererData] _BaseVS ("Floor line columns: dv (furniture)", Float) = 1
        [PerRendererData] _BaseOn ("Floor line per column on (furniture)", Float) = 0
        _Rise ("Screen rise per unit of height (furniture)", Float) = 0.6
        [PerRendererData] _SilR ("Silhouette from R instead of A (furniture)", Float) = 0
        [PerRendererData] _FlatTop ("Deep low table: whole art at the top height (furniture)", Float) = 0
        [PerRendererData] _LvlCols ("Water level per column in the floor line G (furniture)", Float) = 0
        [PerRendererData] _LvlMax ("Water level of G = 1 (units, furniture)", Float) = 4
        [PerRendererData] _HTex ("Height per pixel (rail)", 2D) = "black" {}
        [PerRendererData] _HOn ("Height and level from textures (rail)", Float) = 0
        [PerRendererData] _HMax ("Height of R = 1 (units, rail)", Float) = 0.3
        [PerRendererData] _SilCut ("Silhouette as drawn / not drawn at this alpha (furniture)", Float) = 0
        [PerRendererData] _RoomTex ("Room art under lifted furniture (furniture)", 2D) = "black" {}
        [PerRendererData] _RoomOn ("Draw only on furniture pixels of the room art (furniture)", Float) = 0
        [PerRendererData] _RoomSx ("Room uv to world: scale x", Float) = 1
        [PerRendererData] _RoomSy ("Room uv to world: scale y", Float) = 1
        [PerRendererData] _RoomOx ("Room uv to world: offset x", Float) = 0
        [PerRendererData] _RoomOy ("Room uv to world: offset y", Float) = 0
        [PerRendererData] _RoomDx ("Room pixel size x (world)", Float) = 0.01
        [PerRendererData] _RoomDy ("Room pixel size y (world)", Float) = 0.01
        [PerRendererData] _FlX ("Clean floor min x (world)", Float) = 0
        [PerRendererData] _FlY ("Clean floor min y (world)", Float) = 0
        [PerRendererData] _FlTx ("Clean floor period x (0 = same column)", Float) = 0
        [PerRendererData] _FlTy ("Clean floor period y (0 = same row)", Float) = 0
        [PerRendererData] _ShX ("Shape rect min x (world, original place)", Float) = 0
        [PerRendererData] _ShY ("Shape rect min y (world, original place)", Float) = 0
        [PerRendererData] _ShW ("Shape rect width", Float) = 1
        [PerRendererData] _ShH ("Shape rect height", Float) = 1
        _FloorTol ("Floor difference tolerance (furniture)", Float) = 0.05
        _Quad ("Board width, height, feet from the bottom (0..1) (wade)", Vector) = (0.84, 1.75, 0.0857, 0)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" "CanUseSpriteAtlas" = "False" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _Noise;
            sampler2D _BaseTex;   // 家具の水面: 列ごとの床の線 (型の u の列ごとに、絵の一番下の v を _BaseV0・_BaseVS の範囲で 0..1)
            float _BaseU0, _BaseUS, _BaseV0, _BaseVS;   // 列の範囲 (u0・1/du) と床の線の範囲 (v0・dv)
            float _BaseOn, _LvlCols, _LvlMax, _SilCut;
            sampler2D _HTex;
            float _HOn, _HMax;
            sampler2D _FloorMask; // 部屋の絵の床の画素 (タイルと同じ範囲・1 = 床)
            float4 _MainTex_TexelSize, _FloorMask_TexelSize;
            float _FloorOn;
            sampler2D _FrontMask; // 影の中の写しだけ: 水より手前の家具の絵の形 (1 = 家具。視界の中では家具が水の上に描かれるので、写しもそこを抜く)
            float _FrontOn;
            sampler2D _MrpShadowTex; // 影のカメラの描き先 (視界の所はアルファ 0)
            float _ShadowOnly, _ShadowGain;
            float _MrpShadowOn; // 影の板が出ている間だけ 1
            // 確認用 (ブリッジの viewcheck だけが立てる): 1 = 描く画素を不透明の単色に・2 = 半透明の単色 (重ね塗りの数を読む)・3 = 描かない
            float _MrpDebugFlat;
            float _Mode, _WetLevel, _OutlinePx, _RimPx, _SprayEdge, _FaceScale;
            float _RUnits, _ShallowDepth, _Fog, _Caustic, _LineWave, _FaceView, _FoamW, _Shaft;
            fixed4 _Shallow, _Deep, _Outline, _Rim, _Abyss;
            float4 _Flow;
            sampler2D _FlowTex;
            float4 _FlowTex_TexelSize;
            float _FlowMax, _FlowStreak, _FlowFoam;
            float _Depth, _SubMax, _Lvl, _Cover, _SilR, _FaceH, _VPerUnit, _VBase, _Rise, _FlatTop;
            float4 _Body, _Quad;
            sampler2D _RoomTex;   // 家具の水面: 持ち上げた家具を描き込んだ部屋の絵 (_RoomOn = 1 の時だけ)
            float _RoomOn, _RoomSx, _RoomSy, _RoomOx, _RoomOy, _RoomDx, _RoomDy;
            float _FlX, _FlY, _FlTx, _FlTy, _ShX, _ShY, _ShW, _ShH, _FloorTol;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 world : TEXCOORD1; fixed4 color : COLOR; float4 screen : TEXCOORD2; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.world = mul(unity_ObjectToWorld, v.vertex).xy;
                o.color = v.color;
                o.screen = ComputeScreenPos(o.pos);
                return o;
            }

            // 水たまりのタイルの絵は端の画素がタイルの境目ちょうどの値 (隣のタイルの端と同じ値)。
            // 端の画素の真ん中から真ん中までを引くので、境目で隣と値がつながり縁に段が出ない
            float2 EdgeUv(float2 uv, float4 texel)
            {
                return uv * (1.0 - texel.xy) + texel.xy * 0.5;
            }

            // 細かいざらつきをならしたノイズ (G)。光の網の線がぎざぎざにならない
            float _CausticThin;
            float Soft(float2 p)
            {
                return tex2D(_Noise, p).g;
            }

            // 水面の高さ (ノイズ 2 枚を逆向きに流す)
            float Surface(float2 w)
            {
                float t = _Time.y;
                float a = tex2D(_Noise, w * 0.22 + t * float2(0.018, 0.011)).r;
                float b = tex2D(_Noise, w * 0.5 - t * float2(0.014, 0.022)).r;
                return a * 0.65 + b * 0.35;
            }

            // 計算した波 (WaterWaves.cs): xy = 水面の傾き・z = 曲がり (正 = 山 = 底に光が集まる)。窓の外と波の無い時は 0
            sampler2D _MrpWaveTex;
            float4 _MrpWaveRect;   // 左下 xy と 1 / 広さ (0 = 波なし)
            float _Glint, _WaveShade, _WaveGlint, _WaveFocus, _WaveBend;
            float3 Wave(float2 w)
            {
                float2 uv = (w - _MrpWaveRect.xy) * _MrpWaveRect.zw;
                float2 in2 = saturate(min(uv, 1.0 - uv) * 24.0) * step(1e-5, _MrpWaveRect.z);
                float3 s = tex2Dlod(_MrpWaveTex, float4(uv, 0, 0)).rgb * 255.0 - 128.0;
                return s * float3(1.0 / 212.0, 1.0 / 212.0, 1.0 / 24.0) * (in2.x * in2.y);
            }

            // 夕焼けの海: 海に近い水ほど、空を映した金色の照り返しが横縞に増え、海の際では海の色そのものになる
            // (色を混ぜると青と金の間が濁るので、縞の形で入れ替える)。_MrpSeaTex = 海への近さ (升ごと・1 = 海)
            sampler2D _MrpSeaTex;
            float4 _MrpSeaRect;   // 左下 xy と 1 / 広さ
            float4 _MrpSeaCol;    // rgb = 海の色・a = 効き (0 = 海の無い船)
            float SeaGlint(float2 w)
            {
                if (_MrpSeaCol.a < 0.01) return 0.0;
                float near = tex2Dlod(_MrpSeaTex, float4((w - _MrpSeaRect.xy) * _MrpSeaRect.zw, 0, 0)).r;
                float t = _Time.y;
                float a = tex2D(_Noise, float2(w.x * 0.16 + t * 0.012, w.y * 1.15 - t * 0.02)).r;
                float b = tex2D(_Noise, float2(w.x * 0.4 - t * 0.02, w.y * 2.6 + t * 0.03)).r;
                float n = a * 0.62 + b * 0.38;                    // 横に長い縞 (0.2〜0.8 くらい)
                float lvl = near * near * 0.95 + near * 0.12;     // 近いほど縞が太り、際では全部
                return smoothstep(0.86 - lvl * 0.95, 0.94 - lvl * 0.95, n) * saturate(near * 6.0) * _MrpSeaCol.a;
            }
            void Sunset(inout fixed4 c, float2 w)
            {
                float g = SeaGlint(w);
                c.rgb = lerp(c.rgb, _MrpSeaCol.rgb * (_ShadowOnly > 0.5 ? 0.32 : 1.0), g); // 影の中では、影の板の下の海と同じ暗さ
                c.a = lerp(c.a, 1.0, g * g);
            }

            // 崖の縁へ寄る水: 台地の水面と崖の水が同じ式を通り、縁の線の上で色・濃さ・筋がそろう (線の両側で別の絵に見えない)。
            // _MrpLipTex: R = 縁までの近さ × 越える水の勢い (1 = 縁の線の上)・G = 縄やはしごがある (水越しに見せる)
            sampler2D _MrpLipTex;
            float _CrestLine, _CrestCover, _CrestDark, _CrestThing;
            float4 _MrpLipRect;   // 左下 xy と 1 / 広さ
            float4 _MrpLipBed;    // rgb = 縁の近くで水の下に見える地の色・a = 効き (0 = 崖の水の無い船)
            float2 LipNear(float2 w)
            {
                if (_MrpLipBed.a < 0.5) return 0.0;
                return tex2Dlod(_MrpLipTex, float4((w - _MrpLipRect.xy) * _MrpLipRect.zw, 0, 0)).rg;
            }
            // 落ちる向きに伸びて流れる筋
            float FallLines(float2 w)
            {
                float t = _Time.y;
                return tex2D(_Noise, float2(w.x * 2.4, w.y * 0.35 + t * 0.9)).r * 0.6 + tex2D(_Noise, float2(w.x * 5.5 + 0.4, w.y * 0.7 + t * 1.5)).r * 0.4;
            }
            float LipDepth(float du, float k) { return lerp(du, clamp(du, 0.27, 0.6), k); }
            // 縁では下の地 (草と岩) の違いが透けないように、地の色を混ぜ込んで濃くする
            void Crest(inout fixed4 c, float2 lip, float n)
            {
                float k = lip.x;
                c.rgb = lerp(c.rgb, c.rgb * c.a + _MrpLipBed.rgb * (1.0 - c.a), k);
                c.a = lerp(c.a, lerp(max(c.a, _CrestCover), min(c.a, _CrestThing), lip.y), k);
                c.rgb = lerp(c.rgb, float3(0.84, 0.93, 1.0), smoothstep(0.5, 0.74, n) * k * k * k * _CrestLine); // 筋は縁のすぐ手前から
            }

            // 深さ du (単位) の水の色: 深いほど濃く底がかすむ・水面の照り返し・光の網・深い時の光の筋
            fixed4 Tint(float2 w, float du, out float murk)
            {
                float k = saturate((du - 0.03) / _ShallowDepth);
                fixed4 c = lerp(_Shallow, _Deep, k);
                // 深い水は底がかすむ: 暗い青緑へ寄せて不透明にする (浅い水たまりは変えない)
                murk = 1.0 - exp(-max(du - 0.12, 0.0) * _Fog);
                c.rgb = lerp(c.rgb, _Abyss.rgb, murk * 0.85);
                c.a = lerp(c.a, _Abyss.a, murk);

                // 水面の傾き → 照り返しと光の網
                float3 wave = Wave(w);
                w += wave.xy * _WaveBend * saturate(du * 3.0); // 波の下の模様は屈折で揺れる
                float e = 0.12;
                float h0 = Surface(w);
                float hx = Surface(w + float2(e, 0)) - h0;
                float hy = Surface(w + float2(0, e)) - h0;
                float3 n = normalize(float3(-hx * 6.0, -hy * 6.0, 1.0));
                float3 hv = normalize(float3(-0.45, 0.55, 1.0));  // 左上からの光と真上の目の中間
                float spec = smoothstep(0.86, 0.97, pow(saturate(dot(n, hv)), 24.0));
                float caustic = saturate((h0 - 0.5) * 2.2) * (1.0 - k);
                c.rgb += caustic * 0.1;
                // 光の網: 逆向きに流れる 2 枚の模様の差が 0 に近い所を細い筋にする。深くなると底まで届かず薄れる
                float t = _Time.y;
                float c1 = Soft(w * 0.3 + t * float2(0.031, 0.019));
                float c2 = Soft(w * 0.42 - t * float2(0.022, 0.037));
                float net = saturate(1.0 - abs(c1 - c2) * _CausticThin);
                net = net * net * (0.35 + 0.65 * net); // 芯は細く明るく、周りはにじむ
                c.rgb += net * _Caustic * smoothstep(0.06, 0.25, du) * (1.0 - murk * 0.7) * float3(0.6, 0.88, 1.0);
                // 頭まで沈む深さ: 水面から斜めに差し込む光の筋
                float sp = dot(w, float2(0.94, -0.33));
                float ray = tex2D(_Noise, float2(sp * 0.6 + t * 0.015, t * 0.008)).r;
                c.rgb += smoothstep(0.55, 0.85, ray) * smoothstep(0.7, 1.2, du) * _Shaft * 0.14 * float3(0.7, 0.95, 1.0);
                c.rgb = lerp(c.rgb, float3(1, 1, 1), spec * _Glint);
                c.a = saturate(c.a + spec * _Glint * 0.5);
                // 波: 左上の光を向いた面は明るく、裏は暗い。立った面の一部だけが光を返す。山の下の底には光が集まる
                float lit = dot(wave.xy, float2(0.63, -0.77));
                float gather = clamp(wave.z, -1.0, 2.0) * smoothstep(0.02, 0.15, du) * (1.0 - murk);
                float flash = smoothstep(0.2, 0.42, lit) * _WaveGlint;
                c.rgb *= 1.0 - saturate(-lit * _WaveShade) * 0.5;
                c.rgb = lerp(c.rgb, float3(0.74, 0.88, 1.0), saturate(lit * _WaveShade) * 0.62);
                c.rgb += gather * _WaveFocus * float3(0.7, 0.95, 1.0);
                c.rgb = lerp(c.rgb, float3(0.93, 0.98, 1.0), flash);
                c.a = saturate(c.a + flash * 0.4 + saturate(abs(lit) * _WaveShade) * 0.3); // 浅い所でも波の面は床の色に負けない
                Sunset(c, w);
                return c;
            }

            // 流れ: 流れの向きに伸びた筋を流す。画素ごとの向きで模様を回すと、流れが曲がる所で等高線のように歪むので、
            // 決まった 8 つの向きと 2 つの速さの模様を、流れに近い物どうしで混ぜる
            float Streak(float2 w, float turn, float speed)
            {
                float2 dir; sincos(turn * 0.78539816, dir.y, dir.x);
                // ゆるくうねらせる (まっすぐな線の束に見えない)
                float2 q = float2(dot(w, dir) - _Time.y * speed, dot(w, float2(-dir.y, dir.x)));
                // 流れの向きに長く (約 2.5 単位)・横に細い (約 0.3 単位) 筋。向きごとに模様の場所をずらす
                return smoothstep(0.52, 0.95, tex2Dlod(_Noise, float4(q * float2(0.13, 1.1) + turn * 0.37, 0, 0)).r);
            }

            void Current(inout fixed4 c, v2f i, float du)
            {
                // 流れの絵は周りに隣のタイルの升を 1 列ずつ持つ (n = タイルの升 + 2)
                float n = 1.0 / _FlowTex_TexelSize.x;
                float2 v = (tex2D(_FlowTex, (i.uv * (n - 2.0) + 1.0) / n).rg - 0.5) * (2.0 * _FlowMax);
                float sp = length(v);
                if (sp < 0.03) return;
                float turn = min(atan2(v.y, v.x) / 0.78539816, 3.999);
                float t0 = floor(turn), mixTurn = smoothstep(0.2, 0.8, turn - t0), quick = smoothstep(0.8, 2.2, sp);
                float t1 = t0 + 1.0 > 3.5 ? t0 - 7.0 : t0 + 1.0; // -4〜3 の 8 つで 1 周
                float2 w = i.world + (tex2Dlod(_Noise, float4(i.world * 0.16 + _Time.y * float2(0.02, -0.015), 0, 0)).g - 0.5) * float2(0.9, -0.7) + Wave(i.world).xy * 0.4;
                float s = lerp(lerp(Streak(w, t0, 0.7), Streak(w, t1, 0.7), mixTurn), lerp(Streak(w, t0, 2.4), Streak(w, t1, 2.4), mixTurn), quick);
                // 途切れ途切れの泡の線にする
                s *= smoothstep(0.35, 0.65, tex2Dlod(_Noise, float4(i.world * 0.55 - _Time.y * 0.03, 0, 0)).g);
                float k = saturate(sp / (_FlowMax * 0.5));
                float lane = s * k * smoothstep(0.02, 0.1, du);
                // 速い所は筋が太り白く泡立つ
                float foam = s * saturate((sp - _FlowMax * 0.4) / (_FlowMax * 0.5));
                c.rgb = lerp(c.rgb, float3(0.8, 0.91, 1.0), saturate(lane * _FlowStreak + foam * _FlowFoam));
                c.a = saturate(c.a + lane * _FlowStreak * 0.3 + foam * _FlowFoam * 0.5);
            }

            fixed4 Puddle(v2f i, float4 data)
            {
                float du = data.r * _RUnits;                      // 深さ (単位)
                float wv = data.b - _WetLevel;                    // 濡れた升をならした値 (深さの低い線は升の形の階段になる)
                float inside = wv / max(fwidth(wv), 1e-5);       // 縁から内側へ何画素か
                float vis = smoothstep(0.35, 0.65, data.g);
                // 床マスクの縁 (家具・壁の絵の輪郭) から内側へ何画素か。マスクはならしてあるので、
                // 半分の値の線を画面の画素の幅で切ると拡大しても升目の段が出ない
                float wet = inside;
                float faceIn = -1.0, face = 0.0, ex = 0.0;
                if (_FloorOn > 0.5)
                {
                    float m = tex2D(_FloorMask, EdgeUv(i.uv, _FloorMask_TexelSize)).r - 0.5;
                    float mIn = m / max(fwidth(m), 1e-4);
                    wet = min(inside, mIn);
                    // 壁の面: 水面の線 (A の 0.5) より下で、床の外
                    // 水面は揺れているので、壁に当たる線も上下に波打つ
                    float wave = tex2D(_Noise, float2(i.world.x * 0.35 + _Time.y * 0.04, _Time.y * 0.025)).r - 0.5;
                    ex = (data.a - 0.5) * 255.0 / _FaceScale + wave * _LineWave * 2.0;
                    faceIn = ex / max(fwidth(ex), 1e-4);
                    face = data.a > 0.0 ? saturate(faceIn + 0.5) * saturate(0.5 - mIn) : 0.0;
                    // 壁の手前の水は斜めに見通すので、同じ深さの床より厚く見える
                    du = lerp(du, ex + _FaceView, face);
                }
                // 床の縁と壁の面は足し合わせてつなぐ (max だと床の縁ちょうどで両方 0.5 になり、半分透けた線が出る)
                float body = saturate(saturate(wet + 0.5) + face); // 縁を 1 画素でぼかす
                if (body * vis <= 0.001) return 0;

                float murk, t = _Time.y;
                float2 lipAt = LipNear(i.world);
                float crest = lipAt.x, hem = 1.0 - saturate(crest * 2.0); // 水が落ちていく縁には縁の線を引かない
                fixed4 c = Tint(i.world, LipDepth(du, crest), murk);
                Current(c, i, du);
                if (crest > 0.004) Crest(c, lipAt, FallLines(i.world));

                // 縁: 外側に細い濃い輪郭・その内に明るい縁
                // 家具・壁に当たった所は絵の黒い輪郭があるので、濃い輪郭は描かず明るい縁だけ付ける
                float rim = saturate(1.0 - (inside - _OutlinePx) / _RimPx) * step(_OutlinePx, inside);
                // 家具・壁の縁の明るい線は浅い水が縁に当たる所だけ。深くなると縁は水の下に沈み、線が輪郭をなぞって浮いて見える
                rim = max(rim, saturate(1.0 - wet / _RimPx) * 0.7 * (1.0 - smoothstep(0.05, 0.18, du)));
                rim *= (1.0 - face) * hem;                        // 壁の面の上は床の縁の線を引かない
                c = lerp(c, _Rim, rim * _Rim.a * 0.8);
                if (inside < _OutlinePx && face < 0.5) c = lerp(_Outline, c, max(SeaGlint(i.world), 1.0 - hem)); // 海とつながる縁には輪郭を引かない
                // 壁に這い上がった水面の線: 明るい縁と、その下のちぎれた泡の帯
                float lip = saturate(1.0 - faceIn / _RimPx) * face;
                float fn = tex2D(_Noise, float2(i.world.x * 2.2 + t * 0.12, ex * 6.0 - t * 0.05)).r;
                float foam = saturate(1.0 - ex / _FoamW) * smoothstep(0.42, 0.62, fn) * face;
                c.rgb = lerp(c.rgb, float3(0.92, 0.97, 1.0), foam * 0.75);
                c.a = max(c.a, foam * 0.9);
                c = lerp(c, _Rim, lip * _Rim.a);
                c.a *= body * vis * i.color.a;
                c.rgb *= i.color.rgb; // 灯りの色 (暗い別の空間の水は、そこの灯りで染める・船の水は白)
                return c;
            }

            fixed4 Wade(v2f i)
            {
                // 絵は束ねて描かれると物体の行列が無くなるので、足元からの位置は板の UV から出す
                float2 p = (i.uv - float2(0.5, _Quad.z)) * _Quad.xy;
                float d = _Depth, t = _Time.y;
                float W = _Body.x, top = _Body.y, ry = _Body.w;
                float sub = saturate((d - top) / 0.08);          // 頭まで沈んだか
                float H = top + _Body.z * sub;
                // 体の形: 上の角を大きく丸めた縦長の四角 (足元 0〜H・幅 ±W)。足元の角は小さく丸める
                float r = p.y > H * 0.5 ? W * 0.9 : 0.05;
                float2 e = abs(p - float2(0.0, H * 0.5)) - (float2(W, H * 0.5) - r);
                float sd = length(max(e, 0.0)) + min(max(e.x, e.y), 0.0) - r;
                float px = max(fwidth(p.y), 1e-4);
                float sil = saturate(0.5 - sd / (px * 1.5));
                // 形は体の近似なので、外周は少しずつ薄くして体の外に出た所が水の二重の四角に見えないようにする
                float fade = saturate(-sd / 0.05);
                // 体に当たる水面の線: 体の手前ほど画面で下に来るので、真ん中が輪の縦の半径ぶん下がる
                float xr = saturate(abs(p.x) / (W + 0.08));
                float wave = (tex2D(_Noise, float2(i.world.x * 0.9 + t * 0.05, t * 0.03)).r - 0.5) * _LineWave * 2.0;
                float ex = d - ry * sqrt(1.0 - xr * xr) + wave - p.y;   // 水面の線から下へ何単位か
                float under = saturate(ex / px + 0.5);
                float murk;
                fixed4 c = Tint(i.world, max(ex, 0.0) + _FaceView, murk);
                c.a = min(c.a, _SubMax);
                // 水面の線の明るい縁と、その下のちぎれた泡の帯
                float lip = saturate(1.0 - abs(ex) / (px * _RimPx)) * (1.0 - sub);
                float fn = tex2D(_Noise, float2(i.world.x * 2.2 + t * 0.12, ex * 6.0 - t * 0.05)).r;
                float foam = saturate(1.0 - ex / _FoamW) * smoothstep(0.42, 0.62, fn) * (1.0 - sub) * under;
                c.rgb = lerp(c.rgb, float3(0.92, 0.97, 1.0), foam * 0.75);
                c.a = max(c.a, foam * 0.9);
                c = lerp(c, _Rim, lip * _Rim.a);
                c.a *= fade * max(under, lip);
                // 体のまわりの水面の輪 (後ろ半分は体に隠れる)。泡でちぎれ、ゆっくり回る
                float2 rr = (p - float2(0.0, d)) / float2(W + 0.1, ry + 0.04);
                float re = length(rr) - 1.0;
                float ring = saturate(1.0 - abs(re) / max(fwidth(re), 1e-4) / 1.6);
                float rn = tex2D(_Noise, float2(atan2(rr.y, rr.x) * 0.5 + t * 0.06, t * 0.05 + d)).r;
                ring *= smoothstep(0.32, 0.55, rn) * (1.0 - sub) * step(0.03, d) * (rr.y < 0.0 ? 1.0 : 1.0 - sil);
                c.rgb = lerp(c.rgb, float3(0.92, 0.97, 1.0), ring);
                c.a = max(c.a, ring * 0.85);
                // 沈んだ体から昇る泡
                float bub = 0.0;
                for (int k = 0; k < 3; k++)
                {
                    float sp = 0.45 + k * 0.13, ph = t * sp + k * 0.37, f = frac(ph);
                    float rnd = frac(sin(floor(ph) * 7.13 + k * 12.9) * 43758.5);
                    float2 bc = float2((rnd - 0.5) * W * 1.2 + sin(t * 3.0 + k * 2.1) * 0.03, top * 0.85 + f * (d - top * 0.85));
                    float br = 0.022 + 0.012 * k;
                    float bd = length(p - bc);
                    float o = saturate(1.0 - abs(bd - br) / (px * 1.3)) + saturate(1.0 - length(p - bc - br * float2(-0.35, 0.35)) / (px * 1.5));
                    bub = max(bub, saturate(o) * (1.0 - f * 0.5));
                }
                bub *= sub;
                c.rgb = lerp(c.rgb, float3(0.9, 0.97, 1.0), bub);
                c.a = max(c.a, bub * 0.8);
                c.a *= i.color.a;
                c.rgb *= i.color.rgb; // 灯りの色 (水たまりと同じ)
                return c;
            }

            static const float FallTint = 0.8;   // 落ち切った滝の地の色のうち水たまりの色の割合

            fixed4 Spray(v2f i, float4 data)
            {
                float d = data.r;
                float foam = data.g;
                float fw = max(fwidth(d), 1e-5);
                float inside = (d - _SprayEdge) / fw;
                float body = saturate(inside + 0.5);
                if (body <= 0.001) return 0;

                float2 f = normalize(_Flow.xy + 1e-5);
                float2 p = float2(-f.y, f.x);
                float s = dot(i.world, f), t = dot(i.world, p);
                // 流れに沿って伸びた筋を流す (2 枚重ね)
                float n1 = tex2D(_Noise, float2(t * 5.0, s * 0.45 - _Time.y * 2.2)).r;
                float n2 = tex2D(_Noise, float2(t * 9.0 + 0.37, s * 0.8 - _Time.y * 3.1)).r;
                float streak = saturate((n1 * 0.6 + n2 * 0.4 - 0.5) * 3.5);
                float dense = saturate(d);
                // 薄い所は透けた水色・濃い所 (芯) は深い青。筋と泡だけ白
                float3 water = lerp(float3(0.55, 0.82, 1.0), float3(0.3, 0.6, 0.95), saturate(dense * 1.2 - 0.2));
                // 深さのある水は水たまりと同じ色
                float du = data.b * 2.0;
                float pool = 1.0 - data.a;
                float murk;
                fixed4 tint = Tint(i.world, du, murk);
                // 縁から落ちた水 (深さがある) の地の色は落ちた後も元の水たまりの色。落ちるほど少しだけ噴き出しの水色へ寄せる
                water = lerp(water, tint.rgb, du > 0.001 ? lerp(FallTint, 1.0, pool) : pool);
                float white = saturate((foam * 0.85 + streak * 0.55) * (1.0 - pool));
                fixed4 c;
                c.rgb = lerp(water, float3(1, 1, 1), white);
                c.a = lerp(lerp(0.35, 0.85, saturate(dense * 0.9 + white * 0.3)), saturate(tint.a + white * 0.3), pool);
                // 縁: 薄い青の線 (水の膜の縁が光を曲げて暗く見える)。水たまりとつながる所 (深さのある所) は引かない
                float edge = saturate(1.0 - inside / 1.3) * (1.0 - pool);
                c.rgb = lerp(c.rgb, float3(0.3, 0.52, 0.82), edge * 0.8);
                c.a = max(c.a, edge * 0.85);
                c.a *= body * i.color.a;
                return c;
            }

            float Silhouette(float4 s) { return _SilR > 0.5 ? s.r * s.a : s.a; }

            // 持ち上げた家具の見分け (TerrainSprite の _UseDamage = 7 と同じ式): 部屋の絵がその場所のきれいな床の色のままなら床
            float2 RoomUv(float2 ow) { return (ow - float2(_RoomOx, _RoomOy)) / float2(_RoomSx, _RoomSy); }

            float3 RoomFloorAt(float2 ow)
            {
                float2 o = float2(_FlX, _FlY), t = max(float2(_FlTx, _FlTy), 1e-5);
                float2 rep = o + frac((ow - o) / t) * t;
                float2 fw = float2(_FlTx > 0 ? rep.x : ow.x, _FlTy > 0 ? rep.y : ow.y);
                return tex2Dlod(_RoomTex, float4(RoomUv(fw), 0, 0)).rgb;
            }

            bool RoomIsFloor(float2 ow)
            {
                fixed4 c = tex2Dlod(_RoomTex, float4(RoomUv(ow), 0, 0));
                if (c.a < 0.5) return true;
                float3 d = abs(c.rgb - RoomFloorAt(ow));
                return max(d.r, max(d.g, d.b)) < _FloorTol;
            }

            // 家具が床に落とす影か: その場所の床の色を一様に暗くした色 (床の色との比が 3 色でそろっている)
            bool RoomIsShadow(float2 ow)
            {
                float3 c = tex2Dlod(_RoomTex, float4(RoomUv(ow), 0, 0)).rgb, f = RoomFloorAt(ow);
                float k = dot(c, f) / max(dot(f, f), 1e-4);
                float3 d = abs(c - f * k);
                return k > 0.25 && k < 0.97 && max(d.r, max(d.g, d.b)) < _FloorTol;
            }

            // 型 (広げた四角の uv) の画素が家具の絵か。床の模様の手描きのずれ (細い線) は上下左右の 3 つ以上も床でない画素だけ家具
            bool OnFurniture(float2 uv)
            {
                float2 ow = float2(_ShX, _ShY) + uv * float2(_ShW, _ShH);
                if (RoomIsFloor(ow)) return false;
                float2 dx = float2(_RoomDx, 0), dy = float2(0, _RoomDy);
                int n = (RoomIsFloor(ow + dx) ? 0 : 1) + (RoomIsFloor(ow - dx) ? 0 : 1)
                      + (RoomIsFloor(ow + dy) ? 0 : 1) + (RoomIsFloor(ow - dy) ? 0 : 1);
                return n >= 3;
            }

            fixed4 Submerge(v2f i)
            {
                float4 shape = tex2D(_MainTex, i.uv);
                float sil = Silhouette(shape);
                if (sil <= 0.003) return 0;
                if (_SilCut > 0.0) sil = step(_SilCut, sil); // 床マスクと同じ閾値で「絵がある」画素だけ (半透明の金網の隙間は床の水が描く)
                // 型の中の床の画素と、当たり判定の外で家具が床に落とす影の画素は床の水が描く (切り抜きも描かない) ので板は描かない
                if (_RoomOn > 0.5)
                {
                    if (!OnFurniture(i.uv)) return 0;
                    if (shape.g < 0.5 && RoomIsShadow(float2(_ShX, _ShY) + i.uv * float2(_ShW, _ShH))) return 0;
                }
                // 床の線: 列ごと (斜めに置いた箱や形の崩れた家具は、列ごとに絵の下の縁が違う)。無ければ絵全体の一番下
                float vb = _VBase;
                float lvl = _Lvl;
                if (_BaseOn > 0.5)
                {
                    float4 bc = tex2Dlod(_BaseTex, float4(saturate((i.uv.x - _BaseU0) * _BaseUS), 0.5, 0, 0));
                    vb = _BaseV0 + bc.r * _BaseVS;
                    if (_LvlCols > 0.5)
                    {
                        vb = _BaseV0 + (bc.r * (65280.0 / 65535.0) + bc.b * (255.0 / 65535.0)) * _BaseVS; // 床の線は R (上位) と B (下位) の 16 ビット
                        lvl = bc.g * _LvlMax;
                        if (lvl < 0.004) return 0;
                    }
                }
                float h = clamp((i.uv.y - vb) / (_VPerUnit * _Rise), 0.0, _FaceH); // この画素の高さ (単位)
                if (_FlatTop > 0.5) h = _FaceH;
                if (_HOn > 0.5)
                {
                    float2 q = float2((i.uv.x - _BaseU0) * _BaseUS, (i.uv.y - _BaseV0) / _BaseVS);
                    lvl = tex2Dlod(_BaseTex, float4(q, 0, 0)).g * _LvlMax;
                    if (lvl < 0.004) return 0;
                    h = tex2Dlod(_HTex, float4(q, 0, 0)).r * _HMax;
                }
                float t = _Time.y, sub = _Cover;
                float onTop = step(_FaceH - 1e-4, h);
                float px = max(fwidth(i.world.y), 1e-4);
                float wave = (tex2D(_Noise, float2((i.world.x + i.world.y * _HOn) * 0.9 + t * 0.05, t * 0.03)).r - 0.5) * _LineWave * (2.0 - 1.5 * _HOn);
                float ex = lvl + wave * (1.0 - onTop) - h;   // この画素の上の水の厚さ
                float under = saturate(ex / px + 0.5);
                float murk;
                // 前面は斜めに見るので壁の面と同じく厚みを足す。天板は真上から見るので水の厚さだけ
                float face = 1.0 - onTop;
                fixed4 c = Tint(i.world, max(ex, 0.0) + _FaceView * face, murk);
                c.a = min(c.a, _SubMax);
                // 前面に当たる水面の線の明るい縁と、その下のちぎれた泡の帯
                float lip = saturate(1.0 - abs(ex) / (px * _RimPx)) * face;
                if (_HOn > 0.5)
                {
                    // 高さの変わらない横棒の上には水際の線が無い: 水位が近づくにつれて全体が薄くかぶっていく
                    float slope = saturate(fwidth(h) / px * 1.6 - 0.4);
                    lip *= slope;
                    under = lerp(smoothstep(-0.02, 0.035, ex), under, slope);
                }
                float fn = tex2D(_Noise, float2((i.world.x + i.world.y * _HOn) * 2.2 + t * 0.12, ex * 6.0 - t * 0.05)).r;
                float foam = saturate(1.0 - ex / _FoamW) * smoothstep(0.42, 0.62, fn) * face * under;
                c.rgb = lerp(c.rgb, float3(0.92, 0.97, 1.0), foam * 0.75);
                c.a = max(c.a, foam * 0.9);
                c = lerp(c, _Rim, lip * _Rim.a);
                c.a *= sil * max(under, lip);
                // 天板に乗り始めた水は一面に一度には広がらない: まだらに濡れた所が沈むにつれてつながる
                float n = tex2D(_Noise, i.world.xy * 0.7).r;
                c.a *= lerp(1.0, smoothstep(n - 0.06, n + 0.06, sub * 1.12 - 0.06), onTop);
                return c;
            }

            // 崖を流れる水 (native/src/water_cliff.cpp が描く値): R = 厚み (1 = 0.8 単位)・G = 白さ・B = 岩の濡れ・A = 水のある割合
            fixed4 Cliff(v2f i)
            {
                float4 d = tex2D(_MainTex, i.uv);
                float2 lipAt = LipNear(i.world);
                float t = _Time.y, murk, crest = lipAt.x;
                fixed4 w = Tint(i.world, LipDepth(d.r * 0.8, crest), murk);
                // 薄れていく所は、下へ流れる縦の筋の形に裂ける
                float n = FallLines(i.world);
                float cov = smoothstep(n * 0.6 - 0.1, n * 0.6 + 0.3, d.a) * lerp(1.0, d.a, lipAt.y);
                // 岩の上の白さは流れの筋に沿ってむらになり、下の水面の泡 (岩が無い = 濡れが 0) は丸くちぎれてゆっくり漂う
                float f1 = tex2D(_Noise, i.world * float2(0.55, 0.95) + t * float2(0.03, -0.02)).r, f2 = tex2D(_Noise, i.world * float2(1.3, 2.2) - t * float2(0.04, 0.03)).r;
                float drift = smoothstep(0.62 - d.g * 0.5, 0.86 - d.g * 0.5, f1 * 0.6 + f2 * 0.4), rock = max(saturate(d.b * 5.0), saturate(crest * 2.0));
                float white = saturate(lerp(d.g * drift * 1.1, d.g * (0.55 + 0.75 * n), rock));
                Crest(w, lipAt, n);
                w.rgb = lerp(w.rgb, float3(0.84, 0.93, 1.0), white * 0.85);
                w.a = saturate(max(w.a, 0.42 * rock) + white * 0.45) * lerp(saturate(white * 1.6), cov, rock);
                float under = 0.3 * saturate(d.b * 1.6) * (1.0 - w.a), a = w.a + under;
                fixed4 c = fixed4((w.rgb * w.a + float3(0.15, 0.13, 0.23) * under) / max(a, 1e-3), a);
                return c * i.color;
            }

            // 床下の穴の水 (native/src/water_pit.cpp が描く値): B の上半分 = 溜まった水。残りは崖の水と同じ
            fixed4 Pit(v2f i)
            {
                float4 d = tex2D(_MainTex, i.uv);
                float t = _Time.y, murk, pool = smoothstep(0.55, 0.8, d.b), rock = saturate(d.b * 8.0) * (1.0 - pool);
                fixed4 w = Tint(i.world, d.r * 0.8, murk);
                float n = tex2D(_Noise, float2(i.world.x * 2.4, i.world.y * 0.35 + t * 0.9)).r * 0.6 + tex2D(_Noise, float2(i.world.x * 5.5 + 0.4, i.world.y * 0.7 + t * 1.5)).r * 0.4;
                float cov = smoothstep(n * 0.6 - 0.1, n * 0.6 + 0.3, d.a);
                float f1 = tex2D(_Noise, i.world * float2(0.55, 0.95) + t * float2(0.03, -0.02)).r, f2 = tex2D(_Noise, i.world * float2(1.3, 2.2) - t * float2(0.04, 0.03)).r;
                float drift = smoothstep(0.62 - d.g * 0.5, 0.86 - d.g * 0.5, f1 * 0.6 + f2 * 0.4), lines = 0.55 + 0.75 * n;
                float white = saturate(d.g * lerp(lines, drift * 0.9 + lines * 0.15, pool));
                w.rgb = lerp(w.rgb, float3(0.84, 0.93, 1.0), white * 0.85);
                w.a = saturate(max(w.a, 0.42 * rock) + white * 0.45) * lerp(cov * saturate(rock + white), 1.0, pool);
                float under = 0.3 * rock * smoothstep(0.13, 0.22, d.b) * (1.0 - w.a), a = w.a + under; // 光る物の濡れ (B が 0.13 まで) は黒ずませない
                fixed4 c = fixed4((w.rgb * w.a + float3(0.15, 0.13, 0.23) * under) / max(a, 1e-3), a);
                return c * i.color;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 c;
                if (_Mode > 4.5) c = Pit(i);
                else if (_Mode > 3.5) c = Cliff(i);
                else if (_Mode > 2.5) c = Submerge(i);
                else if (_Mode > 1.5) c = Wade(i);
                else
                {
                    float4 data = tex2D(_MainTex, _Mode < 0.5 ? EdgeUv(i.uv, _MainTex_TexelSize) : i.uv);
                    c = _Mode < 0.5 ? Puddle(i, data) : Spray(i, data);
                }
                // 影の手前の写し: 影の所だけに出す
                if (_ShadowOnly > 0.5)
                {
                    // 崖の縁では、台地の水面と崖の水の写しを同じ明るさ・同じ濃さにそろえる
                    float crest = _Mode < 0.5 || (_Mode > 3.5 && _Mode < 4.5) ? LipNear(i.world).x : 0.0;
                    c.rgb *= lerp(1.0, _CrestDark / max(i.color.rgb, 0.05), crest);
                    c.a *= tex2Dlod(_MrpShadowTex, float4(i.screen.xy / i.screen.w, 0, 0)).a * lerp(_ShadowGain, 1.0, crest) * _MrpShadowOn;
                    // 家具の水面の板は絵の uv の範囲 (床の線と同じ) を型の 0..1 にしてある
                    float2 fuv = _Mode > 2.5 ? float2((i.uv.x - _BaseU0) * _BaseUS, (i.uv.y - _BaseV0) / _BaseVS) : i.uv;
                    if (_FrontOn > 0.5) c.a *= 1.0 - tex2D(_FrontMask, fuv).r;
                }
                if (_MrpDebugFlat > 0.5)
                {
                    if (_MrpDebugFlat > 2.5 || c.a < 0.03) return 0;
                    return fixed4(1, 0, 1, _MrpDebugFlat > 1.5 ? 0.5 : 1.0);
                }
                return c;
            }
            ENDCG
        }
    }
}
