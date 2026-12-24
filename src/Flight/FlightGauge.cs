using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の戦いの目盛りの棒: 斜めの板を並べ、減った分は一瞬白く光ってから端から消える (どれだけ持っていかれたかが読める)。
// 絵を触るのは目盛りの状態が変わった時だけ (毎フレームは数の比べだけ)
internal sealed class FlightGauge
{
    private const float Hold = 0.35f, Drop = 0.035f; // 減った目盛りが光って残る秒・消えていく間隔
    private readonly SpriteRenderer[] _seg;
    private readonly byte[] _state; // 0 = 空・1 = 残り・2 = 減ったばかり
    private int _lit = -1, _trail;
    private float _next;
    private Color _col;
    internal bool Trail = true; // 減った分を光らせるか

    internal FlightGauge(Transform parent, Vector3 first, int n, float pitch, float scale)
    {
        _seg = new SpriteRenderer[n];
        _state = new byte[n];
        for (int i = 0; i < n; i++)
        {
            var at = new Vector3(first.x + pitch * i, first.y, first.z);
            Part(parent, "flt_hud_slot", at, scale, 400f).color = new Color(1f, 1f, 1f, 0.28f);
            at.z -= 0.02f;
            _seg[i] = Part(parent, "flt_hud_seg", at, scale, 400f);
            _seg[i].enabled = false;
        }
    }

    internal static SpriteRenderer Part(Transform parent, string art, Vector3 pos, float scale, float ppu)
    {
        var go = new GameObject(art) { layer = 5 };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = new Vector3(scale, scale, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = ButtonIcons.Load(art, ppu, new Vector2(0.5f, 0.5f));
        return sr;
    }

    internal void Reset() => _lit = -1;

    // f = 残りの割合。目盛り 1 つでも減ったら真
    internal bool Set(float f, Color col, float now)
    {
        int n = _seg.Length, lit = f <= 0f ? 0 : System.Math.Clamp((int)System.MathF.Ceiling(f * n - 0.001f), 1, n);
        bool first = _lit < 0, down = !first && lit < _lit, tint = first || col != _col;
        if (first) _trail = lit;
        // 減り続けている間も、先に減った分から消していく (光った目盛りが溜まると残りが読めない)
        if (down && _trail == _lit) _next = now + Hold;
        _lit = lit;
        _col = col;
        if (_trail < lit || !Trail) _trail = lit;
        else if (_trail > lit && now >= _next) { _trail--; _next = now + Drop; }
        for (int i = 0; i < n; i++)
        {
            byte s = (byte)(i < lit ? 1 : i < _trail ? 2 : 0);
            if (s == _state[i] && !(tint && s == 1)) continue;
            _state[i] = s;
            _seg[i].enabled = s != 0;
            if (s != 0) _seg[i].color = s == 1 ? col : new Color(1f, 0.93f, 0.85f, 1f);
        }
        return down;
    }
}
