using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using AmongUs.Data;
using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// アサナシオス号だけのタスクの画面 (釜焚き・冷茶・舵取り・水槽みがき)。
//   - 冷茶と水槽みがきは、台が温泉やホテルへ引っ越している間、その場所の仕事に替わる (湯上がりの牛乳・バイキングの飲み物・湯船みがき)。段の数は同じ。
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

    private static string KeyOf(TaskTypes t) => t switch
    {
        TaskTypes.StartReactor => "Furnace",
        TaskTypes.UnlockManifolds => SkyTasks.PlaceOf(t) switch { "Inn" or "Soba" => "Milk", "Buffet" => "Juice", _ => "Tea" },
        TaskTypes.StabilizeSteering => "Helm",
        TaskTypes.CleanO2Filter => SkyTasks.PlaceOf(t) == "GrandBath" ? "Bath" : "Tank",
        _ => null,
    };

    // タスクの一覧の中の、本編の仕事の名前を替える
    internal static string Rename(TaskTypes type, string line)
    {
        if (!On || KeyOf(type) is not { } key) return null;
        string was = TranslationController.Instance.GetString(type);
        int k = string.IsNullOrEmpty(was) ? -1 : line.IndexOf(was, StringComparison.Ordinal);
        return k < 0 ? null : string.Concat(line.AsSpan(0, k), new Text("SkyChores." + key).ToString(), line.AsSpan(k + was.Length));
    }

    // 本編の画面の Begin の直後
    internal static void Dress(Minigame g)
    {
        // コントローラーでは動かせないので、本編の画面のまま出す
        if (!On || ActiveInputManager.currentControlType == ActiveInputManager.InputType.Joystick || !g || !g.MyNormTask || g.MyNormTask.IsComplete) return;
        if (KeyOf(g.MyNormTask.TaskType) is not { } key) return;
        Read();
        Drop();
        var t = g.transform;
        float size = 1f / FxMath.Max(t.localScale.x, 0.01f); // 本編の画面は種類ごとに倍率が違うので、同じ大きさにそろえる
        g.StopAllCoroutines(); // 本編の中身の進行を止め、開く動きだけやり直す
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
            else if (c.TryGetComponent<BoxCollider2D>(out var box) && box.size.x < 10f)
            {
                // 窓の上を押した時に閉じないための当たり。窓の形に合わせる (全面の「外を押すと閉じる」当たりはそのまま)
                c.localPosition = FxMath.V3(0f, 0f, 1f);
                c.localScale = Vector3.one;
                box.offset = FxMath.V2(0f, (HintY - 0.22f + HalfH) * 0.5f * size);
                box.size = FxMath.V2(HalfW * 2f * size, (HalfH - HintY + 0.22f) * size);
                guarded = true;
            }
        }
        if (!guarded) Plugin.Logger.LogWarning($"[SkyChores] {g.name}: no click guard");
        g.enabled = false;
        var root = new GameObject("SkyChore") { layer = g.gameObject.layer };
        root.transform.SetParent(t, false);
        root.transform.localScale = FxMath.V3(size, size, 1f);
        Chore made = key switch { "Furnace" => new Furnace(), "Tea" => new Tea(), "Milk" => new Milk(), "Juice" => new Juice(), "Helm" => new Helm(), "Bath" => new Bath(), _ => new Tank() };
        made.Root = root.transform;
        made.Task = g.MyNormTask;
        made.Build();
        made.Board();
        Hint(root.transform, new Text("SkyChores." + key + ".Hint"));
        g.StartCoroutine(g.CoAnimateOpen());
        _game = g;
        _ended = false;
        Now = made;
        Opened++;
    }

    private static void Hint(Transform root, string text)
    {
        var src = UiAssets.TextProto;
        if (!src) return;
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
        if (!live && !_ended) { Now.Hush(); return; } // 閉じている最中は進めない
        Now.Step(dt);
        if (live && Now.Done) Finish();
    }

    private static void Finish()
    {
        _ended = true;
        Finished++;
        var task = _game.MyNormTask;
        for (int i = 0; task && !task.IsComplete && i < 10; i++) task.NextStep();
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

    internal static string Describe() => $"chores opened={Opened} done={Finished} now={Now?.State ?? "-"}";

    // ---- 画面の土台 ----

    internal abstract class Chore
    {
        internal Transform Root;
        internal NormalPlayerTask Task;
        internal float X, Y;       // 指の場所 (画面の中の座標)
        internal bool Held, Caught;
        internal bool Done;
        internal float Age;
        private AudioSource _loop;
        private float _want, _vol;

        protected abstract string Sheet { get; }
        internal abstract void Build();
        internal abstract void Step(float dt);
        internal abstract string State { get; }

        protected SpriteRenderer Part(string name, float x, float y, float z, string sheet = null)
        {
            var go = new GameObject(name) { layer = Root.gameObject.layer };
            go.transform.SetParent(Root, false);
            go.transform.localPosition = FxMath.V3(x, y, z);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = Cut(sheet ?? Sheet, name);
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
            _view = Sky();
            var go = new GameObject("Sky") { layer = Root.gameObject.layer };
            go.transform.SetParent(Root, false);
            _sky = go.AddComponent<SpriteRenderer>();
            _sky.sprite = _view;
            Part("funabashi", 0f, 0f, 0f);
            _card = Part("rashin", DialX, DialY, -1f);
            _ring = Part("yubi", DialX, DialY, -2f);
            _helm = Part("darin", 0f, WheelY, -3f);
        }

        // 船の外の空から、窓に掛かる分だけを切り出す
        private static Sprite Sky()
        {
            if (Cuts.TryGetValue("kaji/sky", out var had) && had) return had;
            var tex = SkyOutside.Sea; // 船の外に敷いてある絵を借りる
            if (!tex) return null;
            float w = 4.72f * SkyPpu, h = 2.3f * SkyPpu;
            var sp = Sprite.Create(tex, new Rect((tex.width - w) * 0.5f, (tex.height - h) * 0.5f, w, h), FxMath.V2(0.5f, 0.5f), SkyPpu, 0, SpriteMeshType.FullRect);
            sp.hideFlags = HideFlags.HideAndDontSave;
            return Cuts["kaji/sky"] = sp;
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
}

// 中身を入れ替える 4 つの本編の画面
[HarmonyPatch]
internal static class SkyChoresPatch
{
    public static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var t in new[] { typeof(SimonSaysGame), typeof(UnlockManifoldsMinigame), typeof(NavigationMinigame), typeof(LeafMinigame) })
            yield return AccessTools.DeclaredMethod(t, nameof(Minigame.Begin));
    }

    public static void Postfix(Minigame __instance) => SkyChores.Dress(__instance);
}
