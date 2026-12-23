using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルドの倉庫の床の昇降口。床板が南の胴へ巻き取られて開き、段を南へ下りると格納庫の階段の上へ歩いたまま出る (Annex)。
// 階の境目は両方の階段の途中にあり、そこへ近いほど画面が暗くなる (DepthFade)。
// 誰かがどちらかの階段へ近づいたら開き、戦いが終わるまで閉じない (各端末が見えている位置で決める・電文なし)
internal static partial class Hangar
{
    private const float HoleX = -2.95f, HoleY = -15.2f;  // 穴の北の縁の真ん中 (反転していないスケルドの座標)
    private const float LineY = -16.9f, LandY = -14.75f; // 階の境目 (足元)・上がりきった所
    private const float StairLine = 4.75f;               // 格納庫の側の境目 (部屋の真ん中から)
    private const float InnerHalf = 0.64f, OuterHalf = 0.84f;
    private const float FloorArtZ = 7.7f, FrontY = -1.78f; // 倉庫の床の絵 (7.76) のすぐ手前・胴の手前の縁 (穴の北の縁から)
    private const float FadeReach = 1.25f;               // 境目からこの距離で暗くなり始める
    private const float FloorSec = 1f;
    private const float NearHole = 1.9f, NearStairX = 1.6f, NearStairY = 1.6f;
    private const int LookEvery = 5;
    private const float LintelHalf = 1.05f, LintelTop = 6.05f, LintelLow = 5.17f; // 階段の出口の上の梁から壁の上まで (部屋の真ん中から)

    private static GameObject _floor, _floorGate;
    private static SpriteRenderer _floorSr;
    private static bool _floorOpen;
    private static float _floorT;
    private static int _floorFrame = -1, _lookTick;
    private static Sprite _floorFront, _lintel;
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

    private static Sprite LintelArt() => _lintel ? _lintel : _lintel = Cut(Base().texture, (StairX - LintelHalf - ViewX0) * Ppu, (ViewY1 - LintelTop) * Ppu, LintelHalf * 2f * Ppu, (LintelTop - LintelLow) * Ppu, new Vector2(0f, 1f));

    private static void FloorBuild()
    {
        FloorClear();
        float x = HoleX * ShipSwap.FlipX;
        var mat = FuneralHall.ShipRoomMaterial();
        _floor = FxRoot.New("MrpHangarFloorHatch", ShipLayer);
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
        DepthFade.Set(0f);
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
        int f = (int)(Smooth(_floorT) * (FloorFrames - 1) + 0.5f);
        if (f == _floorFrame) return;
        _floorFrame = f;
        _floorSr.sprite = FloorArt()?[f];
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
            if (FxMath.Abs(at.x - Cx - StairX) < NearStairX && at.y > Cy + StairY - NearStairY && at.y < Cy + StairLine + 1f) return true;
        }
        return false;
    }

    // 自分が階段のどこにいるかで、暗さを決める
    private static void Descend(PlayerControl lp, bool inside)
    {
        float off = FadeReach;
        if (_floorT > 0f && !MeetingHud.Instance && !DefeatFilm.On && !RetreatFilm.On)
        {
            Vector2 at = lp.GetTruePosition();
            if (inside) { if (FxMath.Abs(at.x - Cx - StairX) < StairHalf + 0.1f) off = Cy + StairLine - at.y; }
            else if (FxMath.Abs(at.x - HoleX * ShipSwap.FlipX) < InnerHalf) off = at.y - LineY;
            // 境目を越えた側にいるのは、移る直前の 1 tick か、胴の向こうの床を歩いている人
            if (off < -0.2f) off = FadeReach;
        }
        DepthFade.Set(off >= FadeReach ? 0f : Smooth(1f - FxMath.Abs(off) / FadeReach));
    }
}
