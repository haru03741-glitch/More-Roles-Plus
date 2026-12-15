using System;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.UI;

// 化物から届く問いの窓 (眷属の取引・与するか)。棺の中から見上げた蓋の裏の絵に、問いと 2 つの答えの札と残り時間の目盛りを出す。
// 枠・出方・× は棺の作業の窓と同じ (本編の作業画面の型)。開いている間は歩けない。
// × で閉じても答えたことにはならず、左下の札と「答える」のボタンが残り時間を示して、押すと開き直せる。
// 自分から開く問い (AutoOpen = false) は、開いている間歩けないことで周りに問われた人だと分からないよう、窓を自動では出さない。
// 代わりに本人にだけ、おりんの音と画面の青白い一瞬の光 (届いた時と残りが少ない時) と、脈打つ「答える」で知らせる (一度開くまで)。後ろの光は、明るい床にも戦いの警報の赤にも
// 紛れないよう、外側の暗い紅の影と内側の青白い芯の 2 層にする。
// 期限と答えの送り先は問いを出した側が持ち、ここは見せ方だけを受け持つ (0.1 秒ごとに Keep を呼んでもらう)
internal static class OfferWindow
{
    internal sealed class Ask
    {
        public string Plate;    // 枠の上の暗い窓の字 ({sec} = 残り秒)
        public string Body;     // 真ん中の説明
        public string Yes, No;  // 答えの札
        public float Total;     // 答えるまでの秒
        public bool AutoOpen;   // 届いた時に窓を出す (false = 「答える」で本人が開く)
        public Action<bool> Answer;
    }

    private const float Ppu = 200f;
    private const float W = 6.5f, H = 4.64f;
    private const float PlateY = 1.993f;       // 枠の上の、案内の字を出す暗い窓 (棺の作業の窓と同じ枠)
    private const float GaugeY = -1.86f, GaugeW = 893f / Ppu * 0.72f;
    private const float BodyY = -0.3f, BodyW = 5.4f, BodyH = 1.3f, BodySize = 1.75f;
    private const float BtnY = -1.2f, BtnX = 1.42f, BtnW = 450f / Ppu, BtnH = 121f / Ppu;

    private static Ask _ask;
    private static bool _dismissed;            // × で閉じた (答えるか開き直すまで自分からは開かない)
    private static bool _byCode;               // こちらから閉じている最中 (× と見分ける)
    private static bool _closeSeen;            // 閉じた後の最初の Keep で、別の窓に押し出されたのかを見た
    private static bool _seen;                 // この問いの窓を一度開いた (知らせを止める)
    private static bool _remind;               // 残りが少なくなった時のおりんを鳴らした
    private static SpriteRenderer _glow, _core; // 「答える」の後ろの脈打つ光 (外側の暗い影・内側の芯)
    private static Transform _icon;            // 「答える」の絵 (一緒に脈打つ)
    private static Vector3 _iconScale;
    private static Sprite _soft;
    private const float RemindAt = 8f;         // まだ開いていなければ、残りこの秒でもう一度鳴らす
    private static UiWindow _w;
    private static TextMeshPro _plate, _body;
    private static readonly TextMeshPro[] _labels = new TextMeshPro[2];
    private static readonly SpriteRenderer[] _btns = new SpriteRenderer[2];
    private static SpriteRenderer _band, _needle;
    private static string _plateShown;
    private static Lifespan _hudLife, _btnLife;
    private static bool _btnGhost;             // 「答える」を作った時に幽霊の HUD だったか
    private static HudReadout _line;

    internal static bool Open => _w != null && _w.Root && UiWindow.Current == _w;

    private static readonly Color Pale = FxMath.Rgba(0.93f, 0.97f, 0.94f, 1f);
    private static readonly Color YesCol = FxMath.Rgba(0.96f, 0.62f, 0.56f, 1f), NoCol = FxMath.Rgba(0.78f, 0.9f, 0.82f, 1f);

    // 問いが立っている間、0.1 秒ごとに呼ぶ。left = 残り秒
    internal static void Keep(Ask ask, double left)
    {
        if (!ReferenceEquals(_ask, ask))
        {
            Drop(_ask);
            _ask = ask;
            _dismissed = !ask.AutoOpen;
            _closeSeen = true;
            _seen = _remind = false;
            if (!ask.AutoOpen) Call(0.7f);
        }
        if (!_seen && !_remind && !Open && left <= RemindAt)
        {
            _remind = true;
            Call(0.55f);
        }
        // 別の窓が開いて押し出された時は × ではない (その窓が閉じたら開き直す)。開く窓は閉じたのと同じ呼び出しの中で出る
        if (_dismissed && !_closeSeen)
        {
            _closeSeen = true;
            if (UiWindow.IsOpen) _dismissed = false;
        }
        float fill = ask.Total > 0f ? FxMath.Clamp01((float)(left / ask.Total)) : 0f;
        int sec = Mathf.CeilToInt((float)left);
        bool can = CanShow();
        if (Open && !can) Shut();
        else if (!Open && can && !_dismissed) Show();
        if (Open) Refresh(sec, fill);
        KeepHud(sec, fill);
    }

    // 問いが済んだ (答えた・期限・戦いの終わり・試合の終わり)
    internal static void Drop(Ask ask)
    {
        if (ask == null || !ReferenceEquals(_ask, ask)) return;
        _ask = null;
        _dismissed = false;
        Shut();
        _hudLife?.Release();
        _hudLife = null;
        _btnLife = null;
        _line = null;
        Glow(null);
    }

    // 窓を出してよい場面: HUD がある 2D の画面で、ほかの画面 (会議・地図・本編の作業・別の窓) が開いていない
    private static bool CanShow()
    {
        var hud = Vanilla.Hud;
        if (!hud || !PlayerControl.LocalPlayer || Flight.Arena.Active) return false;
        if (MeetingHud.Instance || ExileController.Instance || Minigame.Instance) return false;
        var map = MapBehaviour.Instance;
        if (map && map.IsOpen) return false;
        return !UiWindow.IsOpen || UiWindow.Current == _w;
    }

    // 窓が閉じている間: 左下の札 (残り秒と目盛り) と、開き直すボタン
    private static void KeepHud(int sec, float fill)
    {
        if (_hudLife == null || _hudLife.IsDead)
        {
            if (!Vanilla.Hud) return;
            _hudLife = RoleState.Match.Child();
            _btnLife = null;
            _line = new HudReadout(_hudLife, null, FxMath.Rgba(0.75f, 0.2f, 0.25f, 1f));
        }
        _line?.Set(!Open, new Text(_ask.Plate).With("sec", sec), fill);
        if (Open)
        {
            _btnLife?.Release();
            _btnLife = null;
            Glow(null);
        }
        else
        {
            // 窓を閉じている間に死んだら、幽霊の HUD に作り直す
            bool ghost = !PortKit.Alive(PlayerControl.LocalPlayer);
            if (_btnLife != null && !_btnLife.IsDead && ghost == _btnGhost) return;
            _btnLife?.Release();
            _btnLife = _hudLife.Child();
            _btnGhost = ghost;
            var b = ModButton.Create(_btnLife, ButtonIcons.Get("abyss_sacrifice"), new Text("Offer.Open"), 0f, () => { Reopen(); return false; }, ghost: ghost);
            Glow(_seen ? null : b);
        }
    }

    private static void Reopen()
    {
        _dismissed = false;
        if (_ask != null && CanShow()) Show();
    }

    private static void Show()
    {
        if (Open || _ask == null) return;
        _w = UiWindow.Open("Offer", FxMath.V2(W, H), OnClosed, task: true);
        if (_w == null) return;
        _plateShown = null;
        _seen = true;
        Build(_w.Root.transform);
        MoveSpeed.Add("Offer", 0f, 9999f);
        var lp = PlayerControl.LocalPlayer;
        if (lp && lp.MyPhysics && lp.MyPhysics.body) lp.MyPhysics.body.velocity = Vector2.zero;
    }

    // こちらから閉じる (場面が変わった・答えた)。× ではないので、場面が戻れば開き直す
    private static void Shut()
    {
        if (!Open) return;
        _byCode = true;
        _w.Close();
        _byCode = false;
    }

    private static void OnClosed()
    {
        MoveSpeed.Remove("Offer");
        if (!_byCode && _ask != null) { _dismissed = true; _closeSeen = false; }
        _w = null;
        _plate = _body = null;
        _band = _needle = null;
        for (int i = 0; i < 2; i++) { _labels[i] = null; _btns[i] = null; }
    }

    private static void Press(bool yes)
    {
        var ask = _ask;
        if (ask == null) return;
        ask.Answer?.Invoke(yes); // 答えを受けた側が Drop を呼ぶ
        if (ReferenceEquals(_ask, ask)) Drop(ask);
    }

    // ---- 絵と字 ----

    private static Sprite Pic(string name) => ButtonIcons.Load(name, Ppu, FxMath.V2(0.5f, 0.5f));

    private static SpriteRenderer Put(string name, Transform parent, Sprite sp, Vector2 at, int order, float scale = 1f)
    {
        var go = Widget.Node(name, parent, 5);
        go.transform.localPosition = FxMath.V3(at.x, at.y, -order * 0.01f);
        go.transform.localScale = FxMath.V3(scale, scale, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.sortingOrder = order;
        return sr;
    }

    private static void Build(Transform t)
    {
        var zero = FxMath.V2(0f, 0f);
        Put("Bg", t, Pic("casket_offer"), zero, 1);
        Put("Frame", t, Pic("casket_frame"), zero, 30);
        var g = FxMath.V2(0f, GaugeY);
        Put("Gauge", t, Pic("casket_gauge"), g, 20, 0.72f);
        _band = Put("Band", t, Pic("casket_band"), g, 21);
        _needle = Put("Needle", t, Pic("casket_needle"), g, 23, 0.72f);
        var hud = Vanilla.Hud;
        var src = hud && hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (src)
        {
            _plate = Flight.FlightHud.Label(src, t, FxMath.V3(0f, PlateY, -0.4f), 4.1f, 0.3f, 1.5f, TextAlignmentOptions.Center);
            _plate.sortingOrder = 40;
            _plate.outlineWidth = 0f;
            _plate.fontStyle = FontStyles.Normal;
            _plate.enableAutoSizing = true; // 枠の窓に収まる大きさまで縮める (言語で長さが違う)
            _plate.fontSizeMin = 0.7f;
            _plate.fontSizeMax = 1.5f;
            _plate.color = Pale;
            _body = Flight.FlightHud.Label(src, t, FxMath.V3(0f, BodyY, -0.4f), BodyW, BodyH, 1.25f, TextAlignmentOptions.Center);
            _body.sortingOrder = 40;
            _body.enableWordWrapping = true;
            _body.fontSize = BodySize;
            _body.fontStyle = FontStyles.Normal;
            _body.color = FxMath.Rgba(0.95f, 0.92f, 0.86f, 1f);
            _body.outlineWidth = 0.25f;
            _body.text = new Text(_ask.Body);
        }
        for (int i = 0; i < 2; i++)
        {
            bool yes = i == 0;
            var at = FxMath.V2(yes ? -BtnX : BtnX, BtnY);
            var sr = Put(yes ? "Yes" : "No", t, Pic("casket_obtn"), at, 24);
            _btns[i] = sr;
            sr.gameObject.AddComponent<BoxCollider2D>().size = FxMath.V2(BtnW, BtnH);
            var pb = sr.gameObject.AddComponent<PassiveButton>();
            pb.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            pb.OnMouseOver = new UnityEvent();
            pb.OnMouseOut = new UnityEvent();
            if (UiAssets.ClickSound) pb.ClickSound = UiAssets.ClickSound;
            pb.OnClick.AddListener(Acts[i, 0]);
            pb.OnMouseOver.AddListener(Acts[i, 1]);
            pb.OnMouseOut.AddListener(Acts[i, 2]);
            if (!src) continue;
            var lb = Flight.FlightHud.Label(src, sr.transform, FxMath.V3(0f, 0f, -0.05f), BtnW * 0.86f, BtnH * 0.6f, 1.5f, TextAlignmentOptions.Center);
            lb.sortingOrder = 41;
            lb.outlineWidth = 0f;
            lb.enableAutoSizing = true;
            lb.fontSizeMin = 0.8f;
            lb.fontSizeMax = 1.5f;
            lb.color = yes ? YesCol : NoCol;
            lb.text = new Text(yes ? _ask.Yes : _ask.No);
            _labels[i] = lb;
        }
    }

    // ボタンの押下・当てた・外れた (開くたびに作らず、1 回だけ作って使い回す)
    private static UnityAction[,] _acts;
    private static UnityAction[,] Acts => _acts ??= new UnityAction[,]
    {
        { (UnityAction)(() => Press(true)), (UnityAction)(() => Hover(0, true)), (UnityAction)(() => Hover(0, false)) },
        { (UnityAction)(() => Press(false)), (UnityAction)(() => Hover(1, true)), (UnityAction)(() => Hover(1, false)) },
    };

    private static void Hover(int i, bool on)
    {
        var sr = _btns[i];
        if (!sr) return;
        float s = on ? 1.05f : 1f;
        sr.transform.localScale = FxMath.V3(s, s, 1f);
        var lb = _labels[i];
        if (lb) lb.color = on ? Color.white : i == 0 ? YesCol : NoCol;
        if (on && UiAssets.HoverSound && SoundManager.Instance) SoundManager.Instance.PlaySound(UiAssets.HoverSound, false, 1f, null);
    }

    // 残り時間: 象牙の帯が右から縮み、針がその端に付いていく
    private static void Refresh(int sec, float fill)
    {
        if (_plate)
        {
            string s = new Text(_ask.Plate).With("sec", sec);
            if (s != _plateShown) { _plateShown = s; _plate.text = s; }
        }
        if (!_band) return;
        float x0 = -GaugeW * 0.465f, span = GaugeW * 0.93f, w = span * fill;
        _band.transform.localPosition = FxMath.V3(x0 + w * 0.5f, GaugeY, -0.21f);
        _band.transform.localScale = FxMath.V3(FxMath.Max(w, 0.001f) / (185f / Ppu), 0.72f, 1f);
        _needle.transform.localPosition = FxMath.V3(x0 + w, GaugeY, -0.23f);
    }

    // 問いかけの合図: おりんと、自分の画面だけの青白い一瞬の光
    private static void Call(float volume)
    {
        Hearing.Self("rite_orin", volume);
        PortKit.Flash(FxMath.Rgba(0.78f, 0.86f, 1f, 0.32f), 1.1f);
    }

    // 「答える」の後ろに敷く光 (ボタンの絵の子・絵より奥)。b = null で知らせをやめる
    private static void Glow(ModButton b)
    {
        _glow = _core = null;
        _icon = null;
        var g = b?.Graphic;
        if (!g) return;
        if (!_soft) _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpOfferGlow");
        _icon = g.transform;
        _iconScale = _icon.localScale;
        _glow = Layer(g, "MrpOfferShade", 0.02f, 2);
        _core = Layer(g, "MrpOfferGlow", 0.01f, 1);
    }

    private static SpriteRenderer Layer(SpriteRenderer g, string name, float z, int below)
    {
        var go = Widget.Node(name, g.transform, g.gameObject.layer);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        go.transform.localScale = FxMath.V3(0f, 0f, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = _soft;
        sr.sortingOrder = g.sortingOrder - below;
        sr.color = FxMath.Rgba(0f, 0f, 0f, 0f);
        return sr;
    }

    // 毎フレーム: 光を脈打たせる (知らせている間だけ) と、確かめ用の問いの残り秒
    internal static void Tick()
    {
        if (_glow)
        {
            float k = 0.5f + 0.5f * FxMath.Sin(Time.time * 4.4f);
            _glow.color = FxMath.Rgba(0.32f, 0.02f, 0.05f, 0.45f + 0.4f * k);
            float s = ShadeScale * (0.9f + 0.2f * k);
            _glow.transform.localScale = FxMath.V3(s, s, 1f);
            _core.color = FxMath.Rgba(0.86f, 0.93f, 1f, 0.25f + 0.7f * k);
            s = CoreScale * (0.85f + 0.3f * k);
            _core.transform.localScale = FxMath.V3(s, s, 1f);
            if (_icon) _icon.localScale = _iconScale * (1f + 0.08f * k);
        }
        TickTest();
    }

    private const float ShadeScale = 4.2f, CoreScale = 2.6f;

    // 確かめ用: 戦いの外で窓だけを出す (kind = kin | pledge・答えは記録だけ)
    private static Ask _test;
    private static double _testEnds;
    internal static string TestLast = "-";

    internal static void TestStart(string kind, float sec)
    {
        bool kin = kind != "pledge";
        _test = new Ask
        {
            AutoOpen = kin,
            Plate = kin ? "Kin.OfferLine" : "Pledge.OfferLine", Body = kin ? "Kin.Offer" : "Pledge.Offer",
            Yes = kin ? "Kin.Accept" : "Pledge.Side", No = kin ? "Kin.Decline" : "Pledge.Own", Total = sec,
        };
        var mine = _test;
        _test.Answer = yes => { TestLast = yes ? "yes" : "no"; Drop(mine); if (ReferenceEquals(_test, mine)) _test = null; };
        _testEnds = Flight.FlightWire.Mono() + sec;
        TestLast = "asked";
    }

    // 試しの問いの残り秒を進める (試しの問いが無い時は何もしない)
    private static int _testCheck;

    private static void TickTest()
    {
        if (_test == null || ++_testCheck < 6) return;
        _testCheck = 0;
        double left = _testEnds - Flight.FlightWire.Mono();
        if (left <= 0 || !PlayerControl.LocalPlayer) { TestLast = "timeout"; Drop(_test); _test = null; return; }
        Keep(_test, left);
    }

    internal static void TestStop()
    {
        if (_test == null) return;
        Drop(_test);
        _test = null;
    }

    internal static bool DebugPress(bool yes)
    {
        if (!Open) return false;
        Press(yes);
        return true;
    }

    internal static void DebugClose() { if (Open) _w.Close(); }

    internal static bool DebugReopen()
    {
        if (_ask == null || Open) return false;
        Reopen();
        return Open;
    }

    internal static string Stat() => $"ask={(_ask != null ? _ask.Plate : "-")} open={Open} dismissed={_dismissed} hud={(_hudLife != null && !_hudLife.IsDead)} test={TestLast}";
}
