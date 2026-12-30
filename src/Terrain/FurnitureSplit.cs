using System;
using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 1 枚の絵に何個かの家具がまとめて描かれた物 (Mira の倉庫の奥・Skeld の倉庫の箱の山・Fungle のたき火の椅子) を、家具ごとの絵と当たり判定に分ける。
// 絵: 同じテクスチャから家具ごとの多角形だけを切り出す (Sprite.OverrideGeometry)。重なって描かれた所は手前の家具の多角形に入れる。
// 絵の範囲の透明な隙間には同じテクスチャの別の絵が詰めて置かれていることがあるので、元の絵の網目を家具ごとの範囲で切って使う。
// 手前の家具に隠れていた奥の家具の所は、同じ奥の家具の似た所を切り出した裏地を奥の家具の後ろに置いて埋める (手前の家具が動くと見える)。
// 当たり判定: 家具ごとに絵の画素で決めた多角形か、無ければ元の多角形 (絵と同じ GameObject の PolygonCollider2D) を家具ごとの横の範囲で切った物。
// 視界の影の線 (層 10 の EdgeCollider2D) は線の区間ごとに真ん中を含む家具へ分ける。子の端末などは位置を含む家具へ付け替える。元の絵と当たり判定は止める。
// 一部だけを分ける物 (たき火) は元の GameObject を残し、絵を残りの範囲に差し替える (火・当たり判定・子はそのまま。分けた家具の分の当たり判定だけ止める)。
// 分けた家具は兄弟の GameObject (名前 = 元の名前-部品名) で、動かし方は FurnitureKinds に載せる。
// 全員が試合の始め (PropSim の準備) に同じ順で作るので、動く物の並びは端末で同じ
internal static class FurnitureSplit
{
    private const int ShadowLayer = 10; // 視界の影の線

    private readonly struct Piece
    {
        public readonly string Name;
        public readonly float X0, X1;   // 元の当たり判定を切る横の範囲 (絵の画素・Col が無い時)
        public readonly int[] Poly;     // 絵の画素 (左上が原点) の x, y の並び (この範囲で元の網目を切る)
        public readonly int[] Col;      // 当たり判定の多角形 (絵の画素)。null = 元の当たり判定を X0〜X1 で切る
        public readonly int[] Patches;  // 裏地: 切り出す左上 x, y・幅・高さ・置く左上 x, y (絵の画素) の 6 個ずつ
        public readonly float Dz;       // 奥行きのずらし (負 = 手前。動いて重なった時に前後が入れ替わらない)
        public readonly int[] Twins;    // 兄弟の裏地: 写す家具の番号・ずらす x, y (絵の画素) の 3 個ずつ。同じ形の家具の絵をこの家具の位置へ写し、手前の家具に隠れていた所を埋める
        public int[] Fills { get; init; }     // 引き伸ばす裏地: 切り出す左上 x, y・幅・高さ・置く左上 x, y・幅・高さ (絵の画素) の 8 個ずつ。置く幅が負 = 左右を返す (x は左端のまま)
        public int[] Flips { get; init; }     // 左右を返した兄弟の裏地: 写す家具の番号・左右の和 (x → 和 - x)・ずらす y (絵の画素) の 3 個ずつ
        public Shadow[] Shades { get; init; } // この家具に描き込まれた、ほかの家具の影と輪郭のにじみ
        public int[] Lid { get; init; }       // 物を載せる上の面 (絵の画素・左上 x, y・右下 x, y)
        public int[] Rest { get; init; }      // 載っている物の、上の面に触れている所の真ん中 (絵の画素)
        public readonly int[] Shade;    // 地面の影の絵 (Entry.ShadeChild) のうちこの家具の分の範囲 (影の絵の画素・左上が原点)

        public Piece(string name, float x0, float x1, params int[] poly)
        {
            Name = name; X0 = x0; X1 = x1; Poly = poly; Col = null; Patches = null; Dz = 0f; Twins = null; Shade = null;
            Fills = null; Flips = null; Shades = null; Lid = null; Rest = null;
        }

        public Piece(string name, int[] poly, int[] col, float dz = 0f, int[] patches = null, int[] twins = null, int[] shade = null)
        {
            Name = name; X0 = float.NegativeInfinity; X1 = float.PositiveInfinity; Poly = poly; Col = col; Patches = patches; Dz = dz;
            Twins = twins; Shade = shade;
            Fills = null; Flips = null; Shades = null; Lid = null; Rest = null;
        }
    }

    // 家具 (この影を持つ家具と With) がどれも元の並びのままの間だけ見せる絵の範囲 (絵の画素)
    private readonly struct Shadow
    {
        public readonly string[] With;
        public readonly int[] Poly;
        public Shadow(string[] with, params int[] poly) { With = with; Poly = poly; }
    }

    // 分けた家具の GameObject の名前で引く (PropSim が載せ降ろしに使う・世界の座標)
    internal static readonly Dictionary<string, Rect> Lids = new();
    internal static readonly Dictionary<string, Vector2> Rests = new();
    // 裏地や重なりのある家具の名前 (影のカメラは奥行きを見ずに塗るので、PropSim が影用の写しに順番を付ける)
    internal static readonly HashSet<string> Layered = new();
    // 前後の基準: 分けた家具は、足元の下の縁が低い (手前の) 物ほど手前に描く。値 = 元の絵の奥行きと真ん中の y (世界)
    internal static readonly Dictionary<string, (float Z, float Y)> Piles = new();
    // 影の絵と、並びを見る家具 (最初が影を持つ家具)
    internal static readonly List<(GameObject Go, Transform[] Of)> Shadows = new();

    private sealed class Entry
    {
        public Piece[] Pieces;
        public int[] Keep;     // 元の GameObject に残す範囲 (絵の画素)。null = 全部を分けて元は止める
        public string[] Drop;  // Keep の時に止める子 (分けた家具へ移した当たり判定)
        public string ShadeChild; // 地面の影の絵の子 (家具ごとの Piece.Shade の範囲に分けて各家具の子にする)
    }

    // キー = 船の名前/親の名前/家具の名前
    private static readonly Dictionary<string, Entry> Table = new()
    {
        // storage-backwall (305x177): 左の箱の山が棚の左下に、右の緑の箱が棚の右に重なって描かれている
        ["MiraShip/Storage/storage-top"] = new Entry
        {
            Pieces = new[]
            {
                new Piece("boxes", float.NegativeInfinity, 113f,
                    0, 40, 93, 40, 93, 64, 95, 64, 102, 67, 105, 78, 106, 92, 111, 97, 113, 100, 113, 177, 0, 177),
                new Piece("shelf", 113f, 228f,
                    93, 0, 246, 0, 246, 55, 240, 62, 237, 87, 228, 100, 228, 133, 113, 133, 113, 100, 111, 97, 106, 92, 105, 78, 102, 67, 95, 64, 93, 64),
                new Piece("crates", 228f, float.PositiveInfinity,
                    246, 0, 305, 0, 305, 177, 228, 177, 228, 100, 237, 87, 240, 62, 246, 55),
            },
        },
        // storage_Boxes (326x335): 床に置かれた箱 2 つと燃料缶、コンテナ 3 つ (青・赤・緑)、その上に載った箱 2 つ。
        // 手前の物に隠れていた面は、同じコンテナの無地の所を引き伸ばすか左右を返して写した裏地 (Fills) で埋める。小さい箱の右側は左の箱を左右に返した物 (同じ形)。
        // コンテナに描き込まれた箱の影と輪郭のにじみ (Shades) は、箱かコンテナが動くまでだけ見せる。
        // コンテナの当たり判定は元の外周どおり (3 つで隙間なく埋める)
        ["SkeldShip/Ground/storage_Boxes"] = new Entry
        {
            Pieces = new[]
            {
                new Piece("left", // 床の左の箱
                    new[] { 32, 99, 72, 121, 72, 173, 47, 199, -1, 185, -1, 128 },
                    new[] { 70, 122, 32, 104, -1, 133, 0, 178, 47, 195, 71, 171 }, -0.00033f),
                new Piece("front", // 床の手前の箱
                    new[] { 149, 253, 189, 218, 246, 242, 247, 335, 149, 335 },
                    new[] { 150, 253, 151, 312, 209, 334, 245, 298, 245, 243, 189, 219 }, -0.00201f),
                new Piece("can", // 燃料缶
                    new[] { 289, 240, 289, 190, 292, 181, 298, 176, 306, 174, 314, 175, 320, 178, 324, 184, 326, 190, 326, 240 },
                    new[] { 289, 228, 298, 235, 311, 236, 326, 229, 326, 189, 317, 177, 300, 180, 289, 195 }, -0.00087f),
                new Piece("boxS", // 青いコンテナに載った小さい箱
                    new[] { 87, 44, 104, 37, 130, 25, 133, 25, 140, 33, 137, 36, 137, 85, 128, 85, 128, 113, 117, 117, 114, 117, 87, 91 },
                    new[] { 88, 46, 88, 90, 116, 116, 162, 100, 162, 54, 131, 26 }, -0.00097f)
                {
                    Rest = new[] { 125, 100 },
                    Flips = new[] { 0, 163, -78 },
                },
                new Piece("boxL", // 緑のコンテナに載った大きい箱
                    new[] { 138, 36, 141, 33, 178, -1, 184, -1, 207, 11, 240, 24, 240, 88, 203, 124, 199, 124, 138, 101 },
                    new[] { 139, 37, 139, 100, 202, 123, 239, 87, 239, 25, 180, 2 }, -0.00154f)
                {
                    Rest = new[] { 190, 104 },
                },
                new Piece("blue", // 青いコンテナ
                    new[] { 69, 35, 104, 34, 84, 42, 84, 95, 90, 109, 111, 133, 120, 134, 128, 131, 128, 235, 69, 235, 69, 173, 72, 173, 72, 121, 69, 121 },
                    new[] { 71, 45, 181, 45, 181, 232, 71, 232 }, -0.00077f)
                {
                    Lid = new[] { 71, 37, 168, 149 },
                    Fills = new[]
                    {
                        78, 39, 9, 109, 78, 39, 86, 109,
                        78, 148, 50, 83, 112, 148, 52, 83,
                        73, 36, 5, 195, 163, 36, -5, 195,
                        71, 36, 2, 195, 167, 36, -2, 195,
                        78, 35, 9, 4, 78, 35, 86, 4,
                    },
                    Shades = new[]
                    {
                        new Shadow(new[] { "boxS" }, 84, 42, 104, 34, 130, 22, 134, 22, 137, 26, 137, 85, 128, 85, 128, 131, 120, 134, 111, 133, 90, 109, 84, 95),
                    },
                },
                new Piece("red", // 赤いコンテナ
                    new[] { 208, 9, 320, 9, 320, 174, 315, 172, 306, 171, 297, 173, 291, 178, 290, 186, 290, 85, 243, 85, 243, 22 },
                    new[] { 180, 25, 317, 26, 317, 197, 180, 197 }, -0.00035f)
                {
                    Lid = new[] { 168, 12, 318, 86 },
                    Fills = new[]
                    {
                        262, 14, 46, 72, 176, 14, 133, 72,
                        290, 86, 18, 45, 176, 86, 133, 45,
                        293, 139, 14, 30, 176, 130, 133, 65,
                        308, 14, 8, 158, 168, 14, -8, 158,
                        308, 139, 8, 24, 168, 171, -8, 24,
                        308, 139, 8, 24, 308, 171, 8, 24,
                        262, 12, 46, 2, 168, 12, 60, 2,
                        262, 12, 46, 2, 168, 195, 148, 2,
                    },
                    Shades = new[]
                    {
                        new Shadow(new[] { "can" }, 290, 242, 290, 186, 291, 178, 297, 173, 306, 171, 315, 172, 322, 175, 327, 182, 329, 190, 329, 242),
                    },
                },
                new Piece("green", // 緑のコンテナ
                    new[] { 128, 85, 137, 85, 137, 118, 198, 146, 209, 146, 243, 97, 243, 85, 290, 85, 290, 280, 250, 280, 250, 239, 188, 215, 146, 254, 146, 280, 128, 280 },
                    new[] { 128, 86, 289, 86, 289, 279, 128, 278 }, -0.00134f)
                {
                    Lid = new[] { 128, 85, 289, 158 },
                    Fills = new[]
                    {
                        243, 85, 38, 62, 134, 85, 112, 62,
                        250, 216, 26, 64, 146, 216, 106, 64,
                    },
                    Shades = new[]
                    {
                        new Shadow(new[] { "boxL", "red" }, 137, 34, 141, 31, 177, -2, 185, -2, 208, 9, 243, 22, 243, 97, 209, 146, 198, 146, 137, 118),
                        new Shadow(new[] { "front" }, 146, 254, 188, 215, 250, 239, 250, 337, 146, 337),
                    },
                },
            },
        },
        // outsideboxes2 (174x200): 手前左の箱・右手前の缶・真ん中の箱・左奥の缶・奥の箱 (並び = 手前から)。
        // 後ろの物が手前の物に隠れていた所は、同じ形の手前の箱/缶の絵をずらして写した裏地で埋める (同じ形なのでずらすと重なる)。地面の影の絵も物ごとに分ける
        ["PolusShip/RocksNBoxes/boxcluster"] = new Entry
        {
            ShadeChild = "outsideboxes2shadow",
            Pieces = new[]
            {
                new Piece("box1", new[] { 0, 104, 55, 81, 98, 118, 100, 118, 100, 200, 0, 200 },
                    new[] { 0, 161, 56, 137, 98, 173, 38, 199 }, -0.003f, null, null,
                    new[] { 0, 62, 68, 62, 98, 96, 106, 104, 110, 104, 110, 135, 0, 135 }),
                new Piece("canR", new[] { 116, 124, 118, 116, 124, 111, 134, 108, 145, 107, 156, 108, 166, 111, 172, 116, 174, 128, 174, 200, 117, 200 },
                    new[] { 172, 182, 164, 190, 145, 194, 126, 190, 118, 182, 126, 174, 145, 170, 164, 174 }, -0.003f, null, null,
                    new[] { 110, 104, 114, 98, 177, 88, 177, 135, 110, 135 }),
                new Piece("box2", new[] { 72, 72, 126, 48, 166, 78, 174, 82, 174, 128, 172, 116, 166, 111, 156, 108, 145, 107, 134, 108, 124, 111, 118, 116, 116, 124, 117, 200, 100, 200, 100, 118, 98, 118, 72, 93 },
                    new[] { 69, 129, 125, 105, 167, 141, 107, 167 }, -0.002f, null, new[] { 0, 69, -32 },
                    new[] { 74, 48, 86, 57, 177, 22, 177, 88, 114, 98, 106, 104, 98, 96, 68, 62 }),
                new Piece("canL", new[] { 0, 60, 14, 56, 22, 50, 36, 45, 47, 44, 58, 46, 66, 52, 72, 58, 72, 72, 72, 93, 55, 81, 0, 104 },
                    new[] { 68, 119, 60, 127, 41, 131, 22, 127, 14, 119, 22, 111, 41, 107, 60, 111 }, -0.001f, null, new[] { 1, -104, -63 },
                    new[] { 0, 30, 40, 0, 64, 36, 74, 48, 68, 62, 0, 62 }),
                new Piece("box3", new[] { 0, 0, 174, 0, 174, 82, 166, 78, 126, 48, 72, 72, 72, 58, 66, 52, 58, 46, 47, 44, 36, 45, 22, 50, 14, 56, 0, 60 },
                    new[] { 46, 78, 102, 54, 144, 90, 84, 116 }, 0f, null, new[] { 0, 46, -83 },
                    new[] { 40, 0, 177, 0, 177, 22, 86, 57, 74, 48, 64, 36 }),
            },
        },
        // outsideboxes1 (193x227): 手前左の箱・右の箱・奥の箱 (同じ形の箱 3 つ・上に雪)
        ["PolusShip/RocksNBoxes/boxclust2"] = new Entry
        {
            ShadeChild = "outsideboxes2shadow",
            Pieces = new[]
            {
                new Piece("front", new[] { 0, 94, 93, 117, 92, 129, 95, 130, 95, 147, 99, 148, 99, 227, 0, 227 },
                    new[] { 0, 203, 38, 165, 97, 190, 60, 227 }, -0.002f, null, null,
                    new[] { 0, 108, 100, 108, 100, 163, 0, 163 }),
                new Piece("right", new[] { 93, 92, 137, 55, 193, 55, 193, 227, 99, 227, 99, 148, 95, 147, 95, 130, 92, 129, 93, 117 },
                    new[] { 93, 148, 131, 110, 190, 135, 153, 172 }, -0.001f, null, new[] { 0, 93, -55 },
                    new[] { 88, 54, 190, 54, 190, 108, 88, 108 }),
                new Piece("back", new[] { 0, 0, 193, 0, 193, 55, 137, 55, 93, 92, 93, 117, 0, 94 },
                    new[] { 40, 93, 78, 55, 137, 80, 100, 117 }, 0f, null, new[] { 0, 40, -110 },
                    new[] { 30, 0, 141, 0, 141, 54, 30, 54 }),
            },
        },
        // bonfireArea (516x417): 右上の椅子 3 脚と左の丸太 2 本・切り株を分ける (石の輪と火は元のまま)。
        // 椅子は斜めに並ぶので、椅子の下を通る斜めの線より上を 3 つに区切る。
        // 丸太と切り株は残りの範囲の中にあるので、左の縁から幅 0 の切れ込みで回り込んで抜く (丸太は壊れる = BreakableProps)。
        // 丸太と切り株の当たり判定は元は 1 つの子 (Tubes) にまとまっている
        ["FungleShip/OutsideBeach/Bonfire"] = new Entry
        {
            Keep = new[]
            {
                0, 0, 238, 0, 516, 197, 516, 417, 0, 417,
                0, 330, 54, 330, 54, 346, 80, 352, 110, 346, 110, 305, 100, 290, 72, 286, 64, 290, 54, 302, 54, 330, 0, 330,
                0, 245, 8, 272, 16, 298, 38, 301, 66, 288, 70, 276, 57, 258, 53, 228, 43, 203, 23, 197, 4, 204, 0, 224,
                0, 120, 28, 120, 28, 122, 42, 130, 62, 124, 74, 112, 112, 91, 153, 64, 150, 48, 137, 38, 116, 42, 82, 66, 52, 83, 36, 96, 28, 112, 28, 120, 0, 120,
            },
            Drop = new[] { "Chairs", "Tubes" },
            Pieces = new[]
            {
                new Piece("chair1",
                    new[] { 340, 0, 438, 0, 399, 114, 340, 72 },
                    new[] { 357, 30, 410, 20, 410, 70, 395, 80, 358, 68 }),
                new Piece("chair2",
                    new[] { 438, 0, 511, 0, 433, 138, 399, 114 },
                    new[] { 425, 45, 462, 45, 462, 95, 440, 104, 409, 92 }),
                new Piece("chair3",
                    new[] { 511, 0, 516, 0, 516, 197, 433, 138 },
                    new[] { 450, 100, 505, 90, 506, 130, 475, 139, 447, 125 }),
                // 丸太の裏地は丸太の間の何も無い砂を写す (壊れて丸太が消えた跡を埋める。たき火の絵の下の砂は色が違う)
                new Piece("tube1", // 上の斜めの丸太
                    new[] { 28, 112, 36, 96, 52, 83, 82, 66, 116, 42, 137, 38, 150, 48, 153, 64, 112, 91, 74, 112, 62, 124, 42, 130, 28, 122 },
                    new[] { 126, 24, 12, 107, 63, 130, 113, 99, 150, 61 }, 0f, new[] { 20, 140, 130, 50, 26, 34, 20, 140, 130, 50, 26, 84 }),
                new Piece("tube2", // 下の縦の丸太
                    new[] { 0, 224, 4, 204, 23, 197, 43, 203, 53, 228, 57, 258, 70, 276, 66, 288, 38, 301, 16, 298, 8, 272, 0, 245 },
                    new[] { 40, 202, -6, 212, 12, 294, 61, 294 }, 0f, new[] { 70, 150, 72, 104, 0, 198 }),
                new Piece("stump", // かぼちゃの載った切り株 (壊れない)
                    new[] { 64, 290, 72, 286, 100, 290, 110, 305, 110, 346, 80, 352, 54, 346, 54, 302 },
                    new[] { 43, 295, 49, 344, 116, 349, 114, 308, 90, 296, 61, 294 }),
            },
        },
    };

    private static readonly List<UnityEngine.Object> Owned = new();
    private static readonly List<GameObject> Made = new(); // 今分けている物で作った GameObject

    private static IntPtr _ship; // Sprite を作った船

    // 表の鍵 (船/親/名前) の名前の部分
    private static readonly HashSet<string> Leaves = MakeLeaves();

    private static HashSet<string> MakeLeaves()
    {
        var set = new HashSet<string>();
        foreach (var k in Table.Keys) set.Add(k.Substring(k.LastIndexOf('/') + 1));
        return set;
    }

    // 船ごとに 1 回 (PropSim と壊れる家具が集める前・どちらが先に呼んでもよい)。前の船で作った Sprite はここで消す。
    // 同じ船で 2 回目に呼ばれた時は、もう分けた物 (分けた家具の兄弟がある) を飛ばす
    internal static void Apply(ShipStatus ship)
    {
        if (ship.Pointer != _ship)
        {
            Clear();
            _ship = ship.Pointer;
        }
        string shipName = FurnitureKinds.ShipName(ship);
        foreach (var sr in ship.GetComponentsInChildren<SpriteRenderer>(false))
        {
            var tr = sr.transform;
            string name = tr.name;
            if (!Leaves.Contains(name)) continue; // 名前を先に見る (親と有効かを全部の絵で読まない)
            if (!sr.enabled || !tr.parent) continue;
            if (!Table.TryGetValue(shipName + "/" + tr.parent.name + "/" + name, out var entry)) continue;
            if (tr.parent.Find(tr.name + "-" + entry.Pieces[0].Name)) continue;
            Made.Clear();
            try { Split(sr, entry); }
            catch (Exception e)
            {
                // 途中で落ちたら作りかけの家具を消し、元の絵と当たり判定はそのまま使う
                foreach (var go in Made) if (go) UnityEngine.Object.Destroy(go);
                Plugin.Logger.LogWarning($"furniture split {tr.name}: {e.Message}");
            }
        }
    }

    private static void Split(SpriteRenderer sr, Entry entry)
    {
        var pieces = entry.Pieces;
        var sp = sr.sprite;
        var tex = sp ? sp.texture : null;
        var tr = sr.transform;
        var srcCol = sr.GetComponent<PolygonCollider2D>();
        bool needClip = false;
        bool stacked = false, layered = false; // 物を載せる面のある山・裏地のある山
        foreach (var piece in pieces)
        {
            if (piece.Col == null) needClip = true;
            if (piece.Lid != null) stacked = true;
            if (piece.Patches != null || piece.Twins != null || piece.Fills != null) layered = true;
        }
        if (!tex || (needClip && (!srcCol || srcCol.pathCount != 1)) || sr.flipX || sr.flipY ||
            (sp.packed && (sp.packingMode == SpritePackingMode.Tight || sp.packingRotation != SpritePackingRotation.None))) return;
        Vector2 pivot = sp.pivot;
        float ppu = sp.pixelsPerUnit, w = sp.rect.width, h = sp.rect.height;
        // 絵の範囲の左下のテクスチャ上の位置 (余白を詰めた絵は textureRect が余白の分ずれている)
        Vector2 origin = sp.textureRect.position - sp.textureRectOffset;

        // 元の網目 (絵の画素・左下が原点)
        MeshOf(sp, out var meshV, out var meshT);

        // 元の当たり判定 (ワールド・横の範囲で切る家具だけが使う)
        List<Vector2> path = null;
        if (needClip)
        {
            var local = srcCol.points;
            path = new List<Vector2>(local.Length);
            Vector2 off = srcCol.offset;
            foreach (var p in local) path.Add(tr.TransformPoint(p + off));
        }

        var made = new Transform[pieces.Length];
        var areas = new List<Vector2>[pieces.Length]; // 家具ごとの絵の多角形 (ワールド・子と影の線の振り分け用)
        for (int k = 0; k < pieces.Length; k++)
        {
            var piece = pieces[k];
            var psp = Shape(tex, origin, w, h, ppu, piece.Poly, meshV, meshT, true, pivot, out Vector2 center, sp.name + "-" + piece.Name);
            if (!psp) continue;

            var go = new GameObject(tr.name + "-" + piece.Name) { layer = sr.gameObject.layer };
            Made.Add(go);
            var ptr = go.transform;
            ptr.SetParent(tr.parent, false);
            ptr.localRotation = tr.localRotation;
            ptr.localScale = tr.localScale;
            // 切り出した範囲の真ん中 (元の絵の pivot からの画素) の位置
            ptr.position = tr.TransformPoint(new Vector3((center.x - pivot.x) / ppu, (center.y - pivot.y) / ppu, 0f)) + new Vector3(0f, 0f, piece.Dz);
            // 当たり判定は絵より先に付ける (絵があると付けた時に絵の輪郭を読もうとし、読めないテクスチャでエラーを出す)
            List<Vector2> colPath;
            if (piece.Col != null)
            {
                colPath = new List<Vector2>(piece.Col.Length / 2);
                for (int i = 0; i + 1 < piece.Col.Length; i += 2) colPath.Add(PixelToWorld(tr, pivot, ppu, h, piece.Col[i], piece.Col[i + 1]));
            }
            else
            {
                // 絵の左右と世界の左右は、船を左右反転すると逆になる (画素の左端が世界の右端へ来る)
                bool mirrored = tr.lossyScale.x < 0f;
                float wx0 = float.IsNegativeInfinity(piece.X0) ? (mirrored ? float.PositiveInfinity : float.NegativeInfinity) : PixelToWorld(tr, pivot, ppu, h, piece.X0, 0f).x;
                float wx1 = float.IsPositiveInfinity(piece.X1) ? (mirrored ? float.NegativeInfinity : float.PositiveInfinity) : PixelToWorld(tr, pivot, ppu, h, piece.X1, 0f).x;
                colPath = ClipX(ClipX(path, MathF.Min(wx0, wx1), true), MathF.Max(wx0, wx1), false);
            }
            if (colPath.Count >= 3)
            {
                var pc = go.AddComponent<PolygonCollider2D>();
                var pts = new Vector2[colPath.Count];
                for (int i = 0; i < pts.Length; i++) pts[i] = ptr.InverseTransformPoint(colPath[i]);
                pc.points = pts;
                SolidMap.NoteShape(pc);
            }
            var psr = go.AddComponent<SpriteRenderer>();
            psr.sprite = psp;
            CopyLook(sr, psr);

            AddPatches(piece, tex, origin, h, ppu, sr, tr, pivot, go, psp.name);

            AddTwins(piece, pieces, tex, origin, w, h, ppu, meshV, meshT, sr, tr, pivot, go, psp.name);

            AddFills(piece, tex, origin, h, ppu, sr, tr, pivot, go, psp.name);
            if (piece.Fills != null || piece.Flips != null || piece.Twins != null) Flatten(piece, pieces, psr, tr, pivot, ppu, w, h, center);

            if (piece.Lid != null)
            {
                Vector2 a = PixelToWorld(tr, pivot, ppu, h, piece.Lid[0], piece.Lid[1]), b = PixelToWorld(tr, pivot, ppu, h, piece.Lid[2], piece.Lid[3]);
                Lids[go.name] = Rect.MinMaxRect(MathF.Min(a.x, b.x), MathF.Min(a.y, b.y), MathF.Max(a.x, b.x), MathF.Max(a.y, b.y));
            }
            if (layered) Layered.Add(go.name);
            if (stacked) Piles[go.name] = (tr.position.z, tr.position.y);
            if (piece.Rest != null) Rests[go.name] = PixelToWorld(tr, pivot, ppu, h, piece.Rest[0], piece.Rest[1]);

            var area = new List<Vector2>(piece.Poly.Length / 2);
            for (int i = 0; i + 1 < piece.Poly.Length; i += 2) area.Add(PixelToWorld(tr, pivot, ppu, h, piece.Poly[i], piece.Poly[i + 1]));
            made[k] = ptr;
            areas[k] = area;
        }

        Transform shade = SplitShade(entry, tr, pieces, made);
        AddShadows(pieces, made, tex, origin, w, h, ppu, meshV, meshT, sr, tr, pivot, sp.name);

        Made.Clear(); // ここから先は端末などを付け替えるので、落ちても作った家具は消さない

        if (entry.Keep != null)
        {
            // 元の GameObject を残す: 絵を残りの範囲に差し替え、分けた家具へ移した当たり判定の子だけ止める
            var rest = Shape(tex, origin, w, h, ppu, entry.Keep, meshV, meshT, false, pivot, out _, sp.name + "-rest");
            if (rest) sr.sprite = rest;
            for (int i = 0; i < tr.childCount; i++)
            {
                var child = tr.GetChild(i);
                if (entry.Drop == null || Array.IndexOf(entry.Drop, child.name) < 0) continue;
                foreach (var c in child.GetComponents<Collider2D>()) c.enabled = false;
            }
            Plugin.Logger.LogInfo($"furniture split {tr.name}: {pieces.Length} pieces (rest kept)");
            return;
        }

        // 子: 当たり判定だけの子 (元の当たり判定と視界の影の線) は止める (影の線は家具ごとに分けて付け直す)・
        // それ以外 (端末・転がる箱など) は位置を含む家具へ付け替える
        var children = new List<Transform>();
        for (int i = 0; i < tr.childCount; i++) children.Add(tr.GetChild(i));
        foreach (var child in children)
        {
            if (child == shade) continue;
            if (OnlyColliders(child))
            {
                foreach (var c in child.GetComponents<Collider2D>())
                {
                    if (!c.enabled || c.isTrigger) continue;
                    if (child.gameObject.layer == ShadowLayer)
                    {
                        var edge = c.TryCast<EdgeCollider2D>();
                        if (edge != null) SplitShadow(World(edge.transform, edge.points, edge.offset, false), made, areas, child.name);
                        var poly = c.TryCast<PolygonCollider2D>();
                        if (poly != null)
                            for (int pi = 0; pi < poly.pathCount; pi++) SplitShadow(World(poly.transform, poly.GetPath(pi), poly.offset, true), made, areas, child.name);
                    }
                    c.enabled = false;
                }
                continue;
            }
            int owner = Owner(child.position, areas);
            if (made[owner]) child.SetParent(made[owner], true);
        }
        sr.enabled = false;
        foreach (var c in sr.GetComponents<Collider2D>()) if (!c.isTrigger) c.enabled = false;
        Plugin.Logger.LogInfo($"furniture split {tr.name}: {pieces.Length} pieces");
    }

    // 裏地: この家具の少し奥に置く。家具の絵が透けている所 (手前の家具が切り取られた跡) だけに見える
    private static void AddPatches(Piece piece, Texture2D tex, Vector2 origin, float h, float ppu, SpriteRenderer sr, Transform tr, Vector2 pivot, GameObject go, string spriteName)
    {
        if (piece.Patches == null) return;
        var ptr = go.transform;
        for (int i = 0; i + 5 < piece.Patches.Length; i += 6)
        {
            int sx = piece.Patches[i], sy = piece.Patches[i + 1], pw = piece.Patches[i + 2], ph = piece.Patches[i + 3];
            var bsp = Sprite.Create(tex, new Rect(origin.x + sx, origin.y + (h - sy - ph), pw, ph), new Vector2(0.5f, 0.5f), ppu, 0, SpriteMeshType.FullRect);
            bsp.name = spriteName + "-patch";
            Owned.Add(bsp);
            var bgo = new GameObject(go.name + "-patch") { layer = go.layer };
            var btr = bgo.transform;
            btr.SetParent(ptr, false);
            btr.position = PixelToWorld(tr, pivot, ppu, h, piece.Patches[i + 4] + pw * 0.5f, piece.Patches[i + 5] + ph * 0.5f) + new Vector3(0f, 0f, piece.Dz + 0.001f);
            var bsr = bgo.AddComponent<SpriteRenderer>();
            bsr.sprite = bsp;
            CopyLook(sr, bsr);
        }
    }

    // 引き伸ばす裏地 (Fills)。並びの後ろの物ほど手前に重ねる
    private static void AddFills(Piece piece, Texture2D tex, Vector2 origin, float h, float ppu, SpriteRenderer sr, Transform tr, Vector2 pivot, GameObject go, string spriteName)
    {
        if (piece.Fills == null) return;
        for (int i = 0; i + 7 < piece.Fills.Length; i += 8)
        {
            int sx = piece.Fills[i], sy = piece.Fills[i + 1], sw = piece.Fills[i + 2], sh = piece.Fills[i + 3], dw = piece.Fills[i + 6], dh = piece.Fills[i + 7];
            var fsp = Sprite.Create(tex, new Rect(origin.x + sx, origin.y + (h - sy - sh), sw, sh), new Vector2(0.5f, 0.5f), ppu, 0, SpriteMeshType.FullRect);
            fsp.name = spriteName + "-patch";
            Owned.Add(fsp);
            var fgo = new GameObject(go.name + "-patch") { layer = go.layer };
            var ftr = fgo.transform;
            ftr.SetParent(go.transform, false);
            ftr.position = PixelToWorld(tr, pivot, ppu, h, piece.Fills[i + 4] + Math.Abs(dw) * 0.5f, piece.Fills[i + 5] + dh * 0.5f) + new Vector3(0f, 0f, piece.Dz + FillGap - i / 8 * FillStep);
            ftr.localScale = new Vector3(dw / (float)sw, dh / (float)sh, 1f);
            var fsr = fgo.AddComponent<SpriteRenderer>();
            fsr.sprite = fsp;
            CopyLook(sr, fsr);
        }
    }

    private const int BakeLayer = 31; // 本編が使っていない層 (描く間だけ)
    private static Material _bakeMat;

    // 裏地で埋めた家具を 1 枚の絵に焼き直す (同じ画素の大きさ・同じ場所)。重ねたままだと、水面の板や影の写しが絵ごとに分かれて、つぎ目が見える。
    // できなければ重ねたまま使う
    private static void Flatten(Piece piece, Piece[] pieces, SpriteRenderer psr, Transform tr, Vector2 pivot, float ppu, float w, float h, Vector2 center)
    {
        // 絵の範囲 (絵の画素・左上が原点)
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        void Grow(float x, float y) { x0 = MathF.Min(x0, x); x1 = MathF.Max(x1, x); y0 = MathF.Min(y0, y); y1 = MathF.Max(y1, y); }
        for (int i = 0; i + 1 < piece.Poly.Length; i += 2) Grow(piece.Poly[i], piece.Poly[i + 1]);
        for (int i = 0; piece.Fills != null && i + 7 < piece.Fills.Length; i += 8)
        {
            Grow(piece.Fills[i + 4], piece.Fills[i + 5]);
            Grow(piece.Fills[i + 4] + Math.Abs(piece.Fills[i + 6]), piece.Fills[i + 5] + piece.Fills[i + 7]);
        }
        for (int i = 0; piece.Flips != null && i + 2 < piece.Flips.Length; i += 3)
        {
            var of = pieces[piece.Flips[i]].Poly;
            for (int j = 0; j + 1 < of.Length; j += 2) Grow(piece.Flips[i + 1] - of[j], of[j + 1] + piece.Flips[i + 2]);
        }
        for (int i = 0; piece.Twins != null && i + 2 < piece.Twins.Length; i += 3)
        {
            var of = pieces[piece.Twins[i]].Poly;
            for (int j = 0; j + 1 < of.Length; j += 2) Grow(of[j] + piece.Twins[i + 1], of[j + 1] + piece.Twins[i + 2]);
        }
        // 写した裏地は元の絵の範囲の外へ少し出ることがある (外は何も描かれていない)
        int pw = (int)(x1 - x0), ph = (int)(y1 - y0);
        if (pw < 1 || ph < 1) return;

        var go = psr.gameObject;
        var rs = go.GetComponentsInChildren<SpriteRenderer>(true);
        var was = new (int Layer, Material Mat, Color Tint)[rs.Length];
        for (int i = 0; i < rs.Length; i++) was[i] = (rs[i].gameObject.layer, rs[i].sharedMaterial, rs[i].color);
        if (!_bakeMat) _bakeMat = new Material(Shader.Find("Sprites/Default")) { name = "MrpSplitBake", hideFlags = HideFlags.HideAndDontSave };
        var prev = RenderTexture.active;
        var rt = RenderTexture.GetTemporary(pw, ph, 0, RenderTextureFormat.ARGB32);
        GameObject camGo = null;
        Texture2D t = null;
        bool done = false;
        try
        {
            foreach (var r in rs) { r.gameObject.layer = BakeLayer; r.sharedMaterial = _bakeMat; r.color = Color.white; }
            Vector3 a = PixelToWorld(tr, pivot, ppu, h, x0, y0), b = PixelToWorld(tr, pivot, ppu, h, x1, y1);
            camGo = new GameObject("MrpSplitCam");
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            cam.cullingMask = 1 << BakeLayer;
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 10f;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            camGo.transform.position = new Vector3((a.x + b.x) * 0.5f, (a.y + b.y) * 0.5f, go.transform.position.z - 5f);
            cam.orthographicSize = MathF.Abs(a.y - b.y) * 0.5f;
            cam.aspect = MathF.Abs(b.x - a.x) / MathF.Abs(a.y - b.y);
            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = null;
            RenderTexture.active = rt;
            t = new Texture2D(pw, ph, TextureFormat.RGBA32, false) { name = psr.sprite.name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            t.ReadPixels(new Rect(0, 0, pw, ph), 0, 0, false);
            byte[] raw = t.GetRawTextureData();
            // 透けの分が掛かった色で写るので戻す。左右反転の船では写った絵も裏返っている (家具の倍率がもう一度返す)
            bool mirror = b.x < a.x;
            var px = new byte[raw.Length];
            for (int y = 0; y < ph; y++)
                for (int x = 0; x < pw; x++)
                {
                    int s = (y * pw + (mirror ? pw - 1 - x : x)) * 4, d = (y * pw + x) * 4, al = raw[s + 3];
                    px[d + 3] = (byte)al;
                    if (al == 0) continue;
                    for (int c = 0; c < 3; c++) px[d + c] = (byte)Math.Min(255, (raw[s + c] * 255 + al / 2) / al);
                }
            t.LoadRawTextureData(px);
            t.Apply(false, true);
            // 家具の原点 (元の切り出しの真ん中・左下が原点の画素) は動かさない
            var sp = Sprite.Create(t, new Rect(0, 0, pw, ph), new Vector2((center.x - x0) / pw, (center.y - (h - y1)) / ph), ppu, 0, SpriteMeshType.FullRect);
            sp.name = psr.sprite.name;
            Owned.Add(t);
            Owned.Add(sp);
            psr.sprite = sp;
            t = null;
            done = true;
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"furniture split bake {go.name}: {e.Message}"); }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            if (camGo) UnityEngine.Object.DestroyImmediate(camGo);
            if (t) UnityEngine.Object.Destroy(t);
            for (int i = 0; i < rs.Length; i++) { rs[i].gameObject.layer = was[i].Layer; rs[i].sharedMaterial = was[i].Mat; rs[i].color = was[i].Tint; }
        }
        // すぐ後で子の絵を集めるので、今のフレームのうちに消す
        if (done) foreach (var r in rs) if (r != psr) UnityEngine.Object.DestroyImmediate(r.gameObject);
    }

    private const float FillGap = 0.0002f, FillStep = 0.00001f, ShadowGap = 0.00003f;

    // 描き込まれた影とにじみ (Shades): 影を持つ家具のすぐ手前。載っている箱より奥
    private static void AddShadows(Piece[] pieces, Transform[] made, Texture2D tex, Vector2 origin, float w, float h, float ppu, Vector2[] meshV, ushort[] meshT,
                                   SpriteRenderer sr, Transform tr, Vector2 pivot, string spriteName)
    {
        for (int k = 0; k < pieces.Length; k++)
        {
            if (pieces[k].Shades == null || !made[k]) continue;
            foreach (var s in pieces[k].Shades)
            {
                var ssp = Shape(tex, origin, w, h, ppu, s.Poly, meshV, meshT, true, pivot, out Vector2 sc, spriteName + "-" + pieces[k].Name + "-ink");
                if (!ssp) continue;
                var sgo = new GameObject(made[k].name + "-ink") { layer = sr.gameObject.layer };
                var str = sgo.transform;
                str.SetParent(made[k], false);
                str.position = tr.TransformPoint(new Vector3((sc.x - pivot.x) / ppu, (sc.y - pivot.y) / ppu, 0f)) + new Vector3(0f, 0f, pieces[k].Dz - ShadowGap);
                var ssr = sgo.AddComponent<SpriteRenderer>();
                ssr.sprite = ssp;
                CopyLook(sr, ssr);
                var of = new List<Transform> { made[k] };
                for (int j = 0; j < pieces.Length; j++) if (Array.IndexOf(s.With, pieces[j].Name) >= 0 && made[j]) of.Add(made[j]);
                Shadows.Add((sgo, of.ToArray()));
            }
        }
    }

    // 兄弟の裏地: この家具の少し奥 (自分の絵より奥・後ろの家具より手前)。自分の絵が透けている所 (手前の家具が隠していた所) だけに見える
    private static void AddTwins(Piece piece, Piece[] pieces, Texture2D tex, Vector2 origin, float w, float h, float ppu, Vector2[] meshV, ushort[] meshT,
                                 SpriteRenderer sr, Transform tr, Vector2 pivot, GameObject go, string spriteName)
    {
        var ptr = go.transform;
        for (int i = 0; piece.Flips != null && i + 2 < piece.Flips.Length; i += 3)
        {
            var fsp = Shape(tex, origin, w, h, ppu, pieces[piece.Flips[i]].Poly, meshV, meshT, true, pivot, out Vector2 fc, spriteName + "-patch");
            if (!fsp) continue;
            var fgo = new GameObject(go.name + "-flip") { layer = go.layer };
            var ftr = fgo.transform;
            ftr.SetParent(ptr, false);
            ftr.position = tr.TransformPoint(new Vector3((piece.Flips[i + 1] - fc.x - pivot.x) / ppu, (fc.y - piece.Flips[i + 2] - pivot.y) / ppu, 0f)) + new Vector3(0f, 0f, piece.Dz + FillGap);
            ftr.localScale = new Vector3(-1f, 1f, 1f);
            var fsr = fgo.AddComponent<SpriteRenderer>();
            fsr.sprite = fsp;
            CopyLook(sr, fsr);
        }
        if (piece.Twins == null) return;
        for (int i = 0; i + 2 < piece.Twins.Length; i += 3)
        {
            var src = pieces[piece.Twins[i]];
            int dx = piece.Twins[i + 1], dy = piece.Twins[i + 2];
            var tsp = Shape(tex, origin, w, h, ppu, src.Poly, meshV, meshT, true, pivot, out Vector2 tc, spriteName + "-twin");
            if (!tsp) continue;
            var tgo = new GameObject(go.name + "-twin") { layer = go.layer };
            var ttr = tgo.transform;
            ttr.SetParent(ptr, false);
            ttr.position = tr.TransformPoint(new Vector3((tc.x + dx - pivot.x) / ppu, (tc.y - dy - pivot.y) / ppu, 0f)) + new Vector3(0f, 0f, piece.Dz + 0.0005f);
            var tsr = tgo.AddComponent<SpriteRenderer>();
            tsr.sprite = tsp;
            CopyLook(sr, tsr);
        }
    }

    // 地面の影の絵 (Entry.ShadeChild) を家具ごとの範囲に分け、各家具の子にする。戻り = 影の絵の子 (無ければ null)
    private static Transform SplitShade(Entry entry, Transform tr, Piece[] pieces, Transform[] made)
    {
        Transform shade = entry.ShadeChild != null ? tr.Find(entry.ShadeChild) : null;
        var shadeSr = shade ? shade.GetComponent<SpriteRenderer>() : null;
        if (!shadeSr || !shadeSr.sprite) return shade;
        var ssp = shadeSr.sprite;
        MeshOf(ssp, out var sv, out var st);
        Vector2 sorigin = ssp.textureRect.position - ssp.textureRectOffset;
        for (int k = 0; k < pieces.Length; k++)
        {
            if (pieces[k].Shade == null || !made[k]) continue;
            var ksp = Shape(ssp.texture, sorigin, ssp.rect.width, ssp.rect.height, ssp.pixelsPerUnit, pieces[k].Shade, sv, st, true, ssp.pivot, out Vector2 sc, ssp.name + "-" + pieces[k].Name);
            if (!ksp) continue;
            var sgo = new GameObject(shade.name + "-" + pieces[k].Name) { layer = shade.gameObject.layer };
            var stf = sgo.transform;
            stf.SetParent(made[k], false);
            stf.localScale = shade.localScale;
            stf.position = shade.TransformPoint(new Vector3((sc.x - ssp.pivot.x) / ssp.pixelsPerUnit, (sc.y - ssp.pivot.y) / ssp.pixelsPerUnit, 0f));
            var ssr = sgo.AddComponent<SpriteRenderer>();
            ssr.sprite = ksp;
            CopyLook(shadeSr, ssr);
        }
        shadeSr.enabled = false;
        return shade;
    }

    // 絵 sp の範囲 poly (絵の画素・左上が原点) を切り出す。center = 切り出した範囲の真ん中 (絵の画素・左下が原点)。
    // 作った Sprite は呼び出し側が持つ (消すのも呼び出し側)
    internal static Sprite Cut(Sprite sp, int[] poly, string name, out Vector2 center)
    {
        center = default;
        if (!sp || !sp.texture || (sp.packed && (sp.packingMode == SpritePackingMode.Tight || sp.packingRotation != SpritePackingRotation.None))) return null;
        MeshOf(sp, out var meshV, out var meshT);
        int before = Owned.Count;
        var s = Shape(sp.texture, sp.textureRect.position - sp.textureRectOffset, sp.rect.width, sp.rect.height, sp.pixelsPerUnit, poly,
            meshV, meshT, true, sp.pivot, out center, name);
        if (Owned.Count > before) Owned.RemoveAt(Owned.Count - 1);
        return s;
    }

    // 範囲 (絵の画素・左上が原点) と元の網目の重なりの Sprite。
    // tight = 範囲を囲む最小の四角で切り出す (真ん中が pivot)・false = 元の絵と同じ四角と pivot (元の GameObject の絵を差し替える)
    private static Sprite Shape(Texture2D tex, Vector2 origin, float w, float h, float ppu, int[] poly, Vector2[] meshV, ushort[] meshT,
                                bool tight, Vector2 pivot, out Vector2 center, string name)
    {
        // 範囲 (左下が原点)。凸でない範囲は三角形に分け、元の網目の三角形をそれぞれで切って足し合わせる
        // (絵の範囲の透明な隙間には同じテクスチャの別の絵が詰めて置かれていることがあるので、範囲をそのまま四角で描かない)
        int n = poly.Length / 2;
        var region = new Vector2[n];
        for (int i = 0; i < n; i++) region[i] = new Vector2(poly[i * 2], h - poly[i * 2 + 1]);
        var parts = Triangulate(region);
        var verts = new List<Vector2>();
        var tris = new List<ushort>();
        var tri = new List<Vector2>(3);
        var clip = new Vector2[3];
        for (int r = 0; r + 2 < parts.Length; r += 3)
        {
            clip[0] = region[parts[r]]; clip[1] = region[parts[r + 1]]; clip[2] = region[parts[r + 2]];
            for (int t = 0; t + 2 < meshT.Length; t += 3)
            {
                tri.Clear();
                tri.Add(meshV[meshT[t]]); tri.Add(meshV[meshT[t + 1]]); tri.Add(meshV[meshT[t + 2]]);
                var cut = ClipConvex(tri, clip);
                if (cut.Count < 3) continue;
                int b = verts.Count;
                verts.AddRange(cut);
                for (int i = 1; i + 1 < cut.Count; i++) { tris.Add((ushort)b); tris.Add((ushort)(b + i)); tris.Add((ushort)(b + i + 1)); }
            }
        }
        center = default;
        if (verts.Count < 3 || tris.Count < 3) return null;

        float minX = 0f, minY = 0f, maxX = w, maxY = h;
        if (tight)
        {
            minX = float.MaxValue; minY = float.MaxValue; maxX = float.MinValue; maxY = float.MinValue;
            foreach (var v in verts)
            {
                minX = Math.Min(minX, v.x); maxX = Math.Max(maxX, v.x);
                minY = Math.Min(minY, v.y); maxY = Math.Max(maxY, v.y);
            }
            // 網目の縁の頂点は画素→世界→画素の往復で 54.00001 のように絵の外へわずかに出るので、切り上げた後に絵の四角へ収める
            // (はみ出すと Sprite.Create が投げる)
            minX = MathF.Max(0f, MathF.Floor(minX)); minY = MathF.Max(0f, MathF.Floor(minY));
            maxX = MathF.Min(w, MathF.Ceiling(maxX)); maxY = MathF.Min(h, MathF.Ceiling(maxY));
            if (maxX - minX < 1f || maxY - minY < 1f) return null;
        }
        float rw = maxX - minX, rh = maxY - minY;
        center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
        var piv = tight ? new Vector2(0.5f, 0.5f) : new Vector2(pivot.x / w, pivot.y / h);
        var s = Sprite.Create(tex, new Rect(origin.x + minX, origin.y + minY, rw, rh), piv, ppu, 0, SpriteMeshType.FullRect);
        s.name = name;
        Owned.Add(s);
        var local = new Vector2[verts.Count];
        for (int i = 0; i < local.Length; i++)
            local[i] = new Vector2(Math.Clamp(verts[i].x - minX, 0f, rw), Math.Clamp(verts[i].y - minY, 0f, rh));
        s.OverrideGeometry(local, tris.ToArray());
        return s;
    }

    // 凸の多角形 clip で多角形 poly を切る (どちら回りでもよい)
    private static List<Vector2> ClipConvex(List<Vector2> poly, Vector2[] clip)
    {
        float area = 0f;
        for (int i = 0; i < clip.Length; i++) { Vector2 a = clip[i], b = clip[(i + 1) % clip.Length]; area += a.x * b.y - b.x * a.y; }
        float sign = area >= 0f ? 1f : -1f;
        var cur = poly;
        for (int e = 0; e < clip.Length && cur.Count > 0; e++)
        {
            Vector2 e0 = clip[e], e1 = clip[(e + 1) % clip.Length];
            var next = new List<Vector2>(cur.Count + 2);
            for (int i = 0; i < cur.Count; i++)
            {
                Vector2 a = cur[i], b = cur[(i + 1) % cur.Count];
                float da = Cross(e0, e1, a) * sign, db = Cross(e0, e1, b) * sign;
                if (da >= 0f) next.Add(a);
                if ((da >= 0f) != (db >= 0f)) next.Add(a + (b - a) * (da / (da - db)));
            }
            cur = next;
        }
        return cur;
    }

    // 絵の画素 (左上が原点) → ワールド
    private static Vector3 PixelToWorld(Transform tr, Vector2 pivot, float ppu, float h, float px, float py) =>
        tr.TransformPoint(new Vector3((px - pivot.x) / ppu, (h - py - pivot.y) / ppu, 0f));

    private static void CopyLook(SpriteRenderer from, SpriteRenderer to)
    {
        to.sharedMaterial = from.sharedMaterial;
        to.color = from.color;
        to.sortingLayerID = from.sortingLayerID;
        to.sortingOrder = from.sortingOrder;
    }

    // 子が当たり判定 (と Transform) だけか
    private static bool OnlyColliders(Transform t)
    {
        if (t.childCount > 0) return false;
        bool any = false;
        foreach (var c in t.GetComponents<Component>())
        {
            string tn = c.GetIl2CppType().Name;
            if (tn == "Transform") continue;
            if (!tn.EndsWith("Collider2D")) return false;
            any = true;
        }
        return any;
    }

    // 点を含む家具 (どれにも入らなければ最後の家具 = 残りの塊)
    private static int Owner(Vector2 p, List<Vector2>[] areas)
    {
        for (int k = 0; k < areas.Length; k++) if (areas[k] != null && Inside(p, areas[k])) return k;
        return areas.Length - 1;
    }

    // 影の線を区間ごとに、区間の真ん中を含む家具の子 (層 10 の EdgeCollider2D) へ分ける。続いた区間は 1 本にまとめる
    private static void SplitShadow(Vector2[] world, Transform[] made, List<Vector2>[] areas, string name)
    {
        var run = new List<Vector2>();
        int last = -1;
        for (int i = 0; i + 1 < world.Length; i++)
        {
            Vector2 a = world[i], b = world[i + 1];
            int k = Owner((a + b) * 0.5f, areas);
            if (k != last)
            {
                AddShadow(run, last, made, name);
                run = new List<Vector2> { a };
                last = k;
            }
            run.Add(b);
        }
        AddShadow(run, last, made, name);
    }

    // 当たり判定の点の並び → ワールド (closed = 多角形なので最初の点を最後にも足して輪にする)
    private static Vector2[] World(Transform t, Vector2[] local, Vector2 off, bool closed)
    {
        var world = new Vector2[local.Length + (closed ? 1 : 0)];
        for (int i = 0; i < local.Length; i++) world[i] = t.TransformPoint(local[i] + off);
        if (closed && local.Length > 0) world[local.Length] = world[0];
        return world;
    }

    // 絵の網目 (絵の画素・左下が原点)
    private static void MeshOf(Sprite sp, out Vector2[] verts, out ushort[] tris)
    {
        var vs = sp.vertices;
        verts = new Vector2[vs.Length];
        float ppu = sp.pixelsPerUnit;
        Vector2 pivot = sp.pivot;
        for (int i = 0; i < vs.Length; i++) verts[i] = vs[i] * ppu + pivot;
        tris = sp.triangles;
    }

    private static void AddShadow(List<Vector2> run, int k, Transform[] made, string name)
    {
        if (k < 0 || run.Count < 2 || !made[k]) return;
        var go = new GameObject(name) { layer = ShadowLayer };
        var t = go.transform;
        t.SetParent(made[k], false);
        var ec = go.AddComponent<EdgeCollider2D>();
        var pts = new Vector2[run.Count];
        for (int i = 0; i < pts.Length; i++) pts[i] = t.InverseTransformPoint(run[i]);
        ec.points = pts;
    }

    private static bool Inside(Vector2 p, List<Vector2> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            Vector2 a = poly[i], b = poly[j];
            if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
        }
        return inside;
    }

    // 縦の線 x = edge で多角形を切る (keepRight = 線の右を残す)
    private static List<Vector2> ClipX(List<Vector2> poly, float edge, bool keepRight)
    {
        if (float.IsInfinity(edge)) return poly;
        var o = new List<Vector2>(poly.Count + 2);
        for (int i = 0; i < poly.Count; i++)
        {
            Vector2 a = poly[i], b = poly[(i + 1) % poly.Count];
            bool ia = keepRight ? a.x >= edge : a.x <= edge, ib = keepRight ? b.x >= edge : b.x <= edge;
            if (ia) o.Add(a);
            if (ia != ib)
            {
                float t = (edge - a.x) / (b.x - a.x);
                o.Add(new Vector2(edge, a.y + (b.y - a.y) * t));
            }
        }
        return o;
    }

    // 単純な多角形を三角形に分ける (耳を切る)
    private static ushort[] Triangulate(Vector2[] v)
    {
        int n = v.Length;
        var idx = new List<int>(n);
        for (int i = 0; i < n; i++) idx.Add(i);
        float area = 0f;
        for (int i = 0; i < n; i++) { Vector2 a = v[i], b = v[(i + 1) % n]; area += a.x * b.y - b.x * a.y; }
        float sign = area >= 0f ? 1f : -1f;
        var tris = new List<ushort>((n - 2) * 3);
        int guard = n * n;
        while (idx.Count > 3 && guard-- > 0)
        {
            bool cut = false;
            for (int i = 0; i < idx.Count; i++)
            {
                int ia = idx[(i + idx.Count - 1) % idx.Count], ib = idx[i], ic = idx[(i + 1) % idx.Count];
                Vector2 a = v[ia], b = v[ib], c = v[ic];
                if (Cross(a, b, c) * sign <= 0f) continue; // 凹んだ角
                bool inside = false;
                foreach (int k in idx)
                {
                    if (k == ia || k == ib || k == ic) continue;
                    if (v[k] == a || v[k] == b || v[k] == c) continue; // 幅 0 の切れ込みの両岸の同じ点は角の点そのもの
                    if (InTri(v[k], a, b, c, sign)) { inside = true; break; }
                }
                if (inside) continue;
                tris.Add((ushort)ia); tris.Add((ushort)ib); tris.Add((ushort)ic);
                idx.RemoveAt(i);
                cut = true;
                break;
            }
            if (!cut) break;
        }
        if (idx.Count == 3) { tris.Add((ushort)idx[0]); tris.Add((ushort)idx[1]); tris.Add((ushort)idx[2]); }
        return tris.ToArray();
    }

    private static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

    private static bool InTri(Vector2 p, Vector2 a, Vector2 b, Vector2 c, float sign) =>
        Cross(a, b, p) * sign >= 0f && Cross(b, c, p) * sign >= 0f && Cross(c, a, p) * sign >= 0f;

    // 作った Sprite を消す (GameObject は船と一緒に消える)
    private static void Clear()
    {
        foreach (var o in Owned) if (o) UnityEngine.Object.Destroy(o);
        Owned.Clear();
        Lids.Clear();
        Rests.Clear();
        Shadows.Clear();
        Piles.Clear();
        Layered.Clear();
    }
}
