using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の音。
//   足音 = 本編の仕組み (ShipStatus.AllStepWatchers) に床の種類を足す。他の人の足音も本編と同じ聞こえ方で鳴る
//   水音 = 滝・噴き上がる湯・樋・湯の川・水車。1 種類につき音は 1 つだけ鳴らし、周りの出どころをまとめて大きさと左右を決める
//   曲   = 広場の櫓の祭囃子 (櫓から離れると消える) と、船内に流れる静かな曲。停電と会議の間は止む
// 船の揺れやエンジンの唸りは、機関のある下の階でだけ聞こえる
internal static class SkySound
{
    private const int StepEvery = 3;
    private const float FadeIn = 1.8f, FadeOut = 0.7f;           // 場面の変わり目で音が立ち上がる・消えるまでの秒
    private const float MatsuriVol = 0.55f, MatsuriNear = 4f, MatsuriFar = 17f, Indoor = 0.45f;
    private const float ShirabeVol = 0.44f, ShirabeSpa = 0.62f, ShirabeBelow = 0.2f; // 温泉と下の階では控えめに

    private sealed class Loop
    {
        public string Clip;
        public float Vol, Range;
        public AudioSource Src;
        public int QVol = -1, QPan = 99;
        public readonly List<Vector3> At = new(); // x, y, 強さ
    }

    private struct Call { public string Clip; public int Count; public float X, Y, Range, Vol, Min, Max, Next; }

    private static readonly Loop[] Loops =
    {
        new() { Clip = "ath_taki", Vol = 0.95f, Range = 15f },
        new() { Clip = "ath_waki", Vol = 0.6f, Range = 8f },
        new() { Clip = "ath_sosogi", Vol = 0.55f, Range = 8f },
        new() { Clip = "ath_nagare", Vol = 0.42f, Range = 7f },
        new() { Clip = "ath_suisha", Vol = 0.55f, Range = 8f },
        new() { Clip = "hangar_gen", Vol = 0.4f, Range = 12f },
        new() { Clip = "hangar_core", Vol = 0.36f, Range = 9f },
    };
    private static readonly Loop Matsuri = new() { Clip = "ath_matsuri" }, Shirabe = new() { Clip = "ath_shirabe" };
    private static readonly List<Call> Calls = new();
    private static readonly Dictionary<string, SoundGroup> Groups = new();
    private static readonly List<IStepWatcher> Floors = new();

    private static GameObject _host;
    private static ShipStatus _ship;
    private static Il2CppReferenceArray<IStepWatcher> _was;
    private static Vector2 _yagura;
    private static float _water, _music, _split;
    private static int _tick;
    private static float _hushAt;
    private static readonly List<AudioSource> Hushed = new();

    // Q <音> <x> <y> <強さ>
    internal static void AddSpot(string clip, float x, float y, float gain)
    {
        if (clip == "ath_matsuri") { _yagura = FxMath.V2(x, y); return; }
        foreach (var l in Loops) if (l.Clip == clip) l.At.Add(FxMath.V3(x, y, gain));
    }

    // q <音> <種類の数> <x> <y> <届く距離> <大きさ> <間の秒 短い> <長い>
    internal static void AddCall(string clip, int count, float x, float y, float range, float vol, float min, float max) =>
        Calls.Add(new Call { Clip = clip, Count = count, X = x, Y = y, Range = range, Vol = vol, Min = min, Max = max, Next = Time.time + FxMath.Range(1f, max) });

    // F <音の頭> <種類の数> <e 楕円 | r 四角> <a> <b> <c> <d>。先に足した床が優先
    internal static void AddFloor(GameObject root, string name, int count, bool oval, float a, float b, float c, float d)
    {
        if (!Groups.TryGetValue(name, out var sounds) || !sounds) Groups[name] = sounds = Group(name, count);
        var go = new GameObject("Floor") { layer = 0 };
        go.transform.SetParent(root.transform, false);
        Collider2D area;
        if (oval)
        {
            var pts = new Vector2[20];
            for (int i = 0; i < pts.Length; i++)
            {
                float t = i * 6.2831853f / pts.Length;
                pts[i] = FxMath.V2(a + c * System.MathF.Cos(t), b + d * System.MathF.Sin(t));
            }
            var poly = go.AddComponent<PolygonCollider2D>();
            poly.points = pts;
            area = poly;
        }
        else
        {
            go.transform.position = FxMath.V3((a + c) * 0.5f, (b + d) * 0.5f, 0f);
            var box = go.AddComponent<BoxCollider2D>();
            box.size = FxMath.V2(c - a, d - b);
            area = box;
        }
        area.isTrigger = true;
        var w = go.AddComponent<FootstepWatcher>();
        w.Area = area;
        w.Sounds = sounds;
        Floors.Add(new IStepWatcher(w.Pointer));
    }

    private static SoundGroup Group(string name, int n)
    {
        var g = ScriptableObject.CreateInstance<SoundGroup>();
        var clips = new Il2CppReferenceArray<AudioClip>((long)n);
        for (int i = 0; i < n; i++) clips[i] = Hearing.Clip(name + "_" + (i + 1));
        g.Clips = clips;
        return g;
    }

    // 間取りを読み終えた後
    internal static void Begin(GameObject root, ShipStatus ship)
    {
        _ship = ship;
        _was = ship.AllStepWatchers;
        int n = _was == null ? 0 : _was.Length;
        var all = new Il2CppReferenceArray<IStepWatcher>((long)(n + Floors.Count));
        for (int i = 0; i < Floors.Count; i++) all[i] = Floors[i];
        for (int i = 0; i < n; i++) all[Floors.Count + i] = _was[i];
        ship.AllStepWatchers = all;
        Hush();
        _host = new GameObject("Sound");
        _host.transform.SetParent(root.transform, false);
        foreach (var l in Loops) if (l.At.Count > 0) Preload.Sound(l.Clip);
        Preload.Sound(Matsuri.Clip);
        Preload.Sound(Shirabe.Clip);
    }

    // Athanasios.Tick から。inside = 家の中・below = 下の階・spa = 温泉テーマパーク
    internal static void Tick(bool inside, bool below, bool spa)
    {
        if (!_host || ++_tick % StepEvery != 0) return;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        if (Time.time >= _hushAt) Hush();
        float step = Time.fixedDeltaTime * StepEvery;
        bool meeting = MeetingHud.Instance || ExileController.Instance;
        _water = Toward(_water, meeting ? 0f : 1f, step);
        _music = Toward(_music, meeting || PortKit.LightsOut() ? 0f : 1f, step);
        Vector2 ear = Watch.Ear(lp);
        var set = AmongUs.Data.DataManager.Settings.Audio;
        float sfx = set.SfxVolume * _water, bgm = set.MusicVolume * _music;
        foreach (var l in Loops)
        {
            if (l.At.Count == 0) continue;
            float sum = 0f, side = 0f;
            for (int i = 0; i < l.At.Count; i++)
            {
                var p = l.At[i];
                float dx = p.x - ear.x, dy = p.y - ear.y, near = 1f - FxMath.Sqrt(dx * dx + dy * dy) / l.Range;
                if (near <= 0f) continue;
                near = near * near * p.z;
                sum += near * near;
                side += near * near * FxMath.Clamp(dx / 8f, -0.6f, 0.6f);
            }
            Set(l, l.Vol * FxMath.Min(1f, FxMath.Sqrt(sum)) * sfx, sum > 0f ? side / sum : 0f);
        }
        // 櫓に近いほど祭囃子、離れるほど船内の曲。2 つの曲は重ねずに入れ替える
        float mx = _yagura.x - ear.x, my = _yagura.y - ear.y, d = FxMath.Sqrt(mx * mx + my * my);
        float fest = below || spa ? 0f : FxMath.Clamp((MatsuriFar - d) / (MatsuriFar - MatsuriNear), 0f, 1f);
        if (inside) fest *= Indoor;
        _split = Toward(_split, fest, step * 0.5f);
        Set(Matsuri, MatsuriVol * _split * bgm, FxMath.Clamp(mx / 14f, -0.45f, 0.45f));
        float calm = 1f - _split * 1.6f;
        Set(Shirabe, calm <= 0f ? 0f : ShirabeVol * calm * (below ? ShirabeBelow : spa ? ShirabeSpa : 1f) * bgm, 0f);
        if (meeting) return;
        float now = Time.time;
        for (int i = 0; i < Calls.Count; i++)
        {
            var c = Calls[i];
            if (now < c.Next) continue;
            c.Next = now + FxMath.Range(c.Min, c.Max);
            Calls[i] = c;
            float dx = c.X - ear.x, dy = c.Y - ear.y;
            if (dx * dx + dy * dy < c.Range * c.Range)
                Hearing.At(c.Clip + "_" + (1 + (int)(FxMath.Value * 0.999f * c.Count)), c.X, c.Y, c.Range, c.Vol, pitch: FxMath.Range(0.96f, 1.04f));
        }
    }

    // 元の船の環境音 (船の唸り・部屋の機械) は、部屋を隠しても本編の音の係が鳴らし続ける。止めずに消音しておき、閉じる時に戻す。
    // 会議の後などに鳴り直した分も拾えるように、時々見直す
    private static void Hush()
    {
        _hushAt = Time.time + 2f;
        var sm = SoundManager.Instance;
        if (!sm) return;
        var amb = sm.AmbienceChannel;
        var high = sm.AmbienceHighPassChannel;
        foreach (var a in sm.GetComponents<AudioSource>())
        {
            if (!a || a.mute || !a.loop) continue;
            var g = a.outputAudioMixerGroup;
            if (!g || g != amb && g != high) continue;
            a.mute = true;
            Hushed.Add(a);
        }
    }

    private static float Toward(float v, float to, float step) =>
        v < to ? FxMath.Min(to, v + step / FadeIn) : FxMath.Max(to, v - step / FadeOut);

    private static void Set(Loop l, float vol, float pan)
    {
        int qv = (int)(vol * 256f + 0.5f), qp = (int)(pan * 16f);
        if (!l.Src)
        {
            // 聞こえる所へ来てから鳴らし始める (長い曲の展開は裏で済ませておく)
            if (qv == 0 || !PortSound.Cached(l.Clip)) return;
            var clip = Hearing.Clip(l.Clip);
            if (!clip) return;
            var s = l.Src = _host.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.clip = clip;
            s.loop = true;
            s.spatialBlend = 0f;
            s.volume = 0f;
            s.Play();
            l.QVol = 0;
            l.QPan = 99;
        }
        if (qv != l.QVol)
        {
            if (l.QVol == 0 && !l.Src.isPlaying) l.Src.Play();
            l.QVol = qv;
            l.Src.volume = qv / 256f;
        }
        if (qp != l.QPan) { l.QPan = qp; l.Src.panStereo = qp / 16f; }
    }

    internal static void Clear()
    {
        if (_ship && _was != null) _ship.AllStepWatchers = _was;
        _ship = null;
        _was = null;
        _host = null;
        foreach (var a in Hushed) if (a) a.mute = false;
        Hushed.Clear();
        foreach (var l in Loops) Drop(l);
        Drop(Matsuri);
        Drop(Shirabe);
        foreach (var g in Groups.Values) if (g) Object.Destroy(g);
        Groups.Clear();
        Floors.Clear();
        Calls.Clear();
        _water = _music = _split = 0f;
    }

    private static void Drop(Loop l)
    {
        l.At.Clear();
        l.Src = null;
        l.QVol = -1;
        l.QPan = 99;
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder($"floors={Floors.Count} hushed={Hushed.Count} music={_music:0.00} water={_water:0.00}");
        foreach (var l in Loops) if (l.At.Count > 0) sb.Append($" {l.Clip}={l.QVol}");
        return sb.Append($" matsuri={Matsuri.QVol} shirabe={Shirabe.QVol}").ToString();
    }
}
