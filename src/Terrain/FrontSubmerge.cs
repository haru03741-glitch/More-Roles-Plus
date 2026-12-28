using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 手前の絵 (機関・端末・壁の端末・柵など、クルーと同じ奥行きの帯にあって床の水より手前に描かれる動かない絵) の前面にも、壁の面と同じく水が這い上がる。
// 床の水はこの絵の下に描かれ (床マスクも絵の画素を床から抜いてある) ので、そのままでは水が絵の縁で止まる。扉と同じく水面の板 (水のシェーダの _Mode 3) を
// 絵ごとに子として重ね (クルーとの前後は絵と同じ)、列ごとの床の線から測った画面の高さが、その列の手前の水位より低い所を覆う。
// 床の線 = 絵の下で床マスクが床に変わる所 (床に立つ物は絵の下の縁・壁に掛かった物は壁の下の縁)。水位も列ごとに板の床の線のテクスチャの G に持つ
// (幅の広い絵は片側だけ水に浸かる)。影の中は家具と同じく写しを影の板の手前に置く
internal static partial class PropSim
{
    private const float FrontBandZ = 0.1f;   // |z| がこれ未満の絵 (クルーと同じ奥行きの帯) だけ。頭上の重ね絵 (壁の上面・吊り物) は下の縁が床でない
    private const float FrontLvlMax = 4f;     // 列ごとの水位の G = 255 (壁の面の高さの上限と同じくらい)
    private const float FrontFaceMax = 4f;    // 絵の下から床の線を探す距離 (壁に掛かった物は壁の面の高さぶん下に床がある)
    private const float FrontProbeNear = 0.15f, FrontProbeFar = 0.4f; // 水位を見る点の床の線からの距離 (絵の足元の升は当たり判定で水が入らないことがある)
    private const int FrontGatePts = 5;       // 板の無い絵が浸かったかを見る点の数 (絵の幅に並べる)
    private const int FrontPerTick = 64;      // 1 回 (100ms) に水位を見る絵の数
    private const int FrontMakePerTick = 2;   // 1 回に列を測る・板を作る絵の数 (一斉に水が来ても 1 回で作り切らない)
    private const long FrontCheckMs = 1000;   // 出している板の絵がまだ描かれているかを見る間隔
    private const float FrontTiltMax = 0.2f;  // 回転の sin がこれ以下の絵は回していない物として板を作る (約 11°)
    private const float FrontDrawn = 0.25f;   // 板が描く絵の不透明度 (床マスクを作る道具が絵の画素を床から抜く閾値と同じ)
    private const float RimH = 0.264f;        // 床の縁の手すりの横棒の上から柱の足 (床) までの高さ (武器庫・シールドの手すりの絵で 22 画素 × 拡大 1.2)
    private const float RimReach = 0.3f;      // 床の縁の手すりの水位を見る範囲 (絵の範囲から広げる幅)

    private sealed class FrontArt
    {
        public SpriteRenderer Sr;
        public Vector4 Box; // 絵の範囲 (x0, y0, x1, y1)。動かない絵なので集めた時に 1 回
        public float[] GateX = new float[FrontGatePts], GateY = new float[FrontGatePts]; // 浸かったかを見る床の線 (NaN = 無し)
        public float[] ColX, ColY; // 列ごとの床の線 (世界)。ColY が NaN の列は水を描かない
        public byte[] Px;          // 板の床の線のテクスチャ (RGBA32: R = 床の線の v・G = 水位)
        public Vector4 Range;      // 列の範囲 (u0, 1/du) と床の線の v の範囲 (v0, dv)
        public float VPerUnit;
        public Sunk S;
        public Prop Support;     // 机などの上に載った絵 (端末・ノート PC): 床の線は絵の下の縁・水位は天板から測る
        public bool Placed;      // 後から床に立てた物 (仕掛け壁): 床マスクに載っていないので床の線は絵の下の縁
        public bool Rim;         // 床の縁に立つ手すり (RimArt): 床の線は横棒の上から手すりの高さ下・水位は手すりの周りの床の升
        public RailMap Rail;     // 手すりの画素ごとの高さ (RailSubmerge.cs)。null = 列ごとの床の線
        public int[][] RailCells;
        public bool Drawn;       // 足場の絵に描き込まれた手すり: Sr は型だけで描かれない
        public bool Stand;       // 床の線が床マスクから引けない物 (Stands): 床の線は絵の下の縁・水位は絵の周りの床の升
        public bool Door;        // 扉の絵 (DoorRails.cs): 開け閉めで絵が替わるたびに表を選び直す
        public IntPtr DoorSp;
        public bool Failed, Off; // Off = 絵が今は描かれていない
        public long Checked;
    }

    private static readonly List<FrontArt> FrontArts = new();
    private static readonly List<(SpriteRenderer Sr, Vector4 Box)> FrontOver = new(); // 帯より手前の重ね絵 (地図のアニメ・壁の上面)。影の写しで抜くだけ
    private static int _frontGen = -1, _frontNext;
    private static readonly int LvlColsId = Shader.PropertyToID("_LvlCols"), LvlMaxId = Shader.PropertyToID("_LvlMax"), SilCutId = Shader.PropertyToID("_SilCut");

    private static bool _frontOff; // 確認用 (bridge `props front off`): 板を出さない (前の見え方と見比べる)

    private static void FrontSunk(long now)
    {
        if (_frontOff) { FrontSunkHideAll(); return; }
        if (_frontGen != GameClock.TerrainGen && !FrontCollect()) return;
        int made = 0;
        float full = WaterSim.Full;
        DoorFrontsTick();
        // 1 回に見る絵は FrontPerTick 枚まで (順番に回す)。絵は 1 マップに 100〜230 枚あり、全部を毎回見ると端末で 1ms を超える
        int count = FrontArts.Count, budget = Math.Min(count, FrontPerTick);
        if (count > 0) _frontNext %= count;
        for (int j = 0; j < budget; j++)
        {
            var a = FrontArts[(_frontNext + j) % count];
            if (a.Door && !DoorFrontReady(a)) continue;
            if (a.Failed) continue;
            var s = a.S;
            if (s != null && now - a.Checked >= FrontCheckMs)
            {
                // 絵が消えた・隠れた (壊れた壁と一緒に外れた等) 間は板も出さない
                a.Checked = now;
                var sr = a.Sr;
                if (!sr) { SunkHide(s); a.Failed = true; continue; }
                a.Off = !a.Drawn && !sr.enabled || !sr.gameObject.activeInHierarchy;
            }
            if (a.Off) { SunkHide(s); continue; }
            if (s == null || !s.Shown)
            {
                float gate = 0f;
                float supOver = a.Support != null ? SupportOver(a.Support) : 0f;
                if (a.Rim || a.Stand) gate = RimDepth(a, full);
                else
                    for (int i = 0; i < FrontGatePts; i++)
                        if (!float.IsNaN(a.GateY[i])) gate = Math.Max(gate, a.Support != null ? supOver : FrontDepth(a, a.GateX[i], a.GateY[i], full));
                if (gate < SunkShow) continue;
                if (s == null || !s.Go)
                {
                    if (made >= FrontMakePerTick) continue;
                    made++;
                    if (!FrontMake(a)) { a.Failed = true; continue; }
                    s = a.S;
                    a.Checked = now;
                }
            }
            // 列ごとの水位を G へ。前と 2 段以上違う列があれば書き直す (1 段の揺れでは書き直さない)
            var px = a.Px;
            bool dirty = false;
            float top = 0f;
            // 隣の列は同じ水の升を見ることが多い (升 0.25 単位に 64 列) ので、見る升が変わった時だけ引き直す
            if (a.Rail != null) top = RailLevels(a, full, ref dirty);
            int pk1 = -2, pk2 = -2;
            float pd = 0f;
            // 机の上の絵は載っている家具の天板の上の水の厚さ (列によらず 1 つ)。床に立つ絵は床の線のすぐ下の升
            float onTop = a.Rail != null ? 0f : a.Support != null ? SupportOver(a.Support) : a.Rim || a.Stand ? RimDepth(a, full) : 0f;
            for (int c = 0; c < BaseCols && a.Rail == null; c++)
            {
                float y = a.ColY[c];
                float d = 0f;
                if (!float.IsNaN(y))
                {
                    if (a.Support != null || a.Rim || a.Stand) d = onTop;
                    else
                    {
                        float x = a.ColX[c];
                        int k1 = WaterSim.CellOf(x, y - FrontProbeNear), k2 = WaterSim.CellOf(x, y - FrontProbeFar);
                        if (k1 != pk1 || k2 != pk2) { pd = Math.Max(WaterSim.DepthCell(k1), WaterSim.DepthCell(k2)) / full; pk1 = k1; pk2 = k2; }
                        d = pd;
                    }
                }
                top = Math.Max(top, d);
                int g = Math.Clamp((int)MathF.Round(d / FrontLvlMax * 255f), 0, 255);
                int old = px[c * 4 + 1];
                if (Math.Abs(g - old) >= 2 || (g == 0) != (old == 0)) { px[c * 4 + 1] = (byte)g; dirty = true; }
            }
            bool move = !(MathF.Abs(top - s.Lvl) < SunkStep); // 最初 (Lvl = NaN) も書く
            if (dirty || move || !s.Shown && top >= SunkShow)
            {
                // 板は絵の子なので、絵が壊れて消えると次の生存確認より先に板も消えている
                if (!s.Go) { s.Shown = false; a.Failed = true; continue; }
                // 隠す時も書いておく (次に出す時に列の差分が 0 で古い水位のまま出ない)
                if (dirty) FrontUpload(s.Base, px);
            }
            if (top < SunkShow) { SunkHide(s); continue; }
            if (!s.Shown)
            {
                s.Go.SetActive(true);
                s.Shown = true;
                _sunkAny = true;
                // 影の中は載っている机の板が絵の上まで覆うので、絵自身の写しは出さない (二重にかぶる)
                if (!SupportPlated(a.Support)) SunkShadow(s);
                if (s.OccDirty) FrontOcc(a);
            }
            if (!move) continue;
            s.Lvl = top;
            s.Block.SetFloat(LvlId, top);
            s.Sr.SetPropertyBlock(s.Block);
            if (s.Shadow) s.Shadow.SetPropertyBlock(s.Block);
        }
        _frontNext += budget;
    }

    // 床の線 (x, y) の手前の水の深さ (単位): 線のすぐ下と少し下の深い方
    private static float FrontDepth(FrontArt a, float x, float y, float full) => a.Support != null
        ? SupportOver(a.Support)
        : a.Rim || a.Stand ? RimDepth(a, full)
        : Math.Max(WaterSim.DepthAt(FxMath.V2(x, y - FrontProbeNear)), WaterSim.DepthAt(FxMath.V2(x, y - FrontProbeFar))) / full;

    // 床の縁の手すりの周りの水の深さ (単位): 絵の範囲を RimReach 広げた中の升の一番深い所。
    // 手すりの手前 (画面の下) は床下の穴で水の升が無く、水は手すりの後ろと横の床にある (穴へ落ちる水は描かない)
    private static float RimDepth(FrontArt a, float full)
    {
        var b = a.Box;
        float cell = WaterSim.Cell;
        int best = 0;
        for (float y = b.y - RimReach; y <= b.w + RimReach; y += cell)
            for (float x = b.x - RimReach; x <= b.z + RimReach; x += cell)
                best = Math.Max(best, WaterSim.DepthCell(WaterSim.CellOf(x, y)));
        return best / full;
    }

    // 床下の穴の縁に立つ手すり (Skeld の武器庫とシールド)。床マスクの床の線は穴の底を指すので使わない。
    // 人より手前の奥行き (頭上の重ね絵と同じ z) に置かれた物も、下の縁は床なので水面の板を付ける
    internal static bool RimArt(string sprite) => sprite is "weap_rail1" or "weap_rail2" or "weap_rail3"
        or "shields_rail1" or "shields_rail2" or "shields_rail3" or "shields_railtop";

    // 頭上の重ね絵の奥行きに置かれているが、壁の面に付いている物 (監視カメラ)
    private static bool WallHung(SpriteRenderer sr) => sr.sprite && sr.sprite.name.StartsWith("Cam_", StringComparison.Ordinal);

    // 壁の高い所に掛かっていて床に着いていない物 (監視カメラ・掛けたタオル)。横の壁に付いた物は絵の真下に床が見えるので、
    // 列ごとの床の線を絵の下の縁に置くと、浅い水でも宙の絵が濡れる。床の線は少なくとも HangH 下に置く
    private const float HangH = 0.5f;
    private static bool Hangs(string sprite) => sprite is "task_towelhang" || sprite.StartsWith("Cam_", StringComparison.Ordinal)
        || sprite.StartsWith("camo", StringComparison.Ordinal) || sprite.StartsWith("camera_", StringComparison.Ordinal);

    // 真下に床の画素が無い所に立つ物 (除染室のボタン = すぐ下が壁・通信室の机と生命維持室の配管 = 下が南の壁に隠れる)
    private static bool Stands(string sprite) => sprite is "decon-button" or "comms_deskbot" or "pipe2";

    // ジャングルの壁の塊 (大きさと奥行きがまちまちなので名前で拾う)。頭上に重なるかさは除く
    private static bool Bush(SpriteRenderer sr) => sr.enabled && sr.sprite && sr.sprite.name.StartsWith("mushchunk_", StringComparison.Ordinal) && !FrontExcluded(sr.sprite.name);

    // 水のタイルより奥にあるが、床マスクが床からも壁の面からも抜いている端末 (タイルの水が掛からないので自分の板が要る)
    private static bool MaskHole(SpriteRenderer sr, string ship, HashSet<int> roomIds, HashSet<int> skip)
    {
        if (!FloorMask.CoverArt(sr, ship, roomIds) || skip.Contains(sr.transform.GetInstanceID()) || FloorMask.AlwaysFloor(ship, sr.sprite.name) || FrontExcluded(sr.sprite.name)) return false;
        var b = sr.bounds;
        Vector3 mn = b.min, mx = b.max;
        var (floor, face) = FloorMask.Share(mn.x, mn.y, mx.x, mx.y);
        return floor + face < 0.3f;
    }

    // 試合の始めの準備 (TerrainWarm) から: 水が来る前に集めておく
    internal static void WarmFront()
    {
        try
        {
            // 板の更新が船の替わりで前の船の板を片付けるのと同じことを先に済ませる (後で片付けると集めた物も捨てて集め直す)
            if (GameClock.TerrainGen != _sunkGen) { SunkClear(); _sunkGen = GameClock.TerrainGen; }
            if (_frontGen != GameClock.TerrainGen) FrontCollect();
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"[PropSim] front warm: {e.Message}"); }
    }

    // 船の手前の絵を集め、浸かったかを見る点を測る (板と列は浸かってから)。船ごとに 1 回
    private static bool FrontCollect()
    {
        FrontSunkClear();
        var ship = ShipStatus.Instance;
        if (!ship || !DamageMap.Ready() || !FloorMask.Active) return false;
        _frontGen = GameClock.TerrainGen;
        FloorCovers.Ensure();
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        string shipName = ship.name.Replace("(Clone)", "");
        RailLoad(shipName);
        var roomIds = RoomIds();
        var skip = FrontSkip();
        RailFurniture(skip);
        var consoles = ConsoleArts(ship);
        int tiled = 0, turned = 0;
        foreach (var sr in ship.GetComponentsInChildren<SpriteRenderer>(false))
        {
            if (!sr) continue;
            var tr = sr.transform;
            float z = tr.position.z;
            if (sr.sprite && sr.drawMode == SpriteDrawMode.Simple && !sr.name.StartsWith("Mrp", StringComparison.Ordinal) && DoorSprite(sr.sprite.name))
            {
                DoorFrontAdd(sr);
                if (z <= -FrontBandZ && FloorMask.CoverArt(sr, shipName, roomIds) && !skip.Contains(tr.GetInstanceID()))
                {
                    var db = sr.bounds;
                    Vector3 dmn = db.min, dmx = db.max;
                    FrontOver.Add((sr, V4(dmn.x, dmn.y, dmx.x, dmx.y)));
                }
                continue;
            }
            if (z <= -FrontBandZ && !WallHung(sr))
            {
                if (!FloorMask.CoverArt(sr, shipName, roomIds) || skip.Contains(tr.GetInstanceID())) continue;
                var ob = sr.bounds;
                Vector3 omn = ob.min, omx = ob.max;
                FrontOver.Add((sr, V4(omn.x, omn.y, omx.x, omx.y)));
                // 床の縁の手すりは頭上の重ね絵として影の写しを抜いたまま、自分の板も付ける
                if (RimArt(sr.sprite.name) && sr.drawMode == SpriteDrawMode.Simple)
                    FrontArts.Add(new FrontArt { Sr = sr, Box = V4(omn.x, omn.y, omx.x, omx.y), Rim = true, Rail = RailOf(sr.sprite.name) });
                continue;
            }
            if (!FrontCover(sr, shipName, roomIds, skip) && !WallHung(sr) && !Bush(sr) && !(consoles.Contains(tr.GetInstanceID()) && MaskHole(sr, shipName, roomIds, skip))) continue;
            // 並べて描く絵は網目と描く形が違い、大きく回した絵は列が縦にならない。少し傾けた絵 (ゴミ捨てのレバー 8°) は
            // 回していない物として測る (列の位置のずれは高さ × sin で 0.1 単位ほど)
            if (sr.drawMode != SpriteDrawMode.Simple) { tiled++; continue; }
            var m = tr.localToWorldMatrix;
            // 傾きの sin (拡大縮小を除く)
            float sx = MathF.Sqrt(m.m00 * m.m00 + m.m10 * m.m10), sy = MathF.Sqrt(m.m01 * m.m01 + m.m11 * m.m11);
            if (sx < 1e-6f || sy < 1e-6f || MathF.Abs(m.m10) > FrontTiltMax * sx || MathF.Abs(m.m01) > FrontTiltMax * sy) { turned++; continue; }
            var b = sr.bounds;
            Vector3 mn = b.min, mx = b.max;
            var a = new FrontArt { Sr = sr, Box = V4(mn.x, mn.y, mx.x, mx.y), Rim = RimArt(sr.sprite.name), Rail = RailOf(sr.sprite.name), Stand = Stands(sr.sprite.name) };
            // 机の上に載るのは端末 (Console の絵)。床の影・壁の飾り・床の汚れは家具の足元に重なっても載ってはいない
            a.Support = consoles.Contains(tr.GetInstanceID()) ? SupportAt((mn.x + mx.x) * 0.5f, mn.y, null, (mx.x - mn.x) * 0.5f) : null;
            for (int i = 0; i < FrontGatePts; i++)
            {
                float x = mn.x + (i + 0.5f) / FrontGatePts * (mx.x - mn.x);
                a.GateX[i] = x;
                a.GateY[i] = a.Support != null ? mn.y : FloorMask.FloorLine(x, mn.y, mx.y - mn.y, FrontFaceMax);
            }
            FrontArts.Add(a);
        }
        RailReturn();
        RailDrawn(ship);
        if (_placedGen != GameClock.TerrainGen) Placed.Clear();
        foreach (var sr in Placed) AddPlaced(sr);
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Plugin.Logger.LogInfo($"[PropSim] front arts={FrontArts.Count} over={FrontOver.Count} tiled={tiled} turned={turned} ({ms:F1}ms)");
        return true;
    }

    // 後から床に立てた物の絵 (仕掛け壁)。手前の絵と同じく前面に水が這い上がる。船が替わったら忘れる
    private static readonly List<SpriteRenderer> Placed = new();
    private static int _placedGen = -1;

    internal static void AddFront(SpriteRenderer sr)
    {
        if (_placedGen != GameClock.TerrainGen) { _placedGen = GameClock.TerrainGen; Placed.Clear(); }
        Placed.Add(sr);
        if (_frontGen == GameClock.TerrainGen) AddPlaced(sr); // 集め終えた後に立った物はその場で足す (集める前なら FrontCollect が足す)
    }

    private static void AddPlaced(SpriteRenderer sr)
    {
        if (!sr || !sr.sprite) return;
        var b = sr.bounds;
        Vector3 mn = b.min, mx = b.max;
        var a = new FrontArt { Sr = sr, Box = V4(mn.x, mn.y, mx.x, mx.y), Placed = true };
        for (int i = 0; i < FrontGatePts; i++)
        {
            a.GateX[i] = mn.x + (i + 0.5f) / FrontGatePts * (mx.x - mn.x);
            a.GateY[i] = mn.y;
        }
        FrontArts.Add(a);
    }

    // 端末 (型の名前が Console で終わる部品) の持つ絵の Transform
    private static HashSet<int> ConsoleArts(ShipStatus ship)
    {
        var ids = new HashSet<int>();
        foreach (var mb in ship.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (!mb || !mb.GetIl2CppType().Name.EndsWith("Console", StringComparison.Ordinal)) continue;
            foreach (var sr in mb.GetComponentsInChildren<SpriteRenderer>(false))
                if (sr && !sr.name.StartsWith("Mrp", StringComparison.Ordinal)) ids.Add(sr.transform.GetInstanceID());
        }
        return ids;
    }

    private static HashSet<int> RoomIds()
    {
        var ids = new HashSet<int>();
        foreach (var r in DamageMap.RoomArts) if (r) ids.Add(r.GetInstanceID());
        return ids;
    }

    // 手前の絵にしない物の Transform: 高さの表に載った動かない家具 (Stills・家具の水面の板が覆う) と
    // 扉の絵 (除染室の扉など本編の扉でない物も・扉の板が閉じている間だけ覆う)
    internal static HashSet<int> FrontSkip()
    {
        if (!_ready) Ensure();
        var skip = new HashSet<int>();
        foreach (var p in Furnished) if (p.Tr) skip.Add(p.Tr.GetInstanceID());
        for (int i = 0, n = Decompression.DoorCount; i < n; i++)
            foreach (var d in WaterArt.DoorRenderers(i)) if (d) skip.Add(d.transform.GetInstanceID());
        return skip;
    }

    // 帯の外でも手前の絵にしない物 (頭上のケーブル・動く台・船外の印・扉の絵・中身の無い絵・ジャングルの壁の塊のうち人の頭上に重なるかさ)
    private static bool FrontExcluded(string sprite) =>
        sprite is "ZiplineCable" or "platform_bottom" or "platformpropeller" or "gearcomb" or "hull_mark1" or "hull_mark2" or "blank" or "balconyDoor" or "door_vert"
        || sprite.StartsWith("ElectircalDoor", StringComparison.Ordinal) || sprite.StartsWith("doorside", StringComparison.Ordinal)
        || sprite.StartsWith("mushchunk_", StringComparison.Ordinal) && sprite.EndsWith("overlay", StringComparison.Ordinal);

    // 手前の絵 (水面の板を付け、床マスクで床から抜く絵) か。クルーと同じ奥行きの帯 (|z| < FrontBandZ) の絵と、
    // 帯より奥でも掛かる水のタイルより手前に描かれる絵 (壁の端末・壁の飾り・床に立つ機械。部屋の絵が z 1〜8 にあるので多い)。
    // 頭上の重ね絵 (z <= -FrontBandZ) は入れない。床マスクを作る道具へ書き出す時 (floorexport) も同じ選び方
    internal static bool FrontCover(SpriteRenderer sr, string ship, HashSet<int> roomIds, HashSet<int> skip)
    {
        if (!FloorMask.CoverArt(sr, ship, roomIds) || skip.Contains(sr.transform.GetInstanceID())) return false;
        string name = sr.sprite.name;
        if (FloorMask.AlwaysFloor(ship, name) || FrontExcluded(name)) return false;
        float z = sr.transform.position.z;
        if (z <= -FrontBandZ) return false;
        if (z < FrontBandZ) return true;
        var b = sr.bounds;
        Vector3 mn = b.min, mx = b.max;
        return z < WaterArt.MaxTileZ(mn.x, mn.y, mx.x, mx.y);
    }

    // 列ごとの床の線を測って板を作る (隠したまま)。型の uv の列 (MeshBase と同じ BaseCols 列) ごとに、絵の一番下から床マスクで床の線を探す
    private static bool FrontMake(FrontArt a)
    {
        var sr = a.Sr;
        if (a.S != null) { PlateDestroy(a.S); a.S = null; }
        if (!sr || !sr.sprite) return false;
        var sp = sr.sprite;
        if (!UvMap(sp, out float au, out float bu, out float av, out float bv)) return false;
        var m = sr.transform.localToWorldMatrix;
        float fx = (sr.flipX ? -1f : 1f) * m.m00, fy = (sr.flipY ? -1f : 1f) * m.m11;
        if (MathF.Abs(fx) < 1e-6f || MathF.Abs(fy) < 1e-6f) return false;
        if (a.Rail != null && RailMake(a, sp, m, fx, fy, au, bu, av, bv)) return true;
        a.Rail = null;
        if (a.Drawn || a.Door) return false;
        bool down = fy < 0f;
        var bottom = MeshBase(sp.uv, sp.triangles, down, out var mr);
        if (bottom == null) return false;
        // 床の縁の手すりは横棒がどこでも床から同じ高さにある。床の線は列の上の縁から手すりの高さだけ下 (東西に走る所は柱の足・
        // 南北に走る所は横棒の真下の床)。列の下の縁は柱の間では横棒の下、南北の所では手すりの南の端で、床の線にならない
        var top = a.Rim ? MeshBase(sp.uv, sp.triangles, !down, out _) : null;
        if (a.Rim && top == null) return false;
        var b = sr.bounds;
        float yTop = b.max.y, hang = Hangs(sp.name) ? b.min.y - HangH : float.MaxValue;
        a.ColX = new float[BaseCols];
        a.ColY = new float[BaseCols];
        var vs = new float[BaseCols];
        float vLo = float.MaxValue, vHi = float.MinValue;
        float du = 1f / mr.y;
        for (int c = 0; c < BaseCols; c++)
        {
            float u = mr.x + (c + 0.5f) / BaseCols * du;
            float v = mr.z + bottom[c] / 255f * mr.w;
            // 型の uv → 絵の中の位置 → 世界 (回していない絵と少し傾けた絵だけなので軸ごと)
            float wx = m.m03 + fx * ((u - bu) / au);
            float wy = m.m13 + fy * ((v - bv) / av);
            // 床マスクに載っていない物 (机の上・後から立てた物・頭上の扱いで作った床の縁の手すり) は床の線を探さない
            float fl = a.Rim ? m.m13 + fy * ((mr.z + top[c] / 255f * mr.w - bv) / av) - RimH
                : a.Support != null || a.Placed || a.Stand ? wy : Math.Min(hang, FloorMask.FloorLine(wx, wy, Math.Max(yTop - wy, 0f), FrontFaceMax));
            a.ColX[c] = wx;
            a.ColY[c] = fl;
            vs[c] = float.NaN;
            if (float.IsNaN(fl)) continue;
            float fv = bv + av * ((fl - m.m13) / fy);
            vs[c] = fv;
            vLo = Math.Min(vLo, fv);
            vHi = Math.Max(vHi, fv);
        }
        if (vLo > vHi) return false;
        if (Hovers(sp.name)) Level(a, vs, m.m13, fy, av, bv, ref vLo, ref vHi);
        // 床の線の v の範囲は絵の v の範囲も含める (影の写しで抜く手前の絵の型も同じ範囲で uv を引く)。範囲が広がる分、線は 16 ビットで持つ
        vLo = Math.Min(vLo, mr.z);
        vHi = Math.Max(vHi, mr.z + mr.w);
        float dv = Math.Max(vHi - vLo, 1e-6f);
        a.Px = new byte[BaseCols * 4];
        float last = float.NaN;
        for (int c = 0; c < BaseCols; c++) if (!float.IsNaN(vs[c])) { last = vs[c]; break; }
        for (int c = 0; c < BaseCols; c++)
        {
            if (!float.IsNaN(vs[c])) last = vs[c];
            int q = Math.Clamp((int)MathF.Round((last - vLo) / dv * 65535f), 0, 65535);
            a.Px[c * 4] = (byte)(q >> 8);
            a.Px[c * 4 + 2] = (byte)q;
            a.Px[c * 4 + 3] = 255;
        }
        a.Range = V4(mr.x, mr.y, vLo, dv);
        a.VPerUnit = av / fy;

        var s = a.S = new Sunk();
        // 床の線は自前の 2 色のテクスチャで渡すので SunkPlate には渡さない
        SunkPlate(s, sr.transform, sp, FxMath.V3(0f, 0f, SunkFrontZ), FxMath.V3(1f, 1f, 1f), sr.flipX, sr.flipY, SpriteDrawMode.Simple, default, a.VPerUnit, vLo, null, default);
        // 端末の絵などは描く順番が上げてあり、z に関わらず順番 0 の板より手前に描かれて水を隠す
        int order = sr.sortingOrder, layer = sr.sortingLayerID;
        if (order != 0 || layer != 0) { s.Sr.sortingLayerID = layer; s.Sr.sortingOrder = order; }
        var tex = s.Base = new Texture2D(BaseCols, 1, TextureFormat.RGBA32, false) { name = "MrpSunkFront", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        FrontUpload(tex, a.Px);
        s.Block.SetTexture(BaseTexId, tex);
        // Android 版の MaterialPropertyBlock には SetVector が無いので 4 つの Float で渡す
        s.Block.SetFloat(BaseU0Id, a.Range.x);
        s.Block.SetFloat(BaseUsId, a.Range.y);
        s.Block.SetFloat(BaseV0Id, a.Range.z);
        s.Block.SetFloat(BaseVsId, a.Range.w);
        s.Block.SetFloat(BaseOnId, 1f);
        s.Block.SetFloat(LvlColsId, 1f);
        s.Block.SetFloat(LvlMaxId, FrontLvlMax);
        s.Block.SetFloat(SilCutId, FrontDrawn);
        s.Block.SetFloat(SilRId, 0f);
        s.Block.SetFloat(RiseId, 1f);
        s.Block.SetFloat(FaceHId, DoorFaceH);
        s.Block.SetFloat(CoverId, 0f);
        s.Range = a.Range;
        return true;
    }

    // 床から浮いて下に台や柱がある絵 (武器庫の的の画面・ミラのバルコニーのアンテナの皿・エアシップの監視モニター)。真下の床を列ごとに探すと、台やレバーに隠れた列だけ床が遠くなり、水際が四角く欠ける
    private static bool Hovers(string sprite) => sprite is "samplejars" or "balcony_WeaponsDish" or "task_cams" || sprite.StartsWith("camsscreensaver", StringComparison.Ordinal) || sprite.StartsWith("Mainframe-weaponmainframe", StringComparison.Ordinal);

    // 床の線を、列ごとの値に最も合う 1 本の直線にそろえる (傾き = 2 点の傾きの真ん中の値・高さ = 残りの真ん中の値)
    private static void Level(FrontArt a, float[] vs, float my, float fy, float av, float bv, ref float vLo, ref float vHi)
    {
        var xs = new List<int>();
        for (int c = 0; c < BaseCols; c++) if (!float.IsNaN(a.ColY[c])) xs.Add(c);
        if (xs.Count < 8) return;
        var k = new List<float>();
        for (int i = 0; i + xs.Count / 2 < xs.Count; i++) { int p = xs[i], q = xs[i + xs.Count / 2]; k.Add((a.ColY[q] - a.ColY[p]) / (q - p)); }
        k.Sort();
        float slope = k[k.Count / 2];
        k.Clear();
        foreach (int c in xs) k.Add(a.ColY[c] - slope * c);
        k.Sort();
        float at = k[k.Count / 2];
        vLo = float.MaxValue; vHi = float.MinValue;
        foreach (int c in xs)
        {
            a.ColY[c] = at + slope * c;
            vs[c] = bv + av * ((a.ColY[c] - my) / fy);
            vLo = Math.Min(vLo, vs[c]); vHi = Math.Max(vHi, vs[c]);
        }
    }

    // 影の中の写しは全部の絵より手前に出るので、重なった板の写しは水が二重になり、視界で手前の絵に隠れる所 (頭上の重ね絵・手前の家具) にも水が出る。
    // 頭上の重ね絵と手前の家具はその形を抜く。手前の絵同士は、手前の板の写しを奥の絵の形で抜いて奥の板に描かせる: 重なった列では
    // どちらも同じ床の線 (奥の絵の下から手前の絵を抜けた床) から測るので水の線は同じで、網目の形は絵より粗いので、手前 (柵) の形で抜くと
    // 柵の隙間から見える奥 (機関) の水まで消える。動かない絵なので、作るのは最初に出した時だけ
    private static void FrontOcc(FrontArt a)
    {
        var s = a.S;
        var r = a.Box;
        float z = a.Sr.transform.position.z;
        OccSrs.Clear();
        foreach (var f in FrontArts)
        {
            if (f == a || f.Failed || f.Off || f.Door && f.Rail == null) continue;
            var sr = f.Sr;
            var q = f.Box;
            if (!sr || q.z <= r.x || q.x >= r.z || q.w <= r.y || q.y >= r.w) continue;
            // 画素ごとの高さで沈む手すりは、手前の絵と水の線がそろわないので、手前の絵の形でも抜く
            if (a.Rail == null && sr.transform.position.z <= z) continue;
            OccSrs.Add(sr);
        }
        foreach (var (sr, q) in FrontOver)
            if (!ReferenceEquals(sr, a.Sr) && sr && sr.enabled && q.z > r.x && q.x < r.z && q.w > r.y && q.y < r.w && sr.gameObject.activeInHierarchy) OccSrs.Add(sr);
        FrontSprites(Rect.MinMaxRect(r.x, r.y, r.z, r.w), z, OccSrs);
        SunkOccFill(s);
    }

    // 確認用 (bridge `props front [x y r]`): 範囲に掛かる手前の絵の板の状態
    private static void FrontReport(string args, Action<string> reply)
    {
        var w = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (w.Length == 1 && (w[0] == "on" || w[0] == "off")) { _frontOff = w[0] == "off"; reply($"OK props front off={_frontOff}"); return; }
        if (w.Length == 1 && w[0] == "over")
        {
            foreach (var (sr, q) in FrontOver)
                reply($"FRONTOVER {(sr && sr.sprite ? sr.sprite.name : "?")} z={(sr ? sr.transform.position.z : 0f):0.####} box={q.x:0.##},{q.y:0.##}..{q.z:0.##},{q.w:0.##} rim={(sr && sr.sprite && RimArt(sr.sprite.name))}");
            reply($"OK props front over n={FrontOver.Count}");
            return;
        }
        if (w.Length == 1 && w[0] == "sup")
        {
            int ns = 0;
            foreach (var a in FrontArts)
            {
                if (a.Support == null) continue;
                ns++;
                reply($"FRONTSUP {(a.Sr && a.Sr.sprite ? a.Sr.sprite.name : "?")} box={a.Box.x:0.##},{a.Box.y:0.##}..{a.Box.z:0.##},{a.Box.w:0.##} sup={a.Support.Name}");
            }
            reply($"OK props front sup arts={ns} of {FrontArts.Count}");
            return;
        }
        bool near = w.Length >= 3;
        float x = near ? float.Parse(w[0], System.Globalization.CultureInfo.InvariantCulture) : 0f, y = near ? float.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture) : 0f;
        float r = near ? float.Parse(w[2], System.Globalization.CultureInfo.InvariantCulture) : 0f;
        int n = 0, shown = 0, failed = 0;
        float full = WaterSim.Full;
        foreach (var a in FrontArts)
        {
            n++;
            if (a.S != null && a.S.Shown) shown++;
            if (a.Failed) failed++;
            var q = a.Box;
            if (!near || q.z < x - r || q.x > x + r || q.w < y - r || q.y > y + r) continue;
            float gate = 0f;
            for (int i = 0; i < FrontGatePts; i++)
                if (!float.IsNaN(a.GateY[i])) gate = Math.Max(gate, FrontDepth(a, a.GateX[i], a.GateY[i], full));
            int cols = 0;
            if (a.ColY != null) foreach (var c in a.ColY) if (!float.IsNaN(c)) cols++;
            var sr = a.Sr;
            reply($"FRONT {(sr && sr.sprite ? sr.sprite.name : "?")} z={(sr ? sr.transform.position.z : 0f):0.####} box={q.x:0.##},{q.y:0.##}..{q.z:0.##},{q.w:0.##} gate={gate:0.###} cols={cols} plate={a.S != null} shown={a.S?.Shown} lvl={a.S?.Lvl:0.###} failed={a.Failed} off={a.Off} order={(sr ? sr.sortingOrder : 0)} sup={a.Support?.Name ?? "-"}");
        }
        reply($"OK props front arts={n} over={FrontOver.Count} shown={shown} failed={failed}");
    }

    // 確認用 (bridge `props tasks`): タスクなどの端末 (名前が Console で終わる部品) ごとに、絵が水にどう沈むか。
    // plate = 手前の絵の板 / furn = 家具の板 / DRY = 床マスクで抜かれて水より手前なのに板が無い (沈まない) /
    // FLAT = 水より奥で床マスクが床 (水が絵の上に平らに乗る) / under = 水より奥 / art = 自分の絵が無い (部屋の絵に描き込み)。
    // 範囲の床と壁の面の割合も出す。all でなければ沈み方のおかしい物 (front-other まで) だけ。
    // band = 端末に限らず、帯より奥なのに水のタイルより手前にある絵の一覧
    private static readonly string[] TaskRank = { "DRY", "FLAT", "plate-failed", "plate-unmade", "front-other", "under", "furn", "plate", "art" };
    private static void TaskReport(bool all, bool band, Action<string> reply)
    {
        var ship = ShipStatus.Instance;
        if (!ship || !DamageMap.Ready()) { reply("ERR props tasks no ship"); return; }
        if (_frontGen != GameClock.TerrainGen) FrontCollect();
        string shipName = ship.name.Replace("(Clone)", "");
        var roomIds = new HashSet<int>();
        foreach (var r in DamageMap.RoomArts) if (r) roomIds.Add(r.GetInstanceID());
        var front = new Dictionary<int, FrontArt>();
        foreach (var a in FrontArts) if (a.Sr) front[a.Sr.GetInstanceID()] = a;
        var furn = new HashSet<int>();
        foreach (var p in Furnished) if (p.Tr) furn.Add(p.Tr.GetInstanceID());
        if (band)
        {
            // 帯 (|z| < 0.1) より奥なのに水のタイルより手前にある絵 (床マスクの手前の絵にも板にも入らない)。Screens/taskband_<船>.txt へ。
            // walk = 絵の範囲のうち歩ける所の割合 (床に貼った絵はほぼ 1・当たり判定のある物や壁の絵は低い)
            int nb = 0;
            var tb = new System.Text.StringBuilder();
            SolidMap.Ensure();
            foreach (var sr in ship.GetComponentsInChildren<SpriteRenderer>(false))
            {
                if (!FloorMask.CoverArt(sr, shipName, roomIds)) continue;
                float z = sr.transform.position.z;
                if (z < FrontBandZ || furn.Contains(sr.transform.GetInstanceID())) continue;
                var b = sr.bounds;
                Vector3 mn = b.min, mx = b.max;
                float water = DamageMap.FrontZ(new Vector2((mn.x + mx.x) * 0.5f, (mn.y + mx.y) * 0.5f));
                water -= 0.0004f * DamageMap.ZScale(water);
                if (z >= water) continue;
                nb++;
                var (fl, fa) = FloorMask.Share(mn.x, mn.y, mx.x, mx.y);
                int walk = 0;
                for (int i = 0; i < 8; i++)
                    for (int j = 0; j < 8; j++)
                        if (!SolidMap.Solid(new Vector2(mn.x + (i + 0.5f) / 8f * (mx.x - mn.x), mn.y + (j + 0.5f) / 8f * (mx.y - mn.y)))) walk++;
                tb.Append($"BAND {sr.sprite.name} path={PathOf(sr.transform, ship.transform)} walk={walk / 64f:0.00} z={z:0.####} water={water:0.####} box={mn.x:0.##},{mn.y:0.##}..{mx.x:0.##},{mx.y:0.##} floor={fl:0.00} face={fa:0.00} console={(sr.GetComponentInParent<global::Console>() || sr.GetComponentInParent<SystemConsole>() ? 1 : 0)}\n");
            }
            string path = System.IO.Path.Combine(MoreRolesPlus.Bridge.TestBridge.ScreensDir, $"taskband_{shipName}.txt");
            System.IO.File.WriteAllText(path, tb.ToString());
            reply($"OK props tasks band n={nb} -> {path}");
            return;
        }
        var seen = new HashSet<int>();
        var counts = new Dictionary<string, int>();
        foreach (var mb in ship.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (!mb) continue;
            string type = mb.GetIl2CppType().Name;
            if (!type.EndsWith("Console", StringComparison.Ordinal) || !seen.Add(mb.gameObject.GetInstanceID())) continue;
            var pos = mb.transform.position;
            var sb = new System.Text.StringBuilder();
            sb.Append("TASK ").Append(type).Append(' ').Append(mb.name).Append(" at=").Append(pos.x.ToString("0.##")).Append(',').Append(pos.y.ToString("0.##"));
            string worst = "art";
            foreach (var sr in mb.GetComponentsInChildren<SpriteRenderer>(false))
            {
                if (!sr || !sr.enabled || !sr.sprite || sr.name.StartsWith("Mrp", StringComparison.Ordinal)) continue;
                var b = sr.bounds;
                Vector3 mn = b.min, mx = b.max;
                float z = sr.transform.position.z;
                // 掛かる水のタイルのうち一番奥 (FrontCover と同じ)
                float water = WaterArt.MaxTileZ(mn.x, mn.y, mx.x, mx.y);
                var (fl, fa) = FloorMask.Share(mn.x, mn.y, mx.x, mx.y);
                string st;
                if (front.TryGetValue(sr.GetInstanceID(), out var a)) st = a.Failed ? "plate-failed" : a.ColY == null ? "plate-unmade" : "plate";
                else if (furn.Contains(sr.transform.GetInstanceID())) st = "furn";
                else if (z >= water) st = fl > 0.5f ? "FLAT" : "under";
                else if (FloorMask.CoverArt(sr, shipName, roomIds)) st = "DRY";
                else st = "front-other";
                if (Array.IndexOf(TaskRank, st) < Array.IndexOf(TaskRank, worst)) worst = st;
                sb.Append(" | ").Append(sr.sprite.name).Append(" z=").Append(z.ToString("0.####")).Append(" water=").Append(water.ToString("0.####"))
                  .Append(' ').Append(st).Append(" floor=").Append(fl.ToString("0.00")).Append(" face=").Append(fa.ToString("0.00"));
                if (st == "DRY")
                {
                    var m = sr.transform.localToWorldMatrix;
                    sb.Append(" m01=").Append(m.m01.ToString("0.#####")).Append(" m10=").Append(m.m10.ToString("0.#####")).Append(" mode=").Append(sr.drawMode.ToString());
                }
            }
            if (worst == "art")
            {
                var (fl, fa) = FloorMask.Share(pos.x - 0.3f, pos.y - 0.3f, pos.x + 0.3f, pos.y + 0.3f);
                sb.Append(" | (no own art) floor=").Append(fl.ToString("0.00")).Append(" face=").Append(fa.ToString("0.00"));
            }
            counts[worst] = counts.TryGetValue(worst, out int c) ? c + 1 : 1;
            if (all || Array.IndexOf(TaskRank, worst) <= Array.IndexOf(TaskRank, "front-other")) reply(sb.Append(" => ").Append(worst).ToString());
        }
        var sum = new System.Text.StringBuilder("OK props tasks");
        foreach (var kv in counts) sum.Append(' ').Append(kv.Key).Append('=').Append(kv.Value);
        reply(sum.ToString());
    }

    private static string PathOf(Transform t, Transform root)
    {
        string p = t.name;
        for (var q = t.parent; q && q != root; q = q.parent) p = q.name + "/" + p;
        return p.Replace(' ', '_');
    }

    private static unsafe void FrontUpload(Texture2D tex, byte[] px)
    {
        if (!tex) return;
        fixed (byte* p = px) tex.LoadRawTextureData((IntPtr)p, px.Length);
        tex.Apply(false, false);
    }

    private static void FrontSunkHideAll()
    {
        foreach (var a in FrontArts) SunkHide(a.S);
    }

    private static void FrontSunkClear()
    {
        foreach (var a in FrontArts)
        {
            if (a.S != null) PlateDestroy(a.S);
            if (a.Drawn && a.Sr) UnityEngine.Object.Destroy(a.Sr.gameObject);
        }
        RailClear();
        FrontArts.Clear();
        DoorFronts.Clear();
        FrontOver.Clear();
        _frontGen = -1;
    }
}
