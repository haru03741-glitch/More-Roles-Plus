using System;
using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Menu;

// 背中に浮かぶ動く着せ替え (今は「雷鼓」だけ)。
// 部品 (輪・太鼓・破片・光・火花) を板にして 1 つのメッシュへ並べ、動きは全部シェーダ (MRP/CosmeticOrbit) が
// 頂点の値と時刻から出す。CPU が毎フレームするのは、前後 (z) の確認と歩いているかの判定だけで、
// 向き・見える/見えない・濃さ・歩き始め/止まりは変わった時だけ書く。
// 置き場は本編の帽子 (HatParent) の子なので、体の揺れ・会議の札などの大きさにそのまま付いていく
internal static class MrpBackSkin
{
    // 輪の半径・輪の中心 (帽子の原点から。x は背中の側を + とする)。輪の大きさは物の拡縮で決める
    internal static float Radius = 1.05f, BackX = 0.15f, UpY = -0.02f;
    // 体と肌着の一番手前からどれだけ奥に置くか (本編の帽子の後ろの絵より奥・他の人の体より手前)
    private const float BehindZ = 0.000004f;
    // 梯子 (背中をこちらへ向けている) の時の手前へのずれ: 帽子・バイザー (体から 0.000001 ずつ手前に 3 段) よりさらに手前
    private const float FrontZ = 0.000005f;

    private sealed class View
    {
        public GameObject Go;
        public Transform T;
        public MeshRenderer R;
        public Material M;
        public bool Shown, Flip, Moving, Placed, Rai, Climb;
        public MrpBodySkin.ClipState Clip;
        public float Alpha = -1f, LastX, LastY, StillFor, Move;
        public int Order = int.MinValue, RaiColor = -1;
    }

    private static readonly Dictionary<IntPtr, View> Views = new();
    private static Mesh _mesh;
    private static Texture2D _atlas;
    private static bool _atlasFailed;

    // 帽子の毎フレームの片付けの後に呼ぶ。item が null なら隠す。raiment = 雷神の装甲も着ている (太鼓が稲妻と一緒に光る)。
    // climb = 梯子 (背中をこちらへ向けている): 輪は背中の真ん中に、体と帽子より手前に出す
    internal static void Apply(HatParent hp, CosmeticsLayer layer, MrpCosmetics.Item item, bool show, SpriteRenderer f, float bodyZ, bool raiment, bool climb)
    {
        Views.TryGetValue(hp.Pointer, out var v);
        if (item == null || !show)
        {
            if (v != null && v.Shown && v.R) { v.R.enabled = false; v.Shown = false; }
            return;
        }
        var baseMat = Fx.MrpBundle.OrbitMaterial;
        if (!baseMat || !Atlas()) return;
        if (v == null || !v.Go)
        {
            if (v != null && v.M) UnityEngine.Object.Destroy(v.M);
            v = Create(hp, baseMat, f);
            if (v == null) return;
            Views[hp.Pointer] = v;
        }

        // 向き: 輪の中心を背中の側へ (輪の絵は裏返さない。光は左上のまま)
        bool flip = layer.FlipX;
        if (!v.Placed || flip != v.Flip || climb != v.Climb)
        {
            v.Flip = flip;
            v.Climb = climb;
            v.Placed = true;
            v.T.localPosition = new Vector3(climb ? 0f : flip ? BackX : -BackX, UpY, 0f);
            v.T.localScale = new Vector3(Radius, Radius, 1f);
        }

        // 前後: 体と肌着の一番手前より少しだけ奥 (梯子の時は帽子より手前)
        var p = v.T.position;
        // z が大きい所 (着せ替えの見本など) では 0.000004 が float の刻みより細かく体と同じ z になるので、z の大きさに合わせて離す
        float z = climb ? bodyZ - Math.Max(FrontZ, Math.Abs(bodyZ) * FrontZ) : bodyZ + Math.Max(BehindZ, Math.Abs(bodyZ) * 0.000004f);
        if (p.z != z) v.T.position = new Vector3(p.x, p.y, z);

        // 歩いているか: 輪の位置が動いたか (止まって 0.12 秒で止まったとみなす)
        float dx = p.x - v.LastX, dy = p.y - v.LastY;
        v.LastX = p.x; v.LastY = p.y;
        bool moved = dx * dx + dy * dy > 1e-7f;
        v.StillFor = moved ? 0f : v.StillFor + Time.deltaTime;
        bool moving = moved || v.Moving && v.StillFor < 0.12f;
        v.Moving = moving;
        // 歩き始めは 0.35 秒で 1 へ、止まると 0.6 秒で 0 へ (変わっている間だけ書く)
        float target = moving ? 1f : 0f;
        if (v.Move != target)
        {
            float step = Time.deltaTime / (moving ? 0.35f : 0.6f);
            v.Move = moving ? Math.Min(1f, v.Move + step) : Math.Max(0f, v.Move - step);
            v.M.SetFloat(MoveId, v.Move);
        }

        // 濃さ: 体の濃さ (透明になる役職・幽霊) に合わせる
        var body = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
        float a = body ? body.color.a : 1f;
        if (a != v.Alpha) { v.Alpha = a; v.M.SetFloat(AlphaId, a); }
        int color = layer.ColorId;
        if (raiment != v.Rai || raiment && color != v.RaiColor) { v.Rai = raiment; v.RaiColor = color; MrpBodySkin.SyncRing(v.M, raiment, color); }

        // 会議の札・着せ替えの見本などの枠の中だけに出す所は、枠の外を切る (MrpBodySkin.Stencil)。
        // 描く順は体と同じ段にそろえ、前後は z で決める (帽子の段だと、段で並べる画面 (役職の紹介など) で体の手前に出る)
        MrpBodySkin.Stencil(v.M, body, f, ref v.Clip);
        var by = body ? body : f;
        if (by)
        {
            // 体の段は画面によって後から変わる (役職の紹介・会議の札など)。変わった時だけ書き直す
            int order = by.sortingOrder;
            // 段で並べる画面 (着せ替えの見本など・体の段が 0 より上) では z が効かないので、体の 1 段下へ置く。
            // 試合の中 (段 0) は床と同じ段なので下げずに z で体の後ろへ回す
            if (order != v.Order) { v.Order = order; v.R.sortingLayerID = by.sortingLayerID; v.R.sortingOrder = order > 0 ? order - 1 : order; }
        }

        if (!v.Shown) { v.R.enabled = true; v.Shown = true; }
    }

    internal static void Forget(HatParent hp)
    {
        if (!Views.TryGetValue(hp.Pointer, out var v)) return;
        Views.Remove(hp.Pointer);
        if (v.M) UnityEngine.Object.Destroy(v.M);
    }

    internal static int Drawn
    {
        get
        {
            int n = 0;
            foreach (var v in Views.Values) if (v.Shown) n++;
            return n;
        }
    }

    // 大きさと置き場を変えて出し直す (確認用)
    internal static void Tune(float r, float x, float y)
    {
        Radius = r; BackX = x; UpY = y;
        foreach (var v in Views.Values) v.Placed = false;
    }

    private static readonly int AlphaId = Shader.PropertyToID("_Alpha");
    private static readonly int MoveId = Shader.PropertyToID("_Move");
    private static readonly int SpinId = Shader.PropertyToID("_Spin");
    private static readonly int MainTexId = Shader.PropertyToID("_MainTex");

    private static View Create(HatParent hp, Material baseMat, SpriteRenderer f)
    {
        var go = new GameObject("MrpBackSkin") { layer = f ? f.gameObject.layer : hp.gameObject.layer };
        go.transform.SetParent(hp.transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = Mesh();
        var r = go.AddComponent<MeshRenderer>();
        var m = new Material(baseMat) { name = "MrpBackSkin" };
        m.SetTexture(MainTexId, _atlas);
        m.SetFloat(SpinId, 0.3f);
        r.sharedMaterial = m;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        if (f) { r.sortingLayerID = f.sortingLayerID; r.sortingOrder = f.sortingOrder; }
        r.enabled = false;
        return new View { Go = go, T = go.transform, R = r, M = m };
    }

    private static Texture2D Atlas()
    {
        if (_atlas) return _atlas;
        if (_atlasFailed) return null;
        var sp = Roles.ButtonIcons.Decode("Cosmetics", "candyraiko_atlas", 100f, new Vector2(0.5f, 0.5f));
        if (!sp) { _atlasFailed = true; return null; }
        _atlas = sp.texture;
        _atlas.wrapMode = TextureWrapMode.Clamp;
        _atlas.filterMode = FilterMode.Bilinear;
        return _atlas;
    }

    // ── 部品の並び ───────────────────────────────────────────
    // アトラス (1024 角・PNG の左上が原点の px) の中の場所。描く道具の並びと同じ

    private const float AtlasPx = 1024f;
    // 輪の絵 1 枚の半分の幅 (輪の半径を 1 として・外へ張り出す角まで入る。描く道具と同じ値)
    private const float RingCellR = 1.25f;
    private const float DrumCell = 0.46f;   // 太鼓の板の一辺 (輪の半径を 1 として)
    private const float KonCell = 0.14f;

    private static Mesh Mesh()
    {
        if (_mesh) return _mesh;
        var pos = new List<Vector3>();
        var uv0 = new List<Vector2>();
        var uv1 = new List<Vector4>();
        var uv2 = new List<Vector4>();

        void Quad(float half, Rect px, Vector4 a, Vector4 b)
        {
            float u0 = px.xMin / AtlasPx, u1 = px.xMax / AtlasPx;
            float v0 = 1f - px.yMax / AtlasPx, v1 = 1f - px.yMin / AtlasPx;
            pos.Add(new Vector3(-half, -half, 0f)); uv0.Add(new Vector2(u0, v0));
            pos.Add(new Vector3(half, -half, 0f)); uv0.Add(new Vector2(u1, v0));
            pos.Add(new Vector3(half, half, 0f)); uv0.Add(new Vector2(u1, v1));
            pos.Add(new Vector3(-half, half, 0f)); uv0.Add(new Vector2(u0, v1));
            for (int i = 0; i < 4; i++) { uv1.Add(a); uv2.Add(b); }
        }

        // 光 (輪のまわり・式で描く)。板の半分の幅は輪の 1.55 倍
        Quad(1.55f, new Rect(0, 0, 0, 0), new Vector4(3f, 1.55f, 0f, 0f), new Vector4(0f, 0f, 0f, 0f));
        // 輪
        // 縁の 4 px は使わない (光の絵の左端を引くと、隣の縞の絵の色がにじんで縦の線が出る)
        Quad(RingCellR * 504f / 512f, new Rect(4, 4, 504, 504), new Vector4(0f, 0f, 0f, 0f), Vector4.zero);
        // 破片 8 個 (太鼓の間・輪の上・装甲の欠片と雷の結晶が交互)。ゆっくり自分も回る。重く見せるため揺れと伸び縮みは小さく
        for (int k = 0; k < 8; k++)
        {
            float ang = (k + 0.5f) * Mathf.PI / 4f + Mathf.PI / 2f;
            Quad(KonCell * 0.5f, new Rect(64 * (k % 2), 640, 64, 64), new Vector4(2f, 1f, ang, 0.03f), new Vector4(k * 0.77f, 0.012f, 0.7f + 0.15f * (k % 3), 0f));
        }
        // 太鼓 8 個 (一番上から等間隔)。向きは上のままで首を振る
        for (int k = 0; k < 8; k++)
        {
            float ang = k * Mathf.PI / 4f + Mathf.PI / 2f;
            Quad(DrumCell * 0.5f, new Rect(128 * k, 512, 128, 128), new Vector4(1f, 1f, ang, 0.0f), new Vector4(k * 1.31f, 0.018f, 0.06f, 0f));
        }
        // 火花 10 個 (輪から外へ飛んで消える)
        for (int k = 0; k < 10; k++)
        {
            float ang = k * Mathf.PI * 2f / 10f;
            Quad(0.07f, new Rect(0, 0, 0, 0), new Vector4(4f, 1f, ang, 0.35f + 0.05f * (k % 4)), new Vector4(k * 0.613f, 0f, 0.07f, k / 10f));
        }

        int quads = pos.Count / 4;
        var idx = new int[quads * 6];
        for (int i = 0; i < quads; i++)
        {
            int v = i * 4, k = i * 6;
            idx[k] = v; idx[k + 1] = v + 1; idx[k + 2] = v + 2;
            idx[k + 3] = v; idx[k + 4] = v + 2; idx[k + 5] = v + 3;
        }
        var mesh = new Mesh { name = "MrpBackSkin" };
        mesh.vertices = pos.ToArray();
        mesh.SetUVs(0, uv0.ToArray());
        mesh.SetUVs(1, uv1.ToArray());
        mesh.SetUVs(2, uv2.ToArray());
        mesh.triangles = idx;
        // 頂点はシェーダが動かすので、動く範囲 (光の板と粒の行き先) を囲っておく
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(3.6f, 3.6f, 1f));
        mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _mesh = mesh;
        return mesh;
    }
}
