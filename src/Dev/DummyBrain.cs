using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Dev;

// ダミーの簡単な自動行動 (ホストの端末だけで考え、行動は本物のプレイヤーと同じ道で送る)。
// クルー = タスクの端末へ歩いて数秒立ち、タスクを終える / キル役 = 端末をうろつき、目撃者がいない時に近くの人をキル /
// 死体のそばを通れば通報 / 会議は話し合いの後に投票。死んだダミーは何もしない。
// 既定ではオンラインの部屋だけで動く (フリープレイやローカルの部屋のダミーは立っているだけの的のまま)
internal static class DummyBrain
{
    public static bool? Forced;
    private static bool On => Forced ?? AmongUsClient.Instance.NetworkMode == NetworkModes.OnlineGame;

    private const long ThinkMs = 200;
    private const long JamMs = 600;           // 止まっていると死ぬボットは、これだけ進まなければ引っ掛かったと見る
    private const long LinkMs = 600;          // 扉が開くのを待つ間・はしごなどに乗った後は、道を探し直す間を空ける
    private const int NoPathTries = 10;
    private const int MaxCrossings = 20;      // 渡れない物の手前で頼み続けない
    private const long NoPathMs = 1500;       // 続けて道が無かった時に、次に探すまで (道が無い時は地図の全部を 4 回見るので重い)
    private const long FirstKillMs = 10000;   // 試合の始めの待ち時間 (本編のインポスターと同じ)
    private const float ReportRange = 2.5f;
    private const float WitnessRange = 3f;
    private const float EngageRange = 6f;   // 役職の能力を向ける相手を探す距離 (ノヴァの撃つ距離と同じくらい)

    private sealed class Mind
    {
        public long NextThinkMs, WorkUntilMs, KillReadyMs, VoteAtMs;
        public bool HasGoal, Working, Voted, Boarding;
        public int NoPath;      // 乗り込む所への道が続けて無かった回数
        public uint TaskId;
        public SystemTypes Room; // 向かっている台の部屋
        public long KillRetryMs; // キルを断られた後、次に試すまで
        public int Dish = -1;    // 向かっている・食べているお揚げの皿 (-1 = タスクの台)
        public float DoorAt = -99f; // 最後に扉を開けた時刻
        public float AtX, AtY;      // 止まっていると死ぬ人だけ: 最後に動いたと見た所と時刻
        public long StillMs;
        public bool TaskIsReal;
        public float ToX, ToY;      // 行き先
        public bool Crossing;       // 今の道は、はしごや階段の手前まで (着いたら渡って、続きの道を探す)
        public int Crossings;       // 1 つの行き先へ向かう間に渡ろうとした回数
    }

    private static readonly Dictionary<byte, Mind> Minds = new();
    private static readonly List<DeadBody> Bodies = new();
    private static readonly List<float> Xs = new(), Ys = new();
    private static readonly System.Random Rng = new();
    private static long _bodiesMs;
    private static bool _wasMeeting;
    private static int _gen = -1;

    // 端末の位置 (タスクの種類ごと)。船ごとに 1 回作る
    private static readonly Dictionary<int, List<(Vector2 at, SystemTypes room)>> Consoles = new();
    private static readonly List<Vector2> AnyConsole = new();

    public static void Tick()
    {
        var all = Dummy.All;
        if (all.Count == 0) return;
        var client = AmongUsClient.Instance;
        if (!client.AmHost || !On || client.IsGameOver || !ShipStatus.Instance || !GameData.Instance)
        {
            if (Minds.Count > 0) Reset();
            return;
        }
        if (_gen != GameClock.ShipGen) { Reset(); _gen = GameClock.ShipGen; _desks = Maps.SkyTasks.Version; BuildConsoles(); }
        if (_desks != Maps.SkyTasks.Version) { _desks = Maps.SkyTasks.Version; BuildConsoles(); } // 飛行船の作業台は、木戸に合わせて動く
        long now = Environment.TickCount64;
        var hud = MeetingHud.Instance;
        bool meeting = hud || ExileController.Instance;
        if (meeting != _wasMeeting)
        {
            _wasMeeting = meeting;
            foreach (var pc in all) if (pc) Dummy.StopWalk(pc);
            foreach (var (id, m) in Minds)
            {
                m.HasGoal = m.Working = m.Voted = false;
                m.VoteAtMs = 0;
                // 会議の後はキルの待ち時間が最初から (本編と同じ)
                if (!meeting) m.KillReadyMs = now + KillCooldownMs(PortKit.ById(id));
            }
        }
        if (hud) { BotChat.Tick(hud); Votes(hud, all, now); return; }
        if (meeting) return;
        if (now >= _bodiesMs)
        {
            _bodiesMs = now + 500;
            Bodies.Clear();
            foreach (var b in UnityEngine.Object.FindObjectsOfType<DeadBody>()) Bodies.Add(b);
        }
        // 始まりの場面の間は数えない (キルの待ち時間を動けるようになってから数える。本編の人と同じ)
        if (IntroCutscene.Instance) return;
        for (int i = 0; i < all.Count; i++)
        {
            var pc = all[i];
            if (!pc || pc.Data == null || pc.Data.IsDead || pc.Data.Disconnected || pc == DummyPilot.Possessed) continue;
            if (Roles.DuelBot.Has(pc.PlayerId)) continue; // 練習の相手は自分で動く
            if (BotRules.Held(pc))
            {
                // 向かっていた先は捨てる (残すと、放された所を着いた所と数えてタスクを終える)
                if (Minds.TryGetValue(pc.PlayerId, out var held)) held.HasGoal = held.Working = false;
                BotPlay.Stop(pc);
                continue;
            }
            // 小さな船へ乗り込む間は、ロビーのボットも一緒に走る (立っているだけの的は動かさない)
            bool still = BotPlay.Handles(pc.PlayerId) && BotPlay.Current == BotPlay.Mode.Stand;
            if (!still && Flight.Voyage.BotRuns(pc)) { RunToShip(pc, now); continue; }
            if (BotPlay.Handles(pc.PlayerId)) continue; // ロビーのボットは BotPlay が動かす
            if (BotPlay.IsOurs(pc.PlayerId) && !BotRound.Ready(pc.PlayerId)) continue; // 湧くまで動かない (本物の人と同じ)
            if (!Minds.TryGetValue(pc.PlayerId, out var m))
                Minds[pc.PlayerId] = m = new Mind { KillReadyMs = now + FirstKillMs };
            m.Boarding = false;
            if (now < m.NextThinkMs) continue;
            m.NextThinkMs = now + ThinkMs;
            if (Think(pc, m, now)) return; // 会議を開いた・キルした時はこのフレームの残りを考えない
            KeepMoving(pc);
        }
    }

    // 乗り込む所へ歩き、着いたら乗る
    private static void RunToShip(PlayerControl pc, long now)
    {
        if (!Minds.TryGetValue(pc.PlayerId, out var m)) Minds[pc.PlayerId] = m = new Mind { KillReadyMs = now + FirstKillMs };
        if (now < m.NextThinkMs) return;
        m.NextThinkMs = now + ThinkMs;
        // タスクの途中や、タスクへ向かう道は捨てる
        if (!m.Boarding) { m.Boarding = true; m.HasGoal = m.Working = false; Dummy.StopWalk(pc); }
        BotPlay.Engage(pc, null); // 使っている途中の能力は止める
        if (Flight.Voyage.BotBoard(pc)) { Dummy.StopWalk(pc); return; }
        if (!pc.CanMove || BotLinks.Riding(pc) || Dummy.IsWalking(pc.PlayerId) || !Flight.Voyage.BotSpot(Rng, out var at)) return;
        var pos = pc.GetTruePosition();
        if (Dummy.TakeStuck(pc.PlayerId) && !OpenDoor(pc, pos) && StepAside(pc, pos)) return;
        // 家具と閉じた扉をよけて歩く → 除染室・はしごなども使う → 壁だけを見た道で行けるところまで行く、の順
        BotLinks.Link via = null;
        var links = BotLinks.For(pc);
        if (!DummyNav.Path(pos.x, pos.y, at.x, at.y, Xs, Ys, solid: true)
            && !DummyNav.Path(pos.x, pos.y, at.x, at.y, Xs, Ys, true, links, out via)
            && !DummyNav.Path(pos.x, pos.y, at.x, at.y, Xs, Ys)
            && !DummyNav.Path(pos.x, pos.y, at.x, at.y, Xs, Ys, false, links, out via))
        {
            // 扉が動く間などは一瞬だけ道が切れるので、続けて無い時だけ間を空ける
            if (++m.NoPath >= NoPathTries) m.NextThinkMs = now + NoPathMs;
            return;
        }
        m.NoPath = 0;
        if (via != null && (Xs.Count == 0 || Dist(Xs[^1], Ys[^1], pos.x, pos.y) < 0.3f))
        {
            BotLinks.Use(pc, via);
            m.NextThinkMs = now + LinkMs;
        }
        else Dummy.WalkPath(pc, Xs.ToArray(), Ys.ToArray());
    }

    // 家具の角などに引っ掛かったら、空いている向きへ半歩よけてから道を引き直す
    private static bool StepAside(PlayerControl pc, Vector2 pos, float step = 0.5f)
    {
        float turn = (float)Rng.NextDouble() * 6.283f;
        for (int i = 0; i < 8; i++)
        {
            float a = turn + i * 0.7854f, x = pos.x + FxMath.Cos(a) * step, y = pos.y + FxMath.Sin(a) * step;
            var to = FxMath.V2(x, y);
            if (!Terrain.StandSpot.Open(to, 0.25f) || PhysicsHelpers.AnythingBetween(pos, to, Constants.ShipAndObjectsMask | (1 << 12), false)) continue; // 12 = 家具
            Dummy.WalkTo(pc, x, y);
            return true;
        }
        return false;
    }

    // 閉じた扉に突き当たったら、人が扉の画面を解いた時と同じ送信で開ける
    private static bool OpenDoor(PlayerControl pc, Vector2 pos)
    {
        if (!OpenDoorAt(pos)) return false;
        if (Minds.TryGetValue(pc.PlayerId, out var m)) m.DoorAt = Time.time;
        return true;
    }

    // 扉を開ける画面の前にいるか (開けてから少しの間)
    internal static bool AtDoor(byte id) => Minds.TryGetValue(id, out var m) && Time.time - m.DoorAt < 0.5f;

    // 台の画面を開いている間に当たるか (タスク・お揚げ)。行き先の台の前に立っているだけのふりは入らない
    internal static bool AtConsole(byte id) => Minds.TryGetValue(id, out var m) && m.Working && (m.TaskIsReal || m.Dish >= 0);

    // 止まっていると死ぬボット: 止まっている・引っ掛かって進んでいない時は、近くの空いた所へ動く
    internal static void KeepMoving(PlayerControl pc)
    {
        if (!BotRules.Restless(pc) || BotLinks.Riding(pc)) return;
        long now = Environment.TickCount64;
        if (!Minds.TryGetValue(pc.PlayerId, out var m)) Minds[pc.PlayerId] = m = new Mind { KillReadyMs = now + FirstKillMs };
        var pos = pc.GetTruePosition();
        if (Dist(pos.x, pos.y, m.AtX, m.AtY) > 0.05f)
        {
            m.AtX = pos.x; m.AtY = pos.y;
            m.StillMs = now;
        }
        if (Dummy.IsWalking(pc.PlayerId))
        {
            if (now - m.StillMs < JamMs) return;
            // 行き先は捨てて選び直す (残すと、よけ終えた所を着いた所と数える)
            m.HasGoal = m.Working = false;
            m.StillMs = now;
        }
        if (StepAside(pc, pos, 0.5f + (float)Rng.NextDouble())) return;
        // 体の幅だけ空いた所が無い (家具と壁の角): いちばん開けた向きへ
        var open = BotPlay.OpenDirection(pos);
        Dummy.WalkTo(pc, pos.x + open.x, pos.y + open.y);
    }

    private static bool OpenDoorAt(Vector2 pos)
    {
        var ship = ShipStatus.Instance;
        if (!ship || ship.AllDoors == null || !ship.Systems.ContainsKey(SystemTypes.Doors)) return BotLinks.KnockNear(pos);
        OpenableDoor near = null;
        float best = 1.5f;
        foreach (var d in ship.AllDoors)
        {
            if (!d || d.IsOpen || d.Room == SystemTypes.Decontamination) continue;
            Vector3 at = d.transform.position;
            float dist = Dist(at.x, at.y, pos.x, pos.y);
            if (dist < best) { best = dist; near = d; }
        }
        if (!near) return BotLinks.KnockNear(pos);
        ship.RpcUpdateSystem(SystemTypes.Doors, (byte)(near.Id | 64));
        return true;
    }

    private static bool Think(PlayerControl pc, Mind m, long now)
    {
        if (!pc.CanMove || BotLinks.Riding(pc)) return false;
        var pos = pc.GetTruePosition();
        bool killer = IsKiller(pc);

        // 死体の通報 (かくれんぼには通報も会議も無い。会議の無い設定では断られ続けて死体の横で止まるので、しない)
        // リモコンで人を操っている間は、人の体も止まっていて通報できない
        for (int i = 0; !Roles.Impostor.RemoteController.Operating(pc) && Options.GameModeSwitch.IsNormal && !Rules.GameRules.MeetingsOff && i < Bodies.Count; i++)
        {
            var b = Bodies[i];
            if (!Roles.PortKit.Reportable(b) || MatchLog.Of(b.ParentId)?.KillerId == pc.PlayerId) continue; // 自分が殺した死体は通報しない
            var bp = b.TruePosition;
            if (Dist(bp.x, bp.y, pos.x, pos.y) > ReportRange || Blocked(pos, bp)) continue;
            var info = GameData.Instance.GetPlayerById(b.ParentId);
            if (info == null) continue;
            Dummy.StopWalk(pc);
            BotChat.OnReport(pc, info, bp);
            Dummy.Report(pc, info);
            return true;
        }

        // 役職の能力: 近くに見えている相手がいて能力が使える (または使っている途中) なら、役職の戦い方で使う
        if (killer && BotPlay.Engage(pc, Foe(pc, pos.x, pos.y)))
        {
            m.HasGoal = m.Working = false;
            return false;
        }

        // キル
        // ロビーのボットのキルの待ち時間は本物の人と同じ数え方 (BotRound)
        bool ours = BotPlay.IsOurs(pc.PlayerId);
        if (killer && now >= m.KillRetryMs && (ours ? BotRound.KillReady(pc.PlayerId) : now >= m.KillReadyMs))
        {
            var target = KillTarget(pc, pos.x, pos.y);
            if (target)
            {
                Dummy.StopWalk(pc);
                string why = Dummy.Kill(pc, target);
                if (why == null)
                {
                    m.KillReadyMs = now + KillCooldownMs(pc);
                    if (ours) BotRound.Killed(pc.PlayerId);
                    m.HasGoal = m.Working = false;
                    return true;
                }
                m.KillRetryMs = now + 1000; // 断られたら少し待ってから
            }
        }

        // 本命を決めないと死ぬスカーレット: 決まるまでは、いちばん近い人を追いかけて本命に選ぶ
        if (RoleState.Of(pc) is Roles.Neutral.Scarlet { BotFavorite: { } fav } && fav.UsesLeft != 0)
        {
            m.HasGoal = m.Working = false;
            BotPlay.Chase(pc, fav);
            return false;
        }

        // タスクの最中
        if (m.Working)
        {
            if (now < m.WorkUntilMs) return false;
            m.Working = false;
            m.HasGoal = false;
            if (m.Dish >= 0) { Eat(pc, m.Dish); m.Dish = -1; return false; }
            if (m.TaskIsReal && !killer && !BotRules.RoomShut(m.Room)) pc.RpcCompleteTask(m.TaskId);
            return false;
        }
        if (Dummy.IsWalking(pc.PlayerId)) return false;
        bool stuck = Dummy.TakeStuck(pc.PlayerId);
        if (m.HasGoal && !stuck && m.Crossing && ++m.Crossings <= MaxCrossings)
        {
            if (!Head(pc, m, pos.x, pos.y, now)) m.HasGoal = false;
            return false;
        }
        if (m.HasGoal && !stuck && !m.Crossing)
        {
            // 着いた: 数秒立ってから終える
            m.Working = true;
            m.WorkUntilMs = now + (m.Dish >= 0 ? 4000 : 2000) + Rng.Next(2500);
            return false;
        }
        PickGoal(pc, m, pos.x, pos.y, killer, now);
        // 道が無い時は地図の全部を見終わるまで分からないので、続けて探さない
        if (m.HasGoal) m.NoPath = 0;
        else if (++m.NoPath >= 2) m.NextThinkMs = now + NoPathMs;
        return false;
    }

    // 行き先 (ToX, ToY) への道を歩かせる。歩いて行けなければ、はしご・階段・除染室などを渡る道を探す
    private static bool Head(PlayerControl pc, Mind m, float x, float y, long now)
    {
        BotLinks.Link via = null;
        bool apart = Maps.Athanasios.On && Maps.SkyWays.DeckOf(y) != Maps.SkyWays.DeckOf(m.ToY); // 別の階へは、歩くだけでは必ず行けない
        if (apart || !DummyNav.Path(x, y, m.ToX, m.ToY, Xs, Ys))
        {
            var links = BotLinks.For(pc);
            if (links.Count == 0 || !DummyNav.Path(x, y, m.ToX, m.ToY, Xs, Ys, false, links, out via)) return false;
        }
        m.Crossing = via != null;
        if (via != null && (Xs.Count == 0 || Dist(Xs[^1], Ys[^1], x, y) < 0.3f))
        {
            BotLinks.Use(pc, via);
            m.NextThinkMs = now + LinkMs;
        }
        else Dummy.WalkPath(pc, Xs.ToArray(), Ys.ToArray());
        return true;
    }

    private static bool Head(PlayerControl pc, Mind m, float x, float y, Vector2 to, long now)
    {
        m.ToX = to.x; m.ToY = to.y;
        m.Crossings = 0;
        return m.HasGoal = Head(pc, m, x, y, now);
    }

    // 皿のお揚げを食べ終えた (その間に誰かが食べた・離された時は何も起きない)
    private static void Eat(PlayerControl pc, int dish)
    {
        if (RoleState.Of(pc) is not Roles.Neutral.Spectre fox) return;
        if (Roles.Neutral.SpectreDishes.Nearest(pc.GetTruePosition(), d => d.Id == dish && !d.Ate) == null) return;
        Roles.Neutral.SpectreDishes.Set(dish, true, pc.PlayerId);
        fox.BotAte();
    }

    // 腹の減ったスペクターの行き先: いちばん近い、盛ってある皿
    private static bool Dish(PlayerControl pc, float x, float y, out Vector2 at, out int id)
    {
        at = default;
        id = -1;
        if (RoleState.Of(pc) is not Roles.Neutral.Spectre { BotHungry: true }) return false;
        var d = Roles.Neutral.SpectreDishes.Nearest(FxMath.V2(x, y), d => !d.Ate, throughWalls: true, range: float.MaxValue);
        if (d == null) return false;
        at = d.At;
        id = d.Id;
        return true;
    }

    private static void PickGoal(PlayerControl pc, Mind m, float x, float y, bool killer, long now)
    {
        m.HasGoal = false;
        m.Dish = -1;
        m.TaskIsReal = false;
        if (Dish(pc, x, y, out var plate, out int dish) && Head(pc, m, x, y, plate, now))
        {
            m.Dish = dish;
            return;
        }
        // クルーは終わっていないタスク、キル役はどこかの端末
        var tasks = pc.Data.Tasks;
        for (int tries = 0; tries < 4; tries++)
        {
            Vector2 at;
            m.TaskIsReal = false;
            if (!killer && tasks != null && tasks.Count > 0)
            {
                var open = new List<NetworkedPlayerInfo.TaskInfo>();
                foreach (var t in tasks) if (t != null && !t.Complete) open.Add(t);
                if (open.Count == 0) { if (!Random(out at)) return; }
                else
                {
                    var t = open[Rng.Next(open.Count)];
                    m.TaskId = t.Id;
                    m.TaskIsReal = true;
                    if (!ConsoleFor(t.TypeId, out at, out m.Room)) continue;
                }
            }
            else if (killer && Rng.Next(2) == 0 && Prey(pc, out at)) { }
            else if (!Random(out at)) return;
            if (Head(pc, m, x, y, at, now)) return;
        }
    }

    private static void Votes(MeetingHud hud, List<PlayerControl> all, long now)
    {
        // 話し合いの間は投票できない (本編の人と同じ)
        var st = hud.state;
        if (st != MeetingHud.MeetingStates.NotVoted && st != MeetingHud.MeetingStates.Voted) return;
        for (int i = 0; i < all.Count; i++)
        {
            var pc = all[i];
            if (!pc || pc.Data == null || pc.Data.IsDead || pc == DummyPilot.Voter || BotPlay.Handles(pc.PlayerId)) continue;
            // 試合の始めすぐの会議だと、まだ考えたことのないダミーもいる
            if (!Minds.TryGetValue(pc.PlayerId, out var m)) Minds[pc.PlayerId] = m = new Mind { KillReadyMs = now + KillCooldownMs(pc) };
            // 入れた先の人が会議中に死ぬと本編と同じく票が外れるので、入れた後も時々見て入れ直す
            bool first = m.VoteAtMs == 0;
            if (!first && now < m.VoteAtMs) continue;
            m.VoteAtMs = now + 2000 + Rng.Next(4000);
            if (first || !BotRules.CanVote(hud, pc)) continue;
            m.Voted = true;
            byte to = VoteTarget(pc);
            Dummy.Vote(pc, to);
            BotChat.OnVote(pc, to);
        }
    }

    private static byte VoteTarget(PlayerControl self)
    {
        if (!Rules.GameRules.NoSkip && Rng.Next(10) < 4) return BotRules.Skip;
        var cands = new List<byte>();
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (p == self || !PortKit.Alive(p) || BotRules.Mates(self, p)) continue;
            if (Flight.BattleMeeting.DropsVote(self.PlayerId, p.PlayerId)) continue; // 数えない票
            cands.Add(p.PlayerId);
        }
        return cands.Count == 0 ? BotRules.PassVote(self) : cands[Rng.Next(cands.Count)];
    }

    // 間に壁や閉じた扉があるか (本物の人の通報とキルと同じく、越えては届かない)
    private static bool Blocked(Vector2 from, Vector2 to) => PhysicsHelpers.AnythingBetween(from, to, Constants.ShipAndObjectsMask, false);

    private static PlayerControl KillTarget(PlayerControl self, float x, float y)
    {
        float reach = Roles.KillAbility.Reach(self);
        PlayerControl best = null;
        float bestD = float.MaxValue;
        int near = 0;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!BotRules.Foe(self, p)) continue;
            var q = p.GetTruePosition();
            float d = Dist(q.x, q.y, x, y);
            if (d <= WitnessRange) near++;
            if (d <= reach && d < bestD && BotRules.CanAim(self, p) && !Rules.VanillaTweaks.Shielded(p) && !Blocked(FxMath.V2(x, y), q)) { bestD = d; best = p; }
        }
        // 目撃者 (相手のほかに近くにいる人) がいたらやめる
        return best && near <= 1 ? best : null;
    }

    // 能力を向ける相手: EngageRange 以内で壁越しでない、いちばん近い人 (味方でない人)
    private static PlayerControl Foe(PlayerControl self, float x, float y)
    {
        PlayerControl best = null;
        float bestD = EngageRange;
        var from = FxMath.V2(x, y);
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!BotRules.CanAim(self, p)) continue;
            var q = p.GetTruePosition();
            float d = Dist(q.x, q.y, x, y);
            if (d >= bestD || Blocked(from, q)) continue;
            bestD = d;
            best = p;
        }
        return best;
    }

    // キル役のうろつき先: 誰か (味方でない人) の今いる所
    private static bool Prey(PlayerControl self, out Vector2 at)
    {
        at = default;
        var cands = new List<PlayerControl>();
        foreach (var p in PlayerControl.AllPlayerControls)
            if (BotRules.CanAim(self, p)) cands.Add(p);
        if (cands.Count == 0) return false;
        at = cands[Rng.Next(cands.Count)].GetTruePosition();
        return true;
    }

    private static bool IsKiller(PlayerControl pc) =>
        (pc.Data.Role && pc.Data.Role.IsImpostor) || KillAbility.UsesFor(pc);

    private static long KillCooldownMs(PlayerControl pc) => (long)(KillAbility.CooldownOf(pc) * 1000f);

    private static int _desks;

    private static void BuildConsoles()
    {
        Consoles.Clear();
        AnyConsole.Clear();
        var ship = ShipStatus.Instance;
        foreach (var c in ship.AllConsoles)
        {
            if (!c) continue;
            Vector2 p = c.transform.position;
            AnyConsole.Add(p);
            if (c.TaskTypes != null) foreach (var tt in c.TaskTypes) Know(tt, p, c.Room);
            // 給油・ゴミ捨て・航路・水やりの台は、種類をこちらの欄だけに持つ
            if (c.ValidTasks != null) foreach (var v in c.ValidTasks) if (v != null) Know(v.taskType, p, c.Room);
        }
    }

    private static void Know(TaskTypes type, Vector2 at, SystemTypes room)
    {
        if (!Consoles.TryGetValue((int)type, out var list)) Consoles[(int)type] = list = new List<(Vector2, SystemTypes)>();
        if (!list.Contains((at, room))) list.Add((at, room));
    }

    private static bool ConsoleFor(byte typeId, out Vector2 at, out SystemTypes room)
    {
        at = default;
        room = default;
        var task = ShipStatus.Instance.GetTaskById(typeId);
        if (!task || !Consoles.TryGetValue((int)task.TaskType, out var list) || list.Count == 0) return false;
        (at, room) = list[Rng.Next(list.Count)];
        return !BotRules.RoomShut(room);
    }

    // ボットのキルの待ち時間を seconds 秒 (省くと設定の秒) から数え直す。今の待ちの方が長ければそのまま。ボットでなければ何もしない。
    // 本人の待ち時間 (killTimer) を入れ直す所で一緒に呼ぶ (ボットの待ち時間はホストがここと BotRound で数えていて、killTimer は見ない)
    internal static void HoldKill(PlayerControl bot, float seconds = -1f)
    {
        if (!Dummy.Owns(bot)) return;
        if (seconds < 0f) seconds = KillAbility.CooldownOf(bot);
        BotRound.HoldKill(bot.PlayerId, seconds);
        if (Minds.TryGetValue(bot.PlayerId, out var m)) m.KillReadyMs = Math.Max(m.KillReadyMs, Environment.TickCount64 + (long)(seconds * 1000f));
    }

    private static bool Random(out Vector2 at)
    {
        at = default;
        if (AnyConsole.Count == 0) return false;
        at = AnyConsole[Rng.Next(AnyConsole.Count)];
        return true;
    }

    private static float Dist(float ax, float ay, float bx, float by)
    {
        float dx = ax - bx, dy = ay - by;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    // テスト用: 終えていない仕事の種類と、知っている台の数
    private static string Left(byte id)
    {
        var tasks = PortKit.ById(id)?.Data?.Tasks;
        if (tasks == null || !ShipStatus.Instance) return "-";
        var sb = new System.Text.StringBuilder();
        foreach (var t in tasks)
        {
            if (t == null || t.Complete) continue;
            var task = ShipStatus.Instance.GetTaskById(t.TypeId);
            if (!task) { sb.Append($"?{t.TypeId},"); continue; }
            sb.Append($"{task.TaskType}:{(Consoles.TryGetValue((int)task.TaskType, out var l) ? l.Count : 0)},");
        }
        return sb.ToString();
    }

    // テスト用: ダミーごとの今の状態
    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        long now = Environment.TickCount64;
        foreach (var (id, m) in Minds)
            sb.Append($" [{id} left={Left(id)} goal={m.HasGoal} work={m.Working} walk={Dummy.IsWalking(id)} task={(m.TaskIsReal ? m.TaskId.ToString() : "-")} kill={Math.Max(0, m.KillReadyMs - now) / 1000}s voted={m.Voted}]");
        return $"minds={Minds.Count}{sb}";
    }

    private static void Reset()
    {
        Minds.Clear();
        Bodies.Clear();
        _wasMeeting = false;
        BotChat.Reset();
    }
}
