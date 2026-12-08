// 背中に浮かぶ輪の着せ替え。板を並べたメッシュ 1 つを、頂点に持たせた値と時刻だけで動かす (CPU は毎フレーム何も書かない)。
// 輪の中心がメッシュの原点。長さはすべて輪の半径を 1 とした値 (大きさは物の拡縮で決める)。
// 頂点: POSITION.xy = 板の角 (板の中心からの差)・TEXCOORD0 = アトラスの uv (光の絵や式で描く板は -1〜1)・
//       TEXCOORD1 = (種類, 回る半径, 最初の角度, 大きさの揺れ)・TEXCOORD2 = (位相, 浮き沈みの幅, 首振りの幅, 色相)。
// 種類: 0 = 輪 (焼いた絵 + 継ぎ目と溝を流れる炉の光)・1 = 輪に乗って回る物 (向きは上のまま・炉の青い所が脈打つ)・
//       2 = 回りながら自分も回る物・3 = 輪のまわりの光と、輪に沿って跳ねる放電の弧 (式)・4 = 輪から外へ飛ぶ火花 (式)・
//       5 = 体から流れる帯 (式。TEXCOORD1 = (5, 帯の付け根からの割合 s, 幅の向き -1/+1, 何本目)・TEXCOORD2 = (位相, 長さ, 幅, 色相))・
//       7 = 体に付く装甲の部品 (アトラスの絵をそのまま置く・青い所が脈打ち、一撃で白く灼ける。TEXCOORD2.x = 位相)・
//       6 = 体を包むオーラ (式。TEXCOORD1 = (6, 中心 x, 中心 y, 0)・TEXCOORD2 = (半分の幅, 半分の高さ, 0, 色相)・POSITION.xy = 板の角 -1〜1)。
// オーラは体のまわりの空気が帯電して光る物: 体の縁から上へ立ちのぼり、上ほど細かく裂けて消える。光の下に薄い暗がりを
// 敷くので、明るい床の上でも縁が見える。稲妻の一撃の時は強く光る。
// 帯のメッシュは輪と別の物で、原点は帽子の原点・+x が背中の側 (向きは物の拡縮の x で裏返す)。
// _RaiOn = 1 の時 (雷神の装甲を着ている人) は、体の稲妻と同じ時刻に太鼓が光り、帯を光が付け根から先へ走る。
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
            // 時刻は 600 秒 (稲妻の周期 2.4 秒の倍数) で畳む。起動から長いと乱数の入力が大きくなり float の精度が落ちる
            #define TW fmod(_Time.y, 600.0)
            float Sq(float x) { return x * x; }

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
                float4 k : TEXCOORD2;     // x = 種類・y = 色相 (太鼓は位相)・z = きらめき・w = 濃さ
            };

            static const float TAU = 6.2831853;
            static const float3 NAVY = float3(0.0706, 0.0392, 0.1216);
            static const float3 SILK = float3(0.085, 0.07, 0.17);
            static const float3 GOLD = float3(0.84, 0.65, 0.28);
            static const float3 ION = float3(0.45, 0.86, 1.0);
            static const float3 ION_D = float3(0.12, 0.32, 1.0);
            static const float3 ION_V = float3(0.55, 0.42, 1.0);
            static const float3 WHITE_HOT = float3(0.92, 0.98, 1.0);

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

            float VNoise(float2 p)
            {
                float2 c = floor(p), f = frac(p);
                f = f * f * (3 - 2 * f);
                return lerp(lerp(Hash1(c), Hash1(c + float2(1, 0)), f.x), lerp(Hash1(c + float2(0, 1)), Hash1(c + 1), f.x), f.y);
            }

            // 体の稲妻と同じ式 (MRP/PlayerGradient の RaiStrike)。主の一撃 + 戻りの 2 回
            float RaiStrike()
            {
                float s = frac(TW / 2.4 + _RaiSeed) * 2.4;
                float e = exp(-max(s - 0.015, 0) * 9) * saturate(s / 0.015);
                e += 0.85 * exp(-abs(s - 0.12) * 40) + 0.7 * exp(-abs(s - 0.24) * 45) + 0.45 * exp(-abs(s - 0.38) * 50);
                return min(e, 1.2) * _RaiOn;
            }

            // 一撃からの秒 (帯を光が走る位置に使う)
            float RaiSince() { return frac(TW / 2.4 + _RaiSeed) * 2.4; }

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
                float t = TW;
                float kind = v.p1.x, radius = v.p1.y, a0 = v.p1.z, pulse = v.p1.w;
                float ph = v.p2.x, bob = v.p2.y, wob = v.p2.z, hue = v.p2.w;
                float m = saturate(_Move);
                float orbit = a0 + t * _Spin;
                float2 corner = v.vertex.xy;
                float2 p = corner;
                float glint = 0.0, dens = 1.0;
                o.uv = v.uv;
                o.uv2 = v.uv;

                if (kind > 6.5)
                {
                    o.pos = UnityObjectToClipPos(float4(corner, 0.0, 1.0));
                    o.k = float4(kind, ph, 0.0, 1.0);
                    return o;
                }
                if (kind < 0.5)
                {
                    // 輪: 装甲の輪は回さない。光る所の覆いは隣の絵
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
                    // 破片は時々照りが走る
                    glint = kind > 1.5 ? pow(saturate(sin(t * 1.3 + ph * 2.7)), 24.0) : 0.0;
                }
                else if (kind < 3.5)
                {
                    o.uv2 = corner / max(radius, 1e-3);   // 板の中の -1〜1 (radius = 板の半分の幅)
                    dens = 0.8 + 0.2 * sin(t * 2.0) + m * 0.25;
                }
                else if (kind > 5.5)
                {
                    // オーラ: 体の中心に置いた板。動きは全部ピクセルの側
                    p = v.p1.yz + corner * v.p2.xy;
                    o.uv2 = corner;
                    o.pos = UnityObjectToClipPos(float4(p, 0.0, 1.0));
                    o.k = float4(kind, hue, 0.0, 1.0);
                    return o;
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
                    // 火花の筋は輪から外へ向ける (x = 外向き)
                    o.uv2 = Rot(corner, -a) / max(wob, 1e-3);
                    dens = s;
                    hue += gen * 0.137;
                }
                // 歩くと輪ごと少し揺れる
                p = Rot(p, m * 0.07 * sin(t * 8.5));
                o.pos = UnityObjectToClipPos(float4(p, 0.0, 1.0));
                o.k = float4(kind, kind > 0.5 && kind < 1.5 ? ph : hue + t * 0.07, glint, dens);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float kind = i.k.x;
                float4 col;
                if (kind > 6.5)
                {
                    col = tex2D(_MainTex, i.uv);
                    float hot = saturate((col.b - col.r) * 2.4);
                    float beat = 0.5 + 0.5 * sin(TW * 4.2 + i.k.y * 2.0);
                    float e = RaiStrike();
                    col.rgb += hot * (ION * (0.2 + 0.5 * beat) + WHITE_HOT * e * 1.2);
                    return col * _Alpha;
                }
                if (kind < 0.5)
                {
                    // 炉の光が継ぎ目と溝を周に沿って流れる (3 つの塊が回る)。一撃の時は全部が白く光る
                    col = tex2D(_MainTex, i.uv);
                    float4 gm = tex2D(_MainTex, i.uv2);
                    float pos = gm.g;
                    float run = frac(pos * 3.0 - TW * 0.55);
                    float pulse = exp(-Sq((run - 0.5) / 0.09));
                    float e = RaiStrike();
                    float fl = 0.85 + 0.15 * sin(TW * 37.0 + pos * 50.0);
                    float k = (0.45 + 1.1 * pulse + e * 1.4) * fl;
                    col.rgb += gm.r * lerp(ION, WHITE_HOT, saturate(pulse * 0.6 + e * 0.7)) * k;
                    col.a = saturate(col.a + gm.r * 0.15 * k);
                }
                else if (kind < 2.5)
                {
                    col = tex2D(_MainTex, i.uv);
                    col.rgb += col.a * i.k.z * 0.35;
                    if (kind < 1.5)
                    {
                        // 炉の青い所だけが脈打ち、稲妻の一撃で白く灼ける (太鼓ごとに位相がずれる)
                        float hot = saturate((col.b - col.r) * 2.4);
                        float beat = 0.5 + 0.5 * sin(TW * 4.2 + i.k.y * 9.0);
                        float e = RaiStrike();
                        col.rgb += hot * (ION * (0.25 + 0.45 * beat) + WHITE_HOT * e * 1.1);
                    }
                }
                else if (kind > 5.5)
                {
                    float2 q = i.uv2;
                    float t = TW;
                    // 板の外側 (光も暗がりも届かない所) は式を回さない
                    if (dot(q, q) > 1.1) return float4(0, 0, 0, 0);
                    // 上へ伸ばした楕円の距離 (体の縁 ≒ 0.45)。光は縁から外へ立ちのぼり、上ほど高く細かく裂ける
                    float2 e = float2(q.x * 1.08, q.y > 0.0 ? q.y * 0.82 : q.y * 1.05);
                    float d = length(e);
                    float up = saturate(q.y * 0.5 + 0.5);
                    float n = VNoise(float2(q.x * 3.6, q.y * 2.6 - t * 1.9)) * 0.62 + VNoise(float2(q.x * 7.9 + 3.1, q.y * 6.0 - t * 3.4)) * 0.38;
                    float reach = 0.6 + (n - 0.5) * (0.24 + up * 0.5) + up * 0.14;
                    float body = smoothstep(reach, reach - 0.08, d);
                    float rim = exp(-Sq((d - 0.46) / 0.06));
                    float e1 = RaiStrike();
                    float hotn = saturate((reach - d) / 0.25);
                    float g = (body * (0.35 + 0.9 * hotn * n) + rim * 0.8) * (0.9 + e1 * 1.8);
                    float3 c = lerp(ION_D, ION, saturate(hotn * 1.4));
                    c = lerp(c, WHITE_HOT, saturate(rim * 0.5 + e1 * 0.4));
                    // 体の縁から這い上がる放電の弧 2 本 (0.08 秒ごとに場所が変わる)
                    float ang = atan2(e.x, e.y);
                    float arcs = 0;
                    [unroll] for (int a = 0; a < 2; a++)
                    {
                        float gen = floor(t * 12.5 + a * 0.5);
                        float th = (Hash1(float2(gen, 5.1 + a)) - 0.5) * 5.0;
                        float jag = (VNoise(float2(d * 16.0, gen + a * 3.0)) - 0.5) * 0.5 + (VNoise(float2(d * 40.0, gen * 1.7)) - 0.5) * 0.18;
                        float da = (ang - th - jag) * d / 0.018;
                        float len = step(0.42, d) * (1 - smoothstep(0.6, 0.85 + e1 * 0.2, d));
                        arcs += exp(-da * da) * len * step(0.35 - e1, Hash1(float2(gen, 9.3 + a)));
                    }
                    float under = smoothstep(reach + 0.08, reach - 0.2, d) * 0.62;
                    col = float4(c * g * 1.1 + WHITE_HOT * saturate(arcs) * 1.5, saturate(g * 0.3 + under + saturate(arcs) * 0.5));
                }
                else if (kind > 4.5)
                {
                    // 帯: 体から流れるプラズマの尾。芯は白く灼け、外へ青く冷める。縁は紺で締めて明るい床でも形を見せる。
                    // 光の塊が付け根から先へ流れ続ける
                    float s = i.uv2.x, side = abs(i.uv2.y), tw = i.k.z;
                    float t = TW;
                    float face = abs(tw);
                    float aa = fwidth(side) * 1.2 + 1e-4;
                    float flow = 0.6 + 0.4 * sin(s * 18.0 - t * 9.0 + i.k.y * 5.0);
                    float coreLine = 1.0 - smoothstep(0.08, 0.3, side);
                    float3 c = lerp(ION_D * 0.55, ION, (1.0 - side) * flow) * (0.55 + 0.45 * face);
                    c = lerp(c, WHITE_HOT, coreLine * (0.55 + 0.45 * flow));
                    float edge = smoothstep(0.74 - aa, 0.74 + aa, side);
                    c = lerp(c, NAVY, edge);
                    float a = 1.0 - smoothstep(1.0 - aa, 1.0, side);
                    a *= 1.0 - smoothstep(0.96, 1.0, s);
                    // 先へ行くほど冷めて薄れる
                    a *= 1.0 - smoothstep(0.55, 1.0, s) * 0.55;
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
                    float band = exp(-Sq((d - 1.0) / 0.09)) * 0.85 + exp(-Sq((d - 1.0) / 0.26)) * 0.4;
                    band += saturate(1.0 - d) * 0.07;
                    band *= saturate((1.5 - d) * 4.0);
                    // 帯電した空気の青い光。下に薄い暗がりを敷いて明るい床でも見せる
                    float ang = atan2(q.y, q.x);
                    float e = RaiStrike();
                    float3 c = lerp(ION, ION_V, 0.5 + 0.5 * sin(ang * 2.0 + TW * 0.7)) * (1.0 + e * 1.4);
                    float g = band * i.k.w;
                    float dark = exp(-Sq((d - 1.0) / 0.22)) * saturate((1.5 - d) * 4.0) * 0.26;
                    // 輪に沿って跳ねる放電の弧: 2 本。0.09 秒ごとに場所と形が変わり、一撃の間は輪じゅうを走る
                    float arc = 0, arcH = 0;
                    [unroll] for (int a = 0; a < 2; a++)
                    {
                        float gen = floor(TW * 11.0 + a * 0.5);
                        float on = step(0.4 - e, Hash1(float2(gen, a * 3.7)));
                        float a0 = Hash1(float2(gen, 1.9 + a)) * TAU;
                        float span = 0.7 + 0.8 * Hash1(float2(gen, 2.7 + a)) + e * 4.0;
                        float da = frac((ang - a0) / TAU) * TAU;
                        float inside = step(da, span) * sin(saturate(da / span) * 3.14159);
                        float off = (VNoise(float2(da * 9.0, gen * 1.3 + a)) - 0.5) * 0.16 + (VNoise(float2(da * 31.0, gen * 2.1)) - 0.5) * 0.05;
                        float r = (d - 1.0 - off) / 0.012;
                        float rh = (d - 1.0 - off) / 0.05;
                        arc += exp(-r * r) * inside * on;
                        arcH += exp(-rh * rh) * inside * on;
                    }
                    float3 ac = WHITE_HOT * saturate(arc) * 1.3 + ION * arcH * 0.7;
                    col = float4(c * g * 0.5 + ac, g * 0.1 + dark + saturate(arc) * 0.5 + arcH * 0.08);
                }
                else
                {
                    // 輪から外へ飛ぶ火花: 外向きの細い筋と白い芯。飛ぶ間に細かく明滅する
                    float2 q = i.uv2;
                    float streak = exp(-q.y * q.y * 45.0 - q.x * q.x * 1.2);
                    float core = exp(-dot(q, q) * 14.0);
                    float fl = 0.6 + 0.4 * step(0.35, Hash1(float2(floor(TW * 24.0), i.k.y * 17.0)));
                    float g = saturate(streak * 0.9 + core) * i.k.w * fl;
                    float3 c = lerp(ION, WHITE_HOT, core);
                    col = float4(c * g * 1.3, g * 0.35);
                }
                return col * _Alpha;
            }
            ENDCG
        }
    }
}
