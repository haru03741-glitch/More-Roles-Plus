using System.Collections.Generic;
using System.Text.RegularExpressions;
using MoreRolesPlus.Roles;
using MoreRolesPlus.UI;

namespace MoreRolesPlus.Options;

// 役職の持ち味。設定画面と役職辞典の一覧を、陣営の中で「何をする役職か」ごとにまとめて並べるために使う (遊び方には関わらない)。
// 役職を足したら表にも足す。表に無い役職は「そのほか」に並ぶ
// Based on https://github.com/haru03741-glitch/TownOfHost_L Modules/SettingsMenu/RoleStyles.cs (GPL-3.0)
internal enum RoleStyle
{
    Terrain,   // 船を壊す・作り変える
    Kill,      // 倒す
    Info,      // 情報を得る
    Meeting,   // 会議と投票
    Guise,     // 隠れる・まどわす・操る
    Ally,      // 守る・仲間と組む
    Win,       // 独自の条件で勝つ
    Body,      // 体や道具が変わる (アドオン)
    Other,     // まだ分けていない役職
    Vanilla,   // 本編の役職
}

internal static class RoleStyles
{
    private static readonly Dictionary<string, RoleStyle> Map = new();

    private static void Put(RoleStyle style, params string[] ids)
    {
        foreach (var id in ids) Map[id] = style;
    }

    static RoleStyles()
    {
        Put(RoleStyle.Terrain, "Demolisher", "PortalMaker", "Architect", "RocketLauncher", "Eclipse");
        Put(RoleStyle.Kill, "Sheriff", "Polaris", "Abyss", "SerialKiller", "NekoKabocha", "Pusher", "Witch", "Kunoichi", "Nova", "TriggerHappy",
            "Jackal", "Samurai", "Raccoon");
        Put(RoleStyle.Info, "Seer", "Shaman", "Sonar", "Ubiquitous", "Lighter", "Phosphorus", "Autopsy", "Hawkeye", "Watcher");
        Put(RoleStyle.Meeting, "Mayor", "NiceGuesser", "Alchemist", "Waraningyou", "Bakery", "EvilGuesser");
        Put(RoleStyle.Guise, "Comet", "Doppelganger", "Rewinder", "Camouflager", "Magician", "Voyager", "Mushroomer", "RemoteController", "Proxy");
        Put(RoleStyle.Ally, "Guardian", "JackalFriends", "Madmate", "Monitor", "Sidekick", "SpectreFollower", "SpectreImmoralist", "RaccoonChild", "Lovers", "WardSpirit");
        Put(RoleStyle.Win, "Amnesia", "Anchor", "Arsonist", "FakeJester", "Jester", "Null", "Scarlet", "Spectre", "Survivor", "Tuna", "Vulture", "Egoist");
        Put(RoleStyle.Body, "Baiting", "ChickenMod", "Invisible", "Quickhands", "TunaMod", "Visor");
    }

    public static RoleStyle Of(Assignable a) =>
        a is Roles.Builtin.VanillaRole ? RoleStyle.Vanilla : a != null && Map.TryGetValue(a.Id, out var s) ? s : RoleStyle.Other;

    public static Text Name(RoleStyle style) => new("RoleStyle." + style);

    public static string Icon(RoleStyle style) => style switch
    {
        RoleStyle.Terrain => VanillaArt.Sabotage,
        RoleStyle.Kill => VanillaArt.Impostor,
        RoleStyle.Info => VanillaArt.Detective,
        RoleStyle.Meeting => VanillaArt.Judge,
        RoleStyle.Guise => VanillaArt.Phantom,
        RoleStyle.Ally => VanillaArt.Angel,
        RoleStyle.Win => VanillaArt.Star,
        RoleStyle.Body => VanillaArt.Shapeshifter,
        RoleStyle.Vanilla => VanillaArt.Crowd,
        _ => VanillaArt.Turn,
    };

    // ---- カードに出す「何をする役職か」の短い文 = 要約の最初の文から、すぐ分かる結び (「〜クルーです。」) を落とした物 ----

    private static readonly Regex Tail = new("(る|い|た|つ|う|く|す|」)(クルー|インポスター|マッドメイト|第三陣営|アドオン|幽霊役職|役職)です。$", RegexOptions.CultureInvariant);
    private static readonly Regex Tags = new("<[^>]*>", RegexOptions.CultureInvariant);

    public static string Short(string summary)
    {
        if (string.IsNullOrEmpty(summary)) return "";
        string s = Tags.Replace(summary, "").Replace("\r", "");
        int nl = s.IndexOf('\n');
        if (nl > 0) s = s[..nl];
        int stop = s.IndexOf('。');
        if (stop > 0) s = s[..(stop + 1)];
        return Tail.Replace(s, "$1");
    }
}
