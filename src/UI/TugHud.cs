using System;
using MoreRolesPlus.Fx;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.UI;

// 綱引き (何人か対 1 人の連打の押し合い) の当事者の画面: カメラを一気に寄せ、画面の下に押し合いの棒を出し、
// 画面のどこを押しても連打として数える (PC = 左クリック・Space / スマホ = 画面に触れた指)。
// 棒は左が自分の側。目盛り (0〜1) は使い手が渡す。使い手が Keep を呼ばなくなったら (終わり方を問わず) 0.5 秒で閉じてカメラとボタンを戻す。
// 役職から切り離した部品 (今の使い手 = 姿なき深淵の引き剥がし)
internal static class TugHud
{
    private const float BarW = 5.2f, BarH = 0.24f, Ease = 12f, ZoomBy = 0.66f, Z = -40f, KeepFor = 0.5f;
    private static GameObject _root;
    private static Transform _rootTf;
    private static SpriteRenderer _mine, _theirs, _glow, _core;
    private static TextMeshPro _text, _note;
    private static string _noteShown;
    private static float _y, _shown = 0.5f, _goal = 0.5f, _keepUntil, _pressT = -10f, _openT;
    private static bool _on;
    private static object _match;       // 開いた試合 (試合が替わったら閉じて戻す)
    private static int _presses;
    private static float _camBase = -1f, _camSet = -1f;
    private static GameObject _hidTop, _hidBottom, _hidChat;
    private static Sprite _white, _glowSprite;
    private static GameObject _tasks;
    internal static float TestRate;      // 確かめ用: 毎秒この回数だけ押したことにする (人の手の連打の代わり)
    private static float _testAcc;

    internal static bool Open => _on;

    // 開いておく (毎 tick 呼ぶ)。mine = 自分の側の割合 (0〜1)・label = 連打を促す字のキー・note = 棒の下の 1 行 (人数など・無ければ出さない)
    internal static void Keep(float mine, string label, string note = null)
    {
        _keepUntil = Time.time + KeepFor;
        _goal = FxMath.Clamp01(mine);
        if (_on) { Note(note); return; }
        _match = Roles.RoleState.Match;
        if (!Build()) return;
        _on = true;
        _openT = Time.time;
        _presses = 0;
        _shown = _goal;
        _root.SetActive(true);
        _text.text = new Text(OperatingSystem.IsAndroid() ? label + "Touch" : label).ToString();
        Note(note);
        ZoomIn();
        Hearing.Self("rite_roots_burst", 0.25f, 0.7f);
    }

    private static void Note(string note)
    {
        note ??= "";
        if (!_note || note == _noteShown) return;
        _noteShown = note;
        _note.text = note;
    }

    // 前に読んでから押された数
    internal static int TakePresses()
    {
        int n = _presses;
        _presses = 0;
        return n;
    }

    internal static void Close()
    {
        if (!_on) return;
        _on = false;
        if (_root) _root.SetActive(false);
        RestoreCam();
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (!_on) return;
        float now = Time.time;
        if (now > _keepUntil || !_root || MeetingHud.Instance || Roles.RewindPlayback.Active || !ReferenceEquals(_match, Roles.RoleState.Match)) { Close(); TestRate = 0f; return; }
        bool press;
        if (OperatingSystem.IsAndroid())
        {
            press = false;
            int n = Input.touchCount;
            for (int i = 0; i < n; i++)
                if (Input.GetTouch(i).phase == TouchPhase.Began) press = true;
        }
        else press = !Flight.Arena.TakesInput && (Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.Space));
        // チャットに打っている・上に画面が出ている間の押しは連打に数えない
        if (press)
        {
            var chat = Vanilla.Chat;
            if ((chat && chat.IsOpenOrOpening) || TextField.Typing || Menu.Emotes.Covered()) press = false;
        }
        // 開いた押しと同じフレームの押しは数えない
        if (press && now - _openT > 0.05f) { _presses++; _pressT = now; }
        if (TestRate > 0f)
        {
            _testAcc += TestRate * Time.deltaTime;
            while (_testAcc >= 1f) { _testAcc -= 1f; _presses++; _pressT = now; }
        }
        _shown += (_goal - _shown) * FxMath.Min(1f, Ease * Time.deltaTime);
        Layout(_shown);
        float t = now - _openT;
        float m = FxMath.Clamp01(1f - (now - _pressT) / 0.12f);
        float s = 1f + 0.1f * FxMath.Abs(FxMath.Sin(t * 13f)) + 0.22f * m;
        _text.transform.localScale = FxMath.V3(s, s, 1f);
        float g = 0.85f + 0.35f * FxMath.Abs(FxMath.Sin(t * 37f)) + 0.4f * m, c = 0.8f + 0.4f * FxMath.Abs(FxMath.Sin(t * 53f + 1f));
        _glow.transform.localScale = FxMath.V3(0.62f * g, 0.62f * g, 1f);
        _core.transform.localScale = FxMath.V3(0.2f * c, 0.2f * c, 1f);
    }

    private static void Layout(float k)
    {
        float mine = BarW * FxMath.Clamp(k, 0.03f, 0.97f), theirs = BarW - mine, edge = -BarW * 0.5f + mine;
        _mine.transform.localPosition = FxMath.V3(-BarW * 0.5f + mine * 0.5f, _y, -0.1f);
        _mine.transform.localScale = FxMath.V3(mine, BarH, 1f);
        _theirs.transform.localPosition = FxMath.V3(edge + theirs * 0.5f, _y, -0.1f);
        _theirs.transform.localScale = FxMath.V3(theirs, BarH, 1f);
        _glow.transform.localPosition = FxMath.V3(edge, _y, -0.2f);
        _core.transform.localPosition = FxMath.V3(edge, _y, -0.3f);
    }

    private static bool Build()
    {
        if (_root) return true;
        var hud = Vanilla.Hud;
        var cam = hud ? hud.UICamera : null;
        var src = hud && hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (!hud || !cam || !src) return false;
        float halfH = cam.orthographicSize;
        int layer = hud.gameObject.layer;
        _root = Roles.FxRoot.NewHud("MrpTugHud", layer);
        _rootTf = _root.transform;
        _rootTf.localPosition = FxMath.V3(0f, 0f, Z);
        _y = -halfH + 1.35f;
        var white = White();
        // 縁の明るい線 → 黒い枠 → 自分の側 (引く人は根を断つ白っぽい光・呑まれる側は根の暗い赤) → 境目の光
        Quad("Rim", white, 0f, _y, 0.1f, BarW + 0.16f, BarH + 0.16f, FxMath.Rgba(0.85f, 0.75f, 0.6f, 0.5f), layer);
        Quad("Frame", white, 0f, _y, 0f, BarW + 0.08f, BarH + 0.08f, FxMath.Rgba(0.04f, 0.03f, 0.04f, 0.95f), layer);
        _mine = Quad("Mine", white, 0f, _y, -0.1f, BarW * 0.5f, BarH, FxMath.Rgba(0.82f, 0.86f, 0.9f, 1f), layer);
        _theirs = Quad("Theirs", white, 0f, _y, -0.1f, BarW * 0.5f, BarH, FxMath.Rgba(0.42f, 0.08f, 0.07f, 1f), layer);
        _glow = Quad("Glow", Glow(), 0f, _y, -0.2f, 0.62f, 0.62f, FxMath.Rgba(1f, 0.82f, 0.55f, 0.85f), layer);
        _core = Quad("Core", Glow(), 0f, _y, -0.3f, 0.2f, 0.2f, FxMath.Rgba(1f, 1f, 1f, 1f), layer);
        _text = TextFrom(src, "Mash", 0f, _y + 0.7f, 2.3f, layer, 10f);
        _text.fontStyle = FontStyles.Bold | FontStyles.Italic;
        _text.outlineWidth = 0.28f;
        _text.outlineColor = FxMath.Rgba32(25, 10, 10, 255);
        _note = TextFrom(src, "Note", 0f, _y - 0.42f, 1.7f, layer, 10f);
        _note.fontStyle = FontStyles.Bold;
        _note.outlineWidth = 0.25f;
        _note.outlineColor = FxMath.Rgba32(25, 10, 10, 255);
        _note.text = "";
        _noteShown = "";
        _root.SetActive(false);
        return true;
    }

    private static SpriteRenderer Quad(string name, Sprite sprite, float x, float y, float z, float w, float h, Color c, int layer)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(_rootTf, false);
        go.transform.localPosition = FxMath.V3(x, y, z);
        go.transform.localScale = FxMath.V3(w, h, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.color = c;
        return sr;
    }

    private static TextMeshPro TextFrom(TextMeshPro src, string name, float x, float y, float size, int layer, float width)
    {
        var go = Object.Instantiate(src.gameObject, _rootTf);
        go.name = name;
        go.layer = layer;
        for (int i = go.transform.childCount - 1; i >= 0; i--) Object.Destroy(go.transform.GetChild(i).gameObject);
        foreach (var c in go.GetComponents<Component>())
            if (!c.TryCast<Transform>() && !c.TryCast<TextMeshPro>() && !c.TryCast<Renderer>() && !c.TryCast<MeshFilter>()) Object.Destroy(c);
        go.transform.localPosition = FxMath.V3(x, y, -1f);
        go.transform.localScale = FxMath.V3(1f, 1f, 1f);
        var tmp = go.GetComponent<TextMeshPro>();
        tmp.rectTransform.sizeDelta = FxMath.V2(width, 1.2f);
        tmp.enableAutoSizing = false;
        tmp.enableWordWrapping = false;
        tmp.margin = default;
        tmp.fontSize = size;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = FxMath.Rgba(1f, 0.95f, 0.88f, 1f);
        return tmp;
    }

    private static Sprite White() => _white ? _white : _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpTugWhite");

    private static Sprite Glow() => _glowSprite ? _glowSprite : _glowSprite = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpTugGlow");

    // 当事者の画面: 寄せるのは世界のカメラだけ。本編の端に寄せたボタン (右上・右下・チャット) は世界のカメラの大きさで置き直されてずれるので、その間だけ隠す
    private static void ZoomIn()
    {
        var cam = Camera.main;
        if (!cam || _camBase >= 0f || Zoom.Zoomed) return;
        _camBase = cam.orthographicSize;
        cam.orthographicSize = _camSet = _camBase * ZoomBy;
        var hud = Vanilla.Hud;
        if (!hud) return;
        _hidTop = Group(hud, hud.SettingsButton ? hud.SettingsButton.transform : null);
        _hidBottom = Group(hud, hud.UseButton ? hud.UseButton.transform : null);
        var chat = hud.Chat ? hud.Chat.chatButton : null;
        _hidChat = chat ? chat.gameObject : null;
        if (_hidTop && !_hidTop.activeSelf) _hidTop = null;
        if (_hidBottom && !_hidBottom.activeSelf) _hidBottom = null;
        if (_hidChat && !_hidChat.activeSelf) _hidChat = null;
        if (_hidTop) _hidTop.SetActive(false);
        if (_hidBottom) _hidBottom.SetActive(false);
        if (_hidChat) _hidChat.SetActive(false);
        // 作業の一覧は寄せた画面の真ん中に掛かるので隠す
        _tasks = hud.TaskPanel ? hud.TaskPanel.gameObject : null;
        if (_tasks && !_tasks.activeSelf) _tasks = null;
        if (_tasks) _tasks.SetActive(false);
    }

    private static GameObject Group(HudManager hud, Transform button)
    {
        var parent = button ? button.parent : null;
        return parent && parent != hud.transform ? parent.gameObject : null;
    }

    private static void RestoreCam()
    {
        if (_camBase < 0f) return;
        var cam = Camera.main;
        // 寄せた後に他 (演出のカメラなど) が大きさを書き換えていたら、そちらを残す
        if (cam && FxMath.Abs(cam.orthographicSize - _camSet) < 0.001f) cam.orthographicSize = _camBase;
        _camBase = -1f;
        if (_hidTop) _hidTop.SetActive(true);
        if (_hidBottom) _hidBottom.SetActive(true);
        // 会議で閉じた時は、作業の一覧とチャットのボタンは会議が明けた後の本編の出し直しに任せる
        bool meeting = MeetingHud.Instance;
        if (_hidChat && !meeting) _hidChat.SetActive(true);
        if (_tasks && !meeting) _tasks.SetActive(true);
        _hidTop = _hidBottom = _hidChat = _tasks = null;
    }
}
