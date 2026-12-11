// 3D の艦隊戦の夜の街の空。カメラに付いた内向きの球に向きだけから描く: ほぼ黒い空・地平の街明かりの赤いにじみ・
// 下から赤く照らされた薄い雲・まばらで暗い星。地平より下は霞の色 (街の遠くが溶ける色) にそろえる
Shader "MRP/FlightNight"
{
    Properties
    {
        _Noise ("Noise", 2D) = "gray" {}
    }

    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite Off
        ZTest LEqual

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _Noise;
            float4 _MrpFltSky;
            float4 _MrpCity;
            #include "FlightLight.cginc"
            #include "FlightFog.cginc"

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            float hash(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            // 化物が力を使う間の空気の揺らめき: x = 化物のまわりの熱の揺らぎの強さ・y = 衝撃の殻の広がった角度 (化物の向きからのラジアン)・
            // z = 殻の強さ。揺らぎは空気の屈折で向きがずれるだけなので、見えるのは化物の光の霞と雲がゆらぐこと
            float4 _MrpFltHaze;
            // 化物の力の天気 (MonsterWeather): x = 巣の上の雲の渦 (0..1)・y = ありえない夕暮れの色 (0..1)・z = 霧雨 (0..1)・
            // w = 倒した後の晴れ間 (0..1)。_MrpFltWx2: xy = 巣の世界の xz・z = 渦の回った量 (秒)・w = 雲の中の放電の光 (0..1)
            float4 _MrpFltWx;
            float4 _MrpFltWx2;
            float4 _MrpFltLight;

            // 雲の高さの面へ視線を落とし、巣を中心に回る渦の雲の濃さを読む。内側ほど速く回るので、回った量をそのまま使うと
            // 模様が糸のように巻き込まれていく。半周期ずれた 2 枚を入れ替えながら混ぜ、各々は半周期より多くは回さない
            // 渦の雲の濃さ (n) と細かい筋 (det)。内側ほど速く回るので、回った量をそのまま使うと模様が糸のように巻き込まれていく。
            // 半周期ずれた 2 枚を入れ替えながら混ぜ、各々は半周期より多くは回さない
            float VortexCloud(float2 q, float r, out float det)
            {
                const float T = 24.0;
                const float rp = 4200.0;
                // 角速度 = 渦の速さ / 半径 (速さは半径 rp で一番速い)
                float om = (55.0 + 75.0 * _MrpFltWx.x) * (r / rp) * exp(1.0 - r / rp) / max(r, 300.0);
                float tau = _MrpFltWx2.z / T;
                float f1 = frac(tau), f2 = frac(tau + 0.5);
                float a1 = (f1 - 0.5) * T * om, a2 = (f2 - 0.5) * T * om;
                float2 u1 = float2(q.x * cos(a1) - q.y * sin(a1), q.x * sin(a1) + q.y * cos(a1)) * 0.00011;
                float2 u2 = float2(q.x * cos(a2) - q.y * sin(a2), q.x * sin(a2) + q.y * cos(a2)) * 0.00011 + 0.37;
                float d1 = tex2D(_Noise, u1 * 7.3 + float2(0.51, 0.27)).r, d2 = tex2D(_Noise, u2 * 7.3 + float2(0.51, 0.27)).r;
                float n1 = (tex2D(_Noise, u1).r * 0.62 + tex2D(_Noise, u1 * 2.9 + 0.13).r * 0.38) * 0.82 + d1 * 0.18;
                float n2 = (tex2D(_Noise, u2).r * 0.62 + tex2D(_Noise, u2 * 2.9 + 0.13).r * 0.38) * 0.82 + d2 * 0.18;
                float w = abs(2.0 * f1 - 1.0);
                det = lerp(d1, d2, w);
                // 腕: 中へ巻き込む対数の螺旋に沿って濃くなる (角度 − 半径の対数)
                float th = atan2(q.y, q.x) - 1.6 * log(max(r, 300.0) / rp);
                float arm = 0.5 + 0.5 * sin(2.0 * th);
                return lerp(n1, n2, w) + (arm - 0.5) * 0.3 * _MrpFltWx.x * saturate(r / 1500.0) * saturate(2.0 - r / 9000.0);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float shimmer = 0.0;
                float3 bd = normalize(_MrpFltBoss.xyz - _WorldSpaceCameraPos);
                float cb = dot(d, bd);
                // 化物から 85° より離れた空には揺らぎがほぼ届かないので、殻が無ければ何もしない (空の全画素の固定費を減らす)
                if (_MrpFltBoss.w > 0.0 && (_MrpFltHaze.x > 0.0 || _MrpFltHaze.z > 0.0) && (cb > 0.08 || _MrpFltHaze.z > 0.0))
                {
                    float ang = acos(clamp(cb, -1.0, 1.0));
                    float t = _Time.y;
                    // 熱の揺らぎ: 化物のまわりほど強く、化物より上の空へ昇りながら流れる
                    float up = saturate((d.y - bd.y) * 4.0 + 0.5);
                    float hz = _MrpFltHaze.x * exp(-ang / 0.5) * (0.5 + 0.5 * up);
                    // 揺らぎの模様はノイズの絵を 2 つの大きさで読み、上へ流す (規則的な格子に見えないよう向きの面をずらして重ねる)
                    float2 hp = float2(d.x + d.z * 0.37, d.y - d.z * 0.21) * 2.2;
                    float n1 = tex2D(_Noise, hp + float2(0.13 * t, -0.31 * t)).r * 2.0 - 1.0;
                    float n2 = tex2D(_Noise, hp * 2.7 + float2(-0.21 * t, -0.53 * t) + 0.37).r * 2.0 - 1.0;
                    n1 = n1 * 0.65 + n2 * 0.35;
                    n2 = tex2D(_Noise, hp * 1.9 + float2(0.47, -0.41 * t)).r * 2.0 - 1.0;
                    // 衝撃の殻: 化物の向きから外へ広がる薄い殻で、空気の濃さの段が向きを外へ曲げる
                    float sh = (ang - _MrpFltHaze.y) / 0.05;
                    float ring = _MrpFltHaze.z * exp(-sh * sh) * saturate(1.0 - _MrpFltHaze.y / 2.2);
                    float3 side = normalize(d - bd * cb + float3(1e-4, 0.0, 0.0));
                    d = normalize(d + float3(n1, n2 * 0.6 + abs(n1) * up * 0.5, n2) * (0.012 * hz) + side * (sh * ring * 0.012));
                    shimmer = hz * (0.55 * n1 + 0.45 * n2) + ring * (0.8 - 0.5 * sh);
                }
                float e = d.y;
                float3 fogC = _MrpFltSky.rgb;
                float3 c = float3(0.004, 0.0015, 0.003);
                // 地平の赤いにじみ (街の明かりが低い空気を照らす)
                c += fogC * exp(-max(e + 0.02, 0.0) * 9.0) * 1.05;
                bool wx = _MrpFltWx.x + _MrpFltWx.y + _MrpFltWx.w + _MrpFltWx2.w > 0.0;
                // ありえない夕暮れ: 太陽の無い夕暮れの光が雲の下の地平に細く残る (街の霞の色は C# が同じ向きへずらす)
                if (wx && _MrpFltWx.y > 0.0)
                    c += float3(0.11, 0.045, 0.012) * (_MrpFltWx.y * exp(-max(e, 0.0) * 22.0) * (1.0 - _MrpFltWx.w) * (1.0 - _MrpCity.x * 0.8));
                // 下から照らされた薄い雲 (地平に近いほど明るい)
                if (e > 0.0)
                {
                    float2 uv = d.xz / (e + 0.12) * 0.11 + float2(_Time.y * 0.002, 0.0);
                    float n = tex2D(_Noise, uv).r * 0.65 + tex2D(_Noise, uv * 2.3 + 0.31).r * 0.35;
                    float cloud = smoothstep(0.52, 0.8, n) * exp(-e * 2.5);
                    if (wx)
                    {
                        // 巣の上の渦の雲: 地面から 2100 の面へ視線を落として世界の場所で読む (巣の上に留まって回る)
                        float hgt = 2100.0 - (_WorldSpaceCameraPos.y - _MrpCity.y);
                        float3 P = _WorldSpaceCameraPos + d * (hgt / max(e, 0.03));
                        float2 q = P.xz - _MrpFltWx2.xy;
                        float r = length(q);
                        float det;
                        float vn = VortexCloud(q, r, det);
                        float vx = _MrpFltWx.x;
                        // 渦が強いほど空を厚く覆う。裏返りでは巣の真上に目が開く。倒すと巣から外へ雲が裂けていく
                        float eo = smoothstep(0.6, 1.0, vx) * (1.0 - _MrpFltWx.w);
                        float cov = smoothstep(0.5 - 0.2 * vx, 0.62 - 0.1 * vx, vn);
                        // 目のまわりは厚い雲の壁 (渦の内側の縁に雲が積み上がる)
                        float band = smoothstep(900.0, 1400.0, r) * (1.0 - smoothstep(1700.0, 3000.0, r));
                        cov = max(cov, band * eo * (0.75 + 0.25 * det));
                        cov *= 1.0 - eo * (1.0 - smoothstep(800.0, 1300.0, r * (0.8 + 0.4 * det)));
                        // 晴れ間: 巣から外へ裂け目が広がる (縁は雲の筋でいびつに)
                        float clearR = _MrpFltWx.w * 14000.0;
                        float rr = r * (0.85 + 0.3 * det);
                        cov *= 1.0 - (1.0 - smoothstep(clearR - 2200.0, clearR - 300.0, rr)) * step(0.001, _MrpFltWx.w);
                        cov *= 1.0 - exp(-e * 25.0);
                        // 厚い所は芯が暗く、薄い所と筋は下の街の光を通す
                        float core = smoothstep(0.48 - 0.06 * vx, 0.78 - 0.06 * vx, vn);
                        float3 col = float3(0.006, 0.0025, 0.004)
                            + fogC * ((0.65 - 0.6 * core) * (0.55 + 0.9 * det) * exp(-e * 1.5) * 0.8);
                        // 化物の光が雲の底を照らす (巣に近いほど)
                        float3 L = _MrpFltBoss.xyz - P;
                        col += _MrpFltBossCol.rgb * (_MrpFltBoss.w * 0.16 / (1.0 + dot(L, L) / (2600.0 * 2600.0)));
                        // 雲の中の放電で内から明るむ (まだらに)
                        float fl = _MrpFltWx2.w * exp(-r / 3200.0) * (0.3 + 0.7 * tex2D(_Noise, q * 0.00021 + float2(0.3 + _Time.y * 0.9, 0.0)).r);
                        col += float3(0.62, 0.72, 1.0) * (fl * 0.35 * (1.0 - core * 0.5));
                        // 目の壁: 真下の化物の光と夕暮れの光で内側の縁が照らされる
                        float wall = eo * band * (0.45 + 0.55 * det) * (1.0 - smoothstep(1000.0, 1900.0, r * (0.85 + 0.3 * det))) + eo * band * 0.25;
                        col += (_MrpFltBossCol.rgb * 0.5 + float3(0.34, 0.15, 0.04) * (0.7 * _MrpFltWx.y)) * wall;
                        // 残った雲は上から月の光を受け、裂け目の縁ほど強く銀に光る
                        float lining = _MrpFltWx.w * smoothstep(clearR - 2600.0, clearR - 300.0, rr) * (1.0 - smoothstep(clearR, clearR + 5000.0, rr));
                        col += float3(0.30, 0.34, 0.44) * (lining * (1.0 - 0.6 * core) * (0.6 + 0.8 * det)) + float3(0.045, 0.055, 0.08) * (_MrpFltWx.w * (1.0 - core));
                        float k = saturate(vx * 1.4 + _MrpFltWx2.w + _MrpFltWx.w * 1.5) * cov;
                        c = c * (1.0 - k * 0.92) + col * k;
                        // 目の中は雲の上の高い空: 暗く、ありえない夕暮れの光がかすかに残る
                        c += float3(0.09, 0.04, 0.022) * (_MrpFltWx.y * eo * (1.0 - smoothstep(200.0, 1500.0, r)) * (1.0 - cov));
                        cloud = max(cloud * (1.0 - vx), cov);
                    }
                    else
                        c += float3(0.28, 0.03, 0.035) * cloud * 0.45 * (1.0 - _MrpCity.x * 0.7); // 停電で下からの照り返しが消える
                    // まばらな暗い星 (雲の切れ間だけ)
                    float3 a = abs(d);
                    float2 suv = a.y >= max(a.x, a.z) ? d.xz / a.y : (a.x >= a.z ? d.yz / a.x : d.xy / a.z);
                    float2 g = suv * 70.0;
                    float h = hash(float3(floor(g), 3.0));
                    float2 pos = float2(hash(float3(floor(g), 9.0)), hash(float3(floor(g), 21.0)));
                    float s = step(0.86, h) * saturate(1.0 - length(frac(g) - pos) / 0.07);
                    c += s * (0.35 + 0.5 * _MrpFltWx.w) * smoothstep(0.08, 0.35, e) * (1.0 - cloud);
                    // 晴れ間の月夜: 光の向き (_MrpFltLight) に月があり、月の光が空気に散って空全体が青く明るむ (月が画面の外でも分かる)
                    if (_MrpFltWx.w > 0.0)
                    {
                        float3 md = normalize(_MrpFltLight.xyz);
                        float mc = dot(d, md);
                        float disk = smoothstep(0.99985, 0.99992, mc);
                        float halo = exp((mc - 1.0) * 90.0) * 0.25 + exp((mc - 1.0) * 9.0) * 0.07 + exp((mc - 1.0) * 1.6) * 0.05;
                        float3 night = float3(0.03, 0.048, 0.1) * (0.55 + 0.45 * exp(-e * 2.0));
                        c += (float3(0.85, 0.88, 0.95) * (disk * 1.6 + halo) + night) * _MrpFltWx.w * (1.0 - cloud * 0.85);
                    }
                }
                else c = lerp(c, fogC, saturate(-e * 20.0));
                // 地面に溜まる霧は地平の近くの空も霞ませる (街の物に掛かる霧と同じ式を、視線の先まで)
                if (_MrpFltLowFog.x > 0.0) c = lerp(c, LowFogColor(fogC, max(_MrpCity.x, MonsterShade(_WorldSpaceCameraPos.xz + d.xz * 300.0))), LowFog(_WorldSpaceCameraPos, _WorldSpaceCameraPos + d * 3000.0, _MrpCity.y));
                // 化物の光が霞と低い雲に散る (視線は空の果てまで)
                // 揺らいだ空気を通る光は明るさがまたたく (熱の揺らぎ) / 殻の縁で集まって明るむ (屈折の縁)
                c += BossScatter(_WorldSpaceCameraPos + d * 20000.0) * max(1.0 + shimmer * 0.9, 0.2);
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
