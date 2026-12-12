using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 姿なき深淵の儀式の場 = 葬式会場 (マップの外の別の空間) と、儀式の部屋の入り口に掛かる鯨幕。
// 会場は 9 × 6.5 の小さな部屋で、口は 4 方向 (南の正面・西・東・北の脇)。奥 (北) の壁に花祭壇、その前に棺があり、棺の前で深淵が儀式をする。
// 絵 (立体で描いた絵・Resources/Icons/abyss_hall_*.png・abyss_veil_*.png) の原点は会場の中心
internal static class FuneralHall
{
    internal const byte Kind = 1;

    // スケルドの北の外。部屋の絵から 24 より離し (歩ける所の地図・損傷の地図の範囲の外)、
    // 本編の位置の同期が運べる範囲 (縦横とも ±50) には収める。範囲の外に置くと、他の人の画面でその人が範囲の端に張り付く
    private const float Cx = 0f, Cy = 37f;
    private const float L = -4.5f, R = 4.5f, B = -3f, T = 3.5f;
    private const float MouthHalf = 1f, Stub = 1.2f;
    private const float SouthX = -1f, NorthX = 3.2f, SideY = -0.5f;
    private const float AltarL = -3.4f, AltarR = 1.4f, AltarB = 2.6f;
    private const float CoffinL = -1.85f, CoffinR = -0.15f, CoffinB = 2.0f;
    private const int ShipLayer = 9, ShadowLayer = 10;
    private const float BodyLift = 0.3636f;

    // 絵
    private const float Ppu = 100f;
    private const float BasePivotX = 0.5f, BasePivotY = 0.45f;
    private const float RedPivotX = 0.6984f, RedPivotY = -1.5843f;
    private const float FloorZ = 5f;        // 人より奥
    private const float GlowZ = -1.5f;      // 人より手前
    private const int GlowOrder = 150;      // 影の板より手前 (見えていない所の灯りも見える)
    private const float VeilHang = 1.0f;    // 正面から見る幕は、線の奥のこの高さまでを絵が覆う (影の線をここまで下げる)
    private const float VeilTint = 0.62f;   // 会場の中の幕は暗い部屋に合わせて沈める

    // 正面から見る幕の布の幅と、横から見る幕の長さ (絵ごと)
    private static readonly float[] FrontWidth = { 1.4f, 1.7f, 2.0f, 2.6f };
    private static readonly float[] FrontPivotX = { 0.5f, 0.5f, 0.5f, 0.5f };
    private static readonly float[] FrontPivotY = { 0.0236f, 0.0236f, 0.0236f, 0.0236f };
    private static readonly float[] SideLength = { 1.6f, 2.6f };
    private static readonly float[] SidePivotX = { 0.4478f, 0.5165f };
    private static readonly float[] SidePivotY = { 0.2766f, 0.3368f };

    // 深淵が儀式をする所 (棺の前)
    internal const float RiteX = Cx + SouthX, RiteY = Cy + 1.6f;

    private static Annex.Venue _venue;
    private static SpriteRenderer _red;
    private static int _bloomStep = -1;

    internal static void Register()
    {
        if (_venue != null) return;
        _venue = new Annex.Venue
        {
            X = Cx, Y = Cy + 0.25f, HalfW = 4.5f + Stub + 0.5f, HalfH = 3.25f + Stub + 0.5f,
            Vision = 0.75f, Build = Build, View = View, HoldsCritical = true,
        };
        _venue.Mouths[0] = new Annex.Door { X = Cx + SouthX, Y = Cy + B, Half = MouthHalf, Dir = 0 };
        _venue.Mouths[1] = new Annex.Door { X = Cx + L, Y = Cy + SideY, Half = MouthHalf, Dir = 1 };
        _venue.Mouths[2] = new Annex.Door { X = Cx + NorthX, Y = Cy + T, Half = MouthHalf, Dir = 2 };
        _venue.Mouths[3] = new Annex.Door { X = Cx + R, Y = Cy + SideY, Half = MouthHalf, Dir = 3 };
        Annex.Register(Kind, _venue);
    }

    internal static Annex.Venue Venue => _venue;

    private static void Build(Transform root, List<Annex.Door> doors)
    {
        Veils.Clear();
        Walls(root);
        HallArt(root);
        for (int k = 0; k < 4; k++) Curtain(root, _venue.Mouths[k], true);
        foreach (var d in doors) Curtain(root, d, false);
    }

    // 壁: 部屋の外周を 1 本の線で囲む。口の外は浅い袋 (越えた tick に外へ移るので、奥までは歩けない)
    private static void Walls(Transform root)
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
        var altar = new[] { AltarL, T, AltarL, AltarB, CoffinL, AltarB, CoffinL, CoffinB, CoffinR, CoffinB, CoffinR, AltarB, AltarR, AltarB, AltarR, T };
        foreach (int layer in new[] { ShipLayer, ShadowLayer })
        {
            // 名前で壊す処理から守る (boundary)
            var go = FxRoot.New("MrpAnnexBoundary", layer, root);
            Edge(go, ring);
            if (layer == ShipLayer) Edge(go, altar);
        }
    }

    private static void Edge(GameObject go, float[] xy)
    {
        var t = go.transform;
        var pts = new Vector2[xy.Length / 2];
        for (int i = 0; i < pts.Length; i++) pts[i] = t.InverseTransformPoint(FxMath.V3(Cx + xy[i * 2], Cy + xy[i * 2 + 1], 0f));
        go.AddComponent<EdgeCollider2D>().points = pts;
    }

    // 幕: 向こうは見えない (影の層の線)・歩いて通れる
    private static void Curtain(Transform root, in Annex.Door d, bool inHall)
    {
        bool across = (d.Dir & 1) == 0; // 線が左右に伸びる入り口 (北か南へ歩いて越える)
        float half = d.Half + 0.15f;
        // 幕の絵は線の奥 (上) へ立ち上がって見えるので、影の線は見る側で変える:
        //   手前 (下・左) から見る人には絵の向こう側に、奥 (上・右) から見る人には絵の手前側に引く。どちらからも幕が見えて、その先は見えない
        var near = FxRoot.New("MrpAnnexVeil", ShadowLayer, root);
        var far = FxRoot.New("MrpAnnexVeil", ShadowLayer, root);
        if (across)
        {
            Line(near, d.X - half, d.Y, d.X - half, d.Y + VeilHang, d.X + half, d.Y + VeilHang, d.X + half, d.Y);
            Line(far, d.X - half, d.Y - 0.05f, d.X + half, d.Y - 0.05f);
        }
        else
        {
            Line(near, d.X + SideShade, d.Y - half, d.X + SideShade, d.Y + half);
            Line(far, d.X - SideShade, d.Y - half, d.X - SideShade, d.Y + half);
        }
        far.SetActive(false);
        Veils.Add(new Veil { Near = near, Far = far, Across = across, At = across ? d.Y - LightLift : d.X, NearOn = true });

        var go = FxRoot.New("MrpAnnexVeilArt", 0, root);
        var sr = go.AddComponent<SpriteRenderer>();
        float need = d.Half * 2f + 0.1f;
        if (across)
        {
            int k = 0;
            while (k < FrontWidth.Length - 1 && FrontWidth[k] < need) k++;
            sr.sprite = ButtonIcons.Load($"abyss_veil_f{k}", Ppu, FxMath.V2(FrontPivotX[k], FrontPivotY[k]));
        }
        else
        {
            int k = need + 0.2f > SideLength[0] * 1.15f ? 1 : 0;
            sr.sprite = ButtonIcons.Load($"abyss_veil_s{k}", Ppu, FxMath.V2(SidePivotX[k], SidePivotY[k]));
        }
        go.transform.position = FxMath.V3(d.X, d.Y, (d.Y + BodyLift) / 1000f);
        if (inHall) sr.color = FxMath.Rgba(VeilTint, VeilTint * 0.86f, VeilTint * 0.86f);
    }

    private const float SideShade = 0.2f;  // 横から見る幕の影の線を、絵の向こう側へずらす幅
    private const float LightLift = 0.237f; // 光の元は足元よりこれだけ上

    private sealed class Veil
    {
        internal GameObject Near, Far;
        internal bool Across, NearOn;
        internal float At;
    }

    private static readonly List<Veil> Veils = new();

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
        foreach (var v in Veils)
        {
            bool nearSide = (v.Across ? y : x) < v.At;
            if (nearSide == v.NearOn) continue;
            v.NearOn = nearSide;
            if (v.Near) v.Near.SetActive(nearSide);
            if (v.Far) v.Far.SetActive(!nearSide);
        }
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

    private static void HallArt(Transform root)
    {
        // 壁の外は何も無い闇 (スケルドの星空を隠す)
        var dark = FxRoot.New("MrpAnnexHallDark", 0, root);
        dark.transform.position = FxMath.V3(Cx, Cy, FloorZ + 0.5f);
        var ds = dark.AddComponent<SpriteRenderer>();
        ds.sprite = Dark();
        ds.color = Color.black;
        var lossy = dark.transform.lossyScale;
        var local = dark.transform.localScale;
        dark.transform.localScale = FxMath.V3(local.x * DarkW / lossy.x, local.y * DarkH / lossy.y, 1f);

        // 全景は部屋の絵として敷く (見えていない所は本編の部屋と同じに暗くなる)
        var baseGo = FxRoot.New("MrpAnnexHallBackground", ShipLayer, root);
        baseGo.transform.position = FxMath.V3(Cx, Cy, FloorZ);
        var bs = baseGo.AddComponent<SpriteRenderer>();
        bs.sprite = ButtonIcons.Load("abyss_hall_base", Ppu, FxMath.V2(BasePivotX, BasePivotY));
        if (RoomMaterial() is { } mat) bs.sharedMaterial = mat;

        // 祭壇の彼岸花: 儀式が進むほど濃くなる
        var redGo = FxRoot.New("MrpAnnexHallRed", 0, root);
        redGo.transform.position = FxMath.V3(Cx, Cy, FloorZ - 0.01f);
        _red = redGo.AddComponent<SpriteRenderer>();
        _red.sprite = ButtonIcons.Load("abyss_hall_red", Ppu, FxMath.V2(RedPivotX, RedPivotY));
        _red.color = FxMath.Rgba(1f, 1f, 1f, 0f);
        _bloomStep = 0;

        // 行灯と蝋燭の光のにじみ
        var glowGo = FxRoot.New("MrpAnnexHallGlow", 0, root);
        glowGo.transform.position = FxMath.V3(Cx, Cy, GlowZ);
        var gs = glowGo.AddComponent<SpriteRenderer>();
        gs.sprite = ButtonIcons.Load("abyss_hall_glow", Ppu / 4f, FxMath.V2(BasePivotX, BasePivotY));
        gs.sortingOrder = GlowOrder;
    }

    // 儀式の進み (0〜1) で、祭壇の白菊が彼岸花へ咲き変わる
    internal static void SetBloom(float t)
    {
        int step = (int)(FxMath.Clamp01(t) * 40f);
        if (step == _bloomStep || !Annex.Open) return;
        _bloomStep = step;
        if (_red) _red.color = FxMath.Rgba(1f, 1f, 1f, step / 40f);
    }
}
