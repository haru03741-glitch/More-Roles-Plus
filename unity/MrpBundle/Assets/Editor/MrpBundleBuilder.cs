// Based on https://github.com/waffle-ful/Aeterna-End-K-not unity/FxBundle/Assets/Editor/FxBundleBuilder.cs (GPL-3.0)
using System.IO;
using UnityEditor;
using UnityEngine;

// AssetBundle mrp_fx のビルド入口 (Unity バッチモードで呼ばれる)。
// 毎回 Assets/Generated に素材を作り直してから焼く:
//   noise.png    … 継ぎ目なく敷き詰められる雲状のノイズ (128px・繰り返し)
//   cells.png    … 細胞模様 (ボロノイ・繰り返し)。割れ口を角張らせる
//   terrain.mat  … MRP/TerrainSprite (損傷マスクで穴と焦げを描く部屋の絵用)
//   water.mat    … MRP/Water (床の水たまり・噴き出し。CPU が書いた水の量の絵から見た目を決める)
//   water_wade.mat … MRP/Water の _Mode 2 (水に浸かったクルー・小物の手前に置く水面)
//   firefloor.mat / flame.mat … MRP/Fire (床の照りと油の膜 / 立ち上がる炎。CPU が書いた升ごとの火の値から見た目を決める)
//   playergrad.mat … MRP/PlayerGradient (2 色のグラデーションのクルー。シェーダだけを使う)
//   riftwarp.mat … MRP/RiftWarp (空間の裂け目: 描き上がった画面を斬った線に沿ってせん断する)
//   mapmelt.mat … MRP/MapMelt (別の空間へ移る時: 止めた画面が溶けて暗くなり、液が引いて移った先が見える)
//   overgrow.mat / overgrowmelt.mat / overgrowtree.mat … MRP/Overgrow* (体が根と花に呑まれる / その途中で倒れてヘドロへ崩れる / 太い根がねじり上がって木になる)
//   katanaplate.mat / katanaframe.mat / katanaflash.mat / katanaattire.mat … MRP/Katana* (必殺技の演出: 生の画面を板に貼る / 事前に描いたコマ / 被害者の白の閃き / 攻撃者の着せ替えを隠れる割合で重ねる)
//   uifire.mat … MRP/UiFire (立ち合いの HUD の炎: 体力のバーから立つ炎・回避の枠の炎の輪)
//   uibar.mat … MRP/UiBar (立ち合いの HUD の体力のバー・中央の鍔・顔の額縁)
//   novabeam.mat … MRP/NovaBeam (ノヴァの光線: 先へ広がるプラズマの筒)
//   cosmeticorbit.mat … MRP/CosmeticOrbit (背中に浮かぶ輪の着せ替え: 頂点の値と時刻だけで回す)
//   floordepth.mat … MRP/FloorDepth (床の上の厚みのある絵: 色に続けて画素ごとの奥行きを書き、人と前後させる)
//   darkship.mat … MRP/DarkShip (停電した飛行船の灯り: 描き上がった絵に光の地図の色を掛ける)
//   echoveil.mat … MRP/EchoVeil (時のこだまの間の画面: 外側から色が抜け、景色が二重にずれる)
//   flighttoon.mat / flightbolt.mat / flightsky.mat / flightfx.mat … MRP/Flight* (3D の艦隊戦: 船のトゥーンと縁取り / 光弾 / 宇宙の背景 / 火花・炎・煙・塵)
//   flightcity.mat / flightlamp.mat / flightnight.mat / flightcar.mat / flightcarglow.mat … 夜の街 (ビル・地面・塔 / 航空障害灯 / 夜空 / 車の立体 / 車の灯)
//   noise_*.wav  … 壁を壊した音 (爆発・叩く・崩れる)。tools/make-break-sounds.py が先に書き出しておく
// シェーダはマテリアルから参照されるので一緒に入る。ターゲットごとに描画 API 向けへ変換される
// (Windows = Direct3D11、Android = GLES3 / Vulkan)。
public static class MrpBundleBuilder
{
    private const string Folder = "Assets/Generated";
    private const string BundleName = "mrp_fx";
    private const int NoiseSize = 128;

    public static void Build() => BuildFor(BuildTarget.StandaloneWindows64, "Build");

    public static void BuildAndroid() => BuildFor(BuildTarget.Android, Path.Combine("Build", "android"));

    private static void BuildFor(BuildTarget target, string outDir)
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", "Generated");

        Shader terrain = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/TerrainSprite.shader");
        if (terrain == null)
        {
            Debug.LogError("MrpBundleBuilder: TerrainSprite shader not found");
            EditorApplication.Exit(2);
            return;
        }

        Texture2D noise = MakeNoise();
        Texture2D cells = MakeCells();

        string matPath = Folder + "/terrain.mat";
        var mat = new Material(terrain) { name = "terrain" };
        mat.SetTexture("_Noise", noise);
        mat.SetTexture("_Cells", cells);
        mat.SetFloat("_EdgeJag", 0.6f);
        AssetDatabase.DeleteAsset(matPath);
        AssetDatabase.CreateAsset(mat, matPath);
        Tag(matPath);

        Shader waterShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/Water.shader");
        if (waterShader == null)
        {
            Debug.LogError("MrpBundleBuilder: Water shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string waterPath = Folder + "/water.mat";
        var water = new Material(waterShader) { name = "water" };
        water.SetTexture("_Noise", noise);
        AssetDatabase.DeleteAsset(waterPath);
        AssetDatabase.CreateAsset(water, waterPath);
        Tag(waterPath);
        string wadePath = Folder + "/water_wade.mat";
        var wade = new Material(waterShader) { name = "water_wade" };
        wade.SetTexture("_Noise", noise);
        wade.SetFloat("_Mode", 2f);
        AssetDatabase.DeleteAsset(wadePath);
        AssetDatabase.CreateAsset(wade, wadePath);
        Tag(wadePath);

        Shader fireShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/Fire.shader");
        if (fireShader == null)
        {
            Debug.LogError("MrpBundleBuilder: Fire shader not found");
            EditorApplication.Exit(2);
            return;
        }
        foreach (var (file, mode) in new[] { ("firefloor", 0f), ("flame", 1f) })
        {
            string firePath = Folder + "/" + file + ".mat";
            var fire = new Material(fireShader) { name = file };
            fire.SetTexture("_Noise", noise);
            fire.SetFloat("_Mode", mode);
            AssetDatabase.DeleteAsset(firePath);
            AssetDatabase.CreateAsset(fire, firePath);
            Tag(firePath);
        }

        Shader gradShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/PlayerGradient.shader");
        if (gradShader == null)
        {
            Debug.LogError("MrpBundleBuilder: PlayerGradient shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string gradPath = Folder + "/playergrad.mat";
        AssetDatabase.DeleteAsset(gradPath);
        AssetDatabase.CreateAsset(new Material(gradShader) { name = "playergrad" }, gradPath);
        Tag(gradPath);

        Shader riftShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/RiftWarp.shader");
        if (riftShader == null)
        {
            Debug.LogError("MrpBundleBuilder: RiftWarp shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string riftPath = Folder + "/riftwarp.mat";
        AssetDatabase.DeleteAsset(riftPath);
        AssetDatabase.CreateAsset(new Material(riftShader) { name = "riftwarp" }, riftPath);
        Tag(riftPath);

        Shader meltShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/MapMelt.shader");
        if (meltShader == null)
        {
            Debug.LogError("MrpBundleBuilder: MapMelt shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string meltPath = Folder + "/mapmelt.mat";
        AssetDatabase.DeleteAsset(meltPath);
        AssetDatabase.CreateAsset(new Material(meltShader) { name = "mapmelt" }, meltPath);
        Tag(meltPath);

        // 体が根と花に呑まれる (育ち) と、その途中で倒れてヘドロへ崩れる (連番は材質と一緒に読む)
        foreach (var (shaderName, matName) in new[] { ("Overgrow", "overgrow"), ("OvergrowMelt", "overgrowmelt") })
        {
            Shader sh = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/" + shaderName + ".shader");
            if (sh == null)
            {
                Debug.LogError("MrpBundleBuilder: " + shaderName + " shader not found");
                EditorApplication.Exit(2);
                return;
            }
            string path = Folder + "/" + matName + ".mat";
            AssetDatabase.DeleteAsset(path);
            var m = new Material(sh) { name = matName };
            m.SetTexture("_Noise", noise);
            m.SetTexture("_ColorTex", GrowMap("Assets/Textures/overgrow_color.png", true, true));
            m.SetTexture("_TimeTex", GrowMap("Assets/Textures/overgrow_time.png", false, false));
            if (matName == "overgrowmelt")
            {
                m.SetTexture("_MeltA", GrowMap("Assets/Textures/overgrow_melt_a.png", false, false));
                m.SetTexture("_MeltB", GrowMap("Assets/Textures/overgrow_melt_b.png", false, true));
            }
            AssetDatabase.CreateAsset(m, path);
            Tag(path);
        }

        Shader treeShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/OvergrowTree.shader");
        if (treeShader == null)
        {
            Debug.LogError("MrpBundleBuilder: OvergrowTree shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string treePath = Folder + "/overgrowtree.mat";
        AssetDatabase.DeleteAsset(treePath);
        var tree = new Material(treeShader) { name = "overgrowtree" };
        tree.SetTexture("_TreeTex", GrowMap("Assets/Textures/overgrow_tree.png", true, true, 4096));
        tree.SetTexture("_TreeTime", GrowMap("Assets/Textures/overgrow_tree_time.png", false, false));
        AssetDatabase.CreateAsset(tree, treePath);
        Tag(treePath);

        // 船の床を走るひびと、揺さぶられた天井から落ちる物・船の外の街・魔界の街へ変わる地面
        foreach (var (shaderName, matName) in new[] { ("HullCrack", "hullcrack"), ("HullDust", "hulldust"), ("OuterCity", "outercity"), ("MakaiGround", "makaiground"), ("PropMelt", "propmelt") })
        {
            Shader sh = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/" + shaderName + ".shader");
            if (sh == null)
            {
                Debug.LogError("MrpBundleBuilder: " + shaderName + " shader not found");
                EditorApplication.Exit(2);
                return;
            }
            string path = Folder + "/" + matName + ".mat";
            AssetDatabase.DeleteAsset(path);
            var m = new Material(sh) { name = matName };
            m.SetTexture("_Noise", noise);
            if (matName == "hullcrack") m.SetTexture("_Cells", cells);
            AssetDatabase.CreateAsset(m, path);
            Tag(path);
        }

        foreach (string name in new[] { "KatanaPlate", "KatanaFrame", "KatanaFlash", "KatanaAttire" })
        {
            Shader sh = AssetDatabase.LoadAssetAtPath<Shader>($"Assets/Shaders/{name}.shader");
            if (sh == null)
            {
                Debug.LogError($"MrpBundleBuilder: {name} shader not found");
                EditorApplication.Exit(2);
                return;
            }
            string mp = $"{Folder}/{name.ToLowerInvariant()}.mat";
            AssetDatabase.DeleteAsset(mp);
            AssetDatabase.CreateAsset(new Material(sh) { name = name.ToLowerInvariant() }, mp);
            Tag(mp);
        }

        Shader uiFireShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/UiFire.shader");
        if (uiFireShader == null)
        {
            Debug.LogError("MrpBundleBuilder: UiFire shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string uiFirePath = Folder + "/uifire.mat";
        AssetDatabase.DeleteAsset(uiFirePath);
        var uiFire = new Material(uiFireShader) { name = "uifire" };
        uiFire.SetTexture("_Noise", noise);
        AssetDatabase.CreateAsset(uiFire, uiFirePath);
        Tag(uiFirePath);

        Shader uiBarShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/UiBar.shader");
        if (uiBarShader == null)
        {
            Debug.LogError("MrpBundleBuilder: UiBar shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string uiBarPath = Folder + "/uibar.mat";
        AssetDatabase.DeleteAsset(uiBarPath);
        var uiBar = new Material(uiBarShader) { name = "uibar" };
        uiBar.SetTexture("_Noise", noise);
        AssetDatabase.CreateAsset(uiBar, uiBarPath);
        Tag(uiBarPath);

        Shader novaBeamShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/NovaBeam.shader");
        if (novaBeamShader == null)
        {
            Debug.LogError("MrpBundleBuilder: NovaBeam shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string novaBeamPath = Folder + "/novabeam.mat";
        AssetDatabase.DeleteAsset(novaBeamPath);
        var novaBeam = new Material(novaBeamShader) { name = "novabeam" };
        novaBeam.SetTexture("_Noise", noise);
        AssetDatabase.CreateAsset(novaBeam, novaBeamPath);
        Tag(novaBeamPath);

        // 背中に浮かぶ輪の着せ替え (アトラスは DLL に埋め込んだ PNG を試合の側で貼る)
        Shader orbitShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/CosmeticOrbit.shader");
        if (orbitShader == null)
        {
            Debug.LogError("MrpBundleBuilder: CosmeticOrbit shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string orbitPath = Folder + "/cosmeticorbit.mat";
        AssetDatabase.DeleteAsset(orbitPath);
        AssetDatabase.CreateAsset(new Material(orbitShader) { name = "cosmeticorbit" }, orbitPath);
        Tag(orbitPath);

        Shader floorDepth = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/FloorDepth.shader");
        if (floorDepth == null)
        {
            Debug.LogError("MrpBundleBuilder: FloorDepth shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string floorDepthPath = Folder + "/floordepth.mat";
        AssetDatabase.DeleteAsset(floorDepthPath);
        AssetDatabase.CreateAsset(new Material(floorDepth) { name = "floordepth" }, floorDepthPath);
        Tag(floorDepthPath);

        Shader darkShip = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/DarkShip.shader");
        if (darkShip == null)
        {
            Debug.LogError("MrpBundleBuilder: DarkShip shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string darkShipPath = Folder + "/darkship.mat";
        AssetDatabase.DeleteAsset(darkShipPath);
        AssetDatabase.CreateAsset(new Material(darkShip) { name = "darkship" }, darkShipPath);
        Tag(darkShipPath);

        Shader echoVeil = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/EchoVeil.shader");
        if (echoVeil == null)
        {
            Debug.LogError("MrpBundleBuilder: EchoVeil shader not found");
            EditorApplication.Exit(2);
            return;
        }
        string echoVeilPath = Folder + "/echoveil.mat";
        AssetDatabase.DeleteAsset(echoVeilPath);
        AssetDatabase.CreateAsset(new Material(echoVeil) { name = "echoveil" }, echoVeilPath);
        Tag(echoVeilPath);

        // 3D の艦隊戦: 船 (トゥーン + 縁取り)・光弾・宇宙の背景
        foreach (var (shaderName, matName) in new[] { ("FlightToon", "flighttoon"), ("FlightBolt", "flightbolt"), ("FlightSky", "flightsky"), ("FlightFx", "flightfx"), ("FlightCity", "flightcity"), ("FlightLamp", "flightlamp"), ("FlightNight", "flightnight"), ("FlightCar", "flightcar"), ("FlightCarGlow", "flightcarglow"), ("FlightMirage", "flightmirage"), ("FlightPost", "flightpost"), ("FlightSludge", "flightsludge"), ("FlightGate", "flightgate"), ("FlightGateCity", "flightgatecity"), ("MournPrint", "mournprint") })
        {
            Shader sh = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/" + shaderName + ".shader");
            if (sh == null)
            {
                Debug.LogError("MrpBundleBuilder: " + shaderName + " shader not found");
                EditorApplication.Exit(2);
                return;
            }
            string path = Folder + "/" + matName + ".mat";
            AssetDatabase.DeleteAsset(path);
            var m = new Material(sh) { name = matName };
            if (matName == "flightsky" || matName == "flightfx" || matName == "flightcity" || matName == "flightnight" || matName == "flightgate" || matName == "flightgatecity") m.SetTexture("_Noise", noise);
            if (matName == "flightfx")
            {
                // 煙と土煙の連番 (流体シミュレーションに 6 方向から光を当てて焼いた物)。コマの縁を隣と混ぜない
                m.SetTexture("_SmokeA", ScanMap("Assets/Textures/smoke6_a.png", TextureWrapMode.Clamp, 1));
                m.SetTexture("_SmokeB", ScanMap("Assets/Textures/smoke6_b.png", TextureWrapMode.Clamp, 1));
                m.SetTexture("_FireA", ScanMap("Assets/Textures/fire6_a.png", TextureWrapMode.Clamp, 1));
                m.SetTexture("_FireB", ScanMap("Assets/Textures/fire6_b.png", TextureWrapMode.Clamp, 1));
            }
            if (matName == "flightcity")
            {
                // 瓦礫と床版の材質 (写真測量の一式を詰めた物)
                m.SetTexture("_RubA", ScanMap("Assets/Textures/rubble_a.png"));
                m.SetTexture("_RubN", ScanMap("Assets/Textures/rubble_n.png"));
                m.SetTexture("_SlabA", ScanMap("Assets/Textures/slab_a.png"));
                m.SetTexture("_SlabN", ScanMap("Assets/Textures/slab_n.png"));
            }
            if (matName == "flightsludge")
            {
                m.SetTexture("_Surf", UiMap("Assets/Textures/sludge_surface.png", TextureWrapMode.Repeat));
                m.SetTexture("_Drip", UiMap("Assets/Textures/sludge_drip.png", TextureWrapMode.Clamp));
            }
            AssetDatabase.CreateAsset(m, path);
            Tag(path);
        }

        // 化物の肌の地図は材質に付けず、束の中の単独の素材にする (材質に付けると、化物の出ない試合でも材質と一緒に読まれる)
        SkinMap("Assets/Textures/boss_albedo.png");
        SkinMap("Assets/Textures/boss_normal.png");

        BreakSounds.ImportAll(Folder, BundleName);

        AssetDatabase.SaveAssets();

        Directory.CreateDirectory(outDir);
        AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(outDir, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle, target);
        if (manifest == null)
        {
            Debug.LogError("MrpBundleBuilder: BuildAssetBundles returned null");
            EditorApplication.Exit(2);
            return;
        }

        Debug.Log($"MrpBundleBuilder: built [{string.Join(",", manifest.GetAllAssetBundles())}] target={target} assets=[{string.Join(",", AssetDatabase.GetAssetPathsFromAssetBundle(BundleName))}]");
    }

    private static Texture2D MakeNoise()
    {
        string path = Folder + "/noise.png";
        var tex = new Texture2D(NoiseSize, NoiseSize, TextureFormat.RGBA32, false);
        var rnd = new System.Random(20261004);
        int[] cells = { 4, 8, 16, 32 };
        float[] weights = { 0.5f, 0.27f, 0.15f, 0.08f };
        var grids = new float[cells.Length][];
        var raw = new float[NoiseSize * NoiseSize];
        for (int o = 0; o < cells.Length; o++)
        {
            grids[o] = new float[cells[o] * cells[o]];
            for (int k = 0; k < grids[o].Length; k++) grids[o][k] = (float)rnd.NextDouble();
        }

        for (int y = 0; y < NoiseSize; y++)
        for (int x = 0; x < NoiseSize; x++)
        {
            float v = 0f;
            for (int o = 0; o < cells.Length; o++)
            {
                int n = cells[o];
                float fx = x * n / (float)NoiseSize, fy = y * n / (float)NoiseSize;
                int x0 = (int)fx, y0 = (int)fy;
                float tx = fx - x0, ty = fy - y0;
                tx = tx * tx * (3f - 2f * tx);
                ty = ty * ty * (3f - 2f * ty);
                float[] g = grids[o];
                float a = g[y0 % n * n + x0 % n], b = g[y0 % n * n + (x0 + 1) % n];
                float c = g[(y0 + 1) % n * n + x0 % n], d = g[(y0 + 1) % n * n + (x0 + 1) % n];
                v += weights[o] * Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), ty);
            }

            v = Mathf.Clamp01((v - 0.5f) * 1.8f + 0.5f);
            raw[y * NoiseSize + x] = v;
        }

        // G = 周りの画素とならした値 (細い線を引く模様で、線がぎざぎざにならない)
        for (int y = 0; y < NoiseSize; y++)
        for (int x = 0; x < NoiseSize; x++)
        {
            float sum = 0f, all = 0f;
            for (int j = -4; j <= 4; j++)
            for (int i = -4; i <= 4; i++)
            {
                float k = Mathf.Exp(-(i * i + j * j) / 5f);
                sum += k * raw[(y + j + NoiseSize) % NoiseSize * NoiseSize + (x + i + NoiseSize) % NoiseSize];
                all += k;
            }
            float v = raw[y * NoiseSize + x];
            tex.SetPixel(x, y, new Color(v, sum / all, v, 1f));
        }

        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = false;
        importer.mipmapEnabled = false;
        importer.wrapMode = TextureWrapMode.Repeat;
        importer.filterMode = FilterMode.Bilinear;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.isReadable = false;
        importer.assetBundleName = BundleName;
        importer.SaveAndReimport();

        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // 細胞模様 (繰り返し可能なボロノイ): 画素 = いちばん近い種点の乱数値。割れ口を細胞の境目に沿った角張った形にする
    private static Texture2D MakeCells()
    {
        const int size = 512, sites = 14;
        string path = Folder + "/cells.png";
        var rnd = new System.Random(7);
        var sx = new float[sites * sites];
        var sy = new float[sites * sites];
        var sv = new float[sites * sites];
        for (int j = 0; j < sites; j++)
        for (int i = 0; i < sites; i++)
        {
            int k = j * sites + i;
            sx[k] = (i + 0.15f + (float)rnd.NextDouble() * 0.7f) / sites;
            sy[k] = (j + 0.15f + (float)rnd.NextDouble() * 0.7f) / sites;
            sv[k] = (float)rnd.NextDouble();
        }
        // 値を順位に置き換える (並びは同じまま、種点ごとに違う 8 bit にする)
        int n = sites * sites;
        var order = new int[n];
        for (int k = 0; k < n; k++) order[k] = k;
        System.Array.Sort(order, (a, b) => sv[a] != sv[b] ? sv[a].CompareTo(sv[b]) : a.CompareTo(b));
        for (int r = 0; r < n; r++) sv[order[r]] = (r + 0.5f) / n;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
            int ci = (int)(u * sites), cj = (int)(v * sites);
            float best = float.MaxValue, val = 0;
            for (int dj = -1; dj <= 1; dj++)
            for (int di = -1; di <= 1; di++)
            {
                int ii = (ci + di + sites) % sites, jj = (cj + dj + sites) % sites;
                int k = jj * sites + ii;
                float px = sx[k] + (ci + di - ii) / (float)sites;
                float py = sy[k] + (cj + dj - jj) / (float)sites;
                float d = (u - px) * (u - px) + (v - py) * (v - py);
                if (d < best) { best = d; val = sv[k]; }
            }
            tex.SetPixel(x, y, new Color(val, val, val, 1f));
        }
        File.WriteAllBytes(path, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = false;
        importer.mipmapEnabled = false;
        importer.wrapMode = TextureWrapMode.Repeat;
        importer.filterMode = FilterMode.Point; // 細胞の境目をくっきり
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.isReadable = false;
        importer.assetBundleName = BundleName;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // 繰り返して貼る材質の地図 (色+高さ / 法線+粗さ+くぼみ)。値は色空間を変えずに読み、斜めから見てもぼけないよう
    // 異方性の縮小版を持たせる。4 つの値を別々に使うので、混ざりにくい形式 (PC = BC7・スマホ = ASTC) にする
    // aniso = 斜めから見る面のぼけを防ぐ読みの数 (カメラを向いた板の連番は 1 = 重さだけ増えるので使わない)
    private static Texture2D ScanMap(string path, TextureWrapMode wrap = TextureWrapMode.Repeat, int aniso = 8)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        if (importer == null)
        {
            Debug.LogError("MrpBundleBuilder: missing " + path);
            EditorApplication.Exit(2);
            return null;
        }
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = false;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = false;
        importer.mipmapEnabled = true;
        importer.wrapMode = wrap;
        importer.filterMode = FilterMode.Trilinear;
        importer.anisoLevel = aniso;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.maxTextureSize = 1024;
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Standalone", overridden = true, maxTextureSize = 1024, format = TextureImporterFormat.BC7 });
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = 1024, format = TextureImporterFormat.ASTC_6x6 });
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // 化物の肌の地図: 色空間を変えずに読み、遠くでちらつかないよう縮小版を持たせ、端末ごとの圧縮で入れる。
    // 4 つの値を別々の用途に使うので、値どうしが混ざりにくい形式 (PC = BC7・スマホ = ASTC) にする
    private static Texture2D SkinMap(string path)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        if (importer == null)
        {
            Debug.LogError("MrpBundleBuilder: missing " + path);
            EditorApplication.Exit(2);
            return null;
        }
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = false;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = false;
        importer.mipmapEnabled = true;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Trilinear;
        importer.anisoLevel = 4;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.maxTextureSize = 2048;
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Standalone", overridden = true, maxTextureSize = 2048, format = TextureImporterFormat.BC7 });
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = 2048, format = TextureImporterFormat.ASTC_6x6 });
        importer.assetBundleName = BundleName;
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // 呑まれる絵の層と、現れる時刻・流れのずれ。packed = 圧縮してよい (時刻とずれは値がそのまま形になるので圧縮しない)
    private static Texture2D GrowMap(string path, bool mips, bool packed, int size = 2048)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        if (importer == null)
        {
            Debug.LogError("MrpBundleBuilder: missing " + path);
            EditorApplication.Exit(2);
            return null;
        }
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = false;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = false;
        importer.mipmapEnabled = mips;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.maxTextureSize = size;
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Standalone", overridden = true, maxTextureSize = size, format = packed ? TextureImporterFormat.BC7 : TextureImporterFormat.RGBA32 });
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = size, format = packed ? TextureImporterFormat.ASTC_4x4 : TextureImporterFormat.RGBA32 });
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    // 画面の部品の地図 (法線と高さ): 色の変換なし・縮めた版なし・材質と一緒に読む
    private static Texture2D UiMap(string path, TextureWrapMode wrapU)
    {
        var importer = (TextureImporter)AssetImporter.GetAtPath(path);
        if (importer == null)
        {
            Debug.LogError("MrpBundleBuilder: missing " + path);
            EditorApplication.Exit(2);
            return null;
        }
        importer.textureType = TextureImporterType.Default;
        importer.sRGBTexture = false;
        importer.alphaSource = TextureImporterAlphaSource.FromInput;
        importer.alphaIsTransparency = false;
        importer.mipmapEnabled = false;
        importer.wrapModeU = wrapU;
        importer.wrapModeV = TextureWrapMode.Clamp;
        importer.filterMode = FilterMode.Bilinear;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.maxTextureSize = 1024;
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Standalone", overridden = true, maxTextureSize = 1024, format = TextureImporterFormat.BC7 });
        importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "Android", overridden = true, maxTextureSize = 1024, format = TextureImporterFormat.ASTC_4x4 });
        importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    private static void Tag(string path)
    {
        AssetImporter importer = AssetImporter.GetAtPath(path);
        if (importer == null || importer.assetBundleName == BundleName) return;
        importer.assetBundleName = BundleName;
        importer.SaveAndReimport();
    }
}
