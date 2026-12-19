using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物が勝った後の映像の、船の中の場面 (自分の画面だけ・位置と通信には触らない)。使い手は進み (0〜1) を毎フレーム渡す。
//   灯りが落ちる → 部屋の入り口に鯨幕が上から下りる (近い入り口から順に) → カメラがゆっくり引く間に、幕の下と足元から
//   船の床が畳へ・高い壁が鯨幕へ替わって広がり、入り口の脇に行灯と供花が立ち上がる → 奥から赤い光が差す →
//   生きている人が全員うずくまって手を合わせる → 入り口の足元から根が床を割って這い広がり、人は根と花に呑まれて木になる → 船が軋んで傾く
internal static class DefeatShip
{
    // 拍 (秒)。全部の版と短い版
    private readonly record struct Beats(float Len, float Dark, float VeilAt, float VeilPer, float VeilLen, float RedAt, float RedLen,
        float KneelAt, float RootAt, float GrowAt, float GrowLen, float AshAt, float LurchAt, float LurchSkip,
        float CamAt, float CamSec, float SeepAt, float SeepSpeed);
    private static readonly Beats Full = new(7.0f, 0.8f, 0.5f, 0.06f, 1.1f, 1.6f, 1.0f, 1.9f, 2.8f, 3.0f, 3.0f, 5.6f, 4.8f, 0f,
        0.4f, 3.4f, 0.9f, 3.6f);
    private static readonly Beats Brief = new(2.6f, 0.3f, 0.1f, 0.02f, 0.5f, 0.3f, 0.4f, 0.4f, 0.7f, 0.8f, 1.2f, 1.8f, 1.4f, 0.8f,
        0.05f, 1.3f, 0.2f, 9f);

    private const float DarkMax = 0.52f, DarkEnd = 0.7f;   // 灯りが落ちた暗さ・終わりの暗さ
    private const float RedTop = 0.46f, RedBottom = 0.03f;  // 赤い光の濃さ (画面の上 = 奥 から差し、手前ほど届かない)
    private const float Wide = 1.7f;                        // カメラを引いて、まわりの入り口まで映す
    private const float BaseView = 3f;                      // 本編の世界のカメラの広さ (orthographicSize)
    private const int SeepDoors = 6, StandDoors = 4;        // 葬儀場が広がり始める入り口・行灯と供花を立てる入り口 (近い順)
    private const float StandOut = 0.4f, StandIn = 0.5f;    // 置き物を幕の端から外へ・入り口の線から自分の側へ
    private const float VeilReach = 14f;                    // 幕を下ろす入り口 (自分からこの距離まで)
    private const int RootMax = 8;                          // 根を出す入り口の数 (近い順)
    private const float OverlayZ = -60f;                    // HUD の字より奥・世界より手前

    private static bool _on;
    // 引いたカメラに合わせて、自分の視界も広げる (視界の外の影の縁が映らないように)
    internal static float VisionMul { get; private set; } = 1f;
    private static Beats _b;
    private static float _s;
    private static GameObject _root, _dark, _red;
    private static SpriteRenderer _darkSr, _redSr;
    private static Sprite _white, _redGrad;
    private static readonly List<Annex.Door> Doors = new();
    private static readonly List<Annex.Door> DoorTry = new();
    private static float[] _veilAt = new float[0];
    private static readonly List<byte> Mourners = new();
    private static int _cue;
    private static bool _lurched, _cam;
    private static Vector2 _me;

    private sealed class Creep { public GameObject Go; public SpriteRenderer A, B; public float At; public int Shown = -1; }
    private static readonly List<Creep> Creeps = new();
    private static Sprite[] _creepFrames;

    internal static void Tick(float u, bool brief, byte abyss)
    {
        if (!_on && !Begin(brief)) return;
        float s = FxMath.Clamp01(u) * _b.Len;
        _s = s;
        Lights(s);
        Veils(s);
        if (!_cam && s >= _b.CamAt) { _cam = true; CameraLean.Begin(_me.x, _me.y, Wide, _b.CamSec); }
        HallSeep.Tick(s - _b.SeepAt);
        Kneel(s, abyss);
        Roots(s);
        Cues(s);
    }

    private static bool Begin(bool brief)
    {
        var lp = PlayerControl.LocalPlayer;
        var ship = ShipStatus.Instance;
        if (!lp || !ship) return false;
        _on = true;
        _b = brief ? Brief : Full;
        _cue = 0;
        _lurched = false;
        _me = lp.GetTruePosition();
        Overgrowth.Prepare();
        _root = FxRoot.New("MrpDefeatShip");
        // 部屋の入り口 (同じ入り口は隣の部屋からも見つかるので、1 つにまとめる)。遠い所は下ろさない
        Doors.Clear();
        foreach (var r in SkeldCopy.StageRooms)
        {
            if (!r || !r.roomArea) continue;
            Annex.FindDoors(r, DoorTry);
            foreach (var d in DoorTry)
            {
                float dx = d.X - _me.x, dy = d.Y - _me.y;
                if (dx * dx + dy * dy > VeilReach * VeilReach || Near(d)) continue;
                Doors.Add(d);
            }
        }
        Doors.Sort((a, b) => Dist(a).CompareTo(Dist(b)));
        if (_root) FuneralHall.BuildShipVeils(_root.transform, Doors);
        _veilAt = new float[Doors.Count];
        for (int i = 0; i < Doors.Count; i++)
            _veilAt[i] = _b.VeilAt + FxMath.Sqrt(Dist(Doors[i])) * _b.VeilPer * 3f + Hash(i) * 0.15f;
        Overlays();
        _cam = false;
        Seep();
        VisionMul = Wide * 1.15f;
        Plugin.Logger.LogInfo($"[DefeatShip] begin doors={Doors.Count} brief={brief}");
        return true;
    }

    // 引いた後の画角いっぱいに、幕の下と自分の足元から葬儀場が広がる用意 (焼くのは始まりの数フレームに分ける)
    private static void Seep()
    {
        // 焼く広さは本編の画面の広さ (3) を引いた分だけ (広く見ている人の広さには合わせない: 1 枚が大きくなりすぎる)
        var cam = Camera.main;
        float half = BaseView * Wide, aspect = cam ? cam.aspect : 1.78f;
        Sources.Clear();
        Sources.Add(_me);
        for (int i = 0; i < FxMath.Min(SeepDoors, Doors.Count); i++) Sources.Add(FxMath.V2(Doors[i].X, Doors[i].Y));
        Stands.Clear();
        for (int i = 0; i < FxMath.Min(StandDoors, Doors.Count); i++)
        {
            var d = Doors[i];
            bool across = (d.Dir & 1) == 0;
            float side = across ? (_me.y >= d.Y ? 1f : -1f) : (_me.x >= d.X ? 1f : -1f);
            float off = d.Half + StandOut;
            for (int k = -1; k <= 1; k += 2)
            {
                var at = across ? FxMath.V2(d.X + k * off, d.Y + side * StandIn) : FxMath.V2(d.X + side * StandIn, d.Y + k * off);
                Stands.Add((at, (i + (k > 0 ? 1 : 0)) % 2 == 0, Hash(i * 2 + k + 40) * 0.25f));
            }
        }
        if (_root) HallSeep.Begin(_root.transform, _me, half * aspect + 0.6f, half + 0.6f, Sources, _b.SeepSpeed, Stands);
    }

    private static readonly List<Vector2> Sources = new();
    private static readonly List<(Vector2 at, bool lantern, float delay)> Stands = new();

    private static float Dist(in Annex.Door d) { float dx = d.X - _me.x, dy = d.Y - _me.y; return dx * dx + dy * dy; }

    private static bool Near(in Annex.Door d)
    {
        foreach (var o in Doors)
        {
            float dx = o.X - d.X, dy = o.Y - d.Y;
            if (dx * dx + dy * dy < 0.8f * 0.8f) return true;
        }
        return false;
    }

    internal static void Stop()
    {
        if (!_on) return;
        _on = false;
        HallSeep.Stop();
        ShipLurch.Stop();
        CameraLean.Stop();
        VisionMul = 1f;
        foreach (var id in Mourners)
        {
            Overgrowth.Drop(id);
            if (CrewFlip.ClipOf(id) == "mourn") CrewFlip.Stop(id);
        }
        Mourners.Clear();
        FuneralHall.ClearShipVeils();
        Creeps.Clear();
        if (_root) Object.Destroy(_root);
        if (_dark) Object.Destroy(_dark);
        if (_red) Object.Destroy(_red);
        _root = _dark = _red = null;
        _darkSr = _redSr = null;
    }

    // ---- 灯り: 落ちかけては戻り、落ちきる。奥 (画面の上) から赤い光が差す ----
    private static void Overlays()
    {
        var hud = Vanilla.Hud;
        if (!hud) return;
        float h = hud.UICamera ? hud.UICamera.orthographicSize * 2f : 6f, aspect = hud.UICamera ? hud.UICamera.aspect : 1.78f;
        if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpDefeatWhite");
        // 上ほど濃い赤 (縦 64 段のなめらかな傾き)
        if (!_redGrad) _redGrad = FxSprites.Rect(4, 64, (_, y) => RedBottom + (RedTop - RedBottom) * (y + 0.5f) * (y + 0.5f) * (y + 0.5f), "MrpDefeatRed");
        _dark = Plate("MrpDefeatDark", _white, h, aspect, OverlayZ, out _darkSr);
        _red = Plate("MrpDefeatRedLight", _redGrad, h, aspect, OverlayZ - 0.5f, out _redSr);
    }

    private static GameObject Plate(string name, Sprite sp, float h, float aspect, float z, out SpriteRenderer sr)
    {
        sr = null;
        var go = FxRoot.NewHud(name);
        if (!go) return null;
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.color = FxMath.Rgba(0f, 0f, 0f, 0f);
        var b = sp.bounds.size;
        go.transform.localScale = FxMath.V3((h * aspect + 1f) / b.x, (h + 1f) / b.y, 1f);
        return go;
    }

    private static void Lights(float s)
    {
        if (_darkSr)
        {
            // 落ちる間は不規則にちらつき、落ちきった後は終わりへ向けてさらに沈む
            float k = FxMath.Clamp01(s / _b.Dark);
            float n = FxMath.Sin(s * 31f) * FxMath.Sin(s * 13.7f + 2f);
            float a = k < 1f ? DarkMax * k * (n > 0.3f ? 1f : 0.55f) : DarkMax + (DarkEnd - DarkMax) * FxMath.Clamp01((s - _b.Dark) / (_b.Len - _b.Dark));
            _darkSr.color = FxMath.Rgba(0f, 0f, 0f, a);
        }
        if (_redSr)
        {
            float r = FxMath.Clamp01((s - _b.RedAt) / _b.RedLen);
            r = r * r * (3f - 2f * r);
            // 灯りのように少しだけ揺らぐ
            float flick = 1f - 0.06f * (0.5f + 0.5f * FxMath.Sin(s * 7.3f) * FxMath.Sin(s * 3.1f + 1f));
            _redSr.color = FxMath.Rgba(0.78f, 0.04f, 0.03f, r * flick);
        }
    }

    // ---- 鯨幕: 近い入り口から順に、上から下りる (着いた後の裾の揺れのため、1 を越えた値もそのまま渡す) ----
    private static void Veils(float s)
    {
        int n = FuneralHall.ShipVeilCount;
        for (int i = 0; i < n && i < _veilAt.Length; i++)
            FuneralHall.FormShipVeil(i, FxMath.Max(0f, (s - _veilAt[i]) / _b.VeilLen), _me.x, _me.y);
    }

    // ---- 人: うずくまって手を合わせ、根と花に呑まれて木になる ----
    private static void Kneel(float s, byte abyss)
    {
        if (s < _b.KneelAt) return;
        var all = PlayerControl.AllPlayerControls;
        float grow = FxMath.Clamp01((s - _b.GrowAt) / _b.GrowLen);
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (!p || p.Data == null || p.Data.IsDead || p.inVent || p.PlayerId == abyss || Captive.Is(p.PlayerId)) continue;
            byte id = p.PlayerId;
            // 1 人ずつ少しずらして膝をつく
            if (s < _b.KneelAt + Hash(id + 7) * 0.3f) continue;
            if (!Mourners.Contains(id))
            {
                if (CrewFlip.IsPlaying(id) && CrewFlip.ClipOf(id) != "mourn") CrewFlip.Stop(id);
                if (!CrewFlip.Play(p, "mourn")) continue;
                Mourners.Add(id);
            }
            if (CrewFlip.ClipOf(id) != "mourn") continue;
            if (grow > 0f) Overgrowth.Grow(p, grow);
            if (s >= _b.AshAt) Overgrowth.Ashen(id, 1f);
        }
    }

    // ---- 根: 入り口の足元で床を割り、部屋の中へ這い広がる ----
    private static void Roots(float s)
    {
        if (s < _b.RootAt) return;
        if (Creeps.Count == 0 && _root) MakeCreeps();
        float grow = s - _b.RootAt;
        foreach (var c in Creeps)
        {
            float k = FxMath.Clamp01((grow - c.At) / FxMath.Max(0.5f, _b.Len - _b.RootAt - c.At));
            ShowCreep(c, 1f - (1f - k) * (1f - k));
        }
    }

    private static void MakeCreeps()
    {
        _creepFrames ??= ButtonIcons.Frames(BlightArt.Sheet, BlightArt.Frames, BlightArt.Ppu, BlightArt.Rows);
        if (_creepFrames == null) return;
        int n = FxMath.Min(RootMax, Doors.Count);
        float top = (1f - BlightArt.PivotY) * BlightArt.H;
        for (int i = 0; i < n; i++)
        {
            var d = Doors[i];
            // 入り口の線から部屋の内側へ少し入った所 (歩いて越える向きの先)
            float ox = d.Dir == 1 ? 0.5f : d.Dir == 3 ? -0.5f : 0f, oy = d.Dir == 0 ? 0.5f : d.Dir == 2 ? -0.5f : 0f;
            float x = d.X + ox, y = d.Y + oy;
            var go = FxRoot.New("MrpDefeatCreep", 0, _root.transform);
            go.transform.position = FxMath.V3(x - (BlightArt.PivotX - 0.5f) * BlightArt.W, y - (BlightArt.PivotY - 0.5f) * BlightArt.H, (y + top) / 1000f + 0.0006f);
            var c = new Creep { Go = go, A = Layer(go, "a", 0f), B = Layer(go, "b", -0.00001f), At = i * 0.18f + Hash(i + 3) * 0.2f };
            Creeps.Add(c);
        }
    }

    private static SpriteRenderer Layer(GameObject parent, string name, float z)
    {
        var go = FxRoot.New(name, parent.layer, parent.transform);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.enabled = false;
        return sr;
    }

    // 段の間は、次の段の絵を上へ重ねて濃くしていく (BlightArt と同じ見せ方)
    private static void ShowCreep(Creep c, float t)
    {
        if (!c.A || !c.B || t <= 0f) return;
        int frames = BlightArt.Frames;
        float f = t * (frames - 1);
        int k = FxMath.Min((int)f, frames - 1);
        if (k != c.Shown)
        {
            c.Shown = k;
            c.A.sprite = _creepFrames[k];
            c.A.enabled = true;
            c.B.enabled = k < frames - 1;
            if (k < frames - 1) c.B.sprite = _creepFrames[k + 1];
        }
        c.B.color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01(f - k));
    }

    // ---- 音と軋み ----
    private static void Cues(float s)
    {
        if (_cue == 0) { _cue = 1; Hearing.Self("rite_orin", 0.8f); }
        if (_cue == 1 && s >= _b.VeilAt + 0.1f)
        {
            _cue = 2;
            for (int i = 0; i < FxMath.Min(3, Doors.Count); i++)
                Hearing.At("rite_curtain_fall", Doors[i].X, Doors[i].Y, 9f, 0.6f, delay: FxMath.Max(0f, _veilAt[i] - s));
            Hearing.Self("funeral_chant", 0.45f);
        }
        if (_cue == 2 && s >= _b.RootAt) { _cue = 3; Hearing.Self("rite_roots_crawl", 0.7f); }
        if (_cue == 3 && s >= _b.AshAt - 0.6f) { _cue = 4; Hearing.Self("rite_roots_burst", 0.6f); }
        // 最後に船が軋んで傾く (灯りは自分で落としているので、揺れだけを借りる)
        if (!_lurched && s >= _b.LurchAt)
        {
            _lurched = true;
            ShipLurch.Begin(_b.Len - _b.LurchAt + 0.4f, _b.LurchSkip, gloom: 0f, power: 0.7f);
        }
    }

    private static float Hash(int i)
    {
        float x = FxMath.Sin(i * 12.9898f + 4.1f) * 43758.5453f;
        return x - (float)System.Math.Floor(x);
    }

    internal static string Stat() => _on ? $"ship s={_s:0.0} doors={Doors.Count} veils={FuneralHall.ShipVeilCount} mourners={Mourners.Count} creeps={Creeps.Count} {HallSeep.Stat()}" : "ship off";
}
