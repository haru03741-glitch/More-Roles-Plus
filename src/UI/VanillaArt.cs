// Based on https://github.com/haru03741-glitch/TownOfHost_L Modules/SettingsMenu/UI/VanillaArt.cs (GPL-3.0)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 設定画面のアイコンに使う本編の絵 (役職のアイコン・能力のボタン・歯車など) を、絵の名前で引く。
// 読み込まれている絵をメインメニューで 1 回なめて、要る物だけを控える (星など、部屋に入ると片付けられる絵があるため)。本編の絵なので、DLL に素材は増えない。
// 見つからない絵は null を返す (使う側は絵なしで組む)
[HarmonyLib.HarmonyPatch(typeof(MainMenuManager), nameof(MainMenuManager.Start))]
internal static class VanillaArt
{
    public static void Postfix() => Refill();

    public const string Impostor = "ICON-Impostor", Shapeshifter = "ICON-ShapeshifterS", Phantom = "ICON-PhantomS", Viper = "ICON-ViperS",
        Engineer = "ICON-EngineerS", Scientist = "ICON-ScientistS", Angel = "ICON-GuardianAngelS", Tracker = "ICON-TrackerS",
        Noisemaker = "ICON-NoisemakerS", Detective = "ICON-DetectiveS", Judge = "ICON-JudgeS", Camera = "ICON-SpiritGuideS",
        Runner = "ICON-PLAYb", Crowd = "ICON-FriendList", Heart = "ICON-Friend", Clock = "ICON-RecentPlayers", Block = "ICON-Block",
        Copy = "ICON-CopyCode", Cog = "SettingsCog", Sabotage = "sabotage", Report = "report", Admin = "mapAdmin", Ghost = "haunt",
        Star = "UI_Currency_Star", Turn = "icon-invert", Mouse = "icon-mouse", Lobby = "ICON-Lobby", Stick = "icon-joystick",
        CheckBox = "BUTTON-CheckboxInactive", CheckBoxOver = "BUTTON-CheckboxHighlight", CheckMark = "IMAGE-CheckMark";

    private static readonly HashSet<string> Wanted = new(StringComparer.Ordinal)
    {
        Impostor, Shapeshifter, Phantom, Viper, Engineer, Scientist, Angel, Tracker, Noisemaker, Detective, Judge, Camera, Runner, Crowd,
        Heart, Clock, Block, Copy, Cog, Sabotage, Report, Admin, Ghost, Star, Turn, Mouse, Lobby, Stick, CheckBox, CheckBoxOver, CheckMark,
    };

    // 元から色の付いた絵 (役職の色を掛けると濁るので、白のまま出す)
    private static readonly HashSet<string> Painted = new(StringComparer.Ordinal) { Runner, Heart, Block, Sabotage, Report, Admin, Ghost, Star };

    private static readonly Dictionary<string, Sprite> Found = new(StringComparer.Ordinal);
    private static bool _scanned;
    private static int _scans;
    private const int MaxScans = 4;   // 名前の違う版で、設定画面を開くたびに全部の絵をなめ続けないため

    public static bool IsPainted(string name) => name != null && Painted.Contains(name);

    public static Sprite Get(string name)
    {
        if (name == null) return null;
        if (Found.TryGetValue(name, out var s) && s) return s;
        if (_scanned) return null;
        Scan();
        return Found.TryGetValue(name, out s) && s ? s : null;
    }

    // メインメニューと、設定画面を開いた時に呼ぶ: 足りない絵 (まだ見つかっていない・捨てられた) があれば探し直す
    // (「Prepare」という名前にはしない: パッチの前準備として、起動の途中で自動で呼ばれてしまう)
    public static void Refill()
    {
        if (_scans >= MaxScans) return;
        foreach (var name in Wanted)
            if (!Found.TryGetValue(name, out var s) || !s) { Scan(); return; }
    }

    private static void Scan()
    {
        _scanned = true;
        _scans++;
        var sw = Stopwatch.StartNew();
        int n = 0;
        foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<Sprite>()))
        {
            n++;
            string name = o ? o.name : null;
            if (name == null || !Wanted.Contains(name) || Found.TryGetValue(name, out var have) && have) continue;
            var sp = o.TryCast<Sprite>();
            if (!sp) continue;
            // シーンの切り替えで絵が捨てられないようにする
            sp.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            if (sp.texture) sp.texture.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            Found[name] = sp;
        }
        int live = 0;
        foreach (var s in Found.Values) if (s) live++;
        Plugin.Logger.LogInfo($"vanilla art: {live}/{Wanted.Count} ({n} sprites, {sw.ElapsedMilliseconds}ms)");
    }

    // w × h の中に収めたアイコン (色の付いた絵は白のまま・暗くする時だけ薄める)。絵が無ければ null
    public static Picture Icon(string name, float size, Color color, float alpha = 1f)
    {
        var sp = Get(name);
        if (!sp) return null;
        var c = IsPainted(name) ? Color.white : color;
        c.a = alpha;
        return new Picture(sp, size, size) { Fit = true, Color = c };
    }
}
