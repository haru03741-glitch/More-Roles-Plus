using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// マップの外に足した空間 (格納庫・葬儀場) を、本編の部屋と同じに名前のある場所として扱う。
//   - 画面の下に出る部屋の名前・観戦の札・本編が人のいる部屋の名前を引く所に、足した場所の名前が出る。
//   - Counted の場所はアドミンの人数にも数える (地図の側に人数の置き場がある時だけ)。
// 本編の部屋の一覧 (AllRooms) には足さない: 水や火の計算と、行き先の部屋をくじで選ぶ役職までマップの外を部屋に数えてしまう
internal static class AnnexPlaces
{
    // 本編の部屋の番号と重ならない番号
    internal const SystemTypes None = SystemTypes.Hallway, Hangar = (SystemTypes)200, Hall = (SystemTypes)201, Entry = (SystemTypes)202;

    private sealed class Place
    {
        public PlainShipRoom Room;
        public Rect[] Areas;
        public ShipStatus Counted;
    }
    private static readonly List<Place> Open = new();

    internal static string NameOf(SystemTypes id) => id switch
    {
        Hangar => new Text("Place.Hangar"),
        Hall => new Text("Place.Hall"),
        Entry => new Text("Place.Entry"),
        _ => Maps.SkyMap.NameOf(id),
    };

    // areas = 場所の範囲 (世界の座標・1 つ目が人数を数える範囲)。root が消えると一緒に消える
    internal static void Add(SystemTypes id, Transform root, bool counted, params Rect[] areas)
    {
        var go = FxRoot.New("MrpPlace", 0, root);
        var c = areas[0].center;
        go.transform.position = FxMath.V3(c.x, c.y, 0f);
        var box = go.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        box.size = areas[0].size;
        var room = go.AddComponent<PlainShipRoom>();
        room.RoomId = id;
        room.roomArea = box;
        var place = new Place { Room = room, Areas = areas };
        var ship = ShipStatus.Instance;
        if (counted && ship && ship.FastRooms != null)
        {
            ship.FastRooms[id] = room;
            place.Counted = ship;
        }
        Open.Add(place);
    }

    // 役職がくじで選ぶ行き先の部屋。飛行船では元の船の部屋が隠れているので、飛行船の部屋のうち今開いている物から選ぶ
    internal static List<PlainShipRoom> Lottery()
    {
        var list = new List<PlainShipRoom>();
        if (Maps.Athanasios.On)
        {
            foreach (var p in Open)
                if (p.Counted && p.Room && !Closed(p.Room)) list.Add(p.Room);
            return list;
        }
        var ship = ShipStatus.Instance;
        if (!ship) return list;
        foreach (var r in ship.AllRooms)
            if (r && r.roomArea && r.RoomId != SystemTypes.Ventilation && r.RoomId != SystemTypes.Hallway) list.Add(r);
        return list;
    }

    // 木戸の向こうの部屋か
    internal static bool Closed(PlainShipRoom room)
    {
        if (!room || !room.roomArea) return false;
        var c = room.roomArea.bounds.center;
        return Maps.SkyGates.Shut(c.x, c.y);
    }

    // 今、本編がその場所の人数を数えられるか
    internal static bool Counts(SystemTypes id)
    {
        foreach (var p in Open) if (p.Counted && p.Room && p.Room.RoomId == id) return true;
        return false;
    }

    // その根の下の場所を片付ける (根を消す前に呼ぶ)。もう消えている場所も一緒に外す
    internal static void Remove(Transform root)
    {
        for (int i = Open.Count - 1; i >= 0; i--)
        {
            var p = Open[i];
            if (p.Room && !(root && p.Room.transform.IsChildOf(root))) continue;
            if (p.Counted && p.Room && p.Counted.FastRooms != null) p.Counted.FastRooms.Remove(p.Room.RoomId);
            Open.RemoveAt(i);
        }
    }

    internal static PlainShipRoom At(Vector2 at)
    {
        for (int i = 0; i < Open.Count; i++)
        {
            var p = Open[i];
            foreach (var r in p.Areas)
                if (at.x >= r.xMin && at.x <= r.xMax && at.y >= r.yMin && at.y <= r.yMax && p.Room) return p.Room;
        }
        return null;
    }

    // ---- 画面の下の部屋の名前 ----

    private static bool _showing; // 足した場所の名前を出している

    // 自分が足した場所にいれば名前を出して真 (本編の部屋探しは要らない)
    internal static bool Track(RoomTracker t)
    {
        if (Open.Count == 0 && !_showing) return false;
        var lp = PlayerControl.LocalPlayer;
        var room = lp ? At(lp.GetTruePosition()) : null;
        if (room)
        {
            if (_showing && t.LastRoom == room) return true;
            t.LastRoom = room;
            _showing = true;
            Raise(t, LobbyBehaviour.Instance);
            Slide(t, t.CoSlideIn(room.RoomId));
            return true;
        }
        if (!_showing) return false;
        // 出た: 本編の部屋へ着いたなら、続く本編の処理が次の名前を出す
        _showing = false;
        t.LastRoom = null;
        Raise(t, false);
        Slide(t, t.SlideOut());
        return false;
    }

    // ロビーでは同じ所に開始のボタンと PING が出ているので、その上へ
    private const float LobbyUp = 1.3f;
    private static RoomTracker _raised; // 上げてある名札 (画面が作り直されたら別の物になるので、物で覚える)

    private static void Raise(RoomTracker t, bool up)
    {
        if (up == (_raised && _raised == t)) return;
        _raised = up ? t : null;
        t.SourceY += up ? LobbyUp : -LobbyUp;
    }

    private static void Slide(RoomTracker t, Il2CppSystem.Collections.IEnumerator co)
    {
        if (t.slideInRoutine != null) t.StopCoroutine(t.slideInRoutine);
        t.slideInRoutine = t.StartCoroutine(co);
    }

    internal static string Describe()
    {
        var hud = Vanilla.Hud;
        var t = hud ? hud.roomTracker : null;
        return $"open={Open.Count} showing={_showing} label={(t && t.text ? t.text.text : "-")}";
    }
}

[HarmonyPatch(typeof(RoomTracker), nameof(RoomTracker.FixedUpdate))]
internal static class PlaceTrackerPatch
{
    public static bool Prefix(RoomTracker __instance) => !AnnexPlaces.Track(__instance);
}

// 本編が人のいる部屋の名前を引く所
[HarmonyPatch(typeof(RoomTracker), nameof(RoomTracker.GetRoomForPlayer))]
internal static class PlaceOfPlayerPatch
{
    public static bool Prefix(NetworkedPlayerInfo player, ref string __result)
    {
        var pc = player ? player.Object : null;
        var room = pc ? AnnexPlaces.At(pc.GetTruePosition()) : null;
        if (!room) return true;
        __result = AnnexPlaces.NameOf(room.RoomId);
        return false;
    }
}

[HarmonyPatch(typeof(TranslationController), nameof(TranslationController.GetString), typeof(SystemTypes))]
internal static class PlaceNamePatch
{
    public static bool Prefix(SystemTypes room, ref string __result)
    {
        if ((int)room < Maps.SkyMap.FirstPlace) return true;
        string name = AnnexPlaces.NameOf(room);
        if (name == null) return true;
        __result = name;
        return false;
    }
}
