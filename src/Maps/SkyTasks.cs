using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号のタスクの作業台。
//   - 元の船の作業台と同じ中身 (部屋・番号・受け持つタスク) の物を、間取りの家具の所へ置いて、作業台の一覧で入れ替える。
//     段の進み方・矢印・地図の印・終わった知らせは本編のまま動く。
//   - 木戸の向こうになった作業台は、いつも開いている所の代わりの場所へ動かし、区画がまた開いたら元の場所へ戻す。
//     会議ごとに入れ替わる設定では、開いた主役の区画にも場所のある台がそこへ引っ越す (スキャンの立つ所も一緒に動く)。
//     配られたタスクと進み具合は変わらない。場所は閉じている区画だけから決まるので、どの端末でも同じになる。
//   - タスクの一覧の部屋の名前は、作業台が今ある所の名前に替える。
//   - 目印は、家具の上か脇に置いた仕事の道具 (配線箱・通信機・くず入れなど)。その仕事の画面を開ける時は道具の縁が光る。
//     家具そのものが仕事に合う所 (配電盤・舵輪など) は家具が光る。
//   - 場所と道具の表 = Resources/Annex/ath_task.txt・絵 = Resources/MapArt/ath_shigotogu.png
internal static class SkyTasks
{
    private const string Res = "MoreRolesPlus.Resources.Annex.ath_task.txt";
    private const float Reach = 1.25f, BodyLift = 0.3636f, Match = 0.03f;

    private sealed class Spot
    {
        public int Area; // 木戸の区画の番号 (0 = いつも開いている所)
        public float X, Foot;
        public string Name;
        public string Tool;      // 仕事の道具の名前 (- = 家具そのもの)
        public float Dx, Up;     // 家具の足元からの横のずれと、載せる高さ
        public SpriteRenderer Art; // 光る物。道具を置くまでは家具
        public Vector3 At => FxMath.V3(X, Foot - 0.06f, (Foot + BodyLift) / 1000f); // 家具の当たりの線のすぐ手前
    }

    private sealed class Desk
    {
        public TaskTypes Type;
        public SystemTypes Room;
        public int Id;
        public Spot[] Spots; // 先頭 = ふだんの場所。1 つは必ず、いつも開いている所
        public Spot Now;
        public Spot Home => Spots[0];
        public Console Con;
        public readonly HashSet<TaskTypes> Types = new(); // その台が受け持つタスク全部
        public string RoomText;       // 本編がタスクの一覧に書く、元の部屋の名前
    }

    private static readonly List<Desk> Desks = new();
    private static readonly Dictionary<string, (Rect R, Vector2 O)> Tools = new();
    private static readonly List<Sprite> Cuts = new();
    private static Sprite _sheet;
    private const float ToolPpu = 80f; // 100 画素の絵を 1.25 倍で置く
    private static readonly List<Console> Lids = new(); // ベントの掃除
    private static ShipStatus _ship;
    private static Il2CppReferenceArray<Console> _was; // 元の船の作業台の一覧
    private static readonly Dictionary<int, Vector2> Scans = new(); // 区画ごとの、スキャンの立つ所
    private static Vector3 _scanWas;
    private static bool _scanMoved;
    internal static int Moves; // 計器: 作業台が動いた回数
    internal static int Version { get; private set; } // 作業台の場所が変わるたびに増える (場所を覚える側が見る)

    private static bool On => _ship && Athanasios.On;

    // 間取りの家具を 1 つ置くたびに呼ばれる
    internal static void Seen(SpriteRenderer sr, float x, float foot)
    {
        if (Desks.Count == 0) Read();
        foreach (var d in Desks) foreach (var s in d.Spots) Take(s, sr, x, foot);
    }

    private static void Take(Spot s, SpriteRenderer sr, float x, float foot)
    {
        if (FxMath.Abs(s.X - x) < Match && FxMath.Abs(s.Foot - foot) < Match) s.Art = sr;
    }

    // ベントと配電盤を置いた後
    internal static void Begin(GameObject root, ShipStatus ship)
    {
        _ship = ship;
        _was = ship.AllConsoles;
        if (_was == null) return;
        var all = new Console[_was.Length];
        for (int i = 0; i < all.Length; i++) all[i] = _was[i];
        Material glow = null; // そばへ寄ると縁が光る材質
        foreach (var c in all) if (c && c.Image && c.Image.sharedMaterial) { glow = c.Image.sharedMaterial; break; }
        PlaceTools(root);
        int made = 0;
        foreach (var d in Desks)
        {
            int at = Find(all, d);
            if (at < 0) { Plugin.Logger.LogWarning($"[SkyTasks] no console for {d.Type} {d.Room} {d.Id}"); continue; }
            var was = all[at];
            d.Con = Copy(root, was, "SkyTask" + d.Type + d.Id);
            d.Types.Clear();
            if (was.TaskTypes != null) for (int i = 0; i < was.TaskTypes.Length; i++) d.Types.Add(was.TaskTypes[i]);
            if (was.ValidTasks != null) for (int i = 0; i < was.ValidTasks.Length; i++) d.Types.Add(was.ValidTasks[i].taskType);
            d.RoomText = TranslationController.Instance.GetString(d.Room);
            if (glow) foreach (var s in d.Spots) if (s.Art) s.Art.sharedMaterial = glow;
            Put(d, d.Home);
            all[at] = d.Con;
            made++;
        }
        BuildLids(root, ship, all);
        var rest = Array.FindAll(all, c => c);
        var list = new Il2CppReferenceArray<Console>((long)rest.Length);
        for (int i = 0; i < rest.Length; i++) list[i] = rest[i];
        ship.AllConsoles = list;
        Version++;
        if (ship.MedScanner)
        {
            _scanWas = ship.MedScanner.transform.position;
            _scanMoved = true;
            foreach (var d in Desks) if (d.Type == TaskTypes.SubmitScan && d.Now != null) Pad(d.Now);
        }
        if (made != Desks.Count) Plugin.Logger.LogWarning($"[SkyTasks] {made}/{Desks.Count} consoles placed");
    }

    // 仕事の道具を家具の上か脇に置く。同じ家具で同じ道具を使う仕事は 1 つを分け合う
    private static void PlaceTools(GameObject root)
    {
        _sheet = ButtonIcons.Decode("MapArt", "ath_shigotogu", 100f, FxMath.V2(0f, 0f));
        if (!_sheet) { Plugin.Logger.LogError("[SkyTasks] tool sheet missing"); return; }
        var cut = new Dictionary<string, Sprite>();
        var put = new Dictionary<(float, float, string), SpriteRenderer>();
        foreach (var d in Desks)
            foreach (var s in d.Spots)
            {
                if (s.Tool == "-" || !s.Art) continue;
                if (put.TryGetValue((s.X, s.Foot, s.Tool), out var had)) { s.Art = had; continue; }
                if (!Tools.TryGetValue(s.Tool, out var at)) { Plugin.Logger.LogWarning($"[SkyTasks] no tool {s.Tool}"); continue; }
                if (!cut.TryGetValue(s.Tool, out var pic))
                {
                    cut[s.Tool] = pic = Sprite.Create(_sheet.texture, at.R, at.O, ToolPpu, 0, SpriteMeshType.FullRect);
                    pic.hideFlags = HideFlags.HideAndDontSave;
                    Cuts.Add(pic);
                }
                var go = new GameObject("SkyTool" + s.Tool) { layer = s.Art.gameObject.layer };
                go.transform.SetParent(s.Art.transform.parent, false);
                go.transform.position = FxMath.V3(s.X + s.Dx, s.Foot + s.Up - 0.02f, (s.Foot - 0.03f + BodyLift) / 1000f); // 家具のすぐ手前
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = pic;
                sr.sharedMaterial = s.Art.sharedMaterial;
                if (s.Up <= 0f && s.Dx != 0f) Foot(root, s, at.R.width / ToolPpu * 0.5f);
                put[(s.X, s.Foot, s.Tool)] = s.Art = sr;
            }
    }

    // 家具の脇の床に立つ道具の足元 (人が通れない所)。作業台の位置は線の外に残す
    private static void Foot(GameObject root, Spot s, float half)
    {
        const float lo = 0.03f, depth = 0.2f;
        half = FxMath.Min(half * 0.8f, 0.28f);
        var go = new GameObject("SkyToolFoot") { layer = root.layer };
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3(s.X + s.Dx, s.Foot, 0f);
        go.AddComponent<EdgeCollider2D>().points = new Vector2[] { new(-half, lo), new(half, lo), new(half, lo + depth), new(-half, lo + depth), new(-half, lo) };
    }

    private static int Find(Console[] all, Desk d)
    {
        for (int i = 0; i < all.Length; i++)
        {
            var c = all[i];
            if (c && c.ConsoleId == d.Id && c.Room == d.Room && Holds(c, d.Type)) return i;
        }
        return -1;
    }

    private static bool Holds(Console c, TaskTypes type)
    {
        if (c.TaskTypes != null) for (int i = 0; i < c.TaskTypes.Length; i++) if (c.TaskTypes[i] == type) return true;
        if (c.ValidTasks != null) for (int i = 0; i < c.ValidTasks.Length; i++) if (c.ValidTasks[i].taskType == type) return true;
        return false;
    }

    private static Console Copy(GameObject root, Console was, string name)
    {
        var go = new GameObject(name) { layer = was.gameObject.layer };
        go.transform.SetParent(root.transform, false);
        var hit = go.AddComponent<CircleCollider2D>();
        hit.isTrigger = true;
        hit.radius = 0.5f;
        var con = go.AddComponent<Console>();
        con.usableDistance = Reach;
        con.ConsoleId = was.ConsoleId;
        con.checkWalls = true; // 家の壁ごしに使えないように
        con.GhostsIgnored = was.GhostsIgnored;
        con.AllowImpostor = was.AllowImpostor;
        con.Room = was.Room;
        con.TaskTypes = was.TaskTypes;
        con.ValidTasks = was.ValidTasks;
        return con;
    }

    // ベントの掃除: いつも開いている所のベントを使う (台の番号 = ベントの番号)。ベントより多い分の台は一覧から外す (残すと、行けない台がくじで当たる)
    private static void BuildLids(GameObject root, ShipStatus ship, Console[] all)
    {
        var vents = new List<Vent>();
        foreach (var v in ship.AllVents)
            if (v && SkyGates.Always(v.transform.position.x, v.transform.position.y)) vents.Add(v);
        vents.Sort((a, b) => a.Id.CompareTo(b.Id));
        for (int i = 0, n = 0; i < all.Length; i++)
        {
            var was = all[i];
            if (!was || was.TaskTypes == null || was.TaskTypes.Length == 0 || was.TaskTypes[0] != TaskTypes.VentCleaning) continue;
            if (n >= vents.Count) { all[i] = null; continue; }
            var vent = vents[n++];
            var con = Copy(root, was, "SkyVentTask" + vent.Id);
            con.ConsoleId = vent.Id;
            con.checkWalls = false;
            con.Image = vent.myRend;
            con.transform.position = vent.transform.position;
            all[i] = con;
            Lids.Add(con);
        }
    }

    private static void Put(Desk d, Spot to)
    {
        if (d.Now != null && d.Now != to && d.Con.Image) d.Con.SetOutline(false, false);
        d.Now = to;
        d.Con.Image = to.Art;
        d.Con.transform.position = to.At;
    }

    private static void Pad(Spot to)
    {
        if (_scanMoved && _ship.MedScanner && Scans.TryGetValue(to.Area, out var at)) _ship.MedScanner.transform.position = FxMath.V3(at.x, at.y, _scanWas.z);
    }

    // 今の木戸での置き場。閉じている区画だけから決まる。主役の回 = 表で先に書いた、開いている区画。それ以外 = ふだんの場所が閉じていれば、いつも開いている所
    private static Spot Pick(Desk d)
    {
        bool stage = SkyGates.Staged;
        if (!stage && SkyGates.Open(d.Home.Area)) return d.Home;
        Spot rest = d.Home;
        foreach (var s in d.Spots)
            if (s.Area == 0) rest = s;
            else if (stage && SkyGates.Open(s.Area)) return s;
        return rest;
    }

    // その種類の台が今ある所の名前 (台が 1 つだけの種類に使う)
    internal static string PlaceOf(TaskTypes type)
    {
        if (!On) return null;
        foreach (var d in Desks) if (d.Con && d.Type == type) return d.Now.Name;
        return null;
    }

    // 台を順に回る仕事 (配線) の、次の台がある所の名前。全部終えた後は最後の台
    internal static string PlaceOf(NormalPlayerTask task)
    {
        if (!On) return null;
        var ids = task.Data;
        if (ids == null || ids.Length == 0) return null;
        int id = ids[FxMath.Min(task.taskStep, ids.Length - 1)];
        var type = task.TaskType;
        foreach (var d in Desks) if (d.Id == id && d.Type == type && d.Con) return d.Now.Name;
        return null;
    }

    // 木戸が動いた: 閉じた所の作業台を代わりの場所へ、開いた所の作業台を元の場所へ。戻す値 = 自分のまだ終えていないタスクのうち、場所が変わった数
    internal static int Settle()
    {
        if (!_ship) return 0;
        var gone = new List<(Vector3 From, Vector3 To, Console Con)>();
        foreach (var d in Desks)
        {
            if (!d.Con || d.Spots.Length == 1) continue;
            var to = Pick(d);
            if (to == d.Now) continue;
            var from = d.Con.transform.position;
            Put(d, to);
            if (d.Type == TaskTypes.SubmitScan) Pad(to);
            Moves++;
            Version++;
            gone.Add((from, d.Con.transform.position, d.Con));
        }
        var lp = PlayerControl.LocalPlayer;
        if (gone.Count == 0 || !lp || lp.myTasks == null) return 0;
        int mine = 0;
        foreach (var t in lp.myTasks)
        {
            var n = t ? t.TryCast<NormalPlayerTask>() : null;
            if (!n || n.IsComplete) continue;
            bool hit = false;
            foreach (var g in gone)
            {
                if (n.Arrow && (n.Arrow.target - g.From).sqrMagnitude < 0.01f) n.Arrow.target = g.To;
                if (n.ValidConsole(g.Con)) hit = true;
            }
            if (!hit) continue;
            n.LocationDirty = true; // 地図の印を置き直させる
            mine++;
        }
        return mine;
    }

    internal static void Clear()
    {
        SkyChores.Clear();
        if (_ship)
        {
            if (_was != null) _ship.AllConsoles = _was;
            if (_scanMoved && _ship.MedScanner) _ship.MedScanner.transform.position = _scanWas;
        }
        Desks.Clear();
        Tools.Clear();
        foreach (var sp in Cuts) if (sp) UnityEngine.Object.Destroy(sp);
        Cuts.Clear();
        SkyMeeting.Drop(_sheet);
        _sheet = null;
        Lids.Clear();
        _scanMoved = false;
        _was = null;
        _ship = null;
    }

    // ---- タスクの一覧の文 ----

    // 本編が書いた 1 行の中の元の部屋の名前を、作業台が今ある所の名前に替える
    internal static string Rename(NormalPlayerTask task, string line)
    {
        if (!On) return null;
        if (task.TaskType == TaskTypes.VentCleaning)
        {
            foreach (var l in Lids)
            {
                if (!l || !task.ValidConsole(l)) continue;
                var p = l.transform.position;
                string at = SkyMap.PlaceName(p.x, p.y), room = TranslationController.Instance.GetString(task.StartAt);
                int k = at == null ? -1 : line.IndexOf(room, StringComparison.Ordinal);
                return k < 0 ? null : string.Concat(line.AsSpan(0, k), at, line.AsSpan(k + room.Length));
            }
            return null;
        }
        // 左から順に 1 回だけ替える (替えた後の名前が、別の部屋の名前と同じことがある)
        System.Text.StringBuilder sb = null;
        int from = 0;
        while (from < line.Length)
        {
            Desk best = null;
            int at = line.Length;
            foreach (var d in Desks)
            {
                if (!d.Con || !d.Types.Contains(task.TaskType)) continue;
                int k = line.IndexOf(d.RoomText, from, StringComparison.Ordinal);
                if (k >= 0 && (k < at || k == at && d.RoomText.Length > best.RoomText.Length)) { best = d; at = k; }
            }
            if (best == null) break;
            sb ??= new System.Text.StringBuilder();
            sb.Append(line, from, at - from).Append(SkyMap.NameOf(best.Now.Name));
            from = at + best.RoomText.Length;
            if (task.TaskType != TaskTypes.DivertPower) break; // 電力だけは、仕事の名前の中にも送り先の部屋が入る
        }
        return sb?.Append(line, from, line.Length - from).ToString();
    }

    private static void Read()
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Res);
        if (s == null) { Plugin.Logger.LogError("[SkyTasks] table missing"); return; }
        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            if (a[0] == "s") Scans[I(a[1])] = FxMath.V2(F(a[2]), F(a[3]));
            if (a[0] == "g") Tools[a[1]] = (new Rect(F(a[2]), F(a[3]), F(a[4]), F(a[5])), FxMath.V2(F(a[6]), F(a[7])));
            if (a[0] != "t") continue;
            const int per = 7;
            var spots = new Spot[(a.Length - 4) / per];
            for (int i = 0, k = 4; i < spots.Length; i++, k += per)
                spots[i] = new Spot { Area = I(a[k]), X = F(a[k + 1]), Foot = F(a[k + 2]), Name = a[k + 3], Tool = a[k + 4], Dx = F(a[k + 5]), Up = F(a[k + 6]) };
            Desks.Add(new Desk
            {
                Type = Enum.Parse<TaskTypes>(a[1]), Room = Enum.Parse<SystemTypes>(a[2]), Id = I(a[3]), Spots = spots,
            });
        }
    }

    private static int I(string s) => int.Parse(s, CultureInfo.InvariantCulture);
    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    internal static string Describe()
    {
        int made = 0, spare = 0, bare = 0;
        foreach (var d in Desks)
        {
            if (!d.Con) continue;
            made++;
            if (d.Now != d.Home) spare++;
            if (!d.Now.Art) bare++;
        }
        return $"tasks={made}/{Desks.Count} spare={spare} noart={bare} vents={Lids.Count} moves={Moves} {SkyChores.Describe()}";
    }

    // 試験用: 台ごとの今の場所
    internal static string List()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var d in Desks)
            if (d.Con) sb.Append($"\n{d.Type} {d.Room} {d.Id} {d.Now.Name} {(d.Now != d.Home ? "spare" : "home")} {d.Con.transform.position.x:0.00} {d.Con.transform.position.y:0.00} shut={(SkyGates.IsClosed(d.Now.X, d.Now.Foot - 0.3f) ? 1 : 0)}");
        return sb.ToString();
    }
}

[HarmonyPatch]
internal static class SkyTasksTextPatch
{
    public static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var t in new[] { typeof(NormalPlayerTask), typeof(DivertPowerTask), typeof(UploadDataTask) })
            yield return AccessTools.DeclaredMethod(t, nameof(NormalPlayerTask.AppendTaskText));
    }

    public static void Prefix([HarmonyArgument(0)] Il2CppSystem.Text.StringBuilder sb, out int __state) => __state = Athanasios.On && !Flight.ShipSwap.Active ? sb.Length : -1;

    public static void Postfix(NormalPlayerTask __instance, [HarmonyArgument(0)] Il2CppSystem.Text.StringBuilder sb, int __state)
    {
        if (__state < 0 || !__instance || sb.Length <= __state) return;
        string was = sb.ToString(__state, sb.Length - __state), line = SkyTasks.Rename(__instance, was);
        line = SkyChores.Rename(__instance, line ?? was) ?? line;
        if (line == null) return;
        sb.Length = __state;
        sb.Append(line);
    }
}
