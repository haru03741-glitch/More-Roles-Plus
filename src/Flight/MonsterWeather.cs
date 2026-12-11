using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物の力が空と風を変える (どの画面でも、全員が持つ化物の耐久の写しと技の出来事から同じに決まり、通信は増えない):
//   ・段 (耐久) で空が移る: 蕾 = 今の夜空・開花 = 巣の上で雲が回り始め空が夕暮れの色へずれる・裏返り = 雲の渦が巣の上に目を開け、
//     太陽の無い夕暮れの色に染まり霧雨が降る。段の境目は耐久の写しから決めるので、途中で席に座った人も同じ空になる。
//   ・風: 巣を回る渦 (段で強まる)・溜めで巣へ吸い込む・柱/段上がり/大技で外へ走る突風の前線・大技の吹き下ろし・
//     鯨幕の前は風が止む (静寂から一気に)。風は C++ が場所ごとに出して席の船を流し (速さへは入れない = 当たりの傷みは増えない)、
//     煙・霧・塵・霧雨も同じ風で流れる。合計の速さは巡航の 0.45 倍までなので、逆らえば必ず進める。
//   ・倒した時: 巣から外へ雲が裂け、風がやみ、月が出る (席の人と化物の人は少しの間 3D に残って見る)。
// 空へは全体の値 (_MrpFltWx・_MrpFltWx2)、街の霞の色へは FlightCity.Weather、風の場は FlightNative.Wind
internal static unsafe class MonsterWeather
{
    private static readonly int WxId = Shader.PropertyToID("_MrpFltWx");
    private static readonly int Wx2Id = Shader.PropertyToID("_MrpFltWx2");
    private static readonly int LightId = Shader.PropertyToID("_MrpFltLight");

    // 段ごとの目標 (0 蕾・1 開花・2 裏返り)
    private static readonly float[] StageVortex = { 0f, 0.5f, 1f };
    private static readonly float[] StageDusk = { 0f, 0.35f, 1f };
    private static readonly float[] StageRain = { 0f, 0f, 0.75f };
    private static readonly float[] StageTurb = { 0.15f, 0.4f, 0.75f };
    private static readonly float[] StageSwirl = { 0f, 7f, 13f };  // 渦の速さ (m/秒・半径 SwirlR の所)
    private const float SwirlR = 1700f;                             // 渦が一番速い半径 (席の船が戦う辺り)
    private const float CapK = 0.45f;                               // 風の速さの上限 (巡航の倍率)
    private const float GustSpeed = 600f;                           // 突風の前線が外へ走る速さ (m/秒)
    private const float GustWidth = 380f;

    private static float _vortex, _dusk, _rain, _turb, _swirl;
    private static float _spin;                // 雲の渦の回った量 (秒)
    private static float _surge;               // 段上がり・大技で渦が一時速まる分 (0..1)
    private static float _inflow;              // 巣へ吸い込む強さ (m/秒・溜めと大技の予告)
    private static float _inflowT = -1f, _inflowLife, _inflowPeak;
    private static float _gustT = -1f, _gustA; // 突風の前線 (出てからの秒・強さ)
    private static float _downT = -1f, _downA; // 吹き下ろし
    private static float _hushT = -1f;         // 鯨幕の前に風が止む
    private static float _flash;               // 雲の中の放電の光
    private static float _clear = -1f;         // 倒した後の晴れ間 (-1 = 無し)
    private static float _nestX, _nestZ;
    private static bool _hasNest, _wrote, _wroteLight;
    private static Vector4 _wx, _wx2, _light;
    private static readonly float[] _wind = new float[12];
    private static int _forceStage = -1;       // 確かめ用 (`flight weather`)
    // 映像が決める雨 (0..1・負 = 映像は雨を決めていない)。化物との戦いの外でも降らせ、段の移りを待たずにその値にする
    private static float _cineRain = -1f;
    internal static void CineRain(float k) => _cineRain = k;

    // 確かめ用: 段を固定する (-1 = 耐久から)
    internal static int ForceStage
    {
        get => _forceStage;
        set { _forceStage = value; if (!Battle.Active) _clear = -1f; }
    }

    internal static string Info()
    {
        // 自分の船の所の風 (C++ の場から)
        string at = "-";
        if (_world != IntPtr.Zero && Arena.LocalShipXyz(out float sx, out float sy, out float sz))
        {
            float* p = stackalloc float[3] { sx, sy, sz };
            float* v = stackalloc float[3];
            FlightNative.WindAt(_world, p, v);
            float dx = sx - _nestX, dz = sz - _nestZ;
            at = $"({v[0]:0.0},{v[1]:0.0},{v[2]:0.0})|{MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]):0.0} r={MathF.Sqrt(dx * dx + dz * dz):0}";
        }
        return $"stage={(_forceStage >= 0 ? _forceStage : Battle.MonsterStage)} vortex={_vortex:0.00} dusk={_dusk:0.00} rain={_rain:0.00} turb={_turb:0.00} swirl={_swirl:0.0} " +
            $"inflow={_inflow:0.0} gust={(_gustT >= 0f ? GustSpeed * _gustT : 0f):0}/{_gustA:0.0} down={_downA:0.0} hush={(_hushT >= 0f ? 1 : 0)} flash={_flash:0.00} clear={_clear:0.00} wind={at}";
    }

    private static IntPtr _world;

    // 技の出来事 (MonsterFx.OnAbyss から)。0 溜め・1 柱・2 噛む・3 段が上がる
    internal static void OnAbyss(int kind)
    {
        switch (kind)
        {
            case 0: Inflow(22f, 1.4f); break;
            case 1: _inflowT = -1f; Gust(24f); _flash = Math.Max(_flash, 0.6f); break;
            case 2: Gust(9f); break;
            case 3: Gust(32f); _surge = 1f; _flash = 1f; break;
        }
    }

    // 大技 (MonsterFx.OnRite から)。cue 0 = 予告の始まり・それ以外 = 技が出た瞬間。kind = Rites の種類
    internal static void OnRite(int cue, int kind)
    {
        if (cue == 0)
        {
            // 鯨幕は風が止んで空気が張り詰めてから幕が下りる。ほかは巣へ吸い寄せられる
            if (kind == Rites.Curtain) _hushT = 0f;
            else Inflow(kind == Rites.Encoffin ? 26f : 18f, 2.6f);
            return;
        }
        _hushT = -1f;
        _inflowT = -1f;
        Gust(kind == Rites.Encoffin ? 36f : 30f);
        // 根と鯨幕は上から押さえつける吹き下ろし (地面で外へ広がる)
        if (kind is Rites.Roots or Rites.Curtain) { _downT = 0f; _downA = kind == Rites.Curtain ? 16f : 11f; }
        _surge = 1f;
        _flash = 1f;
    }

    // 化物が倒された (Battle の終わり)。巣から外へ雲が裂けて晴れていく
    internal static void OnDown()
    {
        if (_clear < 0f) _clear = 0f;
        Gust(20f);
        _inflowT = _hushT = -1f;
    }

    private static void Inflow(float a, float life)
    {
        _inflowT = 0f; _inflowLife = life; _inflowPeak = a;
    }

    private static void Gust(float a)
    {
        // 前の前線がまだ強ければ弱い前線で上書きしない
        if (_gustT >= 0f && GustAmp(_gustT, _gustA) > a) return;
        _gustT = 0f; _gustA = a;
    }

    // 前線は外へ走るほど弱まる (4000 m で 1/e)
    private static float GustAmp(float t, float a) => a * MathF.Exp(-GustSpeed * t / 4000f);

    internal static void Reset(IntPtr world)
    {
        _vortex = _dusk = _rain = _turb = _swirl = _spin = _surge = _inflow = _flash = 0f;
        _inflowT = _gustT = _downT = _hushT = _clear = -1f;
        _gustA = _downA = 0f;
        _hasNest = false;
        _forceStage = -1;
        _cineRain = -1f;
        FlightPost.RainK = 0f;
        _world = IntPtr.Zero;
        Array.Clear(_wind, 0, _wind.Length);
        if (world != IntPtr.Zero) fixed (float* w = _wind) FlightNative.Wind(world, w);
        FlightCity.Weather(0f, 0f, 0f);
        if (_wrote)
        {
            _wrote = false;
            _wx.x = _wx.y = _wx.z = _wx.w = 0f;
            _wx2.x = _wx2.y = _wx2.z = _wx2.w = 0f;
            Shader.SetGlobalVector(WxId, _wx);
            Shader.SetGlobalVector(Wx2Id, _wx2);
        }
        if (_wroteLight)
        {
            _wroteLight = false;
            Shader.SetGlobalVector(LightId, new Vector4(0.3f, 0.6f, -0.45f, 1f));
        }
    }

    // 毎フレーム (3D の街の場面の間だけ)。found = 化物が場にいる・bx, bz = 化物の場面の xz・worldDx = 場面からシェーダの世界へのずれ (x)・
    // cruise = 巡航の速さ (風の上限の元)
    internal static void Tick(IntPtr world, float dt, bool found, float bx, float bz, float worldDx, float cruise)
    {
        _world = world;
        bool fight = Battle.Fighting || _clear >= 0f;
        if (!fight && _forceStage < 0 && _cineRain < 0f)
        {
            if (_wrote || _vortex > 0f) Reset(world);
            return;
        }
        if (found) { _nestX = bx; _nestZ = bz; _hasNest = true; }
        if (!_hasNest && _cineRain < 0f) return;

        int stage = _forceStage >= 0 ? _forceStage : Battle.MonsterStage;
        bool clearing = _clear >= 0f;
        float tv = clearing ? 0f : StageVortex[stage], td = clearing ? 0f : StageDusk[stage];
        float tr = clearing ? 0f : StageRain[stage], tt = clearing ? 0f : StageTurb[stage];
        float ts = clearing ? 0f : StageSwirl[stage];
        // 段の移りは 6 秒ほど (段上がりの勢いの間は速く)・晴れていく時は 4 秒
        float k = Math.Min(dt * (clearing ? 0.5f : 0.25f + 0.9f * _surge), 1f);
        // 晴れていく間も雲の厚さはゆっくり抜ける (裂け目が広がっていくのを見せる)
        _vortex += (tv - _vortex) * (clearing ? Math.Min(dt * 0.15f, 1f) : k);
        _dusk += (td - _dusk) * k;
        if (_cineRain >= 0f) _rain = _cineRain; else _rain += (tr - _rain) * k;
        _turb += (tt - _turb) * Math.Min(dt * 0.6f, 1f);
        _swirl += (ts - _swirl) * k;
        _surge = Math.Max(0f, _surge - dt * 0.35f);
        _spin += dt * (0.4f + 0.8f * _vortex + 2.2f * _surge);
        if (_spin > 1e5f) _spin -= 1e5f;

        // 吸い込み: 0.4 秒で立ち上がり、寿命の後 0.5 秒で抜ける
        _inflow = 0f;
        if (_inflowT >= 0f)
        {
            _inflowT += dt;
            float up = Math.Min(_inflowT / 0.4f, 1f), down = Math.Clamp((_inflowT - _inflowLife) / 0.5f, 0f, 1f);
            _inflow = _inflowPeak * up * (1f - down);
            if (down >= 1f) _inflowT = -1f;
        }
        float gustR = 0f, gustA = 0f;
        if (_gustT >= 0f)
        {
            _gustT += dt;
            gustR = GustSpeed * _gustT;
            gustA = GustAmp(_gustT, _gustA);
            if (gustR > 9000f) _gustT = -1f;
        }
        float down2 = 0f;
        if (_downT >= 0f)
        {
            _downT += dt;
            down2 = _downA * Math.Min(_downT / 0.5f, 1f) * MathF.Exp(-Math.Max(_downT - 1.5f, 0f) / 1.2f);
            if (_downT > 6f) _downT = -1f;
        }
        // 鯨幕の前は 0.6 秒で風が 15% まで落ちる
        float hush = 1f;
        if (_hushT >= 0f) { _hushT += dt; hush = 1f - 0.85f * Math.Min(_hushT / 0.6f, 1f); if (_hushT > 4f) _hushT = -1f; }
        // 倒した後: 6 秒で晴れ、風は 2 秒で静まる
        float calm = 1f;
        if (clearing) { _clear = Math.Min(_clear + dt / 6.5f, 1f); calm = Math.Max(0f, 1f - _clear * 3f); }

        // 雲の中の放電の光: 化物が電気を集める光と、技の閃光から
        _flash = Math.Max(_flash - dt * 1.4f, 0f);
        float flash = Math.Clamp(Math.Max(_flash, Math.Max(MonsterFx.Charge * 0.45f, MonsterFx.Flash * 0.8f)), 0f, 1f);

        _wind[0] = _nestX; _wind[1] = _nestZ;
        _wind[2] = _swirl * (1f + 0.6f * _surge) * hush * calm;
        _wind[3] = SwirlR;
        _wind[4] = -_inflow * hush;
        _wind[5] = gustA > 0.5f ? Math.Max(gustR, 1f) : 0f;
        _wind[6] = gustA;
        _wind[7] = GustWidth;
        _wind[8] = down2;
        _wind[9] = _turb * hush * calm;
        _wind[10] = _rain;
        // 濡れた路面・遠くの雨の幕・雨の夜の色は映像の雨の間だけ (戦いの間の雨は雨粒だけ)
        float wet = _cineRain >= 0f ? _rain : 0f;
        FlightPost.RainK = wet;
        _wind[11] = CapK * cruise;
        fixed (float* w = _wind) FlightNative.Wind(world, w);

        // 段の値は移りが済むと止まるので、変わった時だけ書く (渦の回りの _wx2 は毎フレーム動く)
        float cw = clearing ? Smooth(_clear) : 0f;
        if (!_wrote || Math.Abs(_wx.x - _vortex) > 1e-4f || Math.Abs(_wx.y - _dusk) > 1e-4f || Math.Abs(_wx.z - wet) > 1e-4f || _wx.w != cw)
        {
            _wx.x = _vortex; _wx.y = _dusk; _wx.z = wet; _wx.w = cw;
            Shader.SetGlobalVector(WxId, _wx);
        }
        _wx2.x = _nestX + worldDx; _wx2.y = _nestZ; _wx2.z = _spin; _wx2.w = flash;
        Shader.SetGlobalVector(Wx2Id, _wx2);
        _wrote = true;
        FlightCity.Weather(_dusk, _rain, _wx.w, _cineRain >= 0f);
        // 晴れ間の月明かりが街と船を照らす
        if (clearing && (!_wroteLight || _light.w != 1f + 0.6f * _wx.w))
        {
            _wroteLight = true;
            // 構造体のフィールドだけを変えて渡す (Vector4 の生成は interop)
            _light.x = 0.3f; _light.y = 0.6f; _light.z = -0.45f; _light.w = 1f + 0.6f * _wx.w;
            Shader.SetGlobalVector(LightId, _light);
        }
    }

    private static float Smooth(float x) => x * x * (3f - 2f * x);

    // 倒した後に晴れていく途中か (Battle が 3D に残る間)
    internal static bool Clearing => _clear >= 0f;
}
