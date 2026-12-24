using System.Collections.Generic;
using MoreRolesPlus.Net;

namespace MoreRolesPlus.Flight;

// 化物との戦いの間のビルの壊れ方を全員で揃える。
// 当たりは撃った人の画面で決まるので、各自は自分の弾 (と自分の船の衝突) が棟を削った量を溜めてホストへ送るだけで、
// 棟の状態 (燃える・崩れる) はホストが決めて全員へ配る。ホストは街を持たずに足し算だけをする (ホストは 2D を歩いていることが多い)。
// 配られた状態は戦いの間ずっと覚え、後から 3D に入った人の街にもその場で当てる (崩れた棟は初めから瓦礫)。
// 高い棟は最後に当たった高さで折れて当たった向きへ倒れるので、削りと一緒に当たりの高さと向き (FlightCity.HitCode) を送り、
// 崩れを決めた報告の値をホストが配る (全員の街で同じ高さで折れ、同じ向きへ倒れる)
internal static class CitySync
{
    private const float FlushSec = 0.5f;   // 溜めた削りを送る間隔 (Bus の本数を食わないように)
    private const int MaxPerMessage = 24;  // 1 通に載せる棟の数

    // 自分の端末: 送る前の削り (棟 → 量・耐久の満タン)
    private static readonly Dictionary<int, (float Dmg, float Max, byte H, byte Dir)> Pending = new();
    private static double _flushAt;
    // ホスト: 棟ごとの削りの合計・満タン (最初に届いた値)・状態
    private static readonly Dictionary<int, (float Dmg, float Max, byte State, byte H, byte Dir)> Host = new();
    // 全員: 配られた状態 (1 燃えている・2 崩れた) と崩れを決めた当たりの高さ・向き
    private static readonly Dictionary<int, (byte State, byte H, byte Dir)> States = new();
    internal static int Reports, Changes; // 確認用

    // 客 → ホスト: [数][棟 u16・削り ×4 u16・満タン u16・当たりの高さ u8・向き u8]...
    private static readonly RemoteCall<List<(int Bld, float Dmg, float Max, byte H, byte Dir)>> ReportCall = new("City.Damage", Route.ToHost,
        (w, list) =>
        {
            w.Write((byte)list.Count);
            foreach (var e in list)
            {
                w.Write((ushort)e.Bld); w.Write((ushort)System.Math.Min(e.Dmg * 4f, 65535f)); w.Write((ushort)System.Math.Min(e.Max, 65535f));
                w.Write(e.H); w.Write(e.Dir);
            }
        },
        r =>
        {
            int n = r.ReadByte();
            var list = new List<(int, float, float, byte, byte)>(n);
            for (int i = 0; i < n; i++) list.Add((r.ReadUInt16(), r.ReadUInt16() / 4f, r.ReadUInt16(), r.ReadByte(), r.ReadByte()));
            return list;
        },
        (s, list) => HostReport(s, list), perSecond: 6);

    // ホスト → 全員: [数][棟 u16・状態 u8・当たりの高さ u8・向き u8]...
    private static readonly RemoteCall<List<(int Bld, byte State, byte H, byte Dir)>> StateCall = new("City.State", Route.HostToAll,
        (w, list) =>
        {
            w.Write((byte)list.Count);
            foreach (var e in list) { w.Write((ushort)e.Bld); w.Write(e.State); w.Write(e.H); w.Write(e.Dir); }
        },
        r =>
        {
            int n = r.ReadByte();
            var list = new List<(int, byte, byte, byte)>(n);
            for (int i = 0; i < n; i++) list.Add((r.ReadUInt16(), r.ReadByte(), r.ReadByte(), r.ReadByte()));
            return list;
        },
        (_, list) => OnStates(list));

    // 時戻し: 状態が変わった時刻と、変わる前の状態
    private static readonly List<(long Ms, int Bld, byte Was)> Log = new();
    private const long LogKeepMs = 30000;

    // ホスト: 時刻 ms より後に変わった棟と、その時の状態
    internal static List<(int Bld, byte State)> Before(long ms)
    {
        var first = new Dictionary<int, byte>();
        foreach (var e in Log)
            if (e.Ms > ms && !first.ContainsKey(e.Bld)) first[e.Bld] = e.Was;
        var list = new List<(int, byte)>(first.Count);
        // 電文に載せるのは 250 棟まで (ふつうの戦いの数秒では数十棟)
        foreach (var kv in first) { if (list.Count >= 250) break; list.Add((kv.Key, kv.Value)); }
        return list;
    }

    // 全員: 棟を前の状態へ (街の絵は 3D に入り直した時に当て直す)
    // ms = この端末での戻し先の時刻。それより前の記録は残す (続けてもう一度戻す時に要る)
    internal static void Rewind(List<(int Bld, byte State)> back, long ms)
    {
        Pending.Clear();
        Log.RemoveAll(e => e.Ms > ms);
        foreach (var (k, st) in back)
        {
            if (st == 0) { States.Remove(k); continue; }
            States.TryGetValue(k, out var s);
            States[k] = (st, s.H, s.Dir);
        }
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return;
        foreach (var (k, st) in back)
        {
            if (st == 0) Host.Remove(k);
            else if (Host.TryGetValue(k, out var h)) Host[k] = (h.Max * 0.5f, h.Max, st, h.H, h.Dir);
        }
    }

    // 戦いの始まりと終わりで空にする
    internal static void Clear()
    {
        Pending.Clear();
        Host.Clear();
        States.Clear();
        Log.Clear();
        Reports = Changes = 0;
    }

    // 自分の弾・船が棟 k を削った (Arena の出来事から・h dir = FlightCity.HitCode の当たりの高さと向き・残すのは最後の当たり)
    internal static void Note(int k, float dmg, byte h, byte dir)
    {
        if (k < 0 || k > 65535 || dmg <= 0f) return;
        if (States.TryGetValue(k, out var st) && st.State == 2) return;
        float max = FlightCity.HpMax(k);
        if (max <= 0f) return;
        Pending.TryGetValue(k, out var e);
        Pending[k] = (e.Dmg + dmg, max, h != 0 ? h : e.H, h != 0 ? dir : e.Dir);
    }

    // 急ぎの削り (突進で割る棟): 溜める間を短くする。前に送ってから HurrySec は空ける (1 秒の本数の上限に掛からないように)
    private const float HurrySec = 0.2f;
    internal static void Hurry() => _flushAt = System.Math.Min(_flushAt, _sentAt + HurrySec);
    private static double _sentAt;

    // 毎フレーム (戦いの間・3D の中)。溜めた削りを決まった間隔で送る
    internal static void Tick()
    {
        if (Pending.Count == 0) return;
        double now = FlightWire.Mono();
        if (now < _flushAt) return;
        _flushAt = now + FlushSec;
        _sentAt = now;
        var list = new List<(int, float, float, byte, byte)>(System.Math.Min(Pending.Count, MaxPerMessage));
        var sent = new List<int>(list.Capacity);
        foreach (var kv in Pending)
        {
            if (list.Count >= MaxPerMessage) break;
            list.Add((kv.Key, kv.Value.Dmg, kv.Value.Max, kv.Value.H, kv.Value.Dir));
            sent.Add(kv.Key);
        }
        foreach (int k in sent) Pending.Remove(k);
        ReportCall.Send(list);
    }

    private static void HostReport(PlayerControl sender, List<(int Bld, float Dmg, float Max, byte H, byte Dir)> list)
    {
        if (!Battle.Active || !sender || Roles.TimeRewind.Playing) return;
        // 3D の中にいる人 (化物の人・席の人) の報告だけを受ける
        if (sender.PlayerId != Battle.AbyssId && sender.PlayerId != Battle.SeatPid) return;
        Reports++;
        List<(int, byte, byte, byte)> changed = null;
        foreach (var (k, dmg, max, hh, hd) in list)
        {
            if (k < 0 || max < 1f || dmg < 0f || dmg > 5000f) continue;
            Host.TryGetValue(k, out var h);
            if (h.State == 2) continue;
            float m = h.Max > 0f ? h.Max : max;
            // ホストが替わった後の燃えている棟は、削りの合計が分からないので半分から数える
            float d = (h.Max <= 0f && h.State == 1 ? m * 0.5f : h.Dmg) + dmg;
            byte st = d >= m ? (byte)2 : d >= m * 0.5f ? (byte)1 : h.State;
            // 崩れを決めた報告の当たりを配る (高さの分からない報告は前に覚えた当たりのまま)
            byte ch = hh != 0 ? hh : h.H, cd = hh != 0 ? hd : h.Dir;
            if (st != h.State) (changed ??= new()).Add((k, st, ch, cd));
            Host[k] = (d, m, st, ch, cd);
        }
        if (changed == null) return;
        StateCall.Send(changed);
        OnStates(changed);
    }

    private static void OnStates(List<(int Bld, byte State, byte H, byte Dir)> list)
    {
        if (!Battle.Active) return;
        foreach (var (k, st, hh, hd) in list)
        {
            if (st is < 1 or > 2) continue;
            if (States.TryGetValue(k, out var was) && was.State >= st) continue;
            if (Roles.TimeRewind.On)
            {
                long ms = System.Environment.TickCount64;
                if (Log.Count > 0 && ms - Log[0].Ms > LogKeepMs) Log.RemoveAll(e => ms - e.Ms > LogKeepMs);
                Log.Add((ms, k, was.State));
            }
            States[k] = (st, hh, hd);
            Changes++;
            if (FlightCity.Active) FlightCity.ApplyState(k, st, true, hh, hd);
        }
    }

    // ホストが替わった: 新しいホストは配られた状態から持ち直す (削りの合計は前のホストにしか無い)
    internal static void OnHostChanged()
    {
        Host.Clear();
        foreach (var kv in States) Host[kv.Key] = (0f, 0f, kv.Value.State, kv.Value.H, kv.Value.Dir);
    }

    // 3D に入った直後: 戦いの間に配られた状態を、演出なしで今の街に当てる
    internal static void ApplyAll()
    {
        if (!FlightCity.Active) return;
        foreach (var kv in States) FlightCity.ApplyState(kv.Key, kv.Value.State, false, kv.Value.H, kv.Value.Dir);
    }

    internal static string Stat() => $"pending={Pending.Count} host={Host.Count} states={States.Count} reports={Reports} changes={Changes}";
}
