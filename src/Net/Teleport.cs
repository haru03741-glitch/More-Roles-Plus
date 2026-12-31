using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MoreRolesPlus.Net;

// 自分の位置を飛ばす。本編の TP の RPC (RpcSnapTo) は使わず、MRP の電文で全員に配り、各端末が手元で動かす。
// 公式サーバーは本編の TP の RPC の本数を数えていて、約 6 秒に約 330 本を超えると切断する (実測)。
// 全員が MRP を入れているので、本編の RPC を通さなくても全員の画面で同じ所へ飛ばせる。
//   - 本編の RpcSnapTo と同じく位置の番号 (sequence id) を進めて送る。受け手はそれより古い位置の更新を捨てるので、
//     飛ぶ前の位置へ引き戻されたり、間を滑って見えたりしない。
//   - 電文は動かした tick にすぐ出す (遅れて届くと、本人の普段の位置の更新が先に着いて間を滑って見える)。
//     電文の本数の予算を使い切っている時は最後の行き先だけを持っておき、予算が空いた tick で動かして送る。
internal static class Teleport
{
    private const ushort SidStep = 328; // 道中に残っている位置の更新より確実に新しくなる幅

    private readonly struct Move
    {
        public readonly float X, Y;
        public readonly ushort Sid;
        public Move(float x, float y, ushort sid) { X = x; Y = y; Sid = sid; }
    }

    private static readonly RemoteCall<Move> Moved = new("Teleport.Moved", Route.Anyone,
        (w, m) => { w.Write(m.X); w.Write(m.Y); w.Write(m.Sid); },
        r => new Move(r.ReadSingle(), r.ReadSingle(), r.ReadUInt16()),
        (sender, m) =>
        {
            // 動かせるのは送り手本人だけ
            if (!sender || !float.IsFinite(m.X) || !float.IsFinite(m.Y) || Math.Abs(m.X) > 1000f || Math.Abs(m.Y) > 1000f) return;
            var nt = sender.NetTransform;
            if (nt) nt.SnapTo(new Vector2(m.X, m.Y), m.Sid);
        }, perSecond: 60); // 送り手は 10 回/秒まで。回線が詰まった後にまとめて届いても捨てない幅

    private static bool _pending;
    private static Vector2 _pendingTo;

    internal static bool Pending => _pending; // 予算待ちでまだ飛んでいない
    public static int Moves, Deferred; // 計器: 飛んだ回数・予算待ちで後へ回した回数

    // 自分の体の根 (transform.position) を to へ飛ばす
    public static void Self(Vector2 to)
    {
        _pendingTo = to;
        _pending = true;
        if (!TryFlush()) Deferred++;
    }

    // FixedUpdate (Remote.Tick より前)
    public static void Tick()
    {
        if (_pending) TryFlush();
    }

    private static bool TryFlush()
    {
        var lp = PlayerControl.LocalPlayer;
        var client = AmongUsClient.Instance;
        if (!lp || !client) { _pending = false; return true; }
        var nt = lp.NetTransform;
        var from = lp.transform.position;
        if (client.NetworkMode == NetworkModes.FreePlay)
        {
            nt.SnapTo(_pendingTo, (ushort)(nt.lastSequenceId + SidStep));
            _pending = false;
            Moves++;
            Maps.Athanasios.CameraAlong(from, _pendingTo);
            return true;
        }
        if (!Remote.HasBudget()) return false;
        ushort sid = (ushort)(nt.lastSequenceId + SidStep);
        nt.SnapTo(_pendingTo, sid);
        Moved.Send(new Move(_pendingTo.x, _pendingTo.y, sid));
        _pending = false;
        Moves++;
        Maps.Athanasios.CameraAlong(from, _pendingTo);
        return true;
    }
}

// 会議が始まると、各端末が手元で全員を会議の場所へ集める。本編はこの時に位置の番号を 1 つしか進めないので、直前に飛んだ人
// (番号が SidStep ずつ先へ進んでいる) の遅れた電文と位置の更新が、集めた後に届くと新しい物として通り、受け手の画面でだけ
// 飛んだ先へ戻る (会議の後に本人が動くまでそこに見える)。集まった直後に本人が自分の位置を送り直す: 同じ人の物は順に届くので、
// 最後に効くのは必ずこれになる。受け手の番号は、自分の手元で集めた分だけ本人より数個先へ出ることがあり、本人が歩くまでの間は本編の
// ワープ (番号を数個しか進めない RpcSnapTo) が捨てられる → 人を飛ばす時は Teleport.Self を使う。受け手の側で番号を進める形は、集まった後の本人の更新が先に届いた時に二重に進んで、その人が止まって見える
[HarmonyPatch]
internal static class MeetingSpawnPatch
{
    public static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(ShipStatus), nameof(ShipStatus.SpawnPlayer));
        yield return AccessTools.Method(typeof(PolusShipStatus), nameof(PolusShipStatus.SpawnPlayer));
        yield return AccessTools.Method(typeof(AirshipStatus), nameof(AirshipStatus.SpawnPlayer));
    }

    public static void Postfix([HarmonyArgument(0)] PlayerControl player, [HarmonyArgument(2)] bool initialSpawn)
    {
        if (initialSpawn || !player || player != PlayerControl.LocalPlayer) return;
        Teleport.Self(player.transform.position);
    }
}
