using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx.Configuration;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Native;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Menu;

// 特別枠の役職や新しいマップを入れた版を初めて起動した時に、メニューの上へ 1 回だけ流す映像 (mp4 = H.264 + AAC を本体に埋め込む)。
// 見た印は自分の端末に残し、飛ばしても見たことにする。後から設定の「その他」でもう一度見られる。
// 映像を足す時は All に 1 行足す (新しい物を後ろへ)。まだ見ていない物が 2 つ以上あれば、いちばん新しい 1 本だけを流す。
// 絵は C++ の部品 (native/src/film.cpp) が作業スレッドで開き、主スレッドは出来たコマをテクスチャへ写すだけ。
// 画面は専用のカメラで一番手前に描く。メニューの画面だけで流し、流れている間は下のボタンを押せない
// (ロビーでは歩く・役職のキー・本編の Esc が下で動いてしまうので流さない)
internal static unsafe class LaunchFilm
{
    // 映像に重ねる名前の札。X・Y = 絵の中の位置 (0〜1・左上が原点)・High = 絵の高さに対する大きさ
    private sealed record Card(string Icon, float From, float To, float JaX, float JaY, float JaHigh, float EnX, float EnY, float EnHigh);
    private sealed record Film(string Id, int Version, Card[] Cards);

    private static readonly Film[] All =
    {
        new("duel_abyss", 1, new Card[]
        {
            new("film_duel_abyss", 1.10f, 2.92f, 0.853f, 0.5f, 0.89f, 0.734f, 0.25f, 0.389f),
            new("film_duel_samurai", 3.42f, 4.46f, 0.145f, 0.5f, 0.89f, 0.276f, 0.25f, 0.389f),
        }),
        new("athanasios", 1, new Card[]
        {
            new("film_athanasios", 8.30f, 11.56f, 0.5f, 0.14f, 0.132f, 0.5f, 0.14f, 0.132f),
            new("film_athanasios", 53.66f, 56.42f, 0.5f, 0.14f, 0.132f, 0.5f, 0.14f, 0.132f),
        }),
    };

    private const int Slots = 4, Order = 100;
    private const float MenuWait = 1.6f, FadeOut = 0.35f, SkipShown = 4f, CardIn = 0.22f, CardOut = 0.28f;
    private const float Far = 4000f; // ほかのカメラに映らない離れた所に置く

    private static ConfigEntry<string> _seen;

    private static bool _on, _started, _closing, _dying, _played; // _dying = 片付けに入った (作業スレッドが抜けるのを待っている)
    private static Film _film;
    private static float _askAt = -1f, _closeAt, _skipAt;
    private static bool _offered;

    private static Thread _worker;
    private static volatile bool _stop, _busy, _failed, _ended;
    private static volatile int _ready; // 0 = 開いている・1 = 音まで出来て絵も 1 コマ以上ある
    private static FilmInfo _info;
    private static readonly byte[][] Buf = new byte[Slots][];
    private static readonly GCHandle[] Pin = new GCHandle[Slots];
    private static readonly double[] At = new double[Slots];
    private static readonly int[] Full = new int[Slots]; // 1 = 見せる前のコマが入っている
    private static short[] _pcm;
    private static int _pcmLen, _rate, _channels;

    private static GameObject _root;
    private static Camera _cam;
    private static Texture2D _tex;
    private static Sprite _sprite, _blackSprite;
    private static SpriteRenderer _sr, _cover;
    private static readonly List<SpriteRenderer> CardSr = new();
    private static TextMeshPro _skip;
    private static AudioSource _voice;
    private static AudioClip _clip;
    private static AudioSource[] _muted = Array.Empty<AudioSource>();
    private static PassiveButtonManager _buttons; // 止めた時だけ入る
    private static long _t0;
    private static int _shown, _late;
    private static float _aspect = -1f, _frameH;

    [StructLayout(LayoutKind.Sequential)]
    private struct FilmInfo { public int W, H, Fps1000, Ms; }

    internal static bool On => _on;
    // 流している・これから流す (お知らせなどは後に出す)
    internal static bool Pending => _on || _askAt >= 0f;

    internal static void Bind(ConfigFile cfg) =>
        _seen = cfg.Bind("Seen", "LaunchFilms", "", "起動した時に流す映像のうち、もう見た物 (名前:番号 をカンマで並べる)。空にすると、次の起動でもう一度流れる");

    // ---- 見た印 ----
    private static int SeenVersion(string id)
    {
        foreach (string p in _seen.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int c = p.IndexOf(':');
            if (c > 0 && p.AsSpan(0, c).Trim().SequenceEqual(id) && int.TryParse(p.AsSpan(c + 1), out int v)) return v;
        }
        return 0;
    }

    private static void MarkAllSeen()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var f in All) sb.Append(sb.Length > 0 ? "," : "").Append(f.Id).Append(':').Append(Math.Max(f.Version, SeenVersion(f.Id)));
        string s = sb.ToString();
        if (_seen.Value != s) _seen.Value = s;
    }

    private static Film Unseen()
    {
        for (int i = All.Length - 1; i >= 0; i--) if (SeenVersion(All[i].Id) < All[i].Version) return All[i];
        return null;
    }

    // ---- 起動した時 ----
    [HarmonyPatch(typeof(MainMenuManager), nameof(MainMenuManager.Start))]
    private static class MenuStart
    {
        public static void Postfix()
        {
            // 1 回の起動で 1 度だけ。招待のリンクから開いた時は部屋へ入るのが先なので、次の起動に回す
            if (_offered) return;
            _offered = true;
            if (Net.JoinLink.Waiting) return;
            if (Unseen() == null) LaunchNotice.Ask(false);
            else _askAt = Time.unscaledTime + MenuWait;
        }
    }

    // 設定の「その他」から。いちばん新しい物を流す
    internal static void Replay() => Play(All[^1], false);

    private static bool _again; // 自分で選んで流した (お知らせも、見た後でももう一度出す)

    internal static bool CanReplay => MenuSkin.InMenu();

    private static bool Play(Film f, bool auto)
    {
        if (_on || _busy || !MrpNative.Loaded || MrpNative.FilmOpen == null) return false;
        _film = f;
        _again = !auto;
        _on = true;
        _started = _closing = _dying = _played = _failed = _ended = _stop = false;
        _ready = 0;
        _shown = -1;
        _late = 0;
        _busy = true;
        for (int i = 0; i < Slots; i++) Full[i] = 0;
        _worker = new Thread(Work) { IsBackground = true, Name = "MrpLaunchFilm" };
        _worker.Start();
        Plugin.Logger.LogInfo($"[film] open {f.Id} auto={auto}");
        return true;
    }

    // ---- 作業スレッド: ファイルへ書き出す → 絵を開く → 音を全部開く → 絵を先に何コマか作っておく ----
    private static void Work()
    {
        string path = null;
        void* h = null;
        try
        {
            path = Export(_film.Id);
            var name = System.Text.Encoding.UTF8.GetBytes(path + "\0");
            fixed (byte* p = name)
            {
                FilmInfo info;
                h = MrpNative.FilmOpen(p, &info);
                if (h == null || info.W <= 0 || info.Ms <= 0) throw new InvalidDataException("video not opened");
                _info = info;
                var pcm = new short[(info.Ms / 1000 + 2) * 48000 * 2];
                int rate, ch, n;
                fixed (short* q = pcm) n = MrpNative.FilmAudio(p, q, pcm.Length, &rate, &ch);
                if (n > 0 && rate > 0 && ch is 1 or 2) { _pcm = pcm; _pcmLen = n; _rate = rate; _channels = ch; }
            }
            int cap = _info.W * _info.H * 4;
            for (int i = 0; i < Slots; i++)
            {
                Buf[i] = new byte[cap];
                Pin[i] = GCHandle.Alloc(Buf[i], GCHandleType.Pinned);
            }
            int next = 0;
            while (!_stop)
            {
                if (Volatile.Read(ref Full[next]) != 0) { _ready = 1; Thread.Sleep(3); continue; }
                double at;
                int r = MrpNative.FilmNext(h, (byte*)Pin[next].AddrOfPinnedObject(), cap, &at);
                if (r == 0) { _ended = true; break; }
                if (r < 0) throw new InvalidDataException("frame not decoded");
                At[next] = at;
                Volatile.Write(ref Full[next], 1);
                next = (next + 1) % Slots;
            }
            _ready = 1;
        }
        catch (Exception e)
        {
            _failed = true;
            Plugin.Logger.LogWarning($"[film] {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            if (h != null) MrpNative.FilmClose(h);
            try { if (path != null) File.Delete(path); } catch { /* 次に流す時に上書きする */ }
            _busy = false;
        }
    }

    // OS の部品はファイルから読むので、流す間だけ cache に置く
    private static string Export(string id)
    {
        using var s = typeof(LaunchFilm).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Cinema.{id}.mp4") ?? throw new FileNotFoundException(id);
        Exception last = null;
        foreach (string dir in new[] { BepInEx.Paths.CachePath, Path.GetTempPath() })
        {
            try
            {
                Directory.CreateDirectory(dir);
                // 流している途中でゲームが落ちた時の残りを片付ける (ほかの窓が使っている物は消えない)
                foreach (string old in Directory.GetFiles(dir, "mrp-film-*.mp4"))
                    try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                // 2 つの窓で同時に流しても同じファイルを取り合わない
                string path = Path.Combine(dir, $"mrp-film-{Environment.ProcessId}.mp4");
                s.Position = 0;
                using (var f = File.Create(path)) s.CopyTo(f);
                return path;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { last = e; }
        }
        throw last ?? new IOException("no place");
    }

    // ---- 毎フレーム ----
    internal static void Tick()
    {
        if (!_on)
        {
            if (_askAt < 0f || Time.unscaledTime < _askAt) return;
            _askAt = -1f;
            var f = MenuSkin.InMenu() && !Net.JoinLink.Waiting ? Unseen() : null;
            if (f != null && !Play(f, true)) LaunchNotice.Ask(false);
            return;
        }
        // 待っている間や流している間に部屋へ入った時も、ここで閉じる (流し始めていなければ見た印は付けない)
        if (_dying || _failed || !MenuSkin.InMenu()) { Close(); return; }
        if (!_started)
        {
            if (_ready == 0) return;
            try { Begin(); }
            catch (Exception e) { Plugin.Logger.LogError($"[film] begin: {e}"); Close(); }
            return;
        }
        if (!_root) { Close(); return; } // 場面が替わった
        float now = Time.unscaledTime;
        if (_closing)
        {
            float k = FxMath.Clamp01((_closeAt - now) / FadeOut);
            if (k <= 0f) { Close(); return; }
            Cover(1f - k);
            if (_voice) _voice.volume = k;
            return;
        }
        double t = (System.Diagnostics.Stopwatch.GetTimestamp() - _t0) / (double)System.Diagnostics.Stopwatch.Frequency;
        Fit();
        Show(t);
        Cards((float)t);
        if (_skip)
        {
            float a = 0.7f * FxMath.Clamp01((_skipAt + SkipShown - now) / 0.6f);
            if (_skip.alpha != a) _skip.alpha = a;
        }
        bool over = _ended && Left() == 0 && (!_voice || !_voice.isPlaying || t > _info.Ms / 1000.0 + 1);
        if (Pressed(out bool any) || over) { _closing = true; _closeAt = now + FadeOut; }
        else if (any) _skipAt = now; // ほかのキーや画面を触ったら、飛ばし方をもう一度出す
    }

    private static int Left()
    {
        int n = 0;
        for (int i = 0; i < Slots; i++) n += Volatile.Read(ref Full[i]);
        return n;
    }

    // 時刻の来たコマのうち一番新しい物を見せる
    private static void Show(double t)
    {
        int best = -1;
        int from = (_shown + 1) % Slots;
        int step = 0;
        for (; step < Slots; step++)
        {
            int i = (from + step) % Slots;
            if (Volatile.Read(ref Full[i]) == 0 || At[i] > t) break;
            if (best >= 0) { Volatile.Write(ref Full[best], 0); _late++; }
            best = i;
        }
        if (best < 0) return;
        _tex.LoadRawTextureData((IntPtr)Pin[best].AddrOfPinnedObject(), _info.W * _info.H * 4);
        _tex.Apply(false);
        if (!_played) { _played = true; Cover(0f); } // 1 コマ目が出るまでは黒
        _shown = best;
        Volatile.Write(ref Full[best], 0);
    }

    // 飛ばす: PC は Space / Esc・スマホは画面を 2 回続けて触るか戻るボタン (1 回触っただけなら案内を出し直す)
    private static float _tapAt = -9f;
    private static bool Pressed(out bool any)
    {
        any = false;
        if (Input.GetKeyDown(KeyCode.Escape)) return true; // スマホの戻るボタンもこれ
        if (OperatingSystem.IsAndroid())
        {
            bool tap = false;
            for (int i = 0; i < Input.touchCount; i++) if (Input.GetTouch(i).phase == TouchPhase.Began) tap = true;
            if (!tap) return false;
            any = true;
            bool twice = Time.unscaledTime - _tapAt < 0.6f;
            _tapAt = Time.unscaledTime;
            return twice;
        }
        if (Input.GetKeyDown(KeyCode.Space)) return true;
        any = Input.anyKeyDown;
        return false;
    }

    // ---- 画面 ----
    private static void Begin()
    {
        Lang.Refresh();
        _root = new GameObject("MrpLaunchFilm");
        _root.transform.position = FxMath.V3(Far, Far, 0f);
        var camGo = new GameObject("Camera");
        camGo.transform.SetParent(_root.transform, false);
        camGo.transform.localPosition = FxMath.V3(0f, 0f, -10f);
        _cam = camGo.AddComponent<Camera>();
        _cam.orthographic = true;
        _cam.orthographicSize = 3f;
        _cam.nearClipPlane = 0.1f;
        _cam.farClipPlane = 40f;
        _cam.clearFlags = CameraClearFlags.SolidColor;
        _cam.backgroundColor = Color.black;
        _cam.depth = 100f;

        _tex = new Texture2D(_info.W, _info.H, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        _sprite = Sprite.Create(_tex, new Rect(0, 0, _info.W, _info.H), FxMath.V2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        _sr = Layer("Picture", _sprite, 0f, Order);
        foreach (var c in _film.Cards)
        {
            var sp = ButtonIcons.Load($"{c.Icon}_{(Lang.IsJapanese ? "ja" : "en")}", 100f, FxMath.V2(0.5f, 0.5f));
            var sr = Layer(c.Icon, sp, -1f, Order + 1);
            sr.enabled = false;
            CardSr.Add(sr);
        }
        if (!_blackSprite) _blackSprite = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpFilmBlack");
        _cover = Layer("Cover", _blackSprite, -3f, Order + 3);
        MakeSkip();
        _aspect = -1f;
        Fit();
        Cover(1f);

        // 下のメニューを押せないようにする
        var pbm = PassiveButtonManager.InstanceExists ? PassiveButtonManager.Instance : null;
        if (pbm && pbm.enabled) { pbm.enabled = false; _buttons = pbm; }

        StartSound();
        _t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        Show(0.0);
        _started = true;
        _skipAt = Time.unscaledTime;
        Plugin.Logger.LogInfo($"[film] play {_film.Id} {_info.W}x{_info.H} {_info.Ms} ms audio={_pcmLen}/{_rate}/{_channels}");
    }

    private static SpriteRenderer Layer(string name, Sprite sprite, float z, int order)
    {
        var go = new GameObject(name);
        go.transform.SetParent(_root.transform, false);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.sortingOrder = order;
        return sr;
    }

    private static void MakeSkip()
    {
        // 字の書体はメニューにある物を借りる
        TextMeshPro src = null;
        foreach (var t in UnityEngine.Object.FindObjectsOfType<TextMeshPro>()) if (t && t.font) { src = t; break; }
        if (!src) return;
        var go = new GameObject("Skip");
        go.transform.SetParent(_root.transform, false);
        _skip = go.AddComponent<TextMeshPro>();
        _skip.font = src.font;
        _skip.fontSize = 1.5f;
        _skip.alignment = TextAlignmentOptions.Right;
        _skip.enableWordWrapping = false;
        _skip.rectTransform.sizeDelta = FxMath.V2(6f, 0.4f);
        _skip.sortingOrder = Order + 2;
        _skip.color = Color.white;
        _skip.text = new Text(OperatingSystem.IsAndroid() ? "LaunchFilm.SkipTouch" : "LaunchFilm.Skip");
    }

    // 画面の形が変わった時だけ: 16:9 の絵を全部見える大きさで真ん中に (余りは黒)
    private static void Fit()
    {
        float a = _cam.aspect;
        if (a == _aspect || a <= 0f) return;
        _aspect = a;
        float sh = 6f, sw = sh * a, pw = _info.W / 100f, ph = _info.H / 100f;
        float k = FxMath.Min(sw / pw, sh / ph);
        _sr.transform.localScale = FxMath.V3(k, k, 1f);
        _frameH = ph * k;
        float fw = pw * k;
        var b = _blackSprite.bounds.size;
        _cover.transform.localScale = FxMath.V3((sw + 1f) / b.x, (sh + 1f) / b.y, 1f);
        if (_skip) _skip.transform.localPosition = FxMath.V3(fw / 2f - 3.2f, -_frameH / 2f + 0.26f, -2f);
        for (int i = 0; i < CardSr.Count; i++)
        {
            var c = _film.Cards[i];
            bool ja = Lang.IsJapanese;
            float s = (ja ? c.JaHigh : c.EnHigh) * _frameH / CardSr[i].sprite.bounds.size.y;
            CardSr[i].transform.localScale = FxMath.V3(s, s, 1f);
        }
    }

    // 札: ふっと現れてゆっくり流れ、消える
    private static void Cards(float t)
    {
        for (int i = 0; i < CardSr.Count; i++)
        {
            var c = _film.Cards[i];
            var sr = CardSr[i];
            bool on = t >= c.From && t < c.To;
            if (sr.enabled != on) sr.enabled = on;
            if (!on) continue;
            bool ja = Lang.IsJapanese;
            float a = FxMath.Min(FxMath.Clamp01((t - c.From) / CardIn), FxMath.Clamp01((c.To - t) / CardOut));
            float x = ja ? c.JaX : c.EnX, y = ja ? c.JaY : c.EnY, w = _frameH * _info.W / _info.H;
            float slide = (1f - FxMath.Clamp01((t - c.From) / CardIn)) * 0.02f + (t - c.From) * 0.006f;
            sr.color = FxMath.Rgba(1f, 1f, 1f, a);
            sr.transform.localPosition = FxMath.V3((x - 0.5f) * w, (0.5f - y + slide) * _frameH, -1f);
        }
    }

    private static float _coverA = -1f;
    private static void Cover(float a)
    {
        if (a == _coverA || !_cover) return;
        _coverA = a;
        _cover.enabled = a > 0f;
        _cover.color = FxMath.Rgba(0f, 0f, 0f, a);
    }

    // ---- 音 ----
    private static void StartSound()
    {
        if (_pcm == null) return;
        var data = new Il2CppStructArray<float>((long)_pcmLen);
        float* d = (float*)((byte*)data.Pointer + 4 * IntPtr.Size);
        for (int i = 0; i < _pcmLen; i++) d[i] = _pcm[i] / 32768f;
        _pcm = null;
        _clip = AudioClip.Create("MrpLaunchFilm", _pcmLen / _channels, _channels, _rate, false);
        _clip.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _clip.SetData(data, 0);
        // 流れている間はメニューやロビーの曲を止める
        var list = new List<AudioSource>();
        foreach (var s in UnityEngine.Object.FindObjectsOfType<AudioSource>())
        {
            if (!s || s.mute || !s.isPlaying) continue;
            s.mute = true;
            list.Add(s);
        }
        _muted = list.ToArray();
        _voice = _root.AddComponent<AudioSource>();
        _voice.playOnAwake = false;
        _voice.spatialBlend = 0f;
        if (SoundManager.Instance) _voice.outputAudioMixerGroup = SoundManager.Instance.SfxChannel;
        _voice.clip = _clip;
        _voice.Play();
    }

    // ---- 片付ける ----
    private static void Close()
    {
        if (!_on) return;
        _stop = true;
        if (!_dying)
        {
            // メニューの音とボタンと画面は、作業スレッドを待たずにすぐ戻す
            _dying = true;
            foreach (var s in _muted) if (s) s.mute = false;
            _muted = Array.Empty<AudioSource>();
            if (_buttons) _buttons.enabled = true;
            _buttons = null;
            if (_root) UnityEngine.Object.Destroy(_root);
            _root = null;
        }
        if (_busy) return; // 置き場は、開いている途中の作業スレッドが抜けてから手放す (次のフレームにもう一度)
        _on = _dying = false;
        _worker = null;
        for (int i = 0; i < Slots; i++)
        {
            if (Pin[i].IsAllocated) Pin[i].Free();
            Buf[i] = null;
        }
        _pcm = null;
        if (_sprite) UnityEngine.Object.Destroy(_sprite);
        if (_tex) UnityEngine.Object.Destroy(_tex);
        if (_clip) UnityEngine.Object.Destroy(_clip);
        _cam = null;
        _sprite = null;
        _tex = null;
        _clip = null;
        _voice = null;
        _skip = null;
        _sr = _cover = null;
        _coverA = -1f;
        CardSr.Clear();
        // 絵が 1 コマも出なかった時は印を付けない (次の起動でもう一度試す)
        if (_played) MarkAllSeen();
        LaunchNotice.Ask(_again && _film.Id == "duel_abyss"); // 絵のお知らせ (着せ替えの配布) は対決の映像の続き
        Plugin.Logger.LogInfo($"[film] close {_film.Id} played={_played} late={_late}");
    }

    static LaunchFilm()
    {
        Bridge.TestBridge.Register("film", "[play | skip | reset] 起動した時の映像: 状態 / 流す / 飛ばす / 見た印を消す", (args, reply) =>
        {
            string a = args.Trim();
            if (a == "play") { reply(Play(All[^1], false) ? "OK film play" : "ERR film not started"); return; }
            if (a == "skip") { if (_on && _started) { _closing = true; _closeAt = Time.unscaledTime + FadeOut; } reply("OK film skip"); return; }
            if (a == "reset") { _seen.Value = ""; reply("OK film reset"); return; }
            double t = _started && _on ? (System.Diagnostics.Stopwatch.GetTimestamp() - _t0) / (double)System.Diagnostics.Stopwatch.Frequency : -1;
            reply($"OK film on={_on} started={_started} ready={_ready} t={t:F2} late={_late} failed={_failed} audio={(_voice && _voice.isPlaying)} seen='{_seen.Value}'");
        });
    }
}
