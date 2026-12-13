// 体が根と花に呑まれる絵 (6 層) を、進み _Grow (0〜1) の時の姿に組む。育ちの絵 (MRP/Overgrow) と崩れる絵 (MRP/OvergrowMelt) が使う。
// _ColorTex = 3×2 の升 (上の段 根・花・枝 / 下の段 表皮・床の根・溜まり)。色は育ちきった物、A は覆い (表皮だけは樹皮の割れ目の濃さ)。
// _TimeTex = 2×1 の升。その画素が現れる進み (左 R 表皮・G 床の根・B 根・A 花 / 右 R 溜まり・G 枝)。250/255 を超える値 = 現れない。
#ifndef MRP_OVERGROW_INCLUDED
#define MRP_OVERGROW_INCLUDED
#include "UnityCG.cginc"

sampler2D _ColorTex, _TimeTex;
float _Grow;
float4 _Cell;      // 升の中の原点 (x, y) と、1 単位が升の何割か (x, y)
#ifndef OVERGROW_TINT
float4 _Tint;      // その人の体の色 (樹皮に残る)
#define OVERGROW_TINT _Tint
#endif
static float gLod = 0;   // 絵の縮小版の段 (画面での大きさから。FragLod で決める)

#define T_SCALE (255.0 / 250.0 * 1.06)
#define FLOOR_V -0.72   // これより下だけに床の影が落ちる

void FragLod(float2 p) { gLod = max(0, log2(max(length(ddx(p)), length(ddy(p))) * 160.0) - 0.4); }   // 160 = 絵の 1 単位の画素

float2 CellUv(float2 p) { return _Cell.xy + p * _Cell.zw; }
float InCell(float2 c) { float2 q = step(0.002, c) * step(c, 0.998); return q.x * q.y; }

// 升の縁の外の画素が混ざらないよう、升の内側へ寄せて引く
fixed4 Layer(float2 c, float col, float row)
{
    c = clamp(c, 0.003, 0.997);
    return tex2Dlod(_ColorTex, float4((c.x + col) / 3.0, (c.y + row) * 0.5, 0, gLod));
}
float4 TimeA(float2 c) { c = clamp(c, 0.003, 0.997); return tex2Dlod(_TimeTex, float4(c.x * 0.5, c.y, 0, 0)) * T_SCALE; }
float4 TimeB(float2 c) { c = clamp(c, 0.003, 0.997); return tex2Dlod(_TimeTex, float4(c.x * 0.5 + 0.5, c.y, 0, 0)) * T_SCALE; }
float Born(float t, float soft) { return smoothstep(-soft, soft, _Grow - t) * step(t, 1.05); }

// d = 前もって掛け合わせた色
void Over(inout float4 d, float3 c, float a) { d = float4(c * a + d.rgb * (1 - a), a + d.a * (1 - a)); }

// 体に乗る物 (表皮の変わり目・体を這う根) を d へ重ねる。p = 体の絵の単位・ink = 体の絵の不透明さ
void Skin(inout float4 d, float2 p, float ink)
{
    float2 c = CellUv(p);
    float4 t = TimeA(c);
    float4 sk = Layer(c, 0, 0);
    float s = _Grow - t.r, on = step(t.r, 1.05) * ink;
    // 根が届く前に、皮の下を黒い脈が走り、まわりがくすむ
    float vein = sk.a * smoothstep(-0.16, -0.01, s) * 0.85;
    Over(d, float3(0.05, 0.035, 0.03), max(vein, smoothstep(-0.10, 0.06, s) * 0.45) * on);
    // 割れ目から先に樹皮になる。樹皮には体の色が残る
    float3 wood = sk.rgb * (0.58 + 0.42 * saturate(OVERGROW_TINT.rgb * 1.5 + 0.12));
    Over(d, wood, smoothstep(0.0, 0.10, s - (1 - sk.a) * 0.05) * on * 0.96);
    // 根の影 → 根
    float2 o = float2(-0.022, 0.028) * _Cell.zw;
    float sh = Layer(c + o, 0, 1).a * Born(TimeA(c + o).b, 0.02);
    Over(d, 0, sh * 0.5 * ink);
    fixed4 cl = Layer(c, 0, 1);
    Over(d, cl.rgb, cl.a * Born(t.b, 0.012) * ink);
}

// 床の物 (溜まり・影・床の根・体の裾から床へ下りた根)。体の奥に置く
float4 Ground(float2 p, float ink)
{
    float2 c = CellUv(p);
    float4 d = 0, ta = TimeA(c), tb = TimeB(c);
    fixed4 po = Layer(c, 2, 0), fl = Layer(c, 1, 0), cl = Layer(c, 0, 1);
    Over(d, po.rgb, po.a * Born(tb.r, 0.05));
    float2 o = float2(-0.028, 0.034) * _Cell.zw;
    float4 tao = TimeA(c + o);
    float sh = max(Layer(c + o, 1, 0).a * Born(tao.g, 0.02), Layer(c + o, 0, 1).a * Born(tao.b, 0.02));
    Over(d, 0, sh * 0.45 * smoothstep(FLOOR_V + 0.12, FLOOR_V - 0.12, p.y) * (1 - ink));
    Over(d, fl.rgb, fl.a * Born(ta.g, 0.012));
    return d * (1 - ink);
}

// 体の外へはみ出した根 (裾から床へ) は床の側、上の縁を越えた根は枝の側へ入れる
void ClimbOut(inout float4 d, float2 p, float ink, float low)
{
    float2 c = CellUv(p);
    fixed4 cl = Layer(c, 0, 1);
    float side = smoothstep(FLOOR_V + 0.05, FLOOR_V - 0.05, p.y);
    Over(d, cl.rgb, cl.a * Born(TimeA(c).b, 0.012) * (1 - ink) * (low > 0.5 ? side : 1 - side));
}

// 体の手前の枝と花
void Limbs(inout float4 d, float2 p, float ink)
{
    float2 c = CellUv(p), o = float2(-0.022, 0.028) * _Cell.zw;
    float sh = Layer(c + o, 2, 1).a * Born(TimeB(c + o).g, 0.02);
    Over(d, 0, sh * 0.45 * max(ink, d.a));
    fixed4 li = Layer(c, 2, 1), bl = Layer(c, 1, 1);
    Over(d, li.rgb, li.a * Born(TimeB(c).g, 0.012));
    Over(d, bl.rgb, bl.a * Born(TimeA(c).a, 0.012));
}
#endif
