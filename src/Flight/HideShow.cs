using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 隠れる段の見せ方。だるまさんがころんだの区切りを、字でなく音と灯りで伝える:
//   数える = 空襲警報のサイレンが巻き上がり、警告音が詰まっていくたびに船内の灯りが 1 段落ちる (高さで、あとどれだけ動けるかが分かる)
//   見られている = サイレンがぷつりと切れて灯りも機械の音も消える。船のいる方を向いていれば、闇の中で巨大な目が開き、
//                  瞳が人から人へ動いて探す。止まっている人は身を縮める。違う方なら薄暗いだけで、目は開かない
//   動いた = 瞳がその人に据わって瞳孔が縮み、床を割った根が足を掴む
//   終わる = サイレンが下がっていき、灯りが戻る
// 見つかるまでの残りは、画面の上に並ぶ化物の目で見せる (気配が漏れるたびに 1 つ開き、ぜんぶ開くと見つかる)。
// 次にどうすればよいかは、その目の下に短い字で添える
internal static class HideShow
{
    private const int Beats = 7;
    private const float SirenSec = 2f;                 // hide_siren_up が巻き上がり切るまでの秒 (make-hide-sounds.py の UP)
    private const float BlackZ = -61f;                 // 世界より手前・HUD の字より奥
    private const float ShadowLen = 2.6f, ShadowA = 0.85f;

    private enum Phase { Idle, Count, Gaze }
    private static Phase _phase;
    private static float _from, _len, _gazeAt, _pulse, _backAt = -9f;
    private static int _beat;
    private static bool _opened;

    // 数え始めから k 打目までの割合。だんだん詰まる
    private static float BeatAt(int k) => 1f - MathF.Pow(1f - k / (Beats - 1f), 1.35f);

    // 確かめ用
    internal static string Stat() => $"show={_phase} beat={_beat} len={_len:0.0} veil={_veil:0.00} red={_red:0.00} shadows={Shadows.Count} posed={Posed.Count} eye={_eyeShown} siren={(_siren && _siren.isPlaying ? 1 : 0)} quiet={(_quiet ? 1 : 0)} lock={_lockId}";
    internal static float CountK => _phase == Phase.Count ? FxMath.Clamp01((Time.time - _from) / _len) : 0f; // 数えの進み
    internal static bool Staring => _gazeLit || _eyeOpen > 0f; // 巨大な目が出ている (閉じ切るまで)
    internal static bool EyesUp => _eyeGo;             // 目の列が出ている (見つかった直後に消えるまでを含む)
    internal static Sprite EyeArt(int k) { _eyeArt ??= ButtonIcons.Frames("hide_eye", EyeFrames, 150f); return _eyeArt?[Math.Clamp(k, 0, EyeFrames - 1)]; }
    internal static int BeatNow => _phase == Phase.Count ? _beat : 0;
    internal static float Pulse => _pulse;

    internal static void Count(float sec)
    {
        _phase = Phase.Count;
        _from = Time.time;
        _len = MathF.Max(0.4f, sec);
        _beat = 0;
        _opened = false;
        Siren(SirenSec / _len);
    }

    // 花が途中でやめた: 灯りはすぐ戻る
    internal static void Cancel()
    {
        if (_phase != Phase.Count) return;
        _phase = Phase.Idle;
        _backAt = Time.time;
        CutSiren();
        Hearing.Self("hide_siren_down", 0.3f, 1.2f);
    }

    internal static void Clear()
    {
        _phase = Phase.Idle;
        _veil = _red = _pulse = 0f;
        _backAt = -9f;
        Quiet(false);
        CutSiren();
        CutBreath();
        DropShadows();
        FreePoses();
        if (_veilGo) UnityEngine.Object.Destroy(_veilGo);
        _veilGo = null; _veilSr = _ballSr = _lidSr = null;
        _eyeOpen = 0f; _gazeLit = false;
        foreach (var g in Grips) if (g.Go) UnityEngine.Object.Destroy(g.Go);
        Grips.Clear();
        DropEye();
    }

    private static void Halt()
    {
        if (_phase == Phase.Idle && _veil <= 0f && !_quiet && Shadows.Count == 0 && Posed.Count == 0 && !_breathOn) return;
        _phase = Phase.Idle;
        _backAt = -9f;
        _veil = _red = _pulse = _eyeOpen = 0f; _gazeLit = false;
        Quiet(false);
        CutSiren();
        CutBreath();
        DropShadows();
        FreePoses();
        DrawVeil(0f, false);
    }

    // 毎フレーム。open = 目が開いている・lit = 船が照らされている
    internal static void Tick(float dt, bool hidden, bool open, bool lit)
    {
        TickGrips();
        if (Time.time - _lookedAt > 0.1f || Time.time < _lookedAt)
        {
            _lookedAt = Time.time;
            var hud = Vanilla.Hud;
            _covered = hud && (hud.GameMenu && hud.GameMenu.IsOpen || hud.KillOverlay && hud.KillOverlay.IsOpen) || MapBehaviour.Instance && MapBehaviour.Instance.IsOpen;
            _plays = Hide.LocalPlays;
        }
        TickEye(dt);
        // 会議の画面には何も残さない (灯りの点き直しも見せない)
        if (MeetingHud.Instance || ExileController.Instance) { Halt(); return; }
        if (!hidden && _phase != Phase.Idle) { _phase = Phase.Idle; _backAt = Time.time; CutSiren(); }
        if (!hidden && _veil <= 0f && _eyeOpen <= 0f && Shadows.Count == 0 && !_quiet && !_breathOn) return;
        float now = Time.time;
        bool mine = Battle.LocalIsAbyss;
        if (_phase == Phase.Count)
        {
            float t = (now - _from) / _len;
            while (_beat < Beats && t >= BeatAt(_beat))
            {
                float k = _beat / (Beats - 1f);
                Hearing.Self("hide_alarm", (mine ? 0.4f : 0.5f) * (0.5f + 0.5f * k), 0.94f + 0.1f * k);
                _pulse = 1f;
                _beat++;
            }
            if (t >= 1f)
            {
                _phase = Phase.Gaze;
                _gazeAt = now;
                _lockId = 255; _lookAt = 0f; _gazeLit = false;
                Quiet(true);
            }
        }
        else if (_phase == Phase.Gaze)
        {
            // 鳴り切った警報は響きごとすぐに消えて、静かになる
            if (_siren && _siren.isPlaying)
            {
                float left = _siren.volume - dt * _sirenVol / 0.3f;
                if (left > 0f) _siren.volume = left; else _siren.Stop();
            }
            if (open) _opened = true;
            if (!open && (_opened || now - _gazeAt > 1.2f))
            {
                _phase = Phase.Idle;
                _backAt = now;
                Hearing.Self("hide_siren_down", mine ? 0.3f : 0.45f);
            }
        }
        if (_phase != Phase.Gaze) Quiet(false);
        _pulse = MathF.Max(0f, _pulse - dt * 7f);
        bool seen = lit && _phase == Phase.Gaze;
        // 瞼が開き切るのは、動くと数えられ始める頃 (照らされてから 0.4 秒)
        if (seen && !_gazeLit && !mine) { Hearing.Self("hide_lid", 0.75f); Breathe(); }
        _gazeLit = seen && !mine;
        _eyeOpen = FxMath.Clamp01(_eyeOpen + (seen ? dt / 0.42f : -dt / 0.16f));
        if (!seen) CutBreath(dt);
        // 灯り: 1 打ごとに落ち、打った瞬間はもう一段沈む。戻る時は蛍光灯のように 1 度つかえてから点く
        float want = _phase == Phase.Count ? 0.075f * _beat + 0.10f * _pulse : _phase == Phase.Gaze ? (seen || _eyeOpen > 0f ? 0.80f : 0.42f) : 0f;
        if (_phase == Phase.Idle && now - _backAt < 0.34f) want = now - _backAt is > 0.10f and < 0.2f ? 0.12f : 0.42f;
        _veil += (want - _veil) * MathF.Min(1f, dt * (want > _veil ? 26f : 20f));
        if (want == 0f && _veil < 0.004f) _veil = 0f;
        _red += ((seen ? 1f : 0f) - _red) * MathF.Min(1f, dt * (seen ? 16f : 22f));
        if (!seen && _red < 0.004f) _red = 0f;
        if (seen) Look(now);
        DrawVeil(dt, _eyeOpen > 0f);
        if (seen && !Arena.Active) { DrawShadows(dt); HoldBreath(now); }
        else { if (Shadows.Count > 0) DropShadows(); if (Posed.Count > 0) FreePoses(); }
    }

    // ---- 船内の機械の音 ----
    private static bool _quiet;
    private static void Quiet(bool on)
    {
        if (on == _quiet) return;
        _quiet = on;
        FlightCine.Ambience(!on, 2);
    }

    // ---- サイレン (途中で切れるように、専用の音の口で鳴らす) ----
    private static AudioSource _siren;
    private static AudioSource NewVoice(string name)
    {
        var a = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave }.AddComponent<AudioSource>();
        a.playOnAwake = false;
        a.spatialBlend = 0f;
        return a;
    }
    private static float _sirenVol;
    private static void Siren(float pitch)
    {
        var clip = Hearing.Clip("hide_siren_up");
        if (!clip) return;
        if (!_siren) _siren = NewVoice("MrpHideSiren");
        _siren.clip = clip;
        _siren.pitch = pitch;
        _siren.volume = _sirenVol = AmongUs.Data.DataManager.Settings.Audio.SfxVolume * (Battle.LocalIsAbyss ? 0.6f : 0.8f);
        _siren.Play();
    }
    private static void CutSiren() { if (_siren && _siren.isPlaying) _siren.Stop(); }

    // 見られている間だけ、すぐそばで何かが息をしている (目が閉じたら途中でも消える)
    private static AudioSource _breath;
    private static bool _gazeLit;
    private static void Breathe()
    {
        var clip = Hearing.Clip("hide_breath");
        if (!clip) return;
        if (!_breath) _breath = NewVoice("MrpHideBreath");
        _breath.clip = clip;
        _breath.volume = AmongUs.Data.DataManager.Settings.Audio.SfxVolume * 0.8f;
        _breath.Play();
        _breathOn = true;
    }
    private static bool _breathOn;
    private static void CutBreath(float dt = 9f)
    {
        if (!_breathOn) return;
        float left = _breath ? _breath.volume - dt * 4f : 0f;
        if (left > 0f) { _breath.volume = left; return; }
        if (_breath) _breath.Stop();
        _breathOn = false;
    }

    // ---- 灯りの幕と、闇の中で開く巨大な目 ----
    private const float BallWide = 8.3f, LidWide = 11.9f; // 目玉と瞼の絵の幅 (世界の大きさ)
    private const int LidFrames = 6;
    private const float RollX = 0.45f, RollY = 0.25f;     // 瞼の中で目玉が動ける幅
    private static float _veil, _red, _eyeOpen, _lookAt, _pinch, _boardA = -1f;
    private static float _tx, _ty, _bx, _by, _lx, _ly;    // 見る先・目玉・瞼の位置
    private static byte _lockId = 255;
    private static GameObject _veilGo;
    private static SpriteRenderer _veilSr, _ballSr, _lidSr;
    private static Transform _ballT, _lidT;
    private static Sprite _white;
    private static Sprite[] _ballArt, _lidArt;
    private static int _ballShown = -1, _lidShown = -1;

    // 絵の展開は裏で済ませ、切り分けだけを主スレッドでする
    internal static void Warm()
    {
        Preload.Icon("hide_ball", 512f, FxMath.V2(0.5f, 0.5f));
        Preload.Icon("hide_lids", 600f, FxMath.V2(0.5f, 0.5f));
        Preload.Icon("hide_eye", 150f, FxMath.V2(0.5f, 0.5f));
        Preload.Step(WarmArt);
    }

    private static void WarmArt()
    {
        _eyeArt ??= ButtonIcons.Frames("hide_eye", EyeFrames, 150f);
        _ballArt ??= ButtonIcons.Frames("hide_ball", 3, 512f);
        _lidArt ??= ButtonIcons.Frames("hide_lids", LidFrames, 600f);
    }

    private static void DrawVeil(float dt, bool eye)
    {
        bool show = _veil > 0f && !Arena.Active;
        if (!show) { if (_veilGo && _veilGo.activeSelf) _veilGo.SetActive(false); return; }
        if (!_veilGo && !MakeVeil()) return;
        if (!_veilGo.activeSelf) _veilGo.SetActive(true);
        _veilSr.color = FxMath.Rgba(0.05f * _red, 0.004f * _red, 0.008f * _red, _veil);
        eye &= !_covered && _ballArt != null && _lidArt != null;
        if (_ballSr.enabled != eye) _ballSr.enabled = _lidSr.enabled = eye;
        if (eye) Stare(dt);
    }

    private static bool MakeVeil()
    {
        var hud = Vanilla.Hud;
        _veilGo = hud ? FxRoot.NewHud("MrpHideVeil") : null;
        if (!_veilGo) return false;
        float h = hud.UICamera ? hud.UICamera.orthographicSize * 2f : 6f, w = h * (hud.UICamera ? hud.UICamera.aspect : 1.78f);
        float side = MathF.Sqrt(h * h + w * w) + 1f;
        if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpHideWhite");
        WarmArt();
        _veilGo.transform.localPosition = FxMath.V3(0f, 0f, BlackZ);
        _veilSr = Board("dark", _white, out var dark);
        dark.localScale = FxMath.V3(side, side, 1f);
        _ballSr = Board("ball", null, out _ballT);
        _lidSr = Board("lids", null, out _lidT);
        _ballT.localScale = FxMath.V3(BallWide, BallWide, 1f);
        _lidT.localScale = FxMath.V3(LidWide, LidWide, 1f);
        _ballSr.enabled = _lidSr.enabled = false;
        _ballShown = _lidShown = -1;
        _boardA = -1f;
        return true;
    }

    private static SpriteRenderer Board(string name, Sprite s, out Transform t)
    {
        var go = FxRoot.New(name, _veilGo.layer, _veilGo.transform);
        t = go.transform;
        t.localPosition = FxMath.V3(0f, 0f, 0f);
        var r = go.AddComponent<SpriteRenderer>();
        r.sprite = s;
        return r;
    }

    // 瞳は人から人へすばやく移っては止まり、瞼は遅れて付いてくる。動いた人がいれば、その人に据わって瞳孔が縮む
    private static void Stare(float dt)
    {
        var cam = Camera.main;
        if (!cam) return;
        var c = cam.transform.position;
        float now = Time.time;
        if (_lockId != 255 && !Seen[_lockId]) _lockId = 255;
        var locked = _lockId != 255 ? PortKit.ById(_lockId) : null;
        if (locked) { var p = locked.transform.position; _tx = p.x; _ty = p.y; }
        else if (now >= _lookAt)
        {
            bool first = _lookAt <= 0f;
            _lookAt = now + (first ? 0.9f : FxMath.Range(0.5f, 0.95f));
            PickTarget(c.x, c.y);
            if (first) { _bx = _lx = _tx; _by = _ly = _ty; _pinch = 0f; }
        }
        float k = MathF.Min(1f, dt * (locked ? 26f : 15f)), slow = MathF.Min(1f, dt * 5f);
        _bx += (_tx - _bx) * k;
        _by += (_ty - _by) * k;
        _lx += (_bx - _lx) * slow;
        _ly += (_by - _ly) * slow;
        // 目玉が瞼の外へ出そうなら、瞼を引きずる
        _lx = Math.Clamp(_lx, _bx - RollX, _bx + RollX);
        _ly = Math.Clamp(_ly, _by - RollY, _by + RollY);
        // 据わっている時も、生き物の目の細かい震えを残す
        float jx = 0.02f * MathF.Sin(now * 37f), jy = 0.015f * MathF.Sin(now * 29f + 1f), a = MathF.Min(1f, _eyeOpen * 4f);
        _ballT.localPosition = FxMath.V3(_bx - c.x + jx, _by - c.y + jy, -0.01f);
        _lidT.localPosition = FxMath.V3(_lx - c.x, _ly - c.y, -0.02f);
        _pinch = locked ? MathF.Min(1f, _pinch + dt / 0.12f) : MathF.Max(0f, _pinch - dt / 0.6f);
        int pupil = _pinch > 0.6f ? 2 : _pinch > 0.15f ? 1 : 0;
        if (pupil != _ballShown) { _ballShown = pupil; _ballSr.sprite = _ballArt[pupil]; }
        float o = _eyeOpen * _eyeOpen * (3f - 2f * _eyeOpen);
        int lid = Math.Clamp((int)(o * (LidFrames - 1) + 0.5f), 0, LidFrames - 1);
        if (lid != _lidShown) { _lidShown = lid; _lidSr.sprite = _lidArt[lid]; }
        if (a == _boardA) return;
        _boardA = a;
        _ballSr.color = FxMath.Rgba(1f, 1f, 1f, 0.72f * a);
        _lidSr.color = FxMath.Rgba(1f, 1f, 1f, 0.96f * a);
    }

    private static void PickTarget(float x, float y)
    {
        // 見えている範囲の人から選ぶ。誰もいなければ、画面の中の何もない所を見る
        var all = PlayerControl.AllPlayerControls;
        int seen = 0;
        float ox = _tx, oy = _ty;
        _tx = x + FxMath.Range(-3f, 3f);
        _ty = y + FxMath.Range(-1.6f, 1.6f);
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (!p || !Seen[p.PlayerId]) continue;
            var at = p.transform.position;
            if (MathF.Abs(at.x - x) > 5f || MathF.Abs(at.y - y) > 2.8f) continue;
            if (all.Count > 1 && MathF.Abs(at.x - ox) < 0.2f && MathF.Abs(at.y - oy) < 0.3f && seen == 0 && FxMath.Value < 0.6f) continue;
            if (FxMath.Range(0f, ++seen) < 1f) { _tx = at.x; _ty = at.y; }
        }
    }

    // 目と影が知らせてよい人: 自分の画面に映っている人だけ (壁の向こうや透明の人の居場所を、巨大な目や伸びた影で教えない)
    private static readonly bool[] Seen = new bool[256];
    private static float _seenAt;
    private static void Look(float now)
    {
        if (now < _seenAt) return;
        _seenAt = now + 0.1f;
        Array.Clear(Seen, 0, Seen.Length);
        var lp = PlayerControl.LocalPlayer;
        var ship = ShipStatus.Instance;
        if (!lp || !ship) return;
        bool ghost = Captive.TrueGhost(lp);
        Vector2 eye = lp.GetTruePosition();
        float reach = ghost ? 0f : ship.CalculateLightRadius(lp.Data);
        var all = PlayerControl.AllPlayerControls;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (!p || p.PlayerId == Battle.AbyssId || p.Data == null || p.Data.IsDead || p.inVent || !p.Visible) continue;
            if (!p.AmOwner && !ghost)
            {
                Vector2 at = p.GetTruePosition();
                float dx = at.x - eye.x, dy = at.y - eye.y;
                if (dx * dx + dy * dy > reach * reach || PhysicsHelpers.AnythingBetween(eye, at, Constants.ShadowMask, false)) continue;
            }
            var body = p.cosmetics && p.cosmetics.currentBodySprite != null ? p.cosmetics.currentBodySprite.BodySprite : null;
            if (!p.AmOwner && (!body || body.color.a < 0.6f)) continue;
            Seen[p.PlayerId] = true;
        }
    }

    // ---- 止まっている人は身を縮める ----
    private const string HoldClip = "brace";
    private const float HoldAfter = 1.3f; // 連番が屈み切って震え始めるまで
    private static readonly List<byte> Posed = new();
    private static readonly float[] PosedAt = new float[256];
    private static bool _shiver;
    private static float _poseAt;
    private static void HoldBreath(float now)
    {
        if (now < _poseAt) return;
        _poseAt = now + 0.1f;
        _shiver = !_shiver;
        var all = PlayerControl.AllPlayerControls;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (!p || p.PlayerId == Battle.AbyssId || p.Data == null || p.Data.IsDead || p.inVent || !p.Visible) continue;
            bool run = p.MyPhysics && p.MyPhysics.Animations != null && p.MyPhysics.Animations.IsPlayingRunAnimation();
            int at = Posed.IndexOf(p.PlayerId);
            if (at >= 0 && (run || GripLeft(p.PlayerId) > 0f))
            {
                if (CrewFlip.ClipOf(p.PlayerId) == HoldClip) CrewFlip.Stop(p.PlayerId);
                Posed.RemoveAt(at);
            }
            else if (at < 0 && !run && GripLeft(p.PlayerId) <= 0f && !CrewFlip.IsPlaying(p.PlayerId) && CrewFlip.Play(p, HoldClip)) { Posed.Add(p.PlayerId); PosedAt[p.PlayerId] = now; }
            // 屈み切ったら、目が閉じるまで小さく震えたまま立ち上がらない
            else if (at >= 0 && now - PosedAt[p.PlayerId] > HoldAfter && CrewFlip.ClipOf(p.PlayerId) == HoldClip) CrewFlip.Pose(p.PlayerId, _shiver ? 6 : 7);
        }
    }
    private static void FreePoses()
    {
        foreach (byte id in Posed) if (CrewFlip.ClipOf(id) == HoldClip) CrewFlip.Stop(id);
        Posed.Clear();
    }

    // 船内で見た、花のいる向き (画面の右 = 船の前・上 = 左舷)
    private static void LightDir(out float x, out float y)
    {
        x = 1f; y = 0.4f;
        if (!Hide.ShipPose(out var p, out _, out var q, out _)) return;
        var n = Battle.NestPos;
        float dx = n.x - p.x, dz = n.z - p.z, l = MathF.Max(1f, MathF.Sqrt(dx * dx + dz * dz));
        dx /= l; dz /= l;
        float fx = 2f * (q.x * q.z + q.w * q.y), fz = 1f - 2f * (q.x * q.x + q.y * q.y), fl = MathF.Max(1e-3f, MathF.Sqrt(fx * fx + fz * fz));
        fx /= fl; fz /= fl;
        x = (dx * fx + dz * fz) * ShipMotion.Nose;
        y = -(dx * fz - dz * fx);
        // 影が人の真後ろに隠れたり一本の線に潰れたりしない角度に寄せる
        if (MathF.Abs(y) < 0.35f) y = y < 0f ? -0.35f : 0.35f;
        l = MathF.Sqrt(x * x + y * y);
        x /= l; y /= l;
    }

    // ---- 足元から伸びる影 ----
    private sealed class Shadow { public PlayerControl P; public Transform Root, Turn, Copy; public SpriteRenderer R; public float Grow; public bool Used; }
    private static readonly Dictionary<byte, Shadow> Shadows = new();
    private static readonly List<byte> Gone = new();
    private static void DrawShadows(float dt)
    {
        LightDir(out float lx, out float ly);
        foreach (var kv in Shadows) kv.Value.Used = false;
        var all = PlayerControl.AllPlayerControls;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (!p || !Seen[p.PlayerId] || p.cosmetics == null || p.cosmetics.currentBodySprite == null) continue;
            var body = p.cosmetics.currentBodySprite.BodySprite;
            if (!body || !body.enabled) continue;
            if (!Shadows.TryGetValue(p.PlayerId, out var s) || !s.Root) Shadows[p.PlayerId] = s = MakeShadow(p);
            if (s == null) continue;
            s.Used = true;
            s.Grow = MathF.Min(1f, s.Grow + dt / 0.22f);
            float g = 1f - (1f - s.Grow) * (1f - s.Grow), sx = -lx * ShadowLen * g, sy = -ly * ShadowLen * 0.62f * g;
            // 根に掴まれた人の影だけが暴れる
            float hold = GripLeft(p.PlayerId);
            if (hold > 0f) sx += 0.5f * hold * MathF.Sin(Time.time * 31f) + 0.25f * hold * MathF.Sin(Time.time * 47f);
            Skew(s, sx, sy);
            var at = p.transform.position;
            float fy = at.y - 0.36f;
            s.Root.position = FxMath.V3(at.x, fy, at.z + 0.003f);
            var bt = body.transform;
            var bp = bt.position;
            var ls = bt.lossyScale;
            s.Copy.localPosition = FxMath.V3(bp.x - at.x, bp.y - fy, 0f);
            s.Copy.localScale = FxMath.V3(ls.x, ls.y, 1f);
            s.R.sprite = body.sprite;
            s.R.flipX = body.flipX;
            s.R.color = FxMath.Rgba(0.03f, 0f, 0.01f, ShadowA * g * body.color.a);
        }
        Gone.Clear();
        foreach (var kv in Shadows) if (kv.Value == null || !kv.Value.Used) Gone.Add(kv.Key);
        foreach (var id in Gone) { if (Shadows[id] != null && Shadows[id].Root) UnityEngine.Object.Destroy(Shadows[id].Root.gameObject); Shadows.Remove(id); }
    }

    private static Shadow MakeShadow(PlayerControl p)
    {
        // 左右反転したマップでは船の下が裏返るので、世界の座標そのままの置き場に置く
        var root = FxRoot.New("MrpHideShadow", p.gameObject.layer);
        FxRoot.AttachWorld(root);
        root.transform.localScale = FxMath.V3(1f, 1f, 1f);
        var turn = FxRoot.New("turn", root.layer, root.transform);
        var copy = FxRoot.New("copy", root.layer, turn.transform);
        return new Shadow { P = p, Root = root.transform, Turn = turn.transform, Copy = copy.transform, R = copy.AddComponent<SpriteRenderer>() };
    }

    // 立った絵の上の向きを (sx, sy) へ倒す。傾け変形は無いので、回す・伸ばす・回すの 3 つに分ける
    private static void Skew(Shadow s, float sx, float sy)
    {
        float e = (1f + sy) * 0.5f, f = (1f - sy) * 0.5f, g = sx * 0.5f, h = -sx * 0.5f;
        float q = MathF.Sqrt(e * e + h * h), r = MathF.Sqrt(f * f + g * g), a1 = MathF.Atan2(g, f), a2 = MathF.Atan2(h, e);
        s.Root.localRotation = FxMath.RotZ((a2 + a1) * 0.5f * 57.29578f);
        s.Root.localScale = FxMath.V3(q + r, q - r, 1f);
        s.Turn.localRotation = FxMath.RotZ((a2 - a1) * 0.5f * 57.29578f);
    }

    private static void DropShadows()
    {
        foreach (var kv in Shadows) if (kv.Value != null && kv.Value.Root) UnityEngine.Object.Destroy(kv.Value.Root.gameObject);
        Shadows.Clear();
    }

    // ---- 動いた人の足元: 床を割って根が飛び出し、足を取る ----
    private const float GripUp = 0.16f, GripOut = 0.45f, GripScale = 0.62f;
    private sealed class Grip { public byte Id; public PlayerControl P; public GameObject Go; public SpriteRenderer R; public float From; public int Shown = -1; }
    private static readonly List<Grip> Grips = new();
    internal static void Caught(PlayerControl p)
    {
        if (!p) return;
        Hearing.At("noise_flt_root_grab", p, 12f, 0.95f);
        Hearing.At("rite_roots_burst", p, 9f, 0.45f, pitch: 1.15f);
        Hearing.At("hide_caught", p, 14f, p.AmOwner ? 0.8f : 0.55f);
        if (p.AmOwner) ShipMotion.Tremble(0.75f);
        _lockId = p.PlayerId;
        if (p.AmOwner && !Hide.HasLeaked(p.PlayerId)) _selfAt = Time.time; // 2 回目からは段が進まない
        for (int i = Grips.Count - 1; i >= 0; i--) if (Grips[i].Id == p.PlayerId) { if (Grips[i].Go) UnityEngine.Object.Destroy(Grips[i].Go); Grips.RemoveAt(i); }
        var art = CreepArt.Art();
        if (art == null) return;
        var go = FxRoot.New("MrpHideGrip", p.gameObject.layer);
        FxRoot.AttachWorld(go);
        go.transform.localScale = FxMath.V3(GripScale, GripScale, 1f);
        Grips.Add(new Grip { Id = p.PlayerId, P = p, Go = go, R = go.AddComponent<SpriteRenderer>(), From = Time.time });
        TickGrips();
    }

    // 掴まれてからの強さ (1 → 0)
    private static float GripLeft(byte id)
    {
        foreach (var g in Grips) if (g.Id == id) return FxMath.Clamp01(1f - (Time.time - g.From) / Hide.RootSec);
        return 0f;
    }

    private static void TickGrips()
    {
        for (int i = Grips.Count - 1; i >= 0; i--)
        {
            var g = Grips[i];
            float t = Time.time - g.From, end = Hide.RootSec + GripOut;
            if (!g.Go || !g.P || t >= end || MeetingHud.Instance) { if (g.Go) UnityEngine.Object.Destroy(g.Go); Grips.RemoveAt(i); continue; }
            var art = CreepArt.Art();
            float k = t < GripUp ? 0.25f + 0.65f * (t / GripUp) : t < Hide.RootSec ? 0.9f : 0.9f * (1f - (t - Hide.RootSec) / GripOut);
            int f = Math.Clamp((int)(k * art.Length), 0, art.Length - 1);
            if (f != g.Shown) { g.Shown = f; g.R.sprite = art[f]; }
            bool see = g.P.Visible && !g.P.inVent;
            if (g.R.enabled != see) g.R.enabled = see;
            var at = g.P.transform.position;
            g.Go.transform.position = FxMath.V3(at.x - (CreepArt.PivotX - 0.5f) * CreepArt.W * GripScale, at.y - 0.38f - (CreepArt.PivotY - 0.5f) * CreepArt.H * GripScale, at.z + 0.002f);
        }
    }

    // ---- 残り: 画面の上に並ぶ化物の目 (残りの回数と同じ数だけ閉じている) と、その下の短い案内 ----
    private const int EyeFrames = 6;
    private const float EyeSize = 0.78f, EyePop = 1.18f, EyeShake = 0.04f, EyeGap = 0.06f;
    private sealed class Small { public SpriteRenderer R; public Transform T; public float K, Hit = -9f; public int Shown = -1; public bool Still; }
    private static readonly List<Small> Eyes = new();
    private static GameObject _eyeGo;
    private static Sprite[] _eyeArt;
    private static int _eyeShown;                      // 開いている数
    private static float _eyeGone = -1f, _eyeFrom, _selfAt = -9f, _size, _rowX, _rowY, _aspect;
    private static bool _flying;
    private static TMPro.TextMeshPro _cue;
    private static string _cueText;
    private static float _leakAt = -9f, _lookedAt = -9f;
    private static bool _covered, _plays;
    private static bool _leakMine;
    private static int _leakLeft;

    // total 段のうち left 段が残っている
    internal static void SetLeft(int total, int left)
    {
        if (total <= 0) return;
        if (!_eyeGo || Eyes.Count != total) { DropEye(); if (!MakeEyes(total)) return; }
        _eyeGone = -1f;
        int open = Math.Clamp(total - left, 0, total);
        if (open > _eyeShown)
        {
            _leakAt = Time.time;
            _leakMine = Time.time - _selfAt < 0.8f;
            _leakLeft = left;
        }
        Open(open);
    }

    private static void Open(int n)
    {
        for (int i = _eyeShown; i < n && i < Eyes.Count; i++) { Eyes[i].Hit = Time.time; Eyes[i].Still = false; }
        _eyeShown = n;
    }

    // 隠れる段が終わった: 見つかったならぜんぶ見開き、席に着いたなら消える
    internal static void LeaveEye(bool found)
    {
        if (!_eyeGo) return;
        if (found) Open(Eyes.Count);
        _leakAt = -9f;
        _eyeGone = Time.time + (found ? 1.6f : 0.5f);
    }

    private static bool MakeEyes(int n)
    {
        _eyeArt ??= ButtonIcons.Frames("hide_eye", EyeFrames, 150f);
        _eyeGo = _eyeArt == null ? null : FxRoot.NewHud("MrpHideEye", 5);
        if (!_eyeGo) return false;
        _eyeFrom = Time.time;
        _eyeShown = 0;
        _aspect = -1f;
        for (int i = 0; i < n; i++)
        {
            var go = FxRoot.New("eye", _eyeGo.layer, _eyeGo.transform);
            var r = go.AddComponent<SpriteRenderer>();
            r.sortingOrder = 32600;
            Eyes.Add(new Small { R = r, T = go.transform });
        }
        return true;
    }

    // 船内 = タスクの欄と右上のボタンの間 (幅が足りない画面では 1 段下げる)・3D = 真ん中の「船を探せ」の下
    private static void PlaceRow(float h, float w)
    {
        float l = _flying ? -2f : -w + 4.9f, r = _flying ? 2f : w - 3.2f, down = _flying ? 0.7f : 0f;
        if (r - l < 1.5f) { down = 0.95f; r = w - 0.15f; }
        _size = MathF.Min(EyeSize, (r - l) / Eyes.Count);
        _rowX = (l + r) * 0.5f;
        // いちばん大きく跳ねた時でも、画面の上の端に触れない高さ
        _rowY = h - EyeGap - EyeShake - _size * 0.5f * EyePop - down;
        _eyeGo.transform.localPosition = FxMath.V3(_rowX, _rowY, -520f);
        if (_cue) _cue.transform.localPosition = FxMath.V3(0f, -_size * 0.5f - 0.24f, 0f);
        foreach (var e in Eyes) e.Still = false;
    }

    private static void TickEye(float dt)
    {
        if (!_eyeGo) return;
        float now = Time.time, a = FxMath.Clamp01((now - _eyeFrom) / 0.6f);
        if (_eyeGone >= 0f) { a = MathF.Min(a, FxMath.Clamp01(1f - (now - _eyeGone) / 0.6f)); if (now > _eyeGone + 0.6f) { DropEye(); return; } }
        bool show = !MeetingHud.Instance && !FilmKit.On && !Awaken.On && !_covered;
        if (_eyeGo.activeSelf != show) _eyeGo.SetActive(show);
        if (!show) return;
        var hud = Vanilla.Hud;
        var ui = hud ? hud.UICamera : null;
        float aspect = ui ? ui.aspect : 1.78f, h = ui ? ui.orthographicSize : 3f;
        if (aspect != _aspect || _flying != Arena.Active) { _aspect = aspect; _flying = Arena.Active; PlaceRow(h, h * aspect); }
        for (int i = 0; i < Eyes.Count; i++)
        {
            var e = Eyes[i];
            if (e.Still && a >= 1f) continue; // 動きの無い間は書かない
            // 開いた瞬間は行き過ぎるほど見開いてから、少し細める。見つかった時は見開いたまま
            float hit = FxMath.Clamp01(1f - (now - e.Hit) / 0.7f), want = i >= _eyeShown ? 0.12f : _eyeGone >= 0f && _eyeShown == Eyes.Count ? 1f : 0.72f + 0.28f * hit;
            e.K += (want - e.K) * MathF.Min(1f, dt * (want > e.K ? 20f : 6f));
            int f = Math.Clamp((int)(e.K * (EyeFrames - 1) + 0.5f), 0, EyeFrames - 1);
            if (f != e.Shown) { e.Shown = f; e.R.sprite = _eyeArt[f]; }
            float s = _size * (1f + (EyePop - 1f) * hit * hit), shake = EyeShake * hit;
            e.T.localPosition = FxMath.V3((i - (Eyes.Count - 1) * 0.5f) * _size + shake * MathF.Sin(now * 71f), shake * MathF.Sin(now * 57f), -0.001f * i);
            e.T.localScale = FxMath.V3(s, s, 1f);
            // まだ閉じている目は暗く沈めて、開いた数がひと目で分かるように (街の夜空の上では、沈めると見えなくなる)
            float lum = i < _eyeShown || _flying ? 1f : 0.62f;
            e.R.color = FxMath.Rgba(lum, lum, lum, a);
            e.Still = hit <= 0f && a >= 1f && MathF.Abs(want - e.K) < 0.002f;
        }
        TickCue(now);
    }

    // 次にどうするか
    private const float LeakSec = 2.6f;
    private static void TickCue(float now)
    {
        if (Battle.LocalIsAbyss) return;
        string key = "", s = "";
        if (_plays)
        {
            // 目が閉じてから、なぜ開いたかを伝える。何も無い間も行き先を出しておく
            if (_gazeLit) { key = "Hide.CueStop"; if (now - _leakAt < LeakSec) _leakAt = now; }
            else if (_phase == Phase.Count) { key = "Hide.CueCount"; if (now - _leakAt < LeakSec) _leakAt = now; }
            else if (now - _leakAt < LeakSec && _eyeGone < 0f) key = _leakMine ? "Hide.CueMoved" : "Hide.CueLeak";
            else if (_phase == Phase.Gaze && now - _gazeAt > 0.7f && _eyeOpen <= 0f) key = "Hide.CueAway";
            else if (_phase != Phase.Gaze && _eyeGone < 0f) key = "Hide.CueGo";
        }
        CountBar(_plays && _phase == Phase.Count ? 1f - CountK : 0f);
        if (key == _cueKey && _leakLeft == _cueLeft) return;
        _cueKey = key; _cueLeft = _leakLeft;
        if (key != "") s = new Text(key).With("n", _leakLeft);
        if (!_cue)
        {
            var src = Vanilla.Hud && Vanilla.Hud.TaskPanel ? Vanilla.Hud.TaskPanel.taskText : null;
            if (!src || s == "") { _cueKey = ""; return; }
            _cue = FlightHud.Label(src, _eyeGo.transform, FxMath.V3(0f, -_size * 0.5f - 0.24f, 0f), 5f, 0.4f, 2f, TMPro.TextAlignmentOptions.Top);
            _cue.sortingOrder = 32600;
            _cueText = null;
        }
        if (s == _cueText) return;
        _cue.text = _cueText = s;
        bool stop = key == "Hide.CueStop";
        _cue.fontSize = stop ? 4.2f : key == "Hide.CueCount" ? 2.6f : 2.3f;
        _cue.color = FxMath.Rgba(1f, 0.95f, 0.91f, 1f);
    }
    // 目が開くまでの残り: 案内の下で縮んでいく棒 (無くなった時に動いていると見つかる)
    private static SpriteRenderer _bar;
    private static int _barK = -1;
    private static void CountBar(float f)
    {
        int k = (int)(f * 80f + 0.5f);
        if (k == _barK) return;
        if (!_bar)
        {
            if (k == 0) { _barK = 0; return; }
            if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpHideWhite");
            _bar = Board2("bar");
        }
        _barK = k;
        _bar.enabled = k > 0;
        if (k == 0) return;
        _bar.transform.localPosition = FxMath.V3(0f, -_size * 0.5f - 0.72f, 0f);
        _bar.transform.localScale = FxMath.V3(2.6f * k / 80f, 0.09f, 1f);
        // 終わりに近いほど赤く
        float t = k / 80f;
        _bar.color = FxMath.Rgba(1f, 0.25f + 0.6f * t, 0.2f + 0.6f * t, 1f);
    }
    private static SpriteRenderer Board2(string name)
    {
        var go = FxRoot.New(name, _eyeGo.layer, _eyeGo.transform);
        var r = go.AddComponent<SpriteRenderer>();
        r.sprite = _white;
        r.sortingOrder = 32600;
        return r;
    }
    private static string _cueKey = "";
    private static int _cueLeft;

    private static void DropEye()
    {
        if (_eyeGo) UnityEngine.Object.Destroy(_eyeGo);
        _eyeGo = null; _bar = null; _barK = -1; _cue = null; _cueText = null; _cueKey = "";
        Eyes.Clear();
        _eyeShown = 0;
        _eyeGone = -1f;
        _leakAt = -9f;
    }
}
