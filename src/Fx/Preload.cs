using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using MoreRolesPlus.Native;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 埋め込みの絵 (PNG) と効果音 (Opus) を、使う前に裏の作業で展開しておく。
// 展開は大きな絵で 100ms を超えることがあり、使う瞬間にすると画面が止まる。主スレッドに残るのは展開済みの中身の転送だけ。
// 頼んだ順に 1 つずつ展開し、終わった物から 1 フレームに 1 つだけ受け取る。
// 受け取りは今までの読み方 (ButtonIcons.Load・PortSound.Get など) をそのまま呼ぶ: 展開済みならそれを使い、まだならその場で展開する。
internal static unsafe class Preload
{
    internal sealed class Item
    {
        public string Res;
        public bool Sound;
        public Action Use;          // null = 展開だけ (後ろに並べた Step がまとめて受け取る)
        public Func<bool> When;     // Step が待つ条件
        public int State;       // 0 = 待ち・1 = 展開中・2 = できた (P が 0 なら読めなかった)
        public IntPtr P;
        public int W, H;        // 絵 = 幅と高さ・音 = 点の数とチャンネル
        public bool Taken;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Item> Items = new();
    private static readonly Queue<Item> Wait = new();   // 裏の作業が取る
    private static readonly Queue<Item> Uses = new();   // 主スレッドが受け取る (頼んだ順)
    private static bool _running;
    private static Item _now;                           // 裏の作業が展開している物。長い展開の間に GC が動かしても見失わないように、終わったらここから読み直す
    private static int _native;                         // 0 = まだ・1 = 使える・2 = 使えない
    private static delegate* unmanaged[Cdecl]<byte*, int, int*, int*, byte*> _decode;
    private static delegate* unmanaged[Cdecl]<byte*, void> _free;

    internal static bool Idle => Uses.Count == 0;

    private static bool Ready()
    {
        if (_native != 0) return _native == 1;
        IntPtr d = MrpNative.Export("mrp_img_decode"), f = MrpNative.Export("mrp_img_free");
        _decode = (delegate* unmanaged[Cdecl]<byte*, int, int*, int*, byte*>)d;
        _free = (delegate* unmanaged[Cdecl]<byte*, void>)f;
        _native = d != IntPtr.Zero && f != IntPtr.Zero ? 1 : 2;
        return _native == 1;
    }

    // 絵を先に展開する。use = 受け取る時に呼ぶ読み込み (主スレッド)
    internal static void Image(string folder, string name, Action use) => Add($"MoreRolesPlus.Resources.{folder}.{name}.png", false, use);

    internal static void Icon(string name, float pixelsPerUnit, Vector2 pivot) => Image("Icons", name, () => ButtonIcons.Load(name, pixelsPerUnit, pivot));

    internal static void Sound(string name)
    {
        if (!PortSound.Cached(name)) Add(PortSound.PackedRes(name), true, () => PortSound.Get(name));
    }

    // まだ受け取っていない音のうち、名前がこの頭で始まる物をやめる (展開した中身は Tick が捨てる)
    internal static void CancelSounds(string head)
    {
        string res = PortSound.PackedRes(head);
        res = res.Substring(0, res.LastIndexOf('.'));
        foreach (var it in Uses) if (it.Sound && it.Res.StartsWith(res, StringComparison.Ordinal)) it.Use = static () => { };
    }

    // 展開の要らない準備 (主スレッドの仕事) を、同じ列に 1 フレームに 1 つずつ並べる
    internal static void Step(Action use, Func<bool> when = null) => Uses.Enqueue(new Item { State = 2, Use = use, When = when });

    private static void Add(string res, bool sound, Action use)
    {
        var it = new Item { Res = res, Sound = sound, Use = use };
        if (!Ready()) { it.State = 2; Uses.Enqueue(it); return; } // 展開は受け取る時 (今までどおり)
        lock (Gate)
        {
            if (Items.ContainsKey(res)) return;
            Items[res] = it;
            Wait.Enqueue(it);
            Uses.Enqueue(it);
            if (_running) return;
            _running = true;
        }
        ThreadPool.UnsafeQueueUserWorkItem(_ => Work(), null);
    }

    private static void Work()
    {
        while (true)
        {
            Item it;
            lock (Gate)
            {
                do
                {
                    if (Wait.Count == 0) { _running = false; return; }
                    it = Wait.Dequeue();
                } while (it.Taken);
                it.State = 1;
                _now = it;
            }
            (IntPtr p, int w, int h) got = default;
            try { got = Decode(it.Res, it.Sound); }
            catch { got = default; } // 受け取る側がその場で読み直して理由を書く
            lock (Gate)
            {
                it = _now;
                _now = null;
                it.P = got.p; it.W = got.w; it.H = got.h;
                it.State = 2;
                Monitor.PulseAll(Gate);
            }
        }
    }

    private static (IntPtr p, int w, int h) Decode(string res, bool sound)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        if (s == null) return default;
        using var ms = new MemoryStream((int)s.Length);
        s.CopyTo(ms);
        byte[] b = ms.GetBuffer(); // 長さちょうどで作ってある
        int w = 0, h = 0;
        IntPtr made;
        fixed (byte* p = b)
        {
            if (!sound) made = (IntPtr)_decode(p, b.Length, &w, &h);
            else
            {
                int rate = PortSound.RateOf(res);
                w = MrpNative.SfxInfo(p, b.Length, &h) / (PortSound.FullRate / rate);
                if (w <= 0 || h < 1) return default;
                var o = (float*)NativeMemory.Alloc((nuint)w * (nuint)h, sizeof(float));
                w = MrpNative.SfxUnpack(p, b.Length, o, w, rate);
                if (w <= 0) { NativeMemory.Free(o); return default; }
                made = (IntPtr)o;
            }
        }
        return (made, w, h);
    }

    // 展開済みの中身を受け取る (使い終わったら Free)。頼んでいない・まだ始まっていない・読めなかった時は null (呼ぶ側がその場で読む)。
    // 展開の途中なら終わりを待つ
    internal static Item Take(string res)
    {
        Item it;
        lock (Gate)
        {
            if (!Items.Remove(res, out it)) return null;
            if (it.State == 0) { it.Taken = true; it.State = 2; return null; }
            while (it.State == 1) Monitor.Wait(Gate);
        }
        return it.P == IntPtr.Zero ? null : it;
    }

    internal static void Free(Item it)
    {
        if (it.P == IntPtr.Zero) return;
        if (it.Sound) NativeMemory.Free((void*)it.P);
        else _free((byte*)it.P);
        it.P = IntPtr.Zero;
    }

    // 毎フレーム: 終わった物を 1 つだけ受け取る
    internal static void Tick()
    {
        if (Uses.Count == 0) return;
        var it = Uses.Peek();
        if (Volatile.Read(ref it.State) != 2 || it.When != null && !it.When()) return;
        Uses.Dequeue();
        if (it.Use == null) return;
        try { it.Use(); }
        catch (Exception e) { Plugin.Logger.LogWarning($"preload {it.Res}: {e.Message}"); }
        // 先に別の道で読まれていて使われなかった
        if (it.Res != null && Take(it.Res) is { } left) Free(left);
    }
}
