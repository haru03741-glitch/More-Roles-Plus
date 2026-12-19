using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using MoreRolesPlus.Bridge;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 水を見せてよい床の画素の地図 (部屋の絵の画素ごとに 床 / 床でない)。
// 当たり判定の形は絵と合わない (壁は継ぎ目を塞ぐために太らせてあり、家具の当たり判定は絵より大きい・小さい) ので、
// 水の縁を部屋の絵そのものの床の画素で切る。地図は tools/make-floor-mask.py がゲームの絵から作る。
internal static class FloorMask
{
    private static readonly byte[] Magic = { (byte)'M', (byte)'R', (byte)'P', (byte)'F' };
    private const int Version = 4;
    private const float OriginTolerance = 0.01f;

    private static int _gen = -1;
    private static byte[] _bits;   // 1 画素 1 ビット (左下原点・行ごと・下位ビットから)
    private static byte[] _face;   // 壁の面 (床の真上に途切れず続く床でない絵の画素)。並びは _bits と同じ
    private static int _w, _h;
    private static float _ox, _oy, _ppu;
    internal static string Stats { get; private set; } = "none";
    internal static bool Off; // テスト用: マスクがあっても使わない (前の見え方と見比べる)
    internal static string AltDir; // テスト用: このフォルダの <船>.bin を埋め込みの代わりに読む (作り方を変えたマスクと見比べる)
    // テスト用: 持ち上げた家具の抜き (Dry) から、読んだままのマスクで床だった画素を外す (家具の当たり判定の中の隙間の床に水を残す)
    internal static bool KeepMaskFloor;
    private static byte[] _bits0; // 読んだままのマスク (跡の床を足す前)。KeepMaskFloor の時だけ持つ

    // 試合中に床になった所 (持ち上げた家具の跡)。マスクを読み直した時にも重ねる。
    // Dry = 跡にする前のマスクで床でなかった画素 (= 家具そのもの)。家具と一緒に動かして、今いる所を床でなくする
    // (影の中では家具の絵が水より手前に来ないので、マスクで抜かないと水が家具の上に乗る)
    private sealed class Patch
    {
        public Rect World; public bool[] Shape; public int N;
        public FurnitureLift.Lift Lift;
        public byte[] Dry; public int DX0, DY0, DW, DH; // マスクの画素の範囲 (左下 DX0, DY0 から DW×DH)
    }
    private static readonly List<Patch> Patches = new();
    private static int _patchGen = -1;

    // 今の船のマスクがあるか (無い・合わない時は今までどおり当たり判定で切る)
    internal static bool Active
    {
        get
        {
            Ensure();
            return _bits != null;
        }
    }

    private static void Ensure()
    {
        int gen = GameClock.TerrainGen;
        if (gen == _gen) return;
        _gen = gen;
        _bits = null;
        if (!GameClock.ShipAlive) { Stats = "no ship"; return; }
        var ship = ShipStatus.Instance;
        if (!ship) { Stats = "no ship"; return; }
        // 部屋の絵の指紋を取るには部屋の絵の一覧が要る。揃うまでは毎回やり直す (ファイルはまだ開かない)
        if (!DamageMap.Ready()) { _gen = -1; Stats = "waiting"; return; }
        string name = ship.name.Replace("(Clone)", "");
        try
        {
            using Stream s = AltDir != null ? File.OpenRead(Path.Combine(AltDir, name + ".bin"))
                : Assembly.GetExecutingAssembly().GetManifestResourceStream("MoreRolesPlus.Resources.FloorMasks." + name + ".bin");
            if (s == null) { Stats = $"{name}: none"; return; }
            using var br = new BinaryReader(s);
            var magic = br.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != Magic[0] || magic[1] != Magic[1] || magic[2] != Magic[2] || magic[3] != Magic[3]) { Stats = $"{name}: bad magic"; return; }
            int ver = br.ReadInt32();
            int w = br.ReadInt32(), h = br.ReadInt32();
            if (ver != Version) { Stats = $"{name}: version {ver}"; return; }
            float ox = br.ReadSingle(), oy = br.ReadSingle(), ppu = br.ReadSingle();
            uint sig = br.ReadUInt32();
            // 部屋の絵が作った時と違う (ゲームの更新で絵が変わった) なら使わない
            uint now = Signature(name);
            if (sig != now) { Stats = $"{name}: art changed {sig:x8}/{now:x8}"; return; }
            if (!SolidMap.Ensure() || MathF.Abs(SolidMap.BakedOrigin.x - ox) > OriginTolerance || MathF.Abs(SolidMap.BakedOrigin.y - oy) > OriginTolerance)
            {
                Stats = $"{name}: origin mismatch";
                return;
            }
            int lenBits = br.ReadInt32(), lenFace = br.ReadInt32();
            var bits = new byte[(w * h + 7) / 8];
            var face = new byte[bits.Length];
            if (!Inflate(br.ReadBytes(lenBits), bits) || !Inflate(br.ReadBytes(lenFace), face)) { Stats = $"{name}: short"; return; }
            if (MapFlip.Flipped)
            {
                MapFlip.FlipBitRows(bits, w, h);
                MapFlip.FlipBitRows(face, w, h);
                ox = MapFlip.GridOrigin(ox, w, ppu);
            }
            _bits = bits;
            _bits0 = KeepMaskFloor ? (byte[])bits.Clone() : null;
            _face = face;
            _w = w; _h = h; _ox = ox; _oy = oy; _ppu = ppu;
            if (_patchGen == gen) foreach (var p in Patches) Apply(p);
            Stats = $"{name}: {w}x{h} ppu={ppu:0.##}";
        }
        catch (Exception e)
        {
            Stats = $"{name}: {e.GetType().Name}";
            Plugin.Logger.LogError($"floor mask load failed: {e}");
        }
    }

    // 今の場面から作った地図を使う (確かめ用 floorlive apply)。並びは今の場面のまま (左右反転の船でも映し直さない)。次に船が変わるまで
    internal static void Install(byte[] bits, byte[] face, int w, int h, float ox, float oy, float ppu)
    {
        _gen = GameClock.TerrainGen;
        _bits = bits;
        _bits0 = KeepMaskFloor ? (byte[])bits.Clone() : null;
        _face = face;
        _w = w; _h = h; _ox = ox; _oy = oy; _ppu = ppu;
        if (_patchGen == _gen) foreach (var p in Patches) Apply(p);
        Stats = $"live: {w}x{h} ppu={ppu:0.##}";
    }

    private static bool Inflate(byte[] src, byte[] into)
    {
        using var z = new ZLibStream(new MemoryStream(src), CompressionMode.Decompress);
        int read = 0;
        while (read < into.Length)
        {
            int n = z.Read(into, read, into.Length - read);
            if (n <= 0) break;
            read += n;
        }
        return read == into.Length;
    }

    // 壁の面の画素の床からの高さ (FaceUnit 分の 1 単位・0..FaceTop)。床 = FaceFloor・どちらでもない = 255。並びと画素の位置は Fill と同じ。
    // 斜め上から見た絵では、床から高さ z の壁の画素は床の縁より画面で z だけ上にある。真下の床の画素までの距離がその高さ
    internal const float FaceUnit = 64f;
    internal const byte FaceTop = 253, FaceFloor = 254;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private unsafe struct FaceArgs
    {
        public byte* Bits; public byte* Face; public int W, H;
        public float Ox, Oy, Ppu;
        public float X, Y, Size; public int N;
        public byte* Into;
        public int Any;
    }

    internal static unsafe bool FaceHeights(float x, float y, float size, int n, byte[] into)
    {
        Ensure();
        if (_bits == null) return false;
        bool any;
        fixed (byte* b = _bits) fixed (byte* f = _face) fixed (byte* o = into)
        {
            var a = new FaceArgs { Bits = b, Face = f, W = _w, H = _h, Ox = _ox, Oy = _oy, Ppu = _ppu, X = x, Y = y, Size = size, N = n, Into = o };
            Native.MrpNative.FaceHeights(&a);
            any = a.Any != 0;
        }
        return any;
    }

    // 床マスクのビットと置き場 (C++ に渡す・読むだけ)。マスクが無ければ false
    internal static bool MaskBits(out byte[] bits, out int w, out int h, out float ox, out float oy, out float ppu)
    {
        Ensure();
        bits = _bits; w = _w; h = _h; ox = _ox; oy = _oy; ppu = _ppu;
        return _bits != null;
    }

    // 世界の四角 (x, y から size 四方) を n×n 画素で into へ (左下原点・床 = 255・マスクの外は床でない)。
    // 画素 0 と n - 1 は四角の端ちょうど (隣のタイルの端の画素と同じ所。シェーダは端の画素の真ん中から引く)。
    // 縁は 1, 4, 6, 4, 1 でならす: 1 画素 1 ビットの段がそのまま水の縁に出ないよう、シェーダが 128 の線を
    // 画素より細かく引ける値にする。ならしは周りの Blur 画素も読んでからなので、隣のタイルと縁がつながる
    private const int Blur = 2;

    // 作るのに読む地図 (床の地図・穴の地図・落ちる縁の地図) の写し。船が替わると地図ごと差し替わるので、
    // 作業スレッドで作る時は積んだ時に取っておいた物を読む (中身を書き換える所は作業スレッドの終わりを待つ)
    internal struct Source
    {
        public byte[] Bits; public int W, H; public float Ox, Oy, Ppu;
        public byte[] Holes; public int Hw, Hh; public float Hox, Hoy, Hppu;
        public byte[] Fall, Lip; public int Lw, Lh; public float Lox, Loy, Cell;
    }

    // 作り置きの作業場 (作業スレッドはメインと別の物を使う)
    internal sealed class Scratch
    {
        public byte[] Raw = Array.Empty<byte>();
        public ushort[] Row = Array.Empty<ushort>();
    }

    internal static Source Take()
    {
        var s = new Source { Bits = _bits, W = _w, H = _h, Ox = _ox, Oy = _oy, Ppu = _ppu };
        if (DamageMap.HoleMap(out var hp, out s.Hw, out s.Hh, out s.Hox, out s.Hoy, out s.Hppu) && DamageMap.CurrentGen != 0) s.Holes = hp;
        if (WaterSim.LipMaps(out var fall, out var lip, out s.Lw, out s.Lh, out s.Lox, out s.Loy, out s.Cell)) { s.Fall = fall; s.Lip = lip; }
        return s;
    }

    private static readonly Scratch MainScratch = new();

    internal static void Fill(float x, float y, float size, int n, byte[] into) => FillFrom(Take(), x, y, size, n, into, MainScratch, true);

    // moving = 動く床と持ち上げた家具も書く (メインの状態を読むのでメインだけ。作業スレッドはそれが掛からないタイルだけを作る)
    internal static unsafe void FillFrom(in Source s, float x, float y, float size, int n, byte[] into, Scratch sc, bool moving)
    {
        int m = n + Blur * 2;
        if (sc.Raw.Length < m * m) sc.Raw = new byte[m * m];
        if (sc.Row.Length < m * n) sc.Row = new ushort[m * n];
        float step = size / (n - 1);
        FillRawNative(s, x - step * Blur, y - step * Blur, step, m, sc.Raw, moving);
        fixed (byte* raw = sc.Raw) fixed (ushort* row = sc.Row) fixed (byte* o = into) Native.MrpNative.FloorBlur(raw, n, row, o);
    }

    // 動く床か持ち上げた家具が x, y から size 四方の床 (ならしの縁を含む) に掛かるか
    internal static bool MovingAt(float x, float y, float size, int n)
    {
        float step = size / (n - 1), x0 = x - step * Blur, y0 = y - step * Blur, s = step * (n - 1 + Blur * 2);
        if (WaterSim.PlatformTouches(x0, y0, s)) return true;
        if (_patchGen != GameClock.TerrainGen) return false;
        foreach (var p in Patches)
        {
            if (p.Lift == null || p.Dry == null) continue;
            // CutMoved と同じ範囲 (動いた先の中心から元の範囲の対角線の半分)
            var l = p.Lift;
            float rad = -l.PoseAng * (MathF.PI / 180f);
            var r = p.World;
            float hx = r.width * 0.5f, hy = r.height * 0.5f, half = MathF.Sqrt(hx * hx + hy * hy);
            float rcx = r.xMin + hx - l.PivotX, rcy = r.yMin + hy - l.PivotY;
            float mcx = l.PoseX + rcx * MathF.Cos(-rad) - rcy * MathF.Sin(-rad), mcy = l.PoseY + rcx * MathF.Sin(-rad) + rcy * MathF.Cos(-rad);
            if (!(mcx + half <= x0 || mcx - half >= x0 + s || mcy + half <= y0 || mcy - half >= y0 + s)) return true;
        }
        return false;
    }

    // 壁の絵が抜けた所 (穴の値がこれ以上) は床にする。シェーダは穴の値を割れ口のずらし込みで 128 前後で切って絵を抜く
    private const int HoleFloor = 128;

    // 床の地図と穴と縁は C++ で。動く床と持ち上げた家具はそのあと C# で
    private static unsafe void FillRawNative(in Source s, float x, float y, float wstep, int n, byte[] into, bool moving)
    {
        fixed (byte* bits = s.Bits) fixed (byte* o = into) fixed (byte* h = s.Holes)
            Native.MrpNative.FloorRaw(bits, s.W, s.H, s.Ox, s.Oy, s.Ppu, x, y, wstep, n, o, h, s.Hw, s.Hh, s.Hox, s.Hoy, s.Hppu, HoleFloor);
        if (s.Fall != null)
            fixed (byte* f = s.Fall) fixed (byte* l = s.Lip) fixed (byte* o = into) fixed (byte* mb = s.Bits)
                Native.MrpNative.FloorLips(f, l, s.Lw, s.Lh, s.Lox, s.Loy, s.Cell, x, y, wstep, n, o, mb, s.W, s.H, s.Ox, s.Oy, s.Ppu);
        if (!moving) return;
        // 床にするだけの書き込み (縁・動く床) は順番に依らない。床でなくする持ち上げた家具は最後
        WaterSim.StampPlatform(x, y, wstep, n, into);
        CutAllMoved(x, y, wstep, n, into);
    }

    private static void CutAllMoved(float x, float y, float wstep, int n, byte[] into)
    {
        if (_patchGen != GameClock.TerrainGen) return;
        foreach (var p in Patches) if (p.Lift != null && p.Dry != null) CutMoved(p, x, y, wstep, n, into);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private unsafe struct CutArgs
    {
        public byte* Into; public int N;
        public float X, Y, Step;
        public float Px0, Py0, Cx, Cy, Cs, Sn;
        public float Mcx, Mcy, Half;
        public float Ox, Oy, Ppu;
        public byte* Dry; public int Dx0, Dy0, Dw, Dh;
    }

    // 持ち上げた家具の今いる所 (元の所から回して動かした所) を床でなくする。画素 k の真ん中 = x + k × step
    private static unsafe void CutMoved(Patch p, float x, float y, float step, int n, byte[] into)
    {
        var l = p.Lift;
        float px0 = l.PivotX, py0 = l.PivotY, cx = l.PoseX, cy = l.PoseY;
        float rad = -l.PoseAng * (MathF.PI / 180f), cs = MathF.Cos(rad), sn = MathF.Sin(rad);
        // 動いた先の範囲 (回しても収まるよう元の範囲の対角線の半分で広げる)
        var r = p.World;
        float hx = r.width * 0.5f, hy = r.height * 0.5f, half = MathF.Sqrt(hx * hx + hy * hy);
        float rcx = r.xMin + hx - px0, rcy = r.yMin + hy - py0;
        float mcx = cx + rcx * MathF.Cos(-rad) - rcy * MathF.Sin(-rad), mcy = cy + rcx * MathF.Sin(-rad) + rcy * MathF.Cos(-rad);
        float size = step * (n - 1);
        if (mcx + half <= x || mcx - half >= x + size || mcy + half <= y || mcy - half >= y + size) return;
        fixed (byte* o = into) fixed (byte* d = p.Dry)
        {
            var a = new CutArgs
            {
                Into = o, N = n, X = x, Y = y, Step = step, Px0 = px0, Py0 = py0, Cx = cx, Cy = cy, Cs = cs, Sn = sn,
                Mcx = mcx, Mcy = mcy, Half = half, Ox = _ox, Oy = _oy, Ppu = _ppu, Dry = d, Dx0 = p.DX0, Dy0 = p.DY0, Dw = p.DW, Dh = p.DH,
            };
            Native.MrpNative.FloorCutMoved(&a);
        }
    }

    internal static float Ppu => _ppu;

    // 世界の四角 world を N×N に割った形 shape (左下原点・true = 床にする) の所を床にする (家具を持ち上げて跡が床になった)
    internal static void AddFloor(Rect world, bool[] shape, int n, FurnitureLift.Lift lift)
    {
        int gen = GameClock.TerrainGen;
        if (_patchGen != gen) { Patches.Clear(); _patchGen = gen; }
        var p = new Patch { World = world, Shape = shape, N = n, Lift = lift };
        Patches.Add(p);
        if (_bits != null && _gen == gen) Apply(p);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private unsafe struct PatchArgs
    {
        public byte* Bits; public int W;
        public int X0, Y0, X1, Y1;
        public float Ox, Oy, Ppu;
        public float RxMin, RyMin, Sx, Sy;
        public byte* Shape; public int N;
        public byte* Dry; public int Dw;
    }

    private static unsafe void Apply(Patch p)
    {
        WaterSim.EnsureIdle(); // 作業スレッドが床の地図を読んでいる間は書き換えない
        var r = p.World;
        int x0 = Math.Max(0, (int)MathF.Floor((r.xMin - _ox) * _ppu)), x1 = Math.Min(_w - 1, (int)MathF.Ceiling((r.xMax - _ox) * _ppu));
        int y0 = Math.Max(0, (int)MathF.Floor((r.yMin - _oy) * _ppu)), y1 = Math.Min(_h - 1, (int)MathF.Ceiling((r.yMax - _oy) * _ppu));
        float sx = p.N / r.width, sy = p.N / r.height;
        p.DX0 = x0; p.DY0 = y0; p.DW = Math.Max(0, x1 - x0 + 1); p.DH = Math.Max(0, y1 - y0 + 1);
        p.Dry = new byte[(p.DW * p.DH + 7) / 8];
        fixed (byte* b = _bits) fixed (bool* sh = p.Shape) fixed (byte* d = p.Dry)
        {
            var a = new PatchArgs
            {
                Bits = b, W = _w, X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, Ox = _ox, Oy = _oy, Ppu = _ppu,
                RxMin = r.xMin, RyMin = r.yMin, Sx = sx, Sy = sy, Shape = (byte*)sh, N = p.N, Dry = d, Dw = p.DW,
            };
            Native.MrpNative.FloorPatch(&a);
        }
        if (p.Lift?.FurnPx != null) DryFromPixels(p, x0, y0);
    }

    // 持ち上げた家具の跡で今いる所を抜く画素 (Dry) を、事前の床マスクでなく GPU の画素の見分け (家具の画素だけ) で決める。
    // 事前のマスクは家具の縁や落とす影を床に入れたり外したりして、切り抜きの絵・水面の板と食い違う (影の中で水が二重になる)
    private static void DryFromPixels(Patch p, int x0, int y0)
    {
        var r = p.World;
        var furn = p.Lift.FurnPx;
        int n = FurnitureLift.ClassPx;
        float sx = n / r.width, sy = n / r.height;
        Array.Clear(p.Dry, 0, p.Dry.Length);
        for (int dy = 0; dy < p.DH; dy++)
        {
            int cy = (int)MathF.Floor(((y0 + dy + 0.5f) / _ppu + _oy - r.yMin) * sy);
            if (cy < 0 || cy >= n) continue;
            for (int dx = 0; dx < p.DW; dx++)
            {
                int cx = (int)MathF.Floor(((x0 + dx + 0.5f) / _ppu + _ox - r.xMin) * sx);
                if (cx < 0 || cx >= n || !furn[cy * n + cx]) continue;
                if (_bits0 != null)
                {
                    int k = (y0 + dy) * _w + x0 + dx;
                    if ((_bits0[k >> 3] & (1 << (k & 7))) != 0) continue;
                }
                int d = dy * p.DW + dx;
                p.Dry[d >> 3] |= (byte)(1 << (d & 7));
            }
        }
    }

    // 部屋の絵のテクスチャ (名前・大きさ) の指紋。マスクを作った時と今のゲームの絵が同じかを見る。
    // 床の層 (z が BackZ 以上・空の絵より手前) だけを見る: 手前にはコマ送りで絵が替わる物 (機関室のエンジンなど) があり、
    // 床の層にもコマ送りの絵 (ファングルの原子炉) があるので、コマ送りの絵は外し、残りもテクスチャ単位で数える
    private const float SkyZ = 20f;
    private const int ShadowLayers = (1 << 10) | (1 << 11) | (1 << 13); // 視界を遮る層 (本編の Constants.ShadowMask と同じ)
    // 床の絵が z 1〜4 にある船 (tools/make-floor-mask.py の BACK_Z_SHIP と同じ表)。他は季節の飾り (z 1.07) を除くため 4
    internal static float BackZ(string ship) => ship is "PolusShip" or "FungleShip" ? 0.5f : 4f;

    // z に関わらず床の層に入れる絵 (ポーラスの武器庫と通信室は床と壁が 1 枚の絵で、クルーと同じ奥行きにある・ドロップシップの坂は FloorCovers)
    internal static bool AlwaysFloor(string ship, string sprite) => sprite is "room_weapon" or "room_broadcast" || FloorCovers.Is(ship, sprite);

    // 床の上に置かれた動かない絵 (家具・木・岩・屋外の茂みの塊・床より手前の部屋の絵) か。floorexport の covers (道具が床から抜く絵) と、
    // 手前の絵の水面の板 (PropSim) が同じ選び方を使う (ずれると、床から抜いたのに板が無い絵の上に影の中の水が乗る)。
    // 動く物 (流される小物・押される家具・扉) と通気口 (水の下へ沈める) は入れない。roomIds = 部屋の絵の一覧 (DamageMap.RoomArts) の InstanceID
    internal static bool CoverArt(SpriteRenderer sr, string ship, HashSet<int> roomIds)
    {
        if (!sr || !sr.enabled || !sr.sprite || sr.color.a < 0.25f) return false;
        float z = sr.transform.position.z;
        if ((z >= BackZ(ship) && roomIds.Contains(sr.GetInstanceID())) || z >= SkyZ || sr.name.StartsWith("Mrp", StringComparison.Ordinal)) return false;
        var bs = sr.bounds.size;
        if (bs.x > 20f || bs.y > 20f) return false;
        if (PropSim.MovableSprite(sr.sprite.name) || FurnitureKinds.TryGet(sr.transform, ship, out FurnitureKind _)) return false;
        return !sr.GetComponentInParent<OpenableDoor>() && !sr.GetComponentInParent<Vent>();
    }

    // 列 x の、点 y に一番近い「下が床・上が床でない」境目の y (床の上に立つ物・壁の面が床から立ち上がる線)。
    // y が床なら上へ up まで、床でなければ下へ down まで探す。マスクの外は床でない。見つからなければ NaN
    internal static float FloorLine(float x, float y, float up, float down)
    {
        Ensure();
        if (_bits == null) return float.NaN;
        int mx = (int)MathF.Floor((x - _ox) * _ppu), my = (int)MathF.Floor((y - _oy) * _ppu);
        if (mx < 0 || mx >= _w) return float.NaN;
        if (IsFloor(mx, my))
        {
            int end = my + (int)MathF.Ceiling(up * _ppu);
            for (int r = my + 1; r <= end; r++)
                if (!IsFloor(mx, r)) return _oy + r / _ppu;
        }
        else
        {
            int end = my - (int)MathF.Ceiling(down * _ppu);
            for (int r = my - 1; r >= end; r--)
                if (IsFloor(mx, r)) return _oy + (r + 1) / _ppu;
        }
        return float.NaN;
    }

    // その点に床の絵が見えているか (家具や壁の面の絵の上でない)。マスクの外は床でない。マスクが無ければ null
    internal static bool? VisibleFloor(float x, float y)
    {
        Ensure();
        if (_bits == null) return null;
        int mx = (int)MathF.Floor((x - _ox) * _ppu), my = (int)MathF.Floor((y - _oy) * _ppu);
        return mx >= 0 && mx < _w && IsFloor(mx, my);
    }

    // 確認用: 範囲 (x0, y0)-(x1, y1) のうち床の画素と壁の面の画素の割合 (8×8 点)。マスクが無ければ NaN
    internal static (float Floor, float Face) Share(float x0, float y0, float x1, float y1)
    {
        Ensure();
        if (_bits == null) return (float.NaN, float.NaN);
        int floor = 0, face = 0, n = 0;
        for (int i = 0; i < 8; i++)
            for (int j = 0; j < 8; j++)
            {
                int mx = (int)MathF.Floor((x0 + (i + 0.5f) / 8f * (x1 - x0) - _ox) * _ppu), my = (int)MathF.Floor((y0 + (j + 0.5f) / 8f * (y1 - y0) - _oy) * _ppu);
                if (mx < 0 || mx >= _w || my < 0 || my >= _h) continue;
                int k = my * _w + mx;
                n++;
                if ((_bits[k >> 3] & (1 << (k & 7))) != 0) floor++;
                else if (_face != null && (_face[k >> 3] & (1 << (k & 7))) != 0) face++;
            }
        return n == 0 ? (float.NaN, float.NaN) : ((float)floor / n, (float)face / n);
    }

    private static bool IsFloor(int mx, int my)
    {
        if (my < 0 || my >= _h) return false;
        int k = my * _w + mx;
        return (_bits[k >> 3] & (1 << (k & 7))) != 0;
    }

    internal static uint Signature(string ship)
    {
        float back = BackZ(ship);
        var keys = new HashSet<string>();
        foreach (var sr in DamageMap.RoomArts)
        {
            var sp = sr ? sr.sprite : null;
            if (!sp) continue;
            float z = sr.transform.position.z;
            if ((z < back && !AlwaysFloor(ship, sp.name)) || z >= SkyZ) continue;
            // コマ送りの絵はテクスチャ (シート) ごと替わることがある
            if (sr.GetComponent<PowerTools.SpriteAnim>() || sr.GetComponent<Animator>()) continue;
            var tex = sp.texture;
            if (tex) keys.Add($"{tex.name}|{tex.width}|{tex.height}");
        }
        var list = new List<string>(keys);
        list.Sort(string.CompareOrdinal);
        uint h = 2166136261;
        foreach (var k in list)
            foreach (byte b in Encoding.UTF8.GetBytes(k + ";"))
                h = (h ^ b) * 16777619;
        return h;
    }

    // マスクを作る道具 (tools/make-floor-mask.py) へ: 部屋の絵ごとの名前・絵の画素と世界座標の対応・前後 (z)、
    // 歩ける所の地図 (SolidMap)、家具の当たり判定を Screens/floor_<船>.json へ
    // 確認用: 試合ごとにくじで変わる船の作りを揃える (部品の指紋の台本で地図を作る前に呼ぶ)。
    // Airship = 電気室の壁の組み合わせを種 1 で引き直す (本編の乱数で引くので種を決めれば同じ形になる)
    private static string DigestFixMap()
    {
        var ship = ShipStatus.Instance;
        if (!ship) return "ERR native fixmap: no ship";
        var sb = new StringBuilder("OK native fixmap");
        if (ship.Systems.ContainsKey(SystemTypes.Decontamination))
        {
            var doors = ship.Systems[SystemTypes.Decontamination].TryCast<ElectricalDoors>();
            if (doors != null)
            {
                UnityEngine.Random.InitState(1);
                doors.Initialize();
                sb.Append(" electrical=reseeded");
            }
        }
        return sb.ToString();
    }

    // 確認用: 部品の指紋の台本に使う船ごとの点 (どれも船の作りだけで決まる)。
    // pour/fire = 番号の小さい順の通気口・wall = pour から 8 方向でいちばん近い壁・hull = 歩ける所から船外まで壁 1 枚で抜ける所のうち pour にいちばん近い所・breach = そこに開ける船外への口
    private static string DigestPoints()
    {
        var ship = ShipStatus.Instance;
        if (!ship) return "ERR native points: no ship";
        var vents = new List<Vent>();
        foreach (var v in ship.AllVents) if (v) vents.Add(v);
        vents.Sort((x, y) => x.Id.CompareTo(y.Id));
        if (vents.Count < 2) return "ERR native points: vents";
        Vector2 pour = vents[0].transform.position, fire = vents[vents.Count / 2].transform.position;
        var sb = new StringBuilder($"OK native points pour={TestBridge.F(pour.x)} {TestBridge.F(pour.y)} fire={TestBridge.F(fire.x)} {TestBridge.F(fire.y)}");

        float best = float.MaxValue; Vector2 wall = default;
        for (int d = 0; d < 8; d++)
        {
            float ang = d * MathF.PI / 4f;
            var dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
            foreach (var h in Physics2D.CircleCastAll(pour, 0.1f, dir, 6f, 1 << 9))
            {
                if (!h.collider || h.collider.isTrigger || h.distance >= best) continue;
                if (TerrainDamage.IsProtected(h.collider, h.point)) continue;
                best = h.distance; wall = h.point + dir * 0.1f;
            }
        }
        sb.Append(best == float.MaxValue ? " wall=none" : $" wall={TestBridge.F(wall.x)} {TestBridge.F(wall.y)}");

        if (!SolidMap.Valid || SolidMap.OutsideCells == null) return sb.Append(" hull=nomap").ToString();
        byte[] open = SolidMap.OpenCells, outside = SolidMap.OutsideCells;
        int w = SolidMap.W, h2 = SolidMap.H, reach = (int)(2f * SolidMap.Ppu);
        float ppu = SolidMap.Ppu;
        Vector2 org = SolidMap.Origin;
        int px = (int)((pour.x - org.x) * ppu), py = (int)((pour.y - org.y) * ppu);
        long bestD = long.MaxValue;
        float wallX = 0f, wallY = 0f;
        int wallD = 0;
        int[] dx = { 1, -1, 0, 0 }, dy = { 0, 0, 1, -1 };
        for (int y = 1; y < h2 - 1; y++)
        for (int x = 1; x < w - 1; x++)
        {
            if (open[y * w + x] == 0) continue;
            long dd = (long)(x - px) * (x - px) + (long)(y - py) * (y - py);
            if (dd >= bestD) continue;
            for (int d = 0; d < 4; d++)
            {
                // 歩ける所から壁を抜けて船外に着く (途中に別の歩ける所が無い) なら、壁の真ん中が候補
                int s = 1, first = -1;
                for (; s <= reach; s++)
                {
                    int cx = x + dx[d] * s, cy = y + dy[d] * s;
                    if (cx < 0 || cy < 0 || cx >= w || cy >= h2) { s = reach + 1; break; }
                    int k = cy * w + cx;
                    if (open[k] != 0) { s = reach + 1; break; }
                    if (outside[k] == 1) break;
                    if (first < 0) first = s;
                }
                if (s > reach || first < 0) continue;
                bestD = dd;
                float mid = (first + s - 1) * 0.5f;
                wallX = org.x + (x + 0.5f + dx[d] * mid) / ppu;
                wallY = org.y + (y + 0.5f + dy[d] * mid) / ppu;
                wallD = d;
                break;
            }
        }
        if (bestD == long.MaxValue) return sb.Append(" hull=none").ToString();
        // 船外への口 (decomp breach に渡す): 壁の真ん中を通り、抜ける向きに直交する長さ 0.7 の線
        float ex = wallD < 2 ? 0f : 0.35f, ey = wallD < 2 ? 0.35f : 0f;
        return sb.Append($" hull={TestBridge.F(wallX)} {TestBridge.F(wallY)} breach={TestBridge.F(wallX - ex)} {TestBridge.F(wallY - ey)} {TestBridge.F(wallX + ex)} {TestBridge.F(wallY + ey)}").ToString();
    }

    internal static void Register()
    {
        FloorCapture.Register();
        FloorLive.Register();
        TestBridge.Register("floormask", "[on|off | load <フォルダ>|none | keep on|off] 水の床マスク (部屋の絵の床の画素で水を切る) の状態 / テスト用に切り替える (次に描き直したタイルから)・load = そのフォルダの <船>.bin を読む・keep = 持ち上げた家具の抜きからマスクの床を外す", (args, reply) =>
        {
            string a = args.Trim();
            if (a.StartsWith("load ", StringComparison.Ordinal))
            {
                string dir = a.Substring(5).Trim();
                AltDir = dir is "none" or "" ? null : dir;
                _gen = -1;
                WaterArt.FloorMaskToggled();
            }
            else if (a is "keep on" or "keep off")
            {
                KeepMaskFloor = a == "keep on";
                _gen = -1;
                Ensure();
                if (_patchGen == GameClock.TerrainGen) foreach (var p in Patches) WaterArt.FloorChanged(p.World);
                WaterArt.FloorMaskToggled();
                reply($"OK floormask keep={KeepMaskFloor} patches={(_patchGen == GameClock.TerrainGen ? Patches.Count : 0)}");
                return;
            }
            else if (a.Length > 0)
            {
                Off = a == "off";
                WaterArt.FloorMaskToggled();
            }
            reply($"OK floormask active={Active} off={Off} {Stats}");
        });
        TestBridge.Register("native", "[async [on|off] | digest [on|off|reset|step n] | capture [on name [perPart] [every]|off] | points | walls | fixmap] C++ の部品の状態 / async off = 水の小刻みをその場で回す (既定は作業スレッド)", (args, reply) =>
        {
            var a = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool on = Native.MrpNative.Loaded;
            if (a.Length > 0 && a[0] == "async")
            {
                TerrainStep.Settle();
                if (a.Length > 1) Native.MrpNative.Async = a[1] == "on";
                reply($"OK native async={Native.MrpNative.Async}");
                return;
            }
            if (a.Length > 0 && a[0] == "points") { reply(DigestPoints()); return; }
            if (a.Length > 0 && a[0] == "walls") { reply(SolidMap.DescribeWalls()); return; }
            if (a.Length > 0 && a[0] == "fixmap") { reply(DigestFixMap()); return; }
            if (a.Length > 0 && a[0] == "digest")
            {
                if (!on) { reply("ERR native digest: not loaded"); return; }
                if (a.Length > 1 && a[1] == "step")
                {
                    if (!Native.MrpNative.Digest || a.Length < 3 || !int.TryParse(a[2], out int steps)) { reply("ERR native digest step n (digest on first)"); return; }
                    reply($"OK native digest step={TerrainStep.Advance(steps)} water={WaterSim.Step}");
                    return;
                }
                if (a.Length > 1 && a[1] != "reset" && (a[1] == "on") != Native.MrpNative.Digest)
                {
                    TerrainStep.Settle();
                    Native.MrpNative.SetDigest(a[1] == "on");
                }
                if (a.Length > 1 && a[1] != "off" && Native.MrpNative.Digest) { TerrainStep.Settle(); Native.MrpNative.DigestReset(); }
                var d = Native.MrpNative.DigestRead();
                var sb = new System.Text.StringBuilder($"OK native digest={Native.MrpNative.Digest} async={Native.MrpNative.Async}");
                for (int i = 0; i < Native.MrpNative.DigestNames.Length; i++)
                    if (d[i * 3] != 0) sb.Append($" | {Native.MrpNative.DigestNames[i]} n={d[i * 3]} in={d[i * 3 + 1]:x16} out={d[i * 3 + 2]:x16}");
                reply(sb.ToString());
                return;
            }
            if (a.Length > 0 && a[0] == "capture")
            {
                // native capture on <name> [perPart] [every] / off: 指紋を取りながら部品の呼び出しを BepInEx/capture/<name>.cap へ書き出す (every 0 = 最初の 4 回と 2 の累乗回目)
                if (!on) { reply("ERR native capture: not loaded"); return; }
                TerrainStep.Settle();
                if (a.Length > 2 && a[1] == "on")
                {
                    string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "capture");
                    System.IO.Directory.CreateDirectory(dir);
                    string path = System.IO.Path.Combine(dir, a[2] + ".cap");
                    int perPart = a.Length > 3 && int.TryParse(a[3], out int pp) ? pp : 64;
                    int every = a.Length > 4 && int.TryParse(a[4], out int ev) ? ev : 0;
                    Native.MrpNative.SetDigest(true);
                    reply(Native.MrpNative.CaptureOpen(path, perPart, every) ? $"OK native capture on path={path} perPart={perPart} every={every}" : $"ERR native capture: cannot open {path}");
                    return;
                }
                if (a.Length > 1 && a[1] == "off") { long rec = Native.MrpNative.CaptureClose(out long dropped); reply($"OK native capture off records={rec} dropped={dropped} digest={Native.MrpNative.Digest}"); return; }
                reply("ERR native capture on <name> [perPart] [every] | off");
                return;
            }
            reply($"OK native on={on} {Native.MrpNative.Status}");
        });
        TestBridge.Register("floorexport", "水の床マスクを作る道具用に、部屋の絵の配置と歩ける所の地図を Screens/floor_<船>.json へ書き出す", (_, reply) =>
        {
            var ship = ShipStatus.Instance;
            if (!ship || !DamageMap.Ready() || !SolidMap.Ensure()) { reply("ERR floorexport not ready"); return; }
            FloorCovers.Ensure();
            var sb = new StringBuilder("{\n  \"ship\": \"").Append(ship.name).Append("\",\n  \"sig\": ").Append(Signature(ship.name.Replace("(Clone)", ""))).Append(",\n  \"rooms\": [\n");
            int n = 0, skipped = 0;
            var arts = DamageMap.RoomArts;
            var roomIds = new HashSet<int>();
            for (int i = 0; i < arts.Count; i++)
            {
                var sr = arts[i];
                if (!sr) continue;
                roomIds.Add(sr.GetInstanceID());
                if (WriteArt(sb, sr, n == 0, true)) n++;
                else skipped++;
            }
            // 床の上に置かれた絵 (家具・木・岩・屋外の茂みの塊・床より手前の部屋の絵)。水はこの絵の形の際まで見せ、絵の下には見せない
            // (影の中では写しの水がこの絵より手前に出る)。屋外の茂みの塊は部屋の絵の一覧に無く、床と同じ奥行きにある。
            // 動く物 (流される小物・押される家具・扉) と通気口 (水の下へ沈める) は入れない
            sb.Append("\n  ],\n  \"covers\": [\n");
            string shipName = ship.name.Replace("(Clone)", "");
            // front = 手前の絵 (水面の板を付ける絵・PropSim.FrontCover)。帯より奥でも水のタイルより手前の絵は道具が z で決められない
            int covers = 0, fronts = 0;
            var skip = PropSim.FrontSkip();
            foreach (var sr in ship.GetComponentsInChildren<SpriteRenderer>(false))
            {
                if (!CoverArt(sr, shipName, roomIds)) continue;
                bool front = PropSim.FrontCover(sr, shipName, roomIds, skip);
                if (!WriteArt(sb, sr, covers == 0, false, front, Marks(sr, ship.transform))) continue;
                covers++;
                if (front) fronts++;
            }
            // 網目で描く手前の絵 (Fungle の水晶・茂み・岩などは背景の網目にまとめて描かれている)。どれを手前の絵として使うかは道具が名前で選ぶ
            sb.Append("\n  ],\n  \"meshCovers\": [\n");
            int meshCovers = 0, meshUnread = 0;
            foreach (var mr in ship.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!mr || !mr.enabled || mr.name.StartsWith("Mrp", StringComparison.Ordinal)) continue;
                var mf = mr.GetComponent<MeshFilter>();
                var mesh = mf ? mf.sharedMesh : null;
                if (!mesh) continue;
                if (!mesh.isReadable) { meshUnread++; continue; }
                float z = mr.bounds.center.z;
                if (z >= SkyZ || mr.GetComponentInParent<OpenableDoor>() || mr.GetComponentInParent<Vent>()) continue;
                if (WriteMesh(sb, mr, mesh, z, meshCovers == 0)) meshCovers++;
            }
            sb.Append("\n  ],\n  \"solid\": {\"w\": ").Append(SolidMap.W).Append(", \"h\": ").Append(SolidMap.H)
              .Append(", \"origin\": [").Append(F(SolidMap.Origin.x)).Append(", ").Append(F(SolidMap.Origin.y))
              .Append("], \"ppu\": ").Append(F(SolidMap.Ppu)).Append(", \"open\": \"");
            int cells = SolidMap.W * SolidMap.H;
            var bits = new byte[(cells + 7) / 8];
            for (int k = 0; k < cells; k++)
                if (SolidMap.OpenCell(k)) bits[k >> 3] |= (byte)(1 << (k & 7));
            sb.Append(Convert.ToBase64String(bits)).Append("\"},\n  \"furniture\": [\n");
            var cols = new List<Collider2D>();
            var segs = new List<Vector2>();
            DamageMap.FurnitureColliders(new Vector2(SolidMap.Origin.x + SolidMap.W / SolidMap.Ppu * 0.5f, SolidMap.Origin.y + SolidMap.H / SolidMap.Ppu * 0.5f),
                Math.Max(SolidMap.W, SolidMap.H) / SolidMap.Ppu, cols);
            for (int i = 0; i < cols.Count; i++)
            {
                segs.Clear();
                SolidMap.Segments(cols[i], segs);
                sb.Append(i == 0 ? "" : ",\n").Append("    {\"name\": \"").Append(cols[i].name).Append("\", \"segs\": [");
                for (int k = 0; k < segs.Count; k++)
                    sb.Append(k == 0 ? "" : ", ").Append('[').Append(F(segs[k].x)).Append(", ").Append(F(segs[k].y)).Append(']');
                sb.Append("]}");
            }
            // 視界を遮る影の線 (壁の根元)。水が物理的に届く所は、歩ける所からこの線を越えずに塗る。段の縁 (Ledge) は水が落ちる所なので入れない
            sb.Append("\n  ],\n  \"shadows\": [\n");
            int shadows = 0;
            foreach (var c in ship.GetComponentsInChildren<Collider2D>(true))
            {
                if (!c || c.isTrigger || ((1 << c.gameObject.layer) & ShadowLayers) == 0) continue;
                if (c.name.Contains("Ledge", StringComparison.OrdinalIgnoreCase)) continue;
                segs.Clear();
                SolidMap.Segments(c, segs);
                for (int k = 0; k + 1 < segs.Count; k += 2)
                {
                    sb.Append(shadows == 0 ? "    " : ", ").Append('[').Append(F(segs[k].x)).Append(", ").Append(F(segs[k].y)).Append(", ")
                      .Append(F(segs[k + 1].x)).Append(", ").Append(F(segs[k + 1].y)).Append(']');
                    shadows++;
                }
            }
            // 一方向の影 (外から中が見えない) の多角形 = 一段高い台地の上の面。輪郭は崖の縁をなぞっている。
            // 台地の上の地面は崖の面と同じ絵の無い地面なので、上の面かどうかはこの内側かで決める
            sb.Append("\n  ],\n  \"tops\": [\n");
            int tops = 0;
            foreach (var c in ship.GetComponentsInChildren<Collider2D>(true))
            {
                if (!c || c.isTrigger || ((1 << c.gameObject.layer) & ShadowLayers) == 0) continue;
                if (c.name.Contains("Ledge", StringComparison.OrdinalIgnoreCase) || !c.GetComponent<OneWayShadows>()) continue;
                var poly = c.TryCast<PolygonCollider2D>();
                if (!poly) continue;
                for (int p = 0; p < poly.pathCount; p++)
                {
                    var path = poly.GetPath(p);
                    sb.Append(tops == 0 ? "    [" : ",\n    [");
                    for (int k = 0; k < path.Length; k++)
                    {
                        Vector2 w = poly.transform.TransformPoint(path[k] + poly.offset);
                        sb.Append(k == 0 ? "" : ", ").Append('[').Append(F(w.x)).Append(", ").Append(F(w.y)).Append(']');
                    }
                    sb.Append(']');
                    tops++;
                }
            }
            sb.Append("\n  ]\n}\n");
            string outPath = System.IO.Path.Combine(TestBridge.ScreensDir, $"floor_{ship.name}.json");
            System.IO.File.WriteAllText(outPath, sb.ToString());
            reply($"OK floorexport mask={Stats} rooms={n} skipped={skipped} covers={covers} fronts={fronts} meshCovers={meshCovers} meshUnread={meshUnread} solid={SolidMap.W}x{SolidMap.H} furniture={cols.Count} shadows={shadows} tops={tops} -> {outPath}");
        });
    }

    // 網目 1 つの三角形 (世界座標)。Fungle の背景の網目は頂点の色で塗った形なので、三角形がそのまま絵の形になる
    private static bool WriteMesh(StringBuilder sb, MeshRenderer mr, Mesh mesh, float z, bool first)
    {
        var vs = mesh.vertices;
        var ts = mesh.triangles;
        if (ts.Length == 0) return false;
        var t = mr.transform;
        sb.Append(first ? "" : ",\n").Append("    {\"name\": \"").Append(mr.name).Append("\", \"z\": ").Append(F(z)).Append(", \"tris\": [");
        for (int k = 0; k < ts.Length; k++)
        {
            var p = t.TransformPoint(vs[ts[k]]);
            sb.Append(k == 0 ? "" : ", ").Append(F(p.x)).Append(", ").Append(F(p.y));
        }
        sb.Append("]}");
        return true;
    }

    // 絵 1 枚の配置 (テクスチャの四角・世界への写し方・絵が描かれる三角形)。部屋の絵は、詰め方が密・回転の物は画素を引けないので書かない。
    // 手前の絵は三角形だけでも形になるので、画素を引けない物はテクスチャ無しで書く
    // 絵の持ち主の印 (層・親までの道・自分と親 3 段と子の部品の型名・当たり判定の種類と範囲)。
    // 道具が「床の上に立つ物か、床に置かれた平たい物か」を決める材料で、ここでは決めずに見えた物をそのまま書く
    private static string Marks(SpriteRenderer sr, Transform root)
    {
        var t = sr.transform;
        var names = new List<string>();
        for (var p = t; p && p != root; p = p.parent) names.Add(p.name.Replace("\\", "/").Replace("\"", "'"));
        names.Reverse();
        var sb = new StringBuilder(", \"layer\": ").Append(sr.gameObject.layer).Append(", \"path\": \"").Append(string.Join("/", names)).Append("\", \"comps\": [");
        int nc = 0, nk = 0;
        void Comps(Transform at, string tag)
        {
            foreach (var c in at.GetComponents<Component>())
            {
                if (!c) continue;
                string tn = c.GetIl2CppType().Name;
                if (tn is "Transform" or "SpriteRenderer") continue;
                sb.Append(nc++ == 0 ? "" : ", ").Append('"').Append(tag).Append(':').Append(tn);
                // 端末は「下からだけ使えるか」と使える距離も書く (乗って使う台と、前に立って使う端末の見分けの材料)
                var con = tn == "Console" ? c.TryCast<global::Console>() : null;
                if (con) sb.Append(':').Append(con.onlyFromBelow ? 1 : 0).Append(':').Append(F(con.usableDistance));
                sb.Append('"');
            }
        }
        Comps(t, "s");
        int depth = 1;
        for (var p = t.parent; p && p != root && depth <= 3; p = p.parent, depth++) Comps(p, "u" + depth);
        for (int i = 0; i < t.childCount; i++) Comps(t.GetChild(i), "k");
        sb.Append("], \"cols\": [");
        void Col(Collider2D c, string tag)
        {
            if (!c) return;
            var b = c.bounds;
            sb.Append(nk++ == 0 ? "" : ", ").Append("[\"").Append(tag).Append("\", \"").Append(c.GetIl2CppType().Name).Append("\", ")
              .Append(c.isTrigger ? 1 : 0).Append(", ").Append(c.enabled && c.gameObject.activeInHierarchy ? 1 : 0).Append(", ").Append(c.gameObject.layer).Append(", ")
              .Append(F(b.min.x)).Append(", ").Append(F(b.min.y)).Append(", ").Append(F(b.max.x)).Append(", ").Append(F(b.max.y)).Append(']');
        }
        foreach (var c in t.GetComponentsInChildren<Collider2D>(true)) Col(c, c && c.transform == t ? "s" : "k");
        depth = 1;
        for (var p = t.parent; p && p != root && depth <= 3; p = p.parent, depth++)
            foreach (var c in p.GetComponents<Collider2D>()) Col(c, "u" + depth);
        return sb.Append(']').ToString();
    }

    private static bool WriteArt(StringBuilder sb, SpriteRenderer sr, bool first, bool needTex, bool front = false, string marks = null)
    {
        var sp = sr.sprite;
        var tex = sp ? sp.texture : null;
        bool texOk = tex && !(sp.packed && (sp.packingMode == SpritePackingMode.Tight || sp.packingRotation != SpritePackingRotation.None));
        if (!sp || (needTex && !texOk)) return false;
        bool fx = sr.flipX, fy = sr.flipY;
        var t = sr.transform;
        string place = null;
        if (texOk)
        {
            Rect tr = sp.textureRect;
            Vector2 off = sp.textureRectOffset, pv = sp.pivot;
            float ppu = sp.pixelsPerUnit;
            Vector3 World(float tx, float ty)
            {
                float lx = (tx - tr.x + off.x - pv.x) / ppu, ly = (ty - tr.y + off.y - pv.y) / ppu;
                if (fx) lx = -lx;
                if (fy) ly = -ly;
                return t.TransformPoint(new Vector3(lx, ly, 0f));
            }
            const float span = 1000f;
            Vector3 w0 = World(0f, 0f), wx = World(span, 0f), wy = World(0f, span);
            if (MathF.Abs(wx.y - w0.y) <= 0.01f && MathF.Abs(wy.x - w0.x) <= 0.01f)
                place = new StringBuilder(", \"texture\": \"").Append(tex.name)
                  .Append("\", \"texSize\": [").Append(tex.width).Append(", ").Append(tex.height)
                  .Append("], \"texRect\": [").Append(F(tr.xMin)).Append(", ").Append(F(tr.yMin)).Append(", ").Append(F(tr.width)).Append(", ").Append(F(tr.height))
                  .Append("], \"w0\": [").Append(F(w0.x)).Append(", ").Append(F(w0.y))
                  .Append("], \"d\": [").Append(F((wx.x - w0.x) / span)).Append(", ").Append(F((wy.y - w0.y) / span)).Append(']').ToString();
        }
        if (needTex && place == null) return false;
        sb.Append(first ? "" : ",\n").Append("    {\"sprite\": \"").Append(sp.name).Append('"').Append(place)
          .Append(", \"z\": ").Append(F(t.position.z)).Append(", \"order\": ").Append(sr.sortingOrder).Append(front ? ", \"front\": 1" : "").Append(marks).Append(", \"tris\": [");
        // 絵が実際に描かれる三角形 (世界座標)。テクスチャの四角の中でも三角形の外はアトラスの隣の絵なので描かない
        var vs = sp.vertices;
        var ts = sp.triangles;
        for (int k = 0; k < ts.Length; k++)
        {
            var v = vs[ts[k]];
            var p = t.TransformPoint(new Vector3(fx ? -v.x : v.x, fy ? -v.y : v.y, 0f));
            sb.Append(k == 0 ? "" : ", ").Append(F(p.x)).Append(", ").Append(F(p.y));
        }
        sb.Append("]}");
        return true;
    }

    private static string F(float v) => v.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
}
