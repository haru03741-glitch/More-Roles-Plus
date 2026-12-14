// 船の床を走る大きなひび (帯の網目)。進む所までの時刻を頂点に持ち、その時刻になった所から開いていく (毎フレームの書き換えは要らない)。
//   頂点: 真ん中の線の点・NORMAL = 帯の横の向き xy と半幅 z・uv = 横 (-1..1) と道のり・uv2 = 現れる時刻 と縁の種
// 溝に見えるよう、光の当たる下の縁・見えている奥側の壁・底の 3 段で塗る。底からは船の外の赤い明かりが漏れる (_Glow)。
// _MrpHullLoad = 船内の物が押される力 (xy) と大きさ (z) と今の時刻 (w)。力が掛かると開き、抜けると閉じる。
// 穴の中に描かない判定は MRP/TerrainSprite のひびの板と同じ (家具は道筋の側で避ける)。
Shader "MRP/HullCrack"
{
    Properties
    {
        _Noise ("Edge Noise", 2D) = "gray" {}
        _Cells ("Break Cells", 2D) = "gray" {}
        _MaskLayer ("Stencil Ref", Float) = 1
        _MaskComp ("Stencil Comp", Float) = 8
        _StencilPass ("Stencil Pass", Float) = 0
        _EdgeJag ("Hole edge jaggedness (same as TerrainSprite)", Float) = 0.35
        _LineColor ("Line", Color) = (0.086, 0.086, 0.094, 1)
        _FaceColor ("Far wall of the gap", Color) = (0.235, 0.25, 0.29, 1)
        _DeepColor ("Bottom", Color) = (0.035, 0.03, 0.04, 1)
        _GlowColor ("Light from outside", Color) = (0.86, 0.09, 0.07, 1)
        _StressWas ("Widening before", Float) = 0
        _StressNow ("Widening now", Float) = 0
        _StressAt ("Widening changed at", Float) = 0
        _Glow ("Glow", Float) = 0
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
        Stencil { Ref [_MaskLayer] Comp [_MaskComp] Pass [_StencilPass] }
        Cull Off Lighting Off ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _Noise, _Cells, _MrpDamageTex;
            float4 _MrpDamageRect, _MrpHullLoad;
            float _EdgeJag, _Glow, _StressWas, _StressNow, _StressAt;
            fixed4 _LineColor, _FaceColor, _DeepColor, _GlowColor;

            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; float2 uv2 : TEXCOORD1; };
            struct v2f { float4 pos : SV_POSITION; float4 w : TEXCOORD0; float4 k : TEXCOORD1; };

            float Stress() { return lerp(_StressWas, _StressNow, saturate((_MrpHullLoad.w - _StressAt) * 6)); }

            v2f vert(appdata v)
            {
                v2f o;
                float hw = v.normal.z * (1 + 1.1 * Stress());
                float ext = hw * 1.9 + 0.03 + 0.16 * saturate(_Glow);
                float4 p = v.vertex;
                p.xy += v.normal.xy * v.uv.x * ext;
                o.pos = UnityObjectToClipPos(p);
                o.w.xy = mul(unity_ObjectToWorld, p).xy;
                o.w.z = v.uv.x * ext;
                o.w.w = v.uv2.x;
                // この側の外向きが画面の下を向いていれば正 (光を受ける縁)
                o.k = float4(hw, -v.normal.y, v.uv.y, v.uv2.y);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float age = _MrpHullLoad.w - i.w.w;
                clip(age);
                float2 world = i.w.xy;
                float2 muv = (world - _MrpDamageRect.xy) * _MrpDamageRect.zw;
                if (_MrpDamageRect.z > 0 && all(muv > 0) && all(muv < 1))
                {
                    fixed4 dk = tex2D(_MrpDamageTex, muv);
                    float ck = tex2D(_Cells, world * 0.4).r, nk = tex2D(_Noise, world * 3.1).r;
                    clip(0.5 - (dk.r + (ck - 0.5) * _EdgeJag + (nk - 0.5) * 0.06));
                }
                float n1 = tex2D(_Noise, world * 0.7 + i.k.w).r - 0.5;
                float n2 = tex2D(_Noise, world * 2.9).r - 0.5;
                float cell = tex2D(_Cells, world * 1.3 + i.k.w).r - 0.5;
                // 走り抜けた瞬間は細く、力が抜けきるまでにじわじわ開く。船に力が掛かっている間はさらに開く
                float open = (0.3 + 0.5 * smoothstep(0, 0.14, age) + 0.2 * smoothstep(0.1, 2.5, age)) * (1 + 0.45 * saturate(_MrpHullLoad.z));
                float hw = i.k.x * open * (1 + cell * 0.5 + n1 * 0.45);
                float s = i.w.z + (n2 * 0.5 + cell * 0.3) * i.k.x;
                float d = abs(s) - hw;
                float aa = max(fwidth(i.w.z), 0.0015);
                float core = 1 - smoothstep(-aa, aa, d);
                float down = i.k.y * sign(s);           // 外向きが下 = 正
                // 下の縁の照り (床の板の厚みが光を受ける)
                float lip = (1 - smoothstep(0.011, 0.011 + aa * 1.5, d)) * (1 - core) * step(0.2, down);
                // 溝の中: 縁の線 → 奥側 (上) の壁 → 底
                float inside = -d;
                fixed3 c = _DeepColor.rgb;
                float face = step(inside, hw * 0.75 + 0.004) * step(0.15, -down);
                c = lerp(c, _FaceColor.rgb, face);
                // 外の明かり: 底は 2 段 (真ん中が明るい)・奥の壁は照り返し
                float flick = 0.82 + 0.18 * sin(_MrpHullLoad.w * 23 + i.k.z * 2) * sin(_MrpHullLoad.w * 7.3 + i.k.w * 9);
                float g = saturate(_Glow) * flick * smoothstep(0.1, 0.9, age);
                float deep = step(0.011, inside) * (1 - face);
                c = lerp(c, _GlowColor.rgb * (inside > hw * 0.6 ? 0.95 : 0.4), deep * g);
                c = lerp(c, _GlowColor.rgb * 0.3, face * g * 0.5);
                c = lerp(_LineColor.rgb, c, smoothstep(0.006, 0.006 + aa, inside));
                float a = core * 0.96;
                // 縁の照りと、床へにじむ赤い明かり
                fixed3 spillC = _GlowColor.rgb;
                float spill = g * 0.2 * exp(-max(d, 0) * 20) * (1 - core);
                c = lerp(c, lerp(spillC, fixed3(0.93, 0.94, 0.97), lip), 1 - core);
                a = max(a, max(lip * 0.3, spill));
                clip(a - 0.004);
                return fixed4(c, a);
            }
            ENDCG
        }
    }
}
