using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物との戦いの席: 席の人を 2 人で引き下ろす。
// 席の人のそばで【引き下ろす】を押して留まり、Need 人が揃って Sec 秒続くと席から降ろされる (1 人では降ろせない)。
// 誰でも掴める (インポスターが上手い人を降ろすこともできる)。降ろされた人は BanSec 秒は座れない。倒されはしない。
// 掴んだ人は席の人の体を両手で後ろへ引き、席の人は踏ん張り、2 人揃うと引きずり出されて床へ落ちる (姿は PullFree・全員の端末で同じ)。
// 席の人が操作をしないまま IdleSec 秒経つと、席は自分で空く
internal static class BattleSeat
{
    internal static int Need = 2;
    internal static float Sec = 2f, BanSec = 15f, IdleSec = 8f;
    private const float Reach = 1.6f, Leave = 2.1f; // 掴める距離・離れたことになる距離

    private static readonly HashSet<byte> Pullers = new();           // ホスト: 掴んでいる人
    private static readonly List<byte> Buf = new();
    private static float _held;                                       // ホスト: 人数が揃ってからの秒
    private static double _hostAt;
    private static readonly Dictionary<byte, double> BanUntil = new(); // 全員: 座れない人 (見るのはホスト)
    // 全員: 掴んでいる人数と進み (0..1)
    internal static int Count { get; private set; }
    private static float _fullAt = -1f;
    internal static float Progress => _fullAt < 0f ? 0f : Mathf.Clamp01((Time.time - _fullAt) / Mathf.Max(Sec, 0.1f));
    private static bool _holding;                                     // 自分が掴んでいる
    private static Vector2 _holdAt;
    internal static int Pulled; // 確認用

    private static readonly RemoteCall<bool> AskCall = new("BattleSeat.Ask", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadBoolean(), (s, on) => HostAsk(s, on), perSecond: 6);
    // 掴んでいる人 (番号の印) を、変わった時に配る (進みは揃った時から各自が数える)
    private static readonly RemoteCall<uint> StateCall = new("BattleSeat.State", Route.HostToAll,
        (w, m) => w.Write(m), r => r.ReadUInt32(), (_, m) => OnState(m));
    private static uint _mask;                                        // 全員: 掴んでいる人の印
    private static int _shown = -1;                                   // 引かれる姿にしている人
    private static readonly RemoteCall<byte> PulledCall = new("BattleSeat.Pulled", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, who) => OnPulled(who));

    internal static void Reset()
    {
        Pullers.Clear();
        BanUntil.Clear();
        _held = 0f;
        _holding = false;
        Count = 0;
        _mask = 0;
        _fullAt = -1f;
        DropPose();
        if (_warn) Object.Destroy(_warn.transform.parent.gameObject);
        _warn = null;
        _idleAt = Time.time;
    }

    private static bool CanPull(PlayerControl p, float reach)
    {
        if (!Battle.Active || Battle.SeatPid < 0 || MeetingHud.Instance || !PortKit.Alive(p) || p.inVent) return false;
        if (p.PlayerId == Battle.SeatPid || p.PlayerId == Battle.AbyssId) return false;
        var pilot = PortKit.ById((byte)Battle.SeatPid);
        return pilot && Vector2.Distance(p.GetTruePosition(), pilot.GetTruePosition()) <= reach;
    }

    // ホスト: 降ろされたばかりの人か
    internal static bool Banned(byte pid) => BanUntil.TryGetValue(pid, out double t) && FlightWire.Mono() < t;

    private static void HostAsk(PlayerControl p, bool on)
    {
        if (!p) return;
        if (on && !TimeRewind.Playing && CanPull(p, Leave)) Pullers.Add(p.PlayerId);
        else Pullers.Remove(p.PlayerId);
        HostTick();
    }

    // ホスト (Battle の 0.1 秒ごとの処理から・掴んだ/離した時)
    internal static void HostTick()
    {
        if ((Pullers.Count == 0 && Count == 0) || TimeRewind.Playing) return;
        double now = FlightWire.Mono();
        float dt = Mathf.Clamp((float)(now - _hostAt), 0f, 0.25f);
        _hostAt = now;
        Buf.Clear();
        foreach (byte id in Pullers) if (!CanPull(PortKit.ById(id), Leave)) Buf.Add(id);
        foreach (byte id in Buf) Pullers.Remove(id);
        uint mask = 0;
        foreach (byte id in Pullers) if (id < 32) mask |= 1u << id;
        _held = Pullers.Count >= Need ? _held + dt : 0f;
        if (_held < Sec)
        {
            if (mask == _mask) return;
            StateCall.Send(mask);
            OnState(mask);
            return;
        }
        byte who = (byte)Battle.SeatPid;
        Pullers.Clear();
        _held = 0f;
        PulledCall.Send(who);
        OnPulled(who);
        Battle.HostVacate();
    }

    private static void OnState(uint mask)
    {
        uint was = _mask;
        _mask = mask;
        Count = System.Numerics.BitOperations.PopCount(mask);
        if (Count < Need) _fullAt = -1f;
        else if (_fullAt < 0f) _fullAt = Time.time;
        if (Count == 0) _holding = false;
        for (int i = 0; i < 32; i++)
            if ((mask & ~was & (1u << i)) != 0) Hearing.At("seat_grab", PortKit.ById((byte)i), 6f, 0.6f);
        TickPose();
    }

    // 掴んでいる人と進みを姿へ渡す (全員の端末で・0.1 秒ごとと、掴む人が替わった時)
    private static void TickPose()
    {
        int seat = Battle.SeatPid;
        if (_shown >= 0 && _shown != seat) DropPose();
        if (seat < 0 || (_mask == 0 && _shown < 0)) return;
        var pc = PortKit.ById((byte)seat);
        if (!pc) { DropPose(); return; }
        _shown = _mask != 0 ? seat : -1;
        PullFree.Set(pc, _mask, Progress, PilotChair.Clip, 0, PullFree.Rig.Seat, ShipMotion.Nose, PilotChair.OffX, PilotChair.OffY);
        PullFree.Kick(pc.PlayerId); // 掴んでいる間はずっと力を入れている
    }

    private static void DropPose()
    {
        if (_shown >= 0) PullFree.Drop((byte)_shown);
        _shown = -1;
    }

    // 席の人の 3D の画面: 体を後ろへ引かれる分だけ、力むたびにカメラが後ろへ引かれて傾く (画面の揺れを切っている人には出さない)。
    // back = 後ろへ (場面の単位)・roll と pitch = 度
    internal static bool Tug(out float back, out float roll, out float pitch)
    {
        back = roll = pitch = 0f;
        if (_mask == 0 || _shown < 0 || !Battle.LocalSeated || FlightView.Shake is { Value: false }) return false;
        if (!PullFree.Effort((byte)_shown, out float e, out float side, out float peel)) return false;
        float jolt = e > 0.75f ? (e - 0.75f) * 4f * FxMath.Sin(Time.time * 67f) : 0f;
        back = (5f + 16f * peel) * e;
        roll = side * ((1.2f + 4.5f * peel) * e + 0.25f * jolt);
        pitch = -((0.6f + 2.6f * peel) * e + 0.2f * jolt);
        return true;
    }

    private static void OnPulled(byte who)
    {
        Pulled++;
        BanUntil[who] = FlightWire.Mono() + BanSec;
        var pc = PortKit.ById(who);
        var lp = PlayerControl.LocalPlayer;
        string name = pc && pc.Data != null ? pc.Data.PlayerName : "?";
        Plugin.Logger.LogInfo($"battle seat: pulled {who}");
        // 引いていた勢いのまま席から引きずり出され、引いた人の足元へ背中から落ちる
        float dir = PullFree.Tear(who, out float sx, out float sy);
        _shown = -1;
        _mask = 0;
        Count = 0;
        _fullAt = -1f;
        _holding = false;
        Hearing.At("seat_yank", pc, 9f, 0.85f);
        DuelTumble.Drag(who, dir, sx, sy);
        if (lp && lp.PlayerId == who) PortKit.Notice(new Text("Battle.Seat.PulledYou").With("sec", Mathf.CeilToInt(BanSec)));
        else if (!LocalElsewhere) PortKit.Notice(new Text("Battle.Seat.Pulled").With("name", name));
    }

    private static bool LocalElsewhere => Battle.LocalIsAbyss;

    // ---- 自分の端末 ----

    // 席の人のそばで出すボタンが押された: 掴む / 離す
    internal static void Toggle()
    {
        var lp = PlayerControl.LocalPlayer;
        bool on = !_holding && CanPull(lp, Reach);
        _holding = on;
        if (on)
        {
            if (lp.MyPhysics && lp.MyPhysics.body) lp.MyPhysics.body.velocity = Vector2.zero;
            _holdAt = lp.GetTruePosition();
        }
        Send(on);
    }

    private static void Send(bool on)
    {
        if (AmongUsClient.Instance.AmHost) HostAsk(PlayerControl.LocalPlayer, on); else AskCall.Send(on);
    }

    internal static bool LocalNear => CanPull(PlayerControl.LocalPlayer, _holding ? Leave : Reach);

    // ボタンの字: 掴んでいる人数 / 要る人数
    internal static string Label => Count > 0 ? new Text("Battle.Seat.PullCount").With("n", Count).With("max", Need) : new Text("Battle.Seat.Pull");

    // ボタンの字と目盛り (Battle.TickButton から)
    private static int _labelN = -1;
    internal static void Dress(ModButton button, bool fresh)
    {
        if (fresh || _labelN != Count) { _labelN = Count; button.SetLabel(Label); }
        button.ShowGauge(Progress * Sec, Sec, null);
    }

    private static float _idleAt;
    private static Vector3 _mouse;
    private static TMPro.TextMeshPro _warn;
    private static int _warnN = -1;

    // 席の人の画面: 掴まれていることを出す (会議の間は会議の 1 行が同じ所に出る)
    private static void TickWarn()
    {
        bool on = Battle.LocalSeated && Arena.Active && Count > 0 && !BattleMeeting.On;
        if (!on)
        {
            if (_warn) Object.Destroy(_warn.transform.parent.gameObject);
            _warn = null;
            _warnN = -1;
            return;
        }
        if (!_warn) _warn = FlightHud.TopCaption("MrpBattleSeat");
        if (!_warn || _warnN == Count) return;
        _warnN = Count;
        _warn.text = new Text("Battle.Seat.OnYou").With("n", Count).With("max", Need);
        _warn.color = new Color(1f, 0.45f, 0.35f);
    }

    // 0.1 秒ごと (Battle.Tick から)
    internal static void TickLocal()
    {
        TickWarn();
        TickPose();
        var lp = PlayerControl.LocalPlayer;
        // 歩いて離れたら手を離す
        if (_holding && (!lp || Vector2.Distance(lp.GetTruePosition(), _holdAt) > 0.25f || !CanPull(lp, Leave)))
        {
            _holding = false;
            Send(false);
        }
        if (!Battle.LocalSeated || !Arena.Active) { _idleAt = Time.time; return; }
        var m = Input.mousePosition;
        if (FlightInput.ForcedT > 0f || Input.anyKey || Input.touchCount > 0 || (m - _mouse).sqrMagnitude > 4f) _idleAt = Time.time;
        _mouse = m;
        if (IdleSec <= 0f || Time.time - _idleAt < IdleSec) return;
        _idleAt = Time.time;
        PortKit.Notice(new Text("Battle.Seat.Idle"));
        Battle.AskStand();
    }

    // 確かめ用 (ホスト): その人に掴ませる / 離させる
    internal static void DebugPull(byte pid, bool on) => HostAsk(PortKit.ById(pid), on);

    internal static string Stat() => $"seat(pullers={Count}/{Need} k={Progress:0.00} holding={_holding} pulled={Pulled})";
}
