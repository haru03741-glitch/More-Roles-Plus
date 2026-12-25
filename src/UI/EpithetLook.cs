using System;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 特別枠 (二つ名) ごとの見た目: 字の色・光が巡る色・空・発表のひと押し。
// 発表・全員への知らせ・終わりの画面・立ち合いの名札・役職一覧の光はここだけを見て、二つ名の名前で分けない
internal sealed class EpithetLook
{
    // 空を作る: (親, 中心 x, y, z, 幅, 高さ, 単独で勝った時の色か, 層, 印の高さ, 印の濃さ) → 根。
    // 根の子に "Mark" と "MarkGlow" を持つ (呼ぶ側が役職名や勝利の字の後ろへ動かす)
    internal delegate GameObject SkyMaker(Transform parent, float cx, float cy, float z, float w, float h, bool blood, int layer, float markH, float markAlpha);

    // 発表で役職名が出る所のひと押し: (親, 役職名の中心 x, y, z, 層, 画面の幅, 高さ, 画面の中心 x, y)
    internal delegate void Accent(Transform parent, float x, float y, float z, int layer, float w, float h, float sx, float sy);

    public Epithet Id;
    public Color NameA, NameB;          // 二つ名の字のグラデーション (外の側 → 中央の側)
    public Color BloodA, BloodB;        // 単独で勝った時の字 (持たない二つ名は NameA/B と同じ)
    public bool HasBlood;               // 単独で勝った時の版 (赤黒い空と欠けた印) を持つか
    public Color Title;                 // 発表の見出し (二つ名の総称) の字
    public string AnnounceHex;          // 全員への知らせの、二つ名の名前の色
    public string AnnounceKey = "Epithet.Announce"; // 全員への知らせの文
    public float[] Hues;                // 光が巡る 3 色 (r, g, b × 3)
    public bool Hidden;                 // 正体を隠す側: 名札の飾りは役職が見える人の画面だけ
    public SkyMaker Sky;
    public Accent Strike;
    public float AccentAt = 1f;         // 発表の始まりから、ひと押しまで (秒)
    public string Film;                 // 発表の画面いっぱいに流す映像 (Resources/Cinema の名前)。流せない時は Sky と Strike で出す
    public string FilmSound;            // 映像の頭から鳴らす音
    public float FilmNameAt;            // 映像の頭から、役職名が出るまで (秒)

    internal Color Hue(float pos, float alpha) => Cycle(Hues, pos, alpha);

    internal static Color Cycle(float[] hues, float pos, float alpha)
    {
        float f = FxMath.Repeat(pos, 1f) * 3f;
        int a = (int)f % 3, b = (a + 1) % 3;
        float u = f - (int)f;
        return FxMath.Rgba(
            hues[a * 3] + (hues[b * 3] - hues[a * 3]) * u,
            hues[a * 3 + 1] + (hues[b * 3 + 1] - hues[a * 3 + 1]) * u,
            hues[a * 3 + 2] + (hues[b * 3 + 2] - hues[a * 3 + 2]) * u, alpha);
    }

    // 航路守: オーロラ (緑・桃・青) と夜明けの空・刀の青 → 桃・役職名を居合の斬り線が横切る
    private static readonly EpithetLook Wayfinder = new()
    {
        Id = Epithet.Wayfinder,
        HasBlood = true,
        NameA = FxMath.Rgba(0.5f, 0.78f, 1f, 1f),
        NameB = FxMath.Rgba(1f, 0.6f, 0.82f, 1f),
        BloodA = FxMath.Rgba(1f, 0.45f, 0.4f, 1f),
        BloodB = FxMath.Rgba(1f, 0.22f, 0.2f, 1f),
        Title = FxMath.Rgba(0.86f, 0.9f, 1f, 1f),
        AnnounceHex = "#9fe8ff",
        Hues = new[] { 0.345f, 0.831f, 1f, 0.18f, 0.9f, 0.69f, 0.663f, 0.545f, 1f },
        Sky = (p, x, y, z, w, h, blood, layer, mh, ma) =>
            WayfinderSky.Make(p, x, y, z, w, h, blood ? WayfinderSky.Tone.Blood : WayfinderSky.Tone.Dawn, layer, mh, ma).Root,
        Strike = (p, x, y, z, layer, w, h, sx, sy) =>
        {
            IntroIai.Play(p, x, y, z, 10f, layer, w, h, sx, sy);
            var lp = PlayerControl.LocalPlayer;
            if (!lp) return;
            SamuraiSound.Swing(lp, 1f);
            SamuraiSound.Rend(lp, 4);
        },
    };

    // 蝕星旅団: 皆既の蝕の空・コロナの白金 → 血の紅・発表は、弔う後ろ姿 → 迫る根と影 → 棺の蓋が閉まり、
    // 小窓から目が覗く映像 (流せない時は、役職名の上で蝕の円の縁に一点の光が灯り、おりんが鳴る)。
    // インポスター側なので、名札の飾りは役職が見える人の画面だけ
    private static readonly EpithetLook Brigade = new()
    {
        Id = Epithet.Brigade,
        NameA = FxMath.Rgba(1f, 0.86f, 0.62f, 1f),
        NameB = FxMath.Rgba(0.95f, 0.24f, 0.22f, 1f),
        BloodA = FxMath.Rgba(1f, 0.86f, 0.62f, 1f),
        BloodB = FxMath.Rgba(0.95f, 0.24f, 0.22f, 1f),
        Title = FxMath.Rgba(1f, 0.84f, 0.76f, 1f),
        AnnounceHex = "#ff9a72",
        AnnounceKey = "Epithet.Announce.Brigade",
        Hues = new[] { 1f, 0.78f, 0.42f, 0.86f, 0.1f, 0.18f, 0.48f, 0.12f, 0.42f },
        Hidden = true,
        Sky = (p, x, y, z, w, h, blood, layer, mh, ma) => EclipseSky.Make(p, x, y, z, w, h, layer, mh, ma).Root,
        Strike = (p, x, y, z, layer, w, h, sx, sy) =>
        {
            EclipseSky.FlareLatest(z);
            Hearing.Self("rite_orin", 0.8f);
        },
        AccentAt = 1.0f,
        Film = "reveal_abyss",
        FilmSound = "reveal_abyss",
        FilmNameAt = 30f / 24f, // 棺の蓋が叩き付けられるコマ
    };

    internal static EpithetLook Of(Epithet e) => e switch
    {
        Epithet.Wayfinder => Wayfinder,
        Epithet.Brigade => Brigade,
        _ => null,
    };

    // 名札に二つ名を飾ってよいか (隠す側は、自分か役職が見える人の画面だけ)
    internal static bool Shown(RoleBase role)
    {
        if (role == null || role.Epithet == Epithet.None) return false;
        var look = Of(role.Epithet);
        if (look == null) return false;
        if (!look.Hidden) return true;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.Data == null) return false;
        if (role.PlayerId == lp.PlayerId) return true;
        if (lp.Data.IsDead && (RoleSettings.GhostSees || Spectate.IsWatching(lp.PlayerId))) return true;
        return role.Team == Team.Impostor && RoleSettings.ImpostorsSeeRoles && lp.Data.Role && lp.Data.Role.IsImpostor;
    }

    // 字の並び「二つ名の総称【二つ名】 役職名」(二つ名と役職名が同じなら役職名は付けない)
    internal static string Line(string roleId, Epithet e, bool withRole)
    {
        string title = Tr.Get("Epithet." + e), epi = Tr.Get(roleId + ".Epithet");
        string s = title + "【" + epi + "】";
        if (!withRole) return s;
        string name = Tr.Get(roleId + ".Name");
        return name == epi ? s : s + " " + name;
    }
}
