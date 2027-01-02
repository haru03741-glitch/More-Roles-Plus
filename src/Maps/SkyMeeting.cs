using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の会議。緊急ボタンの代わりに半鐘を 5 か所へ置き (どこで鳴らしても同じ会議)、
// 試合の始めと会議の後に人が並ぶ所を、どの通りも見渡せる櫓広場へ移す (覚える起点を 1 つにする)。
// 本編の緊急ボタンの台と同じ部品なので、残り回数・サボタージュ中は押せない決まり・機器の設定は元の船と同じに働く。
// 鐘の窓と会議の知らせの絵と音は SkyBell
internal static class SkyMeeting
{
    // X, Y = 台の足元の手前の真ん中 (ゲームの中の位置)
    private readonly struct Bell
    {
        internal readonly string Name;
        internal readonly float X, Y;
        internal readonly bool Table, Park;
        internal Bell(string name, float x, float y, bool table = false, bool park = false) { Name = name; X = x; Y = y; Table = table; Park = park; }
    }

    // 閉じた区画があっても、大広間・櫓広場・機関室の 3 つはどの人数の試合でも残る
    private static readonly Bell[] Spots =
    {
        new("Hall", -15.7f, 41.5f, table: true),
        new("Plaza", -3.9f, 25.62f),
        new("Engine", 2.6f, -19.5f),
        new("Spa", 34.9f, 23.72f, park: true),
        new("Lobby", 30.9f, -13.75f),
    };

    // 半鐘の台の足元 (大広間の円卓は除く)。船内モニターを隣に立てる
    internal static IEnumerable<(string Name, float X, float Y)> Stands() { foreach (var b in Spots) if (!b.Table) yield return (b.Name, b.X, b.Y); }

    private const float TableReach = 2.1f; // 円卓の横 (真ん中から 1.6) や斜め前に立っても届く
    private const float Reach = 1.25f;
    private const float HalfW = 0.56f, Depth = 0.24f; // 台の足元 (人が通れない所)
    private const float ArtPpu = 100f, StandFoot = 0.12f / 2.1f, TableFoot = 0.14f / 1.24f; // 絵の下の端から足元までの割合
    private const float BodyLift = 0.3636f;

    private static readonly List<Sprite> Art = new();
    private static ShipStatus _ship;
    private static bool _moved;
    private static Vector2 _initial, _meeting, _meeting2;
    private static float _radius, _x, _y, _ring, _homeX, _homeY, _homeRing;
    private static int _bells;

    // b <円卓の真ん中の x> <y> <人が並ぶ輪の半径>
    internal static void Set(float x, float y, float ring) { _x = x; _y = y; _ring = ring; }

    // h <試合の始めと会議の後に人が並ぶ輪の真ん中の x> <y> <半径>
    internal static void SetHome(float x, float y, float ring) { _homeX = x; _homeY = y; _homeRing = ring; }

    // 今の船の緊急ボタンが半鐘か
    internal static bool On => _bells > 0 && Athanasios.On;

    internal static void Begin(GameObject root, ShipStatus ship)
    {
        bool park = _ring <= 0f; // 温泉だけの時は、大広間が無い
        _ship = ship;
        if (!park)
        {
            _moved = true;
            _initial = ship.InitialSpawnCenter;
            _meeting = ship.MeetingSpawnCenter;
            _meeting2 = ship.MeetingSpawnCenter2;
            _radius = ship.SpawnRadius;
            ship.InitialSpawnCenter = ship.MeetingSpawnCenter = ship.MeetingSpawnCenter2 = FxMath.V2(_homeX, _homeY);
            ship.SpawnRadius = _homeRing;
        }

        SystemConsole src = null;
        foreach (var c in ship.GetComponentsInChildren<SystemConsole>(true))
            if (c && c.MinigamePrefab && c.MinigamePrefab.TryCast<EmergencyMinigame>()) { src = c; break; }
        if (!src) { Plugin.Logger.LogWarning("[SkyMeeting] no emergency console"); return; }
        var stand = Load("ath_kane_dai", StandFoot);
        var small = park ? null : Load("ath_kane_taku", TableFoot);
        var shade = Load("ath_kane_kage", 0.5f);
        foreach (var b in Spots)
            if (!park || b.Park) Put(root, src, b, b.Table ? small : stand, b.Table ? null : shade);
        SkyBell.Load(root, ship);
    }

    private static Sprite Load(string name, float foot)
    {
        var sp = ButtonIcons.Decode("MapArt", name, ArtPpu, FxMath.V2(0.5f, foot));
        if (sp) Art.Add(sp);
        return sp;
    }

    private static void Put(GameObject root, SystemConsole src, in Bell b, Sprite art, Sprite shade)
    {
        var go = new GameObject("SkyBell" + b.Name) { layer = src.gameObject.layer };
        go.transform.SetParent(root.transform, false);
        // 円卓の鐘は、卓 (足元が 0.9 手前) に載っているので、卓のすぐ手前に描く
        float sort = b.Table ? b.Y - 0.95f : b.Y;
        go.transform.position = FxMath.V3(b.X, b.Y, (sort + BodyLift) / 1000f);
        var hit = go.AddComponent<CircleCollider2D>();
        hit.isTrigger = true;
        hit.radius = 0.5f;
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = art;
        if (src.Image && src.Image.sharedMaterial) sr.sharedMaterial = src.Image.sharedMaterial; // そばへ寄ると縁が光る材質
        var con = go.AddComponent<SystemConsole>();
        con.Image = sr;
        con.useIcon = src.useIcon;
        con.usableDistance = b.Table ? TableReach : Reach;
        con.MinigamePrefab = src.MinigamePrefab;
        _bells++;
        if (b.Table) return; // 円卓の当たりは間取りが持つ
        var dark = new GameObject("SkyBellShade") { layer = go.layer };
        dark.transform.SetParent(root.transform, false);
        dark.transform.position = FxMath.V3(b.X, b.Y + 0.1f, Athanasios.FrontZ);
        dark.AddComponent<SpriteRenderer>().sprite = shade;
        var foot = new GameObject("SkyBellFoot") { layer = root.layer };
        foot.transform.SetParent(go.transform, false);
        // 鐘の位置 (使えるかを測る点) は線の外に残す。線の中に入れると、間に壁がある扱いになって使えない
        const float lo = 0.03f;
        foot.AddComponent<EdgeCollider2D>().points = new Vector2[] { new(-HalfW, lo), new(HalfW, lo), new(HalfW, lo + Depth), new(-HalfW, lo + Depth), new(-HalfW, lo) };
    }

    internal static void Clear()
    {
        if (_ship && _moved)
        {
            _ship.InitialSpawnCenter = _initial;
            _ship.MeetingSpawnCenter = _meeting;
            _ship.MeetingSpawnCenter2 = _meeting2;
            _ship.SpawnRadius = _radius;
        }
        _moved = false;
        _ship = null;
        _ring = 0f;
        _bells = 0;
        foreach (var sp in Art) Drop(sp);
        Art.Clear();
        SkyBell.Clear();
    }

    internal static void Drop(Sprite sp)
    {
        if (!sp) return;
        if (sp.texture) Object.Destroy(sp.texture);
        Object.Destroy(sp);
    }

    internal static string Describe() => $"bells={_bells} {SkyBell.Describe()}";
}
