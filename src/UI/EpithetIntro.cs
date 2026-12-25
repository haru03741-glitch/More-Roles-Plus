using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 特別枠 (二つ名) を引いた本人の役職の発表: 本編の発表の後ろを二つ名の空に沈め、印を出し、
// 役職名の上に二つ名の総称 (航路守など)・下に「【二つ名】」を順に出す。役職名が出る所で二つ名ごとのひと押し
// (航路守 = 白い斬り線と鞘走り)。二つ名が映像を持つ時は、空の代わりに映像を画面いっぱいに流し、字は決めのコマで一度に出す。
// 本人の画面だけ。作るのは発表ごとに 1 回で、発表の画面の子なので発表が消えると一緒に消える
internal static class EpithetIntro
{
    private const float TitleAt = 0.6f, NameAt = 0.8f, TextIn = 0.25f;
    private const float MarkScreen = 0.45f, MarkAlpha = 0.55f;
    private const float FilmTextUp = 0.5f, FilmTextSize = 0.88f; // 映像の時に字を上げる量と、役職名の大きさ

    private static int _introId;
    private static GameObject _sky;
    private static EpithetLook _look;
    private static TextMeshPro _title, _name;
    private static Transform _slashParent;
    private static float _t0, _slashX, _slashY, _slashZ, _slashW, _slashH, _screenX, _screenY;
    private static int _layer;
    private static bool _sounded, _live, _film, _named;
    private static IntroCutscene _intro;

    // 陣営の画面が出た時: 映像と音を先に読んでおく (役職がまだ届いていなければ何もしない)
    public static void Warm()
    {
        var role = RoleState.Local;
        var look = role == null ? null : EpithetLook.Of(role.Epithet);
        if (look?.Film == null) return;
        RiteCut.Warm(look.Film);
        try { if (look.FilmSound != null) Hearing.Clip(look.FilmSound); }
        catch (System.Exception e) { Plugin.Logger.LogWarning($"[epithet] warm: {e.Message}"); }
    }

    // 発表の文を書いた直後に毎回呼ばれる (本編のコルーチンが進むたび)。最初の 1 回で作り、以後は何もしない
    public static void Begin(IntroCutscene intro, RoleBase role)
    {
        if (!intro || role == null || role.Epithet == Epithet.None || EpithetLook.Of(role.Epithet) == null) return;
        int id = intro.GetInstanceID();
        if (id == _introId) return; // 同じ発表では作り直さない (字を書き終えて止めた後も)
        _introId = id;
        // ここで投げると本編の発表のコルーチンが止まり、試合が始まらない
        try { Build(intro, role); }
        catch (System.Exception e)
        {
            _live = false;
            if (_film) { _film = false; RiteCut.Stop(); }
            if (_sky) Object.Destroy(_sky);
            if (intro.ourCrewmate) intro.ourCrewmate.gameObject.SetActive(true);
            ShowTexts(intro, 1f);
            Plugin.Logger.LogError($"[epithet] intro: {e}");
        }
    }

    private static void Build(IntroCutscene intro, RoleBase role)
    {
        var cam = Camera.main;
        if (!cam || !intro.RoleText) return;
        _look = EpithetLook.Of(role.Epithet);
        var tf = intro.transform;
        float scale = tf.lossyScale.y > 0.0001f ? tf.lossyScale.y : 1f;
        float h = cam.orthographicSize * 2f / scale + 0.4f, w = h * cam.aspect + 0.4f;
        // 画面の中央 (発表の画面の中での位置)
        var c = tf.InverseTransformPoint(cam.transform.position);
        var rt = intro.RoleText.transform;
        // 映像は人の絵より手前・字より奥 (人は映像の中にいるので隠す)
        int layer = intro.RoleText.gameObject.layer;
        float tz = tf.InverseTransformPoint(rt.position).z;
        _intro = intro;
        _named = false;
        _film = _look.Film != null && RiteCut.PlayIn(_look.Film, tf, c.x, c.y, tz + 0.5f, w, h, layer);
        if (_film)
        {
            if (intro.ourCrewmate) intro.ourCrewmate.gameObject.SetActive(false);
            // 絵の見せ場 (画面の下寄り) に字が重ならないよう、役職名を上へ
            var p = rt.position;
            rt.position = FxMath.V3(p.x, p.y + FilmTextUp * scale, p.z);
            var ls = rt.localScale;
            rt.localScale = FxMath.V3(ls.x * FilmTextSize, ls.y * FilmTextSize, ls.z);
            // 本編が鳴らし始めた役職の音は、映像の頭の静けさを消すので止める
            var data = PlayerControl.LocalPlayer ? PlayerControl.LocalPlayer.Data : null;
            if (data != null && data.Role && data.Role.IntroSound && SoundManager.Instance) SoundManager.Instance.StopSound(data.Role.IntroSound);
        }
        // 役職名の字が実際に描かれている所の中心 (箱の位置は字の位置と違う)
        intro.RoleText.ForceMeshUpdate();
        var rp = tf.InverseTransformPoint(rt.TransformPoint(intro.RoleText.textBounds.center));
        var rz = tf.InverseTransformPoint(rt.position);

        // 夜空は発表の黒い幕 (FrontMost・z -15) の手前で、人 (z -18) より奥。幕より奥だと隠れ、人より手前だと人が暗く沈む
        var black = tf.Find("FrontMost");
        float z = black ? black.localPosition.z - 1.5f : rz.z + 2f;
        _sky = _film ? Cover(tf, c.x, c.y, rz.z + 0.6f, w, h, layer) : _look.Sky(tf, c.x, c.y, z, w, h, false, layer, h * MarkScreen, MarkAlpha);
        // 映像の時は印を出さない
        var markTf = _sky.transform.Find("Mark");
        var glowTf = _sky.transform.Find("MarkGlow");
        // 印は役職名の後ろに重ねる
        float my = rp.y - c.y;
        if (markTf) markTf.localPosition = FxMath.V3(0f, my, -0.01f);
        if (glowTf) glowTf.localPosition = FxMath.V3(0f, my, 0f);

        var src = intro.RoleBlurbText ? intro.RoleBlurbText : intro.RoleText;
        _title = Clone(src, tf, "EpithetTitle", layer);
        _title.text = Tr.Get("Epithet." + role.Epithet);
        _title.fontSize = src.fontSize * 0.85f;
        _title.characterSpacing = 40f;
        _title.color = _look.Title;
        // 「あなたのロールは」は印と見出しに重なるので消す
        if (intro.YouAreText) intro.YouAreText.gameObject.SetActive(false);
        _name = Clone(src, tf, "EpithetName", layer);
        string epi = Tr.Get(role.Id + ".Epithet");
        // 二つ名が役職名と同じなら下の行は出さない (同じ字が 2 つ並ぶ)
        _name.text = epi == Tr.Get(role.Id + ".Name") ? "" : "【" + epi + "】";
        _name.fontSize = src.fontSize * 1.25f;
        _name.fontStyle = FontStyles.Bold;
        _name.color = Color.white; // 元の字の色 (役職の色) がグラデーションに掛かるので白に
        _name.enableVertexGradient = true;
        _name.colorGradient = new VertexGradient(_look.NameA, _look.NameB, _look.NameA, _look.NameB);

        // 役職名は画面の上寄りにあるので、上に見出し・下に二つ名を置く (字の箱の中心から字の中心へのずれを足す)
        float half = intro.RoleText.textBounds.extents.y * rt.lossyScale.y / scale;
        PlaceAt(_title, tf, rp.x, rp.y + half + (_film ? 0.22f : 0.32f), rz.z);
        PlaceAt(_name, tf, rp.x, rp.y - half - (_film ? 0.15f : 0.22f), rz.z);

        // ひと押しは役職名に重ねる。置き場は出す時まで控える
        _slashParent = tf;
        _slashX = rp.x;
        _slashY = rp.y;
        _slashZ = rz.z - 0.3f;
        _slashW = w;
        _slashH = h;
        _screenX = c.x;
        _screenY = c.y;
        _layer = layer;

        _t0 = Time.time;
        _sounded = false;
        _live = true;
        Tick();
        Plugin.Logger.LogInfo($"[epithet] intro role={role.Id} h={h:F2} w={w:F2} roleY={rp.y:F2} z={z:F2} layer={layer}");
    }

    // 映像の 1 コマ目が出るまでの黒い板
    private static GameObject Cover(Transform parent, float x, float y, float z, float w, float h, int layer)
    {
        var go = new GameObject("RevealCover") { layer = layer };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = FxMath.V3(x, y, z);
        go.transform.localScale = FxMath.V3(w, h, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = DuelHud.WhiteSprite();
        sr.color = FxMath.Rgba(0f, 0f, 0f, 1f);
        return go;
    }

    private static void ShowTexts(IntroCutscene intro, float a)
    {
        if (!intro) return;
        if (intro.RoleText) intro.RoleText.alpha = a;
        if (intro.RoleBlurbText) intro.RoleBlurbText.alpha = a;
    }

    // 映像の時: 字は決めのコマまで出さず、そのコマで役職名・見出し・二つ名を一度に、説明は少し遅れて出す
    private static void FilmTick()
    {
        float t = RiteCut.Now;
        if (t >= 0f && !_sounded)
        {
            _sounded = true;
            if (_look.FilmSound != null) Hearing.Self(_look.FilmSound, 1f);
        }
        // 1 コマ目が出ないまま過ぎた時 (展開が間に合わない) も、字は出す
        float n = FxMath.Max(t, Time.time - _t0 - 0.5f) - _look.FilmNameAt;
        if (n < 0f)
        {
            ShowTexts(_intro, 0f); // 本編が色を書き直すと濃さが戻る
            _title.alpha = _name.alpha = 0f;
            return;
        }
        if (!_named)
        {
            _named = true;
            if (_intro && _intro.RoleText) _intro.RoleText.alpha = 1f;
            _title.alpha = _name.alpha = 1f;
            _title.characterSpacing = 15f;
            // 役職の色 (赤) の説明は、小窓の赤い目に重なると読めない
            if (_intro && _intro.RoleBlurbText) _intro.RoleBlurbText.color = FxMath.Rgba(1f, 0.90f, 0.85f, 0f);
        }
        float k = FxMath.Clamp01((n - 0.12f) / 0.2f);
        if (_intro && _intro.RoleBlurbText) _intro.RoleBlurbText.alpha = k;
        if (k >= 1f) _live = false;
    }

    // 字の描かれる中心が (x, y) に来るように置く
    private static void PlaceAt(TextMeshPro tmp, Transform space, float x, float y, float z)
    {
        var t = tmp.transform;
        t.localPosition = FxMath.V3(x, y, z);
        tmp.ForceMeshUpdate();
        var c = space.InverseTransformPoint(t.TransformPoint(tmp.textBounds.center));
        t.localPosition = FxMath.V3(x - (c.x - x), y - (c.y - y), z);
    }

    private static TextMeshPro Clone(TextMeshPro src, Transform parent, string name, int layer)
    {
        var go = Object.Instantiate(src.gameObject, parent);
        go.name = name;
        go.layer = layer;
        for (int i = go.transform.childCount - 1; i >= 0; i--) Object.Destroy(go.transform.GetChild(i).gameObject);
        var tmp = go.GetComponent<TextMeshPro>();
        tmp.enableWordWrapping = false;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.alpha = 0f;
        return tmp;
    }

    internal static void Tick()
    {
        // 映像は字を書き終えた後も発表が閉じるまで流れる。発表が消えると RiteCut が自分で片付ける
        if (_film)
        {
            RiteCut.Tick();
            if (!RiteCut.On) _film = _live = false;
        }
        if (!_live) return;
        if (!_sky)
        {
            _live = false;
            return;
        }
        if (_film) { FilmTick(); return; }
        float t = Time.time - _t0;
        float tk = FxMath.Clamp01((t - TitleAt) / TextIn), nk = FxMath.Clamp01((t - NameAt) / TextIn);
        _title.alpha = tk;
        _title.characterSpacing = 40f - 25f * (1f - (1f - tk) * (1f - tk));
        _name.alpha = nk;
        float ns = 1.15f - 0.15f * (1f - (1f - nk) * (1f - nk));
        _name.transform.localScale = FxMath.V3(ns, ns, 1f);

        if (t >= _look.AccentAt && !_sounded)
        {
            _sounded = true;
            if (_slashParent) _look.Strike(_slashParent, _slashX, _slashY, _slashZ, _layer, _slashW, _slashH, _screenX, _screenY);
        }
        // 字が出きってひと押しも済んだら、これ以上は書かない (空とひと押しはそれぞれの部品が動かす)
        if (_sounded && tk >= 1f && nk >= 1f) _live = false;
    }
}
