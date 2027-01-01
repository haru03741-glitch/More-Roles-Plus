using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルドの下の階 = 腹の中の格納庫と、左隣の乗船口 (EntryRoom)。逃げてきたマップでの化物との戦いはここから始まる。
// 小さな船で来たマップ (ミラHQ・ポーラス・ファングル):
// 係留台に収まった小さな船 (ロビーと同じ大きさ) の船室に立ち、後ろの蓋が渡し板になって下りたら歩いて降りる。
// 小さな船は後ろの蓋を閉じて停まっているだけで、エアシップから橋を渡って来た人は乗船口から始まる。
// 手前の折り返しの階段を上がると倉庫、機械の通路の階段を上がると食堂の床の昇降口から船内へ出る。戦いの間は開いたままで、何度でも行き来できる (Hangar.Floor.cs)。
// 空間はマップの外 (Annex)。戦いの始まりの合図で全員の端末が自分で開くので、電文は要らない
internal static partial class Hangar
{
    internal const float WalkSec = 16f;      // 操縦席が空いたまま船体が減り始めるまでに足す、格納庫を抜ける時間
    private const byte Kind = 9;            // Annex の空間の種類 (会場と重ならない番号)
    // 部屋の真ん中の置き場と、床の奥行き。戦いではマップの外 (会場の置き場からも離す)・ロビーでは本編のロビーの船が口に合う所
    private const float BattleX = -24.5f, BattleY = 40f, BattleFloorZ = 5f;
    private static float Cx = BattleX, Cy = BattleY, FloorZ = BattleFloorZ;
    private static float F = 1f;            // 左右反転の船では -1。格納庫も船と一緒に裏返す (2 本の階段の並びが船と揃う)
    private static float Wx(float x) => Cx + x * F; // 部屋の座標 → 世界
    private static Rect World(Rect r) => new(Cx + (F > 0f ? r.x : -r.xMax), Cy + r.y, r.width, r.height);
    private const float GlowZ = -1.5f, Ppu = 80f, BodyLift = 0.3636f, HullY = -1.05f;
    private const int ShipLayer = 9, ShadowLayer = 10, GlowOrder = 150;
    private const float ArriveDark = 0.3f, ArriveFade = 0.6f; // 着いた時の暗転
    private const float HatchAt = 0.75f, HatchSec = 1.55f, RoughSec = 2.2f; // 船の後ろの蓋: 下り始め・下りきるまで・壊れた船は引っ掛かりながら
    private const float LampAt = 1.5f;      // 格納庫の灯りが点き始める
    private const float HatchTurn = 1.955f, SeeUp = 0.8146f, SeeDown = 0.58f; // 蓋の回る角度 (立っている所から床まで)・斜め上から見た縦と奥行きの縮み
    private const int StartWait = 2;        // 替えた船の反転が掛かるのを待つコマ

    private static Annex.Venue _venue;
    private static bool _pending, _mine, _open, _byShip; // _byShip = この戦いは小さな船で来た
    private static int _frame;
    private const float ReopenEvery = 3f;   // 開き直せなかった時に、次に試すまで
    private static float _at, _inAt, _reopenAt; // 開いた時・自分が中へ置かれた時・次に開き直してよい時
    private static SpriteRenderer _glow;
    private static readonly List<SpriteRenderer> Lit = new(), Voids = new();
    private static readonly SpriteRenderer[] Beacon = new SpriteRenderer[2];
    private static SpriteRenderer _core;
    private static float _lamp = -1f;
    private static int _tick, _lampStep;
    private static Sprite _base, _ship, _wreck, _cabin, _outArt, _inArt, _glowArt, _soft, _dark;
    private static Sprite[] _things;

    // 足音の変わる所 (部屋の真ん中から): 渡し板・階段・部屋全体
    internal static Rect RampArea => new(HatchX - HatchHalf, RampFoot, HatchHalf * 2f, SillY - RampFoot);
    internal static Rect StairArea => new(DownX - StairHalf, LandS, StairX - DownX + StairHalf * 2f, StairTop - LandS);
    internal static Rect Stair2Area => new(Stair2X - StairHalf, LandS + Stair2Dy, Down2X - Stair2X + StairHalf * 2f, StairTop - LandS);
    // 乗船口 (通路ごと)
    internal static Rect EntryArea => new(EntryX - EntryRoom.HalfW - 0.3f, EntryY + EntryRoom.HallS, L - EntryX + EntryRoom.HalfW + 0.3f, EntryRoom.TunnelEnd - EntryRoom.HallS);
    internal static Rect WholeArea => new(L, Front, R - L, BayT - Front);
    internal static Rect GrateA => new(0.35f, -3.3f, 0.8f, 4.2f);
    internal static Rect GrateB => new(3.5f, -3.3f, 0.8f, 3.5f);
    // 船の中を除いた床 (ロビーでは船の中は本編の床)
    internal static Rect DeckArea => new(L, Front, R - L, SillY - Front);
    internal static Rect AisleArea => new(SplitX, SillY, R - SplitX, T - SillY);

    // 床の発着口か観測窓が画面に映っているか
    internal static bool MouthInView(Camera cam)
    {
        var c = cam.transform.position;
        float hh = cam.orthographicSize * 1.35f, hw = hh * cam.aspect; // 傾いて揺れた画面の隅まで
        return c.y - hh < Cy + WellY1 && c.y + hh > Cy + PaneY0 && FxMath.Abs(c.x - Wx((WellX0 + WellX1) * 0.5f)) < hw + (WellX1 - WellX0) * 0.5f;
    }

    private static SpriteRenderer _hatchOut, _hatchIn;
    private static GameObject _gate;        // 蓋が下りるまで口を塞ぐ当たり
    private static float _hatch;
    private static bool _rough;

    // 自分が格納庫の中にいるか
    internal static bool LocalInside => _open && Annex.LocalInside && Annex.Current == _venue;
    // 画面に映っているのが格納庫の側か (幽霊が他の人を見ている間は、その人のいる所)
    internal static bool ViewInside => _open && Annex.Current == _venue && Annex.ViewRoom >= 0;

    internal static Vector2 Origin => new(Cx, Cy);

    // 乗船口の原点 (内扉の真ん中の足元)。外扉の先が船の左舷の外壁に届き、内扉の前の通路が左の壁の口へつながる所
    private const float EntryX = -20.5f, EntryY = -1.9f;
    private const float WestEnd = -24.2f; // 乗船口まで入れた左の端

    // この戦いで下の階を使うか (スケルドへ替えて戦うマップの全部)
    internal static bool Used => ByShip || EntryRoom.Used;

    // 小さな船で来たマップか (エアシップでは橋を渡って乗船口へ入る)
    private static bool ByShip
    {
        get
        {
            var home = ShipSwap.Home ? ShipSwap.Home : ShipStatus.Instance;
            return ShipSwap.Needed && home && !Voyage.IsAirship(home) && home.Type is ShipStatus.MapType.Hq or ShipStatus.MapType.Pb or ShipStatus.MapType.Fungle;
        }
    }

    // 船の座標から見た部屋の真ん中 (船の真下のどこにあるか)
    internal static Vector2 UnderShip => new(Stairs[0].HoleX - StairX * F, Stairs[0].MapY - StairTop);

    // その人は下の階から始まるか (深淵は抜け殻の所・囚われの人は棺のそば)
    internal static bool StartsHere(PlayerControl p) => p && Used && p.PlayerId != Battle.AbyssId && !Captive.Is(p.PlayerId);

    internal static void Warm()
    {
        if (!Used) return;
        Preload.Image("MapArt", "hangar_base", () => Base());
        Preload.Image("MapArt", "hangar_props", () => Cuts());
        DockWarm();
        Preload.Image("MapArt", "hangar_glow", () => GlowArt());
        StairWarm();
        EntryRoom.Warm();
        Preload.Image("MapArt", "hangar_map", () => MapArt());
        if (Wrecked) Preload.Image("MapArt", "hangar_ship_wreck", () => ShipArt(true));
        else Preload.Image("MapArt", "hangar_ship", () => ShipArt(false));
        Preload.Image("MapArt", "hangar_cabin", () => CabinArt());
        Preload.Image("MapArt", "hangar_hatch_out", () => OutArt());
        Preload.Image("MapArt", "hangar_hatch_in", () => InArt());
        HangarSound.Warm();
    }

    private static bool Wrecked
    {
        get
        {
            var home = ShipSwap.Home ? ShipSwap.Home : ShipStatus.Instance;
            return home && home.Type == ShipStatus.MapType.Fungle;
        }
    }

    // 全景の原点 = 部屋の中心
    private static Sprite Base() => _base ? _base : _base = ButtonIcons.Decode("MapArt", "hangar_base", Ppu, new Vector2(PivotX, BasePivotY));
    private static Sprite ShipArt(bool wreck) => wreck
        ? _wreck ? _wreck : _wreck = ButtonIcons.Decode("MapArt", "hangar_ship_wreck", Ppu, new Vector2(0f, 1f))
        : _ship ? _ship : _ship = ButtonIcons.Decode("MapArt", "hangar_ship", Ppu, new Vector2(0f, 1f));
    // 蓋の絵の基準点 = 敷居の真ん中 (蝶番)
    private static Sprite OutArt() => _outArt ? _outArt : _outArt = ButtonIcons.Decode("MapArt", "hangar_hatch_out", Ppu, OutPivot);
    private static Sprite CabinArt() => _cabin ? _cabin : _cabin = ButtonIcons.Decode("MapArt", "hangar_cabin", Ppu, new Vector2(0f, 1f));
    private static Sprite InArt() => _inArt ? _inArt : _inArt = ButtonIcons.Decode("MapArt", "hangar_hatch_in", Ppu, InPivot);
    private static Sprite GlowArt() => _glowArt ? _glowArt : _glowArt = ButtonIcons.Decode("MapArt", "hangar_glow", Ppu / 4f, new Vector2(PivotX, PivotY));

    private static Sprite Cut(Texture2D tex, float x, float yTop, float w, float h, Vector2 pivot)
    {
        var sp = Sprite.Create(tex, new Rect(x, tex.height - yTop - h, w, h), pivot, Ppu, 0, SpriteMeshType.FullRect);
        sp.hideFlags = HideFlags.HideAndDontSave;
        return sp;
    }

    private static Sprite[] Cuts()
    {
        if (_things != null) return _things;
        var sheet = ButtonIcons.Decode("MapArt", "hangar_props", Ppu, new Vector2(0.5f, 0.5f));
        if (!sheet) return _things = new Sprite[Things.Length];
        var list = new Sprite[Things.Length];
        for (int i = 0; i < list.Length; i++) if (Things[i].Only == 0) list[i] = Cut(sheet.texture, Things[i].Ax, Things[i].Ay, Things[i].W, Things[i].H, new Vector2(0f, 1f));
        return _things = list;
    }

    // 船室 (エアシップから来た時は乗船口) の中に 5 人ずつ 3 列
    internal static Vector2 SpawnFoot(byte id) => EntryRoom.Used ? EntryRoom.SpawnFoot(id, Wx(EntryX), Cy + EntryY) : new(Wx(HatchX) + (id % 5 - 2) * 0.5f, Cy + SillY + 0.26f + id / 5 % 3 * 0.32f);

    // 全員: 替えたスケルドへ移る時に呼ぶ。mine = 自分もここから始める
    internal static void Begin(bool mine)
    {
        End();
        Register();
        Face();
        _pending = true;
        _mine = mine;
        _frame = Time.frameCount;
        EntryRoom.Reset();
        if (mine) FilmKit.Black(1f);
    }

    private static void Register()
    {
        if (_venue != null) return;
        float low = AlcoveS, midY = (low + BayTop) * 0.5f, midX = (WestEnd + R) * 0.5f;
        _venue = new Annex.Venue
        {
            X = BattleX + midX, Y = BattleY + midY, HalfW = (R - WestEnd) * 0.5f + 0.6f, HalfH = (BayTop - low) * 0.5f + 0.6f,
            Build = Build, OwnerExit = true, ExitStep = LandUp + LineDown, FrontZ = FloorZ - 0.02f,
            Place = AnnexPlaces.Hangar, OnMap = MapPos, Stack = () => Origin - UnderShip, Mouths = new Annex.Door[8],
            Damaged = OnDamaged, Frame = (_, _) => AnnexFire.Tick(),
            Builds = true, BuildAt = BuildAt,
            BuildRect = () => FxMath.V4(F > 0f ? Wx(L) : Wx(R), Cy + Front, F > 0f ? Wx(R) : Wx(L), Cy + T),
        };
        // 使う口は、2 本の階段の上の段の途中 (南へ下りて入る)。ほかは越えられない遠くに置く
        for (int i = 0; i < _venue.Mouths.Length; i++) _venue.Mouths[i] = new Annex.Door { X = BattleX, Y = BattleY - 500f, Half = 0.5f, Dir = 0 };
        Annex.Register(Kind, _venue);
    }

    // 仕掛け壁と設計台を立てられる床か: 甲板と機械の通路。床の大扉と観測窓の上・渡し板・2 本の階段の入り込みの前は空ける
    // (扉が開くと足元が無くなる・下りてくる人と上がる人を閉じ込めない)。立っている機械は当たり判定の側で断られる
    private static bool BuildAt(float x, float y)
    {
        x = (x - Cx) * F; y -= Cy;
        if (x <= L || x >= R || y <= Front || y >= (x < SplitX ? SillY : T)) return false;
        if (x > SplitX && y < B) return false;
        if (OnDoors(x, y)) return false;
        if (x > PaneX0 - 0.3f && x < PaneX1 + 0.3f && y > PaneY0 - 0.3f && y < PaneY1 + 0.3f) return false;
        if (x > HatchX - HatchHalf - 0.4f && x < HatchX + HatchHalf + 0.4f && y > RampFoot - 0.8f) return false;
        if (x > AlcoveX0 - 0.3f && x < AlcoveX1 + 0.3f && y < Front + 1.2f) return false;
        return !(x > Stair2X - StairHalf - 0.6f && x < Down2X + StairHalf + 0.6f && y > LandS + Stair2Dy - 1.2f);
    }

    // 替えた船の向きに合わせて、部屋の置き場と階段の口を決める。裏返すと右へ伸びるので、置き場も反対側へ移す
    private static void Face()
    {
        F = ShipSwap.FlipX;
        Cx = BattleX * F; Cy = BattleY; FloorZ = BattleFloorZ;
        _venue.X = Wx((WestEnd + R) * 0.5f);
        for (int i = 0; i < Stairs.Length; i++) _venue.Mouths[2 + 4 * i] = new Annex.Door { X = Wx(Stairs[i].X), Y = Cy + Stairs[i].Line, Half = InnerHalf, Dir = 2, Alt = (byte)i };
    }

    internal static void End()
    {
        if (!_pending && !_open) return;
        if (_mine) FilmKit.Black(0f);
        _pending = _mine = _open = _rejoin = _lastIn = false;
        _doorPanel = null;
        if (_venue != null) Annex.LocalShut(Kind);
        FloorClear();
        UpperClear();
        _hatchOut = _hatchIn = null;
        _gate = null;
        HangarSound.Stop();
        DockClear();
        Lit.Clear();
    }

    private static void Open()
    {
        _pending = false;
        _open = true;
        _byShip = ByShip;
        Face();
        StairsPlace();
        _at = _inAt = Time.time;
        _lamp = -1f;
        _lampStep = 0;
        _hatch = -1f;
        _rough = Wrecked;
        _hatchHeard = false;
        ClearVents();
        UpperTake();
        FloorBuild();
        HangarSound.Floors(Cx, Cy, F);
        bool ok = OpenSpace();
        var lp = PlayerControl.LocalPlayer;
        if (ok && _mine && lp)
        {
            var at = SpawnFoot(lp.PlayerId);
            Annex.LocalPlace(at.x, at.y);
        }
        else if (_mine)
        {
            FilmKit.Black(0f);
            _mine = false;
        }
        Plugin.Logger.LogInfo($"[Hangar] open ok={ok} mine={_mine} flip={ShipSwap.FlipX}");
    }

    private static bool OpenSpace()
    {
        var doors = new Annex.Door[Stairs.Length];
        for (int i = 0; i < doors.Length; i++) doors[i] = new Annex.Door { X = Stairs[i].HoleX, Y = Stairs[i].LineY, Half = InnerHalf, Dir = 2, Alt = (byte)i };
        return Annex.LocalOpen(Kind, doors);
    }

    // FixedUpdate (ShipSwap.Tick から)
    internal static void Tick()
    {
        if (_pending)
        {
            if (!ShipSwap.Swapped || Time.frameCount - _frame < StartWait) return;
            Open();
        }
        if (!_open) return;
        float now = Time.time;
        // 会議で片付いた空間は、会議が済んだら開き直す (戦いの間は行き来できるまま)
        if (!Annex.Busy && !MeetingHud.Instance && !ExileController.Instance && now >= _reopenAt)
        {
            _reopenAt = now + ReopenEvery;
            _hatch = -1f;
            bool ok = OpenSpace();
            if (_rejoin) PutBack(ok);
        }
        // 空間が片付かないまま会議が済んだ時も、暗いままにしない
        if (_rejoin && Annex.Busy && !MeetingHud.Instance) PutBack(Annex.Current == _venue);
        FloorTick();
        MoveHatch(_byShip ? now - _at : 0f); // エアシップから来た時は、停まっている船の蓋は閉じたまま
        EntryRoom.Tick(now - _at);
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        bool inside = LocalInside;
        if (inside) { _lastIn = true; _lastFoot = lp.GetTruePosition(); }
        else if (Annex.Busy) _lastIn = false; // 自分で外へ出た (会議で片付いた時は残す)
        bool view = ViewInside;
        HangarSound.Tick(now, view, Cx, Cy, F);
        if (_mine && !_rejoin) Fade(now, inside);
        if (view) Live(now);
    }

    // ---- 会議の後に中へ戻す ----
    private static bool _lastIn, _rejoin;
    private static Vector2 _lastFoot, _rejoinFoot;

    // 会議が始まる時に自分が中にいたか (foot = 足元)。空間が先に片付いていても、片付く直前の所で答える
    internal static bool WasInside(out Vector2 foot)
    {
        foot = _lastFoot;
        if (!_open) return false;
        if (LocalInside && PlayerControl.LocalPlayer) { foot = PlayerControl.LocalPlayer.GetTruePosition(); return true; }
        return _lastIn && !Annex.Busy;
    }

    // 会議が済んだ: 空間を開き直してから、元いた所へ戻す。それまでは暗くしておく
    internal static void Rejoin(Vector2 foot)
    {
        if (!_open) return;
        _rejoin = _mine = true;
        _rejoinFoot = foot;
        _reopenAt = 0f;
        FilmKit.Black(1f);
    }

    private static void PutBack(bool ok)
    {
        _rejoin = false;
        _inAt = Time.time;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        if (ok) Annex.LocalPlace(_rejoinFoot.x, _rejoinFoot.y);
        else Teleport.Self(Outside(lp.PlayerId) + new Vector2(0f, BodyLift)); // 開き直せない時は、階段を上がった所へ
    }

    // 着いた時の明転
    private static void Fade(float now, bool inside)
    {
        float k = !inside || MeetingHud.Instance ? 0f : 1f - (now - _inAt - ArriveDark) / ArriveFade; // 会議などで先に外へ出されたらすぐ明ける
        if (inside && now - _inAt < ArriveDark) Watch.PlaceCam(PlayerControl.LocalPlayer); // 暗い間に合わせ切る (元の所から流れてくる所を見せない)
        FilmKit.Black(k);
        if (k <= 0f) _mine = false;
    }

    private static bool _hatchHeard;

    // 船の後ろの蓋: 下の縁を蝶番に手前へ倒れ、伸びながら床に付いて渡し板になる。
    // 斜め上から見ているので、途中で板はほぼ真横から見え、そこで外の面から内の面へ替わる
    private static void MoveHatch(float t)
    {
        if (_hatch >= 1f || !_hatchOut || !_hatchIn) return;
        if (!_hatchHeard && t >= HatchAt)
        {
            _hatchHeard = true;
            // 口を塞ぐ当たりがあるので、場所のある音にすると壁の向こうの音としてこもる
            if (LocalInside) Hearing.Self(_rough ? "hangar_hatch_rough" : "hangar_hatch", 0.8f);
        }
        float k = FxMath.Clamp((t - HatchAt) / (_rough ? RoughSec : HatchSec), 0f, 1f);
        // 壊れた船は途中で二度引っ掛かる
        if (_rough) k = k < 0.25f ? k * 1.2f : k < 0.42f ? 0.3f : k < 0.58f ? 0.3f + (k - 0.42f) * 1.9f : k < 0.7f ? 0.604f : 0.604f + (k - 0.7f) * 1.32f;
        else k = k * k * (3f - 2f * k);
        if (k == _hatch) return;
        _hatch = k;
        PoseLid(_hatchOut, _hatchIn, k);
        if (k < 0.96f || !_gate) return;
        Object.Destroy(_gate);
        _gate = null;
    }

    // 蓋の傾き k: 0 = 立って塞いでいる・1 = 床に付いて渡し板になっている
    private static void PoseLid(SpriteRenderer outside, SpriteRenderer ramp, float k)
    {
        float a = k * HatchTurn, tip = FxMath.Cos(a) * SeeUp - FxMath.Sin(a) * SeeDown;
        bool outer = tip > 0f;
        outside.enabled = outer;
        ramp.enabled = !outer;
        if (outer) outside.transform.localScale = FxMath.V3(1f, tip / SeeUp, 1f);
        else
        {
            float grow = FxMath.Clamp((k - 0.5f) * 2f, 0f, 1f);
            ramp.transform.localScale = FxMath.V3(1f, -tip * (1f + (RampLong - 1f) * grow) * HatchHigh / SeeUp / (SillY - RampFoot), 1f);
        }
    }

    // ---- 空間の絵と当たり ----

    private static SpriteRenderer Put(Transform root, string name, Sprite sp, float x, float y, float z, int layer, Material m)
    {
        var go = FxRoot.New(name, layer, root);
        go.transform.position = FxMath.V3(Cx + x, Cy + y, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        if (m) sr.sharedMaterial = m;
        return sr;
    }

    private static void Build(Transform root, List<Annex.Door> doors)
    {
        Lit.Clear();
        Voids.Clear();
        var mat = FuneralHall.ShipRoomMaterial();
        // 部屋は裏返していない向きで組み、最後に部屋の真ん中で裏返す
        var deck = FxRoot.New("MrpHangarDeck", ShipLayer, root).transform;
        Room(deck, mat, 3); // 戦いの間は船の外が見えるよう、どちらも開いたまま
        bool wreck = Wrecked;
        Lit.Add(Put(deck, "MrpHangarCabin", CabinArt(), CabinX, CabinY, FloorZ - 0.002f, ShipLayer, mat));
        for (int i = 0; i < Things.Length; i++)
        {
            ref readonly var p = ref Things[i];
            if (p.Only != (wreck ? 2 : 1)) continue;
            Lit.Add(Put(deck, "MrpHangarProp", ShipArt(wreck), ViewX0 + p.Vx / Ppu, ViewY1 - p.Vy / Ppu, (Cy + p.Sort + BodyLift) / 1000f, ShipLayer, mat));
        }
        float sill = (Cy + SillY + BodyLift) / 1000f;
        Lit.Add(_hatchOut = Put(deck, "MrpHangarHatch", OutArt(), HatchX, SillY, sill - 0.00002f, ShipLayer, mat)); // 船室の人の手前
        Lit.Add(_hatchIn = Put(deck, "MrpHangarRamp", InArt(), HatchX, SillY, FloorZ - 0.003f, ShipLayer, mat));     // 渡し板は人の下
        _hatchIn.enabled = false;
        _hatch = -1f;
        // 名前は、重なる所では先に足した方が出る
        var e = EntryArea;
        AnnexPlaces.Add(AnnexPlaces.Entry, root, false, World(e));
        Walls(deck, true);
        if (F < 0f)
        {
            deck.localScale = FxMath.V3(-1f, 1f, 1f);
            deck.position = FxMath.V3(Cx * 2f, 0f, 0f);
            EntryRoom.Turned(Cx);
        }
        MeetingConsole(root);
        TerrainBuild(root);
    }

    private static SpriteRenderer _doorPanel; // 床の大扉の操作盤

    // 戦いの間は大扉を動かさないので、その操作盤を臨時会議のボタンに使う。
    // 本編の緊急ボタンの台と同じ部品なので、残り回数・サボタージュ中は押せない決まり・機器の設定も食堂のボタンと同じに働く
    private static void MeetingConsole(Transform root)
    {
        var ship = ShipStatus.Instance;
        if (!ship || !_doorPanel) return;
        SystemConsole src = null;
        foreach (var c in ship.GetComponentsInChildren<SystemConsole>(true))
            if (c && c.MinigamePrefab && c.MinigamePrefab.TryCast<EmergencyMinigame>()) { src = c; break; }
        if (!src) { Plugin.Logger.LogWarning("[Hangar] no emergency console"); return; }
        ref readonly var p = ref Things[Lever(Doors)];
        var go = FxRoot.New("MrpHangarMeeting", src.gameObject.layer, root);
        go.transform.position = FxMath.V3(Wx((p.X0 + p.X1) * 0.5f), Cy + p.Y0 - 0.06f, 0f); // 操作盤の当たりのすぐ手前
        var hit = go.AddComponent<BoxCollider2D>();
        hit.isTrigger = true;
        hit.size = FxMath.V2(p.X1 - p.X0, 0.5f);
        var con = go.AddComponent<SystemConsole>();
        con.Image = _doorPanel;
        if (src.Image && src.Image.sharedMaterial) _doorPanel.sharedMaterial = src.Image.sharedMaterial; // そばへ寄ると縁が光る材質
        con.useIcon = src.useIcon;
        con.usableDistance = MeetingReach;
        con.MinigamePrefab = src.MinigamePrefab;
    }
    private const float MeetingReach = 1.3f;

    // 船の無い部屋: 壁の外の闇 (発着口と観測窓の下だけは抜いて、外の景色を見せる)・床と壁・立っている物・灯り。open = 開けておく戸
    private static void Room(Transform root, Material mat, byte open)
    {
        if (!_soft) _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpHangarSoft");
        if (!_dark) _dark = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpHangarDark");
        const float X0 = -34f, X1 = 26f, Y0 = -28f, Y1 = 26f;
        Shade(root, X0, L, Y0, Y1);
        Shade(root, SplitX, X1, Y0, Y1);
        Shade(root, L, SplitX, WellY1 + 0.1f, Y1);
        Shade(root, L, SplitX, Y0, Front - 0.1f);
        Lit.Add(Put(root, "MrpHangarBase", Base(), 0f, 0f, FloorZ, ShipLayer, mat));
        StairsBuild(root, mat);
        EntryRoom.Place(root, Cx + EntryX, Cy + EntryY, FloorZ, mat, Lit);
        DockBuild(root, mat, open);
        var cuts = Cuts();
        for (int i = 0; i < Things.Length; i++)
        {
            ref readonly var p = ref Things[i];
            if (p.Only != 0) continue;
            var sr = Put(root, "MrpHangarProp", cuts[i], ViewX0 + p.Vx / Ppu, ViewY1 - p.Vy / Ppu, (Cy + p.Sort + BodyLift) / 1000f, ShipLayer, mat);
            Lit.Add(sr);
            if (i == Lever(Doors)) _doorPanel = sr;
        }
        _glow = Put(root, "MrpHangarGlow", GlowArt(), 0f, 0f, GlowZ, 0, null);
        _glow.sortingOrder = GlowOrder;
        Beacon[0] = Light(root, LampLX, LampY, 3.8f);
        Beacon[1] = Light(root, LampRX, LampY, 3.8f);
        _core = Light(root, 2.6f, 3.4f, 4.2f);
    }

    private static void Shade(Transform root, float x0, float x1, float y0, float y1)
    {
        var sr = Put(root, "MrpHangarVoid", _dark, (x0 + x1) * 0.5f, (y0 + y1) * 0.5f, FloorZ + 0.5f, 0, null);
        sr.color = Color.black;
        Voids.Add(sr);
        var s = _dark.bounds.size;
        sr.transform.localScale = FxMath.V3((x1 - x0) / s.x, (y1 - y0) / s.y, 1f);
    }

    private static SpriteRenderer Light(Transform root, float x, float y, float size)
    {
        var sr = Put(root, "MrpHangarLight", _soft, x, y, GlowZ - 0.01f, 0, null);
        sr.sortingOrder = GlowOrder + 1;
        sr.color = Color.clear;
        float s = size / _soft.bounds.size.x;
        sr.transform.localScale = FxMath.V3(s, s, 1f);
        return sr;
    }

    // cabin = 自作の船室も作る (ロビーでは本編の船の中がそのまま船室)
    private static void Walls(Transform root, bool cabin)
    {
        float f = Front + 0.12f, l = L + 0.2f, top = StairTop + 0.02f, half = StairHalf, up = StairLine + (cabin ? 0.8f : -0.45f); // ロビーでは昇降口が閉まっている
        float dl = DownX - half, dr = DownX + half, ul = StairX - half, ur = StairX + half, s0 = LandS + 0.08f;
        // 名前で壊す処理から守る (boundary)
        var solid = FxRoot.New("MrpAnnexBoundary", ShipLayer, root);
        // 階段の上に見えている上の階の床には、下の階の人が乗れない。下りの段にいる人も、その床と柱に体が掛からない所まで
        float slab = SlabHalf + SlabGap, north = StairTop + SlabUp + SlabFront, sl = StairX - slab, sr = StairX + slab;
        // 部屋の外周: 左の壁の口から手前へ下り、倉庫への階段 (手前の壁の外の入り込み) を回って、左の壁の口の奥まで
        Edge(solid, l, GateS, l, f, dl, f, dl, s0, ur, s0, ur, up, ul, up, ul, LandN, sl, LandN, sl, north, sr, north, sr, f,
            SplitX - 0.05f, f, SplitX - 0.05f, B + 0.22f, R, B + 0.22f, R, T, SplitX, T, SplitX, BayT, l, BayT, l, GateN);
        // 食堂への階段 (床の上に立つ・左右が逆): 段の内側と、外から入れない外側
        dl = Down2X - half; dr = Down2X + half; ul = Stair2X - half; ur = Stair2X + half;
        s0 += Stair2Dy; f += Stair2Dy; top += Stair2Dy; up += Stair2Dy; north += Stair2Dy;
        sl = Stair2X - slab; sr = Stair2X + slab;
        float n = LandN + Stair2Dy, front = LandS + Stair2Dy - 0.6f, o = 0.14f;
        Edge(solid, dr, f, dr, s0, ul, s0, ul, up, ur, up, ur, n, sr, n, sr, north, sl, north, sl, f, ul - o, f, ul - o, front, dr + o, front, dr + o, f, dr, f);
        Edge(solid, SplitX, top, SplitX, T); // 階段の裏から船の脇へ回り込ませない
        // 船体 (口の所だけ開ける)・船室の中 (両側の腰掛けの内側)・渡し板の上の方の両脇
        float hl = HatchX - HatchHalf, hr = HatchX + HatchHalf, seat = HatchHalf - 0.42f, back = CabinBack - 0.55f, rail = RampFoot + 0.55f;
        Edge(solid, LampLX, HullY, hl, HullY);
        Edge(solid, hr, HullY, LampRX, HullY);
        if (cabin)
        {
            Edge(solid, hl, rail, hl, SillY, HatchX - seat, SillY + 0.12f, HatchX - seat, back, HatchX + seat, back, HatchX + seat, SillY + 0.12f, hr, SillY, hr, rail);
            _gate = FxRoot.New("MrpAnnexBoundary", ShipLayer, root);
            Edge(_gate, hl, SillY + 0.1f, hr, SillY + 0.1f);
        }
        else
        {
            Edge(solid, hl, rail, hl, SillY);
            Edge(solid, hr, rail, hr, SillY);
        }
        foreach (var p in Things)
            if (p.Solid) Box(solid, p.X0, p.X1, p.Y0, p.Y1);
        foreach (var b in Behind) Box(solid, b.x, b.y, b.z, b.w);
        if (!cabin) return;
        // 視界は壁の絵の上の端で切る (正面の壁の絵が影に沈まない)。左の壁の口の奥は乗船口の側の線へつなぐ
        var shade = FxRoot.New("MrpAnnexBoundary", ShadowLayer, root);
        // 階段の入り込みの脇の壁は低いので、手前の壁の線は入り込みの奥まで下げる (段の途中で部屋が影に沈まない)
        float wall = EntryY + EntryRoom.HallShade, low = Front - 0.3f, south = B - 0.3f, side = SplitX + 0.3f;
        Edge(shade, L, EntryY + EntryRoom.HallS - 0.3f, L, low, AlcoveX0, low, AlcoveX0, AlcoveS, AlcoveX1, AlcoveS, AlcoveX1, low, side, low, side, south, R, south, R, WallTop, SplitX, WallTop, SplitX, BayTop, L, BayTop, L, wall);
    }

    private static void Box(GameObject go, float x0, float x1, float y0, float y1) => Edge(go, x0, y0, x1, y0, x1, y1, x0, y1, x0, y0);

    private static void Edge(GameObject go, params float[] xy)
    {
        var t = go.transform;
        var pts = new Vector2[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = t.InverseTransformPoint(FxMath.V3(Cx + xy[i * 2], Cy + xy[i * 2 + 1], 0f));
        go.AddComponent<EdgeCollider2D>().points = pts;
    }

    // 中にいる間: 着いてから灯りが 2 段で点く・警告灯が交互に回る・炉心がゆっくり脈打つ (3 tick に 1 回)
    private static void Live(float now)
    {
        if ((++_tick % 3) != 0) return;
        float t = now - _at - LampAt, lamp = t < 0f ? 0.36f : t < 0.1f ? 0.8f : t < 0.22f ? 0.48f : t < 0.8f ? 0.72f : 1f;
        int step = t < 0f ? 0 : t < 0.8f ? 1 : 2;
        if (step != _lampStep)
        {
            _lampStep = step;
            Hearing.Self("station_up", step == 1 ? 0.4f : 0.3f, step == 1 ? 0.9f : 1.1f);
        }
        if (lamp != _lamp)
        {
            _lamp = lamp;
            foreach (var s in Lit) if (s) s.color = FxMath.Rgba(lamp, lamp, lamp, 1f);
            if (_glow) _glow.color = FxMath.Rgba(1f, 1f, 1f, lamp);
            EntryRoom.Show(lamp);
            AnnexPoolArt.SetTint(FxMath.Rgba(lamp, lamp, lamp, 1f));
        }
        Glimmer(now);
    }

    // 警告灯が交互に回る・炉心がゆっくり脈打つ
    private static void Glimmer(float now)
    {
        for (int i = 0; i < 2; i++)
        {
            float s = FxMath.Sin(now * 4.4f + i * 3.14159f);
            if (Beacon[i]) Beacon[i].color = FxMath.Rgba(1f, 0.16f, 0.1f, s > 0f ? 0.5f * s * s : 0f);
        }
        if (_core) _core.color = FxMath.Rgba(0.3f, 0.85f, 1f, 0.14f + 0.07f * FxMath.Sin(now * 1.9f));
        DockGlimmer(now);
    }

    internal static string Describe() =>
        $"used={Used} pending={_pending} open={_open} mine={_mine} hatch={_hatch:0.00} floor={Stairs[0].T:0.00}/{Stairs[1].T:0.00} line={Stairs[0].HoleX:0.##},{Stairs[0].LineY:0.##}/{Stairs[1].HoleX:0.##},{Stairs[1].LineY:0.##} entry[{EntryRoom.Describe()}] sight={(FloorSight.On ? FloorSight.Shown : -1f):0.00} lamp={_lamp:0.00} sound[{HangarSound.Describe()}]";
}
