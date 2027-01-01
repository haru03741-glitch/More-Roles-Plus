using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルドの床の昇降口 2 つ (倉庫と食堂)。床板が南の胴へ巻き取られて開き、段を南へ下り、踊り場で折り返して北へ下りると格納庫に着く。
// 上の階と下の階のずれは 2 つとも同じなので、どちらから下りても、格納庫は船の真下の同じ所にある。
// 階の境目は上の段の途中にあり、歩いたまま移る (Annex)。穴の中には格納庫の階段の同じ所の絵を敷き、下りるほど床の下が広く見えてくる (FloorSight)。
// 誰かがどちらかの階の昇降口へ近づいたら開き、戦いが終わるまで閉じない (各端末が見えている位置で決める・電文なし)
internal static partial class Hangar
{
    private const float LineDown = 1.4f, LandUp = 0.45f; // 穴の北の縁から: 階の境目 (足元) まで下へ・上がりきった所まで上へ
    private const float StairLine = StairTop - LineDown; // 1 本目の、格納庫の側の境目 (部屋の真ん中から)
    private const float InnerHalf = 0.64f, OuterHalf = 0.84f;
    private const float FrontY = -1.78f;                 // 胴の手前の縁 (穴の北の縁から)
    private const float WarmReach = 1.6f;                // 階段からこの近さで、下の階を写すカメラを用意する
    private const float FloorSec = 1f;
    private const float NearHole = 1.9f, NearStair = 1.4f;
    private const int LookEvery = 5;

    private sealed class Stair
    {
        // 穴の北の縁の真ん中 (反転していないスケルドの座標)・そこの床の絵のすぐ手前の奥行き・格納庫の側の上の段と下の段・1 本目からの高さのずれ・絵
        public float MapX, MapY, ArtZ, X, Down, Dy, ArtX, ArtY, PostX;
        public string ArtName, LightName, BeamName; // LightName・BeamName = 上の階から差す光 (段に落ちる光・空気の筋)

        public float HoleX = 0f; // 今の船の向きでの穴の x (Place で決める)
        public float LineY => MapY - LineDown;
        public float Top => StairTop + Dy;
        public float Line => StairLine + Dy;

        public Sprite Art, Post, Under, LightArt, BeamArt, UnderLight, UpperArt, UpperEdge; // UpperArt・UpperEdge = 上の階の床の切れ端と、船に被られる角 (Hangar.Upper.cs)
        public Texture2D UpperTex, EdgeTex;
        public GameObject Floor, Gate;
        public SpriteRenderer Sr, Up, Light, Beam, HoleLight; // 床の昇降口・格納庫の側の同じ物・上の階から差す光 (段に落ちる光・空気の筋)・穴の中の段に落ちる光
        public bool Open;
        public float T;
        public int Frame = -1;
    }

    private static readonly Stair[] Stairs =
    {
        new() { MapX = -2.95f, MapY = -15.2f, ArtZ = 7.7f, X = StairX, Down = DownX, ArtX = StairArtX, ArtY = StairArtY, PostX = 29f, ArtName = "hangar_stair", LightName = "hangar_light", BeamName = "hangar_beam" },
        new() { MapX = 3.85f, MapY = -0.62f, ArtZ = 7.9f, X = Stair2X, Down = Down2X, Dy = Stair2Dy, ArtX = Stair2ArtX, ArtY = Stair2ArtY, PostX = 293f, ArtName = "hangar_stair2", LightName = "hangar_light2", BeamName = "hangar_beam2" },
    };

    // 今の船の向き (反転) に合わせて穴の所を決める
    private static void StairsPlace()
    {
        float flip = ShipSwap.FlipX;
        foreach (var s in Stairs) s.HoleX = s.MapX * flip;
    }

    private static int _lookTick;
    private static Sprite _floorFront;
    private static Sprite[] _floors;

    // 倉庫の昇降口の前 (足元)
    internal static Vector2 Outside(byte id) => new(Stairs[0].HoleX + (id % 5 - 2) * 0.19f, Stairs[0].MapY + LandUp);

    // 床の音が変わる所 (世界の座標)
    internal static Rect HoleArea(int i) => new(Stairs[i].HoleX - FloorHalf, Stairs[i].MapY - 1.9f, FloorHalf * 2f, 1.95f);

    private static Sprite FloorFrontArt() => _floorFront ? _floorFront : _floorFront = ButtonIcons.Decode("MapArt", "hangar_floor_front", Ppu, new Vector2(0.5f, FloorPivotY));

    private static Sprite[] FloorArt()
    {
        if (_floors != null && _floors[0]) return _floors;
        var sheet = ButtonIcons.Decode("MapArt", "hangar_floor", Ppu, new Vector2(0.5f, 0.5f));
        if (!sheet) return null;
        var list = new Sprite[FloorFrames];
        float w = sheet.texture.width / (float)FloorFrames;
        for (int i = 0; i < FloorFrames; i++) list[i] = Cut(sheet.texture, w * i, 0f, w, sheet.texture.height, new Vector2(0.5f, FloorPivotY));
        return _floors = list;
    }

    // 折り返しの階段の絵
    private static Sprite StairArt(Stair s) => s.Art ? s.Art : s.Art = ButtonIcons.Decode("MapArt", s.ArtName, Ppu, new Vector2(0f, 1f));

    // そのうち、下りの段の手すりが床より上へ出ている所 (PostX = 絵の左からの画素)。段の手前の床にいる人に被せる
    private const float PostW = 11f, PostTop = 154f, PostBase = 198f;
    private static Sprite PostArt(Stair s) => s.Post ? s.Post : s.Post = StairArt(s) ? Cut(StairArt(s).texture, s.PostX, PostTop, PostW, PostBase - PostTop, Vector2.zero) : null;

    // そのうち、上の階の床の穴から見える所
    private static Sprite UnderArt(Stair s) => s.Under ? s.Under : s.Under = UnderCut(StairArt(s), s.X - s.ArtX, s.ArtY - s.Top);

    // 上の階から差す光 (階段の絵と同じ枠)
    private static Sprite LightArt(Stair s) => s.LightArt ? s.LightArt : s.LightArt = ButtonIcons.Decode("MapArt", s.LightName, Ppu, new Vector2(0f, 1f));
    private static Sprite BeamArt(Stair s) => s.BeamArt ? s.BeamArt : s.BeamArt = ButtonIcons.Decode("MapArt", s.BeamName, Ppu, new Vector2(0f, 1f));
    private static Sprite UnderLight(Stair s) => s.UnderLight ? s.UnderLight : s.UnderLight = UnderCut(LightArt(s), s.X - s.ArtX, s.ArtY - s.Top);

    // 絵の左上から (x, y) が穴の北の縁の真ん中に来る絵から、穴の分を切り出す
    private static Sprite UnderCut(Sprite whole, float x, float y) => whole
        ? Cut(whole.texture, (x - FloorHalf) * Ppu, y * Ppu, FloorHalf * 2f * Ppu, FloorLong * Ppu, new Vector2(0.5f, 1f))
        : null;

    private static bool StairsReady => _floorFront && _floors != null && Stairs[0].Art && Stairs[0].LightArt && Stairs[0].BeamArt && Stairs[1].Art && Stairs[1].LightArt && Stairs[1].BeamArt;

    private static void StairWarm()
    {
        foreach (var s in Stairs)
        {
            Preload.Image("MapArt", s.ArtName, () => StairArt(s));
            Preload.Image("MapArt", s.LightName, () => LightArt(s));
            Preload.Image("MapArt", s.BeamName, () => BeamArt(s));
        }
        Preload.Image("MapArt", "hangar_floor", () => FloorArt());
        Preload.Image("MapArt", "hangar_floor_front", () => FloorFrontArt());
    }

    // 階段と、格納庫の側の昇降口: 上の階の床にあるのと同じ物を、同じ所に重なるよう階段の上に置く (どちらの階から見ても同じ開き方)。
    // 巻き取りの胴は頭の上にあるので、くぐる人の手前に描く
    private static void StairsBuild(Transform root, Material mat)
    {
        foreach (var s in Stairs)
        {
            Lit.Add(Put(root, "MrpHangarStair", StairArt(s), s.ArtX, s.ArtY, FloorZ - 0.002f, ShipLayer, mat));
            Lit.Add(Put(root, "MrpHangarStairPost", PostArt(s), s.ArtX + s.PostX / Ppu, s.ArtY - PostBase / Ppu, (Cy + Front + s.Dy + BodyLift) / 1000f, ShipLayer, mat));
            UpperPut(s, root, mat);
            Lit.Add(s.Up = Put(root, "MrpHangarUpperHatch", FloorArt()?[FrameNow(s)], s.X, s.Top, s.UpperArt ? UpperZ(s) - 0.00002f : FloorZ - 0.0025f, ShipLayer, mat));
            Lit.Add(Put(root, "MrpHangarUpperFront", FloorFrontArt(), s.X, s.Top, (Cy + LandS + s.Dy - 1f) / 1000f, ShipLayer, mat));
            s.Light = Put(root, "MrpHangarSkyLight", LightArt(s), s.ArtX, s.ArtY, FloorZ - 0.0022f, ShipLayer, mat);
            s.Beam = Put(root, "MrpHangarSkyBeam", BeamArt(s), s.ArtX, s.ArtY, GlowZ, 0, null);
            s.Beam.sortingOrder = GlowOrder;
            ShineSky(s);
        }
    }

    private static int FrameNow(Stair s) => (int)(Smooth(s.T) * (FloorFrames - 1) + 0.5f);

    private static void ShineSky(Stair s)
    {
        var c = FxMath.Rgba(1f, 1f, 1f, Smooth(s.T));
        if (s.Light) s.Light.color = c;
        if (s.Beam) s.Beam.color = c;
        if (s.HoleLight) s.HoleLight.color = c;
    }

    private static void FloorBuild()
    {
        FloorClear();
        var mat = FuneralHall.ShipRoomMaterial();
        foreach (var s in Stairs)
        {
            float x = s.HoleX;
            s.Floor = FxRoot.New("MrpHangarFloorHatch", ShipLayer);
            FloorPart(s, "MrpHangarFloorUnder", s.ArtZ + 0.01f, mat).sprite = UnderArt(s);
            s.HoleLight = FloorPart(s, "MrpHangarFloorLight", s.ArtZ + 0.005f, mat);
            s.HoleLight.sprite = UnderLight(s);
            s.Sr = FloorPart(s, "MrpHangarFloorArt", s.ArtZ, mat);
            FloorPart(s, "MrpHangarFloorFront", (s.MapY + FrontY + BodyLift) / 1000f, mat).sprite = FloorFrontArt();
            var solid = FxRoot.New("MrpAnnexBoundary", ShipLayer, s.Floor.transform);
            float n = s.MapY + 0.08f, low = s.LineY - 0.32f;
            WorldEdge(solid, x - InnerHalf, n, x - InnerHalf, low, x + InnerHalf, low, x + InnerHalf, n, x + OuterHalf, n, x + OuterHalf, low, x - OuterHalf, low, x - OuterHalf, n, x - InnerHalf, n);
            s.Gate = FxRoot.New("MrpAnnexBoundary", ShipLayer, s.Floor.transform);
            WorldEdge(s.Gate, x - InnerHalf, n, x + InnerHalf, n);
            ShowFloor(s);
        }
    }

    // 昇降口の縁に掛かる通気口を、重ならない所まで奥へ寄せる (食堂の右下の 1 つ・0.24)。
    // 戦いのために替えた船だけの物で、船は戦いの後に消えるので戻さない。どの端末も同じ計算なので、出入りの所も揃う
    private const float VentUp = 0.42f;
    private static void ClearVents()
    {
        var ship = ShipStatus.Instance;
        if (!ship || !ShipSwap.Swapped || ship.AllVents == null) return;
        foreach (var v in ship.AllVents)
        {
            if (!v) continue;
            var at = v.transform.position;
            foreach (var s in Stairs)
            {
                float dy = at.y - s.MapY;
                if (FxMath.Abs(at.x - s.HoleX) < OuterHalf + 0.3f && dy > -FloorLong && dy < VentUp) v.transform.position = FxMath.V3(at.x, s.MapY + VentUp, at.z);
            }
        }
    }

    private static SpriteRenderer FloorPart(Stair s, string name, float z, Material mat)
    {
        var go = FxRoot.New(name, ShipLayer, s.Floor.transform);
        go.transform.position = FxMath.V3(s.HoleX, s.MapY, z);
        if (F < 0f) go.transform.localScale = FxMath.V3(-1f, 1f, 1f); // 下の階と同じ向き
        var sr = go.AddComponent<SpriteRenderer>();
        if (mat) sr.sharedMaterial = mat; // 部屋の絵と同じ材質: 影の落ち方と壊れ方が床と揃う
        return sr;
    }

    private static void WorldEdge(GameObject go, params float[] xy)
    {
        for (int i = 0; i < xy.Length; i += 2) { xy[i] -= Cx; xy[i + 1] -= Cy; }
        Edge(go, xy);
    }

    private static void FloorClear()
    {
        foreach (var s in Stairs)
        {
            if (s.Floor) Object.Destroy(s.Floor);
            s.Floor = s.Gate = null;
            s.Sr = s.HoleLight = null;
            s.Open = false;
            s.T = 0f;
            s.Frame = -1;
        }
        FloorSight.Hide();
    }

    private static void FloorTick()
    {
        _lookTick++;
        foreach (var s in Stairs)
        {
            if (!s.Sr || s.T >= 1f) continue;
            if (!s.Open)
            {
                if (_lookTick % LookEvery != 0 || !SomeoneNear(s)) continue;
                s.Open = true;
                if (LocalInside) Hearing.Self("noise_flt_gate_open", 0.35f, 1.1f);
                else Hearing.At("noise_flt_gate_open", s.HoleX, s.MapY - 0.7f, 8f, 0.45f, pitch: 1.1f);
            }
            s.T = FxMath.Min(1f, s.T + Time.fixedDeltaTime / FloorSec);
            ShowFloor(s);
            if (s.T < 0.6f || !s.Gate) continue;
            Object.Destroy(s.Gate);
            s.Gate = null;
        }
    }

    private static void ShowFloor(Stair s)
    {
        ShineSky(s);
        int f = FrameNow(s);
        if (f == s.Frame) return;
        s.Frame = f;
        var art = FloorArt()?[f];
        s.Sr.sprite = art;
        if (s.Up) s.Up.sprite = art;
    }

    private static bool SomeoneNear(Stair s)
    {
        float hx = s.HoleX, hy = s.MapY, mid = Wx((s.X + s.Down) * 0.5f), half = FxMath.Abs(s.X - s.Down) * 0.5f + StairHalf + 0.7f;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || !p.Data || p.Data.IsDead) continue;
            Vector2 at = p.GetTruePosition();
            float dx = at.x - hx, dy = at.y - hy;
            if (dx * dx + dy * dy < NearHole * NearHole) return true;
            if (FxMath.Abs(at.x - mid) < half && at.y > Cy + LandS + s.Dy - 0.5f && at.y < Cy + Front + s.Dy + NearStair) return true;
        }
        return false;
    }

    // LateUpdate: 自分が上の階の側の段のどこにいるかで、床の下の見える範囲を決める。格納庫の側では本物のカメラがそのまま下の階を写している
    internal static void LateTick()
    {
        if (!_open) return;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || !Annex.Open || MeetingHud.Instance || ExileController.Instance || RewindPlayback.Active || DefeatFilm.On || RetreatFilm.On) { FloorSight.Hide(); return; }
        Vector2 at = Annex.Eye(lp, lp.GetTruePosition());
        bool inside = ViewInside;
        foreach (var s in Stairs)
        {
            if (s.T <= 0f) continue;
            if (inside)
            {
                // 境目の近くにいる間は、引き返した時のためにカメラを残しておく
                if (FxMath.Abs(at.x - Wx(s.X)) > WarmReach || FxMath.Abs(at.y - Cy - s.Line) > WarmReach) continue;
                FloorSight.Rest();
                return;
            }
            float hx = s.HoleX;
            if (FxMath.Abs(at.x - hx) > WarmReach || at.y > s.MapY + WarmReach || at.y < s.LineY - 0.4f) continue;
            float t = FxMath.Abs(at.x - hx) < InnerHalf ? (s.MapY - at.y) / LineDown : 0f;
            if (t <= 0f) FloorSight.Rest();
            else FloorSight.Draw(new Rect(hx - FloorHalf, s.MapY - FloorLong, FloorHalf * 2f, FloorLong), at, t, FxMath.V2(Wx(s.X) - hx, Cy + s.Top - s.MapY));
            return;
        }
        FloorSight.Hide();
    }
}
