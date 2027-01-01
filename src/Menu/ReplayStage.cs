using System;
using System.Collections.Generic;
using System.Text;
using MoreRolesPlus.Maps;
using MoreRolesPlus.UI;
using PowerTools;
using TMPro;
using UnityEngine;
using UnityEngine.AddressableAssets;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Menu;

// 本物の船の上で見るリプレイ (幽霊になって試合を見て回る感じ)。
// 試合の後 (終わりの画面・ロビー) に、その試合の船の絵を読み込み直して、動く部品を外した「見た目だけの船」を遠くへ置き、
// カメラをそこへ移す。全員は本編の立ち絵 (PoolablePlayer) に着せ替えを着せて、記録した位置を歩かせる (歩き・止まり・幽霊のアニメ)。
// カメラは選んだ人を追う (人の名前のボタン・Tab で次の人) か、自由に動かす (WASD・ホイールで寄る/引く)。
// 飛行船アサナシオス号の試合では、MOD の中の絵から絵だけの船を組む (Athanasios.OpenShow)。
// 化物との戦いの間は、替えた船 (スケルド) の方を見せ、耐久・残り時間・操縦席・3D の船と化物の位置を左の欄に出す。
// 閉じるとカメラを元に戻し、船と人を捨て、読み込んだ船を手放す
internal static class ReplayStage
{
    private static readonly Vector3 Origin = new(600f, 600f, 0f);
    private static readonly float[] Speeds = { 1f, 2f, 4f, 8f };
    private const int OverlayLayer = 5;

    private static MatchReplay.Record _r;
    private static GameObject _root, _overlay;
    private static bool _built;

    // 見せる船 1 つ (並びは Record.Boards と同じ)。本編の船は読み込み直した物だけを、閉じる時に手放す
    private sealed class Ship
    {
        public MatchReplay.Board Board;
        public AssetReference Ref;
        public bool Ours, OpValid;
        public UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<GameObject> Op;
        public GameObject Prefab, Root;

        // 読み込みを待つ。0 = 途中・1 = できた・-1 = 読めない
        public int Ready()
        {
            if (Board.Sky) return SkyEntry.Warm() ? 1 : 0;
            Prefab = Ref.Asset ? Ref.Asset.TryCast<GameObject>() : null;
            if (!Prefab && OpValid && Op.IsDone) Prefab = Op.Result;
            return Prefab ? 1 : OpValid && Op.IsDone ? -1 : 0;
        }
    }
    private static readonly List<Ship> _ships = new();
    private static readonly MatchReplay.Shot _shot = new();
    private static float _wait;

    // カメラの元の状態
    private static Camera _cam;
    private static Vector3 _camPos;
    private static float _camSize;
    private static int _camMask;
    private static FollowerCamera _follower;
    private static bool _followerOn;

    // 再生
    private static float _t;
    private static bool _playing, _reverse;
    private static int _speed;
    private static int _follow; // 追う人 (-1 = 自由)
    private static Vector2 _free;
    private static float _zoom = 3f;

    // 人
    private sealed class Actor
    {
        public PoolablePlayer Pp;
        public SpriteAnim Body;
        public Vector3 Fix;      // 足元から PoolablePlayer の原点へのずれ
        public bool Left, Running, Ghost, Shown = true;
        public AnimationClip Clip;
        public GameObject DeadBody;
        public TextMeshPro Label;
    }
    private static Actor[] _actors;

    // 画面の部品
    private static Slider _slider;
    private static TextMeshPro _time, _log, _playLabel, _speedLabel, _dirLabel, _status, _view;
    private static string _logShown;
    private static GameObject _meetPanel;
    private static (int Events, int Second, int Follow, int Speed, int Flags) _uiShown; // 前に出した字の元 (同じなら書き直さない)
    private static (MatchReplay.Ev Meeting, MatchReplay.Ev Votes, int Chats, int Voted) _meetKey;

    // 化物との戦いの欄
    private static GameObject _fightPanel;
    private static readonly TextMeshPro[] _fightText = new TextMeshPro[4]; // 見出しと残り時間・船体・化物・操縦席と距離
    private static Transform _hullBar, _beastBar, _shipDot, _beastDot;
    private static (int Left, int Hull, int Beast, int Seat, int Far) _fightKey;
    private const float FightW = 2.9f, FightH = 1.85f, BarW = 1.35f, RadarSize = 1.05f, RadarRange = 1200f;
    private static readonly float[] RowTop = { 0.13f, 0.44f, 0.83f, 1.24f }; // 段ごとの、欄の上からの距離
    private static float _overlayH = 1f; // 部品を並べた時のカメラの大きさ (寄る・引くに合わせて同じ見え方に保つ)
    private static TextMeshPro _meetTitle, _meetPeople, _meetChat;
    private const float MeetW = 6.6f, MeetH = 3.5f, MeetX = -1.4f, MeetY = -0.1f;

    internal static bool IsOpen => _r != null;

    internal static bool Open()
    {
        var r = MatchReplay.Last;
        if (r == null || IsOpen) return IsOpen;
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        _ships.Clear();
        foreach (var b in r.Boards)
        {
            if (b == null) continue;
            if (b.Sky ? Athanasios.Kept : b.MapId < 0 || prefabs == null || b.MapId >= prefabs.Count) { _ships.Clear(); return false; }
            _ships.Add(new Ship { Board = b });
        }
        if (!Proto()) return false;
        _cam = Camera.main;
        if (!_cam) return false;
        _r = r;
        _built = false;
        _wait = 0f;
        // もう読み込まれていればそれを使い、無ければ読み込む (読み込んだ物だけ閉じる時に手放す)
        foreach (var s in _ships)
        {
            if (s.Board.Sky) { SkyEntry.Showing = true; continue; }
            s.Ref = prefabs[s.Board.MapId];
            if (s.Ref.Asset && s.Ref.Asset.TryCast<GameObject>()) continue;
            // 他が読み込んでいる途中なら出来上がりを待つ
            if (!s.Ref.IsValid()) { s.Op = s.Ref.LoadAssetAsync<GameObject>(); s.OpValid = s.Ours = true; }
        }

        // カメラを舞台へ
        _camPos = _cam.transform.position;
        _camSize = _cam.orthographicSize;
        _camMask = _cam.cullingMask;
        _follower = _cam.GetComponent<FollowerCamera>();
        _followerOn = _follower && _follower.enabled;
        if (_follower) _follower.enabled = false;
        if (r.CamMask != -1) _cam.cullingMask = r.CamMask | (1 << OverlayLayer);
        _zoom = 3f;
        _cam.orthographicSize = _zoom;

        _root = new GameObject("MrpReplayStage");
        _root.transform.position = Origin;
        _t = 0f;
        _playing = false;
        _reverse = false;
        _speed = 0;
        _follow = 0;
        _free = Vector2.zero;
        BuildOverlay();
        Plugin.Logger.LogInfo($"[replay] stage open ships={_ships.Count} map={r.Boards[0].MapId} sky={r.Boards[0].Sky}");
        return true;
    }

    internal static PoolablePlayer Proto()
    {
        var egm = Object.FindObjectOfType<EndGameManager>();
        if (egm && egm.PlayerPrefab) return egm.PlayerPrefab;
        var hud = Vanilla.Hud;
        return hud && hud.IntroPrefab ? hud.IntroPrefab.PlayerPrefab : null;
    }

    internal static void Close()
    {
        if (_r == null) return;
        _r = null;
        Athanasios.CloseShow();
        if (SkyEntry.Showing) SkyEntry.EndWarm();
        if (_root) Object.Destroy(_root);
        if (_overlay) Object.Destroy(_overlay);
        _root = _overlay = null;
        _actors = null;
        if (_cam)
        {
            _cam.transform.position = _camPos;
            _cam.orthographicSize = _camSize;
            _cam.cullingMask = _camMask;
        }
        if (_follower) _follower.enabled = _followerOn;
        foreach (var s in _ships)
        {
            if (!s.Ours) continue;
            try { s.Ref.ReleaseAsset(); }
            catch (Exception e) { Plugin.Logger.LogWarning($"replay release: {e.Message}"); }
        }
        _ships.Clear();
    }

    // ── 舞台を組む ──

    private static void BuildShip(Ship s)
    {
        if (s.Board.Sky)
        {
            s.Root = new GameObject("Ship");
            s.Root.transform.SetParent(_root.transform, false);
            long t = Environment.TickCount64;
            bool made = Athanasios.OpenShow(s.Root.transform);
            SkyEntry.EndWarm();
            Plugin.Logger.LogInfo($"[replay] sky ship {(made ? "built" : "refused")} in {Environment.TickCount64 - t}ms");
            return;
        }
        // 止めた親の下に複製して、本編の処理 (Awake) を走らせずに見た目以外の部品を外す
        var holder = new GameObject("Ship");
        holder.SetActive(false);
        holder.transform.SetParent(_root.transform, false);
        var ship = Object.Instantiate(s.Prefab, holder.transform);
        ship.transform.localPosition = s.Board.ShipPos;
        ship.transform.localScale = s.Board.ShipScale;
        Strip(ship);
        s.Root = holder;
    }

    private static void Strip(GameObject ship)
    {
        // 何度かに分けて外す (他の部品が頼っている部品は後で外れる)
        for (int pass = 0; pass < 4; pass++)
        {
            int left = 0;
            foreach (var c in ship.GetComponentsInChildren<Component>(true))
            {
                if (!c || Keep(c)) continue;
                try { Object.DestroyImmediate(c); }
                catch { left++; }
            }
            if (left == 0) break;
        }
        // 当たり判定に頼っていた本編の音の箱なども無くなった。影を作る層 (本編の影のカメラが見る層) の物は映さない
    }

    private static bool Keep(Component c) =>
        c.TryCast<Transform>() != null || c.TryCast<SpriteRenderer>() != null || c.TryCast<MeshRenderer>() != null || c.TryCast<MeshFilter>() != null
        || c.TryCast<SpriteMask>() != null || c.TryCast<UnityEngine.Rendering.SortingGroup>() != null || c.TryCast<Animator>() != null
        || c.TryCast<SpriteAnim>() != null || c.TryCast<LineRenderer>() != null;

    private static void BuildActors()
    {
        var r = _r;
        var proto = Proto();
        int n = r.Players.Count;
        _actors = new Actor[n];
        var people = new GameObject("People");
        people.transform.SetParent(_root.transform, false);
        for (int i = 0; i < n; i++)
        {
            var p = r.Players[i];
            var a = new Actor();
            _actors[i] = a;
            if (!proto) continue;
            var pp = Object.Instantiate(proto, people.transform);
            pp.name = "Replay_" + p.Name;
            a.Pp = pp;
            try
            {
                var o = new NetworkedPlayerInfo.PlayerOutfit
                {
                    PlayerName = p.Name,
                    ColorId = p.ColorId,
                    HatId = p.HatId,
                    VisorId = p.VisorId,
                    SkinId = p.SkinId,
                    PetId = "",
                    NamePlateId = "",
                };
                // 複製したばかりの立ち絵は体の絵の初期化 (本編は最初の Start で行う) が済んでおらず、スキンを着せる所で落ちる
                if (pp.cosmetics) pp.cosmetics.EnsureInitialized(PlayerBodyTypes.Normal);
                pp.UpdateFromPlayerOutfit(o, PlayerMaterial.MaskType.None, false, false);
                pp.ToggleName(false);
                pp.TogglePet(false);
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"replay dress {p.Name}: {e.Message}"); }

            // 大きさを試合の体に合わせる
            var body = pp.cosmetics && pp.cosmetics.currentBodySprite != null ? pp.cosmetics.currentBodySprite.BodySprite : null;
            float h = body && body.sprite ? body.bounds.size.y : 0f;
            if (h > 0.01f)
            {
                float k = r.BodyHeight / h;
                pp.transform.localScale = Vector3.Scale(pp.transform.localScale, new Vector3(k, k, 1f));
            }
            if (body)
            {
                // 足元 → 立ち絵の原点のずれ (体の中心を記録の体の中心へ)
                Vector3 center = body.bounds.center - pp.transform.position;
                a.Fix = new Vector3(r.BodyOffset.x - center.x, r.BodyOffset.y - center.y, 0f);
                a.Body = body.GetComponent<SpriteAnim>();
                if (!a.Body)
                {
                    try { a.Body = body.gameObject.AddComponent<SpriteAnim>(); }
                    catch (Exception e) { Plugin.Logger.LogWarning($"replay anim: {e.Message}"); }
                }
            }

            // 頭の上の名前
            var proto2 = UiAssets.TextProto;
            if (proto2)
            {
                var t = Object.Instantiate(proto2, people.transform);
                t.name = "Name_" + p.Name;
                t.gameObject.SetActive(true);
                t.gameObject.layer = pp.gameObject.layer;
                t.enableWordWrapping = false;
                t.alignment = TextAlignmentOptions.Center;
                t.fontSize = 0.9f;
                t.text = p.Name;
                t.color = Color.white;
                t.outlineWidth = 0.25f;
                t.outlineColor = Color.black;
                t.rectTransform.sizeDelta = new Vector2(3f, 0.5f);
                a.Label = t;
            }

            // 死体 (倒された所に、次の会議まで)
            if (MatchReplay.BodyPrefab)
            {
                var hold = new GameObject("BodyHold");
                hold.SetActive(false);
                hold.transform.SetParent(people.transform, false);
                var db = Object.Instantiate(MatchReplay.BodyPrefab.gameObject, hold.transform);
                foreach (var sr in db.GetComponentsInChildren<SpriteRenderer>(true)) PlayerMaterial.SetColors(p.ColorId, sr);
                Strip(db);
                db.transform.SetParent(people.transform, false);
                Object.Destroy(hold);
                db.SetActive(false);
                a.DeadBody = db;
            }
        }
        _built = true;
    }

    // ── 画面の部品 ──

    private static void BuildOverlay()
    {
        _overlay = Widget.Node("MrpReplayOverlay", _cam.transform, OverlayLayer);
        _overlay.transform.localPosition = new Vector3(0f, 0f, 5f);
        var group = _overlay.AddComponent<UnityEngine.Rendering.SortingGroup>();
        group.sortingOrder = 500;
        float h = _cam.orthographicSize, w = h * _cam.aspect;
        _overlayH = h;

        // 下の帯 (つまみとボタン)
        var bottom = Widget.Node("Bottom", _overlay.transform, OverlayLayer);
        bottom.transform.localPosition = new Vector3(0f, -h + 0.62f, 0f);
        var bs = new UiScreen(bottom.transform) { BaseOrder = 10, MaxWidth = w * 2f };
        var time = new Label("", 1.3f) { Width = 1.45f, TextAlign = TextAlignmentOptions.Right };
        var play = new Label("", 1.25f) { TextAlign = TextAlignmentOptions.Center, Width = 0.8f };
        var speed = new Label("", 1.25f) { TextAlign = TextAlignmentOptions.Center, Width = 0.8f };
        var dir = new Label("", 1.25f) { TextAlign = TextAlignmentOptions.Center, Width = 0.8f };
        Button B(Widget content, Action a, float wd = 0.92f) => new(content, a) { Size = new Vector2(wd, 0.42f), Padding = new Vector2(0.04f, 0.04f), Fill = new Color(0f, 0f, 0f, 0.75f) };
        Label L(string key) => new(new Text(key), 1.25f) { TextAlign = TextAlignmentOptions.Center, Width = 0.84f, MinFontSize = 0.9f };
        _slider = new Slider(Math.Min(9.3f, w * 2f - 0.6f), 0f, v => { if (_r != null) { _t = v * _r.Duration; } return v; });
        var col = new Stack(false) { Gap = 0.06f };
        col.Add(_slider);
        col.Add(new Stack(true,
            B(L("Replay.First"), () => _t = 0f),
            B(L("Replay.PrevEvent"), () => JumpEvent(-1)),
            B(L("Replay.Back10"), () => Seek(-10f)),
            B(play, () => { if (_t >= _r.Duration && !_reverse) _t = 0f; _playing = !_playing; }),
            B(L("Replay.Fwd10"), () => Seek(10f)),
            B(L("Replay.NextEvent"), () => JumpEvent(1)),
            B(speed, () => _speed = (_speed + 1) % Speeds.Length),
            B(dir, () => { _reverse = !_reverse; _playing = true; }),
            B(L("Replay.Close"), Close),
            time) { Gap = 0.06f });
        bs.Set(col);
        _time = time.Built;
        _playLabel = play.Built;
        _speedLabel = speed.Built;
        _dirLabel = dir.Built;

        // 左上: 見出し・今の視点・会議中
        var top = Widget.Node("Top", _overlay.transform, OverlayLayer);
        top.transform.localPosition = new Vector3(-w + 0.2f, h - 0.2f, 0f);
        var ts = new UiScreen(top.transform) { Anchor = Align.Start, BaseOrder = 10, MaxWidth = 5f };
        var title = new Label(new Text("Replay.Title"), 2f) { MenuFont = true, Bold = true, Outline = 0.2f };
        var view = new Label("", 1.3f) { Width = 4.5f };
        var status = new Label("　", 1.5f) { Width = 4.5f }; // 空だと高さが 0 で並べられ、後から入る字が上の行に重なるので 1 行分を取っておく
        var help = new Label(new Text("Replay.StageHelp"), 1f) { Width = 4.5f, Color = new Color(0.8f, 0.8f, 0.8f, 1f) };
        ts.Set(new Box(new Stack(false, title, view, status, help) { Gap = 0.04f, Align = Align.Start }) { Padding = new Vector2(0.12f, 0.08f), Fill = new Color(0f, 0f, 0f, 0.55f), Hollow = true });
        _view = view.Built;
        _status = status.Built;

        // 右上: 出来事
        var right = Widget.Node("Log", _overlay.transform, OverlayLayer);
        right.transform.localPosition = new Vector3(w - 3.25f, h - 0.2f, 0f);
        var rs = new UiScreen(right.transform) { Anchor = Align.Start, BaseOrder = 10, MaxWidth = 3.1f };
        var log = new Label("", 1.05f) { Width = 3f, TextAlign = TextAlignmentOptions.TopLeft };
        rs.Set(new Box(log) { Size = new Vector2(3.1f, 1.75f), Padding = new Vector2(0.07f, 0.07f), Fill = new Color(0f, 0f, 0f, 0.55f), Hollow = true });
        _log = log.Built;
        if (_log) _log.rectTransform.sizeDelta = new Vector2(3f, 1.6f);
        _logShown = null;

        // 右: 人のボタン (押した人を追う・「自由」でカメラを自由に動かす)
        var people = Widget.Node("People", _overlay.transform, OverlayLayer);
        people.transform.localPosition = new Vector3(w - 1.75f, h - 2.15f, 0f);
        var ps = new UiScreen(people.transform) { Anchor = Align.Start, BaseOrder = 10, MaxWidth = 1.6f };
        var list = new Stack(false) { Gap = 0.03f, Align = Align.Start };
        list.Add(new Button(new Label(new Text("Replay.Free"), 1.1f) { TextAlign = TextAlignmentOptions.Center, Width = 1.45f }, () => SetFollow(-1))
        { Size = new Vector2(1.55f, 0.3f), Padding = new Vector2(0.03f, 0.02f), Fill = new Color(0f, 0f, 0f, 0.75f) });
        for (int i = 0; i < _r.Players.Count && i < 15; i++)
        {
            int idx = i;
            var p = _r.Players[i];
            string name = $"<color=#{ColorUtility.ToHtmlStringRGB(p.Color)}>●</color> {p.Name}";
            list.Add(new Button(new Label(name, 1.05f) { Width = 1.45f, NoWrap = true, MinFontSize = 0.7f }, () => SetFollow(idx))
            { Size = new Vector2(1.55f, 0.27f), Padding = new Vector2(0.03f, 0.02f), Fill = new Color(0f, 0f, 0f, 0.75f) });
        }
        ps.Set(list);

        // 会議の画面 (会議の間だけ・真ん中)
        _meetPanel = Widget.Node("Meeting", _overlay.transform, OverlayLayer);
        _meetPanel.transform.localPosition = new Vector3(MeetX, MeetY, -0.1f);
        var ms = new UiScreen(_meetPanel.transform) { BaseOrder = 30, MaxWidth = 8f };
        var mTitle = new Label("", 1.6f) { Width = MeetW - 0.3f, Bold = true, TextAlign = TextAlignmentOptions.Top };
        var mPeople = new Label("", 1.2f) { Width = 3.3f, TextAlign = TextAlignmentOptions.TopLeft };
        var mChat = new Label("", 1.05f) { Width = 2.8f, TextAlign = TextAlignmentOptions.TopLeft };
        ms.Set(new Box(new Stack(false, mTitle,
            new Stack(true, mPeople, mChat) { Gap = 0.2f, Align = Align.Start }) { Gap = 0.1f })
        { Size = new Vector2(MeetW, MeetH), Padding = new Vector2(0.15f, 0.12f), Fill = new Color(0.05f, 0.07f, 0.12f, 0.88f), Hollow = true });
        _meetTitle = mTitle.Built;
        _meetPeople = mPeople.Built;
        _meetChat = mChat.Built;
        // 字の欄の大きさは中身で変わるので、窓の上から決まった所へ置き直す (字は欄の上から並ぶ)
        var pt = _meetPanel.transform.position;
        void Pin(TextMeshPro t, float w, float h, float left, float top)
        {
            if (!t) return;
            t.rectTransform.sizeDelta = new Vector2(w, h);
            t.transform.position = new Vector3(pt.x - MeetW / 2f + left + w / 2f, pt.y + MeetH / 2f - top - h / 2f, t.transform.position.z);
        }
        Pin(_meetTitle, MeetW - 0.3f, 0.4f, 0.15f, 0.12f);
        Pin(_meetPeople, 3.3f, MeetH - 0.7f, 0.2f, 0.6f);
        Pin(_meetChat, 2.8f, MeetH - 0.7f, 3.65f, 0.6f);
        _meetKey = default;
        _meetPanel.SetActive(false);
        BuildFight(w, h);
        _uiShown = (-1, 0, 0, 0, 0);

        // 読み込み中
        ShowFrameUi();
    }

    // 化物との戦いの欄 (左・見出しの下)。上から見た位置は、船を真ん中に置いて北を上にする
    private static void BuildFight(float w, float h)
    {
        _fightPanel = Widget.Node("Fight", _overlay.transform, OverlayLayer);
        _fightPanel.transform.localPosition = new Vector3(-w + 0.2f + FightW / 2f, h - 1.72f - FightH / 2f, 0f);
        var screen = new UiScreen(_fightPanel.transform) { BaseOrder = 10, MaxWidth = FightW };
        const float TextW = BarW + 0.2f;
        var col = new Stack(false) { Align = Align.Start };
        var rows = new Label[_fightText.Length];
        for (int i = 0; i < rows.Length; i++) col.Add(rows[i] = new Label("", i == 0 ? 1.15f : 1.05f) { Width = TextW, TextAlign = TextAlignmentOptions.TopLeft });
        screen.Set(new Box(col) { Size = new Vector2(FightW, FightH), Padding = new Vector2(0.1f, 0.08f), Fill = new Color(0.05f, 0.03f, 0.05f, 0.72f), Hollow = true });
        // 字の欄の大きさは中身で変わるので、窓の上から決まった所へ置き直す (帯はその下)
        var mid = _fightPanel.transform.position;
        for (int i = 0; i < rows.Length; i++)
        {
            var t = _fightText[i] = rows[i].Built;
            if (!t) continue;
            float high = i == 3 ? 0.55f : 0.25f;
            t.rectTransform.sizeDelta = new Vector2(TextW, high);
            t.transform.position = new Vector3(mid.x - FightW / 2f + 0.14f + TextW / 2f, mid.y + FightH / 2f - RowTop[i] - high / 2f, t.transform.position.z);
        }
        Transform Plate(Transform under, float x, float y, float wide, float high, Color c, int order)
        {
            var sr = Widget.Node("Plate", under, OverlayLayer).AddComponent<SpriteRenderer>();
            sr.sprite = UiAssets.Blank;
            sr.color = c;
            sr.sortingOrder = order;
            var b = UiAssets.Blank ? UiAssets.Blank.bounds.size : Vector3.one;
            sr.transform.localPosition = new Vector3(x, y, -0.02f);
            sr.transform.localScale = new Vector3(wide / b.x, high / b.y, 1f);
            return sr.transform;
        }
        // 左端を軸に伸び縮みする帯
        Transform Bar(float y, Color c)
        {
            float x = -FightW / 2f + 0.14f;
            Plate(_fightPanel.transform, x + BarW / 2f, y, BarW, 0.07f, new Color(1f, 1f, 1f, 0.15f), 12);
            var hold = Widget.Node("Bar", _fightPanel.transform, OverlayLayer).transform;
            hold.localPosition = new Vector3(x, y, -0.01f);
            Plate(hold, BarW / 2f, 0f, BarW, 0.07f, c, 13);
            return hold;
        }
        _hullBar = Bar(FightH / 2f - RowTop[1] - 0.26f, new Color(0.45f, 0.8f, 1f, 1f));
        _beastBar = Bar(FightH / 2f - RowTop[2] - 0.26f, new Color(1f, 0.35f, 0.4f, 1f));
        var radar = Widget.Node("Radar", _fightPanel.transform, OverlayLayer).transform;
        radar.localPosition = new Vector3(FightW / 2f - RadarSize / 2f - 0.14f, 0f, -0.03f);
        foreach (var (size, a) in new[] { (RadarSize, 0.10f), (RadarSize * 0.5f, 0.08f) })
            Slider.Disc(radar, "Ring", UiAssets.Circle, size, new Color(0.6f, 0.8f, 1f, a), OverlayLayer).sortingOrder = 12;
        Transform Dot(Color c, float size)
        {
            var d = Slider.Disc(radar, "Dot", UiAssets.Circle, size, c, OverlayLayer);
            d.sortingOrder = 14;
            d.transform.localPosition = new Vector3(0f, 0f, -0.01f);
            Plate(d.transform, 0f, 0.7f, 0.22f, 0.9f, c, 14); // 向き
            return d.transform;
        }
        _beastDot = Dot(new Color(1f, 0.35f, 0.4f, 1f), 0.15f);
        _shipDot = Dot(new Color(0.55f, 0.85f, 1f, 1f), 0.1f);
        _fightKey = (-1, 0, 0, 0, 0);
        _fightPanel.SetActive(false);
    }

    private static void ShowFight(float t)
    {
        if (!_fightPanel) return;
        MatchReplay.Fight f = default;
        bool on = _built && !_shot.Meeting && _r.FightAt(t, out f);
        if (_fightPanel.activeSelf != on) _fightPanel.SetActive(on);
        if (!on) return;
        float hull = f.HullMax > 0f ? Mathf.Clamp01(f.Hull / f.HullMax) : 0f, beast = f.MonsterMax > 0f ? Mathf.Clamp01(f.Monster / f.MonsterMax) : 0f;
        _hullBar.localScale = new Vector3(hull, 1f, 1f);
        _beastBar.localScale = new Vector3(beast, 1f, 1f);
        bool ship = f.Has(MatchReplay.Fight.KnowsShip), monster = f.Has(MatchReplay.Fight.KnowsBeast), both = ship && monster;
        float dx = f.Beast.x - f.Ship.x, dy = f.Beast.y - f.Ship.y, dz = f.Beast.z - f.Ship.z;
        float flat = MathF.Sqrt(dx * dx + dz * dz), far = MathF.Sqrt(flat * flat + dy * dy);
        if (_shipDot.gameObject.activeSelf != ship) _shipDot.gameObject.SetActive(ship);
        if (_beastDot.gameObject.activeSelf != both) _beastDot.gameObject.SetActive(both);
        if (ship) _shipDot.localRotation = Quaternion.Euler(0f, 0f, -f.ShipYaw);
        if (both)
        {
            // 欄の外へ出る遠さなら縁に留める
            float k = RadarSize * 0.45f / Math.Max(RadarRange, flat);
            _beastDot.localPosition = new Vector3(dx * k, dz * k, -0.01f);
            _beastDot.localRotation = Quaternion.Euler(0f, 0f, -f.BeastYaw);
        }
        bool hiding = f.Has(MatchReplay.Fight.Hiding);
        int seat = (int)f.Seat;
        var key = ((int)f.Left, (int)MathF.Ceiling(hull * 100f), (int)MathF.Ceiling(beast * 100f), seat, hiding ? -2 : both ? (int)(far / 10f) * 10 : -1);
        if (key == _fightKey) return;
        _fightKey = key;
        void Put(int i, string s) { if (_fightText[i]) _fightText[i].text = s; }
        Put(0, $"<b><color=#FF8090>{new Text("Replay.Fight")}</color></b> {ReplayText.Clock(f.Left)}");
        Put(1, $"{new Text("Battle.Hud.Hull")} {key.Item2}%");
        Put(2, $"{new Text("Battle.Hud.Monster")} {key.Item3}%");
        Put(3, (seat >= 0 ? new Text("Replay.Pilot").With("name", ReplayText.Name(_r, seat)) : new Text("Replay.NoPilot")).ToString()
            + (hiding ? "\n" + new Text("Replay.Hiding") : both ? "\n" + new Text("Replay.Far").With("n", key.Item5.ToString()) : ""));
    }

    private static void SetFollow(int i)
    {
        if (i < 0 && _follow >= 0 && _cam) _free = (Vector2)(_cam.transform.position - Origin);
        _follow = i;
    }

    private static void Seek(float dt) => _t = Mathf.Clamp(_t + dt, 0f, _r.Duration);

    private static void JumpEvent(int dir)
    {
        var evs = _r.Events;
        if (dir > 0)
        {
            foreach (var e in evs) if (e.T > _t + 0.6f) { _t = Mathf.Max(0f, e.T - 1.5f); Focus(e); return; }
            _t = _r.Duration;
            return;
        }
        for (int i = evs.Count - 1; i >= 0; i--) if (evs[i].T - 1.5f < _t - 0.6f) { _t = Mathf.Max(0f, evs[i].T - 1.5f); Focus(evs[i]); return; }
        _t = 0f;
    }

    // 出来事へ飛んだらその人を追う (キル = 倒した人・会議 = 開いた人)
    private static void Focus(MatchReplay.Ev e)
    {
        byte who = e.Kind == MatchReplay.EvKind.Kill && e.A == 255 ? e.B : e.A;
        if (e.Kind == MatchReplay.EvKind.FightEnd) return;
        if (_r.Index.TryGetValue(who, out int i)) _follow = i;
    }

    // ── 毎フレーム ──

    internal static void Tick()
    {
        var r = _r;
        if (r == null) return;
        if (!_root || !_cam || !_overlay) { Close(); return; }
        // ロビーで開いたまま試合が始まったら閉じる (ロビーと試合は同じ場面なので部品は壊れず、カメラが舞台に残って真っ暗になる)
        if (IntroCutscene.Instance || (AmongUsClient.Instance && AmongUsClient.Instance.GameState == InnerNet.InnerNetClient.GameStates.Started && ShipStatus.Instance))
        { Close(); return; }
        if (!_built)
        {
            int ready = 1;
            foreach (var s in _ships)
            {
                int one = s.Ready();
                if (one < ready) ready = one;
            }
            if (ready <= 0)
            {
                _wait += Time.deltaTime;
                if (ready < 0 || _wait > 30f) { Plugin.Logger.LogWarning("[replay] ship failed to load"); Close(); ReplayView.Open(); return; }
                if (_status) _status.text = new Text("Replay.Loading");
                return;
            }
            foreach (var s in _ships)
            {
                try { BuildShip(s); }
                catch (Exception e) { Plugin.Logger.LogWarning($"[replay] ship: {e}"); }
            }
            try { BuildActors(); }
            catch (Exception e) { Plugin.Logger.LogWarning($"[replay] actors: {e}"); _built = true; }
            _playing = true;
        }
        if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; }
        if (Input.GetKeyDown(KeyCode.Space)) _playing = !_playing;
        if (Input.GetKeyDown(KeyCode.LeftArrow)) Seek(-5f);
        if (Input.GetKeyDown(KeyCode.RightArrow)) Seek(5f);
        if (Input.GetKeyDown(KeyCode.Tab)) _follow = (_follow + 1) % r.Players.Count;
        float wheel = Input.mouseScrollDelta.y;
        if (Math.Abs(wheel) > 0.01f) _zoom = Mathf.Clamp(_zoom - wheel * 0.5f, 1.5f, 9f);
        _cam.orthographicSize = Mathf.Lerp(_cam.orthographicSize, _zoom, 0.25f);
        if (_overlay) _overlay.transform.localScale = Vector3.one * (_cam.orthographicSize / _overlayH);

        if (_playing) _t += Time.deltaTime * Speeds[_speed] * (_reverse ? -1f : 1f);
        if (_t >= r.Duration && !_reverse) { _t = r.Duration; _playing = false; }
        if (_t <= 0f && _reverse) { _t = 0f; _playing = false; }
        _t = Mathf.Clamp(_t, 0f, r.Duration);

        ShowFrame();
        ShowFrameUi();
    }

    private static void ShowFrame()
    {
        var r = _r;
        if (!_built || _actors == null) return;
        float t = _t;
        if (!r.At(t, _shot)) return;
        int stage = _shot.Stage;
        for (int i = 0; i < _ships.Count; i++)
        {
            var root = _ships[i].Root;
            bool on = i == stage || _ships.Count == 1;
            if (root && root.activeSelf != on) root.SetActive(on);
        }
        float animSpeed = Speeds[_speed];
        Vector2 focus = _free, foot = _free;
        for (int i = 0; i < _actors.Length; i++)
        {
            var a = _actors[i];
            if (a.Pp == null || !a.Pp) continue;
            byte f = _shot.F[i];
            Vector2 pos = new(_shot.Xyv[i * 4], _shot.Xyv[i * 4 + 1]), vel = new(_shot.Xyv[i * 4 + 2], _shot.Xyv[i * 4 + 3]);
            bool gone = (f & MatchReplay.FGone) != 0, dead = (f & MatchReplay.FDead) != 0, vent = (f & MatchReplay.FVent) != 0;
            if (i == _follow) foot = pos;
            bool shown = !gone && !vent;
            if (shown != a.Shown) { a.Pp.gameObject.SetActive(shown); if (a.Label) a.Label.gameObject.SetActive(shown); a.Shown = shown; }
            if (i == _follow) focus = pos + r.BodyOffset;
            if (!shown) continue;
            a.Pp.transform.localPosition = new Vector3(pos.x + a.Fix.x, pos.y + a.Fix.y, (pos.y + BodyLift) / 1000f - 0.0001f); // 物との前後は本編と同じく体の根の高さで決まる
            if (a.Label)
            {
                a.Label.transform.localPosition = new Vector3(pos.x + r.BodyOffset.x, pos.y + r.BodyOffset.y + r.BodyHeight * 0.68f, -0.5f);
                a.Label.alpha = dead ? 0.6f : 1f;
            }

            // 向き (逆再生でも歩いた向きを向く)
            if (Math.Abs(vel.x) > 0.05f)
            {
                bool left = vel.x < 0f;
                if (left != a.Left) { a.Left = left; try { a.Pp.SetFlipX(left); } catch { } }
            }
            // 幽霊
            if (dead != a.Ghost)
            {
                a.Ghost = dead;
                try
                {
                    if (dead) a.Pp.SetBodyAsGhost();
                    else
                    {
                        var p = r.Players[i];
                        var o = new NetworkedPlayerInfo.PlayerOutfit { PlayerName = p.Name, ColorId = p.ColorId, HatId = p.HatId, VisorId = p.VisorId, SkinId = p.SkinId, PetId = "", NamePlateId = "" };
                        a.Pp.UpdateFromPlayerOutfit(o, PlayerMaterial.MaskType.None, false, false);
                        a.Pp.SetFlipX(a.Left);
                    }
                }
                catch (Exception e) { Plugin.Logger.LogWarning($"replay ghost: {e.Message}"); }
                a.Clip = null;
            }
            // 歩き・止まり・幽霊のアニメ
            bool running = !dead && vel.sqrMagnitude > 0.25f && _playing;
            var clip = dead ? MatchReplay.GhostClip : running ? MatchReplay.RunClip : MatchReplay.IdleClip;
            if (a.Body && clip && clip != a.Clip)
            {
                try { a.Body.Play(clip, animSpeed); } catch { }
                a.Clip = clip;
                if (!dead && a.Pp.cosmetics)
                {
                    try { if (running) a.Pp.cosmetics.AnimateSkinRun(); else a.Pp.cosmetics.AnimateSkinIdle(); } catch { }
                }
            }
            if (a.Body) a.Body.Speed = _playing ? animSpeed : 0f;
            a.Running = running;
        }

        // 死体: キルから次の会議まで
        for (int i = 0; i < _actors.Length; i++) if (_actors[i].DeadBody) _actors[i].DeadBody.SetActive(false);
        foreach (var e in r.Events)
        {
            if (e.T > t) break;
            if (e.Kind != MatchReplay.EvKind.Kill || !r.Index.TryGetValue(e.B, out int bi)) continue;
            var db = _actors[bi].DeadBody;
            if (!db) continue;
            if (!r.Lies(e, t, stage)) continue;
            db.SetActive(true);
            db.transform.localPosition = new Vector3(e.Where.x, e.Where.y + 0.05f, (e.Where.y + BodyLift) / 1000f);
        }

        // カメラ
        if (_follow < 0)
        {
            var move = new Vector2((Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0), (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0));
            _free += move * Time.deltaTime * 6f * (_zoom / 3f);
            focus = _free;
        }
        else _free = focus;
        var cp = _cam.transform.position;
        var want = new Vector3(Origin.x + focus.x, Origin.y + focus.y, cp.z);
        _cam.transform.position = cp = (want - cp).sqrMagnitude > 25f ? want : Vector3.Lerp(cp, want, 0.2f);
        if (r.Boards[stage] is { Sky: true })
            Athanasios.TickShow(_follow < 0 ? _free : foot, new Vector2(cp.x - Origin.x, cp.y - Origin.y), _shot.Gates, Time.deltaTime);
    }

    private const float BodyLift = 0.3636f; // 体の根は足元よりこれだけ上

    private static void ShowFrameUi()
    {
        var r = _r;
        if (r == null) return;
        float t = _t;
        _slider?.Show(r.Duration > 0f ? t / r.Duration : 0f);
        ShowFight(t);
        ShowMeeting(t);
        // 字は、出す中身が変わった時だけ書き直す
        int seen = 0;
        while (seen < r.Events.Count && r.Events[seen].T <= t) seen++;
        var key = (seen, (int)t, _follow, _speed, (_playing ? 1 : 0) | (_reverse ? 2 : 0) | (_shot.Meeting ? 4 : 0) | (_built ? 8 : 0));
        if (key == _uiShown) return;
        _uiShown = key;
        var lines = new List<string>();
        foreach (var e in r.Events)
        {
            if (e.T > t) break;
            if (e.Kind == MatchReplay.EvKind.Votes && e.A != 255) continue; // 追放は追放の出来事で出す
            lines.Add($"<color=#BBBBBB>{ReplayText.Clock(e.T)}</color> {ReplayText.Describe(r, e)}");
        }
        var sb = new StringBuilder();
        for (int i = Mathf.Max(0, lines.Count - 6); i < lines.Count; i++) sb.Append(lines[i]).Append('\n');
        if (lines.Count == 0) sb.Append(new Text("Replay.NoEvents").ToString());
        string log = sb.ToString();
        if (_log && log != _logShown) { _log.text = log; _logShown = log; }

        if (_time) _time.text = $"{ReplayText.Clock(t)} / {ReplayText.Clock(r.Duration)}";
        if (_playLabel) _playLabel.text = _playing ? new Text("Replay.Pause") : new Text("Replay.Play");
        if (_speedLabel) _speedLabel.text = $"×{Speeds[_speed]:0}";
        if (_dirLabel) _dirLabel.text = _reverse ? new Text("Replay.Backward") : new Text("Replay.Forward");
        if (_view)
        {
            string v = _follow >= 0 && _follow < r.Players.Count
                ? new Text("Replay.Following").With("name", ReplayText.Name(r, r.Players[_follow].Id)).ToString() + (r.Players[_follow].Role != null ? $" ({r.Players[_follow].Role})" : "")
                : new Text("Replay.FreeCam").ToString();
            _view.text = v;
        }
        if (_status && _built) _status.text = _shot.Meeting ? new Text("Replay.InMeeting").ToString() : "　";
    }

    // 今の時刻を含む会議 (会議の出来事から、会議中の印が消えるまで)
    private static MatchReplay.Ev MeetingAt(float t, out float end)
    {
        var r = _r;
        end = 0f;
        MatchReplay.Ev cur = null;
        foreach (var e in r.Events)
        {
            if (e.T > t) break;
            if (e.Kind == MatchReplay.EvKind.Meeting) cur = e;
        }
        if (cur == null) return null;
        end = r.MeetEnd(cur.T);
        return t < end || end >= r.Duration ? cur : null;
    }

    private static void ShowMeeting(float t)
    {
        var r = _r;
        if (!_meetPanel) return;
        var m = _built ? MeetingAt(t, out float end) : null;
        if (m == null) { if (_meetPanel.activeSelf) _meetPanel.SetActive(false); return; }
        if (!_meetPanel.activeSelf) _meetPanel.SetActive(true);
        end = 0f;

        // 投票の結果 (この会議の中で、もう出ていれば)
        MatchReplay.Ev votes = null;
        foreach (var e in r.Events)
        {
            if (e.T > t) break;
            if (e.T >= m.T && e.Kind == MatchReplay.EvKind.Votes) votes = e;
        }
        int chats = 0, voted = 0, n = r.Players.Count;
        foreach (var c in r.Chats) { if (c.T > t) break; chats++; }
        for (int i = 0; i < n && i < 31; i++) if ((_shot.F[i] & MatchReplay.FVoted) != 0) voted |= 1 << i;
        var key = (m, votes, chats, voted);
        if (key == _meetKey) return;
        _meetKey = key;
        var start = new byte[n];
        r.FlagsAt(m.T, start);

        string title = (m.B == 255 ? new Text("Replay.EvButton").With("who", ReplayText.Name(r, m.A)) : new Text("Replay.EvReport").With("who", ReplayText.Name(r, m.A)).With("victim", ReplayText.Name(r, m.B))).ToString();
        if (votes != null)
            title += "\n<size=80%>" + (votes.A == 255 ? new Text(votes.Tie ? "Replay.EvTie" : "Replay.EvNoExile").ToString() : new Text("Replay.EvVotedOut").With("who", ReplayText.Name(r, votes.A)).ToString()) + "</size>";

        var people = new StringBuilder();
        for (int i = 0; i < r.Players.Count; i++)
        {
            var p = r.Players[i];
            byte f0 = start[i], fn = _shot.F[i];
            if ((f0 & MatchReplay.FGone) != 0) continue;
            bool dead = (f0 & MatchReplay.FDead) != 0;
            string dot = $"<color=#{ColorUtility.ToHtmlStringRGB(p.Color)}>●</color>";
            if (dead) { people.Append($"<color=#777777>{dot} {p.Name} {new Text("Replay.MeetDead")}</color>\n"); continue; }
            people.Append(dot).Append(' ').Append(p.Name);
            if (votes != null)
            {
                byte to = 254;
                foreach (var (voter, target) in votes.Votes) if (voter == p.Id) { to = target; break; }
                string tgt = to == 254 ? new Text("Replay.MeetNoVote").ToString() : to >= 252 ? new Text("Replay.MeetSkip").ToString() : ReplayText.Name(r, to);
                people.Append(" <color=#BBBBBB>→</color> ").Append(tgt);
                if (votes.A == p.Id) people.Append(" <color=#FF6666>").Append(new Text("Replay.MeetExiled").ToString()).Append("</color>");
            }
            else if ((fn & MatchReplay.FVoted) != 0) people.Append(" <color=#7CFC9A>").Append(new Text("Replay.MeetVoted").ToString()).Append("</color>");
            people.Append('\n');
        }

        var chat = new List<string>();
        foreach (var c in r.Chats)
        {
            if (c.T > t) break;
            if (c.T < m.T) continue;
            chat.Add($"{ReplayText.Name(r, c.Who)}: {Esc(c.Text)}");
        }
        var cs = new StringBuilder();
        cs.Append("<color=#BBBBBB>").Append(new Text("Replay.MeetChat").ToString()).Append("</color>\n");
        for (int i = Mathf.Max(0, chat.Count - 9); i < chat.Count; i++) cs.Append(chat[i]).Append('\n');

        if (_meetTitle) _meetTitle.text = title;
        if (_meetPeople) _meetPeople.text = people.ToString();
        if (_meetChat) _meetChat.text = cs.ToString();
    }

    // チャットの文の中のタグを効かせない
    private static string Esc(string s) => s.Replace("<", "<​");
}
