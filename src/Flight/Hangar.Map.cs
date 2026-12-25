using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// スケルドの地図に格納庫を描き足す。倉庫の下の階なので、船の外の空いた所に小さく描き、倉庫の昇降口と点線で結ぶ。
// 中にいる人の印・アドミンの人数・死体の印は、この小さな絵の上の同じ所に出る (MapPos)
internal static partial class Hangar
{
    internal const string MapLayer = "MrpHangarMap";
    private const float MapWest = 12f, MapY = -11.7f, MapK = 0.235f; // 絵の船の側の端・部屋の真ん中の高さ (船の座標)・縮み
    private const float PathY = -18.05f;    // 昇降口から来る点線が船の下を通る高さ
    private const float MapZ = -0.1f;

    private static Sprite _mapArt;
    private static GameObject _mapLayer;
    private static SpriteRenderer _mapSr, _mapBack;
    private static SpriteRenderer[] _mapDots;
    private const int Dots = 30;

    // 部屋の真ん中を置く x。シールドの右の空いた所 (反転した船では左・中の向きも裏返す)
    private static float MapX => (MapWest - WestEnd * MapK) * F;

    private static Sprite MapArt() => _mapArt ? _mapArt : _mapArt = ButtonIcons.Decode("MapArt", "hangar_map", MapPpu, new Vector2(MapPivotX, MapPivotY));

    // 格納庫の中の点を、地図に置く船の座標へ
    private static Vector2 MapPos(Vector2 p) => FxMath.V2(MapX + (p.x - Cx) * MapK, MapY + (p.y - Cy) * MapK);

    internal static void OnMapShown(MapBehaviour map)
    {
        var ship = ShipStatus.Instance;
        if (!_open || !map || !map.HerePoint || !ship || Roles.ArchitectPlan.InHall) // 会場の床を映す設計図には船の側の小さな絵を重ねない
        {
            if (_mapLayer) _mapLayer.SetActive(false);
            return;
        }
        var parent = map.HerePoint.transform.parent;
        if (!_mapLayer || _mapLayer.transform.parent != parent) BuildMap(map, parent);
        _mapLayer.SetActive(true);
        // 反転した船では地図の側が裏返るので、絵と字だけ表へ戻す
        float scale = ship.MapScale > 0f ? ship.MapScale : 1f, sign = ship.transform.localScale.x < 0f ? -1f : 1f;
        float face = parent.lossyScale.x < 0f ? -1f : 1f;
        var t = _mapLayer.transform;
        t.localPosition = FxMath.V3(MapX * sign / scale, MapY / scale, MapZ);
        t.localScale = FxMath.V3(face / scale, 1f / scale, 1f);
        CountHere(map.countOverlay);
        MapTint();
        // 倉庫の昇降口から船の下を回って階段まで、同じ間で点を打つ
        float x0 = Stairs[0].HoleX - MapX, y0 = Stairs[0].LineY - MapY, y1 = PathY - MapY, x2 = (StairX + DownX) * 0.5f * MapK * F, y3 = (AlcoveS - 0.8f) * MapK;
        float a = y0 - y1, b = FxMath.Abs(x2 - x0), step = (a + b + y3 - y1) / (Dots - 1), dir = x2 > x0 ? 1f : -1f;
        for (int i = 0; i < Dots; i++)
        {
            float d = i * step;
            var at = d < a ? FxMath.V3(x0, y0 - d, -0.01f) : d < a + b ? FxMath.V3(x0 + dir * (d - a), y1, -0.01f) : FxMath.V3(x2, y1 + d - a - b, -0.01f);
            _mapDots[i].transform.localPosition = at;
        }
    }

    private static void BuildMap(MapBehaviour map, Transform parent)
    {
        if (_mapLayer) Object.Destroy(_mapLayer);
        int layer = map.gameObject.layer;
        _mapLayer = new GameObject(MapLayer) { layer = layer };
        var root = _mapLayer.transform;
        root.SetParent(parent, false);
        var bg = map.transform.Find("Background");
        _mapBack = bg ? bg.GetComponent<SpriteRenderer>() : null;
        _mapSr = MapPart(root, "art", MapArt(), MapK, layer);
        _mapSr.transform.localScale = FxMath.V3(MapK * F, MapK, 1f);
        if (_mapBack) _mapSr.sharedMaterial = _mapBack.sharedMaterial;
        if (!_soft) _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpHangarSoft");
        _mapDots = new SpriteRenderer[Dots];
        for (int i = 0; i < Dots; i++) _mapDots[i] = MapPart(root, "dot", _soft, 0.42f / _soft.bounds.size.x, layer);

        // 部屋の名前 = 地図の部屋の名前の字を写す
        TMPro.TextMeshPro src = null;
        foreach (var tx in map.GetComponentsInChildren<TMPro.TextMeshPro>(true))
            if (tx.GetComponent<TextTranslatorTMP>() && tx.transform.parent && tx.transform.parent.name.Contains("Room")) { src = tx; break; }
        if (src)
        {
            var name = Object.Instantiate(src, root);
            name.name = "name";
            var tr = name.GetComponent<TextTranslatorTMP>();
            if (tr) Object.DestroyImmediate(tr);
            name.text = AnnexPlaces.NameOf(AnnexPlaces.Hangar);
            var ls = src.transform.lossyScale;
            float up = (ShipStatus.Instance.MapScale > 0f ? ShipStatus.Instance.MapScale : 1f) / parent.lossyScale.y;
            name.transform.localScale = FxMath.V3(FxMath.Abs(ls.x) * up, FxMath.Abs(ls.y) * up, 1f);
            name.transform.localPosition = FxMath.V3((L + SplitX) * 0.5f * MapK * F, -7f * MapK, -0.5f);
            name.gameObject.SetActive(true);
        }
        BuildCount(map, root, layer);
    }

    private static SpriteRenderer MapPart(Transform root, string name, Sprite sp, float scale, int layer)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(root, false);
        go.transform.localScale = FxMath.V3(scale, scale, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        return sr;
    }

    private static CounterArea _count;
    private static Il2CppReferenceArray<CounterArea> _areas, _areasPlus;

    // 空間が片付いている間 (会議など) は置き場を外す (本編が見つからない部屋を探し続けないように)
    private static void CountHere(MapCountOverlay overlay)
    {
        if (!overlay || !_count) return;
        bool on = AnnexPlaces.Counts(AnnexPlaces.Hangar);
        if (!on) _count.UpdateCount(0);
        overlay.CountAreas = on ? _areasPlus : _areas;
    }

    // アドミンの人数の置き場を作る (人数は本編が部屋の範囲から数える)
    private static void BuildCount(MapBehaviour map, Transform root, int layer)
    {
        _count = null;
        var overlay = map.countOverlay;
        var old = overlay ? overlay.CountAreas : null;
        if (old == null || old.Length == 0) return;
        var like = old[0];
        var go = new GameObject("count") { layer = layer };
        go.transform.SetParent(root, false);
        go.transform.localPosition = FxMath.V3((L + SplitX) * 0.5f * MapK * F, 0.5f * MapK, -1f);
        var area = go.AddComponent<CounterArea>();
        area.RoomType = AnnexPlaces.Hangar;
        area.pool = like.pool;
        area.XOffset = like.XOffset;
        area.YOffset = like.YOffset;
        area.MaxWidth = 5;
        area.MaxColumns = like.MaxColumns;
        var all = new Il2CppReferenceArray<CounterArea>((long)(old.Length + 1));
        for (int i = 0; i < old.Length; i++) all[i] = old[i];
        all[old.Length] = area;
        _areas = old;
        _areasPlus = all;
        _count = area;
    }

    // 色 (普段は青・サボタージュは赤・アドミンは緑) と明滅を本編の地図に揃える
    internal static void MapTint()
    {
        if (!_mapLayer || !_mapSr || !_mapBack || !_mapLayer.activeSelf) return;
        var c = _mapBack.color;
        if (_mapSr.color != c) _mapSr.color = c;
    }
}

[HarmonyPatch(typeof(MapBehaviour), nameof(MapBehaviour.Show))]
internal static class HangarMapPatch
{
    [HarmonyPriority(Priority.Last)]
    public static void Postfix(MapBehaviour __instance) => Hangar.OnMapShown(__instance);
}

[HarmonyPatch(typeof(MapBehaviour), nameof(MapBehaviour.FixedUpdate))]
internal static class HangarMapTintPatch
{
    public static void Postfix() => Hangar.MapTint();
}
