// Helpers for the roles ported from https://github.com/TeamUchuaddon/UchuAddon (role idea and logic)
using System;
using System.Collections.Generic;
using System.Linq;
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// Uchu から移した役職で共通に使う物
public static class UchuKit
{
    private static readonly List<Loop> Ticks = new();
    private static object _match;

    // 自分の端末で毎 FixedUpdate に呼ぶ。false を返すと止まる。試合が終わると捨てる
    public static void Every(Func<bool> tick)
    {
        if (!ReferenceEquals(_match, RoleState.Match))
        {
            _match = RoleState.Match;
            RoleState.Match.OnRelease(() => { Ticks.Clear(); _match = null; });
        }
        Ticks.Add(new Loop { Tick = tick, Ms = Environment.TickCount64 });
    }

    private sealed class Loop
    {
        public Func<bool> Tick;
        public long Ms;     // 始めた時刻
        public bool Undone; // 時戻しで、始めた出来事ごと無かったことになった (PortKit.Undone)
    }

    // 時が ms まで戻った: それより後に始まった物に印を付ける
    internal static void MarkUndone(long ms)
    {
        foreach (var l in Ticks) if (l.Ms > ms) l.Undone = true;
    }

    internal static void Tick()
    {
        for (int i = Ticks.Count - 1; i >= 0 && !TimeRewind.Playing; i--) // 逆再生の間は時が進まない
        {
            bool keep;
            var loop = Ticks[i];
            try { keep = PortKit.RunUndone(loop.Undone, loop.Tick); }
            catch (Exception e) { Plugin.Logger.LogError($"UchuKit.Every: {e}"); keep = false; }
            if (!keep && i < Ticks.Count) Ticks.RemoveAt(i);
        }
        Hidden.Tick();
        ShowKillAgain();
    }

    // 自分の画面に、その場所への矢印を seconds 秒出す (会議で消える)
    public static void Arrow(Vector2 at, Color color, float seconds)
    {
        var arrow = new WorldArrow(RoleState.Match, color);
        float end = Time.time + seconds;
        Every(() =>
        {
            if (!arrow.Alive) return false;
            if (Time.time > end || MeetingHud.Instance || !ShipStatus.Instance) { arrow.Destroy(); return false; }
            arrow.Update(new Vector3(at.x, at.y, 0f));
            return true;
        });
    }

    // その人への矢印 (相手が動いても追う)
    public static void ArrowTo(PlayerControl target, Color color, float seconds)
    {
        var arrow = new WorldArrow(RoleState.Match, color);
        float end = Time.time + seconds;
        Every(() =>
        {
            if (!arrow.Alive) return false;
            if (Time.time > end || !target || MeetingHud.Instance || !ShipStatus.Instance) { arrow.Destroy(); return false; }
            arrow.Update(target.transform.position);
            return true;
        });
    }

    // 試合に出る役職 (確率が 0 より大きい物) から、その陣営の役職を 1 つ無作為に選ぶ。無ければ陣営の役職全部から。
    // except の役職は避ける (他に無ければ使う)
    internal static RoleBase RandomRole(Team team, string exceptId = null, Func<RoleBase, bool> also = null)
    {
        bool Fits(RoleBase r) => r.BaseTeam == team && !r.MadeByOthers && !r.IsVanilla && !r.AssignedOnDeath && (also == null || also(r));
        var pool = Registry.Roles.Where(r => Fits(r) && r.Appears).ToList();
        if (pool.Count == 0) pool = Registry.Roles.Where(Fits).ToList();
        if (pool.Count == 0) return null;
        var other = pool.Where(r => r.Id != exceptId).ToList();
        if (other.Count > 0) pool = other;
        return pool[UnityEngine.Random.Range(0, pool.Count)];
    }

    // 本当のクルーか (クルー陣営で、インポスター側・第三陣営の勝ちにも付かない)
    public static bool TrueCrew(PlayerControl p) =>
        PortKit.RoleOrPlain(p) is { } r && r.Team == Team.Crew && r.WinsWithTeam == null && r.WinsWithFaction == null && !PortKit.IsImpostor(p);

    internal static Color ParseColor(string hex) => RoleDisplay.ParseColor(hex);

    // 試合の間ずっと、決めた人にだけ見えない人 (インビジブル・ボイジャー)。
    // hidden(その人) が true の間、自分の端末でその人を消す。本人には薄く見せる
    public static class Hidden
    {
        private sealed class Entry { public Func<bool> On; public Func<bool> SelfSees; public bool Gone; public float Alpha = 1f; }
        private static readonly Dictionary<byte, Entry> All = new();
        private static object _m;

        public static void Set(byte id, Func<bool> on, Func<bool> selfSees = null)
        {
            if (!ReferenceEquals(_m, RoleState.Match))
            {
                _m = RoleState.Match;
                RoleState.Match.OnRelease(Restore);
            }
            All[id] = new Entry { On = on, SelfSees = selfSees };
        }

        // その人が今、インポスター以外から見えないか (どの端末でも同じ答え)
        public static bool IsOn(byte id) => All.Count > 0 && All.TryGetValue(id, out var e) && SafeOn(e);

        public static bool IsHiddenFromMe(byte id) => All.TryGetValue(id, out var e) && e.Gone;

        // この端末で見えている体の濃さ (消していなければ 1)。手に持つ物を体と同じだけ薄くする
        public static float AlphaOf(byte id) => All.TryGetValue(id, out var e) ? e.Alpha : 1f;

        internal static void Tick()
        {
            if (All.Count == 0) return;
            var lp = PlayerControl.LocalPlayer;
            if (!lp) return;
            bool ghost = Captive.TrueGhost(lp);
            bool meeting = MeetingHud.Instance || ExileController.Instance || !ShipStatus.Instance;
            foreach (var kv in All)
            {
                var p = PortKit.ById(kv.Key);
                var e = kv.Value;
                if (!p) continue;
                bool on = !meeting && PortKit.Alive(p) && SafeOn(e);
                bool mine = p.AmOwner;
                float want = !on ? 1f : mine ? (e.SelfSees == null || e.SelfSees() ? 0.35f : 1f) : ghost || PortKit.IsImpostor(lp) ? 0.35f : 0f;
                e.Alpha = Mathf.MoveTowards(e.Alpha, want, Time.fixedDeltaTime * 2f);
                if (want == 0f && e.Alpha <= 0f)
                {
                    if (!e.Gone && p.Visible) { p.Visible = false; e.Gone = true; }
                    continue;
                }
                if (e.Gone) { e.Gone = false; if (!p.inVent) p.Visible = true; }
                PortKit.SetOpacity(p, e.Alpha);
            }
        }

        private static bool SafeOn(Entry e)
        {
            try { return e.On(); } catch { return false; }
        }

        private static void Restore()
        {
            foreach (var kv in All)
            {
                var p = PortKit.ById(kv.Key);
                if (!p) continue;
                if (kv.Value.Gone && !p.inVent) p.Visible = true;
                PortKit.SetOpacity(p, 1f);
            }
            All.Clear();
            _m = null;
        }
    }

    // ---- 地図 ----

    // 自分の地図を開く (会議中も開ける)
    public static void OpenMap()
    {
        var hud = Vanilla.Hud;
        if (!hud) return;
        if (MapBehaviour.Instance && MapBehaviour.Instance.IsOpen) return;
        hud.ToggleMapVisible(new MapOptions { Mode = MapOptions.Modes.Normal });
    }

    // 地図の上の位置 (HerePoint の親の中の位置) ⇔ 船の位置
    public static Vector3 ToMap(MapBehaviour map, Vector2 world, float z)
    {
        var ship = ShipStatus.Instance;
        if (Annex.MapPointAt(world, out var at)) world = at; // マップの外の空間 (会場) の中の点は、つながる部屋に
        if (Maps.SkyMap.On) return Maps.SkyMap.PinAt(map.HerePoint.transform.parent, world.x, world.y, z); // 飛行船は階ごとに絵の置き方が違う
        Vector3 pos = world / ship.MapScale;
        pos.x *= Mathf.Sign(ship.transform.localScale.x);
        pos.z = z;
        return pos;
    }

    // このフレームで開いている地図を押したなら、その船の位置
    public static Vector2? MapClick()
    {
        if (!UI.OneFinger.Pressed(out var at)) return null;
        var map = MapBehaviour.Instance;
        var cam = Camera.main;
        if (!map || !map.IsOpen || !map.HerePoint || !ShipStatus.Instance || !cam) return null;
        var click = cam.ScreenToWorldPoint(at);
        if (Maps.SkyMap.On) return Maps.SkyMap.PickAt(click, out var sky) ? sky : null;
        var parent = map.HerePoint.transform.parent;
        Vector3 local = parent.InverseTransformPoint(click);
        var ship = ShipStatus.Instance;
        return new Vector2(local.x * Mathf.Sign(ship.transform.localScale.x), local.y) * ship.MapScale;
    }

    // 地図の上のその人の色のピン (地図の HerePoint の写し)。地図が閉じると見えなくなる (地図の子)
    public static SpriteRenderer MapPin(MapBehaviour map, PlayerControl owner, Vector2 world)
    {
        var parent = map.HerePoint.transform.parent;
        var r = UnityEngine.Object.Instantiate(map.HerePoint, parent);
        r.name = "MrpMapPin";
        r.material.SetInt(PlayerMaterial.MaskLayer, 255);
        if (owner) owner.SetPlayerMaterialColors(r);
        r.transform.localPosition = ToMap(map, world, -1.2f);
        r.gameObject.SetActive(true);
        return r;
    }

    // 自分の端末で: 本編のキルボタンを隠す (毎 FixedUpdate 呼ぶ)
    public static void HideKillButton()
    {
        var hud = Vanilla.Hud;
        _killHide = KillHideTicks;
        if (!hud || !hud.KillButton || !hud.KillButton.gameObject.activeSelf) return;
        hud.KillButton.gameObject.SetActive(false);
        _killHidden = true;
    }

    // 隠している役職は毎 FixedUpdate 呼び続ける。呼ばれなくなったら (武器をしまった・役職が替わった) 出し直す
    private const int KillHideTicks = 3;
    private static int _killHide;
    private static bool _killHidden;

    private static void ShowKillAgain()
    {
        if (!_killHidden || --_killHide > 0) return;
        _killHidden = false;
        var hud = Vanilla.Hud;
        var lp = PlayerControl.LocalPlayer;
        // 地図や会議で HUD が隠れている間は、本編が HUD を出す時に一緒に出す
        if (!hud || !hud.KillButton || !hud.UseButton || !hud.UseButton.isActiveAndEnabled || !PortKit.Alive(lp)) return;
        if (lp.Data.Role && lp.Data.Role.CanUseKillButton) hud.KillButton.ToggleVisible(true);
    }

    // 本編のキルボタンでのキルか (役職の能力で倒す時は PortKit.HostKill の前に印を付ける)
    internal static int AbilityKill = -1;

    public static bool HostAbilityKill(PlayerControl killer, PlayerControl target, PortKit.Harm harm)
    {
        AbilityKill = killer ? killer.PlayerId : -1;
        try { return PortKit.HostKill(killer, target, harm); }
        finally { AbilityKill = -1; }
    }

    // 自分の端末で毎フレーム呼ぶ (地図を押した時など、FixedUpdate では取りこぼす物)。false を返すと止まる
    private static readonly List<Func<bool>> Frames = new();
    private static object _frameMatch;

    public static void EveryFrame(Func<bool> tick)
    {
        if (!ReferenceEquals(_frameMatch, RoleState.Match))
        {
            _frameMatch = RoleState.Match;
            RoleState.Match.OnRelease(() => { Frames.Clear(); _frameMatch = null; });
        }
        Frames.Add(tick);
    }

    internal static void FrameTick()
    {
        for (int i = Frames.Count - 1; i >= 0; i--)
        {
            bool keep;
            try { keep = Frames[i](); }
            catch (Exception e) { Plugin.Logger.LogError($"UchuKit.EveryFrame: {e}"); keep = false; }
            if (!keep && i < Frames.Count) Frames.RemoveAt(i);
        }
    }
}
