using HarmonyLib;

namespace MoreRolesPlus.Roles;

// 本編の処理から役職の Modify〜 を呼ぶ所。役職が誰にも付いていない間は何もしない。
// 新しい Modify〜 を RoleBase に足したら、ここに本編側の入口を足す。

[HarmonyPatch(typeof(ShipStatus), nameof(ShipStatus.CalculateLightRadius))]
internal static class VisionPatch
{
    // player は Unity の == (生存確認の呼び出し) を避けて is null で見る。
    // Airship は CalculateLightRadius を上書きしているので別に当てる。中で元の処理を呼んでいても二重に掛けない。
    // 粉塵とノヴァの満タンで乱れる照明の視界は役職と関係なく掛かるので、役職が誰にも付いていない時の早抜けより先に見る
    internal static int AirshipDepth;

    public static void Postfix(ShipStatus __instance, [HarmonyArgument(0)] NetworkedPlayerInfo player, ref float __result)
    {
        if (AirshipDepth > 0 || player is null) return;
        Apply(__instance, player, ref __result);
    }

    internal static void Apply(ShipStatus ship, NetworkedPlayerInfo player, ref float result)
    {
        // 第三陣営のキル役はインポスターと同じ形 (停電で狭まらない・船の最大の明るさ × 第三陣営の視界)。幽霊は本編のまま
        if (Captive.NarrowVision(player.PlayerId, ref result)) return;
        var role = RoleState.All.Count > 0 ? RoleState.Of(player.PlayerId) : null;
        if (NeutralKillSettings.Applies(role) && !player.IsDead) result = ship.MaxLightRadius * NeutralKillSettings.Vision;
        if (Terrain.DustCloud.VisionMul < 1f && player.PlayerId == Terrain.DustCloud.LocalId) result *= Terrain.DustCloud.VisionMul;
        if (Maps.SkyGears.VisionMul < 1f && player.Object && player.Object.AmOwner) result *= Maps.SkyGears.VisionMul;
        if (NovaFx.VisionMul < 1f && player.PlayerId == NovaFx.LocalId) result *= NovaFx.VisionMul;
        if (Annex.VisionActive && player.Object && player.Object.AmOwner) result *= Annex.LocalVision;
        if (Flight.DefeatShip.VisionMul != 1f && player.Object && player.Object.AmOwner) result *= Flight.DefeatShip.VisionMul;
        if (VisionEffects.Multiplier != 1f && !player.IsDead && player.Object && player.Object.AmOwner) result *= VisionEffects.Multiplier;
        if (RoleState.All.Count == 0 && RoleState.AllAddons.Count == 0)
        {
            result = SnrKit.ApplyVision(player, result);
            return;
        }
        role?.ModifyVision(ref result);
        var addons = RoleState.AddonsOf(player.PlayerId);
        for (int i = 0; i < addons.Count; i++) addons[i].ModifyVision(ref result);
        result = SnrKit.ApplyVision(player, result);
    }
}

[HarmonyPatch(typeof(AirshipStatus), nameof(AirshipStatus.CalculateLightRadius))]
internal static class AirshipVisionPatch
{
    public static void Prefix() => VisionPatch.AirshipDepth++;

    public static void Postfix(AirshipStatus __instance, [HarmonyArgument(0)] NetworkedPlayerInfo player, ref float __result)
    {
        if (player is null) return;
        VisionPatch.Apply(__instance, player, ref __result);
    }

    public static System.Exception Finalizer(System.Exception __exception)
    {
        VisionPatch.AirshipDepth--;
        return __exception;
    }
}

// キルの待ち時間の長さ (キルの後・会議の後に戻る秒数と、ボタンの減り方の基準)
[HarmonyPatch(typeof(LogicOptions), nameof(LogicOptions.GetKillCooldown))]
internal static class KillCooldownPatch
{
    public static void Postfix(ref float __result)
    {
        // 役職の無い人 (本編のまま) にもアドオンは付くので、役職の有無に関わらず自分のアドオンまで見る
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        if (Rules.SuddenDeath.Active) __result = Rules.SuddenDeath.KillCooldown.Value;
        else if (NeutralKillSettings.Applies(RoleState.Local)) __result = NeutralKillSettings.KillCooldown;
        RoleState.Local?.ModifyKillCooldown(ref __result);
        __result += Rules.MapRules.ExtraKillSeconds(); // 自分の秒で置き換える役職にも足す
        var addons = RoleState.AddonsOf(lp.PlayerId);
        for (int i = 0; i < addons.Count; i++) addons[i].ModifyKillCooldown(ref __result);
    }
}

// 本編はキルの後・会議の後に、設定のキルクールの秒数をそのまま (上の差し替えを通らずに) 入れる。
// 自分の端末でその秒数が来たら、役職・アドオン・ルールを掛けた秒数に置き換える
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.SetKillTimer))]
internal static class KillTimerPatch
{
    private static float _dt;

    public static bool Prefix(PlayerControl __instance, ref float time)
    {
        if (!__instance || !__instance.AmOwner || !GameManager.Instance || GameOptionsManager.Instance?.CurrentGameOptions == null) return true;
        // 本編は FixedUpdate ごとに「今の残り - 1 刻み」でもここを呼ぶ (CanUseKillButton の立った人なら土台がクルーでも)
        if (_dt <= 0f) _dt = UnityEngine.Time.fixedDeltaTime;
        bool ticking = System.Math.Abs(time - (__instance.killTimer - _dt)) < 0.0005f;
        if (KillAbility.Owns)
        {
            // キル役の残りは KillAbility.Tick が数える。本編にも減らさせると 2 倍の速さで減る
            if (!ticking) KillAbility.SetTimer(__instance, Replaced(time));
            return false;
        }
        if (!ticking) time = Replaced(time);

        // 本編は設定のキルクールで頭打ちにする (0 秒の設定なら何も書かない)。役職やルールでそれより長くした分はここで書く
        float raw = Raw();
        if (raw > 0f && time <= raw) return true;
        var role = __instance.Data != null ? __instance.Data.Role : null;
        if (!role || !role.CanUseKillButton) return true;
        if (time <= 0f && __instance.killTimer <= 0f) return false;
        float max = GameManager.Instance.LogicOptions.GetKillCooldown();
        __instance.killTimer = System.Math.Clamp(time, 0f, System.Math.Max(max, 0f));
        var hud = Vanilla.Hud;
        if (hud && hud.KillButton) hud.KillButton.SetCoolDown(__instance.killTimer, System.Math.Max(max, 0.01f));
        return false;
    }

    private static float Raw() => GameOptionsManager.Instance.CurrentGameOptions.GetFloat(AmongUs.GameOptions.FloatOptionNames.KillCooldown);

    private static float Replaced(float time) =>
        System.Math.Abs(time - Raw()) > 0.001f ? time : GameManager.Instance.LogicOptions.GetKillCooldown();
}

// 役職に関係なく自分の視界に掛かる効果 (聖職者の聖なる光など)。試合の始めに 1 へ戻す
public static class VisionEffects
{
    public static float Multiplier = 1f;
}
