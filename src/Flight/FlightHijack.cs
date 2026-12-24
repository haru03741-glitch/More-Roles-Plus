using System.Text;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// 化物と戦う席の人の画面: 本編のタスクの棒とタスクの一覧を、化物に乗っ取られた形にする。
// 席に着かず 2D にいる人も、戦いの間はタスクの棒だけを同じ形にする (一覧は本物のタスクのまま = 終えると化物が弱る)。
//   棒 = 本編の棒と同じ場所・同じ枠に、化物の耐久ぶんのヘドロが詰まる (削ると右から引く)。初めは本編の棒の上を左から這って埋める。
//   一覧 = 1 行ずつ、持っていたタスクの場所を残して中身が「化物を退けろ」に書き換わる。
// 本編の部品は書き換えずに、同じ場所へ自前の棒を重ねて本編の方を隠す (タスクの棒の設定や通信妨害で本編の棒が出ていない時も同じに出る)。
// 一覧だけは本編の欄をそのまま使い、本編が書き直す間隔の時計を止めて保つ。出る時に全部戻す。
internal static class FlightHijack
{
    private const float CreepSec = 1.7f, TitleAt = 0.8f, LinesAt = 1.0f, LineEvery = 0.2f;
    private const int MaxLines = 8;
    private const string TaskColor = "#C9CF86";
    private static readonly int SludgeId = Shader.PropertyToID("_MrpSludge");

    private static GameObject _root, _vTracker, _vTitle;
    private static TextMeshPro _title;
    private static HudManager _hud;
    private static Collider2D _colBack, _colTab;
    internal const int Off = 0, Seat = 1, BarOnly = 2;
    private static int _mode;
    private static float _visAt;
    private static bool _vis = true;
    private static bool _on, _vTrackerWas, _vTitleWas, _trackerHidden, _titleSwapped, _colBackWas, _colTabWas;
    private static float _t0, _disp, _lag, _pulse, _hold, _sent = -1f;
    private static readonly string[] Raw = new string[MaxLines], Place = new string[MaxLines];
    private static int _lineN, _lineShown;
    private static readonly StringBuilder Sb = new();

    // 確かめ用: 棒に出す耐久を決め打ちにする (負 = 本物の値)
    internal static float DebugHp = -1f;
    internal static float Shown => _disp; // 確かめ用: 棒に出している耐久

    // 3D が HUD を隠し直した後: 本編は一覧の欄ごと隠すので、乗っ取っている間は出し直す
    internal static void HudHidden()
    {
        if (_on && _mode == Seat && _hud && _hud.TaskPanel) _hud.TaskPanel.gameObject.SetActive(true);
    }

    // 毎フレーム (FlightHud.Tick から)。mode = Seat (化物と戦う席の人として 3D に入っている) / BarOnly (戦いの間に 2D にいる) / Off
    internal static void Tick(int mode, float now)
    {
        if (_on && mode != _mode) End();
        if (mode == Off) return;
        if (!_on && !Begin(mode, now)) return;
        if (now >= _visAt)
        {
            _visAt = now + 0.1f;
            // 試合を抜けると HUD ごと棒の欄と一覧が消える (End で片付くより先にここへ来る)。0.1 秒ごとに見る
            if (!_root || !_hud) { End(); return; }
            // 本編の棒の欄が隠れている間 (会議・HUD を隠す場面) は一緒に隠す
            if (_mode == BarOnly)
            {
                bool vis = _hud.TaskStuff && _hud.TaskStuff.activeInHierarchy;
                if (vis != _vis) { _vis = vis; _root.SetActive(vis); }
            }
        }
        // 本編がタスクの一覧を書き直さないように、書き直しの間隔の時計を止めておく。
        // 1 コマが書き直しの間隔 (0.25 秒) より長く止まった時と、知らせの行 (TaskNotice) が書き直しを頼んだ時は、止める前に書き直される。
        // 書き直した本編は時計をちょうど 0 に戻すので、それを見て書き換えた文を入れ直す
        if (_mode != BarOnly)
        {
            if (_hud.taskDirtyTimer == 0f) _lineShown = -1;
            _hud.taskDirtyTimer = 0f;
        }

        float t = now - _t0, dt = Time.deltaTime;
        float hp = DebugHp >= 0f ? DebugHp : Battle.MonsterMax > 0f ? FxMath.Clamp01((Spar.On ? Spar.MonsterHp : Battle.MonsterHp) / Battle.MonsterMax) : 0f;
        if (t < CreepSec)
        {
            // 這って埋める間: ゆっくり出て、終わりへ向けて遅くなる
            float k = t / CreepSec;
            _disp = _lag = hp * (1f - (1f - k) * (1f - k));
        }
        else if (BattleComms.Down)
        {
            // 通信が落ちている間は棒を止める (当たったかが分からない・本編の通信のサボタージュがタスクの棒を止めるのと同じ)
        }
        else
        {
            if (!_trackerHidden)
            {
                _trackerHidden = true;
                if (_vTracker) _vTracker.SetActive(false);
            }
            if (hp < _disp - 0.0004f) { _pulse = 1f; _hold = 0.35f; }
            _disp = hp < _disp ? System.Math.Max(hp, _disp - dt * 1.5f) : hp;
            // 引いた跡は少し待ってから追いかける。撃ち続けている間も、跡が長く残りすぎないようにする
            if (_hold > 0f) _hold -= dt; else _lag -= dt * 0.12f;
            _lag = FxMath.Clamp(_lag, _disp, _disp + 0.08f);
            if (_pulse > 0f) _pulse = System.Math.Max(0f, _pulse - dt / 0.45f);
        }
        float key = _disp * 4f + _lag * 2f + _pulse + (_trackerHidden ? 8f : 0f);
        if (key != _sent)
        {
            _sent = key;
            Shader.SetGlobalVector(SludgeId, new Vector4(_disp, _lag, _pulse, _trackerHidden ? 1f : 0f));
        }

        if (!_titleSwapped && t >= TitleAt)
        {
            _titleSwapped = true;
            if (_vTitle) _vTitle.SetActive(false);
            _title.gameObject.SetActive(true);
        }
        if (_mode != Seat) return;
        int want = t < LinesAt ? 0 : System.Math.Min(_lineN, 1 + (int)((t - LinesAt) / LineEvery));
        if (want != _lineShown)
        {
            _lineShown = want;
            _hud.TaskPanel.SetTaskText(Compose(want));
        }
    }

    private static bool Begin(int mode, float now)
    {
        var hud = Vanilla.Hud;
        var mat = MrpBundle.FlightMaterials[11];
        if (!hud || !mat || !hud.TaskStuff || !hud.TaskPanel || !hud.TaskPanel.taskText) return false;
        if (!_root && !Build(hud, mat)) return false;
        _hud = hud;
        _on = true;
        _mode = mode;
        _t0 = now;
        _disp = _lag = _pulse = _hold = 0f;
        _sent = -1f;
        _trackerHidden = _titleSwapped = false;
        _vTrackerWas = _vTracker && _vTracker.activeSelf;
        _vTitleWas = _vTitle && _vTitle.activeSelf;
        _title.text = new Text("Battle.Hijack.Title");
        _title.gameObject.SetActive(false);
        _root.SetActive(true);
        _vis = true;
        _visAt = 0f;
        if (mode != Seat) return true;

        var panel = hud.TaskPanel;
        Capture(panel.taskText.text);
        _lineShown = 0;
        // 撃つ時の押下で一覧が開閉しないように、欄の当たり判定を戦いの間だけ切る
        _colBack = panel.background ? panel.background.GetComponent<Collider2D>() : null;
        _colTab = panel.tab ? panel.tab.GetComponent<Collider2D>() : null;
        _colBackWas = _colBack && _colBack.enabled;
        _colTabWas = _colTab && _colTab.enabled;
        if (_colBack) _colBack.enabled = false;
        if (_colTab) _colTab.enabled = false;
        panel.gameObject.SetActive(true);
        // 閉じていた一覧は、ひとりでに開く
        if (!panel.open) panel.ToggleOpen();
        return true;
    }

    private static void End()
    {
        _on = false;
        _mode = Off;
        Shader.SetGlobalVector(SludgeId, Vector4.zero);
        if (_root) _root.SetActive(false);
        if (_vTracker && _trackerHidden) _vTracker.SetActive(_vTrackerWas);
        if (_vTitle && _titleSwapped) _vTitle.SetActive(_vTitleWas);
        if (_colBack) _colBack.enabled = _colBackWas;
        if (_colTab) _colTab.enabled = _colTabWas;
        _colBack = _colTab = null;
        // 本編に一覧をすぐ書き直させる
        if (_hud) _hud.taskDirtyTimer = 1f;
        _hud = null;
    }

    // 本編の一覧の今の文を行に分け、行ごとに場所の名前 (「:」の前) を控える
    private static void Capture(string text)
    {
        _lineN = 0;
        if (string.IsNullOrEmpty(text)) return;
        foreach (var line in text.Split('\n'))
        {
            var raw = line.TrimEnd('\r');
            // 2D の間だけ出す知らせの行 (TaskNotice) は本物のタスクでないので残さない
            if (raw.Contains(Roles.TaskNotice.Mark)) continue;
            Sb.Clear();
            bool tag = false;
            foreach (char c in raw)
            {
                if (c == '<') tag = true;
                else if (c == '>') tag = false;
                else if (!tag) Sb.Append(c);
            }
            var plain = Sb.ToString().Trim();
            if (plain.Length == 0) continue;
            int at = plain.IndexOf(':');
            Raw[_lineN] = raw;
            Place[_lineN] = at > 0 ? plain.Substring(0, at) : null;
            if (++_lineN >= MaxLines) break;
        }
        if (_lineN == 0) { Raw[0] = ""; Place[0] = null; _lineN = 1; }
    }

    // 上から k 行が書き換わった一覧
    private static string Compose(int k)
    {
        string task = new Text(Battle.Active && BattlePledge.LocalCanBlight ? "Battle.Hijack.TaskAllied" : "Battle.Hijack.Task");
        Sb.Clear();
        for (int i = 0; i < _lineN; i++)
        {
            if (i > 0) Sb.Append('\n');
            if (i >= k) { Sb.Append(Raw[i]); continue; }
            Sb.Append("<color=").Append(TaskColor).Append('>');
            if (Place[i] != null) Sb.Append(Place[i]).Append(": ");
            Sb.Append(task).Append("</color>");
        }
        return Sb.ToString();
    }

    private static bool Build(HudManager hud, Material mat)
    {
        var tracker = hud.TaskStuff.GetComponentInChildren<ProgressTracker>(true);
        if (!tracker) return false;
        var vt = tracker.transform;
        var frame = vt.Find("Background");
        var title = vt.Find("TitleText_TMP");
        var srcPos = tracker.GetComponent<AspectPosition>();
        if (!frame || !title || !srcPos) return false;
        _vTracker = tracker.gameObject;
        _vTitle = title.gameObject;

        // 本編の棒と同じ場所・同じ大きさ (画面の形が変わっても同じ縁からの距離で付いていく)
        _root = FxRoot.NewHud("MrpSludgeBar", 5);
        _root.transform.localScale = vt.localScale;
        var ap = _root.AddComponent<AspectPosition>();
        ap.Alignment = srcPos.Alignment;
        var edge = srcPos.DistanceFromEdge;
        edge.z = vt.position.z - hud.transform.position.z;
        ap.DistanceFromEdge = edge;
        ap.AdjustPosition();

        Object.Instantiate(frame.gameObject, _root.transform).name = "Frame";
        var white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpSludgeWhite");
        // 棒の板 (枠の手前)・滴の板 (枠とタスクの字の奥)。大きさはシェーダの決め打ちと揃える
        Quad("Bar", white, mat, new Vector3(0f, 0f, -0.05f), new Vector3(8.08f, 0.75f, 1f), new Color(1f, 1f, 1f, 1f));
        Quad("Drips", white, mat, new Vector3(0f, -1.05f, 0.05f), new Vector3(8.08f, 1.5f, 1f), new Color(1f, 1f, 0f, 1f));

        // 見出しは本編の字をそのまま写して、文だけ替える
        var tgo = Object.Instantiate(title.gameObject, _root.transform);
        tgo.name = "Title";
        var tr = tgo.GetComponent<TextTranslatorTMP>();
        if (tr) Object.Destroy(tr);
        _title = tgo.GetComponent<TextMeshPro>();
        _root.SetActive(false);
        return _title;
    }

    private static void Quad(string name, Sprite sprite, Material mat, Vector3 pos, Vector3 scale, Color col)
    {
        var go = new GameObject(name) { layer = 5 };
        go.transform.SetParent(_root.transform, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.sharedMaterial = mat;
        sr.color = col;
    }
}
