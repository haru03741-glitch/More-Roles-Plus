using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Flight;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Menu;

// 本編の設定画面 (歯車) の「一般・グラフィック・データ」の並びに足す「3D の画質」のタブ。この端末だけに効く。
// 部品は本編のタブ・解像度のスライダー・ON/OFF のボタン・見出しを写し、字の書き方も本編の「名前: 値」に合わせる。
// タイトル・ロビー・試合中・3D の操縦中のどこで歯車を開いても、同じ場所に出る
internal static class QualityTab
{
    private const int Stops = FlightQuality.Levels + 1; // 0 = 自動
    private const float TabsW = 5.1f;                   // タブの並びに使える幅 (設定の窓の内側)
    private const float RowFont = 1.45f;               // 「チャット検閲」などの長い字と同じくらい
    private const float LeftX = -1.35f, RightX = 1.28f; // 「一般」のタブの 2 列と同じ
    private static readonly Color OnColor = new(0f, 1f, 0.16470589f, 1f); // 本編のボタンの ON の緑

    private sealed class Row
    {
        public Text Label;
        public Func<string> Value;
        public Action Click;
        public Func<bool> Visible, Lit;
        public bool Wide;
        public float X, Y;
        public PassiveButton Button;
        public SpriteRenderer Back;
        public ButtonRolloverHandler Roll;
        public TextMeshPro Tmp;
        public UnityAction Press; // 1 回だけ作って使い回す
    }

    private static readonly Row[] Rows =
    {
        new() { Label = new Text("FlightQuality.Target"), Value = FlightQuality.TargetLabel, Click = FlightQuality.NextTarget, Visible = () => FlightQuality.Auto, Wide = true, Y = 0.64f },
        new() { Label = new Text("FlightQuality.Resolution"), Value = FlightQuality.ResLabel, Click = FlightQuality.NextRes, X = LeftX, Y = -0.36f },
        new() { Label = new Text("FlightQuality.Edge"), Value = FlightQuality.EdgeLabel, Click = FlightQuality.NextEdge, X = RightX, Y = -0.36f },
        new() { Label = new Text("FlightQuality.Particles"), Value = FlightQuality.FxLabel, Click = FlightQuality.NextFx, X = LeftX, Y = -0.86f },
        new() { Label = new Text("FlightQuality.Detail"), Value = FlightQuality.DetailLabel, Click = FlightQuality.NextDetail, X = RightX, Y = -0.86f },
        new() { Label = new Text("FlightQuality.Outer"), Value = FlightQuality.OuterLabel, Click = FlightQuality.NextOuter, X = LeftX, Y = -1.36f },
        new()
        {
            Label = new Text("FlightQuality.MotionBlur"), X = RightX, Y = -1.36f,
            Value = () => TranslationController.Instance.GetString(FlightQuality.MotionBlur.Value ? StringNames.SettingsOn : StringNames.SettingsOff),
            Click = () => FlightQuality.MotionBlur.Value = !FlightQuality.MotionBlur.Value,
            Lit = () => FlightQuality.MotionBlur.Value,
        },
    };

    private static OptionsMenuBehaviour _menu;
    private static GameObject _content;
    private static TabGroup _tab;
    private static int _index;
    private static SlideBar _bar;
    private static TextMeshPro _level;
    private static bool _moving; // つまみをこちらで置いている間 (置いた知らせを、動かされた物と取り違えない)
    private static UnityAction _open, _slide;

    internal static void Build(OptionsMenuBehaviour menu)
    {
        if (_content || menu.Tabs == null || menu.Tabs.Length == 0) return;
        ResolutionSlider res = null;
        TabGroup proto = null;
        foreach (var t in menu.Tabs)
        {
            if (!t || !t.Content) continue;
            var r = t.Content.GetComponent<ResolutionSlider>();
            if (!proto || r) proto = t;
            if (r) res = r;
        }
        var wide = res && res.VSync ? res.VSync : menu.DisableMouseMovement;
        var half = menu.CensorChatButton ? menu.CensorChatButton : menu.DisableMouseMovement;
        var bar = res && res.slider ? res.slider : menu.SoundSlider;
        if (!proto || !wide || !half || !bar) return;

        _menu = menu;
        _content = new GameObject("MrpQualityTab") { layer = proto.Content.layer };
        _content.transform.SetParent(proto.Content.transform.parent, false);
        _content.transform.localPosition = proto.Content.transform.localPosition;
        _content.SetActive(false);

        BuildSlider(bar);
        foreach (var row in Rows)
        {
            row.Button = ClientOptions.MakeButton(row.Wide ? wide : half, _content.transform, "MrpQ" + row.Label.Key, "", out row.Back, out row.Roll);
            row.Button.gameObject.SetActive(true);
            row.Button.transform.localScale = Vector3.one;
            row.Button.transform.localPosition = new Vector3(row.X, row.Y, -1f);
            row.Tmp = row.Button.GetComponentInChildren<TextMeshPro>(true);
            OneLine(row.Tmp, row.Wide ? 2.8f : 2.26f);
            var self = row;
            ClientOptions.SetClick(row.Button, row.Press ??= (UnityAction)(() => Press(self)));
        }
        // 見出しは「一般」のタブの「音声」を写す
        var head = menu.SoundSlider ? menu.SoundSlider.transform.parent.Find("SoundText_TMP") : null;
        if (head)
        {
            var h = Object.Instantiate(head.gameObject, _content.transform).GetComponent<TextMeshPro>();
            Plain(h, new Text("FlightQuality.More"));
            h.name = "MrpQHead";
            h.transform.localPosition = new Vector3(head.localPosition.x, 0.12f, head.localPosition.z);
        }

        _tab = Object.Instantiate(proto, proto.transform.parent);
        _tab.name = "MrpQualityButton";
        _tab.Content = _content;
        Plain(_tab.GetComponentInChildren<TextMeshPro>(true), new Text("FlightQuality.Tab"));
        ClientOptions.SetClick(_tab.GetComponent<PassiveButton>(), _open ??= (UnityAction)Show);
        _index = menu.Tabs.Length;
        var tabs = new Il2CppReferenceArray<TabGroup>((long)(_index + 1));
        for (int i = 0; i < _index; i++) tabs[i] = menu.Tabs[i];
        tabs[_index] = _tab;
        menu.Tabs = tabs;
        _tab.Close();
        Arrange();
    }

    private static void BuildSlider(SlideBar proto)
    {
        _bar = Object.Instantiate(proto, _content.transform);
        _bar.name = "MrpQLevel";
        _bar.gameObject.SetActive(true);
        _bar.transform.localPosition = new Vector3(proto.transform.localPosition.x, 1.53f, 1f);
        _bar.OnValueChange = new UnityEvent();
        _bar.OnValueChange.AddListener(_slide ??= (UnityAction)Slid);
        TextMeshPro name = null;
        _level = null;
        foreach (var t in _bar.GetComponentsInChildren<TextMeshPro>(true))
            if (t.name == "ResolutionText_TMP") _level = t;
            else if (!name) name = t;
        if (!name) return;
        Plain(name, new Text("FlightQuality.Level"));
        if (_level) return;
        // 解像度の欄が無い端末: 名前の字を写して、今の値をスライダーの下に出す
        _level = Object.Instantiate(name, _bar.transform);
        _level.alignment = TextAlignmentOptions.Center;
        _level.transform.localPosition = new Vector3(-_bar.transform.localPosition.x, -0.378f, -1f);
    }

    // 本編の字の欄は短い字に合わせて狭いので、ボタンの幅まで広げて 1 行に収める
    private static void OneLine(TextMeshPro t, float width)
    {
        if (!t) return;
        t.enableWordWrapping = false;
        t.enableAutoSizing = true;
        t.fontSizeMax = RowFont;
        t.fontSizeMin = 0.8f;
        t.rectTransform.sizeDelta = new Vector2(width / Math.Max(t.transform.localScale.x, 0.01f), t.rectTransform.sizeDelta.y);
    }

    private static void Plain(TextMeshPro t, string text)
    {
        if (!t) return;
        var tr = t.GetComponent<TextTranslatorTMP>();
        if (tr) Object.Destroy(tr);
        t.text = text;
    }

    // 出ているタブだけを、窓の幅の中へ等間隔に並べ直す (試合中は出ないタブがある)
    internal static void Arrange()
    {
        if (!_menu || !_tab) return;
        int n = 0;
        foreach (var t in _menu.Tabs) if (t && t.gameObject.activeSelf) n++;
        var row = _tab.transform.parent;
        float w = _tab.Button && _tab.Button.drawMode != SpriteDrawMode.Simple ? _tab.Button.size.x : 1.5f;
        float step = Math.Min(1.7f, (TabsW / Math.Max(row.localScale.x, 0.01f) - w) / Math.Max(n - 1, 1));
        int k = 0;
        foreach (var t in _menu.Tabs)
        {
            if (!t || !t.gameObject.activeSelf) continue;
            var p = t.transform.localPosition;
            t.transform.localPosition = new Vector3((k++ - (n - 1) / 2f) * step, p.y, p.z);
        }
    }

    internal static void Show()
    {
        if (!_menu || !_content) return;
        _menu.OpenTabGroup(_index);
        Paint();
    }

    private static void Press(Row row)
    {
        row.Click();
        Paint();
    }

    // つまみは 自動・とても低い〜とても高い の 6 か所で止まる
    private static void Slid()
    {
        if (_moving || !_bar) return;
        int v = Math.Clamp((int)MathF.Round(_bar.Value * (Stops - 1)), 0, Stops - 1);
        if (v != FlightQuality.LevelIndex) FlightQuality.SetLevel(v);
        Paint();
    }

    private static void Paint()
    {
        if (!_content) return;
        if (_bar)
        {
            _moving = true;
            try { _bar.SetValue(FlightQuality.LevelIndex / (float)(Stops - 1)); }
            finally { _moving = false; }
        }
        if (_level) _level.text = FlightQuality.LevelLabel();
        foreach (var row in Rows)
        {
            if (!row.Button) continue;
            bool show = row.Visible == null || row.Visible();
            row.Button.gameObject.SetActive(show);
            if (!show) continue;
            var c = row.Lit != null && row.Lit() ? OnColor : Color.white;
            if (row.Back) row.Back.color = c;
            if (row.Roll) row.Roll.ChangeOutColor(c);
            if (row.Tmp) row.Tmp.text = $"{row.Label}: {row.Value()}";
        }
    }

    // 確認用: open = タブを開く / slide <0〜1> = つまみを動かす / press <番号> = ボタンを押す
    internal static string Command(string args)
    {
        var a = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!_tab) return "ERR qtab not built";
        if (a.Length > 0 && a[0] == "open") _tab.GetComponent<PassiveButton>().OnClick.Invoke();
        else if (a.Length > 1 && a[0] == "slide" && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v))
        {
            _bar.SetValue(v);
            _bar.OnValueChange.Invoke();
        }
        else if (a.Length > 1 && a[0] == "press" && int.TryParse(a[1], out int i) && i >= 0 && i < Rows.Length && Rows[i].Button) Rows[i].Button.OnClick.Invoke();
        var parts = new List<string>();
        foreach (var r in Rows) parts.Add(r.Tmp ? $"{(r.Button.gameObject.activeSelf ? "" : "(off)")}{r.Tmp.text}" : "-");
        return $"OK qtab shown={(_content && _content.activeInHierarchy ? 1 : 0)} dot={_bar.Value:0.00} level={(_level ? _level.text : "-")} | {string.Join(" | ", parts)}";
    }
}
