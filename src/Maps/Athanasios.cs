using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号 (2 階建て) の試作。今の船の中身を隠し、同じ試合の中に 2 つの階を組む。
//   - 上の階と下の階は、同じ (x, y) を縦に離して置く。位置の同期が届く ±50 の中に両方が収まる。
//   - 階段室は上の階の側に 1 つだけある。踊り場を過ぎた先の線を越えると、下の階の戸口の同じ x・同じ向きへ、
//     体とカメラを同じだけずらして出る。階段の中の人は全員同じ場所にいるので、踊り場で出会う。
//   - 家は外からは屋根と正面だけが見える。敷地に入った人の画面でだけ、屋根が持ち上がりながら消えて中が見える (Lot)。
//   - 当たり判定・影の線・絵の置き場は Resources/Annex/athanasios.txt (1 行 1 つ) から読む。
internal static class Athanasios
{
    private const int ShipLayer = 9, ShadowLayer = 10;
    private const float FloorZ = 5f, BodyLift = 0.3636f;
    internal const float FrontZ = 4.98f; // 床と湯の絵より手前・立っている物より奥 (波紋と濡れた足跡を置く所)

    private struct Stair { public bool AlongX; public float At, Lo, Hi; }
    private struct Seam { public float X0, X1, From, To; } // 客室層への口: 元の階の線と客室層の線 (どちらも北へ越えると客室層)

    // 家 1 軒。外にいる間は、見る人から見て向こう側の縁だけが視界を止める (手前の正面と屋根は明るく見え、裏の通りは見えない)。
    // 中にいる間は、部屋の壁の線に替わる
    private sealed class Lot
    {
        public float X0, Y0, X1, Y1, RoofX, RoofY, RoofZ, Shown = 1f;
        public Transform Roof;
        public SpriteRenderer Art;
        public GameObject Inner;
        public readonly EdgeCollider2D[] Far = new EdgeCollider2D[4]; // 左・右・下・上
        public bool Airy; // 柱だけの建物: 屋根は開くが、視界は止めない
        public int Sides = -1; // 今効いている線 (0〜15 = 縁の組・16 = 中)
    }

    private const float SpaX = 10.4f, SpaY = 33f, SpaX2 = 27.4f; // 上の階の東の北側と、一番東が温泉テーマパーク
    private const float DoorIn = 0.55f, DoorOut = 0.25f; // 正面からこれだけ入ると屋根が開き、ここまで戻ると閉じる
    private const float RoofSec = 0.28f, RoofLift = 0.45f;

    private static readonly List<Lot> Lots = new();
    private static int _inside = -1, _lastRoom = -1;
    private static readonly List<Stair> Stairs = new();
    private static readonly List<Seam> Seams = new();
    private static readonly List<GameObject> Hidden = new();
    private static readonly List<Texture2D> Arts = new(); // 開いている間だけ持つ絵 (大きいので、閉じる時に捨てる)
    private static readonly List<Sprite> Faces = new();
    private static GameObject _root;
    private static Material _mat;
    private static ShipStatus _ship;
    private static float _upper, _lower, _artH;
    private static Vector2 _spawn;
    internal static int Crossings; // 計器: 自分が階を移った回数

    internal static bool On => _root && _ship && ShipStatus.Instance == _ship;
    internal static bool Kept => _root && _ship; // この船の試合か (演出で船を一時的に替えている間も)
    private static bool _show;                   // 試合の外で、絵だけを見せている (リプレイ)

    // park = 温泉テーマパークだけを 1 つのマップとして使う (船とつながる口を閉じ、船の部屋は組まない)
    internal static bool Open(bool park = false, bool place = true)
    {
        Close();
        var ship = ShipStatus.Instance;
        if (!ship) return false;
        var mat = FuneralHall.ShipRoomMaterial();
        _ship = ship;
        var t = ship.transform;
        for (int i = 0; i < t.childCount; i++)
        {
            var go = t.GetChild(i).gameObject;
            if (!go.activeSelf || go.name == "MrpFxRoot") continue; // 能力の演出の置き場は残す
            go.SetActive(false);
            Hidden.Add(go);
        }
        _mat = mat;
        _root = new GameObject("MrpAthanasios") { layer = ShipLayer };
        SkyOutside.Begin(_root);
        if (!park) PrepareArts(); // 読む順に、少し先まで裏で作っておく
        Read(mat, park);
        SkyOutside.BuildSky(_root, mat);
        PackedArt.Drop(); // 使わなかった分
        SkyBath.BuildSteam(New("Bath", ShipLayer), mat);
        SkySound.Begin(_root, ship);
        SkyClock.Begin(_root);
        SkyDark.Begin(_root);
        SkyVents.Begin(_root, ship);
        SkyMeeting.Begin(_root, ship);
        SkyExile.Begin(_root, ship);
        SkyDevices.Begin(_root, ship);
        if (!park) SkyMonitor.PutDesks(_root, ship);
        if (!park) SkySabotage.Begin(_root, ship);
        SkyTasks.Begin(_root, ship);
        SkyLadders.Begin(_root, ship, mat, Floor);
        if (!park) SkyGears.Begin(_root, ship, mat, _lower - _upper);
        BuildWays();
        BuildGround(ship);
        if (!park) SkyGates.Begin(_root, mat);
        if (!park) SkyDoors.Begin(_root, ship, mat);
        if (!park) SkyMap.Begin(_root, _upper, _lower, (_upper + _lower + _artH) * 0.5f);
        Floors.Clear();
        if (place) Place(_spawn);
        SkyOutside.Tick();
        return true;
    }

    // 試合の外で、絵だけの船を parent の下に組む (リプレイ)。壁・影・音・機器・タスク・ベントの働きは無い
    internal static bool OpenShow(Transform parent)
    {
        if (Kept) return false;
        Close();
        _show = true;
        _root = new GameObject("MrpAthanasiosShow") { layer = ShipLayer };
        SkyOutside.Begin(_root);
        SkyClock.Show();
        PrepareArts();
        Read(null, false);
        SkyOutside.BuildSky(_root, null);
        PackedArt.Drop();
        SkyBath.BuildSteam(New("Bath", ShipLayer), null);
        SkyVents.ShowLids();
        SkyGates.Begin(_root, null, true);
        Floors.Clear();
        _root.transform.SetParent(parent, false); // 絵は原点で組んであるので、組み終えてから置き場へ移す
        return true;
    }

    // foot = 追っている人の足元・eye = カメラ (どちらも船の中の座標)・shut = 閉じている区画の組
    internal static void TickShow(Vector2 foot, Vector2 eye, int shut, float dt)
    {
        if (!_show || !_root) return;
        SkyClock.Tick(dt);
        Houses(foot.x, foot.y, dt);
        SkyBath.Tick(eye.x, eye.y);
        SkyGates.Pose(shut, dt);
        SkyOutside.See(eye.x, eye.y, SkyClock.Now);
    }

    internal static void CloseShow() { if (_show) Close(); }

    // 階のつなぎ目 (矢印の案内)
    private static void BuildWays()
    {
        SkyWays.Begin((_upper + _lower + _artH) * 0.5f, _lower);
        foreach (var s in Stairs)
        {
            float mid = (s.Lo + s.Hi) * 0.5f;
            if (s.AlongX) SkyWays.Add(FxMath.V2(s.At + 0.3f, _upper + mid), FxMath.V2(s.At - 0.3f, _lower + mid));
            else SkyWays.AddLine(mid, _upper + s.At, _lower + s.At);
        }
        foreach (var s in Seams) SkyWays.AddLine((s.X0 + s.X1) * 0.5f, s.From, s.To);
        SkyLadders.AddWays();
    }

    // 役職が床を調べる地図。床の上と分かっている点 = 湧く所・ベント・はしごの乗り口・木戸の前
    private static void BuildGround(ShipStatus ship)
    {
        var floors = new List<Vector2> { _spawn };
        foreach (var v in ship.AllVents) if (v) floors.Add(v.transform.position);
        foreach (var l in ship.Ladders) if (l) floors.Add(l.transform.position);
        SkyGates.Fronts(floors);
        Terrain.Ground.BuildSky(_root, floors);
    }

    internal static void Close()
    {
        SkyGates.Clear();
        SkyDoors.Clear();
        Terrain.Ground.ClearSky();
        SkyVents.Clear(); // 中にいる人を出してから、船ごと消す
        SkyGears.Clear(); // はしごの一覧に足した分を、はしごより先に戻す
        SkyLadders.Clear();
        SkyMeeting.Clear();
        SkyExile.Clear();
        SkyTasks.Clear();
        SkySabotage.Clear();
        SkyEcho.Clear();
        SkyDevices.Clear();
        SkyChart.Clear();
        SkyMap.Clear(_root);
        if (_root) UnityEngine.Object.Destroy(_root);
        _root = null;
        foreach (var go in Hidden) if (go) go.SetActive(true);
        Hidden.Clear();
        foreach (var tex in Arts) if (tex) UnityEngine.Object.Destroy(tex);
        Arts.Clear();
        foreach (var face in Faces) if (face) UnityEngine.Object.Destroy(face);
        Faces.Clear();
        Stairs.Clear();
        Seams.Clear();
        SkyWays.Clear();
        Lots.Clear();
        SkyBath.Clear();
        SkySound.Clear();
        SkyDark.Clear();
        Terraces.Clear();
        SkyOutside.Clear();
        _inside = _lastRoom = -1;
        _ship = null;
        _show = false;
    }

    private static void Read(Material mat, bool park)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MoreRolesPlus.Resources.Annex.athanasios.txt");
        if (s == null) { Plugin.Logger.LogError("[Athanasios] layout missing"); return; }
        using var r = new StreamReader(s);
        var walls = New("Walls", ShipLayer);
        var shade = New("Shade", ShadowLayer);
        var props = new Dictionary<string, Texture2D>();
        Texture2D goods = null;
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            if (_show && a[0] is not ("O" or "s" or "u" or "H" or "G" or "B" or "D" or "V" or "A" or "M" or "I" or "J")) continue; // 絵だけを使う
            switch (a[0])
            {
                case "O": _upper = F(a[1]); _lower = F(a[2]); _artH = F(a[4]); break;
                case "W": Edge(walls, a); break;
                case "S": Edge(shade, a); break;
                case "T": if (!park) Stairs.Add(new Stair { AlongX = a[1] == "x", At = F(a[2]), Lo = F(a[3]), Hi = F(a[4]) }); break;
                case "U": if (!park) Seams.Add(new Seam { X0 = F(a[1]), X1 = F(a[2]), From = F(a[3]), To = F(a[4]) }); break;
                case "E": if (!park) SkyLadders.Add(F(a[2]), F(a[3]), F(a[4]), F(a[5]), F(a[6])); break;
                case "P": if (!park) _spawn = FxMath.V2(F(a[1]), F(a[2])); break;
                case "b": if (!park) SkyMeeting.Set(F(a[1]), F(a[2]), F(a[3])); break;
                case "h": if (!park) { SkyMeeting.SetHome(F(a[1]), F(a[2]), F(a[3])); _spawn = FxMath.V2(F(a[1]), F(a[2]) + F(a[3])); } break;
                case "Z": Terraces.AddBand(_root, int.Parse(a[1], CultureInfo.InvariantCulture), F(a[2]), F(a[3]), F(a[4]), F(a[5]), F(a[6])); break;
                case "z": Terraces.AddStage(F(a[1]), F(a[2]), F(a[3]), F(a[4])); break;
                case "s": SkyBath.AddSpray(F(a[1]), F(a[2]), F(a[3])); break;
                case "p": if (park) _spawn = FxMath.V2(F(a[1]), F(a[2])); break;
                case "F": SkySound.AddFloor(_root, a[1], int.Parse(a[2], CultureInfo.InvariantCulture), a[3] == "e", F(a[4]), F(a[5]), F(a[6]), F(a[7])); break;
                case "Y": SkySound.AddRoom(a[1] == "c", F(a[2]), F(a[3]), F(a[4]), F(a[5])); break;
                case "Q": SkySound.AddSpot(a[1], F(a[2]), F(a[3]), F(a[4])); break;
                case "q": SkySound.AddCall(a[1], int.Parse(a[2], CultureInfo.InvariantCulture), F(a[3]), F(a[4]), F(a[5]), F(a[6]), F(a[7]), F(a[8])); break;
                case "K": if (park) { Edge(walls, a); Edge(shade, a); } break;
                case "N":
                    var lot = At(int.Parse(a[1], CultureInfo.InvariantCulture));
                    if (!lot.Inner) { lot.Inner = New("Rooms" + a[1], ShadowLayer); lot.Inner.SetActive(false); }
                    Edge(lot.Inner, a, 2);
                    break;
                case "H": if (!park || a[13] == "P") Roof(a, props.GetValueOrDefault(a[13]), mat); break;
                case "G": if (!park || a[1].StartsWith("ath_P", System.StringComparison.Ordinal)) Sheet(a[1], F(a[2]), F(a[3]), F(a[4]), FloorZ - 0.005f, mat); break;
                case "B": SkyBath.AddTub(a[1] == "e", F(a[2]), F(a[3]), F(a[4]), F(a[5])); break;
                case "D":
                    if (a[1] == "a") SkyBath.AddArc(F(a[2]), F(a[3]), F(a[4]), F(a[5]), F(a[6]));
                    else SkyBath.AddDry(F(a[2]), F(a[3]), F(a[4]), F(a[5]));
                    break;
                case "V": if (!park || a[2] == "P") SkyVents.Add(int.Parse(a[1], CultureInfo.InvariantCulture), a[3], F(a[4]), F(a[5]), int.Parse(a[6], CultureInfo.InvariantCulture), int.Parse(a[7], CultureInfo.InvariantCulture)); break;
                case "k": SkyDark.AddMap(_root, a[1], F(a[2]), F(a[3]), F(a[4]), F(a[5])); break;
                case "i": if (!park || F(a[1]) > SpaX && F(a[2]) > 10f) SkyDark.AddLamp(F(a[1]), F(a[2]), mat); break;
                case "w": SkyDark.AddWindow(F(a[1]), F(a[2]), F(a[3])); break;
                case "u": SkyBath.AddLeak(F(a[1]), F(a[2])); break;
                case "A": if (!park || a[1] != "ath_yuU0" && a[1][4] != 'L') SkyBath.AddReel(SkyOutside.For(a[1][4] == 'L' ? "L" : "U"), a, F, mat); break;
                case "M":
                    if (park && a[1] != "P") break;
                    _ppu = F(a[2]);
                    var sheet = ButtonIcons.Decode("MapArt", "ath_props_" + a[1], _ppu, FxMath.V2(0f, 0f), pack: true);
                    props[a[1]] = sheet ? Keep(sheet) : null;
                    break;
                case "I": Prop(a, props.GetValueOrDefault(a[1]), mat, _ppu, a[1]); break;
                case "J": // 細かい絵の品物 (おみやげ処)
                    if (park) break;
                    if (!goods)
                    {
                        var fine = ButtonIcons.Decode("MapArt", a[1], F(a[9]), FxMath.V2(0f, 0f), pack: true);
                        if (!fine) break;
                        goods = Keep(fine);
                    }
                    Prop(a, goods, mat, F(a[9]), "U");
                    break;
            }
        }
    }

    private static void PrepareArts()
    {
        var all = new List<string>();
        foreach (var (name, _, ext) in BigArts(false))
        {
            string res = ButtonIcons.Res("MapArt", name, ext);
            if (!ButtonIcons.IsWarm(res)) all.Add(res);
        }
        PackedArt.Start(all);
    }

    // 組み立てる時に読む大きな絵の一覧 (名前・1 単位の画素・拡張子)。SkyEntry が先に読む。bySize = 大きい順 (そうでなければ、組み立てる時に読む順)
    internal static List<(string Name, float Ppu, string Ext)> BigArts(bool bySize = true)
    {
        var list = new List<(string, float, string)>();
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MoreRolesPlus.Resources.Annex.athanasios.txt");
        if (s == null) return list;
        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line)
        {
            if (line.Length < 2 || line[1] != ' ' || line[0] is not ('G' or 'M' or 'A')) continue;
            var a = line.Split(' ');
            if (a[0] == "G") list.Add((a[1], F(a[2]), a[1].EndsWith("_a", System.StringComparison.Ordinal) ? "png" : "jpg"));
            else if (a[0] == "M") list.Add(("ath_props_" + a[1], F(a[2]), "png"));
            else list.Add((a[1], F(a[8]), "png"));
        }
        if (!bySize) return list;
        // 大きい物から (数えの間に終わらなくても、残るのは小さい物だけになる)
        var asm = Assembly.GetExecutingAssembly();
        var size = new Dictionary<string, long>();
        foreach (var (name, _, ext) in list)
        {
            using var file = asm.GetManifestResourceStream($"MoreRolesPlus.Resources.MapArt.{name}.{ext}");
            size[name] = file != null ? file.Length : 0;
        }
        list.RemoveAll(q => size[q.Item1] == 0);
        list.Sort((p, q) => size[q.Item1].CompareTo(size[p.Item1]));
        return list;
    }

    internal static Texture2D Keep(Sprite s)
    {
        var tex = s.texture;
        Arts.Add(tex);
        Faces.Add(s);
        return tex;
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    private static GameObject New(string name, int layer)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(_root.transform, false);
        return go;
    }

    private static void Edge(GameObject go, string[] a, int from = 1)
    {
        var pts = new Vector2[(a.Length - from) / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = FxMath.V2(F(a[from + i * 2]), F(a[from + 1 + i * 2]));
        go.AddComponent<EdgeCollider2D>().points = pts;
    }

    private static Lot At(int i)
    {
        while (Lots.Count <= i) Lots.Add(new Lot());
        return Lots[i];
    }

    private static void Roof(string[] a, Texture2D tex, Material mat)
    {
        var l = At(int.Parse(a[1], CultureInfo.InvariantCulture));
        l.X0 = F(a[9]); l.Y0 = F(a[10]); l.X1 = F(a[11]); l.Y1 = F(a[12]);
        l.Airy = a[14] == "1";
        if (!l.Airy && !_show)
        {
            var far = New("Far" + a[1], ShadowLayer);
            l.Far[0] = Side(far, l.X0, l.Y0, l.X0, l.Y1);
            l.Far[1] = Side(far, l.X1, l.Y0, l.X1, l.Y1);
            l.Far[2] = Side(far, l.X0, l.Y0, l.X1, l.Y0);
            l.Far[3] = Side(far, l.X0, l.Y1, l.X1, l.Y1);
        }
        if (!tex) return;
        l.RoofX = F(a[6]); l.RoofY = F(a[7]); l.RoofZ = (F(a[8]) + BodyLift) / 1000f;
        var go = New("Roof" + a[1], ShipLayer);
        go.transform.SetParent(SkyOutside.For(a[13]).transform, false);
        l.Roof = go.transform;
        l.Roof.localPosition = FxMath.V3(l.RoofX, l.RoofY, l.RoofZ);
        l.Art = go.AddComponent<SpriteRenderer>();
        l.Art.sprite = Sprite.Create(tex, new Rect(F(a[2]), F(a[3]), F(a[4]), F(a[5])), FxMath.V2(0.5f, 0f), _ppu);
        if (mat) l.Art.sharedMaterial = mat;
    }

    private static EdgeCollider2D Side(GameObject go, float x0, float y0, float x1, float y1)
    {
        var e = go.AddComponent<EdgeCollider2D>();
        e.points = new Vector2[] { new(x0, y0), new(x1, y1) };
        e.enabled = false;
        return e;
    }

    // 自分のいる所で、開ける屋根と効かせる影の線を選ぶ
    private static void Houses(float x, float y, float dt)
    {
        int now = -1;
        for (int i = 0; i < Lots.Count; i++)
        {
            var l = Lots[i];
            float into = l.Airy ? 0f : _inside == i ? DoorOut : DoorIn;
            if (x > l.X0 && x < l.X1 && y > l.Y0 + into && y < l.Y1) { now = i; break; }
        }
        _inside = now;
        if (now >= 0 && !Lots[now].Airy) _lastRoom = now;
        if (!_show && _lastRoom >= 0 && _lastRoom < Lots.Count) { var r = Lots[_lastRoom]; SkyDark.Room(r.X0, r.Y0, r.X1, r.Y1, 1f - r.Shown); } // 出た後も、屋根が閉じきるまでは中の灯りを残す
        float step = dt / RoofSec;
        for (int i = 0; i < Lots.Count; i++)
        {
            var l = Lots[i];
            bool open = i == now;
            int sides = open ? 16 : (x > l.X0 ? 1 : 0) | (x < l.X1 ? 2 : 0) | (y > l.Y0 ? 4 : 0) | (y < l.Y1 ? 8 : 0);
            if (sides != l.Sides)
            {
                if (l.Inner && open != (l.Sides == 16)) l.Inner.SetActive(open);
                l.Sides = sides;
                for (int k = 0; k < 4; k++) if (l.Far[k]) l.Far[k].enabled = !open && (sides & (1 << k)) != 0;
            }
            float to = open ? 0f : 1f;
            if (l.Shown == to || !l.Art) continue;
            l.Shown = open ? (l.Shown > step ? l.Shown - step : 0f) : (l.Shown + step < 1f ? l.Shown + step : 1f);
            float s = l.Shown * l.Shown * (3f - 2f * l.Shown);
            l.Art.enabled = s > 0f;
            l.Art.color = new Color(1f, 1f, 1f, s);
            l.Roof.localPosition = FxMath.V3(l.RoofX, l.RoofY + (1f - s) * RoofLift, l.RoofZ);
        }
    }

    private static float _ppu = 64f;

    // 床の絵 1 枚 (左下の角が x, y)。名前の終わりが _a の物は、空の見える所が透けている
    private static void Sheet(string name, float ppu, float x, float y, float z, Material mat)
    {
        var sp = ButtonIcons.Decode("MapArt", name, ppu, FxMath.V2(0f, 0f), name.EndsWith("_a", System.StringComparison.Ordinal) ? "png" : "jpg", true);
        if (!sp) return;
        Keep(sp);
        var go = New(name, ShipLayer);
        go.transform.SetParent(SkyOutside.For(name).transform, false);
        go.transform.position = FxMath.V3(x, y, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        if (mat) sr.sharedMaterial = mat;
        Floors.Add((sp.texture, ppu, x, y));
    }

    private static readonly List<(Texture2D Tex, float Ppu, float X, float Y)> Floors = new(); // 組み立てている間だけ使う

    // 床の絵のうち、その範囲と重なる分 (x0, y0 = 切り出した絵の左下の角)。物の手前に重ねて、床や天井の陰に隠れたように見せる
    private static Sprite Floor(ref float x0, ref float y0, float x1, float y1)
    {
        foreach (var f in Floors)
        {
            float l = Mathf.Max(0f, Mathf.Round((x0 - f.X) * f.Ppu)), b = Mathf.Max(0f, Mathf.Round((y0 - f.Y) * f.Ppu));
            float r = Mathf.Min(f.Tex.width, Mathf.Round((x1 - f.X) * f.Ppu)), t = Mathf.Min(f.Tex.height, Mathf.Round((y1 - f.Y) * f.Ppu));
            if (r - l < 4f || t - b < 4f) continue; // 隣の絵とは 2 画素だけ重なっている
            x0 = f.X + l / f.Ppu;
            y0 = f.Y + b / f.Ppu;
            return Sprite.Create(f.Tex, new Rect(l, b, r - l, t - b), FxMath.V2(0f, 0f), f.Ppu, 0, SpriteMeshType.FullRect);
        }
        return null;
    }

    // 立っている物。足元の y で人との前後が決まる
    private static void Prop(string[] a, Texture2D tex, Material mat, float ppu, string deck)
    {
        if (!tex) return;
        var sp = Sprite.Create(tex, new Rect(F(a[2]), F(a[3]), F(a[4]), F(a[5])), FxMath.V2(0.5f, 0f), ppu);
        var go = New("Prop", ShipLayer);
        go.transform.SetParent(SkyOutside.For(deck).transform, false);
        go.transform.position = FxMath.V3(F(a[6]), F(a[7]), (F(a[8]) + BodyLift) / 1000f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        if (mat) sr.sharedMaterial = mat;
        if (_show) return;
        SkyDevices.Seen(sr, F(a[6]), F(a[8]));
        SkyTasks.Seen(sr, F(a[6]), F(a[8]));
        SkySabotage.Seen(sr, F(a[6]), F(a[8]));
    }

    // FixedUpdate
    internal static void Tick()
    {
        bool on = On;
        Terrain.Ground.OnSky(on);
        if (!on)
        {
            if (_show && _root) return; // 絵だけの船は、開いた側 (リプレイ) が動かして片付ける
            // 演出で船を一時的に替えている間は、元の船と一緒に待つ (戻ったらそのまま続ける)
            if (Flight.ShipSwap.Active && _ship && _root)
            {
                if (_root.activeSelf) _root.SetActive(false);
                SkyEcho.Forget();
                return;
            }
            if (_root is not null) Close(); // 試合が終わって先に消えた時も、残した物を片付ける
            return;
        }
        if (!_root.activeSelf) _root.SetActive(true);
        SkyClock.Tick();
        Walk();
        SkyOutside.Tick();
    }

    private static void Walk()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || Teleport.Pending) return;
        var foot = lp.GetTruePosition();
        bool climbing = SkyLadders.Eye(ref foot);
        var body = foot;
        var other = Watched(lp, ref foot); // ここから foot は、画面が追っている物の足元
        Houses(foot.x, foot.y, Time.fixedDeltaTime);
        SkyBath.Tick(foot.x, foot.y);
        Terraces.Tick(foot.x, foot.y, _mat);
        SkyGears.Tick(foot.x, foot.y);
        SkyVents.Tick();
        SkyEcho.Tick();
        bool up = foot.y > (_upper + _lower + _artH) * 0.5f;
        SkyDark.Tick(_inside >= 0 && !Lots[_inside].Airy, up);
        SkySound.Tick(_inside >= 0 && !Lots[_inside].Airy, !up, up && foot.x > SpaX && (foot.y > SpaY || foot.x > SpaX2));
        float dy;
        if (!climbing && Crossing(body, out dy)) { Shift(0f, dy); Crossings++; }
        if (other && other.GetComponent<Roles.Crew.DroneTarget>() && Crossing(foot, out dy))
        {
            var q = other.position;
            other.position = FxMath.V3(q.x, q.y + dy, q.z); // 操縦しているドローンも階段を越える (次の回で画面も移る)
        }
    }

    // ホストが動かすボットが階段の線を越えた時、向こうの階へ移す (本物の人は本人の端末が Walk で移す)
    internal static void Carry(PlayerControl pc)
    {
        // 掴まれている・運ばれている・時が戻っている間は、位置を書く側が別にいる (ここでも移すと送り合いになる)
        byte id = pc.PlayerId;
        if (Roles.TimeRewind.Playing || Roles.Impostor.RocketLauncher.Held.Contains(id) || Roles.Rescue.Carried(id)) return;
        if (pc.onLadder || pc.inMovingPlat || pc.Data == null || pc.Data.IsDead || !Crossing(pc.GetTruePosition(), out float dy)) return;
        Dev.Dummy.StopWalk(pc); // 歩きの行き先は元の階にある
        var p = pc.transform.position;
        pc.NetTransform.RpcSnapTo(FxMath.V2(p.x, p.y + dy));
    }

    private const float DroneFoot = 0.2f; // ドローンの当たりの円の中心 (Ubiquitous)。上り下りのどちらでも、奥の壁に止められる前に線へ届く

    // 画面が自分以外を追っている時 (遠隔操作・ドローン・死んだ後の観戦) の、追っている物とその足元。自分を追っていれば null
    private static Transform Watched(PlayerControl lp, ref Vector2 foot)
    {
        var hud = Vanilla.Hud;
        var cam = hud ? hud.PlayerCam : null;
        var target = cam ? cam.Target : null;
        if (!target || target.Pointer == lp.Pointer) return null;
        var tr = target.transform;
        var pc = target.TryCast<PlayerControl>();
        Vector3 at = tr.position;
        foot = pc ? pc.GetTruePosition() : FxMath.V2(at.x, at.y - DroneFoot);
        var c = cam.centerPosition;
        if (SkyOutside.Apart(c.y, at.y)) MoveCamera(at.x - c.x, at.y - c.y); // 別の階へ移った: 階の間の何も無い所を通らせない
        return tr;
    }

    // その足元が階のつなぎ目の線を越えたか。dy = 向こう側の階へずらす量
    private static bool Crossing(Vector2 foot, out float dy)
    {
        dy = 0f;
        bool up = foot.y > (_upper + _lower + _artH) * 0.5f;
        foreach (var s in Seams)
        {
            if (foot.x < s.X0 - 0.1f || foot.x > s.X1 + 0.1f) continue;
            float into = foot.y - s.From, back = s.To - foot.y;
            bool enter = into > 0f && into < 1f;
            if (!enter && !(back > 0f && back < 1f)) continue;
            dy = enter ? s.To - s.From : s.From - s.To;
            return true;
        }
        float x = foot.x, y = foot.y - (up ? _upper : _lower);
        foreach (var s in Stairs)
        {
            float across = s.AlongX ? y : x, along = s.AlongX ? x : y;
            if (across < s.Lo - 0.1f || across > s.Hi + 0.1f) continue;
            float d = s.AlongX ? s.At - along : along - s.At; // 正 = 下の階の側
            if (!(up ? d > 0f && d < 1f : d < 0f && d > -1f)) continue;
            dy = up ? _lower - _upper : _upper - _lower;
            return true;
        }
        return false;
    }

    // 別のカメラでその点を撮る間だけ、上の屋根を消す (on = 撮る前・偽 = 撮った後)
    internal static void Uncover(Vector2 at, bool on)
    {
        foreach (var l in Lots)
            if (l.Art && at.x > l.X0 && at.x < l.X1 && at.y > l.Y0 && at.y < l.Y1) l.Art.enabled = !on && l.Shown > 0f;
    }

    // 自分の足元をその点へ (体とカメラを一緒に動かす)
    internal static void Place(Vector2 foot)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        var now = lp.GetTruePosition();
        Shift(foot.x - now.x, foot.y - now.y);
    }

    // 体とカメラを同じだけずらす (歩きは止まらず、画面も切り替わらない)
    private static void Shift(float dx, float dy)
    {
        var p = PlayerControl.LocalPlayer.transform.position;
        Teleport.Self(FxMath.V2(p.x + dx, p.y + dy));
        if (!SkyOutside.Apart(p.y, p.y + dy)) MoveCamera(dx, dy); // 別の階なら Teleport が移す
    }

    // 自分が飛んだ時 (Teleport)。別の階へ出たら、カメラも同じだけ移す (追いかけさせると、階の間の何も無い所が映る)
    internal static void CameraAlong(Vector3 from, Vector2 to)
    {
        if (SkyOutside.Apart(from.y, to.y)) MoveCamera(to.x - from.x, to.y - from.y);
    }

    internal static void MoveCamera(float dx, float dy)
    {
        var hud = Vanilla.Hud;
        if (!hud || !hud.PlayerCam) return;
        var cam = hud.PlayerCam;
        var c = cam.centerPosition;
        cam.centerPosition = FxMath.V2(c.x + dx, c.y + dy);
        var t = cam.transform;
        var q = t.position;
        t.position = FxMath.V3(q.x + dx, q.y + dy, q.z);
        if (On) SkyOutside.Tick(); // 移った先の階の絵をすぐ出す (次の物理の刻みまで待つと、1〜2 コマ床が真っ黒になる)
    }

    internal static string Describe() => $"on={On} {SkyExile.Describe()} inside={_inside} lots={Lots.Count} stairs={Stairs.Count} seams={Seams.Count} crossings={Crossings} hidden={Hidden.Count} arts={Arts.Count} {SkySound.Describe()} {SkyVents.Describe()} {SkyDevices.Describe()} {SkyLadders.Describe()} {SkyGears.Describe()} {SkyOutside.Describe()} {SkyDark.Describe()} {SkyGates.Describe()} {SkyTasks.Describe()} {Terrain.Ground.Describe()} spawn={_spawn.x:0.0},{_spawn.y:0.0}";
}
