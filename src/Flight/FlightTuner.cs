using System;
using System.Diagnostics;
using System.Globalization;

namespace MoreRolesPlus.Flight;

// 1 コマの時間を見て、画質の段 (Gpu = 画素の側・Cpu = 粒と塊の側) を上げ下げする。
// 重さの違う場面 (3D の戦い・船の中から見える街) ごとに 1 つずつ持つ
internal sealed class FlightTuner
{
    private const int Window = 90;         // 1 回の判定に使うコマの数
    private const int Early = 24;          // 目標の 1.8 倍を超えて遅い時は、この数で判定する
    private const double SkipMs = 150.0;   // これより長いコマは読み込みなどの一度きりの止まりなので数えない (続く時は本当に遅いので数える)
    private const double WindowMs = 4000.0; // コマが遅い端末では、数がそろうのを待たずにこの時間で判定する
    private const int StuckFirst = 20;
    private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

    private readonly string _name;
    private readonly int _levels;
    private readonly bool _useCpu;
    private readonly Func<double> _wanted;
    private readonly Action<bool> _changed; // true = 画素の側が変わった (描き先を作り直す)

    internal int Gpu = -1, Cpu = -1;
    internal int Top; // 自動で上がる上限の段
    internal bool Raised { get; private set; }
    internal float Played { get; private set; }
    internal int Changes { get; private set; }

    private long _last;
    private double _sum, _mod, _budget = 1000.0 / 60.0;
    private int _n, _slow, _long, _good, _hold, _need = 14;
    // 下げても軽くならない時 (本編や別のソフトが重い・画面の更新が目標より遅い) の歯止め
    private double _before;
    private int _futile, _fromGpu, _fromCpu;
    private int _stuck, _stuckFor = StuckFirst; // 止めておく残りの判定の数 (1 回 約 1.5 秒)・次に止める長さ
    private string _seen = "-"; // 確かめ用: 最後の判定で見た値

    // useCpu = 粒と塊の段も動かす
    internal FlightTuner(string name, int levels, int top, bool useCpu, Func<double> budget, Action<bool> changed)
    {
        _name = name;
        _levels = levels;
        Top = top;
        _useCpu = useCpu;
        _wanted = budget;
        _changed = changed;
    }

    internal bool Started => Gpu >= 0;

    internal void Start(int gpu, int cpu)
    {
        Gpu = Math.Clamp(gpu, 0, _levels - 1);
        Cpu = Math.Clamp(cpu, 0, _levels - 1);
    }

    // 場面に入った
    internal void Enter()
    {
        _last = 0;
        _need = 14;
        _good = _long = 0;
        Raised = false;
        _stuck = 0;
        _stuckFor = StuckFirst;
        _before = 0;
        _futile = 0;
        Played = 0f;
        Clear(1);
    }

    // 測らない間 (場面が映っていない・裏の窓)
    internal void Pause()
    {
        if (_last == 0) return;
        _last = 0;
        Clear(1);
    }

    private void Clear(int hold)
    {
        _sum = _mod = 0;
        _n = _slow = 0;
        _hold = hold * 45; // 切り替えた直後の作り直しの重さを数えない
        _budget = _wanted();
    }

    // 毎フレーム 1 回。modMs = 前のコマでこの mod の処理に掛かった時間・still = 段を上げない間 (映像の途中)
    internal void Tick(double modMs, bool still)
    {
        long now = Stopwatch.GetTimestamp();
        double ms = _last == 0 ? 0 : (now - _last) * MsPerTick;
        _last = now;
        if (ms > 0) Feed(ms, modMs, still);
    }

    internal void Feed(double ms, double modMs, bool still)
    {
        if (ms <= SkipMs) _long = 0;
        else if (++_long < 4) return;
        Played += (float)(ms * 0.001);
        if (_hold > 0) { _hold -= Math.Max(1, (int)(ms / 16.0)); return; }
        _sum += ms;
        _mod += modMs;
        _n++;
        if (ms > _budget * 1.35) _slow++;
        bool full = _n >= Window || (_sum >= WindowMs && _n >= 10);
        if (!full && !(_n >= Early && _sum > _budget * 1.8 * _n && _stuck == 0)) return;
        double avg = _sum / _n, mod = _mod / _n, budget = _budget;
        float slow = _slow / (float)_n;
        Clear(0);
        Judge(avg, mod, slow, budget, still);
    }

    private void Judge(double avg, double mod, float slow, double budget, bool still)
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
            else { _futile = 0; _fromGpu = Gpu; _fromCpu = Cpu; }
            _before = avg;
            // 上げた直後に重くなった: 元に戻し、次に試すまでを倍に延ばす (同じ 2 つの段を行き来しない)
            if (Raised) { Raised = false; _need = Math.Min(_need * 3, 400); }
            // mod の処理が 1 コマの半分を超えているなら、画素を減らしても軽くならない。粒と塊の側を下げる
            bool cpu = _useCpu && mod > budget * 0.5 && mod > avg - mod;
            int by = avg > budget * 2.4 ? 3 : avg > budget * 1.6 ? 2 : 1;
            if (cpu && Cpu > 0) Set(Gpu, Math.Min(Gpu, Cpu) - by);
            else if (Gpu > 0) Set(Gpu - by, Cpu);
            return;
        }
        _before = 0;
        _futile = 0;
        if (_stuck > 0) _stuck--;
        if (_stuck > 0 || avg > budget * 1.06 || slow > 0.04f) { _good = 0; return; }
        _good++;
        if (Raised && _good >= 4) Raised = false;
        // 映像の途中で絵の細かさを上げない (目に付く)。下げるのは止まりより良いので映像の間も行う
        if (_good < _need || still) return;
        _good = 0;
        if (_useCpu && Cpu < Math.Min(Gpu, _levels - 1) && mod < budget * 0.25) { Raised = true; Set(Gpu, Cpu + 1); }
        else if (Gpu < Top) { Raised = true; Set(Gpu + 1, Cpu); }
    }

    internal void Set(int gpu, int cpu)
    {
        gpu = Math.Clamp(gpu, 0, _levels - 1);
        cpu = Math.Clamp(cpu, 0, _levels - 1);
        if (gpu == Gpu && cpu == Cpu) return;
        bool scene = gpu != Gpu;
        Plugin.Logger.LogInfo($"flight quality: {_name} {Gpu + 1}/{Cpu + 1} -> {gpu + 1}/{cpu + 1} ({_seen})");
        Gpu = gpu;
        Cpu = cpu;
        Changes++;
        Clear(1);
        _changed(scene);
    }

    internal string Stat() => string.Create(CultureInfo.InvariantCulture,
        $"{_name}={Gpu + 1}/{Cpu + 1} top={Top + 1} good={_good}/{_need} changes={Changes} played={Played:0} stuck={_stuck} seen={_seen}");
}
