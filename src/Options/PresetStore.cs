using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using AmongUs.GameOptions;
using BepInEx;
using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Options;

// 設定のプリセット (ホストの MRP の設定値と本編のゲーム設定に名前を付けて保存した物)。
// 保存先 = BepInEx/config/MoreRolesPlus/presets/<名前>.txt。
// 人に渡す・人からもらう時は「受け渡しのフォルダ」(PC はデスクトップの MRP_Presets) を通す:
// 書き出し = そのフォルダへ写す・取り込み = そのフォルダにある物を全部写してくる (同じ名前は上書きしない)
internal static class PresetStore
{
    public static string Dir => Path.Combine(Paths.ConfigPath, "MoreRolesPlus", "presets");

    public static string ShareDir => OperatingSystem.IsAndroid()
        ? Path.Combine(Application.persistentDataPath, "MRP_Presets")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MRP_Presets");

    private static string PathOf(string name) => Path.Combine(Dir, name + ".txt");

    // 名前に使えるのは文字・数字・_ と - だけ (置き場の外を指せないように)。Windows が予約している名前 (CON・NUL など) は使わない
    public static bool ValidName(string s) => s.Length is > 0 and <= 30 && Regex.IsMatch(s, @"^[\w\-]+\z") && !Reserved.IsMatch(s);

    private static readonly Regex Reserved = new(@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\z", RegexOptions.IgnoreCase);

    public static bool Exists(string name) => ValidName(name) && File.Exists(PathOf(name));

    // 保存した日時 (読めなければ null)
    public static DateTime? SavedAt(string name)
    {
        try { return Exists(name) ? File.GetLastWriteTime(PathOf(name)) : null; }
        catch (Exception) { return null; }
    }

    public static List<string> Names()
    {
        var list = new List<string>();
        try
        {
            if (Directory.Exists(Dir))
                foreach (var f in Directory.GetFiles(Dir, "*.txt")) list.Add(Path.GetFileNameWithoutExtension(f));
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"presets list: {e.Message}"); }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static string Save(string name)
    {
        if (!ValidName(name)) return new Text("PresetStore.BadName");
        OptionSync.RestoreOwn();
        Registry.SaveTo(PathOf(name));
        SaveVanilla(PathOf(name));
        PresetLabel.Remember(name);
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) OptionSync.SendAll(); // 客の板の名前も変える
        return new Text("PresetStore.SavedTheCurrentSettingsAs").With("name", name);
    }

    // 読み込んで全員へ送る。読めなかったら元の設定に戻す
    public static string Load(string name)
    {
        if (!Exists(name)) return new Text("PresetStore.NoPreset").With("name", name);
        OptionSync.RestoreOwn();
        if (!Registry.LoadFrom(PathOf(name)))
        {
            Registry.Load();
            return new Text("PresetStore.CouldntRead").With("name", name);
        }
        Registry.Save();
        LoadVanilla(PathOf(name));
        PresetLabel.Remember(name);
        Roles.TeamSizes.Recheck();
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) OptionSync.SendAll();
        LobbyView.OnOptionsReceived();
        SettingsMenu.RefreshAll();
        return new Text("PresetStore.Loaded").With("name", name);
    }

    // 本編のゲーム設定 (インポスターの数・速さ・本編の役職ごとの設定など) は本編の形式のまま 1 行に入れる
    private const string VanillaKey = "vanilla.options";

    private static void SaveVanilla(string path)
    {
        string line = VanillaLine();
        if (line == null) return;
        try { File.AppendAllText(path, line + "\n"); }
        catch (Exception e) { Plugin.Logger.LogWarning($"preset vanilla save: {e.Message}"); }
    }

    // 本編のゲーム設定の 1 行 (設定のコードにも入れる)。読めなければ null
    internal static string VanillaLine(bool own = false)
    {
        try
        {
            var gm = GameOptionsManager.Instance;
            var opts = own ? gm?.GameHostOptions : gm?.CurrentGameOptions;
            if (opts == null) return null;
            byte[] bytes = gm.gameOptionsFactory.ToBytes(opts, false);
            return VanillaKey + "=" + Convert.ToBase64String(bytes);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"preset vanilla save: {e.Message}"); return null; }
    }

    // 部屋の外か自分がホストの時だけ本編の設定を置き換えて、本編の保存と同期を回す
    internal static void LoadVanilla(string path)
    {
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmConnected && !AmongUsClient.Instance.AmHost) return;
        try
        {
            string b64 = null;
            foreach (string line in File.ReadAllLines(path))
                if (line.StartsWith(VanillaKey + "=")) b64 = line[(VanillaKey.Length + 1)..].Trim();
            if (string.IsNullOrEmpty(b64)) return;
            var gm = GameOptionsManager.Instance;
            if (gm == null) return;
            var opts = gm.gameOptionsFactory.FromBytes(Convert.FromBase64String(b64));
            if (opts == null || opts.GameMode != gm.CurrentGameOptions.GameMode) return;
            // 部屋の言語は今の部屋のままにする。公式鯖は、部屋と違う言語の入った設定を送ったホストを切断する (2026-11-27 公式アジアで実測)
            var keywords = gm.CurrentGameOptions.Keywords;
            if (opts.TryCast<NormalGameOptionsV12>() is { } normal) normal.Keywords = keywords;
            else if (opts.TryCast<HideNSeekGameOptionsV12>() is { } hns) hns.Keywords = keywords;
            VanillaGame.MarkCustom(opts);
            // 公式サーバーの部屋にいる間は、本編の上限を超えた定員とインポスターの数を送らない
            if (AmongUsClient.Instance && AmongUsClient.Instance.AmConnected && ServerKind.IsOfficial()) Crowded.ClampToVanilla(opts);
            // 保存されるのはホストの設定の方 (今の設定と別に持っている) なので両方を置き換える
            gm.GameHostOptions = opts;
            gm.CurrentGameOptions = opts;
            Roles.Builtin.VanillaRoles.Dirty = true;
            Roles.Builtin.VanillaRoles.OnMenuClosed();
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"preset vanilla load: {e.Message}"); }
    }

    public static string Delete(string name)
    {
        if (!Exists(name)) return new Text("PresetStore.NoPreset").With("name", name);
        File.Delete(PathOf(name));
        PresetLabel.Recheck();
        return new Text("PresetStore.Deleted").With("name", name);
    }

    public static string Export(string name)
    {
        if (!Exists(name)) return new Text("PresetStore.NoPreset").With("name", name);
        try
        {
            Directory.CreateDirectory(ShareDir);
            File.Copy(PathOf(name), Path.Combine(ShareDir, name + ".txt"), true);
            return new Text("PresetStore.ExportedTo").With("name", name).With("shareDir", ShareDir);
        }
        catch (Exception e) { return new Text("PresetStore.CouldntExport").With("message", e.Message); }
    }

    // 受け渡しのフォルダにある物を全部取り込む (同じ名前が既にある物は飛ばす)
    public static string Import()
    {
        try
        {
            Directory.CreateDirectory(ShareDir);
            Directory.CreateDirectory(Dir);
            int added = 0, skipped = 0;
            foreach (var f in Directory.GetFiles(ShareDir, "*.txt"))
            {
                string name = Path.GetFileNameWithoutExtension(f);
                if (!ValidName(name) || File.Exists(PathOf(name))) { skipped++; continue; }
                File.Copy(f, PathOf(name), false);
                added++;
            }
            return new Text("PresetStore.ImportedSkippedFrom").With("added", added).With("skipped", skipped).With("shareDir", ShareDir);
        }
        catch (Exception e) { return new Text("PresetStore.CouldntImport").With("message", e.Message); }
    }

    // 受け渡しのフォルダをエクスプローラーで開く (PC)
    public static string OpenShare()
    {
        try
        {
            Directory.CreateDirectory(ShareDir);
            if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start("explorer.exe", "\"" + ShareDir + "\"");
            return ShareDir;
        }
        catch (Exception e) { return e.Message; }
    }
}
