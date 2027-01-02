using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 役職とアドオンを画面に出す: イントロの役職名と説明・自分の名前の上の役職名・タスク欄の説明・会議の名札
internal static class RoleDisplay
{
    private static readonly List<GameObject> Tags = new();
    private static ImportantTextTask _header;

    // 役職名の後ろに付けるアドオン名 (人ごとに最初に要る時に 1 回だけ作る。役職を配り直すと消える)
    private static readonly string[] Suffixes = new string[256];

    public static void OnAssigned(RoleBase role)
    {
        if (!role.IsLocal || role.HiddenWhileAlive) return;
        Menu.NameTaskTag.Refresh(role.Player);
        try { AddNameTag(role.Player, LabelOf(role)); }
        catch (Exception e) { Plugin.Logger.LogWarning($"name tag: {e.Message}"); }
        try { EnsureTaskHeader(role.Player); }
        catch (Exception e) { Plugin.Logger.LogWarning($"task header: {e.Message}"); }
    }

    // 役職が無く (本編の役職のまま) アドオンだけが付いた人の表示。自分の端末の分だけ作る
    public static void OnAddonsOnly(PlayerControl p)
    {
        if (!p || !p.AmOwner || RoleState.AddonsOf(p.PlayerId).Count == 0) return;
        try { AddNameTag(p, AddonSuffix(p.PlayerId).TrimStart()); }
        catch (Exception e) { Plugin.Logger.LogWarning($"name tag: {e.Message}"); }
        try { EnsureTaskHeader(p); }
        catch (Exception e) { Plugin.Logger.LogWarning($"task header: {e.Message}"); }
    }

    // 自分の役職のうち MRP が表示する物 (本編の役職は本編の表示のまま)
    // 生きている間は隠す役職 (HiddenWhileAlive) も、生きている間は本編の役職の表示のまま
    private static RoleBase Shown => RoleState.Local is { IsVanilla: false } r && !(r.HiddenWhileAlive && LocalAlive) ? r : null;

    private static bool LocalAlive
    {
        get
        {
            var lp = PlayerControl.LocalPlayer;
            return lp && lp.Data != null && !Captive.TrueGhost(lp);
        }
    }

    // 自分に表示する役職かアドオンがあるか
    internal static bool HasLocal()
    {
        if (RoleState.Local != null) return true;
        var lp = PlayerControl.LocalPlayer;
        return lp && RoleState.AddonsOf(lp.PlayerId).Count > 0;
    }

    // 役職名の後ろに小さく並べるアドオン名 (" +鷹の目 +早撃ち")。付いていなければ空
    public static string AddonSuffix(byte pid)
    {
        var s = Suffixes[pid];
        if (s != null) return s;
        var all = RoleState.AddonsOf(pid);
        if (all.Count == 0) return ""; // まだ付いていないだけかもしれないので覚えない
        bool hidden = all.Any(a => a.HiddenFromSelf);
        var list = all.Where(a => a.ShownToLocal()).ToList();
        if (list.Count == 0) return "";
        var sb = new StringBuilder(" <size=70%>");
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append('+').Append(list[i].ColoredName);
        }
        string str = sb.Append("</size>").ToString();
        if (!hidden) Suffixes[pid] = str; // 気付かないアドオンは死ぬと見えるので覚えない
        return str;
    }

    // アドオンごとの一行の説明 (行頭に改行つき)。付いていなければ空。size = 文字の大きさ (% で)
    public static string AddonLines(byte pid, int size = 100)
    {
        var list = RoleState.AddonsOf(pid);
        if (list.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var a in list)
        {
            if (!a.ShownToLocal()) continue;
            sb.Append('\n');
            if (size != 100) sb.Append("<size=").Append(size).Append("%>");
            sb.Append("<color=").Append(a.Color).Append(">+").Append(a.Name).Append(": ").Append(a.Blurb).Append("</color>");
            if (size != 100) sb.Append("</size>");
        }
        return sb.ToString();
    }

    // 役職名 + アドオン名 (色付き)
    public static string LabelOf(RoleBase role) => role.ShownColoredName + AddonSuffix(role.PlayerId);

    // 自分の役職の名前・説明が試合の途中で変わった (フェイクジェスターの自覚など): 名前の上の役職名とタスク欄を書き直す
    internal static void Relabel(RoleBase role)
    {
        if (role == null || !role.IsLocal) return;
        foreach (var go in Tags)
        {
            var tmp = go ? go.GetComponent<TextMeshPro>() : null;
            if (tmp) tmp.text = LabelOf(role);
        }
        try { EnsureTaskHeader(role.Player); }
        catch (Exception e) { Plugin.Logger.LogWarning($"task header: {e.Message}"); }
    }

    public static void Clear()
    {
        System.Array.Clear(Suffixes, 0, Suffixes.Length);
        foreach (var go in Tags)
        {
            if (go) UnityEngine.Object.Destroy(go);
        }
        Tags.Clear();
        if (_header)
        {
            // タスク欄の一覧に残すと本編が消えた物の文字を読みに行くので、先に外す
            var lp = PlayerControl.LocalPlayer;
            if (lp && lp.myTasks != null) lp.myTasks.Remove(_header.Cast<PlayerTask>());
            UnityEngine.Object.Destroy(_header.gameObject);
        }
        _header = null;
    }

    // タスク欄の先頭に役職の説明を入れる。本編がタスク欄の文字を組み立てる時にそのまま並ぶので、毎フレームの処理は増えない。
    // 本編はタスクを配り直すたびに一覧を作り直すので、配り終わった後にも呼ぶ (SetTasksPatch)
    public static void EnsureTaskHeader(PlayerControl p)
    {
        var role = Shown;
        if (!p || !p.AmOwner || p.myTasks == null) return;
        if (role == null && RoleState.AddonsOf(p.PlayerId).Count == 0 && !StatusEffects.Any)
        {
            DetachTaskHeader(p);
            return;
        }
        string text = "";
        if (role != null)
        {
            text = $"<color={role.ShownColor}>{role.ShownName}: {role.Description}";
            if (role.Team == Team.Neutral) text += "\n" + new Text("RoleDisplay.YourTasksDoNotCount");
            text += "</color>";
        }
        text = (text + AddonLines(p.PlayerId) + StatusEffects.Lines()).TrimStart('\n');
        if (!_header)
        {
            var go = new GameObject("MrpRoleTask");
            go.transform.SetParent(p.transform, false);
            _header = go.AddComponent<ImportantTextTask>();
        }
        var task = _header.Cast<PlayerTask>();
        if (!p.myTasks.Contains(task)) p.myTasks.Insert(0, task);
        _header.Text = text;
    }

    // タスク欄のこの行が役職の説明の行か (本編が死んだ時に文字を書き換えることがある)
    internal static bool IsTaskHeader(PlayerTask t) => _header && t && t.Pointer == _header.Pointer;

    public static void DetachTaskHeader(PlayerControl p)
    {
        if (_header && p.myTasks != null) p.myTasks.Remove(_header.Cast<PlayerTask>());
    }

    // 会議の名札に役職名を出す。自分の分と、設定で許された分 (死んだ後は全員・インポスター同士)
    public static void AddMeetingTag(PlayerVoteArea pva)
    {
        if (!pva) return;
        byte pid = pva.PlayerId.Value;
        var role = RoleState.Of(pid);
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.Data == null) return;
        string label;
        if (Dev.DevGod.On) label = Dev.DevGod.Label(pid);
        else
        {
            var addons = RoleState.AddonsOf(pid);
            if (role == null && addons.Count == 0) return;
            bool show = (pid == lp.PlayerId && !(role is { HiddenWhileAlive: true } && !lp.Data.IsDead))
                        || (lp.Data.IsDead && (RoleSettings.GhostSees || Spectate.IsWatching(lp.PlayerId)))
                        || (role != null && role.Team == Team.Impostor && RoleSettings.ImpostorsSeeRoles && lp.Data.Role && lp.Data.Role.IsImpostor);
            label = !show ? null : role != null ? LabelOf(role) : AddonSuffix(pid).TrimStart();
        }
        if (label == null) return;

        var name = pva.NameText;
        var go = UnityEngine.Object.Instantiate(name.gameObject, name.transform.parent);
        go.name = "MrpMeetingRole";
        RemoveClonedTags(go);
        // 名前の下には本編の色の名前があるので、名前の上に小さく出す
        go.transform.localPosition = name.transform.localPosition + new Vector3(0f, 0.17f, 0f);
        go.transform.localScale = name.transform.localScale * 0.6f;
        var tmp = go.GetComponent<TextMeshPro>();
        tmp.text = label;
        FitPlate(tmp, pva);
    }

    // 役職名とアドオンの字が長いと、本編の名前の枠で折り返して名前に重なる。1 行のまま名札の幅まで縮め、
    // 読めないほど小さくなる時は 2 行目を上へ伸ばす。会議の窓が開く途中は画面での大きさが決まっていないので、名札の中の位置だけで測る
    private static void FitPlate(TextMeshPro tmp, PlayerVoteArea pva)
    {
        var bg = pva.Background;
        var t = tmp.transform;
        if (!bg || !bg.sprite || bg.transform.parent != t.parent) return;
        tmp.enableWordWrapping = false;
        float half = bg.drawMode == SpriteDrawMode.Simple ? bg.sprite.bounds.extents.x : bg.size.x * 0.5f;
        float room = bg.transform.localPosition.x + half * Mathf.Abs(bg.transform.localScale.x) - t.localPosition.x - 0.06f;
        // 右上に耳打ちのボタンが付く名札では、その手前まで
        room = Mathf.Min(room, Commands.Whisper.PlateLeft(pva) - t.localPosition.x - 0.03f);
        var size = tmp.GetPreferredValues(tmp.text);
        float k = Mathf.Abs(t.localScale.x), need = size.x * 0.5f * k;
        if (room <= 0f || need <= room) return;
        const float Least = 0.6f;
        float fit = room / need;
        t.localScale *= Mathf.Max(Least, fit);
        if (fit >= Least) return;
        tmp.enableWordWrapping = true;
        tmp.alignment = TextAlignmentOptions.Bottom;
        tmp.rectTransform.sizeDelta = new Vector2(room * 2f / (k * Least), size.y);
    }

    // 名前の文字を複製して、名前の少し上に役職名を出す (本編は複製した方を書き換えないので一度置けば残る)
    private static void AddNameTag(PlayerControl player, string label)
    {
        var name = player.cosmetics.nameText;
        var go = UnityEngine.Object.Instantiate(name.gameObject, name.transform);
        go.name = "MrpRoleTag";
        RemoveClonedTags(go);
        go.transform.localPosition = new Vector3(0f, 0.22f, 0f);
        go.transform.localScale = new Vector3(0.75f, 0.75f, 1f);
        var tmp = go.GetComponent<TextMeshPro>();
        tmp.text = label;
        Tags.Add(go);
    }

    // 名前の文字を複製すると、前の役職名と名前の後ろの印 (Destroy はフレームの終わりまで残る) まで付いてくるので外す
    internal static void RemoveClonedTags(GameObject go)
    {
        for (int i = go.transform.childCount - 1; i >= 0; i--)
        {
            var child = go.transform.GetChild(i).gameObject;
            if (child.name is "MrpRoleTag" or Menu.NameTaskTag.TagName or RoleFrame.MarkName)
            {
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }
    }

    public static void ApplyIntro(IntroCutscene intro)
    {
        var role = Shown;
        if (!intro) return;
        if (role == null)
        {
            // 役職が無い人は本編の役職の表示のまま、説明の下にアドオンを足す
            var lp = PlayerControl.LocalPlayer;
            if (lp && RoleState.AddonsOf(lp.PlayerId).Count > 0)
            {
                // 本編のコルーチンは何度も進むので、足し終えていたら足さない
                string add = AddonLines(lp.PlayerId, 80), cur = intro.RoleBlurbText.text;
                if (!cur.EndsWith(add, StringComparison.Ordinal)) intro.RoleBlurbText.text = cur + add;
            }
            return;
        }
        var color = ParseColor(role.ShownColor);
        intro.YouAreText.color = color;
        intro.RoleText.text = role.ShownName;
        intro.RoleText.color = color;
        intro.RoleBlurbText.text = role.Blurb.ToString() + AddonLines(role.PlayerId, 80);
        intro.RoleBlurbText.color = color;
        UI.EpithetIntro.Begin(intro, role);
    }

    internal static Color ParseColor(string hex)
    {
        if (hex != null && hex.StartsWith('#') && hex.Length >= 7
            && uint.TryParse(hex.AsSpan(1, 6), System.Globalization.NumberStyles.HexNumber, null, out uint v))
            return new Color(((v >> 16) & 0xff) / 255f, ((v >> 8) & 0xff) / 255f, (v & 0xff) / 255f, 1f);
        return Color.white;
    }
}

// イントロで役職を見せる所 (コルーチン ShowRole の中身)。本編が役職名を書いた後に上書きする
[HarmonyPatch]
internal static class IntroShowRolePatch
{
    // コルーチンが持っている IntroCutscene (<>4__this)。IntroCutscene.Instance はこの時点で空のことがある
    private static PropertyInfo _owner;

    public static MethodBase TargetMethod()
    {
        var t = typeof(IntroCutscene).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .First(n => n.Name.Contains("ShowRole"));
        _owner = AccessTools.Property(t, "__4__this");
        return AccessTools.Method(t, "MoveNext");
    }

    public static void Postfix(object __instance)
    {
        if (!RoleDisplay.HasLocal() || _owner == null) return;
        RoleDisplay.ApplyIntro(_owner.GetValue(__instance) as IntroCutscene);
    }
}

// タスクが配り直された後 (コルーチン CoSetTasks が終わった時) に、タスク欄の説明を入れ直す
[HarmonyPatch]
internal static class SetTasksPatch
{
    private static PropertyInfo _owner, _tasks;

    public static MethodBase TargetMethod()
    {
        var t = typeof(PlayerControl).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .First(n => n.Name.Contains("CoSetTasks"));
        _owner = AccessTools.Property(t, "__4__this");
        _tasks = AccessTools.Property(t, "tasks");
        return AccessTools.Method(t, "MoveNext");
    }

    // 本編は配り直す時に一覧のタスクを全部破棄するので、その間は説明を一覧から外しておく
    // (破棄は予約でフレームの終わりまで生きているため、入れたままだと同じ物を入れ直して後で消える)
    // 客の側で体が動き出す前のダミーに届いた分は、組み立てずに取っておく (Dev.DummyPatches.HoldEarlyTasks)
    public static bool Prefix(object __instance)
    {
        if (_owner == null) return true;
        var p = _owner.GetValue(__instance) as PlayerControl;
        if (!p) return true;
        if (!p.AmOwner && _tasks != null && p.Data == null
            && Dev.DummyPatches.HoldEarlyTasks(p, _tasks.GetValue(__instance) as Il2CppSystem.Collections.Generic.List<NetworkedPlayerInfo.TaskInfo>))
            return false;
        if (p.AmOwner && RoleDisplay.HasLocal()) RoleDisplay.DetachTaskHeader(p);
        if (p.AmOwner) TaskNotice.Detach(p);
        return true;
    }

    public static void Postfix(object __instance, bool __result, bool __runOriginal)
    {
        if (!__runOriginal || __result || _owner == null) return;
        var p = _owner.GetValue(__instance) as PlayerControl;
        if (!p) return;
        Menu.NameTaskTag.Refresh(p);
        if (!p.AmOwner) return;
        if (RoleDisplay.HasLocal())
        {
            try { RoleDisplay.EnsureTaskHeader(p); }
            catch (Exception e) { Plugin.Logger.LogWarning($"task header: {e.Message}"); }
        }
        TaskNotice.Reattach();
    }
}

// 試合の途中で陣営が変わった時に、本編のタスク欄の見出し (インポスターの「サボタージュを行い…/偽のタスク」) を付け直す。
// 本編は見出しをタスクを配る時にしか足さず、役職が替わっても外さないので、インポスターからクルーに替わると赤い見出しが残る
[HarmonyPatch(typeof(RoleManager), nameof(RoleManager.SetRole))]
internal static class RoleChangeTaskHeaderPatch
{
    public static void Postfix([HarmonyArgument(0)] PlayerControl targetPlayer)
    {
        if (!targetPlayer || !targetPlayer.AmOwner || !ShipStatus.Instance || targetPlayer.Data == null || targetPlayer.Data.IsDead) return;
        var role = targetPlayer.Data.Role;
        var tasks = targetPlayer.myTasks;
        if (!role || tasks == null || !HasDealtTasks(tasks)) return; // 配る前は本編が配る時に見出しを付ける
        try
        {
            string impostorLine = TranslationController.Instance.GetString(StringNames.ImpostorTask);
            bool had = false;
            for (int i = tasks.Count - 1; i >= 0; i--)
            {
                var t = tasks[i];
                var it = t ? t.TryCast<ImportantTextTask>() : null;
                if (it == null || RoleDisplay.IsTaskHeader(t) || it.Text == null || !it.Text.Contains(impostorLine)) continue;
                tasks.RemoveAt(i);
                UnityEngine.Object.Destroy(it.gameObject);
                had = true;
            }
            if (!role.IsImpostor)
            {
                if (had) Plugin.Logger.LogInfo("task header: impostor line removed (now crew side)");
                return;
            }
            // 役職の説明の行も同じ型なので、本編が見出しの置き場と取り違えないよう外してから付けさせる
            RoleDisplay.DetachTaskHeader(targetPlayer);
            role.SpawnTaskHeader(targetPlayer);
            if (RoleDisplay.HasLocal()) RoleDisplay.EnsureTaskHeader(targetPlayer);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"task header on role change: {e.Message}"); }
    }

    private static bool HasDealtTasks(Il2CppSystem.Collections.Generic.List<PlayerTask> tasks)
    {
        foreach (var t in tasks)
            if (t && t.TryCast<NormalPlayerTask>() != null) return true;
        return false;
    }
}

// 会議が始まった時に、並んだ名札それぞれへ (名札を作る CreateButton は本編の中で埋め込まれていて後置が呼ばれない)
[HarmonyPatch(typeof(MeetingHud), "Start")]
internal static class MeetingTagPatch
{
    public static void Postfix(MeetingHud __instance)
    {
        if (!RoleState.Any) return;
        try
        {
            foreach (var pva in __instance.playerStates) RoleDisplay.AddMeetingTag(pva);
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"meeting tag: {e.Message}"); }
    }
}
