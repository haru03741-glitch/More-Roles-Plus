using System.Collections.Generic;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 囚われの場から這い出す根。場所が明かされた場のある部屋 (場が廊下ならそばの部屋) の床を根が覆い、
// その部屋のタスクの台も、サボタージュを直す台も使えなくする。芯のそばで押し続けると断てる (2 人なら倍の速さ)。
// 断たれても RegrowSec 秒で同じ部屋にまた生える。場が無くなる (囚われの人が戻る) と枯れる。化物との戦いが始まると全部枯れる
// (戦いの間の根は BattleBlight)。囚われの場は Captive の出来事だけを見るので、囚える役職によらない。
// 根の部屋は全員が同じ計算で持つ。断ち切りと生え直しはホストが決めて配る。
internal static class SiteRoots
{
    internal const float CutSec = 5f;        // 1 人で断ち切るまで (2 人なら倍の速さ・それより多くても同じ)
    internal const float RegrowSec = 40f;    // 断たれてからまた生えるまで
    private const float CutReach = 1.4f, CutLeave = 1.8f;
    private const float HostEvery = 0.1f;

    private sealed class Root
    {
        public SystemTypes Room;
        public Vector2 At;
        public bool Up;            // 生えている (台を止める)
        public bool Shown;         // 絵を出した (明かされたのが会議の中なら、明けてから這い出す)
        public float Progress;     // 断つ進み 0..1 (ホストが配る)
        public int Cutters;
        public float RegrowAt;     // 断たれた後、また生える時刻 (この端末の Time.time)
        public CreepArt Art;
    }

    private static readonly Dictionary<byte, Root> Rooms = new();
    private static readonly List<CreepArt> Dying = new();      // 枯れている途中の絵 (消えるまで動かす)
    private static readonly List<(byte id, Vector2 at)> Buf = new();
    private static readonly HashSet<byte> Want = new();
    private static readonly List<byte> Drop = new();
    private static object _match;

    internal static bool Any => Rooms.Count > 0;

    // その部屋の台が根で止まっているか (Console.CanUse から毎フレーム・根が無ければすぐ返る)
    internal static bool Blocks(SystemTypes room) => Rooms.Count > 0 && Rooms.TryGetValue((byte)room, out var r) && r.Up;

    // ---- 配る物 ----
    private static readonly RemoteCall<(byte room, bool on)> WorkCall = new("Roots.Work", Route.ToHost,
        (w, m) => { w.Write(m.room); w.Write(m.on); }, r => (r.ReadByte(), r.ReadBoolean()), (s, m) => HostWork(s, m.room, m.on), perSecond: 6);
    private static readonly RemoteCall<(byte room, byte pct, byte n)> CutCall = new("Roots.Cut", Route.HostToAll,
        (w, m) => { w.Write(m.room); w.Write(m.pct); w.Write(m.n); }, r => (r.ReadByte(), r.ReadByte(), r.ReadByte()), (_, m) => OnProgress(m.room, m.pct, m.n));
    private static readonly RemoteCall<byte> EndCall = new("Roots.End", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnEnd(v));
    private static readonly RemoteCall<byte> GrowCall = new("Roots.Grow", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnGrow(v));

    // ---- 試合ごとにつなぐ ----
    private static void Ensure()
    {
        if (ReferenceEquals(_match, RoleState.Match)) return;
        _match = RoleState.Match;
        Captive.OnSiteShown += OnSiteChanged;
        Captive.OnFreed += OnSiteChanged;
        RoleState.Match.OnRelease(() =>
        {
            Captive.OnSiteShown -= OnSiteChanged;
            Captive.OnFreed -= OnSiteChanged;
            foreach (var r in Rooms.Values) r.Art.Clear();
            foreach (var a in Dying) a.Clear();
            Rooms.Clear();
            Dying.Clear();
            HostWorkers.Clear();
            SentPct.Clear();
            SentN.Clear();
            DropButton();
            _match = null;
        });
    }

    private static void OnSiteChanged(byte _, Vector2 __) => Recount();

    // 明かされている場から、根の部屋を数え直す (全員の端末で同じ答え)
    private static void Recount()
    {
        Want.Clear();
        if (!Battle.Active && !FilmKit.On)
        {
            Captive.Sites(255, Buf);
            foreach (var (_, at) in Buf)
            {
                if (!BattleBlight.SpotNear(at, out var room, out var core)) continue;
                byte k = (byte)room;
                Want.Add(k);
                if (Rooms.ContainsKey(k)) continue;
                Rooms[k] = new Root { Room = room, At = core, Up = true, Art = new CreepArt("MrpSiteRoots") };
                Plugin.Logger.LogInfo($"[SiteRoots] grow {room} at {core.x:0.00},{core.y:0.00}");
            }
        }
        Drop.Clear();
        foreach (var k in Rooms.Keys) if (!Want.Contains(k)) Drop.Add(k);
        foreach (var k in Drop) Remove(k);
    }

    private static void Remove(byte k)
    {
        if (!Rooms.Remove(k, out var r)) return;
        Plugin.Logger.LogInfo($"[SiteRoots] gone {r.Room}");
        if (r.Art.Active) { r.Art.Wither(); Dying.Add(r.Art); }
        if (_workRoom == k) SetWorking(255);
    }

    // 化物との戦いが始まった (全員の端末で): 根は全部枯れる (戦いの間は戦いの根に入れ替わる)
    internal static void OnBattleStart()
    {
        if (Rooms.Count == 0) return;
        Drop.Clear();
        Drop.AddRange(Rooms.Keys);
        foreach (var k in Drop) Remove(k);
        HostWorkers.Clear();
        SentPct.Clear();
        SentN.Clear();
    }

    // ---- 全員: 毎 FixedUpdate (囚える役職の OnFixedUpdate から) ----
    internal static void Tick()
    {
        Ensure();
        for (int i = Dying.Count - 1; i >= 0; i--)
        {
            Dying[i].Tick();
            if (!Dying[i].Active) Dying.RemoveAt(i);
        }
        if (Rooms.Count == 0) { if (_button != null) DropButton(); return; }
        bool calm = !MeetingHud.Instance && !ExileController.Instance;
        foreach (var r in Rooms.Values)
        {
            // 生えている根は会議が明けてから床を割って這い出す。時戻しなどで絵だけ消えた時も出し直す
            if (r.Up && calm && !r.Art.Active && !RewindPlayback.Active)
            {
                r.Art.Grow(r.At);
                if (!r.Shown) Hearing.At("rite_roots_crawl", r.At.x, r.At.y, 9f, 0.75f);
                r.Shown = true;
            }
            r.Art.Tick();
        }
        var c = AmongUsClient.Instance;
        if (c && c.AmHost) HostTick();
        TickLocal(calm);
    }

    // ---- ホスト ----
    private static readonly Dictionary<byte, byte> HostWorkers = new();   // 断っている人 → 部屋
    private static readonly Dictionary<byte, int> SentPct = new(), SentN = new();
    private static readonly List<byte> HostDrop = new();   // ホストだけが使う (全員の端末の Drop と分ける)
    private static float _hostAt, _hostLast;

    private static bool CanCut(PlayerControl p, Root r, float reach) =>
        r != null && r.Up && PortKit.Alive(p) && !p.inVent && (p.GetTruePosition() - r.At).sqrMagnitude <= reach * reach;

    private static void HostWork(PlayerControl sender, byte room, bool on)
    {
        if (!sender) return;
        byte id = sender.PlayerId;
        if (!on) { HostWorkers.Remove(id); return; }
        if (Rooms.TryGetValue(room, out var r) && CanCut(sender, r, CutReach)) HostWorkers[id] = room;
    }

    private static void HostTick()
    {
        float now = Time.time;
        if (now < _hostAt) return;
        float dt = Mathf.Clamp(now - _hostLast, 0f, 0.25f);
        _hostLast = now;
        _hostAt = now + HostEvery;
        bool paused = MeetingHud.Instance || ExileController.Instance;
        HostDrop.Clear();
        foreach (var kv in HostWorkers)
            if (!Rooms.TryGetValue(kv.Value, out var r) || !CanCut(PortKit.ById(kv.Key), r, CutLeave)) HostDrop.Add(kv.Key);
        foreach (var id in HostDrop) HostWorkers.Remove(id);
        foreach (var r in Rooms.Values)
        {
            byte k = (byte)r.Room;
            if (!r.Up)
            {
                if (!paused && now >= r.RegrowAt) { GrowCall.Send(k); OnGrow(k); }
                continue;
            }
            int n = 0;
            foreach (var kv in HostWorkers) if (kv.Value == k) n++;
            if (!paused) r.Progress = Mathf.Min(1f, r.Progress + dt * Mathf.Min(n, 2) / CutSec);
            if (r.Progress >= 1f)
            {
                HostDrop.Clear();
                foreach (var kv in HostWorkers) if (kv.Value == k) HostDrop.Add(kv.Key);
                foreach (var id in HostDrop) HostWorkers.Remove(id);
                EndCall.Send(k);
                OnEnd(k);
                continue;
            }
            int pct = Mathf.FloorToInt(r.Progress * 100f);
            if (SentPct.TryGetValue(k, out int sp) && sp == pct && SentN.TryGetValue(k, out int sn) && sn == n) continue;
            SentPct[k] = pct;
            SentN[k] = n;
            CutCall.Send((k, (byte)pct, (byte)n));
            OnProgress(k, (byte)pct, (byte)n);
        }
    }

    // ホストが替わった: 断つ進みは配られていた所から続け、断っている人の手は本人が送り直す
    internal static void OnHostChanged()
    {
        if (Rooms.Count == 0) return;
        HostWorkers.Clear();
        SentPct.Clear();
        SentN.Clear();
        _hostLast = _hostAt = Time.time;
        if (_workRoom != 255) WorkCall.Send((_workRoom, true));
    }

    // ---- 全員: 配られた物 ----
    private static void OnProgress(byte room, byte pct, byte n)
    {
        if (!Rooms.TryGetValue(room, out var r)) return;
        r.Progress = pct / 100f;
        r.Cutters = n;
    }

    private static void OnEnd(byte room)
    {
        if (!Rooms.TryGetValue(room, out var r) || !r.Up) return;
        r.Up = false;
        r.Progress = 0f;
        r.Cutters = 0;
        r.RegrowAt = Time.time + RegrowSec;
        SentPct.Remove(room);
        SentN.Remove(room);
        r.Art.Wither();
        Hearing.At("abyss_cut", r.At.x, r.At.y, 9f, 0.8f);
        Plugin.Logger.LogInfo($"[SiteRoots] cut {r.Room}");
        if (_workRoom == room) SetWorking(255);
    }

    private static void OnGrow(byte room)
    {
        if (!Rooms.TryGetValue(room, out var r) || r.Up) return;
        r.Up = true;
        r.Shown = false;
        r.Progress = 0f;
        r.Cutters = 0;
        if (r.Art.Active) r.Art.Clear();   // 枯れきる前に生え直した時は、枯れかけの絵を下ろしてから這い出し直す
        Plugin.Logger.LogInfo($"[SiteRoots] regrow {r.Room}");
    }

    // ---- 自分の端末のボタン ----
    private static Lifespan _life;
    private static ModButton _button;
    private static byte _workRoom = 255;   // 自分が断っている部屋 (255 = 断っていない)
    private static byte _nearRoom = 255;
    private static Vector2 _workAt;

    private static void DropButton()
    {
        _life?.Release();
        _life = null;
        _button = null;
        _nearRoom = 255;
        if (_workRoom != 255) SetWorking(255);
    }

    private static void TickLocal(bool calm)
    {
        var lp = PlayerControl.LocalPlayer;
        Root near = null;
        if (calm && lp && !Arena.Active)
        {
            float reachSq = float.MaxValue;
            foreach (var r in Rooms.Values)
            {
                float reach = (byte)r.Room == _workRoom ? CutLeave : CutReach;
                if (!CanCut(lp, r, reach)) continue;
                float d = (lp.GetTruePosition() - r.At).sqrMagnitude;
                if (d < reachSq) { reachSq = d; near = r; }
            }
        }
        byte nearRoom = near != null ? (byte)near.Room : (byte)255;
        // 断っている間に離れた・歩いた
        if (_workRoom != 255 && (nearRoom != _workRoom || !lp || (lp.GetTruePosition() - _workAt).sqrMagnitude > 0.0625f)) SetWorking(255);
        if (near == null)
        {
            if (_life != null) { _life.Release(); _life = null; _button = null; }
            _nearRoom = 255;
            return;
        }
        _nearRoom = nearRoom;
        if (_life == null || _life.IsDead)
        {
            _life = RoleState.Match.Child();
            _button = ModButton.Create(_life, ButtonIcons.Get("abyss_sacrifice"), new Text("Blight.Cut"), 0f, () =>
            {
                SetWorking(_workRoom == 255 ? _nearRoom : (byte)255);
                return false;
            });
        }
        _button?.ShowGauge(near.Progress * CutSec, CutSec, null);
    }

    private static void SetWorking(byte room)
    {
        var lp = PlayerControl.LocalPlayer;
        if (room == _workRoom || !lp) return;
        if (_workRoom != 255) WorkCall.Send((_workRoom, false));
        _workRoom = room;
        if (room == 255) return;
        if (lp.MyPhysics && lp.MyPhysics.body) lp.MyPhysics.body.velocity = Vector2.zero;
        _workAt = lp.GetTruePosition();
        WorkCall.Send((room, true));
    }

    // 確かめ用 (ホスト): その人に断たせる / 離させる
    internal static void DebugWork(PlayerControl p, SystemTypes room, bool on) => HostWork(p, (byte)room, on);

    internal static string Stat()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"roots n={Rooms.Count} dying={Dying.Count} work={_workRoom} near={_nearRoom}");
        foreach (var r in Rooms.Values)
            sb.Append($" [{r.Room} up={r.Up} at={r.At.x:0.00},{r.At.y:0.00} cut={r.Progress:0.00}/{r.Cutters} regrow={(r.Up ? 0f : System.Math.Max(0f, r.RegrowAt - Time.time)):0.0} {r.Art.Stat()}]");
        return sb.ToString();
    }
}
