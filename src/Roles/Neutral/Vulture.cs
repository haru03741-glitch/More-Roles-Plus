// Ported from https://github.com/ykundesu/SuperNewRoles SuperNewRoles/Roles/Neutral/Vulture.cs (GPL-3.0)
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles.Neutral;

// ヴァルチャー (第三陣営): 死体の近くで「喰らう」と死体が消える。決めた数を食べるとその場で単独勝ち。死体への矢印が見える
public sealed class Vulture : RoleBase
{
    public override Team BaseTeam => Team.Neutral;
    public override string Color => "#8B4513";
    public override Text Name => new("Vulture.Name");
    public override string Reading => "ゔぁるちゃー";
    public override Text Blurb => new("Vulture.Blurb");
    public override string Origin => "TOR";
    public override HelpSection[] HelpSections => new HelpSection[] { new("Vulture.Eat", "snr_eat") };

    public static readonly FloatOpt EatCooldown = new("Vulture.Cooldown", 30f, 2.5f, 60f, 2.5f, "s");
    public static readonly IntOpt RequiredBodies = new("Vulture.RequiredBodies", 3, 1, 10);
    public static readonly BoolOpt Vent = new("Vulture.CanVent", false);
    public static readonly BoolOpt ShowArrows = new("Vulture.ShowArrows", true);

    private readonly Tracked<int> _eaten = new();
    private readonly Tracked<float> _winAt = new(); // この時刻にホストが勝ちを確定する (0 = 未定・待つ間にホストが替わってもよいよう全員の端末で持つ)
    private BodyArrows _arrows;

    public override bool? CanVent => Vent ? true : null;

    private void ShowCount() =>
        StatusEffects.ShowUntil("Vulture", new Text("Vulture.Count").With("n", _eaten.Value).With("max", RequiredBodies.Value), Color, Text.Raw(""));

    public override void OnRewound()
    {
        if (!IsLocal) return;
        if (_eaten > 0) ShowCount();
        else StatusEffects.Hide("Vulture");
    }

    public override void OnAssigned()
    {
        if (IsLocal) Lifespan.OnRelease(() => StatusEffects.Hide("Vulture"));
        AddAbility(new Ability(new Text("Vulture.Eat"), "snr_eat")
        {
            Cooldown = () => EatCooldown,
            OnUse = () =>
            {
                var body = NearestBody(PlayerControl.LocalPlayer.GetTruePosition());
                if (!body) return false;
                EatCall.Send(body.ParentId);
                OnEat(this, body.ParentId);
                return true;
            },
        });
    }

    // 死体への矢印 (持ち主の画面) と、勝ちの確定 (ホスト: 最後の 1 体を食べる姿を見せ終わってから)
    public override void OnFixedUpdate()
    {
        if (IsLocal) (_arrows ??= new BodyArrows(Lifespan, new Color32(139, 69, 19, 255))).Update(ShowArrows && PortKit.Alive(Player));
        if (_winAt > 0f && Time.time >= _winAt && !TimeRewind.Playing)
        {
            _winAt.Value = 0f;
            if (AmongUsClient.Instance.AmHost) GameEnd.Win(this);
        }
    }

    // 通報できる距離で、間に壁の無い一番近い死体
    private static DeadBody NearestBody(Vector2 from)
    {
        DeadBody best = null;
        float bestD = PlayerControl.LocalPlayer.MaxReportDistance;
        foreach (var b in Object.FindObjectsOfType<DeadBody>())
        {
            if (!PortKit.Reportable(b) || !b.gameObject.activeInHierarchy) continue;
            float d = Vector2.Distance(from, b.TruePosition);
            if (d > bestD || PhysicsHelpers.AnythingBetween(from, b.TruePosition, Constants.ShipAndObjectsMask, false)) continue;
            best = b;
            bestD = d;
        }
        return best;
    }

    private static readonly RemoteCall<byte> EatCall = new("Vulture.Eat", Route.Anyone,
        (w, id) => w.Write(id), r => r.ReadByte(),
        (sender, id) =>
        {
            if (RoleState.Of(sender) is Vulture v) OnEat(v, id);
        });

    // 全員の端末で: 死体を消して食べた数を数える。ホストが勝ちを決める
    private static void OnEat(Vulture v, byte bodyId)
    {
        foreach (var b in Object.FindObjectsOfType<DeadBody>())
            if (b && b.ParentId == bodyId)
            {
                if (v.Player) BodyConsume.Start(b, BodyConsume.Kind.Devour, v.Player.GetTruePosition(), v.Player);
                PortKit.RemoveBody(b);
            }
        v._eaten.Value++;
        if (v.IsLocal) v.ShowCount();
        if (v._eaten >= RequiredBodies && v._winAt <= 0f) v._winAt.Value = Time.time + BodyConsume.DevourSeconds;
    }
}
