using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦で自分の船が出す音: エンジンの噴射 (出力で高さと大きさが変わる)・加速の点火・船を回す間の機体の轟き (姿勢制御)・主砲。
// 本編の効果音の音量設定に従うよう効果音のミキサーへ流す。値が変わった時だけ書く (AudioSource の設定は interop)
internal static class FlightSound
{
    private static GameObject _host;
    private static AudioSource _engine, _rcs, _shot;
    private static float _vol = -1f, _pitch = -1f, _rcsVol = -1f;
    private static bool _ready; // 音の口は場面をまたいで残す (毎フレームの Unity の物の生存確認を避ける)
    private static SoundManager _sm; // 口を作った時の本編の音の係 (後から足す口も同じ出力の群へ)

    private static bool Ensure()
    {
        if (_ready) return true;
        var sm = SoundManager.Instance;
        if (!sm) return false;
        var e = MrpBundle.Clip("noise_flt_engine_loop");
        var r = Hearing.Clip("flight_turn_loop");
        if (!e || !r) return false;
        _sm = sm;
        _host = new GameObject("MrpFlightSound");
        Object.DontDestroyOnLoad(_host);
        _engine = Make(sm, true, e);
        _rcs = Make(sm, true, r);
        _shot = Make(sm, false, null);
        _vol = _pitch = _rcsVol = -1f;
        _ready = true;
        return true;
    }

    private static AudioSource Make(SoundManager sm, bool loop, AudioClip clip)
    {
        var s = _host.AddComponent<AudioSource>();
        s.playOnAwake = false;
        s.loop = loop;
        s.spatialBlend = 0f;
        s.outputAudioMixerGroup = sm.SfxChannel;
        if (clip) s.clip = clip;
        return s;
    }

    // ---- 場所のある音 ----
    // 聞く所はカメラ。音ごとに口を 1 つ使い、左右 (音のした側へ寄せる)・届くまでの遅れ (遠い爆発は光より遅れて聞こえる)・
    // 高さ (聞く所と音の出どころが近づく速さで上がり、離れる速さで下がる = ドップラー効果) を付ける。
    // 大きさは鳴らす側が距離から決めた値をそのまま使う。Unity の立体の音源は使わない (毎フレーム置き直すことになる)
    private const int Voices = 14;
    private const float PanMax = 0.8f;
    private const float DelaySpeed = 1200f, DelayMax = 0.9f; // 遅れを出す音の速さ (600 離れた爆発で 0.5 秒)
    private static readonly AudioSource[] _vo = new AudioSource[Voices];
    private static readonly float[] _voX = new float[Voices], _voY = new float[Voices], _voZ = new float[Voices];
    private static readonly float[] _voBase = new float[Voices], _voPitch = new float[Voices], _voPan = new float[Voices];
    private static readonly double[] _voFrom = new double[Voices], _voEnd = new double[Voices];
    private static int _voNext, _voLive;
    private static float _earX, _earY, _earZ, _earVx, _earVy, _earVz, _earRx = 1f, _earRy, _earRz;
    private static bool _earOk;
    internal static int Placed; // 確かめ用: 場所を付けて鳴らした数
    internal static string VoiceStat() => System.FormattableString.Invariant($"placed={Placed} live={_voLive} earV=({_earVx:0},{_earVy:0},{_earVz:0}) lastPan={_lastPan:0.00} lastPitch={_lastPitch:0.00} lastDelay={_lastDelay:0.00} whiz={Whizzes} monHit={MonsterHits} near={_nearNow:0.00}@{_nearPan:0.00}x{_nearPitchNow:0.00}");
    private static float _lastPan, _lastPitch = 1f, _lastDelay;

    // 毎フレーム (カメラを決めた後): 聞く所と向き。速さは前のフレームとの差から (カメラが切り替わったフレームは 0)
    internal static void Ear(float x, float y, float z, float qx, float qy, float qz, float qw, float dt)
    {
        if (_earOk && dt > 1e-5f)
        {
            float jx = x - _earX, jy = y - _earY, jz = z - _earZ;
            if (jx * jx + jy * jy + jz * jz > 150f * 150f) _earVx = _earVy = _earVz = 0f;
            else
            {
                float k = 1f - (float)System.Math.Exp(-dt * 10f);
                _earVx += (jx / dt - _earVx) * k; _earVy += (jy / dt - _earVy) * k; _earVz += (jz / dt - _earVz) * k;
            }
        }
        _earX = x; _earY = y; _earZ = z;
        _earRx = 1f - 2f * (qy * qy + qz * qz); _earRy = 2f * (qx * qy + qw * qz); _earRz = 2f * (qx * qz - qw * qy);
        _earOk = true;
        if (_voLive <= 0) return;
        // 鳴っている長い音は、聞く所の動きで高さと左右が変わり続ける (値が変わった時だけ書く)
        double now = FlightWire.Mono();
        int live = 0;
        for (int i = 0; i < Voices; i++)
        {
            if (_voEnd[i] <= now) continue;
            live++;
            if (now < _voFrom[i]) continue;
            Place(_voX[i], _voY[i], _voZ[i], 0f, 0f, 0f, out float pan, out float dop, out _);
            float p = _voBase[i] * dop;
            if (System.Math.Abs(p - _voPitch[i]) > 0.012f) { _voPitch[i] = p; _vo[i].pitch = p; }
            if (System.Math.Abs(pan - _voPan[i]) > 0.04f) { _voPan[i] = pan; _vo[i].panStereo = pan; }
        }
        _voLive = live;
    }

    // (x, y, z) の音の左右・高さの倍率・距離。(vx, vy, vz) = 音の出どころの速さ
    private static void Place(float x, float y, float z, float vx, float vy, float vz, out float pan, out float dop, out float d)
    {
        float dx = x - _earX, dy = y - _earY, dz = z - _earZ;
        d = (float)System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (d < 1f) { pan = 0f; dop = 1f; return; }
        // すぐそばの音は真ん中から (カメラのわずかな向きで左右へ飛ばない)
        pan = (dx * _earRx + dy * _earRy + dz * _earRz) / d * PanMax * Step01(6f, 50f, d);
        float closing = ((_earVx - vx) * dx + (_earVy - vy) * dy + (_earVz - vz) * dz) / d;
        dop = System.Math.Clamp(SoundSpeed / (SoundSpeed - System.Math.Clamp(closing, -380f, 380f)), 0.72f, 1.4f);
    }

    // (x, y, z) で鳴らす。delay = 届くまでの遅れを付ける (技の予告のように、見た目と同時に聞こえないと困る音には付けない)
    internal static void At(AudioClip c, float x, float y, float z, float vol, float pitch = 1f, bool delay = false, float vx = 0f, float vy = 0f, float vz = 0f)
    {
        if (!c || vol <= 0.004f || !Ensure()) return;
        if (!_earOk || float.IsNaN(x)) { _shot.PlayOneShot(c, vol); return; }
        double now = FlightWire.Mono();
        int i = _voNext;
        for (int k = 0; k < Voices; k++)
        {
            int j = (_voNext + k) % Voices;
            if (_voEnd[j] <= now) { i = j; break; }
        }
        _voNext = (i + 1) % Voices;
        if (!_vo[i]) _vo[i] = Make(_sm, false, null);
        Place(x, y, z, vx, vy, vz, out float pan, out float dop, out float d);
        float wait = delay ? System.Math.Min(d / DelaySpeed, DelayMax) : 0f;
        float p = pitch * dop;
        var src = _vo[i];
        src.Stop();
        src.clip = c;
        src.volume = vol > 1f ? 1f : vol;
        src.panStereo = pan;
        src.pitch = p;
        if (wait > 0.02f) src.PlayDelayed(wait); else src.Play();
        _voX[i] = x; _voY[i] = y; _voZ[i] = z;
        _voBase[i] = pitch; _voPitch[i] = p; _voPan[i] = pan;
        _voFrom[i] = now + wait;
        _voEnd[i] = now + wait + c.length / System.Math.Max(p, 0.3f);
        _voLive++;
        Placed++;
        _lastPan = pan; _lastPitch = p; _lastDelay = wait;
    }

    // 名前で引いて (x, y, z) で鳴らす。場所が無ければ (x が NaN) 真ん中から
    private static void Shot(AudioClip c, float vol, float x, float y, float z, bool delay = false, float pitch = 1f)
    {
        if (!c) return;
        if (float.IsNaN(x)) _shot.PlayOneShot(c, vol);
        else At(c, x, y, z, vol, pitch, delay);
    }

    // 弾や花びらが聞く所のすぐ脇を抜けた風切り (near = 0..1・すぐ脇ほど 1・fast = 弾は真・花びらは偽 = 低く柔らかい)。
    // 続けて抜けても重ねすぎない (0.07 秒に 1 つ)
    internal static int Whizzes;
    private static readonly string[] WhizNames = { "flt_whiz_1", "flt_whiz_2", "flt_whiz_3", "flt_whiz_4" };
    private static readonly string[] PetalNames = { "flt_petal_1", "flt_petal_2", "flt_petal_3" };
    private static double _whizAt;
    private static int _whizNext;
    internal static void Whiz(float x, float y, float z, float near, bool fast)
    {
        double now = FlightWire.Mono();
        if (now - _whizAt < (fast ? 0.07 : 0.16) || !Ensure()) return;
        _whizAt = now;
        _whizNext = (_whizNext + 1) % 4;
        var c = Hearing.Clip(fast ? WhizNames[_whizNext] : PetalNames[_whizNext % 3]);
        if (!c) return;
        // 抜ける音は録音の中に近づいて離れる高さの変化を持つので、ここでは聞く所の動きの分だけを掛ける
        At(c, x, y, z, (fast ? 0.35f + 0.5f * near : 0.25f + 0.35f * near) * Duck01, fast ? 1f : 0.85f);
        Whizzes++;
    }
    // 花びらの群れ (先頭 3 つが位置の並び) のうち、聞く所のすぐ脇にある物の風切り。一番近い 1 枚の所で鳴らす
    private const float PetalNear = 60f;
    internal static unsafe void PetalsNear(float* p, int n, int stride)
    {
        if (!_earOk || n <= 0 || FlightWire.Mono() - _whizAt < 0.16) return;
        float best = PetalNear * PetalNear;
        int at = -1;
        for (int i = 0; i < n; i++)
        {
            float* o = p + i * stride;
            float dx = o[0] - _earX, dy = o[1] - _earY, dz = o[2] - _earZ, d2 = dx * dx + dy * dy + dz * dz;
            if (d2 < best) { best = d2; at = i; }
        }
        if (at < 0) return;
        float* q = p + at * stride;
        Whiz(q[0], q[1], q[2], 1f - (float)System.Math.Sqrt(best) / PetalNear, false);
    }

    // 弾が化物の体に当たった (0.14 秒に 1 つ・遠ければこもった音)。own = 自分の体 (撃たれた手応えなので、届くまでの遅れを付けない)
    private static double _monHitAt;
    private static int _monHitNext;
    internal static int MonsterHits;
    internal static void MonsterHit(float vol, float x, float y, float z, bool own)
    {
        double now = FlightWire.Mono();
        if (now - _monHitAt < 0.14 || !Ensure()) return;
        _monHitAt = now;
        _monHitNext = (_monHitNext + 1) % 3;
        string name = "abyss_hit_" + (_monHitNext + 1);
        Shot((vol < 0.45f && !own ? Hearing.Clip(name + "_m") : null) ?? Hearing.Clip(name), 0.6f * (own ? System.Math.Max(vol, 0.7f) : vol), x, y, z, !own);
        MonsterHits++;
    }

    // 化物が目を撃たれて怯んだ (化物の人の手元)
    internal static void Flinch()
    {
        if (!Ensure()) return;
        var c = Hearing.Clip("abyss_flinch");
        if (c) _shot.PlayOneShot(c, 0.8f);
    }

    // 街を掴む技 (0 = 街じゅうの切る線が割れる・1 = 動く前の予告・2 = 街区が突き上がって止まる・3 = 動いた帯が止まる)
    private static readonly string[] GripNames = { "grip_seam", "grip_warn", "grip_lift", "grip_stop" };
    internal static void Grip(int kind, float vol, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (kind < 0 || kind >= GripNames.Length || !Ensure()) return;
        Shot(Hearing.Clip(GripNames[kind]), vol * (kind == 1 ? 0.7f : 0.95f), x, y, z);
        if (kind == 0) { Duck = System.Math.Min(Duck, 0.4f); _duckHold = System.Math.Max(_duckHold, 2.2f); }
    }

    // 化物の突進 (0 = 根が抜け始める・1 = 狙いが固まる・2 = 飛び出す・3 = 根を張り直す・4 = 出せない / 溜めがこぼれた)
    private static readonly string[] LungeNames = { "rite_roots_crawl", "rite_root_tear", "rite_roots_burst", "abyss_quake", "rootcut_glance" };
    internal static void Lunge(int kind, float x, float y, float z, bool own)
    {
        if (kind < 0 || kind >= LungeNames.Length || (kind == 4 && !own) || !Ensure()) return;
        Shot(Hearing.Clip(LungeNames[kind]), kind == 4 ? 0.5f : 0.95f, own ? float.NaN : x, y, z);
    }

    // 帯が横へ動いている間の擦れ (k = 大きさ 0..1・0 で止める)。値が変わった時だけ書く
    private static AudioSource _gripSlide;
    private static float _gripVol = -1f;
    internal static void GripSlide(float k)
    {
        if (k <= 0f)
        {
            if (_gripVol > 0f) { _gripSlide.Stop(); _gripVol = -1f; }
            return;
        }
        if (!Ensure()) return;
        if (!_gripSlide)
        {
            var c = Hearing.Clip("grip_slide");
            if (!c) return;
            _gripSlide = Make(_sm, true, c);
        }
        float v = 0.75f * k;
        if (_gripVol <= 0f) { _gripSlide.volume = v; _gripSlide.Play(); _gripVol = v; }
        else if (System.Math.Abs(v - _gripVol) > 0.02f) { _gripVol = v; _gripSlide.volume = v; }
    }

    // 沈みの浅い版 (風切りは爆発の後でも聞こえる)
    private static float Duck01 => 0.6f + 0.4f * Duck;

    // 一番近い他の船の噴射 (戦いの間): 映像と同じ録音の 4 本を、聞く所から見た距離・近づく速さ・向き・左右で鳴らす。
    // level 0 = 近くに船がいない
    private static float _nearLv, _nearNow, _nearPan, _nearPanSet = 9f, _nearPitchNow = 1f;
    internal static void NearJet(float level, float dist, float closing, float side, float pan)
    {
        _nearLv = level;
        if (level <= 0f || CineEngine >= 0f) return;
        _jetDist = dist; _jetClose = closing; _jetSide = side; _nearPan = pan;
    }

    // 映像の間の噴射の大きさ (0..1・負 = 映像ではない)。映像では船が映らないカットも多く、鳴り続けると全部のカットの後ろで
    // 同じ音がするので、既定は無音にして、噴射が絵の主役のカットだけ台本が上げる。姿勢制御の噴射は映像の間は鳴らさない
    internal static float CineEngine = -1f;
    private static float _cineLv;
    // 3D に入った直後と映像の後は、自分の船 (化物なら体) の音をなだらかに立ち上げる。いきなり鳴らすと、入ってすぐ映像が
    // 始まる時に噴射が一瞬だけ鳴って切れる。長い 1 コマの後に飛ばさないよう、1 コマで進む分を抑える
    private const float OwnFade = 0.6f;
    private static float _ownIn;
    private static float OwnIn(float dt)
    {
        if (_ownIn < 1f) _ownIn = System.Math.Min(1f, _ownIn + System.Math.Min(dt, 0.034f) / OwnFade);
        return _ownIn * _ownIn;
    }

    private static void MuteShip()
    {
        if (_vol >= 0f) { _engine.Stop(); _vol = _pitch = -1f; }
        if (_rcsVol > 0f) { _rcs.Stop(); _rcsVol = -1f; }
    }
    internal static void CineBegin(float level, float boost = 0f) { CineEngine = _cineLv = level; CineBoost = boost; _jetCut = true; _jetDist = 80f; _jetClose = 0f; _jetSide = -1f; }

    // 映像の間の噴射は戦闘機のエンジンの録音 4 本を、カメラから見た船の位置で混ぜる (映像の再生が毎フレーム値を渡す):
    //   後ろ = アフターバーナーの轟き (船尾の側から聞くほど大きい) / 前 = 吸い込み口とタービンの唸り (船首の側から聞くほど大きい) /
    //   遠く = 高い所が届かない低い響き / 機内 = カメラが船に乗っている時のこもった響き。
    // 高さはカメラへ近づく速さで上がり、離れる速さで下がる (ドップラー効果)。カットの頭では前のカットの音を引きずらず、すぐ切り替える
    private const int Jets = 4;
    private static readonly AudioSource[] _jet = new AudioSource[Jets];
    private static readonly float[] _jetVol = { -1f, -1f, -1f, -1f }, _jetPitch = { -1f, -1f, -1f, -1f }, _jetNow = new float[Jets], _jetAim = new float[Jets];
    private static float _jetDist = 80f, _jetClose, _jetSide = -1f;
    private static bool _jetCut, _jetOn, _jetMissing;
    // 台本が渡す出力の上乗せ (0 = 巡航・1 = 全開)
    internal static float CineBoost;
    // 音の速さ (場面の長さの単位で毎秒)。船は毎秒 300 ほどで飛ぶので、脇を抜ける時に高さが 3 割ほど上下する
    private const float SoundSpeed = 1000f;

    // dist = カメラから船まで・closing = 近づく速さ (離れる時は負)・side = 船首の向きとカメラの方向の重なり (1 = 真正面から見ている・
    // -1 = 真後ろから)・cut = カットの頭をまたいだ
    internal static void CineJet(float dist, float closing, float side, bool cut)
    {
        _jetDist = dist; _jetClose = closing; _jetSide = side;
        if (cut) _jetCut = true;
    }

    private static float Step01(float a, float b, float x)
    {
        float u = x <= a ? 0f : x >= b ? 1f : (x - a) / (b - a);
        return u * u * (3f - 2f * u);
    }

    // 戻り値 = 録音の 4 本で鳴らせる (束に音が無ければ偽: 戦闘と同じ噴射の音で代える)
    private static bool TickJet(float dt, float level)
    {
        if (_jetMissing) return false;
        if (!_jetOn)
        {
            if (level <= 0f) return true;
            if (!_jet[0])
            {
                var r = MrpBundle.Clip("noise_flt_jet_rear");
                var f = MrpBundle.Clip("noise_flt_jet_front");
                var a = MrpBundle.Clip("noise_flt_jet_far");
                var c = MrpBundle.Clip("noise_flt_jet_cabin");
                if (!r || !f || !a || !c) { _jetMissing = true; return false; }
                _jet[0] = Make(_sm, true, r); _jet[1] = Make(_sm, true, f); _jet[2] = Make(_sm, true, a); _jet[3] = Make(_sm, true, c);
            }
            _jetOn = true;
            _jetCut = true;
        }
        float d = _jetDist, boost = CineBoost;
        float back = (1f - _jetSide) * 0.5f, front = 1f - back;
        float near = 1f / (1f + (float)System.Math.Pow(d / 150f, 1.4));
        float farK = Step01(250f, 1100f, d);
        // 機内の響きはカメラが船に乗る映像のカットだけ (戦いで他の船がすぐ脇を抜けても機内の音にはしない)
        float cabin = CineEngine >= 0f ? 1f - Step01(28f, 70f, d) : 0f;
        float open = 1f - cabin;
        _jetAim[0] = near * (1f - 0.8f * farK) * open * (0.3f + 0.7f * back) * (1f + 0.5f * boost) * 1.1f;
        _jetAim[1] = near * (1f - farK) * open * (0.1f + 0.9f * front * (float)System.Math.Sqrt(front)) * 0.85f;
        _jetAim[2] = farK / (1f + (float)System.Math.Pow(d / 900f, 1.2)) * (0.5f + 0.5f * back) * 0.85f;
        _jetAim[3] = cabin * (0.75f + 0.2f * boost);
        float dop = System.Math.Clamp(SoundSpeed / (SoundSpeed - System.Math.Clamp(_jetClose, -380f, 380f)), 0.7f, 1.5f);
        float k = _jetCut ? 1f : 1f - (float)System.Math.Exp(-dt * 16f);
        _jetCut = false;
        for (int i = 0; i < Jets; i++)
        {
            _jetNow[i] += (_jetAim[i] * level - _jetNow[i]) * k;
            float v = _jetNow[i] < 0.004f ? 0f : _jetNow[i];
            float p = i == 3 ? 1f + 0.08f * boost : dop * (i == 1 ? 1f + 0.15f * boost : 0.95f + 0.1f * boost);
            if (v > 0f && _jetVol[i] <= 0f) { _jet[i].volume = v; _jet[i].pitch = p; _jetVol[i] = v; _jetPitch[i] = p; _jet[i].Play(); continue; }
            if (v <= 0f) { if (_jetVol[i] > 0f) { _jet[i].Stop(); _jetVol[i] = 0f; } continue; }
            if (System.Math.Abs(v - _jetVol[i]) > 0.004f) { _jetVol[i] = v; _jet[i].volume = v; }
            if (System.Math.Abs(p - _jetPitch[i]) > 0.004f) { _jetPitch[i] = p; _jet[i].pitch = p; }
        }
        _nearPitchNow = dop;
        float pan = CineEngine >= 0f ? 0f : _nearPan;
        if (System.Math.Abs(pan - _nearPanSet) > 0.04f)
        {
            _nearPanSet = pan;
            for (int i = 0; i < Jets; i++) _jet[i].panStereo = pan;
        }
        if (level <= 0f && _jetNow[0] + _jetNow[1] + _jetNow[2] + _jetNow[3] < 0.004f) StopJet();
        return true;
    }

    // 映像の雨音 (0..1): 濡れた路面に降り続ける雨の録音のループ。大きさは台本が決め、ほかの音が鳴る間は少し沈む
    internal static float CineRain;
    private static AudioSource _rainSrc;
    private static float _rainNow, _rainVol = -1f;
    private static bool _rainMissing;

    private static void TickRain(float dt)
    {
        if (_rainMissing || (CineRain <= 0f && _rainVol <= 0f)) return;
        if (!_rainSrc)
        {
            var c = MrpBundle.Clip("noise_flt_rain");
            if (!c) { _rainMissing = true; return; }
            _rainSrc = Make(_sm, true, c);
        }
        // 上がる時はゆっくり、台本が 0 にした時 (静けさ) は速く引く
        float aim = CineRain * 0.5f * (0.6f + 0.4f * Duck);
        _rainNow += (aim - _rainNow) * (1f - (float)System.Math.Exp(-dt * (aim < _rainNow ? 9f : 2.5f)));
        float v = _rainNow < 0.004f ? 0f : _rainNow;
        if (v > 0f && _rainVol <= 0f) { _rainSrc.volume = v; _rainVol = v; _rainSrc.Play(); return; }
        if (v <= 0f) { if (_rainVol > 0f) StopRain(); return; }
        if (System.Math.Abs(v - _rainVol) > 0.004f) { _rainVol = v; _rainSrc.volume = v; }
    }

    private static void StopRain()
    {
        if (_rainVol > 0f && _rainSrc) _rainSrc.Stop();
        _rainVol = -1f;
        _rainNow = 0f;
    }

    private static void StopJet()
    {
        if (!_jetOn) return;
        _jetOn = false;
        for (int i = 0; i < Jets; i++)
        {
            if (_jetVol[i] > 0f) _jet[i].Stop();
            _jetVol[i] = _jetPitch[i] = -1f;
            _jetNow[i] = 0f;
        }
        _nearNow = 0f;
    }

    // 毎フレーム (3D の場面の間だけ): thr = 噴射の出力 0..1・rcs = 姿勢制御の噴射の強さ 0..1。
    // turn >= 0 = 自分は根を張った化物 (turn = 体を回す強さ 0..1): 船の音の代わりに化物の体の音を鳴らす
    internal static void Tick(float dt, float thr, float rcs, float turn = -1f)
    {
        if (!Ensure()) return;
        TickRain(dt);
        if (turn >= 0f)
        {
            // 映像の間は、自分が化物でも体の音は鳴らさない (映像の音は台本が決める)
            if (CineEngine >= 0f)
            {
                MuteShip();
                if (_bodyVol > 0f) StopBody();
                _ownIn = 0f;
            }
            else TickBody(turn, OwnIn(dt));
            _nearNow += (_nearLv - _nearNow) * (1f - (float)System.Math.Exp(-dt * 6f));
            if (_nearLv <= 0f && _nearNow < 0.01f) _nearNow = 0f;
            if (CineEngine >= 0f) { if (_jetOn) StopJet(); }
            else if (_nearNow > 0f || _jetOn) TickJet(dt, _nearNow * (0.55f + 0.45f * Duck));
            return;
        }
        if (_bodyVol > 0f) StopBody();
        float vol = (0.22f + 0.38f * thr) * Duck * EngineGain;
        if (CineEngine >= 0f)
        {
            _cineLv += (CineEngine - _cineLv) * (1f - (float)System.Math.Exp(-dt * 5f));
            if (CineEngine <= 0f && _cineLv < 0.02f) _cineLv = 0f;
            // ほかの音が鳴る間の沈め方は浅くする (撃ち合いの間じゅう何かが鳴っているので、深く沈めると噴射が聞こえなくなる)
            vol = TickJet(dt, _cineLv * (0.55f + 0.45f * Duck)) ? 0f : vol * _cineLv;
            rcs = 0f;
            _ownIn = 0f;
        }
        else
        {
            float own = OwnIn(dt);
            vol *= own;
            if (own < 0.5f) rcs = 0f;
            // 戦いの間: 近くを飛ぶ他の船の噴射 (自分の噴射より小さく)
            _nearNow += (_nearLv - _nearNow) * (1f - (float)System.Math.Exp(-dt * 6f));
            if (_nearLv <= 0f && _nearNow < 0.01f) _nearNow = 0f;
            if (_nearNow > 0f || _jetOn) TickJet(dt, _nearNow * (0.55f + 0.45f * Duck));
        }
        float pitch = 0.8f + 0.4f * thr;
        if (_vol < 0f) { _engine.volume = vol; _vol = vol; _engine.Play(); }
        if (System.Math.Abs(vol - _vol) > 0.01f) { _vol = vol; _engine.volume = vol; }
        if (System.Math.Abs(pitch - _pitch) > 0.01f) { _pitch = pitch; _engine.pitch = pitch; }
        float rv = rcs > 0.12f ? 0.12f + 0.3f * rcs : 0f;
        if (System.Math.Abs(rv - _rcsVol) > 0.01f)
        {
            if (rv > 0f && _rcsVol <= 0f) _rcs.Play();
            else if (rv <= 0f) _rcs.Stop();
            _rcsVol = rv;
            _rcs.volume = rv;
        }
    }

    // 化物の体の音: 体の内側 (粘い体液の流れと泡・繊維の軋み) が小さく鳴り続け、回すと太い茎がねじれて軋み、
    // 湿った組織が剥がれ、地中の根が舗装をこする音が回す強さで大きく・少し高くなる。回し終わっても体は遅れて付いてくるので、ゆっくり引く
    private static AudioSource _body, _turn;
    private static float _bodyVol = -1f, _turnVol = -1f, _turnPitch = -1f, _turnK;
    private static void TickBody(float turn, float own)
    {
        MuteShip();
        if (!_body)
        {
            var b = Hearing.Clip("abyss_body");
            var t = Hearing.Clip("abyss_turn");
            if (!b || !t) return;
            _body = Make(_sm, true, b);
            _turn = Make(_sm, true, t);
        }
        float dt = Time.deltaTime;
        float k = turn > _turnK ? 1f - (float)System.Math.Exp(-dt * 7f) : 1f - (float)System.Math.Exp(-dt * 1.6f);
        _turnK += (turn - _turnK) * k;
        float bv = (0.3f + 0.15f * _turnK) * Duck * System.Math.Max(own, 0.02f);
        if (_bodyVol <= 0f) { _body.volume = bv; _body.Play(); _bodyVol = bv; }
        else if (System.Math.Abs(bv - _bodyVol) > 0.01f) { _bodyVol = bv; _body.volume = bv; }
        float tv = _turnK < 0.04f || own < 0.1f ? 0f : (0.15f + 0.65f * _turnK) * Duck * own;
        if (System.Math.Abs(tv - _turnVol) > 0.01f || (tv == 0f) != (_turnVol <= 0f))
        {
            if (tv > 0f && _turnVol <= 0f) _turn.Play();
            else if (tv <= 0f && _turnVol > 0f) _turn.Stop();
            _turnVol = tv;
            _turn.volume = tv;
        }
        float tp = 0.85f + 0.25f * _turnK;
        if (System.Math.Abs(tp - _turnPitch) > 0.01f) { _turnPitch = tp; _turn.pitch = tp; }
    }

    private static void StopBody()
    {
        if (_body) _body.Stop();
        if (_turn) _turn.Stop();
        _bodyVol = _turnVol = _turnPitch = -1f;
        _turnK = 0f;
    }

    internal static void Ignite()
    {
        if (!Ensure()) return;
        var c = MrpBundle.Clip("noise_flt_ignite");
        if (c) _shot.PlayOneShot(c, 0.7f);
    }

    private static int _fireNext;
    private static AudioSource _siren;
    private static float _sirenVol = -1f, _sirenPitch = -1f;

    // 夜の街の警報。vol と pitch は鳴らす側が毎フレーム渡す (モーターが回り出す・止まる高さの変化)。値が変わった時だけ書く
    internal static void Siren(bool on, float vol, float pitch)
    {
        if (!on || vol <= 0.002f)
        {
            if (_siren && _sirenVol > 0f) _siren.Stop();
            _sirenVol = on ? 0f : -1f;
            return;
        }
        if (!Ensure()) return;
        vol *= Duck;
        if (!_siren)
        {
            var c = MrpBundle.Clip("noise_flt_siren_loop");
            if (!c) return;
            _siren = Make(_sm, true, c);
        }
        if (_sirenVol <= 0f)
        {
            _siren.volume = vol;
            _siren.pitch = pitch;
            _sirenVol = vol;
            _sirenPitch = pitch;
            _siren.Play();
            return;
        }
        if (System.Math.Abs(vol - _sirenVol) > 0.01f) { _sirenVol = vol; _siren.volume = vol; }
        if (System.Math.Abs(pitch - _sirenPitch) > 0.005f) { _sirenPitch = pitch; _siren.pitch = pitch; }
    }

    // 街の停電 (警報の始まり)
    internal static void Blackout()
    {
        if (!Ensure()) return;
        var c = MrpBundle.Clip("noise_flt_blackout");
        if (c) _shot.PlayOneShot(c, 0.75f);
    }

    // 噴射の音の大きさの倍率 (映像の間は船がカメラから離れるほど小さく)
    internal static float EngineGain = 1f;

    private static int _boomNext, _boomFrame, _boomCount, _hullNext, _hullFrame, _hullCount, _flybyNext;

    // 船が爆ぜた音 (sc = 爆発の大きさ・dist = 聞く所からの距離)。離れるほど小さく、遠い爆発は高い所の落ちたこもった音。
    // 同じフレームに重ねるのは 2 つまで
    internal static void Boom(float sc, float dist, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure()) return;
        int f = Time.frameCount;
        if (f != _boomFrame) { _boomFrame = f; _boomCount = 0; }
        if (_boomCount >= 2) return;
        float size = sc < 1.5f ? sc : 1.5f;
        float reach = 700f + 900f * size;
        float k = 1f - dist / reach;
        if (k <= 0.04f) return;
        string name = _boomNext switch { 0 => "noise_flt_boom_1", 1 => "noise_flt_boom_2", _ => "noise_flt_boom_3" };
        _boomNext = (_boomNext + 1) % 3;
        var c = (k < 0.5f ? MrpBundle.Clip(name + "_m") : null) ?? MrpBundle.Clip(name);
        if (!c) return;
        _boomCount++;
        Shot(c, (0.5f + 0.5f * size / 1.5f) * (0.25f + 0.75f * k * k), x, y, z, true);
        // 近い爆発の間は噴射と警報を沈める (爆発の後の静けさで次の音が立つ)
        if (k > 0.6f) { Duck = System.Math.Min(Duck, 0.45f); _duckHold = System.Math.Max(_duckHold, 0.35f); }
    }

    // 光弾が船体に当たった音。inside = 見ている人の乗る船に当たった (船の中で聞く音をそのまま)。
    // ほかの船への当たりは外から聞くこもった音を小さく
    private static float _hullFarAt, _hullOwnAt;
    internal static bool HullHit(float vol, bool inside, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure()) return false;
        int f = Time.frameCount;
        if (f != _hullFrame) { _hullFrame = f; _hullCount = 0; }
        if (_hullCount >= 2) return false;
        // 鳴りが 1 秒ほど残る音なので、当たり続けても重ねすぎない (乗っている船は 0.3 秒・他の船は 0.12 秒に 1 つ)
        float now = Time.unscaledTime;
        if (inside)
        {
            if (now - _hullOwnAt < 0.3f) return false;
            _hullOwnAt = now;
        }
        else
        {
            if (now - _hullFarAt < 0.12f) return false;
            _hullFarAt = now;
        }
        string name = _hullNext switch { 0 => "noise_flt_hullhit_1", 1 => "noise_flt_hullhit_2", _ => "noise_flt_hullhit_3" };
        var c = (inside ? null : MrpBundle.Clip(name + "_m")) ?? MrpBundle.Clip(name);
        _hullNext = (_hullNext + 1) % 3;
        if (!c) return false;
        _hullCount++;
        if (inside) _shot.PlayOneShot(c, 0.7f * vol);
        else Shot(c, 0.3f * vol, x, y, z, true);
        return true;
    }

    // 船体が化物の技を受けた音 (kind 0 = 光の柱に焼かれる・1 = 噛み砕かれる・2 = 大技や地面に叩かれる・3 = 花びらの弾)。
    // inside = 聞く人の乗る船が受けた (船の中で聞く音をそのまま・届くまでの遅れを付けない)。thrown = 吹き飛ばされて回る間の軋みを重ねる
    private static double _searAt, _peltAt;
    private static int _hullSlamNext, _searNext, _peltNext;
    internal static int Strucks;
    internal static void Struck(int kind, float vol, bool inside, bool thrown, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure()) return;
        double now = FlightWire.Mono();
        string name;
        if (kind == 0)
        {
            // 柱は当たり続ける間に何度も届くので、焼ける音は重ねすぎない
            if (now - _searAt < 0.35) return;
            _searAt = now;
            name = (_searNext ^= 1) == 0 ? "hull_sear_1" : "hull_sear_2";
        }
        else if (kind == 3)
        {
            if (now - _peltAt < 0.08) return;
            _peltAt = now;
            _peltNext = (_peltNext + 1) % 3;
            name = "hull_pelt_" + (_peltNext + 1);
        }
        else if (kind == 1) name = "hull_bite";
        else name = (_hullSlamNext ^= 1) == 0 ? "hull_slam_1" : "hull_slam_2";
        var c = (inside ? null : Hearing.Clip(name + "_m")) ?? Hearing.Clip(name);
        if (!c) return;
        Strucks++;
        if (inside)
        {
            _shot.PlayOneShot(c, (kind == 3 ? 0.5f : 0.9f) * vol);
            if (thrown) { var g = Hearing.Clip("hull_groan"); if (g) _shot.PlayOneShot(g, 0.55f * vol); }
            // 重い一撃の間は噴射と警報を沈める (被弾の後の静けさで次の音が立つ)
            if (kind == 1 || kind == 2) { Duck = System.Math.Min(Duck, 0.4f); _duckHold = System.Math.Max(_duckHold, 0.4f); }
        }
        else Shot(c, (kind == 3 ? 0.3f : 0.6f) * vol, x, y, z, true);
    }

    // 他の機体がすぐ横を抜けた音
    internal static void Flyby(float vol)
    {
        if (!Ensure()) return;
        var c = MrpBundle.Clip(_flybyNext == 0 ? "noise_flt_flyby_1" : "noise_flt_flyby_2");
        _flybyNext ^= 1;
        if (c) _shot.PlayOneShot(c, 0.7f * vol);
    }

    // 映像の台本が時刻で鳴らす音 (1 幕が開く / 2 幕が閉じる / 3 光の柱の前触れ / 4 光の柱 / 5 根が機体を叩く / 6 根が船を掴む /
    // 7 敵機がカメラの脇を抜ける / 8 船がカメラの脇を抜ける / 9 船の機動 (横転・宙返り・幕を駆け上がる・引きずり込まれる) / 10 すぐ脇を抜ける物の風切り /
    // 11 根が路面を割って這う / 12 根が路面を叩く / 13 遠くの地鳴り / 14 噴射を鳴らす大きさ (0 = 鳴らさない) / 15 噴射の出力の上乗せ /
    // 16 幕が焼け落ちる / 17 化物が現れる (咆哮) / 18 鳴っている音を一度に止める (静けさを作る))
    private static int _lashNext, _passNext, _gustNext, _whipNext, _slamNext, _heaveNext;
    internal static void Cue(int id, float vol)
    {
        if (!Ensure()) return;
        if (id == 4)
        {
            // 柱は戦闘の化物の柱と同じ音 (近くで聞く音のまま)
            var b = Hearing.Clip("abyss_beam");
            var arc = Hearing.Clip("abyss_beam_arc");
            if (b) _shot.PlayOneShot(b, 0.9f * vol);
            if (arc) _shot.PlayOneShot(arc, 0.55f * vol);
            return;
        }
        string name = id switch
        {
            1 => "noise_flt_gate_open",
            2 => "noise_flt_gate_close",
            3 => "noise_flt_beam_warn",
            5 => (_lashNext ^= 1) == 1 ? "noise_flt_root_lash_1" : "noise_flt_root_lash_2",
            6 => "noise_flt_root_grab",
            7 => (_passNext = (_passNext + 1) % 3) switch { 0 => "noise_flt_pass_1", 1 => "noise_flt_pass_2", _ => "noise_flt_pass_3" },
            8 => "noise_flt_shippass",
            9 => (_gustNext ^= 1) == 1 ? "flight_bank_1" : "flight_bank_2",
            10 => (_whipNext ^= 1) == 1 ? "noise_flt_whip_1" : "noise_flt_whip_2",
            11 => "noise_flt_root_crawl",
            12 => (_slamNext ^= 1) == 1 ? "noise_flt_root_slam_1" : "noise_flt_root_slam_2",
            13 => "noise_flt_quake_far",
            16 => "noise_flt_gate_burn",
            17 => "noise_flt_boss_reveal",
            19 => "noise_flt_gate_pour",
            _ => null,
        };
        // 鳴り終わっていない音 (地鳴り・根の這う音の尾) を切って、次の音までを無音にする
        if (id == 18) { _shot.Stop(); return; }
        if (id == 20) { Drain(); return; }
        // 21 遠くのおりん・22 根が街を放して引いていく・24 街が流れ落ちて無くなる・25 振り返る低い唸り・26 閉じた幕が流れ落ちる・27 電波塔が倒れる・
        // 28 化物が根を引き抜いて地面を離れる・29 化物が空の奥へ飛び去る・30 宙の化物が花びらで空気を掻く一押し・31 振り切った花びらが空気を薙ぐ (化物が退く映像)
        if (id is >= 21 and <= 31 and not 23)
        {
            var far = Hearing.Clip(id switch
            {
                21 => "retreat_call", 22 => "retreat_leave", 24 => "retreat_melt", 25 => "retreat_look", 26 => "retreat_fall", 27 => "retreat_tower",
                28 => "retreat_lift", 29 => "retreat_launch", 30 => (_heaveNext ^= 1) == 1 ? "retreat_heave_1" : "retreat_heave_2", _ => "retreat_sweep",
            });
            if (far) _shot.PlayOneShot(far, vol);
            // 飛び去る音は映像の山場なので、咆哮と同じく 2 枚重ねて倍の大きさにする (1 枚の上限では昇る間の轟きと並んでしまう)
            if (far && id == 29) _shot.PlayOneShot(far, vol);
            return;
        }
        if (id == 14) { if (CineEngine >= 0f) CineEngine = vol; return; }
        if (id == 15) { CineBoost = System.Math.Clamp(vol, 0f, 1f); return; }
        if (name == null) return;
        var c = Hearing.Clip(name);
        // 噴射が鳴っている間は、船が脇を抜ける時の轟きを鳴り続ける噴射が距離と速さで自分で出す。重ねるのは風を切る分だけ
        bool jetPass = id == 8 && CineEngine > 0f;
        if (c) _shot.PlayOneShot(c, jetPass ? 0.45f * vol : vol);
        // 咆哮は同じ音をもう 1 枚重ねて倍の大きさにする (1 枚の上限では、前の場面の地鳴りと同じ大きさにしかならない)
        if (c && id == 17) _shot.PlayOneShot(c, vol);
        // 掴まれた後は噴射を沈めて、船体のうめきを前に出す
        if (id == 6) { Duck = System.Math.Min(Duck, 0.6f); _duckHold = System.Math.Max(_duckHold, 2.5f); }
        // 脇を抜ける音と風の間は噴射を少し沈める (鳴り続ける噴射に埋もれる)
        // 根が這う間は船が映らないので、噴射を深く沈めて地鳴りだけを聞かせる
        else if (id == 11) { Duck = System.Math.Min(Duck, 0.25f); _duckHold = System.Math.Max(_duckHold, 4.2f); }
        // 咆哮の間は、ほかの鳴り続ける音を深く沈める
        else if (id == 17) { Duck = System.Math.Min(Duck, 0.2f); _duckHold = System.Math.Max(_duckHold, 3.5f); }
        else if (id >= 7 && !jetPass) { Duck = System.Math.Min(Duck, 0.65f); _duckHold = System.Math.Max(_duckHold, id == 9 ? 1.4f : 0.6f); }
    }

    // 主砲を撃った音 (連射で同じに聞こえないよう 3 つを順に)・溜め撃ちは別の音・foe = 敵機の軽い砲 (2 つを順に)
    internal static void Fire(bool big, float vol, bool foe = false, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure()) return;
        string name = big ? "noise_flt_fire_big"
            : foe ? ((_fireNext & 1) == 0 ? "noise_flt_foefire_1" : "noise_flt_foefire_2")
            : _fireNext switch { 0 => "noise_flt_fire_1", 1 => "noise_flt_fire_2", _ => "noise_flt_fire_3" };
        _fireNext = (_fireNext + 1) % 3;
        var c = MrpBundle.Clip(name);
        Shot(c, (big ? 0.85f : 0.42f) * vol, x, y, z, true);
    }

    // 船がビルを擦っている間 (擦れの出来事が来るたびに少し延ばす)。k = 強さ 0..1
    private static AudioSource _scrape;
    private static float _scrapeHold, _scrapeVol = -1f;
    private static int _bldNext;

    internal static void Scrape(float k)
    {
        if (!Ensure()) return;
        if (!_scrape)
        {
            var c = MrpBundle.Clip("noise_flt_scrape_loop");
            if (!c) return;
            _scrape = Make(_sm, true, c);
        }
        _scrapeHold = 0.18f;
        float v = 0.3f + 0.45f * k;
        if (_scrapeVol <= 0f) { _scrape.volume = v; _scrape.pitch = 0.9f + 0.2f * k; _scrape.Play(); _scrapeVol = v; }
        else if (v > _scrapeVol + 0.05f) { _scrapeVol = v; _scrape.volume = v; }
    }

    // 毎フレーム: 擦れの出来事が途切れたら擦れの音を止める
    internal static void TickScrape(float dt)
    {
        if (_scrapeVol <= 0f) return;
        _scrapeHold -= dt;
        if (_scrapeHold > 0f) return;
        _scrape.Stop();
        _scrapeVol = -1f;
    }

    // 正面からぶつかった (k = 強さ 0..1)
    internal static void Crash(float k)
    {
        if (!Ensure()) return;
        var c = MrpBundle.Clip("noise_flt_crash");
        if (c) _shot.PlayOneShot(c, 0.55f + 0.4f * k);
    }

    // ビルが燃え始めた (外壁にひびが走って剥がれ、火が回る)
    internal static void BuildingBurn(float vol, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure() || vol <= 0.02f) return;
        Shot(MrpBundle.Clip("noise_flt_bldburn"), 0.7f * vol, x, y, z, true);
    }

    // ビルが崩れ始めた (h = 高さ・高いほど低く長く聞こえるよう少し下げる)
    internal static void BuildingCollapse(float vol, float h, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure() || vol <= 0.02f) return;
        var c = MrpBundle.Clip("noise_flt_collapse");
        if (!c) return;
        // 高さは鳴り始めの時だけ決める (鳴っている途中で変えると先の崩れの音程まで揺れる)
        if (!_collapse) _collapse = Make(_sm, false, c);
        if (!_collapse.isPlaying)
        {
            _collapse.pitch = Mathf.Clamp(1.15f - h / 900f, 0.65f, 1.1f);
            float pan = 0f;
            if (_earOk && !float.IsNaN(x)) Place(x, y, z, 0f, 0f, 0f, out pan, out _, out _);
            _collapse.panStereo = pan;
        }
        _collapse.PlayOneShot(c, 0.95f * vol);
    }

    private static AudioSource _collapse;

    // 光弾がビルに当たった (vol = 離れるほど小さく)
    internal static void BuildingHit(float vol, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure()) return;
        _bldNext = (_bldNext + 1) % 3;
        Shot(MrpBundle.Clip("noise_flt_bldhit_" + (_bldNext + 1)), 0.5f * vol, x, y, z, true);
    }

    private static int _splashNext;

    // 光弾が川面に当たった (水を打つ音・蒸気・崩れる水柱・落ちる粒)
    internal static void Splash(float vol, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure()) return;
        _splashNext = (_splashNext + 1) % 2;
        Shot(MrpBundle.Clip("noise_flt_splash_" + (_splashNext + 1)), 0.55f * vol, x, y, z, true);
    }

    // 撃たれた車が爆ぜた (ガラスが割れ、燃料に火が回って燃え広がる)
    internal static void CarBoom(float vol, float x = float.NaN, float y = 0f, float z = 0f)
    {
        if (!Ensure() || vol <= 0.02f) return;
        Shot(MrpBundle.Clip("noise_flt_car_boom"), 0.85f * vol, x, y, z, true);
    }

    private static AudioSource _carAlarm;
    private static int _hornNext;

    // 防犯アラームの鳴り続ける音 (vol 0 で止める)
    internal static void CarAlarm(float vol)
    {
        if (vol <= 0f)
        {
            if (_carAlarm) _carAlarm.Stop();
            return;
        }
        if (!Ensure()) return;
        if (!_carAlarm)
        {
            var c = MrpBundle.Clip("noise_flt_car_alarm_loop");
            if (!c) return;
            _carAlarm = Make(_sm, true, c);
        }
        _carAlarm.volume = vol;
        if (!_carAlarm.isPlaying) _carAlarm.Play();
    }

    // 船が低く抜けた時の下の車のクラクション (skid = タイヤがきしむ急ブレーキも重ねる)
    internal static void Horn(float vol, bool skid)
    {
        if (!Ensure()) return;
        _hornNext = (_hornNext + 1) % 2;
        var c = MrpBundle.Clip("noise_flt_horn_" + (_hornNext + 1));
        if (c) _shot.PlayOneShot(c, 0.6f * vol);
        if (!skid) return;
        var k = MrpBundle.Clip("noise_flt_skid");
        if (k) _shot.PlayOneShot(k, 0.5f * vol);
    }

    // 確かめ用: 鳴り続ける口の今の大きさ (噴射・姿勢の噴射・化物の気配・警報・擦れ・沈み・映像の間の噴射の倍率)
    internal static string LoopStat() => System.FormattableString.Invariant($"eng={_vol:0.00} rcs={_rcsVol:0.00} body={_bodyVol:0.00} pres={_presVol:0.00} siren={_sirenVol:0.00} scrape={_scrapeVol:0.00} duck={Duck:0.00} gain={EngineGain:0.00} cine={CineEngine:0.00}/{_cineLv:0.00} jet={_jetVol[0]:0.00}/{_jetVol[1]:0.00}/{_jetVol[2]:0.00}/{_jetVol[3]:0.00} pitch={_jetPitch[0]:0.00} d={_jetDist:0} close={_jetClose:0} side={_jetSide:0.00} boost={CineBoost:0.00}");

    internal static void Stop()
    {
        if (!_ready) return;
        if (_scrape) _scrape.Stop();
        _scrapeVol = -1f;
        if (_collapse) _collapse.Stop();
        _engine.Stop();
        _rcs.Stop();
        if (_siren) _siren.Stop();
        if (_carAlarm) _carAlarm.Stop();
        if (_presence) _presence.Stop();
        _presVol = -1f;
        StopBody();
        Duck = 1f;
        _duckHold = 0f;
        EngineGain = 1f;
        CineEngine = -1f;
        CineBoost = 0f;
        StopJet();
        CineRain = 0f;
        StopRain();
        _sirenVol = -1f;
        _shot.Stop();
        for (int i = 0; i < Voices; i++) { if (_vo[i] && _voEnd[i] > 0) _vo[i].Stop(); _voEnd[i] = 0; }
        if (_gripVol > 0f) { _gripSlide.Stop(); _gripVol = -1f; }
        _voLive = 0;
        _earOk = false;
        _earVx = _earVy = _earVz = 0f;
        _nearLv = _nearNow = 0f;
        _ownIn = 0f;
        _vol = _pitch = _rcsVol = -1f;
    }

    // 根を張った化物の技の音 (0 溜め・1 柱・2 噛む・3 段が上がる)。化物が大きいので街のどこにいても聞こえ、遠いほどこもった音へ寄る。
    // 自分が化物なら近い音のまま
    private static readonly string[] AbyssNames = { "abyss_charge", "abyss_beam", "abyss_bite", "abyss_rage" };
    internal static void Abyss(int kind, Vector3 at, Vector3 me, bool mine)
    {
        if (kind < 0 || kind >= AbyssNames.Length) return;
        var sm = SoundManager.Instance;
        if (!sm) return;
        float d = mine ? 0f : Vector3.Distance(at, me);
        bool far = d > 900f && kind != 0;
        var clip = Hearing.Clip(far ? AbyssNames[kind] + "_m" : AbyssNames[kind]) ?? Hearing.Clip(AbyssNames[kind]);
        if (!clip) return;
        float vol = System.Math.Clamp(1.1f - d / 2600f, 0.25f, 1f) * (kind == 0 ? 0.7f : 1f);
        // 自分が化物なら真ん中から。受ける側は化物のいる側から聞こえる (予告の溜めも技の瞬間も、見た目と同時に鳴らす)
        float px = mine ? float.NaN : at.x, py = at.y, pz = at.z;
        Shot(clip, vol, px, py, pz);
        // 重ねる層: 溜め = 空気が化物へ吸い寄せられて街の窓ガラスが枠の中で震える (他の音は沈む)・
        // 柱 = 空気が焼ける放電の唸りと、遠くで鳴っているようなリードオルガンの和音
        string layer = kind == 0 ? "abyss_draw" : kind == 1 ? "abyss_beam_arc" : null;
        if (layer != null)
        {
            var lc = Hearing.Clip(far ? layer + "_m" : layer) ?? Hearing.Clip(layer);
            Shot(lc, vol * (kind == 0 ? 0.8f : 0.6f), px, py, pz);
        }
        if (kind == 0) _duckHold = Monster.ChargeSec + 0.6f;     // 溜めの間は街の音が引く (柱が出た瞬間に戻る)
        else if (kind == 1) _duckHold = 0f;
    }

    // 化物になった人が初めて吠える (自分の体の中から響く低い地鳴りを重ねる)
    internal static void Wake()
    {
        if (!Ensure()) return;
        Shot(Hearing.Clip("abyss_rage"), 1f, float.NaN, 0f, 0f);
        Shot(Hearing.Clip("abyss_quake"), 0.8f, float.NaN, 0f, 0f);
    }

    // 化物の技の地面の波が自分の所を通った (k = 強さ 0..1)。弱い揺れはこもった音で
    internal static void Quake(float k)
    {
        var sm = SoundManager.Instance;
        if (!sm || k < 0.05f) return;
        var clip = (k < 0.35f ? Hearing.Clip("abyss_quake_m") : null) ?? Hearing.Clip("abyss_quake");
        if (clip) sm.PlaySound(clip, false, System.Math.Clamp(0.35f + 0.65f * k, 0f, 1f), sm.SfxChannel);
    }

    // 停電の前線が自分の船を通り、船の電気も吸われた (席の本人だけ)
    internal static void Drain()
    {
        var sm = SoundManager.Instance;
        if (!sm) return;
        var clip = Hearing.Clip("abyss_drain");
        if (clip) sm.PlaySound(clip, false, 0.6f, sm.SfxChannel);
    }

    // 他の音を沈める倍率 (化物が力を溜めている間)。エンジンと警報に掛ける
    internal static float Duck = 1f;
    private static float _duckHold;
    private static AudioSource _presence;
    private static float _presVol = -1f;

    // 毎フレーム (3D の場面の間だけ): 化物の気配 (巨大な喉の息と、近くの変電設備の唸り) を距離で鳴らし、沈みを戻す。
    // dist < 0 = 化物がいない。mine = 自分が化物 (自分の息は小さく)
    internal static void TickMonster(float dt, float dist, bool mine)
    {
        _duckHold -= dt;
        float dt0 = _duckHold > 0f ? 0.3f : 1f;
        float k = dt0 < Duck ? 1f - (float)System.Math.Exp(-dt * 6f) : 1f - (float)System.Math.Exp(-dt * 3f);
        float nd = Duck + (dt0 - Duck) * k;
        if (System.Math.Abs(nd - Duck) > 0.002f) Duck = nd; else Duck = dt0;
        float v = dist < 0f ? 0f : mine ? 0.16f : System.Math.Clamp(0.55f - dist / 3600f, 0.06f, 0.55f);
        if (v <= 0f)
        {
            if (_presVol > 0f) { if (_presence) _presence.Stop(); _presVol = -1f; }
            return;
        }
        if (!Ensure()) return;
        if (!_presence)
        {
            var c = Hearing.Clip("abyss_presence");
            if (!c) return;
            _presence = Make(_sm, true, c);
        }
        if (_presVol <= 0f) { _presence.volume = v; _presence.Play(); _presVol = v; return; }
        if (System.Math.Abs(v - _presVol) > 0.01f) { _presVol = v; _presence.volume = v; }
    }
    // 化物の大技 (Rites) の音。始まり (cue 0) は予告のおりんと種類ごとの前触れ、cue 1 は技が出る瞬間。
    // 大技は場の広い所で起きるので、狙いが遠いほど小さく (自分が狙いの近くなら一番大きい)
    private static readonly string[,] RiteNames =
    {
        { "rite_roots_crawl", "rite_roots_burst" },
        { "rite_curtain_fall", "rite_curtain_close" },
        { "rite_coffin_gather", "rite_coffin_seal" },
        { "rite_procession_form", "rite_procession_march" },
    };
    // 花の弾幕 (cue 0 = 出した時)。化物の人の手元で鳴らす
    internal static void Bloom(int kind, int cue, float vol)
    {
        var sm = SoundManager.Instance;
        if (!sm || kind < 1 || kind > 3 || cue != 0) return;
        var clip = Hearing.Clip(BloomNames[kind - 1]);
        if (clip) sm.PlaySound(clip, false, vol, sm.SfxChannel);
    }
    private static readonly string[] BloomNames = { "bloom_sange", "bloom_higan", "bloom_kiku" };

    internal static void Rite(int kind, int cue, Vector3 at, Vector3 me)
    {
        if (kind < 1 || kind > 4 || cue < 0 || cue > 1) return;
        var sm = SoundManager.Instance;
        if (!sm) return;
        float d = Vector3.Distance(at, me);
        float vol = System.Math.Clamp(1.15f - d / 3200f, 0.35f, 1f);
        if (cue == 0)
        {
            var orin = Hearing.Clip("rite_orin");
            if (orin) sm.PlaySound(orin, false, 0.8f, sm.SfxChannel);
        }
        var clip = Hearing.Clip(RiteNames[kind - 1, cue]);
        if (clip) sm.PlaySound(clip, false, vol, sm.SfxChannel);
    }
}
