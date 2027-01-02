// Based on https://github.com/Dolly1016/Nebula-Public NebulaPluginNova/Modules/MetaWidget/GUIScrollView.cs (GPL-3.0)
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace MoreRolesPlus.UI;

// 縦にスクロールする欄。欄の外は SpriteMask で切り抜き、ホイールとドラッグは本編の Scroller で動かす。
// 中身は Inner の UiScreen で作り直せる (欄そのものは作り直さない)。
// Tag を付けると、作り直しても前のスクロールの位置へ戻す (位置は作り直す時と閉じる時に控える)。
internal sealed class ScrollView : Widget
{
    public Vector2 Size;
    public Widget Content;
    public string Tag;
    public Action<ScrollView> OnBuiltView;

    private static readonly Dictionary<string, float> Positions = new();
    private static readonly List<Scroller> Live = new();
    private const float WheelSpeed = 0.3f;

    private bool _filled;

    // 欄の中身の描く物が 4096 個ほどを超えると、欄の描く順と切り抜きが壊れて、欄が真っ黒になる
    // (2026-11-26 実機: 描いた後に数えて 3989 個は正常・4365 個で崩れる。組んだ後に数を減らしても戻らない)。
    // 中身が多い時は中身を行のまとまりに分け、見えている所の前後のまとまりだけを有効にして、描く前から数を少なく保つ。
    // 組んだ直後に数えると、字の網の分かれ (TMP の SubMesh) が描く時に後から足される分だけ少ない (同じ日の実機で 0.55〜0.6 倍。
    // 字によって分かれは増える) ので、分ける境目は低く取る
    private const int SplitAbove = 600;
    private const int CellMax = 300;
    private static readonly List<ScrollView> Split = new();
    private Transform _content;
    private float _cellsY = float.NaN;
    private readonly List<Transform> _cells = new();
    private readonly List<Vector2> _cellSpans = new(); // 中身の根から見た (下端, 上端)

    public UiScreen Inner { get; private set; }
    public Scroller Scroller { get; private set; }

    public ScrollView(Vector2 size, Widget content)
    {
        Size = size;
        Content = content;
    }

    private const float BarW = 0.08f, BarGap = 0.06f;
    // 右の棒と間の幅 (中身の幅 = Size.x - BarSpace)
    internal const float BarSpace = BarW + BarGap;

    public override GameObject Build(Transform parent, BuildCtx ctx, float maxWidth, out Vector2 size)
    {
        var view = Node("ScrollView", parent, ctx.Layer);
        view.AddComponent<SortingGroup>();
        float innerW = Size.x - BarW - BarGap;

        var maskGo = Node("Mask", view.transform, ctx.Layer);
        maskGo.transform.localPosition = new Vector3(-(BarW + BarGap) / 2f, 0f, 0f);
        var mask = maskGo.AddComponent<SpriteMask>();
        mask.sprite = UiAssets.Blank;
        // 欄の中の物 (順 1 以上) より先に型板を書く
        mask.sortingOrder = 0;
        var mb = mask.sprite ? mask.sprite.bounds.size : Vector3.one;
        maskGo.transform.localScale = new Vector3(innerW / Math.Max(mb.x, 0.0001f), Size.y / Math.Max(mb.y, 0.0001f), 1f);

        // 当たり判定 (ホイールとドラッグ・欄の外の押下を止める) は Scroller より先に付ける
        var scrollGo = Node("Scroller", view.transform, ctx.Layer);
        scrollGo.transform.localPosition = new Vector3(0f, 0f, 0.05f);
        var hit = scrollGo.AddComponent<BoxCollider2D>();
        hit.size = Size;

        var innerGo = Node("Inner", view.transform, ctx.Layer);
        innerGo.transform.localPosition = new Vector3(-(BarW + BarGap) / 2f, 0f, -0.05f);

        var track = Node("Track", view.transform, ctx.Layer);
        track.transform.localPosition = new Vector3(Size.x / 2f - BarW / 2f, 0f, -0.02f);
        var trackSr = track.AddComponent<SpriteRenderer>();
        trackSr.sprite = UiAssets.Blank;
        trackSr.color = new Color(1f, 1f, 1f, 0.15f);
        trackSr.sortingOrder = 1;
        track.transform.localScale = new Vector3(BarW / Math.Max(mb.x, 0.0001f), Size.y / Math.Max(mb.y, 0.0001f), 1f);

        var bar = Node("Bar", view.transform, ctx.Layer);
        bar.transform.localPosition = new Vector3(Size.x / 2f - BarW / 2f, 0f, -0.04f);
        var barSr = bar.AddComponent<SpriteRenderer>();
        barSr.sprite = UiAssets.Box;
        barSr.drawMode = SpriteDrawMode.Sliced;
        float barH = Math.Max(Size.y * 0.25f, 0.3f);
        barSr.size = new Vector2(BarW, barH);
        barSr.color = new Color(0.75f, 0.9f, 0.9f, 1f);
        barSr.sortingOrder = 2;
        bar.AddComponent<BoxCollider2D>().size = new Vector2(BarW * 2f, barH);
        var sb = bar.AddComponent<Scrollbar>();
        // 本編のボタンの管理役は当てた物すべての OnMouseOver/Out を呼ぶので、空でも作っておく
        sb.OnMouseOver = new UnityEngine.Events.UnityEvent();
        sb.OnMouseOut = new UnityEngine.Events.UnityEvent();
        sb.graphic = barSr;
        sb.trackGraphic = trackSr;

        var scroller = scrollGo.AddComponent<Scroller>();
        scroller.OnMouseOver = new UnityEngine.Events.UnityEvent();
        scroller.OnMouseOut = new UnityEngine.Events.UnityEvent();
        scroller.Inner = innerGo.transform;
        scroller.allowX = false;
        scroller.allowY = true;
        scroller.active = true;
        scroller.MouseMustBeOverToScroll = true;
        // 本編の Scroller は ClickMask があれば毎フレームそれでマウスが欄の上かを見る。無いとボタンの管理役が
        // 欄を「いちばん手前」に選んだ時しかホイールが効かず、欄の中のボタンや背景に取られて一度も効かない (実測)
        scroller.ClickMask = hit;
        Live.Add(scroller);
        ApplyFront(scroller, FrontWindow());
        scroller.ScrollbarY = sb;
        scroller.ScrollbarYBounds = new FloatRange(-Size.y / 2f + barH / 2f, Size.y / 2f - barH / 2f);
        sb.parent = scroller;
        Scroller = scroller;

        Inner = new UiScreen(innerGo.transform) { ClickMask = hit, Anchor = Align.Center, MaxWidth = innerW, BaseOrder = 10, Lazy = new List<LazyRow>() };
        ctx.Screens.Add(Inner);
        SetContent(Content);
        size = Size;
        if (More != null && !Growing.Contains(this)) Growing.Add(this);
        OnBuiltView?.Invoke(this);
        return view;
    }

    // 中身を作り直す。Tag があれば前の位置へ
    public void SetContent(Widget content)
    {
        if (Inner == null || !Inner.Alive) return;
        // 組んだ直後 (中身がまだ無い) は位置が 0 なので控えない (控えると前の位置を消してしまう)
        if (_filled) Remember();
        _filled = true;
        Content = content;
        var go = Inner.Set(content);
        float h = _height = Inner.LastSize.y;
        _bottom = -h / 2f;
        if (go)
        {
            // 中身の上端を欄の上端に
            go.transform.localPosition = new Vector3(0f, Size.y / 2f - h / 2f, 0f);
            Masked(go.transform);
        }
        // 後から中身を作る行がある欄は、その行が自分で出し入れするので、まとまりには分けない
        if (go && Inner.Lazy.Count > 0) PlaceLazy(go.transform);
        else BuildCells(go ? go.transform : null);
        var s = Scroller;
        if (!s) return;
        s.SetBounds(new FloatRange(0f, Math.Max(0f, h - Size.y)), null);
        float y = Tag != null && Positions.TryGetValue(Tag, out var p) ? p : 0f;
        var ip = s.Inner.localPosition;
        s.Inner.localPosition = new Vector3(ip.x, Math.Clamp(y, 0f, Math.Max(0f, h - Size.y)), ip.z);
        s.UpdateScrollBars();
        if (s.ScrollbarY) s.ScrollbarY.gameObject.SetActive(h > Size.y);
        ApplyCells();
        ApplyLazy(true);
    }

    // ---- 中身の続きを下に足す ----

    private float _height, _bottom;
    private static readonly List<ScrollView> Growing = new();

    // 下の残りが欄 1 つ分を切ったら毎フレーム呼ぶ。続きを Append で足し、もう無ければ false
    public Func<bool> More;

    private bool Grow()
    {
        if (!_content || !Scroller || More == null) return false;
        if (!Scroller.gameObject.activeInHierarchy || _height - Size.y - Scroller.Inner.localPosition.y > Size.y) return true;
        return More();
    }

    // 高さの決まらない行が何百も続く一覧を、スクロールで近づいた分だけ作る時に使う (LazyRow とは一緒に使わない)
    public void Append(Widget w, float gap)
    {
        if (Inner == null || !Inner.Alive || !_content) return;
        var go = Inner.Append(w, _content, Inner.BaseOrder + 2, out var size);
        if (!go) return;
        float center = _bottom - gap - size.y / 2f;
        go.transform.localPosition = new Vector3(0f, center, 0f);
        Masked(go.transform);
        _bottom = center - size.y / 2f;
        _height = Inner.LastSize.y / 2f - _bottom;
        if (_cells.Count > 0) Collect(_content, go.transform);
        else BuildCells(_content);
        ApplyCells();
        var s = Scroller;
        if (!s) return;
        s.SetBounds(new FloatRange(0f, Math.Max(0f, _height - Size.y)), null);
        s.UpdateScrollBars();
        if (s.ScrollbarY) s.ScrollbarY.gameObject.SetActive(_height > Size.y);
    }

    // ---- 見える所へ来てから中身を作る行 ----

    private static readonly List<ScrollView> LazyViews = new();
    private const double LazyMs = 4.0;   // 見えていない行を先回りで作る時間 (1 フレーム)
    private float _lazyY = float.NaN;
    private bool _lazyLeft;              // まだ作っていない行がある

    // 見えている行も 1 フレームに 1 行ほどずつ作る (開いた時に引っ掛からないように。作り直しでは付けない = ちらつかせない)
    public bool Gradual;

    private void PlaceLazy(Transform root)
    {
        _cells.Clear();
        _cellSpans.Clear();
        _content = root;
        _lazyY = float.NaN;
        _lazyLeft = true;
        foreach (var r in Inner.Lazy) r.Y = root.InverseTransformPoint(r.Root.position).y;
        if (!LazyViews.Contains(this)) LazyViews.Add(this);
    }

    private static bool Late(long start) =>
        (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > LazyMs;

    // 見えている行はすぐ作る。欄 1 つ分だけ上下に広い範囲の行は、時間を区切って先に作っておく
    private void ApplyLazy(bool first)
    {
        if (Inner == null || Inner.Lazy.Count == 0 || !_content || !Scroller) return;
        _lazyY = Scroller.Inner.localPosition.y;
        float offset = _lazyY + _content.localPosition.y, half = Size.y / 2f;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        bool filled = false, spent = first; // 組んだフレームは見える所だけ
        _lazyLeft = false;
        foreach (var r in Inner.Lazy)
        {
            float away = Math.Abs(r.Y + offset) - r.Size.y / 2f - half;
            bool near = away < Size.y;
            r.Show(near);
            if (r.Filled) continue;
            bool due = away < 0f;
            // 見えている行: 少しずつ作る時は、このフレームの時間を使い切るまで (必ず 1 行は進む)
            if (due ? !Gradual || !filled || !Late(start) : near && !spent)
            {
                r.Fill(true);
                filled = true;
                spent |= Late(start);
            }
            else if (near) _lazyLeft = true;
        }
    }

    private void BuildCells(Transform root)
    {
        _cells.Clear();
        _cellSpans.Clear();
        _content = root;
        _cellsY = float.NaN;
        if (!root || root.GetComponentsInChildren<Renderer>(true).Length <= SplitAbove) return;
        for (int i = 0; i < root.childCount; i++) Collect(root, root.GetChild(i));
        if (_cells.Count > 0 && !Split.Contains(this)) Split.Add(this);
    }

    // 物が多いまとまりは子に分ける (分けた親が自分で持つ絵は、いつも有効のまま)
    private void Collect(Transform root, Transform t)
    {
        var rs = t.GetComponentsInChildren<Renderer>(true);
        if (rs.Length == 0) return;
        if (rs.Length > CellMax && t.childCount > 0)
        {
            for (int i = 0; i < t.childCount; i++) Collect(root, t.GetChild(i));
            return;
        }
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (var r in rs)
        {
            // 字の網がまだ作られていない物は大きさが 0 (位置もあてにならない) なので、置き場の位置で数える
            var b = r.bounds;
            float min, max;
            if (b.size.sqrMagnitude > 0f) { min = b.min.y; max = b.max.y; }
            else min = max = r.transform.position.y;
            lo = Math.Min(lo, min);
            hi = Math.Max(hi, max);
        }
        var p = t.position;
        _cells.Add(t);
        _cellSpans.Add(new Vector2(root.InverseTransformPoint(new Vector3(p.x, lo, p.z)).y, root.InverseTransformPoint(new Vector3(p.x, hi, p.z)).y));
    }

    // 欄の上下に欄 1 つ分ずつの余白を取り、その中に掛かるまとまりだけを有効にする。
    // 組んでいる最中は欄の置き場がまだ決まっていないので、欄の中の座標 (スクロールの量と中身の置き場) で求める
    private void ApplyCells()
    {
        if (_cells.Count == 0 || !_content || !Scroller) return;
        _cellsY = Scroller.Inner.localPosition.y;
        float offset = _cellsY + _content.localPosition.y;
        float half = Size.y / 2f * 3f;
        float top = half - offset, bottom = -half - offset;
        for (int i = 0; i < _cells.Count; i++)
        {
            var t = _cells[i];
            if (!t) continue;
            var span = _cellSpans[i];
            bool on = span.x <= top && span.y >= bottom;
            if (t.gameObject.activeSelf != on) t.gameObject.SetActive(on);
        }
    }

    // 毎フレーム: 分けた欄のうち、スクロールした物だけ有効なまとまりを入れ替える
    public static void TickAll()
    {
        for (int i = Split.Count - 1; i >= 0; i--)
        {
            var v = Split[i];
            if (!v._content || !v.Scroller || v._cells.Count == 0) { Split.RemoveAt(i); continue; }
            if (v.Scroller.Inner.localPosition.y != v._cellsY) v.ApplyCells();
        }
        for (int i = Growing.Count - 1; i >= 0; i--)
            if (!Growing[i].Grow()) Growing.RemoveAt(i);
        for (int i = LazyViews.Count - 1; i >= 0; i--)
        {
            var v = LazyViews[i];
            if (!v._content || !v.Scroller || v.Inner.Lazy.Count == 0) { LazyViews.RemoveAt(i); continue; }
            if (v._lazyLeft || v.Scroller.Inner.localPosition.y != v._lazyY) v.ApplyLazy(false);
        }
    }

    // 窓が開いている間は窓の外の欄のホイールを止める。Scroller は手前に何があっても ClickMask の範囲だけを見るので、
    // 窓と重なった奥の欄も一緒に動いてしまう。窓を開け閉めした時に呼ぶ
    internal static void FrontChanged()
    {
        var front = FrontWindow();
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var s = Live[i];
            if (!s) { Live.RemoveAt(i); continue; }
            ApplyFront(s, front);
        }
    }

    private static Transform FrontWindow() => UiWindow.IsOpen ? UiWindow.Current.Root.transform : null;

    private static void ApplyFront(Scroller s, Transform front) =>
        s.ScrollWheelSpeed = front && !s.transform.IsChildOf(front) ? 0f : WheelSpeed;

    // 中身の上端からの位置 y を欄の上端に (端で止める)
    public void ScrollTo(float y)
    {
        var s = Scroller;
        if (!s) return;
        var b = s.ContentYBounds;
        var p = s.Inner.localPosition;
        s.Inner.localPosition = new Vector3(p.x, Math.Clamp(y, b.min, b.max), p.z);
        s.UpdateScrollBars();
        ApplyCells();
        ApplyLazy(false);
    }

    // 今のスクロールの位置を控える (画面を閉じる前に呼ぶ)
    public void Remember()
    {
        if (Tag != null && Scroller) Positions[Tag] = Scroller.Inner.localPosition.y;
    }

    // 欄の中の絵と字を、欄の内側だけに描くようにする
    internal static void Masked(Transform root)
    {
        foreach (var sr in root.GetComponentsInChildren<SpriteRenderer>(true))
            sr.maskInteraction = SpriteMaskInteraction.VisibleInsideMask;
        foreach (var t in root.GetComponentsInChildren<TextMeshPro>(true))
            t.fontSharedMaterial = UiAssets.MaskedFont(t.fontSharedMaterial);
    }
}
