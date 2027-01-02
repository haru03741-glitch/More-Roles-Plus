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
    public const string Version = "0.3.0";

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
        Menu.ModNews.Bind(Config);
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

    // 計時の区切り (Perf.Lane) の前の時刻
    private static long _lane;
    private static void Lane(int i) => _lane = Bridge.Perf.Lane(i, _lane);

    private static readonly Steps FrameSteps = new("Update",
        Terrain.GameClock.Tick,
        Terrain.TerrainRewind.RunDue, () => Lane(0),
        Terrain.TerrainFx.Tick, () => Lane(1),
        Terrain.TrickWall.Tick,
        Roles.ArchitectPlan.Frame,
        Roles.Neutral.SpectreMinigame.Tick,
        Maps.SkyChores.Tick,
        Maps.SkyValve.Tick,
        Maps.SkyMonitor.Tick,
        Maps.SkyVoice.Tick,
        Maps.SkyEchoVeil.Tick,
        Roles.Crew.Doppelganger.FrameTick,
        Roles.UchuKit.FrameTick,
        Roles.ArchitectDrone.FrameAll,
        Roles.StatusEffects.Tick,
        Menu.LaunchFilm.Tick,
        Menu.PictureWindow.Tick,
        Menu.LaunchNotice.Tick,
        Menu.ModNews.Tick,
        Menu.LoginBonus.Tick,
        Menu.Keybinds.Tick,
        Menu.KeyNav.Tick,
        Menu.BotPanel.Tick,
        Dev.Dummy.Tick,
        Dev.DummyBrain.Tick,
        Dev.BotPlay.Tick,
        Roles.DuelBot.Tick,
        Rules.Respawn.Tick,
        Terrain.BreakNoise.Tick, () => Lane(2),
        Terrain.HammerSwing.Tick, () => Lane(3),
        Terrain.BombFuse.Tick, () => Lane(4),
        Terrain.DustCloud.Tick, () => Lane(5),
        Terrain.TerrainStep.Tick, () => Lane(6),
        Terrain.Decompression.Tick, () => Lane(7),
        Terrain.CrewGrip.Tick, () => Lane(8),
        Terrain.FoamArt.Tick, () => Lane(9),
        Terrain.DecompFx.Tick, () => Lane(10),
        Terrain.DecompSound.Tick, () => Lane(11),
        Terrain.PropSim.Tick, () => Lane(12),
        Terrain.WaterLeak.Tick, () => Lane(13),
        Terrain.WaterArt.Tick, () => Lane(14),
        Terrain.WaterSpray.Tick, () => Lane(15),
        Terrain.WaterFall.Tick, () => Lane(35),
        Terrain.WaterWade.Tick, Terrain.BodyCover.Tick, () => Lane(38),
        Terrain.AirGauge.Tick,
        Terrain.CrewBrace.Tick, () => Lane(40),
        Terrain.PropSim.SunkTick, () => Lane(39),
        Terrain.FireArt.Tick, () => Lane(36),
        Terrain.FireFx.Tick, () => Lane(37),
        Fx.FxHands.Tick, () => Lane(16),
        Fx.EmoteArt.Tick,
        Roles.CoffinRide.Tick,
        Fx.CrewFlip.Tick,
        Fx.FallenCorpse.Tick,
        Fx.BodyChar.Tick,
        Fx.DrownFx.Tick,
        Fx.DrownFx.TickBubbles,
        Roles.RocketCannon.Tick,
        Roles.EclipseFx.Tick,
        Roles.NovaFx.Tick,
        Roles.GatlingFx.Tick,
        Roles.KunaiHand.Tick,
        UI.HandCooldown.Tick,
        UI.FireStick.Tick,
        Roles.Impostor.RocketLauncher.LocalTick,
        Roles.Impostor.Kunoichi.LocalTick,
        Roles.SwipeInput.Tick,
        Roles.Neutral.Samurai.LocalTick,
        Roles.Watch.Tick,
        Roles.SamuraiBlade.TickAll,
        Roles.DuelHitFx.Tick,
        Roles.DoorCutFx.Tick,
        Roles.CutDoors.HostTick,
        Roles.SpaceRifts.Tick,
        Roles.Bodies.Tick,
        Roles.BodyWreck.Tick,
        Roles.RiftArt.Tick,
        Roles.DuelDodge.Tick,
        Roles.DuelTongue.Tick,
        Roles.DuelShade.Tick,
        Roles.DuelTumble.Tick,
        Roles.CutCorpse.Tick,
        Roles.PushFall.Tick,
        Roles.BodyConsume.Tick,
        Roles.VictimView.Tick,
        Roles.NullFx.Tick,
        Roles.HitFeel.Tick,
        Roles.ChickenFx.Tick,
        Roles.SenseFx.Tick,
        Roles.SpiritFx.Tick,
        Roles.CometTrail.Tick,
        Roles.WardSpiritFx.Tick,
        Roles.CurseInk.Tick,
        Roles.DuelGloom.Tick,
        UI.DuelHud.Tick,
        UI.TugHud.Tick,
        Fx.TautRoots.Tick,
        Fx.ScreenMelt.Tick,
        Menu.Emotes.Tick,
        Menu.MeetingStamps.Tick,
        Roles.GuessShotFx.Tick,
        Roles.PortalArt.Tick,
        Roles.RewindWorldFx.Tick,
        Roles.RewindChargeFx.Tick,
        Roles.RewindCinematic.Tick,
        Roles.KatanaCinematic.Tick,
        Flight.Arena.Tick,
        Flight.FlightCineChain.Tick,
        Flight.FlightHud.Tick,
        UI.CasketWindow.Tick,
        Roles.CasketPry.Frame,
        UI.RootCutWindow.Tick,
        UI.OfferWindow.Tick,
        Flight.FlightWire.Tick,
        Flight.RiteFilm.Tick,
        Flight.RetreatFilm.Tick,
        Flight.DefeatFilm.Tick,
        Flight.VoyageFilm.Tick,
        Flight.FilmKit.Tick,
        Flight.Battle.Tick,
        Flight.BattleMeeting.Tick,
        Flight.BattleAftermath.Tick,
        Flight.MournPhotos.Tick,
        Flight.MapEngines.Tick,
        Flight.FlightBench.Tick,
        Fx.Preload.Tick, // 裏で展開した絵と音を 1 フレームに 1 つずつ受け取る
        Terrain.RubbleBake.Tick, () => Lane(17),
        Terrain.ShadowPatch.Tick, () => Lane(18),
        Bridge.Burst.Tick, () => Lane(19),
        Dev.DevConsole.Tick, () => Lane(20),
        Commands.Shortcuts.Tick, () => Lane(21),
        Zoom.Tick, () => Lane(22),
        NoClip.Tick,
        Dev.DevCooldown.Tick,
        Commands.ChatInput.Tick,
        Menu.ColorPicker.Tick,
        Menu.MeetingMemo.Tick,
        Menu.MatchReplay.Tick,
        Roles.Neutral.RaccoonCarryFx.Tick,
        Roles.RoleSparks.Tick,
        Options.RolePage.Tick, UI.ScrollView.TickAll, UI.UiWindow.Tick, UI.TextField.Tick, Options.SearchBox.Tick, Report.ReportWindow.Tick, UI.Backdrop.Tick, UI.UiFx.Tick, UI.Aura.Tick, UI.WayfinderSky.TickAll, UI.EclipseSky.TickAll, UI.EpithetIntro.Tick, UI.IntroIai.Tick, UI.EpithetAnnounce.Tick, UI.AnimatedPicture.Tick, () => Lane(23),
        Options.CrowdPages.Tick,
        Options.GameModeSwitch.Tick,
        Menu.ChatNotes.Tick
    );

    private static readonly Steps LateSteps = new("LateUpdate",
        Fx.DropshipLift.Tick, // 船の寄せ先を決めてからカメラを動かす
        Fx.CameraLean.Tick,
        Fx.ShipLurch.Tick, // 本編のカメラが人に付いた後
        Flight.ShipSway.LateTick,
        Terrain.TerrainWarm.LateTick, // 船が出たフレームだけ準備をまとめて (読み込みの止まりに重ねる)
        () => Lane(25),
        Terrain.DamageMap.Flush, // 溜めた損傷マスクの変更を描画の前に送る
        () => Lane(34),
        Terrain.DecompFx.LateTick,
        Roles.PortalArt.LateTick, // 窓は人とカメラが動き終わった後に描く
        Roles.RiftView.LateTick,
        Roles.Watch.LateTick,
        Maps.SkyBell.Tick,
        Flight.Hangar.LateTick, // 床の下は、人とカメラが動き終わった後に写す
        Terrain.WaterSim.PlatformLate, // 本編が台を動かした後
        Terrain.WaterSim.Kick // 預けた水の小刻みを描画の裏で回す (読み手は次に水の配列に触る時に終わりを待つ)
    );

    private static readonly Steps FixedSteps = new("FixedUpdate",
        Fx.MrpBundle.Tick, () => Lane(24),
        Terrain.TerrainWarm.Tick, () => Lane(25),
        Terrain.TerrainSync.Tick, () => Lane(26),
        Menu.CustomColors.Tick,
        Menu.MrpCosmetics.Tick,
        Commands.AfkGuard.Tick,
        Menu.AutoRejoin.Tick,
        Menu.ModUpdate.Tick,
        Menu.HomeScreen.Tick,
        Menu.KeyHints.Tick,
        Net.VersionBanner.Tick,
        Options.SettingsCover.Tick,
        Options.FontFallback.Tick,
        Menu.EmoteTab.Tick,
        Menu.MrpCosTab.Tick,
        Voice.VoiceChat.Tick,
        Menu.Recorder.Tick,
        Commands.Moderators.Tick,
        Roles.Spectate.Tick,
        Net.VersionCheck.Tick, () => Lane(27),
        Net.MrpRegion.Tick,
        Net.JoinLink.Tick,
        Net.HostChange.Tick,
        Net.KeepRoom.Tick,
        Roles.TeamSizes.Tick,
        Menu.MatchInfoExtension.Tick,
        Menu.SabotageAlert.Tick,
        Roles.KillAbility.Tick, () => Lane(28),
        Rules.VanillaTweaks.Tick,
        Roles.RoleFrame.Tick,
        () => Roles.Crew.DoppelPuppet.TickAll(UnityEngine.Time.fixedDeltaTime),
        Roles.TimeRewind.Tick,
        Roles.Abilities.Tick, () => Lane(29),
        Roles.ModButton.TickAll, () => Lane(30),
        Rules.RulesHooks.Tick,
        Roles.MeetingEndWatch.Tick, () => Lane(31),
        Bridge.TestBridge.Tick, () => Lane(32),
        Dev.TpBurst.Tick,
        Dev.PosTrace.Tick,
        Roles.Annex.Tick,
        Maps.SkyEntry.Tick,
        Maps.Athanasios.Tick,
        Maps.SkyGates.Tick,
        Maps.SkyChart.Tick,
        Maps.SkyDoors.Tick,
        Net.Teleport.Tick,
        Net.Remote.Tick, () => Lane(33) // 上の Tick が積んだ電文を同じ tick で出す
    );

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
        long t0 = _lane = Bridge.Perf.Begin();
        FrameSteps.Run();
        Bridge.Perf.End(t0);
    }

    private void LateUpdate()
    {
        _lane = Bridge.Perf.Begin();
        LateSteps.Run();
        Bridge.Perf.FrameLate();
    }

    private void FixedUpdate()
    {
        long t0 = _lane = Bridge.Perf.Begin();
        FixedSteps.Run();
        Bridge.Perf.EndFixed(t0);
    }
}
