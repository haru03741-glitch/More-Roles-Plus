using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 船の入り口の幕の裾がめくれた時に、裾の下から見える物 (見た目だけ)。
//   向こうの床: 北へ入る入り口の幕は、絵が線の奥 (会場の側) へ立ち上がるので、裾が上がると布の後ろの床が見える。
//     そこは会場の口のすぐ内側なので、会場の全景から口の所を切り出した板を布の真後ろに敷く (布が覆っている間は見えない)。
//     灯り・赤い逆光・水は会場と同じに塗る。
//   漏れる光: 裾と床の隙間から、会場の灯りが船の側の床へ落ちる。強さは隙間の高さと会場の灯りの明るさで決まる
//     (始めは暗い灯りの色・赤い灯りが点くと赤・暗闇ではほぼ無い)。
internal static partial class FuneralHall
{
    private const float BeyondDeep = 0.7f;   // 敷く板の奥行き (裾が上がりきった高さより少し深く)
    private const float BeyondFrom = 0.035f; // 板は線からこれだけ奥から敷く (止まった裾の縁は半ば透けていて、床に着いた所に板が覗く)
    private const float LeakReach = 0.25f, LeakPerLift = 1.4f; // 漏れる光が線から外へ届く長さ (隙間が無い時・隙間 1 単位あたり)
    private const float LeakAlpha = 0.3f;    // 隙間が開ききった時の光の濃さ (会場の灯りが 1 の時・会場は暗い部屋なので船の明るい床では淡い)
    private const float LeakOpen = 0.12f;    // この隙間の高さで光が一番濃くなる

    private const float PostInset = 0.15f;   // 歩ける幅の端から入り口の柱の内側まで
    private static float Open(float half) => FxMath.Max(0.2f, half - PostInset);

    private static Sprite _leakSprite;

    // 線 (y = -0.5) で濃く、外 (+0.5) へ向かって消える。左右の端も柔らかく
    private static Sprite LeakSprite() => _leakSprite ? _leakSprite : _leakSprite = FxSprites.Rect(32, 32, (x, y) =>
    {
        float t = y + 0.5f, a = (1f - t) * (1f - t);
        float side = FxMath.Clamp01((0.5f - FxMath.Abs(x)) / 0.22f);
        return a * side * side * (3f - 2f * side);
    }, "MrpAnnexVeilLeak");

    private static readonly System.Collections.Generic.Dictionary<int, Sprite> BeyondCut = new();

    // 会場の全景 (a: 始めの灯り・b: 赤い逆光) から、南の口のすぐ内側を半幅 half だけ切り出す (どの会場も絵は同じ)。
    // 入り口が口より狭ければ真ん中を切り出して縮めない (絵が横に歪まない)
    private static Sprite BeyondSprite(bool red, float half)
    {
        int w = (int)(2f * FxMath.Min(half, MouthHalf) * Ppu);
        int key = (_style * 2 + (red ? 1 : 0)) * 4096 + w;
        if (BeyondCut.TryGetValue(key, out var have) && have) return have;
        var art = Art(_style, red ? "b" : "a");
        if (!art) return null;
        var tex = art.texture;
        float cx = tex.width * BasePivotX, cy = tex.height * BasePivotY;
        var rect = new Rect(cx + SouthX * Ppu - w * 0.5f, cy + (B + BeyondFrom) * Ppu, w, (BeyondDeep - BeyondFrom) * Ppu);
        var sp = Sprite.Create(tex, rect, new Vector2(0.5f, 0f), Ppu, 0, SpriteMeshType.FullRect);
        sp.hideFlags = HideFlags.HideAndDontSave;
        return BeyondCut[key] = sp;
    }

    // 船の入り口 d の幕 v に、向こうの床の板と漏れる光を付ける
    private static void Beyond(Transform root, in Annex.Door d, Veil v)
    {
        if (!v.Across) return; // 横の幕は裾が上がらない
        v.Room = d.Room;
        // 入り口の柱は歩ける幅の内側に描かれているので、板は柱の内側だけに敷く
        float open = Open(d.Half);
        if (d.Dir == 0)
        {
            v.Plate = BeyondPlate(root, d, v, false, 0.0003f, open);
            if (d.Room == RiteRoom) v.PlateRed = BeyondPlate(root, d, v, true, 0.00028f, open);
            // 会場に溜まった水 (色の無い暗い水が灯りを映す)
            var wgo = FxRoot.New("MrpAnnexVeilBeyondWater", 0, root);
            wgo.transform.position = FxMath.V3(d.X, d.Y + (BeyondFrom + BeyondDeep) * 0.5f, v.Z + 0.00026f);
            var w = v.PlateWet = wgo.AddComponent<SpriteRenderer>();
            w.sprite = Dark();
            w.color = FxMath.Rgba(0f, 0f, 0f, 0f);
            w.enabled = false;
            var lossy = wgo.transform.lossyScale;
            var local = wgo.transform.localScale;
            wgo.transform.localScale = FxMath.V3(local.x * 2f * open / lossy.x, local.y * (BeyondDeep - BeyondFrom) / lossy.y, 1f);
        }
        // 漏れる光: 北へ入る入り口は線の手前 (南) の床へ、南へ入る入り口は線の奥 (北・布の後ろ) の床へ落ちる
        float outY = d.Dir == 0 ? -1f : 1f;
        var lgo = FxRoot.New("MrpAnnexVeilLeak", 0, root);
        // 線の手前へ落ちる光は、入り口の扉の枠の絵 (敷居の帯を含む・奥行きは枠の真ん中の高さ) より手前に置く。
        // 敷居に立つ人は光の板の奥になり、足元が灯りに染まる。線の奥へ落ちる光は布の後ろ
        float z = d.Dir == 0 ? (d.Y + 0.05f) / 1000f : v.Z + 0.0002f;
        lgo.transform.position = FxMath.V3(d.X, d.Y, z);
        if (d.Dir == 0) lgo.transform.rotation = Quaternion.Euler(0f, 0f, 180f); // 絵の +y を外へ
        var l = v.Leak = lgo.AddComponent<SpriteRenderer>();
        l.sprite = LeakSprite();
        l.color = FxMath.Rgba(1f, 1f, 1f, 0f);
        l.enabled = false;
        v.LeakT = lgo.transform;
        v.LeakZ = z;
        v.LeakScale = lgo.transform.localScale;
        v.LeakLossy = lgo.transform.lossyScale;
        v.LeakOut = outY;
        BeyondLight(v);
    }

    private static SpriteRenderer BeyondPlate(Transform root, in Annex.Door d, Veil v, bool red, float behind, float open)
    {
        var sp = BeyondSprite(red, open);
        float sx = open > MouthHalf ? open / MouthHalf : 1f;
        if (!sp) return null;
        // 布より奥・船の床より手前。布と同じ層と材質: 船の層に置くと、視界の外を描く影の写しに入って布より手前に出る
        var go = FxRoot.New("MrpAnnexVeilBeyond", 0, root);
        go.transform.position = FxMath.V3(d.X, d.Y + BeyondFrom, v.Z + behind);
        var lossy = go.transform.lossyScale;
        var local = go.transform.localScale;
        go.transform.localScale = FxMath.V3(local.x * sx / lossy.x, local.y / lossy.y, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.color = red ? FxMath.Rgba(1f, 1f, 1f, 0f) : Color.white;
        return sr;
    }

    // 会場の灯りの明るさ (Light と同じ式)
    private static float HallLamp(int room)
    {
        if (room != RiteRoom) return _lamp * GlowOf(room);
        if (_blackout) return 0.04f;
        return _lamp + (1f - _lamp) * _redness;
    }

    // 板の色を会場の全景と同じにする (Light から・灯りが変わった時だけ)
    private static void BeyondLight(Veil v)
    {
        if (v.Plate && v.Room < BaseA.Length && BaseA[v.Room])
        {
            var c = BaseA[v.Room].color;
            c.a = v.BeyondA;
            v.Plate.color = c;
        }
        if (v.PlateRed && _rage)
        {
            var c = _rage.color;
            c.a *= v.BeyondA;
            v.PlateRed.color = c;
            v.PlateRed.enabled = c.a > 0.004f;
        }
        // 裾が上がったまま止まっている間に灯りが変わった時も、漏れる光と水の色を合わせる
        if (v.LeakOn) LeakColor(v);
        if (v.WetOn) WetColor(v);
    }

    private static void LeakColor(Veil v)
    {
        float red = v.Room == RiteRoom ? _redness : 0f;
        bool wa = _style == 0;
        // 始めの灯り: 和室は蝋燭と行灯の琥珀・斎場は切れかけの蛍光灯の青白さ。赤い逆光が点くと赤へ
        float r = wa ? 1f : 0.78f, g = wa ? 0.6f : 0.92f, b = wa ? 0.3f : 0.86f;
        r += (RedR - r) * red; g += (RedG - g) * red; b += (RedB - b) * red;
        v.Leak.color = FxMath.Rgba(r, g, b, v.LeakK * HallLamp(v.Room) * v.BeyondA);
    }

    private static void WetColor(Veil v)
    {
        float red = v.Room == RiteRoom ? _redness : 0f, l = HallLamp(v.Room);
        v.PlateWet.color = FxMath.Rgba(0.06f + 0.16f * l + 0.25f * red, 0.06f + 0.13f * l, 0.06f + 0.12f * l, v.WetK * v.BeyondA);
    }

    private static void BeyondLightAll()
    {
        foreach (var v in Veils) if (v.Leak) BeyondLight(v);
    }

    // 開く・閉じる途中: 会場ごと固まる / 溶けるのに合わせて板を出す・消す (幕の向こうの闇と同じ進み)
    private static void FadeBeyond(Veil v, float veil)
    {
        if (!v.Leak) return;
        float a = 1f - FxMath.Clamp01(veil / 0.4f);
        if (a == v.BeyondA) return;
        v.BeyondA = a;
        if (v.Plate) v.Plate.enabled = a > 0f;
        if (a <= 0f)
        {
            // 会場が溶けきったら、布が止まるのを待たずに光と水も消す
            if (v.LeakOn) { v.LeakOn = false; v.Leak.enabled = false; }
            if (v.WetOn && v.PlateWet) { v.WetOn = false; v.PlateWet.enabled = false; }
        }
        BeyondLight(v);
    }

    // 布が動いている間 (Frame): 隙間の高さから漏れる光を置き、会場の水を板に映す
    private static void TickBeyond(Veil v)
    {
        int n = v.Along;
        float open = Open(v.Half), dx = v.W / (n - 1), sum = 0f, at = 0f, max = 0f, lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            // 裾の高さ (Shape の一番下の列と同じ)・入り口の幅の外は壁に塞がれる
            float along = v.Left + i * dx + v.Hem[i];
            if (along < -open || along > open) continue;
            float gap = v.HemLift[i];
            if (gap < 0.01f) continue;
            sum += gap; at += gap * along;
            if (gap > max) max = gap;
            if (along < lo) lo = along;
            if (along > hi) hi = along;
        }
        v.LeakK = sum > 0f ? LeakAlpha * FxMath.Clamp01(max / LeakOpen) : 0f;
        bool on = v.LeakK * HallLamp(v.Room) * v.BeyondA > 0.01f;
        if (v.LeakOn != on) { v.LeakOn = on; v.Leak.enabled = on; }
        if (on)
        {
            float mid = at / sum, wide = FxMath.Min(2f * open + 0.2f, FxMath.Max(0.3f, hi - lo + 0.45f)), reach = LeakReach + LeakPerLift * max;
            var t = v.LeakT;
            t.position = FxMath.V3(v.X + mid, v.Y + v.LeakOut * reach * 0.5f, v.LeakZ);
            // 絵は高さ 1・幅 1 (32 × 32)
            t.localScale = FxMath.V3(v.LeakScale.x * wide / v.LeakLossy.x, v.LeakScale.y * reach / v.LeakLossy.y, 1f);
            LeakColor(v);
        }
        if ((object)v.PlateWet != null)
        {
            // 会場の水位を、口の内側の床の濡れとして映す (深いほど床が沈んで見えなくなる)
            v.WetK = sum > 0f ? FxMath.Clamp01(AnnexWater.LevelOf(v.Room) / 0.2f) * 0.75f : 0f;
            bool wet = v.WetK * v.BeyondA > 0.01f;
            if (v.WetOn != wet) { v.WetOn = wet; v.PlateWet.enabled = wet; }
            if (wet) WetColor(v);
        }
    }
}
