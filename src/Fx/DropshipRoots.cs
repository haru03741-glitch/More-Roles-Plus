using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Roles;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// 深淵の太い幹が、停まっている壊れた船 (ファングル) を何重にも巻いて締め上げる (引いていく綱は DropshipTow)。
// 幹は 1 本ずつ立体で描いた絵 (dropship_roots.png)。船の裏から縁を越えて出て、上を渡り、反対の縁から裏へ回り込む所までが 1 本。
// 伸びる間は、道筋に沿って絵を帯に切った網で見せる: まだ届いていない所は先端へ畳み、先端の近くは絵を細く絞って尖らせる。
// 伸び切ったら絵 1 枚へ替え、全部が巻き終わると一度に締まる。親 (船の絵) と一緒に動くので、巻き終わった後は毎フレームの仕事が無い
internal static partial class DropshipRoots
{
    private readonly record struct Plan(int U, int V, int X, int Y, int W, int H, float At, float Sec, float R, float[] P);

    internal const float WrapSec = 2.25f;  // 巻き始めてから締まるまで
    private const float TightSec = 0.28f;  // 締まる動きの長さ
    private const float Loose = 0.028f;    // 締まる前の幹の浮き (船に対する割合)
    private const float Ppu = 100f, HalfW = 950f, HalfH = 750f; // 船の絵の真ん中 (描いた画面の画素)
    private const float Taper = 5.5f;      // 先端の尖った所の長さ (点の数)

    private sealed class Strand
    {
        public Plan Plan;
        public GameObject Strip, Still;
        public Mesh M;
        public Il2CppStructArray<Vector3> V;
        public float[] Nx, Ny;
        public float Half, Shown = -1f;
        public bool Done;
    }

    private static readonly List<Strand> Live = new();
    private static readonly List<Object> Trash = new();
    private static Transform _hold;
    private static bool _tight;
    private static Sprite _atlas;

    // parent = 船の絵の親 (船の真ん中が原点)・z = いちばん奥の幹の奥行き
    internal static void Make(Transform parent, float z)
    {
        Drop();
        if (!_atlas) _atlas = ButtonIcons.Decode("MapArt", "dropship_roots", Ppu, new Vector2(0.5f, 0.5f));
        if (!_atlas) return;
        var hold = FxRoot.New("MrpDropshipRoots", 0, parent);
        _hold = hold.transform;
        _hold.localPosition = FxMath.V3(0f, 0f, 0f);
        var mat = new Material(Shader.Find("Sprites/Default")) { name = "MrpDropshipRoots", mainTexture = _atlas.texture, hideFlags = HideFlags.HideAndDontSave };
        Trash.Add(mat);
        for (int k = 0; k < Plans.Length; k++) Live.Add(Build(Plans[k], z - 0.004f * k, mat));
        _tight = false;
        Squeeze(1f + Loose);
    }

    private static Strand Build(Plan p, float z, Material mat)
    {
        const int n = Points * 2;
        var s = new Strand { Plan = p, Half = p.R + 0.75f, V = new Il2CppStructArray<Vector3>((long)n), Nx = new float[Points], Ny = new float[Points] };
        var uv = new Il2CppStructArray<Vector2>((long)n);
        for (int i = 0; i < Points; i++)
        {
            // 前後 2 点ずつの向きで帯の幅の向きを決める (曲がりの強い所で折れにくくする)
            int a = FxMath.Max(0, i - 2), b = FxMath.Min(Points - 1, i + 2);
            float dx = p.P[b * 2] - p.P[a * 2], dy = p.P[b * 2 + 1] - p.P[a * 2 + 1], len = FxMath.Max(0.001f, FxMath.Sqrt(dx * dx + dy * dy));
            s.Nx[i] = -dy / len;
            s.Ny[i] = dx / len;
            for (int e = 0; e < 2; e++)
            {
                float side = e == 0 ? -s.Half : s.Half;
                // 絵の外へ出る所は絵の縁で止める (隣の幹の絵を写さない)
                float px = FxMath.Clamp((p.P[i * 2] + s.Nx[i] * side) * Ppu + HalfW - p.X, 0f, p.W), py = FxMath.Clamp(HalfH - (p.P[i * 2 + 1] + s.Ny[i] * side) * Ppu - p.Y, 0f, p.H);
                uv[i * 2 + e] = FxMath.V2((p.U + px) / AtlasW, 1f - (p.V + py) / AtlasH);
            }
        }
        var tri = new Il2CppStructArray<int>((long)((Points - 1) * 6));
        for (int i = 0, o = 0; i < Points - 1; i++)
        {
            int a = i * 2;
            tri[o++] = a; tri[o++] = a + 2; tri[o++] = a + 1;
            tri[o++] = a + 1; tri[o++] = a + 2; tri[o++] = a + 3;
        }
        s.M = new Mesh { name = "MrpDropshipRoot" };
        s.M.vertices = s.V;
        s.M.uv = uv;
        s.M.triangles = tri;
        s.M.bounds = new Bounds(Vector3.zero, new Vector3(60f, 60f, 10f));
        Trash.Add(s.M);
        s.Strip = FxRoot.New("MrpDropshipRoot", 0, _hold);
        s.Strip.transform.localPosition = FxMath.V3(0f, 0f, z);
        s.Strip.AddComponent<MeshFilter>().sharedMesh = s.M;
        s.Strip.AddComponent<MeshRenderer>().sharedMaterial = mat;
        s.Strip.SetActive(false);

        s.Still = FxRoot.New("MrpDropshipRootStill", 0, _hold);
        s.Still.transform.localPosition = FxMath.V3((p.X + p.W * 0.5f - HalfW) / Ppu, (HalfH - p.Y - p.H * 0.5f) / Ppu, z);
        var sp = Sprite.Create(_atlas.texture, new Rect(p.U, AtlasH - p.V - p.H, p.W, p.H), FxMath.V2(0.5f, 0.5f), Ppu, 0, SpriteMeshType.FullRect);
        Trash.Add(sp);
        s.Still.AddComponent<SpriteRenderer>().sprite = sp;
        s.Still.SetActive(false);
        return s;
    }

    // t = 巻き始めてからの秒
    internal static void Tick(float t)
    {
        if (_hold is null || !_hold || _tight) return;
        foreach (var s in Live)
        {
            if (s.Done || t < s.Plan.At) continue;
            float k = FxMath.Clamp01((t - s.Plan.At) / s.Plan.Sec);
            if (k >= 1f)
            {
                s.Done = true;
                s.Strip.SetActive(false);
                s.Still.SetActive(true);
                continue;
            }
            // 縁を越える時は一気に振り出し、向こう側をつかむ所で遅くなる
            float g = 1f - (1f - k) * (1f - k);
            Grow(s, g * (Points - 1 + Taper * 0.5f));
        }
        float q = FxMath.Clamp01((t - WrapSec + TightSec * 0.5f) / TightSec);
        if (q <= 0f) return;
        // 締まる: 少し食い込んでから止まる
        Squeeze(q >= 1f ? 1f : 1f + Loose * (1f - q) * (1f - q) - 0.008f * FxMath.Sin(q * System.MathF.PI));
        if (q < 1f) return;
        foreach (var s in Live) if (!s.Done) return;
        _tight = true;
    }

    private static void Grow(Strand s, float head)
    {
        if (s.Shown < 0f) s.Strip.SetActive(true);
        s.Shown = head;
        var p = s.Plan.P;
        float h = FxMath.Min(head, Points - 1);
        int hi = FxMath.Min((int)h, Points - 2);
        float hf = h - hi;
        float tx = p[hi * 2] + (p[hi * 2 + 2] - p[hi * 2]) * hf, ty = p[hi * 2 + 1] + (p[hi * 2 + 3] - p[hi * 2 + 1]) * hf;
        for (int i = 0; i < Points; i++)
        {
            if (i >= head) { s.V[i * 2] = s.V[i * 2 + 1] = FxMath.V3(tx, ty, 0f); continue; }
            float w = FxMath.Min(1f, (head - i) / Taper);
            w = s.Half * FxMath.Sqrt(w * (2f - w));
            float x = p[i * 2], y = p[i * 2 + 1];
            s.V[i * 2] = FxMath.V3(x - s.Nx[i] * w, y - s.Ny[i] * w, 0f);
            s.V[i * 2 + 1] = FxMath.V3(x + s.Nx[i] * w, y + s.Ny[i] * w, 0f);
        }
        s.M.vertices = s.V;
    }

    private static void Squeeze(float k) => _hold.localScale = FxMath.V3(k, k, 1f);

    internal static void Drop()
    {
        Live.Clear();
        if (_hold is not null && _hold) Object.Destroy(_hold.gameObject);
        _hold = null;
        foreach (var o in Trash) if (o) Object.Destroy(o);
        Trash.Clear();
    }
}
