using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の機器。間取りの家具 (机・モニターの台・薬箪笥) の絵をそのまま使い、足元に本編と同じ部品を置く。
//   - アドミン 2 か所 (上の階の帳場・下の階の操舵室) = どの人数で区画を閉じても 1 つは残る。
//   - 監視カメラ 1 か所 (警備室)。本編のスケルドの 4 分割の画面で、上の階の 4 台と下の階の 4 台を札で切り替える。
//     誰かが見ている間は、全部のカメラの灯りが点く (本編のまま)。浴場と脱衣所には置かない。
//   - バイタル 1 か所 (医務室の薬箪笥)。画面は本編の科学者の物を借りる。
//   - 停電を直す配電盤 1 か所 (電気室)。
// 数え方・通信サボタージュで見えなくなる事・使えなくする設定は、どれも本編と元の船の設定のまま
internal static class SkyDevices
{
    private enum Kind { Admin, Cams, Vitals, Lights }

    // X, Foot = 家具の真ん中と、足元の手前の線 (間取りの I 行の 6 番目と 8 番目と同じ値)
    private readonly struct Spot
    {
        internal readonly Kind Kind;
        internal readonly float X, Foot;
        internal Spot(Kind kind, float x, float foot) { Kind = kind; X = x; Foot = foot; }
    }

    private static readonly Spot[] Spots =
    {
        new(Kind.Admin, -13.5f, 31.35f),
        new(Kind.Admin, 3f, -33.1f),
        new(Kind.Cams, -24.2f, -21.2f),
        new(Kind.Vitals, 14.3f, 16.35f),
        new(Kind.Lights, -10.8f, -30.2f),
    };

    // 監視カメラ。X, Y = 灯りの付いた本体を掛ける所・Tx, Ty = 写す範囲の真ん中・Sort = 前後 (掛かっている面の足元の y)
    private readonly struct Eye
    {
        internal readonly string Name;
        internal readonly float X, Y, Tx, Ty, Sort;
        internal Eye(string name, float x, float y, float tx, float ty, float sort) { Name = name; X = x; Y = y; Tx = tx; Ty = ty; Sort = sort; }
    }

    internal const int PerPage = 4;
    private static readonly Eye[] Eyes =
    {
        // 上の階
        new("Plaza", -9.6f, 38.4f, -5f, 24.6f, 36.1f),
        new("Inn", -17.2f, 38.6f, -15.8f, 35.4f, 36.9f),
        new("East", 9.6f, 21.9f, 13f, 19.3f, 20.1f),
        new("SpaTown", 37f, 27.4f, 35.5f, 25.6f, 27f),
        // 下の階
        new("Engine", -5.6f, -17.6f, 0f, -26.2f, -19.1f),
        new("West", -20f, -22.6f, -17f, -24.9f, -24.1f),
        new("Lobby", 32.7f, -7.4f, 32.7f, -14f, -9.1f),
        new("EastPipe", 11f, -22.6f, 13.6f, -24.9f, -24.1f),
    };

    private const float Reach = 1.25f, BodyLift = 0.3636f, Match = 0.12f;

    private static readonly List<(int Spot, SpriteRenderer Art)> Found = new();
    private static readonly List<SurvCamera> Cams = new();
    private static readonly List<(PlainShipRoom Room, SurvCamera Was)> Rooms = new();
    private static ShipStatus _ship;
    private static Il2CppReferenceArray<SurvCamera> _was;
    private static int _made, _panelAt = -1;
    private static Console _panelWas; // 元の船の配電盤 (全部の作業台の一覧の _panelAt 番目)
    internal static int Page;

    // 自分がカメラの画面を開いている (自分のいない階も写るので、階ごとに絵を隠す側はこの間は隠さない)
    internal static bool Watching => On && Minigame.Instance && Minigame.Instance.TryCast<SurveillanceMinigame>();

    internal static bool On => Cams.Count == Eyes.Length && Athanasios.On;

    // 間取りの家具を 1 つ置くたびに呼ばれる: 機器になる家具なら覚える
    internal static void Seen(SpriteRenderer sr, float x, float foot)
    {
        for (int i = 0; i < Spots.Length; i++)
        {
            float dx = Spots[i].X - x, dy = Spots[i].Foot - foot;
            if (dx < Match && dx > -Match && dy < Match && dy > -Match) Found.Add((i, sr));
        }
    }

    internal static void Begin(GameObject root, ShipStatus ship)
    {
        _ship = ship;
        MapConsole map = null;
        foreach (var c in ship.GetComponentsInChildren<MapConsole>(true)) if (c) { map = c; break; }
        SystemConsole cams = null;
        foreach (var c in ship.GetComponentsInChildren<SystemConsole>(true))
            if (c && c.MinigamePrefab && c.MinigamePrefab.TryCast<SurveillanceMinigame>()) { cams = c; break; }
        var vitals = VitalsPrefab();
        foreach (var (i, art) in Found)
        {
            var s = Spots[i];
            var like = s.Kind == Kind.Admin ? map ? map.Image : null : cams ? cams.Image : map ? map.Image : null;
            if (like && like.sharedMaterial) art.sharedMaterial = like.sharedMaterial; // そばへ寄ると縁が光る材質
            int layer = map ? map.gameObject.layer : root.layer;
            if (s.Kind == Kind.Lights)
            {
                if (!Panel(root, ship, s, art)) continue;
            }
            else if (s.Kind == Kind.Admin)
            {
                if (!map) continue;
                var con = Put(root, s, layer).AddComponent<MapConsole>();
                con.Image = art;
                con.useIcon = map.useIcon;
                con.usableDistance = Reach;
            }
            else
            {
                var prefab = s.Kind == Kind.Vitals ? vitals : cams ? cams.MinigamePrefab : null;
                if (!prefab) { Plugin.Logger.LogWarning($"[SkyDevices] no screen for {s.Kind}"); continue; }
                var con = Put(root, s, layer).AddComponent<SystemConsole>();
                con.Image = art;
                con.useIcon = s.Kind == Kind.Vitals ? ImageNames.VitalsButton : cams.useIcon;
                con.usableDistance = Reach;
                con.MinigamePrefab = prefab;
            }
            _made++;
        }
        if (_made != Spots.Length) Plugin.Logger.LogWarning($"[SkyDevices] {_made}/{Spots.Length} devices placed (furniture moved?)");
        BuildCameras(root, ship);
        Rules.Devices.OnShipStart(); // 使えなくする設定を、置いた機器にも掛ける
    }

    // 使えるかを測る点は、家具の当たりの線のすぐ手前に置く (線の上や中だと、間に壁がある扱いになって使えない)
    private static GameObject Put(GameObject root, in Spot s, int layer)
    {
        var go = new GameObject("SkyDevice" + s.Kind) { layer = layer };
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3(s.X, s.Foot - 0.06f, (s.Foot + BodyLift) / 1000f);
        var hit = go.AddComponent<CircleCollider2D>();
        hit.isTrigger = true;
        hit.radius = 0.5f;
        return go;
    }

    // 停電を直す所: 元の船の配電盤と同じ中身の物を置き、作業台の一覧でも入れ替える (案内の矢印がここを指す)
    private static bool Panel(GameObject root, ShipStatus ship, in Spot s, SpriteRenderer art)
    {
        var all = ship.AllConsoles;
        for (int i = 0; all != null && i < all.Length; i++)
        {
            var was = all[i];
            if (!was || was.TaskTypes == null || !Has(was.TaskTypes, TaskTypes.FixLights)) continue;
            var con = Put(root, s, was.gameObject.layer).AddComponent<Console>();
            con.Image = art;
            con.usableDistance = Reach;
            con.ConsoleId = was.ConsoleId;
            con.checkWalls = was.checkWalls;
            con.GhostsIgnored = was.GhostsIgnored;
            con.AllowImpostor = was.AllowImpostor;
            con.Room = was.Room;
            con.TaskTypes = was.TaskTypes;
            con.ValidTasks = was.ValidTasks;
            _panelWas = was;
            _panelAt = i;
            all[i] = con;
            return true;
        }
        Plugin.Logger.LogWarning("[SkyDevices] no light panel to copy");
        return false;
    }

    private static bool Has(Il2CppStructArray<TaskTypes> types, TaskTypes t)
    {
        for (int i = 0; i < types.Length; i++) if (types[i] == t) return true;
        return false;
    }

    private static Minigame VitalsPrefab()
    {
        var rm = RoleManager.Instance;
        if (!rm || rm.AllRoles == null) return null;
        foreach (var r in rm.AllRoles)
        {
            var sc = r ? r.TryCast<ScientistRole>() : null;
            if (sc) return sc.VitalsPrefab;
        }
        return null;
    }

    private static void BuildCameras(GameObject root, ShipStatus ship)
    {
        SurvCamera model = null;
        if (ship.AllCameras != null) foreach (var c in ship.AllCameras) if (c) { model = c; break; }
        if (!model) { Plugin.Logger.LogWarning("[SkyDevices] no camera to copy"); return; }
        var all = new Il2CppReferenceArray<SurvCamera>((long)Eyes.Length);
        for (int i = 0; i < Eyes.Length; i++)
        {
            var e = Eyes[i];
            var cam = Object.Instantiate(model, root.transform);
            cam.name = "SkyCam" + e.Name;
            cam.transform.position = FxMath.V3(e.X, e.Y, (e.Sort + BodyLift) / 1000f - 0.0002f);
            cam.Offset = FxMath.V3(e.Tx - e.X, e.Ty - e.Y, 0f);
            cam.CamName = e.Name;
            cam.gameObject.SetActive(true);
            Cams.Add(cam);
            all[i] = cam;
        }
        _was = ship.AllCameras;
        ship.AllCameras = all;
        // 本編の 4 分割の画面は、カメラの付いた部屋を 4 つ探して開く
        foreach (var r in ship.AllRooms)
        {
            if (!r || !r.survCamera) continue;
            Rooms.Add((r, r.survCamera));
            r.survCamera = Rooms.Count <= PerPage ? Cams[Rooms.Count - 1] : null;
        }
    }

    internal static void Clear()
    {
        foreach (var (room, was) in Rooms) if (room) room.survCamera = was;
        if (_ship && _was != null) _ship.AllCameras = _was;
        if (_ship && _panelWas && _ship.AllConsoles != null && _panelAt >= 0) _ship.AllConsoles[_panelAt] = _panelWas;
        _panelWas = null;
        _panelAt = -1;
        Rooms.Clear();
        Cams.Clear();
        Found.Clear();
        _was = null;
        _ship = null;
        _made = 0;
        Page = 0;
    }

    // ---- カメラの画面: 上の階と下の階の切り替え ----

    private static readonly List<GameObject>[] Words = { new(), new() }; // 階ごとの札 (字を書き替えると消えるので、2 階分を作って出し分ける)

    internal static void OnScreen(SurveillanceMinigame mg)
    {
        foreach (var w in Words) w.Clear();
        var like = mg.SabText != null && mg.SabText.Length > 0 ? mg.SabText[0] : null;
        for (int page = 0; like && page < 2; page++)
        {
            for (int i = 0; mg.ViewPorts != null && i < mg.ViewPorts.Length && i < PerPage; i++)
            {
                var v = mg.ViewPorts[i];
                if (!v) continue;
                var t = Word(like, mg.transform, "SkyCamName" + page + i, 1.5f, new Text("Sky.Cam." + Eyes[page * PerPage + i].Name));
                // 開く動きの間は画面ごと縮んでいるので、画面の中の座標で置く
                var p = mg.transform.InverseTransformPoint(v.transform.position);
                t.transform.localPosition = new Vector3(p.x, p.y - 0.72f, p.z - 1f);
                Words[page].Add(t.gameObject);
            }
            var tab = Word(like, mg.transform, "SkyCamTab" + page, 2f, new Text(page == 0 ? "Sky.Cam.Upper" : "Sky.Cam.Lower"));
            tab.transform.localPosition = new Vector3(0f, -2.55f, -5f);
            var box = tab.gameObject.AddComponent<BoxCollider2D>();
            box.isTrigger = true;
            box.size = new Vector2(4f, 0.5f);
            var b = tab.gameObject.AddComponent<PassiveButton>();
            b.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            b.OnMouseOver = new UnityEvent();
            b.OnMouseOut = new UnityEvent();
            b.OnClick.AddListener((UnityAction)(() => { Page = 1 - Page; Show(mg); }));
            Words[page].Add(tab.gameObject);
        }
        Show(mg);
    }

    private static TextMeshPro Word(TextMeshPro like, Transform parent, string name, float size, string text)
    {
        var t = Object.Instantiate(like, parent);
        t.name = name;
        var tr = t.GetComponent<TextTranslatorTMP>();
        if (tr) Object.DestroyImmediate(tr);
        var blink = t.GetComponent<AlphaBlink>(); // 元の字 (通信妨害の知らせ) は点滅する
        if (blink) Object.DestroyImmediate(blink);
        t.transform.localScale = Vector3.one; // 元の字は横長の画面の子で、縦横の倍率が違う
        t.enableAutoSizing = false;
        t.enableWordWrapping = false;
        t.fontSize = size;
        t.alignment = TextAlignmentOptions.Center;
        t.color = Color.white;
        t.text = text;
        t.gameObject.SetActive(true);
        return t;
    }

    // 画面の 4 つのカメラを、今の階の 4 台の写す所へ動かす
    internal static void Show(SurveillanceMinigame mg)
    {
        if (!On || !mg) return;
        int n = 0;
        foreach (var c in mg.GetComponentsInChildren<Camera>(true))
        {
            if (!c || n >= PerPage) continue;
            var e = Eyes[Page * PerPage + n];
            c.transform.position = new Vector3(e.Tx, e.Ty, c.transform.position.z);
            n++;
        }
        for (int p = 0; p < 2; p++) foreach (var w in Words[p]) if (w) w.SetActive(p == Page);
    }

    // 壁の機器として開いた時は、科学者の電池の残りを出さない (科学者が能力で開いた時は、本編が自分で数えて出す)
    internal static void OnVitals(VitalsMinigame v)
    {
        var lp = PlayerControl.LocalPlayer;
        var role = lp && lp.Data != null ? lp.Data.Role : null;
        if (v.BatteryText && !(role && role.TryCast<ScientistRole>())) v.BatteryText.gameObject.SetActive(false);
    }

    internal static string Describe() => $"devices={_made}/{Spots.Length} cams={Cams.Count} page={Page}";
}

[HarmonyPatch(typeof(SurveillanceMinigame), nameof(SurveillanceMinigame.Begin))]
internal static class SkyDevicesScreenPatch
{
    public static void Postfix(SurveillanceMinigame __instance)
    {
        if (SkyDevices.On) SkyDevices.OnScreen(__instance);
    }
}

[HarmonyPatch(typeof(VitalsMinigame), nameof(VitalsMinigame.Begin))]
internal static class SkyDevicesVitalsPatch
{
    public static void Postfix(VitalsMinigame __instance)
    {
        if (SkyDevices.On) SkyDevices.OnVitals(__instance);
    }
}
