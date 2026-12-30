// 停電した船の灯り。船全体を覆う板 1 枚を手前に重ね、描き上がった絵に灯りの色を掛ける (2 * 元の色 * この色 = 明るくもできる)。
//   _MainTex = 船全体の光の地図。R = 赤い表示灯・G = 外から見える障子と窓・B = ガラスの向こうの空・A = 家の中にいる人に見える部屋の灯り
//   _Win0〜3 = 点いている窓 (x, y, 届く距離, 強さ)。G はこの近くだけに出る
//   _Room = 自分が中にいる家の範囲 (x0, y0, x1, y1)・_RoomOn = 屋根の開き具合。中では外の灯りの代わりに A を使う
//   _Mix = 停電の効き (0 = ふだんのまま)
Shader "MRP/DarkShip"
{
    Properties
    {
        _MainTex ("Light map", 2D) = "black" {}
        _Ambient ("Ambient", Color) = (0.2,0.18,0.24,1)
        _Red ("Red lamps", Color) = (1,0.2,0.13,1)
        _Warm ("Windows", Color) = (1,0.8,0.5,1)
        _Sky ("Sky", Color) = (0.6,0.3,0.2,1)
        _Level ("Levels (red, room, sky, unused)", Vector) = (1,1,1,0)
        _Win0 ("Window 0", Vector) = (0,0,1,0)
        _Win1 ("Window 1", Vector) = (0,0,1,0)
        _Win2 ("Window 2", Vector) = (0,0,1,0)
        _Win3 ("Window 3", Vector) = (0,0,1,0)
        _Room ("Room", Vector) = (0,0,0,0)
        _RoomOn ("Room on", Float) = 0
        _Mix ("Mix", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "IgnoreProjector" = "True" "RenderType" = "Transparent" "PreviewType" = "Plane" "CanUseSpriteAtlas" = "False" }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest Always
        ColorMask RGB
        Blend DstColor SrcColor

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _Win0, _Win1, _Win2, _Win3, _Room, _Level;
            half4 _Ambient, _Red, _Warm, _Sky;
            float _RoomOn, _Mix;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 world : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.world = mul(unity_ObjectToWorld, v.vertex).xy;
                return o;
            }

            float Win(float4 w, float2 p)
            {
                float2 d = (p - w.xy) / w.z;
                return w.w * saturate((1.0 - dot(d, d)) * 3.0);
            }

            half4 frag(v2f i) : SV_Target
            {
                half4 m = tex2D(_MainTex, i.uv);
                float win = max(max(Win(_Win0, i.world), Win(_Win1, i.world)), max(Win(_Win2, i.world), Win(_Win3, i.world)));
                float2 a = saturate((i.world - _Room.xy) * 8.0), b = saturate((_Room.zw - i.world) * 8.0);
                float inside = a.x * a.y * b.x * b.y * _RoomOn;
                half red = m.r * _Level.x * (1.0 - 0.85 * inside);
                half warm = lerp(m.g * win, m.a * _Level.y, inside);
                half3 c = _Ambient.rgb + _Red.rgb * red + _Warm.rgb * warm + _Sky.rgb * (m.b * _Level.z);
                c = lerp(half3(1, 1, 1), min(c, 2.0), _Mix);
                return half4(c * 0.5, 1);
            }
            ENDCG
        }
    }
}
