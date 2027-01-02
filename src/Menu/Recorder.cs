using System;
using System.IO;
using BepInEx.Configuration;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Native;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Menu;

// 録画 (PC と Android)。ゲームの画面とゲームの音だけを MP4 にする (ほかのアプリや Windows・端末の画面・音は入らない)。
// - 画面: PC = 一番最後に描くカメラの最後に「描いた画面を RT へ縮めて写す」+「C++ の部品を呼ぶ」を積み、部品が描画のスレッドで
//   読み出して書き出す (Direct3D 11 と Media Foundation)。
//   Android = ゲームの Unity は描いた画面を読む口が削られていて描画も別のスレッドなので、端末の画面録画 (MediaProjection) を使う。
//   部品が H.264 の符号器の入口をランチャーへ渡し、ランチャーが許可の画面を出して画面をそこへ映す (Vulkan の端末でも録れる)。
//   音の速さを読む口も削られているので、Android は始める前に音の出口へ届く量を 1 秒数えて AAC の決まった速さに丸める
// - 音: ゲームの音の出口 (AudioListener) に部品を付けて、鳴っている音をそのまま受け取る。
//   ボイスチャットの声を入れない時は、声の鳴らし手を出口の部品の手前を通らないようにする (bypassListenerEffects。自分には今まで通り聞こえる)
// 保存先は PC = ビデオのフォルダーの MoreRolesPlus / Android = 端末の Movies/MoreRolesPlus (書けなければアプリの中)
// インスタントリプレイ (PC だけ): ON の間は同じ作りで録りためておき (8 秒ごとの区切りを一時フォルダーへ・古い物は消す)、
// キー (F10) で直前の数十秒を 1 本の MP4 にして保存する。録画を始めると録りためは止め、録画を止めたらまた録りためる
internal static unsafe class Recorder
{
    internal static ConfigEntry<bool> RecordVoice { get; private set; }
    internal static ConfigEntry<int> Quality { get; private set; }
    internal static ConfigEntry<bool> ReplayOn { get; private set; }
    internal static ConfigEntry<int> ReplayMaxMinutes { get; private set; }

    private static readonly (int H, int Fps, int Bitrate, string Name)[] Qualities =
    {
        (720, 30, 6_000_000, "720p 30fps"),
        (1080, 30, 10_000_000, "1080p 30fps"),
        (1080, 60, 16_000_000, "1080p 60fps"),
    };

    internal static void Bind(ConfigFile cfg)
    {
        RecordVoice = cfg.Bind("Client", "RecordVoice", true, "録画にボイスチャットの声も入れる");
        Quality = cfg.Bind("Client", "RecordQuality", Android ? 0 : 1, "録画の画質 (0 = 720p30 / 1 = 1080p30 / 2 = 1080p60)");
        ReplayOn = cfg.Bind("Client", "InstantReplay", false, "インスタントリプレイ (録りためて、キーで試合をイントロから保存する・PC だけ)");
        ReplayMaxMinutes = cfg.Bind("Client", "InstantReplayMaxMinutes", 60, "インスタントリプレイで残す最長の分 (試合がこれより長い時は、終わりの方だけ残す・10 - 180)");
    }

    internal static void NextQuality()
    {
        if (Active) return; // 録画中は変えない (次の録画から)
        Quality.Value = (Quality.Value + 1) % Qualities.Length;
        RestartBuffer();
    }

    // ---- インスタントリプレイ ----
    private static bool _buffer;        // 今の録画の手が録りため (インスタントリプレイ) か
    private static float _bufferRetry;  // 録りためを (また) 始めてよい時刻
    private static bool _bufferAnnounce; // 次に始めた時に知らせる (自分で ON にした時だけ)
    private static string _clipPath;    // 保存を頼んで、まだ書き終えていないファイル
    private static bool _bootDone;      // メニューの起動処理が済んだ (録りためを始めてよい)

    internal static bool Buffering => _h != null && _buffer;

    private static int ReplayKeepSeconds() => Math.Clamp(ReplayMaxMinutes.Value, 10, 180) * 60;

    // 録りためが一時フォルダーで使う一番大きな量 (GB)。映像 + 音 192kbps
    private static string ReplayMaxGb(int bitrate) => $"{(bitrate + 192_000L) / 8.0 * ReplayKeepSeconds() / 1e9:0.0}";

    /// <summary>試合のイントロが始まった: ここからを 1 試合分として録りためる (前の試合の分は消す)</summary>
    internal static void MarkMatchStart()
    {
        if (Buffering) MrpNative.RecMark(_h);
    }

    internal static void ToggleReplay()
    {
        if (Android)
        {
            Options.SettingNotice.Toast(new Text("Recorder.ReplayPcOnly"));
            return;
        }
        ReplayOn.Value = !ReplayOn.Value;
        if (!ReplayOn.Value)
        {
            if (Buffering) StopBuffer(false);
            return;
        }
        _bufferAnnounce = true;
        _bufferRetry = 0f;
    }

    internal static string ReplayLabel()
    {
        if (!ReplayOn.Value || Android) return new Text("Recorder.ReplayOffLabel");
        return new Text("Recorder.ReplayOnLabel").With("key", Keybinds.Key(Keybinds.Slot.ReplaySave).ToString());
    }


    // 設定が変わった時: 録りためを止めて、Tick で作り直す
    private static void RestartBuffer()
    {
        if (!Buffering) return;
        StopBuffer(false);
        _bufferRetry = 0f;
    }

    private static bool _leftoversCleared; // 前に落ちた時などの残りを消したか (起動ごとに 1 回)

    private static string BufferRoot => Path.Combine(Path.GetTempPath(), "MoreRolesPlus");

    // 区切りを置くフォルダー (同じ PC で 2 つ動かしても重ならないよう、プロセスごと)。もう動いていないプロセスの残りは消す
    private static string PrepareBufferDir()
    {
        string dir = Path.Combine(BufferRoot, $"Replay_{Environment.ProcessId}");
        try
        {
            if (Directory.Exists(BufferRoot))
                foreach (var d in Directory.GetDirectories(BufferRoot, "Replay_*"))
                {
                    if (string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (int.TryParse(Path.GetFileName(d).Substring(7), out int pid) && Alive(pid)) continue;
                    try { Directory.Delete(d, true); } catch { }
                }
            Directory.CreateDirectory(dir);
            // 消すのは最初の 1 回だけ: 止めた録りためが裏でまだ保存に使っている区切りを消さない (使い終わった区切りは部品が消す)
            if (!_leftoversCleared)
                foreach (var f in Directory.GetFiles(dir, "seg_*.mp4"))
                    try { File.Delete(f); } catch { }
            _leftoversCleared = true;
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"recorder: replay dir {e.Message}"); }
        return dir;
    }

    private static bool Alive(int pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private static string StopBuffer(bool wait)
    {
        if (!Buffering) return "not buffering";
        void* h = _h;
        Detach();
        lock (AudioLock) _h = null;
        _buffer = false;
        int res = MrpNative.RecStop(h, wait ? 1 : 0); // 録りためた区切りは部品が消す
        Cleanup();
        _clipPath = null;
        Plugin.Logger.LogInfo($"recorder: replay buffer stop res={res}");
        return $"OK buffer stopped res={res}";
    }

    // キー: 今の試合 (終わった後なら前の試合) をイントロから保存する
    internal static string SaveReplay()
    {
        if (Android) return Toast(new Text("Recorder.ReplayPcOnly"));
        if (!ReplayOn.Value) return Toast(new Text("Recorder.ReplayOff"));
        if (Active) return Toast(new Text("Recorder.ReplayWhileRecording"));
        if (!Buffering) return Toast(new Text("Recorder.ReplayNotReady"));
        if (_clipPath != null) return Toast(new Text("Recorder.ReplayBusy"));
        string path;
        try
        {
            Directory.CreateDirectory(Folder);
            path = NewFile("MRP_Replay_");
        }
        catch (Exception e) { return Fail(e.Message); }
        int r;
        fixed (char* p = path) r = MrpNative.RecClip(_h, p, 0); // 0 = 試合の始まりから
        if (r == 1) return Toast(new Text("Recorder.ReplayBusy"));
        if (r != 0) return Fail($"clip {r}");
        _clipPath = path;
        Plugin.Logger.LogInfo($"recorder: replay clip (from match start) -> {path}");
        return Toast(new Text("Recorder.ReplaySaving"));
    }

    private static string Toast(string msg)
    {
        Options.SettingNotice.Toast(msg);
        return "OK " + msg;
    }

    // 毎フレーム (Tick から): 録りためを始める・保存の終わりを知らせる
    private static void TickReplay()
    {
        if (Android) return;
        if (_clipPath != null && Buffering)
        {
            int s = MrpNative.RecClipState(_h);
            if (s == 2)
            {
                Plugin.Logger.LogInfo($"recorder: replay saved {_clipPath}");
                Options.SettingNotice.Toast(new Text("Recorder.ReplaySaved").With("name", Path.GetFileName(_clipPath)));
                _clipPath = null;
            }
            else if (s < 0)
            {
                Plugin.Logger.LogError($"recorder: replay save failed 0x{s:X8}");
                Fail(Why(s));
                _clipPath = null;
            }
        }
        if (_h != null || !ReplayOn.Value || Time.realtimeSinceStartup < _bufferRetry) return;
        // 起動の途中 (最初の場面の切り替え) で録り始めるとゲームが落ちるので、メニューの起動処理が済むまで待つ
        if (!_bootDone)
        {
            _bufferRetry = Time.realtimeSinceStartup + 1f;
            var mm = Object.FindObjectOfType<MainMenuManager>();
            if (mm && mm.finishStartup || AmongUsClient.Instance && AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.NotJoined)
            {
                _bootDone = true;
                _bufferRetry = Time.realtimeSinceStartup + 3f;
            }
            return;
        }
        string res = Start(true, _bufferAnnounce);
        _bufferAnnounce = false;
        // 始められない時 (描画の種類が違う など) は 1 分おきに試す
        if (!Buffering) _bufferRetry = Time.realtimeSinceStartup + 60f;
        else Plugin.Logger.LogInfo($"recorder: replay buffer {res}");
    }

    internal static string QualityLabel() => Qualities[Math.Clamp(Quality.Value, 0, Qualities.Length - 1)].Name;

    private static void* _h;
    private static readonly object AudioLock = new();
#if ANDROID
    private static int _w, _h2; // 録画の大きさ
    private static int _rate; // 測った音の速さ (一度測れば使い回す)
    private static volatile bool _measuring;
    private static long _rateFrames, _rateFirst, _rateLast;
    private static float _measureUntil;
    private static readonly int[] AacRates = { 8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000 };
#else
    private static RenderTexture _rt;
    private static CommandBuffer _cmd;
    private static int _startRate; // 始めた時の音の速さ
    private static int _cams;      // 前に見た時の、描いているカメラの数
#endif
    private static Camera _cam;
    private static AudioListener _listener;
    private static RecordTap _tap;
    private static float _since, _nextCheck;
    private static string _path;
    private static int _channels;
    private static readonly bool Android = OperatingSystem.IsAndroid();
    // 写した画面の上下を入れ替えて読むか (D3D11 では入れ替えない: 写した RT は上から並ぶ。GL は下から並ぶので入れ替える)
    internal static bool Flip = Android;
    internal static bool NoGpu; // 確かめ用: GPU で色の形を変えずに録る (速さと色を比べる)

    // 録画中か (インスタントリプレイの録りためは入れない)
    internal static bool Active => _h != null && !_buffer;

    // ボイスチャットの声を録画に入れないか (声の鳴らし手が見る)。録りためも同じ
    internal static bool HideVoice => _h != null && !RecordVoice.Value;

    internal static string StateLabel()
    {
        if (!Active) return new Text("Recorder.Off");
        int s = (int)(Time.realtimeSinceStartup - _since);
        return new Text("Recorder.On").With("time", $"{s / 60}:{s % 60:00}");
    }

    private static string _lastFile;

    // 新しい動画の名前。止めた録画は裏で書き終えるので、同じ秒に始め直しても前の動画と重ならないようにする
    private static string NewFile(string head)
    {
        string stem = Path.Combine(Folder, $"{head}{DateTime.Now:yyyyMMdd_HHmmss}");
        string path = stem + ".mp4";
        for (int i = 2; path == _lastFile || File.Exists(path); i++) path = $"{stem}_{i}.mp4";
        return _lastFile = path;
    }

    private static string _folder;

    internal static string Folder => _folder ??= PickFolder();

    // Android は端末の Movies (ギャラリーから見られる) に書けるか試し、だめならアプリの中
    private static string PickFolder()
    {
        if (!Android) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "MoreRolesPlus");
        try
        {
            string dir = "/storage/emulated/0/Movies/MoreRolesPlus";
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".probe");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return dir;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogInfo($"recorder: Movies not writable ({e.Message})");
            return Path.Combine(Application.persistentDataPath, "Recordings");
        }
    }

    internal static void OpenFolder()
    {
        if (Android)
        {
            // 端末のファイルの画面は開けないので、場所を知らせる (Android 10 からは録り終えた動画を端末の「動画」へ移す)
            string where = OperatingSystem.IsAndroidVersionAtLeast(29) ? "Movies/MoreRolesPlus" : Folder;
            Options.SettingNotice.Toast(new Text("Recorder.Where").With("path", where));
            return;
        }
        try
        {
            Directory.CreateDirectory(Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{Folder}\"") { UseShellExecute = true });
        }
        catch (Exception e) { Plugin.Logger.LogError($"recorder folder: {e}"); }
    }

    internal static void Toggle()
    {
        if (Active) Stop(false);
        else Start();
    }

    internal static string Start() => Start(false, true);

    // buffer = インスタントリプレイの録りため。announce = 始めたことを知らせる
    private static string Start(bool buffer, bool announce)
    {
        if (Active) return "already";
        if (Buffering)
        {
            if (buffer) return "already";
            StopBuffer(false); // 録画を始める時は録りためを止める (止めた後に Tick がまた始める)
        }
#if !ANDROID
        var api = SystemInfo.graphicsDeviceType;
        if (Android ? api != GraphicsDeviceType.OpenGLES3 : api != GraphicsDeviceType.Direct3D11)
            return announce ? Fail(new Text("Recorder.NotSupported").With("api", api.ToString())) : "ERR api " + api;
#endif
#if ANDROID
        if (_rate == 0) return MeasureRate();
        int rate = _rate;
#else
        int rate = AudioSettings.outputSampleRate;
        if (rate != 44100 && rate != 48000) return announce ? Fail($"{rate}Hz") : $"ERR {rate}Hz";
#endif
        var q = Qualities[Math.Clamp(Quality.Value, 0, Qualities.Length - 1)];
        int sw = Math.Max(Screen.width, 16), sh = Math.Max(Screen.height, 16);
        // Android の符号器は 16 の倍数でないと受け付けない物がある
        int align = Android ? 15 : 1;
        int h = Math.Min(q.H, sh) & ~align;
        int w = (int)Math.Round((double)sw * h / sh) & ~align;
        try
        {
            if (buffer) _path = PrepareBufferDir();
            else
            {
                Directory.CreateDirectory(Folder);
                _path = NewFile("MRP_");
            }
#if !ANDROID
            // 場面が変わる時の「使っていない物の片付け」で消されないようにする (消されると部品が消えた絵を写し続け、録画が真っ黒になる)
            _rt = new RenderTexture(w, h, 0, RenderTextureFormat.BGRA32) { name = "MrpRecord", hideFlags = HideFlags.HideAndDontSave };
            _rt.Create();
#endif
            fixed (char* p = _path)
                _h = buffer ? MrpNative.RecStartBuffer(p, 8, ReplayKeepSeconds(), w, h, q.Fps, q.Bitrate, rate, 2)
                    : MrpNative.RecStart(p, w, h, q.Fps, q.Bitrate, rate, 2);
            if (_h == null) throw new Exception("start failed");
            _buffer = buffer;
#if !ANDROID
            _startRate = rate;
#endif
#if ANDROID
            _w = w;
            _h2 = h;
#else
            MrpNative.RecTexture(_h, (void*)_rt.GetNativeTexturePtr(), (Flip ? 1 : 0) | (NoGpu ? 2 : 0));
            _cmd = new CommandBuffer { name = "MrpRecord" };
            _cmd.Blit(Target(BuiltinRenderTextureType.CurrentActive, 0), Target(BuiltinRenderTextureType.RenderTexture, _rt.GetInstanceID()));
            _cmd.IssuePluginEvent((IntPtr)MrpNative.RecRenderEvent(), 1);
#endif
            _since = Time.realtimeSinceStartup;
            _nextCheck = 0f;
            Attach();
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"recorder: {e}");
            if (_h != null)
            {
                void* started = _h;
                Detach();
                lock (AudioLock) _h = null;
                MrpNative.RecStop(started, 1);
                if (!buffer) try { File.Delete(_path); } catch { }
            }
            _buffer = false;
            Cleanup();
            return announce ? Fail(e.Message) : "ERR " + e.Message;
        }
        Plugin.Logger.LogInfo($"recorder: start {(buffer ? "replay buffer " : "")}{w}x{h} {q.Fps}fps {rate}Hz {_path}");
        if (buffer)
        {
            if (announce)
                Options.SettingNotice.Toast(new Text("Recorder.ReplayStarted").With("key", Keybinds.Key(Keybinds.Slot.ReplaySave).ToString())
                    .With("gb", ReplayMaxGb(q.Bitrate)));
            return "OK buffer " + _path;
        }
        Options.SettingNotice.Toast(Android ? new Text("Recorder.StartedTouch") : new Text("Recorder.Started").With("key", Keybinds.Key(Keybinds.Slot.Record).ToString()));
        return "OK " + _path;
    }

#if !ANDROID
    // RenderTargetIdentifier を中身から作る (ゲームの Unity は組み込みの種類から作るコンストラクターが削られている。中身は Unity のコンストラクターと同じ)
    private static RenderTargetIdentifier Target(BuiltinRenderTextureType type, int instanceId) => new()
    {
        m_Type = type,
        m_NameID = -1,
        m_InstanceID = instanceId,
        m_BufferPointer = IntPtr.Zero,
        m_MipLevel = 0,
        m_CubeFace = CubemapFace.Unknown,
        m_DepthSlice = 0,
    };
#endif

#if ANDROID
    // 音の出口に受け口を付けて、届く量を数え始める (1 秒後に Tick が丸めて録画を始める)
    private static string MeasureRate()
    {
        if (_measuring) return "OK measuring";
        _rateFrames = 0;
        _rateFirst = _rateLast = 0;
        _measureUntil = Time.realtimeSinceStartup + 1f;
        _measuring = true;
        AttachTap();
        return "OK measuring";
    }

    private static void FinishMeasure()
    {
        _measuring = false;
        // 音のスレッドが書いた値 (ランチャーは 64bit だけなので long は途中の値にならない)
        long ticks = _rateLast - _rateFirst;
        double r = ticks > 0 ? _rateFrames * (double)System.Diagnostics.Stopwatch.Frequency / ticks : 0;
        Plugin.Logger.LogInfo($"recorder: audio rate ~{r:0} Hz");
        // AAC が受ける速さのうち一番近い物 (端末によっては 24000 などで鳴らしている)
        int best = 0;
        foreach (int c in AacRates)
            if (best == 0 || Math.Abs(r - c) < Math.Abs(r - best)) best = c;
        if (Math.Abs(r - best) > best * 0.1)
        {
            Detach();
            Fail($"{r:0}Hz");
            return;
        }
        _rate = best;
        Start();
    }
#endif

    private static string Fail(string why)
    {
        string msg = new Text("Recorder.Failed").With("why", why);
        Plugin.Logger.LogWarning($"recorder: {msg}");
        Options.SettingNotice.Toast(msg);
        return msg;
    }

    // failed = 録れなかった (保存の知らせを出さず、中身の無いファイルを消す)
    internal static string Stop(bool wait, bool failed = false)
    {
        if (!Active) return "not recording";
        string path = _path;
        void* h = _h;
        Detach();
        lock (AudioLock) _h = null; // 音のスレッドがもう渡さないように
        int res = MrpNative.RecStop(h, wait ? 1 : 0);
        Cleanup();
        Plugin.Logger.LogInfo($"recorder: stop {path} res={res}");
        if (failed)
        {
            try { File.Delete(path); } catch { }
            return $"OK stopped {path} res={res}";
        }
        Options.SettingNotice.Toast(new Text("Recorder.Saved").With("name", Path.GetFileName(path)));
        return $"OK saved {path} res={res}";
    }

    // 部品が返す失敗の種類を一言に
    private static string Why(int error) => error switch
    {
#if ANDROID
        7 => new Text("Recorder.Denied"),
        9 => new Text("Recorder.OldLauncher"),
#endif
        _ => $"0x{error:X8}",
    };

    private static void Cleanup()
    {
#if !ANDROID
        if (_rt)
        {
            _rt.Release();
            Object.Destroy(_rt);
        }
        _rt = null;
        _cmd = null;
#endif
    }

    // 毎フレーム。一番最後に描くカメラと音の出口は場面が変わると作り直されるので、ときどき付け直す
    internal static void Tick()
    {
        try
        {
#if ANDROID
            if (_measuring && Time.realtimeSinceStartup >= _measureUntil) FinishMeasure();
#endif
            TickReplay();
            if (_h == null) return;
#if !ANDROID
            // 3D の戦い・映像・会場の出入りで一番後に描くカメラが替わる。付け直すまでの間は画面が止まって録れるので、替わったその時に付け直す
            int cams = Camera.allCamerasCount;
            if (cams != _cams || !_cam || !_cam.isActiveAndEnabled) { _cams = cams; Attach(); }
#endif
            if (Time.realtimeSinceStartup >= _nextCheck)
            {
                _nextCheck = Time.realtimeSinceStartup + 0.5f;
                Attach();
#if !ANDROID
                if (_buffer && AudioSettings.outputSampleRate != _startRate)
                {
                    // 音の機器が変わって音の速さが変わった: そのまま続けると音の高さがずれるので作り直す
                    RestartBuffer();
                    return;
                }
#endif
                var info = stackalloc int[8];
                MrpNative.RecInfo(_h, info);
                if (info[0] == 3)
                {
                    // 端末の側 (通知や画面録画の停止) で止められた: ここまでを保存する
                    Stop(false);
                    return;
                }
                if (info[0] < 0 && _buffer)
                {
                    // 録りためが止まった: 黙って止め、少し後にまた試す
                    Plugin.Logger.LogError($"recorder: replay buffer failed hr=0x{info[5]:X8} frames={info[1]}");
                    StopBuffer(false);
                    _bufferRetry = Time.realtimeSinceStartup + 60f;
                    return;
                }
                if (info[0] < 0)
                {
                    Plugin.Logger.LogError($"recorder: failed hr=0x{info[5]:X8} frames={info[1]}");
                    Stop(false, failed: info[1] == 0);
                    Fail(Why(info[5]));
                }
            }
        }
        catch (Exception e) { Plugin.Logger.LogError($"recorder: {e}"); }
    }

    private static void Attach()
    {
        Camera last = null;
        foreach (var c in Camera.allCameras)
        {
            if (!c || !c.enabled || c.targetTexture) continue;
            if (!last || c.depth >= last.depth) last = c;
        }
        if (last != _cam)
        {
#if ANDROID
            _cam = last; // 画面は端末の画面録画から受ける (カメラには何も積まない)
#else
            if (_cam && _cmd != null) _cam.RemoveCommandBuffer(CameraEvent.AfterEverything, _cmd);
            _cam = last;
            if (_cam && _cmd != null) _cam.AddCommandBuffer(CameraEvent.AfterEverything, _cmd);
#endif
        }
        AttachTap();
    }

    private static void AttachTap()
    {
        var l = _listener ? _listener : Object.FindObjectOfType<AudioListener>();
        if (l == _listener && _tap) return;
        _listener = l;
        _tap = null;
        if (!l) return;
        _tap = l.GetComponent<RecordTap>();
        if (!_tap) _tap = l.gameObject.AddComponent<RecordTap>();
    }

    private static void Detach()
    {
#if !ANDROID
        if (_cam && _cmd != null) _cam.RemoveCommandBuffer(CameraEvent.AfterEverything, _cmd);
#endif
        _cam = null;
        _listener = null;
        // 録っていない間は外す。無効にするだけだと、音の出口が最後に受けた塊を繰り返し鳴らし続け、ゲームの音も出なくなる
        if (_tap) Object.DestroyImmediate(_tap);
        _tap = null;
    }

    private static double _energy; // 確かめ用: 受けた音の 2 乗の和と数 (info で読むと 0 に戻す)
    private static long _energyN;

    // 音のスレッドから (鳴っている音はそのまま返す)
    internal static void OnAudio(Il2CppStructArray<float> data, int channels)
    {
#if ANDROID
        if (_measuring && data != null && channels > 0)
        {
            // 初めの呼び出しの時刻から数える (付けてから届くまでの遅れと、初めの塊は入れない)
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_rateFirst == 0) _rateFirst = now;
            else _rateFrames += data.Length / channels;
            _rateLast = now;
            return;
        }
#endif
        if (_h == null || data == null || channels <= 0) return;
        lock (AudioLock)
        {
            if (_h == null) return;
            int frames = data.Length / channels;
            _channels = channels;
            double e = 0;
            MrpNative.RecAudio(_h, (float*)Il2Array.Data(data), frames, channels, &e); // 16 ビットへの変換は部品の中
            _energy += e;
            _energyN += frames;
        }
    }

    // ゲームを閉じる時は書き終えるまで待つ (待たないと MP4 が壊れる)
    internal static void OnQuit()
    {
        if (Active) Stop(true);
        else if (Buffering) StopBuffer(true);
    }

    // 確かめ用 (ブリッジ): rec [start | stop | info | peek | flip | gpu]
    internal static string Command(string[] a)
    {
        string head = a.Length > 0 ? a[0] : "";
        if (head == "start") return Start();
        if (head == "stop") return Stop(a.Length > 1 && a[1] == "wait");
        if (head == "flip") { Flip = !Flip; return $"OK flip={Flip} (次の録画から)"; }
        if (head == "gpu") { NoGpu = !NoGpu; return $"OK gpu={!NoGpu} (次の録画から)"; }
        if (head == "voice") { RecordVoice.Value = !RecordVoice.Value; return $"OK voice={RecordVoice.Value}"; }
        if (head == "peek") return Peek();
        // インスタントリプレイ: rec replay [on | off | clip | mark]
        if (head == "replay")
        {
            string sub = a.Length > 1 ? a[1] : "";
            if (sub == "on" && !ReplayOn.Value) ToggleReplay();
            else if (sub == "off" && ReplayOn.Value) ToggleReplay();
            else if (sub == "clip") return SaveReplay();
            else if (sub == "mark") MarkMatchStart();
            return $"OK replay on={ReplayOn.Value} buffering={Buffering} keep={ReplayKeepSeconds()}s saving={_clipPath ?? "-"} dir={(Buffering ? _path : "-")}";
        }
        if (_h == null) return $"OK idle quality={QualityLabel()} voice={RecordVoice.Value} replay={ReplayOn.Value}";
        var info = stackalloc int[8];
        MrpNative.RecInfo(_h, info);
        double rms;
        lock (AudioLock)
        {
            rms = _energyN > 0 ? Math.Sqrt(_energy / _energyN) : 0;
            _energy = 0;
            _energyN = 0;
        }
        return $"OK {(_buffer ? "buffer" : "rec")} rms={rms:0.00000} state={info[0]} frames={info[1]} dropped={info[2]} queuedMB={info[3]} audioPeak={info[4]} ch={_channels} nv12={info[6]} us={info[7]} hr=0x{info[5]:X8} cam={(_cam ? _cam.name : "-")} size={Size()} path={_path}";
    }

#if ANDROID
    private static string Size() => $"{_w}x{_h2}";
#else
    private static string Size() => _rt ? $"{_rt.width}x{_rt.height}" : "-";
#endif

    // 最後に読んだ画面を PNG にする (上下と色の並びの確かめ)
    private static string Peek()
    {
#if ANDROID
        if (_h == null) return "ERR not recording";
        int w = _w, h = _h2;
#else
        if (_h == null || !_rt) return "ERR not recording";
        int w = _rt.width, h = _rt.height;
#endif
        var buf = new byte[w * h * 4];
        int n;
        fixed (byte* p = buf) n = MrpNative.RecPeek(_h, p, buf.Length);
        if (n == 0) return "ERR no frame yet";
        var tex = new Texture2D(w, h, TextureFormat.BGRA32, false);
        // 部品の画面は上から下・PNG にする Texture2D は下から上なので、行を逆に入れる
        var flipped = new Il2CppStructArray<byte>((long)buf.Length);
        int row = w * 4;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < row; x++)
                flipped[(h - 1 - y) * row + x] = buf[y * row + x];
        tex.LoadRawTextureData(flipped);
        tex.Apply();
        string path = Path.Combine(Folder, "peek.png");
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.Destroy(tex);
        return "OK " + path;
    }
}

// ゲームの音の出口に付ける部品 (鳴っている音を録画へ渡す・音は変えない)
public class RecordTap : MonoBehaviour
{
    public RecordTap(IntPtr ptr) : base(ptr) { }

    private void OnAudioFilterRead(Il2CppStructArray<float> data, int channels) => Recorder.OnAudio(data, channels);
}
