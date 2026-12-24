using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 画面の外から這ってきて船尾をつかみ、船を引く太い幹 (ファングルの壊れた船がさらわれる演出)。
// 立体で描いた 1 本の長い幹の絵を帯の網に貼り、片方の端を画面の外・もう片方を船に付ける。
// 張っている間はまっすぐで細かく震え、たるむと横へ撓む。船に付く端は使い手が毎フレーム渡す
internal static class DropshipTow
{
    private const int Count = 3, Segs = 22;
    private const float Reach = 17f;       // 画面の外の端までの長さ
    private const float TexPerUnit = 100f / 1488f;

    // 船に付く所 (引く向きに対する横・前後)・画面の外の端の横のずれ・絵の左右の端・太さ・這ってくる出遅れ
    private static readonly (float side, float along, float far, float u0, float u1, float w, float lag)[] Plan =
    {
        (0.35f, 2.6f, 1.2f, 0f, 0.625f, 1.75f, 0f),
        (-2.7f, 2.0f, -4.4f, 0.625f, 1f, 1.05f, 0.18f),
        (3.3f, 1.7f, 5.2f, 0.625f, 1f, 1.05f, 0.30f),
    };

    private static readonly GameObject[] Go = new GameObject[Count];
    private static readonly Mesh[] M = new Mesh[Count];
    private static readonly Il2CppStructArray<Vector3>[] V = new Il2CppStructArray<Vector3>[Count];
    private static Material _mat;
    private static bool _on;

    internal static void Make(Transform parent, float z)
    {
        Drop();
        var sp = ButtonIcons.Decode("MapArt", "dropship_tow", 100f, new Vector2(0.5f, 0.5f));
        if (!sp) return;
        _mat = new Material(Shader.Find("Sprites/Default")) { name = "MrpDropshipTow", mainTexture = sp.texture, hideFlags = HideFlags.HideAndDontSave };
        sp.texture.wrapModeV = TextureWrapMode.Mirror;
        for (int k = 0; k < Count; k++)
        {
            int n = (Segs + 1) * 2;
            V[k] = new Il2CppStructArray<Vector3>((long)n);
            var uv = new Il2CppStructArray<Vector2>((long)n);
            var tri = new Il2CppStructArray<int>((long)(Segs * 6));
            for (int i = 0; i <= Segs; i++)
            {
                // 船の側の端を絵の途中から始めて、3 本の模様をずらす
                float v = 0.23f * k + i / (float)Segs * Reach * TexPerUnit / (Plan[k].w / 1.6f);
                uv[i * 2] = FxMath.V2(Plan[k].u0, v);
                uv[i * 2 + 1] = FxMath.V2(Plan[k].u1, v);
            }
            for (int i = 0, o = 0; i < Segs; i++)
            {
                int a = i * 2;
                tri[o++] = a; tri[o++] = a + 2; tri[o++] = a + 1;
                tri[o++] = a + 1; tri[o++] = a + 2; tri[o++] = a + 3;
            }
            M[k] = new Mesh { name = "MrpDropshipTow" };
            M[k].vertices = V[k];
            M[k].uv = uv;
            M[k].triangles = tri;
            M[k].bounds = new Bounds(Vector3.zero, new Vector3(400f, 400f, 40f));
            Go[k] = FxRoot.New("MrpDropshipTow", 0, parent);
            Go[k].transform.position = FxMath.V3(0f, 0f, z - 0.01f * k);
            Go[k].AddComponent<MeshFilter>().sharedMesh = M[k];
            Go[k].AddComponent<MeshRenderer>().sharedMaterial = _mat;
            Go[k].SetActive(false);
        }
        _on = true;
    }

    // (x, y) = 船の真ん中・(ax, ay) = 画面の外の端の元になる所 (動かない)・(dx, dy) = 引く向き・
    // come = 這ってきた割合 0..1・tight = 張り 0..1・buzz = 引いた直後の震え・scale = 船の大きさ・mirror = 左右反転のマップなら -1
    internal static void Tick(float x, float y, float ax, float ay, float dx, float dy, float t, float come, float tight, float buzz, float scale, float mirror)
    {
        if (!_on || !Go[0]) return;
        float sx = -dy * mirror, sy = dx * mirror; // 引く向きに対する横 (反転したマップでは鏡写し)
        for (int k = 0; k < Count; k++)
        {
            ref readonly var p = ref Plan[k];
            float c = FxMath.Clamp01((come * 1.4f - p.lag) / 1.1f);
            if (c <= 0f) continue;
            c = 1f - (1f - c) * (1f - c);
            if (!Go[k].activeSelf) Go[k].SetActive(true);
            float nx = x + (sx * p.side + dx * p.along) * scale, ny = y + (sy * p.side + dy * p.along) * scale;
            float fx = ax + sx * p.far + dx * Reach, fy = ay + sy * p.far + dy * Reach;
            // 船に近い点ほど細かく並べず、等間隔に置く (模様の長さを揃える)
            float ex = fx - nx, ey = fy - ny, len = FxMath.Max(0.01f, FxMath.Sqrt(ex * ex + ey * ey));
            ex /= len; ey /= len;
            float slack = 1f - tight;
            for (int i = 0; i <= Segs; i++)
            {
                float u = i / (float)Segs;          // 0 = 船・1 = 画面の外
                float at = FxMath.Max(u, 1f - c);   // まだ届いていない所は先へ畳む
                float bell = 4f * at * (1f - at);
                float off = bell * (slack * (0.75f * FxMath.Sin(at * 7f + t * 2.6f + k * 2f) + 0.35f * FxMath.Sin(at * 13f - t * 3.7f))
                    + buzz * 0.16f * FxMath.Sin(at * 26f - t * 70f + k));
                float px = nx + ex * len * at - ey * off, py = ny + ey * len * at + ex * off;
                // 先端は尖らせる・張るほど細る
                float tip = c >= 1f ? 1f : FxMath.Min(1f, (at - (1f - c)) * Reach / 2.2f);
                float w = 0.5f * p.w * scale * (1.06f - 0.12f * tight) * FxMath.Sqrt(tip * (2f - tip)) * (0.88f + 0.3f * at);
                V[k][i * 2] = FxMath.V3(px + ey * w, py - ex * w, 0f);
                V[k][i * 2 + 1] = FxMath.V3(px - ey * w, py + ex * w, 0f);
            }
            M[k].vertices = V[k];
        }
    }

    internal static void Drop()
    {
        _on = false;
        for (int k = 0; k < Count; k++)
        {
            if (Go[k]) Object.Destroy(Go[k]);
            if (M[k]) Object.Destroy(M[k]);
            Go[k] = null; M[k] = null; V[k] = null;
        }
        if (_mat) Object.Destroy(_mat);
        _mat = null;
    }
}
