using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 生贄の場の絵 (立体で描いた絵・Resources/Icons/abyss_coffin_*.png)。納める動きと出る動きは CoffinRide。
// 生贄の場 = ヘドロの溜まりに半ば沈んで根に抱かれた棺 (ヘドロが泡立って垂れる 6 コマの繰り返し) と、受けた人の色の菊。
// 現れる時は、床からヘドロが湧いて盛り上がり、棺が根ごとヘドロをまとってせり上がる (16 コマ・abyss_coffin_emerge)。
// 会議や追放の画面の間に明かされた場は、画面が明けてから現れる。菊は棺が出きってから咲く。
// 絵の原点は床の点 (受けた人の足元)
internal static class CoffinArt
{
    private const int Ppu = 300;
    private const float BodyLift = 0.3636f; // 人の奥行きは体の y/1000 で、体は足元よりこれだけ上

    // 絵の中の床の点 (絵の左下からの割合)
    private const float SitePivotX = 0.4862f, SitePivotY = 0.4100f;
    private const int SiteCols = 3, SiteRows = 2, SiteFrames = 6;

    // 生贄の場のコマを進める間隔 (FixedUpdate の回数)。粘って見える遅さ
    private const int SiteTicks = 16;

    private const float SoundRange = 7f;

    // 現れる動き: はじめの EmergePool コマで溜まりが湧き、残りで棺がせり上がる
    private const int EmergeCols = 4, EmergeRows = 4, EmergeFrames = 16, EmergePool = 5;
    private const float PoolStep = 0.12f, RiseStep = 0.085f, BloomSec = 0.6f;
    private const float EmergeLen = EmergePool * PoolStep + (EmergeFrames - EmergePool) * RiseStep;
    private const float Stagger = 0.3f;   // 同じ会議の後に並んで現れる場を、少しずつずらす

    private sealed class Site
    {
        internal GameObject Go;
        internal SpriteRenderer Body;
        internal int Frame, Stage;
        internal Vector2 At;
        internal Color Bloom;
        internal SpriteRenderer Flowers;
        internal float From = -1f;     // 現れ始めた時刻 (-1 = まだ待っている)
        internal float Delay;
        internal int Shown = -1;       // 現れる動きの今のコマ
        internal bool Up;              // 現れきった
    }

    // 生贄の場の絵 (開ける作業の進みごと): 0 = 根に抱かれたまま・1 = 根が 1 本外れた・2 = 根が全部外れた・3 = 蓋がずれた
    private static readonly Sprite[][] _site = new Sprite[4][];
    private static Sprite[] _emerge;
    private static int _rising;   // 現れきっていない場の数 (0 なら LateTick はすぐ返る)
    private static readonly Dictionary<byte, Site> Sites = new();
    private static int _siteTick;

    private static Sprite[] Cut(Texture2D tex, int cols, int rows, int count, Vector2 pivot, Sprite[] into, int at)
    {
        int w = tex.width / cols, h = tex.height / rows;
        for (int i = 0; i < count; i++)
        {
            int cx = i % cols, cy = rows - 1 - i / cols;
            var sp = Sprite.Create(tex, new Rect(cx * w, cy * h, w, h), pivot, Ppu, 0, SpriteMeshType.FullRect);
            sp.hideFlags = HideFlags.HideAndDontSave;
            into[at + i] = sp;
        }
        return into;
    }

    private static Sprite SiteSheet(int stage) => stage switch
    {
        1 => ButtonIcons.Load("abyss_coffin_site_b", Ppu, FxMath.V2(0.5f, 0.5f)),
        2 => ButtonIcons.Load("abyss_coffin_site_c", Ppu, FxMath.V2(0.5f, 0.5f)),
        3 => ButtonIcons.Load("abyss_coffin_site_d", Ppu, FxMath.V2(0.5f, 0.5f)),
        _ => ButtonIcons.Load("abyss_coffin_site", Ppu, FxMath.V2(0.5f, 0.5f)),
    };

    private static Sprite[] SiteFramesOf(int stage = 0)
    {
        if (_site[stage] != null && _site[stage][0]) return _site[stage];
        var tex = SiteSheet(stage).texture;
        return _site[stage] = Cut(tex, SiteCols, SiteRows, SiteFrames, FxMath.V2(SitePivotX, SitePivotY), new Sprite[SiteFrames], 0);
    }

    private static float Depth(Vector2 at) => (at.y + BodyLift) / 1000f;

    private static Sprite[] EmergeFrames_()
    {
        if (_emerge != null && _emerge[0]) return _emerge;
        var tex = ButtonIcons.Load("abyss_coffin_emerge", Ppu, FxMath.V2(0.5f, 0.5f)).texture;
        return _emerge = Cut(tex, EmergeCols, EmergeRows, EmergeFrames, FxMath.V2(SitePivotX, SitePivotY), new Sprite[EmergeFrames], 0);
    }

    // 生贄の場を出す (id = 受けた人・bloom = 菊の色)
    internal static void ShowSite(byte id, Vector2 at, Color bloom)
    {
        HideSite(id);
        SiteFramesOf();
        EmergeFrames_();
        var go = FxRoot.New("MrpCoffinSite");
        go.transform.position = FxMath.V3(at.x, at.y, Depth(at));
        var body = go.AddComponent<SpriteRenderer>();
        body.enabled = false;   // 画面が明けてから現れる
        var flowers = FxRoot.New("Bloom", go.layer, go.transform);
        flowers.transform.localPosition = FxMath.V3(0f, 0f, -0.0001f);
        var fr = flowers.AddComponent<SpriteRenderer>();
        fr.sprite = ButtonIcons.Load("abyss_coffin_bloom", Ppu, FxMath.V2(SitePivotX, SitePivotY));
        fr.color = FxMath.Rgba(bloom.r, bloom.g, bloom.b, 0f);
        fr.enabled = false;
        RoleState.Match.Bind(go);
        // 場ごとに繰り返しの始めのコマをずらす (並んだ棺が同じ拍で泡立たない)
        Sites[id] = new Site { Go = go, Body = body, Frame = id % SiteFrames, At = at, Bloom = bloom, Flowers = fr, Delay = id % 4 * Stagger };
        _rising++;
        Rewind.Undo(_ => HideSite(id)); // 場が現れる前へ戻ると消える
    }

    // 現れる動き (毎フレーム・現れきっていない場がある間だけ働く)
    internal static void LateTick()
    {
        if (_rising == 0 || RewindPlayback.Active) return;
        float now = Time.time;
        bool calm = !MeetingHud.Instance && !ExileController.Instance;
        int left = 0;
        foreach (var s in Sites.Values)
        {
            if (s.Up && s.Flowers && s.Flowers.color.a >= 1f) continue;
            left++;
            if (!s.Body) continue;
            if (s.From < 0f)
            {
                if (!calm) continue;
                s.From = now + s.Delay;
                continue;
            }
            float t = now - s.From;
            if (t < 0f) continue;
            if (!s.Up)
            {
                int k = t < EmergePool * PoolStep ? (int)(t / PoolStep) : EmergePool + (int)((t - EmergePool * PoolStep) / RiseStep);
                if (k >= EmergeFrames)
                {
                    s.Up = true;
                    s.Body.sprite = SiteFramesOf(s.Stage)[s.Frame];
                    s.Flowers.enabled = true;
                }
                else if (k != s.Shown)
                {
                    if (s.Shown < 0) Hearing.At("coffin_well", s.At.x, s.At.y, SoundRange, 0.7f);
                    if (k == EmergePool) Hearing.At("rite_roots_crawl", s.At.x, s.At.y, SoundRange, 0.6f);
                    s.Shown = k;
                    s.Body.sprite = _emerge[k];
                    s.Body.enabled = true;
                }
                continue;
            }
            // 菊が咲く (色の濃さだけ)
            float a = FxMath.Clamp01((t - EmergeLen) / BloomSec);
            s.Flowers.color = FxMath.Rgba(s.Bloom.r, s.Bloom.g, s.Bloom.b, a);
        }
        _rising = left;
    }

    // 棺が現れきったか (場の根はこの後に這い出す)。場が無ければ真
    internal static bool Settled(byte id) => !Sites.TryGetValue(id, out var s) || s.Up;

    // 生贄の場のヘドロを動かす (ticks = 前に呼んでからの FixedUpdate の回数・場が無ければ何もしない)
    internal static void Tick(int ticks)
    {
        if (Sites.Count == 0 || (_siteTick += ticks) < SiteTicks) return;
        _siteTick = 0;
        if (RewindPlayback.Active) return;
        foreach (var s in Sites.Values)
        {
            s.Frame = (s.Frame + 1) % SiteFrames;
            if (s.Body && s.Up) s.Body.sprite = SiteFramesOf(s.Stage)[s.Frame];
        }
    }

    // 開ける作業の進みを外から見える姿にする
    internal static void SetStage(byte id, int stage)
    {
        if (!Sites.TryGetValue(id, out var s) || s.Stage == stage) return;
        s.Stage = stage;
        if (s.Body && s.Up) s.Body.sprite = SiteFramesOf(stage)[s.Frame];
    }

    // 囚われの人が戻った (全員の端末で・at = その人が立つ所)。場を片付け、棺から出てくる動きを流す
    internal static void Release(byte id, Vector2 at)
    {
        bool site = Sites.TryGetValue(id, out var s);
        HideSite(id);
        var p = PortKit.ById(id);
        if (!PortKit.Alive(p)) return;
        if (site) CoffinRide.Emerge(p, s.At, at, s.Bloom); else CoffinRide.RiseUp(p, at);
    }

    // 場を別の所へ運ぶ (化物との戦いでスケルドへ船を替えた時と、元のマップへ戻した時)。今の船の絵の根へ付け直す
    internal static void Move(byte id, Vector2 at)
    {
        if (!Sites.TryGetValue(id, out var s) || !s.Go)
        {
            Plugin.Logger.LogWarning($"[CoffinArt] move {id}: no site");
            return;
        }
        s.At = at;
        FxRoot.Attach(s.Go);
        s.Go.transform.position = FxMath.V3(at.x, at.y, Depth(at));
    }

    internal static void HideSite(byte id)
    {
        if (!Sites.Remove(id, out var s)) return;
        if (s.Go) Object.Destroy(s.Go);
    }

    internal static void Clear()
    {
        foreach (var s in Sites.Values) if (s.Go) Object.Destroy(s.Go);
        Sites.Clear();
        _rising = 0;
    }
}
