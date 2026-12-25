using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 街を掴む: 化物の最終形態の技。照準が指している街を、攻撃のボタンで動かす。
//   短く押す = 狙った街区が突き上がる・押したまま照準を動かす = その帯を引く (離すとそこで止まり、少しして戻る)。
// 動かす前に必ず予告 (白い光) を出し、動かしている間は口が開いたままになる (弱点をさらす)。
// 動きは始まった時刻からの式で決まる (等速で動いて急に止まる)。今は練習戦だけ
internal static class CityGrip
{
    internal static bool Open { get; private set; }           // 最終形態に入っている (切る線が開いている)
    internal static bool Usable => Open && Spar.On && !Spar.Lesson && Arena.MonsterRooted;
    internal static int Casts { get; private set; }           // 技を出した回数 (避ける側が新しい技に気づく印)
    internal static bool Busy => _liftN > 0 || _band != 0;
    // 口が開くのは街を動かしている間だけ (予告から動き終わるまで)。上で止めている間と戻す間は閉じる
    // 帯を引く間は大きく開く (弱点)・突き上げは短い技なので、弱点にならない所まで少しだけ開く
    internal static float JawFloor => _band == 2 || (_band == 3 && FlightWire.Mono() - _moveAt < JawOpenSec) ? 0.75f : _liftMoving || _band == 3 ? 0.4f : 0f;
    internal static float JawOpenSec = 0.5f; // 帯が動き出してから、口が大きく開いている秒 (予告の間は開いている)
    private static double _moveAt;
    private static bool _liftMoving;

    // 突き上げ
    internal static float LiftWarn = 0.9f, LiftHeight = 260f, LiftUp = 240f, LiftHold = 1.6f, LiftDown = 90f, LiftWait = 2.2f;
    // 帯を引く
    internal static float GrabAfter = 0.4f, DragMin = 50f, BandWarn = 0.7f, BandSpeed = 160f, BandHold = 1.2f, BandBack = 110f, BandWait = 2.5f, BandMaxHold = 5f;

    private struct Lift { public int Bx, Bz; public double At; public bool Rose; }
    // 帯の真ん中 (FlightCity.BandOf の逆)
    private static float BandMid(int band, bool x) => band == 0 ? 0f : MathF.Sign(band) * ((x ? 540f : 400f) + (MathF.Abs(band) - 0.5f) * 400f);
    private static readonly Lift[] _lifts = new Lift[3];
    private static int _liftN;
    private static double _liftReady, _bandReady, _pressAt = -1;

    // 帯: 0 = 無し・1 = 掴んだ (向きはまだ)・2 = 予告・3 = 引いている・4 = 止めている・5 = 戻している
    private static int _band, _bandIdx, _grabBx, _grabBz;
    private static bool _bandRow;
    private static float _grabX, _grabZ, _bandTo, _bandNow;
    private static double _bandAt;
    private static bool _prev;

    // 避ける側が読む物: 今いちばん新しい技 (0 = 無し・1 = 突き上げ・2 = 行・3 = 列) と、その升・帯
    internal static int ThreatKind { get; private set; }
    internal static int ThreatBx { get; private set; }
    internal static int ThreatBz { get; private set; }

    internal static void Begin()
    {
        Reset();
        Open = true;
        FlightCity.SeamOpen(1f);
        FlightCity.IdleDrift(true);
        FlightSound.Grip(0, 1f);
        MonsterQuake.Kick(1.2f);
    }

    internal static void Reset()
    {
        bool was = Open || Busy;
        Open = false;
        _liftN = 0; _band = 0; _prev = false; _pressAt = -1; _liftMoving = false;
        _liftReady = _bandReady = 0;
        ThreatKind = 0;
        Casts = 0;
        _bandIdxShown = 0;
        // 溝の光は街が無くても消す (全体に効く値なので、残ると次の街に出る)
        if (was) { FlightCity.SeamOpen(0f); FlightCity.IdleDrift(false); FlightSound.GripSlide(0f); if (FlightCity.Active) FlightCity.SlideReset(); }
    }

    // 照準の色: 掴める升を指していて、待ちが済んでいれば花の色
    internal static bool Ready
    {
        get
        {
            if (!Usable || !Arena.AimGroundOk) return false;
            double now = FlightWire.Mono();
            return now >= _liftReady || (now >= _bandReady && _band == 0);
        }
    }

    // 毎フレーム (化物の人の入力)。down = 攻撃のボタンを押している
    internal static void TickCaster(bool down, float dt)
    {
        double now = FlightWire.Mono();
        bool aim = Arena.AimGroundOk;
        float ax = Arena.AimGroundX, az = Arena.AimGroundZ;
        if (down && !_prev) _pressAt = now;
        // 押し続けた: 照準の下の街を掴む
        if (down && _pressAt >= 0 && _band == 0 && now - _pressAt >= GrabAfter && now >= _bandReady && aim)
        {
            _grabX = ax; _grabZ = az;
            _grabBx = FlightCity.BandOf(ax, true); _grabBz = FlightCity.BandOf(az, false);
            if (_grabBx != 0 || _grabBz != 0) { _band = 1; _bandAt = now; }
        }
        if (_band == 1)
        {
            // 照準を動かした向きで、行 (x へ動く) か列 (z へ動く) かが決まる。真ん中の行と列は動かない
            float dx = aim ? ax - _grabX : 0f, dz = aim ? az - _grabZ : 0f;
            if (down && (MathF.Abs(dx) > DragMin || MathF.Abs(dz) > DragMin))
            {
                bool row = MathF.Abs(dx) >= MathF.Abs(dz);
                if (row && _grabBz == 0) row = false;
                else if (!row && _grabBx == 0) row = true;
                _bandRow = row;
                _bandIdx = row ? _grabBz : _grabBx;
                _band = 2; _bandAt = now; _bandNow = 0f; _bandTo = 0f;
                Cast(row ? 2 : 3, _grabBx, _grabBz);
            }
            else if (!down)
            {
                // 動かさずに離した: 突き上げと同じ
                _band = 0;
                TryLift(now, _grabBx, _grabBz);
            }
        }
        if (_band == 2 || _band == 3)
        {
            // 押している間は照準に付いてくる。離すか、長く持ちすぎたらそこで止める
            bool held = down && now - _pressAt < BandMaxHold;
            if (held && aim) _bandTo = Math.Clamp(_bandRow ? ax - _grabX : az - _grabZ, -FlightCity.MaxSlide, FlightCity.MaxSlide);
            if (_band == 2 && now - _bandAt >= BandWarn) { _band = 3; _moveAt = now; }
            if (_band == 3)
            {
                float d = _bandTo - _bandNow, step = BandSpeed * dt;
                _bandNow = MathF.Abs(d) <= step ? _bandTo : _bandNow + MathF.Sign(d) * step;
                if (!held && _bandNow == _bandTo)
                {
                    _band = 4; _bandAt = now;
                    MonsterQuake.Kick(0.8f); // 急に止まる
                    FlightSound.Grip(3, 1f);
                }
            }
        }
        else if (_band == 4)
        {
            if (now - _bandAt >= BandHold) { _band = 5; _bandReady = now + BandWait; }
        }
        else if (_band == 5)
        {
            float step = BandBack * dt;
            _bandNow = MathF.Abs(_bandNow) <= step ? 0f : _bandNow - MathF.Sign(_bandNow) * step;
            if (_bandNow == 0f) { _band = 0; if (ThreatKind >= 2) ThreatKind = 0; FlightSound.Grip(3, 0.5f); }
        }
        // 帯が動いている間の擦れ (引いている間は大きく・戻る間は小さく)。予告が始まった時に 1 回鳴らす
        if (_band == 2 && !_bandWarned) FlightSound.Grip(1, 1f);
        _bandWarned = _band == 2;
        FlightSound.GripSlide(_band == 3 && _bandNow != _bandTo ? 1f : _band == 5 ? 0.55f : 0f);
        if (_band >= 2)
        {
            FlightCity.SlideSet(_bandRow, _bandIdx, _bandNow);
            // 予告は動き出す前に満ち、戻る間は消えていく
            float warn = _band == 2 ? (float)Math.Min(1.0, (now - _bandAt) / BandWarn) : _band == 5 ? MathF.Min(1f, MathF.Abs(_bandNow) / 200f) : 1f;
            FlightCity.SlideWarn(_bandRow, _bandIdx, warn);
        }
        else if (_band == 0 && _bandIdxShown != 0)
        {
            FlightCity.SlideSet(_bandRowShown, _bandIdxShown, 0f);
            FlightCity.SlideWarn(_bandRowShown, _bandIdxShown, 0f);
        }
        _bandIdxShown = _band >= 2 ? _bandIdx : 0; _bandRowShown = _bandRow;

        // 短く押して離した: 突き上げ
        if (!down && _prev && _pressAt >= 0 && now - _pressAt < GrabAfter && aim)
            TryLift(now, FlightCity.BandOf(ax, true), FlightCity.BandOf(az, false));
        if (!down) _pressAt = -1;
        _prev = down;
        TickLifts(now);
    }
    private static int _bandIdxShown;
    private static bool _bandRowShown, _bandWarned;

    private static void Cast(int kind, int bx, int bz)
    {
        Casts++;
        ThreatKind = kind; ThreatBx = bx; ThreatBz = bz;
    }

    private static bool TryLift(double now, int bx, int bz)
    {
        if (now < _liftReady || _liftN >= _lifts.Length) return false;
        // 上下するのは真ん中に近い升だけ: 外を指していたら、その向きの一番外の升
        bx = Math.Clamp(bx, -FlightCity.LiftR, FlightCity.LiftR); bz = Math.Clamp(bz, -FlightCity.LiftR, FlightCity.LiftR);
        if (bx == 0 && bz == 0) return false;
        for (int i = 0; i < _liftN; i++) if (_lifts[i].Bx == bx && _lifts[i].Bz == bz) return false;
        _lifts[_liftN++] = new Lift { Bx = bx, Bz = bz, At = now };
        _liftReady = now + LiftWait;
        FlightSound.Grip(1, 0.8f, BandMid(bx, true), FlightCity.Ground, BandMid(bz, false));
        Cast(1, bx, bz);
        return true;
    }

    // 突き上げの高さ (始まってからの秒の式): 予告 → 上がる → 止まる → ゆっくり戻る
    internal static float LiftAt(float t, out float warn)
    {
        float up = LiftHeight / LiftUp, t1 = LiftWarn, t2 = t1 + up, t3 = t2 + LiftHold, t4 = t3 + LiftHeight / LiftDown;
        warn = t < t1 ? t / t1 : t < t3 ? 1f : t < t4 ? 1f - (t - t3) / (t4 - t3) : 0f;
        if (t < t1) return 0f;
        if (t < t2) return (t - t1) * LiftUp;
        if (t < t3) return LiftHeight;
        if (t < t4) return LiftHeight - (t - t3) * LiftDown;
        return -1f;
    }

    private static void TickLifts(double now)
    {
        _liftMoving = false;
        for (int i = 0; i < _liftN; i++)
        {
            float t = (float)(now - _lifts[i].At);
            float h = LiftAt(t, out float warn);
            if (t < LiftWarn + LiftHeight / LiftUp) _liftMoving = true;
            bool done = h < 0f;
            // 上がり始めと、上で止まった瞬間に揺れる
            float up = LiftHeight / LiftUp;
            if (!done && t >= LiftWarn && !_lifts[i].Rose) { _lifts[i].Rose = true; FlightSound.Grip(2, 1f, BandMid(_lifts[i].Bx, true), FlightCity.Ground, BandMid(_lifts[i].Bz, false)); }
            if (!done && t >= LiftWarn + up && t - LiftWarn - up < 0.05f) MonsterQuake.Kick(0.6f);
            FlightCity.LiftSet(_lifts[i].Bx, _lifts[i].Bz, done ? 0f : h, done ? 0f : warn);
            if (done)
            {
                if (ThreatKind == 1 && ThreatBx == _lifts[i].Bx && ThreatBz == _lifts[i].Bz) ThreatKind = 0;
                _lifts[i] = _lifts[--_liftN];
                i--;
            }
        }
    }

    // 自動の化物: 船の少し先の街区を突き上げるか、その帯を船の進む向きと交わる向きへ引く
    internal static bool AutoCast(float x, float z, float vx, float vz, bool band, float amount)
    {
        if (!Usable) return false;
        double now = FlightWire.Mono();
        int bx = FlightCity.BandOf(x, true), bz = FlightCity.BandOf(z, false);
        if (band && _band == 0 && now >= _bandReady)
        {
            bool row = MathF.Abs(vz) >= MathF.Abs(vx);
            if (row && bz == 0) row = false;
            else if (!row && bx == 0) row = true;
            int idx = row ? bz : bx;
            if (idx != 0) return Debug(row ? "row" : "col", idx, 0, amount) == null;
        }
        return TryLift(now, bx, bz);
    }

    // 確かめ用: 照準を使わずに出す
    internal static string Debug(string op, int a, int b, float amount)
    {
        if (!Usable) return "not usable (spar final)";
        double now = FlightWire.Mono();
        // here <0 突き上げ | 1 行 | 2 列> [量]: 今の照準の下の街で出す
        if (op == "here")
        {
            if (!Arena.AimGroundOk) return "aim is off the ground";
            int hx = FlightCity.BandOf(Arena.AimGroundX, true), hz = FlightCity.BandOf(Arena.AimGroundZ, false);
            if (a == 0) { op = "lift"; a = hx; b = hz; }
            else { op = a == 1 ? "row" : "col"; a = a == 1 ? hz : hx; }
        }
        if (op == "lift") { _liftReady = 0; return TryLift(now, a, b) ? null : "refused"; }
        if (op == "row" || op == "col")
        {
            if (_band != 0 || a == 0) return "refused";
            _bandRow = op == "row"; _bandIdx = a; _band = 2; _bandAt = now; _bandNow = 0f;
            _bandTo = Math.Clamp(amount, -FlightCity.MaxSlide, FlightCity.MaxSlide);
            _pressAt = -1;
            Cast(_bandRow ? 2 : 3, _bandRow ? 0 : a, _bandRow ? a : 0);
            return null;
        }
        return "lift <bx> <bz> | row <z の帯> <量> | col <x の帯> <量>";
    }

    internal static string Stat() => $"grip[open={(Open ? 1 : 0)} casts={Casts} lifts={_liftN} band={_band}:{(_bandRow ? "row" : "col")}{_bandIdx} now={_bandNow:0} to={_bandTo:0} aim={(Arena.AimGroundOk ? $"{Arena.AimGroundX:0},{Arena.AimGroundZ:0}" : "-")} threat={ThreatKind}:{ThreatBx},{ThreatBz}]";
}
