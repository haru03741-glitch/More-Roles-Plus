using System;
using System.Collections.Generic;
using MoreRolesPlus.Roles;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Options;

// 役職の一覧のカード 1 枚。左の帯 = 役職の絵と出す/止めるのチェックボックス (押すと切り替わる)・
// 右 = 名前・何をする役職か・出る役職は人数の人形と出現率の棒 (押すと右の欄で細かく変える)。
// つめた表示では絵と名前と出現率だけ。値が変わった時は作り直さず、変わった所だけを書き換える
// Based on https://github.com/haru03741-glitch/TownOfHost_L Modules/SettingsMenu/RoleCard.cs (GPL-3.0),
// which is based on https://github.com/Dolly1016/Nebula-Public NebulaPluginNova/Configuration/NebulaSettingMenu.cs (GPL-3.0)
internal sealed class RoleCard : Widget
{
    public const float FullH = 0.8f, CompactH = 0.38f;
    private const float StripW = 0.46f, CompactStripW = 0.36f, Pad = 0.08f, CheckSize = 0.24f, LowerH = 0.46f, DescFont = 1.1f, MarkW = 0.18f;
    private const int LowerOrder = 60; // 名前の下だけを書き直す時の描く順 (カードの地と絵より手前)

    private static readonly Color Gray = new(0.4f, 0.41f, 0.45f, 1f);
    private static readonly Color DescColor = new(0.76f, 0.79f, 0.85f, 1f);
    private static readonly Color Ground = new(0.055f, 0.06f, 0.075f, 1f);
    private static readonly Color Track = new(1f, 1f, 1f, 0.13f);

    public readonly Registry.Section Sec;
    private readonly Assignable _a;
    private readonly float _w;
    private readonly bool _compact;
    private readonly Color _color;

    public Action OnOpen, OnToggle, OnHover, OnUnhover;
    public Func<bool> Selected;
    public Func<string> Title;     // 名前 (お気に入りや更新の印つき)
    public Func<string> Desc;      // 何をする役職か
    public Func<string> Note;      // 出る役職の説明の代わりに出す字 (配役の頁の「実際に出る割合」・null か空 = 説明のまま)
    public Func<bool> Changed;     // 初期値から変えた項目があるか

    private GameObject _root;
    private SpriteRenderer _edge, _fill, _art, _mark, _badge;
    private CheckFace _check;
    private Label _name, _value;
    private UiScreen _lower;
    private bool _masked;
    private bool _on, _over;
    private string _lowerKey, _desc;

    public float Height => _compact ? CompactH : FullH;

    public RoleCard(Registry.Section sec, float width, bool compact)
    {
        Sec = sec;
        _a = sec.Role;
        _w = width;
        _compact = compact;
        _color = RoleBrowser.TitleColor(sec);
        _on = IsOn;
    }

    private bool IsOn => _a == null || RoleBrowser.Enabled(_a);

    public override GameObject Build(Transform parent, BuildCtx ctx, float maxWidth, out Vector2 size)
    {
        float h = Height;
        size = new Vector2(_w, h);
        _root = Node("RoleCard", parent, ctx.Layer);
        _masked = ctx.ClickMask;
        var t = _root.transform;

        _edge = Panel(t, UiScreen.BackName, size, 0.09f, ctx.Layer);
        _fill = Panel(_edge.transform, UiScreen.FillName, new Vector2(_w - 0.045f, h - 0.045f), 0.07f, ctx.Layer);
        _fill.transform.localPosition = new Vector3(0f, 0f, -0.005f);

        bool toggles = OnToggle != null;
        float strip = _compact ? CompactStripW : StripW, left = -_w / 2f;

        // 役職の絵とチェックボックス (つめた表示では絵だけ)
        float artSize = _compact ? 0.28f : toggles ? 0.36f : 0.4f;
        var artAt = new Vector3(left + strip / 2f + 0.015f, !_compact && toggles ? 0.14f : 0f, -0.02f);
        var frames = _a != null ? RoleArt.Animated(_a) : null;
        var icon = _a != null ? RoleArt.Of(_a) : VanillaArt.Get(VanillaArt.Cog);
        Widget art = frames != null ? new AnimatedPicture(frames, RoleArt.AnimFps, artSize, artSize) { Fit = true } : icon ? new Picture(icon, artSize, artSize) { Fit = true } : null;
        if (art != null)
        {
            var go = art.Build(t, ctx, artSize, out _);
            go.transform.localPosition = artAt;
            _art = go.GetComponent<SpriteRenderer>();
        }
        if (toggles && !_compact)
        {
            _check = new CheckFace(CheckSize, _on, CheckFrame(_on));
            _check.Build(t, ctx, strip, out _).transform.localPosition = new Vector3(left + strip / 2f + 0.015f, -h / 2f + 0.18f, -0.02f);
        }

        // 名前 (特別枠の役職は名前のすぐ右に二つ名の印)
        float textL = left + strip + 0.05f, textW = _w - strip - 0.05f - Pad;
        float valueW = _compact && _a != null ? 0.34f : 0f;
        var mark = _a != null ? RoleArt.Mark(_a.Epithet) : null;
        float nameW = textW - valueW - (mark ? MarkW : 0f);
        _name = new Label(Title(), _compact ? 1.35f : 1.55f) { MenuFont = true, Width = nameW, MinFontSize = _compact ? 0.75f : 0.95f, NoWrap = true };
        var ng = _name.Build(t, ctx, nameW, out var ns);
        float nameY = _compact ? 0f : h / 2f - 0.065f - ns.y / 2f;
        ng.transform.localPosition = new Vector3(textL + nameW / 2f, nameY, -0.02f);
        if (mark)
        {
            var mg = new Picture(mark, MarkW, MarkW) { Fit = true }.Build(t, ctx, MarkW, out _);
            float used = Math.Min(_name.Built ? _name.Built.GetPreferredValues(_name.Content).x : nameW, nameW);
            mg.transform.localPosition = new Vector3(textL + used + MarkW / 2f, nameY, -0.02f);
            _mark = mg.GetComponent<SpriteRenderer>();
        }
        if (_compact)
        {
            if (_a != null)
            {
                _value = new Label("", 1.05f) { Width = valueW, NoWrap = true, Bold = true, TextAlign = TextAlignmentOptions.Right };
                _value.Build(t, ctx, valueW, out _).transform.localPosition = new Vector3(_w / 2f - Pad - valueW / 2f, 0f, -0.02f);
            }
        }
        else
        {
            var lg = Node("Lower", t, ctx.Layer);
            lg.transform.localPosition = new Vector3(textL, -h / 2f + 0.05f + LowerH, -0.02f);
            _lower = new UiScreen(lg.transform) { Anchor = Align.Start, MaxWidth = textW, BaseOrder = LowerOrder };
            ctx.Screens.Add(_lower);
        }

        _badge = ChangeDot.Make(t, new Vector3(_w / 2f - 0.045f, h / 2f - 0.045f, -0.03f), ctx.Layer);

        // 押せる所は左の帯と右の 2 つ。重ねないので、どちらに入ったかがぶれない
        if (toggles) Hit(t, ctx, left, strip, h, OnToggle, true);
        float from = toggles ? strip : 0f;
        Hit(t, ctx, left + from, _w - from, h, OnOpen, false);

        Refresh(false);
        return _root;
    }

    private static Color CheckFrame(bool on) => on ? Color.white : CheckFace.DimFrame;

    private void Hit(Transform t, BuildCtx ctx, float x, float w, float h, Action click, bool strip)
    {
        var hit = new HitArea(new Vector2(w, h), click)
        {
            OnHover = () => { if (strip) _check?.Hover(true); Over(true); },
            OnUnhover = () => { if (strip) _check?.Hover(false); Over(false); },
        };
        var go = hit.Build(t, ctx, w, out _);
        go.name = strip ? "Toggle" : "Open";
        go.transform.localPosition = new Vector3(x + w / 2f, 0f, -0.04f);
    }

    private static SpriteRenderer Panel(Transform parent, string name, Vector2 size, float radius, int layer)
    {
        var sr = Node(name, parent, layer).AddComponent<SpriteRenderer>();
        sr.sprite = MenuArt.Round(radius);
        sr.drawMode = SpriteDrawMode.Sliced;
        sr.size = size;
        return sr;
    }

    private void Over(bool over)
    {
        _over = over;
        PaintFrame();
        if (over) OnHover?.Invoke();
        else OnUnhover?.Invoke();
    }

    // 縁と地。出る役職 = 役職の色の縁と薄い色の地・出ない役職 = 灰の縁と黒に近い地・選んだ役職 = 白い縁・当てている間 = 緑の縁 (本編のボタンと同じ)
    public void PaintFrame()
    {
        if (!_edge) return;
        bool sel = Selected?.Invoke() == true;
        _edge.color = _over ? Button.HoverColor : sel ? Color.white : _on ? _color : new Color(0.27f, 0.28f, 0.33f, 1f);
        _fill.color = GroundColor(sel);
    }

    private Color GroundColor(bool sel) => Color.Lerp(Ground, _color, sel ? 0.3f : _on && _a != null ? 0.17f : 0f);

    public void Refresh(bool animate)
    {
        if (!_root) return;
        bool on = IsOn, flipped = on != _on;
        _on = on;
        PaintFrame();
        string title = Title();
        if (_name.Built)
        {
            if (title != _name.Content) { _name.Content = title; _name.Built.text = title; }
            _name.Built.color = on ? _color : Color.Lerp(_color, Gray, 0.55f);
        }
        var tint = on ? Color.white : new Color(1f, 1f, 1f, 0.38f);
        if (_art) _art.color = tint;
        if (_mark) _mark.color = tint;
        _check?.Set(on, animate, CheckFrame(on));
        bool changed = Changed?.Invoke() == true;
        if (_badge && _badge.gameObject.activeSelf != changed) _badge.gameObject.SetActive(changed);
        if (_value?.Built)
        {
            string v = on ? _a.Chance.Display() : "";
            if (v != _value.Content) { _value.Content = v; _value.Built.text = v; }
        }
        RefreshLower();
        if (animate && flipped && _a != null) Flip(on);
    }

    // 名前の下: 出る役職は 1 行の働きと人形・棒、出ない役職は働きを 3 行まで
    private void RefreshLower()
    {
        if (_lower == null || !_lower.Alive) return;
        float w = _lower.MaxWidth;
        // 役職の働きの文は変わらないので 1 回だけ作る (共通の設定のカードは、出ている項目の数なので毎回)
        if (_desc == null || _a == null) _desc = Desc?.Invoke() ?? "";
        string desc = _desc, note = _on ? Note?.Invoke() ?? "" : "";
        int chance = _a?.Chance.Value ?? 0, count = _a?.Count.Value ?? 0;
        string key = $"{_on}|{chance}|{count}|{note}|{(_a == null ? desc : "")}";
        if (key == _lowerKey) return;
        _lowerKey = key;
        if (_a == null || !_on)
            _lower.Set(new Label(Clip(desc, w, 3), DescFont) { Width = w, Color = Color.Lerp(DescColor, Gray, 0.15f) });
        else
        {
            var line = note.Length > 0
                ? new Label(note, DescFont) { Width = w, NoWrap = true, MinFontSize = 0.8f, Color = Color.white, Align = Align.Start }
                : new Label(Clip(desc, w, 1), DescFont) { Width = w, NoWrap = true, Color = DescColor, Align = Align.Start };
            _lower.Set(new Stack(false, line, Meter(w, chance, count)) { Gap = 0.03f, Width = w });
        }
        if (_masked) ScrollView.Masked(_lower.Root);
    }

    // 人数の人形 (3 人まで並べ、それより多ければ 1 体と数) と、出現率の棒と数字
    private Widget Meter(float w, int chance, int count)
    {
        const float crewH = 0.2f, crewW = 0.15f, barH = 0.075f, pctW = 0.36f, gap = 0.05f;
        var row = new Stack(true) { Gap = gap, Align = Align.Start };
        var pose = CrewArt.Pose(CastStage.Standing);
        var mat = pose ? CrewArt.Material(_color) : null;
        var crew = new Stack(true) { Gap = 0.02f };
        int shown = count <= 3 ? count : 1;
        float used = 0f;
        if (mat)
        {
            for (int i = 0; i < shown; i++) crew.Add(new Picture(pose, crewW, crewH) { Fit = true, Material = mat });
            used = shown * crewW + (shown - 1) * 0.02f;
        }
        if (!mat || count > 3)
        {
            crew.Add(new Label("×" + count, 1.1f) { Bold = true, Width = 0.26f, NoWrap = true });
            used += 0.28f;
        }
        row.Add(crew);
        float barW = Math.Max(w - used - pctW - gap * 2f, 0.1f), fill = Math.Max(barW * chance / 100f, barH);
        var bar = new Layers(barW, barH);
        bar.Add(new Plate(new Spacer(0f, 0f)) { Width = barW, Padding = new Vector2(0f, barH / 2f), Radius = barH / 2f, Color = Track }, 0f, 0f);
        bar.Add(new Plate(new Spacer(0f, 0f)) { Width = fill, Padding = new Vector2(0f, barH / 2f), Radius = barH / 2f, Color = Color.Lerp(_color, Color.white, 0.12f) }, 0f, 0f);
        row.Add(bar);
        row.Add(new Label(chance + "%", 1.15f) { Bold = true, NoWrap = true, Width = pctW, TextAlign = TextAlignmentOptions.Right });
        foreach (var c in row.Children) c.Align = Align.Center;
        return row;
    }

    // 測るのは重いので、同じ文と幅の答えは覚えておく (役職の数だけしか増えない)
    private static readonly Dictionary<(string, int, int), string> Clips = new();

    private static string Clip(string text, float width, int lines)
    {
        var key = (text, (int)(width * 100f), lines);
        if (!Clips.TryGetValue(key, out var cut)) Clips[key] = cut = Fit(text, width, lines);
        return cut;
    }

    // 入る分だけの字に切り、切ったら「…」を付ける (字の幅は見本の部品で測る)
    private static string Fit(string text, float width, int lines)
    {
        // 折り返しで行の終わりが余る分を見込む
        float room = lines > 1 ? width * lines - width * 0.32f : width * 0.95f;
        float all = Label.Measure(text, DescFont, false);
        if (all <= room || text.Length < 4) return text;
        int n = Math.Min(text.Length, Math.Max(2, (int)(text.Length * room / all)));
        string cut = Cut(text, n);
        while (n > 2 && Label.Measure(cut, DescFont, false) > room) cut = Cut(text, --n);
        return cut;
    }

    private static string Cut(string text, int n) => text[..n].TrimEnd('、', '。', ' ', ',', '.') + "…";

    // 開いた時: 少し下から置き場へ上がる (delay 秒待ってから。待つ間も押せる)
    public void RiseIn(float delay)
    {
        if (!_root) return;
        var t = _root.transform;
        var home = t.localPosition;
        float total = delay + 0.18f;
        UiFx.Play(t, UiFx.ChannelMove, total, p =>
        {
            float q = UiFx.EaseOut(Math.Clamp((p * total - delay) / 0.18f, 0f, 1f));
            t.localPosition = new Vector3(home.x, home.y - 0.14f * (1f - q), home.z);
        });
    }

    // 出す/止めるが切り替わった: 出したら弾んで役職の色に光り、止めたら少し沈む
    private void Flip(bool on)
    {
        UiFx.Pop(_root.transform, on ? 0.06f : -0.04f, on ? 0.2f : 0.16f);
        if (!on || !_fill) return;
        var flash = Color.Lerp(Color.black, _color, 0.65f);
        UiFx.Play(_fill, UiFx.ChannelColor, 0.35f, p => _fill.color = Color.Lerp(flash, GroundColor(Selected?.Invoke() == true), UiFx.EaseOut(p)));
    }
}
