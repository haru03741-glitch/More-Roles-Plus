using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 移した役職の効果音。Resources/Sounds/<名前>.wav (16bit PCM) があればそれを、無ければ本編の音で代わりに鳴らす。
// DLL を軽くするため、ビルドの時に WAV を Opus に詰めた <名前>.mrps を埋める (tools/pack-sounds.ps1)。C++ の部品で戻して鳴らす
public static unsafe class PortSound
{
    private static readonly Dictionary<string, AudioClip> Cache = new();
    private static readonly HashSet<string> Missing = new();

    public static AudioClip Get(string name)
    {
        if (Cache.TryGetValue(name, out var c) && c) return c;
        if (Missing.Contains(name)) return null;
        c = Load(name);
        if (c) Cache[name] = c;
        else Missing.Add(name);
        return c;
    }

    // 自分の画面で鳴らす。at を渡すと、そこから range より遠いと聞こえない (近いほど大きい)
    public static void Play(string name, Func<AudioClip> fallback, float volume = 1f, Vector2? at = null, float range = 0f)
    {
        var sm = SoundManager.Instance;
        if (!sm) return;
        if (at is Vector2 pos && range > 0f)
        {
            var lp = PlayerControl.LocalPlayer;
            if (!lp) return;
            float d = Vector2.Distance(lp.GetTruePosition(), pos);
            if (d > range) return;
            volume *= 1f - 0.7f * (d / range);
        }
        var clip = (name != null ? Get(name) : null) ?? fallback?.Invoke();
        if (clip) sm.PlaySound(clip, false, volume, sm.SfxChannel);
    }

    // 専用の音がまだ無い時に、本編の似た音 (Fallback と同じ選び方) をそのまま鳴らす
    public static void PlayVanilla(string kind, float volume = 1f) => Play(null, () => Fallback(kind), volume);

    // 全員の画面で鳴らす (その場所から range まで聞こえる)。送った人の端末でも鳴る
    public static void PlayAll(string name, Vector2 at, float range, float volume = 1f)
    {
        AllCall.Send((name, at.x, at.y, range, volume));
        Play(name, () => Fallback(name), volume, at, range);
    }

    private static readonly RemoteCall<(string name, float x, float y, float range, float volume)> AllCall = new("PortSound.All", Route.Anyone,
        (w, m) => { w.Write(m.name); w.Write(m.x); w.Write(m.y); w.Write(m.range); w.Write(m.volume); },
        r => (r.ReadString(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => Play(m.name, () => Fallback(m.name), m.volume, FxMath.V2(m.x, m.y), m.range));

    // 名前の頭で本編の似た音を選ぶ
    public static AudioClip Fallback(string name)
    {
        var lp = PlayerControl.LocalPlayer;
        var hud = Vanilla.Hud;
        if (name.EndsWith("_alert") && ShipStatus.Instance) return ShipStatus.Instance.SabotageSound;
        if ((name.EndsWith("_boom") || name.EndsWith("_beam") || name.EndsWith("_shot")) && lp) return lp.KillSfx;
        return hud ? hud.TaskCompleteSound : null;
    }

    private static AudioClip Load(string name)
    {
        var packed = LoadPacked(name);
        if (packed) return packed;
        string res = $"MoreRolesPlus.Resources.Sounds.{name}.wav";
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        if (s == null) return null;
        try
        {
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return FromWav(ms.ToArray(), name);
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"sound {name}: {e.Message}");
            return null;
        }
    }

    private const string PackedHead = "MoreRolesPlus.Resources.Sounds.", PackedTail = ".mrps";
    internal static string PackedRes(string name) => PackedHead + name + PackedTail;
    internal static bool Cached(string name) => Cache.TryGetValue(name, out var c) && c || Missing.Contains(name);

    internal const int FullRate = 48000;

    // 高い音を含まない長い音は、粗く戻して持つ (メモリが 1/2〜1/4)。12kHz・6kHz より上の成分が全体の -49dB 以下の物だけ
    private static readonly Dictionary<string, int> Coarse = new()
    {
        ["ath_shirabe"] = 24000, ["ath_yokujo"] = 24000, ["ath_doukutsu"] = 24000,
        ["ath_tei_tokei"] = 24000, ["ath_tei_unari"] = 24000, ["ath_tei_denwa"] = 24000,
        ["ath_shirabe_h"] = 12000, ["ath_matsuri_h"] = 12000,
    };

    internal static int RateOf(string res)
    {
        int head = PackedHead.Length, tail = PackedTail.Length;
        return res.Length > head + tail && Coarse.TryGetValue(res.Substring(head, res.Length - head - tail), out int r) ? r : FullRate;
    }

    // もう鳴らさない音を捨てる (マップだけで使う長い曲など)。次に要る時は、また展開する
    internal static void Forget(string name)
    {
        if (Cache.Remove(name, out var c) && c) UnityEngine.Object.Destroy(c);
    }

    internal static void ForgetAll(string head)
    {
        Preload.CancelSounds(head);
        var names = new List<string>();
        foreach (string n in Cache.Keys) if (n.StartsWith(head, StringComparison.Ordinal)) names.Add(n);
        foreach (string n in names) Forget(n);
    }

    private const int Block = 1 << 16; // 1 度に渡す点の数。長い曲を 1 つの配列で渡すと、その分だけゲーム側のヒープが膨らんだまま戻らない
    private static Il2CppStructArray<float> _block;

    // data = ch 本が交互に並んだ点 (frames × ch 以上)
    private static AudioClip Make(string name, float* data, int frames, int ch, int rate)
    {
        var clip = AudioClip.Create("MrpSound_" + name, frames, ch, rate, false);
        long all = (long)frames * ch;
        for (long at = 0; at < all; at += Block)
        {
            int n = (int)Math.Min(Block, all - at);
            var part = n == Block ? _block ??= new Il2CppStructArray<float>((long)Block) : new Il2CppStructArray<float>((long)n);
            Buffer.MemoryCopy(data + at, (void*)Il2Array.Data(part), n * sizeof(float), n * sizeof(float));
            clip.SetData(part, (int)(at / ch));
        }
        clip.hideFlags = HideFlags.HideAndDontSave;
        return clip;
    }

    private static AudioClip LoadPacked(string name)
    {
        if (!Native.MrpNative.Loaded) return null;
        string res = PackedRes(name);
        if (Preload.Take(res) is { } ready)
        {
            try { return Make(name, (float*)ready.P, ready.W, ready.H, RateOf(res)); }
            finally { Preload.Free(ready); }
        }
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        if (s == null) return null;
        try
        {
            var b = new byte[s.Length];
            int n = 0;
            while (n < b.Length)
            {
                int r = s.Read(b, n, b.Length - n);
                if (r <= 0) break;
                n += r;
            }
            int ch = 0, frames, rate = RateOf(res);
            fixed (byte* p = b) frames = Native.MrpNative.SfxInfo(p, b.Length, &ch) / (FullRate / rate);
            if (frames <= 0 || ch < 1) return null;
            var data = (float*)System.Runtime.InteropServices.NativeMemory.Alloc((nuint)frames * (nuint)ch, sizeof(float));
            try
            {
                int got;
                fixed (byte* p = b) got = Native.MrpNative.SfxUnpack(p, b.Length, data, frames, rate);
                return got > 0 ? Make(name, data, got, ch, rate) : null;
            }
            finally { System.Runtime.InteropServices.NativeMemory.Free(data); }
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"sound {name} (packed): {e.Message}");
            return null;
        }
    }

    // RIFF/WAVE の 16bit PCM (1ch・2ch)
    private static AudioClip FromWav(byte[] b, string name)
    {
        if (b.Length < 44 || b[0] != 'R' || b[8] != 'W') return null;
        int channels = 1, rate = 44100, bits = 16, at = 12, dataAt = -1, dataLen = 0;
        while (at + 8 <= b.Length)
        {
            string id = System.Text.Encoding.ASCII.GetString(b, at, 4);
            int len = BitConverter.ToInt32(b, at + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(b, at + 10);
                rate = BitConverter.ToInt32(b, at + 12);
                bits = BitConverter.ToInt16(b, at + 22);
            }
            else if (id == "data") { dataAt = at + 8; dataLen = Math.Min(len, b.Length - dataAt); break; }
            at += 8 + len + (len & 1);
        }
        if (dataAt < 0 || bits != 16 || channels < 1) return null;
        int count = dataLen / 2;
        var data = new float[count];
        for (int i = 0; i < count; i++) data[i] = BitConverter.ToInt16(b, dataAt + i * 2) / 32768f;
        fixed (float* f = data) return Make(name, f, count / channels, channels, rate);
    }
}
