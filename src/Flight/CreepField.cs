using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 部屋じゅうの床を覆う根 (芯 1 つ + 芯から外へ這い広がる根の区間)。芯は CreepArt、区間は立体で描いた「這う根」の 16 段
// (Resources/Icons/abyss_creep_run_{e,n,s}.png = 右へ・右上へ 40 度・右下へ 40 度。左向きは左右を返す)。
// 芯が床を割った後、区間が芯から外へ波のように次々に這い出し、部屋の範囲と歩ける床の中で枝分かれして広がる。
// 消える時は外の区間から芯へ向かって順に引っ込んで枯れる。
// 区間の置き方は部屋と芯の位置と床の様子から決まる (乱数も通信も使わない)。見た目だけの物で、台を止める判定には使わないので、
// 端末ごとの丸めや壊れた床の違いで形が少しずれてもよい。
internal sealed class CreepField
{
    private const int Frames = 16, Cols = 4, Rows = 4;
    private const float Ppu = 200f;
    internal const float RunLen = 1.8f;               // 区間の始めから先まで (画面の上の長さ)
    private const float RunSec = 0.42f;               // 1 区間が這いきるまで
    private const float NextAt = 0.7f;                // 前の区間がこれだけ這ったら次が出る
    private const float SpreadDelay = 0.9f;           // 芯が床を割ってから這い出すまで
    private const float WitherSec = 0.9f, WitherStep = 0.11f;
    private const int MaxRuns = 40;
    private const float Spacing = 1.05f;              // 区間の先どうしの最短の間 (重なって濃くならない)

    // 向きごとの絵: 1 コマの大きさ (単位) と、始めの点の位置 (左下から割合)。make_creep_run.py の run_meta.json
    private static readonly string[] Sheet = { "abyss_creep_run_e", "abyss_creep_run_n", "abyss_creep_run_s" };
    private static readonly float[] CellW = { 1.8f, 1.53f, 1.615f }, CellH = { 0.47f, 1.175f, 1.14f };
    private static readonly float[] StartX = { 0.0028f, 0.0198f, 0.158f }, StartY = { 0.4574f, 0.0081f, 1.0179f };
    // 画面の上の 6 つの向き (度): 絵の向き (0 = 右・1 = 右上・2 = 右下) と左右を返すか
    private static readonly float[] Ang = { 0f, 40f, 140f, 180f, 220f, 320f };
    private static readonly int[] SheetOf = { 0, 1, 1, 0, 2, 2 };
    private static readonly bool[] Flip = { false, false, true, true, true, false };

    private static readonly Sprite[][] _frames = new Sprite[3][];

    private sealed class Run
    {
        public Vector2 From;
        public int Dir, Depth;
        public float Start;        // 這い始める時刻 (Grow からの秒)
        public GameObject Go;
        public SpriteRenderer Sr;
        public int Shown = -1;
        public bool Done;          // 這いきった
    }

    private readonly CreepArt _core;
    private readonly List<Run> _runs = new();
    private readonly string _name;
    private float _from = -1f, _witherFrom = -1f;
    private int _maxDepth;
    private bool _moving;          // 区間が動いている (育ちきって止まった後は Tick がすぐ返る)

    internal CreepField(string name)
    {
        _name = name;
        _core = new CreepArt(name);
    }

    internal bool Active => _core.Active || _runs.Count > 0;

    internal static bool Ready => CreepArt.Ready && ButtonIcons.Has(Sheet[0]);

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
        foreach (var r in _runs) if (r.Go) Object.Destroy(r.Go);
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
            // 外の区間から順に、先から芯へ引っ込んで消える
            bool any = false;
            foreach (var r in _runs)
            {
                if (!r.Go) continue;
                float u = (now - _witherFrom - (_maxDepth - r.Depth) * WitherStep) / WitherSec;
                if (u <= 0f) { any = true; continue; }
                if (u >= 1f) { Object.Destroy(r.Go); r.Go = null; continue; }
                any = true;
                float grown = r.Shown < 0 ? 0f : (r.Shown + 1f) / Frames;
                Show(r, grown * (1f - u * u));
                float g = 1f - 0.45f * u;
                r.Sr.color = FxMath.Rgba(g, g * 0.95f, g * 0.92f, 1f - FxMath.Clamp01((u - 0.45f) / 0.55f));
            }
            if (!any) ClearRuns();
            return;
        }
        float t = now - _from - SpreadDelay;
        bool moving = false;
        foreach (var r in _runs)
        {
            if (r.Done) continue;
            float k = (t - r.Start) / RunSec;
            if (k <= 0f) { moving = true; continue; }
            if (!r.Go) Make(r);
            // 這い出す始めは速く、先へ行くほどゆっくり
            float g = FxMath.Clamp01(k);
            Show(r, 1f - (1f - g) * (1f - g));
            if (k >= 1f) r.Done = true; else moving = true;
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

    private void Make(Run r)
    {
        int s = SheetOf[r.Dir];
        if (_frames[s] == null || !_frames[s][0]) _frames[s] = ButtonIcons.Frames(Sheet[s], Frames, Ppu, Rows);
        if (_frames[s] == null) { r.Done = true; return; }
        bool flip = Flip[r.Dir];
        float w = CellW[s], h = CellH[s];
        // 絵の真ん中 = 始めの点から、絵の中の始めの点の位置を引いた所 (左右を返すなら横は逆)
        float cx = r.From.x + (flip ? 1f : -1f) * (StartX[s] - 0.5f) * w;
        float cy = r.From.y - (StartY[s] - 0.5f) * h;
        r.Go = FxRoot.New(_name + "Run");
        // 床を這う絵なので、上に立つ人より常に奥へ (絵の上端の高さで奥行きを決める)
        r.Go.transform.position = FxMath.V3(cx, cy, (cy + h * 0.5f) / 1000f + 0.0007f);
        r.Sr = r.Go.AddComponent<SpriteRenderer>();
        r.Sr.flipX = flip;
        r.Sr.enabled = false;
        RoleState.Match.Bind(r.Go);
    }

    // ---- 置き方 ----
    private static readonly List<Vector2> Tips = new();
    private static readonly Queue<int> Open = new();

    // 芯のまわりの 6 つの向きから始めて、区間の先から次の区間を伸ばす (同じ向き → 隣 → その隣の順に試し、2 本まで)。
    // 先と途中が部屋の範囲の中の床で、壁を突き抜けず、ほかの先から離れている時だけ置く (机などの家具の下へは潜ってよい)
    private void Plan(Vector2 core, Collider2D area, int seed)
    {
        Tips.Clear();
        Open.Clear();
        _maxDepth = 0;
        Tips.Add(core);
        for (int d = 0; d < 6; d++)
        {
            var dir = Dir(d);
            TryAdd(core + dir * 0.45f, d, 0, 0f, area);
        }
        while (Open.Count > 0 && _runs.Count < MaxRuns)
        {
            var p = _runs[Open.Dequeue()];
            var tip = p.From + Dir(p.Dir) * RunLen;
            float start = p.Start + RunSec * NextAt;
            int h = Hash(seed, p.Depth, (int)(tip.x * 8f), (int)(tip.y * 8f));
            int side = (h & 1) == 0 ? 1 : 5;   // 先に試す隣の向き
            int want = (h >> 1) % 3 == 0 ? 1 : 2, got = 0;
            for (int k = 0; k < 5 && got < want; k++)
            {
                // 同じ向き・隣 (左右の順は場所で変える)・その隣
                int turn = k == 0 ? 0 : k == 1 ? side : k == 2 ? 6 - side : k == 3 ? side * 2 % 6 : (12 - side * 2) % 6;
                if (TryAdd(tip, (p.Dir + turn) % 6, p.Depth + 1, start + 0.06f * got, area)) got++;
            }
        }
        Open.Clear();
        Tips.Clear();
    }

    private bool TryAdd(Vector2 from, int dir, int depth, float start, Collider2D area)
    {
        if (_runs.Count >= MaxRuns) return false;
        var tip = from + Dir(dir) * RunLen;
        var mid = from + Dir(dir) * (RunLen * 0.5f);
        if (!area.OverlapPoint(tip) || !area.OverlapPoint(mid) || !Floor(tip) || !Floor(mid)) return false;
        if (PhysicsHelpers.AnythingBetween(from, tip, Constants.ShipOnlyMask, false)) return false;
        foreach (var q in Tips) if ((q - tip).sqrMagnitude < Spacing * Spacing) return false;
        Tips.Add(tip);
        _runs.Add(new Run { From = from, Dir = dir, Depth = depth, Start = start });
        Open.Enqueue(_runs.Count - 1);
        if (depth > _maxDepth) _maxDepth = depth;
        return true;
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

    internal string Stat() => $"{_core.Stat()} runs={_runs.Count} depth={_maxDepth} moving={_moving}";
}
