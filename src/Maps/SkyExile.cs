using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の追放の画面。船の外へ出た人が、星を背に流れていく。
// 本編 (スケルド) の追放の部品をそのまま使い、黒い背景と流れる星だけを、船の外の空と星の絵に替える。
// 文字の位置と出方・回る人・音は本編のまま
internal static class SkyExile
{
    private const float ViewH = 6.2f; // 画面の高さ (6) より少し大きく敷く
    private const int ArtH = 808;
    private const float BackZ = 4.5f; // 黒い板 (5) より手前・人 (2.1) より奥

    private static ShipStatus _ship;
    private static ExileController _old, _model;
    private static Sprite _art;

    internal static void Begin(GameObject root, ShipStatus ship)
    {
        var src = ship.ExileCutscenePrefab;
        if (!src || !src.TryCast<SkeldExileController>()) { Plugin.Logger.LogWarning("[SkyExile] unknown exile prefab"); return; } // 知らない作りの船では本編のまま出す
        _art = ButtonIcons.Decode("MapArt", "ath_tsuihou", ArtH / ViewH, FxMath.V2(0.5f, 0.5f), "jpg", true);
        if (!_art) return;
        // 隠した入れ物の中へ複製して替えておく。会議の終わりに、本編がこれを元に画面を作る
        var box = new GameObject("SkyExileModel");
        box.SetActive(false);
        box.transform.SetParent(root.transform, false);
        var a = Object.Instantiate(src, box.transform);
        var full = a.transform.Find("Fullscreen");
        var stars = a.transform.Find("Stars");
        if (!full || !full.TryGetComponent<SpriteRenderer>(out var black)) { Plugin.Logger.LogWarning("[SkyExile] unknown exile parts"); Object.Destroy(box); Drop(); return; }
        if (stars) stars.gameObject.SetActive(false);
        var go = new GameObject("SkyExileBack") { layer = full.gameObject.layer };
        go.transform.SetParent(a.transform, false);
        go.transform.localPosition = FxMath.V3(0f, 0f, BackZ);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = _art;
        sr.sharedMaterial = black.sharedMaterial;
        _ship = ship;
        _old = src;
        _model = a;
        ship.ExileCutscenePrefab = a;
    }

    internal static void Clear()
    {
        if (_ship && _model) _ship.ExileCutscenePrefab = _old; // 複製は船の入れ物ごと消える
        _ship = null;
        _old = _model = null;
        Drop();
    }

    private static void Drop()
    {
        SkyMeeting.Drop(_art);
        _art = null;
    }

    internal static string Describe() => "exile=" + (_model ? "sky" : "vanilla");
}
