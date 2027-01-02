using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Roles.Crew;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号だけのサボタージュ「時のこだま」。15 秒の間、全員の少し前 (30 秒前) の姿が、本物に混ざって船の中を歩く。
//   - 歩いた跡は各端末が自分に見えていた位置を覚えておく物で、通信はしない。ホストが配るのは、始まりと何秒前からかだけ。
//   - こだまは絵だけ。当たらない・倒せない・通報できない・アドミンに数えない。
//   - どのこだまも、数秒の場面を 1 つか 2 つ見せて消える。場面はホストが選び、ベント・変身・透明・瞬間移動・キルの前後に触れる所は選ばない
//     (途中で欠けると、その場所と時刻から起きた事が分かってしまう)。
//   - 直す所は無く、時間で終わる。会議と時戻しでも終わる
internal static class SkyEcho
{
    private const int Every = 5, Keep = 512, PerSec = 10; // 0.1 秒ごとに 51 秒分
    private const float Length = 15f, Back = 30f, Shortest = 18f, FadeSec = 0.6f, Hop = 1.5f, RunSpeed = 0.5f, Lead = 1f;
    private const int SceneMin = 40, SceneMax = 80, Tries = 40, NameEvery = 6; // 場面の長さ (0.1 秒)
    private const float Cooldown = 30f; // 本編のサボタージュと同じ待ち時間
    private const int MaxBodies = 24;
    private const float Away = -400f;

    private sealed class Trail
    {
        internal readonly float[] X = new float[Keep], Y = new float[Keep];
        internal readonly bool[] Seen = new bool[Keep];
        internal int Mute; // あとこれだけの間、覚えない (キルの直後)
        internal PlayerControl Pc;
        internal bool Dead;
    }

    // こだま 1 場面: いつ現れて、何個前の跡から、どれだけ見せるか (0.1 秒)
    private struct Scene { internal byte Id, At, Len; internal ushort Ago; }

    private sealed class Ghost
    {
        internal Trail Of;
        internal Scene[] Scenes;
        internal byte Id;
        internal GameObject Go;
        internal CosmeticsLayer Cos;
        internal PlayerAnimations Anims;
        internal Vector2 Offset;
        internal float Alpha;
        internal int Name;
        internal bool Running, Shown, Left;
    }

    private static readonly Dictionary<byte, Trail> Trails = new();
    private static readonly List<Ghost> Ghosts = new();
    private static int _tick, _count, _from;
    private static bool _meeting; // 会議が始まってから、終わって歩けるようになるまで
    private static float _t = -1f; // 始まってからの秒 (負 = 起きていない)
    internal static int Started; // 計器

    internal static bool On => _t >= 0f;
    private static float Ready => Math.Min(_count, Keep - 1) / (float)PerSec;

    private static readonly RemoteCall<Scene[]> StartCall = new("SkyEcho.Start", Route.HostToAll,
        (w, v) =>
        {
            w.Write((byte)v.Length);
            foreach (var s in v) { w.Write(s.Id); w.Write(s.At); w.Write(s.Len); w.Write(s.Ago); }
        },
        r =>
        {
            var v = new Scene[Math.Min((int)r.ReadByte(), MaxBodies * 2)];
            for (int i = 0; i < v.Length; i++) v[i] = new Scene { Id = r.ReadByte(), At = r.ReadByte(), Len = r.ReadByte(), Ago = r.ReadUInt16() };
            return v;
        },
        (_, v) => Begin(v));

    // 押した人の端末: 跡がまだ短い間は起こせない
    internal static bool CanAsk()
    {
        if (Ready >= Shortest) return true;
        PortKit.Notice(new Text("Sky.Echo.Early"));
        return false;
    }

    // ホスト: 起こしてよければ全員へ配り、次のサボタージュまでの待ち時間を本編と同じに始める
    internal static void HostStart(SabotageSystemType system)
    {
        if (On || Ready < Shortest || system.Timer > 0f || system.AnyActive || _meeting || MeetingHud.Instance) return;
        var v = Choose();
        if (v.Length == 0) return;
        StartCall.Send(v);
        Begin(v);
        system.Timer = Cooldown;
        system.IsDirty = true;
    }

    // ホスト: 1 人に 1 つか 2 つ、跡が途切れていない所から場面を選ぶ。前に倒れた人は、生きていた頃の跡から選ぶ
    private static Scene[] Choose()
    {
        var all = new List<Scene>();
        int last = (int)((Length - FadeSec) * PerSec), bodies = 0;
        foreach (var (id, t) in Trails)
        {
            if (!t.Pc || t.Pc.Data == null || bodies >= MaxBodies) continue;
            int free = (int)(Lead * PerSec), had = all.Count;
            for (int part = 0; part < 2; part++)
                for (int k = 0; k < Tries; k++)
                {
                    int len = UnityEngine.Random.Range(SceneMin, SceneMax + 1);
                    if (free + len > last) break;
                    int at = UnityEngine.Random.Range(free, Math.Min(free + 50, last - len) + 1);
                    // ふだんは 30 秒前。見つからない時だけ、もっと前の跡も見る
                    int ago = (int)Math.Min(Back * PerSec, _count - 2) - at;
                    if (k > Tries / 2) ago = UnityEngine.Random.Range(len + 2, Math.Max(len + 3, Math.Min(_count, Keep) - 2 - at)); // 見せ終わる前に上書きされない所まで
                    if (ago <= len + 1 || !Whole(t, _count - ago, len)) continue;
                    all.Add(new Scene { Id = id, At = (byte)at, Len = (byte)len, Ago = (ushort)ago });
                    free = at + len + 15;
                    break;
                }
            if (all.Count > had) bodies++;
        }
        return all.ToArray();
    }

    // 跡が途切れず、跳んでもいない
    private static bool Whole(Trail t, int from, int len)
    {
        for (int i = from; i <= from + len; i++)
        {
            if (!At(t, i)) return false;
            if (i == from) continue;
            float dx = t.X[i % Keep] - t.X[(i - 1) % Keep], dy = t.Y[i % Keep] - t.Y[(i - 1) % Keep];
            if (dx * dx + dy * dy > Hop * Hop) return false;
        }
        return true;
    }

    private static void Begin(Scene[] scenes)
    {
        if (!Athanasios.On || _meeting || MeetingHud.Instance || RewindPlayback.Active) return;
        Stop();
        _from = _count;
        _t = 0f;
        Started++;
        foreach (var s in scenes)
        {
            var g = Ghosts.Count > 0 && Ghosts[^1].Id == s.Id ? Ghosts[^1] : null;
            if (g != null) { g.Scenes = new[] { g.Scenes[0], s }; continue; }
            if (Trails.TryGetValue(s.Id, out var t) && t.Pc && t.Pc.Data != null) Ghosts.Add(new Ghost { Id = s.Id, Of = t, Scenes = new[] { s } });
        }
        PortKit.Notice(new Text("Sky.Echo.Start"));
        Hearing.Self("ath_kodama", 0.7f);
        SkyEchoVeil.Begin(Length + FadeSec);
    }

    private static bool At(Trail t, int n) => n >= 0 && n < _count && n > _count - Keep && t.Seen[n % Keep];

    private static void Make(Ghost g)
    {
        var pc = g.Of.Pc;
        if (!pc || pc.Data == null) return;
        g.Go = DoppelPuppet.Husk("MrpSkyEcho");
        g.Go.transform.position = FxMath.V3(0f, Away, 0f);
        g.Cos = g.Go.GetComponentInChildren<CosmeticsLayer>();
        g.Anims = g.Go.GetComponentInChildren<PlayerAnimations>();
        g.Offset = pc.Collider ? pc.Collider.offset : FxMath.V2(0f, -0.3636f);
        DoppelPuppet.Wear(g.Cos, g.Anims, pc.Data.DefaultOutfit, false);
        // 名札も本物と同じにする。変身中の人は、変身先の名前が写らないよう元の名前のまま
        var name = pc.cosmetics && !pc.Data.IsDead && pc.CurrentOutfitType == PlayerOutfitType.Default ? pc.cosmetics.nameText : null;
        if (name && g.Cos.nameText) { g.Cos.nameText.text = name.text; g.Cos.nameText.color = name.color; }
        g.Cos.SetPhantomRoleAlpha(0f);
        FxRoot.TrackWorld(g.Go);
    }

    // Athanasios.Tick から (FixedUpdate)
    internal static void Tick()
    {
        if (RewindPlayback.Active || _meeting) { Forget(); return; }
        if (++_tick >= Every) { _tick = 0; Record(); }
        if (_t < 0f) return;
        _t += Time.fixedDeltaTime;
        if (_t >= Length + FadeSec) { Stop(); return; }
        float dt = Time.fixedDeltaTime;
        bool made = false; // 体は 1 回に 1 つずつ作る
        foreach (var g in Ghosts)
        {
            if (g.Cos) { Step(g, dt); continue; }
            if (made || g.Go) continue;
            made = true;
            try { Make(g); }
            catch (Exception e) { Plugin.Logger.LogWarning($"[SkyEcho] {e.Message}"); }
        }
    }

    private static void Record()
    {
        int at = _count % Keep;
        foreach (var t in Trails.Values) t.Seen[at] = false;
        foreach (var pc in PlayerControl.AllPlayerControls)
        {
            if (!pc || pc.Data == null) continue;
            byte id = pc.PlayerId;
            if (!Trails.TryGetValue(id, out var t)) Trails[id] = t = new Trail();
            t.Pc = pc;
            bool dead = pc.Data.IsDead;
            if (dead && !t.Dead) Blot(pc, 30, 0); // どの倒れ方でも
            t.Dead = dead;
            if (DuelShade.On(id)) { Array.Clear(t.Seen, 0, t.Seen.Length); continue; } // 影で戦っている人の、影になる前の姿も見せない
            if (t.Mute > 0) { t.Mute--; continue; }
            if (dead || pc.Data.Disconnected || pc.inVent || pc.CurrentOutfitType != PlayerOutfitType.Default || RewindVanilla.IsInvisible(id)
                || Cloak.IsOn(id) || UchuKit.Hidden.IsOn(id)) continue;
            var p = pc.transform.position;
            t.X[at] = p.x;
            t.Y[at] = p.y;
            t.Seen[at] = true;
        }
        _count++;
    }

    private static void Step(Ghost g, float dt)
    {
        float now = _t * PerSec, at = 0f;
        bool here = false, want = false;
        foreach (var s in g.Scenes)
        {
            float into = now - s.At;
            if (into < 0f || into >= s.Len) continue;
            here = true;
            want = into < s.Len - FadeSec * PerSec;
            at = _from - s.Ago + into;
        }
        int n = (int)at;
        float k = at - n;
        here = here && At(g.Of, n);
        float was = g.Alpha;
        g.Alpha = here ? FxMath.Clamp01(was + (want ? dt : -dt) / FadeSec) : 0f;
        bool show = g.Alpha > 0f;
        if (show != g.Shown)
        {
            g.Shown = show;
            g.Running = false;
            g.Name = 0;
            if (show) { g.Anims.PlayIdleAnimation(); g.Cos.AnimateSkinIdle(); }
            else g.Go.transform.position = FxMath.V3(0f, Away, 0f); // 消すと着せ替えの読み込みが止まるので、船の外に置く
        }
        if (!show) return;
        if (g.Alpha != was) g.Cos.SetPhantomRoleAlpha(g.Alpha);
        float x = g.Of.X[n % Keep], y = g.Of.Y[n % Keep];
        bool run = false;
        if (At(g.Of, n + 1))
        {
            float dx = g.Of.X[(n + 1) % Keep] - x, dy = g.Of.Y[(n + 1) % Keep] - y, far = dx * dx + dy * dy;
            if (far < Hop * Hop)
            {
                x += dx * k;
                y += dy * k;
                run = far > RunSpeed * RunSpeed / (PerSec * PerSec);
                if (run && FxMath.Abs(dx) > 0.01f && g.Left != dx < 0f) { g.Left = dx < 0f; g.Cos.SetFlipX(g.Left); }
            }
        }
        g.Go.transform.position = FxMath.V3(x, y, (y + g.Offset.y) / 1000f);
        if (run != g.Running)
        {
            g.Running = run;
            if (run) { g.Anims.PlayRunAnimation(); g.Cos.AnimateSkinRun(); }
            else { g.Anims.PlayIdleAnimation(); g.Cos.AnimateSkinIdle(); }
        }
        if (g.Name++ % NameEvery == 0) DoppelPuppet.ShowName(g.Cos, FxMath.V2(x + g.Offset.x, y + g.Offset.y));
    }

    // キル: 倒した人と倒された人の跡を、手前から消す
    internal static void OnKill(PlayerControl killer, PlayerControl target)
    {
        if (!Athanasios.On) return;
        int mix = killer ? killer.PlayerId * 7 + target.PlayerId * 13 : target.PlayerId;
        Blot(target, 20 + mix % 30, 0);
        if (killer && killer != target) Blot(killer, 30 + mix * 5 % 40, 10 + mix % 20);
    }

    private static void Blot(PlayerControl pc, int before, int after)
    {
        if (!Trails.TryGetValue(pc.PlayerId, out var t)) return;
        for (int i = 1; i <= before && i <= _count; i++) t.Seen[(_count - i) % Keep] = false;
        t.Mute = Math.Max(t.Mute, after);
    }

    internal static void OnMeeting()
    {
        _meeting = true;
        Forget();
    }

    // 会議が終わって歩けるようになった時 (全員の端末)
    internal static void AfterMeeting() => _meeting = false;

    // 会議・時戻し・船の入れ替えをまたいだ跡は使わない
    internal static void Forget()
    {
        Stop();
        if (_count == 0) return;
        _count = 0;
        Trails.Clear();
    }

    private static void Stop()
    {
        SkyEchoVeil.Stop();
        _t = -1f;
        foreach (var g in Ghosts) if (g.Go) UnityEngine.Object.Destroy(g.Go);
        Ghosts.Clear();
    }

    internal static void Clear()
    {
        Forget();
        _tick = 0;
        _meeting = false;
        RewindVanilla.Clear(); // 透明のまま試合が終わった人の印を、次の試合へ持ち越さない
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder($"echo on={(On ? 1 : 0)} t={_t:0.0} ready={Ready:0.0} trails={Trails.Count} bodies={Ghosts.Count} started={Started} {SkyEchoVeil.Describe()} from={_from} count={_count}");
        foreach (var g in Ghosts) if (g.Go) { var p = g.Go.transform.position; sb.Append($" [{g.Id} a={g.Alpha:0.00} {p.x:0.00},{p.y:0.00}]"); foreach (var s in g.Scenes) sb.Append($"<{g.Id}:{_from - s.Ago}-{_from - s.Ago + s.Len}>"); }
        return sb.ToString();
    }
}
