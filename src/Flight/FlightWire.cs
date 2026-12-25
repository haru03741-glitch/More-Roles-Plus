using System;
using System.Diagnostics;
using Hazel;
using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の通信。
//   状態 (操縦している人 → 全員・信頼なし・本編の RPC 番号 Rpc.FlightState): 時刻・位置・速さ・向き・主砲の斉射の通し番号。
//     発射は状態に載せる (斉射ごとに信頼ありで送ると、MRP の電文の予算 (Remote.RateLimit) を 1 人で使い切る)。
//     受け手の弾は見た目だけなので、欠けても勝ち負けは変わらない。
//   当たり (撃った人 → ホスト・信頼あり): 撃った人の画面で当たった物を当たりにする。ホストが耐久を持ち、ありえない当たりは捨てて配る。
//   試合の時刻: ホストの時計との差を往復で測る (往復の短い標本を使う)。
// 船の番号は端末ごとに違う (自分は 0)。電文の中では PlayerId で呼ぶ。
internal static class FlightWire
{
    // ---- 時計 ----
    private static readonly double TickToSec = 1.0 / Stopwatch.Frequency;
    internal static double Mono() => Stopwatch.GetTimestamp() * TickToSec;

    private static double _clockOff;         // ホストの試合の時刻 - 手元の試合の時刻
    private static double _clockRtt = 1e9;   // 今の差を測った往復
    private static double _clockAt = -1e9;   // 今の差を測った手元の時刻
    private static int _clockHost = -1;      // 差を測った時のホスト
    private static double _pingNext;
    private static int _pingBurst;
    internal static bool ClockReady => AmongUsClient.Instance && (AmongUsClient.Instance.AmHost || _clockHost == AmongUsClient.Instance.HostId);
    internal static double MatchNow()
    {
        var c = AmongUsClient.Instance;
        double t = Mono() - PingBase;
        return c && !c.AmHost && _clockHost == c.HostId ? t + _clockOff : t;
    }

    private static readonly RemoteCall<float> PingCall = new("Flight.Ping", Route.ToHost,
        (w, t) => w.Write(t), r => r.ReadSingle(), OnPing, Delivery.Queued, perSecond: 8);
    private static readonly RemoteCall<(float, float)> PongCall = new("Flight.Pong", Route.HostToAll,
        (w, v) => { w.Write(v.Item1); w.Write(v.Item2); }, r => (r.ReadSingle(), r.ReadSingle()), OnPong);

    // 時刻は float で送るので、起動からの秒にする (端末の起動からの秒だと float の細かさが足りない)
    private static readonly double PingBase = Mono();

    private static void OnPing(PlayerControl sender, float t)
    {
        if (!sender) return;
        PongCall.Send((t, (float)(Mono() - PingBase)), sender.OwnerId);
    }

    private static void OnPong(PlayerControl sender, (float sent, float hostT) v)
    {
        var c = AmongUsClient.Instance;
        if (!c || c.AmHost) return;
        double now = Mono();
        double rtt = now - (PingBase + v.sent);
        if (rtt < 0 || rtt > 5) return;
        // 往復が短いほど片道の見積もり (往復の半分) の誤差が小さい。古い標本は少し長くても入れ替える (時計のずれを追う)
        bool host = _clockHost != c.HostId;
        if (host || rtt <= _clockRtt * 1.25 || now - _clockAt > 20)
        {
            _clockOff = v.hostT + rtt * 0.5 - (now - PingBase);
            _clockRtt = rtt;
            _clockAt = now;
            _clockHost = c.HostId;
        }
    }

    private static void TickClock(double now, AmongUsClient c)
    {
        if (c.AmHost || !Arena.Active || Spar.On) return; // 練習は何も送らない
        if (_clockHost != c.HostId && _pingBurst == 0) _pingBurst = 5;
        if (now < _pingNext) return;
        PingCall.Send((float)(now - PingBase));
        if (_pingBurst > 0) { _pingBurst--; _pingNext = now + 0.25; }
        else _pingNext = now + 5;
    }

    // ---- 状態 ----
    internal const int StateBytes = 44;
    private const byte Version = 3;
    internal static int HzOverride; // 0 = 鯖で決める
    internal static int SendHz { get; private set; } = 20;
    // 送る頻度を決め直す (3D に入る時・確かめ用に替えた時)
    internal static void RefreshHz() => SendHz = HzOverride > 0 ? HzOverride : ServerKind.IsOfficial() ? 8 : 20;
    // 補間の遅れ = 送る間隔の 1.6 倍 + 揺れの分 (20Hz で 0.12 秒・8Hz で 0.24 秒)
    internal static float InterpDelay => 1.6f / SendHz + 0.04f;

    private static readonly byte[] Buf = new byte[StateBytes];
    private static double _sendNext;
    private static byte _fireSeq, _bigBits, _life;
    internal static int Sent, Received, Rejected;

    // 自分の船が主砲を 1 斉射した (Arena.HandleEvents から斉射ごとに 1 回)
    internal static void NoteFire(bool big)
    {
        _fireSeq++;
        _bigBits = (byte)((_bigBits << 1) | (big ? 1 : 0));
    }

    // 自分の船を出し直した (入った時・落ちて戻った時)。受け手とホストはこの番号の変化で出し直しと耐久の満タンを知る
    internal static void NoteSpawn() => _life++;

    internal static void Pack(byte[] b, float t, int model, int team, Vector3 p, Vector3 v, Quaternion q, float dodge = 0f)
    {
        b[0] = Version;
        PutF(b, 1, t);
        b[5] = (byte)model; b[6] = (byte)team; b[7] = _life; b[8] = _fireSeq; b[9] = _bigBits;
        PutF(b, 10, p.x); PutF(b, 14, p.y); PutF(b, 18, p.z);
        PutF(b, 22, v.x); PutF(b, 26, v.y); PutF(b, 30, v.z);
        PackQuat(b, 34, q);
        // 横転の回避の残り (1/50 秒・最上位ビット = 左)。撃つ側の画面でも回避の間は弾を弾くように
        int dt = Math.Min(127, (int)MathF.Round(MathF.Abs(dodge) * 50f));
        b[41] = (byte)(dt | (dodge < 0 ? 0x80 : 0));
        // 化物の顎の開きと舌の伸び (受け手の部品を動かし、ホストが弱点の倍率を決める)
        b[42] = model == 1 ? Monster.JawByte : (byte)0;
        b[43] = model == 1 ? Monster.TongueByte : (byte)0;
    }

    private static unsafe void PutF(byte[] b, int at, float f) { uint u = *(uint*)&f; b[at] = (byte)u; b[at + 1] = (byte)(u >> 8); b[at + 2] = (byte)(u >> 16); b[at + 3] = (byte)(u >> 24); }
    private static unsafe float GetF(byte[] b, int at) { uint u = (uint)(b[at] | b[at + 1] << 8 | b[at + 2] << 16 | b[at + 3] << 24); return *(float*)&u; }

    // 四元数は一番大きい成分を落として残り 3 つを 16bit で (落とした成分は単位の長さから戻す・符号は正に揃える)
    private const float QRange = 0.70710678f;
    private static void PackQuat(byte[] b, int at, Quaternion q)
    {
        float x = q.x, y = q.y, z = q.z, w = q.w;
        float ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z), aw = Math.Abs(w);
        int big = 0; float m = ax;
        if (ay > m) { big = 1; m = ay; }
        if (az > m) { big = 2; m = az; }
        if (aw > m) { big = 3; }
        float s = (big == 0 ? x : big == 1 ? y : big == 2 ? z : w) < 0 ? -1f : 1f;
        float a, c, d;
        if (big == 0) { a = y; c = z; d = w; } else if (big == 1) { a = x; c = z; d = w; } else if (big == 2) { a = x; c = y; d = w; } else { a = x; c = y; d = z; }
        b[at] = (byte)big;
        PutQ(b, at + 1, a * s); PutQ(b, at + 3, c * s); PutQ(b, at + 5, d * s);
    }

    private static void PutQ(byte[] b, int at, float v)
    {
        float u = (Math.Clamp(v, -QRange, QRange) / QRange + 1f) * 0.5f;
        ushort n = (ushort)MathF.Round(u * 65535f);
        b[at] = (byte)n; b[at + 1] = (byte)(n >> 8);
    }

    private static float GetQ(byte[] b, int at) => ((b[at] | b[at + 1] << 8) / 65535f * 2f - 1f) * QRange;

    private static Quaternion UnpackQuat(byte[] b, int at)
    {
        int big = b[at] & 3;
        float a = GetQ(b, at + 1), c = GetQ(b, at + 3), d = GetQ(b, at + 5);
        float e = MathF.Sqrt(Math.Max(0f, 1f - a * a - c * c - d * d));
        var q = big == 0 ? new Quaternion(e, a, c, d) : big == 1 ? new Quaternion(a, e, c, d) : big == 2 ? new Quaternion(a, c, e, d) : new Quaternion(a, c, d, e);
        float n = MathF.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return n > 1e-6f ? new Quaternion(q.x / n, q.y / n, q.z / n, q.w / n) : Quaternion.identity;
    }

    internal static bool SendDue => Mono() >= _sendNext;
    // 載せる時刻の起点 = 3D に入った時 (float の細かさを保つ。入るたびに出し直しの番号も変わり、受け手は差を取り直す)
    private static double _timeBase;
    internal static void OnEnter() => _timeBase = Mono();

    // 自分の船の状態を送る (Arena.Tick のシムの後・SendDue の時だけ)。
    // 載せる時刻は自分の時計のまま (ホストとの差を足すと、測り直すたびに時刻が飛び、受け手が古い状態として捨てる)。
    // 受け手は送り手ごとに手元の時刻との差を取るので、時刻を合わせなくてよい
    internal static void SendState(Vector3 p, Vector3 v, Quaternion q, int model, int team, float dodge)
    {
        double now = Mono();
        double iv = 1.0 / SendHz;
        _sendNext = now - _sendNext > iv ? now + iv : _sendNext + iv;
        Pack(Buf, (float)(now - _timeBase), model, team, p, v, q, dodge);
        if (LoopOn) Loop(Buf, now);
        var c = AmongUsClient.Instance;
        var lp = PlayerControl.LocalPlayer;
        if (!c || !lp || c.NetworkMode == NetworkModes.FreePlay || Rpc.Cut(c)) return;
        var w = c.StartRpcImmediately(lp.NetId, Rpc.FlightState, SendOption.None, -1);
        w.Write((byte)StateBytes);
        for (int i = 0; i < StateBytes; i++) w.Write(Buf[i]);
        c.FinishRpcImmediately(w);
        Sent++;
    }

    // ---- 受ける (遠くの操縦者ごと・PlayerId で引く) ----
    private sealed class Pilot
    {
        public double Off = double.NaN; // 手元の時刻 - 相手の時刻 (届くまでの最短の見積もり込み)
        public double LastRecv, LastLocalT;
        public float LastT;
        public byte Seq, Life;
        public bool SeqInit;
        public int Slot = -1, Model, Team;
        public int Window, WindowAt, Got;
        public Vector3 V;                   // 最後に届いた速さと向き (3D の外の端末が船の動きを知る)
        public Quaternion Q;
        public Vector3 P;                   // 最後に届いた位置 (ホストが当たりの確かめに使う)
        public float Hp = -1, HpMax;        // ホストだけが持つ耐久 (-1 = まだ)
        public double DeadAt = -1;          // ホスト: 落ちた時刻 (少し後に満タンへ戻す)
        public readonly double[] FireAt = new double[16]; // 撃つ予定 (手元の補間の時刻)
        public readonly bool[] FireBig = new bool[16];
        public int FireN;
        public double DodgeAt = -1;         // 回避の残りを入れる予定 (手元の補間の時刻)
        public float Dodge;
        public float Jaw, Tongue;           // 化物の顎の開き・舌の伸び (0..1)
        public double JawOpenAt = -1e9, JawShutAt = -1e9; // 顎が開いた / 閉じた状態が最後に届いた時刻 (手元の時計)
    }

    private static readonly Pilot[] Pilots = new Pilot[256];
    // ホストが自分で操縦している時の自分の耐久 (遠くの操縦者の表に入れると、途切れた扱いで消えて満タンに戻る)
    private static readonly Pilot HostSelf = new();
    private static readonly byte[] RxBuf = new byte[64];
    private const int MaxPerSecond = 40;

    internal static void Receive(PlayerControl sender, MessageReader r)
    {
        if (!sender) return;
        int n = r.ReadByte();
        if (n != StateBytes || r.BytesRemaining < n) { Rejected++; return; }
        for (int i = 0; i < n; i++) RxBuf[i] = r.ReadByte();
        if (sender.AmOwner) return;
        Apply(sender.PlayerId, RxBuf, Mono(), Vector3.zero);
    }

    private static void Apply(int pid, byte[] b, double now, Vector3 shift)
    {
        if (b[0] != Version) { Rejected++; return; }
        var pl = Pilots[pid];
        if (pl == null) { pl = Pilots[pid] = new Pilot(); _pilotN++; }
        // 1 人から 1 秒に MaxPerSecond 本まで (改造した客の連打で重くしない)
        int ms = (int)Environment.TickCount64;
        if (ms - pl.WindowAt >= 1000) { pl.WindowAt = ms; pl.Window = 0; }
        if (++pl.Window > MaxPerSecond) { Rejected++; return; }
        float t = GetF(b, 1);
        var p = new Vector3(GetF(b, 10), GetF(b, 14), GetF(b, 18)) + shift;
        var v = new Vector3(GetF(b, 22), GetF(b, 26), GetF(b, 30));
        if (!Finite(t) || !InRange(p, MaxPos) || !InRange(v, MaxVel)) { Rejected++; return; }
        var q = UnpackQuat(b, 34);
        int model = b[5] < ModelBank.Piloted ? b[5] : 0, team = b[6] & 1;
        byte life = b[7], seq = b[8], bigBits = b[9];
        float dodge = (b[41] & 0x7F) / 50f * ((b[41] & 0x80) != 0 ? -1f : 1f);
        Received++;
        pl.Got++;

        // 届くまでの時間は揺れるので、手元の時刻との差は「一番早く届いた物」に合わせる。少しずつ遅い側へ戻し、道が混んで遅くなっても追う
        double sample = now - t;
        double dtRecv = double.IsNaN(pl.Off) ? 0 : now - pl.LastRecv;
        pl.Off = double.IsNaN(pl.Off) || pl.Life != life ? sample : Math.Min(sample, pl.Off + 0.05 * dtRecv);
        double localT;

        // 時刻が戻った・大きく飛んだ (相手の起動し直し・壊れた値) 物は、差を取り直して出し直す。
        // そのまま入れると、C++ が以後の状態を古い物として捨て続けて船が固まる
        bool jump = pl.SeqInit && (t < pl.LastT - 0.5f || t > pl.LastT + 5f);
        if (jump) pl.Off = sample;
        localT = t + pl.Off;
        bool respawn = !pl.SeqInit || pl.Life != life || pl.Model != model || jump;
        if (respawn)
        {
            pl.SeqInit = true;
            pl.Seq = seq;
            pl.FireN = 0;
            pl.LastLocalT = localT;
            // ホスト: 耐久を満タンにするのは落ちた後の出し直し (と初めて見た時・形が変わった時) だけ。
            // 生きたまま出て入り直した時は持ち越し、本人へ今の値を配り直す (出入りで回復できないように)
            var host = AmongUsClient.Instance;
            if (host && host.AmHost && (pl.Life != life || pl.Model != model || pl.Hp < 0))
            {
                bool keep = pl.Hp > 0 && pl.Model == model && pl.Life != life;
                pl.HpMax = Arena.MaxHp(model);
                // 化物との戦いでは、船体と化物の耐久は乗る人が替わっても続く。席を離れていた間に減った分も入るように、
                // 前に乗っていた人が戻った時もその人の前の値でなく戦いの値から始める
                if (!keep || Battle.Active) pl.Hp = Battle.SeedHp(model, pl.HpMax);
                pl.DeadAt = -1;
                if ((keep || Battle.Active) && pl.Hp < pl.HpMax && pid != LoopPid) HpCall.Send(((byte)pid, (ushort)MathF.Round(pl.Hp * 10f), life));
            }
        }
        pl.Life = life; pl.Model = model; pl.Team = team;
        pl.LastRecv = now; pl.P = p; pl.V = v; pl.Q = q;

        // 前の状態からの斉射を、前の状態とこの状態の間に等しく並べる (見た目の連射の間を保つ)
        int k = (seq - pl.Seq) & 0xFF;
        if (k > 8) k = 8;
        double from = pl.LastLocalT, to = localT;
        for (int i = 0; i < k && pl.FireN < pl.FireAt.Length; i++)
        {
            pl.FireAt[pl.FireN] = from + (to - from) * (i + 1) / k;
            pl.FireBig[pl.FireN] = ((bigBits >> (k - 1 - i)) & 1) != 0;
            pl.FireN++;
        }
        pl.Seq = seq;
        pl.LastLocalT = localT;
        pl.LastT = t;
        if (dodge != 0f) { pl.DodgeAt = localT; pl.Dodge = dodge; }
        pl.Jaw = b[42] / 255f;
        if (pl.Jaw >= JawOpenMin) pl.JawOpenAt = now;
        if (pl.Jaw < JawShutMax) pl.JawShutAt = now;
        pl.Tongue = b[43] / 255f;

        if (!Arena.Active) return;
        if (respawn || pl.Slot < 0 || !Arena.SlotIs(pl.Slot, pid))
        {
            if (Hide.Again && pid != Battle.AbyssId) return; // 席を降りた人の、遅れて届いた姿 (自動操縦の船と二重に出さない)
            pl.Slot = Arena.RemoteSlot(pid, model, team, p, q);
            if (pl.Slot < 0) return;
        }
        Arena.RemoteSnap(pl.Slot, localT, p, v, q);
        if (model == 1) Arena.RemoteMonster(pl.Slot, pl.Jaw, pl.Tongue);
    }

    private static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f) && Math.Abs(f) < 1e6f;
    private const float MaxPos = 20000f, MaxVel = 5000f; // 飛ぶ場 (街の場面を入れても数千) と速さの外
    private static bool InRange(Vector3 v, float m) => Finite(v.x) && Finite(v.y) && Finite(v.z) && Math.Abs(v.x) < m && Math.Abs(v.y) < m && Math.Abs(v.z) < m;

    // ---- 当たり ----
    // 相手・発数・量×10・相手の life・一番最後に当てた区画 (255 = 無し)
    private static readonly RemoteCall<(byte, byte, ushort, byte, byte)> HitCall = new("Flight.Hit", Route.ToHost,
        (w, h) => { w.Write(h.Item1); w.Write(h.Item2); w.Write(h.Item3); w.Write(h.Item4); w.Write(h.Item5); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadUInt16(), r.ReadByte(), r.ReadByte()), OnHit, Delivery.Queued, perSecond: 20);
    private static readonly RemoteCall<(byte, ushort, byte)> HpCall = new("Flight.Hp", Route.HostToAll,
        (w, h) => { w.Write(h.Item1); w.Write(h.Item2); w.Write(h.Item3); },
        r => (r.ReadByte(), r.ReadUInt16(), r.ReadByte()), OnHp, Delivery.Queued);
    private static readonly RemoteCall<byte> LeaveCall = new("Flight.Leave", Route.Anyone,
        (w, v) => w.Write(v), r => r.ReadByte(), OnLeave, Delivery.Queued, perSecond: 4);

    // 撃った人ごとの直近 1 秒に通した量。主砲を全部当て続けても届かない量 (砲口 4 門 × 4 / 0.11 秒 ≈ 145) の 2 倍余り
    private const float MaxDmgPerSecond = 400f;
    private static readonly float[] DmgWindow = new float[256];
    private static readonly int[] DmgWindowAt = new int[256];
    // 撃った相手ごとに溜めて 0.25 秒ごとに送る。化物 (形 1) は区画 (胴・口・目) ごとに分ける (ホストが区画で倍率を掛けるので混ぜない)。
    // スケルドは区画が多いので分けず、最後に当てた区画を付ける (分けると 1 人の報告が電文の上限を超える)
    private const int SecSlots = 3;
    private static readonly int[] HitCount = new int[256 * SecSlots];
    private static readonly float[] HitDmg = new float[256 * SecSlots];
    private static readonly byte[] HitLife = new byte[256];
    private static readonly byte[] HitLast = new byte[256];   // 分けない相手の、最後に当てた区画 (255 = なし)
    private static bool _hitAny;
    private static double _hitFlushAt;
    internal static int HitsSent, HitsTaken, HitsRefused;

    // 自分の弾が遠くの操縦者 pid の船に当たった
    internal static void NoteHit(int pid, float dmg, int sector = -1)
    {
        if (pid == LoopPid) { HitsSent++; return; } // 折り返しの影には耐久が無い
        var pl = Pilots[pid];
        if (pl == null) return;
        int b0 = pid * SecSlots;
        if (HitLife[pid] != pl.Life) { Array.Clear(HitCount, b0, SecSlots); Array.Clear(HitDmg, b0, SecSlots); }
        HitLife[pid] = pl.Life;
        byte sec = sector is >= 0 and < 255 ? (byte)sector : (byte)255;
        int k = b0;
        if (pl.Model == 1)
        {
            // 口か目かは自分の画面の顎で決める (口は開いている時・目は閉じている時だけ。違えば胴)。
            // 目 (雌しべの先の覆い) は口の真ん中にあるので、口が開いている時に当たれば口として数える
            if (sec == 1 && pl.Jaw < 0.5f) sec = 0;
            else if (sec == 2 && pl.Jaw >= JawShutMax) sec = pl.Jaw >= 0.5f ? (byte)1 : (byte)0;
            k += sec < SecSlots ? sec : 0;
        }
        else HitLast[pid] = sec;
        HitCount[k]++;
        HitDmg[k] += dmg;
        _hitAny = true;
    }

    private static void FlushHits(double now)
    {
        if (now < _hitFlushAt || !_hitAny) return;
        _hitFlushAt = now + 0.25;
        _hitAny = false;
        for (int k = 0; k < HitCount.Length; k++)
        {
            if (HitCount[k] == 0) continue;
            int pid = k / SecSlots;
            byte sec = Pilots[pid] != null && Pilots[pid].Model == 1 ? (byte)(k % SecSlots) : HitLast[pid];
            HitCall.Send(((byte)pid, (byte)Math.Min(HitCount[k], 255), (ushort)Math.Clamp((int)MathF.Round(HitDmg[k] * 10f), 0, 65535), HitLife[pid], sec));
            HitsSent += HitCount[k];
            HitCount[k] = 0; HitDmg[k] = 0;
        }
    }

    // ホスト: 撃った人の報告を確かめて耐久を減らす
    private static void OnHit(PlayerControl sender, (byte target, byte count, ushort dmg10, byte life, byte sector) h)
    {
        if (!sender) return;
        if (Roles.TimeRewind.Playing) { HitsRefused++; return; }
        double now = Mono();
        var shooter = sender.AmOwner ? null : Pilots[sender.PlayerId];
        var target = Pilots[h.target];
        bool shooterLive = sender.AmOwner ? Arena.Active : shooter != null && now - shooter.LastRecv < 1.5;
        Vector3 sp = sender.AmOwner ? Arena.LocalShipPos : shooter?.P ?? Vector3.zero;
        if (h.target == sender.PlayerId && !sender.AmOwner) { HitsRefused++; return; }
        // 的が自分 (ホストが操縦している) の時は手元の船の耐久
        bool targetIsHost = PlayerControl.LocalPlayer && h.target == PlayerControl.LocalPlayer.PlayerId;
        if (targetIsHost)
        {
            target = HostSelf;
            if (!Arena.Active) { HitsRefused++; return; }
            // 出し直しの番号は自分の物が正 (撃った側の報告の番号で書き換えると、落ちた後に耐久 0 のまま固まる)
            if (target.Hp < 0 || target.Life != _life) { target.Life = _life; target.HpMax = Arena.MaxHp(Arena.LocalModel); target.Hp = Battle.SeedHp(Arena.LocalModel, target.HpMax); target.DeadAt = -1; }
            target.Model = Arena.LocalModel;
            target.P = Arena.LocalShipPos;
            target.LastRecv = now;
        }
        if (target != null && !targetIsHost && target.Hp < 0)
        {
            target.HpMax = Arena.MaxHp(target.Model);
            target.Hp = Battle.SeedHp(target.Model, target.HpMax);
            target.DeadAt = -1;
        }
        if (!shooterLive || target == null || now - target.LastRecv > 1.5 || target.Life != h.life || target.Hp <= 0) { HitsRefused++; return; }
        // 届く距離 (弾の速さ × 寿命 + 船の大きさ) より遠い当たりと、1 発の上限を超える量は捨てる
        // 船の大きさの分は大きい方の形の倍率で広げる (街の化物は大きく描くので、砲口も当たりの球も中心から遠い)
        int shooterModel = sender.AmOwner ? Arena.LocalModel : shooter?.Model ?? 0;
        // 弾の寿命は戦いの間だけ延びる (ホストは 3D の外にいて既定の値のことがあるので、戦いの値と大きい方)
        float life = Math.Max(FlightParams.Get("boltLife"), Battle.Active ? Battle.BoltLife : 0f);
        float reach = FlightParams.Get("boltSpeed") * life + 250f * Math.Max(Arena.DrawScale(target.Model), Arena.DrawScale(shooterModel));
        if ((sp - target.P).sqrMagnitude > reach * reach) { HitsRefused++; return; }
        float dmg = h.dmg10 / 10f;
        float maxOne = Math.Max(FlightParams.Get("boltDamage"), FlightParams.Get("chargeDamage"));
        if (h.count == 0 || dmg > h.count * maxOne + 0.01f || h.count > 60) { HitsRefused++; return; }
        int sid = sender.PlayerId;
        int ms = (int)Environment.TickCount64;
        if (ms - DmgWindowAt[sid] >= 1000) { DmgWindowAt[sid] = ms; DmgWindow[sid] = 0; }
        if (DmgWindow[sid] + dmg > MaxDmgPerSecond) { HitsRefused++; return; }
        DmgWindow[sid] += dmg;
        // 化物の弱点 (口の中・目) の倍率は申告を確かめた後に掛ける
        dmg = Battle.HostScale(h.target, target.Model, h.sector == 255 ? -1 : h.sector, dmg, sender.PlayerId, (sp - target.P).magnitude);
        HitsTaken += h.count;
        ApplyHost(h.target, target, dmg, h.sector == 255 ? -1 : h.sector, true);
    }

    private static void ApplyHost(byte pid, Pilot target, float dmg, int sector, bool shot = false)
    {
        double now = Mono();
        if (target.Model == 0 && Battle.Active) dmg *= BattleStations.HullMul;
        target.Hp = Math.Max(0, target.Hp - dmg);
        // 最終形態で立ち直る時は、尽きた耐久を配らずに張り直した値を配る
        if (target.Hp <= 0 && Battle.HostRevive(pid, target.Model, out float back)) target.Hp = back;
        if (target.Hp <= 0) target.DeadAt = now;
        ushort hp10 = (ushort)MathF.Round(target.Hp * 10f);
        HpCall.Send((pid, hp10, target.Life));
        OnHp(PlayerControl.LocalPlayer, (pid, hp10, target.Life));
        Battle.HostDamaged(pid, target.Model, target.Hp, dmg, sector, shot);
    }

    // ホスト: 化物の耐久を撃たれた時と同じ道で減らす (タスク・生贄の場・確かめ用)
    internal static bool HostHurtMonster(byte pid, float dmg)
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || Roles.TimeRewind.Playing) return false;
        var lp = PlayerControl.LocalPlayer;
        Pilot target;
        if (lp && pid == lp.PlayerId)
        {
            target = HostSelf;
            if (!Arena.Active || Arena.LocalModel != 1) return false;
            if (target.Hp < 0 || target.Life != _life) { target.Life = _life; target.HpMax = Arena.MaxHp(1); target.Hp = Battle.SeedHp(1, target.HpMax); target.DeadAt = -1; }
            target.Model = 1;
        }
        else
        {
            target = Pilots[pid];
            if (target == null || Mono() - target.LastRecv > 1.5 || target.Model != 1) return false;
            if (target.Hp < 0) { target.HpMax = Arena.MaxHp(1); target.Hp = Battle.SeedHp(1, target.HpMax); target.DeadAt = -1; }
        }
        if (target.Hp <= 0) return false;
        ApplyHost(pid, target, dmg, -1);
        return true;
    }

    // ホスト: 操縦者の状態が届いていない間 (通信の途切れ・3D の出入り) に、耐久だけを決めて配る
    internal static void HostSetHp(byte pid, float hp)
    {
        var target = PlayerControl.LocalPlayer && pid == PlayerControl.LocalPlayer.PlayerId ? HostSelf : Pilots[pid];
        if (target != null && target.Hp >= 0) target.Hp = hp;
        var m = (pid, (ushort)MathF.Round(hp * 10f), target?.Life ?? (byte)0);
        HpCall.Send(m);
        OnHp(PlayerControl.LocalPlayer, m);
    }

    // ホスト: 化物の技 (舌・噛みつき) の傷を席の船へ。申告の確かめは Battle がする。傷を入れたら true
    internal static bool HostStrike(byte pid, float dmg, int sector = -1)
    {
        if (Roles.TimeRewind.Playing) return false;
        var lp = PlayerControl.LocalPlayer;
        Pilot target;
        if (lp && pid == lp.PlayerId)
        {
            target = HostSelf;
            if (!Arena.Active || Arena.LocalModel != 0) return false;
            if (target.Hp < 0 || target.Life != _life) { target.Life = _life; target.HpMax = Arena.MaxHp(0); target.Hp = Battle.SeedHp(0, target.HpMax); target.DeadAt = -1; }
            target.Model = 0;
        }
        else
        {
            target = Pilots[pid];
            if (target == null || Mono() - target.LastRecv > 1.5 || target.Model != 0) return false;
            if (target.Hp < 0) { target.HpMax = Arena.MaxHp(0); target.Hp = Battle.SeedHp(0, target.HpMax); target.DeadAt = -1; }
        }
        if (target.Hp <= 0) return false;
        ApplyHost(pid, target, dmg, sector);
        return true;
    }

    // ホストが知っている操縦者の位置 (自分なら手元の船)。分からなければ false
    internal static bool HostPilotPos(int pid, out Vector3 p)
    {
        var lp = PlayerControl.LocalPlayer;
        if (lp && pid == lp.PlayerId) { p = Arena.LocalShipPos; return Arena.Active; }
        var pl = Pilots[pid];
        p = pl?.P ?? Vector3.zero;
        return pl != null && Mono() - pl.LastRecv < 1.5;
    }

    // 遠くの操縦者の最後の動き (時刻は相手の時計)。途切れていれば false。3D の外の端末でも使える
    internal static bool PilotMotion(int pid, out float t, out Vector3 v, out Quaternion q, out double recv)
    {
        var pl = pid is >= 0 and < 256 ? Pilots[pid] : null;
        t = 0f; v = default; q = default; recv = 0;
        if (pl == null || Mono() - pl.LastRecv > 1.5) return false;
        t = pl.LastT; v = pl.V; q = pl.Q; recv = pl.LastRecv;
        return true;
    }

    internal static bool PilotPos(int pid, out Vector3 p, out Quaternion q)
    {
        var pl = pid is >= 0 and < 256 ? Pilots[pid] : null;
        p = default; q = default;
        if (pl == null || Mono() - pl.LastRecv > 1.5) return false;
        p = pl.P; q = pl.Q;
        return true;
    }

    // 化物の口が開いている / 閉じている とみなす顎の値。開いた側は開き始めから数える
    // (最短の噛みつきでは半分より開いている間が 0.1 秒ほどで、8Hz の状態が 1 本も届かないことがある)
    internal const float JawOpenMin = 0.2f, JawShutMax = 0.3f;

    // 遠くの化物の口の開き (途切れていれば 0)
    internal static float PilotJaw(int pid)
    {
        var pl = pid is >= 0 and < 256 ? Pilots[pid] : null;
        return pl == null || Mono() - pl.LastRecv > 1.5 ? 0f : pl.Jaw;
    }

    // 化物の口が直前 sec 秒の間に開いて (open) / 閉じて (!open) いたか。噛みつきと弱点の申告の確かめ (状態の遅れの分を見込む)
    internal static bool PilotJawWithin(int pid, bool open, double sec)
    {
        var lp = PlayerControl.LocalPlayer;
        bool self = lp && pid == lp.PlayerId;
        var pl = self ? null : Pilots[pid];
        double at = self ? (open ? Monster.OpenAt : Monster.ShutAt) : pl == null ? -1e9 : open ? pl.JawOpenAt : pl.JawShutAt;
        return Mono() - at <= sec;
    }

    // 落ちた船を満タンで戻すまでの秒
    internal const float RespawnSec = 3f;

    // 全員: ホストが配った耐久
    private static void OnHp(PlayerControl sender, (byte pid, ushort hp10, byte life) h)
    {
        float hp = h.hp10 / 10f;
        Battle.NoteHp(h.pid, hp);
        if (!Arena.Active) return;
        var lp = PlayerControl.LocalPlayer;
        if (lp && h.pid == lp.PlayerId)
        {
            if (h.life == _life) Arena.LocalHpFromHost(hp);
            return;
        }
        var pl = Pilots[h.pid];
        if (pl == null || pl.Life != h.life || pl.Slot < 0 || !Arena.SlotIs(pl.Slot, h.pid)) return;
        Arena.RemoteHp(pl.Slot, hp);
    }

    private static void OnLeave(PlayerControl sender, byte _)
    {
        if (!sender || sender.AmOwner) return;
        Drop(sender.PlayerId);
    }

    private static void Drop(int pid)
    {
        var pl = Pilots[pid];
        if (pl == null) return;
        if (pl.Slot >= 0 && Arena.SlotIs(pl.Slot, pid)) Arena.RemoteGone(pl.Slot);
        Pilots[pid] = null;
        _pilotN--;
    }

    // 3D の場面を出た (Arena.Exit)
    internal static void OnExit()
    {
        var c = AmongUsClient.Instance;
        if (c && PlayerControl.LocalPlayer && c.NetworkMode != NetworkModes.FreePlay && c.AmConnected && !Spar.On) LeaveCall.Send(0);
        for (int i = 0; i < 256; i++)
        {
            var pl = Pilots[i];
            if (pl == null) continue;
            pl.Slot = -1;
            pl.FireN = 0;
            pl.SeqInit = false;
        }
        Array.Clear(HitCount, 0, HitCount.Length);
        Array.Clear(HitDmg, 0, HitDmg.Length);
        _hitAny = false;
        _loopN = 0;
    }

    // 毎フレーム (場面の外でも: ホストは操縦していなくても耐久を持つ)
    private static int _pilotN; // 表に入っている人の数 (0 なら毎フレームの見回りをしない)
    private static double _goneCheckAt;

    internal static void Tick()
    {
        if (!Arena.Active && _pilotN == 0) return;
        double now = Mono();
        var client = AmongUsClient.Instance;
        if (!client) return;
        TickClock(now, client);
        bool host = client.AmHost;
        if (LoopOn) TickLoop(now);
        float delay = InterpDelay;
        bool checkGone = now >= _goneCheckAt;
        if (checkGone) _goneCheckAt = now + 0.5;
        var gd = checkGone ? GameData.Instance : null;
        for (int i = 0; i < 256; i++)
        {
            var pl = Pilots[i];
            if (pl == null) continue;
            // 途切れた人は消す (切断・電文が来なくなった)。落ちて戻るのを待つ間は送ってこないので、その分は待つ
            if (now - pl.LastRecv > RespawnSec + 2.0 && i != LoopPid) { Drop(i); continue; }
            // 部屋を抜けた人はすぐ消す (抜ける時は先に切れるので、抜けた電文は届かない)
            if (checkGone && i != LoopPid)
            {
                var info = gd ? gd.GetPlayerById((byte)i) : null;
                if (info == null || info.Disconnected) { Drop(i); continue; }
            }
            if (host && pl.DeadAt > 0 && now - pl.DeadAt > RespawnSec) pl.DeadAt = -1; // 戻りは本人の出し直し (Life の変化) で満タンになる
            if (!Arena.Active || pl.Slot < 0)
            {
                // 船が無い間に届いた斉射は撃たない (入った瞬間にまとめて出ないように)
                pl.FireN = 0;
                pl.DodgeAt = -1;
                continue;
            }
            // 補間の時刻 (今 - 遅れ) を過ぎた斉射を、遠くの船の今の姿から撃つ
            double at = now - delay;
            if (pl.DodgeAt > 0 && pl.DodgeAt <= at)
            {
                float left = MathF.Abs(pl.Dodge) - (float)(at - pl.DodgeAt);
                if (left > 0) Arena.RemoteDodge(pl.Slot, pl.Dodge < 0 ? -left : left);
                pl.DodgeAt = -1;
            }
            int keep = 0;
            for (int f = 0; f < pl.FireN; f++)
            {
                if (pl.FireAt[f] <= at) Arena.RemoteFire(pl.Slot, pl.FireBig[f]);
                else { pl.FireAt[keep] = pl.FireAt[f]; pl.FireBig[keep] = pl.FireBig[f]; keep++; }
            }
            pl.FireN = keep;
        }
        if (Arena.Active) FlushHits(now);
    }

    internal static void OnHostChanged()
    {
        _clockHost = -1;
        _clockRtt = 1e9;
        // 耐久は新しいホストが持ち直す (前のホストの値は届いていないので、満タンから)
        for (int i = 0; i < 256; i++) if (Pilots[i] != null) { Pilots[i].Hp = -1; Pilots[i].DeadAt = -1; }
        HostSelf.Hp = -1;
        CitySync.OnHostChanged();
    }

    // ---- 確かめ用: 自分の状態を符号にして、遅れと欠けを足して横にずらした影として受け直す ----
    internal const int LoopPid = 255;
    internal static bool LoopOn;
    internal static int LoopLossPct, LoopDelayMs = 80, LoopJitterMs = 30;
    private static readonly byte[][] LoopBuf = new byte[64][];
    private static readonly double[] LoopAt = new double[64];
    private static int _loopN;
    private static readonly System.Random LoopRng = new(1);

    private static void Loop(byte[] b, double now)
    {
        if (LoopRng.Next(100) < LoopLossPct || _loopN >= LoopBuf.Length) return;
        var copy = LoopBuf[_loopN] ??= new byte[StateBytes];
        Buffer.BlockCopy(b, 0, copy, 0, StateBytes);
        LoopAt[_loopN] = now + (LoopDelayMs + LoopRng.Next(LoopJitterMs + 1)) / 1000.0;
        _loopN++;
    }

    private static void TickLoop(double now)
    {
        int keep = 0;
        for (int i = 0; i < _loopN; i++)
        {
            if (LoopAt[i] <= now) Apply(LoopPid, LoopBuf[i], now, new Vector3(45f, 0f, 0f));
            else
            {
                (LoopBuf[keep], LoopBuf[i]) = (LoopBuf[i], LoopBuf[keep]);
                LoopAt[keep] = LoopAt[i];
                keep++;
            }
        }
        _loopN = keep;
    }

    internal static void LoopOff()
    {
        LoopOn = false;
        _loopN = 0;
        Drop(LoopPid);
    }

    internal static string Stat()
    {
        var sb = new System.Text.StringBuilder();
        var c = AmongUsClient.Instance;
        sb.Append($"hz={SendHz} delay={InterpDelay:0.000} sent={Sent} recv={Received} rej={Rejected} hitsSent={HitsSent} hitsTaken={HitsTaken} refused={HitsRefused}");
        sb.Append($" clock={(ClockReady ? "ok" : "no")} off={_clockOff:0.000} rtt={(_clockRtt < 1e8 ? _clockRtt * 1000 : -1):0}ms match={MatchNow():0.00}");
        sb.Append($" life={_life} seq={_fireSeq} localHp={Arena.LocalHp:0.0}");
        if (c && c.AmHost) sb.Append($" selfHostHp={HostSelf.Hp:0.0}");
        double now = Mono();
        for (int i = 0; i < 256; i++)
        {
            var pl = Pilots[i];
            if (pl == null) continue;
            sb.Append($" | pid={i} slot={pl.Slot} got={pl.Got} age={(now - pl.LastRecv) * 1000:0}ms off={pl.Off:0.000} life={pl.Life} model={pl.Model} team={pl.Team}");
            if (c && c.AmHost) sb.Append($" hostHp={pl.Hp:0.0}");
            if (pl.Slot >= 0 && Arena.Active) sb.Append($" hp={Arena.SlotHp(pl.Slot):0.0} pos={Arena.SlotPos(pl.Slot)}");
        }
        return sb.ToString();
    }
}
