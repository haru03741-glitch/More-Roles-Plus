using System;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// 化物との戦い (本番と練習戦) の 3D の間の画面。シューティングの定石の並びに、計器の細い線を少し混ぜる:
//   上の真ん中 = 残り時間 (大きく) と相手の耐久の棒 (席の人には出さず、本編のタスクの棒の場所に出す = FlightHijack)・下の真ん中 = 自分の耐久の棒・
//   下 = 入ってから少しの間だけ操作の案内・化物の人には画面の外にいる席の船への矢印と、見え方を替えた時の名前。
// 2D の札 (HudReadout の「残り・船体・化物」) は 3D の間は出さない (Battle / Spar の TickReadout)。
// 部品は HudManager の子なので、場面が替わると壊れ、次に要る時に作り直す (_top が null に見える)。
internal static class FlightHud
{
    private const float HintSec = 20f, GoalSec = 6f, ViewSec = 2f;
    private const float TopW = 5.2f, TopH = 0.15f, LowW = 3.6f, LowH = 0.11f;
    private static readonly Color AbyssCol = new(0.86f, 0.22f, 0.32f), HullCol = new(0.45f, 0.95f, 0.75f), Rim = new(1f, 1f, 1f, 0.35f);

    private static GameObject _top, _low, _mid, _topBar;
    private static TextMeshPro _timer, _goal, _topLabel, _topPct, _lowLabel, _lowPct, _hint, _view, _arrow;
    private static SpriteRenderer _topFill, _lowFill;
    private static Sprite _white;
    private static float _enteredAt = -1f;
    private static bool _shown, _asAbyss;
    private static int _sec = -1, _topK = -1, _lowK = -1;

    // 毎フレーム (Arena.Tick の後)。戦いの 3D に入っていなければ隠す
    internal static void Tick()
    {
        bool fight = Arena.Active && (Spar.On || Battle.LocalIsAbyss || Battle.LocalSeated) && !MeetingHud.Instance;
        if (!fight)
        {
            if (_shown) Show(false);
            _enteredAt = -1f;
            // 化物を倒した後に 3D に残っている間は、空になった棒のまま保つ
            bool linger = Arena.Active && Battle.Lingering;
            FlightHijack.Tick(linger, linger, linger ? Time.time : 0f);
            return;
        }
        bool abyss = Spar.On || Battle.LocalIsAbyss;
        FlightHijack.Tick(!abyss, false, Time.time);
        if (!_top && !Build()) return;
        if (!_shown || abyss != _asAbyss)
        {
            _asAbyss = abyss;
            _enteredAt = Time.time;
            _sec = _topK = _lowK = -1;
            _goal.text = new Text(abyss ? "Battle.Hud.GoalAbyss" : "Battle.Hud.GoalSeat");
            _hint.text = new Text(abyss ? (Bloom.Usable ? "Battle.Hud.HintAbyssBloom" : "Battle.Hud.HintAbyss") : "Battle.Hud.HintSeat");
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

        float t = Time.time - _enteredAt;
        SetAlpha(_goal, Fade(t, GoalSec));
        SetAlpha(_hint, Fade(t, HintSec));
        float tv = Time.time - Arena.MonsterViewShownAt;
        if (abyss && tv < ViewSec) _view.text = new Text(Arena.MonsterView == 1 ? "Battle.Hud.ViewEye" : "Battle.Hud.ViewTurret");
        SetAlpha(_view, abyss ? Fade(tv, ViewSec) : 0f);
        TickArrow(abyss);
    }

    // 化物の人: 席の船が画面の外 (かカメラの後ろ) にいる間、その向きの画面の縁に矢印
    private static void TickArrow(bool abyss)
    {
        bool on = false;
        if (abyss && Arena.FoeViewport(out var vp))
        {
            var d = new Vector2(vp.x - 0.5f, vp.y - 0.5f);
            if (vp.z < 0f) d = -d;
            bool inside = vp.z > 0f && Mathf.Abs(d.x) < 0.45f && Mathf.Abs(d.y) < 0.42f;
            if (!inside && d.sqrMagnitude > 1e-6f)
            {
                var cam = Camera.main;
                float hh = cam ? cam.orthographicSize : 3f, hw = hh * (cam ? cam.aspect : 16f / 9f);
                // 縁から少し内側の楕円の上
                d.Normalize();
                float k = 1f / Mathf.Sqrt(d.x * d.x / ((hw - 0.9f) * (hw - 0.9f)) + d.y * d.y / ((hh - 0.9f) * (hh - 0.9f)));
                _arrow.transform.localPosition = new Vector3(d.x * k, d.y * k, -1f);
                _arrow.transform.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg - 90f);
                on = true;
            }
        }
        if (_arrow.gameObject.activeSelf != on) _arrow.gameObject.SetActive(on);
    }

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
        _hint = Label(src, _low.transform, new Vector3(0f, 0.5f, 0f), 9f, 0.32f, 1.4f, TextAlignmentOptions.Center);

        _mid = Root("MrpFlightHudMid", AspectPosition.EdgeAlignments.Center, new Vector3(0f, 0f, -20f));
        _view = Label(src, _mid.transform, new Vector3(0f, 1.3f, 0f), 4f, 0.4f, 1.8f, TextAlignmentOptions.Center);
        _arrow = Label(src, _mid.transform, Vector3.zero, 0.8f, 0.6f, 2.6f, TextAlignmentOptions.Center);
        _arrow.text = "▲";
        _arrow.color = new Color(1f, 0.43f, 0.35f);
        _arrow.gameObject.SetActive(false);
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
    private static TextMeshPro Label(TextMeshPro src, Transform parent, Vector3 pos, float w, float h, float size, TextAlignmentOptions align)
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
