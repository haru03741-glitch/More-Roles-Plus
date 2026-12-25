using System;
using System.Collections.Generic;
using MoreRolesPlus.Options;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Menu;

// 着せ替え画面 (ロビーのノートパソコン) のタブの並びの右端 (エモートのタブの右) に「MRP」のタブを足す。
// MRP だけの帽子 2 つの枠とバイザー 1 つの枠に、作ってくださった方の絵を入れる (札と右の品名に作者の名前を出す)。
// 上の枠を押して選び、下の一覧から入れる物を押す。入れている物をもう 1 度押すと外す
internal static class MrpCosTab
{
    private const string TabName = "MrpCosmeticsTab";
    private const string AfterTab = "MrpEmotesTab";

    private static readonly List<int> Slots = new();
    private static readonly List<int> ContentSlots = new();
    private static PlayerCustomizationMenu _menu;
    private static GameObject _panel;
    private static SpriteRenderer _tabBg;
    private static bool _open;
    private static (bool On, Color C) _sel, _unsel;
    private static int _slot; // 0 = 帽子 1・1 = 帽子 2・2 = バイザー・3 = 背中 (着てよい物がある人だけ)
    private static int _seen = -1;

    private static InventoryGrid _grid;

    // FixedUpdate から (エモートのタブの後)
    internal static void Tick()
    {
        try
        {
            var menu = PlayerCustomizationMenu.Instance;
            if (!menu)
            {
                if (_menu != null) Forget();
                return;
            }
            if (_menu != menu)
            {
                if (!Build(menu)) return; // エモートのタブがまだ無い: 次の回に
                _menu = menu;
            }
            if (_open && _seen != MrpCosmetics.Version) Rebuild();
        }
        catch (Exception e) { Plugin.Logger.LogError($"mrp cos tab: {e}"); }
    }

    private static void Forget()
    {
        _menu = null;
        _panel = null;
        _grid = null;
        _tabBg = null;
        _open = false;
        UiActions.Release(Slots);
        UiActions.Release(ContentSlots);
    }

    // ── タブ ─────────────────────────────────────────────────

    private static bool Build(PlayerCustomizationMenu menu)
    {
        if (menu.Tabs == null || menu.Tabs.Length == 0) return false;
        var anyTab = EmoteTab.TabRoot(menu.Tabs[menu.Tabs.Length - 1]);
        if (!anyTab) return false;
        var row = anyTab.parent;
        var prev = row.Find(AfterTab);
        if (!prev) return false;
        if (row.Find(TabName)) return true;

        var tab = UnityEngine.Object.Instantiate(prev.gameObject, row);
        tab.name = TabName;
        var lp0 = prev.localPosition;
        tab.transform.localPosition = new Vector3(lp0.x + 1f, lp0.y, lp0.z);
        var glyph = row.Find("RightGlyphContainer");
        if (glyph) glyph.localPosition += new Vector3(1f, 0f, 0f);

        // タブの絵: 恐竜の帽子 (自分の体の色で塗る)
        var icon = EmoteTab.FindDeep(tab.transform, "Icon")?.GetComponent<SpriteRenderer>();
        var item = MrpCosmetics.Find("tyrannocolor");
        var sp = MrpCosmetics.Thumb(item);
        var mat = EmoteTab.Mat(menu);
        if (icon && sp)
        {
            icon.sprite = sp;
            if (mat) icon.sharedMaterial = mat;
            var size = sp.bounds.size;
            float k = 0.62f / Mathf.Max(size.x, size.y, 0.01f);
            icon.transform.localScale = new Vector3(k, k, 1f);
            icon.transform.localPosition = new Vector3(0f, 0f, icon.transform.localPosition.z);
            PlayerMaterial.SetColors(EmoteTab.ColorId(), icon);
        }

        var bgT = EmoteTab.FindDeep(tab.transform, "Tab Background");
        _tabBg = bgT ? bgT.GetComponent<SpriteRenderer>() : null;
        var btn = bgT ? bgT.GetComponent<PassiveButton>() : null;
        if (btn)
        {
            btn.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            btn.OnClick.AddListener(UiActions.Take(Open, Slots));
        }
        _unsel = EmoteTab.Look(menu, false);
        _sel = EmoteTab.Look(menu, true);
        EmoteTab.Apply(_tabBg, _unsel);

        _grid = InventoryGrid.Create(menu, "MrpCosPanel");
        _panel = _grid?.Root;
        return true;
    }

    private static void Open()
    {
        var menu = _menu;
        if (!menu || !_panel) return;
        EmoteTab.Close();
        var sel = EmoteTab.Look(menu, true);
        if (sel.Item1 != _unsel.On || sel.Item2 != _unsel.C) _sel = sel;
        foreach (var t in menu.Tabs)
        {
            if (t.Tab) t.Tab.gameObject.SetActive(false);
            EmoteTab.Apply(EmoteTab.Bg(t), _unsel);
        }
        EmoteTab.Apply(_tabBg, _sel);
        if (menu.cubeArea) menu.cubeArea.gameObject.SetActive(false);
        if (menu.cosmicubeMenu) menu.cosmicubeMenu.gameObject.SetActive(false);
        if (menu.nameplateMaskArea) menu.nameplateMaskArea.gameObject.SetActive(false);
        if (menu.PreviewArea) menu.PreviewArea.gameObject.SetActive(true);
        EmoteTab.ResetPreview(menu);
        MrpCosmetics.PreviewVanillaHat = MrpCosmetics.PreviewVanillaVisor = false;
        _panel.SetActive(true);
        _open = true;
        if (menu.equipButton) menu.equipButton.gameObject.SetActive(false);
        if (menu.equippedText) menu.equippedText.gameObject.SetActive(false);
        Rebuild();
        if (_grid?.Scroller) _grid.Scroller.ScrollToTop();
        if (menu.swapTabSound) SoundManager.Instance.PlaySound(menu.swapTabSound, false);
    }

    // 付けるのは札を押した時なので、本編が毎フレーム出し直す「装備」「装備中」を後から隠す
    internal static void AfterUpdate(PlayerCustomizationMenu menu)
    {
        if (!_open || menu != _menu) return;
        if (menu.equipButton && menu.equipButton.gameObject.activeSelf) menu.equipButton.gameObject.SetActive(false);
        if (menu.equippedText && menu.equippedText.gameObject.activeSelf) menu.equippedText.gameObject.SetActive(false);
    }

    // 本編のタブかエモートのタブが開かれた
    internal static void Close()
    {
        if (!_open) return;
        _open = false;
        if (_panel) _panel.SetActive(false);
        EmoteTab.Apply(_tabBg, _unsel);
    }

    // ── 中身 ─────────────────────────────────────────────────

    private static MrpCosmetics.Item InSlot(int slot) => slot switch
    {
        0 => MrpCosmetics.MyHat,
        1 => MrpCosmetics.MyHat2,
        3 => MrpCosmetics.MyBack,
        4 => MrpCosmetics.MyBody,
        5 => MrpCosmetics.MyFull,
        _ => MrpCosmetics.MyVisor,
    };

    private static readonly string[] SlotKeys = { "Cos.Slot.Hat1", "Cos.Slot.Hat2", "Cos.Slot.Visor", "Cos.Slot.Back", "Cos.Slot.Body", "Cos.Slot.Full" };

    // 中身は本編の帽子のタブと同じ札とスクロール欄で: 枠の札 → 重ねる順 → 入れる物の札
    private static void Rebuild()
    {
        var menu = _menu;
        var g = _grid;
        if (g == null || !_panel || !menu) return;
        _seen = MrpCosmetics.Version;
        UiActions.Release(ContentSlots);
        g.Clear();
        if (g.Header) g.Header.text = new Text("Cos.Tab").ToString();
        int color = EmoteTab.ColorId();
        const float left = InventoryGrid.X0 - 0.46f; // 札の左端

        // 枠 (帽子 1・帽子 2・バイザー・背中・胴・全身)。背中・胴・全身は着てよい物がある人だけ
        var slots = new List<int> { 0, 1, 2 };
        if (MrpCosmetics.AnyOf(MrpCosmetics.Kind.Back)) slots.Add(3);
        if (MrpCosmetics.AnyOf(MrpCosmetics.Kind.Body)) slots.Add(4);
        if (MrpCosmetics.AnyOf(MrpCosmetics.Kind.Full)) slots.Add(5);
        // 枠が 1 段に収まらない時は、その下の段を下げる
        float down = (slots.Count - 1) / InventoryGrid.PerRow * InventoryGrid.PitchY;
        if (!slots.Contains(_slot)) _slot = 0;
        Caption(g, new Text("Cos.Slots").ToString(), left, -0.7f);
        const float slotY = -1.42f;
        for (int i = 0; i < slots.Count; i++)
        {
            int slot = slots[i];
            var item = InSlot(slot);
            var at = InventoryGrid.Cell(i, slotY);
            var chip = g.Chip("MrpSlot" + i, at, () => { _slot = slot; Rebuild(); }, ContentSlots);
            InventoryGrid.Mark(chip, false, false, slot == _slot);
            if (item != null) InventoryGrid.Picture(chip, MrpCosmetics.Thumb(item), 0.6f, -0.1f, item.Adaptive && item.Card == null, color);
            Fit(g.Text(new Text(SlotKeys[slot]).ToString(), new Vector2(at.x, at.y + 0.32f), 1.2f, TextAlignmentOptions.Center, new Vector2(0.8f, 0.2f)), 0.6f);
            InventoryGrid.Hover(chip, () => Show(item), () => Show(InSlot(_slot)), ContentSlots);
        }

        // 重ねる順 (左が奥・右が手前)。間の「入替」で隣どうしを入れ替える。名前を押すとその枠を選ぶ
        Caption(g, new Text("Cos.Order").ToString(), left, -2.15f - down);
        var order = MrpCosmetics.MyOrder;
        // 名前 3 つと「入替」2 つを札の段の幅 (5 枚分) に収める
        const float bh = 0.3f, gap = 0.06f, sw = 0.62f;
        float by = -2.52f - down;
        float nw = (InventoryGrid.PitchX * InventoryGrid.PerRow - 0.1f - sw * 2f - gap * 4f) / 3f;
        float x = left;
        for (int p = 0; p < 3; p++)
        {
            int slot = order[p];
            g.Button(menu.equipButton, "MrpOrder" + p, new Text(SlotKeys[slot]).ToString(), new Vector2(x, by), nw, bh, () => { _slot = slot; Rebuild(); }, ContentSlots);
            x += nw + gap;
            if (p == 2) break;
            int at = p;
            g.Button(menu.equipButton, "MrpSwap" + p, new Text("Cos.Swap").ToString(), new Vector2(x, by), sw, bh, () => { MrpCosmetics.Swap(at); Rebuild(); }, ContentSlots);
            x += sw + gap;
        }

        // 入れる物の一覧 (先頭は「なし」= 本編の帽子のタブの先頭と同じ空の札)
        var kind = MrpCosmetics.KindOfSlot(_slot);
        Caption(g, kind switch
        {
            MrpCosmetics.Kind.Visor => new Text("Cos.PickVisor").ToString(),
            MrpCosmetics.Kind.Back => new Text("Cos.PickBack").ToString(),
            MrpCosmetics.Kind.Body => new Text("Cos.PickBody").ToString(),
            MrpCosmetics.Kind.Full => new Text("Cos.PickFull").ToString(),
            _ => new Text("Cos.PickHat").With("n", _slot + 1).ToString(),
        }, left, -2.95f - down);
        var items = new List<MrpCosmetics.Item> { null };
        foreach (var it in MrpCosmetics.All)
            if (it.Kind == kind && MrpCosmetics.CanWear(it)) items.Add(it);
        var mine = InSlot(_slot);
        var other = _slot == 0 ? MrpCosmetics.MyHat2 : _slot == 1 ? MrpCosmetics.MyHat : null;
        float listY = -3.62f - down;
        for (int k = 0; k < items.Count; k++)
        {
            var item = items[k];
            int slot = _slot;
            var chip = g.Chip("MrpItem" + k, InventoryGrid.Cell(k, listY), () =>
            {
                MrpCosmetics.EquipSlot(slot, InSlot(slot) == item ? null : item);
                Show(item);
            }, ContentSlots);
            // 本編と同じく、着けている物は印と縁の両方 (この画面は押すとすぐ着けるので、選んでいる物 = 着けている物)
            InventoryGrid.Mark(chip, item == mine, item != null && item == other, item == mine);
            if (item != null) InventoryGrid.Picture(chip, MrpCosmetics.Thumb(item), 0.8f, 0f, item.Adaptive && item.Card == null, color);
            InventoryGrid.Hover(chip, () => Show(item), () => Show(InSlot(_slot)), ContentSlots);
        }
        g.FitScroll();
        Show(mine);
    }

    private static void Show(MrpCosmetics.Item item)
    {
        if (!_menu || !_menu.itemName) return;
        _menu.itemName.text = item == null ? new Text("Cos.Tab").ToString()
            : new Text(item.NameKey).ToString() + "  <size=70%><color=#FFD95A>" + new Text("Cos.By").With("name", item.Author).ToString() + "</color></size>";
    }

    private static void Caption(InventoryGrid g, string text, float left, float y)
    {
        var t = g.Text(text, new Vector2(left, y), 1.5f, TextAlignmentOptions.Left, new Vector2(4.7f, 0.3f));
        t.rectTransform.pivot = new Vector2(0f, 0.5f);
        Fit(t, 0.8f);
    }

    // 入りきらない長い字は小さくして収める
    private static TextMeshPro Fit(TextMeshPro t, float min)
    {
        t.enableAutoSizing = true;
        t.fontSizeMax = t.fontSize;
        t.fontSizeMin = min;
        return t;
    }

    // 確認用: MRP のタブを開く
    internal static void Test() => Open();

    internal static string Describe() => $"costab menu={(bool)_menu} panel={(bool)_panel} open={_open} slot={_slot}";
}

[HarmonyLib.HarmonyPatch(typeof(PlayerCustomizationMenu), nameof(PlayerCustomizationMenu.Update))]
internal static class MrpCosTabUpdatePatch
{
    public static void Postfix(PlayerCustomizationMenu __instance) => MrpCosTab.AfterUpdate(__instance);
}

[HarmonyLib.HarmonyPatch(typeof(PlayerCustomizationMenu), nameof(PlayerCustomizationMenu.OpenTab))]
internal static class MrpCosTabOpenTabPatch
{
    public static void Prefix() => MrpCosTab.Close();
}
