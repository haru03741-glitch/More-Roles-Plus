using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// うずくまって手を合わせた体 (CrewFlip の mourn) が、根と花に呑まれて木へ変わっていく重ね絵 (MRP/Overgrow の板 1 枚)。
// 使い手は進み (0〜1) を渡すだけ。根の先・花びらの先まで、進みのとおりに切れ目なく伸びる (絵の枚数を持たない)。
// 止まった時は進みを巻き戻しながら色を枯らして引いていく (Wither)。引っ張られた時は揺れる (Tug)。
// 呑まれている途中で死んだら、その時の姿のままヘドロへ崩れて死体になる (Overgrowth.Rot)。
internal static partial class Overgrowth
{
    // 重ね絵の範囲 (体の絵の単位 = 本編の体の絵 100 px) と、その中の体の絵の原点
    private const float CellW = 3.225f, CellH = 2.675f, PivotX = 0.37623f, PivotY = 0.60063f;
    private const float FrontZ = -0.0007f;          // 体と着せ替えより手前
    private const float Follow = 0.6f;              // 進みを追う速さ (1 秒あたり)

    private sealed class Vine
    {
        public byte Id;
        public PlayerControl Pc;
        public SpriteRenderer Body;
        public GameObject Go;
        public Transform T;
        public SpriteRenderer Sr;
        public Material Mat;
        public Sprite Pose;                                 // 体のあった所を決める絵 (うずくまった体)
        public float Target, Shown = -1f;
        public float WitherFrom, WitherStart, WitherLen;    // WitherLen > 0 = 枯れている途中
        public float Shake;                                 // 揺れの強さ (時間で減る)
        public float SentGrow = -1f, SentDry, SentSkin = 1f;
        public float Ash, SentAsh;                          // 色も顔も消えた木 (0〜1)
        public bool Bare;                                   // 着せ替えを隠した
        public bool Torn;                                   // 体が引き抜かれた後の、その場に残った根の殻
        public bool Veil;                                   // 死んだ直後に手前へ残した重ね絵 (崩れる体へ溶け込んで消える)
        public float TornAt;
        public Vector3 TornPos;
        public bool Pinned;                                 // 体が引かれてずれても、重ね絵 (殻) はこの場に残す
        public float PinX, PinY, PinZ;                      // 残す所 (人の位置からのずれ)
        public Vector3 At, Size;                            // 体の絵の今の場所と、その大きさ (世界)。死んだ時に、最後に見えていた所から崩す
        public bool Left;
        public Sprite Drawn;                                // 体の絵に今見えている姿と向き (引かれている間は、重ね絵の元のうずくまった姿と違う)
        public bool DrawnLeft;
        public Tree Tree;                                   // 木になって伸びた幹と枝 (Overgrowth.Tree)
    }

    private static readonly List<Vine> Live = new();
    private static Sprite _cell;

    private static readonly int GrowId = Shader.PropertyToID("_Grow"), DryId = Shader.PropertyToID("_Dry"), SkinId = Shader.PropertyToID("_Skin"),
        AshId = Shader.PropertyToID("_Ash"), FadeId = Shader.PropertyToID("_Fade"), CrumbleId = Shader.PropertyToID("_Crumble"), ShellId = Shader.PropertyToID("_Shell"),
        TintId = Shader.PropertyToID("_Tint"), BodyTexId = Shader.PropertyToID("_BodyTex"), BodyRectId = Shader.PropertyToID("_BodyRect"),
        BodyMinId = Shader.PropertyToID("_BodyMin"), CellId = Shader.PropertyToID("_Cell");

    // 材質を先に読んでおく (使う役職が出た時に)
    internal static void Prepare() => MrpBundle.WantOvergrow();

    // 進みを渡す (無ければ作る)。体が無い・絵がまだ読めていない時は何もしない
    internal static void Grow(PlayerControl pc, float t)
    {
        if (!pc || Roles.RewindPlayback.Active) return;
        var v = Find(pc.PlayerId);
        if (v == null)
        {
            v = Make(pc);
            if (v == null) return;
        }
        if (v.WitherLen > 0f) return;   // 枯れ始めたら戻さない
        v.Target = FxMath.Clamp01(t);
    }

    // 枯れて引いていく。返り値 = かかる秒 (無ければ 0)。使い手はその間、体の姿勢を保つ
    internal static float Wither(byte id, float seconds = 0.9f)
    {
        var v = Find(id);
        if (v == null) return 0f;
        if (v.WitherLen > 0f) return FxMath.Max(0f, v.WitherStart + v.WitherLen - Time.time);
        float from = v.Shown < 0f ? v.Target : v.Shown;
        if (from <= 0.01f) { Remove(v); return 0f; }
        Fell(v);
        v.Ash = 0f;
        v.WitherFrom = from;
        v.WitherStart = Time.time;
        v.WitherLen = seconds * (0.4f + 0.6f * from);
        return v.WitherLen;
    }

    // 呑まれきった体から色と顔を消し、ただの木にする (誰だったか分からなくなる)。着せ替えも根の下へ消える。goal = 1 で消えきる
    private const float AshPerSecond = 0.42f;
    internal static void Ashen(byte id, float goal)
    {
        var v = Find(id);
        if (v != null && v.WitherLen <= 0f) v.Ash = FxMath.Clamp01(goal);
    }

    private static void TickAsh(Vine v, float dt)
    {
        if (v.SentAsh == v.Ash) return;
        float step = dt * AshPerSecond;
        float a = v.Ash > v.SentAsh ? FxMath.Min(v.Ash, v.SentAsh + step) : FxMath.Max(v.Ash, v.SentAsh - step * 2f);
        v.SentAsh = a;
        v.Mat.SetFloat(AshId, a);
        bool bare = a > 0.45f;
        if (bare == v.Bare || !v.Pc || v.Pc.cosmetics == null) return;
        v.Bare = bare;
        if (bare || !CosmeticsHold.Others(v.Id, CosmeticsHold.By.Vine)) v.Pc.cosmetics.SetBodyCosmeticsVisible(!bare);
        if (!bare) CrewFlip.KeepSkinHidden(v.Id);
        v.Pc.cosmetics.SetPetVisible(!bare);
    }

    // 引っ張られた・押し返した時の揺れ (強さ 0〜1 を足す)
    internal static void Tug(byte id, float amount)
    {
        var v = Find(id);
        if (v != null && v.WitherLen <= 0f) v.Shake = FxMath.Min(1f, v.Shake + amount);
    }

    // 体が殻から引きずり出されている間: 重ね絵を今の場所に止め、体の動きに付いて行かせない。false = 体に付け直す
    // sx/sy = 体を今ずらして見せている分 (ずれた後に付いた殻も、ずれる前の場所に置く)
    internal static void Pin(byte id, bool on, float sx = 0f, float sy = 0f)
    {
        var v = Find(id);
        if (v == null || v.Pinned == on || !v.T || !v.Pc) return;
        v.Pinned = on;
        if (on)
        {
            Vector3 p = v.T.position, c = v.Pc.transform.position;
            v.PinX = p.x - sx - c.x;
            v.PinY = p.y - sy - c.y;
            v.PinZ = p.z - c.z;
        }
        else v.T.localPosition = FxMath.V3(0f, 0f, FrontZ);
    }

    internal static bool Has(byte id) => Find(id) != null;

    // 呑まれている途中 (枯れている間も) か、その姿で死んで崩れ始めたところ
    internal static bool Claims(byte id)
    {
        var v = Find(id);
        return v != null && v.Shown > RotFrom || Rotting(id);
    }

    // すぐ消す (会議・役職が外れた)。死んで外れた時は崩れる方へ渡す
    internal static void Drop(byte id)
    {
        var v = Find(id);
        if (v == null) return;
        if (v.Pc && v.Pc.Data != null && v.Pc.Data.IsDead && !MeetingHud.Instance) { Died(id); return; }
        Remove(v);
    }

    internal static void ClearAll()
    {
        for (int i = Live.Count - 1; i >= 0; i--) Remove(Live[i]);
    }

    // 体に付いている重ね絵 (引き抜かれた後の殻は含めない)
    internal static bool HidesCosmetics(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id && Live[i].Bare) return true;
        return false;
    }

    private static Vine Find(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id && !Live[i].Torn) return Live[i];
        return null;
    }

    // 体が根から引き抜かれた: 重ね絵を体から外してその場に残し (中身の抜けた根の殻)、乾いて崩れながら沈んで消える
    internal static void Tear(byte id)
    {
        var v = Find(id);
        if (v != null) Tear(v);
    }

    private static void Tear(Vine v)
    {
        Fell(v);
        if (!v.Go) return;
        var root = Roles.FxRoot.Get();
        if (root) v.T.SetParent(root, true);
        else v.T.SetParent(null, true);
        v.Torn = true;
        v.TornAt = Time.time;
        v.TornPos = v.T.position;
        v.Shake = 0f;
        v.Mat.SetFloat(ShellId, 1f);
        v.Mat.SetFloat(SkinId, 0.3f);
    }

    private static Vine Make(PlayerControl pc)
    {
        MrpBundle.WantOvergrow();
        var proto = MrpBundle.OvergrowMaterials[0];
        var cos = pc.cosmetics;
        var body = cos && cos.currentBodySprite != null ? cos.currentBodySprite.BodySprite : null;
        if (!proto || !body || !body.sprite) return null;
        var go = new GameObject("MrpOvergrowth") { layer = body.gameObject.layer };
        var t = go.transform;
        t.SetParent(body.transform, false);
        t.localPosition = FxMath.V3(0f, 0f, FrontZ);
        t.localScale = FxMath.V3(CellW, CellH, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = Cell();
        sr.sortingOrder = body.sortingOrder;
        sr.maskInteraction = body.maskInteraction;
        var mat = new Material(proto) { hideFlags = HideFlags.HideAndDontSave };
        mat.SetVector(CellId, CellVec());
        int color = cos.ColorId;
        if (color >= 0 && color < Palette.PlayerColors.Length) mat.SetColor(TintId, (Color)Palette.PlayerColors[color]);
        sr.sharedMaterial = mat;
        sr.enabled = false;
        var v = new Vine { Id = pc.PlayerId, Pc = pc, Body = body, Go = go, T = t, Sr = sr, Mat = mat, At = body.transform.position, Size = body.transform.lossyScale };
        Live.Add(v);
        return v;
    }

    private static Vector4 CellVec() => new(PivotX, PivotY, 1f / CellW, 1f / CellH);

    // 範囲いっぱいの白い板 (材質が絵を組むので、uv だけ使う)
    private static Sprite Cell()
    {
        if (_cell) return _cell;
        var tex = Texture2D.whiteTexture;
        _cell = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), FxMath.V2(PivotX, PivotY), tex.width, 0, SpriteMeshType.FullRect);
        _cell.hideFlags = HideFlags.HideAndDontSave;
        return _cell;
    }

    // 体の絵の「絵の単位 → uv」の式。頂点の配列を読むので、絵ごとに 1 回だけ求めて覚える (うずくまった体は 2 枚を行き来する)
    private static readonly Dictionary<IntPtr, (Texture2D tex, Vector4 rect, Vector4 min)> Maps = new();

    // ox/oy = 板の原点から見た体の絵の原点 (絵の単位・板の向きで)・mirror = 体が板と逆を向いている
    private static void SetBody(Material mat, Sprite sp, float ox = 0f, float oy = 0f, bool mirror = false)
    {
        if (!Maps.TryGetValue(sp.Pointer, out var m) || !m.tex)
        {
            if (Maps.Count > 64) Maps.Clear();
            if (!MapOf(sp, out m)) return;
            Maps[sp.Pointer] = m;
        }
        mat.SetTexture(BodyTexId, m.tex);
        var q = m.rect;
        float sx = mirror ? -q.z : q.z;
        mat.SetVector(BodyRectId, new Vector4(q.x - ox * sx, q.y - oy * q.w, sx, q.w));
        mat.SetVector(BodyMinId, m.min);
    }

    // 頂点から式を求める (本編の絵は詰め合わせの 1 枚の中にある)
    private static bool MapOf(Sprite sp, out (Texture2D tex, Vector4 rect, Vector4 min) map)
    {
        map = default;
        var tex = sp.texture;
        if (!tex) return false;
        var vs = sp.vertices;
        var uv = sp.uv;
        int n = Math.Min(vs.Length, uv.Length), xi = 0, xa = 0, yi = 0, ya = 0;
        if (n < 3) return false;
        float u0 = 1f, v0 = 1f, u1 = 0f, v1 = 0f;
        for (int i = 0; i < n; i++)
        {
            if (vs[i].x < vs[xi].x) xi = i;
            if (vs[i].x > vs[xa].x) xa = i;
            if (vs[i].y < vs[yi].y) yi = i;
            if (vs[i].y > vs[ya].y) ya = i;
            u0 = FxMath.Min(u0, uv[i].x); u1 = FxMath.Max(u1, uv[i].x);
            v0 = FxMath.Min(v0, uv[i].y); v1 = FxMath.Max(v1, uv[i].y);
        }
        float dx = vs[xa].x - vs[xi].x, dy = vs[ya].y - vs[yi].y;
        if (dx < 0.01f || dy < 0.01f) return false;
        float su = (uv[xa].x - uv[xi].x) / dx, sv = (uv[ya].y - uv[yi].y) / dy;
        map = (tex, new Vector4(uv[xi].x - su * vs[xi].x, uv[yi].y - sv * vs[yi].y, su, sv), new Vector4(u0, v0, u1, v1));
        return true;
    }

    private static void Remove(Vine v)
    {
        // 消した着せ替えを戻す (ベントの中などで本編が隠している人は、出る時に本編が出す)
        if (v.Bare && v.Pc && v.Pc.cosmetics != null && (v.Pc.Visible || v.Pc.Data is { IsDead: true }))
        {
            if (!CosmeticsHold.Others(v.Id, CosmeticsHold.By.Vine)) v.Pc.cosmetics.SetBodyCosmeticsVisible(true);
            CrewFlip.KeepSkinHidden(v.Id);
            v.Pc.cosmetics.SetPetVisible(true);
        }
        Fell(v);
        if (v.Go) Object.Destroy(v.Go);
        if (v.Mat) Object.Destroy(v.Mat);
        Live.Remove(v);
    }

    // 毎フレーム (体の絵が書かれた後)
    internal static void LateTick()
    {
        TickRot();
        if (Live.Count == 0) return;
        // 時戻しの逆再生が始まったら終える (体の姿は逆再生が置き、使い手は進みを渡し直す)
        if (Roles.RewindPlayback.Active) { ClearAll(); return; }
        if (MeetingHud.Instance) { ClearAll(); return; }
        float now = Time.time, dt = Time.deltaTime;
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var v = Live[i];
            if (v.Torn)
            {
                if (!v.Go || TickTorn(v, now)) Remove(v);
                continue;
            }
            if (!v.Go || !v.Body || !v.Pc || v.Pc.Data == null) { Remove(v); continue; }
            if (v.Pc.Data.IsDead) { Died(v.Id); continue; }
            float t, dry = 0f;
            if (v.WitherLen > 0f)
            {
                float k = (now - v.WitherStart) / v.WitherLen;
                if (k >= 1f) { Remove(v); continue; }
                // 先に色が抜け、少し遅れて根が引いていく
                dry = FxMath.Clamp01(k * 2.2f);
                float e = k * k;
                t = v.WitherFrom * (1f - e);
            }
            else t = v.Shown < 0f ? v.Target : v.Shown + FxMath.Clamp(v.Target - v.Shown, -Follow * dt, Follow * dt);
            v.Shown = t;
            bool on = t > 0.001f && v.Body.enabled && v.Pc.Visible;
            if (v.Sr.enabled != on) v.Sr.enabled = on;
            // 体のあった所は、掴まれて姿勢が変わる前のうずくまった絵で決める
            var sp = v.Body.sprite;
            v.Drawn = sp;
            v.DrawnLeft = v.Body.flipX;
            if (!v.Pinned || !v.Pose)
            {
                if (sp && (!v.Pose || sp.Pointer != v.Pose.Pointer)) { v.Pose = sp; SetBody(v.Mat, sp); }
            }
            // 体の向きに合わせる (本編は歩く向きで体の絵だけを返す)
            bool flip = v.Pinned ? v.Sr.flipX : v.DrawnLeft;
            if (v.Sr.flipX != flip) v.Sr.flipX = flip;
            v.Left = flip;
            v.At = v.Body.transform.position;
            // 揺れ: 小さく左右に震えて減る
            float skin = 1f;
            if (v.Pinned)
            {
                v.Shake = FxMath.Max(0f, v.Shake - dt * 2.4f);
                float s = v.Shake * 0.022f;
                var c = v.Pc.transform.position;
                float px = c.x + v.PinX, py = c.y + v.PinY;
                v.T.position = FxMath.V3(px + s * FxMath.Sin(now * 47f), py + s * 0.4f * FxMath.Sin(now * 31f + 1.1f), c.z + v.PinZ);
                // 体が根の中から出てくるほど、体に張り付いていた樹皮は剥がれて根だけが残る
                float ox = v.At.x - px, oy = v.At.y - py;
                skin = 1f - 0.9f * FxMath.Clamp01(FxMath.Sqrt(ox * ox + oy * oy) / 0.2f);
            }
            else if (v.Shake > 0.001f)
            {
                v.Shake = FxMath.Max(0f, v.Shake - dt * 2.4f);
                float s = v.Shake * 0.035f;
                v.T.localPosition = FxMath.V3(s * FxMath.Sin(now * 47f), s * 0.4f * FxMath.Sin(now * 31f + 1.1f), FrontZ);
            }
            else if (v.Shake != 0f)
            {
                v.Shake = 0f;
                v.T.localPosition = FxMath.V3(0f, 0f, FrontZ);
            }
            if (v.Tree != null) TickTree(v, on);
            if (!on) continue;
            // 材質へ書くのは値が変わった時だけ
            if (FxMath.Abs(t - v.SentGrow) > 0.0008f) { v.SentGrow = t; v.Mat.SetFloat(GrowId, t); }
            TickAsh(v, dt);
            if (dry != v.SentDry) { v.SentDry = dry; v.Mat.SetFloat(DryId, dry); }
            if (FxMath.Abs(skin - v.SentSkin) > 0.01f) { v.SentSkin = skin; v.Mat.SetFloat(SkinId, skin); }
        }
    }

    private const float TornLife = 1.6f;

    // 殻: 引き抜かれた直後に揺れ、0.4 秒後から乾いた色になり、崩れて沈みながら消える。終わったら true
    private static bool TickTorn(Vine v, float now)
    {
        if (v.Veil)
        {
            float u = (now - v.TornAt) / VeilFor;
            if (u >= 1f) return true;
            v.Mat.SetFloat(FadeId, 1f - u * u * (3f - 2f * u));
            v.Mat.SetFloat(DryId, 0.8f * u);
            return false;
        }
        float k = (now - v.TornAt) / TornLife;
        if (k >= 1f) return true;
        float shake = FxMath.Clamp01(1f - k * 5f) * 0.05f;
        float sink = FxMath.Clamp01((k - 0.3f) / 0.7f);
        v.T.position = FxMath.V3(v.TornPos.x + shake * FxMath.Sin(now * 51f), v.TornPos.y - 0.12f * sink * sink, v.TornPos.z);
        v.Mat.SetFloat(DryId, FxMath.Clamp01(k * 2.5f));
        v.Mat.SetFloat(CrumbleId, sink);
        return false;
    }
}
