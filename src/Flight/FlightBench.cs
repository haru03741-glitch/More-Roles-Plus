using System;
using System.Diagnostics;
using System.Globalization;
using BepInEx.Configuration;
using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace MoreRolesPlus.Flight;

// 端末の速さの測定。メニューにいる間 (起動した時の映像の裏でも) に、画面に出さない小さな絵を描いて測り、結果を控える。
// ほかの仕事に邪魔されると遅い方へだけずれるので、起動 Runs 回分までの速い方を残す。
// 3D の画質の始めの段をここから決める (FlightQuality)。端末か画面の大きさが変わったら測り直す。
// 1 回に止めるのは長くて 1 コマの半分ほどで、間を空けて少しずつ進める。部屋へ入ったら中断し、次にメニューへ戻った時に続ける
internal static class FlightBench
{
    private const int W = 512, H = 288, Every = 6, Shots = 7, MinPasses = 8, MaxPasses = 128, Warm = 3;
    private const double AimMs = 11.0;     // 1 回に描く量の目安
    private const float Settle = 2.5f;     // メニューが落ち着くまで
    private const float MinUs = 0.5f, MaxUs = 20000f; // この外の値は測り損ね
    private const int Runs = 3;
    private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

    private static ConfigEntry<string> _saved;
    private static bool _done, _looked;
    private static int _frame, _step, _many, _few, _warm, _tries, _runs;
    private static float _idle;
    private static double _t1, _t2, _cpu;
    private static RenderTexture _a, _b;
    private static Material _ma, _mb;
    private static CommandBuffer _cb1, _cb2;
    private static Texture2D _px;
    private static float[] _work;

    internal static void Bind(ConfigFile cfg) =>
        _saved = cfg.Bind("Client", "FlightBench", "", "端末の速さを測った結果 (自動で書き換わる。空にすると測り直す)");

    // gpu = 512x288 を 1 回塗る時間 (マイクロ秒)・cpu = 決まった計算に掛かる時間 (マイクロ秒)
    internal static bool Read(string sig, out float gpu, out float cpu)
    {
        gpu = cpu = 0f;
        _runs = 0;
        var p = (_saved?.Value ?? "").Split('|');
        return p.Length == 4 && p[2] == sig && int.TryParse(p[3], out _runs)
            && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out gpu) && gpu > MinUs && gpu < MaxUs
            && float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out cpu) && cpu > 0f;
    }

    internal static void Tick()
    {
        if (_done || ++_frame % (_idle == 0f ? Every * 10 : Every) != 0) return;
        if (!MrpBundle.FlightReady || !Preload.Idle || !Menu.MenuSkin.InMenu()) { _idle = 0f; return; }
        if (_idle == 0f) { _idle = Time.realtimeSinceStartup; return; }
        if (Time.realtimeSinceStartup - _idle < Settle) return;
        try
        {
            if (!_looked)
            {
                _looked = true;
                if (Read(FlightQuality.Signature(), out _, out _) && _runs >= Runs) { _done = true; return; }
            }
            Step();
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"flight bench: {e.Message}");
            _done = true;
            Close();
        }
    }

    private static void Step()
    {
        if (!_a) { Open(); return; }
        if (_step == 0)
        {
            // 描く量を決める (目安の時間になるまで倍にしていく)。始めの数回は描画の準備で遅いので捨て、
            // たまたま遅かった 1 回で決めないように 2 回の速い方で見る
            double t = Math.Min(Draw(_cb2), Draw(_cb2));
            if (_warm++ < Warm) return;
            if (t * 2.0 < AimMs && _many < MaxPasses) { _many *= 2; Record(ref _cb2, _many); return; }
            _few = _many / 4;
            Record(ref _cb1, _few);
            Draw(_cb1);
            _t1 = _t2 = _cpu = double.MaxValue;
            _step = 1;
            return;
        }
        int n = _step++ - 1;
        if (n < Shots * 2)
        {
            // 量を変えて測り、差を取る (描き始めと読み戻しに掛かる時間を消す)
            if (n % 2 == 0) _t1 = Math.Min(_t1, Draw(_cb1));
            else _t2 = Math.Min(_t2, Draw(_cb2));
            return;
        }
        if (n < Shots * 3) { _cpu = Math.Min(_cpu, Compute()); return; }
        double gpu = (_t2 - _t1) / (_many - _few) * 1000.0;
        if (!(gpu > MinUs && gpu < MaxUs))
        {
            // 裏の仕事に邪魔されて測れなかった: やり直し、続くなら控えずに終える (次の起動でまた測る)
            Plugin.Logger.LogWarning($"flight bench: unusable ({_few}={_t1:0.00}ms {_many}={_t2:0.00}ms)");
            Close();
            _done = ++_tries >= 3;
            return;
        }
        double cpu = _cpu * 1000.0;
        Plugin.Logger.LogInfo($"flight bench: gpu {gpu:0.0} cpu {cpu:0} ({_few}={_t1:0.00}ms {_many}={_t2:0.00}ms)");
        string sig = FlightQuality.Signature();
        if (Read(sig, out float g0, out float c0)) { gpu = Math.Min(gpu, g0); cpu = Math.Min(cpu, c0); }
        _saved.Value = string.Create(CultureInfo.InvariantCulture, $"{gpu:0.0}|{cpu:0}|{sig}|{_runs + 1}");
        _done = true;
        Close();
        FlightQuality.Measured();
    }

    private static void Open()
    {
        var fmt = FlightPost.PickSceneFormat();
        _a = FlightPost.MakeRt("MrpBenchA", W, H, fmt, GraphicsFormat.None, 1);
        _b = FlightPost.MakeRt("MrpBenchB", W, H, fmt, GraphicsFormat.None, 1);
        if (!_a || !_b) throw new InvalidOperationException("no render target");
        _ma = Mat(_a);
        _mb = Mat(_b);
        _px = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        _many = MinPasses;
        _step = _warm = 0;
        Record(ref _cb2, _many);
    }

    // 3D の戦いの光の筋を集める計算 (絵を 20 回読む) を使う
    private static Material Mat(Texture src)
    {
        var m = new Material(MrpBundle.FlightMaterials[10]) { hideFlags = HideFlags.HideAndDontSave };
        m.SetTexture("_MainTex", src);
        m.SetVector("_Post2", new Vector4(0.5f, 0.5f, 1f, 0f));
        m.SetVector("_Post3", new Vector4(0.5f, 0.5f, W / (float)H, 0.95f));
        return m;
    }

    // 前に描いた絵を読んで次を描くので、重なった分を描画の部品が省けない
    private static void Record(ref CommandBuffer cb, int passes)
    {
        cb?.Release();
        cb = new CommandBuffer { name = "MrpBench" };
        for (int i = 0; i < passes; i++) FlightPost.Draw(cb, i % 2 == 0 ? _b : _a, i % 2 == 0 ? _ma : _mb, 3);
    }

    // 描いて、描き終わるのを待つ (1 画素の読み戻し)
    private static double Draw(CommandBuffer cb)
    {
        long t = Stopwatch.GetTimestamp();
        Graphics.ExecuteCommandBuffer(cb);
        var prev = RenderTexture.active;
        RenderTexture.active = _a;
        _px.ReadPixels(new Rect(0f, 0f, 1f, 1f), 0, 0, false);
        RenderTexture.active = prev;
        return (Stopwatch.GetTimestamp() - t) * MsPerTick;
    }

    private static double Compute()
    {
        _work ??= new float[4096];
        long t = Stopwatch.GetTimestamp();
        float s = 0f;
        for (int k = 0; k < 40; k++)
            for (int i = 1; i < _work.Length; i++)
            {
                float v = _work[i] * 0.7f + _work[i - 1] * 0.3f + (i & 7) * 0.01f;
                _work[i] = v > 4f ? v - 4f : v;
                s += v;
            }
        _work[0] = s * 1e-9f;
        return (Stopwatch.GetTimestamp() - t) * MsPerTick;
    }

    private static void Close()
    {
        _cb1?.Release();
        _cb2?.Release();
        _cb1 = _cb2 = null;
        foreach (var rt in new[] { _a, _b }) if (rt) { rt.Release(); UnityEngine.Object.Destroy(rt); }
        foreach (UnityEngine.Object o in new UnityEngine.Object[] { _ma, _mb, _px }) if (o) UnityEngine.Object.Destroy(o);
        _a = _b = null;
        _ma = _mb = null;
        _px = null;
        _work = null;
    }

    // 確かめ用 (bridge): もう 1 回測る・今の値
    internal static void Redo() { if (_done) { _looked = true; _done = false; _tries = 0; } }
    internal static string Stat() => $"bench={_saved?.Value} done={_done} step={_step}";
}
