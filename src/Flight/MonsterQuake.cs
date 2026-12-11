using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物の力と動きが地面と空気を揺さぶる (どの画面でも技の出来事と化物の描く姿から同じに決まり、通信は増えない):
//   ・地面の波: 柱・噛みつき・段上がり・大技で、巣から外へ地表を伝わる波が走り、街・灯・車が根元から揺さぶられる
//     (シェーダの FlightQuake.cginc が同じ式で頂点をずらす・見た目だけ)。波は停電の前線 (1 秒に 1000〜1300) より速く走るので、
//     明かりが消える前の街が揺れて見える。
//   ・巣のまわりの震え: 化物が向きを回す (根が舗装をこする)・溜め・大技の予告・柱を出している間。
//   ・空気の衝撃の殻: 柱・段上がり・大技の瞬間に化物から球の殻が広がり、空と画面の向こうが殻の縁で外へ曲がる。殻が自分の所を
//     通り過ぎた瞬間にカメラが揺れる。
//   ・熱の揺らぎ: 化物のまわりの空気が揺らめき (いる間ずっと薄く・力を溜める間は強く)、柱の通り道の空気も揺らぐ。
// カメラの揺れの強さは C++ へ (FlightNative.Sag の 8 つ目)、空と画面の揺らぎは全体の値と FlightPost へ渡す
internal static class MonsterQuake
{
    private static readonly int QuakeId = Shader.PropertyToID("_MrpFltQuake");
    private static readonly int Quake2Id = Shader.PropertyToID("_MrpFltQuake2");
    private static readonly int HazeId = Shader.PropertyToID("_MrpFltHaze");

    private const float RingSpeed = 2600f;   // 地面の波の速さ (停電の前線より速い)
    private const float RingLife = 4.6f;     // 波が街の外へ抜けるまでの秒
    private const float RingTail = 700f;     // 前線の後ろで揺れが 1/e になる距離
    private const float TremorR = 2200f;     // 巣のまわりの震えの届く半径
    private const float ShellSpeed = 3200f;  // 空気の衝撃の殻の広がる速さ
    private const float ShellLife = 2.4f;

    private static float _ringT = -1f, _ringA;
    private static float _shellT = -1f, _shellA;
    private static float _chargeT = -1f, _cueT = -1f;
    private static float _tremor;
    private static float _lastYaw = float.NaN;
    private static bool _shellHit, _ringHeard;

    private static Vector4 _q, _q2, _haze;
    private static bool _wroteQ, _wroteQ2, _wroteHaze;

    // C++ のカメラへ渡す揺れの強さ (0..3・揺れの設定は C++ が掛ける)
    internal static float Camera;
    // 画面の揺らぎへ渡す値: 殻の半径 (世界の単位・0 = 無し) と強さ・柱のまわりの熱の揺らぎの強さ
    internal static float ShellR, ShellK, BeamHaze;

    private static void Ring(float a)
    {
        // 前の波がまだ強ければ弱い波で上書きしない
        if (_ringT >= 0f && RingAmp(_ringT, _ringA) > a) return;
        _ringT = 0f; _ringA = a; _ringHeard = false;
    }

    private static void Shell(float k)
    {
        _shellA = _shellT >= 0f ? Math.Max(k, _shellA * (1f - _shellT / ShellLife)) : k;
        _shellT = 0f;
        _shellHit = false;
    }

    private static float RingAmp(float t, float a) => a * MathF.Exp(-t / 2.2f);

    internal static void OnAbyss(int kind)
    {
        switch (kind)
        {
            case 0: _chargeT = 0f; break;
            case 1: _chargeT = -1f; Ring(14f); Shell(1f); break;
            case 2: Ring(6f); break;
            case 3: Ring(28f); Shell(1.6f); break;
        }
    }

    // 自分の技が当たった手応え (カメラの短い突き上げ)
    // 船側の練習戦では出さない (化物の人の手元の反動なので、離れた船のカメラは揺らさない)
    internal static void Kick(float v) { if (v > _joltV && !Spar.Pilot) _joltV = v; }

    // 映像の台本が決める揺れ (巣のまわりの震え・地面の波の前線の半径と強さ・カメラの揺れ)。出ている間は技の波と地鳴りを使わない
    private static bool _cine;
    private static float _cineTremor, _cineRingR, _cineRingA, _cineCam;
    internal static void Cine(float tremor, float ringR, float ringA, float cam)
    {
        _cine = true;
        _cineTremor = tremor; _cineRingR = ringR; _cineRingA = ringA; _cineCam = cam;
    }
    internal static void CineOff()
    {
        if (!_cine) return;
        _cine = false;
        _tremor = 0f;
    }

    internal static void OnRite(int cue)
    {
        if (cue == 0) { _cueT = 0f; return; }
        _cueT = -1f;
        Ring(20f);
        Shell(1.3f);
    }

    internal static void Reset()
    {
        _ringT = _shellT = _chargeT = _cueT = -1f;
        _tremor = _turn = 0f;
        _cine = false;
        _lastYaw = float.NaN;
        Camera = ShellR = ShellK = BeamHaze = _joltV = 0f;
        _q.x = _q.y = _q.z = _q.w = 0f;
        _q2.x = _q2.y = _q2.z = _q2.w = 0f;
        _haze.x = _haze.y = _haze.z = _haze.w = 0f;
        if (_wroteQ) { _wroteQ = false; Shader.SetGlobalVector(QuakeId, _q); }
        if (_wroteQ2) { _wroteQ2 = false; Shader.SetGlobalVector(Quake2Id, _q2); }
        if (_wroteHaze) { _wroteHaze = false; Shader.SetGlobalVector(HazeId, _haze); }
    }

    // 毎フレーム (3D の場面の間だけ)。bx, bz = 化物の場面の xz・qy, qw ほか = 化物の描く姿の向き・cam = カメラの場面の位置・
    // beam = 柱を出しているか・worldDx = 場面の座標からシェーダの世界の座標へのずれ (x)
    internal static void Tick(float dt, bool found, float bx, float by, float bz, float qx, float qy, float qz, float qw,
        float cx, float cy, float cz, float ground, bool beam, float worldDx)
    {
        if (!found)
        {
            if (_wroteQ || _wroteQ2 || _wroteHaze) Reset();
            return;
        }
        // 化物が向きを回す速さ (度/秒)。描く姿の前の向きの左右の角度の差から
        float fx = 2f * (qx * qz + qw * qy), fz = 1f - 2f * (qx * qx + qy * qy);
        float yaw = MathF.Atan2(fx, fz);
        // 回る速さは 0.25 秒の窓の向きの差で測る (遠くの化物の向きは受信ごとに段になり、フレームごとの差は跳ねる)。
        // ゆっくり向ける程度 (毎秒 6 度まで) は揺らさない
        if (float.IsNaN(_lastYaw)) { _lastYaw = yaw; _yawT = 0f; }
        _yawT += dt;
        if (_yawT >= 0.25f)
        {
            float dy = yaw - _lastYaw;
            if (dy > MathF.PI) dy -= 2f * MathF.PI; else if (dy < -MathF.PI) dy += 2f * MathF.PI;
            _turn = MathF.Abs(dy) / _yawT * (180f / MathF.PI);
            _lastYaw = yaw;
            _yawT = 0f;
        }
        float turn = Math.Max(_turn - 6f, 0f);

        // 巣のまわりの震え: 回す (根が舗装をこする)・溜め・大技の予告・柱を出している間
        float charge = 0f;
        if (_chargeT >= 0f) { _chargeT += dt; charge = Math.Min(_chargeT / Monster.ChargeSec, 1f); if (_chargeT > Monster.ChargeSec + 1f) _chargeT = -1f; }
        float cue = 0f;
        if (_cueT >= 0f) { _cueT += dt; cue = Math.Min(_cueT / 1.2f, 1f); if (_cueT > 2.6f) _cueT = -1f; }
        float target = Math.Min(turn / 40f, 1f) * 4f + 6f * charge + 8f * cue + (beam ? 4f : 0f);
        _tremor += (target - _tremor) * Math.Min(dt * (target > _tremor ? 6f : 2f), 1f);
        if (_tremor < 0.02f) _tremor = 0f;
        if (_cine) _tremor = _cineTremor;

        // 地面の波
        float ringR = 0f, ringA = 0f;
        if (_ringT >= 0f)
        {
            _ringT += dt;
            if (_ringT > RingLife) _ringT = -1f;
            else { ringR = RingSpeed * _ringT; ringA = RingAmp(_ringT, _ringA); }
        }
        if (_cine) { ringR = _cineRingR; ringA = _cineRingA; _ringHeard = true; }
        // 空気の衝撃の殻
        float shellK = 0f, shellR = 0f;
        float ddx = cx - bx, ddy = cy - by, ddz = cz - bz;
        float camDist = MathF.Sqrt(ddx * ddx + ddy * ddy + ddz * ddz);
        float jolt = 0f;
        if (_shellT >= 0f)
        {
            _shellT += dt;
            if (_shellT > ShellLife) _shellT = -1f;
            else
            {
                shellR = ShellSpeed * _shellT;
                shellK = _shellA * (1f - _shellT / ShellLife);
                // 殻が自分の所を通った瞬間に揺れる (化物から離れるほど弱い)
                if (!_shellHit && shellR >= camDist)
                {
                    _shellHit = true;
                    jolt = shellK * 1.0f / (1f + camDist / 3000f);
                }
            }
        }
        ShellR = shellR; ShellK = shellK;
        BeamHaze = beam ? 1f : 0f;
        _beamNow = beam;

        // カメラ: 地面の波と震えは低い所ほど強く (空の高い所では地面の揺れは伝わらない)・殻は高さに関わらず
        float hc = cy - ground;
        float low = 0.6f + 0.4f * Math.Clamp(1f - hc / 500f, 0f, 1f);
        float dxz = MathF.Sqrt(ddx * ddx + ddz * ddz);
        float cam = 0f;
        // 波が自分の所を通った瞬間に地鳴り (巣のすぐ上では技の音と重なるので鳴らさない)
        if (ringA > 0f && !_ringHeard && ringR > dxz)
        {
            _ringHeard = true;
            if (dxz > 300f) FlightSound.Quake(ringA / 14f / (1f + dxz / 4000f) * (0.6f + 0.4f * low));
        }
        if (ringA > 0f && ringR > dxz)
        {
            float behind = ringR - dxz;
            cam += ringA * Math.Min(behind / 80f, 1f) * MathF.Exp(-behind / RingTail) / (1f + dxz / 4000f) * 0.1f;
        }
        cam += _tremor * Math.Clamp(1f - dxz / (TremorR * 1.6f), 0f, 1f) * 0.1f;
        cam *= low;
        if (_cine) cam = _cineCam;
        // 殻の一撃は 0.2 秒ほどで引く
        _joltV = _joltV * MathF.Exp(-dt * 5f) + jolt;
        if (_joltV < 0.01f) _joltV = 0f;
        Camera = Math.Min(cam + _joltV, 3f);
        _maxCam = Math.Max(_maxCam, Camera); _maxRing = Math.Max(_maxRing, ringA); _maxTremor = Math.Max(_maxTremor, _tremor); _maxShell = Math.Max(_maxShell, shellK);

        // シェーダへ (変わった時だけ)
        // 地面の波と震えは巣の位置を共有する (震えだけの間も xy を入れる)
        float wx = bx + worldDx;
        if (ringA > 0f || _tremor > 0f || _wroteQ)
        {
            bool on = ringA > 0f || _tremor > 0f;
            _q.x = wx; _q.y = bz; _q.z = ringR; _q.w = ringA;
            _wroteQ = on;
            Shader.SetGlobalVector(QuakeId, _q);
        }
        if (_tremor > 0f || ringA > 0f || _wroteQ2)
        {
            _q2.x = _tremor; _q2.y = TremorR; _q2.z = Battle.NestRadius + 60f;
            _wroteQ2 = _tremor > 0f || ringA > 0f;
            Shader.SetGlobalVector(Quake2Id, _q2);
        }
        // 空: 化物のまわりの熱の揺らぎはいる間ずっと薄く、溜め・大技の予告・柱で強く。殻はカメラから見た広がりの角度で
        float haze = 0.3f + 0.9f * charge + 1f * cue + (beam ? 0.7f : 0f);
        float ang = shellK > 0f ? MathF.Atan2(shellR, Math.Max(camDist, 1f)) : 0f;
        if (Math.Abs(haze - _haze.x) > 0.01f || ang != _haze.y || shellK != _haze.z || !_wroteHaze)
        {
            _haze.x = haze; _haze.y = ang; _haze.z = shellK;
            _wroteHaze = true;
            Shader.SetGlobalVector(HazeId, _haze);
        }
    }

    private static float _joltV, _turn, _yawT;
    private static bool _beamNow;
    private static float _maxCam, _maxRing, _maxTremor, _maxShell;

    internal static string TakeInfo()
    {
        string s = $"cam={_maxCam:0.00} ring={_maxRing:0.0} tremor={_maxTremor:0.00} shell={_maxShell:0.00} now={Camera:0.00} turn={_turn:0.0} beam={_beamNow}";
        _maxCam = _maxRing = _maxTremor = _maxShell = 0f;
        return s;
    }
}
