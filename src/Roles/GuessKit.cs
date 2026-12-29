// Ported from https://github.com/ykundesu/SuperNewRoles SuperNewRoles/Roles/Crewmate/NiceGuesser.cs (GPL-3.0)
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;

namespace MoreRolesPlus.Roles;

// ゲッサー (会議中に役職を当てて撃つ) の共通部品。当たれば相手が、外れれば撃った人が死ぬ
public interface IGuesser { }

// 当てられた人を守る役職 (守護者)。true の間は当たっても撃った人が死ぬ。ホストの端末で呼ぶ
public interface IGuessShield
{
    bool ShieldsFromGuess(byte target);
}

// 撃ってはいけない相手 (スカーレットに誑かされた人から見たスカーレットなど)。自分の端末の役職を選ぶ画面と、ホストの確かめで呼ぶ
public interface IGuessBlock
{
    bool BlocksGuess(PlayerControl guesser, PlayerControl target);
}

// ゲッサーの制限 (原作の「素のクルーを指名できない」)。役職が実装する
public interface IGuessRules
{
    bool NoCrewmate { get; }
}

internal static class GuessKit
{
    // 撃てない会議か (原作の「最初の会議は撃てない」「死者が出るまで撃てない」)。turn = 終わった会議の数
    internal static bool Barred(int turn, bool noFirst, bool noDead)
    {
        if (noFirst && turn <= 0) return true;
        return noDead && !AnyDead();
    }

    private static bool AnyDead()
    {
        var gd = GameData.Instance;
        if (!gd) return false;
        var all = gd.AllPlayers;
        for (int i = 0; i < all.Count; i++)
            if (all[i] != null && all[i].IsDead && !Captive.Is(all[i].PlayerId)) return true; // 囚われの人は倒されていない
        return false;
    }

    private static bool NoCrewmate(PlayerControl user) => user && RoleState.Of(user) is IGuessRules { NoCrewmate: true };

    // 能力の「撃つ」で狙う相手が決まった時 (全員の端末で呼ばれる)。撃つ本人の端末で役職を選ぶ画面を開く
    internal static void OnTarget(PlayerControl user, PlayerControl target)
    {
        // 能力を使って選んだ相手だけを、この会議の間に 1 回だけ撃てる (能力を使わない申告は受けない)。確かめるのはホストだが、
        // 役職を選んでいる間にホストが替わっても撃てるように、全員が覚えておく
        if (user && target && MeetingHud.Instance)
            Pending[user.PlayerId] = (target.PlayerId, MeetingHud.Instance.Pointer);
        if (!user || !user.AmOwner || !target) return;
        byte id = target.PlayerId;
        bool noCrew = NoCrewmate(user);
        RolePicker.Open(r =>
        {
            int idx = Registry.Roles.IndexOf(r);
            if (idx < 0) return;
            if (AmongUsClient.Instance.AmHost) Resolve(PlayerControl.LocalPlayer, id, idx);
            else GuessCall.Send((id, idx));
        }, r => noCrew && r is Builtin.VanillaCrewmate);
    }

    private static readonly RemoteCall<(byte target, int role)> GuessCall = new("GuessKit.Guess", Route.ToHost,
        (w, m) => { w.Write(m.target); w.WritePacked(m.role); }, r => (r.ReadByte(), r.ReadPackedInt32()),
        (sender, m) => Resolve(sender, m.target, m.role));

    // ホストの端末で: 当たっていれば相手、外れていれば撃った人を倒す
    private static readonly System.Collections.Generic.Dictionary<byte, (byte target, System.IntPtr meeting)> Pending = new();

    private static void Resolve(PlayerControl user, byte targetId, int roleIdx)
    {
        if (!MeetingHud.Instance || !PortKit.Alive(user) || roleIdx < 0 || roleIdx >= Registry.Roles.Count) return;
        if (!IsGuesser(user)) return;
        if (Registry.Roles[roleIdx] is Builtin.VanillaCrewmate && NoCrewmate(user)) return;
        if (!Pending.TryGetValue(user.PlayerId, out var pend) || pend.target != targetId || pend.meeting != MeetingHud.Instance.Pointer) return;
        Pending.Remove(user.PlayerId);
        var target = PortKit.ById(targetId);
        if (!PortKit.Alive(target)) return;
        var actual = RoleState.Of(target);
        // マッドメイトとして配られた人は、その役職でもマッドメイトでも当たる (NoS と同じ)
        // 役職が付かなかった人は RoleState に居ないので、本編の土台の役職 (素のクルーかインポスター) で比べる
        bool hit = actual != null
            ? actual.GetType() == Registry.Roles[roleIdx].GetType() || actual.Madden && Registry.Roles[roleIdx] is Crew.Madmate
            : Registry.Roles[roleIdx] is Builtin.VanillaRole v && target.Data.Role && target.Data.Role.Role == v.Type;
        if (hit)
            foreach (var r in RoleState.All)
                if (r is IGuessShield s && s.ShieldsFromGuess(targetId)) { hit = false; break; }
        byte deadId = hit ? targetId : user.PlayerId;
        // 撃つ回数は役職を決めた時に減らす (相手を選んで役職を選ぶ画面を閉じただけでは減らない)。
        // 先に全員の画面で撃ち抜く演出を始め、照準が縮み切って撃った少し後に倒す (名札の ✕ が銃声より先に出ないように)
        ShotCall.Send((user.PlayerId, deadId));
        Shot(user.PlayerId, deadId);
    }

    private const float KillDelay = GuessShotFx.HitAt + 0.15f;
    private static readonly System.Collections.Generic.List<(float at, byte user, byte dead, int ship)> Due = new();

    private static readonly RemoteCall<(byte user, byte dead)> ShotCall = new("GuessKit.Shot", Route.HostToAll,
        (w, m) => { w.Write(m.user); w.Write(m.dead); }, r => (r.ReadByte(), r.ReadByte()),
        (_, m) => Shot(m.user, m.dead));

    private static void Shot(byte userId, byte deadId)
    {
        Abilities.SpendConfirmed(userId);
        GuessShotFx.Begin(deadId);
        Due.Add((UnityEngine.Time.time + KillDelay, userId, deadId, Terrain.GameClock.ShipGen));
    }

    // 全員が予約し、その時のホストが倒す (間でホストが替わっても倒しそこねない)。会議が先に閉じていても倒す (撃ったことは取り消さない)。別の試合になっていたら捨てる (番号が使い回される)
    internal static void HostTick()
    {
        if (Due.Count == 0) return;
        float now = UnityEngine.Time.time;
        for (int i = Due.Count - 1; i >= 0; i--)
        {
            var d = Due[i];
            if (now < d.at) continue;
            // ホストが突然落ちて替わりが決まるまでの間は、まだ倒れていない限り待つ
            if (d.ship == Terrain.GameClock.ShipGen && AmongUsClient.Instance && !AmongUsClient.Instance.AmHost && now < d.at + Flight.FilmKit.HostLostSec && PortKit.Alive(PortKit.ById(d.dead))) continue;
            Due.RemoveAt(i);
            if (d.ship != Terrain.GameClock.ShipGen || !AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) continue;
            var user = PortKit.ById(d.user);
            var dead = PortKit.ById(d.dead);
            if (!PortKit.Alive(dead)) continue;
            PortKit.HostVanish(user ? user : dead, dead, PortKit.Harm.Fated);
            ResultCall.Send((d.user, d.dead));
            Announce(d.user, d.dead);
        }
    }

    // 撃ってはいけない相手か (IGuessBlock)
    internal static bool Blocked(PlayerControl guesser, PlayerControl target)
    {
        if (target && Flight.BattleMeeting.Absent(target.PlayerId)) return true; // 会議に出ていない (3D で戦っている)
        foreach (var r in RoleState.All)
            if (r is IGuessBlock b && b.BlocksGuess(guesser, target)) return true;
        return false;
    }

    private static bool IsGuesser(PlayerControl p)
    {
        if (RoleState.Of(p) is IGuesser) return true;
        foreach (var a in RoleState.AddonsOf(p.PlayerId))
            if (a is IGuesser) return true;
        return false;
    }

    private static readonly RemoteCall<(byte user, byte dead)> ResultCall = new("GuessKit.Result", Route.HostToAll,
        (w, m) => { w.Write(m.user); w.Write(m.dead); }, r => (r.ReadByte(), r.ReadByte()),
        (_, m) => Announce(m.user, m.dead));

    // 全員の端末で: 誰が撃ち抜かれたかをチャットに出す
    private static void Announce(byte userId, byte deadId)
    {
        var dead = PortKit.ById(deadId);
        if (!dead || dead.Data == null) return;
        PortKit.Notice(new Text(userId == deadId ? "GuessKit.Missed" : "GuessKit.Hit").With("name", dead.Data.PlayerName).ToString());
    }
}
