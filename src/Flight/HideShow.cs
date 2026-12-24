using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 隠れる段の見せ方。だるまさんがころんだの区切りを、字でなく音と灯りで伝える:
//   数える = 空襲警報のサイレンが巻き上がり、警告音が詰まっていくたびに船内の灯りが 1 段落ちる (高さで、あとどれだけ動けるかが分かる)
//   見られている = サイレンがぷつりと切れて灯りも機械の音も消える。船のいる方を向いていれば、巨大な目の形の光が床に開き、
//                  瞳が人から人へ飛び移って探す。止まっている人は身を縮め、足元から長い影が伸びる。違う方なら暗いまま
//   動いた = 瞳がその人へ飛びつき、床を割った根が足を掴む
//   終わる = サイレンが下がっていき、灯りが戻る
// 見つかるまでの残りは、画面の上の化物の目で見せる (気配が漏れるたびに瞼が開き、見開き切ると見つかる)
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
        DropShadows();
        FreePoses();
        if (_veilGo) UnityEngine.Object.Destroy(_veilGo);
        _veilGo = null; _veilSr = _castSr = null;
        foreach (var g in Grips) if (g.Go) UnityEngine.Object.Destroy(g.Go);
        Grips.Clear();
        DropEye();
    }

    private static void Halt()
    {
        if (_phase == Phase.Idle && _veil <= 0f && !_quiet && Shadows.Count == 0 && Posed.Count == 0) return;
        _phase = Phase.Idle;
        _backAt = -9f;
        _veil = _red = _pulse = 0f;
        Quiet(false);
        CutSiren();
        DropShadows();
        FreePoses();
        DrawVeil(0f);
    }

    // 毎フレーム。open = 目が開いている・lit = 船が照らされている
    internal static void Tick(float dt, bool hidden, bool open, bool lit)
    {
        TickGrips();
        TickEye(dt);
        // 会議の画面には何も残さない (灯りの点き直しも見せない)
        if (MeetingHud.Instance || ExileController.Instance) { Halt(); return; }
        if (!hidden && _phase != Phase.Idle) { _phase = Phase.Idle; _backAt = Time.time; CutSiren(); }
        if (!hidden && _veil <= 0f && Shadows.Count == 0 && !_quiet) return;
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
                _eyeOpen = 0f; _lockId = 255; _lookAt = 0f;
                if (!mine) Hearing.Self("abyss_presence", 0.35f, 0.8f);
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
        // 灯り: 1 打ごとに落ち、打った瞬間はもう一段沈む。戻る時は蛍光灯のように 1 度つかえてから点く
        float want = _phase == Phase.Count ? 0.075f * _beat + 0.10f * _pulse : _phase == Phase.Gaze ? 0.66f : 0f;
        if (_phase == Phase.Idle && now - _backAt < 0.34f) want = now - _backAt is > 0.10f and < 0.2f ? 0.12f : 0.42f;
        _veil += (want - _veil) * MathF.Min(1f, dt * (want > _veil ? 26f : 20f));
        if (want == 0f && _veil < 0.004f) _veil = 0f;
        _red += ((seen ? 1f : 0f) - _red) * MathF.Min(1f, dt * (seen ? 16f : 22f));
        if (!seen && _red < 0.004f) _red = 0f;
        if (seen) Look(now);
        DrawVeil(dt);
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
    private static float _sirenVol;
    private static void Siren(float pitch)
    {
        var clip = Hearing.Clip("hide_siren_up");
        if (!clip) return;
        if (!_siren)
        {
            var go = new GameObject("MrpHideSiren") { hideFlags = HideFlags.HideAndDontSave };
            _siren = go.AddComponent<AudioSource>();
            _siren.playOnAwake = false;
            _siren.spatialBlend = 0f;
        }
        _siren.clip = clip;
        _siren.pitch = pitch;
        _siren.volume = _sirenVol = AmongUs.Data.DataManager.Settings.Audio.SfxVolume * (Battle.LocalIsAbyss ? 0.6f : 0.8f);
        _siren.Play();
    }
    private static void CutSiren() { if (_siren && _siren.isPlaying) _siren.Stop(); }

    // ---- 灯りの幕と、床に映る目 ----
    private static float _veil, _red;
    private static GameObject _veilGo;
    private static SpriteRenderer _veilSr, _castSr;
    private static Transform _castT;
    private static Sprite _white;
    private static void DrawVeil(float dt)
    {
        bool show = _veil > 0f && !Arena.Active;
        if (!show) { if (_veilGo && _veilGo.activeSelf) _veilGo.SetActive(false); return; }
        if (!_veilGo && !MakeVeil()) return;
        if (!_veilGo.activeSelf) _veilGo.SetActive(true);
        // 照らされている間は、目の光の照り返しで暗がりが赤くなる (明滅はさせない)
        _veilSr.color = FxMath.Rgba(0.20f * _red, 0.004f * _red, 0.01f * _red, _veil);
        bool cast = _red > 0.01f && _castSr.sprite;
        if (_castSr.enabled != cast) _castSr.enabled = cast;
        if (cast) Cast(dt);
    }

    private static bool MakeVeil()
    {
        var hud = Vanilla.Hud;
        _veilGo = hud ? FxRoot.NewHud("MrpHideVeil") : null;
        if (!_veilGo) return false;
        float h = hud.UICamera ? hud.UICamera.orthographicSize * 2f : 6f, w = h * (hud.UICamera ? hud.UICamera.aspect : 1.78f);
        float side = MathF.Sqrt(h * h + w * w) + 1f;
        if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpHideWhite");
        _veilGo.transform.localPosition = FxMath.V3(0f, 0f, BlackZ);
        _veilSr = Board("dark", _white, out var dark);
        dark.localScale = FxMath.V3(side, side, 1f);
        _castSr = Board("cast", ButtonIcons.Load("hide_cast", 512f, FxMath.V2(0.5f, 0.5f)), out _castT);
        _castSr.enabled = false;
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

    // 床に映る目: 瞼が開くように縦へ開き、瞳は人から人へすばやく飛び移っては止まる。動いた人がいれば、その人に据わる
    private const float CastWide = 8.6f;
    private static float _eyeOpen, _lookAt, _cx, _cy, _tx, _ty;
    private static byte _lockId = 255;
    private static void Cast(float dt)
    {
        var cam = Camera.main;
        if (!cam) return;
        var c = cam.transform.position;
        float now = Time.time;
        bool first = _eyeOpen <= 0f;
        _eyeOpen = MathF.Min(1f, _eyeOpen + dt / 0.16f);
        if (_lockId != 255 && !Seen[_lockId]) _lockId = 255;
        var locked = _lockId != 255 ? PortKit.ById(_lockId) : null;
        if (locked) { var p = locked.transform.position; _tx = p.x; _ty = p.y - 0.1f; }
        else if (now >= _lookAt)
        {
            _lookAt = now + FxMath.Range(0.38f, 0.75f);
            PickTarget(c.x, c.y);
        }
        if (first) { _cx = _tx; _cy = _ty; }
        float k = MathF.Min(1f, dt * (locked ? 24f : 17f));
        _cx += (_tx - _cx) * k;
        _cy += (_ty - _cy) * k;
        // 据わっている時も、生き物の目の細かい震えを残す
        float jx = 0.03f * MathF.Sin(now * 37f), jy = 0.02f * MathF.Sin(now * 29f + 1f), size = CastWide * (locked ? 0.8f : 1f), o = _eyeOpen * _eyeOpen * (3f - 2f * _eyeOpen);
        _castT.localPosition = FxMath.V3(_cx - c.x + jx, _cy - c.y + jy, -0.01f);
        _castT.localScale = FxMath.V3(size, size * (0.06f + 0.94f * o) * _red, 1f);
        _castSr.color = FxMath.Rgba(1f, 0.16f, 0.07f, (locked ? 0.72f : 0.8f) * _red);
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
            if (FxMath.Range(0f, ++seen) < 1f) { _tx = at.x; _ty = at.y - 0.1f; }
        }
    }

    // 目と影が知らせてよい人: 自分の画面に映っている人だけ (壁の向こうや透明の人の居場所を、床の目や伸びた影で教えない)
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

    // ---- 残り: 画面の上の化物の目 ----
    private const int EyeFrames = 6;
    private static GameObject _eyeGo;
    private static SpriteRenderer _eyeSr, _eyeGlow;
    private static Sprite[] _eyeArt;
    private static Sprite _glow;
    private static float _eyeGone = -1f, _eyeFrom, _eyeK, _eyeWant, _eyeHit = -9f;
    private static int _eyeShown = -1;
    private static float _eyeStill;

    // total 段のうち left 段が残っている
    internal static void SetLeft(int total, int left)
    {
        if (!_eyeGo && !MakeEye()) return;
        _eyeGone = -1f;
        float want = total <= 0 ? 0f : left >= total ? 0f : 0.1f + 0.85f * (total - left) / total;
        if (want > _eyeWant + 0.01f) _eyeHit = Time.time;
        _eyeWant = want;
    }

    // 隠れる段が終わった: 見つかったなら見開き切り、席に着いたなら閉じて消える
    internal static void LeaveEye(bool found)
    {
        if (!_eyeGo) return;
        if (found) _eyeHit = Time.time;
        _eyeWant = found ? 1f : 0f;
        _eyeGone = Time.time + (found ? 1.6f : 0.5f);
    }

    private static bool MakeEye()
    {
        _eyeArt ??= ButtonIcons.Frames("hide_eye", EyeFrames, 150f);
        _eyeGo = _eyeArt == null ? null : FxRoot.NewHud("MrpHideEye");
        if (!_eyeGo) return false;
        _eyeFrom = Time.time;
        _eyeK = _eyeWant = 0f;
        _eyeShown = -1;
        _eyeStill = 0f;
        if (!_glow) _glow = FxSprites.Rect(48, 48, (x, y) => { float d = MathF.Max(0f, 1f - MathF.Sqrt(x * x + y * y) * 2f); return d * d; }, "MrpHideGlow");
        _eyeGlow = Piece("glow", _glow, 0.01f, 32590);
        _eyeGlow.transform.localScale = FxMath.V3(2.6f, 1.9f, 1f);
        _eyeSr = Piece("eye", _eyeArt[0], 0f, 32600);
        return true;
    }

    private static SpriteRenderer Piece(string name, Sprite s, float z, int order)
    {
        var go = FxRoot.New(name, _eyeGo.layer, _eyeGo.transform);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        go.transform.localScale = FxMath.V3(1f, 1f, 1f);
        var r = go.AddComponent<SpriteRenderer>();
        r.sprite = s;
        r.sortingOrder = order;
        return r;
    }

    private static void TickEye(float dt)
    {
        if (!_eyeGo) return;
        float now = Time.time, a = FxMath.Clamp01((now - _eyeFrom) / 0.6f);
        if (_eyeGone >= 0f) { a = MathF.Min(a, FxMath.Clamp01(1f - (now - _eyeGone) / 0.6f)); if (now > _eyeGone + 0.6f) { DropEye(); return; } }
        bool show = !MeetingHud.Instance && !FilmKit.On && !(MapBehaviour.Instance && MapBehaviour.Instance.IsOpen);
        if (_eyeGo.activeSelf != show) _eyeGo.SetActive(show);
        if (!show) return;
        var hud = Vanilla.Hud;
        float h = hud && hud.UICamera ? hud.UICamera.orthographicSize : 3f;
        // 漏れた瞬間は、行き過ぎるほど開いてから、その段に落ち着く
        float hit = FxMath.Clamp01(1f - (now - _eyeHit) / 0.7f), want = MathF.Min(1f, _eyeWant + 0.3f * hit * hit);
        _eyeK += (want - _eyeK) * MathF.Min(1f, dt * (want > _eyeK ? 22f : 6f));
        int f = Math.Clamp((int)(_eyeK * (EyeFrames - 1) + 0.5f), 0, EyeFrames - 1);
        if (f != _eyeShown) { _eyeShown = f; _eyeSr.sprite = _eyeArt[f]; }
        float s = 1f + 0.22f * hit * hit, shake = 0.05f * hit, still = Arena.Active ? -h : h;
        if (hit <= 0f && a >= 1f && still == _eyeStill && MathF.Abs(want - _eyeK) < 0.002f) return; // 動きの無い間は書かない
        _eyeStill = hit <= 0f && a >= 1f ? still : 0f;
        // 3D では船体の棒の左・船内では画面の上の真ん中
        _eyeGo.transform.localPosition = FxMath.V3((Arena.Active ? -3.95f : 0.45f) + shake * MathF.Sin(now * 71f), h - 0.62f + shake * MathF.Sin(now * 57f), -520f);
        _eyeGo.transform.localScale = FxMath.V3(s, s, 1f);
        _eyeSr.color = FxMath.Rgba(1f, 1f, 1f, a);
        _eyeGlow.color = FxMath.Rgba(1f, 0.12f, 0.05f, a * (0.10f * _eyeShown + 0.35f * hit));
    }

    private static void DropEye()
    {
        if (_eyeGo) UnityEngine.Object.Destroy(_eyeGo);
        _eyeGo = null; _eyeSr = _eyeGlow = null;
        _eyeGone = -1f;
        _eyeWant = 0f;
    }
}
