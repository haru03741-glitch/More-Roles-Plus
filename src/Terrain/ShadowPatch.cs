using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 視界の外 (影の中) でも壊れた所を壊れた見た目にする。
// 影の中に見えている船は、本編の影のカメラ (層 9〜12 を描く) が置き換えシェーダ (Hidden/LightCutaway) で描き直した絵で、
// 部屋の絵の損傷マスクも、穴の向こうの床やひびの板の切り抜きも効かない (壊れる前の壁とひびの板全体が見える)。
// そこで壊れた所の周りを、メインカメラと同じ描き方 (置き換え無し) で升ごとに焼き、損傷のある画素だけを残した絵を
// 層 10 (影のカメラだけが描き、メインカメラは描かない層) に部屋の絵のすぐ手前に置く。影のカメラはこれを普通の絵として描くので、
// 影の中の壊れた所が視界の中と同じに見える。視界の中では影の板が透けているので、この絵は見えない。
// 焼く見た目は影のカメラにそろえる: 本編の絵は影のカメラと同じ置き換えシェーダで描き (Polus の地面は影の中では暗く描かれるので、
// 普通に描くと壊れた所だけ明るく浮く)、何も無い所は影のカメラと同じ不透明の黒にする (透明にすると壊れる前の壁が透ける)。
// 止まった瓦礫 (層 0) は影のカメラに写らないので、型抜きの後に上から描き込む (止まるたびに少し待ってその升を焼き直す)。
// 焼いた絵は焼き先の RenderTexture のまま貼る。端末でアプリが裏へ回ると中身が消えるので、戻ったら焼き直す。
// 画面に掛からない升は見えないので、画面に入ってきた時に焼く。
internal static class ShadowPatch
{
    private const int PatchLayer = 10;      // 影のカメラだけが描く層
    private const int MaskLayer = 30;       // 型抜きの板 (本編もこの mod の他の所も使っていない層)
    private const int DebrisLayer = 29;     // 焼く間だけ止まった瓦礫を移す層 (同上)
    private const int OwnLayer = 28;        // 焼く間だけこの mod の船の絵を移す層 (同上)
    private const int FrontLayer = 27;      // 焼く間だけその手前の本編の絵を移す層 (同上)
    private const string ReplacementTag = "RenderType"; // 影のカメラの置き換えと同じ (RenderType ごとに置き換える)
    private const long SettleWaitMs = 1000; // 瓦礫が止まってから升を焼き直すまで (続けて止まる分をまとめる。400 だと爆発 1 回で升ごとに 3 回焼いていた)
    private const float Tile = 2f;          // 升の大きさ (世界単位)
    private const int Px = 128;             // 升の画素数 (影のカメラの描き先は 512 画素で画面の縦 6 単位ほど = 約 85 画素/単位なので、それより細かい)
    private const int MaxTiles = 96;        // 持つ升の上限 (1 枚 64KB)。超えたら古く焼いた順に捨てる
    private const int TilesPerFrame = 3;    // 1 フレームに焼く升の上限 (読み戻しは GPU を待つので、残りは次のフレームへ)
    private const double FrameBudgetMs = 4; // 1 フレームに焼きへ使う時間。1 升焼いてこれを超えたら残りは次のフレームへ
    private const int ShipLayers = (1 << 9) | (1 << 11) | (1 << 12); // 影のカメラが描く層のうち、層 10 (視界の形・この絵) を除いたもの

    // テスト用: false で焼かない (影の中で壊れる前の壁が見える、直す前の見え方と比べる)
    internal static bool Enabled = true;
    // 焼いた絵を Texture2D へ読み戻して持つか。読み戻しは GPU がそのフレームの描画を終えるまで待つので、端末の重い場面では
    // 1 升 15〜28ms かかる (実測)。普段は焼き先の RenderTexture をそのまま貼り、端末で画面が消えて中身が失われたら焼き直す
    internal static bool ReadBack;
    internal static int TileCount => Tiles.Count;
    internal static int BakedTotal { get; private set; }
    // 焼き 1 升の内訳 (手前の判定 / 船の絵 / 型抜き / 瓦礫 / 読み戻し / 絵と物の生成) の累計 ticks。bridge `shadowpatch` が avg を出す
    private static readonly long[] StageTicks = new long[7];
    private static int _stageN;
    internal static string Breakdown()
    {
        if (_stageN == 0) return "bakes=0";
        double k = 1000.0 / System.Diagnostics.Stopwatch.Frequency / _stageN;
        return $"bakes={_stageN} frontz={StageTicks[0] * k:0.00} new={StageTicks[6] * k:0.00} ship={StageTicks[1] * k:0.00} mask={StageTicks[2] * k:0.00} debris={StageTicks[3] * k:0.00} read={StageTicks[4] * k:0.00} make={StageTicks[5] * k:0.00}ms/升 spare={Spare.Count} made={SpareMade} miss={SpareMiss}";
    }
    internal static void ResetBreakdown() { Array.Clear(StageTicks, 0, StageTicks.Length); _stageN = 0; }
    private static long Stage(int i, long t) { long now = System.Diagnostics.Stopwatch.GetTimestamp(); StageTicks[i] += now - t; return now; }

    private sealed class Patch
    {
        public GameObject Go;
        public Texture2D Tex;       // 読み戻し版 (端末): 焼いた絵
        public Sprite Sp;
        public RenderTexture Rt;    // GPU 版 (PC): 焼き先をそのまま貼る (読み戻しの GPU 待ちが無い・焼き直しは同じ物へ描くだけ)
        public Material Mat;
        public long Order;
    }
    private static long _firstLateMs;
    private static Mesh _quad;
    private static Shader _patchShader;

    private static readonly Dictionary<(int, int), Patch> Tiles = new();
    private static readonly List<(int, int)> Dirty = new();
    private static readonly HashSet<(int, int)> DirtySet = new();
    private static readonly List<(int, int)> Late = new();
    private static readonly HashSet<(int, int)> LateSet = new();
    private static long _lastLateMs;
    // 船の層の描画物 (この mod の絵より手前の本編の絵を探す)。範囲 (bounds) はマップごとに 1 度読んで持つ (升ごとに全部読むと 1 升 0.5ms 級の呼び出し)
    private static readonly List<(Renderer R, float Z, int Id, float X0, float Y0, float X1, float Y1)> Candidates = new();
    private static readonly Dictionary<int, int> CandidateIndex = new(); // 描画物の id → Candidates の添字 (動いた家具の範囲を読み直す)
    private static readonly Dictionary<(int, int), float> NearZ = new(); // 升ごとの手前の z (部屋の絵は動かないので 1 度決めれば同じ)
    private static readonly List<SpriteRenderer> Own = new();
    private static readonly HashSet<int> OwnIds = new();
    private static readonly List<(GameObject Go, int Layer)> Moved = new();
    private static Shader _shadozer;
    private static Transform _candidatesShip;
    private static readonly List<GameObject> Debris = new();
    private static readonly List<int> DebrisLayers = new();
    private static Camera _cam;
    private static GameObject _mask;
    private static Material _maskMat;
    private static long _order;

    // 壊れた範囲 (中心と半径) に掛かる升を焼き直す予定に入れる
    public static void MarkDirty(Vector2 c, float r)
    {
        if (!Enabled) return;
        int x0 = (int)MathF.Floor((c.x - r) / Tile), x1 = (int)MathF.Floor((c.x + r) / Tile);
        int y0 = (int)MathF.Floor((c.y - r) / Tile), y1 = (int)MathF.Floor((c.y + r) / Tile);
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
            if (DirtySet.Add((ix, iy))) Dirty.Add((ix, iy));
        _idleFrames = 0; // 新しく壊れた所は待たずに画面の中か見る
    }

    // 四角に掛かる升のうち、もう焼いてある升だけを (瓦礫が落ち着いてから) 焼き直す予定に入れる (動いた小物の写り込みを直す)。
    // 焼いていない升は影のカメラが今の姿を描くので要らない (新しく焼くと上限で壊れた所の升を押し出す)
    public static void MarkBaked(float xMin, float yMin, float xMax, float yMax)
    {
        if (!Enabled || Tiles.Count == 0) return;
        int x0 = (int)MathF.Floor(xMin / Tile), x1 = (int)MathF.Floor(xMax / Tile);
        int y0 = (int)MathF.Floor(yMin / Tile), y1 = (int)MathF.Floor(yMax / Tile);
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
            if (Tiles.ContainsKey((ix, iy))) AddLate((ix, iy));
    }

    // 円に掛かる升を、瓦礫が落ち着いてから焼き直す予定に入れる (壊れた瞬間に要るものでない変化: 動いた家具・水漏れの管・固まった泡)
    public static void MarkDirtyLater(Vector2 c, float r)
    {
        if (!Enabled) return;
        int x0 = (int)MathF.Floor((c.x - r) / Tile), x1 = (int)MathF.Floor((c.x + r) / Tile);
        int y0 = (int)MathF.Floor((c.y - r) / Tile), y1 = (int)MathF.Floor((c.y + r) / Tile);
        for (int ix = x0; ix <= x1; ix++)
        for (int iy = y0; iy <= y1; iy++)
            AddLate((ix, iy));
    }

    private static void AddLate((int, int) key)
    {
        if (LateSet.Add(key))
        {
            Late.Add(key);
            if (Late.Count == 1) _firstLateMs = Environment.TickCount64; // 待ちの起点は最初の印だけ (同じ升を印し直しても延びない)
        }
        _lastLateMs = Environment.TickCount64;
    }

    // 瓦礫が止まった所の升を、少し待ってから焼き直す予定に入れる
    public static void MarkSettled(float x, float y)
    {
        if (!Enabled) return;
        AddLate(((int)MathF.Floor(x / Tile), (int)MathF.Floor(y / Tile)));
    }
    private const long SettleCapMs = 6000; // 止まる物が残っていても、これだけ経ったら焼く

    public static void Tick()
    {
        // 瓦礫が全部止まるまで待ってまとめて焼く (1 つ止まるたびに焼くと同じ升を何度も焼く)
        if (Late.Count > 0 && Environment.TickCount64 - _lastLateMs >= SettleWaitMs
            && (TerrainFx.LiveCount == 0 || Environment.TickCount64 - _firstLateMs >= SettleCapMs))
        {
            foreach (var key in Late) if (DirtySet.Add(key)) Dirty.Add(key);
            _idleFrames = 0;
            Late.Clear();
            LateSet.Clear();
        }
        // 端末で画面が消えて戻ると RenderTexture の中身が失われる → 焼いた升を全部焼き直す (画面に入った時に焼く)。
        // 端末の libunity には IsCreated が無いので、フレームの間が大きく空いた (裏へ回っていた) ことで知る
#if ANDROID
        long now = Environment.TickCount64;
        if (now - _lastTickMs > LostGapMs && Tiles.Count > 0 && !ReadBack) RebakeAll();
        _lastTickMs = now;
#else
        if ((++_lostPolls & 63) == 0 && Tiles.Count > 0) CheckLost();
#endif
        if (Dirty.Count == 0) { FillSpare(); return; }
        if (TerrainFx.HasDeferred) return; // 破壊の見た目 (ひびの板など) が次のフレームで出るのを待ってから焼く
        if (!Enabled || !DamageMap.ShipTransform || !EnsureCamera()) { Dirty.Clear(); DirtySet.Clear(); return; }
        // 画面 (と余白) に掛かる升だけ焼く。外の升は見えないので、画面に入ってきた時に焼く (遠くの火や水漏れで焼き直し続けない)
        bool all = _flushing;
        // 前に見た時に画面の中の升が無ければ、しばらく (IdleSkip フレーム) カメラを読まない (焼き待ちが画面の外に残り続けても毎フレームの呼び出しを増やさない)
        if (!all && _idleFrames > 0) { _idleFrames--; return; }
        float vx0 = 0f, vy0 = 0f, vx1 = 0f, vy1 = 0f;
        if (!all)
        {
            var main = Camera.main;
            if (!main) all = true;
            else
            {
                var cp = main.transform.position;
                float hh = main.orthographicSize, hw = hh * main.aspect;
                vx0 = cp.x - hw - ViewMargin; vx1 = cp.x + hw + ViewMargin;
                vy0 = cp.y - hh - ViewMargin; vy1 = cp.y + hh + ViewMargin;
            }
        }
        int n = 0;
        long t0 = 0;
        for (int i = 0; i < Dirty.Count && n < TilesPerFrame; i++)
        {
            var key = Dirty[i];
            if (!all && (key.Item1 * Tile > vx1 || (key.Item1 + 1) * Tile < vx0 || key.Item2 * Tile > vy1 || (key.Item2 + 1) * Tile < vy0)) continue;
            if (n == 0)
            {
                DamageMap.Flush(); // 焼く絵は今の損傷マスクで
                t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            Dirty.RemoveAt(i--);
            DirtySet.Remove(key);
            Bake(key);
            n++;
            if ((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > FrameBudgetMs) break;
        }
        if (n == 0) _idleFrames = IdleSkip;
    }

#if ANDROID
    private const long LostGapMs = 1000;
    private static long _lastTickMs;
#else
    private static int _lostPolls;
#endif
    internal static int Rebakes; // 中身が失われたとみて全部を焼き直した回数 (bridge `shadowpatch`)

#if !ANDROID
    private static void CheckLost()
    {
        // 失われる時は全部まとめてなので、1 升だけ見る
        foreach (var p in Tiles.Values)
        {
            if (p.Rt && !p.Rt.IsCreated()) RebakeAll();
            return;
        }
    }
#endif

    private static void RebakeAll()
    {
        Rebakes++;
        foreach (var key in Tiles.Keys) if (DirtySet.Add(key)) Dirty.Add(key);
        _idleFrames = 0;
    }

    private const int IdleSkip = 15;
    private static int _idleFrames;

    private const float ViewMargin = Tile; // 画面の外でも焼いておく幅 (歩いて入ってくる升を入る前に焼く)
    private static bool _flushing;
    internal static int PendingCount => Dirty.Count;

    // 溜まっている升を今すぐ全部焼く (テスト用)
    internal static int FlushAll()
    {
        int n = 0;
        _lastLateMs = 0;
        _flushing = true;
        try { while (Dirty.Count > 0 || Late.Count > 0) { n += Math.Min(TilesPerFrame, Dirty.Count + Late.Count); Tick(); } }
        finally { _flushing = false; }
        return n;
    }

    private static void Bake((int x, int y) key)
    {
        float x0 = key.x * Tile, y0 = key.y * Tile;
        var center = new Vector2(x0 + Tile * 0.5f, y0 + Tile * 0.5f);
        long st = System.Diagnostics.Stopwatch.GetTimestamp();
        // 部屋の絵とひびの板 (部屋の絵の 0.002 手前) より手前、手前の家具や扉より奥。升の四隅と真ん中でいちばん手前の部屋に合わせる。
        // 壁の上面の絵 (クルーより手前) も含める: 影のカメラはそれを壊れる前の形で描くので、その手前に置かないと影の中で壁が元に戻って見える
        if (!NearZ.TryGetValue(key, out float near))
        {
            near = DamageMap.FrontZ(center, true);
            near = Math.Min(near, DamageMap.FrontZ(new Vector2(x0, y0), true));
            near = Math.Min(near, DamageMap.FrontZ(new Vector2(x0 + Tile, y0), true));
            near = Math.Min(near, DamageMap.FrontZ(new Vector2(x0, y0 + Tile), true));
            near = Math.Min(near, DamageMap.FrontZ(new Vector2(x0 + Tile, y0 + Tile), true));
            NearZ[key] = near;
        }
        st = Stage(0, st);

        bool readBack = ReadBack;
        Patch spare = null;
        RenderTexture rt;
        Patch patch = null;
        if (readBack) rt = RenderTexture.GetTemporary(Px, Px, 0, RenderTextureFormat.ARGB32);
        else
        {
            Tiles.TryGetValue(key, out patch);
            if (patch != null && !patch.Rt) { Drop(patch); Tiles.Remove(key); patch = null; } // 読み戻し版で焼いた升
            if (patch == null)
            {
                patch = spare = TakeSpare();
                Tiles[key] = patch;
            }
            rt = patch.Rt;
        }
        st = Stage(6, st);
        var prev = RenderTexture.active;
        Texture2D tex = null;
        Sprite sp = null;
        try
        {
            RenderTexture.active = rt;
            GL.Clear(false, true, new Color(0f, 0f, 0f, 1f)); // 影のカメラの背景と同じ不透明の黒
            _cam.targetTexture = rt;
            _cam.transform.position = new Vector3(center.x, center.y, -100f);
            _cam.orthographicSize = Tile * 0.5f;
            _cam.aspect = 1f;
            // 1 回目: 船の絵を影のカメラと同じ見た目で。この mod の絵 (部屋の絵の穴・穴の向こうの床・ひび) だけメインカメラと同じ描き方
            RenderShip(new Rect(x0, y0, Tile, Tile));
            st = Stage(1, st);
            // 2 回目: 型抜きの板で、損傷の無い画素のアルファを 0 にする (色はそのまま)
            _mask.SetActive(true);
            _mask.transform.position = new Vector3(center.x, center.y, -50f);
            _cam.cullingMask = 1 << MaskLayer;
            _cam.Render();
            _mask.SetActive(false);
            st = Stage(2, st);
            // 3 回目: 止まった瓦礫を上から (型抜きの外にも描く)
            RenderDebris(new Rect(x0, y0, Tile, Tile));
            st = Stage(3, st);

            if (readBack)
            {
                RenderTexture.active = rt;
                tex = new Texture2D(Px, Px, TextureFormat.RGBA32, false) { name = "MrpShadowPatch", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                tex.ReadPixels(new Rect(0f, 0f, Px, Px), 0, 0, false);
                tex.Apply(false, true); // CPU 側の写しは捨てる
                st = Stage(4, st);
                sp = Sprite.Create(tex, new Rect(0f, 0f, Px, Px), new Vector2(0.5f, 0.5f), Px / Tile, 0, SpriteMeshType.FullRect);
                sp.name = "MrpShadowPatch";

                if (Tiles.TryGetValue(key, out var old)) Drop(old);
                var go = new GameObject("MrpShadowPatch") { layer = PatchLayer };
                go.transform.SetParent(DamageMap.ShipTransform, true); // 焼き直すたびに作り直すので DamageMap の片付けの一覧には入れない
                go.transform.position = new Vector3(center.x, center.y, near - 0.005f);
                go.transform.localScale = DamageMap.ShipLocalScale(1f, 1f, 1f);
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = sp;
                Tiles[key] = new Patch { Go = go, Tex = tex, Sp = sp, Order = _order++ };
            }
            else
            {
                st = Stage(4, st);
                if (spare != null) patch.Go.SetActive(true);
                patch.Go.transform.position = new Vector3(center.x, center.y, near - 0.005f);
                patch.Go.transform.localScale = DamageMap.ShipLocalScale(Tile, Tile, Tile);
                patch.Order = _order++;
            }
            BakedTotal++;
            Stage(5, st);
            _stageN++;
            if (Tiles.Count > MaxTiles) EvictOldest();
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"shadow patch bake failed: {e.Message}");
            if (sp) UnityEngine.Object.Destroy(sp);
            if (tex) UnityEngine.Object.Destroy(tex);
            if (_mask) _mask.SetActive(false);
            if (spare != null) { Tiles.Remove(key); Drop(spare); } // 初めて焼いた升は残さない (前に焼けた升は前の絵のまま)
        }
        finally
        {
            _cam.targetTexture = null;
            RenderTexture.active = prev;
            if (readBack) RenderTexture.ReleaseTemporary(rt);
        }
    }

    // ── 升の作り置き ──────────────────────────────
    // 新しい升の焼き先 (RenderTexture)・板・材質を作るのは端末で 1 升数 ms かかり、爆発の直後に 30 升ほどまとめて要る。
    // 焼く物が無いフレームに時間を決めて作っておき、使い終わった升 (古い順に捨てた升) も戻して使い回す
    private const int SpareTarget = 32;        // 作り置く数 (持つ升と合わせて MaxTiles まで)
    private const double SpareBudgetMs = 0.5;  // 1 フレームに作り置きへ使う時間
    private static readonly Stack<Patch> Spare = new();
    internal static int SpareMade, SpareMiss;

    private static void FillSpare()
    {
        if (ReadBack || !Enabled || Spare.Count >= SpareTarget || Tiles.Count + Spare.Count >= MaxTiles) return;
        if (!SolidMap.Valid || _spareFailGen == GameClock.TerrainGen) return; // 試合の外では Unity を呼ばない
        if (!DamageMap.ShipTransform || !EnsureCamera()) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        long budget = (long)(SpareBudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
        try
        {
            do
            {
                Spare.Push(MakePatch());
                SpareMade++;
            }
            while (Spare.Count < SpareTarget && Tiles.Count + Spare.Count < MaxTiles && System.Diagnostics.Stopwatch.GetTimestamp() - t0 < budget);
        }
        catch (Exception e)
        {
            _spareFailGen = GameClock.TerrainGen; // この船では作り置かない (焼く時にその場で作る)
            Plugin.Logger.LogWarning($"shadow patch spare failed: {e.Message}");
        }
    }
    private static int _spareFailGen = -1;

    private static Patch TakeSpare()
    {
        while (Spare.Count > 0)
        {
            var p = Spare.Pop();
            if (p.Go && p.Rt) return p;
            Drop(p); // 船ごと消えた板
        }
        SpareMiss++;
        return MakePatch();
    }

    // 升の板: 焼き先の RenderTexture を貼った四角 (SpriteRenderer は Texture2D しか貼れない)。影のカメラの置き換えは RenderType で決まるので見え方は Sprite と同じ。
    // 作った時は隠しておく (焼いた時に出す)
    private static Patch MakePatch()
    {
        var rt = new RenderTexture(Px, Px, 0, RenderTextureFormat.ARGB32) { name = "MrpShadowPatch", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        rt.Create();
        // 端末では中身を最初に描く時まで GPU 側の確保が遅れることがあるので、ここで 1 度消して確保させる
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        GL.Clear(false, true, new Color(0f, 0f, 0f, 1f));
        RenderTexture.active = prev;
        // 静的にだけ持つ網目はシーンの切り替えの後片付けで捨てられうるので、死んでいたら作り直す
        if (!_quad) _quad = MakeQuad();
        _patchShader ??= Shader.Find("Sprites/Default");
        var go = new GameObject("MrpShadowPatch") { layer = PatchLayer };
        go.SetActive(false);
        go.transform.SetParent(DamageMap.ShipTransform, true); // 升ごとに 1 つを使い回すので DamageMap の片付けの一覧には入れない
        go.AddComponent<MeshFilter>().sharedMesh = _quad;
        var mat = new Material(_patchShader) { name = "MrpShadowPatch", mainTexture = rt };
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        return new Patch { Go = go, Rt = rt, Mat = mat };
    }

    // 捨てる升を作り置きへ戻す (読み戻し版の升・作り置きが十分ある時は捨てる)
    private static void Release(Patch p)
    {
        if (p.Rt && p.Go && !p.Tex && Spare.Count < SpareTarget)
        {
            p.Go.SetActive(false);
            Spare.Push(p);
        }
        else Drop(p);
    }

    // 1 単位角の四角 (中心が原点・UV は左下 0,0)
    private static Mesh MakeQuad()
    {
        var m = new Mesh { name = "MrpShadowPatchQuad" };
        m.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(0.5f, -0.5f, 0f) };
        m.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
        m.triangles = new[] { 0, 1, 2, 2, 3, 0 };
        m.RecalculateBounds();
        m.hideFlags = HideFlags.HideAndDontSave;
        return m;
    }

    // 本編の絵は影のカメラの置き換えシェーダで描く (普通に描くと Polus の地面などが影の中より明るく出て、壊れた所だけ浮く)。
    // この mod の絵は置き換えると損傷マスクが効かないので普通に描き、その手前にある本編の絵 (家具・扉・壁の上面) はもう一度置き換えて描く
    // マップごとに 1 度: 船の層の描画物と z と範囲 (読むのに 10ms 級なので、爆発の時でなく準備の段で)
    private static void EnsureCandidates()
    {
        var ship = DamageMap.ShipTransform;
        if (_candidatesShip == ship || !ship) return;
        _candidatesShip = ship;
        Candidates.Clear();
        CandidateIndex.Clear();
        NearZ.Clear();
        foreach (var r in ship.GetComponentsInChildren<Renderer>(true))
        {
            if ((ShipLayers & (1 << r.gameObject.layer)) == 0) continue;
            var b = r.bounds;
            CandidateIndex[r.GetInstanceID()] = Candidates.Count;
            Candidates.Add((r, r.transform.position.z, r.GetInstanceID(), b.min.x, b.min.y, b.max.x, b.max.y));
        }
        var collab = UnityEngine.Object.FindObjectOfType<ShadowCollab>();
        var sc = collab && collab.ShadowCamera ? collab.ShadowCamera.GetComponent<ShadowCamera>() : null;
        _shadozer = sc ? sc.Shadozer : null;
        if (!_shadozer) Plugin.Logger.LogWarning("shadow patch: shadow camera replacement shader not found");
    }

    // 家具が動いた (PropSim): その描画物の範囲と z を読み直す (動いた先の升で手前の家具として描くため)
    public static void NoteMoved(Transform tr)
    {
        if (!Enabled || !tr || Candidates.Count == 0) return;
        foreach (var r in tr.GetComponentsInChildren<Renderer>(true))
        {
            if (!CandidateIndex.TryGetValue(r.GetInstanceID(), out int i)) continue;
            var b = r.bounds;
            var c = Candidates[i];
            Candidates[i] = (c.R, r.transform.position.z, c.Id, b.min.x, b.min.y, b.max.x, b.max.y);
        }
    }

    private static void RenderShip(Rect tile)
    {
        EnsureCandidates();

        Own.Clear();
        OwnIds.Clear();
        DamageMap.CollectOwnShipRenderers(Own);
        float ownNear = float.MaxValue;
        Moved.Clear();
        foreach (var sr in Own)
        {
            OwnIds.Add(sr.GetInstanceID());
            var b = sr.bounds;
            if (b.max.x < tile.xMin || b.min.x > tile.xMax || b.max.y < tile.yMin || b.min.y > tile.yMax) continue;
            var go = sr.gameObject;
            Moved.Add((go, go.layer));
            go.layer = OwnLayer;
            float z = sr.transform.position.z;
            if (z < ownNear) ownNear = z;
        }
        int ownCount = Moved.Count;
        try
        {
            // 本編の絵 (この mod の絵は層を移してあるので写らない)
            _cam.cullingMask = ShipLayers;
            Render(true);
            // この mod の絵
            if (ownCount > 0)
            {
                _cam.cullingMask = 1 << OwnLayer;
                Render(false);
                // その手前の本編の絵
                foreach (var (r, z, id, bx0, by0, bx1, by1) in Candidates)
                {
                    if (z >= ownNear || bx1 < tile.xMin || bx0 > tile.xMax || by1 < tile.yMin || by0 > tile.yMax) continue;
                    if (OwnIds.Contains(id) || !r) continue;
                    var go = r.gameObject;
                    Moved.Add((go, go.layer));
                    go.layer = FrontLayer;
                }
                if (Moved.Count > ownCount)
                {
                    _cam.cullingMask = 1 << FrontLayer;
                    Render(true);
                }
            }
        }
        finally
        {
            for (int i = Moved.Count - 1; i >= 0; i--)
                if (Moved[i].Go) Moved[i].Go.layer = Moved[i].Layer;
            Moved.Clear();
        }
    }

    private static void Render(bool asShadowCamera)
    {
        if (asShadowCamera && _shadozer) _cam.RenderWithShader(_shadozer, ReplacementTag);
        else _cam.Render();
    }

    private static void RenderDebris(Rect tile)
    {
        Debris.Clear();
        DamageMap.CollectCracks(Debris);
        RubbleBake.CollectSettled(Debris);
        WaterLeak.CollectPuddles(Debris);
        FurnitureLift.CollectLifted(Debris);
        FoamArt.CollectCured(Debris);
        DebrisLayers.Clear();
        int moved = 0;
        foreach (var go in Debris)
        {
            var sr = go.GetComponent<SpriteRenderer>();
            if (!sr) { DebrisLayers.Add(-1); continue; }
            var b = sr.bounds;
            if (b.max.x < tile.xMin || b.min.x > tile.xMax || b.max.y < tile.yMin || b.min.y > tile.yMax) { DebrisLayers.Add(-1); continue; }
            DebrisLayers.Add(go.layer);
            go.layer = DebrisLayer;
            moved++;
        }
        if (moved == 0) return;
        try
        {
            _cam.cullingMask = 1 << DebrisLayer;
            _cam.Render();
        }
        finally
        {
            for (int i = 0; i < Debris.Count; i++)
                if (DebrisLayers[i] >= 0 && Debris[i]) Debris[i].layer = DebrisLayers[i];
            Debris.Clear();
        }
    }

    private static void EvictOldest()
    {
        (int, int) oldest = default;
        long best = long.MaxValue;
        foreach (var kv in Tiles)
            if (kv.Value.Order < best) { best = kv.Value.Order; oldest = kv.Key; }
        if (best == long.MaxValue) return;
        Release(Tiles[oldest]);
        Tiles.Remove(oldest);
    }

    private static void Drop(Patch p)
    {
        if (p.Go) UnityEngine.Object.Destroy(p.Go);
        if (p.Sp) UnityEngine.Object.Destroy(p.Sp);
        if (p.Tex) UnityEngine.Object.Destroy(p.Tex);
        if (p.Mat) UnityEngine.Object.Destroy(p.Mat);
        if (p.Rt) { p.Rt.Release(); UnityEngine.Object.Destroy(p.Rt); }
    }

    internal static void Warm() { EnsureCamera(); EnsureCandidates(); }

    private static bool EnsureCamera()
    {
        if (_cam && _mask) return true;
        if (!MrpBundle.Ready) return false;
        if (!_cam)
        {
            var go = new GameObject("MrpShadowPatchCamera");
            UnityEngine.Object.DontDestroyOnLoad(go);
            _cam = go.AddComponent<Camera>();
            _cam.enabled = false;
            _cam.orthographic = true;
            _cam.clearFlags = CameraClearFlags.Nothing;
            _cam.nearClipPlane = 0.01f;
            _cam.farClipPlane = 200f;
            _cam.allowHDR = false;
            _cam.allowMSAA = false;
        }
        if (!_mask)
        {
            // 型抜き: 色は残し (Zero, One)、アルファは板の値を掛ける (Zero, SrcAlpha)
            _maskMat = new Material(MrpBundle.TerrainMaterial) { name = "MrpShadowMask" };
            _maskMat.SetFloat("_UseDamage", 6f);
            _maskMat.SetFloat("_SrcBlend", 0f);   // Zero
            _maskMat.SetFloat("_DstBlend", 1f);   // One
            _maskMat.SetFloat("_SrcBlendA", 0f);  // Zero
            _maskMat.SetFloat("_DstBlendA", 5f);  // SrcAlpha
            _maskMat.SetFloat("_MaskComp", 8f);   // Always
            _maskMat.SetFloat("_StencilPass", 0f); // Keep
            var white = new Texture2D(4, 4, TextureFormat.RGBA32, false) { name = "MrpShadowMaskTex", hideFlags = HideFlags.DontUnloadUnusedAsset };
            var px = new Color32[16];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
            white.SetPixels32(px);
            white.Apply(false, true);
            var sprite = Sprite.Create(white, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f), 4f / Tile, 0, SpriteMeshType.FullRect);
            sprite.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _mask = new GameObject("MrpShadowMask") { layer = MaskLayer };
            UnityEngine.Object.DontDestroyOnLoad(_mask);
            var sr = _mask.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            sr.sharedMaterial = _maskMat;
            _mask.SetActive(false);
        }
        return _cam && _mask;
    }

    // マップが変わった時
    public static void Clear()
    {
        foreach (var p in Tiles.Values) Drop(p);
        Tiles.Clear();
        while (Spare.Count > 0) Drop(Spare.Pop());
        Dirty.Clear();
        DirtySet.Clear();
        Late.Clear();
        LateSet.Clear();
        Candidates.Clear();
        CandidateIndex.Clear();
        NearZ.Clear();
        _candidatesShip = null;
        _shadozer = null;
        BakedTotal = 0;
    }
}
