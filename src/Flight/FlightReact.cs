using System;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 席の人の画面の手応えと知らせ: 弾が当たった印と効き (照準の所)・攻撃が来た向きの弧・画面の縁の赤・突進の知らせと逃げる向き・立て直しの案内。
// どれも自分の画面だけの物で、何も送らない
internal static class FlightReact
{
    private const float HitSec = 0.2f, DirSec = 1.1f, EdgeSec = 0.55f, RamSec = 1.1f;
    private static readonly Color HitCol = new(1f, 1f, 1f, 1f), WeakCol = new(1f, 0.74f, 0.25f, 1f), HurtCol = new(1f, 0.24f, 0.2f, 1f), WarnCol = new(1f, 0.86f, 0.22f, 1f), HotCol = new(1f, 0.36f, 0.2f, 1f);

    private static GameObject _root;
    private static Transform _hitTf, _dirTf, _rangeTf, _warnTf;
    private static SpriteRenderer _hit, _dir, _edge;
    private static readonly SpriteRenderer[] Chev = new SpriteRenderer[3];
    private static TextMeshPro _range, _warn, _recover;
    private static float _hitAt = -9f, _hurtAt = -9f, _ramAt = -9f, _crashAt = -9f, _rangeNext, _edgeA = -1f, _halfH = 3f, _halfW = 5.33f;
    private static float _sizeAt;
    private static bool _hurtByCrash, _hitWeak, _hitOn, _dirOn, _warnOn, _recoverOn, _rangeOn;
    private static int _rangeKey = -1, _warnSide;
    private static Sprite _edgeArt;

    internal static void NoteHit(bool weak)
    {
        float now = Time.time;
        // 弱点の印を、続けて当たった普段の弾の印で消さない
        if (!weak && _hitWeak && now - _hitAt < HitSec) return;
        _hitAt = now; _hitWeak = weak;
    }
    internal static bool Warning => _warnOn; // 突進の知らせを出している (同じ所の字を譲る)
    internal static void NoteCrash() => _crashAt = Time.time;
    internal static void NoteRam() => _ramAt = Time.time;

    internal static void Show(bool on)
    {
        if (_root && _root.activeSelf != on) _root.SetActive(on);
        if (on) return;
        _hitAt = _hurtAt = _ramAt = _crashAt = -9f;
    }

    internal static bool Build(TextMeshPro src)
    {
        if (_root) return true;
        _root = FxRoot.NewHud("MrpFlightReact", 5);
        if (!_root) return false;
        var t = _root.transform;
        t.localPosition = new Vector3(0f, 0f, -19f);
        _edgeArt ??= FxSprites.Rect(96, 54, EdgeAt, "MrpFlightEdge");
        var eg = new GameObject("Edge") { layer = 5 };
        eg.transform.SetParent(t, false);
        eg.transform.localPosition = new Vector3(0f, 0f, 0.5f);
        _edge = eg.AddComponent<SpriteRenderer>();
        _edge.sprite = _edgeArt;
        _edge.enabled = false;
        _edgeA = -1f;
        _hit = FlightGauge.Part(t, "flt_hud_hit", Vector3.zero, 1f, 420f); _hitTf = _hit.transform;
        _dir = FlightGauge.Part(t, "flt_hud_dir", Vector3.zero, 1f, 300f); _dirTf = _dir.transform;
        _hit.enabled = _dir.enabled = _hitOn = _dirOn = false;
        _range = FlightHud.Label(src, t, Vector3.zero, 2.4f, 0.4f, 1.25f, TextAlignmentOptions.Left); _rangeTf = _range.transform;
        _range.gameObject.SetActive(false);
        var wg = new GameObject("Warn") { layer = 5 };
        _warnTf = wg.transform;
        _warnTf.SetParent(t, false);
        _warnTf.localPosition = new Vector3(0f, 1.5f, 0f);
        _warn = FlightHud.Label(src, _warnTf, Vector3.zero, 5f, 0.6f, 2.9f, TextAlignmentOptions.Center);
        _warn.fontStyle = FontStyles.Bold | FontStyles.Italic;
        _warn.outlineWidth = 0.32f;
        for (int i = 0; i < Chev.Length; i++)
        {
            Chev[i] = FlightGauge.Part(_warnTf, "flt_hud_warn", Vector3.zero, 1f, 400f);
            // 明るい花びらの上でも読めるように、暗い影を敷く
            FlightGauge.Part(Chev[i].transform, "flt_hud_warn", new Vector3(0.025f, -0.03f, 0.01f), 1.08f, 400f).color = new Color(0.08f, 0f, 0f, 0.7f);
        }
        wg.SetActive(false);
        _recover = FlightHud.Label(src, t, new Vector3(0f, 0.95f, 0f), 7f, 0.5f, 2.1f, TextAlignmentOptions.Center);
        _recover.gameObject.SetActive(false);
        _hitOn = _dirOn = _warnOn = _recoverOn = _rangeOn = false;
        _rangeKey = -1; _warnSide = 0; _sizeAt = 0f;
        return true;
    }

    // 縁へ向けて濃くなる (真ん中の 6 割は空ける)
    private static float EdgeAt(float x, float y)
    {
        x *= 2f; y *= 2f; // −0.5..0.5 で来る
        float r = MathF.Max(MathF.Abs(x), MathF.Abs(y)) * 0.6f + MathF.Sqrt(x * x + y * y) * 0.4f;
        float k = Math.Clamp((r - 0.62f) / 0.5f, 0f, 1f);
        return k * k;
    }

    // hull = 船体の残り・hurt = このフレームに船体が減った
    internal static void Tick(float now, float hull, bool hurt)
    {
        if (!_root) return;
        if (now >= _sizeAt && Vanilla.Hud && Vanilla.Hud.UICamera is { } cam)
        {
            _sizeAt = now + 0.5f;
            float h = cam.orthographicSize, w = h * cam.aspect;
            if (MathF.Abs(h - _halfH) > 0.01f || MathF.Abs(w - _halfW) > 0.01f || _edgeA < -0.5f)
            {
                _halfH = h; _halfW = w; _edgeA = 0f;
                var b = _edgeArt.bounds.size;
                _edge.transform.localScale = new Vector3(w * 2f / b.x, h * 2f / b.y, 1f);
            }
        }
        if (hurt) { _hurtAt = now; _hurtByCrash = now - _crashAt < 0.8f && now - _ramAt > 0.8f; }
        TickHit(now);
        TickDir(now);
        TickEdge(now, hull);
        TickWarn(now);
        // 立て直しの案内: 飛ばされていて、かわすが使える間だけ
        bool rec = now - _ramAt < RamSec && now - _ramAt > 0.15f && Arena.DodgeWait <= 0f;
        if (rec != _recoverOn)
        {
            _recoverOn = rec;
            if (rec) _recover.text = new Text(FlightTouch.Wanted ? "Battle.Hud.RecoverTouch" : "Battle.Hud.Recover");
            _recover.gameObject.SetActive(rec);
        }
    }

    private static void TickHit(float now)
    {
        bool aim = Arena.AimOnScreen(out float ax, out float ay);
        ax *= _halfW; ay *= _halfH;
        float t = now - _hitAt;
        bool on = aim && t < HitSec;
        if (on != _hitOn) { _hitOn = on; _hit.enabled = on; }
        if (on)
        {
            // 出た瞬間が一番大きく、締まりながら消える
            float k = t / HitSec, s = (_hitWeak ? 1.25f : 0.85f) * (1.35f - 0.35f * Math.Min(1f, k * 3f));
            _hitTf.localPosition = new Vector3(ax, ay, 0f);
            _hitTf.localScale = new Vector3(s, s, 1f);
            var c = _hitWeak ? WeakCol : HitCol;
            c.a = 1f - k * k;
            _hit.color = c;
        }
        // 照準の右に、化物までの距離と弾の効き (通信が落ちている間は出さない)
        bool range = aim && Arena.BossDist > 0f && !BattleComms.Down;
        if (range != _rangeOn) { _rangeOn = range; _range.gameObject.SetActive(range); }
        if (!range) return;
        _rangeTf.localPosition = new Vector3(ax + 1.62f, ay + 0.02f, 0f);
        if (now < _rangeNext) return;
        _rangeNext = now + 0.15f;
        int d = (int)(Arena.BossDist / 10f), m = (int)MathF.Round(Lunge.DamageMul(Arena.BossDist) * 10f), key = d * 100 + m;
        if (key == _rangeKey) return;
        _rangeKey = key;
        string col = m > 10 ? "#FFBE40" : m == 10 ? "#8CFFC4" : m >= 7 ? "#E8E2D0" : "#FF8A70";
        _range.text = $"{d * 10}m\n<size=85%><color={col}>{new Text("Battle.Hud.Power")} ×{m / 10}.{m % 10}</color></size>";
    }

    private static void TickDir(float now)
    {
        float t = now - _hurtAt, ang = 0f;
        // ビルに当たった傷は化物の向きを指さない (耐久が減るのは、ぶつかってからまとめて送って返ってきた後)
        bool on = t < DirSec && !_hurtByCrash && Arena.BossAngle(out ang);
        if (on != _dirOn) { _dirOn = on; _dir.enabled = on; }
        if (!on) return;
        float r = 1.7f + 0.25f * MathF.Exp(-9f * t), c = MathF.Cos(ang), s = MathF.Sin(ang);
        _dirTf.localPosition = new Vector3(c * r, s * r, 0f);
        _dirTf.localRotation = FxMath.RotZ(ang * 57.29578f - 90f);
        var col = HurtCol;
        col.a = 0.95f * (1f - t / DirSec);
        _dir.color = col;
    }

    private static void TickEdge(float now, float hull)
    {
        float t = now - _hurtAt, a = t < EdgeSec ? 0.62f * (1f - t / EdgeSec) : 0f;
        // 残りが少ない間は縁がゆっくり脈打つ
        if (hull < 0.25f && hull > 0f) a = Math.Max(a, 0.16f + 0.12f * MathF.Sin(now * 5.5f));
        a = (int)(a * 50f) / 50f;
        if (a == _edgeA) return;
        _edgeA = a;
        if (_edge.enabled != a > 0f) _edge.enabled = a > 0f;
        if (a > 0f) _edge.color = new Color(0.86f, 0.05f, 0.06f, a);
    }

    private static void TickWarn(float now)
    {
        float side = 0f;
        var p = Arena.LocalShipXyz(out float x, out float y, out float z);
        // 当たって飛ばされた後は、もう知らせない
        bool on = p && !BattleComms.Down && now - _ramAt > 2f && Lunge.Threat(x, z, 60f, out side);
        if (on != _warnOn)
        {
            _warnOn = on;
            _warnTf.gameObject.SetActive(on);
            if (on) { _warn.text = new Text("Battle.Hud.Lunge"); _warnSide = 0; }
        }
        if (!on) return;
        // 近い方の線の外へ。いったん出した向きは、真ん中を越えて反対へ大きく寄るまで変えない
        int s = side >= 0f ? 1 : -1;
        if (_warnSide == 0 || (s != _warnSide && MathF.Abs(side) > 40f)) _warnSide = s;
        // 固まってからは速く瞬く
        bool hot = Lunge.Now is Lunge.Step.Lock or Lunge.Step.Dash;
        float pulse = 0.5f + 0.5f * MathF.Sin(now * (hot ? 26f : 11f));
        // 固まってからは黄と赤を行き来する
        var c = hot ? Color.Lerp(WarnCol, HotCol, pulse) : WarnCol;
        c.a = hot ? 1f : 0.6f + 0.4f * pulse;
        _warn.color = c;
        // 逃げる向き (世界) を画面の右左へ
        bool right = Arena.ScreenRight(Lunge.SideX * _warnSide, Lunge.SideZ * _warnSide);
        float dir = right ? 1f : -1f, run = now * (hot ? 5f : 3f);
        for (int i = 0; i < Chev.Length; i++)
        {
            var ct = Chev[i].transform;
            ct.localPosition = new Vector3(dir * (1.95f + i * 0.62f), 0f, 0f);
            ct.localScale = new Vector3(dir, 1f, 1f);
            float k = run - i * 0.33f;
            c.a = 0.25f + 0.75f * (1f - (k - MathF.Floor(k)));
            Chev[i].color = c;
        }
    }
}
