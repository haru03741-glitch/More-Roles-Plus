// 3D の艦隊戦の電波塔が折れて倒れる (映像の間だけ)。第一の台の辺りの鉄骨が座屈して弧に曲がり、その上は形を保ったまま倒れ込む。
// 塔の物かどうかは倒れる前の場所で決まるので、鉄骨も展望台も航空障害灯も同じ式で一緒に動く
float4 _MrpTowerAt; // xy = 足元の世界の xz・z = 折れ目の高さ (地面から)・w = 1 なら倒れている
float4 _MrpTower;   // xy = 倒れる向き (世界の xz)・z = 曲がった角 (ラジアン)・w = 折れ目より上の溶け 0..1
float4 _MrpTower2;  // x = 折れ目より下の溶け 0..1
#define TOWER_BUCKLE 110.0

bool InTower(float3 wp, float ground)
{
    float2 d = abs(wp.xz - _MrpTowerAt.xy);
    return _MrpTowerAt.w > 0.5 && max(d.x, d.y) < 130.0 && wp.y - ground > 6.0;
}

// その高さの溶け具合。上の塊は先から溶ける
float TowerMelt(float h)
{
    float up = saturate((h - _MrpTowerAt.z) / 1100.0);
    float top = saturate(_MrpTower.w * 1.7 - 0.7 * (1.0 - up));
    return lerp(_MrpTower2.x, top, smoothstep(_MrpTowerAt.z - 20.0, _MrpTowerAt.z + 60.0, h));
}

// 倒れる前の世界の位置 wp → 倒れた後とのずれ。n も一緒に回す
float3 TowerOffset(float3 wp, float ground, inout float3 n)
{
    float h = wp.y - ground, s = h - _MrpTowerAt.z;
    float3 o = 0.0;
    float A = _MrpTower.z;
    if (s > 0.0 && A > 1e-3)
    {
        float2 rel = wp.xz - _MrpTowerAt.xy, d = _MrpTower.xy;
        float c = dot(rel, d);
        float b = min(s, TOWER_BUCKLE), k = A / TOWER_BUCKLE, a = k * b, sa, ca;
        sincos(a, sa, ca);
        float over = s - b;
        float along = (1.0 - ca) / k + over * sa + c * ca;
        float up = sa / k + over * ca - c * sa;
        o.xz = d * (along - c);
        o.y = _MrpTowerAt.z + up - h;
        float na = dot(n.xz, d);
        n = float3(0, n.y * ca - na * sa, 0) + float3(n.x + d.x * (na * ca + n.y * sa - na), 0, n.z + d.y * (na * ca + n.y * sa - na));
        // 地面を打った所は潰れて、瓦礫の厚みだけが残る
        o.y = max(o.y, 4.0 + 14.0 * frac(h * 0.137) - h);
    }
    // 溶けながら沈む
    float m = TowerMelt(h), fall = saturate((m - 0.5) / 0.5);
    o.y -= 260.0 * fall * fall;
    return o;
}
