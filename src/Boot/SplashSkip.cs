using HarmonyLib;
using UnityEngine;

namespace MoreRolesPlus.Boot;

// Based on https://github.com/KYMario/TownOfHost-K Patches/ClientPatch.cs SplashLogoAnimatorPatch (GPL-3.0)
// 起動時のロゴ演出が終わるのを待たずに、メインメニューへ切り替えさせる。
// 切り替えてよいのは、翻訳・着せ替えなどの一覧 (refdata) の読み込みが済んでから。先に切り替えると、ロゴの画面ごと残りの読み込みが消え、
// 字がすべて STRMISS でボタンの効かないメニューのまま戻らない (重い PC では場面の読み込みの方が先に終わることがある)。
// 済んだ後は毎フレーム出し続ける (場面の読み込みが始まる前に 1 回出すだけだと効かない)
[HarmonyPatch(typeof(SplashManager), "Update")]
internal static class SplashSkipPatch
{
    private static SplashManager _hidden;

    public static void Prefix(SplashManager __instance)
    {
        if (__instance.doneLoadingRefdata)
        {
            __instance.sceneChanger.AllowFinishLoadingScene();
            __instance.startedSceneLoad = true;
        }
        HideLoading(__instance);
    }

    // 「AMONG US ロード中」とクルーの絵は出さない (進みは MRP の起動中の窓に出る)。
    // 絵と字を消すだけで、読み込みと切り替えは本編のまま
    private static void HideLoading(SplashManager m)
    {
        // 後から出てくる字 (「ロード中」) もあるので、ロゴの間は 5 フレームごとに見る
        if (_hidden == m && Time.frameCount % 5 != 0) return;
        _hidden = m;
        try
        {
            // 同じシーンの物だけ (シーンの一覧を尋ねる関数は使えないので、シーンの番号で見分ける)
            int scene = m.gameObject.scene.handle;
            // 読み込みに失敗した時の知らせの窓は隠さない
            var error = m.errorPopup ? m.errorPopup.transform : null;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<UnityEngine.Renderer>())
                if (r && r.gameObject.scene.handle == scene && !(error && r.transform.IsChildOf(error))) r.enabled = false;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<UnityEngine.Canvas>())
                if (c && c.gameObject.scene.handle == scene && !(error && (c.transform.IsChildOf(error) || error.IsChildOf(c.transform)))) c.enabled = false;
        }
        catch (System.Exception e) { Plugin.Logger.LogWarning($"splash hide: {e.Message}"); }
    }
}
