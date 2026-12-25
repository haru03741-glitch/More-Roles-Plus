using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の戦いの間、2D の船内にいる人の画面の灯り。画面を点滅させずに、船が襲われていることと傷み具合を伝える。
//   ふだん = 船体の耐久が減るほど、数秒かけて暗く冷たい色へ沈む (歩くのに困らない暗さで止める)
//   大きな一撃 = 灯りが一度だけ落ちかけて、ゆっくり戻る (続けて当たっても間を空ける。速い明滅は目に負担なので作らない)
//   残りわずか = 画面の縁だけがゆっくり赤く染まっていく (脈打たせない)。サボタージュの光を切っている端末には出さない
internal static class ShipLamps
{
    private const float DimNew = 0.22f, DimWorn = 0.46f, DimMax = 0.7f; // 無傷・壊れる寸前・一撃が重なった時の濃さ
    private const float Settle = 0.45f;                                  // 沈む・戻る速さ (1/秒)
    private const float SagFrom = 0.4f, SagDepth = 0.34f, SagGap = 2.5f; // 灯りが落ちかける一撃の強さ・深さ・間
    private const float SagFall = 0.12f, SagHold = 0.14f, SagBack = 1.3f;
    private const float EdgeAlpha = 0.62f, EdgeSettle = 1.2f;
    private const float BackZ = 20f; // 画面のボタンと字より奥 (HUD のカメラは世界の後に描くので、世界には掛かる)
    private const float Step = 0.003f; // これより小さい変化は書かない

    private static GameObject _root;
    private static bool _made; // 出していない間は Unity の物に触らない
    private static SpriteRenderer _dark, _red;
    private static Sprite _white, _rim;
    private static float _dim, _edge, _sagAt = -9f, _sagPower, _darkSent, _redSent, _aspect, _sizeAt;
    private static int _gen = -1;

    // 強い衝撃が来た (0〜1 ほど)
    internal static void Hit(float power)
    {
        if (power < SagFrom || Time.time < _sagAt + SagGap) return;
        _sagAt = Time.time;
        _sagPower = FxMath.Min(1f, power);
    }

    // 毎フレーム。visible = 2D の船内が見えている間
    internal static void Tick(float dt, bool visible)
    {
        bool on = Battle.Active;
        if (!on && !_made) { _dim = _edge = 0f; return; }
        if (_gen != Terrain.GameClock.TerrainGen) { _gen = Terrain.GameClock.TerrainGen; _dim = _edge = 0f; Drop(); }
        // 隠れている間の暗さは、その場面の幕が受け持つ
        float dim = 0f, edge = 0f;
        if (on && !Hide.Hidden)
        {
            dim = DimNew + (DimWorn - DimNew) * (1f - FxMath.Clamp01(Battle.HullHp / Battle.HullMax));
            if (Battle.Late && Menu.ClientOptions.SabotageFlash.Value) edge = 1f - 0.65f * FxMath.Clamp01(Battle.Left / Battle.LateSec);
        }
        // 3D の席や会議の間も進めておく (戻った時に今の暗さから始まる)
        _dim += (dim - _dim) * FxMath.Min(1f, dt * Settle);
        _edge += (edge - _edge) * FxMath.Min(1f, dt * EdgeSettle);
        if (!visible) { Drop(); return; }
        float a = FxMath.Min(DimMax, _dim + Sag(Time.time - _sagAt));
        float r = _edge * EdgeAlpha;
        if (a < Step && r < Step) { if (!on) Drop(); else Paint(0f, 0f); return; }
        if (!_root && !Make()) return;
        if (Time.time >= _sizeAt) Fit();
        Paint(a, r);
    }

    private static float Sag(float t)
    {
        if (t < 0f || t > SagFall + SagHold + SagBack) return 0f;
        float k = t < SagFall ? t / SagFall : t < SagFall + SagHold ? 1f : 1f - (t - SagFall - SagHold) / SagBack;
        return SagDepth * _sagPower * k * k * (3f - 2f * k);
    }

    private static void Paint(float a, float r)
    {
        if (!_root) return;
        if (FxMath.Abs(a - _darkSent) > Step) { _darkSent = a; _dark.color = FxMath.Rgba(0.008f, 0.02f, 0.05f, a); }
        if (FxMath.Abs(r - _redSent) > Step) { _redSent = r; _red.color = FxMath.Rgba(0.42f, 0.015f, 0.02f, r); }
    }

    private static bool Make()
    {
        _root = Roles.FxRoot.NewHud("MrpShipLamps");
        if (!_root) return false;
        _made = true;
        _root.transform.localPosition = FxMath.V3(0f, 0f, BackZ);
        if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpShipLampsWhite");
        // 縁だけ濃く、真ん中は何も掛からない (人と床の色を変えない)
        if (!_rim) _rim = FxSprites.Rect(96, 54, (x, y) =>
        {
            float d = FxMath.Sqrt(x * x * 3.4f + y * y * 3.4f), k = FxMath.Clamp01((d - 0.55f) / 0.72f);
            return k * k * (3f - 2f * k);
        }, "MrpShipLampsRim");
        _dark = Board("dark", _white, 0f);
        _red = Board("rim", _rim, -0.01f);
        _darkSent = _redSent = -1f;
        _aspect = 0f;
        Fit();
        return true;
    }

    private static SpriteRenderer Board(string name, Sprite sprite, float z)
    {
        var go = Roles.FxRoot.New(name, _root.layer, _root.transform);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        sr.color = FxMath.Rgba(0f, 0f, 0f, 0f);
        return sr;
    }

    // 窓の形が変わっても画面の隅まで覆う
    private static void Fit()
    {
        _sizeAt = Time.time + 0.5f;
        var hud = Vanilla.Hud;
        var cam = hud ? hud.UICamera : null;
        float h = cam ? cam.orthographicSize * 2f : 6f, aspect = cam ? cam.aspect : 1.78f;
        if (FxMath.Abs(aspect - _aspect) < 0.001f) return;
        _aspect = aspect;
        Cover(_dark, h * aspect + 1f, h + 1f);
        Cover(_red, h * aspect + 0.1f, h + 0.1f);
    }

    private static void Cover(SpriteRenderer sr, float w, float h)
    {
        var b = sr.sprite.bounds.size;
        sr.transform.localScale = FxMath.V3(w / b.x, h / b.y, 1f);
    }

    private static void Drop()
    {
        if (!_made) return;
        _made = false;
        if (_root) Object.Destroy(_root);
        _root = null;
        _dark = _red = null;
    }

    internal static string Stat() => $"lamps(shown={(_root ? 1 : 0)} dim={_dim:0.00} edge={_edge:0.00} dark={_darkSent:0.00} red={_redSent:0.00} sag={Time.time - _sagAt:0.0}s)";
}
