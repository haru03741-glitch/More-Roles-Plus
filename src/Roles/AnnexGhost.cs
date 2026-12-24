using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 憑いている幽霊の移り方。本編の憑依は相手へ向かって飛ぶだけなので、相手が別の空間へ移ると、間の何も無い闇を飛んで追うことになる。
// 憑いている間は自分では口を越えず、相手がいる側へ、相手との間を保ったまま一緒に移る (画面は切り替わらない)。
// 離れた所から憑き直した時だけは、歩きがつながらないので画面を溶かして移る
internal static partial class Annex
{
    private const float FollowNear = 1.6f;  // 直前にこの近さにいたら、間を保ったまま移る
    private const float FollowRest = 0.3f;  // 離れていた時に、相手からこれだけ横へ置く

    private static System.IntPtr _hauntPtr;
    private static HauntMenuMinigame _haunt;
    private static float _followX, _followY;  // 同じ側にいた最後の tick の、相手から見た自分
    private static bool _followClose;
    private static byte _followId = byte.MaxValue;
    internal static bool FollowOff;           // 試験用: 本編の飛び方のままにする
    internal static int Follows;

    // 憑いている相手 (憑いていなければ null)
    internal static PlayerControl Haunted(PlayerControl lp)
    {
        if (lp.Data == null || !lp.Data.IsDead) return null;
        var open = Minigame.Instance;
        if (!open) { _hauntPtr = System.IntPtr.Zero; _haunt = null; return null; }
        if (open.Pointer != _hauntPtr)
        {
            _hauntPtr = open.Pointer;
            _haunt = open.TryCast<HauntMenuMinigame>();
        }
        var t = _haunt ? _haunt.HauntTarget : null;
        return t && t.Data != null && !t.Data.Disconnected ? t : null;
    }

    // 憑いていれば真 (この tick は、口を越える判定も外枠の判定もしない)
    private static bool Follow(PlayerControl lp)
    {
        var t = FollowOff ? null : Haunted(lp);
        if (!t) { _followClose = false; _followId = byte.MaxValue; return false; }
        if (t.PlayerId != _followId) { _followId = t.PlayerId; _followClose = false; }
        Vector2 foot = lp.GetTruePosition(), to = t.GetTruePosition();
        int room = RoomAt(_venue, to.x, to.y);
        if (room == LocalRoom)
        {
            _followX = foot.x - to.x; _followY = foot.y - to.y;
            _followClose = _followX * _followX + _followY * _followY < FollowNear * FollowNear;
            Remeasure(foot.x, foot.y);
            return true;
        }
        if (!CanShift() || (!_followClose && NeedShot())) return true;
        bool close = _followClose;
        float tx = to.x + (close ? _followX : FollowRest), ty = to.y + (close ? _followY : 0f);
        _lastPass = Time.time;
        byte door = _localDoor;
        if (room >= 0)
        {
            // 閉じた時に相手と同じ所へ戻るよう、相手が入った入り口を引き継ぐ (使い手が運んだ人なら、その部屋へつながる入り口)
            if (!Inside.TryGetValue(t.PlayerId, out door) || door >= Doors.Count)
            {
                int i = Doors.FindIndex(d => d.Room == room);
                door = i < 0 ? OwnerDoor : (byte)i;
            }
            if (!_localIn) { _backX = foot.x; _backY = foot.y; }
            _localDoor = door;
            _localRoom = room;
        }
        _localIn = room >= 0;
        if (_localIn) IntoRoom(ref tx, ref ty);
        Shift(foot, tx, ty);
        if (!close) { SnapCamera(); Cut(_localIn); }
        Look(tx, ty);
        Remeasure(tx, ty);
        Announce(door, _localIn);
        Follows++;
        return true;
    }

    // 口と入り口の線からの深さを今の足元で測り直す (憑くのをやめた tick に、越えたと取り違えない)
    private static void Remeasure(float x, float y)
    {
        if (!_localIn) { for (int i = 0; i < Doors.Count; i++) Prev[i] = Depth(Doors[i], x, y); return; }
        for (int k = 0; k < _venue.Mouths.Length; k++) PrevMouth[k] = Depth(Mouth(_venue, _localRoom, k), x, y);
    }

    // 絵を合わせる側 (影の線・灯りの揺れ・煙)。幽霊が他の人を見ている間は、その人のいる所
    internal static Vector2 Eye(PlayerControl lp, Vector2 foot) => Watch.Target == byte.MaxValue ? foot : Watch.Ear(lp);

    internal static int ViewRoom
    {
        get
        {
            if (Watch.Target == byte.MaxValue) return LocalRoom;
            var lp = PlayerControl.LocalPlayer;
            if (_phase == Phase.None || !lp) return LocalRoom;
            var at = Watch.Ear(lp);
            return RoomAt(_venue, at.x, at.y);
        }
    }

    private const float RoomInset = 0.7f; // 外枠からこの内側へ収める

    private static void IntoRoom(ref float x, ref float y)
    {
        var o = _venue.Rooms[_localRoom];
        float w = _venue.HalfW - RoomInset, h = _venue.HalfH - RoomInset, cx = _venue.X + o.x, cy = _venue.Y + o.y;
        x = FxMath.Clamp(x, cx - w, cx + w);
        y = FxMath.Clamp(y, cy - h, cy + h);
    }

    // ---- 階を移る (幽霊だけ) ----
    // 船の真下に重なる空間 (Venue.Stack) とは、今いる所の真下・真上へ抜けて行き来できる。
    // 前の階の画面を 1 枚止めておき、沈む時は迫ってきて、浮く時は遠ざかって消える (幽霊は画面の真ん中に居続ける)

    private static bool _floorPending;
    private static int _floorFrame;
    internal static int FloorMoves;

    internal static bool HasFloors => _phase == Phase.Open && _venue.Stack != null;
    internal static bool CanMoveFloor
    {
        get
        {
            var lp = PlayerControl.LocalPlayer;
            return HasFloors && !_floorPending && !_placePending && lp && lp.Data != null && lp.Data.IsDead && !Captive.LocalHeld && !Haunted(lp);
        }
    }

    internal static void AskFloor()
    {
        if (!CanMoveFloor) return;
        Watch.SetTarget(byte.MaxValue);
        ScreenMelt.Request();
        _floorPending = true;
        _floorFrame = Time.frameCount;
    }

    // 頼まれている間は真 (この tick は他の判定をしない)
    private static bool TickFloor(PlayerControl lp, Vector2 foot)
    {
        if (!_floorPending) return false;
        if (_venue.Stack == null || lp.Data == null || !lp.Data.IsDead) { _floorPending = false; return false; }
        if ((!ScreenMelt.Captured && Time.frameCount - _floorFrame <= PlaceWaitFrames) || !Remote.HasBudget())
        {
            ScreenMelt.Request(); // 呼ばれない間が続くと写しは捨てられる
            return true;
        }
        _floorPending = false;
        bool down = !_localIn;
        var shift = _venue.Stack();
        float tx = foot.x, ty = foot.y;
        byte door;
        if (down)
        {
            tx += shift.x; ty += shift.y;
            _localRoom = 0;
            IntoRoom(ref tx, ref ty);
            _backX = foot.x; _backY = foot.y;
            door = 0;
            float best = float.MaxValue;
            for (int i = 0; i < Doors.Count; i++)
            {
                float dx = Doors[i].X - foot.x, dy = Doors[i].Y - foot.y, d = dx * dx + dy * dy;
                if (d < best) { best = d; door = (byte)i; }
            }
            _localDoor = door;
        }
        else
        {
            tx -= shift.x; ty -= shift.y;
            IntoShip(ref tx, ref ty);
            door = _localDoor;
        }
        _localIn = down;
        _lastPass = Time.time;
        Shift(foot, tx, ty);
        ScreenMelt.Pass(down);
        Hearing.Self("funeral_cloth", 0.35f);
        Look(tx, ty);
        Remeasure(tx, ty);
        Announce(door, down);
        FloorMoves++;
        return true;
    }

    // 船の部屋の全部を囲む四角へ収める
    private static void IntoShip(ref float x, ref float y)
    {
        var ship = ShipStatus.Instance;
        if (!ship || ship.AllRooms == null) return;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (var r in ship.AllRooms)
        {
            if (!r || !r.roomArea) continue;
            var b = r.roomArea.bounds;
            Vector3 lo = b.min, hi = b.max;
            x0 = FxMath.Min(x0, lo.x); y0 = FxMath.Min(y0, lo.y); x1 = FxMath.Max(x1, hi.x); y1 = FxMath.Max(y1, hi.y);
        }
        if (x0 > x1) return;
        x = FxMath.Clamp(x, x0, x1);
        y = FxMath.Clamp(y, y0, y1);
    }
}

[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.Die))]
internal static class AnnexDeathPatch
{
    public static void Postfix(PlayerControl __instance)
    {
        if (__instance) Annex.NoteDeath(__instance.PlayerId);
    }
}
