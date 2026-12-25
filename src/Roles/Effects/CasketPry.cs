using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 囚われた人が、自分の棺の釘を中から緩める (場が明かされてから化物との戦いが始まるまで・儀式の間も)。
//   棺のそばで【釘を緩める】を押すと力を溜め始め、目盛りが終わりに近い間にもう一度押すと釘が半分浮く。2 回で 1 本。早い・遅いと緩まない。
//   囚えた人は棺のそばで【釘を打つ】で 1 本ぶん打ち戻せる。音が響き、打つ間は動けない (そばにいる所を見られる)。
//   緩んだ分だけ、儀式で引き剥がす力が強くなり、戦いでは釘が抜けた所から棺を開ける作業が始まる。
// 囚われた人は誰に囚えられたかを知っているので、ほかの人へ伝わるのは緩んだ本数だけにする。
// 決めるのはホスト。本数は全員が持つので、ホストが替わってもそのまま続く
internal static class CasketPry
{
    internal const int Nails = 4, Full = Nails * 2;      // 半分ずつ数える
    internal static float PullBonusMax = 0.5f;           // 全部の棺が緩みきった時に、引き剥がす力に足す割合
    private const float SwingSec = 4.5f, From = 0.8f, To = 0.95f; // 溜める秒・合う所
    private const float RestSec = 2.5f, SlipSec = 4f;    // 緩んだ後・外した後の休み
    private const float HammerSec = 8f, HammerStill = 1.6f;
    private const float Reach = 1.1f, KnockRange = 6f, HammerRange = 16f;
    private const double PryMin = SwingSec * From + RestSec - 0.8, HammerMin = HammerSec - 0.8; // ホストが見る最短の間

    private static readonly Dictionary<byte, byte> Steps = new();       // 棺 (囚われた人の番号) → 緩んだ数 (0〜Full)・全員が持つ
    private static readonly Dictionary<byte, double> LastDone = new();  // ホスト: 人 → 最後に通した時刻

    private enum Op : byte { Pry, Hammer }
    private static readonly RemoteCall<(byte site, Op op)> Ask = new("Pry.Ask", Route.ToHost,
        (w, m) => { w.Write(m.site); w.Write((byte)m.op); }, r => (r.ReadByte(), (Op)r.ReadByte()), (s, m) => HostAsk(s, m.site, m.op), perSecond: 3);
    private static readonly RemoteCall<(byte site, byte steps)> StateCall = new("Pry.State", Route.HostToAll,
        (w, m) => { w.Write(m.site); w.Write(m.steps); }, r => (r.ReadByte(), r.ReadByte()), (_, m) => OnState(m.site, m.steps));

    internal static int Of(byte site) => Steps.TryGetValue(site, out byte n) ? n : 0;

    // 作業できる間か (会議・映像・乗り込み・戦いの間はできない)
    private static bool Calm => !MeetingHud.Instance && !ExileController.Instance && !Flight.Battle.Active && !Flight.FilmKit.On && !Flight.Voyage.On && !TimeRewind.Playing;

    // 引き剥がす力の倍率: by が囚えた人の、明かされた棺の緩みの平均
    internal static float PullMul(byte by)
    {
        Captive.Sites(by, Buf);
        if (Buf.Count == 0) return 1f;
        int sum = 0;
        foreach (var (id, _) in Buf) sum += Of(id);
        return 1f + PullBonusMax * sum / (Full * Buf.Count);
    }
    private static readonly List<(byte id, Vector2 at)> Buf = new();

    // ---- ホスト ----
    private static void HostAsk(PlayerControl p, byte site, Op op)
    {
        if (!p || p.Data == null || !Calm || !Captive.TrySite(site, out var at) || (p.GetTruePosition() - at).sqrMagnitude > 4f) return;
        int n = Of(site);
        if (op == Op.Pry ? p.PlayerId != site || n >= Full : !PortKit.Alive(p) || p.inVent || Captive.CaptorOf(site) != p.PlayerId || n == 0) return;
        double now = Flight.FlightWire.Mono();
        if (LastDone.TryGetValue(p.PlayerId, out double last) && now - last < (op == Op.Pry ? PryMin : HammerMin)) return;
        LastDone[p.PlayerId] = now;
        byte to = (byte)(op == Op.Pry ? n + 1 : System.Math.Max(0, n - 2));
        StateCall.Send((site, to));
        OnState(site, to);
    }

    // 化物との戦いが始まった: 緩んだ釘は抜けた所から始まる
    internal static void HostSeed()
    {
        foreach (var kv in Steps)
            if (kv.Value >= 2 && Captive.TrySite(kv.Key, out _)) CasketWork.HostLoosen(kv.Key, kv.Value / 2);
    }

    // ---- 全員 ----
    private static void OnState(byte site, byte steps)
    {
        if (!Captive.TrySite(site, out var at)) return;
        int was = Of(site);
        steps = System.Math.Min(steps, (byte)Full);
        if (steps == was) return;
        Rewind.Undo(_ => { if (Captive.Is(site)) Steps[site] = (byte)was; });
        Steps[site] = steps;
        if (steps < was) { Hearing.At("casket_slip", at.x, at.y, HammerRange, 1f, muffle: 5f); Hearing.At("casket_tap", at.x, at.y, HammerRange, 0.8f, muffle: 5f); }
        else Hearing.At(steps % 2 == 0 ? "casket_pull" : "casket_rise", at.x, at.y, KnockRange, 0.6f);
    }

    internal static void Forget(byte site) => Steps.Remove(site);

    internal static void Clear()
    {
        Steps.Clear();
        LastDone.Clear();
        DropButton();
        _lineLife?.Release();
        _lineLife = null;
        _line = null;
    }

    // ---- 自分の端末 ----
    private static Lifespan _life, _lineLife;
    private static ModButton _button;
    private static TaskNotice _line;
    private static string _lineText = "";
    private static int _kind = -1;                    // 0 = 緩める・1 = 打つ
    private static byte _near = 255;
    private static float _t0 = -1f, _restTo, _hammerTo;   // 溜め始めた時刻 (負 = 溜めていない)・次に押せる時刻
    private static int _label = -1;

    private static void DropButton()
    {
        _life?.Release();
        _life = null;
        _button = null;
        _kind = _label = -1;
        _near = 255;
        _t0 = -1f;
    }

    // 0.16 秒ごと (囚える役職の処理から)
    internal static void TickLocal()
    {
        TickLine();
        var me = PlayerControl.LocalPlayer;
        int kind = -1;
        byte near = 255;
        if (me && Calm)
        {
            var at = me.GetTruePosition();
            if (Captive.LocalHeld)
            {
                if (Of(me.PlayerId) < Full && Captive.TrySite(me.PlayerId, out var mine) && (mine - at).sqrMagnitude <= Reach * Reach) { kind = 0; near = me.PlayerId; }
            }
            else if (PortKit.Alive(me) && !me.inVent && !Impostor.Abyss.LocalBound && Steps.Count > 0)
            {
                Captive.Sites(me.PlayerId, Buf);
                foreach (var (id, p) in Buf)
                    if (Of(id) > 0 && (p - at).sqrMagnitude <= Reach * Reach) { kind = 1; near = id; break; }
            }
        }
        if (kind < 0) { if (_life != null) DropButton(); return; }
        _near = near;
        if (_life != null && !_life.IsDead && _kind == kind) return;
        DropButton();
        if (!Vanilla.Hud) return;
        _kind = kind;
        _near = near;
        _life = RoleState.Match.Child();
        _button = ModButton.Create(_life, ButtonIcons.Get("abyss_sacrifice"), new Text(kind == 0 ? "Pry.Start" : "Pry.Hammer"), 0f, () => { Press(); return false; }, ghost: kind == 0); // 囚われの人は幽霊の扱い
    }

    private static void Press()
    {
        float now = Time.time;
        if (_kind == 1)
        {
            if (now < _hammerTo) return;
            _hammerTo = now + HammerSec;
            Captive.HoldLocalStill(HammerStill);
            Send(_near, Op.Hammer);
            return;
        }
        if (now < _restTo) return;
        if (_t0 < 0f) { _t0 = now; Hearing.Self("casket_tap", 0.35f); return; }
        float k = (now - _t0) / SwingSec;
        if (k is >= From and <= To) { _t0 = -1f; _restTo = now + RestSec; Send(_near, Op.Pry); }
        else Slip();
    }

    private static void Slip()
    {
        _t0 = -1f;
        _restTo = Time.time + SlipSec;
        Hearing.Self("casket_slip", 0.4f);
    }

    private static void Send(byte site, Op op)
    {
        if (AmongUsClient.Instance.AmHost) HostAsk(PlayerControl.LocalPlayer, site, op); else Ask.Send((site, op));
    }

    // 毎フレーム: 目盛りと字 (字は変わった時だけ)
    internal static void Frame()
    {
        if (_button == null || _life == null || _life.IsDead) return;
        float now = Time.time, k = 0f;
        int label;
        if (_kind == 1)
        {
            label = 0;
            float left = _hammerTo - now;
            _button.SetUsable(left <= 0f);
            _button.ShowGauge(HammerSec - System.Math.Max(left, 0f), HammerSec, null);
        }
        else
        {
            bool rest = now < _restTo;
            if (_t0 >= 0f) k = (now - _t0) / SwingSec;
            if (k > 1f) { Slip(); k = 0f; rest = true; }
            label = rest ? 3 : _t0 < 0f ? 0 : k < From ? 1 : k <= To ? 2 : 1;
            _button.SetUsable(!rest);
            _button.ShowGauge(_t0 < 0f && !rest ? 1f : k, 1f, null); // 溜めていない間は明るい絵のまま
        }
        if (label == _label) return;
        _label = label;
        _button.SetLabel(new Text(_kind == 1 ? "Pry.Hammer" : label switch { 1 => "Pry.Wait", 2 => "Pry.Now", 3 => "Pry.Rest", _ => "Pry.Start" }));
    }

    // 全員のタスク一覧の行: 緩んだ棺の部屋と本数
    private static void TickLine()
    {
        string s = "";
        if (Calm && !Flight.Arena.Active)
            foreach (var kv in Steps)
            {
                if (kv.Value < 2 || !Captive.TrySite(kv.Key, out var at)) continue;
                var room = Terrain.TerrainDamage.RoomAt(at);
                string name = room ? Flight.BattleBlight.RoomName(room.RoomId) : new Text("Pry.Hall");
                s += $"{(s.Length > 0 ? "・" : "")}{name} {kv.Value / 2}/{Nails}";
            }
        if (s.Length == 0 && _line == null) return;
        if (_line == null || _lineLife == null || _lineLife.IsDead)
        {
            _lineLife = RoleState.Match.Child();
            _line = new TaskNotice(_lineLife, new Color(0.86f, 0.8f, 0.66f));
            _lineText = "";
        }
        if (s == _lineText) { _line.Keep(s.Length > 0); return; }
        _lineText = s;
        _line.Set(s.Length > 0, s.Length > 0 ? new Text("Pry.Line").With("rooms", s).ToString() : null);
    }

    // 確かめ用
    internal static void HostSet(byte site, int steps) { StateCall.Send((site, (byte)steps)); OnState(site, (byte)steps); }
    internal static void DebugPress() => Press();
    internal static string Describe() => $"pry[{string.Join(" ", Buffer())}] kind={_kind} t={(_t0 < 0f ? -1f : (Time.time - _t0) / SwingSec):0.00} label={_label}";
    private static IEnumerable<string> Buffer() { foreach (var kv in Steps) yield return $"{kv.Key}={kv.Value}"; }
}
