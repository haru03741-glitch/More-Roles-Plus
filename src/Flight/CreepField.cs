using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 部屋じゅうの床を覆う根 (芯 1 つ + 芯から外へ這い広がる根の区間)。芯は CreepArt、区間は立体で描いた「這う根」の 16 段
// (Resources/Icons/abyss_creep_run_{e,n,s}.png = 右へ・右上へ 40 度・右下へ 40 度。左向きは左右を返す)。
// 区間の両端は床へ潜る。区間の先には床板を割った口 (abyss_creep_breach_{0..2}.png の 8 段) が開き、次の区間はその口から這い出す。
// 家具の絵の上には這わせない: 区間の絵が覆う所 (Foot) が全部、床の絵が見えている所にある時だけ置く。家具に阻まれた向きは、
// 根が床下を潜って家具の向こうに口を開けて出る (区間の絵は無く、両端の口だけが見える)。
// 芯が床を割った後、区間が芯から外へ波のように次々に這い出し、消える時は外の区間から芯へ向かって順に引っ込んで枯れる。
// 区間の置き方は部屋と芯の位置と床の様子から決まる (乱数も通信も使わない)。見た目だけの物で、台を止める判定には使わないので、
// 端末ごとの丸めや壊れた床の違いで形が少しずれてもよい。
internal sealed class CreepField
{
    private const int Frames = 16, Cols = 4, Rows = 4;
    private const float Ppu = 200f;
    internal const float RunLen = 1.8f;               // 区間の始めから先まで (画面の上の長さ)
    private const float RunSec = 0.42f;               // 1 区間が這いきるまで
    private const float NextAt = 0.8f;                // 前の区間がこれだけ這ったら次が出る (先の口が開き始めてから)
    private const float HoleAt = 0.68f, HoleSec = 0.3f; // 先の口が開き始める所 (区間の這いの割合) と開ききるまで
    private const float SpreadDelay = 0.9f;           // 芯が床を割ってから這い出すまで
    private const float WitherSec = 0.9f, WitherStep = 0.11f;
    private const int MaxRuns = 40;                   // 絵のある区間 (地上を這う区間) の上限。床下の潜りは数えない
    private const int MaxAll = 64;
    private const float Spacing = 0.9f;               // 区間の先どうしの最短の間 (重なって濃くならない)
    private const float UnderMin = 1.2f, UnderMax = 3.2f, UnderStep = 0.4f; // 床下を潜る長さ (家具を跨ぐ)
    private const float UnderSpeed = 0.75f;           // 床下を潜る速さ (地上を這う速さに対して)

    // 向きごとの絵: 1 コマの大きさ (単位) と、始めの点の位置 (左下から割合)。make_creep_run.py の出力
    private static readonly string[] Sheet = { "abyss_creep_run_e", "abyss_creep_run_n", "abyss_creep_run_s" };
    private static readonly float[] CellW = { 1.81f, 1.54f, 1.615f }, CellH = { 0.48f, 1.175f, 1.14f };
    private static readonly float[] StartX = { 0.0028f, 0.0196f, 0.158f }, StartY = { 0.4688f, 0.0081f, 1.0179f };
    // 這いきった区間の絵が床を覆う所 (始めの点から 0.1 単位の升の x, y の並び・make_creep_run.py の foot)
    private static readonly sbyte[][] Foot =
    {
        new sbyte[] { 0, 0, 1, -1, 1, 0, 1, 1, 2, -1, 2, 0, 2, 1, 3, -1, 3, 0, 3, 1, 4, -1, 4, 0, 4, 1, 5, -1, 5, 0, 5, 1, 6, -1, 6, 0, 6, 1, 6, 2, 7, -1, 7, 0, 7, 1, 7, 2, 8, -1, 8, 0, 8, 1, 9, -1, 9, 0, 9, 1, 10, -1, 10, 0, 10, 1, 11, -1, 11, 0, 11, 1, 12, -1, 12, 0, 12, 1, 13, -1, 13, 0, 13, 1, 13, 2, 14, -2, 14, -1, 14, 0, 14, 1, 14, 2, 15, -2, 15, 0, 15, 1, 15, 2, 16, 0, 16, 1, 16, 2, 17, 0, 17, 2, 18, 2 },
        new sbyte[] { 0, 0, 0, 1, 0, 2, 1, 0, 1, 1, 1, 2, 1, 3, 2, 0, 2, 1, 2, 2, 2, 3, 2, 4, 3, 1, 3, 2, 3, 3, 3, 4, 3, 5, 4, 1, 4, 2, 4, 3, 4, 4, 4, 5, 4, 6, 5, 2, 5, 3, 5, 4, 5, 5, 5, 6, 6, 3, 6, 4, 6, 5, 6, 6, 6, 7, 7, 4, 7, 5, 7, 6, 7, 7, 8, 5, 8, 6, 8, 7, 8, 8, 9, 5, 9, 6, 9, 7, 9, 8, 10, 6, 10, 7, 10, 8, 10, 9, 11, 6, 11, 7, 11, 8, 11, 9, 11, 10, 12, 7, 12, 8, 12, 9, 12, 10, 12, 11, 13, 7, 13, 8, 13, 9, 13, 10, 13, 11, 13, 12, 14, 7, 14, 10, 14, 11, 14, 12, 15, 7, 15, 8 },
        new sbyte[] { -2, -5, -2, -4, -1, -5, -1, -4, 0, -4, 0, -1, 0, 0, 1, -4, 1, -3, 1, -2, 1, -1, 1, 0, 2, -4, 2, -3, 2, -2, 2, -1, 3, -3, 3, -2, 4, -4, 4, -3, 4, -2, 5, -4, 5, -3, 5, -2, 6, -6, 6, -5, 6, -4, 6, -3, 6, -2, 7, -7, 7, -6, 7, -5, 7, -4, 7, -2, 7, -1, 8, -9, 8, -8, 8, -7, 8, -6, 8, -5, 8, -4, 8, -2, 8, -1, 9, -10, 9, -9, 9, -8, 9, -7, 9, -6, 9, -5, 9, -4, 9, -3, 10, -10, 10, -9, 10, -8, 10, -7, 10, -6, 10, -4, 10, -3, 10, -2, 11, -11, 11, -10, 11, -9, 11, -8, 11, -3, 11, -2, 12, -11, 12, -10, 12, -9, 13, -12, 13, -11, 13, -10 },
    };
    // 画面の上の 6 つの向き (度): 絵の向き (0 = 右・1 = 右上・2 = 右下) と左右を返すか
    private static readonly float[] Ang = { 0f, 40f, 140f, 180f, 220f, 320f };
    private static readonly int[] SheetOf = { 0, 1, 1, 0, 2, 2 };
    private static readonly bool[] Flip = { false, false, true, true, true, false };

    // 床を割った口: 型 3 つ × 8 段 (4 列 × 2 段)。1 コマの大きさ (単位) と穴の真ん中 (左下から割合)。make_creep_breach.py の出力
    private const int HoleKinds = 3, HoleFrames = 8, HoleCols = 4, HoleRows = 2;
    private const float HoleW = 0.71f, HoleH = 0.345f, HoleCX = 0.5f, HoleCY = 0.5072f;
    private const float HoleRx = 0.27f, HoleRy = 0.16f;   // 口が床を覆う広さ (縁の板まで。ひびの先は家具の際に掛かってよい)

    private static readonly Sprite[][] _frames = new Sprite[3][];
    private static readonly Sprite[][] _holeFrames = new Sprite[HoleKinds][];

    private sealed class Run
    {
        public Vector2 From, Tip;
        public int Dir, Depth;
        public bool Under;         // 床下を潜る (区間の絵は無く、先の口だけ)
        public int Parent = -1, Kids, SurfKids, Index;
        public Run ParentRun;
        public bool NoHole;        // 床下を潜ったまま次の潜りへ続く節 (地上へ出ないので口を開けない)
        public float Start;        // 這い始める時刻 (Grow からの秒)
        public float HoleFrom;     // 先の口が開き始める時刻
        public float HoleZ;
        public int Kind;           // 口の型 (左右を返すかは下の位)
        public GameObject Go, Hole;
        public SpriteRenderer Sr, HoleSr;
        public int Shown = -1, HoleShown = -1;
        public bool Done;          // 這いきって口も開ききった
    }

    private readonly CreepArt _core;
    private readonly List<Run> _runs = new();
    private readonly string _name;
    private float _from = -1f, _witherFrom = -1f;
    private int _maxDepth, _under, _surface;
    private bool _moving;          // 区間が動いている (育ちきって止まった後は Tick がすぐ返る)

    internal CreepField(string name)
    {
        _name = name;
        _core = new CreepArt(name);
    }

    internal bool Active => _core.Active || _runs.Count > 0;

    internal static bool Ready => CreepArt.Ready && ButtonIcons.Has(Sheet[0]) && ButtonIcons.Has("abyss_creep_breach_0");

    internal int Runs => _runs.Count;

    // 芯を at に出し、room の床へ広げる (room が無ければ芯だけ)
    internal void Grow(Vector2 at, PlainShipRoom room)
    {
        Clear();
        _core.Grow(at);
        if (!room || !room.roomArea || !ButtonIcons.Has(Sheet[0])) return;
        Plan(at, room.roomArea, (int)room.RoomId);
        _from = Time.time;
        _witherFrom = -1f;
        _moving = _runs.Count > 0;
        Rewind.Undo(_ => ClearRuns()); // 根が出る前へ戻ると消える (芯は CreepArt が自分で消す)
    }

    internal void Wither()
    {
        _core.Wither();
        if (_runs.Count == 0 || _witherFrom >= 0f) return;
        _witherFrom = Time.time;
        _moving = true;
    }

    internal void Clear()
    {
        _core.Clear();
        ClearRuns();
    }

    private void ClearRuns()
    {
        foreach (var r in _runs)
        {
            if (r.Go) Object.Destroy(r.Go);
            if (r.Hole) Object.Destroy(r.Hole);
        }
        _runs.Clear();
        _from = _witherFrom = -1f;
        _moving = false;
    }

    // 毎フレーム (使い手の Tick から・動いている間だけ Unity に触る)
    internal void Tick()
    {
        _core.Tick();
        if (!_moving || RewindPlayback.Active) return;
        float now = Time.time;
        if (_witherFrom >= 0f)
        {
            // 外の区間から順に、先から芯へ引っ込んで消える。先の口は区間と一緒に閉じて褪せる
            bool any = false;
            foreach (var r in _runs)
            {
                if (!r.Go && !r.Hole) continue;
                float u = (now - _witherFrom - (_maxDepth - r.Depth) * WitherStep) / WitherSec;
                if (u <= 0f) { any = true; continue; }
                if (u >= 1f)
                {
                    if (r.Go) Object.Destroy(r.Go);
                    if (r.Hole) Object.Destroy(r.Hole);
                    r.Go = r.Hole = null;
                    continue;
                }
                any = true;
                float fade = 1f - FxMath.Clamp01((u - 0.45f) / 0.55f);
                if (r.Sr)
                {
                    float grown = r.Shown < 0 ? 0f : (r.Shown + 1f) / Frames;
                    Show(r, grown * (1f - u * u));
                    float g = 1f - 0.45f * u;
                    r.Sr.color = FxMath.Rgba(g, g * 0.95f, g * 0.92f, fade);
                }
                if (r.HoleSr)
                {
                    float open = r.HoleShown < 0 ? 0f : (r.HoleShown + 1f) / HoleFrames;
                    ShowHole(r, open * (1f - u));
                    r.HoleSr.color = FxMath.Rgba(1f, 1f, 1f, fade);
                }
            }
            if (!any) ClearRuns();
            return;
        }
        float t = now - _from - SpreadDelay;
        bool moving = false;
        foreach (var r in _runs)
        {
            if (r.Done) continue;
            bool done = true;
            if (!r.Under)
            {
                float k = (t - r.Start) / RunSec;
                if (k <= 0f) done = false;
                else
                {
                    if (!r.Go) Make(r);
                    // 這い出す始めは速く、先へ行くほどゆっくり
                    float g = FxMath.Clamp01(k);
                    Show(r, 1f - (1f - g) * (1f - g));
                    if (k < 1f) done = false;
                }
            }
            float h = r.NoHole ? 1f : (t - r.HoleFrom) / HoleSec;
            if (h <= 0f) done = false;
            else if (!r.NoHole)
            {
                if (!r.Hole) MakeHole(r);
                ShowHole(r, FxMath.Clamp01(h));
                if (h < 1f) done = false;
            }
            r.Done = done;
            if (!done) moving = true;
        }
        _moving = moving;
    }

    private void Show(Run r, float t)
    {
        if (!r.Sr) return;
        int k = t <= 0.001f ? -1 : FxMath.Min((int)(t * Frames), Frames - 1);
        if (k == r.Shown) return;
        if (k < 0 || r.Shown < 0) r.Sr.enabled = k >= 0;   // 出す・隠すが変わる時だけ書く
        r.Shown = k;
        if (k < 0) return;
        r.Sr.sprite = _frames[SheetOf[r.Dir]][k];
    }

    private void ShowHole(Run r, float t)
    {
        if (!r.HoleSr) return;
        int k = t <= 0.001f ? -1 : FxMath.Min((int)(t * HoleFrames), HoleFrames - 1);
        if (k == r.HoleShown) return;
        if (k < 0 || r.HoleShown < 0) r.HoleSr.enabled = k >= 0;
        r.HoleShown = k;
        if (k < 0) return;
        r.HoleSr.sprite = _holeFrames[r.Kind >> 1][k];
    }

    private void Make(Run r)
    {
        int s = SheetOf[r.Dir];
        if (_frames[s] == null || !_frames[s][0]) _frames[s] = ButtonIcons.Frames(Sheet[s], Frames, Ppu, Rows);
        if (_frames[s] == null) { r.Under = true; return; }
        bool flip = Flip[r.Dir];
        float w = CellW[s], h = CellH[s];
        // 絵の真ん中 = 始めの点から、絵の中の始めの点の位置を引いた所 (左右を返すなら横は逆)
        float cx = r.From.x + (flip ? 1f : -1f) * (StartX[s] - 0.5f) * w;
        float cy = r.From.y - (StartY[s] - 0.5f) * h;
        r.Go = FxRoot.New(_name + "Run");
        // 描く順は上に立つ人より常に先 (絵の上端の高さで決める)。人との前後は画素ごとの奥行きで決まる (根の奥に立つ人の足は根に隠れる)
        r.Go.transform.position = FxMath.V3(cx, cy, (cy + h * 0.5f) / 1000f + 0.0007f);
        r.Sr = r.Go.AddComponent<SpriteRenderer>();
        var mat = FloorDepth.ForSheet(Sheet[s]);
        if (mat) r.Sr.sharedMaterial = mat;
        r.Sr.flipX = flip;
        r.Sr.enabled = false;
        RoleState.Match.Bind(r.Go);
    }

    private void MakeHole(Run r)
    {
        int kind = r.Kind >> 1;
        if (_holeFrames[kind] == null || !_holeFrames[kind][0])
            _holeFrames[kind] = ButtonIcons.Frames("abyss_creep_breach_" + kind, HoleFrames, Ppu, HoleRows);
        if (_holeFrames[kind] == null) { r.NoHole = true; return; }   // 絵が無ければ口は出さない (開くのを待ち続けない)
        bool flip = (r.Kind & 1) != 0;
        r.Hole = FxRoot.New(_name + "Hole");
        // 床の絵のすぐ手前 (区間の根も人も、この口より手前に来る)
        r.Hole.transform.position = FxMath.V3(r.Tip.x + (flip ? 1f : -1f) * (HoleCX - 0.5f) * HoleW, r.Tip.y - (HoleCY - 0.5f) * HoleH, r.HoleZ);
        r.HoleSr = r.Hole.AddComponent<SpriteRenderer>();
        r.HoleSr.flipX = flip;
        r.HoleSr.enabled = false;
        RoleState.Match.Bind(r.Hole);
    }

    // ---- 置き方 ----
    private static readonly List<Vector2> Tips = new();
    private static readonly Queue<int> Open = new();
    private static readonly List<Vector2> Props = new();   // 部屋の絵に無い床の上の物 (ベント・台)。根で覆わない

    // 芯のまわりの 6 つの向きから始めて、区間の先から次の区間を伸ばす (同じ向き → 隣 → その隣の順に試し、2 本まで)。
    // 区間の絵が覆う所が全部、部屋の範囲の中の見えている床で、壁を突き抜けず、ほかの先から離れている時だけ置く。
    // 地上を這えない時は、家具の下を潜って向こうに出られる向きへ潜る
    private void Plan(Vector2 core, Collider2D area, int seed)
    {
        Tips.Clear();
        Open.Clear();
        CollectProps();
        _maxDepth = _under = _surface = 0;
        _noUnder = false;
        Tips.Add(core);
        // 芯のそばが家具なら、その向きは芯から床下を潜って家具の向こうに出る
        for (int d = 0; d < 6; d++)
            if (!TryAdd(core + Dir(d) * 0.45f, d, 0, 0f, area, seed, -1)) TryUnder(core, d, 0, 0f, area, seed, -1);
        // 1 周目は節ごとに 1〜2 本 (枝分かれの形)。止まったら 2 周目で、節ごとに残りの向きを全部試して部屋の空いた所を埋める
        Spread(area, seed, false);
        // 上限で止まった周は番号を残して抜けるので、積み直す前に空にする (Prune が番号を詰めた後に古い番号を引かない)
        Open.Clear();
        for (int i = 0; i < _runs.Count; i++) Open.Enqueue(i);
        Spread(area, seed, true);
        Prune();
        // 消した潜りの先が空いたので、地上を這う区間だけでもう 1 周埋める (潜りを足すと消す物がまた出るので足さない)
        Tips.Clear();
        Tips.Add(core);
        foreach (var r in _runs) Tips.Add(r.Tip);
        _noUnder = true;
        Open.Clear();
        for (int i = 0; i < _runs.Count; i++) Open.Enqueue(i);
        Spread(area, seed, true);
        _noUnder = false;
        // 潜った先からまた潜るだけの節は、地上へ出ないので口を開けない
        foreach (var r in _runs) if (r.Under) r.NoHole = r.SurfKids == 0;
        Open.Clear();
        Tips.Clear();
        Props.Clear();
    }

    private bool _noUnder;   // 置き方の最後の周: 床下の潜りを足さない

    // 潜った先から 1 本も這い出せなかった潜りは、根の出てこない穴になるので置かない (先から順に・親も空になれば親も)
    private void Prune()
    {
        for (int i = _runs.Count - 1; i >= 0; i--)
        {
            var r = _runs[i];
            if (!r.Under || r.Kids > 0) continue;
            if (r.Parent >= 0) _runs[r.Parent].Kids--;
            _runs.RemoveAt(i);
            _under--;
        }
        // 消した分だけ後ろの区間の番号がずれるので、親の番号を引き直す (最後の周で足す区間が親の数を数える)
        for (int i = 0; i < _runs.Count; i++) _runs[i].Index = i;
        foreach (var r in _runs) r.Parent = r.ParentRun != null ? r.ParentRun.Index : -1;
    }

    private void Spread(Collider2D area, int seed, bool fill)
    {
        while (Open.Count > 0 && !Full)
        {
            int pi = Open.Dequeue();
            var p = _runs[pi];
            // 次の区間は先の口が開き始めてから這い出す。床下を潜った先は、潜りきって口が開いてから
            float start = p.Under ? p.HoleFrom + HoleSec * 0.5f : p.Start + RunSec * NextAt;
            int h = Hash(seed, p.Depth, (int)(p.Tip.x * 8f), (int)(p.Tip.y * 8f));
            int side = (h & 1) == 0 ? 1 : 5;   // 先に試す隣の向き
            int want = fill ? 5 : (h >> 1) % 3 == 0 ? 1 : 2, got = 0;
            // 地上を這える向きを先に (同じ向き・隣 (左右の順は場所で変える)・その隣)。足りなければ同じ順で床下を潜る
            for (int pass = 0; pass < 2 && got < want; pass++)
                for (int k = 0; k < 5 && got < want; k++)
                {
                    // 来た向きへ戻る向きは試さない (前の区間に重なる)
                    int turn = k == 0 ? 0 : k == 1 ? side : k == 2 ? 6 - side : k == 3 ? side * 2 % 6 : (12 - side * 2) % 6;
                    int dir = (p.Dir + turn) % 6;
                    float at = start + 0.06f * got;
                    if (pass == 0 ? TryAdd(p.Tip, dir, p.Depth + 1, at, area, seed, pi) : TryUnder(p.Tip, dir, p.Depth + 1, at, area, seed, pi)) got++;
                }
        }
    }

    private bool Full => _surface >= MaxRuns || _runs.Count >= MaxAll;

    private bool TryAdd(Vector2 from, int dir, int depth, float start, Collider2D area, int seed, int parent)
    {
        if (Full) return false;
        var tip = from + Dir(dir) * RunLen;
        if (!Spaced(tip) || !Floor(tip) || !Bare(tip.x, tip.y) || !Covers(from, dir) || !HoleFits(tip)) return false;
        var mid = from + Dir(dir) * (RunLen * 0.5f);
        if (!area.OverlapPoint(tip) || !area.OverlapPoint(mid)) return false;
        if (PhysicsHelpers.AnythingBetween(from, tip, Constants.ShipOnlyMask, false)) return false;
        Add(new Run { From = from, Tip = tip, Dir = dir, Depth = depth, Start = start, HoleFrom = start + RunSec * HoleAt, Parent = parent }, seed);
        return true;
    }

    // 家具の下を床下で潜って、向こうの床に口を開けて出る。途中は部屋の範囲の中か歩ける床だけを通り、船の外の際へは出ない
    // (箱などの家具は壁と同じ当たり判定を持つので、壁の当たり判定では見ない。部屋どうしの間の壁は部屋の範囲の外にある)
    private bool TryUnder(Vector2 from, int dir, int depth, float start, Collider2D area, int seed, int parent)
    {
        if (Full || _noUnder) return false;
        var d = Dir(dir);
        float reach = 0f;   // ここまでは途中を確かめた
        for (float len = UnderMin; len <= UnderMax + 0.01f; len += UnderStep)
        {
            for (float s = reach + 0.2f; s < len; s += 0.2f)
            {
                var q = from + d * s;
                // 部屋の外は歩ける床だけ (芯が廊下にある時、戸口を通って部屋へ入る)。壁は部屋の外の歩けない所なので通らない
                if (Terrain.SolidMap.NearOutside(q.x, q.y) || !Floor(q) && !area.OverlapPoint(q)) return false;
                reach = s;
            }
            var tip = from + d * len;
            if (!Spaced(tip) || !Floor(tip) || !HoleFits(tip) || !area.OverlapPoint(tip)) continue;
            float travel = RunSec * len / RunLen / UnderSpeed;
            Add(new Run { From = from, Tip = tip, Dir = dir, Depth = depth, Under = true, Start = start, HoleFrom = start + travel, Parent = parent }, seed);
            _under++;
            return true;
        }
        return false;
    }

    private void Add(Run r, int seed)
    {
        int h = Hash(seed, 7, (int)(r.Tip.x * 8f), (int)(r.Tip.y * 8f));
        r.Kind = h % (HoleKinds * 2);
        r.HoleZ = DamageMap.FloorZ(r.Tip.x, r.Tip.y);
        Tips.Add(r.Tip);
        if (!r.Under) _surface++;
        if (r.Parent >= 0)
        {
            r.ParentRun = _runs[r.Parent];
            _runs[r.Parent].Kids++;
            if (!r.Under) _runs[r.Parent].SurfKids++;
        }
        _runs.Add(r);
        Open.Enqueue(_runs.Count - 1);
        if (r.Depth > _maxDepth) _maxDepth = r.Depth;
    }

    private static bool Spaced(Vector2 tip)
    {
        foreach (var q in Tips) if ((q - tip).sqrMagnitude < Spacing * Spacing) return false;
        return true;
    }

    // 芯の絵 (CreepArt・2.44 × 1.1 の根の結び目) が家具の絵に掛からない、at に一番近い所 (at から 1.2 まで)。無ければ at。
    // 芯は棺の下から出るが、棺が机の脇に出ると芯の根が机の天板に乗るので、棺のそばの床へ寄せる
    internal static Vector2 CoreSpot(Vector2 at, PlainShipRoom room)
    {
        if (!room || !room.roomArea) return at;
        CollectProps();
        var best = at;
        for (float r = 0f; r <= 1.21f; r += 0.2f)
        {
            int n = r <= 0f ? 1 : 12;
            for (int i = 0; i < n; i++)
            {
                float a = i * (Mathf.PI * 2f / 12f);
                var c = FxMath.V2(at.x + FxMath.Cos(a) * r, at.y + FxMath.Sin(a) * r * 0.8f);
                if (CoreFits(c) && room.roomArea.OverlapPoint(c)) { Props.Clear(); return c; }
            }
        }
        Props.Clear();
        return best;
    }

    private static bool CoreFits(Vector2 c)
    {
        if (!Bare(c.x, c.y) || !Floor(c)) return false;
        for (int ring = 1; ring <= 2; ring++)
        {
            float rx = 0.52f * ring, ry = 0.22f * ring;
            for (int i = 0; i < 12; i++)
            {
                float a = i * (Mathf.PI * 2f / 12f);
                float x = c.x + FxMath.Cos(a) * rx, y = c.y + FxMath.Sin(a) * ry;
                if (!Bare(x, y) || !Floor(FxMath.V2(x, y))) return false;
            }
        }
        return true;
    }

    // 区間の絵が覆う升が全部、見えている床の上か
    private static bool Covers(Vector2 from, int dir)
    {
        var foot = Foot[SheetOf[dir]];
        float sx = Flip[dir] ? -0.1f : 0.1f;
        for (int i = 0; i + 1 < foot.Length; i += 2)
        {
            float x = from.x + foot[i] * sx, y = from.y + foot[i + 1] * 0.1f;
            if (!Bare(x, y) || !Floor(FxMath.V2(x, y))) return false;
        }
        return true;
    }

    // 先の口 (縁の板とひびまで) が見えている床の上に収まるか
    private static bool HoleFits(Vector2 c)
    {
        for (int i = 0; i < 8; i++)
        {
            float a = i * (Mathf.PI / 4f);
            float x = c.x + FxMath.Cos(a) * HoleRx, y = c.y + FxMath.Sin(a) * HoleRy;
            if (!Bare(x, y) || !Floor(FxMath.V2(x, y))) return false;
        }
        return true;
    }

    // 家具の絵・壁の面の絵・ベントや台の上でないか
    private static bool Bare(float x, float y)
    {
        foreach (var p in Props)
        {
            float dx = p.x - x, dy = p.y - y;
            if (dx * dx + dy * dy < 0.4f * 0.4f) return false;
        }
        return FloorMask.VisibleFloor(x, y) ?? !StrainCracks.OnFurniture(x, y, 0.05f);
    }

    private static void CollectProps()
    {
        Props.Clear();
        var ship = ShipStatus.Instance;
        if (!ship) return;
        if (ship.AllVents != null) foreach (var v in ship.AllVents) if (v) Props.Add(v.transform.position);
        if (ship.AllConsoles != null) foreach (var c in ship.AllConsoles) if (c) Props.Add(c.transform.position);
    }

    // 床がある所 (部屋の範囲は船の外の宙まで含むので、床の島の上で、船の外の際でもない所)
    private static bool Floor(Vector2 p) => Terrain.SolidMap.IslandAt(p) != 0 && !Terrain.SolidMap.NearOutside(p.x, p.y);

    private static Vector2 Dir(int d)
    {
        float a = Ang[d] * Mathf.Deg2Rad;
        return new Vector2(Mathf.Cos(a), Mathf.Sin(a));
    }

    private static int Hash(int a, int b, int c, int d)
    {
        unchecked
        {
            int h = a * 73856093 ^ b * 19349663 ^ c * 83492791 ^ d * 2654435;
            return h & 0x7fffffff;
        }
    }

    internal string Stat() => $"{_core.Stat()} runs={_runs.Count} under={_under} depth={_maxDepth} moving={_moving}";
}
