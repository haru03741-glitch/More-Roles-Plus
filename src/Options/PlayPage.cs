using System;
using MoreRolesPlus.Roles;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Options;

// 設定画面の「あそび方」の頁。真ん中 = モードの札 (一場面の絵と名前)・マップの札・左右反転、
// 右 = 選んでいる (当てている) モードの決まりと、次に開く頁へのボタン
// Based on https://github.com/haru03741-glitch/TownOfHost_L Modules/SettingsMenu/ModePage.cs (GPL-3.0)
internal static class PlayPage
{
    public static readonly Color TabColor = new(0.5f, 0.85f, 0.75f, 1f);

    // 頁の置き場 (役職の頁と同じ)
    private static readonly Vector3 Center = new(4.41f, -2.2f, -6f);
    private const float W = 6.3f, H = 4.15f, SideW = 2.1f, ListW = W - SideW - 0.15f;
    private const float Gap = 0.09f, Rim = 0.07f, MapH = 1.08f;
    private static float CardH => Maps.SkyEntry.Chosen ? 1.4f : 1.72f; // アサナシオス号は札が 2 段多い
    private static readonly Color Line = new(0.3f, 0.32f, 0.37f, 1f), Ground = new(0.055f, 0.06f, 0.075f, 1f);

    // モードの札: 色と一場面の絵 (Resources/Illus/<名前>.jpg・縦長)
    private static readonly (string Key, string Art, Color Color)[] Looks =
    {
        ("Classic", "Mode_Classic", new Color(1f, 0.42f, 0.4f)),
        ("Hide", "Mode_Hide", new Color(0.55f, 0.72f, 1f)),
        ("Sudden", "Mode_Sudden", new Color(1f, 0.66f, 0.3f)),
    };

    // 3 枚だけなので、一度開いたら持ち続ける
    private static readonly Sprite[] Arts = new Sprite[3];

    private static Sprite Art(int i)
    {
        if (!Arts[i]) Arts[i] = ButtonIcons.Decode("Illus", Looks[i].Art, 100f, new Vector2(0.5f, 0.5f), "jpg");
        return Arts[i];
    }

    private static GameObject _root;
    private static UiScreen _screen;
    private static Holder _side;
    private static int _key, _hover = -1;

    private static bool Built => _root && _screen != null && _screen.Alive;
    private static MapVariants.ChipRow Variants => Maps.SkyEntry.Chosen ? MapVariants.Gates : MapVariants.Rows[0];
    private static MapVariants.ChipRow Modes => MapVariants.Rows[1];

    public static void Forget()
    {
        _screen?.Clear();
        _screen = null;
        if (_root) Object.Destroy(_root);
        _root = null;
        _side = null;
        _hover = -1;
    }

    public static void Build(GameOptionsMenu m)
    {
        Forget();
        if (!m || !UiAssets.Box) return;
        // タブの元の中身 (本編の行の一覧・スクロール) は使わない。コントローラーで閉じるボタンだけ残す
        for (int i = 0; i < m.transform.childCount; i++)
        {
            var c = m.transform.GetChild(i);
            if (c.name != "CloseButton") c.gameObject.SetActive(false);
        }
        _root = Widget.Node("MrpPlayPage", m.transform, m.gameObject.layer);
        _root.transform.localPosition = Center;
        _root.AddComponent<UnityEngine.Rendering.SortingGroup>().sortingOrder = 5;
        SettingsCover.Add(_root);
        _screen = new UiScreen(_root.transform) { MaxWidth = W, BaseOrder = 1 };
        Rebuild();
    }

    // 外 (プリセット・コマンド・ほかの頁) でモードかマップが変わっていれば組み直す
    public static void RefreshFromOutside()
    {
        if (Built && SettingsPages.TopKey() != _key) Rebuild();
    }

    private static int ModeKey => SettingsPages.TopKey();

    private static void Rebuild()
    {
        if (!Built) return;
        _key = ModeKey;
        _hover = -1;
        var left = new Stack(false) { Gap = Gap, Width = ListW };
        left.Add(Head(new Text("GameMode.Label"), ""));
        var row = new Stack(true) { Gap = Gap, Align = Align.Start };
        int n = Modes.Items.Length;
        float w = (ListW - Gap * (n - 1)) / n;
        for (int i = 0; i < n; i++) row.Add(ModeCard(i, w));
        left.Add(row);

        if (!Maps.SkyEntry.Chosen) left.Add(new Spacer(ListW, 0.01f)); // アサナシオス号は札が 2 段多いので詰める
        left.Add(Head(new Text("PlayPage.Map"), SettingsPages.MapName()));
        var icons = SettingsPages.MapIcons();
        if (icons.Count > 0)
        {
            // 5 枚までは 1 段。増えたら同じ大きさの札を 2 段に分け、絵の右に名前を置く (全体の高さは変わらない)
            bool two = icons.Count > 5;
            int cols = two ? (icons.Count + 1) / 2 : icons.Count;
            float mw = (ListW - Gap * (cols - 1)) / cols;
            for (int at = 0; at < icons.Count; at += cols)
            {
                var maps = new Stack(true) { Gap = Gap, Align = Align.Start };
                for (int i = at; i < Math.Min(at + cols, icons.Count); i++) maps.Add(MapCard(icons[i].Id, icons[i].Icon, mw, two));
                left.Add(maps);
            }
        }
        left.Add(Chips(Variants));
        if (Maps.SkyEntry.Chosen) { left.Add(Chips(MapVariants.Chores)); left.Add(Chips(MapVariants.Chart)); }

        _side = new Holder(new Vector2(SideW, H), Side());
        _screen.Set(new Stack(true, new Holder(new Vector2(ListW, H), left), _side) { Gap = 0.15f, Align = Align.Start });
    }

    // 札を 1 段に並べる
    private static Widget Chips(MapVariants.ChipRow row)
    {
        var line = new Stack(true) { Gap = Gap, Align = Align.Start };
        int cur = row.Current();
        bool two = Maps.SkyEntry.Chosen;
        float vw = (ListW - Gap * (row.Items.Length - 1)) / row.Items.Length;
        foreach (var (name, index) in row.Items)
        {
            int v = index;
            bool on = v == cur;
            line.Add(new IconChip(new Vector2(vw, two ? 0.25f : 0.34f), new Label(name(), two ? 1.1f : 1.3f) { Bold = true, NoWrap = true, TextAlign = TextAlignmentOptions.Center, Color = on ? Color.white : new Color(0.78f, 0.8f, 0.86f) }, on, TabColor,
                () => { if (SettingsPages.CanEdit() && row.Current() != v) row.Select(v); }));
        }
        return line;
    }

    private static Widget Head(string title, string sub) =>
        new Label(sub.Length > 0 ? $"{title}  <size=80%><color=#9AA3B5>{sub}</color></size>" : title, 1.5f) { Bold = true, Width = ListW, Align = Align.Start };

    private static Widget ModeCard(int i, float w)
    {
        var (name, index) = Modes.Items[i];
        var color = Looks[i].Color;
        bool on = Modes.Current() == index;
        var card = new Layers(w, CardH);
        SceneArt art = null;
        card.Add(new Button((Widget)null, () => { if (SettingsPages.CanEdit() && Modes.Current() != index) Modes.Select(index); })
        {
            Size = new Vector2(w, CardH),
            Color = on ? color : Line,
            Fill = Ground,
            OnHover = () => { art.Light(true); Hover(i); },
            OnUnhover = () => { art.Light(false); if (_hover == i) Hover(-1); },
        }, 0f, 0f);
        art = new SceneArt(Art(i), new Vector2(w - Rim * 2f, CardH - Rim * 2f), on);
        card.Add(art, Rim, Rim);
        card.Add(new Label(name(), 1.6f) { MenuFont = true, Outline = 0.25f, NoWrap = true, MinFontSize = 0.9f, Width = w - 0.16f, TextAlign = TextAlignmentOptions.Center, Color = on ? Color.white : new Color(0.8f, 0.82f, 0.88f) }, 0.08f, 0.14f, false, true);
        return card;
    }

    private static Widget MapCard(int id, Sprite icon, float w, bool wide)
    {
        bool on = SettingsPages.CurrentMap == id;
        float h = wide ? (MapH - Gap) * 0.5f : MapH;
        var tint = on ? Color.white : new Color(0.72f, 0.72f, 0.76f);
        Widget face;
        if (wide)
        {
            const float artW = 0.4f;
            face = new Stack(true,
                new Picture(icon, artW, h - 0.13f) { Fit = true, Color = tint },
                new Label(SettingsPages.MapNameOf(id), 1.05f) { Bold = true, NoWrap = true, MinFontSize = 0.6f, Width = w - artW - 0.14f, TextAlign = TextAlignmentOptions.Left }) { Gap = 0.05f };
        }
        else
            face = new Stack(false,
                new Picture(icon, w - 0.16f, MapH - 0.36f) { Fit = true, Color = tint },
                new Label(SettingsPages.MapNameOf(id), 1.05f) { Bold = true, NoWrap = true, MinFontSize = 0.6f, Width = w - 0.1f, TextAlign = TextAlignmentOptions.Center }) { Gap = 0.03f };
        return new Button(face, () => SettingsPages.SelectMap(id))
        {
            Size = new Vector2(w, h),
            Padding = new Vector2(0.04f, 0.04f),
            Color = on ? TabColor : Line,
            Fill = on ? Color.Lerp(Color.black, TabColor, 0.3f) : Ground,
        };
    }

    // ---- 右の欄 ----

    private static void Hover(int i)
    {
        _hover = i;
        if (_side?.Screen != null && _side.Screen.Alive) _side.Screen.Set(Side());
    }

    private static Widget Side()
    {
        int cur = Array.FindIndex(Modes.Items, x => x.Index == Modes.Current());
        int i = _hover >= 0 ? _hover : cur;
        var col = new Stack(false) { Gap = 0.09f, Width = SideW };
        if (i < 0) return col;
        bool on = i == cur;
        var (key, _, color) = Looks[i];
        col.Add(RoleBrowser.Hero(SideW, color, null, Modes.Items[i].Name(), new Text(on ? "PlayPage.Now" : "PlayPage.Click")));
        col.Add(new Label(new Text("PlayPage.About" + key), 1.25f) { Width = SideW, Align = Align.Start });
        if (!on || _hover >= 0) return col;
        col.Add(new Spacer(SideW, 0.06f));
        col.Add(Next("PlayPage.ToRoles", MenuSection.Roles, color));
        col.Add(Next("PlayPage.ToRules", MenuSection.Rules, Line));
        return col;
    }

    private static Widget Next(string key, MenuSection to, Color c) =>
        new Button(new Label(new Text(key), 1.35f) { Bold = true, Width = SideW - 0.3f, MinFontSize = 0.8f, NoWrap = true, TextAlign = TextAlignmentOptions.Center },
            () => SettingsMenu.PickSection(to)) { Size = new Vector2(SideW, 0.42f), Color = c };

    // 札いっぱいの一場面。選んでいない札は暗く、当てると明るくなる
    private sealed class SceneArt : Widget
    {
        private readonly Sprite _sprite;
        private readonly Vector2 _size;
        private readonly float _rest;
        private SpriteRenderer _sr;
        private float _now;

        public SceneArt(Sprite sprite, Vector2 size, bool on)
        {
            _sprite = sprite;
            _size = size;
            _now = _rest = on ? 1f : 0.68f;
        }

        public override GameObject Build(Transform parent, BuildCtx ctx, float maxWidth, out Vector2 size)
        {
            var go = new Picture(_sprite, _size.x, _size.y) { Color = new Color(_rest, _rest, _rest, 1f) }.Build(parent, ctx, maxWidth, out size);
            _sr = go.GetComponent<SpriteRenderer>();
            return go;
        }

        public void Light(bool lit)
        {
            if (!_sr) return;
            float from = _now, to = lit ? 1f : _rest;
            UiFx.Play(_sr, UiFx.ChannelColor, 0.15f, p =>
            {
                _now = from + (to - from) * p;
                _sr.color = new Color(_now, _now, _now, 1f);
            });
        }
    }
}
