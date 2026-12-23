using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルドの腹の中の格納庫。小さな船で逃げてきたマップ (ミラHQ・ポーラス・ファングル) では、化物との戦いはここから始まる:
// 係留台に収まった小さな船の渡し板の前に立ち、機械の間を抜けて奥の階段を上がると、倉庫の東の廊下の扉から船内へ出る (一方通行)。
// 空間はマップの外 (Annex)。戦いの始まりの合図で全員の端末が自分で開くので、電文は要らない
internal static partial class Hangar
{
    internal const float WalkSec = 8f;      // 操縦席が空いたまま船体が減り始めるまでに足す、格納庫を抜ける時間
    private const byte Kind = 9;            // Annex の空間の種類 (会場と重ならない番号)
    private const float Cx = -40f, Cy = 40f; // マップの外・会場の置き場からも離す
    // 廊下の扉 (反転していないスケルドの座標・北の壁の足元)
    private const float DoorX = 2.84f, DoorY = -11.73f, DoorHalf = 0.52f, DoorZ = 7.9f;
    private const float FloorZ = 5f, GlowZ = -1.5f, Ppu = 100f, BodyLift = 0.3636f;
    private const int ShipLayer = 9, ShadowLayer = 10, GlowOrder = 150;
    private const float FadeOut = 0.24f, FadeIn = 0.4f;      // 階段を抜ける時の暗転
    private const float ArriveDark = 0.35f, ArriveFade = 0.8f; // 着いた時の暗転
    private const float DoorMove = 0.28f, DoorHold = 1.3f;
    private const int StartWait = 2;        // 替えた船の反転が掛かるのを待つコマ

    private static Annex.Venue _venue;
    private static bool _pending, _mine, _open;
    private static int _frame;
    private static float _at, _leaveAt = -1f, _outAt = -1f, _doorUntil = -1f, _doorT;
    private static SpriteRenderer _glow, _door;
    private static readonly List<SpriteRenderer> Lit = new();
    private static readonly SpriteRenderer[] Beacon = new SpriteRenderer[2];
    private static SpriteRenderer _core;
    private static float _lamp = -1f;
    private static int _doorFrame = -1, _tick, _lampStep;
    private static Sprite _base, _wreck, _glowArt, _soft, _dark;
    private static Sprite[] _things, _doors;

    // 自分が格納庫の中にいるか
    internal static bool LocalInside => _open && Annex.LocalInside && Annex.Current == _venue;

    // 廊下の扉の前 (足元)
    internal static Vector2 Outside(byte id) => new(DoorX * ShipSwap.FlipX + (id % 5 - 2) * 0.25f, DoorY - 0.45f);

    // この戦いは格納庫から始まるか (小さな船で来たマップだけ・エアシップでは渡し板から直接乗り移る)
    internal static bool Used
    {
        get
        {
            var home = ShipSwap.Home ? ShipSwap.Home : ShipStatus.Instance;
            return ShipSwap.Needed && home && !Voyage.IsAirship(home) && home.Type is ShipStatus.MapType.Hq or ShipStatus.MapType.Pb or ShipStatus.MapType.Fungle;
        }
    }

    // その人は格納庫から始まるか (深淵は抜け殻の所・囚われの人は棺のそば)
    internal static bool StartsHere(PlayerControl p) => p && Used && p.PlayerId != Battle.AbyssId && !Captive.Is(p.PlayerId);

    internal static void Warm()
    {
        if (!Used) return;
        Preload.Image("MapArt", "hangar_base", () => Base());
        Preload.Image("MapArt", "hangar_props", () => Cuts());
        Preload.Image("MapArt", "hangar_glow", () => GlowArt());
        Preload.Image("MapArt", "hangar_door", () => DoorArt());
        if (Wrecked) Preload.Image("MapArt", "hangar_wreck", () => WreckArt());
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
    private static Sprite Base() => _base ? _base : _base = ButtonIcons.Decode("MapArt", "hangar_base", Ppu, new Vector2(0.5f, 0.4454545f));
    private static Sprite WreckArt() => _wreck ? _wreck : _wreck = ButtonIcons.Decode("MapArt", "hangar_wreck", Ppu, new Vector2(0.5f, 0.5f));
    private static Sprite GlowArt() => _glowArt ? _glowArt : _glowArt = ButtonIcons.Decode("MapArt", "hangar_glow", Ppu / 4f, new Vector2(0.5f, 0.4454545f));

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
        for (int i = 0; i < list.Length; i++) list[i] = Cut(sheet.texture, Things[i].Ax, Things[i].Ay, Things[i].W, Things[i].H, new Vector2(0f, 1f));
        return _things = list;
    }

    private static Sprite[] DoorArt()
    {
        if (_doors != null) return _doors;
        var sheet = ButtonIcons.Decode("MapArt", "hangar_door", Ppu, new Vector2(0.5f, 0.5f));
        var list = new Sprite[DoorFrames];
        if (sheet)
        {
            float w = sheet.texture.width / (float)DoorFrames;
            for (int i = 0; i < DoorFrames; i++) list[i] = Cut(sheet.texture, w * i, 0f, w, sheet.texture.height, new Vector2(0.5f, DoorPivotY));
        }
        return _doors = list;
    }

    // 渡し板の前に 5 人ずつ 3 列
    internal static Vector2 SpawnFoot(byte id) => new(Cx - 6.9f + id % 5 * 0.9f, Cy - 2.35f - id / 5 % 3 * 0.42f);

    // 全員: 替えたスケルドへ移る時に呼ぶ。mine = 自分もここから始める
    internal static void Begin(bool mine)
    {
        End();
        Register();
        _pending = true;
        _mine = mine;
        _frame = Time.frameCount;
        if (mine) FilmKit.Black(1f);
    }

    private static void Register()
    {
        if (_venue != null) return;
        float midY = (B + WallTop) * 0.5f;
        _venue = new Annex.Venue
        {
            X = Cx, Y = Cy + midY, HalfW = R + 0.6f, HalfH = (WallTop - B) * 0.5f + 0.6f,
            Build = Build, OwnerExit = true, ExitOnly = true, ExitStep = 0.34f, FrontZ = FloorZ - 0.02f, Passed = Passed,
        };
        // 口は使わない (階段の上で Annex.LocalLeave を呼ぶ)。越えられない遠くに置く
        for (int i = 0; i < 4; i++) _venue.Mouths[i] = new Annex.Door { X = Cx, Y = Cy - 500f, Half = 0.5f, Dir = 0 };
        Annex.Register(Kind, _venue);
    }

    internal static void End()
    {
        if (!_pending && !_open) return;
        if (_mine) FilmKit.Black(0f);
        if (_leaveAt >= 0f && PlayerControl.LocalPlayer) PlayerControl.LocalPlayer.moveable = true;
        _pending = _mine = _open = false;
        _leaveAt = _outAt = -1f;
        if (_venue != null) Annex.LocalShut(Kind);
        if (_door) Object.Destroy(_door.gameObject);
        _door = null;
        Lit.Clear();
    }

    private static void Open()
    {
        _pending = false;
        _open = true;
        _at = Time.time;
        _lamp = -1f;
        _lampStep = 0;
        _doorUntil = -1f;
        _doorT = 0f;
        _doorFrame = -1;
        BuildDoor();
        bool ok = Annex.LocalOpen(Kind, new[] { new Annex.Door { X = DoorX * ShipSwap.FlipX, Y = DoorY, Half = DoorHalf, Dir = 0 } });
        var lp = PlayerControl.LocalPlayer;
        if (ok && _mine && lp)
        {
            var at = SpawnFoot(lp.PlayerId);
            Annex.LocalPlace(at.x, at.y);
            Hearing.Self("noise_steam", 0.4f, 0.8f);
            Hearing.Self("grip_stop", 0.7f, 0.9f);
        }
        else if (_mine)
        {
            FilmKit.Black(0f);
            _mine = false;
        }
        Plugin.Logger.LogInfo($"[Hangar] open ok={ok} mine={_mine} flip={ShipSwap.FlipX}");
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
        MoveDoor(now);
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        bool inside = LocalInside;
        if (_mine) Fade(now, lp, inside);
        if (inside) Live(now);
    }

    // 着いた時の明転・階段を上がりきった時の暗転と、廊下へ出た後の明転
    private static void Fade(float now, PlayerControl lp, bool inside)
    {
        if (_outAt >= 0f)
        {
            float k = 1f - (now - _outAt) / FadeIn;
            FilmKit.Black(k);
            if (k <= 0f) { _outAt = -1f; _mine = false; }
            return;
        }
        if (!inside || MeetingHud.Instance)
        {
            // 会議などで先に外へ出された
            FilmKit.Black(0f);
            if (_leaveAt >= 0f) lp.moveable = !MeetingHud.Instance;
            _leaveAt = -1f;
            _mine = false;
            return;
        }
        if (_leaveAt >= 0f)
        {
            float k = (now - _leaveAt) / FadeOut;
            FilmKit.Black(k);
            if (k < 1f) return;
            _leaveAt = -1f;
            lp.moveable = true;
            Annex.LocalLeave();
            _outAt = now;
            return;
        }
        float t = now - _at;
        if (t < ArriveDark + ArriveFade + 0.1f) FilmKit.Black(1f - (t - ArriveDark) / ArriveFade);
        Vector2 foot = lp.GetTruePosition();
        if (foot.y - Cy < StairTop - 0.3f || FxMath.Abs(foot.x - Cx - StairX) > StairHalf || !lp.moveable) return;
        _leaveAt = now;
        lp.moveable = false;
        if (lp.MyPhysics && lp.MyPhysics.body) lp.MyPhysics.body.velocity = Vector2.zero;
        Hearing.Self("noise_flt_gate_open", 0.45f, 1.25f);
    }

    // 誰かが廊下へ出た (全員の端末で): 扉が開き、少しして閉まる
    private static void Passed(byte id, byte door, bool into, bool local)
    {
        if (into || !_door) return;
        if (_doorT <= 0f && !local) Hearing.At("noise_flt_gate_open", _door.transform.position.x, DoorY, 8f, 0.45f, pitch: 1.25f);
        if (local) _doorT = 1f; // 自分が出た時は、もう開いた扉の前に立っている
        _doorUntil = Time.time + DoorHold;
    }

    private static void MoveDoor(float now)
    {
        if (!_door) return;
        float to = now < _doorUntil ? 1f : 0f;
        if (_doorT != to)
        {
            if (to == 0f && _doorT == 1f) Hearing.At("noise_gat_lower", _door.transform.position.x, DoorY, 8f, 0.4f, pitch: 1.2f);
            float step = Time.fixedDeltaTime / DoorMove;
            _doorT = to > _doorT ? FxMath.Min(1f, _doorT + step) : FxMath.Max(0f, _doorT - step);
        }
        int f = (int)(_doorT * (DoorFrames - 1) + 0.5f);
        if (f == _doorFrame) return;
        _doorFrame = f;
        _door.sprite = DoorArt()[f];
    }

    private static void BuildDoor()
    {
        var go = FxRoot.New("MrpHangarDoor", ShipLayer);
        go.transform.position = FxMath.V3(DoorX * ShipSwap.FlipX, DoorY, DoorZ);
        _door = go.AddComponent<SpriteRenderer>();
        var m = FuneralHall.ShipRoomMaterial();
        if (m) _door.sharedMaterial = m; // 部屋の絵と同じ材質: 壁が壊れたら扉も同じ形に抜ける
        MoveDoor(Time.time);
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
        var mat = FuneralHall.ShipRoomMaterial();
        // 壁の外は何も無い闇 (星空を隠す)
        if (!_dark) _dark = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpHangarDark");
        var dark = Put(root, "MrpHangarVoid", _dark, 0f, 0f, FloorZ + 0.5f, 0, null);
        dark.color = Color.black;
        var ds = _dark.bounds.size;
        dark.transform.localScale = FxMath.V3(46f / ds.x, 32f / ds.y, 1f);
        Lit.Add(Put(root, "MrpHangarBase", Base(), 0f, 0f, FloorZ, ShipLayer, mat));
        bool wreck = Wrecked;
        if (wreck) Lit.Add(Put(root, "MrpHangarWreck", WreckArt(), WreckX, WreckY, FloorZ - 0.002f, ShipLayer, mat));
        var cuts = Cuts();
        for (int i = 0; i < Things.Length; i++)
        {
            ref readonly var p = ref Things[i];
            if (p.Only != 0 && p.Only != (wreck ? 2 : 1)) continue;
            Lit.Add(Put(root, "MrpHangarProp", cuts[i], ViewX0 + p.Vx / Ppu, ViewY1 - p.Vy / Ppu, (Cy + p.Sort + BodyLift) / 1000f, ShipLayer, mat));
        }
        _glow = Put(root, "MrpHangarGlow", GlowArt(), 0f, 0f, GlowZ, 0, null);
        _glow.sortingOrder = GlowOrder;
        if (!_soft) _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpHangarSoft");
        Beacon[0] = Light(root, -7.05f, 4.7f, 3.4f);
        Beacon[1] = Light(root, -3.55f, 4.7f, 3.4f);
        _core = Light(root, 2.6f, 3.4f, 4.2f);
        Walls(root);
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

    private static void Walls(Transform root)
    {
        float sl = StairX - StairHalf, sr = StairX + StairHalf, b = B + 0.22f, l = L + 0.2f, up = StairTop + 0.35f;
        // 名前で壊す処理から守る (boundary)
        var solid = FxRoot.New("MrpAnnexBoundary", ShipLayer, root);
        Edge(solid, l, b, R, b, R, T, sr, T, sr, up, sl, up, sl, T, l, T, l, b);
        Edge(solid, sl, StairY, sl, T);
        Edge(solid, sr, StairY, sr, T);
        foreach (var p in Things)
            if (p.Solid && p.Only != 2) Edge(solid, p.X0, p.Y0, p.X1, p.Y0, p.X1, p.Y1, p.X0, p.Y1, p.X0, p.Y0);
        // 視界は壁の絵の上の端で切る (正面の壁の絵が影に沈まない)
        var shade = FxRoot.New("MrpAnnexBoundary", ShadowLayer, root);
        Edge(shade, L, B, R, B, R, WallTop, L, WallTop, L, B);
    }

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
        float t = now - _at, lamp = t < 0.9f ? 0.32f : t < 1.0f ? 0.8f : t < 1.12f ? 0.45f : t < 1.7f ? 0.7f : 1f;
        int step = t < 0.9f ? 0 : t < 1.7f ? 1 : 2;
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
        }
        for (int i = 0; i < 2; i++)
        {
            float s = FxMath.Sin(now * 4.4f + i * 3.14159f);
            if (Beacon[i]) Beacon[i].color = FxMath.Rgba(1f, 0.16f, 0.1f, s > 0f ? 0.5f * s * s : 0f);
        }
        if (_core) _core.color = FxMath.Rgba(0.3f, 0.85f, 1f, 0.14f + 0.07f * FxMath.Sin(now * 1.9f));
    }

    internal static string Describe() =>
        $"used={Used} pending={_pending} open={_open} mine={_mine} leave={_leaveAt >= 0f} door={_doorT:0.00} lamp={_lamp:0.00} at={(_door ? $"{_door.transform.position.x:0.##},{_door.transform.position.y:0.##}" : "-")}";
}
