using System;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// 化物との戦い (本番と練習戦) の 3D の間の画面。シューティングの定石の並びに、計器の細い線を少し混ぜる:
//   上の真ん中 = 残り時間 (大きく) と相手の耐久の棒 (席の人には出さず、本編のタスクの棒の場所に出す = FlightHijack)・下の真ん中 = 自分の耐久の棒・
//   下 = 入ってから少しの間だけ操作の案内・化物の人には見え方を替えた時の名前 (相手の船の印と画面の外の矢印は Arena が 3D の中に出す)。
// 2D のタスク一覧の行 (TaskNotice の「残り・船体・化物」) は 3D の間は出さない (Battle / Spar の TickReadout)。
// 部品は HudManager の子なので、場面が替わると壊れ、次に要る時に作り直す (_top が null に見える)。
internal static class FlightHud
{
    private const float HintSec = 20f, GoalSec = 6f, ViewSec = 3f, ViewFirstSec = 10f;
    private static float _viewSec = ViewSec;
    private static int _viewKey = -1;
    private static float _hintAt;
    private static bool _gripHint;
    private static float _stationsAt;
    private const float TopW = 5.2f, TopH = 0.15f, LowW = 3.6f, LowH = 0.11f;
    private static readonly Color AbyssCol = new(0.86f, 0.22f, 0.32f), HullCol = new(0.45f, 0.95f, 0.75f), Rim = new(1f, 1f, 1f, 0.35f);

    private static GameObject _top, _low, _mid, _topBar;
    private static TextMeshPro _stations;
    private static string _stationsShown;
    private static TextMeshPro _timer, _goal, _topLabel, _topPct, _lowLabel, _lowPct, _hint, _view;
    private static SpriteRenderer _topFill, _lowFill;
    private static Sprite _white;
    private static float _enteredAt = -1f;
    private static bool _shown, _asAbyss;
    private static int _sec = -1, _topK = -1, _lowK = -1;

    // 毎フレーム (Arena.Tick の後)。戦いの 3D に入っていなければ隠す
    internal static void Tick()
    {
        bool fight = Arena.Active && (Spar.On ? !MeetingHud.Instance : BattleMeeting.Keeps3D);
        if (!fight)
        {
            if (_shown) Show(false);
            _enteredAt = -1f;
            // 戦いの間に 2D にいる人 (化物の本人と、映像の間は除く) は、タスクの棒だけを乗っ取られた形に
            bool bar = Battle.Active && !Battle.LocalIsAbyss && !Arena.Active && !FilmKit.On;
            FlightHijack.Tick(bar ? FlightHijack.BarOnly : FlightHijack.Off, Time.time);
            return;
        }
        bool abyss = (Spar.On && !Spar.Pilot) || Battle.LocalIsAbyss;
        FlightHijack.Tick(abyss ? FlightHijack.Off : FlightHijack.Seat, Time.time);
        // 残り時間などの字は設定画面より手前に描かれるので、開いている間は隠す
        if (FlightGear.MenuOpen) { if (_shown) Show(false); return; }
        if (!_top && !Build()) return;
        if (!_shown || abyss != _asAbyss)
        {
            _asAbyss = abyss;
            _enteredAt = _hintAt = Time.time;
            // 入ってすぐは、今の見え方と切り替え方を長めに見せる
            if (abyss) { Arena.MonsterViewShownAt = Time.time; _viewSec = ViewFirstSec; _viewKey = -1; }
            _gripHint = false;
            _sec = _topK = _lowK = -1;
            _goal.text = new Text(abyss ? "Battle.Hud.GoalAbyss" : "Battle.Hud.GoalSeat");
            _hint.text = new Text(Hint(abyss ? (Bloom.Usable ? "Battle.Hud.HintAbyssBloom" : "Battle.Hud.HintAbyss") : "Battle.Hud.HintSeat"));
            FitHint();
            _topLabel.text = new Text(abyss ? "Battle.Hud.Hull" : "Battle.Hud.Monster");
            _lowLabel.text = new Text(abyss ? "Battle.Hud.Monster" : "Battle.Hud.Hull");
            _topFill.color = abyss ? HullCol : AbyssCol;
            _lowFill.color = abyss ? AbyssCol : HullCol;
            Show(true);
            // 席の人には化物の耐久を本編のタスクの棒の場所に出すので、上の棒は化物の人の画面だけ
            if (_topBar.activeSelf != abyss) _topBar.SetActive(abyss);
        }

        float left = Spar.On ? Spar.Left : Battle.Left;
        float hull = (Spar.On ? Spar.HullHp : Battle.HullHp) / Mathf.Max(Battle.HullMax, 1f);
        float mon = (Spar.On ? Spar.MonsterHp : Battle.MonsterHp) / Mathf.Max(Battle.MonsterMax, 1f);
        int sec = Mathf.CeilToInt(left);
        if (sec != _sec)
        {
            _sec = sec;
            _timer.text = $"{sec / 60}:{sec % 60:00}";
            _timer.color = sec <= 10 ? new Color(1f, 0.35f, 0.3f) : Color.white;
        }
        if (abyss) SetBar(_topFill, _topPct, TopW, TopH, hull, ref _topK);
        SetBar(_lowFill, _lowPct, LowW, LowH, abyss ? mon : hull, ref _lowK);

        // 船の受け持ちの調子 (本番の戦いの席の人だけ)
        bool st = !abyss && Battle.Active && !CabinView.Back;
        if (_stations.gameObject.activeSelf != st) _stations.gameObject.SetActive(st);
        if (st && Time.time >= _stationsAt)
        {
            _stationsAt = Time.time + 0.2f;
            string line = BattleStations.Line();
            if (line != _stationsShown) { _stationsShown = line; _stations.text = line; }
        }

        float t = Time.time - _enteredAt;
        SetAlpha(_goal, Fade(t, GoalSec));
        // 最終形態に入ると攻撃のボタンの中身が変わるので、案内を出し直す
        if (abyss && CityGrip.Usable != _gripHint)
        {
            _gripHint = CityGrip.Usable;
            _hint.text = new Text(Hint(_gripHint ? "Battle.Hud.HintAbyssGrip" : Bloom.Usable ? "Battle.Hud.HintAbyssBloom" : "Battle.Hud.HintAbyss"));
            // 最終形態に入った知らせ (左下の札) と重ならないよう、少し後から出す
            _hintAt = Time.time + (_gripHint ? 7f : 0f);
        }
        SetAlpha(_hint, Fade(Time.time - _hintAt, HintSec));
        float tv = Time.time - Arena.MonsterViewShownAt;
        if (abyss && tv < _viewSec)
        {
            // 字を作るのは見え方が変わった時だけ (操作の形でも言葉が変わる)
            int vk = Arena.MonsterView + (FlightTouch.Wanted ? 2 : 0);
            if (vk != _viewKey) { _viewKey = vk; _view.text = new Text(Hint(Arena.MonsterView == 1 ? "Battle.Hud.ViewEye" : "Battle.Hud.ViewTurret")); }
        }
        else _viewSec = ViewSec;
        SetAlpha(_view, abyss ? Fade(tv, _viewSec) : 0f);
    }

    // スマホでは右下にボタンの扇があるので、案内はその左の空いた所に収めて折り返す (下の行に揃えて上へ伸ばす)
    private static void FitHint()
    {
        var cam = Vanilla.Hud ? Vanilla.Hud.UICamera : null;
        var rt = _hint.rectTransform;
        if (!FlightTouch.Wanted || !cam)
        {
            rt.sizeDelta = new Vector2(9f, 0.32f);
            _hint.enableWordWrapping = false;
            _hint.alignment = TextAlignmentOptions.Center;
            _hint.transform.localPosition = new Vector3(0f, 0.5f, 0f);
            return;
        }
        float w = cam.orthographicSize * cam.aspect;
        float left = -w + 0.4f, right = w - 3.6f;
        rt.sizeDelta = new Vector2(right - left, 0.32f);
        _hint.enableWordWrapping = true;
        _hint.alignment = TextAlignmentOptions.Bottom;
        _hint.transform.localPosition = new Vector3((left + right) / 2f, 0.5f, 0f);
    }

    // スマホの操作が出ている端末では、ボタンの名前で書いた案内にする
    private static string Hint(string key) => FlightTouch.Wanted ? key + "Touch" : key;

    private static float Fade(float t, float span) => t < 0f ? 0f : t < span - 1f ? 1f : Mathf.Clamp01(span - t);

    private static void SetAlpha(TextMeshPro tmp, float a)
    {
        bool on = a > 0.01f;
        if (tmp.gameObject.activeSelf != on) tmp.gameObject.SetActive(on);
        if (on && Mathf.Abs(tmp.alpha - a) > 0.01f) tmp.alpha = a;
    }

    private static void SetBar(SpriteRenderer fill, TextMeshPro pct, float w, float h, float f, ref int shown)
    {
        f = Mathf.Clamp01(f);
        int k = Mathf.CeilToInt(f * 100f);
        if (k == shown) return;
        shown = k;
        fill.transform.localScale = new Vector3(Mathf.Max(w * f, 0.001f), h, 1f);
        fill.transform.localPosition = new Vector3(-w / 2f + w * f / 2f, fill.transform.localPosition.y, -0.1f);
        pct.text = k + "%";
    }

    private static void Show(bool on)
    {
        _shown = on;
        if (_top) _top.SetActive(on);
        if (_low) _low.SetActive(on);
        if (_mid) _mid.SetActive(on);
    }

    // 3D の間の画面の上 (残り時間の下) に出す 1 行。使い手が親ごと壊す
    internal static TextMeshPro TopCaption(string name)
    {
        var hud = Vanilla.Hud;
        var src = hud && hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (!src) return null;
        var root = FxRoot.NewHud(name, 5);
        if (!root) return null;
        var cam = hud.UICamera;
        root.transform.localPosition = new Vector3(0f, (cam ? cam.orthographicSize : 3f) - 1.05f, -520f);
        var t = Label(src, root.transform, Vector3.zero, 8f, 0.4f, 2f, TextAlignmentOptions.Center);
        t.sortingOrder = 32600;
        return t;
    }

    // 3D の間の画面の右下に出す 1 行 (映像を飛ばす案内など)。使い手が壊す
    internal static TextMeshPro Caption(string name)
    {
        var hud = Vanilla.Hud;
        var src = hud && hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (!src) return null;
        var root = FxRoot.NewHud(name, 5);
        if (!root) return null;
        var cam = hud.UICamera;
        float h = cam ? cam.orthographicSize : 3f, w = h * (cam ? cam.aspect : 1.78f);
        root.transform.localPosition = new Vector3(w - 3.2f, -h + 0.28f, -520f);
        var t = Label(src, root.transform, Vector3.zero, 6f, 0.4f, 1.5f, TextAlignmentOptions.Right);
        t.color = new Color(1f, 1f, 1f, 0.75f);
        t.sortingOrder = 32600; // 全画面の絵 (32000) より手前
        return t;
    }

    private static bool Build()
    {
        var hud = Vanilla.Hud;
        var src = hud && hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (!hud || !src) return false;
        _white ??= FxSprites.Rect(4, 4, (_, _) => 1f, "MrpFlightHudWhite");

        _top = Root("MrpFlightHudTop", AspectPosition.EdgeAlignments.Top, new Vector3(0f, 0.42f, -20f));
        _timer = Label(src, _top.transform, new Vector3(0f, 0f, 0f), 5f, 0.6f, 2.6f, TextAlignmentOptions.Center);
        _goal = Label(src, _top.transform, new Vector3(0f, -0.82f, 0f), 6f, 0.3f, 1.3f, TextAlignmentOptions.Center);
        _topBar = new GameObject("Bar") { layer = 5 };
        _topBar.transform.SetParent(_top.transform, false);
        _topFill = BarSet(_topBar.transform, -0.45f, TopW, TopH);
        _topLabel = Label(src, _topBar.transform, new Vector3(-TopW / 2f - 0.55f, -0.45f, 0f), 1f, 0.3f, 1.2f, TextAlignmentOptions.Right);
        _topPct = Label(src, _topBar.transform, new Vector3(TopW / 2f + 0.45f, -0.45f, 0f), 0.8f, 0.3f, 1.2f, TextAlignmentOptions.Left);

        _low = Root("MrpFlightHudLow", AspectPosition.EdgeAlignments.Bottom, new Vector3(0f, 0.45f, -20f));
        _lowFill = BarSet(_low.transform, 0f, LowW, LowH);
        _lowLabel = Label(src, _low.transform, new Vector3(-LowW / 2f - 0.5f, 0f, 0f), 1f, 0.28f, 1.1f, TextAlignmentOptions.Right);
        _lowPct = Label(src, _low.transform, new Vector3(LowW / 2f + 0.42f, 0f, 0f), 0.8f, 0.28f, 1.1f, TextAlignmentOptions.Left);
        _stations = Label(src, _low.transform, new Vector3(0f, 0.22f, 0f), 6f, 0.28f, 1.15f, TextAlignmentOptions.Center);
        _stationsShown = null;
        _hint = Label(src, _low.transform, new Vector3(0f, 0.5f, 0f), 9f, 0.32f, 1.4f, TextAlignmentOptions.Center);

        _mid = Root("MrpFlightHudMid", AspectPosition.EdgeAlignments.Center, new Vector3(0f, 0f, -20f));
        _view = Label(src, _mid.transform, new Vector3(0f, 1.3f, 0f), 4f, 0.4f, 1.8f, TextAlignmentOptions.Center);
        Show(false);
        return true;
    }

    private static GameObject Root(string name, AspectPosition.EdgeAlignments al, Vector3 edge)
    {
        var go = FxRoot.NewHud(name, 5);
        var ap = go.AddComponent<AspectPosition>();
        ap.Alignment = al;
        ap.DistanceFromEdge = edge;
        ap.AdjustPosition();
        return go;
    }

    // 棒: 暗い地・細い縁 (計器の線)・中身。中身を返す (左端から伸ばす)
    private static SpriteRenderer BarSet(Transform parent, float y, float w, float h)
    {
        Part(parent, "Rim", new Vector3(0f, y, 0.02f), new Vector3(w + 0.05f, h + 0.05f, 1f), Rim);
        Part(parent, "Back", new Vector3(0f, y, 0.01f), new Vector3(w, h, 1f), new Color(0.05f, 0.05f, 0.08f, 0.85f));
        var fill = Part(parent, "Fill", new Vector3(0f, y, -0.1f), new Vector3(w, h, 1f), Color.white);
        // 4 分の 1 ごとの目盛り (計器らしさ・残りの量を読みやすく)
        for (int i = 1; i < 4; i++) Part(parent, "Tick", new Vector3(-w / 2f + w * i / 4f, y, -0.15f), new Vector3(0.02f, h, 1f), new Color(0f, 0f, 0f, 0.6f));
        return fill;
    }

    private static SpriteRenderer Part(Transform parent, string name, Vector3 pos, Vector3 scale, Color col)
    {
        var go = new GameObject(name) { layer = 5 };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = _white;
        sr.color = col;
        return sr;
    }

    // 本編のタスクの字を写して字だけにする (HudReadout と同じ作り)
    internal static TextMeshPro Label(TextMeshPro src, Transform parent, Vector3 pos, float w, float h, float size, TextAlignmentOptions align)
    {
        var go = Object.Instantiate(src.gameObject, parent);
        go.name = "Text";
        go.layer = 5;
        go.SetActive(true);
        for (int i = go.transform.childCount - 1; i >= 0; i--) Object.Destroy(go.transform.GetChild(i).gameObject);
        foreach (var comp in go.GetComponents<Component>())
            if (!comp.TryCast<Transform>() && !comp.TryCast<TextMeshPro>() && !comp.TryCast<Renderer>() && !comp.TryCast<MeshFilter>()) Object.Destroy(comp);
        go.transform.localPosition = pos;
        go.transform.localScale = Vector3.one;
        var tmp = go.GetComponent<TextMeshPro>();
        tmp.rectTransform.sizeDelta = new Vector2(w, h);
        tmp.enableAutoSizing = false;
        tmp.fontSize = size;
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.margin = default;
        tmp.fontStyle = FontStyles.Bold;
        tmp.alignment = align;
        tmp.color = Color.white;
        tmp.outlineWidth = 0.2f;
        tmp.outlineColor = new Color32(0, 0, 0, 220);
        tmp.text = "";
        return tmp;
    }
}
