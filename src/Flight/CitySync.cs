using System.Collections.Generic;
using MoreRolesPlus.Net;

namespace MoreRolesPlus.Flight;

// 化物との戦いの間のビルの壊れ方を全員で揃える。
// 当たりは撃った人の画面で決まるので、各自は自分の弾 (と自分の船の衝突) が棟を削った量を溜めてホストへ送るだけで、
// 棟の状態 (燃える・崩れる) はホストが決めて全員へ配る。ホストは街を持たずに足し算だけをする (ホストは 2D を歩いていることが多い)。
// 配られた状態は戦いの間ずっと覚え、後から 3D に入った人の街にもその場で当てる (崩れた棟は初めから瓦礫)
internal static class CitySync
{
    private const float FlushSec = 0.5f;   // 溜めた削りを送る間隔 (Bus の本数を食わないように)
    private const int MaxPerMessage = 24;  // 1 通に載せる棟の数

    // 自分の端末: 送る前の削り (棟 → 量・耐久の満タン)
    private static readonly Dictionary<int, (float Dmg, float Max)> Pending = new();
    private static double _flushAt;
    // ホスト: 棟ごとの削りの合計・満タン (最初に届いた値)・状態
    private static readonly Dictionary<int, (float Dmg, float Max, byte State)> Host = new();
    // 全員: 配られた状態 (1 燃えている・2 崩れた)
    private static readonly Dictionary<int, byte> States = new();
    internal static int Reports, Changes; // 確認用

    // 客 → ホスト: [数][棟 u16・削り ×4 u16・満タン u16]...
    private static readonly RemoteCall<List<(int Bld, float Dmg, float Max)>> ReportCall = new("City.Damage", Route.ToHost,
        (w, list) =>
        {
            w.Write((byte)list.Count);
            foreach (var e in list) { w.Write((ushort)e.Bld); w.Write((ushort)System.Math.Min(e.Dmg * 4f, 65535f)); w.Write((ushort)System.Math.Min(e.Max, 65535f)); }
        },
        r =>
        {
            int n = r.ReadByte();
            var list = new List<(int, float, float)>(n);
            for (int i = 0; i < n; i++) list.Add((r.ReadUInt16(), r.ReadUInt16() / 4f, r.ReadUInt16()));
            return list;
        },
        (s, list) => HostReport(s, list), perSecond: 6);

    // ホスト → 全員: [数][棟 u16・状態 u8]...
    private static readonly RemoteCall<List<(int Bld, byte State)>> StateCall = new("City.State", Route.HostToAll,
        (w, list) =>
        {
            w.Write((byte)list.Count);
            foreach (var e in list) { w.Write((ushort)e.Bld); w.Write(e.State); }
        },
        r =>
        {
            int n = r.ReadByte();
            var list = new List<(int, byte)>(n);
            for (int i = 0; i < n; i++) list.Add((r.ReadUInt16(), r.ReadByte()));
            return list;
        },
        (_, list) => OnStates(list));

    // 戦いの始まりと終わりで空にする
    internal static void Clear()
    {
        Pending.Clear();
        Host.Clear();
        States.Clear();
        Reports = Changes = 0;
    }

    // 自分の弾・船が棟 k を削った (Arena の出来事から)
    internal static void Note(int k, float dmg)
    {
        if (k < 0 || k > 65535 || dmg <= 0f) return;
        if (States.TryGetValue(k, out byte st) && st == 2) return;
        float max = FlightCity.HpMax(k);
        if (max <= 0f) return;
        Pending.TryGetValue(k, out var e);
        Pending[k] = (e.Dmg + dmg, max);
    }

    // 毎フレーム (戦いの間・3D の中)。溜めた削りを決まった間隔で送る
    internal static void Tick()
    {
        if (Pending.Count == 0) return;
        double now = FlightWire.Mono();
        if (now < _flushAt) return;
        _flushAt = now + FlushSec;
        var list = new List<(int, float, float)>(System.Math.Min(Pending.Count, MaxPerMessage));
        var sent = new List<int>(list.Capacity);
        foreach (var kv in Pending)
        {
            if (list.Count >= MaxPerMessage) break;
            list.Add((kv.Key, kv.Value.Dmg, kv.Value.Max));
            sent.Add(kv.Key);
        }
        foreach (int k in sent) Pending.Remove(k);
        ReportCall.Send(list);
    }

    private static void HostReport(PlayerControl sender, List<(int Bld, float Dmg, float Max)> list)
    {
        if (!Battle.Active || !sender) return;
        // 3D の中にいる人 (化物の人・席の人) の報告だけを受ける
        if (sender.PlayerId != Battle.AbyssId && sender.PlayerId != Battle.SeatPid) return;
        Reports++;
        List<(int, byte)> changed = null;
        foreach (var (k, dmg, max) in list)
        {
            if (k < 0 || max < 1f || dmg < 0f || dmg > 5000f) continue;
            Host.TryGetValue(k, out var h);
            if (h.State == 2) continue;
            float m = h.Max > 0f ? h.Max : max;
            // ホストが替わった後の燃えている棟は、削りの合計が分からないので半分から数える
            float d = (h.Max <= 0f && h.State == 1 ? m * 0.5f : h.Dmg) + dmg;
            byte st = d >= m ? (byte)2 : d >= m * 0.5f ? (byte)1 : h.State;
            if (st != h.State) (changed ??= new()).Add((k, st));
            Host[k] = (d, m, st);
        }
        if (changed == null) return;
        StateCall.Send(changed);
        OnStates(changed);
    }

    private static void OnStates(List<(int Bld, byte State)> list)
    {
        if (!Battle.Active) return;
        foreach (var (k, st) in list)
        {
            if (st is < 1 or > 2) continue;
            if (States.TryGetValue(k, out byte was) && was >= st) continue;
            States[k] = st;
            Changes++;
            if (FlightCity.Active) FlightCity.ApplyState(k, st, true);
        }
    }

    // ホストが替わった: 新しいホストは配られた状態から持ち直す (削りの合計は前のホストにしか無い)
    internal static void OnHostChanged()
    {
        Host.Clear();
        foreach (var kv in States) Host[kv.Key] = (0f, 0f, kv.Value);
    }

    // 3D に入った直後: 戦いの間に配られた状態を、演出なしで今の街に当てる
    internal static void ApplyAll()
    {
        if (!FlightCity.Active) return;
        foreach (var kv in States) FlightCity.ApplyState(kv.Key, kv.Value, false);
    }

    internal static string Stat() => $"pending={Pending.Count} host={Host.Count} states={States.Count} reports={Reports} changes={Changes}";
}
