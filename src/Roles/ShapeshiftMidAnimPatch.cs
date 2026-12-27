using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace MoreRolesPlus.Roles;

// 本編の変身 (演出つき) の絵の途中で呼ばれる後始末。着せ替えの入れ替え → 体の大きさを戻す → 変身役の痕跡の印、の順で、
// 最後の印は持ち主の役職を変身役 (ShapeshifterRole) として確かめずに呼ぶので、変身役でない人を演出つきで変身させると
// (カモフラージュ・姿を借りる役職) 毎回人数分の NullReferenceException になる。変身役でない時だけ、印の手前までを同じ順で行う
[HarmonyPatch]
internal static class ShapeshiftMidAnimPatch
{
    private static PropertyInfo _owner, _change;
    private static MethodBase _target;
    private static bool _looked;

    private static MethodBase Find()
    {
        if (_looked) return _target;
        _looked = true;
        // 閉包の型の番号は本編の版で変わるので、中身 (着せ替えの入れ替えを持つ・後始末の関数がある) で探す
        var t = typeof(PlayerControl).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(n => AccessTools.Property(n, "changeOutfit") != null && AccessTools.Method(n, "_Shapeshift_b__1") != null);
        if (t == null)
        {
            Plugin.Logger.LogWarning("[ShapeshiftMidAnim] the vanilla shapeshift callback was not found; leaving it as is");
            return null;
        }
        _owner = AccessTools.Property(t, "__4__this");
        _change = AccessTools.Property(t, "changeOutfit");
        _target = _owner != null ? AccessTools.Method(t, "_Shapeshift_b__1") : null;
        return _target;
    }

    public static bool Prepare() => Find() != null;

    public static MethodBase TargetMethod() => Find();

    public static bool Prefix(object __instance)
    {
        var pc = _owner.GetValue(__instance) as PlayerControl;
        if (!pc) return true;
        var role = pc.Data != null ? pc.Data.Role : null;
        if (role && role.TryCast<ShapeshifterRole>() != null) return true;
        // 自分が元の姿へ戻る時、本編は入れ替えの最後に能力のボタンを役職の能力から作り直す。能力の無い役職では例外になるので、
        // 受け止めて続き (体の大きさを戻す) を必ず行う
        try { (_change.GetValue(__instance) as Il2CppSystem.Action)?.Invoke(); }
        catch (System.Exception e) { if (!pc.AmOwner) Plugin.Logger.LogWarning($"[ShapeshiftMidAnim] {e.Message}"); }
        var anims = pc.MyPhysics ? pc.MyPhysics.Animations : null;
        if (pc.cosmetics && anims) pc.cosmetics.SetScale(anims.DefaultPlayerScale, pc.defaultCosmeticsScale);
        return false;
    }
}
