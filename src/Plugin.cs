using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace MoreRolesPlus;

[BepInPlugin(Guid, "More Roles Plus", Version)]
[BepInProcess("Among Us.exe")]
public class Plugin : BasePlugin
{
    public const string Guid = "86aa5c38-7092-4d6f-ae72-7e9301070806";
    public const string Version = "0.2.3";

    internal static ManualLogSource Logger;
    internal static Harmony Harmony;
    internal static ConfigEntry<bool> EnableTestBridge;
    internal static ConfigEntry<bool> ForceDisableIncrementalGc;
    internal static ConfigEntry<bool> PreemptiveGc;
    internal static ConfigEntry<bool> ReuseDelegateTypes;
    internal static ConfigEntry<bool> SleepAccountManager;
    internal static ConfigEntry<int> RiteFilmSeen, RetreatFilmSeen, DefeatFilmSeen;

    public override void Load()
    {
        Logger = Log;
        // 起動ごとのログを最初に作る (ここから後の行は、落ちても強制終了しても次の起動に残る)
        Core.SessionLog.Start();
#if !ANDROID
        Net.JoinLink.RegisterProtocol();
#endif
        Log.LogInfo($"console: {ConsoleGuard.Install()}");
        Boot.BootClock.Mark("load");
        // C++ の部品が読めない時は mod ごと起動しない (地形を部品抜きで動かさない)。本編はそのまま遊べる
        if (!Native.MrpNative.Loaded)
        {
            Log.LogError($"More Roles Plus {Version} not started: {Native.MrpNative.Status}");
            Native.MrpNative.ShowMissing();
            return;
        }
        Boot.BootClock.Mark("native");
        EnableTestBridge = Config.Bind("Debug", "EnableTestBridge", false, "外部ツールからの遠隔テスト口を有効にする");
        ForceDisableIncrementalGc = Config.Bind("Performance", "ForceDisableIncrementalGc", false, "incremental GC を常に切る (既定は書き込みバリア付きの Il2CppInterop.Runtime が載っている 64bit の時だけ残す・Windows のみ)");
        ReuseDelegateTypes = Config.Bind("Performance", "ReuseDelegateTypes", true, "パッチを当てる時の型を形ごとに使い回して起動を速くする (パッチが当たらない時は切る)");
        // 右の枠が真っ黒になるのは AccountSleep で直したので、既定で止める。保存済みの false を引き継がないよう名前を変えた
        SleepAccountManager = Config.Bind("Performance", "SleepAccountOnStartup", true, "メニューのアカウント表示を止めておき、ログイン待ちの間もメニューを使えるようにする (ログインが終わるまで左上のアカウント欄が出ない)");
        PreemptiveGc = Config.Bind("Performance", "PreemptiveGc", true, "試合開始と終了の演出中に GC を先に回して、遊んでいる最中の引っかかりを減らす");
        RiteFilmSeen = Config.Bind("Seen", "RiteFilm", 0, "儀式の映像を最後まで見たか (見た映像の番号)。0 に戻すと、もう一度全部流れる");
        RetreatFilmSeen = Config.Bind("Seen", "RetreatFilm", 0, "化物が退く映像を最後まで見たか (見た映像の番号)。0 に戻すと、もう一度全部流れる");
        DefeatFilmSeen = Config.Bind("Seen", "DefeatFilm", 0, "化物が勝った後の映像を最後まで見たか (見た映像の番号)。0 に戻すと、もう一度全部流れる");
        Boot.BootClock.Mark("cfg0"); Net.MrpRegion.Bind(Config);
        Menu.ClientOptions.Bind(Config);
        Menu.CustomColors.Bind(Config);
        Menu.MrpCosmetics.Bind(Config);
        Menu.ModUpdate.Bind(Config);
        Menu.LaunchFilm.Bind(Config);
        Menu.LaunchNotice.Bind(Config);
        Menu.LoginBonus.Bind(Config);
        try { Menu.CustomColors.ExtendPalette(); }
        catch (System.Exception e) { Log.LogError($"colors: palette not extended: {e.Message}"); }
        Options.PresetLabel.Bind(Config);
        Boot.BootClock.Mark("cfg");

        Boot.IncrementalGcInvalidator.ApplyIfConfigured();
        Boot.UnityAllocatorSetup.Run(); // Unity のメモリの区切り方 (次の起動から効く)
        Boot.BootClock.Mark("igc");
        Net.Remote.Init(); // 電文の名前は設定の指紋に入るので先に
        Boot.BootClock.Mark("remote");
        Options.Registry.Init();
        Boot.BootClock.Mark("registry");
        Rules.VanillaTweaks.Init();
        Roles.GhostRoles.Init(); // 死んだ人に幽霊役職 (守り霊) を付ける受け手
        Dev.DevCommands.Register();
        Dev.DevCooldown.Register();
        Boot.BootClock.Mark("init");

        Harmony = new Harmony(Guid);
        if (ReuseDelegateTypes.Value) Boot.DelegateTypeCache.Install(Harmony);
        Boot.LatePatch.PatchEarly(Harmony); // 試合の中だけのパッチはメニューが出てから
        Boot.BootClock.Mark("patch");
        Log.LogInfo(Boot.DelegateTypeCache.Summary());

        ClassInjector.RegisterTypeInIl2Cpp<Ticker>();
        ClassInjector.RegisterTypeInIl2Cpp<Menu.RecordTap>();
        AddComponent<Ticker>();
        Health.Install();
        Boot.BootClock.Mark("loaded");

        Log.LogInfo($"More Roles Plus {Version} loaded");
    }
}

// 毎フレームの処理をまとめて回す唯一の MonoBehaviour
public class Ticker : MonoBehaviour
{
    public Ticker(System.IntPtr ptr) : base(ptr) { }

    private static bool _ran;

    // 地域の設定は本編と他の Mod で共用なので、閉じる時に MRP のサーバーを選んだままにしない
    private void OnApplicationQuit()
    {
        Net.MrpRegion.RestoreOnQuit();
        Menu.Recorder.OnQuit();
    }

    private void Update()
    {
        if (!_ran) { _ran = true; Boot.BootClock.Mark("frame1"); }
        Health.Frame();
        Boot.BootClock.Tick();
        Boot.LatePatch.Tick();
        Menu.AccountSleep.Tick();
#if ANDROID
        Platform.ItchLogin.Tick();
#endif
        Bridge.Perf.FrameStart();
        long t0 = Bridge.Perf.Begin(), t = t0;
        Terrain.GameClock.Tick();
        Terrain.TerrainRewind.RunDue(); t = Bridge.Perf.Lane(0, t);
        Terrain.TerrainFx.Tick(); t = Bridge.Perf.Lane(1, t);
        Terrain.TrickWall.Tick();
        Roles.ArchitectPlan.Frame();
        Roles.Neutral.SpectreMinigame.Tick();
        Roles.Crew.Doppelganger.FrameTick();
        Roles.UchuKit.FrameTick();
        Roles.ArchitectDrone.FrameAll();
        Roles.StatusEffects.Tick();
        Menu.LaunchFilm.Tick();
        Menu.PictureWindow.Tick();
        Menu.LaunchNotice.Tick();
        Menu.LoginBonus.Tick();
        Menu.Keybinds.Tick();
        Menu.KeyNav.Tick();
        Menu.BotPanel.Tick();
        Dev.Dummy.Tick();
        Dev.DummyBrain.Tick();
        Dev.BotPlay.Tick();
        Roles.DuelBot.Tick();
        Rules.Respawn.Tick();
        Terrain.BreakNoise.Tick(); t = Bridge.Perf.Lane(2, t);
        Terrain.HammerSwing.Tick(); t = Bridge.Perf.Lane(3, t);
        Terrain.BombFuse.Tick(); t = Bridge.Perf.Lane(4, t);
        Terrain.DustCloud.Tick(); t = Bridge.Perf.Lane(5, t);
        Terrain.TerrainStep.Tick(); t = Bridge.Perf.Lane(6, t);
        Terrain.Decompression.Tick(); t = Bridge.Perf.Lane(7, t);
        Terrain.CrewGrip.Tick(); t = Bridge.Perf.Lane(8, t);
        Terrain.FoamArt.Tick(); t = Bridge.Perf.Lane(9, t);
        Terrain.DecompFx.Tick(); t = Bridge.Perf.Lane(10, t);
        Terrain.DecompSound.Tick(); t = Bridge.Perf.Lane(11, t);
        Terrain.PropSim.Tick(); t = Bridge.Perf.Lane(12, t);
        Terrain.WaterLeak.Tick(); t = Bridge.Perf.Lane(13, t);
        Terrain.WaterArt.Tick(); t = Bridge.Perf.Lane(14, t);
        Terrain.WaterSpray.Tick(); t = Bridge.Perf.Lane(15, t);
        Terrain.WaterFall.Tick(); t = Bridge.Perf.Lane(35, t);
        Terrain.WaterWade.Tick(); Terrain.BodyCover.Tick(); t = Bridge.Perf.Lane(38, t);
        Terrain.AirGauge.Tick();
        Terrain.CrewBrace.Tick(); t = Bridge.Perf.Lane(40, t);
        Terrain.PropSim.SunkTick(); t = Bridge.Perf.Lane(39, t);
        Terrain.FireArt.Tick(); t = Bridge.Perf.Lane(36, t);
        Terrain.FireFx.Tick(); t = Bridge.Perf.Lane(37, t);
        Fx.FxHands.Tick(); t = Bridge.Perf.Lane(16, t);
        Fx.EmoteArt.Tick();
        Roles.CoffinRide.Tick();
        Fx.CrewFlip.Tick();
        Fx.FallenCorpse.Tick();
        Fx.BodyChar.Tick();
        Fx.DrownFx.Tick();
        Fx.DrownFx.TickBubbles();
        Roles.RocketCannon.Tick();
        Roles.EclipseFx.Tick();
        Roles.NovaFx.Tick();
        Roles.GatlingFx.Tick();
        Roles.KunaiHand.Tick();
        UI.HandCooldown.Tick();
        UI.FireStick.Tick();
        Roles.Impostor.RocketLauncher.LocalTick();
        Roles.Impostor.Kunoichi.LocalTick();
        Roles.SwipeInput.Tick();
        Roles.Neutral.Samurai.LocalTick();
        Roles.Watch.Tick();
        Roles.SamuraiBlade.TickAll();
        Roles.DuelHitFx.Tick();
        Roles.DoorCutFx.Tick();
        Roles.CutDoors.HostTick();
        Roles.SpaceRifts.Tick();
        Roles.Bodies.Tick();
        Roles.BodyWreck.Tick();
        Roles.RiftArt.Tick();
        Roles.DuelDodge.Tick();
        Roles.DuelTongue.Tick();
        Roles.DuelShade.Tick();
        Roles.DuelTumble.Tick();
        Roles.CutCorpse.Tick();
        Roles.PushFall.Tick();
        Roles.BodyConsume.Tick();
        Roles.VictimView.Tick();
        Roles.NullFx.Tick();
        Roles.HitFeel.Tick();
        Roles.ChickenFx.Tick();
        Roles.SenseFx.Tick();
        Roles.SpiritFx.Tick();
        Roles.CometTrail.Tick();
        Roles.WardSpiritFx.Tick();
        Roles.CurseInk.Tick();
        Roles.DuelGloom.Tick();
        UI.DuelHud.Tick();
        UI.TugHud.Tick();
        Fx.TautRoots.Tick();
        Fx.ScreenMelt.Tick();
        Menu.Emotes.Tick();
        Menu.MeetingStamps.Tick();
        Roles.GuessShotFx.Tick();
        Roles.PortalArt.Tick();
        Roles.RewindWorldFx.Tick();
        Roles.RewindChargeFx.Tick();
        Roles.RewindCinematic.Tick();
        Roles.KatanaCinematic.Tick();
        Flight.Arena.Tick();
        Flight.FlightCineChain.Tick();
        Flight.FlightHud.Tick();
        UI.CasketWindow.Tick();
        Roles.CasketPry.Frame();
        UI.RootCutWindow.Tick();
        UI.OfferWindow.Tick();
        Flight.FlightWire.Tick();
        Flight.RiteFilm.Tick();
        Flight.RetreatFilm.Tick();
        Flight.DefeatFilm.Tick();
        Flight.VoyageFilm.Tick();
        Flight.FilmKit.Tick();
        Flight.Battle.Tick();
        Flight.BattleMeeting.Tick();
        Flight.BattleAftermath.Tick();
        Flight.MournPhotos.Tick();
        Flight.MapEngines.Tick();
        Flight.FlightBench.Tick();
        Fx.Preload.Tick(); // 裏で展開した絵と音を 1 フレームに 1 つずつ受け取る
        Terrain.RubbleBake.Tick(); t = Bridge.Perf.Lane(17, t);
        Terrain.ShadowPatch.Tick(); t = Bridge.Perf.Lane(18, t);
        Bridge.Burst.Tick(); t = Bridge.Perf.Lane(19, t);
        Dev.DevConsole.Tick(); t = Bridge.Perf.Lane(20, t);
        Commands.Shortcuts.Tick(); t = Bridge.Perf.Lane(21, t);
        Zoom.Tick(); t = Bridge.Perf.Lane(22, t);
        NoClip.Tick();
        Dev.DevCooldown.Tick();
        Commands.ChatInput.Tick();
        Menu.ColorPicker.Tick();
        Menu.MeetingMemo.Tick();
        Menu.MatchReplay.Tick();
        Roles.Neutral.RaccoonCarryFx.Tick();
        Roles.RoleSparks.Tick();
        Options.RolePage.Tick(); UI.ScrollView.TickAll(); UI.UiWindow.Tick(); UI.TextField.Tick(); Options.SearchBox.Tick(); Report.ReportWindow.Tick(); UI.Backdrop.Tick(); UI.UiFx.Tick(); UI.Aura.Tick(); UI.WayfinderSky.TickAll(); UI.EclipseSky.TickAll(); UI.EpithetIntro.Tick(); UI.IntroIai.Tick(); UI.EpithetAnnounce.Tick(); UI.AnimatedPicture.Tick(); t = Bridge.Perf.Lane(23, t);
        Options.CrowdPages.Tick();
        Options.GameModeSwitch.Tick();
        Menu.ChatNotes.Tick();
        Bridge.Perf.End(t0);
    }

    private void LateUpdate()
    {
        long t = Bridge.Perf.Begin();
        Fx.DropshipLift.Tick(); // 船の寄せ先を決めてからカメラを動かす
        Fx.CameraLean.Tick();
        Fx.ShipLurch.Tick(); // 本編のカメラが人に付いた後
        Flight.ShipSway.LateTick();
        Terrain.TerrainWarm.LateTick(); // 船が出たフレームだけ準備をまとめて (読み込みの止まりに重ねる)
        t = Bridge.Perf.Lane(25, t);
        Terrain.DamageMap.Flush(); // 溜めた損傷マスクの変更を描画の前に送る
        Bridge.Perf.Lane(34, t);
        Terrain.DecompFx.LateTick();
        Roles.PortalArt.LateTick(); // 窓は人とカメラが動き終わった後に描く
        Roles.RiftView.LateTick();
        Roles.Watch.LateTick();
        Maps.SkyBell.Tick();
        Flight.Hangar.LateTick(); // 床の下は、人とカメラが動き終わった後に写す
        Terrain.WaterSim.PlatformLate(); // 本編が台を動かした後
        Terrain.WaterSim.Kick(); // 預けた水の小刻みを描画の裏で回す (読み手は次に水の配列に触る時に終わりを待つ)
        Bridge.Perf.FrameLate();
    }

    private void FixedUpdate()
    {
        long t0 = Bridge.Perf.Begin(), t = t0;
        Fx.MrpBundle.Tick(); t = Bridge.Perf.Lane(24, t);
        Terrain.TerrainWarm.Tick(); t = Bridge.Perf.Lane(25, t);
        Terrain.TerrainSync.Tick(); t = Bridge.Perf.Lane(26, t);
        Menu.CustomColors.Tick();
        Menu.MrpCosmetics.Tick();
        Commands.AfkGuard.Tick();
        Menu.AutoRejoin.Tick();
        Menu.ModUpdate.Tick();
        Menu.HomeScreen.Tick();
        Menu.KeyHints.Tick();
        Net.VersionBanner.Tick();
        Options.SettingsCover.Tick();
        Options.FontFallback.Tick();
        Menu.EmoteTab.Tick();
        Menu.MrpCosTab.Tick();
        Voice.VoiceChat.Tick();
        Menu.Recorder.Tick();
        Commands.Moderators.Tick();
        Roles.Spectate.Tick();
        Net.VersionCheck.Tick(); t = Bridge.Perf.Lane(27, t);
        Net.MrpRegion.Tick();
        Net.JoinLink.Tick();
        Net.HostChange.Tick();
        Roles.TeamSizes.Tick();
        Menu.MatchInfoExtension.Tick();
        Menu.SabotageAlert.Tick();
        Roles.KillAbility.Tick(); t = Bridge.Perf.Lane(28, t);
        Rules.VanillaTweaks.Tick();
        Roles.RoleFrame.Tick();
        Roles.Crew.DoppelPuppet.TickAll(UnityEngine.Time.fixedDeltaTime);
        Roles.TimeRewind.Tick();
        Roles.Abilities.Tick(); t = Bridge.Perf.Lane(29, t);
        Roles.ModButton.TickAll(); t = Bridge.Perf.Lane(30, t);
        Rules.RulesHooks.Tick();
        Roles.MeetingEndWatch.Tick(); t = Bridge.Perf.Lane(31, t);
        Bridge.TestBridge.Tick(); t = Bridge.Perf.Lane(32, t);
        Dev.TpBurst.Tick();
        Dev.PosTrace.Tick();
        Roles.Annex.Tick();
        Maps.SkyEntry.Tick();
        Maps.Athanasios.Tick();
        Net.Teleport.Tick();
        Net.Remote.Tick(); t = Bridge.Perf.Lane(33, t); // 上の Tick が積んだ電文を同じ tick で出す
        Bridge.Perf.EndFixed(t0);
    }
}
