using System;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 大きさの決まった行。スクロール欄の中では、見える所へ来た時に初めて中身を作り、離れたら隠す
// (役職が何十あっても、開いた時に作るのは見えている数枚だけ)。欄の外ではその場で作る
internal sealed class LazyRow : Widget
{
    private const int InnerOrder = 30; // 欄の中の描く順 (欄の地より手前)

    public readonly Vector2 Size;
    private readonly Func<Widget> _make;
    private GameObject _go;
    private UiScreen _screen;

    // 中身の根から見た真ん中の高さ (スクロール欄が決める)
    public float Y;
    public bool Filled { get; private set; }
    public Action OnFilled;   // 中身を作った後
    public Transform Root => _go ? _go.transform : null;

    public LazyRow(Vector2 size, Func<Widget> make)
    {
        Size = size;
        _make = make;
    }

    public override GameObject Build(Transform parent, BuildCtx ctx, float maxWidth, out Vector2 size)
    {
        size = Size;
        _go = Node("LazyRow", parent, ctx.Layer);
        _screen = new UiScreen(_go.transform) { MaxWidth = Size.x, ClickMask = ctx.ClickMask, BaseOrder = InnerOrder };
        ctx.Screens.Add(_screen);
        if (ctx.Lazy != null) ctx.Lazy.Add(this);
        else Fill(false);
        return _go;
    }

    // 中身を作る (masked = 欄の内側だけに描く)
    public void Fill(bool masked)
    {
        if (Filled || !_go) return;
        Filled = true;
        _screen.Set(_make());
        if (masked) ScrollView.Masked(_go.transform);
        OnFilled?.Invoke();
    }

    public void Show(bool on)
    {
        if (_go && _go.activeSelf != on) _go.SetActive(on);
    }
}
