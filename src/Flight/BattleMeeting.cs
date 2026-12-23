using HarmonyLib;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物との戦いの間の会議: 戦いは止まらない。
//   席の人と化物の人は 3D に残って戦い続け、会議には出られない (会議の画面は手元で 0 倍の入れ物に入れて隠す。
//   本編の会議の進行はそのまま動かすので、席の人がホストでも時間と票は数えられる)
//   ほかの人は投票だけの短い会議をする。船体と化物の残りが会議の画面で動き続ける
//   化物の人には投票できない。席の人を追放したら、全員が航行の部屋から始まって席を取り合う。それ以外は元いた所へ戻る
// 1 回の戦いで開けるのは、ボタンと通報を合わせて Max 回まで
internal static class BattleMeeting
{
    internal static int Max = 2;
    internal static float VoteSec = 20f;
    private const float ResultSec = 2.5f;   // 開票の画面を見せる秒 (本編は 5)
    private const float VanillaResultSec = 5f;

    // 戦いの間に始まった会議が続いている (途中で戦いが終わっても、その会議が閉じるまで)
    internal static bool On { get; private set; }
    internal static int Used { get; private set; }
    internal static int Seat { get; private set; } = -1;   // 会議が始まった時の席の人
    private static byte _abyss = 255;
    private static int _fromSwaps;
    private static Vector2 _from, _helm;                    // 自分がいた所・席の人の体があった所
    private static bool _fromOk, _timed, _resultCut, _uiHidden, _closing, _dressed;
    private static float _monster0, _monsterSeen, _hitAt, _openAt;
    private static double _infoAt;
    private static TextMeshPro _info, _you;
    private static string _infoShown, _youShown;
    internal static string Last = "-";                      // 確認用

    // もう 1 回開けるか (GameRules.MeetingsOff が見る)
    internal static bool Allowed => Battle.Active && !On && Used < Max;

    // 自分は 3D に残って戦っている (会議の画面を出さない・3D を閉じない)
    internal static bool Keeps3D => Battle.LocalIsAbyss || Battle.LocalSeated;

    // 3D にいて会議に出ていない人 (会議の能力の相手にも選べない)
    internal static bool Absent(int pid) => On && Battle.Active && (pid == Seat || pid == _abyss);

    // 数えない票: 3D にいる人の票と、化物の人への票
    internal static bool DropsVote(byte voter, byte target) => On && (Absent(voter) || target == _abyss);

    internal static void OnBattleStart()
    {
        Used = 0;
        Clear();
    }

    private static void Clear()
    {
        On = false;
        Seat = -1;
        _abyss = 255;
        _closing = false;
        _uiHidden = false;
        _info = _you = null;
        _infoShown = _youShown = null;
    }

    // 会議が始まる (全員の端末で・体が会議の席へ飛ぶ前)。通報の電文と会議の画面のどちらが先に届いてもよい
    internal static void Open()
    {
        if (On || !Battle.Active) return;
        On = true;
        Used++;
        Seat = Battle.SeatPid;
        _abyss = Battle.AbyssId;
        _timed = _resultCut = _uiHidden = _closing = _dressed = false;
        _monster0 = _monsterSeen = Battle.MonsterHp;
        _openAt = Time.time;
        _hitAt = -1f;
        _infoAt = 0;
        var lp = PlayerControl.LocalPlayer;
        _fromOk = lp;
        _fromSwaps = ShipSwap.Swaps;
        // 格納庫は会議で閉じるので、中にいた人は廊下の扉の前へ戻す
        if (_fromOk) _from = Hangar.LocalInside ? Hangar.Outside(lp.PlayerId) + new Vector2(0f, 0.3636f) : (Vector2)lp.transform.position;
        var pilot = Seat < 0 ? null : PortKit.ById((byte)Seat);
        _helm = pilot ? pilot.GetTruePosition() : default;
        Plugin.Logger.LogInfo($"battle meeting: open {Used}/{Max} seat={Seat} abyss={_abyss} keeps3d={Keeps3D}");
    }

    // 毎フレーム (Battle.Tick の後)
    internal static void Tick()
    {
        if (!On)
        {
            if (!Battle.Active || !MeetingHud.Instance) return;
            Open();
        }
        // 会議の途中で試合が終わった・部屋を出た
        if (!ShipStatus.Instance) { Clear(); return; }
        var mh = MeetingHud.Instance;
        // 会議の画面が来ないまま・外から消された
        if (!mh)
        {
            if (Time.time - _openAt > 8f) Clear();
            return;
        }
        if (_closing) return;
        bool hide = Keeps3D;
        // 本編は出てくる動きの始めに親を HUD へ付け直す
        if (hide != _uiHidden || (hide && _holder && mh.transform.parent != _holder.transform)) ShowUi(mh, !hide);
        if (hide) KeepHud();
        if (!_dressed) Dress(mh);
        TickTime(mh);
        double now = FlightWire.Mono();
        if (Battle.MonsterHp < _monsterSeen - 0.05f) _hitAt = Time.time;
        _monsterSeen = Battle.MonsterHp;
        if (now < _infoAt) return;
        _infoAt = now + 0.2;
        if (hide) TickYou(mh); else if (_dressed) TickInfo(mh);
    }

    // 3D の人の会議の画面は、消さずに 0 倍の入れ物の中へ移す (見た目と当たり判定の両方に効く)。
    // 会議の画面そのものの大きさと置き場所は本編が画面の比と出てくる動きで書き続けるので、親の側で縮める
    private static GameObject _holder;
    private static void ShowUi(MeetingHud mh, bool show)
    {
        _uiHidden = !show;
        var hud = Vanilla.Hud;
        if (!hud) return;
        if (!show)
        {
            if (!_holder)
            {
                _holder = new GameObject("MrpBattleMeetingHidden");
                _holder.transform.SetParent(hud.transform, false);
                _holder.transform.localScale = Vector3.zero;
            }
            mh.transform.SetParent(_holder.transform, false);
            return;
        }
        mh.transform.SetParent(hud.transform, false);
        hud.SetHudActive(false); // 3D から戻った時に出たボタンを、会議の画面に重ねない
        if (_you) { Object.Destroy(_you.transform.parent.gameObject); _you = null; _youShown = null; }
        if (hud.Chat) hud.Chat.SetVisible(true);
    }

    // 本編の会議の始まりは HUD を隠し、チャットのボタンを出す。3D の画面に要る物だけを保つ
    private static void KeepHud()
    {
        var hud = Vanilla.Hud;
        if (!hud) return;
        FlightHijack.HudHidden();
        var chat = hud.Chat;
        if (chat && chat.chatButton && chat.chatButton.gameObject.activeSelf) chat.SetVisible(false);
    }

    // 名札: 3D の人は投票を終えた扱い (待たずに締まる)・何をしているかを名札の隅に出す・化物の人の名札は押せない
    private static void Dress(MeetingHud mh)
    {
        var states = mh.playerStates;
        if (states == null || states.Length == 0 || mh.state == MeetingHud.MeetingStates.Animating) return;
        _dressed = true;
        bool host = AmongUsClient.Instance.AmHost;
        foreach (var pva in states)
        {
            if (!pva || !Absent(pva.PlayerId.Value)) continue;
            bool abyss = pva.PlayerId.Value == _abyss;
            if (pva.NameText && !_uiHidden)
            {
                // 名札の右下の隅 (名前の下には色の名前が出る)
                var mark = FlightHud.Label(pva.NameText, pva.transform, new Vector3(0.98f, -0.2f, -1f), 1.2f, 0.25f, 1.35f, TextAlignmentOptions.Center);
                mark.text = new Text(abyss ? "Battle.Meeting.NoAnswer" : "Battle.Meeting.Flying");
                mark.color = abyss ? new Color(1f, 0.45f, 0.4f) : new Color(0.45f, 0.82f, 1f);
            }
            if (abyss && pva.PlayerButton)
                foreach (var col in pva.PlayerButton.GetComponents<Collider2D>()) if (col) col.enabled = false;
            if (host && !pva.AmDead && !pva.DidVote) pva.SetVoteMissed();
        }
        if (!host) return;
        mh.SetDirtyBit(1U);
        // ほかの人が出てくる動きの間に全員投票し終えていると、もう次の票が来ないのでここで締める
        mh.CheckForEndVoting();
    }

    // 議論を飛ばし、投票を VoteSec 秒にする (本編の時計を進めておく)。開票の画面も短く
    private static void TickTime(MeetingHud mh)
    {
        var st = mh.state;
        if (!_timed && st is MeetingHud.MeetingStates.Discussion or MeetingHud.MeetingStates.NotVoted)
        {
            _timed = true;
            var o = GameOptionsManager.Instance.CurrentGameOptions;
            int disc = o.GetInt(AmongUs.GameOptions.Int32OptionNames.DiscussionTime), vote = o.GetInt(AmongUs.GameOptions.Int32OptionNames.VotingTime);
            mh.discussionTimer = disc + (vote > 0 ? Mathf.Max(vote - VoteSec, 0f) : 0f);
            _openAt = Time.time;
        }
        if (!AmongUsClient.Instance.AmHost) return;
        // 投票の時間が無制限の部屋では本編が締めない
        if (_timed && st is MeetingHud.MeetingStates.NotVoted or MeetingHud.MeetingStates.Voted && Time.time - _openAt > VoteSec + 1f
            && GameOptionsManager.Instance.CurrentGameOptions.GetInt(AmongUs.GameOptions.Int32OptionNames.VotingTime) <= 0)
        {
            _openAt = Time.time;
            mh.ForceSkipAll();
            mh.CheckForEndVoting();
        }
        if (!_resultCut && st == MeetingHud.MeetingStates.Results)
        {
            _resultCut = true;
            mh.resultsStartedAt -= VanillaResultSec - ResultSec;
        }
    }

    // 会議の画面の下 (スキップと残り時間の間): 船体・化物の残り・会議の間に席の人が与えた傷・最後に当てた時
    private static void TickInfo(MeetingHud mh)
    {
        if (!_info)
        {
            var src = mh.TimerText;
            if (!src) return;
            _info = FlightHud.Label(src, mh.transform, new Vector3(-0.35f, -2.18f, -20f), 5f, 0.6f, 1.45f, TextAlignmentOptions.Center);
            if (!_info) return;
        }
        string s = "";
        if (Battle.Active)
        {
            int hull = Pct(Battle.HullHp, Battle.HullMax), mon = Pct(Battle.MonsterHp, Battle.MonsterMax);
            int dealt = Mathf.RoundToInt(Mathf.Max(0f, _monster0 - Battle.MonsterHp) / Mathf.Max(Battle.MonsterMax, 1f) * 100f);
            s = new Text("Battle.Meeting.Ship").With("hull", hull).With("monster", mon).With("sec", Mathf.CeilToInt(Battle.Left));
            s += "\n" + (Seat < 0 ? new Text("Battle.Meeting.SeatEmpty").ToString()
                : _hitAt < 0f ? new Text("Battle.Meeting.NoHit").ToString()
                : new Text("Battle.Meeting.Dealt").With("n", dealt).With("ago", Mathf.FloorToInt(Time.time - _hitAt)).ToString());
        }
        if (s != _infoShown) { _infoShown = s; _info.text = s; }
    }

    // 3D の人の画面: 会議をしていることと、自分に入った票の数だけ
    private static void TickYou(MeetingHud mh)
    {
        if (!_you)
        {
            _you = FlightHud.TopCaption("MrpBattleMeeting");
            // 化物の人の画面は同じ所に船体の棒がある
            if (_you && Battle.LocalIsAbyss) _you.transform.localPosition = new Vector3(0f, -0.2f, 0f);
        }
        if (!_you) return;
        int n = 0;
        byte me = PlayerControl.LocalPlayer.PlayerId;
        foreach (var pva in mh.playerStates) if (pva && !pva.AmDead && pva.VotedForId.Value == me) n++;
        string s = Battle.LocalIsAbyss ? new Text("Battle.Meeting.Aboard") : new Text("Battle.Meeting.OnYou").With("n", n);
        if (s == _youShown) return;
        _youShown = s;
        _you.text = s;
        _you.color = n > 0 ? new Color(1f, 0.45f, 0.35f) : Color.white;
    }

    private static int Pct(float v, float max) => Mathf.CeilToInt(Mathf.Clamp01(v / Mathf.Max(max, 1f)) * 100f);

    // 会議を閉じる (全員の端末で・本編の MeetingHud.Close の代わり)。本編の追放の演出は全画面を黒くして 10 秒近く続くので出さず、
    // 同じ締め (本人を死なせる・HUD と操作を戻す) だけをその場で行う
    internal static void Close(MeetingHud mh)
    {
        if (_closing) return;
        _closing = true;
        var exiled = mh.exiledPlayer;
        bool out3D = Battle.Active && Keeps3D;
        int seat = Seat;
        if (_you) Object.Destroy(_you.transform.parent.gameObject);
        Object.Destroy(mh.gameObject);
        var hud = Vanilla.Hud;
        var lp = PlayerControl.LocalPlayer;
        if (exiled != null)
        {
            MeetingEndWatch.NoteExiled(exiled);
            var pc = exiled.Object;
            if (pc) pc.Exiled();
            exiled.IsDead = true;
        }
        if (hud && hud.Chat)
        {
            hud.Chat.SetVisible(lp && lp.Data != null && lp.Data.IsDead);
            hud.Chat.HideBanButton();
        }
        // 操作・地図・HUD・キルの待ちを戻す本編の関数 (this を使わないので、場面に出していない元の物から呼べる)
        var ship = ShipStatus.Instance;
        if (ship && ship.ExileCutscenePrefab) ship.ExileCutscenePrefab.ReEnableGameplay();
        if (out3D) Arena.RehideHud();
        bool rush = Battle.Active && exiled != null && exiled.PlayerId == seat;
        Place(rush);
        // 操縦者が追放されて席が空いた: 船の中の人に、操縦席の警報 (会議の画面が消えてから鳴らす。残っている間は音を鳴らさない)
        if (rush && Battle.LocalInShip) PortKit.After(0.4f, () => { if (Battle.LocalInShip) Fx.Hearing.Self("battle_pilot_lost", 0.55f); });
        string said = exiled != null ? new Text("Battle.Meeting.Exiled").With("name", exiled.PlayerName) : new Text("Battle.Meeting.NoExile");
        if (rush) said += "\n" + new Text("Battle.Meeting.Rush");
        if (!out3D) PortKit.After(0.3f, () => PortKit.Notice(said)); // 会議の画面が消えてから (残っている間は画面に出ない)
        Last = $"exiled={(exiled != null ? exiled.PlayerId : 255)} rush={rush}";
        Plugin.Logger.LogInfo($"battle meeting: close {Last}");
        Clear();
        // 会議の画面が消えてから戻す (同じフレームではまだ残っていて、戻す処理が何もしない)
        if (!out3D) PortKit.After(0.3f, Rules.GameRules.ShowReport);
    }

    // 閉じる途中で落ちた時の最後の手当て
    internal static void CloseFailed()
    {
        bool out3D = Battle.Active && Keeps3D;
        Clear();
        if (MeetingHud.Instance) Object.Destroy(MeetingHud.Instance.gameObject);
        if (out3D) { Arena.RehideHud(); return; }
        var ship = ShipStatus.Instance;
        if (ship && ship.ExileCutscenePrefab) ship.ExileCutscenePrefab.ReEnableGameplay();
    }

    // 本編は会議の始めに全員を食堂の席へ飛ばす。自分の体を元いた所 (席の人を追放した時は航行の部屋) へ戻す
    private static void Place(bool rush)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        if (rush && PortKit.Alive(lp) && !Battle.LocalIsAbyss && Battle.SeatRoomSpot(_helm, out var spot)) { Teleport.Self(spot); return; }
        // 会議の間に戦いが終わって元のマップへ戻った時は、スケルドで控えた所へは戻さない (戻る道が元の所へ運ぶ)
        if (_fromOk && _fromSwaps == ShipSwap.Swaps) Teleport.Self(_from);
    }

    internal static string Stat() =>
        $"meeting(on={On} used={Used}/{Max} seat={Seat} hidden={_uiHidden} state={(MeetingHud.Instance ? MeetingHud.Instance.state.ToString() : "-")} timer={(MeetingHud.Instance ? MeetingHud.Instance.discussionTimer : 0f):0.0} last={Last})";
}

// 通報の電文が届いた時 (全員の端末で・本編が体を会議の席へ飛ばす前)
[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.StartMeeting))]
internal static class BattleMeetingOpenPatch
{
    [HarmonyPriority(Priority.First)]
    public static void Prefix()
    {
        if (!Battle.Active) return;
        try { BattleMeeting.Open(); }
        catch (System.Exception e) { Plugin.Logger.LogError($"battle meeting open: {e}"); }
    }
}

// 3D の人の画面には「緊急会議」「死体発見」の全画面の絵を出さない
[HarmonyPatch(typeof(KillOverlay), nameof(KillOverlay.ShowMeeting))]
internal static class BattleMeetingOverlayPatch
{
    public static bool Prefix() => !(Battle.Active && BattleMeeting.Keeps3D);
}

[HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.Close))]
internal static class BattleMeetingClosePatch
{
    // 本編の Close を止めるので、ほかの片付けの前置きより後に走る
    [HarmonyPriority(Priority.Last)]
    public static bool Prefix(MeetingHud __instance)
    {
        if (!BattleMeeting.On) return true;
        try { BattleMeeting.Close(__instance); return false; }
        catch (System.Exception e)
        {
            // 会議の画面はもう消してある。本編の Close を重ねず、操作だけ戻す
            Plugin.Logger.LogError($"battle meeting close: {e}");
            BattleMeeting.CloseFailed();
            return false;
        }
    }
}
