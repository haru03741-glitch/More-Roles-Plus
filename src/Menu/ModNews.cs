using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AmongUs.Data;
using Assets.InnerNet;
using BepInEx.Configuration;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Menu;

// 本編のお知らせの一覧に MRP のリリースノートを足し、更新して初めて起動した時に 1 回だけ開く。
// 文は Resources/News/<バージョン>.ja.md と .en.md (GitHub のリリースの説明文と同じファイル)。
// 1 行目 = <!-- news: 日付 | 題 | 一覧に出す短い題 -->。<!-- web --> と <!-- /web --> の間は GitHub だけに出る。
// 一覧に足すのは、本編が「一番新しい番号」を比べて保存する値を読んだ後 (CreateAnnouncementList の頭)。
// それより前 (SetAnnouncements) に足すと、MRP の番号が本編の保存データに入り、公式の新しいお知らせが自動で開かなくなる
internal static class ModNews
{
    private sealed record Note(Version Ver, int Number, string Date, string Title, string Short, string Body);

    private const string Prefix = "MoreRolesPlus.Resources.News.", OwnId = "MrpNews";
    private const int NumberBase = 7_000_000; // 公式の番号と重ならない所

    private static ConfigEntry<string> _seen;
    private static bool _opened; // この起動で自分から開いた
    private static MainMenuManager _menu;
    private static readonly List<Note> Notes = new(); // 新しい順
    private static SupportedLangs _lang;
    private static bool _loaded;

    internal static void Bind(ConfigFile cfg) =>
        _seen = cfg.Bind("Seen", "ReleaseNotes", "", "起動した時に開いたリリースノートのうち、一番新しいバージョン。空にすると、次の起動でもう一度開く");

    // まだ開いていない (ログインボーナスはこの後)
    internal static bool Pending => !_opened && _seen.Value != Plugin.Version && HasCurrent();

    private static bool HasCurrent()
    {
        Load();
        return Notes.Count > 0 && Notes[0].Ver.ToString() == Plugin.Version;
    }

    // ---- 文を読む ----
    private static void Load()
    {
        Lang.Refresh();
        if (_loaded && _lang == Lang.Current) return;
        _loaded = true;
        _lang = Lang.Current;
        Notes.Clear();
        var asm = typeof(ModNews).Assembly;
        string mine = Lang.IsJapanese ? ".ja.md" : ".en.md";
        foreach (string name in asm.GetManifestResourceNames())
        {
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(mine, StringComparison.Ordinal)) continue;
            if (!Version.TryParse(name[Prefix.Length..^mine.Length], out var v)) continue;
            using var r = new StreamReader(asm.GetManifestResourceStream(name)!, Encoding.UTF8);
            if (Parse(v, r.ReadToEnd()) is { } n) Notes.Add(n);
            else Plugin.Logger.LogWarning($"[news] no header: {name}");
        }
        Notes.Sort((a, b) => b.Ver.CompareTo(a.Ver));
    }

    private static Note Parse(Version v, string md)
    {
        md = md.Replace("\r", "");
        var head = Regex.Match(md, @"\A<!-- news: ([^|]+)\|([^|]+)\|(.+?) -->\n");
        if (!head.Success) return null;
        string s = Regex.Replace(md[head.Length..], "<!-- web -->.*?<!-- /web -->\n?", "", RegexOptions.Singleline);
        s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]+\)", "$1");
        s = Regex.Replace(s, @"\*\*(.+?)\*\*", "<b>$1</b>");
        s = Regex.Replace(s, "^### (.+)$", "<b>$1</b>", RegexOptions.Multiline);
        s = Regex.Replace(s, "^#{1,2} (.+)$", "<size=125%><b>$1</b></size>", RegexOptions.Multiline);
        // 2 行目からも「・」の右に揃える
        s = Regex.Replace(s, "^- (.+)$", "・<indent=1.1em>$1</indent>", RegexOptions.Multiline);
        int number = NumberBase + v.Major * 10000 + v.Minor * 100 + Math.Max(0, v.Build);
        return new Note(v, number, head.Groups[1].Value.Trim(), head.Groups[2].Value.Trim(), head.Groups[3].Value.Trim(), s.Trim());
    }

    // ---- 本編の一覧に足す ----
    private static bool Own(Announcement a) => a.Id == OwnId;

    private static Announcement Make(Note n) => new()
    {
        Id = OwnId,
        Number = n.Number,
        Language = (uint)Lang.Current,
        Title = n.Title,
        SubTitle = $"More Roles Plus v{n.Ver}",
        ShortTitle = n.Short,
        Text = n.Body,
        Date = n.Date + "T00:00:00Z",
    };

    // 今のバージョンのノートを先頭に、残りは公式の物と日付の順に混ぜる
    private static void Merge()
    {
        Load();
        if (Notes.Count == 0) return;
        var data = DataManager.Player.Announcements;
        var old = data.AllAnnouncements;
        var all = new List<(string Date, Announcement A)>();
        if (old != null)
            for (int i = 0; i < old.Count; i++)
            {
                var a = old[i];
                if (!Own(a)) all.Add((a.Date ?? "", a));
            }
        for (int i = 1; i < Notes.Count; i++)
        {
            var n = Notes[i];
            int at = all.FindIndex(x => string.CompareOrdinal(x.Date, n.Date) < 0);
            all.Insert(at < 0 ? all.Count : at, (n.Date, Make(n)));
        }
        all.Insert(0, (Notes[0].Date, Make(Notes[0])));
        var arr = new Il2CppReferenceArray<Announcement>((long)all.Count);
        for (int i = 0; i < all.Count; i++) arr[i] = all[i].A;
        data.SetAnnouncements(arr);
        if (HasCurrent()) _seen.Value = Plugin.Version;
    }

    [HarmonyPatch(typeof(AnnouncementPopUp), nameof(AnnouncementPopUp.CreateAnnouncementList))]
    private static class ListPatch
    {
        public static void Prefix()
        {
            try { Merge(); }
            catch (Exception e) { Plugin.Logger.LogError($"[news] {e}"); }
        }
    }

    // 公式のお知らせが取れなかった時は、足した分だけが残っていると次に開いても取り直さないので空に戻す
    [HarmonyPatch(typeof(AnnouncementPopUp), nameof(AnnouncementPopUp.OnDisable))]
    private static class ClosePatch
    {
        public static void Postfix()
        {
            try
            {
                var data = DataManager.Player.Announcements;
                var list = data.AllAnnouncements;
                if (list == null || list.Count == 0) return;
                for (int i = 0; i < list.Count; i++) if (!Own(list[i])) return;
                data.SetAnnouncements(new Il2CppReferenceArray<Announcement>((long)0));
            }
            catch (Exception e) { Plugin.Logger.LogError($"[news] {e}"); }
        }
    }

    // ---- 更新して初めて起動した時 ----
    // 毎フレーム。映像と絵のお知らせの後・本編の窓が閉じている時に開く
    internal static void Tick()
    {
        if (_opened || _seen.Value == Plugin.Version) return;
        if (LaunchNotice.Pending || Net.JoinLink.Waiting || !PictureWindow.CanOpen()) return;
        if (!HasCurrent()) { _opened = true; return; }
        if (!_menu) _menu = Object.FindObjectOfType<MainMenuManager>();
        if (!_menu || !_menu.announcementPopUp) return;
        _opened = true;
        _menu.announcementPopUp.Show();
        Plugin.Logger.LogInfo($"[news] show {Plugin.Version}");
    }

    static ModNews()
    {
        Bridge.TestBridge.Register("news", "[show | close | reset] リリースノート: 状態 / 開く / 閉じる / 見た印を消す", (args, reply) =>
        {
            if (!_menu) _menu = Object.FindObjectOfType<MainMenuManager>();
            var pop = _menu ? _menu.announcementPopUp : null;
            switch (args.Trim())
            {
                case "show": if (pop) pop.Show(); reply(pop ? "OK news show" : "ERR no menu"); return;
                case "close": if (pop) pop.Close(); reply(pop ? "OK news close" : "ERR no menu"); return;
                case "reset": _seen.Value = ""; _opened = false; reply("OK news reset"); return;
            }
            Load();
            var data = DataManager.Player.Announcements;
            var sb = new StringBuilder();
            var list = data.AllAnnouncements;
            for (int i = 0; list != null && i < list.Count && i < 6; i++) sb.Append($" [{list[i].Number} {list[i].Date} {list[i].ShortTitle}]");
            reply($"OK news notes={Notes.Count} seen='{_seen.Value}' pending={Pending} on={(pop && pop.gameObject.activeInHierarchy)} latest={data.LatestAnnouncementNumber} count={(list == null ? -1 : list.Count)}{sb}");
        });
    }
}
