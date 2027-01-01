using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using MoreRolesPlus.Native;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// マップの大きな絵を、展開から GPU の圧縮形式まで裏の作業で作っておく。
// 主スレッドで 1 枚ずつ展開して圧縮すると、飛行船の絵 (130 枚) で 5 秒以上止まり、展開に使った配列がゲーム側のヒープに残り続ける。
// ここでは画素を C++ の側だけに置き、主スレッドには出来た中身の転送だけを残す。
// Android は端末の圧縮形式が違うので、展開までを裏で済ませ、圧縮は受け取る時に Unity に任せる
internal static unsafe class PackedArt
{
#if ANDROID
    private const bool Bc = false;
    private const int MaxWorkers = 2;
#else
    private const bool Bc = true;
    private const int MaxWorkers = 4;
#endif
    private const long Ahead = 32L << 20; // 受け取りを待つ中身がこれを超えたら、裏の作業は休む (メモリの山を作らない)

    private sealed class Item
    {
        public string Res;
        public int State; // 0 = 待ち・1 = 作業中・2 = できた (P が 0 なら作れなかった)
        public IntPtr P;
        public int W, H, Alpha, Size;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Item> Items = new();
    private static readonly Queue<string> Wait = new();
    private static readonly Item[] Now = new Item[MaxWorkers]; // 作業中の物。長い展開の後は、ここから読み直す (Preload と同じ)
    private static readonly bool[] Busy = new bool[MaxWorkers];
    private static long _ready;
    private static int _native; // 0 = まだ・1 = 使える・2 = 使えない
    private static delegate* unmanaged[Cdecl]<byte*, int, int*, int*, int*, int*, byte*> _pack;
    private static delegate* unmanaged[Cdecl]<byte*, int, int*, int*, byte*> _decode;
    private static delegate* unmanaged[Cdecl]<byte*, void> _free;

    private static bool Usable()
    {
        if (_native != 0) return _native == 1;
        IntPtr p = MrpNative.Export("mrp_img_pack"), d = MrpNative.Export("mrp_img_decode"), f = MrpNative.Export("mrp_img_free");
        _pack = (delegate* unmanaged[Cdecl]<byte*, int, int*, int*, int*, int*, byte*>)p;
        _decode = (delegate* unmanaged[Cdecl]<byte*, int, int*, int*, byte*>)d;
        _free = (delegate* unmanaged[Cdecl]<byte*, void>)f;
        _native = p != IntPtr.Zero && d != IntPtr.Zero && f != IntPtr.Zero ? 1 : 2;
        return _native == 1;
    }

    // この順で作り始める。前に頼んであって、まだ手を付けていない物も、この順に並べ直す
    internal static void Start(IEnumerable<string> all)
    {
        if (!Usable()) return;
        lock (Gate)
        {
            Wait.Clear();
            foreach (string res in all)
            {
                if (!Items.TryGetValue(res, out var it)) Items[res] = it = new Item { Res = res };
                if (it.State == 0) Wait.Enqueue(res);
            }
        }
        Kick();
    }

    private static void Kick()
    {
        int most = Math.Clamp(Environment.ProcessorCount / 2, 1, MaxWorkers);
        lock (Gate)
            for (int i = 0; i < most && Wait.Count > 0 && _ready < Ahead; i++)
            {
                if (Busy[i]) continue;
                Busy[i] = true;
                int slot = i;
                ThreadPool.UnsafeQueueUserWorkItem(_ => Work(slot), null);
            }
    }

    private static void Work(int slot)
    {
        while (true)
        {
            string res = null;
            lock (Gate)
            {
                while (Wait.Count > 0 && _ready < Ahead)
                {
                    if (!Items.TryGetValue(Wait.Dequeue(), out var it) || it.State != 0) continue; // 先に受け取られた
                    it.State = 1;
                    Now[slot] = it;
                    res = it.Res;
                    break;
                }
                if (res == null) { Busy[slot] = false; return; }
            }
            Item made = null;
            try { made = Make(res); }
            catch { } // 受け取る側が今までの読み方で読み直して、理由を書く
            lock (Gate)
            {
                var it = Now[slot];
                Now[slot] = null;
                Fill(it, made);
                Monitor.PulseAll(Gate);
            }
        }
    }

    private static void Fill(Item it, Item made)
    {
        if (made != null) { it.P = made.P; it.W = made.W; it.H = made.H; it.Alpha = made.Alpha; it.Size = made.Size; }
        it.State = 2;
        _ready += it.Size;
    }

    private static Item Make(string res)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        if (s == null) return null;
        // 埋め込みの中身は DLL ごとメモリに見えているので、写さずにその場から読む
        bool clear = !res.EndsWith(".jpg", StringComparison.Ordinal);
        if (s is UnmanagedMemoryStream seen) return Make(seen.PositionPointer, (int)seen.Length, clear);
        var b = new byte[s.Length];
        s.CopyTo(new MemoryStream(b));
        fixed (byte* p = b) return Make(p, b.Length, clear);
    }

    private static Item Make(byte* data, int len, bool clear)
    {
        int w = 0, h = 0, alpha = 1, size = 0;
        byte* made = Bc ? _pack(data, len, &w, &h, &alpha, &size) : _decode(data, len, &w, &h);
        if (made == null) return null;
        if (!Bc)
        {
            // 透けの無い絵は 3 バイトに詰めて渡す (4 バイトのまま圧縮させると、透けを持つ 2 倍の大きさの形式になる)
            alpha = clear ? 1 : 0;
            size = w * h * (clear ? 4 : 3);
            if (!clear)
                for (int i = 1, n = w * h; i < n; i++)
                {
                    made[i * 3] = made[i * 4];
                    made[i * 3 + 1] = made[i * 4 + 1];
                    made[i * 3 + 2] = made[i * 4 + 2];
                }
        }
        return new Item { P = (IntPtr)made, W = w, H = h, Alpha = alpha, Size = size };
    }

    // もう出来ているか (待たずに受け取れる)
    internal static bool Done(string res)
    {
        if (!Usable()) return true;
        lock (Gate) return !Items.TryGetValue(res, out var it) || it.State == 2;
    }

    // 絵を受け取る。頼んでいない・まだ始まっていない物はここで作り、作業中なら終わりを待つ。扱えない絵は null (呼ぶ側が今までどおり読む)
    internal static Texture2D Take(string res)
    {
        if (!Usable()) return null;
        Item it;
        lock (Gate)
        {
            if (Items.Remove(res, out it))
            {
                while (it.State == 1) Monitor.Wait(Gate);
                if (it.State == 2) _ready -= it.Size;
            }
        }
        if (it == null || it.State == 0) it = Make(res);
        Kick();
        if (it == null || it.P == IntPtr.Zero) return null;
        try
        {
            var form = !Bc ? it.Alpha != 0 ? TextureFormat.RGBA32 : TextureFormat.RGB24 : it.Alpha != 0 ? TextureFormat.DXT5 : TextureFormat.DXT1;
            var tex = new Texture2D(it.W, it.H, form, false) { wrapMode = TextureWrapMode.Clamp };
            tex.LoadRawTextureData(it.P, it.Size);
            if (!Bc) tex.Compress(true);
            tex.Apply(false, true);
            return tex;
        }
        finally { _free((byte*)it.P); }
    }

    // 使わずに終わった分を捨てる
    internal static void Drop()
    {
        lock (Gate)
        {
            Wait.Clear();
            foreach (var it in Items.Values)
            {
                while (it.State == 1) Monitor.Wait(Gate);
                if (it.P != IntPtr.Zero) _free((byte*)it.P);
            }
            Items.Clear();
            _ready = 0;
        }
    }
}
