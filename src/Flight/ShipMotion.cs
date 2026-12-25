using System;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D で飛んでいるスケルドの動きを、2D の船内で感じる力に直す (電文は足さない。席の人の状態は全員に届いている)。
// 速さの変わり方と機体の傾きから、船内の物が押される力を出し、ばねで揺れ戻しながら追う。弾や衝突は衝撃として足す。
// 席が空いている間は、舵の無い船がゆっくり大きく揺れ続ける。
// 使い手 = 画面と人の揺れ (ShipSway)・船体のひずみ (HullStress)・床のひびの開き (StrainCracks)
internal static class ShipMotion
{
    private const float AccelRef = 92f;        // この加速 (場面の単位/秒²) で 1 = 全力で曲がった時ほど
    private const float GravityPart = 0.35f;   // 機体の傾きで床が傾いて感じる分
    private const float SpringHz = 0.85f, SpringDamp = 0.34f;
    private const float ShakeDecay = 2.6f;

    internal static bool On { get; private set; }
    // 船内の物が押される向きと強さ (世界の 2D・1 = 全力で曲がった時ほど)
    internal static float X { get; private set; }
    internal static float Y { get; private set; }
    internal static float Load { get; private set; }
    internal static float Shake { get; private set; }  // 衝撃の残り (0〜1.6)
    internal static float Goal { get; private set; }   // ばねを通す前の力の大きさ (船体に掛かっている力)

    private static float _vx, _vy, _tx, _ty;
    private static float _lastT, _lastHull = -1f;
    private static bool _has;
    private static Vector3 _v0;
    private static double _recv, _sampleAt;
    private static float _driftSeed;

    internal static void Reset()
    {
        On = false;
        X = Y = Load = Shake = Goal = 0f;
        _vx = _vy = _tx = _ty = 0f;
        _has = false;
        _lastHull = -1f;
        _driftSeed = FxMath.Range(0f, 60f);
    }

    // マップが左右反転していると、船の前 (航行の部屋の側) は左
    internal static float Nose
    {
        get
        {
            if (_noseGen == Terrain.GameClock.TerrainGen) return _nose;
            var ship = ShipStatus.Instance;
            if (!ship) return 1f;
            _noseGen = Terrain.GameClock.TerrainGen;
            return _nose = ship.transform.lossyScale.x < 0f ? -1f : 1f;
        }
    }
    private static float _nose = 1f;
    private static int _noseGen = -1;

    // 毎フレーム (戦いの間だけ)
    internal static void Tick(float dt)
    {
        if (!Battle.Active) { if (On) Reset(); return; }
        if (!On) { Reset(); On = true; }
        dt = FxMath.Min(dt, 0.05f);
        Sample();
        // ばね (揺れ戻しが残る)
        float w = SpringHz * 2f * FxMath.PI;
        _vx += (w * w * (_tx - X) - 2f * SpringDamp * w * _vx) * dt;
        _vy += (w * w * (_ty - Y) - 2f * SpringDamp * w * _vy) * dt;
        X = FxMath.Clamp(X + _vx * dt, -1.7f, 1.7f);
        Y = FxMath.Clamp(Y + _vy * dt, -1.7f, 1.7f);
        Load = FxMath.Sqrt(X * X + Y * Y);
        Shake *= FxMath.Exp(-ShakeDecay * dt);
        if (Shake < 0.004f) Shake = 0f;
        // 船体が削られた分だけ震える
        float hull = Battle.HullHp;
        if (_lastHull >= 0f && hull < _lastHull - 0.5f)
        {
            float k = FxMath.Min(0.5f, (_lastHull - hull) / 60f);
            Shake = FxMath.Min(1.6f, Shake + k);
            ShipSway.Chip(k);
        }
        _lastHull = hull;
    }

    private static void Sample()
    {
        int seat = Battle.SeatPid;
        double now = FlightWire.Mono();
        if (seat < 0 && Hide.Hidden) { Set(0f, 0.03f * FxMath.Sin(Time.time * 0.9f)); _has = false; return; } // 棟の裏で止まっている
        bool auto = seat < 0 && Hide.Chasing;
        if (seat < 0 && !auto)
        {
            // 舵の無い船: 周期の違う揺れを重ねて、同じ揺れを繰り返さない
            float t = Time.time + _driftSeed;
            Set(0.22f * FxMath.Sin(t * 0.61f) + 0.1f * FxMath.Sin(t * 1.37f + 1f), 0.5f * FxMath.Sin(t * 0.43f + 2f) + 0.16f * FxMath.Sin(t * 1.13f));
            _has = false;
            return;
        }
        float at;
        Vector3 v;
        Quaternion q;
        if (PlayerControl.LocalPlayer && seat == PlayerControl.LocalPlayer.PlayerId)
        {
            // 自分が席の人 (ホストなら船体のひずみを数える): 手元の船から 0.1 秒ごとに
            if (now < _sampleAt) return;
            _sampleAt = now + 0.1;
            if (!Arena.LocalMotion(out v, out q)) return;
            at = (float)(now % 10000.0);
        }
        else
        {
            double recv;
            if (auto) { if (!Hide.ShipPose(out _, out v, out q, out recv)) return; at = (float)(recv % 10000.0); }
            else if (!FlightWire.PilotMotion(seat, out at, out v, out q, out recv)) { Set(_tx * 0.9f, _ty * 0.9f); return; }
            if (recv == _recv) return;
            _recv = recv;
        }
        float dt = at - _lastT;
        _lastT = at;
        if (!_has || dt <= 0.01f || dt > 1f) { _has = true; _v0 = v; return; }
        float ax = (v.x - _v0.x) / dt, ay = (v.y - _v0.y) / dt, az = (v.z - _v0.z) / dt;
        _v0 = v;
        Axes(q, out var fwd, out var right);
        float af = ax * fwd.x + ay * fwd.y + az * fwd.z, ar = ax * right.x + ay * right.y + az * right.z;
        // 船内の物は、船が動く向きと反対へ残される。傾いた床では低い側へ寄る
        float f = -af / AccelRef - GravityPart * fwd.y, r = -ar / AccelRef - GravityPart * right.y;
        f = Soft(f); r = Soft(r);
        // 2D: 前 = 航行の部屋の側・船の右 = 下
        Set(f * Nose, -r);
    }

    private static void Set(float x, float y)
    {
        _tx = x; _ty = y;
        Goal = FxMath.Sqrt(x * x + y * y);
    }

    // 大きな値をなだらかに 1.5 で頭打ちにする
    private static float Soft(float v) => v / FxMath.Sqrt(1f + v * v * 0.44f);

    private static void Axes(Quaternion q, out Vector3 fwd, out Vector3 right)
    {
        float x = q.x, y = q.y, z = q.z, w = q.w;
        fwd = FxMath.V3(2f * (x * z + w * y), 2f * (y * z - w * x), 1f - 2f * (x * x + y * y));
        right = FxMath.V3(1f - 2f * (y * y + z * z), 2f * (x * y + w * z), 2f * (x * z - w * y));
    }

    // 衝撃: 船が (dx, dy) (世界の 2D) の向きへ突き飛ばされた。中の物は反対へ投げ出される
    internal static void Jolt(float dx, float dy, float power)
    {
        if (!On) return;
        float l = FxMath.Sqrt(dx * dx + dy * dy);
        if (l > 1e-4f) { dx /= l; dy /= l; }
        _vx -= dx * power * 7.5f;
        _vy -= dy * power * 7.5f;
        Shake = FxMath.Min(1.6f, Shake + power * 0.8f);
        ShipSway.Hit(power);
    }

    // 近くでひびが走った: 向きの無い震えだけ
    internal static void Tremble(float k) => Shake = FxMath.Min(1.6f, Shake + k);

    // 船の形の座標 (x = 右・y = 上・z = 前) の向きへの衝撃
    internal static void JoltShip(float right, float up, float fwd, float power) => Jolt(fwd * Nose, -right, power * (0.6f + 0.4f * FxMath.Min(1f, FxMath.Sqrt(right * right + fwd * fwd))));

    // 化物の技が席の船に当たった (3D の外の端末でも呼ぶ)
    internal static void Struck(int pid, int from, float power)
    {
        if (!On) return;
        float r = 0f, u = 0f, f = -1f;
        if (FlightWire.PilotPos(pid, out var p, out var q) && FlightWire.PilotPos(from, out var m, out _))
        {
            // 化物から船への向きを船の座標に直す
            float dx = p.x - m.x, dy = p.y - m.y, dz = p.z - m.z, l = FxMath.Max(1f, FxMath.Sqrt(dx * dx + dy * dy + dz * dz));
            Axes(q, out var fwd, out var right);
            f = (dx * fwd.x + dy * fwd.y + dz * fwd.z) / l;
            r = (dx * right.x + dy * right.y + dz * right.z) / l;
            u = dy / l;
        }
        JoltShip(r, u, f, power);
    }

    // 確かめ用: 衝撃と、ばねの行き先
    internal static void DebugPush(float x, float y) { _vx += x * 7.5f; _vy += y * 7.5f; }

    internal static string Stat() => $"motion(on={On} x={X:0.00} y={Y:0.00} goal={Goal:0.00} shake={Shake:0.00})";
}
