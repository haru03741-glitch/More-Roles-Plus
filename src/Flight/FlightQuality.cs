using System;
using System.Diagnostics;
using System.Globalization;
using BepInEx.Configuration;
using MoreRolesPlus.Boot;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の画質 (端末ごと)。変えてよいのは見た目だけ: 描く解像度・縁のぎざぎざの消し方・粒の数・崩れたビルの塊の細かさ
// (塊の動きはもともと端末ごと)・ひびの細かさ・船の外の街。当たり・潰れ・ひびの場所・同期は全端末で同じにする
// (席が PC・化物の人がスマホでも同じ傷が出るように)。
// 「自動」は、端末の性能から始めの段を決め、遊んでいる間の 1 コマの時間を見て段を上げ下げする。落ち着いた段は次の戦いのために控える。
// 重さのほとんどは画素の数で決まるので、段はまず解像度と縁の処理を動かす。CPU が詰まっている時は粒と塊の側だけを下げる。
// どの段でも、縁の処理は切らず、描く縦の画素は MinHeight を割らない (遠くの窓明かりがちらつき、船の輪郭が崩れるため)
internal static class FlightQuality
{
    internal const int Levels = 5;
    private const int MinHeight = 540;
    // スマホの本編は画面より粗い絵 (縦 480 など) で描かれるので、540 で止めると段を下げても 1 画素も減らない
    private const int MinHeightPhone = 384;

    // 船の外の街は小さく描いて広げるので、小さい段ほど縁の処理を強くする (広げた時に縁がのこぎりの歯に見えないように)
    private readonly record struct Step(float Scale, int Msaa, float Fx, bool Detail, bool Far, float Outer, bool OuterHalf, int OuterMsaa);

    private static readonly Step[] Pc =
    {
        new(0.50f, 1, 0.35f, false, false, 0.34f, true, 4),
        new(0.65f, 1, 0.50f, false, false, 0.40f, true, 4),
        new(0.80f, 2, 0.75f, true, true, 0.48f, false, 2),
        new(1.00f, 2, 1.00f, true, true, 0.60f, false, 2),
        new(1.00f, 4, 1.00f, true, true, 0.75f, false, 2),
    };

    // スマホ: 画面が細かく小さいので、同じ見え方でも低い倍率で足りる
    private static readonly Step[] Phone =
    {
        new(0.50f, 1, 0.30f, false, false, 0.26f, true, 4),
        new(0.65f, 1, 0.42f, false, false, 0.30f, true, 4),
        new(0.80f, 1, 0.55f, false, false, 0.34f, true, 4),
        new(0.90f, 2, 0.75f, true, false, 0.42f, true, 2),
        new(1.00f, 2, 1.00f, true, true, 0.50f, false, 2),
    };

    private static Step[] Table => OperatingSystem.IsAndroid() ? Phone : Pc;

    // ---- 設定 (0 = 自動 / おまかせ) ----
    private static ConfigEntry<int> _level, _target, _res, _edge, _fx, _detail, _outer;
    private static ConfigEntry<string> _learned;
    internal static ConfigEntry<bool> MotionBlur { get; private set; }
    internal static ConfigEntry<int> MonsterView { get; private set; } // 化物の見え方 (最後に選んだ物を覚える)

    private static readonly float[] ResK = { 0f, 0.5f, 0.65f, 0.8f, 1f };
    private static readonly int[] EdgeK = { 0, 1, 2, 4 };
    private static readonly float[] FxPick = { 0f, 0.35f, 0.7f, 1f };
    private static readonly int[] TargetFps = { 60, 30 };

    internal static void Bind(ConfigFile cfg)
    {
        _level = cfg.Bind("Client", "FlightQuality", 0, "3D の戦いの画質 (0 自動 / 1 とても低い / 2 低い / 3 普通 / 4 高い / 5 とても高い)");
        _target = cfg.Bind("Client", "FlightTargetFps", 0, "自動の画質が目指すなめらかさ (0 = 60fps / 1 = 30fps)");
        _res = cfg.Bind("Client", "FlightResolution", 0, "3D の戦いを描く解像度 (0 おまかせ / 1 = 50% / 2 = 65% / 3 = 80% / 4 = 100%)");
        _edge = cfg.Bind("Client", "FlightEdge", 0, "3D の戦いの輪郭のなめらかさ (0 おまかせ / 1 軽い / 2 = 2 倍 / 3 = 4 倍)");
        _fx = cfg.Bind("Client", "FlightParticles", 0, "3D の戦いの火花と破片の量 (0 おまかせ / 1 少なめ / 2 普通 / 3 多め)");
        _detail = cfg.Bind("Client", "FlightDetail", 0, "3D の戦いのひびと傷の細かさ (0 おまかせ / 1 省く / 2 細かい)");
        _outer = cfg.Bind("Client", "FlightOuterCity", 0, "船の外に見える街 (0 おまかせ / 1 なし / 2 粗い / 3 細かい)");
        MotionBlur = cfg.Bind("Client", "FlightMotionBlur", true, "3D の映像で速い動きをぼかす");
        MonsterView = cfg.Bind("Client", "FlightMonsterView", 0, "3D の戦いで化物になった時の見え方 (0 肩越し / 1 化物の目)");
        _learned = cfg.Bind("Client", "FlightAutoLevel", "", "自動の画質が前の戦いで落ち着いた段 (自動で書き換わる)");
    }

    // ---- 今の値 ----
    internal static float Override = -1f; // 確かめ用 (bridge の flight quality <倍率>)
    private static int _auto = -1, _autoCpu = -1;

    private static int Pick(ConfigEntry<int> e, int n) => Math.Clamp(e?.Value ?? 0, 0, n - 1);

    internal static bool Auto => Pick(_level, Levels + 1) == 0;
    internal static int Level { get { int v = Pick(_level, Levels + 1); if (v > 0) return v - 1; Start(); return _auto; } }
    private static int CpuLevel { get { int v = Pick(_level, Levels + 1); if (v > 0) return v - 1; Start(); return Math.Min(_auto, _autoCpu); } }
    private static Step Now => Table[Level];

    internal static float FxScale => Override > 0f ? Math.Min(Override, 1f) : Pick(_fx, FxPick.Length) is > 0 and var i ? FxPick[i] : Table[CpuLevel].Fx;

    // シェーダの細かさ (1 = ひびの枝・同心のひび・潰れのしわの傾きまで描く・0 = 省く)
    internal static float Detail => Pick(_detail, 3) switch { 1 => 0f, 2 => 1f, _ => Now.Detail ? 1f : 0f };

    // 街と船のシェーダを軽い物にするか (スマホの下の 2 段)
    internal static bool Lite => OperatingSystem.IsAndroid() && Level <= 1;

    // 街の小物 (街灯・木・ベンチ) を遠くまで出すか
    internal static bool FarProps => Now.Far;

    // 3D を描く解像度の倍率。自分で選んだ時も自動の時も、縦の画素が MinHeight を割る所までは下げない
    internal static float SceneScale(int screenHeight)
    {
        int i = Pick(_res, ResK.Length);
        float k = i > 0 ? ResK[i] : Now.Scale;
        return Math.Clamp(Math.Max(k, (OperatingSystem.IsAndroid() ? MinHeightPhone : MinHeight) / (float)Math.Max(screenHeight, 1)), 0.25f, 1f);
    }

    internal static int Msaa => Pick(_edge, EdgeK.Length) is > 0 and var i ? EdgeK[i] : Now.Msaa;

    internal static bool OuterOn => Pick(_outer, 4) != 1;
    internal static float OuterScale => Pick(_outer, 4) switch { 2 => Table[0].Outer, 3 => Table[Levels - 1].Outer, _ => Now.Outer };
    internal static bool OuterHalfRate => Pick(_outer, 4) switch { 2 => true, 3 => false, _ => Now.OuterHalf };
    internal static int OuterMsaa => Pick(_outer, 4) switch { 2 => Table[0].OuterMsaa, 3 => Table[Levels - 1].OuterMsaa, _ => Now.OuterMsaa };

    // ---- 自動: 始めの段 ----
    private static string _sig;

    private static void Start()
    {
        if (_auto >= 0) return;
        _sig = Signature();
        var p = (_learned?.Value ?? "").Split('|');
        if (p.Length == 3 && p[2] == _sig && int.TryParse(p[0], out int a) && int.TryParse(p[1], out int c))
        {
            // 前の戦いで端末が熱などで一時的に遅かっただけかもしれないので、性能から見た段の 1 つ下より低くは始めない
            Guess(RamMb, VramMb, Environment.ProcessorCount, Screen.width * (long)Screen.height, OperatingSystem.IsAndroid(), out int g, out int gc);
            _auto = Math.Clamp(Math.Max(a, g - 1), 0, Levels - 1);
            _autoCpu = Math.Clamp(Math.Max(c, gc - 1), 0, Levels - 1);
            Plugin.Logger.LogInfo($"flight quality: start level {_auto + 1} cpu {_autoCpu + 1} (learned {a + 1}/{c + 1}, guess {g + 1}/{gc + 1})");
            return;
        }
        Guess(RamMb, VramMb, Environment.ProcessorCount, Screen.width * (long)Screen.height, OperatingSystem.IsAndroid(), out _auto, out _autoCpu);
        Plugin.Logger.LogInfo($"flight quality: start level {_auto + 1} cpu {_autoCpu + 1} (ram {RamMb}MB vram {VramMb}MB cores {Environment.ProcessorCount} screen {Screen.width}x{Screen.height})");
    }

    // スマホ版の本編には、搭載メモリと描画の部品を読む口が無い (呼ぶと例外になる)。メモリは OS の表から読み、描画の部品は種類だけを見る
#if ANDROID
    private static int _ram = -1;
    private static int RamMb
    {
        get
        {
            if (_ram < 0) _ram = (int)Report.ReportClient.AndroidMemTotalMb();
            if (_ram <= 0) _ram = 6000; // 読めない時は中くらいの端末と見る
            return _ram;
        }
    }
    private static int VramMb => 0;
    private static string GpuName => SystemInfo.graphicsDeviceType.ToString();
#else
    private static int RamMb => SystemInfo.systemMemorySize;
    private static int VramMb => SystemInfo.graphicsMemorySize;
    private static string GpuName => SystemInfo.graphicsDeviceName;
#endif

    // 端末と画面の大きさが変わったら、控えた段は使わない
    private static string Signature() =>
        string.Create(CultureInfo.InvariantCulture, $"{GpuName} {RamMb / 1024} {Screen.width}x{Screen.height}").Replace('|', ' ');

    // 始めの段は控えめに選ぶ (余裕があれば遊んでいる間に上がる。重い画面から始まるより、軽い画面から良くなる方が遊びを邪魔しない)
    internal static void Guess(int ramMb, int vramMb, int cores, long pixels, bool phone, out int gpu, out int cpu)
    {
        if (phone)
        {
            // スマホは描画の部品の速さを直接読めない。メモリの量が端末の格をよく表す
            gpu = ramMb < 3500 ? 0 : ramMb < 5500 ? 1 : 2;
            cpu = cores < 6 ? Math.Min(gpu, 1) : gpu;
            return;
        }
        gpu = vramMb >= 7000 ? 4 : vramMb >= 3500 ? 3 : vramMb >= 1500 ? 2 : 1;
        if (pixels > 3_000_000 && vramMb < 7000) gpu--;     // 1440p より大きい画面
        if (ramMb < 6000) gpu--;
        gpu = Math.Clamp(gpu, 0, Levels - 1);
        cpu = cores >= 12 ? 4 : cores >= 8 ? 3 : cores >= 4 ? 2 : 1;
    }

    // ---- 自動: 遊んでいる間の上げ下げ ----
    private const int Window = 90;         // 1 回の判定に使うコマの数
    private const double SkipMs = 150.0;   // これより長いコマは読み込みなどの一度きりの止まりなので数えない (続く時は本当に遅いので数える)
    private const double WindowMs = 4000.0; // コマが遅い端末では、数がそろうのを待たずにこの時間で判定する
    private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;
    private static long _last;
    private static double _sum, _mod;
    private static double _budget = 1000.0 / 60.0;
    private static int _n, _slow, _long, _good, _hold, _need = 14;
    private static bool _raised;
    // 下げても軽くならない時 (本編や別のソフトが重い・画面の更新が目標より遅い) の歯止め
    private static double _before;
    private static int _futile, _fromGpu, _fromCpu;
    private static int _stuck, _stuckFor = StuckFirst; // 止めておく残りの判定の数 (1 回 約 1.5 秒)・次に止める長さ
    private const int StuckFirst = 20;
    private static float _played;
    internal static int Changes;

    internal static void Enter()
    {
        _last = 0;
        _need = 14;
        _good = 0;
        _raised = false;
        _stuck = 0;
        _stuckFor = StuckFirst;
        _before = 0;
        _futile = 0;
        _played = 0f;
        Clear(1);
    }

    private static void Clear(int hold)
    {
        _sum = _mod = 0;
        _n = _slow = 0;
        _hold = hold * 45; // 切り替えた直後の作り直しの重さを数えない
        _budget = Budget;
    }

    private static double Budget
    {
        get
        {
            int fps = TargetFps[Pick(_target, TargetFps.Length)], cap = Application.targetFrameRate;
            if (cap > 0 && cap < fps) fps = cap;
            return 1000.0 / fps;
        }
    }

    // 毎フレーム 1 回 (3D の場面にいる間)。modMs = 前のコマでこの mod の処理に掛かった時間
    internal static void Tick(double modMs, bool film)
    {
        long now = Stopwatch.GetTimestamp();
        double ms = _last == 0 ? 0 : (now - _last) * MsPerTick;
        _last = now;
        if (!Auto || Lightweight.Capped) { if (_n > 0) Clear(1); return; } // 裏の窓は 30fps に落としているので測らない
        if (ms <= 0) return;
        if (ms <= SkipMs) _long = 0;
        else if (++_long < 4) return;
        _played += (float)(ms * 0.001);
        if (_hold > 0) { _hold -= Math.Max(1, (int)(ms / 16.0)); return; }
        _sum += ms;
        _mod += modMs;
        _n++;
        if (ms > _budget * 1.35) _slow++;
        if (_n < Window && (_sum < WindowMs || _n < 10)) return;
        double avg = _sum / _n, mod = _mod / _n, budget = _budget;
        int slow = _slow;
        int count = _n;
        Clear(0);
        Judge(avg, mod, slow / (float)count, budget, film);
    }

    private static string _seen = "-"; // 確かめ用: 最後の判定で見た値

    internal static void Judge(double avg, double mod, float slow, double budget, bool film)
    {
        _seen = string.Create(CultureInfo.InvariantCulture, $"{avg:0.0}/{budget:0.0}ms mod={mod:0.0} slow={slow:0.00}");
        if (avg > budget * 1.18 || slow > 0.3f)
        {
            _good = 0;
            if (_stuck > 0)
            {
                if (--_stuck == 0) { _before = 0; _futile = 0; }
                return;
            }
            if (_before > 0 && avg > _before * 0.94)
            {
                if (++_futile >= 2)
                {
                    // 2 回続けて下げても変わらない: 絵を粗くする意味が無いので、下げる前へ戻してしばらく動かさない。
                    // 戦いの途中で重さが増えた時もここへ来るので、永久には止めず、間を延ばしながら試し直す
                    _stuck = _stuckFor;
                    _stuckFor = Math.Min(_stuckFor * 3, 180);
                    Set(_fromGpu, _fromCpu);
                    return;
                }
            }
            else { _futile = 0; _fromGpu = _auto; _fromCpu = _autoCpu; }
            _before = avg;
            // 上げた直後に重くなった: 元に戻し、次に試すまでを倍に延ばす (同じ 2 つの段を行き来しない)
            if (_raised) { _raised = false; _need = Math.Min(_need * 3, 400); }
            // mod の処理が 1 コマの半分を超えているなら、画素を減らしても軽くならない。粒と塊の側を下げる
            bool cpu = mod > budget * 0.5 && mod > avg - mod;
            int by = avg > budget * 1.8 ? 2 : 1;
            if (cpu && _autoCpu > 0) Set(_auto, Math.Min(_auto, _autoCpu) - by);
            else if (_auto > 0) Set(_auto - by, _autoCpu);
            return;
        }
        _before = 0;
        _futile = 0;
        if (_stuck > 0) _stuck--;
        if (_stuck > 0 || avg > budget * 1.06 || slow > 0.04f) { _good = 0; return; }
        _good++;
        if (_raised && _good >= 4) _raised = false;
        // 映像の途中で絵の細かさを上げない (目に付く)。下げるのは止まりより良いので映像の間も行う
        if (_good < _need || film) return;
        _good = 0;
        if (_autoCpu < Math.Min(_auto, Levels - 1) && mod < budget * 0.25) { _raised = true; Set(_auto, _autoCpu + 1); }
        else if (_auto < Top) { _raised = true; Set(_auto + 1, _autoCpu); }
    }

    // 自動で上がる上限。スマホは熱で遅くなるので一番上へは自動で上げない
    private static int Top => OperatingSystem.IsAndroid() ? Levels - 2 : Levels - 1;

    private static void Set(int gpu, int cpu)
    {
        gpu = Math.Clamp(gpu, 0, Levels - 1);
        cpu = Math.Clamp(cpu, 0, Levels - 1);
        if (gpu == _auto && cpu == _autoCpu) return;
        bool scene = gpu != _auto;
        Plugin.Logger.LogInfo($"flight quality: auto {_auto + 1}/{_autoCpu + 1} -> {gpu + 1}/{cpu + 1}");
        _auto = gpu;
        _autoCpu = cpu;
        Changes++;
        Clear(1);
        Push(scene);
    }

    internal static void Exit()
    {
        // 短い戦いでは落ち着いていないので控えない
        if (_learned == null || !Auto || _auto < 0 || _played < 30f) return;
        string v = $"{(_raised ? Math.Max(_auto - 1, 0) : _auto)}|{_autoCpu}|{_sig}";
        if (_learned.Value != v) _learned.Value = v;
    }

    // ---- 設定を変えた時 ----
    private static void Push(bool scene)
    {
        if (Arena.Active)
        {
            Arena.ApplyQuality();
            if (scene) FlightPost.Resize();
        }
        else FlightCity.PickShader(); // 船の外の街だけを描いている間
        CityLens.Resize();
    }

    internal static void Changed()
    {
        FlightView.Changed();
        Push(true);
    }

    private static void Next(ConfigEntry<int> e, int n) { e.Value = (Pick(e, n) + 1) % n; Changed(); }
    private static string T(string key) => new Text("FlightQuality." + key).ToString();
    private static string LevelName(int i) => T(i switch { 0 => "VeryLow", 1 => "Low", 2 => "Normal", 3 => "High", _ => "VeryHigh" });

    internal static int LevelIndex => Pick(_level, Levels + 1); // 0 = 自動
    internal static void SetLevel(int v) { _level.Value = Math.Clamp(v, 0, Levels); Changed(); }
    internal static string LevelLabel() => Auto ? new Text("FlightQuality.AutoNow").With("level", LevelName(Level)).ToString() : LevelName(Level);
    internal static void NextTarget() => Next(_target, TargetFps.Length);
    internal static string TargetLabel() => TargetFps[Pick(_target, TargetFps.Length)] + "fps";
    internal static void NextRes() => Next(_res, ResK.Length);
    internal static string ResLabel() => Pick(_res, ResK.Length) is > 0 and var i ? (int)Math.Round(ResK[i] * 100f) + "%" : T("Follow");
    internal static void NextEdge() => Next(_edge, EdgeK.Length);
    internal static string EdgeLabel() => Pick(_edge, EdgeK.Length) switch { 1 => T("Low"), 2 => T("Normal"), 3 => T("High"), _ => T("Follow") };
    internal static void NextFx() => Next(_fx, FxPick.Length);
    internal static string FxLabel() => T(Pick(_fx, FxPick.Length) switch { 1 => "Low", 2 => "Normal", 3 => "High", _ => "Follow" });
    internal static void NextDetail() => Next(_detail, 3);
    internal static string DetailLabel() => T(Pick(_detail, 3) switch { 1 => "Low", 2 => "High", _ => "Follow" });
    internal static void NextOuter() => Next(_outer, 4);
    internal static string OuterLabel() => T(Pick(_outer, 4) switch { 1 => "None", 2 => "Low", 3 => "High", _ => "Follow" });

    // 確かめ用 (bridge): 段を直接選ぶ (0 = 自動)・自動の段を置く・今の値
    internal static void DebugLevel(int v) => SetLevel(v);
    internal static void DebugAuto(int gpu, int cpu) { Start(); _level.Value = 0; Set(gpu - 1, cpu - 1); }
    internal static string Stat() => string.Create(CultureInfo.InvariantCulture,
        $"level={(Auto ? "auto" : "set")}:{Level + 1}/{CpuLevel + 1} scale={SceneScale(Screen.height):0.00} msaa={Msaa} fx={FxScale:0.00} detail={Detail:0} outer={(OuterOn ? OuterScale : 0f):0.00} good={_good}/{_need} changes={Changes} played={_played:0} stuck={_stuck} seen={_seen} learned={_learned?.Value}");
}
