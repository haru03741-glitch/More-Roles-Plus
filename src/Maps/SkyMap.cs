using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の、試合中に開く地図。本編の地図 (MapBehaviour) の絵・部屋の名前・人数の置き場だけを差し替え、
// 開き方・色 (青・サボタージュの赤・アドミンの緑)・閉じるボタンは本編のまま使う。
//   - 左の小さな絵で階を選ぶ。開いた時は自分のいる階で、開いたまま階を移ると付いていく。
//   - 一番下は「重ねて見る」: 全部の階を斜めに重ね、階段・はしご・昇降機を点線で結ぶ。
//   - 自分の印は、ほかの階を見ている間は左の小さな絵の上に出る。
// 絵と表 (Resources/Annex/ath_map.txt) は間取りから作る。座標は間取りの物のまま (上の階 A・下の階と客室層 L)
internal static class SkyMap
{
    internal const string LayerName = "MrpSkyMap";
    internal const int Stack = 4;
    private const int Pages = 4, Town = 0, Spa = 1, Low = 2, Guest = 3; // ath_map.txt の P 行の順
    internal const int FirstPlace = 130;                 // 部屋の番号。本編と、ほかの足した場所に重ならない所

    // 地図の絵を置く範囲 (スケルドの地図の絵 9.8 x 5.61 を 1 とした時の、真ん中からの距離)
    private const float VanillaW = 9.8f, VanillaH = 5.61f;
    private const float ViewX0 = -3.55f, ViewX1 = 4.85f, ViewY0 = -2.7f, ViewY1 = 2.7f, UnderHud = 2.08f; // UnderHud = 右上のボタンの下
    private const float MiniX = -4.35f, MiniTop = 1.66f, MiniStep = 0.95f, MiniW = 1.05f, MiniH = 0.62f;
    private const float Squash = 0.5f, Lean = -7f;      // 重ねて見る時の、奥行きの縮みと傾き (度)
    private const float StackMidX = 10f, StackMidY = 20.5f, StackScale = 0.092f, GuestLift = 25.8f; // 客室層は昇降機が真上に来るように北へずらす
    private const float MoveSec = 0.32f, Dim = 0.5f;
    private static readonly float[] StackY = { 0.1f, 0.1f, -1.62f, 1.62f };

    private sealed class Page
    {
        public string Name;
        public char Floor;
        public float X0, Y0, X1, Y1, Ppu;
        public Sprite Art;
        // 今の置き方と、動き始めの置き方・行き先
        public Pose Now, From, To;
        public Transform Node, Spin;
        public readonly List<SpriteRenderer> Streets = new(); // 通りの色と紋
        public readonly SpriteRenderer[] Dark = new SpriteRenderer[SkyGates.Areas]; // 閉じた区画に重ねる暗い絵 (区画ごと)
        public SpriteRenderer Sr, Side;
        public Transform Mini;
        public SpriteRenderer MiniSr;
        public Pose MiniPose;
    }

    // 間取りの点 (x, y) → 地図の点: (Cx, Cy) を中心に Deg 回し、S 倍して縦だけ K 倍に縮め、(X, Y) へ置く
    private struct Pose
    {
        public float Cx, Cy, X, Y, S, K, Deg, Alpha;
        public readonly Vector2 At(float x, float y)
        {
            float a = Deg * 0.017453292f, c = FxMath.Cos(a), s = FxMath.Sin(a), u = x - Cx, v = y - Cy;
            return FxMath.V2(X + S * (u * c - v * s), Y + S * K * (u * s + v * c));
        }
        // At の逆
        public readonly Vector2 Back(float mx, float my)
        {
            float a = Deg * 0.017453292f, c = FxMath.Cos(a), s = FxMath.Sin(a), p = (mx - X) / S, q = (my - Y) / (S * K);
            return FxMath.V2(Cx + p * c + q * s, Cy - p * s + q * c);
        }
    }

    private sealed class Room
    {
        public string Key;
        public int Page;
        public char Floor;
        public bool Big, Counted, Title; // Title = 重ねて見る時だけ出す名前 (部屋ではない)
        public float X0, Y0, X1, Y1, NameX, NameY;
        public TextMeshPro Label;
        public CounterArea Count;
    }

    private struct Link { public int A, B; public float Ax, Ay, Bx, By; public SpriteRenderer Line; }

    private static readonly List<Page> All = new();
    private static readonly List<Room> Rooms = new();
    private static readonly List<Link> Links = new();
    private static float _upper, _lower, _split;

    private static MapBehaviour _map;
    private static GameObject _layer;
    private static SpriteRenderer _back;
    private static float _unit = 1f;
    private static readonly List<GameObject> Off = new();              // 隠した本編の部品 (閉じる時に戻す)
    private static readonly List<(Transform Tr, Vector3 Was)> Moved = new();
    private static readonly List<(Transform Tr, Room At, float Z, float Aside)> Sabs = new();
    private static Il2CppReferenceArray<CounterArea> _areasWas;
    private static readonly Il2CppReferenceArray<CounterArea>[] Areas = new Il2CppReferenceArray<CounterArea>[Stack + 1];
    private static Il2CppReferenceArray<CounterArea> _none;
    private static readonly SpriteRenderer[] MiniStack = new SpriteRenderer[Pages];
    private static readonly List<(TextMeshPro Text, int View)> Tabs = new();
    private static readonly Dictionary<int, (Vector2 At, Vector2 Put)> TaskAt = new(); // 任務の印 → 本当の場所 (世界の座標) と、置いた所
    private static Sprite _dash;
    private static bool _ready;                                         // この船の地図を使う (温泉だけのマップでは使わない)
    internal static int Placed;                                         // 計器: 本編が任務の印を置いた回数
    private static float _t = 1f;
    private static int _own = -1;
    private static bool _stacked;                                       // 前に閉じた時に、重ねて見ていた
    private static Vector2 _dotAt, _dotPut;                             // 追跡者の点の、本当の場所と置いた所
    private static Vector2? _pre;                                       // 会議の前にいた所

    internal static int View { get; private set; } = -1;
    internal static bool On => _layer && _map && Athanasios.On;
    internal static bool Ready => _ready;

    // ---- 間取りを組む時・消す時 ----

    internal static void Begin(GameObject root, float upper, float lower, float split)
    {
        _upper = upper;
        _lower = lower;
        _split = split;
        if (All.Count == 0) Read();
        _ready = All.Count == Pages;
        for (int i = 0; i < Rooms.Count; i++)
        {
            var r = Rooms[i];
            if (r.Title) continue;
            float dy = r.Floor == 'A' ? upper : lower;
            AnnexPlaces.Add((SystemTypes)(FirstPlace + i), root.transform, r.Counted, Rect.MinMaxRect(r.X0, r.Y0 + dy, r.X1, r.Y1 + dy));
        }
    }

    // 根を消す前に呼ぶ
    internal static void Clear(GameObject root)
    {
        AnnexPlaces.Remove(root ? root.transform : null);
        _ready = false;
        if (_map)
        {
            var overlay = _map.countOverlay;
            if (overlay && _areasWas != null) { ClearCounts(); overlay.CountAreas = _areasWas; }
            foreach (var go in Off) if (go) go.SetActive(true);
            foreach (var (tr, was) in Moved) if (tr) tr.localPosition = was;
            if (_back) _back.enabled = true;
            if (_map.TrackedHerePoint) _map.TrackedHerePoint.enabled = true;
        }
        if (_layer) Object.Destroy(_layer);
        foreach (var p in All)
        {
            if (!p.Art) continue;
            Object.Destroy(p.Art.texture);
            Object.Destroy(p.Art);
            p.Art = null;
        }
        foreach (var sp in Darks) SkyMeeting.Drop(sp);
        Darks.Clear();
        foreach (var sp in Cuts) if (sp) Object.Destroy(sp);
        Cuts.Clear();
        SkyMeeting.Drop(_mons);
        _mons = null;
        foreach (var p in All) p.Streets.Clear();
        _layer = null;
        _map = null;
        _back = null;
        _areasWas = null;
        Off.Clear();
        Moved.Clear();
        Sabs.Clear();
        Tabs.Clear();
        TaskAt.Clear();
        View = -1;
        _own = -1;
        _stacked = false;
        _pre = null;
    }

    internal static string NameOf(SystemTypes id)
    {
        int i = (int)id - FirstPlace;
        return i >= 0 && i < Rooms.Count ? new Text("Sky.Room." + Rooms[i].Key).ToString().Replace("<br>", "") : null;
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    private static int PageOf(string name)
    {
        for (int i = 0; i < All.Count; i++) if (All[i].Name == name) return i;
        return 0;
    }

    private static void Read()
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MoreRolesPlus.Resources.Annex.ath_map.txt");
        if (s == null) { Plugin.Logger.LogError("[SkyMap] table missing"); return; }
        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            switch (a[0])
            {
                case "P": All.Add(new Page { Name = a[1], Floor = a[2][0], Ppu = F(a[3]), X0 = F(a[4]), Y0 = F(a[5]), X1 = F(a[6]), Y1 = F(a[7]) }); break;
                case "R": Rooms.Add(new Room { Key = a[1], Page = PageOf(a[2]), Floor = a[3][0], Big = a[4] != "0", Title = a[4] == "2", Counted = a[5] == "1", X0 = F(a[6]), Y0 = F(a[7]), X1 = F(a[8]), Y1 = F(a[9]), NameX = F(a[10]), NameY = F(a[11]) }); break;
                case "K": Links.Add(new Link { A = PageOf(a[1]), Ax = F(a[2]), Ay = F(a[3]), B = PageOf(a[4]), Bx = F(a[5]), By = F(a[6]) }); break;
            }
        }
    }

    // 世界の点 → どの頁の、間取りのどこか
    private static int Where(float wx, float wy, out float x, out float y)
    {
        bool up = wy > _split;
        x = wx;
        y = wy - (up ? _upper : _lower);
        if (!up) return y < -0.5f ? Guest : Low;
        return x > 10.4f && (y > 25f || x > 27.2f) ? Spa : Town;
    }

    // リプレイの地図: 頁ごとの絵の名前・1 単位の画素・左下の角 (世界の座標)
    internal static void Sheets(List<(string Art, float Ppu, float X, float Y)> into)
    {
        if (All.Count == 0) Read();
        foreach (var p in All) into.Add(("ath_map_" + p.Name, p.Ppu, p.X0, p.Y0 + (p.Floor == 'A' ? _upper : _lower)));
    }

    // その点のある階の範囲 (世界の座標)。設計図が映す所
    internal static bool DeckAt(float wx, float wy, out float l, out float b, out float r, out float t)
    {
        l = b = r = t = 0f;
        if (!_ready || !Athanasios.On) return false;
        int i = Where(wx, wy, out _, out _);
        var p = All[i];
        float dy = i is Low or Guest ? _lower : _upper;
        // 上の階と温泉は同じ床の続きなので、合わせた範囲で返す
        var q = i is Town or Spa ? All[i == Town ? Spa : Town] : p;
        l = FxMath.Min(p.X0, q.X0); r = FxMath.Max(p.X1, q.X1);
        b = FxMath.Min(p.Y0, q.Y0) + dy; t = FxMath.Max(p.Y1, q.Y1) + dy;
        return true;
    }

    // 設計図に載せる部屋の名前 (世界の座標の範囲の中・木戸の向こうは除く)
    internal static void NamesIn(float l, float b, float r, float t, List<(TextMeshPro Label, float X, float Y)> into)
    {
        into.Clear();
        if (!On) return;
        foreach (var q in Rooms)
        {
            float dy = q.Floor == 'A' ? _upper : _lower, x = q.NameX, y = q.NameY + dy;
            if (!q.Label || q.Title || x < l || x > r || y < b || y > t || SkyGates.IsClosed((q.X0 + q.X1) * 0.5f, (q.Y0 + q.Y1) * 0.5f + dy)) continue;
            into.Add((q.Label, x, y));
        }
    }

    // 設計図を重ねている間は、この地図を隠す
    internal static void Visible(bool on) { if (_layer) _layer.SetActive(on); }

    // ---- 地図を開いた ----

    internal static void OnShown(MapBehaviour map, MapOptions opts)
    {
        if (!_ready || !Athanasios.On || !map) return;
        if (!_layer || _map != map) Build(map);
        if (!_layer) return;
        // 会議中は、モニターの画面の中に収まる大きさで出す
        bool moni = SkyMonitor.Show(map);
        var home = _back.transform.localPosition;
        float k = moni ? _unit * SkyMonitor.MapScale : _unit;
        _layer.transform.localScale = FxMath.V3(k, k, 1f);
        _layer.transform.localPosition = moni ? FxMath.V3(home.x + SkyMonitor.MapX, home.y + SkyMonitor.MapY, home.z + SkyMonitor.MapZ) : home;
        _own = OwnPage(out _, out _);
        // サボタージュのボタンはいろいろな階にあるので、重ねた形で開く
        bool sabotage = opts != null && opts.Mode == MapOptions.Modes.Sabotage;
        Look(sabotage || _stacked ? Stack : _own, true, !sabotage);
        Tint();
        if (!ArchitectPlan.IsOpen) return;
        Visible(false); // 初めて開いた時は、設計図の方が先に出ている
        ArchitectPlan.DeckNames();
    }

    private static void Build(MapBehaviour map)
    {
        var bg = map.transform.Find("Background");
        _back = bg ? bg.GetComponent<SpriteRenderer>() : null;
        if (!_back || !_back.sprite) { Plugin.Logger.LogError("[SkyMap] no map background"); return; }
        _map = map;
        var size = _back.sprite.bounds.size;
        _unit = FxMath.Min(size.x / VanillaW, size.y / VanillaH) * FxMath.Abs(bg.localScale.y);
        int layer = map.gameObject.layer;
        _layer = new GameObject(LayerName) { layer = layer };
        var root = _layer.transform;
        root.SetParent(map.transform, false);
        root.localPosition = bg.localPosition;
        root.localScale = FxMath.V3(_unit, _unit, 1f);

        TextMeshPro word = null;
        foreach (var tx in map.GetComponentsInChildren<TextMeshPro>(true))
            if (tx.GetComponent<TextTranslatorTMP>() && tx.transform.parent && tx.transform.parent.name.Contains("Room")) { word = tx; break; }

        for (int i = 0; i < Pages; i++) BuildPage(All[i], i, root, layer);
        BuildLinks(root, layer);
        if (word)
        {
            foreach (var r in Rooms) Name(r, word, root);
            HideVanilla(word.transform.parent.gameObject);
        }
        BuildTabs(root, layer, word);
        BuildCounts(map, root, layer);
        PlaceSabotage(map);
        _back.enabled = false;
        Shade();
        SkyMonitor.DrawAll(); // 前の会議から残る旗
    }

    // 部屋の名前。狭い部屋からはみ出す長さなら、読める大きさまで縮める
    private static void Name(Room r, TextMeshPro like, Transform root)
    {
        var t = r.Label = Word(like, root, r.Key, new Text("Sky.Room." + r.Key).ToString());
        if (r.Big) return;
        var size = t.transform.localScale;
        float wide = t.preferredWidth * size.x, room = (r.X1 - r.X0) * Aim(r.Page, r.Page).S * 0.94f;
        if (wide <= room) return;
        float k = FxMath.Max(room / wide, 0.7f);
        t.transform.localScale = FxMath.V3(size.x * k, size.y * k, 1f);
    }

    private static void HideVanilla(GameObject go)
    {
        if (!go || !go.activeSelf) return;
        go.SetActive(false);
        Off.Add(go);
    }

    private static void BuildPage(Page p, int i, Transform root, int layer)
    {
        if (!p.Art) p.Art = ButtonIcons.Decode("MapArt", "ath_map_" + p.Name, p.Ppu, FxMath.V2(0f, 0f), pack: true, mips: true);
        var node = Child(root, p.Name, layer);
        var spin = Child(node, "spin", layer);
        p.Node = node;
        p.Spin = spin;
        p.Side = Art(spin, "side", p.Art, layer); // 重ねて見る時の、床の厚み
        p.Side.sharedMaterial = _back.sharedMaterial;
        p.Sr = Art(spin, "art", p.Art, layer);
        p.Sr.sharedMaterial = _back.sharedMaterial;
        foreach (var (page, area, art) in SkyGates.MapShades)
        {
            if (page != i) continue;
            var sp = ButtonIcons.Decode("MapArt", art, 8f, FxMath.V2(0f, 0f), pack: true);
            if (!sp) continue;
            Darks.Add(sp);
            var sr = p.Dark[area - 1] = Art(p.Sr.transform, "dark" + area, sp, layer);
            sr.transform.localPosition = FxMath.V3(0f, 0f, -0.01f);
        }
        Streets(p, i, layer);
        p.Now = p.To = default;
    }

    // ---- 通りの色と紋 (床の帯・提灯・のれんと同じ色。Resources/Annex/ath_iro.txt) ----

    private const float MonPpu = 96f, MonSize = 1.9f; // 紋の絵 1 枚の画素・地図での大きさ (間取りの長さ)
    private static List<(char Kind, int Page, int N, float X, float Y, string Art)> _streets;
    private static Sprite _mons;

    private static void Streets(Page p, int page, int layer)
    {
        if (_streets == null) ReadStreets();
        foreach (var s in _streets)
        {
            if (s.Page != page) continue;
            SpriteRenderer sr;
            if (s.Kind == 'i')
            {
                var sp = ButtonIcons.Decode("MapArt", s.Art, s.N, FxMath.V2(0f, 0f), pack: true);
                if (!sp) continue;
                Darks.Add(sp);
                sr = Art(p.Sr.transform, "street", sp, layer);
                sr.transform.localPosition = FxMath.V3(0f, 0f, -0.004f);
            }
            else
            {
                if (!_mons) _mons = ButtonIcons.Decode("MapArt", "ath_mon", MonPpu, FxMath.V2(0f, 0f));
                if (!_mons) continue;
                var one = Sprite.Create(_mons.texture, new Rect(s.N * MonPpu, 0f, MonPpu, MonPpu), FxMath.V2(0.5f, 0.5f), MonPpu, 0, SpriteMeshType.FullRect);
                Cuts.Add(one);
                sr = Art(p.Sr.transform, "mon", one, layer);
                sr.transform.localPosition = FxMath.V3(s.X, s.Y, -0.006f);
                sr.transform.localScale = FxMath.V3(MonSize, MonSize, 1f);
            }
            p.Streets.Add(sr);
        }
    }

    private static readonly List<Sprite> Cuts = new();

    private static void ReadStreets()
    {
        _streets = new();
        using Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream("MoreRolesPlus.Resources.Annex.ath_iro.txt");
        if (st == null) { Plugin.Logger.LogError("[SkyMap] street table missing"); return; }
        using var r = new StreamReader(st);
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            if (a[0] == "i") _streets.Add(('i', int.Parse(a[1], CultureInfo.InvariantCulture), int.Parse(a[2], CultureInfo.InvariantCulture), 0f, 0f, a[3]));
            else if (a[0] == "c") _streets.Add(('c', int.Parse(a[1], CultureInfo.InvariantCulture), int.Parse(a[2], CultureInfo.InvariantCulture), F(a[3]), F(a[4]), null));
        }
    }

    // 湧く所: 今開いている部屋の真ん中に近い床 (部屋ごとに 1 つ・湯船の中は除く)
    internal static Vector2[] Spots()
    {
        var at = new List<Vector2>();
        foreach (var r in Rooms)
        {
            if (r.Title) continue;
            float dy = r.Floor == 'A' ? _upper : _lower;
            if (!Terrain.Ground.NearestFloor((r.X0 + r.X1) * 0.5f, (r.Y0 + r.Y1) * 0.5f + dy, 2.5f, 0.35f, out var p) || SkyGates.Shut(p.x, p.y) || SkyBath.Depth(p) > 0f) continue;
            bool near = false;
            foreach (var q in at) if ((q.x - p.x) * (q.x - p.x) + (q.y - p.y) * (q.y - p.y) < 4f) { near = true; break; }
            if (!near) at.Add(p);
        }
        return at.ToArray();
    }

    // その点の部屋の名前 (部屋の外なら一番近い部屋)
    internal static string PlaceName(float x, float y)
    {
        char floor = y > _split ? 'A' : 'L';
        y -= floor == 'A' ? _upper : _lower;
        string key = null;
        float near = float.MaxValue;
        foreach (var r in Rooms)
        {
            if (r.Title || r.Floor != floor) continue;
            float dx = x < r.X0 ? r.X0 - x : x > r.X1 ? x - r.X1 : 0f, dy = y < r.Y0 ? r.Y0 - y : y > r.Y1 ? y - r.Y1 : 0f;
            float d = dx * dx + dy * dy + (r.X1 - r.X0) * (r.Y1 - r.Y0) * 0.0001f; // 重なる所は小さい部屋
            if (d < near) { near = d; key = r.Key; }
        }
        return key == null ? null : NameOf(key);
    }

    // 1 行で書く部屋の名前 (地図の名前には、折り返しの印が入っていることがある)
    internal static string NameOf(string key) => new Text("Sky.Room." + key).ToString().Replace("<br>", "");

    // 閉じた区画の暗い絵を、今の閉じ方に合わせる
    internal static void Shade()
    {
        if (!_layer) return;
        int shut = SkyGates.Applied;
        foreach (var p in All)
            for (int k = 0; k < p.Dark.Length; k++)
                if (p.Dark[k]) p.Dark[k].gameObject.SetActive((shut & (1 << k)) != 0);
        foreach (var r in Rooms)
            if (r.Label && !r.Title) r.Label.alpha = SkyGates.IsClosed((r.X0 + r.X1) * 0.5f, (r.Y0 + r.Y1) * 0.5f + (r.Floor == 'A' ? _upper : _lower)) ? 0.35f : 1f;
    }

    private static readonly List<Sprite> Darks = new();

    private static Transform Child(Transform parent, string name, int layer)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(parent, false);
        return go.transform;
    }

    private static SpriteRenderer Art(Transform parent, string name, Sprite sp, int layer)
    {
        var sr = Child(parent, name, layer).gameObject.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        return sr;
    }

    private static void BuildLinks(Transform root, int layer)
    {
        if (!_dash) _dash = FxSprites.Rect(8, 96, (x, y) => (y + 1f) * 4f % 1f < 0.62f ? 1f : 0f, "MrpSkyDash");
        for (int i = 0; i < Links.Count; i++)
        {
            var l = Links[i];
            l.Line = Art(root, "link", _dash, layer);
            Links[i] = l;
        }
    }

    private static TextMeshPro Word(TextMeshPro like, Transform root, string name, string text)
    {
        var t = Object.Instantiate(like, root);
        t.name = name;
        var tr = t.GetComponent<TextTranslatorTMP>();
        if (tr) Object.DestroyImmediate(tr);
        t.enableWordWrapping = false;
        t.enableAutoSizing = false; // 本編の名札は箱に合わせて字が縮む (2 行の名前が小さくなる)
        t.fontSize = like.fontSize;
        t.lineSpacing = -20f;
        t.alignment = TextAlignmentOptions.Center;
        t.text = text;
        t.transform.localRotation = FxMath.RotZ(0f);
        t.transform.localScale = WordScale(like, 1f);
        t.gameObject.SetActive(true);
        return t;
    }

    // ---- 左の小さな絵 (階を選ぶボタン) ----

    private static void BuildTabs(Transform root, int layer, TextMeshPro word)
    {
        Tabs.Clear();
        // 上から: 客室層・上の階・温泉・下の階・重ねて見る
        int[] order = { Guest, Town, Spa, Low, Stack };
        for (int n = 0; n < order.Length; n++)
        {
            int view = order[n];
            float y = MiniTop - n * MiniStep;
            var tab = Child(root, "tab" + view, layer);
            tab.localPosition = FxMath.V3(MiniX, y, -3f);
            var box = tab.gameObject.AddComponent<BoxCollider2D>();
            box.isTrigger = true;
            box.size = FxMath.V2(MiniW + 0.15f, MiniStep - 0.06f);
            var button = tab.gameObject.AddComponent<PassiveButton>();
            button.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            button.OnMouseOver = new UnityEvent();
            button.OnMouseOut = new UnityEvent();
            button.OnClick.AddListener((UnityAction)(() => Look(view, false)));
            if (view != Stack)
            {
                var p = All[view];
                p.MiniPose = Fit(p, 0f, 0.1f, MiniW, MiniH);
                p.Mini = Child(tab, "art", layer);
                p.MiniSr = MiniArt(p.Mini, p, p.MiniPose, 0f, layer);
            }
            else
                for (int i = 0; i < Pages; i++)
                {
                    var q = StackPose(i);
                    float k = MiniW / (VanillaW * 0.78f);
                    q.X *= k; q.Y = q.Y * k + 0.1f; q.S *= k;
                    MiniStack[i] = MiniArt(Child(tab, "art" + i, layer), All[i], q, i == Low ? 0.02f : i == Guest ? -0.02f : 0f, layer);
                }
            if (!word) continue;
            var t = Word(word, tab, "name", new Text("Sky.Floor." + (view == Stack ? "Stack" : All[view].Name)).ToString());
            t.transform.localPosition = FxMath.V3(0f, -0.33f, -0.1f);
            t.transform.localScale = WordScale(word, 0.95f);
            Tabs.Add((t, view));
        }
    }

    // 本編の部屋の名前の、見た目の大きさ
    private static Vector3 WordScale(TextMeshPro like, float k)
    {
        var a = like.transform.lossyScale;
        var b = _layer.transform.lossyScale;
        return FxMath.V3(FxMath.Abs(a.x / b.x) * k, FxMath.Abs(a.y / b.y) * k, 1f);
    }

    private static SpriteRenderer MiniArt(Transform node, Page p, Pose q, float z, int layer)
    {
        node.localPosition = FxMath.V3(q.X, q.Y, z);
        node.localScale = FxMath.V3(q.S, q.S * q.K, 1f);
        var spin = Child(node, "spin", layer);
        spin.localRotation = FxMath.RotZ(q.Deg);
        var sr = Art(spin, "art", p.Art, layer);
        sr.transform.localPosition = FxMath.V3(p.X0 - q.Cx, p.Y0 - q.Cy, 0f);
        sr.sharedMaterial = _back.sharedMaterial;
        return sr;
    }

    // ---- 置き方 ----

    private static Pose Fit(Page p, float x, float y, float w, float h)
    {
        float s = FxMath.Min(w / (p.X1 - p.X0), h / (p.Y1 - p.Y0));
        return new Pose { Cx = (p.X0 + p.X1) * 0.5f, Cy = (p.Y0 + p.Y1) * 0.5f, X = x, Y = y, S = s, K = 1f, Alpha = 1f };
    }

    private static Pose StackPose(int i) => new()
    {
        Cx = StackMidX, Cy = StackMidY - (i == Guest ? GuestLift : 0f), X = 0f, Y = StackY[i], S = StackScale, K = Squash, Deg = Lean, Alpha = 1f,
    };

    private static Pose Aim(int i, int view)
    {
        if (view == Stack)
        {
            var q = StackPose(i);
            q.X = (ViewX0 + ViewX1) * 0.5f;
            return q;
        }
        float top = i is Spa or Low ? UnderHud : ViewY1; // 右上まで届く頁は、本編のボタンの下に収める
        var to = Fit(All[i], (ViewX0 + ViewX1) * 0.5f, (top + ViewY0) * 0.5f, ViewX1 - ViewX0, top - ViewY0);
        if (i == view) return to;
        // 見ていない階は、重なりの上下の向きへ退いて消える
        to = StackPose(i);
        to.X = (ViewX0 + ViewX1) * 0.5f;
        to.Y += StackY[i] > StackY[view] ? 0.9f : StackY[i] < StackY[view] ? -0.9f : 0f;
        to.Alpha = 0f;
        return to;
    }

    // 見る階を替える。remember = 重ねて見るかを次に開く時まで覚える
    internal static void Look(int view, bool now, bool remember = true)
    {
        if (!On || view < 0 || view > Stack) return;
        if (remember) _stacked = view == Stack;
        bool changed = View != view;
        View = view;
        for (int i = 0; i < Pages; i++)
        {
            var p = All[i];
            p.From = p.Now;
            p.To = Aim(i, view);
        }
        _t = now ? 1f : changed ? 0f : _t;
        var overlay = _map.countOverlay;
        // 人の印は、本編が数えた時の場所に置いたまま動かないので、動いている間は出さず、着いてから数え直させる
        if (overlay && _areasWas != null && (changed || now))
        {
            ClearCounts();
            overlay.CountAreas = now ? Areas[view] : _none;
        }
        foreach (var r in Rooms)
            if (r.Label) r.Label.gameObject.SetActive(view == Stack ? r.Big : r.Page == view && !r.Title);
        foreach (var (text, v) in Tabs) if (text) text.alpha = v == view ? 1f : 0.6f;
        Menu.MeetingMemo.OnFloor();
        SkyMonitor.ShowInk();
        Lay();
    }

    private static float Mix(float a, float b, float t) => a + (b - a) * t;

    // 今の進みの置き方で、絵・名前・人数・点線を並べる
    private static void Lay()
    {
        float e = _t * _t * (3f - 2f * _t);
        for (int i = 0; i < Pages; i++)
        {
            var p = All[i];
            ref var a = ref p.From;
            ref var b = ref p.To;
            p.Now = _t >= 1f ? b : new Pose
            {
                Cx = Mix(a.Cx, b.Cx, e), Cy = Mix(a.Cy, b.Cy, e), X = Mix(a.X, b.X, e), Y = Mix(a.Y, b.Y, e), S = Mix(a.S, b.S, e),
                K = Mix(a.K, b.K, e), Deg = Mix(a.Deg, b.Deg, e), Alpha = Mix(a.Alpha, b.Alpha, e),
            };
            var q = p.Now;
            float z = StackY[i] > 1f ? -0.3f : StackY[i] < -1f ? 0f : -0.15f;
            p.Node.localPosition = FxMath.V3(q.X, q.Y, z);
            p.Node.localScale = FxMath.V3(q.S, q.S * q.K, 1f);
            p.Spin.localRotation = FxMath.RotZ(q.Deg);
            var at = FxMath.V3(p.X0 - q.Cx, p.Y0 - q.Cy, 0f);
            p.Sr.transform.localPosition = at;
            // 厚みは、画面で真下へ (傾きを戻した向き)
            float deep = 0.055f / FxMath.Max(q.S * q.K, 0.001f), r = q.Deg * 0.017453292f;
            p.Side.transform.localPosition = FxMath.V3(at.x - deep * FxMath.Sin(r), at.y - deep * FxMath.Cos(r), 0.02f);
            p.Sr.enabled = q.Alpha > 0.01f;
            for (int k = 0; k < p.Dark.Length; k++) if (p.Dark[k]) p.Dark[k].enabled = p.Sr.enabled;
            foreach (var s in p.Streets) if (s) s.enabled = p.Sr.enabled;
            p.Side.enabled = q.Alpha > 0.01f && q.K < 0.9f;
        }
        foreach (var r in Rooms)
        {
            var at = All[r.Page].Now.At(r.NameX, r.NameY);
            if (r.Label && r.Label.gameObject.activeSelf) r.Label.transform.localPosition = FxMath.V3(at.x, at.y, -0.6f);
            if (r.Count) r.Count.transform.localPosition = FxMath.V3(at.x, at.y + 0.02f, -0.8f);
        }
        float show = View == Stack ? e : 0f;
        foreach (var l in Links)
        {
            if (!l.Line) continue;
            l.Line.enabled = show > 0f;
            if (show <= 0f) continue;
            var a = All[l.A].Now.At(l.Ax, l.Ay);
            var b = All[l.B].Now.At(l.Bx, l.By);
            float dx = b.x - a.x, dy = b.y - a.y, len = FxMath.Sqrt(dx * dx + dy * dy);
            var tr = l.Line.transform;
            // 上の階の床より奥・下の階の床より手前
            tr.localPosition = FxMath.V3((a.x + b.x) * 0.5f, (a.y + b.y) * 0.5f, l.B == Guest ? (l.A == Low ? -0.1f : -0.25f) : -0.1f);
            tr.localRotation = FxMath.RotZ(FxMath.Atan2(dy, dx) * 57.29578f - 90f);
            var s = _dash.bounds.size;
            tr.localScale = FxMath.V3(0.03f / s.x, len / s.y, 1f);
            l.Line.color = new Color(1f, 1f, 1f, 0.9f * show);
        }
        PlaceTasks();
        MoveSabotage();
        PlaceHere();
    }

    // 色は本編の地図の色 (明滅も) に、階ごとの濃さを掛ける
    private static void Tint()
    {
        var c = _back.color;
        for (int i = 0; i < Pages; i++)
        {
            var p = All[i];
            float a = p.Now.Alpha * c.a;
            if (View == Stack && !SameFloor(i, _own)) a *= Mix(1f, 0.78f, _t);
            p.Sr.color = new Color(c.r, c.g, c.b, a);
            foreach (var s in p.Streets) if (s) s.color = new Color(1f, 1f, 1f, a);
            for (int k = 0; k < p.Dark.Length; k++) if (p.Dark[k]) p.Dark[k].color = new Color(0.02f, 0.02f, 0.05f, 0.68f * a);
            if (p.Side.enabled) p.Side.color = new Color(c.r * 0.35f, c.g * 0.35f, c.b * 0.35f, a);
            if (p.MiniSr) p.MiniSr.color = new Color(c.r, c.g, c.b, View == i ? 1f : Dim);
            if (MiniStack[i]) MiniStack[i].color = new Color(c.r, c.g, c.b, View == Stack ? 1f : Dim);
        }
    }

    private static bool SameFloor(int a, int b) => a == b || a <= Spa && b is Town or Spa && a <= Spa;

    // ---- 自分の印・追跡の点 ----

    private static int OwnPage(out float x, out float y)
    {
        x = y = 0f;
        Vector2 w;
        if (MeetingHud.Instance && _pre is { } pre) w = pre;
        else
        {
            var lp = PlayerControl.LocalPlayer;
            if (!lp) return Town;
            w = lp.GetTruePosition();
        }
        return Where(w.x, w.y, out x, out y);
    }

    private static void PlaceHere()
    {
        var here = _map.HerePoint;
        if (!here) return;
        int page = OwnPage(out float x, out float y);
        bool seen = View == Stack || View == page;
        Vector3 at;
        if (seen)
        {
            var q = All[page].Now.At(x, y);
            at = FxMath.V3(q.x, q.y, -1f);
        }
        else
        {
            var p = All[page];
            var q = p.MiniPose.At(x, y);
            var o = p.Mini.parent.localPosition;
            at = FxMath.V3(o.x + q.x, o.y + q.y, -3.2f);
        }
        Put(here.transform, at);
    }

    private static void Put(Transform t, Vector3 at) => t.position = _layer.transform.TransformPoint(at);

    // 能力の印: 世界の点 → parent (地図の印の親) の中の位置。今見ていない階の点は画面の外へ置く
    internal static Vector3 PinAt(Transform parent, float wx, float wy, float z)
    {
        int page = Where(wx, wy, out float x, out float y);
        Vector2 q = View == Stack || View == page ? All[page].Now.At(x, y) : FxMath.V2(60f, 60f);
        var l = parent.InverseTransformPoint(_layer.transform.TransformPoint(FxMath.V3(q.x, q.y, 0f)));
        return FxMath.V3(l.x, l.y, z);
    }

    // ---- 書き込む紙としての頁 (SkyMonitor) ----

    internal static int PageCount => Pages;
    internal static SpriteRenderer HerePoint => _map ? _map.HerePoint : null;
    internal static bool Shows(int page) => View == Stack || View == page;
    internal static Transform Paper(int page) => On && page >= 0 && page < All.Count && All[page].Sr ? All[page].Sr.transform : null;
    internal static float PaperScale(int page) => Aim(page, page).S;

    // 画面の世界の座標 → 頁の左下からの位置。page が負なら、押した所の頁を選ぶ (重ねて見ている時は手前から、床のある頁)
    internal static bool PaperAt(Vector3 click, int page, out int on, out Vector2 at)
    {
        at = default;
        on = page;
        if (!On) return false;
        var l = _layer.transform.InverseTransformPoint(click);
        if (on < 0)
        {
            on = View;
            if (View == Stack)
            {
                if (PickOn(Guest, l.x, l.y, out _)) on = Guest;
                else if (PickOn(Town, l.x, l.y, out _)) on = Town;
                else if (PickOn(Spa, l.x, l.y, out _)) on = Spa;
                else if (PickOn(Low, l.x, l.y, out _)) on = Low;
                else return false;
            }
        }
        var p = All[on];
        var q = p.Now.Back(l.x, l.y);
        at = FxMath.V2(q.x - p.X0, q.y - p.Y0);
        return at.x >= 0f && at.y >= 0f && q.x <= p.X1 && q.y <= p.Y1;
    }

    // 左の小さな絵のうち、その階の物
    internal static Transform Tab(int page) => _layer ? _layer.transform.Find("tab" + page) : null;

    // 頁の左下からの位置の、部屋の名前
    internal static string PlaceOn(int page, Vector2 at)
    {
        if (page < 0 || page >= All.Count) return "?";
        var p = All[page];
        return PlaceName(p.X0 + at.x, p.Y0 + at.y + (p.Floor == 'A' ? _upper : _lower)) ?? "?";
    }

    private const float ClickReach = 0.8f; // 床のすぐ脇 (壁や家具の絵の上) を押しても、近くの床を選んだことにする

    // 地図を押した所 (画面の世界の座標) → 船の位置。重ねて見ている時は、押した所に床のある階のうち一番手前
    internal static bool PickAt(Vector3 click, out Vector2 world)
    {
        world = default;
        var l = _layer.transform.InverseTransformPoint(click);
        if (View != Stack) return PickOn(View, l.x, l.y, out world);
        return PickOn(Guest, l.x, l.y, out world) || PickOn(Town, l.x, l.y, out world) || PickOn(Spa, l.x, l.y, out world) || PickOn(Low, l.x, l.y, out world);
    }

    private static bool PickOn(int page, float mx, float my, out Vector2 world)
    {
        var p = All[page];
        var q = p.Now.Back(mx, my);
        float wy = q.y + (p.Floor == 'A' ? _upper : _lower);
        world = FxMath.V2(q.x, wy);
        return Where(q.x, wy, out _, out _) == page && Terrain.Ground.NearestFloor(q.x, wy, ClickReach, 0f, out _);
    }

    // 本編が会議の始まりに覚えさせる、それまでいた所
    internal static void Remember(Vector3 at)
    {
        if (_ready) _pre = FxMath.V2(at.x, at.y);
    }

    // 本編の FixedUpdate の後
    internal static void Tick(MapBehaviour map)
    {
        if (!On || map != _map || !map.IsOpen) return;
        int own = OwnPage(out _, out _);
        if (own != _own)
        {
            int was = _own;
            _own = own;
            if (View == was) Look(own, false); // 開いたまま階を移った
        }
        if (_t < 1f)
        {
            _t = FxMath.Min(1f, _t + Time.fixedDeltaTime / MoveSec);
            Lay();
            if (_t >= 1f && _areasWas != null && map.countOverlay) map.countOverlay.CountAreas = Areas[View];
        }
        else PlaceHere();
        Tint();
        // 追跡者の点は、本編がその人の世界の位置から置く (会議中は置き直さない)。自分が置いたままなら、覚えている位置を使う
        var dot = map.TrackedHerePoint;
        if (!dot || !dot.gameObject.activeSelf || !ShipStatus.Instance) return;
        float scale = ShipStatus.Instance.MapScale;
        var p = dot.transform.localPosition;
        if (FxMath.Abs(p.x - _dotPut.x) > 0.0005f || FxMath.Abs(p.y - _dotPut.y) > 0.0005f) _dotAt = FxMath.V2(p.x * scale, p.y * scale);
        int page = Where(_dotAt.x, _dotAt.y, out float x, out float y);
        dot.enabled = View == Stack || View == page;
        var q = All[page].Now.At(x, y);
        Put(dot.transform, FxMath.V3(q.x, q.y, -1.1f));
        p = dot.transform.localPosition;
        _dotPut = FxMath.V2(p.x, p.y);
    }

    // ---- 任務の印 ----

    // 本編が置いた印の、本当の場所を覚える。使える台がその場所に無い任務 (まだこの船に台を置いていない物) の印は出さない
    internal static void OnTask(MapTaskOverlay overlay)
    {
        var ship = ShipStatus.Instance;
        Placed++;
        if (!_ready || !Athanasios.On || !overlay || !ship || overlay.data == null) return;
        float scale = ship.MapScale;
        foreach (var kv in overlay.data)
        {
            var icon = kv.Value;
            if (!icon) continue;
            int id = icon.GetInstanceID();
            var p = icon.transform.localPosition;
            float x = p.x * scale, y = p.y * scale;
            if (TaskAt.TryGetValue(id, out var old) && FxMath.Abs(p.x - old.Put.x) < 0.0005f && FxMath.Abs(p.y - old.Put.y) < 0.0005f) continue; // 自分が置いたまま
            bool real = false;
            foreach (var c in ship.AllConsoles)
            {
                if (!c || !c.gameObject.activeInHierarchy) continue;
                var q = c.transform.position;
                if (FxMath.Abs(q.x - x) < 0.6f && FxMath.Abs(q.y - y) < 0.6f) { real = true; break; }
            }
            TaskAt[id] = (real ? FxMath.V2(x, y) : FxMath.V2(float.NaN, 0f), default);
        }
        if (On) PlaceTasks();
    }

    private static void PlaceTasks()
    {
        var overlay = _map.taskOverlay;
        if (!overlay || !overlay.gameObject.activeInHierarchy || overlay.data == null) return;
        var parent = _layer.transform;
        foreach (var kv in overlay.data)
        {
            var icon = kv.Value;
            if (!icon || !TaskAt.TryGetValue(icon.GetInstanceID(), out var known)) continue;
            var w = known.At;
            var tr = icon.transform;
            bool show = !float.IsNaN(w.x);
            Vector2 at = default;
            if (show)
            {
                int page = Where(w.x, w.y, out float x, out float y);
                show = View == Stack || View == page;
                at = All[page].Now.At(x, y);
            }
            // 隠すのは遠くへ置くだけ (出し入れは本編の一覧が握っている)
            tr.position = parent.TransformPoint(FxMath.V3(show ? at.x : 60f, show ? at.y : 60f, -0.7f));
            var l = tr.localPosition;
            tr.localPosition = FxMath.V3(l.x, l.y, -1.25f);
            TaskAt[icon.GetInstanceID()] = (w, FxMath.V2(l.x, l.y));
        }
    }

    // ---- アドミンの人数 ----

    private static void BuildCounts(MapBehaviour map, Transform root, int layer)
    {
        var overlay = map.countOverlay;
        _areasWas = overlay ? overlay.CountAreas : null;
        if (_areasWas == null || _areasWas.Length == 0) { _areasWas = null; return; }
        var like = _areasWas[0];
        var by = new List<CounterArea>[Stack + 1];
        for (int v = 0; v <= Stack; v++) by[v] = new List<CounterArea>();
        for (int i = 0; i < Rooms.Count; i++)
        {
            var r = Rooms[i];
            if (!r.Counted) continue;
            var area = Child(root, "count" + r.Key, layer).gameObject.AddComponent<CounterArea>();
            area.RoomType = (SystemTypes)(FirstPlace + i);
            area.pool = like.pool;
            area.XOffset = like.XOffset;
            area.YOffset = like.YOffset;
            area.MaxWidth = 4;
            area.MaxColumns = like.MaxColumns;
            r.Count = area;
            by[r.Page].Add(area);
            by[Stack].Add(area);
        }
        _none = new Il2CppReferenceArray<CounterArea>((long)0);
        for (int v = 0; v <= Stack; v++)
        {
            var all = new Il2CppReferenceArray<CounterArea>((long)by[v].Count);
            for (int i = 0; i < by[v].Count; i++) all[i] = by[v][i];
            Areas[v] = all;
        }
        foreach (var a in _areasWas) if (a) a.UpdateCount(0);
    }

    private static void ClearCounts()
    {
        foreach (var r in Rooms) if (r.Count) r.Count.UpdateCount(0);
    }

    // ---- サボタージュ ----

    // 近い所に並ぶボタンを、部屋の名前の所から横へずらす幅 (重ねて見る時にも押し分けられるだけ離す)
    private static float Aside(string key, bool door) => key switch
    {
        "Electrical" or "Furnace" => door ? -0.3f : 0.3f,
        "Hearth" => -0.14f,
        "Gifts" => 0.16f,
        "Diner" => 0.1f,
        _ => 0f,
    };

    // 4 つのボタンと扉のボタンを、名前の合う部屋の上へ
    private static void PlaceSabotage(MapBehaviour map)
    {
        var overlay = map.infectedOverlay;
        if (!overlay || overlay.rooms == null) return;
        foreach (var m in overlay.rooms)
        {
            if (!m) continue;
            string shut = m.door ? SkyDoors.PlaceOf(m.room) : null;
            if (shut != null) Put(m.door.transform, shut, true);
            else if (m.door) HideVanilla(m.door.gameObject);
            if (!m.special) continue;
            if (m.room == SystemTypes.LifeSupp) SkySabotage.Mark(m.special);
            string key = m.room switch
            {
                SystemTypes.Reactor or SystemTypes.Laboratory => "Furnace",
                SystemTypes.LifeSupp => "Hearth",
                SystemTypes.Comms => "Helm",
                SystemTypes.Electrical => "Electrical",
                _ => null,
            };
            if (key != null) Put(m.special.transform, key, false);
        }

        void Put(Transform tr, string key, bool door)
        {
            foreach (var r in Rooms)
            {
                if (r.Key != key) continue;
                Moved.Add((tr, tr.localPosition));
                Sabs.Add((tr, r, tr.position.z - map.transform.position.z, Aside(key, door)));
            }
        }
    }

    private static void MoveSabotage()
    {
        foreach (var (tr, r, z, aside) in Sabs)
        {
            if (!tr) continue;
            // 見ていない階の分は遠くへ置くだけ (出し入れは本編が握っている)
            var at = View == Stack || View == r.Page ? All[r.Page].Now.At(r.NameX, r.NameY) : FxMath.V2(60f, 60f);
            var w = _layer.transform.TransformPoint(FxMath.V3(at.x + aside, at.y, 0f));
            tr.position = FxMath.V3(w.x, w.y, _map.transform.position.z + z);
        }
    }

    // 確かめ用
    internal static string Describe()
    {
        int page = OwnPage(out float x, out float y);
        var here = On && _map.HerePoint ? _map.HerePoint.transform.position : default;
        return $"on={On} view={View} own={page} at={x:0.00},{y:0.00} t={_t:0.00} unit={_unit:0.000} rooms={Rooms.Count} links={Links.Count} here={here.x:0.00},{here.y:0.00} off={Off.Count} ready={_ready} tasks={TaskAt.Count} placed={Placed}";
    }
}

[HarmonyPatch(typeof(MapBehaviour), nameof(MapBehaviour.Show))]
internal static class SkyMapShowPatch
{
    [HarmonyPriority(Priority.Low)]
    public static void Postfix(MapBehaviour __instance, [HarmonyArgument(0)] MapOptions opts) => SkyMap.OnShown(__instance, opts);
}

[HarmonyPatch(typeof(MapBehaviour), nameof(MapBehaviour.FixedUpdate))]
internal static class SkyMapTickPatch
{
    [HarmonyPriority(Priority.Low)]
    public static void Postfix(MapBehaviour __instance) => SkyMap.Tick(__instance);
}

[HarmonyPatch(typeof(MapBehaviour), nameof(MapBehaviour.SetPreMeetingPosition))]
internal static class SkyMapMeetingPatch
{
    public static void Prefix([HarmonyArgument(0)] Vector3 at, [HarmonyArgument(1)] bool tracked)
    {
        if (!tracked) SkyMap.Remember(at);
    }
}

[HarmonyPatch(typeof(MapTaskOverlay), nameof(MapTaskOverlay.SetIconLocation))]
internal static class SkyMapTaskPatch
{
    public static void Postfix(MapTaskOverlay __instance) => SkyMap.OnTask(__instance);
}
