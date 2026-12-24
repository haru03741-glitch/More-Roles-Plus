using System;
using System.Collections.Generic;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物との戦いの間の時戻し。2D の人・タスク・地形は TimeRewind がそのまま戻し、ここは戦いの側を戻す:
//   全員 = 船体と化物の耐久・残り時間・自分が操っている物の所と技の待ち (0.25 秒ごとに TimeRewind の枠と同じ番号へ控える)
//   ホスト = 区画の傷・ひずみ・根とヘドロ・棺の進み。戻し先の値は、戻す合図より先に全員へ配る (Back)
//   3D の画面 = 録っておいた絵を逆に流し (BattleReplay)、その裏で 3D に入り直して街と船を戻し先の形に組み直す
// 戻るのは戦いの始まりより後までで、戦いの間の会議もまたがない。眷属や与する答えは本人の意思なので戻さない
internal static class BattleRewind
{
    private const int Slots = 100; // TimeRewind の枠と同じ数

    private sealed class Snap
    {
        public long Ms;
        public bool Ok, Host, Final, In;
        public float Hull, Monster, Left;
        public int Seat;
        public readonly float[] Boost = new float[BattleStations.Count];
        public readonly float[] Sector = new float[14], Load = new float[14], Cracked = new float[14];
        public BattleBlight.Saved Blight;
        public List<CasketSave> Caskets;
        public Vector3 P;
        public Quaternion Q;
        public Waits W;
    }

    internal struct CasketSave { public byte Site, Roots, Lid; public ushort Nails; }

    // 化物の技の待ちの残り (秒) と、根を張っている所
    internal struct Waits { public float Tongue, Bite, Rite, Bloom, Lunge; public Vector3 Home; }

    internal struct Back
    {
        public float Hull, Monster, Left;
        public bool Final;
        public byte Seat; // 255 = 空席
        public float Boost0, Boost1, Boost2;
        public BattleBlight.Saved Blight;
        public List<(int Bld, byte State)> City; // 戻し先でこの状態だった棟 (0 = 無傷・1 = 燃えている)
    }

    private static readonly Snap[] Ring = new Snap[Slots];
    private static Back? _back;
    private static bool _on, _rebuild, _rebuilt;
    private static int _slot, _wait;
    private static float _wasHull, _wasMonster, _wasLeft; // 逆再生の前の値 (打ち切られたらここへ戻す)
    internal static int Rewinds; // 確認用
    internal static double EnterMs;

    // 逆再生の間 (3D の動きと戦いの計算を止める)
    internal static bool On => _on;

    // 戦いの間でも戻せるか。船を替えている途中は座標が落ち着くまで控えない
    internal static bool Ready => Battle.Active && (!ShipSwap.Active || ShipSwap.Settled);

    private static readonly RemoteCall<Back> BackCall = new("BattleRewind.Back", Route.HostToAll, Write, Read, (_, b) => _back = b);

    private static void Write(Hazel.MessageWriter w, Back b)
    {
        w.Write(b.Hull); w.Write(b.Monster); w.Write(b.Left); w.Write(b.Final); w.Write(b.Seat);
        w.Write(b.Boost0); w.Write(b.Boost1); w.Write(b.Boost2);
        w.Write(b.Blight.Room); w.Write(b.Blight.X); w.Write(b.Blight.Y); w.Write(b.Blight.Cut);
        w.Write(b.Blight.SludgeLeft); w.Write(b.Blight.Wipe); w.Write(b.Blight.ReadyLeft);
        w.Write((byte)b.City.Count);
        foreach (var (k, st) in b.City) { w.Write((ushort)k); w.Write(st); }
    }

    private static Back Read(Hazel.MessageReader r)
    {
        var b = new Back
        {
            Hull = r.ReadSingle(), Monster = r.ReadSingle(), Left = r.ReadSingle(), Final = r.ReadBoolean(), Seat = r.ReadByte(),
            Boost0 = r.ReadSingle(), Boost1 = r.ReadSingle(), Boost2 = r.ReadSingle(),
            Blight = new BattleBlight.Saved
            {
                Room = r.ReadByte(), X = r.ReadSingle(), Y = r.ReadSingle(), Cut = r.ReadSingle(),
                SludgeLeft = r.ReadSingle(), Wipe = r.ReadSingle(), ReadyLeft = r.ReadSingle(),
            },
        };
        int n = r.ReadByte();
        b.City = new List<(int, byte)>(n);
        for (int i = 0; i < n; i++) b.City.Add((r.ReadUInt16(), r.ReadByte()));
        return b;
    }

    // ---- 控える (TimeRewind の 1 枠ごと) ----

    internal static void Capture(int s, long now)
    {
        var p = Ring[s];
        if (!Battle.Active) { if (p != null) p.Ok = false; return; }
        p ??= Ring[s] = new Snap();
        p.Ok = true;
        p.Ms = now;
        p.Hull = Battle.HullHp;
        p.Monster = Battle.MonsterHp;
        p.Left = Battle.Left;
        p.Final = Battle.Final;
        p.Seat = Battle.SeatPid;
        BattleStations.SaveBoost(p.Boost);
        p.In = Arena.Active && Arena.LocalMotionPose(out p.P, out p.Q);
        if (p.In && Arena.LocalModel == 1) p.W = SaveWaits();
        p.Host = false;
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return;
        p.Host = true;
        Battle.SaveSectors(p.Sector);
        HullStress.Save(p.Load, p.Cracked);
        p.Blight = BattleBlight.HostSave();
        p.Caskets = Roles.CasketWork.HostSave();
    }

    private static Waits SaveWaits()
    {
        double now = FlightWire.Mono();
        Monster.SaveWaits(now, out float t, out float b);
        return new Waits { Tongue = t, Bite = b, Rite = Rites.WaitLeft, Bloom = Bloom.WaitLeft, Lunge = Lunge.WaitLeft, Home = Lunge.Home };
    }

    internal static void Clear()
    {
        foreach (var p in Ring) if (p != null) { p.Ok = false; p.Caskets = null; }
        _back = null;
        if (_on) End(false);
        ArenaExit();
    }

    // 3D を出た (席を立った・戦いの終わり・会議)。逆再生の間の入り直しでは録った絵を残し、終わりに片付ける
    internal static void ArenaExit()
    {
        DropPilot();
        if (!_on) BattleReplay.Clear();
    }

    // ---- 戻す ----

    // ホスト: 戻す合図の直前。slot = 戻し先の枠
    internal static void HostSend(int slot)
    {
        _back = null;
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || !Battle.Active || slot < 0 || Ring[slot] is not { Ok: true } p) return;
        var b = new Back
        {
            Hull = p.Hull, Monster = p.Monster, Left = p.Left, Final = p.Final, Seat = p.Seat < 0 ? (byte)255 : (byte)p.Seat,
            Boost0 = p.Boost[0], Boost1 = p.Boost[1], Boost2 = p.Boost[2],
            Blight = p.Host ? p.Blight : BattleBlight.HostSave(),
            City = CitySync.Before(p.Ms),
        };
        BackCall.Send(b);
        _back = b;
    }

    // 全員: 逆再生の始まり
    internal static void Begin(int slot)
    {
        if (!Battle.Active || _back is not { } b) return;
        _on = true;
        _slot = slot;
        _rebuild = _rebuilt = false;
        _wait = 0;
        _wasHull = Battle.HullHp;
        _wasMonster = Battle.MonsterHp;
        _wasLeft = Battle.Left;
        CitySync.Rewind(b.City, slot >= 0 && Ring[slot] is { Ok: true } at ? at.Ms : long.MinValue);
        if (!Arena.Active)
        {
            if (b.City.Count > 0) OuterCity.Stop(); // 窓の外の街は、次に見えた時に戻し先の姿で組み直す
            return;
        }
        BattleReplay.Start();
        var lp = PlayerControl.LocalPlayer;
        // 戻し先でも操っている人だけが組み直す (席を降りる人は終わりに 3D を出る)
        _rebuild = lp && (Battle.LocalIsAbyss || b.Seat == lp.PlayerId);
    }

    // 毎フレーム (Arena.Tick の頭)。真 = 3D の動きを止めておく
    internal static bool HoldArena()
    {
        if (!_on) return false;
        // 録った絵が画面に出てから、その裏で組み直す
        if (_rebuild && !_rebuilt && ++_wait >= 3)
        {
            _rebuilt = true;
            var p = Ring[_slot];
            bool own = p is { Ok: true, In: true };
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Battle.Reenter(own ? p.P : null, own ? p.Q : null, own ? p.W.Home : null);
            EnterMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        }
        return true;
    }

    // 逆再生の途中: 世界の時刻 ms の絵と数字を見せる (数字は見せるだけで、終わりに配られた値へ揃える)
    internal static void Show(long ms, int slot)
    {
        if (!_on) return;
        BattleReplay.Show(ms);
        if (slot >= 0 && Ring[slot] is { Ok: true } p) Battle.ShowPast(p.Hull, p.Monster, p.Left);
    }

    // 逆再生の終わり。done = 戻しきった (偽 = 会議や戦いの終わりで打ち切った)
    internal static void End(bool done)
    {
        if (!_on) return;
        _on = false;
        BattleReplay.Stop();
        if (!Arena.Active) BattleReplay.Clear();
        var got = _back;
        _back = null;
        if (!Battle.Active || got is not { } b) return;
        if (!done)
        {
            Battle.ShowPast(_wasHull, _wasMonster, _wasLeft);
            return;
        }
        Battle.Rewound(b.Hull, b.Monster, b.Left, b.Final);
        BattleStations.LoadBoost(b.Boost0, b.Boost1, b.Boost2);
        BattleBlight.Rewound(b.Blight);
        var p = Ring[_slot];
        bool own = p is { Ok: true };
        if (own && p.In && Battle.LocalIsAbyss) LoadWaits(p.W);
        Rewinds++;
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return;
        if (own && p.Host)
        {
            Battle.LoadSectors(p.Sector);
            HullStress.Restore(p.Load, p.Cracked);
            Roles.CasketWork.HostRestore(p.Caskets);
        }
        Battle.HostRewound(b.Seat == 255 ? -1 : b.Seat);
    }

    private static void LoadWaits(in Waits w)
    {
        Monster.LoadWaits(FlightWire.Mono(), w.Tongue, w.Bite);
        Rites.WaitLeft = w.Rite;
        Bloom.WaitLeft = w.Bloom;
        Lunge.WaitLeft = w.Lunge;
    }

    // ---- 席に着いた時戻しの人の操作 (T 長押し・スマホは丸いボタン) ----

    private static float _hold = -1f;
    internal static bool TouchHeld;
    internal static float ForceHold; // 確かめ用: 残り秒の間、押している扱い
    private static TMPro.TextMeshPro _tip;
    private static int _tipShown = -1; // 今の案内 (種類 × 1000 + 秒)。変わった時だけ字を組み立てる

    internal static bool LocalPilotCan => Battle.LocalSeated && Arena.Active && RoleState.Local is Roles.Crew.Rewinder;

    private static void DropPilot()
    {
        _hold = -1f;
        if (_tip) UnityEngine.Object.Destroy(_tip.transform.parent.gameObject);
        _tip = null;
        _tipShown = -1;
    }

    internal static void TickPilot()
    {
        if (!LocalPilotCan || _on || MeetingHud.Instance || FlightGear.MenuOpen)
        {
            if (_tip || _hold >= 0f) DropPilot();
            return;
        }
        var rw = (Roles.Crew.Rewinder)RoleState.Local;
        bool down = Input.GetKey(KeyCode.T) || TouchHeld || ForceHold > 0f;
        if (ForceHold > 0f) ForceHold -= Time.deltaTime;
        float lo = Roles.Crew.Rewinder.MinSeconds, hi = Math.Max(lo, (float)Roles.Crew.Rewinder.Seconds);
        if (down && (rw.PilotReady || _hold >= 0f)) _hold = _hold < 0f ? lo : Math.Min(hi, _hold + Time.deltaTime);
        else if (_hold >= 0f)
        {
            int s = (int)_hold;
            _hold = -1f;
            rw.PilotUse(s);
        }
        int wait = rw.PilotWait;
        int show = _hold >= 0f ? 1000 + (int)_hold : rw.PilotReady ? (FlightTouch.Wanted ? 3000 : 2000) : wait > 0 ? 4000 + wait : 0;
        if (!_tip)
        {
            _tip = FlightHud.Caption("MrpBattleRewindTip");
            _tipShown = -1;
            // 加速の計器と操作の案内の上。スマホでは右下がボタンの扇なので、時戻しのボタンのすぐ上
            if (_tip) _tip.transform.parent.localPosition += FlightTouch.Wanted ? new Vector3(-3.4f, 2.15f, 0f) : new Vector3(0f, 1.2f, 0f);
        }
        if (!_tip || show == _tipShown) return;
        _tipShown = show;
        _tip.text = show switch
        {
            0 => "",
            < 2000 => new Text("Battle.Hud.RewindHold").With("n", show - 1000).ToString(),
            2000 => new Text("Battle.Hud.RewindKey").ToString(),
            3000 => new Text("Battle.Hud.RewindTouch").ToString(),
            _ => new Text("Battle.Hud.RewindWait").With("n", show - 4000).ToString(),
        };
    }

    internal static string Stat() => $"battlerewind on={_on} n={Rewinds} enter={EnterMs:0}ms {BattleReplay.Stat()}";
}
