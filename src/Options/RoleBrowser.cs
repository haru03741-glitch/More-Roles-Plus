// Based on https://github.com/Dolly1016/Nebula-Public NebulaPluginNova/Configuration/NebulaSettingMenu.cs (GPL-3.0)
// and https://github.com/haru03741-glitch/TownOfHost_L Modules/SettingsMenu/RoleBrowser.cs, RoleHero.cs (GPL-3.0)
using System;
using System.Collections.Generic;
using MoreRolesPlus.Roles;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Options;

// 役職の一覧と細かい頁。設定画面の「役職」タブ (RolePage) と役職辞典の窓 (RoleDictionary) が 1 つずつ持つ。
// 1 枚目 = 左に役職のカード (持ち味ごとの見出しで分けて 2 列・色の付いた物が出る役職)・
//          右にカードへ当てた役職の要約 (設定画面では当てていない時はまとめて変える札)。カードを押すと細かい設定へ、
//          カードの左の帯を押すと出す/止める。「配役」の一覧は、全部の陣営から出る役職だけと、試しに配った 1 回 (CastStage)
// 2 枚目 = 辞典では役職の説明の本文、そのあと人数・出現率・細かい設定の行と、一緒に出ない役職の札。
// 検索の間 = 語に当たる役職をカードと当たった行で並べる (設定画面では本編のゲーム設定・MRP 全般・陣営の設定の行も)。
// 値を変えられるのは CanEdit が真の間だけ (それ以外は値の文だけ出す)。
internal sealed class RoleBrowser
{
    private static readonly Color Gray = new(0.42f, 0.42f, 0.45f, 1f);
    internal static readonly Color SubText = new(0.78f, 0.8f, 0.86f, 1f);
    private static readonly Color Highlight = new(1f, 0.88f, 0.4f, 1f);
    private static readonly Color GameColor = new(0.5f, 0.85f, 0.75f);
    private static readonly Color ChipOff = new(0.32f, 0.33f, 0.36f, 1f);
    private static readonly bool Touch = OperatingSystem.IsAndroid();
    private const float ChipH = 0.36f;
    private const float CardGap = 0.07f;
    private const float HeadH = 0.27f, StyleH = 0.34f;
    internal const int CastTeam = -2;    // 「配役」の一覧 (全部の陣営から、出る役職だけ)

    private readonly float W, H, ListW, SideW, CardW;
    private readonly bool _settings;   // 設定画面のタブ (まとめて変える札・本編の設定の検索)
    private readonly Func<bool> _canEdit;
    private readonly string _tag;

    // 値を変えた後 (カードの数・左の説明の欄などを持ち主が書き直す)
    public Action Changed;
    // 2 枚目の見出しに足すボタン (設定画面から辞典へ・辞典から設定画面へなど)
    public Func<Registry.Section, Widget> HeadExtra;

    // 開き直しても残す
    private int _team;
    private bool _enabledOnly, _freshOnly;
    private int _sort, _filter;
    private bool _freshChip;  // 一覧に「変わった所だけ」の札を出したか
    private int _bulkChance = 50, _bulkCount = 1;

    private UiScreen _screen;
    // 開いている物 (null = 1 枚目)。設定画面の一覧では右の欄で編集している物 (一覧はそのまま)、それ以外は 2 枚目
    private Registry.Section _open;
    private Registry.Section _hover;  // 右に要約を出している物
    private Registry.Section _picked; // スマホで 1 回押した物 (もう 1 回で開く)
    private Holder _side;
    private Backdrop _backdrop;   // 右の欄の後ろに敷く役職の挿絵
    private float _sideH;
    private ScrollView _sideList;  // 右の欄で編集している時の行の欄
    private ScrollView _list;
    private readonly List<RoleCard> _cards = new();                 // 一覧のカード (見える所へ来た物だけ)
    private readonly List<(Registry.Section sec, Button card, Label values, Label name)> _found = new(); // 検索の結果のカード
    private readonly List<(RoleStyle style, Label label)> _jumps = new();   // 持ち味の見出し (上の絵の札から飛ぶ先)
    private readonly List<(Label label, Func<string> text)> _heads = new(); // 見出しの字 (出る役職の数が入る)
    private readonly List<Registry.Section> _listed = new();        // 一覧に並べている物 (外で値が変わった時に並びが変わったかを比べる)
    private readonly HashSet<Registry.Section> _kept = new();       // 「配役」を開いた後に止めた物 (押し間違えを戻せるよう、開き直すまで並べておく)
    private static readonly Dictionary<string, int> LastChance = new(); // 止める前の出現率 (もう一度出す時に戻す)
    private readonly CastStage _stage;
    private bool _rise = true;   // 次に組んだ一覧のカードを下から上げる (開いた時)
    private readonly OptEditor _editor;
    private Button _resetBtn, _undoBtn;  // 2 枚目の「既定に戻す」「元に戻す」(行を押した時に色だけ書き換える)
    private string[] _tokens = Array.Empty<string>();
    private string _queryText = "";
    private readonly int[] _hits = new int[3];  // 検索の件数: 0 = ゲーム設定・1 = MRP 全般・2 = 役職

    public RoleBrowser(float width, float height, bool settings, Func<bool> canEdit, string tag)
    {
        W = width;
        H = height;
        ListW = (float)Math.Round(width * 0.56f, 2);
        SideW = width - ListW - 0.15f;
        CardW = ListW - 0.2f;
        _settings = settings;
        _canEdit = canEdit;
        _tag = tag;
        _editor = new OptEditor(OnShownChanged, _ => AfterEdit(), canEdit);
        _stage = new CastStage(width) { OnPick = sec => { if (SideEdit) Select(sec); }, OnDealt = RefreshCards };
    }

    private bool Cast => _team == CastTeam;

    // true = 一覧に陣営の札を出さず、陣営は持ち主が Team で選ぶ
    public bool TeamFromOutside;
    // 絞り込みと並べ替えの札を一覧の外 (設定画面の左の列の下) に出す置き場 (null = 一覧の上)
    public UiScreen ChipScreen;

    public int Team
    {
        get => _team;
        set
        {
            if (_team == value && _open == null) return;
            _team = value;
            _open = null;
            _hover = null;
            _picked = null;
            _rise = true;
            _kept.Clear();
            _stage.Forget();
            Rebuild();
        }
    }

    public bool Searching => _tokens.Length > 0;
    public bool Editable => _canEdit();
    public Registry.Section Open => _open;
    public IReadOnlyList<int> Hits => _hits;

    // 画面に付ける (前の画面の物は捨てる)。新しく開いた時は 1 枚目から
    public void Attach(UiScreen screen, Registry.Section open = null)
    {
        _screen = screen;
        _open = open;
        _hover = null;
        _picked = null;
        _rise = true;
        _kept.Clear();
        Prepare();
        Rebuild();
    }

    public void Detach()
    {
        _screen?.Clear();
        _screen = null;
        ChipScreen?.Clear();
        if (ChipScreen != null && ChipScreen.Root) UnityEngine.Object.Destroy(ChipScreen.Root.gameObject);
        ChipScreen = null;
        _side = null;
        _list = null;
        ClearCards();
        _stage.Forget();
        _editor.Clear();
        _tokens = Array.Empty<string>();
    }

    // 検索の語が変わった (空 = 検索をやめた)
    public void SetQuery(string q)
    {
        var menu = GameSettingMenu.Instance;
        _queryText = RoleSearch.ForDisplay((q ?? "").Trim(), menu && menu.MenuDescriptionText ? menu.MenuDescriptionText.font : null);
        var tokens = RoleSearch.Tokens(q);
        bool was = _tokens.Length > 0;
        _tokens = tokens;
        if (tokens.Length > 0 != was) { _open = null; _hover = null; }
        Rebuild();
    }

    public void OpenSection(Registry.Section sec)
    {
        if (SideEdit && _side != null && sec?.Role != null)
        {
            Select(sec);
            return;
        }
        _list?.Remember();
        _open = sec;
        _picked = null;
        Rebuild();
    }

    private static void Prepare()
    {
        // カードの名前に付ける印 (★・*・「更新」) も先に入れておく
        var chars = new System.Text.StringBuilder("0123456789%/×:+-<>*").Append(FavMark).Append(FreshMark.ToString());
        foreach (var t in new[] { Tab.Crew, Tab.Impostor, Tab.Madmate, Tab.Neutral, Tab.Addon, Tab.Ghost })
            foreach (var sec in Registry.SectionsOf(t)) chars.Append(sec.Title);
        MenuFont.Prepare(chars.ToString());
    }

    private void ClearCards()
    {
        _cards.Clear();
        _found.Clear();
        _jumps.Clear();
        _heads.Clear();
        _listed.Clear();
        _parts.Clear();
        _nextPart = 0;
    }

    // ---- 組み立て ----

    public void Rebuild()
    {
        if (_screen == null || !_screen.Alive) return;
        _list?.Remember();
        _sideList?.Remember();
        _sideList = null;
        ClearCards();
        _editor.Clear();
        _side = null;
        _list = null;
        _resetBtn = _undoBtn = null;
        ChipScreen?.Clear();
        _screen.Set(_open != null && !SideEdit ? DetailPage(_open) : _tokens.Length > 0 ? SearchPage() : ListPage());
        _rise = false;
    }

    // 設定画面の一覧 = 役職を押すと右の欄で編集する (2 枚目へ切り替えない)。役職辞典と検索の結果から開いた時は 2 枚目
    private bool SideEdit => _settings && _tokens.Length == 0;

    // 項目の出入り (ほかの項目の値で出る行) が変わった: 右の欄で編集中なら右の欄だけ作り直す
    private void OnShownChanged()
    {
        if (SideEdit && _open != null && _side != null) RefreshSide();
        else Rebuild();
    }

    private Widget ListPage()
    {
        var chips = new Stack(true) { Gap = 0.07f, Align = Align.Start };
        _freshChip = SettingNotice.FreshCount > 0;
        for (int k = -1; k <= RoleMenu.LastKind && !TeamFromOutside; k++)
        {
            if (k >= 0 && !RoleMenu.KindShown(k)) continue;
            int kind = k;
            Color c = k < 0 ? Color.white : RoleMenu.KindColor(k);
            chips.Add(Chip(k < 0 ? new Text("RoleMenu.All") : RoleMenu.KindName(k), c, _team == k, () => { _team = kind; _hover = null; Rebuild(); }));
        }
        var enabledOnly = Chip(new Text("RoleMenu.EnabledOnly"), new Color(0.6f, 1f, 0.6f), _enabledOnly, () => { _enabledOnly = !_enabledOnly; Rebuild(); });

        // 2 段目: 並べ替えとタグの絞り込み (タグは 1 つだけ選ぶ・もう一度押すと外す)。陣営の札が無い時はこの 1 段だけ
        var chips2 = new Stack(true) { Gap = 0.07f, Align = Align.Start };
        // 設定画面では、出る役職だけの一覧は「配役」の頁
        if (!TeamFromOutside) chips.Add(enabledOnly);
        chips2.Add(Chip(new Text("RolePage.Sort" + _sort), SortColor, false, () => { _sort = (_sort + 1) % SortCount; Rebuild(); }));
        for (int f = 1; f <= TagCount; f++)
        {
            int tag = f;
            chips2.Add(Chip(new Text("RolePage.Tag" + f), TagColor(f), _filter == f, () => { _filter = _filter == tag ? 0 : tag; Rebuild(); }));
        }
        if (SettingNotice.FreshCount > 0)
            chips2.Add(Chip(new Text("RolePage.FreshOnly"), FreshColor, _freshOnly, () => { _freshOnly = !_freshOnly; Rebuild(); }));

        chips2.Add(Chip(new Text(Compact ? "RolePage.ViewCompact" : "RolePage.ViewFull"), SortColor, false, () =>
        {
            Menu.ClientOptions.CompactRoleCards.Value = !Compact;
            _rise = true;
            Rebuild();
        }));

        // カードは 2 列 (左から右へ・2 枚で 1 段)。持ち味か陣営の見出しで分ける (並べ替えている時は分けない)
        var cards = new Stack(false) { Gap = CardGap, Width = CardW };
        _listed.AddRange(Visible());
        var visible = _listed;
        bool heads = _sort == 0;
        float cardH = Compact ? RoleCard.CompactH : RoleCard.FullH, half = (CardW - CardGap) / 2f;
        for (int at = 0; at < visible.Count;)
        {
            int end = visible.Count;
            if (heads)
            {
                end = at + 1;
                while (end < visible.Count && GroupOf(visible[end]) == GroupOf(visible[at])) end++;
                if (at > 0) cards.Add(new Spacer(CardW, 0.02f));
                cards.Add(GroupHead(visible.GetRange(at, end - at)));
            }
            for (int i = at; i < end; i += 2)
            {
                var left = visible[i];
                var right = i + 1 < end ? visible[i + 1] : null;
                LazyRow row = null;
                row = new LazyRow(new Vector2(CardW, cardH), () =>
                    new Stack(false, new Stack(true, Card(left, half), right != null ? Card(right, half) : null) { Gap = CardGap, Align = Align.Start }) { Width = CardW });
                if (_rise) row.OnFilled = Rise;
                cards.Add(row);
            }
            at = end;
        }
        if (visible.Count == 0) cards.Add(new Label(new Text(Cast ? "CastStage.Empty" : "RoleMenu.NoMatchingRoles"), 1.6f) { Color = SubText, Width = CardW, TextAlign = TextAlignmentOptions.Center });

        bool outside = TeamFromOutside && ChipScreen != null && ChipScreen.Alive;
        if (outside) ChipScreen.Set(ChipGrid(chips2));
        float listH = outside ? H : TeamFromOutside ? H - ChipH - 0.12f : H - ChipH * 2f - 0.07f - 0.12f;
        if (Cast) listH -= CastStage.H + 0.1f;
        _sideH = listH;
        var jumps = StyleBar();
        if (jumps != null) listH -= StyleH + 0.08f;
        _list = new ScrollView(new Vector2(ListW, listH), cards) { Tag = _tag + ":" + _team + (_enabledOnly ? "+" : "") + _filter + _sort + (Compact ? "c" : ""), Gradual = _rise };
        _riseAt = UnityEngine.Time.unscaledTime;
        _risen = 0;
        _side = new Holder(new Vector2(SideW, _sideH), SideContent());
        _backdrop = new Backdrop(SideW, _sideH, SideIllustration());
        Widget listCol = jumps == null ? _list : new Stack(false, jumps, _list) { Gap = 0.08f, Width = ListW };
        var body = new Stack(true, listCol, new Layers(SideW, _sideH).Add(_backdrop, 0f, 0f).Add(_side, 0f, 0f)) { Gap = 0.15f };
        if (Cast) body = new Stack(false, _stage.Build(), body) { Gap = 0.1f, Width = W };
        if (outside) return body;
        var head = TeamFromOutside ? chips2 : new Stack(false, chips, chips2) { Gap = 0.07f, Align = Align.Start };
        return new Stack(false, head, body) { Gap = 0.12f, Width = W };
    }

    // 開いた時だけ、作ったカードを下から置き場へ上げる (見えている行は 1 フレームに 1 行ほどずつ来るので、上から順に続く)
    private float _riseAt;
    private int _risen;

    private void Rise()
    {
        bool opening = UnityEngine.Time.unscaledTime - _riseAt < 1f;
        for (; _risen < _cards.Count; _risen++)
            if (opening) _cards[_risen].RiseIn(0f);
    }

    private static bool Compact => Menu.ClientOptions.CompactRoleCards.Value;

    // ---- 見出し (持ち味・陣営) ----

    // まとまりの番号: 1 つの陣営の一覧は持ち味ごと・全部の陣営が並ぶ一覧は陣営ごと
    private int GroupOf(Registry.Section sec) => _team < 0 ? KindIndex(sec) : sec.Role == null ? -1 : (int)RoleStyles.Of(sec.Role);

    private Widget GroupHead(List<Registry.Section> group)
    {
        var first = group[0];
        int kind = KindIndex(first);
        var c = _team < 0 ? RoleMenu.KindColor(kind) : Color.Lerp(RoleMenu.KindColor(kind), Color.white, 0.35f);
        var style = RoleStyles.Of(first.Role);
        string name = _team < 0 ? RoleMenu.KindName(kind) : first.Role == null ? new Text("RolePage.Common") : RoleStyles.Name(style);
        string Text()
        {
            int on = 0, all = 0;
            foreach (var sec in group)
            {
                if (!Dealt(sec.Role)) continue;
                all++;
                if (Enabled(sec.Role)) on++;
            }
            return all == 0 ? name : $"{name}  <size=75%><color=#9AA3B5>{(Cast ? $"{on}" : $"{on} / {all}")}</color></size>";
        }
        var label = new Label(Text(), 1.5f) { Bold = true, Color = c, NoWrap = true };
        _heads.Add((label, Text));
        if (_team >= 0 && first.Role != null) _jumps.Add((style, label));
        Widget art = _team < 0 ? KindArt(kind, HeadH) : first.Role == null ? VanillaArt.Icon(VanillaArt.Cog, HeadH - 0.03f, c) : RoleStyles.Picture(style, HeadH, c);
        return new Stack(true, art, label) { Gap = 0.08f, Align = Align.Start };
    }

    // 陣営の印 = 左の列のボタンと同じ、陣営の色とポーズのクルー
    private static Widget KindArt(int kind, float size)
    {
        var pose = CrewArt.Pose(KindPose[kind]);
        var mat = pose ? CrewArt.Material(RoleMenu.KindColor(kind)) : null;
        return mat ? new Picture(pose, size, size) { Fit = true, Material = mat } : VanillaArt.Icon(VanillaArt.Crowd, size, RoleMenu.KindColor(kind));
    }

    // 持ち味の絵の札 (1 列)。押すとその見出しへ飛ぶ (ほかの持ち味は隠さない)。見出しが少ない陣営では出さない
    private Widget StyleBar()
    {
        if (_jumps.Count < 3) return null;
        const float gap = 0.05f;
        float w = Math.Min((ListW - gap * (_jumps.Count - 1)) / _jumps.Count, 0.62f);
        var accent = RoleMenu.KindColor(Math.Max(_team, 0));
        var bar = new Stack(true) { Gap = gap, Align = Align.Start };
        foreach (var (style, label) in _jumps)
            bar.Add(new IconChip(new Vector2(w, StyleH), RoleStyles.Picture(style, StyleH - 0.05f, Color.white), false, accent, () => Jump(label)) { Tip = RoleStyles.Name(style) });
        return new Stack(false, bar) { Width = ListW };
    }

    private void Jump(Label head)
    {
        var s = _list?.Scroller;
        if (!head.Built || !s) return;
        float y = s.Inner.InverseTransformPoint(head.Built.transform.position).y;
        _list.ScrollTo(_list.Size.y / 2f - y - HeadH / 2f - 0.02f);
    }

    // 札を 3 つずつの段に並べ直す (左の列の幅に合わせて札の幅を揃え、長い字は縮める)。7 つ以上は 1 段に増やして 2 段に収める
    private Widget ChipGrid(Stack chips)
    {
        int cols = Math.Max(3, (chips.Children.Count + 1) / 2);
        const float gap = 0.05f;
        float w = (ChipScreen.MaxWidth - gap * (cols - 1)) / cols;
        var grid = new Stack(false) { Gap = gap, Width = ChipScreen.MaxWidth, Align = Align.Start };
        Stack row = null;
        for (int i = 0; i < chips.Children.Count; i++)
        {
            if (i % cols == 0) { row = new Stack(true) { Gap = gap, Align = Align.Start }; grid.Add(row); }
            if (chips.Children[i] is Button b)
            {
                b.Size = new Vector2(w, ChipH * 0.9f);
                b.MinSize = Vector2.zero;
                b.Padding = new Vector2(0.04f, 0.02f);
                if (b.Content is Label l)
                {
                    l.FontSize = 1.15f;
                    l.Width = w - 0.16f;
                    l.MinFontSize = 0.7f;
                    l.NoWrap = true;
                }
            }
            row.Add(chips.Children[i]);
        }
        return grid;
    }

    private Button Chip(string text, Color c, bool on, Action click)
    {
        // 陣営の札が無い時は札を 1 段に詰めるので、字と余白を小さく
        var label = new Label(text, TeamFromOutside ? 1.2f : 1.45f) { TextAlign = TextAlignmentOptions.Center, Bold = true, Color = on ? new Color(0.08f, 0.08f, 0.1f) : c };
        var b = new Button(label, click) { Size = new Vector2(0f, ChipH), MinSize = new Vector2(TeamFromOutside ? 0.6f : 0.75f, ChipH), Padding = new Vector2(TeamFromOutside ? 0.09f : 0.14f, 0.04f), Color = c };
        if (on) b.Fill = c;
        return b;
    }

    // 今の陣営の札・「出る役職だけ」で見せる物 (役職とアドオン・陣営に置いた設定のまとまり)
    // ---- 並べ替えとタグ ----

    private const int SortCount = 3;   // 0 = 標準・1 = 出現率の高い順・2 = 名前
    private const int TagCount = 4;    // 1 = お気に入り・2 = キル役・3 = 地形を変える・4 = 本編の役職
    private static readonly Color SortColor = new(0.78f, 0.78f, 0.84f);

    private static Color TagColor(int tag) => tag switch
    {
        1 => new Color(1f, 0.6f, 0.8f),
        2 => new Color(1f, 0.45f, 0.4f),
        3 => new Color(1f, 0.7f, 0.35f),
        _ => new Color(0.75f, 0.85f, 1f),
    };

    private static bool HasTag(Registry.Section sec, int tag)
    {
        var a = sec.Role;
        if (a == null) return false;
        var rb = a as RoleBase;
        return tag switch
        {
            1 => RoleFavorites.Has(a),
            2 => rb != null && rb.CanKill,
            3 => rb != null && rb.TerrainPermit.Any,
            4 => a is Roles.Builtin.VanillaRole,
            _ => true,
        };
    }

    // 要約と 2 枚目に出すタグの名前 (お気に入りは別の印なので入れない)
    private static string TagLine(Registry.Section sec)
    {
        var sb = new System.Text.StringBuilder();
        for (int t = 2; t <= TagCount; t++)
        {
            if (!HasTag(sec, t)) continue;
            if (sb.Length > 0) sb.Append('・');
            sb.Append($"<color=#{ColorUtility.ToHtmlStringRGB(TagColor(t))}>{new Text("RolePage.Tag" + t)}</color>");
        }
        return sb.ToString();
    }

    private List<Registry.Section> Visible()
    {
        var list = new List<Registry.Section>(VisibleInOrder());
        if (list.Count < 2 || (_sort == 0 && _team < 0)) return list;
        var order = new Dictionary<Registry.Section, int>();
        for (int i = 0; i < list.Count; i++) order[list[i]] = i;
        list.Sort((x, y) =>
        {
            int c = 0;
            // 標準 = 持ち味ごと (役職でない共通の設定が先)。同じ持ち味の中は元の順
            if (_sort == 0) c = GroupOf(x).CompareTo(GroupOf(y));
            else if (_sort == 1) c = (y.Role?.Chance.Value ?? -1).CompareTo(x.Role?.Chance.Value ?? -1);
            else if (_sort == 2) c = string.CompareOrdinal(SortName(x), SortName(y));
            return c != 0 ? c : order[x].CompareTo(order[y]);
        });
        return list;
    }

    // 名前の並びは読み (無ければ名前) をひらがなに揃えて比べる (検索と同じ揃え方)
    private static string SortName(Registry.Section sec) => RoleSearch.Normalize(sec.Role?.Reading ?? sec.Title.ToString());

    // 印の説明 (「更新」の印の説明は、印が付いている時だけ)
    private Widget Legend()
    {
        var col = new Stack(false) { Gap = 0.04f, Width = SideW, Align = Align.Start };
        if (Editable) col.Add(new Label(new Text(Touch ? "RolePage.LegendCardTouch" : "RolePage.LegendCard"), 1.1f) { Color = SubText, Width = SideW, Align = Align.Start });
        col.Add(new Label(OptEditor.ChangedMark + " " + new Text("RolePage.LegendMarks"), 1.05f) { Color = SubText, Width = SideW, Align = Align.Start });
        if (SettingNotice.FreshCount > 0) col.Add(new Label(new Text("RolePage.LegendFreshLine"), 1.05f) { Color = SubText, Width = SideW, Align = Align.Start });
        return col;
    }

    private IEnumerable<Registry.Section> VisibleInOrder()
    {
        for (int k = 0; k <= RoleMenu.LastKind; k++)
        {
            if (_team >= 0 && _team != k) continue;
            foreach (var sec in Registry.SectionsOf(RoleMenu.KindTab(k)))
            {
                if (Cast)
                {
                    // 出る役職と、この頁を開いた後に止めた役職
                    if (sec.Role == null) continue;
                    if (Enabled(sec.Role)) _kept.Add(sec);
                    else if (!_kept.Contains(sec)) continue;
                }
                else if (sec.Role == null)
                {
                    if (_enabledOnly || !sec.Opts.Exists(o => !o.OffTab)) continue;
                }
                else if (_enabledOnly && !Enabled(sec.Role)) continue;
                if (FreshOnly && !Fresh(sec)) continue;
                if (_filter != 0 && !HasTag(sec, _filter)) continue;
                yield return sec;
            }
        }
    }

    internal static bool Enabled(Assignable a) => a.Chance.Value > 0 && a.Count.Value > 0;

    // 出現率を選べる物か (サイドキックのように、ほかの役職から変わるだけの物は配らない)
    internal static bool Dealt(Assignable a) => a switch { RoleBase r => !r.MadeByOthers, AddonBase d => !d.MadeByOthers, _ => false };

    internal static Color TitleColor(Registry.Section sec)
    {
        if (sec.Role != null) return RoleDisplay.ParseColor(sec.Role.Color);
        return sec.Color != null ? RoleDisplay.ParseColor(sec.Color) : Color.white;
    }

    // 検索の結果のカードの右の字
    private static string CardValues(Assignable a) => !Dealt(a) ? "" : Enabled(a) ? $"×{a.Count.Display()}\n{a.Chance.Display()}" : "OFF";


    // カードの右上の点: 人数と細かい設定を既定から変えてあるか。出現率は既定が 0 (出ない) なので縁の色で分かる → 数えない
    private static bool DetailChanged(Registry.Section sec)
    {
        foreach (var opt in SectionOpts(sec))
            if (opt != sec.Role?.Chance && opt.Changed) return true;
        return false;
    }

    // ホストが直前に変えた項目の字 (客の側)
    public static readonly Color FreshColor = new(0.4f, 0.88f, 1f, 1f);
    private static readonly string FreshHex = ColorUtility.ToHtmlStringRGB(FreshColor);
    private static readonly Text FreshMark = new("RolePage.FreshMark");
    private static readonly string FavHex = ColorUtility.ToHtmlStringRGB(TagColor(1));
    private const string FavMark = "★";

    private static bool Fresh(Registry.Section sec)
    {
        foreach (var opt in sec.Opts)
            if (opt.Fresh) return true;
        return false;
    }

    // カードの名前 (ホストが直前に変えていれば「更新」)
    private static string CardName(Registry.Section sec)
    {
        string s = sec.Title.ToString();
        if (RoleFavorites.Has(sec.Role)) s = $"<color=#{FavHex}>{FavMark}</color> {s}";
        return Fresh(sec) ? $"{s} <size=70%><color=#{FreshHex}>{FreshMark}</color></size>" : s;
    }

    // 「変わった所だけ」の札を出すか (受け取った変更がある間だけ)
    private bool FreshOnly => _freshOnly && SettingNotice.FreshCount > 0;

    // 右の欄の説明: 移植元の「From:」の 1 行 (あれば) + 短い説明
    private static string SideText(Registry.Section sec)
    {
        string s = ShortText(sec);
        string origin = sec.Role != null ? Roles.RoleDoc.OriginLine(sec.Role) : "";
        if (origin.Length == 0) return s;
        return s.Length > 0 ? origin + s : origin.TrimEnd();
    }

    private static string ShortText(Registry.Section sec)
    {
        var a = sec.Role;
        if (a == null) return "";
        return RoleDoc.Has(a) ? new Text(a.Id + ".Summary").ToString() : a.Description.ToString();
    }

    // 一覧のカード
    private Widget Card(Registry.Section sec, float width)
    {
        var a = sec.Role;
        var card = new RoleCard(sec, width, Compact)
        {
            Title = () => CardName(sec),
            Desc = () => CardText(sec),
            Note = Cast ? () => CastNote(a) : null,
            Changed = () => a != null && DetailChanged(sec),
            Selected = () => SideEdit && sec == _open,
            OnOpen = () => OnCard(sec),
            OnToggle = Editable && Dealt(a) ? () => Toggle(sec) : null,
            OnHover = () => { if (!Touch) ShowSide(sec); },
            OnUnhover = () => { if (!Touch && _hover == sec) ShowSide(null); },
        };
        _cards.Add(card);
        // 特別枠の役職の札は外側を光らせて縁に星を瞬かせる
        var look = a != null ? EpithetLook.Of(a.Epithet) : null;
        if (look != null) return new Aura(card) { Hues = look.Hues, Dim = () => !Enabled(a) };
        return card;
    }

    private static string CardText(Registry.Section sec)
    {
        if (sec.Role != null) return RoleStyles.Short(ShortText(sec));
        int n = 0;
        foreach (var o in SectionOpts(sec)) if (o.Shown) n++;
        return new Text("SectionPage.Count").With("n", n);
    }

    // 「配役」の一覧のカード: 試しに配った時に実際に出た割合 (人数の上限や一緒に出ない組で、出現率とは変わる)
    private string CastNote(Assignable a)
    {
        int pct = _stage.PercentOf(a);
        return pct < 0 ? "" : new Text("CastStage.Real").With("pct", pct);
    }

    // 検索の結果のカード (幅いっぱい・説明つき)
    private Widget FoundCard(Registry.Section sec, float width)
    {
        var a = sec.Role;
        bool on = Enabled(a);
        var title = TitleColor(sec);
        var name = new Label(CardName(sec), 1.9f) { MenuFont = true, Width = width - 1.45f, Color = on ? title : Color.Lerp(title, Gray, 0.55f), Align = Align.Start };
        var desc = new Label(ShortText(sec), 1.15f) { Width = width - 1.45f, Color = on ? SubText : Gray, Align = Align.Start };
        var values = new Label(CardValues(a), 1.35f) { Width = 0.6f, TextAlign = TextAlignmentOptions.Right, Bold = true, Color = on ? Color.white : Gray };
        var text = new Stack(false, name) { Gap = 0.01f, Width = width - 1.4f };
        if (desc.Content.Length > 0) text.Add(desc);
        var icon = RoleArt.Of(a);
        Widget art = icon ? new Picture(icon, 0.36f, 0.36f) { Fit = true, Color = on ? Color.white : new Color(1f, 1f, 1f, 0.62f) } : new Spacer(0.36f, 0.36f);
        var card = new Button(new Stack(true, art, text, values) { Gap = 0.09f }, () => OnCard(sec))
        {
            Size = new Vector2(width, 0f),
            MinSize = new Vector2(width, 0.55f),
            Padding = new Vector2(0.14f, 0.07f),
            Color = on ? title : Gray,
            Badge = true,
            BadgeOn = DetailChanged(sec),
        };
        _found.Add((sec, card, values, name));
        return card;
    }

    // 出す/止めるを切り替える。止める前の出現率を覚えておき、もう一度出す時はそこへ戻す (覚えが無ければ 100%)
    private void Toggle(Registry.Section sec)
    {
        if (!Editable || !Dealt(sec.Role)) return;
        var c = sec.Role.Chance;
        int before = c.Index, next = 0;
        if (before > 0) LastChance[sec.Role.Id] = before;
        else next = LastChance.TryGetValue(sec.Role.Id, out int last) && last > 0 && last < c.Count ? last : c.Count - 1;
        if (!c.Restore(next)) return;
        OptHistory.Push(c, before);
        OptEditor.AfterStep(c);
        AfterEdit();
        if (_open == null || _open == sec) RefreshSide();
    }

    private void OnCard(Registry.Section sec)
    {
        if (SideEdit && sec.Role != null)
        {
            // もう一度押すと閉じる
            Select(_open == sec ? null : sec);
            return;
        }
        // スマホは当てられないので、1 回目は右に要約・2 回目で開く (検索の結果は右の欄が無いのですぐ開く)
        if (Touch && _picked != sec && _side != null)
        {
            _picked = sec;
            ShowSide(sec);
            return;
        }
        OpenSection(sec);
    }

    // ---- 右の欄 ----

    // 当てた物の要約を右に出す (右の欄で編集している間は編集のまま)
    private void ShowSide(Registry.Section sec)
    {
        _hover = sec;
        if (SideEdit && _open != null) return;
        RefreshSide();
    }

    private void RefreshSide()
    {
        if (_side?.Screen == null || !_side.Screen.Alive) return;
        _sideList?.Remember();
        _sideList = null;
        _editor.Clear();
        _resetBtn = _undoBtn = null;
        _side.Screen.Set(SideContent());
        _backdrop?.Show(SideIllustration());
    }

    // 右の欄に出している役職の挿絵 (編集中の物・当てている物)
    private Sprite SideIllustration()
    {
        var sec = SideEdit && _open != null ? _open : _hover;
        return RoleArt.Illustration(sec?.Role);
    }

    // 右の欄で編集する物を選ぶ (null = 選びを外して、まとめて変える札へ)
    private void Select(Registry.Section sec)
    {
        _open = sec;
        _picked = null;
        foreach (var card in _cards) card.PaintFrame();
        RefreshSide();
    }

    private Widget SideContent()
    {
        if (SideEdit && _open != null) return SideEditor(_open);
        if (_hover != null) return Summary(_hover);
        if (Cast) return Lineup();
        if (_settings && Editable) return Bulk();
        return new Stack(false,
            new Label(new Text(Touch ? "RoleDictionary.HintTouch" : "RoleDictionary.Hint"), 1.3f) { Color = SubText, Width = SideW, Align = Align.Start },
            Legend(),
            new Spacer(0.1f, 0.05f),
            new Button(new Text("RoleDictionary.CopyCode"), () => SettingNotice.Toast(SettingCode.Copy()), 1.35f) { Size = new Vector2(SideW, 0.4f) }) { Gap = 0.12f, Width = SideW };
    }

    // ---- 右の欄の見出し: 陣営の色の地に大きな絵と名前 (左上に操作のボタン) ----

    internal const float HeroH = 0.98f, HeroArt = 0.8f;

    private Widget Hero(Color c, Widget art, string title, string sub, Widget tools = null) => Hero(SideW, c, art, title, sub, tools);

    internal static Widget Hero(float width, Color c, Widget art, string title, string sub, Widget tools = null)
    {
        var hero = new Layers(width, HeroH);
        // 地は半分透かす (後ろに敷いた挿絵が見えるように)
        var fill = Color.Lerp(Color.black, c, 0.2f);
        fill.a = 0.55f;
        hero.Add(new Box(null) { Size = new Vector2(width, HeroH), Color = Color.Lerp(c, Color.black, 0.5f), Fill = fill, Hollow = true }, 0f, 0f);
        if (art != null) hero.Add(art, 0.08f, (HeroH - HeroArt) / 2f, true);
        float textW = width - (art != null ? HeroArt : 0f) - 0.3f;
        var text = new Stack(false, new Label(title, 1.9f) { MenuFont = true, Outline = 0.2f, Color = c, Width = textW, MinFontSize = 1.2f, Align = Align.Start }) { Gap = 0f, Width = textW };
        if (!string.IsNullOrEmpty(sub)) text.Add(new Label(sub, 1.05f) { Color = SubText, Width = textW, Align = Align.Start });
        hero.Add(text, 0.14f, 0.06f, false, true);
        if (tools != null) hero.Add(tools, 0.1f, 0.08f);
        return hero;
    }


    // 「配役」の頁 (上に試しの配役があって右の欄が低い) の見出し: 名前と操作のボタンの 1 行
    private const float SmallHeadH = 0.38f;
    private float HeadNow(Registry.Section sec) => Cast ? SmallHeadH : RoleArt.Banner(sec.Role) ? BannerH : HeroH;

    // 一枚絵のある役職の見出し: 絵を枠いっぱいに敷き、名前は暗く落とした左下に乗せる
    private float BannerH => _bannerFit > 0f ? _bannerFit : SideW / 2f;
    private float _bannerFit; // 欄が低い時に縮めた絵の高さ (0 = 欄の幅いっぱい)

    private Widget HeroOf(Registry.Section sec, Widget tools = null)
    {
        var c = TitleColor(sec);
        var art = RoleArt.Banner(sec.Role);
        if (!art) return Hero(c, HeroCrew(KindIndex(sec), c, sec.Role), sec.Title.ToString(), HeroSub(sec), tools);
        var hero = new Layers(SideW, BannerH);
        // 縮めた時は、絵の比を保って真ん中に置く
        float bw = BannerH * 2f, bx = (SideW - bw) / 2f;
        float aw = bw - 0.08f, ah = BannerH - 0.08f;
        // 特別枠の役職の絵は動く
        var moving = RoleArt.MovingBanner(sec.Role);
        hero.Add(moving != null ? new AnimatedPicture(moving, RoleArt.BannerFps, aw, ah) { StartAt = RoleArt.MovingSince } : new Picture(art, aw, ah), bx + 0.04f, 0.04f);
        hero.Add(new Box(null) { Size = new Vector2(bw, BannerH), Color = Color.Lerp(c, Color.black, 0.35f), Hollow = true }, bx, 0f);
        hero.Add(new Stack(false,
            new Label(sec.Title.ToString(), 2.0f) { MenuFont = true, Outline = 0.3f, NoWrap = true, Color = Color.Lerp(c, Color.white, 0.75f), Width = SideW - 0.3f, MinFontSize = 1.2f, Align = Align.Start },
            new Label(HeroSub(sec), 1.05f) { Color = Color.white, Width = SideW - 0.3f, Align = Align.Start }) { Gap = 0f, Width = SideW - 0.3f }, bx + 0.14f, 0.07f, false, true);
        if (tools != null) hero.Add(tools, 0.1f, 0.08f);
        return hero;
    }

    private Widget SmallHead(Registry.Section sec, Stack tools)
    {
        var row = new Layers(SideW, SmallHeadH);
        float toolsW = tools == null ? 0f : tools.Children.Count * 0.41f;
        row.Add(new Label(sec.Title.ToString(), 1.8f) { MenuFont = true, Outline = 0.2f, NoWrap = true, Color = TitleColor(sec), Width = SideW - toolsW - 0.05f, MinFontSize = 0.9f }, 0f, 0.07f);
        if (tools != null) row.Add(tools, 0f, 0.01f, true);
        return row;
    }

    private static int KindIndex(Registry.Section sec)
    {
        for (int k = 0; k <= RoleMenu.LastKind; k++)
            foreach (var s in Registry.SectionsOf(RoleMenu.KindTab(k)))
                if (s == sec) return k;
        return -1;
    }

    // 見出しの右に立つクルー (役職の色・ポーズは陣営ごと)。後ろに挿絵を敷く役職には置かない
    private static readonly int[] KindPose = { 1, 2, 4, 3, 0, 1 };

    private static Widget HeroCrew(int kind, Color c, Assignable a = null)
    {
        if (kind < 0 || a != null && RoleArt.Illustration(a)) return null;
        var pose = CrewArt.Pose(KindPose[kind]);
        var mat = pose ? CrewArt.Material(c) : null;
        return mat ? new Picture(pose, HeroArt, HeroArt) { Fit = true, Material = mat } : null;
    }

    // 見出しの下の字: 陣営の名前とタグ
    private static string HeroSub(Registry.Section sec)
    {
        int k = KindIndex(sec);
        string team = k >= 0 ? RoleMenu.KindName(k).ToString() : "";
        string tags = TagLine(sec);
        return tags.Length > 0 ? $"{team}・{tags}" : team;
    }

    private const float SideBtnH = 0.42f; // スマホの要約の下のボタン

    private Widget Summary(Registry.Section sec)
    {
        var col = new Stack(false) { Gap = 0.03f, Width = SideW };
        string s = SideText(sec);
        // 見出しの絵を除いた高さ (間隔は col.Gap が子の数だけ入る)
        float rest = 0.03f + 0.03f + 0.03f + (s.Length > 0 ? Label.MeasureHeight(s, 1.2f, false, SideW) + 0.03f : 0f) + 0.06f + 0.03f
                     + (Touch ? 0.08f + 0.03f + SideBtnH + 0.03f : 0f);
        // スマホは下にボタンが付くので、行の欄が残らない時は絵を縮める (縮めないとボタンが枠の外へ押し出される)
        _bannerFit = Touch && !Cast && RoleArt.Banner(sec.Role) ? Math.Clamp(_sideH - rest - 0.62f, 1f, SideW / 2f) : 0f;
        col.Add(Cast ? SmallHead(sec, null) : HeroOf(sec));
        col.Add(new Spacer(0.1f, 0.03f));
        if (s.Length > 0) col.Add(new Label(s, 1.2f) { Color = SubText, Width = SideW, Align = Align.Start });
        col.Add(new Spacer(0.1f, 0.06f));
        // 設定の行 (多い役職は欄の下からはみ出すので、この中だけスクロール)
        float rowW = SideW - 0.18f;
        var rows = new Stack(false) { Gap = 0.03f, Width = rowW };
        foreach (var opt in SectionOpts(sec))
        {
            if (!opt.Shown) continue;
            rows.Add(new Label($"{opt.Label}{(opt.Changed && !opt.NoChangeMark ? OptEditor.ChangedMark : "")}: {ValueText(opt)}", 1.25f) { Width = rowW, Align = Align.Start, Color = opt.Fresh ? FreshColor : Color.white });
        }
        if (DetailChanged(sec))
            rows.Add(new Label(new Text("RolePage.ChangedNote"), 1.15f) { Color = OptEditor.ChangedColor, Width = rowW, Align = Align.Start });
        if (sec.Role is RoleBase rb && rb.Excluded != null)
        {
            rows.Add(new Label($"{PairTitle(false)}: {PairSummary(rb, false)}", 1.25f) { Width = rowW, Align = Align.Start });
            rows.Add(new Label($"{PairTitle(true)}: {PairSummary(rb, true)}", 1.25f) { Width = rowW, Align = Align.Start });
        }
        // 残りを行の欄にする
        float used = HeadNow(sec) + rest;
        _bannerFit = 0f;
        _sideList = new ScrollView(new Vector2(SideW, Math.Max(_sideH - used, 0.4f)), rows) { Tag = _tag + ":summary:" + (sec.Role?.Id ?? sec.Title.ToString()) };
        col.Add(_sideList);
        if (Touch)
        {
            col.Add(new Spacer(0.1f, 0.08f));
            float half = (SideW - 0.08f) / 2f;
            col.Add(new Stack(true,
                new Button(new Text("RolePage.OpenSettings"), () => OpenSection(sec), 1.35f) { Size = new Vector2(half, SideBtnH) },
                new Button(new Text(_settings ? "RolePage.BackToBulk" : "RoleDictionary.BackToHint"), () => { _picked = null; ShowSide(null); }, 1.35f) { Size = new Vector2(half, SideBtnH) }) { Gap = 0.08f });
        }
        return col;
    }

    private static string ValueText(Opt opt)
    {
        opt.Sync();
        if (opt.IsToggle)
            return $"<color=#{ColorUtility.ToHtmlStringRGB(opt.Index != 0 ? OptEditor.OnColor : OptEditor.OffColor)}>{opt.Display()}</color>";
        return opt.Display();
    }

    // 人数・出現率を先に、そのあと細かい設定 (タブに出さない項目は除く)
    private static IEnumerable<Opt> SectionOpts(Registry.Section sec)
    {
        var a = sec.Role;
        if (Dealt(a))
        {
            if (a.Count != null) yield return a.Count;
            if (a.Chance != null) yield return a.Chance;
        }
        foreach (var opt in sec.Opts)
        {
            if (opt.OffTab || (a != null && (opt == a.Count || opt == a.Chance))) continue;
            yield return opt;
        }
    }

    // 「配役」で何も選んでいない時の右の欄: 陣営ごとに、必ず出る人数と確率で出る人数
    private Widget Lineup()
    {
        float w = SideW - ScrollView.BarSpace - 0.04f;
        var col = new Stack(false) { Gap = 0.07f, Width = w };
        for (int k = 0; k <= RoleMenu.LastKind; k++)
        {
            int sure = 0, maybe = 0;
            foreach (var sec in Registry.SectionsOf(RoleMenu.KindTab(k)))
            {
                if (sec.Role == null || !Enabled(sec.Role)) continue;
                if (sec.Role.Chance.Value >= 100) sure += sec.Role.Count.Value;
                else maybe += sec.Role.Count.Value;
            }
            if (sure + maybe == 0) continue;
            var c = RoleMenu.KindColor(k);
            var parts = new List<string>();
            if (sure > 0) parts.Add(new Text("CastStage.Sure").With("n", sure));
            if (maybe > 0) parts.Add(new Text("CastStage.Maybe").With("n", maybe));
            col.Add(new Stack(true, KindArt(k, 0.32f), new Stack(false,
                new Label(RoleMenu.KindName(k), 1.3f) { Bold = true, Color = c, Width = w - 0.4f, Align = Align.Start },
                new Label(string.Join("   ", parts), 1.15f) { Width = w - 0.4f, Align = Align.Start }) { Gap = 0f, Width = w - 0.4f }) { Gap = 0.08f, Align = Align.Start });
        }
        col.Add(new Label(new Text("CastStage.Hint"), 1.1f) { Color = SubText, Width = w, Align = Align.Start });
        return new ScrollView(new Vector2(SideW, _sideH), col) { Tag = _tag + ":lineup" };
    }

    private Widget Bulk()
    {
        string team = _team < 0 ? "" : RoleMenu.KindName(_team);
        var col = new Stack(false) { Gap = 0.08f, Width = SideW };
        string head = _team < 0 ? new Text("RolePage.BulkAll") : new Text("RolePage.BulkTeam").With("team", team);
        if (_team >= 0) col.Add(Hero(RoleMenu.KindColor(_team), HeroCrew(_team, RoleMenu.KindColor(_team)), team, head));
        else col.Add(new Label(head, 1.6f) { Bold = true, Width = SideW, Align = Align.Start });
        col.Add(new Label(new Text("RolePage.EnabledBig").With("n", EnabledIn()).With("count", CountIn()), 3.2f) { Bold = true, Width = SideW, Align = Align.Start });
        col.Add(Legend());
        float third = (SideW - 0.16f) / 3f;
        col.Add(new Stack(true,
            new Button("0%", () => Apply(a => a.Chance.SetValue(0)), 1.4f) { Size = new Vector2(third, 0.4f) },
            new Button("100%", () => Apply(a => a.Chance.SetValue(100)), 1.4f) { Size = new Vector2(third, 0.4f) },
            new Button(new Text("RoleMenu.Undo"), Undo, 1.3f) { Size = new Vector2(third, 0.4f), Color = OptHistory.Any ? Color.white : OptEditor.Dim }) { Gap = 0.08f });
        col.Add(BulkStepper(new Text("RolePage.ChanceTo").With("pct", _bulkChance + "%"),
            () => { _bulkChance = Math.Max(0, _bulkChance - 10); ShowSide(null); },
            () => { _bulkChance = Math.Min(100, _bulkChance + 10); ShowSide(null); },
            () => Apply(a => a.Chance.SetValue(_bulkChance))));
        col.Add(BulkStepper(new Text("RolePage.CountTo").With("n", _bulkCount),
            () => { _bulkCount = Math.Max(1, _bulkCount - 1); ShowSide(null); },
            () => { _bulkCount = Math.Min(MaxBulkCount(), _bulkCount + 1); ShowSide(null); },
            () => Apply(a => a.Count.SetValue(_bulkCount))));
        return col;
    }

    private Widget BulkStepper(string label, Action minus, Action plus, Action apply)
    {
        const float step = 0.36f;
        return new Stack(true,
            new Button("-", minus, 1.5f) { Size = new Vector2(step, 0.4f) },
            new Button(label, apply, 1.3f) { Size = new Vector2(SideW - step * 2f - 0.16f, 0.4f) },
            new Button("+", plus, 1.5f) { Size = new Vector2(step, 0.4f) }) { Gap = 0.08f };
    }

    private IEnumerable<Assignable> TeamRoles()
    {
        foreach (var sec in Visible()) if (Dealt(sec.Role)) yield return sec.Role;
    }

    private int EnabledIn()
    {
        int n = 0;
        foreach (var a in TeamRoles()) if (Enabled(a)) n++;
        return n;
    }

    private int CountIn()
    {
        int n = 0;
        foreach (var _ in TeamRoles()) n++;
        return n;
    }

    private int MaxBulkCount()
    {
        int max = 1;
        foreach (var a in TeamRoles()) max = Math.Max(max, a.Count.Max);
        return max;
    }

    // まとめて変える: 今の陣営の札で見えている役職を全部 (変える前を 1 回分覚える)
    internal void Apply(Func<Assignable, bool> change)
    {
        if (!Editable) return;
        int n = 0;
        OptHistory.BeginGroup();
        try
        {
            foreach (var a in TeamRoles())
            {
                int chance = a.Chance.Index, count = a.Count.Index;
                if (!change(a)) continue;
                if (a.Chance.Index != chance) OptHistory.Push(a.Chance, chance);
                if (a.Count.Index != count) OptHistory.Push(a.Count, count);
                Roles.TeamSizes.OnEdited(a.Count);
                n++;
            }
        }
        finally { OptHistory.EndGroup(); }
        if (n == 0) return;
        AfterEdit();
        ShowSide(null);
    }

    // 最後の 1 回の操作を戻す (行の 1 押し・まとめて変える・既定に戻す。設定画面と辞典で共通)
    internal void Undo()
    {
        if (!OptHistory.Any || !Editable) return;
        OptHistory.Undo();
        AfterEdit();
        if (SideEdit) RefreshSide();
        else if (_open != null || _tokens.Length > 0) Rebuild();
        else ShowSide(null);
    }

    // 開いている役職の項目を全部既定へ (1 回の取り消しで戻る)
    private void ResetSection(Registry.Section sec)
    {
        if (!Editable) return;
        bool any = false;
        OptHistory.BeginGroup();
        try
        {
            foreach (var opt in SectionOpts(sec))
            {
                int before = opt.Index;
                if (!opt.ResetToDefault()) continue;
                OptHistory.Push(opt, before);
                OptEditor.AfterStep(opt);
                any = true;
            }
        }
        finally { OptHistory.EndGroup(); }
        if (!any) return;
        AfterEdit();
        if (SideEdit) RefreshSide();
        else Rebuild();
    }

    // 右の欄の 0% / 100% (1 回の取り消しで戻る)
    private void SetChance(Registry.Section sec, int value)
    {
        var opt = sec.Role?.Chance;
        if (opt == null || !Editable) return;
        int before = opt.Index;
        if (!opt.SetValue(value)) return;
        OptHistory.Push(opt, before);
        OptEditor.AfterStep(opt);
        AfterEdit();
        RefreshSide();
    }

    // 出現率のつまみ (右の欄で役職を編集している間だけ)。引いて変えた値は ± と同じ道で後始末する
    private Slider _slider;
    private Opt _slideOpt;
    private float _slideAt;

    private static float Frac(Opt opt) => opt.Count > 1 ? opt.Index / (float)(opt.Count - 1) : 0f;

    private float SlideChance(Registry.Section sec, float v)
    {
        var opt = sec.Role?.Chance;
        if (opt == null) return v;
        if (!Editable) return Frac(opt);
        // 引いている間は毎フレーム来る。1 回引く間の変更は取り消し 1 段にまとめる (離して間が空いたら次の段)
        float now = Time.unscaledTime;
        bool sameDrag = _slideOpt == opt && now - _slideAt < 0.5f;
        _slideOpt = opt;
        _slideAt = now;
        int before = opt.Index;
        if (!opt.Restore((int)Math.Round(v * (opt.Count - 1)))) return Frac(opt);
        if (!sameDrag) OptHistory.Push(opt, before);
        OptEditor.AfterStep(opt);
        AfterEdit();
        _editor.Refresh();
        return Frac(opt);
    }

    private static Color UndoColor => OptHistory.Any ? Color.white : OptEditor.Dim;

    private static Color ResetColor(Registry.Section sec)
    {
        foreach (var opt in SectionOpts(sec))
            if (opt.Changed) return OptEditor.ChangedColor;
        return OptEditor.Dim;
    }

    private void AfterEdit()
    {
        if (_open != null)
        {
            _resetBtn?.SetColor(ResetColor(_open));
            _undoBtn?.SetColor(UndoColor);
        }
        if (_slider != null && _open?.Role?.Chance is { } chance) _slider.Show(Frac(chance));
        if (Cast) _stage.Touch();
        RefreshCards();
        Changed?.Invoke();
    }

    // カードの値と縁の色だけを今の値に (作り直さない)
    // 窓の外 (役職辞典など) で値を変えた後: 細かい頁と検索の結果は行ごと作り直し、一覧ならカードだけ書き換える
    public void RefreshFromOutside()
    {
        if (Cast) _stage.Touch();
        // 「変わった所だけ」の札が出る/消える時と、並ぶ役職が変わった時は一覧ごと作り直す
        bool same = _freshChip == SettingNotice.FreshCount > 0 && _tokens.Length == 0 && (_side == null || SameList());
        if (SideEdit && _open != null && same)
        {
            // 右の欄で編集中は一覧を作り直さず、カードの字と右の欄だけ
            RefreshCards();
            RefreshSide();
        }
        else if (_open != null || !same) Rebuild();
        else RefreshCards();
    }

    private bool SameList()
    {
        var now = Visible();
        if (now.Count != _listed.Count) return false;
        for (int i = 0; i < now.Count; i++) if (now[i] != _listed[i]) return false;
        return true;
    }

    public void RefreshCards()
    {
        foreach (var card in _cards) card.Refresh(true);
        foreach (var (label, text) in _heads)
        {
            if (!label.Built) continue;
            string t = text();
            if (t != label.Content) { label.Content = t; label.Built.text = t; }
        }
        foreach (var (sec, card, values, name) in _found)
        {
            bool on = Enabled(sec.Role);
            card.SetColor(on ? TitleColor(sec) : Gray);
            card.SetBadge(DetailChanged(sec));
            // 字はゲーム側へ写すたびに費用が掛かるので、変わったカードだけ書く (Content = 今出している字)
            if (values.Built)
            {
                string v = CardValues(sec.Role);
                if (v != values.Content) { values.Content = v; values.Built.text = v; }
                values.Built.color = on ? Color.white : Gray;
            }
            if (name.Built)
            {
                string s = CardName(sec);
                if (s != name.Content) { name.Content = s; name.Built.text = s; }
                name.Built.color = on ? TitleColor(sec) : Color.Lerp(TitleColor(sec), Gray, 0.55f);
            }
        }
    }

    // 練習のボタンの行 (始められたら画面を閉じる・始められなければ理由を出す)
    private Widget PracticeRow(Text note, (Text label, Func<string> start)[] buttons) =>
        new Stack(false, PracticeButtons(buttons, 0f), new Label(note, 1.2f) { Color = SubText, Width = W - 0.4f, Align = Align.Start }) { Gap = 0.05f, Align = Align.Start };

    // width = 1 つの幅 (0 = 字に合わせる)
    private static Widget PracticeButtons((Text label, Func<string> start)[] buttons, float width)
    {
        var row = new Stack(true) { Gap = width > 0f ? 0.08f : 0.1f, Align = Align.Start };
        foreach (var (label, start) in buttons)
            row.Add(new Button(label, () =>
            {
                string no = start();
                if (no != null) { SettingNotice.Toast(no); return; }
                UiWindow.Current?.Close();
                if (GameSettingMenu.Instance) GameSettingMenu.Instance.Close(); // 設定画面の役職の頁から始めた
            }, 1.3f) { Size = new Vector2(width, 0.36f), MinSize = new Vector2(width > 0f ? width : 1.5f, 0.36f) });
        return row;
    }

    // ---- 2 枚目 ----

    private Widget DetailPage(Registry.Section sec)
    {
        bool edit = Editable;
        var back = new Button("<<", () => { _open = null; _hover = null; Rebuild(); }, 1.9f) { Size = new Vector2(0.7f, 0.5f) };
        var title = new Label(sec.Title, 2.6f) { MenuFont = true, Color = TitleColor(sec), Outline = 0.2f };
        var head = new Stack(true, back) { Gap = 0.2f, Align = Align.Start };
        // 一覧の今の並び (陣営・絞り込み・並べ替え) で前後の物へ。端は反対の端へ回る。
        // 今の一覧に無い物 (別の陣営の札の時に外から開いた等) はその陣営の並び。検索の結果から開いた時は出さない
        if (Neighbors(sec) is var (prev, next))
            head.Add(new Stack(true,
                new Button("◀", () => OpenSection(prev), 1.5f) { Size = new Vector2(0.45f, 0.5f) },
                new Button("▶", () => OpenSection(next), 1.5f) { Size = new Vector2(0.45f, 0.5f) }) { Gap = 0.05f });
        head.Add(title);
        var extra = HeadExtra?.Invoke(sec);
        if (extra != null) head.Add(extra);
        if (sec.Role != null) head.Add(FavButton(sec, 0.5f));

        var rows = new Stack(false) { Gap = 0.1f, Width = W - 0.3f };
        if (sec.Role is RoleBase { Practice: { } practice }) rows.Add(PracticeRow(practice.note, practice.buttons));
        if (!_settings && sec.Role != null)
        {
            // 辞典は役職の説明の本文から (試合の情報・/r と同じ文)
            rows.Add(new Label(sec.Role.Help, 1.3f) { Width = W - 0.4f, Align = Align.Start });
            rows.Add(new Spacer(0.1f, 0.1f));
            rows.Add(new Label(new Text(edit ? "RoleDictionary.SettingsEditable" : "RoleDictionary.Settings"), 1.5f) { Bold = true, Color = GameColor, Width = W - 0.4f, Align = Align.Start });
        }
        else
        {
            string s = SideText(sec);
            if (s.Length > 0) rows.Add(new Label(s, 1.3f) { Color = SubText, Width = W - 0.4f, Align = Align.Start });
        }
        var opts = new List<Opt>(SectionOpts(sec));
        if (edit)
        {
            _resetBtn = new Button(new Text("RolePage.ResetRole"), () => ResetSection(sec), 1.35f) { Size = new Vector2(0f, 0.4f), MinSize = new Vector2(1.5f, 0.4f), Color = ResetColor(sec) };
            _undoBtn = new Button(new Text("RoleMenu.Undo"), Undo, 1.35f) { Size = new Vector2(0f, 0.4f), MinSize = new Vector2(1.2f, 0.4f), Color = UndoColor };
            rows.Add(new Stack(true, _resetBtn, _undoBtn) { Gap = 0.1f, Align = Align.Start });
        }
        _editor.Watch(opts);
        bool pairs = false;
        foreach (var opt in opts)
        {
            if (!opt.Shown) continue;
            float indent = Depth(opt) * 0.3f;
            var r = _editor.Row(opt, edit, indent, opt.Fresh ? FreshColor : (Color?)null);
            r.Align = Align.Start;
            rows.Add(r);
            if (!pairs && sec.Role is RoleBase prb && prb.Excluded != null && opt == sec.Role.Chance)
            {
                AddPairs(rows, prb, W - 0.3f, 3, edit);
                pairs = true;
            }
        }
        if (!pairs && sec.Role is RoleBase lrb && lrb.Excluded != null) AddPairs(rows, lrb, W - 0.3f, 3, edit);
        _editor.Refresh();

        _list = new ScrollView(new Vector2(W, H - 0.62f), rows) { Tag = _tag + ":detail:" + (sec.Role?.Id ?? sec.Title.ToString()) };
        return new Stack(false, head, _list) { Gap = 0.1f, Width = W };
    }

    // 一覧の今の並び (陣営・絞り込み・並べ替え) での前後の物。端は反対の端へ回る。
    // 今の一覧に無い物 (別の陣営の札の時に外から開いた等) はその陣営の並び。検索の結果から開いた時は無し
    private (Registry.Section prev, Registry.Section next)? Neighbors(Registry.Section sec)
    {
        var order = _tokens.Length > 0 ? null : Visible();
        int at = order?.IndexOf(sec) ?? -1;
        if (at < 0 && order != null)
        {
            order = KindOf(sec);
            at = order?.IndexOf(sec) ?? -1;
        }
        if (at < 0 || order.Count < 2) return null;
        return (order[(at + order.Count - 1) % order.Count], order[(at + 1) % order.Count]);
    }

    // お気に入り (自分の手元だけ)。押すと札の色で塗る
    private Button FavButton(Registry.Section sec, float size)
    {
        bool fav = RoleFavorites.Has(sec.Role);
        var c = TagColor(1);
        var label = new Label(FavMark, size * 3.6f) { TextAlign = TextAlignmentOptions.Center, Bold = true, Color = fav ? new Color(0.08f, 0.08f, 0.1f) : c };
        var b = new Button(label, () =>
        {
            RoleFavorites.Toggle(sec.Role);
            if (SideEdit)
            {
                RefreshCards();
                RefreshSide();
            }
            else Rebuild();
        })
        { Size = new Vector2(size, size), Padding = Vector2.zero, Color = c };
        if (fav) b.Fill = c;
        return b;
    }

    // ---- 右の欄で編集 (設定画面の一覧) ----

    private Widget SideEditor(Registry.Section sec)
    {
        _slider = null;
        bool edit = Editable;
        // 一枚絵の上に乗る時は小さく (指で押すスマホは大きいまま)
        float btn = !Touch && !Cast && RoleArt.Banner(sec.Role) ? 0.27f : 0.36f;
        const float gap = 0.05f;
        // 見出しの左上: 前後の役職・お気に入り・閉じる
        var tools = new Stack(true) { Gap = gap };
        if (Neighbors(sec) is var (prev, next))
        {
            tools.Add(new Button("◀", () => Select(prev), btn * 3.6f) { Size = new Vector2(btn, btn), Padding = Vector2.zero });
            tools.Add(new Button("▶", () => Select(next), btn * 3.6f) { Size = new Vector2(btn, btn), Padding = Vector2.zero });
        }
        if (sec.Role != null && !Cast) tools.Add(FavButton(sec, btn));
        tools.Add(new Button("×", () => Select(null), btn * 4.2f) { Size = new Vector2(btn, btn), Padding = Vector2.zero });

        var col = new Stack(false) { Gap = 0.05f, Width = SideW };
        col.Add(Cast ? SmallHead(sec, tools) : HeroOf(sec, tools));
        string s = Cast ? "" : SideText(sec); // 「配役」の頁は欄が低いので、説明は出さない (カードに出ている)
        if (s.Length > 0) col.Add(new Label(s, 1.1f) { Color = SubText, Width = SideW, Align = Align.Start });

        // 項目の行 (多い時はこの中だけスクロール)。人数と出現率は陣営の色の枠にまとめ、0% / 100% のボタンを添える
        float rowW = SideW - 0.18f;
        var rows = new Stack(false) { Gap = 0.06f, Width = rowW };
        if (!Cast && sec.Role is RoleBase { Practice: { } practice }) rows.Add(PracticeButtons(practice.buttons, (rowW - 0.08f * (practice.buttons.Length - 1)) / practice.buttons.Length));
        var opts = new List<Opt>(SectionOpts(sec));
        _editor.Watch(opts);
        var a = sec.Role;
        Stack core = null;
        float coreW = rowW - 0.1f;
        bool pairs = false;
        int pairsAfter = -1;
        foreach (var opt in opts)
        {
            if (!opt.Shown) continue;
            bool inCore = a != null && (opt == a.Count || opt == a.Chance);
            var r = _editor.NarrowRow(opt, edit, inCore ? coreW : rowW, Depth(opt) * 0.2f, opt.Fresh ? FreshColor : (Color?)null);
            r.Align = Align.Start;
            if (!inCore) { rows.Add(r); continue; }
            if (!pairs && opt == a.Chance && a is RoleBase prb && prb.Excluded != null)
            {
                pairsAfter = rows.Children.Count;
                pairs = true;
            }
            if (core == null)
            {
                core = new Stack(false) { Gap = 0.06f, Width = coreW };
                rows.Add(new Box(core) { Size = new Vector2(rowW, 0f), Padding = new Vector2(0.05f, 0.07f), Color = Color.Lerp(TitleColor(sec), Color.black, 0.25f), Hollow = true });
            }
            core.Add(r);
            if (opt == a.Chance && edit)
            {
                _slider = new Slider(coreW, Frac(opt), v => SlideChance(sec, v)) { Color = TitleColor(sec) };
                core.Add(_slider);
            }
        }
        if (sec.Role is RoleBase srb && srb.Excluded != null)
        {
            var tmp = new Stack(false);
            AddPairs(tmp, srb, rowW, 2, edit);
            rows.Children.InsertRange(pairsAfter >= 0 ? pairsAfter : rows.Children.Count, tmp.Children);
        }
        if (core != null && edit && a.Chance != null)
        {
            float qw = (coreW - 0.08f) / 2f;
            core.Add(new Stack(true,
                new Button("0%", () => SetChance(sec, 0), 1.3f) { Size = new Vector2(qw, 0.32f) },
                new Button("100%", () => SetChance(sec, 100), 1.3f) { Size = new Vector2(qw, 0.32f) }) { Gap = 0.08f });
        }
        _editor.Refresh();

        // 下の段: 初期値に戻す・元に戻す・説明を見る (役職辞典)
        const float barH = 0.38f;
        var bar = new Stack(true) { Gap = gap, Align = Align.Start };
        var extra = HeadExtra?.Invoke(sec) as Box;
        int n = (edit ? 2 : 0) + (extra != null ? 1 : 0);
        float bw = n > 0 ? (SideW - gap * (n - 1)) / n : 0f;
        if (edit)
        {
            _resetBtn = new Button(new Text("OptEditor.Reset"), () => ResetSection(sec), 1.2f) { Size = new Vector2(bw, barH), Color = ResetColor(sec) };
            _undoBtn = new Button(new Text("RoleMenu.Undo"), Undo, 1.2f) { Size = new Vector2(bw, barH), Color = UndoColor };
            bar.Add(_resetBtn).Add(_undoBtn);
        }
        if (extra != null)
        {
            extra.Size = new Vector2(bw, barH);
            extra.MinSize = Vector2.zero;
            if (extra.Content is Label el)
            {
                el.FontSize = 1.2f;
                el.Width = bw - 0.12f;
                el.MinFontSize = 0.9f;
            }
            bar.Add(extra);
        }

        // 説明の高さは字の量で変わる (2 行以上の役職もある) ので、組む前に測って残りを行の欄にする
        float used = HeadNow(sec) + 0.05f + (s.Length > 0 ? Label.MeasureHeight(s, 1.1f, false, SideW) + 0.05f : 0f) + (n > 0 ? barH + 0.1f : 0f);
        // 値を変えて作り直しても同じ所を見せる (役職ごとの位置)
        _sideList = new ScrollView(new Vector2(SideW, Math.Max(_sideH - used, 1f)), rows) { Tag = _tag + ":side:" + (sec.Role?.Id ?? sec.Title.ToString()) };
        col.Add(_sideList);
        if (n > 0) col.Add(bar);
        return col;
    }

    private static List<Registry.Section> KindOf(Registry.Section sec)
    {
        for (int k = 0; k <= RoleMenu.LastKind; k++)
        {
            var list = new List<Registry.Section>(Registry.SectionsOf(RoleMenu.KindTab(k)));
            if (list.Contains(sec)) return list;
        }
        return null;
    }

    internal static int Depth(Opt opt)
    {
        int d = 0;
        for (var p = opt.Parent; p != null && d < 4; p = p.Parent) d++;
        return d;
    }

    // 一緒に出ない役職 (with = false) と一緒に出る役職 (with = true)。札を押すと両方の役職の選びを揃えて切り替える
    // (片方だけ残ると、外したのに選んだままに見えるため)。同じ相手を両方に選ぶことはできない (片方を選ぶともう片方は外れる)。
    // 役職が多くて札の並びが長いので、ふだんは要約の 1 行だけを人数・出現率のすぐ下に出し、「選ぶ」で開く
    private static readonly HashSet<string> PairOpen = new();

    private static RoleSetOpt SetOf(RoleBase r, bool with) => with ? r.Together : r.Excluded;
    private static bool PairOn(RoleBase me, RoleBase other, bool with) =>
        with ? AssignPlan.TogetherPair(me, other) : AssignPlan.FixedPair(me, other) || AssignPlan.PickedPair(me, other);

    private static void SetPair(RoleBase me, RoleBase other, bool with, bool on)
    {
        SetOf(me, with)?.Set(other.Order, on);
        SetOf(other, with)?.Set(me.Order, on);
        if (!on) return;
        SetOf(me, !with)?.Set(other.Order, false);
        SetOf(other, !with)?.Set(me.Order, false);
    }

    private static string PairTitle(bool with) => new Text(with ? "Registry.With" : "Registry.NotWith").ToString();

    // 役職の行の中に足す 2 つの組 (一緒に出ない・一緒に出る)
    private void AddPairs(Stack rows, RoleBase me, float width, int columns, bool edit)
    {
        rows.Add(PairSection(me, false, width, columns, edit));
        rows.Add(PairSection(me, true, width, columns, edit));
    }

    private Widget PairSection(RoleBase me, bool with, float width, int columns, bool edit)
    {
        bool narrow = columns < 3;
        float font = narrow ? OptEditor.NarrowFont : OptEditor.FontSize;
        string key = me.Id + (with ? ":with" : ":not");
        bool open = edit && PairOpen.Contains(key);
        var col = new Stack(false) { Gap = 0.06f, Width = width, Align = Align.Start };
        const float btnW = 1.15f;
        var tint = with ? WithColor : NotWithColor;
        var line = new Label($"{PairTitle(with)}: <color=#FFFFFF>{PairSummary(me, with)}</color>", font)
        {
            Bold = true, Color = tint, Width = width - (edit ? btnW + 0.1f : 0f), Align = Align.Start, MinFontSize = 0.9f,
        };
        if (!edit) { col.Add(line); return col; }
        var toggle = new Button(new Text(open ? "RoleMenu.PairClose" : "RoleMenu.PairOpen"), () =>
        {
            if (!PairOpen.Remove(key)) PairOpen.Add(key);
            if (narrow) RefreshSide();
            else Rebuild();
        }, 1.25f) { Size = new Vector2(btnW, 0.36f), Color = open ? ChipOff : Color.Lerp(tint, Color.black, 0.45f) };
        col.Add(new Stack(true, line, toggle) { Gap = 0.1f, Align = Align.Center });
        if (!open) return col;
        float w = (width - 0.08f * (columns - 1)) / columns;
        col.Add(new Label(new Text(with ? "RoleMenu.WithHint" : "RoleMenu.NotWithHint"), narrow ? 1.05f : 1.15f) { Color = SubText, Width = width - 0.1f, Align = Align.Start });
        if (Editable) col.Add(PairBulk(me, with, width, narrow));
        Stack row = null;
        int i = 0;
        foreach (var other in PairCandidates(me))
        {
            if (i % columns == 0) { row = new Stack(true) { Gap = 0.08f, Align = Align.Start }; col.Add(row); }
            row.Add(PairChip(me, other, with, w));
            i++;
        }
        col.Add(new Spacer(0.1f, 0.08f));
        return col;
    }

    private static readonly Color NotWithColor = new(1f, 0.55f, 0.5f, 1f), WithColor = new(0.5f, 0.9f, 0.6f, 1f);

    // まとめて選ぶ札: 全部・陣営ごと。その範囲が全部選ばれていれば外し、そうでなければ全部選ぶ
    private Widget PairBulk(RoleBase me, bool with, float width, bool narrow)
    {
        int columns = narrow ? 2 : 4;
        float w = (width - 0.08f * (columns - 1)) / columns;
        var col = new Stack(false) { Gap = 0.06f, Align = Align.Start };
        Stack row = null;
        int n = 0;
        for (int k = -1; k < RoleMenu.AddonKind; k++)
        {
            if (k >= 0 && !RoleMenu.KindShown(k)) continue;
            if (n++ % columns == 0) { row = new Stack(true) { Gap = 0.08f, Align = Align.Start }; col.Add(row); }
            int kind = k;
            Color c = k < 0 ? Color.white : RoleMenu.KindColor(k);
            var text = k < 0 ? new Text("RoleMenu.All") : RoleMenu.KindName(k);
            row.Add(new Button(new Label(text, 1.3f) { TextAlign = TextAlignmentOptions.Center, Color = c, Width = w - 0.15f, MinFontSize = 0.9f }, () =>
            {
                if (!Editable) return;
                bool all = true;
                foreach (var other in PairCandidates(me))
                    if ((kind < 0 || (int)other.Team == kind) && !AssignPlan.FixedPair(me, other) && !PairOn(me, other, with)) { all = false; break; }
                foreach (var other in PairCandidates(me))
                {
                    if ((kind >= 0 && (int)other.Team != kind) || AssignPlan.FixedPair(me, other)) continue;
                    SetPair(me, other, with, !all);
                }
                Changed?.Invoke();
                if (narrow) RefreshSide();
                else Rebuild();
            })
            { Size = new Vector2(w, 0.36f), Color = ChipOff });
        }
        return col;
    }

    private static IEnumerable<RoleBase> PairCandidates(RoleBase me)
    {
        foreach (var t in new[] { Tab.Crew, Tab.Impostor, Tab.Madmate, Tab.Neutral })
            foreach (var sec in Registry.SectionsOf(t))
                if (sec.Role is RoleBase rb && rb != me && rb.Excluded != null) yield return rb;
    }

    private Widget PairChip(RoleBase me, RoleBase other, bool with, float w)
    {
        // 作りで一緒に出ない組は固定 (一緒に出るにも選べない)
        bool locked = AssignPlan.FixedPair(me, other);
        bool on = !with && locked || PairOn(me, other, with);
        var c = RoleDisplay.ParseColor(other.Color);
        string text = locked ? new Text("RoleMenu.FixedPair").With("name", other.Name) : other.Name.ToString();
        var label = new Label(text, 1.35f) { TextAlign = TextAlignmentOptions.Center, Bold = true, Color = on ? c : Gray, Width = w - 0.2f, MinFontSize = 1f };
        Button b = null;
        b = new Button(label, () =>
        {
            if (locked || !Editable) return;
            bool next = !PairOn(me, other, with);
            SetPair(me, other, with, next);
            b.SetColor(next ? c : ChipOff);
            if (label.Built) label.Built.color = next ? c : Gray;
            Changed?.Invoke();
        })
        { Size = new Vector2(w, 0.4f), Color = on ? c : ChipOff };
        return b;
    }

    private static string PairSummary(RoleBase me, bool with)
    {
        var picked = new List<string>();
        var rest = new List<string>();
        foreach (var other in PairCandidates(me))
        {
            if (with && AssignPlan.FixedPair(me, other)) continue;
            if (PairOn(me, other, with)) picked.Add(other.Name.ToString());
            else rest.Add(other.Name.ToString());
        }
        return RoleSetOpt.Summary(picked, rest, 4);
    }

    // ---- 検索 ----

    private static Text Join(Text a, Text b) => new Text("RoleMenu.Breadcrumb").With("a", a).With("b", b);

    // 役職でない設定のまとまり (見出し・色・件数の数え先・項目)
    private static IEnumerable<(Text title, Color color, int area, IEnumerable<Opt> opts)> PlainGroups()
    {
        VanillaGame.Rebuild();
        foreach (var sec in VanillaGame.All)
        {
            // インポスター数 (= 最多人数) の前に最少人数
            var opts = new List<Opt>();
            foreach (var opt in sec.Opts)
            {
                if (opt.IsImpostorCount) opts.Add(ImpostorRange.Min);
                opts.Add(opt);
            }
            yield return (Join(VanillaGame.TabName, sec.Title), GameColor, 0, opts);
        }
        yield return (Join(VanillaGame.TabName, MapVariants.Title), GameColor, 0, new Opt[] { MapSettings.Mirror, MapSettings.SkyGates, MapSettings.SkyChores, MapSettings.SkyChart });
        foreach (var g in GameTabRows.All()) yield return (Join(VanillaGame.TabName, g.Title), GameColor, 0, g.Opts);
        foreach (var sec in Registry.SectionsOf(Tab.General))
            yield return (Join(SettingsMenu.TabName(false), sec.Title), SettingsMenu.TabColor(false), 1, OnTab(sec.Opts));
        for (int k = 0; k <= RoleMenu.LastKind; k++)
            foreach (var sec in Registry.SectionsOf(RoleMenu.KindTab(k)))
                if (sec.Role == null) yield return (Join(RoleMenu.KindName(k), sec.Title), RoleMenu.KindColor(k), 2, OnTab(sec.Opts));
    }

    private static IEnumerable<Opt> OnTab(IEnumerable<Opt> opts)
    {
        foreach (var o in opts) if (!o.OffTab) yield return o;
    }

    // 語が全部入っているか
    private bool Matches(string hay)
    {
        foreach (var t in _tokens)
            if (!hay.Contains(t, StringComparison.Ordinal)) return false;
        return true;
    }

    // 検索の結果の行を作る処理 (上から順)。1 文字の語では何百行にもなり、一度に作ると数秒止まるので、
    // 見えている分だけ先に作り、残りはスクロールで近づいたら足す
    private readonly List<Func<Widget>> _parts = new();
    private int _nextPart;
    private const int FirstHits = 12;
    private const float HitGap = 0.08f;
    private float HitW => W - 0.3f;

    private bool MoreHits()
    {
        if (_nextPart >= _parts.Count || _list == null) return false;
        var chunk = new Stack(false) { Gap = HitGap, Width = HitW };
        int row = _editor.RowCount;
        while (_nextPart < _parts.Count && chunk.Children.Count < 3) chunk.Add(_parts[_nextPart++]());
        _editor.Refresh(row);
        _list.Append(chunk, HitGap);
        return _nextPart < _parts.Count;
    }

    private Widget SearchPage()
    {
        Array.Clear(_hits, 0, _hits.Length);
        bool edit = Editable;
        float colW = HitW;
        var col = new Stack(false) { Gap = HitGap, Width = colW };
        var all = new List<Opt>();
        if (_settings)
        {
            foreach (var (title, color, area, opts) in PlainGroups())
            {
                string context = RoleSearch.Haystack(title);
                bool first = true;
                foreach (var opt in opts)
                {
                    string hay = RoleSearch.Haystack(opt.Label);
                    if (!opt.Shown || !Matches(hay + "\n" + context)) continue;
                    if (first) _parts.Add(() => new Label(title, 1.7f) { Color = color, Bold = true, MenuFont = true, Width = W - 0.4f, Align = Align.Start });
                    first = false;
                    all.Add(opt);
                    var ink = RoleSearch.AnyIn(_tokens, hay) ? Highlight : Color.white;
                    _parts.Add(() => HitRow(opt, edit, 0.25f, ink));
                    _hits[area]++;
                }
            }
        }
        for (int k = 0; k <= RoleMenu.LastKind; k++)
        {
            foreach (var sec in Registry.SectionsOf(RoleMenu.KindTab(k)))
            {
                var a = sec.Role;
                if (a == null) continue;
                // 名前・読み・1 行の説明・設定の名前のどれかに当たれば出す
                var hay = new System.Text.StringBuilder(RoleSearch.Haystack(a.Name)).Append('\n').Append(RoleSearch.Normalize(a.Reading))
                    .Append('\n').Append(RoleSearch.Normalize(ShortText(sec)));
                foreach (var opt in SectionOpts(sec)) hay.Append('\n').Append(RoleSearch.Haystack(opt.Label));
                if (!Matches(hay.ToString())) continue;
                _hits[2]++;
                _parts.Add(() =>
                {
                    var card = FoundCard(sec, colW);
                    card.Align = Align.Start;
                    return card;
                });
                foreach (var opt in SectionOpts(sec))
                {
                    if (!opt.Shown || !RoleSearch.AnyIn(_tokens, RoleSearch.Haystack(opt.Label))) continue;
                    all.Add(opt);
                    _parts.Add(() => HitRow(opt, edit, 0.4f, Highlight));
                }
            }
        }
        if (_hits[0] + _hits[1] + _hits[2] == 0)
            col.Add(new Label(_settings ? $"{new Text("RoleMenu.NothingMatches").With("q", _queryText)}\n{Tr.Get("RoleMenu.SearchClearHint")}" : new Text("RoleMenu.NoMatchingRoles").ToString(), 1.6f) { Color = SubText, Width = W - 0.4f, TextAlign = TextAlignmentOptions.Center });
        else
            col.Add(new Label(SearchSummary(), 1.3f) { Color = SubText, Width = W - 0.4f, Align = Align.Start });
        while (_nextPart < _parts.Count && _nextPart < FirstHits) col.Add(_parts[_nextPart++]());
        _editor.Watch(all);
        _editor.Refresh();
        _list = new ScrollView(new Vector2(W, H), col) { More = MoreHits };
        return _list;
    }

    private Widget HitRow(Opt opt, bool edit, float indent, Color ink)
    {
        var r = _editor.Row(opt, edit, indent, ink);
        r.Align = Align.Start;
        return r;
    }

    // 検索の結果の頁の先頭に出す件数 (設定画面では本編/MRP/役職ごとの内訳と戻り方も)
    private string SearchSummary()
    {
        int total = _hits[0] + _hits[1] + _hits[2];
        var sb = new System.Text.StringBuilder(new Text("RoleMenu.SearchCount").With("q", _queryText).With("total", total));
        if (!_settings) return sb.ToString();
        Text[] names = { VanillaGame.TabName, SettingsMenu.TabName(false), RoleMenu.TabName };
        string sep = "\n";
        for (int i = 0; i < 3; i++)
        {
            if (_hits[i] == 0) continue;
            sb.Append(sep).Append(new Text("RoleMenu.SearchTabCount").With("tab", names[i]).With("n", _hits[i]));
            sep = Tr.Get("RoleMenu.SearchSeparator");
        }
        sb.Append('\n').Append(Tr.Get("RoleMenu.SearchClearHint"));
        return sb.ToString();
    }

    // ---- 毎フレーム (開いている間だけ) ----

    public void Tick()
    {
        if (Cast) _stage.Tick();
        // カードに当てている間の右クリック = 出す/止める (設定画面で値を変えられる時だけ)
        if (Touch || !SideEdit || _hover?.Role == null || !Input.GetMouseButtonDown(1)) return;
        Toggle(_hover);
    }

    // ---- 試験用 ----

    internal string Command(string[] a)
    {
        switch (a.Length > 0 ? a[0] : "dump")
        {
            case "team":
                _team = a.Length > 1 && int.TryParse(a[1], out int t) ? t : -1;
                _hover = null;
                Rebuild();
                break;
            case "toggle":
                if (a.Length > 1 && Find(a[1]) is { } ts) Toggle(ts);
                break;
            case "view":
                Menu.ClientOptions.CompactRoleCards.Value = a.Length > 1 && a[1] == "1";
                Rebuild();
                break;
            case "jump":
                if (a.Length > 1 && int.TryParse(a[1], out int ji) && ji >= 0 && ji < _jumps.Count) Jump(_jumps[ji].label);
                break;
            case "players":
                if (Cast && a.Length > 1 && int.TryParse(a[1], out int pd)) _stage.Step(pd);
                break;
            case "only":
                _enabledOnly = !_enabledOnly;
                Rebuild();
                break;
            case "hover":
                ShowSide(a.Length > 1 ? Find(a[1]) : null);
                break;
            case "open":
                if (SideEdit && _side != null) Select(a.Length > 1 ? Find(a[1]) : null);
                else
                {
                    _open = a.Length > 1 ? Find(a[1]) : null;
                    Rebuild();
                }
                break;
            case "sidescroll":
                if (_sideList?.Scroller != null && a.Length > 1 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ss))
                    _sideList.Scroller.ScrollPercentY(ss);
                break;
            case "slide":
                // 出現率のつまみを引いた時と同じ道 (0〜1)
                if (_slider?.OnChange != null && a.Length > 1 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sv))
                    _slider.Show(_slider.OnChange(sv));
                break;
            case "scroll":
                if (_list?.Scroller != null && a.Length > 1 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sp))
                    _list.Scroller.ScrollPercentY(sp);
                break;
            case "bulk":
                // bulk <0 = 0% | 1 = 100% | 2 = 元に戻す>
                if (a.Length > 1 && a[1] == "0") Apply(x => x.Chance.SetValue(0));
                else if (a.Length > 1 && a[1] == "1") Apply(x => x.Chance.SetValue(100));
                else Undo();
                break;
            case "reset":
                if (_open != null) ResetSection(_open);
                break;
            case "sort":
                _sort = a.Length > 1 && int.TryParse(a[1], out int so) ? Math.Clamp(so, 0, SortCount - 1) : 0;
                Rebuild();
                break;
            case "tag":
                _filter = a.Length > 1 && int.TryParse(a[1], out int tg) ? Math.Clamp(tg, 0, TagCount) : 0;
                Rebuild();
                break;
            case "fav":
                if (a.Length > 1 && Find(a[1])?.Role is { } fr) RoleFavorites.Toggle(fr);
                Rebuild();
                break;
            case "rebuild":
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Rebuild();
                return $"ms={sw.Elapsed.TotalMilliseconds:0.0} slots={UiActions.Census()}";
            }
        }
        var sb = new System.Text.StringBuilder($"team={_team} only={_enabledOnly} edit={Editable} open={_open?.Role?.Id ?? _open?.Title.ToString() ?? "-"} hover={_hover?.Role?.Id ?? "-"} undo={(OptHistory.Any ? 1 : 0)} hits={_hits[0]}/{_hits[1]}/{_hits[2]} slots={UiActions.Census()} cards:");
        foreach (var (sec, _, values, _) in _found) sb.Append($" {sec.Role.Id}({values.Content.Replace('\n', ',')})");
        foreach (var sec in _listed)
            sb.Append($" {sec.Role?.Id ?? sec.Title.ToString()}({(sec.Role == null ? "" : !Dealt(sec.Role) ? "-" : $"×{sec.Role.Count.Display()} {sec.Role.Chance.Display()}")})");
        sb.Append($" built={_cards.Count}/{_listed.Count}");
        if (Cast) sb.Append(' ').Append(_stage.Dump());
        return sb.ToString();
    }

    internal static Registry.Section Find(string id)
    {
        for (int k = 0; k <= RoleMenu.LastKind; k++)
            foreach (var sec in Registry.SectionsOf(RoleMenu.KindTab(k)))
                if (sec.Role?.Id == id || sec.Title.ToString() == id) return sec;
        return null;
    }
}
