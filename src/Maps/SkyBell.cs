using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 半鐘の窓 (緊急ボタンの画面) と、会議の知らせの全画面の絵と音。
// どちらも本編の画面をそのまま開き、絵と音だけを差し替える。押せるかどうか・残り回数・文字・閉じ方は本編のまま動く。
//   窓: 梁に吊った半鐘。押せない間 (待ち時間・残り 0 回・サボタージュ中) は布団でくるんで札が貼ってある
//   知らせ: 呼んだ人が木槌で早鐘を打つ。だんだん速くなり、最後の 1 打が長く残る
internal static class SkyBell
{
    private const float Ppu = 100f;
    // ath_kane_men.png の中の位置 (左, 幅, 高さ)
    private const int BackW = 503, BellX = 505, BellW = 240, BellH = 300, QuiltX = 747, QuiltW = 280, QuiltH = 310, MalletX = 1029, MalletW = 100, MalletH = 170, RailX = 1131, RailW = 480, RailH = 165, FistX = 1613, FistW = 76, FistH = 71;
    private const float FistPpu = 88f;

    private static readonly float[] Hits = { 0.10f, 0.35f, 0.58f, 0.79f, 0.98f, 1.15f, 1.30f, 1.43f, 1.64f }; // 早鐘の音 (ath_hayagane) と同じ時刻

    private static Sprite _sheet, _obi, _back, _bell, _quilt, _mallet, _rail, _fist;

    // 開いている窓
    private static EmergencyMinigame _game;
    private static Transform _gameBell, _gameMallet;
    private static float _struck = -1f;

    // 知らせ: 着せ替えた型 (隠した入れ物の中) と、いま出ている物
    private static MeetingCalledAnimation _model;
    private static GameObject _root;
    private static float _wait = -1f; // 出てくるのを待つ終わりの時刻 (負 = 待っていない)
    private static GameObject _call;
    private static Transform _callBell, _callHand;
    private static float _callAt;
    internal static int Rung, Opened; // 計器: 知らせ・窓を差し替えた回数

    internal static void Load(GameObject root, ShipStatus ship)
    {
        _root = root;
        _sheet = ButtonIcons.Decode("MapArt", "ath_kane_men", Ppu, FxMath.V2(0f, 0f));
        _obi = ButtonIcons.Decode("MapArt", "ath_kane_obi", Ppu, FxMath.V2(0.5f, 0.5f));
        if (_obi) _obi.texture.wrapMode = TextureWrapMode.Repeat; // 帯は横に流れ続ける
        if (!_sheet) return;
        _back = Cut(0, BackW, BackW, 0.5f, 0.5f);
        _bell = Cut(BellX, BellW, BellH, 0.5f, 2.75f / 3f); // 原点 = 吊っている所
        _quilt = Cut(QuiltX, QuiltW, QuiltH, 0.5f, 2.85f / 3.1f);
        _mallet = Cut(MalletX, MalletW, MalletH, 0.5f, 0.1f / 1.7f); // 原点 = 柄の端
        _rail = Cut(RailX, RailW, RailH, 0.5f, 0f);
        _fist = Cut(FistX, FistW, FistH, 0.5f, 0.5f, FistPpu);
        Model(root, ship);
    }

    private static Sprite Cut(int x, int w, int h, float px, float py, float ppu = Ppu)
    {
        var sp = Sprite.Create(_sheet.texture, new Rect(x, 0f, w, h), FxMath.V2(px, py), ppu, 0, SpriteMeshType.FullRect);
        sp.hideFlags = HideFlags.HideAndDontSave; // 窓を開くまでどこからも使われないので、使っていない物として片付けられないようにする
        return sp;
    }

    internal static void Clear()
    {
        foreach (var sp in new[] { _back, _bell, _quilt, _mallet, _rail, _fist }) if (sp) Object.Destroy(sp);
        SkyMeeting.Drop(_sheet);
        SkyMeeting.Drop(_obi);
        _sheet = _obi = _back = _bell = _quilt = _mallet = _rail = _fist = null;
        _game = null;
        _gameBell = _gameMallet = _callBell = _callHand = null;
        _call = null;
        _model = null; // 船の入れ物ごと消える
        _root = null;
        _struck = _wait = -1f;
    }

    // 握った手 (体の色を付ける材質は、like の物を借りる)
    internal static SpriteRenderer Fist(Transform parent, SpriteRenderer like)
    {
        if (!_fist) return null;
        var sr = Piece(parent, "Fist", _fist, parent.gameObject.layer, 0f, 0f, 0f).GetComponent<SpriteRenderer>();
        if (like) sr.sharedMaterial = like.sharedMaterial;
        return sr;
    }

    private static Transform Piece(Transform parent, string name, Sprite sp, int layer, float x, float y, float z)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = FxMath.V3(x, y, z);
        go.AddComponent<SpriteRenderer>().sprite = sp;
        return go.transform;
    }

    // ── 窓 ──
    private const float HangY = 1.72f, GameBellScale = 1f, BubbleY = -1.3f, MalletX0 = 2.05f, MalletY0 = -1.55f, MalletRest = 14f;

    internal static void Dress(EmergencyMinigame g)
    {
        if (!_sheet || !SkyMeeting.On || !g) return;
        var t = g.transform;
        for (int i = 0; i < t.childCount; i++)
        {
            var c = t.GetChild(i);
            if (c.name == "Background" && c.TryGetComponent<SpriteRenderer>(out var back))
            {
                back.sprite = _back;
                for (int k = 0; k < c.childCount; k++) c.GetChild(k).gameObject.SetActive(false); // 元の台の手前の縁
            }
            else if (c.name == "meeting_textBubble") c.localPosition = FxMath.V3(0f, BubbleY, -16f);
        }
        // 文字が吹き出しの子でない船 (ファングルなど) もある
        foreach (var text in new[] { g.StatusText, g.NumberText })
            if (text && text.transform.parent && text.transform.parent.GetInstanceID() == t.GetInstanceID()) text.transform.localPosition = FxMath.V3(0f, BubbleY, -17f);
        Lid(g.ClosedLid, _quilt);
        Lid(g.OpenLid, _bell);
        _gameBell = g.OpenLid ? g.OpenLid.transform : null;
        if (g.meetingButton)
        {
            foreach (var sr in g.meetingButton.GetComponentsInChildren<SpriteRenderer>(true)) sr.enabled = false;
            g.meetingButton.localPosition = FxMath.V3(0f, 0.1f, -1f);
            if (g.meetingButton.TryGetComponent<CircleCollider2D>(out var hit)) { hit.offset = FxMath.V2(0f, 0f); hit.radius = 1.35f; }
        }
        var ring = Hearing.Clip("ath_kane");
        if (ring) g.ButtonSound = ring;
        _gameMallet = Piece(t, "SkyMallet", _mallet, g.gameObject.layer, MalletX0, MalletY0, -15.5f);
        _gameMallet.localRotation = Quaternion.Euler(0f, 0f, MalletRest);
        _game = g;
        _struck = -1f;
        Opened++;
    }

    private static void Lid(SpriteRenderer sr, Sprite sp)
    {
        if (!sr) return;
        sr.sprite = sp;
        var t = sr.transform;
        t.localPosition = FxMath.V3(0f, HangY, -11f);
        t.localRotation = Quaternion.identity;
        t.localScale = FxMath.V3(GameBellScale, GameBellScale, 1f);
    }

    internal static void Strike(EmergencyMinigame g)
    {
        if (_game && g && g.GetInstanceID() == _game.GetInstanceID() && g.ButtonActive) _struck = Time.unscaledTime;
    }

    // ── 知らせ ──
    private const float CallBellX = 2.05f, CallBellY = 1.75f, HandX = 0.8f, HandY = -0.54f, MalletLean = -32f, MalletSize = 1.2f, Grip = 0.46f; // Grip = 柄の端から握る所まで

    // 本編の知らせを隠した入れ物の中へ複製し、絵と音を替えておく。鳴らす時はこれを元の部品の代わりに渡す
    private static void Model(GameObject root, ShipStatus ship)
    {
        if (!ship.EmergencyOverlay) return;
        var box = new GameObject("SkyBellCall");
        box.SetActive(false);
        box.transform.SetParent(root.transform, false);
        var a = Object.Instantiate(ship.EmergencyOverlay, box.transform);
        var crew = a.playerParts ? a.playerParts.transform : null;
        var button = crew ? crew.Find("beforeVoting_emergencyButton") : null;
        var hand = crew ? crew.Find("Hand") : null;
        if (!button || !hand) { Plugin.Logger.LogWarning("[SkyBell] unknown call parts"); Object.Destroy(box); return; } // 知らない作りの船では本編のまま出す
        if (button.TryGetComponent<SpriteRenderer>(out var old)) old.enabled = false;
        int layer = crew.gameObject.layer;
        Piece(crew, "SkyCallRail", _rail, layer, 0.35f, -1.75f, -0.3f);
        Piece(crew, "SkyCallBell", _bell, layer, CallBellX, CallBellY, -0.5f); // 文字の帯の奥から吊り下がる
        hand.localPosition = FxMath.V3(HandX, HandY, -2f);
        // 元の手は台を叩く開いた手なので、柄を握った手に替える (体の色を付ける材質は元のまま)
        if (hand.TryGetComponent<SpriteRenderer>(out var palm)) { palm.sprite = _fist; palm.flipX = palm.flipY = false; }
        hand.localScale = Vector3.one;
        // 握りの向きと柄の向きをそろえる: 傾けるのは手ごと
        var stick = Piece(hand, "SkyCallMallet", _mallet, layer, 0f, -Grip, 0.1f);
        stick.localScale = FxMath.V3(MalletSize, MalletSize, 1f);
        hand.localRotation = Quaternion.Euler(0f, 0f, MalletLean);
        var tape = a.emergencyParent ? a.emergencyParent.transform.Find("yellowtape") : null;
        if (tape && _obi && tape.TryGetComponent<SpriteRenderer>(out var band)) band.sprite = _obi;
        var ring = Hearing.Clip("ath_hayagane");
        if (ring) { a.Stinger = ring; a.StingerVolume = 0.9f; }
        _model = a;
    }

    // 本編が知らせを出す直前。ボタンの会議の時だけ替える (死体の発見は元の絵のまま)
    internal static void Announce(ref MeetingCalledAnimation prefab)
    {
        var ship = ShipStatus.Instance;
        if (!SkyMeeting.On)
        {
            if (_root) Plugin.Logger.LogWarning($"[SkyBell] call skipped ({SkyMeeting.Describe()} on={Athanasios.On})");
            return;
        }
        if (!ship || !prefab || _model && prefab.Pointer == _model.Pointer) return;
        if (ship.ReportOverlay && prefab.Pointer == ship.ReportOverlay.Pointer) return;
        if (!_model)
        {
            Plugin.Logger.LogWarning($"[SkyBell] call model lost (sheet={(bool)_sheet} root={(bool)_root} overlay={(bool)ship.EmergencyOverlay})");
            if (!_root) return;
            if (!_sheet) Load(_root, ship);
            else Model(_root, ship);
            if (!_model) return;
        }
        prefab = _model;
        _wait = Time.unscaledTime + 10f; // 前の演出 (キルなど) が終わってから出る
        Rung++;
    }

    private static void Find()
    {
        if (Time.unscaledTime > _wait) { _wait = -1f; return; }
        var hud = Vanilla.Hud;
        if (!hud || !hud.KillOverlay) return;
        var a = hud.KillOverlay.GetComponentInChildren<MeetingCalledAnimation>();
        if (!a || !a.playerParts) return;
        var crew = a.playerParts.transform;
        _callBell = crew.Find("SkyCallBell");
        _callHand = crew.Find("Hand");
        if (!_callBell || !_callHand) return;
        _call = a.gameObject;
        _callAt = Time.unscaledTime;
        _wait = -1f;
    }

    // 1 打の後の鐘の揺れ (度)
    private static float Swing(float since) => since < 0f ? 0f : 9f * FxMath.Exp(-since * 2.6f) * FxMath.Sin(since * 13f);

    // LateUpdate。出ている時だけ触る
    internal static void Tick()
    {
        if (_game is not null)
        {
            if (!_game) { _game = null; _gameBell = _gameMallet = null; _struck = -1f; }
            else if (_struck >= 0f && _gameBell && _gameMallet)
            {
                float t = Time.unscaledTime - _struck;
                _gameBell.localRotation = Quaternion.Euler(0f, 0f, -Swing(t - 0.02f));
                float u = t < 0.05f ? t / 0.05f : FxMath.Exp(-(t - 0.05f) * 7f);
                _gameMallet.localRotation = Quaternion.Euler(0f, 0f, MalletRest + 34f * u);
                _gameMallet.localPosition = FxMath.V3(MalletX0 - 0.45f * u, MalletY0 + 0.55f * u, -15.5f);
            }
        }
        if (_wait >= 0f) Find();
        if (_call is null) return;
        if (!_call || !_callBell || !_callHand) { _call = null; _callBell = _callHand = null; return; }
        float now = Time.unscaledTime - _callAt, last = -9f, next = 99f;
        foreach (float hit in Hits) { if (hit <= now) last = hit; else { next = hit; break; } }
        _callBell.localRotation = Quaternion.Euler(0f, 0f, Swing(now - last));
        // 槌は打つ 0.07 秒前から振り下ろし、当たった後に引いて次に備える
        float toHit = next - now, back = now - last;
        float lift = toHit < 0.07f ? toHit / 0.07f : back < 0.13f ? back / 0.13f : 1f;
        _callHand.localRotation = Quaternion.Euler(0f, 0f, MalletLean + 42f * lift);
        _callHand.localPosition = FxMath.V3(HandX - 0.12f * lift, HandY + 0.1f * lift, -2f);
    }

    internal static string Describe() => $"rung={Rung} windows={Opened}";
}

[HarmonyPatch(typeof(EmergencyMinigame))]
internal static class SkyBellWindowPatch
{
    [HarmonyPatch(nameof(EmergencyMinigame.Begin)), HarmonyPostfix]
    public static void Begin(EmergencyMinigame __instance) => SkyBell.Dress(__instance);

    [HarmonyPatch(nameof(EmergencyMinigame.CallMeeting)), HarmonyPrefix]
    public static void Call(EmergencyMinigame __instance) => SkyBell.Strike(__instance);
}

[HarmonyPatch(typeof(KillOverlay), nameof(KillOverlay.ShowMeeting))]
internal static class SkyBellCallPatch
{
    public static void Prefix(ref MeetingCalledAnimation __0) => SkyBell.Announce(ref __0);
}
