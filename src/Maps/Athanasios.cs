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
//   - 当たり判定・影の線・絵の置き場は Resources/Annex/athanasios.txt (1 行 1 つ) から読む。
internal static class Athanasios
{
    private const int ShipLayer = 9, ShadowLayer = 10;
    private const float FloorZ = 5f, BodyLift = 0.3636f;

    private struct Stair { public bool AlongX; public float At, Lo, Hi; }

    private static readonly List<Stair> Stairs = new();
    private static readonly List<GameObject> Hidden = new();
    private static GameObject _root;
    private static ShipStatus _ship;
    private static float _upper, _lower, _artX, _artH;
    private static Vector2 _spawn;
    internal static int Crossings; // 計器: 自分が階を移った回数

    internal static bool On => _root && _ship && ShipStatus.Instance == _ship;

    internal static bool Open()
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
        _root = new GameObject("MrpAthanasios");
        Read(mat);
        Place(_spawn);
        return true;
    }

    internal static void Close()
    {
        if (_root) UnityEngine.Object.Destroy(_root);
        _root = null;
        foreach (var go in Hidden) if (go) go.SetActive(true);
        Hidden.Clear();
        Stairs.Clear();
        _ship = null;
    }

    private static void Read(Material mat)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MoreRolesPlus.Resources.Annex.athanasios.txt");
        if (s == null) { Plugin.Logger.LogError("[Athanasios] layout missing"); return; }
        using var r = new StreamReader(s);
        var walls = New("Walls", ShipLayer);
        var shade = New("Shade", ShadowLayer);
        Texture2D propsU = null, propsL = null;
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            switch (a[0])
            {
                case "O": _upper = F(a[1]); _lower = F(a[2]); _artX = F(a[3]); _artH = F(a[4]); break;
                case "W": Edge(walls, a); break;
                case "S": Edge(shade, a); break;
                case "T": Stairs.Add(new Stair { AlongX = a[1] == "x", At = F(a[2]), Lo = F(a[3]), Hi = F(a[4]) }); break;
                case "R": if (a[1] == "大ホール") _spawn = FxMath.V2(F(a[2]) + 17f, F(a[3]) + 1.6f); break;
                case "M":
                    Floor(a[1], float.Parse(a[2], CultureInfo.InvariantCulture), mat);
                    var sheet = ButtonIcons.Decode("MapArt", "ath_props_" + a[1], F(a[2]), FxMath.V2(0f, 0f));
                    if (a[1] == "U") propsU = sheet ? sheet.texture : null; else propsL = sheet ? sheet.texture : null;
                    break;
                case "I": Prop(a, a[1] == "U" ? propsU : propsL, mat); break;
            }
        }
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    private static GameObject New(string name, int layer)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(_root.transform, false);
        return go;
    }

    private static void Edge(GameObject go, string[] a)
    {
        var pts = new Vector2[(a.Length - 1) / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = FxMath.V2(F(a[1 + i * 2]), F(a[2 + i * 2]));
        go.AddComponent<EdgeCollider2D>().points = pts;
    }

    private static float _ppu = 64f;

    private static void Floor(string deck, float ppu, Material mat)
    {
        _ppu = ppu;
        var sp = ButtonIcons.Decode("MapArt", "ath_" + deck, ppu, FxMath.V2(0f, 0f), "jpg");
        if (!sp) return;
        var go = New("Floor" + deck, ShipLayer);
        go.transform.position = FxMath.V3(_artX, deck == "U" ? _upper : _lower, FloorZ);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        if (mat) sr.sharedMaterial = mat;
    }

    // 立っている物。足元の y で人との前後が決まる
    private static void Prop(string[] a, Texture2D tex, Material mat)
    {
        if (!tex) return;
        var sp = Sprite.Create(tex, new Rect(F(a[2]), F(a[3]), F(a[4]), F(a[5])), FxMath.V2(0.5f, 0f), _ppu);
        var go = New("Prop", ShipLayer);
        go.transform.position = FxMath.V3(F(a[6]), F(a[7]), (F(a[8]) + BodyLift) / 1000f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        if (mat) sr.sharedMaterial = mat;
    }

    // FixedUpdate
    internal static void Tick()
    {
        if (!_root) return;
        if (!On) { Close(); return; }
        var lp = PlayerControl.LocalPlayer;
        if (!lp || Teleport.Pending) return;
        var foot = lp.GetTruePosition();
        bool up = foot.y > (_upper + _lower + _artH) * 0.5f;
        float x = foot.x, y = foot.y - (up ? _upper : _lower);
        foreach (var s in Stairs)
        {
            float across = s.AlongX ? y : x, along = s.AlongX ? x : y;
            if (across < s.Lo - 0.1f || across > s.Hi + 0.1f) continue;
            float d = s.AlongX ? s.At - along : along - s.At; // 正 = 下の階の側
            if (up ? d > 0f && d < 1f : d < 0f && d > -1f)
            {
                Shift(0f, up ? _lower - _upper : _upper - _lower);
                Crossings++;
                return;
            }
        }
    }

    private static void Place(Vector2 foot)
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
        var hud = Vanilla.Hud;
        if (!hud || !hud.PlayerCam) return;
        var cam = hud.PlayerCam;
        var c = cam.centerPosition;
        cam.centerPosition = FxMath.V2(c.x + dx, c.y + dy);
        var t = cam.transform;
        var q = t.position;
        t.position = FxMath.V3(q.x + dx, q.y + dy, q.z);
    }

    internal static string Describe() => $"on={On} stairs={Stairs.Count} crossings={Crossings} hidden={Hidden.Count} spawn={_spawn.x:0.0},{_spawn.y:0.0}";
}
