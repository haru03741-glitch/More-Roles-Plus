using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 宇宙の化物 (形 1) の技。化物の人の手元で決め、当たった時だけホストへ申告する (Battle の Strike)。
//   攻撃のボタン (左) 1 つで出し分ける: 短く押す = 噛みつき・押し続ける = 光の柱・柱が出切るまで押したまま = 薙ぎ払い。大技は右 (Rites)。
//   光の柱: 柱頭の裂片が反り返って目に光が溜まり、目から光の柱が街の端まで伸び、保った後は縮まずに細く薄れて消える。
//   柱が席のスケルドに触れると傷 + 口へ引き寄せる (席の人の手元で船を引く)。柱の見た目は状態で届く技の値から C++ が全員の画面に出す。
//   噛みつき (押している間に口が開き、離すと閉じる): 十分に開いてから閉じた時、口の前にスケルドがいれば大きな傷。
//   怯み: 目に当たるとホストが配る。口が閉じ、少しの間は技が出ない。
// 顎の開きと光の柱の値 (Tongue: 0..0.3 = 溜め・0.3..1 = 柱の伸び。伸び切った後に下がる分は柱の薄れ) は状態の電文に載り、受け手は部品を動かし、ホストは弱点の倍率に使う。
// 光の柱の付け根・噛む点は化物の形 (monster.mrpm) の印から読む (無ければ下の値)
internal static unsafe class Monster
{
    // 値 (確かめ用に flight battle set で替える)
    internal static float TongueWait = 6f, TongueDmg = 22f, PullSec = 1.2f, PullSpeed = 70f;
    internal static float BiteReach = 70f, BiteWait = 4f, BiteDmg = 45f, BiteMinOpen = 0.35f;
    internal static float FlinchSec = 0.7f;
    // 段 (Battle.MonsterStage: 0 蕾・1 開花・2 裏返り) ごとの倍率。傷むほど柱は長く遠く・待ちは短く・一撃は重くなる。
    // 柱の届く距離の倍率は C++ の AbyssReach と同じ値
    private static readonly float[] ReachK = { 1f, 1.35f, 1.7f };
    private static readonly float[] HoldSec = { 1.1f, 1.5f, 2.0f };
    private static readonly float[] WaitK = { 1f, 0.75f, 0.55f };
    private static readonly float[] BeamWaitK = { 1f, 0.85f, 0.8f }; // 柱の待ち (段が上がると柱が長く出るので、待ちは噛みつきほど縮めない = 出しっぱなしにならない)
    private static readonly float[] DmgK = { 1f, 1.4f, 1.8f };
    internal static float ChargeLock = 0.45f, ChargeTurnK = 1f; // 溜めの終わりの何秒から狙いが重くなるか・その間の回る速さの倍率 (1 = 重くしない)
    internal static float BeamTurnK = 0.55f; // 柱を吐いている間は向きを変える速さを落とす (大きな柱を薙ぐ重さ・受ける側の画面の遅れと当たりのずれを柱の太さに収める)
    // 与した人の数だけ待ちが縮む (BattlePledge.WaitMul・ホストと化物の本人だけが 1 以外を持つ)
    internal static float TongueWaitAt(int st) => TongueWait * BeamWaitK[Math.Clamp(st, 0, 2)] * BattlePledge.WaitMul;
    // 柱を押してから当たりうる時間の幅 (溜めの終わり〜保ちの終わり)。待ちは押した時から数えるので、続けて当てた 2 本の当たりの申告の間隔は
    // 待ちよりこの幅だけ短くなりうる (ホストはこの分を引いて確かめる)
    internal static float BeamHitSpanAt(int st) => TongueOut + MathF.Max(SweepHold, Arena.MonsterRooted ? HoldSec[Math.Clamp(st, 0, 2)] : HoldSec[0]); // 薙ぎ払いは保つ秒を延ばす
    internal static float BiteWaitAt(int st) => BiteWait * WaitK[Math.Clamp(st, 0, 2)] * BattlePledge.WaitMul;
    internal static float TongueDmgAt(int st) => TongueDmg * DmgK[Math.Clamp(st, 0, 2)];
    internal static float BiteDmgAt(int st) => BiteDmg * DmgK[Math.Clamp(st, 0, 2)];
    // 照準を置く距離 = 今の段の柱の届く所 (体の中心から)
    internal static float AimRange => MathF.Sqrt(_tongueBaseY * _tongueBaseY + _tongueBaseZ * _tongueBaseZ) + _tongueRest + ReachAt(Battle.MonsterStage);
    private static float ReachAt(int st) => _tongueReach * (Arena.MonsterRooted ? ReachK[Math.Clamp(st, 0, 2)] : 1f);
    // 光の柱の時間割: 溜め (身を引いて反り、目の光が途切れながら強まる = 予告) → 街の端まで伸びる → 保つ → 細く薄れて消える → 裂片が閉じる。
    // 溜めと保ちを長く取る: 大きな物が力を溜めて吐き続ける重さと、席の船が棟の陰へ逃げ込む間
    internal const float ChargeSec = 0.9f;
    private const float TongueCharge = ChargeSec, TongueOut = 0.35f, TongueBack = 0.6f, TongueClose = 0.45f;
    private static float TongueHold = 1.1f; // 柱を保つ秒 (撃つたびに段から決める)
    private const float ChargeTop = 0.3f; // 技の値のうち溜めの分 (これより上が柱の伸び)
    private const float JawOpenSec = 0.5f, JawShutSec = 0.12f;
    private const float SkeldRadius = 22f;     // 光の柱が触れたとみなすスケルドの中心からの距離
    private const float PullStop = 45f;        // 口のここまで寄ったら引くのをやめる
    // 形の印から読む寸法 (印の種類は tools/make-flight-models.py の MK_TONGUE / MK_TONGUE_TIP / MK_BITE と同じ)
    private const int MkTongue = 7, MkTongueTip = 8, MkBite = 9;
    // 下の値は今の形 (星を喰う花) と同じ。印が読めなかった時だけ使う
    private static float _tongueReach = 160f;  // 光の柱の伸び
    private static float _tongueBaseY = 0f, _tongueBaseZ = -6f, _tongueDirY = 0f, _tongueDirZ = 1f, _tongueRest = 63.8f;
    private static float _biteY = 0f, _biteZ = 124f;
    private static float _shapeK = -1f; // 読んだ時の大きさの倍率 (街の戦いでは化物を大きく描く)
    internal static float TongueReach { get { ReadShape(); return _tongueReach; } }
    // 化物の中心から技が届く一番遠い所 (ホストが申告を確かめる・形の倍率込み)
    internal static float StrikeRange(int kind)
    {
        ReadShape();
        return kind == 0
            ? MathF.Sqrt(_tongueBaseY * _tongueBaseY + _tongueBaseZ * _tongueBaseZ) + _tongueRest + ReachAt(2) + SkeldRadius * _shapeK
            : MathF.Sqrt(_biteY * _biteY + _biteZ * _biteZ) + BiteRadius;
    }

    // 噛む点から船の中心までの、噛める距離 (顎の届く所 + 船の幅の半分)
    private static float BiteRadius => BiteReach * _shapeK + SkeldRadius;

    internal static void ReadShape()
    {
        float K = Arena.DrawScale(1);
        if (_shapeK == K) return;
        _shapeK = K;
        _tongueReach = 160f * K; _tongueBaseY = 0f; _tongueBaseZ = -6f * K; _tongueDirY = 0f; _tongueDirZ = 1f; _tongueRest = 63.8f * K;
        _biteY = 0f; _biteZ = 124f * K;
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
                _tongueBaseY = k.Py * K; _tongueBaseZ = k.Pz * K; _tongueDirY = k.Dy / l; _tongueDirZ = k.Dz / l;
                if (k.Id > 0) _tongueReach = k.Id * K;
            }
            else if (k.Kind == MkTongueTip) { tip = true; tipY = k.Py * K; tipZ = k.Pz * K; }
            else if (k.Kind == MkBite) { _biteY = k.Py * K; _biteZ = k.Pz * K; }
        }
        if (tip) _tongueRest = MathF.Max(1f, (tipY - _tongueBaseY) * _tongueDirY + (tipZ - _tongueBaseZ) * _tongueDirZ);
        Plugin.Logger.LogInfo($"flight monster shape (x{K:0.##}): tongue base=({_tongueBaseY:F1},{_tongueBaseZ:F1}) rest={_tongueRest:F1} reach={_tongueReach:F0} bite=({_biteY:F1},{_biteZ:F1})");
    }

    internal static float Jaw { get; private set; }
    internal static float Tongue { get; private set; }
    internal static double OpenAt { get; private set; } = -1e9; // 口が開いていた最後の時刻 (ホストが噛みつきと口の当たりを確かめる)
    internal static double ShutAt { get; private set; } = -1e9; // 口が閉じていた最後の時刻 (ホストが目の当たりを確かめる)
    internal static byte JawByte => (byte)(Jaw * 255f + 0.5f);
    internal static byte TongueByte => (byte)(Tongue * 255f + 0.5f);

    private static double _tongueAt = -1, _tongueReady, _biteReady, _flinchUntil, _pullUntil;
    private static bool _tongueHit;
    private static int _beamStage;
    private static float _openT;
    // 攻撃のボタン: 押した時刻・0 なし / 1 押している (口が開く) / 2 柱へ移った・短く離した噛みつきの待ち・薙ぐ向き
    private static double _atkAt, _forceAtkUntil;
    private static int _atkMode, _sweep;
    private static bool _atkPrev, _tapBite;
    private const float TapMax = 0.4f;   // これより長く押すと柱 (短ければ噛みつき)
    private const float SweepHold = 1.4f; // 薙ぎ払いで柱を保つ秒の下限
    private const float SweepTurnK = 0.8f; // 薙ぐ回りの速さ (柱を吐く間の重さ 0.55 より速く・受ける側の画面の遅れを柱の太さの近くに収める)
    private const float FeedSec = 1.5f;  // 当てると大技のゲージが早まる秒
    // 確かめ用 (bridge): 攻撃のボタンを sec 秒押す
    internal static void PressAttack(float sec) => _forceAtkUntil = FlightWire.Mono() + sec;
    // 攻撃のボタンを押している長さを 3 段の目盛りで (画面の棒): 負 = 押していない・0〜1/3 = 離せば噛む・1/3〜2/3 = 柱を溜めて吐く・1 = 薙ぎ払い
    internal static float PressMeter
    {
        get
        {
            double now = FlightWire.Mono();
            if (Lunge.Meter >= 0f) return Lunge.Meter;
            if (_sweep != 0 && _tongueAt >= 0) return 1f;
            if (_atkMode == 1 && _atkPrev) return (float)Math.Clamp((now - _atkAt) / TapMax, 0.0, 1.0) / 3f;
            if (_atkMode == 2 && _atkPrev && _tongueAt >= 0) return 1f / 3f + (float)Math.Clamp((now - _tongueAt) / (TongueCharge + TongueOut), 0.0, 1.0) / 3f;
            return -1f;
        }
    }
    internal static int Bites, Tongues, Grabs; // 確認用: 申告した数・引かれた数
    // 化物の人の照準の色 (0 普段・1 今押せば噛める・2 今の向きの柱の線上に船がいる・3 技が当たった・5 今短く押せば花の弾幕) と、柱をまた出せるまでの割合 (0..1)
    internal static int AimTint { get; private set; }
    internal static float BeamCool { get; private set; } = 1f;
    private static double _hitFlashUntil;
    // 自分の技が当たった (ホストが配った当たり・練習戦): 照準が白く弾け、カメラが突き上がる
    internal static void HitConfirm(float power)
    {
        if (Spar.Pilot) return; // 自分が船の練習戦: 当てた側の手応えは出さない (受けた側の揺れは船の当たりが出す)
        _hitFlashUntil = FlightWire.Mono() + 0.3;
        MonsterQuake.Kick(0.9f * power);
    }

    internal static float BeamErrMax; // 確認用: 最後の柱の、向きの値の線と描いている柱の向きの差の最大 (度)

    // 確かめ用 (bridge): 口を開いたままにする / 光の柱を 1 回出す
    internal static bool ForceHold;
    internal static bool ForceTongue;

    internal static string Stat() =>
        $"jaw={Jaw:0.00} tongue={Tongue:0.00} atk={_atkMode} sweep={_sweep} open={_openT:0.00} bites={Bites} tongues={Tongues} grabs={Grabs} flinch={(_flinchUntil > FlightWire.Mono() ? 1 : 0)} pull={(_pullUntil > FlightWire.Mono() ? 1 : 0)} beamErr={BeamErrMax:0.0}";

    // 毎フレーム (Arena.Tick のシムの前)。化物なら技を進め、席の船なら光の柱に引かれる
    internal static void TickLocal(IntPtr world, int local, int model, ref FlightNative.Input input, float dt)
    {
        double now = FlightWire.Mono();
        ReadShape();
        if (model != 1)
        {
            // 船側の練習戦では、相手の化物の技を同じ手元で進めている (Spar が番号を変えて呼ぶ) ので値を消さない
            if (!Spar.Pilot) { Jaw = Tongue = 0f; _tongueAt = -1; _openT = 0f; }
            if (now < _pullUntil) Pull(world, local);
            if (Battle.Active) Lunge.TickForeign(world);
            Collide(world, local, (Battle.Active || Spar.Pilot) && !FilmKit.HoldsArena);
            return;
        }
        // 戦いの始まり: 船を探している間は技を出さない (口の開き = 目の見開き)
        Hide.BotInput(ref input);
        if (Hide.Hidden && Battle.LocalIsAbyss)
        {
            Jaw = Hide.FlowerTick(world, local, ref input, dt);
            Tongue = 0f; _tongueAt = -1; _atkMode = 0; _atkPrev = true; _openT = 0f; AimTint = Hide.OnTower ? 1 : 0;
            FlightNative.Aux(world, local, FlightNative.AuxHatch, Jaw);
            FlightNative.Aux(world, local, FlightNative.AuxAimPitch, 0f);
            return;
        }
        // 化物は横転でかわさない (右は大技に使う)
        input.Dodge = 0;
        input.UTurn = 0;
        bool flinched = now < _flinchUntil;
        bool chase = Hide.Chasing; // 自動操縦の船には、光の柱と噛みつきだけを使う
        Rites.TickCaster(world, local, ref input, flinched || chase);
        Bloom.TickCaster(world, local);
        // 突進 (加速のボタン): 溜めから根を張り直すまで、ほかの技は出ない
        Lunge.Tick(world, local, input.Boost != 0, flinched || chase || Rites.Casting || _tongueAt >= 0 || _atkMode != 0 || CityGrip.Busy, ref input, dt);
        input.Boost = 0;
        bool busy = Rites.Casting || Lunge.Busy;
        // 最終形態: 攻撃のボタンは街を掴む (噛みつき・柱・花の弾幕の代わり)
        bool grip = CityGrip.Usable;
        if (grip)
        {
            CityGrip.TickCaster(!flinched && !busy && (now < _forceAtkUntil || input.Fire != 0), dt);
            input.Fire = 0;
        }
        // 攻撃のボタン (左): 短く押すと噛みつき・押し続けると光の柱・柱が出切るまで押したままなら薙ぎ払い。
        // 化物は主砲を持たないので、撃つ入力は C++ へ渡さない
        bool atk = !grip && !flinched && !busy && (now < _forceAtkUntil || input.Fire != 0); // 撃つ入力 = 左クリック / Space (FlightInput が読んだ物)
        input.Fire = 0;
        if (atk && !_atkPrev) { _atkAt = now; _atkMode = 1; }
        bool tongueKey = !busy && (ForceTongue || (!Spar.Pilot && !FlightGear.MenuOpen && Input.GetKeyDown(KeyCode.F)));
        ForceTongue = false;
        if (_atkMode == 1 && atk && now - _atkAt >= TapMax && _tongueAt < 0 && now >= _tongueReady)
        {
            // 押し続けた: 開きかけた口は噛まずに柱の溜めへ移る
            tongueKey = true;
            _atkMode = 2;
            _openT = 0f;
        }
        if (!atk && _atkPrev)
        {
            // 短く離した: 口が噛める所まで開くのを待ってから閉じる
            // 船が噛める所 (寄って来る分の余裕込み) にいなければ、短押しは花の弾幕になる。
            // 長く押して離した時と、怯みや大技で押しが切れた時は出さない
            if (_atkMode == 1 && _openT < BiteMinOpen)
            {
                if (!flinched && !busy && now - _atkAt < TapMax && Bloom.Usable && !BiteTouches(world, local, BloomBiteK) && Bloom.TapCast(world, local)) _openT = 0f;
                else if (now >= _biteReady) _tapBite = true;
            }
            _atkMode = 0;
        }
        _atkPrev = atk;
        if (_tapBite && (flinched || busy || _openT >= BiteMinOpen)) _tapBite = false;
        bool hold = !flinched && !busy && now >= _biteReady && (ForceHold || (_atkMode == 1 && atk) || _tapBite);

        if (tongueKey && !flinched && _tongueAt < 0 && now >= _tongueReady)
        {
            _tongueAt = now;
            _tongueHit = false;
            BeamErrMax = 0f;
            int st = Battle.MonsterStage;
            _tongueReady = now + TongueWaitAt(st);
            TongueHold = Arena.MonsterRooted ? HoldSec[st] : HoldSec[0];
            _beamStage = st;
            _sweep = 0;
        }
        float val = 0f, ext = 0f;
        if (_tongueAt >= 0)
        {
            float t = (float)(now - _tongueAt);
            // 溜めはだんだん速く開く・柱は先頭が街を渡って伸びて先で緩む・保った後は値が下がり、柱は長さを保ったまま細く薄れる
            float t1 = TongueCharge, t2 = t1 + TongueOut, t3 = t2 + TongueHold, t4 = t3 + TongueBack, t5 = t4 + TongueClose;
            if (t < t1) { float e = t / t1; ext = 0f; val = ChargeTop * e * e; }
            else if (t < t2) { float e = 1f - (t - t1) / TongueOut; ext = 1f - e * e; }
            else if (t < t3) ext = 1f;
            else if (t < t4) { float e = (t - t3) / TongueBack; ext = 1f - e * e; }
            else if (t < t5) { float e = 1f - (t - t4) / TongueClose; val = ChargeTop * e; }
            else _tongueAt = -1;
            if (ext > 0f) val = ChargeTop + (1f - ChargeTop) * ext;
            // 当たるのは伸びている間と保っている間だけ (薄れていく柱は当たらない)
            if (ext > 0f && t < t3 && !_tongueHit && TongueTouches(world, local, ext)) { _tongueHit = true; Tongues++; Battle.SendStrike(0); Rites.Feed(FeedSec); }
        }
        Tongue = val;
        // 柱を吐いている間は重く回る
        if (ext > 0f) { input.Pitch *= BeamTurnK; input.Yaw *= BeamTurnK; }
        // 溜めの終わりの ChargeLock 秒は狙いが重くなる (撃つ向きがここでほぼ決まる)。溜めの間じゅう自由に狙い直せると、
        // 溜めの光は「いつ来るか」しか教えず、狙われた船は見てからでは線の外へ出られない
        else if (_tongueAt >= 0 && ChargeTurnK < 1f)
        {
            float tc = (float)(now - _tongueAt);
            if (tc < TongueCharge && tc >= TongueCharge - ChargeLock) { input.Pitch *= ChargeTurnK; input.Yaw *= ChargeTurnK; }
        }
        // 溜め切り = 柱が出切った時にまだ押していれば薙ぎ払い: 保つ間を延ばし、回していた向き (無ければ右) へ一気に薙ぐ。
        // 向きは状態で全員に届くので、薙ぐ柱も全員の画面で同じに出る
        if (_tongueAt >= 0 && _sweep == 0 && _atkMode == 2 && atk && now - _tongueAt >= TongueCharge + TongueOut)
        {
            _sweep = input.Yaw < -0.05f ? -1 : 1;
            TongueHold = MathF.Max(TongueHold, SweepHold);
        }
        if (_sweep != 0 && ext > 0f) { input.Yaw = _sweep * SweepTurnK; input.Pitch = 0f; }

        if (hold)
        {
            Jaw = Math.Min(1f, Jaw + dt / JawOpenSec);
            _openT += dt;

        }
        else
        {
            if (_openT >= BiteMinOpen && Jaw > 0.5f && !flinched)
            {
                _biteReady = now + BiteWaitAt(Battle.MonsterStage);
                if (BiteTouches(world, local)) { Bites++; Battle.SendStrike(1); Rites.Feed(FeedSec); }
            }
            _openT = 0f;
            // 光の柱の技の間は口を開けたまま
            float floor = val > 0f ? 0.6f : 0f;
            Jaw = Math.Max(floor, Jaw - dt / JawShutSec);
            if (val > 0f && Jaw < floor) Jaw = floor;
        }
        // 大技の構えから隙の終わりまで口を開けたまま
        float rj = MathF.Max(MathF.Max(Rites.JawFloor, Bloom.JawFloor), CityGrip.JawFloor);
        if (Jaw < rj) Jaw = rj;
        if (Jaw >= FlightWire.JawOpenMin) OpenAt = now;
        if (Jaw < FlightWire.JawShutMax) ShutAt = now;
        // 照準の色と柱の待ち (化物の人の画面だけ)
        {
            float wait = TongueWaitAt(Battle.MonsterStage);
            BeamCool = wait > 1e-3f ? (float)Math.Clamp(1.0 - (_tongueReady - now) / wait, 0.0, 1.0) : 1f;
            int tint = 0;
            if (now < _hitFlashUntil) tint = 3;
            else if (!flinched && !busy && SeatPose(out float sx, out float sy, out float sz))
            {
                float* m = stackalloc float[10];
                FlightNative.Get(world, local, m);
                BitePoint(world, local, m, out float bx, out float by, out float bz);
                float ex = bx - sx, ey = by - sy, ez = bz - sz, br = BiteRadius;
                if (now >= _biteReady && ex * ex + ey * ey + ez * ez <= br * br) tint = 1;
                else if (now >= _tongueReady && _tongueAt < 0)
                {
                    float len = _tongueRest + ReachAt(Battle.MonsterStage);
                    Rot(m, 0f, _tongueBaseY, _tongueBaseZ, out float ax, out float ay, out float az);
                    Rot(m, 0f, _tongueBaseY + _tongueDirY * len, _tongueBaseZ + _tongueDirZ * len, out float tx, out float ty, out float tz);
                    float dx = tx - ax, dy = ty - ay, dz = tz - az;
                    ax += m[0]; ay += m[1]; az += m[2];
                    float l2 = dx * dx + dy * dy + dz * dz;
                    float u = l2 > 1e-6f ? Math.Clamp(((sx - ax) * dx + (sy - ay) * dy + (sz - az) * dz) / l2, 0f, 1f) : 0f;
                    float cx = ax + dx * u - sx, cy = ay + dy * u - sy, cz = az + dz * u - sz, r = SkeldRadius * _shapeK;
                    if (cx * cx + cy * cy + cz * cz <= r * r) tint = 2;
                }
                // 噛めも柱の線上でもない時、短押しで花の弾幕が出るなら花の色
                if (tint == 0 && Bloom.Usable && Bloom.Cool >= 1f && ex * ex + ey * ey + ez * ez > br * br * BloomBiteK * BloomBiteK) tint = 5;
            }
            if (CityGrip.Usable && tint != 3) tint = CityGrip.Ready ? 5 : 0;
            AimTint = tint;
        }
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
        Lunge.Flinch();
        FlightSound.Flinch();
        if (_tongueAt >= 0)
        {
            // 溜めの途中なら柱を出さずに裂片を閉じる (戻しの先頭へ送ると柱が一瞬最大まで伸びて当たる)。出ている柱は引き戻す
            if (now - _tongueAt < TongueCharge) { _tongueAt = now - (TongueCharge + TongueOut + TongueHold + TongueBack); _tongueHit = true; }
            else _tongueAt = Math.Min(_tongueAt, now - TongueCharge - TongueOut - TongueHold);
        }
    }

    // 不意打ちで長く怯む
    internal static void Stun(float sec)
    {
        Flinch();
        _flinchUntil = Math.Max(_flinchUntil, FlightWire.Mono() + sec);
    }

    // ホストが配った引き寄せ (自分が席の人の時だけ)
    internal static void Grabbed()
    {
        _pullUntil = FlightWire.Mono() + PullSec;
        Grabs++;
    }

    // 噛まれて弾き飛ばされる時は引き寄せを止める
    internal static void Released() => _pullUntil = 0;

    // 時戻し: 柱と噛みつきを次に出せるまでの残り秒
    internal static void SaveWaits(double now, out float tongue, out float bite)
    {
        tongue = (float)Math.Max(0.0, _tongueReady - now);
        bite = (float)Math.Max(0.0, _biteReady - now);
    }

    internal static void LoadWaits(double now, float tongue, float bite)
    {
        Reset();
        _tongueReady = now + tongue;
        _biteReady = now + bite;
    }

    internal static void Reset()
    {
        Jaw = Tongue = 0f;
        _tongueAt = -1; _openT = 0f; _flinchUntil = _pullUntil = 0;
        _tongueReady = _biteReady = 0;
        OpenAt = ShutAt = -1e9;
        ForceHold = ForceTongue = false;
        _atkMode = _sweep = 0; _atkPrev = _tapBite = false; _forceAtkUntil = 0;
        BeamErrMax = 0f;
        AimTint = 0; BeamCool = 1f; _hitFlashUntil = 0;
    }

    // 光の柱 (付け根 → 先) とスケルドの中心の距離
    private static bool TongueTouches(IntPtr world, int local, float ext)
    {
        float* m = stackalloc float[10];
        FlightNative.Get(world, local, m);
        float len = _tongueRest + ext * ReachAt(_beamStage);
        Rot(m, 0f, _tongueBaseY, _tongueBaseZ, out float ax, out float ay, out float az);
        Rot(m, 0f, _tongueBaseY + _tongueDirY * len, _tongueBaseZ + _tongueDirZ * len, out float bx, out float by, out float bz);
        ax += m[0]; ay += m[1]; az += m[2];
        bx += m[0]; by += m[1]; bz += m[2];
        float dx = bx - ax, dy = by - ay, dz = bz - az;
        float* g = stackalloc float[7];
        if (FlightNative.AbyssSeg(world, local, g) != 0)
        {
            // 描いている柱の線で当てる (のけぞり・震え・体の遅れで、向きの値の線と見えている柱がずれる)。長さはビルや地面で止まった所まで
            float sl = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (sl > 1e-4f)
            {
                float c = (dx * g[3] + dy * g[4] + dz * g[5]) / sl;
                float err = MathF.Acos(Math.Clamp(c, -1f, 1f)) * (180f / MathF.PI);
                if (err > BeamErrMax) BeamErrMax = err;
            }
            ax = g[0]; ay = g[1]; az = g[2];
            dx = g[3] * g[6]; dy = g[4] * g[6]; dz = g[5] * g[6];
        }
        else
        {
            // 柱はビルで止まる (C++ の柱の見た目と同じ線・太さ)。間に棟があれば、その手前までしか届かない
            float hitT = CityHit(world, ax, ay, az, bx, by, bz, 6f * _shapeK);
            if (hitT >= 0f) { dx *= hitT; dy *= hitT; dz *= hitT; }
        }
        if (!SeatPose(out float sx, out float sy, out float sz)) return false;
        float l2 = dx * dx + dy * dy + dz * dz;
        float u = l2 > 1e-6f ? ((sx - ax) * dx + (sy - ay) * dy + (sz - az) * dz) / l2 : 0f;
        u = u < 0f ? 0f : u > 1f ? 1f : u;
        float cx = ax + dx * u - sx, cy = ay + dy * u - sy, cz = az + dz * u - sz;
        float r = SkeldRadius * _shapeK; // 柱は形と同じ倍率で太い
        return cx * cx + cy * cy + cz * cz <= r * r;
    }

    private const float BloomBiteK = 1.25f; // 短押しを噛みつきに残す距離の倍率 (口が開くまでの間に寄って来る船を取りこぼさない)
    private static bool BiteTouches(IntPtr world, int local, float reachK = 1f)
    {
        if (!SeatPose(out float sx, out float sy, out float sz)) return false;
        float* m = stackalloc float[10];
        FlightNative.Get(world, local, m);
        BitePoint(world, local, m, out float bx, out float by, out float bz);
        float dx = bx - sx, dy = by - sy, dz = bz - sz;
        // 噛む口と船の間に棟があれば噛めない (ビルの陰に隠れる)
        if (CityHit(world, bx, by, bz, sx, sy, sz, 0f) >= 0f) return false;
        float r = BiteRadius * reachK;
        return dx * dx + dy * dy + dz * dz <= r * r;
    }

    // 見えている顎の噛む点 (描く姿: のけぞり・突き出し・震え込み)。読めなければ向きの値 m から
    private static void BitePoint(IntPtr world, int idx, float* m, out float x, out float y, out float z)
    {
        float* g = stackalloc float[3];
        if (FlightNative.AbyssBite(world, idx, g) != 0) { x = g[0]; y = g[1]; z = g[2]; return; }
        Rot(m, 0f, _biteY, _biteZ, out x, out y, out z);
        x += m[0]; y += m[1]; z += m[2];
    }

    // 線分 a→b が街の物に当たる所 (0..1・当たらなければ -1)
    private static float CityHit(IntPtr world, float ax, float ay, float az, float bx, float by, float bz, float r)
    {
        float* a = stackalloc float[3] { ax, ay, az };
        float* b = stackalloc float[3] { bx, by, bz };
        int bld;
        return FlightNative.Seg(world, a, b, r, &bld);
    }

    // 化物の手元から見た席のスケルドの位置
    internal static bool FoePos(out float x, out float y, out float z) => SeatPose(out x, out y, out z);
    private static bool SeatPose(out float x, out float y, out float z)
    {
        x = y = z = 0f;
        int slot = Spar.On ? Spar.ShipSlot : Hide.Chasing && Battle.SeatPid < 0 ? Hide.ShipSlot : Arena.SlotOf(Battle.SeatPid);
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
        if (!Battle.LocalSeated && !Spar.Pilot) { _pullUntil = 0; return; }
        int slot = Spar.Pilot ? Spar.Slot : Arena.SlotOf(Battle.AbyssId);
        float* m = stackalloc float[10];
        if (slot < 0 || !Arena.SlotState(slot, m)) { _pullUntil = 0; return; }
        float* me = stackalloc float[10];
        FlightNative.Get(world, local, me);
        BitePoint(world, slot, m, out float bx, out float by, out float bz);
        float dx = bx - me[0], dy = by - me[1], dz = bz - me[2];
        float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (d < PullStop * _shapeK) { _pullUntil = 0; return; }
        float k = PullSpeed * _shapeK / d;
        float* v = stackalloc float[3] { dx * k, dy * k, dz * k };
        FlightNative.Bump(world, local, v);
    }

    // 席の船がぶつかる化物を C++ へ渡す (当たりは見えている体の形・押し返しは C++)。体に触れたら引き寄せは終わる
    private static void Collide(IntPtr world, int local, bool on)
    {
        FlightNative.Body(world, !on ? -1 : Spar.Pilot ? Spar.Slot : Arena.SlotOf(Battle.AbyssId));
        if (on && FlightNative.BodyTouching(world, local) != 0) _pullUntil = 0;
    }

    // 確認用: 船 (練習戦の相手の船も) が体に触れているか・化物の真ん中からの距離・中心から体の面までの隙間
    internal static string BodyStat()
    {
        var world = Arena.World;
        int slot = Spar.Pilot ? Spar.Slot : Spar.On ? Arena.LocalSlot : Arena.SlotOf(Battle.AbyssId);
        float* m = stackalloc float[10];
        if (world == IntPtr.Zero || slot < 0 || !Arena.SlotState(slot, m)) return "none";
        float x, y, z;
        if (Spar.On && !Spar.Pilot) Spar.BotState(out x, out y, out z, out _, out _, out _);
        else { var p = Arena.LocalShipPos; x = p.x; y = p.y; z = p.z; }
        float* c = stackalloc float[3] { x, y, z };
        float gap = 0f;
        while (gap < 600f && FlightNative.BodyNear(world, slot, c, gap, null) <= 0f) gap += 4f;
        float dx = x - m[0], dy = y - m[1], dz = z - m[2];
        return $"touch={FlightNative.BodyTouching(world, Arena.LocalSlot)} dist={MathF.Sqrt(dx * dx + dy * dy + dz * dz):0} gap={gap:0} at=({dx:0},{dy:0},{dz:0})";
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
