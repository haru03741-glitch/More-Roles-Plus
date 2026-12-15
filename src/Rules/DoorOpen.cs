using System.Collections.Generic;
using MoreRolesPlus.Net;

namespace MoreRolesPlus.Rules;

// 閉まっているドアを開ける (各端末の手元で)。開けるのは閉まっている物だけで、自動で閉まるドア (AutoCloseDoor) は触らない。
// 呼ぶ側が同じ番号を全員へ配り、各端末でこれを呼ぶ
internal static class DoorOpen
{
    private static readonly RemoteCall<int[]> AllCall = new("DoorOpen.All", Route.HostToAll,
        (w, ids) => { w.WritePacked(ids.Length); foreach (var i in ids) w.WritePacked(i); },
        r => { var a = new int[r.ReadPackedInt32()]; for (int i = 0; i < a.Length; i++) a[i] = r.ReadPackedInt32(); return a; },
        (_, ids) => Open(ids));

    // 今閉まっているドアの番号 (自動で閉まるドアは除く)
    internal static int[] Closed()
    {
        var doors = ShipStatus.Instance ? ShipStatus.Instance.AllDoors : null;
        var list = new List<int>();
        if (doors == null) return list.ToArray();
        for (int i = 0; i < doors.Length; i++)
        {
            var d = doors[i];
            if (d && !d.IsOpen && !d.TryCast<AutoCloseDoor>()) list.Add(i);
        }
        return list.ToArray();
    }

    // ホスト: 閉まっているドアを全員の手元で開ける
    internal static void HostOpenAll()
    {
        if (!AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
        var ids = Closed();
        if (ids.Length == 0) return;
        AllCall.Send(ids);
        Open(ids);
    }

    internal static void Open(int[] ids)
    {
        var ship = ShipStatus.Instance;
        var doors = ship ? ship.AllDoors : null;
        if (doors == null) return;
        foreach (int i in ids)
        {
            if (i < 0 || i >= doors.Length) continue;
            var d = doors[i];
            if (!d || d.IsOpen || d.TryCast<AutoCloseDoor>()) continue;
            var auto = d.TryCast<AutoOpenDoor>();
            if (auto != null && ship.Systems.TryGetValue(SystemTypes.Doors, out var sys) && sys.TryCast<AutoDoorsSystemType>() is { } autoSys)
            {
                // スケルドは同じ部屋のドアをまとめて開ける
                if (ship.Type == ShipStatus.MapType.Ship)
                {
                    bool any = false;
                    foreach (var other in doors)
                    {
                        var od = other ? other.TryCast<AutoOpenDoor>() : null;
                        if (od == null || od.Room != auto.Room) continue;
                        autoSys.SetDoor(od, true);
                        any = true;
                    }
                    if (!any) autoSys.SetDoor(auto, true);
                }
                else autoSys.SetDoor(auto, true);
                continue;
            }
            d.SetDoorway(true);
        }
    }
}
