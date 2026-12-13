using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 引きはがされる物と、それを捕まえている場所の間で伸びる根の束 (体と、体が抜けていく殻の間など)。
// 1 本ずつ根の絵を網に貼り、張り具合で撓み・震え、切れた分は両端へ弾けて縮みながら消える。
// 端の位置は使い手が毎フレーム渡す (張り具合と切れた割合も)。役職から切り離した部品
internal static class TautRoots
{
    internal const int Count = 5;         // 1 束の根の数
    private const int Segs = 12;          // 1 本の網の節の数
    private const float SnapTime = 0.32f; // 切れた根が両端へ縮んで消えるまで
    private const float ShowFrom = 0.05f, ShowFull = 0.16f; // これより短い根は見せない (まだ伸びていない) / これだけ伸びたら濃い

    private sealed class Strand
    {
        public GameObject Go;
        public Mesh Mesh;
        public Il2CppStructArray<Vector3> V;
        public Il2CppStructArray<Color32> C;
        public float Phase;
        public bool Snapped;
        public float SnapAt;
        public float Ax, Ay, Bx, By;      // 両端 (捕まえている側・体の側)
    }

    private sealed class Bundle
    {
        public byte Id;
        public readonly Strand[] S = new Strand[Count];
        public float Tension, Cut, Thick = 0.16f, Z;
        public int Broken;
        public bool Releasing, Hidden;
        public float ReleaseAt;
    }

    private static readonly List<Bundle> Live = new();
    private static Material _mat;
    private static object _match;     // 束を張った試合 (替わったら残りを捨てる)

    // id (引きはがされる人) の束を張る / 端を動かす。ends = 1 本につき 4 つ (捕まえている側の x y・体の側の x y・世界の座標)。
    // tension = 張り具合 (0 たるみ〜1 ぴんと)・cut = 切れた割合 (0〜1)・thick = 根の太さ・z = 奥行き。
    // shown = false の間は見せない (透明な人の居場所を漏らさない)。返り値 = 今切れた本数
    internal static int Set(byte id, int layer, float[] ends, float tension, float cut, float thick, float z, bool shown = true)
    {
        if (MeetingHud.Instance || Roles.RewindPlayback.Active) return 0;
        if (!ReferenceEquals(_match, Roles.RoleState.Match)) { ClearAll(); _match = Roles.RoleState.Match; }
        var b = Find(id);
        if (b == null)
        {
            b = Make(id, layer);
            if (b == null) return 0;
        }
        b.Releasing = false;
        b.Tension = FxMath.Clamp01(tension);
        b.Cut = FxMath.Clamp01(cut);
        b.Thick = thick;
        b.Z = z;
        b.Hidden = !shown;
        for (int i = 0; i < Count; i++)
        {
            var s = b.S[i];
            if (s.Snapped) continue;
            s.Ax = ends[i * 4];
            s.Ay = ends[i * 4 + 1];
            s.Bx = ends[i * 4 + 2];
            s.By = ends[i * 4 + 3];
        }
        int broken = FxMath.Min(Count, (int)(b.Cut * Count)), n = 0;
        // 切れる順は張り具合の強い (真ん中寄りの) 根から
        while (b.Broken < broken)
        {
            Snap(b.S[Order[b.Broken]]);
            b.Broken++;
            n++;
        }
        return n;
    }

    private static readonly int[] Order = { 2, 0, 4, 1, 3 };

    // 束を全部切る (剥がれた瞬間)
    internal static void SnapAll(byte id)
    {
        var b = Find(id);
        if (b == null) return;
        for (int i = 0; i < Count; i++) Snap(b.S[i]);
        b.Broken = Count;
        b.Releasing = true;
        b.ReleaseAt = Time.time;
    }

    // すぐ片付ける
    internal static void Drop(byte id)
    {
        for (int i = Live.Count - 1; i >= 0; i--)
            if (Live[i].Id == id)
            {
                Destroy(Live[i]);
                Live.RemoveAt(i);
            }
    }

    internal static void ClearAll()
    {
        foreach (var b in Live) Destroy(b);
        Live.Clear();
    }

    private static Bundle Find(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id && !Live[i].Releasing) return Live[i];
        return null;
    }

    private static Material Mat()
    {
        if (_mat) return _mat;
        var sp = Roles.ButtonIcons.Load("abyss_rite_strand", 200f, new Vector2(0.5f, 0.5f));
        if (!sp) return null;
        var shader = Shader.Find("Sprites/Default");
        if (!shader) return null;
        _mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = sp.texture };
        return _mat;
    }

    private static Bundle Make(byte id, int layer)
    {
        var mat = Mat();
        if (!mat) return null;
        var b = new Bundle { Id = id };
        int n = (Segs + 1) * 2;
        for (int k = 0; k < Count; k++)
        {
            var s = new Strand { Phase = k * 1.37f };
            s.V = new Il2CppStructArray<Vector3>((long)n);
            s.C = new Il2CppStructArray<Color32>((long)n);
            var uv = new Il2CppStructArray<Vector2>((long)n);
            for (int i = 0; i <= Segs; i++)
            {
                float u = i / (float)Segs;
                uv[i * 2] = FxMath.V2(u, 0f);
                uv[i * 2 + 1] = FxMath.V2(u, 1f);
            }
            var idx = new Il2CppStructArray<int>((long)(Segs * 6));
            for (int i = 0, o = 0; i < Segs; i++)
            {
                int a = i * 2;
                idx[o++] = a; idx[o++] = a + 2; idx[o++] = a + 1;
                idx[o++] = a + 1; idx[o++] = a + 2; idx[o++] = a + 3;
            }
            for (int i = 0; i < n; i++) s.C[i] = FxMath.Rgba32(255, 255, 255, 255);
            s.Go = Roles.FxRoot.New("MrpTautRoot", layer);
            s.Mesh = new Mesh { name = "MrpTautRoot" };
            s.Mesh.vertices = s.V;
            s.Mesh.uv = uv;
            s.Mesh.colors32 = s.C;
            s.Mesh.triangles = idx;
            s.Go.AddComponent<MeshFilter>().mesh = s.Mesh;
            s.Go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            Roles.FxRoot.Track(s.Mesh, s.V, s.C);
            b.S[k] = s;
        }
        Live.Add(b);
        return b;
    }

    private static void Snap(Strand s)
    {
        if (s.Snapped) return;
        s.Snapped = true;
        s.SnapAt = Time.time;
    }

    private static void Destroy(Bundle b)
    {
        foreach (var s in b.S)
            if (s != null && s.Go)
            {
                if (s.Mesh) Object.Destroy(s.Mesh);
                Object.Destroy(s.Go);
            }
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (Live.Count == 0) return;
        if (Roles.RewindPlayback.Active || MeetingHud.Instance) { ClearAll(); return; }
        float now = Time.time;
        for (int bi = Live.Count - 1; bi >= 0; bi--)
        {
            var b = Live[bi];
            if (!b.S[0].Go || !b.S[0].Mesh || !ReferenceEquals(_match, Roles.RoleState.Match)
                || (b.Releasing && now - b.ReleaseAt > SnapTime + 0.4f))
            {
                Destroy(b);
                Live.RemoveAt(bi);
                continue;
            }
            float fade = b.Hidden ? 0f : b.Releasing ? FxMath.Clamp01(1f - (now - b.ReleaseAt) / (SnapTime + 0.4f)) : 1f;
            for (int k = 0; k < Count; k++)
            {
                var s = b.S[k];
                if (s.Snapped) Recoil(b, s, now);
                else Stretch(b, s, now, fade);
            }
        }
    }

    // 張った根: 端と端の間に撓ませ (たるむほど下へ)、張るほど細かく速く震える
    private static void Stretch(Bundle b, Strand s, float now, float fade)
    {
        float dx = s.Bx - s.Ax, dy = s.By - s.Ay, len = FxMath.Sqrt(dx * dx + dy * dy);
        if (len < 0.01f) len = 0.01f;
        float nx = -dy / len, ny = dx / len;
        float sag = 0.02f + 0.06f * (1f - b.Tension);
        float amp = 0.003f + 0.009f * b.Tension;
        float freq = 22f + 30f * b.Tension;
        float lk = FxMath.Clamp01(len / 0.4f), show = FxMath.Clamp01((len - ShowFrom) / (ShowFull - ShowFrom));
        // 伸びるほど細る
        float w = b.Thick * (1.15f - 0.4f * lk);
        for (int i = 0; i <= Segs; i++)
        {
            float u = i / (float)Segs, bell = 4f * u * (1f - u);
            float wob = FxMath.Sin(now * freq + s.Phase + u * 9f) * amp * bell;
            float x = s.Ax + dx * u + nx * wob, y = s.Ay + dy * u - sag * bell + ny * wob;
            // 両端は付け根で太く、真ん中ほど細い
            Put(s, i, x, y, b.Z, nx, ny, w * (1f - 0.3f * bell));
        }
        Paint(s, (byte)(255f * fade * show));
    }

    // 切れた根: 真ん中で切れ、両半分が自分の端へ弾けて巻き縮み、薄れて消える
    private static void Recoil(Bundle b, Strand s, float now)
    {
        float k = FxMath.Clamp01((now - s.SnapAt) / SnapTime);
        float e = 1f - (1f - k) * (1f - k);
        float dx = s.Bx - s.Ax, dy = s.By - s.Ay, len = FxMath.Sqrt(dx * dx + dy * dy);
        if (len < 0.01f) len = 0.01f;
        float nx = -dy / len, ny = dx / len;
        int half = Segs / 2;
        for (int i = 0; i <= Segs; i++)
        {
            float u = i / (float)Segs;
            // 端からの距離を縮め、切れ口ほど大きく跳ね上がって巻く
            bool left = i <= half;
            float from = left ? u : 1f - u;           // 端からの位置 (0〜0.5)
            float shrink = from * (1f - e);
            float px = left ? s.Ax + dx * shrink : s.Bx - dx * shrink;
            float py = left ? s.Ay + dy * shrink : s.By - dy * shrink;
            float curl = from * 2f * e * 0.12f * (left ? 1f : -1f);
            Put(s, i, px + nx * curl, py + ny * curl + from * e * 0.05f, b.Z, nx, ny, b.Thick * (1f - 0.4f * e));
        }
        Paint(s, b.Hidden ? (byte)0 : (byte)(255f * (1f - k)));
        if (k >= 1f && s.Go && s.Go.activeSelf) s.Go.SetActive(false);
    }

    private static void Put(Strand s, int i, float x, float y, float z, float nx, float ny, float w)
    {
        float h = w * 0.5f;
        s.V[i * 2] = FxMath.V3(x - nx * h, y - ny * h, z);
        s.V[i * 2 + 1] = FxMath.V3(x + nx * h, y + ny * h, z);
        if (i == Segs)
        {
            s.Mesh.vertices = s.V;
            s.Mesh.RecalculateBounds();
        }
    }

    private static void Paint(Strand s, byte a)
    {
        if (s.C[0].a == a) return;
        for (int i = 0; i < s.C.Length; i++) s.C[i] = FxMath.Rgba32(255, 255, 255, a);
        s.Mesh.colors32 = s.C;
    }
}
