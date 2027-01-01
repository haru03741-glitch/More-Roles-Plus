using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の音。
//   足音 = 本編の仕組み (ShipStatus.AllStepWatchers) に床の種類を足す。他の人の足音も本編と同じ聞こえ方で鳴る
//   水音 = 滝・噴き上がる湯・樋・湯の川・水車。1 種類につき音は 1 つだけ鳴らし、周りの出どころをまとめて大きさと左右を決める
//   響き = 大浴場と洞窟風呂では、近い水の音 (直接の音) と別に、壁で返って満ちる音を重ねる。直接の音は離れると消え、響きはどこでもほぼ同じに残る。
//          足音にも余韻を付け、天井からは滴が落ちる
//   汽笛 = 試合が始まり、動けるようになった時に 1 回。船のどこにいても同じ大きさ。館内の曲と同じ旋律なので、吹き終わるまで曲は始めない
//   曲   = 広場の櫓の祭囃子と、館内放送の静かな曲。どちらも出どころ (櫓・壁と柱のスピーカー) に近いほど大きくはっきり、
//          離れるほど響きだけになる。壁や屋根を挟むとこもる。停電と会議の間は止む
// 船の揺れやエンジンの唸りは、機関のある下の階でだけ聞こえる
internal static class SkySound
{
    private const int StepEvery = 3;
    private const float FadeIn = 1.8f, FadeOut = 0.7f;           // 場面の変わり目で音が立ち上がる・消えるまでの秒
    private const float MatsuriVol = 0.6f, MatsuriRoom = 0.3f, MatsuriNear = 3.5f, MatsuriFar = 11f; // 柱のスピーカーの手前で館内の曲へ替わる
    private const float MatsuriHalf = 5f;                        // 櫓からこの距離で、直接の音の力が半分になる
    private const float SpeakerVol = 1f, SpeakerHalf = 2.1f, SpeakerFar = 11f; // スピーカーの直接の音
    private const float ShirabeRoom = 0.2f, ShirabeBelow = 0.45f; // 館内に回り込んだ曲・下の階では控えめに
    private const float AirVol = 1.7f;                           // 停電の間の館内放送
    private const float Mount = 1.4f;                            // スピーカーの掛かった柱の太さ
    private const float WallNear = 0.22f;                        // 壁を挟んだスピーカーの直接の音
    private const float RoofNear = 0.3f, RoofRoom = 0.7f;        // 家の中で聞く、外の直接の音と響き
    private const float DomeVol = 0.5f, DomeLeak = 0.4f, DomeFar = 7f; // 大浴場の響き・浴場の外へ漏れる割合と届く所
    private const float CaveVol = 0.75f, CaveFar = 4f;
    private const float Ease = 1.6f;                             // 響きの移り変わり (1/秒)
    private const float TailVol = 0.34f, TailRange = 9f;         // 足音の余韻
    private const float HornVol = 0.42f, HornRing = 4.4f, HornWait = 30f; // 汽笛の大きさ・余韻が引いて曲を始めてよくなるまでの秒・イントロの始まりと終わりを待つ上限
    private const int Shots = 6;
    private const float KeepSec = 40f;                           // 聞こえなくなってから、展開した音を持っておく秒

    private sealed class Loop
    {
        public string Clip;
        public float Vol, Range;
        public AudioSource Src;
        public int QVol = -1, QPan = 99;
        public bool Asked;                        // 裏での展開を頼んである
        public float QuietAt = -1f, LeftAt = -1f; // 聞こえなくなった時刻・音を手放した時刻
        public float LeftSec;                     // 手放した時に鳴らしていた所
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
    // 同じ曲の、響きだけの音。直接の音と同じ所を鳴らし続け、大きさの比だけを変える
    private static readonly Loop MatsuriH = new() { Clip = "ath_matsuri_h" }, ShirabeH = new() { Clip = "ath_shirabe_h" };
    private static readonly Loop[] Music = { Matsuri, Shirabe, MatsuriH, ShirabeH };
    private static int _turn = 100;
    private static readonly Loop Dome = new() { Clip = "ath_yokujo" }, Cave = new() { Clip = "ath_doukutsu" };

    private sealed class Speaker { public float X, Y, Open = 1f; } // Open = 壁に遮られていない割合 (1 = 見通せる)
    private static readonly List<Speaker> Speakers = new();
    private static readonly List<Rect> Domes = new(), Caves = new();
    private static readonly AudioSource[] Shot = new AudioSource[Shots];
    private static readonly bool[] InBath = new bool[256];
    private static readonly string[] TailKinds = { "ath_zabu", "ath_ishi", "ath_ita" };
    private static int _shot, _probe, _steps;
    private static float _dome, _cave, _roof = 1f, _dripAt, _tailAt;
    private static bool _inside;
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
    private static AudioSource _horn;
    private static bool _hornDone, _introSeen;
    private static float _hornEnd, _hornBy;
    private static readonly List<AudioSource> Hushed = new();

    // Q <音> <x> <y> <強さ>
    internal static void AddSpot(string clip, float x, float y, float gain)
    {
        if (clip == "ath_matsuri") { _yagura = FxMath.V2(x, y); return; }
        if (clip == "ath_shirabe") { Speakers.Add(new Speaker { X = x, Y = y }); return; }
        foreach (var l in Loops) if (l.Clip == clip) l.At.Add(FxMath.V3(x, y, gain));
    }

    // q <音> <種類の数> <x> <y> <届く距離> <大きさ> <間の秒 短い> <長い>
    internal static void AddCall(string clip, int count, float x, float y, float range, float vol, float min, float max) =>
        Calls.Add(new Call { Clip = clip, Count = count, X = x, Y = y, Range = range, Vol = vol, Min = min, Max = max, Next = Time.time + FxMath.Range(1f, max) });

    // Y <h 大浴場 | c 洞窟> <x0> <y0> <x1> <y1>。響く所
    internal static void AddRoom(bool cave, float x0, float y0, float x1, float y1) => (cave ? Caves : Domes).Add(new Rect(x0, y0, x1 - x0, y1 - y0));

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
        Preload.Sound("ath_kiteki");
        for (int i = 0; i < Shots; i++)
        {
            var s = Shot[i] = _host.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.spatialBlend = 0f;
        }
        _dripAt = Time.time + 3f;
        _hornBy = Time.time + HornWait;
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
        bool horn = Horn(lp, meeting);
        _music = Toward(_music, meeting || horn || SkyDark.On ? 0f : 1f, step);
        Turn(SkyDark.Tape);
        Vector2 ear = Watch.Ear(lp);
        // 響きのある所。洞窟は屋根が開く家と同じ仕組みなので、家より先に見る
        float cave = Near(Caves, ear, CaveFar), dome = Near(Domes, ear, DomeFar);
        bool inCave = cave >= 1f;
        _inside = inside && !inCave;
        float k = FxMath.Min(1f, Ease * step);
        _cave += ((inCave ? 1f : cave * cave * 0.35f) - _cave) * k;
        _dome += ((inCave ? 0.25f : dome >= 1f ? 1f : dome * dome * DomeLeak) - _dome) * k;
        _roof += ((_inside ? 0f : 1f) - _roof) * FxMath.Min(1f, 3f * k);
        float roofNear = RoofNear + (1f - RoofNear) * _roof, roofRoom = RoofRoom + (1f - RoofRoom) * _roof;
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
            Set(l, l.Vol * FxMath.Min(1f, FxMath.Sqrt(sum)) * sfx * (below ? 1f : roofNear), sum > 0f ? side / sum : 0f);
        }
        float hall = below ? 0f : roofRoom * roofRoom;
        Set(Dome, DomeVol * _dome * hall * sfx, 0f);
        Set(Cave, below ? 0f : CaveVol * _cave * sfx, 0f);
        // 櫓に近いほど祭囃子、離れるほど館内の曲。2 つの曲は重ねずに入れ替える
        float mx = _yagura.x - ear.x, my = _yagura.y - ear.y, d = FxMath.Sqrt(mx * mx + my * my);
        float fest = below || spa ? 0f : FxMath.Clamp((MatsuriFar - d) / (MatsuriFar - MatsuriNear), 0f, 1f);
        _split = Toward(_split, fest, step * 0.5f);
        float m = d / MatsuriHalf, direct = FxMath.Sqrt(1f / (1f + m * m));
        Set(Matsuri, MatsuriVol * _split * direct * roofNear * bgm, FxMath.Clamp(mx / 10f, -0.6f, 0.6f));
        Set(MatsuriH, MatsuriRoom * FxMath.Sqrt(_split) * (1f - 0.5f * direct) * roofRoom * bgm, FxMath.Clamp(mx / 30f, -0.2f, 0.2f), Matsuri);
        float calm = FxMath.Max(0f, 1f - _split * 1.6f) * bgm;
        float near1 = Direct(ear, out float pan);
        Set(Shirabe, SpeakerVol * near1 * roofNear * calm, pan);
        // 停電の間は、館内のどこかで流れている分だけがかすかに聞こえる
        Set(ShirabeH, ShirabeRoom * roofRoom * (below ? ShirabeBelow : 1f) * FxMath.Max(calm, SkyDark.Broadcast * AirVol * set.MusicVolume), pan * 0.3f, Shirabe);
        if (meeting) return;
        float now = Time.time;
        Drip(now, ear, inCave, dome >= 1f && !_inside);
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

    // 出航の汽笛。戻り値 = 曲を待たせる間 (イントロの前と間・吹き終わるまで)。途中で会議になったら止める
    private static bool Horn(PlayerControl lp, bool meeting)
    {
        if (!_hornDone)
        {
            // 練習にはイントロが無い。途中から入り直した人には鳴らさない
            bool practice = AmongUsClient.Instance && AmongUsClient.Instance.NetworkMode == NetworkModes.FreePlay;
            // 終わりは「動けるようになった」で見る。IntroCutscene.Instance と操作のボタンは、イントロの頭ではまだ当てにならない
            bool sailing = lp.CanMove && (practice || Spectate.IntroStarted);
            if (meeting) return false;
            if (Spectate.IntroStarted && !_introSeen) { _introSeen = true; _hornBy = Time.time + HornWait; }
            if (!sailing)
            {
                bool late = Time.time >= _hornBy;
                if (late && _introSeen) _hornDone = true; // 動けないまま時間が過ぎた。間の抜けた頃には鳴らさない
                return !late;
            }
            _hornDone = true;
            var clip = Hearing.Clip("ath_kiteki");
            if (!clip) return false;
            _horn = _host.AddComponent<AudioSource>();
            _horn.playOnAwake = false;
            _horn.spatialBlend = 0f;
            _horn.clip = clip;
            _horn.volume = HornVol * AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
            _horn.Play();
            _hornEnd = Time.time + HornRing;
        }
        if (Time.time >= _hornEnd) return false;
        if (!meeting) return true;
        if (_horn) _horn.Stop();
        _hornEnd = 0f;
        return false;
    }

    // 四角の並びへの近さ (中 = 1・far 離れると 0)
    private static float Near(List<Rect> list, Vector2 p, float far)
    {
        float best = 0f;
        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i];
            float dx = FxMath.Max(0f, FxMath.Max(r.xMin - p.x, p.x - r.xMax)), dy = FxMath.Max(0f, FxMath.Max(r.yMin - p.y, p.y - r.yMax));
            best = FxMath.Max(best, 1f - FxMath.Sqrt(dx * dx + dy * dy) / far);
        }
        return best;
    }

    // スピーカーから直接届く音の大きさと左右。壁に遮られているかは、1 回に 1 台ずつ見直す
    private static float Direct(Vector2 ear, out float pan)
    {
        pan = 0f;
        int n = Speakers.Count;
        if (n == 0) return 0f;
        float sum = 0f, side = 0f;
        _probe = (_probe + 1) % n;
        for (int i = 0; i < n; i++)
        {
            var s = Speakers[i];
            float dx = s.X - ear.x, dy = s.Y - ear.y, d2 = dx * dx + dy * dy;
            if (d2 > SpeakerFar * SpeakerFar) continue;
            if (i == _probe || d2 < Mount * Mount * 4f)
            {
                // 自分の掛かっている柱や壁の角を「間の壁」に数えないように、手前の点までを見る
                float d = FxMath.Sqrt(d2), cut = d > Mount ? (d - Mount) / d : 0f;
                bool wall = cut > 0f && BreakNoise.WallBetween(ear, FxMath.V2(ear.x + dx * cut, ear.y + dy * cut));
                s.Open += ((wall ? WallNear : 1f) - s.Open) * (i == _probe ? 0.7f : 0.2f);
            }
            float edge = 1f - FxMath.Sqrt(d2) / SpeakerFar;
            float p = s.Open * s.Open * FxMath.Min(1f, edge * 3f) / (1f + d2 / (SpeakerHalf * SpeakerHalf));
            sum += p;
            side += p * FxMath.Clamp(dx / 6f, -0.7f, 0.7f);
        }
        if (sum <= 0f) return 0f;
        pan = side / sum;
        return FxMath.Min(1f, FxMath.Sqrt(sum));
    }

    // 天井から落ちる滴。洞窟の中ほどよく落ちる
    private static void Drip(float now, Vector2 ear, bool cave, bool dome)
    {
        if (now < _dripAt) return;
        _dripAt = now + (cave ? FxMath.Range(0.9f, 3.2f) : FxMath.Range(2.5f, 7f));
        if (!cave && !dome) return;
        float dx = FxMath.Range(-5f, 5f), dy = FxMath.Range(-3.5f, 3.5f);
        One((cave ? "ath_shizuku_c_" : "ath_shizuku_") + FxMath.Clamp((int)(FxMath.Value * 4f) + 1, 1, 4), FxMath.V2(ear.x + dx, ear.y + dy), 9f, cave ? 0.42f : 0.26f, FxMath.Range(0.9f, 1.1f));
    }

    // (at) で 1 回鳴らす。壁の音などと取り合わないよう、自前の係で鳴らす
    private static void One(string name, Vector2 at, float range, float vol, float pitch)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!_host || !lp || MeetingHud.Instance) return;
        Vector2 ear = Watch.Ear(lp);
        float dx = at.x - ear.x, dy = at.y - ear.y, near = 1f - FxMath.Sqrt(dx * dx + dy * dy) / range;
        if (near <= 0f) return;
        var clip = Hearing.Clip(name);
        var s = Shot[_shot = (_shot + 1) % Shots];
        if (!clip || !s) return;
        s.Stop();
        s.clip = clip;
        s.volume = vol * near * AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
        s.panStereo = FxMath.Clamp(dx / 8f, -0.6f, 0.6f);
        s.pitch = pitch;
        s.Play();
    }

    // 人が湯へ入った時 (WaterLeak が 0.1 秒ごとに全員の足元を見て呼ぶ)
    internal static void Wade(PlayerControl pc, bool inBath, Vector2 at)
    {
        byte id = pc.PlayerId;
        if (inBath == InBath[id]) return;
        InBath[id] = inBath;
        if (inBath && !pc.inVent && Hearing.CanHear(PlayerControl.LocalPlayer, pc, Ears.All)) One("ath_hairu_" + (1 + (int)(FxMath.Value * 1.99f)), at, 10f, 0.5f, FxMath.Range(0.95f, 1.06f));
    }

    // 本編が足音を 1 回鳴らした後。響く所では余韻を重ねる (本編の足音は次の 1 歩で切れるので、余韻は別に鳴らす)
    internal static void Stepped(PlayerControl pc)
    {
        if (!_host || !pc || !pc.FootSteps) return;
        Vector2 at = pc.GetTruePosition();
        bool cave = Near(Caves, at, 0.01f) >= 1f;
        bool empty = !cave && pc.AmOwner && SkyDark.Echo; // 灯りも曲も消えた船では、自分の足音の余韻だけが残る
        if (!cave && !empty && (Near(Domes, at, 0.01f) < 1f || pc.AmOwner && _inside)) return;
        bool mine = pc.AmOwner;
        if (!mine && (Time.time < _tailAt || !Hearing.CanHear(PlayerControl.LocalPlayer, pc, Ears.All))) return;
        var clip = pc.FootSteps.clip;
        string name = clip ? clip.name : null;
        if (name == null) return;
        if (empty && (name.Contains("ath_ki") || name.Contains("ath_juu") || name.Contains("ath_tatami"))) name = "ath_ita";
        if (name.Contains("ath_tama")) name = "ath_ishi"; // 玉石の余韻は石と同じ
        foreach (string kind in TailKinds)
        {
            if (cave && kind == "ath_ita" || !name.Contains(kind)) continue;
            if (!mine) _tailAt = Time.time + 0.18f;
            _steps++;
            One(kind + (cave ? "_c_" : "_h_") + (1 + (int)(FxMath.Value * 2.99f)), at, TailRange, mine ? TailVol : TailVol * 0.8f, FxMath.Range(0.95f, 1.05f));
            return;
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

    // mate = 同じ曲の直接の音。鳴らし始める所を合わせる
    private static void Set(Loop l, float vol, float pan, Loop mate = null)
    {
        int qv = (int)(vol * 256f + 0.5f), qp = (int)(pan * 16f);
        if (!l.Src)
        {
            // 聞こえる所へ来てから裏で展開して、できたら鳴らし始める。長い音を全部持っておくと 60MB を超える
            if (qv == 0)
            {
                // 展開している間に聞こえなくなった
                if (l.Asked && PortSound.Cached(l.Clip)) { l.Asked = false; PortSound.Forget(l.Clip); }
                return;
            }
            if (!PortSound.Cached(l.Clip))
            {
                if (!l.Asked) { l.Asked = true; Preload.Sound(l.Clip); }
                return;
            }
            l.Asked = false;
            var clip = Hearing.Clip(l.Clip);
            if (!clip) return;
            var s = l.Src = _host.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.clip = clip;
            s.loop = true;
            s.spatialBlend = 0f;
            s.volume = 0f;
            if (System.Array.IndexOf(Music, l) >= 0) s.pitch = _turn / 100f;
            s.Play();
            if (mate != null && mate.Src) Align(s, mate.Src);
            else if (Mate(l) is { } h && h.Src) Align(s, h.Src);
            else if (l.LeftAt >= 0f && clip.length > 0f) s.time = (l.LeftSec + Time.time - l.LeftAt) % clip.length; // 聞こえない間も鳴り続けていた所から
            l.LeftAt = -1f;
            l.QVol = 0;
            l.QPan = 99;
        }
        if (qv > 0) l.QuietAt = -1f;
        else if (l.QuietAt < 0f) l.QuietAt = Time.time;
        else if (Time.time - l.QuietAt > KeepSec) { Leave(l); return; }
        if (qv != l.QVol)
        {
            if (l.QVol == 0 && !l.Src.isPlaying) l.Src.Play();
            l.QVol = qv;
            l.Src.volume = qv / 256f;
        }
        if (qp != l.QPan) { l.QPan = qp; l.Src.panStereo = qp / 16f; }
    }

    // 同じ曲の別の音と、鳴らしている所をそろえる (展開の細かさが違うので、点の数で換算する)
    private static void Align(AudioSource s, AudioSource to) =>
        s.timeSamples = (int)System.Math.Min((long)to.timeSamples * s.clip.frequency / to.clip.frequency, s.clip.samples - 1);

    // しばらく聞こえない音を手放す
    private static void Leave(Loop l)
    {
        l.LeftSec = l.Src.time;
        l.LeftAt = Time.time;
        l.Src.Stop();
        Object.Destroy(l.Src);
        l.Src = null;
        l.QVol = -1;
        l.QPan = 99;
        l.QuietAt = -1f;
        PortSound.Forget(l.Clip);
    }

    // 曲の回る速さ。直接の音と響きがずれないよう、4 つともそろえて変える
    private static void Turn(float pitch)
    {
        int q = (int)(pitch * 100f + 0.5f);
        if (q == _turn) return;
        _turn = q;
        foreach (var l in Music) if (l.Src) l.Src.pitch = q / 100f;
    }

    private static Loop Mate(Loop l) => l == Matsuri ? MatsuriH : l == Shirabe ? ShirabeH : null;

    internal static void Clear()
    {
        if (_ship && _was != null) _ship.AllStepWatchers = _was;
        _ship = null;
        _was = null;
        _host = null;
        foreach (var a in Hushed) if (a) a.mute = false;
        Hushed.Clear();
        foreach (var l in Loops) Drop(l);
        foreach (var l in new[] { Matsuri, Shirabe, MatsuriH, ShirabeH, Dome, Cave }) Drop(l);
        System.Array.Clear(Shot);
        System.Array.Clear(InBath);
        Speakers.Clear();
        Domes.Clear();
        Caves.Clear();
        _dome = _cave = 0f;
        _roof = 1f;
        _inside = false;
        foreach (var g in Groups.Values) if (g) Object.Destroy(g);
        Groups.Clear();
        Floors.Clear();
        Calls.Clear();
        _water = _music = _split = _hornEnd = 0f;
        _horn = null;
        _hornDone = _introSeen = false;
        _turn = 100;
        PortSound.ForgetAll("ath_"); // この船だけの音は、ほかのマップの間は持たない
    }

    private static void Drop(Loop l)
    {
        l.At.Clear();
        l.Src = null;
        l.QVol = -1;
        l.QPan = 99;
        l.Asked = false;
        l.QuietAt = l.LeftAt = -1f;
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder($"floors={Floors.Count} hushed={Hushed.Count} horn={(_hornDone ? _horn && _horn.isPlaying ? "playing" : "done" : "armed")} music={_music:0.00} water={_water:0.00}");
        foreach (var l in Loops) if (l.At.Count > 0) sb.Append($" {l.Clip}={l.QVol}");
        int open = 0;
        foreach (var s in Speakers) if (s.Open > 0.6f) open++;
        string lag = Shirabe.Src && ShirabeH.Src ? $"{(Shirabe.Src.time - ShirabeH.Src.time) * 1000f:0.0}ms" : "-";
        return sb.Append($" matsuri={Matsuri.QVol}/{MatsuriH.QVol} shirabe={Shirabe.QVol}/{ShirabeH.QVol} pan={Shirabe.QPan} lag={lag} speakers={open}/{Speakers.Count} dome={Dome.QVol} cave={Cave.QVol} roof={_roof:0.00} tails={_steps}").ToString();
    }
}

[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.PlayStepSound))]
internal static class SkyStepTail
{
    public static void Postfix(PlayerControl __instance)
    {
        if (Athanasios.On) SkySound.Stepped(__instance);
    }
}
