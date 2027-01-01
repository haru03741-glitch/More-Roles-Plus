using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using AmongUs.Data;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// アサナシオス号だけのタスクの画面 (釜焚き・冷茶・舵取り・水槽みがき)。
//   - 冷茶と水槽みがきは、台が温泉やホテルへ引っ越している間、その場所の仕事に替わる (湯上がりの牛乳・バイキングの飲み物・湯船みがき)。段の数は同じ。
//   - 検査・小惑星・カードは、場所によって船の仕事になる (温泉卵・煮込み・煎じ薬 / 水鉄砲・花火・射的 / 湯札・宿の鍵・診察券・遊技カード)。ほかの場所では本編の画面のまま。
//   - データ・電力・ゴミ捨て・給油は、どこでも船の仕事 (通信機・切替器・分別・手押しポンプ)。
//   - 配線は 3 つの台を回る。今の台の場所で 配電盤・祭りの提灯・湯の管 のどれかになる。1 回の画面で進むのは 1 段だけ。
//   - 本編のタスクの画面をそのまま開き、中の絵と操作だけを入れ替える。開け閉め・歩けない間・会議やキルで閉じる所・終えた知らせは本編のまま。
//   - 配られる種類と数は変えないので、タスクの重さとタスクで勝つまでの長さは元の割り振りのまま。通信も増えない。
//   - 長い仕事 (釜焚き) は元の仕事より少し短く、短い仕事 3 つは同じか少し長い。失敗で失うのは手元の数秒だけ。
//   - 絵と部品の表 = Resources/MapArt/ath_dougu_*.png・Resources/Annex/ath_dougu.txt (1 単位 100 画素)
internal static class SkyChores
{
    private const string Res = "MoreRolesPlus.Resources.Annex.ath_dougu.txt";
    internal const float HalfW = 2.52f, HalfH = 2.3f, HintY = -2.5f;

    private static readonly Dictionary<string, (Rect R, Vector2 O)> Table = new();
    private static readonly Dictionary<string, Sprite> Cuts = new();
    private static readonly Dictionary<string, Sprite> Sheets = new();

    private static Minigame _game;
    private static bool _ended;
    internal static Chore Now { get; private set; }
    internal static int Opened, Finished; // 計器

    internal static bool On => Athanasios.On && !Flight.ShipSwap.Active && MapSettings.SkyChores;

    private static string KeyOf(NormalPlayerTask task) => task.TaskType is var t && t == TaskTypes.FixWiring ? WireKey(SkyTasks.PlaceOf(task)) : t switch
    {
        TaskTypes.StartReactor => "Furnace",
        TaskTypes.UnlockManifolds => SkyTasks.PlaceOf(t) switch { "Inn" or "Soba" => "Milk", "Buffet" => "Juice", _ => "Tea" },
        TaskTypes.StabilizeSteering => "Helm",
        TaskTypes.CleanO2Filter => SkyTasks.PlaceOf(t) == "GrandBath" ? "Bath" : "Tank",
        TaskTypes.InspectSample => SkyTasks.PlaceOf(t) switch { "GrandBath" or "Souvenir" => "Egg", "Buffet" => "Taste", "Med" => "Medicine", _ => null },
        TaskTypes.SwipeCard => SkyTasks.PlaceOf(t) switch { "Women" => "Yufuda", "Lobby" => "Checkin", "Med" => "Clinic", "Arcade" => "Arcade", _ => null },
        TaskTypes.ClearAsteroids => SkyTasks.PlaceOf(t) switch { "SkyBath" => "Meteor", "Court" => "Hanabi", "Arcade" => "Shateki", _ => null },
        TaskTypes.UploadData => task.taskStep == 0 ? "Receive" : "Send",
        TaskTypes.DivertPower => task.taskStep == 0 ? "Share" : "Accept",
        TaskTypes.EmptyGarbage or TaskTypes.EmptyChute => "Sort",
        TaskTypes.FuelEngines => task.Data != null && task.Data.Length > 1 && (task.Data[1] % 2 == 1 || task.IsComplete) ? "Refuel" : "Draw",
        _ => null,
    };

    // 配線は台が 6 つあり、1 つ終えるごとに次の台へ回る。次の台の場所で中身が決まる
    private static string WireKey(string place) => place switch
    {
        null => null,
        "GrandBath" or "BathTown" => "Yukuda",
        "Plaza" or "Diner" or "Court" or "TeaHouse" or "Lobby" or "Kids" => "Chochin",
        _ => "Haiden",
    };

    // タスクの一覧の中の、本編の仕事の名前を替える
    internal static string Rename(NormalPlayerTask task, string line)
    {
        if (!On || KeyOf(task) is not { } key) return null;
        string was = TranslationController.Instance.GetString(task.TaskType);
        int k = string.IsNullOrEmpty(was) ? -1 : line.IndexOf(was, StringComparison.Ordinal);
        if (k < 0 && key == "Receive")
        {
            // ダウンロードの段だけは、種類の名前と違う文が出る。「部屋: 仕事 (段)」の仕事の所を替える
            int from = line.IndexOf(": ", StringComparison.Ordinal) + 2, to = line.LastIndexOf(" (", StringComparison.Ordinal);
            return from < 2 || to < from ? null : string.Concat(line.AsSpan(0, from), new Text("SkyChores." + key).ToString(), line.AsSpan(to));
        }
        return k < 0 ? null : string.Concat(line.AsSpan(0, k), new Text("SkyChores." + key).ToString(), line.AsSpan(k + was.Length));
    }

    // 本編の画面の Begin の直後
    internal static void Dress(Minigame g)
    {
        // コントローラーでは動かせないので、本編の画面のまま出す
        if (!On || ActiveInputManager.currentControlType == ActiveInputManager.InputType.Joystick || !g || g.amClosing != Minigame.CloseState.None) return;
        var task = g.MyNormTask;
        if (!task && g.TryCast<MultistageMinigame>() is { } many && many.stage) task = many.stage.MyNormTask; // 段の付いた画面は、中の画面が仕事を持つ
        if (!task || task.IsComplete || KeyOf(task) is not { } key) return;
        Read();
        Drop();
        var t = g.transform;
        // 本編の画面は種類ごとに倍率が違うので、同じ大きさにそろえる。小惑星の画面だけは 0 から 1 へ広がって開く (まだ 0)
        float size = t.localScale.x < 0.05f ? 1f : 1f / t.localScale.x;
        g.StopAllCoroutines(); // 本編の中身の進行を止め、開く動きだけやり直す
        Lift(t);
        bool guarded = false;
        for (int i = 0; i < t.childCount; i++)
        {
            var c = t.GetChild(i);
            if (!c.name.Contains("close", StringComparison.OrdinalIgnoreCase)) { c.gameObject.SetActive(false); continue; }
            if (c.GetComponent<SpriteRenderer>())
            {
                // 左上のバツ印
                var was = c.localScale;
                c.localScale = FxMath.V3(was.x * size, was.y * size, 1f);
                c.localPosition = FxMath.V3((-HalfW - 0.34f) * size, (HalfH - 0.3f) * size, c.localPosition.z);
            }
            else if (Guard(c, out var box))
            {
                // 窓の上を押した時に閉じないための当たり。窓の形に合わせる (全面の「外を押すと閉じる」当たりはそのまま)
                c.localPosition = FxMath.V3(0f, 0f, 1f);
                c.localScale = Vector3.one;
                box.offset = FxMath.V2(0f, (HintY - 0.22f + HalfH) * 0.5f * size);
                box.size = FxMath.V2(HalfW * 2f * size, (HalfH - HintY + 0.22f) * size);
                guarded = true;
            }
        }
        if (!guarded && Outside(t)) Plugin.Logger.LogWarning($"[SkyChores] {g.name}: no click guard");
        g.enabled = false;
        var root = new GameObject("SkyChore") { layer = g.gameObject.layer };
        root.transform.SetParent(t, false);
        root.transform.localScale = FxMath.V3(size, size, 1f);
        Chore made = key switch { "Furnace" => new Furnace(), "Tea" => new Tea(), "Milk" => new Milk(), "Juice" => new Juice(), "Helm" => new Helm(), "Bath" => new Bath(),
            "Egg" => new Egg(), "Taste" => new Taste(), "Medicine" => new Medicine(), "Meteor" => new Meteor(), "Hanabi" => new Hanabi(), "Shateki" => new Shateki(),
            "Yufuda" => new Yufuda(), "Checkin" => new Checkin(), "Clinic" => new Clinic(), "Arcade" => new Arcade(),
            "Haiden" => new Haiden(), "Chochin" => new Chochin(), "Yukuda" => new Yukuda(),
            "Receive" => new Denshin(false), "Send" => new Denshin(true), "Share" => new Lever(false), "Accept" => new Lever(true), "Sort" => new Wake(), "Draw" => new Kyuyu(false), "Refuel" => new Kyuyu(true), _ => new Tank() };
        made.Key = key;
        made.Game = g;
        made.Root = root.transform;
        made.Task = task;
        made.Tip = Hint(root.transform, new Text("SkyChores." + key + ".Hint"));
        made.Build();
        made.Board();
        g.StartCoroutine(g.CoAnimateOpen());
        _game = g;
        _ended = false;
        Now = made;
        Opened++;
    }

    // 閉じるボタンと窓の当たりが、隠す部品の中に入っている画面がある。先に一番上へ出す。
    // 全面の「外を押すと閉じる」当たりだけは出さない (窓の当たりを伴わずに出すと、窓の中を押しても閉じる)
    private static void Lift(Transform t)
    {
        foreach (var b in t.GetComponentsInChildren<Collider2D>()) // 使っていない段の物は、隠れたままにする
        {
            var c = b.transform;
            if (c.parent == t || !c.name.Contains("close", StringComparison.OrdinalIgnoreCase)) continue;
            if (b.TryCast<BoxCollider2D>() is { } area && area.size.x >= 10f) continue;
            bool inside = false;
            for (var up = c.parent; up && up != t; up = up.parent) inside |= up.name.Contains("close", StringComparison.OrdinalIgnoreCase);
            if (!inside) c.SetParent(t, false);
        }
    }

    // 全面の「外を押すと閉じる」当たりが生きているか
    private static bool Outside(Transform t)
    {
        foreach (var b in t.GetComponentsInChildren<BoxCollider2D>())
            if (b.size.x >= 10f && b.name.Contains("close", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // 窓の上を押した時に閉じないための当たりなら、四角の当たりにして返す (多角形の物もある)
    private static bool Guard(Transform c, out BoxCollider2D box)
    {
        if (c.TryGetComponent(out box)) return box.size.x < 10f;
        if (!c.TryGetComponent<PolygonCollider2D>(out var poly) || !c.TryGetComponent<PassiveButton>(out var button)) return false;
        poly.enabled = false;
        box = c.gameObject.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        var hit = new Il2CppReferenceArray<Collider2D>((long)1);
        hit[0] = box;
        button.Colliders = hit;
        return true;
    }

    private static TMPro.TextMeshPro Hint(Transform root, string text)
    {
        var src = UiAssets.TextProto;
        if (!src) return null;
        var tmp = UnityEngine.Object.Instantiate(src, root);
        tmp.gameObject.layer = root.gameObject.layer;
        tmp.gameObject.SetActive(true);
        tmp.transform.localPosition = FxMath.V3(0f, HintY, -8f);
        tmp.transform.localScale = Vector3.one;
        tmp.rectTransform.sizeDelta = FxMath.V2(4.2f, 0.34f);
        tmp.enableAutoSizing = true;
        tmp.fontSizeMin = 0.8f;
        tmp.fontSizeMax = 1.7f;
        tmp.margin = default;
        tmp.enableWordWrapping = false;
        tmp.alignment = TMPro.TextAlignmentOptions.Center;
        tmp.color = FxMath.Rgba(0.98f, 0.92f, 0.8f);
        tmp.text = text;
        return tmp;
    }

    // Update。画面が開いている時だけ触る
    internal static void Tick()
    {
        if (Now == null) return;
        if (!_game || !Now.Root) { Drop(); return; }
        float dt = FxMath.Min(Time.deltaTime, 0.05f);
        bool live = !_ended && _game.amClosing == Minigame.CloseState.None && !TimeRewind.Playing;
        OneFinger.Read(true);
        bool held = live && OneFinger.Held;
        var cam = Camera.main;
        if (cam && (held || OneFinger.Down))
        {
            var at = OneFinger.Pos;
            var p = Now.Root.InverseTransformPoint(cam.ScreenToWorldPoint(FxMath.V3(at.x, at.y)));
            Now.X = p.x;
            Now.Y = p.y;
            // 押し始めが画面の外 (閉じるボタンなど) なら、離すまで数えない
            if (OneFinger.Down) Now.Caught = FxMath.Abs(p.x) < HalfW && FxMath.Abs(p.y) < HalfH;
        }
        if (!held) Now.Caught = false;
        Now.Held = held && Now.Caught;
        Now.Pressed = Now.Held && OneFinger.Down;
        if (!live && !_ended) { Now.Hush(); return; } // 閉じている最中は進めない
        Now.Step(dt);
        if (live && Now.Done) Finish();
        else if (live && Now.Leave) { _ended = true; _game.StartCoroutine(_game.CoStartClose(1f)); } // 待つ間は画面を閉じる (仕事はまだ終わっていない)
    }

    private static void Finish()
    {
        _ended = true;
        Finished++;
        if (Now.Task && !Now.Task.IsComplete) Now.Complete();
        _game.StartCoroutine(_game.CoStartClose(0.75f));
    }

    private static void Drop()
    {
        Now?.Hush();
        Now = null;
        _game = null;
    }

    internal static void Clear()
    {
        Drop();
        foreach (var sp in Cuts.Values) if (sp) UnityEngine.Object.Destroy(sp);
        Cuts.Clear();
        foreach (var sp in Sheets.Values) SkyMeeting.Drop(sp);
        Sheets.Clear();
    }

    private static void Read()
    {
        if (Table.Count > 0) return;
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Res);
        if (s == null) { Plugin.Logger.LogError("[SkyChores] table missing"); return; }
        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            if (a.Length != 8 || a[0] == "#") continue;
            Table[a[0] + "/" + a[1]] = (new Rect(F(a[2]), F(a[3]), F(a[4]), F(a[5])), FxMath.V2(F(a[6]), F(a[7])));
        }
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    // 絵は最初に開いた時に読み、船を閉じるまで持つ
    private static Sprite Cut(string sheet, string name)
    {
        string key = sheet + "/" + name;
        if (Cuts.TryGetValue(key, out var had) && had) return had;
        if (!Table.TryGetValue(key, out var at)) { Plugin.Logger.LogError($"[SkyChores] no part {key}"); return null; }
        if (!Sheets.TryGetValue(sheet, out var whole) || !whole) Sheets[sheet] = whole = ButtonIcons.Decode("MapArt", "ath_dougu_" + sheet, 100f, FxMath.V2(0f, 0f));
        if (!whole) return null;
        var sp = Sprite.Create(whole.texture, at.R, at.O, 100f, 0, SpriteMeshType.FullRect);
        sp.hideFlags = HideFlags.HideAndDontSave;
        return Cuts[key] = sp;
    }

    // 船の外の空から、窓に掛かる分だけを切り出す
    private static Sprite SkyCut(string key, float w, float h, float ppu)
    {
        key = "sky/" + key;
        if (Cuts.TryGetValue(key, out var had) && had) return had;
        var tex = SkyOutside.Sea; // 船の外に敷いてある絵を借りる
        if (!tex) return null;
        ppu = FxMath.Min(ppu, FxMath.Min(tex.width / w, tex.height / h));
        var sp = Sprite.Create(tex, new Rect((tex.width - w * ppu) * 0.5f, (tex.height - h * ppu) * 0.5f, w * ppu, h * ppu), FxMath.V2(0.5f, 0.5f), ppu, 0, SpriteMeshType.FullRect);
        sp.hideFlags = HideFlags.HideAndDontSave;
        return Cuts[key] = sp;
    }

    internal static string Describe() => $"chores opened={Opened} done={Finished} now={Now?.State ?? "-"}";

    // ---- 画面の土台 ----

    internal abstract class Chore
    {
        internal Transform Root;
        internal NormalPlayerTask Task;
        internal float X, Y;       // 指の場所 (画面の中の座標)
        internal bool Held, Caught, Pressed; // Pressed = 押した瞬間
        internal bool Done, Leave;           // Leave = 途中だが、いったん閉じる
        internal string Key;
        internal Minigame Game;
        internal TMPro.TextMeshPro Tip;
        internal float Age;
        private AudioSource _loop;
        private float _want, _vol;

        protected abstract string Sheet { get; }
        internal abstract void Build();
        internal abstract void Step(float dt);
        internal abstract string State { get; }
        internal virtual bool Once => false; // 台を回る仕事: 1 回の画面で 1 段だけ進む (残りの段は別の台)

        internal virtual void Complete()
        {
            for (int i = 0; !Task.IsComplete && i < (Once ? 1 : 10); i++) Task.NextStep();
        }

        protected SpriteRenderer Part(string name, float x, float y, float z, string sheet = null) => Put(name, Cut(sheet ?? Sheet, name), x, y, z);

        protected SpriteRenderer Put(string name, Sprite pic, float x, float y, float z)
        {
            var go = new GameObject(name) { layer = Root.gameObject.layer };
            go.transform.SetParent(Root, false);
            go.transform.localPosition = FxMath.V3(x, y, z);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = pic;
            return sr;
        }

        // 操作の案内を書く板 (窓の下)
        internal void Board() => Part("fuda", 0f, HintY, -7f, "fuda");

        protected Sprite Pic(string name) => Cut(Sheet, name);

        // 白い液の絵に色を付けて置く
        protected SpriteRenderer Ink(string name, Color tint, float x, float y, float z)
        {
            var sr = Part(name, x, y, z, "eki");
            sr.color = tint;
            return sr;
        }

        protected static Color Pale(Color c) => FxMath.Rgba(c.r + (1f - c.r) * 0.35f, c.g + (1f - c.g) * 0.35f, c.b + (1f - c.b) * 0.35f);

        protected static void Say(string clip, float volume, float pitch = 1f) => Hearing.Self(clip, volume, pitch);

        // 続く音 (注ぐ・火の勢い)。大きさは滑らかに変わる
        protected void Hum(string clip, float want, float pitch, float dt)
        {
            _want = want;
            if (!_loop)
            {
                if (want <= 0f) return;
                _loop = Root.gameObject.AddComponent<AudioSource>();
                _loop.clip = Hearing.Clip(clip);
                _loop.loop = true;
                _loop.playOnAwake = false;
                _loop.spatialBlend = 0f;
                _loop.volume = 0f;
                _loop.Play();
            }
            _vol += (_want - _vol) * (1f - FxMath.Exp(-dt * 14f));
            _loop.volume = _vol * DataManager.Settings.Audio.SfxVolume;
            _loop.pitch = pitch;
        }

        protected void Note(string text) { if (Tip) Tip.text = text; }

        internal void Hush() { if (_loop) _loop.Stop(); }
    }

    // ---- 釜焚き: 押している間だけ風を送って火を強める。針を金の帯に保つと灯がともる。赤の帯なら倍の速さ、行き過ぎると弁が開いて圧が抜ける ----

    internal sealed class Furnace : Chore
    {
        internal const float Gold = 0.52f, Red = 0.80f, Burst = 0.94f;
        private const int Lamps = 5; // = 本編の段の数
        private const float PerLamp = 4.4f, Rise = 0.36f, Fall = 0.27f, Vented = 0.24f, Lock = 1.1f;
        private const float GaugeX = 1.42f, GaugeY = 0.78f, Swing = 130f, LeverX = 1.65f, LeverY = -1.38f, FireX = -0.62f, FireY = -0.45f;

        internal float P;
        private float _v, _shut, _work, _lever, _frame;
        private int _lit;
        private SpriteRenderer _needle, _handle, _fire;
        private readonly SpriteRenderer[] _lamps = new SpriteRenderer[Lamps];
        private readonly Sprite[] _fires = new Sprite[6];

        protected override string Sheet => "kama";
        internal override string State => $"furnace p={P:0.00} lamps={_lit} work={_work:0.0} shut={_shut:0.0} t={Age:0.0}";

        internal override void Build()
        {
            Part("kama", 0f, 0f, 0f);
            for (int i = 0; i < 6; i++) _fires[i] = Pic("hi" + i);
            _fire = Part("hi0", FireX, FireY - 0.74f, -1f);
            _needle = Part("hari", GaugeX, GaugeY, -2f);
            _handle = Part("teko", LeverX, LeverY, -2f);
            Part("sumiyama", FireX, FireY, -1.5f);
            _lit = FxMath.Clamp(Task.taskStep, 0, Lamps - 1);
            for (int i = 0; i < Lamps; i++)
            {
                _lamps[i] = Part("tomoshi", -1.75f + i * 0.4f, 1.92f, -1f);
                _lamps[i].enabled = i < _lit;
            }
            if (_lit > 0) P = Gold;
        }

        internal override void Step(float dt)
        {
            Age += dt;
            bool blow = Held && _shut <= 0f && !Done;
            if (_shut > 0f) { _shut -= dt; P += (Vented - P) * (1f - FxMath.Exp(-dt * 5f)); _v = 0f; }
            else if (!Done)
            {
                _v += ((blow ? Rise : -Fall) - _v) * (1f - FxMath.Exp(-dt * 9f));
                P = FxMath.Clamp01(P + _v * dt);
                if (P <= 0f) _v = FxMath.Max(_v, 0f);
                if (P >= Burst) { _shut = Lock; Say("burn_sizzle", 0.8f, 0.8f); }
                else if (P >= Gold) Work(dt * (P >= Red ? 2f : 1f));
            }
            _lever += ((blow ? 1f : 0f) - _lever) * (1f - FxMath.Exp(-dt * 16f));
            _handle.transform.localRotation = FxMath.RotZ(24f - 52f * _lever);
            float shake = P > Red ? FxMath.Sin(Age * 61f) * 1.6f : 0f;
            _needle.transform.localRotation = FxMath.RotZ(Swing - 2f * Swing * P + shake);
            _frame += dt * (7f + 7f * P);
            _fire.sprite = _fires[(int)_frame % 6];
            float size = 0.45f + 0.55f * P;
            _fire.transform.localScale = FxMath.V3(0.62f + 0.24f * P, size, 1f);
            Hum("ath_waki", Done ? 0f : 0.12f + 0.4f * P, 0.8f + 0.5f * P, dt);
        }

        private void Work(float add)
        {
            _work += add;
            if (_work < PerLamp) return;
            _work -= PerLamp;
            _lamps[_lit++].enabled = true;
            Say("hangar_lever", 0.7f, 0.95f + 0.06f * _lit);
            if (_lit >= Lamps) Done = true;
            else Task.NextStep(); // 本編の段も 5 つ。途中で閉じても、灯した分は残る
        }
    }

    // ---- 冷茶をくむ: コップの上を押している間だけ注ぐ。青い線で離す。長く押すほど勢いがつき、注ぎ過ぎるとくみ直し ----

    internal class Tea : Chore
    {
        internal const int Cups = 3;
        internal const float Gap = 1.25f, CupY = -1.55f, Under = 0.05f, Over = 0.08f;
        private const float Full = 0.98f, Tip = 0.12f, Slow = 0.24f, Fast = 0.62f, Lean = 27f, RestX = 0.55f, RestY = 0.35f;

        internal readonly float[] Mark = new float[Cups], Level = new float[Cups];
        internal readonly bool[] Good = new bool[Cups];
        private readonly float[] _spill = new float[Cups];
        private readonly SpriteRenderer[] _tea = new SpriteRenderer[Cups], _top = new SpriteRenderer[Cups], _line = new SpriteRenderer[Cups];
        private SpriteRenderer _pot, _stream;
        protected int Pouring { get; private set; } = -1; // 今注いでいるコップ
        private float _px = RestX, _py = RestY, _lean, _press;
        private int _at = -1;
        private bool _wait; // 注ぎ過ぎた後、一度離すまで注がない

        protected override string Sheet => "cha";
        protected virtual string Name => "tea";
        protected virtual float Speed(int i) => 1f;      // コップごとの注ぐ勢い
        protected virtual bool Fixed => false;           // 注ぎ口が動かない (蛇口)
        protected virtual float Mouth => Tip;            // 蛇口の高さ
        internal override string State => $"{Name} {Level[0]:0.00}/{Mark[0]:0.00} {Level[1]:0.00}/{Mark[1]:0.00} {Level[2]:0.00}/{Mark[2]:0.00} t={Age:0.0}";
        internal static float CupX(int i) => (i - 1) * Gap;

        internal override void Build()
        {
            Scene();
            for (int i = 0; i < Cups; i++)
            {
                Mark[i] = FxMath.Range(0.48f, 0.84f);
                _tea[i] = Liquid(i, CupX(i), CupY, -1f);
                _top[i] = Surface(i, CupX(i), CupY, -1.1f);
                Cup(i, CupX(i), CupY, -2f);
                _line[i] = Part("sen", CupX(i), CupY + Mark[i] * Full, -2.1f, "cha");
            }
            _stream = Stream();
            _pot = Pot();
            _stream.enabled = false;
        }

        protected virtual void Scene() => Part("chaya", 0f, 0f, 0f);
        protected virtual SpriteRenderer Liquid(int i, float x, float y, float z) => Part("ocha", x, y, z);
        protected virtual SpriteRenderer Surface(int i, float x, float y, float z) => Part("ochaue", x, y, z);
        protected virtual void Cup(int i, float x, float y, float z) => Part("koppu", x, y, z);
        protected virtual SpriteRenderer Stream() => Part("suji", 0f, 0f, -1.5f);
        protected virtual SpriteRenderer Pot() => Part("dobin", RestX, RestY, -3f);
        protected virtual void After(float dt) { }

        internal override void Step(float dt)
        {
            Age += dt;
            int over = -1;
            if (!Held) _wait = false;
            if (Held && !_wait)
                for (int i = 0; i < Cups; i++)
                    if (FxMath.Abs(X - CupX(i)) < Gap * 0.5f && !Good[i] && _spill[i] <= 0f) over = i;
            if (over != _at) { if (_at >= 0) Judge(_at); _at = over; _press = 0f; }
            bool to = _at >= 0;
            float gx = to ? CupX(_at) : _px, gy = to ? Tip : RestY, k = 1f - FxMath.Exp(-dt * 15f);
            if (Fixed) { if (to) { _px = gx; _py = Mouth; } _lean = to ? Lean : 0f; }
            else
            {
                _px += (gx - _px) * k;
                _py += (gy - _py) * k;
                _lean += ((to ? Lean : 0f) - _lean) * k;
                _pot.transform.localPosition = FxMath.V3(_px, _py, -3f);
                _pot.transform.localRotation = FxMath.RotZ(_lean);
            }
            bool pour = to && FxMath.Abs(_px - gx) < 0.12f && _lean > Lean * 0.75f;
            if (pour)
            {
                _press += dt;
                Level[_at] += FxMath.Lerp(Slow, Fast, _press / 1.3f) * Speed(_at) * dt;
                if (Level[_at] > Mark[_at] + Over) { _spill[_at] = 0.7f; _wait = true; _at = -1; pour = false; Say("ath_zabu_1", 0.5f); }
            }
            _stream.enabled = pour;
            Pouring = pour ? _at : -1;
            if (pour)
            {
                _stream.color = Tint(_at);
                float low = CupY + Level[_at] * Full;
                _stream.transform.localPosition = FxMath.V3(_px, _py, -1.5f);
                _stream.transform.localScale = FxMath.V3(0.8f + 0.5f * FxMath.Clamp01(_press), FxMath.Max(_py - low, 0.01f), 1f);
            }
            for (int i = 0; i < Cups; i++)
            {
                if (_spill[i] > 0f)
                {
                    _spill[i] -= dt;
                    Level[i] = FxMath.Max(0f, Level[i] - dt * 1.6f);
                    if (_spill[i] <= 0f) Level[i] = 0f;
                }
                bool any = Level[i] > 0.01f;
                _tea[i].enabled = _top[i].enabled = any;
                if (!any) continue;
                _tea[i].transform.localScale = FxMath.V3(1f, Level[i], 1f);
                _top[i].transform.localPosition = FxMath.V3(CupX(i), CupY + Level[i] * Full, -1.1f);
            }
            Hum("ath_sosogi", pour ? 0.55f : 0f, 1f + 0.25f * FxMath.Clamp01(_press), dt);
            After(dt);
        }

        protected virtual Color Tint(int i) => Color.white;

        private void Judge(int i)
        {
            if (_spill[i] > 0f || Level[i] < Mark[i] - Under) return;
            Good[i] = true;
            _line[i].sprite = Cut("cha", "senkin");
            Say("ath_tama_1", 0.6f, 1f + 0.12f * i);
            foreach (bool g in Good) if (!g) return;
            Done = true;
        }
    }

    // 湯上がりの牛乳: 牛乳・コーヒー・フルーツを、缶から瓶へ 1 本ずつ注ぐ
    private sealed class Milk : Tea
    {
        private static readonly (float R, float G, float B)[] Inks = { (1f, 0.98f, 0.93f), (0.72f, 0.5f, 0.33f), (1f, 0.8f, 0.4f) };
        protected override string Sheet => "gyunyu";
        protected override string Name => "milk";
        protected override void Scene() => Part("gyunyuya", 0f, 0f, 0f);
        protected override Color Tint(int i) => FxMath.Rgba(Inks[i].R, Inks[i].G, Inks[i].B);
        protected override SpriteRenderer Liquid(int i, float x, float y, float z) => Ink("eki", Tint(i), x, y, z);
        protected override SpriteRenderer Surface(int i, float x, float y, float z) => Ink("ekiue", Pale(Tint(i)), x, y, z);
        protected override void Cup(int i, float x, float y, float z) => Part("bin", x, y, z);
        protected override SpriteRenderer Stream() => Part("ekisuji", 0f, 0f, -1.5f, "eki");
        protected override SpriteRenderer Pot() => Part("kan", 0f, 0f, -3f);
    }

    // バイキングの飲み物: 蛇口は動かず、飲み物ごとに勢いが違う (オレンジ・コーラ・メロンソーダの順に速い)
    private sealed class Juice : Tea
    {
        private static readonly (float R, float G, float B)[] Inks = { (1f, 0.56f, 0.13f), (0.32f, 0.15f, 0.09f), (0.38f, 0.82f, 0.3f) };
        private const float LeverY = 0.5f;
        private readonly SpriteRenderer[] _lever = new SpriteRenderer[Cups], _ice = new SpriteRenderer[Cups];
        protected override string Sheet => "nomimono";
        protected override string Name => "juice";
        protected override bool Fixed => true;
        protected override float Speed(int i) => 0.75f + 0.3f * i;
        protected override Color Tint(int i) => FxMath.Rgba(Inks[i].R, Inks[i].G, Inks[i].B);
        protected override SpriteRenderer Liquid(int i, float x, float y, float z) => Ink("eki", Tint(i), x, y, z);
        protected override SpriteRenderer Surface(int i, float x, float y, float z) => Ink("ekiue", Pale(Tint(i)), x, y, z);
        protected override SpriteRenderer Stream() => Part("ekisuji", 0f, 0f, -1.5f, "eki");
        protected override SpriteRenderer Pot() => null;

        protected override void Scene()
        {
            Part("sabaa", 0f, 0f, 0f);
            for (int i = 0; i < Cups; i++) _lever[i] = Part("reba", CupX(i), LeverY, -2.5f);
        }

        protected override void Cup(int i, float x, float y, float z)
        {
            Part("koppu", x, y, z, "cha");
            _ice[i] = Part("koori", x, y + 0.14f, -1.2f);
        }

        protected override void After(float dt)
        {
            for (int i = 0; i < Cups; i++)
            {
                var p = _lever[i].transform.localPosition;
                float y = Pouring == i ? LeverY - 0.09f : LeverY;
                if (p.y != y) _lever[i].transform.localPosition = FxMath.V3(p.x, y, p.z);
                // 氷は底から浮いてくる
                _ice[i].transform.localPosition = FxMath.V3(CupX(i), CupY + FxMath.Max(0.14f, Level[i] * 0.98f - 0.04f) + 0.012f * FxMath.Sin(Age * 3f + i), -1.2f);
            }
        }
    }

    // ---- 舵を取る: 舵輪を回し、羅針盤の金の印を上の針に合わせて保つ。船は重いので、少し遅れて向きが変わる ----

    internal sealed class Helm : Chore
    {
        internal const float WheelY = -1.12f, Near = 10f;
        private const float Gear = 0.6f, Hold = 1f, DialX = 0f, DialY = 0.92f, SkyPpu = 150f;

        internal float Shown;             // 印の、真上からのずれ (度)
        internal float Goal => _start + _wheel * Gear;
        private float _start, _wheel, _last, _kept, _notch;
        private bool _grab;
        private Sprite _view;
        private SpriteRenderer _sky, _card, _ring, _helm;

        protected override string Sheet => "kaji";
        internal override string State => $"helm off={Shown:0.0} wheel={_wheel:0} kept={_kept:0.0} t={Age:0.0}";

        internal override void Build()
        {
            _start = FxMath.Range(60f, 115f) * (FxMath.Value < 0.5f ? -1f : 1f);
            Shown = _start;
            _view = SkyCut("kaji", 4.72f, 2.3f, SkyPpu);
            _sky = Put("Sky", _view, 0f, 1.02f, 1f);
            Part("funabashi", 0f, 0f, 0f);
            _card = Part("rashin", DialX, DialY, -1f);
            _ring = Part("yubi", DialX, DialY, -2f);
            _helm = Part("darin", 0f, WheelY, -3f);
        }

        internal override void Step(float dt)
        {
            Age += dt;
            float dx = X, dy = Y - WheelY, r2 = dx * dx + dy * dy;
            if (!Held || Done) _grab = false;
            else if (r2 > 0.03f)
            {
                float a = FxMath.Atan2(dy, dx) * 57.29578f;
                if (!_grab) { _grab = r2 < 2.6f; _last = a; } // 掴むのは舵輪の上から。掴んだ後は外へはみ出してもよい
                if (_grab)
                {
                    float d = FxMath.Repeat(a - _last + 180f, 360f) - 180f;
                    _last = a;
                    _wheel += d;
                    _notch += FxMath.Abs(d);
                    if (_notch > 45f) { _notch = 0f; Say(FxMath.Value < 0.5f ? "ath_ki_1" : "ath_ki_2", 0.3f, 1.25f); }
                }
            }
            float was = Shown;
            Shown += (Goal + 2.2f * FxMath.Sin(Age * 1.25f) - Shown) * (1f - FxMath.Exp(-dt * 3.2f));
            float off = FxMath.Abs(FxMath.Repeat(Shown + 180f, 360f) - 180f);
            bool on = off < Near;
            if (!Done)
            {
                _kept = on ? _kept + dt : 0f;
                if (_kept >= Hold) { Done = true; Say("ath_kapon_1", 0.5f); }
            }
            _helm.transform.localRotation = FxMath.RotZ(_wheel);
            _card.transform.localRotation = FxMath.RotZ(Shown);
            float glow = on ? 1f : 0.72f; // 合っている間は針の輪が明るい
            _ring.color = FxMath.Rgba(glow, glow, glow);
            float turn = dt > 0f ? FxMath.Clamp((Shown - was) / dt, -90f, 90f) : 0f;
            _sky.transform.localPosition = FxMath.V3(-0.12f * FxMath.Sin(Shown * 0.0174533f), 1.02f, 1f);
            _sky.transform.localRotation = FxMath.RotZ(turn * 0.02f);
        }
    }

    // ---- 水槽を磨く: たわしで硝子の藻をこすり落とす ----

    internal class Tank : Chore
    {
        internal const int Cols = 3, Rows = 3, Count = Cols * Rows;
        private const float Reach = 0.62f, Rub = 0.42f, RestX = 1.55f, RestY = -1.5f;

        internal readonly float[] Px = new float[Count], Py = new float[Count], Left = new float[Count];
        private readonly SpriteRenderer[] _moss = new SpriteRenderer[Count];
        private readonly float[] _size = new float[Count];
        private readonly SpriteRenderer[] _koi = new SpriteRenderer[2];
        private SpriteRenderer _brush;
        private float _bx = RestX, _by = RestY, _way, _splash, _happy;

        protected override string Sheet => "suisou";
        protected virtual string Name => "tank";
        protected virtual string Dirt => "koke";
        protected virtual string Brush => "tawashi";
        protected virtual float Turn => 360f; // 汚れの向きのばらつき
        internal override string State { get { int n = 0; foreach (float l in Left) if (l > 0f) n++; return $"{Name} left={n} t={Age:0.0}"; } }

        internal override void Build()
        {
            Scene();
            for (int i = 0; i < Count; i++)
            {
                Px[i] = (i % Cols - 1) * 1.22f + FxMath.Range(-0.2f, 0.2f);
                Py[i] = (i / Cols - 1) * 1.05f + 0.1f + FxMath.Range(-0.16f, 0.16f);
                Left[i] = 1f;
                _size[i] = FxMath.Range(0.95f, 1.25f);
                _moss[i] = Part(Dirt + i % 3, Px[i], Py[i], -2f - i * 0.01f);
                _moss[i].transform.localRotation = FxMath.RotZ(FxMath.Range(-0.5f, 0.5f) * Turn);
                _moss[i].transform.localScale = FxMath.V3(_size[i], _size[i], 1f);
            }
            _brush = Part(Brush, _bx, _by, -4f);
        }

        protected virtual void Scene()
        {
            Part("suisou", 0f, 0f, 0f);
            for (int i = 0; i < 2; i++) _koi[i] = Part("koi", 0f, 0f, -1f - i * 0.1f);
            _koi[1].transform.localScale = FxMath.V3(0.7f, 0.7f, 1f);
        }

        internal override void Step(float dt)
        {
            Age += dt;
            if (Held && !Done)
            {
                float x = FxMath.Clamp(X, -2.05f, 2.05f), y = FxMath.Clamp(Y, -1.85f, 1.85f), dx = x - _bx, dy = y - _by;
                float far = FxMath.Sqrt(dx * dx + dy * dy);
                float go = FxMath.Min(far, 16f * dt); // たわしの速さには上限がある (指を振り回しても一瞬では終わらない)
                if (far > 0.001f) { _bx += dx / far * go; _by += dy / far * go; }
                Scrub(go);
            }
            _brush.transform.localPosition = FxMath.V3(_bx, _by + (Held ? 0f : 0.03f * FxMath.Sin(Age * 2f)), -4f);
            if (Done) _happy += dt;
            Live(_happy);
        }

        // 奥で動く物。happy = 磨き終えてからの秒
        protected virtual void Live(float happy)
        {
            for (int i = 0; i < 2; i++)
            {
                float w = (i == 0 ? 0.55f : -0.8f) * (Done ? 1f : 0.7f), a = Age * w + i * 2f, pace = FxMath.Cos(a) * (w > 0f ? 1f : -1f);
                _koi[i].transform.localPosition = FxMath.V3(1.35f * FxMath.Sin(a), (i == 0 ? 0.35f : -0.55f) + 0.2f * FxMath.Sin(Age * 1.1f + i) + 0.25f * FxMath.Sin(happy * 6f) * FxMath.Clamp01(happy * 3f), -1f - i * 0.1f);
                _koi[i].flipX = pace < 0f;
            }
        }

        private void Scrub(float moved)
        {
            if (moved <= 0f) return;
            bool hit = false;
            int left = 0;
            for (int i = 0; i < Count; i++)
            {
                if (Left[i] <= 0f) continue;
                float dx = Px[i] - _bx, dy = Py[i] - _by;
                if (dx * dx + dy * dy < Reach * Reach)
                {
                    hit = true;
                    Left[i] -= moved * Rub;
                    if (Left[i] <= 0f) { _moss[i].enabled = false; Say("ath_tama_2", 0.4f, 1.2f); continue; }
                    float s = _size[i] * (0.72f + 0.28f * Left[i]);
                    _moss[i].transform.localScale = FxMath.V3(s, s, 1f);
                    _moss[i].color = FxMath.Rgba(1f, 1f, 1f, 0.3f + 0.7f * Left[i]);
                }
                left++;
            }
            if (left == 0) { Done = true; Say("ath_shizuku_1", 0.7f); return; }
            _way += moved;
            if (!hit || _way < 0.9f || Age - _splash < 0.16f) return;
            _way = 0f;
            _splash = Age;
            Say(FxMath.Value < 0.5f ? "ath_zabu_1" : "ath_zabu_2", 0.28f, FxMath.Range(1.25f, 1.5f));
        }
    }

    // 湯船を磨く: 檜の湯船のぬめりをブラシで落とす。終えると湯が張られ、あひるが浮く
    private sealed class Bath : Tank
    {
        private const float Floor = -1.92f, Deep = 2.1f;
        private SpriteRenderer _yu, _top, _duck;
        protected override string Sheet => "yubune";
        protected override string Name => "bath";
        protected override string Dirt => "nume";
        protected override string Brush => "burashi";
        protected override float Turn => 40f; // 垂れた向きが分かるように、あまり回さない

        protected override void Scene()
        {
            Part("yubune", 0f, 0f, 0f);
            _yu = Part("yu", 0f, Floor, -3f);
            _top = Part("yuue", 0f, Floor, -3.1f);
            _duck = Part("ahiru", -1.55f, Floor + 0.2f, -1.5f);
            _yu.enabled = _top.enabled = false;
        }

        protected override void Live(float happy)
        {
            if (happy <= 0f) return;
            float up = Deep * (1f - FxMath.Exp(-happy * 3.2f)), y = Floor + up;
            _yu.enabled = _top.enabled = true;
            _yu.transform.localScale = FxMath.V3(1f, FxMath.Max(up, 0.01f), 1f);
            _top.transform.localPosition = FxMath.V3(0f, y, -3.1f);
            _duck.transform.localPosition = FxMath.V3(-1.55f + 0.5f * happy, y + 0.13f + 0.03f * FxMath.Sin(happy * 7f), -1.5f);
            _duck.transform.localRotation = FxMath.RotZ(5f * FxMath.Sin(happy * 6f));
        }
    }

    // ---- 待って取り出す: 4 つを鍋へ入れ、本編の検査と同じ秒数だけ待ち、戻って来て皿へ取る。待つ間は本編の時計が進むので、別の仕事へ行ける ----

    internal abstract class Pot : Chore
    {
        internal const int Count = 4;
        internal const float MouthY = -0.35f;
        private const float Grab = 0.46f, Steam = 1.7f;

        internal readonly float[] Px = new float[Count], Py = new float[Count];
        internal readonly bool[] Set = new bool[Count]; // 入れ終えた・取り終えた
        internal int Phase { get; private set; } = -1;  // 0 入れる・1 待つ・2 取る
        private readonly SpriteRenderer[] _item = new SpriteRenderer[Count], _puff = new SpriteRenderer[4];
        private readonly float[] _sink = new float[Count], _pop = new float[Count];
        private static Color Wet => FxMath.Rgba(0.7f, 0.93f, 0.9f); // 湯の中の色
        private int _drag = -1, _told = -1;

        protected abstract string Name { get; }
        protected abstract string Back { get; }
        protected abstract string Raw(int i);
        protected abstract string Ready(int i);
        protected virtual bool Clear => false;              // 湯が澄んでいて、入れた物が底に見える
        protected SpriteRenderer Item(int i) => _item[i];
        internal override string State => $"{Name} phase={Phase} left={Left()} t={Age:0.0}";

        // 左右の置き場 (2 列 x 2 段)
        internal static float SlotX(int i, bool right) => (right ? 1.4f : -1.95f) + i % 2 * 0.55f;
        internal static float SlotY(int i) => i < 2 ? -1.3f : -0.72f;
        internal static float BobX(int i) => (i - 1.5f) * 0.42f;

        internal override void Build()
        {
            Part(Back, 0f, 0f, 0f);
            for (int i = 0; i < _puff.Length; i++) _puff[i] = Part("yuge", 0f, 0f, -3f, "eki");
            for (int i = 0; i < Count; i++) _item[i] = Part(Raw(i), SlotX(i, false), SlotY(i), -2f);
            Enter(Task.TimerStarted switch { NormalPlayerTask.TimerState.NotStarted => 0, NormalPlayerTask.TimerState.Started => 1, _ => 2 });
        }

        private int Left()
        {
            int n = 0;
            foreach (bool b in Set) if (!b) n++;
            return n;
        }

        private void Enter(int phase)
        {
            Phase = phase;
            _drag = -1;
            for (int i = 0; i < Count; i++)
            {
                Set[i] = false;
                _sink[i] = 0f;
                _item[i].enabled = phase != 1 || Clear;
                _item[i].color = phase == 0 || !Clear ? Color.white : Wet;
                _pop[i] = 0f;
                _item[i].transform.localScale = Vector3.one;
                Px[i] = phase != 0 ? BobX(i) : SlotX(i, false);
                Py[i] = phase != 0 ? MouthY : SlotY(i);
                if (phase == 2) _item[i].sprite = Pic(Ready(i));
            }
            if (phase != 1) Note(new Text("SkyChores." + Key + (phase == 0 ? ".Hint" : ".Take")).ToString());
        }

        internal override void Step(float dt)
        {
            Age += dt;
            if (Phase == 1)
            {
                int left = (int)FxMath.Max(0f, Task.TaskTimer + 0.99f);
                if (left != _told) { _told = left; Note(new Text("SkyChores." + Key + ".Wait").With("n", left.ToString()).ToString()); }
                if (!Leave && Task.TimerStarted == NormalPlayerTask.TimerState.Finished) { Enter(2); Say("ath_tama_1", 0.5f); }
            }
            else Carry(dt);
            for (int i = 0; i < Count; i++)
            {
                if (_sink[i] > 0f)
                {
                    _sink[i] = FxMath.Max(0f, _sink[i] - dt * 5f);
                    if (Clear)
                    {
                        // 湯の底へ沈んで、色が湯に染まる
                        float d = 1f - _sink[i], z = 1f - 0.12f * d;
                        Px[i] += (BobX(i) - Px[i]) * (1f - FxMath.Exp(-dt * 9f));
                        _item[i].transform.localScale = FxMath.V3(z, z, 1f);
                        _item[i].color = Color.Lerp(Color.white, Wet, d);
                    }
                    else
                    {
                        _item[i].transform.localScale = FxMath.V3(_sink[i], _sink[i], 1f);
                        if (_sink[i] <= 0f) _item[i].enabled = false;
                    }
                }
                if (_pop[i] > 0f)
                {
                    _pop[i] = FxMath.Max(0f, _pop[i] - dt * 4f);
                    float z = 1f + 0.22f * FxMath.Sin(_pop[i] * 3.1416f);
                    _item[i].transform.localScale = FxMath.V3(z, z, 1f);
                }
                bool under = Clear && i != _drag && (Phase == 0 ? Set[i] : !Set[i]);
                if (Clear && Phase != 0) _item[i].color = Color.Lerp(_item[i].color, under ? Wet : Color.white, 1f - FxMath.Exp(-dt * 12f));
                float bob = under && Phase != 0 ? 0.015f * FxMath.Sin(Age * 2.1f + i * 1.7f) : Phase == 2 && !Set[i] && i != _drag ? 0.035f * FxMath.Sin(Age * 3.2f + i * 1.7f) : 0f;
                _item[i].transform.localPosition = FxMath.V3(Px[i], Py[i] + bob, i == _drag ? -4f : -2f - i * 0.01f);
            }
            Simmer(dt);
            float heat = Phase == 0 ? 0.35f : 1f;
            for (int i = 0; i < _puff.Length; i++)
            {
                float u = FxMath.Repeat(Age / Steam + i * 0.25f, 1f);
                _puff[i].transform.localPosition = FxMath.V3(0.45f * FxMath.Sin(i * 2.4f) + 0.12f * FxMath.Sin(Age + i), MouthY + 0.15f + 1.2f * u, -3f);
                float s = 0.6f + 0.9f * u;
                _puff[i].transform.localScale = FxMath.V3(s, s, 1f);
                _puff[i].color = FxMath.Rgba(1f, 1f, 1f, 2.4f * u * (1f - u) * heat);
            }
            Hum("ath_waki", Done ? 0f : 0.1f + 0.16f * heat, 1.1f, dt);
        }

        // 鍋の中だけの動き (泡など)
        protected virtual void Simmer(float dt) { }

        private void Carry(float dt)
        {
            if (Done || Leave) return;
            if (Pressed && _drag < 0)
            {
                float best = Grab * Grab;
                for (int i = 0; i < Count; i++)
                {
                    if (Set[i]) continue;
                    float dx = Px[i] - X, dy = Py[i] - Y, d = dx * dx + dy * dy;
                    if (d < best) { best = d; _drag = i; }
                }
                if (_drag >= 0) Say("ath_ki_1", 0.25f, 1.4f);
            }
            if (_drag >= 0 && Held)
            {
                float k = 1f - FxMath.Exp(-dt * 24f);
                Px[_drag] += (FxMath.Clamp(X, -2.3f, 2.3f) - Px[_drag]) * k;
                Py[_drag] += (FxMath.Clamp(Y, -2f, 2f) - Py[_drag]) * k;
            }
            else if (_drag >= 0) { Release(_drag); _drag = -1; }
        }

        private void Release(int i)
        {
            if (Phase == 0)
            {
                if (FxMath.Abs(Px[i]) < 1.05f && Py[i] > MouthY - 0.6f && Py[i] < MouthY + 0.9f)
                {
                    Set[i] = true;
                    _sink[i] = 1f;
                    if (!Clear) Px[i] *= 0.6f;
                    Py[i] = MouthY;
                    Say(i % 2 == 0 ? "ath_zabu_1" : "ath_zabu_2", 0.4f, 1.3f);
                    if (Left() == 0) Start();
                    return;
                }
                Px[i] = SlotX(i, false);
                Py[i] = SlotY(i);
                return;
            }
            if (Px[i] > 0.95f)
            {
                int at = Count - Left();
                Set[i] = true;
                Px[i] = SlotX(at, true);
                Py[i] = SlotY(at);
                _pop[i] = 1f;
                Say("ath_tama_2", 0.5f, 1f + 0.08f * at);
                if (Left() == 0) { Done = true; Say("ath_shizuku_1", 0.7f); }
                return;
            }
            Px[i] = BobX(i);
            Py[i] = MouthY;
        }

        // 待つ秒数 (本編の検査と同じ)
        protected float Total { get { var g = Game.TryCast<SampleMinigame>(); return g && g.TimePerStep > 1f ? g.TimePerStep : 60f; } }

        // 本編の検査の画面と同じ待ち方を始める (途中で場所が替わって本編の画面に戻っても、続きになる)
        private void Start()
        {
            var g = Game.TryCast<SampleMinigame>();
            Task.TaskTimer = Total;
            Task.TimerStarted = NormalPlayerTask.TimerState.Started;
            if (g)
            {
                g.AnomalyId = FxMath.Range(0, 5);
                g.State = SampleMinigame.States.Processing;
            }
            Leave = true;
            Phase = 1;
        }
    }

    // 温泉卵をゆでる
    private sealed class Egg : Pot
    {
        protected override string Sheet => "tamago";
        protected override string Name => "egg";
        protected override string Back => "onsen";
        protected override string Raw(int i) => "tama";
        protected override string Ready(int i) => "tama";
        protected override bool Clear => true;

        private const int Bubbles = 7;
        private readonly SpriteRenderer[] _awa = new SpriteRenderer[Bubbles], _dark = new SpriteRenderer[Count];

        internal override void Build()
        {
            for (int i = 0; i < Bubbles; i++) _awa[i] = Part("awa", 0f, 0f, -2.5f);
            base.Build();
            for (int i = 0; i < Count; i++)
            {
                _dark[i] = Part("tamaK", 0f, 0f, 0f);
                _dark[i].transform.SetParent(Item(i).transform, false);
                _dark[i].transform.localPosition = FxMath.V3(0f, 0f, -0.005f);
            }
        }

        protected override void Simmer(float dt)
        {
            // 湯の中で、待った分だけ殻が黒くなっていく
            float black = Phase == 2 ? 1f : Phase == 1 ? FxMath.Clamp01(1f - Task.TaskTimer / FxMath.Max(Total, 1f)) : 0f;
            for (int i = 0; i < Count; i++)
            {
                var c = Item(i).color;
                _dark[i].color = FxMath.Rgba(c.r, c.g, c.b, black);
            }
            // 湯の底から立つ泡
            for (int i = 0; i < Bubbles; i++)
            {
                float pace = 0.7f + 0.13f * (i % 3), t = Age * pace + i * 0.37f, u = FxMath.Repeat(t, 1f);
                int n = (int)t; // 1 つ消えるたびに、次は別の所から
                float x = 0.78f * FxMath.Sin(n * 2.4f + i * 1.9f), y = MouthY - 0.28f + 0.16f * FxMath.Sin(n * 1.7f + i);
                _awa[i].transform.localPosition = FxMath.V3(x + 0.02f * FxMath.Sin(Age * 7f + i), y + 0.42f * u, -2.5f);
                float s = 0.35f + 0.65f * u;
                _awa[i].transform.localScale = FxMath.V3(s, s, 1f);
                _awa[i].color = FxMath.Rgba(0.85f, 1f, 0.98f, 0.75f * FxMath.Clamp01(6f * (1f - u)) * (Phase == 0 ? 0.6f : 1f));
            }
        }
    }

    // 煮込みを味見する
    private sealed class Taste : Pot
    {
        protected override string Sheet => "ajimi";
        protected override string Name => "taste";
        protected override string Back => "chubo";
        protected override string Raw(int i) => "gu" + i;
        protected override string Ready(int i) => "sara";
    }

    // 薬を煎じる
    private sealed class Medicine : Pot
    {
        protected override string Sheet => "kusuri";
        protected override string Name => "medicine";
        protected override string Back => "yakubeya";
        protected override string Raw(int i) => "yaku" + i;
        protected override string Ready(int i) => "tsutsumi";
    }

    // ---- 狙って撃つ: 本編の小惑星と同じ数だけ当てる。1 つ当てるごとに本編の段が進むので、途中で閉じても数は残る ----

    internal abstract class Range : Chore
    {
        protected void Hit()
        {
            if (Task.taskStep >= Task.MaxStep - 1) Done = true;
            else Task.NextStep();
        }

        protected void Night(string key, Color tint) => Put("Sky", SkyCut(key, 4.3f, 3.4f, 150f), 0f, 0.28f, 1f).color = tint;

        // 筒先を (x, y) へ向ける
        protected static void Aim(SpriteRenderer gun, float gx, float gy, float x, float y) =>
            gun.transform.localRotation = FxMath.RotZ(FxMath.Atan2(y - gy, x - gx) * 57.29578f - 90f);
    }

    // 隕石を水鉄砲で落とす (天空の湯)
    internal sealed class Meteor : Range
    {
        internal const int Count = 5;
        private const float GunX = 0f, GunY = -2.15f, Muzzle = 1.2f, Cool = 0.16f, Far = 0.33f;

        internal readonly float[] Px = new float[Count], Py = new float[Count];
        internal readonly bool[] Live = new bool[Count];
        private readonly float[] _vx = new float[Count], _vy = new float[Count], _spin = new float[Count], _size = new float[Count], _wait = new float[Count], _grow = new float[Count];
        private readonly SpriteRenderer[] _rock = new SpriteRenderer[Count];
        private const int Bits = 12;
        private readonly SpriteRenderer[] _bit = new SpriteRenderer[Bits];
        private readonly float[] _bx = new float[Bits], _by = new float[Bits], _bu = new float[Bits], _bv = new float[Bits], _life = new float[Bits];
        private SpriteRenderer _gun, _jet, _mark, _splash;
        private int _next;
        private float _cool, _shot, _wet;

        protected override string Sheet => "tenku";
        internal override string State => $"meteor step={Task.taskStep}/{Task.MaxStep} t={Age:0.0}";

        internal override void Build()
        {
            Night("meteor", FxMath.Rgba(0.72f, 0.78f, 0.95f));
            Part("tenku", 0f, 0f, 0f);
            for (int i = 0; i < Count; i++) { _rock[i] = Part("inseki" + i % 3, 0f, 0f, 0.5f - i * 0.01f); _rock[i].enabled = false; _wait[i] = 0.3f + i * 0.45f; }
            for (int i = 0; i < Bits; i++) { _bit[i] = Part("kake", 0f, 0f, 0.4f); _bit[i].enabled = false; }
            _splash = Part("shibuki", 0f, 0f, 0.35f);
            _splash.enabled = false;
            _jet = Ink("ekisuji", FxMath.Rgba(0.62f, 0.9f, 0.96f), 0f, 0f, -1f);
            _jet.enabled = false;
            _gun = Part("mizuju", GunX, GunY, -2f);
            _mark = Part("nerai", 0f, 0.4f, -3f);
        }

        internal override void Step(float dt)
        {
            Age += dt;
            for (int i = 0; i < Count; i++)
            {
                if (!Live[i])
                {
                    _wait[i] -= dt;
                    if (_wait[i] > 0f || Done) continue;
                    Live[i] = true;
                    Px[i] = FxMath.Range(-0.9f, 2f);
                    Py[i] = 1.9f;
                    _grow[i] = 0f;
                    _vx[i] = -FxMath.Range(0.15f, 0.6f);
                    _vy[i] = -FxMath.Range(0.75f, 1.2f);
                    _spin[i] = FxMath.Range(-90f, 90f);
                    _size[i] = FxMath.Range(0.8f, 1.15f);
                    _rock[i].enabled = true;
                }
                Px[i] += _vx[i] * dt;
                Py[i] += _vy[i] * dt;
                _grow[i] = FxMath.Min(1f, _grow[i] + dt * 3.5f); // 枠の上へはみ出さないように、遠くから近づく形で出す
                float size = _size[i] * (0.15f + 0.85f * _grow[i]);
                _rock[i].transform.localScale = FxMath.V3(size, size, 1f);
                _rock[i].transform.localPosition = FxMath.V3(Px[i], Py[i], 0.5f - i * 0.01f);
                _rock[i].transform.localRotation = FxMath.RotZ(_spin[i] * Age);
                if (Py[i] < -1.7f) Gone(i, 0.2f);
            }
            _cool -= dt;
            if (Held || Pressed) { _mark.transform.localPosition = FxMath.V3(X, Y, -3f); Aim(_gun, GunX, GunY, X, FxMath.Max(Y, GunY + 0.4f)); }
            if (Pressed && _cool <= 0f && !Done) Fire();
            _shot -= dt;
            _wet -= dt;
            _jet.enabled = _shot > 0f;
            _splash.enabled = _wet > 0f;
            if (_wet > 0f) { float u = 1f - _wet / 0.25f, s = 0.5f + 0.7f * u; _splash.transform.localScale = FxMath.V3(s, s, 1f); _splash.color = FxMath.Rgba(1f, 1f, 1f, 1f - u); }
            for (int i = 0; i < Bits; i++)
            {
                if (_life[i] <= 0f) continue;
                _life[i] -= dt;
                _bv[i] -= 5f * dt;
                _bx[i] += _bu[i] * dt;
                _by[i] += _bv[i] * dt;
                _bit[i].enabled = _life[i] > 0f;
                _bit[i].transform.localPosition = FxMath.V3(_bx[i], _by[i], 0.4f);
                _bit[i].transform.localRotation = FxMath.RotZ(_life[i] * 500f);
            }
        }

        private void Gone(int i, float wait)
        {
            Live[i] = false;
            _rock[i].enabled = false;
            _wait[i] = wait;
        }

        private void Fire()
        {
            _cool = Cool;
            _shot = 0.09f;
            Say("ath_zabu_2", 0.3f, FxMath.Range(1.6f, 1.9f));
            float dx = X - GunX, dy = FxMath.Max(Y, GunY + 0.4f) - GunY, len = FxMath.Sqrt(dx * dx + dy * dy);
            float mx = GunX + dx / len * Muzzle, my = GunY + dy / len * Muzzle;
            _jet.transform.localPosition = FxMath.V3(X, Y, -1f);
            _jet.transform.localRotation = FxMath.RotZ(FxMath.Atan2(my - Y, mx - X) * 57.29578f + 90f);
            _jet.transform.localScale = FxMath.V3(1.1f, FxMath.Max(0.05f, len - Muzzle), 1f);
            int hit = -1;
            float best = 9f;
            for (int i = 0; i < Count; i++)
            {
                if (!Live[i]) continue;
                float ex = Px[i] - X, ey = Py[i] - Y, d = ex * ex + ey * ey, r = Far * _size[i] + 0.17f;
                if (d < r * r && d < best) { best = d; hit = i; }
            }
            _wet = 0.25f;
            _splash.transform.localPosition = FxMath.V3(X, Y, 0.35f);
            if (hit < 0) return;
            for (int k = 0; k < 4; k++)
            {
                int b = _next++ % Bits;
                _bx[b] = Px[hit];
                _by[b] = Py[hit];
                _bu[b] = FxMath.Range(-1.6f, 1.6f);
                _bv[b] = FxMath.Range(0.2f, 2.2f);
                _life[b] = 0.55f;
            }
            Say("hull_pelt_1", 0.4f, FxMath.Range(1.1f, 1.35f));
            Gone(hit, FxMath.Range(0.1f, 0.5f));
            Hit();
        }
    }

    // 花火を上げる (中庭): 玉が上りきって、縮む輪が重なった時に押す。早過ぎると不発
    internal sealed class Hanabi : Range
    {
        internal const int Count = 3;
        internal const float Fly = 1.1f;
        private const float Early = 0.2f, Late = 0.24f, Gap = 0.8f, Near = 0.62f, TubeY = -1.25f, Show = 0.95f;

        internal readonly float[] Px = new float[Count], Py = new float[Count], T = new float[Count];
        internal readonly bool[] Up = new bool[Count];
        private readonly float[] _from = new float[Count], _ax = new float[Count], _ay = new float[Count], _open = new float[Count], _size = new float[Count];
        private readonly SpriteRenderer[] _shell = new SpriteRenderer[Count], _ring = new SpriteRenderer[Count], _bloom = new SpriteRenderer[Count];
        private readonly Sprite[] _blooms = new Sprite[4];
        private float _wait = 0.5f;
        private int _shots;

        protected override string Sheet => "hanabi";
        internal override string State => $"hanabi step={Task.taskStep}/{Task.MaxStep} shots={_shots} t={Age:0.0}";

        internal override void Build()
        {
            Night("hanabi", FxMath.Rgba(0.3f, 0.34f, 0.5f));
            Part("nakaniwa", 0f, 0f, 0f);
            for (int i = 0; i < 4; i++) _blooms[i] = Pic("hana" + i);
            for (int i = 0; i < Count; i++)
            {
                _bloom[i] = Part("hana0", 0f, 0f, 0.6f - i * 0.01f);
                _shell[i] = Part("hitama", 0f, 0f, 0.4f);
                _ring[i] = Part("wa", 0f, 0f, 0.3f);
                _bloom[i].enabled = _shell[i].enabled = _ring[i].enabled = false;
            }
        }

        internal override void Step(float dt)
        {
            Age += dt;
            _wait -= dt;
            if (_wait <= 0f && !Done)
                for (int i = 0; i < Count; i++)
                {
                    if (Up[i] || _open[i] > 0f) continue;
                    Up[i] = true;
                    T[i] = 0f;
                    _from[i] = (_shots++ % 3 - 1) * 1.2f;
                    _ax[i] = FxMath.Clamp(_from[i] + FxMath.Range(-0.5f, 0.5f), -1.35f, 1.35f);
                    _ay[i] = FxMath.Range(0.25f, 1.05f);
                    _wait = Gap;
                    Say("flt_whiz_" + (1 + _shots % 4), 0.16f, 1.2f);
                    break;
                }
            if (Pressed && !Done) Touch();
            for (int i = 0; i < Count; i++)
            {
                if (Up[i])
                {
                    T[i] += dt;
                    float u = FxMath.Min(1f, T[i] / Fly), e = 1f - (1f - u) * (1f - u), over = FxMath.Max(0f, T[i] - Fly);
                    Px[i] = _from[i] + (_ax[i] - _from[i]) * u;
                    Py[i] = TubeY + (_ay[i] - TubeY) * e - 1.2f * over * over;
                    _shell[i].transform.localPosition = FxMath.V3(Px[i], Py[i], 0.4f);
                    bool now = T[i] > Fly - Early;
                    float r = 0.19f + 0.75f * (1f - u);
                    _ring[i].enabled = u > 0.3f;
                    _ring[i].transform.localPosition = FxMath.V3(Px[i], Py[i], 0.3f);
                    _ring[i].transform.localScale = FxMath.V3(r * 2f, r * 2f, 1f);
                    _ring[i].color = now ? FxMath.Rgba(1f, 0.78f, 0.25f) : FxMath.Rgba(1f, 1f, 1f, 0.55f);
                    if (T[i] > Fly + Late) Up[i] = false;
                }
                _shell[i].enabled = Up[i];
                if (!Up[i]) _ring[i].enabled = false;
                if (_open[i] <= 0f) continue;
                _open[i] -= dt;
                float v = 1f - FxMath.Max(0f, _open[i]) / Show, grow = 1f - FxMath.Exp(-v * 9f);
                _bloom[i].enabled = _open[i] > 0f;
                _bloom[i].transform.localScale = FxMath.V3(_size[i] * grow, _size[i] * grow, 1f);
                _bloom[i].transform.localPosition = FxMath.V3(Px[i], Py[i] - 0.18f * v * v, 0.6f - i * 0.01f);
                _bloom[i].color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01(1.9f * (1f - v)));
            }
        }

        private void Touch()
        {
            int at = -1;
            float best = Near * Near;
            for (int i = 0; i < Count; i++)
            {
                if (!Up[i] || T[i] < 0.3f) continue;
                float dx = Px[i] - X, dy = Py[i] - Y, d = dx * dx + dy * dy;
                if (d < best) { best = d; at = i; }
            }
            if (at < 0) return;
            Up[at] = false;
            if (T[at] < Fly - Early) { Say("ath_ki_2", 0.3f, 0.9f); return; } // 不発
            _open[at] = Show;
            _size[at] = FxMath.Range(0.6f, 0.8f);
            _bloom[at].sprite = _blooms[_shots % 4];
            Say("hull_pelt_" + (1 + _shots % 3), 0.5f, 0.85f);
            Say("burn_sizzle", 0.22f, 1.5f);
            Hit();
        }
    }

    // 射的 (ゲームセンター): 棚を流れる的をコルクの銃で撃ち落とす。段ごとに速さと向きが違う。全部当てると景品が出る
    internal sealed class Shateki : Range
    {
        internal const int Rows = 3, PerRow = 5, Count = Rows * PerRow;
        internal const float Scale = 0.85f;
        private const float Wide = 1.02f, GunX = 0f, GunY = -2.05f, Muzzle = 1.25f, Cool = 0.28f, Gravity = 9f, Floor = -2.3f;
        private static readonly float[] ShelfY = { 0.6f, -0.3f, -1.2f }, Pace = { 0.5f, -0.7f, 0.9f };

        internal readonly float[] Px = new float[Count], Py = new float[Count];
        internal readonly bool[] Live = new bool[Count];
        // 撃たれて落ちている的
        private readonly bool[] _fall = new bool[Count];
        private readonly float[] _fx = new float[Count], _fy = new float[Count], _fu = new float[Count], _fv = new float[Count], _turn = new float[Count], _spin = new float[Count];
        private readonly SpriteRenderer[] _mato = new SpriteRenderer[Count];
        private SpriteRenderer _gun, _cork, _mark, _prize;
        private float _won;
        private float _cool, _shot, _sx, _sy;

        protected override string Sheet => "shateki";
        internal override string State => $"shateki step={Task.taskStep}/{Task.MaxStep} t={Age:0.0}";

        internal override void Build()
        {
            Part("tana", 0f, 0f, 1f);
            Part("yataiw", 0f, 0f, 0f);
            for (int i = 0; i < Count; i++)
            {
                int row = i / PerRow;
                _mato[i] = Part("mato" + (i + row) % 3, 0f, 0f, 0.6f - i * 0.01f);
                _mato[i].transform.localScale = FxMath.V3(Scale, Scale, 1f);
                Px[i] = (i % PerRow - 2) * Wide;
                Py[i] = ShelfY[row];
                Live[i] = true;
            }
            _cork = Part("koruku", 0f, 0f, -1f);
            _cork.enabled = false;
            _gun = Part("juu", GunX, GunY, -2f);
            _mark = Part("nerai", 0f, 0.4f, -3f, "tenku");
            _prize = Part("kei" + FxMath.Range(0, 5), 0f, -0.75f, -4f);
            _prize.enabled = false;
        }

        internal override void Step(float dt)
        {
            Age += dt;
            const float half = PerRow * Wide * 0.5f;
            for (int i = 0; i < Count; i++)
            {
                int row = i / PerRow;
                Px[i] += Pace[row] * dt;
                if (FxMath.Abs(Px[i]) > half)
                {
                    Px[i] += (Px[i] > 0f ? -2f : 2f) * half;
                    if (!_fall[i]) Live[i] = true; // 枠の裏で、落ちた的を立て直す
                }
                if (_fall[i])
                {
                    _fv[i] -= Gravity * dt;
                    _fx[i] += _fu[i] * dt;
                    _fy[i] += _fv[i] * dt;
                    _turn[i] += _spin[i] * dt;
                    _mato[i].transform.localPosition = FxMath.V3(_fx[i], _fy[i], 0.3f); // 棚と、ほかの的の手前を落ちる
                    _mato[i].transform.localRotation = FxMath.RotZ(_turn[i]);
                    if (_fy[i] > Floor) continue;
                    _fall[i] = false;
                    _mato[i].transform.localRotation = FxMath.RotZ(0f);
                }
                _mato[i].enabled = Live[i] && FxMath.Abs(Px[i]) < 2.26f; // 枠の柱の外へは出さない
                _mato[i].transform.localPosition = FxMath.V3(Px[i], Py[i], 0.6f - i * 0.01f);
            }
            if (Done)
            {
                _won = FxMath.Min(1f, _won + dt * 3f);
                float grow = 2.1f * _won * (1f + 0.35f * FxMath.Sin(_won * 3.1416f));
                _prize.enabled = true;
                _prize.transform.localScale = FxMath.V3(grow, grow, 1f);
            }
            _cool -= dt;
            if (Held || Pressed) { _mark.transform.localPosition = FxMath.V3(X, Y, -3f); Aim(_gun, GunX, GunY, X, FxMath.Max(Y, GunY + 0.4f)); }
            if (Pressed && _cool <= 0f && !Done) Fire();
            _shot -= dt;
            _cork.enabled = _shot > 0f;
            if (_shot <= 0f) return;
            float v = 1f - _shot / 0.1f, s = 1f - 0.5f * v;
            _cork.transform.localPosition = FxMath.V3(_sx + (X - _sx) * v, _sy + (Y - _sy) * v, -1f);
            _cork.transform.localScale = FxMath.V3(s, s, 1f);
        }

        private void Fire()
        {
            _cool = Cool;
            _shot = 0.1f;
            float dx = X - GunX, dy = FxMath.Max(Y, GunY + 0.4f) - GunY, len = FxMath.Sqrt(dx * dx + dy * dy);
            _sx = GunX + dx / len * Muzzle;
            _sy = GunY + dy / len * Muzzle;
            Say("ath_ki_3", 0.5f, 1.5f);
            int hit = -1;
            float best = 9f;
            for (int i = 0; i < Count; i++)
            {
                if (!Live[i] || FxMath.Abs(Px[i]) > 2.05f) continue;
                float ex = FxMath.Abs(Px[i] - X), ey = Y - Py[i];
                if (ex < 0.34f && ey > -0.05f && ey < 0.76f && ex < best) { best = ex; hit = i; }
            }
            if (hit < 0) return;
            // 当たった側と反対へ弾かれて、回りながら落ちる
            float push = Px[hit] - X;
            Live[hit] = false;
            _fall[hit] = true;
            _fx[hit] = Px[hit];
            _fy[hit] = Py[hit];
            _fu[hit] = FxMath.Clamp(push * 4f, -1.2f, 1.2f) + FxMath.Range(-0.3f, 0.3f);
            _fv[hit] = FxMath.Range(1.5f, 2.2f);
            _turn[hit] = 0f;
            _spin[hit] = (push > 0f ? -1f : 1f) * FxMath.Range(220f, 420f);
            _mato[hit].enabled = true;
            Say("ath_ki_4", 0.5f, FxMath.Range(0.95f, 1.15f));
            Hit();
            if (Done) Say("ath_kapon_2", 0.6f, 1.1f);
        }
    }

    // ---- 札を通す (カードのスワイプ): 札を溝の入口へ差し、溝を走る光と同じ速さで出口まで引く。離れ過ぎるか手を離すとやり直し ----

    internal abstract class Swipe : Chore
    {
        internal const float Run = 1.25f;
        private const float Ready = 0.35f, Slip = 0.68f, Near = 0.5f, Back = 0.45f;

        internal float Px, Py;
        internal bool In { get; private set; }  // 溝に入っている
        internal float Light { get; private set; } // 光の進み 0〜1
        private float _u, _t, _bad;
        private bool _drag;
        private SpriteRenderer _card, _glow, _green, _red;

        protected abstract string Name { get; }
        protected abstract string Scene { get; }
        protected abstract string Card { get; }
        protected abstract string Lip { get; }
        protected virtual bool Down => false; // 縦の溝 (上から下へ)
        internal override string State => $"{Name} in={In} light={Light:0.00} u={_u:0.00} t={Age:0.0}";

        // 溝の入口と出口
        internal float X0 => Down ? 0.55f : -1.5f;
        internal float Y0 => Down ? 1.05f : 0.35f;
        internal float X1 => Down ? 0.55f : 1.5f;
        internal float Y1 => Down ? -0.9f : 0.35f;
        private float RestX => -1.55f;
        private float RestY => Down ? -1.4f : -1.55f;

        internal override void Build()
        {
            Part(Scene, 0f, 0f, 0f);
            Part(Lip, Down ? 0.55f : 0f, Down ? 0.1f : 0.3f, -3f);
            _glow = Part("hikari", X0, Y0, -3.5f, "eki");
            if (Down) _glow.transform.localRotation = FxMath.RotZ(90f);
            float lx = Down ? 2.04f : 1.85f, ly = Down ? -0.25f : Scene == "kikai" ? 0.68f : 0.7f;
            _green = Part("ledG", lx, ly, -1f, "eki");
            _red = Part("ledR", lx, ly, -1f, "eki");
            _green.enabled = _red.enabled = false;
            Px = RestX;
            Py = RestY;
            _card = Part(Card, Px, Py, -4f);
        }

        internal override void Step(float dt)
        {
            Age += dt;
            float k = 1f - FxMath.Exp(-dt * 26f);
            if (!Done)
            {
                if (Pressed && !_drag && FxMath.Abs(X - Px) < 0.62f && FxMath.Abs(Y - Py) < 0.55f) { _drag = true; Say("ath_ki_1", 0.25f, 1.5f); }
                if (_drag && !Held) { _drag = false; if (In) Fail(); }
                if (_drag && !In)
                {
                    Px += (X - Px) * k;
                    Py += (Y - Py) * k;
                    float dx = Px - X0, dy = Py - Y0;
                    if (dx * dx + dy * dy < Near * Near) { In = true; _u = _t = Light = 0f; Say("ath_ki_4", 0.35f, 1.3f); }
                }
                if (In) Slide(dt, k);
                else if (!_drag)
                {
                    // 皿へ戻る
                    Px += (RestX - Px) * (1f - FxMath.Exp(-dt * 10f));
                    Py += (RestY - Py) * (1f - FxMath.Exp(-dt * 10f));
                }
            }
            _bad = FxMath.Max(0f, _bad - dt);
            _red.enabled = _bad > 0f;
            _green.enabled = Done;
            _card.transform.localPosition = FxMath.V3(Px, Py, In ? -2f : -4f);
            _glow.enabled = !Done;
            _glow.transform.localPosition = FxMath.V3(X0 + (X1 - X0) * Light, Y0 + (Y1 - Y0) * Light - (Down ? 0f : 0.05f), -3.5f);
            float pulse = In ? 1f : 0.68f + 0.32f * FxMath.Sin(Age * 5f); // 差す前は、入口で息をするように光って待つ
            _glow.color = FxMath.Rgba(1f, 1f, 1f, pulse);
            float size = In ? 1.45f : 1.05f + 0.25f * pulse;
            _glow.transform.localScale = FxMath.V3(size, size, 1f);
        }

        private void Slide(float dt, float k)
        {
            float len = Down ? Y0 - Y1 : X1 - X0, want = FxMath.Clamp01(Down ? (Y0 - Y) / len : (X - X0) / len);
            _u += (want - _u) * k;
            _t += dt;
            Light = FxMath.Clamp01((_t - Ready) / Run);
            Px = X0 + (X1 - X0) * _u;
            Py = Y0 + (Y1 - Y0) * _u;
            if (FxMath.Abs(_u - Light) * len > Slip) { Fail(); return; }
            if (Light < 1f || _u < 0.93f) { if (_t > Ready + Run + 0.5f) Fail(); return; }
            Done = true;
            Say("ath_tama_1", 0.6f);
            Say("hangar_lever", 0.35f, 1.3f);
        }

        private void Fail()
        {
            In = _drag = false;
            Light = 0f;
            _bad = Back;
            Say("ath_ki_2", 0.4f, 0.8f);
        }
    }

    // 湯札 (湯屋の番台)
    private sealed class Yufuda : Swipe
    {
        protected override string Sheet => "yufuda";
        protected override string Name => "yufuda";
        protected override string Scene => "bandai";
        protected override string Card => "fudaY";
        protected override string Lip => "mizoY";
        protected override bool Down => true;
    }

    // 宿泊の受付 (ロビー)
    private sealed class Checkin : Swipe
    {
        protected override string Sheet => "kagi";
        protected override string Name => "checkin";
        protected override string Scene => "furonto";
        protected override string Card => "kagiC";
        protected override string Lip => "mizoK";
    }

    // 診察券 (医務室)
    private sealed class Clinic : Swipe
    {
        protected override string Sheet => "shinsatsu";
        protected override string Name => "clinic";
        protected override string Scene => "uketsuke";
        protected override string Card => "shinC";
        protected override string Lip => "mizoS";
    }

    // 遊技カード (ゲームセンター)
    private sealed class Arcade : Swipe
    {
        protected override string Sheet => "yuugi";
        protected override string Name => "arcade";
        protected override string Scene => "kikai";
        protected override string Card => "yuuC";
        protected override string Lip => "mizoP";
    }

    // ---- 線をつなぐ: 差し込みを、同じ印の口までひっぱる。合えばはまって先の物が動き、違えば元の所へ戻る。印は色と形の両方で見分けられる ----
    internal abstract class Wire : Chore
    {
        internal const int Count = 4;
        private const int Bits = 14;
        private const float Grab = 0.5f, Snap = 0.3f, Miss = 0.45f;

        internal readonly float[] Px = new float[Count], Py = new float[Count];
        internal readonly bool[] On = new bool[Count];
        protected readonly float[] Lit = new float[Count]; // つないだ口の先が動き出す具合 0〜1 (口の順)
        private readonly int[] _from = new int[Count], _to = new int[Count], _mark = new int[Count]; // 印ごとの元と口の場所・口の場所ごとの印
        private readonly float[] _cx = new float[Count], _cy = new float[Count], _vx = new float[Count], _vy = new float[Count], _bad = new float[Count];
        private readonly bool[] _still = new bool[Count];
        private readonly Transform[] _plug = new Transform[Count], _sign = new Transform[Count], _goal = new Transform[Count];
        private readonly Transform[,] _ink = new Transform[Count, Bits], _bit = new Transform[Count, Bits];
        private int _hand = -1, _made;

        protected static readonly Color[] Tints = { FxMath.Rgba(0.9f, 0.3f, 0.22f), FxMath.Rgba(0.97f, 0.74f, 0.22f), FxMath.Rgba(0.25f, 0.5f, 0.9f), FxMath.Rgba(0.3f, 0.66f, 0.34f) };

        private static readonly Color Ink0 = FxMath.Rgba(0.07f, 0.04f, 0.063f);

        internal override bool Once => true;
        protected override string Sheet => Scene;
        protected abstract string Scene { get; }
        protected virtual string Cord => "himo";
        protected virtual float Thick => 1f;
        protected abstract float Turn { get; } // 差し込みの向き
        // 場所ごとの、線の根元・差し込みの休む所・口・口の印
        protected abstract (float X, float Y) Root0(int at);
        protected abstract (float X, float Y) Rest(int at);
        protected abstract (float X, float Y) Mouth(int at);
        protected abstract (float X, float Y) Sign(int at);
        protected abstract void Far(int at, int mark);              // 口の先の物を置く
        protected abstract void Live(int at, int mark, float dt);   // つないだ後の動き
        protected virtual void Joined(int nth) { }

        internal float GoalX(int mark) => Mouth(_to[mark]).X;
        internal float GoalY(int mark) => Mouth(_to[mark]).Y;
        internal override string State => $"{Scene} joined={_made} hand={_hand} t={Age:0.0}";

        private static void Shuffle(int[] a)
        {
            for (int i = 0; i < a.Length; i++) a[i] = i;
            for (int i = a.Length - 1; i > 0; i--) { int j = FxMath.Min(i, (int)FxMath.Range(0f, i + 1f)); (a[i], a[j]) = (a[j], a[i]); }
        }

        internal override void Build()
        {
            Part(Scene, 0f, 0f, 0f);
            Shuffle(_from);
            Shuffle(_to);
            for (int m = 0; m < Count; m++)
            {
                int at = _to[m];
                _mark[at] = m;
                var mouth = Mouth(at);
                var sign = Sign(at);
                Far(at, m);
                Part("uke", mouth.X, mouth.Y, -1f, "tsunagi");
                _goal[m] = Part("shi" + m, sign.X, sign.Y, -2f, "tsunagi").transform;
                float z = -3f - 0.5f * m;
                for (int i = 0; i < Bits; i++)
                {
                    var ink = Part("himoI", 0f, 0f, z, "tsunagi");
                    ink.color = Ink0;
                    _ink[m, i] = ink.transform;
                    var bit = Part(Cord, 0f, 0f, z - 0.1f, "tsunagi");
                    bit.color = Tints[m];
                    _bit[m, i] = bit.transform;
                }
                (Px[m], Py[m]) = Rest(_from[m]);
                var plug = Part("sashi", Px[m], Py[m], z - 0.2f, "tsunagi");
                plug.transform.localRotation = FxMath.RotZ(Turn);
                _plug[m] = plug.transform;
                _sign[m] = Part("shi" + m, Px[m], Py[m], z - 0.3f, "tsunagi").transform;
                (_cx[m], _cy[m]) = Slack(m);
                Draw(m);
            }
        }

        internal override void Step(float dt)
        {
            Age += dt;
            if (!Held) Release();
            if (Pressed && _hand < 0 && !Done)
            {
                float best = Grab * Grab;
                for (int m = 0; m < Count; m++)
                {
                    float dx = X - Px[m], dy = Y - Py[m], d = dx * dx + dy * dy;
                    if (!On[m] && d < best) { best = d; _hand = m; }
                }
                if (_hand >= 0) Say("ath_ki_1", 0.25f, 1.4f);
            }
            for (int m = 0; m < Count; m++)
            {
                if (!On[m])
                {
                    bool mine = m == _hand;
                    var rest = Rest(_from[m]);
                    float tx = mine ? X : rest.X, ty = mine ? Y : rest.Y, k = 1f - FxMath.Exp(-dt * (mine ? 30f : 11f));
                    if (FxMath.Abs(tx - Px[m]) + FxMath.Abs(ty - Py[m]) > 0.002f) _still[m] = false;
                    Px[m] += (tx - Px[m]) * k;
                    Py[m] += (ty - Py[m]) * k;
                    if (mine && Close(m, _to[m], Snap)) Join(m);
                }
                if (!_still[m]) Swing(m, dt);
                if (_bad[m] > 0f)
                {
                    _bad[m] = FxMath.Max(0f, _bad[m] - dt);
                    _sign[m].localRotation = FxMath.RotZ(28f * FxMath.Sin(_bad[m] * 42f) * _bad[m] / 0.45f);
                }
            }
            for (int at = 0; at < Count; at++)
            {
                int m = _mark[at];
                if (!On[m]) continue;
                Lit[at] = FxMath.Min(1f, Lit[at] + dt * 3f);
                float pop = 1f + 0.35f * FxMath.Sin(Lit[at] * FxMath.PI);
                _goal[m].localScale = FxMath.V3(pop, pop, 1f);
                Live(at, m, dt);
            }
            After(dt);
        }

        protected virtual void After(float dt) { }

        private bool Close(int m, int at, float reach)
        {
            var p = Mouth(at);
            float dx = Px[m] - p.X, dy = Py[m] - p.Y;
            return dx * dx + dy * dy < reach * reach;
        }

        private void Join(int m)
        {
            On[m] = true;
            _hand = -1;
            _still[m] = false;
            (Px[m], Py[m]) = Mouth(_to[m]);
            _made++;
            Say("hangar_lever", 0.35f, 1.35f);
            Joined(_made);
            Done = _made == Count;
        }

        // 離した: 違う口の上なら首を振って戻る
        private void Release()
        {
            int m = _hand;
            _hand = -1;
            if (m < 0 || On[m]) return;
            Px[m] = X; // 差し込みは少し遅れて付いてくるので、離した指の場所で見る
            Py[m] = Y;
            _still[m] = false;
            for (int at = 0; at < Count; at++)
            {
                if (!Close(m, at, Miss)) continue;
                if (at == _to[m]) { Join(m); return; }
                _bad[m] = 0.45f;
                Say("ath_ki_2", 0.4f, 0.8f);
                return;
            }
        }

        // ---- 線のたるみ: 真ん中の 1 点がばねで付いてくる ----

        private (float X, float Y) Slack(int m)
        {
            var a = Root0(_from[m]);
            var b = Butt(m);
            float dx = b.X - a.X, dy = b.Y - a.Y, len = FxMath.Sqrt(dx * dx + dy * dy);
            float flat = len > 0.01f ? FxMath.Abs(dx) / len : 0f, loose = FxMath.Max(0.12f, 0.7f - 0.1f * len) * FxMath.Clamp01(len * len);
            return ((a.X + b.X) * 0.5f + (1f - flat) * loose * 0.4f, (a.Y + b.Y) * 0.5f - flat * loose);
        }

        // 差し込みの尻 (線の付く所)
        private (float X, float Y) Butt(int m) => (Px[m] - 0.3f * FxMath.Cos(Turn * FxMath.Deg2Rad), Py[m] - 0.3f * FxMath.Sin(Turn * FxMath.Deg2Rad));

        private void Swing(int m, float dt)
        {
            var to = Slack(m);
            for (int n = 0; n < 2; n++) // 1 コマを 2 つに割ると、遅い端末でも暴れない
            {
                float h = dt * 0.5f;
                _vx[m] += ((to.X - _cx[m]) * 190f - _vx[m] * 11f) * h;
                _vy[m] += ((to.Y - _cy[m]) * 190f - _vy[m] * 11f) * h;
                _cx[m] += _vx[m] * h;
                _cy[m] += _vy[m] * h;
            }
            if (m != _hand && FxMath.Abs(to.X - _cx[m]) + FxMath.Abs(to.Y - _cy[m]) < 0.002f && FxMath.Abs(_vx[m]) + FxMath.Abs(_vy[m]) < 0.02f) _still[m] = true;
            Draw(m);
        }

        private void Draw(int m)
        {
            var a = Root0(_from[m]);
            var (ex, ey) = Butt(m);
            float bx = 2f * _cx[m] - (a.X + ex) * 0.5f, by = 2f * _cy[m] - (a.Y + ey) * 0.5f;
            float z = -3f - 0.5f * m, px = a.X, py = a.Y;
            for (int i = 0; i < Bits; i++)
            {
                float t = (i + 1f) / Bits, u = 1f - t;
                float x = u * u * a.X + 2f * u * t * bx + t * t * ex, y = u * u * a.Y + 2f * u * t * by + t * t * ey;
                float dx = x - px, dy = y - py, len = FxMath.Sqrt(dx * dx + dy * dy) / 0.3f;
                var rot = FxMath.RotZ(FxMath.Atan2(dy, dx) * FxMath.Rad2Deg);
                float mx = (x + px) * 0.5f, my = (y + py) * 0.5f;
                Lay(_ink[m, i], mx, my, z, rot, len * 1.2f + 0.06f, 1.9f * Thick);
                Lay(_bit[m, i], mx, my, z - 0.1f, rot, len * 1.12f + 0.02f, 1f);
                px = x;
                py = y;
            }
            _plug[m].localPosition = FxMath.V3(Px[m], Py[m], z - 0.2f);
            _sign[m].localPosition = FxMath.V3(Px[m], Py[m], z - 0.3f);
        }

        private static void Lay(Transform t, float x, float y, float z, Quaternion rot, float long_, float wide)
        {
            t.localPosition = FxMath.V3(x, y, z);
            t.localRotation = rot;
            t.localScale = FxMath.V3(long_, wide, 1f);
        }

        protected static float Scale(int nth) => nth switch { 1 => 1f, 2 => 1.122f, 3 => 1.26f, _ => 1.498f }; // つなぐほど音が上がる
    }

    // 配電盤 (機関室・釜場・電気室・荷室・医務室): 電球がともる
    private sealed class Haiden : Wire
    {
        private readonly SpriteRenderer[] _lamp = new SpriteRenderer[Count], _halo = new SpriteRenderer[Count];
        private readonly bool[] _lit = new bool[Count];
        private Sprite _dark, _bright;
        protected override string Scene => "haiden";
        protected override float Turn => 0f;
        private static float Row(int at) => 1.5f - at;
        protected override (float X, float Y) Root0(int at) => (-1.96f, Row(at));
        protected override (float X, float Y) Rest(int at) => (-1.35f, Row(at));
        protected override (float X, float Y) Mouth(int at) => (0.94f, Row(at));
        protected override (float X, float Y) Sign(int at) => (1.5f, Row(at));

        protected override void Far(int at, int mark)
        {
            _dark = Pic("denkyu");
            _bright = Pic("denkyuL");
            _lamp[at] = Part("denkyu", 2.05f, Row(at), -1f);
            _halo[at] = Part("goko", 2.05f, Row(at) + 0.06f, -1.5f, "tsunagi");
            _halo[at].enabled = false;
        }

        protected override void Live(int at, int mark, float dt)
        {
            bool on = Lit[at] > 0.35f || Lit[at] is > 0.1f and < 0.2f; // 一度またたいてからともる
            if (on != _lit[at])
            {
                _lit[at] = on;
                _lamp[at].sprite = on ? _bright : _dark;
                _halo[at].enabled = on;
            }
            float s = Done ? 0.95f + 0.12f * FxMath.Sin(Age * 9f) : 0.75f;
            _halo[at].transform.localScale = FxMath.V3(s, s, 1f);
        }

        protected override void Joined(int nth) => Say("ath_tama_1", 0.55f, Scale(nth));
    }

    // 祭りの提灯 (広場・食堂・中庭・茶屋・ロビー・子供部屋): 1 つずつ灯がともる
    private sealed class Chochin : Wire
    {
        private readonly SpriteRenderer[] _lamp = new SpriteRenderer[Count], _halo = new SpriteRenderer[Count];
        protected override string Scene => "matsuri";
        protected override float Turn => 90f;
        private static float Col(int at) => -1.8f + 1.2f * at;
        protected override (float X, float Y) Root0(int at) => (Col(at), -1.8f);
        protected override (float X, float Y) Rest(int at) => (Col(at), -1.2f);
        protected override (float X, float Y) Mouth(int at) => (Col(at), -0.24f);
        protected override (float X, float Y) Sign(int at) => (Col(at), 0.38f);

        protected override void Far(int at, int mark)
        {
            _lamp[at] = Part("cho" + mark, Col(at), 1.2f, -1f);
            _lamp[at].color = FxMath.Rgba(0.42f, 0.42f, 0.56f);
            _halo[at] = Part("goko", Col(at), 1.2f, -0.5f, "tsunagi");
            _halo[at].enabled = false;
        }

        protected override void Live(int at, int mark, float dt)
        {
            float u = Lit[at], beat = Done ? 0.1f * FxMath.Sin(Age * 8f + at) : 0f;
            _lamp[at].color = FxMath.Rgba(0.42f + 0.58f * u, 0.42f + 0.54f * u, 0.56f + 0.26f * u);
            _lamp[at].transform.localRotation = FxMath.RotZ(7f * FxMath.Sin(Age * 7f) * (1f - u) + (Done ? 3f * FxMath.Sin(Age * 6f + at) : 0f));
            _halo[at].enabled = true;
            _halo[at].transform.localScale = FxMath.V3((1.15f + beat) * u, (1.25f + beat) * u, 1f);
        }

        protected override void Joined(int nth) => Say("ath_tama_1", 0.6f, Scale(nth));
    }

    // 湯の管 (大湯・温泉街): 桶に湯が張る。印ごとに湯の色が違う
    private sealed class Yukuda : Wire
    {
        private const float Top = -1.3f, Spout = -0.7f;
        private static readonly Color[] Waters = { FxMath.Rgba(0.86f, 0.5f, 0.34f), FxMath.Rgba(0.93f, 0.82f, 0.45f), FxMath.Rgba(0.45f, 0.74f, 0.92f), FxMath.Rgba(0.5f, 0.8f, 0.56f) };
        private readonly SpriteRenderer[] _water = new SpriteRenderer[Count], _fall = new SpriteRenderer[Count], _steam = new SpriteRenderer[Count];
        protected override string Scene => "yukuda";
        protected override string Cord => "kuda";
        protected override float Thick => 1.25f;
        protected override float Turn => -90f;
        private static float Col(int at) => -1.8f + 1.2f * at;
        protected override (float X, float Y) Root0(int at) => (Col(at), 1.72f);
        protected override (float X, float Y) Rest(int at) => (Col(at), 1.05f);
        protected override (float X, float Y) Mouth(int at) => (Col(at), -0.32f);
        protected override (float X, float Y) Sign(int at) => (Col(at), -1.72f);

        protected override void Far(int at, int mark)
        {
            Part("oke", Col(at), -2.05f, -0.5f);
            _water[at] = Part("yumen", Col(at), Top, -0.8f);
            _water[at].color = Waters[mark];
            _fall[at] = Ink("ekisuji", Waters[mark], Col(at), Spout, -0.9f);
            _steam[at] = Part("yuge", Col(at), Top + 0.3f, -1.4f, "eki");
            _water[at].enabled = _fall[at].enabled = _steam[at].enabled = false;
        }

        protected override void Live(int at, int mark, float dt)
        {
            float u = Lit[at], y = Top - 0.07f * (1f - u), wide = 0.35f + 0.65f * u; // 湯の面は縁の内側だけで広がる (下げると桶の手前に出る)
            _water[at].enabled = _fall[at].enabled = _steam[at].enabled = true;
            _water[at].transform.localPosition = FxMath.V3(Col(at), y, -0.8f);
            _water[at].transform.localScale = FxMath.V3(wide, wide, 1f);
            _fall[at].transform.localScale = FxMath.V3(1f + 0.12f * FxMath.Sin(Age * 23f + at), Spout - y, 1f);
            _steam[at].transform.localPosition = FxMath.V3(Col(at) + 0.06f * FxMath.Sin(Age * 1.7f + at), Top + 0.3f + 0.05f * FxMath.Sin(Age * 2.3f + at), -1.4f);
            _steam[at].color = FxMath.Rgba(1f, 1f, 1f, 0.8f * u);
        }

        protected override void After(float dt)
        {
            int n = 0;
            foreach (bool b in On) if (b) n++;
            Hum("ath_sosogi", 0.14f * n, 0.85f + 0.06f * n, dt);
        }

        protected override void Joined(int nth) => Say("ath_tama_1", 0.5f, Scale(nth));
    }

    // ---- 通信機: つまみを回して、流れる 2 本の波を重ねる。重なっている間だけ記録が進む。受け取る時は記録紙が出て、送る時は紙が入っていく ----
    internal sealed class Denshin : Chore
    {
        internal const float KnobX = -1.02f, KnobY = -1.14f, Near = 0.1f, Turn = 120f;
        private const int Dots = 20, Lamps = 6;
        private const float Need = 6.5f, MidY = 1f, SlotY = -0.9f;

        internal float Dial = 0.5f, Goal;   // つまみと、合わせる先 (0〜1)
        internal float Sent { get; private set; }
        private readonly bool _send;
        private readonly Transform[] _mine = new Transform[Dots], _want = new Transform[Dots];
        private readonly SpriteRenderer[] _ink = new SpriteRenderer[Dots], _lamp = new SpriteRenderer[Lamps];
        private Transform _knob, _paper;
        private float _seed, _last, _phase;
        private bool _drag, _fit;
        private int _lit;

        internal Denshin(bool send) => _send = send;
        internal override bool Once => true;
        protected override string Sheet => "denshin";
        internal override string State => $"denshin send={_send} dial={Dial:0.00} goal={Goal:0.00} sent={Sent:0.00} t={Age:0.0}";

        internal override void Build()
        {
            Part("denshin", 0f, 0f, 0f);
            _paper = Part("kirokushi", 1.25f, SlotY, -1f).transform;
            _knob = Part("tsumami", KnobX, KnobY, -2f).transform;
            for (int i = 0; i < Dots; i++)
            {
                var want = Part("ten", 0f, 0f, -1f);
                want.color = FxMath.Rgba(1f, 0.72f, 0.25f);
                _want[i] = want.transform;
                _ink[i] = Part("ten", 0f, 0f, -1.1f);
                _mine[i] = _ink[i].transform;
            }
            for (int i = 0; i < Lamps; i++)
            {
                _lamp[i] = Part("ledG", 0.5f + 0.3f * i, -1.85f, -1f, "eki");
                _lamp[i].transform.localScale = FxMath.V3(0.75f, 0.75f, 1f);
                _lamp[i].enabled = false;
            }
            _seed = FxMath.Range(0f, 6.2f);
            Goal = Aim(0f);
            Dial = Goal > 0.5f ? 0.08f : 0.92f;
            Paint(false);
        }

        private float Aim(float t) => 0.5f + 0.36f * FxMath.Sin(_seed + t * 0.5f);

        internal override void Step(float dt)
        {
            Age += dt;
            _phase += dt * 4f;
            Goal = Aim(Age);
            float ang = FxMath.Atan2(X - KnobX, Y - KnobY) * FxMath.Rad2Deg; // 真上が 0・右回り
            if (Pressed)
            {
                float dx = X - KnobX, dy = Y - KnobY;
                _drag = dx * dx + dy * dy < 1f;
                _last = ang;
            }
            if (!Held) _drag = false;
            if (_drag && !Done)
            {
                float d = ang - _last;
                if (d > 180f) d -= 360f; else if (d < -180f) d += 360f;
                Dial = FxMath.Clamp01(Dial + d / (Turn * 2f));
                _last = ang;
            }
            bool fit = !Done && FxMath.Abs(Dial - Goal) < Near;
            if (fit) Sent = FxMath.Min(1f, Sent + dt / Need);
            int lit = (int)(Sent * Lamps + 0.001f);
            if (lit > _lit)
            {
                _lit = lit;
                for (int i = 0; i < Lamps; i++) _lamp[i].enabled = i < lit;
                Say("ath_tama_1", 0.3f, 0.9f + 0.1f * lit);
            }
            if (Sent >= 1f && !Done) { Done = true; Say("hangar_lever", 0.35f, 1.2f); }
            Hum("ath_tei_unari", Done ? 0f : fit ? 0.3f : 0.12f, 0.8f + 0.7f * Dial, dt);
            Paint(fit || Done);
        }

        private void Paint(bool fit)
        {
            if (fit != _fit || Age == 0f)
            {
                _fit = fit;
                var c = fit ? FxMath.Rgba(0.6f, 1f, 0.65f) : FxMath.Rgba(0.45f, 0.85f, 1f);
                foreach (var d in _ink) d.color = c;
            }
            _knob.localRotation = FxMath.RotZ(-(Dial - 0.5f) * Turn * 2f);
            float mine = 1.8f + 3.6f * Dial, want = 1.8f + 3.6f * Goal;
            for (int i = 0; i < Dots; i++)
            {
                float x = -1.85f + 3.7f * i / (Dots - 1);
                _want[i].localPosition = FxMath.V3(x, MidY + 0.55f * FxMath.Sin(x * want + _phase), -1f);
                _mine[i].localPosition = FxMath.V3(x, MidY + 0.55f * FxMath.Sin(x * mine + _phase), -1.1f);
            }
            float u = _send ? 1f - Sent : Sent;
            _paper.localScale = FxMath.V3(1f, FxMath.Max(0.03f, u * 0.55f), 1f);
        }
    }

    // ---- 切替器: 配る側 = 稲妻の付いたレバーを上まで押し上げる。受け取る側 = 大きなレバーを下まで下ろす。重いので遅れて付いてきて、途中で離すと戻る ----
    internal sealed class Lever : Chore
    {
        private const float Low = -1.1f, High = 0.8f;
        private readonly bool _big;
        private int _count;
        internal int Pick { get; private set; }
        internal float At { get; private set; } // 進み 0〜1
        private Transform _grip;
        private SpriteRenderer _lamp;
        private bool _drag;
        private float _off;

        internal Lever(bool big) => _big = big;
        internal override bool Once => true;
        protected override string Sheet => "kirikae";
        internal override string State => $"lever big={_big} pick={Pick} at={At:0.00} t={Age:0.0}";
        internal float GripX => (Pick - (_count - 1) * 0.5f) * 0.9f;
        internal float GripY => YOf(At);
        internal float YOf(float u) => _big ? High + (Low - High) * u : Low + (High - Low) * u;

        internal override void Build()
        {
            _count = _big ? 1 : 5;
            Part(_big ? "kirikaeB" : "kirikaeA", 0f, 0f, 0f);
            Pick = _big ? 0 : FxMath.Range(0, _count);
            float top = _big ? 1.66f : 1.5f;
            for (int i = 0; i < _count; i++)
            {
                var g = Part(_big ? "nigiriB" : "nigiriA", (i - (_count - 1) * 0.5f) * 0.9f, YOf(0f), -2f);
                if (i == Pick) _grip = g.transform;
            }
            Part("inazuma", GripX, top, -1f);
            _lamp = Part("ledG", GripX, top, -0.8f, "eki");
            _lamp.transform.localScale = FxMath.V3(1.35f, 1.35f, 1f);
            _lamp.enabled = false;
        }

        internal override void Step(float dt)
        {
            Age += dt;
            if (Pressed && !Done && FxMath.Abs(X - GripX) < 0.5f && FxMath.Abs(Y - GripY) < 0.5f) { _drag = true; _off = GripY - Y; Say("ath_ki_1", 0.25f, 0.8f); }
            if (!Held) _drag = false;
            if (!Done)
            {
                float want = _drag ? FxMath.Clamp01((Y + _off - YOf(0f)) / (YOf(1f) - YOf(0f))) : 0f;
                At += (want - At) * (1f - FxMath.Exp(-dt * (_drag ? 9f : 5f)));
                if (_drag && At > 0.96f)
                {
                    At = 1f;
                    Done = true;
                    Say("hangar_lever", 0.7f, _big ? 0.75f : 1f);
                    Say("ath_tama_1", 0.45f, 1.2f);
                }
            }
            _lamp.enabled = Done || _drag && (int)(Age * 8f) % 2 == 0;
            _grip.localPosition = FxMath.V3(GripX, GripY, -2f);
            Hum("ath_tei_unari", Done ? 0.45f : _drag ? 0.1f + 0.2f * At : 0f, 0.8f + 0.6f * At, dt);
        }
    }

    // ---- ゴミの分別: 燃える物は左、燃えない物は右の箱へ。違う箱だと跳ね返る ----
    internal sealed class Wake : Chore
    {
        internal const int Count = 6;
        internal const float BinX = 1.5f, BinY = -0.15f;
        private const float Mouth = 0.88f;
        internal readonly float[] Px = new float[Count], Py = new float[Count];
        internal readonly bool[] In = new bool[Count];
        private readonly float[] _hx = new float[Count], _hy = new float[Count], _bad = new float[Count], _fall = new float[Count];
        private readonly SpriteRenderer[] _art = new SpriteRenderer[Count];
        private int _hand = -1, _left = Count;

        internal override bool Once => true;
        protected override string Sheet => "wakeba";
        internal override string State => $"wake left={_left} hand={_hand} t={Age:0.0}";
        internal static float Bin(int i) => i < 3 ? -BinX : BinX; // 紙くず・みかんの皮・割り箸 | 瓶・缶・割れた皿

        internal override void Build()
        {
            Part("wakeba", 0f, 0f, 0f);
            var seat = new int[Count];
            for (int i = 0; i < Count; i++) seat[i] = i;
            for (int i = Count - 1; i > 0; i--) { int j = FxMath.Range(0, i + 1); (seat[i], seat[j]) = (seat[j], seat[i]); }
            for (int i = 0; i < Count; i++)
            {
                _hx[i] = Px[i] = (seat[i] % 3 - 1) * 0.72f;
                _hy[i] = Py[i] = seat[i] < 3 ? 0.62f : -0.28f - (seat[i] == 4 ? 0.12f : 0f);
                if (seat[i] is 3 or 5) _hx[i] = Px[i] *= 0.62f;
                _art[i] = Part("gomi" + i, Px[i], Py[i], -2f - 0.1f * i);
                _art[i].transform.localRotation = FxMath.RotZ(FxMath.Range(-22f, 22f));
            }
        }

        internal override void Step(float dt)
        {
            Age += dt;
            if (Pressed && _hand < 0)
            {
                float best = 0.25f;
                for (int i = 0; i < Count; i++)
                {
                    float dx = X - Px[i], dy = Y - Py[i], d = dx * dx + dy * dy;
                    if (!In[i] && d < best) { best = d; _hand = i; }
                }
                if (_hand >= 0) Say("ath_ki_1", 0.2f, 1.6f);
            }
            if (!Held && _hand >= 0) { Drop(_hand); _hand = -1; }
            for (int i = 0; i < Count; i++)
            {
                if (In[i])
                {
                    if (_fall[i] >= 1f) continue;
                    _fall[i] = FxMath.Min(1f, _fall[i] + dt * 4f);
                    float u = _fall[i];
                    Py[i] = _hy[i] + 0.18f * FxMath.Sin(u * FxMath.PI) + (BinY - 0.1f - _hy[i]) * u;
                    Px[i] = _hx[i] + (Bin(i) - _hx[i]) * u * 0.6f;
                    _art[i].transform.localScale = FxMath.V3(1f - 0.55f * u, 1f - 0.55f * u, 1f);
                    if (u >= 1f) _art[i].enabled = false;
                }
                else
                {
                    bool mine = i == _hand;
                    float k = 1f - FxMath.Exp(-dt * (mine ? 30f : 10f));
                    Px[i] += ((mine ? X : _hx[i]) - Px[i]) * k;
                    Py[i] += ((mine ? Y : _hy[i]) - Py[i]) * k;
                    _bad[i] = FxMath.Max(0f, _bad[i] - dt);
                }
                float shake = _bad[i] > 0f ? 0.07f * FxMath.Sin(_bad[i] * 50f) : 0f;
                _art[i].transform.localPosition = FxMath.V3(Px[i] + shake, Py[i], i == _hand ? -4f : -2f - 0.1f * i);
            }
        }

        private void Drop(int i)
        {
            if (Y > 0.35f || FxMath.Abs(FxMath.Abs(X) - BinX) > Mouth || FxMath.Abs(X) < 0.66f) return;
            if (X < 0f != i < 3) { _bad[i] = 0.4f; Say("ath_ki_2", 0.45f, 0.8f); return; }
            In[i] = true;
            _hx[i] = X;
            _hy[i] = Y;
            _left--;
            Say(i < 3 ? "ath_ki_4" : "ath_tama_3", 0.45f, 0.95f + 0.05f * (Count - _left));
            if (_left == 0) { Done = true; Say("ath_tama_1", 0.5f, 1.3f); }
        }
    }

    // ---- 給油: 手押しのポンプを 3 回ほど上下にこぐ。押し下げた分だけ油が進む。途中で閉じても量は残る ----
    internal sealed class Kyuyu : Chore
    {
        internal const float GripX = -1.5f;
        private const float RodY = -1.05f, Head = 1.05f, Stroke = 0.75f, Strokes = 3f, CanX = 1.2f, CanY = -0.62f, Floor = CanY - 1.05f, Tall = 1.8f, Spout = 0.88f;
        private readonly bool _pour;
        internal float Lift { get; private set; } = 0.35f;
        internal float Level { get; private set; }
        private Transform _rod;
        private SpriteRenderer _oil, _flow;
        private bool _drag, _down;
        private float _off, _run;
        private Il2CppStructArray<byte> _data; // 仕事が持つ [量, 回数]
        private byte _kept;

        internal Kyuyu(bool pour) => _pour = pour;
        protected override string Sheet => "kyuyu";
        internal override string State => $"kyuyu pour={_pour} level={Level:0.00} lift={Lift:0.00} t={Age:0.0}";
        internal float GripY => RodY + Head + Lift;
        internal float GripOf(float lift) => RodY + Head + lift;

        internal override void Build()
        {
            Part("kyuyu", 0f, 0f, 0f);
            _rod = Part("poteko", GripX, RodY + Lift, -1f).transform;
            Part("taru", GripX, 0f, -1.5f);
            var back = Part("abura", CanX, Floor, -1f);
            back.color = FxMath.Rgba(0.1f, 0.08f, 0.1f);
            back.transform.localScale = FxMath.V3(1f, Tall, 1f);
            _oil = Part("abura", CanX, Floor, -1.1f);
            _oil.color = FxMath.Rgba(0.86f, 0.5f, 0.14f);
            _flow = Ink("ekisuji", FxMath.Rgba(0.92f, 0.58f, 0.18f), CanX, Spout, -1.2f);
            Part(_pour ? "kiki" : "kan2", CanX, CanY, -2f);
            _data = Task.Data;
            if (_data != null && _data.Length < 2) _data = null;
            if (_data != null) Level = (_kept = _data[0]) / 255f;
            Paint();
        }

        internal override void Step(float dt)
        {
            Age += dt;
            if (Pressed && !Done && FxMath.Abs(X - GripX) < 0.85f && FxMath.Abs(Y - GripY) < 0.5f) { _drag = true; _off = GripY - Y; }
            if (!Held) _drag = false;
            _run = FxMath.Max(0f, _run - dt);
            if (_drag && !Done)
            {
                float want = FxMath.Min(Stroke, FxMath.Max(0f, Y + _off - RodY - Head)), was = Lift;
                Lift += (want - Lift) * (1f - FxMath.Exp(-dt * 16f));
                float d = was - Lift;
                if (d > 0.0005f)
                {
                    if (!_down) { _down = true; Say("ath_gk_sen", 0.22f, 1.5f); }
                    Level = FxMath.Min(1f, Level + d / (Stroke * Strokes));
                    _run = 0.12f;
                    byte now = (byte)(FxMath.Min(0.99f, Level) * 255f);
                    if (_data != null && now != _kept) _data[0] = _kept = now;
                }
                else if (d < -0.0005f) _down = false;
                if (Level >= 0.999f) { Done = true; Say("hangar_lever", 0.4f, 1.1f); Say("ath_tama_1", 0.45f, 1.1f); }
            }
            Hum("ath_sosogi", _run > 0f ? 0.5f : 0f, 0.7f + 0.5f * Level, dt);
            Paint();
        }

        private void Paint()
        {
            _rod.localPosition = FxMath.V3(GripX, RodY + Lift, -1f);
            _oil.enabled = Level > 0.005f;
            _oil.transform.localScale = FxMath.V3(1f, FxMath.Max(0.01f, Level * Tall), 1f);
            _flow.enabled = _run > 0f;
            if (_run > 0f) _flow.transform.localScale = FxMath.V3(1f, Spout - Floor - Level * Tall, 1f);
        }

        // 本編と同じ数え方: 2 つ目の値 = 汲む・注ぐの回数。2 回ごとに 1 段進み、次の行き先の矢印へ替わる
        internal override void Complete()
        {
            if (_data == null) { Task.NextStep(); return; }
            _data[0] = 0;
            byte times = (byte)(_data[1] + 1);
            _data[1] = times;
            if (times % 2 == 0) Task.NextStep();
            if (!Task.IsComplete) Task.UpdateArrowAndLocation();
        }
    }
}

// 中身を入れ替える本編の画面
[HarmonyPatch]
internal static class SkyChoresPatch
{
    public static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var t in new[] { typeof(SimonSaysGame), typeof(UnlockManifoldsMinigame), typeof(NavigationMinigame), typeof(LeafMinigame), typeof(SampleMinigame), typeof(WeaponsMinigame), typeof(CardSlideGame), typeof(WireMinigame),
                     typeof(UploadDataGame), typeof(DivertPowerMinigame), typeof(EmptyGarbageMinigame), typeof(MultistageMinigame) })
            yield return AccessTools.DeclaredMethod(t, nameof(Minigame.Begin));
        yield return AccessTools.DeclaredMethod(typeof(AcceptDivertPowerGame), nameof(AcceptDivertPowerGame.Start)); // 始まりを自分で持たない画面
    }

    public static void Postfix(Minigame __instance) => SkyChores.Dress(__instance);
}
