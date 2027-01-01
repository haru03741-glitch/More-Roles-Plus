using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 姿なき深淵の儀式の場 = 葬式会場 (マップの外の別の空間) と、儀式の部屋の入り口に掛かる鯨幕。
// 会場は 9 × 6.5 の小さな部屋で、口は 4 方向 (南の正面・西・東・北の脇)。奥 (北) の壁に花祭壇、その前に棺があり、棺の前で深淵が儀式をする。
// 囮の入り口は、同じ形で誰もいない 2 つ目の会場 (離れた所) へつながる。そちらには遺影・煙・読経・咲き変わる花が無い。
// 設えは 2 つ (和室 = 畳と座布団・現代の斎場 = タイルカーペットと椅子)。口・祭壇・供花の位置は同じで、試合ごとにホストが選ぶ。
// 灯りは 2 枚の絵を持ち、始めは暗い灯り (蝋燭 / 切れかけの蛍光灯)。儀式の半分で全部の灯りが落ち、祭壇の奥から赤い逆光が点く。
// 絵 (立体で描いた絵・Resources/Icons/abyss_hall_*.png・abyss_veil_*.png) の原点は会場の中心
internal static partial class FuneralHall
{
    internal const byte Kind = 1;          // 空間の種類 = Kind + 設えの番号
    internal const int Styles = 2;
    private static readonly string[] StyleNames = { "wa", "modern" };
    internal static string StyleName => StyleNames[_style];   // 最後に開いた会場の設え

    // マップの北の外。部屋の絵から 24 より離し (歩ける所の地図・損傷の地図の範囲の外)、
    // 位置の同期が運べる範囲 (試合の間は縦横とも ±150) には収める。範囲の外に置くと、他の人の画面でその人が範囲の端に張り付く。
    // 置き場は全員の端末で同じでないと人と会場がずれるので、実行時に測らずマップごとの表から引く
    private const float Cx = 0f;
    // マップ番号ごとの会場の中心の高さ (0 Skeld・1 Mira・2 Polus・3 dlekS・4 Airship・5 Fungle)。
    // 部屋の絵の北の端 (Skeld 約 11・Mira 約 34・Polus 約 6・Airship 約 33・Fungle 約 21) から 24 と会場の下半分より離す
    private static readonly float[] HallY = { 37f, 64f, 37f, 37f, 64f, 52f };
    private static object _cyMatch;
    private static float _cy = HallY[0];
    private static float Cy
    {
        get
        {
            if (ReferenceEquals(_cyMatch, RoleState.Match)) return _cy;
            _cyMatch = RoleState.Match;
            int map = Rules.MapRules.MapId;
            return _cy = HallY[map >= 0 && map < HallY.Length ? map : 0];
        }
    }
    // 誰もいない会場の、1 つ目からのずれ (同じ位置の同期の範囲の中で、互いの画面に入らないだけ離す)
    private const float EmptyDx = 36f;
    internal const int RiteRoom = 0, EmptyRoom = 1;
    private const float EmptyGlow = 0.6f;   // 誰もいない会場の灯りの濃さ
    private const float L = -4.5f, R = 4.5f, B = -3f, T = 3.5f;
    private const float MouthHalf = 1f, Stub = 1.2f;
    private const float SouthX = -1f, NorthX = 3.2f, SideY = -0.5f;
    private const float AltarL = -3.4f, AltarR = 1.4f, AltarB = 2.6f;
    private const float CoffinL = -1.85f, CoffinR = -0.15f, CoffinB = 2.0f;
    private const float CenserL = -1.45f, CenserR = -0.55f, CenserB = 1.8f; // 棺の前の焼香台
    // 床に立つ物 (設えごと): 中心・当たりの半分の幅と奥行き・絵の半分の幅・足元より下と上の絵の長さ。
    // 絵は全景にも描いてあり、同じ所を切り出した物を人と同じ奥行きの順に重ねて、後ろへ回った人を隠す
    private readonly record struct Prop(float X, float Y, float W, float H, float ArtW, float Down, float Up);
    private static readonly Prop[][] Props = { Furnish(false), Furnish(true) };

    private static Prop[] Furnish(bool modern)
    {
        var list = new List<Prop>();
        foreach (var (x, y) in new[] { (-4.05f, 1.95f), (4.08f, 2.7f), (4.08f, 1.15f), (1.9f, 2.35f) }) list.Add(new Prop(x, y, 0.16f, 0.12f, 0.33f, 0.13f, 1.2f));
        list.Add(new Prop(3.05f, -2.375f, 0.6f, 0.175f, 0.66f, 0.24f, 0.75f));
        if (!modern)
            foreach (var (x, y) in new[] { (-4.05f, 3.05f), (1.85f, 3.05f), (-4.05f, -2.5f), (4.05f, -2.5f) }) list.Add(new Prop(x, y, 0.14f, 0.1f, 0.19f, 0.12f, 1.05f));
        else
            foreach (float x in new[] { -3.15f, -2.4f, 0.4f, 1.15f, 1.9f })
                foreach (float y in new[] { -1.9f, -0.9f, 0.1f })
                    if (x < 1.5f || y < -0.5f) list.Add(new Prop(x, y, 0.21f, 0.13f, 0.27f, 0.17f, 0.64f));
        return list.ToArray();
    }
    private const int ShipLayer = 9, ShadowLayer = 10;
    private const float BodyLift = 0.3636f;

    // 絵
    private const float Ppu = 100f;
    private const float BasePivotX = 0.5f, BasePivotY = 0.4327f;
    private const float RedPivotX = 0.6966f, RedPivotY = -1.5843f;
    private const float FloorZ = 5f;        // 人より奥
    private const float GlowZ = -1.5f;      // 人より手前
    private const int GlowOrder = 150;      // 影の板より手前 (見えていない所の灯りも見える)
    private const float VeilHang = 1.0f;    // 正面から見る幕は、線の奥のこの高さまでを絵が覆う (影の線をここまで下げる)
    private const float VeilTint = 0.62f;   // 会場の中の幕は暗い部屋に合わせて沈める

    // 正面から見る幕の布の幅と、横から見る幕の長さ (絵ごと)
    // (NarrowFronts から先は、発着場・降下船・屋外のような広い口に掛ける分)
    private const int NarrowFronts = 4;
    private static readonly float[] FrontWidth = { 1.4f, 1.7f, 2.0f, 2.6f, 3.4f, 4.6f, 6.3f, 7.5f };
    private static readonly float[] FrontPivotX = { 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f };
    private static readonly float[] FrontPivotY = { 0.0236f, 0.0236f, 0.0236f, 0.0236f, 0.0236f, 0.0236f, 0.0236f, 0.0236f };
    private static readonly float[] SideLength = { 1.6f, 2.6f, 3.6f, 5.2f, 7.0f };
    private static readonly float[] SidePivotX = { 0.4478f, 0.5165f, 0.5135f, 0.5f, 0.5f };
    private static readonly float[] SidePivotY = { 0.2766f, 0.3368f, 0.3693f, 0.4009f, 0.4234f };

    // 深淵が儀式をする所 (棺の前)
    internal const float RiteX = Cx + SouthX;
    internal static float RiteY => Cy + 1.25f;

    private static Annex.Venue _venue;
    private static readonly Annex.Venue[] Venues = new Annex.Venue[Styles];
    private static int _style;
    private static SpriteRenderer _red;
    private static int _bloomStep = -1;
    private static float _redA, _redMul = 1f;     // 祭壇の彼岸花の濃さ (儀式の進み) と、会場が溶ける間に薄める分

    internal static void Register()
    {
        if (_venue != null)
        {
            // 置き場はマップごとに違うので、前の試合と違うマップなら外枠と口を今の置き場へ移す
            if (_placedY != Cy) foreach (var v in Venues) PlaceVenue(v);
            return;
        }
        for (int i = 0; i < Styles; i++)
        {
            int style = i;
            Venues[i] = NewVenue((root, doors) => Build(root, doors, style));
            Annex.Register((byte)(Kind + i), Venues[i]);
        }
        _venue = Venues[0];
    }

    private static float _placedY = float.NaN;

    private static Annex.Venue NewVenue(System.Action<Transform, List<Annex.Door>> build)
    {
        var venue = new Annex.Venue
        {
            HalfW = 4.5f + Stub + 0.5f, HalfH = 3.25f + Stub + 0.5f,
            FloorW = R - L, FloorH = T - B,
            Vision = 0.75f, Builds = true, BuildAt = BuildAt, Build = build, View = View, HoldsCritical = true,
            OpenSeconds = OpenSeconds, CloseSeconds = CloseSeconds, CloseReturn = CloseReturn,
            Reveal = Reveal, Frame = Frame, Passed = Passed, Damaged = OnDamaged, Cut = true, CutIn = "hall_form", CutOut = "hall_melt",
            Place = AnnexPlaces.Hall,
            FrontZ = FloorZ - 0.02f, // 全景・水面・赤い全景 (FloorZ - 0.01 まで) の手前・人の奥
        };
        venue.Rooms = new Vector2[] { default, new Vector2(EmptyDx, 0f) };
        PlaceVenue(venue);
        return venue;
    }

    // 仕掛け壁と設計台を立てられる床か: 部屋の床から、祭壇・棺・焼香台の上を除く (当たりは縁の線だけなので、中は当たり判定では分からない)
    private static bool BuildAt(float x, float y)
    {
        x -= Cx; y -= Cy;
        if (x > EmptyDx * 0.5f) x -= EmptyDx;
        if (x <= L || x >= R || y <= B || y >= T) return false;
        if (x > AltarL && x < AltarR && y > AltarB) return false;
        if (x > CoffinL && x < CoffinR && y > CoffinB) return false;
        return !(x > CenserL && x < CenserR && y > CenserB);
    }

    // 外枠の中心と向きごとの口を、今のマップの置き場へ
    private static void PlaceVenue(Annex.Venue venue)
    {
        float cy = Cy;
        _placedY = cy;
        venue.X = Cx;
        venue.Y = cy + 0.25f;
        venue.Mouths[0] = new Annex.Door { X = Cx + SouthX, Y = cy + B, Half = MouthHalf, Dir = 0 };
        venue.Mouths[1] = new Annex.Door { X = Cx + L, Y = cy + SideY, Half = MouthHalf, Dir = 1 };
        venue.Mouths[2] = new Annex.Door { X = Cx + NorthX, Y = cy + T, Half = MouthHalf, Dir = 2 };
        venue.Mouths[3] = new Annex.Door { X = Cx + R, Y = cy + SideY, Half = MouthHalf, Dir = 3 };
    }

    // 開いた時と閉じた時に呼ぶ物 (どの設えでも同じ)
    internal static void OnOpenClose(System.Action opened, System.Action closed)
    {
        foreach (var v in Venues) { v.Opened = opened; v.Closed = closed; }
    }

    // 絵は儀式が始まった瞬間ではなく、試合の始めに設えが決まった時に、裏で展開して 1 枚ずつ読んでおく (まとめて読むと 400ms ほど止まる)
    internal static void Prepare(int style)
    {
        if (style < 0 || style >= Styles) return;
        Register();
        if (_prepared[style]) return;
        _prepared[style] = true;
        string n = $"abyss_hall_{StyleNames[style]}_";
        Preload.Image("Icons", n + "melt", () => MeltSprites(style));
        Preload.Image("Icons", n + "a", () => Art(style, "a"));
        Preload.Image("Icons", n + "b", () => Art(style, "b"));
        Preload.Image("Icons", n + "props_a", () => PropSprites(style, false));
        Preload.Image("Icons", n + "props_b", () => PropSprites(style, true));
        Preload.Image("Icons", n + "glow", () => GlowSprite(style));
        Preload.Image("Icons", "abyss_hall_red", () => RedSprite());
        Preload.Image("Icons", "abyss_rite_creep", () => _creep ??= ButtonIcons.Frames("abyss_rite_creep", CreepFrames, Ppu));
        for (int k = 0; k < FrontWidth.Length; k++) Preload.Icon($"abyss_veil_f{k}", Ppu, FxMath.V2(FrontPivotX[k], FrontPivotY[k]));
        for (int k = 0; k < SideLength.Length; k++) Preload.Icon($"abyss_veil_s{k}", Ppu, FxMath.V2(SidePivotX[k], SidePivotY[k]));
        Preload.Icon("abyss_hall_portrait", Ppu, FxMath.V2(0.5f, PortraitPivotY));
    }
    private static readonly bool[] _prepared = new bool[Styles];

    private static Sprite Art(int style, string part) => ButtonIcons.Load($"abyss_hall_{StyleNames[style]}_{part}", Ppu, FxMath.V2(BasePivotX, BasePivotY));
    private static Sprite GlowSprite(int style) => ButtonIcons.Load($"abyss_hall_{StyleNames[style]}_glow", Ppu / 4f, FxMath.V2(BasePivotX, BasePivotY));
    private static Sprite RedSprite() => ButtonIcons.Load("abyss_hall_red", Ppu, FxMath.V2(RedPivotX, RedPivotY));
    private static Sprite VeilSprite(string art, float pivotX, float pivotY) => ButtonIcons.Load(art, Ppu, FxMath.V2(pivotX, pivotY));

    private static void Build(Transform root, List<Annex.Door> doors, int style)
    {
        _style = style;
        Veils.Clear();
        _lit = -1f;
        _hallRoot = root;
        _creepStage = -1;
        _riteSeen = -10f;
        bool empty = false;
        foreach (var d in doors) if (d.Room == EmptyRoom) { empty = true; break; }
        _roomN = empty ? 2 : 1;
        for (int i = 0; i < _roomN; i++) Walls(root, _venue.Rooms[i].x);
        HallArt(root);
        // 水面 (全景と同じ原点・全景のすぐ手前で人より奥)
        var centers = new Vector2[_roomN];
        for (int i = 0; i < _roomN; i++) centers[i] = FxMath.V2(Cx + _venue.Rooms[i].x, Cy);
        AnnexWaterArt.Build(root, $"abyss_hall_{StyleNames[_style]}", centers, FloorZ - 0.01f);
        AnnexFire.Build(root, FloorZ - 0.015f);
        var roomMat = RoomMaterial();
        for (int i = 0; i < _roomN; i++)
            for (int k = 0; k < 4; k++)
            {
                var m = Annex.Mouth(_venue, i, k);
                MouthDark(root, m, roomMat);
                Curtain(root, m, true);
            }
        var hud = Vanilla.Hud;
        _shadowQuad = hud && hud.ShadowQuad ? hud.ShadowQuad.gameObject : null;
        _shadowOn = !_shadowQuad || _shadowQuad.activeSelf;
        foreach (var d in doors)
        {
            Curtain(root, d, false);
            var sv = Veils[Veils.Count - 1];
            ShipDark(root, d, sv);
            Beyond(root, d, sv);
        }
    }

    // 口の外 (幕の向こう) の闇。幕の向こうは船の部屋へ地続きで、会場の中からは見えない所なので、全景に描いた口の外の床を
    // 線から外へ向かって闇へ落とす。外から流れ込む水も、この闇の中から幕の下をくぐって出てくる。
    // 床と水面より手前・人と幕の布より奥 (口の外には誰も立たない: 越えた tick に移る)。
    // 幕の向こうは視界の外で、影のカメラが船の層だけを写した絵で描かれる。全景と同じ層・同じ材質で描いて、その写しにも入れる
    private const float DarkIn = 0.15f, DarkOut = Stub + 0.6f, DarkSide = 0.3f;
    private static Sprite _mouthDark;

    private static Sprite MouthDarkSprite() => _mouthDark ? _mouthDark : _mouthDark = FxSprites.Rect(24, 64, (x, y) =>
    {
        // y = -0.5 が線の内側 DarkIn・+0.5 が外の奥。線では半ば暗く、外へ 0.5 で真っ暗
        float d = (y + 0.5f) * (DarkIn + DarkOut) - DarkIn;
        float a = d < 0f ? 0.45f * Ease(1f + d / DarkIn) : 0.45f + 0.55f * Ease(d / 0.5f);
        // 左右の端は壁の絵へなじませる
        float side = (0.5f - FxMath.Abs(x)) * (2f * MouthHalf + 2f * DarkSide) / DarkSide;
        return a * Ease(side);
    }, "MrpAnnexMouthDark");

    // 船の入り口の幕の向こう (儀式の部屋の中) の闇。外から見る人には、幕の向こうがすぐ会場の暗がりに見える
    // (部屋の中にいる人には出さない: そこは本物の部屋)。
    // 視界の外の水と火は影の板の手前に写しで描かれる (ShadowView・炎の写しは奥行きの順に最大 0.11 手前) ので、闇はその写しよりさらに手前に置く。
    // その代わり明るい所も覆えてしまうので、形は「見ている人の光の元から幕の影の線の両端を通る 2 本の線で挟んだ、線のすぐ後ろ」に限る。
    // そこは影の線そのものが遮る所なので、脇の壁が壊れて部屋に光が入っても必ず影の中にある
    private const float ShipDarkLen = 3.6f, ShipDarkRise = 0.3f, ShipDarkHold = 1.1f, ShipDarkNear = 14f;
    private static readonly float[] ShipDarkT = { 0f, ShipDarkRise, ShipDarkHold, ShipDarkLen }; // 線からの距離 (光の元からの向きに沿って)
    private static readonly float[] ShipDarkAlpha = { 0.6f, 1f, 1f, 0f };
    private static Material _darkMat;

    // 幕の線から、外から見る人の影の線の両端 (Curtain の影の線と同じ所)
    private static void ShadeEnds(in Annex.Door d, out float x1, out float y1, out float x2, out float y2)
    {
        float half = d.Half + 0.15f;
        switch (d.Dir)
        {
            case 0: x1 = d.X - half; x2 = d.X + half; y1 = y2 = d.Y + VeilHang; break;
            case 2: x1 = d.X - half; x2 = d.X + half; y1 = y2 = d.Y - 0.05f; break;
            case 1: x1 = x2 = d.X + SideShade; y1 = d.Y - half; y2 = d.Y + half; break;
            default: x1 = x2 = d.X - SideShade; y1 = d.Y - half; y2 = d.Y + half; break;
        }
    }

    private static void ShipDark(Transform root, in Annex.Door d, Veil v)
    {
        ShadeEnds(d, out v.E1x, out v.E1y, out v.E2x, out v.E2y);
        float z = ShadowView.Ready(out float sz) ? sz - 0.15f : -5.16f;
        var go = FxRoot.New("MrpAnnexShipDark", 0, root);
        v.DarkOx = (v.E1x + v.E2x) * 0.5f; v.DarkOy = (v.E1y + v.E2y) * 0.5f;
        go.transform.position = FxMath.V3(v.DarkOx, v.DarkOy, z);
        int n = ShipDarkT.Length * 2;
        v.DarkV = new Il2CppStructArray<Vector3>((long)n);
        v.DarkC = new Il2CppStructArray<Color32>((long)n);
        var idx = new Il2CppStructArray<int>((long)((ShipDarkT.Length - 1) * 6));
        int o = 0;
        for (int r = 0; r < ShipDarkT.Length - 1; r++)
        {
            int a = r * 2;
            idx[o++] = a; idx[o++] = a + 1; idx[o++] = a + 2;
            idx[o++] = a + 1; idx[o++] = a + 3; idx[o++] = a + 2;
        }
        v.DarkA = 0;
        PaintDark(v, 255);
        v.DarkMesh = new Mesh { name = "MrpAnnexShipDark" };
        v.DarkMesh.vertices = v.DarkV;
        v.DarkMesh.colors32 = v.DarkC;
        v.DarkMesh.triangles = idx;
        v.DarkMesh.bounds = new Bounds(Vector3.zero, FxMath.V3(2f * (ShipDarkLen + 4f), 2f * (ShipDarkLen + 4f), 1f));
        go.AddComponent<MeshFilter>().mesh = v.DarkMesh;
        if (!_darkMat)
        {
            var shader = Shader.Find("Sprites/Default");
            _darkMat = shader ? new Material(shader) : new Material(_spriteMat);
            _darkMat.hideFlags = HideFlags.HideAndDontSave;
        }
        go.AddComponent<MeshRenderer>().sharedMaterial = _darkMat;
        FxRoot.Track(v.DarkMesh, v.DarkV, v.DarkC);
        go.SetActive(false);
        v.Dark = go;
        v.DarkLx = float.NaN;
        v.OutNear = d.Dir is 0 or 1;
    }

    // 闇の濃さ (開く・閉じる途中は布と一緒に薄い)。変わった時だけ書く
    private static void PaintDark(Veil v, byte a)
    {
        if (a == v.DarkA) return;
        v.DarkA = a;
        for (int r = 0; r < ShipDarkT.Length; r++)
        {
            var c = new Color32(0, 0, 0, (byte)(ShipDarkAlpha[r] * a));
            v.DarkC[r * 2] = c; v.DarkC[r * 2 + 1] = c;
        }
        if (v.DarkMesh) v.DarkMesh.colors32 = v.DarkC;
    }

    // 光の元 (lx, ly) から影の線の両端を通る向きへ、線の後ろに並べる。光の元が動いた時だけ書く
    private static void ShapeDark(Veil v, float lx, float ly)
    {
        float mx = lx - v.DarkLx, my = ly - v.DarkLy;
        if (mx * mx + my * my < 1e-6f) return;
        v.DarkLx = lx; v.DarkLy = ly;
        for (int s = 0; s < 2; s++)
        {
            float ex = s == 0 ? v.E1x : v.E2x, ey = s == 0 ? v.E1y : v.E2y;
            float dx = ex - lx, dy = ey - ly, len = FxMath.Sqrt(dx * dx + dy * dy);
            if (len < 0.05f) { dx = 0f; dy = 0f; } else { dx /= len; dy /= len; }
            for (int r = 0; r < ShipDarkT.Length; r++)
            {
                float t = ShipDarkT[r];
                v.DarkV[r * 2 + s] = FxMath.V3(ex + dx * t - v.DarkOx, ey + dy * t - v.DarkOy, 0f);
            }
        }
        if (v.DarkMesh) v.DarkMesh.vertices = v.DarkV;
    }

    // 影の板 (幽霊になった時とズームを引いた時は本編・MRP が外す)。外れている間は闇も出さない (ただの黒い染みになる)
    private static GameObject _shadowQuad;
    private static bool _shadowOn = true;

    private static void ShowDark(Veil v)
    {
        if (!v.Dark) return;
        bool on = _shadowOn && v.Shade && v.NearOn == v.OutNear;
        if (on == v.DarkOn) return;
        v.DarkOn = on;
        v.DarkLx = float.NaN; // 出し直す時は今の光の元で並べ直す
        v.Dark.SetActive(on);
    }

    // 毎 tick (Frame): 出ている闇を光の元に合わせる (遠い入り口は画面の外なので並べない)
    private static void TickDark(float x, float y)
    {
        float lx = x, ly = y + LightLift;
        foreach (var v in Veils)
        {
            if (!v.DarkOn) continue;
            float dx = v.DarkOx - lx, dy = v.DarkOy - ly;
            if (dx * dx + dy * dy > ShipDarkNear * ShipDarkNear) continue;
            ShapeDark(v, lx, ly);
        }
    }

    private static void MouthDark(Transform root, in Annex.Door m, Material roomMat)
    {
        Annex.Into(m.Dir, out float ix, out float iy);
        float mid = (DarkOut - DarkIn) * 0.5f; // 線から外へ、板の真ん中まで
        var go = FxRoot.New("MrpAnnexMouthDark", ShipLayer, root);
        go.transform.position = FxMath.V3(m.X - ix * mid, m.Y - iy * mid, FloorZ - 0.5f);
        // 絵の +y を外 (入る向きの逆) へ向ける
        float deg = m.Dir switch { 0 => 180f, 1 => 90f, 3 => -90f, _ => 0f };
        go.transform.rotation = Quaternion.Euler(0f, 0f, deg);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = MouthDarkSprite();
        if (roomMat) sr.sharedMaterial = roomMat;
        sr.color = Color.black;
        var lossy = go.transform.lossyScale;
        var local = go.transform.localScale;
        float w = 2f * MouthHalf + 2f * DarkSide, len = DarkIn + DarkOut, spriteW = 24f / 64f;
        go.transform.localScale = FxMath.V3(local.x * w / spriteW / lossy.x, local.y * len / lossy.y, 1f);
    }

    // 壁: 部屋の外周を 1 本の線で囲む。口の外は浅い袋 (越えた tick に外へ移るので、奥までは歩けない)
    private static void Walls(Transform root, float dx)
    {
        float sl = SouthX - MouthHalf, sr = SouthX + MouthHalf, nl = NorthX - MouthHalf, nr = NorthX + MouthHalf;
        float yb = SideY - MouthHalf, yt = SideY + MouthHalf;
        var ring = new[]
        {
            L, B, sl, B, sl, B - Stub, sr, B - Stub, sr, B,
            R, B, R, yb, R + Stub, yb, R + Stub, yt, R, yt,
            R, T, nr, T, nr, T + Stub, nl, T + Stub, nl, T,
            L, T, L, yt, L - Stub, yt, L - Stub, yb, L, yb, L, B,
        };
        // 祭壇と、その前の棺
        var altar = new[]
        {
            AltarL, T, AltarL, AltarB, CoffinL, AltarB, CoffinL, CoffinB, CenserL, CoffinB, CenserL, CenserB,
            CenserR, CenserB, CenserR, CoffinB, CoffinR, CoffinB, CoffinR, AltarB, AltarR, AltarB, AltarR, T,
        };
        foreach (int layer in new[] { ShipLayer, ShadowLayer })
        {
            // 名前で壊す処理から守る (boundary)
            var go = FxRoot.New("MrpAnnexBoundary", layer, root);
            Edge(go, ring, dx);
            if (layer != ShipLayer) continue;
            Edge(go, altar, dx);
            foreach (var p in Props[_style])
            {
                float x = p.X, y = p.Y, w = p.W, h = p.H;
                float back = w > 0.5f ? h + 0.35f : h; // 低い台は、すぐ奥に立つと足が天板に乗って見えるので、奥へ広げる
                Edge(go, new[] { x - w, y - h, x + w, y - h, x + w, y + back, x - w, y + back, x - w, y - h }, dx);
            }
        }
    }

    private static void Edge(GameObject go, float[] xy, float dx)
    {
        var t = go.transform;
        var pts = new Vector2[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = t.InverseTransformPoint(FxMath.V3(Cx + dx + xy[i * 2], Cy + xy[i * 2 + 1], 0f));
        go.AddComponent<EdgeCollider2D>().points = pts;
    }

    // 幕: 向こうは見えない (影の層の線)・歩いて通れる。絵は布の網に貼り、人が通ると押されて揺れる
    private static void Curtain(Transform root, in Annex.Door d, bool inHall, List<Veil> into = null)
    {
        bool across = (d.Dir & 1) == 0; // 線が左右に伸びる入り口 (北か南へ歩いて越える)
        float half = d.Half + 0.15f;
        // 幕の絵は線の奥 (上) へ立ち上がって見えるので、影の線は見る側で変える:
        //   手前 (下・左) から見る人には絵の向こう側に、奥 (上・右) から見る人には絵の手前側に引く。どちらからも幕が見えて、その先は見えない。
        //   船の入り口では線の両端から見る人の側へ足を伸ばす: 幕の線が部屋の影の線より内側にあり、端の隙間から斜めに部屋の中が見えてしまう
        //   (会場の口は外に袋の壁があるので伸ばさない。伸ばすと部屋の中へ突き出て床に影が落ちる)
        var near = FxRoot.New("MrpAnnexVeil", ShadowLayer, root);
        var far = FxRoot.New("MrpAnnexVeil", ShadowLayer, root);
        if (across)
        {
            Line(near, d.X - half, d.Y, d.X - half, d.Y + VeilHang, d.X + half, d.Y + VeilHang, d.X + half, d.Y);
            float fy = d.Y - 0.05f;
            if (inHall) Line(far, d.X - half, fy, d.X + half, fy);
            else Line(far, d.X - half, fy + ShadeLeg, d.X - half, fy, d.X + half, fy, d.X + half, fy + ShadeLeg);
        }
        else
        {
            float nx = d.X + SideShade, fx = d.X - SideShade;
            if (inHall)
            {
                Line(near, nx, d.Y - half, nx, d.Y + half);
                Line(far, fx, d.Y - half, fx, d.Y + half);
            }
            else
            {
                Line(near, nx - ShadeLeg, d.Y - half, nx, d.Y - half, nx, d.Y + half, nx - ShadeLeg, d.Y + half);
                Line(far, fx + ShadeLeg, d.Y - half, fx, d.Y - half, fx, d.Y + half, fx + ShadeLeg, d.Y + half);
            }
        }
        near.SetActive(false);
        far.SetActive(false);
        var v = new Veil { Near = near, Far = far, Across = across, At = across ? (d.Dir == 0 ? d.Y : d.Y - LightLift) : d.X, NearOn = true, X = d.X, Y = d.Y, Half = d.Half };

        float need = d.Half * 2f + 0.1f;
        string art;
        float px, py;
        if (across)
        {
            int k = 0;
            while (k < FrontWidth.Length - 1 && FrontWidth[k] < need) k++;
            art = $"abyss_veil_f{k}"; px = FrontPivotX[k]; py = FrontPivotY[k];
        }
        else
        {
            int k = 0;
            while (k < SideLength.Length - 1 && SideLength[k] * 1.15f < need + 0.2f) k++;
            art = $"abyss_veil_s{k}"; px = SidePivotX[k]; py = SidePivotY[k];
        }
        Cloth(root, v, art, px, py, inHall, need);
        (into ?? Veils).Add(v);
    }

    // ---- 船の入り口に掛ける幕 (化物が勝った後の映像)。会場の幕とは別に持ち、人に押されて揺れることもない ----
    private static readonly List<Veil> ShipVeils = new();
    internal static int ShipVeilCount => ShipVeils.Count;

    // root の下に、入り口ごとの幕を上に巻き上がった (見えない) 形で作る。root を壊せば幕も消える
    internal static void BuildShipVeils(Transform root, List<Annex.Door> doors)
    {
        ShipVeils.Clear();
        foreach (var d in doors) Curtain(root, d, false, ShipVeils);
        foreach (var v in ShipVeils) { v.Melt = -1f; FormShip(v, 0f, 0f, 0f); }
    }

    internal static void ClearShipVeils() => ShipVeils.Clear();
    internal static Vector2 ShipVeilAt(int i) => FxMath.V2(ShipVeils[i].X, ShipVeils[i].Y);

    // form = 0 上に巻き上がった布 〜 1 裾が床に着いた布・1 を越えた分 = 着いてからの時間 (下ろす長さを 1 とする)。
    // x, y = 見ている人の足元 (影の線の向き)
    internal static void FormShipVeil(int i, float form, float x, float y)
    {
        if (i >= 0 && i < ShipVeils.Count) FormShip(ShipVeils[i], form, x, y);
    }

    private const float HemSwing = 0.07f, HemSettle = 0.9f; // 着いた後に裾が揺れる幅と、収まるまで (下ろす長さを 1 として)

    // 上の巻きから下ろす: 始めは重みで速く、裾が床へ近づくとゆっくり。着いた裾は少し振れて収まる
    private static void FormShip(Veil v, float form, float x, float y)
    {
        float k = FxMath.Clamp01(form);
        float shown = k <= 0f ? 0f : 1f - (1f - k) * (1f - k);
        byte alpha = (byte)(255f * FxMath.Clamp01(k * 8f));
        if (alpha != v.Alpha || v.Wet != 0) { v.Alpha = alpha; v.Wet = 0; Paint(v); if (v.Mesh) v.Mesh.colors32 = v.C; }
        float settle = FxMath.Clamp01((form - 1f) / HemSettle);
        bool swinging = form > 1f && settle < 1f;
        if (shown != v.Shown || v.Melt != 0f || swinging || v.Dirty)
        {
            v.Melt = 0f;
            v.Shown = shown;
            float fade = (1f - settle) * (1f - settle);
            float sw = swinging ? HemSwing * fade * FxMath.Sin((form - 1f) * 11f) : 0f;
            for (int i = 0; i < v.Along; i++) v.Hem[i] = v.Off[i] = sw * (0.75f + 0.25f * FxMath.Sin(i * 0.9f + v.X));
            v.Dirty = swinging;
            Shape(v);
            if (v.Mesh) v.Mesh.vertices = v.V;
        }
        bool nearSide = (v.Across ? y : x) < v.At;
        // 向きが替わったら、今の影の線を付け直す
        if (nearSide != v.NearOn) { v.NearOn = nearSide; bool on = v.Shade; v.Shade = !on; SetShade(v, on); }
        SetShade(v, shown > 0.6f);
    }

    // ---- 船を葬儀場が侵す時に借りる物 (HallSeep) ----
    internal static Material ShipRoomMaterial() => ShipStatus.Instance ? RoomMaterial() : null;
    internal const float BodyLiftOf = BodyLift;

    // 和室の行灯 (lantern) と供花の立ち姿 (足元が原点)
    internal static Sprite StandSprite(bool lantern)
    {
        var cut = PropSprites(0, false);
        int i = lantern ? 5 : 0;
        return cut != null && i < cut.Length ? cut[i] : null;
    }

    private const float SideShade = 0.2f;  // 横から見る幕の影の線を、絵の向こう側へずらす幅
    private const float ShadeLeg = 0.7f;   // 影の線の両端から見る人の側へ伸ばす足 (入り口の脇の壁の影の線まで届く長さ)
    private const float LightLift = 0.237f; // 光の元は足元よりこれだけ上

    private sealed class Veil
    {
        internal GameObject Near, Far;
        internal bool Across, NearOn, Shade;
        internal float At, X, Y, Half;
        // 布の網: Along = 入り口の線に沿う点の数・Other = もう一方 (正面の幕なら高さ・横の幕なら厚み)
        internal Mesh Mesh;
        internal Il2CppStructArray<Vector3> V;
        internal Il2CppStructArray<Color32> C;
        internal int Along, Other;
        internal float Left, Bottom, W, H, Z;
        internal float[] Off, Vel, Lift, LiftVel, Tgt, LiftTgt; // 線に沿う点ごとの布の胴のずれと持ち上がり
        internal float[] Hem, HemVel, HemLift, HemLiftVel;      // 裾 (胴に遅れてついていき、振り返す)
        internal float[] Fold;                                  // 列ごとの明るさ (寄った所・向こうへ煽られた所は暗い・1 = 平ら)
        internal bool Folded, Painted; // Painted = この tick に塗り直した (光の引きで二度塗らない)
        internal float SwayT = -1f;                             // 近くの幕の止まっている時の小さな揺れの時刻 (負 = 揺らさない・形にだけ足す)
        // 届く途中の爆風 (爆心から布の点まで、距離に応じて遅れて着く)
        internal readonly float[] GustX = new float[MaxGusts], GustY = new float[MaxGusts], GustK = new float[MaxGusts], GustT = new float[MaxGusts];
        internal readonly ushort[] GustSeed = new ushort[MaxGusts];
        internal readonly float[] GustR = new float[MaxGusts];
        internal readonly bool[] GustBlast = new bool[MaxGusts];
        internal int GustN;
        internal float BlowAt = -10f;
        internal float Glow, GlowAlong, GlowWide; // 近くの火の玉に照らされた明るさ (線に沿う中心と幅)
        internal float Dir, DirUntil;    // 押している人の進む向き (+1 / -1・0 = 誰も触れていない) と、それを保つ時刻
        internal float GhostAt = -10f, GhostAlong; // 越えた知らせだけが届いた人の分 (位置が届く前に消える) を、歩く速さで通す
        internal float Shown = 1f, Drop;  // 降りている割合・外れて落ちた割合
        internal float Melt;              // 溶けた割合 (0 = 布・1 = 床の溜まりになって引いた)
        internal byte Wet;                // 塗った濡れの段 (変わった時だけ色を書き直す)
        internal byte Tint = 255, Alpha = 255;
        internal bool Live, Dirty, InHall;
        internal float[] Burn;            // 線に沿う点ごとの焦げ (0〜1・残る)
        internal float Soak, SoakShown;   // 裾から水を吸い上げた高さ (単位) と、色に書いた高さ
        // 船の入り口の幕の向こうの闇 (外から見る人にだけ出す)。OutNear = 外が線の手前 (下・左) の側か
        internal GameObject Dark;
        internal Mesh DarkMesh;
        internal Il2CppStructArray<Vector3> DarkV;
        internal Il2CppStructArray<Color32> DarkC;
        internal float E1x, E1y, E2x, E2y, DarkOx, DarkOy, DarkLx, DarkLy;
        internal bool OutNear, DarkOn;
        internal byte DarkA = 255;
        internal int Idle;
        // 船の入り口の幕の裾の下から見える物 (FuneralHall.Gap.cs): 向こうの床の板・赤い逆光の板・水・漏れる光
        internal SpriteRenderer Plate, PlateRed, PlateWet, Leak;
        internal byte Room;
        internal float BeyondA = 1f, LeakOut, LeakZ, LeakK, WetK; // LeakK・WetK = 灯りを掛ける前の濃さ
        internal bool LeakOn, WetOn;
        internal Transform LeakT;
        internal Vector3 LeakScale, LeakLossy;
    }

    private static readonly List<Veil> Veils = new();
    private static readonly Dictionary<string, Material> ClothMats = new();
    private static Material _spriteMat;

    private const float ClothStep = 0.11f;   // 布の点の間隔
    private const int MaxPoints = 64;        // 線に沿う点の上限 (これより広い布は間隔を広げる)
    private static int Points(float length) => FxMath.Clamp((int)(length / ClothStep) + 1, 3, MaxPoints);
    private const int ClothRows = 11;
    private const float PushReach = 0.5f;    // 幕の線からこの距離で体が布に触れる
    private const float PartWide = 0.5f, PartBy = 0.24f; // 体の左右へ布が分かれる幅と量
    private const float LiftWide = 0.6f, LiftBy = 0.3f;  // 体に乗って裾が上がる幅と量
    private const float BulgeTall = 0.8f, BulgeBy = 0.26f; // 横の幕が進む向きへ膨らむ長さと量
    // 布の動き: 体に押されている所は Spring で体についていき、離れると重さで垂れ下がりへ戻る (Hang・約 1 秒の振れ)。
    // 隣の点と張り (Couple) でつながり、揺れが布を伝わる。裾は胴に遅れてついていき、少し振り返す (HemK・HemD)。
    // 持ち上がった裾は重さで落ち (Fall + LiftHang × 高さ)、床で小さく弾んで止まる (Flop)。速い動きほど空気に止められる (Drag2)
    private const float Spring = 110f, Hang = 34f, Couple = 650f, CoupleDamp = 13f, Drag2 = 2.2f;
    private const float HemK = 150f, HemD = 7f;
    private const float Fall = 2.0f, LiftHang = 10f, Flop = 0.15f;
    private const float GhostSeconds = 0.45f;
    private const int MaxGusts = 4;
    private static readonly float[] AccA = new float[MaxPoints], AccB = new float[MaxPoints];
    private const float SwayBy = 0.012f, SwayNear = 7f;

    private static Material ClothMaterial(string art, Sprite sprite)
    {
        if (ClothMats.TryGetValue(art, out var m) && m) return m;
        var shader = Shader.Find("Sprites/Default");
        m = shader ? new Material(shader) : new Material(_spriteMat);
        m.hideFlags = HideFlags.HideAndDontSave;
        m.mainTexture = sprite.texture;
        ClothMats[art] = m;
        return m;
    }

    private static void Cloth(Transform root, Veil v, string art, float pivotX, float pivotY, bool inHall, float need)
    {
        var sprite = VeilSprite(art, pivotX, pivotY);
        var tex = sprite.texture;
        v.W = tex.width / Ppu; v.H = tex.height / Ppu;
        // 広い口の幕は大きさの刻みが粗いので、口の幅まで縮めて脇の壁に被せない
        if (v.Across && need > FrontWidth[NarrowFronts - 1] && need < v.W) v.W = need;
        v.Left = -pivotX * v.W; v.Bottom = -pivotY * v.H;
        v.Z = (v.Y + BodyLift) / 1000f;
        if (v.Across) { v.Along = Points(v.W); v.Other = ClothRows; }
        else { v.Along = Points(v.H); v.Other = 3; }
        int n = v.Along * v.Other;
        v.Off = new float[v.Along]; v.Vel = new float[v.Along]; v.Lift = new float[v.Along];
        v.LiftVel = new float[v.Along]; v.Tgt = new float[v.Along]; v.LiftTgt = new float[v.Along];
        v.Hem = new float[v.Along]; v.HemVel = new float[v.Along]; v.HemLift = new float[v.Along]; v.HemLiftVel = new float[v.Along];
        v.Fold = new float[v.Along];
        for (int i = 0; i < v.Along; i++) v.Fold[i] = 1f;
        if (inHall) v.Tint = (byte)(VeilTint * 255f);
        v.InHall = inHall;
        v.Burn = new float[v.Along];

        v.V = new Il2CppStructArray<Vector3>((long)n);
        v.C = new Il2CppStructArray<Color32>((long)n);
        var uv = new Il2CppStructArray<Vector2>((long)n);
        // 点の並び: 正面の幕は 横 (Along) × 縦 (Other)・横の幕は 縦 (Along) × 横 (Other)
        int cols = v.Across ? v.Along : v.Other, rows = v.Across ? v.Other : v.Along;
        for (int j = 0; j < rows; j++)
            for (int i = 0; i < cols; i++)
                uv[j * cols + i] = FxMath.V2(i / (float)(cols - 1), j / (float)(rows - 1));
        var idx = new Il2CppStructArray<int>((long)((cols - 1) * (rows - 1) * 6));
        int o = 0;
        for (int j = 0; j < rows - 1; j++)
            for (int i = 0; i < cols - 1; i++)
            {
                int a = j * cols + i, b = a + 1, c = a + cols, e = c + 1;
                idx[o++] = a; idx[o++] = c; idx[o++] = b;
                idx[o++] = b; idx[o++] = c; idx[o++] = e;
            }
        var go = FxRoot.New("MrpAnnexVeilArt", 0, root);
        go.transform.position = FxMath.V3(v.X, v.Y, v.Z);
        v.Mesh = new Mesh { name = "MrpAnnexVeil" };
        Shape(v);
        Paint(v);
        v.Mesh.vertices = v.V;
        v.Mesh.uv = uv;
        v.Mesh.colors32 = v.C;
        v.Mesh.triangles = idx;
        v.Mesh.bounds = new Bounds(FxMath.V3(v.Left + v.W * 0.5f, v.Bottom + v.H * 0.5f, 0f), FxMath.V3(v.W + 2f, v.H + 2f, 1f));
        go.AddComponent<MeshFilter>().mesh = v.Mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = ClothMaterial(art, sprite);
        FxRoot.Track(v.Mesh, v.V, v.C);
    }

    // 布の点を今の揺れ・降り具合・溶け具合で置く
    private static void Shape(Veil v)
    {
        float top = v.Bottom + v.H;
        float fall = 1f - v.Drop * v.Drop;
        float mid = v.Left + v.W * 0.5f;
        if (v.Across)
        {
            int cols = v.Along, rows = v.Other;
            float dx = v.W / (cols - 1), dy = v.H / (rows - 1);
            for (int i = 0; i < cols; i++) MeltCol[i] = VeilMelt(v, i);
            Folds(v, dx);
            for (int j = 0; j < rows; j++)
            {
                float h = j / (float)(rows - 1), loose = (1f - h) * FxMath.Sqrt(1f - h);
                float w = (1f - h) * (1f - h); // 下ほど裾の遅れに寄る
                float y0 = v.Bottom + j * dy;
                y0 = top - (top - y0) * v.Shown;
                y0 = v.Bottom + (y0 - v.Bottom) * fall;
                for (int i = 0; i < cols; i++)
                {
                    // 溶けた布は列ごとに遅れて垂れ落ち、床で左右へ広がって溜まる (上ほど長く落ちる)
                    float f = MeltCol[i];
                    float y = v.Bottom + (y0 - v.Bottom) * (1f - 0.97f * f);
                    float x = v.Left + i * dx;
                    x += (x - mid) * f * (0.18f + 0.3f * h) + (f > 0f ? MeltJit(v, i) * f * 0.06f : 0f);
                    float off = v.Off[i] + (v.Hem[i] - v.Off[i]) * w, lift = v.Lift[i] + (v.HemLift[i] - v.Lift[i]) * w;
                    if (v.SwayT >= 0f) off += SwayBy * FxMath.Sin(v.SwayT * 1.3f + i * 0.45f + v.X);
                    v.V[j * cols + i] = FxMath.V3(x + off * loose, y + lift * loose - f * 0.04f, 0f);
                }
            }
        }
        else
        {
            int cols = v.Other, rows = v.Along;
            float dx = v.W / (cols - 1), dy = v.H / (rows - 1);
            for (int j = 0; j < rows; j++)
            {
                float f = VeilMelt(v, j);
                float y = v.Bottom + j * dy;
                y = top - (top - y) * v.Shown;
                y = v.Bottom + (y - v.Bottom) * fall;
                y = v.Bottom + (y - v.Bottom) * (1f - 0.9f * f);
                float h = j / (float)(rows - 1), w = (1f - h) * (1f - h);
                float off = v.Off[j] + (v.Hem[j] - v.Off[j]) * w;
                for (int i = 0; i < cols; i++)
                    v.V[j * cols + i] = FxMath.V3(v.Left + i * dx + off + (i - (cols - 1) * 0.5f) * f * 0.12f, y - f * 0.04f, 0f);
            }
        }
    }

    private static readonly float[] MeltCol = new float[MaxPoints];

    // 列 i の溶けた割合 (布全体の溶け具合 Melt を、列ごとの遅れと速さで散らす。速い列が筋になって先に垂れる)
    private static float VeilMelt(Veil v, int i)
    {
        if (v.Melt <= 0f) return 0f;
        float delay = 0.3f * Hash(i, v.X + v.Y), speed = 0.7f + 0.7f * Hash(i + 31, v.X - v.Y);
        float k = FxMath.Clamp01((v.Melt - delay) * speed / 0.6f);
        float e = k * k * (3f - 2f * k);
        return e * FxMath.Sqrt(e);
    }

    private static float MeltJit(Veil v, int i) => Hash(i + 57, v.Y) * 2f - 1f;

    private static float Hash(int i, float s)
    {
        float x = FxMath.Sin(i * 12.9898f + s * 78.233f) * 43758.5453f;
        return x - (float)System.Math.Floor(x);
    }

    private static void Paint(Veil v)
    {
        // 溶けた布は濡れて色が沈む
        float wet = 1f - 0.3f * (v.Wet / 8f);
        byte t = (byte)(v.Tint * wet), g = (byte)(v.Tint * 0.86f * wet);
        var c = FxMath.Rgba32(t, g, g, v.Alpha);
        if (v.Tint == 255) { byte w = (byte)(255f * wet); c = FxMath.Rgba32(w, w, w, v.Alpha); }
        v.SoakShown = v.Soak;
        if (!Marked(v))
        {
            for (int i = 0; i < v.C.Length; i++) v.C[i] = c;
            return;
        }
        PaintMarks(v, c);
    }

    private static void Line(GameObject go, params float[] xy)
    {
        var t = go.transform;
        var pts = new Vector2[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = t.InverseTransformPoint(FxMath.V3(xy[i * 2], xy[i * 2 + 1], 0f));
        go.AddComponent<EdgeCollider2D>().points = pts;
    }

    // 自分が幕のどちら側にいるかで、影の線を切り替える
    private static void View(float x, float y)
    {
        bool shadow = !_shadowQuad || _shadowQuad.activeSelf;
        if (shadow != _shadowOn)
        {
            _shadowOn = shadow;
            foreach (var v in Veils) ShowDark(v);
        }
        foreach (var v in Veils)
        {
            bool nearSide = (v.Across ? y : x) < v.At;
            if (nearSide == v.NearOn) continue;
            v.NearOn = nearSide;
            ShowDark(v);
            if (!v.Shade) continue;
            if (v.Near) v.Near.SetActive(nearSide);
            if (v.Far) v.Far.SetActive(!nearSide);
        }
    }

    private static void SetShade(Veil v, bool on)
    {
        if (v.Shade == on) return;
        v.Shade = on;
        if (v.Near) v.Near.SetActive(on && v.NearOn);
        if (v.Far) v.Far.SetActive(on && !v.NearOn);
        ShowDark(v);
    }

    // ---- 開く・閉じる ----

    // 開く: 床の溜まりから会場と幕が立ち上がって固まる (濡れた照りが消えて乾く)・灯りが闇からともる。
    // 閉じる: 会場と幕が溶けて崩れ、溜まりになる。溶けきって灯りが落ちてから中の人が戻る
    private const float OpenSeconds = 2.0f, CloseSeconds = 2.35f, CloseReturn = 1.9f;
    private const float FormFrom = 0.1f, FormTo = 1.85f;        // 開く: 液から固まる区間
    private const float MeltTo = 1.75f;                         // 閉じる: 溶けきるまで
    private const float LitOff = 1.45f;                         // 閉じる: 灯りが落ち始める
    private const float VeilFrom = 0.15f, VeilTo = 2.3f;        // 閉じる: 幕が溶ける区間

    private static bool _closeHeard;

    private static void Reveal(float t, bool closing)
    {
        // 閉じ始め: 外から見ている人には、入り口の幕が外れて落ちる音 (中の人は画面が溶ける時に溶ける音を聞く)
        if (!closing) _closeHeard = false;
        else if (!_closeHeard)
        {
            _closeHeard = true;
            if (!Annex.LocalInside && PlayerControl.LocalPlayer)
            {
                Vector2 me = PlayerControl.LocalPlayer.GetTruePosition();
                foreach (var v in Veils)
                {
                    if (v.InHall) continue;
                    float dx = v.X - me.x, dy = v.Y - me.y;
                    if (dx * dx + dy * dy < 9f * 9f) { Hearing.At("hall_veil_drop", v.X, v.Y, 9f, 0.6f); break; }
                }
            }
        }
        float melt, veil, lit;
        if (!closing)
        {
            float e = t * OpenSeconds;
            melt = 1f - Ease((e - FormFrom) / (FormTo - FormFrom)); veil = melt; lit = FxMath.Clamp01(e / 0.5f);
        }
        else
        {
            float e = (1f - t) * CloseSeconds;
            melt = FxMath.Clamp01(e / MeltTo); veil = FxMath.Clamp01((e - VeilFrom) / (VeilTo - VeilFrom));
            lit = 1f - FxMath.Clamp01((e - LitOff) / (CloseReturn - LitOff - 0.05f));
        }
        SetMelt(melt);
        AnnexWaterArt.SetAlpha(1f - melt);
        foreach (var v in Veils)
        {
            // 溶けきる前に溜まりが床へ引いていく
            byte alpha = (byte)(255f * (1f - FxMath.Clamp01((veil - 0.82f) / 0.18f)));
            byte wet = (byte)(8f * FxMath.Clamp01(veil * 3f));
            if (alpha != v.Alpha || wet != v.Wet) { v.Alpha = alpha; v.Wet = wet; Paint(v); if (v.Mesh) v.Mesh.colors32 = v.C; }
            if (veil != v.Melt || v.Shown != 1f || v.Drop != 0f) { v.Melt = veil; v.Shown = 1f; v.Drop = 0f; v.Dirty = true; }
            SetShade(v, veil < 0.4f);
            // 幕の向こうの闇は、布が固まるにつれて濃くなる (溶ける時は薄れる)
            if (v.DarkMesh) PaintDark(v, (byte)(255f * (1f - FxMath.Clamp01(veil / 0.4f))));
            FadeBeyond(v, veil);
        }
        SetLit(lit);
    }

    // ---- 会場が液から固まる・溶けて崩れる ----
    // 全景を Blender で溶かして描いた 20 コマ (高い所から柔らかくなって垂れ落ち、床で広がって溜まる・流れている所は濡れて照る)。
    // 全景の描画物の絵を差し替えるので、影の板が落ちる材質 (部屋の絵の材質) のまま流れる。開く時は逆に流す (液が立ち上がって固まる)
    private const int MeltFrames = 20, MeltCols = 5, MeltRows = 4;
    private static readonly Sprite[][] Melts = new Sprite[Styles][];
    // 会場ごとの絵 (0 = 儀式の会場・1 = 誰もいない会場)
    private static int _roomN = 1;
    private static readonly SpriteRenderer[] BaseA = new SpriteRenderer[2], BaseB = new SpriteRenderer[2], Glow = new SpriteRenderer[2], Shroud = new SpriteRenderer[2];
    private static Sprite _baseSprite;
    private static float _meltShown = -1f, _glowMul = 1f;
    private static readonly List<SpriteRenderer> Portraits = new();

    private static Sprite[] MeltSprites(int style)
    {
        if (Melts[style] != null) return Melts[style];
        var sheet = ButtonIcons.Load($"abyss_hall_{StyleNames[style]}_melt", Ppu / 2f, new Vector2(0.5f, 0.5f));
        if (!sheet) return null;
        var tex = sheet.texture;
        int w = tex.width / MeltCols, h = tex.height / MeltRows;
        var list = new Sprite[MeltFrames];
        for (int i = 0; i < MeltFrames; i++)
        {
            int cx = i % MeltCols, cy = MeltRows - 1 - i / MeltCols;
            list[i] = Sprite.Create(tex, new Rect(cx * w, cy * h, w, h), new Vector2(BasePivotX, BasePivotY), Ppu / 2f, 0, SpriteMeshType.FullRect);
            list[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return Melts[style] = list;
    }

    // melt = 0 固まった会場 〜 1 溶けきった溜まり
    private static void SetMelt(float melt)
    {
        if (melt == _meltShown || !BaseA[0]) return;
        _meltShown = melt;
        var fr = MeltSprites(_style);
        // 行灯の光は灯りが溶けて沈むのに合わせて消える
        _glowMul = 1f - FxMath.Clamp01((melt - 0.45f) / 0.5f);
        for (int i = 0; i < _roomN; i++)
        {
            SpriteRenderer a = BaseA[i], b = BaseB[i];
            if (!a || !b) continue;
            if (melt <= 0.001f || fr == null)
            {
                if (a.sprite != _baseSprite) a.sprite = _baseSprite;
                if (b.enabled) b.enabled = false;
            }
            else
            {
                // 隣のコマを重ねて濃くする (12 コマ/秒前後の連番を滑らかに)
                float f = melt * (MeltFrames - 1);
                int k = FxMath.Min((int)f, MeltFrames - 2);
                a.sprite = fr[k];
                b.sprite = fr[k + 1];
                b.color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01(f - k));
                if (!b.enabled) b.enabled = true;
            }
        }
        Light();
        // 細かい飾り (祭壇の彼岸花の重ね・棺のまわりの根・遺影・煙) は、溶けた絵が描いているので溶け始めに引く
        bool deco = melt < 0.12f;
        // 根の飾りは次の SetBloom で付け直させる (固まりきった後に出す)
        if (deco) _bloomStep = -1;
        // 祭壇の彼岸花は祭壇が崩れるのに合わせて薄れる (溶けた絵には描いていない)
        _redMul = FxMath.Clamp01(1f - melt / 0.35f);
        if (_red) _red.color = FxMath.Rgba(1f, 1f, 1f, _redA * _redMul);
        if (_creepA && !deco) _creepA.enabled = false;
        if (_creepB && !deco) _creepB.enabled = false;
        foreach (var p in Portraits) if (p && p.enabled != deco) p.enabled = deco;
        AnnexFire.Hide(!deco);
        foreach (var (p, _, _) in Standing) if (p && p.enabled != deco) p.enabled = deco;
    }

    private static float Ease(float t)
    {
        t = FxMath.Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    // ---- 灯り ----
    // 始めの灯りの全景の上に、赤い逆光の全景を重ねる (儀式の半分で灯りが落ちてから)。人は、部屋の灯りの色へ少し染める。
    // 始めの灯りは揺らぐ (和室 = 蝋燭の火・斎場 = 切れかけの蛍光灯)。誰もいない会場は赤くならない
    private static readonly SpriteRenderer[] Tint = new SpriteRenderer[2];
    private static readonly List<(SpriteRenderer sr, int room, bool red)> Standing = new(); // red = 赤い逆光の側の絵
    private static SpriteRenderer _rage;       // 赤い逆光の全景 (儀式の会場だけ)
    private static float _redness, _lamp = 1f; // 赤さ (0〜1)・始めの灯りの明るさ
    private const float OutAt = 0.5f, OutSeconds = 0.8f; // 灯りが落ちる儀式の進みと、赤い灯りが点くまでの秒
    private static float _outFrom = -10f;      // 灯りが落ちた時刻
    private static bool _outDone;
    private static bool _blackout;             // 灯りが落ちている間
    private static (float red, float lamp, float melt, float drain, bool black) _lit3;
    private static float _drain; // 儀式が成った後、灯りと花の赤が木へ吸われた分 (0〜1)

    // 人と物に重ねている、儀式の会場の灯りの色
    internal static Color Wash => Tint[RiteRoom] ? Tint[RiteRoom].color : default;

    // 会場の灯りを沈め、祭壇の彼岸花の赤を抜く。1 でも祭壇の奥の赤い逆光は少し残す (木の形が見えるように)
    internal static void SetDrain(float t)
    {
        t = FxMath.Clamp01(t);
        if (FxMath.Abs(t - _drain) < 0.004f && t != 0f && t != 1f || t == _drain) return;
        _drain = t;
        // 花と遺影は影の板より手前に出してある。木はその上まで伸びるので、木の後ろへ下げる (この間は会場の全体が見えていて、影に隠れない)
        if (t > 0f && _red && _red.sortingOrder != 0)
        {
            _red.sortingOrder = 0;
            foreach (var p in Portraits) if (p) p.sortingOrder = 0;
        }
        if (_red) _red.color = FxMath.Rgba(1f - 0.6f * t, 1f - 0.6f * t, 1f - 0.6f * t, _redA * _redMul * (1f - 0.75f * t));
        Light();
    }

    // 赤さ: 灯りが落ちるまでは奥がわずかに赤いだけ。点いた時は一気に、その後は終わりへ向けて濃くなる
    private static float RednessAt(float p) => p < OutAt ? 0.1f * Ease(p / OutAt) : 0.72f + 0.28f * Ease((p - OutAt) / 0.4f);
    // 一度点いた赤い灯りは、爆発で進みが戻っても消えない (戻るのは花の赤だけ)
    private static float RedFor(float p) => _outDone && p < OutAt ? RednessAt(OutAt) : RednessAt(p);

    // 儀式の進みが爆発で戻った (全員の端末で)。戻る見た目は SetBloom が進みから出す
    internal static float SetbackAt = -10f, SetbackSec;
    internal static void Setback(float sec)
    {
        SetbackAt = Time.time;
        SetbackSec = sec;
    }
    private const float RedR = 0.95f, RedG = 0.2f, RedB = 0.16f; // 溶けた絵を、赤い逆光の絵に合わせる色

    private static void Light()
    {
        var now = (_redness, _lamp, _meltShown, _drain, _blackout);
        if (now == _lit3) return;
        _lit3 = now;
        // 溶け始めたら赤い全景を引き、溶ける絵の側を赤く染めて引き継ぐ
        float keep = 1f - FxMath.Clamp01(_meltShown / 0.12f);
        float dim = 1f - 0.3f * _drain;
        if (_rage) _rage.color = FxMath.Rgba(dim, dim, dim, _redness * keep);
        for (int i = 0; i < _roomN; i++)
        {
            bool black = _blackout && i == RiteRoom;
            float spent = i == RiteRoom ? _drain : 0f;
            float red = i == RiteRoom ? _redness : 0f, lamp = black ? 0.04f : _lamp + (1f - _lamp) * red;
            float soak = red * (1f - keep);
            if (BaseA[i]) BaseA[i].color = Soaked(soak, lamp, 1f);
            // 水面は灯りを映すだけ: 始めの灯りは暗い琥珀、赤い逆光は赤く映る (暗闇では沈む)
            AnnexWaterArt.SetTint(i, FxMath.Rgba(0.62f * lamp + 0.55f * red, 0.52f * lamp + 0.1f * red, 0.5f * lamp + 0.09f * red, 1f));
            if (BaseB[i]) BaseB[i].color = Soaked(soak, lamp, BaseB[i].color.a);
            if (Glow[i]) Glow[i].color = FxMath.Rgba(1f, 1f, 1f, 0.93f * _glowMul * lamp * GlowOf(i) * (1f - 0.7f * spent));
            if (Tint[i])
            {
                bool wa = _style == 0;
                float r = wa ? 0.05f : 0.02f, g = wa ? 0.015f : 0.045f, b = wa ? 0f : 0.03f, a = wa ? 0.16f : 0.14f;
                if (black) { Tint[i].color = FxMath.Rgba(0f, 0f, 0f, 0.72f); continue; }
                Tint[i].color = FxMath.Rgba(r + (0.45f - r) * red, g * (1f - red), b * (1f - red), (a + (0.2f - a) * red) * (1f - FxMath.Clamp01(_meltShown)));
            }
        }
        foreach (var (p, room, red) in Standing)
            if (p) p.color = red ? FxMath.Rgba(dim, dim, dim, _redness) : Soaked(0f, room != RiteRoom ? _lamp : _blackout ? 0.04f : _lamp + (1f - _lamp) * _redness, 1f);
        BeyondLightAll();
    }

    private static Color Soaked(float red, float lamp, float a) =>
        FxMath.Rgba(lamp * (1f + (RedR - 1f) * red), lamp * (1f + (RedG - 1f) * red), lamp * (1f + (RedB - 1f) * red), a);

    private static readonly Sprite[][] PropCut = new Sprite[Styles * 2][];

    private static Sprite[] PropSprites(int style, bool red)
    {
        int key = style * 2 + (red ? 1 : 0);
        if (PropCut[key] != null) return PropCut[key];
        var tex = Art(style, red ? "props_b" : "props_a").texture;
        float cx = tex.width * BasePivotX, cy = tex.height * BasePivotY;
        var list = new Sprite[Props[style].Length];
        for (int i = 0; i < list.Length; i++)
        {
            var p = Props[style][i];
            var rect = new Rect(cx + (p.X - p.ArtW) * Ppu, cy + (p.Y - p.Down) * Ppu, p.ArtW * 2f * Ppu, (p.Down + p.Up) * Ppu);
            list[i] = Sprite.Create(tex, rect, new Vector2(0.5f, p.Down / (p.Down + p.Up)), Ppu, 0, SpriteMeshType.FullRect);
            list[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return PropCut[key] = list;
    }

    // 立っている物: 全景と同じ所を切り出し、足元の高さで人と前後させる
    private static void Furniture(Transform root, int room, Material roomMat)
    {
        for (int side = 0; side < (room == RiteRoom ? 2 : 1); side++)
        {
            var cut = PropSprites(_style, side == 1);
            for (int i = 0; i < cut.Length; i++)
            {
                var p = Props[_style][i];
                var go = FxRoot.New("MrpAnnexHallProp", ShipLayer, root);
                go.transform.position = FxMath.V3(Cx + _venue.Rooms[room].x + p.X, Cy + p.Y, (Cy + p.Y + BodyLift) / 1000f - side * 0.00002f);
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = cut[i];
                if (roomMat) sr.sharedMaterial = roomMat;
                sr.enabled = false;
                Standing.Add((sr, room, side == 1));
            }
        }
    }

    private static float GlowOf(int room) => room == RiteRoom ? 1f : EmptyGlow;

    private static float _lit = -1f;

    private static void SetLit(float lit)
    {
        if (lit == _lit) return;
        _lit = lit;
        bool on = lit < 0.999f;
        for (int i = 0; i < _roomN; i++)
        {
            var s = Shroud[i];
            if (!s) continue;
            if (s.enabled != on) s.enabled = on;
            if (on) s.color = FxMath.Rgba(0f, 0f, 0f, 1f - lit);
        }
    }

    // ---- 布の揺れ ----

    private static int _othersTick;
    private static readonly float[] OtherX = new float[32], OtherY = new float[32];
    private static int _otherN;

    // 毎 tick: 幕に触れている人で布を押し、ばねで戻す
    private static void Frame(float x, float y)
    {
        float now = Time.time, dt = Time.fixedDeltaTime;
        // 自分の近くに幕が無く、揺れている幕も無ければ、他の人の足元は読まない
        bool any = false;
        foreach (var v in Veils)
        {
            float ax = x - v.X, ay = y - v.Y;
            if (v.Live || v.Dirty || v.GustN > 0 || ax * ax + ay * ay < SwayNear * SwayNear) { any = true; break; }
        }
        if (!any) _otherN = 0;
        // 他の人の足元は 2 tick に 1 回だけ読む
        else if ((++_othersTick & 1) == 0)
        {
            _otherN = 0;
            var lp = PlayerControl.LocalPlayer;
            var all = PlayerControl.AllPlayerControls;
            for (int i = 0; i < all.Count && _otherN < OtherX.Length; i++)
            {
                var p = all[i];
                if (!p || p == lp || p.Data == null || p.Data.IsDead || p.inVent) continue;
                Vector2 f = p.GetTruePosition();
                OtherX[_otherN] = f.x; OtherY[_otherN] = f.y; _otherN++;
            }
        }
        foreach (var v in Veils)
        {
            float ddx = x - v.X, ddy = y - v.Y;
            bool nearMe = ddx * ddx + ddy * ddy < SwayNear * SwayNear;
            if (!nearMe && !v.Live && !v.Dirty && v.GustN == 0) continue;
            bool pushed = false;
            for (int i = 0; i < v.Along; i++) { v.Tgt[i] = 0f; v.LiftTgt[i] = 0f; }
            if (v.Shown >= 1f && v.Drop <= 0f)
            {
                pushed |= Push(v, x, y);
                for (int i = 0; i < _otherN; i++) pushed |= Push(v, OtherX[i], OtherY[i]);
                float g = now - v.GhostAt;
                if (g >= 0f && g < GhostSeconds)
                {
                    float s = -PushReach + g / GhostSeconds * PushReach * 2f;
                    Press(v, v.GhostAlong, s);
                    pushed = true;
                }
            }
            if (!pushed && now > v.DirUntil) v.Dir = 0f;
            bool blown = v.GustN > 0 && Blow(v, now, dt);
            float energy = Step(v, dt);
            bool live = pushed || blown || energy > 0.002f * v.Along;
            if (!live && v.Live) Rest(v);
            // 近くの幕は、触れていなくても裾が少しだけ揺れている (3 tick に 1 回だけ書く)
            bool sway = nearMe && !live && v.Across && ++v.Idle >= 3;
            if (sway) { v.Idle = 0; v.SwayT = now; }
            else if (!nearMe || live) v.SwayT = -1f;
            if (live || v.Live || v.Dirty || sway)
            {
                bool folded = v.Folded;
                Shape(v);
                if (v.Mesh)
                {
                    v.Mesh.vertices = v.V;
                    // 襞の明るさは動いている間と、平らに戻った 1 回だけ塗り直す
                    if (v.Folded || folded) { Paint(v); v.Mesh.colors32 = v.C; v.Painted = true; }
                }
                if ((object)v.Leak != null) TickBeyond(v); // 参照だけを見る (毎 tick の生存確認を呼ばない・閉じる時は Veils ごと作り直す)
            }
            v.Live = live;
            v.Dirty = false;
        }
        TickDark(x, y);
        TickSoak(now);
        TickGlow(dt);
        AnnexFire.Tick();
        Flicker(now);
        Smoke(now);
        RiteSound(now);
        AnnexWaterArt.Tick();
    }

    // 足元 (x, y) の人が幕に触れていれば押す
    private static bool Push(Veil v, float x, float y)
    {
        float depth = v.Across ? y - v.Y : x - v.X, along = v.Across ? x - v.X : y - v.Y;
        if (depth < -PushReach || depth > PushReach || along < -v.Half - 0.5f || along > v.Half + 0.5f) return false;
        if (v.Dir == 0f) v.Dir = depth < 0f ? 1f : -1f;
        Press(v, along, depth * v.Dir);
        return true;
    }

    // 線に沿って along の所を、進み s (-PushReach = 触れ始め 〜 +PushReach = 抜ける) の体が押す
    private static void Press(Veil v, float along, float s)
    {
        float a = Ease((s + PushReach) / 0.7f);
        if (v.Across)
        {
            float dx = v.W / (v.Along - 1);
            for (int i = 0; i < v.Along; i++)
            {
                float o = v.Left + i * dx - along, ao = o < 0f ? -o : o;
                if (ao < PartWide) v.Tgt[i] += (o < 0f ? -1f : 1f) * a * PartBy * (1f - ao / PartWide);
                if (ao < LiftWide) v.LiftTgt[i] += a * LiftBy * (1f - ao / LiftWide);
            }
        }
        else
        {
            // 横から見る幕は、体の高さのぶん絵の上の方が押される
            float dy = v.H / (v.Along - 1);
            for (int j = 0; j < v.Along; j++)
            {
                float o = v.Bottom + j * dy - (along + 0.35f), ao = o < 0f ? -o : o;
                if (ao < BulgeTall) v.Tgt[j] += v.Dir * a * BulgeBy * (1f - ao / BulgeTall);
            }
        }
    }

    private static float Axis(byte dir) => dir is 0 or 1 ? 1f : -1f;

    // 誰かが越えた: 自分なら、くぐっている布の形を移った先の幕へ引き継ぐ (越えた瞬間に布が跳ばない)。
    // 他の人なら、位置が届く前に姿が移るので、越えた所の布をその人が通ったように押す
    private static void Passed(byte id, byte door, bool into, bool local)
    {
        if (!local && PortKit.ById(id) is var who && who && who.Data != null && who.Data.IsDead) return; // 幽霊の出入りを、布の揺れと音で他の人に知らせない
        var doors = Annex.OpenDoors;
        int outside = _roomN * 4; // 会場の口の幕が部屋ごとに 4 枚ずつ、その後ろに入り口の幕が並ぶ
        if (door >= doors.Count || outside + door >= Veils.Count) return;
        var d = doors[door];
        Veil outer = Veils[outside + door], inner = Veils[d.Room * 4 + d.Dir];
        Veil from = into ? outer : inner, to = into ? inner : outer;
        float dir = into ? Axis(d.Dir) : -Axis(d.Dir);
        float now = Time.time;
        to.Dir = dir; to.DirUntil = now + 0.6f;
        if (local)
        {
            Carry(from, to);
            Hearing.Self("funeral_cloth", 0.4f);
            return;
        }
        Hearing.At("funeral_cloth", from.X, from.Y, 6f, 0.5f);
        from.Dir = dir; from.DirUntil = now + GhostSeconds;
        from.GhostAt = now;
        var p = PortKit.ById(id);
        float along = 0f;
        if (p && Annex.IsInside(id) != into)
        {
            // まだ移る前の位置が見えている時だけ、その人の通った所を使う
            Vector2 f = p.GetTruePosition();
            along = FxMath.Clamp(from.Across ? f.x - from.X : f.y - from.Y, -from.Half, from.Half);
        }
        from.GhostAlong = along;
    }

    // 布の形を、中心からの距離が同じ点へ写す
    private static void Carry(Veil from, Veil to)
    {
        if (from.Across != to.Across) return;
        float fs = (from.Across ? from.W : from.H) / (from.Along - 1), ts = (to.Across ? to.W : to.H) / (to.Along - 1);
        float f0 = from.Across ? from.Left : from.Bottom, t0 = to.Across ? to.Left : to.Bottom;
        for (int i = 0; i < to.Along; i++)
        {
            int k = (int)((t0 + i * ts - f0) / fs + 0.5f);
            bool has = k >= 0 && k < from.Along;
            to.Off[i] = has ? from.Off[k] : 0f; to.Vel[i] = has ? from.Vel[k] : 0f;
            to.Lift[i] = has ? from.Lift[k] : 0f; to.LiftVel[i] = has ? from.LiftVel[k] : 0f;
            to.Hem[i] = has ? from.Hem[k] : 0f; to.HemVel[i] = has ? from.HemVel[k] : 0f;
            to.HemLift[i] = has ? from.HemLift[k] : 0f; to.HemLiftVel[i] = has ? from.HemLiftVel[k] : 0f;
        }
        to.Live = true;
        to.Dirty = true;
    }

    // ---- 絵 ----

    // 部屋の絵の材質 (影の板はこの材質が描いた所にだけ落ちる)。船の部屋の絵から借りる
    private static Material RoomMaterial()
    {
        foreach (var sr in ShipStatus.Instance.GetComponentsInChildren<SpriteRenderer>())
        {
            var m = sr.sharedMaterial;
            if (m && m.shader && m.shader.name == "Unlit/MaskShader") return m;
        }
        return null;
    }

    private const float DarkW = 44f, DarkH = 30f;
    private static Sprite _dark;
    private static Sprite Dark() => _dark ? _dark : _dark = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpAnnexDark");

    // 会場 1 つ分の、闇・全景・灯りのにじみ・灯りが落ちた時の闇
    private static void RoomArt(Transform root, int room, Material roomMat)
    {
        float x = Cx + _venue.Rooms[room].x;
        // 壁の外は何も無い闇 (スケルドの星空を隠す)
        var dark = FxRoot.New("MrpAnnexHallDark", 0, root);
        dark.transform.position = FxMath.V3(x, Cy, FloorZ + 0.5f);
        var ds = dark.AddComponent<SpriteRenderer>();
        ds.sprite = Dark();
        ds.color = Color.black;
        _spriteMat = ds.sharedMaterial;
        var lossy = dark.transform.lossyScale;
        var local = dark.transform.localScale;
        dark.transform.localScale = FxMath.V3(local.x * DarkW / lossy.x, local.y * DarkH / lossy.y, 1f);

        // 全景は部屋の絵として敷く (見えていない所は本編の部屋と同じに暗くなる)
        var baseGo = FxRoot.New("MrpAnnexHallBackground", ShipLayer, root);
        baseGo.transform.position = FxMath.V3(x, Cy, FloorZ);
        var bs = baseGo.AddComponent<SpriteRenderer>();
        bs.sprite = Art(_style, "a");
        if (roomMat) bs.sharedMaterial = roomMat;
        BaseA[room] = bs;
        _baseSprite = bs.sprite;
        // 溶ける連番の隣のコマを重ねる 2 枚目 (同じ材質で少し手前)
        var bGo = FxRoot.New("MrpAnnexHallMelt", ShipLayer, root);
        bGo.transform.position = FxMath.V3(x, Cy, FloorZ - 0.001f);
        var b = BaseB[room] = bGo.AddComponent<SpriteRenderer>();
        if (roomMat) b.sharedMaterial = roomMat;
        b.enabled = false;

        // 行灯と蝋燭の光のにじみ
        var glowGo = FxRoot.New("MrpAnnexHallGlow", 0, root);
        glowGo.transform.position = FxMath.V3(x, Cy, GlowZ);
        var glow = Glow[room] = glowGo.AddComponent<SpriteRenderer>();
        glow.sprite = GlowSprite(_style);
        glow.sortingOrder = GlowOrder;
        glow.color = FxMath.Rgba(1f, 1f, 1f, GlowOf(room));
        Furniture(root, room, roomMat);

        // 人と物を部屋の灯りの色へ染める板 (灯りのにじみより奥)
        var tintGo = FxRoot.New("MrpAnnexHallTint", 0, root);
        tintGo.transform.position = FxMath.V3(x, Cy, GlowZ + 0.1f);
        var tint = Tint[room] = tintGo.AddComponent<SpriteRenderer>();
        tint.sprite = Dark();
        tint.sortingOrder = GlowOrder - 4;
        tint.color = FxMath.Rgba(0f, 0f, 0f, 0f);
        tintGo.transform.localScale = dark.transform.localScale;

        // 灯りが落ちた時の闇 (開く時と閉じる時に、会場ごと暗がりから出て暗がりへ消える)
        var shroudGo = FxRoot.New("MrpAnnexHallShroud", 0, root);
        shroudGo.transform.position = FxMath.V3(x, Cy, GlowZ - 0.2f);
        var shroud = Shroud[room] = shroudGo.AddComponent<SpriteRenderer>();
        shroud.sprite = Dark();
        shroud.color = Color.black;
        shroud.sortingOrder = GlowOrder + 1;
        shroudGo.transform.localScale = dark.transform.localScale;
    }

    private static void HallArt(Transform root)
    {
        var roomMat = RoomMaterial();
        Standing.Clear();
        _redness = 0f;
        _lamp = 1f;
        _blackout = _outDone = false;
        _lit3 = (-1f, 0f, 0f, 0f, false);
        _drain = 0f;
        for (int i = 0; i < BaseA.Length; i++)
        {
            BaseA[i] = BaseB[i] = Glow[i] = Shroud[i] = Tint[i] = null;
            if (i < _roomN) RoomArt(root, i, roomMat);
        }
        _meltShown = -1f;
        _glowMul = 1f;
        _redA = 0f;
        _redMul = 1f;
        Portraits.Clear();

        // 祭壇の奥からの赤い逆光で照らした全景: 儀式が進むほど濃くなる
        var rageGo = FxRoot.New("MrpAnnexHallRage", ShipLayer, root);
        rageGo.transform.position = FxMath.V3(Cx, Cy, FloorZ - 0.002f);
        _rage = rageGo.AddComponent<SpriteRenderer>();
        _rage.sprite = Art(_style, "b");
        if (roomMat) _rage.sharedMaterial = roomMat;
        _rage.color = FxMath.Rgba(1f, 1f, 1f, 0f);

        // 祭壇の彼岸花: 儀式が進むほど濃くなる
        var redGo = FxRoot.New("MrpAnnexHallRed", 0, root);
        redGo.transform.position = FxMath.V3(Cx, Cy, FloorZ - 0.01f);
        _red = redGo.AddComponent<SpriteRenderer>();
        _red.sprite = RedSprite();
        _red.color = FxMath.Rgba(1f, 1f, 1f, 0f);
        // 祭壇の奥は視界の外で影の板に隠れるので、花と遺影は影の板より手前に出す (灯りのにじみよりは奥)
        _red.sortingOrder = GlowOrder - 2;
        _bloomStep = 0;

        // 儀式の進みで広がる根とヘドロ (床の上・人の下)
        _creep ??= ButtonIcons.Frames("abyss_rite_creep", CreepFrames, Ppu);
        _creepA = Creep(root, 0.012f);
        _creepB = Creep(root, 0.014f);
        BuildSmoke(root);
    }

    // 行灯と蝋燭の火の揺らぎ (3 tick に 1 回)
    private static int _flickTick;

    private static void Flicker(float now)
    {
        int room = Annex.ViewRoom;
        if (room < 0 || room >= _roomN || ++_flickTick < 3 || !Glow[room]) return;
        _flickTick = 0;
        if (_style == 0) _lamp = 0.9f + 0.07f * FxMath.Sin(now * 7.3f) + 0.03f * FxMath.Sin(now * 17.9f + 1.3f);
        else
        {
            // 蛍光灯: 7 秒ほどの周期で、1 秒あまり不規則にまたたく。ほかの間は点いたまま
            float beat = now - 6.7f * (float)System.Math.Floor(now / 6.7f);
            _lamp = beat < 1.3f && Hash((int)(now * 14f), 3.1f) < 0.45f ? 0.3f : 1f;
        }
        if (room == RiteRoom) Blackout(now);
        Light();
    }

    // 儀式の半分を越えたら灯りを落とし、少しの暗闇の後に赤い灯りを点ける
    private static void Blackout(float now)
    {
        if (!_outDone && _riteP >= OutAt && now - _riteSeen < 0.5f)
        {
            _outDone = true;
            // 半分を過ぎてから入ってきた人には、もう点いている赤い灯りを見せる
            if (_riteP < OutAt + 0.06f) _outFrom = now;
        }
        _blackout = now - _outFrom < OutSeconds;
        _redness = _blackout ? 0f : RedFor(_riteP);
        if (_red) _red.enabled = !_blackout;
        foreach (var p in Portraits) if (p && _meltShown < 0.12f) p.enabled = !_blackout;
    }

    private static SpriteRenderer Creep(Transform root, float lift)
    {
        var go = FxRoot.New("MrpAnnexRiteCreep", 0, root);
        // 絵の原点は真ん中なので、足元の位置 (枠の下から 45%) が儀式の所へ来るようにずらす
        go.transform.position = FxMath.V3(RiteX, RiteY + (0.5f - CreepPivotY) * 2f, FloorZ - lift);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.enabled = false;
        return sr;
    }

    // 儀式の進み (0〜1) で、祭壇の白菊が彼岸花へ咲き変わり、棺から這い出した根とヘドロが手を合わせる人のまわりへ広がる
    internal static void SetBloom(float t)
    {
        t = FxMath.Clamp01(t);
        _riteP = t;
        _riteSeen = Time.time;
        int step = (int)(t * 40f);
        if (step == _bloomStep || !Annex.Open) return;
        _bloomStep = step;
        _redA = step / 40f;
        if (_blackout && Time.time - _outFrom >= OutSeconds) _blackout = false; // 暗闇の途中で会場を出た人
        if (!_blackout) _redness = RedFor(t);
        Light();
        if (_red) _red.color = FxMath.Rgba(1f, 1f, 1f, _redA * _redMul);
        if (_creep == null || !_creepA || !_creepB) return;
        // 段の間は、次の段の絵を上へ重ねて濃くしていく
        float f = t * _creep.Length;
        int k = FxMath.Min((int)f, _creep.Length - 1);
        if (k != _creepStage)
        {
            _creepStage = k;
            _creepA.enabled = k > 0;
            if (k > 0) _creepA.sprite = _creep[k - 1];
            _creepB.sprite = _creep[k];
            _creepB.enabled = true;
        }
        _creepB.color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01((f - k) * 1.6f));
    }

    private const int CreepFrames = 6;
    private const float CreepPivotY = 0.45f;
    private static Sprite[] _creep;
    private static SpriteRenderer _creepA, _creepB;
    private static int _creepStage = -1;
    private static float _riteP, _riteSeen = -10f, _nextKnock, _nextChant;

    // 儀式の間の音: 低い読経の唸りと、進むほど速くなる木魚 (会場の中にいる人に聞こえる)
    private const float SoundRange = 11f;

    private static void RiteSound(float now)
    {
        if (now - _riteSeen > 0.5f) { _nextKnock = 0f; _nextChant = 0f; return; }
        if (now >= _nextChant)
        {
            _nextChant = now + 3.5f;
            Hearing.At("funeral_chant", RiteX, RiteY, SoundRange, 0.5f);
        }
        if (now >= _nextKnock)
        {
            _nextKnock = now + 1.0f - 0.66f * _riteP;
            Hearing.At("funeral_mokugyo", RiteX, RiteY, SoundRange, 0.5f);
        }
    }

    // ---- 生贄の遺影 ----

    private const float PortraitPivotY = 0.0638f;
    private const float PortraitY = 3.58f;         // 祭壇の中段の上 (絵の上での高さ)
    private const float PortraitFace = 0.2f;       // 額の下から窓の中心まで
    private const float PortraitCrew = 0.26f;      // 窓の中の姿の高さ
    private static readonly float[] PortraitX = { -2.45f, 0.45f, -3.05f, 1.05f, -1.7f, -0.3f };
    private static Transform _hallRoot;

    // 立っている姿の絵を借りる人: 生きていて、体の絵を別の姿へ描き替えていない人
    private static SpriteRenderer StandingBody()
    {
        // 自分の体は着せ替えで絵や材質が替わっていることがあるので、先に他の人から探す
        var all = PlayerControl.AllPlayerControls;
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < all.Count; i++)
            {
                var p = all[i];
                if (!p || p.AmOwner != (pass == 1) || p.Data == null || p.Data.IsDead || p.inVent || p.cosmetics == null || CrewFlip.IsPlaying(p.PlayerId)) continue;
                var form = p.cosmetics.currentBodySprite;
                if (form != null && form.BodySprite && form.BodySprite.sprite) return form.BodySprite;
            }
        return null;
    }

    // 生贄の人の色の姿を、黒いリボンの額に入れて祭壇へ並べる
    internal static void ShowPortraits(List<byte> ids)
    {
        if (!_hallRoot) return;
        var src = StandingBody();
        if (!src) return;
        var frame = ButtonIcons.Load("abyss_hall_portrait", Ppu, FxMath.V2(0.5f, PortraitPivotY));
        var b = src.sprite.bounds;
        float k = PortraitCrew / b.size.y;
        for (int i = 0; i < ids.Count && i < PortraitX.Length; i++)
        {
            var p = PortKit.ById(ids[i]);
            if (!p || p.Data == null) continue;
            float x = Cx + PortraitX[i], y = Cy + PortraitY;
            var fg = FxRoot.New("MrpAnnexPortrait", 0, _hallRoot);
            fg.transform.position = FxMath.V3(x, y, FloorZ - 0.02f);
            var fr = fg.AddComponent<SpriteRenderer>();
            fr.sprite = frame;
            fr.sortingOrder = GlowOrder - 2;
            fr.color = FxMath.Rgba(0.75f, 0.72f, 0.72f);
            fr.enabled = _meltShown < 0.12f;
            Portraits.Add(fr);
            var cg = FxRoot.New("MrpAnnexPortraitCrew", 0, _hallRoot);
            cg.transform.position = FxMath.V3(x - b.center.x * k, y + PortraitFace - b.center.y * k, FloorZ - 0.03f);
            var ls = cg.transform.lossyScale;
            var lc = cg.transform.localScale;
            cg.transform.localScale = FxMath.V3(lc.x * k / ls.x, lc.y * k / ls.y, 1f);
            var cr = cg.AddComponent<SpriteRenderer>();
            cr.sprite = src.sprite;
            // 体の材質は人ごとに 2 色塗りなどで書き換わっているので、素のクルーの材質に色を塗る
            var mat = FxHands.PlayerMat();
            cr.sharedMaterial = mat ? mat : src.sharedMaterial;
            int color = p.Data.DefaultOutfit.ColorId;
            if (color >= 0 && color < Palette.PlayerColors.Length) PlayerMaterial.SetColors(color, cr);
            cr.sortingOrder = GlowOrder - 1;
            cr.color = FxMath.Rgba(0.7f, 0.7f, 0.7f);
            cr.enabled = _meltShown < 0.12f;
            Portraits.Add(cr);
        }
    }

    // ---- 線香の煙 ----

    private const int Wisps = 8;
    private const float WispLife = 2.8f, WispEvery = WispLife / Wisps;
    private const float CenserX = Cx - 1f; // 香炉の口 (絵の上での位置)
    private static float CenserY => Cy + 2.3f;
    private static readonly Transform[] WispT = new Transform[Wisps];
    private static readonly SpriteRenderer[] WispR = new SpriteRenderer[Wisps];
    private static readonly float[] WispBorn = new float[Wisps], WispSeed = new float[Wisps];
    private static float _wispBase = 1f;
    private static Sprite _wisp;
    private static int _wispTick;

    private static void BuildSmoke(Transform root)
    {
        if (!_wisp) _wisp = FxSprites.Rect(32, 32, FxSprites.Soft, "MrpAnnexWisp");
        for (int i = 0; i < Wisps; i++)
        {
            var go = FxRoot.New("MrpAnnexWisp", 0, root);
            WispT[i] = go.transform;
            WispR[i] = go.AddComponent<SpriteRenderer>();
            WispR[i].sprite = _wisp;
            WispR[i].color = FxMath.Rgba(0.8f, 0.78f, 0.76f, 0f);
            WispBorn[i] = Time.time - i * WispEvery;
            WispSeed[i] = i * 1.7f;
        }
        _wispBase = WispT[0].localScale.x;
    }

    // 煙は細い筋で立ち、昇るほど広がって薄れ、ゆっくり横へ流れる (会場の中にいる時だけ・2 tick に 1 回)
    private static void Smoke(float now)
    {
        if ((++_wispTick & 1) != 0 || Annex.ViewRoom != RiteRoom) return;
        if (_meltShown > 0.12f)
        {
            for (int i = 0; i < Wisps; i++) if (WispR[i]) WispR[i].color = FxMath.Rgba(0.86f, 0.85f, 0.84f, 0f);
            return;
        }
        for (int i = 0; i < Wisps; i++)
        {
            if (!WispT[i]) return;
            float age = now - WispBorn[i];
            if (age >= WispLife) { WispBorn[i] = now; WispSeed[i] += 2.3f; age = 0f; }
            float u = age / WispLife;
            float sway = FxMath.Sin(WispSeed[i] + u * 4.2f) * 0.1f * u + 0.16f * u * u;
            WispT[i].position = FxMath.V3(CenserX + sway, CenserY + 0.9f * u, FloorZ - 0.05f);
            float size = (0.1f + 0.4f * u) * _wispBase;
            WispT[i].localScale = FxMath.V3(size * 0.8f, size * 1.7f, 1f);
            float a = u < 0.12f ? u / 0.12f : 1f - (u - 0.12f) / 0.88f;
            WispR[i].color = FxMath.Rgba(0.86f, 0.85f, 0.84f, 0.3f * a);
        }
    }
}
