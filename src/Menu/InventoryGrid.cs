using System;
using System.Collections.Generic;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Menu;

// 持ち物の画面の MRP のタブの中身を、本編の帽子のタブと同じ見た目で並べる入れ物。
// 本編の帽子のタブ (見出し・スクロール欄・切り抜き・スクロールバー) を写し、札は本編の札のひな形 (ColorChip) から作る。
// 中身はすべてスクロール欄の中に置き、作り直す時はまとめて捨てる
internal sealed class InventoryGrid
{
    // 本編の帽子のタブの並べ方 (実測: 1 段 5 つ・横 0.925・縦 1・札の大きさ 0.9・最初の札は (-1, -1))
    internal const float X0 = -1f, PitchX = 0.925f, PitchY = 1f, ChipScale = 0.9f;
    internal const int PerRow = 5;
    private const float ChipHalf = 0.5f; // 札の中心から下端まで (札の大きさ 0.9 で)

    internal GameObject Root { get; private set; }
    internal TextMeshPro Header { get; private set; }
    internal Scroller Scroller { get; private set; }
    private Collider2D _hitbox;
    private ColorChip _prefab;
    private float _lowest;

    internal static InventoryGrid Create(PlayerCustomizationMenu menu, string name)
    {
        HatsTab hats = null;
        foreach (var t in menu.Tabs)
        {
            var h = t != null && t.Tab ? t.Tab.TryCast<HatsTab>() : null;
            if (h != null) { hats = h; break; }
        }
        if (hats == null || !hats.ColorTabPrefab || !hats.scroller)
        {
            Plugin.Logger.LogWarning("inventory grid: no hats tab to copy");
            return null;
        }
        var parent = hats.transform.parent;
        // 写した本編のタブの部品が動き出す (Awake・OnEnable) 前に外すため、切った入れ物の中で写す
        var hold = new GameObject("MrpHold");
        hold.SetActive(false);
        hold.transform.SetParent(parent, false);
        var go = Object.Instantiate(hats.gameObject, hold.transform);
        go.name = name;
        go.transform.localPosition = hats.transform.localPosition;
        var tab = go.GetComponent<HatsTab>();
        var g = new InventoryGrid { Root = go, _prefab = hats.ColorTabPrefab };
        g.Scroller = tab ? tab.scroller : go.GetComponentInChildren<Scroller>(true);
        if (tab) Object.DestroyImmediate(tab);
        foreach (var tr in go.GetComponentsInChildren<TextTranslatorTMP>(true)) Object.DestroyImmediate(tr);
        if (g.Scroller)
        {
            var inner = g.Scroller.Inner;
            for (int i = inner.childCount - 1; i >= 0; i--) Object.DestroyImmediate(inner.GetChild(i).gameObject);
            g._hitbox = g.Scroller.Hitbox;
            foreach (var t in go.GetComponentsInChildren<TextMeshPro>(true))
            {
                if (t.transform.IsChildOf(g.Scroller.transform)) continue;
                g.Header = t;
                break;
            }
        }
        if (!g.Scroller || !g.Header)
        {
            Plugin.Logger.LogWarning($"inventory grid: hats tab layout changed (scroller={(bool)g.Scroller} header={(bool)g.Header})");
            Object.Destroy(hold);
            return null;
        }
        go.SetActive(false);
        go.transform.SetParent(parent, false);
        Object.Destroy(hold);
        return g;
    }

    // 中身を捨てる (Destroy は遅れるので、先に外してから)。スクロールの位置はそのまま
    internal void Clear()
    {
        var inner = Scroller ? Scroller.Inner : null;
        if (!inner) return;
        for (int i = inner.childCount - 1; i >= 0; i--)
        {
            var c = inner.GetChild(i).gameObject;
            c.transform.SetParent(null, false);
            Object.Destroy(c);
        }
        _lowest = 0f;
    }

    // n 番目の札の置き場 (top = 1 段目の札の中心の高さ)
    internal static Vector2 Cell(int n, float top) => new(X0 + n % PerRow * PitchX, top - n / PerRow * PitchY);

    // 本編の札を 1 枚 (中の帽子の絵は隠す)
    internal ColorChip Chip(string name, Vector2 pos, Action click, List<int> slots)
    {
        var chip = Object.Instantiate(_prefab, Scroller.Inner);
        chip.name = name;
        chip.transform.localPosition = new Vector3(pos.x, pos.y, -1f);
        chip.transform.localScale = new Vector3(ChipScale, ChipScale, 1f);
        if (chip.Inner) chip.Inner.gameObject.SetActive(false);
        Mark(chip, false, false, false);
        var pb = chip.Button;
        if (pb)
        {
            pb.ClickMask = _hitbox;
            pb.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            pb.OnClick.AddListener(UiActions.Take(click, slots));
        }
        ScrollView.Masked(chip.transform);
        Low(pos.y - ChipHalf);
        return chip;
    }

    // 札の印: equipped = 着けている (本編の印と覆い)・inUse = 別の枠で着けている (覆いだけ)・selected = 選んでいる (本編の縁)。
    // 本編の札は「着けている」と「使っている」が同じ部品なので、印 (CheckMark) の有無で分ける
    internal static void Mark(ColorChip chip, bool equipped, bool inUse, bool selected)
    {
        var eq = chip.PlayerEquippedForeground;
        var iu = chip.InUseForeground;
        if (eq) eq.SetActive(equipped || (inUse && iu == eq));
        if (iu && iu != eq) iu.SetActive(inUse && !equipped);
        var check = eq ? eq.transform.Find("CheckMark") : null;
        if (check) check.gameObject.SetActive(equipped);
        if (chip.SelectionHighlight) chip.SelectionHighlight.gameObject.SetActive(selected);
    }

    // 指が乗った時・離れた時
    internal static void Hover(ColorChip chip, Action over, Action outA, List<int> slots)
    {
        var pb = chip.Button;
        if (!pb) return;
        pb.OnMouseOver ??= new UnityEngine.Events.UnityEvent();
        pb.OnMouseOut ??= new UnityEngine.Events.UnityEvent();
        pb.OnMouseOver.AddListener(UiActions.Take(over, slots));
        pb.OnMouseOut.AddListener(UiActions.Take(outA, slots));
    }

    // 札の中の絵 (box = 札の中で収める大きさ・人の色で塗る物は人の色の材質で)
    internal static void Picture(ColorChip chip, Sprite sp, float box, float y, bool adaptive, int colorId)
    {
        if (!sp) return;
        var bg = chip.transform.Find("Background")?.GetComponent<SpriteRenderer>();
        var go = new GameObject("Picture") { layer = chip.gameObject.layer };
        go.transform.SetParent(chip.transform, false);
        var size = sp.bounds.size;
        float s = box / Mathf.Max(size.x, size.y, 0.01f);
        go.transform.localPosition = new Vector3(0f, y, -2f);
        go.transform.localScale = new Vector3(s, s, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.sortingOrder = bg ? bg.sortingOrder : 0;
        sr.maskInteraction = SpriteMaskInteraction.VisibleInsideMask;
        if (!adaptive) return;
        var mat = HatManager.InstanceExists ? HatManager.Instance.MaskedPlayerMaterial : null;
        if (mat) sr.sharedMaterial = mat;
        PlayerMaterial.SetColors(colorId, sr);
    }

    // スクロール欄の中の字 (見出しと同じ書体・白)
    internal TextMeshPro Text(string s, Vector2 pos, float size, TextAlignmentOptions align, Vector2 box)
    {
        var t = EmoteTab.Label(Header, Scroller.Inner, s, new Vector3(pos.x, pos.y, -3f), size, align, box);
        t.color = Color.white;
        ScrollView.Masked(t.transform);
        Low(pos.y - box.y / 2f);
        return t;
    }

    // 本編の「装備」のボタンを写した小さいボタン (高さ h・幅 w に。板は伸ばせる絵なので縦横の比は変えずに幅だけ変える)
    internal GameObject Button(GameObject proto, string name, string label, Vector2 pos, float w, float h, Action click, List<int> slots)
    {
        var go = Object.Instantiate(proto, Scroller.Inner);
        go.name = name;
        foreach (var tr in go.GetComponentsInChildren<TextTranslatorTMP>(true)) Object.DestroyImmediate(tr);
        go.SetActive(true);
        var box = go.GetComponent<BoxCollider2D>();
        float k = box ? h / Mathf.Max(box.size.y, 0.01f) : 0.3f;
        float localW = w / k;
        if (box) box.size = new Vector2(localW, box.size.y);
        foreach (var sr in go.GetComponentsInChildren<SpriteRenderer>(true))
            if (sr.drawMode != SpriteDrawMode.Simple && sr.gameObject.activeSelf) sr.size = new Vector2(localW, sr.size.y);
        go.transform.localPosition = new Vector3(pos.x + w / 2f, pos.y, -1f);
        go.transform.localScale = new Vector3(k, k, 1f);
        var pb = go.GetComponent<PassiveButton>();
        if (pb)
        {
            pb.ClickMask = _hitbox;
            pb.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            pb.OnClick.AddListener(UiActions.Take(click, slots));
        }
        foreach (var t in go.GetComponentsInChildren<TextMeshPro>(true))
        {
            t.text = label;
            t.enableAutoSizing = true;
            t.fontSizeMax = t.fontSize;
            t.fontSizeMin = t.fontSize * 0.4f;
            t.rectTransform.sizeDelta = new Vector2(localW * 0.9f, t.rectTransform.sizeDelta.y);
        }
        ScrollView.Masked(go.transform);
        Low(pos.y - h / 2f);
        return go;
    }

    private void Low(float y) => _lowest = Math.Min(_lowest, y);

    // スクロールの下端: 一番下の物が切り抜きの下端より少し上に来るまで動かせるように
    internal void FitScroll()
    {
        var sc = Scroller;
        if (!sc) return;
        float viewBottom = -4.3f;
        if (_hitbox)
        {
            var hb = _hitbox.transform;
            viewBottom = hb.localPosition.y - hb.localScale.y / 2f;
        }
        float max = sc.ContentYBounds.min + Math.Max(0f, viewBottom + 0.1f - _lowest);
        sc.SetYBoundsMax(max);
        // 中身が縮んだ時 (枠が減った時など) に、範囲の外に残らないように
        var p = sc.Inner.localPosition;
        if (p.y > max) sc.Inner.localPosition = new Vector3(p.x, max, p.z);
    }
}
