using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 生贄の棺を開ける作業 (化物との戦いの間)。窓の中の操作は CasketWindow、ここは全員で同じ進みを持つ所。
//   棺は左右の 2 側に分かれ、側ごとに根 2 本と釘 3 本。根をほどくとその側の釘が抜ける。全部済むと蓋をずらせる。
//   1 つの棺には 2 人まで (2 人の時は側を分ける。蓋は 2 人で押すと倍速い)。済んだ手順は残り、途中の手順は各自の手元だけの物
//   根は、誰も作業していないまま RegrowSec 秒経つたびに 1 本ずつ生え直す
//   囚われた本人は中から叩ける: 次に抜ける釘がしばらく光り、合う所が広がる
// 決めるのはホスト。1 つ終えるたびに客が申し出て、ホストが間隔を確かめて配る
internal static class CasketWork
{
    internal const int Roots = 4, Nails = 6, NailOut = 2;
    internal static float LidSec = 8f, RegrowSec = 20f, TapSec = 4f, KickEvery = 18f;
    private const float Reach = 1.1f, Leave = 1.9f, NoiseRange = 16f, NearRange = 6f;
    internal const float PushEvery = 0.6f;             // 押している間に送り直す間
    private const double PushLease = 1.5;
    private const double PeelMin = 1.2, SnapMin = 0.3, NailMin = 0.35; // 1 手順に掛かる最短の秒 (ホストが見る)

    internal sealed class State
    {
        public byte Site;
        public byte RootsGone;                         // 4 ビット (0・1 = 左の側 / 2・3 = 右の側)
        public readonly byte[] Nail = new byte[Nails]; // 0 = 刺さっている・1 = 浮いた・2 = 抜けた (0〜2 = 左 / 3〜5 = 右)
        public float Lid;
        public byte A = 255, B = 255;                  // 左の側の人・右の側の人
        public float TapAt = -99f;                     // 最後に中から叩かれた時刻 (各自の時計)
        // ホストだけ
        public double PushA, PushB;                    // この時刻まで蓋を押している (押している間は客が送り直す。離した知らせが落ちても、ホストが替わっても止まらない・進み続けない)
        public double IdleAt;
        public byte SentLid;

        public bool RootGone(int i) => (RootsGone & (1 << i)) != 0;
        public bool SideOpen(int side) => RootGone(side * 2) && RootGone(side * 2 + 1);
        public bool SideDone(int side) => SideOpen(side) && Nail[side * 3] == NailOut && Nail[side * 3 + 1] == NailOut && Nail[side * 3 + 2] == NailOut;
        public bool Ready => SideDone(0) && SideDone(1);
        public int Workers => (A != 255 ? 1 : 0) + (B != 255 ? 1 : 0);
        public bool Has(byte pid) => A == pid || B == pid;
        public bool Tapped => Time.time - TapAt < TapSec;

        // その側で次に抜ける釘 (ほかの釘はまだ固い)。順番は棺ごとに違う
        public int Loose(int side)
        {
            int o = (Site * 5 + side * 3 + 1) % 6;
            for (int k = 0; k < 3; k++)
            {
                int n = side * 3 + (Order[o] >> (k * 2) & 3);
                if (Nail[n] != NailOut) return n;
            }
            return -1;
        }
    }

    private static readonly int[] Order = { 0 | 1 << 2 | 2 << 4, 0 | 2 << 2 | 1 << 4, 1 | 0 << 2 | 2 << 4, 1 | 2 << 2 | 0 << 4, 2 | 0 << 2 | 1 << 4, 2 | 1 << 2 | 0 << 4 };

    // 申し出の種類
    internal enum Op : byte { Join, Leave, Peel, Snap, NailUp, NailFree, NailSlip, Push, Release, Tap }

    private static readonly Dictionary<byte, State> All = new();   // 棺 (囚われた人の番号) → 進み
    private static readonly Dictionary<byte, double> LastStep = new(), LastTap = new();
    private static readonly List<(byte id, Vector2 at)> Buf = new();
    private static readonly List<byte> Gone = new();
    private static readonly Dictionary<byte, (byte site, double at)> Bots = new(); // 確かめ用: 自動で作業する人
    private static double _kickAt;

    internal static State Find(byte site) => All.TryGetValue(site, out var s) ? s : null;
    private static State Get(byte site)
    {
        if (All.TryGetValue(site, out var s)) return s;
        return All[site] = new State { Site = site, IdleAt = Now };
    }

    private static double Now => Flight.FlightWire.Mono();
    private static bool AmHost => AmongUsClient.Instance && AmongUsClient.Instance.AmHost;

    private static readonly RemoteCall<(byte site, Op op, byte arg)> Ask = new("Casket.Ask", Route.ToHost,
        (w, m) => { w.Write(m.site); w.Write((byte)m.op); w.Write(m.arg); }, r => (r.ReadByte(), (Op)r.ReadByte(), r.ReadByte()),
        (s, m) => HostAsk(s, m.site, m.op, m.arg), perSecond: 12);
    private static readonly RemoteCall<(byte site, byte roots, ushort nails, byte lid, byte a, byte b)> StateCall = new("Casket.State", Route.HostToAll,
        (w, m) => { w.Write(m.site); w.Write(m.roots); w.Write(m.nails); w.Write(m.lid); w.Write(m.a); w.Write(m.b); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadUInt16(), r.ReadByte(), r.ReadByte(), r.ReadByte()), (_, m) => OnState(m));
    // 音と合図 (0 = 根が外れた・1 = 根がちぎれた・2 = 釘が浮いた・3 = 釘が抜けた・4 = 釘が打ち戻った・5 = 中から叩いた・6 = 蓋が開いた・7 = 揺れで手が離れた)
    private static readonly RemoteCall<(byte site, byte cue, byte who)> CueCall = new("Casket.Cue", Route.HostToAll,
        (w, m) => { w.Write(m.site); w.Write(m.cue); w.Write(m.who); }, r => (r.ReadByte(), r.ReadByte(), r.ReadByte()), (_, m) => OnCue(m.site, m.cue, m.who));

    internal static void Send(byte site, Op op, byte arg = 0)
    {
        if (AmHost) HostAsk(PlayerControl.LocalPlayer, site, op, arg); else Ask.Send((site, op, arg));
    }

    internal static bool CanWork(PlayerControl p) =>
        Flight.Battle.Active && PortKit.Alive(p) && !PortKit.IsImpostor(p) && p.PlayerId != Flight.Battle.AbyssId && p.PlayerId != Flight.Battle.SeatPid && !p.inVent;

    private static bool Near(PlayerControl p, Vector2 at, float reach) => p && (p.GetTruePosition() - at).sqrMagnitude <= reach * reach;

    // ---- ホスト ----

    private static void HostAsk(PlayerControl p, byte site, Op op, byte arg)
    {
        if (!p || !Flight.Battle.Active || !Captive.TrySite(site, out var at)) return;
        byte pid = p.PlayerId;
        double now = Now;
        if (TimeRewind.Playing && op != Op.Leave) return;
        if (op == Op.Tap)
        {
            // 叩けるのは自分の棺の中の人だけ
            if (pid != site || !Captive.Is(pid) || (LastTap.TryGetValue(pid, out double t) && now - t < 1.0)) return;
            LastTap[pid] = now;
            Cue(site, 5, pid);
            return;
        }
        var s = Get(site);
        if (op == Op.Leave) { Drop(s, pid); return; }
        // 根の侵食の部屋の棺には手が出せない (作業していた人も手が離れる)
        if (!CanWork(p) || !Near(p, at, Leave) || Flight.BattleBlight.Blocks(at)) { Drop(s, pid); return; }
        if (op == Op.Join)
        {
            if (s.Has(pid)) return;
            foreach (var o in All.Values) Drop(o, pid);
            // 空いている側のうち、まだ済んでいない方へ
            if (s.A == 255 && (s.B != 255 || !s.SideDone(0) || s.SideDone(1))) s.A = pid;
            else if (s.B == 255) s.B = pid;
            else return;
            Share(s);
            return;
        }
        if (!s.Has(pid)) return;
        if (op is Op.Push or Op.Release)
        {
            double until = op == Op.Push && s.Ready ? now + PushLease : 0;
            if (s.A == pid) s.PushA = until; else s.PushB = until;
            return;
        }
        if (arg >= (op is Op.Peel or Op.Snap ? Roots : Nails)) return;
        int side = op is Op.Peel or Op.Snap ? arg / 2 : arg / 3;
        // 2 人の時は自分の側だけ (相手の側が空いていれば両方できる)
        byte other = side == 0 ? s.A : s.B;
        if (other != 255 && other != pid) return;
        double min = op == Op.Peel ? PeelMin : op == Op.Snap ? SnapMin : NailMin;
        if (LastStep.TryGetValue(pid, out double last) && now - last < min) return;
        switch (op)
        {
            case Op.Peel or Op.Snap:
                if (s.RootGone(arg)) return;
                s.RootsGone |= (byte)(1 << arg);
                Cue(site, op == Op.Snap ? (byte)1 : (byte)0, pid);
                break;
            case Op.NailUp or Op.NailFree:
                if (!s.SideOpen(side) || s.Nail[arg] == NailOut) return;
                s.Nail[arg] = op == Op.NailFree ? (byte)NailOut : (byte)(s.Nail[arg] + 1);
                Cue(site, s.Nail[arg] == NailOut ? (byte)3 : (byte)2, pid);
                break;
            case Op.NailSlip:
                if (!s.SideOpen(side) || s.Nail[arg] == NailOut) return;
                if (s.Nail[arg] > 0) s.Nail[arg]--;
                Cue(site, 4, pid);
                break;
            default: return;
        }
        LastStep[pid] = now;
        Share(s);
    }

    // ホスト: 戦いの始まりに、中から緩めてあった分の釘を抜いておく (左右から 1 本ずつ)
    internal static void HostLoosen(byte site, int nails)
    {
        var s = Get(site);
        for (int k = 0; k < nails && k < Nails; k++)
        {
            int n = s.Loose(k % 2);
            if (n >= 0) s.Nail[n] = NailOut;
        }
        Share(s);
    }

    private static void Drop(State s, byte pid)
    {
        if (!s.Has(pid)) return;
        if (s.A == pid) { s.A = 255; s.PushA = 0; } else { s.B = 255; s.PushB = 0; }
        if (s.Workers == 0) s.IdleAt = Now;
        Share(s);
    }

    private static void Share(State s)
    {
        int n = 0;
        for (int i = 0; i < Nails; i++) n |= s.Nail[i] << (i * 2);
        s.SentLid = (byte)Mathf.Clamp(Mathf.RoundToInt(s.Lid * 200f), 0, 200);
        StateCall.Send((s.Site, s.RootsGone, (ushort)n, s.SentLid, s.A, s.B));
        Look(s);
    }

    // ---- 時戻し (ホスト): 棺ごとの進み ----
    internal static List<Flight.BattleRewind.CasketSave> HostSave()
    {
        if (All.Count == 0) return null;
        var list = new List<Flight.BattleRewind.CasketSave>(All.Count);
        foreach (var s in All.Values)
        {
            int n = 0;
            for (int i = 0; i < Nails; i++) n |= s.Nail[i] << (i * 2);
            list.Add(new Flight.BattleRewind.CasketSave { Site = s.Site, Roots = s.RootsGone, Nails = (ushort)n, Lid = (byte)Mathf.Clamp(Mathf.RoundToInt(s.Lid * 200f), 0, 200) });
        }
        return list;
    }

    // 控えに無い棺は手付かずに戻す。作業していた人の手は離れる (もう一度開ければ続きから)
    internal static void HostRestore(List<Flight.BattleRewind.CasketSave> saved)
    {
        if (saved != null)
            foreach (var c in saved) if (Captive.TrySite(c.Site, out _)) Get(c.Site);
        foreach (var s in All.Values)
        {
            Flight.BattleRewind.CasketSave from = default;
            if (saved != null) foreach (var c in saved) if (c.Site == s.Site) from = c;
            s.RootsGone = from.Roots;
            for (int i = 0; i < Nails; i++) s.Nail[i] = (byte)(from.Nails >> (i * 2) & 3);
            s.Lid = from.Lid / 200f;
            s.A = s.B = 255;
            s.PushA = s.PushB = 0;
            s.IdleAt = Now;
            Share(s);
        }
    }

    private static void Cue(byte site, byte cue, byte who)
    {
        CueCall.Send((site, cue, who));
        OnCue(site, cue, who);
    }

    // ホスト: 戦いの間、dt 秒ごとに (Abyss の処理から)
    internal static void HostTick(float dt)
    {
        if (TimeRewind.Playing) return;
        double now = Now;
        TickBots(now);
        Gone.Clear();
        foreach (var kv in All)
        {
            var s = kv.Value;
            if (!Captive.TrySite(s.Site, out var at)) { Gone.Add(kv.Key); continue; }
            if (s.A != 255 && !(CanWork(PortKit.ById(s.A)) && Near(PortKit.ById(s.A), at, Leave))) Drop(s, s.A);
            if (s.B != 255 && !(CanWork(PortKit.ById(s.B)) && Near(PortKit.ById(s.B), at, Leave))) Drop(s, s.B);
            if (Flight.BattleBlight.Blocks(at)) { if (s.A != 255) Drop(s, s.A); if (s.B != 255) Drop(s, s.B); }
            if (MeetingHud.Instance) { s.IdleAt = now; continue; }
            int push = (now < s.PushA ? 1 : 0) + (now < s.PushB ? 1 : 0);
            if (push > 0 && s.Ready)
            {
                s.Lid = Mathf.Min(1f, s.Lid + dt * push / Mathf.Max(LidSec, 0.5f));
                if (s.Lid >= 1f) { Gone.Add(kv.Key); continue; }
                if (Mathf.Abs(s.Lid * 200f - s.SentLid) >= 6f) Share(s);
            }
            if (s.Workers > 0) { s.IdleAt = now; continue; }
            // 誰もいない間に根が生え直す (蓋をずらし始めた棺には生えない)
            if (s.RootsGone != 0 && s.Lid <= 0f && now - s.IdleAt >= RegrowSec)
            {
                s.IdleAt = now;
                for (int i = Roots - 1; i >= 0; i--)
                    if (s.RootGone(i)) { s.RootsGone &= (byte)~(1 << i); break; }
                Share(s);
            }
        }
        foreach (byte site in Gone)
        {
            bool open = All[site].Lid >= 1f;
            All.Remove(site);
            if (!open) continue;
            Plugin.Logger.LogInfo($"[Abyss] casket open {site}");
            Cue(site, 6, 255);
            Flight.Battle.HostSever();
            Captive.HostFree(site);
        }
    }

    // ホスト: 化物の噛みつきで船が揺れた。作業している棺を 1 つ選んで手を離させる。その棺のある所を返す (間を空けるので、続けては起きない)
    internal static bool HostShake(out Vector2 at)
    {
        at = default;
        double now = Now;
        if (now < _kickAt) return false;
        State pick = null;
        foreach (var s in All.Values)
            if (s.Workers > 0 && (pick == null || s.Workers > pick.Workers)) pick = s;
        if (pick == null || !Captive.TrySite(pick.Site, out at)) return false;
        _kickAt = now + KickEvery;
        pick.A = pick.B = 255;
        pick.PushA = pick.PushB = 0;
        pick.IdleAt = now;
        Cue(pick.Site, 7, 255);
        Share(pick);
        return true;
    }

    // ---- 全員 ----

    private static void OnState((byte site, byte roots, ushort nails, byte lid, byte a, byte b) m)
    {
        if (!Flight.Battle.Active) return;
        var s = Get(m.site);
        s.RootsGone = m.roots;
        for (int i = 0; i < Nails; i++) s.Nail[i] = (byte)Mathf.Min(m.nails >> (i * 2) & 3, NailOut);
        s.Lid = m.lid / 200f;
        s.A = m.a;
        s.B = m.b;
        if (s.Workers > 0) s.IdleAt = Now;
        Look(s);
    }

    // 外から見える棺の姿 (作業のふりをしても進まないので、見れば分かる)
    private static void Look(State s)
    {
        int gone = System.Numerics.BitOperations.PopCount(s.RootsGone);
        CoffinArt.SetStage(s.Site, s.Lid > 0.02f ? 3 : gone == Roots ? 2 : gone > 0 ? 1 : 0);
    }

    private static void OnCue(byte site, byte cue, byte who)
    {
        if (!Captive.TrySite(site, out var at)) return;
        var lp = PlayerControl.LocalPlayer;
        // 窓を開いている人は手元で鳴らした音があるので、自分の分は重ねない
        bool mine = lp && lp.PlayerId == who && cue != 5;
        switch (cue)
        {
            case 0: if (!mine) Hearing.At("casket_peel", at.x, at.y, NearRange, 0.5f); break;
            case 1: if (!mine) Hearing.At("casket_snap", at.x, at.y, NoiseRange, 0.95f, muffle: 5f); break;
            case 2: if (!mine) Hearing.At("casket_rise", at.x, at.y, NearRange, 0.45f); break;
            case 3: if (!mine) Hearing.At("casket_pull", at.x, at.y, NearRange, 0.55f); break;
            case 4: if (!mine) Hearing.At("casket_slip", at.x, at.y, NearRange + 2f, 0.6f); break;
            case 5:
                Get(site).TapAt = Time.time;
                Hearing.At("casket_tap", at.x, at.y, NearRange, 0.7f);
                break;
            case 6:
                Hearing.At("casket_open", at.x, at.y, NearRange + 3f, 0.8f);
                CasketWindow.Opened(site);
                break;
            case 7: CasketWindow.Shaken(site); break;
        }
    }

    // 囚われの人が戻った (棺が消えた): 進みを残さない (同じ人がもう一度囚われた時に、前の棺の姿で始まらない)
    internal static void Forget(byte site)
    {
        All.Remove(site);
        CasketWindow.Opened(site);
    }

    internal static void Clear()
    {
        CasketWindow.Close();
        All.Clear();
        LastStep.Clear();
        LastTap.Clear();
        Bots.Clear();
        _kickAt = 0;
        _tapped = -99f;
        DropButton();
    }

    internal static bool Busy => CasketWindow.Open;

    // ---- 自分の端末のボタン ----

    private static Lifespan _life;
    private static ModButton _button;
    private static int _kind = -1; // 0 = 棺を開ける・1 = 中から叩く
    private static byte _near = 255;
    private static float _tapped = -99f;

    private static void DropButton()
    {
        _life?.Release();
        _life = null;
        _button = null;
        _kind = -1;
        _near = 255;
    }

    // 0.1〜0.2 秒ごと (Abyss の処理から)
    internal static void TickLocal()
    {
        if (!Flight.Battle.Active)
        {
            if (_life != null || All.Count > 0 || CasketWindow.Open) Clear();
            return;
        }
        var me = PlayerControl.LocalPlayer;
        int kind = -1;
        byte near = 255;
        if (me && !MeetingHud.Instance)
        {
            if (CanWork(me))
            {
                Captive.Sites(Flight.Battle.AbyssId, Buf);
                foreach (var (id, at) in Buf)
                    if (Near(me, at, CasketWindow.Site == id ? Leave : Reach) && !Flight.BattleBlight.Blocks(at)) { near = id; kind = 0; break; }
            }
            else if (Captive.LocalHeld && Captive.TrySite(me.PlayerId, out var mine) && Near(me, mine, Reach)) { near = me.PlayerId; kind = 1; }
        }
        if (CasketWindow.Open && (kind != 0 || near != CasketWindow.Site)) CasketWindow.Close();
        if (kind < 0) { if (_life != null) DropButton(); return; }
        _near = near;
        if (_life == null || _life.IsDead || _kind != kind)
        {
            DropButton();
            if (!Vanilla.Hud) return;
            _kind = kind;
            _near = near;
            _life = RoleState.Match.Child();
            _button = ModButton.Create(_life, ButtonIcons.Get("abyss_sacrifice"), new Text(kind == 0 ? "Casket.Open" : "Casket.Tap"), 0f, () =>
            {
                if (_kind == 1)
                {
                    if (Time.time - _tapped < 1.1f) return false;
                    _tapped = Time.time;
                    Send(_near, Op.Tap);
                }
                else if (!CasketWindow.Open)
                {
                    var s = Find(_near);
                    if (s != null && s.Workers >= 2 && !s.Has(PlayerControl.LocalPlayer.PlayerId)) { PortKit.Notice(new Text("Casket.Full")); return false; }
                    if (CasketWindow.Show(_near)) Send(_near, Op.Join);
                }
                return false;
            }, ghost: kind == 1); // 囚われの人は幽霊の HUD なので、幽霊用にしないとボタンが出ない
        }
    }

    // ---- 確かめ用 ----

    // 中から叩く (ホストは、囚われているダミーの分も出せる)
    internal static void DebugTap(byte site)
    {
        if (AmHost) HostAsk(PortKit.ById(site), site, Op.Tap, 0); else Send(site, Op.Tap);
    }

    // ホスト: その人に、決まった間で 1 手順ずつ進めさせる (site = 255 でやめる)
    internal static void HostBot(byte pid, byte site)
    {
        if (site == 255) { if (Bots.Remove(pid, out var b)) HostAsk(PortKit.ById(pid), b.site, Op.Leave, 0); return; }
        Bots[pid] = (site, Now + 2.0);
        HostAsk(PortKit.ById(pid), site, Op.Join, 0);
    }

    private static readonly List<byte> BotBuf = new();
    private static void TickBots(double now)
    {
        if (Bots.Count == 0) return;
        BotBuf.Clear();
        foreach (byte k in Bots.Keys) BotBuf.Add(k);
        foreach (byte pid in BotBuf)
        {
            var (site, at) = Bots[pid];
            var s = Find(site);
            var p = PortKit.ById(pid);
            if (s == null || !p) { Bots.Remove(pid); continue; }
            if (now < at) continue;
            Bots[pid] = (site, now + 2.0);
            if (!s.Has(pid)) { HostAsk(p, site, Op.Join, 0); continue; }
            if (s.Ready) { HostAsk(p, site, Op.Push, 0); continue; }
            for (int side = 0; side < 2; side++)
            {
                byte o = side == 0 ? s.A : s.B;
                if (o != 255 && o != pid || s.SideDone(side)) continue;
                int root = !s.RootGone(side * 2) ? side * 2 : !s.RootGone(side * 2 + 1) ? side * 2 + 1 : -1;
                if (root >= 0) HostAsk(p, site, Op.Peel, (byte)root);
                else HostAsk(p, site, Op.NailFree, (byte)s.Loose(side));
                break;
            }
        }
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var s in All.Values)
            sb.Append($"casket[{s.Site} roots={s.RootsGone:X} nails={string.Join("", s.Nail)} lid={s.Lid:0.00} a={s.A} b={s.B} loose={s.Loose(0)}/{s.Loose(1)} tap={s.Tapped}] ");
        return sb.Append($"window={CasketWindow.Describe()} button={_kind}").ToString();
    }
}
