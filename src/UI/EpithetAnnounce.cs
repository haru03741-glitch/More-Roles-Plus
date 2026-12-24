using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 特別枠 (二つ名) の人がいる試合で、役職の発表が終わった直後に全員の画面の上へ「この航路には 航路守 がいる」と出す。
// 誰かは出さない (全員の画面に同じ物が出るので、見ても誰かは分からない)。出すかはその役職の設定。
// 航路守と旅団の対の試合では 2 行並べる (上 = 先に見つけた方)
internal static class EpithetAnnounce
{
    private const float In = 0.3f, Hold = 2.2f, Out = 0.5f, MarkH = 0.62f, RowGap = 0.95f, RowDelay = 0.35f;

    private sealed class Row
    {
        public EpithetLook Look;
        public TextMeshPro Text;
        public SpriteRenderer Mark, Glow, Line;
        public float Delay, Width;
    }

    private static GameObject _go;
    private static readonly List<Row> Rows = new();
    private static readonly List<RoleBase> Found = new();
    private static float _t0;
    private static bool _live;
    private static float _width, _shift;

    internal static void OnGameStart(HudManager hud)
    {
        if (!hud) return;
        Found.Clear();
        foreach (var r in RoleState.All)
        {
            if (r == null || r.Epithet == Epithet.None || !r.AnnounceEpithet || EpithetLook.Of(r.Epithet) == null) continue;
            bool dup = false;
            foreach (var f in Found) dup |= f.Epithet == r.Epithet;
            if (!dup) Found.Add(r);
        }
        if (Found.Count > 0) Build(hud);
    }

    private static void Build(HudManager hud)
    {
        var cam = Camera.main;
        if (!cam) return;
        var src = hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (!src) return;
        if (_go) Object.Destroy(_go);
        Rows.Clear();
        int layer = hud.gameObject.layer;
        _go = FxRoot.NewHud("EpithetAnnounce", layer);
        _go.transform.localPosition = FxMath.V3(0f, cam.orthographicSize * 0.56f, -40f);
        for (int k = 0; k < Found.Count; k++) Rows.Add(BuildRow(Found[k], src, layer, -k * RowGap, k * RowDelay));
        _width = 0f;
        foreach (var r in Rows) _width = FxMath.Max(_width, r.Width);
        _shift = 0f;
        _t0 = Time.time;
        _live = true;
        Tick();
        foreach (var r in Found) Plugin.Logger.LogInfo($"[epithet] announce {r.Id}");
    }

    private static Row BuildRow(RoleBase role, TextMeshPro src, int layer, float y, float delay)
    {
        var look = EpithetLook.Of(role.Epithet);
        var row = new Row { Look = look, Delay = delay };
        var tf = new GameObject("Row") { layer = layer }.transform;
        tf.SetParent(_go.transform, false);
        tf.localPosition = FxMath.V3(0f, y, 0f);

        // 横に長い二つ名の色の光の帯 → 印 → 字
        row.Glow = Quad(tf, "Glow", GlowSprite, 0f, 0f, 0.02f, 7.5f, 1.1f, layer);
        row.Line = Quad(tf, "Line", DuelHud.WhiteSprite(), 0f, -0.42f, 0.01f, 5.2f, 0.025f, layer);
        var sp = RoleArt.Mark(role.Epithet);
        if (sp)
        {
            float k = MarkH / sp.bounds.size.y;
            row.Mark = Quad(tf, "Mark", sp, 0f, 0f, 0f, 1f, 1f, layer);
            row.Mark.transform.localScale = FxMath.V3(k, k, 1f);
        }

        var go = Object.Instantiate(src.gameObject, tf);
        go.name = "Text";
        go.layer = layer;
        for (int i = go.transform.childCount - 1; i >= 0; i--) Object.Destroy(go.transform.GetChild(i).gameObject);
        var text = go.GetComponent<TextMeshPro>();
        text.enableWordWrapping = false;
        text.enableAutoSizing = false;
        text.alignment = TextAlignmentOptions.Center;
        text.rectTransform.sizeDelta = FxMath.V2(8f, 1f);
        text.fontSize = 2.6f;
        text.fontStyle = FontStyles.Bold;
        text.color = Color.white;
        text.alpha = 0f;
        string name = Tr.Get("Epithet." + role.Epithet);
        text.text = new Text(look.AnnounceKey).With("name", $"<color={look.AnnounceHex}>{name}</color>");
        text.ForceMeshUpdate();
        float w = text.textBounds.size.x;
        // 字は印の右へ・印と字のまとまりを真ん中に
        float total = MarkH + 0.15f + w;
        if (row.Mark) row.Mark.transform.localPosition = FxMath.V3(-total * 0.5f + MarkH * 0.5f, 0f, -0.01f);
        go.transform.localPosition = FxMath.V3(-total * 0.5f + MarkH + 0.15f + w * 0.5f - text.textBounds.center.x, -text.textBounds.center.y, -0.02f);
        row.Text = text;
        row.Width = total;
        return row;
    }

    private static Sprite _glowSprite;
    private static Sprite GlowSprite => _glowSprite ? _glowSprite : _glowSprite = FxSprites.Rect(64, 32, FxSprites.Soft, "MrpAnnounceGlow");

    private static SpriteRenderer Quad(Transform parent, string name, Sprite sp, float x, float y, float z, float w, float h, int layer)
    {
        var go = new GameObject(name) { layer = layer };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = FxMath.V3(x, y, z);
        float sw = sp ? sp.bounds.size.x : 1f, sh = sp ? sp.bounds.size.y : 1f;
        go.transform.localScale = FxMath.V3(w / sw, h / sh, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.color = FxMath.Rgba(1f, 1f, 1f, 0f);
        return sr;
    }

    // 左上のタスクの一覧と重ならないように、一覧の右の端より右へ寄せる (画面の右の端は越えない)。
    // 一覧の幅は役職の説明などが入ると広がるので、出ている間は見続け、寄せた分は戻さない
    private static void AvoidTasks()
    {
        var hud = Vanilla.Hud;
        var panel = hud ? hud.TaskPanel : null;
        var cam = Camera.main;
        if (!cam || !panel || !panel.background || !panel.background.gameObject.activeInHierarchy) return;
        const float Tab = 0.4f, Gap = 0.2f;
        float half = _width * 0.5f, right = panel.background.bounds.max.x - hud.transform.position.x + Tab;
        float want = FxMath.Min(right + Gap + half, cam.orthographicSize * cam.aspect - Gap - half);
        if (want <= _shift + 0.01f) return;
        _shift = want;
        _go.transform.localPosition = FxMath.V3(_shift, cam.orthographicSize * 0.56f, -40f);
    }

    internal static void Tick()
    {
        if (!_live) return;
        if (!_go)
        {
            _live = false;
            return;
        }
        float t0 = Time.time - _t0;
        float end = In + Hold + Out + (Rows.Count - 1) * RowDelay;
        if (t0 >= end)
        {
            Object.Destroy(_go);
            _go = null;
            _live = false;
            return;
        }
        AvoidTasks();
        foreach (var r in Rows)
        {
            // 全部の行が同じ時に消える (後の行は遅れて出て、出ている時間が短い)
            float t = t0 - r.Delay;
            if (t < 0f) continue; // 遅れて出る行は、出るまで作った時の透明のまま
            float a = t < In ? t / In : t0 > end - Out ? (end - t0) / Out : 1f;
            a = FxMath.Clamp01(a);
            var c = r.Look.Hue(t * 0.35f, 0.42f * a);
            r.Glow.color = FxMath.Rgba(c.r * 0.6f, c.g * 0.6f, c.b * 0.6f, c.a);
            r.Line.color = r.Look.Hue(t * 0.35f + 0.3f, a);
            if (t <= In * 1.5f + 0.1f)
            {
                float g = FxMath.Clamp01(t / (In * 1.5f));
                float grow = 1f - (1f - g) * (1f - g);
                r.Line.transform.localScale = FxMath.V3(FxMath.Max(5.2f * grow, 0.001f), 0.025f, 1f);
            }
            if (r.Mark) r.Mark.color = FxMath.Rgba(1f, 1f, 1f, a);
            if (r.Text) r.Text.alpha = a;
        }
    }
}

[HarmonyPatch(typeof(HudManager), nameof(HudManager.OnGameStart))]
internal static class EpithetAnnouncePatch
{
    public static void Postfix(HudManager __instance)
    {
        try { EpithetAnnounce.OnGameStart(__instance); }
        catch (System.Exception e) { Plugin.Logger.LogWarning($"epithet announce: {e.Message}"); }
    }
}
