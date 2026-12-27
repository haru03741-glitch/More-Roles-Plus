using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// マップの外の空間 (葬儀の会場) に立てる仕掛け壁。空間は地形の地図の外にあり、開いている間しか無いので、
// 地形の出来事の列には載せずに、立てた知らせだけを全員へ配る。絵・当たり判定・視界の影は船の仕掛け壁と同じ物 (TrickWall)。
// 崩れるのは Life 秒が過ぎた時 (各自が受け取った時から数える)・攻撃で壊れた時 (ホストが決めて配る)・空間が閉じ始めた時。
// 儀式の間しか無い空間なので、船の壁より早く崩れる
internal static class AnnexWalls
{
    internal const float Life = 6f;
    private const float MouthClear = 0.8f;    // 幕の口の前はこれだけ空ける (くぐった人を壁に埋めない)
    private const float RiteClear = 1.6f;     // 儀式をしている人のまわりはこれだけ空ける (引き剥がす人が立てる幅)
    private const float AisleHalf = 0.8f;     // 儀式をしている人から手前の幕までの通り道の半分の幅 (壁の輪で囲んで、誰も引き剥がせなくなるのを防ぐ)
    private const int Max = 40;
    private static readonly BodyKind Kind = new("AnnexWall", BodyMaterial.Metal, BodySize.Large, 9f);

    private sealed class Wall
    {
        public ushort Id;
        public TrickWall.Loose Art;
        public float Until, Dx, Dy, Len;
        public readonly List<Body> Bodies = new(); // 斬られる・撃たれる所 (長い壁は端まで並べる)
    }

    private static readonly List<Wall> Live = new();
    private static ushort _next;
    private static int _gen = -1;

    // ---- 置ける所 ----

    // その点に壁や台を立ててよい床か (空間が開いていて、幕の口の前でも、儀式をしている人のそばでもない)
    internal static bool Buildable(float x, float y)
    {
        var v = Annex.Current;
        if (v == null || !Annex.Open || !v.Builds) return false;
        int room = Annex.RoomAt(v, x, y);
        if (room < 0) return false;
        if (!OnFloor(v, room, x, y)) return false;
        for (int i = 0; i < v.Mouths.Length; i++)
        {
            var m = Annex.Mouth(v, room, i);
            if (m.Half <= 0f) continue;
            Annex.LineOf(m, x, y, out float along, out float depth);
            if (FxMath.Abs(along) < m.Half + 0.2f && FxMath.Abs(depth) < MouthClear) return false;
        }
        return !Impostor.Abyss.RiteNear(x, y, RiteClear, AisleHalf);
    }

    // 立った物に押し出された人の出る先 (空間の中の床で、壁・台・物に体が掛からない所)。at から近い順に max まで
    internal static bool TryStand(Vector2 at, float max, out Vector2 spot)
    {
        spot = at;
        var v = Annex.Current;
        if (v == null || !Annex.Open) return false;
        for (float r = 0f; r <= max + 1e-4f; r += 0.15f)
        {
            int n = r == 0f ? 1 : 16;
            for (int i = 0; i < n; i++)
            {
                float a = i * (FxMath.PI * 2f / n);
                var q = FxMath.V2(at.x + FxMath.Cos(a) * r, at.y + FxMath.Sin(a) * r);
                int room = Annex.RoomAt(v, q.x, q.y);
                if (room >= 0 && OnFloor(v, room, q.x, q.y) && StandSpot.Roomy(q, StandSpot.Body)) { spot = q; return true; }
            }
        }
        return false;
    }

    // 立てる物のための床の中か (口の前や人のそばは見ない)
    internal static bool OnFloor(Annex.Venue v, int room, float x, float y)
    {
        if (v.BuildAt != null) return v.BuildAt(x, y);
        Rect(v, room, out float l, out float b, out float r, out float t);
        return x > l && x < r && y > b && y < t;
    }

    // 立っている壁の足元の中か (設計図に壁を映す)
    internal static bool InWall(float x, float y)
    {
        foreach (var w in Live)
        {
            float dx = x - w.Art.X, dy = y - w.Art.Y;
            if (FxMath.Abs(dx * w.Dx + dy * w.Dy) <= w.Len * 0.5f && FxMath.Abs(dy * w.Dx - dx * w.Dy) <= TrickWall.Thickness * 0.5f) return true;
        }
        return false;
    }

    // 部屋の床の四角
    internal static void Rect(Annex.Venue v, int room, out float l, out float b, out float r, out float t)
    {
        if (v.BuildRect != null) { var q = v.BuildRect(); l = q.x; b = q.y; r = q.z; t = q.w; return; }
        b = Annex.Mouth(v, room, 0).Y;
        l = Annex.Mouth(v, room, 1).X;
        t = Annex.Mouth(v, room, 2).Y;
        r = Annex.Mouth(v, room, 3).X;
    }

    // ---- 立てる ----

    private static readonly RemoteCall<(byte Owner, float X, float Y, float Dx, float Dy, float Len)> AskCall = new("AnnexWall.Ask", Route.ToHost,
        (w, m) => { w.Write(m.Owner); w.Write(m.X); w.Write(m.Y); w.Write(m.Dx); w.Write(m.Dy); w.Write(m.Len); },
        r => (r.ReadByte(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
        (s, m) => HostAsk(s, m.Owner, FxMath.V2(m.X, m.Y), FxMath.V2(m.Dx, m.Dy), m.Len), perSecond: 12);
    private static readonly RemoteCall<(ushort Id, byte Owner, byte Actor, float X, float Y, float Dx, float Dy, float Len)> BuildCall = new("AnnexWall.Build", Route.HostToAll,
        (w, m) => { w.Write(m.Id); w.Write(m.Owner); w.Write(m.Actor); w.Write(m.X); w.Write(m.Y); w.Write(m.Dx); w.Write(m.Dy); w.Write(m.Len); },
        r => (r.ReadUInt16(), r.ReadByte(), r.ReadByte(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => OnBuild(m.Id, m.Owner, m.Actor, FxMath.V2(m.X, m.Y), FxMath.V2(m.Dx, m.Dy), m.Len));

    // 自分の端末: 線の 1 区間を立てる依頼。手元で置けないと分かれば理由を返す (依頼は出さない)
    internal static string Ask(byte owner, Vector2 at, Vector2 dir, float len)
    {
        if (!TrickWall.TryResolve(new DamageEvent(DamageKind.Wall, at, dir, len, 1f, 0), out _, out string why)) return why;
        AskCall.Send((owner, at.x, at.y, dir.x, dir.y, len));
        return null;
    }

    private static void HostAsk(PlayerControl sender, byte owner, Vector2 at, Vector2 dir, float len)
    {
        if (!PortKit.Alive(sender) || MeetingHud.Instance || Live.Count >= Max) return;
        if (!float.IsFinite(at.x + at.y + dir.x + dir.y + len) || !Annex.Covers(at.x, at.y)) return;
        // 壁の許可は構築士と、台を借りている人だけが持つ (船の壁と同じ)。同じ空間の中にいる人だけ
        if (!TerrainPermits.Of(sender.PlayerId).WallPush) return;
        Vector2 me = sender.GetTruePosition();
        if (!sender.isDummy && !Annex.Covers(me.x, me.y)) return;
        if (!TrickWall.TryResolve(new DamageEvent(DamageKind.Wall, at, dir, len, 1f, 0), out var r, out string why))
        {
            Plugin.Logger.LogInfo($"[AnnexWalls] refused {why}");
            return;
        }
        ushort id = ++_next;
        BuildCall.Send((id, owner, sender.PlayerId, r.Position.x, r.Position.y, r.Direction.x, r.Direction.y, r.Size));
        OnBuild(id, owner, sender.PlayerId, r.Position, r.Direction, r.Size);
    }

    private static void OnBuild(ushort id, byte owner, byte actor, Vector2 at, Vector2 dir, float len)
    {
        Fresh();
        if (id > _next) _next = id; // ホストが替わっても、新しいホストの番号が前の壁と重ならない
        if (!Annex.Open || !Annex.Covers(at.x, at.y)) return;
        if (!Stand(id, at, dir, len, Time.time + Life, false)) return;
        // 立つ前へ時が戻ると、崩れずに消える
        Rewind.Undo(_ => { int i = Live.FindIndex(w => w.Id == id); if (i >= 0) Vanish(i); });
        Impostor.Architect.OnAnnexWall(owner, actor, at, len);
    }

    // back = 時戻しで戻す壁 (せり上がらず、音も土ぼこりも出さない)
    private static bool Stand(ushort id, Vector2 at, Vector2 dir, float len, float until, bool back)
    {
        var art = TrickWall.PlaceLoose(at, dir, len, id, back);
        if (art == null) return false;
        var w = new Wall { Id = id, Art = art, Until = until, Dx = dir.x, Dy = dir.y, Len = len };
        int n = (int)MathF.Ceiling(MathF.Max(len, 0.1f) / 1.4f);
        for (int i = 0; i < n; i++)
        {
            float s = ((i + 0.5f) / n - 0.5f) * len;
            w.Bodies.Add(Bodies.Add(new Body
            {
                Kind = Kind, Fixed = true, X = at.x + dir.x * s, Y = at.y + dir.y * s + 0.2f, Radius = FxMath.Clamp(len * 0.5f / n, 0.35f, 0.7f),
                Judges = () => true, OnStrike = (b, r, st) => OnStrike(w, b, r, st),
            }));
        }
        Live.Add(w);
        return true;
    }

    private static void Vanish(int i)
    {
        var w = Live[i];
        Live.RemoveAt(i);
        foreach (var b in w.Bodies) Bodies.Remove(b);
        TrickWall.RemoveLoose(w.Art);
        DestroyAll(w.Art.Owned);
        Impostor.Architect.PlanDirty();
    }

    // ---- 崩れる ----

    private static bool OnStrike(Wall w, Body b, StrikeResult r, Strike s)
    {
        if (r is not (StrikeResult.Break or StrikeResult.Cut)) { if (s.Element != StrikeElement.Heat) Bodies.Spark(b.X, b.Y, s); return true; }
        if (!Bodies.Reports(s)) return true;
        if (AmongUsClient.Instance.AmHost) HostBreak(w.Id, s.X, s.Y);
        else SmashCall.Send((w.Id, (byte)s.Element));
        return true;
    }

    private static readonly RemoteCall<(ushort Id, byte Element)> SmashCall = new("AnnexWall.Smash", Route.ToHost,
        (w, m) => { w.Write(m.Id); w.Write(m.Element); }, r => (r.ReadUInt16(), r.ReadByte()), (s, m) =>
        {
            if (!PortKit.Alive(s) || !Bodies.ClientReport((StrikeElement)m.Element) || !Bodies.MayReport(s)) return;
            var p = s.GetTruePosition();
            if (Annex.Covers(p.x, p.y)) HostBreak(m.Id, p.x, p.y);
        }, perSecond: 6);
    private static readonly RemoteCall<(ushort Id, float X, float Y)> BreakCall = new("AnnexWall.Break", Route.HostToAll,
        (w, m) => { w.Write(m.Id); w.Write(m.X); w.Write(m.Y); }, r => (r.ReadUInt16(), r.ReadSingle(), r.ReadSingle()), (_, m) => OnBreak(m.Id, m.X, m.Y));

    private static void HostBreak(ushort id, float fx, float fy)
    {
        BreakCall.Send((id, fx, fy));
        OnBreak(id, fx, fy);
    }

    private static void OnBreak(ushort id, float fx, float fy)
    {
        for (int i = Live.Count - 1; i >= 0; i--)
            if (Live[i].Id == id) { Drop(i, fx, fy); return; }
    }

    // (fx, fy) = 壊した力の来た所
    private static void Drop(int i, float fx, float fy)
    {
        var w = Live[i];
        Live.RemoveAt(i);
        foreach (var b in w.Bodies) Bodies.Remove(b);
        var at = FxMath.V2(w.Art.X, w.Art.Y);
        TrickWall.BreakLoose(w.Art, fx, fy, w.Id);
        // 崩れる前へ時が戻ると、残りの時間のまま立ち直る (欠片の絵は逆再生が逆へ流し、戻し終わりに片付ける)
        Rewind.Undo(shift =>
        {
            for (int k = Chips.Count - 1; k >= 0; k--)
                if (Chips[k].Wall == w.Id) { var c = Chips[k]; Chips.RemoveAt(k); if (c.Go) UnityEngine.Object.Destroy(c.Go); Gone(c); }
            if (Annex.Open && Annex.Covers(at.x, at.y) && !Live.Exists(o => o.Id == w.Id)) Stand(w.Id, at, FxMath.V2(w.Dx, w.Dy), w.Len, w.Until + shift / 1000f, true);
            Impostor.Architect.PlanDirty();
        });
        Impostor.Architect.PlanDirty();
    }

    // FixedUpdate (Annex.Tick から・空間が無い時も)
    internal static void Tick()
    {
        if (RewindPlayback.Active) return; // 逆再生の間は、壁の残り時間も欠片も進めない
        if (Chips.Count > 0) TickChips(Time.fixedDeltaTime);
        if (Live.Count == 0) return;
        if (Fresh()) return;
        bool shut = !Annex.Open;
        float now = Time.time;
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var w = Live[i];
            if (!shut && now < w.Until) continue;
            Drop(i, w.Art.X, w.Art.Y - 1f);
        }
    }

    // 船が替わった: 前の試合の分は場面ごと消えている
    private static bool Fresh()
    {
        if (_gen == GameClock.ShipGen) return false;
        _gen = GameClock.ShipGen;
        foreach (var w in Live) DestroyAll(w.Art.Owned);
        Live.Clear();
        foreach (var c in Chips) { if (c.Go) UnityEngine.Object.Destroy(c.Go); Gone(c); }
        Chips.Clear();
        _next = 0;
        return true;
    }

    // ---- 破片: 跳ねて落ち、少し横たわってから、床に呑まれるように沈んで消える。
    // 船の瓦礫 (床へ焼いて残す) は使わない: 会場が溶けて消える時に、破片だけが残ってしまう ----

    private const float Lie = 0.9f, Sink = 1.3f, Gravity = 7f;
    private const int ChipMax = 160;

    private sealed class Chip
    {
        public GameObject Go;
        public Transform Tr;
        public SpriteRenderer Sr;
        public float X, Y, H, Vx, Vy, Vh, Rot, VRot, T, Wait;
        public bool Down;
        public Batch From;
        public int Wall; // 崩れた壁の番号 (0 = 台の欠片)
    }
    private static readonly List<Chip> Chips = new();

    // 一緒に散った欠片が使う絵。最後の 1 つが消えたら絵も捨てる
    private sealed class Batch
    {
        public int Left;
        public List<UnityEngine.Object> Owned;
    }

    private static void Gone(Chip c)
    {
        if (c.From != null && --c.From.Left == 0) DestroyAll(c.From.Owned);
    }

    private static void DestroyAll(List<UnityEngine.Object> owned)
    {
        if (owned == null) return;
        foreach (var o in owned) if (o) UnityEngine.Object.Destroy(o);
        owned.Clear();
    }

    // parts = 欠片の絵・元の真ん中 (世界)・床の高さ。(dx, dy) = 飛ぶ向き・owned = 欠片が消えたら捨てる絵
    internal static void Scatter(List<(Sprite Sp, Vector2 At, float FloorY)> parts, float dx, float dy, List<UnityEngine.Object> owned = null, int wall = 0)
    {
        Fresh(); // 壁が立つ前に台の欠片だけが舞うこともある
        var ship = ShipStatus.Instance;
        if (!ship) { DestroyAll(owned); return; }
        var batch = owned != null ? new Batch { Owned = owned } : null;
        foreach (var (sp, at, floorY) in parts)
        {
            if (Chips.Count >= ChipMax) break;
            var go = FxRoot.New("MrpAnnexChip", 0, FxRoot.Straight());
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sp;
            float side = FxMath.Range(-0.8f, 0.8f), speed = FxMath.Range(0.5f, 1.5f);
            var c = new Chip
            {
                Go = go, Tr = go.transform, Sr = sr, X = at.x, Y = floorY, H = FxMath.Max(0f, at.y - floorY),
                Vx = dx * speed - dy * side, Vy = (dy * speed + dx * side) * 0.6f, Vh = FxMath.Range(0.2f, 1.4f), VRot = FxMath.Range(-260f, 260f), Wait = FxMath.Range(0f, 0.5f), From = batch, Wall = wall,
            };
            if (batch != null) batch.Left++;
            Place(c);
            Chips.Add(c);
        }
        if (batch is { Left: 0 }) DestroyAll(owned);
    }

    private static void Place(Chip c)
    {
        c.Tr.position = FxMath.V3(c.X, c.Y + c.H, (c.Y + 0.05f) / 1000f);
        c.Tr.localRotation = FxMath.RotZ(c.Rot);
    }

    private static void TickChips(float dt)
    {
        bool shut = !Annex.Open;
        for (int i = Chips.Count - 1; i >= 0; i--)
        {
            var c = Chips[i];
            if (!c.Go) { Chips.RemoveAt(i); Gone(c); continue; }
            if (!c.Down)
            {
                c.Vh -= Gravity * dt;
                c.H += c.Vh * dt;
                c.X += c.Vx * dt; c.Y += c.Vy * dt; c.Rot += c.VRot * dt;
                if (c.H <= 0f)
                {
                    c.H = 0f;
                    if (c.Vh < -1.2f) { c.Vh *= -0.25f; c.Vx *= 0.4f; c.Vy *= 0.4f; c.VRot *= 0.4f; }
                    else c.Down = true;
                }
                Place(c);
                if (!shut) continue;
            }
            // 閉じている間は待たずに薄れる
            c.T += shut ? dt * 4f : dt;
            float k = (c.T - Lie - c.Wait) / Sink;
            if (shut) k = FxMath.Max(k, 0f) + dt * 3f;
            if (k <= 0f) continue;
            if (k >= 1f) { UnityEngine.Object.Destroy(c.Go); Chips.RemoveAt(i); Gone(c); continue; }
            c.Sr.color = FxMath.Rgba(1f - 0.75f * k, 1f - 0.85f * k, 1f - 0.85f * k, 1f - k * k);
            c.Tr.localScale = FxMath.V3(1f, 1f - 0.7f * k, 1f);
        }
    }

    internal static string Stat() => $"annexwalls={Live.Count} next={_next} chips={Chips.Count}";
}
