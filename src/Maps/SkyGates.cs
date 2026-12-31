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

// 飛行船アサナシオス号の木戸。生きている人が減ると、会議の後に区画の戸が閉まって船が狭くなる。
//   - 段は 0 (全部開く)・1 (13 人から)・2 (9〜12 人)・3 (8 人まで)。戸は、段が自分の番以上の時に閉じる。
//   - 段はホストが決めて全員へ配り、受けた端末は今の段より大きい時だけ替える (1 つの試合の中で広がらない・届く順に左右されない)。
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

    private sealed class Gate
    {
        public char Deck;
        public int Rank, OutRank, Shown = -1; // OutRank = 戸の外の床が閉じる段 (0 = いつも開く)
        public bool OutOpen => OutRank == 0 || OutRank > _applied;
        public float X0, Y0, X1, Y1, OutX, OutY; // 戸の両端・開いている側の、戸の前
        public bool Closed;
        public float T; // 0 開いている 〜 1 閉じた
        public Sprite[] Art;
        public SpriteRenderer Sr;
        public EdgeCollider2D Wall, Shade;
    }

    private struct Strip { public string Kind; public int Y, W, H; public float Foot; }
    private sealed class Field { public float X0, Y0, Cell; public int W, H; public byte[] Rank; }

    private static readonly List<Gate> Gates = new();
    private static readonly List<Strip> Strips = new();
    private static readonly List<Field> Fields = new();
    private static readonly List<Sprite> Made = new();
    private static readonly List<(int Page, int Rank, string Art)> Maps = new();
    private static readonly List<int> Lids = new();
    private static Sprite _sheet;
    private static float _wait;
    private static int _tick, _stuck, _applied, _sweep;
    internal static int Pushed; // 計器: 閉じた床から外へ出した回数

    // 今の段 (-1 = まだ決まっていない)。船を組むより先に届くことがあるので、船と一緒には消さない
    internal static int Level { get; private set; } = -1;

    private static readonly RemoteCall<byte> LevelCall = new("SkyGates.Level", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (sender, v) => { if (Rpc.FromHost(sender)) Take(v); });

    internal static int For(int alive) => alive <= Small ? 3 : alive <= Mid ? 2 : 1;

    private static void Take(int level)
    {
        if (level > 3 || level <= Level || !Started) return;
        int was = Level;
        Level = level;
        Plugin.Logger.LogInfo($"[SkyGates] level {was} -> {level}");
        if (!Athanasios.On || _applied < 0) return; // 船を組む時に、閉じた姿で置く
        Apply(was < 0);
    }

    private static bool Started => AmongUsClient.Instance && AmongUsClient.Instance.GameState == InnerNet.InnerNetClient.GameStates.Started;

    // ホスト: 今の人数の段を配る
    private static void Decide()
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || !Started || c.NetworkMode == NetworkModes.FreePlay || !Athanasios.On) return;
        int want = MapSettings.SkyGates.Value ? For(PortKit.AliveCount()) : 0;
        if (want <= Level) return;
        LevelCall.Send((byte)want);
        Take(want);
    }

    // 会議が終わって歩けるようになった時 (RulesHooks)
    internal static void AfterMeeting() => Decide();

    // 試験用
    internal static void Force(int level)
    {
        if (AmongUsClient.Instance.NetworkMode != NetworkModes.FreePlay) { LevelCall.Send((byte)level); Take(level); return; }
        Level = level;
        Apply(false);
    }

    // ---- 船と一緒に組む・消す ----

    internal static void Begin(GameObject root, Material mat)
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
            g.Wall = Line(walls, g, 0f, 0f);
            // 手前から見える戸は、戸の上の端まで明るいままにする (足元で切ると、戸の絵が影に入る)。横向きの戸は、札の幅だけ奥で切る
            g.Shade = Line(shade, g, flat ? 0f : g.OutX < g.X0 ? FudaHalf : -FudaHalf, flat && g.OutY < g.Y0 ? GateH : 0f);
        }
        SkyLadders.BuildLids(strips.GetValueOrDefault("futa"), mat);
        _applied = 0;
        Apply(true);
    }

    // 戸の前の床 (開いている側)
    internal static void Fronts(List<Vector2> into)
    {
        if (Gates.Count == 0) Read();
        foreach (var g in Gates) into.Add(FxMath.V2(g.OutX, g.OutY));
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
        e.points = new Vector2[] { new(g.X0 + aside, g.Y0 + up), new(g.X1 + aside, g.Y1 + up) };
        e.enabled = false;
        return e;
    }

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

    // ---- 閉める ----

    // now = 動きを付けずに、その姿で置く (試合の始め)
    private static void Apply(bool now)
    {
        int level = Level > 0 ? Level : 0, was = _applied;
        _applied = level;
        foreach (var g in Gates)
        {
            g.Closed = g.Rank <= level;
            if (g.Wall) g.Wall.enabled = g.Closed;
            if (g.Shade) g.Shade.enabled = g.Closed;
            if (now) g.T = g.Closed ? 1f : 0f;
            Show(g);
        }
        for (int i = 0; i < Lids.Count; i++) SkyLadders.Lid(i, Lids[i] > 0 && Lids[i] <= level, now);
        SkyMap.Shade();
        if (now || level <= was) return;
        _sweep = SweepTicks; // 次の tick で片付ける
        _wait = WaitSec;
        PortSound.Play("ath_hyoshigi", null, 0.55f);
        PortKit.Notice(new Text(level < 3 ? "Sky.Gates.Hotel" : was < 2 ? "Sky.Gates.Both" : "Sky.Gates.West").ToString());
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
        int r = RankAt(x, y);
        return r > 0 && r <= _applied;
    }

    private static int RankAt(float x, float y)
    {
        foreach (var f in Fields)
        {
            int cx = (int)((x - f.X0) / f.Cell), cy = (int)((y - f.Y0) / f.Cell);
            if (x < f.X0 || y < f.Y0 || cx >= f.W || cy >= f.H) continue;
            int r = f.Rank[cy * f.W + cx];
            if (r > 0) return r;
        }
        return 0;
    }

    // FixedUpdate (船が無い間も)
    internal static void Tick()
    {
        if (!Started) { if (AmongUsClient.Instance && AmongUsClient.Instance.NetworkMode == NetworkModes.FreePlay && Athanasios.On) Step(); else Level = -1; return; }
        if (!Athanasios.On) return;
        if (_applied >= 0 && Level > _applied) Apply(false); // 演出で船を替えていた間に届いた分
        Step();
        if (++_tick % CheckTicks == 0 && Level < 0) Decide(); // 始めの分。ホストが配る前に抜けた時は、新しいホストがここで配る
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

    // 今は開いているが、この先の会議で閉まる区画か (今の段だけから決まるので、死んだ人の数は分からない)
    internal static bool Later(float x, float y) => _applied > 0 && !IsClosed(x, y) && RankAt(x, y) > _applied;

    // どの人数でも閉じない所か
    internal static bool Always(float x, float y) => RankAt(x, y) == 0;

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

    // 地図に重ねる、閉じた区画の暗い絵 (頁・番・絵の名前)
    internal static List<(int Page, int Rank, string Art)> MapShades { get { if (Gates.Count == 0) Read(); return Maps; } }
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
                case "g": Gates.Add(new Gate { Deck = a[1][0], Rank = I(a[2]), X0 = F(a[3]), Y0 = F(a[4]), X1 = F(a[5]), Y1 = F(a[6]), OutX = F(a[7]), OutY = F(a[8]), OutRank = I(a[9]) }); break;
                case "m": Fields.Add(field = new Field { X0 = F(a[2]), Y0 = F(a[3]), Cell = F(a[4]), W = I(a[5]), H = I(a[6]), Rank = new byte[I(a[5]) * I(a[6])] }); break;
                case "r": for (int x = I(a[2]); x < I(a[3]); x++) field.Rank[I(a[1]) * field.W + x] = (byte)I(a[4]); break;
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
        return $"gates level={Level} applied={_applied} shut={shut}/{Gates.Count} pushed={Pushed}";
    }
}
