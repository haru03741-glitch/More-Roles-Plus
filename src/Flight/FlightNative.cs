using System;
using System.Runtime.InteropServices;
using MoreRolesPlus.Native;

namespace MoreRolesPlus.Flight;

// C++ のシム (native/src/flight_sim.cpp) の口。形は flight.h と揃える
internal static unsafe class FlightNative
{
    internal const int BoltStride = 24;
    internal const int MaxShips = 8;
    internal const int MaxFreeBeams = 2;
    internal const int MaxScars = 4;
    internal const int MaxDents = 6;
    internal const int MaxCracks = 12;
    internal const int MaxBolts = 1024;
    // 粒 (固い塊は立体の箱で、見えている面が 3 つまであるのでその分 512) + 宇宙の塵 + 噴射口の炎の殻 (C++ の FlameQuads と同じ 1536) + 砲口の閃光の殻 512 + 化物の気配の粒 56 と煙 5 筋 × 40 + 化物 2 体の柱 (筒の殻 532 + 煤の筋 22 + 跡の煙 36 + 輪切りと光 約 12) + 停電の前線の放電と閃光 320 (粒より先に書くので枠を足しておく)
    internal const int MaxFx = 2048 + 512 + 320 + 1536 + 512 + 56 + 5 * 40 + 2 * 620 + 320 + MaxFreeBeams * 532 + Bloom.MaxPetals * 2 + Bloom.MaxRays * Bloom.RayQuads;
    internal const int MaxParts = 48;
    internal const int PartShips = 2;
    internal const int SignalCount = 14;
    internal const int OutLights = 4;
    // Ship.aux の並び (flight.h の Aux と同じ)
    internal const int AuxAimYaw = 0, AuxAimPitch = 1, AuxHatch = 2, AuxRear = 3, AuxTrunk = 4;

    internal enum Ev { Fire = 1, Hit = 2, BoltEnd = 3, Dodge = 4, UTurn = 5, Graze = 6, Ignite = 7, Building = 8, Scrape = 9, Ground = 10, Abyss = 11, Dent = 12, Crack = 13, Rubble = 14, Cine = 15, Boom = 16, Whiz = 17 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Sphere { public float X, Y, Z, R; public int Sector; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Marker { public int Kind, Id; public float Px, Py, Pz, Dx, Dy, Dz; }

    // 動く部品 (flight.h の Part と同じ並び・104 バイト)。W は信号 (縦・横・転・傾き・加速・減速・撃つ・回避・常に 1・砲台の横・縦・砲身 A/B の揺れ・ゴミの口) の重み
    [StructLayout(LayoutKind.Sequential)]
    internal struct Part
    {
        public int Mode, Parent;
        public float Px, Py, Pz, Ax, Ay, Az;
        public fixed float W[SignalCount];
        public float Lo, Hi, Resp, Spin;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Event { public int Kind, A, B, C; public float X, Y, Z, F; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        public float Pitch, Yaw, Roll;
        public int Fire, Boost, Brake, Dodge, UTurn;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct FrameArgs
    {
        public IntPtr World;
        public float Dt;
        public int Local;
        public Input In;
        public double Now;
        public float* ShipOut;
        public float* CamOut;
        public byte* BoltVerts;
        public int BoltCap, BoltPrev, BoltN;
        public Event* EvOut;
        public int EvCap, EvN;
        public float* Hud;
        public int Steps;
        public byte* FxVerts;
        public int FxCap, FxPrev, FxN;
        public float* PartOut;
        public float* LightOut;
    }

    internal static delegate* unmanaged[Cdecl]<uint, IntPtr> Create;
    internal static delegate* unmanaged[Cdecl]<IntPtr, void> Destroy;
    internal static delegate* unmanaged[Cdecl]<int> Size;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, int, void> Params;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, Sphere*, int, Marker*, int, int> Model;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, float*, float*, float, void> Spawn;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, void> Despawn;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, double, float*, float*, float*, void> Snap;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, float*, float, float, void> Bolt;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float, void> Hp;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, int, void> Fire;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float> GetDodge;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float, void> SetDodge;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, void> Get;
    internal static delegate* unmanaged[Cdecl]<FrameArgs*, void> Frame;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, float, void> Explode;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, Part*, int, int*, int, int> Parts;
    internal static delegate* unmanaged[Cdecl]<int> PartSize;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, int, float, void> Aux;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, int, float, int> Turret;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, int> Garbage;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, void> View;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, void> Ear;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, int, void> Car;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, void> Bump;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, float, int, void> Breach;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, void> Wreck;
    // 撃たれた跡・潰れ・ひびの配列を書き、変わった物のビット (1 跡・2 潰れ・4 ひび) を返す
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float*, int> Marks;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, float*, float, void> AddDent;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float, void> FxScale;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, void> Sag;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, void> Wind;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, void> WindAt;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float, int, int, void> AddCrack;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float, void> GroundRip;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float, void> HullGrip;
    internal static delegate* unmanaged[Cdecl]<int> RootRing;
    internal static delegate* unmanaged[Cdecl]<float*, int, float, byte*, int, int> RootTube;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float, void> ModelScale;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, int, void> Anchor;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, void> Drive;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float, int*, float> Seg;
    // 化物の体の当たり: 形から作る・ぶつかる相手の番号 (-1 = なし)・船が触れているか・球の重なりの深さ
    internal static delegate* unmanaged[Cdecl]<byte*, int, int, uint*, int, int> BodyBuild;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, void> Body;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, int> BodyTouching;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, float, float*, float> BodyNear;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float*, float, void> CitySlide;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, int> AbyssSeg;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, int> AbyssBite;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float*, float*, float, float, void> FreeBeam;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, int> FreeBeamSeg;
    internal static delegate* unmanaged[Cdecl]<IntPtr, byte*, int, int> CineLoad;
    internal static delegate* unmanaged[Cdecl]<IntPtr, int, float, float> CineCtl;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, int, void> Petals;
    internal static delegate* unmanaged[Cdecl]<IntPtr, float*, int, void> Rays;

    private static int _state; // 0 = 未 / 1 = 使える / 2 = 使えない

    internal static bool Ready()
    {
        if (_state != 0) return _state == 1;
        try
        {
            Create = (delegate* unmanaged[Cdecl]<uint, IntPtr>)Need("mrp_flt_create");
            Destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)Need("mrp_flt_destroy");
            Size = (delegate* unmanaged[Cdecl]<int>)Need("mrp_flt_size");
            Params = (delegate* unmanaged[Cdecl]<IntPtr, float*, int, void>)Need("mrp_flt_params");
            Model = (delegate* unmanaged[Cdecl]<IntPtr, int, Sphere*, int, Marker*, int, int>)Need("mrp_flt_model");
            Spawn = (delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, float*, float*, float, void>)Need("mrp_flt_spawn");
            Despawn = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Need("mrp_flt_despawn");
            Snap = (delegate* unmanaged[Cdecl]<IntPtr, int, double, float*, float*, float*, void>)Need("mrp_flt_snap");
            Bolt = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, float*, float, float, void>)Need("mrp_flt_bolt");
            Hp = (delegate* unmanaged[Cdecl]<IntPtr, int, float, void>)Need("mrp_flt_hp");
            Fire = (delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)Need("mrp_flt_fire");
            GetDodge = (delegate* unmanaged[Cdecl]<IntPtr, int, float>)Need("mrp_flt_get_dodge");
            SetDodge = (delegate* unmanaged[Cdecl]<IntPtr, int, float, void>)Need("mrp_flt_set_dodge");
            Get = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, void>)Need("mrp_flt_get");
            Frame = (delegate* unmanaged[Cdecl]<FrameArgs*, void>)Need("mrp_flt_frame");
            Explode = (delegate* unmanaged[Cdecl]<IntPtr, float*, float, void>)Need("mrp_flt_explode");
            Parts = (delegate* unmanaged[Cdecl]<IntPtr, int, Part*, int, int*, int, int>)Need("mrp_flt_parts");
            PartSize = (delegate* unmanaged[Cdecl]<int>)Need("mrp_flt_part_size");
            Aux = (delegate* unmanaged[Cdecl]<IntPtr, int, int, float, void>)Need("mrp_flt_aux");
            Turret = (delegate* unmanaged[Cdecl]<IntPtr, int, int, float, int>)Need("mrp_flt_turret");
            Garbage = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)Need("mrp_flt_garbage");
            View = (delegate* unmanaged[Cdecl]<IntPtr, float*, void>)Need("mrp_flt_view");
            Ear = (delegate* unmanaged[Cdecl]<IntPtr, float*, void>)Need("mrp_flt_ear");
            Car = (delegate* unmanaged[Cdecl]<IntPtr, float*, int, void>)Need("mrp_flt_car");
            Bump = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, void>)Need("mrp_flt_bump");
            Breach = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, float, int, void>)Need("mrp_flt_breach");
            Wreck = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Need("mrp_flt_wreck");
            Marks = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float*, int>)Need("mrp_flt_marks");
            AddDent = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, float*, float, void>)Need("mrp_flt_add_dent");
            FxScale = (delegate* unmanaged[Cdecl]<IntPtr, float, void>)Need("mrp_flt_fx_scale");
            Sag = (delegate* unmanaged[Cdecl]<IntPtr, float*, void>)Need("mrp_flt_sag");
            Wind = (delegate* unmanaged[Cdecl]<IntPtr, float*, void>)Need("mrp_flt_wind");
            WindAt = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, void>)Need("mrp_flt_wind_at");
            AddCrack = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float, int, int, void>)Need("mrp_flt_add_crack");
            ModelScale = (delegate* unmanaged[Cdecl]<IntPtr, int, float, void>)Need("mrp_flt_model_scale");
            Anchor = (delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)Need("mrp_flt_anchor");
            Drive = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, void>)Need("mrp_flt_drive");
            Seg = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float, int*, float>)Need("mrp_flt_seg");
            BodyBuild = (delegate* unmanaged[Cdecl]<byte*, int, int, uint*, int, int>)Need("mrp_flt_body_build");
            Body = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Need("mrp_flt_body");
            BodyTouching = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)Need("mrp_flt_body_touching");
            BodyNear = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, float, float*, float>)Need("mrp_flt_body_near");
            CitySlide = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float*, float, void>)Need("mrp_flt_city_slide");
            AbyssSeg = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, int>)Need("mrp_flt_abyss_seg");
            AbyssBite = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, int>)Need("mrp_flt_abyss_bite");
            FreeBeam = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, float*, float, float, void>)Need("mrp_flt_free_beam");
            FreeBeamSeg = (delegate* unmanaged[Cdecl]<IntPtr, float*, int>)Need("mrp_flt_free_beam_seg");
            GroundRip = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float, void>)Need("mrp_flt_ground_rip");
            HullGrip = (delegate* unmanaged[Cdecl]<IntPtr, float*, float*, float, void>)Need("mrp_flt_hull_grip");
            RootRing = (delegate* unmanaged[Cdecl]<int>)Need("mrp_flt_root_ring");
            RootTube = (delegate* unmanaged[Cdecl]<float*, int, float, byte*, int, int>)Need("mrp_flt_root_tube");
            CineLoad = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int, int>)Need("mrp_flt_cine_load");
            CineCtl = (delegate* unmanaged[Cdecl]<IntPtr, int, float, float>)Need("mrp_flt_cine_ctl");
            Petals = (delegate* unmanaged[Cdecl]<IntPtr, float*, int, void>)Need("mrp_flt_petals");
            Rays = (delegate* unmanaged[Cdecl]<IntPtr, float*, int, void>)Need("mrp_flt_rays");
            // 構造体の大きさが C++ と違えば口を開けない (片方だけ欄を足した時に壊れた値で動かさない)
            int cs = Size(), ms = sizeof(FrameArgs);
            if (cs != ms) throw new InvalidOperationException($"FrameArgs size C++ {cs} != C# {ms}");
            if (PartSize() != sizeof(Part)) throw new InvalidOperationException($"Part size C++ {PartSize()} != C# {sizeof(Part)}");
            _state = 1;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"flight native: {e.Message}");
            _state = 2;
        }
        return _state == 1;
    }

    private static IntPtr Need(string name)
    {
        IntPtr p = MrpNative.Export(name);
        if (p == IntPtr.Zero) throw new InvalidOperationException($"export not found: {name}");
        return p;
    }
}
