using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Roles;

// トリガーハッピーの見た目 (全員の端末・電文は増やさない)。
// 機関銃: 3D の形から描いた向きごとのコマ (Resources/Icons/th_gatling3d.png・1 コマ 144 四方・8 列・32 方向 × 銃身の回り 4 段)。
//         右手の側に持ち (本人の色の握った手で上の取っ手と下の握りを持つ)、真下の床に影を落とす。
//         撃つと銃身の回りが上がっていき (離すと緩んで止まる)、撃っている間は 1 発ごとに軸に沿って後ろへ跳ね、
//         銃口から撃つ向きへ伸びた炎が出て、横へ薬莢を弾き出す (床で 1 回跳ねる)。撃ち終わっても少しの間は銃口から煙が立つ。
// 弾: 黄白の光の筋。毎フレームここで進める (撃った人の当たりは TriggerHappy が tick ごとに決める)。
// 着弾: 壁に当たった所に火花・小さな煙・黒い弾痕 (しばらく残ってから薄れる。壁が撃ち抜かれたらその辺りの弾痕は消える)。
// 人に当たった弾: 当たった所に赤黒い血煙、弾の抜ける向きへ血の粒が飛んで床に落ち、床に小さな血の跡が残る (しばらくして乾いて薄れる)。
// 物は全部使い回す。毎フレームの算術は FxMath
internal static class GatlingFx
{
    // ---- 数値 ----
    private const int Cell = 144, Cols = 8, Yaws = 32, Phases = 4;
    private const float Ppu = 100f, Squash = 0.58f;
    private const float SpinTop = 40f, SpinUp = 160f, SpinDown = 60f; // 銃身の回り (段/秒)・上がる速さ・緩む速さ (段/秒²)
    private const float Kick = 0.022f, Jitter = 0.005f;               // 撃っている間の後ろへの跳ね (軸に沿って)・横の震え
    private const float HandScale = 0.2f;                             // 握った手の絵 (1.4 単位) の倍率
    // 煙: 撃つたびに銃口から前へ噴き出して急に止まり、ふくらみながらゆっくり昇って残る (撃ち続けると銃の周りに溜まる)。
    // 撃ち終わると熱い銃身から細い煙が揺れながら立つ (撃った長さで濃く長く)
    private const float BlastEvery = 0.045f;                          // 噴き出す煙の間 (秒)
    private const float HeatMax = 4f, HeatCool = 0.6f;                 // 銃身の熱 (撃った秒で溜まる・1 秒に冷める量)
    private const float WispEvery = 0.07f;                             // 熱い時の銃身の煙の間 (熱が 1 の時)
    private const float Height = 0.82f;                                // 立体の高さが画面で縮む倍率 (絵と同じ)
    private const float BodyToFeet = 0.3636f;                          // 人の体の中心から足元まで
    private const float CaseEvery = 0.08f, CaseScale = 1f;          // 薬莢を出す間 (秒)・絵 (0.1 × 0.04) の倍率
    private const float HoldOut = 0.22f, HoldSide = 0.24f, HoldDown = 0.08f; // 体の中心から銃の握りまで (狙いの向きへ・右手の側へ・下へ)
    private const float MuzzleLen = 0.63f;                   // 握りから銃口まで (銃に沿って・絵の銃身の先)
    private const float FlashLen = 0.34f, FlashWidth = 0.15f; // 銃口の炎の長さと太さ (炎の絵は 0.96 × 0.48)
    private const float TracerLen = 0.62f, TracerWidth = 0.05f;
    private const float HoldSeconds = 10f, FadeSeconds = 2f; // 弾痕が濃いままの秒・薄れる秒 (同じ所を撃ち続けると壁が削れていくのが見える長さ)
    private const int MaxParts = 520, MaxHoles = 160, MaxTracers = 256;
    // 人に当たった弾
    private const float BodyGap = 0.05f;                      // 同じ人の血煙と血の粒を出す間 (1 秒に 100 発を超えるので間引く)
    private const float StainHold = 8f, StainFade = 3f;      // 床の血の跡が濃いままの秒・乾いて薄れる秒
    private const int MaxStains = 60;

    // ---- 絵 ----
    private static readonly Sprite[] Frames = new Sprite[Yaws * Phases];
    private static Sprite _flash, _tracer, _hole, _case, _drop, _stain;
    private static readonly float[] BodyAt = new float[256]; // 人ごとに最後に血煙を出した時刻
    private static readonly float[] BloodR = new float[256], BloodG = new float[256], BloodB = new float[256], BloodAt = new float[256]; // 人ごとの血の色と読んだ時刻
    private static int _stains;
    private static bool _searched;

    // ---- 機関銃 (人ごと) ----
    internal sealed class Gun
    {
        public PlayerControl Owner;
        public float Angle;          // 画面の上の狙いの向き (度)
        public float FiredAt = -9f;  // 最後に撃った時刻 (銃身の回りと閃光)
        public bool Hidden;          // ベントの中・会議
        internal GameObject Go;
        internal Transform Tf, FlashTf, ShadowTf, HandRear, HandTop;
        internal SpriteRenderer Sr, FlashSr, HandRearSr, HandTopSr;
        internal float Spin, SpinSpeed, NextCase, NextSmoke, NextWisp, Heat;
        internal int HandFlip = -1, HandYaw = -1;
        internal int HandColor = -1;
        internal float NextColorCheck;
        internal int Frame = -1;
        internal bool FlashOn, Shown = true;
        internal float Px, Py, Pz;   // 握りの位置 (跳ねる前)
        internal float Gx, Gy;       // 今置いてある銃の位置 (跳ね・震えを含む)
        internal float YawRad;       // 今出しているコマの床の上の向き (絵の銃身の向き)
        internal readonly GunSound.Loops Snd = new();
    }

    private static readonly List<Gun> Guns = new();

    // その人がガトリング砲を構えているか
    internal static bool Out(PlayerControl p)
    {
        for (int i = 0; i < Guns.Count; i++) if (Guns[i].Owner == p) return true;
        return false;
    }

    // ---- 弾の筋と小物 ----
    internal sealed class Tracer
    {
        internal GameObject Go;
        internal Transform Tf;
        internal SpriteRenderer Sr;
        internal float X, Y, Dx, Dy, Speed, Max, Traveled, Wait, Size;
        internal bool Wall;          // 飛び切ったら壁に当たった所 (着弾を出す)
        internal bool Live;
        internal int Gen;
    }

    private enum Kind : byte { Spark, Smoke, Flash, Hole, Case, Haze, Wisp, Mist, Drop, Stain }

    private sealed class Part
    {
        public GameObject Go;
        public Transform Tf;
        public SpriteRenderer Sr;
        public Kind Kind;
        public float Start, Life, X, Y, Z, Vx, Vy, S0, S1, Floor, Rot, Turn;
        public float Drag, Rise, Alpha, Seed; // 煙: 速さの減り (1/秒)・浮く速さ・濃さ・揺れの位相
        public bool Bounced;
        public Sprite Art;
    }

    private static readonly List<Tracer> Tracers = new();
    private static readonly Stack<Tracer> TracerPool = new();
    private static readonly List<Part> Parts = new();
    private static readonly Stack<Part> PartPool = new();
    private static int _holes, _shipGen = -1;
    private static readonly float[] SparkAngles = { -0.9f, 0f, 0.9f };

    // ---- 機関銃 ----

    internal static Gun AddGun(PlayerControl owner)
    {
        if (!owner || !Ready()) return null;
        var g = new Gun { Owner = owner };
        g.Go = new GameObject("MrpGatlingGun");
        Under(g.Go);
        g.Tf = g.Go.transform;
        g.Sr = g.Go.AddComponent<SpriteRenderer>();
        var fl = new GameObject("Flash");
        g.FlashTf = fl.transform;
        g.FlashTf.SetParent(g.Tf, false);
        g.FlashSr = fl.AddComponent<SpriteRenderer>();
        g.FlashSr.sprite = _flash;
        g.FlashSr.enabled = false;
        // 床の影 (足元の高さに置く。銃の子だが位置は毎フレーム書く)
        var sh = new GameObject("Shadow");
        sh.transform.SetParent(g.Tf, false);
        g.ShadowTf = sh.transform;
        var ssr = sh.AddComponent<SpriteRenderer>();
        ssr.sprite = Terrain.DebrisArt.SoftShadow;
        ssr.color = FxMath.Rgba(0f, 0f, 0f, 0.32f);
        // 握った手 (見えている服の色・変身やカモフラ中はその色)。手の絵が無ければ手だけ出さない
        int color = ShownColor(owner);
        g.HandColor = color;
        g.HandRear = NewHand(g, "HandRear", color, out g.HandRearSr);
        g.HandTop = NewHand(g, "HandTop", color, out g.HandTopSr);
        Guns.Add(g);
        Place(g, Time.time, 0f);
        GunSound.Raise(owner);
        return g;
    }

    private static Transform NewHand(Gun g, string name, int color, out SpriteRenderer sr)
    {
        sr = null;
        var mat = FxHands.PlayerMat();
        var grip = FxHands.GripSprite();
        if (!mat || !grip) return null;
        var go = new GameObject(name);
        go.transform.SetParent(g.Tf, false);
        go.transform.localScale = FxMath.V3(HandScale, HandScale, 1f);
        sr = go.AddComponent<SpriteRenderer>();
        sr.sharedMaterial = mat;
        sr.sprite = grip;
        if (color < 0 || color >= Palette.PlayerColors.Length) color = 0;
        PlayerMaterial.SetColors(color, sr);
        return go.transform;
    }

    // 銃の立体の点 (x = 銃口の向き・z = 上) を、握りの軸から見た画面のずれへ
    private static Vector2 Project(float yawRad, float x, float z) =>
        FxMath.V2(FxMath.Cos(yawRad) * x, FxMath.Sin(yawRad) * x * Squash + z * Height);

    internal static void RemoveGun(Gun g, bool quiet = false)
    {
        if (g == null) return;
        Guns.Remove(g);
        GunSound.StopGun(g.Snd);
        if (!quiet && g.Shown && g.Owner) GunSound.Lower(g.Owner);
        if (g.Go) Object.Destroy(g.Go);
        g.Go = null;
    }

    // 銃口 (今の握りと向きから)。弾を出す所
    // 絵の銃身の先 (今出しているコマの向きと、今置いてある銃の位置から)
    internal static Vector2 Muzzle(Gun g) =>
        FxMath.V2(g.Gx + FxMath.Cos(g.YawRad) * MuzzleLen, g.Gy + FxMath.Sin(g.YawRad) * MuzzleLen * Squash);

    private static void Place(Gun g, float now, float dt)
    {
        if (!g.Owner) return;
        bool show = !g.Hidden && g.Owner.Visible; // 透明な人の銃が宙に浮いて見えると、居場所が分かる
        if (show != g.Shown) { g.Shown = show; g.Go.SetActive(show); }
        if (!show) { GunSound.StopGun(g.Snd); return; }
        var c = g.Owner.transform.position;
        float r = g.Angle * (MathF.PI / 180f);
        float cs = FxMath.Cos(r), sn = FxMath.Sin(r);
        // 体を銃口の側へ向ける (右を向いたまま左へ撃たない)。狙いと逆へ歩けば後ろ向きに歩く
        DuelFacing.Hold(g.Owner, cs);
        // 右手の側 (狙いの向きから見て右) に持つ: 上を狙っても体の横から銃が見える
        g.Px = c.x + cs * HoldOut + sn * HoldSide;
        g.Py = c.y + sn * HoldOut * Squash - cs * HoldSide * Squash - HoldDown;
        // 上を狙う時は体の後ろ・それ以外は前
        g.Pz = c.z + (sn > 0.3f ? 0.0003f : -0.0003f);
        bool firing = now - g.FiredAt < 0.12f;
        // 銃身の回り: 撃つと上がっていき、離すと緩んで止まる
        float want = firing ? SpinTop : 0f;
        g.SpinSpeed = g.SpinSpeed < want ? FxMath.Min(want, g.SpinSpeed + SpinUp * dt) : FxMath.Max(want, g.SpinSpeed - SpinDown * dt);
        g.Spin += g.SpinSpeed * dt;
        GunSound.TickGun(g.Snd, g.Go, g.Owner, show, firing, g.SpinSpeed);
        if (g.Spin > 4096f) g.Spin -= 4096f;
        // 撃っている間は 1 フレームおきに軸に沿って後ろへ跳ね、横にわずかに震える
        float kick = firing ? ((Time.frameCount & 1) == 0 ? Kick : Kick * 0.35f) : 0f;
        float jit = firing ? FxMath.Range(-Jitter, Jitter) : 0f;
        g.Gx = g.Px - cs * kick + sn * jit;
        g.Gy = g.Py - sn * kick * Squash - cs * jit;
        g.Tf.position = FxMath.V3(g.Gx, g.Gy, g.Pz);
        // 床の影: 足元の高さ・銃の画面の上の長さに合わせて横に伸ばす (影の絵は 0.32 四方)
        float feet = c.y - BodyToFeet;
        float sw = (0.3f + FxMath.Abs(cs) * 0.75f) / 0.32f, shh = (0.16f + FxMath.Abs(sn) * 0.2f) / 0.32f;
        g.ShadowTf.position = FxMath.V3(g.Px + cs * 0.12f, feet + 0.02f, feet / 1000f + 0.0005f);
        g.ShadowTf.localScale = FxMath.V3(sw, shh, 1f);
        int yi = (int)MathF.Round(YawOf(g.Angle) / (360f / Yaws));
        yi = ((yi % Yaws) + Yaws) % Yaws;
        int frame = yi * Phases + ((int)g.Spin & (Phases - 1));
        g.YawRad = yi * (2f * MathF.PI / Yaws);
        // 手は銃の子なので、向きのコマか左右が替わった時だけ置き直す
        int hk = yi * 2 + (cs < 0f ? 1 : 0);
        if (hk != g.HandYaw) { g.HandYaw = hk; PlaceHands(g, g.YawRad, cs); }
        if (frame != g.Frame && Frames[frame])
        {
            g.Frame = frame;
            g.Sr.sprite = Frames[frame];
        }
        // 銃口の炎: 撃っている間だけ 1 フレームおきに、撃つ向きへ伸びた形で瞬く (大きさと傾きを少し変える)
        bool flash = firing && (Time.frameCount & 1) == 0;
        if (flash)
        {
            var m = Muzzle(g);
            // 炎の絵の根元が銃口に来る。向きは絵の銃身の画面の上の向き
            float dir = FxMath.Atan2(FxMath.Sin(g.YawRad) * Squash, FxMath.Cos(g.YawRad)) * (180f / MathF.PI);
            g.FlashTf.position = FxMath.V3(m.x, m.y, g.Pz - 0.0002f);
            g.FlashTf.localScale = FxMath.V3(FlashLen * FxMath.Range(0.75f, 1.2f) / 0.96f, FlashWidth * FxMath.Range(0.8f, 1.1f) / 0.48f, 1f);
            g.FlashTf.rotation = FxMath.RotZ(dir + FxMath.Range(-5f, 5f));
        }
        Smoke(g, now, dt, firing, cs, sn);
        if (flash != g.FlashOn) { g.FlashOn = flash; g.FlashSr.enabled = flash; }
        // 薬莢: 銃の右手の側へ弾き出し、足元の床で 1 回跳ねて止まる
        if (firing && now >= g.NextCase && Parts.Count < MaxParts)
        {
            g.NextCase = now + CaseEvery;
            float v = FxMath.Range(1.1f, 1.6f);
            var p = Spawn(Kind.Case, g.Px - cs * 0.05f, g.Py + 0.05f, g.Pz - 0.0001f, sn * v * 0.6f + FxMath.Range(-0.2f, 0.2f), -cs * v * 0.6f * Squash + FxMath.Range(0.5f, 0.9f),
                CaseScale, CaseScale, FxMath.Range(0.7f, 0.9f), _case, FxMath.Range(0f, 360f));
            p.Floor = FxMath.Min(feet + FxMath.Range(-0.1f, 0.05f), g.Py - 0.15f);
            p.Bounced = false;
            p.Turn = FxMath.Range(-900f, 900f);
            p.Rot = FxMath.Range(0f, 360f);
        }
    }

    // 銃口の煙と銃身の熱の煙
    private static void Smoke(Gun g, float now, float dt, bool firing, float cs, float sn)
    {
        g.Heat = firing ? FxMath.Min(HeatMax, g.Heat + dt) : FxMath.Max(0f, g.Heat - HeatCool * dt);
        if (Parts.Count >= MaxParts - 20) return;
        var m = Muzzle(g);
        // 画面の上の銃身の向き
        float bx = FxMath.Cos(g.YawRad), by = FxMath.Sin(g.YawRad) * Squash;
        float bl = FxMath.Sqrt(bx * bx + by * by);
        bx /= bl; by /= bl;
        if (firing && now >= g.NextSmoke)
        {
            g.NextSmoke = now + BlastEvery;
            // 前へ噴き出す (すぐ止まる)。撃ち続けるほど煙は濃く大きくなる
            float hot = g.Heat / HeatMax;
            float v = FxMath.Range(1.8f, 2.8f), side = FxMath.Range(-0.45f, 0.45f);
            var p = Spawn(Kind.Haze, m.x + bx * 0.04f, m.y + by * 0.04f, g.Pz - 0.0003f,
                bx * v - by * side, by * v + bx * side, FxMath.Range(0.09f, 0.13f), FxMath.Range(0.5f, 0.7f) + 0.25f * hot,
                FxMath.Range(1.3f, 2.1f) + 0.6f * hot, Terrain.DebrisArt.DustBlob, FxMath.Range(0f, 360f));
            p.Drag = 6.5f;
            p.Rise = FxMath.Range(0.1f, 0.2f);
            p.Alpha = 0.34f + 0.14f * hot;
            p.Turn = FxMath.Range(-35f, 35f);
            p.Seed = FxMath.Range(0f, 6.28f);
            p.Sr.color = FxMath.Rgba(0.5f, 0.5f, 0.5f, 0f); // 色を書くのは 1 フレームおきなので、使い回した粒の前の色を出さない
        }
        if (!firing && g.Heat > 0.15f && now >= g.NextWisp)
        {
            // 熱い銃身の煙: 銃身の先の方のどこかから、細く揺れながら昇る
            g.NextWisp = now + WispEvery / FxMath.Min(1f, g.Heat);
            float along = FxMath.Range(-0.25f, 0f);
            var p = Spawn(Kind.Wisp, m.x + bx * along, m.y + by * along + 0.02f, g.Pz - 0.0002f,
                FxMath.Range(-0.04f, 0.04f), FxMath.Range(0.32f, 0.45f), 0.04f, FxMath.Range(0.13f, 0.19f),
                FxMath.Range(1.1f, 1.5f), Terrain.DebrisArt.DustBlob, FxMath.Range(0f, 360f));
            p.Drag = 0f;
            p.Rise = 0.05f;
            p.Alpha = 0.3f * FxMath.Min(1f, g.Heat / 1.5f);
            p.Turn = FxMath.Range(-20f, 20f);
            p.Seed = FxMath.Range(0f, 6.28f);
            p.Sr.color = FxMath.Rgba(0.5f, 0.5f, 0.5f, 0f); // 色を書くのは 1 フレームおきなので、使い回した粒の前の色を出さない
        }
    }

    // 握った手: 下の握り (後ろ寄りの下) と上の取っ手。拳の指は銃口の側。左を向く時は絵を左右に反転する
    private static void PlaceHands(Gun g, float yaw, float cs)
    {
        if (!g.HandRear) return;
        bool left = cs < 0f;
        int flip = left ? 1 : 0;
        if (flip != g.HandFlip)
        {
            g.HandFlip = flip;
            g.HandRearSr.flipX = g.HandTopSr.flipX = left;
        }
        float rot = left ? g.Angle - 180f : g.Angle;
        var r = Project(yaw, -0.09f, -0.13f);
        var t = Project(yaw, -0.12f, 0.15f);
        g.HandRear.localPosition = FxMath.V3(r.x, r.y, -0.0001f);
        g.HandTop.localPosition = FxMath.V3(t.x, t.y, -0.0001f);
        // 真上・真下を狙っても拳が裏返らないよう、傾きは ±50° まで
        if (rot > 180f) rot -= 360f;
        if (rot < -180f) rot += 360f;
        rot = FxMath.Clamp(rot, -50f, 50f);
        g.HandRear.rotation = FxMath.RotZ(rot);
        g.HandTop.rotation = FxMath.RotZ(rot + (left ? 25f : -25f));
    }

    // ---- 弾の筋 ----

    // 弾を 1 発出す。wait 秒たってから飛び始める (まとめて届いた他の人の弾をばらして見せる)
    internal static Tracer Shoot(float x, float y, float dx, float dy, float speed, float max, bool wall, float size, float wait = 0f)
    {
        if (!Ready() || Tracers.Count >= MaxTracers) return null;
        var t = TracerPool.Count > 0 ? TracerPool.Pop() : null;
        if (t == null)
        {
            var go = new GameObject("MrpGatlingTracer");
            Under(go);
            t = new Tracer { Go = go, Tf = go.transform, Sr = go.AddComponent<SpriteRenderer>() };
            t.Sr.sprite = _tracer;
            t.Sr.color = FxMath.Rgba(1f, 0.93f, 0.6f, 1f);
        }
        // 6 本の銃身のどれかから出たように、筋だけ横へ少しずらす (当たりの計算は TriggerHappy の位置のまま)
        float j = FxMath.Range(-0.03f, 0.03f);
        t.X = x - dy * j; t.Y = y + dx * j; t.Dx = dx; t.Dy = dy; t.Speed = speed; t.Max = max; t.Wall = wall; t.Wait = wait; t.Size = size;
        t.Traveled = 0f;
        t.Live = true;
        t.Gen++;
        t.Tf.rotation = FxMath.RotZ(FxMath.Atan2(dy, dx) * (180f / MathF.PI));
        t.Tf.localScale = FxMath.V3(TracerLen * size, TracerWidth * size / 0.125f, 1f);
        t.Go.SetActive(wait <= 0f);
        if (wait <= 0f) t.Tf.position = FxMath.V3(t.X, t.Y, -5f);
        Tracers.Add(t);
        return t;
    }

    // 人に当たった弾を消す (着弾は出さない)
    internal static void Stop(Tracer t, int gen)
    {
        if (t == null || !t.Live || t.Gen != gen) return;
        t.Live = false;
    }

    // ---- 刀で受けた弾 ----

    // サムライの刀に当たった弾 (全員の端末): 弾の来た方へ散る火花と白い瞬き。弾痕は残さない
    internal static void Deflect(float x, float y, float dx, float dy)
    {
        if (!SparksReady() || Parts.Count >= MaxParts) return;
        float z = y / 1000f - 0.03f;
        float back = FxMath.Atan2(-dy, -dx);
        for (int i = 0; i < 4; i++)
        {
            float a = back + FxMath.Range(-1.1f, 1.1f);
            float v = FxMath.Range(3f, 5.5f);
            Spawn(Kind.Spark, x, y, z - 0.0001f, FxMath.Cos(a) * v, FxMath.Sin(a) * v, 0.13f, 0.05f, FxMath.Range(0.12f, 0.22f), Terrain.DebrisArt.Spark, a * (180f / MathF.PI));
        }
        Spawn(Kind.Flash, x, y, z - 0.0002f, 0f, 0f, 0.16f, 0.26f, 0.05f, _flash, FxMath.Range(0f, 360f));
    }

    // ---- 斬られた機関銃 ----

    private sealed class Half
    {
        public GameObject Go;
        public Transform Tf;
        public Mesh Mesh;
        public float X, Y, Z, Vx, Vy, Spin, Rot, Floor, Start;
        public bool Landed;
    }

    private static readonly List<Half> Halves = new();   // 落ちている途中
    private static readonly List<Half> Wrecks = new();   // 床に落ちて残っている残骸 (試合の終わりまで)
    private static Material _halfMat;
    private const int MaxWrecks = 24;                    // これを超えたら古い残骸から片付ける

    // 居合で斬られた (全員の端末): 銃身の途中で 2 つに割れ、銃口の側は前へ回りながら飛び、握りの側は足元へ落ちる
    internal static void BreakGun(Gun g)
    {
        if (g == null) return;
        if (g.Shown && g.Sr && g.Sr.sprite)
        {
            float now = Time.time;
            float cs = FxMath.Cos(g.YawRad), sn = FxMath.Sin(g.YawRad) * Squash;
            float cx = g.Gx + cs * MuzzleLen * 0.45f, cy = g.Gy + sn * MuzzleLen * 0.45f;
            float feet = g.Owner ? g.Owner.transform.position.y - BodyToFeet : g.Gy - 0.4f;
            for (int side = -1; side <= 1; side += 2)
            {
                var mesh = FxMeshCut.Cut(g.Sr, cx, cy, new[] { new FxMeshCut.Plane(cs * side, sn * side, 0f) }, 1, null, "MrpGatlingHalf");
                if (!mesh) continue;
                var go = new GameObject("MrpGatlingHalf");
                Under(go);
                go.AddComponent<MeshFilter>().mesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = HalfMat(g.Sr);
                bool front = side > 0;
                var h = new Half
                {
                    Go = go, Tf = go.transform, Mesh = mesh, X = cx, Y = cy, Z = g.Pz, Start = now,
                    Vx = front ? cs * FxMath.Range(2.2f, 2.8f) : -cs * 0.4f, Vy = front ? 2.4f : 1.2f,
                    Spin = (front ? 1f : -1f) * FxMath.Range(360f, 620f), Floor = feet + (front ? FxMath.Range(-0.1f, 0.15f) : 0.05f),
                };
                h.Tf.position = FxMath.V3(cx, cy, g.Pz);
                Halves.Add(h);
            }
            // 切り口の火花
            for (int i = 0; i < 8 && Parts.Count < MaxParts; i++)
            {
                float a = FxMath.Range(0f, 2f * MathF.PI), v = FxMath.Range(2f, 5f);
                Spawn(Kind.Spark, cx, cy, g.Pz - 0.0003f, FxMath.Cos(a) * v, FxMath.Sin(a) * v, 0.14f, 0.05f, FxMath.Range(0.2f, 0.35f), Terrain.DebrisArt.Spark, a * (180f / MathF.PI));
            }
            if (Parts.Count < MaxParts) Spawn(Kind.Flash, cx, cy, g.Pz - 0.0004f, 0f, 0f, 0.3f, 0.5f, 0.08f, _flash, FxMath.Range(0f, 360f));
            if (g.Owner && g.Owner.Visible) GunSound.Break(cx, cy);
        }
        RemoveGun(g, quiet: true);
    }

    private static Material HalfMat(SpriteRenderer sr)
    {
        if (_halfMat) return _halfMat;
        var shader = Shader.Find("Sprites/Default");
        _halfMat = shader ? new Material(shader) : new Material(sr.sharedMaterial);
        _halfMat.mainTexture = sr.sprite.texture;
        return _halfMat;
    }

    // 落ちて床で跳ね、止まったら残骸として試合の終わりまで床に残す (止まった物は毎フレーム触らない)
    private static void TickHalves(float now, float dt)
    {
        for (int i = Halves.Count - 1; i >= 0; i--)
        {
            var h = Halves[i];
            if (!h.Go)
            {
                if (h.Mesh) Object.Destroy(h.Mesh);
                Halves.RemoveAt(i);
                continue;
            }
            h.Vy -= 9f * dt;
            h.X += h.Vx * dt;
            h.Y += h.Vy * dt;
            h.Rot += h.Spin * dt;
            if (h.Y < h.Floor && h.Vy < 0f)
            {
                h.Y = h.Floor;
                if (h.Vy > -1.5f) h.Landed = true;
                else { h.Vy = -h.Vy * 0.3f; h.Vx *= 0.5f; h.Spin *= 0.3f; }
            }
            h.Tf.position = FxMath.V3(h.X, h.Y, h.Landed ? h.Floor / 1000f + 0.0005f : h.Z);
            h.Tf.rotation = FxMath.RotZ(h.Rot);
            if (!h.Landed) continue;
            Halves.RemoveAt(i);
            if (Wrecks.Count >= MaxWrecks)
            {
                var old = Wrecks[0];
                if (old.Go) Object.Destroy(old.Go);
                if (old.Mesh) Object.Destroy(old.Mesh);
                Wrecks.RemoveAt(0);
            }
            Wrecks.Add(h);
        }
    }

    // ---- 着弾 ----

    // 壁に当たった (全員の端末)。火花 3 つ・煙 1 つ・小さな閃光・弾痕
    internal static void Impact(float x, float y, float dx, float dy)
    {
        if (!Ready()) return;
        GunSound.Impact(x, y, !Impostor.TriggerHappy.PierceWalls && Impostor.TriggerHappy.Ricochets > 0);
        float z = y / 1000f - 0.02f;
        float back = FxMath.Atan2(-dy, -dx);
        if (Parts.Count < MaxParts)
        {
            for (int i = 0; i < SparkAngles.Length; i++)
            {
                float a = back + SparkAngles[i] + FxMath.Range(-0.35f, 0.35f);
                float v = FxMath.Range(2.5f, 4f);
                Spawn(Kind.Spark, x, y, z - 0.0001f, FxMath.Cos(a) * v, FxMath.Sin(a) * v, 0.11f, 0.05f, FxMath.Range(0.14f, 0.24f), Terrain.DebrisArt.Spark, a * (180f / MathF.PI));
            }
            Spawn(Kind.Flash, x, y, z - 0.0002f, 0f, 0f, 0.12f, 0.2f, 0.06f, _flash, back * (180f / MathF.PI) + FxMath.Range(-25f, 25f));
            Spawn(Kind.Smoke, x, y, z, -dx * 0.3f, -dy * 0.3f + 0.25f, 0.1f, 0.32f, 0.45f, Terrain.DebrisArt.Puff, FxMath.Range(0f, 360f));
        }
        if (_holes >= MaxHoles) RecycleOldestHole();
        Spawn(Kind.Hole, x - dx * 0.04f, y - dy * 0.04f, z + 0.0003f, 0f, 0f, FxMath.Range(0.07f, 0.1f), 0f, HoldSeconds + FadeSeconds, _hole, FxMath.Range(0f, 360f));
        _holes++;
    }

    // 人に当たった (全員の端末・見えている人だけ)。x, y = 当たった所・dx, dy = 弾の向き・feet = その人の足元の高さ。
    // 当たった所に赤黒い血煙。弾の抜ける向き (と少し手前) へ血の粒が飛び、足元の床に落ちて跡になる
    internal static void BodyHit(float x, float y, float dx, float dy, float feet, PlayerControl who, bool flinch = true)
    {
        if (!Ready() || !who) return;
        byte id = who.PlayerId;
        GunSound.Flesh(x, y);
        if (flinch) Flinch(who, dx, dy);
        float now = Time.time;
        if (now - BodyAt[id] < BodyGap) return;
        BodyAt[id] = now;
        float z = (feet + BodyToFeet) / 1000f - 0.0006f; // その人の体のすぐ手前
        if (Parts.Count + 5 >= MaxParts) return;
        // 血の色はその人のクルーの色 (血煙と粒は体の色・床の跡は影の色に寄せて暗く)
        if (now - BloodAt[id] > 1f) // 色は 1 秒に 1 回だけ読み直す (変身・色の変更)
        {
            BloodAt[id] = now;
            Blood(who, out BloodR[id], out BloodG[id], out BloodB[id]);
        }
        float br = BloodR[id], bg = BloodG[id], bb = BloodB[id];
        var mist = Spawn(Kind.Mist, x + dx * 0.03f, y + dy * 0.03f, z, dx * 0.5f, dy * 0.5f, 0.06f, 0.17f, 0.28f, Terrain.DebrisArt.Puff, FxMath.Range(0f, 360f));
        mist.Sr.color = FxMath.Rgba(br, bg, bb, 0f);
        mist.Seed = id;
        float back = FxMath.Atan2(dy, dx);
        for (int i = 0; i < 2; i++)
        {
            // 多くは弾の抜ける向きへ、ときどき撃たれた側へ跳ねる
            bool fwd = i == 0 || FxMath.Range(0f, 1f) < 0.6f;
            float a = (fwd ? back : back + MathF.PI) + FxMath.Range(-0.5f, 0.5f);
            float v = FxMath.Range(1f, 2.2f) * (fwd ? 1f : 0.5f);
            var d = Spawn(Kind.Drop, x, y, z - 0.0001f, FxMath.Cos(a) * v, FxMath.Sin(a) * v + FxMath.Range(0.3f, 0.9f), 0.03f, 0.03f, 1.2f, _drop, 0f);
            d.Floor = feet + FxMath.Range(-0.12f, 0.08f);
            d.Turn = a * (180f / MathF.PI); // 床に落ちた跡は飛んだ向きに伸びる
            d.Sr.color = FxMath.Rgba(br * 0.85f, bg * 0.85f, bb * 0.85f, 1f);
            d.Seed = id;
        }
    }

    // クルーの色 (体の色と影の色の間・少し暗く)
    private static void Blood(PlayerControl who, out float r, out float g, out float b)
    {
        r = 0.45f; g = 0.03f; b = 0.04f;
        var data = who.Data;
        if (data == null) return;
        int c = ShownColor(who);
        var body = Palette.PlayerColors;
        var shade = Palette.ShadowColors;
        if (c < 0 || c >= body.Length || c >= shade.Length) return;
        Color32 m = body[c], d = shade[c];
        r = (m.r * 0.55f + d.r * 0.45f) / 255f;
        g = (m.g * 0.55f + d.g * 0.45f) / 255f;
        b = (m.b * 0.55f + d.b * 0.45f) / 255f;
    }

    // ---- 撃たれてのけぞる (見た目だけ・体と着せ替えの絵を弾の向きへ押して少し傾け、すぐ戻す) ----
    // 体の絵 (BodyForms) と着せ替え (Cosmetics) は人の下の別々の子なので両方を動かす。人そのものの位置は通信で揃うので触らない。
    // 同じ絵を動かす演出 (壁に掴まる・決闘で転がる等) があるので、元の位置を覚えて書き戻さず、前のフレームに足した分だけを差し替える

    private sealed class Jolt
    {
        public PlayerControl Who;
        public Transform Body, Cos;
        public float Ox, Oy, Ang;    // 今足している分
        public float Dx, Dy, Amt;
    }

    private static readonly List<Jolt> Jolts = new();
    private const float JoltPush = 0.07f, JoltTilt = 7f, JoltBack = 10f; // 1 発で押される長さ・傾く角度 (度)・戻る速さ (1/秒)

    private static void Flinch(PlayerControl who, float dx, float dy)
    {
        byte id = who.PlayerId;
        EmoteArt.Stop(id); // 撃たれたらエモートをやめてのけぞる (体の位置を書く物を重ねない)
        // 体を別の演出が動かしている間はのけぞらせない
        if (Terrain.CrewBrace.Posed(id) || Terrain.CrewGrip.Flying(id) || DuelTumble.Posing(id)) return;
        Jolt j = null;
        for (int i = 0; i < Jolts.Count; i++) if (ReferenceEquals(Jolts[i].Who, who)) { j = Jolts[i]; break; }
        if (j == null)
        {
            var body = who.transform.Find("BodyForms");
            var cos = who.cosmetics ? who.cosmetics.transform : null;
            if (!body && !cos) return;
            j = new Jolt { Who = who, Body = body, Cos = cos };
            Jolts.Add(j);
        }
        j.Dx = dx; j.Dy = dy;
        j.Amt = 1f; // 当たるたびに押し直す (連射の間は押されては戻りかけるのを繰り返す)
    }

    private static void TickJolts(float dt)
    {
        for (int i = Jolts.Count - 1; i >= 0; i--)
        {
            var j = Jolts[i];
            j.Amt -= JoltBack * dt;
            if (j.Amt <= 0f || !j.Who || j.Who.Data == null || j.Who.Data.IsDead)
            {
                Shift(j, 0f, 0f, 0f);
                Jolts.RemoveAt(i);
                continue;
            }
            float k = j.Amt * j.Amt;
            // 床は斜めに見えるので縦は縮める・押された向きへ上体が傾く (右へ押されたら時計回り)
            Shift(j, j.Dx * JoltPush * k, j.Dy * JoltPush * k * 0.6f, -j.Dx * JoltTilt * k);
        }
    }

    // 足している分を (ox, oy, ang) に差し替える
    private static void Shift(Jolt j, float ox, float oy, float ang)
    {
        float mx = ox - j.Ox, my = oy - j.Oy, ma = ang - j.Ang;
        j.Ox = ox; j.Oy = oy; j.Ang = ang;
        if (mx == 0f && my == 0f && ma == 0f) return;
        var turn = FxMath.RotZ(ma);
        for (int n = 0; n < 2; n++)
        {
            var tf = n == 0 ? j.Body : j.Cos;
            if (!tf) continue;
            var p = tf.localPosition;
            tf.localPosition = FxMath.V3(p.x + mx, p.y + my, p.z);
            if (ma != 0f) tf.localRotation = tf.localRotation * turn;
        }
    }

    // 別の演出がこの人の体を動かし始める直前: この人に足した分を外す (向こうが控える元の姿を汚さない)
    internal static void ReleaseJolt(PlayerControl who)
    {
        for (int i = Jolts.Count - 1; i >= 0; i--)
        {
            var j = Jolts[i];
            if (!ReferenceEquals(j.Who, who)) continue;
            if (j.Who) Shift(j, 0f, 0f, 0f);
            Jolts.RemoveAt(i);
        }
    }

    // 時戻しの逆再生・船が替わる時: 足した分を全部外す
    private static void ReleaseJolts()
    {
        foreach (var j in Jolts) if (j.Who) Shift(j, 0f, 0f, 0f);
        Jolts.Clear();
    }

    // 壁が撃ち抜かれた: 抜けた所に残っていた弾痕を消す (宙に浮いて見えないように)
    internal static int HoleCount => _holes; // 確認用

    internal static void ClearHoles(float x, float y, float r)
    {
        float r2 = r * r;
        for (int i = Parts.Count - 1; i >= 0; i--)
        {
            var p = Parts[i];
            if (p.Kind != Kind.Hole) continue;
            float ex = p.X - x, ey = p.Y - y;
            if (ex * ex + ey * ey < r2) Free(i);
        }
    }

    private static void RecycleOldestStain()
    {
        for (int i = 0; i < Parts.Count; i++)
        {
            if (Parts[i].Kind != Kind.Stain) continue;
            Free(i);
            return;
        }
    }

    private static Part Spawn(Kind kind, float x, float y, float z, float vx, float vy, float s0, float s1, float life, Sprite art, float rot)
    {
        var p = PartPool.Count > 0 ? PartPool.Pop() : null;
        if (p == null)
        {
            var go = new GameObject("MrpGatlingBit");
            Under(go);
            p = new Part { Go = go, Tf = go.transform, Sr = go.AddComponent<SpriteRenderer>() };
        }
        if (!ReferenceEquals(p.Art, art)) { p.Art = art; p.Sr.sprite = art; }
        p.Kind = kind;
        p.Rot = 0f;
        p.Start = Time.time;
        p.Life = life;
        p.X = x; p.Y = y; p.Z = z; p.Vx = vx; p.Vy = vy; p.S0 = s0; p.S1 = s1;
        p.Tf.rotation = FxMath.RotZ(rot);
        p.Tf.position = FxMath.V3(x, y, z);
        p.Tf.localScale = FxMath.V3(s0, s0, 1f);
        p.Go.SetActive(true);
        Parts.Add(p);
        return p;
    }

    private static void RecycleOldestHole()
    {
        for (int i = 0; i < Parts.Count; i++)
        {
            if (Parts[i].Kind != Kind.Hole) continue;
            Free(i);
            return;
        }
    }

    private static void Free(int i)
    {
        var p = Parts[i];
        if (p.Kind == Kind.Hole) _holes--;
        else if (p.Kind == Kind.Stain) _stains--;
        p.Go.SetActive(false);
        PartPool.Push(p);
        Parts.RemoveAt(i);
    }

    // ---- 毎フレーム ----

    internal static void Tick()
    {
        if (Guns.Count == 0 && Tracers.Count == 0 && Parts.Count == 0 && Halves.Count == 0 && Wrecks.Count == 0 && Jolts.Count == 0) return;
        if (GameClock.ShipGen != _shipGen) { Forget(); return; }
        if (RewindPlayback.Active) { if (Jolts.Count > 0) ReleaseJolts(); return; } // 逆再生の間は止める (見えるのは録画の逆再生)
        float now = Time.time, dt = Time.deltaTime;
        if (Halves.Count > 0) TickHalves(now, dt);
        for (int i = Guns.Count - 1; i >= 0; i--)
        {
            var g = Guns[i];
            if (!g.Owner) { RemoveGun(g); continue; }
            if (now >= g.NextColorCheck) RecolorHands(g, now);
            Place(g, now, dt);
        }
        TickTracers(dt);
        TickParts(now, dt);
        if (Jolts.Count > 0) TickJolts(dt);
    }

    // 今この画面で体に塗られている色 (変身・カモフラ・立ち合いの外から見た影・暗視カメラの間はその色)。手の色から正体が分からないように
    internal static int ShownColor(PlayerControl p)
    {
        var data = p ? p.Data : null;
        if (data == null) return 0;
        if (p.cosmetics) return p.cosmetics.ColorId;
        var cur = p.CurrentOutfit;
        return cur != null ? cur.ColorId : data.DefaultOutfit.ColorId;
    }

    // 構えている間に変身・カモフラで服の色が変わったら手も塗り直す (毎フレームは読まない)
    private static void RecolorHands(Gun g, float now)
    {
        g.NextColorCheck = now + 0.25f;
        int c = ShownColor(g.Owner);
        if (c == g.HandColor) return;
        g.HandColor = c;
        if (g.HandRearSr) PlayerMaterial.SetColors(c, g.HandRearSr);
        if (g.HandTopSr) PlayerMaterial.SetColors(c, g.HandTopSr);
    }

    private static void TickTracers(float dt)
    {
        for (int i = Tracers.Count - 1; i >= 0; i--)
        {
            var t = Tracers[i];
            if (!t.Live) { Recycle(i); continue; }
            if (t.Wait > 0f)
            {
                t.Wait -= dt;
                if (t.Wait > 0f) continue;
                t.Go.SetActive(true);
            }
            float step = t.Speed * dt;
            t.Traveled += step;
            if (t.Traveled >= t.Max)
            {
                if (t.Wall) Impact(t.X + t.Dx * (t.Max - t.Traveled + step), t.Y + t.Dy * (t.Max - t.Traveled + step), t.Dx, t.Dy);
                Recycle(i);
                continue;
            }
            t.X += t.Dx * step;
            t.Y += t.Dy * step;
            t.Tf.position = FxMath.V3(t.X, t.Y, -5f);
        }
    }

    private static void Recycle(int i)
    {
        var t = Tracers[i];
        t.Live = false;
        t.Gen++;
        t.Go.SetActive(false);
        TracerPool.Push(t);
        Tracers.RemoveAt(i);
    }

    private static void TickParts(float now, float dt)
    {
        for (int i = Parts.Count - 1; i >= 0; i--)
        {
            var p = Parts[i];
            float f = (now - p.Start) / p.Life;
            if (f >= 1f) { Free(i); continue; }
            switch (p.Kind)
            {
                case Kind.Spark:
                {
                    float drag = 1f - f * 0.5f;
                    p.X += p.Vx * dt * drag;
                    p.Y += p.Vy * dt * drag;
                    float s = p.S0 + (p.S1 - p.S0) * f;
                    p.Tf.position = FxMath.V3(p.X, p.Y, p.Z);
                    p.Tf.localScale = FxMath.V3(s, s, 1f);
                    p.Sr.color = FxMath.Rgba(1f, 0.9f - 0.4f * f, 0.45f - 0.3f * f, 1f - f * f);
                    break;
                }
                case Kind.Smoke:
                {
                    p.X += p.Vx * dt;
                    p.Y += p.Vy * dt;
                    float e = 1f - (1f - f) * (1f - f);
                    float s = p.S0 + (p.S1 - p.S0) * e;
                    p.Tf.position = FxMath.V3(p.X, p.Y, p.Z);
                    p.Tf.localScale = FxMath.V3(s, s, 1f);
                    float dense = p.Rot > 0f ? p.Rot : 0.55f; // 銃口の煙は薄い (Rot に濃さを入れてある)
                    p.Sr.color = FxMath.Rgba(0.8f, 0.8f, 0.8f, dense * (1f - f));
                    break;
                }
                case Kind.Haze:
                case Kind.Wisp:
                {
                    float age = now - p.Start;
                    // 噴き出しは空気で急に止まり、そのあと浮いて横に揺れる
                    if (p.Drag > 0f)
                    {
                        float k = FxMath.Exp(-p.Drag * dt);
                        p.Vx *= k; p.Vy *= k;
                    }
                    float sway = FxMath.Sin(age * (p.Kind == Kind.Wisp ? 5f : 1.6f) + p.Seed) * (p.Kind == Kind.Wisp ? 0.12f : 0.05f);
                    p.X += (p.Vx + sway) * dt;
                    p.Y += (p.Vy + p.Rise * FxMath.Min(1f, age * 2f)) * dt;
                    p.Rot += p.Turn * dt;
                    float e = 1f - (1f - f) * (1f - f) * (1f - f);
                    float s = p.S0 + (p.S1 - p.S0) * e;
                    p.Tf.position = FxMath.V3(p.X, p.Y, p.Z);
                    p.Tf.localScale = FxMath.V3(s, s * 0.9f, 1f);
                    // 回りと色はゆっくり変わるので、粒ごとに 1 フレームおきに書く
                    if (((Time.frameCount + i) & 1) != 0) break;
                    p.Tf.rotation = FxMath.RotZ(p.Rot);
                    // 生まれた直後は火の光で暖かい色・すぐ灰色へ。すっと濃くなり、ゆっくり薄れる。
                    // 明るい床でも見えるよう中くらいの灰色 (広がるほど明るく薄く)
                    float warm = FxMath.Max(0f, 1f - age * 12f);
                    float a = p.Alpha * FxMath.Min(1f, f * 14f) * (1f - f) * (1f - f * 0.5f);
                    float gr = 0.46f + 0.16f * f;
                    p.Sr.color = FxMath.Rgba(gr + 0.24f * warm, gr + 0.14f * warm, gr + 0.02f, a);
                    break;
                }
                case Kind.Flash:
                {
                    float s = p.S0 + (p.S1 - p.S0) * f;
                    p.Tf.localScale = FxMath.V3(s, s, 1f);
                    p.Sr.color = FxMath.Rgba(1f, 0.95f, 0.7f, 1f - f);
                    break;
                }
                case Kind.Mist:
                {
                    // 血煙: すぐ広がって止まり、薄れる
                    float e = 1f - (1f - f) * (1f - f);
                    float k = 1f - f;
                    p.X += p.Vx * dt * k;
                    p.Y += p.Vy * dt * k;
                    float s = p.S0 + (p.S1 - p.S0) * e;
                    p.Tf.position = FxMath.V3(p.X, p.Y, p.Z);
                    p.Tf.localScale = FxMath.V3(s, s, 1f);
                    int bi = (int)p.Seed;
                    p.Sr.color = FxMath.Rgba(BloodR[bi], BloodG[bi], BloodB[bi], 0.7f * FxMath.Min(1f, f * 10f) * (1f - f));
                    break;
                }
                case Kind.Drop:
                {
                    // 血の粒: 重さで落ち、足元の床で跡になる
                    p.Vy -= 7f * dt;
                    p.X += p.Vx * dt;
                    p.Y += p.Vy * dt;
                    if (p.Y < p.Floor && p.Vy < 0f)
                    {
                        if (_stains >= MaxStains) RecycleOldestStain();
                        p.Kind = Kind.Stain;
                        p.Start = now;
                        p.Life = StainHold + StainFade;
                        p.Y = p.Floor;
                        if (!ReferenceEquals(p.Art, _stain)) { p.Art = _stain; p.Sr.sprite = _stain; }
                        // 速く飛んだ粒ほど長く伸びる (しずくの頭が飛んだ向きの先)
                        float sp = FxMath.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy);
                        float sz = FxMath.Range(0.035f, 0.06f);
                        p.Tf.position = FxMath.V3(p.X, p.Y, p.Floor / 1000f + 0.0004f);
                        p.Tf.localScale = FxMath.V3(sz * (1.2f + 0.25f * sp), sz * 0.75f, 1f);
                        p.Tf.rotation = FxMath.RotZ(p.Turn);
                        int si = (int)p.Seed;
                        p.Sr.color = FxMath.Rgba(BloodR[si] * 0.7f, BloodG[si] * 0.7f, BloodB[si] * 0.7f, 0.85f);
                        p.S0 = BloodR[si] * 0.7f; p.S1 = BloodG[si] * 0.7f; p.Alpha = BloodB[si] * 0.7f; // 乾いていく色の元
                        _stains++;
                        break;
                    }
                    p.Tf.position = FxMath.V3(p.X, p.Y, p.Z);
                    break;
                }
                case Kind.Stain:
                {
                    // 床の血の跡: しばらく濃いまま残り、乾いて暗くなりながら薄れる
                    float t = now - p.Start;
                    if (t < StainHold) break;
                    float u = (t - StainHold) / StainFade;
                    if (((Time.frameCount + i) & 3) != 0) break;
                    float dry = 1f - 0.35f * u;
                    p.Sr.color = FxMath.Rgba(p.S0 * dry, p.S1 * dry, p.Alpha * dry, 0.85f * (1f - u));
                    break;
                }
                case Kind.Case:
                {
                    // 重さで落ち、足元の床で 1 回だけ跳ねて止まる・最後に薄れる
                    p.Vy -= 7f * dt;
                    p.X += p.Vx * dt;
                    p.Y += p.Vy * dt;
                    if (p.Y < p.Floor && p.Vy < 0f)
                    {
                        p.Y = p.Floor;
                        if (p.Bounced) { p.Vx = p.Vy = 0f; p.Turn = 0f; }
                        else { p.Bounced = true; p.Vy = -p.Vy * 0.35f; p.Vx *= 0.5f; p.Turn *= 0.4f; GunSound.Case(p.X, p.Y); }
                    }
                    p.Rot += p.Turn * dt;
                    p.Tf.position = FxMath.V3(p.X, p.Y, p.Bounced ? p.Floor / 1000f + 0.0004f : p.Z);
                    p.Tf.rotation = FxMath.RotZ(p.Rot);
                    if (f > 0.7f) p.Sr.color = FxMath.Rgba(1f, 1f, 1f, (1f - f) / 0.3f);
                    else if (now - p.Start < dt * 1.5f) p.Sr.color = FxMath.Rgba(1f, 1f, 1f, 1f);
                    break;
                }
                default:
                {
                    // 弾痕は濃いまましばらく残ってから薄れる (色は薄れ始めてから書く)
                    float t = now - p.Start;
                    if (t < HoldSeconds)
                    {
                        if (t < dt * 1.5f) p.Sr.color = FxMath.Rgba(1f, 1f, 1f, 0.9f);
                        break;
                    }
                    p.Sr.color = FxMath.Rgba(1f, 1f, 1f, 0.9f * (1f - (t - HoldSeconds) / FadeSeconds));
                    break;
                }
            }
        }
    }

    // 船が替わった: 物は船と一緒に消えているので、一覧だけ捨てる
    private static void Forget()
    {
        _shipGen = GameClock.ShipGen;
        ReleaseJolts();
        Guns.Clear();
        Array.Clear(BloodAt, 0, BloodAt.Length);
        Tracers.Clear();
        TracerPool.Clear();
        Parts.Clear();
        PartPool.Clear();
        foreach (var h in Halves) if (h.Mesh) Object.Destroy(h.Mesh);
        foreach (var h in Wrecks) if (h.Mesh) Object.Destroy(h.Mesh);
        Halves.Clear();
        Wrecks.Clear();
        _holes = 0;
    }

    // ---- 小物 ----

    private static void Under(GameObject go) => FxRoot.AttachStraight(go); // 時戻しの逆再生に映る置き場

    // 画面の上の向き (度) → 床の上の向き (度)。画面の縦は床の奥行きが縮んだ物なので伸ばして戻す
    private static float YawOf(float screenDeg)
    {
        float r = screenDeg * (MathF.PI / 180f);
        return FxMath.Atan2(FxMath.Sin(r) / Squash, FxMath.Cos(r)) * (180f / MathF.PI);
    }

    // 弾かれた火花だけの用意。機関銃の大きな絵は読まない (機関銃のいない試合で、最初の火花の時に 1 秒近く固まる)
    private static bool SparksReady()
    {
        if (GameClock.ShipGen != _shipGen) Forget();
        if (!_flash) _flash = MakeMuzzleFlash();
        return _flash;
    }

    private static bool Ready()
    {
        if (GameClock.ShipGen != _shipGen) Forget();
        if (Frames[0] && _flash) return true;
        if (_searched) return false;
        _searched = true;
        if (!_flash) _flash = MakeMuzzleFlash();
        var atlas = ButtonIcons.Load("th_gatling3d", Ppu, FxMath.V2(0.5f, 0.5f));
        var tex = atlas ? atlas.texture : null;
        if (tex)
        {
            int rows = tex.height / Cell;
            for (int k = 0; k < Frames.Length; k++)
            {
                float x = (k % Cols) * Cell, y = (rows - 1 - k / Cols) * Cell; // 絵の行は上から・テクスチャの y は下から
                Frames[k] = Sprite.Create(tex, new Rect(x, y, Cell, Cell), FxMath.V2(0.5f, 0.5f), Ppu);
                Frames[k].name = "MrpGatling" + k;
                Frames[k].hideFlags = HideFlags.DontUnloadUnusedAsset; // メニューへ戻る時の片付けで消えると、探し直さないので二度と出ない
            }
        }
        _tracer = MakeTracer();
        _hole = MakeHole();
        _case = MakeCase();
        _drop = FxSprites.Rect(12, 12, FxSprites.Dot, "MrpGatlingDrop");
        _stain = MakeStain();
        if (!Frames[0] || !_flash) Plugin.Logger.LogWarning("gatling fx: art not found");
        return Frames[0] && _flash;
    }

    // 弾の筋: 横 64 × 縦 8。後ろ (左) は透明・先 (右) ほど明るい白い芯と黄色の縁。幅 1 単位 = 64 px (縦 0.125)・中心が先
    private static unsafe Sprite MakeTracer()
    {
        const int w = 64, h = 8;
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float u = (x + 0.5f) / w, v = MathF.Abs((y + 0.5f) / h * 2f - 1f);
            float a = u * u * MathF.Max(0f, 1f - v * v);
            float core = MathF.Max(0f, 1f - v * 2.2f);
            int i = (y * w + x) * 4;
            px[i] = 255;
            px[i + 1] = (byte)(200 + 55 * core);
            px[i + 2] = (byte)(90 + 165 * core);
            px[i + 3] = (byte)(255 * a);
        }
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "MrpGatlingTracer", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        fixed (byte* p = px) tex.LoadRawTextureData((IntPtr)p, px.Length);
        tex.Apply(false, true);
        var sp = Sprite.Create(tex, new Rect(0, 0, w, h), FxMath.V2(1f, 0.5f), w);
        sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return sp;
    }

    // 銃口の炎: 撃つ向き (右) へ細く伸びる炎。根元は白く熱い芯、先へ黄から橙へ抜けて消える。
    // 横 96 × 縦 48・1 単位 = 100 px・原点は根元 (左の端の真ん中)
    private static unsafe Sprite MakeMuzzleFlash()
    {
        const int w = 96, h = 48;
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            float u = (x + 0.5f) / w, v = MathF.Abs((y + 0.5f) / h * 2f - 1f);
            // 太さ: 根元で少し膨らみ、先へ細る
            float wid = 0.16f + 0.62f * MathF.Sqrt(u) * MathF.Pow(1f - u, 0.9f);
            float d = v / wid;
            if (d >= 1f) continue;
            float body = MathF.Pow(1f - d, 1.4f) * MathF.Pow(1f - u, 0.55f);
            float core = MathF.Max(0f, 1f - d * 1.9f) * MathF.Max(0f, 1f - u * 2.4f);
            // 根元の丸い光
            float bx = u * 4f, glow = MathF.Max(0f, 1f - MathF.Sqrt(bx * bx + v * v * 1.2f));
            float a = MathF.Min(1f, body + glow * 0.8f);
            float hot = MathF.Min(1f, core + glow * 0.6f);
            int i = (y * w + x) * 4;
            px[i] = 255;
            px[i + 1] = (byte)(140 + 115 * MathF.Min(1f, hot + (1f - u) * 0.35f));
            px[i + 2] = (byte)(40 + 215 * hot);
            px[i + 3] = (byte)(255 * a);
        }
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "MrpGatlingFlash", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        fixed (byte* p = px) tex.LoadRawTextureData((IntPtr)p, px.Length);
        tex.Apply(false, true);
        var sp = Sprite.Create(tex, new Rect(0, 0, w, h), FxMath.V2(0f, 0.5f), 100f);
        sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return sp;
    }

    // 薬莢: 真鍮の小さな筒 (横 10 × 縦 4・縁は暗い真鍮・上に照り)。1 単位 = 100 px
    private static unsafe Sprite MakeCase()
    {
        const int w = 10, h = 4;
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            bool edge = x == 0 || x == w - 1 || y == 0 || y == h - 1;
            int i = (y * w + x) * 4;
            byte r = 222, g = 174, b = 72;
            if (edge) { r = 120; g = 84; b = 28; }
            else if (y == h - 2) { r = 255; g = 226; b = 140; }
            px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = 255;
        }
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
        {
            name = "MrpGatlingCase", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point, hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        fixed (byte* p = px) tex.LoadRawTextureData((IntPtr)p, px.Length);
        tex.Apply(false, true);
        var sp = Sprite.Create(tex, new Rect(0, 0, w, h), FxMath.V2(0.5f, 0.5f), 100f);
        sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return sp;
    }

    // 床の血の跡: 飛んできた向き (右) へ伸びたしずく。頭は丸く太く、尾は細る。縁が少し濃い (乾く時に縁へ寄る)。
    // 横 32 × 縦 16 (高さ 1 単位)
    private static Sprite MakeStain() => FxSprites.Rect(32, 16, (x, y) =>
    {
        float u = x * 2f;                                   // -1 (尾) 〜 1 (頭)
        float half = u > 0.35f ? FxMath.Sqrt(FxMath.Max(0f, 1f - ((u - 0.35f) / 0.65f) * ((u - 0.35f) / 0.65f))) * 0.42f
                               : 0.42f * FxMath.Clamp01((u + 1f) / 1.35f) * FxMath.Clamp01((u + 1f) / 1.35f);
        float d = FxMath.Abs(y) - half;
        float a = FxMath.Clamp01(-d / 0.05f);
        float rim = 1f - FxMath.Clamp01(-d / 0.12f) * 0.25f;
        return a * rim;
    }, "MrpGatlingStain");

    // 弾痕: 黒い穴と、焦げた縁 (16 四方・1 単位 = 16 px)
    private static unsafe Sprite MakeHole()
    {
        const int n = 16;
        var px = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            float u = (x + 0.5f) / n * 2f - 1f, v = (y + 0.5f) / n * 2f - 1f;
            float d = MathF.Sqrt(u * u + v * v);
            if (d > 1f) continue;
            int i = (y * n + x) * 4;
            byte g = d < 0.45f ? (byte)18 : (byte)52;
            px[i] = g; px[i + 1] = g; px[i + 2] = (byte)(g + 4);
            px[i + 3] = (byte)(d < 0.45f ? 255 : 255 * (1f - (d - 0.45f) / 0.55f) * 0.8f);
        }
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, false)
        {
            name = "MrpGatlingHole", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        fixed (byte* p = px) tex.LoadRawTextureData((IntPtr)p, px.Length);
        tex.Apply(false, true);
        var sp = Sprite.Create(tex, new Rect(0, 0, n, n), FxMath.V2(0.5f, 0.5f), n);
        sp.hideFlags = HideFlags.DontUnloadUnusedAsset;
        return sp;
    }
}
