using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 床を割って這い広がる根の絵 1 か所分 (立体で描いた 32 段の育ち・Resources/Icons/abyss_blight_creep.png)。
// 出る時は芯が床を割って根が這い広がる (段を上へ重ねて濃くしていく)・消える時は根が芯へ引っ込みながら枯れて褪せる。
// 描く順は上に立つ人より常に先 (絵の上端の高さで決める)。人との前後は画素ごとの奥行きで決まる (FloorDepth)。何か所でも同時に出せる。
internal sealed class CreepArt
{
    internal const string Sheet = "abyss_blight_creep";
    internal const int Frames = 32, Rows = 4;
    internal const float Ppu = 200f;
    // 芯の根元の、絵の中の位置 (左下から割合) と絵の大きさ (単位)。make_creep.py の creep_meta.json
    internal const float PivotX = 0.5307f, PivotY = 0.484f, W = 488f / Ppu, H = 219f / Ppu;
    private const float GrowSec = 3.2f, WitherSec = 1.6f;

    private static Sprite[] _frames;   // 段の絵は全部の根で共用
    private GameObject _go;
    private SpriteRenderer _a, _b;
    private float _t;          // 育ちの進み 0..1
    private float _from;       // 動きの始まり (Time.time)
    private float _withFrom;   // 枯れ始めの育ち
    private int _mode;         // 0 = 無い・1 = 育つ・2 = 育ちきった・3 = 枯れる
    private int _shown = -1;
    private readonly string _name;

    internal CreepArt(string name) { _name = name; }

    internal static bool Ready => ButtonIcons.Has(Sheet);

    internal static Sprite[] Art() => _frames ??= ButtonIcons.Frames(Sheet, Frames, Ppu, Rows);

    internal bool Active => _mode != 0;

    internal void Grow(Vector2 at)
    {
        Clear();
        _frames ??= ButtonIcons.Frames(Sheet, Frames, Ppu, Rows);
        if (_frames == null) return;
        _go = FxRoot.New(_name);
        float top = (1f - PivotY) * H;
        _go.transform.position = FxMath.V3(at.x - (PivotX - 0.5f) * W, at.y - (PivotY - 0.5f) * H, (at.y + top) / 1000f + 0.0006f);
        _a = Layer("a", 0f);
        _b = Layer("b", -0.00001f);
        RoleState.Match.Bind(_go);
        _mode = 1;
        _from = Time.time;
        _t = 0f;
        _shown = -1;
        Show(0f, 1f);
        Rewind.Undo(_ => Clear()); // 根が出る前へ戻ると消える
    }

    private SpriteRenderer Layer(string name, float z)
    {
        var go = FxRoot.New(name, _go.layer, _go.transform);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        var mat = FloorDepth.ForSheet(Sheet);
        if (mat) sr.sharedMaterial = mat;
        sr.enabled = false;
        return sr;
    }

    internal void Wither()
    {
        if (_mode == 0 || _mode == 3) return;
        _mode = 3;
        _from = Time.time;
        _withFrom = _t;
    }

    internal void Clear()
    {
        if (_go) Object.Destroy(_go);
        _go = null;
        _a = _b = null;
        _mode = 0;
        _shown = -1;
    }

    // 毎フレーム (使い手の Tick から・動いている間だけ Unity に触る)
    internal void Tick()
    {
        if (_mode == 0 || _mode == 2) return;
        if (!_go) { _mode = 0; return; }
        if (RewindPlayback.Active) return;
        float k = (Time.time - _from) / (_mode == 1 ? GrowSec : WitherSec);
        if (_mode == 1)
        {
            // 床を割る始めは速く、這い広がる終わりはゆっくり
            float g = FxMath.Clamp01(k);
            _t = 1f - (1f - g) * (1f - g);
            Show(_t, 1f);
            if (k >= 1f) _mode = 2;
            return;
        }
        // 枯れる: 根が芯へ引っ込み、色が抜けて褪せる (後半で消える)
        float u = FxMath.Clamp01(k);
        _t = _withFrom * (1f - u * u);
        Show(_t, 1f - FxMath.Clamp01((u - 0.45f) / 0.55f), u);
        if (u >= 1f) Clear();
    }

    // 段の間は、次の段の絵を上へ重ねて濃くしていく
    private void Show(float t, float alpha, float dry = 0f)
    {
        if (!_a || !_b) return;
        float f = t * (Frames - 1);
        int k = FxMath.Min((int)f, Frames - 1);
        if (k != _shown)
        {
            _shown = k;
            _a.sprite = _frames[k];
            _a.enabled = true;
            _b.enabled = k < Frames - 1;
            if (k < Frames - 1) _b.sprite = _frames[k + 1];
        }
        // 枯れると樹皮の色が灰へ寄り、暗くなる
        float g = 1f - 0.45f * dry;
        _a.color = FxMath.Rgba(g, g * (1f - 0.08f * dry), g * (1f - 0.12f * dry), alpha);
        _b.color = FxMath.Rgba(g, g * (1f - 0.08f * dry), g * (1f - 0.12f * dry), alpha * FxMath.Clamp01(f - k));
    }

    internal string Stat() => $"art(mode={_mode} t={_t:0.00} frame={_shown})";
}
