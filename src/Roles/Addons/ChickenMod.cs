// Ported from https://github.com/TeamUchuaddon/UchuAddon UchuAddon/Scripts/Role/Crewmate/Chicken.cs (the modifier; role idea and logic)
// UchuAddon names https://github.com/ykundesu/SuperNewRoles as the origin, but SuperNewRoles has no such role
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles.Addons;

// チキン (アドオン): 臆病で、ベントに近づく・はしご・ジップライン・昇降機・ドアの操作画面を開くたびに決めた確率で死に、
// 停電が長く続いても死ぬ
public sealed class ChickenMod : AddonBase
{
    public override string Color => "#FFEE00";
    public override Text Name => new("ChickenMod.Name");
    public override string Reading => "ちきん";
    public override Text Blurb => new("ChickenMod.Blurb");
    public override string Origin => "Uchu";

    public static readonly IntOpt VentChance = new("ChickenMod.VentChance", 20, 0, 100, 5, "%");
    public static readonly IntOpt LadderChance = new("ChickenMod.LadderChance", 20, 0, 100, 5, "%");
    public static readonly IntOpt ZiplineChance = new("ChickenMod.ZiplineChance", 20, 0, 100, 5, "%");
    public static readonly IntOpt PlatformChance = new("ChickenMod.PlatformChance", 20, 0, 100, 5, "%");
    public static readonly IntOpt DoorChance = new("ChickenMod.DoorChance", 20, 0, 100, 5, "%");
    public static readonly FloatOpt BlackoutTime = new("ChickenMod.BlackoutTime", 40f, 5f, 120f, 5f, "s");

    private readonly ChickenFear _fear = new();

    public override void OnRewound() => _fear.EndOmen(); // 震え始める前へ戻ったら倒れない

    // 確かめ用 (bridge `chicken omen`): 当たりを引いた時と同じ流れを今すぐ始める
    internal void OmenForTest() => _fear.OmenForTest(Player);

    private const int BotEvery = 5; // ボットは何体もホストが見るので、0.1 秒に 1 回 (人の体とずらす)
    private int _tick;

    [DrivenOnly]
    public override void OnFixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        if (!IsLocal)
        {
            if ((++_tick + PlayerId) % BotEvery != 0) return;
            dt *= BotEvery;
        }
        _fear.Tick(Player, dt, VentChance, LadderChance, ZiplineChance, PlatformChance, DoorChance, BlackoutTime);
    }
}

// チキンの死に方 (持ち主の端末・ボットならホスト)。当たりを引くとその場で固まって震え (全員に見える)、少しして倒れる。
// 無事に通った時は本人の画面にだけ冷や汗が出る
internal sealed class ChickenFear
{
    private bool _nearVent, _ladder, _plat, _door;
    private float _dark, _omenAt = -1f, _sentAt = -99f;
    private byte _frozen;

    internal void Tick(PlayerControl p, float dt, int vent, int ladder, int zip, int plat, int door, float blackout)
    {
        if (!PortKit.Alive(p) || MeetingHud.Instance || ExileController.Instance || !ShipStatus.Instance || Dev.BotRules.Idle(p.PlayerId))
        {
            // 震えている間に会議が始まった・ほかの理由で死んだ = 倒れずに済む
            _dark = 0f;
            EndOmen();
            return;
        }
        if (_omenAt >= 0f)
        {
            if (Time.time - _omenAt < ChickenFx.OmenTime) return;
            EndOmen();
            _sentAt = Time.time;
            PortKit.Suicide(p);
            return;
        }
        // 自決を送ってから倒れたと届くまでの間 (客は数 tick かかる) に、もう一度引かない
        if (Time.time - _sentAt < 2f) return;

        // 縁の旗は引く前に書く (当たった後に同じ縁でまた引かない)
        bool near = PortKit.NearestVent(p.GetTruePosition(), 0.6f);
        bool hit = near && !_nearVent;
        _nearVent = near;
        if (hit && Roll(p, vent)) { Omen(p); return; }

        bool onLadder = p.MyPhysics && p.MyPhysics.Animations != null && p.MyPhysics.Animations.IsPlayingAnyLadderAnimation();
        hit = onLadder && !_ladder;
        _ladder = onLadder;
        if (hit && Roll(p, ladder)) { Omen(p); return; }

        bool onPlat = p.inMovingPlat;
        bool fungle = ShipStatus.Instance.Type == ShipStatus.MapType.Fungle;
        hit = onPlat && !_plat;
        _plat = onPlat;
        if (hit && Roll(p, fungle ? zip : plat)) { Omen(p); return; }

        var mg = p.AmOwner ? Minigame.Instance : null;
        bool doorGame = p.AmOwner ? mg && mg.GetIl2CppType().Name.Contains("Door") : Dev.DummyBrain.AtDoor(p.PlayerId);
        hit = doorGame && !_door;
        _door = doorGame;
        if (hit && Roll(p, door)) { if (mg) mg.Close(); Omen(p); return; }

        if (PortKit.LightsOut())
        {
            _dark += dt;
            if (_dark >= blackout) { _dark = 0f; Omen(p); }
        }
        else _dark = 0f;
    }

    // 当たれば死ぬ。外れたら冷や汗 (確率 0 = 危なくない所なので何も出さない)
    private static bool Roll(PlayerControl p, int percent)
    {
        if (percent <= 0) return false;
        if (Random.Range(0, 100) < percent) return true;
        if (!p.AmOwner) return false; // 冷や汗は本人の画面だけ
        ChickenFx.Sweat(p);
        MoreRolesPlus.Fx.Hearing.Self("chicken_sweat", 0.6f);
        return false;
    }

    internal void OmenForTest(PlayerControl p)
    {
        if (PortKit.Alive(p) && _omenAt < 0f) Omen(p);
    }

    private void Omen(PlayerControl p)
    {
        _omenAt = Time.time;
        _frozen = p.PlayerId;
        ChickenFx.Freeze(p);
        ChickenFx.Tremble(p);
        MoreRolesPlus.Fx.Hearing.At("chicken_tremble", p, 8f, 0.7f);
        OmenCall.SendAs(p, 0);
    }

    internal void EndOmen()
    {
        if (_omenAt < 0f) return;
        _omenAt = -1f;
        ChickenFx.Thaw(_frozen);
    }

    // 震え始めたことをほかの人へ (受け手は送り主の体を震わせるだけ)
    private static readonly Net.RemoteCall<byte> OmenCall = new("Chicken.Omen", Net.Route.Anyone,
        (w, _) => w.Write((byte)0), r => r.ReadByte(),
        (sender, _) => { if (sender && !MeetingHud.Instance) { ChickenFx.Tremble(sender); MoreRolesPlus.Fx.Hearing.At("chicken_tremble", sender, 8f, 0.7f); } }, perSecond: 4);
}
