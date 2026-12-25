using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の間のスマホの操作 (自分の端末だけ・通信なし)。PC のマウスとキーと同じ FlightNative.Input を作る別の入口。
//   左半分 = 触れた所に出るスティック。倒した量がマウスの「画面の中心からのずれ」に当たる (席 = 機首の向け先・化物 = 左右の回りと照準の上下)。
//            化物の照準の上下は、触れた時の上下から倒した分だけ動き、指を離しても保つ (マウスの指す位置が残るのと同じ)。席は離すと舵が中立に戻る。
//   右下 = 席: 撃つ (押している間)・加速 (押している間)・かわす (触れた時・倒している向き、無ければ最後に曲がった向き)・振り返る (押している間)
//          化物: 攻撃 (押している間 = 左クリックと同じ押し方の振り分け)・大技 (触れた時・ゲージが満ちている間だけ明るい)・見え方
//   右上 = 席を立つ (離れられる時だけ)。端末の戻るボタンも Esc と同じに効く
// 映像・会議・窓の間は出さず、入力も作らない。PC では出さない (確かめ用に ForceShow で左ボタンを 1 本の指として出せる)
internal static class FlightTouch
{
    private const float Z = -500f;
    private const int Order = 32600;
    private const float StickReach = 0.9f;   // スティックを倒し切る長さ (UI の単位)
    private const float StickDead = 0.06f;
    private const float HitPad = 1.2f;       // ボタンの当たりは見た目の半径のこの倍

    internal static bool ForceShow;
    internal static bool Wanted => ForceShow || System.OperatingSystem.IsAndroid();

    // 確かめ用: 残り秒の間、スティックとボタンを置いた扱い
    internal static float SynT;
    internal static Vector2 SynStick;
    internal static int SynButtons; // 1 << Btn
    internal static bool SynStart;

    private enum Btn { Main, Second, Third, Fourth, Leave, Rewind, Count }
    private const int N = (int)Btn.Count;

    private struct Slot
    {
        public Transform Tf;
        public SpriteRenderer Sr;     // 下地の丸 (押せる範囲と押した手応え)
        public Transform IconTf;
        public SpriteRenderer Icon;   // 何のボタンかの絵 (字は下に小さく添える)
        public TextMeshPro Label;
        public Vector2 Pos;
        public float R;
        public bool On, Held, Down;
        public float Alpha;
        public string Key, Art;
        public int Tint;              // 今の絵の塗り (0 = 普通・1 = 使えない)。変わった時だけ書く
    }

    private static readonly Slot[] Slots = new Slot[N];
    private static GameObject _root;
    private static Material _labelMat;
    private static TMP_FontAsset _labelFont;
    private static readonly System.Collections.Generic.List<Material> LabelMats = new();
    private static Transform _ringTf, _knobTf;
    private static bool _shown;
    private static int _w, _h;
    private static float _hh; // 並べた時の HUD のカメラの広さ
    private static bool? _asMonster;
    private static bool _seek, _mark;

    private static int _stickFinger = -1;
    private static Vector2 _stickCenter; // UI の座標
    private static Vector2 _stick;       // -1..1
    private static float _monsterPitch;  // 化物の照準の上下 (指を離しても保つ)
    private static float _pitchBase;     // スティックに触れた時の照準の上下
    private static int _lastSide = 1;
    private static bool _mouseDown;
    private static GameObject _vanillaStick;
    private static int _stickCheck;

    // FlightInput.Read から (3D の入力を読む所)。出す場面でなければ false で、何も作らない
    internal static bool Read(ref FlightNative.Input i, ref bool leave)
    {
        if (!Wanted) return false;
        bool monster = Arena.LocalModel == 1;
        if (!Usable)
        {
            Show(false);
            ResetFingers();
            if (FlightGear.MenuOpen) leave = false; // 端末の「戻る」は設定画面を閉じるキー
            return true; // 映像や会議の間: 3D の操作は無し (指は映像を飛ばす・会議の画面へ渡す)
        }
        var hud = Vanilla.Hud;
        var cam = hud ? hud.UICamera : null;
        if (!cam || !Build(hud)) return true;
        Layout(cam, monster);
        Show(true);
        // 本編は移動スティックを後から出し直すことがある (部屋選びの後など)。時々だけ見て隠し直す
        if (++_stickCheck >= 30) { _stickCheck = 0; HideVanillaStick(true); }
        _hudTf = hud.transform;
        _hudPosFrame = -1;
        Poll(cam);

        float x = Shape(_stick.x), y = Shape(_stick.y);
        if (monster)
        {
            // 触れた時の上下から足し引きする (触れ直しても照準が水平へ戻らない)
            if (_stickFinger >= 0 || SynT > 0f) _monsterPitch = System.Math.Clamp(_pitchBase + y, -1f, 1f);
            i.Yaw = x;
            i.Pitch = _monsterPitch;
        }
        else
        {
            i.Yaw = x;
            i.Pitch = y * (FlightInput.InvertPitch ? -1f : 1f);
        }
        if (_stick.x > 0.05f) _lastSide = 1;
        else if (_stick.x < -0.05f) _lastSide = -1;

        i.Fire = Slots[(int)Btn.Main].Held ? 1 : 0;
        if (monster)
        {
            i.Boost = Slots[(int)Btn.Third].Held ? 1 : 0; // 突進の溜め
            if (Slots[(int)Btn.Second].Down) Rites.Press = true;
            if (Slots[(int)Btn.Fourth].Down) Arena.ToggleMonsterView();
            CabinView.TouchHeld = false;
        }
        else
        {
            i.Boost = Slots[(int)Btn.Second].Held ? 1 : 0;
            if (Slots[(int)Btn.Third].Down) i.Dodge = _lastSide;
            CabinView.TouchHeld = Slots[(int)Btn.Fourth].Held;
            BattleRewind.TouchHeld = Slots[(int)Btn.Rewind].Held;
        }
        if (Slots[(int)Btn.Leave].Down) leave = true;
        Paint(monster);
        return true;
    }

    // 映像・会議・窓 (取引の窓・本編の Minigame = 始まりの部屋選びなど) の間は出さない。船を探している間の会議だけは、印を付けるために出す
    private static bool Usable => Arena.Active && !FilmKit.On && !Awaken.On && (!MeetingHud.Instance || HideMark.Open) && !OfferWindow.Open && !Minigame.Instance && !FlightGear.MenuOpen;

    // 3D を出た時 (Arena.Exit)
    internal static void Reset()
    {
        Show(false);
        HideVanillaStick(false);
        ResetFingers();
        _monsterPitch = _pitchBase = 0f;
        SynT = 0f;
        SynButtons = 0;
        SynStart = false;
        _asMonster = null;
        CabinView.TouchHeld = false;
        BattleRewind.TouchHeld = false;
        if (_root) Object.Destroy(_root);
        _root = null;
        _w = _h = 0;
        DropLabelMats();
    }

    private static void DropLabelMats()
    {
        foreach (var m in LabelMats) if (m) Object.Destroy(m);
        LabelMats.Clear();
    }

    internal static string Stat() =>
        $"touch shown={(_shown ? 1 : 0)} stick=({_stick.x:0.00},{_stick.y:0.00}) pitch={_monsterPitch:0.00} held={Mask(s => s.Held)} on={Mask(s => s.On)}";

    private static string Mask(System.Func<Slot, bool> f)
    {
        var sb = new System.Text.StringBuilder(N);
        for (int k = 0; k < N; k++) sb.Append(f(Slots[k]) ? '1' : '0');
        return sb.ToString();
    }

    private static void ResetFingers()
    {
        _stickFinger = -1;
        _stick = Vector2.zero;
        _mouseDown = false;
        for (int k = 0; k < N; k++) { Slots[k].Held = false; Slots[k].Down = false; }
        StickVisible(false);
    }

    // 指を読む: 左半分で始まった指はスティック、ボタンの上の指はそのボタン (押している間ずっと)
    private static void Poll(Camera cam)
    {
        bool[] wasHeld = _wasHeld;
        for (int k = 0; k < N; k++) { wasHeld[k] = Slots[k].Held; Slots[k].Held = false; Slots[k].Down = false; }
        bool stickSeen = false;

        if (SynT > 0f)
        {
            if (SynStart) { SynStart = false; _pitchBase = _monsterPitch; }
            SynT -= Time.deltaTime;
            _stick = Clamp1(SynStick.x, SynStick.y);
            stickSeen = true;
            for (int k = 0; k < N; k++) if ((SynButtons & (1 << k)) != 0 && Slots[k].On) Slots[k].Held = true;
        }
        else if (System.OperatingSystem.IsAndroid())
        {
            int n = Input.touchCount;
            for (int t = 0; t < n; t++)
            {
                var touch = Input.GetTouch(t);
                bool up = touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled;
                Finger(cam, touch.fingerId, touch.position, touch.phase == TouchPhase.Began, up, ref stickSeen);
            }
        }
        else
        {
            // 確かめ用 (PC で ForceShow): 左ボタンを 1 本の指として
            bool held = Input.GetMouseButton(0);
            bool began = Input.GetMouseButtonDown(0);
            if (held || _mouseDown)
            {
                Vector3 m = Input.mousePosition;
                Finger(cam, 0, FxMath.V2(m.x, m.y), began, !held, ref stickSeen);
            }
            _mouseDown = held;
        }

        if (!stickSeen && _stickFinger >= 0) { _stickFinger = -1; }
        if (_stickFinger < 0 && SynT <= 0f) _stick = Vector2.zero;
        StickVisible(_stickFinger >= 0);
        for (int k = 0; k < N; k++) Slots[k].Down = Slots[k].Held && !wasHeld[k];
    }

    private static readonly bool[] _wasHeld = new bool[N];

    // 出し入れは変わった時だけ (毎フレーム activeSelf を読まない)
    private static void StickVisible(bool on)
    {
        if (on == _stickShown) return;
        _stickShown = on;
        if (_ringTf) _ringTf.gameObject.SetActive(on);
        if (_knobTf) _knobTf.gameObject.SetActive(on);
    }

    private static bool _stickShown = true;
    private static Transform _hudTf;
    private static Vector3 _hudPos;
    private static int _hudPosFrame = -1;

    // 長さ 1 までに縮める (Unity の算術を呼ばない)
    private static Vector2 Clamp1(float x, float y)
    {
        float l2 = x * x + y * y;
        if (l2 <= 1f) return FxMath.V2(x, y);
        float k = 1f / System.MathF.Sqrt(l2);
        return FxMath.V2(x * k, y * k);
    }

    private static void Finger(Camera cam, int id, Vector2 screen, bool began, bool up, ref bool stickSeen)
    {
        // HUD の位置は指がある時だけ、1 フレームに 1 回読む
        if (_hudPosFrame != 0) { _hudPos = _hudTf ? _hudTf.position : default; _hudPosFrame = 0; }
        Vector3 w = cam.ScreenToWorldPoint(FxMath.V3(screen.x, screen.y, 0f));
        float px = w.x - _hudPos.x, py = w.y - _hudPos.y;
        var p = FxMath.V2(px, py);
        if (id == _stickFinger)
        {
            if (up) { _stickFinger = -1; return; }
            stickSeen = true;
            _stick = Clamp1((px - _stickCenter.x) / StickReach, (py - _stickCenter.y) / StickReach);
            if (_knobTf) _knobTf.localPosition = FxMath.V3(_stickCenter.x + _stick.x * StickReach, _stickCenter.y + _stick.y * StickReach, -0.1f);
            return;
        }
        if (up) return;
        int hit = Hit(px, py);
        if (hit >= 0) { Slots[hit].Held = true; return; }
        // ボタンの外で、左半分で始まった指だけがスティックになる
        if (began && _stickFinger < 0 && screen.x < Screen.width * 0.5f)
        {
            _stickFinger = id;
            _stickCenter = p;
            _pitchBase = _monsterPitch;
            stickSeen = true;
            _stick = Vector2.zero;
            if (_ringTf) _ringTf.localPosition = FxMath.V3(p.x, p.y, 0f);
            if (_knobTf) _knobTf.localPosition = FxMath.V3(p.x, p.y, -0.1f);
        }
    }

    private static int Hit(float px, float py)
    {
        for (int k = 0; k < N; k++)
        {
            ref var s = ref Slots[k];
            if (!s.On) continue;
            float r = s.R * HitPad;
            float dx = px - s.Pos.x, dy = py - s.Pos.y;
            if (dx * dx + dy * dy <= r * r) return k;
        }
        return -1;
    }

    // マウスの読みと同じ曲線 (中心の遊びを除き、端ほど強く)
    private static float Shape(float v)
    {
        float a = System.MathF.Abs(v);
        if (a < StickDead) return 0f;
        a = (a - StickDead) / (1f - StickDead);
        return (v < 0f ? -1f : 1f) * (a * 0.55f + a * a * 0.45f);
    }

    // ---- 見た目 ----

    private static bool Build(HudManager hud)
    {
        if (_root) return true;
        // 字のひな形は本編の「使う」の字 (白に黒の縁)。無い端末だけタスクの字
        var src = hud.UseButton && hud.UseButton.buttonLabelText ? hud.UseButton.buttonLabelText : hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (!src) return false;
        DropLabelMats(); // HUD ごと作り直された時の前の字の材質
        var circle = FireStick.FindCircle();
        _root = FxRoot.NewHud("MrpFlightTouch", hud.gameObject.layer);
        if (!_root) return false;
        var tf = _root.transform;
        tf.localPosition = FxMath.V3(0f, 0f, Z);
        int layer = hud.gameObject.layer;
        _ringTf = Piece("Ring", circle, 2f, 0.45f, layer, tf, out _);
        // 玉は輪の子にしない (輪の倍率が掛かる)。同じ親の下で輪と一緒に出し入れする
        _knobTf = Piece("Knob", circle, 0.8f, 0.85f, layer, tf, out _);
        _stickShown = true;
        StickVisible(false);
        for (int k = 0; k < N; k++)
        {
            ref var s = ref Slots[k];
            s.Tf = Piece("Btn" + k, circle, 1f, 0.5f, layer, tf, out s.Sr);
            s.IconTf = Piece("Icon" + k, null, 1f, 1f, layer, tf, out s.Icon);
            s.Icon.sortingOrder = Order + 1;
            s.Art = null;
            s.Tint = -1;
            s.IconTf.gameObject.SetActive(false);
            s.Label = FlightHud.Label(src, tf, Vector3.zero, 2f, 0.4f, 1.6f, TextAlignmentOptions.Center);
            // 複製した字の材質のままだと、化物の画面で本編の「使う」の字と一緒に灰色になる (実測)。
            // 書体の元の材質から作り直す。縁取りは字の側から付ける (材質に直接書いた縁取りは出なかった・実測) ので、
            // 字ごとに材質の複製ができる。作り直す時と 3D を出る時に消す
            if (src.font && src.font.material)
            {
                if (!_labelMat || _labelFont != src.font)
                {
                    if (_labelMat) Object.Destroy(_labelMat);
                    _labelMat = new Material(src.font.material) { hideFlags = HideFlags.HideAndDontSave };
                    _labelFont = src.font;
                }
                s.Label.fontSharedMaterial = _labelMat;
                s.Label.outlineWidth = 0.2f;
                s.Label.outlineColor = new Color32(0, 0, 0, 220);
                var own = s.Label.fontSharedMaterial;
                if (own && own != _labelMat) LabelMats.Add(own);
            }
            s.Label.sortingOrder = Order + 2;
            s.Key = null;
            s.On = false;
            s.Alpha = -1f;
            s.Tf.gameObject.SetActive(false);
            s.Label.gameObject.SetActive(false);
        }
        _shown = true;
        Show(false);
        // 根を作り直した時 (HUD ごと作り直された後など) は必ず並べ直す
        _w = _h = 0;
        _asMonster = null;
        if (!circle) Plugin.Logger.LogWarning("flight touch: Joystickcircle not found");
        return true;
    }

    private static Transform Piece(string name, Sprite sprite, float size, float alpha, int layer, Transform parent, out SpriteRenderer sr)
    {
        var go = new GameObject(name) { layer = layer };
        var t = go.transform;
        t.SetParent(parent, false);
        sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.sortingOrder = Order;
        sr.color = FxMath.Rgba(1f, 1f, 1f, alpha);
        float k = sprite ? size / Mathf.Max(0.01f, sprite.bounds.size.x) : size;
        t.localScale = FxMath.V3(k, k, 1f);
        return t;
    }

    // 画面の大きさか立場が変わった時だけ並べ直す
    private static void Layout(Camera cam, bool monster)
    {
        bool leaveOn = !Battle.LocksLeave, rewindOn = !monster && BattleRewind.LocalPilotCan;
        bool seek = monster && Hide.Hidden; // 船を探している間は、同じボタンの働きが変わる
        bool mark = seek && HideMark.Open;  // その間の会議では、主ボタンで印を付けるだけ
        // 画面の大きさは時々だけ読む (向きを変えた時など)。立場と離れられるかは毎回見る (手元の値)
        // HUD のカメラの広さも見る (引いた画面のまま 3D に入ると、少し後で元の広さに戻る)
        float hh = cam.orthographicSize;
        if (_w != 0 && hh == _hh && _asMonster == monster && Slots[(int)Btn.Leave].On == leaveOn && Slots[(int)Btn.Rewind].On == rewindOn && _seek == seek && _mark == mark && (_stickCheck != 0 || (Screen.width == _w && Screen.height == _h))) return;
        _w = Screen.width;
        _h = Screen.height;
        _asMonster = monster;
        _seek = seek;
        _mark = mark;
        _hh = hh;
        float ww = hh * cam.aspect;
        // 右下に親指の届く扇形: 大きい主ボタン・その左と上に 2 つ・間に 1 つ
        // 船と化物で主ボタンは同じ場所・同じ大きさ (どちらに乗っても親指の覚えた所で押せる)
        Place(Btn.Main, ww - 1.25f, -hh + 1.25f, 0.78f, mark ? "Hide.BtnMark" : seek ? "Hide.BtnLook" : monster ? "Battle.Touch.Attack" : "Battle.Touch.Fire", monster ? "flt_touch_attack" : "flt_touch_fire", true);
        Place(Btn.Second, ww - 2.85f, -hh + 0.85f, 0.55f, seek ? "Hide.BtnBreakShort" : monster ? "Battle.Touch.Ult" : "Battle.Touch.Boost", monster ? "flt_touch_ult" : "flt_touch_boost", !mark);
        Place(Btn.Third, ww - 0.9f, -hh + 2.85f, 0.55f, monster ? "Battle.Touch.Lunge" : "Battle.Touch.Dodge", monster ? "flt_touch_boost" : "flt_touch_dodge", !monster || Lunge.Usable && !seek);
        Place(Btn.Fourth, ww - 2.55f, -hh + 2.35f, 0.48f, monster ? "Battle.Touch.View" : "Battle.Touch.Back", monster ? "flt_touch_view" : "flt_touch_back", true);
        Place(Btn.Leave, ww - 0.75f, hh - 1.85f, 0.42f, Spar.On ? "Spar.Quit" : "Battle.Touch.Leave", "flt_touch_leave", leaveOn);
        Place(Btn.Rewind, ww - 4.05f, -hh + 1.75f, 0.48f, "Battle.Touch.Rewind", "rewind", rewindOn);
    }

    private static void Place(Btn b, float x, float y, float r, string key, string art, bool on)
    {
        ref var s = ref Slots[(int)b];
        s.Pos = FxMath.V2(x, y);
        s.R = r;
        s.On = on;
        if (s.Tf)
        {
            s.Tf.localPosition = FxMath.V3(x, y, 0f);
            float k = s.Sr && s.Sr.sprite ? r * 2f / Mathf.Max(0.01f, s.Sr.sprite.bounds.size.x) : r * 2f;
            s.Tf.localScale = FxMath.V3(k, k, 1f);
            s.Tf.gameObject.SetActive(on && _shown);
        }
        if (s.IconTf)
        {
            if (s.Art != art)
            {
                s.Art = art;
                s.Icon.sprite = ButtonIcons.Get(art);
            }
            // 絵は丸より少し大きく、少し上へ (下の字の分)
            float d = r * 2.15f;
            float k = s.Icon.sprite ? d / Mathf.Max(0.01f, s.Icon.sprite.bounds.size.x) : 1f;
            s.IconTf.localPosition = FxMath.V3(x, y + r * 0.10f, -0.1f);
            s.IconTf.localScale = FxMath.V3(k, k, 1f);
            s.IconTf.gameObject.SetActive(on && _shown && s.Icon.sprite);
        }
        if (s.Label)
        {
            s.Label.transform.localPosition = FxMath.V3(x, y - r * 0.78f, -0.2f);
            s.Label.fontSize = r >= 0.7f ? 1.7f : 1.35f;
            if (s.Key != key) { s.Key = key; s.Label.text = new Text(key); }
            s.Label.gameObject.SetActive(on && _shown);
        }
    }

    // 絵はいつも不透明 (3D の上で薄くしない)。使えない間は本編のボタンと同じく灰色に。
    // 下地の丸は普段は暗く、押している間だけ明るく (押した手応え)
    private static void Paint(bool monster)
    {
        for (int k = 0; k < N; k++)
        {
            ref var s = ref Slots[k];
            if (!s.On) continue;
            bool dim = !_mark && (_seek ? k == (int)Btn.Main ? Hide.MissLeft > 0f || Hide.Eye == Hide.EyeStep.Wait : k == (int)Btn.Second && (Hide.MissLeft > 0f || Hide.BreakIn > 0f)
                : monster && (k == (int)Btn.Second ? Rites.Gauge < 1f || Rites.Casting : k == (int)Btn.Third && !Lunge.Ready && !Lunge.Busy));
            int tint = dim ? 1 : 0;
            if (tint != s.Tint) // 今の塗りは手元に持つ (毎フレーム色を書かない)
            {
                s.Tint = tint;
                if (s.Icon) s.Icon.color = dim ? FxMath.Rgba(0.42f, 0.42f, 0.42f, 0.85f) : Color.white;
                if (s.Label) s.Label.alpha = dim ? 0.5f : 1f;
            }
            float a = s.Held ? 0.6f : 0.35f;
            if (a == s.Alpha || !s.Sr) continue;
            s.Alpha = a;
            s.Sr.color = s.Held ? FxMath.Rgba(1f, 1f, 1f, a) : FxMath.Rgba(0f, 0f, 0f, a);
        }
    }

    private static void Show(bool on)
    {
        if (on == _shown) return;
        _shown = on;
        if (_root) _root.SetActive(on);
        if (on)
            for (int k = 0; k < N; k++)
            {
                if (Slots[k].Tf) Slots[k].Tf.gameObject.SetActive(Slots[k].On);
                if (Slots[k].IconTf) Slots[k].IconTf.gameObject.SetActive(Slots[k].On && Slots[k].Icon.sprite);
                if (Slots[k].Label) Slots[k].Label.gameObject.SetActive(Slots[k].On);
            }
        // 本編のスティックを戻すのは 3D を出た時だけ (Reset)。会議・映像・窓の間に出し直すと、本編が隠したい場面に出てしまう
        if (on) HideVanillaStick(true);
    }

    // 本編の移動スティック (左下) は 3D の間は隠す (同じ左半分の指で 2D の体が動かないように・絵が重ならないように)
    private static void HideVanillaStick(bool hide)
    {
        if (hide)
        {
            if (_vanillaStick)
            {
                if (_vanillaStick.activeSelf) _vanillaStick.SetActive(false);
                return;
            }
            var hud = Vanilla.Hud;
            var mb = hud && hud.joystick != null ? hud.joystick.TryCast<MonoBehaviour>() : null;
            // 本編のスティックが HUD の根そのものに載っている端末では隠さない (HUD ごと消える)
            if (mb && mb.gameObject != hud.gameObject && mb.gameObject.activeSelf)
            {
                _vanillaStick = mb.gameObject;
                _vanillaStick.SetActive(false);
            }
        }
        else if (_vanillaStick)
        {
            _vanillaStick.SetActive(true);
            _vanillaStick = null;
        }
    }
}
