using System.Collections.Generic;
using MoreRolesPlus.Roles;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 床の穴から見える下の階。視界の影と同じ考え方で、目から穴の縁を通る線の内側だけに下の階が見える:
// 上に立っている間は穴の中だけ、段を下りて目が床の高さへ近づくほど広がり、床を抜けると画面の全部になる。
// 見える範囲は立っている所だけで決まる (時間で進まないので、途中で引き返せば同じ道を戻る)。
// 下の階はマップの外の別の所にあるので、2 つ目のカメラで写して、同じ所に重なるようずらして貼る。
// 段の途中にいる人は下の階の側で描く (上の階にいる人は、床と一緒に隠れる)
internal static class FloorSight
{
    private const float FarEdge = 60f;        // 画面の外まで広がりきった時の端
    private const float NearEdge = 0.3f;      // 穴の縁が目の真下にある時も、これだけ離れている物として広げる
    // 本編の視界は、目から離れるほど暗くなり、届く端で影の濃さ (0.275 が残る) になる: 暗さ = 0.725 ×(距離 ÷ 届く距離)^1.6 (実機の画面で測った値)
    private const float ShadeAlpha = 0.725f, ShadePow = 1.6f, ShadeZ = -4.9f, EyeUp = 0.237f;
    private static readonly float[] ShadeAt = { 0f, 0.15f, 0.3f, 0.45f, 0.6f, 0.72f, 0.84f, 0.93f, 1f };
    private const int MaxHeight = 1080, Order = 30000, RingSteps = 48, Rings = 10, BodyEvery = 15;

    private static GameObject _go, _shade, _seal;
    private static MeshRenderer _mr;
    private static Camera _main, _cam;
    private static RenderTexture _rt;
    private static Material _mat, _shadeMat, _sealMat;
    private static Mesh _mesh, _ring;
    private static readonly Il2CppStructArray<Vector3> V = new(8L), RingV = new((long)(RingSteps * Rings));
    private static readonly Il2CppStructArray<Vector2> Uv = new(8L);
    private static readonly Il2CppStructArray<Color> Tint = new(8L);
    private static readonly List<(Transform T, Vector3 Local)> Moved = new();
    private static readonly List<DeadBody> Bodies = new();
    private static float _ringR = -1f;
    private static int _bodyTick;
    private static Sprite _dot;

    internal static float Shown { get; private set; } // 0 = 出していない・0〜1 = 目が床の高さへどこまで下りたか (確かめ用)
    internal static bool On => _go;

    // hole = 穴 (上の階の座標)・foot = 自分の足元 (上の階)・t = 下りた割合 (0 = 縁・1 = 床を抜ける所)・shift = 上の階の点を下の階の同じ所へ移すずれ。
    // 人とカメラが動き終わった後 (LateUpdate) に毎フレーム呼ぶ
    internal static void Draw(Rect hole, Vector2 foot, float t, Vector2 shift)
    {
        if (!_go && !Make()) return;
        Fit();
        Shown = t = FxMath.Clamp01(t);
        if (!_mr.enabled) _mr.enabled = true;
        Shape(hole, foot, t);
        Render(hole, foot, shift);
    }

    // カメラと描き先だけ用意しておく (段へ足を掛けた時と引き返した時に止まらない)
    internal static void Rest()
    {
        if (!_go && !Make()) return;
        Fit();
        if (Shown == 0f && !_mr.enabled) return;
        Shown = 0f;
        _bodyTick = 0; // 次に描く最初のコマで死体を拾い直す
        _mr.enabled = false;
    }

    internal static void Hide()
    {
        if (Shown == 0f && !_rt && !_go) return;
        Shown = 0f;
        if (_go) Object.Destroy(_go);
        if (_cam) { _cam.targetTexture = null; Object.Destroy(_cam.gameObject); }
        if (_shade) Object.Destroy(_shade);
        if (_rt) { _rt.Release(); Object.Destroy(_rt); }
        if (_mat) Object.Destroy(_mat);
        _go = _shade = _seal = null; // _seal はカメラの子なので一緒に消える
        _cam = null;
        _rt = null;
        _mat = null;
        Bodies.Clear();
        _bodyTick = 0;
    }

    private static bool Make()
    {
        Hide();
        var main = Camera.main;
        var shader = Shader.Find("UI/Default");
        if (!main || !shader) return false;
        _main = main;
        _go = FxRoot.NewOnCamera("MrpFloorSight", main);
        _go.transform.localPosition = FxMath.V3(0f, 0f, main.nearClipPlane + 0.45f);
        _mat = new Material(shader) { name = "MrpFloorSight", hideFlags = HideFlags.HideAndDontSave };
        if (!_mesh)
        {
            _mesh = new Mesh { name = "MrpFloorSight", hideFlags = HideFlags.HideAndDontSave };
            _mesh.vertices = V;
            _mesh.uv = Uv;
            _mesh.colors = Tint;
            // 0〜3 = 見えている四角・4〜7 = その外のぼけた縁
            _mesh.triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 1, 5, 4, 0, 1, 5, 2, 6, 5, 1, 2, 6, 3, 7, 6, 2, 3, 7, 0, 4, 7, 3, 0 };
            _mesh.bounds = new Bounds(Vector3.zero, FxMath.V3(FarEdge * 4f, FarEdge * 4f, 10f));
        }
        _go.AddComponent<MeshFilter>().sharedMesh = _mesh;
        _mr = _go.AddComponent<MeshRenderer>();
        _mr.sharedMaterial = _mat;
        _mr.sortingOrder = Order;
        _mr.enabled = false;
        var go = new GameObject("MrpFloorSightCam") { hideFlags = HideFlags.HideAndDontSave };
        _cam = go.AddComponent<Camera>();
        _cam.CopyFrom(main);
        int hidden = 0;
        var hud = Vanilla.Hud;
        if (hud && hud.ShadowQuad) hidden = 1 << hud.ShadowQuad.gameObject.layer; // 視界の影は上の階の形なので写さない
        _cam.cullingMask = main.cullingMask & ~hidden;
        _cam.clearFlags = CameraClearFlags.SolidColor;
        _cam.backgroundColor = Color.black;
        _cam.enabled = false; // 自分の手で描く (人を下の階の側へ寄せてから)
        MakeShade(shader);
        MakeSeal(shader);
        return true;
    }

    // 画面の大きさに描き先を合わせる (同じ大きさなら、床を抜けて本物のカメラへ替わる時に絵が変わらない)
    private static void Fit()
    {
        int h = Screen.height, w = Screen.width;
        if (h > MaxHeight) { w = (int)((long)w * MaxHeight / h); h = MaxHeight; }
        if (_rt && _rt.width == w && _rt.height == h) return;
        if (_rt) { _cam.targetTexture = null; _rt.Release(); Object.Destroy(_rt); }
        // 部屋の床と壁はステンシルで描くので、ステンシル付きの深度 (24) が要る
        _rt = new RenderTexture(w, h, 24) { name = "MrpFloorSight", hideFlags = HideFlags.HideAndDontSave };
        _cam.targetTexture = _rt;
        _mat.mainTexture = _rt;
    }

    // 見える範囲: 目 (自分の体の真ん中) から穴の 4 つの縁を通る線が、下の階のどこへ届くか
    private static void Shape(Rect hole, Vector2 foot, float t)
    {
        float s = t >= 0.999f ? 1000f : 1f / (1f - t);
        float grow = s - 1f;
        float x0 = Reach(foot.x - hole.xMin, s), x1 = Reach(hole.xMax - foot.x, s);
        float y0 = Reach(foot.y - hole.yMin, s), y1 = Reach(hole.yMax - foot.y, s);
        float soft = FxMath.Min(1.6f, 0.03f + grow * 0.22f);
        float alpha = FxMath.Clamp01(t * 6f); // 穴の中はどちらの絵も同じ段なので、入れ替わりは見えない
        var c = _main.transform.position;
        float hh = _main.orthographicSize, hw = hh * _main.aspect;
        float cx = foot.x - c.x, cy = foot.y - c.y;
        for (int i = 0; i < 8; i++)
        {
            float o = i < 4 ? 0f : soft;
            float x = (i & 3) is 0 or 3 ? cx - x0 - o : cx + x1 + o, y = (i & 3) < 2 ? cy - y0 - o : cy + y1 + o;
            V[i] = FxMath.V3(x, y, 0f);
            Uv[i] = FxMath.V2(x / hw * 0.5f + 0.5f, y / hh * 0.5f + 0.5f);
            Tint[i] = FxMath.Rgba(1f, 1f, 1f, i < 4 ? alpha : 0f);
        }
        _mesh.vertices = V;
        _mesh.uv = Uv;
        _mesh.colors = Tint;
    }

    private static float Reach(float d, float s) => FxMath.Min(FarEdge, d + (s - 1f) * FxMath.Max(d, NearEdge));

    private static void Render(Rect hole, Vector2 foot, Vector2 shift)
    {
        var c = _main.transform.position;
        _cam.orthographicSize = _main.orthographicSize;
        _cam.aspect = _main.aspect;
        var ct = _cam.transform;
        ct.position = FxMath.V3(c.x + shift.x, c.y + shift.y, c.z);
        ct.rotation = _main.transform.rotation;

        var lp = PlayerControl.LocalPlayer;
        var hud = Vanilla.Hud;
        bool dim = hud && hud.ShadowQuad && hud.ShadowQuad.gameObject.activeInHierarchy;
        float ex = foot.x + shift.x, ey = foot.y + shift.y + EyeUp, r = FarEdge;
        if (dim && lp && lp.lightSource) r = lp.lightSource.viewDistance;
        if (dim) Ring(ex, ey, r);
        Moved.Clear();
        try
        {
            foreach (var p in PlayerControl.AllPlayerControls)
            {
                if (!p) continue;
                Vector2 at = p.GetTruePosition();
                if (p == lp || FxMath.Abs(at.x - hole.center.x) < hole.width * 0.5f && at.y < hole.yMax - 0.05f && at.y > hole.yMin - 0.6f)
                    Move(p, shift.x, shift.y, shift.y / 1000f);
                else if (dim && Far(at, ex, ey, r)) Move(p, 0f, -4000f, 0f); // 視界の外の人は本編でも見えない
            }
            if (dim)
            {
                if (_bodyTick++ % BodyEvery == 0)
                {
                    Bodies.Clear();
                    foreach (var b in Object.FindObjectsOfType<DeadBody>()) Bodies.Add(b);
                }
                foreach (var b in Bodies)
                {
                    if (!b) continue;
                    var tr = b.transform;
                    var at = tr.position;
                    if (Far(FxMath.V2(at.x, at.y), ex, ey, r)) Children(tr, 0f, -4000f, 0f);
                }
                _shade.SetActive(true);
            }
            _seal.SetActive(true);
            _cam.Render();
        }
        finally
        {
            foreach (var (tr, local) in Moved) if (tr) tr.localPosition = local;
            Moved.Clear();
            if (_shade) _shade.SetActive(false);
            if (_seal) _seal.SetActive(false);
        }
    }

    private static bool Far(Vector2 at, float x, float y, float r)
    {
        float dx = at.x - x, dy = at.y - y;
        return dx * dx + dy * dy > r * r && dx * dx + dy * dy < 3600f; // 上の階など遠くの人は、どのみち写らない
    }

    private static void Move(PlayerControl p, float dx, float dy, float dz)
    {
        // 当たり判定を持つ根元は動かさず、絵の入った子だけを描く間ずらす
        Children(p.transform, dx, dy, dz);
        var pet = p.cosmetics ? p.cosmetics.CurrentPet : null;
        if (pet && !pet.transform.IsChildOf(p.transform)) Children(pet.transform, dx, dy, dz);
    }

    private static void Children(Transform root, float dx, float dy, float dz)
    {
        int n = root.childCount;
        for (int i = 0; i < n; i++)
        {
            var tr = root.GetChild(i);
            Moved.Add((tr, tr.localPosition));
            var at = tr.position;
            tr.position = FxMath.V3(at.x + dx, at.y + dy, at.z + dz);
        }
    }

    // 半透明の絵が重なった所は、写した絵も透けてしまう。最後に透け具合だけを 1 で塗りつぶす
    private static void MakeSeal(Shader shader)
    {
        if (!_sealMat)
        {
            _sealMat = new Material(shader) { name = "MrpFloorSightSeal", hideFlags = HideFlags.HideAndDontSave };
            _sealMat.mainTexture = Texture2D.whiteTexture;
            _sealMat.SetFloat("_ColorMask", 1f); // 1 = 透け具合だけ (ColorWriteMask.Alpha)
        }
        _seal = new GameObject("MrpFloorSightSeal");
        _seal.transform.SetParent(_cam.transform, false);
        _seal.transform.localPosition = FxMath.V3(0f, 0f, _cam.nearClipPlane + 0.2f);
        _seal.transform.localScale = FxMath.V3(FarEdge * 40f, FarEdge * 40f, 1f);
        var sr = _seal.AddComponent<SpriteRenderer>();
        if (!_dot) _dot = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpFloorSightDot");
        sr.sprite = _dot;
        sr.sharedMaterial = _sealMat;
        sr.sortingOrder = short.MaxValue;
        _seal.SetActive(false);
    }

    // ---- 視界の外の暗さ (下の階にいる時の視界と同じ丸) ----

    private static void MakeShade(Shader shader)
    {
        if (!_ring)
        {
            _ring = new Mesh { name = "MrpFloorSightRing", hideFlags = HideFlags.HideAndDontSave };
            var tint = new Il2CppStructArray<Color>((long)(RingSteps * Rings));
            var tris = new int[RingSteps * (Rings - 1) * 6];
            int k = 0;
            for (int i = 0; i < RingSteps; i++)
            {
                int a = i * Rings, b = (i + 1) % RingSteps * Rings;
                for (int q = 0; q < Rings; q++)
                {
                    float dark = ShadeAlpha * (q < Rings - 1 ? FxMath.Pow(ShadeAt[q], ShadePow) : 1f);
                    tint[a + q] = FxMath.Rgba(0f, 0f, 0f, dark);
                    if (q == Rings - 1) continue;
                    tris[k++] = a + q; tris[k++] = b + q; tris[k++] = a + q + 1;
                    tris[k++] = a + q + 1; tris[k++] = b + q; tris[k++] = b + q + 1;
                }
            }
            _ring.vertices = RingV;
            _ring.colors = tint;
            _ring.triangles = tris;
            _ring.bounds = new Bounds(Vector3.zero, FxMath.V3(FarEdge * 4f, FarEdge * 4f, 10f));
        }
        _ringR = -1f;
        if (!_shadeMat) _shadeMat = new Material(shader) { name = "MrpFloorSightShade", hideFlags = HideFlags.HideAndDontSave };
        _shadeMat.mainTexture = Texture2D.whiteTexture;
        _shade = new GameObject("MrpFloorSightShade") { hideFlags = HideFlags.HideAndDontSave };
        _shade.AddComponent<MeshFilter>().sharedMesh = _ring;
        var mr = _shade.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _shadeMat;
        _shade.SetActive(false);
    }

    private static void Ring(float x, float y, float r)
    {
        _shade.transform.position = FxMath.V3(x, y, ShadeZ);
        if (FxMath.Abs(r - _ringR) < 0.01f) return;
        _ringR = r;
        for (int i = 0; i < RingSteps; i++)
        {
            float a = i * 2f * FxMath.PI / RingSteps, cos = FxMath.Cos(a), sin = FxMath.Sin(a);
            for (int q = 0; q < Rings; q++)
            {
                float d = q < Rings - 1 ? r * ShadeAt[q] : FarEdge * 1.5f;
                RingV[i * Rings + q] = FxMath.V3(cos * d, sin * d, 0f);
            }
        }
        _ring.vertices = RingV;
    }
}
