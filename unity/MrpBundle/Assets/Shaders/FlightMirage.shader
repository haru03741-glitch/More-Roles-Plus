// 3D の艦隊戦の化物の姿の定まらなさ (蜃気楼)。船の材質の後ろに 2 つ目の材質として重ね、不透明な物を描き終えた後に描く。
// 体を少し膨らませた膜の中で、膜の後ろに見えている物 (化物自身・星・他の船) を揺らいだ向きへずらして映す = かげろう。
// ずれは膜の縁ほど大きく真ん中は小さい (体の形は読める)。色ごとにずれを少し違えて、屈折の縁ににじみを出す。
// 縁には気配の淡い光 (金から紫へ) が乗り、体に沿って後ろへ流れる筋で揺らぐ。膜の外の端は消えていく (境目を見せない)
Shader "MRP/FlightMirage"
{
    Properties
    {
        _Mirage ("Mirage", Float) = 0
        _PartBase ("Part base", Float) = -1
        _Rite ("Coffin surge", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }

        GrabPass { "_MrpMirageGrab" }

        Pass
        {
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "FlightShip.cginc"

            sampler2D _MrpMirageGrab;
            float4 _MrpFltSky;

            struct appdata { float4 vertex : POSITION; float4 normal : NORMAL; float4 smooth : TEXCOORD1; float2 uv : TEXCOORD2; float4 c0 : TEXCOORD3; float4 c1 : TEXCOORD4; float4 c2 : TEXCOORD5; };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 gp : TEXCOORD0;
                float3 wn : TEXCOORD1;
                float3 wp : TEXCOORD2;
                float3 lp : TEXCOORD3;
                float w : TEXCOORD4;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.lp = v.vertex.xyz;
                float t = _Time.y;
                float3 sn = v.smooth.xyz, dummy = sn;
                float wgt = length(sn);
                // 細い付け物 (縁取りの細い所) は膜を薄く (小さな目や歯の周りで像が大きく崩れない)
                o.w = saturate(wgt * 1.5);
                // 目 (材質 13) と歯 (材質 0) は膜を張らない (小さな物ごとに膜の縁が丸い輪になって見える)
                float mat = fmod(floor(v.normal.w * 127.0 + 0.5), 32.0);
                if (mat < 0.5 || abs(mat - 13.0) < 0.5) o.w = 0;
                // 棺の白木と棺掛け (材質 17/18)・遺影の写真 (19) も膜を張らない (箱や板の角ごとに膜の縁が出る)
                if (mat > 16.5 && mat < 19.5) o.w = 0;
                // 棺に付いた物 (小窓の指) も張らない: 膜を押し出す向きは棺が動く前の法線なので、動いた棺から膜だけが取り残されて影のように食い込む
                if (IsCoffin(v.smooth.w)) o.w = 0;
                float3 dir = sn / max(wgt, 1e-4);
                v.vertex.xyz = Flutter(v.vertex.xyz, v.normal, v.uv);
                ApplyCoffin(v.smooth.w, v.uv, v.normal, v.c0, v.c1, v.c2, v.vertex.xyz, sn, dummy);
                v.vertex.xyz = MirageWarp(v.vertex.xyz, t, 2.6 * _Mirage, 0.0);
                // 膜は息のようにゆっくり厚みを変え、場所ごとにずれる
                float breath = 0.8 + 0.2 * sin(t * 0.9 + v.vertex.y * 0.02) + 0.15 * sin(t * 2.3 + v.vertex.x * 0.05);
                v.vertex.xyz += dir * (16.0 * breath * o.w * o.w * _Mirage);
                ApplyPart(v.smooth.w, v.vertex, sn, dummy);
                BloomBend(v.vertex.xyz, sn, dummy);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.gp = ComputeGrabScreenPos(o.pos);
                o.wn = UnityObjectToWorldNormal(sn);
                o.wp = mul(unity_ObjectToWorld, v.vertex).xyz;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float t = _Time.y;
                float3 vdir = normalize(_WorldSpaceCameraPos - i.wp);
                float ndv = saturate(dot(normalize(i.wn), vdir));
                float edge = pow(1.0 - ndv, 2.0);
                float d = distance(_WorldSpaceCameraPos, i.wp);
                float fog = saturate(d / max(_MrpFltSky.a, 1.0));
                // 揺らぎ: 画面の上で続いた 2 段の波 (重なった部品の膜どうしで向きがそろい、境で像が裂けない)。
                // 波は上へ流れる (熱の層が昇っていく)
                float3 q = i.lp;
                float2 uv = i.gp.xy / i.gp.w;
                float2 sp = float2(uv.x * _ScreenParams.x / _ScreenParams.y, uv.y) * 9.0;
                float2 off;
                off.x = sin(sp.y * 1.7 - t * 1.9 + sin(sp.x * 1.3 + t * 0.7) * 2.0) + 0.35 * sin(sp.y * 4.1 - t * 3.3 + sp.x * 0.8);
                off.y = sin(sp.x * 1.5 + t * 1.4 + sin(sp.y * 1.1 - t * 0.5) * 2.0) + 0.35 * sin(sp.x * 3.7 - t * 2.9);
                // 揺らぎは時々強まって通り過ぎる (像がほどけかけては戻る)
                float surge = 0.55 + 0.45 * smoothstep(0.4, 1.0, sin(t * 0.37 - sp.y * 0.15));
                float k = (0.25 + 0.75 * edge) * surge * _Mirage * 0.014 * (1.0 - fog * 0.6) * (0.4 + 0.6 * i.w);
                float3 c;
                c.r = tex2D(_MrpMirageGrab, uv + off * (k * 1.15)).r;
                c.g = tex2D(_MrpMirageGrab, uv + off * k).g;
                c.b = tex2D(_MrpMirageGrab, uv + off * (k * 0.85)).b;
                // 二重の像: 少し離れた所の像が薄く重なる。離れ方はゆっくり回り、数秒ごとに開いては重なる
                float split = smoothstep(0.1, 1.0, sin(t * 0.21 + 0.8)) * 0.6 + 0.4;
                float2 echo = float2(sin(t * 0.31), sin(t * 0.23 + 1.3)) * (0.018 * split * _Mirage * (1.0 - fog * 0.6));
                float3 ec = tex2D(_MrpMirageGrab, uv + echo + off * (k * 1.6)).rgb;
                c = lerp(c, max(c, ec), 0.32 * i.w);
                // 気配の光: 縁ほど強く、体に沿って後ろへ流れる筋で途切れる
                float s1 = sin(q.y * 0.07 + t * 3.1 + sin(q.x * 0.06 + q.z * 0.05) * 3.0);
                float s2 = sin(q.y * 0.13 + t * 4.7 + sin(q.z * 0.09 - t * 0.6) * 2.0);
                float flow = saturate(0.45 + 0.35 * s1 + 0.25 * s2);
                float3 aura = lerp(float3(0.62, 0.3, 0.85), float3(1.0, 0.84, 0.58), flow);
                c += aura * (edge * edge * (0.12 + 0.3 * flow) * i.w * _Mirage * (1.0 - fog * 0.5));
                // 膜の外の端へ消えていく (膜の境目が線にならない)
                float a = smoothstep(0.0, 0.35, ndv) * saturate(i.w * 2.0) * saturate(_Mirage * 4.0);
                return fixed4(c, a);
            }
            ENDCG
        }
    }
}
