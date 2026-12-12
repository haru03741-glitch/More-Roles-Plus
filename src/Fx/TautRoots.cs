using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 2 人の間に張った根の束 (引き剥がす人の手と、根に呑まれた人の体の間)。
// 1 本ずつ根の絵を網に貼り、張り具合で撓み・震え、切れた分は両端へ弾けて縮みながら消える。
// 端の位置は毎フレーム 2 人の体から読む (使い手は張り具合と切れた割合を渡すだけ)。役職から切り離した部品
internal static class TautRoots
{
    private const int Count = 5;          // 1 束の根の数
    private const int Segs = 12;          // 1 本の網の節の数
    private const float Thick = 0.16f;    // 根の絵の高さ (絵の 32 px / 200 px)
    private const float SnapTime = 0.32f; // 切れた根が両端へ縮んで消えるまで
    private const float HandX = 0.46f, HandY = 0.08f; // 引く人の足元から手までのずれ (向いている側へ)
    private const float BodyY = -0.1f;    // 呑まれた人の体の根 (transform) から根の付け根まで (うずくまった体の高さ)

    private sealed class Strand
    {
        public GameObject Go;
        public Mesh Mesh;
        public Il2CppStructArray<Vector3> V;
        public Il2CppStructArray<Color32> C;
        public float Phase, Spread, Attach;
        public bool Snapped;
        public float SnapAt;
        public Vector2 SnapA, SnapB, SnapMid;
    }

    private sealed class Bundle
    {
        public PlayerControl From, To;
        public byte FromId, ToId;
        public readonly Strand[] S = new Strand[Count];
        public float Tension, Cut;
        public int Broken;
        public bool Releasing;
        public float ReleaseAt;
    }

    private static readonly List<Bundle> Live = new();
    private static Material _mat;
    private static object _match;     // 束を張った試合 (替わったら残りを捨てる)

    // from (引く人) と to (呑まれた人) の間の束を張る / 張り具合 (0 たるみ〜1 ぴんと) と切れた割合 (0〜1) を変える
    internal static void Set(PlayerControl from, PlayerControl to, float tension, float cut)
    {
        if (!from || !to || MeetingHud.Instance || Roles.RewindPlayback.Active) return;
        if (!ReferenceEquals(_match, Roles.RoleState.Match)) { ClearAll(); _match = Roles.RoleState.Match; }
        var b = Find(from.PlayerId, to.PlayerId);
        if (b == null)
        {
            b = Make(from, to);
            if (b == null) return;
        }
        b.Releasing = false;
        b.Tension = FxMath.Clamp01(tension);
        b.Cut = FxMath.Clamp01(cut);
        int broken = FxMath.Min(Count, (int)(b.Cut * Count));
        // 切れる順は張り具合の強い (真ん中寄りの) 根から
        while (b.Broken < broken)
        {
            Snap(b, b.S[Order[b.Broken]]);
            b.Broken++;
        }
    }

    private static readonly int[] Order = { 2, 0, 4, 1, 3 };

    // 束を全部切る (剥がれた瞬間)
    internal static void SnapAll(byte from, byte to)
    {
        var b = Find(from, to);
        if (b == null) return;
        for (int i = 0; i < Count; i++) if (!b.S[i].Snapped) Snap(b, b.S[i]);
        b.Broken = Count;
        b.Releasing = true;
        b.ReleaseAt = Time.time;
    }

    // 手を離した: 根は張りを失って垂れ、縮んで消える
    internal static void Release(byte from, byte to)
    {
        var b = Find(from, to);
        if (b == null || b.Releasing) return;
        b.Releasing = true;
        b.ReleaseAt = Time.time;
        b.Tension = 0f;
    }

    // to に張っている束を全部離す
    internal static void ReleaseAll(byte to)
    {
        foreach (var b in Live) if (b.ToId == to && !b.Releasing) { b.Releasing = true; b.ReleaseAt = Time.time; b.Tension = 0f; }
    }

    internal static bool Has(byte from, byte to) => Find(from, to) is { Releasing: false };

    internal static void ClearAll()
    {
        foreach (var b in Live) Destroy(b);
        Live.Clear();
    }

    private static Bundle Find(byte from, byte to)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].FromId == from && Live[i].ToId == to) return Live[i];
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

    private static Bundle Make(PlayerControl from, PlayerControl to)
    {
        var mat = Mat();
        if (!mat) return null;
        var b = new Bundle { From = from, To = to, FromId = from.PlayerId, ToId = to.PlayerId };
        int n = (Segs + 1) * 2;
        for (int k = 0; k < Count; k++)
        {
            var s = new Strand
            {
                Phase = k * 1.37f,
                Spread = (k - (Count - 1) * 0.5f) / ((Count - 1) * 0.5f), // -1〜1: 体のどの高さに付くか
                Attach = 0.06f + 0.05f * (k % 3),
            };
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
            s.Go = Roles.FxRoot.New("MrpTautRoot", from.gameObject.layer);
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

    private static void Snap(Bundle b, Strand s)
    {
        if (s.Snapped) return;
        s.Snapped = true;
        s.SnapAt = Time.time;
        Ends(b, s, out s.SnapA, out s.SnapB);
        s.SnapMid = FxMath.V2((s.SnapA.x + s.SnapB.x) * 0.5f, (s.SnapA.y + s.SnapB.y) * 0.5f);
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

    // 根の両端 (引く人の手・呑まれた人の体の付け根)
    private static void Ends(Bundle b, Strand s, out Vector2 a, out Vector2 c)
    {
        Vector3 f = b.From.transform.position, t = b.To.transform.position;
        float side = t.x >= f.x ? 1f : -1f;
        a = FxMath.V2(f.x + side * HandX, f.y + HandY + s.Spread * 0.015f);
        c = FxMath.V2(t.x - side * s.Attach, t.y + BodyY + s.Spread * 0.13f);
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
            if (!b.From || !b.To || !b.S[0].Go || !b.S[0].Mesh || !ReferenceEquals(_match, Roles.RoleState.Match)
                || (b.Releasing && now - b.ReleaseAt > SnapTime + 0.4f))
            {
                Destroy(b);
                Live.RemoveAt(bi);
                continue;
            }
            float fade = b.Releasing ? FxMath.Clamp01(1f - (now - b.ReleaseAt) / (SnapTime + 0.4f)) : 1f;
            for (int k = 0; k < Count; k++)
            {
                var s = b.S[k];
                if (s.Snapped) Recoil(s, now);
                else Stretch(b, s, now, fade);
            }
        }
    }

    // 張った根: 端と端の間に撓ませ (たるむほど下へ)、張るほど細かく速く震える
    private static void Stretch(Bundle b, Strand s, float now, float fade)
    {
        Ends(b, s, out var a, out var c);
        float dx = c.x - a.x, dy = c.y - a.y, len = FxMath.Sqrt(dx * dx + dy * dy);
        if (len < 0.01f) len = 0.01f;
        float nx = -dy / len, ny = dx / len;
        float sag = 0.03f + 0.11f * (1f - b.Tension);
        float amp = 0.004f + 0.018f * b.Tension;
        float freq = 22f + 30f * b.Tension;
        float z = (FxMath.Min(a.y, c.y) - 0.05f) / 1000f - 0.002f;
        for (int i = 0; i <= Segs; i++)
        {
            float u = i / (float)Segs, bell = 4f * u * (1f - u);
            float wob = FxMath.Sin(now * freq + s.Phase + u * 9f) * amp * bell;
            float x = a.x + dx * u + nx * wob, y = a.y + dy * u - sag * bell + ny * wob;
            Put(s, i, x, y, z, nx, ny, Thick * (0.85f + 0.15f * bell));
        }
        Paint(s, (byte)(255f * fade));
    }

    // 切れた根: 真ん中で切れ、両半分が自分の端へ弾けて巻き縮み、薄れて消える
    private static void Recoil(Strand s, float now)
    {
        float k = FxMath.Clamp01((now - s.SnapAt) / SnapTime);
        float e = 1f - (1f - k) * (1f - k);
        float dx = s.SnapB.x - s.SnapA.x, dy = s.SnapB.y - s.SnapA.y, len = FxMath.Sqrt(dx * dx + dy * dy);
        if (len < 0.01f) len = 0.01f;
        float nx = -dy / len, ny = dx / len;
        float z = (FxMath.Min(s.SnapA.y, s.SnapB.y) - 0.05f) / 1000f - 0.002f;
        int half = Segs / 2;
        for (int i = 0; i <= Segs; i++)
        {
            float u = i / (float)Segs;
            // 端からの距離を縮め、切れ口ほど大きく跳ね上がって巻く
            bool left = i <= half;
            float from = left ? u : 1f - u;           // 端からの位置 (0〜0.5)
            float shrink = from * (1f - e);
            float px = left ? s.SnapA.x + dx * shrink : s.SnapB.x - dx * shrink;
            float py = left ? s.SnapA.y + dy * shrink : s.SnapB.y - dy * shrink;
            float curl = from * 2f * e * 0.12f * (left ? 1f : -1f);
            Put(s, i, px + nx * curl, py + ny * curl + from * e * 0.05f, z, nx, ny, Thick * (1f - 0.4f * e));
        }
        Paint(s, (byte)(255f * (1f - k)));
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
