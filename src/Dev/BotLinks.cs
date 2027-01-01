using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Dev;

// ボットが歩くだけでは越えられない所 (はしご・ジップライン・除染室の扉・飛行船の階段) を、人と同じ処理で越える。
// 考えるのも送るのもホストだけ
internal static class BotLinks
{
    internal sealed class Link
    {
        public Vector2 From, To;
        public Ladder Ladder;
        public ZiplineConsole Zip;
        public DeconSystem Decon;
        public Vector2 Gate;     // 除染室の扉の真ん中
        public bool Upper;       // 除染室の上の扉か
        public bool Leaving;     // 除染室の中から外へ
        public Maps.SkyWays.Way? Stairs; // 飛行船の階段 (上の階と下の階は離して置いてあり、地図の上ではつながっていない)
    }

    private const float DoorStep = 0.9f; // 扉の真ん中から、前と後ろの立つ所まで
    internal const float Reach = 1f;     // つなぎの手前からこの距離なら使える
    private static readonly List<Link> Links = new();
    private static int _gen = -1, _ways;

    internal static List<Link> All()
    {
        var ship = ShipStatus.Instance;
        if (!ship) { Links.Clear(); _gen = -1; return Links; }
        var ways = Maps.Athanasios.On ? Maps.SkyWays.All : Array.Empty<Maps.SkyWays.Way>(); // 演出で船を替えている間は、別の船
        if (_gen == GameClock.TerrainGen && _ways == ways.Count) return Links;
        _gen = GameClock.TerrainGen;
        _ways = ways.Count;
        Links.Clear();
        // 飛行船のはしごは船の部品の外にあり、木戸と一緒に消えたり出たりする。全部覚えておき、使えるかは For が見る。滑車や列車は道に入れない
        IEnumerable<Ladder> ladders = ways.Count > 0 ? ship.Ladders : ship.GetComponentsInChildren<Ladder>();
        foreach (var l in ladders)
            if (l && l.Destination && !Maps.SkyGears.Owns(l)) Links.Add(new Link { From = At(l), To = At(l.Destination), Ladder = l });
        foreach (var z in ship.GetComponentsInChildren<ZiplineConsole>())
            if (z.destination && z.zipline) Links.Add(new Link { From = At(z), To = At(z.destination), Zip = z });
        foreach (var d in ship.GetComponentsInChildren<DeconSystem>())
        {
            if (!d.RoomArea) continue;
            Vector3 mid = d.RoomArea.bounds.center;
            AddDoor(d, d.UpperDoor, true, mid);
            AddDoor(d, d.LowerDoor, false, mid);
        }
        foreach (var w in ways)
            if (w.Rung < 0) Links.Add(new Link { From = w.In, To = w.Out, Stairs = w });
        return Links;
    }

    private static readonly List<Link> Usable = new();

    // その人が使えるつなぎだけ (設定で止めているジップラインはホストが断るので、道に入れると手前で頼み続けて動けなくなる)
    internal static List<Link> For(PlayerControl pc)
    {
        var all = All();
        bool sky = Maps.Athanasios.On; // 木戸で閉じた階段と、一緒にふたをしたはしごは使えない
        if (!Rules.MapRules.ZiplineRules && !sky) return all;
        Usable.Clear();
        foreach (var l in all)
            if (sky && l.Ladder && !(l.Ladder.isActiveAndEnabled && l.Ladder.Destination.isActiveAndEnabled)) continue;
            else if (l.Stairs is { } w && !Maps.SkyWays.Usable(w)) continue;
            else if (!Rules.MapRules.ZiplineRules || !l.Zip || !Rules.MapGimmicks.ZiplineBlocked(pc.Data, l.Zip.atTop)) Usable.Add(l);
        return Usable;
    }

    // はしごや動く足場の途中か。この間に歩かせると、登りが途中で壊れる
    internal static bool Riding(PlayerControl pc) => pc.onLadder || pc.inMovingPlat;

    private static Vector2 At(Component c)
    {
        Vector3 p = c.transform.position;
        return FxMath.V2(p.x, p.y);
    }

    private static void AddDoor(DeconSystem d, SomeKindaDoor door, bool upper, Vector3 mid)
    {
        if (!door) return;
        // 扉の下には操作盤の当たりもあるので、板の当たりを型から読む
        var plain = door.TryCast<PlainDoor>();
        var manual = door.TryCast<ManualDoor>();
        Collider2D col = plain ? plain.myCollider : manual ? manual.myCollider : null;
        Vector3 g = col ? col.bounds.center : door.transform.position, size = col ? col.bounds.size : default;
        // 扉を通る向き = 閉じた板の薄い方 (板が読めなければ部屋の真ん中へ向かう縦か横)
        float dx = mid.x - g.x, dy = mid.y - g.y, ax = 0f, ay = 0f;
        if (size.x != size.y ? size.x < size.y : dx * dx > dy * dy) ax = dx > 0f ? DoorStep : -DoorStep;
        else ay = dy > 0f ? DoorStep : -DoorStep;
        Vector2 inside = FxMath.V2(g.x + ax, g.y + ay), outside = FxMath.V2(g.x - ax, g.y - ay), gate = FxMath.V2(g.x, g.y);
        Links.Add(new Link { From = outside, To = inside, Decon = d, Gate = gate, Upper = upper });
        Links.Add(new Link { From = inside, To = outside, Decon = d, Gate = gate, Upper = upper, Leaving = true });
    }

    // つなぎの手前に着いたボットが使う。待つ時 (扉が開くまで) は何もしない
    internal static void Use(PlayerControl pc, Link l)
    {
        if (l.Ladder) { Dummy.StopWalk(pc); pc.MyPhysics.RpcClimbLadder(l.Ladder); }
        else if (l.Stairs != null)
        {
            Dummy.StopWalk(pc);
            Vector2 foot = pc.GetTruePosition();
            Vector3 p = pc.transform.position;
            pc.NetTransform.RpcSnapTo(FxMath.V2(p.x + l.To.x - foot.x, p.y + l.To.y - foot.y));
        }
        else if (l.Zip) { Dummy.StopWalk(pc); pc.CmdCheckUseZipline(pc, l.Zip.zipline, l.Zip.atTop); }
        else if (IsOpen(l)) Dummy.WalkTo(pc, l.To.x, l.To.y);
        else Knock(l);
    }

    // 除染室の扉を開けるよう頼む (動いている間は、終わるまで待つ)
    private static void Knock(Link l)
    {
        if (!l.Decon || l.Decon.CurState != DeconSystem.States.Idle) return;
        if (l.Leaving) l.Decon.OpenFromInside(l.Upper);
        else l.Decon.OpenDoor(l.Upper);
    }

    private static bool IsOpen(Link l)
    {
        foreach (var c in Physics2D.OverlapCircleAll(l.Gate, 0.15f, Constants.ShipAndObjectsMask))
            if (c && !c.isTrigger && c.enabled && c.GetComponentInParent<SomeKindaDoor>()) return false;
        return true;
    }

    // 近くの閉じた除染室の扉を開けるよう頼む
    internal static bool KnockNear(Vector2 pos)
    {
        foreach (var l in All())
        {
            if (!l.Decon) continue;
            float dx = l.From.x - pos.x, dy = l.From.y - pos.y;
            if (dx * dx + dy * dy > Reach * Reach || IsOpen(l)) continue;
            Knock(l);
            return true;
        }
        return false;
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var l in All())
            sb.Append($" | {(l.Ladder ? "ladder" : l.Zip ? "zip" : l.Stairs != null ? "stairs" : $"decon {l.Decon.name} upper={l.Upper} leaving={l.Leaving} open={IsOpen(l)} state={l.Decon.CurState}")} ({l.From.x:0.0},{l.From.y:0.0})->({l.To.x:0.0},{l.To.y:0.0})");
        return sb.ToString();
    }
}
