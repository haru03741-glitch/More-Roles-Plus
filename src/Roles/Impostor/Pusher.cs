// Ported from https://github.com/ykundesu/SuperNewRoles SuperNewRoles/Roles/Impostor/Pusher.cs, CustomObject/PushedPlayerDeadbody.cs (GPL-3.0)
using System.Collections.Generic;
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles.Impostor;

// 突き落と師 (インポスター・スケルド / ポーラス / エアシップ / ファングル): 船の縁 (決まった場所) に立っているクルーを
// 「突き落とす」と、その人は落ちて死体も残らない。はしごの上にいる人を突き落とすと、はしごの下に死体が残る。
// 外壁の穴が吸っている間は、口の近くの人を口へ突き飛ばせる (つかまれば助かる)。泡でふさがった口は剥がしてもう一度吸い出させられる
public sealed class Pusher : RoleBase
{
    public override Team BaseTeam => Team.Impostor;
    public override string Color => "#FF1919";
    public override Text Name => new("Pusher.Name");
    public override string Reading => "つきおとし";
    public override Text Blurb => new("Pusher.Blurb");
    public override string Origin => "SNR";
    public override byte[] OnlyMaps => new byte[] { 0, 2, 4, 5 };
    public override HelpSection[] HelpSections => new HelpSection[]
    {
        new("Pusher.Push", "snr_push"), new("Pusher.Shove", "snr_push"), new("Pusher.Strip", "pusher_strip"),
    };

    public static readonly FloatOpt PushCooldown = new("Pusher.Cooldown", 15f, 0f, 180f, 2.5f, "s");
    public static readonly FloatOpt ShoveCooldown = new("Pusher.ShoveCooldown", 20f, 0f, 180f, 2.5f, "s");
    public static readonly FloatOpt StripCooldown = new("Pusher.StripCooldown", 30f, 0f, 180f, 2.5f, "s");

    private enum Dir { Right, Left, Down, Up }

    // 突き落とせる場所 (中心・広さ・突き落とす時に立つ所・落ちる向き)
    private static readonly Dictionary<byte, (Vector2 at, float r, Vector2 push, Dir dir)[]> Spots = new()
    {
        { 4, new[] {
            (new Vector2(5.8f, 8.95f), 1f, new Vector2(5.8132f, 8.8f), Dir.Right),
            (new Vector2(10f, 9f), 1f, new Vector2(9.7064f, 8.8f), Dir.Left),
            (new Vector2(26.85f, 0.5f), 1f, new Vector2(26.6653f, 0.45f), Dir.Right),
            (new Vector2(28.15f, -1.5f), 1f, new Vector2(28.1792f, -1.65f), Dir.Left),
            (new Vector2(-13.84f, -16.3494f), 1.15f, new Vector2(-13.89f, -16.5f), Dir.Down),
            (new Vector2(7.3f, -15.6f), 2.2f, new Vector2(7.05f, -14.672f), Dir.Down),
            (new Vector2(10.3f, -16.7f), 1f, new Vector2(10.27f, -16.3995f), Dir.Down),
            (new Vector2(10.2f, -15.1f), 1f, new Vector2(10.59f, -15.1f), Dir.Right) } },
        { 0, new[] {
            (new Vector2(11.93f, -12.14f), 1.75f, new Vector2(10.3f, -12.24f), Dir.Right),
            (new Vector2(7.7f, -10.8f), 1f, new Vector2(8.7f, -11.21f), Dir.Left),
            (new Vector2(7.8f, -13.4f), 0.75f, new Vector2(8.3f, -13.05f), Dir.Left),
            (new Vector2(0.2f, -17.1f), 0.55f, new Vector2(0.2f, -17.1f), Dir.Down),
            (new Vector2(10.9f, 0.7f), 1.25f, new Vector2(9.98f, 0.95f), Dir.Right),
            (new Vector2(7.5f, 2.78f), 0.9f, new Vector2(8.2f, 2.4f), Dir.Left),
            (new Vector2(8.08f, -0.17f), 0.85f, new Vector2(8.2f, 0.78f), Dir.Down) } },
        { 2, new[] {
            (new Vector2(24.2f, -3f), 0.8f, new Vector2(24.2f, -3f), Dir.Left),
            (new Vector2(4.79f, -4.07f), 0.8f, new Vector2(4.79f, -4.07f), Dir.Right),
            (new Vector2(33.97f, -4.85f), 1.5f, new Vector2(34.5f, -5.18f), Dir.Up),
            (new Vector2(32.33f, -14.32f), 1.4f, new Vector2(31.5f, -13.9f), Dir.Right),
            (new Vector2(32.11f, -15.75f), 0.75f, new Vector2(32.68f, -15.728f), Dir.Right),
            (new Vector2(31.55f, -16.9f), 0.75f, new Vector2(31.17f, -16.95f), Dir.Down) } },
        { 5, new[] {
            (new Vector2(-23.81f, -7.9f), 1.2f, new Vector2(-23.26f, -7.12f), Dir.Left),
            (new Vector2(16.5f, 13.49f), 1.3f, new Vector2(16.8f, 13.6f), Dir.Left),
            (new Vector2(6.8f, -0.14f), 0.75f, new Vector2(6.8f, -0.14f), Dir.Left),
            (new Vector2(5.85f, 1.19f), 0.75f, new Vector2(5.85f, 1.19f), Dir.Left) } },
        // アサナシオス号: 大階段 4 つの上の広間と、温泉の崖に張り出した舞台 3 つ。下に床があるので、落ちた人は SkyLands の所に倒れて残る
        { SkyMap, new[] {
            (new Vector2(-26.55f, 18.45f), 1f, new Vector2(-26.55f, 18.85f), Dir.Down),
            (new Vector2(-5.55f, 15.05f), 1f, new Vector2(-5.55f, 15.45f), Dir.Down),
            (new Vector2(11.65f, 30.25f), 1f, new Vector2(11.65f, 30.65f), Dir.Down),
            (new Vector2(19.45f, 30.25f), 1f, new Vector2(19.45f, 30.65f), Dir.Down),
            (new Vector2(26.95f, 43.75f), 1.1f, new Vector2(26.95f, 44.35f), Dir.Down),
            (new Vector2(42.3f, 32.6f), 1.2f, new Vector2(42.1f, 33.1f), Dir.Down),
            (new Vector2(37.3f, 19.65f), 0.95f, new Vector2(37.3f, 20.2f), Dir.Down) } },
    };
    private const byte SkyMap = Rules.MapRules.Sky;

    // 上と同じ順の、落ちた先の床 (階段の踊り場・舞台の下の段)
    private static readonly Vector2[] SkyLands =
    {
        new(-26.55f, 13f), new(-5.55f, 9.6f), new(11.65f, 24.8f), new(19.45f, 24.8f), new(26.95f, 40.6f), new(42.1f, 29.5f), new(37.3f, 16.9f),
    };

    // 落ちた先に床がある所なら、その点 (死体が残る)
    private static Vector2? LandOf(int spot) => spot >= 0 && MapId == SkyMap ? SkyLands[spot] : null;

    public override void OnAssigned()
    {
        AddAbility(new Ability(new Text("Pusher.Push"), "snr_push")
        {
            Target = AbilityTarget.Player,
            Cooldown = () => PushCooldown,
            CanTarget = (_, t) => !PortKit.IsImpostor(t) && (SpotOf(t) >= 0 || LadderOf(t)),
            OnUsed = (user, target) => Push(user, target),
        });
        // 外壁の穴が吸っている間: 口への道のり 6 以内の人を口へ突き飛ばす。両手で押すので手の届く隣の人だけ
        AddAbility(new Ability(new Text("Pusher.Shove"), "snr_push")
        {
            Target = AbilityTarget.Player,
            Range = PusherFx.ArmReach,
            Cooldown = () => ShoveCooldown,
            Usable = () => Terrain.Decompression.Pulling,
            CanTarget = (_, t) => !PortKit.IsImpostor(t) && !Flight.Battle.Fixed(t) && !Abyss.Kneels(t) && !PortKit.InHands(t) && InPull(t),
            OnUsed = (user, target) => Shove(user, target),
        });
        // 泡でふさがった口の前で: 泡を剥がしてもう一度吸い出させる
        AddAbility(new Ability(new Text("Pusher.Strip"), "pusher_strip")
        {
            Target = AbilityTarget.Self,
            Cooldown = () => StripCooldown,
            Usable = () => Terrain.Decompression.AnySealed && PlayerControl.LocalPlayer && Terrain.Decompression.CanStrip(PlayerControl.LocalPlayer.GetTruePosition()),
            OnUse = () =>
            {
                Terrain.Decompression.RequestStrip(PlayerControl.LocalPlayer);
                return true;
            },
        });
    }

    private static bool InPull(PlayerControl t)
    {
        if (!Terrain.Decompression.Pulling || !t || t.inVent) return false;
        var pos = t.transform.position;
        return Terrain.Decompression.PathDist(pos.x, pos.y) <= Terrain.Decompression.ShoveDist;
    }

    // 全員の端末で (ホストが狙いを確かめた後): ホストが守りを確かめてから結果を全員へ配る。
    // 守り (守護者・ベスト・盾など) で止まった時は動かない。頑丈な役職 (サムライ) は踏みとどまって体で受ける
    private static void Shove(PlayerControl user, PlayerControl target)
    {
        if (!AmongUsClient.Instance.AmHost || !InPull(target)) return;
        bool tough = Duel.Tough(target);
        bool blocked = PortKit.Alive(target) && (tough || BeforeMurderEvent.Ask(user, target) != null);
        var m = (user.PlayerId, target.PlayerId, blocked);
        ShoveCall.Send(m);
        OnShove(m);
        if (tough && PortKit.Alive(target)) PortKit.HostKill(user, target, PortKit.Harm.Blunt);
    }

    private static readonly Net.RemoteCall<(byte user, byte target, bool blocked)> ShoveCall = new("Pusher.Shove", Net.Route.HostToAll,
        (w, m) => { w.Write(m.user); w.Write(m.target); w.Write(m.blocked); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadBoolean()),
        (_, m) => OnShove(m));

    private static void OnShove((byte user, byte target, bool blocked) m)
    {
        var target = PortKit.ById(m.target);
        if (!target) return;
        PusherFx.Shove(PortKit.ById(m.user), target, m.blocked);
        if (m.blocked) return;
        if (AmongUsClient.Instance.AmHost) Terrain.CrewGrip.NoteShove(m.target, m.user);
        // 流れに乗るのは自分の体だけ (ホストの持つダミーは AmOwner でも自分ではない)。踏み込んで当たったコマから運ばれる
        if (target == PlayerControl.LocalPlayer) PortKit.After(PusherFx.Contact, Terrain.CrewGrip.Shove);
    }

    // その点に体が収まるか (壁・台・瓦礫・家具の当たりに掛からない)
    internal static bool CanStand(Vector2 at) => Terrain.StandSpot.Roomy(at, Terrain.StandSpot.Body);

    // 船をスケルドへ替えている間は、スケルドの突き落とせる所
    private static byte MapId => Flight.ShipSwap.Swapped ? (byte)0 : Maps.Athanasios.On ? SkyMap : GameManager.Instance ? GameManager.Instance.LogicOptions.MapId : (byte)255;

    // 船を左右反転している時は、場所を鏡に映して左右の向きを入れ替える (突き落とす時だけ呼ぶ)
    private static (Vector2 push, Dir dir) Spot(int i)
    {
        var s = Spots[MapId][i];
        if (!MapFlip.Flipped) return (s.push, s.dir);
        Dir dir = s.dir == Dir.Right ? Dir.Left : s.dir == Dir.Left ? Dir.Right : s.dir;
        return (new Vector2(MapFlip.Mirror(s.push.x), s.push.y), dir);
    }

    // ボタンの狙いの判定で毎フレーム呼ばれるので、Unity の算術を使わずに比べる
    private static int SpotOf(PlayerControl p)
    {
        if (!p || !Spots.TryGetValue(MapId, out var list)) return -1;
        var pos = p.transform.position;
        float px = pos.x, py = pos.y;
        bool flip = MapFlip.Flipped;
        for (int i = 0; i < list.Length; i++)
        {
            var s = list[i];
            float dx = (flip ? MapFlip.Mirror(s.at.x) : s.at.x) - px, dy = s.at.y - py;
            if (dx * dx + dy * dy <= s.r * s.r) return LandOf(i) is { } land && (Maps.SkyGates.Shut(s.at.x, s.at.y) || Maps.SkyGates.Shut(land.x, land.y)) ? -1 : i; // 落ちた先も開いている時だけ
        }
        return -1;
    }

    private static Ladder LadderOf(PlayerControl p)
    {
        int i = LadderIndex(p);
        return i >= 0 ? ShipStatus.Instance.Ladders[i] : null;
    }

    private static int LadderIndex(PlayerControl p)
    {
        var ship = ShipStatus.Instance;
        if (!p || !ship || ship.Ladders == null) return -1;
        var ls = ship.Ladders;
        for (int i = 0; i < ls.Length; i++)
            if (ls[i] && ls[i].IsTop && ls[i].isActiveAndEnabled && Vector2.Distance(ls[i].transform.position, p.transform.position) <= ls[i].UsableDistance) return i;
        return -1;
    }

    // 全員の端末で (ホストが狙いを確かめた後): ホストが守りを確かめてから結果を全員へ配る
    private static void Push(PlayerControl user, PlayerControl target)
    {
        if (!AmongUsClient.Instance.AmHost) return;
        int spot = SpotOf(target);
        int ladder = spot < 0 ? LadderIndex(target) : -1;
        if (spot < 0 && ladder < 0) return;
        // 守り (守護者・ベスト・盾など) で止まった時は落とさない。はしごの上なら下へ降ろすだけ。
        // 頑丈な役職 (サムライ) は踏みとどまって体で受ける (落ちずに体力が減り、立ち合いになる)
        bool tough = Duel.Tough(target);
        bool blocked = PortKit.Alive(target) && (tough || BeforeMurderEvent.Ask(user, target) != null);
        var m = (user.PlayerId, target.PlayerId, (sbyte)spot, (sbyte)ladder, blocked);
        ResultCall.Send(m);
        OnResult(m);
        if (tough && PortKit.Alive(target)) PortKit.HostKill(user, target, PortKit.Harm.Blunt);
    }

    private static readonly Net.RemoteCall<(byte user, byte target, sbyte spot, sbyte ladder, bool blocked)> ResultCall = new("Pusher.Result", Net.Route.HostToAll,
        (w, m) => { w.Write(m.user); w.Write(m.target); w.Write((byte)m.spot); w.Write((byte)m.ladder); w.Write(m.blocked); },
        r => (r.ReadByte(), r.ReadByte(), (sbyte)r.ReadByte(), (sbyte)r.ReadByte(), r.ReadBoolean()),
        (_, m) => OnResult(m));

    private static void OnResult((byte user, byte target, sbyte spot, sbyte ladder, bool blocked) m)
    {
        var user = PortKit.ById(m.user);
        var target = PortKit.ById(m.target);
        if (!user || !target) return;
        var ship = ShipStatus.Instance;
        Ladder ladder = m.ladder >= 0 && ship && ship.Ladders != null && m.ladder < ship.Ladders.Length ? ship.Ladders[m.ladder] : null;
        if (m.spot < 0 && !ladder) return;
        if (user.AmOwner) user.SetKillTimer(GameOptionsManager.Instance.CurrentGameOptions.GetFloat(AmongUs.GameOptions.FloatOptionNames.KillCooldown));
        Dev.DummyBrain.HoldKill(user);
        Vector2? bottom = ladder ? (Vector2)ladder.Destination.transform.position + new Vector2(0.15f, 0.2f) : LandOf(m.spot);
        if (m.blocked)
        {
            // はしごの下に台や瓦礫が置かれていたら、その近くの空いた所へ降りる
            if (ladder && target.AmOwner) Net.Teleport.Self(Terrain.StandSpot.ForRoot(target, bottom.Value));
            return;
        }
        Vector2 at = ladder ? (Vector2)ladder.transform.position + new Vector2(0f, 0.15f) : Spot(m.spot).push;
        Dir dir = ladder ? Dir.Down : Spot(m.spot).dir;
        // 突き落とす時に立つ所が壁や家具に掛かっていたら移らない (その場から押す)
        if (user.AmOwner && CanStand(at)) Net.Teleport.Self(at);
        Fall(target, at, dir, bottom);
        if (!AmongUsClient.Instance.AmHost || !PortKit.Alive(user) || !PortKit.Alive(target)) return;
        if (bottom != null)
        {
            PortKit.HostKillAsked(user, target, PortKit.Harm.Blunt); // 守りは Push で確かめ済み
            BodyCall.Send((target.PlayerId, bottom.Value));
            MoveBody(target.PlayerId, bottom.Value);
        }
        else PortKit.HostVanish(user, target, PortKit.Harm.Blunt);
    }

    private static readonly Net.RemoteCall<(byte id, Vector2 at)> BodyCall = new("Pusher.Body", Net.Route.HostToAll,
        (w, m) => { w.Write(m.id); w.Write(m.at.x); w.Write(m.at.y); }, r => (r.ReadByte(), new Vector2(r.ReadSingle(), r.ReadSingle())),
        (_, m) => MoveBody(m.id, m.at));

    // 死体ができるのを少し待ってから、落ちた先 (はしごの下など) へ置く
    private static void MoveBody(byte id, Vector2 at)
    {
        PortKit.After(0.3f, () =>
        {
            foreach (var b in Object.FindObjectsOfType<DeadBody>())
                if (b && b.ParentId == id) b.transform.position = new Vector3(at.x, at.y, at.y / 1000f);
        });
    }

    private static void Fall(PlayerControl target, Vector2 from, Dir dir, Vector2? to)
    {
        float dx = dir == Dir.Right ? 1f : dir == Dir.Left ? -1f : 0f, dy = dir == Dir.Up ? 1f : dir == Dir.Down ? -1f : 0f;
        PushFall.Start(target, dx, dy, to);
    }
}
