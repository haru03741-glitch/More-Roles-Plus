using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Options;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号への入り口。
//   - 部屋: 「あそび方」の頁でアサナシオス号の札を選ぶと、部屋の設定 (MapSettings.Athanasios) が全員へ配られ、
//     スケルドの船ができた所で、全員が自分の端末に同じ間取りを組む (間取りは MOD の中にあるので、ほかに送る物は無い)。
//   - フリープレイ: 本編のマップ選びに足した札から入る。設定は変えない。
// サボタージュは大釜・停電・通信 (SkySabotage)。ほかは直す所が無いので起こせない (SabotageRules.IsOff)
internal static class SkyEntry
{
    private const int BaseMap = 0; // 土台の船 (スケルド)
    internal static bool Freeplay; // フリープレイの札を押した (船を組んだら下ろす)
    private static int _gen = -1, _dummiesUntil;

    // これから出る (今の) 船をアサナシオス号にするか
    internal static bool Wanted
    {
        get
        {
            var c = AmongUsClient.Instance;
            if (!c) return false;
            if (Athanasios.On) return true;
            if (c.NetworkMode == NetworkModes.FreePlay) return Freeplay && c.TutorialMapId == BaseMap;
            return Rules.MapRules.RandomMap ? Rules.MapPick.Sky && Possible : Chosen;
        }
    }

    // 部屋の設定で選ばれているか
    internal static bool Chosen => MapSettings.Athanasios && Possible;

    // 土台の船とモードが合っているか
    private static bool Possible
    {
        get
        {
            var o = GameOptionsManager.Instance?.CurrentGameOptions;
            return o != null && o.MapId == BaseMap && GameModeSwitch.IsNormal;
        }
    }

    // FixedUpdate: 船ができて自分の体が出たら組む (1 つの船につき 1 回)
    internal static void Tick()
    {
        TickWarm();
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
        Freeplay = _held = false;
        ButtonIcons.DropWarm();
        if (alone) _dummiesUntil = 250;
        else
            // 全員の端末で同じ順に櫓広場へ並べる (本編の始まりと同じ並べ方・位置は送らない)
            foreach (var p in PlayerControl.AllPlayerControls)
                if (p && p.Data != null) ship.SpawnPlayer(p, GameData.Instance.PlayerCount, true);
        Plugin.Logger.LogInfo($"[SkyEntry] opened in {System.Environment.TickCount64 - t}ms players={PlayerControl.AllPlayerControls.Count}");
    }

    // ---- ロビーの板: 本編の設定はスケルドのままなので、マップのロゴを船の物に替える (本編が毎フレーム書き戻すので、その直後に) ----

    private static Sprite _logo;
    private static Sprite _logoWas; // 替える前のロゴ

    internal static void Board(GameStartManager start)
    {
        var image = start.MapImage;
        if (!image) return;
        bool ours = _logo && image.sprite && image.sprite.Pointer == _logo.Pointer, want = Wanted;
        if (ours == want) return;
        if (!want)
        {
            if (_logoWas) image.sprite = _logoWas;
            return;
        }
        _logoWas = image.sprite;
        if (!_logo)
        {
            // 幅を本編のロゴにそろえる
            float wide = _logoWas ? _logoWas.bounds.size.x : 3.4f;
            _logo = ButtonIcons.Decode("Icons", "map_athanasios_logo", LogoPx / wide, FxMath.V2(0.5f, 0.5f));
        }
        if (_logo) image.sprite = _logo;
    }

    private const float LogoPx = 337f;

    // ---- 開始の数えの間に、大きな絵を先に用意する ----
    // 展開と圧縮は裏の作業 (PackedArt)。ここでは出来た物から、1 フレームに少しずつ GPU へ渡す

    private const double WarmMs = 2.0;
    private static List<(string Name, float Ppu, string Ext)> _arts;
    private static int _warmAt;
    private static bool _asked, _held; // この数えで頼んだ・まだ捨てていない分があるかもしれない

    private static bool Counting(GameStartManager start) =>
        start && !ShipStatus.Instance && Wanted && (Net.SlowStart.Counting || start.startState == GameStartManager.StartingStates.Countdown);

    private static void TickWarm()
    {
        var start = Vanilla.StartManager;
        bool counting = Counting(start);
        if (Showing && !counting) return;
        if (!counting)
        {
            _warmAt = 0;
            _asked = false;
            // 選び直した・部屋を出た (数えを取りやめただけなら、次のために持っておく)
            if (_held && !(Wanted && AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.NotJoined)) { _held = false; ButtonIcons.DropWarm(); }
            return;
        }
        Warm();
    }

    // 大きな絵を裏で作らせ、出来た分を GPU へ渡す。全部渡し終えたら真 (試合の外で船の絵だけを見せる時は、呼ぶ側が毎フレーム呼ぶ)
    internal static bool Warm()
    {
        _arts ??= Athanasios.BigArts();
        if (!_asked)
        {
            _asked = _held = true;
            var all = new List<string>();
            foreach (var (name, _, ext) in _arts)
            {
                string res = ButtonIcons.Res("MapArt", name, ext);
                if (!ButtonIcons.IsWarm(res)) all.Add(res);
            }
            PackedArt.Start(all);
        }
        long until = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(WarmMs * 0.001 * System.Diagnostics.Stopwatch.Frequency);
        while (_warmAt < _arts.Count)
        {
            var (name, ppu, ext) = _arts[_warmAt];
            if (!PackedArt.Done(ButtonIcons.Res("MapArt", name, ext))) return false;
            ButtonIcons.Warm("MapArt", name, ppu, FxMath.V2(0f, 0f), ext);
            _warmAt++;
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= until) return _warmAt >= _arts.Count;
        }
        return true;
    }

    internal static bool Showing; // 試合の外で船の絵だけを見せる用意をしている間 (用意した絵を捨てない)

    // 見せる側が用意した絵を使い切った・やめた
    internal static void EndWarm()
    {
        Showing = false;
        if (Counting(Vanilla.StartManager)) return; // 次の試合のために用意している最中の絵は捨てない
        _asked = _held = false;
        _warmAt = 0;
        ButtonIcons.DropWarm();
    }

    // フリープレイのダミーは元の船の部屋に立っているので、アドミンとカメラに映る所へ移す
    private static readonly Vector2[] Stands = { new(-5f, 23.4f), new(-15.8f, 35.4f), new(12f, 19.2f), new(33f, -13.6f), new(0f, -26.6f), new(-17f, -25f), new(35f, 24f) };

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

[HarmonyPatch(typeof(GameStartManager), nameof(GameStartManager.Update))]
internal static class SkyEntryBoardPatch
{
    public static void Postfix(GameStartManager __instance) => SkyEntry.Board(__instance);
}

// フリープレイのマップ選びに、アサナシオス号の札を足す
[HarmonyPatch(typeof(FreeplayPopover))]
internal static class SkyEntryPopoverPatch
{
    [HarmonyPatch(nameof(FreeplayPopover.Show)), HarmonyPostfix]
    public static void Show(FreeplayPopover __instance) => SkyEntryCard.Ensure(__instance);

    // 本編の札を押した (中で呼ぶ PlayMap は畳み込まれていて、そちらへのパッチは効かない)
    [HarmonyPatch("OnMapButtonPressed"), HarmonyPrefix]
    public static void Pressed() => SkyEntry.Freeplay = false;

    internal static void Go(FreeplayPopover pop)
    {
        SkyEntry.Freeplay = true;
        pop.PlayMap(MapNames.Skeld);
    }
}

internal static class SkyEntryCard
{
    private const string Name = "MrpAthanasiosCard";
    private const float IconH = 0.5f;

    internal static void Ensure(FreeplayPopover pop)
    {
        if (!pop || !pop.content) return;
        var list = pop.buttons;
        if (list == null || list.Length == 0) return;
        var icon = SettingsPages.AthanasiosIcon();
        // 本編の札は 2 列で、最後の段だけ 1 枚が真ん中にある。その札を左へ寄せて、空いた右に並べる
        FreeplayPopoverButton last = null;
        float left = float.MaxValue, right = float.MinValue;
        foreach (var b in list)
        {
            if (!b) continue;
            var p = b.transform.localPosition;
            if (!last || p.y < last.transform.localPosition.y) last = b;
            if (p.x < left) left = p.x;
            if (p.x > right) right = p.x;
        }
        if (!last || !icon) return;
        var parent = last.transform.parent;
        if (parent.Find(Name)) return;
        var at = last.transform.localPosition;
        last.transform.localPosition = new Vector3(left, at.y, at.z);
        var go = Object.Instantiate(last.gameObject, parent);
        go.name = Name;
        go.transform.localPosition = new Vector3(right, at.y, at.z);
        var old = go.GetComponent<FreeplayPopoverButton>();
        var button = old.button;
        Object.DestroyImmediate(old);

        var logo = go.GetComponent<SpriteRenderer>();
        if (logo) logo.sprite = null;
        var art = new GameObject("icon") { layer = go.layer };
        art.transform.SetParent(go.transform, false);
        art.transform.localPosition = new Vector3(-0.82f, 0f, -0.1f);
        float k = IconH / icon.bounds.size.y;
        art.transform.localScale = new Vector3(k, k, 1f);
        art.AddComponent<SpriteRenderer>().sprite = icon;
        TextMeshPro like = null;
        foreach (var t in Object.FindObjectsOfType<TextMeshPro>()) if (t && t.isActiveAndEnabled) { like = t; break; }
        if (like)
        {
            var word = new GameObject("name") { layer = go.layer }.AddComponent<TextMeshPro>();
            word.transform.SetParent(go.transform, false);
            word.transform.localPosition = new Vector3(0.27f, 0f, -0.1f);
            word.rectTransform.sizeDelta = new Vector2(1.6f, 0.5f);
            word.font = like.font;
            word.text = new Text("Map.Athanasios");
            word.enableWordWrapping = false;
            word.enableAutoSizing = true;
            word.fontSizeMin = 1f;
            word.fontSizeMax = 2.6f;
            word.fontStyle = FontStyles.Bold;
            word.alignment = TextAlignmentOptions.Center;
            word.color = new Color(1f, 0.86f, 0.62f);
        }
        button.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
        button.OnClick.AddListener((UnityAction)(() => SkyEntryPopoverPatch.Go(pop)));
    }
}
