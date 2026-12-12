using System.Collections.Generic;
using AmongUs.GameOptions;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles.Impostor;

// 姿なき深淵 (インポスター): 普通のキルができない代わりに、近くの人を「生贄」にして囚える。
// 生贄にされた人は死体を残さずに消え、会議では行方不明として並ぶ。場所は次の会議の後に全員へ明かされる。
// 深淵が追放されるか倒されると、生贄にされた人は囚われた場所へ生きて戻る。
// 生贄が揃い、場所が全部明かされたら、生贄の場の上で儀式を始められる。儀式の間は動けず、全員に残り時間が知らされる。
// 止め方 = 深淵を倒す・追放する / キル役でない人がそばで【引き剥がす】を押して根を掴み、連打で引く (綱引き)。
// 深淵は【根を張る】の連打で引き返せる。何人かで引くと強く、体が植物に近づくほど (儀式の終わりに近いほど) 根が強い
public sealed class Abyss : RoleBase
{
    public override Team BaseTeam => Team.Impostor;
    public override string Color => "#FF1919";
    public override Text Name => new("Abyss.Name");
    public override string Reading => "すがたなきしんえん";
    public override Text Blurb => new("Abyss.Blurb");
    public override int MaxCount => 1;
    public override HelpSection[] HelpSections => new HelpSection[] { new("Abyss.Sacrifice", "abyss_sacrifice"), new("Abyss.Rite", "abyss_sacrifice") };

    // 儀式と化物への移り変わりが入るまでは、設定と普通の割り当てに出さない
    public override bool MadeByOthers => true;

    public static readonly IntOpt Needed = new("Abyss.Needed", 3, 1, 6);
    public static readonly IntOpt NeededSmall = new("Abyss.NeededSmall", 2, 1, 6);
    public static readonly FloatOpt CooldownMul = new("Abyss.CooldownMul", 1.3f, 1f, 3f, 0.1f, "x");
    public static readonly FloatOpt RiteSeconds = new("Abyss.RiteSeconds", 20f, 10f, 60f, 2.5f, "s");
    public static readonly FloatOpt PeelSeconds = new("Abyss.PeelSeconds", 4f, 1f, 15f, 0.5f, "s");
    public static readonly FloatOpt PeelStun = new("Abyss.PeelStun", 5f, 0f, 15f, 0.5f, "s");
    public static readonly FloatOpt CutSeconds = new("Abyss.CutSeconds", 12f, 4f, 30f, 1f, "s");
    public static readonly IntOpt CutDamage = new("Abyss.CutDamage", 20, 5, 50);

    // この人数以下で始まった試合は「少人数の時の生贄の数」を使う
    private const int SmallRoom = 7;

    private const float SiteReach = 1.1f;   // 儀式を始められる、生贄の場からの距離
    private const float PeelReach = 1.3f;   // 引き剥がせる、深淵からの距離
    private const int CheckEvery = 8;
    private const float PeelLeave = 1.9f;   // これより離れた人は引き剥がしから外れる
    private static readonly float Dt = Time.fixedDeltaTime * CheckEvery; // ホストが引き剥がしを進める刻み (CheckEvery 回に 1 度)
    private const float PeelSendEvery = 0.25f;
    // 綱引き (値は仮・人で遊んで決める)
    private const float MashRate = 7f;      // 【引き剥がす秒】の基準にする連打の速さ (回/秒)
    private const float ResistShare = 0.45f; // 深淵の 1 回の引き返し = 1 人の 1 回の引きのこれだけ
    private const float RootGrip = 0.8f;    // 儀式の終わりに、引く力がこの分だけ割られる (1 + RootGrip 倍の重さ)
    private const float Regrow = 0.3f;      // 誰も引いていない時に根が戻る速さ (目盛り/秒)
    private const float PullQuiet = 0.4f;   // これだけ引きが途絶えたら根が戻り始める
    private const float TapRate = 15f;      // 1 人が 1 秒に数えてもらえる連打の上限 (連射の道具と、端末による差を均す)
    private const float TapBurst = 6f;
    private const float LetGoAfter = 1.6f;  // 自分の端末: これだけ押さなかったら手を離す

    private static readonly List<Abyss> All = new();
    private static readonly List<(byte id, Vector2 at)> SiteBuf = new();

    private int _needed;
    private Ability _riteAbility;

    // 儀式 (全員の端末で同じ)
    private bool _rite;
    private float _riteEnds;       // Time.time
    private bool _riteBlocked;     // 引き剥がされた後、次の会議が終わるまで儀式はできない
    private float _peel;           // 綱引きの目盛り (0 = 根付いている・1 = 剥がれる)
    private int _peelCount;
    private uint _peelMask;        // 掴んでいる人 (全員の端末で同じ・体の姿勢と根の束を出す)
    private bool _cancelled;
    private int _warned;           // 残り時間の知らせを出した段

    // 本人の端末
    private bool _nearSite;
    private int _check;
    private float _stunUntil;

    // ホスト
    private readonly HashSet<byte> _peelers = new();
    private float _hostRiteStart, _peelSendT;
    private float _hostPull, _hostResist, _lastPullAt;   // この刻みに届いた引き・引き返しの回数
    private static readonly Dictionary<byte, (float tokens, float at)> TapBudget = new();

    // 自分の端末: 引き剥がしている相手の深淵 (255 = していない) と、ボタン
    private static byte _localPeeling = 255;
    private static Lifespan _peelLife;
    private static ModButton _peelButton;
    private static bool _peelLabelHolding;
    private static byte _localTapTarget = 255;   // 押した数を送る相手の深淵
    private static int _localTaps;
    private static float _localTapSent, _localLastTap;

    public bool InRite => _rite;

    // 自分の端末: 儀式・引き剥がし・引き剥がされた後で動けない
    internal static bool LocalBound
    {
        get
        {
            if (_localPeeling != 255 || _localCutting != 255) return true;
            if (RoleState.Local is not Abyss a) return false;
            if (a._rite) return true;
            if (a._stunUntil <= 0f) return false;
            if (Time.time < a._stunUntil) return true;
            a._stunUntil = 0f;
            return false;
        }
    }

    // 集める生贄の数 (試合の始めの人数で決まる・全員の端末で同じ)
    public int NeededNow => _needed;
    public int Gathered => Captive.CountBy(PlayerId);

    public override void OnAssigned()
    {
        int players = GameData.Instance ? GameData.Instance.PlayerCount : 15;
        _needed = players <= SmallRoom ? System.Math.Min(Needed, NeededSmall) : Needed;
        AddAbility(new Ability(new Text("Abyss.Sacrifice"), "abyss_sacrifice")
        {
            Target = AbilityTarget.Player,
            Cooldown = () => KillCooldown() * CooldownMul,
            CanTarget = (_, t) => !PortKit.IsImpostor(t),
            Usable = () => !_spent && Gathered < _needed,
            OnUsed = (user, t) =>
            {
                // 納棺: 棺が立ち上がって蓋が閉じるまで、受ける人はその場から動けない
                if (t.AmOwner) Captive.HoldLocalStill(CoffinArt.ShutAt + 0.3f);
                if (!MeetingHud.Instance) CoffinArt.Entomb(t.GetTruePosition());
                if (!AmongUsClient.Instance.AmHost) return;
                PortKit.After(CoffinArt.ShutAt, () =>
                {
                    if (!PortKit.Alive(user) || !PortKit.Alive(t)) return;
                    // 守り (身代わりなど) は普通のキルと同じく通す
                    string no;
                    UchuKit.AbilityKill = PlayerId;
                    try { no = BeforeMurderEvent.Ask(user, t); }
                    finally { UchuKit.AbilityKill = -1; }
                    if (no == null) Captive.HostTake(user, t);
                });
            },
        });
        _riteAbility = AddAbility(new Ability(new Text("Abyss.Rite"), "abyss_sacrifice")
        {
            CooldownAtStart = false,
            Duration = () => RiteSeconds,
            Cancellable = true,
            WhileStill = true,
            CancelLabel = new Text("Abyss.RiteCancel"),
            Usable = () => _rite || (AtSite && CanStartRite()),
            OnUse = () =>
            {
                if (_rite || !AtSite || !CanStartRite() || !PortKit.Alive(Player) || MeetingHud.Instance) return false;
                if (Player.MyPhysics && Player.MyPhysics.body) Player.MyPhysics.body.velocity = Vector2.zero;
                _cancelled = false;
                RiteCall.SendAs(Player, true);
                SetRite(Player, true);
                return true;
            },
            OnCancel = () => _cancelled = true,
            OnEnd = () =>
            {
                // 引き剥がされた時は先に _rite が下りている。時間まで続いたら完遂をホストへ、それ以外 (やめた・会議・死亡) は中止を配る
                if (!_rite) return;
                bool done = !_cancelled && PortKit.Alive(Player) && !MeetingHud.Instance && Time.time >= _riteEnds - 0.3f;
                if (done) DoneAsk.SendAs(Player, PlayerId);
                else
                {
                    RiteCall.SendAs(Player, false);
                    SetRite(Player, false);
                }
            },
        });
        FuneralHall.Register();
        FuneralHall.Venue.Opened = OnHallOpened;
        FuneralHall.Venue.Closed = OnHallClosed;
        All.Add(this);
        Lifespan.OnRelease(() =>
        {
            All.Remove(this);
            // 儀式の最中に役職が外れた時も、会場に人を残さない
            if (_rite) Annex.HostShut();
            if (_kneeling && CrewFlip.ClipOf(PlayerId) == KneelClip) CrewFlip.Stop(PlayerId);
            Overgrowth.Drop(PlayerId);
            // 掴んでいた人の姿勢と根の束を残さない
            SetPullers(0);
            TautRoots.ReleaseAll(PlayerId);
            if (_resistOwner == PlayerId) DropResistButton();
            if (All.Count == 0) { DropPeelButton(); ClearCut(); TestPull.Clear(); TapBudget.Clear(); _testResist = 0f; }
        });
        HookArt();
    }

    // 生贄の場の上にいるか。本人の端末は 8 tick ごとに調べた値、ホストが動かすボットは押した時に調べる
    private bool AtSite => IsLocal ? _nearSite : NearSite();

    // 生贄が揃い、場所が全部明かされていて、引き剥がされた後の待ちでない
    private bool CanStartRite() => !_spent && !_riteBlocked && !Flight.Battle.Active && OnSkeld && Gathered >= _needed && Captive.AllShownBy(PlayerId)
        && !Annex.Busy && !CriticalSabotage();

    // 時間切れで負けるサボタージュ (原子炉・酸素) が鳴っているか。儀式の部屋には幕が掛かって直しに入れなくなるので、その間は始めさせない
    private static bool CriticalSabotage()
    {
        var ship = ShipStatus.Instance;
        if (!ship) return false;
        var sys = ship.Systems;
        if (sys.ContainsKey(SystemTypes.Reactor) && sys[SystemTypes.Reactor].TryCast<ICriticalSabotage>() is { IsActive: true }) return true;
        return sys.ContainsKey(SystemTypes.LifeSupp) && sys[SystemTypes.LifeSupp].TryCast<LifeSuppSystemType>() is { IsActive: true };
    }

    // ---- 葬式会場 ----

    private static readonly List<Annex.Door> DoorBuf = new();
    private static readonly List<Annex.Door> DoorTry = new();
    private Vector2 _riteAt; // ホスト: 儀式を始めた所 (深淵は会場へ移るので、成った時の抜け殻はここに残す)

    // ホスト: 儀式を始めた場のある部屋の入り口に幕を掛け、会場を開く。部屋の外の場なら、いちばん近い入り口を持つ部屋
    private void HostOpenHall()
    {
        _riteAt = Player.GetTruePosition();
        var ship = ShipStatus.Instance;
        DoorBuf.Clear();
        var room = Terrain.TerrainDamage.RoomAt(_riteAt);
        if (room) Annex.FindDoors(room, DoorBuf);
        if (DoorBuf.Count == 0)
        {
            float best = float.MaxValue;
            foreach (var r in ship.AllRooms)
            {
                if (!r || !r.roomArea) continue;
                Annex.FindDoors(r, DoorTry);
                foreach (var d in DoorTry)
                {
                    float dx = d.X - _riteAt.x, dy = d.Y - _riteAt.y, q = dx * dx + dy * dy;
                    if (q >= best) continue;
                    best = q;
                    DoorBuf.Clear();
                    DoorBuf.AddRange(DoorTry);
                }
            }
        }
        if (!Annex.HostOpen(FuneralHall.Kind, DoorBuf)) Plugin.Logger.LogWarning($"[Abyss] hall not opened (doors={DoorBuf.Count})");
    }

    // 会場が開いた (全員の端末で): 儀式をしている本人は祭壇の前へ移る
    private static readonly List<byte> MournBuf = new();

    private static void OnHallOpened()
    {
        foreach (var a in All)
        {
            if (!a._rite) continue;
            // 祭壇に生贄の人の遺影を並べる
            Captive.Sites(a.PlayerId, SiteBuf);
            MournBuf.Clear();
            foreach (var s in SiteBuf) MournBuf.Add(s.id);
            FuneralHall.ShowPortraits(MournBuf);
            if (a.IsLocal) Annex.LocalPlace(FuneralHall.RiteX, FuneralHall.RiteY);
            else if (a.IsBot && AmongUsClient.Instance.AmHost)
            {
                // ホストが動かすボットは自分では移れないので、ホストが運ぶ
                a._botAway = true;
                a.Player.NetTransform.SnapTo(FxMath.V2(FuneralHall.RiteX, FuneralHall.RiteY + BotRootLift));
            }
        }
    }

    private const float BotRootLift = 0.3636f; // 体の根は足元よりこれだけ上
    private bool _botAway;

    // 会場が閉じた (全員の端末で): ホストが運んだボットを儀式を始めた所へ戻す
    private static void OnHallClosed()
    {
        foreach (var a in All)
        {
            if (!a._botAway) continue;
            a._botAway = false;
            if (a.Player) a.Player.NetTransform.SnapTo(FxMath.V2(a._riteAt.x, a._riteAt.y + BotRootLift));
        }
    }

    // 化物の戦いの舞台はスケルドだけ (試合の間は変わらないので 1 回だけ調べる)
    private static object _mapMatch;
    private static bool _onSkeld;
    private static bool OnSkeld
    {
        get
        {
            if (ReferenceEquals(_mapMatch, RoleState.Match)) return _onSkeld;
            var ship = ShipStatus.Instance;
            if (!ship) return false;
            _mapMatch = RoleState.Match;
            return _onSkeld = ship.Type == ShipStatus.MapType.Ship;
        }
    }

    // 化物が倒された後: 生贄も儀式も使えず、普通のキルを持つインポスターになる
    private bool _spent;
    public bool Spent => _spent;

    private static void OnBattleEnded(Flight.Battle.EndReason why, byte abyss)
    {
        if (RoleState.Of(PortKit.ById(abyss)) is Abyss husk) husk.Unroot();
        if (why is not (Flight.Battle.EndReason.MonsterDown or Flight.Battle.EndReason.AbyssGone)) return;
        if (why == Flight.Battle.EndReason.MonsterDown && RoleState.Of(PortKit.ById(abyss)) is Abyss a)
        {
            a._spent = true;
            // 隠していた本編のキルボタンを戻す
            var hud = Vanilla.Hud;
            if (a.IsLocal && PortKit.Alive(a.Player) && hud && hud.KillButton) hud.KillButton.gameObject.SetActive(true);
        }
        // 化物が倒れたら生贄は戻る
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) Captive.HostFreeBy(abyss);
    }

    // ---- 儀式の始まりと終わり ----

    private static readonly RemoteCall<bool> RiteCall = new("Abyss.Rite", Route.Anyone,
        (w, on) => w.Write(on), r => r.ReadBoolean(), (sender, on) => SetRite(sender, on));

    private static void SetRite(PlayerControl p, bool on)
    {
        if (RoleState.Of(p) is not Abyss a || a._rite == on) return;
        // 生贄の数や場の公開は端末ごとに届く時がずれるので、受け手は条件を見ない。ホストだけが確かめて、合わなければ止める
        if (on && AmongUsClient.Instance.AmHost && !a.CanStartRite())
        {
            HaltCall.Send(a.PlayerId);
            if (a.IsLocal && a._riteAbility.InEffect) a._riteAbility.EndEffect();
            return;
        }
        a._rite = on;
        a._peel = 0f;
        a._hostPull = a._hostResist = a._lastPullAt = 0f;
        if (on) { TestPull.Clear(); _testResist = 0f; }
        a._peelCount = 0;
        a.SetPullers(0);
        a._peelers.Clear();
        a._warned = 0;
        if (on)
        {
            float len = RiteSeconds;
            a._riteEnds = Time.time + len;
            a._hostRiteStart = Time.time;
            Hearing.Self("rite_orin", 0.8f);
            PortKit.Notice(new Text("Abyss.RiteAlarm").With("s", (int)len).ToString());
            if (AmongUsClient.Instance.AmHost) a.HostOpenHall();
        }
        else
        {
            StopLocalPeel(a.PlayerId);
            a.Unroot();
            if (!a.IsLocal) PortKit.Notice(new Text("Abyss.RiteStopped").ToString());
            else if (a._riteAbility.InEffect) a._riteAbility.EndEffect();
            Annex.HostShut();
        }
        Plugin.Logger.LogInfo($"[Abyss] rite {(on ? "start" : "stop")} by {a.PlayerId}");
    }

    // ホストが儀式を止める (深淵が倒れた・抜けた・会議が始まったのに、本人からの中止が届かない時の備え)
    private static readonly RemoteCall<byte> HaltCall = new("Abyss.Halt", Route.HostToAll,
        (w, id) => w.Write(id), r => r.ReadByte(), (_, id) => SetRite(PortKit.ById(id), false));

    private void HostHalt()
    {
        HaltCall.Send(PlayerId);
        SetRite(Player, false);
    }

    // 時間まで続いた: ホストが確かめて全員へ
    private static readonly RemoteCall<byte> DoneAsk = new("Abyss.DoneAsk", Route.ToHost,
        (w, id) => w.Write(id), r => r.ReadByte(), (sender, id) =>
        {
            if (RoleState.Of(sender) is not Abyss a || a.PlayerId != id || !a._rite || !PortKit.Alive(sender)) return;
            // 客の時計との差を見込んでも、始めてから短すぎる完遂は通さない (儀式は止める)
            if (Time.time - a._hostRiteStart < RiteSeconds - 1.5f) { a.HostHalt(); return; }
            DoneCall.Send(id);
            OnRiteDone(id);
            // 儀式が成った: 深淵は化物になり、体は抜け殻としてその場に残る
            string no = Flight.Battle.HostStart(sender, a._riteAt);
            if (no != null) Plugin.Logger.LogWarning($"[Abyss] battle refused: {no}");
        });

    private static readonly RemoteCall<byte> DoneCall = new("Abyss.Done", Route.HostToAll,
        (w, id) => w.Write(id), r => r.ReadByte(), (_, id) => OnRiteDone(id));

    // 儀式が成った (全員の端末で)。化物になる流れはここへつなぐ
    public static event System.Action<byte> OnRiteCompleted;

    private static void OnRiteDone(byte id)
    {
        if (RoleState.Of(PortKit.ById(id)) is not Abyss a || !a._rite) return;
        a._rite = false;
        a.SetPullers(0);
        // 呑まれた姿のまま抜け殻になる (戦いの始まりが届くまで姿勢を保つ)
        a._kneelUntil = Time.time + 3f;
        a._peelers.Clear();
        a._riteBlocked = true;
        StopLocalPeel(id);
        Annex.HostShut();
        Hearing.Self("rite_curtain_fall", 0.8f);
        PortKit.Notice(new Text("Abyss.RiteDone").ToString());
        Plugin.Logger.LogInfo($"[Abyss] rite done by {id}");
        try { OnRiteCompleted?.Invoke(id); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Abyss.OnRiteCompleted: {e}"); }
    }

    // ---- 引き剥がす ----

    private static readonly RemoteCall<(byte abyss, bool on)> PeelAsk = new("Abyss.PeelAsk", Route.ToHost,
        (w, m) => { w.Write(m.abyss); w.Write(m.on); }, r => (r.ReadByte(), r.ReadBoolean()), (sender, m) =>
        {
            if (!sender || RoleState.Of(PortKit.ById(m.abyss)) is not Abyss a) return;
            if (!m.on) { a._peelers.Remove(sender.PlayerId); return; }
            if (!a._rite || !CanPeel(sender) || !Within(sender, a.Player, PeelLeave)) return;
            a._peelers.Add(sender.PlayerId);
        });

    // キル役 (インポスター・キルボタンを持つ役職) はキルで止めるので、引き剥がすのはそれ以外の人
    private static bool CanPeel(PlayerControl p) => PortKit.Alive(p) && !PortKit.CanKillAnyone(p);

    // 連打の数 (自分の端末で数えて、まとめてホストへ)。引き剥がしている人なら引き、深淵本人なら引き返し
    private static readonly RemoteCall<(byte abyss, byte n)> PullCall = new("Abyss.Pull", Route.ToHost,
        (w, m) => { w.Write(m.abyss); w.Write(m.n); }, r => (r.ReadByte(), r.ReadByte()), (sender, m) =>
        {
            if (!sender || m.n == 0 || RoleState.Of(PortKit.ById(m.abyss)) is not Abyss a || !a._rite) return;
            byte id = sender.PlayerId;
            bool resist = id == a.PlayerId;
            if (!resist && !a._peelers.Contains(id)) return;
            if (resist && a._peelers.Count == 0) return;
            float n = Spend(id, m.n);
            if (resist) a._hostResist += n;
            else a._hostPull += n;
        });

    // 1 人が数えてもらえる連打を、1 秒あたりの上限で切る
    private static float Spend(byte id, int n)
    {
        float now = Time.time;
        var (tokens, at) = TapBudget.TryGetValue(id, out var b) ? b : (TapBurst, now);
        tokens = FxMath.Min(TapBurst, tokens + (now - at) * TapRate);
        float use = FxMath.Min(n, tokens);
        TapBudget[id] = (tokens - use, now);
        return use;
    }

    // 進みと人数 (ホスト → 全員・引き剥がしている間だけ)
    // 目盛りと掴んでいる人 (ホスト → 全員・引き剥がしている間だけ)
    private static readonly RemoteCall<(byte abyss, float peel, uint mask)> PeelCall = new("Abyss.Peel", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.peel); w.Write(m.mask); }, r => (r.ReadByte(), r.ReadSingle(), r.ReadUInt32()),
        (_, m) => OnPeel(m.abyss, m.peel, m.mask), Delivery.Queued);

    private static void OnPeel(byte id, float peel, uint mask)
    {
        if (RoleState.Of(PortKit.ById(id)) is not Abyss a || !a._rite) return;
        // 引かれて目盛りが進んだ時は根が大きく揺れ、引き返した時は小さく揺れる
        float d = peel - a._peel;
        if (d > 0.005f) Overgrowth.Tug(id, FxMath.Min(0.6f, d * 6f));
        else if (d < -0.005f && mask != 0u) Overgrowth.Tug(id, 0.15f);
        a._peel = peel;
        a.SetPullers(mask);
    }

    // 掴んでいる人が替わった (全員の端末で): 新しく掴んだ人は深淵の横で体を反らせて根を引き、離した人は姿勢を戻す
    private void SetPullers(uint mask)
    {
        uint was = _peelMask;
        _peelMask = mask;
        _peelCount = System.Numerics.BitOperations.PopCount(mask);
        if (was == mask) return;
        for (int i = 0; i < 32; i++)
        {
            uint bit = 1u << i;
            bool on = (mask & bit) != 0, before = (was & bit) != 0;
            if (on == before) continue;
            var p = PortKit.ById((byte)i);
            if (!p) continue;
            if (on) { PullPose(p, true); Hearing.At("funeral_cloth", p.GetTruePosition().x, p.GetTruePosition().y, 6f, 0.5f); }
            else
            {
                PullPose(p, false);
                TautRoots.Release(p.PlayerId, PlayerId);
            }
        }
    }

    private const string PullClip = "rootpull", ThrowClip = "rootthrow";

    private void PullPose(PlayerControl p, bool on)
    {
        if (on)
        {
            if (CrewFlip.ClipOf(p.PlayerId) != PullClip) CrewFlip.Play(p, PullClip);
            CrewFlip.Face(p.PlayerId, Player && Player.transform.position.x < p.transform.position.x);
        }
        else if (CrewFlip.ClipOf(p.PlayerId) == PullClip) CrewFlip.Stop(p.PlayerId);
    }

    // 毎 tick (全員の端末で): 掴んでいる人ごとに根の束を張る (張り = 目盛り・切れた割合 = 目盛り)
    private void TickRoots()
    {
        if (_peelMask == 0 || !_rite || !Player) return;
        for (int i = 0; i < 32; i++)
        {
            if ((_peelMask & (1u << i)) == 0) continue;
            var p = PortKit.ById((byte)i);
            if (!p) continue;
            if (CrewFlip.ClipOf(p.PlayerId) != PullClip) PullPose(p, true);
            TautRoots.Set(p, Player, 0.55f + 0.45f * _peel, _peel * 0.999f);
        }
    }

    // 引き剥がされた (ホスト → 全員)。mask = 引き剥がした人 (その人にだけ正体が分かる)
    private static readonly RemoteCall<(byte abyss, uint mask)> PeeledCall = new("Abyss.Peeled", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.mask); }, r => (r.ReadByte(), r.ReadUInt32()), (_, m) => OnPeeled(m.abyss, m.mask));

    private static void OnPeeled(byte id, uint mask)
    {
        var p = PortKit.ById(id);
        if (RoleState.Of(p) is not Abyss a || !a._rite) return;
        a._rite = false;
        a._peelers.Clear();
        a._riteBlocked = true;
        StopLocalPeel(id);
        Annex.HostShut();
        a.Rip(mask);
        var me = PlayerControl.LocalPlayer;
        if (a.IsLocal)
        {
            // 投げ飛ばされて着地してから動けない時間を数える
            a._stunUntil = Time.time + ThrowSeconds + PeelStun;
            a._riteAbility.EndEffect();
            PortKit.Notice(new Text("Abyss.Peeled").ToString());
        }
        else if (me && (mask & (1u << me.PlayerId)) != 0 && p.Data != null)
            PortKit.Notice(new Text("Abyss.PeeledBy").With("name", p.Data.PlayerName).ToString());
        else PortKit.Notice(new Text("Abyss.RiteStopped").ToString());
        Hearing.Self("rite_roots_burst", 0.6f);
        Plugin.Logger.LogInfo($"[Abyss] rite peeled {id} mask {mask}");
    }

    private const float ThrowSeconds = 1.3f; // 投げ飛ばされて起き上がるまで (吹っ飛びの空中・跳ね・滑り・起き上がり)

    // 剥がれた (全員の端末で): 根が全部切れ、掴んでいた人は踏み込んで投げる。深淵の体は根の殻から抜けて投げ飛ばされ、殻はその場で崩れる
    private void Rip(uint mask)
    {
        byte thrower = 255;
        for (int i = 0; i < 32; i++)
        {
            if ((mask & (1u << i)) == 0) continue;
            var p = PortKit.ById((byte)i);
            if (!p) continue;
            if (thrower == 255) thrower = (byte)i;
            TautRoots.SnapAll(p.PlayerId, PlayerId);
            bool left = Player && Player.transform.position.x < p.transform.position.x;
            CrewFlip.Stop(p.PlayerId);
            if (CrewFlip.Play(p, ThrowClip)) CrewFlip.Face(p.PlayerId, left);
        }
        SetPullers(0);
        _peelMask = 0;
        Overgrowth.Tear(PlayerId);
        _kneeling = false;
        _kneelUntil = 0f;
        _unrooting = false;
        if (CrewFlip.ClipOf(PlayerId) == KneelClip) CrewFlip.Stop(PlayerId);
        if (thrower != 255 && Player) DuelTumble.Launch(PlayerId, thrower);
        else Unroot();
    }

    private static bool Within(PlayerControl a, PlayerControl b, float reach)
    {
        if (!a || !b) return false;
        Vector2 p = a.GetTruePosition(), q = b.GetTruePosition();
        float dx = p.x - q.x, dy = p.y - q.y;
        return dx * dx + dy * dy <= reach * reach;
    }

    private static void StopLocalPeel(byte abyss)
    {
        if (_localPeeling == abyss) _localPeeling = 255;
    }

    private static void DropPeelButton()
    {
        ClearTaps();
        UI.TugHud.Close();
        _peelLife?.Release();
        _peelLife = null;
        _peelButton = null;
        _peelLabelHolding = false;
        _localPeeling = 255;
    }

    private static byte _resistOwner = 255;   // 【根を張る】を出している深淵 (役職が外れた時に、本人かを Player 抜きで見る)

    private static void DropResistButton()
    {
        _resistOwner = 255;
        ClearTaps();
        UI.TugHud.Close();
    }

    private static void ClearTaps()
    {
        _localTaps = 0;
        _localTapTarget = 255;
    }

    // 押した数を数える (自分の端末)。相手が変わったら数え直す
    private static void Tap(byte abyss)
    {
        if (_localTapTarget != abyss) { _localTapTarget = abyss; _localTaps = 0; }
        if (_localTaps < 250) _localTaps++;
        _localLastTap = Time.time;
        Overgrowth.Tug(abyss, 0.12f);
    }

    // 数えた分を間隔を空けてまとめて送る
    private static void FlushTaps()
    {
        if (_localTaps == 0 || _localTapTarget == 255 || Time.time - _localTapSent < PeelSendEvery) return;
        _localTapSent = Time.time;
        PullCall.Send((_localTapTarget, (byte)System.Math.Min(_localTaps, 12)));
        _localTaps = 0;
    }

    // ---- 場を断つ (化物との戦いの間) ----
    // インポスター以外の人が生贄の場のそばで【断つ】を押して留まると、その場が断たれる:
    // 化物の耐久が減って怯み、その場の人がその場で戻る。何人かでやると人数分だけ速い

    private static byte _localCutting = 255;                       // 自分が断っている場 (囚われた人の番号・255 = していない)
    private static Lifespan _cutLife;
    private static ModButton _cutButton;
    private static bool _cutLabelHolding;
    private static readonly Dictionary<byte, float> CutProgress = new();   // 場 → 進み (秒・全員の端末で同じ)
    private static readonly Dictionary<byte, byte> Cutters = new();        // ホスト: 断っている人 → 場
    private static readonly List<byte> CutBuf = new();
    private static float _cutSendT;

    private static readonly RemoteCall<(byte site, bool on)> CutAsk = new("Abyss.CutAsk", Route.ToHost,
        (w, m) => { w.Write(m.site); w.Write(m.on); }, r => (r.ReadByte(), r.ReadBoolean()), (sender, m) =>
        {
            if (!sender) return;
            if (!m.on) { Cutters.Remove(sender.PlayerId); return; }
            if (!CanCut(sender) || !Captive.TrySite(m.site, out var at) || !Near(sender, at, PeelLeave)) return;
            Cutters[sender.PlayerId] = m.site;
        });

    // 進み (ホスト → 全員・断っている間だけ)。255 秒以上にはならないので 0.1 秒刻みの 1 バイトで足りない分は float で送る
    private static readonly RemoteCall<(byte site, float t)> CutCall = new("Abyss.Cut", Route.HostToAll,
        (w, m) => { w.Write(m.site); w.Write(m.t); }, r => (r.ReadByte(), r.ReadSingle()), (_, m) => CutProgress[m.site] = m.t, Delivery.Queued);

    private static bool CanCut(PlayerControl p) =>
        Flight.Battle.Active && PortKit.Alive(p) && !PortKit.IsImpostor(p) && p.PlayerId != Flight.Battle.AbyssId && p.PlayerId != Flight.Battle.SeatPid && !p.inVent;

    private static bool Near(PlayerControl p, Vector2 at, float reach)
    {
        Vector2 q = p.GetTruePosition();
        float dx = q.x - at.x, dy = q.y - at.y;
        return dx * dx + dy * dy <= reach * reach;
    }

    private static void ClearCut()
    {
        Cutters.Clear();
        CutProgress.Clear();
        _localCutting = 255;
        _cutLife?.Release();
        _cutLife = null;
        _cutButton = null;
        _cutLabelHolding = false;
    }

    // ホスト: 断っている人を数えて進める (CheckEvery 回に 1 度)
    private static void HostCutTick()
    {
        if (Cutters.Count == 0) return;
        CutBuf.Clear();
        foreach (var kv in Cutters)
        {
            var p = PortKit.ById(kv.Key);
            if (!CanCut(p) || !Captive.TrySite(kv.Value, out var at) || !Near(p, at, PeelLeave)) { CutBuf.Add(kv.Key); continue; }
            CutProgress.TryGetValue(kv.Value, out float t);
            CutProgress[kv.Value] = t + Dt;
        }
        foreach (byte id in CutBuf) Cutters.Remove(id);
        CutBuf.Clear();
        float need = CutSeconds;
        foreach (var kv in CutProgress) if (kv.Value >= need) CutBuf.Add(kv.Key);
        foreach (byte site in CutBuf)
        {
            CutProgress.Remove(site);
            Plugin.Logger.LogInfo($"[Abyss] site cut {site}");
            Flight.Battle.HostSever(CutDamage / 100f);
            Captive.HostFree(site);
        }
        // 場を全部断たれた化物は落ちる
        if (CutBuf.Count > 0 && Flight.Battle.Active && Captive.CountBy(Flight.Battle.AbyssId) == 0)
            Flight.Battle.HostEnd(Flight.Battle.EndReason.MonsterDown);
        if (CutBuf.Count > 0)
        {
            var gone = new List<byte>();
            foreach (var kv in Cutters) if (CutBuf.Contains(kv.Value)) gone.Add(kv.Key);
            foreach (byte id in gone) Cutters.Remove(id);
            foreach (byte site in CutBuf) CutCall.Send((site, need));
        }
        if ((_cutSendT -= Dt) > 0f) return;
        _cutSendT = PeelSendEvery;
        foreach (var kv in CutProgress) CutCall.Send((kv.Key, kv.Value));
    }

    // インポスター以外の人の端末: 戦いの間、生贄の場のそばで【断つ】を出す。もう一度押すとやめる (押している間は動けない)
    private static void TickCutButton()
    {
        if (!Flight.Battle.Active)
        {
            if (_cutLife != null || CutProgress.Count > 0 || Cutters.Count > 0) ClearCut();
            return;
        }
        var me = PlayerControl.LocalPlayer;
        byte near = 255;
        if (CanCut(me) && !MeetingHud.Instance)
        {
            SiteBuf.Clear();
            Captive.Sites(Flight.Battle.AbyssId, SiteBuf);
            foreach (var (id, at) in SiteBuf)
                if (Near(me, at, _localCutting == id ? PeelLeave : SiteReach)) { near = id; break; }
        }
        if (_localCutting != 255 && near != _localCutting)
        {
            CutAsk.Send((_localCutting, false));
            _localCutting = 255;
        }
        if (near == 255)
        {
            if (_cutLife != null) { _cutLife.Release(); _cutLife = null; _cutButton = null; _cutLabelHolding = false; }
            return;
        }
        if (_cutLife == null || _cutLife.IsDead)
        {
            if (!Vanilla.Hud) return;
            _cutLife = RoleState.Match.Child();
            _cutButton = ModButton.Create(_cutLife, ButtonIcons.Get("abyss_sacrifice"), new Text("Abyss.Cut"), 0f, () =>
            {
                var local = PlayerControl.LocalPlayer;
                if (_localCutting != 255)
                {
                    CutAsk.Send((_localCutting, false));
                    _localCutting = 255;
                    return false;
                }
                if (!CanCut(local)) return false;
                SiteBuf.Clear();
                Captive.Sites(Flight.Battle.AbyssId, SiteBuf);
                foreach (var (id, at) in SiteBuf)
                {
                    if (!Near(local, at, SiteReach)) continue;
                    if (local.MyPhysics && local.MyPhysics.body) local.MyPhysics.body.velocity = Vector2.zero;
                    _localCutting = id;
                    CutAsk.Send((id, true));
                    break;
                }
                return false;
            });
        }
        if (_cutButton == null) return;
        bool holding = _localCutting != 255;
        if (holding != _cutLabelHolding)
        {
            _cutLabelHolding = holding;
            _cutButton.SetLabel(new Text(holding ? "Abyss.PeelStop" : "Abyss.Cut").ToString());
        }
        CutProgress.TryGetValue(near, out float done);
        _cutButton.ShowGauge(done, CutSeconds, null);
    }

    // 確認用: ホストがその人を、その場を断つ側へ入れる
    internal static void HostTestCut(byte cutter, byte site) => Cutters[cutter] = site;

    // 確認用の 1 行
    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var a in All)
            sb.Append($"[{a.PlayerId} spent={a._spent} n={a.Gathered}/{a._needed} shown={Captive.AllShownBy(a.PlayerId)} rite={a._rite} left={(a._rite ? a._riteEnds - Time.time : 0f):F1} peel={a._peel:F2}x{a._peelCount} peelers={a._peelers.Count} grow={a.RiteProgress:F2} vine={Overgrowth.Has(a.PlayerId)} blocked={a._riteBlocked} near={a._nearSite}] ");
        foreach (var kv in CutProgress) sb.Append($"cut[{kv.Key}]={kv.Value:F1} ");
        return sb.Append($"cutters={Cutters.Count} localPeel={_localPeeling} localCut={_localCutting} bound={LocalBound}").ToString();
    }

    // 確認用: ホストがその人を引き剥がす側へ入れ、毎秒 rate 回の連打で引かせる (ダミーは押せないので)。
    // abyss と peeler が同じなら、深淵が毎秒 rate 回引き返す
    private static readonly Dictionary<byte, float> TestPull = new();
    private static float _testResist;

    internal static void HostTestPeel(byte abyss, byte peeler, float rate = MashRate)
    {
        if (RoleState.Of(PortKit.ById(abyss)) is not Abyss a || !a._rite) return;
        if (abyss == peeler) { _testResist = rate; return; }
        if (rate <= 0f) { TestPull.Remove(peeler); a._peelers.Remove(peeler); return; }
        a._peelers.Add(peeler);
        TestPull[peeler] = rate;
    }

    // 儀式の進み (0〜1・全員の端末で同じ)
    private float RiteProgress => _rite ? FxMath.Clamp01(1f - (_riteEnds - Time.time) / RiteSeconds) : 0f;

    // ホスト: 届いた連打で綱を動かす。体が植物に近いほど引く力が割られ、誰も引かないと根が戻る
    private void HostPeelTick()
    {
        if (!PortKit.Alive(Player) || MeetingHud.Instance || Time.time - _hostRiteStart > RiteSeconds + 3f) { HostHalt(); return; }
        _peelers.RemoveWhere(id =>
        {
            var q = PortKit.ById(id);
            bool gone = !CanPeel(q) || !Within(q, Player, PeelLeave);
            if (gone) TestPull.Remove(id);
            return gone;
        });
        foreach (var kv in TestPull) if (_peelers.Contains(kv.Key)) _hostPull += kv.Value * Dt;
        if (_testResist > 0f && _peelers.Count > 0) _hostResist += _testResist * Dt;
        float per = 1f / (FxMath.Max(PeelSeconds, 0.5f) * MashRate);
        float grip = 1f + RootGrip * RiteProgress;
        float d = _hostPull * per / grip - _hostResist * per * ResistShare;
        float now = Time.time;
        if (_hostPull > 0f) _lastPullAt = now;
        _hostPull = _hostResist = 0f;
        if (now - _lastPullAt > PullQuiet) d -= Regrow * Dt;
        float was = _peel;
        float next = FxMath.Clamp01(_peel + d);
        if (next >= 1f)
        {
            uint mask = 0;
            foreach (byte id in _peelers) mask |= 1u << id;
            PeeledCall.Send((PlayerId, mask));
            OnPeeled(PlayerId, mask);
            return;
        }
        uint pm = 0;
        foreach (byte pid in _peelers) pm |= 1u << pid;
        bool countChanged = pm != _peelMask;
        _peelSendT -= Dt;
        if (!countChanged && (_peelSendT > 0f || (next == was && next == 0f))) { _peel = next; return; }
        _peelSendT = PeelSendEvery;
        PeelCall.Send((PlayerId, next, pm));
        OnPeel(PlayerId, next, pm);
    }

    // キル役でない人の端末: 儀式中の深淵のそばに【引き剥がす】を出す。押すと根を掴み、続けて押すたびに引く。
    // しばらく押さないと手を離す (掴んでいる間は動けない)。いる深淵の 1 人目が回す
    private static void TickPeelButton()
    {
        var me = PlayerControl.LocalPlayer;
        Abyss near = null;
        if (CanPeel(me) && !MeetingHud.Instance)
            foreach (var a in All)
                if (a._rite && Within(me, a.Player, _localPeeling == a.PlayerId ? PeelLeave : PeelReach)) { near = a; break; }
        if (_localPeeling != 255 && (near == null || near.PlayerId != _localPeeling || Time.time - _localLastTap > LetGoAfter))
        {
            PeelAsk.Send((_localPeeling, false));
            _localPeeling = 255;
            ClearTaps();
            UI.TugHud.Close();
        }
        if (near == null)
        {
            if (_peelLife != null) DropPeelButton();
            return;
        }
        if (_peelLife == null || _peelLife.IsDead)
        {
            if (!Vanilla.Hud) return;
            _peelLife = RoleState.Match.Child();
            _peelButton = ModButton.Create(_peelLife, ButtonIcons.Get("abyss_sacrifice"), new Text("Abyss.Peel").ToString(), 0f, () =>
            {
                Abyss target = null;
                var local = PlayerControl.LocalPlayer;
                foreach (var a in All) if (a._rite && Within(local, a.Player, _localPeeling == a.PlayerId ? PeelLeave : PeelReach)) { target = a; break; }
                if (target == null || _localPeeling == target.PlayerId) return false;
                if (local.MyPhysics && local.MyPhysics.body) local.MyPhysics.body.velocity = Vector2.zero;
                _localPeeling = target.PlayerId;
                _localLastTap = Time.time;
                StepIn(local, target.Player);
                PeelAsk.Send((target.PlayerId, true));
                return false;
            });
        }
        if (_peelButton == null) return;
        bool holding = _localPeeling != 255;
        if (holding != _peelLabelHolding)
        {
            _peelLabelHolding = holding;
            _peelButton.SetLabel(new Text(holding ? "Abyss.PeelPull" : "Abyss.Peel").ToString());
        }
        _peelButton.ShowGauge(near._peel, 1f, near._peelCount > 0 ? near._peelCount.ToString() : null);
        if (!holding) return;
        // 掴んでいる間: カメラが寄り、画面のどこを押しても引く
        UI.TugHud.Keep(near._peel, "Abyss.TugPull");
        for (int n = UI.TugHud.TakePresses(); n > 0; n--) Tap(near.PlayerId);
        FlushTaps();
    }

    private const float GripGap = 1.0f; // 掴む人の足元と深淵の足元の横の間 (伸ばした手が体に届く)

    // 掴んだ: 深淵の横 (来た側) へ詰めて、根に手を掛ける
    private static void StepIn(PlayerControl me, PlayerControl abyss)
    {
        if (!me || !abyss) return;
        Vector2 a = abyss.GetTruePosition(), m = me.GetTruePosition();
        float side = m.x >= a.x ? 1f : -1f;
        var to = FxMath.V2(a.x + side * GripGap, a.y);
        if (!Pusher.CanStand(to)) return;
        // 壁や幕を挟んだ向こうへは詰めない
        float ddx = to.x - m.x, ddy = to.y - m.y, dd = FxMath.Sqrt(ddx * ddx + ddy * ddy);
        if (dd > 0.01f && PhysicsHelpers.AnyNonTriggersBetween(m, FxMath.V2(ddx / dd, ddy / dd), dd, Constants.ShipAndObjectsMask | Constants.ShadowMask)) return;
        Vector3 root = me.transform.position;
        Teleport.Self(FxMath.V2(to.x + root.x - m.x, to.y + root.y - m.y));
    }

    // 深淵本人の端末: 引かれている間だけ、カメラが寄って画面のどこを押しても根を張って引き返す
    private void TickResistButton()
    {
        if (!_rite || _peelCount == 0 || !PortKit.Alive(Player) || MeetingHud.Instance)
        {
            if (_resistOwner == PlayerId) DropResistButton();
            return;
        }
        _resistOwner = PlayerId;
        UI.TugHud.Keep(1f - _peel, "Abyss.TugResist");
        for (int n = UI.TugHud.TakePresses(); n > 0; n--) Tap(PlayerId);
        FlushTaps();
    }

    // 儀式の間は、棺の前にうずくまって手を合わせる (全員の端末で。他の演出に断られた時は次の回にもう一度流す)。
    // 体は儀式の進みにつれて根と花に呑まれていく。成った後の抜け殻 (化物と戦っている間) は呑まれたまま。
    // 止まった時は根が枯れて引くまで姿勢を保ってから立ち上がる
    private const string KneelClip = "mourn";
    private bool _kneeling;
    private float _kneelUntil;     // 枯れ終わるまで姿勢を保つ (Time.time)
    private bool _unrooting;       // 枯れ始めた (立ち上がるまで)

    private bool Husk => Flight.Battle.Active && Flight.Battle.AbyssId == PlayerId;

    private void Kneel()
    {
        bool hold = _rite || Husk || Time.time < _kneelUntil;
        if (hold)
        {
            if (!CrewFlip.IsPlaying(PlayerId)) _kneeling = CrewFlip.Play(Player, KneelClip);
            bool posed = CrewFlip.ClipOf(PlayerId) == KneelClip;
            if (_rite || Husk) _unrooting = false;
            if (posed && (_rite || Husk)) Overgrowth.Grow(Player, _rite ? RiteProgress : 1f);
            else if (!posed) Overgrowth.Drop(PlayerId);
        }
        else if (_kneeling)
        {
            // 呑まれたままなら、先に枯らしてから立ち上がる
            if (Overgrowth.Has(PlayerId) && !_unrooting) { Unroot(); if (_kneelUntil > Time.time) return; }
            _kneeling = false;
            _kneelUntil = 0f;
            _unrooting = false;
            Overgrowth.Drop(PlayerId);
            if (CrewFlip.ClipOf(PlayerId) == KneelClip) CrewFlip.Stop(PlayerId);
        }
    }

    // 儀式・抜け殻が終わった (全員の端末で): 根が枯れて引き、引き終わってから立ち上がる
    private void Unroot()
    {
        float t = Overgrowth.Wither(PlayerId);
        _unrooting = true;
        _kneelUntil = t > 0f ? Time.time + t : 0f;
    }

    // 残り時間の知らせ (全員の端末で・半分と残り 5 秒)
    private void WarnTick()
    {
        float left = _riteEnds - Time.time;
        int stage = left <= 5f ? 2 : left <= RiteSeconds * 0.5f ? 1 : 0;
        if (stage <= _warned) return;
        _warned = stage;
        Hearing.Self("rite_orin", 0.6f);
        PortKit.Notice(new Text("Abyss.RiteLeft").With("s", (int)System.MathF.Ceiling(left)).ToString());
    }

    // 生贄の場の絵: 場所が明かされたら棺を出し、戻ったら片付ける (試合に 1 回だけつなぐ)
    private static object _artMatch;

    private static void HookArt()
    {
        if (ReferenceEquals(_artMatch, RoleState.Match)) return;
        _artMatch = RoleState.Match;
        Captive.OnSiteShown += ShowSite;
        Captive.OnFreed += HideSite;
        Flight.Battle.Ended += OnBattleEnded;
        RoleState.Match.OnRelease(() =>
        {
            Captive.OnSiteShown -= ShowSite;
            Captive.OnFreed -= HideSite;
            Flight.Battle.Ended -= OnBattleEnded;
            _mapMatch = null;
            CoffinArt.Clear();
            _artMatch = null;
        });
    }

    private static void ShowSite(byte id, Vector2 at)
    {
        var p = PortKit.ById(id);
        int c = p && p.Data != null ? p.Data.DefaultOutfit.ColorId : -1;
        var bloom = c >= 0 && c < Palette.PlayerColors.Length ? (UnityEngine.Color)Palette.PlayerColors[c] : UnityEngine.Color.white;
        CoffinArt.ShowSite(id, at, bloom);
    }

    private static void HideSite(byte id, Vector2 at) => CoffinArt.HideSite(id);

    private static float KillCooldown()
    {
        var o = GameOptionsManager.Instance?.CurrentGameOptions;
        return o != null ? o.GetFloat(FloatOptionNames.KillCooldown) : 25f;
    }

    public override void OnFixedUpdate()
    {
        Captive.Tick();
        if (IsLocal && !_spent) UchuKit.HideKillButton();
        if (++_check < CheckEvery) return;
        _check = 0;
        if (All.Count > 0 && All[0] == this) CoffinArt.Tick(CheckEvery);
        if (_rite && AmongUsClient.Instance.AmHost) HostPeelTick();
        if (_rite) WarnTick();
        if (_rite) FuneralHall.SetBloom(1f - (_riteEnds - Time.time) / RiteSeconds);
        if (_rite) TickRoots();
        Kneel();
        // 完遂の返事も中止も届かなかった時に、本人が動けないまま残らないようにする
        if (_rite && IsLocal && Time.time > _riteEnds + 4f)
        {
            RiteCall.SendAs(Player, false);
            SetRite(Player, false);
        }
        if (IsLocal) _nearSite = !_rite && CanStartRite() && NearSite();
        if (IsLocal) TickResistButton();
        if (All.Count > 0 && All[0] == this)
        {
            TickPeelButton();
            TickCutButton();
            if (Flight.Battle.Active && AmongUsClient.Instance.AmHost) HostCutTick();
        }
    }

    private bool NearSite()
    {
        SiteBuf.Clear();
        Captive.Sites(PlayerId, SiteBuf);
        Vector2 p = Player.GetTruePosition();
        foreach (var (_, at) in SiteBuf)
        {
            float dx = p.x - at.x, dy = p.y - at.y;
            if (dx * dx + dy * dy <= SiteReach * SiteReach) return true;
        }
        return false;
    }

    // 普通のキルはできない
    [HostOnly]
    private void OnBeforeMurder(BeforeMurderEvent e)
    {
        if (e.Canceled || !e.Killer || e.Killer.PlayerId != PlayerId || e.Target.PlayerId == PlayerId) return;
        if (!_spent && UchuKit.AbilityKill != PlayerId) e.Cancel("abyss has no normal kill");
    }

    // 会議の頭に、集まった生贄の数を全員へ知らせる
    private void OnMeetingStart(MeetingStartEvent e)
    {
        int n = Gathered;
        if (n == 0) return;
        PortKit.Notice(new Text("Abyss.MeetingCount").With("n", n).With("max", _needed).ToString());
    }

    // 引き剥がされた後の待ちは、次の会議が終わるまで
    private void OnMeetingEnd(MeetingEndEvent e)
    {
        _riteBlocked = false;
        _stunUntil = 0f;
    }

    // 深淵が倒れたら生贄は戻る (会議・追放の最中なら、歩けるようになってから)。地形で死んだ時も同じ
    [HostOnly, OnlyMine]
    private void OnMurdered(PlayerMurderedEvent e) => Captive.HostFreeBy(PlayerId);

    [HostOnly, OnlyMine]
    private void OnExiled(PlayerExiledEvent e) => Captive.HostFreeBy(PlayerId);

    [HostOnly, OnlyMine]
    private void OnTerrainKilled(TerrainKilledEvent e) => Captive.HostFreeBy(PlayerId);
}
