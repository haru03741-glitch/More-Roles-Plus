using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace MoreRolesPlus.Flight;

// ロビーの小舟の後ろの蓋を開けるカード読み取り機。蓋の両端 (船の中) に 1 台ずつ立つ。
// 使用ボタンで本編のカードを通すタスクの画面が開く。通すとその台のランプが LitSec 秒だけ点き、点いている間にもう片方も通すと蓋が下りる。
// 2 人なら同時に、1 人なら急いで反対側へ走れば開く。通した人 → ホスト (近くにいるか) → 全員。
// 開いたことは床の戸と同じ値 (Shutters の LidBit) で配るので、後から入った人にも届く
internal static partial class Hangar
{
    private const byte LidBit = 1 << 2;
    private const float LitSec = 10f;               // 片方を通してから、もう片方を待つ長さ (1 人で走って間に合う長さ)
    private const float LitBlink = 2.5f;            // 消える前に点滅する長さ
    private const float ReaderDx = 2.1f, ReaderY = -0.42f, ReaderPpu = 128f; // 蓋の真ん中からの左右のずれ・足元の高さ (世界の座標)
    private const float ReaderUseX = 0.95f, ReaderUseUp = 1.05f, ReaderUseDown = 0.45f;
    private const float ReaderIn = -0.36f, ReaderOut = 0.85f, ReaderFront = -0.35f, ReaderBack = 0.3f; // 当たり: 台の真ん中から内側と外側・手前と奥
    private const float ReaderSeen = 3.2f;          // ここまで近づくと縁が光る (本編のタスクの台と同じ見え方)
    private const float CardStay = 0.8f;            // 通した後、画面が閉じ始めるまでの上限
    private const int CardShip = 0;                 // カードのタスクがある船 (スケルド)

    private static readonly RemoteCall<byte> SwipeCall = new("Hangar.Swipe", Route.ToHost, (w, v) => w.Write(v), r => r.ReadByte(), HostSwipe, perSecond: 4);
    private static readonly RemoteCall<byte> ReaderCall = new("Hangar.ReaderLit", Route.HostToAll, (w, v) => w.Write(v), r => r.ReadByte(), (_, i) => LightReader(i));

    private static readonly SpriteRenderer[] Readers = new SpriteRenderer[2];
    private static readonly float[] _litAt = { -99f, -99f }; // その台にカードが通った時 (自分の時計)
    private static Sprite[] _readerArt;
    private static readonly Material[] ReaderMat = new Material[2];
    private static readonly bool[] _readerLit = new bool[2];
    private static readonly int OutlineId = Shader.PropertyToID("_Outline"), OutlineColorId = Shader.PropertyToID("_OutlineColor"), AddColorId = Shader.PropertyToID("_AddColor");

    private static float ReaderX(int i) => LobbySillX + (i == 0 ? -ReaderDx : ReaderDx);
    private static bool LidOpen => (_shutMask & LidBit) != 0;
    private static bool Lit1(int i) => Time.time - _litAt[i] < LitSec;

    private static Sprite[] ReaderArt()
    {
        if (_readerArt != null && _readerArt[0]) return _readerArt;
        var sheet = ButtonIcons.Decode("MapArt", "lobby_reader", 100f, new Vector2(0.5f, 0.5f));
        if (!sheet) return null;
        var list = new Sprite[2];
        int w = sheet.texture.width / 2;
        for (int i = 0; i < 2; i++)
        {
            // 基準点 = 台座の真ん中 (絵の下から 0.4)
            list[i] = Sprite.Create(sheet.texture, new Rect(w * i, 0f, w, sheet.texture.height), new Vector2(0.5f, 0.4f * 100f / sheet.texture.height), ReaderPpu, 0, SpriteMeshType.FullRect);
            list[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return _readerArt = list;
    }

    private static void ReaderBuild(Transform root)
    {
        var art = ReaderArt();
        for (int i = 0; i < 2; i++)
        {
            var go = FxRoot.New("MrpLobbyReader", ShipLayer, root);
            go.transform.position = FxMath.V3(ReaderX(i), ReaderY, (ReaderY + BodyLift) / 1000f);
            var sr = Readers[i] = go.AddComponent<SpriteRenderer>();
            sr.sprite = art?[0];
            var box = go.AddComponent<BoxCollider2D>();
            // 台座の幅と奥行きから、外側の壁まで (台の裏の隅へ回り込めると、台をすり抜けたように見える)
            float side = i == 0 ? -1f : 1f, w = ReaderOut - ReaderIn;
            box.size = FxMath.V2(w, ReaderBack - ReaderFront);
            box.offset = FxMath.V2(side * (ReaderIn + w * 0.5f), (ReaderBack + ReaderFront) * 0.5f);
            Lit.Add(sr);
            _readerLit[i] = false;
            _readerLook[i] = 0;
        }
        // 本編のロビーの端末と同じ、縁の光る材質
        var from = _lobby.GetComponentInChildren<OptionsConsole>(true);
        if (!from || !from.Outline || !from.Outline.sharedMaterial) return;
        for (int i = 0; i < 2; i++)
        {
            var mat = ReaderMat[i] = new Material(from.Outline.sharedMaterial) { hideFlags = HideFlags.HideAndDontSave };
            mat.SetFloat(OutlineId, 0f);
            mat.SetColor(OutlineColorId, Color.yellow);
            mat.SetColor(AddColorId, Color.clear);
            Readers[i].sharedMaterial = mat;
        }
    }

    private static void ReaderClear()
    {
        CardClose();
        CardRelease();
        Readers[0] = Readers[1] = null;
        _litAt[0] = _litAt[1] = -99f;
        for (int i = 0; i < 2; i++)
        {
            if (ReaderMat[i]) Object.Destroy(ReaderMat[i]);
            ReaderMat[i] = null;
        }
        _hintAt = 0f;
    }

    private static bool AtReader(PlayerControl p, int i, float slack)
    {
        var f = p.GetTruePosition();
        float x = f.x - ReaderX(i), y = f.y - ReaderY;
        return FxMath.Abs(x) < ReaderUseX + slack && y < ReaderUseUp + slack && y > -ReaderUseDown - slack;
    }

    // 自分が使える読み取り機 (無ければ -1)。点いている台と、開いた後は使えない
    private static int ReaderNear(PlayerControl lp)
    {
        if (LidOpen || _lobbyOpen || !_lobbySure) return -1;
        for (int i = 0; i < 2; i++) if (!Lit1(i) && AtReader(lp, i, 0f)) return i;
        return -1;
    }

    // ホスト: 通した人が台のそばにいれば点ける (自分の格納庫の絵がまだでも決める)。もう片方も点いていれば蓋を下ろす
    private static void HostSwipe(PlayerControl who, byte i)
    {
        if (!who || i > 1 || !LobbyBehaviour.Instance || LidOpen || !AtReader(who, i, HostSlack)) return;
        ReaderCall.Send(i);
        LightReader(i);
        if (!Lit1(1 - i)) return;
        byte m = (byte)(_shutMask | LidBit);
        ShutterCall.Send(m);
        SetShutters(m, true);
    }

    private static void LightReader(byte i)
    {
        if (i > 1 || !LobbyBehaviour.Instance) return;
        _litAt[i] = Time.time;
        if (!_lobbyRoot) return;
        Hearing.At("station_up", ReaderX(i), ReaderY, 8f, 0.6f, pitch: 1.25f);
    }

    // 毎フレーム (ロビー)
    private static void ReaderTick()
    {
        CardTick();
        if (_hintAt > 0f && Time.time >= _hintAt)
        {
            _hintAt = 0f;
            if (!LidOpen) PortKit.Notice(new Text("Hangar.ReaderOther").With("sec", (int)LitSec));
        }
        if (_lobbyTick % 3 != 0 || !Readers[0]) return;
        var lp = PlayerControl.LocalPlayer;
        var me = lp.GetTruePosition();
        bool open = LidOpen || _lobbyOpen;
        int near = open || !lp.CanMove ? -1 : ReaderNear(lp);
        for (int i = 0; i < 2; i++)
        {
            var sr = Readers[i];
            float left = LitSec - (Time.time - _litAt[i]);
            bool lit = open || _cardSide == i && !_cardShown && (int)(Time.time * 8f) % 2 == 0 // 画面を読んでいる間は速く点滅
                || left > 0f && (left > LitBlink || (int)(left * 5f) % 2 == 0);
            if (lit != _readerLit[i] && ReaderArt() is { } art) { _readerLit[i] = lit; sr.sprite = art[lit ? 1 : 0]; }
            float dx = me.x - ReaderX(i), dy = me.y - ReaderY;
            byte look = (byte)(open || left > 0f || dx * dx + dy * dy > ReaderSeen * ReaderSeen ? 0 : near == i ? 2 : 1);
            if (look == _readerLook[i]) continue;
            _readerLook[i] = look;
            if (look == 2) CardLoad(); // 台の前に立ったら、使う前に読み始める
            var mat = ReaderMat[i];
            if (!mat) continue;
            mat.SetFloat(OutlineId, look > 0 ? 1f : 0f);
            mat.SetColor(AddColorId, look == 2 ? Color.yellow : Color.clear);
        }
    }
    private static readonly byte[] _readerLook = new byte[2];

    // ---- カードの画面 (本編のタスクの物を、誰にも配っていない手元だけのタスクで開く) ----
    private static int _cardSide = -1;              // 開いている / 読み込みを待っている台 (-1 = なし)
    private static CardSlideGame _card;
    private static NormalPlayerTask _cardTask;      // 画面が進み具合を読む、自分の手元だけのタスク
    private static bool _cardShown, _cardPassed;
    private static float _cardAsk;                  // 読み込みを頼んだ時
    private static float _cardAt;                   // 通した時
    private static float _hintAt;                   // 反対側の台の案内を出す時 (0 = なし)
    private const float HintWait = 0.6f;            // 2 人が同時に通して開いた時に、案内を出さないための待ち
    private static AssetReference _cardRef;         // 自分が読み込んだ船 (ロビーを出る時に手放す)
    private static Transform _startHidden;
    private static Vector3 _startSize;

    // 使用ボタンを押した
    private static void UseReader(int i)
    {
        if (_cardSide >= 0 || Minigame.Instance) return;
        _cardSide = i;
        _cardShown = _cardPassed = false;
        CardLoad();
    }

    private static AssetReference CardShipRef()
    {
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        return prefabs != null && prefabs.Count > CardShip ? prefabs[CardShip] : null;
    }

    // カードの画面はスケルドの船の中にしか無い。船は重いので、台の前に立った人だけが裏で読む
    private static void CardLoad()
    {
        var r = CardShipRef();
        if (r == null || r.IsValid()) return;       // ほかの部品が読み込んでいる時はそれを使う
        r.LoadAssetAsync<GameObject>();
        _cardRef = r;
        _cardAsk = Time.time;
    }

    private static void CardRelease()
    {
        if (_cardRef != null && _cardRef.IsValid()) _cardRef.ReleaseAsset();
        _cardRef = null;
    }

    private static NormalPlayerTask CardTask(GameObject ship)
    {
        var s = ship ? ship.GetComponent<ShipStatus>() : null;
        if (!s) return null;
        foreach (var list in new[] { s.CommonTasks, s.ShortTasks, s.LongTasks })
        {
            if (list == null) continue;
            foreach (var t in list) if (t && t.TaskType == TaskTypes.SwipeCard) return t;
        }
        return null;
    }

    private static void CardTick()
    {
        if (_cardSide < 0) return;
        var lp = PlayerControl.LocalPlayer;
        if (!_cardShown)
        {
            if (LidOpen || !lp.CanMove || Lit1(_cardSide) || !AtReader(lp, _cardSide, 0.2f)) { _cardSide = -1; return; } // 待つ間に離れた・ほかの人が先に通した
            var r = CardShipRef();
            if (r != null && !r.IsValid()) { CardLoad(); return; } // 読んでいた部品が途中で手放した
            if (r != null && !r.IsDone) return;
            var ship = r != null && r.Asset ? r.Asset.TryCast<GameObject>() : null;
            var cam = Camera.main;
            if (!cam) { _cardSide = -1; return; }
            var task = CardTask(ship);
            var made = task && task.MinigamePrefab ? Object.Instantiate(task.MinigamePrefab, cam.transform, false) : null;
            _card = made ? made.TryCast<CardSlideGame>() : null;
            if (!_card)
            {
                // 画面を出せない時に閉じ込めない: 通したことにする
                Plugin.Logger.LogWarning("[Hangar] no card minigame");
                if (made) Object.Destroy(made.gameObject);
                SwipeCall.Send((byte)_cardSide);
                _cardSide = -1;
                return;
            }
            _cardShown = true;
            if (_cardAsk > 0f) Plugin.Logger.LogInfo($"[Hangar] card opened {Time.time - _cardAsk:0.0}s after the load began");
            _cardAsk = 0f;
            _card.transform.localPosition = FxMath.V3(0f, 0f, Minigame.Depth);
            // 画面は毎フレーム、タスクが済んだかを読む。1 段目で終わりにしないので、通しても「タスク完了」は誰にも送られない
            _cardTask = Object.Instantiate(task, _lobbyRoot.transform);
            _cardTask.Owner = lp;
            _cardTask.taskStep = 0;
            _cardTask.MaxStep = 2;
            _cardTask.ShowTaskStep = false;
            _card.Begin(_cardTask);
            // カードを滑らせる指が、下の開始ボタンに当たらないように (物ごと止めると始まりの秒読みまで止まるので大きさで隠す)
            _startHidden = Vanilla.StartManager ? Vanilla.StartManager.transform : null;
            if (_startHidden) { _startSize = _startHidden.localScale; _startHidden.localScale = Vector3.zero; }
            return;
        }
        if (!_card) { CardGone(); return; }
        if (!_cardPassed && _cardTask && _cardTask.taskStep > 0)
        {
            _cardPassed = true;
            _cardAt = Time.time;
            SwipeCall.Send((byte)_cardSide);
            _hintAt = Time.time + HintWait;
        }
        if (_cardPassed ? Time.time - _cardAt > CardStay : LidOpen || Lit1(_cardSide)) CardClose();
    }

    private static void CardClose()
    {
        if (_card && Minigame.Instance == _card) _card.Close();
        CardGone();
    }

    private static void CardGone()
    {
        if (_startHidden) _startHidden.localScale = _startSize;
        _startHidden = null;
        if (_cardTask) Object.Destroy(_cardTask.gameObject);
        _cardTask = null;
        _card = null;
        _cardShown = _cardPassed = false;
        _cardSide = -1;
    }

    internal static string ReaderDescribe() => $"lid={LidOpen} lit={(Lit1(0) ? 1 : 0)}{(Lit1(1) ? 1 : 0)} side={_cardSide} card={(_card ? _card.State.ToString() : "-")} drag={(_card ? _card.dragTime : 0f):0.00} own={_cardRef != null}";
}
