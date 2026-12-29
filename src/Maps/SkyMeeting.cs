using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の会議室 (大広間)。円卓の真ん中を緊急ボタンにし、試合の始めと会議の後に人が並ぶ所を円卓の周りへ移す。
// 本編の緊急ボタンの台と同じ部品なので、残り回数・サボタージュ中は押せない決まり・機器の設定は元の船と同じに働く
internal static class SkyMeeting
{
    private const float Reach = 2.1f; // 円卓の横 (真ん中から 1.6) や斜め前に立っても届く

    private static ShipStatus _ship;
    private static Vector2 _initial, _meeting, _meeting2;
    private static float _radius, _x, _y, _ring;

    // b <円卓の真ん中の x> <y> <人が並ぶ輪の半径>
    internal static void Set(float x, float y, float ring) { _x = x; _y = y; _ring = ring; }

    internal static void Begin(GameObject root, ShipStatus ship)
    {
        if (_ring <= 0f) return;
        _ship = ship;
        _initial = ship.InitialSpawnCenter;
        _meeting = ship.MeetingSpawnCenter;
        _meeting2 = ship.MeetingSpawnCenter2;
        _radius = ship.SpawnRadius;
        ship.InitialSpawnCenter = ship.MeetingSpawnCenter = ship.MeetingSpawnCenter2 = FxMath.V2(_x, _y);
        ship.SpawnRadius = _ring;

        SystemConsole src = null;
        foreach (var c in ship.GetComponentsInChildren<SystemConsole>(true))
            if (c && c.MinigamePrefab && c.MinigamePrefab.TryCast<EmergencyMinigame>()) { src = c; break; }
        if (!src) { Plugin.Logger.LogWarning("[SkyMeeting] no emergency console"); return; }
        var go = new GameObject("SkyMeeting") { layer = src.gameObject.layer };
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3(_x, _y, 0f);
        var hit = go.AddComponent<CircleCollider2D>();
        hit.isTrigger = true;
        hit.radius = 0.5f;
        var con = go.AddComponent<SystemConsole>();
        con.Image = go.AddComponent<SpriteRenderer>(); // ボタンの絵は円卓に描いてある
        if (src.Image && src.Image.sharedMaterial) con.Image.sharedMaterial = src.Image.sharedMaterial;
        con.useIcon = src.useIcon;
        con.usableDistance = Reach;
        con.MinigamePrefab = src.MinigamePrefab;
    }

    internal static void Clear()
    {
        if (_ship)
        {
            _ship.InitialSpawnCenter = _initial;
            _ship.MeetingSpawnCenter = _meeting;
            _ship.MeetingSpawnCenter2 = _meeting2;
            _ship.SpawnRadius = _radius;
        }
        _ship = null;
        _ring = 0f;
    }
}
