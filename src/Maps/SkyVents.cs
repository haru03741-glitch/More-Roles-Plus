using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Rules;
using PowerTools;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号のベント (湯を流す排水口と、床下へ降りる蓋)。
// 元の船のベントを複製して番号とつながりだけを付け直すので、使う・移る・矢印・掃除の判定は本編のまま動く。
// 蓋の絵は自前なので、本編の蓋の動き (と、その中で鳴る音) は使わず、出入りの始まりに合わせてここで開け閉めする
internal static class SkyVents
{
    private const int Frames = 7;
    private const float ArtPpu = 112f, ArtUp = 0.25f, ArtH = 1.6f; // 1 単位の画素 (小さく置くため、描いた時の 96 より多い)・絵の真ん中がベントの中心から上へずれている分・絵の高さ
    private const float OpenSec = 0.13f, EnterHold = 0.75f, ExitHold = 0.4f, ShutSec = 0.24f; // 体が中へ落ちきる (出る時は飛び出す) まで開けておく
    private const float LidRange = 7f, LidVol = 0.7f;

    private sealed class Lid
    {
        public Vent Vent;
        public SpriteRenderer Art;
        public Sprite[] Set;
        public float X, Y, Hold, At = -1f, Last = -1f; // At = 開き始めた時刻 (負 = 閉じている)・Last = 最後に開いた時刻 (逆再生が使う)
        public int Frame;
    }

    private struct Row { public int Id, Left, Right; public string Art; public float X, Y; }

    private static readonly List<Row> Rows = new();
    private static readonly Dictionary<int, Lid> Lids = new();
    private static readonly Dictionary<string, Sprite[]> Art = new();
    private static ShipStatus _ship;
    private static Il2CppReferenceArray<Vent> _was;
    private static int _moving;
    internal static int Opened; // 計器: 蓋が開いた回数

    // V <番号> <階> <絵> <x> <y> <左の番号> <右の番号>
    internal static void Add(int id, string art, float x, float y, int left, int right) =>
        Rows.Add(new Row { Id = id, Art = art, X = x, Y = y, Left = left, Right = right });

    // 間取りを読み終えた後
    internal static void Begin(GameObject root, ShipStatus ship)
    {
        if (Rows.Count == 0 || ship.AllVents == null) return;
        Vent model = null;
        foreach (var v in ship.AllVents) if (v) { model = v; break; }
        if (!model) return;
        foreach (var r in Rows)
        {
            var set = Sheet(r.Art, model.transform.localScale.x);
            if (set == null) continue;
            var v = Object.Instantiate(model, root.transform);
            v.name = "SkyVent" + r.Id;
            v.Id = r.Id;
            v.Left = v.Right = v.Center = null;
            v.EnterVentAnim = v.ExitVentAnim = null;
            v.transform.position = FxMath.V3(r.X, r.Y, Athanasios.FrontZ);
            var anim = v.GetComponent<SpriteAnim>();
            if (anim) anim.enabled = false;
            var ator = v.GetComponent<Animator>();
            if (ator) ator.enabled = false; // 残すと毎フレーム元の船の蓋の絵へ戻される
            var sr = v.myRend ? v.myRend : v.GetComponent<SpriteRenderer>();
            sr.sprite = set[0];
            v.gameObject.SetActive(true);
            Lids[r.Id] = new Lid { Vent = v, Art = sr, Set = set, X = r.X, Y = r.Y };
        }
        var all = new Il2CppReferenceArray<Vent>((long)Lids.Count);
        int n = 0;
        foreach (var r in Rows)
        {
            if (!Lids.TryGetValue(r.Id, out var lid)) continue;
            if (Lids.TryGetValue(r.Left, out var a)) lid.Vent.Left = a.Vent;
            if (Lids.TryGetValue(r.Right, out var b)) lid.Vent.Right = b.Vent;
            all[n++] = lid.Vent;
        }
        _ship = ship;
        _was = ship.AllVents;
        ship.AllVents = all;
    }

    // 絵だけの船 (リプレイ): 閉じた蓋だけを置く
    internal static void ShowLids()
    {
        foreach (var r in Rows)
        {
            var set = Sheet(r.Art, 1f);
            if (set == null) continue;
            var go = new GameObject("SkyVent" + r.Id) { layer = 9 };
            go.transform.SetParent(SkyOutside.For(r.Y > 6.5f ? "U" : r.Y > -36.7f ? "L" : "G").transform, false);
            go.transform.localPosition = FxMath.V3(r.X, r.Y, Athanasios.FrontZ);
            go.AddComponent<SpriteRenderer>().sprite = set[0];
        }
    }

    private static Sprite[] Sheet(string art, float scale)
    {
        if (Art.TryGetValue(art, out var set) && set[0]) return set;
        var sheet = ButtonIcons.Decode("MapArt", "ath_vent_" + art, ArtPpu, FxMath.V2(0f, 0f));
        if (!sheet) return null;
        var tex = sheet.texture;
        float w = tex.width / Frames;
        set = new Sprite[Frames];
        for (int i = 0; i < Frames; i++)
            set[i] = Sprite.Create(tex, new Rect(i * w, 0f, w, tex.height), FxMath.V2(0.5f, 0.5f - ArtUp / ArtH), ArtPpu * scale, 0, SpriteMeshType.FullRect);
        return Art[art] = set;
    }

    // 木戸が動いた: 閉じた区画のベントを行き先から外し、輪の次の開いているベントへつなぐ (戸の向こうへ抜けられないように)
    internal static void Settle()
    {
        foreach (var r in Rows)
        {
            if (!Lids.TryGetValue(r.Id, out var lid) || !lid.Vent) continue;
            var left = Next(r.Id, r.Left, true);
            var right = Next(r.Id, r.Right, false);
            lid.Vent.Left = left;
            lid.Vent.Right = right == left ? null : right;
        }
    }

    private static Vent Next(int from, int id, bool left)
    {
        for (int i = 0; i < Rows.Count && id >= 0 && id != from; i++)
        {
            if (!Lids.TryGetValue(id, out var lid)) return null;
            if (!SkyGates.IsClosed(lid.X, lid.Y)) return lid.Vent;
            foreach (var r in Rows) if (r.Id == id) { id = left ? r.Left : r.Right; break; }
        }
        return null;
    }

    // 誰かがベントの出入りを始めた時 (全員の端末で呼ばれる)
    internal static void Used(PlayerControl pc, int id, bool enter)
    {
        if (!Athanasios.On || !pc || !Lids.TryGetValue(id, out var lid)) return;
        if (VanillaTweaks.HideVentOutOfSight && Options.GameModeSwitch.IsNormal && !VanillaTweaks.InSight(pc)) return;
        if (lid.At < 0f) _moving++;
        lid.At = lid.Last = SkyClock.Now;
        lid.Hold = enter ? EnterHold : ExitHold;
        Opened++;
        var lp = PlayerControl.LocalPlayer;
        var clip = enter ? _ship.VentEnterSound : _ship.VentExitSound;
        if (!lp || !Constants.ShouldPlaySfx()) return;
        if (!clip) clip = _ship.VentEnterSound;
        if (!clip) return;
        Vector2 ear = Watch.Ear(lp);
        float dx = lid.X - ear.x, dy = lid.Y - ear.y, near = 1f - FxMath.Sqrt(dx * dx + dy * dy) / LidRange;
        if (near <= 0f) return;
        SoundManager.Instance.StopSound(clip);
        SoundManager.Instance.PlaySound(clip, false, LidVol * near).pitch = FxMath.Range(0.8f, 1.2f);
    }

    // Athanasios.Tick から。動いている蓋がある時だけ触る
    internal static void Tick()
    {
        if (SkyClock.Back) { Back(); return; }
        if (_back) Resume();
        if (_moving == 0) return;
        float now = SkyClock.Now;
        foreach (var lid in Lids.Values)
        {
            if (lid.At < 0f) continue;
            float t = now - lid.At, u = Open(lid, t);
            if (u <= 0f && t > OpenSec) { u = 0f; lid.At = -1f; _moving--; }
            Show(lid, u);
        }
    }

    private static float Open(Lid lid, float t) =>
        t < OpenSec ? t / OpenSec : t < OpenSec + lid.Hold ? 1f : 1f - (t - OpenSec - lid.Hold) / ShutSec;

    private static void Show(Lid lid, float u)
    {
        int f = (int)(FxMath.Clamp01(u) * (Frames - 1) + 0.5f);
        if (f == lid.Frame || !lid.Art) return;
        lid.Frame = f;
        lid.Art.sprite = lid.Set[f];
    }

    // 時戻しの逆再生: 最後の開け閉めを逆にたどる
    private static bool _back;

    private static void Back()
    {
        _back = true;
        foreach (var lid in Lids.Values)
            if (lid.Last >= 0f) Show(lid, Open(lid, SkyClock.Now - lid.Last));
    }

    // 戻し終わり: 途中のふただけを続きから動かす
    private static void Resume()
    {
        _back = false;
        _moving = 0;
        foreach (var lid in Lids.Values)
        {
            float t = SkyClock.Now - lid.Last;
            bool on = lid.Last >= 0f && t >= 0f && (t < OpenSec || Open(lid, t) > 0f);
            lid.At = on ? lid.Last : -1f;
            if (t < 0f) lid.Last = -1f;
            if (on) _moving++; else Show(lid, 0f);
        }
    }

    internal static void Clear()
    {
        if (_was != null)
        {
            var lp = PlayerControl.LocalPlayer;
            if (lp && lp.inVent && lp.MyPhysics) lp.MyPhysics.ExitAllVents();
            if (_ship) _ship.AllVents = _was;
        }
        _was = null;
        _ship = null;
        Rows.Clear();
        Lids.Clear();
        foreach (var set in Art.Values) foreach (var s in set) if (s) Object.Destroy(s);
        Art.Clear();
        _moving = 0;
        _back = false;
    }

    internal static string Describe() => $"vents={Lids.Count} opened={Opened}";
}

[HarmonyPatch(typeof(PlayerPhysics))]
internal static class SkyVentLidPatch
{
    [HarmonyPatch(nameof(PlayerPhysics.CoEnterVent)), HarmonyPrefix]
    public static void Enter(PlayerPhysics __instance, [HarmonyArgument(0)] int id) => SkyVents.Used(__instance.myPlayer, id, true);

    [HarmonyPatch(nameof(PlayerPhysics.CoExitVent)), HarmonyPrefix]
    public static void Exit(PlayerPhysics __instance, [HarmonyArgument(0)] int id) => SkyVents.Used(__instance.myPlayer, id, false);
}
