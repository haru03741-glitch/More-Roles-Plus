using System.Collections.Generic;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物との戦いの間の船の受け持ち: 2D の部屋が 砲・足・盾 のどれかを支える。
//   棺 (明かされた生贄の場) のある部屋の受け持ちは止まる = 弱くなる。断つと直る。
//   場が部屋の境目にあると端末ごとの計算で別の受け持ちに割れうるので、止まっている受け持ちはホストが決めて配る
//   タスクを 1 つ終えると、その人がいる部屋の受け持ちが少しの間強くなる (止まっている所なら、その間だけ普段どおりに動く)
// 砲 = 化物に与える傷・足 = 席の船の速さと加速・盾 = 船体が受ける傷
internal static class BattleStations
{
    internal const int Gun = 0, Engine = 1, Shield = 2, Count = 3;

    // 値 (確かめ用に flight battle set で替える)
    internal static float BoostSec = 15f;
    internal static float GunUp = 1.25f, GunDown = 0.6f;
    internal static float EngineUp = 1.15f, EngineDown = 0.8f;       // 速さ
    internal static float RegenUp = 1.6f, RegenDown = 0.55f;         // 加速の溜まり直し
    internal static float ShieldUp = 0.7f, ShieldDown = 1.35f;

    private static readonly double[] Until = new double[Count];      // 強い間の終わり (全員の端末で同じ時計)
    private static readonly bool[] Down = new bool[Count];
    private static readonly List<(byte id, Vector2 at)> Buf = new();
    private static double _checkAt;
    private static int _speedState = int.MinValue;
    private static float _cruise0, _boost0, _regen0;
    private static bool _saved;

    private static readonly RemoteCall<byte> BoostCall = new("Battle.Station", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnBoost(v));
    // ホスト → 全員: 止まっている受け持ち (ビット k = Down[k])
    private static readonly RemoteCall<byte> DownCall = new("Battle.StationDown", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnDown(v));
    private const double ResendEvery = 3.0;   // 変わらなくても送り直す (ホストが替わった後もすぐ揃う)
    private static int _sentMask = -1;
    private static double _resendAt;

    internal static void Reset()
    {
        RestoreSpeed();
        System.Array.Clear(Until, 0, Count);
        System.Array.Clear(Down, 0, Count);
        _checkAt = 0;
        _sentMask = -1;
        _resendAt = 0;
    }

    // 時戻し: 強い間の残り秒
    internal static void SaveBoost(float[] left)
    {
        double now = FlightWire.Mono();
        for (int k = 0; k < Count; k++) left[k] = (float)System.Math.Max(0.0, Until[k] - now);
    }

    internal static void LoadBoost(float gun, float engine, float shield)
    {
        double now = FlightWire.Mono();
        Until[Gun] = now + gun;
        Until[Engine] = now + engine;
        Until[Shield] = now + shield;
    }

    private static void OnDown(byte mask)
    {
        if (!Battle.Active) return;
        int stopped = 0, back = 0;
        for (int k = 0; k < Count; k++)
        {
            bool d = (mask & (1 << k)) != 0;
            if (d && !Down[k]) stopped++;
            else if (!d && Down[k]) back++;
            Down[k] = d;
        }
        // 船の中の人 (席の人も) に、受け持ちの機械が止まる / 動き出す音
        if (Battle.LocalInShip)
        {
            if (stopped > 0) Fx.Hearing.Self("station_down", 0.5f);
            else if (back > 0) Fx.Hearing.Self("station_back", 0.5f);
        }
    }

    // -1 = 止まっている・0 = 普段・1 = 強い
    internal static int State(int k)
    {
        bool up = FlightWire.Mono() < Until[k];
        return Down[k] ? (up ? 0 : -1) : up ? 1 : 0;
    }

    internal static int BoostLeft(int k) => Mathf.Max(0, Mathf.CeilToInt((float)(Until[k] - FlightWire.Mono())));

    private static float Mul(int k, float down, float up) => State(k) switch { -1 => down, 1 => up, _ => 1f };
    internal static float GunMul => Mul(Gun, GunDown, GunUp);
    internal static float HullMul => Mul(Shield, ShieldDown, ShieldUp);

    private static int Of(SystemTypes room) => room switch
    {
        SystemTypes.Weapons or SystemTypes.Nav or SystemTypes.Admin or SystemTypes.Security or SystemTypes.Comms => Gun,
        SystemTypes.UpperEngine or SystemTypes.LowerEngine or SystemTypes.Reactor or SystemTypes.Electrical => Engine,
        SystemTypes.Shields or SystemTypes.LifeSupp or SystemTypes.MedBay or SystemTypes.Cafeteria or SystemTypes.Storage => Shield,
        _ => -1,
    };

    // その所の受け持ち (部屋の中ならその部屋・通路なら一番近い部屋)。マップに部屋が無ければ -1
    internal static int At(Vector2 at)
    {
        int best = -1;
        float near = float.MaxValue;
        foreach (var r in ShipSwap.StageRooms)
        {
            if (!r || !r.roomArea) continue;
            int k = Of(r.RoomId);
            if (k < 0) continue;
            if (r.roomArea.OverlapPoint(at)) return k;
            var b = r.roomArea.bounds;
            Vector3 lo = b.min, hi = b.max;
            float dx = System.Math.Max(0f, System.Math.Max(lo.x - at.x, at.x - hi.x)), dy = System.Math.Max(0f, System.Math.Max(lo.y - at.y, at.y - hi.y));
            float d = dx * dx + dy * dy;
            if (d < near) { near = d; best = k; }
        }
        return best;
    }

    // ホスト: 戦いの間に p がタスクを終えた
    internal static void HostTask(PlayerControl p)
    {
        int k = At(p.GetTruePosition());
        if (k < 0) return;
        BoostCall.Send((byte)k);
        OnBoost((byte)k);
    }

    private static void OnBoost(byte k)
    {
        if (!Battle.Active || k >= Count) return;
        Until[k] = FlightWire.Mono() + BoostSec;
        if (Battle.LocalInShip) Fx.Hearing.Self("station_up", 0.45f);
    }

    // 全員: 0.1 秒ごと (Battle.Tick から)。止まっている受け持ちはホストが数えて配る (客は配られた値を使う)
    internal static void Tick(double now)
    {
        var c = AmongUsClient.Instance;
        if (c && c.AmHost && now >= _checkAt)
        {
            _checkAt = now + 0.5;
            Captive.Sites(Battle.AbyssId, Buf);
            int mask = 0;
            foreach (var (_, at) in Buf)
            {
                int k = At(at);
                if (k >= 0) mask |= 1 << k;
            }
            // 根の侵食の部屋も止まる
            if (BattleBlight.CreepOn)
            {
                int k = Of((SystemTypes)BattleBlight.CreepRoom);
                if (k >= 0) mask |= 1 << k;
            }
            if (mask != _sentMask || now >= _resendAt)
            {
                _sentMask = mask;
                _resendAt = now + ResendEvery;
                DownCall.Send((byte)mask);
            }
            OnDown((byte)mask);
        }
        if (Battle.LocalSeated && Arena.Active) ApplySpeed();
    }

    // 席の人の端末: 足の受け持ちを自分の船の性能へ (変わった時だけ)
    private static void ApplySpeed()
    {
        int s = State(Engine);
        if (s == _speedState) return;
        var v = FlightParams.Values;
        int c = FlightParams.Find("cruise"), b = FlightParams.Find("boost"), g = FlightParams.Find("boostRegen");
        if (!_saved) { _saved = true; _cruise0 = v[c]; _boost0 = v[b]; _regen0 = v[g]; }
        _speedState = s;
        float k = s < 0 ? EngineDown : s > 0 ? EngineUp : 1f;
        v[c] = _cruise0 * k;
        v[b] = _boost0 * k;
        v[g] = _regen0 * (s < 0 ? RegenDown : s > 0 ? RegenUp : 1f);
        Arena.PushParams();
    }

    // 席の人が 3D を出る時: 性能の値を元へ戻す
    internal static void RestoreSpeed()
    {
        _speedState = int.MinValue;
        if (!_saved) return;
        _saved = false;
        var v = FlightParams.Values;
        v[FlightParams.Find("cruise")] = _cruise0;
        v[FlightParams.Find("boost")] = _boost0;
        v[FlightParams.Find("boostRegen")] = _regen0;
    }

    // 札の 1 行: 普段どおりの所は灰色・止まっている所は赤・強い所は緑 + 残り秒
    internal static string Line()
    {
        var sb = new System.Text.StringBuilder();
        for (int k = 0; k < Count; k++)
        {
            if (k > 0) sb.Append("  ");
            int s = State(k), left = BoostLeft(k);
            string name = new Text(k == Gun ? "Battle.Station.Gun" : k == Engine ? "Battle.Station.Engine" : "Battle.Station.Shield");
            sb.Append(s < 0 ? "<color=#FF6A5A>" : left > 0 ? "<color=#8CE6A0>" : "<color=#B4B8C0>").Append(name);
            if (s < 0) sb.Append(' ').Append(new Text("Battle.Station.Off").ToString());
            else if (left > 0) sb.Append(' ').Append(left);
            sb.Append("</color>");
        }
        return sb.ToString();
    }

    internal static string Stat() => $"stations(gun={State(Gun)}/{BoostLeft(Gun)} engine={State(Engine)}/{BoostLeft(Engine)} shield={State(Shield)}/{BoostLeft(Shield)} speed={_speedState})";

    internal static void DebugBoost(int k) { if (k is >= 0 and < Count) { BoostCall.Send((byte)k); OnBoost((byte)k); } }
}
