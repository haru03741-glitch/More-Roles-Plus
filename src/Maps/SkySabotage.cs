using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Rules;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号のサボタージュ。仕組みと通信は元の船の物をそのまま使い、直す所だけを船の中へ置き直す。
//   - 大釜の暴走 (元の船の原子炉) = 下の階の大釜と、上の階の湯気抜きを 2 人で同時に押さえる
//   - 停電 = 下の階の電気室か、上の階のおみやげ処の前の、どちらか 1 つ
//   - 通信 = 下の階の操舵室か、上の階の大広間の、どちらか 1 つ
// 直す所は、木戸がどう閉じてもいつも開いている所だけに置く。広い区画が開いている間は大釜の制限時間を延ばす
internal static class SkySabotage
{
    private const float Reach = 1.25f, BodyLift = 0.3636f, Match = 0.12f, Ppu = 100f, WideExtra = 15f;

    private sealed class Spot
    {
        internal readonly string Name, Art;    // Art = 自前の絵 (無ければ間取りの家具をそのまま使う)
        internal readonly TaskTypes Type;
        internal readonly int Id;              // その種類の何番目の台か
        internal readonly float X, Foot, HalfW, Depth; // 足元の手前の線と、人が通れない所の大きさ
        internal SpriteRenderer Image;
        internal Console Con;
        internal Spot(string name, TaskTypes type, int id, float x, float foot, string art = null, float halfW = 0f, float depth = 0f)
        { Name = name; Type = type; Id = id; X = x; Foot = foot; Art = art; HalfW = halfW; Depth = depth; }
    }

    private static readonly Spot[] Spots =
    {
        new("Kettle", TaskTypes.ResetReactor, 0, 1.3f, -5.8f),
        new("Steam", TaskTypes.ResetReactor, 1, -6.4f, 25.62f, "ath_nao_yuge", 0.42f, 0.3f),
        new("Panel", TaskTypes.FixLights, 0, -10.8f, -30.2f),
        new("Box", TaskTypes.FixLights, 1, 7.35f, 26.98f, "ath_nao_haiden", 0.34f, 0.2f),
        new("Radio", TaskTypes.FixComms, 0, 3.95f, -30.75f, "ath_nao_musen", 0.5f, 0.26f),
        new("Phone", TaskTypes.FixComms, 1, -20.1f, 41.4f, "ath_nao_denwa", 0.34f, 0.24f),
    };

    private static readonly List<Sprite> Art = new();
    private static ShipStatus _ship;
    private static Il2CppReferenceArray<Console> _was;
    private static ReactorSystemType _core;
    private static Sprite _echo;
    private static float _coreWas;
    private static int _made;

    internal static bool On => _made > 0 && Athanasios.On;

    // この船で起こせるサボタージュか
    internal static bool Has(SystemTypes t) => t switch
    {
        SystemTypes.Reactor => Stands(TaskTypes.ResetReactor) == 2, // 2 か所そろわないと止められない
        SystemTypes.Electrical => Stands(TaskTypes.FixLights) > 0,
        SystemTypes.Comms => Stands(TaskTypes.FixComms) > 0,
        _ => false,
    };

    private static int Stands(TaskTypes t)
    {
        int n = 0;
        foreach (var s in Spots) if (s.Type == t && s.Con) n++;
        return n;
    }

    // 間取りの家具を 1 つ置くたびに呼ばれる
    internal static void Seen(SpriteRenderer sr, float x, float foot)
    {
        foreach (var s in Spots)
            if (s.Art == null && FxMath.Abs(s.X - x) < Match && FxMath.Abs(s.Foot - foot) < Match) s.Image = sr;
    }

    // 作業台の一覧のうち、直す台を船の中の物に入れ替える (矢印と地図の印は、この一覧から本編が作る)
    internal static void Begin(GameObject root, ShipStatus ship)
    {
        _ship = ship;
        _was = ship.AllConsoles;
        if (_was == null) return;
        var all = new List<Console>();
        var like = new Dictionary<TaskTypes, Console>();
        Material glow = null; // そばへ寄ると縁が光る材質
        for (int i = 0; i < _was.Length; i++)
        {
            var c = _was[i];
            if (!c) continue;
            if (!glow && c.Image) glow = c.Image.sharedMaterial;
            if (c.TaskTypes != null && c.TaskTypes.Length > 0 && Ours(c.TaskTypes[0])) { if (!like.ContainsKey(c.TaskTypes[0])) like.Add(c.TaskTypes[0], c); }
            else all.Add(c);
        }
        foreach (var s in Spots)
        {
            if (!like.TryGetValue(s.Type, out var was)) { Plugin.Logger.LogWarning($"[SkySabotage] no console for {s.Type}"); continue; }
            if (s.Art != null) Build(root, s);
            if (!s.Image) { Plugin.Logger.LogWarning($"[SkySabotage] no art for {s.Name} (furniture moved?)"); continue; }
            if (glow) s.Image.sharedMaterial = glow;
            all.Add(Copy(root, s, was));
            _made++;
        }
        var list = new Il2CppReferenceArray<Console>((long)all.Count);
        for (int i = 0; i < all.Count; i++) list[i] = all[i];
        ship.AllConsoles = list;
        _core = ship.Systems.ContainsKey(SystemTypes.Reactor) ? ship.Systems[SystemTypes.Reactor].TryCast<ReactorSystemType>() : null;
        if (_core != null) _coreWas = _core.ReactorDuration;
        Settle();
    }

    private static bool Ours(TaskTypes t) => t is TaskTypes.ResetReactor or TaskTypes.FixLights or TaskTypes.FixComms;

    private static Console Copy(GameObject root, Spot s, Console was)
    {
        var go = new GameObject("SkyFix" + s.Name) { layer = was.gameObject.layer };
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3(s.X, s.Foot - 0.06f, (s.Foot + BodyLift) / 1000f); // 足元の線のすぐ手前 (線の中だと、間に壁がある扱いになって使えない)
        var hit = go.AddComponent<CircleCollider2D>();
        hit.isTrigger = true;
        hit.radius = 0.5f;
        var con = go.AddComponent<Console>();
        con.Image = s.Image;
        con.usableDistance = Reach;
        con.ConsoleId = s.Id;
        con.checkWalls = true;
        con.GhostsIgnored = was.GhostsIgnored;
        con.AllowImpostor = was.AllowImpostor;
        con.Room = was.Room;
        con.TaskTypes = was.TaskTypes;
        con.ValidTasks = was.ValidTasks;
        s.Con = con;
        return con;
    }

    private static void Build(GameObject root, Spot s)
    {
        var sp = ButtonIcons.Decode("MapArt", s.Art, Ppu, FxMath.V2(0.5f, 0f));
        if (!sp) return;
        Art.Add(sp);
        var go = new GameObject("SkyFixArt" + s.Name) { layer = root.layer };
        go.transform.SetParent(SkyOutside.For(s.Foot > 0f ? "U" : "L").transform, false);
        go.transform.position = FxMath.V3(s.X, s.Foot - 0.06f, (s.Foot + BodyLift) / 1000f);
        s.Image = go.AddComponent<SpriteRenderer>();
        s.Image.sprite = sp;
        var foot = new GameObject("SkyFixFoot") { layer = root.layer };
        foot.transform.SetParent(root.transform, false);
        foot.transform.position = FxMath.V3(s.X, s.Foot, 0f);
        foot.AddComponent<EdgeCollider2D>().points = new Vector2[] { new(-s.HalfW, 0f), new(s.HalfW, 0f), new(s.HalfW, s.Depth), new(-s.HalfW, s.Depth), new(-s.HalfW, 0f) };
    }

    // サボタージュの地図の「酸素」のボタンを、時のこだまの印に替える (大きさは元の印に合わせる)
    internal static void Mark(SpriteRenderer button)
    {
        if (!_echo)
        {
            float wide = button.sprite ? button.sprite.bounds.size.x : 0.64f;
            _echo = ButtonIcons.Decode("MapArt", "ath_nao_kodama", 128f / wide, FxMath.V2(0.5f, 0.5f));
            if (!_echo) return;
            Art.Add(_echo);
        }
        button.sprite = _echo;
    }

    // 木戸が動いた後: 大釜の制限時間。閉じている区画だけから決まるので、どの端末でも同じになる
    internal static void Settle()
    {
        if (_core == null) return;
        _core.ReactorDuration = (SabotageRules.TimeLimit ? SabotageRules.SkyKettle : 45f) + (SkyGates.Wide ? WideExtra : 0f);
    }

    // 大釜の今: 上と下が押さえられているか・残りの秒
    internal static void Look(out bool up, out bool down, out float left)
    {
        up = down = false;
        left = 0f;
        if (_core == null) return;
        down = _core.GetConsoleComplete(0);
        up = _core.GetConsoleComplete(1);
        left = _core.Countdown;
        if (!_core.IsActive) up = down = true;
    }

    internal static void Clear()
    {
        SkyValve.Clear();
        if (_ship && _was != null) _ship.AllConsoles = _was;
        if (_ship && _core != null) _core.ReactorDuration = _coreWas;
        foreach (var s in Spots) { s.Image = null; s.Con = null; }
        foreach (var sp in Art) SkyMeeting.Drop(sp);
        Art.Clear();
        _echo = null;
        _core = null;
        _was = null;
        _ship = null;
        _made = 0;
    }

    // 直す所が 2 つになった分、矢印も足す (本編は台の番号の矢印を使う)
    internal static void Arrows(SabotageTask task)
    {
        if (!On || task.Arrows == null || task.Arrows.Length == 0 || task.Arrows.Length >= 2 || !task.Arrows[0]) return;
        var two = new Il2CppReferenceArray<ArrowBehaviour>((long)2);
        two[0] = task.Arrows[0];
        two[1] = Object.Instantiate(task.Arrows[0], task.Arrows[0].transform.parent);
        task.Arrows = two;
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder($"sabo made={_made}/{Spots.Length} limit={(_core != null ? _core.ReactorDuration : -1f):0.#} left={(_core != null ? _core.Countdown : -1f):0.0} users={(_core != null ? _core.UserCount : -1)}");
        var lp = PlayerControl.LocalPlayer;
        foreach (var s in Spots)
        {
            if (!s.Con) continue;
            float u = s.Con.CanUse(lp.Data, out bool can, out _);
            var p = s.Con.transform.position;
            sb.Append($"\n{s.Name} {s.Type}#{s.Id} ({p.x:0.00},{p.y:0.00}) can={(can ? 1 : 0)} dist={u:0.00} shut={(SkyGates.IsClosed(p.x, p.y) ? 1 : 0)}");
        }
        foreach (var t in lp.myTasks)
        {
            var st = t ? t.TryCast<SabotageTask>() : null;
            if (!st) continue;
            sb.Append($"\ntask {t.TaskType} arrows=");
            foreach (var a in st.Arrows) sb.Append(a && a.gameObject.activeSelf ? $"({a.target.x:0.0},{a.target.y:0.0})" : "-");
        }
        return sb.Append("\n" + SkyValve.Describe()).ToString();
    }
}

[HarmonyPatch(typeof(ElectricTask), nameof(ElectricTask.Initialize))]
internal static class SkySabotageLightsPatch
{
    public static void Prefix(ElectricTask __instance) => SkySabotage.Arrows(__instance);
}

[HarmonyPatch(typeof(HudOverrideTask), nameof(HudOverrideTask.Initialize))]
internal static class SkySabotageCommsPatch
{
    public static void Prefix(HudOverrideTask __instance) => SkySabotage.Arrows(__instance);
}

// タスクの一覧の「原子炉」を、この船の呼び名にする (残り秒と人数は本編が書いた物のまま)
[HarmonyPatch(typeof(ReactorTask), nameof(ReactorTask.AppendTaskText))]
internal static class SkySabotageNamePatch
{
    public static void Prefix([HarmonyArgument(0)] Il2CppSystem.Text.StringBuilder sb, out int __state) => __state = SkySabotage.On ? sb.Length : -1;

    public static void Postfix([HarmonyArgument(0)] Il2CppSystem.Text.StringBuilder sb, int __state)
    {
        if (__state < 0) return;
        string was = TranslationController.Instance.GetString(TaskTypes.ResetReactor);
        if (!string.IsNullOrEmpty(was)) sb.Replace(was, new Text("Sky.Sabotage.Kettle").ToString(), __state, sb.Length - __state);
    }
}
