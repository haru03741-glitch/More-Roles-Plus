using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Native;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 儀式が成った深淵本人の画面だけに流す映像 (会場の中で木になり、根を伝って床の下へ落ちる・24 コマ/秒)。
// 事前に描いたコマ (rite_cut_<設え>.cine) は、体を黒で描いた絵と、本人の色が当たる所の重み 2 枚 (赤い灯りに照らされた分・それ以外)。
// 重み × 本人の色を足すと、その人の色の絵になる。展開は C++ の部品を作業スレッドで先に回し、主スレッドは絵を写すだけ。
// 終わっても最後のコマを出したまま待つ (次の場面を裏で用意してから、使い手が Stop を呼ぶ)。
// 役職の発表の映像 (PlayIn・本人の色を使わない絵) も同じ流し方で、板を発表の画面の子に置く
internal static unsafe class RiteCut
{
    private const int Head = 32, Rec = 6, Slots = 5, Order = 32000;

    private static Stream _stream;
    private static byte* _data;
    private static byte[] _copy;
    private static GCHandle _copyPin;
    private static int _w, _h, _n, _fps;
    private static long _blob;
    private static readonly float[] Lamp = new float[6]; // 重みの 2 枚が受けている灯りの色 (赤い灯り・それ以外)
    private static readonly float[] Body = new float[3];

    private static Thread _worker;
    private static volatile bool _stop, _busy;
    private static int _want, _claim, _shown = -1;
    private static readonly int[] SlotFrame = new int[Slots];
    private static readonly byte[][] SlotBuf = new byte[Slots][];
    private static readonly GCHandle[] SlotPin = new GCHandle[Slots];

    private static GameObject _root;
    private static Texture2D _tex;
    private static Sprite _sprite;
    private static SpriteRenderer _sr;
    private static float _lit = 1f;
    private static long _start;
    private static bool _on, _wait;
    private static int _missed;

    internal static bool On => _on;
    internal static float Length => _fps > 0 ? _n / (float)_fps : 0f;

    internal static bool Play(string style, int colorId)
    {
        var hud = Vanilla.Hud;
        if (!hud || !hud.UICamera) return false;
        float sh = hud.UICamera.orthographicSize * 2f;
        return Start($"rite_cut_{style}", colorId, false, () =>
        {
            var go = FxRoot.NewHud("MrpRiteCut");
            float z = hud.FullScreen ? hud.FullScreen.transform.localPosition.z : -500f;
            go.transform.localPosition = FxMath.V3(0f, 0f, z + 0.5f);
            return go;
        }, sh * hud.UICamera.aspect, sh);
    }

    // parent の (x, y, z) を中心に w×h を覆う板で流す (parent が消えると一緒に終わる)。時計は 1 コマ目が出た時から
    internal static bool PlayIn(string name, Transform parent, float x, float y, float z, float w, float h, int layer) =>
        Start(name, 0, true, () =>
        {
            var go = new GameObject("MrpReveal") { layer = layer };
            go.transform.SetParent(parent, false);
            go.transform.localPosition = FxMath.V3(x, y, z);
            return go;
        }, w, h);

    // 素材を先に一度読んでおく (初めて触る時はディスクから読むので、1 コマ目が遅れる)
    internal static void Warm(string name) => ThreadPool.QueueUserWorkItem(_ =>
    {
        try
        {
            using var s = typeof(RiteCut).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Cinema.{name}.cine");
            if (s == null) return;
            var buf = new byte[65536];
            while (s.Read(buf, 0, buf.Length) > 0) { }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[RiteCut] warm: {e.Message}"); }
    });

    // 1 コマ目が出てからの秒 (まだなら -1)
    internal static float Now => !_on || _shown < 0 ? -1f : (float)((System.Diagnostics.Stopwatch.GetTimestamp() - _start) / (double)System.Diagnostics.Stopwatch.Frequency);

    private static bool Start(string name, int colorId, bool wait, Func<GameObject> board, float w, float h)
    {
        if (_on || _busy || !MrpNative.Loaded || MrpNative.CineFrame == null) return false;
        // 前の回で作業スレッドが時間内に抜けなかった時の残り
        if (_worker != null) { _worker = null; Close(); Free(); }
        try
        {
            if (!Open($"MoreRolesPlus.Resources.Cinema.{name}.cine")) return false;
            SetColor(colorId);
            Build(board(), wait ? 0 : Order, w, h);
            _wait = wait;
            for (int i = 0; i < Slots; i++)
            {
                if (SlotBuf[i] == null || SlotBuf[i].Length < _w * _h * 4)
                {
                    if (SlotPin[i].IsAllocated) SlotPin[i].Free();
                    SlotBuf[i] = new byte[_w * _h * 4];
                    SlotPin[i] = GCHandle.Alloc(SlotBuf[i], GCHandleType.Pinned);
                }
                SlotFrame[i] = -1;
            }
            _want = _claim = _missed = 0;
            _shown = -1;
            _stop = false;
            _busy = true;
            _worker = new Thread(Work) { IsBackground = true, Name = "MrpRiteCut" };
            _worker.Start();
            _start = System.Diagnostics.Stopwatch.GetTimestamp();
            _on = true;
            return true;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"[RiteCut] play: {e}");
            _on = true;
            if (_worker == null || !_worker.IsAlive) _busy = false;
            Stop();
            return false;
        }
    }

    internal static void Stop()
    {
        if (!_on) return;
        _on = false;
        // 展開の途中で素材を手放さない (作業スレッドが抜けてから)
        _stop = true;
        if (_worker != null && !_worker.Join(1000)) Plugin.Logger.LogWarning("[RiteCut] worker still running"); // 抜けた時に次の Play が片付ける
        else { _worker = null; Close(); Free(); }
        if (_root) UnityEngine.Object.Destroy(_root);
        if (_sprite) UnityEngine.Object.Destroy(_sprite);
        if (_tex) UnityEngine.Object.Destroy(_tex);
        _root = null;
        _sr = null;
        _sprite = null;
        _tex = null;
        Plugin.Logger.LogInfo($"[RiteCut] stop shown={_shown}/{_n} missed={_missed}");
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (!_on) return;
        if (!_root) { Stop(); return; } // HUD ごと消えた (場面が替わった)
        if (_wait && _shown < 0) _start = System.Diagnostics.Stopwatch.GetTimestamp();
        int f = (int)((System.Diagnostics.Stopwatch.GetTimestamp() - _start) * _fps / System.Diagnostics.Stopwatch.Frequency);
        if (f >= _n) f = _n - 1;
        if (f <= _shown) return;
        Volatile.Write(ref _want, f);
        int slot = -1;
        for (int i = 0; i < Slots; i++) if (Volatile.Read(ref SlotFrame[i]) == f) { slot = i; break; }
        if (slot < 0) { _missed++; return; } // 展開が間に合っていない: 前のコマのまま (時計は進めるので音とはずれない)
        _tex.LoadRawTextureData((IntPtr)SlotPin[slot].AddrOfPinnedObject(), _w * _h * 3);
        _tex.Apply(false);
        Volatile.Write(ref _shown, f);
        Volatile.Write(ref SlotFrame[slot], -1);
        if (!_root.activeSelf) _root.SetActive(true);
    }

    // 絵の明るさ (0 = 真っ暗)
    internal static void SetLight(float k)
    {
        k = FxMath.Clamp01(k);
        if (!_on || k == _lit || !_sr) return;
        _lit = k;
        _sr.color = FxMath.Rgba(k, k, k, 1f);
    }

    private static void Build(GameObject board, int order, float sw, float sh)
    {
        _root = board;
        _tex = new Texture2D(_w, _h, TextureFormat.RGB24, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        // 全画面の板は四角のまま (既定だと絵の画素から輪郭の網を作り、主スレッドが止まる)
        _sprite = Sprite.Create(_tex, new Rect(0, 0, _w, _h), FxMath.V2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        var sr = _sr = _root.AddComponent<SpriteRenderer>();
        _lit = 1f;
        sr.sprite = _sprite;
        sr.sortingOrder = order;
        float k = FxMath.Max(sw / (_w / 100f), sh / (_h / 100f)); // 16:9 の絵で画面を覆う (はみ出しは切れる)
        _root.transform.localScale = FxMath.V3(k, k, 1f);
        _root.SetActive(false); // 1 コマ目が出来るまで出さない
    }

    private static bool Open(string res)
    {
        _stream = typeof(RiteCut).Assembly.GetManifestResourceStream(res);
        if (_stream == null) { Plugin.Logger.LogWarning($"[RiteCut] no data {res}"); return false; }
        if (_stream is UnmanagedMemoryStream ums) _data = ums.PositionPointer;
        else
        {
            _copy = new byte[_stream.Length];
            for (int n = 0; n < _copy.Length;)
            {
                int r = _stream.Read(_copy, n, _copy.Length - n);
                if (r <= 0) { Close(); return false; }
                n += r;
            }
            _copyPin = GCHandle.Alloc(_copy, GCHandleType.Pinned);
            _data = (byte*)_copyPin.AddrOfPinnedObject();
        }
        if (*(uint*)_data != 0x5250524Du || *(uint*)(_data + 4) != 1) { Close(); return false; }
        var h = (ushort*)(_data + 8);
        _w = h[0]; _h = h[1]; _n = h[2]; _fps = h[3];
        for (int i = 0; i < 6; i++) Lamp[i] = ((ushort*)(_data + 16))[i] / 65535f;
        _blob = Head + (long)_n * Rec * 4;
        if (_n > 0 && _fps > 0) return true;
        Close();
        return false;
    }

    private static void Close()
    {
        _data = null;
        _stream?.Dispose();
        _stream = null;
        if (_copyPin.IsAllocated) _copyPin.Free();
        _copy = null;
    }

    private static void Free()
    {
        for (int i = 0; i < Slots; i++)
        {
            if (SlotPin[i].IsAllocated) SlotPin[i].Free();
            SlotBuf[i] = null;
        }
    }

    private static void SetColor(int colorId)
    {
        var pc = Palette.PlayerColors;
        Color32 c = pc[colorId >= 0 && colorId < pc.Length ? colorId : 0];
        Body[0] = Lin(c.r); Body[1] = Lin(c.g); Body[2] = Lin(c.b);
    }

    private static float Lin(byte v)
    {
        float c = v / 255f;
        return c <= 0.04045f ? c / 12.92f : FxMath.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    private static uint U(int f, int k) => ((uint*)(_data + Head))[f * Rec + k];

    private static void Work()
    {
        try
        {
            while (!_stop)
            {
                int want = Volatile.Read(ref _want), shown = Volatile.Read(ref _shown);
                if (_claim < want) _claim = want; // 遅れたら見せる所まで飛ばす
                int slot = -1;
                for (int i = 0; i < Slots && _claim < _n; i++)
                {
                    int s = Volatile.Read(ref SlotFrame[i]);
                    if (s < 0 || s < shown) { slot = i; break; }
                }
                if (slot < 0) { Thread.Sleep(2); continue; }
                int f = _claim++;
                Volatile.Write(ref SlotFrame[slot], -1);
                if (Decode(f, (byte*)SlotPin[slot].AddrOfPinnedObject())) Volatile.Write(ref SlotFrame[slot], f);
            }
        }
        catch (Exception e) { Plugin.Logger.LogError($"[RiteCut] worker: {e}"); }
        finally { _busy = false; }
    }

    // C++ の部品へ渡す形 (時戻しの演出と同じ)
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameArgs
    {
        public byte* Base; public int BaseLen;
        public byte* Weight; public int WeightLen;
        public int CropX, CropY;
        public fixed float Body[3]; public fixed float Shadow[3];
        public fixed float Body2[3]; public fixed float Shadow2[3];
        public float Gx0, Gy0, Gsx, Gsy;
        public float Gwx, Gwy, Gw0, Gpos, Gsoft;
        public int Negate;
        public byte* Out; public int OutCap;
        public int W, H, Ok;
    }

    private static bool Decode(int f, byte* dst)
    {
        byte* blob = _data + _blob;
        var a = new FrameArgs { Base = blob + U(f, 0), BaseLen = (int)U(f, 1), Out = dst, OutCap = _w * _h * 4 };
        if (U(f, 3) > 0)
        {
            a.Weight = blob + U(f, 2);
            a.WeightLen = (int)U(f, 3);
            a.CropX = (int)U(f, 4);
            a.CropY = (int)U(f, 5);
        }
        for (int i = 0; i < 3; i++)
        {
            a.Body[i] = a.Body2[i] = Body[i] * Lamp[i];
            a.Shadow[i] = a.Shadow2[i] = Body[i] * Lamp[3 + i];
        }
        MrpNative.CineFrame(&a);
        return a.Ok != 0;
    }
}
