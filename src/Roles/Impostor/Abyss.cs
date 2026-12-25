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
// 要る数の生贄の場所が明かされたら、生贄の場の上で儀式を始められる。儀式の間は動けず、全員に残り時間が知らされ、会議は開けない。
// 儀式を始めると、生贄の場がある部屋の全部に幕が掛かる。始めた部屋の幕だけが儀式の会場へつながり、ほかは誰もいない会場へつながる。
// 止め方 = 深淵を倒す / キル役でない人がそばで【引き剥がす】を押して根を掴み、連打で引く (綱引き)。
// 剥がすのに要る人数は、儀式を始めた時に引ける人の数で決まり、要る数より多く集めた生贄 1 人につき 1 人増える。足りない間は目盛りが途中で止まる。
// 深淵は【根を張る】の連打で引き返せる。体が植物に近づくほど (儀式の終わりに近いほど) 根が強い
public sealed class Abyss : RoleBase
{
    public override Team BaseTeam => Team.Impostor;
    public override string Color => "#FF1919";
    public override Text Name => new("Abyss.Name");
    public override string Reading => "のうかんし";
    public override Text Blurb => new("Abyss.Blurb");
    public override int MaxCount => 1;
    public override Epithet Epithet => Epithet.Brigade;
    public override bool AnnounceEpithet => AnnounceSlot;
    public override HelpSection[] HelpSections => new HelpSection[] { new("Abyss.Sacrifice", "abyss_sacrifice"), new("Abyss.Rite", "abyss_sacrifice") };



    public override (Text note, (Text label, System.Func<string> start)[] buttons)? Practice => (new Text("Spar.PracticeNote"), new (Text, System.Func<string>)[]
    {
        (new Text("Spar.PracticeShip"), () => Flight.Spar.Practice(true)),
        (new Text("Spar.PracticeMonster"), () => Flight.Spar.Practice(false)),
    });

    public static readonly IntOpt Needed = new("Abyss.Needed", 3, 1, 6);
    public static readonly IntOpt NeededSmall = new("Abyss.NeededSmall", 2, 1, 6);
    public static readonly IntOpt NeededLarge = new("Abyss.NeededLarge", 4, 1, 6);
    // 化物との戦いの化物の強さ (耐久と、技・吐く弾の傷をまとめて掛ける倍率)
    public static readonly IntOpt Strength = new("Abyss.Strength", 100, 50, 200, 10, "%");
    public static readonly BoolOpt AnnounceSlot = new("Abyss.AnnounceSlot", true);
    internal static float StrengthMul => Strength / 100f;
    public static readonly IntOpt Extra = new("Abyss.Extra", 2, 0, 3);
    public static readonly FloatOpt CooldownMul = new("Abyss.CooldownMul", 1.3f, 1f, 3f, 0.1f, "x");
    public static readonly FloatOpt RiteSeconds = new("Abyss.RiteSeconds", 25f, 10f, 60f, 2.5f, "s");
    public static readonly IntOpt PullShare = new("Abyss.PullShare", 35, 15, 70, 5, "%");
    public static readonly FloatOpt PullSeconds = new("Abyss.PullSeconds", 2.5f, 1f, 10f, 0.5f, "s");
    public static readonly FloatOpt PeelStun = new("Abyss.PeelStun", 5f, 0f, 15f, 0.5f, "s");

    // この人数以下で始まった試合は「少人数の時の生贄の数」を、LargeRoom 人以上は「大人数の時の生贄の数」を使う。
    // 生贄にできる人の数に合わせて、集める数を部屋の大きさで分ける
    private const int SmallRoom = 9;
    private const int LargeRoom = 15;

    private const float SiteReach = 1.1f;   // 儀式を始められる、生贄の場からの距離
    private const float PeelReach = 1.3f;   // 引き剥がせる、深淵からの距離
    private const int CheckEvery = 8;
    private const float PeelLeave = 1.9f;   // これより離れた人は引き剥がしから外れる
    private static readonly float Dt = Time.fixedDeltaTime * CheckEvery; // ホストが引き剥がしを進める刻み (CheckEvery 回に 1 度)
    private const float PeelSendEvery = 0.25f;
    // 綱引き。要る人数がちょうど揃って全員が MashRate で引くと、抵抗も根の重さも無い時に PullSeconds で剥がれる
    private const float MashRate = 7f;      // 基準にする連打の速さ (回/秒)
    private const float ResistShare = 0.28f; // 深淵が MashRate で引き返した時に打ち消す分 (要る人数が揃った引きを 1 として)
    private const int MinPullers = 2;       // 引ける人が 2 人以上いる時に、剥がすのに要る最少の人数
    private const float RootGrip = 0.8f;    // 儀式の終わりに、引く力がこの分だけ割られる (1 + RootGrip 倍の重さ)
    private const float Regrow = 0.3f;      // 誰も引いていない時に根が戻る速さ (目盛り/秒)
    private const float PullQuiet = 0.4f;   // これだけ引きが途絶えたら根が戻り始める
    private const float TapRate = 15f;      // 1 人が 1 秒に数えてもらえる連打の上限 (連射の道具と、端末による差を均す)
    private const float TapBurst = 6f;
    private const float IdleSendEvery = 1f; // 誰も掴んでいない間に、要る人数を配り直す間隔
    private const int SiteMax = 5;          // 上乗せを入れて集められる生贄の上限 (遺影の並ぶ数と、場を断つ傷の合計に合わせる)
    private const float LetGoAfter = 1.6f;  // 自分の端末: これだけ押さなかったら手を離す

    private static readonly List<Abyss> All = new();
    // この試合に深淵がいるか (役職が配られた後)
    internal static bool AnyInMatch => All.Count > 0;
    private static readonly List<(byte id, Vector2 at)> SiteBuf = new();

    [Carry] private int _needed;
    private Ability _riteAbility;

    // 儀式 (全員の端末で同じ)
    private bool _rite;
    private float _riteEnds;       // Time.time
    private float _riteDelay;      // 会場の中の爆発で遅れた秒の合計 (全員の端末で同じ・Delay で足す)
    private float _hostDelayAt = -10f, _hostDelayRecent; // ホスト: 最後に遅れを送った時刻と、その前後 DelayInFlight 秒に送った合計
    [Carry] private bool _riteBlocked;     // 引き剥がされた・自分でやめた後、次の会議が終わるまで儀式はできない
    [Carry] private float _blockedFor;     // できなくなってから過ぎた秒 (会議が来なくても Captive.WaitSec で解く)
    private float _peel;           // 綱引きの目盛り (0 = 根付いている・1 = 剥がれる)
    private int _peelCount;
    private uint _peelMask;        // 掴んでいる人 (全員の端末で同じ・体の姿勢と根の束を出す)
    private int _need;             // 剥がすのに要る人数 (ホストが決めて配る・0 = まだ届いていない)
    private bool _cancelled;
    private int _warned;           // 残り時間の知らせを出した段

    // 本人の端末
    private bool _nearSite;
    private int _check;
    private float _stunUntil;

    // ホスト
    private readonly HashSet<byte> _peelers = new();
    private float _hostRiteStart; // PortKit.RealNow
    private float _peelSendT;
    private bool _hostTicked;      // この儀式を、終わる前からホストとして見ている
    private int _needBase;         // 始めた時に決めた要る人数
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

    // 化物を呼んだ人がまだ立っているか。byAbyss = 始まった時に深淵だったか
    // (生きたまま別の役職へ替えられた時も、呼んだ人はいなくなったと見る。確かめ用に深淵でない人で始めた時は生死だけ)
    internal static bool Stands(byte id, bool byAbyss) => PortKit.Alive(PortKit.ById(id)) && (!byAbyss || RoleState.Of(id) is Abyss);

    // 誰かの儀式の間と、儀式が成ってから戦いが始まるまで (全員の端末で同じ)。会議を止める判定から毎 tick 読まれる
    public static bool RiteOn { get; private set; }
    private static bool _handover;             // 儀式が成り、戦いの始まりが届くのを待っている
    private const float HandoverSeconds = 3f;

    private static void RefreshRiteOn()
    {
        bool on = _handover;
        foreach (var a in All) if (a._rite) { on = true; break; }
        if (RiteOn == on) return;
        RiteOn = on;
        // 儀式の間には戻れない (会場の中にいた人の位置や儀式の進みと食い違う)。会議と同じく、終わった時に時戻しの記録を捨てる
        // 時が戻っている途中に始まって断られた儀式では捨てない (捨てると、位置やタスクが戻らないまま終わる)
        if (!on && !TimeRewind.Playing) TimeRewind.Clear();
        // 止めていた通報のボタンを戻す (戦いが始まっていれば、会議を開ける間だけ戻る)
        if (!on && !RoleState.Match.IsDead) Rules.GameRules.ShowReport();
    }

    private static void HoldForBattle()
    {
        _handover = true;
        PortKit.After(HandoverSeconds, () => { _handover = false; RefreshRiteOn(); });
    }

    // 自分の端末: 儀式・引き剥がし・引き剥がされた後で動けない
    internal static bool LocalBound
    {
        get
        {
            if (_localPeeling != 255 || CasketWork.Busy) return true;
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
    private int GatherMax => System.Math.Max(_needed, System.Math.Min(_needed + Extra, SiteMax));

    public override void OnAssigned()
    {
        int players = GameData.Instance ? GameData.Instance.PlayerCount : 15;
        _needed = players <= SmallRoom ? System.Math.Min(Needed, NeededSmall)
            : players >= LargeRoom ? System.Math.Max(Needed, NeededLarge) : Needed;
        _needed = System.Math.Min(_needed, SiteMax);
        AddAbility(new Ability(new Text("Abyss.Sacrifice"), "abyss_sacrifice")
        {
            Target = AbilityTarget.Player,
            Cooldown = () => KillCooldown() * CooldownMul,
            CanTarget = (_, t) => !PortKit.IsImpostor(t),
            Usable = () => !_spent && !_rite && Gathered < GatherMax && !Flight.Voyage.On && !Flight.FilmKit.On, // 乗り込みと映像の間は囚えられない
            OnUsed = (user, t) =>
            {
                // 納棺: 棺が立ち上がって蓋が閉じるまで、受ける人はその場から動けない
                if (t.AmOwner) Captive.HoldLocalStill(CoffinRide.ShutAt + 0.3f);
                CoffinRide.Entomb(t);
                // 全員が予約し、蓋が閉じた時のホストが囚える (間でホストが替わっても囚えそこねない)
                PortKit.After(CoffinRide.ShutAt, () =>
                {
                    if (!AmongUsClient.Instance.AmHost || !PortKit.Alive(user) || !PortKit.Alive(t) || _rite || Gathered >= GatherMax) return;
                    // 頑丈な役職: 生贄の根は物理の一撃なので体力で受ける。残れば蓋が跳ね開いて離され、尽きる一撃で囚われる。
                    // 根の傷は離れても全快で戻らない (会議まで)
                    if (Duel.Tough(t) && Duel.HpOf(t.PlayerId) > PortKit.ToughDamage)
                    {
                        Duel.HostDamage(user.PlayerId, t.PlayerId, PortKit.ToughDamage, wound: true);
                        return;
                    }
                    // 守り (身代わりなど) は普通のキルと同じく通す
                    string no;
                    // 頑丈な役職の最後の一撃は、本人の側の「キルを立ち合いの一撃に替える」を素通りさせる (守りだけに聞く)
                    UchuKit.AbilityKill = PlayerId;
                    DuelTongue.Finishing = Duel.Tough(t);
                    try { no = BeforeMurderEvent.Ask(user, t); }
                    finally { UchuKit.AbilityKill = -1; DuelTongue.Finishing = false; }
                    if (no != null || !Captive.HostTake(user, t)) return;
                    if (Duel.Tough(t)) Duel.HostLeave(t.PlayerId);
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
                if (_rite || !AtSite || !CanStartRite() || !FreeToKneel() || MeetingHud.Instance) return false;
                if (Player.MyPhysics && Player.MyPhysics.body) Player.MyPhysics.body.velocity = Vector2.zero;
                _cancelled = false;
                RiteCall.SendAs(Player, true);
                SetRite(this, true);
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
                    Quit(this);
                    SetRite(this, false);
                    if (_cancelled) PortKit.Notice(BlockedText("Abyss.Quit"));
                }
            },
        });
        Overgrowth.Prepare();
        PortKit.AddWard(RiteWard);
        FuneralHall.Register();
        FuneralHall.OnOpenClose(OnHallOpened, OnHallClosed);
        // 会場の設えを決めて、全員に絵を先に読ませる (役職が全員へ配り終わってから)
        if (AmongUsClient.Instance.AmHost && !RoleRewind.Restoring)
            PortKit.After(2f, () =>
            {
                if (All.Count == 0) return;
                _hallStyle = (byte)System.Random.Shared.Next(FuneralHall.Styles);
                StyleCall.Send(_hallStyle);
                FuneralHall.Prepare(_hallStyle);
            });
        All.Add(this);
        Lifespan.OnRelease(() =>
        {
            All.Remove(this);
            if (All.Count == 0) _handover = false;
            RefreshRiteOn();
            // 儀式の最中に役職が外れた時も、会場に人を残さない
            if (_rite) ShutHall();
            if (_botAway && !RoleState.Match.IsDead) BringBotBack(); // 閉じた時の戻しは深淵の一覧から探すので、外れた後では見つからない
            MaskName(false);
            PullFree.Drop(PlayerId);
            if (_kneeling && CrewFlip.ClipOf(PlayerId) == KneelClip) CrewFlip.Stop(PlayerId);
            Overgrowth.Drop(PlayerId);
            // 掴んでいた人の姿勢と手を残さない
            SetPullers(0);
            if (_resistOwner == PlayerId) DropResistButton();
            if (All.Count == 0) { DropGuide(); DropPeelButton(); CasketWork.Clear(); CasketPry.Clear(); TestPull.Clear(); TapBudget.Clear(); _testResist = 0f; }
        });
        HookArt();
    }

    // 生贄の場の上にいるか。本人の端末は 8 tick ごとに調べた値、ホストが動かすボットは押した時に調べる
    private bool AtSite => IsLocal ? _nearSite : NearSite();

    // 要る数の生贄の場所が明かされていて、引き剥がされた・やめた後の待ちでない (まだ明かされていない上乗せの分は、待っても待たなくてもよい)
    private bool CanStartRite() => !_spent && !_riteBlocked && !Flight.Battle.Active && Captive.ShownBy(PlayerId) >= _needed
        && !Annex.Busy && !CriticalSabotage();

    // 儀式で膝をついている深淵 (掴む・操る・突き飛ばす能力の相手にならない)
    internal static bool Kneels(PlayerControl p) => RiteOn && p && RoleState.Of(p) is Abyss { _rite: true };

    // その点が、儀式をしている深淵の足元から reach の中か、手前 (南) の幕へまっすぐ続く通り道 (半分の幅 aisle) の上か
    internal static bool RiteNear(float x, float y, float reach, float aisle)
    {
        foreach (var a in All)
        {
            if (!a._rite || !a.Player) continue;
            if (Near(a.Player, FxMath.V2(x, y), reach)) return true;
            Vector2 q = a.Player.GetTruePosition();
            if (FxMath.Abs(x - q.x) < aisle && y < q.y && q.y - y < 8f) return true;
        }
        return false;
    }

    // 膝をつける体か。儀式のボタンは儀式の間 (動けない間) もやめるために押せるので、始める時はここで見る。
    // ベントの中から始めると、入ったまま会場へ移り、誰からも狙えない深淵の儀式になる
    private bool FreeToKneel() => PortKit.Alive(Player) && !Player.inVent && !Player.onLadder && !Player.inMovingPlat && (!IsLocal || Player.CanMove);

    // 時間切れで負けるサボタージュ (原子炉・酸素・ポーラスの地震・エアシップの墜落) が鳴っているか。
    // 儀式の部屋には幕が掛かって直しに入れなくなるので、その間は始めさせない
    internal static bool CriticalSabotage()
    {
        var ship = ShipStatus.Instance;
        if (!ship) return false;
        var sys = ship.Systems;
        foreach (var t in CriticalTypes)
            if (sys.ContainsKey(t) && sys[t].TryCast<ICriticalSabotage>() is { IsActive: true }) return true;
        return sys.ContainsKey(SystemTypes.LifeSupp) && sys[SystemTypes.LifeSupp].TryCast<LifeSuppSystemType>() is { IsActive: true };
    }

    private static readonly SystemTypes[] CriticalTypes = { SystemTypes.Reactor, SystemTypes.Laboratory, SystemTypes.HeliSabotage };

    // ---- 葬式会場 ----

    private static byte _hallStyle; // この試合の会場の設え (決めるのはホスト・全員が控える)
    private static readonly RemoteCall<byte> StyleCall = new("Abyss.HallStyle", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => { _hallStyle = v; FuneralHall.Prepare(v); });
    internal static void HostTestStyle(byte style) { _hallStyle = style; StyleCall.Send(style); FuneralHall.Prepare(style); }

    private static readonly List<int> RoomBuf = new();
    private static readonly List<Annex.Door> DoorAll = new();
    private static readonly List<Annex.Door> DoorBuf = new();
    private static readonly List<Annex.Door> DoorTry = new();
    // 使うのはホストだけだが、儀式の間にホストが替わってもよいよう全員の端末で持つ
    private Vector2 _riteAt; // 儀式を始めた所 (深淵は会場へ移るので、成った時の抜け殻はここに残す)

    // 白黒の幕が掛かっている部屋の名前 (全員の端末で、会場が開いた時に決める)。どの幕が儀式の会場へつながるかは言わない。
    // 並びから本物が分からないよう、部屋の番号の順に並べる
    private static string _curtains = "";
    private static readonly List<int> CurtainIds = new();
    private static bool HasCurtain(in Annex.Door d)
    {
        foreach (var o in Annex.OpenDoors)
            if (o.Dir == d.Dir && System.Math.Abs(o.X - d.X) < 0.05f && System.Math.Abs(o.Y - d.Y) < 0.05f) return true;
        return false;
    }
    private static void ListCurtains()
    {
        CurtainIds.Clear();
        // 配られた幕の組ごとに、同じ入り口を持つ部屋を探す (儀式を始めた所や場の位置から決めると、端末ごとの位置のずれで違う部屋になる)
        if (!ShipStatus.Instance) return;
        foreach (var r in ShipStatus.Instance.AllRooms)
        {
            if (!r || !r.roomArea || CurtainIds.Contains((int)r.RoomId)) continue;
            Annex.FindDoors(r, DoorTry);
            foreach (var d in DoorTry)
            {
                if (!HasCurtain(d)) continue;
                CurtainIds.Add((int)r.RoomId);
                break;
            }
        }
        CurtainIds.Sort();
        var sb = new System.Text.StringBuilder();
        foreach (int id in CurtainIds)
        {
            if (sb.Length > 0) sb.Append('・');
            sb.Append(Flight.BattleBlight.RoomName((SystemTypes)id));
        }
        _curtains = sb.ToString();
    }

    // その場のある部屋の入り口を DoorBuf へ。部屋の外の場なら、いちばん近い入り口を持つ部屋。戻り = 部屋の見分け (無ければ 0)
    private static int DoorsFor(Vector2 at)
    {
        DoorBuf.Clear();
        var room = Terrain.TerrainDamage.RoomAt(at);
        if (room) Annex.FindDoors(room, DoorBuf);
        if (DoorBuf.Count > 0) return room.GetInstanceID();
        int id = 0;
        float best = float.MaxValue;
        foreach (var r in ShipStatus.Instance.AllRooms)
        {
            if (!r || !r.roomArea) continue;
            Annex.FindDoors(r, DoorTry);
            foreach (var d in DoorTry)
            {
                float dx = d.X - at.x, dy = d.Y - at.y, q = dx * dx + dy * dy;
                if (q >= best) continue;
                best = q;
                id = r.GetInstanceID();
                DoorBuf.Clear();
                DoorBuf.AddRange(DoorTry);
            }
        }
        return id;
    }

    // ホスト: 生贄の場がある部屋の全部の入り口に幕を掛け、会場を開く。儀式を始めた部屋だけが儀式の会場へ、ほかは誰もいない会場へつながる。
    // 同じ部屋に場が重なっていれば、その分だけ幕の部屋は減る
    private void HostOpenHall()
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        DoorAll.Clear();
        RoomBuf.Clear();
        AddRoom(_riteAt, FuneralHall.RiteRoom);
        Captive.Sites(PlayerId, SiteBuf);
        foreach (var (_, at) in SiteBuf) AddRoom(at, FuneralHall.EmptyRoom);
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!Annex.HostOpen((byte)(FuneralHall.Kind + _hallStyle), DoorAll)) Plugin.Logger.LogWarning($"[Abyss] hall not opened (doors={DoorAll.Count})");
        double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Plugin.Logger.LogInfo($"[Abyss] hall rooms={RoomBuf.Count} find={(t1 - t0) * ms:F1}ms open={(System.Diagnostics.Stopwatch.GetTimestamp() - t1) * ms:F1}ms");
    }

    private static void AddRoom(Vector2 at, int hall)
    {
        int id = DoorsFor(at);
        if (id == 0 || RoomBuf.Contains(id) || DoorAll.Count + DoorBuf.Count > Annex.MaxDoors) return;
        byte group = (byte)RoomBuf.Count;
        RoomBuf.Add(id);
        foreach (var door in DoorBuf)
        {
            var d = door;
            d.Room = (byte)hall;
            d.Group = group;
            DoorAll.Add(d);
        }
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
            ListCurtains();
            if (a.IsLocal) Annex.LocalPlace(FuneralHall.RiteX, FuneralHall.RiteY);
            else if (a.Player && a.Player.isDummy)
            {
                // ホストが動かすボットは自分では移れないので、ホストが運ぶ
                // (印は全員が持つ: 儀式の間にホストが替わっても、新しいホストが戻せる)
                a._botAway = true;
                if (AmongUsClient.Instance.AmHost) a.Player.NetTransform.RpcSnapTo(FxMath.V2(FuneralHall.RiteX, FuneralHall.RiteY + BotRootLift));
            }
        }
    }

    private const float BotRootLift = 0.3636f; // 体の根は足元よりこれだけ上
    private bool _botAway;

    private void BringBotBack()
    {
        _botAway = false;
        if (Player && AmongUsClient.Instance && AmongUsClient.Instance.AmHost) Player.NetTransform.RpcSnapTo(FxMath.V2(_riteAt.x, _riteAt.y + BotRootLift));
    }

    // 会場が閉じた (全員の端末で): ホストが運んだボットを儀式を始めた所へ戻す
    private static void OnHallClosed()
    {
        foreach (var a in All)
        {
            if (a._botAway) a.BringBotBack();
        }
    }

    // 化物が倒された後: 生贄も儀式も使えず、普通のキルを持つインポスターになる
    [Carry] private bool _spent;
    public bool Spent => _spent;

    private static void OnBattleEnded(Flight.Battle.EndReason why, byte abyss)
    {
        // 化物を退けた時は、退く映像の後に戻す (Retreated)。化物が勝った時は映像の後に試合が終わる
        if (Flight.RetreatFilm.On || Flight.DefeatFilm.On) return;
        if (RoleState.Of(abyss) is Abyss husk) husk.Unroot();
        if (why is not (Flight.Battle.EndReason.MonsterDown or Flight.Battle.EndReason.AbyssGone)) return;
        Free(abyss, why == Flight.Battle.EndReason.MonsterDown);
    }

    // 化物が退く映像が終わった (全員の端末で)
    internal static void Retreated(byte abyss)
    {
        if (RoleState.Match is not { IsDead: false }) return;
        if (RoleState.Of(abyss) is Abyss husk) husk.Unroot();
        Flight.Battle.AfterRetreat(abyss);
        Free(abyss, true);
    }

    // 生贄が戻る。spend = 化物を退けられて、生贄の力を使い切った
    private static void Free(byte abyss, bool spend)
    {
        if (spend && RoleState.Of(abyss) is Abyss a)
        {
            a._spent = true;
            // 隠していた本編のキルボタンを戻す
            var hud = Vanilla.Hud;
            if (a.IsLocal && PortKit.Alive(a.Player) && hud && hud.KillButton) hud.KillButton.gameObject.SetActive(true);
        }
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) Captive.HostFreeBy(abyss);
    }

    // ---- 儀式の始まりと終わり ----

    private static readonly RemoteCall<bool> RiteCall = new("Abyss.Rite", Route.Anyone,
        (w, on) => w.Write(on), r => r.ReadBoolean(), (sender, on) => { var a = RoleState.Of(sender) as Abyss; if (!on) Quit(a); SetRite(a, on); });

    // 会議の無い試合では「次の会議まで」と言わず、待つ秒だけを言う
    private static string BlockedText(string key) => new Text(Captive.NoMeetingGame ? key + "NoMeeting" : key).With("s", (int)Captive.WaitSec).ToString();

    // 本人がやめた (全員の端末で): 次の会議が終わるまで始め直せない。儀式の間は会議を開けないので、始めてはやめるのを繰り返させない
    private static void Quit(Abyss a)
    {
        if (a != null && a._rite) a.BlockRite();
    }

    // 始め直せなくする。始める前へ時が戻れば、また始められる
    private void BlockRite()
    {
        bool was = _riteBlocked;
        float stun = _stunUntil;
        Rewind.Undo(_ => { _riteBlocked = was; _stunUntil = stun; });
        _riteBlocked = true;
        _blockedFor = 0f;
    }

    // 会議がなかなか開かれなくても、時間で解く (会議が終われば OnMeetingEnd がその場で解く)。
    // 解けるのは端末ごとに少しずれるので、始まりを確かめるホストが先に解けるようにする
    private void TickBlocked()
    {
        if (!_riteBlocked || MeetingHud.Instance || Flight.Battle.Active || Flight.FilmKit.On || Flight.Voyage.On) return;
        _blockedFor += Dt;
        if (_blockedFor < Captive.WaitSec - (AmongUsClient.Instance.AmHost && !IsLocal ? 2f : 0f)) return;
        Rewind.Undo(_ => { _riteBlocked = true; _blockedFor = Captive.WaitSec - 15f; }); // 解ける前へ戻ったら、戻した分だけ待ち直す
        _riteBlocked = false;
    }

    // ---- 次に何をするかの 1 行 (自分の端末のタスク一覧) ----
    // 納棺師 = 集める / 会議を待つ / 儀式ができる。儀式の間のほかの人 = 残り秒と止め方

    private enum Guide : byte { None, Gather, Wait, WaitSec, Ready, Critical, Blocked, BlockedSec, Pull, Kill, Guard }
    private static Lifespan _guideLife;
    private static TaskNotice _guideLine;
    private static (Guide kind, int a, int b, int c) _guideShown;

    private static void TickGuide()
    {
        var want = WantGuide();
        if (_guideLine == null || _guideLife == null || _guideLife.IsDead)
        {
            if (want.kind == Guide.None) return;
            _guideLife = RoleState.Match.Child();
            _guideLine = new TaskNotice(_guideLife, new UnityEngine.Color(0.95f, 0.45f, 0.45f));
            _guideShown = default;
        }
        bool on = want.kind != Guide.None;
        if (want == _guideShown) { _guideLine.Keep(on); return; }
        _guideShown = want;
        _guideLine.Set(on, on ? new Text("Abyss.Guide." + want.kind).With("n", want.a).With("max", want.b).With("s", want.c).With("rooms", _curtains).ToString() : null);
    }

    private static void DropGuide()
    {
        _guideLife?.Release();
        _guideLife = null;
        _guideLine = null;
        _guideShown = default;
    }

    private static (Guide kind, int a, int b, int c) WantGuide()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!PortKit.Alive(lp) || _handover || MeetingHud.Instance || ExileController.Instance || Flight.Battle.Active || Flight.FilmKit.On || Flight.Voyage.On) return default;
        foreach (var a in All)
        {
            if (!a._rite) continue;
            if (a.IsLocal || !Annex.Open) return default; // 本人には残り時間の輪が出ている・幕が掛かるまでは部屋の名前が無い
            int left = System.Math.Max(0, (int)System.MathF.Ceiling(a._riteEnds - Time.time));
            return (PortKit.IsImpostor(lp) || PortKit.IsMad(lp) ? Guide.Guard : CanPeel(lp) ? Guide.Pull : Guide.Kill, 0, 0, left);
        }
        if (RoleState.Local is not Abyss me || me._spent) return default;
        bool noTalk = Captive.NoMeetingGame;
        if (me._riteBlocked)
            return (noTalk ? Guide.BlockedSec : Guide.Blocked, 0, 0, System.Math.Max(1, (int)System.MathF.Ceiling(Captive.WaitSec - me._blockedFor)));
        if (Captive.ShownBy(me.PlayerId) >= me._needed) return (CriticalSabotage() ? Guide.Critical : Guide.Ready, 0, 0, 0);
        int n = me.Gathered;
        return n < me._needed ? (Guide.Gather, n, me._needed, 0) : (noTalk ? Guide.WaitSec : Guide.Wait, n, me._needed, System.Math.Max(1, Captive.SitesReadyIn(me.PlayerId, me._needed)));
    }

    // 部屋を抜けた深淵は体がもう無いので、体からでなく役職で受ける (体から引くと、抜けた人の儀式を止められない)
    private static void SetRite(Abyss a, bool on)
    {
        if (a == null || a._rite == on) return;
        // 生贄の数や場の公開は端末ごとに届く時がずれるので、受け手は条件を見ない。ホストだけが確かめて、合わなければ止める
        // (時が戻る合図と入れ違いに届いた始まりも止める: 戻った先では始まっていない)
        if (on && AmongUsClient.Instance.AmHost && (TimeRewind.Playing || !a.CanStartRite() || !PortKit.Alive(a.Player) || a.Player.inVent))
        {
            HaltCall.Send(a.PlayerId);
            if (a.IsLocal && a._riteAbility.InEffect) a._riteAbility.EndEffect();
            return;
        }
        a._rite = on;
        RefreshRiteOn();
        a._peel = 0f;
        a._hostTicked = false;
        a._need = a._needBase = 0;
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
            a._hostRiteStart = PortKit.RealNow;
            a._riteDelay = 0f;
            a._hostDelayAt = -10f;
            a._hostDelayRecent = 0f;
            a._riteAt = a.Player.GetTruePosition(); // 会場へ移る前の所
            Hearing.Self("hall_orin", 0.8f);
            PortKit.Notice(new Text("Abyss.RiteAlarm").With("s", (int)len).ToString());
            Flight.RiteFilm.ReportSeen();
            // 深淵の根が船の装置に絡みつく: 起きていたサボタージュは止まり (閉めたドアも開く)、儀式の間は新しく起こせない (Rules.SabotageRules)
            if (SnrKit.SabotageActive(true) || Rules.DoorOpen.Closed().Length > 0) PortKit.Notice(new Text("Abyss.RiteStopsSabotage").ToString());
            if (AmongUsClient.Instance.AmHost)
            {
                SnrKit.FixSabotage(false);
                Rules.DoorOpen.HostOpenAll();
                a.HostDecideNeed();
                a.HostOpenHall();
            }
        }
        else
        {
            StopLocalPeel(a.PlayerId);
            a.Unroot();
            if (!a.IsLocal) PortKit.Notice(new Text("Abyss.RiteStopped").ToString());
            else if (a._riteAbility.InEffect) a._riteAbility.EndEffect();
            a.ShutHall();
        }
        Plugin.Logger.LogInfo($"[Abyss] rite {(on ? "start" : "stop")} by {a.PlayerId}");
    }

    private const float RotView = 1.9f; // 殺された体が崩れるのを会場の中で見せておく秒

    // 会場を閉じる。殺されて止まった時は、体がヘドロへ崩れるのを見せてから
    private void ShutHall()
    {
        if (Overgrowth.Claims(PlayerId) && !PortKit.Alive(Player)) Annex.ShutAfter(RotView);
        else Annex.HostShut();
    }

    // ホストが儀式を止める (深淵が倒れた・抜けた・会議が始まったのに、本人からの中止が届かない時の備え)
    private static readonly RemoteCall<byte> HaltCall = new("Abyss.Halt", Route.HostToAll,
        (w, id) => w.Write(id), r => r.ReadByte(), (_, id) => OnHalt(RoleState.Of(id) as Abyss));

    private void HostHalt()
    {
        HaltCall.Send(PlayerId);
        OnHalt(this);
    }

    private static void OnHalt(Abyss a)
    {
        bool mine = a is { _rite: true, IsLocal: true } && PortKit.Alive(a.Player);
        SetRite(a, false);
        if (mine) PortKit.Notice(new Text("Abyss.RiteStopped").ToString()); // ほかの人の分は SetRite が出す
    }

    // 儀式で膝をついている深淵は、爆発と熱 (光線・炎) では倒れない (儀式を止めるのは引き剥がし・普通のキル・溺れ)
    private static string RiteWard(PlayerControl target, PortKit.Harm harm)
    {
        if (harm is not (PortKit.Harm.Blast or PortKit.Harm.Heat) || RoleState.Of(target) is not Abyss a || !a._rite) return null;
        Plugin.Logger.LogInfo($"[Abyss] rite ward: {harm} on {a.PlayerId}");
        return "rite";
    }

    // 会場の中の爆発は儀式を止めないが、進みを戻す (花の赤が白へ少し戻る)。近いほど・大きいほど多く、1 回の儀式で足せる合計に上限
    private const float BlastDelayMax = 3f;     // 深淵の真横で一番大きい爆発の時の秒
    private const float BlastDelayReach = 4.5f; // 爆発の縁からこの距離で 0
    private const float BlastDelayCap = 0.4f;   // 1 回の儀式で足せる合計 (儀式の長さに対する割合)
    // 残りがこれより短い時は遅らせない。遅れが持ち主へ届く前にボタンが切れると、持ち主は元の時刻で完遂を頼み、
    // ホストは遅れを足した時刻で早すぎと見て止めてしまう (爆発で儀式が止まる) ので、届くまでの間を残す
    private const float BlastDelayLate = 2.5f;
    // 遅れを送ってからこの秒の間は、持ち主にまだ届いていないかもしれない分として、完遂の早すぎの判定から除く (遅い回線)
    private const float DelayInFlight = 2f;

    [HostOnly]
    private void OnTerrainBroken(TerrainBrokenEvent e)
    {
        if (e.Kind != Terrain.DamageKind.Explosion || !_rite || !PortKit.Alive(Player) || MeetingHud.Instance) return;
        if (_riteEnds - Time.time < BlastDelayLate) return;
        Vector2 at = Player.GetTruePosition();
        // 会場の中の深淵だけ (ボットは幕を通らずにホストが運ぶので、入った記録でなく位置で見る)
        if (!Annex.Covers(at.x, at.y) || !Annex.Covers(e.Position.x, e.Position.y)) return;
        float dx = e.Position.x - at.x, dy = e.Position.y - at.y;
        float edge = FxMath.Max(0f, System.MathF.Sqrt(dx * dx + dy * dy) - e.Radius);
        float near = 1f - FxMath.Clamp01(edge / BlastDelayReach);
        float size = FxMath.Clamp01(e.Radius / 2f);
        float add = FxMath.Min(BlastDelayMax * near * (0.5f + 0.5f * size), RiteSeconds * BlastDelayCap - _riteDelay);
        if (add < 0.1f) return;
        add = System.MathF.Round(add * 10f) / 10f;
        if (Time.time - _hostDelayAt > DelayInFlight) _hostDelayRecent = 0f;
        _hostDelayRecent += add;
        _hostDelayAt = Time.time;
        DelayCall.Send((PlayerId, add));
        OnDelay(PlayerId, add);
    }

    private static readonly RemoteCall<(byte abyss, float sec)> DelayCall = new("Abyss.Delay", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.sec); }, r => (r.ReadByte(), r.ReadSingle()), (_, m) => OnDelay(m.abyss, m.sec));

    private static void OnDelay(byte id, float sec)
    {
        if (RoleState.Of(id) is not Abyss a || !a._rite || sec <= 0f) return;
        a._riteDelay += sec;
        a._riteEnds += sec;
        if (a.IsLocal || a._riteAbility.BotEffectUntil >= 0f) a._riteAbility.ExtendEffect(sec);
        FuneralHall.Setback(sec);
        Plugin.Logger.LogInfo($"[Abyss] rite delayed {sec:F1}s (total {a._riteDelay:F1})");
    }

    // 時間まで続いた: ホストが確かめて全員へ
    private static readonly RemoteCall<byte> DoneAsk = new("Abyss.DoneAsk", Route.ToHost,
        (w, id) => w.Write(id), r => r.ReadByte(), (sender, id) =>
        {
            if (RoleState.Of(sender) is not Abyss a || a.PlayerId != id || !a._rite || !PortKit.Alive(sender)) return;
            // 客の時計との差を見込んでも、始めてから短すぎる完遂は通さない。止めずに聞き流し、時間が来たら HostPeelTick が成らせる
            // (始めた瞬間にホストの画面が固まると、始まりを受けるのが遅れて、正しい頼みも早すぎに見える)
            float inFlight = Time.time - a._hostDelayAt <= DelayInFlight ? a._hostDelayRecent : 0f;
            if (PortKit.RealNow - a._hostRiteStart < RiteSeconds + a._riteDelay - inFlight - 1.5f) return;
            HostComplete(a);
        });

    // ホスト: 儀式を成らせて、乗り込み・映像・戦いのどれかへ進める
    private static void HostComplete(Abyss a)
    {
        var sender = a.Player;
        // まだ明かしていない上乗せの生贄の場も明かす (戦いの間に断てるように)
        Captive.HostShowSites();
        DoneCall.Send(a.PlayerId);
        OnRiteDone(a.PlayerId);
        // スケルド以外のマップ (小さな船のある所): マップが魔界へ溶ける間に小さな船へ乗り込み、その後に戦いへ
        if (Flight.Voyage.HostBegin(sender, a._riteAt) == null) { Annex.HostShut(); return; }
        // 儀式が成った: 映像を流し、終わったら深淵は化物になる (体は抜け殻としてその場に残る)。映像を始められなければすぐ戦いへ
        string no = Flight.RiteFilm.HostBegin(sender, a._riteAt);
        if (no == null) { PortKit.After(Flight.RiteFilm.HallShutAt, Annex.HostShutReturning); return; }
        Plugin.Logger.LogWarning($"[Abyss] film refused: {no}");
        Annex.HostShut();
        no = Flight.Battle.HostStart(sender, a._riteAt);
        if (no != null) Plugin.Logger.LogWarning($"[Abyss] battle refused: {no}");
    }

    // ホストが替わった (全員の端末で)。掴んでいる人の控えは前のホストにしか無い
    internal static void OnHostChanged()
    {
        if (_localPeeling != 255) PeelAsk.Send((_localPeeling, true));
    }

    private static readonly RemoteCall<byte> DoneCall = new("Abyss.Done", Route.HostToAll,
        (w, id) => w.Write(id), r => r.ReadByte(), (_, id) => OnRiteDone(id));

    // 儀式が成った (全員の端末で)。化物になる流れはここへつなぐ
    public static event System.Action<byte> OnRiteCompleted;

    // 映像が終わった (全員の端末で)。会議を止めていた分は戦いが引き継ぐ
    internal static void FilmEnded()
    {
        if (!Flight.Battle.Active && !RiteOn && RoleState.Match is { IsDead: false }) PortKit.After(HandoverSeconds, Rules.GameRules.ShowReport);
    }

    private static void OnRiteDone(byte id)
    {
        if (RoleState.Of(id) is not Abyss a || !a._rite) return;
        a._rite = false;
        HoldForBattle();
        a.SetPullers(0);
        // 呑まれた姿のまま抜け殻になる (戦いの始まりが届くまで姿勢を保つ)
        a._kneelUntil = Time.time + 3f;
        a._peelers.Clear();
        a.BlockRite();
        StopLocalPeel(id);
        Hearing.Self("hall_orin", 0.8f);
        PortKit.Notice(new Text("Abyss.RiteDone").ToString());
        Plugin.Logger.LogInfo($"[Abyss] rite done by {id}");
        try { OnRiteCompleted?.Invoke(id); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Abyss.OnRiteCompleted: {e}"); }
    }

    // ---- 引き剥がす ----

    private static readonly RemoteCall<(byte abyss, bool on)> PeelAsk = new("Abyss.PeelAsk", Route.ToHost,
        (w, m) => { w.Write(m.abyss); w.Write(m.on); }, r => (r.ReadByte(), r.ReadBoolean()), (sender, m) =>
        {
            if (!sender || RoleState.Of(m.abyss) is not Abyss a) return;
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
            if (!sender || m.n == 0 || RoleState.Of(m.abyss) is not Abyss a || !a._rite) return;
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

    // ---- 剥がすのに要る人数 ----

    // 引ける人 (生きていて、キル役でない人) の数
    private static int CountPullers()
    {
        int n = 0;
        var all = PlayerControl.AllPlayerControls;
        for (int i = 0; i < all.Count; i++) if (CanPeel(all[i])) n++;
        return n;
    }

    // ホスト: 引ける人の PullShare% (切り上げ・2 人以上いるなら最少 2)。要る数より多く明かされている生贄 1 人につき 1 人増える
    private void HostDecideNeed()
    {
        int pullers = CountPullers();
        int share = (pullers * PullShare + 99) / 100;
        _needBase = System.Math.Max(MinPullers, share) + System.Math.Max(0, Captive.ShownBy(PlayerId) - _needed);
        Plugin.Logger.LogInfo($"[Abyss] need {_needBase} (pullers={pullers} shown={Captive.ShownBy(PlayerId)}/{_needed})");
    }

    // 今要る人数。引ける人より多くはしない (儀式の間に倒されて減っても、残った全員で剥がせる)
    private int HostNeed()
    {
        if (_needBase == 0) _needBase = _need; // 儀式の途中でホストになった: 前のホストが配った数を引き継ぐ
        return System.Math.Max(1, System.Math.Min(_needBase, CountPullers()));
    }

    // 目盛りと掴んでいる人と要る人数 (ホスト → 全員)
    private static readonly RemoteCall<(byte abyss, float peel, uint mask, byte need)> PeelCall = new("Abyss.Peel", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.peel); w.Write(m.mask); w.Write(m.need); }, r => (r.ReadByte(), r.ReadSingle(), r.ReadUInt32(), r.ReadByte()),
        (_, m) => OnPeel(m.abyss, m.peel, m.mask, m.need), Delivery.Queued);

    private static void OnPeel(byte id, float peel, uint mask, byte need)
    {
        if (RoleState.Of(id) is not Abyss a || !a._rite) return;
        a._need = need;
        // 引かれて目盛りが進んだ時は根が大きく揺れ、引き返した時は小さく揺れる
        float d = peel - a._peel;
        if (d > 0.005f) Overgrowth.Tug(id, FxMath.Min(0.6f, d * 6f));
        else if (d < -0.005f && mask != 0u) Overgrowth.Tug(id, 0.15f);
        a._peel = peel;
        a.SetPullers(mask);
        a.ShowPull();
    }

    // 掴んでいる人が替わった (全員の端末で)
    private void SetPullers(uint mask)
    {
        uint was = _peelMask;
        _peelMask = mask;
        _peelCount = System.Numerics.BitOperations.PopCount(mask);
        if (was == mask) return;
        for (int i = 0; i < 32; i++)
        {
            uint bit = 1u << i;
            if ((mask & bit) == 0 || (was & bit) != 0) continue;
            var p = PortKit.ById((byte)i);
            if (p) Hearing.At("funeral_cloth", p, 6f, 0.5f);
        }
        ShowPull();
    }

    private const int KneelLoop = 8;         // うずくまる連番の、うずくまり終えて息をしている所のコマ

    // 掴んでいる人と目盛りを姿へ渡す (全員の端末で)。掴んだ人は体ごと深淵を引き、深淵は目盛りの分だけ殻から出てくる
    private void ShowPull()
    {
        if (Player) PullFree.Set(Player, _rite ? _peelMask : 0u, _peel, KneelClip, KneelLoop);
    }

    // ---- 儀式の間は名前を出さない ----
    // 会場をのぞいただけでは誰か分からないようにする (引き剥がした人には名前を知らせる)。本人の画面ではそのまま
    private GameObject _hidName, _hidColor;

    private void MaskName(bool on)
    {
        if (on)
        {
            if (IsLocal || !Player || Player.cosmetics == null) return;
            var c = Player.cosmetics;
            // 本編や役職の表示が後から出し直すことがあるので、毎回見る
            if (c.nameText && c.nameText.gameObject.activeSelf) { _hidName = c.nameText.gameObject; _hidName.SetActive(false); }
            if (c.colorBlindText && c.colorBlindText.gameObject.activeSelf) { _hidColor = c.colorBlindText.gameObject; _hidColor.SetActive(false); }
            return;
        }
        if (_hidName) _hidName.SetActive(true);
        if (_hidColor) _hidColor.SetActive(true);
        _hidName = _hidColor = null;
    }

    // 引き剥がされた (ホスト → 全員)。mask = 引き剥がした人 (その人にだけ正体が分かる)
    private static readonly RemoteCall<(byte abyss, uint mask)> PeeledCall = new("Abyss.Peeled", Route.HostToAll,
        (w, m) => { w.Write(m.abyss); w.Write(m.mask); }, r => (r.ReadByte(), r.ReadUInt32()), (_, m) => OnPeeled(m.abyss, m.mask));

    private static void OnPeeled(byte id, uint mask)
    {
        var p = PortKit.ById(id);
        if (RoleState.Of(p) is not Abyss a || !a._rite) return;
        a._rite = false;
        RefreshRiteOn();
        a._peelers.Clear();
        a.BlockRite();
        StopLocalPeel(id);
        Annex.HostShut();
        a.Rip(mask);
        var me = PlayerControl.LocalPlayer;
        if (a.IsLocal)
        {
            // 投げ飛ばされて着地してから動けない時間を数える
            a._stunUntil = Time.time + ThrowSeconds + PeelStun;
            a._riteAbility.EndEffect();
            PortKit.Notice(BlockedText("Abyss.Peeled"));
        }
        else if (me && (mask & (1u << me.PlayerId)) != 0 && p.Data != null)
            PortKit.Notice(new Text("Abyss.PeeledBy").With("name", p.Data.PlayerName).ToString());
        else PortKit.Notice(new Text("Abyss.RiteStopped").ToString());
        Hearing.Self("rite_root_tear", 0.6f);
        Plugin.Logger.LogInfo($"[Abyss] rite peeled {id} mask {mask}");
    }

    private const float ThrowSeconds = 1.3f; // 投げ飛ばされて起き上がるまで (吹っ飛びの空中・跳ね・滑り・起き上がり)

    // 剥がれた (全員の端末で): 残った根が全部切れ、掴んでいた人は引いた勢いのまま後ろへ放る。
    // 深淵の体は根の殻から抜けて掴んでいた人の頭の上を越えて飛び、殻はその場で崩れる
    private void Rip(uint mask)
    {
        byte thrower = 255;
        for (int i = 0; i < 32; i++)
        {
            if ((mask & (1u << i)) == 0) continue;
            if (!PortKit.ById((byte)i)) continue;
            thrower = (byte)i;
            break;
        }
        Overgrowth.Tear(PlayerId);
        float dir = PullFree.Tear(PlayerId, out float sx, out float sy);
        SetPullers(0);
        _kneeling = false;
        _kneelUntil = 0f;
        _unrooting = false;
        if (CrewFlip.ClipOf(PlayerId) == KneelClip) CrewFlip.Stop(PlayerId);
        if (thrower != 255 && Player) DuelTumble.Launch(PlayerId, thrower, dir, 0f, sx, sy, "rite_toss");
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

    private static bool Near(PlayerControl p, Vector2 at, float reach)
    {
        Vector2 q = p.GetTruePosition();
        float dx = q.x - at.x, dy = q.y - at.y;
        return dx * dx + dy * dy <= reach * reach;
    }

    // 確認用の 1 行
    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var a in All)
            sb.Append($"[{a.PlayerId} spent={a._spent} n={a.Gathered}/{a._needed} shown={Captive.ShownBy(a.PlayerId)} rite={a._rite} left={(a._rite ? a._riteEnds - Time.time : 0f):F1} delay={a._riteDelay:F1} peel={a._peel:F2}x{a._peelCount}/{a._need} on={RiteOn} max={a.GatherMax} peelers={a._peelers.Count} grow={a.RiteProgress:F2} vine={Overgrowth.Has(a.PlayerId)} blocked={a._riteBlocked} near={a._nearSite}] ");
        sb.Append(CasketWork.Describe()).Append(' ');
        sb.Append($"pull={PullFree.Describe()} ");
        return sb.Append($"localPeel={_localPeeling} bound={LocalBound}").ToString();
    }

    // 確認用: ホストがその人を引き剥がす側へ入れ、毎秒 rate 回の連打で引かせる (ダミーは押せないので)。
    // abyss と peeler が同じなら、深淵が毎秒 rate 回引き返す
    private static readonly Dictionary<byte, float> TestPull = new();
    private static float _testResist;

    internal static void HostTestPeel(byte abyss, byte peeler, float rate = MashRate)
    {
        if (RoleState.Of(abyss) is not Abyss a || !a._rite) return;
        if (abyss == peeler) { _testResist = rate; return; }
        if (rate <= 0f) { TestPull.Remove(peeler); a._peelers.Remove(peeler); return; }
        a._peelers.Add(peeler);
        TestPull[peeler] = rate;
    }

    // 儀式の進み (0〜1・全員の端末で同じ)
    private float RiteProgress => _rite ? FxMath.Clamp01(1f - (_riteEnds - Time.time) / RiteSeconds) : 0f;

    private const float DoneWait = 1.5f; // 終わりの時刻から、本人の完遂の頼み (かやめた知らせ) を待つ秒

    // ホスト: 届いた連打で綱を動かす。体が植物に近いほど引く力が割られ、誰も引かないと根が戻る
    private void HostPeelTick()
    {
        // 終わりの時刻を過ぎてからホストになった: 完遂の頼みは落ちた前のホストへ行って消えているので、ここで成らせる
        // (やめた・引き剥がされた時は、もう _rite が下りている)
        if (!_hostTicked && Time.time >= _riteEnds - 0.3f && PortKit.Alive(Player) && !MeetingHud.Instance) { HostComplete(this); return; }
        _hostTicked = true;
        if (!PortKit.Alive(Player) || MeetingHud.Instance) { HostHalt(); return; }
        // 時間まで続いたのに本人から完遂の頼みが来ない: スマホで別のアプリを見た・画面が固まった間は、本人のゲームの時計が止まって遅れる。
        // やめた知らせも来ていないので、続いた事にして成らせる
        if (Time.time > _riteEnds + DoneWait) { HostComplete(this); return; }
        _peelers.RemoveWhere(id =>
        {
            var q = PortKit.ById(id);
            bool gone = !CanPeel(q) || !Within(q, Player, PeelLeave);
            if (gone) TestPull.Remove(id);
            return gone;
        });
        foreach (var kv in TestPull) if (_peelers.Contains(kv.Key)) _hostPull += kv.Value * Dt;
        if (_testResist > 0f && _peelers.Count > 0) _hostResist += _testResist * Dt;
        int need = HostNeed();
        float per = 1f / (FxMath.Max(PullSeconds, 0.5f) * MashRate);
        float grip = 1f + RootGrip * RiteProgress;
        float d = _hostPull * per * CasketPry.PullMul(PlayerId) / (need * grip) - _hostResist * per * ResistShare;
        float now = Time.time;
        if (_hostPull > 0f) _lastPullAt = now;
        _hostPull = _hostResist = 0f;
        if (now - _lastPullAt > PullQuiet) d -= Regrow * Dt;
        float was = _peel;
        float next = FxMath.Clamp01(_peel + d);
        // 人数が足りない間は、掴んでいる人の割合までしか進まない (手が減って越えている分は根が戻る)
        int hands = _peelers.Count;
        if (hands < need)
        {
            float cap = hands / (float)need;
            if (next > cap) next = FxMath.Max(cap, FxMath.Min(next, was - Regrow * Dt));
        }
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
        bool changed = pm != _peelMask || need != _need;
        _peelSendT -= Dt;
        if (!changed && _peelSendT > 0f) { _peel = next; return; }
        _peelSendT = pm == 0 && next == 0f ? IdleSendEvery : PeelSendEvery;
        PeelCall.Send((PlayerId, next, pm, (byte)need));
        OnPeel(PlayerId, next, pm, (byte)need);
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
        _peelButton.ShowGauge(near._peel, 1f, near.HandsLabel());
        if (!holding) return;
        // 掴んでいる間: カメラが寄り、画面のどこを押しても引く
        UI.TugHud.Keep(near._peel, "Abyss.TugPull", near.TugNote(true));
        for (int n = UI.TugHud.TakePresses(); n > 0; n--)
        {
            Tap(near.PlayerId);
            PullFree.Kick(near.PlayerId);
        }
        FlushTaps();
    }

    private const float GripGap = 0.95f; // 掴む人の足元と深淵の足元の横の間 (姿は体に手が掛かる所へ寄せて見せるので、名前が重ならない程度に空ける)

    // 掴んだ: 深淵の横 (来た側。先に引いている人がいればその人と同じ側) へ詰めて、体に手を掛ける
    private static void StepIn(PlayerControl me, PlayerControl abyss)
    {
        if (!me || !abyss) return;
        Vector2 a = abyss.GetTruePosition(), m = me.GetTruePosition();
        float lead = PullFree.SideOf(abyss.PlayerId);
        float side = lead != 0f ? -lead : m.x >= a.x ? 1f : -1f;
        var to = FxMath.V2(a.x + side * GripGap, a.y);
        if (!Pusher.CanStand(to)) return;
        // 壁や幕を挟んだ向こうへは詰めない
        float ddx = to.x - m.x, ddy = to.y - m.y, dd = FxMath.Sqrt(ddx * ddx + ddy * ddy);
        if (dd > 0.01f && PhysicsHelpers.AnyNonTriggersBetween(m, FxMath.V2(ddx / dd, ddy / dd), dd, Constants.ShipAndObjectsMask | Constants.ShadowMask)) return;
        Vector3 root = me.transform.position;
        Teleport.Self(FxMath.V2(to.x + root.x - m.x, to.y + root.y - m.y));
    }

    // ボタンに出す「掴んでいる人数/要る人数」。変わった時だけ作り直す
    private int _handsKey = -1;
    private string _hands;

    private string HandsLabel()
    {
        int key = _peelCount | _need << 8;
        if (key == _handsKey) return _hands;
        _handsKey = key;
        return _hands = _need > 0 ? $"{_peelCount}/{_need}" : null;
    }

    // 綱引きの棒の下の 1 行: 掴んでいる人数と、足りない人数。人数か要る数が変わった時だけ作り直す
    private int _noteKey = -1;
    private string _note;

    private string TugNote(bool pulling)
    {
        if (_need == 0) return null;
        int key = _peelCount | _need << 8 | (pulling ? 1 << 16 : 0);
        if (key == _noteKey) return _note;
        _noteKey = key;
        return _note = new Text(pulling && _peelCount < _need ? "Abyss.TugShort" : "Abyss.TugCount")
            .With("n", _peelCount).With("max", _need).With("left", _need - _peelCount).ToString();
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
        UI.TugHud.Keep(1f - _peel, "Abyss.TugResist", TugNote(false));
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

    private bool Husk => (Flight.Battle.Active && Flight.Battle.AbyssId == PlayerId) || (Flight.RiteFilm.On && Flight.RiteFilm.AbyssId == PlayerId) || Flight.RetreatFilm.Of(PlayerId) || Flight.DefeatFilm.Of(PlayerId);

    // 根を張っていて、誰にも動かせない (儀式の間と、化物になっている間の抜け殻)
    internal bool Planted => _rite || Husk;

    private void Kneel()
    {
        bool hold = _rite || Husk || Time.time < _kneelUntil;
        if (hold)
        {
            if (!CrewFlip.IsPlaying(PlayerId)) _kneeling = CrewFlip.Play(Player, KneelClip);
            bool posed = CrewFlip.ClipOf(PlayerId) == KneelClip || PullFree.Holds(PlayerId);
            if (_rite || Husk) _unrooting = false;
            if (posed && (_rite || Husk)) Overgrowth.Grow(Player, _rite ? RiteProgress : 1f);
            if (posed && Husk && !_rite) Overgrowth.Ashen(PlayerId, 1f);
            else if (!posed) Overgrowth.Drop(PlayerId);
        }
        else if (_kneeling)
        {
            // 呑まれたままなら、先に枯らしてから立ち上がる
            if (Overgrowth.Has(PlayerId) && !_unrooting) { Unroot(); if (_kneelUntil > Time.time) return; }
            _kneeling = false;
            _kneelUntil = 0f;
            _unrooting = false;
            PullFree.Drop(PlayerId);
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
        Hearing.Self("hall_orin", 0.6f);
        PortKit.Notice(new Text("Abyss.RiteLeft").With("s", (int)System.MathF.Ceiling(left)).ToString());
    }

    // 生贄の場の絵: 場所が明かされたら棺を出し、戻ったら片付ける (試合に 1 回だけつなぐ)
    private static object _artMatch;

    private static void HookArt()
    {
        if (ReferenceEquals(_artMatch, RoleState.Match)) return;
        _artMatch = RoleState.Match;
        Captive.OnSiteShown += ShowSite;
        Captive.OnFreed += FreeSite;
        Captive.StepOut = CoffinRide.ExitSpot;
        Flight.Battle.Ended += OnBattleEnded;
        RoleState.Match.OnRelease(() =>
        {
            Captive.OnSiteShown -= ShowSite;
            Captive.OnFreed -= FreeSite;
            Captive.StepOut = null;
            Flight.Battle.Ended -= OnBattleEnded;
            CoffinArt.Clear();
            _artMatch = null;
        });
    }

    private static void ShowSite(byte id, Vector2 at)
    {
        var p = PortKit.ById(id);
        int c = p && p.Data != null ? p.Data.DefaultOutfit.ColorId : -1;
        var bloom = c >= 0 && c < Palette.PlayerColors.Length ? (UnityEngine.Color)Palette.PlayerColors[c] : UnityEngine.Color.white;
        CoffinArt.ShowSite(id, Flight.ShipSwap.Site(id, at), bloom);
    }

    private static void FreeSite(byte id, Vector2 at)
    {
        Flight.RetreatFilm.Stop(); // 映像の終わりが少し遅れている端末でも、出てくる所を見せる
        if (Captive.Quiet || MeetingHud.Instance) { CoffinArt.HideSite(id); CoffinRide.Stop(id); }
        else CoffinArt.Release(id, at);
        CasketWork.Forget(id);
        CasketPry.Forget(id);
    }

    private static float KillCooldown()
    {
        var o = GameOptionsManager.Instance?.CurrentGameOptions;
        return o != null ? o.GetFloat(FloatOptionNames.KillCooldown) : 25f;
    }

    public override void OnFixedUpdate()
    {
        Captive.Tick();
        SiteRoots.Hook();
        if (IsLocal && !_spent) UchuKit.HideKillButton();
        if (++_check < CheckEvery) return;
        _check = 0;
        if (All.Count > 0 && All[0] == this) CoffinArt.Tick(CheckEvery);
        if (_rite && AmongUsClient.Instance.AmHost) HostPeelTick();
        // 化物を退けた後に囚われが残っている (戻す前にホストが抜けた)
        if (_spent && !Flight.FilmKit.On && !Flight.BattlePledge.LeftOver && AmongUsClient.Instance.AmHost && Gathered > 0 && !MeetingHud.Instance && !ExileController.Instance) Captive.HostFreeBy(PlayerId);
        if (_rite) WarnTick();
        TickBlocked();
        if (_rite || Husk || _handover) MaskName(true);
        else if (_hidName || _hidColor) MaskName(false);
        if (_rite) FuneralHall.SetBloom(1f - (_riteEnds - Time.time) / RiteSeconds);
        if (_peelMask != 0) ShowPull();
        Kneel();
        // 完遂の返事も中止も届かなかった時に、本人が動けないまま残らないようにする
        if (_rite && IsLocal && Time.time > _riteEnds + Flight.FilmKit.HostLostSec)
        {
            RiteCall.SendAs(Player, false);
            SetRite(this, false);
        }
        // 終わりの知らせが届かないままの他の人の端末も、会議を止めたままにしない
        else if (_rite && Time.time > _riteEnds + Flight.FilmKit.HostLostSec + 2f) SetRite(this, false);
        if (IsLocal) _nearSite = !_rite && CanStartRite() && FreeToKneel() && NearSite();
        if (IsLocal) TickResistButton();
        if (All.Count > 0 && All[0] == this)
        {
            TickPeelButton();
            TickGuide();
            CasketWork.TickLocal();
            CasketPry.TickLocal();
            if (Flight.Battle.Active && AmongUsClient.Instance.AmHost) CasketWork.HostTick(Dt);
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
        if (!e.Canceled && (Flight.FilmKit.On || Flight.Voyage.On)) { e.Cancel("film"); return; }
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

    // 引き剥がされた・やめた後の待ちは、次の会議が終わるまで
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
