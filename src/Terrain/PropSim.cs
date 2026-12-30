using System;
using System.Collections.Generic;
using MoreRolesPlus.Bridge;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 爆発・打撃で船の小物と家具が動く (自分の絵を持つ物だけ。部屋の絵に描き込まれた物は動かない)。
// - 小物 (幅 SmallMax 以下で倒れる物でない) = 吹き飛んで回りながら床を滑り、壁で跳ね返る。止まった所にずっと残る。
// - 椅子・台・箱と中くらいの物 (MediumMax 以下) = 強く押されると、縦長の物は足元を軸に横倒しになって少し滑り、
//   横長の物は押されてずれながら少しねじれる。弱いと揺れる。
// - 物の上に載っている物 = その場で揺れるだけ。当たり判定のある家具は動かさない (歩ける所を変えない)。
//   表で揺れると決めた家具 (温室のプランター) だけは当たり判定ごと揺れる (動かないので歩ける所は戻る)。
// 全員の手元で同じ所に止まるように、水 (WaterSim) と同じく試合の刻みの Delay 遅れで整数だけで動かす (確定の状態 A)。
// 見せるのは A の写し (D) を今の刻みまで先に進めた物: 爆発と同時に吹き飛ぶ。結果が届くたびに A から今まで計算し直すので、
// 遅れて届いた客の手元でも A が追いついた時に D と同じになる。
// 位置は SolidMap の原点からの 1/1024 単位。壁は SolidMap の升 (壊した穴も通る)・通気口と端末の周りも通さない。
// 絵は 1 刻み前と今の間を GameClock.Frac で補間して、動いている物・揺れている物だけ毎フレーム書く。
// 外壁の穴 (Decompression) が開いている間は流れに引かれる: 小物と中くらいの物は気圧 30% 以上の間・重い物は口から 5 単位以内だけ (引かれている間は見た目だけ震える)。
// 口に着いたら、口より小さい物は宇宙へ消え、大きい物は口をふさぐ (確定側の刻みで Decompression へ知らせる)
internal static partial class PropSim
{
    private const int Delay = WaterSim.Delay;
    private const int Unit = 1024;
    private const int MaxStepsPerFrame = 20;
    private const float SmallMax = 0.7f, MediumMax = 1.6f;
    private const int MaxActive = 40;

    private const int Speed0 = 205;           // 爆心での初速 (6 単位/秒 = 1 刻み 0.2 単位)
    private const int StrikeSpeed = 100;      // 打撃の初速 (3 単位/秒)
    private const float BlastReach = 1.5f;    // 爆発の半径の何倍まで届くか
    private const float StrikeReach = 0.8f;   // 打撃の当たった点からの距離
    // 押し: 起点から向きの先の扇形 (根元の半幅 PushBase・広がり PushSpread/256 = 約 30°)
    private const int PushBase = 410;         // 0.4 単位 (1/1024)
    private const int PushSpread = 148;
    private const int Friction = 9;           // 1 刻みの速さの減り (8 単位/秒²)
    private const int Bounce = 2;             // 壁で跳ね返る速さ = Bounce / 5
    private const int SpinMin = 96, SpinMax = 192; // 回る速さ (1/16 度/刻み・180〜360 度/秒)
    private const int TipSpeed = 176;         // 倒れる速さ (1/16 度/刻み・11 度)
    private const int TipAt = 64;             // この強さ (/256) 以上で中くらいの物が倒れる
    private const int SlideMedium = 90;       // 倒れた物が滑る速さの割合 (/256)
    private const int SlideWide = 150;        // 横長の物 (倒さずに押してずらす) が滑る速さの割合 (/256)
    private const int TwistMin = 240, TwistMax = 400; // 横長の物が押されてねじれる角度 (1/16 度・15〜25 度)
    private const int FootR = 96;             // 足元の当たりの半径 (0.09 単位)
    private const float ObstacleR = 0.3f;     // 通気口・端末の周りの通さない半径
    private const int WobbleSteps = 24;       // 揺れが収まるまで (0.8 秒)
    private const int WobbleMax = 160;        // 揺れの最大 (1/16 度・10 度)
    private const int HeavySlide = 141;       // 部屋の絵から持ち上げた家具が滑る速さの割合 (/256・0.55 倍)
    private const int HeavyFriction = 4;      // 同じく 1 刻みの速さの減り (重いので一度動くと滑る)
    private const int HeavyTwist = 160;       // 同じくねじれる角度の最大 (1/16 度・10 度)
    private const float HeavyBox = 0.85f;     // 重い物の壁の当たり: 範囲の半分のこの割合の箱の 8 点
    // 流れ (外壁の穴): 速さ = Flow × 引く強さ × 気圧 × 種類の割合 (/256) へ 1 刻みに 1/PullEase ずつ寄る。引かれている間は床の摩擦なし
    private const int Flow = 100;             // 1 刻みの速さ (1/1024 単位・約 2.9 単位/秒) = 満タンの口の際で約 4.7 単位/秒
    private const int PullSmall = 256, PullMedium = 180, PullHeavy = 154;
    private const int PullEase = 4;
    private const int PullStart = 12;         // 止まっている物はこの速さ (0.35 単位/秒) 以上で動き出す
    private const int PullMinPress = Decompression.Full * 3 / 10; // 小物と中くらいの物は気圧 30% 以上で引かれる
    private const float RattleMove = 0.025f, RattleTurn = 1.2f; // 引かれている家具の震え (単位・度)
    private const int HeavyReach = 5;         // 重い物は口からこの道のり (単位) 以内だけ
    private const int ResyncPull = 15;        // 引いている間に見せる用を確定から計算し直す間隔 (0.5 秒)
    // 水: 深さが種類ごとの浮く深さ (Full = 1 単位) を超えた物は、速さが水の流れ × 種類の割合 (/256) へ 1 刻みに 1/SweepEase ずつ寄る。
    // 浮いている間は床の摩擦なし。固定の物は流さない。重い物 (当たり判定のある家具) は深い水で強い流れの時だけ、ゆっくりずれる (流されている間は震える)
    private const int FloatSmall = WaterSim.Full / 12, FloatMedium = WaterSim.Full / 4, FloatHeavy = WaterSim.Full * 6 / 10;
    private const int SweepSmall = 256, SweepMedium = 200, SweepHeavy = 110;
    private const int HeavySweepStart = 24;   // 重い物は流れ (×割合) がこの速さ (0.7 単位/秒) 以上の間だけ動く
    private const int HeavyDoorGap = 3;       // 重い物の当たりの箱からこの升数 (0.75 単位) の内に扉があれば流さない (戸口をふさがない)
    private const int SweepEase = 6;
    // 浮く家具 (木箱・缶 = FurnitureHeights の Floats): 膝の深さから浮き、流れに素直に乗る。沈む重い物のようには震えず、ゆっくり揺れる
    private const int FloatLight = WaterSim.Full / 5, SweepLight = 210;
    private const int DriftTwist = 128;       // 流され始めにゆっくり回る角度の最大 (1/16 度・8 度)
    private const float BobMove = 0.018f, BobTurn = 1.4f;
    private const float Draft = 0.2f, FloatRise = 0.6f; // 浮いた時に水に沈んでいる高さ (FloatLight と同じ)・水位の分だけ絵を持ち上げる縮み
    private const int SweepStill = 4;         // 流れがこれより遅ければ止まっているとみなす (摩擦が戻る)
    // 載っている物が縁から外れて落ちる: 絵の上で下がる量 = 載っていた家具の前面の高さ (水があればその分だけ短い)
    private const int FallStep = 130, FallOut = 70; // 1 刻みに落ちる長さと、横の縁から落ちる時に家具の外へ出る長さ (1/1024・約 3.8 と 2 単位/秒)
    private const float PerchProbe = 0.05f;
    private const int FurnitureLayer = 12;
    private const int PerchMove = Unit / 4;     // 元の場所からこれだけ動いたら机から落ちたとみなす
    // ぶつかる音: 壁 (家具どうし) へ向かう速さがこれ以上の時だけ。同じ物は BumpGap 刻み空ける・1 フレーム BumpPerFrame まで
    private const int BumpMin = 40;           // 1.2 単位/秒
    private const int BumpFull = 200;
    private const int BumpGap = 12;
    private const int BumpPerFrame = 3;

    internal static bool MovableSprite(string name) => Movable.Contains(name);

    // 動かす物の絵の名前 (部屋の絵と別の絵を持つ小物と家具)
    private static readonly HashSet<string> Movable = new()
    {
        "pumpkin1", "pumpkin2", "pumpkin3", "pumpkin4", "pumpkin5", "candyBowl", "candle", "halls_spraybottle", "medbay_scale",
        "lounge_stool", "records_chair", "cockpit_chair", "security_chair", "shower_bench1", "shower_bench2", "showers_bench3",
        "rock1", "rock2", "rock3", "snowman", "crate", "croppedBoxes", "croppedBARRELS", "croppedWatercooler", "croppedCoffeetable",
        "obj_recRoom_floatieHead", "storagebox", "sample1", "sample2", "sample3", "sample4", "sample5",
        "vault_goldhat", "vault_purplejacket", "vault_shako", "vault_sword", "vault_gun", "vault_rubyglow",
    };

    // 倒れる物 (椅子・台・箱)。ほかは転がる小物
    private static readonly HashSet<string> Tippable = new()
    {
        "medbay_scale", "lounge_stool", "records_chair", "cockpit_chair", "security_chair", "shower_bench1", "shower_bench2", "showers_bench3",
        "snowman", "crate", "croppedBoxes", "croppedBARRELS", "croppedWatercooler", "croppedCoffeetable", "storagebox", "candle",
    };

    private enum Kind : byte { Small, Medium, Fixed, Heavy }

    // 動きの状態 (確定 A と見せる用 D で同じ形)
    private sealed class St
    {
        public int Px, Py, Vx, Vy, Spin;
        public int Ang, Tip;        // 回り (1/16 度)。Tip = 倒れる先 (0 = 倒れない)
        public int WobStart = int.MinValue, WobAmp;
        public bool Active, Moved;
        public bool Pulled;         // この刻みで流れに引かれている (摩擦なし)
        public bool Rattle;         // 流れに引かれて動いている (重い物を震わせる・見た目だけで刻みの計算には使わない)
        public bool Gone, Stuck;    // 口から宇宙へ消えた / 口に着いて止まった (大きい物はふさいでいる)
        public int Base;            // 載っている家具の番号 + 1 (0 = 床)
        public int Fall;            // 縁から外れて落ちる残り (1/1024)
        public int FallX;           // 横の縁から落ちた向き (-1・1・0 = 手前・2 = 箱の上から手前へ)
        public int PortalIn;        // 通ったポータルの出口 (持ち主 × 2 + 側 + 1)。その輪の外へ出るまで次は通らない
        public uint Rng;

        public void CopyFrom(St o)
        {
            Px = o.Px; Py = o.Py; Vx = o.Vx; Vy = o.Vy; Spin = o.Spin; Ang = o.Ang; Tip = o.Tip;
            WobStart = o.WobStart; WobAmp = o.WobAmp; Active = o.Active; Moved = o.Moved; Rng = o.Rng;
            Pulled = o.Pulled; Rattle = o.Rattle; Gone = o.Gone; Stuck = o.Stuck; PortalIn = o.PortalIn; Base = o.Base; Fall = o.Fall; FallX = o.FallX;
        }
    }

    private sealed class Prop
    {
        public Transform Tr;
        public Kind Kind;
        public string Name;
        public Vector3 T0;          // 元の transform の位置
        public float Rot0;          // 元の z の回転
        public Vector2 F0, Pivot0;  // 元の足元・回す軸 (ワールド)
        public bool Tall, Solid;
        public int PortalStep = int.MinValue; // 見せる用: この刻みで通った分の焼き直しは済み (計算し直しで同じ所を焼き直さない)
        public bool Sway;           // 当たり判定があっても揺らす (表の Wobble)
        public bool Perch;          // 机などの上に置かれている (元の場所にいる間は水に流されない・床の水に浸からない・天板の上の水には浸かる)
        public Prop Support;        // Perch の載っている家具
        public bool SupportTried;
        public bool Planted;        // 自分の当たり判定で床に立っている (元の場所にいる間は水に流されない・床の水には浸かる)
        public int A0x, A0y;        // 始めの足元 (1/1024)
        public FurnitureLift.Lift Lift; // 重い物 (部屋の絵から持ち上げる家具)
        public Rect Bounds0;            // 重い物の元の当たり判定の範囲
        public Collider2D Col;          // 重い物の当たり判定 (上に載っている物を拾う)
        public int Hx, Hy, Rad;          // 重い物の壁の当たりの箱の半分・押される距離に足す半径 (1/1024)
        public List<Rider> Riders;       // 重い物の上に載っていて一緒に動く絵
        public float Z;
        public SpriteRenderer[] Front;  // 水の影の写しで抜く絵 (この物と子の絵)
        public Vector3 FrontAt;         // 抜き型に塗った時の Transform の位置
        public float FrontR;            // Transform の位置から絵の端までの最大の距離
        public int FollowStep = int.MinValue; // 動いている途中に抜き型を最後に作り直した刻み
        public int SizeU;               // 長い辺 (1/1024)。口の幅より大きいと口をふさぐ
        public bool Hidden;             // 消えた絵を隠している
        public readonly St A = new(), D = new();
        public int Ox, Oy, OAng;    // D の 1 刻み前 (補間)
        public bool Path;           // 影の中の焼いた絵に写ったかもしれない範囲 (見せる用の足元が通った四角) を持っている
        public int Lx0, Ly0, Lx1, Ly1;
        public int Index;
        public float WaveX = float.NaN, WaveY; // 前に水面を押した時の足元 (波の絵)
        public int BumpStep = -BumpGap; // 見せる用で最後にぶつかる音を鳴らした刻み
        // 中の詰まった家具: 足元 (当たり判定の範囲) の水の升の床を天板 (Top・水の深さの物差し) まで上げる。
        // 足元の箱は足元 (A) からのずれと半幅 (1/1024)。Sx0..Sy1/STop = 今の刻印 (水の升・Sx1 < Sx0 = 無し)
        public int Top, FootOx, FootOy, FootHx, FootHy;
        public int Sx0, Sy0, Sx1 = -1, Sy1 = -1, STop;
        public bool Railed; // 水面の板は画素ごとの高さの手すりとして描く (RailSubmerge.cs)
        public bool Legs;  // 脚のある家具 (水は下を通る)
        public bool Upright; // 真横から見た板 (絵の高さ = 本当の高さ)
        public bool Deep;    // 奥行きのある低い机 (水面の板は天板を越えてから家具ごと沈める)
        public Sunk Sk;    // 水に浸かった時の水面の板
        public bool Light;   // 水に浮く重い物 (木箱・缶)
        public bool Lidded;  // 上に物が載る家具。Lid = 上の面 (足元からのずれ・1/1024)
        public int LidX0, LidY0, LidX1, LidY1;
        public bool Rests;   // 家具の上に載れる物。Rest = 上の面に触れる点 (足元からのずれ)
        public int RestX, RestY;
        public bool Piled;   // 重なった山の 1 つ: 前後は足元の下の縁の高さで決める (PileZ・PileY = 基準)
        public float PileZ, PileY;
        public int HomeX, HomeY; // 始めの足元 (描き込まれた影を見せてよいか)
        public float ColX, ColY; // 当たり判定の始めのずれ
        public float ShadeZ;     // 影用の写しの順番 (奥から)
        public int ShadeRank;
        public bool ShadeOn = true;
        public bool Shifted; // 元の所から動かして描いた (計算し直しで動いていないことになったら戻す)
        public bool ColOff;
        public float Raise, RaiseCol; // 浮いて持ち上がっている高さ (絵の単位・見た目だけ)・当たり判定を下げ戻した分
    }

    // 重い物 (家具) の上に載っている絵。Prop = 動く物として数えている物 (自分が押されて動いたら家具から離れる)・
    // null = 飾りなど名前の一覧に無い絵 (家具と一緒に動くだけ)
    private sealed class Rider
    {
        public Transform Tr;
        public Vector3 T0;
        public float Rot0;
        public Prop Prop;
    }

    // 刻みを進める側 (確定 / 見せる用)。同じ手順を別の状態に掛ける
    private sealed class World
    {
        public bool Display;
        public int Step;
        public readonly List<Prop> Act = new(), Wob = new();
        public St S(Prop p) => Display ? p.D : p.A;
    }

    private struct Pending
    {
        public int Tick;
        public bool Blast;
        public bool Push;
        public int Force;           // 押しの強さ (0..256)
        public int Cx, Cy, Reach;   // 1/1024
        public int Dx, Dy;          // 打撃の向き (長さ 256)
        public float ReachF;
        public ushort Seed;
    }

    private static readonly List<Prop> Props = new();
    private static readonly List<Prop> Heavies = new(); // Props のうち重い物 (重い物どうしの当たり)
    private static readonly World Auth = new(), Disp = new() { Display = true };
    private static readonly List<Prop> Shown = new();
    // 止まった家具の水の型抜きの作り直し待ち (元の場所・止まった所・半径・時刻)
    private static readonly List<(Vector2 A, Vector2 B, float R, long Due)> Settled = new();
    private const long FurnitureSettleMs = 100;
    private static readonly List<Pending> Queue = new();
    private static byte[] _block;    // 通気口・端末の周り (SolidMap と同じ升)
    private static int _w, _h, _cellU;
    private static Vector2 _org;
    private static bool _ready, _running, _failed;
    private static int _shipGen;
    private static bool _resync;
    private static bool _swept;               // 確定のこの刻みで水に流した物がある
    internal static int Swept { get; private set; }
    private static bool _hitHeavy;   // 直前の Blocked が別の重い物に当たった
    private static int _heardThrough = int.MinValue; // 見せる用のこの刻みまではぶつかる音を鳴らし済み (計算し直しで同じ所を鳴らさない)
    private static int _bumpsThisFrame;
    internal static int Bumps { get; private set; }
    private static (string Clip, Prop P, int Speed, float Vol, float Pitch, float X, float Y) _lastBump;
    private static string LastBump => _lastBump.Clip == null ? "-" : $"{_lastBump.Clip} {_lastBump.P.Name} speed={_lastBump.Speed} vol={_lastBump.Vol:0.00} pitch={_lastBump.Pitch:0.00} at {_lastBump.X:0.00},{_lastBump.Y:0.00}";
    internal static int Late { get; private set; }
    internal static int Kicks { get; private set; }
    internal static int Lost { get; private set; }     // 宇宙へ消えた数 (確定)
    internal static int Plugs { get; private set; }    // 口をふさいだ数 (確定)
    // 確定の刻みを進めている (Decompression はこちらに揃えて進む)
    internal static bool Drives => _running && !_failed;
    internal static int AuthStep => Auth.Step;

    // 確定を 1 刻み進める (TerrainStep から・減圧はこの刻みまで進んでいる)
    internal static void AdvanceAuth()
    {
        try
        {
            if (TerrainRewind.On) RewindHead();
            StepOnce(Auth);
            Auth.Step++;
            // 見せる用は今の流れで先回りしているので、引いている間は確定から時々計算し直す
            if ((Decompression.Pulling || _swept) && Auth.Step % ResyncPull == 0) _resync = true;
        }
        catch (Exception e) { Fail("step", e); }
    }

    // 船が替わったら片付ける (TerrainStep が刻みを進める前に呼ぶ)
    internal static void CheckShip()
    {
        if (GameClock.TerrainGen != _shipGen) { _shipGen = GameClock.TerrainGen; Reset(); _failed = false; }
    }

    // ── 入口 ───────────────────────────────────────────────────────────

    public static void OnApplied(in ResolvedDamage r)
    {
        try { Enqueue(r); }
        catch (Exception e) { Fail("apply", e); }
    }

    // 時戻し: 戻す刻み target 以後の出来事で、まだ処理していない物を捨てる
    internal static void RewindPurge(int target) => Queue.RemoveAll(p => p.Tick >= target);

    private static void Fail(string where, Exception e)
    {
        Plugin.Logger.LogError($"[PropSim] {where}: {e}");
        // 動かした物を元の所へ戻してこの船では止める (拾い直すと動いた後の位置を元の位置と取り違える)
        foreach (var p in Props)
        {
            try
            {
                if (p.Riders != null)
                    foreach (var q in p.Riders)
                        if (q.Tr) { q.Tr.position = q.T0; q.Tr.rotation = FxMath.RotZ(q.Rot0); }
                if (p.Hidden && p.Tr) p.Tr.gameObject.SetActive(true);
                if (p.ColOff && p.Col) p.Col.enabled = true;
                if (p.RaiseCol != 0f && p.Col) p.Col.offset = FxMath.V2(p.ColX, p.ColY);
                if (p.Lift != null) FurnitureLift.Restore(p.Lift);
                else if (p.D.Moved || p.Shifted || p.D.WobStart != int.MinValue) { p.Tr.position = p.T0; p.Tr.rotation = FxMath.RotZ(p.Rot0); }
            }
            catch { }
        }
        Reset();
        _failed = true;
    }

    private static void Enqueue(in ResolvedDamage r)
    {
        if (r.Kind.IsFire() || r.Kind is DamageKind.Water or DamageKind.Flood or DamageKind.Strain || !Ensure()) return; // 床のひびは物を押さない
        int tick = GameClock.Expand(r.Tick);
        if (!_running) { _running = true; Auth.Step = Disp.Step = Math.Min(tick, GameClock.Now - Delay); }
        var p = new Pending { Tick = tick, Seed = r.Seed, Cx = ToU(r.Position.x - _org.x), Cy = ToU(r.Position.y - _org.y) };
        if (r.Kind == DamageKind.Explosion)
        {
            p.Blast = true;
            p.ReachF = r.Size * BlastReach;
        }
        else if (r.Kind == DamageKind.Push)
        {
            p.Push = true;
            p.ReachF = r.Size;
            p.Force = (int)MathF.Round(r.Force * 256f);
            p.Dx = (int)MathF.Round(r.Direction.x * 256f);
            p.Dy = (int)MathF.Round(r.Direction.y * 256f);
        }
        else
        {
            p.ReachF = StrikeReach;
            p.Dx = (int)MathF.Round(r.Direction.x * 256f);
            p.Dy = (int)MathF.Round(r.Direction.y * 256f);
        }
        p.Reach = ToU(p.ReachF);
        if (p.Tick < Auth.Step) { Late++; p.Tick = Auth.Step; }
        int i = Queue.Count;
        while (i > 0 && Later(Queue[i - 1], p)) i--;
        Queue.Insert(i, p);
        _resync = true;
    }

    // 刻みの順。同じ刻みは着いた順 (人ごとに違う) でなく種と位置で並べる
    // 試合の始めの準備 (TerrainWarm): 動く物と家具を先に集める (最初の破壊で払うと 1 フレームが長く止まる)
    internal static void Warm()
    {
        try { Ensure(); }
        catch (Exception e) { Fail("warm", e); }
    }

    private static bool Later(in Pending a, in Pending b) =>
        a.Tick != b.Tick ? a.Tick > b.Tick : a.Seed != b.Seed ? a.Seed > b.Seed : a.Cx != b.Cx ? a.Cx > b.Cx : a.Cy > b.Cy;

    private static int ToU(float v) => (int)MathF.Floor(v * Unit);

    // ── 船の物を集める (最初の破壊の時に 1 回) ───────────────────────────

    private static bool Ensure()
    {
        if (_ready) return true;
        if (_failed) return false;
        var ship = ShipStatus.Instance;
        if (!ship || !SolidMap.Ensure() || !SolidMap.Valid) return false;
        _w = SolidMap.W; _h = SolidMap.H; _org = SolidMap.Origin;
        _cellU = (int)MathF.Round(Unit / SolidMap.Ppu);
        _block = new byte[_w * _h];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        FurnitureSplit.Apply(ship); // 1 枚の絵にまとめて描かれた家具を家具ごとに分けてから集める
        double tSplit = sw.Elapsed.TotalMilliseconds;
        var ownGo = new Dictionary<int, GameObject>();
        var own = OwnFurniture(ship, ownGo);
        double tOwn = sw.Elapsed.TotalMilliseconds;
        foreach (var v in ship.AllVents) if (v) Stamp(v.transform.position);
        // 家具に載った端末は家具と一緒に動くので、周りを塞がない (塞ぐと家具が自分の端末に引っ掛かる)
        foreach (var c in ship.AllConsoles) if (c && !OnOwnFurniture(c.transform, own)) Stamp(c.transform.position);
        Props.Clear();
        Heavies.Clear();
        var decor = new List<SpriteRenderer>();
        OwnRenderers(own, ownGo, out var ownSr, out var underOwn);
        foreach (var sr in ship.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (!sr.gameObject.activeInHierarchy || !sr.sprite) continue;
            if (ownSr.TryGetValue(sr.Pointer, out var ok))
            {
                var made = MakeOwn(sr, ok.Col, ok.Kind);
                if (made != null) Props.Add(made);
                continue;
            }
            if (underOwn.Contains(sr.Pointer)) continue; // 家具の子 (端末など) は親と一緒に動く
            if (!Movable.Contains(sr.sprite.name)) { decor.Add(sr); continue; }
            var prop = Make(sr);
            if (prop != null) Props.Add(prop);
        }
        double tScan = sw.Elapsed.TotalMilliseconds;
        var lifts = new List<FurnitureLift.Lift>();
        FurnitureLift.Collect(ship, lifts);
        int plain = Props.Count;
        // 飾りの候補 (小さな絵) の真ん中を先に 1 回だけ引く
        var decorAt = new List<(SpriteRenderer, Vector2)>();
        if (lifts.Count > 0)
            foreach (var sr in decor)
            {
                var b = sr.bounds;
                if (b.size.x <= 1.2f && b.size.y <= 1.2f) decorAt.Add((sr, (Vector2)b.center));
            }
        foreach (var l in lifts) Props.Add(MakeHeavy(l));
        for (int i = 0; i < Props.Count; i++) Props[i].Index = i;
        // 家具 (重い物) の上に載っている絵 (動く物と飾り) は家具と一緒に動かす。
        // 当たり判定が重なった家具 (分けた箱の山の手前の箱と奥の台) では、先に並んだ家具 (手前) だけが載せる
        double tLift = sw.Elapsed.TotalMilliseconds;
        var claimed = new HashSet<int>();
        foreach (var h in Props)
        {
            if (h.Kind != Kind.Heavy || !h.Col) continue;
            foreach (var q in Props)
            {
                if (q == h || q.Kind == Kind.Heavy || q.Tr == null || !h.Col.OverlapPoint(q.T0)) continue;
                if (!claimed.Add(q.Tr.GetInstanceID())) continue;
                (h.Riders ??= new List<Rider>()).Add(new Rider { Tr = q.Tr, T0 = q.T0, Rot0 = q.Rot0, Prop = q });
            }
            foreach (var (sr, c) in decorAt)
                if (h.Col.OverlapPoint(c) && IsDecor(sr) && claimed.Add(sr.transform.GetInstanceID()))
                    (h.Riders ??= new List<Rider>()).Add(new Rider { Tr = sr.transform, T0 = sr.transform.position, Rot0 = sr.transform.eulerAngles.z });
        }
        Heavies.Clear();
        foreach (var h in Props) if (h.Kind == Kind.Heavy) Heavies.Add(h);
        // 机など (家具の層の当たり判定) の上に置かれた物: 水は下を通るので、元の場所にいる間は流さない
        double tRide = sw.Elapsed.TotalMilliseconds;
        int perched = 0;
        foreach (var q in Props)
        {
            if (q.Kind != Kind.Small && q.Kind != Kind.Medium) continue;
            foreach (var col in Physics2D.OverlapCircleAll(q.F0, PerchProbe, 1 << FurnitureLayer))
            {
                if (!col || col.isTrigger || !col.enabled) continue;
                q.A0x = q.A.Px; q.A0y = q.A.Py;
                // 自分の当たり判定 (壁際の自販機・棚) は載っている机ではない
                var ct = col.transform;
                if (q.Tr && (ct == q.Tr || ct.IsChildOf(q.Tr) || q.Tr.IsChildOf(ct))) { q.Planted = true; continue; }
                q.Perch = true;
                perched++;
                break;
            }
        }
        // 中の詰まった家具 (高さの表)
        double tPerch = sw.Elapsed.TotalMilliseconds;
        Solids.Clear();
        Furnished.Clear();
        string shipName = FurnitureKinds.ShipName(ship);
        foreach (var q in Props)
        {
            if (!FurnitureHeights.TryGet(shipName, q.Name, out var fe)) continue;
            if (q.FootHx <= 0 || q.FootHy <= 0) FootFromSprite(q);
            AddFurnished(q, fe);
        }
        // 動かないが水には沈む家具 (動く物の一覧には入れない = 動かず、姿は始めのまま)
        Stills.Clear();
        foreach (var sr in decor)
        {
            if (!FurnitureHeights.TryGetStill(shipName, sr.sprite.name, out var fe)) continue;
            var q = Make(sr, true);
            if (q == null) continue;
            q.Kind = Kind.Fixed;
            FootFromSprite(q);
            Stills.Add(q);
            AddFurnished(q, fe);
        }
        var still = new List<FurnitureLift.Lift>();
        FurnitureLift.CollectStill(ship, still);
        foreach (var l in still)
        {
            if (!FurnitureHeights.TryGet(shipName, l.Name, out var fe) && !FurnitureHeights.TryGetStill(shipName, l.Name, out fe)) continue;
            var q = MakeHeavy(l);
            Stills.Add(q);
            AddFurnished(q, fe);
        }
        Pile();
        double tSolid = sw.Elapsed.TotalMilliseconds;
        Untie();
        double tUntie = sw.Elapsed.TotalMilliseconds;
        _ready = true;
        WaterArt.FrontAll();
        Plugin.Logger.LogInfo($"[PropSim] perched={perched} solids={Solids.Count} props={Props.Count} ms={sw.Elapsed.TotalMilliseconds:F1} (split={tSplit:F1} own={tOwn - tSplit:F1} scan={tScan - tOwn:F1} lift={tLift - tScan:F1} ride={tRide - tLift:F1} perch={tPerch - tRide:F1} solid={tSolid - tPerch:F1} untie={tUntie - tSolid:F1} front={sw.Elapsed.TotalMilliseconds - tUntie:F1})");
        return true;
    }

    private static void Stamp(Vector3 at)
    {
        int r = (int)MathF.Ceiling(ObstacleR * SolidMap.Ppu);
        int cx = (int)MathF.Floor((at.x - _org.x) * SolidMap.Ppu), cy = (int)MathF.Floor((at.y - _org.y) * SolidMap.Ppu);
        for (int y = cy - r; y <= cy + r; y++)
            for (int x = cx - r; x <= cx + r; x++)
            {
                if (x < 0 || y < 0 || x >= _w || y >= _h) continue;
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r) _block[y * _w + x] = 1;
            }
    }

    // 動かしてよい物か: 絵と当たり判定のほかに部品が無い・子に当たり判定や部品が無い (listed = 表に載った家具は端末などの子ごと動かす)
    private static Prop Make(SpriteRenderer sr, bool listed = false)
    {
        var go = sr.gameObject;
        bool solid = false;
        if (!listed) foreach (var c in go.GetComponentsInChildren<Component>(true))
        {
            string tn = c.GetIl2CppType().Name;
            if (tn == "Transform" || tn == "SpriteRenderer") continue;
            if (tn.EndsWith("Collider2D") && c.gameObject == go)
            {
                var col = c.TryCast<Collider2D>();
                if (col && !col.isTrigger) solid = true;
                continue;
            }
            return null;
        }
        var tr = sr.transform;
        var e = tr.eulerAngles;
        if (MathF.Abs(e.x) > 0.01f || MathF.Abs(e.y) > 0.01f) return null;
        var b = sr.bounds;
        Vector2 size = b.size;
        float big = Math.Max(size.x, size.y);
        var p = new Prop
        {
            Tr = tr, Name = sr.sprite.name, T0 = tr.position, Rot0 = e.z, Z = tr.position.z, Tall = size.y > size.x * 1.1f,
            F0 = FxMath.V2(b.center.x, b.min.y + Math.Min(0.15f, size.y * 0.2f)),
        };
        p.Solid = solid;
        p.SizeU = ToU(big);
        p.Kind = solid || big > MediumMax ? Kind.Fixed : Tippable.Contains(p.Name) || big > SmallMax ? Kind.Medium : Kind.Small;
        var a = p.A;
        a.Px = ToU(p.F0.x - _org.x);
        a.Py = ToU(p.F0.y - _org.y);
        // 壁際の物は足元が太らせた壁の線に掛かるので、近く (FreeSearch 升まで) の通れる所から動かし始める。
        // 見つからない物 (台の上に載っている物など) は揺れるだけ
        if (p.Kind != Kind.Fixed && Blocked(a.Px, a.Py))
        {
            if (FindFree(a.Px, a.Py, out int fx, out int fy))
            {
                a.Px = fx; a.Py = fy;
                p.F0 = FxMath.V2(_org.x + fx / (float)Unit, _org.y + fy / (float)Unit);
            }
            else p.Kind = Kind.Fixed;
        }
        // 小物は真ん中で回り、中くらいの物は足元を軸に倒れる
        p.Pivot0 = p.Kind == Kind.Small ? (Vector2)b.center : p.F0;
        p.D.CopyFrom(a);
        p.Ox = a.Px; p.Oy = a.Py;
        return p;
    }

    private const int FreeSearch = 5; // 0.31 単位

    private static bool FindFree(int x, int y, out int fx, out int fy)
    {
        for (int r = 1; r <= FreeSearch; r++)
            for (int a = 0; a < 8; a++)
            {
                fx = x + DirX[a] * r * _cellU / 256;
                fy = y + DirY[a] * r * _cellU / 256;
                if (!Blocked(fx, fy)) return true;
            }
        fx = x; fy = y;
        return false;
    }

    // 部屋の絵に描き込まれた家具: 範囲の真ん中を足元とし、壁の当たりは範囲を縮めた箱の 8 点で見る (始めから壁に掛かる時はさらに縮める)
    private static Prop MakeHeavy(FurnitureLift.Lift l)
    {
        Vector2 c = l.Bounds.center;
        var p = new Prop { Kind = Kind.Heavy, Name = l.Name, Lift = l, Col = l.Col, F0 = c, Pivot0 = c, T0 = FxMath.V3(c.x, c.y, 0f) };
        InitHeavy(p, l.Bounds);
        SetFoot(p, l.Bounds);
        return p;
    }

    private static void InitHeavy(Prop p, Rect b)
    {
        p.Bounds0 = b;
        p.SizeU = ToU(Math.Max(b.width, b.height));
        p.Rad = ToU(Math.Min(b.width, b.height) * 0.4f);
        // 自分の絵を持つ家具が壁の線に半分埋まって置かれている時 (Polus の崖際の箱の山) は、真ん中が壁の向こうで全方向が塞がる。
        // 範囲のうち歩ける升の重心を足元に (囲む四角の真ん中は斜めの壁の線の上に来やすい)、絵を回す軸も同じ所へ移す
        // (絵は軸からのずれで置くので動く前の見た目は変わらない)
        if (!FitHeavy(p, b.center, b.size) && p.Lift == null && OpenPart(b, out int cx, out int cy, out var size))
        {
            // 足元は整数の升のまま使う (float へ戻して丸め直すと端末で 1 升ずれうる)
            if (FitHeavy(p, cx, cy, size)) p.F0 = p.Pivot0 = FxMath.V2(_org.x + cx / (float)Unit, _org.y + cy / (float)Unit);
            else FitHeavy(p, b.center, b.size); // 歩ける所でも塞がる時は元の範囲の一番小さい箱に戻す
        }
        p.D.CopyFrom(p.A);
        p.Ox = p.A.Px; p.Oy = p.A.Py;
    }

    // c を足元に、壁の当たりの箱 (size の半分の割合) を縮めながら塞がらない大きさを探す (見つからなければ一番小さい箱のまま false)
    private static bool FitHeavy(Prop p, Vector2 c, Vector2 size) => FitHeavy(p, ToU(c.x - _org.x), ToU(c.y - _org.y), size);

    private static bool FitHeavy(Prop p, int px, int py, Vector2 size)
    {
        var a = p.A;
        a.Px = px;
        a.Py = py;
        for (float k = HeavyBox; k > 0.2f; k -= 0.15f)
        {
            p.Hx = ToU(size.x * 0.5f * k);
            p.Hy = ToU(size.y * 0.5f * k);
            if (!Blocked(p, a.Px, a.Py)) return true;
        }
        return false;
    }

    // 範囲 b のうち歩ける升 (足の 4 点が塞がっていない所) の重心と、それを囲む四角の大きさ
    private static bool OpenPart(Rect b, out int cx, out int cy, out Vector2 size)
    {
        int x0 = ToU(b.xMin - _org.x), x1 = ToU(b.xMax - _org.x), y0 = ToU(b.yMin - _org.y), y1 = ToU(b.yMax - _org.y);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, n = 0;
        long sx = 0, sy = 0;
        for (int y = y0; y <= y1; y += _cellU)
            for (int x = x0; x <= x1; x += _cellU)
            {
                if (Blocked(x, y)) continue;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                sx += x; sy += y; n++;
            }
        cx = 0; cy = 0; size = default;
        if (n == 0) return false;
        cx = (int)(sx / n);
        cy = (int)(sy / n);
        size = FxMath.V2((maxX - minX) / (float)Unit, (maxY - minY) / (float)Unit);
        return true;
    }

    // 自分の絵と当たり判定 (層 12 か船の層 9) を持つ家具のうち、動かし方の表 (FurnitureKinds) に載っている物 (絵の GameObject → 種類と当たり判定)。
    // 載っている端末 (子) は家具と一緒に動く
    private static Dictionary<int, (FurnitureKind Kind, Collider2D Col)> OwnFurniture(ShipStatus ship, Dictionary<int, GameObject> gos)
    {
        var map = new Dictionary<int, (FurnitureKind, Collider2D)>();
        string shipName = FurnitureKinds.ShipName(ship);
        foreach (var col in ship.GetComponentsInChildren<Collider2D>(true))
        {
            if (!col || !col.enabled || col.isTrigger) continue;
            int layer = col.gameObject.layer;
            if (layer != 12 && layer != 9) continue;
            if (!FurnitureKinds.TryGet(col.transform, shipName, out var kind, out var owner)) continue;
            // 当たり判定が絵の子にある家具は絵の GameObject で引く (絵と同じ GameObject の当たり判定があればそちら)
            var go = owner.gameObject;
            int id = go.GetInstanceID();
            if (owner == col.transform || !map.ContainsKey(id)) { map[id] = (kind, col); gos[id] = go; }
        }
        return map;
    }

    // 船の絵を全部見る前に、表の家具の絵 (ownSr) と家具の子孫の絵 (underOwn = 家具そのものは含めない) を il2cpp の物の場所で引けるようにしておく
    // (絵ごとに GameObject の番号や親を読みに行くと interop が多い)
    private static void OwnRenderers(Dictionary<int, (FurnitureKind Kind, Collider2D Col)> own, Dictionary<int, GameObject> gos,
        out Dictionary<IntPtr, (FurnitureKind Kind, Collider2D Col)> ownSr, out HashSet<IntPtr> underOwn)
    {
        ownSr = new Dictionary<IntPtr, (FurnitureKind, Collider2D)>();
        underOwn = new HashSet<IntPtr>();
        foreach (var (id, go) in gos)
        {
            if (!go) continue;
            var self = go.GetComponent<SpriteRenderer>();
            IntPtr selfPtr = self ? self.Pointer : IntPtr.Zero;
            if (self) ownSr[selfPtr] = own[id];
            foreach (var sr in go.GetComponentsInChildren<SpriteRenderer>(true))
                if (sr.Pointer != selfPtr) underOwn.Add(sr.Pointer);
        }
    }

    // tr が表の家具の子孫か (家具そのものは含めない)
    private static bool OnOwnFurniture(Transform tr, Dictionary<int, (FurnitureKind Kind, Collider2D Col)> own)
    {
        if (own.Count == 0) return false;
        for (var t = tr.parent; t; t = t.parent)
            if (own.ContainsKey(t.gameObject.GetInstanceID())) return true;
        return false;
    }

    // 表に載っている家具: 押してずらす物は重い物 (当たり判定の範囲の真ん中が足元)・倒れる物は縦長なら倒す。
    // 当たり判定は絵と同じ GameObject にあるので、絵を動かすと一緒に動く (揺れは当たり判定ごと回るので無し)
    private static Prop MakeOwn(SpriteRenderer sr, Collider2D col, FurnitureKind kind)
    {
        var p = Make(sr, true);
        if (p == null) return null;
        p.Solid = true;
        var b = col.bounds;
        var rect = Rect.MinMaxRect(b.min.x, b.min.y, b.max.x, b.max.y);
        if (kind == FurnitureKind.Wobble)
        {
            // 動かさずに絵の下の縁の真ん中を軸に揺れるだけ
            var sb = sr.bounds;
            p.Kind = Kind.Fixed;
            p.Sway = true;
            p.Pivot0 = FxMath.V2(sb.center.x, sb.min.y);
            p.Rad = ToU(Math.Max(b.size.x, b.size.y) * 0.5f); // 横に長いので爆発は縁から届く
        }
        else if (kind == FurnitureKind.Shove)
        {
            p.Kind = Kind.Heavy;
            p.Col = col;
            Vector2 co = col.offset;
            p.ColX = co.x; p.ColY = co.y;
            p.F0 = p.Pivot0 = rect.center;
            InitHeavy(p, rect);
        }
        else
        {
            // 倒れる物: 横に長い絵 (壁際の大きな棚など) は 90° 倒すと通路をふさぐので、ほかの横長の物と同じく滑ってねじれる
            Vector2 size = sr.bounds.size;
            p.Kind = Kind.Medium;
            p.Tall = size.x <= size.y * 1.5f;
            p.Pivot0 = p.F0;
        }
        SetFoot(p, rect);
        return p;
    }

    private static void AddFurnished(Prop q, FurnitureHeights.Entry fe)
    {
        if (q.FootHx <= 0 || q.FootHy <= 0) return;
        q.Top = (int)(fe.Top * WaterSim.Full);
        q.Legs = fe.Fill == FurnitureFill.Legs;
        q.Upright = fe.Upright;
        q.Deep = fe.Deep;
        Furnished.Add(q);
        if (!q.Legs) Solids.Add(q);
        q.Light = q.Kind == Kind.Heavy && fe.Floats;
    }

    // 重なって置かれた山 (FurnitureSplit の Lid / Rest) の載せ方を始めの状態から決める。
    // 世界の座標は端末ごとに末尾が違いうるので、足元の箱と同じく 1/256 に丸めて 1/2048 ずらす
    private static readonly List<(GameObject Go, Prop[] Of)> Inks = new();
    private static void Pile()
    {
        Inks.Clear();
        ShadeMake();
        if (FurnitureSplit.Piles.Count == 0) return;
        var byTr = new Dictionary<int, Prop>();
        foreach (var p in Props)
        {
            if (p.Kind != Kind.Heavy || !p.Tr || !FurnitureSplit.Piles.TryGetValue(p.Tr.name, out var pile)) continue;
            byTr[p.Tr.GetInstanceID()] = p;
            p.Piled = true;
            p.PileZ = pile.Z; p.PileY = pile.Y;
            p.HomeX = p.A.Px; p.HomeY = p.A.Py;
            if (FurnitureSplit.Lids.TryGetValue(p.Tr.name, out var lid))
            {
                p.Lidded = true;
                p.LidX0 = At(lid.xMin, _org.x) - p.A.Px; p.LidX1 = At(lid.xMax, _org.x) - p.A.Px;
                p.LidY0 = At(lid.yMin, _org.y) - p.A.Py; p.LidY1 = At(lid.yMax, _org.y) - p.A.Py;
            }
            if (FurnitureSplit.Rests.TryGetValue(p.Tr.name, out var rest))
            {
                p.Rests = true;
                p.RestX = At(rest.x, _org.x) - p.A.Px; p.RestY = At(rest.y, _org.y) - p.A.Py;
            }
        }
        foreach (var p in Heavies)
        {
            if (!p.Rests) continue;
            p.A.Base = BaseAt(Auth, p, p.A);
            p.D.Base = p.A.Base;
            BaseLook(p);
        }
        foreach (var (go, of) in FurnitureSplit.Shadows)
        {
            var list = new List<Prop>();
            foreach (var t in of) if (t && byTr.TryGetValue(t.GetInstanceID(), out var p)) list.Add(p);
            if (go && list.Count == of.Length) Inks.Add((go, list.ToArray()));
        }

        static int At(float v, float org) => ToU(MathF.Round(v * 256f) / 256f + 1f / 2048f - org);
    }

    // 影のカメラ (視界の外の絵) は奥行きを見ず、近い絵から塗るので、重なった山では奥の物が手前を塗りつぶす。
    // 影のカメラだけが写す層に同じ絵を置き、奥から順の番号を付ける (普段のカメラには写らないので、クルーとの前後は変わらない)
    private const int ShadeLayer = 10, ShadeStep = 32;
    private const string ShadeName = "MrpShade";
    private static readonly List<(Prop P, SpriteRenderer Src, SpriteRenderer Copy, int At, bool Live)> Shades = new();
    private static readonly List<Prop> ShadeOf = new();
    private static void ShadeMake()
    {
        Shades.Clear();
        ShadeOf.Clear();
        if (FurnitureSplit.Layered.Count == 0) return;
        foreach (var p in Props)
        {
            if (p.Lift != null || !p.Tr || !FurnitureSplit.Layered.Contains(p.Tr.name)) continue;
            ShadeOf.Add(p);
            var srs = new List<(SpriteRenderer Sr, float Z)>();
            foreach (var sr in p.Tr.GetComponentsInChildren<SpriteRenderer>(true))
                if (sr && sr.sprite && !sr.name.StartsWith("Mrp", StringComparison.Ordinal)) srs.Add((sr, sr.transform.position.z));
            // 上に載った飾りや小物 (子ではない) も、写しに塗りつぶされないように一緒に写す
            if (p.Riders != null)
                foreach (var r in p.Riders)
                    if (r.Tr) foreach (var sr in r.Tr.GetComponentsInChildren<SpriteRenderer>(true))
                        if (sr && sr.sprite && !sr.name.StartsWith("Mrp", StringComparison.Ordinal)) srs.Add((sr, sr.transform.position.z));
            srs.Sort((a, b) => b.Z.CompareTo(a.Z));
            for (int i = 0; i < srs.Count && i < ShadeStep; i++)
            {
                var src = srs[i].Sr;
                var go = new GameObject(ShadeName) { layer = ShadeLayer };
                go.transform.SetParent(src.transform, false);
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = src.sprite;
                sr.sharedMaterial = src.sharedMaterial;
                sr.color = src.color;
                sr.flipX = src.flipX; sr.flipY = src.flipY;
                // 分けた時に作った絵のほか (端末・転がる箱) は、絵や出し入れが変わる
                bool live = src.transform != p.Tr && !src.name.StartsWith(p.Tr.name, StringComparison.Ordinal);
                Shades.Add((p, src, sr, i, live));
            }
        }
        ShadeSort();
    }

    private static void ShadeSort()
    {
        if (ShadeOf.Count == 0) return;
        foreach (var p in ShadeOf) if (p.Tr) p.ShadeZ = p.Tr.position.z;
        ShadeOf.Sort((a, b) => a.ShadeZ != b.ShadeZ ? b.ShadeZ.CompareTo(a.ShadeZ) : a.Index.CompareTo(b.Index));
        foreach (var p in ShadeOf)
        {
            // 写しは壁や扉より手前に塗られるので、ほかの物と重なっている間だけ出す (1 つだけの時は元の絵で足りる)
            bool over = false;
            foreach (var q in ShadeOf)
            {
                if (q == p) continue;
                int far = (p.SizeU + q.SizeU) / 2;
                if (Math.Abs(p.D.Px - q.D.Px) < far && Math.Abs(p.D.Py - q.D.Py) < far) { over = true; break; }
            }
            if (over == p.ShadeOn) continue;
            p.ShadeOn = over;
            foreach (var (of, _, copy, _, _) in Shades) if (of == p && copy) copy.gameObject.SetActive(over);
        }
        bool changed = false;
        for (int i = 0; i < ShadeOf.Count; i++) if (ShadeOf[i].ShadeRank != i + 1) { ShadeOf[i].ShadeRank = i + 1; changed = true; }
        if (!changed) return;
        foreach (var (p, _, copy, at, _) in Shades) if (copy) copy.sortingOrder = p.ShadeRank * ShadeStep + at;
    }

    // 端末と転がる箱の絵の替わりを写す (0.1 秒ごと)
    private static long _shadeMs;
    private static void ShadeSync()
    {
        if (Shades.Count == 0) return;
        long ms = Environment.TickCount64;
        if (ms < _shadeMs) return;
        _shadeMs = ms + 100;
        foreach (var (_, src, copy, _, live) in Shades)
        {
            if (!live || !src || !copy) continue;
            if (copy.enabled != src.enabled) copy.enabled = src.enabled;
            var sp = src.sprite;
            if (copy.sprite != sp) copy.sprite = sp;
        }
    }

    // 触れている点の下に上の面のある家具 (番号 + 1・無ければ 0)
    private static int BaseAt(World w, Prop p, St st)
    {
        int x = st.Px + p.RestX, y = st.Py + p.RestY;
        foreach (var q in Heavies)
        {
            if (!q.Lidded || q == p) continue;
            var qs = w.S(q);
            int dx = x - qs.Px, dy = y - qs.Py;
            if (!qs.Gone && dx >= q.LidX0 && dx <= q.LidX1 && dy >= q.LidY0 && dy <= q.LidY1) return q.Index + 1;
        }
        return 0;
    }

    // 家具が (dx, dy) 動いて da (1/16 度) 回った: 上に載っている物も一緒に運ぶ
    private static void Carry(World w, Prop p, St st, int dx, int dy, int da)
    {
        if (dx == 0 && dy == 0 && da == 0) return;
        foreach (var q in Heavies)
        {
            var qs = w.S(q);
            if (qs.Base != p.Index + 1) continue;
            // 小さな角度なので、真ん中のまわりの回りは 1 次で足す (1144 = 1/16 度のラジアン × 2^20)
            long rx = qs.Px + dx - st.Px, ry = qs.Py + dy - st.Py;
            int nx = qs.Px + dx - (int)(ry * da * 1144 / (1 << 20)), ny = qs.Py + dy + (int)(rx * da * 1144 / (1 << 20));
            // 壁に当たる向きへは運ばれない (下の家具だけが動く)
            if (!Blocked(q, nx, ny)) { qs.Px = nx; qs.Py = ny; }
            else if (!Blocked(q, nx, qs.Py)) qs.Px = nx;
            else if (!Blocked(q, qs.Px, ny)) qs.Py = ny;
            qs.Ang += da; qs.Tip += da;
            qs.Moved = true;
        }
    }

    // 上の面から外れたら床 (か水面) へ落ち始める。別の家具の上へ移ったらそのまま載る
    private static void LeaveBase(World w, Prop p, St st)
    {
        int now = BaseAt(w, p, st), was = st.Base;
        if (now == was) return;
        st.Base = now;
        if (now != 0) return;
        var b = Props[was - 1];
        var bs = w.S(b);
        int rx = st.Px + p.RestX - bs.Px, h = 0;
        if (WaterSim.Running && AroundFlow(b, bs, out int d, out _, out _)) h = d;
        int face = Math.Max(0, b.LidY0 - (b.FootOy - b.FootHy)); // 前面の高さ (絵の上)
        st.Fall = (int)((long)face * Math.Max(0, b.Top - h) / Math.Max(1, b.Top));
        st.FallX = rx < b.LidX0 ? -1 : rx > b.LidX1 ? 1 : 0;
    }

    // 載っている面の上に、浮くだけの水がある
    private static bool AfloatOn(Prop p, int x, int y)
    {
        int c = _cellU * WaterSim.Sub;
        return WaterSim.Running && WaterSim.FlowCell((x + p.RestX) / c, (y + p.RestY) / c, out int h, out _, out _) && h >= FloatLight;
    }

    // 奥の縁からは落とさない (床へ落ちると家具の裏に隠れて見えなくなる)。別の家具の上へ移る時と、水面に浮いている時は通す
    private static bool BackLip(Prop p, St st, World w, int x, int y)
    {
        var b = Props[st.Base - 1];
        if (y + p.RestY - w.S(b).Py <= b.LidY1 || AfloatOn(p, x, y)) return false;
        int px = st.Px, py = st.Py;
        st.Px = x; st.Py = y;
        bool other = BaseAt(w, p, st) != 0;
        st.Px = px; st.Py = py;
        return !other;
    }

    private static void FallOne(World w, Prop p, St st)
    {
        int d = Math.Min(st.Fall, FallStep);
        st.Fall -= d;
        // 落ちてきた家具とは重なっているので、壁と床の物だけを見る
        if (Blocked(p, st.Px, st.Py - d) || OnFloorThing(w, p, st, st.Px, st.Py - d)) st.Fall = 0;
        else st.Py -= d;
        if (st.FallX != 0)
        {
            // 横の縁: 家具にも、先に落ちた箱にも重ならない所まで外へ出る。壁で出られなければ、箱の上から手前へ滑り下りる (2)
            bool crate = OnCrate(w, p, st);
            if (st.FallX == 2)
            {
                if (!crate || Blocked(p, st.Px, st.Py - FallOut)) st.FallX = 0;
                else { st.Py -= FallOut; st.Fall = Math.Max(1, st.Fall); }
            }
            else if (!crate && !InLidded(w, p, st)) st.FallX = 0;
            else if (Blocked(p, st.Px + st.FallX * FallOut, st.Py)) { st.FallX = crate ? 2 : 0; if (crate) st.Fall = Math.Max(1, st.Fall); }
            else { st.Px += st.FallX * FallOut; st.Fall = Math.Max(1, st.Fall); }
        }
        if (st.Fall > 0 || !w.Display || w.Step <= _heardThrough) return;
        Bump(p, st, w, BumpFull, false);
        WaterWaves.Dent(_org.x + st.Px / (float)Unit, _org.y + (st.Py - p.FootHy) / (float)Unit, 0.06f, 0.22f);
    }

    // 床に立っている物 (コンテナを除く) に、今より深くめり込む
    private static bool OnFloorThing(World w, Prop p, St st, int x, int y)
    {
        foreach (var q in Heavies)
        {
            if (q == p || q.Lidded) continue;
            var qs = w.S(q);
            if (qs.Base != 0) continue;
            int pen = Pen(p, q, x - qs.Px, y - qs.Py);
            if (pen > 0 && pen > Pen(p, q, st.Px - qs.Px, st.Py - qs.Py)) return true;
        }
        return false;
    }

    // 床の箱に深く重なっている
    private const int CrateLap = 160;
    private static bool OnCrate(World w, Prop p, St st)
    {
        foreach (var q in Heavies)
            if (q != p && !q.Lidded && w.S(q).Base == 0 && Pen(p, q, st.Px - w.S(q).Px, st.Py - w.S(q).Py) > CrateLap) return true;
        return false;
    }

    private static bool InLidded(World w, Prop p, St st)
    {
        foreach (var q in Heavies)
            if (q.Lidded && Pen(p, q, st.Px - w.S(q).Px, st.Py - w.S(q).Py) > 0) return true;
        return false;
    }

    // 載っている間は、下の家具の当たり判定で足りる (上の箱の絵は家具の奥の床まで被さっているので、当たりを残すと奥を歩けない)
    private static void BaseLook(Prop p)
    {
        bool off = p.D.Base != 0;
        if (off == p.ColOff || !p.Col) return;
        p.ColOff = off;
        p.Col.enabled = !off;
    }

    // 浮いている箱は水面と一緒に上がる (足元の深さが Draft を超えた分)。足元と当たり判定は床のまま
    private static bool RaiseTo(Prop p, float dt)
    {
        var st = p.D;
        int h;
        bool wet = st.Base != 0
            ? WaterSim.FlowCell((st.Px + p.RestX) / _cellU / WaterSim.Sub, (st.Py + p.RestY) / _cellU / WaterSim.Sub, out h, out _, out _)
            : AroundFlow(p, st, out h, out _, out _);
        float want = wet && WaterSim.Running ? FxMath.Max(0f, h / (float)WaterSim.Full - Draft) * FloatRise : 0f;
        float was = p.Raise, to = was + (want - was) * FxMath.Min(1f, dt * 4f);
        if (FxMath.Abs(to - want) < 0.002f) to = want;
        if (to == was) return false;
        p.Raise = to;
        return true;
    }

    private static long _raiseMs;
    private static void RaiseAll(float t)
    {
        long ms = Environment.TickCount64;
        float dt = FxMath.Min(0.1f, (ms - _raiseMs) / 1000f);
        _raiseMs = ms;
        if (Roles.RewindPlayback.Active) return;
        foreach (var p in Heavies)
            if (p.Light && p.Lift == null && p.Tr && RaiseTo(p, dt) && !p.D.Active)
            {
                p.Shifted = true;
                DrawHeavy(p, t);
                FrontFollow(p, false, Disp.Step);
            }
    }

    // 描き込まれた影とにじみは、関わる家具がどれも同じだけ動いている (並びが元のまま) 間だけ見せる
    private static void InkLook()
    {
        ShadeSort();
        foreach (var (go, of) in Inks)
        {
            if (!go) continue;
            bool same = true;
            var a = of[0];
            for (int i = 1; i < of.Length && same; i++)
            {
                var b = of[i];
                same = Math.Abs(b.D.Px - b.HomeX - a.D.Px + a.HomeX) < 12 && Math.Abs(b.D.Py - b.HomeY - a.D.Py + a.HomeY) < 12 && a.D.Ang == b.D.Ang && FxMath.Abs(a.Raise - b.Raise) < 0.012f;
            }
            if (go.activeSelf == same) continue;
            go.SetActive(same);
            // 影の絵が抜いていた所を、水面の写しの抜き型から戻す
            foreach (var q in of) MaskDirty(q);
        }
    }

    // 山の 1 つの前後 (足元の下の縁が低いほど手前)。載っている物は下の家具のすぐ手前
    private const float BaseLift = 0.0002f;
    private static float PileDepth(Prop p, float cy)
    {
        // 載っている物は、下の家具の今の足元から同じ式で出す (描く順に関わらず下の家具より手前になる)
        if (p.D.Base != 0) { var b = Props[p.D.Base - 1]; return PileDepth(b, _org.y + b.D.Py / (float)Unit) - BaseLift; }
        return p.PileZ + (cy + (p.FootOy - p.FootHy) / (float)Unit - p.PileY) / 1000f;
    }

    // 足元の箱を持たない物 (当たり判定の無い動く物・動かない家具の絵): 当たり判定があればその範囲、
    // 無ければ絵の下の帯 (幅は絵の 8 割・奥行きは幅の半分まで)。
    // 動かない家具も全員の水の升を持ち上げるので、端は 1/256 に丸めて 1/2048 ずらす (端末ごとの浮動小数の末尾の差で 1/1024 の境目の両側に割れない)
    private static void FootFromSprite(Prop p)
    {
        var col = p.Tr ? p.Tr.GetComponent<Collider2D>() : null;
        float x0, y0, x1, y1;
        if (col && !col.isTrigger)
        {
            var c = col.bounds;
            x0 = c.min.x; y0 = c.min.y; x1 = c.max.x; y1 = c.max.y;
        }
        else
        {
            var sr = p.Tr ? p.Tr.GetComponent<SpriteRenderer>() : null;
            if (!sr) return;
            var b = sr.bounds;
            float w = b.size.x * 0.8f, d = Math.Min(b.size.y, b.size.x * 0.5f);
            x0 = b.center.x - w * 0.5f; x1 = b.center.x + w * 0.5f; y0 = b.min.y; y1 = b.min.y + d;
        }
        SetFoot(p, Rect.MinMaxRect(Snap(x0), Snap(y0), Snap(x1), Snap(y1)));

        static float Snap(float v) => MathF.Round(v * 256f) / 256f + 1f / 2048f;
    }

    private static void SetFoot(Prop p, Rect r)
    {
        p.FootHx = ToU(r.width * 0.5f);
        p.FootHy = ToU(r.height * 0.5f);
        p.FootOx = ToU(r.center.x - _org.x) - p.A.Px;
        p.FootOy = ToU(r.center.y - _org.y) - p.A.Py;
    }

    // 家具の上の飾り (真ん中が家具の当たり判定の中の小さな絵) のうち、絵だけの物 (部屋の絵・本編の部品付きの物は除く)
    internal static bool IsDecor(SpriteRenderer sr)
    {
        var m = sr.sharedMaterial;
        if (m && m.shader && m.shader.name == "Unlit/MaskShader") return false;
        foreach (var c in sr.GetComponents<Component>())
        {
            string tn = c.GetIl2CppType().Name;
            if (tn != "Transform" && tn != "SpriteRenderer") return false;
        }
        return sr.transform.childCount == 0;
    }

    // 動かす時の当たり: 壁と、重い物どうし (当たりの箱のめり込みが今より深くなる動きだけ止める。
    // 1 枚の絵から分けた家具は始めから箱が重なっているので、重なり自体は許す)
    private static bool Blocked(Prop p, St st, World w, int x, int y)
    {
        if (Blocked(p, x, y)) return true;
        if (p.Kind != Kind.Heavy) return false;
        if (st.Base != 0 && BackLip(p, st, w, x, y)) return true;
        foreach (var q in Heavies)
        {
            if (q == p) continue;
            var qs = w.S(q);
            if ((st.Base != 0) != (qs.Base != 0)) continue; // 載っている物は床の物の上を通る
            int pen = Pen(p, q, x - qs.Px, y - qs.Py);
            if (pen > 0 && pen > Pen(p, q, st.Px - qs.Px, st.Py - qs.Py)) { _hitHeavy = true; return true; }
        }
        return false;
    }

    // 2 つの重い物の当たりの箱のめり込みの深さ (重ならなければ 0)
    private static int Pen(Prop p, Prop q, int dx, int dy)
    {
        int ox = p.Hx + q.Hx - Math.Abs(dx), oy = p.Hy + q.Hy - Math.Abs(dy);
        return ox > 0 && oy > 0 ? Math.Min(ox, oy) : 0;
    }

    private static bool Blocked(Prop p, int x, int y)
    {
        if (p.Kind != Kind.Heavy) return Blocked(x, y);
        for (int i = 0; i < 8; i++)
        {
            int ox = i < 3 ? -p.Hx : i < 5 ? 0 : p.Hx;
            int oy = i == 0 || i == 3 || i == 5 ? -p.Hy : i == 1 || i == 6 ? 0 : p.Hy;
            if (Blocked(x + ox, y + oy)) return true;
        }
        return false;
    }

    private static bool Blocked(int x, int y)
    {
        for (int i = 0; i < 4; i++)
        {
            int sx = x + (i == 0 ? FootR : i == 1 ? -FootR : 0), sy = y + (i == 2 ? FootR : i == 3 ? -FootR : 0);
            if (sx < 0 || sy < 0) return true;
            int cx = sx / _cellU, cy = sy / _cellU;
            if (cx >= _w || cy >= _h) return true;
            int k = cy * _w + cx;
            if (!SolidMap.OpenCell(k) || _block[k] != 0 || Decompression.DoorAt(cx, cy)) return true;
        }
        return false;
    }

    // ── 刻み ───────────────────────────────────────────────────────────

    // 1 刻み: その刻みの破壊で押してから動かす。確定側は使った破壊を列から外す
    private static void StepOnce(World w)
    {
        if (w.Display)
        {
            for (int i = 0; i < Queue.Count && Queue[i].Tick <= w.Step; i++)
                if (Queue[i].Tick == w.Step) Kick(w, Queue[i]);
        }
        else
        {
            while (Queue.Count > 0 && Queue[0].Tick <= w.Step)
            {
                Kick(w, Queue[0]);
                Queue.RemoveAt(0);
            }
        }
        if (Decompression.Pulling) Pull(w);
        else if (WaterSim.Running) Sweep(w);
        if (w.Display)
            foreach (var p in Heavies)
            {
                if (p.D.Base == 0 && !p.Lidded) continue;
                p.Ox = p.D.Px; p.Oy = p.D.Py; p.OAng = p.D.Ang; // 運ばれる分も補間に入るように、動かす前の姿を先に覚える
            }
        int links = PortalLinks.Count == 0 ? 0 : PortalLinks.OpenAt(w.Step, Links);
        for (int i = w.Act.Count - 1; i >= 0; i--)
        {
            var p = w.Act[i];
            var st = w.S(p);
            if (w.Display) { if (st.Base == 0) { p.Ox = st.Px; p.Oy = st.Py; p.OAng = st.Ang; } Trace(p, st); }
            int x0 = st.Px, y0 = st.Py, a0 = st.Ang;
            Move(p, st, w);
            if (st.Base != 0 && (st.Px != x0 || st.Py != y0)) LeaveBase(w, p, st);
            if (p.Lidded) Carry(w, p, st, st.Px - x0, st.Py - y0, st.Ang - a0);
            if (links > 0) Portal(p, st, w, links);
            if (w.Display) Trace(p, st);
            bool done = st.Vx == 0 && st.Vy == 0 && st.Spin == 0 && st.Ang == st.Tip && st.Fall == 0;
            // 前後の z は部屋の絵を全部見るので 4 刻みに 1 回と止まった時だけ (見た目だけ)
            if (w.Display && p.Kind != Kind.Heavy && (done || (w.Step & 3) == 0)) p.Z = SortZ(_org.x + st.Px / (float)Unit, _org.y + st.Py / (float)Unit);
            if (!done)
            {
                if (w.Display) FrontFollow(p, st.Spin != 0, w.Step);
                continue;
            }
            st.Active = false;
            st.Rattle = false;
            w.Act.RemoveAt(i);
            if (w.Display) ShowStopped(p, st);
        }
    }

    // 見せる用で止まった物を止まった所に描き、型抜きと焼いた絵を作り直す
    private static void ShowStopped(Prop p, St st)
    {
        p.Ox = st.Px; p.Oy = st.Py; p.OAng = st.Ang; Draw(p, 1f);
        FrontSettled(p);
        if (p.Lidded)
            foreach (var q in Heavies) if (q.D.Base == p.Index + 1 && !q.D.Active && q.D.Moved) ShowStopped(q, q.D);
        if (p.Kind == Kind.Heavy)
        {
            // 水の型抜きと、影の中の焼いた絵 (元の場所と止まった所) を作り直す (自分の絵を持つ家具は水の型抜きに入らないが同じ扱い)。
            // 型抜きは当たり判定を引くので、動かした Transform が物理に写ってから (FurnitureSettleMs 後)
            var b0 = p.Bounds0;
            var now = FxMath.V2(_org.x + st.Px / (float)Unit, _org.y + st.Py / (float)Unit);
            float r = Math.Max(b0.width, b0.height) * 0.5f + FurnitureLift.Pad;
            Settled.Add((b0.center, now, r, Environment.TickCount64 + FurnitureSettleMs));
            ShadowPatch.NoteMoved(p.Tr);
            ShadowPatch.MarkDirtyLater(b0.center, r);
            ShadowPatch.MarkDirtyLater(now, r);
        }
        else Rebake(p);
    }

    // 見せる用を確定の状態から今の刻みまで計算し直す (破壊の結果が届いた時)
    private static void Resync(int now)
    {
        Shown.Clear();
        Shown.AddRange(Disp.Act);
        Shown.AddRange(Disp.Wob);
        Disp.Act.Clear();
        Disp.Wob.Clear();
        Disp.Step = Auth.Step;
        foreach (var p in Props)
        {
            p.D.CopyFrom(p.A);
            p.Ox = p.A.Px; p.Oy = p.A.Py; p.OAng = p.A.Ang;
            if (p.D.WobStart != int.MinValue) Disp.Wob.Add(p);
        }
        Disp.Act.AddRange(Auth.Act);
        int n = 0;
        while (Disp.Step < now && n < Delay + MaxStepsPerFrame)
        {
            StepOnce(Disp);
            Disp.Step++;
            n++;
        }
        // 先回りで動かしていたが計算し直したら動いていない物は、今の状態の所へ置き直す
        foreach (var p in Shown)
            if (!Disp.Act.Contains(p) && !Disp.Wob.Contains(p)) { Draw(p, 1f); if (p.Kind != Kind.Heavy) Rebake(p); }
    }

    private static uint Next(St s)
    {
        uint x = s.Rng;
        x ^= x << 13; x ^= x >> 17; x ^= x << 5;
        s.Rng = x;
        return x;
    }

    // 押し: 扇形の中の物を向きへ押す (起点に近いほど強い)。倒れ方・回り方は Kick と同じ規則
    private static void PushOne(World w, Prop p, St st, int i, long dx, long dy, in Pending e)
    {
        long along = (dx * e.Dx + dy * e.Dy) / 256, across = Math.Abs(dx * e.Dy - dy * e.Dx) / 256;
        if (along < -p.Rad || along >= e.Reach + p.Rad) return;
        if (across > PushBase + Math.Max(0, along) * PushSpread / 256 + p.Rad) return;
        int f = 256 - (int)(Math.Max(0, along - p.Rad) * 256 / Math.Max(1, e.Reach));
        f = f * e.Force / 256;
        if (f <= 0) return;
        // 向き = 押す向き 3/4 + 起点から外へ 1/4 (扇の端の物は少し外へ逸れる)
        long d = (long)Math.Sqrt(dx * dx + dy * dy);
        int ux = e.Dx * 3, uy = e.Dy * 3;
        if (d >= 16) { ux += (int)(dx * 256 / d); uy += (int)(dy * 256 / d); }
        ux /= 4; uy /= 4;
        int ul = (int)Math.Sqrt((long)ux * ux + (long)uy * uy);
        if (ul == 0) { ux = e.Dx; uy = e.Dy; ul = 256; }
        st.Rng = 0x9E3779B9u ^ (uint)e.Seed * 2654435761u ^ (uint)i * 40503u;
        Next(st);
        Shove(w, p, st, f, ux, uy, ul, Speed0 * f / 256);
    }

    private static void Kick(World w, in Pending e)
    {
        for (int i = 0; i < Props.Count; i++)
        {
            var p = Props[i];
            var st = w.S(p);
            if (st.Gone) continue;
            long dx = st.Px - e.Cx, dy = st.Py - e.Cy;
            if (e.Push) { PushOne(w, p, st, i, dx, dy, e); continue; }
            long d2 = dx * dx + dy * dy;
            long lim = (long)e.Reach + p.Rad;
            if (d2 >= lim * lim) continue;
            int d = (int)Math.Sqrt(d2);
            int f = 256 - Math.Max(0, d - p.Rad) * 256 / Math.Max(1, e.Reach); // 強さ 0〜256 (近いほど強い・大きな家具は縁までの距離)
            st.Rng = 0x9E3779B9u ^ (uint)e.Seed * 2654435761u ^ (uint)i * 40503u;
            Next(st);
            // 向き (長さ 256): 爆発 = 爆心から外へ・打撃 = 振った向きと当たった点から外へを半々
            int ux, uy;
            if (d < 16) { int a = (int)(Next(st) % 8u); ux = DirX[a]; uy = DirY[a]; }
            else { ux = (int)(dx * 256 / d); uy = (int)(dy * 256 / d); }
            if (!e.Blast && (e.Dx != 0 || e.Dy != 0)) { ux = (ux + e.Dx) / 2; uy = (uy + e.Dy) / 2; }
            int ul = (int)Math.Sqrt((long)ux * ux + (long)uy * uy);
            if (ul == 0) { ux = 256; uy = 0; ul = 256; }
            int sp = (e.Blast ? Speed0 : StrikeSpeed) * f / 256;
            Shove(w, p, st, f, ux, uy, ul, sp);
        }
    }

    // 強さ f (0..256)・向き (ux, uy) (長さ ul)・初速 sp で物を押す。物の種類ごとに揺れる/倒れる/ずれる/回る
    private static void Shove(World w, Prop p, St st, int f, int ux, int uy, int ul, int sp)
    {
        if (!w.Display) Kicks++;
        if (p.Kind == Kind.Fixed || (p.Kind == Kind.Medium && f < TipAt))
        {
            Wobble(w, p, st, f, ux);
            return;
        }
        if (p.Kind == Kind.Heavy)
        {
            // 部屋の絵から持ち上げた家具は重い: 少しだけずれて少しねじれる (倒れない)
            sp = sp * HeavySlide / 256;
            int tw = (int)(Next(st) % (uint)(HeavyTwist + 1)) * f / 256;
            st.Tip += (Next(st) & 1) != 0 ? tw : -tw;
        }
        else if (p.Kind == Kind.Medium && p.Tall)
        {
            // 縦長の物 (椅子・ろうそく・樽) は押された向きへ足元を軸に倒れる
            sp = sp * SlideMedium / 256;
            if (st.Tip == 0) st.Tip = ux > 32 ? -1440 : ux < -32 ? 1440 : (Next(st) & 1) != 0 ? 1440 : -1440;
        }
        else if (p.Kind == Kind.Medium)
        {
            // 横長の物 (長椅子・台・箱) は倒さずに押してずらし、少しねじれる
            sp = sp * SlideWide / 256;
            int tw = (TwistMin + (int)(Next(st) % (uint)(TwistMax - TwistMin + 1))) * f / 256;
            st.Tip += (Next(st) & 1) != 0 ? tw : -tw;
        }
        else
        {
            int spin = SpinMin + (int)(Next(st) % (uint)(SpinMax - SpinMin + 1));
            spin = spin * f / 256;
            st.Spin = (Next(st) & 1) != 0 ? spin : -spin;
            st.Tip = int.MinValue; // 小物は回ったまま止まる
        }
        st.Vx += ux * sp / ul;
        st.Vy += uy * sp / ul;
        if (!st.Active)
        {
            if (w.Act.Count >= MaxActive) { Wobble(w, p, st, f, ux); return; }
            st.Active = true;
            w.Act.Add(p);
        }
        st.Moved = true;
    }

    private static readonly int[] DirX = { 256, 181, 0, -181, -256, -181, 0, 181 };
    private static readonly int[] DirY = { 0, 181, 256, 181, 0, -181, -256, -181 };

    // 中の詰まった家具の足元の水の升の床を天板まで上げる (WaterSim の刻みの始めに、同じ刻みの確定した姿で)。
    // 動いた家具だけ前の刻印と今の刻印の範囲を 0 に戻し、その範囲に掛かる家具を全部塗り直す (重なった箱の山は高い方)
    private static readonly List<Prop> Solids = new();
    private static readonly List<(int X0, int Y0, int X1, int Y1)> TopDirty = new();
    internal static void StampTops()
    {
        if (!_ready || Solids.Count == 0) return;
        int cw = _cellU * WaterSim.Sub;
        TopDirty.Clear();
        foreach (var p in Solids)
        {
            Foot(p, cw, out int x0, out int y0, out int x1, out int y1, out int top);
            if (x0 == p.Sx0 && y0 == p.Sy0 && x1 == p.Sx1 && y1 == p.Sy1 && top == p.STop) continue;
            if (p.Sx1 >= p.Sx0 && p.Sy1 >= p.Sy0) TopDirty.Add((p.Sx0, p.Sy0, p.Sx1, p.Sy1));
            p.Sx0 = x0; p.Sy0 = y0; p.Sx1 = x1; p.Sy1 = y1; p.STop = top;
            if (x1 >= x0 && y1 >= y0) TopDirty.Add((x0, y0, x1, y1));
        }
        if (TopDirty.Count == 0) return;
        foreach (var r in TopDirty) WaterSim.SetTops(r.X0, r.Y0, r.X1, r.Y1, 0);
        foreach (var r in TopDirty)
            foreach (var q in Solids)
            {
                if (q.STop <= 0 || q.Sx1 < r.X0 || q.Sx0 > r.X1 || q.Sy1 < r.Y0 || q.Sy0 > r.Y1) continue;
                WaterSim.RaiseTops(Math.Max(q.Sx0, r.X0), Math.Max(q.Sy0, r.Y0), Math.Min(q.Sx1, r.X1), Math.Min(q.Sy1, r.Y1), q.STop);
            }
    }

    internal static void ForgetTops()
    {
        foreach (var p in Solids) { p.Sx0 = p.Sy0 = 0; p.Sx1 = p.Sy1 = -1; p.STop = 0; }
    }

    // 今の足元の箱に真ん中が入る水の升と天板
    private static void Foot(Prop p, int cw, out int x0, out int y0, out int x1, out int y1, out int top)
    {
        x0 = y0 = 0; x1 = y1 = -1;
        top = 0;
        if (p.A.Base != 0 || !FootBox(p, p.A, out int cx, out int cy, out int hx, out int hy, out top)) return;
        int half = cw / 2;
        x0 = CeilDiv(cx - hx - half, cw); x1 = FloorDiv(cx + hx - half, cw);
        y0 = CeilDiv(cy - hy - half, cw); y1 = FloorDiv(cy + hy - half, cw);
    }

    // 姿 a の足元の箱 (真ん中と半幅・1/1024) と天板。倒れた物は 90° 単位に丸めて箱を回し、天板は横倒しの厚み (短い辺) まで下げる
    private static bool FootBox(Prop p, St a, out int cx, out int cy, out int hx, out int hy, out int top)
    {
        cx = cy = hx = hy = top = 0;
        if (a.Gone) return false;
        int ox = p.FootOx, oy = p.FootOy;
        hx = p.FootHx; hy = p.FootHy;
        top = p.Top;
        int q = (FloorDiv(a.Ang + 45 * 16, 90 * 16) % 4 + 4) % 4;
        for (int i = 0; i < q; i++) { int t = ox; ox = -oy; oy = t; }
        if ((q & 1) != 0)
        {
            (hx, hy) = (hy, hx);
            top = Math.Min(top, 2 * Math.Min(hx, hy) * WaterSim.Full / Unit);
        }
        cx = a.Px + ox; cy = a.Py + oy;
        return true;
    }

    private static int FloorDiv(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);
    private static int CeilDiv(int a, int b) => -FloorDiv(-a, b);

    // 水が動き始めた時 (WaterSim から): 物の確定も同じ刻みから回す。水の最初の出来事の刻み以前から回っていれば、
    // 全員が同じ刻みの水を読んで同じ所へ流れる
    internal static void WakeForWater(int tick)
    {
        if (_running || _failed || !Ensure()) return;
        _running = true;
        Auth.Step = Disp.Step = Math.Min(tick, GameClock.Now - Delay);
    }

    // 水に流す (確定は TerrainStep が水と揃えて進めるので、全員が同じ刻みの水を読む)
    private static void Sweep(World w)
    {
        if (!w.Display) _swept = false;
        for (int i = 0; i < Props.Count; i++)
        {
            var p = Props[i];
            if (p.Kind == Kind.Fixed) continue;
            bool heavy = p.Kind == Kind.Heavy;
            var st = w.S(p);
            st.Pulled = false;
            if (heavy) st.Rattle = false;
            if (st.Gone || st.Stuck) continue;
            int sx = st.Px / _cellU, sy = st.Py / _cellU;
            // 机・ベッドや岩の上に載っている物は水が下を通るので流さない
            if ((p.Perch || p.Planted) && Math.Abs(st.Px - p.A0x) + Math.Abs(st.Py - p.A0y) < PerchMove) continue;
            if (!heavy && (WaterSim.UnderProp(sx / WaterSim.Sub, sy / WaterSim.Sub) || OnFurniture(w, st))) continue;
            int h, fx, fy;
            bool light = p.Light;
            if (st.Base != 0 ? !WaterSim.FlowCell((st.Px + p.RestX) / _cellU / WaterSim.Sub, (st.Py + p.RestY) / _cellU / WaterSim.Sub, out h, out fx, out fy) : heavy ? !AroundFlow(p, st, out h, out fx, out fy) : !WaterSim.FlowCell(sx / WaterSim.Sub, sy / WaterSim.Sub, out h, out fx, out fy)) continue;
            bool small = p.Kind == Kind.Small;
            if (h < (light ? FloatLight : heavy ? FloatHeavy : small ? FloatSmall : FloatMedium)) continue;
            int mul = light ? SweepLight : heavy ? SweepHeavy : small ? SweepSmall : SweepMedium;
            int tx = fx * mul / 256, ty = fy * mul / 256;
            if (heavy && ((!light && Math.Abs(tx) + Math.Abs(ty) < HeavySweepStart) || NearDoor(p, st))) continue;
            if (Math.Abs(tx) + Math.Abs(ty) < SweepStill) continue;
            if (!st.Active)
            {
                if (Math.Abs(tx) + Math.Abs(ty) < (heavy && !light ? HeavySweepStart : PullStart) || w.Act.Count >= MaxActive) continue;
                st.Active = true;
                w.Act.Add(p);
                if (light)
                {
                    if (st.Rng == 0) st.Rng = 0x9E3779B9u ^ (uint)i * 40503u;
                    int tw = (int)(Next(st) % (uint)(DriftTwist * 2 + 1)) - DriftTwist;
                    st.Tip = Math.Clamp(st.Tip + tw, -HeavyTwist, HeavyTwist);
                }
            }
            if (st.Rng == 0) st.Rng = 0x9E3779B9u ^ (uint)i * 40503u;
            st.Vx += (tx - st.Vx) / SweepEase;
            st.Vy += (ty - st.Vy) / SweepEase;
            if (small && st.Spin == 0 && Math.Abs(tx) + Math.Abs(ty) >= PullStart)
            {
                int spin = SpinMin / 4 + (int)(Next(st) % (uint)(SpinMin / 4 + 1));
                st.Spin = (Next(st) & 1) != 0 ? spin : -spin;
                st.Tip = int.MinValue;
            }
            st.Pulled = true;
            st.Moved = true;
            if (heavy) st.Rattle = true;
            if (!w.Display) { _swept = true; Swept++; }
        }
    }

    private static bool NearDoor(Prop p, St st)
    {
        int c = _cellU * WaterSim.Sub;
        return WaterSim.DoorInBox((st.Px - p.Hx) / c - HeavyDoorGap, (st.Py - p.Hy) / c - HeavyDoorGap,
                                  (st.Px + p.Hx) / c + HeavyDoorGap, (st.Py + p.Hy) / c + HeavyDoorGap);
    }

    // 重い物の下には水が入らないので、当たりの箱の 4 辺のすぐ外で測る (深さは一番深い所・流れは濡れた所の平均)
    private static bool AroundFlow(Prop p, St st, out int h, out int fx, out int fy)
    {
        h = fx = fy = 0;
        int n = 0, gap = _cellU * WaterSim.Sub;
        for (int k = 0; k < 4; k++)
        {
            int x = st.Px + (k == 0 ? p.Hx + gap : k == 1 ? -p.Hx - gap : 0);
            int y = st.Py + (k == 2 ? p.Hy + gap : k == 3 ? -p.Hy - gap : 0);
            if (x < 0 || y < 0) continue;
            if (!WaterSim.FlowCell(x / gap, y / gap, out int ch, out int cx, out int cy) || ch <= 0) continue;
            if (ch > h) h = ch;
            fx += cx; fy += cy; n++;
        }
        if (n == 0) return false;
        fx /= n; fy /= n;
        return true;
    }

    // 重い物 (家具) の壁の当たりの箱の中に足元がある
    private static bool OnFurniture(World w, St st)
    {
        for (int i = 0; i < Heavies.Count; i++)
        {
            var h = Heavies[i];
            var hs = w.S(h);
            if (hs.Gone) continue;
            if (Math.Abs(st.Px - hs.Px) <= h.Hx && Math.Abs(st.Py - hs.Py) <= h.Hy) return true;
        }
        return false;
    }

    // 流れに引く (Decompression の確定の刻みと揃っている時だけ全員で同じ)
    private static void Pull(World w)
    {
        for (int i = 0; i < Props.Count; i++)
        {
            var p = Props[i];
            if (p.Kind == Kind.Fixed) continue;
            var st = w.S(p);
            st.Pulled = false;
            st.Rattle = false;
            if (st.Gone || st.Stuck) continue;
            int sx = st.Px / _cellU, sy = st.Py / _cellU;
            if (!Decompression.FlowAt(sx, sy, out int dist, out int press, out int fx, out int fy)) continue;
            bool heavy = p.Kind == Kind.Heavy;
            if (heavy ? dist > HeavyReach * Decompression.UnitDist : press < PullMinPress) continue;
            // 口に着いた: 重い物は真ん中から縁までの分だけ手前で着く
            int reach = heavy ? (Math.Min(p.Hx, p.Hy) * Decompression.UnitDist + Unit / 2) / Unit : 0;
            if (dist <= reach && !ShortOfMouth(p, st, sx, sy)) { Arrive(w, p, st, sx, sy); continue; }
            int sp = (int)((long)Flow * Decompression.Strength1024(dist) / 1024 * press / Decompression.Full);
            sp = sp * (heavy ? PullHeavy : p.Kind == Kind.Medium ? PullMedium : PullSmall) / 256;
            if (sp <= 0 || (!st.Active && sp < PullStart)) continue;
            int fl = (int)Math.Sqrt((long)fx * fx + (long)fy * fy);
            if (fl == 0) continue;
            if (!st.Active)
            {
                if (w.Act.Count >= MaxActive) continue;
                st.Active = true;
                w.Act.Add(p);
            }
            if (st.Rng == 0) st.Rng = 0x9E3779B9u ^ (uint)i * 40503u;
            st.Vx += (fx * sp / fl - st.Vx) / PullEase;
            st.Vy += (fy * sp / fl - st.Vy) / PullEase;
            if (p.Kind == Kind.Small && st.Spin == 0)
            {
                int spin = SpinMin / 2 + (int)(Next(st) % (uint)(SpinMin / 2 + 1));
                st.Spin = (Next(st) & 1) != 0 ? spin : -spin;
                st.Tip = int.MinValue;
            }
            st.Pulled = true;
            st.Rattle = true;
            st.Moved = true;
        }
    }

    // 口より大きい物が、まだ口を覆えていない (口の線に触れて幅の大半を覆うまでは着いたことにせず、引かれ続けて壁に沿って口へ寄る)
    private static bool ShortOfMouth(Prop p, St st, int sx, int sy)
    {
        int b = Decompression.MouthOf(sx, sy, out int w256);
        if (b < 0 || (long)p.SizeU * 256 <= (long)w256 * Unit) return false;
        int hx = p.Kind == Kind.Heavy ? p.Hx : p.SizeU / 2, hy = p.Kind == Kind.Heavy ? p.Hy : p.SizeU / 2;
        return !Decompression.Covers(b, _org.x + st.Px / (float)Unit, _org.y + st.Py / (float)Unit, hx / (float)Unit, hy / (float)Unit);
    }

    // ── ポータル ──
    // 足元がポータルの輪に入った物は、相手のポータルの同じ所へ出て同じ速さで進み続ける。楕円の幅に収まる物だけ (家具は通らない)。
    // 出た輪の外へ出るまでは次を通らない。行き先が埋まっていれば通らない
    private const int PortalReach = 460;          // 輪の半径 (1/1024 単位 ≈ 0.45)
    private const int PortalFit = 900;            // これより大きい物は通らない (楕円の幅 0.9)
    private static readonly PortalLinks.Link[] Links = new PortalLinks.Link[256]; // 持ち主 (人の番号) ごとに 1 つ
    private static int _portalFxThrough = int.MinValue;
    internal static int PortalPasses;

    private static void Portal(Prop p, St st, World w, int links)
    {
        if (p.Kind == Kind.Heavy || p.Solid || p.SizeU > PortalFit || st.Gone || st.Stuck) return;
        int ox = PortalLinks.Q(_org.x), oy = PortalLinks.Q(_org.y);
        long wx = (long)st.Px + ox, wy = (long)st.Py + oy;
        int inside = 0, fromX = 0, fromY = 0, toX = 0, toY = 0, toId = 0;
        for (int i = 0; i < links && inside == 0; i++)
        {
            var l = Links[i];
            if (In(wx, wy, l.Ax, l.Ay)) { inside = l.Owner * 2 + 1; fromX = l.Ax; fromY = l.Ay; toX = l.Bx; toY = l.By; toId = l.Owner * 2 + 2; }
            else if (In(wx, wy, l.Bx, l.By)) { inside = l.Owner * 2 + 2; fromX = l.Bx; fromY = l.By; toX = l.Ax; toY = l.Ay; toId = l.Owner * 2 + 1; }
        }
        if (st.PortalIn != 0)
        {
            if (inside != st.PortalIn) st.PortalIn = 0;
            return;
        }
        if (inside == 0) return;
        int nx = (int)(st.Px + (toX - fromX)), ny = (int)(st.Py + (toY - fromY));
        if (Blocked(p, st, w, nx, ny)) return;
        if (w.Display)
        {
            // ここまでの道の焼いた絵を作り直す (地図をまたぐ大きな四角にしない)。計算し直しで同じ刻みを通る時は道を切るだけ
            if (w.Step > p.PortalStep) { p.PortalStep = w.Step; Rebake(p); }
            else p.Path = false;
            if (w.Step > _portalFxThrough)
            {
                _portalFxThrough = w.Step;
                Roles.PortalArt.Pass(fromX / (float)PortalLinks.Unit, fromY / (float)PortalLinks.Unit);
                Roles.PortalArt.Pass(toX / (float)PortalLinks.Unit, toY / (float)PortalLinks.Unit);
            }
        }
        else PortalPasses++;
        st.Px = nx; st.Py = ny;
        st.PortalIn = toId;
        if (w.Display)
        {
            p.Ox = nx; p.Oy = ny; // 補間で画面を横切らない
            p.Z = SortZ(_org.x + nx / (float)Unit, _org.y + ny / (float)Unit);
        }

        static bool In(long x, long y, int cx, int cy)
        {
            long dx = x - cx, dy = y - cy;
            return dx * dx + dy * dy <= (long)PortalReach * PortalReach;
        }
    }

    // 口に着いた物: 口より小さい物は宇宙へ消え、大きい物は止まって口をふさぐ (重い物で口より小さい物は止まるだけ)
    // ポータルの組が届いた: 見せる用は先回りしているので、届いた組を入れて計算し直す。確定がもう過ぎた刻みなら遅れとして数える
    internal static void OnPortalLinks(int tick)
    {
        _resync = true;
        if (tick < Auth.Step) LateLinks++;
    }

    internal static int LateLinks;

    private static void Arrive(World w, Prop p, St st, int sx, int sy)
    {
        int b = Decompression.MouthOf(sx, sy, out int w256);
        if (b < 0) return;
        st.Vx = 0; st.Vy = 0; st.Spin = 0;
        st.Base = 0; st.Fall = 0; st.FallX = 0; // 口に着いた物は載っていない
        if (p.Kind == Kind.Small) st.Tip = st.Ang;
        if ((long)p.SizeU * 256 > (long)w256 * Unit)
        {
            st.Stuck = true;
            if (!w.Display) { Plugs++; Decompression.SealByProp(b); }
        }
        else if (p.Kind == Kind.Heavy) st.Stuck = true;
        else
        {
            st.Gone = true;
            if (!w.Display) Lost++;
        }
        st.Moved = true;
    }

    private static void Wobble(World w, Prop p, St st, int f, int ux)
    {
        if (p.Solid && !p.Sway) return; // 当たり判定ごと回ると歩ける所が揺れる
        st.WobStart = w.Step;
        int amp = WobbleMax * f / 256;
        st.WobAmp = ux >= 0 ? -amp : amp;
        if (w.Display && !w.Wob.Contains(p)) w.Wob.Add(p);
    }

    private static void Move(Prop p, St st, World w)
    {
        if (st.Vx != 0 || st.Vy != 0)
        {
            int n = Math.Max(Math.Abs(st.Vx), Math.Abs(st.Vy)) / (_cellU / 2) + 1;
            int sx = st.Vx / n, sy = st.Vy / n;
            for (int s = 0; s < n; s++)
            {
                int nx = st.Px + sx, ny = st.Py + sy;
                _hitHeavy = false;
                if (!Blocked(p, st, w, nx, ny)) { st.Px = nx; st.Py = ny; continue; }
                bool clash = _hitHeavy;
                if (sx != 0 && !Blocked(p, st, w, nx, st.Py)) { if (w.Display) Bump(p, st, w, Math.Abs(st.Vy), clash); st.Px = nx; st.Vy = -st.Vy * Bounce / 5; sy = -sy * Bounce / 5; st.Spin = -st.Spin; continue; }
                if (sy != 0 && !Blocked(p, st, w, st.Px, ny)) { if (w.Display) Bump(p, st, w, Math.Abs(st.Vx), clash); st.Py = ny; st.Vx = -st.Vx * Bounce / 5; sx = -sx * Bounce / 5; st.Spin = -st.Spin; continue; }
                if (w.Display) Bump(p, st, w, Math.Max(Math.Abs(st.Vx), Math.Abs(st.Vy)), clash);
                st.Vx = -st.Vx * Bounce / 5; st.Vy = -st.Vy * Bounce / 5; st.Spin = -st.Spin;
                break;
            }
            long v2 = (long)st.Vx * st.Vx + (long)st.Vy * st.Vy;
            int sp = (int)Math.Sqrt(v2);
            int fr = st.Pulled ? 0 : p.Kind == Kind.Heavy ? HeavyFriction : Friction;
            if (fr == 0) { }
            else if (sp <= fr) { st.Vx = 0; st.Vy = 0; st.Spin = 0; }
            else
            {
                int ns = sp - fr;
                st.Vx = st.Vx * ns / sp; st.Vy = st.Vy * ns / sp;
                st.Spin = st.Spin * ns / sp;
            }
        }
        else st.Spin = 0;
        if (p.Kind == Kind.Small)
        {
            st.Ang += st.Spin;
            if (st.Spin == 0) st.Tip = st.Ang;
        }
        else if (st.Ang != st.Tip)
        {
            int d = st.Tip - st.Ang;
            int turn = p.Light && (st.Pulled || Math.Abs(st.Vx) + Math.Abs(st.Vy) < BumpMin) ? 6 : TipSpeed; // 浮いている物はゆっくり回る (約 11 度/秒)
            st.Ang += Math.Abs(d) <= turn ? d : Math.Sign(d) * turn;
        }
        if (st.Fall > 0) FallOne(w, p, st);
        st.Pulled = false; // 次の刻みも引かれるなら Pull がまた立てる (流れが止まったら摩擦が戻る)
    }

    // 見せる用で壁・別の家具に当たった音 (speed = 当たった面へ向かう速さ)。clip の番号と高さは刻みと物の番号で決め、St の乱数は使わない (確定とずれる)
    private static void Bump(Prop p, St st, World w, int speed, bool clash)
    {
        if (speed < BumpMin || w.Step <= _heardThrough || w.Step - p.BumpStep < BumpGap || _bumpsThisFrame >= BumpPerFrame) return;
        p.BumpStep = w.Step;
        _bumpsThisFrame++;
        int pick = (p.Index + w.Step) & 0xffff;
        float k = 0.35f + 0.65f * Math.Min(1f, (speed - BumpMin) / (float)(BumpFull - BumpMin));
        string clip;
        float vol, pitch = 0.94f + (pick % 5) * 0.03f;
        if (p.Kind == Kind.Small) { clip = SmallBumps[pick % SmallBumps.Length]; vol = 0.5f; }
        else if (p.Kind == Kind.Medium) { clip = HeavyBumps[pick % HeavyBumps.Length]; vol = 0.5f; pitch += 0.18f; }
        else if (clash) { clip = ClashBumps[pick % ClashBumps.Length]; vol = 0.9f; }
        else { clip = HeavyBumps[pick % HeavyBumps.Length]; vol = 0.85f; }
        float x = _org.x + st.Px / (float)Unit, y = _org.y + st.Py / (float)Unit;
        BreakNoise.PlayAt(clip, x, y, 18f, 8f, vol * k, pitch);
        Bumps++;
        _lastBump = (clip, p, speed, vol * k, pitch, x, y);
    }

    private static readonly string[] SmallBumps = { "noise_bump_small_1", "noise_bump_small_2", "noise_bump_small_3" };
    private static readonly string[] HeavyBumps = { "noise_bump_heavy_1", "noise_bump_heavy_2" };
    private static readonly string[] ClashBumps = { "noise_bump_clash_1", "noise_bump_clash_2" };

    // 見せる用の足元が通った所を覚える (影の中の焼いた絵は、焼いた時の姿のまま物を写している)
    private static void Trace(Prop p, St st)
    {
        if (p.Kind == Kind.Heavy) return;
        if (!p.Path) { p.Path = true; p.Lx0 = p.Lx1 = st.Px; p.Ly0 = p.Ly1 = st.Py; return; }
        if (st.Px < p.Lx0) p.Lx0 = st.Px; else if (st.Px > p.Lx1) p.Lx1 = st.Px;
        if (st.Py < p.Ly0) p.Ly0 = st.Py; else if (st.Py > p.Ly1) p.Ly1 = st.Py;
    }

    // 止まった小物の、動き始めから今までに通った所の焼いた絵を作り直す (元の位置や途中の姿が影の中に残らないように)。
    // 足元から絵の端までは長い辺より短いので、それだけ広げる
    private static void Rebake(Prop p)
    {
        Trace(p, p.D);
        float r = p.SizeU / (float)Unit + 0.1f;
        ShadowPatch.MarkBaked(_org.x + p.Lx0 / (float)Unit - r, _org.y + p.Ly0 / (float)Unit - r,
            _org.x + p.Lx1 / (float)Unit + r, _org.y + p.Ly1 / (float)Unit + r);
        p.Path = false;
    }

    // ── 絵 ─────────────────────────────────────────────────────────────

    // t = 1 刻み前 (0) から今 (1) の間
    private static void Draw(Prop p, float t)
    {
        if (p.Kind == Kind.Heavy) { DrawHeavy(p, t); return; }
        if (!p.Tr) return;
        if (p.ShadeRank != 0) _inkDirty = true;
        var st = p.D;
        if (st.Gone != p.Hidden)
        {
            p.Hidden = st.Gone;
            p.Tr.gameObject.SetActive(!st.Gone);
        }
        if (st.Gone) return;
        float x = p.Ox + (st.Px - p.Ox) * t, y = p.Oy + (st.Py - p.Oy) * t;
        float ang = (p.OAng + (st.Ang - p.OAng) * t) / 16f;
        if (st.WobStart != int.MinValue)
        {
            float w = (Disp.Step - st.WobStart - 1 + t) / WobbleSteps;
            if (w < 1f) ang += st.WobAmp / 16f * (1f - w) * (1f - w) * FxMath.Sin(w * 3f * 2f * FxMath.PI);
        }
        float fx = _org.x + x / Unit, fy = _org.y + y / Unit;
        float qx = fx + (p.Pivot0.x - p.F0.x), qy = fy + (p.Pivot0.y - p.F0.y);
        var o = FxMath.RotateZ(ang, p.T0.x - p.Pivot0.x, p.T0.y - p.Pivot0.y);
        p.Tr.position = FxMath.V3(qx + o.x, qy + o.y, p.Z);
        p.Tr.rotation = FxMath.RotZ(p.Rot0 + MapFlip.Turn(ang));
        PushWater(p, fx, fy, FxMath.Clamp(p.SizeU * (0.4f / Unit), 0.06f, 0.2f));
    }

    // 動いた物は、動いた分だけ水面を押して波を立てる (絵だけ)。小さい物ほど弱い
    private static void PushWater(Prop p, float x, float y, float r)
    {
        if (!WaterSim.Running) { p.WaveX = float.NaN; return; }
        if (!float.IsNaN(p.WaveX))
        {
            float dx = x - p.WaveX, dy = y - p.WaveY;
            if (dx * dx + dy * dy < 1e-5f) return; // 少しずつ動く物は、たまってから押す
            WaterWaves.Shove(p.WaveX, p.WaveY, x, y, r, FxMath.Min(1f, r * 5f));
        }
        p.WaveX = x; p.WaveY = y;
    }

    // 部屋の絵から持ち上げた家具: 初めて動く時に切り抜き、絵と当たり判定を一緒に動かす
    private static void DrawHeavy(Prop p, float t)
    {
        var st = p.D;
        if (p.Piled) BaseLook(p);
        if (p.ShadeRank != 0) _inkDirty = true;
        if (!st.Moved && !(p.Shifted && p.Lift == null)) return;
        p.Shifted = st.Moved;
        if (p.Lift != null && !FurnitureLift.Ensure(p.Lift)) return;
        float x = p.Ox + (st.Px - p.Ox) * t, y = p.Oy + (st.Py - p.Oy) * t;
        float ang = (p.OAng + (st.Ang - p.OAng) * t) / 16f;
        float cx = _org.x + x / Unit, cy = _org.y + y / Unit;
        PushWater(p, cx, cy, FxMath.Clamp((p.Hx + p.Hy) * (0.5f / Unit), 0.15f, 0.45f));
        if (st.Rattle && p.Light && !Decompression.Pulling)
        {
            // 浮いている箱はゆっくり上下に揺れて傾く (見た目だけ)
            float tt = (Environment.TickCount64 & 0xFFFFF) / 1000f + p.Index * 1.7f;
            cy += FxMath.Sin(tt * 2.6f) * BobMove;
            ang += FxMath.Sin(tt * 1.9f + 1.1f) * BobTurn;
        }
        else if (st.Rattle)
        {
            // 流れに引かれている家具はガタガタ震える (見た目だけ・確定の位置は変えない)
            float tt = (Environment.TickCount64 & 0xFFFFF) / 1000f + p.Pivot0.x;
            cx += FxMath.Sin(tt * 61f) * RattleMove;
            cy += FxMath.Sin(tt * 53f + 1.3f) * RattleMove;
            ang += FxMath.Sin(tt * 47f + 0.7f) * RattleTurn;
        }
        if (p.Lift != null) FurnitureLift.Place(p.Lift, p.Pivot0, cx, cy, ang);
        else if (p.Tr)
        {
            // 自分の絵を持つ家具: 当たり判定の範囲の真ん中を軸に絵を回して動かす (当たり判定も一緒に動く)
            var o = FxMath.RotateZ(ang, p.T0.x - p.Pivot0.x, p.T0.y - p.Pivot0.y);
            p.Tr.position = FxMath.V3(cx + o.x, cy + o.y + p.Raise, p.Piled ? PileDepth(p, cy) : p.Z);
            p.Tr.rotation = FxMath.RotZ(p.Rot0 + MapFlip.Turn(ang));
            if (p.Col && FxMath.Abs(p.Raise - p.RaiseCol) > 0.04f || p.Raise == 0f && p.RaiseCol != 0f)
            {
                p.RaiseCol = p.Raise;
                float sy = p.Col.transform.lossyScale.y;
                if (sy != 0f) p.Col.offset = FxMath.V2(p.ColX, p.ColY - p.Raise / sy);
            }
        }
        if (p.Lidded)
            foreach (var q in Heavies) if (q.D.Base == p.Index + 1 && !q.D.Active) DrawHeavy(q, t);
        if (p.Riders == null) return;
        foreach (var q in p.Riders)
        {
            if (!q.Tr || (q.Prop != null && (q.Prop.D.Moved || q.Prop.D.WobStart != int.MinValue))) continue;
            var o = FxMath.RotateZ(ang, q.T0.x - p.Pivot0.x, q.T0.y - p.Pivot0.y);
            q.Tr.position = FxMath.V3(cx + o.x, cy + o.y, q.T0.z);
            q.Tr.rotation = FxMath.RotZ(q.Rot0 + MapFlip.Turn(ang));
        }
    }

    // 動いた物はクルーと同じく足元の高さで前後を決める (部屋の絵がクルーと同じ奥行きの所はその手前)
    private static float SortZ(float x, float y)
    {
        float z = y / 1000f + 0.0005f;
        float front = DamageMap.FrontZ(FxMath.V2(x, y));
        return front < z ? front - 0.004f * DamageMap.ZScale(front) : z;
    }

    // ── 毎フレーム ─────────────────────────────────────────────────────

    public static void Tick()
    {
        try { TickCore(); }
        catch (Exception e) { Fail("tick", e); }
    }

    private static void TickCore()
    {
        if (GameClock.TerrainGen != _shipGen) { _shipGen = GameClock.TerrainGen; Reset(); _failed = false; }
        ShadeSync();
        if (!_running || TerrainPark.Waiting) return;
        if (Settled.Count > 0)
        {
            long ms = Environment.TickCount64;
            for (int i = Settled.Count - 1; i >= 0; i--)
            {
                if (ms < Settled[i].Due) continue;
                WaterArt.FurnitureMoved(Settled[i].A, Settled[i].B, Settled[i].R);
                Settled.RemoveAt(i);
            }
        }
        int now = GameClock.Now;
        int n = 0;
        _bumpsThisFrame = 0;
        if (_heardThrough == int.MinValue) _heardThrough = now - 1; // 始めの追いつきの刻みでは鳴らさない
        // 確定の刻みは TerrainStep が減圧・水と揃えて進める (AdvanceAuth)
        if (_resync) { _resync = false; Resync(now); }
        else
        {
            n = 0;
            while (Disp.Step < now && n < MaxStepsPerFrame)
            {
                StepOnce(Disp);
                Disp.Step++;
                n++;
            }
        }
        _heardThrough = Disp.Step - 1;
        float t = Disp.Step < now ? 1f : GameClock.Frac;
        RaiseAll(t);
        if (Disp.Act.Count == 0 && Disp.Wob.Count == 0)
        {
            if (_inkDirty) { _inkDirty = false; InkLook(); }
            return;
        }
        for (int i = 0; i < Disp.Act.Count; i++) Draw(Disp.Act[i], t);
        for (int i = Disp.Wob.Count - 1; i >= 0; i--)
        {
            var p = Disp.Wob[i];
            if (Disp.Step - p.D.WobStart > WobbleSteps + 1)
            {
                p.D.WobStart = int.MinValue;
                Disp.Wob.RemoveAt(i);
                Draw(p, 1f);
                if (!p.D.Active && p.Kind != Kind.Heavy) Rebake(p);
                continue;
            }
            if (!p.D.Active) Draw(p, t);
        }
        if (_inkDirty) { _inkDirty = false; InkLook(); }
    }

    private static bool _inkDirty;

    internal static void Reset()
    {
        Inks.Clear();
        Shades.Clear();
        ShadeOf.Clear();
        _inkDirty = false;
        _ready = false;
        _running = false;
        SunkClear();
        Furnished.Clear();
        Stills.Clear();
        Solids.Clear();
        Props.Clear();
        Heavies.Clear();
        FurnitureLift.Clear();
        Settled.Clear();
        Auth.Act.Clear(); Auth.Wob.Clear(); Auth.Step = 0;
        _heardThrough = int.MinValue;
        _portalFxThrough = int.MinValue;
        _lastBump = default;
        Disp.Act.Clear(); Disp.Wob.Clear(); Disp.Step = 0;
        Shown.Clear();
        _resync = false;
        Queue.Clear();
        _block = null;
        Late = 0;
        Kicks = 0;
        Swept = 0;
        _swept = false;
        Lost = 0;
        Plugs = 0;
    }

    internal static uint Digest()
    {
        uint acc = 0;
        for (int i = 0; i < Props.Count; i++)
        {
            var a = Props[i].A;
            if (!a.Moved) continue;
            uint v = (uint)i * 0x9E3779B1u ^ (uint)a.Px * 0x85EBCA77u ^ (uint)a.Py * 0xC2B2AE3Du ^ (uint)a.Ang * 0x27D4EB2Fu
                ^ (uint)a.Base * 0x9E3779B9u ^ (a.Gone ? 0x165667B1u : 0u) ^ (a.Stuck ? 0xD3A2646Cu : 0u);
            v ^= v >> 15; v *= 0xC2B2AE3Du; v ^= v >> 13;
            acc += v;
        }
        return acc;
    }

    // 高さの見積もり: 真上から斜めに見ているので、立っている物の絵は足元 (当たり判定) の上の縁より上へ高さぶん伸びる。
    // 当たり判定が無い物は絵の縦の長さを高さの上限として出す
    private static string WriteHeights()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("# name kind sprite(x0 y0 x1 y1) col(x0 y0 x1 y1) h_est\n");
        int n = 0;
        foreach (var p in Props)
        {
            Transform t = p.Lift != null && p.Lift.Cut ? p.Lift.Cut : p.Tr;
            var sr = t ? t.GetComponent<SpriteRenderer>() : null;
            var col = p.Col ? p.Col : p.Tr ? p.Tr.GetComponent<Collider2D>() : null;
            sb.Append(p.Name).Append(' ').Append(p.Kind);
            float est = -1f;
            if (sr)
            {
                var b = sr.bounds;
                sb.Append($" sprite={b.min.x:0.00},{b.min.y:0.00},{b.max.x:0.00},{b.max.y:0.00}");
                est = b.size.y;
                if (col)
                {
                    var c = col.bounds;
                    sb.Append($" col={c.min.x:0.00},{c.min.y:0.00},{c.max.x:0.00},{c.max.y:0.00}");
                    est = b.max.y - c.max.y;
                }
            }
            else sb.Append(" nosprite");
            sb.Append($" h={est:0.00}\n");
            n++;
        }
        var ship = ShipStatus.Instance;
        string path = System.IO.Path.Combine(TestBridge.ScreensDir, $"propheights_{(ship ? ship.name : "none")}.txt");
        System.IO.File.WriteAllText(path, sb.ToString());
        return $"OK props heights n={n} -> {path}";
    }

    internal static void Register()
    {
        TestBridge.Register("props", "[list | heights | audit | sunk [force|off|on] | alpha off|on | front [x y r | on | off | over] | tasks [all|band]] 動く小物と家具: 数・動いている数・指紋 (list = 拾った物の名前・種類・足元 / heights = 絵と当たり判定の範囲と高さの見積もりを Screens/propheights_<船>.txt へ / audit = 家具の層の当たり判定・高さの表・水面の板・水より手前の絵の対応を Screens/propaudit_<船>.txt へ / sunk = 水に浸かった家具の水面の線と板に渡した値・force = 確認用に全部の板を家具ごと沈めたまま止める (sunk だけで戻る)・off = 板を出さない (on で戻す) / alpha = 水の影の写しの抜き型を絵の網目のまま (off) / 絵の不透明な所だけ (on) で作り直す / front = 手前の絵の水面の板 (x y から r 以内の絵の名前・z・板・水位・off = 板を出さない・over = 頭上の重ね絵の一覧と床の縁の手すりか) / tasks = タスクなどの端末ごとに絵が水にどう沈むか)", (args, reply) =>
        {
            if (!_ready && !Ensure()) { reply("ERR props no ship"); return; }
            if (args.Trim() == "heights") { reply(WriteHeights()); return; }
            if (args.Trim() == "audit") { reply(WriteAudit()); return; }
            if (args.Trim() == "classdump")
            {
                var sbc = new System.Text.StringBuilder("OK props classdump");
                foreach (var p in Props)
                    if (p.Lift?.Cut != null)
                        sbc.Append("\n ").Append(FurnitureLift.DumpClass(p.Lift, System.IO.Path.Combine(TestBridge.ScreensDir, $"class_{p.Lift.Name.Replace(' ', '_')}.ppm")));
                reply(sbc.ToString());
                return;
            }
            if (args.Trim() == "alpha off" || args.Trim() == "alpha on")
            {
                // 確かめ用: 抜き型を絵の網目のまま (off) / 絵の不透明な所だけ (on) で作り直す
                SpriteAlphaMask.Off = args.Trim() == "alpha off";
                WaterArt.FrontAll();
                foreach (var q in Furnished) if (q.Sk != null) q.Sk.OccDirty = true;
                reply($"OK props alpha off={SpriteAlphaMask.Off}");
                return;
            }
            if (args.Trim() == "sunk off" || args.Trim() == "sunk on") { SunkOff = args.Trim() == "sunk off"; reply($"OK props sunk off={SunkOff}"); return; }
            if (args.Trim().StartsWith("sunk")) { SunkReport(args.Trim() == "sunk force", reply); return; }
            if (args.Trim().StartsWith("front")) { FrontReport(args.Trim().Substring(5), reply); return; }
            if (args.Trim().StartsWith("tasks")) { TaskReport(args.Trim() == "tasks all", args.Trim() == "tasks band", reply); return; }
            int s = 0, m = 0, f = 0, moved = 0, diff = 0;
            foreach (var p in Props)
            {
                if (p.Kind == Kind.Small) s++; else if (p.Kind == Kind.Medium) m++; else f++;
                if (p.A.Moved) moved++;
                if (p.A.Px != p.D.Px || p.A.Py != p.D.Py || p.A.Ang != p.D.Ang) diff++;
            }
            if (args.Trim() == "list")
                foreach (var p in Props)
                    reply($"PROP {p.Name} {p.Kind} foot={TestBridge.F(_org.x + p.A.Px / (float)Unit)},{TestBridge.F(_org.y + p.A.Py / (float)Unit)} ang={p.A.Ang / 16} moved={p.A.Moved} size={p.SizeU / (float)Unit:0.00}{(p.A.Gone ? " gone" : "")}{(p.A.Stuck ? " stuck" : "")}{(p.Perch ? " perch" : "")}{(p.Planted ? " planted" : "")}{(p.Tr ? $" z={p.Tr.position.z:0.00000}" : "")}{(p.Light ? " light" : "")}{(p.A.Base != 0 ? " on=" + Props[p.A.Base - 1].Name : "")}");
            reply($"OK props n={Props.Count} small={s} medium={m} fixed={f} moved={moved} active={Auth.Act.Count}/{Disp.Act.Count} wobbling={Disp.Wob.Count} kicks={Kicks} swept={Swept} step={Auth.Step}/{Disp.Step} late={Late} shownDiff={diff} lost={Lost} plugs={Plugs} digest={Digest():x8} bumps={Bumps} lastBump={LastBump} follow={FollowN}/{FollowTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0}ms");
        });
    }
}
