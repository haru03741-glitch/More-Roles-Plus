using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 台本どおりの映像の進行役。カメラと船の姿勢は軌道の表を C++ が当てる。ここは表の後ろに付いた台本の出来事
// (敵機を船の枠へ出す・消す・爆発させる・弾を出す) を、表の時刻に合わせて実行する。
// 台本の出来事 = 'MRPX'・個数 → 個数 × (時刻・種類・船の枠・数値 7 つ)。
//   種類 1 = 出す (位置 3・向き 4) / 2 = 消す / 3 = 爆発させて消す / 4 = 弾 (出た所 3・速度 3・寿命)。枠 -1 = 見ている人の船
internal static class FlightCine
{
    private struct Act { public float T; public int Kind, Slot; public float A, B, C, D, E, F, G; }
    private const int Stride = 40;
    private static Act[] _acts = Array.Empty<Act>();
    private static int _next;
    // 自分が出した枠 (片付ける時にだけ触る)
    private static uint _mine;
    private static int _shotFrame;
    internal static bool On { get; private set; }
    internal static int Count => _acts.Length;

    internal static bool Load(byte[] data)
    {
        Ctl(0, 0f);
        _acts = Array.Empty<Act>();
        if (!Arena.CineLoad(data)) return false;
        _acts = Parse(data);
        return true;
    }

    // 表の頭と軌道を飛ばして、後ろの台本の出来事を読む (表の中身は C++ が読み込みの時に確かめてある)
    private static Act[] Parse(byte[] d)
    {
        int frames = BitConverter.ToInt32(d, 12), tracks = BitConverter.ToInt32(d, 16), events = BitConverter.ToInt32(d, 20);
        long at = 24;
        for (int i = 0; i < tracks; i++) at += 12 + (long)frames * (7 + BitConverter.ToInt32(d, (int)at + 8)) * 4;
        at += (long)events * 8;
        if (at + 8 > d.Length || BitConverter.ToUInt32(d, (int)at) != 0x5850524Du) return Array.Empty<Act>();
        int n = BitConverter.ToInt32(d, (int)at + 4);
        at += 8;
        if (n < 0 || n > 4096 || at + (long)n * Stride > d.Length) return Array.Empty<Act>();
        var acts = new Act[n];
        float last = float.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            int o = (int)at + i * Stride;
            float F(int k) => BitConverter.ToSingle(d, o + 12 + k * 4);
            acts[i] = new Act { T = BitConverter.ToSingle(d, o), Kind = BitConverter.ToInt32(d, o + 4), Slot = BitConverter.ToInt32(d, o + 8), A = F(0), B = F(1), C = F(2), D = F(3), E = F(4), F = F(5), G = F(6) };
            // 時刻の順に並んでいない台本は使わない (途中から再生する時に、どこまで済んだかを番号 1 つで持つため)
            if (!(acts[i].T >= last)) return Array.Empty<Act>();
            last = acts[i].T;
        }
        return acts;
    }

    // op: 0 = やめる / 1 = t から再生 / 2 = t で止めて見せ続ける / 3 = 止める・続ける / ほか = 今の時刻を聞くだけ
    internal static float Ctl(int op, float t)
    {
        if (op == 0) { Clear(); return Arena.CineCtl(0, 0f); }
        float now = Arena.CineCtl(op, t);
        if ((op == 1 || op == 2) && now >= 0f)
        {
            On = true;
            Arena.CineHideAim = true;
            Seek(t);
        }
        return now;
    }

    // 時刻 t の時点で出ているはずの敵機だけを出し直す (途中から流す・止めて見る)
    private static void Seek(float t)
    {
        Span<int> last = stackalloc int[FlightNative.MaxShips];
        last.Fill(-1);
        int i = 0;
        for (; i < _acts.Length && _acts[i].T <= t; i++)
        {
            ref Act a = ref _acts[i];
            if (a.Kind >= 1 && a.Kind <= 3 && a.Slot > 0 && a.Slot < last.Length) last[a.Slot] = a.Kind == 1 ? i : -1;
        }
        _next = i;
        for (int s = 1; s < last.Length; s++)
        {
            if (last[s] >= 0) Spawn(ref _acts[last[s]]);
            else Remove(s, false);
        }
    }

    private static void Spawn(ref Act a)
    {
        if (a.Slot <= 0 || a.Slot >= FlightNative.MaxShips) return;
        Remove(a.Slot, false);
        if (Arena.CineSpawn(a.Slot, ModelBank.Drone, new Vector3(a.A, a.B, a.C), new Quaternion(a.D, a.E, a.F, a.G))) _mine |= 1u << a.Slot;
    }

    private static void Remove(int slot, bool explode)
    {
        if (slot <= 0 || slot >= FlightNative.MaxShips || (_mine & (1u << slot)) == 0) return;
        Arena.CineRemove(slot, explode);
        _mine &= ~(1u << slot);
    }

    internal static void Tick()
    {
        if (!On) return;
        float t = Arena.CineCtl(-1, 0f);
        // 最後まで流れた (C++ が再生を終えた)
        if (t < 0f) { Clear(); return; }
        while (_next < _acts.Length && _acts[_next].T <= t)
        {
            ref Act a = ref _acts[_next++];
            if (a.Kind == 1) Spawn(ref a);
            else if (a.Kind == 2 || a.Kind == 3) Remove(a.Slot, a.Kind == 3);
            else if (a.Kind == 4)
            {
                if (a.Slot > 0 && (_mine & (1u << a.Slot)) == 0) continue;
                Arena.CineBolt(a.Slot, new Vector3(a.A, a.B, a.C), new Vector3(a.D, a.E, a.F), a.G);
                // 砲声は 1 フレームに 1 回 (同じフレームに何発出ても重ねない)
                int f = Time.frameCount;
                if (f != _shotFrame) { _shotFrame = f; FlightSound.Fire(false, a.Slot < 0 ? 1f : 0.45f); }
            }
        }
    }

    private static void Clear()
    {
        if (!On) return;
        On = false;
        Arena.CineHideAim = false;
        for (int s = 1; s < FlightNative.MaxShips; s++) Remove(s, false);
    }

    // 3D の場面を出た (船の物は場面ごと消えている)
    internal static void Reset()
    {
        On = false;
        _mine = 0;
        _next = 0;
        Arena.CineHideAim = false;
    }
}
