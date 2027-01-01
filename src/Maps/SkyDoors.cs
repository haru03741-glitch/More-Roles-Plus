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

// 飛行船アサナシオス号の扉のサボタージュ。上の階は襖、下の階は上から落ちる鉄の隔壁。
//   - 仕組みと通信は元の船の自動で開く扉 (AutoOpenDoor・10 秒で開く・部屋ごとに 30 秒待つ) のまま。元の扉を 1 枚写して船の戸口に置き、ShipStatus.AllDoors を入れ替える。
//     どの扉が閉まっているかは本編の扉の同期が全員へ配る。番号は表の順なので、どの端末でも同じになる。
//   - 扉のある部屋は、木戸がどう閉じてもいつも開いている所だけ。元の船の部屋の名前を、扉の組の番号として借りる。
//   - 置き場と絵の行は Resources/Annex/ath_tobira.txt
internal static class SkyDoors
{
    private const string Res = "MoreRolesPlus.Resources.Annex.ath_tobira.txt";
    private const int ShipLayer = 9, ShadowLayer = 10, Frames = 8;
    private const float Ppu = 100f, BodyLift = 0.3636f, Tall = 1.05f, Thick = 0.16f;
    private const float ShutSec = 0.22f, OpenSec = 0.34f;

    private sealed class Leaf
    {
        public SystemTypes Room;
        public string Place;       // 地図の部屋の名前 (SkyMap)
        public char Deck;
        public float X0, X1, Y;
        public AutoOpenDoor Door;
        public IntPtr Id;
        public SpriteRenderer Face;
        public EdgeCollider2D Shade;
        public Sprite[] Art;
        public bool Shut;
        public int Shown, Side;    // Side = 影の線の置き方 (1 = 手前から見ている・2 = 奥から見ている)
        public float T;            // 0 開いている 〜 1 閉じた
    }

    private struct Strip { public string Kind; public int Y, W, H; public float Foot; }

    private static readonly List<Leaf> Leaves = new();
    private static readonly List<Strip> Strips = new();
    private static readonly List<Sprite> Made = new();
    private static ShipStatus _ship;
    private static Il2CppReferenceArray<OpenableDoor> _was;
    private static Sprite _sheet;
    private static int _moving; // 閉まっているか、動いている扉の数
    internal static int Closings; // 計器: 閉まった扉の数

    internal static bool On => _was != null && Athanasios.On;

    // 元の船の地形の地図が見る扉 (この船の扉は、元の船の床の上には無い)
    internal static Il2CppReferenceArray<OpenableDoor> Native(ShipStatus ship) => _was != null && _ship == ship ? _was : ship.AllDoors;

    // 地図の扉のボタンを置く部屋
    internal static string PlaceOf(SystemTypes room)
    {
        if (_was == null) return null;
        foreach (var l in Leaves) if (l.Room == room) return l.Place;
        return null;
    }

    internal static void Begin(GameObject root, ShipStatus ship, Material mat)
    {
        if (Leaves.Count == 0) Read();
        var doors = ship.AllDoors;
        AutoOpenDoor like = null;
        if (doors != null) foreach (var d in doors) if (d && (like = d.TryCast<AutoOpenDoor>()) != null) break;
        if (!like || Leaves.Count == 0) { Plugin.Logger.LogWarning("[SkyDoors] no door to copy"); return; }
        _sheet = ButtonIcons.Decode("MapArt", "ath_tobira", Ppu, FxMath.V2(0f, 0f), pack: true);
        var strips = new Dictionary<string, Sprite[]>();
        foreach (var s in Strips) strips[s.Kind] = Cut(s);
        var all = new Il2CppReferenceArray<OpenableDoor>((long)Leaves.Count);
        for (int i = 0; i < Leaves.Count; i++)
        {
            var l = Leaves[i];
            bool iron = l.Deck == 'L';
            float len = l.X1 - l.X0;
            string kind = iron ? "heki" : len > 2.4f ? "fusuma29" : len > 1.7f ? "fusuma18" : "fusuma14";
            float made = kind switch { "heki" => 1.56f, "fusuma29" => 2.94f, "fusuma18" => 1.82f, _ => 1.4f };
            l.Art = strips.GetValueOrDefault(kind);
            l.Door = Copy(root, like, l, i, iron);
            l.Id = l.Door.Pointer;
            all[i] = l.Door;
            var go = new GameObject("DoorFace") { layer = ShipLayer };
            go.transform.SetParent(SkyOutside.For(iron ? "L" : "U").transform, false);
            go.transform.position = FxMath.V3((l.X0 + l.X1) * 0.5f, l.Y, (l.Y + BodyLift) / 1000f);
            go.transform.localScale = FxMath.V3(len / made, 1f, 1f);
            l.Face = go.AddComponent<SpriteRenderer>();
            if (mat) l.Face.sharedMaterial = mat;
            l.Shut = false;
            l.T = 0f;
            l.Shown = 0;
        }
        _ship = ship;
        _was = doors;
        ship.AllDoors = all;
    }

    private static AutoOpenDoor Copy(GameObject root, AutoOpenDoor like, Leaf l, int id, bool iron)
    {
        var go = UnityEngine.Object.Instantiate(like.gameObject, root.transform);
        go.name = "SkyDoor" + id;
        go.layer = ShipLayer;
        go.transform.position = FxMath.V3((l.X0 + l.X1) * 0.5f, l.Y, (l.Y + BodyLift) / 1000f);
        go.transform.rotation = Quaternion.identity;
        go.transform.localScale = FxMath.V3(1f, 1f, 1f);
        foreach (var sr in go.GetComponentsInChildren<SpriteRenderer>(true)) sr.enabled = false;
        foreach (var c in go.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;
        var d = go.GetComponent<AutoOpenDoor>();
        d.Id = id;
        d.Room = l.Room;
        d.ClosedTimer = d.CooldownTimer = 0f;
        float half = (l.X1 - l.X0) * 0.5f;
        d.myCollider.size = FxMath.V2(half * 2f, Thick);
        d.myCollider.offset = FxMath.V2(0f, 0f);
        d.myCollider.isTrigger = true;
        d.myCollider.enabled = true;
        var shade = new GameObject("Shade") { layer = ShadowLayer };
        shade.transform.SetParent(go.transform, false);
        l.Shade = shade.AddComponent<EdgeCollider2D>();
        l.Side = 0;
        Aim(l, 1);
        l.Shade.enabled = false;
        d.shadowCollider = l.Shade;
        d.Open = true;
        string name = iron ? "ath_heki_" : "ath_fusuma_";
        if (PortSound.Get(name + "shime") is { } shut && shut) d.CloseSound = shut;
        if (PortSound.Get(name + "ake") is { } open && open) d.OpenSound = open;
        go.SetActive(true);
        return d;
    }

    // 影の線: 手前 (下) から見る人には戸の上の端、奥から見る人には足元に置く (戸の絵が影に入らず、どちらからも向こうが見えない)
    private static void Aim(Leaf l, int side)
    {
        if (l.Side == side) return;
        l.Side = side;
        float half = (l.X1 - l.X0) * 0.5f, up = side == 1 ? Tall : 0f;
        l.Shade.points = new Vector2[] { new(-half, up), new(half, up) };
    }

    private static Sprite[] Cut(in Strip s)
    {
        var all = new Sprite[Frames];
        if (!_sheet) return all;
        for (int i = 1; i < Frames; i++) // 0 = 壁の中に納まっていて、絵が無い
        {
            all[i] = Sprite.Create(_sheet.texture, new Rect(i * s.W, s.Y, s.W, s.H), FxMath.V2(0.5f, s.Foot * Ppu / s.H), Ppu, 0, SpriteMeshType.FullRect);
            Made.Add(all[i]);
        }
        return all;
    }

    // 本編の扉が開いた・閉まった後 (全員の端末)
    internal static void Changed(PlainDoor door)
    {
        if (_was == null) return;
        var p = door.Pointer;
        foreach (var l in Leaves)
        {
            if (l.Id != p) continue;
            bool shut = !door.Open;
            if (shut == l.Shut) return;
            l.Shut = shut;
            if (shut) Closings++;
            l.Shade.enabled = shut;
            _moving = 1;
            return;
        }
    }

    // FixedUpdate。閉まっている扉が無ければ何もしない
    internal static void Tick()
    {
        if (_moving == 0 || !On) return;
        var lp = PlayerControl.LocalPlayer;
        float eye = lp ? lp.GetTruePosition().y : 0f;
        int busy = 0;
        foreach (var l in Leaves)
        {
            float to = l.Shut ? 1f : 0f;
            if (l.Shut) Aim(l, eye < l.Y ? 1 : 2);
            else if (l.T == 0f) continue;
            busy++;
            if (l.T == to) continue;
            l.T = l.Shut ? FxMath.Min(1f, l.T + Time.fixedDeltaTime / ShutSec) : FxMath.Max(0f, l.T - Time.fixedDeltaTime / OpenSec);
            int f = (int)(l.T * (Frames - 1) + 0.5f);
            if (f == l.Shown || !l.Face || l.Art == null) continue;
            l.Shown = f;
            l.Face.sprite = l.Art[f];
        }
        _moving = busy;
    }

    // この船の扉の絵 (刀で斬られた時に割る)。この船の扉でなければ null
    internal static SpriteRenderer FaceOf(OpenableDoor door)
    {
        if (_was == null || !door) return null;
        var p = door.Pointer;
        foreach (var l in Leaves) if (l.Id == p) return l.Face;
        return null;
    }

    internal static void Clear()
    {
        if (_ship && _was != null) _ship.AllDoors = _was;
        foreach (var l in Leaves) { l.Door = null; l.Id = IntPtr.Zero; l.Face = null; l.Shade = null; l.Art = null; l.Shut = false; l.T = 0f; }
        foreach (var sp in Made) if (sp) UnityEngine.Object.Destroy(sp);
        Made.Clear();
        SkyMeeting.Drop(_sheet);
        _sheet = null;
        _was = null;
        _ship = null;
        _moving = 0;
    }

    private static void Read()
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Res);
        if (s == null) { Plugin.Logger.LogError("[SkyDoors] table missing"); return; }
        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            if (a[0] == "g" && Enum.TryParse(a[1], out SystemTypes room)) Leaves.Add(new Leaf { Room = room, Place = a[2], Deck = a[3][0], X0 = F(a[4]), Y = F(a[5]), X1 = F(a[6]) });
            else if (a[0] == "a") Strips.Add(new Strip { Kind = a[1], Y = I(a[2]), W = I(a[3]), H = I(a[4]), Foot = F(a[5]) });
        }
    }

    private static int I(string s) => int.Parse(s, CultureInfo.InvariantCulture);
    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder($"doors on={On} n={Leaves.Count} closings={Closings} moving={_moving}");
        foreach (var l in Leaves)
            if (l.Door) sb.Append($"\n{l.Door.Id} {l.Room}/{l.Place} ({(l.X0 + l.X1) * 0.5f:0.00},{l.Y:0.00}) open={(l.Door.Open ? 1 : 0)} trig={(l.Door.myCollider.isTrigger ? 1 : 0)} size={l.Door.myCollider.size.x:0.00}x{l.Door.myCollider.size.y:0.00} shade={(l.Shade.enabled ? 1 : 0)} t={l.T:0.0} frame={l.Shown} closed={l.Door.ClosedTimer:0.0} cool={l.Door.CooldownTimer:0.0}");
        return sb.ToString();
    }
}

[HarmonyPatch(typeof(PlainDoor), nameof(PlainDoor.SetDoorway))]
internal static class SkyDoorsChangedPatch
{
    public static void Postfix(PlainDoor __instance) => SkyDoors.Changed(__instance);
}
