// 化物の遺影の「現像」: 立ち絵を塗り分けのまま撮った元の絵 (MournPhotos が焼く) から、古い写真館の白黒写真を 1 枚作る。
// 元の絵は横に人・縦に 3 段: 0 = 体 (赤 = 体の色・青 = 影の色・緑 = バイザー・黒 = 輪郭の線) / 1 = 体の後ろの帽子 / 2 = 体の前の着せ替え。
// 絵の平らな塗りと太い線が残ると写真に見えないので、線はまわりの地の明るさで埋め、輪郭から膨らませた丸みに左上の灯りを当てる。
// 顔 (バイザー) の所は空っぽの穴で、右下に穴の内側の壁だけが見える。
// 出す絵: 写真の明るさだけ (褪せ・粒子・周りの沈みは、貼る側の FlightToon の材質 19 が写真ごとに足す)
Shader "MRP/MournPrint"
{
    Properties
    {
        _MainTex ("Sprite", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "Queue" = "Geometry" "RenderType" = "Opaque" }
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MrpMournRaw;
            float4 _MrpMournRaw_TexelSize;
            float4 _MrpMournLum[8]; // 人ごと: x = 体の色の明るさ・y = 影の色の明るさ
            float _MrpMournCells;   // 人数
            #define CELL_ASPECT 1.2 // 元の絵の 1 人の升の横 ÷ 縦
            #define PHOTO_W 0.79    // 写真の横 ÷ 縦
            #define TAPS 18

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(float4 vertex : POSITION, float2 uv : TEXCOORD0)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex);
                o.uv = uv;
                return o;
            }

            // 位置 p は升の真ん中から (単位 = 升の高さ)。隣の人と隣の段を拾わないように升の中へ留める
            float4 Raw(float who, float row, float2 p, float lod)
            {
                float2 q = float2(p.x / CELL_ASPECT, p.y) + 0.5;
                float2 m = exp2(lod) * 0.5 * _MrpMournRaw_TexelSize.xy * float2(_MrpMournCells, 3.0);
                q = clamp(q, m, 1.0 - m);
                return tex2Dlod(_MrpMournRaw, float4((who + q.x) / _MrpMournCells, (row + q.y) / 3.0, 0.0, lod));
            }

            // ひまわりの並びの i 番目の点 (半径 0..1)
            float2 Spiral(int i)
            {
                float a = i * 2.39996;
                return sqrt((i + 0.5) / TAPS) * float2(cos(a), sin(a));
            }

            float LodOf(float sigma) { return max(0.0, log2(sigma * 0.9 * _MrpMournRaw_TexelSize.w / 3.0)); }

            // 絵を sigma でぼかした濃さ (z) と、その傾き (xy)。ch = 見る成分
            float3 Soft(float who, float row, float2 p, float sigma, float4 ch)
            {
                float lod = LodOf(sigma), w = 0.0, ww = 0.0, v = 0.0;
                float2 g = 0.0;
                for (int i = 0; i < TAPS; i++)
                {
                    float2 o = Spiral(i) * 2.1;
                    float k = exp(-0.5 * dot(o, o));
                    float a = dot(Raw(who, row, p + o * sigma, lod), ch);
                    w += k; ww += k * dot(o, o) * 0.5;
                    v += k * a; g += k * a * o;
                }
                return float3(g / (ww * sigma), v / w);
            }

            // 輪郭から膨らませた丸みに当たる灯り
            float Lit(float who, float row, float2 p, float size, float depth)
            {
                float3 a = Soft(who, row, p, size * 0.25, float4(0, 0, 0, 1));
                float3 b = Soft(who, row, p, size * 0.5, float4(0, 0, 0, 1));
                float3 c = Soft(who, row, p, size, float4(0, 0, 0, 1));
                float h = 0.02 + 0.25 * saturate(a.z * 2.0 - 1.0) + 0.35 * saturate(b.z * 2.0 - 1.0) + 0.55 * saturate(c.z * 2.0 - 1.0);
                float2 g = 0.5 * a.xy * step(0.5, a.z) + 0.7 * b.xy * step(0.5, b.z) + 1.1 * c.xy * step(0.5, c.z);
                g *= depth * 0.5 / sqrt(h);
                float3 n = normalize(float3(-g, 1.0));
                return saturate(dot(n, normalize(float3(-0.45, 0.55, 0.7))));
            }

            // 着せ替え: 太い線を近くの地の明るさで埋めて、同じ灯りで照らす。戻り = 明るさ・濃さ
            float2 Worn(float who, float row, float2 p)
            {
                float a = Raw(who, row, p, 0.5).a;
                if (a < 0.004) return 0.0;
                // 内側の輪 = 細い線・外側の輪 = 絵の外まわりの太い線。届く中で明るい所を選ぶ
                float w = 1e-5, v = 0.0;
                for (int i = 0; i < TAPS * 2; i++)
                {
                    float2 o = Spiral(i % TAPS) * (i < TAPS ? 0.028 : 0.062);
                    float4 c = Raw(who, row, p + o, i < TAPS ? 1.2 : 2.0);
                    float l = dot(c.rgb, float3(0.3, 0.59, 0.11)) / max(c.a, 0.1);
                    float k = exp(-dot(o, o) * 700.0) * c.a * pow(l + 0.03, 3.0);
                    w += k; v += k * l;
                }
                float4 m = Raw(who, row, p, 0.8);
                // 線でない所は元の濃淡を残す (何の着せ替えか分かるように)
                float own = dot(m.rgb, float3(0.3, 0.59, 0.11)) / max(m.a, 0.1);
                float fill = v / w;
                float worn = lerp(fill * 0.94, own, smoothstep(0.45, 0.75, own / max(fill, 0.02)));
                // 黒い着せ替えも布や革の厚みが見えるように、暗い側を持ち上げる
                worn = 0.13 + 0.72 * pow(worn, 0.8);
                float lit = Lit(who, row, p, 0.04, 0.06);
                return float2(worn * (0.36 + 0.9 * lit), smoothstep(0.3, 0.7, a));
            }

            // 顔の所の形 (バイザーとその縁)
            float Face(float who, float2 p)
            {
                float v = 0.0;
                for (int i = 0; i < 8; i++)
                {
                    float a = i * 0.7854;
                    float4 c = Raw(who, 0.0, p + float2(cos(a), sin(a)) * 0.007, 0.5);
                    v += max(c.g - max(c.r, c.b), min(c.r, min(c.g, c.b)));
                }
                return smoothstep(0.05, 0.14, v / 8.0);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float cell = i.uv.x * _MrpMournCells;
                float who = min(floor(cell), _MrpMournCells - 1.0);
                float2 u = float2(cell - who, i.uv.y);
                float2 p = (u - 0.5) * float2(PHOTO_W, 1.0);

                // 写真館の幕: 頭の後ろが明るく、足元と右へ沈む
                float2 bd = float2((u.x - 0.5) * 1.6 - 0.1, 0.55 - u.y);
                float g = 0.56 - 0.36 * min(bd.x * bd.x + bd.y * bd.y * 1.6, 1.2);
                g *= 1.0 - 0.35 * Soft(who, 0.0, p + float2(-0.045, 0.034), 0.04, float4(0, 0, 0, 1)).z;

                float2 back = Worn(who, 1.0, p);
                g = lerp(g, back.x * 0.8, back.y);

                float body = smoothstep(0.3, 0.7, Raw(who, 0.0, p, 0.5).a);
                if (body > 0.002)
                {
                    float r = Soft(who, 0.0, p, 0.034, float4(1, 0, 0, 0)).z, b = Soft(who, 0.0, p, 0.034, float4(0, 0, 1, 0)).z;
                    float bare = 0.40 + 0.45 * lerp(_MrpMournLum[(int)who].y, _MrpMournLum[(int)who].x, saturate((r + 0.002) / (r + b + 0.004)));
                    float tone = bare * (0.34 + 0.9 * Lit(who, 0.0, p, 0.073, 0.116));
                    // 帽子が落とす影
                    tone *= 1.0 - 0.5 * Soft(who, 2.0, p + float2(-0.01, 0.017), 0.0146, float4(0, 0, 0, 1)).z;
                    // 顔の穴: 奥の口は左上へずれて見えるので、右下に内側の壁が残る。壁は奥へ行くほど暗い
                    float f = Face(who, p);
                    float near = Face(who, p + float2(0.013, -0.013)), far = Face(who, p + float2(0.034, -0.034));
                    float wall = (1.0 - far) * (0.16 + 0.40 * (1.0 - near));
                    // 口のまわりの肉は穴へ巻き込んで暗む
                    float rim = Soft(who, 0.0, p, 0.022, float4(-0.5, 1, -0.5, 0)).z;
                    tone *= 1.0 - 0.45 * saturate(rim * 2.5);
                    tone = lerp(tone, 0.008 + bare * wall, f);
                    g = lerp(g, tone, body);
                }
                float2 front = Worn(who, 2.0, p);
                g = lerp(g, front.x, front.y);
                return fixed4(g, g, g, 1.0);
            }
            ENDCG
        }
    }
}
