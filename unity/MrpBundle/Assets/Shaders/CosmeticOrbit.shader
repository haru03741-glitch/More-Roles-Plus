// 背中に浮かぶ輪の着せ替え。板を並べたメッシュ 1 つを、頂点に持たせた値と時刻だけで動かす (CPU は毎フレーム何も書かない)。
// 輪の中心がメッシュの原点。長さはすべて輪の半径を 1 とした値 (大きさは物の拡縮で決める)。
// 頂点: POSITION.xy = 板の角 (板の中心からの差)・TEXCOORD0 = アトラスの uv (光の絵や式で描く板は -1〜1)・
//       TEXCOORD1 = (種類, 回る半径, 最初の角度, 大きさの揺れ)・TEXCOORD2 = (位相, 浮き沈みの幅, 首振りの幅, 色相)。
// 種類: 0 = 輪 (縞の色だけ回し、光は回さない)・1 = 輪に乗って回る物 (向きは上のまま)・2 = 回りながら自分も回る物・
//       3 = 輪のまわりの光 (式)・4 = 輪から離れて消える粒 (式)・
//       5 = 体から流れる帯 (式。TEXCOORD1 = (5, 帯の付け根からの割合 s, 幅の向き -1/+1, 何本目)・TEXCOORD2 = (位相, 長さ, 幅, 色相))。
// 帯のメッシュは輪と別の物で、原点は帽子の原点・+x が背中の側 (向きは物の拡縮の x で裏返す)。
// _RaiOn = 1 の時 (雷神の装いを着ている人) は、体の稲妻と同じ時刻に太鼓が光り、帯を光が付け根から先へ走る。
// 合成は乗算済みアルファ。光と粒はアルファを小さくして足し算に近づける。
Shader "MRP/CosmeticOrbit"
{
    Properties
    {
        _MainTex ("Atlas", 2D) = "white" {}
        _Alpha ("Alpha", Float) = 1
        _Move ("Moving (0..1, eased on the CPU)", Float) = 0
        _Spin ("Orbit speed (rad/s)", Float) = 0.45
        _RaiOn ("Thunder garb worn", Float) = 0
        _RaiSeed ("Thunder garb phase", Float) = 0
        _StencilRef ("Stencil Ref", Float) = 1
        _StencilComp ("Stencil Comp", Float) = 8
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha
        Stencil
        {
            Ref [_StencilRef]
            Comp [_StencilComp]
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _Alpha, _Move, _Spin, _RaiOn, _RaiSeed;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                float4 p1 : TEXCOORD1;
                float4 p2 : TEXCOORD2;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 uv2 : TEXCOORD1;   // 輪: 光の絵の uv・光/粒: 板の中の -1〜1
                float4 k : TEXCOORD2;     // x = 種類・y = 色相・z = きらめき・w = 濃さ
            };

            static const float TAU = 6.2831853;
            static const float3 NAVY = float3(0.0706, 0.0392, 0.1216);

            float2 Rot(float2 v, float a)
            {
                float s = sin(a), c = cos(a);
                return float2(v.x * c - v.y * s, v.x * s + v.y * c);
            }

            float3 Hue(float h, float s, float v)
            {
                float3 c = saturate(abs(frac(h + float3(0.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0) - 1.0);
                return v * lerp(float3(1, 1, 1), c, s);
            }

            float Hash1(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            // 体の稲妻と同じ式 (MRP/PlayerGradient の RaiStrike)。主の一撃 + 戻りの 2 回
            float RaiStrike()
            {
                float s = frac(_Time.y / 2.4 + _RaiSeed) * 2.4;
                float e = exp(-max(s - 0.015, 0) * 9) * saturate(s / 0.015);
                e += 0.85 * exp(-abs(s - 0.12) * 40) + 0.7 * exp(-abs(s - 0.24) * 45) + 0.45 * exp(-abs(s - 0.38) * 50);
                return min(e, 1.2) * _RaiOn;
            }

            // 一撃からの秒 (帯を光が走る位置に使う)
            float RaiSince() { return frac(_Time.y / 2.4 + _RaiSeed) * 2.4; }

            // 帯の芯の線 (帯の付け根 s = 0 → 先 s = 1)。+x が背中の側
            float2 Ribbon(float s, float idx, float ph, float len, float t, float m)
            {
                // 0 本目は背中から頭の上へ大きく弧を描き、1 本目は背中の下へ流れる。歩くと後ろへなびく
                float th0 = idx < 0.5 ? 1.15 : -0.05;
                float th = lerp(th0, idx < 0.5 ? 0.45 : -0.25, m);
                float curl = idx < 0.5 ? -0.55 : 0.35;
                float2 d = float2(cos(th), sin(th));
                float2 n = float2(-d.y, d.x);
                float w = 3.0 + m * 4.5;
                float amp = 0.11 + m * 0.05;
                float off = curl * s * s + amp * s * sin(6.2831853 * 1.1 * s - w * t + ph) + 0.04 * s * sin(6.2831853 * 2.3 * s - w * 1.7 * t + ph * 2.0);
                float2 a = idx < 0.5 ? float2(0.48, -0.28) : float2(0.46, -0.36);
                return a + len * (s * d + n * off);
            }

            v2f vert(appdata v)
            {
                v2f o;
                float t = _Time.y;
                float kind = v.p1.x, radius = v.p1.y, a0 = v.p1.z, pulse = v.p1.w;
                float ph = v.p2.x, bob = v.p2.y, wob = v.p2.z, hue = v.p2.w;
                float m = saturate(_Move);
                float orbit = a0 + t * _Spin;
                float2 corner = v.vertex.xy;
                float2 p = corner;
                float glint = 0.0, dens = 1.0;
                o.uv = v.uv;
                o.uv2 = v.uv;

                if (kind < 0.5)
                {
                    // 輪: 板は動かさず、縞の色の uv だけ回す (光と縁は止まったまま)
                    float2 c = float2(0.25, 0.75);
                    o.uv = Rot(v.uv - c, -t * _Spin) + c;
                    o.uv2 = v.uv + float2(0.5, 0.0);
                }
                else if (kind < 2.5)
                {
                    // 輪に乗って回る。輪から外へ浮き沈みし、歩くと大きく揺れる
                    float r = radius + bob * (1.0 + m * 1.6) * sin(t * 2.3 + ph);
                    float2 at = float2(cos(orbit), sin(orbit)) * r;
                    float turn = kind < 1.5 ? wob * sin(t * 1.7 + ph * 1.3) : t * wob + ph;
                    float sc = 1.0 + pulse * sin(t * 3.1 + ph * 2.0);
                    p = at + Rot(corner * sc, turn);
                    // 金平糖は時々きらっと光る
                    glint = kind > 1.5 ? pow(saturate(sin(t * 1.3 + ph * 2.7)), 24.0) : 0.0;
                }
                else if (kind < 3.5)
                {
                    o.uv2 = corner / max(radius, 1e-3);   // 板の中の -1〜1 (radius = 板の半分の幅)
                    dens = 0.8 + 0.2 * sin(t * 2.0) + m * 0.25;
                }
                else if (kind > 4.5)
                {
                    // 帯: 芯の線の上に幅を付ける。帯はねじれながら流れ、裏が見える所は細く暗い
                    float s = radius, side = a0, idx = pulse;
                    float len = bob, wid = wob;
                    float2 c0 = Ribbon(s, idx, ph, len, t, m);
                    float2 c1 = Ribbon(min(s + 0.02, 1.0), idx, ph, len, t, m) - Ribbon(max(s - 0.02, 0.0), idx, ph, len, t, m);
                    float2 nrm = normalize(float2(-c1.y, c1.x) + 1e-5);
                    float tw = cos(6.2831853 * 0.8 * s - 1.9 * t + ph);
                    float w = wid * (0.55 + 0.45 * (1.0 - s)) * (0.3 + 0.7 * abs(tw));
                    p = c0 + nrm * side * w * 0.5;
                    o.uv2 = float2(s, side);
                    glint = tw;
                    // 歩くと揺れる輪の回し (下) を帯には掛けない
                    o.pos = UnityObjectToClipPos(float4(p, 0.0, 1.0));
                    o.k = float4(kind, hue, glint, 1.0);
                    return o;
                }
                else
                {
                    // 輪から外へ離れながら 1 回きらめいて消え、別の所からまた出る
                    float life = frac(t * pulse + ph);
                    float gen = floor(t * pulse + ph);
                    float a = a0 + gen * 2.39996 + life * 0.5;
                    float r = radius + life * 0.32;
                    float s = sin(life * 3.14159);
                    p = float2(cos(a), sin(a)) * r + corner * s;
                    o.uv2 = corner / max(wob, 1e-3);
                    dens = s;
                    hue += gen * 0.137;
                }
                // 歩くと輪ごと少し揺れる
                p = Rot(p, m * 0.07 * sin(t * 8.5));
                o.pos = UnityObjectToClipPos(float4(p, 0.0, 1.0));
                o.k = float4(kind, hue + t * 0.07, glint, dens);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float kind = i.k.x;
                float4 col;
                if (kind < 0.5)
                {
                    float3 alb = tex2D(_MainTex, i.uv).rgb;
                    float4 sh = tex2D(_MainTex, i.uv2);
                    col = float4(alb * sh.r + sh.g + NAVY * sh.b, sh.a);
                }
                else if (kind < 2.5)
                {
                    col = tex2D(_MainTex, i.uv);
                    col.rgb += col.a * i.k.z * 0.55;
                    // 雷神の装いの稲妻と同じ時に太鼓が光る
                    if (kind < 1.5) col.rgb += col.a * RaiStrike() * float3(0.55, 0.5, 0.7);
                }
                else if (kind > 4.5)
                {
                    // 帯: 虹のお菓子の色が付け根から先へ流れ、真ん中に白い筋・縁は紺。裏は暗く濃く
                    float s = i.uv2.x, side = abs(i.uv2.y), tw = i.k.z;
                    float t = _Time.y;
                    float3 c = Hue(i.k.y + s * 0.45 - t * 0.08, tw > 0 ? 0.5 : 0.65, 1.0);
                    float mid = 1.0 - smoothstep(0.16, 0.24, side);
                    c = lerp(c, float3(1, 1, 1), mid * 0.75);
                    c *= tw > 0 ? 0.78 + 0.22 * tw : 0.62 + 0.1 * -tw;
                    float aa = fwidth(side) * 1.2 + 1e-4;
                    float edge = smoothstep(0.74 - aa, 0.74 + aa, side);
                    c = lerp(c, NAVY, edge);
                    float a = 1.0 - smoothstep(1.0 - aa, 1.0, side);
                    a *= 1.0 - smoothstep(0.96, 1.0, s);
                    // 稲妻: 一撃の時、付け根から先へ光が 0.18 秒で走り、通った後は帯ごと少し光る
                    float e = RaiStrike();
                    float front = RaiSince() / 0.18;
                    float rq = (s - front) / 0.07;
                    float run = exp(-rq * rq) * step(RaiSince(), 0.3) * _RaiOn;
                    float glow = e * 0.35 + run * 1.2;
                    c += (float3(1.0, 0.98, 0.92) * (1.0 - smoothstep(0.0, 0.5, side)) + float3(0.66, 0.55, 1.0) * 0.5) * glow;
                    col = float4(c * a, a);
                }
                else if (kind < 3.5)
                {
                    // 輪の線に沿った柔らかい光。色は輪の角度で虹になり、ゆっくり回る
                    float2 q = i.uv2 * 1.55;
                    float d = length(q);
                    float band = exp(-pow((d - 1.0) / 0.09, 2.0)) * 0.85 + exp(-pow((d - 1.0) / 0.26, 2.0)) * 0.4;
                    band += saturate(1.0 - d) * 0.07;
                    band *= saturate((1.5 - d) * 4.0);
                    float h = atan2(q.y, q.x) / TAU + i.k.y;
                    float3 c = Hue(h, 0.5, 1.0);
                    float g = band * i.k.w;
                    col = float4(c * g * 0.6, g * 0.14);
                }
                else
                {
                    // 4 本の光の筋を持つきらめき
                    float2 q = abs(i.uv2);
                    float star = saturate(1.0 - q.x * q.y * 14.0 - length(q) * 0.9);
                    star = star * star + exp(-dot(q, q) * 9.0) * 0.6;
                    float3 c = Hue(i.k.y, 0.35, 1.0);
                    float g = saturate(star) * i.k.w;
                    col = float4(c * g, g * 0.3);
                }
                return col * _Alpha;
            }
            ENDCG
        }
    }
}
