// The 300x375 hat picture format (pivot 0.53/0.575, width * 0.375 px per unit) follows
// https://github.com/TheOtherRolesAU/TheOtherRoles TheOtherRoles/Modules/CustomHats (GPL-3.0) and SuperNewRoles' custom cosmetics.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using InnerNet;
using MoreRolesPlus.Net;
using UnityEngine;

namespace MoreRolesPlus.Menu;

// MRP だけの帽子とバイザー (作ってくださった方の絵を DLL に埋め込んだ物)。
// 本編の帽子の一覧 (HatManager) には足さない。本編が着せ替えの作りを変えても壊れないように、
// サーバーに見える着せ替えは本編の物のまま、「MRP の帽子を何にしたか」だけを MRP の電文で全員に配り、
// 受け取った端末が本編の帽子の絵の所 (HatParent の FrontLayer) を毎フレーム MRP の絵に差し替える。
// 帽子は 2 つ重ねられる (1 つ目は本編の帽子の絵の所、2 つ目はその手前に 1 枚足して描く)。
// バイザーは帽子と同じ枠の絵なので、帽子の後ろ (体の手前) に 1 枚足して描き、本編のバイザーは隠す。
// 外した時は本編の帽子・バイザーを付け直して元に戻す
internal static class MrpCosmetics
{
    // Body = 体の上に重ねて着る物 (胴)・Full = 体の絵ごと描き替える全身の物 (胴の物とは一緒に着ない)
    internal enum Kind : byte { Hat, Visor, Back, Body, Full }

    internal sealed class Item
    {
        public string Id, Author;
        public Kind Kind;
        public bool Adaptive;              // 赤・青の所を体の色・影の色で塗る
        public string Over;                // Front の上に重ねる、体の色に染めない絵 (手だけを染めて顔は元の色のまま見せるバイザー用)
        public string Card;                // 一覧の札の絵 (無ければ Front)。体の色に染めずに出す
        public string Front, Climb, ClimbLeft; // Resources/Cosmetics の絵の名前 (梯子の絵は無ければ梯子の間は出さない)
        public bool FullBody;              // 体を丸ごと包む物 (着ている間は中の体・肌着を描かない。はみ出して見えるので)
        public bool ClimbSteps;            // 梯子の絵に足を動かす絵 (<Climb>0..3 / <ClimbLeft>0..3) がある
        // 全身の物の口の中 (中の人のバイザーが見える所) の真ん中 (絵の左上からの px) と、そこへ入れるバイザーの大きさ。
        // バイザーをこれより奥にすると、口を透かした絵 (<名前>_m) の奥にバイザーを縮めて口へ合わせて描く
        public Vector2? Mouth;
        public float MouthScale = 1f;
        public string Walk;                // 全身の物の歩きの絵 (<Walk>0..<WalkFrames-1>)。無ければ歩く間も正面の絵
        public bool Owned;                 // 持ち主を決めた物 (着てよい人は Owns で決める・着てよくない人には一覧にも出さない)
        public bool Layered;               // 体の手前と奥に重ねる動く絵 (MrpBodySkin.Layers)。帽子の物なら本編の帽子の絵の所には描かない
        public string NameKey => "Cos." + Id;
    }

    // 「弔いのヴェール」(頭) と「弔いのドレス」(胴)。別々にも一緒にも着られる
    internal const string MournVeilId = "mournveil", MournDressId = "mourndress";
    // 「サムライの衣装」(胴): 体のまわりに浮く破れた帯
    internal const string SamuraiId = "samuraisash";
    // 「雷神の装甲」(全身)
    internal const string RaimentId = "candyraiment";

    internal static readonly Item[] All =
    {
        new() { Id = "daten", Author = "あいぬあ", Kind = Kind.Hat, Front = "daten_front" },
        new() { Id = "nankasasatteru", Author = "あいぬあ", Kind = Kind.Hat, Front = "nankasasatteru_front", Climb = "nankasasatteru_climb" },
        new() { Id = "risu", Author = "あいぬあ", Kind = Kind.Hat, Adaptive = true, Front = "risu_front", Climb = "risu_climb" },
        new() { Id = "shirokumabou", Author = "あいぬあ", Kind = Kind.Hat, Front = "shirokumabou_front", Climb = "shirokumabou_climb" },
        new() { Id = "sodateterundesu", Author = "あいぬあ", Kind = Kind.Hat, Front = "sodateterundesu_front", Climb = "sodateterundesu_climb" },
        new() { Id = "tyranno", Author = "あいぬあ", Kind = Kind.Hat, FullBody = true, Front = "tyranno_front", Climb = "tyranno_climb", ClimbLeft = "tyranno_climbleft", Walk = "tyranno_walk", ClimbSteps = true, Mouth = new Vector2(194f, 192f), MouthScale = 0.85f },
        new() { Id = "tyrannocolor", Author = "あいぬあ", Kind = Kind.Hat, Adaptive = true, FullBody = true, Front = "tyrannocolor_front", Climb = "tyrannocolor_climb", ClimbLeft = "tyrannocolor_climbleft", Walk = "tyrannocolor_walk", ClimbSteps = true, Mouth = new Vector2(194f, 192f), MouthScale = 0.85f },
        new() { Id = "wakusei", Author = "あいぬあ", Kind = Kind.Hat, Front = "wakusei_front", Climb = "wakusei_climb" },
        new() { Id = "kurozukin", Author = "あいぬあ", Kind = Kind.Hat, Front = "kurozukin_front", Climb = "kurozukin_climb" },
        new() { Id = "ookamituki", Author = "あいぬあ", Kind = Kind.Hat, Adaptive = true, Front = "ookamituki_front", Climb = "ookamituki_climb" },
        new() { Id = "shitapero", Author = "あいぬあ", Kind = Kind.Hat, Adaptive = true, Front = "shitapero_front" },
        new() { Id = "irofood", Author = "ポテサラ", Kind = Kind.Hat, Adaptive = true, Front = "irofood_front", Climb = "irofood_climb" },
        new() { Id = "owo", Author = "ポテサラ", Kind = Kind.Visor, Front = "owo_front" },
        new() { Id = "face_good", Author = "ポテサラ", Kind = Kind.Visor, Adaptive = true, Front = "face_good_front", Over = "face_good_over", Card = "face_good_card" },
        new() { Id = "face_nemu", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_nemu_front" },
        new() { Id = "face_ten", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_ten_front" },
        new() { Id = "face_mashiro", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_mashiro_front" },
        new() { Id = "face_honwaka", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_honwaka_front" },
        new() { Id = "face_naki", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_naki_front" },
        new() { Id = "face_jito", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_jito_front" },
        new() { Id = "face_kirakira", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_kirakira_front" },
        new() { Id = "face_neko", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_neko_front" },
        new() { Id = "face_odoroki", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_odoroki_front" },
        new() { Id = "face_nikoniko", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_nikoniko_front" },
        new() { Id = "face_komari", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_komari_front" },
        new() { Id = "face_okori", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_okori_front" },
        new() { Id = "face_wink", Author = "ポテサラ", Kind = Kind.Visor, Front = "face_wink_front" },
        new() { Id = "face_nagekiss", Author = "ポテサラ", Kind = Kind.Visor, Adaptive = true, Front = "face_nagekiss_front", Over = "face_nagekiss_over", Card = "face_nagekiss_card" },
        // 背中に浮かぶ輪 (部品をシェーダで動かす。Front は一覧の札の絵だけ)
        new() { Id = "candyraiko", Author = "MRP", Kind = Kind.Back, Front = "candyraiko_thumb", Owned = true },
        // 体の絵ごと描き替える装甲と、体から流れる帯 (体の絵を塗るシェーダと帯のメッシュで動かす。Front は一覧の札の絵だけ)
        new() { Id = RaimentId, Author = "MRP", Kind = Kind.Full, Front = "candyraiment_thumb", Owned = true },
        // 体の手前と奥に重ねる動く絵 (Front は一覧の札の絵だけ)
        new() { Id = MournVeilId, Author = "MRP", Kind = Kind.Hat, Front = "mournveil_thumb", Owned = true, Layered = true },
        new() { Id = MournDressId, Author = "MRP", Kind = Kind.Body, Front = "mourndress_thumb", Owned = true, Layered = true },
        new() { Id = SamuraiId, Author = "MRP", Kind = Kind.Body, Front = "samuraisash_thumb", Owned = true, Layered = true },
    };

    internal static Item Find(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (var i in All) if (i.Id == id) return i;
        return null;
    }

    // ── 絵 ─────────────────────────────────────────────

    private static readonly Vector2 Pivot = new(0.53f, 0.575f);
    private const float Ppu = 300f * 0.375f;
    private static readonly Dictionary<string, Sprite> Sprites = new();
    private static readonly Dictionary<string, Sprite> Thumbs = new();

    internal static Sprite Art(string name)
    {
        if (name == null) return null;
        if (Sprites.TryGetValue(name, out var sp) && sp) return sp;
        sp = Roles.ButtonIcons.Decode("Cosmetics", name, Ppu, Pivot);
        if (sp) Sprites[name] = sp;
        return sp;
    }

    // 一覧の札に出す小さい絵 (枠の透明な所を切り落とし、真ん中を原点にした物)
    internal static Sprite Thumb(Item item)
    {
        if (item == null) return null;
        if (Thumbs.TryGetValue(item.Id, out var sp) && sp) return sp;
        var full = Art(item.Card ?? item.Front);
        if (!full) return null;
        var tex = full.texture;
        var bb = Bounds(item.Card ?? item.Front);
        int x0 = 0, y0 = 0, x1 = -1, y1 = -1;
        if (bb != null) { x0 = (int)bb.Value.x; y0 = (int)bb.Value.y; x1 = (int)bb.Value.z; y1 = (int)bb.Value.w; }
        if (x1 < x0) { x0 = 0; y0 = 0; x1 = tex.width - 1; y1 = tex.height - 1; }
        sp = Sprite.Create(tex, new Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1), new Vector2(0.5f, 0.5f), Ppu);
        sp.hideFlags = HideFlags.HideAndDontSave;
        Thumbs[item.Id] = sp;
        return sp;
    }

    private static readonly Dictionary<string, Vector4?> BoundsOf = new();

    // 絵の透明でない所の枠 (左下が原点の px: x0, y0, x1, y1)。描く用の絵は CPU 側のピクセルを捨てているので、
    // 読める絵を一時的に作って調べる
    internal static Vector4? Bounds(string name)
    {
        if (BoundsOf.TryGetValue(name, out var got)) return got;
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        Texture2D read = null;
        try
        {
            using var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream($"MoreRolesPlus.Resources.Cosmetics.{name}.png");
            using var ms = new System.IO.MemoryStream();
            s.CopyTo(ms);
            read = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (ImageConversion.LoadImage(read, ms.ToArray(), false))
            {
                var px = read.GetPixels32();
                int w = read.width, h = read.height;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (px[y * w + x].a > 20)
                        {
                            if (x < x0) x0 = x;
                            if (x > x1) x1 = x;
                            if (y < y0) y0 = y;
                            if (y > y1) y1 = y;
                        }
            }
        }
        catch (Exception e) { Plugin.Logger.LogWarning($"cosmetic bounds {name}: {e.Message}"); }
        finally { if (read) UnityEngine.Object.Destroy(read); }
        got = x1 < 0 ? null : new Vector4(x0, y0, x1, y1);
        BoundsOf[name] = got;
        return got;
    }

    // ── 自分の装備 ─────────────────────────────────────────

    private static ConfigEntry<string> _hat, _hat2, _visor, _back, _body, _full;
    private static ConfigEntry<string> _order;
    public static int Version { get; private set; }

    public static void Bind(ConfigFile cfg)
    {
        _hat = cfg.Bind("Client", "MrpHat", "", "MRP-only hat id (empty = none)");
        _hat2 = cfg.Bind("Client", "MrpHat2", "", "Second MRP-only hat id, drawn in front of the first (empty = none)");
        _visor = cfg.Bind("Client", "MrpVisor", "", "MRP-only visor id (empty = none)");
        _back = cfg.Bind("Client", "MrpBack", "", "MRP-only back item id (empty = none)");
        _body = cfg.Bind("Client", "MrpBody", "", "MRP-only body item id (empty = none)");
        _full = cfg.Bind("Client", "MrpFull", "", "MRP-only full-body item id, worn instead of a body item (empty = none)");
        MoveSaved();
        _order = cfg.Bind("Client", "MrpLayerOrder", "201", "Stacking order of the MRP items from back to front (0 = hat 1, 1 = hat 2, 2 = visor)");
    }

    // 物の種類を替えた物 (体 → 全身・帽子) を前のバージョンで着ていたら、今の種類の枠へ移す。
    // 残すと着ていない事になるのに、毎フレームの「誰も着ていない」の判定 (NoneOfMine) も外れたままになる
    private static void MoveSaved()
    {
        foreach (var e in new[] { _hat, _hat2, _visor, _back, _body, _full })
        {
            var item = Find(e.Value);
            if (item == null) continue;
            var want = item.Kind switch { Kind.Hat => e == _hat2 ? _hat2 : _hat, Kind.Visor => _visor, Kind.Back => _back, Kind.Body => _body, _ => _full };
            if (want == e) continue;
            if (string.IsNullOrEmpty(want.Value)) want.Value = item.Id;
            e.Value = "";
        }
        if (!string.IsNullOrEmpty(_full.Value) && Find(_full.Value) != null) _body.Value = "";
    }

    // 保存した名前が別の種類の物になっていたら (物の種類を替えた時) 着ていない事にする
    public static Item MyHat => IfWearable(Of(_hat?.Value, Kind.Hat));
    public static Item MyHat2 => IfWearable(Of(_hat2?.Value, Kind.Hat));
    public static Item MyVisor => IfWearable(Of(_visor?.Value, Kind.Visor));
    public static Item MyBack => IfWearable(Of(_back?.Value, Kind.Back));
    public static Item MyBody => IfWearable(Of(_body?.Value, Kind.Body));
    public static Item MyFull => IfWearable(Of(_full?.Value, Kind.Full));

    // 持ち主を決めた物を、そのフレンドコードの人が着てよいか。判定はここだけ (自分の一覧も、人から届いた物の確かめも)。
    // 開発者の名簿 (DevUsers) か、ログインボーナスの記録 (MRP のサーバー) で決める
    internal static bool Owns(Item item, string friendCode) => item != null && (Dev.DevUsers.OwnsSkin(item.Id, friendCode) || LoginBonus.OwnedBy(friendCode, item.Id) == true);

    // その人が着てよいかが分かっているか (フレンドコードが届いていない・サーバーに聞いている途中なら false = 後で確かめ直す)
    private static bool Known(Item item, string friendCode) =>
        !string.IsNullOrEmpty(friendCode) && (!LoginBonus.Gives(item.Id) || Dev.DevUsers.OwnsSkin(item.Id, friendCode) || LoginBonus.OwnedBy(friendCode, item.Id) != null);

    // 持ち主を決めた物は、自分が着てよい時だけ (フレンドコードはログインの後に決まるので、決まるまでは毎回確かめる)
    private static readonly Dictionary<string, bool> MineOk = new();

    internal static bool CanWear(Item item)
    {
        if (item == null) return false;
        if (!item.Owned) return true;
        if (LoginBonus.Has(item.Id)) return true;
        if (MineOk.TryGetValue(item.Id, out bool ok)) return ok;
        string fc = Dev.DevUsers.LocalFriendCode;
        if (string.IsNullOrEmpty(fc)) return false;
        ok = Dev.DevUsers.OwnsSkin(item.Id, fc);
        MineOk[item.Id] = ok;
        return ok;
    }

    private static Item IfWearable(Item item) => CanWear(item) ? item : null;

    // その種類の枠を出すか (着てよい物が 1 つでもある)
    internal static bool AnyOf(Kind kind)
    {
        foreach (var i in All) if (i.Kind == kind && CanWear(i)) return true;
        return false;
    }

    // 重ねる順 (奥 → 手前に並べた枠の番号。0 = 帽子 1・1 = 帽子 2・2 = バイザー)。既定はバイザー・帽子 1・帽子 2
    private static readonly int[] DefaultOrder = { 2, 0, 1 };

    // 毎フレーム聞かれるので、保存値が変わった時だけ読み直す
    private static string _orderFrom;
    private static int[] _orderParsed;

    public static int[] MyOrder
    {
        get
        {
            string v = _order?.Value;
            if (_orderParsed == null || !ReferenceEquals(v, _orderFrom)) { _orderFrom = v; _orderParsed = Parse(v); }
            return (int[])_orderParsed.Clone();
        }
    }

    private static byte MyCode
    {
        get { _ = MyOrder; return Code(_orderParsed); }
    }

    private static int[] Parse(string v)
    {
        if (v is { Length: 3 })
        {
            var o = new int[3];
            bool ok = true;
            for (int i = 0; i < 3 && ok; i++)
            {
                o[i] = v[i] - '0';
                ok = o[i] is >= 0 and <= 2 && Array.IndexOf(o, o[i]) == i;
            }
            if (ok) return o;
        }
        return (int[])DefaultOrder.Clone();
    }

    // 電文に載せる形 (奥から 9・3・1 の重み)
    private static byte Code(int[] o) => (byte)(o[0] * 9 + o[1] * 3 + o[2]);

    // 電文の形 → 枠ごとの前後 (0 = 一番奥〜2 = 一番手前)。27 通りしか無いので最初に表にしておく
    private static readonly int[][] RankTable = BuildRanks();

    private static int[][] BuildRanks()
    {
        var t = new int[27][];
        for (int code = 0; code < 27; code++)
        {
            var o = new[] { code / 9 % 3, code / 3 % 3, code % 3 };
            if (o[0] == o[1] || o[1] == o[2] || o[0] == o[2]) o = DefaultOrder;
            var r = new int[3];
            for (int i = 0; i < 3; i++) r[o[i]] = i;
            t[code] = r;
        }
        return t;
    }

    // 並びの pos 番目と pos+1 番目 (0 = 一番奥) を入れ替える
    public static void Swap(int pos)
    {
        if (_order == null || pos is < 0 or > 1) return;
        var o = MyOrder;
        (o[pos], o[pos + 1]) = (o[pos + 1], o[pos]);
        _order.Value = $"{o[0]}{o[1]}{o[2]}";
        Version++;
        if (PlayerControl.LocalPlayer && AmongUsClient.Instance && AmongUsClient.Instance.AmConnected) Share.Send(Pack());
    }

    // 枠の前後 (0 = 一番奥〜2 = 一番手前)
    internal static int Rank(int slot, int code) => RankTable[code is >= 0 and < 27 ? code : 0][slot];

    // 本編の帽子・バイザーのタブで付け替えた時: その種類の MRP の物を全部外す
    public static void Equip(Kind kind, Item item)
    {
        if (kind == Kind.Hat) { EquipSlot(0, item); if (item == null) EquipSlot(1, null); }
        else EquipSlot(2, item);
    }

    // 枠 (0 = 帽子 1・1 = 帽子 2・2 = バイザー・3 = 背中・4 = 胴・5 = 全身) に付ける (item = null で外す)。
    // もう片方の帽子の枠に同じ物があれば入れ替える。胴と全身はどちらか 1 つ (着ると他方を外す)。部屋にいれば全員へ配る
    public static void EquipSlot(int slot, Item item)
    {
        var want = KindOfSlot(slot);
        if (item != null && (item.Kind != want || !CanWear(item))) return;
        if (slot >= 3)
        {
            var e = slot switch { 3 => _back, 4 => _body, _ => _full };
            if (e == null || e.Value == (item?.Id ?? "")) return;
            e.Value = item?.Id ?? "";
            // 胴と全身は一緒に着ない
            var other = item == null ? null : slot == 4 ? _full : slot == 5 ? _body : null;
            bool cleared = other != null && other.Value != "";
            if (cleared) other.Value = "";
            Version++;
            if (PlayerControl.LocalPlayer && AmongUsClient.Instance && AmongUsClient.Instance.AmConnected)
            {
                ShareOwned.Send(((byte)want, OwnedOf(want)?.Id ?? ""));
                if (cleared) ShareOwned.Send(((byte)(slot == 4 ? Kind.Full : Kind.Body), ""));
            }
            return;
        }
        var entry = slot switch { 0 => _hat, 1 => _hat2, _ => _visor };
        if (entry == null) return;
        string v = item?.Id ?? "";
        if (entry.Value == v) return;
        if (slot < 2 && item != null)
        {
            var otherEntry = slot == 0 ? _hat2 : _hat;
            if (otherEntry != null && otherEntry.Value == v) otherEntry.Value = entry.Value;
        }
        entry.Value = v;
        Version++;
        var me = PlayerControl.LocalPlayer;
        if (me && AmongUsClient.Instance && AmongUsClient.Instance.AmConnected) Share.Send(Pack());
    }

    internal static Kind KindOfSlot(int slot) => slot switch { 2 => Kind.Visor, 3 => Kind.Back, 4 => Kind.Body, 5 => Kind.Full, _ => Kind.Hat };

    private static Item OwnedOf(Kind kind) => kind switch { Kind.Back => MyBack, Kind.Body => MyBody, Kind.Full => MyFull, _ => null };

    private static (string, string, string, byte) Pack() => (MyHat?.Id ?? "", MyHat2?.Id ?? "", MyVisor?.Id ?? "", MyCode);

    // ── 配る ─────────────────────────────────────────────

    private static readonly Dictionary<int, (Item Hat, Item Hat2, Item Visor, int Front)> ByClient = new();
    // 背中・胴・全身の物。持ち主を決めた物は持ち主を確かめた物だけ
    private static readonly Dictionary<int, Item> BackByClient = new(), BodyByClient = new(), FullByClient = new();
    private static bool _sendPending;
    private static long _sendAt;
    private static int _room;

    internal static readonly RemoteCall<(string Hat, string Hat2, string Visor, byte Front)> Share = new("Cosmetic.Share", Route.Anyone,
        (w, v) => { w.Write(v.Hat ?? ""); w.Write(v.Hat2 ?? ""); w.Write(v.Visor ?? ""); w.Write(v.Front); },
        r => (r.ReadString(), r.ReadString(), r.ReadString(), r.ReadByte()), (sender, v) => Receive(sender, v));

    private static void Receive(PlayerControl sender, (string Hat, string Hat2, string Visor, byte Front) v)
    {
        if (!sender) return;
        // 知らない物 (新しいバージョンの物) は無い事にする。持ち主を決めた物は、送った人が着てよい物だけ
        bool wait = false;
        var hat = Checked(sender, Of(v.Hat, Kind.Hat), ref wait);
        var hat2 = Checked(sender, Of(v.Hat2, Kind.Hat), ref wait);
        var visor = Checked(sender, Of(v.Visor, Kind.Visor), ref wait);
        // フレンドコードがまだ届いていない: 確かめられない物は外して描き、届いてから受け取り直す
        if (wait) PendingShare[sender.OwnerId] = (sender, v);
        else PendingShare.Remove(sender.OwnerId);
        if (hat == null && hat2 == null && visor == null) ByClient.Remove(sender.OwnerId);
        else ByClient[sender.OwnerId] = (hat, hat2, visor, v.Front);
    }

    // 持ち主を決めた物を、送った人が着てよいか確かめる (フレンドコードが無ければ wait を立てて null)
    private static Item Checked(PlayerControl sender, Item item, ref bool wait)
    {
        if (item is not { Owned: true }) return item;
        string fc = sender.Data != null ? sender.Data.FriendCode : null;
        if (!Known(item, fc)) { wait = true; return null; }
        if (Owns(item, fc)) return item;
        Plugin.Logger.LogInfo($"cosmetic {item.Kind} {item.Id} from {sender.PlayerId} ignored (not an owner)");
        return null;
    }

    // 背中・胴・全身の物は別に配る (種類と名前)。持ち主を決めた物は、送った人が着てよい物だけ受け取る
    internal static readonly RemoteCall<(byte Kind, string Id)> ShareOwned = new("Cosmetic.Owned", Route.Anyone,
        (w, v) => { w.Write(v.Kind); w.Write(v.Id ?? ""); }, r => (r.ReadByte(), r.ReadString()), (sender, v) => ReceiveOwned(sender, (Kind)v.Kind, v.Id));

    private static Dictionary<int, Item> OwnedTable(Kind kind) => kind switch { Kind.Body => BodyByClient, Kind.Back => BackByClient, Kind.Full => FullByClient, _ => null };

    private static void ReceiveOwned(PlayerControl sender, Kind kind, string id)
    {
        if (!sender) return;
        var table = OwnedTable(kind);
        if (table == null) return;
        var item = Of(id, kind);
        var key = (sender.OwnerId, kind);
        if (item is { Owned: true })
        {
            string fc = sender.Data != null ? sender.Data.FriendCode : null;
            if (!Known(item, fc))
            {
                // 入った直後などでフレンドコードがまだ届いていない・サーバーに聞いている途中: 分かってから確かめ直す
                Pending[key] = (sender, item);
                return;
            }
            if (!Owns(item, fc))
            {
                Plugin.Logger.LogInfo($"cosmetic {kind} {item.Id} from {sender.PlayerId} ignored (not an owner)");
                item = null;
            }
        }
        Pending.Remove(key);
        if (item == null) table.Remove(sender.OwnerId);
        else table[sender.OwnerId] = item;
    }

    // フレンドコードの届いていない送り主の背中・胴・全身の物と、帽子とバイザーの組 (1 秒ごとに確かめ直す)
    private static readonly Dictionary<(int Client, Kind Kind), (PlayerControl Sender, Item Item)> Pending = new();
    private static readonly Dictionary<int, (PlayerControl Sender, (string Hat, string Hat2, string Visor, byte Front) V)> PendingShare = new();
    private static readonly List<int> ShareKeys = new();
    private static long _pendingAt;

    private static void TickPending()
    {
        if (Pending.Count == 0 && PendingShare.Count == 0 || Environment.TickCount64 < _pendingAt) return;
        _pendingAt = Environment.TickCount64 + 1000;
        if (PendingShare.Count > 0)
        {
            ShareKeys.Clear();
            ShareKeys.AddRange(PendingShare.Keys);
            foreach (int key in ShareKeys)
            {
                var (pc, v) = PendingShare[key];
                if (!pc) { PendingShare.Remove(key); continue; }
                if (pc.Data != null && !string.IsNullOrEmpty(pc.Data.FriendCode)) Receive(pc, v);
            }
        }
        List<(int, Kind)> done = null;
        foreach (var kv in Pending)
        {
            var (pc, item) = kv.Value;
            if (!pc) { (done ??= new()).Add(kv.Key); continue; }
            string fc = pc.Data != null ? pc.Data.FriendCode : null;
            if (!Known(item, fc)) continue;
            (done ??= new()).Add(kv.Key);
            if (Owns(item, fc)) OwnedTable(kv.Key.Kind)[kv.Key.Client] = item;
            else Plugin.Logger.LogInfo($"cosmetic {kv.Key.Kind} {item.Id} from {pc.PlayerId} ignored (not an owner)");
        }
        if (done != null) foreach (var k in done) Pending.Remove(k);
    }

    private static void DropClient(int client)
    {
        ByClient.Remove(client);
        BackByClient.Remove(client);
        BodyByClient.Remove(client);
        FullByClient.Remove(client);
        Pending.Remove((client, Kind.Back));
        Pending.Remove((client, Kind.Body));
        Pending.Remove((client, Kind.Full));
        PendingShare.Remove(client);
    }

    private static Item Of(string id, Kind kind)
    {
        var i = Find(id);
        return i != null && i.Kind == kind ? i : null;
    }

    // 誰か (自分も) が出てきた: 少し待ってから自分の装備を全員へ配る (後から入った人に届けるため)
    public static void ScheduleSend()
    {
        _sendPending = true;
        _sendAt = Environment.TickCount64 + 1500;
    }

    public static void Tick()
    {
        TickPending();
        if (!_sendPending || Environment.TickCount64 < _sendAt) return;
        _sendPending = false;
        if (!PlayerControl.LocalPlayer) return;
        Share.Send(Pack());
        var back = MyBack;
        if (back != null) ShareOwned.Send(((byte)Kind.Back, back.Id));
        var body = MyBody;
        if (body != null) ShareOwned.Send(((byte)Kind.Body, body.Id));
        var full = MyFull;
        if (full != null) ShareOwned.Send(((byte)Kind.Full, full.Id));
    }

    public static void OnJoined()
    {
        int room = AmongUsClient.Instance ? AmongUsClient.Instance.GameId : 0;
        if (room == _room) return;
        _room = room;
        ByClient.Clear();
        BackByClient.Clear();
        BodyByClient.Clear();
        FullByClient.Clear();
        Pending.Clear();
        PendingShare.Clear();
        MrpBodySkin.OnJoined();
    }

    public static void OnExit() { _room = 0; HideAll = false; }

    public static void OnLeft(ClientData c)
    {
        if (c != null) DropClient(c.Id);
    }

    // ── 誰の装備を描くか ─────────────────────────────────────

    // 着せ替え画面で本編の帽子・バイザーを選んでいる間の見本は、本編の物を見せる
    internal static bool PreviewVanillaHat, PreviewVanillaVisor;

    // MRP の着せ替えを付けない見本 (ショップの購入確認の右の人: 本編と同じく素の体に品だけを見せる)
    internal static IntPtr PlainPreview;

    private static readonly Dictionary<IntPtr, CosmeticsLayer> LayerOf = new();
    private static readonly Dictionary<IntPtr, PlayerControl> PlayerOf = new();

    private static CosmeticsLayer Layer(HatParent hp)
    {
        var key = hp.Pointer;
        if (LayerOf.TryGetValue(key, out var l) && l) return l;
        l = hp.GetComponentInParent<CosmeticsLayer>();
        if (l) LayerOf[key] = l;
        return l;
    }

    private static (Item Hat, Item Hat2, Item Visor, int Front, Item Back, Item Body, Item Full) Mine => (MyHat, MyHat2, MyVisor, MyCode, MyBack, MyBody, MyFull);

    private static (Item Hat, Item Hat2, Item Visor, int Front, Item Back, Item Body, Item Full) ItemsOf(PlayerControl pc)
    {
        if (!pc) return default;
        if (pc.AmOwner) return Mine;
        int id = pc.OwnerId;
        BackByClient.TryGetValue(id, out var back);
        BodyByClient.TryGetValue(id, out var body);
        // 胴と全身は一緒に着ない (両方届いていたら全身を描く)
        if (FullByClient.TryGetValue(id, out var full)) body = null;
        return ByClient.TryGetValue(id, out var v) ? (v.Hat, v.Hat2, v.Visor, v.Front, back, body, full) : (null, null, null, 0, back, body, full);
    }

    // 部屋の中の人の MRP の着せ替えを全部隠す (カモフラージャーの灰色の間)
    internal static bool HideAll;

    private static (Item Hat, Item Hat2, Item Visor, int Front, Item Back, Item Body, Item Full) Resolve(CosmeticsLayer layer, HatParent hp)
    {
        if (layer.Pointer == PlainPreview) return default;
        // 着せ替え画面の右の見本
        var menu = PlayerCustomizationMenu.Instance;
        if (menu && menu.PreviewArea && menu.PreviewArea.cosmetics == layer)
        {
            var m = Mine;
            return (PreviewVanillaHat ? null : m.Hat, PreviewVanillaHat ? null : m.Hat2, PreviewVanillaVisor ? null : m.Visor, m.Front, m.Back, m.Body, m.Full);
        }
        string hatId = hp.Hat != null ? hp.Hat.ProdId : CosmeticsLayer.EMPTY_HAT_ID;
        int color = layer.ColorId;
        // 全員を灰色にする迷彩の間は誰の物も出さない (灰色が元の色の人の物が全員に出てしまうので)
        if (HideAll && PlayerControl.AllPlayerControls != null && PlayerControl.AllPlayerControls.Count > 0) return default;

        // 部屋の中: 見た目の色の持ち主 (色は部屋の中で 1 人 1 つ。化けた人には化けた先の人の物が出る)。
        // 帽子が持ち主の本編の帽子と違う時 (迷彩などで帽子が外された時) は出さない
        if (PlayerControl.AllPlayerControls != null && PlayerControl.AllPlayerControls.Count > 0)
        {
            foreach (var pc in PlayerControl.AllPlayerControls)
            {
                if (!pc || pc.Data == null) continue;
                var o = pc.Data.DefaultOutfit;
                if (o == null || o.ColorId != color) continue;
                if (!SameHat(o.HatId, hatId)) return default;
                return ItemsOf(pc);
            }
            return default;
        }
        // メインメニュー (自分しかいない)
        var cust = AmongUs.Data.DataManager.Player?.Customization;
        if (cust != null && cust.Color == color && SameHat(cust.Hat, hatId)) return Mine;
        return default;
    }

    private static bool SameHat(string a, string b)
    {
        bool ea = string.IsNullOrEmpty(a) || a == CosmeticsLayer.EMPTY_HAT_ID;
        bool eb = string.IsNullOrEmpty(b) || b == CosmeticsLayer.EMPTY_HAT_ID;
        return ea && eb || a == b;
    }

    // ── 描く ─────────────────────────────────────────────

    private sealed class State
    {
        public bool HatOn, VisorOn, Climb, Visible = true, BodyHidden, Drew, BackOn, BodyOn;
        public SpriteRenderer Visor, VisorOver, Hat2;
    }

    private static readonly Dictionary<IntPtr, State> States = new();

    private static State St(HatParent hp)
    {
        if (!States.TryGetValue(hp.Pointer, out var s)) States[hp.Pointer] = s = new State();
        return s;
    }

    internal static void OnClimb(HatParent hp, bool climb)
    {
        if (hp) St(hp).Climb = climb;
    }

    internal static void OnVisible(HatParent hp, bool v)
    {
        if (hp) St(hp).Visible = v;
    }

    internal static void OnDestroy(HatParent hp)
    {
        if (!hp) return;
        States.Remove(hp.Pointer);
        LayerOf.Remove(hp.Pointer);
        MrpBackSkin.Forget(hp);
        MrpBodySkin.Forget(hp);
    }

    // 部屋を出た後で場面がまだ残っている間か、持ち主の人が Data を失った (抜ける途中) か。
    // この時に本編の帽子へ戻すと、帽子の読み込みが人や HUD の消えた後に終わって本編の中で NRE になる
    private static bool Leaving(CosmeticsLayer layer)
    {
        var client = AmongUsClient.Instance;
        if (client && client.GameState == InnerNet.InnerNetClient.GameStates.NotJoined
            && PlayerControl.AllPlayerControls != null && PlayerControl.AllPlayerControls.Count > 0) return true;
        var pc = layer.GetComponentInParent<PlayerControl>();
        return pc && pc.Data == null;
    }

    // 本編の帽子が毎フレームの片付けを終えた後
    internal static void Apply(HatParent hp)
    {
        // 部屋の誰も MRP の物を着けておらず、この帽子にも前に描いた物が残っていなければ何もしない
        // (全員の帽子で毎フレーム持ち主を探すと人数の 2 乗の interop になる)
        if (ByClient.Count == 0 && BackByClient.Count == 0 && BodyByClient.Count == 0 && FullByClient.Count == 0 && NoneOfMine() && (!States.TryGetValue(hp.Pointer, out var s0) || !s0.Drew)) return;
        var layer = Layer(hp);
        if (!layer) return;
        var st = St(hp);
        var (h1, h2, visor, front, back, bodyItem, full) = Resolve(layer, hp);
        // 重ねる動く絵の帽子 (頭巾など) は本編の帽子の絵の所に描かず、体の手前と奥に重ねる (MrpBodySkin)
        Item head = null;
        if (h1 is { Layered: true }) { head = h1; h1 = null; }
        if (h2 is { Layered: true }) { head ??= h2; h2 = null; }
        // 1 つ目に入っている物を本編の帽子の所へ、2 つ目をその手前へ (1 つ目が空なら 2 つ目を本編の所へ)
        var hat = h1 ?? h2;
        var top = h1 != null ? h2 : null;
        bool show = st.Visible && layer.Visible;

        var f = hp.FrontLayer;
        var img = layer.visor ? layer.visor.Image : null;
        // 前後は体と肌着の絵 (z が小さいほど手前) を基準に、その手前へ選んだ順で 1 段ずつ並べる。
        // 帽子の絵の z を基準にすると、本編の帽子は肌着と同じ z・体とは 0.000001 しか離れていないので、
        // 奥へずらした物が体の後ろへ回って見えなくなる
        float bodyZ = BodyFront(layer, f);
        // 本編の帽子の所に描く枠 (1 つ目が空なら 2 つ目) は本編の帽子の絵そのもの
        int baseSlot = h1 != null ? 0 : 1;
        float Z(int slot) => bodyZ - (Rank(slot, front) + 1) * StepZ;
        // バイザーが口のある全身の物より奥なら、口を透かしてその奥 (口の中) にバイザーを入れる
        var suit = hat is { Mouth: not null } ? hat : top is { Mouth: not null } ? top : null;
        int suitSlot = suit == hat ? baseSlot : 1;
        bool inMouth = visor != null && suit != null && !st.Climb && Rank(2, front) < Rank(suitSlot, front);
        bool own = hat != null || visor != null;
        if (own && f) PlaceZ(f, Z(baseSlot));

        if (hat != null && f)
        {
            var sp = HatSprite(hat, st.Climb, layer.FlipX, BodyPose(layer), inMouth && suit == hat);
            if (f.sprite != sp) f.sprite = sp;
            f.enabled = show && sp;
            f.flipX = !st.Climb && layer.FlipX;
            SetMaterial(f, hat.Adaptive, layer.ColorId, CardLayer(layer));
            if (hp.BackLayer) hp.BackLayer.enabled = false;
            st.HatOn = true;
        }
        else if (head != null && f)
        {
            // 重ねる絵の帽子だけを着ている: 本編の帽子は隠す (脱いだら下で付け直す)
            f.enabled = false;
            if (hp.BackLayer) hp.BackLayer.enabled = false;
            st.HatOn = true;
        }
        else if (st.HatOn && !Leaving(layer))
        {
            st.HatOn = false;
            try { layer.SetHat(hp.Hat != null ? hp.Hat.ProdId : CosmeticsLayer.EMPTY_HAT_ID, layer.ColorId); }
            catch (Exception e) { Plugin.Logger.LogWarning($"cosmetic hat restore: {e.Message}"); }
        }

        // 全身の物を着ている間は中の体と肌着を描かない (本編が切り替える enabled には触らず、描くかだけ止める)
        bool hide = hat != null && f && f.enabled && (hat.FullBody || top != null && top.FullBody);
        if (hide || st.BodyHidden)
        {
            var body = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
            var skin = layer.skin ? layer.skin.layer : null;
#if ANDROID
            // Android 版の Unity には forceRenderingOff が無い。本編が enabled を戻しても毎回ここで書き直す
            if (body) body.enabled = !hide;
            if (skin) skin.enabled = !hide;
#else
            if (body) body.forceRenderingOff = hide;
            if (skin) skin.forceRenderingOff = hide;
#endif
            st.BodyHidden = hide;
        }

        // 2 つ目の帽子 (1 つ目の手前)
        if (top != null && f)
        {
            var r = Extra(ref st.Hat2, "MrpHat2", hp, f);
            var sp = HatSprite(top, st.Climb, layer.FlipX, BodyPose(layer), inMouth && suit == top);
            if (r.sprite != sp) r.sprite = sp;
            r.flipX = !st.Climb && layer.FlipX;
            Follow(r, f, Z(1));
            r.color = f.color;
            SetMaterial(r, top.Adaptive, layer.ColorId, CardLayer(layer));
            r.enabled = show && sp && f.enabled;
        }
        else if (st.Hat2) st.Hat2.enabled = false;

        // バイザー (帽子の後ろ・体の手前。被り物の帽子なら隠れる)
        if (visor != null && f)
        {
            var r = Extra(ref st.Visor, "MrpVisor", hp, f);
            var sp = Art(visor.Front);
            if (r.sprite != sp) r.sprite = sp;
            r.flipX = layer.FlipX;
            Follow(r, f, Z(2));
            if (inMouth) IntoMouth(r, f, visor, suit, layer.FlipX);
            if (img) img.enabled = false;
            var body = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
            float a = body ? body.color.a : 1f;
            r.color = new Color(1f, 1f, 1f, a);
            SetMaterial(r, visor.Adaptive, layer.ColorId, CardLayer(layer));
            r.enabled = show && sp && !st.Climb;
            var over = visor.Over != null ? Art(visor.Over) : null;
            if (over)
            {
                var o = Extra(ref st.VisorOver, "MrpVisorOver", hp, f);
                if (o.sprite != over) o.sprite = over;
                o.flipX = r.flipX;
                Follow(o, f, Z(2) - StepZ * 0.5f);
                if (inMouth) IntoMouth(o, f, visor, suit, layer.FlipX);
                o.color = r.color;
                SetMaterial(o, false, layer.ColorId, CardLayer(layer));
                o.enabled = r.enabled;
            }
            else if (st.VisorOver) st.VisorOver.enabled = false;
            st.VisorOn = true;
        }
        else if (st.VisorOn && !Leaving(layer))
        {
            st.VisorOn = false;
            if (st.Visor) st.Visor.enabled = false;
            if (st.VisorOver) st.VisorOver.enabled = false;
            var vl = layer.visor;
            try
            {
                string id = vl && vl.visorData != null ? vl.visorData.ProdId : CosmeticsLayer.EMPTY_VISOR_ID;
                layer.SetVisor(id, layer.ColorId);
                if (vl && vl.Image) vl.Image.enabled = true;
            }
            catch (Exception e) { Plugin.Logger.LogWarning($"cosmetic visor restore: {e.Message}"); }
        }
        // 背中の物 (体の後ろ)
        if (back != null || st.BackOn)
        {
            MrpBackSkin.Apply(hp, layer, back, show, f, bodyZ, full != null && full.Id == RaimentId, st.Climb);
            st.BackOn = back != null;
        }
        // 体に着る物 (全身の装甲・胴に重ねる絵・頭に重ねる絵)。被り物の帽子を着ている間は中の体を描かないので、これらも出さない
        if (full != null || bodyItem != null || head != null || st.BodyOn)
        {
            MrpBodySkin.Apply(hp, layer, full, bodyItem, head, show && !hide, f, bodyZ, st.Climb);
            st.BodyOn = full != null || bodyItem != null || head != null;
        }
        st.Drew = st.HatOn || st.VisorOn || st.BodyHidden || st.Hat2 && st.Hat2.enabled || st.BackOn || st.BodyOn;
    }

    private static bool NoneOfMine() =>
        string.IsNullOrEmpty(_hat?.Value) && string.IsNullOrEmpty(_hat2?.Value) && string.IsNullOrEmpty(_visor?.Value) && string.IsNullOrEmpty(_back?.Value) && string.IsNullOrEmpty(_body?.Value) && string.IsNullOrEmpty(_full?.Value);

    private static Sprite HatSprite(Item hat, bool climb, bool left, int pose, bool hole)
    {
        if (climb) return ClimbSprite(hat, left, pose);
        string name = pose >= 0 && pose < ClimbPose0 && hat.Walk != null ? WalkName(hat, pose) : hat.Front;
        return (hole ? Art(HoleName(name)) : null) ?? Art(name) ?? Art(hat.Front);
    }

    private static readonly Dictionary<string, string> HoleNames = new();

    // 口を透かした絵の名前 (毎フレーム文字列を作らない)
    private static string HoleName(string name)
    {
        if (!HoleNames.TryGetValue(name, out var h)) HoleNames[name] = h = name + "_m";
        return h;
    }

    // バイザーを全身の物の口の中へ: 縮めて、バイザーの絵の真ん中を口の真ん中へ合わせる
    private static void IntoMouth(SpriteRenderer r, SpriteRenderer f, Item visor, Item suit, bool flip)
    {
        var vc = Center(visor.Front);
        if (vc == null) return;
        float s = suit.MouthScale;
        // 絵の中の位置 (左下が原点の px) を、絵の基準点 (Pivot) からの差にする
        var piv = new Vector2(Pivot.x * ArtW, Pivot.y * ArtH);
        var m = new Vector2(suit.Mouth.Value.x, ArtH - suit.Mouth.Value.y) - piv;
        var v = vc.Value - piv;
        var off = (m - v * s) / Ppu;
        if (flip) off.x = -off.x;
        var ft = f.transform;
        var p = ft.position + ft.TransformVector(new Vector3(off.x, off.y, 0f));
        r.transform.position = new Vector3(p.x, p.y, r.transform.position.z);
        r.transform.localScale = ft.localScale * s;
    }

    private const float ArtW = 300f, ArtH = 375f;
    private static readonly Dictionary<string, Vector2?> Centers = new();

    // 絵の透明でない所の真ん中 (左下が原点の px)
    private static Vector2? Center(string name)
    {
        if (Centers.TryGetValue(name, out var c)) return c;
        var b = Bounds(name);
        c = b == null ? null : new Vector2((b.Value.x + b.Value.z + 1) * 0.5f, (b.Value.y + b.Value.w + 1) * 0.5f);
        Centers[name] = c;
        return c;
    }

    private static Sprite ClimbSprite(Item hat, bool left, int pose)
    {
        string name = left && hat.ClimbLeft != null ? hat.ClimbLeft : hat.Climb;
        if (hat.ClimbSteps && pose >= ClimbPose0)
            return Art(StepName(name, pose - ClimbPose0)) ?? Art(name);
        return Art(name);
    }

    private static readonly Dictionary<string, string[]> StepNames = new();

    private static string StepName(string name, int i)
    {
        if (!StepNames.TryGetValue(name, out var names))
        {
            names = new string[ClimbFrames];
            for (int k = 0; k < ClimbFrames; k++) names[k] = name + k;
            StepNames[name] = names;
        }
        return names[i];
    }

    private const int ClimbFrames = 4;      // 着せ替えの梯子の足の絵の数 (1 周分)
    private const int BodyClimbFrames = 12; // 本編の体の梯子の絵 (Climbup0001〜 / Climbdown0001〜) の 1 周
    private const int ClimbPose0 = 100;     // 梯子の足の絵の何枚目かを姿勢の値ではこれに足して表す
    private const int PoseStand = -1;

    private static readonly Dictionary<string, string[]> WalkNames = new();

    // 歩きの絵の名前 (毎フレーム文字列を作らない)
    private static string WalkName(Item hat, int i)
    {
        if (!WalkNames.TryGetValue(hat.Id, out var names))
        {
            names = new string[WalkFrames];
            for (int k = 0; k < WalkFrames; k++) names[k] = hat.Walk + k;
            WalkNames[hat.Id] = names;
        }
        return names[i];
    }

    private const int WalkFrames = 6;   // 着せ替えの歩きの絵の数 (1 歩き分)
    private const int BodyWalkFrames = 12; // 本編の体の歩きの絵 (Walk0001〜Walk0012) の数

    // 体の今の姿勢: 歩きの絵の何枚目か (0〜)・梯子の足の絵 (ClimbPose0 + 何枚目)・立っている (PoseStand)。
    // 本編の体の歩きの 1 周を着せ替えの歩きの 1 周に合わせる
    private static int BodyPose(CosmeticsLayer layer)
    {
        var body = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
        var sp = body ? body.sprite : null;
        if (!sp) return PoseStand;
        string n = sp.name;
        if (n.StartsWith("Walk", StringComparison.Ordinal))
        {
            int k = Number(n, 4);
            return k > 0 ? (k - 1) % BodyWalkFrames * WalkFrames / BodyWalkFrames : PoseStand;
        }
        if (n.StartsWith("Climbup", StringComparison.Ordinal) || n.StartsWith("Climbdown", StringComparison.Ordinal))
        {
            int k = Number(n, n[5] == 'u' ? 7 : 9);
            return k > 0 ? ClimbPose0 + (k - 1) % BodyClimbFrames * ClimbFrames / BodyClimbFrames : PoseStand;
        }
        return PoseStand;
    }

    private static int Number(string n, int from)
    {
        int k = 0;
        for (int i = from; i < n.Length; i++)
        {
            char c = n[i];
            if (c < '0' || c > '9') break;
            k = k * 10 + (c - '0');
        }
        return k;
    }

    private static SpriteRenderer Extra(ref SpriteRenderer r, string name, HatParent hp, SpriteRenderer f)
    {
        if (r) return r;
        var go = new GameObject(name) { layer = f.gameObject.layer };
        go.transform.SetParent(hp.transform, false);
        r = go.AddComponent<SpriteRenderer>();
        return r;
    }

    // 着せ替えの 1 段の前後の幅。体と肌着の間 (約 0.000001) と同じくらいにして、
    // 近くに立つ他の人の体より手前へ出ないようにする
    private const float StepZ = 0.000001f;

    // 体と肌着のうち一番手前の z (着せ替えはこれより手前に並べる)
    private static float BodyFront(CosmeticsLayer layer, SpriteRenderer f)
    {
        float z = float.MaxValue;
        var body = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
        if (body) z = Mathf.Min(z, body.transform.position.z);
        var skin = layer.skin ? layer.skin.layer : null;
        if (skin) z = Mathf.Min(z, skin.transform.position.z);
        if (z == float.MaxValue) z = f ? f.transform.position.z + StepZ : 0f;
        return z;
    }

    private static void PlaceZ(SpriteRenderer r, float z)
    {
        var p = r.transform.position;
        if (p.z != z) r.transform.position = new Vector3(p.x, p.y, z);
    }

    // 本編の帽子の絵と同じ所・同じ描く順に置き、前後だけ z に変える
    private static void Follow(SpriteRenderer r, SpriteRenderer f, float z)
    {
        var ft = f.transform;
        var p = ft.position;
        r.transform.position = new Vector3(p.x, p.y, z);
        r.transform.localScale = ft.localScale;
        r.sortingLayerID = f.sortingLayerID;
        r.sortingOrder = f.sortingOrder;
        r.maskInteraction = f.maskInteraction;
    }

    // 会議の札の人形か (体が札ごとの番号 _MaskLayer で切り抜かれている)。札の番号、札でなければ -1
    private static float CardLayer(CosmeticsLayer layer)
    {
        var body = layer.currentBodySprite != null ? layer.currentBodySprite.BodySprite : null;
        return MrpBodySkin.CardLayer(body);
    }

    // 札ごとの番号を入れた切り抜きの材質 (本編の共有の材質は番号が札と合わず、札の外や隣の札へはみ出す)
    private static readonly Dictionary<(bool, int), Material> CardMats = new();
    private static readonly HashSet<IntPtr> CardMatPtrs = new();

    private static Material CardMaterial(Material baseMat, bool adaptive, float cardLayer)
    {
        if (!baseMat || !baseMat.HasProperty("_MaskLayer")) return baseMat;
        int n = (int)Math.Round(cardLayer);
        if (CardMats.TryGetValue((adaptive, n), out var m) && m) return m;
        m = new Material(baseMat) { name = (adaptive ? "MrpCardPlayer" : "MrpCard") + n, hideFlags = HideFlags.DontUnloadUnusedAsset };
        m.SetFloat("_MaskLayer", n);
        CardMats[(adaptive, n)] = m;
        CardMatPtrs.Add(m.Pointer);
        return m;
    }

    private static void SetMaterial(SpriteRenderer r, bool adaptive, int color, float cardLayer)
    {
        var hm = HatManager.Instance;
        if (!hm) return;
        var cur = r.sharedMaterial;
        Material want;
        if (cardLayer >= 0f) want = CardMaterial(adaptive ? hm.MaskedPlayerMaterial : hm.MaskedMaterial, adaptive, cardLayer);
        else
        {
            bool masked = cur && (cur == hm.MaskedMaterial || cur == hm.MaskedPlayerMaterial || CardMatPtrs.Contains(cur.Pointer));
            want = adaptive ? (masked ? hm.MaskedPlayerMaterial : hm.PlayerMaterial) : (masked ? hm.MaskedMaterial : hm.DefaultShader);
        }
        if (!want) return;
        // 体の色に塗ると、付けた材質は複製に替わる。毎フレーム呼ばれるので、前に塗った複製のままなら付け直さない
        // (付け直すと、そのたびに複製が 1 つ増えて残り続ける)
        bool painted = cur && Painted.TryGetValue(r.Pointer, out var p) && p.want == want.Pointer && p.copy == cur.Pointer;
        if (!painted && cur != want) r.sharedMaterial = want;
        if (!adaptive) return;
        PlayerMaterial.SetColors(color, r);
        if (painted) return;
        var copy = r.sharedMaterial;
        if (!copy) return;
        if (Painted.Count > 512) Painted.Clear(); // 消えた描画物の分が溜まったら忘れる (次に 1 回だけ塗り直す)
        Painted[r.Pointer] = (want.Pointer, copy.Pointer);
    }

    // 描画物 → 塗る前に付けた材質と、塗って替わった複製
    private static readonly Dictionary<IntPtr, (IntPtr want, IntPtr copy)> Painted = new();

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder($"cosmetics hat={MyHat?.Id ?? "-"} hat2={MyHat2?.Id ?? "-"} visor={MyVisor?.Id ?? "-"} back={MyBack?.Id ?? "-"}({Find(_back?.Value)?.Id ?? "-"}) backs={BackByClient.Count} backdrawn={MrpBackSkin.Drawn} body={MyBody?.Id ?? "-"}({Find(_body?.Value)?.Id ?? "-"}) bodies={BodyByClient.Count} full={MyFull?.Id ?? "-"}({Find(_full?.Value)?.Id ?? "-"}) fulls={FullByClient.Count} pendingshare={PendingShare.Count} {MrpBodySkin.Describe()} order={string.Join("", MyOrder)} remote={ByClient.Count} drawn=");
        int on = 0;
        foreach (var s in States.Values) if (s.HatOn || s.VisorOn) on++;
        return sb.Append(on).ToString();
    }

    // 確認用: cosmetic [hat|hat2|visor|back|body|full] <id|none>
    internal static string Simulate(string args)
    {
        var a = (args ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (a.Length == 2 && (a[0] == "back" || a[0] == "body" || a[0] == "full"))
        {
            int slot = a[0] == "back" ? 3 : a[0] == "body" ? 4 : 5;
            var item = a[1] == "none" ? null : Find(a[1]);
            if (a[1] != "none" && (item == null || item.Kind != KindOfSlot(slot))) return "ERR cosmetic unknown " + a[1];
            if (item != null && !CanWear(item)) return "ERR cosmetic not an owner of " + a[1];
            EquipSlot(slot, item);
        }
        else if (a.Length == 2 && a[0] == "outline")
        {
            // 確認用: 自分にキルの的の縁取りを点ける / 消す (着せ替えを着ていても縁取りが見えるかを見る)
            var me = PlayerControl.LocalPlayer;
            if (!me || !me.cosmetics) return "ERR cosmetic no player";
            bool on = a[1] == "1";
            me.cosmetics.SetOutline(on, new Il2CppSystem.Nullable<Color>(on ? Palette.ImpostorRed : new Color(0f, 0f, 0f, 0f)));
            return "OK cosmetic outline " + (on ? "on" : "off");
        }
        else if (a.Length >= 2 && a[0] == "bodytune") return "OK " + MrpBodySkin.Tune(a);
        else if (a.Length >= 1 && a[0] == "auratune") return "OK " + MrpBodySkin.AuraTune(a);
        else if (a.Length >= 1 && a[0] == "armortune") return "OK " + MrpBodySkin.ArmorTune(a);
        else if (a.Length == 4 && a[0] == "backtune" && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float tr)
            && float.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float tx)
            && float.TryParse(a[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ty))
            MrpBackSkin.Tune(tr, tx, ty);
        else if (a.Length == 2 && (a[0] == "hat" || a[0] == "hat2" || a[0] == "visor"))
        {
            int slot = a[0] == "hat" ? 0 : a[0] == "hat2" ? 1 : 2;
            var item = a[1] == "none" ? null : Find(a[1]);
            if (a[1] != "none" && (item == null || item.Kind != (slot == 2 ? Kind.Visor : Kind.Hat))) return "ERR cosmetic unknown " + a[1];
            if (item != null && !CanWear(item)) return "ERR cosmetic not an owner of " + a[1];
            EquipSlot(slot, item);
        }
        else if (a.Length == 2 && a[0] == "order" && _order != null)
        {
            _order.Value = a[1];
            Version++;
        }
        else if (a.Length == 2 && a[0] == "swap" && int.TryParse(a[1], out int sw)) Swap(sw);
        else if (a.Length == 1 && a[0] == "z")
        {
            // 自分の体の絵の前後 (z が小さいほど手前) を並べて出す (切り分け用)
            var me = PlayerControl.LocalPlayer;
            if (!me) return "ERR no player";
            var list = new List<(float, string)>();
            foreach (var r in me.GetComponentsInChildren<SpriteRenderer>(true))
                if (r.enabled && r.gameObject.activeInHierarchy && r.sprite)
                    list.Add((r.transform.position.z, $"{r.transform.position.z:0.000000} so={r.sortingOrder} {r.name}:{r.sprite.name}"));
            list.Sort((x, y) => x.Item1.CompareTo(y.Item1));
            return "OK z\n" + string.Join("\n", list.ConvertAll(x => x.Item2));
        }
        else if (a.Length > 0) return "ERR cosmetic [hat|hat2|visor|back|body] <id|none> | order <奥→手前の 3 桁> | backtune <半径> <背中へ> <上へ>";
        return "OK " + Describe();
    }
}

[HarmonyPatch]
internal static class MrpCosmeticsPatches
{
    [HarmonyPatch(typeof(HatParent), nameof(HatParent.LateUpdate)), HarmonyPostfix]
    public static void Late(HatParent __instance)
    {
        try { MrpCosmetics.Apply(__instance); }
        catch (Exception e) { Plugin.Logger.LogError($"cosmetics: {e.Message}"); }
    }

    [HarmonyPatch(typeof(HatParent), nameof(HatParent.SetClimbAnim)), HarmonyPostfix]
    public static void Climb(HatParent __instance) => MrpCosmetics.OnClimb(__instance, true);

    [HarmonyPatch(typeof(HatParent), nameof(HatParent.SetIdleAnim)), HarmonyPostfix]
    public static void Idle(HatParent __instance) => MrpCosmetics.OnClimb(__instance, false);

    [HarmonyPatch(typeof(HatParent), nameof(HatParent.SetFloorAnim)), HarmonyPostfix]
    public static void Floor(HatParent __instance) => MrpCosmetics.OnClimb(__instance, false);

    [HarmonyPatch(typeof(HatParent), nameof(HatParent.Visible), MethodType.Setter), HarmonyPostfix]
    public static void Visible(HatParent __instance, bool value) => MrpCosmetics.OnVisible(__instance, value);

    [HarmonyPatch(typeof(HatParent), nameof(HatParent.OnDestroy)), HarmonyPrefix]
    public static void Destroyed(HatParent __instance) => MrpCosmetics.OnDestroy(__instance);

    // 本編の帽子・バイザーを付けたら、同じ所の MRP の物は外す (付けたのに見た目が変わらないと困るので)
    [HarmonyPatch(typeof(HatsTab), nameof(HatsTab.ClickEquip)), HarmonyPostfix]
    public static void HatEquip() => MrpCosmetics.Equip(MrpCosmetics.Kind.Hat, null);

    [HarmonyPatch(typeof(VisorsTab), nameof(VisorsTab.ClickEquip)), HarmonyPostfix]
    public static void VisorEquip() => MrpCosmetics.Equip(MrpCosmetics.Kind.Visor, null);

    // 本編の帽子・バイザーのタブを開いている間は、見本に本編の物を見せる
    [HarmonyPatch(typeof(HatsTab), nameof(HatsTab.OnEnable)), HarmonyPostfix]
    public static void HatTabOn() { MrpCosmetics.PreviewVanillaHat = true; MrpCosmetics.PreviewVanillaVisor = false; }

    [HarmonyPatch(typeof(VisorsTab), nameof(VisorsTab.OnEnable)), HarmonyPostfix]
    public static void VisorTabOn() { MrpCosmetics.PreviewVanillaVisor = true; MrpCosmetics.PreviewVanillaHat = false; }

    [HarmonyPatch(typeof(PlayerCustomizationMenu), nameof(PlayerCustomizationMenu.OpenTab)), HarmonyPostfix]
    public static void TabOpened(PlayerCustomizationMenu __instance)
    {
        // 帽子・バイザー以外のタブへ移ったら見本を MRP の物に戻す (OnEnable は帽子・バイザーのタブの時だけ上で立てる)
        bool hats = false, visors = false;
        foreach (var t in __instance.Tabs)
        {
            if (!t.Tab || !t.Tab.gameObject.activeSelf) continue;
            if (t.Tab.TryCast<HatsTab>()) hats = true;
            if (t.Tab.TryCast<VisorsTab>()) visors = true;
        }
        MrpCosmetics.PreviewVanillaHat = hats;
        MrpCosmetics.PreviewVanillaVisor = visors;
    }

    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.Start)), HarmonyPostfix]
    public static void Spawned() => MrpCosmetics.ScheduleSend();

    [HarmonyPatch(typeof(AmongUsClient), "OnGameJoined"), HarmonyPrefix]
    public static void Joined()
    {
        try { MrpCosmetics.OnJoined(); }
        catch (Exception e) { Plugin.Logger.LogError($"cosmetics: {e.Message}"); }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.ExitGame)), HarmonyPrefix]
    public static void Exit() => MrpCosmetics.OnExit();

    [HarmonyPatch(typeof(AmongUsClient), "OnDisconnected"), HarmonyPrefix] // 回線が切れた時は ExitGame を通らない
    public static void Lost() => MrpCosmetics.OnExit();

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft)), HarmonyPrefix]
    public static void Left([HarmonyArgument(0)] ClientData data) => MrpCosmetics.OnLeft(data);
}
