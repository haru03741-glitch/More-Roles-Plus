using System;
using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Roles;

public enum AbilityTarget : byte
{
    Self,   // 狙い無し。押した人の端末ですぐ効く (他の人に知らせる時は役職が自分で電文を送る)
    Player, // 近くの人を狙う。ホストが確かめてから全員の端末で OnUsed が呼ばれる
    Pick,   // 押すと人を選ぶ画面 (PlayerPicker) が開き、選んだ人を狙う (距離は見ない)。ホストが確かめてから全員の端末で OnUsed が呼ばれる
    Meeting, // 会議中に名札を押すと ✓/✗ の隣に出るボタンで人を選ぶ。ホストが確かめてから全員の端末で OnUsed が呼ばれる
}

// 能力 1 つ (ボタン 1 つ)。役職の OnAssigned の中で作る:
//   AddAbility(new Ability(new Text("Demolisher.Hammer"), "hammer")
//   {
//       Cooldown = () => SmashCooldown,
//       MaxUses = () => SmashUses,
//       OnUse = () => Terrain.TerrainApi.Hammer().Ok,
//   });
// 待ち時間・回数・狙いの条件は、ホストが客の依頼を確かめる時にも使うので設定値だけから決める (その端末の状態を見ない)。
// 待ち時間は本編の能力と同じく、試合の始めと会議の後に最初から数え直し、動けない間は止まる。
public sealed class Ability
{
    public readonly Text Label;
    public readonly string Icon;

    public AbilityTarget Target { get; init; }

    // 待ち時間 (秒・null = 無し)
    public Func<float> Cooldown { get; init; }

    // 効果の長さ (秒・null = 無し)。使ってから効果の間はボタンに残りを出し、切れてから待ち時間を始める (会議で切れる)
    public Func<float> Duration { get; init; }

    // 効果が切れた時 (使った人の端末で)。会議・死亡でも呼ぶが、役職が外れる・試合が終わる時は呼ばないので、
    // 効果で変えた物は役職の寿命 (Lifespan) にも片付けを付けておく
    public Action OnEnd { get; init; }

    // 効果の間にもう一度押すと効果を途中で終える (押した時に OnCancel、その後 OnEnd)。CancelLabel = 効果の間のボタンの名前
    public bool Cancellable { get; init; }
    // 本人が動けない間 (別の物を操っている間など) も押せる
    public bool WhileStill { get; init; }
    public Action OnCancel { get; init; }
    public Text? CancelLabel { get; init; }
    public Func<bool> CanCancel { get; init; } // 途中で終えられるか (null = いつでも)

    // 効果を今終える (使った人の端末で・OnEnd が呼ばれる)
    public void EndEffect()
    {
        if (BotEffectUntil >= 0f) { Abilities.EndBotEffect(this); return; }
        Button?.CancelEffect(false);
    }

    public bool InEffect => (Button != null && Button.InEffect) || BotEffectUntil >= 0f;

    // 効果の残りを延ばす (使った人の端末で・効果の間だけ)
    public void ExtendEffect(float seconds)
    {
        if (BotEffectUntil >= 0f) { BotEffectUntil += seconds; return; }
        Button?.ExtendEffect(seconds);
    }

    // ボット (ホストが動かすダミー) が使った効果の切れる時刻 (-1 = 効果の間でない)。ボットにはボタンが無いので時刻で持つ
    internal float BotEffectUntil = -1f;

    // 使える回数 (null か 0 以下 = 何回でも)
    public Func<int> MaxUses { get; init; }

    // Meeting: 1 回の会議で使える回数 (0 = 何回でも)
    public int UsesPerMeeting { get; init; }

    // Meeting: ゲッサーと同じく、撃ってはいけない相手 (IGuessBlock) を狙えない
    public bool GuessLike { get; init; }

    // ホストが通した時には回数を減らさない (OnUsed の先で決めた時に Abilities.SpendConfirmed で減らす。選ぶ画面を閉じたら減らない)
    public bool SpendOnConfirm { get; init; }

    // Meeting: 自分の名札にだけボタンを出す (自分に使う会議の能力。OnUsed の相手は自分)
    public bool MeetingSelf { get; init; }

    // Meeting: 生きている人も死んだ人も狙える
    public bool MeetingAnyLife { get; init; }

    // Player の届く距離 (0 = 部屋の設定のキルの距離)
    public float Range { get; init; }

    // Player: ベントの中に隠れている人も狙える (原作のオボルスの「隠れている人を倒せる」設定)
    public Func<bool> TargetHiding { get; init; }

    // Player / Pick / Meeting: 狙ってよい相手か (使う人, 相手)。null = 生きている誰でも
    public Func<PlayerControl, PlayerControl, bool> CanTarget { get; init; }

    // 今使えるか (null = いつでも)。false の間はボタンを暗くして押せない (封印中・条件が揃わない時など)。ホストも確かめる
    public Func<bool> Usable { get; init; }

    internal bool Locked
    {
        get
        {
            try { return Usable != null && !Usable(); }
            catch (Exception e) { Plugin.Logger.LogError($"{Role?.Id} ability usable: {e}"); return true; }
        }
    }

    // Self: 押した時 (自分の端末)。true = 使えた (待ち時間と回数を使う)
    public Func<bool> OnUse { get; init; }

    // Self: 物を置く能力。1 回目に押すと置く物の形が前に出て、もう一度押すとそこへ置く (Placement.cs)。
    // 置く能力の間 (PlaceSpec.When) は OnUse を使わない
    public PlaceSpec Place { get; init; }

    // Self: 押すと誰に効くかを縁取りで見せる時、その相手 (自分の端末・0.1 秒ごと)。null = 縁取りなし
    public Func<PlayerControl> ShowAim { get; init; }

    // Self の長押し: 押している間は HoldMin から 1 秒に 1 ずつ溜まって HoldMax で止まり、離した時に OnHold (溜めた値)。
    // true = 使えた。OnHold がある能力は OnUse を使わない。ボタンの数の欄に溜めた値を出す
    public Func<float> HoldMin { get; init; }
    public Func<float> HoldMax { get; init; }
    public Func<float, bool> OnHold { get; init; }

    // Player / Pick / Meeting: ホストが通した後に全員の端末で (使う人, 相手)
    public Action<PlayerControl, PlayerControl> OnUsed { get; init; }

    // 試合の始めと会議の後は待ち時間から始める
    public bool CooldownAtStart { get; init; } = true;

    // Player: 死んだ人 (幽霊) を狙う / 壁越しでも狙える
    public bool TargetDead { get; init; }
    public bool IgnoreWalls { get; init; }

    // 死んでいる間だけ使える (幽霊の能力)。生きている間はボタンが出ない
    public bool Ghost { get; init; }

    // 時戻しで回数と待ち時間を戻さない (時戻しの能力そのもの)
    public bool KeepOnRewind { get; init; }

    // PC ではマウスで操作する (構える・撃つ・投げる)。右下にボタンを出さず、待ち時間は手元に出す。スマホはボタンを出す
    public bool PcMouse { get; init; }

    // ボタンを離した時でなく押した瞬間に OnUse を呼ぶ (押したままの指をそのまま次の操作に使う能力)
    public bool ClickOnPress { get; init; }

    public RoleBase Role { get; private set; }
    public int Index { get; private set; }

    // 残りの回数 (-1 = 何回でも)。Player の能力は全員の端末で同じ数になる
    public int UsesLeft { get; private set; } = -1;

    internal ModButton Button;
    internal PlayerControl Aim;   // 自分の端末で今狙っている相手
    internal long PendingUntil;   // ホストの返事待ち (この時刻まで押し直さない)
    internal long HostLastMs;     // ホストが最後に通した時刻 (ホストの判定だけが使う)
    internal Il2CppSystem.Nullable<Color> OutlineOn; // 縁取りの色 (最初に狙った時に 1 回だけ作る)
    private int MeetingUses, MeetingUsesGen;      // この会議で使った回数 (MeetingUsesGen が今の会議の番号の時だけ有効)

    // この会議 (会議の外の能力では今のターン) で使った回数。時戻しは記録の時の値へ戻す
    internal int TurnUses
    {
        get => MeetingUsesGen == MeetingAbilities.Gen ? MeetingUses : 0;
        set { MeetingUsesGen = MeetingAbilities.Gen; MeetingUses = value; }
    }

    // この会議であと何回使えるか (-1 = 何回でも)
    internal int MeetingLeft => UsesPerMeeting <= 0 ? -1 : Math.Max(UsesPerMeeting - TurnUses, 0);

    public Ability(Text label, string icon)
    {
        Label = label;
        Icon = icon;
    }

    internal void Bind(RoleBase role, int index)
    {
        Role = role;
        Index = index;
        int max = MaxUses?.Invoke() ?? 0;
        UsesLeft = max > 0 ? max : -1;
        // 割り当ては始めの演出の前なので、ここから数えればホストの判定は本人のボタンより緩い側にずれる
        HostLastMs = CooldownAtStart ? Environment.TickCount64 : long.MinValue / 2;
    }

    internal float CooldownSeconds => Math.Max(Cooldown?.Invoke() ?? 0f, 0f);

    // ホストの判定で待ち時間の間か (自分の道で能力を使うボットにも本人のボタンと同じ待ち時間を守らせる)
    internal bool HostCooling(PlayerControl user) =>
        (Environment.TickCount64 - HostLastMs) / 1000f < CooldownSeconds && !Dev.DevCooldown.Skips(user);

    internal void Spend()
    {
        if (UsesLeft > 0) UsesLeft--;
        if (Target == AbilityTarget.Meeting || UsesPerMeeting > 0) TurnUses++;
        Button?.SetUses(UsesLeft);
    }

    // 時戻し: 残りの回数を記録の時の値へ
    internal void RestoreUses(int left)
    {
        if (UsesLeft == left) return;
        bool wasOut = UsesLeft == 0;
        UsesLeft = left;
        Button?.SetUses(UsesLeft);
        // 使い切りで押せなくした自分に使う能力は、回数が戻ったら押せる形へ戻す (人を狙う能力は狙いの走査が毎回決める)
        if (Target != AbilityTarget.Player && Target != AbilityTarget.Pick && Button != null && (wasOut || UsesLeft == 0))
            Button.SetUsable(UsesLeft != 0);
    }
}

// 能力を動かす所。自分の能力のボタン・狙い (FixedUpdate) と、Player の能力の依頼 (客 → ホスト → 全員)
internal static class Abilities
{
    private const float DistanceSlack = 1f;   // 通信の遅れで相手が動いた分の余裕
    // 待ち時間の確かめの余裕 (秒)。通信の遅れは待ち時間の長さによらないので割合でなく秒で取る
    private const float CooldownSlack = 1.5f;
    private const int PendingMs = 1500;       // ホストの返事を待つ間は押し直さない
    private const int ScanEvery = 5;          // 狙う相手を探し直す間隔 (FixedUpdate の回数・0.1 秒)

    private static RoleBase _local;
    private static int _scan;
    private static Il2CppSystem.Nullable<Color> _outlineOff;

    // 確かめ用: ホストが最後に断った理由
    internal static string LastRefusal = "-";

    internal static IReadOnlyList<Ability> Local => _local != null ? _local.Abilities : Array.Empty<Ability>();

    internal static void OnAssigned(RoleBase role)
    {
        if (!role.IsLocal || role.Abilities.Count == 0) return;
        _local = role;
        EnsureButtons();
    }

    internal static void Clear()
    {
        Placement.Cancel();
        if (_local != null)
            foreach (var a in _local.Abilities) SetAim(a, null);
        _local = null;
        LastRefusal = "-";
    }

    // ボタンを作る (HUD がまだ無くて作れなかった物は、次に HUD が出た時に作り直す)
    internal static void EnsureButtons()
    {
        var role = _local;
        if (role == null || role.Lifespan == null || role.Lifespan.IsDead) return;
        foreach (var a in role.Abilities)
        {
            if (a.Button != null || a.Target == AbilityTarget.Meeting) continue; // 会議の能力は名札に出す (MeetingAbilities)
            var ab = a;
            a.Button = ModButton.Create(role.Lifespan, ButtonIcons.Get(a.Icon), a.Label, a.CooldownSeconds, () => Click(ab));
            if (a.Button == null) continue;
            if (a.OnHold != null) a.Button.SetHold(a.HoldMin, a.HoldMax, v => Released(ab, v), new Text("Ability.Hold"));
            a.Button.ResetOnShow = a.CooldownAtStart;
            a.Button.Effect = a.Duration;
            a.Button.OnEffectEnd = a.OnEnd;
            if (a.Cancellable) a.Button.SetCancel(a.OnCancel, a.CancelLabel?.ToString(), a.CanCancel);
            a.Button.SetUses(a.UsesLeft);
            a.Button.SetUsable(a.Target != AbilityTarget.Player && a.UsesLeft != 0);
            if (a.Ghost) a.Button.SetGhost(true);
            if (a.PcMouse) a.Button.HideOnPc();
            if (a.ClickOnPress) a.Button.ClickOnPress();
            if (a.CooldownAtStart) a.Button.StartCooldown();
        }
    }

    private static bool Click(Ability a)
    {
        if (Placement.Aiming && !Placement.Active(a)) Placement.Cancel(); // 別の能力を押したら置くのをやめる
        if (a.UsesLeft == 0 || a.MeetingLeft == 0 || a.Locked) return false; // UsesPerMeeting: 会議の間の回数 (会議の外の能力では 1 ターンの回数)
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.Data == null || lp.Data.IsDead != a.Ghost || Captive.Is(lp.PlayerId) || (!a.WhileStill && !lp.CanMove)) return false;
        if (a.Target == AbilityTarget.Self)
        {
            if (a.OnHold != null) return true; // 長押しの能力は押せるかだけを返す (ボタンが溜め始め、離した時に Released)
            if (Placement.Active(a))
            {
                if (lp.inVent || lp.onLadder || lp.inMovingPlat) return false;
                // 船をスケルドへ替えている間は置けない (戻った時に、元のマップの同じ座標へ残ってしまう)
                if (Flight.ShipSwap.Active && !a.Place.Away) { Placement.Cancel(); PortKit.Notice(new Text("ShipSwap.NoPlace").ToString()); return false; }
                if (!Placement.Press(a, lp)) return false;
            }
            else if (a.OnUse == null || !a.OnUse()) return false;
            a.Spend();
            if (a.UsesLeft == 0) a.Button?.SetUsable(false);
            return true;
        }
        long now = Environment.TickCount64;
        if (a.Target == AbilityTarget.Pick)
        {
            if (now < a.PendingUntil) return false;
            PlayerPicker.Open(info => !info.IsDead && info.PlayerId != lp.PlayerId && info.Object && (a.CanTarget == null || a.CanTarget(lp, info.Object)),
                id => PickChosen(a, id));
            return false;
        }
        var target = a.Aim;
        if (target is null || !target || now < a.PendingUntil) return false;
        a.PendingUntil = now + PendingMs;
        a.Button?.SetUsable(false);
        // 待ち時間はホストが通した時 (Apply) に始める。ホスト自身なら Send の中で手元で判定する
        Request.Send(((byte)a.Index, target.PlayerId));
        return false;
    }

    // 長押しの能力のボタンを離した (自分の端末)。溜めている間に死んだ・動けなくなった時は使わない
    private static bool Released(Ability a, float value)
    {
        if (a.UsesLeft == 0) return false;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.Data == null || lp.Data.IsDead || !lp.CanMove || MeetingHud.Instance) return false;
        if (!a.OnHold(value)) return false;
        a.Spend();
        if (a.UsesLeft == 0) a.Button?.SetUsable(false);
        return true;
    }

    // ---- ボット (ホストが動かすダミー) の能力 ----

    private static readonly List<Ability> BotEffects = new();

    // ボットに能力を使わせる (ホストだけ)。Self = その場で OnUse (効果の長さは時刻で数える)・長押しは hold 秒溜めた扱い・
    // 人を狙う能力 = 本人が押した時と同じくホストの確かめを通す。断った理由を返す (null = 使えた/確かめに回した)
    internal static string UseAs(PlayerControl user, int index, byte targetId, float hold = -1f)
    {
        if (!AmongUsClient.Instance || !AmongUsClient.Instance.AmHost || !Dev.Dummy.Owns(user)) return "not a bot";
        var role = RoleState.Of(user);
        if (role == null || index < 0 || index >= role.Abilities.Count) return "ability";
        var a = role.Abilities[index];
        if (a.Target != AbilityTarget.Self)
        {
            // 待ち時間の間はホストの確かめに回さない (断られるたびに警告を出すので)
            if (a.Target != AbilityTarget.Meeting && (Environment.TickCount64 - a.HostLastMs) / 1000f < a.CooldownSeconds && !Dev.DevCooldown.Skips(user)) return "cooldown";
            string before = LastRefusal;
            HostUse(user, (byte)index, targetId);
            return ReferenceEquals(before, LastRefusal) ? null : LastRefusal;
        }
        if (a.UsesLeft == 0) return "no uses";
        if (a.MeetingLeft == 0 || a.Locked) return "locked";
        if (!user || user.Data == null || user.Data.IsDead != a.Ghost || Captive.Is(user.PlayerId)) return "user";
        if (a.InEffect)
        {
            // 効果の間にもう一度 = 途中で終える (本人がボタンを押し直したのと同じ)
            if (!a.Cancellable) return "in effect";
            a.OnCancel?.Invoke();
            EndBotEffect(a);
            return null;
        }
        if ((Environment.TickCount64 - a.HostLastMs) / 1000f < a.CooldownSeconds && !Dev.DevCooldown.Skips(user)) return "cooldown";
        if (a.OnHold != null)
        {
            float max = a.HoldMax?.Invoke() ?? 1f, min = a.HoldMin?.Invoke() ?? 0f;
            if (!a.OnHold(Math.Clamp(hold < 0f ? max : hold, min, max))) return "refused";
        }
        else if (Placement.Active(a))
        {
            if (user.inVent || user.onLadder || user.inMovingPlat || Flight.ShipSwap.Active || !Placement.DefaultSpot(a, user, out var spot)) return "no spot";
            if (a.Place.OnPlace == null || !a.Place.OnPlace(spot)) return "refused";
        }
        else if (a.OnUse == null || !a.OnUse()) return "refused";
        a.Spend();
        a.HostLastMs = Environment.TickCount64;
        float d = a.Duration?.Invoke() ?? 0f;
        if (d > 0f)
        {
            a.BotEffectUntil = Time.time + d;
            if (!BotEffects.Contains(a)) BotEffects.Add(a);
        }
        return null;
    }

    // 時戻し (ホスト): ボットが使っている途中の効果を打ち切る (人のボタンの RewindTo と同じく、終わりの成立はさせない)
    internal static void RewindBotEffects()
    {
        for (int i = BotEffects.Count - 1; i >= 0; i--)
            if (i < BotEffects.Count) ModButton.EndByRewind(BotEffects[i], EndBotEffect);
    }

    internal static void EndBotEffect(Ability a)
    {
        if (a.BotEffectUntil < 0f) return;
        a.BotEffectUntil = -1f;
        a.HostLastMs = Environment.TickCount64; // 待ち時間は効果が切れてから
        BotEffects.Remove(a);
        try { a.OnEnd?.Invoke(); }
        catch (Exception e) { Plugin.Logger.LogError($"{a.Role?.Id} bot ability end: {e}"); }
    }

    // 効果の切れ目 (本人のボタンと同じく会議・死亡・役職が外れた時も切る)
    private static void TickBots()
    {
        if (BotEffects.Count == 0) return;
        bool meeting = MeetingHud.Instance || ExileController.Instance;
        float now = Time.time;
        for (int i = BotEffects.Count - 1; i >= 0; i--)
        {
            if (i >= BotEffects.Count) continue;
            var a = BotEffects[i];
            var p = a.Role?.Player;
            bool gone = a.Role == null || a.Role.Lifespan == null || a.Role.Lifespan.IsDead || !p;
            if (gone) { a.BotEffectUntil = -1f; BotEffects.RemoveAt(i); continue; }
            if (meeting || now >= a.BotEffectUntil || p.Data == null || p.Data.IsDead != a.Ghost) EndBotEffect(a);
        }
    }

    // 毎 FixedUpdate。Player の能力がある時だけ、0.1 秒ごとに狙う相手を選び直す
    internal static void Tick()
    {
        TickBots();
        Placement.Tick(_local);
        var role = _local;
        if (role == null || ++_scan < ScanEvery) return;
        _scan = 0;
        var lp = role.Player;
        bool live = ModButton.HudShown && lp && lp.Data != null && !lp.Data.IsDead;
        bool ghost = ModButton.GhostShown && lp && lp.Data != null && lp.Data.IsDead;
        long now = Environment.TickCount64;
        foreach (var a in role.Abilities)
        {
            bool on = a.Ghost ? ghost : live;
            // 使えない間 (Usable が false・この会議/ターンの回数を使い切った) はボタンを暗くする
            if (a.Button != null) a.Button.SetLocked(on && (a.Locked || (a.UsesPerMeeting > 0 && a.MeetingLeft == 0)));
            if (a.Target == AbilityTarget.Pick && a.Button != null)
                a.Button.SetUsable(on && a.UsesLeft != 0 && now >= a.PendingUntil);
            if (a.ShowAim != null && a.Target == AbilityTarget.Self && a.Button != null)
            {
                SetAim(a, on && lp.CanMove && a.UsesLeft != 0 && !a.Button.Locked ? a.ShowAim() : null);
                continue;
            }
            if (a.Target != AbilityTarget.Player || a.Button == null) continue;
            var aim = on && lp.CanMove && !a.Button.Locked ? Targeting.ClosestPlayer(lp, Reach(a), a.CanTarget, a.TargetDead, a.IgnoreWalls, a.TargetHiding != null && a.TargetHiding()) : null;
            SetAim(a, aim);
            a.Button.SetUsable(aim is not null && a.UsesLeft != 0 && now >= a.PendingUntil);
        }
    }

    // キー (Menu.Keybinds) で i 番目のボタンを押す (右下に並んでいる能力のボタンの順)
    internal static void PressSlot(int i, KeyCode key = KeyCode.None)
    {
        var role = _local;
        if (role == null) return;
        foreach (var a in role.Abilities)
        {
            if (a.Button == null) continue;
            if (i-- == 0) { a.Button.Press(key); return; }
        }
    }

    // 人を選ぶ画面で選んだ (自分の端末)。待ち時間はホストが通した時 (Apply) に始める
    private static void PickChosen(Ability a, byte targetId)
    {
        long now = Environment.TickCount64;
        if (a.UsesLeft == 0 || now < a.PendingUntil) return;
        a.PendingUntil = now + PendingMs;
        a.Button?.SetUsable(false);
        Request.Send(((byte)a.Index, targetId));
    }

    // 会議の名札のボタンを押した (自分の端末)
    internal static void MeetingClick(Ability a, byte targetId)
    {
        long now = Environment.TickCount64;
        if (a.UsesLeft == 0 || a.MeetingLeft == 0 || now < a.PendingUntil) return;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.Data == null || lp.Data.IsDead) return;
        a.PendingUntil = now + PendingMs;
        Request.Send(((byte)a.Index, targetId));
    }

    private static float Reach(Ability a) => a.Range > 0f ? a.Range : KillAbility.Reach(a.Role);

    // 狙う相手の縁取り (相手が替わった時だけ書く)
    private static void SetAim(Ability a, PlayerControl aim)
    {
        var old = a.Aim;
        // ゲーム側の物の包みは取り出すたびに別の物になりうるので、同じ人かは番号で比べる
        if (old is null ? aim is null : aim is not null && old.PlayerId == aim.PlayerId) return;
        a.Aim = aim;
        if (old is not null && old && old.cosmetics)
            old.cosmetics.SetOutline(false, _outlineOff ??= new Il2CppSystem.Nullable<Color>(new Color(0f, 0f, 0f, 0f)));
        if (aim is not null && aim.cosmetics)
            aim.cosmetics.SetOutline(true, a.OutlineOn ??= new Il2CppSystem.Nullable<Color>(OutlineColor(a.Role.Color)));
    }

    // 役職の色 "#RRGGBB"
    private static Color OutlineColor(string hex)
    {
        if (hex == null || hex.Length < 7 || hex[0] != '#'
            || !uint.TryParse(hex.AsSpan(1, 6), System.Globalization.NumberStyles.HexNumber, null, out uint v))
            return new Color(1f, 1f, 1f, 1f);
        return new Color(((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f, 1f);
    }

    // ---- ホスト ----

    private static readonly RemoteCall<(byte ability, byte target)> Request = new("Ability.Request", Route.ToHost,
        (w, m) => { w.Write(m.ability); w.Write(m.target); },
        r => (r.ReadByte(), r.ReadByte()),
        (user, m) => HostUse(user, m.ability, m.target));

    private static readonly RemoteCall<(byte user, byte ability, byte target)> Used = new("Ability.Used", Route.HostToAll,
        (w, m) => { w.Write(m.user); w.Write(m.ability); w.Write(m.target); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadByte()),
        (_, m) => Apply(m.user, m.ability, m.target));

    private static void HostUse(PlayerControl user, byte index, byte targetId)
    {
        var target = GameData.Instance ? GameData.Instance.GetPlayerById(targetId)?.Object : null;
        var role = RoleState.Of(user);
        var a = role != null && index < role.Abilities.Count ? role.Abilities[index] : null;
        string why = Refuse(user, a, target);
        if (why != null)
        {
            LastRefusal = $"{(user ? user.PlayerId : -1)}#{index}->{targetId}: {why}";
            Plugin.Logger.LogWarning($"ability refused {LastRefusal}");
            if (why == VestRefusal) PortKit.HostShowGuard(user, target);
            return;
        }
        a.HostLastMs = Environment.TickCount64;
        Used.Send((user.PlayerId, index, targetId));
        Apply(user.PlayerId, index, targetId); // 配る電文は送った本人の手元では動かない
    }

    private const string VestRefusal = "vest";

    private static string Refuse(PlayerControl user, Ability a, PlayerControl target)
    {
        if (a == null || a.Target == AbilityTarget.Self) return "ability";
        bool meeting = a.Target == AbilityTarget.Meeting;
        if (AmongUsClient.Instance.IsGameOver || !ShipStatus.Instance) return "not now";
        var hud = MeetingHud.Instance;
        if (meeting ? !hud || hud.state is MeetingHud.MeetingStates.Results or MeetingHud.MeetingStates.Proceeding
                    : hud || ExileController.Instance) return "not now";
        if (!user || user.Data == null || user.Data.IsDead != a.Ghost || user.Data.Disconnected || Captive.Is(user.PlayerId)) return "user";
        if (!meeting && (user.inVent || user.inMovingPlat)) return "user busy";
        if (a.UsesLeft == 0) return "no uses";
        if (a.MeetingLeft == 0) return "no uses this meeting";
        if (a.Locked) return "locked";
        if (!target || (target == user) != a.MeetingSelf || target.Data == null || (!(meeting && a.MeetingAnyLife) && target.Data.IsDead != a.TargetDead) || target.Data.Disconnected) return "target";
        if (a.CanTarget != null && !a.CanTarget(user, target)) return "target not allowed";
        if (meeting && !a.MeetingSelf && (a.GuessLike || a.Role is IGuesser) && GuessKit.Blocked(user, target)) return "guess blocked";
        if (meeting) return null; // 会議の能力は距離と待ち時間を見ない
        // 生存者がベストを着ている間は、その人を狙う能力を通さない (原作の SurvivorEvents)
        // 幽霊の能力 (守り霊の「救う」) は助ける物なので止めない
        if (target != user && !a.Ghost && Neutral.Survivor.VestOn(target)) return VestRefusal;
        if (a.Target == AbilityTarget.Pick)
            return (Environment.TickCount64 - a.HostLastMs) / 1000f < a.CooldownSeconds - CooldownSlack && !Dev.DevCooldown.Skips(user) ? "cooldown" : null;
        if ((target.inVent && !(a.TargetHiding != null && a.TargetHiding())) || target.inMovingPlat) return "target busy";
        string far = Targeting.Unreachable(user, target, Reach(a) + DistanceSlack, a.IgnoreWalls);
        if (far != null) return far;
        if ((Environment.TickCount64 - a.HostLastMs) / 1000f < a.CooldownSeconds - CooldownSlack && !Dev.DevCooldown.Skips(user)) return "cooldown";
        return null;
    }

    // ホストが通した (全員の端末で)
    private static void Apply(byte userId, byte index, byte targetId)
    {
        var role = RoleState.Of(userId);
        if (role == null || index >= role.Abilities.Count) return;
        var a = role.Abilities[index];
        if (!a.SpendOnConfirm) a.Spend();
        if (role.IsLocal && a.Target == AbilityTarget.Meeting)
        {
            a.PendingUntil = 0;
            MeetingAbilities.Refresh();
        }
        if (role.IsLocal && a.Button != null)
        {
            a.PendingUntil = 0;
            a.Button.StartUsed();
            if (a.UsesLeft == 0) a.Button.SetUsable(false);
        }
        var target = GameData.Instance ? GameData.Instance.GetPlayerById(targetId)?.Object : null;
        if (a.OnUsed == null || !role.Player || !target) return;
        try { a.OnUsed(role.Player, target); }
        catch (Exception e) { Plugin.Logger.LogError($"{role.Id} ability #{index}: {e}"); }
    }

    // SpendOnConfirm の能力を、その先で決めた時に減らす (全員の端末で呼ぶ)
    internal static void SpendConfirmed(byte userId)
    {
        var role = RoleState.Of(userId);
        if (role == null) return;
        foreach (var a in role.Abilities)
        {
            if (!a.SpendOnConfirm) continue;
            a.Spend();
            if (!role.IsLocal) return;
            if (a.Target == AbilityTarget.Meeting) MeetingAbilities.Refresh();
            if (a.Button != null && a.UsesLeft == 0) a.Button.SetUsable(false);
            return;
        }
    }

    // 確かめ用: 人を狙う能力が誰も狙っていない理由 (狙いの走査と同じ条件を順に見る)
    private static string NoAimWhy(Ability a)
    {
        var lp = _local?.Player;
        if (!lp || lp.Data == null) return "no player";
        bool shown = a.Ghost ? ModButton.GhostShown : ModButton.HudShown;
        if (!shown || lp.Data.IsDead != a.Ghost) return $"off shown={shown} dead={lp.Data.IsDead}";
        if (!lp.CanMove) return "cannot move";
        if (a.Button != null && a.Button.Locked) return "locked";
        var sb = new System.Text.StringBuilder();
        Vector2 me = lp.GetTruePosition();
        float reach = Reach(a);
        var all = GameData.Instance.AllPlayers;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p == null || p.PlayerId == lp.PlayerId) continue;
            var pc = p.Object;
            string why = p.Disconnected ? "gone" : p.IsDead != a.TargetDead ? "dead" : !pc ? "no object"
                : pc.inVent ? "vent" : pc.inMovingPlat ? "plat" : !a.TargetDead && !pc.Visible ? "invisible"
                : Vector2.Distance(me, pc.GetTruePosition()) >= reach ? $"far {Vector2.Distance(me, pc.GetTruePosition()):0.0}/{reach:0.0}"
                : a.CanTarget != null && !a.CanTarget(lp, pc) ? "filter"
                : !a.IgnoreWalls && PhysicsHelpers.AnythingBetween(me, pc.GetTruePosition(), Constants.ShipAndObjectsMask, false) ? "wall" : "ok";
            sb.Append($"{p.PlayerId}:{why} ");
        }
        return sb.ToString().TrimEnd();
    }

    // 確かめ用の一覧 (press = 押す番号・-1 で押さない)
    internal static string Probe(int press)
    {
        var list = Local;
        var sb = new System.Text.StringBuilder($"role={_local?.Id ?? "-"} n={list.Count}");
        for (int i = 0; i < list.Count; i++)
        {
            var a = list[i];
            string aim = a.Aim is not null && a.Aim ? a.Aim.PlayerId.ToString() : "-";
            sb.Append($" #{i}={a.Label}/{a.Target} uses={a.UsesLeft} cd={a.CooldownSeconds:0.#} aim={aim} button=[{(a.Button != null ? a.Button.Describe() : "none")}]");
            if (a.Target == AbilityTarget.Player && aim == "-") sb.Append($" noAim=[{NoAimWhy(a)}]");
        }
        if (press >= 0 && press < list.Count && list[press].Button != null)
        {
            list[press].Button.Press();
            sb.Append($" pressed=#{press} -> [{list[press].Button.Describe()}]");
        }
        sb.Append($" hostRefused=[{LastRefusal}]");
        return sb.ToString();
    }
}

// 能力ボタンを作れなかった時 (HUD がまだ無かった) に、HUD が出たら作り直す
[HarmonyPatch(typeof(HudManager), nameof(HudManager.SetHudActive), typeof(PlayerControl), typeof(RoleBehaviour), typeof(bool))]
internal static class AbilityHudPatch
{
    public static void Postfix(bool isActive)
    {
        if (isActive) Abilities.EnsureButtons();
    }
}
