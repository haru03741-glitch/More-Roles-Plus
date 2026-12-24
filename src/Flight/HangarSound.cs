using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 格納庫の音。足音は本編の仕組み (ShipStatus.AllStepWatchers) に床の種類を足すだけなので、他の人の足音も本編と同じ聞こえ方で鳴る。
// 続く音 (換気・発電機・炉心) は中にいる間だけ、立っている所からの近さで混ぜる
internal static class HangarSound
{
    private const float AirVol = 0.34f, GenVol = 0.42f, CoreVol = 0.38f, WindVol = 0.62f, FallVol = 0.95f, StreamVol = 0.6f;
    private const float FadeIn = 1.6f, FadeOut = 0.3f;      // 続く音が立ち上がる・消えるまで
    private const float FarMin = 4.5f, FarMax = 9f;         // 遠くの音の間
    private const int StepEvery = 3;

    private sealed class Loop
    {
        public string Clip;
        public System.Func<float> Force;     // 場面で変わる勢い (0〜1・null = いつも同じ)
        public float X, Y, Range, Vol;       // Range 0 = どこでも同じ大きさ
        public AudioSource Src;
        public int QVol = -1, QPan = 99;
    }
    private static readonly Loop[] Loops =
    {
        new() { Clip = "hangar_air", Vol = AirVol },
        new() { Clip = "hangar_gen", X = 5.38f, Y = -1.8f, Range = 9f, Vol = GenVol },
        new() { Clip = "hangar_core", X = 2.6f, Y = 2.2f, Range = 6.5f, Vol = CoreVol },
        new() { Clip = "hangar_wind", X = -9.07f, Y = -8.6f, Range = 13f, Vol = WindVol, Force = () => Hangar.Draught }, // 開いた発着口から吹き上げる風
        new() { Clip = "hangar_fall", X = -6f, Y = -5.5f, Range = 15f, Vol = FallVol, Force = () => AnnexDrops.Roar },
        new() { Clip = "hangar_stream", X = Hangar.StreamAt(0).x, Y = Hangar.StreamAt(0).y, Range = 9f, Vol = StreamVol, Force = () => AnnexDrops.Stream(0) },
        new() { Clip = "hangar_stream", X = Hangar.StreamAt(1).x, Y = Hangar.StreamAt(1).y, Range = 9f, Vol = StreamVol, Force = () => AnnexDrops.Stream(1) },
    };

    private static ShipStatus _ship;
    private static GameObject _host;
    private static float _level, _farAt;
    private static int _tick, _far;

    internal static void Warm()
    {
        foreach (var l in Loops) Hearing.Clip(l.Clip);
        Hearing.Clip("hangar_hatch");
        Hearing.Clip("hangar_hatch_rough");
        foreach (string s in new[] { "hangar_dock_open", "hangar_dock_close", "hangar_pane", "hangar_lever" }) Hearing.Clip(s);
    }

    // 床の種類を船に足す (船ごとに 1 回)。先に並べた物が優先
    internal static void Floors(float cx, float cy, float f)
    {
        var ship = ShipStatus.Instance;
        if (!ship || ship == _ship) return;
        _ship = ship;
        var grate = Group("hangar_grate_", 4);
        var plate = Group("hangar_step_", 4);
        var ramp = Group("hangar_ramp_", 3);
        var add = new[]
        {
            Floor(ramp, cx, cy, f, Hangar.RampArea),
            Floor(grate, cx, cy, f, Hangar.GrateA),
            Floor(grate, cx, cy, f, Hangar.GrateB),
            Floor(grate, cx, cy, f, Hangar.StairArea),
            Floor(grate, cx, cy, f, Hangar.Stair2Area),
            Floor(plate, cx, cy, f, Hangar.EntryArea),
            Floor(plate, cx, cy, f, Hangar.WholeArea),
            Floor(grate, 0f, 0f, 1f, Hangar.HoleArea(0)),
            Floor(grate, 0f, 0f, 1f, Hangar.HoleArea(1)),
        };
        var old = ship.AllStepWatchers;
        int n = old == null ? 0 : old.Length;
        var all = new Il2CppReferenceArray<IStepWatcher>((long)(n + add.Length));
        for (int i = 0; i < n; i++) all[i] = old[i];
        for (int i = 0; i < add.Length; i++) all[n + i] = new IStepWatcher(add[i].Pointer);
        ship.AllStepWatchers = all;
    }

    // ロビーの足音は LobbyBehaviour.AllRooms (部屋ごとの床) から選ばれるので、部屋として足す
    internal static void LobbyFloors(LobbyBehaviour lobby, float cx, float cy)
    {
        var grate = Group("hangar_grate_", 4);
        var plate = Group("hangar_step_", 4);
        var ramp = Group("hangar_ramp_", 3);
        var add = new[]
        {
            Room(lobby, ramp, cx, cy, Hangar.RampArea),
            Room(lobby, grate, cx, cy, Hangar.GrateA),
            Room(lobby, grate, cx, cy, Hangar.GrateB),
            Room(lobby, grate, cx, cy, Hangar.StairArea),
            Room(lobby, grate, cx, cy, Hangar.Stair2Area),
            Room(lobby, plate, cx, cy, Hangar.EntryArea),
            Room(lobby, plate, cx, cy, Hangar.DeckArea),
            Room(lobby, plate, cx, cy, Hangar.AisleArea),
        };
        var old = lobby.AllRooms;
        int n = old == null ? 0 : old.Length;
        var all = new Il2CppReferenceArray<SkeldShipRoom>((long)(n + add.Length));
        for (int i = 0; i < n; i++) all[i] = old[i];
        for (int i = 0; i < add.Length; i++) all[n + i] = add[i];
        lobby.AllRooms = all;
    }

    private static SkeldShipRoom Room(LobbyBehaviour lobby, SoundGroup sounds, float cx, float cy, Rect r)
    {
        var go = FxRoot.New("MrpHangarFloor", 0, lobby.transform);
        go.transform.position = FxMath.V3(cx + r.x + r.width * 0.5f, cy + r.y + r.height * 0.5f, 0f);
        var box = go.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        box.size = FxMath.V2(r.width, r.height);
        var room = go.AddComponent<SkeldShipRoom>();
        room.RoomId = SystemTypes.Hallway;
        room.roomArea = box;
        room.FootStepSounds = sounds;
        return room;
    }

    private static SoundGroup Group(string name, int n)
    {
        var g = ScriptableObject.CreateInstance<SoundGroup>();
        var clips = new Il2CppReferenceArray<AudioClip>((long)n);
        for (int i = 0; i < n; i++) clips[i] = Hearing.Clip(name + (i + 1));
        g.Clips = clips;
        return g;
    }

    private static FootstepWatcher Floor(SoundGroup sounds, float cx, float cy, float f, Rect r)
    {
        var go = FxRoot.New("MrpHangarFloor");
        go.transform.position = FxMath.V3(cx + f * (r.x + r.width * 0.5f), cy + r.y + r.height * 0.5f, 0f);
        var box = go.AddComponent<BoxCollider2D>();
        box.isTrigger = true;
        box.size = FxMath.V2(r.width, r.height);
        var w = go.AddComponent<FootstepWatcher>();
        w.Area = box;
        w.Sounds = sounds;
        return w;
    }

    // FixedUpdate (格納庫が開いている間)
    internal static void Tick(float now, bool inside, float cx, float cy, float f)
    {
        if (!inside && _level <= 0f) return;
        if (++_tick % StepEvery != 0) return;
        float step = Time.fixedDeltaTime * StepEvery;
        bool on = inside;
        _level = on ? FxMath.Min(1f, _level + step / FadeIn) : FxMath.Max(0f, _level - step / FadeOut);
        if (_level <= 0f) { Stop(); return; }
        if (!_host && !Make(now)) return;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        Vector2 me = Watch.Ear(lp);
        float sfx = _level * AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
        foreach (var l in Loops)
        {
            if (!l.Src) continue;
            float vol = l.Vol, pan = 0f;
            if (l.Range > 0f)
            {
                float dx = cx + l.X * f - me.x, dy = cy + l.Y - me.y, near = 1f - FxMath.Sqrt(dx * dx + dy * dy) / l.Range;
                vol = near > 0f ? vol * near * near : 0f;
                if (l.Force != null && vol > 0f) vol *= l.Force();
                pan = FxMath.Clamp(dx / 8f, -0.6f, 0.6f);
            }
            int qv = (int)(vol * sfx * 128f + 0.5f), qp = (int)(pan * 16f);
            if (qv != l.QVol) { l.QVol = qv; l.Src.volume = qv / 128f; }
            if (qp != l.QPan) { l.QPan = qp; l.Src.panStereo = qp / 16f; }
        }
        // 時戻しなどで根ごと止められた後は、鳴り直させる
        var one = Loops[_tick / StepEvery % Loops.Length].Src;
        if (one && !one.isPlaying) one.Play();
        if (on && now >= _farAt)
        {
            // 遠くの音: 続けて同じ物を鳴らさない。右か左のどこか遠くから
            _far = (_far + 1 + (int)(FxMath.Value * 2.99f)) % 4;
            _farAt = now + FxMath.Range(FarMin, FarMax);
            float side = FxMath.Value < 0.5f ? -1f : 1f;
            Far(_far + 1, side * FxMath.Range(0.25f, 0.65f));
        }
    }

    private static void Far(int n, float pan)
    {
        var c = Hearing.Clip("hangar_far_" + n);
        if (c) Terrain.BreakNoise.Voice(c, 0.34f, pan, FxMath.Range(0.92f, 1.06f), 0f, false);
    }

    private static bool Make(float now)
    {
        _host = FxRoot.New("MrpHangarSound");
        foreach (var l in Loops)
        {
            l.QVol = -1; l.QPan = 99;
            var clip = Hearing.Clip(l.Clip);
            if (!clip) continue;
            var s = l.Src = _host.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.clip = clip;
            s.loop = true;
            s.spatialBlend = 0f;
            s.volume = 0f;
            s.Play();
        }
        _farAt = now + FarMin;
        return true;
    }

    internal static void Stop()
    {
        _level = 0f;
        if (_host) Object.Destroy(_host);
        _host = null;
        foreach (var l in Loops) l.Src = null;
    }

    internal static string Describe() => $"level={_level:0.00} air={Loops[0].QVol} gen={Loops[1].QVol} core={Loops[2].QVol} wind={Loops[3].QVol} fall={Loops[4].QVol} stream={Loops[5].QVol}/{Loops[6].QVol} floors={(_ship ? 1 : 0)}";
}
