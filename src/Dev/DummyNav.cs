using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Dev;

// ダミーの道案内。歩ける所の地図 (SolidMap) を 0.25 刻みの格子に間引き、壁から体の幅だけ離れた升をつないで探す。
// 壊れて変わった壁は数秒ごとに作り直して拾う。はしご・ジップライン・除染室は、頼まれた時だけつなぐ (BotLinks)。動く足場はつながりに入らない
internal static class DummyNav
{
    private const float Cell = 0.25f;
    private const float Clear = 0.2f;     // 壁から離す距離 (体の半径くらい)
    private const long RebuildMs = 5000;
    private static readonly int[] Di = { 1, -1, 0, 0, 1, 1, -1, -1 };
    private static readonly int[] Dj = { 0, 0, 1, -1, 1, -1, 1, -1 };

    // 細い階段 (幅 0.56 など) は、升の真ん中だけを見ると壁に近すぎて途切れる。真ん中が駄目な升は少しずらした点でも試し、通る点を覚える
    private const float Shift = Cell / 3f;
    private static byte[] _shift; // 0 = 真ん中・1〜8 = Di/Dj の向きへ Shift ずらした点
    private static float X(int k) => _ox + (k % _w + 0.5f) * Cell + (_shift[k] == 0 ? 0f : Di[_shift[k] - 1] * Shift);
    private static float Y(int k) => _oy + (k / _w + 0.5f) * Cell + (_shift[k] == 0 ? 0f : Dj[_shift[k] - 1] * Shift);

    private static bool[] _free;
    // 人が止まる物 (机などの家具・押せる家具・扉・瓦礫と設計台) も避けた升。地図 (SolidMap) は壁の線だけなので別に描く。
    // 当たり判定の無い物を歩かせる時 (ドッペルゲンガーの分身) に使う。作り直しは _free と同じ間隔で、頼まれた時だけ
    private static bool[] _freeSolid;
    private static int _solidGen = -1;
    private static long _solidMs;
    private static readonly int ObjectMask = Constants.ShipAndObjectsMask | 1 << 12; // 本編の船と物の層に家具 (机) の層を足す
    private static int[] _prev, _queue;
    private static int _w, _h, _gen = -1;
    private static float _ox, _oy;
    private static long _builtMs;
    private static readonly List<int> Cells = new();

    private static bool Ensure()
    {
        if (!SolidMap.Ensure()) return false;
        long now = Environment.TickCount64;
        if (_free != null && _gen == GameClock.TerrainGen && now - _builtMs < RebuildMs) return true;
        var o = SolidMap.Origin;
        _ox = o.x; _oy = o.y;
        _w = (int)(SolidMap.W / SolidMap.Ppu / Cell) + 1;
        _h = (int)(SolidMap.H / SolidMap.Ppu / Cell) + 1;
        int n = _w * _h;
        EnsureDisc();
        if (_free == null || _free.Length != n) { _free = new bool[n]; _shift = new byte[n]; _prev = new int[n]; _queue = new int[n]; }
        for (int j = 0; j < _h; j++)
        {
            float y = _oy + (j + 0.5f) * Cell;
            for (int i = 0; i < _w; i++)
            {
                float x = _ox + (i + 0.5f) * Cell;
                int k = j * _w + i;
                _shift[k] = 0;
                _free[k] = !SolidMap.Solid(x, y);
                if (_free[k] && !Settle(k, x, y)) _free[k] = Roomy(x, y);
            }
        }
        _gen = GameClock.TerrainGen;
        _builtMs = now;
        return true;
    }

    // 本編の体の当たりは半径 0.22 で、壁の当たりは地図の歩けない升より 0.06 ほど外まである。
    // 離せる距離は段で見る: 4 = 0.28 (どこにも触れない)・3 = 0.24・2 = 0.2 (かすめる)・1 = 0.14 (狭い戸口。擦りながら通る)・0 = それより近い
    private const float Wide = 0.28f, Mid = 0.24f, Tight = 0.14f;
    // 地図の升で、真ん中からのずれを近い順に (Wide まで)。壁は 1 升の線だけの所もあるので、飛び飛びの点でなく円の中を全部見る
    private static (int X, int Y, float R)[] _disc;
    private static float _discPpu;

    private static void EnsureDisc()
    {
        float ppu = SolidMap.Ppu;
        if (_disc != null && _discPpu == ppu) return;
        _discPpu = ppu;
        var list = new List<(int X, int Y, float R)>();
        int n = (int)(Wide * ppu) + 1;
        for (int y = -n; y <= n; y++)
        for (int x = -n; x <= n; x++)
        {
            float r = MathF.Sqrt(x * x + y * y) / ppu;
            if (r <= Wide) list.Add((x, y, r));
        }
        list.Sort((a, b) => a.R.CompareTo(b.R));
        _disc = list.ToArray();
    }

    private static int Room(float x, float y)
    {
        var open = SolidMap.OpenCells;
        int w = SolidMap.W, h = SolidMap.H;
        var o = SolidMap.Origin;
        int cx = (int)MathF.Floor((x - o.x) * _discPpu), cy = (int)MathF.Floor((y - o.y) * _discPpu);
        foreach (var (dx, dy, r) in _disc)
        {
            int px = cx + dx, py = cy + dy;
            if (px >= 0 && py >= 0 && px < w && py < h && open[py * w + px] != 0) continue;
            return r > Mid ? 3 : r > Clear ? 2 : r > Tight ? 1 : 0;
        }
        return 4;
    }

    // 升の中で、壁からいちばん離せる点を選ぶ (同じだけ離せるなら真ん中)。どこも近すぎれば false
    private static bool Settle(int k, float x, float y)
    {
        int best = Room(x, y);
        for (int d = 0; d < 8 && best < 4; d++)
        {
            int r = Room(x + Di[d] * Shift, y + Dj[d] * Shift);
            if (r <= best) continue;
            best = r;
            _shift[k] = (byte)(d + 1);
        }
        return best > 0;
    }

    // 角には触れるが、滑って通れる所 (前後左右は体の幅だけ空いている)
    private static bool Roomy(float x, float y)
    {
        float step = 1f / _discPpu;
        for (float r = 0f; r <= Clear; r += step)
            if (SolidMap.Solid(x + r, y) || SolidMap.Solid(x - r, y) || SolidMap.Solid(x, y + r) || SolidMap.Solid(x, y - r)) return false;
        return true;
    }

    // 人が止まる物を _free に重ねた升を作る (家具・扉・瓦礫の当たり判定の周り Clear まで)
    private static bool EnsureSolid()
    {
        if (!Ensure()) return false;
        if (_freeSolid != null && _freeSolid.Length == _free.Length && _solidGen == _gen && _solidMs == _builtMs) return true;
        var ship = ShipStatus.Instance;
        if (!ship) return false;
        if (_freeSolid == null || _freeSolid.Length != _free.Length) _freeSolid = new bool[_free.Length];
        Array.Copy(_free, _freeSolid, _free.Length);
        string shipName = FurnitureKinds.ShipName(ship);
        float cx = _ox + _w * Cell * 0.5f, cy = _oy + _h * Cell * 0.5f;
        float reach = MathF.Sqrt(_w * _w + _h * _h) * Cell * 0.5f + 1f;
        foreach (var c in Physics2D.OverlapCircleAll(FxMath.V2(cx, cy), reach, ObjectMask))
        {
            if (!c || c.isTrigger || !c.enabled) continue;
            var go = c.gameObject;
            // 壁の線は地図に入っている。地図が外す物 (押せる家具・扉・瓦礫と設計台) と、試合ごとに閉まる所が変わる電気室の仕切りだけを足す
            if (go.layer == 9 && !SolidMap.BlocksOnly(go.name) && !c.GetComponentInParent<OpenableDoor>() && !c.GetComponentInParent<StaticDoor>()
                && !FurnitureKinds.TryGet(c.transform, shipName, out _)) continue;
            var b = c.bounds;
            Vector3 mn = b.min, mx = b.max;
            int i0 = Math.Max(0, (int)MathF.Floor((mn.x - Clear - _ox) / Cell)), i1 = Math.Min(_w - 1, (int)MathF.Floor((mx.x + Clear - _ox) / Cell));
            int j0 = Math.Max(0, (int)MathF.Floor((mn.y - Clear - _oy) / Cell)), j1 = Math.Min(_h - 1, (int)MathF.Floor((mx.y + Clear - _oy) / Cell));
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    int k = j * _w + i;
                    if (!_freeSolid[k]) continue;
                    float x = X(k), y = Y(k);
                    if (!Hits(c, x, y)) continue;
                    // ずらした先だけが家具に当たるなら真ん中へ戻す
                    float mx0 = _ox + (i + 0.5f) * Cell, my0 = _oy + (j + 0.5f) * Cell;
                    if (_shift[k] != 0 && Roomy(mx0, my0) && !Hits(c, mx0, my0)) _shift[k] = 0;
                    else _freeSolid[k] = false;
                }
            }
        }
        _solidGen = _gen;
        _solidMs = _builtMs;
        return true;
    }

    private static bool Hits(Collider2D c, float x, float y) =>
        c.OverlapPoint(FxMath.V2(x, y)) || c.OverlapPoint(FxMath.V2(x + Clear, y)) || c.OverlapPoint(FxMath.V2(x - Clear, y))
        || c.OverlapPoint(FxMath.V2(x, y + Clear)) || c.OverlapPoint(FxMath.V2(x, y - Clear));

    // 点 (足元) が人の止まる物の中か。ドッペルゲンガーの入れ替わりの行き先を確かめる
    public static bool InsideObject(float x, float y)
    {
        foreach (var c in Physics2D.OverlapCircleAll(FxMath.V2(x, y), 0.05f, ObjectMask))
            if (c && !c.isTrigger && c.enabled) return true;
        return false;
    }

    // from から to への経路を世界座標の点の列で xs/ys へ (出発点は入れない・見通せる点は飛ばす)。届かなければ false。
    // solid = 人が止まる物 (家具・扉・瓦礫) も避ける (当たり判定の無い物を歩かせる時)
    public static bool Path(float fx, float fy, float tx, float ty, List<float> xs, List<float> ys, bool solid = false) =>
        Path(fx, fy, tx, ty, xs, ys, solid, null, out _);

    private static readonly Dictionary<int, int> Hops = new(); // つなぎで渡った先の升 → つなぎの番号

    // links を渡すと、歩いて越えられない所をつなぎで渡る道も探す。渡る道なら、xs/ys は最初のつなぎの手前まで・via にそのつなぎ
    public static bool Path(float fx, float fy, float tx, float ty, List<float> xs, List<float> ys, bool solid, List<BotLinks.Link> links, out BotLinks.Link via)
    {
        via = null;
        Hops.Clear();
        xs.Clear();
        ys.Clear();
        if (solid ? !EnsureSolid() : !Ensure()) return false;
        var free = solid ? _freeSolid : _free;
        int s = Nearest(free, fx, fy, 3), g = Nearest(free, tx, ty, 8);
        if (s < 0 || g < 0) return false;
        var a = new int[links?.Count ?? 0];
        for (int i = 0; i < a.Length; i++) a[i] = Nearest(free, links[i].From.x, links[i].From.y, 4);
        Array.Fill(_prev, -1);
        int head = 0, tail = 0;
        _queue[tail++] = s;
        _prev[s] = s;
        while (head < tail)
        {
            int c = _queue[head++];
            if (c == g) break;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != c) continue;
                int to = Nearest(free, links[i].To.x, links[i].To.y, 4);
                if (to < 0 || _prev[to] >= 0) continue;
                _prev[to] = c;
                Hops[to] = i;
                _queue[tail++] = to;
            }
            int ci = c % _w, cj = c / _w;
            for (int d = 0; d < 8; d++)
            {
                int ni = ci + Di[d], nj = cj + Dj[d];
                if (ni < 0 || nj < 0 || ni >= _w || nj >= _h) continue;
                int k = nj * _w + ni;
                if (!free[k] || _prev[k] >= 0) continue;
                // 斜めは角をすり抜けない
                if (d >= 4 && (!free[cj * _w + ni] || !free[nj * _w + ci])) continue;
                if (!Joined(c, k)) continue;
                _prev[k] = c;
                _queue[tail++] = k;
            }
        }
        if (_prev[g] < 0) return false;
        Cells.Clear();
        for (int c = g; c != s; c = _prev[c]) Cells.Add(c);
        Cells.Reverse();
        for (int i = 0; Hops.Count > 0 && i < Cells.Count; i++)
        {
            if (!Hops.TryGetValue(Cells[i], out int hop)) continue;
            via = links[hop];
            Cells.RemoveRange(i, Cells.Count - i);
            break;
        }
        int from = s;
        // 壁ぎわから出る時は、先に壁から離れる (角に触れたまま横へ歩くと引っ掛かる)
        if (_shift[s] != 0) { xs.Add(X(s)); ys.Add(Y(s)); }
        for (int i = 0; i < Cells.Count; i++)
        {
            int far = i;
            while (far + 1 < Cells.Count && Visible(free, from, Cells[far + 1])) far++;
            from = Cells[far];
            xs.Add(X(from));
            ys.Add(Y(from));
            i = far;
        }
        if (xs.Count == 0 && via == null) { xs.Add(X(g)); ys.Add(Y(g)); }
        return true;
    }

    // 隣どうしの升の間に薄い壁が挟まっていないか。ずらした点どうしは 0.4 ほど離れて、1 升の線の壁をまたげる
    private static bool Joined(int a, int b) =>
        (_shift[a] | _shift[b]) == 0 || Room((X(a) + X(b)) * 0.5f, (Y(a) + Y(b)) * 0.5f) > 0;

    // 点にいちばん近い通れる升 (r 升まで)
    private static int Nearest(bool[] free, float x, float y, int r)
    {
        int ci = (int)MathF.Floor((x - _ox) / Cell), cj = (int)MathF.Floor((y - _oy) / Cell);
        int best = -1, bestD = int.MaxValue;
        for (int dj = -r; dj <= r; dj++)
        for (int di = -r; di <= r; di++)
        {
            int i = ci + di, j = cj + dj;
            if (i < 0 || j < 0 || i >= _w || j >= _h || !free[j * _w + i]) continue;
            int d = di * di + dj * dj;
            if (d < bestD) { bestD = d; best = j * _w + i; }
        }
        return best;
    }

    // 2 升の間をまっすぐ歩けるか (半升ごとに、その線の上でも体が壁から離れているかを見る)
    private static bool Visible(bool[] free, int a, int b)
    {
        float ax = (X(a) - _ox) / Cell, ay = (Y(a) - _oy) / Cell, bx = (X(b) - _ox) / Cell, by = (Y(b) - _oy) / Cell;
        float dx = bx - ax, dy = by - ay;
        int steps = (int)(MathF.Sqrt(dx * dx + dy * dy) * 2f) + 1;
        for (int t = 1; t < steps; t++)
        {
            float f = (float)t / steps;
            float px = ax + dx * f, py = ay + dy * f;
            int k = (int)py * _w + (int)px;
            if (!free[k] || Room(_ox + px * Cell, _oy + py * Cell) < 4) return false;
        }
        return true;
    }
}
