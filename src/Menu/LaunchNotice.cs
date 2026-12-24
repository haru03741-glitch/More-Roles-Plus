using System;
using BepInEx.Configuration;

namespace MoreRolesPlus.Menu;

// 起動した時の映像 (LaunchFilm) の後に 1 回だけ出す、絵の大きいお知らせ (窓は PictureWindow)。
// 足す時は All の後ろに 1 行足す。まだ見ていない物が 2 つ以上あれば、いちばん新しい 1 枚だけを出す
internal static class LaunchNotice
{
    private sealed record Notice(string Id, int Version, string Picture, Func<PictureWindow.Item[]> Items);

    private static readonly Notice[] All =
    {
        new("duel_abyss", 1, "notice_duel", LoginBonus.Prizes),
    };

    private static ConfigEntry<string> _seen;
    private static bool _asked, _force;

    // まだ出していない・出している (ログインボーナスはこの後)
    internal static bool Pending => _asked;

    internal static void Bind(ConfigFile cfg) =>
        _seen = cfg.Bind("Seen", "LaunchNotices", "", "起動した時に出すお知らせのうち、もう見た物 (名前:番号 をカンマで並べる)。空にすると、次の起動でもう一度出す");

    private static int SeenVersion(string id)
    {
        foreach (string p in _seen.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int c = p.IndexOf(':');
            if (c > 0 && p.AsSpan(0, c).Trim().SequenceEqual(id) && int.TryParse(p.AsSpan(c + 1), out int v)) return v;
        }
        return 0;
    }

    private static void MarkAllSeen()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var n in All) sb.Append(sb.Length > 0 ? "," : "").Append(n.Id).Append(':').Append(Math.Max(n.Version, SeenVersion(n.Id)));
        string s = sb.ToString();
        if (_seen.Value != s) _seen.Value = s;
    }

    private static Notice Unseen()
    {
        for (int i = All.Length - 1; i >= 0; i--) if (SeenVersion(All[i].Id) < All[i].Version) return All[i];
        return null;
    }

    // 映像が終わった時・映像を流さなかった時に LaunchFilm から。force = 見た後でも出す
    internal static void Ask(bool force)
    {
        if (!force && Unseen() == null) return;
        _asked = true;
        _force |= force;
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (!_asked) return;
        if (!MenuSkin.InMenu()) { if (_force) _asked = _force = false; return; } // 自分で流した映像の続きは、部屋へ入ったら出さない
        if (!PictureWindow.CanOpen()) return;
        var n = _force ? All[^1] : Unseen();
        _asked = _force = false;
        if (n != null && PictureWindow.Open("Notice", n.Picture, n.Items())) MarkAllSeen();
    }

    static LaunchNotice()
    {
        Bridge.TestBridge.Register("notice", "[show | close | reset] 起動した時のお知らせ: 状態 / 出す / 閉じる / 見た印を消す", (args, reply) =>
        {
            switch (args.Trim())
            {
                case "show": Ask(true); reply("OK notice show"); return;
                case "close": PictureWindow.Close(); reply("OK notice close"); return;
                case "reset": _seen.Value = ""; reply("OK notice reset"); return;
                default: reply($"OK notice on={PictureWindow.On} asked={_asked} seen='{_seen.Value}'"); return;
            }
        });
    }
}
