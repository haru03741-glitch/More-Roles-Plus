using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の戦いの間、2D の船内にいる人の画面: 船の動きに合わせて世界が傾いて揺れ、衝撃で震え、灯りが落ちかけ、天井から欠片と粉が落ち、
// 立っている人がよろける。船の外に足した部屋 (格納庫など) にいる人も同じ。位置・当たり・通信には触らない。
// 本編の設定の「画面の揺れ」を切っている人には動く物を何も出さず、音と、地形に残る床や壁のひびだけにする
internal static class ShipSway
{
    private const float ShiftPer = 0.55f, TiltPer = 4f, TiltMax = 5.5f; // 曲がった時に押される分 (力 1 あたり)
    private const float RumbleFrom = 0.25f, RumblePer = 1.6f, RumbleMax = 1.2f; // 誰かが舵を切っている間の細かい振動 (出始める力・効き・上限)
    private const float ChipFrom = 0.08f, ChipGap = 0.5f;               // 弾で削られた音を鳴らす強さと間
    private const float BlackZ = -60f;          // HUD の字より奥・世界より手前
    private const float StaggerPower = 0.62f, StaggerGap = 3.2f;

    private static FollowerCamera _follow;
    private static bool _tilted, _shakeOk;
    private static int _gen = -1;
    private static GameObject _dark;
    private static SpriteRenderer _darkSr;
    private static Sprite _white;
    private static float _darkA, _creakAt, _staggerAt, _checkAt, _dropAt, _chipAt;
    private static readonly List<byte> Braced = new();
    private static bool _hooked;

    internal static void Reset()
    {
        if (_tilted && _follow && !ShipLurch.On) _follow.transform.localRotation = Quaternion.identity;
        _tilted = false;
        _follow = null;
        if (_dark) Object.Destroy(_dark);
        _dark = null;
        _darkSr = null;
        _darkA = 0f;
        Braced.Clear();
        HullDust.Tick(true);
        Terrain.StrainCracks.SetLoad(0f, 0f, 0f);
    }

    // 動く物を出してよいか (本編の設定の「画面の揺れ」)
    internal static bool Moves => _shakeOk;

    private static bool Shown => Battle.Active && !Arena.Active && !MeetingHud.Instance && !ShipLurch.On && !FilmKit.On && !Roles.RewindPlayback.Active;

    // 毎フレーム (本編のカメラが人に付いた後)
    internal static void LateTick()
    {
        try { TickCore(); }
        catch (System.Exception e)
        {
            Plugin.Logger.LogError($"[ShipSway] {e}");
            _follow = null;
            _dark = null;
            _darkSr = null;
        }
    }

    internal static Vector2 Last, DbgWrote, DbgMoved; // 確認用: 足した分・書いた位置・次のフレームに本編が動かした分

    private static void TickCore()
    {
        float dt = Time.deltaTime;
        OuterCity.LateTick(dt);
        Hangar.LobbyTick(dt);
        MapMelt.LateTick(dt);
        SkeldDock.LateTick(dt);
        bool was = ShipMotion.On;
        ShipMotion.Tick(Time.deltaTime);
        if (!ShipMotion.On) { if (was || _tilted) Reset(); if (HullDust.Any) HullDust.Tick(); return; }
        if (!_hooked) { _hooked = true; Terrain.StrainCracks.Ran += OnCrack; }
        float x = ShipMotion.X, y = ShipMotion.Y, shake = ShipMotion.Shake, t = Time.time;
        Terrain.StrainCracks.SetLoad(x, y, ShipMotion.Load);
        if (t >= _checkAt || !was)
        {
            _checkAt = t + 0.1f;
            _shakeOk = AmongUs.Data.DataManager.Settings.Gameplay.ScreenShake;
            FreeMovers();
        }
        if (HullDust.Any) HullDust.Tick();
        if (!Shown || _gen != Terrain.GameClock.TerrainGen) { if (_tilted || _dark) Reset(); _gen = Terrain.GameClock.TerrainGen; if (!Shown) return; }
        if (!_follow)
        {
            var hud = Vanilla.Hud;
            _follow = hud ? hud.PlayerCam : null;
            if (!_follow) return;
        }
        if (_shakeOk)
        {
            // 小さな当たりほど持ち上げる (弾の 1 発も体に感じ、大きな一撃は振り切れない)
            float jolt = shake * (1.9f - 0.4f * shake);
            float rumble = Battle.SeatPid >= 0 || Hide.Chasing ? FxMath.Clamp((ShipMotion.Load - RumbleFrom) * RumblePer, 0f, RumbleMax) : 0f;
            float deg = FxMath.Clamp(-y * TiltPer * ShipMotion.Nose + x * 0.55f, -TiltMax, TiltMax)
                + jolt * (0.85f * FxMath.Sin(t * 41f) + 0.45f * FxMath.Sin(t * 67f + 1f))
                + rumble * (0.28f * FxMath.Sin(t * 47f + 2f) + 0.16f * FxMath.Sin(t * 83f));
            var tf = _follow.transform;
            tf.localRotation = FxMath.RotZ(deg);
            _tilted = true;
            // 本編は毎フレーム人の位置から書き直すので、足した分は溜まらない (止めたカメラには足さない)
            if (!_follow.Locked)
            {
                var p = tf.position;
                DbgMoved = new Vector2(p.x - DbgWrote.x, p.y - DbgWrote.y);
                tf.position = FxMath.V3(p.x - x * ShiftPer + (jolt * 0.11f + rumble * 0.045f) * FxMath.Sin(t * 53f), p.y - y * ShiftPer + (jolt * 0.09f + rumble * 0.035f) * FxMath.Sin(t * 71f + 1.3f), p.z);
                Vector3 w = tf.position;
                Last = new Vector2(w.x - p.x, w.y - p.y); DbgWrote = new Vector2(w.x, w.y);
            }
        }
        else if (_tilted) { _follow.transform.localRotation = Quaternion.identity; _tilted = false; }
        Dim(_shakeOk ? shake : 0f, t);
        // 力が掛かっている間、船体が鳴る (掛かるほど間が詰まる)。大きく傾いた時は粉もこぼれる
        if (t >= _creakAt && ShipMotion.Load > 0.45f)
        {
            _creakAt = t + FxMath.Range(1.5f, 3.4f) / (0.6f + ShipMotion.Load);
            Hearing.Self(FxMath.Value < 0.5f ? "strain_creak_1" : "strain_creak_2", FxMath.Min(0.62f, 0.2f + 0.34f * ShipMotion.Load), FxMath.Range(0.9f, 1.08f));
        }
        if (t >= _dropAt && ShipMotion.Load > 0.8f)
        {
            _dropAt = t + FxMath.Range(0.8f, 1.6f);
            Drop(0.12f, 0);
        }
    }

    // 灯り: 衝撃の強さに合わせて不規則に落ちかける
    private static void Dim(float shake, float t)
    {
        float n = FxMath.Sin(t * 31f) * FxMath.Sin(t * 13.7f + 2f) + 0.4f * FxMath.Sin(t * 57f);
        float a = shake > 0.3f ? FxMath.Min(0.5f, (shake - 0.3f) * (n > 0.3f ? 0.62f : 0.16f)) : 0f;
        if (a < 0.004f && _darkA < 0.004f) return;
        if (!_dark && !MakeDark()) return;
        _darkA = a;
        _darkSr.color = FxMath.Rgba(0f, 0f, 0f, a);
    }

    private static bool MakeDark()
    {
        var hud = Vanilla.Hud;
        _dark = hud ? Roles.FxRoot.NewHud("MrpShipSwayDark") : null;
        if (!_dark) return false;
        _dark.transform.localPosition = FxMath.V3(0f, 0f, BlackZ);
        _darkSr = _dark.AddComponent<SpriteRenderer>();
        if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpShipSwayWhite");
        _darkSr.sprite = _white;
        float h = hud.UICamera ? hud.UICamera.orthographicSize * 2f : 6f, aspect = hud.UICamera ? hud.UICamera.aspect : 1.78f;
        var b = _white.bounds.size;
        _dark.transform.localScale = FxMath.V3((h * aspect + 1f) / b.x, (h + 1f) / b.y, 1f);
        return true;
    }

    // 衝撃が来た (全員の端末で。強さは 0〜1 ほど)
    internal static void Hit(float power)
    {
        if (!Shown) return;
        _chipAt = Time.time + ChipGap;
        Hearing.Self(power > 0.5f ? "strain_slam" : "strain_knock", FxMath.Min(0.85f, 0.25f + 0.6f * power), FxMath.Range(0.93f, 1.07f));
        Drop(power, power > 0.45f ? 1 + (int)(power * 2f) : 0);
        if (_shakeOk && power >= StaggerPower && Time.time >= _staggerAt) Stagger();
    }

    // 弾で船体が削られた (k = 震えに足した量)
    internal static void Chip(float k)
    {
        if (k < ChipFrom || Time.time < _chipAt || !Shown) return;
        _chipAt = Time.time + ChipGap;
        Hearing.Self("strain_knock", 0.18f + 0.6f * k, FxMath.Range(0.88f, 1.05f));
    }

    private static void OnCrack(float x, float y, float force)
    {
        if (!Shown) return;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        var p = lp.transform.position;
        float dx = p.x - x, dy = p.y - y, near = 1f - FxMath.Min(1f, FxMath.Sqrt(dx * dx + dy * dy) / 8f);
        if (near <= 0f) return;
        ShipMotion.Tremble(0.35f * near * (0.4f + force));
        if (_shakeOk) HullDust.Drop(x, y, 2.4f, 1.8f, 0.2f * near + 0.15f * force, force > 0.6f ? 1 : 0);
    }

    private static void Drop(float power, int sparks)
    {
        if (!_follow || !_shakeOk) return;
        var p = _follow.transform.position;
        HullDust.Drop(p.x, p.y, 5.2f, 3f, power, sparks);
    }

    // 立ち止まっている人がよろけて踏ん張る。歩き出したらすぐ本編の絵へ戻す
    private static void Stagger()
    {
        _staggerAt = Time.time + StaggerGap;
        var all = PlayerControl.AllPlayerControls;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (!p || p.Data == null || p.Data.IsDead || p.inVent || CrewFlip.IsPlaying(p.PlayerId) || Running(p)) continue;
            if (CrewFlip.Play(p, "brace")) Braced.Add(p.PlayerId);
        }
    }

    private static bool Running(PlayerControl p) => p.MyPhysics && p.MyPhysics.Animations != null && p.MyPhysics.Animations.IsPlayingRunAnimation();

    private static void FreeMovers()
    {
        for (int i = Braced.Count - 1; i >= 0; i--)
        {
            byte id = Braced[i];
            if (CrewFlip.ClipOf(id) != "brace") { Braced.RemoveAt(i); continue; }
            var p = Roles.PortKit.ById(id);
            if (p && !Running(p)) continue;
            CrewFlip.Stop(id);
            Braced.RemoveAt(i);
        }
    }

    internal static string Stat() => $"sway(shown={Shown} tilt={_tilted} braced={Braced.Count} added={Last.x:0.000},{Last.y:0.000} moved={DbgMoved.x:0.000},{DbgMoved.y:0.000}) {ShipMotion.Stat()}";
}
