using System;
using System.Collections.Generic;
using System.Linq;
using AmongUs.GameOptions;
using HarmonyLib;
using Hazel;
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;

namespace MoreRolesPlus.Roles;

// 試合中の役職とアドオンの持ち主。PlayerId (0〜255) で引ける表にしておく (毎フレーム引いても軽いように)
public static class RoleState
{
    private static readonly RoleBase[] ByPlayer = new RoleBase[256];
    private static readonly List<AddonBase>[] AddonsByPlayer = new List<AddonBase>[256];
    private static readonly List<AddonBase> NoAddons = new();
    private static readonly List<RoleBase> Active = new();
    private static readonly List<AddonBase> ActiveAddons = new();

    public static RoleBase Of(byte playerId) => ByPlayer[playerId];
    public static RoleBase Of(PlayerControl p) => p ? ByPlayer[p.PlayerId] : null;

    // 役職として動いている物 (今は本人の役職そのもの。中に別の役職を持って動く役職を足す時はここで中身を返す)。
    // 「その人がこの役職か」を能力の電文や判定で見る時はこちら
    public static RoleBase Acting(RoleBase r) => r;
    public static RoleBase ActingOf(byte playerId) => Acting(ByPlayer[playerId]);
    public static RoleBase ActingOf(PlayerControl p) => p ? Acting(ByPlayer[p.PlayerId]) : null;

    // その人に付いているアドオン (付いた順・無ければ空)
    public static IReadOnlyList<AddonBase> AddonsOf(byte playerId) => AddonsByPlayer[playerId] ?? NoAddons;

    // 自分の役職 (無ければ null)
    public static RoleBase Local { get; private set; }

    public static IReadOnlyList<RoleBase> All => Active;
    public static IReadOnlyList<AddonBase> AllAddons => ActiveAddons;

    // 役職かアドオンが誰かに付いているか (どちらも無い試合は本編のまま)
    public static bool Any => Active.Count > 0 || ActiveAddons.Count > 0;

    // 今の試合の寿命 (役職の寿命の親)。役職の外で試合中だけ何かを購読する時に使う
    public static Lifespan Match => _match ??= new Lifespan();
    private static Lifespan _match;

    // 第三陣営の役職か、別の陣営と勝つ役職 (RoleBase.NeedsMrpEnd) が誰かに付いている試合か (付いていない試合の勝敗は本編のまま)
    public static bool AnyNeutral { get; private set; }

    internal static void Assign(PlayerControl p, RoleBase proto, IReadOnlyList<AddonBase> addonProtos, bool madden = false)
    {
        GameEnd.ForgetImpostorCount();
        var role = (RoleBase)Activator.CreateInstance(proto.GetType());
        role.Madden = madden && proto.CanBeMadmate; // 陣営 (Team) を読む物より先に
        role.Player = p;
        role.PlayerId = p.PlayerId;
        role.Chance = proto.Chance;
        role.Count = proto.Count;
        Enter(p, role, null);
        // アドオンは役職の後 (役職の OnAssigned で作った物を前提にできるように)
        AttachAddons(p, addonProtos, role.Lifespan);
        Shown(p, role);
    }

    // kept = 時戻しで同じ実体を付け直す時の中身 (新しく付ける時は null)
    private static void Enter(PlayerControl p, RoleBase role, object[] kept)
    {
        ByPlayer[p.PlayerId] = role;
        Active.Add(role);
        Rules.TeamCount.Record(p.PlayerId, role);
        if (p.AmOwner) Local = role;
        if (role.NeedsMrpEnd) AnyNeutral = true;
        role.Lifespan = Match.Child();
        EventBinder.Bind(role);
        KillAbility.OnAssigned(role);
        if (role.CanVent != null) Rules.GameRules.ApplyRoleVent(role);
        try { role.OnAssigned(); }
        catch (Exception e) { Plugin.Logger.LogError($"{role.Id}.OnAssigned: {e}"); }
        if (kept != null) Reattached(role, kept);
        Abilities.OnAssigned(role);
        RoleFrame.OnAssigned(role);
    }

    private static void Reattached(Assignable a, object[] kept)
    {
        RoleFields.Refill(a, kept); // OnAssigned が入れた初めの値の上から
        Placed.Reattached(a);
        try { a.OnReattached(); }
        catch (Exception e) { Plugin.Logger.LogError($"{a.Id}.OnReattached: {e}"); }
    }

    private static void Shown(PlayerControl p, RoleBase role)
    {
        if (role.IsVanilla) RoleDisplay.OnAddonsOnly(p);
        else RoleDisplay.OnAssigned(role);
        if (Dev.DevGod.On) Dev.DevGod.Refresh();
    }

    // 試合の途中で 1 人の役職だけを替える (任命・サイドキック・役職の入れ替えなど)。ほかの人の役職と状態はそのまま。
    // 付いていたアドオンは付け直す (状態は新しくなる・替わった先に合わない物は外す = StaysWith)。ホストが Change で全員に配る
    internal static void Replace(PlayerControl p, RoleBase proto)
    {
        if (!p) return;
        byte pid = p.PlayerId;
        var old = ByPlayer[pid];
        var addonProtos = new List<AddonBase>();
        foreach (var a in AddonsOf(pid))
        {
            var ap = Options.Registry.Addons.Find(x => x.Id == a.Id);
            if (ap != null && ap.StaysWith(proto)) addonProtos.Add(ap);
        }
        old?.OnReplacing(proto);
        Leave(p, proto is { CanKill: true });
        if (proto == null) AssignAddonsOnly(p, addonProtos);
        else Assign(p, proto, addonProtos);
        Announce(p, old);
    }

    // 替えられた本人には、タスク欄の役職が黙って変わるだけにしない (サイドキックにされた・ジャッカルに上がったなど)
    private static void Announce(PlayerControl p, RoleBase old)
    {
        var now = ByPlayer[p.PlayerId];
        if (p.AmOwner && now is { IsVanilla: false } && now.Id != old?.Id)
        {
            PortKit.Flash(RoleDisplay.ParseColor(now.ShownColor));
            PortKit.Notice(new Text("RoleState.Changed").With("role", now.ShownColoredName).ToString());
        }
        MatchLog.NoteRole(p.PlayerId);
        Plugin.Logger.LogInfo($"role changed: {p.PlayerId} {old?.Id ?? "-"} -> {now?.Id ?? "-"}");
    }

    // その人の役職とアドオンを外す。willKill = 次の役職もキルできる
    private static void Leave(PlayerControl p, bool willKill)
    {
        var old = ByPlayer[p.PlayerId];
        Detach(p.PlayerId);
        if (old != null)
        {
            if (old.CanVent != null) Rules.GameRules.DropRoleVent(p);
            // キルできなくなる時は本編のキルボタンを外す (インポスターの土台は本編のまま)
            var rb = p.Data?.Role;
            if (old.CanKill && !willKill && rb && !rb.IsImpostor)
            {
                rb.CanUseKillButton = false;
                if (p.AmOwner && Vanilla.Hud) Vanilla.Hud.KillButton.ToggleVisible(false);
            }
        }
        if (!p.AmOwner) return;
        Local = null;
        Abilities.Clear();
        KillAbility.Clear();
        RoleDisplay.Clear();
    }

    // 一覧と購読から外して寿命を切る (抜けた人にも使う)
    private static void Detach(byte pid)
    {
        foreach (var a in AddonsOf(pid).ToArray()) DetachAddon(a);
        AddonsByPlayer[pid] = null;
        if (ByPlayer[pid] is not { } old) return;
        RoleFrame.Remove(old);
        Active.Remove(old);
        ByPlayer[pid] = null;
        Release(old);
    }

    private static void DetachAddon(AddonBase a)
    {
        RoleFrame.Remove(a);
        ActiveAddons.Remove(a);
        Release(a);
    }

    // 寿命を切る。時戻しのいる試合では同じ実体を付け直すことがあるので、片付けで消される中身を残しておく
    private static void Release(Assignable a)
    {
        var kept = TimeRewind.On ? RoleFields.Keep(a) : null;
        a.Lifespan?.Release();
        if (kept != null) RoleFields.Refill(a, kept);
    }

    // 時戻し (全員の端末で): 付け替えを 1 つ戻す
    internal static void Revert(RoleRewind.Change c)
    {
        var p = PortKit.ById(c.Pid);
        bool here = p && p.Data != null && !p.Data.Disconnected;
        try
        {
            GameEnd.ForgetImpostorCount();
            if (ByPlayer[c.Pid] == c.Role && c.Role != null) DropAddedAddons(p, c, here); // アドオンが付いただけ: 役職には触らない
            else if (here) Swap(p, c);
            else Detach(c.Pid); // もう抜けた人: 並びだけを揃える (揃わないと、ほかの人の能力の控えが読めない)
        }
        finally
        {
            // 途中で失敗しても、一覧は控えのとおりにする (この端末だけ並びがずれると、以後の能力の控えも読めない)。
            // 控えの後から付いた人 (体が遅れて届いたダミーなど) は後ろに残す
            ByPlayer[c.Pid] = c.Role;
            AddonsByPlayer[c.Pid] = c.Addons.Count > 0 ? new List<AddonBase>(c.Addons) : null;
            var late = Active.Where(r => r.PlayerId != c.Pid && Array.IndexOf(c.Roles, r) < 0).ToArray();
            var lateAddons = ActiveAddons.Where(a => a.PlayerId != c.Pid && Array.IndexOf(c.AllAddons, a) < 0).ToArray();
            Active.Clear();
            Active.AddRange(c.Roles);
            Active.AddRange(late);
            ActiveAddons.Clear();
            ActiveAddons.AddRange(c.AllAddons);
            ActiveAddons.AddRange(lateAddons);
        }
    }

    private static void Swap(PlayerControl p, RoleRewind.Change c)
    {
        var was = ByPlayer[c.Pid];
        Leave(p, c.Role is { CanKill: true });
        if (c.Base is { } vanilla && !p.Data.IsDead && p.Data.Role && p.Data.Role.Role != vanilla) RoleManager.Instance.SetRole(p, vanilla);
        if (c.Role != null) Reuse(p, c.Role);
        foreach (var a in c.Addons) ReuseAddon(p, a, c.Role?.Lifespan ?? Match);
        if (c.Role != null)
        {
            Abilities.OnAssigned(c.Role); // アドオンが足した能力のボタン
            Shown(p, c.Role);
        }
        else RoleDisplay.OnAddonsOnly(p);
        Announce(p, was);
    }

    private static void DropAddedAddons(PlayerControl p, RoleRewind.Change c, bool here)
    {
        foreach (var a in AddonsOf(c.Pid).ToArray())
            if (!c.Addons.Contains(a)) DetachAddon(a);
        var abilities = c.Role.Abilities;
        for (int i = abilities.Count - 1; i >= c.Abilities; i--)
        {
            abilities[i].Button?.Drop();
            abilities.RemoveAt(i);
        }
        if (!here || !p.AmOwner) return;
        AddonsByPlayer[c.Pid] = c.Addons.Count > 0 ? new List<AddonBase>(c.Addons) : null;
        RoleDisplay.Clear();
        Shown(p, c.Role);
    }

    private static void Reuse(PlayerControl p, RoleBase role)
    {
        var kept = RoleFields.Keep(role);
        var before = role.Abilities.ToArray();
        RoleFields.ResetRest(role);
        role.Abilities.Clear();
        Enter(p, role, kept);
        // 時戻しでも戻らない能力 (時戻しそのもの) は、外れる前の回数のまま
        for (int i = 0; i < before.Length && i < role.Abilities.Count; i++)
        {
            if (!role.Abilities[i].KeepOnRewind) continue;
            role.Abilities[i].RestoreUses(before[i].UsesLeft);
            role.Abilities[i].HostLastMs = before[i].HostLastMs;
            if (before[i].Button is { } b) role.Abilities[i].Button?.RewindTo(b.Left, 0f);
        }
    }

    private static void ReuseAddon(PlayerControl p, AddonBase addon, Lifespan parent)
    {
        var kept = RoleFields.Keep(addon);
        RoleFields.ResetRest(addon);
        EnterAddon(p, addon, parent, kept);
    }

    // ホスト: その人の役職を替えて全員に配る (本編の土台の役職も合わせる)。proto = null で MRP の役職を外す
    public static void Change(PlayerControl p, RoleBase proto)
    {
        if (!p || !AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
        if (TimeRewind.Playing) return; // 時が戻る途中の出来事は、起きなかったことになる
        var vanilla = p.Data?.Role;
        RoleTypes? was = null;
        if (proto != null && vanilla && !p.Data.IsDead && vanilla.Role != proto.BaseRole)
        {
            was = vanilla.Role;
            p.RpcSetRole(proto.BaseRole, true);
        }
        int idx = proto == null ? -1 : Options.Registry.Roles.IndexOf(proto);
        ChangeCall.Send((p.PlayerId, idx, was));
        RoleRewind.Note(p.PlayerId, was);
        Replace(p, proto);
    }

    // ホスト: 試合の途中でその人にアドオンを 1 つ足して全員に配る (キューピッドの恋の矢など)
    public static void AddAddon(PlayerControl p, AddonBase proto)
    {
        if (!p || proto == null || !AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
        int idx = Options.Registry.Addons.IndexOf(proto);
        if (idx < 0 || TimeRewind.Playing) return;
        AddAddonCall.Send((p.PlayerId, idx));
        Attach(p.PlayerId, idx);
    }

    private static readonly RemoteCall<(byte pid, int addon)> AddAddonCall = new("RoleState.AddAddon", Route.HostToAll,
        (w, m) => { w.Write(m.pid); w.WritePacked(m.addon); }, r => (r.ReadByte(), r.ReadPackedInt32()),
        (_, m) => Attach(m.pid, m.addon));

    private static void Attach(byte pid, int idx)
    {
        RoleRewind.Note(pid, null);
        var p = GameData.Instance ? GameData.Instance.GetPlayerById(pid)?.Object : null;
        if (!p || idx < 0 || idx >= Options.Registry.Addons.Count) return;
        AttachAddons(p, new[] { Options.Registry.Addons[idx] }, ByPlayer[pid]?.Lifespan ?? Match);
        Plugin.Logger.LogInfo($"addon added: {pid} +{Options.Registry.Addons[idx].Id}");
    }

    public static AddonBase AddonProto<T>() where T : AddonBase => Options.Registry.Addons.Find(a => a is T);

    // 役職のクラスから設定画面の見本 (Registry の物) を引く
    public static RoleBase Proto<T>() where T : RoleBase => Options.Registry.Roles.Find(r => r is T);

    // was = 替わる前の本編の役職 + 1 (0 = 本編の役職は替えていない)。受け手には本編の役職の RPC が先に届くので、ホストが控えて配る
    private static readonly RemoteCall<(byte pid, int role, RoleTypes? was)> ChangeCall = new("RoleState.Change", Route.HostToAll,
        (w, m) => { w.Write(m.pid); w.WritePacked(m.role); w.WritePacked(m.was is { } b ? (int)b + 1 : 0); },
        r => (r.ReadByte(), r.ReadPackedInt32(), r.ReadPackedInt32() is var b && b > 0 ? (RoleTypes?)(b - 1) : null),
        (_, m) =>
        {
            RoleRewind.Note(m.pid, m.was);
            var p = GameData.Instance ? GameData.Instance.GetPlayerById(m.pid)?.Object : null;
            var proto = m.role >= 0 && m.role < Options.Registry.Roles.Count ? Options.Registry.Roles[m.role] : null;
            // 試合中にホストが出したダミーは、体が動き出すまで客の一覧に無い (役職の方が先に届く)
            if (!p) { if (proto != null) RoleAssigner.Later(new Pick { PlayerId = m.pid, RoleIndex = m.role }); return; }
            Replace(p, proto);
        });

    // 役職が無い人 (本編の役職のまま) にアドオンだけ付ける。寿命は試合の寿命の子
    internal static void AssignAddonsOnly(PlayerControl p, IReadOnlyList<AddonBase> addonProtos)
    {
        AttachAddons(p, addonProtos, Match);
        RoleDisplay.OnAddonsOnly(p);
    }

    private static void AttachAddons(PlayerControl p, IReadOnlyList<AddonBase> addonProtos, Lifespan parent)
    {
        if (addonProtos == null) return;
        foreach (var ap in addonProtos)
        {
            var addon = (AddonBase)Activator.CreateInstance(ap.GetType());
            addon.Chance = ap.Chance;
            addon.Count = ap.Count;
            addon.OnCrew = ap.OnCrew;
            addon.OnMadmate = ap.OnMadmate;
            addon.OnImpostor = ap.OnImpostor;
            addon.OnNeutral = ap.OnNeutral;
            EnterAddon(p, addon, parent, null);
        }
        // アドオンが役職に足した能力のボタンを作る (作ってある物はそのまま)
        var owner = ByPlayer[p.PlayerId];
        if (owner != null) Abilities.OnAssigned(owner);
    }

    private static void EnterAddon(PlayerControl p, AddonBase addon, Lifespan parent, object[] kept)
    {
        addon.Player = p;
        addon.PlayerId = p.PlayerId;
        if (addon.NeedsMrpEnd) AnyNeutral = true;
        (AddonsByPlayer[p.PlayerId] ??= new List<AddonBase>()).Add(addon);
        ActiveAddons.Add(addon);
        addon.Lifespan = parent.Child();
        EventBinder.Bind(addon);
        try { addon.OnAssigned(); }
        catch (Exception e) { Plugin.Logger.LogError($"{addon.Id}.OnAssigned: {e}"); }
        if (kept != null) Reattached(addon, kept);
        RoleFrame.OnAssigned(addon);
    }

    internal static void Clear(bool gameEnded)
    {
        RoleRewind.Reset();
        if (gameEnded && Active.Count > 0) Events<GameEndEvent>.Run(new GameEndEvent { Result = GameEnd.Last });
        foreach (var r in Active) ByPlayer[r.PlayerId] = null;
        foreach (var a in ActiveAddons) AddonsByPlayer[a.PlayerId] = null;
        Active.Clear();
        ActiveAddons.Clear();
        MeetingEndWatch.Reset();
        // 役職の寿命 (購読・作った物) は試合の寿命ごと切る
        _match?.Release();
        _match = null;
        Local = null;
        KillAbility.Clear();
        Abilities.Clear();
        RoleFrame.Clear();
        AnyNeutral = false;
        Rules.TeamCount.Clear();
        RoleDisplay.Clear();
        Dev.DevGod.Clear();
        RoleAssigner.DropWaiting();
    }
}

[Settings(Tab.General, "RoleSettings.Title", order: -100)]
public static class RoleSettings
{
    public static readonly BoolOpt Enabled = new("RoleSettings.Enabled", true);
    public static readonly BoolOpt GhostsSeeRoles = new("RoleSettings.GhostsSeeRoles", true);
    public static readonly BoolOpt ImpostorsSeeRoles = new("RoleSettings.ImpostorsSeeRoles", true);

    // 幽霊の自分に他の人の役職を見せるか (ホストが許していて、自分の端末でも切っていない時)
    // 囚われの人 (後で生きて戻る) には見せない
    public static bool GhostSees => GhostsSeeRoles && Menu.ClientOptions.GhostSeeRoles.Value && !Captive.LocalHeld;
}

// 配り方。行は本編の「ゲーム設定」タブに並べる (GameTabRows)。
// 素のクルーとインポスターも役職の 1 つなので、役職の付く人の数は出現率と人数で決まる (VanillaCrewmate / VanillaImpostor)。
// 第三陣営の数は第三陣営の設定 (NeutralKillSettings)・インポスターの数は ImpostorRange と本編の設定にある
[Settings(Tab.General, "AssignSettings.Title", order: -97)]
public static class AssignSettings
{
    public static readonly IntOpt MaxAddonsPerPlayer = new("AssignSettings.MaxAddonsPerPlayer", 1, 0, 3) { OffTab = true };

    // 出現率の抽選で役職が付かなかった人の扱い。「埋める」は出現率を重みにして、人数の残っている役職から配る
    // (出現率を低くしても、役職を入れた分だけ誰かに付く)。第三陣営を埋めに使うとクルーが減りすぎるので既定は同じ陣営だけ
    public static readonly ChoiceOpt Fill = new("AssignSettings.Fill", 1,
        new Text("AssignSettings.KeepVanilla"),
        new Text("AssignSettings.FillFromSameTeamRoles"),
        new Text("AssignSettings.FillNeutralsIncluded")) { OffTab = true };

    // 前の試合で外れた人ほどインポスター・第三陣営・役職に当たりやすくする (AssignHistory)
    public static readonly BoolOpt Fairness = new("AssignSettings.Fairness", true) { OffTab = true };
}

// 配る前の名簿の 1 人 (本編が決めた陣営と土台の役職)
public struct Slot
{
    public byte PlayerId;
    public bool Impostor;
    public RoleTypes BaseRole;
    public int Key; // 公平化の履歴の鍵 (ClientId・ダミーは -1)
}

// 配布案の 1 人分 (役職の番号 = Registry.Roles の添字・アドオンの番号 = Registry.Addons の添字)
public sealed class Pick
{
    public byte PlayerId;
    public int RoleIndex;
    public bool Madden; // マッドメイトとして配る (RoleBase.CanBeMadmate の役職だけ)
    public readonly List<int> Addons = new();
}

// 配り方そのもの。名簿と設定と乱数だけから配布案を決める (本編の物を読まないので、人数や回数を変えて何度でも回せる = ブリッジ assignsim)
public static class AssignPlan
{
    // 配り方の内訳 (確かめ用)
    public sealed class PlanStats
    {
        public int LimitSkips, ConflictSkips, NoSlotSkips, Reserved, FillPicks, NeutralTopUps;
    }

    // reserved = 固定指定 (PlayerId → 役職の番号)。枠の数・上限より先に付ける。
    // history があれば、役職を付ける人を公平化の重みで選ぶ (無ければ混ぜた名簿の先頭から = 一様)
    public static List<Pick> Decide(IReadOnlyList<Slot> roster, Random rng, IReadOnlyDictionary<byte, int> reserved = null, PlanStats stats = null, AssignHistory history = null)
    {
        // 出現率 100% の枠を先に、残りは抽選で通った枠を混ぜてから並べる
        var sure = new List<int>();
        var lucky = new List<int>();
        for (int i = 0; i < Registry.Roles.Count; i++)
        {
            var r = Registry.Roles[i];
            int chance = r.Chance;
            if (chance <= 0 || !Usable(r)) continue;
            for (int k = 0; k < r.Count.Value; k++)
            {
                if (chance >= 100) sure.Add(i);
                else if (rng.Next(100) < chance) lucky.Add(i);
            }
        }
        // マッドメイトとして配る分 (番号 + 役職の数 で表す)
        int madBase = Registry.Roles.Count;
        if (Crew.Madmate.MaddenRoles && RoleSettings.Enabled)
            for (int i = 0; i < Registry.Roles.Count; i++)
            {
                var r = Registry.Roles[i];
                if (r.MadChance == null || !r.CanBeMadmate || !Usable(r)) continue;
                int chance = r.MadChance;
                if (chance <= 0) continue;
                for (int k = 0; k < r.MadCount.Value; k++)
                {
                    if (chance >= 100) sure.Add(madBase + i);
                    else if (rng.Next(100) < chance) lucky.Add(madBase + i);
                }
            }
        Shuffle(sure, rng);
        Shuffle(lucky, rng);
        Groups.Clear();

        var free = new List<Slot>(roster);
        Shuffle(free, rng);

        var plan = new List<Pick>();
        var chosen = new List<RoleBase>();
        var taken = new int[Registry.Roles.Count];
        int neutrals = 0, killers = 0, crews = 0, mads = 0;
        // クルーの役職 (素のクルーを除く) とマッドメイトの最少〜最多 (陣営の人数の組)
        int maxCrew = TeamCounts.CrewMax.Value, minCrew = Math.Min(TeamCounts.CrewMin.Value, maxCrew);
        int maxMad = TeamCounts.MadMax.Value, minMad = Math.Min(TeamCounts.MadMin.Value, maxMad);
        bool IsMad(RoleBase role, bool madden) => madden || role.Team == Team.Madmate;
        bool IsCrewRole(int roleIndex, bool madden) => !madden && Registry.Roles[roleIndex].Team == Team.Crew && !AssignHistory.IsPlain(roleIndex);
        // 陣営ごとの最少〜最多は https://github.com/Gurge44/EndlessHostRoles Modules/CustomRoleSelector.cs に倣う (GPL-3.0)。
        // 第三陣営の最少〜最多と、そのうちキル役の最多 (0 = 出さない)。人数の帯 (TeamSizes) があればその人数の帯
        // (ロビーでは帯の値がゲーム設定の行へ写っているので同じ値。人数を変えて回す時も帯どおりになるように)、無ければゲーム設定の値
        int minNeutral, maxNeutral, maxKillers;
        if (TeamSizes.For(roster.Count) is { } band)
        {
            minNeutral = band.MinNeutrals;
            maxNeutral = band.MaxNeutrals;
            maxKillers = band.MaxNeutralKillers;
        }
        else
        {
            maxNeutral = NeutralKillSettings.MaxNeutrals.Value;
            maxKillers = Math.Min(NeutralKillSettings.MaxKillers.Value, maxNeutral);
            minNeutral = Math.Min(NeutralKillSettings.MinNeutrals.Value, maxNeutral);
        }
        void Take(int slotIndex, int roleIndex, bool madden = false)
        {
            var role = Registry.Roles[roleIndex];
            plan.Add(new Pick { PlayerId = free[slotIndex].PlayerId, RoleIndex = roleIndex, Madden = madden });
            free.RemoveAt(slotIndex);
            chosen.Add(role);
            taken[roleIndex]++;
            if (role.Team == Team.Neutral)
            {
                neutrals++;
                if (role.IsKiller) killers++;
            }
            if (IsMad(role, madden)) mads++;
            else if (IsCrewRole(roleIndex, madden)) crews++;
        }

        bool OverLimit(RoleBase role, bool madden = false)
        {
            bool neutral = role.Team == Team.Neutral;
            return (neutral && neutrals >= maxNeutral)
                || (neutral && role.IsKiller && killers >= maxKillers)
                || (IsMad(role, madden) && mads >= maxMad)
                || (IsCrewRole(role.Order, madden) && crews >= maxCrew);
        }

        // 第三陣営の最少に足りない分を付けられる役職 (出現率 > 0・人数が残っている・上限と同時に出ない組に掛からない)
        List<int> NeutralPool()
        {
            var pool = new List<int>();
            for (int i = 0; i < Registry.Roles.Count; i++)
            {
                var r = Registry.Roles[i];
                if (r.Team != Team.Neutral || r.Chance <= 0 || taken[i] >= r.Count.Value || !Usable(r)) continue;
                if (OverLimit(r) || Conflicts(r, chosen)) continue;
                pool.Add(i);
            }
            return pool;
        }

        // 第三陣営の最少のために空けておくクルーの席の数 (付けられる第三陣営の役職の残りの数まで)
        int Reserve()
        {
            int need = minNeutral - neutrals;
            if (need <= 0) return 0;
            int room = 0;
            foreach (int i in NeutralPool()) room += Registry.Roles[i].Count.Value - taken[i];
            return Math.Min(need, room);
        }

        int CrewSeats() => free.Count(f => !f.Impostor);

        // 本編の役職がちょうど土台の役職と同じ人を優先し、いなければ同じ陣営の誰か
        int SlotFor(int roleIndex)
        {
            var role = Registry.Roles[roleIndex];
            bool exact = free.Exists(s => s.BaseRole == role.BaseRole);
            bool Fits(Slot s) => exact ? s.BaseRole == role.BaseRole : s.Impostor == (role.Team == Team.Impostor);
            if (history == null) return free.FindIndex(Fits);
            // 公平化: 役職は重みの大きい人へ、素のクルーとインポスターは最近役職に当たった人 (重みの小さい人) へ寄せる
            bool plain = AssignHistory.IsPlain(roleIndex);
            var kind = role.Team == Team.Neutral ? AssignHistory.Kind.Neutral : AssignHistory.Kind.Role;
            double total = 0;
            var weights = new double[free.Count];
            for (int i = 0; i < free.Count; i++)
            {
                if (!Fits(free[i])) continue;
                double w = history.Weight(free[i].Key, kind, roleIndex);
                weights[i] = plain ? 1.0 / w : w;
                total += weights[i];
            }
            if (total <= 0) return -1;
            double roll = rng.NextDouble() * total;
            int last = -1;
            for (int i = 0; i < free.Count; i++)
            {
                if (weights[i] <= 0) continue;
                last = i;
                if ((roll -= weights[i]) < 0) return i;
            }
            return last;
        }

        // 固定指定。本編で決まった陣営と合わない指定は飛ばす
        if (reserved != null)
        {
            foreach (var kv in reserved)
            {
                if (kv.Value < 0 || kv.Value >= Registry.Roles.Count) continue;
                var role = Registry.Roles[kv.Value];
                int at = free.FindIndex(s => s.PlayerId == kv.Key);
                if (at < 0) continue;
                if (free[at].Impostor != (role.Team == Team.Impostor))
                {
                    Plugin.Logger.LogWarning($"roles: reservation {kv.Key}={role.Id} skipped (team differs from the vanilla side)");
                    continue;
                }
                Take(at, kv.Value);
                if (stats != null) stats.Reserved++;
            }
        }

        foreach (int code in sure.Concat(lucky))
        {
            bool madden = code >= madBase;
            int idx = madden ? code - madBase : code;
            var role = Registry.Roles[idx];
            if (OverLimit(role, madden))
            {
                if (stats != null) stats.LimitSkips++;
                continue;
            }
            if (Conflicts(role, chosen))
            {
                if (stats != null) stats.ConflictSkips++;
                continue;
            }
            int pick = SlotFor(idx);
            if (pick < 0)
            {
                if (stats != null) stats.NoSlotSkips++;
                continue;
            }
            // クルーの役職が第三陣営の最少のための席を埋めない
            if (role.Team is Team.Crew or Team.Madmate && !free[pick].Impostor && CrewSeats() <= Reserve())
            {
                if (stats != null) stats.LimitSkips++;
                continue;
            }
            Take(pick, idx, madden);
        }

        // 一緒に出る役職: 出た役職の相手が出ていなければ、出現率に関係なく足す (人数・上限・一緒に出ない組・席は守る)。
        // 足した役職の相手も続けて見る
        for (int c = 0; c < chosen.Count; c++)
        {
            var me = chosen[c];
            if (me.Together == null) continue;
            for (int i = 0; i < Registry.Roles.Count; i++)
            {
                var other = Registry.Roles[i];
                if (taken[i] > 0 || !TogetherPair(me, other) || other.Count.Value <= 0 || !Usable(other)) continue;
                if (OverLimit(other) || Conflicts(other, chosen)) continue;
                int pick = SlotFor(i);
                if (pick < 0) continue;
                Take(pick, i);
            }
        }

        // マッドメイトとクルーの役職が最少に届かなければ、出現率を重みにその陣営の役職から足す
        // (候補の番号は AssignPlan の他と同じく、マッドメイトとして配る物は 番号 + 役職の数)
        void TopUp(Func<bool> short_, bool mad)
        {
            var skip = new HashSet<int>();
            while (short_())
            {
                var pool = new List<(int code, int weight)>();
                for (int i = 0; i < Registry.Roles.Count; i++)
                {
                    var r = Registry.Roles[i];
                    if (taken[i] >= r.Count.Value || !Usable(r) || Conflicts(r, chosen)) continue;
                    if (mad)
                    {
                        if (r.Team == Team.Madmate && r.Chance > 0 && !skip.Contains(i) && !OverLimit(r)) pool.Add((i, r.Chance));
                        if (Crew.Madmate.MaddenRoles && r.MadChance != null && r.CanBeMadmate && r.MadChance > 0
                            && taken[i] < r.MadCount.Value && !skip.Contains(madBase + i) && !OverLimit(r, true)) pool.Add((madBase + i, r.MadChance));
                    }
                    else if (IsCrewRole(i, false) && r.Chance > 0 && !skip.Contains(i) && !OverLimit(r)) pool.Add((i, r.Chance));
                }
                if (pool.Count == 0) break;
                int total = 0;
                foreach (var p in pool) total += p.weight;
                int roll = rng.Next(Math.Max(total, 1)), at = 0;
                while (at < pool.Count - 1 && (roll -= pool[at].weight) >= 0) at++;
                int code = pool[at].code;
                bool madden = code >= madBase;
                int idx = madden ? code - madBase : code;
                int pick = SlotFor(idx);
                // 第三陣営の最少のための席は空けておく
                if (pick < 0 || (!free[pick].Impostor && CrewSeats() <= Reserve())) { skip.Add(code); continue; }
                Take(pick, idx, madden);
            }
        }
        TopUp(() => mads < minMad, true);
        TopUp(() => crews < minCrew, false);

        // 第三陣営が最少に届かなければ、出現率を重みに第三陣営の役職から足す
        var noSeat = new List<int>(); // 席が無かった役職 (次の候補から外す)
        while (neutrals < minNeutral)
        {
            var pool = NeutralPool();
            pool.RemoveAll(noSeat.Contains);
            int idx = WeightedPick(pool, rng);
            if (idx < 0) break;
            int pick = SlotFor(idx);
            if (pick < 0)
            {
                noSeat.Add(idx);
                continue;
            }
            Take(pick, idx);
            if (stats != null) stats.NeutralTopUps++;
        }

        // 余った人を埋める。出現率を重みに、人数の残っている役職から 1 つずつ引く。
        // 付けられなかった役職は候補から外す (残りが全部付けられない物なら終わる)
        int fill = AssignSettings.Fill.Value;
        if (fill > 0 && free.Count > 0)
        {
            var pool = new List<int>();
            for (int i = 0; i < Registry.Roles.Count; i++)
            {
                var r = Registry.Roles[i];
                if (r.Chance <= 0 || taken[i] >= r.Count.Value || !Usable(r)) continue;
                if (fill == 1 && r.Team == Team.Neutral) continue;
                pool.Add(i);
            }
            while (free.Count > 0 && pool.Count > 0)
            {
                int total = 0;
                foreach (int i in pool) total += Registry.Roles[i].Chance.Value;
                int roll = rng.Next(total);
                int at = 0;
                while (at < pool.Count - 1 && (roll -= Registry.Roles[pool[at]].Chance.Value) >= 0) at++;
                int idx = pool[at];
                var role = Registry.Roles[idx];
                int pick = OverLimit(role) || Conflicts(role, chosen) ? -1 : SlotFor(idx);
                if (pick < 0) { pool.RemoveAt(at); continue; }
                Take(pick, idx);
                if (stats != null) stats.FillPicks++;
                if (taken[idx] >= role.Count.Value) pool.RemoveAt(at);
            }
        }

        if (RoleSettings.Enabled) AssignAddons(roster, plan, rng);
        return plan;
    }

    // 配り方で配ってよい役職。幽霊になってから付く役職は本編が配る。MRP の役職を切った時は本編の役職だけ
    private static bool Usable(RoleBase r) => !r.AssignedOnDeath && !r.MadeByOthers && (r.IsVanilla || RoleSettings.Enabled) && r.AllowedOnMap();

    // 同時に出ない組 (どちらの側に書いてあっても)。特別枠は同じ二つ名から 1 人まで (航路守と旅団の対は出てよい)
    private static bool Conflicts(RoleBase role, List<RoleBase> chosen)
    {
        foreach (var c in chosen)
            if (FixedPair(role, c) || PickedPair(role, c) || (role.Epithet != Epithet.None && c.Epithet == role.Epithet)) return true;
        return false;
    }

    // 役職の作り (NotWith) で決まった組
    internal static bool FixedPair(RoleBase a, RoleBase b)
    {
        var x = a.NotWith;
        if (x != null && Array.IndexOf(x, b.GetType()) >= 0) return true;
        var y = b.NotWith;
        return y != null && Array.IndexOf(y, a.GetType()) >= 0;
    }

    // 設定で選んだ組 (自分自身は選べない。保存ファイルを手で書いて入っても、同じ役職の 2 人目を止めない)
    internal static bool PickedPair(RoleBase a, RoleBase b) =>
        a != b && ((a.Excluded != null && a.Excluded.Has(b.Order)) || (b.Excluded != null && b.Excluded.Has(a.Order)));

    // 設定で選んだ「一緒に出る」組 (どちらの側に書いてあっても)
    internal static bool TogetherPair(RoleBase a, RoleBase b) =>
        a != b && ((a.Together != null && a.Together.Has(b.Order)) || (b.Together != null && b.Together.Has(a.Order)));

    // アドオン。役職と同じく出現率と人数で枠を作り、付けられる人の中から無作為に 1 人へ
    private static void AssignAddons(IReadOnlyList<Slot> roster, List<Pick> plan, Random rng)
    {
        int maxPer = AssignSettings.MaxAddonsPerPlayer.Value;
        if (maxPer <= 0 || Registry.Addons.Count == 0) return;
        var sure = new List<int>();
        var lucky = new List<int>();
        for (int i = 0; i < Registry.Addons.Count; i++)
        {
            var a = Registry.Addons[i];
            int chance = a.Chance;
            if (chance <= 0 || a.Ghost || a.MadeByOthers) continue;
            for (int k = 0; k < a.Count.Value; k++)
            {
                if (chance >= 100) sure.Add(i);
                else if (rng.Next(100) < chance) lucky.Add(i);
            }
        }
        Shuffle(sure, rng);
        Shuffle(lucky, rng);

        var picks = new Dictionary<byte, Pick>();
        foreach (var p in plan) picks[p.PlayerId] = p;
        var candidates = new List<int>();
        foreach (int ai in sure.Concat(lucky))
        {
            var addon = Registry.Addons[ai];
            candidates.Clear();
            for (int i = 0; i < roster.Count; i++)
            {
                var slot = roster[i];
                picks.TryGetValue(slot.PlayerId, out var pick);
                if (pick != null && (pick.Addons.Count >= maxPer || pick.Addons.Contains(ai))) continue;
                RoleBase role = pick != null && pick.RoleIndex >= 0 ? Registry.Roles[pick.RoleIndex] : null;
                var team = role != null ? (pick.Madden ? Team.Madmate : role.Team) : slot.Impostor ? Team.Impostor : Team.Crew;
                if (addon.CanAttach(team, role)) candidates.Add(i);
            }
            int size = Math.Max(addon.GroupSize, 1);
            if (candidates.Count < size) continue;
            var group = new byte[size];
            for (int g = 0; g < size; g++)
            {
                int at = rng.Next(candidates.Count);
                var target = roster[candidates[at]];
                candidates.RemoveAt(at);
                group[g] = target.PlayerId;
                if (!picks.TryGetValue(target.PlayerId, out var tp))
                {
                    // 役職の無い人 (本編のまま) にはアドオンだけの Pick を作る
                    tp = new Pick { PlayerId = target.PlayerId, RoleIndex = -1 };
                    picks[target.PlayerId] = tp;
                    plan.Add(tp);
                }
                tp.Addons.Add(ai);
            }
            if (size > 1) Groups.Add(group);
        }
    }

    // 最後に決めた配布案で、何人 1 組のアドオン (ラバーズなど) が付いた組 (ホストが AddonGroups で全員へ配る)
    public static readonly List<byte[]> Groups = new();

    // 公平化: インポスターを重みで選び直す (人数は本編が決めた数のまま)。固定指定の人は今の陣営のまま数に入れる。
    // 陣営を替えるべき人の添字を返す (名簿は書き換えない)
    public static List<int> ChooseImpostors(IReadOnlyList<Slot> roster, Random rng, AssignHistory history, IReadOnlyDictionary<byte, int> reserved = null)
    {
        int seats = 0;
        var open = new List<int>();
        for (int i = 0; i < roster.Count; i++)
        {
            bool fixedTeam = reserved != null && reserved.ContainsKey(roster[i].PlayerId);
            if (roster[i].Impostor && !fixedTeam) seats++;
            if (!fixedTeam) open.Add(i);
        }
        var want = new bool[roster.Count];
        while (seats > 0 && open.Count > 0)
        {
            double total = 0;
            foreach (int i in open) total += history.Weight(roster[i].Key, AssignHistory.Kind.Impostor);
            double roll = rng.NextDouble() * total;
            int at = 0;
            while (at < open.Count - 1 && (roll -= history.Weight(roster[open[at]].Key, AssignHistory.Kind.Impostor)) >= 0) at++;
            want[open[at]] = true;
            open.RemoveAt(at);
            seats--;
        }
        var flip = new List<int>();
        for (int i = 0; i < roster.Count; i++)
        {
            if (reserved != null && reserved.ContainsKey(roster[i].PlayerId)) continue;
            if (want[i] != roster[i].Impostor) flip.Add(i);
        }
        return flip;
    }

    // 出現率を重みに 1 つ引く (空なら -1)
    private static int WeightedPick(List<int> pool, Random rng)
    {
        if (pool.Count == 0) return -1;
        int total = 0;
        foreach (int i in pool) total += Registry.Roles[i].Chance.Value;
        int roll = rng.Next(total);
        int at = 0;
        while (at < pool.Count - 1 && (roll -= Registry.Roles[pool[at]].Chance.Value) >= 0) at++;
        return pool[at];
    }

    private static void Shuffle<T>(List<T> l, Random rng)
    {
        for (int i = l.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (l[i], l[j]) = (l[j], l[i]);
        }
    }

    // 確かめ用: 名簿を作って何度も配り、役職ごとに付いた回数を数える。
    // 同じ顔ぶれで続けて遊んだことにして、人ごとの当たりの偏りも数える (公平化が ON なら履歴を引き継ぐ・OFF ならインポスターは一様に選ぶ)
    public static string Simulate(int players, int impostors, int runs, int seed, IReadOnlyDictionary<byte, int> reserved = null)
        => Describe(Run(players, impostors, impostors, runs, seed, reserved));

    // 試走の集計。RoleRuns = その役職が 1 人以上出た試合の数・RoleHits = 付いた人数の合計
    public sealed class SimResult
    {
        public int Players, MinImpostors, MaxImpostors, Runs, Seed;
        public int[] RoleHits, RoleRuns, AddonHits;
        public int WithRole, WithAddon, Doubled, NeutralMin, NeutralMax;
        public PlanStats Stats;
        public bool Fair;
        public int[] ImpHits, NeuHits, SpecHits, DryMax;
        public List<Pick> Example;     // 最後の 1 回の配役
        public bool[] ExampleImpostor; // その回の陣営 (人の番号順)
    }

    // インポスターの数は試合ごとに minImpostors〜maxImpostors から引き、impostorCap で切る (本番の数え始めと本編の人数の上限と同じ)
    public static SimResult Run(int players, int minImpostors, int maxImpostors, int runs, int seed, IReadOnlyDictionary<byte, int> reserved = null,
        int impostorCap = int.MaxValue)
    {
        var roster = new List<Slot>();
        for (int i = 0; i < players; i++)
            roster.Add(new Slot { PlayerId = (byte)i, Key = i });
        var rng = new Random(seed);
        var history = AssignSettings.Fairness ? new AssignHistory() : null;
        var roleHits = new int[Registry.Roles.Count];
        var roleRuns = new int[Registry.Roles.Count];
        var seen = new bool[Registry.Roles.Count];
        List<Pick> plan = null;
        var addonHits = new int[Registry.Addons.Count];
        int withRole = 0, withAddon = 0, doubled = 0, neutralMax = 0, neutralMin = int.MaxValue;
        var stats = new PlanStats();
        // 人ごとの インポスター / 第三陣営 / 役職 の回数と、役職の付かない試合が続いた最長
        var impHits = new int[players];
        var neuHits = new int[players];
        var specHits = new int[players];
        var dry = new int[players];
        var dryMax = new int[players];
        var order = Enumerable.Range(0, players).ToList();
        for (int n = 0; n < runs; n++)
        {
            // 本編のインポスター選び (一様) の代わりに陣営を振り直してから配る
            int impostors = Math.Min(impostorCap, minImpostors == maxImpostors ? minImpostors : rng.Next(minImpostors, maxImpostors + 1));
            Shuffle(order, rng);
            for (int k = 0; k < players; k++) SetSide(roster, order[k], k < impostors);
            // 固定指定の人は役職の陣営へ寄せる (本番の MatchReservedTeams と同じく、予約の無い反対側の人と入れ替える)
            if (reserved != null)
            {
                foreach (var kv in reserved)
                {
                    if (kv.Key >= players || kv.Value < 0 || kv.Value >= Registry.Roles.Count) continue;
                    bool want = Registry.Roles[kv.Value].Team == Team.Impostor;
                    if (roster[kv.Key].Impostor == want) continue;
                    int partner = roster.FindIndex(s => s.Impostor == want && !reserved.ContainsKey(s.PlayerId));
                    if (partner >= 0) SetSide(roster, partner, !want);
                    SetSide(roster, kv.Key, want);
                }
            }
            if (history != null)
                foreach (int i in ChooseImpostors(roster, rng, history, reserved)) SetSide(roster, i, !roster[i].Impostor);
            plan = Decide(roster, rng, reserved, stats, history);
            history?.Record(roster, plan);
            int neutrals = 0;
            Array.Clear(seen, 0, seen.Length);
            var special = new bool[players];
            foreach (var p in plan)
            {
                if (p.RoleIndex >= 0)
                {
                    withRole++;
                    roleHits[p.RoleIndex]++;
                    if (!seen[p.RoleIndex]) { seen[p.RoleIndex] = true; roleRuns[p.RoleIndex]++; }
                    if (Registry.Roles[p.RoleIndex].Team == Team.Neutral) { neutrals++; neuHits[p.PlayerId]++; }
                }
                if (!AssignHistory.IsPlain(p.RoleIndex)) special[p.PlayerId] = true;
                withAddon += p.Addons.Count;
                if (p.Addons.Count != p.Addons.Distinct().Count()) doubled++;
                foreach (int a in p.Addons) addonHits[a]++;
            }
            for (int i = 0; i < players; i++)
            {
                if (roster[i].Impostor) impHits[i]++;
                if (special[i]) { specHits[i]++; dry[i] = 0; }
                else dryMax[i] = Math.Max(dryMax[i], ++dry[i]);
            }
            neutralMax = Math.Max(neutralMax, neutrals);
            neutralMin = Math.Min(neutralMin, neutrals);
        }
        var example = new bool[players];
        for (int i = 0; i < players; i++) example[i] = roster[i].Impostor;
        return new SimResult
        {
            Players = players, MinImpostors = minImpostors, MaxImpostors = maxImpostors, Runs = runs, Seed = seed,
            RoleHits = roleHits, RoleRuns = roleRuns, AddonHits = addonHits,
            WithRole = withRole, WithAddon = withAddon, Doubled = doubled, NeutralMin = neutralMin, NeutralMax = neutralMax,
            Stats = stats, Fair = history != null, ImpHits = impHits, NeuHits = neuHits, SpecHits = specHits, DryMax = dryMax,
            Example = plan, ExampleImpostor = example,
        };
    }

    private static string Describe(SimResult r)
    {
        int runs = r.Runs;
        var stats = r.Stats;
        string imps = r.MinImpostors == r.MaxImpostors ? r.MinImpostors.ToString() : $"{r.MinImpostors}..{r.MaxImpostors}";
        var sb = new System.Text.StringBuilder();
        sb.Append($"players={r.Players} impostors={imps} runs={runs} seed={r.Seed} roles/run={(double)r.WithRole / runs:0.00} addons/run={(double)r.WithAddon / runs:0.00}");
        sb.Append($"\nlimitSkips/run={(double)stats.LimitSkips / runs:0.00} conflictSkips/run={(double)stats.ConflictSkips / runs:0.00} noSlotSkips/run={(double)stats.NoSlotSkips / runs:0.00} reserved/run={(double)stats.Reserved / runs:0.00} fill/run={(double)stats.FillPicks / runs:0.00} neutralTopUps/run={(double)stats.NeutralTopUps / runs:0.00} neutrals={r.NeutralMin}..{r.NeutralMax} band={(TeamSizes.For(r.Players) is { } b ? b.Players.ToString() : "-")} duplicateAddonRuns={r.Doubled}");
        for (int i = 0; i < r.RoleHits.Length; i++)
            if (r.RoleHits[i] > 0) sb.Append($"\n{Registry.Roles[i].Id} {r.RoleHits[i]} ({100.0 * r.RoleHits[i] / runs:0.#}%/run)");
        for (int i = 0; i < r.AddonHits.Length; i++)
            if (r.AddonHits[i] > 0) sb.Append($"\n+{Registry.Addons[i].Id} {r.AddonHits[i]} ({100.0 * r.AddonHits[i] / runs:0.#}%/run)");
        sb.Append($"\nfairness={(r.Fair ? "on" : "off")} perPlayer impostor={Spread(r.ImpHits)} neutral={Spread(r.NeuHits)} role={Spread(r.SpecHits)} longestNoRole={r.DryMax.Min()}..{r.DryMax.Max()} avg={r.DryMax.Average():0.0}");
        return sb.ToString();
    }

    internal static void SetSide(List<Slot> roster, int at, bool impostor)
    {
        var s = roster[at];
        s.Impostor = impostor;
        s.BaseRole = impostor ? RoleTypes.Impostor : RoleTypes.Crewmate;
        roster[at] = s;
    }

    // 人ごとの回数の 最少..最多 と標準偏差
    private static string Spread(int[] v)
    {
        double avg = v.Average();
        double sd = Math.Sqrt(v.Average(x => (x - avg) * (x - avg)));
        return $"{v.Min()}..{v.Max()} sd={sd:0.0}";
    }
}

// ホストが役職を決めて全員に配る。本編が陣営 (クルー / インポスター) を決めた直後に、
// 同じ陣営の人の中から出現率と人数に従って選ぶ。陣営の人数は変えない。
internal static class RoleAssigner
{
    private static readonly System.Random Rng = new();

    // ロビーでホストが決めた固定指定 (PlayerId → 役職の番号)。次の試合の配布で使い切り、ロビーに戻ったら消す
    internal static readonly Dictionary<byte, int> Reserved = new();

    public static void AssignAndSend()
    {
        OptionSync.RestoreOwn();
        Dev.BotPlay.Reserve();
        // 本編の役職も MRP が配る (MRP の役職を切っていても本編の役職は配る)
        int seed = Rng.Next();
        var rng = new Random(seed);
        var vanilla = Roster();
        var roster = new List<Slot>(vanilla);
        // サドンデス: 全員クルーの側にして、いつもどおり役職を配る (キルは KillAbility が全員に持たせる)
        bool sudden = Rules.SuddenDeath.Active;
        if (sudden) Rules.SuddenDeath.AllCrew(roster, Reserved);
        else MatchReservedTeams(roster);
        // 切った間の古い履歴を入れ直した時に持ち出さない
        if (!AssignSettings.Fairness) _history = null;
        var history = AssignSettings.Fairness ? CurrentHistory() : null;
        if (history != null && !sudden)
        {
            Plugin.Logger.LogInfo($"roles: fairness weights (pid:imp/neutral/role){history.Describe(roster)}");
            foreach (int i in AssignPlan.ChooseImpostors(roster, rng, history, Reserved)) AssignPlan.SetSide(roster, i, !roster[i].Impostor);
        }
        SendTeamChanges(vanilla, roster);
        var plan = AssignPlan.Decide(roster, rng, Reserved, null, history);
        if (sudden) Rules.SuddenDeath.FillRoles(roster, plan);
        history?.Record(roster, plan);
        Plugin.Logger.LogInfo($"roles: seed {seed}");
        Reserved.Clear();

        // 役職の処理が設定値を読むので、配る前に揃える (1 通にまとめて順番どおり届ける)
        using (Remote.Batch())
        {
            OptionSync.SendAll();
            Send(plan);
            AddonGroups.HostSend(AssignPlan.Groups);
        }
    }

    // 公平化の履歴は同じ部屋の同じホストの間だけ持つ (部屋かホストが替われば最初から)
    private static AssignHistory _history;
    private static int _historyGame;

    public static void OnHostChanged() => _history = null;

    private static AssignHistory CurrentHistory()
    {
        int game = AmongUsClient.Instance ? AmongUsClient.Instance.GameId : 0;
        if (_history == null || _historyGame != game)
        {
            _history = new AssignHistory();
            _historyGame = game;
        }
        return _history;
    }

    private static List<Slot> Roster()
    {
        var list = new List<Slot>();
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || p.notRealPlayer || p.Data == null || p.Data.Disconnected || !p.Data.Role) continue;
            if (Spectate.IsChosen(p.PlayerId)) continue; // 観戦の人には役職を配らない
            list.Add(new Slot { PlayerId = p.PlayerId, Impostor = RoleManager.IsImpostorRole(p.Data.Role.Role), BaseRole = p.Data.Role.Role, Key = p.isDummy ? -1 : p.Data.ClientId });
        }
        return list;
    }

    // 予約した役職と本編が決めた陣営が違う人は、予約の無い反対側の人と陣営を入れ替える (始まりの場面から予約どおりにする)。
    // 入れ替える相手がいなければその人の陣営だけ変える
    private static void MatchReservedTeams(List<Slot> roster)
    {
        if (Reserved.Count == 0) return;
        var rng = new Random();
        var alone = new List<int>(); // 相手なしで陣営だけ変えた人
        for (int i = 0; i < roster.Count; i++)
        {
            if (!Reserved.TryGetValue(roster[i].PlayerId, out int idx) || idx < 0 || idx >= Registry.Roles.Count) continue;
            bool impostor = Registry.Roles[idx].Team == Team.Impostor;
            if (roster[i].Impostor == impostor) continue;
            var partners = new List<int>();
            for (int k = 0; k < roster.Count; k++)
                if (roster[k].Impostor == impostor && !Reserved.ContainsKey(roster[k].PlayerId)) partners.Add(k);
            if (partners.Count > 0) AssignPlan.SetSide(roster, partners[rng.Next(partners.Count)], !impostor);
            else alone.Add(i);
            AssignPlan.SetSide(roster, i, impostor);
            Plugin.Logger.LogInfo($"roles: reservation {roster[i].PlayerId}={Registry.Roles[idx].Id} moved team ({(partners.Count > 0 ? "swapped" : "no partner")})");
        }
        UndoMovesThatEndAtStart(roster, alone);
    }

    // 相手なしの移動でインポスターが 0 人か残りの人数以上になると、本編の人数の判定で始まった瞬間に試合が終わる。
    // 人数での勝ちが効く時だけ、そうならなくなるまで移動を戻す (ボットの予約から)。戻した人の予約は配る時に陣営が合わず飛ばされる。
    private static void UndoMovesThatEndAtStart(List<Slot> roster, List<int> alone)
    {
        if (alone.Count == 0 || roster.Count < 2 || GameEnd.Held || Rules.GameRules.NoCountWin) return;
        alone.Sort((a, b) => (roster[a].Key == -1 ? 0 : 1).CompareTo(roster[b].Key == -1 ? 0 : 1));
        while (true)
        {
            int imps = 0;
            foreach (var s in roster) if (s.Impostor) imps++;
            bool tooMany = imps >= roster.Count - imps, none = imps == 0;
            if (!tooMany && !none) return;
            // 多すぎればインポスターへ移した人を、0 人ならクルーへ移した人を戻す
            int at = alone.FindIndex(k => roster[k].Impostor == tooMany);
            if (at < 0) return;
            int back = alone[at];
            alone.RemoveAt(at);
            AssignPlan.SetSide(roster, back, !roster[back].Impostor);
            Plugin.Logger.LogInfo($"roles: reservation {roster[back].PlayerId} moved back (the game would end at start)");
        }
    }

    // 本編が決めた陣営から最終的に変わった人だけに 1 回ずつ本編の役職を送る (予約合わせと公平化で同じ人を 2 回動かしても 1 本)。
    // 陣営が元に戻った人は本編の役職のまま
    private static void SendTeamChanges(List<Slot> vanilla, List<Slot> roster)
    {
        for (int i = 0; i < roster.Count; i++)
        {
            if (roster[i].Impostor == vanilla[i].Impostor)
            {
                roster[i] = vanilla[i];
                continue;
            }
            var p = Player(roster[i].PlayerId);
            Plugin.Logger.LogInfo($"roles: team change {roster[i].PlayerId} {(vanilla[i].Impostor ? "imp->crew" : "crew->imp")}");
            if (p) p.RpcSetRole(roster[i].BaseRole, true);
        }
    }

    // 大人数の部屋では 1 通の上限を超えるので分けて送り、受け手は同じ番号 (Serial) の分が全員揃ってから付ける
    private const int AssignBytes = 900;
    private static byte _assignSerial;
    private static (int, int, byte) _rxKey; // 部屋・送ったホスト・番号
    private static readonly List<Pick> RxPlan = new();

    private static readonly RemoteCall<(byte Serial, byte Total, List<Pick> Part)> Assign = new("Roles.Assign", Route.HostToAll,
        (w, m) =>
        {
            w.Write(m.Serial);
            w.Write(m.Total);
            w.Write((byte)m.Part.Count);
            foreach (var p in m.Part)
            {
                w.Write(p.PlayerId);
                w.WritePacked(p.RoleIndex + 1);
                w.Write(p.Madden);
                w.Write((byte)p.Addons.Count);
                foreach (int a in p.Addons) w.WritePacked(a);
            }
        },
        r =>
        {
            byte serial = r.ReadByte(), total = r.ReadByte();
            int n = r.ReadByte();
            var plan = new List<Pick>(n);
            for (int i = 0; i < n; i++)
            {
                var p = new Pick { PlayerId = r.ReadByte(), RoleIndex = r.ReadPackedInt32() - 1, Madden = r.ReadBoolean() };
                int na = r.ReadByte();
                for (int k = 0; k < na; k++)
                {
                    int a = r.ReadPackedInt32();
                    if (a >= 0 && a < Registry.Addons.Count) p.Addons.Add(a);
                }
                if (p.RoleIndex < -1 || p.RoleIndex >= Registry.Roles.Count) p.RoleIndex = Unknown;
                plan.Add(p);
            }
            return (serial, total, plan);
        },
        (_, m) => ReceiveAssign(m.Serial, m.Total, m.Part));

    private const int Unknown = -2; // 知らない役職の番号 (揃ったかを数えるために残し、付ける前に除く)

    private static void ReceiveAssign(byte serial, byte total, List<Pick> part)
    {
        var key = (AmongUsClient.Instance.GameId, AmongUsClient.Instance.HostId, serial);
        if (_rxKey != key) { _rxKey = key; RxPlan.Clear(); }
        RxPlan.AddRange(part);
        if (RxPlan.Count < total) return;
        var plan = new List<Pick>(RxPlan);
        _rxKey = default;
        RxPlan.Clear();
        plan.RemoveAll(p => p.RoleIndex == Unknown);
        Apply(plan);
    }

    private static void SendAssign(List<Pick> plan)
    {
        byte serial = ++_assignSerial, total = (byte)plan.Count;
        var part = new List<Pick>();
        int bytes = 0;
        foreach (var p in plan)
        {
            int size = 5 + p.Addons.Count * 2; // 番号 1・役職 2 まで・マッドメイト 1・アドオンの数 1・アドオン 2 まで
            if (part.Count > 0 && bytes + size > AssignBytes)
            {
                Assign.Send((serial, total, part));
                part = new List<Pick>();
                bytes = 0;
            }
            part.Add(p);
            bytes += size;
        }
        Assign.Send((serial, total, part));
    }

    private static void Send(List<Pick> plan)
    {
        // 土台の役職を合わせる (本編の RPC は先に届く)。死んでいる人 (囚われも) には送らない:
        // 幽霊の役職は土台と必ず違って見え、本編は死んでいる人に生きた役職が付くと生き返らせる
        foreach (var p in plan)
        {
            var player = Player(p.PlayerId);
            if (p.RoleIndex < 0 || !player || player.Data == null || player.Data.IsDead) continue;
            var role = Registry.Roles[p.RoleIndex];
            if (player.Data.Role.Role != role.BaseRole) player.RpcSetRole(role.BaseRole, true);
        }
        SendAssign(plan);
        Apply(plan);
    }

    // ホスト: target に役職を付け直して全員に配る。他の人の役職とアドオンはそのまま。土台の役職も合わせる。
    // addons = その人に付けるアドオン (null なら今付いている物を残す)
    internal static void Give(PlayerControl target, RoleBase proto, IReadOnlyList<AddonBase> addons = null, bool madden = false)
    {
        // 1 人だけを替える。全員を配り直すと試合の寿命ごと切れ、囚われの記録・ラバーズの組・呪いなど試合中の状態が消える
        if (addons == null && !madden)
        {
            RoleState.Change(target, proto);
            return;
        }
        // アドオンの付け外しとマッドメイト化は配り直す (試験の命令だけ。試合中の状態は消える)
        var plan = new List<Pick>();
        foreach (var r in RoleState.All)
        {
            if (r.PlayerId == target.PlayerId || !r.Player) continue;
            var keep = new Pick { PlayerId = r.PlayerId, RoleIndex = Registry.Roles.FindIndex(x => x.Id == r.Id), Madden = r.Madden };
            foreach (var a in RoleState.AddonsOf(r.PlayerId)) keep.Addons.Add(Registry.Addons.FindIndex(x => x.Id == a.Id));
            plan.Add(keep);
        }
        // 役職の無い人のアドオンも残す
        foreach (var a in RoleState.AllAddons)
        {
            if (a.PlayerId == target.PlayerId || RoleState.Of(a.PlayerId) != null || !a.Player) continue;
            var keep = plan.Find(x => x.PlayerId == a.PlayerId);
            if (keep == null) plan.Add(keep = new Pick { PlayerId = a.PlayerId, RoleIndex = -1 });
            keep.Addons.Add(Registry.Addons.FindIndex(x => x.Id == a.Id));
        }
        var mine = new Pick { PlayerId = target.PlayerId, RoleIndex = Registry.Roles.IndexOf(proto), Madden = madden };
        if (addons != null) foreach (var a in addons) mine.Addons.Add(Registry.Addons.IndexOf(a));
        else foreach (var a in RoleState.AddonsOf(target.PlayerId)) mine.Addons.Add(Registry.Addons.FindIndex(x => x.Id == a.Id));
        plan.Add(mine);
        Send(plan);
    }

    private static PlayerControl Player(byte pid) => GameData.Instance ? GameData.Instance.GetPlayerById(pid)?.Object : null;

    private static void Apply(List<Pick> plan)
    {
        RoleState.Clear(false);
        AddonGroups.Clear();
        GameEnd.Reset();
        foreach (var p in plan)
        {
            var player = Player(p.PlayerId);
            if (!player) { Waiting.Add(p); continue; }
            AssignPick(player, p);
        }
        foreach (var p in plan) MatchLog.NoteRole(p.PlayerId); // 試合中の付け直し (始まりの配りはイントロの後に起点を取るので数えない)
        Plugin.Logger.LogInfo($"roles: {string.Join(", ", plan.Select(x => $"{x.PlayerId}={(x.RoleIndex < 0 ? "-" : (x.Madden ? "Mad" : "") + Registry.Roles[x.RoleIndex].Id)}{string.Concat(x.Addons.Select(a => "+" + Registry.Addons[a].Id))}"))}");
    }

    private static void AssignPick(PlayerControl player, Pick p)
    {
        var addons = new List<AddonBase>(p.Addons.Count);
        foreach (int a in p.Addons) addons.Add(Registry.Addons[a]);
        if (p.RoleIndex < 0) RoleState.AssignAddonsOnly(player, addons);
        else RoleState.Assign(player, Registry.Roles[p.RoleIndex], addons, p.Madden);
    }

    // 客の側: 試合中にホストが出したダミーは、体が動き出すまで一覧に無い (配りの方が先に届く)。
    // 届いた時に居なかった人の分を取っておき、その体が動き出した所で付ける
    private static readonly List<Pick> Waiting = new();

    // 役職を消す時 (配り直し・試合の終わり・ロビー・抜けた時) に一緒に捨てる。残すと、来なかった体と同じ番号で後から入った人に前の役職が付く
    internal static void DropWaiting() => Waiting.Clear();

    // 客の側: まだ体の無い人に後から付ける分を取っておく (同じ人の前の分は捨てる)
    internal static void Later(Pick p)
    {
        Waiting.RemoveAll(x => x.PlayerId == p.PlayerId);
        Waiting.Add(p);
    }

    internal static void OnPlayerStarted(PlayerControl pc)
    {
        if (Waiting.Count == 0 || !pc) return;
        for (int i = Waiting.Count - 1; i >= 0; i--)
        {
            var p = Waiting[i];
            if (p.PlayerId != pc.PlayerId) continue;
            Waiting.RemoveAt(i);
            AssignPick(pc, p);
            MatchLog.NoteRole(p.PlayerId);
            Plugin.Logger.LogInfo($"roles: {p.PlayerId}={(p.RoleIndex < 0 ? "-" : Registry.Roles[p.RoleIndex].Id)} (late)");
        }
    }
}

[HarmonyPatch(typeof(RoleManager), nameof(RoleManager.SelectRoles))]
internal static class SelectRolesPatch
{
    // 本編には陣営 (クルー / インポスター) だけを決めさせる
    public static void Prefix()
    {
        if (!AmongUsClient.Instance.AmHost || !Options.GameModeSwitch.IsNormal) return;
        try { Builtin.VanillaRoles.PrepareVanillaSelection(); }
        catch (Exception e) { Plugin.Logger.LogError($"vanilla role rates: {e}"); }
    }

    public static void Postfix()
    {
        if (!AmongUsClient.Instance.AmHost || !Options.GameModeSwitch.IsNormal) return;
        try { Spectate.AfterVanillaSelection(); }
        catch (Exception e) { Plugin.Logger.LogError($"spectate: {e}"); }
        try { RoleAssigner.AssignAndSend(); }
        catch (Exception e) { Plugin.Logger.LogError($"role assignment failed: {e}"); }
    }
}

// Based on https://github.com/AU-Avengers/TOU-Mira TownOfUs/Patches/RoleManagerPatches.cs SetRolePatch (GPL-3.0)
// 本編の役職の付け直し (RpcSetRole の「上書き可」) を効かせる。本編は一度役職が決まった人には
// 上書き可でも付け直さないので、上書き可の時だけ決まった印を外す。全員の端末で受け取った時にも通る
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.CoSetRole))]
internal static class OverrideRolePatch
{
    public static void Prefix(PlayerControl __instance, [HarmonyArgument(1)] bool canOverride)
    {
        if (canOverride) __instance.roleAssigned = false;
    }
}

[HarmonyPatch(typeof(EndGameManager), nameof(EndGameManager.Start))]
internal static class GameEndPatch
{
    public static void Postfix() => RoleState.Clear(true);
}

[HarmonyPatch(typeof(LobbyBehaviour), nameof(LobbyBehaviour.Start))]
internal static class LobbyClearPatch
{
    public static void Postfix()
    {
        RoleState.Clear(false);
        RoleAssigner.Reserved.Clear();
        GameEnd.Reset();
        MatchLog.Reset();
    }
}
