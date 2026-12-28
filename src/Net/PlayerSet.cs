using System;
using System.Collections.Generic;
using System.Numerics;
using Hazel;

namespace MoreRolesPlus.Net;

// 人の番号 (PlayerId・0〜255) の集まり。値で比べて配れる。
// uint のビットに入れると 32 人を超える部屋で番号 33 が番号 1 と同じ印になるので、番号を印にする所は必ずこれを使う
internal readonly struct PlayerSet : IEquatable<PlayerSet>
{
    private readonly ulong _a, _b, _c, _d;

    private PlayerSet(ulong a, ulong b, ulong c, ulong d) { _a = a; _b = b; _c = c; _d = d; }

    internal static PlayerSet Of(IEnumerable<byte> ids)
    {
        var s = default(PlayerSet);
        foreach (byte id in ids) s = s.With(id);
        return s;
    }

    internal bool Empty => (_a | _b | _c | _d) == 0;
    internal int Count => BitOperations.PopCount(_a) + BitOperations.PopCount(_b) + BitOperations.PopCount(_c) + BitOperations.PopCount(_d);

    private ulong Word(int i) => i switch { 0 => _a, 1 => _b, 2 => _c, _ => _d };

    internal bool Has(byte id) => (Word(id >> 6) & 1UL << (id & 63)) != 0;

    internal PlayerSet With(byte id)
    {
        ulong bit = 1UL << (id & 63);
        return (id >> 6) switch
        {
            0 => new PlayerSet(_a | bit, _b, _c, _d),
            1 => new PlayerSet(_a, _b | bit, _c, _d),
            2 => new PlayerSet(_a, _b, _c | bit, _d),
            _ => new PlayerSet(_a, _b, _c, _d | bit),
        };
    }

    // from 以上でいちばん小さい番号 (いなければ -1)。for (int i = s.Next(0); i >= 0; i = s.Next(i + 1)) で全員を回る
    internal int Next(int from)
    {
        for (int w = from >> 6; w < 4; w++)
        {
            ulong v = Word(w);
            if (w == from >> 6) v &= ulong.MaxValue << (from & 63);
            if (v != 0) return w << 6 | BitOperations.TrailingZeroCount(v);
        }
        return -1;
    }

    internal void Write(MessageWriter w)
    {
        w.Write((byte)Count);
        for (int i = Next(0); i >= 0; i = Next(i + 1)) w.Write((byte)i);
    }

    internal static PlayerSet Read(MessageReader r)
    {
        var s = default(PlayerSet);
        for (int n = r.ReadByte(); n > 0; n--) s = s.With(r.ReadByte());
        return s;
    }

    public bool Equals(PlayerSet o) => _a == o._a && _b == o._b && _c == o._c && _d == o._d;
    public override bool Equals(object o) => o is PlayerSet s && Equals(s);
    public override int GetHashCode() => HashCode.Combine(_a, _b, _c, _d);
    public static bool operator ==(PlayerSet x, PlayerSet y) => x.Equals(y);
    public static bool operator !=(PlayerSet x, PlayerSet y) => !x.Equals(y);
    public override string ToString()
    {
        var sb = new System.Text.StringBuilder("[");
        for (int i = Next(0); i >= 0; i = Next(i + 1)) sb.Append(sb.Length > 1 ? "," : "").Append(i);
        return sb.Append(']').ToString();
    }
}
