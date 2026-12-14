using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 生贄の棺の絵 (立体で描いた絵・Resources/Icons/abyss_coffin_*.png)。
// 納棺 = 床からヘドロが湧き、ヘドロを滴らせた棺が立ち上がって蓋を閉じ、沈んだ後にヘドロが引く 24 コマ。
// 生贄の場 = ヘドロの溜まりに半ば沈んで根に抱かれた棺 (ヘドロが泡立って垂れる 6 コマの繰り返し) と、受けた人の色の菊。
// 絵の原点は床の点 (受けた人の足元)
internal static class CoffinArt
{
    private const int Ppu = 300;
    private const float BodyLift = 0.3636f; // 人の奥行きは体の y/1000 で、体は足元よりこれだけ上
    private const float Behind = 0.0005f;   // 受けた人のすぐ奥 (開いた棺の中に立って見える)

    // 絵の中の床の点 (絵の左下からの割合)
    private const float SitePivotX = 0.4862f, SitePivotY = 0.4100f;
    private const float SeqPivotX = 0.4099f, SeqPivotY = 0.2820f;
    private const int SiteCols = 3, SiteRows = 2, SiteFrames = 6;
    private const int SeqCols = 4, SeqRows = 3, SeqPerSheet = 12;

    // コマの進み (秒): ヘドロが湧く 3 コマ → 立ち上がる 6 コマ → 開いたまま → 閉じる 4 コマ → 閉じたまま → 沈む 6 コマ → ヘドロが引く 5 コマ
    private const float WellStep = 0.09f, RiseStep = 0.07f, OpenHold = 0.18f, CloseStep = 0.06f, ShutHold = 0.2f, SinkStep = 0.08f, EbbStep = 0.2f;
    private const int WellFrames = 3, RiseFrames = 6, CloseFrames = 4, SinkFrames = 6, EbbFrames = 5;

    // 生贄の場のコマを進める間隔 (FixedUpdate の回数)。粘って見える遅さ
    private const int SiteTicks = 16;

    private const float SoundRange = 7f;

    // 蓋が閉じきるまでの秒 (ここで受けた人が消える)
    internal const float ShutAt = WellFrames * WellStep + RiseFrames * RiseStep + OpenHold + CloseFrames * CloseStep;

    private sealed class Site
    {
        internal GameObject Go;
        internal SpriteRenderer Body;
        internal int Frame, Stage;
    }

    private static Sprite[] _seq;
    // 生贄の場の絵 (開ける作業の進みごと): 0 = 根に抱かれたまま・1 = 根が 1 本外れた・2 = 根が全部外れた・3 = 蓋がずれた
    private static readonly Sprite[][] _site = new Sprite[4][];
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

    private static Sprite[] Seq()
    {
        if (_seq != null && _seq[0]) return _seq;
        var list = new Sprite[SeqPerSheet * 2];
        var pivot = FxMath.V2(SeqPivotX, SeqPivotY);
        Cut(ButtonIcons.Load("abyss_coffin_seq_a", Ppu, FxMath.V2(0.5f, 0.5f)).texture, SeqCols, SeqRows, SeqPerSheet, pivot, list, 0);
        Cut(ButtonIcons.Load("abyss_coffin_seq_b", Ppu, FxMath.V2(0.5f, 0.5f)).texture, SeqCols, SeqRows, SeqPerSheet, pivot, list, SeqPerSheet);
        return _seq = list;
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

    // 納棺を流す (全員の端末で・at = 受ける人の足元)
    internal static void Entomb(Vector2 at)
    {
        var seq = Seq();
        var go = FxRoot.New("MrpCoffinEntomb");
        go.transform.position = FxMath.V3(at.x, at.y, Depth(at) + Behind);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = seq[0];
        RoleState.Match.Bind(go);
        // 音: 床を割る根 → 蓋が閉じる (近くの人にだけ聞こえる)
        Hearing.At("rite_roots_burst", at.x, at.y, SoundRange, 0.7f);
        PortKit.After(ShutAt - 0.1f, () => Hearing.At("rite_coffin_seal", at.x, at.y, SoundRange, 0.8f));
        int k = 0;
        float t = 0f;
        for (int i = 1; i < WellFrames; i++) Step(sr, seq[++k], t += WellStep);
        t += WellStep;
        for (int i = 0; i < RiseFrames; i++) { Step(sr, seq[++k], t); t += RiseStep; }
        t += OpenHold;
        for (int i = 0; i < CloseFrames; i++) { Step(sr, seq[++k], t); t += CloseStep; }
        t += ShutHold;
        for (int i = 0; i < SinkFrames; i++) { Step(sr, seq[++k], t); t += SinkStep; }
        // 棺が沈みきった所で花びらが舞い、残ったヘドロはゆっくり引く
        PortKit.After(t, () => Petals(at));
        for (int i = 0; i < EbbFrames; i++) { Step(sr, seq[++k], t); t += EbbStep; }
        PortKit.After(t, () => { if (go) Object.Destroy(go); });
    }

    private static void Step(SpriteRenderer sr, Sprite frame, float at) =>
        PortKit.After(at, () => { if (sr) sr.sprite = frame; });

    // 沈んだ跡に舞う白菊の花びら (数秒で消える)
    private static void Petals(Vector2 at)
    {
        if (MeetingHud.Instance) return;
        var white = new Color(0.97f, 0.96f, 0.92f, 0.95f);
        float z = RoleSparks.DepthAt(at.y);
        for (int i = 0; i < 9; i++)
        {
            float a = i * 0.7f + Random.Range(-0.3f, 0.3f);
            var pos = FxMath.V3(at.x + Mathf.Cos(a) * Random.Range(0.05f, 0.3f), at.y + 0.05f + Mathf.Sin(a) * Random.Range(0.03f, 0.15f), z);
            var vel = FxMath.V3(Mathf.Cos(a) * Random.Range(0.1f, 0.35f), Random.Range(0.25f, 0.6f), 0f);
            RoleSparks.Spawn(pos, vel, white, Random.Range(1.4f, 2.4f), 0.05f, 0.03f, -0.35f, 1.2f);
        }
    }

    // 生贄の場を出す (id = 受けた人・bloom = 菊の色)
    internal static void ShowSite(byte id, Vector2 at, Color bloom)
    {
        HideSite(id);
        var frames = SiteFramesOf();
        var go = FxRoot.New("MrpCoffinSite");
        go.transform.position = FxMath.V3(at.x, at.y, Depth(at));
        var body = go.AddComponent<SpriteRenderer>();
        // 場ごとに始めのコマをずらす (並んだ棺が同じ拍で泡立たない)
        int first = id % SiteFrames;
        body.sprite = frames[first];
        var flowers = FxRoot.New("Bloom", go.layer, go.transform);
        flowers.transform.localPosition = FxMath.V3(0f, 0f, -0.0001f);
        var fr = flowers.AddComponent<SpriteRenderer>();
        fr.sprite = ButtonIcons.Load("abyss_coffin_bloom", Ppu, FxMath.V2(SitePivotX, SitePivotY));
        fr.color = bloom;
        RoleState.Match.Bind(go);
        Sites[id] = new Site { Go = go, Body = body, Frame = first };
        Hearing.At("rite_roots_crawl", at.x, at.y, SoundRange, 0.6f);
        Rewind.Undo(_ => HideSite(id)); // 場が現れる前へ戻ると消える
    }

    // 生贄の場のヘドロを動かす (ticks = 前に呼んでからの FixedUpdate の回数・場が無ければ何もしない)
    internal static void Tick(int ticks)
    {
        if (Sites.Count == 0 || (_siteTick += ticks) < SiteTicks) return;
        _siteTick = 0;
        if (RewindPlayback.Active) return;
        foreach (var s in Sites.Values)
        {
            s.Frame = (s.Frame + 1) % SiteFrames;
            if (s.Body) s.Body.sprite = SiteFramesOf(s.Stage)[s.Frame];
        }
    }

    // 開ける作業の進みを外から見える姿にする
    internal static void SetStage(byte id, int stage)
    {
        if (!Sites.TryGetValue(id, out var s) || s.Stage == stage) return;
        s.Stage = stage;
        if (s.Body) s.Body.sprite = SiteFramesOf(stage)[s.Frame];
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
    }
}
