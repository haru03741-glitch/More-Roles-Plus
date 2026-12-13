// 根と花に呑まれかけた体が、内側から緩んでヘドロへ崩れる絵。死体の描画物がこの材質の板 1 枚になる。
// _MeltA / _MeltB = 粘弾性の物理を先に計算した連番 (升 = コマ)。
//   A: RG = 今見えている中身が始めにあった所とのずれ・B = 覆い・A = 厚み / B: RG = 面の向き・B = くぼみの暗がり・A = 緩み具合
// 中身の色は連番に無い: ずれの元 = 倒れる前の体の絵 (_BodyTex をその人の色で塗った物 + 進み _Grow の表皮と根) から引く。
// だから、どの色の人がどの進みで倒れても、1 コマ目は倒れる前の姿と同じで、色も顔もそのまま流れていく。
// _Sec = 倒れてからの秒。動きは 2.6 秒で止まり、泡はその後もしばらく湧く。
// 枝と花は流れに乗せず、崩れる体に合わせて萎れて沈む。床の根は黒ずんで残る。
Shader "MRP/OvergrowMelt"
{
    Properties
    {
        _ColorTex ("Layers", 2D) = "black" {}
        _TimeTex ("Birth", 2D) = "white" {}
        _MeltA ("Melt: offset, cover, thickness", 2D) = "gray" {}
        _MeltB ("Melt: normal, hollow, loose", 2D) = "gray" {}
        _Noise ("Noise", 2D) = "gray" {}
        _BodyTex ("Body sprite", 2D) = "black" {}
        _BodyRect ("Body uv (offset, scale per unit)", Vector) = (0,0,1,1)
        _BodyMin ("Body uv bounds", Vector) = (0,0,1,1)
        _Cell ("Cell origin and scale", Vector) = (0.376,0.6,0.31,0.374)
        _Sheet ("Cols, rows, frames, fps", Vector) = (5,6,27,10)
        _Disp ("Offset range", Float) = 1.6
        _BodyColor ("Body Color", Color) = (1,1,0,1)
        _BackColor ("Shadow Color", Color) = (1,0,0,1)
        _VisorColor ("Visor Color", Color) = (0.58,0.79,0.85,1)
        _Two ("Two-color paint", Float) = 0
        _BodyColor2 ("Body Color 2", Color) = (1,1,0,1)
        _BackColor2 ("Shadow Color 2", Color) = (1,0,0,1)
        _GradRect ("Two-color: body left, bottom, 1/width, 1/height", Vector) = (-0.5,-0.5,1,1)
        _GradW ("Two-color: weight u, weight v, offset", Vector) = (1,0,0,0)
        _GradEdge ("Two-color: boundary, softness", Vector) = (0.5,1,0,0)
        _Grow ("Growth", Float) = 0
        _Sec ("Seconds since death", Float) = 0
        _Seed ("Seed", Float) = 0
        _Skin ("Bark skin left on the body", Float) = 1
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            fixed4 _BodyColor, _BackColor, _VisorColor;
            #define OVERGROW_TINT _BodyColor   // 本編の色の塗り替え (3 色) だけで樹皮の色も替わるように
            #include "Overgrow.cginc"
            sampler2D _BodyTex, _Noise, _MeltA, _MeltB;
            float4 _BodyRect, _BodyMin, _Sheet;
            float _Sec, _Seed, _Disp, _Two, _Skin;
            fixed4 _BodyColor2, _BackColor2;
            float4 _GradRect, _GradW, _GradEdge;

            static const float3 Goo = float3(0.050, 0.046, 0.026);
            static const float FloorV = -1.06;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float2 p : TEXCOORD0; fixed4 color : COLOR; };
            // 絵の座標は uv から (板は左右に返されることがあり、頂点はまとめ描きで世界の座標になる)
            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.p = (v.uv - _Cell.xy) / _Cell.zw; o.color = v.color; return o; }

            float Noise(float2 p) { return tex2Dlod(_Noise, float4(p * 0.55 + _Seed, 0, 0)).r; }

            // 体の絵をその人の色で塗る (塗り分けは本編のクルーと同じ)。a = 体の不透明さ
            float4 Body(float2 p, out float visor)
            {
                float2 b = _BodyRect.xy + p * _BodyRect.zw;
                float2 q = step(_BodyMin.xy, b) * step(b, _BodyMin.zw);
                fixed4 c = tex2Dlod(_BodyTex, float4(b, 0, 0));
                float gray = step(0.5, min(c.r, min(c.g, c.b)));
                visor = saturate(c.g - c.r - c.b) * (1 - gray);
                // 2 色塗りの人は、体の座標で 1 色目 → 2 色目へ移る (MRP/PlayerGradient と同じ式)
                float2 uv = (p - _GradRect.xy) * _GradRect.zw;
                float t = saturate((uv.x * _GradW.x + uv.y * _GradW.y + _GradW.z - _GradEdge.x) / max(_GradEdge.y, 0.02) + 0.5) * _Two;
                float3 col = c.r * lerp(_BodyColor.rgb, _BodyColor2.rgb, t) + c.g * _VisorColor.rgb + c.b * lerp(_BackColor.rgb, _BackColor2.rgb, t);
                return float4(lerp(col, c.rgb, gray), c.a * q.x * q.y);
            }

            float4 Frame(sampler2D t, float2 c, float f)
            {
                c = clamp(c, 0.004, 0.996);
                float x = fmod(f, _Sheet.x), y = floor(f / _Sheet.x);
                return tex2Dlod(t, float4((x + c.x) / _Sheet.x, 1 - (y + 1 - c.y) / _Sheet.y, 0, 0));
            }

            // 泡: 膨らんで弾ける。n へ丸みを足し、縁の暗がりを返す
            float Bubble(float2 p, float2 at, float r, float phase, float amt, inout float2 n)
            {
                float k = frac(_Sec * 0.62 + phase);
                float rr = r * smoothstep(0, 0.75, k) * (1 + 0.25 * smoothstep(0.75, 0.85, k));
                float live = amt * (1 - smoothstep(0.82, 0.90, k));
                float2 q = (p - at) / max(rr, 0.001);
                q.y *= 1.25;
                float d = dot(q, q);
                float inb = smoothstep(1.0, 0.75, d) * live;
                n += q * inb * 0.85;
                return smoothstep(0.55, 0.95, d) * inb * 0.5;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                FragLod(i.p);
                float2 p = i.p, c = CellUv(p);
                float f = min(_Sec * _Sheet.w, _Sheet.z - 1.001), f0 = floor(f), k = f - f0;
                float4 A = lerp(Frame(_MeltA, c, f0), Frame(_MeltA, c, f0 + 1), k);
                float4 B = lerp(Frame(_MeltB, c, f0), Frame(_MeltB, c, f0 + 1), k);
                float2 src = p - (A.rg - 128.0 / 255.0) * 2 * _Disp;

                float visor, v0;
                float4 b = Body(src, visor);
                float ink0 = smoothstep(0.2, 0.8, Body(p, v0).a);
                float4 s = float4(b.rgb * b.a, b.a);
                Skin(s, src, smoothstep(0.2, 0.8, b.a) * _Skin);

                float on = smoothstep(0, 0.45, _Sec);
                float cover = lerp(s.a, smoothstep(0.40, 0.60, A.b), on);

                // 模様は中身に付いて流れる (元の場所で引く)
                float n0 = Noise(src), e = 0.02;
                float2 gn = float2(Noise(src + float2(e, 0)) - n0, Noise(src + float2(0, e)) - n0) / e;
                float nd = (n0 - 0.5) * 5.0;
                float loose = smoothstep(0.0, 0.8, _Sec - 0.15 * nd - 0.1);
                float2 nrm = (B.rg - 128.0 / 255.0) * 2 - gn * 0.10 * loose;
                float amt = smoothstep(0.5, 1.2, _Sec) * (1 - smoothstep(6.0, 8.0, _Sec)) * loose;
                float rim = Bubble(p, float2(0.08, -0.86), 0.10, _Seed, amt, nrm) + Bubble(p, float2(0.74, -0.98), 0.075, _Seed + 0.37, amt, nrm)
                          + Bubble(p, float2(0.98, -0.80), 0.085, _Seed + 0.71, amt, nrm) + Bubble(p, float2(0.42, -0.72), 0.06, _Seed + 0.16, amt, nrm);
                float nz = sqrt(saturate(1 - dot(nrm, nrm)) + 0.02);

                float3 col = s.rgb / max(s.a, 0.02) * saturate(s.a * 1.5);
                // 黒いヘドロが中から滲んで混ざる (まだら)。顔だけは遅れて濁る
                float ink = smoothstep(-0.1, 1.0, 0.33 + 0.55 * nd + 0.5 * (_Sec - 1.0) * step(_Sec, 2.6) + 0.8 * step(2.6, _Sec)) * smoothstep(0.05, 0.9, _Sec);
                ink *= 0.76 * (1 - 0.6 * visor);
                col = lerp(col, Goo, ink);
                float dif = saturate(-0.45 * nrm.x + 0.62 * nrm.y + 0.64 * nz);
                float hv = saturate(-0.30 * nrm.x + 0.52 * nrm.y + 0.80 * nz), h2 = hv * hv, h8 = h2 * h2; h8 *= h8;
                float spec = pow(hv, 40) + 0.25 * h8 * hv;
                col *= lerp(1, 0.40 + 0.85 * dif, on) * (1 - 0.65 * on * B.b) * (1 - rim);
                col += on * loose * spec * 0.6 * float3(0.80, 0.86, 0.78);

                // 床の物は黒ずむ
                float wilt = 0.85 * smoothstep(0.05, 1.1, _Sec);
                float4 d = Ground(p, 0);
                ClimbOut(d, p, ink0, 1);
                d.rgb *= 1 - wilt;
                Over(d, col, cover);

                // 枝と花: 崩れる体に合わせて床へ沈み、上ほど横へ倒れて、ヘドロに食われるように欠けていく
                float sag = 1 - 0.72 * smoothstep(0.15, 2.1, _Sec);
                float up = max(p.y - FloorV, 0) / sag;
                float2 q = float2(p.x, p.y > FloorV ? FloorV + up : p.y);
                q.x += (1 - sag) * (0.16 * up * up * sign(0.3 - p.x) + 0.05 * sin(q.y * 9 + p.x * 4));
                float4 l = 0;
                float ink1 = smoothstep(0.2, 0.8, Body(q, v0).a);
                ClimbOut(l, q, ink1, 0);
                Limbs(l, q, 0);
                l *= InCell(CellUv(q));
                l.rgb = l.rgb * (1 - wilt) + Goo * wilt * 0.5 * l.a;
                l *= smoothstep(-0.1, 0.25, 1.35 - _Sec * 0.9 + 0.35 * (Noise(q * 2.1) - 0.5) * 5.0);
                d = l + d * (1 - l.a);
                d *= InCell(c);
                return d * i.color.a;
            }
            ENDCG
        }
    }
}
