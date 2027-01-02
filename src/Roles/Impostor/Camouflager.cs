// Ported from https://github.com/ykundesu/SuperNewRoles SuperNewRoles/Roles/Impostor/Camouflager.cs (GPL-3.0)
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles.Impostor;

// カモフラージャー (インポスター): 「カモフラージュ」でしばらく全員の見た目を自分と同じにする
public sealed class Camouflager : RoleBase
{
    public override Team BaseTeam => Team.Impostor;
    public override string Color => "#FF1919";
    public override Text Name => new("Camouflager.Name");
    public override string Reading => "かもふらーじゃー";
    public override Text Blurb => new("Camouflager.Blurb");
    public override string Origin => "TOR";
    public override HelpSection[] HelpSections => new HelpSection[] { new("Camouflager.Camo", "snr_camo") };
    public static readonly FloatOpt CamoCooldown = new("Camouflager.Cooldown", 30f, 2.5f, 180f, 2.5f, "s");
    public static readonly FloatOpt CamoDuration = new("Camouflager.Duration", 15f, 2.5f, 60f, 2.5f, "s");
    // 見た目の揃え方: 全員を自分の姿に / 全員をばらばらに他の人の姿に / 全員を灰色に (帽子・バイザー・スキン・ペット・名前を消す) /
    // 全員を選んだ色に / 人ごとに他の人の色にばらばらに (原作の Select・Random。どちらも灰色と同じく何も着けず名前も消す)。既定は原作の灰色
    public static readonly ChoiceOpt Look = new("Camouflager.Look", 2,
        new Text("Camouflager.Look.Self"), new Text("Camouflager.Look.Random"), new Text("Camouflager.Look.Gray"),
        new Text("Camouflager.Look.Color"), new Text("Camouflager.Look.RandomColor"));
    // 選ぶ色 (原作は 18 色・番号は本編の色の番号)
    public static readonly ChoiceOpt PickColor = new("Camouflager.Color", 0, ColorChoices()) { When = () => Look.Value == LookColor };

    private const byte LookSelf = 0, LookRandom = 1, LookGray = 2, LookColor = 3, LookRandomColor = 4;

    private static Text[] ColorChoices()
    {
        var a = new Text[18];
        for (int i = 0; i < a.Length; i++)
        {
            int id = i;
            a[i] = Text.Live(() =>
            {
                var names = Palette.ColorNames;
                return names != null && id < names.Length ? TranslationController.Instance.GetString(names[id]) : id.ToString();
            });
        }
        return a;
    }
    internal static bool IsCamouflaging => _active != 255;
    private static byte _active = 255; // 今カモフラージュしている人
    private static byte _mode;
    private static object _resetMatch;

    // 掛けるたびに変わる番号 (0 = 掛かっていない)
    internal static int Serial => _active != 255 ? _serial : 0;
    private static int _serial;

    // 掛ける・解くの変身の最中か。時戻しは効果を打ち切って姿を戻すので、この変身は取り消しに記録しない
    // (記録すると、解けた後から最中へ戻した時に、解く人のいないまま全員がまた化ける)
    internal static bool Shifting { get; private set; }

    // その人の今の姿をカモフラージュが決めているか (自分の姿に揃える時は、掛けた人と、最中に本編の変身で替わった人は外れる)
    internal static bool Covers(PlayerControl p) =>
        _active != 255 && (_mode != LookSelf || p.PlayerId != _active && p.shapeshiftTargetPlayerId == _active);

    public override void OnAssigned()
    {
        AddAbility(new Ability(new Text("Camouflager.Camo"), "snr_camo")
        {
            Cooldown = () => CamoCooldown,
            Duration = () => CamoDuration,
            OnUse = () => { var plan = Plan(Player); CamoCall.Send(plan); Apply(PlayerId, plan); return true; },
            OnEnd = () => { CamoCall.Send(Off); Apply(PlayerId, Off); },
        });
        Lifespan.OnRelease(() => { if (Running.Has(PlayerId)) Apply(PlayerId, Off); });
    }

    // 掛けたまま部屋を抜けた: 解く電文を送る人がいないので、各自の端末で戻す
    public override void OnFixedUpdate()
    {
        if (_active != 255 && Running.Has(PlayerId) && (!Player || Player.Data == null || Player.Data.Disconnected)) Apply(PlayerId, Off);
    }

    // 掛ける側が決める: [通し番号 (SharedSlot・0 = 解く), 揃え方, (人の番号, 見せる人の番号)...]。ばらばらの割り当ては全員の画面で同じになるよう送る
    private static byte[] Plan(PlayerControl camo)
    {
        byte mode = (byte)Look.Value;
        var data = new System.Collections.Generic.List<byte> { (byte)Running.Next, mode };
        if (mode == LookRandom)
        {
            var who = new System.Collections.Generic.List<byte>();
            foreach (var p in PlayerControl.AllPlayerControls)
                if (PortKit.Counted(p)) who.Add(p.PlayerId); // 囚われの人も入れる (掛けている間に戻って来ても同じ見た目)
            // 自分以外の姿になるよう、並べ替えて 1 つずらす (2 人以上なら誰も自分の姿のままにならない)
            for (int i = who.Count - 1; i > 0; i--) { int j = Random.Range(0, i + 1); (who[i], who[j]) = (who[j], who[i]); }
            for (int i = 0; i < who.Count; i++)
            {
                data.Add(who[i]);
                data.Add(who[(i + 1) % who.Count]);
            }
        }
        else if (mode == LookColor || mode == LookRandomColor)
        {
            // [人の番号, 色の番号] の組。選ぶ色はみんな同じ色、ばらばらは原作どおり自分の色以外の誰かの色を人ごとに
            var all = new System.Collections.Generic.List<(byte id, byte color)>();
            foreach (var p in PlayerControl.AllPlayerControls)
                if (PortKit.Counted(p)) all.Add((p.PlayerId, (byte)p.Data.DefaultOutfit.ColorId));
            foreach (var (id, own) in all)
            {
                byte c = (byte)PickColor.Value;
                if (mode == LookRandomColor)
                {
                    var others = new System.Collections.Generic.List<byte>();
                    foreach (var o in all) if (o.color != own) others.Add(o.color);
                    c = others.Count > 0 ? others[Random.Range(0, others.Count)] : (byte)GrayColor();
                }
                data.Add(id);
                data.Add(c);
            }
        }
        return data.ToArray();
    }

    private static readonly RemoteCall<byte[]> CamoCall = new("Camouflager.Camo", Route.Anyone,
        (w, a) => { w.WritePacked(a.Length); foreach (var b in a) w.Write(b); }, // 1 人 2 バイトなので、127 人から 1 バイトの長さに入らない
        r => { int n = System.Math.Clamp(r.ReadPackedInt32(), 0, r.BytesRemaining); var a = new byte[n]; for (int i = 0; i < n; i++) a[i] = r.ReadByte(); return a; },
        (sender, a) => { if (RoleState.Of(sender) is Camouflager && a.Length >= 2) Apply(sender.PlayerId, a); });

    private static readonly byte[] Off = { 0, 0 }; // 解く電文

    // 掛けている最中の人と、その人の割り当て。2 人が重ねた時、片方が解けてももう片方は続く
    private static readonly SharedSlot<byte[]> Running = new();

    private static bool Here(byte id) => PortKit.ById(id) is { } p && p && p.Data != null && !p.Data.Disconnected;

    // 全員の端末で: 生きている全員の見た目を揃える / 戻す。who = 掛けた人・解いた人
    private static void Apply(byte who, byte[] plan)
    {
        if (plan.Length < 2) return;
        bool on = plan[0] != 0;
        if (on)
        {
            if (!Here(who)) return;
            Running.Put(who, plan[0], plan);
        }
        else Running.Drop(who);
        byte changed = who;
        on = Running.Top(Here, out who, out plan);
        if (on ? who == _active && who != changed : _active == 255) return; // 見えている姿は変わらない
        if (!on) (who, plan) = (_active, Off);
        var camo = PortKit.ById(who); // 戻す時は、掛けた人がもういないこともある
        byte mode = plan[1];
        bool fresh = on && _active == 255;
        byte camoId = who;
        byte prev = _active;
        _active = on ? who : (byte)255;
        if (on) { _mode = mode; _serial++; }
        if (fresh)
        {
            Before.Clear();
            // 掛けている間に試合が終わった時は、次の試合へ灰色の隠しと掛けた印を持ち越さない
            if (!ReferenceEquals(_resetMatch, RoleState.Match))
            {
                _resetMatch = RoleState.Match;
                RoleState.Match.OnRelease(() => { _active = 255; Before.Clear(); Running.Clear(); Menu.MrpCosmetics.HideAll = false; _resetMatch = null; });
            }
        }
        var map = new System.Collections.Generic.Dictionary<byte, byte>();
        for (int i = 2; i + 1 < plan.Length; i += 2) map[plan[i]] = plan[i + 1];
        Shifting = true;
        try
        {
            foreach (var p in PlayerControl.AllPlayerControls)
            {
                // 掛ける時は生きている人と囚われの人だけ、戻す時は途中で死んだ人も戻す。自分の姿に揃える時は自分はそのまま
                if (!p || p.Data == null || (on && p.Data.IsDead && !Captive.Is(p.PlayerId))) continue;
                if (_mode == LookSelf && p.PlayerId == camoId)
                {
                    // 別の人のカモフラージュに重ねて掛けた時: 掛けた本人は前の人の姿のままなので戻す
                    if (on && !fresh) Restore(p);
                    continue;
                }
                try
                {
                    if (on)
                    {
                        // 前の人のカモフラージュの最中に変身し直した人は、その変身先を控え直す
                        if (fresh || p.shapeshiftTargetPlayerId != prev) Before[p.PlayerId] = p.shapeshiftTargetPlayerId;
                        if (mode == LookSelf) p.Shapeshift(camo, true);
                        else if (mode == LookGray) p.RawSetOutfit(GrayOutfit(GrayColor()), PlayerOutfitType.Shapeshifted);
                        else if (mode == LookColor || mode == LookRandomColor)
                            p.RawSetOutfit(GrayOutfit(map.TryGetValue(p.PlayerId, out byte col) ? col : GrayColor()), PlayerOutfitType.Shapeshifted);
                        else if (map.TryGetValue(p.PlayerId, out byte src) && PortKit.ById(src) is { Data: not null } t)
                            p.RawSetOutfit(t.Data.DefaultOutfit, PlayerOutfitType.Shapeshifted);
                        continue;
                    }
                    // キノコの混乱の最中の人は、混乱が終わる時に本編が戻す
                    if (p.CurrentOutfitType == PlayerOutfitType.MushroomMixup) continue;
                    // 自分の姿に揃えた時: 最中に本編の変身が姿を替えた人はそのまま
                    if (_mode == LookSelf && p.shapeshiftTargetPlayerId != camoId) continue;
                    Restore(p);
                }
                catch (System.Exception e) { Plugin.Logger.LogWarning($"camouflage: {e.Message}"); }
            }
        }
        finally { Shifting = false; }
        if (!on) Before.Clear();
        Menu.MrpCosmetics.HideAll = on && (_mode == LookGray || _mode == LookColor || _mode == LookRandomColor);
    }

    // 元の姿へ。自分の姿に揃える時は本編の変身を使うので今の変身先が残っておらず、掛ける前の控えから戻す。
    // ほかの揃え方は姿だけを替えているので、今の変身先から決める (最中に変身した人・変身が解けた人も合う)
    private static void Restore(PlayerControl p)
    {
        if (_mode != LookSelf) { PortKit.ShowRealLook(p); return; }
        PlayerControl back = p;
        if (Before.TryGetValue(p.PlayerId, out int was) && was >= 0 && was != p.PlayerId)
        {
            var t = PortKit.ById((byte)was);
            if (t && t.Data != null) back = t;
        }
        p.Shapeshift(back, true);
    }

    // 灰色で何も着けていない・名前の無い姿
    private static NetworkedPlayerInfo.PlayerOutfit GrayOutfit(int color)
    {
        var o = new NetworkedPlayerInfo.PlayerOutfit
        {
            PlayerName = "",
            ColorId = color,
            HatId = CosmeticsLayer.EMPTY_HAT_ID,
            VisorId = CosmeticsLayer.EMPTY_VISOR_ID,
            SkinId = CosmeticsLayer.EMPTY_SKIN_ID,
            PetId = CosmeticsLayer.EMPTY_PET_ID,
            NamePlateId = "",
        };
        return o;
    }

    private static int GrayColor()
    {
        var names = Palette.ColorNames;
        if (names != null)
            for (int i = 0; i < names.Length; i++)
                if (names[i] == StringNames.ColorGray) return i;
        return 15;
    }

    // 掛ける前の本編の変身先 (人の番号 → 変身先の番号・-1 = 変身していない)
    private static readonly System.Collections.Generic.Dictionary<byte, int> Before = new();
}
