using System;
using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Menu;

// 体に着る動く着せ替え (全身の「雷神の装甲」と、胴の「弔いのドレス」・頭の「弔いのヴェール」)。
// ドレスとヴェールは体の手前と奥に絵を重ねる別の作り (MrpBodySkin.Layers.cs)。
// 雷神の装甲は 2 つの部品でできている:
//  ・全身の装甲の絵: 立ち・歩きのコマでは、体の描画物の絵そのものを装甲の全身の絵 (本編のコマと同じ姿勢・同じ原点) に
//    差し替える。塗り分けは本編の型 (体 = R・影 = B・バイザー = G) なので、その人の色に塗られる。光る所は同じ絵の右半分。
//  ・体の模様 (梯子・入室など装甲の絵が無いコマ: 鋼の草摺・帯・背の装甲・体を走る光の筋と稲妻): 体の絵を塗るシェーダ (MRP/PlayerGradient) の _Rai で描く。体の絵そのものに
//    掛けるので、歩き・梯子・ベント・キルの絵など、どの姿勢でも体に付いたまま。2 色塗り・焦げとも重なる。
//  ・体から流れるプラズマの尾と体を包むオーラ: 背中の輪と同じシェーダ (MRP/CosmeticOrbit の種類 5 と 6) のメッシュ 1 つ (体の奥)。
//  ・クルーの輪郭から張り出す装甲 (角・肩当て・腕当て・腰の草摺): 同じシェーダの種類 7 の板のメッシュ 1 つ (体の手前・帽子より奥)。
//    帽子の子なので、帽子と同じく体の揺れに付いていく。
// 動きは全部シェーダが時刻から出す。CPU が毎フレームするのは、体の絵の材質が差し替わっていないかの確認・前後 (z)・
// 歩いているかの判定だけで、値は変わった時だけ書く
internal static partial class MrpBodySkin
{
    // 帯の大きさ (帽子の原点からの長さ)。確かめ用に cosmetic bodytune で変えられる
    internal static float Length = 1.7f, Width = 0.26f, Scale = 1f;
    // オーラの板の中心と半分の幅・高さ (帽子の原点から・+x が背中の側・帽子の座標は世界の約半分の大きさ)。
    // 中心は体の真ん中・体の縁が板の 0.45 倍ほどに来る大きさ。確かめ用に cosmetic auratune で変えられる
    internal static float AuraX = 0.04f, AuraY = -0.6f, AuraW = 1.8f, AuraH = 2.0f;
    // 装甲の部品の大きさと上下のずれ。確かめ用に cosmetic armortune で変えられる
    internal static float ArmorScale = 1f, ArmorY = 0f;
    private const int Segments = 28;

    private sealed class View
    {
        public GameObject Go;
        public Transform T;
        public MeshRenderer R;
        public Material M;
        public bool Shown, Flip, Moving, Placed;
        public ClipState Clip;
        public float Alpha = -1f, LastX, LastY, StillFor, Move, Seed = -1f;
        public int Order = int.MinValue;
        // 模様を掛けた体の絵とその材質 (差し替わったら掛け直す)
        public SpriteRenderer Body;
        public Material BodyMat;
        public IntPtr Sprite, BodyPtr, MatPtr;
        public float Mode, CheckAt;
        // 装甲の絵に差し替える前の本編の絵 (外した時に戻す)
        public Sprite Vanilla;
        // 着ている物の全身の絵
        public SuitArt Art;
        // 入室の光 (本編の体の形の白い光) を装甲の形にする間の控え
        public PlayerControl Owner;
        public SpriteRenderer Glow;
        public Material GlowOrig;
        public Color GlowColor;
        public bool GlowOn;
        public float SpawnUntil, GlowSearchAt;
        public int BodyColor = -1;
        public float BodyMove = -1f;
        // 装甲の部品 (体の手前)
        public GameObject AGo;
        public Transform AT;
        public MeshRenderer AR;
        public Material AM;
        public ClipState AClip;
        public bool AShown, AFlip, APlaced;
        public float AAlpha = -1f, ASeed = -1f;
        public int AOrder = int.MinValue;
    }

    private static readonly Dictionary<IntPtr, View> Views = new();
    private static Mesh _mesh, _armorMesh;
    private static Texture2D _armorAtlas;
    private static bool _armorFailed;
    private static readonly int MainTexId = Shader.PropertyToID("_MainTex");

    private static readonly int RaiId = Shader.PropertyToID("_Rai");
    private static readonly int RaiMoveId = Shader.PropertyToID("_RaiMove");
    private static readonly int RaiSeedId = Shader.PropertyToID("_RaiSeed");
    private static readonly int RaiOnId = Shader.PropertyToID("_RaiOn");
    private static readonly int AlphaId = Shader.PropertyToID("_Alpha");
    private static readonly int MoveId = Shader.PropertyToID("_Move");
    private static readonly int StencilCompId = Shader.PropertyToID("_StencilComp");
    private static readonly int StencilRefId = Shader.PropertyToID("_StencilRef");
    private static readonly int MaskLayerId = Shader.PropertyToID("_MaskLayer");
    private static readonly int MrpMaskedId = Shader.PropertyToID("_MrpMasked");

    // 枠で切り抜く所の写し (体の材質が替わった時だけ調べ直す)
    internal struct ClipState
    {
        public IntPtr Mat;
        public bool Sprite, Set;
        public float Comp, Ref;
    }

    // 背中の輪・帯を、体と同じ所だけに描く。
    //  ・会議の札の人形: 体は札ごとの番号 (_MaskLayer) と同じステンシルの所だけに描かれる (Unlit/SimpleMaskedPlayer)。
    //    同じ番号・同じ比べ方 (Equal) にしないと札の外や隣の札へはみ出す
    //  ・着せ替えの見本など SpriteMask で切る所: 帽子の絵と同じく、マスクの中 (1 以上) だけ
    //  ・それ以外: 切らない
    // 体が会議の札の切り抜き (札ごとの番号) で描かれているなら、その番号。違えば -1。材質ごとに 1 回だけ調べる
    // (同じ材質のシェーダを 2 色塗りの物へ替えても、札の人形かどうかと番号は変わらない)
    private static readonly Dictionary<IntPtr, float> CardOf = new();

    internal static float CardLayer(SpriteRenderer body)
    {
        var mat = body ? body.sharedMaterial : null;
        var ptr = mat != null ? mat.Pointer : IntPtr.Zero;
        if (ptr == IntPtr.Zero) return -1f;
        if (CardOf.TryGetValue(ptr, out float got)) return got;
        var sh = mat.shader;
        string name = sh ? sh.name : "";
        bool card = name == "Unlit/SimpleMaskedPlayer" || name == "MRP/PlayerGradient" && mat.GetFloat(MrpMaskedId) > 0.5f;
        got = card && mat.HasProperty(MaskLayerId) ? mat.GetFloat(MaskLayerId) : -1f;
        if (CardOf.Count > 256) CardOf.Clear();
        CardOf[ptr] = got;
        return got;
    }

    internal static void Stencil(Material m, SpriteRenderer body, SpriteRenderer f, ref ClipState c)
    {
        var mat = body ? body.sharedMaterial : null;
        var ptr = mat != null ? mat.Pointer : IntPtr.Zero;
        bool sprite = f && f.maskInteraction != SpriteMaskInteraction.None;
        if (c.Set && ptr == c.Mat && sprite == c.Sprite) return;
        c.Mat = ptr;
        c.Sprite = sprite;
        c.Set = true;
        float comp = 8f, rf = 1f;
        if (mat != null)
        {
            var sh = mat.shader;
            string name = sh ? sh.name : "";
            bool card = name == "Unlit/SimpleMaskedPlayer" || name == "MRP/PlayerGradient" && mat.GetFloat(MrpMaskedId) > 0.5f;
            if (card && mat.HasProperty(MaskLayerId)) { comp = 3f; rf = mat.GetFloat(MaskLayerId); }
            else if (sprite) comp = 4f;
        }
        else if (sprite) comp = 4f;
        if (comp != c.Comp) { c.Comp = comp; m.SetFloat(StencilCompId, comp); }
        if (rf != c.Ref) { c.Ref = rf; m.SetFloat(StencilRefId, rf); }
    }

    // 人ごとの稲妻の時刻のずれ (色は部屋の中で 1 人 1 つ)。背中の輪の太鼓も同じ値で光らせる
    internal static float SeedOf(int colorId) => (colorId * 0.618034f) % 1f;

    // 帽子の毎フレームの片付けの後に呼ぶ。full = 全身の物・body = 胴に重ねる物・head = 頭に重ねる物 (どれも null なら外す)
    internal static void Apply(HatParent hp, CosmeticsLayer layer, MrpCosmetics.Item full, MrpCosmetics.Item body, MrpCosmetics.Item head, bool show, SpriteRenderer f, float bodyZ, bool climb)
    {
        // 重ねる絵 (体の絵は本編のまま・手前と奥に絵を重ねる)。頭は胴より手前・奥も胴より体の側
        var bodyArt = LayerArtOf(body, null);
        var headArt = LayerArtOf(head, body);
        if (bodyArt != null || headArt != null)
        {
            var sr = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
            var bf = BodyFrame.Read(layer, sr, show);
            if (bodyArt != null) Layers(BodyLayerViews, hp, layer, bodyArt, bf, bodyZ, false);
            else LayersOff(BodyLayerViews, hp, layer);
            if (headArt != null) Layers(HeadLayerViews, hp, layer, headArt, bf, bodyZ, true);
            else LayersOff(HeadLayerViews, hp, layer);
        }
        else
        {
            LayersOff(BodyLayerViews, hp, layer);
            LayersOff(HeadLayerViews, hp, layer);
        }
        Suit(hp, layer, full is { Layered: false } ? full : null, show, f, bodyZ, climb);
    }

    // 体の絵ごと描き替える全身の物 (雷神の装甲)。item が null なら外す
    private static void Suit(HatParent hp, CosmeticsLayer layer, MrpCosmetics.Item item, bool show, SpriteRenderer f, float bodyZ, bool climb)
    {
        Views.TryGetValue(hp.Pointer, out var v);
        if (item == null)
        {
            if (v != null)
            {
                if (v.Shown && v.R) { v.R.enabled = false; v.Shown = false; }
                if (v.AShown && v.AR) { v.AR.enabled = false; v.AShown = false; }
                Unpaint(v, layer);
            }
            return;
        }
        if (v == null) Views[hp.Pointer] = v = new View();

        var body = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
        var art = ArtOf(item);
        if (v.Art != art)
        {
            // 着替えた: 前の物の絵を本編の絵へ戻してから、次の物の絵で差し替え直す
            if (v.Art != null) SwitchArt(v);
            v.Art = art;
        }
        Paint(v, body, layer.ColorId);
        if (v.GlowOn || Time.unscaledTime < v.SpawnUntil) SpawnGlow(v, body);
        // 帯・オーラ・装甲の部品は雷神の装甲だけ
        if (art != Raiment)
        {
            if (v.Shown && v.R) { v.R.enabled = false; v.Shown = false; }
            if (v.AShown && v.AR) { v.AR.enabled = false; v.AShown = false; }
            return;
        }
        float a = body ? body.color.a : 1f;

        // 帯
        var baseMat = Fx.MrpBundle.OrbitMaterial;
        if (!baseMat) return;
        if (!v.Go)
        {
            if (v.M) UnityEngine.Object.Destroy(v.M);
            Create(v, hp, baseMat, f);
        }
        bool want = show && !climb && (!body || body.enabled);
        if (!want)
        {
            if (v.Shown) { v.R.enabled = false; v.Shown = false; }
            if (v.AShown) { v.AR.enabled = false; v.AShown = false; }
            return;
        }

        bool flip = layer.FlipX;
        if (!v.Placed || flip != v.Flip)
        {
            v.Flip = flip;
            v.Placed = true;
            v.T.localPosition = Vector3.zero;
            // メッシュは +x が背中の側。右を向いている (背中が左) 時は裏返す
            v.T.localScale = new Vector3(flip ? Scale : -Scale, Scale, 1f);
        }

        var p = v.T.position;
        // 背中の輪 (体から 0.000004) より手前・体より奥
        float z = bodyZ + Math.Max(0.000002f, Math.Abs(bodyZ) * 0.000002f);
        if (p.z != z) v.T.position = new Vector3(p.x, p.y, z);

        float dx = p.x - v.LastX, dy = p.y - v.LastY;
        v.LastX = p.x; v.LastY = p.y;
        bool moved = dx * dx + dy * dy > 1e-7f;
        v.StillFor = moved ? 0f : v.StillFor + Time.deltaTime;
        bool moving = moved || v.Moving && v.StillFor < 0.12f;
        v.Moving = moving;
        float target = moving ? 1f : 0f;
        if (v.Move != target)
        {
            float step = Time.deltaTime / (moving ? 0.35f : 0.6f);
            v.Move = moving ? Math.Min(1f, v.Move + step) : Math.Max(0f, v.Move - step);
            v.M.SetFloat(MoveId, v.Move);
        }
        // 体の模様の裾のはためきも同じ値 (変わった時だけ)
        if (v.BodyMat && v.BodyMove != v.Move) { v.BodyMove = v.Move; v.BodyMat.SetFloat(RaiMoveId, v.Move); }

        if (a != v.Alpha) { v.Alpha = a; v.M.SetFloat(AlphaId, a); }
        float seed = SeedOf(layer.ColorId);
        if (seed != v.Seed) { v.Seed = seed; v.M.SetFloat(RaiSeedId, seed); }

        MrpBodySkin.Stencil(v.M, body, f, ref v.Clip);
        var by = body ? body : f;
        if (by)
        {
            int order = by.sortingOrder;
            if (order != v.Order) { v.Order = order; v.R.sortingLayerID = by.sortingLayerID; v.R.sortingOrder = order > 0 ? order - 1 : order; }
        }
        if (!v.Shown) { v.R.enabled = true; v.Shown = true; }
        // 装甲は帯で読んだ値 (向き・色の位相・切り抜き・段) をそのまま使う
        Armor(v, hp, baseMat, f, bodyZ, a, flip, seed);
    }

    // 体の絵の材質を MRP/PlayerGradient にして模様を点ける。本編の色の塗り直しや 2 色塗りの付け替えで
    // 材質やシェーダが戻ったら掛け直す
    private static void Paint(View v, SpriteRenderer body, int color)
    {
        var grad = Fx.MrpBundle.PlayerGradientShader;
        if (!body || !grad) return;
        var mat = body.sharedMaterial;
        var matPtr = mat != null ? mat.Pointer : IntPtr.Zero;
        // 同じ体・同じ材質なら、シェーダが本編へ戻されていないかは 0.2 秒ごとにだけ見る
        // (本編の色の塗り直しの後に 2 色塗りの付け替えが本編のシェーダへ戻すことがある)
        bool same = body.Pointer == v.BodyPtr && matPtr == v.MatPtr && matPtr != IntPtr.Zero && color == v.BodyColor;
        if (same && Time.unscaledTime < v.CheckAt || same && mat.shader == grad)
        {
            if (Time.unscaledTime >= v.CheckAt) v.CheckAt = Time.unscaledTime + 0.2f;
            // 草摺と帯は、体が絵の枠のいつもの所にいるコマ (立ち・歩き・梯子) の時だけ
            var sp = body.sprite;
            var ptr = sp != null ? sp.Pointer : IntPtr.Zero;
            if (ptr != v.Sprite)
            {
                // 本編のアニメが立ち・歩きのコマを書いたら装甲の絵へ差し替える (差し替えた絵のままなら何もしない)
                var suit = v.Art?.For(sp);
                if (suit != null && suit.Pointer != ptr)
                {
                    v.Vanilla = sp;
                    body.sprite = suit;
                    ptr = suit.Pointer;
                }
                // 入室の始めは体の絵が空のコマ (装甲の絵が無い) でも光は出ているので、本編の入室のコマなら光を見始める
                if (IsSpawn(sp)) v.SpawnUntil = Time.unscaledTime + 0.4f;
                v.Sprite = ptr;
                float mode = suit != null ? v.Art.Mode : v.Art != Raiment ? 0f : FullCloth(sp) ? 1f : 2f;
                if (mode != v.Mode) { v.Mode = mode; mat.SetFloat(RaiId, mode); }
            }
            return;
        }
        if (v.Body && v.Body != body && v.BodyMat) v.BodyMat.SetFloat(RaiId, 0f);
        Menu.CustomColors.ApplyGradient(body, color, solid: true);
        mat = body.sharedMaterial;
        if (!mat || mat.shader != grad) return;
        v.Sprite = IntPtr.Zero;
        v.Mode = v.Art == Raiment ? 1f : 0f;
        mat.SetFloat(RaiId, v.Mode);
        mat.SetFloat(RaiSeedId, SeedOf(color));
        mat.SetFloat(RaiMoveId, v.Move);
        v.Body = body;
        v.BodyMat = mat;
        v.BodyPtr = body.Pointer;
        v.MatPtr = mat.Pointer;
        v.CheckAt = Time.unscaledTime + 0.2f;
        v.BodyColor = color;
        v.BodyMove = v.Move;
    }

    private static readonly Dictionary<IntPtr, bool> FullOf = new();
    private static readonly HashSet<string> SeenNames = new();

    private static bool FullCloth(Sprite sp)
    {
        if (!sp) return false;
        if (FullOf.TryGetValue(sp.Pointer, out bool ok)) return ok;
        string n = sp.name ?? "";
        ok = n.StartsWith("Walk", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Idle", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Climb", StringComparison.OrdinalIgnoreCase);
        FullOf[sp.Pointer] = ok;
        if (SeenNames.Count < 64 && SeenNames.Add(n)) Plugin.Logger.LogInfo($"cosmetic body frame {n} cloth={ok}");
        return ok;
    }

    private static void Unpaint(View v, CosmeticsLayer layer)
    {
        GlowRestore(v);
        v.SpawnUntil = 0f;
        if (v.Body && v.Vanilla && IsSuit(v.Body.sprite)) v.Body.sprite = v.Vanilla;
        v.Vanilla = null;
        v.Sprite = IntPtr.Zero;
        if (!v.Body) { v.Body = null; v.BodyMat = null; v.BodyPtr = v.MatPtr = IntPtr.Zero; return; }
        if (v.BodyMat) v.BodyMat.SetFloat(RaiId, 0f);
        // 2 色塗りでも焦げてもいなければ本編のシェーダへ戻す (焦げている間は焦げの方が掛け直す)
        try { Menu.CustomColors.ApplyGradient(v.Body, layer ? layer.ColorId : v.BodyColor); }
        catch (Exception e) { Plugin.Logger.LogWarning($"cosmetic body restore: {e.Message}"); }
        v.Body = null;
        v.BodyMat = null;
        v.BodyPtr = v.MatPtr = IntPtr.Zero;
        v.BodyColor = -1;
    }

    // 装甲の部品: 体の手前・本編の帽子とバイザーより奥 (着せ替えは体から StepZ ずつ手前に並ぶので、その半分)
    private static void Armor(View v, HatParent hp, Material baseMat, SpriteRenderer f, float bodyZ, float a, bool flip, float seed)
    {
        // 装甲の全身の絵のコマでは、角や肩当ては絵の方に描いてある
        if (v.Mode == 3f)
        {
            if (v.AShown) { v.AR.enabled = false; v.AShown = false; }
            return;
        }
        if (!v.AGo)
        {
            var atlas = ArmorAtlas();
            if (!atlas) return;
            if (v.AM) UnityEngine.Object.Destroy(v.AM);
            var go = new GameObject("MrpBodyArmor") { layer = f ? f.gameObject.layer : hp.gameObject.layer };
            go.transform.SetParent(hp.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = ArmorMesh();
            var r = go.AddComponent<MeshRenderer>();
            var m = new Material(baseMat) { name = "MrpBodyArmor" };
            m.SetTexture(MainTexId, atlas);
            m.SetFloat(RaiOnId, 1f);
            r.sharedMaterial = m;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.enabled = false;
            v.AGo = go; v.AT = go.transform; v.AR = r; v.AM = m;
            v.AShown = false; v.APlaced = false; v.AClip = default; v.AOrder = int.MinValue; v.AAlpha = -1f; v.ASeed = -1f;
        }
        if (!v.APlaced || flip != v.AFlip)
        {
            v.AFlip = flip;
            v.APlaced = true;
            v.AT.localPosition = new Vector3(0f, ArmorY, 0f);
            v.AT.localScale = new Vector3(flip ? ArmorScale : -ArmorScale, ArmorScale, 1f);
        }
        var p = v.AT.position;
        float z = bodyZ - Math.Max(0.0000005f, Math.Abs(bodyZ) * 0.0000005f);
        if (p.z != z) v.AT.position = new Vector3(p.x, p.y, z);
        if (a != v.AAlpha) { v.AAlpha = a; v.AM.SetFloat(AlphaId, a); }
        if (seed != v.ASeed) { v.ASeed = seed; v.AM.SetFloat(RaiSeedId, seed); }
        if (v.Clip.Comp != v.AClip.Comp || v.Clip.Ref != v.AClip.Ref || !v.AClip.Set)
        {
            v.AClip = v.Clip;
            v.AM.SetFloat(StencilCompId, v.Clip.Comp);
            v.AM.SetFloat(StencilRefId, v.Clip.Ref);
        }
        // 段は体と同じ (帯は 1 段下)。帯が控えた体の段から戻す
        int order = v.Order;
        if (order != v.AOrder && order != int.MinValue) { v.AOrder = order; v.AR.sortingLayerID = v.R.sortingLayerID; v.AR.sortingOrder = order; }
        if (!v.AShown) { v.AR.enabled = true; v.AShown = true; }
    }

    private static Texture2D ArmorAtlas()
    {
        if (_armorAtlas) return _armorAtlas;
        if (_armorFailed) return null;
        var sp = Roles.ButtonIcons.Decode("Cosmetics", "candyraiment_armor", 100f, new Vector2(0.5f, 0.5f));
        if (!sp) { _armorFailed = true; return null; }
        _armorAtlas = sp.texture;
        _armorAtlas.wrapMode = TextureWrapMode.Clamp;
        _armorAtlas.filterMode = FilterMode.Bilinear;
        return _armorAtlas;
    }

    // 部品の板 (帽子の原点から・+x が背中の側・帽子の座標は世界の約半分の大きさ)。アトラスの並びは描く道具と同じ
    private static Mesh ArmorMesh()
    {
        if (_armorMesh) return _armorMesh;
        var pos = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var uv2 = new List<Vector4>();
        const float W = 1024f, H = 256f;
        void Quad(float cx, float cy, float hw, float hh, Rect px, bool mirror, float ph)
        {
            float u0 = px.xMin / W, u1 = px.xMax / W, v0 = 1f - px.yMax / H, v1 = 1f - px.yMin / H;
            if (mirror) (u0, u1) = (u1, u0);
            pos.Add(new Vector3(cx - hw, cy - hh, 0f)); uv0.Add(new Vector2(u0, v0));
            pos.Add(new Vector3(cx + hw, cy - hh, 0f)); uv0.Add(new Vector2(u1, v0));
            pos.Add(new Vector3(cx + hw, cy + hh, 0f)); uv0.Add(new Vector2(u1, v1));
            pos.Add(new Vector3(cx - hw, cy + hh, 0f)); uv0.Add(new Vector2(u0, v1));
            for (int i = 0; i < 4; i++) { uv1.Add(new Vector4(7f, 0f, 0f, 0f)); uv2.Add(new Vector4(ph, 0f, 0f, 0f)); }
        }
        // 奥から: 腰の草摺 (背中の側・顔の側は左右を返す)・肩当て・腕当て・角
        Quad(0.72f, -1.0f, 0.42f, 0.42f, new Rect(768, 0, 256, 256), false, 0.3f);
        Quad(-0.7f, -1.06f, 0.42f, 0.42f, new Rect(768, 0, 256, 256), true, 1.7f);
        Quad(0.8f, -0.2f, 0.6f, 0.6f, new Rect(256, 0, 256, 256), false, 2.9f);
        Quad(-0.82f, -0.6f, 0.46f, 0.46f, new Rect(512, 0, 256, 256), false, 4.1f);
        // 角: 額の環 (絵の下から 28% の所) が頭のてっぺんに乗る
        Quad(-0.03f, 0.6f, 1.0f, 0.75f, new Rect(0, 0, 256, 192), false, 5.3f);
        int quads = pos.Count / 4;
        var idx = new int[quads * 6];
        for (int i = 0; i < quads; i++)
        {
            int b = i * 4, k = i * 6;
            idx[k] = b; idx[k + 1] = b + 1; idx[k + 2] = b + 2;
            idx[k + 3] = b; idx[k + 4] = b + 2; idx[k + 5] = b + 3;
        }
        var mesh = new Mesh { name = "MrpBodyArmor" };
        mesh.vertices = pos.ToArray();
        mesh.SetUVs(0, uv0.ToArray());
        mesh.SetUVs(1, uv1.ToArray());
        mesh.SetUVs(2, uv2.ToArray());
        mesh.triangles = idx;
        mesh.bounds = new Bounds(new Vector3(0f, -0.3f, 0f), new Vector3(4f, 4f, 1f));
        mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _armorMesh = mesh;
        return mesh;
    }

    // 確かめ用: cosmetic armortune <大きさ> <上下>
    internal static string ArmorTune(string[] a)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var ns = System.Globalization.NumberStyles.Float;
        if (a.Length >= 3 && float.TryParse(a[1], ns, ci, out float sc) && float.TryParse(a[2], ns, ci, out float y))
        {
            ArmorScale = sc; ArmorY = y;
            foreach (var v in Views.Values) v.APlaced = false;
        }
        return $"armortune scale={ArmorScale} y={ArmorY}";
    }

    // 全身の絵 → 元の本編のコマ
    private static readonly Dictionary<IntPtr, Sprite> PlainOf = new();

    // 着せ替えの形が出ない本編のコマ (誰だか分からない影や、別の人の体の絵に使う)
    internal static Sprite Plain(Sprite sp) => sp && PlainOf.TryGetValue(sp.Pointer, out var v) && v ? v : sp;

    // ── 入室の光 ──
    // 本編は入室の座った姿の上に、体の形の白い光 (SpawnGlow の連番) を別の描画物で重ねて薄めていく。
    // 装甲を着ている間は、その描画物の絵を同じコマの装甲の絵にし、白い影絵で描く (濃さは本編のコマの濃さを色の不透明度へ)
    private static readonly Dictionary<IntPtr, bool> SpawnOf = new();
    private static Material _glowMat;

    private static bool IsSpawn(Sprite sp)
    {
        if (!sp) return false;
        if (SpawnOf.TryGetValue(sp.Pointer, out bool ok)) return ok;
        ok = (sp.name ?? "").StartsWith("Spawn", StringComparison.OrdinalIgnoreCase);
        if (SpawnOf.Count > 512) SpawnOf.Clear();
        SpawnOf[sp.Pointer] = ok;
        return ok;
    }

    private static void SpawnGlow(View v, SpriteRenderer body)
    {
        if (!body) return;
        if (!v.Glow)
        {
            // 光の描画物を探す (入室の間だけ・0.25 秒ごと・見つかれば覚える)
            if (Time.unscaledTime < v.GlowSearchAt) return;
            v.GlowSearchAt = Time.unscaledTime + 0.25f;
            if (!v.Owner) v.Owner = body.GetComponentInParent<PlayerControl>();
            if (!v.Owner) return;
            foreach (var r in v.Owner.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (r == body || !r.sprite) continue;
                if (!(r.sprite.name ?? "").StartsWith("SpawnGlow", StringComparison.Ordinal)) continue;
                v.Glow = r;
                break;
            }
            if (!v.Glow) return;
        }
        var g = v.Glow;
        var gs = g.sprite;
        var ptr = gs ? gs.Pointer : IntPtr.Zero;
        bool live = Time.unscaledTime < v.SpawnUntil;
        var art = v.Art;
        if (live && gs && art != null && !art.Self.Contains(ptr))
        {
            if (!art.GlowOf.TryGetValue(ptr, out var hit))
            {
                hit = (null, 0f);
                string n = gs.name ?? "";
                if (n.StartsWith("SpawnGlow", StringComparison.Ordinal) && int.TryParse(n.Substring(9), out int no) && no >= 1)
                {
                    // 体の絵がまだ空のコマ (入室の始め) の光は、最初の座った姿の形で
                    string want = no < 6 ? "Spawn0006" : $"Spawn{no:D4}";
                    hit = (art.Lookup(want), no <= SpawnGlowFade.Length ? SpawnGlowFade[no - 1] : 0f);
                }
                if (art.GlowOf.Count > 256) art.GlowOf.Clear();
                art.GlowOf[ptr] = hit;
            }
            if (!ReferenceEquals(hit.Art, null) && !hit.Art) { art.GlowOf.Remove(ptr); hit.Art = null; }
            if (hit.Art)
            {
                if (!v.GlowOn)
                {
                    v.GlowOrig = g.sharedMaterial;
                    v.GlowColor = g.color;
                    v.GlowOn = true;
                }
                var mat = GlowMat();
                if (mat && g.sharedMaterial != mat) g.sharedMaterial = mat;
                g.sprite = hit.Art;
                var c = v.GlowColor;
                g.color = new Color(c.r, c.g, c.b, c.a * hit.Fade);
                return;
            }
        }
        if (!live || gs && (art == null || !art.Self.Contains(ptr))) GlowRestore(v);
    }

    private static void GlowRestore(View v)
    {
        if (!v.GlowOn) return;
        v.GlowOn = false;
        var g = v.Glow;
        if (!g) return;
        if (IsSuit(g.sprite)) g.sprite = null;
        g.sharedMaterial = v.GlowOrig;
        g.color = v.GlowColor;
    }

    private static Material GlowMat()
    {
        if (_glowMat) return _glowMat;
        var grad = Fx.MrpBundle.PlayerGradientShader;
        if (!grad) return null;
        _glowMat = new Material(grad) { name = "MrpSuitGlow", hideFlags = HideFlags.HideAndDontSave };
        _glowMat.SetFloat(RaiId, 4f);
        return _glowMat;
    }

    // 部屋に入り直した: 絵のアドレスは使い回されるので、コマの判定の表を作り直す
    internal static void OnJoined()
    {
        FullOf.Clear(); CardOf.Clear(); SpawnOf.Clear();
        foreach (var art in Arts) { art.Of.Clear(); art.GlowOf.Clear(); }
        MournDress.Reset();
        SamuraiSash.Reset();
        MournVeil.Reset();
        MournVeilOn.Reset();
    }

    // ── 全身の絵 ──
    // 立ち・歩き・梯子・ベント・入室の本編のコマを、同じ姿勢・同じ原点の着せ替えの全身の絵へ差し替える。
    // 絵は 1 枚のアトラス (左半分 = 絵・右半分 = 同じ並びの光などの印) をコマごとに切って使う
    internal sealed class SuitArt
    {
        public readonly string Atlas;
        public readonly float Mode;          // 体の絵を塗るシェーダの _Rai (絵の読み方)
        private readonly int _h;
        private readonly (string Name, int X, int Y, int W, int H, float Px, float Py)[] _cells;
        public readonly Dictionary<IntPtr, Sprite> Of = new();     // 本編の絵 → 全身の絵 (無ければ null)
        public readonly HashSet<IntPtr> Self = new();              // 全身の絵そのもの
        public readonly Dictionary<IntPtr, (Sprite Art, float Fade)> GlowOf = new();
        private Dictionary<string, Sprite> _byName;
        private Texture2D _tex;
        private bool _failed;

        public SuitArt(string atlas, float mode, int h, (string, int, int, int, int, float, float)[] cells)
        {
            Atlas = atlas;
            Mode = mode;
            _h = h;
            _cells = cells;
        }

        // 本編の立ち・歩き・梯子・ベント・入室のコマなら対応する全身の絵、全身の絵ならそれ自身、それ以外は null
        public Sprite For(Sprite sp)
        {
            if (!sp) return null;
            var ptr = sp.Pointer;
            if (Self.Contains(ptr)) return sp;
            if (Of.TryGetValue(ptr, out var got))
            {
                if (ReferenceEquals(got, null) || got) return got;
                // シーンの切り替えで全身の絵が捨てられていた: 作り直す
                Forget();
            }
            got = Lookup(sp.name ?? "");
            if (!ReferenceEquals(got, null) && !got)
            {
                Forget();
                got = Lookup(sp.name ?? "");
            }
            if (Of.Count > 512) { Of.Clear(); PlainOf.Clear(); }
            Of[ptr] = got;
            if (!ReferenceEquals(got, null) && got) PlainOf[got.Pointer] = sp;
            return got;
        }

        public Sprite Lookup(string n)
        {
            var map = Sprites();
            if (map == null) return null;
            if (!map.TryGetValue(n, out var got) && SuitAlias.TryGetValue(n, out var alias)) map.TryGetValue(alias, out got);
            return got;
        }

        private void Forget()
        {
            Plugin.Logger.LogInfo($"cosmetic suit art {Atlas} lost, rebuilding (tex alive={(bool)_tex})");
            // テクスチャだけ生き残っていたら捨てる (作り直すたびに同じ大きさが残らないように)
            if (_tex) UnityEngine.Object.Destroy(_tex);
            _tex = null;
            _byName = null;
            Self.Clear();
            Of.Clear();
            PlainOf.Clear();
            GlowOf.Clear();
        }

        private Dictionary<string, Sprite> Sprites()
        {
            if (_byName != null || _failed) return _byName;
            var sheet = Roles.ButtonIcons.Decode("Cosmetics", Atlas, 100f, new Vector2(0.5f, 0.5f));
            if (!sheet) { _failed = true; return null; }
            var tex = sheet.texture;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            // 本編のアセットには同じコマが大文字小文字だけ違う名前でもある (Climbup / climbUp)
            _byName = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in _cells)
            {
                // 表の y は画像の上から。原点は本編のコマの原点と同じ所 (切り出しの中の割合)
                var sp = Sprite.Create(tex, new Rect(c.X, _h - c.Y - c.H, c.W, c.H), new Vector2(c.Px, c.Py), 100f, 0, SpriteMeshType.FullRect);
                sp.name = "MrpSuit_" + c.Name;
                // 静的な表からしか指さない絵は、シーンの切り替えの後片付けで捨てられる (使っていない物とみなされる)
                sp.hideFlags = HideFlags.HideAndDontSave;
                _byName[c.Name] = sp;
                Self.Add(sp.Pointer);
            }
            tex.hideFlags = HideFlags.HideAndDontSave;
            _tex = tex;
            // 読み込みに使った全体の絵は要らない (テクスチャは切り出した絵が使う)
            UnityEngine.Object.Destroy(sheet);
            return _byName;
        }
    }

    // 雷神の装甲の表は別の道具が書くので、静的な初期化の順に頼らず初めて使う時に作る
    private static SuitArt _raiment;
    private static SuitArt Raiment => _raiment ??= new SuitArt("candyraiment_suit", 3f, SuitH, SuitCells);
    private static SuitArt[] _arts;
    private static SuitArt[] Arts => _arts ??= new[] { Raiment };

    private static SuitArt ArtOf(MrpCosmetics.Item item) => Raiment;

    private static bool IsSuit(Sprite sp)
    {
        if (!sp) return false;
        var ptr = sp.Pointer;
        foreach (var art in Arts) if (art.Self.Contains(ptr)) return true;
        return false;
    }

    // 着替えた: 体の絵が前の物の全身の絵なら本編の絵へ戻し、入室の光も戻す (次のフレームで次の物の絵に差し替わる)
    private static void SwitchArt(View v)
    {
        GlowRestore(v);
        if (v.Body && v.Vanilla && IsSuit(v.Body.sprite)) v.Body.sprite = v.Vanilla;
        v.Vanilla = null;
        v.Sprite = IntPtr.Zero;
    }

    internal static void Forget(HatParent hp)
    {
        LayersForget(hp);
        if (!Views.TryGetValue(hp.Pointer, out var v)) return;
        Views.Remove(hp.Pointer);
        if (v.M) UnityEngine.Object.Destroy(v.M);
        if (v.AM) UnityEngine.Object.Destroy(v.AM);
    }

    // 背中の輪の材質に、雷神の装甲を着ているか (太鼓が稲妻と同じ時に光る) を書く
    internal static void SyncRing(Material ring, bool on, int color)
    {
        if (!ring) return;
        ring.SetFloat(RaiOnId, on ? 1f : 0f);
        ring.SetFloat(RaiSeedId, SeedOf(color));
    }

    internal static string Describe()
    {
        int n = 0, painted = 0;
        foreach (var v in Views.Values)
        {
            if (v.Shown) n++;
            if (v.BodyMat) painted++;
        }
        return $"bodydrawn={n} bodypainted={painted} {DescribeLayers()}";
    }

    // 確かめ用: cosmetic auratune <中心 x> <中心 y> <半分の幅> <半分の高さ>
    internal static string AuraTune(string[] a)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var ns = System.Globalization.NumberStyles.Float;
        if (a.Length >= 5 && float.TryParse(a[1], ns, ci, out float x) && float.TryParse(a[2], ns, ci, out float y)
            && float.TryParse(a[3], ns, ci, out float w) && float.TryParse(a[4], ns, ci, out float h))
        {
            AuraX = x; AuraY = y; AuraW = w; AuraH = h;
            Rebuild();
        }
        return $"auratune x={AuraX} y={AuraY} w={AuraW} h={AuraH}";
    }

    private static void Rebuild()
    {
        if (_mesh) { UnityEngine.Object.Destroy(_mesh); _mesh = null; }
        foreach (var v in Views.Values) { if (v.Go) UnityEngine.Object.Destroy(v.Go); v.Go = null; v.Placed = false; v.Shown = false; }
    }

    // 確かめ用: cosmetic bodytune <長さ> <幅> [大きさ]
    internal static string Tune(string[] a)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var ns = System.Globalization.NumberStyles.Float;
        if (a.Length >= 3 && float.TryParse(a[1], ns, ci, out float l) && float.TryParse(a[2], ns, ci, out float w))
        {
            Length = l; Width = w;
            if (a.Length >= 4 && float.TryParse(a[3], ns, ci, out float s)) Scale = s;
            Rebuild();
        }
        return $"bodytune len={Length} width={Width} scale={Scale}";
    }

    private static void Create(View v, HatParent hp, Material baseMat, SpriteRenderer f)
    {
        var go = new GameObject("MrpBodySkin") { layer = f ? f.gameObject.layer : hp.gameObject.layer };
        go.transform.SetParent(hp.transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = Mesh();
        var r = go.AddComponent<MeshRenderer>();
        var m = new Material(baseMat) { name = "MrpBodySkin" };
        m.SetFloat(RaiOnId, 1f);
        r.sharedMaterial = m;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        if (f) { r.sortingLayerID = f.sortingLayerID; r.sortingOrder = f.sortingOrder; }
        r.enabled = false;
        v.Go = go; v.T = go.transform; v.R = r; v.M = m;
        v.Shown = false; v.Placed = false; v.Clip = default; v.Order = int.MinValue; v.Alpha = -1f; v.Seed = -1f;
    }

    // プラズマの尾 2 本 (付け根から先へ Segments 区切りの帯)。形はシェーダが時刻から出すので、頂点には帯の中の位置だけを持たせる
    private static Mesh Mesh()
    {
        if (_mesh) return _mesh;
        var pos = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var uv2 = new List<Vector4>();
        var idx = new List<int>();
        // オーラ (帯より先に描く = 帯の奥)
        for (int c = 0; c < 4; c++)
        {
            pos.Add(new Vector3(c == 1 || c == 2 ? 1f : -1f, c >= 2 ? 1f : -1f, 0f));
            uv0.Add(Vector2.zero);
            uv1.Add(new Vector4(6f, AuraX, AuraY, 0f));
            uv2.Add(new Vector4(AuraW, AuraH, 0f, 0.62f));
        }
        idx.Add(0); idx.Add(1); idx.Add(2);
        idx.Add(0); idx.Add(2); idx.Add(3);
        for (int k = 0; k < 2; k++)
        {
            int start = pos.Count;
            float ph = k * 2.1f, len = Length * (k == 0 ? 1f : 0.8f), hue = k * 0.37f;
            for (int i = 0; i <= Segments; i++)
            {
                float s = i / (float)Segments;
                for (int side = -1; side <= 1; side += 2)
                {
                    pos.Add(Vector3.zero);
                    uv0.Add(Vector2.zero);
                    uv1.Add(new Vector4(5f, s, side, k));
                    uv2.Add(new Vector4(ph, len, Width, hue));
                }
            }
            for (int i = 0; i < Segments; i++)
            {
                int a = start + i * 2;
                idx.Add(a); idx.Add(a + 1); idx.Add(a + 3);
                idx.Add(a); idx.Add(a + 3); idx.Add(a + 2);
            }
        }
        var mesh = new Mesh { name = "MrpBodySkin" };
        mesh.vertices = pos.ToArray();
        mesh.SetUVs(0, uv0.ToArray());
        mesh.SetUVs(1, uv1.ToArray());
        mesh.SetUVs(2, uv2.ToArray());
        mesh.triangles = idx.ToArray();
        // 頂点はシェーダが動かすので、帯の届く範囲を囲っておく
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(6f, 6f, 1f));
        mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _mesh = mesh;
        return mesh;
    }
}
