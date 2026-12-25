using System;
using System.Collections.Generic;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Roles;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// 小さな船に乗った人 (ミラHQ・ポーラス・ファングル)。
// 乗り込みの間: 乗った人は船の中の自分の場所まで自動で歩いて、そこで待つ (動かすのは本人の端末だけ・ほかの端末には普段の位置の同期で届く)。
// 飛び立つ時: 体と着せ替えをただの絵として船の絵の子に複製し、本人の体は隠す。扉と屋根の蓋は人より手前にあるので、閉まるまで中に見える。
// ファングルは蓋が無いので最後まで見えている: 船尾から来る幹に気付いて飛びのき、巻かれる間は身を縮め、引き戻されるたびに船首の側へ投げ出される
internal static class DropshipCrew
{
    // ---- 乗り込みの間 ----
    private sealed class Seat { public PlayerControl P; public Vector2 From, Gate, To; public int Leg; public float Fast; public bool Mine, Solid; }
    private static readonly List<Seat> Seats = new();

    internal static void Board(PlayerControl p, bool hurry)
    {
        if (!p || !DropshipLift.Berth(p.PlayerId, out var gate, out var to)) return;
        foreach (var o in Seats) if (o.P == p) return;
        var s = new Seat { P = p, From = p.GetTruePosition(), Gate = gate, To = to, Fast = hurry ? 2.2f : 1.25f, Mine = p.AmOwner };
        // もう入り口より奥にいる人は、入り口へ戻らずに自分の場所へ
        if (s.From.y >= gate.y) s.Leg = 1;
        if (s.Mine)
        {
            // 船体の当たりの中へ入るので、降りるまで当たりを切っておく
            s.Solid = p.Collider && p.Collider.enabled;
            if (s.Solid) p.Collider.enabled = false;
        }
        // ダミーは自分で歩けないので、そのまま置く
        if (p.isDummy && AmongUsClient.Instance.AmHost && p.NetTransform)
        {
            var root = p.transform.position;
            p.NetTransform.RpcSnapTo(FxMath.V2(to.x + root.x - s.From.x, to.y + root.y - s.From.y));
        }
        Seats.Add(s);
    }

    // FixedUpdate
    internal static void Walk()
    {
        for (int i = Seats.Count - 1; i >= 0; i--)
        {
            var s = Seats[i];
            if (!s.Mine || !s.P || !s.P.MyPhysics || s.P.Data == null) continue;
            if (s.P.Data.IsDead)
            {
                // 途中で倒れた人は、その場で止めて手を離す
                s.P.MyPhysics.body.velocity = FxMath.V2(0f, 0f);
                if (s.Solid && s.P.Collider) s.P.Collider.enabled = true;
                Seats.RemoveAt(i);
                continue;
            }
            var body = s.P.MyPhysics.body;
            var at = s.P.GetTruePosition();
            var to = s.Leg == 0 ? s.Gate : s.To;
            float dx = to.x - at.x, dy = to.y - at.y, d = FxMath.Sqrt(dx * dx + dy * dy);
            if (d < (s.Leg == 0 ? 0.15f : 0.04f))
            {
                if (s.Leg == 0) s.Leg = 1; else body.velocity = FxMath.V2(0f, 0f);
                continue;
            }
            // 着く所で行き過ぎない速さまで落とす
            float v = FxMath.Min(s.P.MyPhysics.TrueSpeed * s.Fast, d / Time.fixedDeltaTime) / d;
            body.velocity = FxMath.V2(dx * v, dy * v);
        }
    }

    // 乗り込みが終わった: 当たりを戻し、自分の物を乗った時の場所へ返す (戦いの後に戻る所にもなる)
    internal static void Land()
    {
        foreach (var s in Seats)
        {
            if (!s.Mine || !s.P) continue;
            if (s.P.MyPhysics) s.P.MyPhysics.body.velocity = FxMath.V2(0f, 0f);
            if (s.Solid && s.P.Collider) s.P.Collider.enabled = true;
            if (!ShipStatus.Instance) continue; // 船がもう無い (部屋を出た) 時は動かさない
            var foot = s.P.GetTruePosition();
            var root = s.P.transform.position;
            var back = FxMath.V2(s.From.x + root.x - foot.x, s.From.y + root.y - foot.y);
            if (s.P == PlayerControl.LocalPlayer) Net.Teleport.Self(back);
            else if (s.P.NetTransform) s.P.NetTransform.RpcSnapTo(back);
        }
        Seats.Clear();
    }

    // ---- 飛び立つ時 ----
    private struct Part { public Transform T; public SpriteRenderer Sr; public float X, Y, Z; public byte Kind; } // Kind: 0 = 体・1 = 頭の物・2 = 服
    private sealed class Doll
    {
        public GameObject Go;
        public Transform T;
        public readonly List<Part> Parts = new();
        public Sprite Idle;
        public float X, Y;         // 船の中の場所 (足元・船の単位)
        public float Foot;         // 体の根から足元まで (船の単位)
        public float K;            // 絵の 1 単位が船の何単位か
        public float Free;         // 船首の側へ滑れる長さ
        public float Lag;          // 人ごとの反応の遅れ
        public int Kind, Pose = int.MinValue;
        public bool Left, Loose;   // Loose = 立ち姿でない時に写した (服は出さない)
    }
    private static readonly List<Doll> Dolls = new();
    private static readonly List<Object> Trash = new();
    private static Transform _ship;
    private static float _flip, _su, _dx, _dy;
    private static bool _wild;
    private static float _shut; // 扉と蓋が閉まり切って、中が見えなくなる時刻
    private static Func<float, float> _depth;

    // ship = 船の絵の親・flip = 船の向き (反転 = -1)・unit = 船の 1 単位が世界の何単位か・(dx, dy) = 船尾の側 (船の座標)・depth = 足元の高さ (船の単位) → 船の絵の中の奥行き
    internal static void Lift(Transform ship, float ox, float oy, float sx, float sy, bool wild, float dx, float dy, Func<float, float> depth, float shut)
    {
        Drop();
        _ship = ship;
        _flip = sx < 0f ? -1f : 1f;
        _su = sy;
        _wild = wild;
        _dx = dx; _dy = dy;
        _depth = depth;
        _shut = shut;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || !Voyage.IsBoarded(p.PlayerId)) continue;
            if (PortKit.Alive(p) && p.cosmetics != null)
            {
                try { Copy(p, ox, oy, sx, sy); }
                catch (Exception e) { Plugin.Logger.LogWarning($"dropship crew: {p.PlayerId} {e.Message}"); }
            }
            p.Visible = false;
        }
        Tick(0f, 0f);
    }

    private static void Copy(PlayerControl p, float ox, float oy, float sx, float sy)
    {
        byte id = p.PlayerId;
        // 走っている途中や、ほかの演出で姿勢の変わっている体の絵は、立ち姿として使えない
        var anim = p.MyPhysics ? p.MyPhysics.Animations : null;
        bool posed = CrewFlip.IsPlaying(id) || anim != null && anim.IsPlayingRunAnimation();
        CrewFlip.Stop(id);
        EmoteArt.Stop(id);
        var cos = p.cosmetics;
        var body = cos.currentBodySprite != null ? cos.currentBodySprite.BodySprite : null;
        if (!body || !body.sprite) return;
        var root = p.transform.position;
        var foot = p.GetTruePosition();
        // まだ船の中の場所に着いていない人 (位置の届くのが遅れた端末) は、着いた所に置く
        float px = foot.x, py = foot.y;
        if (DropshipLift.Berth(id, out _, out var seat) && FxMath.Abs(seat.x - px) + FxMath.Abs(seat.y - py) > 0.25f) { px = seat.x; py = seat.y; }
        bool left = body.flipX;
        var d = new Doll
        {
            X = (px - ox) / sx, Y = (py - oy) / sy, Foot = (root.y - foot.y) / sy, Idle = body.sprite, Left = left ^ sx < 0f, Loose = posed,
            K = FxMath.Abs(body.transform.lossyScale.y) / sy, Lag = 0.05f * (id * 7 % 8), Kind = id % 3,
        };
        d.Go = FxRoot.New("MrpDropshipRider", 0, _ship);
        d.T = d.Go.transform;
        int color = cos.ColorId;
        Add(d, body, 0, root, left, color);
        var skin = cos.skin ? cos.skin.layer : null;
        foreach (var sr in cos.GetComponentsInChildren<SpriteRenderer>(false))
            if (sr && sr != body) Add(d, sr, (byte)(skin && sr == skin ? 2 : 1), root, left, color);
        foreach (var (sr, head, _) in Menu.MrpBodySkin.Worn(cos)) Add(d, sr, (byte)(head ? 1 : 2), root, left, color);
        if (_wild) d.Free = DropshipLift.Slack(id);
        Dolls.Add(d);
    }

    // 右を向いた形で持つ (向きは親の倍率で返す)
    private static void Add(Doll d, SpriteRenderer src, byte kind, Vector3 root, bool left, int color)
    {
        if (!src || !src.enabled || !src.sprite || !src.gameObject.activeInHierarchy) return;
        var go = FxRoot.New("Part", 0, d.T);
        var t = go.transform;
        var sp = src.transform.position;
        var ss = src.transform.lossyScale;
        float m = left ? -1f : 1f;
        var part = new Part { T = t, Kind = kind, X = (sp.x - root.x) * m / _su, Y = (sp.y - root.y) / _su, Z = FxMath.Clamp((sp.z - root.z) * 0.02f, -0.0004f, 0.0004f) };
        t.localScale = FxMath.V3(FxMath.Abs(ss.x) / _su, ss.y / _su, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        part.Sr = sr;
        sr.sprite = src.sprite;
        sr.flipX = src.flipX != left;
        sr.flipY = src.flipY;
        sr.sortingOrder = src.sortingOrder;
        sr.color = src.color;
        var mat = src.sharedMaterial;
        sr.sharedMaterial = mat;
        if (color >= 0 && color < Palette.PlayerColors.Length) PlayerMaterial.SetColors(color, sr);
        var made = sr.sharedMaterial;
        if (made && made != mat) Trash.Add(made);
        d.Parts.Add(part);
    }

    // 絵 = 連番の名前と、その中の番号
    private const int Stand = -1, Lean = 2, Bow = 3, Huddle = 4, Low = 100 + 11, Reel = 200 + 1, Fall = 200 + 2;
    private static string ClipOf(int pose) => pose >= 200 ? "drown" : pose >= 100 ? "chicken" : "clasp";

    // 本編の絵を探しておく (飛び立つ瞬間に探すと止まる)
    internal static void Warm()
    {
        foreach (string n in new[] { "clasp", "chicken", "drown" }) CrewFlip.Art(n, 0, out _, out _, out _, out _, out _, out _);
    }

    // t = 飛び立ちの演出の頭からの秒・jolt = 船が跳ねた高さ
    internal static void Tick(float t, float jolt)
    {
        if (Dolls.Count == 0) return;
        if (t >= _shut) { Drop(); return; } // 背の高い帽子が扉の上からはみ出したまま飛ばない
        foreach (var d in Dolls)
        {
            if (!d.T) continue;
            float slide = 0f, hop = 0f;
            bool left = d.Left;
            int pose = Stand;
            if (_wild) pose = React(d, t, jolt, out slide, out hop, out left);
            // 扉が動き出すと、そちらを見回す
            else if (t > 0.35f + d.Lag * 1.5f && d.Kind != 0) left = d.X > 0f;
            if (d.Loose && pose == Stand) pose = 0;
            float x = d.X - _dx * slide, y = d.Y - _dy * slide;
            d.T.localPosition = FxMath.V3(x, y + d.Foot + hop, _depth(y) - 0.0001f * (d.X + 5f) * 0.1f);
            d.T.localScale = FxMath.V3(left ? -1f : 1f, 1f, 1f);
            if (pose != d.Pose) Set(d, pose);
        }
    }

    private static float Out(float k) { k = 1f - FxMath.Clamp01(k); return 1f - k * k * k; }

    // ファングル: 幹が船尾から来て、巻き、二度引き戻す。体は船の動きに遅れるので、引かれるたびに船首の側へ滑る
    private static int React(Doll d, float t, float jolt, out float slide, out float hop, out bool left)
    {
        const float yank1 = DropshipLift.Yank1, yank2 = DropshipLift.Yank2;
        float lag = d.Lag, see = 0.3f + lag * 0.6f, jump = 0.8f + lag, a = t - yank1 - lag * 0.25f, b = t - yank2 - lag * 0.25f;
        float free = d.Free, back = free * 0.35f;
        // 飛びのいた所から、噴射で船が進む間に船尾の側へずり戻り、引かれると船首の側へ投げ出される
        slide = back * Out((t - jump) / 0.3f) * (1f - Out((t - 4.3f - lag) / 0.9f)) + free * Out(a / 0.45f) * (1f - Out((a - 0.6f) / 0.7f)) + free * Out(b / 0.45f);
        hop = 0.10f * Hump((t - jump) / 0.28f) + 0.5f * jolt + 0.30f * Hump(a / 0.42f) + 0.22f * Hump(b / 0.4f);
        left = t < see && d.Left; // 気付いたら船尾を向く
        int shake = (int)(t * 12f + d.Kind) & 1;
        if (b >= 0f) return b < 0.09f ? Reel : b < 0.42f && d.Kind != 0 ? Fall : b < 1.0f + lag ? Low + shake : Huddle + 2 + shake;
        if (a >= 0f) return a < 0.09f ? Reel : a < 0.44f ? Fall + (a < 0.26f ? 0 : 1) : a < 0.95f + lag ? Low + shake : Huddle + shake;
        if (t < jump) return Stand;
        float s = t - jump;
        if (s < 0.3f) return Reel;
        if (d.Kind == 1)
        {
            // 逃げ道を探して見回し、船が締め上げられた所でしゃがみ込む
            if (t < 2.7f + lag) { left = s > 0.7f && s < 1.3f; return s < 0.4f ? Lean : 0; }
            s = t - 2.7f - lag + 0.3f;
        }
        if (s < 0.38f) return Lean;
        if (s < 0.46f) return Bow;
        if (d.Kind == 2 && s < 1.1f) return Low + shake;
        return Huddle + 2 * ((int)(t * 1.3f + d.Lag * 9f) & 1) + shake;
    }

    private static float Hump(float k) => k <= 0f || k >= 1f ? 0f : 4f * k * (1f - k);

    private static void Set(Doll d, int pose)
    {
        d.Pose = pose;
        Sprite sp = null;
        float ox = 0f, oy = 0f, ax = 0f, ay = 0f;
        bool mirror = false;
        // 本編の絵が見つからない時は立ち姿のまま動かす
        bool drawn = pose >= 0 && CrewFlip.Art(ClipOf(pose), pose % 100, out sp, out ox, out oy, out ax, out ay, out mirror);
        bool headless = drawn && float.IsNaN(ax);
        for (int i = 0; i < d.Parts.Count; i++)
        {
            var q = d.Parts[i];
            float x = q.X, y = q.Y;
            if (q.Kind == 0)
            {
                q.Sr.sprite = drawn ? sp : d.Idle;
                q.Sr.flipX = mirror;
                x += ox * d.K; y += oy * d.K;
            }
            else
            {
                bool on = q.Kind == 1 ? !headless : !drawn; // 服は立ち姿の形なので、姿勢を変えている間は隠す
                if (q.Sr.enabled != on) q.Sr.enabled = on;
                if (q.Kind == 1 && drawn && !headless) { x += ax * d.K; y += ay * d.K; }
            }
            q.T.localPosition = FxMath.V3(x, y, q.Z);
        }
    }

    internal static void Drop()
    {
        foreach (var d in Dolls) if (d.Go) Object.Destroy(d.Go);
        Dolls.Clear();
        foreach (var o in Trash) if (o) Object.Destroy(o);
        Trash.Clear();
        _ship = null;
        _depth = null;
    }

    internal static string Stat()
    {
        var sb = new System.Text.StringBuilder($"seats={Seats.Count} riders={Dolls.Count}");
        foreach (var d in Dolls) sb.Append($" ({d.X:0.0},{d.Y:0.0} pose={d.Pose} free={d.Free:0.0} parts={d.Parts.Count})");
        return sb.ToString();
    }
}
