using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 生贄の人が棺へ引きずり込まれる動きと、戻る時に棺から這い出る動き (見た目だけ・全員の端末で同じ時計)。
// 棺の絵は体の奥の層と手前の層に分けてあり (Resources/Icons/abyss_ride_*.png)、その間に本人の体を挟む。体は CrewFlip で全身を描き替える。
//   納める: ヘドロが湧く → 棺が立ち上がる → 根が体に巻き付き、もがく人を背中から引き込む → 蓋が叩き付けられる → 中から 2 度叩く → 沈む
//   出る (寝た棺): 根がちぎれ菊が散る → 中から蓋を押しのける → 手で縁を掴んで身を起こす → 縁を越えて床へ落ちる → 息をついて立つ。棺は沈む
//   出る (場が明かされる前): 床から棺が浮いて来て、蓋が開き、前へ転がり出る
internal static partial class CoffinRide
{
    // 納める時間割 (秒)
    private const float WelT = 0.07f, RisT = 0.055f, HolT = 0.07f, CloT = 0.045f, SinT = 0.065f, EbbT = 0.17f;
    private const int Wel = 4, Ris = 7, Hol = 6, Clo = 4, Shu = 2, Sin = 8, Ebb = 6; // ride_in のコマの並び
    private const int Ope = 8, Emp = 3, Dro = 8, Eba = 5;                            // ride_out のコマの並び
    private const float Open = Wel * WelT + Ris * RisT, Grip = Open + Hol * HolT;
    internal const float ShutAt = Grip + Clo * CloT;      // 蓋が閉じきる (ここで囚われる)
    private const float KnockSec = 0.62f, WaitMax = 1.1f; // 中から叩く間・囚われの知らせを待つ上限
    private const float BodyAt = 0.28f;                    // ヘドロが足元まで来て、初めて身じろぎする
    private const int InFlinch = 4;                       // InClip で、身じろぎが始まるコマ (24fps)

    // 出る時間割 (秒)
    private const float OpeAt = 0.18f, OpeT = 0.055f, HeaveAt = 0.4f, HeaveSec = 0.75f, TumbleSec = 0.34f, DroAt = 1.45f, DroT = 0.075f;
    internal const float FreeAt = 2.55f;                  // 立ち上がって動けるようになるまで
    private const string InClip = "entomb", OutClip = "unearth";
    private const int OutCrawl = 18;                      // OutClip で、這って出るコマの始まり (24fps)
    private static readonly Vector2 Step = new(0.46f, -0.30f); // 寝た棺の、出てくる側の床

    private const float BodyLift = 0.3636f, Gap = 0.00004f, Away = 400f, SoundRange = 7f;

    private enum Kind { In, Refused, Out, Rise }

    private sealed class Show
    {
        public Kind K;
        public byte Id;
        public Vector2 At, To;                // 棺の床の点・体が最後に立つ所
        public GameObject Back, Front;
        public SpriteRenderer B, F;
        public float T0;
        public int Beat = -1, Fb = -2, Ff = -2;
        public bool Hidden, Ghost;
    }

    private static readonly List<Show> Live = new();
    private static object _match;
    private static int _shipGen;

    internal static bool Busy(byte id)
    {
        foreach (var s in Live) if (s.Id == id) return true;
        return false;
    }

    private static float Depth(float y) => (y + BodyLift) / 1000f;

    // ---- 始める ----

    // 納棺 (全員の端末で・t = 受ける人)
    internal static void Entomb(PlayerControl t)
    {
        if (!t || MeetingHud.Instance) return;
        Vector2 at = t.GetTruePosition();
        var s = New(Kind.In, t.PlayerId, at, at, 0.0005f);
        Hearing.At("coffin_well", at.x, at.y, SoundRange, 0.75f);
        Draw(s, 0, -1);
    }

    // 寝た棺から出る (at = 棺の床の点・to = 立つ所)
    internal static void Emerge(PlayerControl p, Vector2 at, Vector2 to, Color bloom)
    {
        if (!p || MeetingHud.Instance) return;
        var s = New(Kind.Out, p.PlayerId, at, to, 0f);
        Draw(s, 0, 0);
        Hide(s, p);
        Scatter(at, bloom);
        Hearing.At("coffin_burst", at.x, at.y, SoundRange + 2f, 0.85f);
    }

    // 場が明かされる前に戻った: その場へ棺が浮いて来る (at = 立つ所)
    internal static void RiseUp(PlayerControl p, Vector2 at)
    {
        if (!p || MeetingHud.Instance) return;
        var s = New(Kind.Rise, p.PlayerId, FxMath.V2(at.x, at.y + 0.24f), at, 0.0005f);
        Draw(s, 0, -1);
        Hide(s, p);
        Hearing.At("coffin_well", at.x, at.y, SoundRange, 0.7f);
    }

    private static Show New(Kind k, byte id, Vector2 at, Vector2 to, float behind)
    {
        Stop(id);
        if (!ReferenceEquals(_match, RoleState.Match))
        {
            _match = RoleState.Match;
            RoleState.Match.OnRelease(() => { Clear(); _match = null; });
        }
        _shipGen = Terrain.GameClock.ShipGen;
        var s = new Show { K = k, Id = id, At = at, To = to, T0 = Time.time };
        float z = Depth(at.y);
        (s.Back, s.B) = Layer("MrpCoffinRide", at, z + behind);
        (s.Front, s.F) = Layer("MrpCoffinRideFront", at, z - 2f * Gap);
        Live.Add(s);
        return s;
    }

    private static (GameObject, SpriteRenderer) Layer(string name, Vector2 at, float z)
    {
        var go = FxRoot.New(name);
        go.transform.position = FxMath.V3(at.x, at.y, z);
        return (go, go.AddComponent<SpriteRenderer>());
    }

    // ---- 片付ける ----

    internal static void Stop(byte id)
    {
        for (int i = Live.Count - 1; i >= 0; i--) if (Live[i].Id == id) { End(Live[i]); Live.RemoveAt(i); }
    }

    internal static void Clear()
    {
        foreach (var s in Live) End(s);
        Live.Clear();
        foreach (var p in Fallen) if (p.Go) Object.Destroy(p.Go);
        Fallen.Clear();
    }

    private static void End(Show s)
    {
        if (s.Back) Object.Destroy(s.Back);
        if (s.Front) Object.Destroy(s.Front);
        Unhide(s);
        if (CrewFlip.ClipOf(s.Id) is InClip or OutClip) CrewFlip.Stop(s.Id);
    }

    private static void Unhide(Show s)
    {
        if (!s.Ghost) return;
        s.Ghost = false;
        if (CrewFlip.ClipOf(s.Id) == InClip) CrewFlip.Stop(s.Id);
    }

    private static bool Left(PlayerControl p) => p && p.cosmetics != null && p.cosmetics.FlipX;

    // ---- 毎フレーム ----

    internal static void Tick()
    {
        if ((Live.Count == 0 && Fallen.Count == 0) || RewindPlayback.Active) return;
        if (MeetingHud.Instance || !ShipStatus.Instance || _shipGen != Terrain.GameClock.ShipGen) { Clear(); return; }
        if (Fallen.Count > 0) TickPetals(System.Math.Min(Time.deltaTime, 0.05f));
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var s = Live[i];
            var p = PortKit.ById(s.Id);
            float t = Time.time - s.T0;
            bool on = s.Back && s.K switch { Kind.In => TickIn(s, p, t), Kind.Refused => TickRefused(s, p, t), Kind.Out => TickOut(s, p, t), _ => TickRise(s, p, t) };
            if (on) continue;
            End(s);
            Live.RemoveAt(i);
        }
    }

    private static float Ease(float x) => x * x * (3f - 2f * x);

    // a から b の間だけの山 (0..1)
    private static float Hump(float t, float a, float b) => t <= a || t >= b ? 0f : FxMath.Sin((t - a) / (b - a) * 3.1416f);

    // 拍を 1 回だけ踏む
    private static bool On(Show s, int beat, float t, float at)
    {
        if (s.Beat >= beat || t < at) return false;
        s.Beat = beat;
        return true;
    }

    private static int Cell(float t, float step, int n) => System.Math.Clamp((int)(t / step), 0, n - 1);

    private static bool TickIn(Show s, PlayerControl p, float t)
    {
        if (On(s, 0, t, BodyAt) && p && !p.Data.IsDead) CrewFlip.Play(p, InClip, ShutAt + WaitMax + 0.3f, from: InFlinch);
        if (On(s, 1, t, Open - 0.05f)) Hearing.At("coffin_wrap", s.At.x, s.At.y, SoundRange, 0.8f);
        if (On(s, 2, t, ShutAt - 0.03f)) Hearing.At("coffin_slam", s.At.x, s.At.y, SoundRange + 3f, 0.9f);
        if (t < ShutAt)
        {
            int b = t < Wel * WelT ? Cell(t, WelT, Wel)
                : t < Open ? Wel + Cell(t - Wel * WelT, RisT, Ris)
                : t < Grip ? Wel + Ris + Cell(t - Open, HolT, Hol)
                : Wel + Ris + Hol + Cell(t - Grip, CloT, Clo);
            Draw(s, b, b >= Wel + Ris ? b - Wel - Ris : -1);
            // 根に引かれて、棺の中へ背中から入る (もがいて半ば戻り、もう一度引かれる)
            float pull = Ease(FxMath.Clamp01((t - Open) / 0.16f)) - 0.35f * Hump(t, Open + 0.24f, Open + 0.4f);
            // 蓋が閉じきる 1 コマ前に隠す (棺より体の方が幅が広く、閉じた蓋の脇からはみ出す)
            if (t >= Grip + 1.6f * CloT) { if (p && !s.Hidden) Hide(s, p); return true; }
            CrewFlip.Shift(s.Id, (Left(p) ? -0.05f : 0.05f) * pull, 0.075f * pull, 0f);
            return true;
        }
        float u = t - ShutAt;
        bool held = Captive.Is(s.Id);
        if (p && !held && !s.Hidden) Hide(s, p);
        // 囚われた本人 (と幽霊) には自分の幽霊が見える。棺が沈むまでは、まだ中にいる
        if (held && !s.Ghost && p && p.Data != null && p.Data.IsDead && CrewFlip.Play(p, InClip, 6f, ghost: true))
        {
            s.Ghost = true;
            CrewFlip.Shift(s.Id, 0f, Away, 0f);
        }
        // 守られていた・先に深淵が倒れた: 蓋がまた開いて、そのまま離す
        if (!held && u >= WaitMax)
        {
            s.K = Kind.Refused;
            s.T0 = Time.time;
            return true;
        }
        float shut = held ? KnockSec : WaitMax;
        if (s.Beat < 5 && u < shut)
        {
            Draw(s, Wel + Ris + Hol + Clo + (int)(u / 0.16f) % Shu, -1);
            if (On(s, 3, u, 0.14f) || On(s, 4, u, 0.38f)) Hearing.At("casket_tap", s.At.x, s.At.y, SoundRange, 0.65f);
            Shake(s, Knock(u - 0.14f) + Knock(u - 0.38f));
            return true;
        }
        if (s.Beat < 5) { s.Beat = 5; s.T0 = Time.time - ShutAt; u = 0f; Shake(s, 0f); Hearing.At("coffin_sink", s.At.x, s.At.y, SoundRange, 0.7f); }
        int first = Wel + Ris + Hol + Clo + Shu;
        if (u < Sin * SinT) { Draw(s, first + Cell(u, SinT, Sin), -1); return true; }
        u -= Sin * SinT;
        Unhide(s);
        if (On(s, 6, u, 0f)) Petals(s.At, new Color(0.97f, 0.96f, 0.92f, 0.95f), 9);
        Draw(s, first + Sin + Cell(u, EbbT, Ebb), -1);
        return u < Ebb * EbbT;
    }

    // 納められずに離された: 蓋が跳ね開き、棺だけが開いたまま沈む
    private static bool TickRefused(Show s, PlayerControl p, float t)
    {
        if (t < Clo * CloT)
        {
            int k = Clo - 1 - Cell(t, CloT, Clo);
            Draw(s, Wel + Ris + Hol + k, Hol + k);
            if (s.Hidden) { s.Hidden = false; CrewFlip.Shift(s.Id, 0f, 0f, 0f); }
            return true;
        }
        if (CrewFlip.ClipOf(s.Id) == InClip) CrewFlip.Stop(s.Id);
        t -= Clo * CloT;
        if (t < Ris * RisT) { Draw(s, Wel + Ris - 1 - Cell(t, RisT, Ris), -1); return true; }
        t -= Ris * RisT;
        Draw(s, Wel + Ris + Hol + Clo + Shu + Sin + Cell(t, EbbT, Ebb), -1);
        return t < Ebb * EbbT;
    }

    private static bool TickOut(Show s, PlayerControl p, float t)
    {
        if (On(s, 1, t, OpeAt)) Hearing.At("casket_open", s.At.x, s.At.y, SoundRange + 2f, 0.85f);
        if (On(s, 2, t, HeaveAt)) { Reveal(s, p, 0); Hearing.At("coffin_crawl", s.At.x, s.At.y, SoundRange, 0.8f); }
        if (On(s, 3, t, DroAt)) Hearing.At("coffin_sink", s.At.x, s.At.y, SoundRange, 0.55f);
        // 棺: 中から押されて震え、蓋が奥へ落ち、人が出た後に沈む
        Shake(s, t < OpeAt ? Knock(t) : 0f);
        if (t < OpeAt) Draw(s, 0, 0);
        else if (t < OpeAt + Ope * OpeT) { int k = Cell(t - OpeAt, OpeT, Ope); Draw(s, k, k); }
        else if (t < DroAt) { int k = Ope + (int)(t / 0.2f) % Emp; Draw(s, k, k); }
        else if (t < DroAt + Dro * DroT) { int k = Ope + Emp + Cell(t - DroAt, DroT, Dro); Draw(s, k, k); }
        else Draw(s, Ope + Emp + Dro + Cell(t - DroAt - Dro * DroT, EbbT, Eba), -1);
        if (t >= HeaveAt)
        {
            float h = FxMath.Clamp01((t - HeaveAt) / HeaveSec), k = FxMath.Clamp01((t - HeaveAt - HeaveSec) / TumbleSec);
            // 縁まで 2 度に分けて身を引き上げ、越えて落ちる
            float up = 0.5f * Ease(FxMath.Clamp01(h / 0.4f)) + 0.5f * Ease(FxMath.Clamp01((h - 0.55f) / 0.4f));
            float x = s.At.x - 0.02f + 0.08f * up, y = s.At.y + 0.03f + 0.11f * up;
            float e = k * k * (3f - 2f * k);
            x += (s.To.x - x) * e;
            y += (s.To.y - y) * e + 0.16f * 4f * k * (1f - k) * (1f - 0.5f * k);
            Place(s, p, x, y, k < 0.35f ? Depth(s.At.y) - Gap : Depth(s.At.y) - 3f * Gap, t < DroAt + Dro * DroT);
        }
        return t < DroAt + Dro * DroT + Eba * EbbT;
    }

    private static bool TickRise(Show s, PlayerControl p, float t)
    {
        const float wel = Wel * 0.06f, up = wel + Sin * 0.055f, wait = up + 0.2f, open = wait + Clo * 0.04f;
        int shut = Wel + Ris + Hol + Clo;
        if (t < wel) Draw(s, Cell(t, 0.06f, Wel), -1);
        else if (t < up) Draw(s, shut + Shu + Sin - 1 - Cell(t - wel, 0.055f, Sin), -1);
        else if (t < wait) { Draw(s, shut, -1); Shake(s, Knock(t - up)); if (On(s, 1, t, up)) Hearing.At("casket_tap", s.At.x, s.At.y, SoundRange, 0.7f); }
        else if (t < open) { int k = Clo - 1 - Cell(t - wait, 0.04f, Clo); Draw(s, Wel + Ris + Hol + k, Hol + k); Shake(s, 0f); }
        else if (t < DroAt) Draw(s, Wel + Ris + Hol, Hol);
        else if (t < DroAt + Ris * 0.06f) Draw(s, Wel + Ris - 1 - Cell(t - DroAt, 0.06f, Ris), -1);
        else Draw(s, shut + Shu + Sin + Cell(t - DroAt - Ris * 0.06f, EbbT, Ebb), -1);
        if (On(s, 2, t, wait)) Hearing.At("casket_open", s.At.x, s.At.y, SoundRange + 2f, 0.8f);
        if (On(s, 3, t, open - 0.03f)) Reveal(s, p, OutCrawl); // 這う姿は棺より幅が広いので、蓋が開ききってから
        if (On(s, 4, t, DroAt)) Hearing.At("coffin_sink", s.At.x, s.At.y, SoundRange, 0.55f);
        if (t >= open - 0.03f)
        {
            float k = FxMath.Clamp01((t - open) / TumbleSec), e = k * k * (3f - 2f * k);
            Place(s, p, s.At.x + (s.To.x - s.At.x) * e, s.At.y + 0.05f + (s.To.y - s.At.y - 0.05f) * e + 0.2f * k * (1f - k),
                k < 0.2f ? Depth(s.At.y) - Gap : Depth(s.At.y) - 3f * Gap, t < DroAt + 0.4f);
        }
        return t < DroAt + Ris * 0.06f + Ebb * EbbT;
    }

    // ---- 体 ----

    // 棺の中にいる間は見せない (体の絵を遠くへずらす。透明にすると、姿を消す役職の処理と取り合う)
    private static void Hide(Show s, PlayerControl p)
    {
        if (s.K != Kind.In && !CrewFlip.Play(p, OutClip, FreeAt + 1f)) return;
        s.Hidden = true;
        CrewFlip.Shift(s.Id, 0f, Away, 0f);
    }

    private static void Reveal(Show s, PlayerControl p, int from)
    {
        s.Hidden = false;
        if (!p || p.Data == null || p.Data.IsDead) return;
        CrewFlip.Play(p, OutClip, from: from);
        CrewFlip.Face(s.Id, false);
    }

    // 体を世界の点へ (他の人の本当の位置は通信で遅れて届くので、今の位置との差でずらす)。depth = 棺が残っている間 (前後を棺の層に合わせる)
    private static void Place(Show s, PlayerControl p, float x, float y, float z, bool depth)
    {
        if (!p || s.Hidden || CrewFlip.ClipOf(s.Id) != OutClip) return;
        // 立ち上がったら本当の位置へ渡す (この後は本人が歩き出す)
        if (Time.time - s.T0 >= FreeAt) { CrewFlip.Stop(s.Id); return; }
        var q = p.transform.position;
        Vector2 foot = p.GetTruePosition();
        CrewFlip.Shift(s.Id, x - foot.x, y - foot.y, depth ? z - q.z : 0f);
    }

    // 出てくる所: 棺の手前の床。壁や家具に塞がれていれば棺の所のまま
    internal static Vector2 ExitSpot(Vector2 at)
    {
        var to = FxMath.V2(at.x + Step.x, at.y + Step.y);
        var past = FxMath.V2(at.x + Step.x * 1.4f, at.y + Step.y * 1.4f);
        // 家具 (12 の層) と、影だけを作る壁も見る
        return PhysicsHelpers.AnythingBetween(at, past, Constants.ShipAndObjectsMask | 1 << 12, false)
            || PhysicsHelpers.AnythingBetween(at, past, Constants.ShadowMask, false) ? at : to;
    }

    // ---- 絵 ----

    private static float Knock(float u) => u < 0f || u > 0.2f ? 0f : 0.022f * (1f - u / 0.2f) * FxMath.Sin(u * 78f);

    private static void Shake(Show s, float x)
    {
        Nudge(s.Back, s.At, x);
        Nudge(s.Front, s.At, x);
    }

    private static void Nudge(GameObject go, Vector2 at, float x)
    {
        if (!go) return;
        var p = go.transform.position;
        if (p.x != at.x + x) go.transform.position = FxMath.V3(at.x + x, at.y, p.z);
    }

    private static void Draw(Show s, int back, int front)
    {
        bool lying = s.K == Kind.Out;
        if (back != s.Fb) { s.Fb = back; s.B.sprite = Sheet(lying ? 2 : 0)[back]; }
        if (front == s.Ff) return;
        s.Ff = front;
        s.F.sprite = front < 0 ? null : Sheet(lying ? 3 : 1)[front];
    }

    private static readonly Sprite[][] Sheets = new Sprite[4][];
    private static Sprite[] Sheet(int k)
    {
        var have = Sheets[k];
        if (have != null && have[0]) return have;
        var (name, cols, rows, count, px, py) = Table[k];
        var tex = ButtonIcons.Load(name, Ppu, FxMath.V2(0.5f, 0.5f)).texture;
        int w = tex.width / cols, h = tex.height / rows;
        var list = new Sprite[count];
        var pivot = FxMath.V2(px, py);
        for (int i = 0; i < count; i++)
        {
            list[i] = Sprite.Create(tex, new Rect(i % cols * w, (rows - 1 - i / cols) * h, w, h), pivot, Ppu, 0, SpriteMeshType.FullRect);
            list[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return Sheets[k] = list;
    }

    // 蓋に咲いていた菊が散り、ちぎれた根の欠片が跳ねる
    private static void Scatter(Vector2 at, Color bloom)
    {
        bloom.a = 0.95f;
        Petals(FxMath.V2(at.x + 0.05f, at.y + 0.12f), bloom, 22);
        var bark = new Color(0.23f, 0.16f, 0.12f, 1f);
        float z = RoleSparks.DepthAt(at.y);
        for (int i = 0; i < 12; i++)
        {
            float a = Random.Range(0f, 6.28f), v = Random.Range(0.6f, 1.6f);
            RoleSparks.Spawn(FxMath.V3(at.x + Random.Range(-0.4f, 0.4f), at.y + Random.Range(0.05f, 0.3f), z), FxMath.V3(FxMath.Cos(a) * v, 0.8f + Random.Range(0f, 0.9f), 0f),
                bark, Random.Range(0.35f, 0.6f), Random.Range(0.018f, 0.032f), 0.012f, -4.5f, 0.6f);
        }
    }

    // ---- 散る花びら (立体で描いた 1 枚を、ひらひらと裏返しながら床へ落とす) ----

    private struct Petal
    {
        public GameObject Go;
        public SpriteRenderer R;
        public float X, Y, H, Vx, Vy, Vh, T, Ph, Turn;
        public int Cell;
        public Color Col;
    }

    private const int PetalCells = 6;
    private const float PetalLife = 3.2f, PetalFade = 0.9f;
    private static readonly List<Petal> Fallen = new();
    private static readonly Sprite[] PetalArt = new Sprite[PetalCells];

    internal static Sprite PetalArtOf(int k) => PetalSprite(k % PetalCells);
    private static Sprite PetalSprite(int k)
    {
        if (PetalArt[k]) return PetalArt[k];
        var tex = ButtonIcons.Load("abyss_petal", 300, FxMath.V2(0.5f, 0.5f)).texture;
        int w = tex.width / PetalCells;
        for (int i = 0; i < PetalCells; i++)
        {
            PetalArt[i] = Sprite.Create(tex, new Rect(i * w, 0, w, tex.height), FxMath.V2(0.5f, 0.5f), 420f, 0, SpriteMeshType.FullRect);
            PetalArt[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return PetalArt[k];
    }

    private static void Petals(Vector2 at, Color col, int n)
    {
        for (int i = 0; i < n; i++)
        {
            float a = i * 2.4f + Random.Range(-0.4f, 0.4f), v = Random.Range(0.15f, 0.75f);
            var go = FxRoot.New("MrpPetal");
            var p = new Petal
            {
                Go = go, R = go.AddComponent<SpriteRenderer>(), Cell = i % PetalCells, Col = col,
                X = at.x + FxMath.Cos(a) * 0.2f, Y = at.y + FxMath.Sin(a) * 0.1f, H = Random.Range(0.02f, 0.15f),
                Vx = FxMath.Cos(a) * v, Vy = FxMath.Sin(a) * v * 0.58f, Vh = Random.Range(0.9f, 2.1f), Ph = Random.Range(0f, 6.28f), Turn = Random.Range(4f, 8f),
            };
            p.R.sprite = PetalSprite(p.Cell);
            p.R.color = col;
            p.R.flipX = (i & 1) == 0;
            Fallen.Add(p);
        }
    }

    private static void TickPetals(float dt)
    {
        for (int i = Fallen.Count - 1; i >= 0; i--)
        {
            var p = Fallen[i];
            p.T += dt;
            if (!p.Go || p.T >= PetalLife) { if (p.Go) Object.Destroy(p.Go); Fallen.RemoveAt(i); continue; }
            float sway = 0f;
            if (p.H > 0f)
            {
                // 跳ね上がった勢いはすぐ空気に取られ、後は左右へ揺れながらゆっくり落ちる
                p.Vh = System.Math.Max(p.Vh - 5.5f * dt, -0.42f);
                float drag = 1f - 1.8f * dt;
                p.Vx *= drag; p.Vy *= drag;
                p.H = System.Math.Max(0f, p.H + p.Vh * dt);
                p.X += p.Vx * dt; p.Y += p.Vy * dt;
                sway = 0.05f * FxMath.Sin(p.T * p.Turn + p.Ph);
                p.X += sway * dt * 4f;
                int cell = (int)(p.T * p.Turn * 0.9f + p.Ph) % PetalCells;
                if (cell != p.Cell) { p.Cell = cell; p.R.sprite = PetalSprite(cell); }
            }
            p.Go.transform.position = FxMath.V3(p.X, p.Y + p.H, Depth(p.Y));
            float left = PetalLife - p.T;
            if (left < PetalFade) p.R.color = FxMath.Rgba(p.Col.r, p.Col.g, p.Col.b, left / PetalFade);
            Fallen[i] = p;
        }
    }
}
