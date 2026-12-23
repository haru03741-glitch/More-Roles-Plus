using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の船の形 (.mrpm・tools/make-flight-models.py が書く) を読み、Mesh と当たりの球・印にする。
// 頂点は配列に詰め替えずに、ファイルの並びのまま頂点バッファへ 1 回で書く (Mesh.vertices などの配列の受け渡しを通らない)。
// 中身が同じ頂点は書き出しの時に 1 つにまとめてあり、面は 16 ビットの添字で引く。
// 頂点 (28 バイト) = 位置 f32x3・陰の法線 i8x3 + 材質の番号 i8 (模様と照りはシェーダが番号から決める)・色 u8x4・縁取りを押し出す向き i8x3 (長さ = 太さの割合) + 動く部品の番号 i8 (TEXCOORD1・0 = 船体・k = 部品 k-1)
// ・模様の座標 i16x2 (TEXCOORD2・丸い肩のように投影では模様が伸びたりずれたりする面だけが使う)
internal static unsafe class ModelBank
{
    internal const int Stride = 28;
    // 版 8 (化物) の頂点は後ろに 16 バイト = 棺の中心と大きさ f16x4 (TEXCOORD3)・頭の向きと位相 i8x4 (TEXCOORD4)・
    // 蓋の向きと出遅れ i8x4 (TEXCOORD5)。周りに群がる棺の頂点 (部品の番号 CoffinPartBase) を、シェーダが棺ごとに動かすのに使う
    // (棺ごとの値を uniform や定数の表で渡すと、頂点の uniform の上限 (GLES の保証 256) に触れる)
    internal const int StrideCoffin = 44;
    internal const int CoffinPartBase = 64;
    // 版 8 の頂点の部品の番号 64..71 = シェーダが動かす物 (64 棺・65 根・66 幕・67 白菊)。部品の配列は引かない
    internal const int RitePartEnd = CoffinPartBase + 8;

    internal sealed class Model
    {
        public Mesh Mesh;
        public FlightNative.Sphere[] Spheres;
        public FlightNative.Marker[] Markers;
        public FlightNative.Part[] Parts;
        public int[] MarkerPart;
        public Vector3 Min, Max;
        // 普段の描く範囲と、シェーダが場面のどこへでも動かす時 (大技) の範囲。版 8 だけ違う
        public Bounds Rest, Wide;
    }

    internal static readonly string[] Names = { "skeld", "monster", "drone", "dropship", "dropship_wreck" };
    internal static int Count => Names.Length;
    // 人が操縦する船の形の数 (先頭から)。後ろの形 (映像の敵機) は、自分の船や遠くの船の形の番号として受け付けない
    internal const int Piloted = 2;
    internal const int Drone = 2;
    // 映像の小さな船 (マップのロビーの船・ファングルの壊れた船)
    internal const int Dropship = 3, DropshipWreck = 4;
    private static readonly Model[] Loaded = new Model[Names.Length];
    // 中身が壊れていて読めなかった形は、呼ばれるたびに読み直さない
    private static readonly bool[] Failed = new bool[Names.Length];

    // 化物の大技の根・幕・白菊 (船ではないので Names に入れない = 遠くの船の形の番号として受け付けない)
    private static Model _rite;
    private static bool _riteFailed;
    internal static Model GetRite()
    {
        if (_riteFailed) return null;
        if (_rite != null && _rite.Mesh) return _rite;
        _rite = Load("rite");
        if (_rite == null) _riteFailed = true;
        return _rite;
    }

    // 映像の置き物 (鯨幕の片側・幕の奥の光・縒った根の節・ちぎれた花びら 1 枚)。船ではないので Names に入れない。
    // 1 番は光の柱で、形のファイルは持たない (戦いの柱と同じ描き方で出す)
    internal static readonly string[] PropNames = { "gate", null, "gatelight", "rootseg", "gatelight", "petal" };
    internal const int Gate = 0, Pillar = 1, GateView = 2, RootSeg = 3, GateCity = 4, Petal = 5;
    private static readonly Model[] Props = new Model[PropNames.Length];
    private static readonly bool[] PropFailed = new bool[PropNames.Length];
    internal static Model GetProp(int id)
    {
        if (id < 0 || id >= PropNames.Length || PropNames[id] == null || PropFailed[id]) return null;
        if (Props[id] != null && Props[id].Mesh) return Props[id];
        Props[id] = Load(PropNames[id]);
        if (Props[id] == null) PropFailed[id] = true;
        // 幕の奥の街は画面いっぱいの板で描くので、どこを向いていても描く範囲から外れないようにする
        else if (id == GateCity) Props[id].Mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e5f);
        return Props[id];
    }

    internal static Model Get(int id)
    {
        if (id < 0 || id >= Names.Length || Failed[id]) return null;
        if (Loaded[id] != null && Loaded[id].Mesh) return Loaded[id];
        Loaded[id] = Load(Names[id]);
        if (Loaded[id] == null) Failed[id] = true;
        return Loaded[id];
    }

    // 船の形の頂点の並び (頭の 5 つは版 7・8 で同じ)。後ろの 3 つは呼ぶ側が埋める
    internal static Il2CppStructArray<VertexAttributeDescriptor> Layout(int count = 5)
    {
        var attrs = new Il2CppStructArray<VertexAttributeDescriptor>((long)count);
        attrs[0] = new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0);
        attrs[1] = new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4, 0);
        attrs[2] = new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4, 0);
        attrs[3] = new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.SNorm8, 4, 0);
        attrs[4] = new VertexAttributeDescriptor(VertexAttribute.TexCoord2, VertexAttributeFormat.SNorm16, 2, 0);
        return attrs;
    }

    // 形の中身を裏の作業でほどいておき、できたら読む
    internal static void Warm(int id)
    {
        if (id < 0 || id >= Names.Length || Failed[id] || Loaded[id] != null && Loaded[id].Mesh) return;
        Warm(Names[id], () => Get(id));
    }

    // 大技の物を持つ形 (初めて大技を出した瞬間に読むと止まる)
    internal static void WarmRite()
    {
        if (_rite == null || !_rite.Mesh) Warm("rite", () => GetRite());
    }

    private static void Warm(string name, Action use)
    {
        if (Reading.ContainsKey(name)) return;
        var task = System.Threading.Tasks.Task.Run(() => Read(name));
        Reading[name] = task;
        Fx.Preload.Step(use, () => task.IsCompleted);
    }
    private static readonly System.Collections.Generic.Dictionary<string, System.Threading.Tasks.Task<byte[]>> Reading = new();

    // 埋め込みの形の中身 (無ければ null)。ビルドで gzip にしてある (tools/pack-sounds.ps1)
    private static byte[] Read(string name)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"MoreRolesPlus.Resources.Flight.{name}.mrpm");
        if (s == null) return null;
        using var raw = new MemoryStream((int)s.Length);
        s.CopyTo(raw);
        byte[] data = raw.ToArray();
        if (data.Length <= 2 || data[0] != 0x1f || data[1] != 0x8b) return data;
        using var gz = new System.IO.Compression.GZipStream(new MemoryStream(data), System.IO.Compression.CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        return ms.ToArray();
    }

    private static Model Load(string name)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        byte[] data;
        if (Reading.Remove(name, out var early)) data = early.GetAwaiter().GetResult();
        else data = Read(name);
        if (data == null) { Plugin.Logger.LogError($"flight model not found: {name}"); return null; }
        int o = 0;
        uint Magic() { uint v = BitConverter.ToUInt32(data, o); o += 4; return v; }
        int I() { int v = BitConverter.ToInt32(data, o); o += 4; return v; }
        if (Magic() != 0x4D50524D) { Plugin.Logger.LogError($"flight model bad header: {name}"); return null; }
        int ver = I();
        if (ver != 7 && ver != 8) { Plugin.Logger.LogError($"flight model bad version {ver}: {name}"); return null; }
        int stride = ver == 8 ? StrideCoffin : Stride;
        int vn = I(), inN = I();
        float F() { float v = BitConverter.ToSingle(data, o); o += 4; return v; }
        // 範囲 (Mesh の bounds と当たりの粗い判定の確かめ用) は書き出しの時に測ってある
        Vector3 mn = new(F(), F(), F()), mx = new(F(), F(), F());
        int vOff = o;
        o += vn * stride;
        int iOff = o;
        // 添字は版 7 = 16 ビット (全体で 4 バイトの倍数に埋めてある)・版 8 = 32 ビット (棺の群れで頂点が 65535 を超える)
        o += ver == 8 ? inN * 4 : (inN * 2 + 3) & ~3;
        if (vn <= 0 || (ver == 7 && vn > 65535) || inN <= 0 || inN % 3 != 0 || o + 4 > data.Length) { Plugin.Logger.LogError($"flight model bad counts: {name}"); return null; }
        var m = new Model();
        fixed (byte* p = data)
        {
            // 部品の数は頂点の後ろにあるので先に読む (頂点の部品番号がそれを超えるとシェーダが配列の外を引く)
            int partsAt = o;
            partsAt += 4 + BitConverter.ToInt32(data, partsAt) * 20;
            partsAt += 4 + BitConverter.ToInt32(data, partsAt) * 32;
            int partN = BitConverter.ToInt32(data, partsAt);
            // 中身の検査は Mesh を作る前に全部済ませる (作った後で止めると Mesh が残る)
            if (partN < 0 || partN > FlightNative.MaxParts) { Plugin.Logger.LogError($"flight model {name}: too many parts {partN}"); return null; }
            for (int i = 0; i < vn; i++)
            {
                int part = ((sbyte*)(p + vOff + i * stride))[23];
                // CoffinPartBase は化物の周りの棺 (部品に乗らず、シェーダが棺ごとに動かす・版 8 だけ)
                if (part < 0 || (part > partN && !(ver == 8 && part >= CoffinPartBase && part < RitePartEnd))) { Plugin.Logger.LogError($"flight model {name}: vertex part {part} > {partN}"); return null; }
            }
            var tris = new Il2CppStructArray<int>((long)inN);
            int* tri = (int*)Il2Array.Data(tris);
            ushort* ix = (ushort*)(p + iOff);
            uint* ix32 = (uint*)(p + iOff);
            for (int i = 0; i < inN; i++)
            {
                uint v = ver == 8 ? ix32[i] : ix[i];
                if (v >= (uint)vn) { Plugin.Logger.LogError($"flight model {name}: index {v} >= {vn}"); return null; }
                tri[i] = (int)v;
            }
            var mesh = new Mesh { name = "MrpFlight_" + name };
            mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            var attrs = Layout(ver == 8 ? 8 : 5);
            if (ver == 8)
            {
                attrs[5] = new VertexAttributeDescriptor(VertexAttribute.TexCoord3, VertexAttributeFormat.Float16, 4, 0);
                attrs[6] = new VertexAttributeDescriptor(VertexAttribute.TexCoord4, VertexAttributeFormat.SNorm8, 4, 0);
                attrs[7] = new VertexAttributeDescriptor(VertexAttribute.TexCoord5, VertexAttributeFormat.SNorm8, 4, 0);
            }
            mesh.SetVertexBufferParamsFromArray(vn, attrs);
            mesh.InternalSetVertexBufferData(0, (IntPtr)(p + vOff), 0, 0, vn, stride, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            if (vn > 65535) mesh.indexFormat = IndexFormat.UInt32;
            // 添字は一度だけなので Mesh.triangles で渡す (添字バッファの直書きと SetSubMesh は削られた本編に無いことがある)
            mesh.triangles = tris;
            // 動く部品 (開く翼・回る板) が外へ出ても消えないよう、範囲を広めに取る
            mesh.bounds = new Bounds((mn + mx) * 0.5f, (mx - mn) * 1.4f);
            // 版 8 (棺の編隊・大技の物を持つ形): 普段は巣の上の編隊 (形の座標で上へ約 1000・横へ約 700) まで。
            // 棺が狙いへ飛ぶ大技の間だけ、呼ぶ側が場の広さ (Wide) にする (広いままだと背を向けても毎フレーム描く)
            m.Rest = mesh.bounds;
            m.Wide = new Bounds(Vector3.zero, Vector3.one * 20000f);
            if (ver == 8)
            {
                var b = mesh.bounds;
                b.Encapsulate(new Vector3(-1000f, -300f, -1000f)); // 根を張った体が上下に傾いても、場面の上に組む編隊が形の座標の範囲から出ない広さ
                b.Encapsulate(new Vector3(1000f, 1150f, 1000f));
                m.Rest = b;
                mesh.bounds = name == "rite" ? m.Wide : b;
            }
            m.Mesh = mesh;
            if (name == "monster" && ver == 8 && FlightNative.Ready())
                Plugin.Logger.LogInfo($"flight monster body: {FlightNative.BodyBuild(p + vOff, stride, vn, ix32, inN)} spheres");
        }
        int sn = I();
        m.Spheres = new FlightNative.Sphere[sn];
        for (int i = 0; i < sn; i++)
        {
            m.Spheres[i] = MemoryMarshal.Read<FlightNative.Sphere>(data.AsSpan(o));
            o += 20;
        }
        int kn = I();
        m.Markers = new FlightNative.Marker[kn];
        for (int i = 0; i < kn; i++)
        {
            m.Markers[i] = MemoryMarshal.Read<FlightNative.Marker>(data.AsSpan(o));
            o += 32;
        }
        int pn = I();
        m.Parts = new FlightNative.Part[pn];
        for (int i = 0; i < pn; i++)
        {
            m.Parts[i] = MemoryMarshal.Read<FlightNative.Part>(data.AsSpan(o));
            o += sizeof(FlightNative.Part);
        }
        m.MarkerPart = new int[kn];
        for (int i = 0; i < kn; i++)
        {
            int mp = I();
            m.MarkerPart[i] = mp >= 0 && mp < pn ? mp : -1;
        }
        m.Min = mn; m.Max = mx;
        double loadMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Plugin.Logger.LogInfo($"flight model {name}: verts={vn} tris={inN / 3} spheres={sn} markers={kn} parts={pn} size={mx - mn} bytes={data.Length} load={loadMs:F2}ms");
        return m;
    }
}
