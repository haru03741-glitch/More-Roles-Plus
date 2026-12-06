using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using BepInEx.Logging;
using UnityEngine;

namespace MoreRolesPlus.Core;

// 起動ごとのログ (MoreRolesPlus/Logs/Sessions/<日時>_p<pid>.log)。
// BepInEx の LogOutput.log は起動のたびに上書きされるので、落ちた・強制終了した後に起動し直すと前のログが消える。
// BepInEx の listener として全部のログ (MRP・BepInEx・Harmony・ほかのプラグイン・Unity の警告とエラー) を受け、
// 行ごとに時刻 (ミリ秒まで) を付けて、裏のスレッドで FlushIntervalMs ごとに OS まで書き出す。警告以上はすぐに書き出す。
// 古いファイルは起動の後に裏で消す。同じフォルダを別の Among Us (Steam・Epic・ほかの置き場) も使うので、書き込み中のファイルは消さない。
internal sealed class SessionLog : ILogListener
{
    private const int KeepDays = 7;
    private const int KeepFiles = 30;
#if ANDROID
    private const long KeepBytes = 50L * 1024 * 1024;
#else
    private const long KeepBytes = 300L * 1024 * 1024;
#endif
    private const int FlushIntervalMs = 50;
    private const LogLevel Urgent = LogLevel.Fatal | LogLevel.Error | LogLevel.Warning;
    // LogOutput.log と同じレベル (Debug は Harmony の差し替えの一覧などで量が多い)
    private const LogLevel Written = Urgent | LogLevel.Message | LogLevel.Info;

    private static SessionLog _instance;
    private static string _folder;
    private static DateTime _startedUtc;
    private static string _previous;
    private static bool _previousSearched;

    // この起動のログ。作れなかった時は null
    public static string CurrentPath { get; private set; }

    // この起動より前の、いちばん新しい起動のログ (落ちて起動し直した後の報告に付ける)。要る時に 1 回だけ探す
    public static string PreviousPath
    {
        get
        {
            if (_previousSearched) return _previous;
            _previousSearched = true;
            try
            {
                string me = Path.GetFileName(CurrentPath ?? "");
                // 同時に動いている別の起動が書いているファイルは「前の起動」ではないので飛ばす
                _previous = new DirectoryInfo(_folder).EnumerateFiles("*.log")
                    .Where(f => !string.Equals(f.Name, me, StringComparison.OrdinalIgnoreCase) && f.CreationTimeUtc <= _startedUtc)
                    .OrderByDescending(f => f.CreationTimeUtc).FirstOrDefault(f => !InUse(f.FullName))?.FullName;
            }
            catch { _previous = null; }
            return _previous;
        }
    }

    // 行は頭 (レベル・出どころ・時刻) と中身を分けて溜め、つなぐのは書き手のスレッドで行う
    private readonly record struct Line(string Head, string Body);

    private readonly FileStream _stream;
    private readonly StreamWriter _writer;
    private readonly object _queueLock = new();
    private List<Line> _queue = new(256);
    private List<Line> _spare = new(256);
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly Dictionary<(LogLevel, ILogSource), string> _heads = new();
    private volatile bool _closing;
    // 警告以上が来て、書き手をもう起こしてある (続けて来ても起こすのは 1 回)
    private int _urgent;
    private long _requested, _completed;
    private readonly object _doneLock = new();

    public LogLevel LogLevelFilter => LogLevel.All;

    private SessionLog(FileStream fs)
    {
        _stream = fs;
        _writer = new StreamWriter(fs, new UTF8Encoding(false), 1 << 16) { AutoFlush = false, NewLine = "\n" };
        _thread = new Thread(Run) { IsBackground = true, Name = "MRP.SessionLog" };
    }

    // Plugin.Load の最初に呼ぶ。それまでの LogOutput.log の中身を写してから受け始める
    public static void Start()
    {
        if (_instance != null) return;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        SessionLog store = null;
        try
        {
            _folder = Directory.CreateDirectory(Path.Combine(DataRoot(), "MoreRolesPlus", "Logs", "Sessions")).FullName;
            _startedUtc = DateTime.UtcNow;
            var now = DateTime.Now;
            string stem = Path.Combine(_folder, $"{now:yyyy-MM-dd_HH.mm.ss}_p{Environment.ProcessId}");
            string path = stem + ".log";
            for (int n = 2; File.Exists(path); n++) path = $"{stem}-{n}.log";
            // 書いている間は他の起動から消されないよう、削除の共有は許さない (読むのは許す)
            var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            store = new SessionLog(fs);
            store.WriteHeader(now);
            // 先に受け始めてから LogOutput.log を写す (写す間の行を落とさない。重なった数行は二重になる)
            BepInEx.Logging.Logger.Listeners.Add(store);
            store.CopyEarlierLines();
            CurrentPath = path;
            _instance = store;
            store._thread.Start();
            store.Enqueue(new Line($"[Info   :       MRP] [{Stamp()}] ", $"session log: {Path.GetFileName(path)} ({watch.Elapsed.TotalMilliseconds:F1}ms)"));
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                try
                {
                    _instance?.Enqueue(new Line($"[Fatal  :       MRP] [{Stamp()}] ", $"unhandled exception{(e.IsTerminating ? " (terminating)" : "")}: {e.ExceptionObject}"));
                    Flush(true);
                }
                catch { }
            };
            ThreadPool.QueueUserWorkItem(_ => Cleanup());
        }
        catch (Exception e)
        {
            // 繋いだまま書き手が動かないと、行が溜まり続ける
            if (store != null && _instance == null)
            {
                try { BepInEx.Logging.Logger.Listeners.Remove(store); store._writer.Dispose(); } catch { }
            }
            CurrentPath = null;
            try { BepInEx.Logging.Logger.CreateLogSource("MRP.SessionLog").LogWarning($"session log not started: {e.Message}"); } catch { }
        }
    }

    // Android はランチャーが渡すアプリ専用の書き込み先 (無ければ persistentDataPath)
    private static string DataRoot()
    {
#if ANDROID
        if (Environment.GetEnvironmentVariable("FUSION_APP_DATA_DIR") is { Length: > 0 } appDir) return appDir;
#endif
        return Application.persistentDataPath;
    }

    private void WriteHeader(DateTime now)
    {
        var sb = new StringBuilder(256);
        sb.Append($"# More Roles Plus {Plugin.Version}\n");
        sb.Append($"# start {now:yyyy-MM-dd HH:mm:ss zzz} / pid {Environment.ProcessId} / {Environment.OSVersion} / .NET {Environment.Version}\n");
        try { sb.Append($"# Among Us {Application.version} / {BepInEx.Paths.GameRootPath}\n"); } catch { }
        _writer.Write(sb.ToString());
    }

    // この起動で、プラグインが読まれる前に BepInEx が書いた行 (前処理・読み込みの一覧など) を写す
    private void CopyEarlierLines()
    {
        try
        {
            BepLogPath.Flush();
            string src = BepLogPath.Current;
            if (src == null || !File.Exists(src)) return;
            using var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            _writer.Write("# ---- LogOutput.log so far ----\n");
            _writer.Write(sr.ReadToEnd());
            _writer.Write("# ---- received from here ----\n");
        }
        catch (Exception e) { _writer.Write($"# LogOutput.log not copied: {e.Message}\n"); }
    }

    // ---- 受ける (どのスレッドからも来る。Unity の物には触らない) ----

    public void LogEvent(object sender, LogEventArgs e)
    {
        if (_closing) return;
        try
        {
            var source = e.Source;
            var level = e.Level;
            if ((level & Written) == 0) return;
            // Unity のログは量が多いので、警告とエラーだけ (LogOutput.log には元から入らない)
            if ((level & Urgent) == 0 && source is not ManualLogSource && source?.GetType().Name == "IL2CPPUnityLogSource") return;
            Enqueue(new Line($"{HeadOf(level, source)}[{Stamp()}] ", e.Data?.ToString() ?? ""));
            if ((level & Urgent) != 0 && Interlocked.Exchange(ref _urgent, 1) == 0) _wake.Set();
        }
        catch
        {
            // ログの道の例外でゲームを巻き込まない
        }
    }

    private void Enqueue(Line line)
    {
        lock (_queueLock) _queue.Add(line);
    }

    // 行の頭 "[Info   :MoreRolesPlus] " は、レベルと出どころの組ごとに 1 回だけ作る
    private string HeadOf(LogLevel level, ILogSource source)
    {
        lock (_heads)
        {
            if (!_heads.TryGetValue((level, source), out var h))
                _heads[(level, source)] = h = $"[{level,-7}:{source?.SourceName,10}] ";
            return h;
        }
    }

    public void Dispose() => Stop();

    // ---- 書く ----

    private void Run()
    {
        while (true)
        {
            _wake.WaitOne(FlushIntervalMs);
            Volatile.Write(ref _urgent, 0);
            long want = Interlocked.Read(ref _requested);
            bool last = _closing;
            WriteQueued();
            if (want > 0)
            {
                lock (_doneLock)
                {
                    if (want > _completed) _completed = want;
                    Monitor.PulseAll(_doneLock);
                }
            }
            if (last) break;
        }
    }

    private void WriteQueued()
    {
        List<Line> batch;
        lock (_queueLock)
        {
            if (_queue.Count == 0) return;
            batch = _queue;
            _queue = _spare;
        }
        try
        {
            foreach (var line in batch)
            {
                _writer.Write(line.Head);
                _writer.Write(line.Body);
                _writer.Write('\n');
            }
            _writer.Flush();
            // OS の手前までで足りる (プロセスが落ちても残る)
            _stream.Flush(false);
        }
        catch { }
        batch.Clear();
        lock (_queueLock) _spare = batch;
    }

    // 溜まっている行を書き出す。wait なら書き終わるまで待つ (最大 1 秒)
    public static void Flush(bool wait = false)
    {
        var s = _instance;
        if (s == null) return;
        if (!wait || !s._thread.IsAlive || Thread.CurrentThread == s._thread) { s._wake.Set(); return; }
        long ticket = Interlocked.Increment(ref s._requested);
        s._wake.Set();
        lock (s._doneLock)
        {
            var until = DateTime.UtcNow.AddSeconds(1);
            while (s._completed < ticket)
            {
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero || !Monitor.Wait(s._doneLock, left)) break;
            }
        }
    }

    // 終了の時に呼ぶ。残りを書いて閉じる
    public static void Stop()
    {
        var s = _instance;
        if (s == null || s._closing) return;
        try
        {
            BepInEx.Logging.Logger.Listeners.Remove(s);
            s._closing = true;
            s._wake.Set();
            s._thread.Join(2000);
            s._writer.Dispose();
        }
        catch { }
    }

    // ---- 掃除 ----

    // 別の起動が書いている最中か (書き手は FileShare.Read で開くので、共有なしでは開けない)
    private static bool InUse(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch { return false; }
    }

    private static void Cleanup()
    {
        try
        {
            var now = DateTime.Now;
            long total = 0;
            int count = 0;
            foreach (var f in new DirectoryInfo(_folder).EnumerateFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).ToList())
            {
                bool mine = string.Equals(f.FullName, CurrentPath, StringComparison.OrdinalIgnoreCase);
                bool drop = !mine && (f.LastWriteTime < now.AddDays(-KeepDays) || ++count > KeepFiles || total + f.Length > KeepBytes);
                if (drop && !InUse(f.FullName))
                {
                    try { f.Delete(); continue; }
                    catch { }
                }
                total += f.Length;
            }
        }
        catch { }
    }

    // ---- 時刻 ----

    [ThreadStatic] private static char[] _stampBuf;

    // HH:mm:ss.fff
    private static string Stamp()
    {
        var now = DateTime.Now;
        var b = _stampBuf ??= new char[12];
        Two(b, 0, now.Hour); b[2] = ':';
        Two(b, 3, now.Minute); b[5] = ':';
        Two(b, 6, now.Second); b[8] = '.';
        int ms = now.Millisecond;
        b[9] = (char)('0' + ms / 100); b[10] = (char)('0' + ms / 10 % 10); b[11] = (char)('0' + ms % 10);
        return new string(b);
        static void Two(char[] b, int i, int v) { b[i] = (char)('0' + v / 10); b[i + 1] = (char)('0' + v % 10); }
    }
}
