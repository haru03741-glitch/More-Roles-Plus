using System;
using System.Collections.Generic;
using AmongUs.GameOptions;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Roles.Builtin;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Options;

// 設定画面の「ゲーム」(本編の設定と MRP のゲームのルール) と「全般」(MRP の部屋の管理など) の頁
internal static class SettingsPages
{
    public static readonly SectionPage General = new("generalpage", () => new Text("SettingsMenu.CatGeneral"),
        SettingsMenu.GeneralCatColor, null, GeneralGroups);

    public static readonly SectionPage Game = new("gamepage", () => new Text("SettingsMenu.CatGame"),
        SettingsMenu.GameCatColor, MapImage, GameGroups, null, VanillaGame.Rebuild, TopKey) { HeroSub = MapName };

    public static void Forget()
    {
        General.Forget();
        Game.Forget();
        PlayPage.Forget();
    }

    public static void RefreshMarks()
    {
        General.RefreshMarks();
        Game.RefreshMarks();
    }

    public static void RefreshFromOutside()
    {
        General.RefreshFromOutside();
        Game.RefreshFromOutside();
        PlayPage.RefreshFromOutside();
    }

    private static List<SectionPage.Group> GeneralGroups()
    {
        var list = new List<SectionPage.Group>();
        foreach (var sec in Registry.SectionsOf(Tab.General))
        {
            var g = new SectionPage.Group { Title = sec.Title.ToString() };
            if (sec.Color != null) g.Color = RoleDisplay.ParseColor(sec.Color);
            foreach (var opt in sec.Opts)
                if (!opt.OffTab) g.Opts.Add(opt);
            if (g.Opts.Count > 0) list.Add(g);
        }
        return list;
    }

    // 本編の設定の節の並びのまま、MRP の組をその前後と節の終わりに差し込む (かくれんぼでは本編の節だけ)
    private static List<SectionPage.Group> GameGroups()
    {
        var list = new List<SectionPage.Group>();
        bool normal = GameModeSwitch.IsNormal;
        if (normal)
        {
            foreach (var t in GameTabRows.Top()) list.Add(Of(t));
            // 陣営の人数はまとめて頁の上に (本編のインポスター数の行もここへ移す)
            Opt count = null;
            foreach (var sec in VanillaGame.All)
                foreach (var opt in sec.Opts)
                    if (opt.IsImpostorCount) count = opt;
            list.Add(Of(GameTabRows.Teams(count)));
        }
        foreach (var sec in VanillaGame.All)
        {
            var g = new SectionPage.Group { Title = sec.Title.ToString() };
            bool impostors = false;
            foreach (var opt in sec.Opts)
            {
                if (normal && opt.IsImpostorCount)
                {
                    impostors = true;
                    continue;
                }
                g.Opts.Add(opt);
            }
            if (normal)
                foreach (var (marker, extra) in GameTabRows.SectionRows)
                    if (sec.Opts.Exists(o => o.Key == "vanilla." + marker)) g.Opts.AddRange(extra);
            if (g.Opts.Count > 0) list.Add(g);
            if (impostors) list.Add(Of(GameTabRows.Neutral));
        }
        if (normal)
            foreach (var t in GameTabRows.Tail()) list.Add(Of(t));
        return list;
    }

    private static SectionPage.Group Of(GameTabRows.Group t)
    {
        var g = new SectionPage.Group { Title = t.Title.ToString() };
        g.Opts.AddRange(t.Opts);
        return g;
    }

    // ---- マップとモード (選ぶのは「あそび方」の頁) ----

    private static IGameOptions Options => GameOptionsManager.Instance?.CurrentGameOptions;

    // 選んでいるマップの札 (アサナシオス号は、スケルドを選んだ上の別の設定)
    internal static int CurrentMap => Options == null ? -1 : Maps.SkyEntry.Chosen ? AthanasiosCard : Options.MapId;

    // マップ・左右反転・モードの組 (外で変えた時に頁を組み直すかを決める)
    internal static int TopKey()
    {
        var modes = MapVariants.Rows[1];
        return ((((CurrentMap * 31 + MapSettings.Mirror.Index) * 3 + MapSettings.SkyGates.Index) * 2 + MapSettings.SkyChores.Index) * 3 + MapSettings.SkyChart.Index) * 31 + modes.Current();
    }

    // 飛行船アサナシオス号の札。本編のマップの番号とは別の物で、選ぶと本編の設定はスケルドになり、MapSettings.Athanasios が立つ
    private const int AthanasiosCard = -100;
    private static Sprite _athanasiosIcon;

    internal static Sprite AthanasiosIcon()
    {
        if (!_athanasiosIcon) _athanasiosIcon = ButtonIcons.Decode("Icons", "map_athanasios", 100f, new Vector2(0.5f, 0.5f));
        return _athanasiosIcon;
    }

    // 選べるマップと、本編のマップ選びの絵
    internal static List<(int Id, Sprite Icon)> MapIcons()
    {
        var list = new List<(int, Sprite)>();
        var picker = GameSettingMenu.Instance && GameSettingMenu.Instance.GameSettingsTab ? GameSettingMenu.Instance.GameSettingsTab.MapPicker : null;
        var icons = picker ? picker.AllMapIcons : null;
        if (icons == null) return list;
        foreach (var icon in icons)
            if (icon != null && icon.MapIcon) list.Add(((int)icon.Name, icon.MapIcon));
        if (GameModeSwitch.IsNormal && AthanasiosIcon()) list.Add((AthanasiosCard, _athanasiosIcon));
        return list;
    }

    // 選んでいるマップの挿絵 (無いマップは null)
    private static Sprite MapImage()
    {
        var o = Options;
        return o != null ? UI.RoleArt.Illustration("Map_" + o.MapId) : null;
    }

    // 選んでいるマップの名前 (左右反転は名前の後ろに添える)
    internal static string MapName()
    {
        string name = MapNameOf(CurrentMap);
        return MapSettings.Mirror.Value && !Maps.SkyEntry.Chosen && name.Length > 0 ? $"{name}・{new Text("MapVariants.Mirrored")}" : name;
    }

    internal static string MapNameOf(int map)
    {
        if (map == AthanasiosCard) return new Text("Map.Athanasios");
        if (!TranslationController.Instance) return "";
        StringNames? n = map switch
        {
            0 => StringNames.MapNameSkeld,
            1 => StringNames.MapNameMira,
            2 => StringNames.MapNamePolus,
            4 => StringNames.MapNameAirship,
            5 => StringNames.MapNameFungle,
            _ => null,
        };
        return n.HasValue ? TranslationController.Instance.GetString(n.Value) : "";
    }

    internal static bool CanEdit() => AmongUsClient.Instance && AmongUsClient.Instance.AmHost;

    // 本編のマップ選びと同じ設定の欄へ書く (同期と保存は画面を閉じた時に本編の仕組みで)
    internal static void SelectMap(int id)
    {
        var o = Options;
        bool sky = id == AthanasiosCard;
        if (o == null || id < 0 && !sky || !CanEdit() || CurrentMap == id) return;
        MapSettings.Athanasios.SetIndex(sky ? 1 : 0);
        o.SetByte(ByteOptionNames.MapId, (byte)(sky ? 0 : id));
        VanillaRoles.Dirty = true;
        SettingsMenu.RefreshAll();
    }

    // 試験用
    internal static string Command(SectionPage page, string[] a)
    {
        if (page == Game && a.Length > 1 && a[0] == "map" && a[1] == "ath")
        {
            SelectMap(AthanasiosCard);
            return $"map={CurrentMap} ath={MapSettings.Athanasios.Value}";
        }
        if (page == Game && a.Length > 1 && a[0] == "map" && int.TryParse(a[1], out int id))
        {
            SelectMap(id);
            return $"map={(Options != null ? Options.MapId : -1)}";
        }
        if (page == Game && a.Length > 1 && a[0] == "gates" && int.TryParse(a[1], out int g) && g is >= 0 and <= 2)
        {
            MapVariants.Gates.Select(g);
            return $"gates={MapSettings.SkyGates.Value}";
        }
        if (page == Game && a.Length > 1 && a[0] == "chores" && int.TryParse(a[1], out int w) && w is 0 or 1)
        {
            MapVariants.Chores.Select(w);
            return $"chores={MapSettings.SkyChores.Value}";
        }
        if (page == Game && a.Length > 2 && a[0] == "chip" && int.TryParse(a[1], out int r) && int.TryParse(a[2], out int i) && r >= 0 && r < MapVariants.Rows.Length && i >= 0 && i < MapVariants.Rows[r].Items.Length)
        {
            MapVariants.Rows[r].Select(MapVariants.Rows[r].Items[i].Index);
            return $"mirror={MapSettings.Mirror.Value} mode={GameModeSwitch.Current}";
        }
        if (page == Game && a.Length > 0 && a[0] == "imp")
        {
            var o = Options;
            return $"impostors={ImpostorRange.Min.Value}-{(o != null ? o.NumImpostors : -1)} neutrals={NeutralKillSettings.MinNeutrals.Value}-{NeutralKillSettings.MaxNeutrals.Value}";
        }
        return page.Command(a);
    }
}
