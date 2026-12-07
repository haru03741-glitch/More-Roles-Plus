using System;
using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Menu;

// 体に着る動く着せ替え (今は「雷神の装い」だけ)。2 つの部品でできている:
//  ・体の模様 (腰布・帯・体を走る稲妻): 体の絵を塗るシェーダ (MRP/PlayerGradient) の _Rai で描く。体の絵そのものに
//    掛けるので、歩き・梯子・ベント・キルの絵など、どの姿勢でも体に付いたまま。2 色塗り・焦げとも重なる。
//  ・体から流れる帯 (天衣): 背中の輪と同じシェーダ (MRP/CosmeticOrbit の種類 5) の帯のメッシュ 1 つ。
// 動きは全部シェーダが時刻から出す。CPU が毎フレームするのは、体の絵の材質が差し替わっていないかの確認・前後 (z)・
// 歩いているかの判定だけで、値は変わった時だけ書く
internal static class MrpBodySkin
{
    // 帯の大きさ (帽子の原点からの長さ)。確かめ用に cosmetic bodytune で変えられる
    internal static float Length = 1.7f, Width = 0.26f, Scale = 1f;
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
        public int BodyColor = -1;
        public float BodyMove = -1f;
    }

    private static readonly Dictionary<IntPtr, View> Views = new();
    private static Mesh _mesh;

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

    // 帽子の毎フレームの片付けの後に呼ぶ。item が null なら外す
    internal static void Apply(HatParent hp, CosmeticsLayer layer, MrpCosmetics.Item item, bool show, SpriteRenderer f, float bodyZ, bool climb)
    {
        Views.TryGetValue(hp.Pointer, out var v);
        if (item == null)
        {
            if (v == null) return;
            if (v.Shown && v.R) { v.R.enabled = false; v.Shown = false; }
            Unpaint(v, layer);
            return;
        }
        if (v == null) Views[hp.Pointer] = v = new View();

        var body = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
        Paint(v, body, layer.ColorId);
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
            // 腰布と帯は、体が絵の枠のいつもの所にいるコマ (立ち・歩き・梯子) の時だけ
            var sp = body.sprite;
            var ptr = sp != null ? sp.Pointer : IntPtr.Zero;
            if (ptr != v.Sprite)
            {
                v.Sprite = ptr;
                float mode = FullCloth(sp) ? 1f : 2f;
                if (mode != v.Mode) { v.Mode = mode; mat.SetFloat(RaiId, mode); }
            }
            return;
        }
        if (v.Body && v.Body != body && v.BodyMat) v.BodyMat.SetFloat(RaiId, 0f);
        Menu.CustomColors.ApplyGradient(body, color, solid: true);
        mat = body.sharedMaterial;
        if (!mat || mat.shader != grad) return;
        v.Sprite = IntPtr.Zero;
        v.Mode = 1f;
        mat.SetFloat(RaiId, 1f);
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

    // 部屋に入り直した: 絵のアドレスは使い回されるので、コマの判定の表を作り直す
    internal static void OnJoined() { FullOf.Clear(); CardOf.Clear(); }

    internal static void Forget(HatParent hp)
    {
        if (!Views.TryGetValue(hp.Pointer, out var v)) return;
        Views.Remove(hp.Pointer);
        if (v.M) UnityEngine.Object.Destroy(v.M);
    }

    // 背中の輪の材質に、雷神の装いを着ているか (太鼓が稲妻と同じ時に光る) を書く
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
        return $"bodydrawn={n} bodypainted={painted}";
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
            if (_mesh) { UnityEngine.Object.Destroy(_mesh); _mesh = null; }
            foreach (var v in Views.Values) { if (v.Go) UnityEngine.Object.Destroy(v.Go); v.Go = null; v.Placed = false; v.Shown = false; }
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

    // 帯 2 本 (付け根から先へ Segments 区切りの帯)。形はシェーダが時刻から出すので、頂点には帯の中の位置だけを持たせる
    private static Mesh Mesh()
    {
        if (_mesh) return _mesh;
        var pos = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var uv2 = new List<Vector4>();
        var idx = new List<int>();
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
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(5f, 5f, 1f));
        mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _mesh = mesh;
        return mesh;
    }
}
