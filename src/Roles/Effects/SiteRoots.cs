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
// 場ごとの根の部屋はホストが決めて配る (部屋の境目の場を端末ごとの計算で割らない)。断ち切りと生え直しもホストが配る。
internal static class SiteRoots
{
    internal const float CutSec = 5f;        // 1 人で断ち切るまで (2 人なら倍の速さ・それより多くても同じ)
    internal const float RegrowSec = 40f;    // 断たれてからまた生えるまで
    private const float CutReach = 1.4f, CutLeave = 1.8f;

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
    private static readonly Dictionary<byte, (byte room, Vector2 core)> SiteRoom = new();   // 場 (囚われの人) → 根の部屋 (ホストが配る)
    private static object _match;
    private const float SlowEvery = 0.1f;   // 絵の動き以外 (台・ボタン・ホストの進み) を見る間隔
    private static float _slowAt;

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
    private static readonly RemoteCall<(byte site, byte room, float x, float y)> BindCall = new("Roots.Bind", Route.HostToAll,
        (w, m) => { w.Write(m.site); w.Write(m.room); w.Write(m.x); w.Write(m.y); }, r => (r.ReadByte(), r.ReadByte(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => OnBind(m.site, m.room, new Vector2(m.x, m.y)));

    // ---- 試合ごとにつなぐ ----
    private static void Ensure()
    {
        if (ReferenceEquals(_match, RoleState.Match)) return;
        _match = RoleState.Match;
        Captive.OnSiteShown += OnShown;
        Captive.OnFreed += OnFreed;
        RoleState.Match.OnRelease(() =>
        {
            Captive.OnSiteShown -= OnShown;
            Captive.OnFreed -= OnFreed;
            SiteRoom.Clear();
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

    // 囚える役職が毎 FixedUpdate 呼ぶ (場が明かされる前に出来事へつないでおく・2 回目からは比べるだけ)
    internal static void Hook() => Ensure();

    private static void OnShown(byte id, Vector2 at)
    {
        var c = AmongUsClient.Instance;
        if (c && c.AmHost) HostBind(id, at);
    }

    private static void OnFreed(byte id, Vector2 _)
    {
        SiteRoom.Remove(id);
        Recount();
    }

    // ホスト: 場の根の部屋を決めて配る
    private static void HostBind(byte id, Vector2 at)
    {
        if (SiteRoom.ContainsKey(id) || !BattleBlight.SpotNear(at, out var room, out var core)) return;
        BindCall.Send((id, (byte)room, core.x, core.y));
        OnBind(id, (byte)room, core);
    }

    private static void OnBind(byte id, byte room, Vector2 core)
    {
        if (!Captive.TrySite(id, out _)) return;   // 先に戻っていた
        SiteRoom[id] = (room, core);
        Recount();
    }

    // 明かされている場と、ホストが配った部屋から、根の部屋を数え直す。
    // 儀式の間 (完遂から戦いまでも) は新しく生やさない。戦い・映像の間は全部枯らす
    private static void Recount()
    {
        Want.Clear();
        if (!Battle.Active && !FilmKit.On)
        {
            bool fresh = !Impostor.Abyss.RiteOn;
            Captive.Sites(255, Buf);
            foreach (var (id, _) in Buf)
            {
                if (!SiteRoom.TryGetValue(id, out var m)) continue;
                byte k = m.room;
                if (!fresh && !Rooms.ContainsKey(k)) continue;
                Want.Add(k);
                if (Rooms.ContainsKey(k)) continue;
                var room = (SystemTypes)k;
                var core = m.core;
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

    // ---- 全員: 毎フレーム (ModManager.LateUpdate から・役職によらず回る) ----
    // 毎フレームは絵の動きだけ。台・ボタン・ホストの進みは SlowEvery ごと
    internal static void LateTick()
    {
        if (Rooms.Count == 0 && Dying.Count == 0 && _life == null && _lineLife == null) return;
        for (int i = Dying.Count - 1; i >= 0; i--)
        {
            Dying[i].Tick();
            if (!Dying[i].Active) Dying.RemoveAt(i);
        }
        foreach (var r in Rooms.Values) r.Art.Tick();
        float now = Time.time;
        if (now < _slowAt) return;
        _slowAt = now + SlowEvery;
        if (Rooms.Count == 0) { if (_life != null || _lineLife != null) DropButton(); return; }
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
        }
        var c = AmongUsClient.Instance;
        if (c && c.AmHost) HostTick();
        TickLocal(calm);
        TickLine(calm);
    }

    // 全員の札: 根が覆っている部屋 (サボタージュの知らせと同じ扱い)
    private static Lifespan _lineLife;
    private static HudReadout _line;
    private static int _lineKey = -1;

    private static void TickLine(bool calm)
    {
        int key = 0;
        if (calm && !Arena.Active)
            foreach (var r in Rooms.Values) if (r.Up) key |= 1 << ((int)r.Room & 31);
        if (key == 0) { _lineKey = -1; _line?.Keep(false); return; }
        if (_line == null || _lineLife == null || _lineLife.IsDead)
        {
            _lineLife = RoleState.Match.Child();
            _line = new HudReadout(_lineLife, null, new Color(0.62f, 0.42f, 0.28f));
            _lineKey = -1;
        }
        // 出す・隠すは毎回書き直す (HUD がまとめて出し直されると、隠した札も一緒に出てしまう)。字は変わった時だけ組む
        if (key == _lineKey) { _line.Keep(true); return; }
        _lineKey = key;
        var sb = new System.Text.StringBuilder();
        foreach (var r in Rooms.Values)
        {
            if (!r.Up) continue;
            if (sb.Length > 0) sb.Append('・');
            sb.Append(BattleBlight.RoomName(r.Room));
        }
        _line.Set(true, new Text("Roots.Line").With("rooms", sb.ToString()));
    }

    // ---- ホスト ----
    private static readonly Dictionary<byte, byte> HostWorkers = new();   // 断っている人 → 部屋
    private static readonly Dictionary<byte, int> SentPct = new(), SentN = new();
    private static readonly List<byte> HostDrop = new();   // ホストだけが使う (全員の端末の Drop と分ける)
    private static float _hostLast;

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
        float dt = Mathf.Clamp(now - _hostLast, 0f, 0.25f);
        _hostLast = now;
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
        if (!Captive.Any) return;
        HostWorkers.Clear();
        SentPct.Clear();
        SentN.Clear();
        _hostLast = Time.time;
        var c = AmongUsClient.Instance;
        // 前のホストが配りそびれた場の部屋を配り直す
        if (c && c.AmHost)
        {
            Captive.Sites(255, Buf);
            foreach (var (id, at) in Buf) HostBind(id, at);
        }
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
        _lineLife?.Release();
        _lineLife = null;
        _line = null;
        _lineKey = -1;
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
