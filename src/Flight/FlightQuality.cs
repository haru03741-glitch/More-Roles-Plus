using System;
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
    // スマホの本編は画面より粗い絵 (縦 480 など) で描かれるので、同じ値で止めると段を下げても画素が減らない
    // (段ごとに違う下限にして、どの段でも下げれば軽くなるようにする)
    private static readonly int[] MinHeightPhone = { 312, 348, 384, 432, 480 };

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

    // 自動で選ぶ上限。スマホは熱で遅くなるので一番上へは自動で上げない
    private static readonly int Top = OperatingSystem.IsAndroid() ? Levels - 2 : Levels - 1;
    private const int TableVersion = 2; // 段の中身を変えたら上げる (控えた段と測定を使わない)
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
        FlightBench.Bind(cfg);
        _learned = cfg.Bind("Client", "FlightAutoLevel", "", "自動の画質が前の戦いで落ち着いた段 (自動で書き換わる)");
    }

    // ---- 今の値 ----
    internal static float Override = -1f; // 確かめ用 (bridge の flight quality <倍率>)

    private static int Pick(ConfigEntry<int> e, int n) => Math.Clamp(e?.Value ?? 0, 0, n - 1);

    internal static bool Auto => Pick(_level, Levels + 1) == 0;
    internal static int Level { get { int v = Pick(_level, Levels + 1); if (v > 0) return v - 1; return Cur.Gpu; } }
    private static int CpuLevel { get { int v = Pick(_level, Levels + 1); if (v > 0) return v - 1; var t = Cur; return Math.Min(t.Gpu, t.Cpu); } }
    private static Step Now => Table[Level];

    internal static float FxScale => Override > 0f ? Math.Min(Override, 1f) : Pick(_fx, FxPick.Length) is > 0 and var i ? FxPick[i] : Table[CpuLevel].Fx;

    // シェーダの細かさ (1 = ひびの枝・同心のひび・潰れのしわの傾きまで描く・0 = 省く)
    internal static float Detail => Pick(_detail, 3) switch { 1 => 0f, 2 => 1f, _ => Now.Detail ? 1f : 0f };

    // 街と船のシェーダを軽い物にするか (スマホの下の 2 段)
    internal static bool Lite => OperatingSystem.IsAndroid() && Level <= 1;

    // 街の小物 (街灯・木・ベンチ) を遠くまで出すか
    internal static bool FarProps => Now.Far;

    // 3D を描く解像度の倍率。自分で選んだ時も自動の時も、縦の画素が MinHeight を割る所までは下げない
    internal static float SceneScale(int screenHeight) => SceneScale(Level, screenHeight);

    private static float SceneScale(int level, int screenHeight)
    {
        int i = Pick(_res, ResK.Length);
        float k = i > 0 ? ResK[i] : Table[level].Scale;
        return Math.Clamp(Math.Max(k, (OperatingSystem.IsAndroid() ? MinHeightPhone[level] : MinHeight) / (float)Math.Max(screenHeight, 1)), 0.25f, 1f);
    }

    internal static int Msaa => Pick(_edge, EdgeK.Length) is > 0 and var i ? EdgeK[i] : Now.Msaa;

    internal static bool OuterOn => Pick(_outer, 4) != 1;
    internal static float OuterScale => Pick(_outer, 4) switch { 2 => Table[0].Outer, 3 => Table[Levels - 1].Outer, _ => Now.Outer };
    internal static bool OuterHalfRate => Pick(_outer, 4) switch { 2 => true, 3 => false, _ => Now.OuterHalf };
    internal static int OuterMsaa => Pick(_outer, 4) switch { 2 => Table[0].OuterMsaa, 3 => Table[Levels - 1].OuterMsaa, _ => Now.OuterMsaa };

    // ---- 自動: 始めの段 ----
    private static string _sig;

    // 測り終えた: まだ 3D の戦いに入っていなければ、始めの段を決め直す
    internal static void Measured()
    {
        if (_in3D || CityLens.On || Fight.Played > 0f || !Fight.Started) return;
        _fresh = true;
        Start();
    }
    private static bool _fresh;

    private static void Start()
    {
        if (Fight.Started && !_fresh) return;
        _fresh = false;
        _sig = Signature();
        long px = Screen.width * (long)Screen.height;
        string from = "guess";
        Guess(RamMb, VramMb, Environment.ProcessorCount, px, OperatingSystem.IsAndroid(), out int g, out int c);
        if (FlightBench.Read(_sig, out float gpuUs, out float cpuUs)) 
        {
            FromBench(gpuUs, cpuUs, out g, out c);
            // 画面の更新の上限に張り付いている間は余裕の量が見えない。測った速さで届かないと分かる段は、上げて試さない (試すたびに 2 秒ほどカクつく)
            Fight.Top = Math.Max(g, Fits(gpuUs, 1.0, OperatingSystem.IsAndroid() ? 1.0 : 1.3));
            from = "bench";
        }
        var p = (_learned?.Value ?? "").Split('|');
        if (p.Length == 3 && p[2] == _sig && int.TryParse(p[0], out int lg) && int.TryParse(p[1], out int lc))
        {
            // 前の戦いで端末が熱などで一時的に遅かっただけかもしれないので、性能から見た段の 1 つ下より低くは始めない
            g = Math.Max(lg, g - 1);
            c = Math.Max(lc, c - 1);
            from += $"+learned {lg + 1}/{lc + 1}";
        }
        Fight.Start(g, c);
        View.Start(Fight.Gpu, Fight.Cpu);
        Plugin.Logger.LogInfo($"flight quality: start level {Fight.Gpu + 1} cpu {Fight.Cpu + 1} ({from}, ram {RamMb}MB vram {VramMb}MB cores {Environment.ProcessorCount} screen {Screen.width}x{Screen.height})");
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
    internal static string Signature() =>
        string.Create(CultureInfo.InvariantCulture, $"{GpuName} {RamMb / 1024} {Screen.width}x{Screen.height} t{TableVersion}").Replace('|', ' ');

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
    // 3D の戦いと、船の中から見える街 (2D の画面の外の景色) は重さが違うので、別々に段を持つ
    private static readonly FlightTuner Fight = new("fight", Levels, Top, true, () => Budget, Push);
    private static readonly FlightTuner View = new("view", Levels, Top, false, () => Budget, Push);
    private static bool _in3D; // 3D の場面に入っている (入る途中も)
    private static FlightTuner Cur
    {
        get
        {
            Start();
            return _in3D || !CityLens.On ? Fight : View;
        }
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

    internal static void Enter()
    {
        Start();
        _in3D = true;
        Fight.Enter();
    }

    // 毎フレーム 1 回 (3D の場面にいる間)
    internal static void Tick(double modMs, bool film)
    {
        if (!Auto || Lightweight.Capped) { Fight.Pause(); return; } // 裏の窓は 30fps に落としているので測らない
        Fight.Tick(modMs, film);
    }

    // 船の中から街が見えている間、毎フレーム 1 回 (CityLens)
    internal static void TickView(bool seen)
    {
        if (!seen || !Auto || Lightweight.Capped) { View.Pause(); return; }
        View.Tick(Health.LastModMs, false);
    }

    internal static void EnterView() { Start(); View.Enter(); }

    // was = 3D の場面が始まっていた (入る途中で失敗した時は控えない)
    internal static void Exit(bool was)
    {
        if (!_in3D) return;
        _in3D = false;
        if (!was) return;
        // 短い戦いでは落ち着いていないので控えない
        if (_learned == null || !Auto || !Fight.Started || Fight.Played < 30f) return;
        string v = $"{(Fight.Raised ? Math.Max(Fight.Gpu - 1, 0) : Fight.Gpu)}|{Fight.Cpu}|{_sig}";
        if (_learned.Value != v) _learned.Value = v;
    }

    // ---- 設定を変えた時 ----
    private static void Push(bool scene)
    {
        if (_in3D)
        {
            if (!Arena.Active) return; // 入る途中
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

    // 端末の速さの測定から始めの段を決める。Step ごとの重さ (画素の数 × 1 画素の計算) を、測った速さで時間に直し、目標に収まる一番上の段を選ぶ
    // 係数は巣のまわりの街で測った重さに合わせた (PC = MX450・スマホ = Snapdragon 6 Gen 1): 段によらない分のミリ秒と、
    // Cost の 1 あたり・測定の 1 マイクロ秒あたりの重さ
    private static readonly double BenchBase = OperatingSystem.IsAndroid() ? 10.7 : 2.8, BenchUnit = (OperatingSystem.IsAndroid() ? 7.3 : 5.4) * 0.001;
    internal static void FromBench(float gpuUs, float cpuUs, out int gpu, out int cpu)
    {
        gpu = Fits(gpuUs, 1.4, 0.9); // 化物が目の前にいる重い場面で間に合う段
        cpu = cpuUs < 900f ? 4 : cpuUs < 1100f ? 3 : cpuUs < 1250f ? 2 : cpuUs < 2600f ? 1 : 0;
    }

    // 重さが heavy 倍の場面でも、目標の時間の room 倍に収まる一番上の段
    private static int Fits(float gpuUs, double heavy, double room)
    {
        for (int i = Top; i > 0; i--)
            if (BenchBase + BenchUnit * heavy * gpuUs * Cost(i, Screen.width, Screen.height) < Budget * room) return i;
        return 0;
    }

    private static double Cost(int level, int w, int h)
    {
        var s = Table[level];
        double k = SceneScale(level, h);
        return w * (double)h * k * k / (512 * 288) * (OperatingSystem.IsAndroid() && level <= 1 ? 0.6 : s.Detail ? 1.2 : 1.0) * (s.Msaa > 1 ? 1.15 : 1.0);
    }

    // 確かめ用 (bridge): 段を直接選ぶ (0 = 自動)・自動の段を置く・今の値
    internal static void DebugLevel(int v) => SetLevel(v);
    internal static void DebugAuto(int gpu, int cpu) { _level.Value = 0; Cur.Set(gpu - 1, cpu - 1); }
    internal static string Stat() => string.Create(CultureInfo.InvariantCulture,
        $"level={(Auto ? "auto" : "set")}:{Level + 1}/{CpuLevel + 1} scale={SceneScale(Screen.height):0.00} msaa={Msaa} fx={FxScale:0.00} detail={Detail:0} outer={(OuterOn ? OuterScale : 0f):0.00} {Fight.Stat()} {View.Stat()} learned={_learned?.Value} {FlightBench.Stat()}");
}
