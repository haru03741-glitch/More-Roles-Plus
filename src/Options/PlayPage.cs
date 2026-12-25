using System;
using System.Collections.Generic;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Options;

// 設定画面の「あそび方」の頁。真ん中 = モードの札 (クルーの絵と名前)・マップの札・左右反転、
// 右 = 選んでいる (当てている) モードの決まりと、次に開く頁へのボタン
// Based on https://github.com/haru03741-glitch/TownOfHost_L Modules/SettingsMenu/ModePage.cs (GPL-3.0)
internal static class PlayPage
{
    public static readonly Color TabColor = new(0.5f, 0.85f, 0.75f, 1f);

    // 頁の置き場 (役職の頁と同じ)
    private static readonly Vector3 Center = new(4.41f, -2.2f, -6f);
    private const float W = 6.3f, H = 4.15f, SideW = 2.1f, ListW = W - SideW - 0.15f;
    private const float Gap = 0.09f, CardH = 1.72f, SceneH = 1.2f, MapH = 1.08f;
    private static readonly Color Line = new(0.3f, 0.32f, 0.37f, 1f), Ground = new(0.055f, 0.06f, 0.075f, 1f);

    // モードの札に並べるクルー: ポーズ・色・足元の位置 (札の絵の幅と高さに対する割合)・高さ
    private readonly struct Actor
    {
        public readonly int Pose;
        public readonly Color Color;
        public readonly float X, Y, Size;
        public readonly bool Flip;
        public Actor(int pose, uint rgb, float x, float y, float size, bool flip = false)
        {
            Pose = pose;
            Color = new Color((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f);
            X = x;
            Y = y;
            Size = size;
            Flip = flip;
        }
    }

    private static readonly (string Key, Color Color, Actor[] Scene)[] Looks =
    {
        ("Classic", new Color(0.55f, 0.9f, 0.6f), new[] { new Actor(5, 0x38E1DD, 0.21f, 0.22f, 0.44f), new Actor(5, 0xC61111, 0.79f, 0.22f, 0.44f), new Actor(5, 0xF6F657, 0.5f, 0.14f, 0.52f) }),
        ("Hide", new Color(1f, 0.75f, 0.35f), new[] { new Actor(0, 0xC61111, 0.36f, 0.14f, 0.6f), new Actor(2, 0x50EF3A, 0.83f, 0.14f, 0.3f) }),
        ("Sudden", new Color(1f, 0.42f, 0.38f), new[] { new Actor(1, 0xEF7D0E, 0.27f, 0.16f, 0.5f), new Actor(1, 0x6B2FBC, 0.73f, 0.16f, 0.5f, true) }),
    };

    private static GameObject _root;
    private static UiScreen _screen;
    private static Holder _side;
    private static int _key, _hover = -1;

    private static bool Built => _root && _screen != null && _screen.Alive;
    private static MapVariants.ChipRow Variants => MapVariants.Rows[0];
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

        left.Add(new Spacer(ListW, 0.01f));
        left.Add(Head(new Text("PlayPage.Map"), SettingsPages.MapName()));
        var icons = SettingsPages.MapIcons();
        if (icons.Count > 0)
        {
            var maps = new Stack(true) { Gap = Gap, Align = Align.Start };
            float mw = (ListW - Gap * (icons.Count - 1)) / icons.Count;
            foreach (var (id, icon) in icons) maps.Add(MapCard(id, icon, mw));
            left.Add(maps);
        }
        var line = new Stack(true) { Gap = Gap, Align = Align.Start };
        int cur = Variants.Current();
        float vw = (ListW - Gap * (Variants.Items.Length - 1)) / Variants.Items.Length;
        foreach (var (name, index) in Variants.Items)
        {
            int v = index;
            bool on = v == cur;
            line.Add(new IconChip(new Vector2(vw, 0.34f), new Label(name(), 1.3f) { Bold = true, NoWrap = true, TextAlign = TextAlignmentOptions.Center, Color = on ? Color.white : new Color(0.78f, 0.8f, 0.86f) }, on, TabColor,
                () => { if (SettingsPages.CanEdit() && Variants.Current() != v) Variants.Select(v); }));
        }
        left.Add(line);

        _side = new Holder(new Vector2(SideW, H), Side());
        _screen.Set(new Stack(true, new Holder(new Vector2(ListW, H), left), _side) { Gap = 0.15f, Align = Align.Start });
    }

    private static Widget Head(string title, string sub) =>
        new Label(sub.Length > 0 ? $"{title}  <size=80%><color=#9AA3B5>{sub}</color></size>" : title, 1.5f) { Bold = true, Width = ListW, Align = Align.Start };

    private static Widget ModeCard(int i, float w)
    {
        var (name, index) = Modes.Items[i];
        var (_, color, scene) = Looks[i];
        bool on = Modes.Current() == index;
        var card = new Layers(w, CardH);
        Stage stage = null;
        card.Add(new Button((Widget)null, () => { if (SettingsPages.CanEdit() && Modes.Current() != index) Modes.Select(index); })
        {
            Size = new Vector2(w, CardH),
            Color = on ? color : Line,
            Fill = on ? Color.Lerp(Color.black, color, 0.25f) : Ground,
            OnHover = () => { stage?.Hop(); Hover(i); },
            OnUnhover = () => { if (_hover == i) Hover(-1); },
        }, 0f, 0f);
        stage = new Stage(new Vector2(w - 0.16f, SceneH), scene, on ? 1f : 0.6f);
        card.Add(stage, 0.08f, 0.1f);
        card.Add(new Label(name(), 1.55f) { Bold = true, NoWrap = true, MinFontSize = 0.9f, Width = w - 0.16f, TextAlign = TextAlignmentOptions.Center, Color = on ? Color.Lerp(color, Color.white, 0.25f) : Color.white }, 0.08f, 0.1f, false, true);
        return card;
    }

    private static Widget MapCard(int id, Sprite icon, float w)
    {
        bool on = SettingsPages.CurrentMap == id;
        var face = new Stack(false,
            new Picture(icon, w - 0.16f, MapH - 0.36f) { Fit = true, Color = on ? Color.white : new Color(0.72f, 0.72f, 0.76f) },
            new Label(SettingsPages.MapNameOf(id), 1.05f) { Bold = true, NoWrap = true, MinFontSize = 0.6f, Width = w - 0.1f, TextAlign = TextAlignmentOptions.Center }) { Gap = 0.03f };
        return new Button(face, () => SettingsPages.SelectMap(id))
        {
            Size = new Vector2(w, MapH),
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
        var (key, color, _) = Looks[i];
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

    // 札の中の絵: 本編のクルーを並べた一場面。当てると跳ねる
    private sealed class Stage : Widget
    {
        private readonly Vector2 _size;
        private readonly Actor[] _actors;
        private readonly float _light;
        private readonly List<Transform> _built = new();

        public Stage(Vector2 size, Actor[] actors, float light)
        {
            _size = size;
            _actors = actors;
            _light = light;
        }

        public override GameObject Build(Transform parent, BuildCtx ctx, float maxWidth, out Vector2 size)
        {
            size = _size;
            var go = Node("Stage", parent, ctx.Layer);
            _built.Clear();
            foreach (var a in _actors)
            {
                // 選んでいない札は色を落とす (絵の明るさは体の色で変える)
                var c = new Color(a.Color.r * _light, a.Color.g * _light, a.Color.b * _light);
                var foot = Node("Actor", go.transform, ctx.Layer).transform;
                foot.localPosition = new Vector3((a.X - 0.5f) * _size.x, (a.Y - 0.5f) * _size.y, -0.01f);
                var sr = CrewArt.Place(foot, a.Pose, c, Vector3.zero, a.Size * _size.y, ctx.Layer, 0);
                if (!sr) continue;
                if (a.Flip) foot.localScale = new Vector3(-1f, 1f, 1f);
                _built.Add(foot);
            }
            return go;
        }

        public void Hop()
        {
            for (int i = 0; i < _built.Count; i++)
            {
                var t = _built[i];
                if (!t) continue;
                float baseY = (_actors[i].Y - 0.5f) * _size.y, delay = i * 0.05f, total = delay + 0.24f;
                UiFx.Play(t, UiFx.ChannelMove, total, p =>
                {
                    float q = Math.Clamp((p * total - delay) / 0.24f, 0f, 1f);
                    var at = t.localPosition;
                    t.localPosition = new Vector3(at.x, baseY + 0.32f * q * (1f - q), at.z);
                });
            }
        }
    }
}
