using System;
using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace MoreRolesPlus.Flight;

// 3D の画面の録画と逆再生 (時戻しのいる試合で 3D にいる間だけ)。
// 弾・煙・崩れる棟を 1 つずつ控えて逆へ動かす代わりに、仕上げの済んだ絵を小さい RenderTexture へ一定の間隔で録っておき、
// 時が戻る間はそれを新しい順に全画面へ出す。見えていた物がそのまま逆へ流れ、場面の中身がどう変わっても直さなくてよい。
// GPU の中だけで写す (読み戻さない)。絵の輪は使った分だけ作り、3D の戦いが終わったら放す
internal static class BattleReplay
{
    private const int MaxFrames = 200;
    private static readonly RenderTexture[] Rt = new RenderTexture[MaxFrames];
    private static readonly long[] Ms = new long[MaxFrames];
    private static int _head, _count, _cap, _w, _h, _shown = -1;
    private static long _next, _step;
    private static GameObject _go;
    private static Camera _cam;
    private static UnityEngine.Rendering.CommandBuffer _cb;
    private static Material _mat;
    private static bool _on;
    internal static int Taken, Played; // 確認用

    private static readonly int _mainId = Shader.PropertyToID("_MainTex");

    // 毎フレーム (3D が動いている間・FlightPost が絵を仕上げる前)
    internal static void Tick()
    {
        FlightPost.CaptureDone();
        if (!Battle.Active || !Roles.TimeRewind.On || Roles.TimeRewind.Playing) return;
        long now = Environment.TickCount64;
        if (now < _next) return;
        if (_cap == 0) Size();
        _next = now + _step;
        var rt = Rt[_head];
        if (!rt)
        {
            rt = Rt[_head] = FlightPost.MakeRt("MrpFlightReplay" + _head, _w, _h, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.None, 1);
            if (!rt) { _next = now + 5000; return; }
        }
        if (!FlightPost.Capture(rt)) return;
        Ms[_head] = now;
        _head = (_head + 1) % _cap;
        if (_count < _cap) _count++;
        Taken++;
    }

    private static void Size()
    {
        // 戻せる秒数 + 発動の演出の間 (約 5 秒) を覚える
        float sec = Math.Max(Roles.Crew.Rewinder.MinSeconds, (float)Roles.Crew.Rewinder.Seconds) + 6f;
        _step = Math.Max(OperatingSystem.IsAndroid() ? 150 : 100, (long)(sec * 1000f / MaxFrames) + 1);
        _cap = Math.Clamp((int)(sec * 1000f / _step) + 1, 8, MaxFrames);
        _h = OperatingSystem.IsAndroid() ? 180 : 288;
        _w = Math.Clamp(_h * Math.Max(Screen.width, 16) / Math.Max(Screen.height, 16), 16, 1024);
    }

    internal static void Start()
    {
        FlightPost.CaptureDone(); // 直前に録った絵へ、逆再生の画面を重ね描きしない
        if (_on || _count == 0) return;
        if (!_go)
        {
            _mat = FlightPost.NewView();
            if (!_mat) return;
            _go = new GameObject("MrpFlightReplay") { layer = Arena.Layer };
            _cam = _go.AddComponent<Camera>();
            _cam.cullingMask = 0;
            _cam.clearFlags = CameraClearFlags.Nothing;
            _cam.useOcclusionCulling = false;
            _cb = FlightPost.ViewBuffer(_mat);
            _cam.AddCommandBuffer(UnityEngine.Rendering.CameraEvent.AfterEverything, _cb);
        }
        _cam.depth = FlightPost.OutDepth + 0.2f;
        _on = true;
        _shown = -1;
        Played = 0;
        Show(long.MaxValue);
    }

    // 時刻 ms に一番近い、それより前の絵
    internal static void Show(long ms)
    {
        if (!_on) return;
        int pick = -1;
        for (int k = 1; k <= _count; k++)
        {
            int i = (_head - k + _cap) % _cap;
            pick = i;
            if (Ms[i] <= ms) break;
        }
        if (pick < 0 || pick == _shown || !Rt[pick]) return;
        _shown = pick;
        Played++;
        _mat.SetTexture(_mainId, Rt[pick]);
        if (!_cam.enabled) _cam.enabled = true;
    }

    internal static void Stop()
    {
        if (!_on) return;
        _on = false;
        if (_cam) _cam.enabled = false;
        _count = _head = 0; // 戻した所より後の絵は無かったことになる
        _next = 0;
    }

    internal static void Clear()
    {
        FlightPost.CaptureDone(); // 描き先に使っている絵を放す前に外す
        _count = _head = _cap = 0;
        _next = 0;
        _on = false;
        _shown = -1;
        for (int i = 0; i < MaxFrames; i++)
        {
            if (Rt[i]) { Rt[i].Release(); UnityEngine.Object.Destroy(Rt[i]); }
            Rt[i] = null;
        }
        if (_go)
        {
            _cam.enabled = false;
            _cam.RemoveCommandBuffer(UnityEngine.Rendering.CameraEvent.AfterEverything, _cb);
            UnityEngine.Object.Destroy(_go);
        }
        _go = null;
        _cam = null;
        _cb?.Release();
        _cb = null;
        if (_mat) UnityEngine.Object.Destroy(_mat);
        _mat = null;
    }

    internal static string Stat() => $"replay={_count}/{_cap} {_w}x{_h} step={_step} taken={Taken} played={Played}";
}
