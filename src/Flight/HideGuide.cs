using System;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 隠れた船を探す化物の人の画面: 目標・いま何をすればよいかの 1 行・押すボタンの札。探している間はずっと出ている。
//   目標 = 上の真ん中に大きく「船を探せ」。その下に、見つけるまでの残り (HideShow の目の列) と、状態で変わる 1 行
//   札   = 右下に 2 枚。照らす (目の絵が本当の目と一緒に開く・押している長さが棒で伸びる) と、棟を崩す (使えるまでの秒・使える間は明るい)。
//          スマホでは同じ働きのボタンが右下にあるので札は出さず、ボタンの名前を替える (FlightTouch)
// 自分の画面だけの物で、何も送らない
internal static class HideGuide
{
    private const float ChipIn = 1.95f, ChipY = 0.62f, ChipGap = 0.78f, BarW = 2.5f, BarH = 0.07f, SaySec = 3.2f;
    private static readonly Color Dim = new(0.5f, 0.47f, 0.47f, 0.75f), Hot = new(1f, 0.46f, 0.3f), Plate = new(1f, 1f, 1f, 0.8f);

    private sealed class Chip { public GameObject Go; public SpriteRenderer Icon, Bar, Plate; public TextMeshPro Name, Key; public int Look = -1, BarK = -1; public string KeyText; }
    private static GameObject _root;
    private static TextMeshPro _goal, _line;
    private static Chip _look, _break;
    private static Sprite _white;
    private static string _lineText, _say;
    private static float _sayUntil, _h, _wordsAt, _quietAt;
    private static bool _low, _words, _shown, _litNow, _leakInGaze, _glint;
    private static int _eyeK = -1, _mode = -1;

    // 気配が漏れた (moved = 光の中で動いた人がいた・違えば船のきしみ)
    internal static void Leak(bool moved)
    {
        _leakInGaze = true;
        Say(moved ? "Hide.SayMoved" : "Hide.SayCreak");
    }
    // 照らした光が船に掛かった
    internal static void Glint() { _leakInGaze = _glint = true; Say("Hide.SayGlint"); }
    private static void Say(string key) { _say = key; _sayUntil = Time.time + SaySec; }

    internal static void Clear()
    {
        HideMark.Clear();
        _say = null; _quietAt = 0f; _litNow = _leakInGaze = _glint = false;
        if (_root) UnityEngine.Object.Destroy(_root);
        _root = null; _goal = _line = null; _look = _break = null;
        _lineText = null; _shown = false; _eyeK = _mode = -1;
    }

    // 毎フレーム (Hide.Tick から・化物の人だけ)
    internal static void Tick()
    {
        bool show = Hide.On && Arena.Active && !MeetingHud.Instance && !FilmKit.On && !FlightGear.MenuOpen;
        if (!show) { if (_shown && _root) _root.SetActive(false); _shown = _litNow = false; _quietAt = 0f; return; }
        if (!_root && !Build()) return;
        if (!_shown) { _shown = true; _root.SetActive(true); }
        bool hidden = Hide.Hidden;
        int mode = hidden ? FlightTouch.Wanted ? 1 : 2 : 0;
        if (mode != _mode)
        {
            _mode = mode;
            _goal.gameObject.SetActive(hidden);
            _look.Go.SetActive(mode == 2);
            _break.Go.SetActive(mode == 2);
        }
        // 船が逃げ出したら、目の列が消えて残り時間と船体の棒が戻ってから、その下へ寄せる
        bool low = hidden || HideShow.EyesUp;
        if (low != _low) { _low = low; _line.transform.localPosition = FxMath.V3(0f, _h - (low ? 1.86f : 1.33f), 0f); }
        float now = Time.time;
        var eye = Hide.Eye;
        bool lit = eye == Hide.EyeStep.Open;
        // 目を閉じた時に何も起きていなければ、そう伝える (照らしたのに手応えが無い、を残さない)
        // 動いた知らせはホストから遅れて届くので、少し待ってから決める
        if (lit && !_litNow) { _leakInGaze = _glint = false; _quietAt = 0f; }
        if (!lit && _litNow) _quietAt = now + 0.5f;
        _litNow = lit;
        if (_quietAt > 0f && now >= _quietAt) { _quietAt = 0f; if (hidden && !_leakInGaze) Say(Hide.HasGlow ? "Hide.SayNothingNear" : "Hide.SayNothing"); }
        // 字は 0.1 秒ごとに作る (棒と絵は毎フレーム)
        _words = now >= _wordsAt;
        if (_words) { _wordsAt = now + 0.1f; Put(_line, ref _lineText, LineNow(now, hidden, eye)); }
        if (mode == 2) Chips(eye);
    }

    private static string LineNow(float now, bool hidden, Hide.EyeStep eye)
    {
        // 逃げる船は決まった所までしか壊せないので、そこから先は待てばよい事を伝える
        if (!hidden) return new Text(Hide.ChaseSpent ? "Battle.Hud.GoalVacant" : "Hide.CapChase");
        float miss = Hide.MissLeft;
        if (miss > 0f) return new Text("Hide.CapMiss").With("n", (int)MathF.Ceiling(miss));
        if (eye == Hide.EyeStep.Count) return new Text("Hide.DoHold");
        if (eye == Hide.EyeStep.Open && !_glint) return new Text("Hide.DoWatch");
        if (HideMark.Turning) return new Text("Hide.DoTurning");
        if (HideMark.Facing) return new Text("Hide.DoMarked");
        if (_say != null && now < _sayUntil) return new Text(_say);
        // 残り 1 つ = 光る範囲がいちばん狭い。ここまで来たら崩す方が早い
        if (Hide.Left <= 1 && Hide.BreakIn <= 0f) return new Text("Hide.DoBreak");
        return new Text(Hide.HasGlow ? "Hide.DoLook" : "Hide.DoLookBlind");
    }

    private static void Chips(Hide.EyeStep eye)
    {
        // 照らす
        bool busy = Hide.MissLeft > 0f;
        int look = busy || eye == Hide.EyeStep.Wait ? 0 : eye is Hide.EyeStep.Count or Hide.EyeStep.Open ? 2 : 1;
        Paint(_look, look);
        Bar(_look, eye == Hide.EyeStep.Count ? HideShow.CountK : eye == Hide.EyeStep.Open ? Hide.OpenLeft : 0f);
        int k = eye == Hide.EyeStep.Open ? 5 : eye == Hide.EyeStep.Count ? 2 + (int)(HideShow.CountK * 2.9f) : 2; // 閉じ切った絵は暗くて何の絵か読めないので、待っている間も半分開けておく
        if (k != _eyeK) { _eyeK = k; _look.Icon.sprite = HideShow.EyeArt(k); }
        // 崩す
        float wait = busy ? 0f : Hide.BreakIn;
        Paint(_break, busy || wait > 0f ? 0 : Hide.OnTower ? 2 : 1);
        if (_words) Put(_break.Key, ref _break.KeyText, wait > 0f ? new Text("Hide.BtnWait").With("n", (int)MathF.Ceiling(wait)) : new Text("Hide.BtnBreakKey"));
        Bar(_break, 0f);
    }

    private static void Put(TextMeshPro t, ref string was, string s) { if (s == was) return; t.text = was = s; }

    // 0 = 使えない・1 = 使える・2 = 押している / 今押すと効く
    private static void Paint(Chip c, int look)
    {
        if (look == c.Look) return;
        c.Look = look;
        var col = look == 0 ? Dim : Color.white;
        c.Icon.color = c.Name.color = c.Key.color = col;
        if (look == 2) c.Name.color = Hot;
        c.Plate.color = look == 0 ? FxMath.Rgba(1f, 1f, 1f, 0.45f) : look == 2 ? FxMath.Rgba(1f, 0.62f, 0.52f, 0.95f) : Plate;
    }

    private static void Bar(Chip c, float f)
    {
        int k = (int)(Math.Clamp(f, 0f, 1f) * 60f + 0.5f);
        if (k == c.BarK) return;
        c.BarK = k;
        c.Bar.enabled = k > 0;
        if (k == 0) return;
        float w = BarW * k / 60f;
        c.Bar.transform.localScale = FxMath.V3(w, BarH, 1f);
        c.Bar.transform.localPosition = FxMath.V3((w - BarW) * 0.5f, -0.3f, -0.1f);
    }

    private static bool Build()
    {
        var hud = Vanilla.Hud;
        var src = hud && hud.TaskPanel ? hud.TaskPanel.taskText : null;
        _root = src ? FxRoot.NewHud("MrpHideGuide", 5) : null;
        if (!_root) return false;
        _root.transform.localPosition = FxMath.V3(0f, 0f, -520f);
        _h = hud.UICamera ? hud.UICamera.orthographicSize : 3f;
        if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpHideGuideWhite");
        _goal = FlightHud.Label(src, _root.transform, FxMath.V3(0f, _h - 0.42f, 0f), 6f, 0.6f, 3.6f, TextAlignmentOptions.Center);
        _goal.text = new Text("Hide.Goal");
        _line = FlightHud.Label(src, _root.transform, FxMath.V3(0f, _h - 1.86f, 0f), 9f, 0.4f, 2.6f, TextAlignmentOptions.Center);
        _goal.sortingOrder = _line.sortingOrder = 32600;
        float w = _h * (hud.UICamera ? hud.UICamera.aspect : 1.78f);
        // 右下に縦に 2 枚 (左下は知らせの字・真ん中は街を見る所)
        _look = Make(src, w - ChipIn, ChipY + ChipGap, "Hide.BtnLook", "Hide.BtnLookKey", HideShow.EyeArt(2), 0.66f);
        _break = Make(src, w - ChipIn, ChipY, "Hide.BtnBreak", "Hide.BtnBreakKey", ButtonIcons.Get("flt_touch_ult"), 0.7f);
        _lineText = null; _mode = _eyeK = -1; _low = true;
        return true;
    }

    private static Chip Make(TextMeshPro src, float x, float y, string name, string key, Sprite icon, float size)
    {
        var c = new Chip { Go = FxRoot.New("chip", 5, _root.transform) };
        var t = c.Go.transform;
        t.localPosition = FxMath.V3(x, -_h + y, 0f);
        c.Plate = FlightGauge.Part(t, "flt_hud_plate", FxMath.V3(0f, 0f, 0.05f), 0.86f, 256f);
        var ig = FxRoot.New("icon", 5, t);
        ig.transform.localPosition = FxMath.V3(-1.12f, 0.02f, -0.1f);
        c.Icon = ig.AddComponent<SpriteRenderer>();
        c.Icon.sprite = icon;
        float k = icon ? size / MathF.Max(0.01f, icon.bounds.size.x) : 1f;
        ig.transform.localScale = FxMath.V3(k, k, 1f);
        c.Name = FlightHud.Label(src, t, FxMath.V3(0.3f, 0.12f, -0.1f), 2.1f, 0.4f, 2.1f, TextAlignmentOptions.Left);
        c.Name.text = new Text(name);
        c.Key = FlightHud.Label(src, t, FxMath.V3(0.3f, -0.14f, -0.1f), 2.1f, 0.3f, 1.35f, TextAlignmentOptions.Left);
        c.Key.text = c.KeyText = new Text(key);
        var bg = FxRoot.New("bar", 5, t);
        c.Bar = bg.AddComponent<SpriteRenderer>();
        c.Bar.sprite = _white;
        c.Bar.color = Hot;
        c.Bar.enabled = false;
        c.Plate.sortingOrder = 32590; c.Icon.sortingOrder = c.Bar.sortingOrder = 32595; c.Name.sortingOrder = c.Key.sortingOrder = 32600;
        return c;
    }
}
