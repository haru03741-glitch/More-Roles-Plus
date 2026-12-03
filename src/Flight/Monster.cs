using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 宇宙の化物 (形 1) の技。化物の人の手元で決め、当たった時だけホストへ申告する (Battle の Strike)。
//   舌 (F): 前へ伸びて戻る。先か途中が席のスケルドに触れると傷 + 口へ引き寄せる (席の人の手元で船を引く)。
//   噛みつき (右を押している間に口が開き、離すと閉じる): 十分に開いてから閉じた時、口の前にスケルドがいれば大きな傷。
//   怯み: 目に当たるとホストが配る。口が閉じ、少しの間は技が出ない。
// 顎の開きと舌の伸びは状態の電文に載り、受け手は部品を動かし、ホストは弱点の倍率に使う。
// 舌の付け根・噛む点・体の半径は化物の形 (monster.mrpm) の印から読む (無ければ下の値)
internal static unsafe class Monster
{
    // 値 (確かめ用に flight battle set で替える)
    internal static float TongueWait = 6f, TongueDmg = 10f, PullSec = 1.2f, PullSpeed = 70f;
    internal static float BiteReach = 70f, BiteWait = 4f, BiteDmg = 45f, BiteMinOpen = 0.35f;
    internal static float FlinchSec = 0.7f;
    private const float TongueOut = 0.25f, TongueHold = 0.15f, TongueBack = 0.4f, JawOpenSec = 0.5f, JawShutSec = 0.12f;
    private const float SkeldRadius = 22f;     // 舌が触れたとみなすスケルドの中心からの距離
    private const float PullStop = 45f;        // 口のここまで寄ったら引くのをやめる
    // 形の印から読む寸法 (印の種類は tools/make-flight-models.py の MK_TONGUE / MK_TONGUE_TIP / MK_BITE と同じ)
    private const int MkTongue = 7, MkTongueTip = 8, MkBite = 9;
    // 下の値は今の形 (星を喰う花) と同じ。印が読めなかった時だけ使う
    private static float _tongueReach = 160f;  // 舌の伸び (入れ子の筒の伸びの合計)
    private static float _tongueBaseY = 0f, _tongueBaseZ = -6f, _tongueDirY = 0f, _tongueDirZ = 1f, _tongueRest = 63.8f;
    private static float _biteY = 0f, _biteZ = 124f;
    private static float _bodyRadius = 150f;   // 席の船がこれより化物の中心に寄ると外へ押し返す (花びらの冠の中へ入らない)
    private static bool _shapeRead;
    internal static float TongueReach { get { ReadShape(); return _tongueReach; } }

    private static void ReadShape()
    {
        if (_shapeRead) return;
        _shapeRead = true;
        var m = ModelBank.Get(1);
        if (m?.Markers == null) { Plugin.Logger.LogWarning("flight monster shape: no markers, using built-in values"); return; }
        bool tip = false;
        float tipY = 0f, tipZ = 0f;
        foreach (var k in m.Markers)
        {
            if (k.Kind == MkTongue)
            {
                float l = MathF.Sqrt(k.Dy * k.Dy + k.Dz * k.Dz);
                if (l < 1e-4f) continue;
                _tongueBaseY = k.Py; _tongueBaseZ = k.Pz; _tongueDirY = k.Dy / l; _tongueDirZ = k.Dz / l;
                if (k.Id > 0) _tongueReach = k.Id;
            }
            else if (k.Kind == MkTongueTip) { tip = true; tipY = k.Py; tipZ = k.Pz; }
            else if (k.Kind == MkBite) { _biteY = k.Py; _biteZ = k.Pz; if (k.Id > 0) _bodyRadius = k.Id; }
        }
        if (tip) _tongueRest = MathF.Max(1f, (tipY - _tongueBaseY) * _tongueDirY + (tipZ - _tongueBaseZ) * _tongueDirZ);
        Plugin.Logger.LogInfo($"flight monster shape: tongue base=({_tongueBaseY:F1},{_tongueBaseZ:F1}) rest={_tongueRest:F1} reach={_tongueReach:F0} bite=({_biteY:F1},{_biteZ:F1}) body={_bodyRadius:F0}");
    }
    private const float RepelSpeed = 90f;

    internal static float Jaw { get; private set; }
    internal static float Tongue { get; private set; }
    internal static double OpenAt { get; private set; } = -1e9; // 口が開いていた最後の時刻 (ホストが噛みつきと口の当たりを確かめる)
    internal static double ShutAt { get; private set; } = -1e9; // 口が閉じていた最後の時刻 (ホストが目の当たりを確かめる)
    internal static byte JawByte => (byte)(Jaw * 255f + 0.5f);
    internal static byte TongueByte => (byte)(Tongue * 255f + 0.5f);

    private static double _tongueAt = -1, _tongueReady, _biteReady, _flinchUntil, _pullUntil;
    private static bool _tongueHit;
    private static float _openT;
    internal static int Bites, Tongues, Grabs; // 確認用: 申告した数・引かれた数

    // 確かめ用 (bridge): 口を開いたままにする / 舌を 1 回出す
    internal static bool ForceHold;
    internal static bool ForceTongue;

    internal static string Stat() =>
        $"jaw={Jaw:0.00} tongue={Tongue:0.00} open={_openT:0.00} bites={Bites} tongues={Tongues} grabs={Grabs} flinch={(_flinchUntil > FlightWire.Mono() ? 1 : 0)} pull={(_pullUntil > FlightWire.Mono() ? 1 : 0)}";

    // 毎フレーム (Arena.Tick のシムの前)。化物なら技を進め、席の船なら舌に引かれる
    internal static void TickLocal(IntPtr world, int local, int model, ref FlightNative.Input input, float dt)
    {
        double now = FlightWire.Mono();
        ReadShape();
        if (model != 1)
        {
            Jaw = Tongue = 0f;
            _tongueAt = -1; _openT = 0f;
            if (now < _pullUntil) Pull(world, local);
            if (Battle.Active) Repel(world, local);
            return;
        }
        // 化物は横転でかわさない (右は口を開くのに使う)
        input.Dodge = 0;
        input.UTurn = 0;
        bool flinched = now < _flinchUntil;
        bool hold = !flinched && now >= _biteReady && (ForceHold || Input.GetMouseButton(1));
        bool tongueKey = ForceTongue || Input.GetKeyDown(KeyCode.F);
        ForceTongue = false;

        if (tongueKey && !flinched && _tongueAt < 0 && now >= _tongueReady)
        {
            _tongueAt = now;
            _tongueHit = false;
            _tongueReady = now + TongueWait;
        }
        float ext = 0f;
        if (_tongueAt >= 0)
        {
            float t = (float)(now - _tongueAt);
            // 出る時は一気に飛び出して先で緩む・戻る時はゆっくり縮み始めて最後に吸い込まれる (筋肉で打ち出して引き戻す舌)
            if (t < TongueOut) { float e = 1f - t / TongueOut; ext = 1f - e * e * e; }
            else if (t < TongueOut + TongueHold) ext = 1f;
            else if (t < TongueOut + TongueHold + TongueBack) { float e = (t - TongueOut - TongueHold) / TongueBack; ext = 1f - e * e; }
            else _tongueAt = -1;
            if (ext > 0f && !_tongueHit && TongueTouches(world, local, ext)) { _tongueHit = true; Tongues++; Battle.SendStrike(0); }
        }
        Tongue = ext;

        if (hold)
        {
            Jaw = Math.Min(1f, Jaw + dt / JawOpenSec);
            _openT += dt;

        }
        else
        {
            if (_openT >= BiteMinOpen && Jaw > 0.5f && !flinched)
            {
                _biteReady = now + BiteWait;
                if (BiteTouches(world, local)) { Bites++; Battle.SendStrike(1); }
            }
            _openT = 0f;
            // 舌を出している間は口を開けたまま
            float floor = ext > 0f ? 0.6f : 0f;
            Jaw = Math.Max(floor, Jaw - dt / JawShutSec);
            if (ext > 0f && Jaw < floor) Jaw = floor;
        }
        if (Jaw >= FlightWire.JawOpenMin) OpenAt = now;
        if (Jaw < FlightWire.JawShutMax) ShutAt = now;
        // 毎フレーム入れ直す (船を出し直すと C++ の側の値が 0 に戻るので、変わった時だけ送ると口が閉じたまま戻らない)
        FlightNative.Aux(world, local, FlightNative.AuxHatch, Jaw);
        FlightNative.Aux(world, local, FlightNative.AuxAimPitch, Tongue);
    }

    // ホストが配った怯み (自分が化物の時だけ届く)
    internal static void Flinch()
    {
        double now = FlightWire.Mono();
        _flinchUntil = now + FlinchSec;
        _openT = 0f;
        if (_tongueAt >= 0) _tongueAt = Math.Min(_tongueAt, now - TongueOut - TongueHold);
    }

    // ホストが配った引き寄せ (自分が席の人の時だけ)
    internal static void Grabbed()
    {
        _pullUntil = FlightWire.Mono() + PullSec;
        Grabs++;
    }

    // 噛まれて弾き飛ばされる時は引き寄せを止める
    internal static void Released() => _pullUntil = 0;

    internal static void Reset()
    {
        Jaw = Tongue = 0f;
        _tongueAt = -1; _openT = 0f; _flinchUntil = _pullUntil = 0;
        _tongueReady = _biteReady = 0;
        OpenAt = ShutAt = -1e9;
        ForceHold = ForceTongue = false;
    }

    // 舌 (付け根 → 先) とスケルドの中心の距離
    private static bool TongueTouches(IntPtr world, int local, float ext)
    {
        if (!SeatPose(out float sx, out float sy, out float sz)) return false;
        float* m = stackalloc float[10];
        FlightNative.Get(world, local, m);
        float len = _tongueRest + ext * _tongueReach;
        Rot(m, 0f, _tongueBaseY, _tongueBaseZ, out float ax, out float ay, out float az);
        Rot(m, 0f, _tongueBaseY + _tongueDirY * len, _tongueBaseZ + _tongueDirZ * len, out float bx, out float by, out float bz);
        ax += m[0]; ay += m[1]; az += m[2];
        bx += m[0]; by += m[1]; bz += m[2];
        float dx = bx - ax, dy = by - ay, dz = bz - az;
        float l2 = dx * dx + dy * dy + dz * dz;
        float u = l2 > 1e-6f ? ((sx - ax) * dx + (sy - ay) * dy + (sz - az) * dz) / l2 : 0f;
        u = u < 0f ? 0f : u > 1f ? 1f : u;
        float cx = ax + dx * u - sx, cy = ay + dy * u - sy, cz = az + dz * u - sz;
        return cx * cx + cy * cy + cz * cz <= SkeldRadius * SkeldRadius;
    }

    private static bool BiteTouches(IntPtr world, int local)
    {
        if (!SeatPose(out float sx, out float sy, out float sz)) return false;
        float* m = stackalloc float[10];
        FlightNative.Get(world, local, m);
        Rot(m, 0f, _biteY, _biteZ, out float bx, out float by, out float bz);
        float dx = m[0] + bx - sx, dy = m[1] + by - sy, dz = m[2] + bz - sz;
        return dx * dx + dy * dy + dz * dz <= BiteReach * BiteReach;
    }

    // 化物の手元から見た席のスケルドの位置
    private static bool SeatPose(out float x, out float y, out float z)
    {
        x = y = z = 0f;
        int slot = Arena.SlotOf(Battle.SeatPid);
        if (slot < 0) return false;
        float* s = stackalloc float[10];
        if (!Arena.SlotState(slot, s)) return false;
        x = s[0]; y = s[1]; z = s[2];
        return true;
    }

    // 席の船を化物の口へ引く (ぶつかった跳ね返りと同じ速さの口へ毎フレーム入れる)
    private static void Pull(IntPtr world, int local)
    {
        // 引かれている間に席を立った船は引かない
        if (!Battle.LocalSeated) { _pullUntil = 0; return; }
        int slot = Arena.SlotOf(Battle.AbyssId);
        float* m = stackalloc float[10];
        if (slot < 0 || !Arena.SlotState(slot, m)) { _pullUntil = 0; return; }
        float* me = stackalloc float[10];
        FlightNative.Get(world, local, me);
        Rot(m, 0f, _biteY, _biteZ, out float bx, out float by, out float bz);
        float dx = m[0] + bx - me[0], dy = m[1] + by - me[1], dz = m[2] + bz - me[2];
        float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (d < PullStop) { _pullUntil = 0; return; }
        float k = PullSpeed / d;
        float* v = stackalloc float[3] { dx * k, dy * k, dz * k };
        FlightNative.Bump(world, local, v);
    }

    // 化物の体に入った席の船を外へ押し返す (前へ飛び続けても抜けないよう、巡航より速く)
    private static void Repel(IntPtr world, int local)
    {
        int slot = Arena.SlotOf(Battle.AbyssId);
        float* m = stackalloc float[10];
        if (slot < 0 || !Arena.SlotState(slot, m)) return;
        float* me = stackalloc float[10];
        FlightNative.Get(world, local, me);
        float dx = me[0] - m[0], dy = me[1] - m[1], dz = me[2] - m[2];
        float d2 = dx * dx + dy * dy + dz * dz;
        if (d2 >= _bodyRadius * _bodyRadius) return;
        float d = MathF.Sqrt(d2);
        if (d < 1e-3f) { dx = 0f; dy = 1f; dz = 0f; d = 1f; }
        float k = RepelSpeed * (1f + (_bodyRadius - d) / _bodyRadius) / d;
        float* v = stackalloc float[3] { dx * k, dy * k, dz * k };
        FlightNative.Bump(world, local, v);
        _pullUntil = 0;
    }

    // 向き s[6..9] (四元数 x, y, z, w) で (vx, vy, vz) を回す
    private static void Rot(float* s, float vx, float vy, float vz, out float x, out float y, out float z)
    {
        float qx = s[6], qy = s[7], qz = s[8], qw = s[9];
        float tx = 2f * (qy * vz - qz * vy), ty = 2f * (qz * vx - qx * vz), tz = 2f * (qx * vy - qy * vx);
        x = vx + qw * tx + (qy * tz - qz * ty);
        y = vy + qw * ty + (qz * tx - qx * tz);
        z = vz + qw * tz + (qx * ty - qy * tx);
    }
}
