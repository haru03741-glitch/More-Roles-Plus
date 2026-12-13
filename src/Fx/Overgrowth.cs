using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// うずくまって手を合わせた体 (CrewFlip の mourn) が、根と花に呑まれていく重ね絵。
// 使い手は進み (0〜1) を渡すだけ。段の間は次の段を上へ重ねて濃くし、進みは毎フレーム滑らかに追う。
// 消える時は段を逆に早回しして、色を枯らしながら引いていく (Wither)。引っ張られた時は揺れる (Tug)。
internal static class Overgrowth
{
    private const int Frames = 8;
    private const float Ppu = 200f;                 // 体の絵 (100 px/単位) の倍の細かさ
    private const float PivotX = 0.3316f, PivotY = 0.7032f; // 体の絵 (本編のかくれんぼの 164 番) の原点が重ね絵の中のどこか
    private const float FrontZ = -0.0007f;          // 体と着せ替えより手前
    private const float Follow = 2.5f;              // 進みを追う速さ (1 秒あたり)

    private sealed class Vine
    {
        public byte Id;
        public PlayerControl Pc;
        public SpriteRenderer Body;
        public GameObject Go;
        public Transform T;
        public SpriteRenderer A, B;
        public float Target, Shown = -1f;
        public float WitherFrom, WitherStart, WitherLen;   // WitherLen > 0 = 枯れている途中
        public float Shake;                                 // 揺れの強さ (時間で減る)
        public int Stage = -1;
        public float LastDry = -1f, LastFrac = -1f;
        public bool Torn;                                   // 体が引き抜かれた後の、その場に残った根の殻
        public float TornAt;
        public Vector3 TornPos;
        public bool Pinned;                                 // 体が引かれてずれても、重ね絵 (殻) はこの場に残す
        public float PinX, PinY, PinZ;                      // 残す所 (人の位置からのずれ)
    }

    private static readonly List<Vine> Live = new();
    private static Sprite[] _frames;

    // 進みを渡す (無ければ作る)。体が無い・絵が無い時は何もしない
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
    internal static float Wither(byte id, float seconds = 0.7f)
    {
        var v = Find(id);
        if (v == null) return 0f;
        if (v.WitherLen > 0f) return FxMath.Max(0f, v.WitherStart + v.WitherLen - Time.time);
        float from = v.Shown < 0f ? v.Target : v.Shown;
        if (from <= 0.01f) { Remove(v); return 0f; }
        v.WitherFrom = from;
        v.WitherStart = Time.time;
        v.WitherLen = seconds * (0.4f + 0.6f * from);
        return v.WitherLen;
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

    // すぐ消す (会議・死んだ・役職が外れた)
    internal static void Drop(byte id)
    {
        var v = Find(id);
        if (v != null) Remove(v);
    }

    internal static void ClearAll()
    {
        for (int i = Live.Count - 1; i >= 0; i--) Remove(Live[i]);
    }

    // 体に付いている重ね絵 (引き抜かれた後の殻は含めない)
    private static Vine Find(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id && !Live[i].Torn) return Live[i];
        return null;
    }

    // 体が根から引き抜かれた: 重ね絵を体から外してその場に残し (中身の抜けた根の殻)、乾いて崩れながら沈んで消える
    internal static void Tear(byte id)
    {
        var v = Find(id);
        if (v == null || !v.Go) return;
        var root = Roles.FxRoot.Get();
        if (root) v.T.SetParent(root, true);
        else v.T.SetParent(null, true);
        v.Torn = true;
        v.TornAt = Time.time;
        v.TornPos = v.T.position;
        v.Shake = 0f;
        // 体の分だけ空いた殻は、引き抜かれた勢いで一度大きく揺れる
        v.LastDry = -1f;
    }

    private static Vine Make(PlayerControl pc)
    {
        var cos = pc.cosmetics;
        var body = cos && cos.currentBodySprite != null ? cos.currentBodySprite.BodySprite : null;
        if (!body) return null;
        _frames ??= Load();
        if (_frames == null) return null;
        var go = new GameObject("MrpOvergrowth") { layer = body.gameObject.layer };
        var t = go.transform;
        t.SetParent(body.transform, false);
        t.localPosition = FxMath.V3(0f, 0f, FrontZ);
        var v = new Vine { Id = pc.PlayerId, Pc = pc, Body = body, Go = go, T = t };
        v.A = NewLayer(go, body, 0);
        v.B = NewLayer(go, body, 1);
        Live.Add(v);
        return v;
    }

    private static SpriteRenderer NewLayer(GameObject parent, SpriteRenderer body, int order)
    {
        var go = new GameObject(order == 0 ? "A" : "B") { layer = body.gameObject.layer };
        go.transform.SetParent(parent.transform, false);
        go.transform.localPosition = FxMath.V3(0f, 0f, -0.00005f * order);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sortingOrder = body.sortingOrder;
        sr.maskInteraction = body.maskInteraction;
        sr.enabled = false;
        return sr;
    }

    private static Sprite[] Load()
    {
        var sheet = Roles.ButtonIcons.Load("abyss_rite_overgrow", Ppu, new Vector2(0.5f, 0.5f));
        if (!sheet) return null;
        var tex = sheet.texture;
        const int cols = 4, rows = 2;
        int w = tex.width / cols, h = tex.height / rows;
        var list = new Sprite[Frames];
        for (int i = 0; i < Frames; i++)
        {
            int cx = i % cols, cy = rows - 1 - i / cols;
            list[i] = Sprite.Create(tex, new Rect(cx * w, cy * h, w, h), new Vector2(PivotX, PivotY), Ppu, 0, SpriteMeshType.FullRect);
            list[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return list;
    }

    private static void Remove(Vine v)
    {
        if (v.Go) Object.Destroy(v.Go);
        Live.Remove(v);
    }

    // 毎フレーム (体の絵が書かれた後)
    internal static void LateTick()
    {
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
            if (!v.Go || !v.Body || !v.Pc || v.Pc.Data == null || v.Pc.Data.IsDead)
            {
                Remove(v);
                continue;
            }
            float t;
            float dry = 0f;
            if (v.WitherLen > 0f)
            {
                float k = (now - v.WitherStart) / v.WitherLen;
                if (k >= 1f) { Remove(v); continue; }
                // 先に色が抜け、少し遅れて根が引いていく
                dry = FxMath.Clamp01(k * 2.2f);
                float e = k * k;
                t = v.WitherFrom * (1f - e);
            }
            else
            {
                t = v.Shown < 0f ? v.Target : v.Shown + FxMath.Clamp(v.Target - v.Shown, -Follow * dt, Follow * dt);
            }
            v.Shown = t;
            bool on = v.Body.enabled && v.Pc.Visible;
            Show(v, t, on, dry);
            // 体の向きに合わせる (本編は歩く向きで体の絵だけを返す)
            bool flip = v.Pinned ? v.A.flipX : v.Body.flipX;
            if (v.A.flipX != flip) { v.A.flipX = flip; v.B.flipX = flip; }
            // 揺れ: 小さく左右に震えて減る
            if (v.Pinned)
            {
                v.Shake = FxMath.Max(0f, v.Shake - dt * 2.4f);
                float s = v.Shake * 0.022f;
                var c = v.Pc.transform.position;
                v.T.position = FxMath.V3(c.x + v.PinX + s * FxMath.Sin(now * 47f), c.y + v.PinY + s * 0.4f * FxMath.Sin(now * 31f + 1.1f), c.z + v.PinZ);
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
        }
    }

    private const float TornLife = 1.6f;

    // 殻: 引き抜かれた直後に揺れ、0.4 秒後から乾いた色になって崩れるように沈みながら薄れる。終わったら true
    private static bool TickTorn(Vine v, float now)
    {
        float k = (now - v.TornAt) / TornLife;
        if (k >= 1f) return true;
        float shake = FxMath.Clamp01(1f - k * 5f) * 0.05f;
        float sink = FxMath.Clamp01((k - 0.3f) / 0.7f);
        v.T.position = FxMath.V3(v.TornPos.x + shake * FxMath.Sin(now * 51f), v.TornPos.y - 0.18f * sink * sink, v.TornPos.z);
        float dry = FxMath.Clamp01(k * 2.5f);
        float a = 1f - sink;
        float r = 1f - 0.35f * dry, g = 1f - 0.42f * dry, b = 1f - 0.5f * dry;
        v.A.color = FxMath.Rgba(r, g, b, a);
        v.B.color = FxMath.Rgba(r, g, b, a * FxMath.Clamp01(v.LastFrac < 0f ? 1f : v.LastFrac * 1.4f));
        return false;
    }

    // 段の間は、次の段を上へ重ねて濃くする。dry = 枯れの色 (0〜1)
    private static void Show(Vine v, float t, bool on, float dry)
    {
        float f = t * Frames;
        int k = FxMath.Min((int)f, Frames - 1);
        float frac = f >= Frames ? 1f : f - (int)f;
        if (!on || f <= 0.001f)
        {
            if (v.A.enabled) v.A.enabled = false;
            if (v.B.enabled) v.B.enabled = false;
            return;
        }
        if (k != v.Stage)
        {
            v.Stage = k;
            if (k > 0) v.A.sprite = _frames[k - 1];
            v.B.sprite = _frames[k];
            v.LastFrac = -1f;
        }
        bool aOn = k > 0;
        if (v.A.enabled != aOn) v.A.enabled = aOn;
        if (!v.B.enabled) v.B.enabled = true;
        // 色は変わった時だけ書く。枯れる色: 灰がかった茶へ寄せて、少し透かす
        if (dry == v.LastDry && System.MathF.Abs(frac - v.LastFrac) < 0.004f) return;
        v.LastDry = dry;
        v.LastFrac = frac;
        float r = 1f - 0.35f * dry, g = 1f - 0.42f * dry, b = 1f - 0.5f * dry, a = 1f - 0.25f * dry;
        v.A.color = FxMath.Rgba(r, g, b, a);
        v.B.color = FxMath.Rgba(r, g, b, a * FxMath.Clamp01(frac * 1.4f));
    }
}
