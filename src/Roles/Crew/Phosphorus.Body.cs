using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles.Crew;

// ランタンは場に置かれた物 (Bodies) として、刀・ハンマー・弾・火に反応する (金属の小さな物 = 普通の振りで斬れ、ハンマーは 1 回で倒れる)。
// 爆発と、壁に当たった打撃・弾の巻き添えは、地形の壊れた知らせで全員の端末が自分で倒しているので、ここでは見ない。
// 倒れたかはホストが決めて全員へ配る
public sealed partial class Phosphorus
{
    private static readonly BodyKind LanternKind = new("PhosphorusLantern", BodyMaterial.Metal, BodySize.Small, 3f);
    private const float LanternRadius = 0.25f;

    private void AddBody(Lantern l)
    {
        DropBody(l);
        byte owner = PlayerId;
        l.Hit = Bodies.Add(new Body
        {
            Kind = LanternKind,
            Fixed = true,
            X = l.X,
            Y = l.Y + FlameH,
            Radius = LanternRadius,
            Ignore = IgnoreOf(l),
            Judges = () => true,
            OnStrike = (b, r, s) => OnLanternStrike(owner, l, b, r, s),
        });
    }

    // 会議が終わるまでは置いた本人にしか見えない。ほかの人の刀・ハンマー・弾が見えない物に当たると置き場所が分かるので、その間は火だけが届く
    private static int IgnoreOf(Lantern l) =>
        l.Active ? Bodies.Mask(StrikeElement.Blast) : Bodies.AllBut(StrikeElement.Heat);

    private static void DropBody(Lantern l)
    {
        if (l.Hit == null) return;
        Bodies.Remove(l.Hit);
        l.Hit = null;
    }

    private static bool OnLanternStrike(byte owner, Lantern l, Body b, StrikeResult r, Strike s)
    {
        if (r == StrikeResult.Damage || r == StrikeResult.Glance)
        {
            if (s.Element != StrikeElement.Heat) Bodies.Spark(b.X, b.Y, s);
            return true;
        }
        if (r != StrikeResult.Break && r != StrikeResult.Cut) return false;
        if (s.Element != StrikeElement.Heat) Bodies.Spark(b.X, b.Y, s, false);
        if (!Bodies.Reports(s) || RoleState.Of(owner) is not Phosphorus ph) return true;
        int i = ph._lanterns.IndexOf(l);
        if (i < 0) return true;
        if (AmongUsClient.Instance.AmHost) ph.HostSmash(PortKit.ById(s.By), (byte)i, s.Element);
        else SmashCall.Send((owner, (byte)i, (byte)s.Element));
        return true;
    }

    // 刀・弾で倒した人の端末から (ハンマーと火はホストが自分で決める)
    private static readonly RemoteCall<(byte Owner, byte Index, byte Element)> SmashCall = new("Phosphorus.Smash", Route.ToHost,
        (w, v) => { w.Write(v.Owner); w.Write(v.Index); w.Write(v.Element); }, r => (r.ReadByte(), r.ReadByte(), r.ReadByte()),
        (sender, v) => { if (Bodies.ClientReport((StrikeElement)v.Element)) (RoleState.Of(v.Owner) as Phosphorus)?.HostSmash(sender, v.Index, (StrikeElement)v.Element); }, perSecond: 4);

    private const float SlashReach = 3f;

    private void HostSmash(PlayerControl by, byte index, StrikeElement e)
    {
        if (index >= _lanterns.Count || _lanterns[index].Broken || !GameClock.ShipAlive || MeetingHud.Instance) return;
        var l = _lanterns[index];
        float awayX = 0f;
        if ((e == StrikeElement.Slash || e == StrikeElement.Bullet) && !Bodies.FromTest(by))
        {
            if (!PortKit.Alive(by) || !l.Active || (e == StrikeElement.Slash ? RoleState.Of(by) is not Neutral.Samurai : !Bodies.Shoots(by))) return;
            Vector2 p = by.GetTruePosition();
            if (Vector2.Distance(p, FxMath.V2(l.X, l.Y)) > (e == StrikeElement.Slash ? SlashReach : Bodies.ShotReach)) return;
            awayX = l.X - p.x;
        }
        else if (e == StrikeElement.Blunt) awayX = by ? l.X - by.GetTruePosition().x : 0f;
        else if (e != StrikeElement.Heat && e != StrikeElement.Slash && e != StrikeElement.Bullet) return;
        SmashedCall.Send((PlayerId, index, awayX));
        Smashed(index, awayX);
    }

    private static readonly RemoteCall<(byte Owner, byte Index, float AwayX)> SmashedCall = new("Phosphorus.Smashed", Route.HostToAll,
        (w, v) => { w.Write(v.Owner); w.Write(v.Index); w.Write(v.AwayX); }, r => (r.ReadByte(), r.ReadByte(), r.ReadSingle()),
        (_, v) => (RoleState.Of(v.Owner) as Phosphorus)?.Smashed(v.Index, v.AwayX));

    private void Smashed(byte index, float awayX)
    {
        if (index >= _lanterns.Count) return;
        var l = _lanterns[index];
        if (!l.Go || l.Broken) return;
        Break(l, awayX);
    }
}
