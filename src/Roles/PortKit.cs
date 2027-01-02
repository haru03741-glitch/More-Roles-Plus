using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 他の mod から移した役職が共通で使う小物: ホストでのキル・自決の依頼・陣営の見分け・自分だけへの知らせ
public static class PortKit
{
    // 陣営の判定で「インポスター」と出る役職 (狼憑き)。シェリフなどの判定が見る
    public interface IAppearsImpostor { }

    // 恋人の印 (ラバーズのアドオン)。シェリフなどの判定が見る
    public interface ILovers { }

    public static bool IsLover(PlayerControl p)
    {
        if (!p) return false;
        foreach (var a in RoleState.AddonsOf(p.PlayerId))
            if (a is ILovers) return true;
        return false;
    }

    private static bool AmHost => AmongUsClient.Instance && AmongUsClient.Instance.AmHost;

    // 倒し方の種類。Slash〜Heat は体で受ける物理の一撃で、頑丈な役職 (Duel.ITough = サムライ) は即死せず体力で受ける。
    // それ以外は誰でも倒れる。倒す口 (HostKill / HostVanish / HostAbilityKill) は必ずこれを渡す
    public enum Harm : byte
    {
        Slash = 0,   // 斬 (刃物・普通のキル)
        Blunt = 1,   // 打 (掴む・叩く・突き落とす)
        Bullet = 2,  // 弾 (銃)
        Blast = 3,   // 爆 (爆発)
        Heat = 4,    // 熱 (火・光線)
        Curse = 16,  // 呪い (今は誰でも倒れる・サムライが斬る形は未定)
        Fated = 17,  // 体で受けられない死 (推測・追放・自決・時間切れ・後追い)
    }

    public static bool Physical(Harm h) => h <= Harm.Heat;

    // その攻撃の種類では倒れない人 (役職が登録する・ホストの端末で聞く)。理由を返す (倒れるなら null)
    private static readonly System.Collections.Generic.List<System.Func<PlayerControl, Harm, string>> Wards = new();
    internal static void AddWard(System.Func<PlayerControl, Harm, string> ward) { if (!Wards.Contains(ward)) Wards.Add(ward); }

    internal static string Warded(PlayerControl target, Harm harm)
    {
        for (int i = 0; i < Wards.Count; i++)
        {
            string why = Wards[i](target, harm);
            if (why != null) return why;
        }
        return null;
    }

    // 頑丈な役職が体で受けた物理の一撃 1 回で減る体力 (体力 100 の半分。2 回で倒れる)
    internal const int ToughDamage = 50;

    // 頑丈な役職が体で受ける一撃か
    private static bool TakesHit(PlayerControl killer, PlayerControl target, Harm harm) =>
        Physical(harm) && killer && killer.PlayerId != target.PlayerId && Duel.Tough(target);

    // ホストの端末でだけ: killer が target を倒す (全員の画面で本編のキル)。
    // 能力の OnUsed は全員の端末で呼ばれるので、そこからそのまま呼んでよい。
    // 自決でなければキルを防ぐ役職 (BeforeMurderEvent) に先に聞く。倒せたら true。
    // 頑丈な役職への物理の一撃は体力を減らして吹き飛ばすだけ (0 になった一撃で倒れる)
    public static bool HostKill(PlayerControl killer, PlayerControl target, Harm harm)
    {
        if (!AmHost || HostBarred || InMeeting || !killer || !target || target.Data == null || target.Data.IsDead) return false;
        if (Warded(target, harm) != null) return false;
        if (TakesHit(killer, target, harm))
        {
            Duel.HostSmash(killer, target, ToughDamage);
            return target.Data.IsDead;
        }
        if (killer.PlayerId != target.PlayerId && BeforeMurderEvent.Ask(killer, target) != null) return false;
        killer.RpcMurderPlayer(target, true);
        return true;
    }

    // ホストの端末でだけ: HostKill と同じだが、会議・追放の最中は死体を残さずに倒す。会議の画面は作った時の生死で名札を作るので、
    // その後の普通のキルでは名札が生きたまま残って投票が締まらず、会議の片付けの後に死体も残る (HostVanish は名札にも死を入れる)
    public static void HostKillAnytime(PlayerControl killer, PlayerControl target, Harm harm)
    {
        if (!InMeeting) { HostKill(killer, target, harm); return; }
        if (!AmHost || HostBarred || !killer || !target || target.Data == null || target.Data.IsDead) return;
        if (Warded(target, harm) != null) return;
        if (killer.PlayerId != target.PlayerId && BeforeMurderEvent.Ask(killer, target) != null) return;
        HostVanish(killer, target, harm);
    }

    // ホストの端末でだけ: キルを防ぐ役職に聞き終えた後で倒す (演出の間を置いてから倒す時)。頑丈な役職は HostKill と同じく体で受ける
    public static void HostKillAsked(PlayerControl killer, PlayerControl target, Harm harm)
    {
        if (!AmHost || HostBarred || InMeeting || !killer || !target || target.Data == null || target.Data.IsDead) return;
        if (Warded(target, harm) != null) return;
        if (TakesHit(killer, target, harm)) { Duel.HostSmash(killer, target, ToughDamage); return; }
        killer.RpcMurderPlayer(target, true);
    }

    // ホストの端末でだけ: その人が自分で死ぬ。本人の時間切れの知らせが会議の始まりとすれ違って届いた時は、会議の中の倒し方にする
    public static void HostSuicide(PlayerControl p) => HostKillAnytime(p, p, Harm.Fated);

    // 会議か追放の最中か。この間に普通のキルをすると、名札が生きたまま残って投票が締まらず、死体も残る。
    // 客が会議の始まりを知る前に頼んだキルと、会議の前に予約したキルは、本編のキルと同じくここで止める
    private static bool InMeeting => MeetingHud.Instance || ExileController.Instance;

    // ホストの端末でだけ: killer が target を死体を残さずに倒す (吹き飛ばす・打ち上げるなど)。killer == target なら自決。
    // 全員の端末で本編の追放の死に方を借り、倒された出来事 (PlayerMurderedEvent) を起こす
    public static void HostVanish(PlayerControl killer, PlayerControl target, Harm harm)
    {
        if (!AmHost || HostBarred || !killer || !target || target.Data == null || target.Data.IsDead) return;
        if (killer.PlayerId != target.PlayerId && Warded(target, harm) != null) return;
        if (TakesHit(killer, target, harm))
        {
            Duel.HostSmash(killer, target, ToughDamage, vanish: true);
            return;
        }
        VanishCall.Send((killer.PlayerId, target.PlayerId));
        OnVanish(killer.PlayerId, target.PlayerId);
    }

    // 死体を残さずに倒している最中の人 (追放の出来事を起こさない印)
    internal static int Vanishing = -1;

    private static readonly RemoteCall<(byte killer, byte target)> VanishCall = new("PortKit.Vanish", Route.HostToAll,
        (w, m) => { w.Write(m.killer); w.Write(m.target); }, r => (r.ReadByte(), r.ReadByte()),
        (_, m) => OnVanish(m.killer, m.target));

    private static void OnVanish(byte killerId, byte targetId)
    {
        var killer = ById(killerId);
        var target = ById(targetId);
        if (!target || target.Data == null || target.Data.IsDead) return;
        Vanishing = target.PlayerId;
        try { target.Exiled(); }
        finally { Vanishing = -1; }
        if (MeetingHud.Instance)
        {
            MeetingDeath(target);
            // 本編の Exiled は死んだ本人の HUD (タスク欄・幽霊のボタン) を出し直す。会議の初めに隠す処理は会議の途中で死んだ時には
            // 走らないので、隠さないと会議の画面の上にタスク欄が出たままになる。会議の後は本編が出し直す
            if (target.AmOwner) HideDeadHud();
        }
        MatchLog.OnMurder(killer, target);
        if (RoleState.Any || GhostRoles.On)
            Events<PlayerMurderedEvent>.Run(new PlayerMurderedEvent { Killer = killer ? killer : target, Target = target });
    }

    // 会議中に死んだ本人の HUD を隠す。客ではこの後にホストから幽霊の役職が届き、本編が役職を付ける時に HUD を出し直すので
    // 役職が付いた後にも呼ぶ (MeetingGhostHudPatch)
    internal static void HideDeadHud()
    {
        if (MeetingHud.Instance && Vanilla.Hud is { } hud) hud.SetHudActive(false);
    }

    // 会議中に死んだ人を名札に反映する: 死んだ印を付け、その人への票とその人の票を外す。ホストは投票が揃ったかを見直す
    internal static void MeetingDeath(PlayerControl target)
    {
        var mh = MeetingHud.Instance;
        foreach (var pva in mh.playerStates)
        {
            if (!pva) continue;
            if (pva.PlayerId.Value == target.PlayerId)
            {
                pva.SetDead(true);
                if (pva.Overlay) pva.Overlay.gameObject.SetActive(true);
                if (pva.DidVote) pva.UnsetVote();
            }
            else if (pva.DidVote && pva.VotedForId.Value == target.PlayerId)
            {
                pva.UnsetVote();
                // 自分の票だったら選び直せるように戻す
                var lp = PlayerControl.LocalPlayer;
                if (lp && pva.PlayerId.Value == lp.PlayerId) mh.ClearVote(pva.PlayerId, false);
            }
        }
        if (AmHost) mh.CheckForEndVoting();
    }

    // 持ち主の端末から: その人を死なせる (ホストへ頼む)。ホストが動かすボットならホストの端末から。body = false なら死体を残さない
    public static void Suicide(PlayerControl who, bool body = true) => SuicideCall.SendAs(who, body ? (byte)0 : (byte)1);

    private static readonly RemoteCall<byte> SuicideCall = new("PortKit.Suicide", Route.ToHost,
        (w, kind) => w.Write(kind), r => r.ReadByte(),
        (sender, kind) =>
        {
            if (kind == 1) HostVanish(sender, sender, Harm.Fated);
            else HostSuicide(sender);
        });

    // ホストの端末でだけ: キルを防いだことを全員へ知らせる。キルした人の待ち時間を戻し、キルした人と幽霊の画面で
    // 狙われた人に守りの演出を出す (守った本人は気付かない)
    public static void HostBlocked(PlayerControl killer, PlayerControl target)
    {
        if (!AmHost || !killer || !target) return;
        Dev.DummyBrain.HoldKill(killer);
        BlockedCall.Send((killer.PlayerId, target.PlayerId));
        OnBlocked(killer.PlayerId, target.PlayerId);
    }

    private static readonly RemoteCall<(byte killer, byte target)> BlockedCall = new("PortKit.Blocked", Route.HostToAll,
        (w, m) => { w.Write(m.killer); w.Write(m.target); }, r => (r.ReadByte(), r.ReadByte()),
        (_, m) => OnBlocked(m.killer, m.target));

    private static void OnBlocked(byte killerId, byte targetId)
    {
        var killer = ById(killerId);
        var target = ById(targetId);
        if (!killer || !target) return;
        var lp = PlayerControl.LocalPlayer;
        if (killer.AmOwner) killer.SetKillTimer(GameManager.Instance.LogicOptions.GetKillCooldown());
        if (killer.AmOwner || Captive.TrueGhost(lp)) target.ShowFailedMurder();
    }

    // ホストの端末でだけ: 能力や盾で止めたことを、使った人の画面にだけ守りが弾く絵で知らせる (何も出ないと、ボタンが効かないように見える)。
    // HostBlocked と違い、キルの待ち時間は動かさない
    internal static void HostShowGuard(PlayerControl user, PlayerControl target)
    {
        if (!AmHost || !user || !target || user.PlayerId == target.PlayerId) return;
        GuardCall.Send((user.PlayerId, target.PlayerId));
        OnGuard(user.PlayerId, target.PlayerId);
    }

    private static readonly RemoteCall<(byte user, byte target)> GuardCall = new("PortKit.Guard", Route.HostToAll,
        (w, m) => { w.Write(m.user); w.Write(m.target); }, r => (r.ReadByte(), r.ReadByte()),
        (_, m) => OnGuard(m.user, m.target));

    private static void OnGuard(byte userId, byte targetId)
    {
        var user = ById(userId);
        if (user && user.AmOwner) ShowGuard(ById(targetId));
    }

    private static float _guardNext;

    // 自分の画面だけに守りの絵を出す (光線や連打で続けて止められても、重ねて出さない)
    internal static void ShowGuard(PlayerControl target)
    {
        if (!target || RealNow < _guardNext) return;
        _guardNext = RealNow + 1f;
        target.ShowFailedMurder();
    }

    public static PlayerControl ById(byte id) => GameData.Instance ? GameData.Instance.GetPlayerById(id)?.Object : null;

    // ほかの人に体を運ばれている (アライグマに掴まれた・大砲に詰められたか飛んでいる・助け出されている)。
    // 体の位置は運ぶ人が毎 tick 書くので、2 人目が掴むと取り合いになる。掴む能力の CanTarget (ホストが確かめる) で断る。
    // 運ばれている人が誰かを掴むのも断る (掴み返すと、互いの背中へ運び合う)
    internal static bool InHands(PlayerControl p)
    {
        if (!p) return false;
        byte id = p.PlayerId;
        if (Impostor.RocketLauncher.Carries(id) || Rescue.Carried(id)) return true;
        foreach (var r in RoleState.All) if (r is Neutral.RaccoonBase rb && rb.Grabbed == id && Alive(rb.Player)) return true;
        return false;
    }

    // ---- 陣営の見分け ----

    public static bool IsImpostor(PlayerControl p) => p && p.Data != null && p.Data.Role && p.Data.Role.IsImpostor;

    // インポスター陣営と勝つクルーの役職 (マッドメイトなど)
    // 戦いの間に化物の取引に応じた眷属も入れる (知っているのはホストと本人だけ)
    public static bool IsMad(PlayerControl p) => RoleState.Of(p)?.WinsWithTeam == Team.Impostor || p && Flight.BattleKin.Is(p.PlayerId);

    public static bool IsNeutral(PlayerControl p) => RoleState.Of(p)?.Team == Team.Neutral;

    // 第三陣営と勝つクルーの役職 (ジャッカルフレンズなど)
    public static bool IsFriend(PlayerControl p) => RoleState.Of(p)?.WinsWithFaction != null;

    // クルーとして勝つ人 (クルーの役職か本編のクルーで、別の陣営と勝たない)
    public static bool IsCrewSide(PlayerControl p) =>
        p && !IsImpostor(p) && !IsNeutral(p) && !IsMad(p) && !IsFriend(p);

    // その人の役職。役職が付かなかった人は RoleState に居ないので、本編の素のクルーかインポスターを返す
    // (人の役職を見せる・写す・陣営を比べる所で使う。死ぬと本編の役職は幽霊の物に替わるので、陣営だけで決める)
    public static RoleBase RoleOrPlain(PlayerControl p)
    {
        if (!p) return null;
        if (RoleState.Of(p) is { } role) return role;
        if (p.Data == null || !p.Data.Role || Spectate.IsWatching(p.PlayerId)) return null;
        return IsImpostor(p) ? RoleState.Proto<Builtin.VanillaImpostor>() : RoleState.Proto<Builtin.VanillaCrewmate>();
    }

    // キルできる人 (インポスター・キルできる役職)
    public static bool CanKillAnyone(PlayerControl p) => IsImpostor(p) || RoleState.Of(p) is { CanKill: true };

    // 判定の役職 (シェリフなど) から見てインポスターに見えるか
    public static bool LooksImpostor(PlayerControl p)
    {
        if (IsImpostor(p) || RoleState.Of(p) is IAppearsImpostor) return true;
        if (!p) return false;
        foreach (var a in RoleState.AddonsOf(p.PlayerId))
            if (a is IAppearsImpostor) return true;
        return false;
    }

    // ---- 表示 ----

    // 自分にだけ知らせを出す。チャット欄を開けない時 (試合中の生きている人) は、チャットに足しても読めないので本編の左下の知らせへ
    public static void Notice(string text)
    {
        var chat = Vanilla.Chat;
        var btn = chat ? chat.chatButton : null;
        if (btn && btn.gameObject.activeInHierarchy)
        {
            Dev.DevChat.Notice(chat, text); // 後から読み返せるようにチャットへ
            // チャットのボタンがある人 (幽霊・陣営チャットのある人) も、チャットを閉じている間は中の文が見えない。急ぐ知らせもあるので画面にも出す
            if (!chat.IsOpenOrOpening && !MeetingHud.Instance) Options.SettingNotice.Toast(text);
        }
        else Options.SettingNotice.Toast(text); // 本編の抜けた人の知らせ (赤い矢印) は誤解を招くので、設定の知らせと同じ枠へ
    }

    // 自分の画面を一瞬その色で光らせる
    public static void Flash(Color color, float seconds = 0.7f)
    {
        var hud = Vanilla.Hud;
        if (!hud) return;
        var clear = new Color(color.r, color.g, color.b, 0f);
        hud.StartCoroutine(hud.CoFadeFullScreen(color, clear, seconds, false));
    }

    // ---- 船の様子 ----

    // 停電中か
    public static bool LightsOut()
    {
        var ship = ShipStatus.Instance;
        if (!ship || !ship.Systems.TryGetValue(SystemTypes.Electrical, out var s)) return false;
        var sw = s.TryCast<SwitchSystem>();
        return sw != null && sw.ActualSwitches != sw.ExpectedSwitches;
    }

    // 何かのサボタージュが起きているか (自分のタスク欄にサボタージュの直しがあるか)
    public static bool AnySabotage()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.myTasks == null) return false;
        foreach (var t in lp.myTasks)
            if (t && t.TryCast<SabotageTask>() != null) return true;
        return false;
    }

    // インポスターと同じ視界 (停電で狭まらない・部屋の設定のインポスターの視界)
    public static void ImpostorVision(ref float radius)
    {
        var ship = ShipStatus.Instance;
        if (!ship) return;
        radius = ship.MaxLightRadius * GameOptionsManager.Instance.CurrentGameOptions.GetFloat(AmongUs.GameOptions.FloatOptionNames.ImpostorLightMod);
    }

    // その人が終えたタスクの数
    public static int TasksDone(PlayerControl p)
    {
        if (!p || p.Data == null || p.Data.Tasks == null) return 0;
        int n = 0;
        foreach (var t in p.Data.Tasks)
            if (t != null && t.Complete) n++;
        return n;
    }

    // その人のタスクが全部終わっているか (タスクが無い人は false)
    public static bool AllTasksDone(PlayerControl p)
    {
        if (!p || p.Data == null || p.Data.Tasks == null || p.Data.Tasks.Count == 0) return false;
        return TasksDone(p) >= p.Data.Tasks.Count;
    }

    // 自分の画面にだけ、その場所へ絵 (Resources/Icons) を置く。寿命が切れると消える
    public static SpriteRenderer Marker(Lifespan life, Vector2 pos, string icon, float size = 0.6f, Color? tint = null)
    {
        var go = new GameObject("MrpPortMarker");
        go.transform.position = new Vector3(pos.x, pos.y, pos.y / 1000f + 0.01f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = Roles.ButtonIcons.Get(icon);
        if (tint is Color c) sr.color = c;
        go.transform.localScale = Vector3.one * (size / 1.28f);
        life.Bind(go);
        Rewind.Undo(_ => { if (go) Object.Destroy(go); }); // 置く前へ戻ると印も消える
        FxRoot.TrackWorld(go);
        return sr;
    }

    // 生きている人の数
    public static int AliveCount()
    {
        int n = 0;
        foreach (var p in PlayerControl.AllPlayerControls)
            if (Counted(p)) n++; // 囚われの人も数える
        return n;
    }

    // 死体を消す (全員の端末で)。キルの演出 (倒した人の動きを止めて、終わりに返す) が死体を持ったまま続いていることがあり、
    // すぐ消すと演出が途中で落ちて倒した人が動けないままになるので、見えなくしてから後で消す
    internal static void RemoveBody(DeadBody body)
    {
        if (!body) return;
        body.gameObject.SetActive(false);
        if (!Rewind.Recording) { Object.Destroy(body.gameObject, KillAnimSec); return; }
        // 時戻しのいる試合: 消す前へ戻れば死体も戻るので、戻せる長さの間は隠しておく
        Rewind.Undo(_ => { if (body) body.gameObject.SetActive(true); });
        After(RewindJournal.KeepMs / 1000f, () => { if (body && !body.gameObject.activeSelf) Object.Destroy(body.gameObject); });
    }
    private const float KillAnimSec = 3f; // 本編のキルの演出が終わるまで (長めに)

    // ---- 生き返る ----

    // ホストの端末でだけ: その人を生き返らせ、死体を消して死体のあった所 (無ければ今の所) に立たせる
    public static void HostRevive(PlayerControl p)
    {
        if (!AmHost || !p || p.Data == null || !p.Data.IsDead) return;
        ReviveCall.Send(p.PlayerId);
        OnRevive(p.PlayerId);
    }

    private static readonly RemoteCall<byte> ReviveCall = new("PortKit.Revive", Route.HostToAll,
        (w, id) => w.Write(id), r => r.ReadByte(), (_, id) => OnRevive(id));

    private static void OnRevive(byte id)
    {
        var p = ById(id);
        if (!p || p.Data == null) return;
        Vector2? at = null;
        foreach (var b in Object.FindObjectsOfType<DeadBody>())
        {
            if (!b || b.ParentId != id) continue;
            at = b.TruePosition;
            RemoveBody(b);
        }
        try { p.Revive(); }
        catch (System.Exception e) { Plugin.Logger.LogWarning($"PortKit.Revive: {e.Message}"); }
        // 囚われの人が別の道で生き返ったら、囚われの記録も外す (残すと死者の扱いのまま歩ける)
        Captive.Forget(id);
        if (p.AmOwner && at is Vector2 to) Net.Teleport.Self(to);
    }

    // ---- 姿を変える ----

    // その人が今見えているはずの姿へ戻す (本編の変身中なら変身先・そうでなければ自分)。
    // 姿を替える物が重なると、掛ける前に控えた姿はもう古いことがあるので、戻す時に今の変身先から決める
    internal static void ShowRealLook(PlayerControl p)
    {
        if (p.Data == null) return;
        int to = p.shapeshiftTargetPlayerId;
        var t = to >= 0 && to != p.PlayerId ? ById((byte)to) : null;
        if (t && t.Data != null) p.RawSetOutfit(t.Data.DefaultOutfit, PlayerOutfitType.Shapeshifted);
        else p.RawSetOutfit(p.Data.DefaultOutfit, PlayerOutfitType.Default);
    }

    // Fungle のキノコの混乱で、今みんなの姿が入れ替わっているか。終わる時は本編が、混乱の姿のままの人だけを元へ戻す
    internal static bool MixupActive
    {
        get
        {
            var ship = ShipStatus.Instance;
            if (!ship || !ship.Systems.ContainsKey(SystemTypes.MushroomMixupSabotage)) return false;
            var mix = ship.Systems[SystemTypes.MushroomMixupSabotage].TryCast<MushroomMixupSabotageSystem>();
            return mix != null && mix.IsActive;
        }
    }

    // ---- 見た目 ----

    // その人の体・帽子・服・ペット・バイザーの濃さを全員の端末の手元で変える (0 = 見えない・1 = 普通)。ほぼ見えない時は名前も隠す
    public static void SetOpacity(PlayerControl p, float opacity)
    {
        if (!p || !p.cosmetics) return;
        var color = Color.Lerp(Palette.ClearWhite, Palette.White, opacity);
        try
        {
            var c = p.cosmetics;
            if (c.currentBodySprite != null && c.currentBodySprite.BodySprite) c.currentBodySprite.BodySprite.color = color;
            if (c.skin && c.skin.layer) c.skin.layer.color = color;
            if (c.hat) c.hat.SpriteColor = color;
            var pet = c.GetPet();
            if (pet) pet.ForEachRenderer(true, (Il2CppSystem.Action<SpriteRenderer>)(r => r.color = color));
            if (c.visor) c.visor.Image.color = color;
            if (c.colorBlindText) c.colorBlindText.color = opacity < 0.1f ? Palette.ClearWhite : Palette.White;
            if (c.nameText) c.nameText.enabled = opacity >= 0.1f;
        }
        catch (System.Exception e) { Plugin.Logger.LogWarning($"PortKit.SetOpacity: {e.Message}"); }
    }

    // ---- 近くの物 ----

    // 溶け切ったバイパーの死体か。本編は溶け切ると絵と当たりを消して通報できなくするが、DeadBody の物は残す
    public static bool Dissolved(DeadBody b)
    {
        var viper = b ? b.TryCast<ViperDeadBody>() : null;
        return viper && viper.maxDissolveTime > 0f && viper.dissolveCurrentTime <= 0f;
    }

    // 画面にあって通報できる死体か (通報済み・溶け切った物は false)
    public static bool Reportable(DeadBody b) => b && !b.Reported && !Dissolved(b);

    // その場所から range 以内でいちばん近い、まだ通報されていない死体 (無ければ null)
    public static DeadBody NearestBody(Vector2 from, float range)
    {
        DeadBody best = null;
        float bestD = range;
        foreach (var b in Object.FindObjectsOfType<DeadBody>())
        {
            if (!Reportable(b)) continue;
            float d = Vector2.Distance(from, b.TruePosition);
            if (d <= bestD) { best = b; bestD = d; }
        }
        return best;
    }

    // その場所から range 以内でいちばん近いベント (無ければ null)
    public static Vent NearestVent(Vector2 from, float range)
    {
        var ship = ShipStatus.Instance;
        if (!ship || ship.AllVents == null) return null;
        Vent best = null;
        float bestD = range;
        foreach (var v in ship.AllVents)
        {
            if (!v) continue;
            float d = Vector2.Distance(from, v.transform.position);
            if (d <= bestD) { best = v; bestD = d; }
        }
        return best;
    }

    // ---- 少し後で ----

    private sealed class Delayed
    {
        public float Left;
        public System.Action Act;
        public System.Func<bool> Need; // ホストだけが呼ぶ物 (AfterByHost): まだ済んでいないか
        public long Ms;     // 予約した時刻
        public bool Undone; // 時戻しで、予約した出来事ごと無かったことになった
    }

    private static readonly System.Collections.Generic.List<Delayed> Later = new();
    private static object _laterMatch; // Later を空にする後始末を足した試合 (1 試合に 1 回だけ足す)

    // 自分の端末で seconds 秒後に呼ぶ。試合が終わると呼ばずに捨てる
    public static void After(float seconds, System.Action act)
    {
        if (!ReferenceEquals(_laterMatch, RoleState.Match))
        {
            _laterMatch = RoleState.Match;
            RoleState.Match.OnRelease(() => { Later.Clear(); _laterMatch = null; });
        }
        Later.Add(new Delayed { Left = seconds, Act = act, Ms = System.Environment.TickCount64 });
    }

    // 止まらない時計 (秒)。Time.time は、窓をつかんだ・画面が固まった・スマホで別のアプリへ移った間は進まない。
    // 客の「時間を満たした」頼みをホストが確かめる時はこちらで測る (Time.time だと、固まったホストが早すぎると見て断ってしまう)
    internal static float RealNow => (System.Environment.TickCount64 - RealZero) / 1000f;
    private static readonly long RealZero = System.Environment.TickCount64;

    // 全員が予約し、その時のホストだけが呼ぶ。ホストが突然落ちて替わりが決まるまでの間は、need が真の (まだ済んでいない) 限り待つ
    public static void AfterByHost(float seconds, System.Func<bool> need, System.Action act)
    {
        After(seconds, act);
        Later[^1].Need = need;
    }

    // 今呼ばれている遅れた処理は、時戻しで無かったことになった出来事の続きか (片付けのために呼びはするが、人には何も起こさない)
    internal static bool Undone { get; private set; }

    // ホスト: 人を倒す・囚えるのを止める間 (逆再生の間と、無かったことになった出来事の続き)
    internal static bool HostBarred => Undone || TimeRewind.Playing;

    internal static T RunUndone<T>(bool undone, System.Func<T> act)
    {
        Undone = undone;
        try { return act(); }
        finally { Undone = false; }
    }

    // 時が ms まで戻った: それより後に予約した物に印を付ける
    internal static void MarkUndone(long ms)
    {
        foreach (var d in Later) if (d.Ms > ms) d.Undone = true;
    }

    // 毎 FixedUpdate (RoleFrame.Tick から)
    internal static void TickLater()
    {
        if (Later.Count == 0 || TimeRewind.Playing) return; // 逆再生の間は時が進まない
        float dt = Time.fixedDeltaTime;
        for (int i = Later.Count - 1; i >= 0; i--)
        {
            var d = Later[i];
            d.Left -= dt;
            if (d.Left > 0f) continue;
            if (d.Need != null && !AmHost)
            {
                if (d.Left < -Flight.FilmKit.HostLostSec || d.Undone || !d.Need()) Later.RemoveAt(i);
                continue;
            }
            Later.RemoveAt(i);
            try { RunUndone(d.Undone, () => { d.Act(); return true; }); }
            catch (System.Exception e) { Plugin.Logger.LogError($"PortKit.After: {e}"); }
        }
    }

    public static bool Alive(PlayerControl p) => p && p.Data != null && !p.Data.IsDead && !p.Data.Disconnected;

    // その部屋の中にいるか。ほかの人の体は手元では少し遅れて動くので、本人が中にいても外に見えることがある
    // (本人の申し出をホストが確かめる時に断らないよう、ほかの人は部屋の縁から RoomSlack まで中と見る)
    private const float RoomSlack = 0.6f;
    public static bool InRoom(PlainShipRoom room, PlayerControl p)
    {
        if (!room || !room.roomArea || !p) return false;
        var at = p.GetTruePosition();
        if (room.roomArea.OverlapPoint(at)) return true;
        if (p.AmOwner) return false;
        for (int i = 0; i < 8; i++)
        {
            float x = i is 0 or 1 or 7 ? 1f : i is 3 or 4 or 5 ? -1f : 0f, y = i is 1 or 2 or 3 ? 1f : i is 5 or 6 or 7 ? -1f : 0f;
            if (room.roomArea.OverlapPoint(at + new Vector2(x, y) * (x != 0f && y != 0f ? RoomSlack * 0.7071f : RoomSlack))) return true;
        }
        return false;
    }

    // 勝敗で生きている人として数えるか (囚われの人は後で戻るので数える)。能力・見え方・狙えるかは Alive のまま
    public static bool Counted(PlayerControl p) => p && p.Data != null && !p.Data.Disconnected && (!p.Data.IsDead || Captive.Is(p.PlayerId));
}

// 自分では動けない人 (ロケットランチャーに掴まれた・リモコンで操作されている/している・ユビキタスでドローンを操作している・助け出しで運ばれている)。
// CanMove は 1 フレームに何度も読まれるので、パッチは 1 つにまとめ、誰も止まっていない時は Unity の物に触らずに返す
[HarmonyLib.HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.CanMove), HarmonyLib.MethodType.Getter)]
internal static class PortFreezePatch
{
    public static void Postfix(PlayerControl __instance, ref bool __result)
    {
        if (!__result) return;
        var local = RoleState.Local;
        bool held = Impostor.RocketLauncher.Held.Count > 0, controlled = Impostor.RemoteController.Controlled.Count > 0;
        bool chicken = ChickenFx.LocalOmen != 255 || TerrainDeath.LocalDoom != 255 || TerrainDeath.LocalDodge != 255 || Rescue.LocalCarried != 255 || Flight.Arena.Active || Captive.LocalStill || Impostor.Abyss.LocalBound || Flight.FilmKit.On || Maps.SkyMonitor.LocalBusy;
        if (!held && !controlled && !chicken && local is not Impostor.RemoteController && local is not Crew.Ubiquitous) return;
        if (!__instance.AmOwner) return;
        byte id = __instance.PlayerId;
        if (Flight.Arena.Active || Captive.LocalStill || Impostor.Abyss.LocalBound || Flight.FilmKit.On || Maps.SkyMonitor.LocalBusy
            || (chicken && (ChickenFx.LocalOmen == id || TerrainDeath.LocalDoom == id || TerrainDeath.LocalDodge == id || Rescue.LocalCarried == id))
            || ((held && Impostor.RocketLauncher.Held.Contains(id))
            || (controlled && Impostor.RemoteController.Controlled.Contains(id))
            || (local is Impostor.RemoteController && Impostor.RemoteController.Operating(__instance))
            || (local is Crew.Ubiquitous && Crew.Ubiquitous.Operating(__instance))))
            __result = false;
    }
}

// 会議中に死んだ本人へ幽霊の役職が付いたら、本編が出し直した HUD をまた隠す
[HarmonyLib.HarmonyPatch(typeof(RoleManager), nameof(RoleManager.SetRole))]
internal static class MeetingGhostHudPatch
{
    public static void Postfix([HarmonyLib.HarmonyArgument(0)] PlayerControl targetPlayer)
    {
        if (!targetPlayer || !targetPlayer.AmOwner || !MeetingHud.Instance || targetPlayer.Data == null || !targetPlayer.Data.IsDead) return;
        PortKit.HideDeadHud();
        PortKit.After(0f, PortKit.HideDeadHud); // 役職を付けた後の同じ流れで出し直されても次のフレームで隠す
    }
}
