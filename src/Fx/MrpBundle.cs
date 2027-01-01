// Based on https://github.com/waffle-ful/Aeterna-End-K-not Modules/FxShaderBundle.cs (GPL-3.0)
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// DLL に埋め込んだ AssetBundle (mrp_fx) を読み、シェーダ入りのマテリアルを渡す。
// Android の libunity には同期の AssetBundle.LoadAsset と LoadFromMemoryAsync が無いので、
// LoadFromMemory + LoadAssetAsync の組み合わせだけを使う (全環境共通)。
internal static class MrpBundle
{
    private const string ResourceName = "MoreRolesPlus.Resources.Bundles.mrp_fx.bundle";
    private const string TerrainMatPath = "assets/generated/terrain.mat";
    private const string WaterMatPath = "assets/generated/water.mat";
    private const string WadeMatPath = "assets/generated/water_wade.mat";
    private const string FireFloorMatPath = "assets/generated/firefloor.mat";
    private const string FlameMatPath = "assets/generated/flame.mat";
    private const string PlayerGradMatPath = "assets/generated/playergrad.mat";
    private const string RiftWarpMatPath = "assets/generated/riftwarp.mat";
    private const string MapMeltMatPath = "assets/generated/mapmelt.mat";
    private static readonly string[] OvergrowMatPaths = { "assets/generated/overgrow.mat", "assets/generated/overgrowmelt.mat", "assets/generated/overgrowtree.mat" };
    private const string UiFireMatPath = "assets/generated/uifire.mat";
    private const string UiBarMatPath = "assets/generated/uibar.mat";
    private const string NovaBeamMatPath = "assets/generated/novabeam.mat";
    private const string OrbitMatPath = "assets/generated/cosmeticorbit.mat";
    private const string FloorDepthMatPath = "assets/generated/floordepth.mat";
    private const string DarkShipMatPath = "assets/generated/darkship.mat";
    private const string EchoVeilMatPath = "assets/generated/echoveil.mat";
    private static readonly string[] KatanaMatPaths = { "assets/generated/katanaplate.mat", "assets/generated/katanaframe.mat", "assets/generated/katanaflash.mat", "assets/generated/katanaattire.mat" };

    private static AssetBundle _bundle;
    private static AssetBundleRequest _terrainReq, _waterReq, _wadeReq, _fireFloorReq, _flameReq, _gradReq, _riftReq;
    private static bool _failed, _waterFailed, _fireFailed, _gradFailed, _riftFailed;

    // 壁を壊した音・導火線・水漏れ・外壁の穴・家具がぶつかる音・エモートの音 (BreakNoise と DecompSound が鳴らす)・サムライ・機関銃と大砲の音。マテリアルの後に読む。<名前>_m = 遠い・壁越しのこもった音
    private static readonly string[] ClipNames = MakeClipNames();
    private static readonly AssetBundleRequest[] ClipReqs = new AssetBundleRequest[ClipNames.Length];
    private static readonly bool[] ClipDone = new bool[ClipNames.Length];
    private static readonly Dictionary<string, AudioClip> Clips = new();
    private static int _clipsLeft = ClipNames.Length;

    // ここに無い名前の音はバンドルに入っていても読まれず、鳴らしても無音になる (音を足したらここにも足す)
    private static string[] MakeClipNames()
    {
        var names = new List<string>
        {
            "noise_boom", "noise_fuse", "noise_leak", "noise_splash_1", "noise_splash_2", "noise_splash_3",
            "noise_decomp_breach", "noise_decomp_loop", "noise_decomp_whistle", "noise_decomp_seal",
            "noise_bump_small_1", "noise_bump_small_2", "noise_bump_small_3",
            "noise_bump_heavy_1", "noise_bump_heavy_2", "noise_bump_clash_1", "noise_bump_clash_2",
            "noise_fire_loop", "noise_fire_ignite", "noise_steam", "noise_flare", "noise_arc",
            "noise_portal_open", "noise_portal_pass", "noise_portal_close", "noise_portal_crack", "noise_portal_break",
            "noise_drone_loop",
            "noise_emote_clap_1", "noise_emote_clap_2", "noise_emote_clap_3", "noise_emote_land_1", "noise_emote_land_2",
            "noise_emote_push", "noise_emote_swish_1", "noise_emote_swish_2", "noise_emote_rustle",
            "noise_samurai_swing_1", "noise_samurai_swing_2", "noise_samurai_swing_3", "noise_samurai_iai",
            "noise_samurai_rend", "noise_samurai_rend_max", "noise_samurai_delayed_3", "noise_samurai_delayed_6", "noise_samurai_delayed_9",
            "noise_samurai_hit", "noise_samurai_hit_ko", "noise_samurai_clash", "noise_samurai_lock_on", "noise_samurai_lock_break",
            "noise_samurai_lock_loop", "noise_samurai_charge_loop", "noise_samurai_charge_full",
            "noise_samurai_draw", "noise_samurai_slide", "noise_samurai_chin", "noise_samurai_dodge", "noise_samurai_dash", "noise_samurai_spent",
            "noise_gat_fire_loop", "noise_gat_spin_loop", "noise_gat_tail", "noise_gat_raise", "noise_gat_lower",
            "noise_gat_ric_1", "noise_gat_ric_2", "noise_gat_ric_3", "noise_gat_ric_4", "noise_gat_ric_5",
            "noise_gat_hit_1", "noise_gat_hit_2", "noise_gat_hit_3", "noise_gat_case_1", "noise_gat_case_2", "noise_gat_case_3",
            "noise_gat_flesh_1", "noise_gat_flesh_2", "noise_gat_flesh_3",
            "noise_rl_load", "noise_rl_bang_1", "noise_rl_bang_2", "noise_rl_bang_3", "noise_rl_escape", "noise_rl_shatter", "noise_rl_fire", "noise_rl_fly_loop", "noise_rl_blast",
            "noise_guess_aim", "noise_guess_shot", "noise_pusher_shove", "noise_foam_tear",
            "noise_flt_engine_loop", "noise_flt_ignite",
            "noise_flt_fire_1", "noise_flt_fire_2", "noise_flt_fire_3", "noise_flt_fire_big", "noise_flt_foefire_1", "noise_flt_foefire_2", "noise_flt_siren_loop", "noise_flt_blackout",
            "noise_flt_scrape_loop", "noise_flt_crash", "noise_flt_bldhit_1", "noise_flt_bldhit_2", "noise_flt_bldhit_3", "noise_flt_collapse", "noise_flt_bldburn", "noise_flt_splash_1", "noise_flt_splash_2",
            "noise_flt_car_boom", "noise_flt_car_alarm_loop", "noise_flt_horn_1", "noise_flt_horn_2", "noise_flt_skid",
            "noise_flt_boom_1", "noise_flt_boom_2", "noise_flt_boom_3", "noise_flt_hullhit_1", "noise_flt_hullhit_2", "noise_flt_hullhit_3", "noise_flt_flyby_1", "noise_flt_flyby_2",
            "noise_flt_gate_open", "noise_flt_gate_close", "noise_flt_beam_warn", "noise_flt_root_lash_1", "noise_flt_root_lash_2", "noise_flt_root_grab",
            "noise_flt_pass_1", "noise_flt_pass_2", "noise_flt_pass_3", "noise_flt_shippass", "noise_flt_whip_1", "noise_flt_whip_2",
            "noise_flt_root_crawl", "noise_flt_root_slam_1", "noise_flt_root_slam_2", "noise_flt_quake_far",
            "noise_flt_gate_burn", "noise_flt_gate_pour", "noise_flt_boss_reveal",
        };
        foreach (string mat in new[] { "metal", "stone", "wood" })
        {
            names.Add("noise_hit_" + mat);
            names.Add("noise_crumble_" + mat);
            names.Add("noise_rubble_" + mat);
            names.Add("noise_gat_breach_" + mat);
            names.Add("noise_burn_hit_" + mat);
            names.Add("noise_burn_crumble_" + mat);
        }
        int n = names.Count;
        for (int i = 0; i < n; i++) names.Add(names[i] + "_m");
        names.Add("noise_end_spectate");
        // こもった版を持たない鳴り続ける音
        names.AddRange(new[] { "noise_flt_jet_rear", "noise_flt_jet_front", "noise_flt_jet_far", "noise_flt_jet_cabin" });
        return names.ToArray();
    }

    public static AudioClip Clip(string name) => Clips.TryGetValue(name, out var c) && c ? c : null;
    public static int ClipCount => Clips.Count;

    public static Material TerrainMaterial { get; private set; }
    public static Material WaterMaterial { get; private set; }
    public static Material WadeMaterial { get; private set; }
    public static Material FireFloorMaterial { get; private set; }
    public static Material FlameMaterial { get; private set; }
    // クルーの 2 色のグラデーション (MRP/PlayerGradient)。人形ごとのマテリアルのシェーダだけを差し替えて使う
    public static Shader PlayerGradientShader { get; private set; }
    // 空間の裂け目のせん断 (MRP/RiftWarp)
    public static Material RiftWarpMaterial { get; private set; }
    // 別の空間へ移る時の画面の切り替え (MRP/MapMelt)
    public static Material MapMeltMaterial { get; private set; }

    // 体が根と花に呑まれる (0 = 育ち・1 = 途中で倒れてヘドロへ崩れる・2 = 太い根がねじり上がって木になる)。使う役職が出た時に読む
    public static readonly Material[] OvergrowMaterials = new Material[3];
    private static bool _overgrowWanted, _overgrowFailed;
    private static AssetBundleRequest _overgrowReq;

    public static void WantOvergrow() => _overgrowWanted = true;

    private static void TickOvergrow()
    {
        try
        {
            int i = !OvergrowMaterials[0] ? 0 : !OvergrowMaterials[1] ? 1 : 2;
            _overgrowReq ??= _bundle.LoadAssetAsync(OvergrowMatPaths[i], Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_overgrowReq.isDone) return;
            var mat = _overgrowReq.asset ? _overgrowReq.asset.TryCast<Material>() : null;
            _overgrowReq = null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {OvergrowMatPaths[i]}"); _overgrowFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            OvergrowMaterials[i] = mat;
            Plugin.Logger.LogInfo($"bundle overgrow: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle overgrow: {e}"); _overgrowFailed = true; }
    }
    // 船がひしむ時の絵: 0 = 床を走るひび・1 = 天井から落ちる物・2 = 船の外に映す街・3 = マップが魔界の街へ変わる地面・4 = その時に溶けるマップの物。使う出来事が始まる時に読む
    public static readonly Material[] HullMaterials = new Material[5];
    private static readonly string[] HullMatPaths = { "assets/generated/hullcrack.mat", "assets/generated/hulldust.mat", "assets/generated/outercity.mat", "assets/generated/makaiground.mat", "assets/generated/propmelt.mat" };
    private static bool _hullWanted, _hullFailed;
    private static AssetBundleRequest _hullReq;

    public static void WantHull() => _hullWanted = true;

    private static void TickHull()
    {
        try
        {
            int i = !HullMaterials[0] ? 0 : !HullMaterials[1] ? 1 : !HullMaterials[2] ? 2 : !HullMaterials[3] ? 3 : 4;
            _hullReq ??= _bundle.LoadAssetAsync(HullMatPaths[i], Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_hullReq.isDone) return;
            var mat = _hullReq.asset ? _hullReq.asset.TryCast<Material>() : null;
            _hullReq = null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {HullMatPaths[i]}"); _hullFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            HullMaterials[i] = mat;
            Plugin.Logger.LogInfo($"bundle {mat.name}: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle hull: {e}"); _hullFailed = true; }
    }
    // 必殺技の演出: 0 = 生の画面を板に貼る・1 = 事前に描いたコマ・2 = 被害者の白の閃き
    public static readonly Material[] KatanaMaterials = new Material[4];
    public static Material UiFireMaterial { get; private set; }
    public static Material UiBarMaterial { get; private set; }
    public static Material NovaBeamMaterial { get; private set; }
    // 背中に浮かぶ輪の着せ替え (MRP/CosmeticOrbit)。着ている人ごとに複製して使う
    public static Material OrbitMaterial { get; private set; }
    private static AssetBundleRequest _orbitReq;
    private static bool _orbitFailed;

    private static void TickOrbit()
    {
        try
        {
            _orbitReq ??= _bundle.LoadAssetAsync(OrbitMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_orbitReq.isDone) return;
            var mat = _orbitReq.asset ? _orbitReq.asset.TryCast<Material>() : null;
            _orbitReq = null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {OrbitMatPath}"); _orbitFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            OrbitMaterial = mat;
            Plugin.Logger.LogInfo($"bundle {mat.name}: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle orbit: {e}"); _orbitFailed = true; }
    }
    // 床の上の厚みのある絵を人と画素ごとに前後させる (MRP/FloorDepth)。使う側が複製して絵ごとの値を入れる
    public static Material FloorDepthMaterial { get; private set; }
    private static AssetBundleRequest _floorDepthReq;
    private static bool _floorDepthFailed;

    private static void TickFloorDepth()
    {
        try
        {
            _floorDepthReq ??= _bundle.LoadAssetAsync(FloorDepthMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_floorDepthReq.isDone) return;
            var mat = _floorDepthReq.asset ? _floorDepthReq.asset.TryCast<Material>() : null;
            _floorDepthReq = null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {FloorDepthMatPath}"); _floorDepthFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            FloorDepthMaterial = mat;
            Plugin.Logger.LogInfo($"bundle {mat.name}: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle floordepth: {e}"); _floorDepthFailed = true; }
    }
    // 停電した飛行船の灯り (MRP/DarkShip)
    public static Material DarkShipMaterial { get; private set; }
    private static AssetBundleRequest _darkShipReq;
    private static bool _darkShipFailed;

    private static void TickDarkShip()
    {
        try
        {
            _darkShipReq ??= _bundle.LoadAssetAsync(DarkShipMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_darkShipReq.isDone) return;
            var mat = _darkShipReq.asset ? _darkShipReq.asset.TryCast<Material>() : null;
            _darkShipReq = null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {DarkShipMatPath}"); _darkShipFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            DarkShipMaterial = mat;
            Plugin.Logger.LogInfo($"bundle {mat.name}: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle darkship: {e}"); _darkShipFailed = true; }
    }
    // 時のこだまの間の画面 (MRP/EchoVeil)
    public static Material EchoVeilMaterial { get; private set; }
    private static AssetBundleRequest _echoVeilReq;
    private static bool _echoVeilFailed;

    private static void TickEchoVeil()
    {
        try
        {
            _echoVeilReq ??= _bundle.LoadAssetAsync(EchoVeilMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_echoVeilReq.isDone) return;
            var mat = _echoVeilReq.asset ? _echoVeilReq.asset.TryCast<Material>() : null;
            _echoVeilReq = null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {EchoVeilMatPath}"); _echoVeilFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            EchoVeilMaterial = mat;
            Plugin.Logger.LogInfo($"bundle {mat.name}: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle echoveil: {e}"); _echoVeilFailed = true; }
    }
    // 3D の艦隊戦: 0 = 船 (トゥーン + 縁取り)・1 = 光弾・2 = 宇宙の背景・3 = 火花・炎・煙・塵・4〜6 = 夜の街 (ビル・灯・夜空)・7〜8 = 街の車 (立体・灯)・9 = 化物の姿の揺らぎ (船の材質に重ねる)・10 = 画面の仕上げ (光のにじみ・光の筋)
    public static readonly Material[] FlightMaterials = new Material[15];
    private static readonly string[] FlightMatPaths = { "assets/generated/flighttoon.mat", "assets/generated/flightbolt.mat", "assets/generated/flightsky.mat", "assets/generated/flightfx.mat", "assets/generated/flightcity.mat", "assets/generated/flightlamp.mat", "assets/generated/flightnight.mat", "assets/generated/flightcar.mat", "assets/generated/flightcarglow.mat", "assets/generated/flightmirage.mat", "assets/generated/flightpost.mat", "assets/generated/flightsludge.mat", "assets/generated/flightgate.mat", "assets/generated/flightgatecity.mat", "assets/generated/mournprint.mat" };
    private static AssetBundleRequest _flightReq;
    private static int _flightNext;
    private static bool _flightFailed;
    public static bool FlightReady => _flightNext >= FlightMatPaths.Length;

    private static void TickFlight()
    {
        try
        {
            _flightReq ??= _bundle.LoadAssetAsync(FlightMatPaths[_flightNext], Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_flightReq.isDone) return;
            var mat = _flightReq.asset ? _flightReq.asset.TryCast<Material>() : null;
            _flightReq = null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {FlightMatPaths[_flightNext]}"); _flightFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            FlightMaterials[_flightNext++] = mat;
            Plugin.Logger.LogInfo($"bundle {mat.name}: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle flight: {e}"); _flightFailed = true; }
    }

    // 化物の肌の地図 2 枚 (色+厚み / 法線+濡れ+くぼみ)。大きいので 3D の戦いの間だけ読み、出る時に手放す
    private static readonly string[] BossSkinPaths = { "assets/textures/boss_albedo.png", "assets/textures/boss_normal.png" };
    private static readonly string[] BossSkinProps = { "_BossTex", "_BossNrm" };
    private static readonly AssetBundleRequest[] BossSkinReqs = new AssetBundleRequest[2];
    private static readonly Texture2D[] BossSkinTex = new Texture2D[2];
    // 2 枚とも付け終えた印 (毎 tick の条件を Unity の物の有無でなく、この値で見る)
    private static bool _bossSkinWanted, _bossSkinFailed, _bossSkinLoaded;
    private static int _bossSkinWho;
    // 付け終えたか、読めないと分かったか (読めない時は化物を白い肌のまま描く)
    public static bool BossSkinSettled => _bossSkinLoaded || _bossSkinFailed;

    // who = 欲しがる側の印 (1 = 3D の場面・2 = 始まった戦い)。どちらかが欲しい間は持ち、両方が要らなくなったら手放す。
    // 戦いが始まった時点で読み始めておくと、3D へ入る時には付け終えている
    public static void WantBossSkin(int who, bool on)
    {
        _bossSkinWho = on ? _bossSkinWho | who : _bossSkinWho & ~who;
        bool want = _bossSkinWho != 0;
        if (_bossSkinWanted == want) return;
        _bossSkinWanted = want;
        if (want) return;
        _bossSkinLoaded = false;
        var toon = FlightMaterials[0];
        for (int i = 0; i < 2; i++)
        {
            // 読んでいる途中で出た時: 読み終えていた分は、受け取らないまま残さずに手放す
            var req = BossSkinReqs[i];
            BossSkinReqs[i] = null;
            if (req != null && req.isDone && req.asset) Resources.UnloadAsset(req.asset);
            if (!BossSkinTex[i]) continue;
            if (toon) toon.SetTexture(BossSkinProps[i], null);
            Resources.UnloadAsset(BossSkinTex[i]);
            BossSkinTex[i] = null;
        }
    }

    private static void TickBossSkin()
    {
        try
        {
            for (int i = 0; i < 2; i++)
            {
                if (BossSkinTex[i]) continue;
                BossSkinReqs[i] ??= _bundle.LoadAssetAsync(BossSkinPaths[i], Il2CppInterop.Runtime.Il2CppType.Of<Texture2D>());
                if (!BossSkinReqs[i].isDone) continue;
                var tex = BossSkinReqs[i].asset ? BossSkinReqs[i].asset.TryCast<Texture2D>() : null;
                BossSkinReqs[i] = null;
                if (!tex) { Plugin.Logger.LogError($"bundle asset not found: {BossSkinPaths[i]}"); _bossSkinFailed = true; return; }
                tex.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                BossSkinTex[i] = tex;
                FlightMaterials[0].SetTexture(BossSkinProps[i], tex);
            }
            _bossSkinLoaded = BossSkinTex[0] && BossSkinTex[1];
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle boss skin: {e}"); _bossSkinFailed = true; }
    }

    public static bool Ready => TerrainMaterial;

    // 毎 tick 呼ぶ。読み込みは最初の 1 回だけ始め、終わるまで完了を見張る
    public static void Tick()
    {
        if (_failed) return;
        if (TerrainMaterial)
        {
            if (!WaterMaterial && !_waterFailed) TickWater();
            else if (!FlameMaterial && !_fireFailed) TickFire();
            else if (!PlayerGradientShader && !_gradFailed) TickGradient();
            else if (!RiftWarpMaterial && !_riftFailed) TickRift();
            else if (!MapMeltMaterial && !_meltFailed) TickMapMelt();
            else if (_katanaNext < KatanaMatPaths.Length && !_katanaFailed) TickKatana();
            else if (!UiFireMaterial && !_uiFireFailed) TickUiFire();
            else if (!UiBarMaterial && !_uiBarFailed) TickUiBar();
            else if (!NovaBeamMaterial && !_novaBeamFailed) TickNovaBeam();
            else if (!OrbitMaterial && !_orbitFailed) TickOrbit();
            else if (!FloorDepthMaterial && !_floorDepthFailed) TickFloorDepth();
            else if (!DarkShipMaterial && !_darkShipFailed) TickDarkShip();
            else if (!EchoVeilMaterial && !_echoVeilFailed) TickEchoVeil();
            else if (_flightNext < FlightMatPaths.Length && !_flightFailed) TickFlight();
            if (_clipsLeft > 0) TickClips();
            if (_overgrowWanted && !_overgrowFailed && !OvergrowMaterials[2]) TickOvergrow();
            if (_hullWanted && !_hullFailed && !HullMaterials[4]) TickHull();
            if (_bossSkinWanted && !_bossSkinLoaded && !_bossSkinFailed && FlightMaterials[0]) TickBossSkin();
            return;
        }

        try
        {
            if (!_bundle)
            {
                byte[] bytes = ReadResource();
                if (bytes == null) { Fail($"resource not found: {ResourceName}"); return; }
                _bundle = AssetBundle.LoadFromMemory(bytes);
                if (!_bundle) { Fail("LoadFromMemory returned null"); return; }
            }

            _terrainReq ??= _bundle.LoadAssetAsync(TerrainMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_terrainReq.isDone) return;

            var mat = _terrainReq.asset ? _terrainReq.asset.TryCast<Material>() : null;
            if (!mat) { Fail($"asset not found: {TerrainMatPath}"); return; }

            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            TerrainMaterial = mat;
            Plugin.Logger.LogInfo($"bundle ready: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Fail(e.ToString()); }
    }

    private static void TickWater()
    {
        try
        {
            _waterReq ??= _bundle.LoadAssetAsync(WaterMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            _wadeReq ??= _bundle.LoadAssetAsync(WadeMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_waterReq.isDone || !_wadeReq.isDone) return;
            var mat = _waterReq.asset ? _waterReq.asset.TryCast<Material>() : null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {WaterMatPath}"); _waterFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            // 体の水面は無くても水たまりは出す
            var wade = _wadeReq.asset ? _wadeReq.asset.TryCast<Material>() : null;
            if (wade) { wade.hideFlags |= HideFlags.DontUnloadUnusedAsset; WadeMaterial = wade; }
            else Plugin.Logger.LogError($"bundle asset not found: {WadeMatPath}");
            WaterMaterial = mat;
            Plugin.Logger.LogInfo($"bundle water: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle water: {e}"); _waterFailed = true; }
    }

    private static void TickFire()
    {
        try
        {
            _fireFloorReq ??= _bundle.LoadAssetAsync(FireFloorMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            _flameReq ??= _bundle.LoadAssetAsync(FlameMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_fireFloorReq.isDone || !_flameReq.isDone) return;
            var floor = _fireFloorReq.asset ? _fireFloorReq.asset.TryCast<Material>() : null;
            var flame = _flameReq.asset ? _flameReq.asset.TryCast<Material>() : null;
            if (!floor || !flame) { Plugin.Logger.LogError("bundle asset not found: fire materials"); _fireFailed = true; return; }
            floor.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            flame.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            FireFloorMaterial = floor;
            FlameMaterial = flame;
            Plugin.Logger.LogInfo($"bundle fire: shader={flame.shader.name} supported={flame.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle fire: {e}"); _fireFailed = true; }
    }

    private static void TickGradient()
    {
        try
        {
            _gradReq ??= _bundle.LoadAssetAsync(PlayerGradMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_gradReq.isDone) return;
            var mat = _gradReq.asset ? _gradReq.asset.TryCast<Material>() : null;
            if (!mat || !mat.shader) { Plugin.Logger.LogError($"bundle asset not found: {PlayerGradMatPath}"); _gradFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            var sh = mat.shader;
            sh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            PlayerGradientShader = sh;
            Plugin.Logger.LogInfo($"bundle gradient: shader={sh.name} supported={sh.isSupported}");
            Menu.CustomColors.MarkDirty(); // 先に塗った人をグラデーションで塗り直す
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle gradient: {e}"); _gradFailed = true; }
    }

    private static void TickRift()
    {
        try
        {
            _riftReq ??= _bundle.LoadAssetAsync(RiftWarpMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_riftReq.isDone) return;
            var mat = _riftReq.asset ? _riftReq.asset.TryCast<Material>() : null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {RiftWarpMatPath}"); _riftFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            RiftWarpMaterial = mat;
            Plugin.Logger.LogInfo($"bundle rift: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle rift: {e}"); _riftFailed = true; }
    }

    private static AssetBundleRequest _uiFireReq;
    private static bool _uiFireFailed;

    private static void TickUiFire()
    {
        try
        {
            _uiFireReq ??= _bundle.LoadAssetAsync(UiFireMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_uiFireReq.isDone) return;
            var mat = _uiFireReq.asset ? _uiFireReq.asset.TryCast<Material>() : null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {UiFireMatPath}"); _uiFireFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            UiFireMaterial = mat;
            Plugin.Logger.LogInfo($"bundle uifire: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle uifire: {e}"); _uiFireFailed = true; }
    }

    private static AssetBundleRequest _uiBarReq;
    private static bool _uiBarFailed;

    private static void TickUiBar()
    {
        try
        {
            _uiBarReq ??= _bundle.LoadAssetAsync(UiBarMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_uiBarReq.isDone) return;
            var mat = _uiBarReq.asset ? _uiBarReq.asset.TryCast<Material>() : null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {UiBarMatPath}"); _uiBarFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            UiBarMaterial = mat;
            Plugin.Logger.LogInfo($"bundle uibar: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle uibar: {e}"); _uiBarFailed = true; }
    }

    private static AssetBundleRequest _novaBeamReq;
    private static bool _novaBeamFailed;

    private static void TickNovaBeam()
    {
        try
        {
            _novaBeamReq ??= _bundle.LoadAssetAsync(NovaBeamMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_novaBeamReq.isDone) return;
            var mat = _novaBeamReq.asset ? _novaBeamReq.asset.TryCast<Material>() : null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {NovaBeamMatPath}"); _novaBeamFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            NovaBeamMaterial = mat;
            Plugin.Logger.LogInfo($"bundle novabeam: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle novabeam: {e}"); _novaBeamFailed = true; }
    }

    private static AssetBundleRequest _meltReq;
    private static bool _meltFailed;

    private static void TickMapMelt()
    {
        try
        {
            _meltReq ??= _bundle.LoadAssetAsync(MapMeltMatPath, Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_meltReq.isDone) return;
            var mat = _meltReq.asset ? _meltReq.asset.TryCast<Material>() : null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {MapMeltMatPath}"); _meltFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            MapMeltMaterial = mat;
            Plugin.Logger.LogInfo($"bundle mapmelt: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle mapmelt: {e}"); _meltFailed = true; }
    }

    private static AssetBundleRequest _katanaReq;
    private static int _katanaNext;
    private static bool _katanaFailed;

    private static void TickKatana()
    {
        try
        {
            _katanaReq ??= _bundle.LoadAssetAsync(KatanaMatPaths[_katanaNext], Il2CppInterop.Runtime.Il2CppType.Of<Material>());
            if (!_katanaReq.isDone) return;
            var mat = _katanaReq.asset ? _katanaReq.asset.TryCast<Material>() : null;
            _katanaReq = null;
            if (!mat) { Plugin.Logger.LogError($"bundle asset not found: {KatanaMatPaths[_katanaNext]}"); _katanaFailed = true; return; }
            mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            KatanaMaterials[_katanaNext++] = mat;
            Plugin.Logger.LogInfo($"bundle katana: shader={mat.shader.name} supported={mat.shader.isSupported}");
        }
        catch (Exception e) { Plugin.Logger.LogError($"bundle katana: {e}"); _katanaFailed = true; }
    }

    private static void TickClips()
    {
        try
        {
            for (int i = 0; i < ClipNames.Length; i++)
            {
                if (ClipDone[i]) continue;
                ClipReqs[i] ??= _bundle.LoadAssetAsync($"assets/generated/{ClipNames[i]}.wav", Il2CppInterop.Runtime.Il2CppType.Of<AudioClip>());
                if (!ClipReqs[i].isDone) continue;
                var clip = ClipReqs[i].asset ? ClipReqs[i].asset.TryCast<AudioClip>() : null;
                ClipReqs[i] = null;
                ClipDone[i] = true;
                _clipsLeft--;
                if (!clip) { Plugin.Logger.LogError($"bundle clip not found: {ClipNames[i]}"); continue; }
                clip.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                Clips[ClipNames[i]] = clip;
            }
        }
        catch (Exception e) { _clipsLeft = 0; Plugin.Logger.LogError($"bundle clip load failed: {e}"); }
    }

    private static void Fail(string why)
    {
        _failed = true;
        Plugin.Logger.LogError($"bundle load failed: {why}");
    }

    private static byte[] ReadResource()
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (s == null) return null;
        var buf = new byte[s.Length];
        int read = 0;
        while (read < buf.Length)
        {
            int n = s.Read(buf, read, buf.Length - read);
            if (n <= 0) break;
            read += n;
        }
        return buf;
    }
}
