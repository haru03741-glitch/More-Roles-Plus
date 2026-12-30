using HarmonyLib;
using MoreRolesPlus.Options;
using MoreRolesPlus.Roles;
using UnityEngine;
using UnityEngine.Events;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号への入り口。
//   - 部屋: 「あそび方」の頁でアサナシオス号の札を選ぶと、部屋の設定 (MapSettings.Athanasios) が全員へ配られ、
//     スケルドの船ができた所で、全員が自分の端末に同じ間取りを組む (間取りは MOD の中にあるので、ほかに送る物は無い)。
//   - フリープレイ: 本編のマップ選びに足した札から入る。設定は変えない。
// タスクとサボタージュを直す所はまだ無いので、サボタージュは起こせないようにしてある (SabotageRules.IsOff)
internal static class SkyEntry
{
    private const int BaseMap = 0; // 土台の船 (スケルド)
    internal static bool Freeplay; // フリープレイの札から入った
    private static int _gen = -1, _dummiesUntil;

    // これから出る (今の) 船をアサナシオス号にするか
    internal static bool Wanted
    {
        get
        {
            var c = AmongUsClient.Instance;
            if (!c) return false;
            if (c.NetworkMode == NetworkModes.FreePlay) return Freeplay && c.TutorialMapId == BaseMap;
            return Chosen && !Rules.MapRules.RandomMap && GameModeSwitch.IsNormal;
        }
    }

    // 部屋の設定で選ばれているか
    internal static bool Chosen
    {
        get
        {
            var o = GameOptionsManager.Instance?.CurrentGameOptions;
            return MapSettings.Athanasios && o != null && o.MapId == BaseMap;
        }
    }

    // FixedUpdate: 船ができて自分の体が出たら組む (1 つの船につき 1 回)
    internal static void Tick()
    {
        if (_dummiesUntil > 0 && --_dummiesUntil % 10 == 0) PlaceDummies();
        int gen = Terrain.GameClock.ShipGen;
        if (_gen == gen) return;
        var ship = ShipStatus.Instance;
        if (!ship || !PlayerControl.LocalPlayer || !Vanilla.Hud || Flight.ShipSwap.Active) return;
        _gen = gen;
        if (!Wanted || Athanasios.On) return;
        bool alone = AmongUsClient.Instance.NetworkMode == NetworkModes.FreePlay;
        long t = System.Environment.TickCount64;
        if (!Athanasios.Open(place: alone)) return;
        if (alone) _dummiesUntil = 250;
        else
            // 全員の端末で同じ順に円卓の周りへ並べる (本編の始まりと同じ並べ方・位置は送らない)
            foreach (var p in PlayerControl.AllPlayerControls)
                if (p && p.Data != null) ship.SpawnPlayer(p, GameData.Instance.PlayerCount, true);
        Plugin.Logger.LogInfo($"[SkyEntry] opened in {System.Environment.TickCount64 - t}ms players={PlayerControl.AllPlayerControls.Count}");
    }

    // フリープレイのダミーは元の船の部屋に立っているので、アドミンとカメラに映る所へ移す
    private static readonly Vector2[] Stands = { new(-5f, 23.4f), new(-15.8f, 35.4f), new(12f, 19.2f), new(33f, -16f), new(0f, -26.6f), new(-17f, -25f), new(35f, 24f) };

    private static void PlaceDummies()
    {
        if (!Athanasios.On) { _dummiesUntil = 0; return; }
        int i = 0;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || !p.isDummy) continue;
            var to = Stands[i++ % Stands.Length];
            var at = p.GetTruePosition();
            float dx = at.x - to.x, dy = at.y - to.y;
            if (dx * dx + dy * dy > 1f) p.NetTransform.SnapTo(to);
        }
    }
}

// フリープレイのマップ選びに、アサナシオス号の札を足す
[HarmonyPatch(typeof(FreeplayPopover))]
internal static class SkyEntryPopoverPatch
{
    private static bool _ours;

    [HarmonyPatch(nameof(FreeplayPopover.Show)), HarmonyPostfix]
    public static void Show(FreeplayPopover __instance) => SkyEntryCard.Ensure(__instance);

    [HarmonyPatch("PlayMap"), HarmonyPrefix]
    public static void Play()
    {
        SkyEntry.Freeplay = _ours;
        _ours = false;
    }

    internal static void Go(FreeplayPopover pop)
    {
        _ours = true;
        pop.PlayMap(MapNames.Skeld);
    }
}

internal static class SkyEntryCard
{
    private const string Name = "MrpAthanasiosCard";

    internal static void Ensure(FreeplayPopover pop)
    {
        if (!pop || !pop.content) return;
        var list = pop.buttons;
        if (list == null || list.Length == 0 || !list[0]) return;
        var parent = list[0].transform.parent;
        if (parent.Find(Name)) return;
        var icon = SettingsPages.AthanasiosIcon();
        if (!icon) return;
        // 本編の札は横 1 列・縦何段かに並ぶ。一番下の段の続きに、同じ大きさで置く
        float low = float.MaxValue, minX = float.MaxValue, maxX = float.MinValue;
        foreach (var b in list)
        {
            if (!b) continue;
            var p = b.transform.localPosition;
            if (p.y < low) low = p.y;
            if (p.x < minX) minX = p.x;
            if (p.x > maxX) maxX = p.x;
        }
        var src = list[0];
        var go = Object.Instantiate(src.gameObject, parent);
        go.name = Name;
        var old = go.GetComponent<FreeplayPopoverButton>();
        var button = old.button;
        Object.DestroyImmediate(old);
        var size = src.Size;
        go.transform.localPosition = new Vector3((minX + maxX) * 0.5f, low - size.y * 1.12f, src.transform.localPosition.z);
        foreach (var sr in go.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (!sr.sprite) continue;
            if (sr.gameObject != go && sr.sprite.bounds.size.x < 0.5f) continue;
            Plugin.Logger.LogInfo($"[SkyEntry] card part {sr.name} {sr.sprite.name} {sr.sprite.bounds.size}");
        }
        button.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
        button.OnClick.AddListener((UnityAction)(() => SkyEntryPopoverPatch.Go(pop)));
    }
}
