using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の木戸。船の 7 つの区画を、会議の後に閉じたり開けたりする。戸は、両側のどちらかの区画が閉じていれば閉じる。
//   - 「人数で広さが変わる」= 13 人からは温泉と西の端、9〜12 人は + ホテル、8 人までは + 西の町と下の東を閉じる (1 つの試合の中で広がらない)。
//   - 「会議ごとに入れ替わる」= 会議のたびに主役の区画を 1 つ開き、仕事をそこへ集める (Pick)。組に Stage の印が付く。
//   - 閉じる区画の組はホストが決め、何回目かの番号を付けて全員へ配る。受けた端末は、番号が今より大きい時だけ替える (届く順に左右されない)。
//   - 決めるのは試合の始めと会議の後だけ。会議の外で人が減っても動かないので、戸から人の数は分からない。
//   - 戸の場所・閉じる床・絵の置き場は Resources/Annex/ath_kido.txt
internal static class SkyGates
{
    private const string Res = "MoreRolesPlus.Resources.Annex.ath_kido.txt";
    private const int ShipLayer = 9, ShadowLayer = 10;
    private const int Frames = 8, Small = 8, Mid = 12;
    private const float Ppu = 100f, BodyLift = 0.3636f, GateH = 1.05f, FudaHalf = 0.22f;
    private const float CloseSec = 0.9f, WaitSec = 0.5f; // 拍子木が鳴り始めてから、戸が動き出すまで
    private const int StuckTicks = 40;                   // 閉じた床にこれだけ (0.8 秒) いたら外へ出す
    private const int SweepTicks = 50;                   // 閉じた所に残った物を片付け直す間隔
    private const float CarryGap = 0.95f, CarryBody = 0.32f; // 運び出した物どうしの間・物の足元の広さ
    private const int CheckTicks = 25;

    // 区画の番号 (表と同じ)。組は 1 << (番号 - 1) の和
    internal const int Areas = 7;
    private const int West = 1, East = 2, Hotel = 4, Spa = 8, Edge = 16, Bow = 32, South = 64, All = 127;
    private const int Stage = 128; // 主役の回の印。作業台は、開いている主役の区画へ集まる (SkyTasks)
    private static readonly string[] Names = { "Sky.Area.West", "Sky.Area.East", "Sky.Area.Hotel", "Sky.Area.Spa", "Sky.Area.Edge", "Sky.Area.Bow", "Sky.Area.South" };
    private const int Shrink = 1, Turning = 2; // 設定の値 (0 = 全部開く)

    private sealed class Gate
    {
        public char Deck;
        public int Shown = -1, SideA, SideB; // 両側の区画 (0 = いつも開く所)
        public bool OutOpen => !IsShut(SideA) || !IsShut(SideB);
        public float X0, Y0, X1, Y1, Ax, Ay, Bx, By; // 戸の両端・両側の、戸の前
        public bool AtA => IsShut(SideA) ? IsShut(SideB) && SideA < SideB : IsShut(SideB) || SideA == 0; // 戸の前にするのは開いている側
        public float OutX => AtA ? Ax : Bx;
        public float OutY => AtA ? Ay : By;
        public bool Closed;
        public float T; // 0 開いている 〜 1 閉じた
        public Sprite[] Art;
        public SpriteRenderer Sr;
        public EdgeCollider2D Wall, Shade;
    }

    private struct Strip { public string Kind; public int Y, W, H; public float Foot; }
    private sealed class Field { public float X0, Y0, Cell; public int W, H; public byte[] Area; }

    private static readonly List<Gate> Gates = new();
    private static readonly List<Strip> Strips = new();
    private static readonly List<Field> Fields = new();
    private static readonly List<Sprite> Made = new();
    private static readonly List<(int Page, int Area, string Art)> Maps = new();
    private static readonly List<int> Lids = new();
    private static Sprite _sheet;
    private static float _wait;
    private static int _tick, _stuck, _applied, _sweep;
    internal static int Pushed; // 計器: 閉じた床から外へ出した回数

    // 今閉じている区画の組と、何回目の組か (0 = まだ決まっていない)。船を組むより先に届くことがあるので、船と一緒には消さない
    internal static int Shuts { get; private set; }
    internal static int Turn { get; private set; }
    private static int _ended, _alive; // 自分の端末で終わった会議の数・その時に生きていた人の数

    private static readonly RemoteCall<(byte turn, byte shut)> ShutCall = new("SkyGates.Shut", Route.HostToAll,
        (w, v) => { w.Write(v.turn); w.Write(v.shut); }, r => (r.ReadByte(), r.ReadByte()), (sender, v) => { if (Rpc.FromHost(sender)) Take(v.turn, v.shut); });

    private static bool IsShut(int area) => area > 0 && _applied > 0 && (_applied & (1 << (area - 1))) != 0;

    private static int ByCount(int alive) => alive <= Small ? All & ~Bow : alive <= Mid ? Hotel | Spa | South | Edge : Spa | South | Edge;
    private static int _big; // 前に開いた広い主役 (Hotel / Spa・0 = まだ)
    internal static bool Staged => _applied > 0 && (_applied & Stage) != 0;
    internal static bool Open(int area) => !IsShut(area);
    internal static bool Wide => !IsShut(3) || !IsShut(4); // ホテルか温泉が開いている = 端まで歩く時間が長い

    // 会議ごとに入れ替わる時の、閉じる区画の組。前と同じ主役は続けない。
    // 狭い主役 = 西の町と西の端・下の東・船首。広い主役 = ホテルと下の東・温泉 (13 人からは南まで)。
    // 9 人からは狭い主役と広い主役を交互に開く (始めはどちらでも)。広い主役は前の物と替える。8 人までは狭い主役だけ
    internal static int Pick(int alive, int was, int big, Func<int, int> dice)
    {
        var open = new List<int>();
        bool first = was < 0, wide = !first && (was & (Hotel | Spa)) != (Hotel | Spa);
        if (alive <= Small || first || wide) { open.Add(West | Edge); open.Add(East); open.Add(Bow); }
        if (alive > Small && !wide)
        {
            if (big != Hotel) open.Add(Hotel | East);
            if (big != Spa) open.Add(alive > Mid ? Spa | South : Spa);
        }
        open.RemoveAll(o => (Stage | All & ~o) == was);
        return Stage | All & ~open[dice(open.Count)];
    }

    private static void Take(int turn, int shut)
    {
        if (turn <= Turn || !Started) return;
        Plugin.Logger.LogInfo($"[SkyGates] turn {Turn} -> {turn} shut {Shuts} -> {shut}");
        bool first = Turn == 0;
        Turn = turn;
        Shuts = Whole(shut);
        if ((shut & Stage) != 0 && (shut & (Hotel | Spa)) != (Hotel | Spa)) _big = (shut & Hotel) == 0 ? Hotel : Spa;
        if (!Athanasios.On || _applied < 0) return; // 船を組む時に、閉じた姿で置く
        Apply(first);
    }

    // 温泉の南は温泉を通らないと行けないので、温泉が閉じる時は一緒に閉じる
    private static int Whole(int shut) => (shut & Spa) != 0 ? shut | South : shut;

    private static bool Started => AmongUsClient.Instance && AmongUsClient.Instance.GameState == InnerNet.InnerNetClient.GameStates.Started;

    // ホスト: 始めの分と、会議が終わるたびの分を配る。組が前と同じでも番号は進める (進めないと、ホストが抜けた時に新しいホストが会議の外で決め直す)
    private static void Decide()
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || !Started || c.NetworkMode == NetworkModes.FreePlay || !Athanasios.On || Turn > _ended) return;
        int alive = _ended == 0 ? PortKit.AliveCount() : _alive, mode = MapSettings.SkyGates.Value;
        int want = mode == Shrink ? ByCount(alive) | Shuts : mode == Turning ? Pick(alive, Turn == 0 ? -1 : Shuts, _big, n => UnityEngine.Random.Range(0, n)) : 0;
        int turn = _ended + 1;
        ShutCall.Send(((byte)turn, (byte)want));
        Take(turn, want);
    }

    // 会議が終わって歩けるようになった時 (RulesHooks・全員の端末)
    internal static void AfterMeeting()
    {
        SkyEcho.AfterMeeting();
        if (!Athanasios.Kept) return; // 演出で船を替えている間の会議も数え、配るのは戻ってから (Tick)
        _ended = Math.Min(_ended + 1, 254);
        _alive = PortKit.AliveCount();
        Decide();
    }

    // 今の回に開く区画が決まっているか (会議の直後は、ホストの知らせが届くまで偽)
    internal static bool Settled => Turn > _ended || AmongUsClient.Instance && AmongUsClient.Instance.NetworkMode == NetworkModes.FreePlay;

    // 試験用: 組をそのまま渡す
    internal static void Force(int shut)
    {
        if (AmongUsClient.Instance.NetworkMode != NetworkModes.FreePlay) { int turn = Turn + 1; ShutCall.Send(((byte)turn, (byte)shut)); Take(turn, shut); _ended = Math.Max(_ended, turn - 1); return; }
        Shuts = Whole(shut);
        Apply(false);
    }

    // ---- 船と一緒に組む・消す ----

    // show = 絵だけの船 (リプレイ)。塞ぐ当たりと影は作らず、開け閉めは Pose が見せる
    internal static void Begin(GameObject root, Material mat, bool show = false)
    {
        if (Gates.Count == 0) Read();
        _sheet = ButtonIcons.Decode("MapArt", "ath_kido", Ppu, FxMath.V2(0f, 0f), pack: true);
        var strips = new Dictionary<string, Sprite[]>();
        foreach (var s in Strips) strips[s.Kind] = Cut(s);
        var walls = Holder(root, "Gates", ShipLayer);
        var shade = Holder(root, "GateShade", ShadowLayer);
        foreach (var g in Gates)
        {
            bool flat = g.Y1 - g.Y0 < 0.01f; // 南北に抜ける戸口 (戸の正面が見える)
            float len = flat ? g.X1 - g.X0 : g.Y1 - g.Y0;
            string kind = flat ? "yoko" : g.Deck == 'L' ? "tetsu17" : len < 1.8f ? "tate15" : len < 2.4f ? "tate21" : len < 3.2f ? "tate27" : "tate37";
            float made = kind switch { "yoko" or "tate15" => 1.5f, "tetsu17" => 1.7f, "tate21" => 2.06f, "tate27" => 2.69f, _ => 3.75f };
            g.Art = strips.GetValueOrDefault(kind);
            g.Shown = -1;
            var go = Holder(SkyOutside.For(g.Deck == 'L' ? "L" : "U"), "Gate", ShipLayer);
            // 横から見える戸は、手前の端の足元で前後を決める
            go.transform.position = FxMath.V3((g.X0 + g.X1) * 0.5f, (g.Y0 + g.Y1) * 0.5f, (g.Y0 + BodyLift) / 1000f);
            go.transform.localScale = flat ? FxMath.V3(len / made, 1f, 1f) : FxMath.V3(1f, 1f, 1f);
            g.Sr = go.AddComponent<SpriteRenderer>();
            if (mat) g.Sr.sharedMaterial = mat;
            if (show) { g.T = 0f; Show(g); continue; }
            g.Wall = Line(walls, g, 0f, 0f);
            g.Shade = Line(shade, g, 0f, 0f);
        }
        if (show) return;
        SkyLadders.BuildLids(strips.GetValueOrDefault("futa"), mat);
        _applied = 0;
        Apply(true);
    }

    // 絵だけの船の戸を、その組の姿へ動かす
    internal static void Pose(int shut, float dt)
    {
        float step = dt / CloseSec;
        foreach (var g in Gates)
        {
            bool closed = g.SideA > 0 && (shut & 1 << (g.SideA - 1)) != 0 || g.SideB > 0 && (shut & 1 << (g.SideB - 1)) != 0;
            if (g.T == (closed ? 1f : 0f)) continue;
            g.T = closed ? FxMath.Min(1f, g.T + step) : FxMath.Max(0f, g.T - step);
            Show(g);
        }
    }

    // 戸の前の床 (開いている側)
    internal static void Fronts(List<Vector2> into)
    {
        if (Gates.Count == 0) Read();
        foreach (var g in Gates) { into.Add(FxMath.V2(g.Ax, g.Ay)); into.Add(FxMath.V2(g.Bx, g.By)); }
    }

    private static GameObject Holder(GameObject parent, string name, int layer)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(parent.transform, false);
        return go;
    }

    private static EdgeCollider2D Line(GameObject go, Gate g, float aside, float up)
    {
        var e = go.AddComponent<EdgeCollider2D>();
        Set(e, g, aside, up);
        e.enabled = false;
        return e;
    }

    private static void Set(EdgeCollider2D e, Gate g, float aside, float up) =>
        e.points = new Vector2[] { new(g.X0 + aside, g.Y0 + up), new(g.X1 + aside, g.Y1 + up) };

    private static Sprite[] Cut(in Strip s)
    {
        var all = new Sprite[Frames];
        if (!_sheet) return all;
        for (int i = 0; i < Frames; i++)
        {
            all[i] = Sprite.Create(_sheet.texture, new Rect(i * s.W, s.Y, s.W, s.H), FxMath.V2(0.5f, s.Foot * Ppu / s.H), Ppu, 0, SpriteMeshType.FullRect);
            Made.Add(all[i]);
        }
        return all;
    }

    internal static void Clear()
    {
        foreach (var g in Gates) { g.Sr = null; g.Wall = g.Shade = null; g.Art = null; g.T = 0f; g.Closed = false; g.Shown = -1; }
        foreach (var sp in Made) if (sp) UnityEngine.Object.Destroy(sp);
        Made.Clear();
        SkyMeeting.Drop(_sheet);
        _sheet = null;
        _wait = 0f;
        _stuck = 0;
        _applied = -1;
    }

    // ---- 閉める・開ける ----

    // now = 動きを付けずに、その姿で置く (試合の始め)
    private static void Apply(bool now)
    {
        int was = _applied;
        _applied = Shuts;
        foreach (var g in Gates)
        {
            g.Closed = IsShut(g.SideA) || IsShut(g.SideB);
            if (g.Wall) g.Wall.enabled = g.Closed;
            if (g.Shade)
            {
                // 手前から見える戸は、戸の上の端まで明るいままにする (足元で切ると、戸の絵が影に入る)。横向きの戸は、札の幅だけ奥で切る
                bool flat = g.Y1 - g.Y0 < 0.01f;
                Set(g.Shade, g, flat ? 0f : g.OutX < g.X0 ? FudaHalf : -FudaHalf, flat && g.OutY < g.Y0 ? GateH : 0f);
                g.Shade.enabled = g.Closed;
            }
            if (now) g.T = g.Closed ? 1f : 0f;
            Show(g);
        }
        for (int i = 0; i < Lids.Count; i++) SkyLadders.Lid(i, IsShut(Lids[i]), now);
        SkyMap.Shade();
        SkyVents.Settle();
        int moved = SkyTasks.Settle();
        SkySabotage.Settle();
        if (now || _applied == was) return;
        _sweep = SweepTicks; // 次の tick で片付ける
        _wait = WaitSec;
        PortSound.Play("ath_hyoshigi", null, 0.55f);
        string news = News(_applied & ~was & All, was & ~_applied & All, moved);
        if (news.Length > 0) PortKit.Notice(news);
    }

    // 「西の町が開き、下の東が閉まりました」と、場所の変わった自分のタスクの数
    private static string News(int shut, int open, int moved)
    {
        // 温泉の南は、温泉と一緒に動く時は名前を並べない
        if ((open & Spa) != 0) open &= ~South;
        if ((shut & Spa) != 0) shut &= ~South;
        string text = shut == 0 && open == 0 ? "" : shut != 0 && open != 0 ? new Text("Sky.Gates.Turned").With("open", Join(open)).With("shut", Join(shut)).ToString()
            : new Text(open != 0 ? "Sky.Gates.Opened" : "Sky.Gates.Shut").With("name", Join(open != 0 ? open : shut)).ToString();
        return moved > 0 ? (text.Length > 0 ? text + "\n" : "") + new Text("Sky.Gates.Tasks").With("n", moved.ToString()) : text;
    }

    private static string Join(int set)
    {
        string all = null;
        for (int i = 0; i < Areas; i++)
        {
            if ((set & (1 << i)) == 0) continue;
            string one = new Text(Names[i]).ToString();
            all = all == null ? one : new Text("Sky.Area.And").With("a", all).With("b", one).ToString();
        }
        return all;
    }

    private static void Show(Gate g)
    {
        int f = (int)(g.T * (Frames - 1) + 0.5f);
        if (f == g.Shown || !g.Sr || g.Art == null) return;
        g.Shown = f;
        g.Sr.sprite = g.Art[f];
    }

    internal static bool IsClosed(float x, float y)
    {
        if (_applied <= 0 || Flight.ShipSwap.Active) return false; // 演出で船を替えている間は、別の船の同じ座標
        return IsShut(AreaAt(x, y));
    }

    private static int AreaAt(float x, float y)
    {
        foreach (var f in Fields)
        {
            int cx = (int)((x - f.X0) / f.Cell), cy = (int)((y - f.Y0) / f.Cell);
            if (x < f.X0 || y < f.Y0 || cx >= f.W || cy >= f.H) continue;
            int r = f.Area[cy * f.W + cx];
            if (r > 0) return r;
        }
        return 0;
    }

    // FixedUpdate (船が無い間も)
    internal static void Tick()
    {
        if (!Started) { if (AmongUsClient.Instance && AmongUsClient.Instance.NetworkMode == NetworkModes.FreePlay && Athanasios.On) Step(); else Turn = Shuts = _ended = _big = 0; return; }
        if (!Athanasios.On) return;
        if (_applied >= 0 && Shuts != _applied) Apply(false); // 演出で船を替えていた間に届いた分
        Step();
        if (++_tick % CheckTicks == 0 && Turn <= _ended) Decide(); // 始めの分。ホストが配る前に抜けた時は、新しいホストがここで配る
    }

    private static void Step()
    {
        if (_wait > 0f) _wait -= Time.fixedDeltaTime;
        else
            foreach (var g in Gates)
            {
                float to = g.Closed ? 1f : 0f;
                if (g.T == to) continue;
                float step = Time.fixedDeltaTime / CloseSec;
                g.T = g.Closed ? FxMath.Min(1f, g.T + step) : FxMath.Max(0f, g.T - step);
                Show(g);
            }
        if (_wait <= 0f) SkyLadders.TickLids();
        if (_applied > 0 && ++_sweep >= SweepTicks && !MeetingHud.Instance && !ExileController.Instance && !TimeRewind.Playing && !Flight.ShipSwap.Active) { _sweep = 0; Sweep(); }
        Free();
    }

    // 閉じた床に取り残された自分 (壁を抜ける能力など) を、一番近い戸の外へ出す
    private static void Free()
    {
        if (_applied <= 0) return;
        var lp = PlayerControl.LocalPlayer;
        if (!PortKit.Alive(lp) || lp.inVent || lp.onLadder || !lp.CanMove || Annex.LocalInside || Teleport.Pending || MeetingHud.Instance || ExileController.Instance || TimeRewind.Playing) { _stuck = 0; return; }
        var p = lp.GetTruePosition();
        if (!Shut(p.x, p.y)) { _stuck = 0; return; }
        if (++_stuck < StuckTicks) return;
        _stuck = 0;
        var best = Nearest(p.x, p.y);
        if (best == null) return;
        Pushed++;
        Athanasios.Place(FxMath.V2(best.OutX, best.OutY));
    }

    // 閉じた床か。戸に寄って立つ所は開いている扱い (人・物・置く点の判定はこちらを使う)
    internal static bool Shut(float x, float y)
    {
        if (!IsClosed(x, y)) return false;
        foreach (var g in Gates) if (g.Closed && g.OutOpen && Before(g, x, y)) return false;
        return true;
    }

    // 今は開いているが、この先の会議で閉まることのある区画か (設定だけから決まるので、死んだ人の数は分からない)
    internal static bool Later(float x, float y) => _applied > 0 && AreaAt(x, y) > 0 && !IsClosed(x, y);

    // いつも開いている所か
    internal static bool Always(float x, float y)
    {
        if (Gates.Count == 0) Read();
        return AreaAt(x, y) == 0;
    }

    // 一番近い、外が開いている閉じた戸
    private static Gate Nearest(float x, float y)
    {
        Gate best = null;
        float near = float.MaxValue;
        foreach (var g in Gates)
        {
            if (!g.Closed || !g.OutOpen) continue;
            float dx = g.OutX - x, dy = g.OutY - y, d = dx * dx + dy * dy;
            if (d < near) { near = d; best = g; }
        }
        return best;
    }

    // 閉じた所の物を運び出す先: 一番近い戸の前。taken の点と重ならず、体の幅が収まる所を、戸に沿って左右へずらしながら探す
    internal static Vector2 Carry(Vector2 from, List<Vector2> taken = null)
    {
        var g = Nearest(from.x, from.y);
        if (g == null) return from;
        bool flat = g.Y1 - g.Y0 < 0.01f;
        float ox = flat ? 0f : g.OutX < g.X0 ? -1f : 1f, oy = !flat ? 0f : g.OutY < g.Y0 ? -1f : 1f;
        for (int row = 0; row < 3; row++)
            for (int k = 0; k < 7; k++)
            {
                float side = (k + 1) / 2 * CarryGap * ((k & 1) == 0 ? 1f : -1f);
                var q = FxMath.V2(g.OutX + ox * row * CarryGap + (flat ? side : 0f), g.OutY + oy * row * CarryGap + (flat ? 0f : side));
                if (Shut(q.x, q.y) || !Clear(FxMath.V2(g.OutX, g.OutY), q, CarryBody)) continue;
                bool hit = false;
                if (taken != null) foreach (var t in taken) if ((t - q).sqrMagnitude < 0.8f * 0.8f) { hit = true; break; }
                if (!hit) return q;
            }
        return FxMath.V2(g.OutX, g.OutY);
    }

    // a から b まで壁も家具も越えず、b に半径 r の物が収まるか (この船は地形の表を持たないので、当たりの線で見る)
    internal static bool Clear(Vector2 a, Vector2 b, float r)
    {
        const int mask = 1 << ShipLayer;
        float dx = b.x - a.x, dy = b.y - a.y, len = FxMath.Sqrt(dx * dx + dy * dy);
        if (len > 0.05f)
            foreach (var hit in Physics2D.CircleCastAll(a, 0.1f, FxMath.V2(dx / len, dy / len), len, mask))
                if (hit.collider && !hit.collider.isTrigger && hit.distance > 0.02f) return false;
        foreach (var c in Physics2D.OverlapCircleAll(b, r, mask))
            if (c && !c.isTrigger) return false;
        return true;
    }

    // 閉じた所に置いた物を片付けた後: 置いた本人に使った回数を返して知らせる
    internal static void GiveBack(Ability a, int n)
    {
        if (n <= 0 || a == null) return;
        if (a.UsesLeft >= 0) a.RestoreUses(Math.Min(a.UsesLeft + n, a.MaxUses?.Invoke() ?? 0));
        PortKit.Notice(new Text("Sky.Gates.Back").With("name", a.Label.ToString()).ToString());
    }

    // 閉じた所に残った物: 役職の物はそれぞれが片付け、死体は戸の前へ出す (戸の向こうでは誰も通報できない)
    private static void Sweep()
    {
        Events<GatesShutEvent>.Run(new GatesShutEvent());
        Captive.HostCarry();
        foreach (var b in UnityEngine.Object.FindObjectsOfType<DeadBody>())
        {
            if (!PortKit.Reportable(b)) continue;
            var p = b.TruePosition;
            if (!Shut(p.x, p.y)) continue;
            var to = Carry(p);
            var t = b.transform;
            var q = t.position;
            t.position = FxMath.V3(q.x + to.x - p.x, q.y + to.y - p.y, (q.y + to.y - p.y) / 1000f);
        }
    }

    // 戸の開いている側のすぐ前か (床の升は粗いので、戸に寄った人まで閉じた床にいる扱いになる)
    private static bool Before(Gate g, float x, float y)
    {
        bool flat = g.Y1 - g.Y0 < 0.01f;
        float along = flat ? x : y, lo = flat ? g.X0 : g.Y0, hi = flat ? g.X1 : g.Y1;
        if (along < lo - 0.7f || along > hi + 0.7f) return false;
        float d = flat ? y - g.Y0 : x - g.X0, side = flat ? g.OutY - g.Y0 : g.OutX - g.X0;
        return d * side > 0f && FxMath.Abs(d) < 1f;
    }

    // 地図に重ねる、閉じた区画の暗い絵 (頁・区画・絵の名前)
    internal static List<(int Page, int Area, string Art)> MapShades { get { if (Gates.Count == 0) Read(); return Maps; } }
    internal static int Applied => _applied > 0 ? _applied : 0;

    private static void Read()
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Res);
        if (s == null) { Plugin.Logger.LogError("[SkyGates] table missing"); return; }
        using var r = new StreamReader(s);
        Field field = null;
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            switch (a[0])
            {
                case "g": Gates.Add(new Gate { Deck = a[1][0], X0 = F(a[2]), Y0 = F(a[3]), X1 = F(a[4]), Y1 = F(a[5]), SideA = I(a[6]), Ax = F(a[7]), Ay = F(a[8]), SideB = I(a[9]), Bx = F(a[10]), By = F(a[11]) }); break;
                case "m": Fields.Add(field = new Field { X0 = F(a[2]), Y0 = F(a[3]), Cell = F(a[4]), W = I(a[5]), H = I(a[6]), Area = new byte[I(a[5]) * I(a[6])] }); break;
                case "r": for (int x = I(a[2]); x < I(a[3]); x++) field.Area[I(a[1]) * field.W + x] = (byte)I(a[4]); break;
                case "l": Lids.Add(I(a[2])); break;
                case "a": Strips.Add(new Strip { Kind = a[1], Y = I(a[2]), W = I(a[3]), H = I(a[4]), Foot = F(a[5]) }); break;
                case "d": Maps.Add((I(a[1]), I(a[2]), a[3])); break;
            }
        }
    }

    private static int I(string s) => int.Parse(s, CultureInfo.InvariantCulture);
    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    internal static string Describe()
    {
        int shut = 0;
        foreach (var g in Gates) if (g.Closed && g.T >= 1f) shut++;
        return $"gates turn={Turn} ended={_ended} shut={Shuts} applied={_applied} closed={shut}/{Gates.Count} pushed={Pushed}";
    }
}
