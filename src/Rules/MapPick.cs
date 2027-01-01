// Based on https://github.com/tukasa0001/TownOfHost and https://github.com/EnhancedNetwork/TownofHost-Enhanced Patches/GameStartManagerPatch.cs (GPL-3.0)
// via EndlessHostRoles (GPL-3.0)
using System;
using AmongUs.GameOptions;
using HarmonyLib;
using MoreRolesPlus.Roles;

namespace MoreRolesPlus.Rules;

// ランダムマップとマップごとの歩く速さ (ホスト・開始の数えが始まった時)。
// 本編の設定のマップと移動速度を書き換えて全員へ配り、開始を取りやめた時と次のロビーで元へ戻す
internal static class MapPick
{
    private static readonly Random Rng = new();
    private static int _savedMap = -1;
    private static float _savedSpeed = -1f;

    // 抽選で、次の (今の) 試合がアサナシオス号になった。ホストが数えの始まりに決め、設定の同期に添えて全員へ配る (OptionSync)。
    // 設定の項目にはしない (保存・プリセット・設定コードに混ざらないように)
    internal static bool Sky;

    private static IGameOptions Options => GameOptionsManager.Instance?.CurrentGameOptions;

    internal static void OnBegin()
    {
        var client = AmongUsClient.Instance;
        var opts = Options;
        // かくれんぼの設定画面には MRP の行を出さない。隠れた設定でマップと速さが変わらないようにする
        if (!client || !client.AmHost || opts == null || !MoreRolesPlus.Options.GameModeSwitch.IsNormal) return;
        Sky = false;
        bool changed = false;
        if (MapRules.RandomMap)
        {
            int map = Pick(TeamSizes.PlayerCount());
            Plugin.Logger.LogInfo($"map rules: random map => {map}");
            Sky = map == MapRules.Sky;
            if (map == MapRules.Sky) map = 0;
            if (map >= 0 && map != opts.MapId)
            {
                if (_savedMap < 0) _savedMap = opts.MapId;
                opts.SetByte(ByteOptionNames.MapId, (byte)map);
                changed = true;
            }
        }
        if (MapRules.MapSpeed && MapRules.SpeedOf(MapRules.Key) is { } speed)
        {
            float now = opts.GetFloat(FloatOptionNames.PlayerSpeedMod);
            if (Math.Abs(now - speed) > 0.001f)
            {
                if (_savedSpeed < 0f) _savedSpeed = now;
                opts.SetFloat(FloatOptionNames.PlayerSpeedMod, speed);
                changed = true;
            }
        }
        if (changed && GameManager.Instance) GameManager.Instance.LogicOptions.SyncOptions();
    }

    // 出やすさの重みで 1 つ引く (人数の下限に届かないマップと重み 0 は除く)。どれも無ければ -1
    private static int Pick(int players)
    {
        int total = 0;
        foreach (int id in MapRules.MapIds) total += Weight(id, players);
        if (total <= 0) return -1;
        int r = Rng.Next(total);
        foreach (int id in MapRules.MapIds)
        {
            r -= Weight(id, players);
            if (r < 0) return id;
        }
        return -1;
    }

    private static int Weight(int id, int players)
    {
        var c = MapRules.ChanceOf(id);
        if (c == null) return 0;
        int min = MapRules.MinPlayersOf(id);
        return min > 0 && players < min ? 0 : c.Value;
    }

    // 書き換えたまま戻していないか
    internal static bool Holding => _savedMap >= 0 || _savedSpeed >= 0f;

    // 試合の途中で部屋を出た: 利用者の設定へ戻して控えを捨てる (残すと、次に立てた部屋で選んだマップと速さを上書きする)
    internal static void OnLeft(IGameOptions opts)
    {
        if (opts == null) return;
        if (_savedMap >= 0) opts.SetByte(ByteOptionNames.MapId, (byte)_savedMap);
        if (_savedSpeed >= 0f) opts.SetFloat(FloatOptionNames.PlayerSpeedMod, _savedSpeed);
    }

    internal static void Forget()
    {
        Sky = false;
        _savedMap = -1;
        _savedSpeed = -1f;
    }

    // 開始を取りやめた・次のロビー: 書き換えたマップと速さを戻す
    internal static void Restore()
    {
        var client = AmongUsClient.Instance;
        var opts = Options;
        bool sky = Sky;
        Sky = false; // 客も、次のロビーに入った時に自分で下ろす
        if (!client || !client.AmHost || opts == null) { _savedMap = -1; _savedSpeed = -1f; return; }
        if (sky) Net.OptionSync.SendAll(); // 数えを取りやめた時は、客へも知らせる
        bool changed = false;
        if (_savedMap >= 0)
        {
            opts.SetByte(ByteOptionNames.MapId, (byte)_savedMap);
            changed = true;
        }
        if (_savedSpeed >= 0f)
        {
            opts.SetFloat(FloatOptionNames.PlayerSpeedMod, _savedSpeed);
            changed = true;
        }
        _savedMap = -1;
        _savedSpeed = -1f;
        if (changed && GameManager.Instance) GameManager.Instance.LogicOptions.SyncOptions();
    }
}

[HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.ReallyBegin))]
internal static class MapPickBeginPatch
{
    public static void Prefix()
    {
        try { MapPick.OnBegin(); }
        catch (Exception e) { Plugin.Logger.LogError($"map pick: {e}"); }
    }
}

[HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.ResetStartState))]
internal static class MapPickCancelPatch
{
    public static void Prefix(GameStartManager __instance, out bool __state) =>
        __state = __instance.startState == GameStartManager.StartingStates.Countdown;

    public static void Postfix(bool __state)
    {
        if (!__state || ShipStatus.Instance) return;
        try { MapPick.Restore(); }
        catch (Exception e) { Plugin.Logger.LogError($"map pick: {e}"); }
    }
}

[HarmonyPatch(typeof(LobbyBehaviour), nameof(LobbyBehaviour.Start))]
internal static class MapPickLobbyPatch
{
    public static void Postfix()
    {
        try { MapPick.Restore(); }
        catch (Exception e) { Plugin.Logger.LogError($"map pick: {e}"); }
    }
}
