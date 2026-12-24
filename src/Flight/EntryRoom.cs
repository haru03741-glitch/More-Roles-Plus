using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// スケルドの乗船口 (気密室)。横付けした船から渡って来た人が最初に入る部屋で、食堂の北の壁の外に張り出している。
// 使う所は 2 つで、部屋の絵と当たりは同じ物:
//   - エアシップの乗り込み: 横付けしたスケルドの船体の中に置く (SkeldDock)。外扉は開いていて、内扉はまだ閉まっている
//   - 化物との戦いの始まり: 替えたスケルドの食堂の外に置く。外扉は閉まっていて、圧がそろうと内扉が開き、食堂へ歩いて入る
// 食堂の扉の真ん中の足元が原点。食堂とは同じ座標でつながっているので、移す処理も電文も要らない (全員の端末が戦いの始まりの合図から自分で置く)
internal static partial class EntryRoom
{
    internal const float WalkSec = 6f;      // 操縦席が空いたまま船体が減り始めるまでに足す、部屋を抜ける時間
    private const float DoorX = -1.12f, DoorY = 5.945f; // 反転していないスケルドの食堂の北の壁 (窓 2 枚分の真ん中)
    private const float ShipFloorZ = 7.9f;  // 食堂の絵 (z 8) のすぐ手前
    private const float BodyLift = 0.3636f, GlowZ = -1.5f;
    private const int ShipLayer = 9, ShadowLayer = 10, GlowOrder = 150;
    private const float ArriveDark = 0.3f, ArriveFade = 0.6f;
    private const float VentAt = 0.9f, OpenAt = 2.5f, OpenSec = 0.9f; // 着いてから圧を抜く・内扉が開き始める・開ききるまで
    private const int StartWait = 2;        // 替えた船の反転が掛かるのを待つコマ
    private const int PuffMax = 14;

    private static GameObject _root;
    private static float _ox, _oy;
    private static SpriteRenderer _hatch, _door, _glow;
    private static int _hatchFrame, _doorFrame;
    private static GameObject _doorGate;
    private static readonly SpriteRenderer[] Status = new SpriteRenderer[4], Beacon = new SpriteRenderer[2];
    private static Sprite _base, _port, _glowArt, _soft;
    private static Sprite[] _things, _hatches, _doors;

    private static bool _pending, _open, _mine;
    private static int _frame, _cue;
    private static float _at;
    private static ShipStatus _stepShip;
    private static Il2CppReferenceArray<IStepWatcher> _stepWas;

    internal static bool Shown => _root && _root.activeSelf;

    // この戦いは乗船口から始まるか (エアシップから渡って来た時だけ)
    internal static bool Used
    {
        get
        {
            var home = ShipSwap.Home ? ShipSwap.Home : ShipStatus.Instance;
            return ShipSwap.Needed && Voyage.IsAirship(home);
        }
    }

    internal static bool StartsHere(PlayerControl p) => p && Used && p.PlayerId != Battle.AbyssId && !Captive.Is(p.PlayerId);

    // ---- 素材 ----
    internal static void Warm()
    {
        if (!Used) return;
        Preload.Image("MapArt", "entry_base", () => Base());
        Preload.Image("MapArt", "entry_props", () => Cuts());
        Preload.Image("MapArt", "entry_hatch", () => HatchArt());
        Preload.Image("MapArt", "entry_door", () => DoorArt());
        Preload.Image("MapArt", "entry_glow", () => GlowArt());
        Preload.Image("MapArt", "entry_port", () => PortArt());
    }

    private static Sprite Base() => _base ? _base : _base = ButtonIcons.Decode("MapArt", "entry_base", Ppu, new Vector2(0f, 1f));
    private static Sprite PortArt() => _port ? _port : _port = ButtonIcons.Decode("MapArt", "entry_port", Ppu, new Vector2(0f, 1f));
    private static Sprite GlowArt() => _glowArt ? _glowArt : _glowArt = ButtonIcons.Decode("MapArt", "entry_glow", Ppu / 4f, new Vector2(0f, 1f));
    private static Sprite[] HatchArt() => _hatches is { } a && a[0] ? a : _hatches = Strip("entry_hatch");
    private static Sprite[] DoorArt() => _doors is { } a && a[0] ? a : _doors = Strip("entry_door");

    private static Sprite Cut(Texture2D tex, float x, float yTop, float w, float h, Vector2 pivot)
    {
        var sp = Sprite.Create(tex, new Rect(x, tex.height - yTop - h, w, h), pivot, Ppu, 0, SpriteMeshType.FullRect);
        sp.hideFlags = HideFlags.HideAndDontSave;
        return sp;
    }

    private static Sprite[] Strip(string name)
    {
        var list = new Sprite[Frames];
        var sheet = ButtonIcons.Decode("MapArt", name, Ppu, new Vector2(0f, 0f));
        if (!sheet) return list;
        float w = sheet.texture.width / (float)Frames;
        for (int i = 0; i < Frames; i++) list[i] = Cut(sheet.texture, w * i, 0f, w, sheet.texture.height, new Vector2(0f, 0f));
        return list;
    }

    private static Sprite[] Cuts()
    {
        if (_things is { } a && a[0]) return a;
        var list = new Sprite[Things.Length];
        var sheet = ButtonIcons.Decode("MapArt", "entry_props", Ppu, new Vector2(0f, 0f));
        if (!sheet) return list;
        for (int i = 0; i < list.Length; i++) list[i] = Cut(sheet.texture, Things[i].Ax, Things[i].Ay, Things[i].W, Things[i].H, new Vector2(0f, 1f));
        return _things = list;
    }

    // ---- 部屋を置く ----
    // (x, y) = 食堂の扉の真ん中の足元・z = 床の絵の奥行き・docked = 横付けしている間 (外扉が開いていて、丸窓の外は飛行船の横腹)
    internal static void Place(float x, float y, float z, bool docked)
    {
        Remove();
        _ox = x; _oy = y;
        _seen = 1f;
        _root = FxRoot.New("MrpEntryRoom", ShipLayer);
        var root = _root.transform;
        root.position = FxMath.V3(x, y, 0f);
        var mat = FuneralHall.ShipRoomMaterial();
        if (!_soft) _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpEntrySoft");
        if (docked) Put(root, "MrpEntryPort", PortArt(), PortX0, PortY1, z + 0.01f, mat);
        Put(root, "MrpEntryBase", Base(), ViewX0, ViewY1, z, mat);
        var cuts = Cuts();
        for (int i = 0; i < Things.Length; i++)
        {
            ref readonly var p = ref Things[i];
            Put(root, "MrpEntryProp", cuts[i], ViewX0 + p.Vx / Ppu, ViewY1 - p.Vy / Ppu, Depth(p.Sort), mat);
        }
        _hatch = Put(root, "MrpEntryHatch", null, HatchX0, HatchY0, Depth(North + 0.02f), mat); // 壁の奥・通り口にいる人の手前
        _door = Put(root, "MrpEntryDoor", null, DoorX0, DoorY0, Depth(0.02f), mat);
        _hatchFrame = _doorFrame = -1;
        _glow = Put(root, "MrpEntryGlow", GlowArt(), ViewX0, ViewY1, GlowZ, null);
        _glow.gameObject.layer = 0;
        _glow.sortingOrder = GlowOrder;
        for (int i = 0; i < 2; i++)
        {
            float q = i == 0 ? -1f : 1f;
            Status[i] = Light(root, q * 0.86f, North + 1.72f, 0.5f);      // 外扉の状態
            Status[i + 2] = Light(root, q * 0.75f, 1.34f, 0.5f);  // 内扉の状態
            Beacon[i] = Light(root, q * 1.62f, ArmLamp, 3f);
        }
        SetHatch(docked ? 1f : 0f);
        SetDoor(0f);
        Walls(root, docked);
        Steps(docked ? 2.2f : 1f);
    }

    // 見えている割合 (船体が透けていく間)。部屋の絵は手前の船体が隠すが、灯りのにじみは船体より手前にあるので一緒に薄める
    internal static void Show(float seen)
    {
        if (!_root) return;
        if (_root.activeSelf != seen > 0f) _root.SetActive(seen > 0f);
        if (seen == _seen) return;
        _seen = seen;
        if (_glow) _glow.color = FxMath.Rgba(1f, 1f, 1f, seen);
        Lamps(0, _hatchFrame);
        Lamps(2, _doorFrame);
    }

    private static float _seen = 1f;

    private static void Lamps(int first, int frame)
    {
        var c = frame == 0 ? FxMath.Rgba(1f, 0.16f, 0.1f, 0.85f * _seen) : FxMath.Rgba(0.25f, 1f, 0.5f, 0.8f * _seen);
        for (int i = 0; i < 2; i++) if (Status[first + i]) Status[first + i].color = c;
    }

    internal static void Remove()
    {
        if (_stepShip && _stepWas != null) _stepShip.AllStepWatchers = _stepWas;
        _stepShip = null;
        _stepWas = null;
        if (_root) Object.Destroy(_root);
        _root = null;
        _hatch = _door = _glow = null;
        _doorGate = null;
        Puffs.Clear();
    }

    private static float Depth(float y) => (_oy + y + BodyLift) / 1000f;

    private static SpriteRenderer Put(Transform root, string name, Sprite sp, float x, float y, float z, Material m)
    {
        var go = FxRoot.New(name, ShipLayer, root);
        go.transform.position = FxMath.V3(_ox + x, _oy + y, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        if (m) sr.sharedMaterial = m; // 部屋の絵と同じ材質: 影の落ち方が食堂の床と揃う
        return sr;
    }

    private static SpriteRenderer Light(Transform root, float x, float y, float size)
    {
        var sr = Put(root, "MrpEntryLight", _soft, x, y, GlowZ - 0.01f, null);
        sr.gameObject.layer = 0;
        sr.sortingOrder = GlowOrder + 1;
        sr.color = Color.clear;
        float s = size / _soft.bounds.size.x;
        sr.transform.localScale = FxMath.V3(s, s, 1f);
        return sr;
    }

    // 0 = 閉まっている・1 = 開ききっている。灯りは閉まっている間は赤、開いたら緑
    internal static void SetHatch(float k) => Pose(_hatch, HatchArt(), ref _hatchFrame, k, 0);
    private static void SetDoor(float k) => Pose(_door, DoorArt(), ref _doorFrame, k, 2);

    private static void Pose(SpriteRenderer sr, Sprite[] art, ref int shown, float k, int light)
    {
        int f = (int)(FxMath.Clamp01(k) * (Frames - 1) + 0.5f);
        if (!sr || f == shown) return;
        shown = f;
        sr.enabled = f < Frames - 1; // 開ききった板は壁の中
        sr.sprite = art[f];
        Lamps(light, f);
    }

    private static void Walls(Transform root, bool docked)
    {
        // 名前で壊す処理から守る (boundary)
        var solid = FxRoot.New("MrpAnnexBoundary", ShipLayer, root);
        float l = HalfW - 0.2f, s = South + 0.22f, c = HalfW - Corner - 0.05f, sc = South + Corner + 0.12f;
        Edge(solid, -PassHalf, -0.02f, -PassHalf, s, -c, s, -l, sc, -l, North, l, North, l, sc, c, s, PassHalf, s, PassHalf, -0.02f);
        _doorGate = FxRoot.New("MrpAnnexBoundary", ShipLayer, root);
        Edge(_doorGate, -PassHalf, 0.24f, PassHalf, 0.24f);
        foreach (var p in Things)
            if (p.Solid) Edge(solid, p.X0, p.Y0, p.X1, p.Y0, p.X1, p.Y1, p.X0, p.Y1, p.X0, p.Y0);
        // 視界は奥の壁の絵の上の端で切る (正面の壁の絵が影に沈まない)。食堂の側は、食堂の影の線の切れ目へつなぐ
        var shade = FxRoot.New("MrpAnnexBoundary", ShadowLayer, root);
        float w = HalfW + 0.05f, p0 = PassHalf + 0.06f, low = ShadeGap;
        if (docked)
        {
            Edge(shade, HatchHalf, TunnelEnd + 0.7f, HatchHalf, WallTop, w, WallTop, w, South + Corner, HalfW - Corner, South - 0.1f, p0, South - 0.1f, p0, 0f,
                -p0, 0f, -p0, South - 0.1f, -HalfW + Corner, South - 0.1f, -w, South + Corner, -w, WallTop, -HatchHalf, WallTop, -HatchHalf, TunnelEnd + 0.7f);
            return;
        }
        Edge(shade, p0, low, p0, South - 0.1f, HalfW - Corner, South - 0.1f, w, South + Corner, w, WallTop, -w, WallTop, -w, South + Corner, -HalfW + Corner, South - 0.1f, -p0, South - 0.1f, -p0, low);
    }

    private static void Edge(GameObject go, params float[] xy)
    {
        var t = go.transform;
        var pts = new Vector2[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = t.InverseTransformPoint(FxMath.V3(_ox + xy[i * 2], _oy + xy[i * 2 + 1], 0f));
        go.AddComponent<EdgeCollider2D>().points = pts;
    }

    // 足音: 本編の仕組みに床を足す。元の一覧は片付ける時に戻す (元の船は戦いの後も使う)
    private static void Steps(float north)
    {
        var ship = ShipStatus.Instance;
        if (!ship) return;
        _stepShip = ship;
        _stepWas = ship.AllStepWatchers;
        int n = _stepWas == null ? 0 : _stepWas.Length;
        var all = new Il2CppReferenceArray<IStepWatcher>((long)(n + 2));
        for (int i = 0; i < n; i++) all[i] = _stepWas[i];
        all[n] = Step("hangar_grate_", -PassHalf, 0f, PassHalf, North + north);
        all[n + 1] = Step("hangar_step_", -HalfW, South, HalfW, North);
        ship.AllStepWatchers = all;
    }

    private static IStepWatcher Step(string name, float x0, float y0, float x1, float y1)
    {
        var sounds = ScriptableObject.CreateInstance<SoundGroup>();
        var clips = new Il2CppReferenceArray<AudioClip>((long)4);
        for (int i = 0; i < 4; i++) clips[i] = Hearing.Clip(name + (i + 1));
        sounds.Clips = clips;
        var go = FxRoot.New("MrpEntryFloor", 0, _root.transform);
        go.transform.position = FxMath.V3(_ox + (x0 + x1) * 0.5f, _oy + (y0 + y1) * 0.5f, 0f);
        var box = go.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        box.size = FxMath.V2(x1 - x0, y1 - y0);
        var w = go.AddComponent<FootstepWatcher>();
        w.Area = box;
        w.Sounds = sounds;
        return new IStepWatcher(w.Pointer);
    }

    // ---- 食堂の壁に口を開ける ----
    private const float ShadeGap = 1.02f; // 食堂の影の線の高さ (原点から)

    // 食堂の北の壁の当たりと影の線から、扉の幅だけを抜く。替えた船は戦いの後に消えるので、元へは戻さない
    private static void OpenWall(ShipStatus ship)
    {
        int cut = 0;
        foreach (var col in ship.GetComponentsInChildren<EdgeCollider2D>(true))
        {
            int layer = col ? col.gameObject.layer : 0;
            if (layer != ShipLayer && layer != ShadowLayer || col.name.StartsWith("MrpAnnex")) continue;
            float half = layer == ShipLayer ? PassHalf : PassHalf + 0.06f;
            var t = col.transform;
            var pts = col.points;
            var off = col.offset;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                Vector2 a = t.TransformPoint(pts[i] + off), b = t.TransformPoint(pts[i + 1] + off);
                float lo = System.Math.Min(a.x, b.x), hi = System.Math.Max(a.x, b.x);
                if (lo > _ox - half || hi < _ox + half || a.y < _oy - 0.4f || a.y > _oy + 1.4f || b.y < _oy - 0.4f || b.y > _oy + 1.4f) continue;
                float dir = a.x < b.x ? 1f : -1f;
                Vector2 At(float x) => (Vector2)t.InverseTransformPoint(Vector2.Lerp(a, b, (x - a.x) / (b.x - a.x))) - off;
                var head = new Vector2[i + 2];
                for (int k = 0; k <= i; k++) head[k] = pts[k];
                head[i + 1] = At(_ox - dir * half);
                var tail = new Vector2[pts.Length - i];
                tail[0] = At(_ox + dir * half);
                for (int k = i + 1; k < pts.Length; k++) tail[k - i] = pts[k];
                var rest = col.gameObject.AddComponent<EdgeCollider2D>();
                rest.offset = off;
                rest.edgeRadius = col.edgeRadius;
                // 滑りの材質は写さない (Android の Unity に口が無い)
                rest.points = tail;
                col.points = head;
                cut++;
                break;
            }
        }
        // 季節の飾りなど、口の前に掛かる壁の飾りを外す
        foreach (var sr in ship.GetComponentsInChildren<SpriteRenderer>())
        {
            float z = sr.transform.position.z;
            var b = sr.bounds;
            if (z < 0.5f || z > ShipFloorZ - 0.05f || sr.name.StartsWith("MrpEntry") || b.min.x > _ox + PassHalf || b.max.x < _ox - PassHalf || b.min.y > _oy + 0.9f || b.max.y < _oy + 0.1f || b.size.y > 2f) continue;
            sr.enabled = false;
        }
        Plugin.Logger.LogInfo($"[EntryRoom] wall opened cuts={cut} at={_ox:0.##},{_oy:0.##}");
    }

    // ---- 戦いの始まり ----
    // 部屋の中に 5 人ずつ 3 列 (足元)
    internal static Vector2 SpawnFoot(byte id) => new(DoorX * ShipSwap.FlipX + (id % 5 - 2) * 0.5f, DoorY + North - 0.85f - id / 5 % 3 * 0.5f);

    // 全員: 替えたスケルドへ移る時に呼ぶ。mine = 自分もここから始める
    internal static void Begin(bool mine)
    {
        End();
        _pending = true;
        _mine = mine;
        _frame = Time.frameCount;
        if (mine) FilmKit.Black(1f);
    }

    internal static void End()
    {
        if (!_pending && !_open) return;
        if (_mine) FilmKit.Black(0f);
        _pending = _open = _mine = false;
        Remove();
    }

    // FixedUpdate (ShipSwap.Tick から)
    internal static void Tick()
    {
        if (_pending)
        {
            if (!ShipSwap.Swapped || Time.frameCount - _frame < StartWait) return;
            _pending = false;
            _open = true; // 途中で失敗しても片付け (暗転を明けるのも) が回るように、先に立てる
            _at = Time.time;
            _cue = 0;
            // 歩ける所の地図は、口を開ける前の形で作る (部屋は船の外に付いた物として扱い、水や吸い出しの計算に入れない)
            Terrain.SolidMap.Ensure();
            Place(DoorX * ShipSwap.FlipX, DoorY, ShipFloorZ, false);
            OpenWall(ShipStatus.Instance);
            Plugin.Logger.LogInfo($"[EntryRoom] open mine={_mine} flip={ShipSwap.FlipX}");
        }
        if (!_open) return;
        if (!_root) { End(); return; }
        float t = Time.time - _at;
        if (_mine)
        {
            float k = MeetingHud.Instance ? 0f : 1f - (t - ArriveDark) / ArriveFade; // 会議が始まったらすぐ明ける
            FilmKit.Black(k);
            if (k <= 0f) _mine = false;
        }
        if (_cue == 0 && t >= VentAt)
        {
            _cue = 1;
            Vent();
            Hearing.At("noise_steam", _ox, _oy + VentY, 9f, 0.5f, pitch: 0.8f);
        }
        if (_cue == 1 && t >= OpenAt)
        {
            _cue = 2;
            Hearing.At("station_up", _ox, _oy + 1f, 9f, 0.45f);
            Hearing.At("noise_flt_gate_open", _ox, _oy + 0.5f, 11f, 0.5f, pitch: 1.1f);
        }
        if (_cue == 2)
        {
            float k = FxMath.Clamp01((t - OpenAt) / OpenSec);
            SetDoor(k * k * (3f - 2f * k));
            if (k > 0.6f && _doorGate) { Object.Destroy(_doorGate); _doorGate = null; }
            if (k >= 1f) _cue = 3;
        }
        Live(Time.time, 1f);
    }

    // 赤い回転灯と蒸気 (alarm = 回転灯の強さ)
    internal static void Live(float now, float alarm)
    {
        if (!Shown) return;
        for (int i = 0; i < 2; i++)
        {
            float s = FxMath.Sin(now * 4.4f + i * 3.14159f);
            if (Beacon[i]) Beacon[i].color = FxMath.Rgba(1f, 0.16f, 0.1f, s > 0f ? 0.42f * alarm * _seen * s * s : 0f);
        }
        TickPuffs(Time.fixedDeltaTime);
    }

    // ---- 床の格子から噴く蒸気 (圧を抜く) ----
    private sealed class Puff { public SpriteRenderer Sr; public float X, Y, Vx, Vy, Age, Life, Size; }
    private static readonly List<Puff> Puffs = new();

    internal static void Vent()
    {
        if (!Shown) return;
        var r = new System.Random(7);
        float F(float a, float b) => a + (float)r.NextDouble() * (b - a);
        for (int i = 0; i < PuffMax; i++)
        {
            float q = (i & 1) == 0 ? -1f : 1f;
            var p = new Puff { X = q * VentX + F(-0.4f, 0.4f), Y = VentY + F(-0.1f, 0.1f), Vx = F(-0.25f, 0.25f), Vy = F(0.9f, 1.7f), Age = -F(0f, 0.7f), Life = F(0.9f, 1.5f), Size = F(0.9f, 1.4f) };
            p.Sr = Put(_root.transform, "MrpEntrySteam", Terrain.DebrisArt.Puff, p.X, p.Y, Depth(VentY - 0.25f), null);
            p.Sr.color = Color.clear;
            Puffs.Add(p);
        }
    }

    private static void TickPuffs(float dt)
    {
        for (int i = Puffs.Count - 1; i >= 0; i--)
        {
            var p = Puffs[i];
            p.Age += dt;
            if (p.Age < 0f) continue;
            float k = p.Age / p.Life;
            if (k >= 1f || !p.Sr) { if (p.Sr) Object.Destroy(p.Sr.gameObject); Puffs.RemoveAt(i); continue; }
            // 噴き出した勢いは空気に止められ、広がりながら薄れる
            float drag = 1f - 0.62f * k;
            p.X += p.Vx * dt; p.Y += p.Vy * drag * dt;
            var tr = p.Sr.transform;
            tr.position = FxMath.V3(_ox + p.X, _oy + p.Y, Depth(VentY - 0.25f));
            float s = p.Size * (0.35f + 0.9f * k);
            tr.localScale = FxMath.V3(s, s, 1f);
            p.Sr.color = FxMath.Rgba(0.86f, 0.92f, 0.95f, 0.42f * FxMath.Min(1f, k * 6f) * (1f - k));
        }
    }

    internal static string Describe() => $"used={Used} pending={_pending} open={_open} shown={Shown} at=({_ox:0.##},{_oy:0.##}) cue={_cue} hatch={_hatchFrame} door={_doorFrame} puffs={Puffs.Count}";
}
