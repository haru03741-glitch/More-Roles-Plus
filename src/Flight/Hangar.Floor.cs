using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルドの倉庫の床の昇降口。床板が南の胴へ巻き取られて開き、段を南へ下り、踊り場で折り返して北へ下りると格納庫に着く
// (折り返すので、格納庫は倉庫の真下に来る)。階の境目は上の段の途中にあり、歩いたまま移る (Annex)。
// 穴の中には格納庫の階段の同じ所の絵を敷き、下りるほど床の下が広く見えてくる (FloorSight)。
// 誰かがどちらかの階段へ近づいたら開き、戦いが終わるまで閉じない (各端末が見えている位置で決める・電文なし)
internal static partial class Hangar
{
    private const float HoleX = -2.95f, HoleY = -15.2f;  // 穴の北の縁の真ん中 (反転していないスケルドの座標)
    private const float LineY = -16.6f, LandY = -14.75f; // 階の境目 (足元)・上がりきった所
    private const float StairLine = StairTop + LineY - HoleY; // 格納庫の側の境目 (部屋の真ん中から)
    private const float InnerHalf = 0.64f, OuterHalf = 0.84f;
    private const float FloorArtZ = 7.7f, FrontY = -1.78f; // 倉庫の床の絵 (7.76) のすぐ手前・胴の手前の縁 (穴の北の縁から)
    private const float WarmReach = 1.6f;                // 階段からこの近さで、下の階を写すカメラを用意する
    private const float FloorSec = 1f;
    private const float NearHole = 1.9f, NearStair = 1.4f;
    private const int LookEvery = 5;

    private static GameObject _floor, _floorGate;
    private static SpriteRenderer _floorSr;
    private static bool _floorOpen;
    private static float _floorT;
    private static int _floorFrame = -1, _lookTick;
    private static Sprite _floorFront, _stairArt, _underArt, _lightArt, _underLight, _beamArt;
    private static SpriteRenderer _upSr, _light, _beam, _holeLight; // 格納庫の側から見た昇降口・上の階から差す光 (段に落ちる光・空気の筋)・倉庫の穴の中の段に落ちる光
    private static Sprite[] _floors;

    // 昇降口の前 (足元)
    internal static Vector2 Outside(byte id) => new(HoleX * ShipSwap.FlipX + (id % 5 - 2) * 0.19f, LandY);

    internal static Rect HoleArea => new(HoleX * ShipSwap.FlipX - FloorHalf, HoleY - 1.9f, FloorHalf * 2f, 1.95f);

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

    // 折り返しの階段 (手前の壁の外の入り込みごと 1 枚)
    private static Sprite StairArt() => _stairArt ? _stairArt : _stairArt = ButtonIcons.Decode("MapArt", "hangar_stair", Ppu, new Vector2(0f, 1f));

    // そのうち、倉庫の床の穴から見える所
    private static Sprite UnderArt()
    {
        return _underArt ? _underArt : _underArt = UnderCut(StairArt());
    }

    // 上の階から差す光。段に落ちる光と空気の筋 (どちらも階段の絵と同じ枠)
    private static Sprite LightArt() => _lightArt ? _lightArt : _lightArt = ButtonIcons.Decode("MapArt", "hangar_light", Ppu, new Vector2(0f, 1f));
    private static Sprite BeamArt() => _beamArt ? _beamArt : _beamArt = ButtonIcons.Decode("MapArt", "hangar_beam", Ppu, new Vector2(0f, 1f));

    private static Sprite UnderCut(Sprite whole) => whole
        ? Cut(whole.texture, (StairX - FloorHalf - StairArtX) * Ppu, (StairArtY - StairTop) * Ppu, FloorHalf * 2f * Ppu, FloorLong * Ppu, new Vector2(0.5f, 1f))
        : null;

    // 格納庫の側の昇降口: 倉庫の床にあるのと同じ物を、同じ所に重なるよう階段の上に置く (どちらの階から見ても同じ開き方)。
    // 巻き取りの胴は頭の上にあるので、くぐる人の手前に描く
    private static void UpperHatch(Transform root, Material mat)
    {
        Lit.Add(_upSr = Put(root, "MrpHangarUpperHatch", FloorArt()?[FloorFrameNow], StairX, StairTop, FloorZ - 0.0025f, ShipLayer, mat));
        Lit.Add(Put(root, "MrpHangarUpperFront", FloorFrontArt(), StairX, StairTop, (Cy + AlcoveS) / 1000f, ShipLayer, mat));
        _light = Put(root, "MrpHangarSkyLight", LightArt(), StairArtX, StairArtY, FloorZ - 0.0022f, ShipLayer, mat);
        _beam = Put(root, "MrpHangarSkyBeam", BeamArt(), StairArtX, StairArtY, GlowZ, 0, null);
        _beam.sortingOrder = GlowOrder;
        ShineSky();
    }

    private static int FloorFrameNow => (int)(Smooth(_floorT) * (FloorFrames - 1) + 0.5f);

    private static void ShineSky()
    {
        var c = FxMath.Rgba(1f, 1f, 1f, Smooth(_floorT));
        if (_light) _light.color = c;
        if (_beam) _beam.color = c;
        if (_holeLight) _holeLight.color = c;
    }

    private static void FloorBuild()
    {
        FloorClear();
        float x = HoleX * ShipSwap.FlipX;
        var mat = FuneralHall.ShipRoomMaterial();
        _floor = FxRoot.New("MrpHangarFloorHatch", ShipLayer);
        FloorPart("MrpHangarFloorUnder", x, FloorArtZ + 0.01f, mat).sprite = UnderArt();
        _holeLight = FloorPart("MrpHangarFloorLight", x, FloorArtZ + 0.005f, mat);
        _holeLight.sprite = _underLight ? _underLight : _underLight = UnderCut(LightArt());
        _floorSr = FloorPart("MrpHangarFloorArt", x, FloorArtZ, mat);
        FloorPart("MrpHangarFloorFront", x, (HoleY + FrontY + BodyLift) / 1000f, mat).sprite = FloorFrontArt();
        var solid = FxRoot.New("MrpAnnexBoundary", ShipLayer, _floor.transform);
        float n = HoleY + 0.08f, s = LineY - 0.32f;
        WorldEdge(solid, x - InnerHalf, n, x - InnerHalf, s, x + InnerHalf, s, x + InnerHalf, n, x + OuterHalf, n, x + OuterHalf, s, x - OuterHalf, s, x - OuterHalf, n, x - InnerHalf, n);
        _floorGate = FxRoot.New("MrpAnnexBoundary", ShipLayer, _floor.transform);
        WorldEdge(_floorGate, x - InnerHalf, n, x + InnerHalf, n);
        ShowFloor();
    }

    private static SpriteRenderer FloorPart(string name, float x, float z, Material mat)
    {
        var go = FxRoot.New(name, ShipLayer, _floor.transform);
        go.transform.position = FxMath.V3(x, HoleY, z);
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
        if (_floor) Object.Destroy(_floor);
        _floor = null;
        _floorSr = null;
        _floorGate = null;
        _floorOpen = false;
        _floorT = 0f;
        _floorFrame = -1;
        FloorSight.Hide();
    }

    private static void FloorTick()
    {
        if (!_floorSr || _floorT >= 1f) return;
        if (!_floorOpen)
        {
            if (++_lookTick % LookEvery != 0 || !SomeoneNear()) return;
            _floorOpen = true;
            if (LocalInside) Hearing.Self("noise_flt_gate_open", 0.35f, 1.1f);
            else Hearing.At("noise_flt_gate_open", HoleX * ShipSwap.FlipX, HoleY - 0.7f, 8f, 0.45f, pitch: 1.1f);
        }
        _floorT = FxMath.Min(1f, _floorT + Time.fixedDeltaTime / FloorSec);
        ShowFloor();
        if (_floorT < 0.6f || !_floorGate) return;
        Object.Destroy(_floorGate);
        _floorGate = null;
    }

    private static void ShowFloor()
    {
        ShineSky();
        int f = FloorFrameNow;
        if (f == _floorFrame) return;
        _floorFrame = f;
        var art = FloorArt()?[f];
        _floorSr.sprite = art;
        if (_upSr) _upSr.sprite = art;
    }

    private static bool SomeoneNear()
    {
        float hx = HoleX * ShipSwap.FlipX, hy = HoleY;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || !p.Data || p.Data.IsDead) continue;
            Vector2 at = p.GetTruePosition();
            float dx = at.x - hx, dy = at.y - hy;
            if (dx * dx + dy * dy < NearHole * NearHole) return true;
            if (at.x > Cx + DownX - StairHalf - NearStair && at.x < Cx + StairX + 1f && at.y > Cy + LandS - 0.5f && at.y < Cy + B + NearStair) return true;
        }
        return false;
    }

    // LateUpdate: 自分が倉庫の側の段のどこにいるかで、床の下の見える範囲を決める。格納庫の側では本物のカメラがそのまま下の階を写している
    internal static void LateTick()
    {
        if (!_open) return;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || _floorT <= 0f || !Annex.Open || MeetingHud.Instance || ExileController.Instance || RewindPlayback.Active || DefeatFilm.On || RetreatFilm.On) { FloorSight.Hide(); return; }
        Vector2 at = lp.GetTruePosition();
        float hx = HoleX * ShipSwap.FlipX;
        if (LocalInside)
        {
            // 境目の近くにいる間は、引き返した時のためにカメラを残しておく
            if (FxMath.Abs(at.x - Cx - StairX) > WarmReach || FxMath.Abs(at.y - Cy - StairLine) > WarmReach) FloorSight.Hide();
            else FloorSight.Rest();
            return;
        }
        if (FxMath.Abs(at.x - hx) > WarmReach || at.y > HoleY + WarmReach || at.y < LineY - 0.4f) { FloorSight.Hide(); return; }
        float t = FxMath.Abs(at.x - hx) < InnerHalf ? (HoleY - at.y) / (HoleY - LineY) : 0f;
        if (t <= 0f) { FloorSight.Rest(); return; }
        FloorSight.Draw(new Rect(hx - FloorHalf, HoleY - FloorLong, FloorHalf * 2f, FloorLong), at, t, FxMath.V2(Cx + StairX - hx, Cy + StairTop - HoleY));
    }
}
