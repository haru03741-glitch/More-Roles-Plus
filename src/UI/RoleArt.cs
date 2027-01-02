using System.Collections.Generic;
using System.Reflection;
using AmongUs.GameOptions;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.UI;

// 役職の絵。本編の役職は本編の役職アイコン、MRP の役職は自分の能力ボタンと同じ絵 (AbilityIcon の表)。
// 絵で表せるボタンの無い役職は自前の記号 (Resources/Icons/role_<Id>.png)。本編の役職の型に絵が付いていないクルーメイトは自前の絵、
// インポスターは本編の役職アイコンの絵の中から名前で探す。
internal static class RoleArt
{
    private static HashSet<string> _own;   // 自前の絵がある役職の Id (無い役職で読みに行って毎回エラーを出さないため)
    private static readonly Dictionary<RoleTypes, Sprite> VanillaIcons = new();
    private static Sprite _impostor;
    private static int _scans; // 見つからない版・絵が捨てられた時に、開くたびに全部の絵を走査し続けないため

    // 役職をいちばんよく表す能力ボタンの絵 (試合で押すボタンと同じ絵なので、一覧で見た絵がそのまま手元に出る)
    private static Sprite AbilityIcon(string id) => id switch
    {
        "Alchemist" => ButtonIcons.Small("alchemist_alchemy"),
        "Bakery" => ButtonIcons.Small("bakery_bread"),
        "Comet" => ButtonIcons.Small("comet_boost"),
        "Demolisher" => ButtonIcons.Small("hammer"),
        "Guardian" => ButtonIcons.Small("guardian_guard"),
        "Phosphorus" => ButtonIcons.Small("snr_light"),
        "Polaris" => ButtonIcons.Small("polaris_kill"),
        "PortalMaker" => ButtonIcons.Small("portal"),
        "Rewinder" => ButtonIcons.Small("rewind"),
        "Shaman" => ButtonIcons.Small("shaman_necromancy"),
        "Sheriff" => ButtonIcons.Small("snr_execute"),
        "Sonar" => ButtonIcons.Small("sonar_antenna"),
        "Ubiquitous" => ButtonIcons.Small("snr_drone"),
        "Waraningyou" => ButtonIcons.Small("waraningyou_curse"),
        "Abyss" => ButtonIcons.Small("abyss_sacrifice"),
        "Architect" => ButtonIcons.Small("blueprint"),
        "Camouflager" => ButtonIcons.Small("snr_camo"),
        "Eclipse" => ButtonIcons.Small("eclipse_meteor"),
        "Kunoichi" => ButtonIcons.Small("kunoichi_equip"),
        "Magician" => ButtonIcons.Small("magician_magic"),
        "Mushroomer" => ButtonIcons.Small("snr_mushroom"),
        "Nova" => ButtonIcons.Small("nova_fire"),
        "Proxy" => ButtonIcons.Small("proxy_swap"),
        "Pusher" => ButtonIcons.Small("snr_push"),
        "RemoteController" => ButtonIcons.Small("snr_remote"),
        "RocketLauncher" => ButtonIcons.Small("snr_rocket"),
        "SerialKiller" => ButtonIcons.Small("serialkiller_suicide"),
        "TriggerHappy" => ButtonIcons.Small("snr_gun"),
        "Voyager" => ButtonIcons.Small("voyager_dive"),
        "Witch" => ButtonIcons.Small("witch_spell"),
        "Anchor" => ButtonIcons.Small("anchor_anchor"),
        "Arsonist" => ButtonIcons.Small("snr_oil"),
        "Null" => ButtonIcons.Small("null_phase"),
        "RaccoonChild" => ButtonIcons.Small("raccoon_child"),
        "Scarlet" => ButtonIcons.Small("scarlet_keep"),
        "Spectre" => ButtonIcons.Small("spectre_eat"),
        "SpectreFollower" => ButtonIcons.Small("spectre_eat"),
        "SpectreImmoralist" => ButtonIcons.Small("spectre_place"),
        "Survivor" => ButtonIcons.Small("survivor_vest"),
        "Hawkeye" => ButtonIcons.Small("hawkeye_vision"),
        "WardSpirit" => ButtonIcons.Small("ward_save"),
        _ => null,
    };

    public static Sprite Of(Assignable a)
    {
        if (a == null) return null;
        if (a is not Roles.Builtin.VanillaRole v) return AbilityIcon(a.Id) is { } own && own ? own : Own(a.Id);
        // 本編の役職の一覧を総なめするので 1 回だけ (無い役職の null も覚える・消えた絵は探し直す)
        if (!VanillaIcons.TryGetValue(v.Type, out var s) || (!ReferenceEquals(s, null) && !s))
        {
            s = Menu.MatchInfoExtension.Base(v.Type)?.RoleIconSolid;
            VanillaIcons[v.Type] = s ? s : null;
        }
        if (s) return s;
        return v.Type switch
        {
            RoleTypes.Crewmate => Own("Crewmate"),
            RoleTypes.Impostor => Impostor(),
            _ => null,
        };
    }

    public static Sprite Own(string id)
    {
        if (id == null) return null;
        if (_own == null)
        {
            _own = new HashSet<string>();
            const string prefix = "MoreRolesPlus.Resources.Icons.role_";
            foreach (var n in Assembly.GetExecutingAssembly().GetManifestResourceNames())
                if (n.StartsWith(prefix) && n.EndsWith(".png")) _own.Add(n.Substring(prefix.Length, n.Length - prefix.Length - 4));
        }
        return _own.Contains(id) ? ButtonIcons.Small("role_" + id) : null;
    }

    // 動く役職の絵 (Resources/Icons/role_<Id>_anim.png = 1 コマ AnimFrame px のコマを左上から横へ並べた物)。無い役職は null。
    // 止め絵 (role_<Id>.png) は最初のコマと同じ絵
    public const float AnimFps = 12f;
    private const int AnimFrame = 160;
    private static readonly Dictionary<string, Sprite[]> AnimCache = new();

    public static Sprite[] Animated(Assignable a)
    {
        if (a == null || a is Roles.Builtin.VanillaRole) return null;
        if (AnimCache.TryGetValue(a.Id, out var c) && (c == null || c[0])) return c;
        Sprite[] frames = null;
        var sheet = Own(a.Id + "_anim");
        if (sheet)
        {
            var tex = sheet.texture;
            int cols = tex.width / AnimFrame, rows = tex.height / AnimFrame;
            if (cols > 0 && rows > 0)
            {
                // 止め絵 (320 px・ButtonIcons と同じ 1 単位 172 px) と同じ大きさになるように
                const float ppu = 172f * AnimFrame / 320f;
                frames = new Sprite[cols * rows];
                for (int i = 0; i < frames.Length; i++)
                {
                    // 絵の上が 1 行目 (テクスチャの y は下から)
                    var r = new Rect(i % cols * AnimFrame, (rows - 1 - i / cols) * AnimFrame, AnimFrame, AnimFrame);
                    var sp = Sprite.Create(tex, r, new Vector2(0.5f, 0.5f), ppu, 0, SpriteMeshType.FullRect);
                    sp.name = $"role_{a.Id}_{i}";
                    sp.hideFlags = HideFlags.HideAndDontSave;
                    frames[i] = sp;
                }
            }
        }
        AnimCache[a.Id] = frames;
        return frames;
    }

    // 二つ名のマーク (Resources/Icons/mark_<名前>.png)。役職の一覧で名前のすぐ右に付ける
    public static Sprite Mark(Epithet e) => e == Epithet.None ? null : ButtonIcons.Get("mark_" + e);
    // 大きく出す所の印 (mark_Wayfinder_Large など・名前で選ぶ)
    public static Sprite MarkSprite(string name) => ButtonIcons.Get(name);

    // 役職とマップの挿絵 (Resources/Illus/<id>.jpg・設定画面の右の欄の後ろに敷く)。無い役職は null (代わりの絵は出さない)。
    // 大きいので持つのは最近の数枚だけ (捨てる時はテクスチャごと)
    private static HashSet<string> _illus;
    private static readonly List<(string id, Sprite sp)> IllusCache = new();
    private const int IllusKeep = 4;

    public static Sprite Illustration(Assignable a) =>
        a == null ? null : Illustration(a is Roles.Builtin.VanillaRole v ? v.Type.ToString() : a.Id);

    // 役職の一枚絵 (横長 2:1・右の欄の見出しに明るく出す)。無い役職は null
    public static Sprite Banner(Assignable a) => a == null ? null : Illustration("Role_" + a.Id);

    // ---- 動く一枚絵 (特別枠の役職だけ・Resources/Illus/RoleAnim_<Id>.jpg = 512x256 のコマを横 6 つずつ) ----

    public const float BannerFps = 15f;
    private const int BannerW = 512, BannerH = 256, BannerCols = 6;

    // コマごとに何刻み (1/15 秒) 見せるか。斬りや明かりの落ちる所だけ短い
    private static int[] BannerTicks(string id) => id switch
    {
        "Samurai" => new[] { 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 1, 1, 1, 1 },
        "Abyss" => new[] { 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 3, 3 },
        _ => null,
    };

    // 大きいので持つのは 1 役職だけ (別の役職を開いた時と、画面を閉じた時に捨てる)
    private static string _movingId;
    private static Sprite _movingSheet;
    private static Sprite[] _moving;   // 1/15 秒ごとに見せるコマ (同じコマが続く所は同じ絵を並べる)

    public static float MovingSince { get; private set; }   // 選んだ時刻 (値を変えて欄を作り直しても、動きは続きから)

    public static Sprite[] MovingBanner(Assignable a)
    {
        var ticks = a != null ? BannerTicks(a.Id) : null;
        if (ticks == null) return null;
        if (_movingId == a.Id && _moving != null && _moving[0]) return _moving;
        ReleaseMoving();
        var sheet = ButtonIcons.Decode("Illus", "RoleAnim_" + a.Id, 100f, new Vector2(0.5f, 0.5f), "jpg");
        if (!sheet) return null;
        var tex = sheet.texture;
        int rows = tex.height / BannerH;
        var list = new List<Sprite>();
        for (int i = 0; i < ticks.Length; i++)
        {
            // 絵の上が 1 行目 (テクスチャの y は下から)
            var sp = Sprite.Create(tex, new Rect(i % BannerCols * BannerW, (rows - 1 - i / BannerCols) * BannerH, BannerW, BannerH), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            sp.hideFlags = HideFlags.HideAndDontSave;
            for (int k = 0; k < ticks[i]; k++) list.Add(sp);
        }
        _movingId = a.Id;
        MovingSince = Time.unscaledTime;
        _movingSheet = sheet;
        return _moving = list.ToArray();
    }

    public static void ReleaseMoving()
    {
        if (_moving != null)
        {
            Sprite last = null;
            foreach (var sp in _moving)
            {
                if (ReferenceEquals(sp, last)) continue;
                last = sp;
                if (sp) Object.Destroy(sp);
            }
            if (_movingSheet)
            {
                Object.Destroy(_movingSheet.texture);
                Object.Destroy(_movingSheet);
            }
        }
        _moving = null;
        _movingSheet = null;
        _movingId = null;
    }

    // id = 役職の Id (本編の役職は RoleTypes の名前)・マップは "Map_<番号>"
    public static Sprite Illustration(string id)
    {
        if (_illus == null)
        {
            _illus = new HashSet<string>();
            const string prefix = "MoreRolesPlus.Resources.Illus.";
            foreach (var n in Assembly.GetExecutingAssembly().GetManifestResourceNames())
                if (n.StartsWith(prefix) && n.EndsWith(".jpg")) _illus.Add(n.Substring(prefix.Length, n.Length - prefix.Length - 4));
        }
        if (!_illus.Contains(id)) return null;
        for (int i = 0; i < IllusCache.Count; i++)
        {
            if (IllusCache[i].id != id) continue;
            var hit = IllusCache[i];
            IllusCache.RemoveAt(i);
            if (!hit.sp) break;
            IllusCache.Add(hit);
            return hit.sp;
        }
        var sp = ButtonIcons.Decode("Illus", id, 100f, new Vector2(0.5f, 0.5f), "jpg");
        if (!sp) return null;
        IllusCache.Add((id, sp));
        if (IllusCache.Count > IllusKeep)
        {
            var old = IllusCache[0].sp;
            IllusCache.RemoveAt(0);
            if (old)
            {
                Object.Destroy(old.texture);
                Object.Destroy(old);
            }
        }
        return sp;
    }

    private static Sprite Impostor()
    {
        if (_impostor || _scans >= 3) return _impostor;
        _scans++;
        foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<Sprite>()))
        {
            var sp = o.TryCast<Sprite>();
            if (sp && sp.name == "ICON-Impostor")
            {
                _impostor = sp;
                break;
            }
        }
        return _impostor;
    }
}
