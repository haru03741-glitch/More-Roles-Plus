using System;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物になった人の画面の始まり: 真っ暗で静かな間 → 花の芯の光が暗がりに浮かび、体を反らして息を溜める → 吠えて衝撃と突風が街へ走り、
// 停電の前線が灯を呑んでいく → いつもの操作の視点へそのままつながる
// (肩越し = カメラが体の脇を回り込む・化物の目 = 遺影の穴へ吸い込まれて暗くなり、自分の目が開く)。
// 戦いの始まりに 1 回だけ (途中で 3D に入り直した時は出さない)。自分の画面だけの見た目で、電文も戦いの時計も触らない。
// この間は操作と技を受け付けず、照準と戦いの字も出さない
internal static class Awaken
{
    private const float DarkSec = 0.45f;                       // 真っ暗なまま
    private const float RoarAt = 1.75f;                        // 吠える
    private const float SwingAt = 2.55f, EndAt = 4.4f;         // カメラが回り込み始める・操作へ返す
    private const float EyeAt = 3.45f;                         // 化物の目: 穴へ吸い込まれて真っ暗になる (ここで視点が替わる)
    private const float HushTo = 0.1f, HushSec = 0.12f;        // 吠えるまでの全体の音量 (元の音量に対する割合) と、そこまで絞る秒
    private const float DimTop = 0.6f, Surge = 0.12f;          // 吠える前の見た目の明るさ・吠えた瞬間に明るさが行き過ぎる分
    private const float FrontDist = 640f, FrontLow = 45f;    // 正面のカメラ: 芯からの距離と、芯より低い分 (見上げる)
    private const float PushIn = 230f, Recoil = 130f;          // 溜めの間に寄る距離・吠えた風に押し戻される距離

    private static float _t = -1f;
    private static bool _roared, _eye;
    private static bool _hushed;                               // 音量を絞っている

    internal static bool On => _t >= 0f;
    private static Action _done;

    // 3D に入れた直後に呼ぶ。done は終わりまで流れて操作へ返す時に 1 回 (途中でやめた時は呼ばない)
    internal static void Begin(Action done)
    {
        if (!Arena.Active || !Arena.MonsterRooted) { done?.Invoke(); return; }
        _done = done;
        _t = 0f;
        _roared = false;
        Monster.ReadShape(); // 操作の視点の見る先は技の届く距離で決まる。読む前の値のまま着くと、操作へ返した時に視点が跳ぶ
        _eye = Arena.MonsterView == 1;
        Light(0f);
    }

    // 終わった時・途中で 3D を出た時・会議が開いた時
    internal static void Stop()
    {
        if (!On) return;
        _t = -1f;
        _done = null;
        Unhush();
        FlightPost.SetGain(1f);
        FilmKit.Black(0f);
    }

    private static void Unhush()
    {
        if (!_hushed) return;
        _hushed = false;
        Volume(1f);
    }

    // 効果音の音量を設定の値の k 倍にする (設定の値は書き換えない)。船内の環境音は、止める側どうしの持ち回りの口で止める
    private static void Volume(float k)
    {
        var sm = SoundManager.Instance;
        var set = AmongUs.Data.DataManager.Settings?.Audio;
        if (!sm || set == null) return;
        sm.ChangeSfxVolume(set.SfxVolume * k);
        FlightCine.Ambience(k >= 1f, 4);
    }

    // 毎フレーム (Arena.Tick の頭)
    internal static void Tick()
    {
        if (!On) return;
        if (MeetingHud.Instance) { Stop(); return; }
        // 街を組んだ直後の長い 1 コマで、暗い間を飛ばさない
        _t += Math.Min(Time.deltaTime, 0.05f);
        if (_t >= EndAt) { var done = _done; Stop(); done?.Invoke(); return; }
        // 映像の残りの音・船の環境音・始まりの警報も沈めて、静けさから直接吠える
        if (!_roared && _t <= HushSec + 0.05f) { _hushed = true; Volume(1f - (1f - HushTo) * Math.Min(_t / HushSec, 1f)); }
        if (!_roared && _t >= RoarAt)
        {
            _roared = true;
            Unhush();
            MonsterFx.Wake();
            MonsterQuake.Kick(1.2f);
            FlightSound.Wake();
        }
        float eye = !_eye ? 1f : _t < EyeAt ? 1f - Ease((_t - EyeAt + 0.42f) / 0.36f) : Ease((_t - EyeAt - 0.05f) / 0.65f);
        Light(eye * (_t < RoarAt
            ? DimTop * Ease((_t - DarkSec) / (RoarAt - DarkSec - 0.15f))
            : DimTop + (1f - DimTop) * Ease((_t - RoarAt) / 0.4f) + Surge * Ease((_t - RoarAt) / 0.3f) * (1f - Ease((_t - RoarAt - 0.3f) / 1.1f))));
    }

    // 見た目の明るさ k (0..1) を露出にする。露出は光の量なので、そのまま上げると頭だけで明けきって見える
    private static void Light(float k)
    {
        if (FlightPost.On) FlightPost.SetGain(MathF.Pow(Math.Max(k, 0f), 2.2f));
        else FilmKit.Black(1f - k); // 画面の仕上げを使わない端末: 黒い板で同じ明け方にする
    }

    // 画角に足す度: 溜めで狭まり、吠えた瞬間に押し広げられて戻る
    internal static float FovAdd => _t < RoarAt
        ? -9f * Ease((_t - 0.6f) / (RoarAt - 0.6f))
        : (-9f + 23f * Ease((_t - RoarAt) / 0.16f)) * (1f - Ease((_t - RoarAt - 0.16f) / 1.5f));

    private static float Ease(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3f - 2f * x); }

    // 口の開き (0..1) と体の反り (度・正 = 反る)
    internal static float Jaw
    {
        get
        {
            if (_t < RoarAt) return 0.12f * Ease((_t - 0.9f) / 0.8f);
            float shut = Ease((_t - 3.1f) / 0.9f);
            return (0.12f + 0.88f * Ease((_t - RoarAt) / 0.2f)) * (1f - shut);
        }
    }

    internal static float Rear
    {
        get
        {
            if (_t < RoarAt) return 13f * Ease((_t - 0.7f) / (RoarAt - 0.7f));
            float hit = Ease((_t - RoarAt) / 0.28f);
            return (13f - 22f * hit) * (1f - Ease((_t - 2.5f) / 1.2f));
        }
    }

    // カメラ: 正面の低い所から見上げ、体の脇を回って、普段の置き場 (pos・rot) へ着く。
    // core = 花の芯・fwd = 花の向き (水平)
    internal static void Cam(ref Vector3 pos, ref Quaternion rot, Vector3 core, Vector3 fwd)
    {
        if (_eye && _t >= EyeAt) return;
        float s = _eye ? 0f : Ease((_t - SwingAt) / (EndAt - SwingAt));
        float push = Ease(_t / RoarAt);
        float back = _t < RoarAt ? 0f : 1f - MathF.Exp(-(_t - RoarAt) * 7f);
        float dist0 = FrontDist - PushIn * push + Recoil * back;
        // 化物の目: だんだん速く、遺影の穴へ吸い込まれる
        float pull = _eye ? Math.Clamp((_t - SwingAt + 0.15f) / (EyeAt - SwingAt + 0.15f), 0f, 1f) : 0f;
        dist0 += (90f - dist0) * pull * pull;
        // 芯を軸にした円柱の座標でつなぐ (まっすぐ結ぶと花の体を突き抜ける)
        float rx = pos.x - core.x, rz = pos.z - core.z;
        float along = rx * fwd.x + rz * fwd.z, side = rx * fwd.z - rz * fwd.x;
        float dist1 = MathF.Sqrt(along * along + side * side);
        float ang1 = MathF.Atan2(side, along);
        if (ang1 < 0f) ang1 += 2f * MathF.PI; // いつも同じ側 (操作の視点のある右) を回る
        float ang = ang1 * s, dist = dist0 + (dist1 - dist0) * s;
        float h0 = -FrontLow * (1f - pull), h = h0 + (pos.y - core.y - h0) * s;
        float ca = MathF.Cos(ang) * dist, sa = MathF.Sin(ang) * dist;
        var look1 = pos + rot * Vector3.forward * 2600f; // 着いた時に見ている先
        Vector3 p, look;
        p.x = core.x + fwd.x * ca + fwd.z * sa;
        p.y = Math.Max(core.y + h, FlightCity.Ground + 40f);
        p.z = core.z + fwd.z * ca - fwd.x * sa;
        // 見る先は遅れて前へ移る (回り込む間は花を見続ける)
        float l = s * s;
        look.x = core.x + (look1.x - core.x) * l;
        look.y = core.y + (look1.y - core.y) * l;
        look.z = core.z + (look1.z - core.z) * l;
        rot = Quaternion.LookRotation(look - p, Vector3.up);
        pos = p;
    }
}
