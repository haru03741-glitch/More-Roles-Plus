// Ported from https://github.com/TeamUchuaddon/UchuAddon UchuAddon/Scripts/Role/Neutral/Tuna.cs (TunaModiU; role idea and logic)
// The role is credited by UchuAddon to SuperNewRoles https://github.com/ykundesu/SuperNewRoles
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles.Addons;

// マグロ (アドオン): 止まっていると死ぬ。常時 = 続けて止まれる時間・累計 = 止まった時間の合計。
// 試合の始めと会議の後は少しの間タイマーが止まる。名前の横に死ぬまでの秒が出る (本人にだけ)
public sealed class TunaMod : AddonBase
{
    public override string Color => "#ABF5FF";
    public override Text Name => new("TunaMod.Name");
    public override string Reading => "まぐろ";
    public override Text Blurb => new("TunaMod.Blurb");
    public override string Origin => "SNR";

    public static readonly ChoiceOpt Mode = new("TunaMod.Mode", 0, new Text("TunaMod.Mode.Usually"), new Text("TunaMod.Mode.Total"));
    public static readonly FloatOpt UsuallyStop = new("TunaMod.UsuallyStop", 3f, 1f, 10f, 1f, "s") { When = () => Mode.Value == 0 };
    public static readonly FloatOpt TotalStop = new("TunaMod.TotalStop", 20f, 2.5f, 60f, 2.5f, "s") { When = () => Mode.Value == 1 };
    public static readonly BoolOpt MeetingReset = new("TunaMod.MeetingReset", false) { When = () => Mode.Value == 1 };
    public static readonly FloatOpt MeetingStop = new("TunaMod.MeetingStop", 10f, 1f, 10f, 1f, "s");
    public static readonly BoolOpt CountInTask = new("TunaMod.CountInTask", false);

    private readonly Tracked<float> _left = new(-1f), _total = new(-1f);
    private float _grace = 10f;
    private bool _counting;
    private int _warnSec = -1;
    private Vector2 _at;
    private bool _hasAt;

    private void OnMeetingStart(MeetingStartEvent e)
    {
        _counting = false;
        _grace = MeetingStop;
        if (MeetingReset) _total.Value = TotalStop;
    }

    private void OnMeetingEnd(MeetingEndEvent e)
    {
        _counting = false;
        _grace = MeetingStop;
        _hasAt = false;
        if (MeetingReset) _total.Value = TotalStop;
    }

    private bool _died, _wasDead;

    // 泳ぎが得意: 水の中でも歩きと同じ速さで泳ぎ、溺れない
    public override void OnAssigned() => CrewTraits.Set(PlayerId, CrewTraits.Trait.Fin, () => !Lifespan.IsDead); // 役職が外れたら効かない

    private void Die()
    {
        if (_died) return;
        _died = true;
        Plugin.Logger.LogInfo($"[Tuna] {PlayerId} stopped too long at {Player.GetTruePosition().x:0.00},{Player.GetTruePosition().y:0.00}");
        PortKit.Suicide(Player);
    }

    // 操縦席・化物・映像の間は、体が止まっているのは本人のせいではない
    private bool CanMove() => !Flight.Battle.Away(Player)
        && (IsLocal ? Player.CanMove || (CountInTask && Minigame.Instance) : Dev.BotRules.CanStir(Player) && (CountInTask || !Dev.DummyBrain.AtConsole(PlayerId)));

    private HudReadout _readout;

    [DrivenOnly]
    public override void OnFixedUpdate()
    {
        if (Dev.BotRules.Idle(PlayerId)) return;
        if (_left < 0f) _left.Value = UsuallyStop;
        if (_total < 0f) _total.Value = TotalStop;
        if (IsLocal) ShowReadout();
        bool alive = PortKit.Alive(Player);
        // 時戻し・蘇生で生き返ったら、止まっていた時間を数え直し、もう一度死ねるようにする
        if (!alive) _wasDead = true;
        else if (_wasDead)
        {
            _wasDead = _died = _counting = _hasAt = false;
            _left.Value = UsuallyStop;
            _total.Value = TotalStop;
            _grace = MeetingStop;
        }
        float dt = Time.fixedDeltaTime;
        if (!_counting && !MeetingHud.Instance && !ExileController.Instance)
        {
            _grace -= dt;
            if (_grace <= 0f) _counting = true;
        }
        if (!_counting || !alive || !CanMove() || MeetingHud.Instance || ExileController.Instance) return;
        Vector2 now = Player.GetTruePosition();
        if (!_hasAt) { _at = now; _hasAt = true; }
        bool still = (now - _at).magnitude < 0.001f && !Terrain.CrewSwim.IsSwimming(Player); // 泳いでいる間は流されて動いている
        _at = now;
        if (Mode.Value == 1)
        {
            if (still && (_total.Value -= dt) <= 0f) Die();
            return;
        }
        if (!still) { _left.Value = UsuallyStop; return; }
        if ((_left.Value -= dt) <= 0f) Die();
    }

    // 死ぬまでの秒は画面の下の札とゲージに出す (元は名前の横の字)
    private void ShowReadout()
    {
        _readout ??= new HudReadout(Lifespan, UI.RoleArt.Own(Id), new Color32(171, 245, 255, 255));
        if (!PortKit.Alive(Player)) { _readout.Set(false); return; }
        if (!_counting) { _readout.Set(true, null, 1f); return; }
        float t = Mode.Value == 1 ? _total.Value : _left.Value;
        float max = Mode.Value == 1 ? TotalStop : UsuallyStop;
        CountdownWarn.Tick(ref _warnSec, t, 3);
        _readout.Set(true, $"<color={(t > 1f ? "#FFFF00" : "#FF0000")}>{t:0.0}s</color>", max > 0f ? t / max : -1f);
    }
}
