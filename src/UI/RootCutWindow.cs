using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 場の根を断つ窓 (枠・× の位置・出方と消え方は本編の作業画面と同じ)。
//   床を割って出た根の瘤を、太い根 SiteRoots.Taps 本が床に縫い留めている。鉈は指 (マウス) に付いて動き、
//   太い根の切り込みの所をめがけて速く振り抜くと 1 打。HitsPerTap 打で断ち切れる (前の打ちまでは切り込みが深まる)。
//   切り込みの外を振り抜くと弾かれる。根は時々のたうち、その間の一打も弾かれる。
//   断った根は全員で共有し (ホストが配る)、打ち途中の深さは各自の手元だけの物
// 絵は立体で描いた物 (rootcut_*.png)。枠は棺の作業の窓と同じ物
internal static class RootCutWindow
{
    private const float Ppu = 200f;
    private const float W = 6.5f, H = 4.64f;
    private const float PlateY = 1.993f;            // 枠の上の、案内の字を出す暗い窓
    internal const int HitsPerTap = 4;
    private const float SwingSpeed = 9f;             // 振り抜きとみなす指の速さ (窓の単位 / 秒)
    private const float HitRange = 0.42f, MissRange = 1.1f;
    private const float SwingGap = 0.22f;            // 一打の後、次の一打まで
    private const float WritheSec = 0.55f;
    private const float PendingSec = 1.6f;           // 断ち切った打ちが、ホストに受け取られるのを待つ間

    // 太い根ごとの切り込みの所と、絵の真ん中 (窓の座標)・絵の原点。make_rootcut_task.py の出力
    private static readonly float[] CutX = { -1.4964f, 1.5587f, -0.7822f, 1.0724f };
    private static readonly float[] CutY = { -0.1575f, -0.0872f, 1.3229f, 1.1808f };
    private static readonly float[] ArtX = { -1.385f, 1.55f, -0.7575f, 0.725f }, ArtY = { -0.1775f, -0.3425f, 0.995f, 1.0f };
    private const float BladePivotX = 0.3457f, BladePivotY = 0.2f;

    private static UiWindow _w;
    private static Transform _t, _shake;
    private static byte _room = 255;
    private static readonly SpriteRenderer[] _taps = new SpriteRenderer[SiteRoots.Taps];
    private static readonly Sprite[][] _tapF = new Sprite[SiteRoots.Taps][];
    private static readonly int[] _depth = new int[SiteRoots.Taps];     // 手元の切り込みの深さ (0..HitsPerTap)
    private static readonly float[] _writheAt = new float[SiteRoots.Taps], _nextWrithe = new float[SiteRoots.Taps];
    private static readonly float[] _pendingAt = new float[SiteRoots.Taps];
    private static SpriteRenderer _blade;
    private static TextMeshPro _hint;
    private static string _hintShown;
    private static float _px, _py, _lastSwing = -9f, _shakeAt = -9f, _swingAt = -9f, _glanceAt = -9f, _openAt;
    private static float _swingDir;
    private static bool _was, _shaking;
    private static int _hits;
    private static uint _seed = 91;

    // 確かめ用: 置いた振り (残り秒・始まり → 終わり)
    private static float _tT, _tLen, _tx0, _ty0, _tx1, _ty1;
    private static float _autoGap = -1f, _autoT;

    internal static bool Open => _w != null && _w.Root && UiWindow.Current == _w;
    internal static byte Room => Open ? _room : (byte)255;

    private static float Rand()
    {
        _seed = _seed * 1664525u + 1013904223u;
        return (_seed >> 8) / 16777216f;
    }

    internal static bool Show(byte room)
    {
        if (Open) return true;
        if (!ButtonIcons.Has("rootcut_bg")) return false;
        _w = UiWindow.Open("RootCut", FxMath.V2(W, H), OnClosed, task: true);
        if (_w == null) return false;
        _room = room;
        _t = _w.Root.transform;
        _was = false;
        _stroke = false;
        _hits = 0;
        _hintShown = null;
        _openAt = Time.time;
        _tT = 0f;
        _autoGap = -1f;
        for (int i = 0; i < SiteRoots.Taps; i++)
        {
            _depth[i] = 0;
            _writheAt[i] = -9f;
            _pendingAt[i] = -9f;
            _nextWrithe[i] = Time.time + 1.2f + 2.5f * Rand();
        }
        Build();
        Changed(room);
        MoveSpeed.Add("RootCut", 0f, 9999f);
        var lp = PlayerControl.LocalPlayer;
        if (lp && lp.MyPhysics && lp.MyPhysics.body) lp.MyPhysics.body.velocity = Vector2.zero;
        return true;
    }

    internal static void Close()
    {
        if (Open) _w.Close();
    }

    private static void OnClosed()
    {
        MoveSpeed.Remove("RootCut");
        byte room = _room;
        _room = 255;
        _w = null;
        _blade = null;
        _hint = null;
        System.Array.Clear(_taps, 0, _taps.Length);
        if (room != 255) SiteRoots.Ask(room, SiteRoots.Op.Leave);
    }

    // ---- 作る ----

    private static Sprite Pic(string name, float px = 0.5f, float py = 0.5f) => ButtonIcons.Load(name, Ppu, FxMath.V2(px, py));

    private static SpriteRenderer Put(string name, Transform parent, Sprite sp, Vector2 at, int order)
    {
        var go = Widget.Node(name, parent, 5);
        go.transform.localPosition = FxMath.V3(at.x, at.y, -order * 0.01f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.sortingOrder = order;
        return sr;
    }

    private static void Build()
    {
        for (int i = 0; i < SiteRoots.Taps; i++)
            if (_tapF[i] == null || !_tapF[i][0]) _tapF[i] = ButtonIcons.Frames($"rootcut_tap{i}", HitsPerTap + 1, Ppu);
        // 揺れる中身 (枠は揺らさない)
        _shake = Widget.Node("Shake", _t, 5).transform;
        var zero = FxMath.V2(0f, 0f);
        Put("Bg", _shake, Pic("rootcut_bg"), zero, 1);
        for (int i = 0; i < SiteRoots.Taps; i++)
            _taps[i] = Put("Tap" + i, _shake, _tapF[i]?[0], FxMath.V2(ArtX[i], ArtY[i]), 3 + i);
        Put("Frame", _t, Pic("casket_frame"), zero, 30);
        _blade = Put("Blade", _t, Pic("rootcut_blade", BladePivotX, BladePivotY), FxMath.V2(2.2f, -1.2f), 25);
        BuildText();
    }

    private static void BuildText()
    {
        _hint = null;
        var hud = Vanilla.Hud;
        var src = hud && hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (!src) return;
        _hint = Flight.FlightHud.Label(src, _t, FxMath.V3(0f, PlateY, -0.4f), 4.1f, 0.3f, 1.6f, TextAlignmentOptions.Center);
        _hint.sortingOrder = 40;
        _hint.outlineWidth = 0f;
        _hint.fontStyle = FontStyles.Normal;
        _hint.enableAutoSizing = true; // 枠の窓に収まる大きさまで縮める (言語で長さが違う)
        _hint.fontSizeMin = 0.7f;
        _hint.fontSizeMax = 1.7f;
        _hint.color = FxMath.Rgba(0.93f, 0.97f, 0.94f, 1f);
    }

    // ---- 外からの知らせ ----

    // 断った根が配られた (全員の端末で)
    internal static void Changed(byte room)
    {
        if (!Open || room != _room) return;
        byte mask = SiteRoots.Mask(room);
        for (int i = 0; i < SiteRoots.Taps; i++)
        {
            bool cut = (mask & 1 << i) != 0;
            if (cut) { _depth[i] = HitsPerTap; _pendingAt[i] = -9f; }
            else if (_depth[i] >= HitsPerTap && Time.time - _pendingAt[i] > PendingSec) _depth[i] = HitsPerTap - 1;   // 生え直した
            Look(i);
        }
    }

    // 根が枯れた・消えた
    internal static void Gone(byte room)
    {
        if (!Open || room != _room) return;
        _room = 255;
        _w.Close();
    }

    private static void Look(int i)
    {
        var sr = _taps[i];
        if (!sr || _tapF[i] == null) return;
        sr.sprite = _tapF[i][FxMath.Min(_depth[i], HitsPerTap)];
    }

    // ---- 毎フレーム ----

    internal static void Tick()
    {
        if (!Open) return;
        var lp = PlayerControl.LocalPlayer;
        if (MeetingHud.Instance || ExileController.Instance || !PortKit.Alive(lp) || Flight.Battle.Active || RewindPlayback.Active || !SiteRoots.Up(_room)) { Close(); return; }
        float dt = FxMath.Min(Time.deltaTime, 0.05f), now = Time.time;
        if (_autoGap >= 0f) TickAuto(dt);
        bool down = Point(dt, out float mx, out float my);
        // 待っていた断ち切りが受け取られなかった (速すぎた・ホストが替わった): 深い切り込みへ戻す
        for (int i = 0; i < SiteRoots.Taps; i++)
            if (_pendingAt[i] > 0f && now - _pendingAt[i] > PendingSec && (SiteRoots.Mask(_room) & 1 << i) == 0)
            {
                _pendingAt[i] = -9f;
                _depth[i] = HitsPerTap - 1;
                Look(i);
            }
        TickWrithe(now);
        // 振り抜き: 速く動いている間を 1 振りとし、切り込みを通ったら当たり。通らずに振り終えたら、根のそばを振っていれば弾かれる
        bool fast = false;
        if (down && _was && now - _lastSwing > SwingGap)
        {
            float dx = mx - _px, dy = my - _py, len = FxMath.Sqrt(dx * dx + dy * dy);
            fast = len > 0.0001f && len / dt >= SwingSpeed;
            if (fast) Swing(_px, _py, mx, my, now);
        }
        if (!fast && _stroke) EndStroke(now);
        _px = mx;
        _py = my;
        _was = down;
        TickBlade(mx, my, now);
        TickShake(now);
        TickHint(now);
    }

    private static bool _stroke;
    private static float _strokeNear;

    private static void EndStroke(float now)
    {
        _stroke = false;
        if (_strokeNear <= MissRange) Glance(now);   // 根のそばを振ったが、切り込みを外した
    }

    private static void Glance(float now)
    {
        _lastSwing = now;
        _swingAt = now;
        _glanceAt = now;
        _shakeAt = now - 0.04f;
        Hearing.Self("rootcut_glance", 0.55f, 0.9f + 0.2f * Rand());
    }

    private static void Swing(float x0, float y0, float x1, float y1, float now)
    {
        if (!_stroke) { _stroke = true; _strokeNear = float.MaxValue; }
        _swingDir = x1 >= x0 ? 1f : -1f;
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < SiteRoots.Taps; i++)
        {
            if (_depth[i] >= HitsPerTap) continue;
            float d = SegDist(x0, y0, x1, y1, CutX[i], CutY[i]);
            if (d < bestD) { bestD = d; best = i; }
        }
        if (best < 0) return;
        if (bestD < _strokeNear) _strokeNear = bestD;
        if (bestD > HitRange) return;                // まだ切り込みを通っていない (振りの途中)
        _stroke = false;
        // のたうっている根は弾かれる
        if (now - _writheAt[best] < WritheSec) { Glance(now); return; }
        _lastSwing = now;
        _swingAt = now;
        _hits++;
        _shakeAt = now;
        _depth[best]++;
        Look(best);
        if (_depth[best] >= HitsPerTap)
        {
            _pendingAt[best] = now;
            Hearing.Self("rootcut_sever", 0.85f);
            SiteRoots.Ask(_room, SiteRoots.Op.Sever, (byte)best);
        }
        else Hearing.Self("rootcut_chop", 0.7f, 0.92f + 0.08f * _depth[best] + 0.06f * Rand());
        // 打たれた根はしばらくのたうたない (打った直後に弾かれる理不尽を作らない)
        _nextWrithe[best] = FxMath.Max(_nextWrithe[best], now + 1.0f);
    }

    private static float SegDist(float x0, float y0, float x1, float y1, float px, float py)
    {
        float dx = x1 - x0, dy = y1 - y0, l2 = dx * dx + dy * dy;
        float u = l2 > 0f ? FxMath.Clamp01(((px - x0) * dx + (py - y0) * dy) / l2) : 0f;
        float ex = x0 + dx * u - px, ey = y0 + dy * u - py;
        return FxMath.Sqrt(ex * ex + ey * ey);
    }

    // 太い根が時々のたうつ (絵を小さく揺らす)。のたうちの前は少し震えて知らせる
    private static void TickWrithe(float now)
    {
        for (int i = 0; i < SiteRoots.Taps; i++)
        {
            var sr = _taps[i];
            if (!sr) continue;
            if (_depth[i] >= HitsPerTap)
            {
                // 断ち切れた根は動かさない (のたうちの途中で断たれた時だけ元の位置へ戻す)
                if (now - _writheAt[i] < WritheSec + 0.1f) sr.transform.localPosition = FxMath.V3(ArtX[i], ArtY[i], -(3 + i) * 0.01f);
                continue;
            }
            if (now >= _nextWrithe[i])
            {
                _writheAt[i] = now;
                _nextWrithe[i] = now + 2.4f + 3f * Rand();
                Hearing.Self("strain_creak_" + (1 + i % 2), 0.35f, 0.7f + 0.1f * i);
            }
            float k = now - _writheAt[i];
            float ox = 0f, oy = 0f;
            if (k < WritheSec)
            {
                float a = (1f - k / WritheSec) * 0.09f;
                ox = a * FxMath.Sin(k * 47f + i);
                oy = a * 0.6f * FxMath.Sin(k * 31f + i * 2f);
            }
            sr.transform.localPosition = FxMath.V3(ArtX[i] + ox, ArtY[i] + oy, -(3 + i) * 0.01f);
        }
    }

    // 鉈: 指に付いて動く。振った直後は振った向きへ倒れて戻る
    private static void TickBlade(float mx, float my, float now)
    {
        if (!_blade) return;
        float half = W * 0.5f - 0.6f, halfH = H * 0.5f - 0.7f;   // 窓の内側に留める (刃が枠の外へ出ない)
        float x = FxMath.Max(-half, FxMath.Min(half, mx)), y = FxMath.Max(-halfH, FxMath.Min(halfH, my));
        float k = (now - _swingAt) / 0.18f;
        float ang = -25f;
        if (k < 1f) ang += _swingDir * -70f * FxMath.Sin(FxMath.Clamp01(k) * Mathf.PI);
        // 弾かれた: 手が跳ね返る
        float g = (now - _glanceAt) / 0.2f;
        if (g < 1f) { ang += 25f * (1f - g); y += 0.15f * (1f - g); }
        _blade.transform.localPosition = FxMath.V3(x, y - 0.2f, -0.25f);
        _blade.transform.localEulerAngles = FxMath.V3(0f, 0f, ang);
    }

    private static void TickShake(float now)
    {
        if (!_shake) return;
        float k = (now - _shakeAt) / 0.14f;
        if (k >= 1f)
        {
            if (_shaking) { _shaking = false; _shake.localPosition = FxMath.V3(0f, 0f, 0f); }   // 揺れが止まった時に 1 回だけ戻す
            return;
        }
        _shaking = true;
        float a = (1f - k) * 0.06f;
        _shake.localPosition = FxMath.V3(a * FxMath.Sin(k * 90f), a * FxMath.Cos(k * 70f), 0f);
    }

    private static void TickHint(float now)
    {
        if (!_hint) return;
        string h = now - _glanceAt < 1.2f ? "Roots.Hint.Glance" : Roles.Impostor.Abyss.CriticalSabotage() ? "Roots.Hint.Urgent" : "Roots.Hint.Chop";
        if (h == _hintShown) return;
        _hintShown = h;
        _hint.text = new Text(h);
    }

    // 指の位置 (窓の座標)。PC = 左ボタン・スマホ = 窓を開いてから触れた 1 本
    private static bool Point(float dt, out float x, out float y)
    {
        if (_tT > 0f)
        {
            _tT -= dt;
            float k = 1f - FxMath.Clamp01(_tT / _tLen);
            x = _tx0 + (_tx1 - _tx0) * k;
            y = _ty0 + (_ty1 - _ty0) * k;
            return _tT > 0f;
        }
        x = _px;
        y = _py;
        var hud = Vanilla.Hud;
        var cam = hud ? hud.UICamera : null;
        if (!cam) return false;
        OneFinger.Read();
        var v = _t.InverseTransformPoint(cam.ScreenToWorldPoint(OneFinger.Pos));
        x = v.x;
        y = v.y;
        return OneFinger.Held;
    }

    // ---- 確かめ用 ----

    internal static string Describe() =>
        !Open ? "window=closed" : $"window room={_room} hits={_hits} depth={string.Join("/", _depth)} mask={SiteRoots.Mask(_room)}";

    // 太い根 i の切り込みを横切って振り抜く (miss = 切り込みから外して振る)
    internal static bool TestSwing(int i, bool miss)
    {
        if (!Open || i < 0 || i >= SiteRoots.Taps) return false;
        float oy = miss ? 0.7f : 0f;
        _tx0 = CutX[i] - 0.8f;
        _tx1 = CutX[i] + 0.8f;
        _ty0 = _ty1 = CutY[i] + oy;
        _px = _tx0;
        _py = _ty0;
        _was = true;
        _tT = _tLen = 0.1f;
        return true;
    }

    internal static bool TestAuto(float gap)
    {
        if (!Open) return false;
        _autoGap = gap;
        _autoT = 0f;
        return true;
    }

    private static void TickAuto(float dt)
    {
        if (_tT > 0f || (_autoT += dt) < _autoGap) return;
        _autoT = 0f;
        float now = Time.time;
        for (int i = 0; i < SiteRoots.Taps; i++)
        {
            if (_depth[i] >= HitsPerTap) continue;
            if (now - _writheAt[i] < WritheSec) return;   // のたうちが収まるのを待つ
            TestSwing(i, false);
            return;
        }
    }
}
