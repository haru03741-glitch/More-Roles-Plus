using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 物を置く能力の置き方 (Ability.Place)。1 回目に押すと置く物の形が自分の前に出て、もう一度押すとそこへ置く。
// 形は置ける所なら青、置けない所なら赤。前は最後に歩いた向きで、置いた人の体に掛からない所まで離す。
// 形は押した本人の画面にだけ出す (後で明かす物の場所を他の人へ漏らさない)
public sealed class PlaceSpec
{
    // 置く物の絵 (原点 = 床の点)。まだ読めていなければ null (読めるまで形を出さない)
    public Func<Sprite> Ghost { get; init; }
    // 絵を床の点からずらす量 (絵の原点が床の点でない物)
    public Vector2 GhostOffset { get; init; }
    // 絵の大きさの倍率 (null = 1・本編の部品を船の倍率のまま置く物)
    public Func<float> GhostScale { get; init; }
    // 置いた後の物が画面で占める範囲 (床の点からの 左, 右, 下, 上)。null = 絵の範囲。形より大きく伸びる物 (ポータルの門) に
    public Vector4? ArtBox { get; init; }
    // 今は置く能力か (null = いつも)。false の間は普通の押し (OnUse) になる (置き終わった後に片付けへ切り替わる能力)
    public Func<bool> When { get; init; }
    // 船をスケルドへ替えている間も置ける物か (戻る時に、持ち主の役職が片付ける)
    public bool Away { get; init; }
    // 床の上で物が占める半径 (壁・端末・人との間を見る)
    public float Radius { get; init; } = 0.3f;
    // 置ける所か (足元, 置く点)。理由を返す (よければ null)。null = 決まった見方 (Placement.Why)
    public Func<Vector2, Vector2, string> Check { get; init; }
    // 置く (自分の端末で・置く点)。true = 置けた (待ち時間と回数を使う)
    public Func<Vector2, bool> OnPlace { get; init; }
}

internal static class Placement
{
    private const float AimSeconds = 8f;    // 狙ったまま放っておくとやめる
    private const float Gap = 0.12f;         // 置いた人の体と物の絵の間の隙間
    private const float BodyClear = 0.25f;   // 置く点のまわりに人が立っていない幅
    private const int CheckEvery = 5;        // 置けるかを見直す間隔 (FixedUpdate の回数)
    private const int ShipLayer = 9;
    private const float TouchSlack = 0.02f;

    // 置いた人の体の絵が占める四角 (足元からの距離)
    private const float BodyL = -0.34f, BodyR = 0.34f, BodyB = -0.14f, BodyT = 0.82f;

    private static readonly Color Ok = new(0.35f, 0.78f, 1f, 1f);
    private static readonly Color No = new(1f, 0.28f, 0.26f, 1f);
    private static readonly Color Soon = new(1f, 0.82f, 0.25f, 1f); // 置けるが、この先の会議で戸が閉まる区画 (飛行船)

    private static Ability _aiming;
    private static float _until;
    private static GameObject _ghost;
    private static SpriteRenderer _sr;
    private static Sprite _source;
    private static float _artL, _artR, _artB, _artT;
    private static float _dirX = 1f, _dirY;
    private static float _reach;
    private static bool _reachDirty = true;
    private static Vector2 _at;
    private static bool _valid;
    private static bool _later, _laterTold;
    private static int _tick;
    private static float _flashUntil;
    private static Ability _ghostFailed;
    internal static string LastWhy = "-";

    internal static bool Aiming => _aiming != null;

    // この押しを置く能力として扱うか
    internal static bool Active(Ability a)
    {
        if (a.Place == null) return false;
        try { return a.Place.When == null || a.Place.When(); }
        catch (Exception e) { Plugin.Logger.LogError($"{a.Role?.Id} place when: {e}"); return false; }
    }
    internal static Vector2 AimPoint => _at;
    internal static bool AimValid => _valid;

    // ボタンを押した (自分の端末)。true = 置いた
    internal static bool Press(Ability a, PlayerControl lp)
    {
        if (_aiming != a)
        {
            Cancel();
            Begin(a, lp);
            return false;
        }
        Follow(lp);
        _valid = (LastWhy = Why(a, lp.GetTruePosition(), _at)) == null;
        if (!_valid)
        {
            // 葬儀場などの中では、どこへ向けても置けない物がある。向きを変えて探し続けないよう、訳を伝える
            Vector2 me = lp.GetTruePosition();
            if (Annex.InArea(me.x, me.y) && a.Role is not Impostor.Architect) { Cancel(); PortKit.Notice(new Text("Placement.NoAnnex").ToString()); return false; }
            _flashUntil = Time.time + 0.35f;
            Paint();
            return false;
        }
        var at = _at;
        bool placed;
        try { placed = a.Place.OnPlace != null && a.Place.OnPlace(at); }
        catch (Exception e) { Plugin.Logger.LogError($"{a.Role?.Id} place: {e}"); placed = false; }
        if (!placed)
        {
            _flashUntil = Time.time + 0.35f;
            Paint();
            return false;
        }
        Cancel();
        return true;
    }

    private static void Begin(Ability a, PlayerControl lp)
    {
        _aiming = a;
        _ghostFailed = null;
        _until = Time.time + AimSeconds;
        _tick = 0;
        _source = null;
        _reachDirty = true;
        // 向きは今の体の向き (止まっている時は左右だけ分かる)
        bool left = lp.cosmetics && lp.cosmetics.FlipX;
        _dirX = left ? -1f : 1f;
        _dirY = 0f;
        a.Button?.SetLabel(new Text("Ability.PlaceHere").ToString());
        Follow(lp);
        _valid = (LastWhy = Why(a, lp.GetTruePosition(), _at)) == null;
        _laterTold = false;
        Warn();
        Paint();
    }

    // この先の会議で閉まる区画なら形を黄色にし、狙い始めてから 1 回だけ訳を伝える
    private static void Warn()
    {
        _later = _valid && Maps.SkyGates.Later(_at.x, _at.y);
        if (!_later || _laterTold) return;
        _laterTold = true;
        PortKit.Notice(new Text("Placement.Later").ToString());
    }

    // 狙うのをやめる (形を消し、ボタンを元へ)
    internal static void Cancel()
    {
        var a = _aiming;
        _aiming = null;
        if (_ghost) UnityEngine.Object.Destroy(_ghost);
        _ghost = null;
        _sr = null;
        _source = null;
        if (a?.Button == null) return;
        a.Button.SetLabel(a.Label.ToString());
        a.Button.ShowGauge(0f, 1f, null);
    }

    // 毎 FixedUpdate (狙っている間だけ中身が動く)
    internal static void Tick(RoleBase local)
    {
        var a = _aiming;
        if (a == null) return;
        var lp = PlayerControl.LocalPlayer;
        if (Time.time >= _until || local == null || a.Role != local || local.Lifespan == null || local.Lifespan.IsDead
            || !lp || lp.Data == null || lp.Data.IsDead || !lp.CanMove || lp.inVent || lp.onLadder || lp.inMovingPlat
            || Captive.Is(lp.PlayerId) || MeetingHud.Instance || ExileController.Instance || RewindPlayback.Active
            || a.UsesLeft == 0 || a.Locked || a.Button == null || a.Button.CoolingDown || !ModButton.HudShown || !Active(a))
        {
            Cancel();
            return;
        }
        // 歩いた向きを控える (止まったら最後の向きのまま)
        var v = lp.MyPhysics ? lp.MyPhysics.body.velocity : default;
        float vx = v.x, vy = v.y, len = FxMath.Sqrt(vx * vx + vy * vy);
        if (len > 0.3f)
        {
            float nx = vx / len, ny = vy / len;
            if (FxMath.Abs(nx - _dirX) > 0.01f || FxMath.Abs(ny - _dirY) > 0.01f) { _dirX = nx; _dirY = ny; _reachDirty = true; }
        }
        var before = _at;
        Follow(lp);
        bool moved = FxMath.Abs(before.x - _at.x) > 0.15f || FxMath.Abs(before.y - _at.y) > 0.15f;
        if ((moved && _tick >= 1) || ++_tick >= CheckEvery)
        {
            _tick = 0;
            _valid = (LastWhy = Why(a, lp.GetTruePosition(), _at)) == null;
            Warn();
        }
        Paint();
        a.Button.ShowGauge(_until - Time.time, AimSeconds, null);
    }

    // 置く点を足元と向きから決め、形を動かす
    private static void Follow(PlayerControl lp)
    {
        var a = _aiming;
        if (a == null) return;
        EnsureGhost(a);
        if (_reachDirty) { _reach = Reach(_dirX, _dirY); _reachDirty = false; }
        Vector2 feet = lp.GetTruePosition();
        _at = FxMath.V2(feet.x + _dirX * _reach, feet.y + _dirY * _reach);
        if (!_ghost) return;
        var off = a.Place.GhostOffset;
        // 奥行きは置いた後の物と同じ決め方 (人と同じく床の点の y)。少しだけ手前にして、同じ所の物に埋もれないように
        _ghost.transform.position = FxMath.V3(_at.x + off.x, _at.y + off.y, (_at.y + 0.3636f) / 1000f - 0.0004f);
    }

    // 置いた人の体の絵と物の絵が重ならない、向きに沿った一番近い距離
    private static float Reach(float dx, float dy)
    {
        float l = _artL, r = _artR, b = _artB, t = _artT;
        if (_source == null) { l = b = -0.3f; r = t = 0.3f; }
        for (float d = 0.2f; d < 3f; d += 0.04f)
        {
            float x = dx * d, y = dy * d;
            bool apart = x + r + Gap <= BodyL || x + l - Gap >= BodyR || y + t + Gap <= BodyB || y + b - Gap >= BodyT;
            if (apart) return d;
        }
        return 3f;
    }

    private static void EnsureGhost(Ability a)
    {
        if (_ghost && _source) return;
        if (_ghostFailed == a) return;
        Sprite sp, silhouette;
        try
        {
            sp = a.Place.Ghost?.Invoke();
            if (!sp) return;
            silhouette = Silhouette(sp);
        }
        catch (Exception e) { Plugin.Logger.LogError($"{a.Role?.Id} place ghost: {e}"); sp = silhouette = null; }
        // 形を作れなかった時は、狙っている間は作り直さない (置くこと自体はできる)
        if (!silhouette) { _ghostFailed = a; return; }
        _source = sp;
        float scale = 1f;
        try { scale = a.Place.GhostScale?.Invoke() ?? 1f; }
        catch (Exception e) { Plugin.Logger.LogError($"{a.Role?.Id} place scale: {e}"); }
        if (!(scale > 0f)) scale = 1f;
        var off = a.Place.GhostOffset;
        if (a.Place.ArtBox is Vector4 box) { _artL = box.x; _artR = box.y; _artB = box.z; _artT = box.w; }
        else
        {
            var bounds = sp.bounds;
            Vector3 mn = bounds.min, mx = bounds.max;
            _artL = mn.x * scale + off.x; _artR = mx.x * scale + off.x; _artB = mn.y * scale + off.y; _artT = mx.y * scale + off.y;
        }
        _reachDirty = true;
        if (_ghost) UnityEngine.Object.Destroy(_ghost);
        _ghost = FxRoot.New("MrpPlaceGhost");
        _sr = _ghost.AddComponent<SpriteRenderer>();
        _sr.sprite = silhouette;
        if (scale != 1f)
        {
            // 根は船の倍率を持つので、世界での大きさが scale になるよう割る (左右反転の船でも形は表向きのまま)
            var parent = _ghost.transform.parent;
            float ps = parent ? FxMath.Abs(parent.lossyScale.x) : 1f;
            float k = ps > 0f ? scale / ps : scale;
            var l = _ghost.transform.localScale;
            _ghost.transform.localScale = FxMath.V3(l.x < 0f ? -k : k, l.y < 0f ? -k : k, 1f);
        }
    }

    // 青か赤の半透明の形。少し明滅させ、断った直後は濃く光らせる
    private static void Paint()
    {
        if (!_sr) return;
        float now = Time.time;
        float pulse = 0.78f + 0.1f * FxMath.Sin(now * 7f);
        bool flash = now < _flashUntil;
        var c = !_valid || flash ? No : _later ? Soon : Ok;
        _sr.color = FxMath.Rgba(c.r, c.g, c.b, flash ? 1f : pulse);
    }

    // ---- 置ける所の決まった見方 ----

    // 置ける所か (理由・よければ null)。足元からその点まで壁や閉じた扉を越えず、床の上で、
    // ベント・端末・扉・はしごから離れていて、人が立っていないこと
    internal static string Why(Ability a, Vector2 feet, Vector2 at)
    {
        var spec = a.Place;
        if (Maps.SkyGates.Shut(at.x, at.y)) return "closed";
        try { return spec.Check != null ? spec.Check(feet, at) : Why(feet, at, spec.Radius); }
        catch (Exception e) { Plugin.Logger.LogError($"{a.Role?.Id} place check: {e}"); return "error"; }
    }

    internal static string Why(Vector2 feet, Vector2 at, float radius)
    {
        if (Maps.Athanasios.On)
        {
            // 飛行船は歩ける所の地図 (SolidMap) を持たない。足元から壁も家具も越えずに届くなら床の上
            if (!float.IsFinite(at.x) || !float.IsFinite(at.y)) return "bad point";
            if (!Maps.SkyGates.Clear(feet, at, radius)) return "behind a wall";
            if (NearFixture(at, radius + 0.1f)) return "fixture";
            return SomeoneAt(at, radius + BodyClear) ? "someone in the way" : null;
        }
        if (!SolidMap.Ensure() || !SolidMap.Valid) return "no map";
        if (!float.IsFinite(at.x) || !float.IsFinite(at.y)) return "bad point";
        if (SolidMap.Solid(at.x, at.y) || SolidMap.SealedAt(at.x, at.y)) return "solid";
        if (!Reachable(feet, at)) return "behind a wall";
        if (!TrickWall.FreeForPushWall(at)) return "not on floor";
        for (int k = 0; k < 4; k++)
        {
            float px = at.x + (k == 0 ? radius : k == 1 ? -radius : 0f), py = at.y + (k == 2 ? radius : k == 3 ? -radius : 0f);
            if (SolidMap.Solid(px, py)) return "narrow";
        }
        if (NearFixture(at, radius + 0.1f)) return "fixture";
        if (SomeoneAt(at, radius + BodyClear)) return "someone in the way";
        return null;
    }

    // ベント・端末・扉・はしごの近くか (置くと使えなくなる・重なって見える)
    internal static bool NearFixture(Vector2 at, float clear)
    {
        if (SolidMap.Valid && SolidMap.Solid(at.x, at.y)) return true;
        foreach (var col in Physics2D.OverlapCircleAll(at, clear, ~0))
        {
            if (!col) continue;
            if (TrickWall.IsDoor(col) || col.GetComponentInParent<Vent>() || col.GetComponentInParent<global::Console>() || col.GetComponentInParent<Ladder>()) return true;
        }
        return false;
    }

    internal static bool SomeoneAt(Vector2 at, float r)
    {
        var all = PlayerControl.AllPlayerControls;
        for (int i = 0; i < all.Count; i++)
        {
            var pc = all[i];
            if (!pc || pc.Data == null || pc.Data.IsDead || pc.inVent) continue;
            Vector2 q = pc.GetTruePosition();
            float dx = q.x - at.x, dy = q.y - at.y;
            if (dx * dx + dy * dy < r * r) return true;
        }
        return false;
    }

    // 足元から点まで歩ける所が続き、閉じた扉なども無いか (足元のすぐ近くは見ない: 壁際では地図の太らせた壁の中に立つ)
    internal static bool Reachable(Vector2 feet, Vector2 at)
    {
        float dx = at.x - feet.x, dy = at.y - feet.y, len = FxMath.Sqrt(dx * dx + dy * dy);
        if (len < 0.05f) return true;
        const float skip = 0.3f, step = 0.05f;
        for (float d = skip; d < len; d += step)
            if (SolidMap.Solid(feet.x + dx * d / len, feet.y + dy * d / len)) return false;
        if (SolidMap.Solid(at.x, at.y)) return false;
        // 線の判定は短い区間だと壁の継ぎ目を素通りするので、細い円を滑らせる
        foreach (var hit in Physics2D.CircleCastAll(feet, 0.1f, FxMath.V2(dx / len, dy / len), len, 1 << ShipLayer))
            if (hit.collider && !hit.collider.isTrigger && hit.distance > TouchSlack) return false;
        return true;
    }

    // ボット (狙えない) と確かめ用: 前の向きに置いた時の点。置けなければ近くを回って探す
    internal static bool DefaultSpot(Ability a, PlayerControl user, out Vector2 at)
    {
        Vector2 feet = user.GetTruePosition();
        bool left = user.cosmetics && user.cosmetics.FlipX;
        float dx = left ? -1f : 1f;
        float d = 0.3f + a.Place.Radius + Gap + 0.35f;
        at = FxMath.V2(feet.x + dx * d, feet.y);
        if (Why(a, feet, at) == null) return true;
        for (int k = 0; k < 12; k++)
        {
            float ang = k * (MathF.PI * 2f / 12);
            var c = FxMath.V2(feet.x + MathF.Cos(ang) * d, feet.y + MathF.Sin(ang) * d);
            if (Why(a, feet, c) != null) continue;
            at = c;
            return true;
        }
        return false;
    }

    // ---- 形の絵 ----

    private static readonly Dictionary<IntPtr, (Sprite src, Sprite made)> Silhouettes = new();

    // 絵の不透明な所を白く塗った形 (色は SpriteRenderer で付ける)。横の細い筋で、透けた投影に見せる
    private static Sprite Silhouette(Sprite sp)
    {
        // 元の絵が壊れた後に同じ Pointer を別の絵が取ることがあるので、元の絵も生きて同じかを見る
        if (Silhouettes.TryGetValue(sp.Pointer, out var done) && done.made && done.src && done.src == sp) return done.made;
        if (done.made) { UnityEngine.Object.Destroy(done.made.texture); UnityEngine.Object.Destroy(done.made); }
        var tex = sp.texture;
        var tr = sp.textureRect;
        int w = Math.Max(1, (int)tr.width), h = Math.Max(1, (int)tr.height);
        var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
        var prev = RenderTexture.active;
        Texture2D copy;
        try
        {
            if (!TexCopy.Blit(tex, rt)) return null;
            RenderTexture.active = rt;
            copy = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            copy.ReadPixels(new Rect(tr.x, tr.y, w, h), 0, 0);
        }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
        }
        // 1 画素ずつの添字は毎回 interop を通るので、手元の配列へ写してから書く
        int n = w * h;
        var il = copy.GetPixels32();
        var px = new byte[n * 4];
        System.Runtime.InteropServices.Marshal.Copy(Il2Array.Data(il), px, 0, px.Length);
        // 縁は濃く、中は薄く (形の輪郭が読める)。筋は絵の大きさによらず世界の長さで 0.04 ごと
        float ppu = sp.pixelsPerUnit;
        int band = Math.Max(2, (int)(0.04f * ppu));
        var outPx = new byte[n * 4];
        for (int y = 0; y < h; y++)
        {
            bool dim = (y / band) % 2 == 1;
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                byte a0 = px[i + 3];
                outPx[i] = outPx[i + 1] = outPx[i + 2] = 255;
                if (a0 < 8) { outPx[i + 3] = 0; continue; }
                bool edge = Thin(px, w, h, x - 2, y) || Thin(px, w, h, x + 2, y) || Thin(px, w, h, x, y - 2) || Thin(px, w, h, x, y + 2);
                float k = edge ? 1f : dim ? 0.6f : 0.85f;
                outPx[i + 3] = (byte)(a0 * k);
            }
        }
        var back = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32>((long)n);
        System.Runtime.InteropServices.Marshal.Copy(outPx, 0, Il2Array.Data(back), outPx.Length);
        copy.SetPixels32(back);
        copy.Apply(false, true);
        var pivot = FxMath.V2(sp.pivot.x / w, sp.pivot.y / h);
        var made = Sprite.Create(copy, new Rect(0, 0, w, h), pivot, ppu, 0, SpriteMeshType.FullRect);
        made.hideFlags = HideFlags.HideAndDontSave;
        made.name = "MrpPlaceGhost_" + sp.name;
        Silhouettes[sp.Pointer] = (sp, made);
        return made;
    }

    private static bool Thin(byte[] px, int w, int h, int x, int y) =>
        x < 0 || y < 0 || x >= w || y >= h || px[(y * w + x) * 4 + 3] < 8;
}
