using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の停電。視界が狭まるのは本編のままで、その上に灯りと音の変化を重ねる。
//   0 秒     大きな開閉器の落ちる音。灯りが一度沈み、すぐに全部消える。館内の曲は電気が抜けるように下がって止まる
//   3 秒〜   壁の赤い表示灯だけが、数秒かけて灯る。ガラスの外の宇宙は赤く沈み、流れていた星がゆっくり止まる
//   10 秒〜  誰もいない家の障子や客室の窓が、1 つずつ音もなく灯る。画面に入っていない窓は、いつの間にか消えたり点いたりする
//   その後   止まったはずの館内放送が、遠くで少し低く流れて途切れる。茶の間の黒電話が鳴り、途中で切れる
// 灯りの明滅はしない (赤い灯りは十数秒の周期でわずかに強弱するだけ)。人の影・足音・声のような、遊びの手がかりと紛れる物も出さない。
// どの端末も配電盤の状態だけを見て自分の画面に出す (通信は無い)。窓と放送と電話の頃合いは人ごとに違う。
// 時戻しの逆再生では、0.1 秒ごとの控えを逆にたどって、灯りも星も見えていたとおりに戻す
internal static class SkyDark
{
    private const float OverZ = 0.1f;               // 視界の影の板より、これだけ手前
    private const float SagAt = 0.12f, SagTo = 0.6f, OutAt = 0.75f, OutSec = 0.35f; // 一度沈む・消える
    private const float RedAt = 3f, RedSec = 6f, WindowAt = 10f, WindowSec = 2.5f, SkySec = 25f, StillSec = 12f;
    private const float BackSec = 1.1f;             // 直ってから、灯りが戻りきるまで
    private const float ClearMix = 0.72f;           // 視界の狭まらない人の画面での効き
    private const int Near = 4;                     // 一度に出せる窓の数 (画面に入っている物から)
    private const float LampPpu = 120f, LampLift = 0.9f; // 表示灯の絵の細かさ・床からの高さ

    private static readonly Color Ambient = new(0.36f, 0.31f, 0.40f), Red = new(1.9f, 0.26f, 0.16f), Warm = new(1.6f, 1.2f, 0.72f), Dusk = new(0.95f, 0.38f, 0.28f);

    private sealed class Window { public float X, Y, R, Now, Want, Next; }

    private static readonly List<Window> Windows = new();
    private static readonly List<SpriteRenderer> Lamps = new();
    private static readonly int[] WinIds = new int[Near];
    private static readonly Window[] Shown = new Window[Near];
    private static Sprite _lampOff, _lampOn;
    private static SpriteRenderer _over;
    private static Material _mat;
    private static int _levelId, _roomId, _roomOnId, _mixId, _tick;
    private static bool _dark, _lit, _ringing;
    private static float _since, _mix, _red, _sky, _roomOn, _flow = 1f, _drift;
    private static Vector4 _room;
    private static float _clear = 1f, _sfx = 1f, _viewX = 5.4f, _viewY = 3f; // 見通しの残し方・効果音の大きさ・画面の半分の広さ (5 回に 1 回だけ読む)
    private static readonly float[] Sent = new float[Near + 4];              // 前に渡した値 (変わった時だけ渡す)

    private static readonly string[] Slow = { "ath_tei_unari", "ath_tei_denwa", "ath_tei_tokei" }; // 停電が始まってしばらくしてから鳴る音
    private static AudioSource _hum, _clock, _shot, _phone;
    private static float _phoneAt, _airAt, _airEnd, _air, _humVol, _clockVol, _tape = 1f, _phoneX = -20.6f, _phoneY = 23.1f;

    // 時戻しのための控え (0.1 秒ごと・約 40 秒ぶん)
    private struct Mark { public float At, Mix, Red, Sky, Flow, Tape, Air, Drift, Since, AirAt, AirEnd, PhoneAt; public bool Dark; }
    private const int Marks = 400;
    private static readonly Mark[] Past = new Mark[Marks];
    private static float[] _pastNow = new float[0], _pastNext = new float[0]; // 窓ごとの明るさと、次に変わる時刻
    private static bool[] _pastWant = new bool[0];
    private static int _head, _kept;
    private static bool _back;
    private static float _holdTo;                    // 戻し終わった直後は、配電盤の状態が届くまで切り替えない

    internal static bool On => _dark;
    internal static float Drift => _drift;                       // 星空が流れてきた秒
    internal static float Tape => _tape;                         // 館内の曲の回る速さ
    internal static float Broadcast => _air;                     // 停電の間に遠くで流れる館内放送の大きさ
    internal static bool Echo => _dark && _mix > 0.9f;           // 音の消えた船では、自分の足音が遠くまで響く

    // k <絵> <x0> <y0> <x1> <y1>。船全体の光の地図
    internal static void AddMap(GameObject root, string name, float x0, float y0, float x1, float y1)
    {
        var src = MrpBundle.DarkShipMaterial;
        var hud = Vanilla.Hud;
        if (!src || !hud || !hud.ShadowQuad) return;
        var sp = ButtonIcons.Decode("MapArt", name, 8f, FxMath.V2(0.5f, 0.5f));
        if (!sp) return;
        var tex = Athanasios.Keep(sp);
        tex.wrapMode = TextureWrapMode.Clamp;
        _mat = new Material(src);
        var go = new GameObject("DarkShip") { layer = hud.ShadowQuad.gameObject.layer }; // 視界の影の板と同じ層: 監視カメラやポータルの窓など、別のカメラの絵には掛けない
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, hud.ShadowQuad.transform.position.z - OverZ);
        var size = sp.bounds.size;
        go.transform.localScale = FxMath.V3((x1 - x0) / size.x, (y1 - y0) / size.y, 1f);
        _over = go.AddComponent<SpriteRenderer>();
        _over.sprite = sp;
        _over.sharedMaterial = _mat;
        _over.enabled = false;
        for (int i = 0; i < Near; i++) WinIds[i] = Shader.PropertyToID("_Win" + i);
        _levelId = Shader.PropertyToID("_Level");
        _roomId = Shader.PropertyToID("_Room");
        _roomOnId = Shader.PropertyToID("_RoomOn");
        _mixId = Shader.PropertyToID("_Mix");
        _mat.SetColor("_Ambient", Ambient);
        _mat.SetColor("_Red", Red);
        _mat.SetColor("_Warm", Warm);
        _mat.SetColor("_Sky", Dusk);
    }

    // i <x> <y>。壁の赤い表示灯 (ふだんは消えたまま掛かっている)
    internal static void AddLamp(float x, float y, Material mat)
    {
        if (!_lampOff)
        {
            var all = ButtonIcons.Decode("MapArt", "ath_akatou", LampPpu, FxMath.V2(0.5f, 0.5f));
            if (!all) return;
            var tex = Athanasios.Keep(all);
            _lampOff = Sprite.Create(tex, new Rect(0f, 0f, 48f, 48f), FxMath.V2(0.5f, 0.5f), LampPpu, 0, SpriteMeshType.FullRect);
            _lampOn = Sprite.Create(tex, new Rect(48f, 0f, 48f, 48f), FxMath.V2(0.5f, 0.5f), LampPpu, 0, SpriteMeshType.FullRect);
            _lampOff.hideFlags = _lampOn.hideFlags = HideFlags.HideAndDontSave; // 点いた絵は、灯るまでどこからも使われない
        }
        var go = new GameObject("RedLamp") { layer = 9 };
        go.transform.SetParent(SkyOutside.For(y > 6.5f ? "U" : y > -36.7f ? "L" : "G").transform, false);
        go.transform.position = FxMath.V3(x, y, (y - LampLift + 0.3636f) / 1000f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = _lampOff;
        if (mat) sr.sharedMaterial = mat;
        Lamps.Add(sr);
    }

    // w <x> <y> <届く距離>。灯りの点く障子と窓
    internal static void AddWindow(float x, float y, float r) => Windows.Add(new Window { X = x, Y = y, R = r });

    internal static void Begin(GameObject root)
    {
        var host = new GameObject("DarkSound");
        host.transform.SetParent(root.transform, false);
        AudioSource Make(bool loop)
        {
            var s = host.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.spatialBlend = 0f;
            s.loop = loop;
            s.volume = 0f;
            return s;
        }
        _hum = Make(true);
        _clock = Make(true);
        _shot = Make(false);
        _phone = Make(false);
        Preload.Sound("ath_tei_ochi"); // 落ちた瞬間に要る。残りは最初の停電で読む (Switch)
    }

    // 自分のいる家の範囲と、屋根の開き具合 (Athanasios.Houses から)
    internal static void Room(float x0, float y0, float x1, float y1, float open)
    {
        if (open > 0f) _room = new Vector4(x0, y0, x1, y1);
        _roomOn = open;
    }

    // FixedUpdate (Athanasios.Tick から)。星空の流れもここで進める
    internal static void Tick(bool inside, bool up)
    {
        float dt = Time.fixedDeltaTime;
        if (SkyClock.Back) { Replay(); return; }
        if (_back) Resume();
        if (++_tick % 5 == 0)
        {
            Keep();
            bool dark = SkyClock.Now < _holdTo ? _dark : PortKit.LightsOut();
            if (dark != _dark) Switch(dark);
            if (_dark)
            {
                // 本編の停電で視界が狭まらない人 (インポスター・幽霊) は、灯りの色だけを変えて見通しを残す
                var lp = PlayerControl.LocalPlayer;
                var d = lp ? lp.Data : null;
                _clear = d != null && (d.IsDead || d.Role && d.Role.IsImpostor) ? ClearMix : 1f;
                _sfx = AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
                var hud = Vanilla.Hud;
                var cam = hud && hud.PlayerCam ? hud.PlayerCam.GetComponent<Camera>() : null;
                if (cam) { _viewY = cam.orthographicSize; _viewX = _viewY * cam.aspect; }
            }
        }
        _drift += dt * _flow;
        if (!_dark && _mix <= 0f && _flow >= 1f && _tape >= 1f) return;
        _since += dt;
        _flow = Step(_flow, _dark ? 0f : 1f, dt / (_dark ? StillSec : 4f));
        bool meeting = MeetingHud.Instance || ExileController.Instance;
        if (_dark)
        {
            _mix = _since < SagAt ? 0f : _since < OutAt ? SagTo * FxMath.Clamp01((_since - SagAt) / 0.2f) : SagTo + (1f - SagTo) * FxMath.Clamp01((_since - OutAt) / OutSec);
            _red = FxMath.Clamp01((_since - RedAt) / RedSec);
            _sky = FxMath.Clamp01(_since / SkySec);
        }
        else
        {
            _mix = Step(_mix, 0f, dt / BackSec);
            _red = Step(_red, 0f, dt / 0.4f);
        }
        Light(up, dt);
        Sound(inside, up, meeting, dt);
    }

    private static void Switch(bool dark)
    {
        _dark = dark;
        _since = 0f;
        float now = SkyClock.Now;
        if (dark) foreach (string n in Slow) Preload.Sound(n);
        if (!dark) { _air = 0f; return; }
        _sky = 0f;
        foreach (var w in Windows) { w.Now = w.Want = 0f; w.Next = now + WindowAt + FxMath.Range(0f, 14f); }
        _airAt = now + FxMath.Range(16f, 26f);
        _airEnd = 0f;
        _phoneAt = now + FxMath.Range(34f, 52f);
        Play(_shot, "ath_tei_ochi", 0.5f, 0f);
    }

    private static void Light(bool up, float dt)
    {
        if (!_over) return;
        bool show = _mix > 0.002f;
        if (_over.enabled != show) _over.enabled = show;
        bool lit = _red > 0.25f;
        if (lit != _lit)
        {
            _lit = lit;
            foreach (var l in Lamps) if (l) l.sprite = lit ? _lampOn : _lampOff;
        }
        if (!show) return;
        float t = SkyClock.Now;
        // 赤い灯りは、周期の違う 2 つの波でごくゆっくり強弱する
        float breath = 0.9f + 0.06f * FxMath.Sin(t * 0.55f) + 0.04f * FxMath.Sin(t * 0.37f + 1.3f);
        float red = _red * _red * (3f - 2f * _red);
        // 表示灯が灯るまでの暗がりで真っ黒にならないよう、空の分は下げきらない
        if (_tick % 4 == 0 || _red < 1f || _back) _mat.SetVector(_levelId, new Vector4(red * breath, _dark ? red : 0f, 1f - 0.35f * _sky, 0f));
        if (Changed(Near, _roomOn)) _mat.SetFloat(_roomOnId, _roomOn);
        if (Changed(Near + 1, _room.x + _room.y * 131f)) _mat.SetVector(_roomId, _room);
        if (Changed(Near + 2, _mix * _clear)) _mat.SetFloat(_mixId, _mix * _clear);
        Choose(t, dt);
    }

    // 窓の灯り。画面の外にある間に消えたり点いたりし、見ている間は変わらない (最初に灯る時だけは見える)
    private static void Choose(float t, float dt)
    {
        var hud = Vanilla.Hud;
        if (!hud || !hud.PlayerCam) return;
        var eye = hud.PlayerCam.transform.position;
        for (int i = 0; i < Near; i++) Shown[i] = null;
        foreach (var w in Windows)
        {
            float dx = FxMath.Abs(w.X - eye.x), dy = FxMath.Abs(w.Y - eye.y);
            bool seen = dx < _viewX + 1f + w.R && dy < _viewY + 1f + w.R;
            if (!_back && t >= w.Next)
            {
                if (w.Want <= 0f && w.Now <= 0f && _since < WindowAt + 16f) { w.Want = 1f; w.Next = t + FxMath.Range(18f, 40f); }
                else if (seen) w.Next = t + 2f;
                else { w.Want = w.Want > 0f ? 0f : 1f; w.Now = w.Want; w.Next = t + (w.Want > 0f ? FxMath.Range(25f, 60f) : FxMath.Range(8f, 20f)); }
            }
            if (!_back) w.Now = Step(w.Now, _dark ? w.Want : 0f, dt / WindowSec);
            if (w.Now <= 0f || !seen) continue;
            for (int i = 0; i < Near; i++) if (Shown[i] == null) { Shown[i] = w; break; }
        }
        for (int i = 0; i < Near; i++)
        {
            var w = Shown[i];
            if (Changed(i, w == null ? 0f : w.X * 131f + w.Y * 17f + w.Now)) _mat.SetVector(WinIds[i], w == null ? new Vector4(0f, 0f, 1f, 0f) : new Vector4(w.X, w.Y, w.R, w.Now));
        }
    }

    // ---- 時戻し ----

    private static void Keep()
    {
        int n = Windows.Count;
        if (_pastNow.Length != n * Marks)
        {
            _pastNow = new float[n * Marks];
            _pastNext = new float[n * Marks];
            _pastWant = new bool[n * Marks];
            _kept = 0;
        }
        Past[_head] = new Mark
        {
            At = SkyClock.Now, Mix = _mix, Red = _red, Sky = _sky, Flow = _flow, Tape = _tape, Air = _air, Drift = _drift, Since = _since,
            AirAt = _airAt, AirEnd = _airEnd, PhoneAt = _phoneAt, Dark = _dark,
        };
        for (int i = 0; i < n; i++)
        {
            int k = _head * n + i;
            _pastNow[k] = Windows[i].Now;
            _pastNext[k] = Windows[i].Next;
            _pastWant[k] = Windows[i].Want > 0f;
        }
        _head = (_head + 1) % Marks;
        if (_kept < Marks) _kept++;
    }

    // 今の時計より後の控えを捨てながら、その時の姿を置く
    private static void Replay()
    {
        if (!_back)
        {
            _back = true;
            if (_ringing) { _ringing = false; if (_phone) _phone.Stop(); }
            if (_shot) _shot.Stop();
        }
        float now = SkyClock.Now;
        while (_kept > 1 && Past[(_head + Marks - 1) % Marks].At > now) { _head = (_head + Marks - 1) % Marks; _kept--; }
        if (_kept == 0) return;
        int s = (_head + Marks - 1) % Marks, n = Windows.Count;
        ref var m = ref Past[s];
        _mix = m.Mix; _red = m.Red; _sky = m.Sky; _flow = m.Flow; _tape = m.Tape; _air = m.Air; _dark = m.Dark;
        float past = FxMath.Clamp(now - m.At, 0f, 0.1f); // 星空は控えの間もなめらかに
        _drift = m.Drift + past * m.Flow;
        _since = m.Since + past;
        _airAt = m.AirAt; _airEnd = m.AirEnd; _phoneAt = m.PhoneAt;
        for (int i = 0; i < n && (s + 1) * n <= _pastNow.Length; i++)
        {
            var w = Windows[i];
            w.Now = _pastNow[s * n + i];
            w.Next = _pastNext[s * n + i];
            w.Want = _pastWant[s * n + i] ? 1f : 0f;
        }
        Light(true, 0f);
    }

    private static void Resume()
    {
        _back = false;
        _holdTo = SkyClock.Now + 0.8f;
    }

    private static bool Changed(int i, float v)
    {
        if (Sent[i] == v) return false;
        Sent[i] = v;
        return true;
    }

    private static void Sound(bool inside, bool up, bool meeting, float dt)
    {
        float now = SkyClock.Now, sfx = _sfx;
        Loop(ref _humVol, _hum, "ath_tei_unari", _dark && !meeting ? 0.1f * _red * (inside ? 0.55f : 1f) * sfx : 0f, dt * 0.2f);
        Loop(ref _clockVol, _clock, "ath_tei_tokei", _dark && !meeting && inside && up ? 0.5f * _red * sfx : 0f, dt * 0.8f);
        // 館内の曲: 電気が抜けて回転が落ちる → 止まったはずの放送が、低いまま遠くで流れる → また落ちて途切れる
        if (_dark && now >= _airAt && !meeting) { _airAt = now + FxMath.Range(55f, 85f); _airEnd = now + FxMath.Range(13f, 18f); }
        bool air = _dark && now < _airEnd;
        _air = Step(_air, air && !meeting ? 1f : 0f, dt / (air ? 5f : 1.6f));
        _tape = Step(_tape, !_dark ? 1f : air ? 0.8f : _air > 0f || _since < 2f ? 0.35f : 0.8f, dt / 1.8f);
        if (_dark && now >= _phoneAt)
        {
            _phoneAt = now + FxMath.Range(70f, 110f);
            var lp = PlayerControl.LocalPlayer;
            if (lp && !meeting)
            {
                Vector2 ear = Watch.Ear(lp);
                float dx = _phoneX - ear.x, dy = _phoneY - ear.y, near = FxMath.Clamp01(1f - FxMath.Sqrt(dx * dx + dy * dy) / 26f);
                _ringing = true;
                Play(_phone, "ath_tei_denwa", up ? 0.05f + 0.36f * near * near : 0.03f, FxMath.Clamp(dx / 14f, -0.6f, 0.6f));
            }
        }
        if ((!_dark || meeting) && _ringing) { _ringing = false; if (_phone) _phone.Stop(); }
    }

    private static void Loop(ref float cur, AudioSource s, string name, float vol, float step)
    {
        if (cur == vol) return;
        if (!s || cur <= 0f && !PortSound.Cached(name)) return;
        if (cur <= 0f)
        {
            if (!s.clip) s.clip = Hearing.Clip(name);
            if (!s.clip) return;
            s.Play();
        }
        cur = Step(cur, vol, step);
        s.volume = cur;
        if (cur <= 0f) s.Stop();
    }

    private static void Play(AudioSource s, string name, float vol, float pan)
    {
        var clip = s ? Hearing.Clip(name) : null;
        if (!clip) return;
        s.clip = clip;
        s.volume = vol * AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
        s.panStereo = pan;
        s.Play();
    }

    private static float Step(float v, float to, float by) => v < to ? FxMath.Min(to, v + by) : FxMath.Max(to, v - by);

    // 試験用: 停電が始まってからの秒を進める
    internal static void Skip(float sec)
    {
        _since += sec;
        _airAt -= sec;
        _phoneAt -= sec;
        foreach (var w in Windows) w.Next -= sec;
    }

    internal static void Clear()
    {
        if (_mat) Object.Destroy(_mat);
        _mat = null;
        _over = null;
        Windows.Clear();
        Lamps.Clear();
        if (_lampOff) Object.Destroy(_lampOff);
        if (_lampOn) Object.Destroy(_lampOn);
        _lampOff = _lampOn = null;
        for (int i = 0; i < Near; i++) Shown[i] = null;
        _hum = _clock = _shot = _phone = null;
        _dark = _lit = _ringing = false;
        _since = _mix = _red = _sky = _roomOn = _air = _drift = 0f;
        _humVol = _clockVol = 0f;
        _flow = _tape = _clear = 1f;
        _head = _kept = 0;
        _back = false;
        _holdTo = 0f;
        System.Array.Fill(Sent, float.NaN);
    }

    internal static string Describe()
    {
        int on = 0;
        foreach (var w in Windows) if (w.Now > 0.5f) on++;
        return $"dark={(_dark ? 1 : 0)} since={_since:0.0} mix={_mix:0.00} red={_red:0.00} lamps={Lamps.Count} windows={on}/{Windows.Count} flow={_flow:0.00} tape={_tape:0.00} air={_air:0.00} map={(_over ? 1 : 0)} drift={_drift:0.00} clock={SkyClock.Now:0.00} back={(SkyClock.Back ? 1 : 0)}";
    }
}
