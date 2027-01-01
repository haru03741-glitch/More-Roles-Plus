using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号のギミック。
//   滑車 = 天空の湯から滝壺の湯へ綱で滑り降りる (上りは遅い)。握り棒は 2 つで、片方が下りるともう片方が上がる = どちらの端にも必ずある
//   列車 = 下の階の通路を西の端からホテルの奥まで結ぶ、3 両のお膳の列車。2 本が両端から同時に出て、途中ですれ違う。
//          発車の鐘が鳴っている間は誰でも乗れる。走っている列車に当たった人は、脇へはねられて転ぶ。
//          機関室には踏切があり、列車が来る前に提灯と鐘で知らせる。
//          閉じた区画があれば、その手前の駅で折り返す
//   蒸気の栓 = ひねると機関区画が湯気で見えなくなる
//   湯の栓 = 鎖を引くと大湯の湯が抜け、底の穴から下の階の釜場へ滑り下りられる。しばらくすると湯が戻る
//   床の穴 = 大ホールの床で爆発が起きると穴が開き、踏んだ人は真下の階へ落ちる。泡がふくらんでふさぐ
// 使うのは全部本編のはしご (Ladder と RpcClimbLadder) に番号を足した物で、新しい通信は無い。受けた全員の端末が同じ動きを始める。
// 床の穴は、全員が同じ順で受ける地形の爆発から作る。時刻は SkyClock なので、時戻しの間は逆へ進む
internal static class SkyGears
{
    private const string Res = "MoreRolesPlus.Resources.Annex.ath_shikake.txt";
    private const float BodyLift = 0.3636f, Ppu = 100f;
    private const int Cars = 3, Seats = Cars * 2, ZipTop = 0, ZipBottom = 1, Car0 = 2, CarEnd = Car0 + Seats - 1, ValveA = Car0 + Seats, ValveB = ValveA + 1, Chain = ValveB + 1, Drain = Chain + 1, Hole0 = Drain + 1, HoleMax = 4, Count = Hole0 + HoleMax;
    private const byte FirstId = 100; // 本編のはしごの番号と重ならない所から

    // 滑車: 柱は乗り口のすぐ先に立ち、綱は柱の滑車どうしを結ぶ。握り棒の綱からの下がりと、ぶら下がった人の足元までの長さ
    private const float DownSec = 4.2f, UpSec = 6.6f, GateOff = 0.45f, PulleyUp = 1.97f, HangDrop = 1.35f, HopSec = 0.28f;
    private const float AirZ = -1f;
    private const float BellSec = 2f, BellLate = 1f, TrainSpeed = 7.4f, TrainEase = 0.9f, RestSec = 1.2f, CarGap = 1.28f, CartUp = 0.23f, StepDown = 0.42f; // BellLate = 知らせが遅れて届いた人を乗せる余裕
    private const float SteamSec = 12f, SteamRise = 1.4f, SteamFall = 2.6f, ValveWait = 32f, TurnSec = 0.9f, FogNear = 2.4f, FogVision = 0.5f, FogSeeX = 9f, FogSeeY = 6f;
    private const float DrainSec = 4.2f, DrySec = 20f, FillSec = 5f, PullSec = 0.5f, ChainWait = 45f;
    private const float DiveSec = 0.45f, FallSec = 0.5f, LandSec = 0.3f, FallFrom = 2.9f;
    private const float HoleSec = 28f, FoamStep = 0.75f, FoamOut = 1.3f, HoleGap = 2.2f, HoleX = 0.68f, HoleY = 0.36f, MinBlast = 0.5f;
    private const float Thrown = 0.6f, BodyLook = 5f;
    private const int PuffsPer = 7, MaxPuffs = 70, BedCols = 3;

    private sealed class Ride
    {
        public PlayerControl Pc;
        public int Gear;
        public float T, Dur, X0, Y0, X1, Y1, LastX, LastY; // 足元
        public float Hop;
        public bool Moved;
        public Vector3 Size; // 乗る前の体の縮尺
    }

    private sealed class Gap // 床の穴
    {
        public float X, Y, Born = -1f, Look; // Look = 次に死体を見る時 (開いてからの秒)
        public SpriteRenderer Art, FoamA, FoamB;
        public int Foam = -2;
    }

    private struct Cell { public int X, Y, W, H; public float Low; }

    private static readonly Dictionary<string, Cell> Cells = new();
    private static readonly Dictionary<string, Sprite> Pics = new();
    private static readonly List<Vector2> Vents = new();   // 蒸気の出る所
    private static readonly List<Rect> Halls = new(), Keep = new();
    private static readonly List<Vector3> Spare = new();   // 床の穴を開けない円
    private static readonly Vector2[] Valves = new Vector2[2];
    private static readonly Ladder[] Gears = new Ladder[Count];
    private static readonly float[] Busy = new float[Count], UsedAt = new float[Count]; // SkyClock のこの時刻まで待ち (0 = 待ちなし)・使った時刻
    private static readonly List<Ride> Live = new();
    private static readonly Gap[] Gaps = new Gap[HoleMax];
    private static readonly SpriteRenderer[] Wheels = new SpriteRenderer[2];
    private static readonly SpriteRenderer[] Bars = new SpriteRenderer[2], Carts = new SpriteRenderer[Seats];
    private static readonly SpriteRenderer[] Puffs = new SpriteRenderer[MaxPuffs];
    private static readonly float[] BarAt = { -1f, -1f }, CartAt = new float[Seats]; // 今置いてある所 (動いた時だけ書く)
    private static readonly bool[] Shown = new bool[Count];
    private static readonly Sprite[] Beds = new Sprite[8];
    private static readonly AudioSource[] Hum = new AudioSource[3]; // 綱・台車・蒸気
    private static readonly string[] HumClip = { "ath_gk_tsuna", "ath_gk_daisha", "ath_gk_jouki" };
    private static readonly float[] HumVol = { 0.75f, 0.7f, 0.6f }, HumFar = { 13f, 10f, 9f };

    private static ShipStatus _ship;
    private static GameObject _root;
    private static Il2CppReferenceArray<Ladder> _was;
    private static Texture2D _sheet, _bedSheet;
    private static SpriteRenderer _bed, _chain, _mouth;
    private static Material _lit;
    private static Vector2 _top, _bottom, _pull, _drain, _out;
    // 列車: 線路の西の端・奥と手前の線の y・光の柱をよけて南へ曲がる所。駅は東側だけ、開いている区画で替わる
    private static float _west, _back, _front, _bendFar, _bendNear, _bend;
    private static readonly List<float> Stops = new();
    private static readonly List<Vector2> Cross = new();                       // 踏切の柱
    private static readonly List<SpriteRenderer> Poles = new(), Glows = new(); // Glows = 灯った提灯のまわりの明かり
    private static int _ringAt; // 今の灯り (0 = 消えている・1 = 左・2 = 右)
    private static float _trainAt = -1f, _trainSec, _trainEast; // 発車の鐘が鳴り始めた時刻 (負 = まだ)・走る秒・その便の東の端
    private static int _side; // 0 = 奥の列車が西にいる (発車の前の並び)
    private static float _pipeX, _wallY, _deck; // _deck = 上の階から下の階への y のずれ
    private static float _steamAt = -1f, _drainAt = -1f, _wheelAt = -9f, _x, _y;
    private static int _bedAt = -2, _turnAt, _pullAt;
    private static bool _fogShown;

    internal static float VisionMul { get; private set; } = 1f;
    internal static int Rides, Falls, Opened; // 計器

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

    private static bool Read()
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Res);
        if (s == null) { Plugin.Logger.LogError("[SkyGears] table missing"); return false; }
        using var r = new StreamReader(s);
        int valves = 0;
        while (r.ReadLine() is { } line)
        {
            var a = line.Split(' ');
            switch (a[0])
            {
                case "i": Cells[a[1]] = new Cell { X = int.Parse(a[2]), Y = int.Parse(a[3]), W = int.Parse(a[4]), H = int.Parse(a[5]), Low = F(a[6]) }; break;
                case "s": Cells["bed"] = new Cell { X = 0, Y = 0, W = int.Parse(a[1]), H = int.Parse(a[2]), Low = F(a[5]) }; _bedX = F(a[3]); _bedY = F(a[4]); break;
                case "z": _top = FxMath.V2(F(a[1]), F(a[2])); _bottom = FxMath.V2(F(a[3]), F(a[4])); break;
                case "d": _west = F(a[1]); _back = F(a[2]); _front = F(a[3]); _bendFar = F(a[4]); _bendNear = F(a[5]); _bend = F(a[6]); break;
                case "e": for (int i = 1; i < a.Length; i++) Stops.Add(F(a[i])); break;
                case "c": Cross.Add(FxMath.V2(F(a[1]), F(a[2]))); break;
                case "v": if (valves < 2) Valves[valves++] = FxMath.V2(F(a[1]), F(a[2])); break;
                case "f": Vents.Add(FxMath.V2(F(a[1]), F(a[2]))); break;
                case "y": _pull = FxMath.V2(F(a[1]), F(a[2])); _drain = FxMath.V2(F(a[3]), F(a[4])); _pipeX = F(a[5]); _wallY = F(a[6]); _out = FxMath.V2(_pipeX, F(a[7])); break;
                case "h": Halls.Add(Rect.MinMaxRect(F(a[1]), F(a[2]), F(a[3]), F(a[4]))); break;
                case "k": Keep.Add(Rect.MinMaxRect(F(a[1]), F(a[2]), F(a[3]), F(a[4]))); break;
                case "n": Spare.Add(FxMath.V3(F(a[1]), F(a[2]), F(a[3]))); break;
            }
        }
        var k = Cells["kidou"];
        Cells["kidou4"] = new Cell { X = k.X, Y = k.Y, W = k.W / 4, H = k.H, Low = k.Low };
        return true;
    }

    private static float _bedX, _bedY;

    // 間取りとはしごを組み終えた後。deck = 上の階の点から下の階の真下の点への y のずれ
    internal static void Begin(GameObject root, ShipStatus ship, Material mat, float deck)
    {
        if (!Read()) return;
        _root = root;
        _ship = ship;
        _deck = deck;
        var sp = ButtonIcons.Decode("MapArt", "ath_shikake", Ppu, FxMath.V2(0f, 0f));
        _sheet = sp ? Athanasios.Keep(sp) : null;
        sp = ButtonIcons.Decode("MapArt", "ath_soko", Cells["bed"].Low, FxMath.V2(0f, 0f), pack: true);
        _bedSheet = sp ? Athanasios.Keep(sp) : null;
        foreach (var c in ship.GetComponentsInChildren<SystemConsole>(true))
            if (c && c.Image && c.Image.sharedMaterial) { _lit = c.Image.sharedMaterial; break; }

        // 滑車
        Arch(_top.x, _top.y - GateOff, mat);
        Arch(_bottom.x, _bottom.y + GateOff, mat);
        Rope(mat);
        for (int i = 0; i < 2; i++) Bars[i] = Put("Bar", "kago", 0f, 0f, AirZ - 0.01f, _lit ? _lit : mat);
        Make(ZipTop, _top, Bars[0]);
        Make(ZipBottom, _bottom, Bars[1]);

        // 列車
        Rails(mat);
        foreach (float x in Stops) Post(x + 0.9f, mat);
        Post(_west - 0.9f, mat);
        var halo = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpGearHalo");
        foreach (var c in Cross)
        {
            Leg(c.x, c.y);
            Poles.Add(Put("Crossing", "fumi0", c.x, c.y, (c.y + BodyLift) / 1000f, mat));
            var g = Put("CrossingGlow", "fumi0", c.x, c.y, (c.y + BodyLift) / 1000f - 0.00001f, mat);
            g.sprite = halo;
            g.color = FxMath.Rgba(1f, 0.5f, 0.16f, 0.34f);
            g.transform.localScale = FxMath.V3(1.1f, 1.1f, 1f);
            g.enabled = false;
            Glows.Add(g);
        }
        for (int i = 0; i < Seats; i++)
        {
            Carts[i] = Put("Cart", "daisha", 0f, 0f, 0f, _lit ? _lit : mat);
            Make(Car0 + i, default, Carts[i]);
        }

        // 蒸気の栓
        for (int i = 0; i < 2; i++)
        {
            Wheels[i] = Put("Valve", "ben0", Valves[i].x, Valves[i].y, (Valves[i].y + BodyLift) / 1000f, _lit ? _lit : mat);
            Make(ValveA + i, FxMath.V2(Valves[i].x, Valves[i].y - 0.25f), Wheels[i]);
        }

        // 湯の栓
        _chain = Put("Chain", "kusari0", _pull.x, _pull.y, (_pull.y + BodyLift) / 1000f, _lit ? _lit : mat);
        Leg(_pull.x - ChainLeg, _pull.y);
        Leg(_pull.x + ChainLeg, _pull.y);
        Make(Chain, FxMath.V2(_pull.x, _pull.y - 0.2f), _chain);
        var go = New("Bed");
        go.transform.position = FxMath.V3(_bedX, _bedY, 4.9898f); // 動く湯の絵のすぐ手前・足跡や波紋より奥
        _bed = go.AddComponent<SpriteRenderer>();
        if (mat) _bed.sharedMaterial = mat;
        _bed.enabled = false;
        _mouth = Put("Drain", "toi", _drain.x, _drain.y, 4.9896f, _lit ? _lit : mat);
        _mouth.enabled = false;
        Make(Drain, _drain, _mouth);
        Put("Spout", "yuguchi", _pipeX, _wallY, (_wallY + BodyLift) / 1000f, mat);

        // 床の穴
        for (int i = 0; i < HoleMax; i++)
        {
            var g = Gaps[i] = new Gap();
            g.Art = Put("Gap", "ana", 0f, 0f, 0f, _lit ? _lit : mat);
            g.FoamA = Put("Foam", "awa0", 0f, 0f, 0f, mat);
            g.FoamB = Put("Foam", "awa0", 0f, 0f, 0f, mat);
            g.Art.enabled = g.FoamA.enabled = g.FoamB.enabled = false;
            Make(Hole0 + i, default, g.Art);
        }

        var soft = FxSprites.Rect(128, 128, Billow, "MrpGearSteam");
        for (int i = 0; i < MaxPuffs; i++)
        {
            var p = New("Fog").AddComponent<SpriteRenderer>();
            p.sprite = soft;
            if (mat) p.sharedMaterial = mat;
            p.enabled = false;
            Puffs[i] = p;
        }
        var sm = SoundManager.Instance;
        for (int i = 0; i < Hum.Length; i++)
        {
            var s = Hum[i] = New("Hum").AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.loop = true;
            s.spatialBlend = 0f;
            s.volume = 0f;
            if (sm) s.outputAudioMixerGroup = sm.SfxChannel;
        }

        _was = ship.Ladders;
        int had = _was != null ? _was.Length : 0;
        var all = new Il2CppReferenceArray<Ladder>((long)(had + Count));
        for (int i = 0; i < had; i++) all[i] = _was[i];
        for (int i = 0; i < Count; i++) all[had + i] = Gears[i];
        ship.Ladders = all;
        Show();
    }

    // 湯気のかたまり: もくもくした縁 (大きさの違うむらを重ねて、まわりを食い込ませる)
    private static float Billow(float x, float y)
    {
        x *= 2f; y *= 2f; // 絵の端を 1 にする
        float n = 0f, a = 0.5f, k = 2.2f;
        for (int i = 0; i < 4; i++, a *= 0.55f, k *= 2.1f) n += a * Lump(x * k + 17.3f * i, y * k + 9.1f * i);
        float d = MathF.Sqrt(x * x + y * y) + (n - 0.5f) * 0.75f, e = Math.Clamp((0.86f - d) / 0.62f, 0f, 1f), rim = Math.Clamp((1f - MathF.Sqrt(x * x + y * y)) / 0.15f, 0f, 1f);
        return e * e * (3f - 2f * e) * (0.72f + 0.4f * n) * rim;
    }

    private static float Lump(float x, float y)
    {
        float fx = MathF.Floor(x), fy = MathF.Floor(y), u = x - fx, v = y - fy;
        u = u * u * (3f - 2f * u); v = v * v * (3f - 2f * v);
        static float H(float a, float b) { float q = MathF.Sin(a * 127.1f + b * 311.7f) * 43758.547f; return q - MathF.Floor(q); }
        float p = H(fx, fy), q = H(fx + 1f, fy), s = H(fx, fy + 1f), t = H(fx + 1f, fy + 1f);
        return (p + (q - p) * u) * (1f - v) + (s + (t - s) * u) * v;
    }

    private static GameObject New(string name)
    {
        var go = new GameObject("SkyGear" + name) { layer = _root.layer };
        go.transform.SetParent(_root.transform, false);
        return go;
    }

    private static Sprite Pic(string name)
    {
        if (Pics.TryGetValue(name, out var sp) && sp) return sp;
        if (!_sheet || !Cells.TryGetValue(name, out var c)) return null;
        // 絵の中の原点 (足元) を軸にする
        sp = Sprite.Create(_sheet, new Rect(c.X, c.Y, c.W, c.H), FxMath.V2(0.5f, -c.Low * Ppu / c.H), Ppu, 0, SpriteMeshType.FullRect);
        sp.hideFlags = HideFlags.DontUnloadUnusedAsset; // 今出していないコマが、途中の片付けで捨てられないように (Clear で消す)
        return Pics[name] = sp;
    }

    private static SpriteRenderer Put(string name, string pic, float x, float y, float z, Material mat)
    {
        var go = New(name);
        go.transform.position = FxMath.V3(x, y, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = Pic(pic);
        if (mat) sr.sharedMaterial = mat;
        return sr;
    }

    private static void Arch(float x, float y, Material mat)
    {
        Put("Arch", "hashira", x, y, (y + BodyLift) / 1000f, mat);
        Leg(x - ArchLeg, y);
        Leg(x + ArchLeg, y);
    }

    private const float ArchLeg = 0.5f, ChainLeg = 0.35f, LegHalf = 0.1f, LegDeep = 0.2f;

    // 床に立つ柱の足元 (人が通れない所)
    private static void Leg(float x, float y)
    {
        var go = New("Leg");
        go.transform.position = FxMath.V3(x, y, 0f);
        go.AddComponent<EdgeCollider2D>().points = new Vector2[] { new(-LegHalf, 0f), new(LegHalf, 0f), new(LegHalf, LegDeep), new(-LegHalf, LegDeep), new(-LegHalf, 0f) };
    }

    private static float RopeTop => _top.y - GateOff + PulleyUp;
    private static float RopeLow => _bottom.y + GateOff + PulleyUp;

    private static void Rope(Material mat)
    {
        // 綱は 2 本 (下りと上り)。4 単位の縄の絵を縦に継ぐ
        const int parts = 8;
        float dx = _bottom.x - _top.x, dy = RopeLow - RopeTop, step = 1f / parts;
        for (int i = -1; i <= 1; i += 2)
            for (int k = 0; k < parts; k++)
            {
                float u = (k + 0.5f) * step;
                var sr = Put("Rope", "tsuna", _top.x + dx * u + i * 0.045f, RopeTop + dy * u, -0.5f, mat);
                sr.transform.localScale = FxMath.V3(0.8f, FxMath.Abs(dy) * step / 4f, 1f);
            }
    }

    private static void Post(float x, Material mat)
    {
        Put("Post", "eki", x, _back + 0.42f, (_back + 0.42f + BodyLift) / 1000f, mat);
        Leg(x, _back + 0.42f);
    }

    // 線路の y。光の柱の所だけ、なめらかに南へよける
    private static float Track(int lane, float x)
    {
        float y = lane == 0 ? _back : _front, d = FxMath.Abs(x);
        if (d >= _bendFar) return y;
        float u = d <= _bendNear ? 1f : (_bendFar - d) / (_bendFar - _bendNear);
        return y - _bend * u * u * (3f - 2f * u);
    }

    private static void Rails(Material mat)
    {
        float end = Stops[Stops.Count - 1] + 0.7f;
        for (int lane = 0; lane < 2; lane++)
            for (float x = _west - 0.7f; x < end;)
            {
                bool curve = FxMath.Abs(x + 0.25f) < _bendFar + 0.3f;
                float step = curve ? 0.25f : 1f, x1 = x + step, y0 = Track(lane, x), y1 = Track(lane, x1), dx = x1 - x, dy = y1 - y0, len = FxMath.Sqrt(dx * dx + dy * dy);
                var sr = Put("Rail", "kidou", (x + x1) * 0.5f, (y0 + y1) * 0.5f, Athanasios.FrontZ + (lane == 0 ? 0.002f : 0.0015f), mat);
                if (curve)
                {
                    sr.sprite = Pic("kidou4"); // 曲がる所は枕木 1 本ずつに切った絵
                    sr.transform.localRotation = FxMath.RotZ(FxMath.Atan2(dy, dx) * 57.29578f);
                    sr.transform.localScale = FxMath.V3(len / 0.25f * 1.12f, 1f, 1f);
                }
                x = x1;
            }
    }

    private static void Make(int i, Vector2 at, SpriteRenderer art)
    {
        var go = new GameObject("SkyGearUse" + i) { layer = LayerMask.NameToLayer("ShortObjects") };
        go.transform.SetParent(_root.transform, false);
        go.transform.position = FxMath.V3(at.x, at.y, 0f);
        var hit = go.AddComponent<CircleCollider2D>();
        hit.isTrigger = true;
        hit.radius = 0.45f;
        var l = go.AddComponent<Ladder>();
        l.Id = (byte)(FirstId + i);
        l.IsTop = false; // 突き落とす役職と、はしごの登り降りの絵の対象にしない
        l.Image = art;
        l.SpotArea = art;
        l.Destination = l;
        Gears[i] = l;
        Busy[i] = 0f;
        Shown[i] = true;
    }

    internal static bool Owns(Ladder l) => l && _ship && l.Id >= FirstId && l.Id < FirstId + Count;

    // ---- 使った時 (全員の端末) ----

    internal static bool Take(PlayerPhysics body, Ladder from, byte sid)
    {
        if (!Athanasios.On || !Owns(from)) return false;
        if (!SkyLadders.Fresh(body, sid)) return true;
        int k = from.Id - FirstId;
        var pc = body.myPlayer;
        if (!pc || pc.Data == null) return true;
        // 閉じた区画の物と、湯の残っている底の穴は使えない (端末ごとの時刻の差の分だけ余裕を見る)
        var spot = k is >= Car0 and <= CarEnd ? FxMath.V2(_west, _back) : At(k); // 列車は開いている駅の間を走る
        if (SkyGates.IsClosed(spot.x, spot.y) || k == Drain && _level > 0.4f) return true;
        float now = SkyClock.Now;
        switch (k)
        {
            case ZipTop: Board(pc, k, _top, _bottom, DownSec); Wait(ZipTop, DownSec + 1f); Wait(ZipBottom, DownSec + 1f); break;
            case ZipBottom: Board(pc, k, _bottom, _top, UpSec); Wait(ZipTop, UpSec + 1f); Wait(ZipBottom, UpSec + 1f); break;
            case >= Car0 and <= CarEnd:
                Call(now);
                if (now - _trainAt <= BellSec + BellLate) Board(pc, k, default, default, _trainSec);
                break;
            case ValveA: case ValveB:
                _steamAt = _wheelAt = now;
                Wait(ValveA, ValveWait); Wait(ValveB, ValveWait);
                Hearing.At("ath_gk_sen", Valves[k - ValveA].x, Valves[k - ValveA].y, 11f, 0.8f);
                break;
            case Chain:
                _drainAt = now;
                Wait(Chain, ChainWait);
                Hearing.At("ath_gk_kusari", _pull.x, _pull.y, 9f, 0.8f);
                Hearing.At("ath_gk_nuki", _drain.x, _drain.y, 14f, 0.85f, delay: PullSec);
                break;
            case Drain: Board(pc, k, _drain, _out, DiveSec + FallSec + LandSec); break;
            default:
                var g = Gaps[k - Hole0];
                if (g.Born < 0f) break; // 閉じた後に届いた知らせ
                Board(pc, k, FxMath.V2(g.X, g.Y), FxMath.V2(g.X, g.Y + _deck), DiveSec + FallSec + LandSec);
                break;
        }
        return true;
    }

    // 発車の鐘。もう鳴っているか走っていれば、何もしない (後から押した人は乗るだけ)
    private static void Call(float now)
    {
        if (_trainAt >= 0f && now < _trainAt + _trainSec + RestSec) return;
        if (_trainAt >= 0f) _side ^= 1; // 前の便で入れ替わった
        _trainEast = East();
        _trainSec = BellSec + TrainEase + (_trainEast - _west - CarGap * (Cars - 1)) / TrainSpeed;
        _trainAt = now;
        float mid = CarGap * (Cars - 1) * 0.5f;
        Hearing.At("ath_gk_beru", _west + mid, _back, 15f, 0.8f);
        Hearing.At("ath_gk_beru", _trainEast - mid, _back, 15f, 0.8f);
    }

    // いちばん遠い、開いている東の駅 (会議の後に替わる。全員の端末で同じ)
    private static float East()
    {
        float at = Stops[0];
        foreach (float x in Stops)
        {
            if (SkyGates.IsClosed(x, _back)) break;
            at = x;
        }
        return at;
    }

    // 便の進み (0 = 発車の前の並び・1 = 入れ替わった後)
    private static float Ran(float now)
    {
        float t = _trainAt < 0f ? 0f : now - _trainAt - BellSec;
        return t <= 0f ? 0f : t >= _trainSec - BellSec ? 1f : Run(t, _trainSec - BellSec, TrainEase);
    }

    // 車両の場所。c = 0〜2 奥の線・3〜5 手前の線 (西から順)
    private static void CarAt(int c, float now, out float x, out float y)
    {
        int lane = c / Cars;
        float p = Ran(now), span = (_trainAt < 0f ? East() : Waiting(now) ? East() : _trainEast) - _west - CarGap * (Cars - 1);
        if ((lane ^ _side) == 1) p = 1f - p;
        x = _west + CarGap * (c % Cars) + span * p;
        y = Track(lane, x);
    }

    // ---- 踏切 ----

    private const float RingAhead = 15f, RingNear = 7f, RingStep = 0.42f; // 列車がこの距離まで来たら鳴る (約 2 秒前)・発車の鐘の間から鳴る距離・提灯が入れ替わる間

    // 列車が近づいて通り過ぎるまで、提灯が左右交互に灯り、鐘が鳴る。列車の場所から毎回決まるので、全員の画面で同じ
    private static void Ring(float now)
    {
        bool on = false;
        if (_trainAt >= 0f && now < _trainAt + _trainSec)
            for (int i = 0; i < Seats && !on; i++)
            {
                CarAt(i, now, out float x, out _);
                float dir = ((i / Cars) ^ _side) == 1 ? -1f : 1f;
                bool stand = now < _trainAt + BellSec;
                foreach (var c in Cross)
                {
                    float ahead = (c.x - x) * dir;
                    on |= ahead > -1.2f && ahead < (stand ? RingNear : RingAhead);
                }
            }
        int lit = on ? 1 + (int)(now / RingStep) % 2 : 0;
        if (lit == _ringAt) return;
        _ringAt = lit;
        for (int i = 0; i < Poles.Count; i++)
        {
            Poles[i].sprite = Pic("fumi" + lit);
            Glows[i].enabled = lit > 0;
            if (lit == 0) continue;
            var c = Cross[i];
            Glows[i].transform.position = FxMath.V3(c.x + (lit == 1 ? -0.4f : 0.4f), c.y + 1.1f, (c.y + BodyLift) / 1000f - 0.00001f);
            if (!SkyClock.Back) Hearing.At("ath_gk_fumi", c.x, c.y, 10f, 0.5f, pitch: lit == 1 ? 1f : 0.94f);
        }
    }

    // ---- 列車に当たる ----

    private const float HitX = 0.72f, HitY = 0.26f, HitRest = 1.6f, ShoveSec = 0.16f, ShoveOn = 0.55f; // 車両の半分の長さ・線路の真ん中からの幅 (壁ぎわへ寄ればよけられる)
    private static float _hitAt = -9f, _shoveT = 1f;
    private static Vector2 _shoveFrom, _shoveTo;
    internal static int Hits; // 計器

    // 自分が走っている車両に触れたか (自分の端末だけで決め、転んだことは転ぶ側の知らせで全員へ届く)
    private static void Collide(float now, PlayerControl lp)
    {
        if (_shoveT < 1f) Shove(lp);
        if (_trainAt < 0f || SkyClock.Back || Time.time - _hitAt < HitRest) return;
        float p = Ran(now);
        if (p <= 0.004f || p >= 0.996f) return; // 止まる寸前と動き出しは、触れても転ばない
        if (!lp || lp.Data == null || lp.Data.IsDead || lp.inVent || lp.walkingToVent || lp.inMovingPlat || lp.onLadder || MeetingHud.Instance || DuelTumble.Posing(lp.PlayerId)) return;
        var me = lp.GetTruePosition();
        if (FxMath.Abs(me.y - _back) > _bend + 1.2f) return;
        for (int i = 0; i < Seats; i++)
        {
            CarAt(i, now, out float x, out float y);
            if (FxMath.Abs(me.x - x) > HitX || FxMath.Abs(me.y - y) > HitY) continue;
            int lane = i / Cars;
            float dir = (lane ^ _side) == 1 ? -1f : 1f, side = lane == 0 ? 1f : -1f; // 奥の線は奥の壁ぎわへ、手前の線は手前へ
            var to = FxMath.V2(me.x + dir * ShoveOn, y + side * (HitY + 0.12f));
            if (!StandSpot.Open(to) && !StandSpot.TryNear(to, 0.7f, out to)) to = me;
            _hitAt = Time.time;
            _shoveFrom = me; _shoveTo = to; _shoveT = 0f;
            Hits++;
            if (Minigame.Instance) Minigame.Instance.Close();
            DuelTumble.TripSelf(FxMath.V2(0f, 0f), FxMath.V2(dir, side * 0.35f)); // 進む向きへ倒れる (全員の画面で)
            return;
        }
    }

    // はねられた短い間に、脇へ押し出す (位置は本編の同期で届く)
    private static void Shove(PlayerControl lp)
    {
        if (!lp || lp.Data == null || lp.Data.IsDead || lp.inVent || lp.onLadder || MeetingHud.Instance) { _shoveT = 1f; return; }
        _shoveT = FxMath.Min(1f, _shoveT + Time.fixedDeltaTime / ShoveSec);
        float u = _shoveT * (2f - _shoveT), y = _shoveFrom.y + (_shoveTo.y - _shoveFrom.y) * u + BodyLift;
        lp.transform.position = FxMath.V3(_shoveFrom.x + (_shoveTo.x - _shoveFrom.x) * u, y, y / 1000f);
    }

    // 誰かが転んだ (全員の端末): 列車のそばなら、ぶつかった音を鳴らす
    internal static void OnTrip(PlayerControl pc)
    {
        if (!_ship || _trainAt < 0f || !pc) return;
        float now = SkyClock.Now, p = Ran(now);
        if (p <= 0f || p >= 1f) return;
        var at = pc.GetTruePosition();
        for (int i = 0; i < Seats; i++)
        {
            CarAt(i, now, out float x, out float y);
            if (FxMath.Abs(at.x - x) > 3f || FxMath.Abs(at.y - y) > 1.2f) continue; // 知らせが届くまでに列車は先へ進んでいる
            Hearing.At("ath_gk_butsukaru", at.x, at.y, 11f, 0.85f, pc);
            return;
        }
    }

    private static bool Waiting(float now) => _trainAt < 0f || now >= _trainAt + _trainSec + RestSec;

    // 画面のコマごとの時刻 (SkyClock は物理の刻みで進むので、速い乗り物はその間を補う)
    private static float Frame => SkyClock.Now + (SkyClock.Back ? 0f : FxMath.Clamp(Time.time - Time.fixedTime, 0f, 0.05f));

    private static void Wait(int k, float sec)
    {
        UsedAt[k] = SkyClock.Now;
        Busy[k] = UsedAt[k] + sec;
    }

    private static void Ready(int k)
    {
        Busy[k] = 0f;
        if (Gears[k]) Gears[k].CoolDown = 0f;
    }

    private static void Board(PlayerControl pc, int gear, Vector2 a, Vector2 b, float dur)
    {
        Drop(pc);
        if (gear is >= Car0 and <= CarEnd)
        {
            a = b = pc.GetTruePosition();
            pc.cosmetics.SetFlipX((((gear - Car0) / Cars) ^ _side) == 1); // 進む方を向く
        }
        SkyLadders.Seize(pc);
        pc.MyPhysics.ResetAnimState();
        var p = pc.transform.position;
        Live.Add(new Ride { Pc = pc, Gear = gear, Dur = dur, X0 = a.x, Y0 = a.y, X1 = b.x, Y1 = b.y, LastX = p.x, LastY = p.y, Size = pc.cosmetics ? pc.cosmetics.transform.localScale : Vector3.one });
        Rides++;
        if (gear >= Drain) Falls++;
    }

    // PlayerPhysics.LateUpdate の後
    internal static void Step(PlayerPhysics body)
    {
        if (!_ship || !body) return;
        if (_trainAt >= 0f && body.myPlayer == PlayerControl.LocalPlayer) Train(Frame); // 走っている間はコマごとに置く
        if (Live.Count == 0) return;
        for (int i = 0; i < Live.Count; i++)
        {
            var r = Live[i];
            if (!r.Pc || r.Pc.MyPhysics != body) continue;
            if (!Move(r)) Live.RemoveAt(i);
            return;
        }
    }

    private static bool Move(Ride r)
    {
        var pc = r.Pc;
        var now = pc.transform.position;
        bool mine = pc == PlayerControl.LocalPlayer;
        if (!Athanasios.On || !pc.onLadder || FxMath.Abs(now.x - r.LastX) + FxMath.Abs(now.y - r.LastY) > Thrown) { Leave(r); return false; }
        r.T += Time.deltaTime;
        bool aboard = r.Gear is >= Car0 and <= CarEnd;
        float clock = Frame;
        if (aboard)
        {
            CarAt(r.Gear - Car0, clock, out r.X1, out r.Y1); // 下りる所 = 今の車両の所
            if (_trainAt < 0f) { Leave(r); return false; }   // 会議・時戻しで便が無くなった
            r.T = clock - _trainAt;
        }
        if (r.T >= r.Dur)
        {
            float y = r.Y1 + BodyLift - (aboard ? StepDown : 0f); // 列車からは手前へ下りる
            pc.transform.position = FxMath.V3(r.X1, y, y / 1000f);
            Leave(r);
            if (mine) Teleport.Self(FxMath.V2(r.X1, y));
            return false;
        }
        float x, foot, z, scale = 1f;
        if (r.Gear <= ZipBottom) Hang(r, out x, out foot, out z);
        else if (aboard)
        {
            float u = FxMath.Min(1f, (r.Hop += Time.deltaTime) / HopSec); // 乗り込む
            x = r.X0 + (r.X1 - r.X0) * u;
            foot = r.Y0 + (r.Y1 + CartUp - r.Y0) * u;
            z = (r.Y1 + BodyLift) / 1000f - 0.0002f;
        }
        else Plunge(r, mine, now.y, out x, out foot, out z, out scale);
        r.LastX = x;
        r.LastY = foot + BodyLift;
        pc.transform.position = FxMath.V3(r.LastX, r.LastY, z);
        if (r.Gear >= Drain) Size(r, scale);
        if (pc.MyPhysics.body) pc.MyPhysics.body.velocity = Vector2.zero;
        return true;
    }

    // 走り出しと止まり際だけゆるめる (0〜1)
    private static float Run(float t, float dur, float ease = 0.5f)
    {
        float v = 1f / (dur - ease);
        if (t < ease) return 0.5f * v * t * t / ease;
        if (t > dur - ease) { float q = dur - t; return 1f - 0.5f * v * q * q / ease; }
        return v * (t - ease * 0.5f);
    }

    // 下りは重さで速くなり、着く前に抑える。上りは引かれて一定
    private static float Slide(float t, bool down)
    {
        if (!down) return Run(t, UpSec);
        float u = t / DownSec;
        return u * u * (3f - 2f * u) * 0.35f + 0.65f * Run(t, DownSec);
    }

    private static void Hang(Ride r, out float x, out float foot, out float z)
    {
        bool down = r.Gear == ZipTop;
        float s = Slide(r.T, down), p = down ? s : 1f - s; // p = 綱の上の位置 (0 = 上の端)
        x = _top.x + (_bottom.x - _top.x) * p;
        foot = RopeTop + (RopeLow - RopeTop) * p - HangDrop;
        z = AirZ;
        float left = r.Dur - r.T;
        if (r.T < HopSec) { float k = r.T / HopSec; foot = r.Y0 + (foot - r.Y0) * k * (2f - k); }
        if (left < HopSec) { float k = left / HopSec; foot = r.Y1 + (foot - r.Y1) * k * (2f - k); } // 手を放して下りる
    }

    private static void Plunge(Ride r, bool mine, float nowY, out float x, out float foot, out float z, out float scale)
    {
        scale = 1f;
        float t = r.T - DiveSec;
        if (t < 0f)
        {
            float u = r.T / DiveSec;
            x = r.X0;
            foot = r.Y0 - 0.1f - 0.3f * u * u;
            z = (r.Y0 + BodyLift) / 1000f - 0.0005f;
            scale = 1f - 0.72f * u * u;
            if (mine) SkyLadders.Veil((u - 0.55f) / 0.45f);
            return;
        }
        x = r.X1;
        if (!r.Moved)
        {
            r.Moved = true;
            if (mine) Athanasios.MoveCamera(r.X1 - r.X0, r.Y1 - r.Y0);
        }
        if (mine) SkyLadders.Veil(1f - t / 0.22f);
        float from = r.Gear == Drain ? _wallY + 0.85f - r.Y1 : FallFrom, v = t / FallSec;
        if (v < 1f)
        {
            foot = r.Y1 + from * (1f - v * v);
            if (r.Gear == Drain) { z = (r.Y1 + BodyLift) / 1000f; scale = 0.55f + 0.45f * v; }
            else z = AirZ;
            return;
        }
        if (r.LastY - BodyLift > r.Y1 + 0.001f)
        {
            if (r.Gear == Drain) Hearing.At("ath_hairu_1", r.X1, r.Y1, 8f, 0.8f);
            else { Hearing.At("hangar_step_1", r.X1, r.Y1, 9f, 0.9f, pitch: 0.8f); DustCloud.Kick(FxMath.V2(r.X1, r.Y1), 0.5f, 7); }
        }
        foot = r.Y1;
        z = (r.Y1 + BodyLift) / 1000f;
    }

    private static void Size(Ride r, float k)
    {
        if (r.Pc.cosmetics) r.Pc.cosmetics.transform.localScale = FxMath.V3(r.Size.x * k, r.Size.y * k, r.Size.z);
    }

    private static void Leave(Ride r)
    {
        if (r.Pc && r.Gear >= Drain) Size(r, 1f);
        SkyLadders.Free(r.Pc);
    }

    // 途中でやめさせる (倒された時・会議)。近い方の端へ立たせる
    internal static void Drop(PlayerControl pc)
    {
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var r = Live[i];
            if (r.Pc && pc && r.Pc != pc) continue;
            Live.RemoveAt(i);
            if (!r.Pc) continue;
            bool end = r.Gear is >= Car0 and <= CarEnd || (r.Gear >= Drain ? r.Moved : r.T > r.Dur * 0.5f); // 列車はその場で下りる
            float x = end ? r.X1 : r.X0, y = (end ? r.Y1 : r.Y0) + BodyLift;
            if (r.Gear is >= Car0 and <= CarEnd && !StandSpot.Open(FxMath.V2(x, y - BodyLift)) && StandSpot.TryNear(FxMath.V2(x, y - BodyLift), 2f, out var near)) { x = near.x; y = near.y + BodyLift; }
            if (r.Gear >= Hole0 && !end) // 穴の上には立てないので、脇の空いた床へ
            {
                var side = FxMath.V2(x + HoleX + 0.35f, y - BodyLift);
                if (!StandSpot.Open(side)) side = FxMath.V2(x - HoleX - 0.35f, y - BodyLift);
                if (!StandSpot.Open(side) && StandSpot.TryNear(side, 2f, out var free)) side = free;
                x = side.x; y = side.y + BodyLift;
            }
            r.Pc.transform.position = FxMath.V3(x, y, y / 1000f);
            Leave(r);
            if (r.Pc == PlayerControl.LocalPlayer) Teleport.Self(FxMath.V2(x, y));
        }
    }

    internal static void OnMeeting()
    {
        if (!_ship) return;
        Drop(null);
        _steamAt = _drainAt = _trainAt = -1f;
        _side = 0;
        for (int i = 0; i < Count; i++) Ready(i);
        foreach (var g in Gaps) if (g != null) Shut(g);
        Show();
    }

    // ---- 床の穴 ----

    // 地形の爆発を適用した後 (全員の端末・同じ順・seq = 爆発の連番)
    internal static void OnBlast(ushort seq, in ResolvedDamage r)
    {
        if (!_ship || !Athanasios.On || r.Kind != DamageKind.Explosion || r.Size < MinBlast || MeetingHud.Instance) return;
        float x = r.Position.x, y = r.Position.y;
        if (!Floor(x, y)) return;
        int k = seq % HoleMax; // 端末ごとの今の穴の数に依らない番号 (踏んだ人の知らせは番号で届く)
        foreach (var q in Gaps) if (q.Born >= 0f && (q.X - x) * (q.X - x) + (q.Y - y) * (q.Y - y) < HoleGap * HoleGap) Shut(q); // 重なる古い穴は、新しい穴にまとめる
        var g = Gaps[k];
        Shut(g);
        g.X = x; g.Y = y; g.Born = SkyClock.Now;
        Gears[Hole0 + k].transform.position = FxMath.V3(x, y, 0f);
        Opened++;
        Hearing.At("ath_gk_yuka", x, y, 16f, 0.95f);
        Hearing.At("ath_gk_yuka", x, y + _deck, 12f, 0.7f);
        DustCloud.Kick(FxMath.V2(x, y + _deck), 1.1f, 11);
        g.Look = 0f;
    }

    // 穴の上の死体は真下へ落ちる。爆発で倒れた人の死体は少し遅れて出るので、開いてしばらくは見直す
    private static void DropBodies(Gap g)
    {
        foreach (var b in UnityEngine.Object.FindObjectsOfType<DeadBody>())
        {
            if (!b) continue;
            var p = b.transform.position;
            if (!In(p.x - g.X, p.y - g.Y, 1.15f)) continue;
            float to = p.y + _deck;
            b.transform.position = FxMath.V3(p.x, to, to / 1000f);
            Hearing.At("hangar_step_1", p.x, to, 9f, 0.9f, pitch: 0.7f);
        }
    }

    private static bool In(float dx, float dy, float k) { dx /= HoleX * k; dy /= HoleY * k; return dx * dx + dy * dy < 1f; }

    // 穴を開けてよい床か: 大ホールの通りで、家・階段・ベント・はしご・人の並ぶ所から離れていて、真下に立てる床がある
    private static bool Floor(float x, float y)
    {
        bool hall = false;
        foreach (var h in Halls) hall |= x > h.xMin + 1f && x < h.xMax - 1f && y > h.yMin + 1f && y < h.yMax - 1f;
        if (!hall) return false;
        foreach (var q in Keep) if (x > q.xMin && x < q.xMax && y > q.yMin && y < q.yMax) return false;
        foreach (var n in Spare) { float dx = x - n.x, dy = y - n.y; if (dx * dx + dy * dy < n.z * n.z) return false; }
        // 瓦礫や動く物は端末ごとに少し違うので見ない。間取りの床と木戸だけで決める
        float low = y + _deck;
        if (SkyGates.Shut(x, low)) return false;
        for (int i = 0; i < 9; i++) if (Ground.Solid(x + (i % 3 - 1) * 0.35f, low + (i / 3 - 1) * 0.3f)) return false;
        return true;
    }

    private static void Shut(Gap g)
    {
        g.Born = -1f;
        g.Foam = -2;
        if (g.Art) g.Art.enabled = g.FoamA.enabled = g.FoamB.enabled = false;
    }

    private static void TickGap(int i, float now, PlayerControl lp)
    {
        var g = Gaps[i];
        if (g.Born < 0f) return;
        float t = now - g.Born;
        if (t < 0f || t > HoleSec + FoamStep * 3f + FoamOut) { Shut(g); return; }
        if (!SkyClock.Back && t >= g.Look && g.Look < BodyLook)
        {
            g.Look = t + 0.25f;
            DropBodies(g);
        }
        bool see = Seen(g.X, g.Y, 2f);
        g.Art.enabled = see;
        if (see)
        {
            float s = t < 0.14f ? 0.35f + 0.65f * (t / 0.14f) : 1f, over = HoleSec + FoamStep * 3f, gone = t > over ? 1f - (t - over) / FoamOut : 1f;
            var tr = g.Art.transform;
            tr.position = FxMath.V3(g.X, g.Y, Athanasios.FrontZ + 0.001f);
            tr.localScale = FxMath.V3(s, s, 1f);
            g.Art.color = new Color(1f, 1f, 1f, t > over ? 0f : 1f);
            float f = (t - HoleSec) / FoamStep;
            int at = f < 0f ? -1 : f >= 3f ? 2 : (int)f;
            if (at != g.Foam)
            {
                if (at == 0 && g.Foam == -1) Hearing.At("ath_gk_awa", g.X, g.Y, 8f, 0.7f);
                g.Foam = at;
                if (at >= 0) { g.FoamA.sprite = at > 0 ? Pic("awa" + (at - 1)) : null; g.FoamB.sprite = Pic("awa" + at); }
                g.FoamA.transform.position = FxMath.V3(g.X, g.Y, Athanasios.FrontZ + 0.0008f);
                g.FoamB.transform.position = FxMath.V3(g.X, g.Y, Athanasios.FrontZ + 0.0006f);
            }
            float mix = at < 0 ? 0f : FxMath.Min(1f, (f - at) * 1.6f);
            g.FoamA.enabled = g.FoamB.enabled = at >= 0;
            if (at >= 0)
            {
                g.FoamA.color = new Color(1f, 1f, 1f, gone);
                g.FoamB.color = new Color(1f, 1f, 1f, mix * gone);
                float k = 0.86f + 0.14f * mix;
                g.FoamB.transform.localScale = FxMath.V3(k, k, 1f);
            }
        }
        else g.FoamA.enabled = g.FoamB.enabled = false;
        // 自分が踏んだ
        if (SkyClock.Back || t < 0.2f || t > HoleSec || !lp || lp.Data == null || lp.Data.IsDead || lp.inVent || lp.onLadder || lp.inMovingPlat || lp.walkingToVent || !lp.moveable) return;
        var me = lp.GetTruePosition();
        if (In(me.x - g.X, me.y - g.Y, 1f)) lp.MyPhysics.RpcClimbLadder(Gears[Hole0 + i]);
    }

    // ---- 大湯の湯の残り (1 = いつもどおり・0 = 空) ----

    private static float Level(float now)
    {
        if (_drainAt < 0f) return 1f;
        float t = now - _drainAt - PullSec;
        if (t <= 0f) return 1f;
        if (t < DrainSec) return 1f - t / DrainSec;
        t -= DrainSec + DrySec;
        return t <= 0f ? 0f : t < FillSec ? t / FillSec : 1f;
    }

    private static float _level = 1f;

    // SkyBath.Depth から: 大湯の中の点の深さを、残りの湯に合わせて浅くする
    internal static float Shallow(float x, float y, float deep)
    {
        if (_level >= 1f || x < _bedX || x > _bedX + 16.4f || y < _bedY || y > _bedY + 10.2f) return deep;
        float d = deep - (1f - _level) * 0.6f;
        return d > 0f ? d : 0f;
    }

    // ---- 毎回 (Athanasios.Tick から・FixedUpdate)。x, y = 画面が見ている所 ----

    private static bool Seen(float x, float y, float more) => FxMath.Abs(x - _x) < 10f + more && FxMath.Abs(y - _y) < 6.5f + more;

    internal static void Tick(float x, float y)
    {
        if (!_ship) return;
        _x = x; _y = y;
        float now = SkyClock.Now;
        for (int i = Live.Count - 1; i >= 0; i--) if (!Live[i].Pc) Live.RemoveAt(i); // 乗ったまま抜けた人
        var lp = PlayerControl.LocalPlayer;
        // 時戻しで始まりより前へ戻った
        if (_steamAt > now) _steamAt = -1f;
        if (_drainAt > now) _drainAt = -1f;
        if (_trainAt > now) _trainAt = -1f;
        if (_wheelAt > now) _wheelAt = -9f;
        if (_steamAt >= 0f && now - _steamAt > SteamSec) _steamAt = -1f;
        if (_drainAt >= 0f && now - _drainAt > PullSec + DrainSec + DrySec + FillSec)
            _drainAt = -1f;
        float was = _level;
        _level = Level(now);
        if (!SkyClock.Back && was <= 0f && _level > 0f) Hearing.At("ath_gk_hari", _drain.x, _drain.y, 13f, 0.7f);
        bool spa = !SkyGates.IsClosed(_top.x, _top.y) && !SkyGates.IsClosed(_bottom.x, _bottom.y);
        Turn(ZipTop, spa); Turn(ZipBottom, spa);
        // 列車は、止まっている時と発車の鐘の間だけ、空いている車両に乗れる
        bool open = Waiting(now) || now < _trainAt + BellSec;
        for (int i = 0; i < Seats; i++)
        {
            bool free = open;
            foreach (var q in Live) free &= q.Gear != Car0 + i;
            if (free) { CarAt(i, now, out float cx, out float cy); Gears[Car0 + i].transform.position = FxMath.V3(cx, cy - 0.2f, 0f); }
            Turn(Car0 + i, free);
        }
        Turn(Chain, !SkyGates.IsClosed(_pull.x, _pull.y));
        Turn(Drain, _level <= 0f && !SkyGates.IsClosed(_drain.x, _drain.y));
        for (int i = 0; i < HoleMax; i++)
        {
            TickGap(i, now, lp);
            Turn(Hole0 + i, Gaps[i].Born >= 0f && now - Gaps[i].Born is > 0.2f and < HoleSec);
        }
        for (int i = 0; i < Count; i++)
        {
            if (Busy[i] <= 0f) continue;
            float wait = Busy[i] - now;
            if (wait <= 0f || now < UsedAt[i]) { Ready(i); continue; } // 待ち終わり・時戻しで使う前へ戻った
            Gears[i].CoolDown = wait;
        }
        Show();
        Ring(now);
        Collide(now, lp);
        Fog(now, lp);
        Sounds(now, lp);
    }

    private static void Turn(int i, bool on)
    {
        if (Shown[i] == on) return;
        Shown[i] = on;
        if (!on) Gears[i].SetOutline(false, false); // 近くにいる間に使えなくなると、縁の光が残る
        Gears[i].gameObject.SetActive(on);
    }

    // 2 つの握り棒は、動いている人に合わせて入れ違いに動く
    private static void Show()
    {
        float a = 0f, b = 1f;
        bool za = false, zb = false;
        foreach (var q in Live)
        {
            if (q.Gear == ZipTop) { a = Slide(q.T, true); za = true; }
            else if (q.Gear == ZipBottom) { b = 1f - Slide(q.T, false); zb = true; }
        }
        if (za && !zb) b = 1f - a;
        if (zb && !za) a = 1f - b;
        Bar(0, a, -0.045f);
        Bar(1, b, 0.045f);
        float now = SkyClock.Now, w = now - _wheelAt;
        Train(Frame);
        int turn = w >= 0f && w < TurnSec ? (int)(w / TurnSec * 24f) % 8 : 0;
        if (turn != _turnAt)
        {
            _turnAt = turn;
            for (int i = 0; i < 2; i++) if (Wheels[i]) Wheels[i].sprite = Pic("ben" + turn);
        }
        float c = _drainAt < 0f ? -1f : now - _drainAt;
        int pull = c < 0f ? 0 : c < PullSec ? (int)(c / PullSec * 4.99f) : c < 1.3f ? (int)((1.3f - c) / 0.8f * 4.99f) : 0;
        pull = Math.Clamp(pull, 0, 4);
        if (pull != _pullAt && _chain) { _pullAt = pull; _chain.sprite = Pic("kusari" + pull); }
        int bed = _level >= 1f ? -1 : Math.Min(7, (int)((1f - _level) * 8f));
        if (bed == _bedAt || !_bed) return;
        _bedAt = bed;
        _bed.enabled = bed >= 0;
        _mouth.enabled = bed >= 6;
        if (bed < 0 || !_bedSheet) return;
        var s = Cells["bed"];
        if (!Beds[bed])
        {
            Beds[bed] = Sprite.Create(_bedSheet, new Rect(bed % BedCols * s.W, _bedSheet.height - (bed / BedCols + 1) * s.H, s.W, s.H), FxMath.V2(0f, 0f), s.Low, 0, SpriteMeshType.FullRect);
            Beds[bed].hideFlags = HideFlags.DontUnloadUnusedAsset;
        }
        _bed.sprite = Beds[bed];
    }

    private static void Bar(int i, float p, float side)
    {
        if (!Bars[i] || p == BarAt[i]) return;
        BarAt[i] = p;
        float y = RopeTop + (RopeLow - RopeTop) * p;
        Bars[i].transform.position = FxMath.V3(_top.x + (_bottom.x - _top.x) * p + (p is > 0.01f and < 0.99f ? 0f : side), y, AirZ + 0.01f);
    }

    private static void Train(float now)
    {
        for (int i = 0; i < Seats; i++)
        {
            CarAt(i, now, out float x, out float y);
            if (x == CartAt[i] && !SkyClock.Back || !Carts[i]) continue;
            CartAt[i] = x;
            Carts[i].transform.position = FxMath.V3(x, y, (y + BodyLift) / 1000f);
        }
    }

    // ---- 蒸気 ----

    private static float Fog(float now) => _steamAt < 0f ? 0f : FxMath.Clamp(FxMath.Min((now - _steamAt) / SteamRise, (SteamSec - (now - _steamAt)) / SteamFall), 0f, 1f);

    private static void Fog(float now, PlayerControl lp)
    {
        float k = Fog(now);
        if (k <= 0f)
        {
            VisionMul = 1f;
            if (_fogShown) { _fogShown = false; foreach (var p in Puffs) if (p) p.enabled = false; }
            return;
        }
        _fogShown = true;
        int n = 0;
        float near = 99f;
        var me = lp ? lp.GetTruePosition() : FxMath.V2(_x, _y);
        for (int i = 0; i < Vents.Count; i++)
        {
            var v = Vents[i];
            float dx = v.x - me.x, dy = (v.y - me.y) * 1.3f, d = dx * dx + dy * dy;
            if (d < near) near = d;
            if (FxMath.Abs(v.x - _x) > FogSeeX || FxMath.Abs(v.y - _y) > FogSeeY) continue;
            for (int j = 0; j < PuffsPer && n < MaxPuffs; j++, n++)
            {
                // 噴き出し口から立ち、ふくらみながらゆっくり流れて薄れる。時刻だけで決まるので逆へも戻る
                float seed = i * 2.399f + j * 1.27f, life = 3.6f, u = (now / life + seed * 0.37f) % 1f;
                float fade = 4f * u * (1f - u), size = (1.9f + 1.7f * u) * (0.7f + 0.3f * k);
                float x = v.x + FxMath.Sin(seed * 3.1f) * 1.35f + FxMath.Sin(now * 0.35f + seed) * 0.35f, y = v.y + FxMath.Cos(seed * 2.3f) * 0.8f + 0.8f * u;
                float tone = 0.56f + 0.16f * (0.5f + 0.5f * FxMath.Sin(seed * 5.7f)); // かたまりごとに少し濃さを変える
                var p = Puffs[n];
                p.enabled = true;
                p.transform.position = FxMath.V3(x, y, -1.6f - 0.002f * n);
                p.transform.localScale = FxMath.V3(size * 1.35f, size * 1.2f, 1f);
                p.transform.localRotation = FxMath.RotZ(seed * 97f + 14f * u);
                p.color = new Color(tone, tone + 0.02f, tone + 0.05f, k * FxMath.Min(1f, fade * 1.8f));
            }
        }
        for (; n < MaxPuffs; n++) if (Puffs[n].enabled) Puffs[n].enabled = false;
        bool inside = lp && lp.Data != null && !lp.Data.IsDead && near < FogNear * FogNear;
        float to = inside ? 1f - (1f - FogVision) * k : 1f;
        VisionMul += (to - VisionMul) * 0.12f;
    }

    // ---- 鳴り続ける音 ----

    private static void Sounds(float now, PlayerControl lp)
    {
        bool zip = false;
        float zx = 0f, zy = 0f;
        foreach (var q in Live)
        {
            if (q.Gear <= ZipBottom) { zip = true; zx = q.LastX; zy = q.LastY; }
        }
        Play(0, zip, zx, zy, 1f);
        bool train = _trainAt >= 0f && now > _trainAt + BellSec && now < _trainAt + _trainSec;
        float cx = 0f, cy = 0f, far = 1e9f;
        if (train)
            for (int i = 1; i < Seats; i += Cars) // 2 本のうち近い方
            {
                CarAt(i, now, out float x, out float y);
                float d = (x - _x) * (x - _x) + (y - _y) * (y - _y);
                if (d < far) { far = d; cx = x; cy = y; }
            }
        Play(1, train, cx, cy, 1f);
        float fog = Fog(now), sx = 0f, sy = 0f, best = 1e9f;
        if (fog > 0f)
            foreach (var v in Vents) { float dx = v.x - _x, dy = v.y - _y, d = dx * dx + dy * dy; if (d < best) { best = d; sx = v.x; sy = v.y; } }
        Play(2, fog > 0f, sx, sy, fog);
    }

    private static void Play(int i, bool on, float x, float y, float gain)
    {
        var s = Hum[i];
        if (!s) return;
        float vol = 0f;
        if (on && !MeetingHud.Instance && !SkyClock.Back)
        {
            float dx = x - _x, dy = y - _y, d = FxMath.Sqrt(dx * dx + dy * dy);
            vol = FxMath.Clamp(1f - (d - 2f) / HumFar[i], 0f, 1f);
            vol *= vol * gain * HumVol[i] * AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
            if (vol > 0f) s.panStereo = FxMath.Clamp(dx / 10f, -0.7f, 0.7f);
        }
        bool play = vol > 0.003f;
        if (play && !s.isPlaying)
        {
            if (!s.clip) s.clip = Hearing.Clip(HumClip[i]);
            if (!s.clip) return;
            s.volume = 0f;
            s.Play();
        }
        if (!s.isPlaying) return;
        float v = s.volume + (vol - s.volume) * 0.25f;
        s.volume = v;
        if (!play && v < 0.004f) s.Stop();
    }

    internal static void Clear()
    {
        if (_ship is null) return; // 試合の終わりは船が先に消えているので、Unity の生き死にでは見ない (見ると前の試合の表が残る)
        Drop(null);
        if (_ship) _ship.Ladders = _was;
        foreach (var sp in Pics.Values) if (sp) UnityEngine.Object.Destroy(sp);
        for (int i = 0; i < Beds.Length; i++) { if (Beds[i]) UnityEngine.Object.Destroy(Beds[i]); Beds[i] = null; }
        Pics.Clear(); Cells.Clear(); Vents.Clear(); Halls.Clear(); Keep.Clear(); Spare.Clear(); Stops.Clear(); Cross.Clear(); Poles.Clear(); Glows.Clear();
        Array.Clear(Gears, 0, Count);
        Array.Clear(Gaps, 0, HoleMax);
        _ship = null;
        _was = null;
        _root = null;
        _sheet = _bedSheet = null;
        _bed = _chain = _mouth = null;
        _steamAt = _drainAt = -1f;
        _wheelAt = -9f;
        _bedAt = -2;
        _turnAt = _pullAt = 0;
        for (int i = 0; i < 2; i++) BarAt[i] = -1f;
        Array.Clear(CartAt, 0, Seats);
        _trainAt = -1f;
        _side = 0;
        _hitAt = -9f;
        _ringAt = 0;
        _shoveT = 1f;
        _level = VisionMul = 1f;
        _fogShown = false;
    }

    // ---- 確かめ用 ----

    internal static Vector2 At(int k) => Gears[k] ? (Vector2)Gears[k].transform.position : default;

    internal static string Describe()
    {
        if (!_ship) return "gears off";
        int open = 0;
        foreach (var g in Gaps) if (g.Born >= 0f) open++;
        float now = SkyClock.Now;
        string dead = "";
        foreach (var b in UnityEngine.Object.FindObjectsOfType<DeadBody>()) if (b) dead += $" body={b.ParentId}@{b.transform.position.x:0.0},{b.transform.position.y:0.0}";
        return $"gears vents={Vents.Count} halls={Halls.Count} riding={Live.Count} rides={Rides} falls={Falls} hits={Hits} ring={_ringAt} trips={DuelTumble.Trips} gaps={open}/{Opened} steam={Fog(now):0.00} vision={VisionMul:0.00} level={_level:0.00}{dead}";
    }
}
