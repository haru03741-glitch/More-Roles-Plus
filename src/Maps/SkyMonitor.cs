using System;
using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の船内モニター。会議中に地図を開くと、壁に据えたモニターを覗き込んだ画面になり、ペンを持った自分の手で直接書く (中身は SkyChart)。
//   上 = 見る板の札 (前回の記録・今回の記録・作戦)。下 = 道具 (経路のペン・印・消しゴム・自分だけのメモ・否認・インポスターは面と「動かす」)。
//   右 = 顔ぶれ (押すと船がその人に尋ねる・下の字は返事の状態)。
// 試合中は、4 か所のモニター (大広間の壁と、機関室・湯の町・ホテルのロビーの半鐘の隣の台) からも開ける。中身はどこから開いても同じ。
// クルーは見るだけで、インポスターはここで何度でも書き換えられる。開いている間は歩けない。
// 書いた物は、本編の地図の代わりの絵 (SkyMap) の頁に直接載せるので、階を替えても重ねて見ても一緒に動く
internal static class SkyMonitor
{
    // 画面の抜き。_shared の monita3d.py と同じ値
    private const float X0 = -4.75f, X1 = 3.85f, Y0 = -1.95f, Y1 = 2.4f;
    internal const float MapScale = 0.8f, MapX = -0.45f, MapY = 0.22f, MapZ = -0.5f;
    private const float KeyX = -4.28f, KeyStep = 0.84f, KeyY = -2.5f, KeyZ = -4.6f, FrameZ = -4.3f;
    private const float FaceX = 4.3f, FaceStepX = 0.5f, FaceY = 1.68f, FaceStepY = 0.475f;
    private const float BoardX = 1.55f; // 板の札の右の端の 1 枚。これより右は、会議の画面の右上のボタンが重なる
    private const int FaceRows = 8, Cell = 172;
    private const float PartPpu = 200f, RiseSec = 0.24f;
    private const float PenW = 0.05f, EdgeW = 0.1f, Step = 0.06f, InkZ = -0.66f, TipZ = -0.72f;
    private const float GrabMap = 0.17f;       // 消しゴムの届く近さ (地図の長さ)
    private const byte Self = 255;

    private enum Part { Key, Disc, Alert, Cross, Ask, Flag, Pen, Erase, Mask, Memo, Deny, Move }
    private const int Pen = 0, FlagKey = 4, Eraser = 5, MemoKey = 6, MaskKey = 7, DenyKey = 8, MoveKey = 9;
    private static readonly Part[] KeyArt = { Part.Pen, Part.Alert, Part.Cross, Part.Ask, Part.Flag, Part.Erase, Part.Memo, Part.Mask, Part.Deny, Part.Move };
    private static readonly string[] KeyText = { "Route", "Alert", "Scene", "Doubt", "Meet", "Erase", "Memo", "Mask", "Deny", "Move" };
    private static readonly int[] KeyOrder = { Pen, 1, 2, 3, FlagKey, Eraser, MoveKey, MaskKey, DenyKey, MemoKey };
    private static readonly string[] BoardText = { "Now", "Plan", "Last" };

    private sealed class Key { public int Tool; public SpriteRenderer Cap, Icon; public TextMeshPro Text; public Transform At; }
    private sealed class Face { public byte Id; public SpriteRenderer Back, Crew; public TextMeshPro Text; }

    private static Sprite _sheet, _frame, _penArt, _smudge;
    private const float SmudgeW = 0.62f;
    private static readonly Sprite[] Parts = new Sprite[12];
    private static Sprite _white;
    private static Material _lineMat;
    private static MapBehaviour _map;
    private static GameObject _root;
    private static PassiveButton _glass, _forget;
    private static readonly List<Key> Keys = new();
    private static readonly List<Face> Faces = new();
    private static Transform _hand;
    private static SpriteRenderer _fist;
    private static TextMeshPro _timer, _hint;
    private static Transform _close;
    private static Vector3 _closeWas;
    private static int _tool, _facesFor = -1, _slow;
    private static byte _mask = Self;         // 誰の字で書くか (Self = 自分)
    private static bool _picking, _memo;      // 面を押して、誰になりすますか選んでいる・自分だけのメモを書いている
    private static float _rise = 1f;
    private static bool _pressed, _moved;
    private static Vector2 _downAt;
    private static bool _wantOpen;
    private static int _board;                // 見ている板
    private static readonly (SpriteRenderer Back, TextMeshPro Text)[] Boards = new (SpriteRenderer, TextMeshPro)[3];
    private static SkyChart.Ink _grab;        // 動かしている物
    private static Vector2 _grabFrom;
    private static readonly List<MapConsole> Desks = new(); // 大広間の壁と、半鐘の隣のモニター
    private static MapConsole _desk;          // 今開いている台
    private static Sprite _deskArt, _standArt;
    private static bool _hall;                // そこから開いている
    internal static int Autos;

    internal static bool IsOpen => _root && _root.activeSelf && _map && _map.IsOpen;
    // 会議中の地図をモニターの形で出すか
    internal static bool Wanted => (MeetingHud.Instance || _hall) && SkyChart.Enabled;
    internal static int Board => _board;
    internal static bool InHall => _hall && IsOpen && !MeetingHud.Instance;
    // モニターの前で開いている間は歩けない
    internal static bool LocalBusy => _hall && InHall;
    private static TextMeshPro Like => MeetingHud.Instance ? MeetingHud.Instance.TimerText : UiAssets.TextProto;
    // 自分だけのメモ (MeetingMemo) を書ける状態か
    internal static bool MemoOn => !Wanted || _memo;
    internal static Vector3 VoiceAt
    {
        get { var p = _map.transform.localPosition; float s = _map.transform.localScale.x; return FxMath.V3(p.x - 1.3f * s, p.y + 2.7f * s, p.z - 5.2f); }
    }

    // ---- 会議の始まりと終わり・船を閉じる時 ----

    internal static void OnMeeting(bool began)
    {
        _mask = Self;
        _picking = _memo = _wantOpen = _pressed = _hall = false;
        _grab = null;
        _board = SkyChart.Now;
        _tool = Pen;
        _facesFor = -1;
        if (!began && _root) _root.SetActive(false);
        SkyVoice.Clear();
    }

    internal static void Clear()
    {
        if (_close) _close.localPosition = _closeWas;
        foreach (var f in Faces) Bare(f.Crew);
        Bare(_fist);
        if (_root) Object.Destroy(_root);
        _root = null;
        _map = null;
        _close = null;
        _grab = null;
        _hall = false;
        Desks.Clear(); // 船と一緒に消える
        _desk = null;
        SkyMeeting.Drop(_standArt);
        _standArt = null;
        if (_deskArt) Object.Destroy(_deskArt); // 絵は枠と同じ物
        _deskArt = null;
        Keys.Clear();
        Faces.Clear();
        foreach (var sp in Parts) if (sp) Object.Destroy(sp);
        Array.Clear(Parts, 0, Parts.Length);
        SkyMeeting.Drop(_sheet);
        SkyMeeting.Drop(_frame);
        SkyMeeting.Drop(_penArt);
        SkyMeeting.Drop(_smudge);
        _sheet = _frame = _penArt = _smudge = null;
    }

    // 呼ばれた: 何も開いていなければモニターを出す。チャットを書いている途中なら、邪魔せずチャットへ知らせる
    internal static void Called()
    {
        var chat = Vanilla.Chat;
        if (chat && chat.IsOpenOrOpening) PortKit.Notice(new Text("Sky.Chart.CalledChat").ToString());
        else _wantOpen = true;
        if (_board != SkyChart.Now) Turn(SkyChart.Now); // 答えを書く板を出す
    }

    // ---- 試合中に開けるモニター ----

    // 大広間は奥の壁の東の端の画面・ほかは半鐘の隣に立てた台
    private const float DeskX = -11.24f, DeskFoot = 44.2f, DeskUp = 1.02f, DeskReach = 1.25f, DeskPpu = 1000f;
    private const float StandPpu = 100f, StandFoot = 0.14f / 1.74f, StandHalf = 0.6f, StandDepth = 0.2f, StandDx = 1.4f;

    internal static void PutDesks(GameObject root, ShipStatus ship)
    {
        MapConsole like = null;
        foreach (var c in ship.GetComponentsInChildren<MapConsole>(true)) if (c && !IsDesk(c)) { like = c; break; }
        if (!like || !Art()) return;
        var tex = _frame.texture;
        _deskArt = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), FxMath.V2(0.5f, 0.5f), DeskPpu, 0, SpriteMeshType.FullRect);
        PutDesk(root, like, "Hall", DeskX, DeskFoot, _deskArt, DeskUp);
        _standArt = Load("ath_moni_dai", StandPpu, 0.5f, StandFoot);
        if (!_standArt) return;
        foreach (var (name, x, y) in SkyMeeting.Stands())
        {
            if (name == "Plaza") continue; // 会議の後に全員が並ぶ所。置くと、会議中の書き換えの汚れが、解散する前に全員に見つかる
            var go = PutDesk(root, like, name, x + StandDx, y, _standArt, 0f);
            // 台の足元は通れない。使えるかを測る点 (台の位置) は線の手前に残す
            var foot = new GameObject("Foot") { layer = root.layer };
            foot.transform.SetParent(go.transform, false);
            foot.transform.localPosition = FxMath.V3(0f, 0.09f, 0f);
            foot.AddComponent<EdgeCollider2D>().points = new Vector2[] { new(-StandHalf, 0f), new(StandHalf, 0f), new(StandHalf, StandDepth), new(-StandHalf, StandDepth), new(-StandHalf, 0f) };
        }
    }

    private static GameObject PutDesk(GameObject root, MapConsole like, string name, float x, float foot, Sprite sp, float up)
    {
        var go = new GameObject("SkyMonitorDesk" + name) { layer = like.gameObject.layer };
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3(x, foot - 0.06f, (foot + 0.3636f) / 1000f);
        var art = Piece(go.transform, "Art", sp, 0f, up, 0f);
        art.gameObject.layer = root.layer;
        if (like.Image) art.sharedMaterial = like.Image.sharedMaterial;
        var hit = go.AddComponent<CircleCollider2D>();
        hit.isTrigger = true;
        hit.radius = 0.5f;
        var desk = go.AddComponent<MapConsole>();
        desk.Image = art;
        desk.useIcon = ImageNames.UseButton;
        desk.usableDistance = DeskReach;
        Desks.Add(desk);
        return go;
    }

    internal static bool IsDesk(MapConsole c)
    {
        if (!c) return false;
        foreach (var d in Desks) if (d && d.Pointer == c.Pointer) return true;
        return false;
    }

    // 前の会議の記録ができてから使える。死んだ人と、モニターなしの設定の時は使えない
    internal static bool DeskOpen => SkyChart.Enabled && SkyChart.Era > 0 && PortKit.Alive(PlayerControl.LocalPlayer);

    internal static void UseDesk(MapConsole c)
    {
        var lp = PlayerControl.LocalPlayer;
        var hud = Vanilla.Hud;
        if (!hud || !lp || lp.Data == null || !DeskOpen || MeetingHud.Instance) return;
        c.CanUse(lp.Data, out bool can, out _);
        if (!can) return;
        lp.NetTransform.Halt();
        _desk = c;
        _hall = true;
        _mask = Self;
        _picking = _memo = false;
        _tool = Pen;
        _board = SkyChart.Last;
        hud.ToggleMapVisible(new MapOptions { Mode = MapOptions.Modes.Normal });
        if (!IsOpen) _hall = false;
    }

    // 見る板を替える
    private static void Turn(int board)
    {
        _board = board;
        _memo = false;
        _pressed = false;
        LetGo();
        if (board != SkyChart.Plan && _tool == FlagKey) _tool = Pen;
        if (!IsOpen) return;
        Menu.MeetingMemo.OnMonitor(_map, false);
        ShowInk();
        Keys_();
        Faces_();
    }

    // ---- 組み立て ----

    private static Sprite Load(string name, float ppu, float px, float py) => ButtonIcons.Decode("MapArt", name, ppu, FxMath.V2(px, py));

    private static bool Art()
    {
        if (_sheet && _frame) return true;
        _frame = Load("ath_moni_waku", 100f, 0.5f, 0.5f);
        _penArt = Load("ath_moni_fude", 150f, 0.5f, 0.1f / 1.5f); // 原点 = ペンの先
        _sheet = Load("ath_moni_buhin", PartPpu, 0f, 0f);
        if (!_sheet || !_frame) return false;
        for (int i = 0; i < Parts.Length; i++)
            Parts[i] = Sprite.Create(_sheet.texture, new Rect(i * Cell, 0f, Cell, Cell), FxMath.V2(0.5f, 0.5f), PartPpu, 0, SpriteMeshType.FullRect);
        foreach (var sp in Parts) sp.hideFlags = HideFlags.HideAndDontSave;
        return true;
    }

    internal static SpriteRenderer Quad(Transform parent, string name, Color color, float w, float h, float z)
    {
        if (!_white)
        {
            var tex = Texture2D.whiteTexture;
            _white = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), FxMath.V2(0.5f, 0.5f), tex.width);
            _white.hideFlags = HideFlags.HideAndDontSave;
        }
        var sr = Piece(parent, name, _white, 0f, 0f, z);
        sr.color = color;
        sr.transform.localScale = FxMath.V3(w, h, 1f);
        return sr;
    }

    private static SpriteRenderer Piece(Transform parent, string name, Sprite sp, float x, float y, float z, float scale = 1f)
    {
        var go = new GameObject(name) { layer = parent.gameObject.layer };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = FxMath.V3(x, y, z);
        go.transform.localScale = FxMath.V3(scale, scale, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        return sr;
    }

    private static PassiveButton Button(GameObject go, float w, float h, Action act)
    {
        var box = go.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        box.size = FxMath.V2(w, h);
        var b = go.AddComponent<PassiveButton>();
        b.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
        b.OnMouseOver = new UnityEvent();
        b.OnMouseOut = new UnityEvent();
        if (act != null) b.OnClick.AddListener((UnityAction)act);
        if (act != null && UiAssets.ClickSound) b.ClickSound = UiAssets.ClickSound;
        return b;
    }

    // SkyMap が地図を開くたびに呼ぶ。true = モニターの形で出す
    internal static bool Show(MapBehaviour map)
    {
        if (!Wanted || !Art())
        {
            if (_root) _root.SetActive(false);
            if (_close) _close.localPosition = _closeWas;
            if (_rise < 1f && _map) { _rise = 1f; Rise(); } // せり上がる途中で閉じていた
            foreach (var t in Counts) Put(t, "");
            _hall = false;
            return false;
        }
        if (!_root || _map != map) Build(map);
        bool was = _root.activeSelf;
        _root.SetActive(true);
        if (_close) _close.localPosition = FxMath.V3(X0 + 0.36f, Y1 - 0.36f, _closeWas.z);
        if (map.taskOverlay) map.taskOverlay.Hide(); // 任務の「！」は、置いた印と紛らわしい
        _pressed = false;
        if (!was || _rise >= 1f) _rise = 0f;
        Rise();
        Faces_();
        Keys_();
        return true;
    }

    private static void Build(MapBehaviour map)
    {
        if (_root) Object.Destroy(_root);
        Keys.Clear();
        Faces.Clear();
        _facesFor = -1;
        _map = map;
        _root = new GameObject("MrpSkyMonitor") { layer = map.gameObject.layer };
        var t = _root.transform;
        t.SetParent(map.transform, false);
        _close = map.transform.Find("CloseButton");
        if (_close) _closeWas = _close.localPosition;
        var src = Like;

        Quad(t, "Screen", FxMath.Rgba(0.025f, 0.05f, 0.075f, 1f), 15f, 7f, -0.4f);
        Piece(t, "Frame", _frame, 0f, 0f, FrameZ);
        var glass = new GameObject("Glass") { layer = _root.layer };
        glass.transform.SetParent(t, false);
        glass.transform.localPosition = FxMath.V3((X0 + X1) * 0.5f, (Y0 + Y1) * 0.5f, -2.1f);
        _glass = Button(glass, X1 - X0, Y1 - Y0, null);
        // 縁の下の投票の画面へ、押しを通さない
        var wall = new GameObject("Wall") { layer = _root.layer };
        wall.transform.SetParent(t, false);
        wall.transform.localPosition = FxMath.V3(0f, 0f, -1.9f);
        Button(wall, 16f, 7f, null);

        foreach (int i in new[] { SkyChart.Last, SkyChart.Now, SkyChart.Plan })
        {
            int board = i;
            var back = Quad(t, "Board" + i, Color.white, 1.04f, 0.36f, -2.3f);
            var word = FlightHud.Label(src, back.transform, FxMath.V3(0f, 0f, -0.05f), 1f, 0.3f, 1.5f, TextAlignmentOptions.Center);
            word.transform.localScale = FxMath.V3(1f / 1.04f, 1f / 0.36f, 1f);
            word.enableAutoSizing = true;
            word.fontSizeMin = 0.6f;
            word.fontSizeMax = 1.5f;
            word.text = new Text("Sky.Board." + BoardText[i]).ToString();
            Button(back.gameObject, 1f, 1f, () => Turn(board));
            Boards[i] = (back, word);
        }

        for (int i = 0; i < KeyArt.Length; i++)
        {
            int tool = i;
            var cap = Piece(t, "Key" + i, Parts[(int)Part.Key], KeyX + i * KeyStep, KeyY, KeyZ, 0.9f);
            var icon = Piece(cap.transform, "Icon", Parts[(int)KeyArt[i]], 0f, 0.08f, -0.02f, 0.9f);
            var text = FlightHud.Label(src, cap.transform, FxMath.V3(0f, -0.255f, -0.03f), 0.76f, 0.24f, 1.25f, TextAlignmentOptions.Center);
            text.enableAutoSizing = true;
            text.fontSizeMin = 0.5f;
            text.fontSizeMax = 1.25f;
            text.text = new Text("Sky.Chart." + KeyText[i]).ToString();
            Button(cap.gameObject, 0.8f, 0.84f, () => Press(tool));
            Keys.Add(new Key { Tool = i, Cap = cap, Icon = icon, Text = text, At = cap.transform });
        }

        // 呼ばれた時だけ出す返事のボタン
        var plate = Quad(t, "Forget", FxMath.Rgba(0.82f, 0.62f, 0.27f, 1f), 1f, 1f, 0f);
        var box = new GameObject("ForgetButton") { layer = _root.layer };
        box.transform.SetParent(t, false);
        box.transform.localPosition = FxMath.V3(2.98f, KeyY, -5f);
        plate.transform.SetParent(box.transform, false);
        plate.transform.localPosition = FxMath.V3(0f, 0f, 0.02f);
        plate.transform.localScale = FxMath.V3(1.66f, 0.56f, 1f);
        Quad(box.transform, "In", FxMath.Rgba(0.36f, 0.12f, 0.1f, 1f), 1.6f, 0.5f, 0.01f);
        FlightHud.Label(src, box.transform, FxMath.V3(0f, 0f, -0.01f), 1.56f, 0.4f, 1.5f, TextAlignmentOptions.Center).text = new Text("Sky.Chart.Forgot").ToString();
        _forget = Button(box, 1.7f, 0.7f, SkyChart.Forget);

        _timer = FlightHud.Label(src, t, FxMath.V3(-2.65f, Y1 - 0.2f, -2.05f), 2.9f, 0.3f, 1.3f, TextAlignmentOptions.Left);
        _hint = FlightHud.Label(src, t, FxMath.V3(4.53f, 2.02f + 0.02f, KeyZ), 1.2f, 0.26f, 0.95f, TextAlignmentOptions.Center);
        _hint.enableAutoSizing = true;
        _hint.fontSizeMin = 0.5f;
        _hint.fontSizeMax = 0.95f;

        // 自分の手とペン
        var hand = new GameObject("Hand") { layer = _root.layer };
        _hand = hand.transform;
        _hand.SetParent(t, false);
        Piece(_hand, "Pen", _penArt, 0f, 0f, 0.01f);
        _fist = SkyBell.Fist(_hand, map.HerePoint);
        if (_fist) { _fist.transform.localPosition = FxMath.V3(0.36f, 0.6f, 0f); _fist.transform.localRotation = FxMath.RotZ(-32f); _fist.transform.localScale = FxMath.V3(0.8f, 0.8f, 1f); }
        DrawAll();
    }

    // ---- 道具 ----

    private static void Press(int tool)
    {
        if (!SkyChart.CanTouch && tool != MemoKey) return;
        if (tool == MaskKey)
        {
            if (!SkyChart.LocalRewriter) return;
            if (_mask != Self || _picking) { _mask = Self; _picking = false; }
            else if (SkyChart.RewritesLeft > 0 || InHall) _picking = true;
            _memo = false;
        }
        else if (tool == MemoKey) { _memo = !_memo; _picking = false; }
        else
        {
            _tool = tool;
            _memo = false;
            if (NeedsMask) _picking = true;
        }
        Menu.MeetingMemo.OnMonitor(_map, _memo);
        ShowInk();
        Keys_();
        Faces_();
    }

    private static void PressFace(byte id)
    {
        if (_picking)
        {
            var lp = PlayerControl.LocalPlayer;
            if (!lp || lp.PlayerId == id || !CanBe(id)) return;
            _mask = id;
            _picking = false;
        }
        else SkyChart.AskFor(id);
        Keys_();
        Faces_();
    }

    // 自分の字では書けない板 (前回の記録・大広間) で、誰の字で書くかをまだ選んでいない
    private static bool NeedsMask => _mask == Self && _tool < Eraser && SkyChart.LocalRewriter && (InHall || _board == SkyChart.Last);
    // なりすませる相手。前に書かれた物の中になら、もう死んだ人の字も混ぜられる
    private static bool CanBe(byte id) => InHall || _board == SkyChart.Last || Living(id);
    private static bool Living(byte id) => GameData.Instance && GameData.Instance.GetPlayerById(id) is { } p && p != null && !p.IsDead && !p.Disconnected;

    // 字は変わった時だけ書く (同じ字でも、書くたびに組み直しになる)
    private static void Put(TextMeshPro t, string s) { if (t && t.text != s) t.text = s; }

    private static void Keys_()
    {
        _glass.gameObject.SetActive(!_memo); // メモの間は、押しをメモの層へ通す
        bool write = SkyChart.CanWrite, touch = SkyChart.CanTouch, rewriter = SkyChart.LocalRewriter, hall = InHall;
        bool past = hall || _board == SkyChart.Last; // 自分の字では書き足せない
        int left = SkyChart.RewritesLeft, n = 0;
        bool called = write && SkyChart.Of(PlayerControl.LocalPlayer.PlayerId) == SkyChart.Reply.Asked;
        if (_forget) _forget.gameObject.SetActive(called);
        bool Shown(int tool) => tool switch
        {
            MemoKey => !hall,
            MaskKey or MoveKey => rewriter,
            DenyKey => !hall,
            Eraser => !past || rewriter,
            FlagKey => _board == SkyChart.Plan && (!hall || rewriter),
            _ => !past || rewriter,
        };
        foreach (int tool in KeyOrder) if (Shown(tool)) n++;
        // 道具が多い時と「覚えていない」が出ている時は、間を詰めて並べる
        float step = FxMath.Min(KeyStep, ((called ? 1.72f : 3.42f) - KeyX) / Math.Max(1, n - 1)), size = 0.9f * step / KeyStep;
        int at = 0;
        foreach (int tool in KeyOrder)
        {
            var k = Keys[tool];
            bool shown = Shown(tool), mask = tool == MaskKey;
            k.At.gameObject.SetActive(shown);
            if (!shown) continue;
            bool on = mask ? _picking || _mask != Self : tool == MemoKey ? _memo : !_memo && tool == _tool;
            bool can = tool == MemoKey || (mask ? touch && (on || left > 0) : tool == MoveKey ? touch && left > 0 : tool == DenyKey ? write : touch && (!past || left > 0));
            k.Cap.color = on ? FxMath.Rgba(1f, 0.78f, 0.35f) : can ? FxMath.Rgba(0.8f, 0.8f, 0.8f) : FxMath.Rgba(0.35f, 0.35f, 0.35f);
            k.Icon.color = can ? Color.white : FxMath.Rgba(0.5f, 0.5f, 0.5f);
            k.At.localPosition = FxMath.V3(KeyX + at++ * step, on ? KeyY - 0.035f : KeyY, KeyZ); // 押し込まれた所で止まる
            k.At.localScale = FxMath.V3(size, size, 1f);
            string word = new Text((_board == SkyChart.Plan && tool < Eraser ? "Sky.Plan." : "Sky.Chart.") + KeyText[tool]).ToString();
            Put(k.Text, mask && !hall ? word + " " + left : word);
        }
        foreach (int i in new[] { SkyChart.Last, SkyChart.Now, SkyChart.Plan })
        {
            var (back, word) = Boards[i];
            if (!back) continue;
            bool has = i switch { SkyChart.Now => !hall, SkyChart.Last => hall || SkyChart.Era > 1, _ => true };
            back.gameObject.SetActive(has);
            bool on = !_memo && i == _board;
            back.transform.localPosition = FxMath.V3(BoardX - 1.1f * (i == SkyChart.Plan ? 0 : i == SkyChart.Now || hall ? 1 : 2), Y1 - 0.24f, -2.3f);
            back.color = on ? FxMath.Rgba(0.82f, 0.62f, 0.27f, 1f) : FxMath.Rgba(0.1f, 0.16f, 0.22f, 0.95f);
            word.color = on ? Color.white : FxMath.Rgba(0.7f, 0.76f, 0.82f);
        }
        Put(_hint, _picking ? new Text("Sky.Chart.PickMask").ToString() : hall ? "" : new Text("Sky.Chart.AskLeft").With("n", SkyChart.AsksLeft).ToString());
        int who = _mask != Self ? _mask : PlayerControl.LocalPlayer ? PlayerControl.LocalPlayer.PlayerId : 0;
        if (_fist) Paint(_fist, (byte)who);
    }

    // ---- 顔ぶれ ----

    private static void Faces_()
    {
        if (!_root || !GameData.Instance) return;
        int n = 0;
        foreach (var p in GameData.Instance.AllPlayers) if (p != null && !p.Disconnected) n++;
        if (_facesFor != n)
        {
            foreach (var f in Faces) { Bare(f.Crew); if (f.Back) Object.Destroy(f.Back.gameObject); }
            Faces.Clear();
            _facesFor = n;
            int i = 0;
            // 15 人を超える部屋では詰めて並べる
            int rows = Math.Max(FaceRows, (n + 1) / 2);
            float step = FaceStepY * FaceRows / rows, scale = (float)FaceRows / rows;
            foreach (var p in GameData.Instance.AllPlayers)
            {
                if (p == null || p.Disconnected) continue;
                byte id = p.PlayerId;
                var back = Quad(_root.transform, "Face" + id, Color.clear, 1f, 1f, 0f);
                back.transform.localPosition = FxMath.V3(FaceX + i / rows * FaceStepX, FaceY - i % rows * step, KeyZ);
                back.transform.localScale = FxMath.V3(0.47f * scale, 0.45f * scale, 1f);
                var crew = Crew(back.transform, id, 0f, 0.09f, -0.02f, 1f);
                if (crew) crew.transform.localScale = FxMath.V3(1.05f / 0.47f, 1.05f / 0.45f, 1f);
                var text = FlightHud.Label(Like, back.transform, FxMath.V3(0f, -0.33f, -0.03f), 0.49f, 0.17f, 1f, TextAlignmentOptions.Center);
                text.transform.localScale = FxMath.V3(1f / 0.47f, 1f / 0.45f, 1f);
                text.enableAutoSizing = true;
                text.fontSizeMin = 0.4f;
                text.fontSizeMax = 1f;
                Button(back.gameObject, 1f, 1f, () => PressFace(id));
                Faces.Add(new Face { Id = id, Back = back, Crew = crew, Text = text });
                i++;
            }
        }
        var lp = PlayerControl.LocalPlayer;
        foreach (var f in Faces)
        {
            var info = GameData.Instance.GetPlayerById(f.Id);
            bool dead = info == null || info.IsDead || info.Disconnected, me = lp && lp.PlayerId == f.Id;
            var r = SkyChart.Of(f.Id);
            bool can = _picking ? !me && CanBe(f.Id) : SkyChart.CanAsk(f.Id);
            if (f.Crew) f.Crew.color = FxMath.Rgba(1f, 1f, 1f, dead ? 0.25f : 1f);
            Put(f.Text, dead ? "" : Word(r));
            f.Text.color = Tone(r);
            f.Back.color = f.Id == _mask ? FxMath.Rgba(0.85f, 0.25f, 0.2f, 0.8f) : r == SkyChart.Reply.Asked ? FxMath.Rgba(0.85f, 0.62f, 0.2f, 0.55f) : FxMath.Rgba(1f, 1f, 1f, can ? 0.16f : 0.04f);
        }
    }

    internal static string Word(SkyChart.Reply r) => r == SkyChart.Reply.None ? "" : new Text("Sky.Reply." + r).ToString();
    internal static Color Tone(SkyChart.Reply r) => r switch
    {
        SkyChart.Reply.Wrote => FxMath.Rgba(0.55f, 0.95f, 0.6f),
        SkyChart.Reply.Asked => FxMath.Rgba(1f, 0.85f, 0.4f),
        SkyChart.Reply.Forgot => FxMath.Rgba(0.75f, 0.8f, 0.95f),
        _ => FxMath.Rgba(1f, 0.45f, 0.4f),
    };

    private static SpriteRenderer Crew(Transform parent, byte id, float x, float y, float z, float scale)
    {
        var like = SkyMap.HerePoint;
        if (!like) return null;
        var sr = Object.Instantiate(like, parent);
        sr.name = "Crew";
        sr.gameObject.SetActive(true);
        sr.enabled = true;
        var pulse = sr.GetComponent<AlphaPulse>();
        if (pulse) Object.Destroy(pulse);
        sr.color = Color.white;
        sr.transform.localPosition = FxMath.V3(x, y, z);
        sr.transform.localRotation = FxMath.RotZ(0f);
        sr.transform.localScale = FxMath.V3(scale, scale, 1f);
        Paint(sr, id);
        return sr;
    }

    // 体の色を付けると本編が材質を複製するので、絵を捨てる前に一緒に捨てる
    private static void Bare(SpriteRenderer sr)
    {
        var like = SkyMap.HerePoint;
        var m = sr ? sr.sharedMaterial : null;
        if (m && m.name.EndsWith("(Instance)") && (!like || like.sharedMaterial.Pointer != m.Pointer)) Object.Destroy(m);
    }

    private static void Paint(SpriteRenderer sr, byte id)
    {
        int c = ColorOf(id);
        if (c >= 0 && c < Palette.PlayerColors.Length) PlayerMaterial.SetColors(c, sr);
    }

    private static int ColorOf(byte id)
    {
        var info = GameData.Instance ? GameData.Instance.GetPlayerById(id) : null;
        return info != null ? info.DefaultOutfit.ColorId : -1;
    }

    private static Color Tint(byte id)
    {
        int c = ColorOf(id);
        if (c < 0 || c >= Palette.PlayerColors.Length) return Color.white;
        Color32 k = Palette.PlayerColors[c];
        return new Color(k.r / 255f, k.g / 255f, k.b / 255f, 1f);
    }

    // ---- 書いた物を頁に載せる ----

    // 地図の絵を組み直した時
    internal static void DrawAll()
    {
        foreach (var k in SkyChart.All) Draw(k);
        foreach (var k in SkyChart.Scars) Draw(k);
    }

    internal static void Redraw()
    {
        foreach (var k in SkyChart.All) if (!k.Stale) Erase(k);
        foreach (var k in SkyChart.Scars) if (!k.Stale) Erase(k);
        DrawAll();
    }

    internal static void Renew(SkyChart.Ink k)
    {
        Erase(k);
        Draw(k);
    }

    // 書き換えられた物は、その人がその頁から目を離した時に画面へ出す (変わる所は誰にも見えない)
    private static bool Watched(SkyChart.Ink k) => _map ? _map.IsOpen && Seen(k) : MapBehaviour.Instance && MapBehaviour.Instance.IsOpen;

    private static void Settle()
    {
        for (int i = SkyChart.Ghosts.Count - 1; i >= 0; i--)
        {
            var k = SkyChart.Ghosts[i];
            if (Watched(k)) continue;
            Erase(k);
            SkyChart.Ghosts.RemoveAt(i);
        }
        Settle(SkyChart.All);
        Settle(SkyChart.Scars);
    }

    private static void Settle(List<SkyChart.Ink> list)
    {
        foreach (var k in list)
        {
            if (!k.Stale || !k.Done || Watched(k)) continue;
            k.Stale = false;
            k.Was = null;
            Renew(k);
        }
    }

    private static float Fade(SkyChart.Ink k) => SkyChart.Old(k) ? 0.4f : k.Plan && !SkyChart.InMeeting && !_hall ? 0.7f : 1f;
    // 消しゴムでこすれた汚れ。向きは場所から決める (元が線か印かは分からない)
    private static void Smudge(Transform parent, Vector2 at, float s)
    {
        if (!_smudge) _smudge = Load("ath_moni_yogore", 200f, 0.5f, 0.5f);
        if (!_smudge) return;
        float size = SmudgeW / (_smudge.bounds.size.x * s);
        var sr = Piece(parent, "Smudge", _smudge, at.x, at.y, 0f);
        sr.color = FxMath.Rgba(1f, 1f, 1f, 0.6f);
        sr.transform.localScale = FxMath.V3(size, size, 1f);
        sr.transform.localRotation = FxMath.RotZ((at.x * 37f + at.y * 61f) % 50f - 25f);
    }

    private static Color Thin(Color c, float a) { c.a *= a; return c; }

    internal static void Erase(SkyChart.Ink k)
    {
        if (k.Tip && k.Tip.TryGetComponent<SpriteRenderer>(out var crew)) Bare(crew);
        if (k.Go) Object.Destroy(k.Go);
        k.Go = null;
        k.Body = k.Edge = null;
        k.Tip = null;
    }

    private static LineRenderer Stroke(Transform parent, string name, Color c, float w, float z)
    {
        if (!_lineMat) _lineMat = new Material(Shader.Find("Sprites/Default")) { hideFlags = HideFlags.HideAndDontSave };
        var go = new GameObject(name) { layer = parent.gameObject.layer };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        var lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.sharedMaterial = _lineMat;
        lr.startWidth = lr.endWidth = w;
        lr.startColor = lr.endColor = c;
        lr.numCapVertices = lr.numCornerVertices = 3;
        lr.alignment = LineAlignment.TransformZ;
        return lr;
    }

    internal static void Draw(SkyChart.Ink k)
    {
        var page = SkyMap.Paper(k.Page);
        if (k.Stale || !page || k.At.Count == 0 || !Art()) return; // 地図をまだ 1 度も開いていない。開いた時にまとめて載せる
        float s = SkyMap.PaperScale(k.Page); // 頁の長さ 1 が、地図の長さでいくつか
        var end = k.At[^1];
        float fade = Fade(k);
        if (!k.Go)
        {
            k.Go = new GameObject("MrpInk") { layer = page.gameObject.layer };
            k.Go.transform.SetParent(page, false);
            k.Go.transform.localPosition = FxMath.V3(0f, 0f, InkZ);
            if (k.Scar) Smudge(k.Go.transform, end, s);
            else if (k.Kind is SkyChart.Line or SkyChart.Here)
            {
                var crew = Crew(k.Go.transform, k.As, 0f, 0f, TipZ - InkZ, (k.Kind == SkyChart.Here ? 1.2f : 0.85f) / s);
                if (crew) crew.color = Thin(Color.white, fade);
                k.Tip = crew ? crew.transform : null;
            }
            else
            {
                var disc = Piece(k.Go.transform, "Mark", Parts[(int)Part.Disc], end.x, end.y, TipZ - InkZ, 0.72f / s);
                disc.color = Thin(Tint(k.As), fade);
                Piece(disc.transform, "In", Parts[(int)Part.Disc], 0f, 0f, -0.005f, 0.8f).color = Thin(Color.white, fade); // 縁だけが体の色
                Piece(disc.transform, "Icon", Parts[(int)Part.Alert + k.Kind - 1], 0f, 0f, -0.01f, 0.78f).color = Thin(Color.white, fade);
                k.Tip = disc.transform;
            }
            ShowDenied(k);
            k.Go.SetActive(Seen(k));
        }
        if (k.Tip) k.Tip.localPosition = FxMath.V3(end.x, end.y, TipZ - InkZ);
        if (k.Scar || k.Kind != SkyChart.Line || k.At.Count < 2) return;
        if (!k.Body)
        {
            k.Edge = Stroke(k.Go.transform, "Edge", FxMath.Rgba(1f, 1f, 1f, 0.95f * fade), EdgeW / s, 0.01f);
            k.Body = Stroke(k.Go.transform, "Line", Thin(Tint(k.As), fade), PenW / s, 0f);
        }
        int was = k.Body.positionCount, n = k.At.Count;
        k.Body.positionCount = k.Edge.positionCount = n;
        for (int i = was <= n ? was : 0; i < n; i++)
        {
            var p = FxMath.V3(k.At[i].x, k.At[i].y, 0f);
            k.Body.SetPosition(i, p);
            k.Edge.SetPosition(i, p);
        }
    }

    // 字の持ち主が「自分の字ではない」と言っている印。書き換えられてまだ画面に出していない物は、見えている所に付ける
    internal static void ShowDenied(SkyChart.Ink k)
    {
        if (!k.Go) return;
        var was = k.Go.transform.Find("Denied");
        if (was) { was.name = "Gone"; Object.Destroy(was.gameObject); }
        if (!k.Denied) return;
        var at = k.Was ?? k.At;
        var mid = at[at.Count / 2];
        float s = SkyMap.PaperScale(k.Page);
        Piece(k.Go.transform, "Denied", Parts[(int)Part.Deny], mid.x, mid.y + (k.Kind == SkyChart.Line ? 0f : 0.34f / s), TipZ - InkZ - 0.03f, 0.9f / s);
    }

    // 左の小さな絵に、その階に書かれた数を出す (ほかの階に書かれたことに気づけるように)
    private static readonly TextMeshPro[] Counts = new TextMeshPro[8];

    private static void Count()
    {
        for (int i = 0; i < SkyMap.PageCount; i++)
        {
            int n = 0;
            if (!_memo) foreach (var k in SkyChart.All) if (k.Page == i && k.Go && SkyChart.BoardOf(k) == _board) n++; // 画面に出ている物だけ
            // 消されたのにまだ画面にある物も数える (数だけ先に減ると、書き換えに気づかれる)
            if (!_memo) foreach (var k in SkyChart.Ghosts) if (k.Page == i && k.Go && SkyChart.BoardOf(k) == _board) n++;
            if (!Counts[i])
            {
                var tab = n > 0 ? SkyMap.Tab(i) : null;
                if (!tab) continue;
                Counts[i] = FlightHud.Label(Like, tab, FxMath.V3(0.5f, 0.3f, -0.2f), 0.4f, 0.3f, 2f, TextAlignmentOptions.Center);
                Counts[i].color = FxMath.Rgba(1f, 0.85f, 0.3f);
            }
            Put(Counts[i], n > 0 ? n.ToString() : "");
        }
    }

    // モニターでは選んだ板の物・試合中の手元の地図では作戦だけ
    private static bool Seen(SkyChart.Ink k) => !_memo && SkyMap.Shows(k.Page) && SkyChart.BoardOf(k) == (Wanted ? _board : SkyChart.Plan) && (!k.Scar || _hall && !MeetingHud.Instance);

    // 見る階・メモとの切り替えに合わせて出し入れする
    internal static void ShowInk()
    {
        Settle();
        foreach (var k in SkyChart.All) if (k.Go) k.Go.SetActive(Seen(k));
        foreach (var k in SkyChart.Scars) if (k.Go) k.Go.SetActive(Seen(k));
        foreach (var k in SkyChart.Ghosts) if (k.Go) k.Go.SetActive(Seen(k));
    }

    // ---- 毎フレーム ----

    private static void Rise()
    {
        float e = 1f - _rise;
        e = e * e * e;
        var p = _map.transform.localPosition;
        _map.transform.localPosition = FxMath.V3(p.x, -6.2f * e, p.z);
    }

    internal static void Tick()
    {
        if (_wantOpen)
        {
            _wantOpen = false;
            var hud = Vanilla.Hud;
            if (hud && Wanted && !IsOpen && !Minigame.Instance) { Autos++; hud.ToggleMapVisible(new MapOptions { Mode = MapOptions.Modes.Normal }); }
        }
        Settle();
        TickCards();
        if (_hall && (!IsOpen || MeetingHud.Instance || !PortKit.Alive(PlayerControl.LocalPlayer) || RewindPlayback.Active || TooFar())) LeaveHall();
        if (!IsOpen) { if (_pressed) Release(false); return; }
        if (_rise < 1f)
        {
            _rise = FxMath.Min(1f, _rise + Time.unscaledDeltaTime / RiseSec);
            Rise();
        }
        if (_seen != SkyChart.Changed || --_slow <= 0)
        {
            _seen = SkyChart.Changed;
            _slow = 20;
            if (_mask != Self && !SkyChart.Writing && (SkyChart.RewritesLeft <= 0 && !InHall || !CanBe(_mask))) _mask = Self;
            Keys_();
            Faces_();
            Count();
            var timer = MeetingHud.Instance ? MeetingHud.Instance.TimerText : null;
            Put(_timer, timer ? timer.text : "");
        }
        Hands();
    }

    private static int _seen;

    // 運ばれたり落とされたりして、モニターの前にいなくなった
    private static bool TooFar()
    {
        if (!_desk) return true;
        Vector3 a = _desk.transform.position, b = PlayerControl.LocalPlayer.transform.position;
        float dx = a.x - b.x, dy = a.y - b.y;
        return dx * dx + dy * dy > 4f;
    }

    private static void LeaveHall()
    {
        if (_pressed) Release(false);
        bool open = IsOpen && !MeetingHud.Instance;
        _hall = false;
        if (open) _map.Close();
    }

    private static void Hands()
    {
        if (_hand.gameObject.activeSelf == _memo) _hand.gameObject.SetActive(!_memo);
        if (_memo) { _pressed = false; return; } // 指はメモの層が読む
        OneFinger.Read(_pressed);
        var cam = Camera.main;
        if (!cam) return;
        Vector3 w = cam.ScreenToWorldPoint(OneFinger.Pos), l = _root.transform.InverseTransformPoint(w);
        bool inside = l.x > X0 && l.x < X1 && l.y > Y0 && l.y < Y1;
        bool can = SkyChart.CanTouch;
        bool show = can && inside && (!OperatingSystem.IsAndroid() || OneFinger.Held);
        float rx = show ? l.x : 2.9f, ry = show ? l.y : -2.35f; // 使わない間は、手元に下ろしておく
        var h = _hand.localPosition;
        float k = show && _pressed ? 1f : FxMath.Min(1f, Time.unscaledDeltaTime * (show ? 40f : 9f));
        _hand.localPosition = FxMath.V3(h.x + (rx - h.x) * k, h.y + (ry - h.y) * k, -9f);
        if (!can) { if (_pressed) Release(false); return; }

        if (OneFinger.Down && !_picking && PointerHit.IsTop(_glass)) 
        {
            _pressed = true;
            _moved = false;
            _downAt = FxMath.V2(w.x, w.y);
            if (_tool == MoveKey && SkyChart.RewritesLeft > 0) _grab = Hit(w, SkyChart.CanMove);
            if (_grab != null) SkyMap.PaperAt(w, _grab.Page, out _, out _grabFrom);
            return;
        }
        if (!_pressed) return;
        if (!OneFinger.Held) { Release(true); return; }
        float dx = w.x - _downAt.x, dy = w.y - _downAt.y;
        if (!_moved && dx * dx + dy * dy > 0.0064f)
        {
            _moved = true;
            if (_tool == Pen && SkyMap.PaperAt(FxMath.V3(_downAt.x, _downAt.y, 0f), -1, out int page, out var at)) SkyChart.BeginLine(_mask, _board, page, at);
        }
        if (!_moved || !inside) return;
        if (_grab != null)
        {
            if (!SkyChart.All.Contains(_grab)) _grab = null; // 動かしている間に消された
            else if (SkyMap.PaperAt(w, _grab.Page, out _, out var to) && _grab.Go) _grab.Go.transform.localPosition = FxMath.V3(to.x - _grabFrom.x, to.y - _grabFrom.y, InkZ);
        }
        else if (_tool == Eraser) Rub(w);
        else if (SkyChart.Writing && SkyMap.PaperAt(w, SkyChart.WritingPage, out int on, out var q)) SkyChart.Extend(q, Step / SkyMap.PaperScale(on));
    }

    private static void Release(bool tap)
    {
        _pressed = false;
        if (SkyChart.Writing) { SkyChart.EndLine(); return; }
        if (_grab != null)
        {
            var k = _grab;
            var by = k.Go ? k.Go.transform.localPosition : default;
            LetGo();
            if (tap && _moved && SkyChart.All.Contains(k)) SkyChart.Shift(k, FxMath.V2(by.x, by.y));
            return;
        }
        if (!tap || _tool == MoveKey || _moved && _tool is (Pen or Eraser)) return;
        var at3 = FxMath.V3(_downAt.x, _downAt.y, 0f);
        if (_tool == Eraser) { Rub(at3); return; }
        if (_tool == DenyKey) { var k = Hit(at3, SkyChart.CanDeny); if (k != null) SkyChart.Deny(k); else DenyGhost(at3); return; }
        if (NeedsMask) { _picking = true; Keys_(); Faces_(); return; }
        if (SkyMap.PaperAt(at3, -1, out int page, out var at)) SkyChart.Place(_mask, _board, page, _tool == Pen ? SkyChart.Here : (byte)_tool, at);
    }

    // つかんだ物を元の所に戻して放す
    private static void LetGo()
    {
        if (_grab != null && _grab.Go) _grab.Go.transform.localPosition = FxMath.V3(0f, 0f, InkZ);
        _grab = null;
    }

    // 消しゴム: 自分の物と自分の字の物だけ。面を付けている間は、その人の字の物を消せる
    private static void Rub(Vector3 w)
    {
        byte who = _mask == Self ? PlayerControl.LocalPlayer.PlayerId : _mask;
        var k = Hit(w, q => q.As == who && SkyChart.CanErase(q));
        if (k != null) { SkyChart.EraseAt(k); return; }
        // もう誰かに消されているのに自分の画面に残っている物は、そのまま消えたように見せる
        for (int i = SkyChart.Ghosts.Count - 1; i >= 0; i--)
        {
            var g = SkyChart.Ghosts[i];
            if (_mask != Self || g.As != who || !Seen(g) || !Near(w, g)) continue;
            Erase(g);
            SkyChart.Ghosts.RemoveAt(i);
            return;
        }
    }

    // もう消されているのに自分の画面に残っている物を否認した: 印だけを付けて、消えていることに気づかせない
    private static void DenyGhost(Vector3 w)
    {
        foreach (var g in SkyChart.Ghosts)
        {
            if (!SkyChart.CanDeny(g) || !Seen(g) || !Near(w, g)) continue;
            g.Denied = !g.Denied;
            ShowDenied(g);
            return;
        }
    }

    // 押した所にある、画面に出ている物 (新しい物から)
    private static SkyChart.Ink Hit(Vector3 w, Func<SkyChart.Ink, bool> ok)
    {
        for (int i = SkyChart.All.Count - 1; i >= 0; i--)
        {
            var k = SkyChart.All[i];
            if (k.Go && Seen(k) && ok(k) && Near(w, k)) return k;
        }
        return null;
    }

    private static bool Near(Vector3 w, SkyChart.Ink k)
    {
        if (!SkyMap.PaperAt(w, k.Page, out _, out var p)) return false;
        var at = k.Was ?? k.At; // 動かされたことがまだ画面に出ていない物は、見えている所で
        float reach = GrabMap / SkyMap.PaperScale(k.Page), best = float.MaxValue;
        for (int n = 0; n < at.Count; n++)
        {
            float d = n == 0 ? Dist2(p, at[0], at[0]) : Dist2(p, at[n - 1], at[n]);
            if (d < best) best = d;
        }
        return best <= reach * reach;
    }

    private static float Dist2(Vector2 p, Vector2 a, Vector2 b)
    {
        float vx = b.x - a.x, vy = b.y - a.y, wx = p.x - a.x, wy = p.y - a.y, l2 = vx * vx + vy * vy;
        float t = l2 > 0f ? FxMath.Clamp01((wx * vx + wy * vy) / l2) : 0f, ex = wx - vx * t, ey = wy - vy * t;
        return ex * ex + ey * ey;
    }

    // ---- 投票の画面の名札にも、返事の状態を出す ----

    private static readonly Dictionary<byte, TextMeshPro> Cards = new();
    private static int _cards;

    private static void TickCards()
    {
        if (_cards == SkyChart.Changed) return;
        _cards = SkyChart.Changed;
        var hud = MeetingHud.Instance;
        if (!hud || !SkyChart.Enabled || hud.playerStates == null) { Cards.Clear(); return; }
        foreach (var s in hud.playerStates)
        {
            if (!s) continue;
            byte id = s.PlayerId.Value;
            var r = SkyChart.Of(id);
            if (!Cards.TryGetValue(id, out var t) || !t)
            {
                if (r == SkyChart.Reply.None) continue;
                t = Cards[id] = FlightHud.Label(hud.TimerText, s.transform, FxMath.V3(0.78f, -0.2f, -1.2f), 1f, 0.2f, 1.1f, TextAlignmentOptions.Right);
                t.gameObject.layer = s.gameObject.layer;
            }
            t.text = Word(r);
            t.color = Tone(r);
        }
    }

    // ---- 確かめ用 ----

    private static string Over() { var pm = PassiveButtonManager.InstanceExists ? PassiveButtonManager.Instance : null; return pm && pm.currentOver ? pm.currentOver.name : "-"; }

    internal static string Describe() => $"over={Over()} pressed={_pressed}/{_moved} held={OneFinger.Held} monitor={IsOpen} board={_board} hall={_hall} tool={_tool} mask={_mask} memo={_memo} pick={_picking} autos={Autos} said={SkyVoice.Said} \"{SkyVoice.Last}\"";

    internal static string Command(string[] a)
    {
        switch (a[0])
        {
            case "key" when a.Length >= 2: { int i = int.Parse(a[1]); if (!IsOpen || i >= Keys.Count) return "ERR chart closed"; Keys[i].Cap.GetComponent<PassiveButton>().OnClick.Invoke(); return null; }
            case "face" when a.Length >= 2: { foreach (var f in Faces) if (f.Id == byte.Parse(a[1])) f.Back.GetComponent<PassiveButton>().OnClick.Invoke(); return null; }
            case "board" when a.Length >= 2: Turn(int.Parse(a[1])); return null;
            case "desk": { int i = a.Length > 1 ? int.Parse(a[1]) : 0; if (i >= Desks.Count) return "ERR chart no desk"; Desks[i].Use(); return null; } // 0 = 大広間・1〜3 = 半鐘の隣
            case "view" when a.Length >= 2: SkyMap.Look(int.Parse(a[1]), false); return null;
            case "forgetkey": if (!_forget || !_forget.gameObject.activeSelf) return "ERR chart no forget button"; _forget.OnClick.Invoke(); return null;
            default: return "ERR chart [line|mark|ask|ship|askbots|forget|forgetkey|erase|move|deny|board|desk|key|face|view]";
        }
    }
}

// 試合中に開けるモニターは、アドミンと同じ部品で置いてある。使った時に開くのはモニターの方
[HarmonyPatch(typeof(MapConsole), nameof(MapConsole.Use))]
internal static class SkyMonitorDeskPatch
{
    public static bool Prefix(MapConsole __instance)
    {
        if (!SkyMonitor.IsDesk(__instance)) return true;
        SkyMonitor.UseDesk(__instance);
        return false;
    }
}

[HarmonyPatch(typeof(MapConsole), nameof(MapConsole.CanUse))]
internal static class SkyMonitorDeskOpenPatch
{
    public static void Postfix(MapConsole __instance, ref float __result, [HarmonyArgument(1)] ref bool canUse, [HarmonyArgument(2)] ref bool couldUse)
    {
        if (!SkyMonitor.IsDesk(__instance) || SkyMonitor.DeskOpen) return;
        canUse = couldUse = false;
        __result = float.MaxValue;
    }
}
