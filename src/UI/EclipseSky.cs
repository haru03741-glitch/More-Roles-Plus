using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 蝕星旅団 (特別枠) の場面の背景: 皆既の蝕の空。出た時は少し明るい紅の夜で、蝕が満ちるにつれて暗く沈み、
// 暗くなってから星が見え始める (本物の皆既日食と同じ順)。下には赤い霞、真ん中に蝕の印とコロナの照り。
// 役職の発表と勝った時の終わりの画面で使う。発表のひと押し (Flare) は、蝕の円の縁に一点の光が灯って横へ走る
// (ダイヤモンドリング)。重ね順 (奥 → 手前) = 夜空 → 星 → 霞 → 照り → 印 → ひと押しの光。動かすのは出ている間だけ
internal sealed class EclipseSky
{
    private const int Stars = 32;
    private const float Dim = 0.9f;            // 夜空が暗く沈みきるまで (秒)
    private const float StarAt = 0.55f, StarIn = 0.8f;
    private const float MarkAt = 0.3f, MarkIn = 0.5f;
    private const float FlareIn = 0.06f, FlareOut = 0.9f;
    // 印の絵の中の蝕の円 (印の高さに対する割合): 中心のずれ・半径
    private const float DiskDy = -0.0105f, DiskR = 0.175f;

    private static readonly List<EclipseSky> Live = new();
    private static Sprite _vramp, _dot, _soft, _streak;

    private GameObject _go;
    private SpriteRenderer _night, _lift, _haze, _glow, _mark, _flare, _streakL;
    private readonly SpriteRenderer[] _star = new SpriteRenderer[Stars];
    private readonly float[] _starA = new float[Stars], _starF = new float[Stars], _starP = new float[Stars];
    private float _t0, _markH, _markA, _markK, _flareT = -1f;
    private bool _hasMark;
    private float _skyZ;
    private Vector3 _streakScale;

    public GameObject Root => _go;

    // parent の localPosition (cx, cy, z) を中心に w×h を埋める。markH = 印の高さ (0 = 出さない)。markAlpha = 印の濃さ
    public static EclipseSky Make(Transform parent, float cx, float cy, float z, float w, float h, int layer, float markH, float markAlpha)
    {
        var s = new EclipseSky();
        s.Build(parent, cx, cy, z, w, h, layer, markH, markAlpha);
        Live.Add(s);
        return s;
    }

    // いちばん新しい空で、蝕の円の縁に光を灯す (発表のひと押し)。frontZ = 空の親の中で光を置く奥行き
    // (印は役職名の後ろにあるので、灯る間だけ字より手前へ出す)
    internal static void FlareLatest(float frontZ)
    {
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var s = Live[i];
            if (!s._go || !s._hasMark) continue;
            s._flareT = Time.time - s._t0;
            float mz = s._mark.transform.localPosition.z;
            var fp = s._flare.transform.localPosition;
            s._flare.transform.localPosition = FxMath.V3(fp.x, fp.y, frontZ - s._skyZ - mz);
            var sp = s._streakL.transform.localPosition;
            s._streakL.transform.localPosition = FxMath.V3(sp.x, sp.y, frontZ - s._skyZ - mz + 0.01f);
            return;
        }
    }

    private void Build(Transform parent, float cx, float cy, float z, float w, float h, int layer, float markH, float markAlpha)
    {
        _go = new GameObject("EclipseSky") { layer = layer };
        var tf = _go.transform;
        tf.SetParent(parent, false);
        tf.localPosition = FxMath.V3(cx, cy, z);
        _skyZ = z;
        _t0 = Time.time;

        _night = Quad("Night", DuelHud.WhiteSprite(), 0f, 0f, 0.05f, w, h, layer);
        // 蝕が満ちる前の明るさ (上から薄れて消える)
        _lift = Quad("Lift", DuelHud.WhiteSprite(), 0f, 0f, 0.045f, w, h, layer);
        var rng = new System.Random(11);
        for (int i = 0; i < Stars; i++)
        {
            float sx = ((float)rng.NextDouble() - 0.5f) * w, sy = h * (-0.15f + 0.65f * (float)rng.NextDouble());
            float sz = 0.025f + 0.04f * (float)rng.NextDouble();
            _star[i] = Quad("Star", Dot, sx, sy, 0.04f, sz, sz, layer);
            _starA[i] = 0.25f + 0.55f * (float)rng.NextDouble();
            _starF[i] = 0.3f + 0.9f * (float)rng.NextDouble();
            _starP[i] = (float)rng.NextDouble() * 6.283f;
        }
        // 地平の赤い霞 (下の 45%・下ほど濃い)
        _haze = Quad("Haze", VRamp, 0f, -h * 0.5f + h * 0.225f, 0.03f, w, h * 0.45f, layer);

        _markH = markH;
        _markA = markAlpha;
        if (markH > 0f)
        {
            _glow = Quad("MarkGlow", Soft, 0f, 0f, 0f, markH * 1.9f, markH * 1.9f, layer);
            var sp = RoleArt.MarkSprite("mark_Brigade_Large");
            if (sp)
            {
                _mark = Quad("Mark", sp, 0f, 0f, -0.01f, 1f, 1f, layer);
                _markK = markH / sp.bounds.size.y;
                _mark.transform.localScale = FxMath.V3(_markK, _markK, 1f);
                _hasMark = true;
                // ダイヤモンドリング: 蝕の円の右上の縁の一点と、そこから横へ走る光
                float d = DiskR * markH * 0.7071f;
                _flare = Quad("Flare", Soft, d, DiskDy * markH + d, -0.02f, markH * 0.22f, markH * 0.22f, layer);
                _streakL = Quad("FlareStreak", Streak, d, DiskDy * markH + d, -0.021f, markH * 2.2f, markH * 0.03f, layer);
                // 印の子にする (呼ぶ側が印を役職名や勝利の字の後ろへ動かすと一緒に動く)
                _flare.transform.SetParent(_mark.transform, true);
                _streakL.transform.SetParent(_mark.transform, true);
                _streakScale = _streakL.transform.localScale;
            }
        }
        Tick(Time.time);
    }

    private SpriteRenderer Quad(string name, Sprite sp, float x, float y, float z, float w, float h, int layer)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(_go.transform, false);
        go.transform.localPosition = FxMath.V3(x, y, z);
        float sh = sp ? sp.bounds.size.y : 1f, sw = sp ? sp.bounds.size.x : 1f;
        go.transform.localScale = FxMath.V3(w / sw, h / sh, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.color = FxMath.Rgba(1f, 1f, 1f, 0f);
        return sr;
    }

    private bool Tick(float now)
    {
        if (!_go) return false;
        float t = now - _t0;
        const float a = 1f; // 全体の濃さ (消えるのは親ごと)
        // 夜の地は最初から出す (本編の黒い板の代わり)。蝕が満ちる前の紅い明るさが Dim 秒で引く
        _night.color = FxMath.Rgba(0.02f, 0.008f, 0.02f, a);
        float lift = 1f - FxMath.Clamp01(t / Dim);
        lift *= lift;
        _lift.color = FxMath.Rgba(0.32f, 0.07f, 0.08f, 0.55f * lift * a);
        float sk = FxMath.Clamp01((t - StarAt) / StarIn) * a;
        for (int i = 0; i < Stars; i++)
        {
            float tw = 0.6f + 0.4f * FxMath.Sin(t * _starF[i] * 6.283f + _starP[i]);
            _star[i].color = FxMath.Rgba(1f, 0.93f, 0.86f, _starA[i] * tw * sk);
        }
        float hz = 0.8f + 0.2f * FxMath.Sin(t * 0.9f);
        _haze.color = FxMath.Rgba(0.55f, 0.05f, 0.07f, 0.62f * hz * FxMath.Clamp01(t / 0.3f) * a);

        if (_markH > 0f)
        {
            float mk = FxMath.Clamp01((t - MarkAt) / MarkIn);
            float ease = 1f - (1f - mk) * (1f - mk);
            // コロナの照り: ゆっくり息をする。ひと押しの間は強まる
            float fl = Flare(t);
            float breath = 0.82f + 0.18f * FxMath.Sin(t * 1.4f);
            _glow.color = FxMath.Rgba(1f, 0.42f, 0.2f, (0.34f * breath + 0.3f * fl) * ease * a);
            if (_hasMark)
            {
                _mark.color = FxMath.Rgba(1f, 1f, 1f, _markA * ease * a);
                if (mk < 1f || t < MarkAt + MarkIn + 0.1f)
                {
                    float b = _markK * (1.06f - 0.06f * ease);
                    _mark.transform.localScale = FxMath.V3(b, b, 1f);
                }
                _flare.color = FxMath.Rgba(1f, 0.97f, 0.9f, fl * a);
                _streakL.color = FxMath.Rgba(1f, 0.9f, 0.75f, 0.85f * fl * a);
                if (fl > 0f)
                {
                    float s = 0.6f + 0.4f * fl;
                    _streakL.transform.localScale = FxMath.V3(_streakScale.x * s, _streakScale.y, 1f);
                }
            }
        }
        return true;
    }

    // ひと押しの光の強さ (灯ってすぐ最大・ゆっくり引く)
    private float Flare(float t)
    {
        if (_flareT < 0f) return 0f;
        float u = t - _flareT;
        if (u < 0f || u > FlareIn + FlareOut) return 0f;
        if (u < FlareIn) return u / FlareIn;
        float k = 1f - (u - FlareIn) / FlareOut;
        return k * k;
    }

    internal static void TickAll()
    {
        if (Live.Count == 0) return;
        float now = Time.time;
        for (int i = Live.Count - 1; i >= 0; i--)
            if (!Live[i].Tick(now)) Live.RemoveAt(i);
    }

    // ---- 光と粒 (式から 1 回だけ焼く) ----

    // 上が透明・下が不透明
    private static Sprite VRamp => _vramp ? _vramp : _vramp = FxSprites.Rect(4, 64, (x, y) =>
    {
        float k = FxMath.Clamp01(0.5f - y);
        return k * k;
    }, "MrpEclipseVRamp");

    private static Sprite Dot => _dot ? _dot : _dot = FxSprites.Rect(16, 16, FxSprites.Dot, "MrpEclipseDot");
    private static Sprite Soft => _soft ? _soft : _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpEclipseSoft");

    // 横に長く走る細い光 (真ん中ほど明るい)
    private static Sprite Streak => _streak ? _streak : _streak = FxSprites.Rect(128, 16, (x, y) =>
    {
        float hx = FxMath.Clamp01(1f - FxMath.Abs(x) * 2f);
        float hy = FxMath.Clamp01(1f - FxMath.Abs(y) * 2f);
        return hx * hx * hx * hy * hy;
    }, "MrpEclipseStreak");
}
