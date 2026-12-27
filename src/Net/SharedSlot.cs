using System;
using System.Collections.Generic;

namespace MoreRolesPlus.Net;

// 全員で 1 つの枠を、何人もの持ち主が全員宛ての RPC で取り合う物 (カモフラージュのように「今は誰の分が見えているか」が 1 つに決まる効果)。
// 届く順は端末で違う (送った人は自分の分を先に効かせる) ので、「最後に届いた物」で決めると、同時に使った時に端末ごとに違う人が残る。
// 使うたびに「見た中で最大の番号 + 1」を付けて送り、続いている人の中で番号が一番大きい人 (同じなら人の番号が大きい人) を見せる。
// 続いている人の集まりだけで決まるので、集まりが揃えば順によらず全員の画面が揃い、後から重ねた人の分が上に見える。
internal sealed class SharedSlot<T>
{
    private readonly Dictionary<byte, (int stamp, T value)> _live = new();
    private int _clock;

    // 自分が使う時に付ける番号。1 バイトで送れる幅に収める
    public int Next => Math.Min(_clock + 1, byte.MaxValue);

    public bool Has(byte who) => _live.ContainsKey(who);

    // 全員の端末で (使った本人は送る前に手元で): 使い始めた / 終わった
    public void Put(byte who, int stamp, T value)
    {
        _live[who] = (stamp, value);
        _clock = Math.Max(_clock, stamp);
    }

    public void Drop(byte who) => _live.Remove(who);

    // 今見せる人。here = まだ部屋にいる人か
    public bool Top(Func<byte, bool> here, out byte who, out T value)
    {
        who = 0;
        value = default;
        int best = -1;
        foreach (var (id, e) in _live)
        {
            if (e.stamp < best || (e.stamp == best && id < who) || !here(id)) continue;
            (best, who, value) = (e.stamp, id, e.value);
        }
        return best >= 0;
    }

    public void Clear()
    {
        _live.Clear();
        _clock = 0;
    }
}
