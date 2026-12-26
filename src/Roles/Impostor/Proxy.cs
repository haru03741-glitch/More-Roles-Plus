// Ported from https://github.com/TeamUchuaddon/UchuAddon UchuAddon/Scripts/Role/Impostor/Proxy.cs (role idea and logic)
// Parts of the logic come from the Jackal role of https://github.com/Dolly1016/Nebula-Public (GPL-3.0), via UchuAddon
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;
using MoreRolesPlus.Roles.Crew;

namespace MoreRolesPlus.Roles.Impostor;

// プロキシ (インポスター): 配られると、別のクルー 1 人がモニター (プロキシの相方のマッドメイト) になる。
// 近くの相方に「交換」で役職を入れ替えられる (プロキシ ⇔ モニター)。設定で、相方が死ぬと後を追う
public sealed class Proxy : RoleBase
{
    public override Team BaseTeam => Team.Impostor;
    public override string Color => "#FF1919";
    public override Text Name => new("Proxy.Name");
    public override string Reading => "ぷろきし";
    public override Text Blurb => new("Proxy.Blurb");
    public override string Origin => "Uchu";
    public override HelpSection[] HelpSections => new HelpSection[] { new("Proxy.Swap", "proxy_swap") };

    public static readonly FloatOpt SwapCooldown = new("Proxy.SwapCooldown", 30f, 2.5f, 60f, 2.5f, "s");
    public static readonly ChoiceOpt FollowDeath = new("Proxy.FollowDeath", 0,
        new Text("Proxy.FollowDeath.None"), new Text("Proxy.FollowDeath.Proxy"), new Text("Proxy.FollowDeath.Monitor"), new Text("Proxy.FollowDeath.Either"));

    // 相方 (全員の端末で同じ。255 = まだいない)
    [Carry] internal byte Partner = 255;

    public override void OnAssigned()
    {
        AddAbility(new Ability(new Text("Proxy.Swap"), "proxy_swap")
        {
            Target = AbilityTarget.Player,
            Cooldown = () => SwapCooldown,
            CanTarget = (_, t) => Paired(Player, t),
            OnUsed = (user, t) =>
            {
                if (!AmongUsClient.Instance.AmHost) return;
                Swap(user, t);
            },
        });
        // ホスト: 配られた時に相方を作る (交換で替わった時はすぐ相方が決まるので作らない)
        if (AmongUsClient.Instance.AmHost && !RoleRewind.Restoring)
        {
            byte me = PlayerId;
            PortKit.After(1f, () => MakePartner(me));
        }
    }

    // ホスト: プロキシ (proxy) と相方のモニター (monitor) の役職を入れ替える。モニター側の「交換」も使う
    internal static void Swap(PlayerControl proxy, PlayerControl monitor)
    {
        if (!Paired(proxy, monitor)) return;
        byte a = proxy.PlayerId, b = monitor.PlayerId;
        RoleState.Change(proxy, RoleState.Proto<Monitor>());
        RoleState.Change(monitor, RoleState.Proto<Proxy>());
        PairCall.Send((b, a));
        Pair(b, a);
        SenseFx.HostSwapped(a, b);
    }

    private static void MakePartner(byte proxy)
    {
        if (TimeRewind.Playing) { PortKit.After(0.5f, () => MakePartner(proxy)); return; }
        if (RoleState.Of(proxy) is not Proxy p || p.Partner != 255) return;
        var pool = new System.Collections.Generic.List<PlayerControl>();
        foreach (var c in PlayerControl.AllPlayerControls)
            if (PortKit.Alive(c) && c.PlayerId != proxy && UchuKit.TrueCrew(c) && RoleState.Of(c) is not Monitor) pool.Add(c);
        if (pool.Count == 0) return;
        var pick = pool[UnityEngine.Random.Range(0, pool.Count)];
        RoleState.Change(pick, RoleState.Proto<Monitor>());
        PairCall.Send((proxy, pick.PlayerId));
        Pair(proxy, pick.PlayerId);
    }

    private static readonly RemoteCall<(byte proxy, byte monitor)> PairCall = new("Proxy.Pair", Route.HostToAll,
        (w, m) => { w.Write(m.proxy); w.Write(m.monitor); }, r => (r.ReadByte(), r.ReadByte()),
        (_, m) => Pair(m.proxy, m.monitor));

    private static void Pair(byte proxy, byte monitor)
    {
        if (RoleState.Of(proxy) is Proxy p) p.Partner = monitor;
        if (RoleState.Of(monitor) is Monitor m) m.Partner = proxy;
    }

    // 今も組んでいるか。片方が別の役職へ替えられたら組は終わる (残った側から見えるのも、入れ替えられるのもやめる)
    internal static bool Paired(PlayerControl proxy, PlayerControl monitor) =>
        proxy && monitor && RoleState.Of(proxy) is Proxy p && RoleState.Of(monitor) is Monitor m && p.Partner == m.PlayerId && m.Partner == p.PlayerId;

    // 相方には赤字で互いが分かる
    public override string NameMark(PlayerControl seen) => seen.PlayerId == Partner && Paired(Player, seen) ? "<color=#FF1919>◇</color>" : null;

    // ホスト: 後追い
    [HostOnly]
    private void OnMurdered(PlayerMurderedEvent e) => Follow(e.Target);

    [HostOnly]
    private void OnExiled(PlayerExiledEvent e) => Follow(e.Player);

    // 囚われている間に相手が倒れていた: 戻った時に後を追う
    [HostOnly]
    private void OnFreed(CaptiveFreedEvent e)
    {
        int mode = FollowDeath.Value;
        if (e.PlayerId == Partner && (mode == 1 || mode == 3) && Captive.TrulyDead(Player)) Captive.HostFollowAfterRise(PortKit.ById(Partner));
        else if (e.PlayerId == PlayerId && (mode == 2 || mode == 3) && Captive.TrulyDead(PortKit.ById(Partner))) Captive.HostFollowAfterRise(Player);
    }

    private void Follow(PlayerControl dead)
    {
        if (!dead) return;
        int mode = FollowDeath.Value;
        var partner = PortKit.ById(Partner);
        // 会議・追放の中の死を追う時は、会議の中の倒し方 (名札にも死を入れ、死体を残さない)
        if (dead.PlayerId == PlayerId && (mode == 1 || mode == 3) && PortKit.Alive(partner)) PortKit.After(0.3f, () => PortKit.HostKillAnytime(partner, partner, PortKit.Harm.Fated));
        else if (dead.PlayerId == Partner && (mode == 2 || mode == 3) && PortKit.Alive(Player)) { var me = Player; PortKit.After(0.3f, () => PortKit.HostKillAnytime(me, me, PortKit.Harm.Fated)); }
    }
}
