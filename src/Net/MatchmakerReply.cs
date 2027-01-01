using System;
using AmongUs.HTTP;
using HarmonyLib;

namespace MoreRolesPlus.Net;

// 本編は、部屋の検索・作成・一覧・認証が失敗した時の返事を、いつも自分のサーバーの形 ({"Errors":[…]}) として読む。
// サーバーが落ちていて、手前の中継 (Cloudflare など) が別の形の JSON や HTML を返すと、読む所で例外になり、
// 失敗を伝える処理まで進まない (部屋コードの検索は残りの地域を探さずに止まり、作成は待ち画面のままになる)。
// 形の違う返事は空にして、本編の「返事の中身が無い失敗」として扱わせる
[HarmonyPatch(typeof(HttpMatchmakerManager), nameof(HttpMatchmakerManager.BundleFailureInfo))]
internal static class MatchmakerReply
{
    public static void Prefix(RetryableWebRequest __0)
    {
        if (__0 == null) return;
        string body = __0.ResponseText;
        if (string.IsNullOrEmpty(body) || Readable(body)) return;
        __0.ResponseText = "";
        Plugin.Logger.LogWarning($"matchmaker: unreadable error reply ({__0.ResponseCode}, {body.Length} chars)");
    }

    // {"Errors":[ … ]} の形か (名前の大文字と小文字は本編と同じく区別しない)
    private static bool Readable(string body)
    {
        var s = body.AsSpan().TrimStart();
        if (s.Length == 0 || s[0] != '{') return false;
        int at = s.IndexOf("\"Errors\"", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return false;
        s = s[(at + 8)..].TrimStart();
        if (s.Length == 0 || s[0] != ':') return false;
        s = s[1..].TrimStart();
        return s.Length > 0 && s[0] == '[';
    }
}
