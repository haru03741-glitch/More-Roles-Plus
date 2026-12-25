using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// マップに停まっている小さな船が飛び立つ (全員が船へカメラを寄せて見る・自分の画面だけの見た目)。
//   ミラHQ  : 乗り込みの間は後ろの蓋が渡し板になって下りている。飛び立つ時に起き上がって閉じる (屋根の蓋は元から閉じている)
//   ポーラス: 下りていた坂が起き上がって後ろを塞ぎ、屋根の蓋が左右の壁から滑り出て真ん中で合わさる
//   ファングル: 壊れた船に蓋は無い。画面の外から這ってきた深淵の太い幹 (DropshipTow) が船尾をつかみ、船体を何重にも巻いて締め上げる (DropshipRoots)。
//              船は噴射で逃げようとするが、二度引き戻され、船尾から引きずられて連れ去られる
// その後: 羽根が回り、噴射が土煙を押し広げ、影を地面に残して浮き、機首の向きへ抜けていく。停まっていた所の床は、蓋が閉まり切るまでに魔界へ替わっている。
// 船の絵は本編の絵をそのまま写して動かし、元の絵は隠して終わりに戻す。当たり判定と通信には触らない
internal static class DropshipLift
{
    private enum Craft { None, Mira, Polus, Fungle }
    private const float Ppu = 100f;
    // 蓋・後ろの蓋・船室の置き場 (船の絵の基準点から・船の絵の単位)。ミラHQの並びから測った値
    private const float LidX = 0.025f, LidY = 3.0625f, LidW = 5.99f, LidH = 6.27f;
    private const float RearX = 0.0625f, RearY = -1.225f, RearW = 6.68f, RearH = 3.75f;
    private const float DoorL = 88f / 668f, DoorR = 581f / 668f, DoorT = 133f / 375f, DoorB = 321f / 375f; // 後ろの蓋の絵の中の、開く板
    private const float ZShip = -4f, ZSmokeBack = -3.6f, ZShadow = -3.2f, ZLight = -3.4f, ZSmokeFront = -4.8f;
    // 噴射口 (本体の絵の画素・左上から)
    private static readonly (int x, int y)[] Fans = { (85, 780), (167, 763), (104, 863), (189, 847), (1063, 763), (1145, 780), (1041, 847), (1125, 863) };
    private const int BodyPxH = 999;

    // 時刻 (秒・飛び立ちの演出の頭から)
    private struct Plan { public float Fold, Lid, Spin, Rise, Go, End; public float DirX, DirY; }
    private static readonly Plan MiraPlan = new() { Fold = 0.8f, Lid = -1f, Spin = 2.1f, Rise = 3.3f, Go = 5.5f, End = 8.2f, DirX = 0f, DirY = 1f };
    private static readonly Plan PolusPlan = new() { Fold = 0.8f, Lid = 1.9f, Spin = 3.0f, Rise = 4.3f, Go = 6.5f, End = 9.2f, DirX = 0f, DirY = 1f };
    private static readonly Plan FunglePlan = new() { Fold = -1f, Lid = 0.95f, Spin = 3.35f, Rise = 4.2f, Go = 7.85f, End = 10.2f, DirX = 0.42f, DirY = -0.91f }; // 向き = 船尾の側 (引かれる向き)
    private const float TowAt = 0.2f, TowSec = 0.85f;             // 幹が這ってくる時刻
    internal const float Yank1 = 5.55f, Yank2 = 6.9f;             // 引き戻される時刻
    private const float RootZ = -0.50f;    // 巻き付く幹のいちばん奥
    private const float FoldSec = 1.05f, LidSec = 1.25f, RiseSec = 2.1f;

    private static bool _on, _open, _hold;
    private static Craft _craft;
    private static Plan _p;
    private static int _gen;
    private static float _t0, _openAt, _holdUntil;
    private static SpriteRenderer _src;             // 本編の船の絵
    private static float _x, _y, _sx, _sy;          // 船の基準点と大きさ (世界)
    private static GameObject _root, _ground;
    private static readonly List<SpriteRenderer> Hidden = new();
    private static readonly List<Object> Trash = new();  // 終わりに捨てるメッシュと材質
    private static Quad _door, _frame, _lip, _lidL, _lidR, _shadeL, _shadeR, _cabin;
    private static readonly List<SpriteRenderer> Sand = new(); // 船に付いていた砂 (ファングル)
    private static SpriteRenderer _shadow, _light;
    private static readonly List<SpriteRenderer> Glow = new(), Jet = new(), Blade = new(), Fire = new();
    private static MeshRenderer _dark;              // 隠した視界の影
    private static bool _darkWas;
    private static GameObject _bars;
    private static Transform _barT, _barB;
    private static float _barH;
    private static int _cue;
    private static AudioSource _jetSnd;
    private static float _jetVol;

    // 絵 (読んだら持ち続ける)
    private static Sprite _lidSp, _rearSp, _cabinSp, _shadowSp, _fanSp, _soft, _white;
    private static Sprite[] _jetSp, _fireSp, _rampSp, _panelSp, _hullSp; // 坂・左の壁・胴 = 船の分と砂の分
    private static Sprite[] _puff;

    internal static bool On => _on;
    // 飛び立ち終えて暗いまま、次の映像を待っている
    internal static bool Holding => _hold;

    // 飛び立ちの演出の長さ (このマップに小さな船が無ければ 0)。ホストが次へ進む時刻に使うので、マップの種類だけで決める
    internal static float Length(ShipStatus ship) => PlanOf(CraftOf(ship)).End;

    private static Craft CraftOf(ShipStatus ship) => !ship ? Craft.None : ship.Type switch
    {
        ShipStatus.MapType.Hq => Craft.Mira,
        ShipStatus.MapType.Pb => Craft.Polus,
        ShipStatus.MapType.Fungle => Craft.Fungle,
        _ => Craft.None,
    };

    private static Plan PlanOf(Craft c) => c switch { Craft.Mira => MiraPlan, Craft.Polus => PolusPlan, Craft.Fungle => FunglePlan, _ => default };

    // ---- 四角の網 (頂点を書き直して畳む・切り取る) ----
    private sealed class Quad
    {
        public GameObject Go;
        public Mesh M;
        public Il2CppStructArray<Vector3> V;
        public Il2CppStructArray<Vector2> U;
        public Il2CppStructArray<Color32> C;

        // 左下・右下・右上・左上
        public void Set(float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3)
        {
            V[0] = FxMath.V3(x0, y0); V[1] = FxMath.V3(x1, y1); V[2] = FxMath.V3(x2, y2); V[3] = FxMath.V3(x3, y3);
            M.vertices = V;
        }
        public void Uv(float u0, float v0, float u1, float v1)
        {
            U[0] = FxMath.V2(u0, v0); U[1] = FxMath.V2(u1, v0); U[2] = FxMath.V2(u1, v1); U[3] = FxMath.V2(u0, v1);
            M.uv = U;
        }
        public void Tint(Color32 l, Color32 r) { C[0] = l; C[3] = l; C[1] = r; C[2] = r; M.colors32 = C; }
        public void Shade(byte k) { var c = FxMath.Rgba32(k, k, k, 255); Tint(c, c); }
        public void Show(bool on) { if (Go && Go.activeSelf != on) Go.SetActive(on); }
    }

    private static Quad MakeQuad(string name, Sprite tex, Transform parent, float z)
    {
        var q = new Quad { V = new Il2CppStructArray<Vector3>((long)4), U = new Il2CppStructArray<Vector2>((long)4), C = new Il2CppStructArray<Color32>((long)4) };
        q.M = new Mesh { name = name };
        q.M.vertices = q.V;
        q.M.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        q.Uv(0f, 0f, 1f, 1f);
        q.Shade(255);
        q.Go = FxRoot.New(name, 0, parent);
        Place(q.Go.transform, 0f, 0f, z, 1f, 1f);
        q.Go.AddComponent<MeshFilter>().sharedMesh = q.M;
        var mat = new Material(Shader.Find("Sprites/Default")) { name = name, mainTexture = tex.texture, hideFlags = HideFlags.HideAndDontSave };
        q.Go.AddComponent<MeshRenderer>().sharedMaterial = mat;
        // 頂点を畳んでも外れない広さ
        q.M.bounds = new Bounds(Vector3.zero, new Vector3(60f, 60f, 10f));
        Trash.Add(q.M);
        Trash.Add(mat);
        return q;
    }

    private static void Place(Transform t, float x, float y, float z, float sx, float sy)
    {
        t.localPosition = FxMath.V3(x, y, z);
        t.localScale = FxMath.V3(sx, sy, 1f);
        t.localRotation = Quaternion.identity;
    }

    // 絵を先に展開しておく (演出が始まる瞬間に 10 枚以上を読むと止まる)
    internal static void Warm()
    {
        if (CraftOf(ShipStatus.Instance) == Craft.None || _puff != null && _lidSp && _soft) return;
        foreach (string n in new[] { "dropship_lid", "dropship_rear", "dropship_cabin", "dropship_shadow", "dropship_fan", "dropship_wash", "dropship_fire",
            "dropship_ramp_clean", "dropship_ramp_sand", "dropship_panel_clean", "dropship_panel_sand", "dropship_hull_clean", "dropship_hull_sand",
            "skeld_jet_0", "skeld_jet_1", "skeld_jet_2", "skeld_jet_3" })
            Preload.Image("MapArt", n, null);
        Preload.Step(() => Load());
    }

    private static bool Load()
    {
        if (_puff != null && _lidSp && _soft) return true;
        var mid = new Vector2(0.5f, 0.5f);
        _lidSp = ButtonIcons.Decode("MapArt", "dropship_lid", Ppu, mid);
        _rearSp = ButtonIcons.Decode("MapArt", "dropship_rear", Ppu, mid);
        _cabinSp = ButtonIcons.Decode("MapArt", "dropship_cabin", Ppu, mid);
        _shadowSp = ButtonIcons.Decode("MapArt", "dropship_shadow", Ppu / 4f, mid);
        _fanSp = ButtonIcons.Decode("MapArt", "dropship_fan", Ppu * 2f, mid);
        var wash = ButtonIcons.Decode("MapArt", "dropship_wash", Ppu, mid);
        var fire = ButtonIcons.Decode("MapArt", "dropship_fire", Ppu, mid);
        if (!_lidSp || !_rearSp || !_cabinSp || !_shadowSp || !_fanSp || !wash || !fire) return false;
        _rampSp = new[] { ButtonIcons.Decode("MapArt", "dropship_ramp_clean", Ppu, mid), ButtonIcons.Decode("MapArt", "dropship_ramp_sand", Ppu, mid) };
        _panelSp = new[] { ButtonIcons.Decode("MapArt", "dropship_panel_clean", Ppu, mid), ButtonIcons.Decode("MapArt", "dropship_panel_sand", Ppu, mid) };
        _hullSp = new[] { ButtonIcons.Decode("MapArt", "dropship_hull_clean", Ppu, mid), ButtonIcons.Decode("MapArt", "dropship_hull_sand", Ppu, mid) };
        if (!_hullSp[0] || !_hullSp[1] || !_rampSp[0] || !_rampSp[1] || !_panelSp[0] || !_panelSp[1]) return false;
        _fireSp = new Sprite[6];
        for (int i = 0; i < 6; i++)
        {
            // 基準点は炎の付け根 (引き延ばしても噴射口から離れない)
            _fireSp[i] = Sprite.Create(fire.texture, new Rect(i * 176, 0, 176, 204), new Vector2(0.5f, 0.80f), Ppu, 0, SpriteMeshType.FullRect);
            _fireSp[i].hideFlags = HideFlags.DontUnloadUnusedAsset;
        }
        _jetSp = new Sprite[4];
        for (int i = 0; i < 4; i++)
            if (!(_jetSp[i] = ButtonIcons.Decode("MapArt", "skeld_jet_" + i, Ppu, new Vector2(1f, 0.5f)))) return false;
        _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpLiftGlow");
        _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpLiftBar");
        var puff = new Sprite[64];
        for (int i = 0; i < 64; i++)
        {
            // 上の段から順に (絵の座標は下から)
            puff[i] = Sprite.Create(wash.texture, new Rect(i % 8 * 128, (7 - i / 8) * 128, 128, 128), mid, 128f, 0, SpriteMeshType.FullRect);
            puff[i].hideFlags = HideFlags.DontUnloadUnusedAsset;
        }
        _puff = puff;
        return true;
    }

    // 本編の船の絵を探す
    private static bool Find()
    {
        var ship = ShipStatus.Instance;
        _craft = CraftOf(ship);
        _src = null;
        if (_craft == Craft.None || !Load()) return false;
        string want = _craft == Craft.Fungle ? "dropship_bottomlayer" : "Dropship";
        foreach (var sr in ship.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (!sr || !sr.sprite || sr.sprite.name != want || !sr.gameObject.activeInHierarchy) continue;
            _src = sr;
            break;
        }
        if (!_src) { Plugin.Logger.LogWarning($"dropship lift: {want} not found"); return false; }
        var p = _src.transform.position;
        var s = _src.transform.lossyScale;
        _x = p.x; _y = p.y; _sx = s.x; _sy = s.y;
        _p = PlanOf(_craft);
        _gen = GameClock.TerrainGen;
        return true;
    }

    // 停まっている船の絵が占める範囲 (屋根や噴射機は乗り込む部屋の外へはみ出す)。船が無いマップは偽
    internal static bool Hull(out Bounds b)
    {
        b = default;
        if (!Find()) return false;
        b = _src.bounds;
        foreach (var sr in _src.GetComponentsInChildren<SpriteRenderer>(false))
            if (sr && sr.enabled && sr.sprite) b.Encapsulate(sr.bounds);
        return true;
    }

    // ---- 乗り込みの間 (ミラHQ): 後ろの蓋が渡し板になって下りる ----
    internal static void Open()
    {
        Stop();
        if (CraftOf(ShipStatus.Instance) != Craft.Mira || !Find()) return;
        // 船の絵のすぐ手前・人より奥
        MakeRoot(_src.transform.position.z - 0.12f);
        MakeDoor(0f);
        _open = true;
        _openAt = Time.time;
        Fold(1f);
        Hearing.At("noise_gat_lower", _x, _y - 2f, 12f, 0.8f, pitch: 0.72f);
    }

    // ---- 乗った人の場所 (船の単位・足元)。番号の小さい人から、見えやすい真ん中へ ----
    private static readonly Vector2[] MiraBerths = Rows(0.80f, -2.42f, -2.15f, -1.88f), PolusBerths = Rows(0.88f, 1.8f, 1.2f, 2.4f);
    // ファングルは床が斜めで、きのこと工具箱が載り、巻き付いた幹が上を渡る。幹の間から見える所を 1 つずつ
    // (世界の単位・反転していない時)。z = 引き戻された時に船首の側へ滑れる長さ (その先は幹の陰か壁)
    private static readonly Vector3[] FungleBerths =
    {
        new(-0.40f, -0.70f, 0.45f), new(-0.20f, -2.50f, 0.20f), new(-0.75f, -2.65f, 0.25f), new(0.35f, -2.30f, 0.15f), new(-0.80f, -3.25f, 0.50f),
        new(-0.25f, -3.05f, 0.50f), new(-0.45f, -0.10f, 0.15f), new(0.10f, -0.35f, 0.30f), new(0.30f, -2.80f, 0.45f), new(-1.30f, -2.75f, 0.20f),
        new(-0.90f, -0.85f, 0.35f), new(-1.35f, -3.35f, 0.50f), new(0.85f, -2.65f, 0.35f), new(0.05f, 0.05f, 0.10f), new(1.30f, -2.60f, 0.30f),
    };
    internal static float Slack(byte id) => FungleBerths[id % 15].z;

    private static Vector2[] Rows(float gap, params float[] ys)
    {
        var list = new Vector2[ys.Length * 5];
        int n = 0;
        // 1 列が埋まってから次の列へ。後ろの列は半人分ずらして、前の人の陰に入らないようにする
        for (int r = 0; r < ys.Length; r++)
            foreach (int c in new[] { 0, -1, 1, -2, 2 }) list[n++] = new Vector2((c + (r == 0 ? 0f : r == 1 ? 0.5f : -0.5f)) * gap, ys[r]);
        return list;
    }

    // 船の中の自分の場所 (足元・世界) と、そこへ入る手前の所。小さな船の無いマップは偽
    internal static bool Berth(byte id, out Vector2 gate, out Vector2 seat)
    {
        gate = seat = default;
        if (!_src || _gen != GameClock.TerrainGen) { if (_on || !Find()) return false; }
        Vector2 at = _craft switch { Craft.Mira => MiraBerths[id % 15], Craft.Polus => PolusBerths[id % 15], _ => FungleBerths[id % 15] };
        seat = _craft == Craft.Fungle ? FxMath.V2(_x + (_sx < 0f ? -at.x : at.x), _y + at.y) : FxMath.V2(_x + at.x * _sx, _y + at.y * _sy);
        // 後ろの渡し板の手前から、まっすぐ入る
        gate = _craft == Craft.Fungle ? seat : FxMath.V2(_x + 0.5f * at.x * _sx, _y - 3.6f * _sy);
        return true;
    }

    private static void MakeRoot(float z)
    {
        _root = FxRoot.New("MrpDropship");
        // 反転したマップでも船の向きを合わせる (親の倍率は New が打ち消している)
        var b = _root.transform.localScale;
        _rootSx = b.x * _sx; _rootSy = b.y * _sy;
        _root.transform.localScale = FxMath.V3(_rootSx, _rootSy, 1f);
        _root.transform.position = FxMath.V3(_x, _y, z);
    }
    private static float _rootSx, _rootSy;

    // behind = 扉から船室の絵までの奥行き (間に人が入る)
    private static void MakeDoor(float z, float behind = 0f)
    {
        _cabin = MakeQuad("MrpDropshipCabin", _cabinSp, _root.transform, z + behind);
        float l = RearX + (DoorL - 0.5f) * RearW, r = RearX + (DoorR - 0.5f) * RearW, t = RearY + (0.5f - DoorT) * RearH, b = RearY + (0.5f - DoorB) * RearH;
        _cabin.Set(l, b, r, b, r, t, l, t);
        _door = MakeQuad("MrpDropshipDoor", _rearSp, _root.transform, z - 0.02f);
        _door.Uv(DoorL, 1f - DoorB, DoorR, 1f - DoorT);
    }

    // 後ろの蓋の角度: 1 = 起きて塞いでいる・0 = 手前の地面へ倒れて渡し板になっている。
    // 蝶番は下の縁。斜め上から見ているので、起き上がる途中で板はほぼ真横から見える
    private static void Fold(float k)
    {
        if (_door == null) return;
        float a = k * MathF.PI * 0.5f, s = FxMath.Sin(a), c = FxMath.Cos(a);
        float l = RearX + (DoorL - 0.5f) * RearW, r = RearX + (DoorR - 0.5f) * RearW, b = RearY + (0.5f - DoorB) * RearH, h = (DoorB - DoorT) * RearH;
        float tip = b + h * s - 1.95f * c, wide = 0.26f * c;
        _door.Set(l, b, r, b, r + wide, tip, l - wide, tip);
        float lit = 0.5f + 0.5f * FxMath.Abs(h * s - 1.95f * c) / 1.9f;
        _door.Shade((byte)(255f * FxMath.Clamp(lit, 0.5f, 1f)));
        _cabin.Show(k < 0.995f);
    }

    // ---- 飛び立つ ----
    internal static bool Begin()
    {
        bool was = _open;
        Stop();
        if (!Find()) return false;
        _on = true;
        _t0 = Time.time;
        _cue = 0;
        MakeRoot(ZShip);
        _ground = FxRoot.New("MrpDropshipGround");
        CopyShip();
        if (_craft != Craft.Fungle)
        {
            MakeDoor(-0.30f, _craft == Craft.Mira ? 0.10f : 0f);
            if (_craft == Craft.Polus)
            {
                _frame = MakeQuad("MrpDropshipRear", _rearSp, _root.transform, -0.24f);
                _lip = MakeQuad("MrpDropshipLip", _rearSp, _root.transform, -0.25f);
                _lidL = MakeQuad("MrpDropshipLidL", _lidSp, _root.transform, -0.36f);
                _lidR = MakeQuad("MrpDropshipLidR", _lidSp, _root.transform, -0.36f);
                _shadeL = MakeQuad("MrpDropshipShadeL", _lidSp, _root.transform, -0.34f);
                _shadeR = MakeQuad("MrpDropshipShadeR", _lidSp, _root.transform, -0.34f);
                Rear(0f);
                Lid(0f);
            }
            Fold(was || _craft == Craft.Polus ? 0f : 1f);
            MakeFans();
        }
        else
        {
            MakeRoughJets();
            DropshipRoots.Make(_root.transform, RootZ);
            DropshipTow.Make(_ground.transform, ZShip + 0.05f);
        }
        DropshipCrew.Lift(_root.transform, _x, _y, _sx, _sy, _craft == Craft.Fungle, _p.DirX, _p.DirY, RiderZ, _craft == Craft.Fungle ? float.MaxValue : ShutAt);
        _shadow = MakeSprite("MrpDropshipShadow", _shadowSp, _ground.transform, ZShadow);
        _light = MakeSprite("MrpDropshipLight", _soft, _ground.transform, ZLight);
        _shadow.color = _light.color = FxMath.Rgba(0f, 0f, 0f, 0f);

        // 開いている窓は絵の手前に残るので閉じる
        if (Minigame.Instance) Minigame.Instance.Close();
        if (Vanilla.Chat is { } chat && chat.IsOpenOrOpening) chat.ForceClosed();
        if (MapBehaviour.Instance && MapBehaviour.Instance.IsOpen) MapBehaviour.Instance.Close();
        Hood(true);
        Arena.HoldHud(true);
        FilmKit.ClearNotices();
        var c = Center();
        // 中の人が見える所まで寄せて始め、浮く時に引く
        if (_craft == Craft.Fungle) CameraLean.Begin(c.x + 0.5f * _sx, c.y - 0.5f, 1.45f, 0.9f);
        else CameraLean.Begin(c.x, c.y - 0.5f, 1.65f, 0.9f);
        MapMelt.ClearShip(c, ShutAt);
        Plugin.Logger.LogInfo($"dropship lift: begin {_craft} at=({_x:0.0},{_y:0.0}) scale=({_sx:0.00},{_sy:0.00}) parts={Hidden.Count}");
        return true;
    }

    // 蓋が閉まり切る時刻 (ファングルは幹が巻き終わる時刻)。停まっている所の床はここまでに魔界へ替わる
    private static float ShutAt => _craft switch { Craft.Polus => _p.Lid + LidSec, Craft.Fungle => _p.Lid + DropshipRoots.WrapSec, _ => _p.Fold + FoldSec };

    // 船の絵の真ん中 (世界)
    private static Vector2 Center()
    {
        if (_craft == Craft.Fungle) return FxMath.V2(_x, _y - 1.2f);
        return FxMath.V2(_x, _y + 0.9f * FxMath.Abs(_sy));
    }

    private static SpriteRenderer MakeSprite(string name, Sprite sp, Transform parent, float z)
    {
        var go = FxRoot.New(name, 0, parent);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        return sr;
    }

    // 船と、船に付いている物 (計器・箱) の絵を写して、元を隠す
    private static void CopyShip()
    {
        Transform from = _craft == Craft.Mira ? _src.transform : _src.transform.parent;
        var list = new List<(SpriteRenderer sr, float z)>();
        foreach (var sr in from.GetComponentsInChildren<SpriteRenderer>(false))
        {
            if (!sr || !sr.enabled || !sr.sprite) continue;
            list.Add((sr, sr.transform.position.z));
        }
        list.Sort((a, b) => b.z.CompareTo(a.z));
        PartZ.Clear();
        foreach (var e in list) PartZ.Add(e.z);
        for (int i = 0; i < list.Count; i++)
        {
            var sr = list[i].sr;
            Hidden.Add(sr);
            sr.enabled = false;
            if (_craft == Craft.Polus && sr.sprite.name == "ramp") continue; // 坂は起き上がる板として作り直す
            var p = sr.transform.position;
            var s = sr.transform.lossyScale;
            var sp = sr.sprite;
            if (_craft == Craft.Fungle && CleanOf(sp.name) is { } clean)
            {
                // 坂・左の壁・胴の絵には足元の砂が描き込まれている。船の分だけを持ち上げ、砂は地面に残す
                sp = clean.ship;
                var sand = MakeSprite("MrpDropshipSand", clean.sand, _ground.transform, ZShadow + 0.05f);
                sand.transform.position = FxMath.V3(p.x, p.y, ZShadow + 0.05f);
                World(sand.transform, s.x, s.y);
                Sand.Add(sand);
            }
            var copy = MakeSprite("MrpDropshipPart", sp, _root.transform, 0f);
            copy.flipX = sr.flipX;
            copy.flipY = sr.flipY;
            copy.color = sr.color;
            // 部品の間は 0.004 ずつ手前へ (蓋と扉は -0.24 より手前)
            Place(copy.transform, (p.x - _x) / _sx, (p.y - _y) / _sy, -0.004f * i, s.x / _sx, s.y / _sy);
            float rz = sr.transform.eulerAngles.z;
            if (rz != 0f) copy.transform.localRotation = FxMath.RotZ(_sx < 0f ? -rz : rz);
        }
    }

    // 乗っている人の奥行き (船の絵の親の中)。元の絵の並びのまま、手前の壁や物には隠れる。y = 足元 (船の単位)
    private static readonly List<float> PartZ = new();
    private static float RiderZ(float y)
    {
        float wy = _y + y * _sy;
        if (_craft == Craft.Mira) return -0.25f + 0.006f * y; // 船室の絵と扉の間
        if (_craft == Craft.Fungle) return RootZ + 0.01f + 0.0005f * y; // 巻き付く幹のすぐ奥
        int n = 0;
        while (n < PartZ.Count && PartZ[n] > wy / 1000f) n++;
        return -0.004f * n + 0.002f + 0.0001f * y;
    }

    private static (Sprite ship, Sprite sand)? CleanOf(string name) => name switch
    {
        "rampwithsand2_nobox" => (_rampSp[0], _rampSp[1]),
        "leftpanelandsand" => (_panelSp[0], _panelSp[1]),
        "dropship_bottomlayer" => (_hullSp[0], _hullSp[1]),
        _ => null,
    };

    // 本体の絵の画素 → 船の中の位置
    private static Vector2 At(float px, float py)
    {
        var piv = _src.sprite.pivot;
        return FxMath.V2((px - piv.x) / Ppu, (BodyPxH - py - piv.y) / Ppu);
    }

    private static void MakeFans()
    {
        foreach (var (px, py) in Fans)
        {
            var p = At(px, py);
            var blade = MakeSprite("MrpDropshipFan", _fanSp, _root.transform, 0f);
            Place(blade.transform, p.x, p.y, -0.40f, 1f, 1f);
            Blade.Add(blade);
            AddJet(p.x, p.y);
        }
        var right = At(1093.5f, 766f);
        var left = At(136.5f, 766f);
        AddFire(right.x, right.y, false, 0f);
        AddFire(left.x, left.y, true, 0f);
    }

    // 噴射口 4 つぶんの炎 (本編の絵)
    private static void AddFire(float x, float y, bool flip, float turn)
    {
        var f = MakeSprite("MrpDropshipFire", _fireSp[0], _root.transform, 0f);
        Place(f.transform, x, y, -0.46f, 1f, 1f);
        f.transform.localRotation = FxMath.RotZ(turn);
        f.flipX = flip;
        f.enabled = false;
        Fire.Add(f);
    }

    private static void AddJet(float x, float y)
    {
        var jet = MakeSprite("MrpDropshipJet", _jetSp[0], _root.transform, 0f);
        Place(jet.transform, x, y, -0.42f, 0.01f, 0.01f);
        jet.transform.localRotation = FxMath.RotZ(90f);
        jet.color = FxMath.Rgba(1f, 1f, 1f, 0f);
        Jet.Add(jet);
        var g = MakeSprite("MrpDropshipGlow", _soft, _root.transform, 0f);
        Place(g.transform, x, y, -0.44f, 1f, 1f);
        g.color = FxMath.Rgba(0.6f, 0.9f, 1f, 0f);
        Glow.Add(g);
    }

    // ファングルの壊れた船の噴射口 (左の箱の絵の羽根と、本体の絵の右の箱)
    private static void MakeRoughJets()
    {
        AddJet(-6.75f, 0.10f); AddJet(-5.85f, -0.20f); AddJet(-6.95f, -0.75f); AddJet(-6.05f, -0.95f);
        AddJet(3.75f, -1.05f); AddJet(4.55f, -0.75f); AddJet(3.95f, -1.75f); AddJet(4.75f, -1.45f);
        AddFire(4.3f, -0.55f, false, 24f);
        AddFire(-6.45f, 0.05f, true, 24f);
    }

    // 後ろの枠が船体の縁の向こうから立ち上がる (0 = 隠れている・1 = 立った)
    private static void Rear(float k)
    {
        if (_frame == null) return;
        bool on = k > 0.001f;
        _frame.Show(on);
        _lip.Show(on);
        if (!on) return;
        float x0 = RearX - RearW / 2f, x1 = RearX + RearW / 2f, hinge = RearY + (0.5f - DoorB) * RearH, bot = RearY - RearH / 2f, top = RearY + RearH / 2f;
        float full = top - hinge, vh = 1f - DoorB;
        _frame.Uv(0f, vh + (1f - vh) * (1f - k), 1f, 1f);
        _frame.Set(x0, hinge, x1, hinge, x1, hinge + full * k, x0, hinge + full * k);
        _lip.Uv(0f, 0f, 1f, vh);
        _lip.Set(x0, bot, x1, bot, x1, hinge, x0, hinge);
        var c = FxMath.Rgba32(255, 255, 255, (byte)(255f * FxMath.Clamp01(k * 3f)));
        _lip.Tint(c, c);
    }

    // 屋根の蓋が左右の壁から滑り出る (0 = 壁の中・1 = 真ん中で合わさった)。合わせ目の側から先に見えてくる
    private static void Lid(float k)
    {
        if (_lidL == null) return;
        bool on = k > 0.001f;
        _lidL.Show(on); _lidR.Show(on);
        bool shade = on && k < 0.999f;
        _shadeL.Show(shade); _shadeR.Show(shade);
        if (!on) return;
        float h = LidW / 2f, l = LidX - h, r = LidX + h, b = LidY - LidH / 2f, t = LidY + LidH / 2f, w = h * k;
        _lidL.Uv(0.5f * (1f - k), 0f, 0.5f, 1f);
        _lidL.Set(l, b, l + w, b, l + w, t, l, t);
        _lidR.Uv(0.5f, 0f, 1f - 0.5f * (1f - k), 1f);
        _lidR.Set(r - w, b, r, b, r, t, r - w, t);
        // 船室へ落ちる蓋の影
        float s = FxMath.Min(0.55f, h * (1f - k));
        var dark = FxMath.Rgba32(0, 0, 0, 120);
        var none = FxMath.Rgba32(0, 0, 0, 0);
        _shadeL.Uv(0.4f, 0.4f, 0.42f, 0.42f);
        _shadeR.Uv(0.4f, 0.4f, 0.42f, 0.42f);
        _shadeL.Set(l + w, b + 0.5f, l + w + s, b + 0.5f, l + w + s, t - 0.5f, l + w, t - 0.5f);
        _shadeR.Set(r - w - s, b + 0.5f, r - w, b + 0.5f, r - w, t - 0.5f, r - w - s, t - 0.5f);
        _shadeL.Tint(dark, none);
        _shadeR.Tint(none, dark);
    }

    // ---- 毎フレーム ----
    private static float Ease(float k) { k = FxMath.Clamp01(k); return k * k * (3f - 2f * k); }

    // LateUpdate (カメラの寄せより前)
    internal static void Tick()
    {
        if (_hold)
        {
            // 次の映像が始まったら黒を渡す。始まらない (ホストが抜けた) 時は自分で明ける
            if (VoyageFilm.On) _hold = false;
            else if (Time.time >= _holdUntil || !ShipStatus.Instance) { _hold = false; FilmKit.Black(0f); Arena.HoldHud(false); }
        }
        if (_open)
        {
            if (!_root || _gen != GameClock.TerrainGen) { Stop(); return; }
            float k = (Time.time - _openAt) / 1.3f;
            if (k < 1.1f) Fold(1f - Drop(k));
            return;
        }
        if (!_on) return;
        if (!_root || _gen != GameClock.TerrainGen || !ShipStatus.Instance) { Stop(); return; }
        float t = Time.time - _t0;
        Cues(t);
        if (!_on) return;
        Move(t);
        Bars(FxMath.Clamp01(t / 0.7f));
        Wash(Time.deltaTime, t);
        if (t > _p.End - 0.55f) FilmKit.Black((t - (_p.End - 0.55f)) / 0.5f);
        if (t >= _p.End) Finish();
    }

    // 倒れる板: 落ち始めは遅く、地面で小さく跳ねる
    private static float Drop(float k)
    {
        if (k <= 0f) return 0f;
        if (k < 0.8f) { float a = k / 0.8f; return a * a; }
        float b = FxMath.Clamp01((k - 0.8f) / 0.2f);
        return 1f - 0.05f * FxMath.Sin(b * MathF.PI);
    }

    // 起き上がる板・滑る蓋: 動き始めは重く、最後に閉まり切る
    private static float Heavy(float k)
    {
        k = FxMath.Clamp01(k);
        return k * k * (2.6f - 1.6f * k);
    }

    private static float _shipX, _shipY, _power, _alt;

    private static void Move(float t)
    {
        if (_craft != Craft.Fungle)
        {
            Fold(Heavy((t - _p.Fold) / FoldSec));
            Rear(Ease((t - _p.Fold - FoldSec * 0.45f) / (FoldSec * 0.5f)));
            if (_p.Lid >= 0f) Lid(Heavy((t - _p.Lid) / LidSec));
        }
        // 噴射の強さ: 羽根が回り始めて唸り、浮く時に強まり、抜ける時に最大
        float spin = Ease((t - _p.Spin) / 1.2f), rise = Ease((t - _p.Rise + 0.3f) / 0.7f), go = Ease((t - _p.Go) / 0.6f);
        float power = 0.35f * spin + 0.35f * rise + 0.3f * go;
        if (_craft == Craft.Fungle)
        {
            // 一度咳き込んでから全開。引き戻されるたびに息をつく
            float gasp = FxMath.Max(Bump(t, Yank1, 0.4f), Bump(t, Yank2, 0.5f));
            power = FxMath.Max(0.9f * Bump(t, _p.Spin + 0.1f, 0.4f), rise * (1f - 0.7f * gasp)) * (0.86f + 0.14f * FxMath.Sin(t * 41f) * FxMath.Sin(t * 17f));
        }
        _power = power;
        // 高さ: ゆっくり離れ、少し沈んでから持ち直す
        float up = FxMath.Clamp01((t - _p.Rise) / RiseSec);
        float alt = up * up * (3f - 2f * up) * 1.7f;
        if (t > _p.Rise) alt += 0.07f * FxMath.Sin((t - _p.Rise) * 3.1f) * FxMath.Clamp01(t - _p.Rise);
        float jolt = 0f;
        if (_craft == Craft.Fungle)
        {
            // 浮き切れない: 咳き込んで持ち上がりかけて落ち、引き戻されるたびに床へ寄せられる
            jolt = 0.24f * Bump(t, _p.Spin + 0.2f, 0.4f);
            alt = alt * (0.42f - 0.12f * FxMath.Clamp01((t - Yank1) / 0.3f)) + jolt - 0.16f * (Bump(t, Yank1, 0.5f) + Bump(t, Yank2, 0.5f));
            if (alt < 0f) alt = 0f;
        }
        float g = FxMath.Max(0f, t - _p.Go), run = 1.1f * g * g + 1.5f * g * g * g;
        // 逃げる向きへじりじり進んでは、一気に引き戻される
        if (_craft == Craft.Fungle) run += Haul(t);
        alt += 0.5f * g;
        _alt = alt;
        // 小刻みな震え (噴射の強さに合わせて・離れると収まる)
        float shiver = power * (t < _p.Rise + 0.6f ? 0.018f : 0.007f);
        float jx = shiver * FxMath.Sin(t * 71f), jy = shiver * FxMath.Sin(t * 83f + 1f);
        float sway = FxMath.Clamp01(t - _p.Rise) * (1f - FxMath.Clamp01(g * 1.4f));
        float dirX = _p.DirX * (_sx < 0f ? -1f : 1f);
        _shipX = _x + jx + 0.10f * sway * FxMath.Sin((t - _p.Rise) * 1.9f) + dirX * run;
        _shipY = _y + jy + alt * 0.82f + _p.DirY * run;
        float roll = sway * 1.5f * FxMath.Sin((t - _p.Rise) * 1.9f + 0.7f);
        if (_craft == Craft.Fungle) roll += (jolt * 7f + 1.6f * sway * FxMath.Sin(t * 2.7f) + 8f * Bump(t, Yank1, 0.7f) - 10f * Bump(t, Yank2, 0.8f) + 5f * Ease(g / 0.7f)) * (_sx < 0f ? -1f : 1f);
        // カメラへ近づく分だけ大きくなり、機首を下げて加速すると縦に少し縮む
        float grow = 1f + 0.045f * alt, dive = 1f - 0.07f * Ease(g / 0.8f);
        _root.transform.position = FxMath.V3(_shipX, _shipY, ZShip);
        _root.transform.localRotation = FxMath.RotZ(_sx < 0f ? -roll : roll);
        _root.transform.localScale = FxMath.V3(_rootSx * grow, _rootSy * grow * dive, 1f);

        // 地面の影: 船が離れるほど広がって薄れる
        float lift = FxMath.Clamp01(alt / 2.2f);
        float sh = 0.55f * FxMath.Clamp01(alt / 0.25f) * (1f - 0.65f * lift) * (1f - FxMath.Clamp01(g / 0.9f));
        if (_craft == Craft.Fungle) sh = 0.55f * FxMath.Clamp01((t - _p.Rise) / 0.6f) * (1f - 0.4f * lift);
        _shadow.color = FxMath.Rgba(0f, 0f, 0f, sh);
        float ss = FxMath.Abs(_sx) * (1f + 0.16f * lift) * (_craft == Craft.Fungle ? 1.02f : 1f);
        float cx = _craft == Craft.Fungle ? _x - 0.3f * _sx : _x + 0.12f * _sx, cy = _craft == Craft.Fungle ? _y - 0.4f : _y + (BodyPxH * 0.5f / Ppu - 3.1f) * _sy;
        _shadow.transform.position = FxMath.V3(cx + dirX * run, cy + _p.DirY * run - 0.12f * alt, ZShadow);
        World(_shadow.transform, ss, ss * 0.96f);
        if (_craft == Craft.Fungle) _shadow.transform.localRotation = FxMath.RotZ(_sx < 0f ? -24f : 24f);
        // 噴射の光が床を照らす
        float lit = power * (1f - 0.6f * lift) * (1f - FxMath.Clamp01(g / 0.8f)) * (0.92f + 0.08f * FxMath.Sin(t * 53f));
        _light.color = FxMath.Rgba(0.45f, 0.8f, 1f, 0.42f * lit);
        _light.transform.position = FxMath.V3(cx, cy - 1.4f, ZLight);
        World(_light.transform, 17f, 9f);

        // 羽根・噴流・噴射口の光
        int frame = (int)(t / 0.06f);
        for (int i = 0; i < Blade.Count; i++)
        {
            float a = t < _p.Spin ? 0f : 260f * (t - _p.Spin) * (t - _p.Spin) * FxMath.Min(1f, 2.4f / FxMath.Max(0.5f, t - _p.Spin));
            Blade[i].transform.localRotation = FxMath.RotZ((i & 1) == 0 ? a : -a);
        }
        for (int i = 0; i < Jet.Count; i++)
        {
            float flick = 0.88f + 0.12f * FxMath.Sin(t * 60f + i * 2.1f);
            float len = (0.7f + 1.5f * rise + 3.2f * go) * power * flick, wide = 0.42f + 0.16f * go;
            Jet[i].sprite = _jetSp[(frame + i) & 3];
            Jet[i].color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01(power * 1.6f - 0.1f));
            Jet[i].transform.localScale = FxMath.V3(FxMath.Max(0.01f, len / 5.6f), wide, 1f);
            Glow[i].color = FxMath.Rgba(0.62f, 0.92f, 1f, FxMath.Clamp01(power * 1.1f) * flick);
            float gs = 0.8f + 0.7f * power;
            Glow[i].transform.localScale = FxMath.V3(gs, gs, 1f);
        }
        for (int i = 0; i < Fire.Count; i++)
        {
            // 点くまでは唸るだけ。点いてからは強さに合わせて伸びる
            bool lit2 = power > 0.3f;
            if (Fire[i].enabled != lit2) Fire[i].enabled = lit2;
            if (!lit2) continue;
            Fire[i].sprite = _fireSp[(frame + i * 3) % 6];
            float e = FxMath.Clamp01((power - 0.3f) / 0.4f);
            Fire[i].color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01(e * 1.5f));
            Fire[i].transform.localScale = FxMath.V3(1f, 0.55f + 0.5f * e + 0.55f * go, 1f);
        }
        DropshipCrew.Tick(t, jolt);
        if (_craft == Craft.Fungle)
        {
            DropshipRoots.Tick(t - _p.Lid);
            float buzz = MathF.Exp(-4f * FxMath.Max(0f, t - Yank1)) * (t >= Yank1 ? 1f : 0f) + MathF.Exp(-4f * FxMath.Max(0f, t - Yank2)) * (t >= Yank2 ? 1f : 0f)
                + 0.35f * FxMath.Clamp01((t - _p.Rise) / 0.5f);
            // 噴射が押し始めると張り切る
            float tight = 0.25f * Ease((t - _p.Lid) / 1.2f) + 0.72f * Ease((t - _p.Rise) / 0.6f);
            DropshipTow.Tick(_shipX, _shipY, _x + dirX * 3f * g * g, _y + _p.DirY * 3f * g * g, dirX, _p.DirY, t, (t - TowAt) / TowSec, tight, buzz, FxMath.Abs(_sx), _sx < 0f ? -1f : 1f);
        }
        foreach (var sr in Sand)
        {
            // 船が離れても地面に残る砂: 床と一緒に黒赤く染まって消える
            float k = Ease((t - ShutAt * 0.35f) / (ShutAt * 0.5f));
            sr.color = FxMath.Rgba(1f - 0.75f * k, 1f - 0.92f * k, 1f - 0.92f * k, 1f - k * k);
        }
        if (_jetSnd)
        {
            _jetSnd.volume = _jetVol * power * (1f - 0.75f * FxMath.Clamp01((t - _p.Go - 1.3f) / 1.1f));
            _jetSnd.pitch = 0.62f + 0.42f * power;
        }
    }

    // 船尾の側へ引かれた距離 (負 = 噴射で逃げた分)
    private static float Haul(float t) =>
        -0.95f * Ease((t - _p.Rise - 0.1f) / 1.2f) + 1.5f * Snap((t - Yank1) / 0.26f)
        - 0.75f * Ease((t - Yank1 - 0.35f) / 0.95f) + 1.9f * Snap((t - Yank2) / 0.28f) - 0.45f * Ease((t - Yank2 - 0.35f) / 0.55f);

    // 一気に引かれて、行き過ぎずに止まる
    private static float Snap(float k)
    {
        k = 1f - FxMath.Clamp01(k);
        return 1f - k * k * k;
    }

    // a から len 秒の、立ち上がって戻る山
    private static float Bump(float t, float a, float len)
    {
        float k = (t - a) / len;
        return k <= 0f || k >= 1f ? 0f : FxMath.Sin(k * MathF.PI);
    }

    // 世界の倍率で置く (親の倍率を打ち消す)
    private static void World(Transform t, float sx, float sy)
    {
        t.localScale = FxMath.V3(sx, sy, 1f);
    }

    // ---- 決まった時刻に 1 回だけ起きる事 ----
    private static void Cues(float t)
    {
        for (; ; )
        {
            bool fungle = _craft == Craft.Fungle;
            float at = _cue switch
            {
                0 => fungle ? TowAt : _p.Fold,
                1 => fungle ? ShutAt : _p.Fold + FoldSec,
                2 => fungle ? _p.Spin + 0.1f : _p.Lid,                              // ミラHQは蓋が動かない (何も起きない)
                3 => fungle ? _p.Rise - 0.2f : _craft == Craft.Polus ? _p.Lid + LidSec - 0.04f : _p.Spin,
                4 => fungle ? Yank1 : _p.Spin,
                5 => fungle ? Yank2 : _p.Rise - 0.25f,
                6 => _p.Go,
                7 => _p.Go + 0.75f,
                _ => float.MaxValue,
            };
            if (t < at) return;
            Cue(_cue++);
        }
    }

    private static void Cue(int n)
    {
        var c = Center();
        bool fungle = _craft == Craft.Fungle;
        switch (n)
        {
            case 0:
                if (fungle) { Hearing.Self("rite_roots_crawl", 0.9f); Hearing.Self("hall_melt", 0.6f); }
                else Hearing.Self("noise_gat_raise", 0.9f, 0.68f);
                break;
            case 1:
                if (fungle)
                {
                    // 幹が締まる: 船体が軋み、足元の埃が跳ねる
                    Hearing.Self("ship_lurch_creak", 0.9f, 0.85f);
                    Hearing.Self("battle_hull_creak", 0.7f);
                    ShipLurch.Begin(0.6f, gloom: 0f, power: 0.55f);
                    Kick(20, 1.3f);
                }
                else { Hearing.Self("grip_stop", 0.75f, 1.12f); ShipLurch.Begin(0.45f, gloom: 0f, power: 0.35f); }
                break;
            case 2:
                if (fungle) { Sound(); Hearing.Self("noise_flt_ignite", 0.55f, 0.7f); Hearing.Self("battle_hull_creak", 0.8f); Kick(26, 1.6f); }
                else if (_craft == Craft.Polus) Hearing.Self("noise_flt_gate_open", 0.35f, 0.8f);
                break;
            case 3:
                if (fungle)
                {
                    // 全開で逃げようとする
                    Hearing.Self("noise_flt_ignite", 0.85f, 0.85f);
                    ShipLurch.Begin(1.2f, gloom: 0f, power: 0.5f);
                    CameraLean.Aim(c.x + 0.4f * _sx, c.y - 0.2f, 1.65f, 1.4f);
                    Kick(OperatingSystem.IsAndroid() ? 24 : 40, 3.0f);
                }
                if (_craft != Craft.Polus) break;
                // 蓋が合わさる: 継ぎ目から埃が跳ねる
                Hearing.Self("grip_stop", 0.95f, 0.9f);
                Hearing.Self("nova_plates", 0.6f, 0.75f);
                ShipLurch.Begin(0.6f, gloom: 0f, power: 0.6f);
                for (int i = 0; i < 9; i++)
                    Puff(_x + FxMath.Range(-0.12f, 0.12f), _y + (0.6f + i * 0.62f) * _sy, FxMath.Range(-0.9f, 0.9f), FxMath.Range(0.05f, 0.3f), 0.5f, 1.3f, FxMath.Range(0.8f, 1.2f), 0.55f, true);
                break;
            case 4:
                if (fungle) Yanked(0.75f);
                else { Sound(); Hearing.Self("station_up", 0.8f, 0.7f); Hearing.Self("noise_steam", 0.4f, 0.8f); }
                break;
            case 5:
                if (fungle) { Yanked(1f); break; }
                Hearing.Self("noise_flt_ignite", 0.9f, 0.92f);
                ShipLurch.Begin(1.8f, gloom: 0f, power: 0.7f);
                CameraLean.Aim(c.x, c.y + 0.9f, 2.4f, 2.2f);
                Kick(OperatingSystem.IsAndroid() ? 26 : 46, 3.4f);
                break;
            case 6:
                Hearing.Self("flight_bank_1", 0.8f);
                float dx = _p.DirX * (_sx < 0f ? -1f : 1f);
                CameraLean.Aim(c.x + dx * 11f, c.y + _p.DirY * 11f, fungle ? 2.2f : 2.65f, 2.6f);
                break;
            case 7:
                Hearing.Self("noise_flt_pass_2", 0.9f, 0.9f);
                break;
        }
    }

    // 引き戻された瞬間: 幹が鳴り、船体がうめき、床を擦った土煙が上がる
    private static void Yanked(float k)
    {
        Hearing.Self("noise_flt_root_grab", 0.9f * k);
        Hearing.Self("battle_hull_creak", 0.9f * k, 0.9f);
        Hearing.Self("ship_lurch_creak", 0.8f * k, 0.9f);
        ShipLurch.Begin(0.7f, gloom: 0f, power: 0.8f * k);
        Kick(OperatingSystem.IsAndroid() ? 16 : 30, 2.4f);
    }

    private static void Sound()
    {
        var clip = Hearing.Clip("noise_flt_jet_rear");
        if (!clip) return;
        _jetSnd = _root.AddComponent<AudioSource>();
        _jetSnd.clip = clip;
        _jetSnd.loop = true;
        _jetSnd.spatialBlend = 0f;
        _jetSnd.volume = 0f;
        _jetVol = 0.62f * AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
        _jetSnd.Play();
    }

    // ---- 噴射が押し広げる土煙 ----
    private sealed class Grain { public SpriteRenderer Sr; public float X, Y, Vx, Vy, Age, Life, S0, S1, A, R, G, B; public int Seed, Shown; public bool Live, Hull; }
    private static readonly List<Grain> Grains = new();
    private static readonly int MaxGrains = OperatingSystem.IsAndroid() ? 56 : 110;
    private static float _emit;

    private static void Kick(int n, float speed)
    {
        for (int i = 0; i < n; i++)
        {
            float a = (i + FxMath.Value) / n * MathF.PI * 2f, v = speed * FxMath.Range(0.7f, 1.25f);
            Ground(a, v);
        }
    }

    // 左右の噴射口の真下から、床に沿って外へ
    private static void Ground(float a, float v)
    {
        float s = FxMath.Abs(_sx), side = FxMath.Cos(a) >= 0f ? 1f : -1f;
        float px = _x + side * (_craft == Craft.Fungle ? 4.6f : 4.7f) * s, py = _y - 1.0f * s;
        float ca = FxMath.Cos(a), sa = FxMath.Sin(a);
        Puff(px + ca * 0.7f, py + sa * 0.45f, ca * v, sa * v * 0.6f, 1.3f, FxMath.Range(3.0f, 4.6f), FxMath.Range(1.5f, 2.6f), 0.8f, false);
    }

    private static void Puff(float x, float y, float vx, float vy, float s0, float s1, float life, float alpha, bool hull)
    {
        Grain g = null;
        foreach (var o in Grains) if (!o.Live) { g = o; break; }
        if (g == null)
        {
            if (Grains.Count >= MaxGrains) return;
            g = new Grain { Sr = MakeSprite("MrpDropshipWash", _puff[0], _ground.transform, ZSmokeBack) };
            Grains.Add(g);
        }
        g.Live = true; g.Hull = hull;
        g.X = x; g.Y = y; g.Vx = vx; g.Vy = vy; g.S0 = s0; g.S1 = s1; g.Life = life; g.A = alpha; g.Age = 0f;
        g.Seed = FxMath.Value < 0.5f ? 0 : 32; g.Shown = -1;
        // 魔界の赤い照りを受けた煙。ファングルは砂の色
        float k = FxMath.Range(0.82f, 1.05f);
        if (_craft == Craft.Fungle) { g.R = 0.86f * k; g.G = 0.62f * k; g.B = 0.46f * k; }
        else { g.R = 0.80f * k; g.G = 0.60f * k; g.B = 0.58f * k; }
        g.Sr.flipX = FxMath.Value < 0.5f;
        g.Sr.enabled = true;
    }

    private static void Wash(float dt, float t)
    {
        if (dt <= 0f) return;
        if (dt > 0.05f) dt = 0.05f;
        // 地面に近い間だけ噴き出す
        float near = FxMath.Clamp01(1f - _alt / 2.4f), rate = t > _p.Spin + 0.5f ? _power * near * (OperatingSystem.IsAndroid() ? 26f : 48f) : 0f;
        _emit += rate * dt;
        while (_emit >= 1f) { _emit -= 1f; Ground(FxMath.Value * MathF.PI * 2f, (1.6f + 3.4f * _power) * FxMath.Range(0.7f, 1.2f)); }
        // 継ぎ目からこぼれる砂
        if (_craft == Craft.Fungle && t > _p.Rise && t < _p.Go + 1.2f && FxMath.Value < dt * 16f)
            Puff(_shipX + FxMath.Range(-3.4f, 3.4f) * FxMath.Abs(_sx), _shipY - FxMath.Range(1.5f, 4f), 0f, -1.8f, 0.45f, 1.1f, 0.9f, 0.7f, true);
        float drag = 1f - FxMath.Min(0.9f, 1.5f * dt);
        foreach (var g in Grains)
        {
            if (!g.Live) continue;
            g.Age += dt;
            float k = g.Age / g.Life;
            if (k >= 1f) { g.Live = false; g.Sr.enabled = false; continue; }
            g.Vx *= drag; g.Vy *= drag;
            g.X += g.Vx * dt; g.Y += (g.Vy + (g.Hull ? 0f : 0.22f * k)) * dt;
            int f = g.Seed + (int)(k * 31.9f);
            if (f != g.Shown) { g.Shown = f; g.Sr.sprite = _puff[f]; }
            float a = g.A * FxMath.Clamp01(k * 7f) * (1f - k * k);
            g.Sr.color = FxMath.Rgba(g.R, g.G, g.B, a);
            float e = 1f - (1f - k) * (1f - k), s = g.S0 + (g.S1 - g.S0) * e;
            // 船の基準点より手前の煙は船の前・奥の煙は船の後ろ
            float z = g.Hull ? ZSmokeFront : (g.Y < _y - 1.9f ? ZSmokeFront : ZSmokeBack) + (g.Y - _y) * 0.004f;
            g.Sr.transform.position = FxMath.V3(g.X, g.Y, z);
            g.Sr.transform.localScale = FxMath.V3(s, s, 1f);
        }
    }

    // ---- 画面 ----
    // 視界の影を外す (動く船は影のカメラに写らないので、影が掛かると視界の外で消える)
    private static void Hood(bool on)
    {
        if (on)
        {
            var hud = Vanilla.Hud;
            var q = hud ? hud.ShadowQuad : null;
            if (!q || _dark) return;
            _dark = q;
            _darkWas = q.gameObject.activeSelf;
            q.gameObject.SetActive(false);
            ShadowView.SetShadowShown(false);
            return;
        }
        if (_dark)
        {
            // 演出の間に死んだ人には戻さない (幽霊は影なしで見る)
            var lp = PlayerControl.LocalPlayer;
            bool ghost = lp && lp.Data != null && lp.Data.IsDead;
            if (_darkWas && !ghost) _dark.gameObject.SetActive(true);
            if (_darkWas) ShadowView.SetShadowShown(true); // 元から外れていた時 (ズームで引いている) は触らない
        }
        _dark = null;
    }

    // 同じ見せ方を使う別の船 (SkeldDock) の口: 視界の影を外して上下の帯を出す・戻す
    internal static void Frame(float k) { Hood(true); Bars(FxMath.Clamp01(k)); }
    internal static void Unframe()
    {
        Hood(false);
        if (_bars) Object.Destroy(_bars);
        _bars = null;
    }

    // 上下の黒い帯 (この後の映像と同じ幅)
    private static void Bars(float k)
    {
        if (!_bars)
        {
            var hud = Vanilla.Hud;
            _bars = FxRoot.NewHud("MrpLiftBars");
            if (!_bars) return;
            if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpLiftBar");
            _bars.transform.localPosition = FxMath.V3(0f, 0f, -300f);
            _barH = hud.UICamera ? hud.UICamera.orthographicSize : 3f;
            float w = _barH * 2f * (hud.UICamera ? hud.UICamera.aspect : 1.78f) + 1f, size = _white.bounds.size.x;
            foreach (int s in new[] { 1, -1 })
            {
                var go = FxRoot.New("Bar", _bars.layer, _bars.transform);
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = _white;
                sr.color = Color.black;
                sr.sortingOrder = 30990;
                go.transform.localScale = FxMath.V3(w / size, _barH * 2f / size, 1f);
                if (s > 0) _barT = go.transform; else _barB = go.transform;
            }
        }
        float y = _barH * 2f - _barH * 2f * 0.085f * Ease(k);
        _barT.localPosition = FxMath.V3(0f, y, 0f);
        _barB.localPosition = FxMath.V3(0f, -y, 0f);
    }

    // 最後まで見せた: 暗いまま次の映像を待つ
    private static void Finish()
    {
        FilmKit.Black(1f);
        Clear();
        _hold = true;
        _holdUntil = Time.time + 6f;
        Plugin.Logger.LogInfo("dropship lift: end");
    }

    // 途中でやめる・部屋を出た
    internal static void Stop()
    {
        bool shown = _on || _hold;
        _hold = false;
        Clear();
        if (shown) { FilmKit.Black(0f); Arena.HoldHud(false); }
    }

    private static void Clear()
    {
        if (!_on && !_open && !_root) return;
        _on = _open = false;
        ShipLurch.Stop();
        CameraLean.Stop();
        Hood(false);
        DropshipRoots.Drop();
        DropshipTow.Drop();
        DropshipCrew.Drop();
        Sand.Clear();
        foreach (var sr in Hidden) if (sr) sr.enabled = true;
        Hidden.Clear();
        Glow.Clear(); Jet.Clear(); Blade.Clear(); Fire.Clear(); Grains.Clear();
        if (_root) Object.Destroy(_root);
        if (_ground) Object.Destroy(_ground);
        if (_bars) Object.Destroy(_bars);
        foreach (var o in Trash) if (o) Object.Destroy(o);
        Trash.Clear();
        _root = _ground = _bars = null;
        _door = _frame = _lip = _lidL = _lidR = _shadeL = _shadeR = _cabin = null;
        _shadow = _light = null;
        _jetSnd = null;
        _src = null;
        _emit = 0f;
    }

    internal static string Stat() => $"on={_on} open={_open} hold={_hold} craft={_craft} t={(_on ? Time.time - _t0 : 0f):0.0}/{_p.End:0.0} alt={_alt:0.0} power={_power:0.00} grains={Grains.Count} {DropshipCrew.Stat()}";
}
