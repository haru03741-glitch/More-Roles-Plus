using System.Collections.Generic;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 囚われの場から這い出す根。場所が明かされた場のある部屋 (場が廊下ならそばの部屋) の床を根が覆い (芯が床を割り、部屋じゅうへ這い広がる・CreepField)、
// その部屋のタスクの台も、サボタージュを直す台も使えなくする。芯のそばのボタンで断つ窓 (RootCutWindow) が開き、
// 瘤を床に縫い留める太い根 Taps 本を鉈で断つと根が枯れる (緊急のサボタージュの間は 1 本で)。断っても囚われの人は戻らない。
// 断った根は全員で共有し (2 人なら別々の根を断てる)、誰も窓を開いていないまま IdleSec 秒たつと 1 本ずつ生え直す。
// 枯れても RegrowSec 秒で同じ部屋にまた生える。場が無くなる (囚われの人が戻る) と枯れる。化物との戦いが始まると全部枯れる
// (戦いの間の根は BattleBlight)。囚われの場は Captive の出来事だけを見るので、囚える役職によらない。
// 場ごとの根の部屋はホストが決めて配る (部屋の境目の場を端末ごとの計算で割らない)。断った根・枯れ・生え直しもホストが配る。
internal static class SiteRoots
{
    internal const int Taps = 4;             // 瘤を床に縫い留める太い根の数
    internal const float RegrowSec = 40f;    // 枯れてからまた生えるまで
    internal const float IdleSec = 20f;      // 誰も断っていないまま、断った根が 1 本生え直すまで
    internal const float SeverMin = 1.6f;    // 同じ人が根を 1 本断つ最短の秒 (4 打)
    internal const float CutReach = 1.4f, CutLeave = 1.8f;

    private sealed class Root
    {
        public SystemTypes Room;
        public byte Site;          // 根を生やした場 (その棺が現れきってから這い出す)
        public Vector2 At;
        public bool Up;            // 生えている (台を止める)
        public bool Shown;         // 絵を出した (明かされたのが会議の中なら、明けてから這い出す)
        public byte Mask;          // 断った太い根 (Taps ビット・ホストが配る)
        public float IdleAt;       // ホスト: 誰も窓を開いていなくなった時刻
        public float RegrowAt;     // 断たれた後、また生える時刻 (この端末の Time.time)
        public CreepField Art;
    }

    private static readonly Dictionary<byte, Root> Rooms = new();
    private static readonly List<CreepField> Dying = new();      // 枯れている途中の絵 (消えるまで動かす)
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
    internal enum Op : byte { Join, Leave, Sever }
    private static readonly RemoteCall<(byte room, Op op, byte arg)> AskCall = new("Roots.Ask", Route.ToHost,
        (w, m) => { w.Write(m.room); w.Write((byte)m.op); w.Write(m.arg); }, r => (r.ReadByte(), (Op)r.ReadByte(), r.ReadByte()),
        (s, m) => HostAsk(s, m.room, m.op, m.arg), perSecond: 8);
    private static readonly RemoteCall<(byte room, byte mask)> ChopCall = new("Roots.Chop", Route.HostToAll,
        (w, m) => { w.Write(m.room); w.Write(m.mask); }, r => (r.ReadByte(), r.ReadByte()), (_, m) => OnChop(m.room, m.mask));
    private static readonly RemoteCall<byte> EndCall = new("Roots.End", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnEnd(v));
    private static readonly RemoteCall<byte> GrowCall = new("Roots.Grow", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnGrow(v));
    private static readonly RemoteCall<(byte site, byte room, float x, float y)> BindCall = new("Roots.Bind", Route.HostToAll,
        (w, m) => { w.Write(m.site); w.Write(m.room); w.Write(m.x); w.Write(m.y); }, r => (r.ReadByte(), r.ReadByte(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => OnBind(m.site, m.room, new Vector2(m.x, m.y)));

    internal static void Ask(byte room, Op op, byte arg = 0)
    {
        var c = AmongUsClient.Instance;
        if (c && c.AmHost) HostAsk(PlayerControl.LocalPlayer, room, op, arg);
        else AskCall.Send((room, op, arg));
    }

    // 断った根 (窓の絵が読む)。部屋が無ければ 0
    internal static byte Mask(byte room) => Rooms.TryGetValue(room, out var r) ? r.Mask : (byte)0;
    internal static bool Up(byte room) => Rooms.TryGetValue(room, out var r) && r.Up;
    internal static Vector2 Core(byte room) => Rooms.TryGetValue(room, out var r) ? r.At : default;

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
            _debugField?.Clear();
            Rooms.Clear();
            Dying.Clear();
            Openers.Clear();
            DropButton();
            _match = null;
        });
    }

    // 囚える役職が毎 FixedUpdate 呼ぶ (場が明かされる前に出来事へつないでおく・2 回目からは比べるだけ)
    internal static void Hook() => Ensure();

    private static void OnShown(byte id, Vector2 at)
    {
        var c = AmongUsClient.Instance;
        SiteRoom.Remove(id); // 木戸の前へ運ばれた場は、部屋から決め直す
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
        // スケルドへ船を替えている間は元のマップの部屋を引けない (戻った時に HostRebind で配る)
        // 飛行船には根の覆う部屋がまだ無い (本編の部屋の一覧は、隠した元の船の物)
        if (SiteRoom.ContainsKey(id) || Flight.ShipSwap.Active || Maps.Athanasios.On) return;
        SystemTypes room;
        Vector2 core;
        if (BattleBlight.HasSpots)
        {
            if (!BattleBlight.SpotNear(at, out room, out core)) return;
            // 場がその部屋の中なら、根は棺の下から出る (廊下なら部屋の置き場から)。棺が家具の脇なら、芯の根が家具に掛からない棺のそばへ
            var pr = BattleBlight.RoomOf(room);
            if (pr && pr.roomArea.OverlapPoint(at)) core = CreepField.CoreSpot(at, pr);
        }
        else if (!RoomNear(at, out room, out core)) return;
        BindCall.Send((id, (byte)room, core.x, core.y));
        OnBind(id, (byte)room, core);
    }

    // 置き場の表の無いマップ: 場を含む部屋 (廊下や外なら一番近い部屋) と、その部屋で芯を置く所。
    // 部屋の中なら棺のそば、外なら部屋の縁の場に近い所から 1 だけ内へ入った所のそばで、家具に掛からない所
    private static bool RoomNear(Vector2 at, out SystemTypes room, out Vector2 core)
    {
        room = default;
        core = at;
        var ship = ShipStatus.Instance;
        if (!ship) return false;
        PlainShipRoom best = null;
        float bestD = float.MaxValue;
        Vector2 edge = at;
        foreach (var pr in ship.AllRooms)
        {
            if (!pr || !pr.roomArea || pr.RoomId is SystemTypes.Hallway or SystemTypes.Outside) continue;
            if (pr.roomArea.OverlapPoint(at)) { best = pr; bestD = 0f; edge = at; break; }
            // 部屋の枠の矩形へ寄せた点 (Collider2D.ClosestPoint はスマホ版に無い)
            var b = pr.roomArea.bounds;
            Vector2 q = FxMath.V2(FxMath.Clamp(at.x, b.min.x, b.max.x), FxMath.Clamp(at.y, b.min.y, b.max.y));
            float d = (q - at).sqrMagnitude;
            if (d >= bestD) continue;
            bestD = d;
            best = pr;
            edge = q;
        }
        if (!best) return false;
        room = best.RoomId;
        Vector2 seed = edge;
        if (bestD > 0f)
        {
            Vector2 c = best.roomArea.bounds.center;
            Vector2 dir = c - edge;
            float len = dir.magnitude;
            if (len > 1e-3f) seed = edge + dir * (System.MathF.Min(1f, len) / len);
            if (Terrain.StandSpot.TryNear(seed, 1.5f, out var q)) seed = q;
        }
        core = CreepField.CoreSpot(seed, best);
        return true;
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
                Rooms[k] = new Root { Room = room, Site = id, At = core, Up = true, Art = new CreepField("MrpSiteRoots") };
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
        RootCutWindow.Gone(k);
    }

    // 化物との戦いが始まった (全員の端末で): 根は全部枯れる (戦いの間は戦いの根に入れ替わる)
    internal static void OnBattleStart()
    {
        if (Rooms.Count == 0) return;
        Drop.Clear();
        Drop.AddRange(Rooms.Keys);
        foreach (var k in Drop) Remove(k);
        Openers.Clear();
    }

    // ---- 全員: 毎フレーム (ModManager.LateUpdate から・役職によらず回る) ----
    // 毎フレームは絵の動きだけ。台・ボタン・ホストの進みは SlowEvery ごと
    internal static void LateTick()
    {
        _debugField?.Tick();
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
            if (r.Up && calm && !r.Art.Active && !RewindPlayback.Active && (r.Shown || CoffinArt.Settled(r.Site)))
            {
                r.Art.Grow(r.At, BattleBlight.RoomOf(r.Room));
                if (!r.Shown) Hearing.At("rite_roots_crawl", r.At.x, r.At.y, 9f, 0.75f);
                r.Shown = true;
            }
        }
        var c = AmongUsClient.Instance;
        if (c && c.AmHost) HostTick();
        TickLocal(calm);
        TickLine(calm);
    }

    // 全員のタスク一覧の行: 根が覆っている部屋 (本編のサボタージュの行と同じ所)。断ち方は、断てる人にだけ添える
    private static Lifespan _lineLife;
    private static TaskNotice _line;
    private static int _lineKey = -1;
    private static bool _lineCuts;

    private static void TickLine(bool calm)
    {
        int key = 0;
        if (calm && !Arena.Active)
            foreach (var r in Rooms.Values) if (r.Up) key |= 1 << ((int)r.Room & 31);
        if (key == 0) { _lineKey = -1; _line?.Keep(false); return; }
        if (_line == null || _lineLife == null || _lineLife.IsDead)
        {
            _lineLife = RoleState.Match.Child();
            _line = new TaskNotice(_lineLife, new Color(0.85f, 0.62f, 0.42f));
            _lineKey = -1;
        }
        var lp = PlayerControl.LocalPlayer;
        bool cuts = PortKit.Alive(lp) && !PortKit.IsImpostor(lp);
        if (cuts != _lineCuts) { _lineCuts = cuts; _lineKey = -1; }
        // 出す・隠すは毎回伝える (本編がタスクを配り直すと行が外れるので、その確かめも兼ねる)。字は変わった時だけ組む
        if (key == _lineKey) { _line.Keep(true); return; }
        _lineKey = key;
        var sb = new System.Text.StringBuilder();
        foreach (var r in Rooms.Values)
        {
            if (!r.Up) continue;
            if (sb.Length > 0) sb.Append('・');
            sb.Append(BattleBlight.RoomName(r.Room));
        }
        _line.Set(true, new Text(cuts ? "Roots.Line" : "Roots.LineFoe").With("rooms", sb.ToString()));
    }

    // ---- ホスト ----
    private static readonly Dictionary<byte, (byte room, float last)> Openers = new();   // 窓を開いている人 → 部屋・最後に断った時刻
    private static readonly List<byte> HostDrop = new();   // ホストだけが使う (全員の端末の Drop と分ける)

    internal static bool CanCut(PlayerControl p, Vector2 core, float reach) =>
        PortKit.Alive(p) && !p.inVent && (p.GetTruePosition() - core).sqrMagnitude <= reach * reach;

    private static void HostAsk(PlayerControl sender, byte room, Op op, byte arg)
    {
        if (!sender) return;
        byte id = sender.PlayerId;
        if (op == Op.Leave) { Openers.Remove(id); return; }
        // 会議・追放・化物との戦いの間に届いた申し出は捨てる (窓はその間に閉じている・遅れて届いた物も通さない)
        if (MeetingHud.Instance || ExileController.Instance || Battle.Active) return;
        if (!Rooms.TryGetValue(room, out var r) || !r.Up || !CanCut(sender, r.At, CutLeave)) return;
        float now = Time.time;
        if (op == Op.Join)
        {
            // 開いた直後に断てないよう、開いた時刻を最後に断った時刻として控える
            if (!Openers.TryGetValue(id, out var o) || o.room != room) Openers[id] = (room, now);
            return;
        }
        if (op != Op.Sever) return;
        if (arg >= Taps || (r.Mask & 1 << arg) != 0 || !Openers.TryGetValue(id, out var op_) || op_.room != room || now - op_.last < SeverMin) return;
        Openers[id] = (room, now);
        byte mask = (byte)(r.Mask | 1 << arg);
        // 緊急のサボタージュの間は 1 本で枯れる (直す台を止めたまま、制限時間で負けが決まらないように)
        int need = Impostor.Abyss.CriticalSabotage() ? 1 : Taps;
        if (Count(mask) >= need)
        {
            EndCall.Send(room);
            OnEnd(room);
            return;
        }
        ChopCall.Send((room, mask));
        OnChop(room, mask);
    }

    private static int Count(byte m)
    {
        int n = 0;
        for (; m != 0; m &= (byte)(m - 1)) n++;
        return n;
    }

    private static void HostTick()
    {
        float now = Time.time;
        bool paused = MeetingHud.Instance || ExileController.Instance;
        HostDrop.Clear();
        foreach (var kv in Openers)
            if (!Rooms.TryGetValue(kv.Value.room, out var r) || !r.Up || !CanCut(PortKit.ById(kv.Key), r.At, CutLeave)) HostDrop.Add(kv.Key);
        foreach (var id in HostDrop) Openers.Remove(id);
        foreach (var r in Rooms.Values)
        {
            byte k = (byte)r.Room;
            if (!r.Up)
            {
                if (!paused && now >= r.RegrowAt) { GrowCall.Send(k); OnGrow(k); }
                continue;
            }
            bool worked = false;
            foreach (var kv in Openers) if (kv.Value.room == k) { worked = true; break; }
            if (worked || paused || r.Mask == 0) { r.IdleAt = now; continue; }
            if (now - r.IdleAt < IdleSec) continue;
            // 誰も断っていない: 断った根が 1 本生え直す (番号の大きい方から)
            r.IdleAt = now;
            byte mask = r.Mask;
            for (int i = Taps - 1; i >= 0; i--) if ((mask & 1 << i) != 0) { mask &= (byte)~(1 << i); break; }
            ChopCall.Send((k, mask));
            OnChop(k, mask);
        }
    }

    // ホスト: まだ部屋を配っていない場を配る (ホストが替わった時・スケルドから元のマップへ戻った時)
    internal static void HostRebind()
    {
        if (!Captive.Any || !AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
        // 配ると数え直し (Recount) が Buf を使うので、別の入れ物で回す
        Captive.HomeSites(RebindBuf);
        foreach (var (id, at) in RebindBuf) HostBind(id, at);
    }
    private static readonly List<(byte id, Vector2 at)> RebindBuf = new();

    // ホストが替わった: 断った根は全員が持っている。窓を開いている人は本人が送り直す
    internal static void OnHostChanged()
    {
        if (!Captive.Any) return;
        Openers.Clear();
        float now = Time.time;
        foreach (var r in Rooms.Values) r.IdleAt = now;
        var c = AmongUsClient.Instance;
        // 前のホストが配りそびれた場の部屋を配り直す
        if (c && c.AmHost) HostRebind();
        if (RootCutWindow.Room != 255) Ask(RootCutWindow.Room, Op.Join);
    }

    // ---- 全員: 配られた物 ----
    private static void OnChop(byte room, byte mask)
    {
        if (!Rooms.TryGetValue(room, out var r) || !r.Up) return;
        bool more = (mask & ~r.Mask) != 0;
        byte was = r.Mask;
        r.Mask = mask;
        Rewind.Undo(_ =>
        {
            if (!r.Up) return;
            r.Mask = was;
            r.IdleAt = Time.time;
            RootCutWindow.Changed(room);
        });
        // 太い根が断たれた音は周りにも届く (断っている人の居場所が分かる)。断った本人は窓の中で鳴らしている
        if (more && RootCutWindow.Room != room) Hearing.At("rootcut_sever", r.At.x, r.At.y, 9f, 0.7f, muffle: 5f);
        RootCutWindow.Changed(room);
    }

    private static void OnEnd(byte room)
    {
        if (!Rooms.TryGetValue(room, out var r) || !r.Up) return;
        byte was = r.Mask;
        Rewind.Undo(_ => Stand(r, was));
        r.Up = false;
        r.Mask = 0;
        r.RegrowAt = Time.time + RegrowSec;
        r.Art.Wither();
        Hearing.At("abyss_cut", r.At.x, r.At.y, 9f, 0.8f);
        Plugin.Logger.LogInfo($"[SiteRoots] cut {r.Room}");
        RootCutWindow.Gone(room);
    }

    private static void OnGrow(byte room)
    {
        if (!Rooms.TryGetValue(room, out var r) || r.Up) return;
        float due = r.RegrowAt;
        Rewind.Undo(shift =>
        {
            r.Up = false;
            r.Mask = 0;
            r.RegrowAt = due + shift / 1000f;
            r.Art.Wither();
            RootCutWindow.Gone(room);
        });
        Stand(r, 0);
        Plugin.Logger.LogInfo($"[SiteRoots] regrow {r.Room}");
    }

    // 根を生えた姿にする (mask = もう断たれている根)
    private static void Stand(Root r, byte mask)
    {
        r.Up = true;
        r.Shown = false;
        r.Mask = mask;
        r.IdleAt = Time.time;
        if (r.Art.Active) r.Art.Clear();   // 枯れきる前に生え直した時は、枯れかけの絵を下ろしてから這い出し直す
    }

    // ---- 自分の端末のボタン ----
    private static Lifespan _life;
    private static ModButton _button;
    private static byte _nearRoom = 255;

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
        RootCutWindow.Close();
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
                if (!r.Up || !CanCut(lp, r.At, (byte)r.Room == RootCutWindow.Room ? CutLeave : CutReach)) continue;
                float d = (lp.GetTruePosition() - r.At).sqrMagnitude;
                if (d < reachSq) { reachSq = d; near = r; }
            }
        }
        byte nearRoom = near != null ? (byte)near.Room : (byte)255;
        // 窓を開いたまま離れた・会議になった
        if (RootCutWindow.Room != 255 && nearRoom != RootCutWindow.Room) RootCutWindow.Close();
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
                if (_nearRoom != 255 && RootCutWindow.Show(_nearRoom)) Ask(_nearRoom, Op.Join);
                return false;
            });
        }
        _button?.ShowGauge(Count(near.Mask), Taps, null);
    }

    // 確かめ用: そばの根の窓を開く (ボタンを押したのと同じ)
    internal static bool DebugOpen()
    {
        if (_nearRoom == 255 || !RootCutWindow.Show(_nearRoom)) return false;
        Ask(_nearRoom, Op.Join);
        return true;
    }

    // 確かめ用 (ホスト): その人が窓を開いて、根 tap を断った事にする (最短の秒は確かめる)
    internal static void DebugSever(PlayerControl p, SystemTypes room, int tap)
    {
        HostAsk(p, (byte)room, Op.Join, 0);
        if (p && Openers.TryGetValue(p.PlayerId, out var o)) Openers[p.PlayerId] = (o.room, Time.time - SeverMin);
        HostAsk(p, (byte)room, Op.Sever, (byte)tap);
    }

    // 確かめ用: その部屋の at に根を生やす (この端末だけ・場や台とは関わらない)。もう一度呼ぶと前のは消える
    private static CreepField _debugField;
    internal static string DebugField(SystemTypes room, Vector2 at)
    {
        var pr = BattleBlight.RoomOf(room);
        if (!pr) return "ERR no room";
        _debugField ??= new CreepField("MrpSiteRootsTest");
        var core = pr.roomArea.OverlapPoint(at) ? CreepField.CoreSpot(at, pr) : at;   // ホストが場の芯を決めるのと同じ寄せ方
        _debugField.Grow(core, pr);
        return $"core={core.x:0.00},{core.y:0.00} {_debugField.Stat()}";
    }

    internal static void DebugFieldWither() => _debugField?.Wither();

    internal static string Stat()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"roots n={Rooms.Count} dying={Dying.Count} window={RootCutWindow.Room} near={_nearRoom} openers={Openers.Count}");
        foreach (var r in Rooms.Values)
            sb.Append($" [{r.Room} up={r.Up} at={r.At.x:0.00},{r.At.y:0.00} mask={r.Mask} regrow={(r.Up ? 0f : System.Math.Max(0f, r.RegrowAt - Time.time)):0.0} {r.Art.Stat()}]");
        return sb.ToString();
    }
}
