using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 根に呑まれてうずくまった人を、ほかの人が体ごと両手で掴んで殻から引きずり出す姿 (何人で引いてもよい)。
// 引く人 = 踵を突いて反り返り、力む → 緩んで足を踏み替える、を繰り返す (CrewFlip の rootpull)。
// 引かれる人 = 背中の側から引かれて膝が浮き、進みにつれて反り返りながら殻の外へ出てくる (rootpeeled)。殻 (Overgrowth) はその場に残る。
// 手は引かれる人の体の上に置くので、体がどれだけ出てきても掴んだ所から離れない。体と殻の間には根が伸びて 1 本ずつ切れる (TautRoots)。
// 椅子に座っている人を引く時は Rig.Seat (座ったまま踏ん張る → 尻が浮く → 椅子から床へ落ち、反り返って踵を引きずる・seatpulled)。
// 使い手は掴んでいる人と進み (0〜1) を渡すだけ。見た目だけをずらし、人の本当の位置は動かさない。役職から切り離した部品
internal static class PullFree
{
    internal const string PullClip = "rootpull";

    private const float Ppu = 100f;
    private const float Beat = 0.95f;         // 力んで緩むまでの 1 回の長さ (引き続けている時)
    private const float TurnAt = 0.2f;        // 掴んでから、体を引く向きへねじ向けるまで
    private const float ReachFor = 0.16f;     // 手を伸ばして踏み込む絵の長さ
    private const float BackFor = 0.28f;      // 手を離された体が、根に引き戻されて元の姿に戻るまで
    private const float TossFor = 0.5f;       // 剥がれた勢いで後ろへ放る絵の長さ
    private const float StepFor = 0.13f;      // 足を踏み替える速さ
    private const float MaxShift = 2.6f;      // 本当の位置からずらして見せる上限 (これより遠い人は引く側に入れない)

    // 引かれる人の姿の組。絵ごとの値は絵の px・引かれる人の原点から・x は引く人から見て奥が +・y は下が +
    internal sealed class Rig
    {
        public string Clip;                   // 引かれる人の連番
        public bool Roots;                    // 根の殻から引き出す (殻と根を出す)。無ければ立っている人を引く
        public float[] FistX, FistY, OverX, OverY;
        public float[] FrontX, FrontY;        // 体の前の面 (根が付いている所) の真ん中と、そこに沿う向き
        public float[] Steps;                 // 次の絵へ移る進み
        public float Slide;                   // 進みきった時に体が引き出されている距離 (px)
        public float DropFrom, DropTo;        // 椅子の高さから床へ落ちる進み (椅子の無い引き方では 0)
        public string[] Strain;               // 力むたびの音 (順に鳴らす)
        public float StrainVol, PitchLo, PitchHi;

        internal static readonly Rig Shell = new()
        {
            Clip = "rootpeeled", Roots = true, Slide = 50f,
            FistX = new[] { -36f, -38f, -42f, -46f, -66f, -76f, -88f, -98f },
            FistY = new[] { 24f, 22f, 15f, 10f, 8f, 14f, 20f, 26f },
            OverX = new[] { -4f, -8f, -14f, -22f, -79f, -95f, -115f, -135f },
            OverY = new[] { -8f, -12f, -20f, -27f, -44f, -39f, -32f, -22f },
            FrontX = new[] { 52f, 48f, 42f, 34f, 34f, 32f, 28f, 22f },
            FrontY = new[] { 40f, 38f, 34f, 30f, 34f, 38f, 42f, 46f },
            Steps = new[] { 0.04f, 0.13f, 0.25f, 0.38f, 0.53f, 0.69f, 0.85f },
            Strain = new[] { "funeral_cloth" }, StrainVol = 0.3f, PitchLo = 0.72f, PitchHi = 0.85f,
        };

        internal static readonly Rig Seat = new()
        {
            Clip = "seatpulled", Slide = 78f, DropFrom = 0.34f, DropTo = 0.52f,
            FistX = new[] { -62f, -66f, -74f, -84f, -78f, -86f, -98f, -112f },
            FistY = new[] { 12f, 14f, 20f, 28f, 0f, 2f, 6f, 12f },
            OverX = new[] { -34f, -44f, -62f, -74f, -76f, -93f, -110f, -132f },
            OverY = new[] { -46f, -44f, -36f, -24f, -62f, -56f, -48f, -40f },
            Steps = new[] { 0.03f, 0.12f, 0.26f, 0.43f, 0.56f, 0.7f, 0.85f },
            Strain = new[] { "seat_strain_1", "seat_strain_2" }, StrainVol = 0.55f, PitchLo = 0.94f, PitchHi = 1.06f,
        };
    }

    // 引く人の絵ごとの、掴んだ所から体の原点までの間 (px)
    private static readonly float[] Reach = { -96f, -90f, -92f, -94f, -96f, -97f, -99f, -100f, -104f };

    // 引く人の絵ごとの頭の横のずれ (反るほど後ろへ・px) と、後ろに連なる人がその背中を掴む所
    private static readonly float[] HeadX = { 26f, -22f, -34f, -50f, -68f, -74f, -86f, -91f, -109f };
    private const float BackFistX = -44f, BackFistY = 6f, BackOverX = -44f, BackOverY = -34f;
    private const float NameLift = 0.42f;     // 札 2 行分の高さ (世界の単位)
    private const int Row = 4;                // 1 列に連なる人数

    private sealed class Grip
    {
        public PlayerControl Pc;
        public byte Id;
        public float At;                      // 掴んだ時刻
        public float Foot = float.NaN, FootTo;// 体の原点の x (足を踏み替えるまで動かない)
        public Transform Fist, OverBack, OverTop;
        public bool Failed, Shown;            // Shown = 手を出している
        public float TossSide;                // 放った時の引く向き
        public float Mul = 1f;                // 手の絵の置き場の倍率 (世界の大きさ 1 にするための手元の倍率)
        public float DrawnX = float.NaN;      // 体を今見せている原点の x (後ろに連なる人が掴む)
        public int Frame;
        public float ShiftY;                  // 縦にずらして見せている分
        public float LetGo = -1f;             // 0 以上 = 放った時刻 (手を振り抜いて消える)
        public float Fx, Fy, Ox, Oy;          // 放った時の手の位置
    }

    private sealed class Hold
    {
        public PlayerControl Pc;
        public byte Id;
        public Rig R;
        public readonly List<Grip> Grips = new();
        public float Side = 1f;               // 引く人から見た引かれる人の向き (+1 = 引く人が左)
        public bool WasLeft;                  // 掴まれる前の向き
        public float Peel, Shown, Drive, Phase, LastGain, Start, Back = -1f;
        public bool Turned, Breathed;
        public float Now;                     // 今の力み (0〜1)
        public int Strains;                   // 力んだ音を鳴らした回数
        public string RestClip;
        public int RestFrom;
        public float Z;                       // 引かれる人の奥行き
        public float Sx, Sy;                  // 体を今ずらして見せている分
        public float OffX, OffY, Up;          // 始めのずれ (椅子の上) と、今残っている高さ
    }

    // 放った後の引いた人 (引かれた人は吹っ飛びへ渡っている)
    private static readonly List<Grip> Tossers = new();

    private static readonly List<Hold> Live = new();
    private static readonly float[] Ends = new float[TautRoots.Count * 4];
    private static Sprite[] _hands;
    private static object _match;

    internal static bool Holds(byte id) => Find(id) != null;

    // 引く向き (+1 = 引く人が左にいる)。掴まれていなければ 0
    internal static float SideOf(byte id) => Find(id) is { Back: < 0f } h ? h.Side : 0f;

    private static Hold Find(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id) return Live[i];
        return null;
    }

    // 掴んでいる人 と進みを渡す。side = 引く向きを決めておく時 (+1 = 引く人が左)・offX/offY = 始めに体をずらして見せている分 (椅子の上など)。
    // hands が空になったら手を離し、体は引き戻されて restClip の姿 (restFrom のコマから・null = 本編の姿) に戻る
    internal static void Set(PlayerControl pc, Net.PlayerSet hands, float peel, string restClip, int restFrom, Rig rig = null,
        float side = 0f, float offX = 0f, float offY = 0f)
    {
        if (!pc || MeetingHud.Instance || Roles.RewindPlayback.Active) return;
        if (!ReferenceEquals(_match, Roles.RoleState.Match)) { ClearAll(); _match = Roles.RoleState.Match; }
        var h = Find(pc.PlayerId);
        if (hands.Empty)
        {
            if (h != null && h.Back < 0f) LetGo(h);
            return;
        }
        if (h == null)
        {
            h = Begin(pc, hands, restClip, restFrom, rig ?? Rig.Shell);
            if (h == null) return;
            if (side != 0f) h.Side = side;
            h.OffX = offX;
            h.OffY = offY;
        }
        if (h.Back >= 0f) { h.Back = -1f; h.Start = Time.time; }
        if (peel > h.Peel + 0.002f) h.LastGain = Time.time;
        h.Peel = FxMath.Clamp01(peel);
        for (int i = h.Grips.Count - 1; i >= 0; i--)
            if (!hands.Has(h.Grips[i].Id)) { Free(h.Grips[i], true); h.Grips.RemoveAt(i); }
        for (int i = hands.Next(0); i >= 0; i = hands.Next(i + 1))
        {
            if (Has(h, (byte)i)) continue;
            var p = Roles.PortKit.ById((byte)i);
            if (!p) continue;
            h.Grips.Add(new Grip { Pc = p, Id = (byte)i, At = Time.time });
        }
    }

    // 今の力み (0〜1・引く向き side と進み peel も)。掴まれていなければ false。引かれている本人の画面を揺らす時に読む
    internal static bool Effort(byte id, out float e, out float side, out float peel)
    {
        e = side = peel = 0f;
        var h = Find(id);
        if (h == null || h.Back >= 0f) return false;
        e = h.Now;
        side = h.Side;
        peel = h.Shown;
        return true;
    }

    // 自分の端末の連打を、進みが届く前に力みへ映す
    internal static void Kick(byte id)
    {
        var h = Find(id);
        if (h != null) h.LastGain = Time.time;
    }

    private static bool Has(Hold h, byte id)
    {
        for (int i = 0; i < h.Grips.Count; i++) if (h.Grips[i].Id == id) return true;
        return false;
    }

    private static Hold Begin(PlayerControl pc, Net.PlayerSet hands, string restClip, int restFrom, Rig rig)
    {
        // うずくまった姿でいる時だけ始める (まだ姿勢を取っていない時は次の回に)
        if (CrewFlip.ClipOf(pc.PlayerId) != restClip) return null;
        var first = Roles.PortKit.ById((byte)hands.Next(0));
        if (!first) return null;
        var h = new Hold { Pc = pc, Id = pc.PlayerId, R = rig, Start = Time.time, LastGain = Time.time, RestClip = restClip, RestFrom = restFrom };
        h.Side = first.transform.position.x <= pc.transform.position.x ? 1f : -1f;
        h.WasLeft = pc.cosmetics && pc.cosmetics.FlipX;
        Pin(h, true);
        if (!CrewFlip.Play(pc, rig.Clip)) { Pin(h, false); return null; }
        CrewFlip.Pose(h.Id, 0);
        Live.Add(h);
        return h;
    }

    // 殻をその場に止める (殻の無い引き方では何もしない)
    private static void Pin(Hold h, bool on)
    {
        if (h.R.Roots) Overgrowth.Pin(h.Id, on, on ? h.Sx : 0f, on ? h.Sy : 0f);
    }

    private static void Tug(Hold h, float k)
    {
        if (h.R.Roots) Overgrowth.Tug(h.Id, k);
    }

    private static void LetGo(Hold h)
    {
        foreach (var g in h.Grips) Free(g, true);
        h.Grips.Clear();
        h.Back = Time.time;
    }

    private static void Free(Grip g, bool stand)
    {
        Scrap(g.Fist);
        Scrap(g.OverBack);
        Scrap(g.OverTop);
        g.Fist = g.OverBack = g.OverTop = null;
        g.DrawnX = float.NaN;                  // 後ろに連なる人が、いなくなった背中を掴み続けないように
        if (stand && CrewFlip.ClipOf(g.Id) == PullClip) CrewFlip.Stop(g.Id);
    }

    private static void Scrap(Transform t)
    {
        if (!t) return;
        // 色を書いた時に複製された材質は描画物を消しても残るので一緒に消す
        var sr = t.GetComponent<SpriteRenderer>();
        var m = sr ? sr.sharedMaterial : null;
        if (m && m != FxHands.PlayerMat()) UnityEngine.Object.Destroy(m);
        UnityEngine.Object.Destroy(t.gameObject);
    }

    // すぐやめて全部を元へ戻す (姿勢の続きは使い手が決める)
    internal static void Drop(byte id)
    {
        var h = Find(id);
        if (h == null) return;
        Live.Remove(h);
        foreach (var g in h.Grips) Free(g, true);
        if (h.R.Roots) TautRoots.Drop(id);
        if (CrewFlip.ClipOf(id) == h.R.Clip) CrewFlip.Stop(id);
        // 引く向きへねじ向けていた体を、掴まれる前の向きへ戻す
        if (h.Turned && h.Pc && h.Pc.cosmetics)
        {
            h.Pc.cosmetics.SetFlipX(h.WasLeft);
            var body = h.Pc.cosmetics.currentBodySprite != null ? h.Pc.cosmetics.currentBodySprite.BodySprite : null;
            if (body) body.flipX = h.WasLeft;
        }
        Pin(h, false);
    }

    // 剥がれた: 根が全部切れ、引いていた人はその勢いのまま後ろへ放る。返り値 = 体が飛ぶ横の向き (掴まれていなければ 0)。
    // 引かれていた体の姿勢はここで終えるので、使い手は続けて体を飛ばす (sx/sy = 体をずらして見せていた分)
    internal static float Tear(byte id, out float sx, out float sy)
    {
        sx = sy = 0f;
        var h = Find(id);
        if (h == null) return 0f;
        Live.Remove(h);
        sx = h.Sx;
        sy = h.Sy;
        if (h.R.Roots) TautRoots.SnapAll(id);
        foreach (var g in h.Grips)
        {
            if (!g.Fist || CrewFlip.ClipOf(g.Id) != PullClip) { Free(g, true); continue; }
            g.LetGo = Time.time;
            g.TossSide = h.Side;
            Vector3 f = g.Fist.position, o = g.OverTop.position;
            g.Fx = f.x;
            g.Fy = f.y;
            g.Ox = o.x;
            g.Oy = o.y;
            // 手は体の向こうへ回っていた分も手前へ出す
            if (g.OverBack) g.OverBack.position = FxMath.V3(o.x, o.y, o.z + 0.0001f);
            Tossers.Add(g);
        }
        if (CrewFlip.ClipOf(id) == h.R.Clip) CrewFlip.Stop(id);
        return -h.Side;
    }

    internal static void ClearAll()
    {
        for (int i = Live.Count - 1; i >= 0; i--) Drop(Live[i].Id);
        foreach (var g in Tossers) Free(g, true);
        Tossers.Clear();
    }

    // 毎フレーム (体の絵が書かれる前)
    internal static void LateTick()
    {
        if (Live.Count == 0 && Tossers.Count == 0) return;
        if (MeetingHud.Instance || Roles.RewindPlayback.Active || !ReferenceEquals(_match, Roles.RoleState.Match)) { ClearAll(); return; }
        float now = Time.time, dt = Time.deltaTime;
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var h = Live[i];
            // ほかの演出・死・ベントなどで姿勢が終わった
            if (!h.Pc || CrewFlip.ClipOf(h.Id) != h.R.Clip || !CrewFlip.Rest(h.Id, out var rest, out float k)) { Drop(h.Id); continue; }
            Tick(h, rest, k, now, dt);
        }
        for (int i = Tossers.Count - 1; i >= 0; i--)
            if (!Toss(Tossers[i], now)) { Free(Tossers[i], true); Tossers.RemoveAt(i); }
    }

    private static void Tick(Hold h, Vector3 rest, float k, float now, float dt)
    {
        Pin(h, true); // 掴んだ後に付いた殻もその場に止める (止めてあれば何もしない)
        float px = k / Ppu;                   // 絵の 1 px が世界の何単位か
        h.Z = rest.z;
        if (h.Back >= 0f)
        {
            // 手を離された: 伸びた根に引き戻され、殻の中へ倒れ込む
            float b = (now - h.Back) / BackFor;
            if (b >= 1f) { Settle(h); return; }
            h.Shown *= 1f - FxMath.Min(1f, 14f * dt);
            Body(h, rest, px, h.Shown, 0f, now);
            return;
        }
        h.Shown += (h.Peel - h.Shown) * FxMath.Min(1f, 7f * dt);
        bool driven = now - h.LastGain < 0.6f;
        h.Drive = FxMath.MoveTowards(h.Drive, driven ? 1f : 0f, dt * 3.5f);
        // 踏ん張り直し → 力を溜めて反る → 震えながら堪える → 緩む
        h.Phase += dt / Beat * (0.45f + 0.55f * h.Drive);
        if (h.Phase >= 1f)
        {
            h.Phase -= 1f;
            h.Breathed = false;
            foreach (var g in h.Grips) g.FootTo = float.NaN;   // 次の踏ん張りの前に足を踏み替える
        }
        float p = h.Phase, e;
        if (p < 0.14f) e = 0.12f;
        else if (p < 0.5f) { float u = (p - 0.14f) / 0.36f; e = 0.12f + 0.88f * u * u * (3f - 2f * u); }
        else if (p < 0.86f) e = 1f;
        else { float u = (p - 0.86f) / 0.14f; e = 1f - 0.88f * u * u; }
        e *= 0.35f + 0.65f * h.Drive;
        h.Now = e;
        if (!h.Breathed && p > 0.3f && h.Drive > 0.5f)
        {
            h.Breathed = true;
            var rig = h.R;
            Hearing.At(rig.Strain[h.Strains++ % rig.Strain.Length], h.Pc, 6f, rig.StrainVol, pitch: FxMath.Range(rig.PitchLo, rig.PitchHi));
            Tug(h, 0.35f);
        }
        if (!h.Turned && now - h.Start >= TurnAt)
        {
            h.Turned = true;
            CrewFlip.Face(h.Id, h.Side < 0f);
            Tug(h, 0.6f);
        }
        int f = Body(h, rest, px, h.Shown, e, now);
        for (int i = 0; i < h.Grips.Count; i++) Pull(h, h.Grips[i], i, rest, px, k, f, e, now, dt);
    }

    private static float _sx, _sy;            // 引かれる人の体の今のずれ (Body が書く)

    // 引かれる人の体: 進みと力みで絵と出てきた距離を決める。返り値 = 絵の番号
    private static int Body(Hold h, Vector3 rest, float px, float peel, float e, float now)
    {
        float u = peel * 0.96f + 0.06f * e;
        var r = h.R;
        int f = 0;
        while (f < r.Steps.Length && u >= r.Steps[f]) f++;
        float quiver = e > 0.8f ? (e - 0.8f) * 5f : 0f;
        _sx = -h.Side * (r.Slide * peel + (4f + 7f * peel) * e + 0.7f * quiver * FxMath.Sin(now * 83f)) * px;
        _sy = (1.5f * e * peel + 0.5f * quiver * FxMath.Sin(now * 61f + 1f)) * px;
        if (r.DropTo > 0f)
        {
            // 椅子の上のずれは、尻が浮いて椅子を離れる所で重さに任せて床まで落ちる
            float d = FxMath.Clamp01((u - r.DropFrom) / (r.DropTo - r.DropFrom));
            h.Up = h.OffY * (1f - d * d);
            _sx += h.OffX * (1f - d);
            _sy += h.Up;
        }
        CrewFlip.Pose(h.Id, f);
        CrewFlip.Shift(h.Id, _sx, _sy, 0f);
        h.Sx = _sx;
        h.Sy = _sy;
        if (!r.Roots) return f;
        // 体の前の面と殻の間に残る根: 体が出てくるほど伸びて、進むと 1 本ずつ切れる
        for (int i = 0; i < TautRoots.Count; i++)
        {
            float s = (i - (TautRoots.Count - 1) * 0.5f) / ((TautRoots.Count - 1) * 0.5f);
            Ends[i * 4] = rest.x + h.Side * (60f + 12f * (i % 2) - 10f * s) * px;
            Ends[i * 4 + 1] = rest.y - (52f + 26f * s) * px;
            Ends[i * 4 + 2] = rest.x + _sx + h.Side * (r.FrontX[f] + 10f * s) * px;
            Ends[i * 4 + 3] = rest.y + _sy - (r.FrontY[f] + 24f * s) * px;
        }
        int cut = TautRoots.Set(h.Id, h.Pc.gameObject.layer, Ends, 0.4f + 0.6f * e, peel * 0.98f, 34f * px, h.Z - 0.0002f, h.Pc.Visible);
        if (cut > 0 && h.Pc.Visible)
        {
            Hearing.At("rite_root_tear", h.Pc, 7f, 0.4f, pitch: FxMath.Range(0.92f, 1.08f));
            Overgrowth.Tug(h.Id, 0.8f);
        }
        return f;
    }

    // 引く人: 足は踏み替えるまで床に止め、体だけを反らせる。手は引かれる人の体の上
    private static void Pull(Hold h, Grip g, int slot, Vector3 rest, float px, float k, int f, float e, float now, float dt)
    {
        if (!g.Pc || g.Pc.Data == null || g.Pc.Data.IsDead) { Free(g, false); return; }
        if (CrewFlip.ClipOf(g.Id) != PullClip)
        {
            // ほかの演出に断られた時は、その演出が終わるまで待つ
            if (!CrewFlip.Play(g.Pc, PullClip)) { g.Failed = true; Free(g, false); return; }
            g.Failed = false;
            g.Foot = float.NaN;
            CrewFlip.Face(g.Id, h.Side < 0f);
        }
        if (!CrewFlip.Rest(g.Id, out var me, out _)) { g.DrawnX = float.NaN; return; }
        float age = now - g.At;
        // 何人かで引く時は、1 人目が相手の体を、2 人目からは前の人の体を掴んで後ろへ連なる。Row 人を超えたら手前にもう 1 列
        int lane = slot / Row;
        var front = slot % Row == 0 ? null : h.Grips[slot - 1];
        if (front != null && float.IsNaN(front.DrawnX)) front = null;
        float dy = -22f * lane;
        float beatE = e * (0.5f + 0.5f * h.Shown);
        int n;
        if (age < ReachFor) n = 0;
        else if (beatE < 0.12f) n = 1;
        else if (beatE < 0.26f) n = 2;
        else if (beatE < 0.46f) n = 3;
        else if (beatE < 0.72f) n = 4 + ((int)(now * 13f + slot) & 1);
        else n = 6 + ((int)(now * 15f + slot) & 1);
        // 掴む所 (拳・肩に掛ける手。体の絵の原点から見た世界の位置)
        float bx = front != null ? front.DrawnX : rest.x + _sx, by = front != null ? rest.y : rest.y + _sy;
        float lean = front != null ? HeadX[front.Frame] : 0f;
        float fistX = front != null ? BackFistX + 0.4f * lean : h.R.FistX[f], fistY = front != null ? BackFistY : h.R.FistY[f];
        float overX = front != null ? BackOverX + 0.8f * lean : h.R.OverX[f], overY = front != null ? BackOverY : h.R.OverY[f];
        float gripX = bx + h.Side * fistX * px;
        if (float.IsNaN(g.Foot)) { g.Foot = me.x; g.FootTo = float.NaN; }
        if (float.IsNaN(g.FootTo)) g.FootTo = gripX - h.Side * 94f * px;
        // 掴む前の踏み込みと踏み替え: 足を床から離して素早く寄せる
        g.Foot += (g.FootTo - g.Foot) * FxMath.Min(1f, dt / StepFor * 2.2f);
        // 体が掴んだ所から離れすぎ・近すぎにならないよう、足が止まっている間も範囲に収める
        float gap = (g.Foot - gripX) * h.Side / px, want = Reach[n];
        if (age > 0.4f && FxMath.Abs(gap - want) > 16f) g.Foot = gripX + h.Side * (want + (gap > want ? 16f : -16f)) * px;
        float shake = beatE > 0.6f ? 0.6f * FxMath.Sin(now * 71f + slot * 2f) * px : 0f;
        float sx = g.Foot + shake - me.x, sy = rest.y + dy * px - 0.01f + 0.5f * h.Up - me.y;
        if (FxMath.Abs(sx) > MaxShift || FxMath.Abs(sy) > MaxShift) { if (CrewFlip.ClipOf(g.Id) == PullClip) CrewFlip.Shift(g.Id, 0f, 0f, 0f); Free(g, false); return; }
        // 奥行き: 後ろへ連なる人ほど手前 (前の人の背中に手が掛かって見えるように)
        // 引かれる人 → 根 → 引く人 → 手 の順を、全員の体のすぐ手前に収める (離すと、物の陰で手や体だけが浮いて見える)
        float z = h.Z - 0.0003f - slot * 0.0001f;
        CrewFlip.Pose(g.Id, n);
        // 引かれる人・1 人目・2 人目… と札の高さを互い違いにする
        CrewFlip.Shift(g.Id, sx, sy, z - me.z, slot % 2 == 0 ? NameLift : 0f);
        g.ShiftY = sy;
        g.DrawnX = g.Foot + shake;
        g.Frame = n;

        if (!g.Fist && !MakeHands(g)) return;
        // 掴む前は体の側から手を伸ばす
        float r = FxMath.Clamp01(age / ReachFor);
        r = r * r * (3f - 2f * r);
        float fx = bx + h.Side * (fistX - 26f * (1f - r)) * px, fy = by + (dy - fistY) * px;
        float ox = bx + h.Side * (overX - 34f * (1f - r)) * px, oy = by + (dy - overY) * px;
        bool shown = g.Pc.Visible && (front != null ? front.Pc && front.Pc.Visible : h.Pc.Visible);
        k *= g.Mul;
        if (shown != g.Shown)
        {
            g.Shown = shown;
            g.Fist.gameObject.SetActive(shown);
            g.OverTop.gameObject.SetActive(shown);
            g.OverBack.gameObject.SetActive(shown);
        }
        if (!shown) return;
        float hz = h.Z - 0.0009f - slot * 0.0001f;
        Put(g.Fist, fx, fy, hz, k, h.Side);
        Put(g.OverTop, ox, oy, hz + 0.00002f, k, h.Side);
        Put(g.OverBack, ox, oy, front != null ? z + 0.00015f : h.Z + 0.0003f, k, h.Side);
    }

    private static void Put(Transform t, float x, float y, float z, float k, float side)
    {
        t.position = FxMath.V3(x, y, z);
        t.localScale = FxMath.V3(side < 0f ? -k : k, k, 1f);
    }

    // 放る: 反り返ったまま手を頭の上から後ろへ振り抜き、手を離して体を起こす
    private static bool Toss(Grip g, float now)
    {
        float t = (now - g.LetGo) / TossFor;
        if (t >= 1f || !g.Pc || CrewFlip.ClipOf(g.Id) != PullClip || !CrewFlip.Rest(g.Id, out var me, out float k)) return false;
        int n = t < 0.1f ? 7 : t < 0.62f ? 8 : t < 0.8f ? 3 : 1;
        CrewFlip.Pose(g.Id, n);
        float px = k / Ppu, back = t < 0.62f ? 0f : (t - 0.62f) / 0.38f;
        // ずらして見せていた分は、起き上がりながら本当の位置へ戻す
        if (!float.IsNaN(g.Foot)) CrewFlip.Shift(g.Id, (g.Foot - me.x) * (1f - back * back), g.ShiftY * (1f - back * back), 0f);
        float a = FxMath.Clamp01(t / 0.42f);
        a = 1f - (1f - a) * (1f - a);
        float cx = g.Foot, cy = me.y + 20f * px;
        Swing(g.Fist, g.Fx, g.Fy, cx, cy, a, px, g.TossSide);
        Swing(g.OverTop, g.Ox, g.Oy, cx, cy, a, px, g.TossSide);
        Swing(g.OverBack, g.Ox, g.Oy, cx, cy, a, px, g.TossSide);
        if (t > 0.62f && g.Shown && g.Fist)
        {
            g.Shown = false;
            g.Fist.gameObject.SetActive(false);
            g.OverTop.gameObject.SetActive(false);
            g.OverBack.gameObject.SetActive(false);
        }
        return true;
    }

    // 手を、体の中心のまわりに頭の上を通して後ろまで回す
    private static void Swing(Transform t, float x0, float y0, float cx, float cy, float a, float px, float side)
    {
        if (!t) return;
        float dx = x0 - cx, dy = y0 - cy, r = FxMath.Sqrt(dx * dx + dy * dy), ang = FxMath.Atan2(dy, dx);
        ang += side * 2.3f * a;
        r += 14f * px * a;
        var p = t.position;
        t.position = FxMath.V3(cx + r * FxMath.Cos(ang), cy + r * FxMath.Sin(ang), p.z);
        t.rotation = FxMath.RotZ(side * 100f * a);
    }

    private static bool MakeHands(Grip g)
    {
        _hands ??= LoadHands();
        var mat = FxHands.PlayerMat();
        if (_hands == null || !mat || g.Pc.Data == null) return false;
        int color = g.Pc.CurrentOutfit != null ? g.Pc.CurrentOutfit.ColorId : g.Pc.Data.DefaultOutfit.ColorId;
        if (color < 0 || color >= Palette.PlayerColors.Length) color = 0;
        int layer = g.Pc.gameObject.layer;
        g.Fist = NewHand("MrpGripFist", _hands[0], mat, color, layer);
        g.OverBack = NewHand("MrpGripBack", _hands[1], mat, color, layer);
        g.OverTop = NewHand("MrpGripTop", _hands[2], mat, color, layer);
        g.Mul = g.Fist.localScale.x;
        g.Shown = true;
        return true;
    }

    // その人の色の握った拳 (物を握っている手。置く所は使い手が毎フレーム決める)
    internal static Transform NewFist(string name, PlayerControl pc)
    {
        _hands ??= LoadHands();
        var mat = FxHands.PlayerMat();
        if (_hands == null || !mat || pc.Data == null) return null;
        int color = pc.CurrentOutfit != null ? pc.CurrentOutfit.ColorId : pc.Data.DefaultOutfit.ColorId;
        if (color < 0 || color >= Palette.PlayerColors.Length) color = 0;
        return NewHand(name, _hands[0], mat, color, pc.gameObject.layer);
    }

    private static Transform NewHand(string name, Sprite sprite, Material mat, int color, int layer)
    {
        var go = Roles.FxRoot.New(name, layer, Roles.FxRoot.Straight());
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sharedMaterial = mat;
        sr.sprite = sprite;
        PlayerMaterial.SetColors(color, sr);
        return go.transform;
    }

    private static Sprite[] LoadHands()
    {
        var sheet = Roles.ButtonIcons.Load("crewhand_grip", Ppu, FxMath.V2(0.5f, 0.5f));
        if (!sheet) return null;
        var tex = sheet.texture;
        int w = tex.width / 3, hh = tex.height;
        var list = new Sprite[3];
        for (int i = 0; i < 3; i++)
        {
            list[i] = Sprite.Create(tex, new Rect(i * w, 0, w, hh), FxMath.V2(0.5f, 0.5f), Ppu, 0, SpriteMeshType.FullRect);
            list[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return list;
    }

    // 戻りきった: 掴まれる前の姿へ渡す
    private static void Settle(Hold h)
    {
        Live.Remove(h);
        if (h.R.Roots) TautRoots.Drop(h.Id);
        CrewFlip.Stop(h.Id);
        Pin(h, false);
        if (h.Pc && h.RestClip != null && CrewFlip.Play(h.Pc, h.RestClip, from: h.RestFrom)) CrewFlip.Face(h.Id, h.WasLeft);
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var h in Live)
        {
            sb.Append($"[{h.Id} side={h.Side} peel={h.Shown:F2}/{h.Peel:F2} drive={h.Drive:F2} clip={CrewFlip.ClipOf(h.Id)}");
            foreach (var g in h.Grips) sb.Append($" {g.Id}:{CrewFlip.ClipOf(g.Id) ?? "-"}{(g.Failed ? "!" : "")}{(g.Fist ? "+手" : "")}");
            sb.Append("] ");
        }
        return sb.Append($"toss={Tossers.Count}").ToString();
    }
}
