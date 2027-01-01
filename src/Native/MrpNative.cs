using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MoreRolesPlus.Native;

// C++ の部品 (native/src) の読み込み口。部品は本体の DLL に埋め込んであり (別ファイルで配ると入れ忘れや片方だけの更新が起きる)、
// 最初に使う時に 1 回だけ cache へ書き出して読み、関数の番地を引いておく (DllImport の名前解決は端末で失敗すると呼ぶたびに例外になるので使わない)。
// 書き出す名前に中身のハッシュを入れるので、別の版の AU が同じ場所の部品を掴んでいても上書きで揉めない。
// 読めない時は mod ごと起動しない (Plugin.Load が最初に Loaded を見る)
internal static unsafe class MrpNative
{
    internal const int Abi = 57;
#if ANDROID
    private const string FileName = "libmrpnative.so";
#else
    private const string FileName = "MrpNative.dll";
#endif

    private static bool _tried;
    private static bool _loaded;
    private static IntPtr _lib;
    // 指紋を取らない部品 (3D の艦隊戦など) が自分で番地を引く口。読めていなければ 0
    internal static IntPtr Export(string name) => Loaded && NativeLibrary.TryGetExport(_lib, name, out var p) ? p : IntPtr.Zero;
    internal static string Status { get; private set; } = "not loaded";
    internal static bool Async = true; // 水の小刻みを作業スレッドで回す (指紋を取る間だけ止める)

    internal static delegate* unmanaged[Cdecl]<byte*, int, int, float, float, float, float, float, float, int, byte*, byte*, int, int, float, float, float, int, void> FloorRaw;
    internal static delegate* unmanaged[Cdecl]<byte*, int, ushort*, byte*, void> FloorBlur;
    internal static delegate* unmanaged[Cdecl]<byte*, byte*, int, int, float, float, float, float, float, float, int, byte*, byte*, int, int, float, float, float, void> FloorLips;
    internal static delegate* unmanaged[Cdecl]<int*, int*, int, int, int, int, float, float, float, float, byte*, int, int, float, float, float, int, byte*, byte*, int, float, float, byte*, void> WaterPixels;
    internal static delegate* unmanaged[Cdecl]<byte*, byte*, int, int, byte*, void> WaterSpreadFace;
    internal static delegate* unmanaged[Cdecl]<void*, int> WaterStep;
    internal static delegate* unmanaged[Cdecl]<void*, void> DamageStamp;
    internal static delegate* unmanaged[Cdecl]<void*, void> SolidCarve;
    internal static delegate* unmanaged[Cdecl]<void*, void> WaterFace;
    internal static delegate* unmanaged[Cdecl]<void*, void> PieceCells;
    internal static delegate* unmanaged[Cdecl]<void*, void> FallRay;
    internal static delegate* unmanaged[Cdecl]<void*, void> WaterCells;
    internal static delegate* unmanaged[Cdecl]<void*, void> LinkScan;
    internal static delegate* unmanaged[Cdecl]<void*, void> WaterRaw;
    internal static delegate* unmanaged[Cdecl]<void*, void> HullClip;
    internal static delegate* unmanaged[Cdecl]<void*, void> FoamDraw;
    internal static delegate* unmanaged[Cdecl]<void*, void> FoamCull;
    internal static delegate* unmanaged[Cdecl]<void*, void> DecompRegions;
    internal static delegate* unmanaged[Cdecl]<void*, void> DecompField;
    internal static delegate* unmanaged[Cdecl]<void*, void> FloorFlood;
    internal static delegate* unmanaged[Cdecl]<void*, void> FloorPatch;
    internal static delegate* unmanaged[Cdecl]<void*, void> FloorCutMoved;
    internal static delegate* unmanaged[Cdecl]<void*, void> LiftShape;
    internal static delegate* unmanaged[Cdecl]<void*, void> WaterFill;
    internal static delegate* unmanaged[Cdecl]<void*, void> FaceHeights;
    internal static delegate* unmanaged[Cdecl]<void*, void> FaceCutHoles;
    internal static delegate* unmanaged[Cdecl]<void*, void> FrontFill;
    internal static delegate* unmanaged[Cdecl]<void*, void> FallDraw;
    internal static delegate* unmanaged[Cdecl]<void*, void> FireStep;
    internal static delegate* unmanaged[Cdecl]<void*, void> SolidFlood;
    internal static delegate* unmanaged[Cdecl]<void*, void> SolidOutside;
    internal static delegate* unmanaged[Cdecl]<void*, void> WetFilter;
    internal static delegate* unmanaged[Cdecl]<void*, void> IslandCells;
    internal static delegate* unmanaged[Cdecl]<void*, void> WaterSpray;
    internal static delegate* unmanaged[Cdecl]<void*, void> WaveMove;  // 絵だけの波 (指紋は取らない)
    internal static delegate* unmanaged[Cdecl]<void*, float> WaveStep;
    internal static delegate* unmanaged[Cdecl]<void*, void> CineFrame;
    internal static delegate* unmanaged[Cdecl]<void*, void> CineLight;
    internal static delegate* unmanaged[Cdecl]<void*, void> CineWarp;
    internal static delegate* unmanaged[Cdecl]<void*, void> CinePlane;
    internal static delegate* unmanaged[Cdecl]<byte*, void*, void*> FilmOpen;
    internal static delegate* unmanaged[Cdecl]<void*, byte*, int, double*, int> FilmNext;
    internal static delegate* unmanaged[Cdecl]<void*, void> FilmClose;
    internal static delegate* unmanaged[Cdecl]<byte*, short*, int, int*, int*, int> FilmAudio;
    internal static delegate* unmanaged[Cdecl]<int, int, int> MicOpen;
    internal static delegate* unmanaged[Cdecl]<float*, int, int> MicRead;
    internal static delegate* unmanaged[Cdecl]<void> MicClose;
    internal static delegate* unmanaged[Cdecl]<int, int, void*> OpusEncOpen;
    internal static delegate* unmanaged[Cdecl]<void*, float*, int, byte*, int, int> OpusEnc;
    internal static delegate* unmanaged[Cdecl]<void*, void> OpusEncClose;
    internal static delegate* unmanaged[Cdecl]<int, void*> OpusDecOpen;
    internal static delegate* unmanaged[Cdecl]<void*, byte*, int, float*, int, int, int> OpusDec;
    internal static delegate* unmanaged[Cdecl]<void*, void> OpusDecClose;
    internal static delegate* unmanaged[Cdecl]<char*, int, int, int, int, int, int, int, int, void*> RecStartBuffer;
    internal static delegate* unmanaged[Cdecl]<void*, char*, int, int> RecClip;
    internal static delegate* unmanaged[Cdecl]<void*, int> RecClipState;
    internal static delegate* unmanaged[Cdecl]<void*, void> RecMark;
    internal static delegate* unmanaged[Cdecl]<byte*, int, int*, int> SfxInfo;
    internal static delegate* unmanaged[Cdecl]<byte*, int, float*, int, int, int> SfxUnpack; // 最後 = 戻す細かさ (Hz)
    internal static delegate* unmanaged[Cdecl]<char*, int, int, int, int, int, int, void*> RecStart;
    internal static delegate* unmanaged[Cdecl]<void*, void*, int, void> RecTexture;
    internal static delegate* unmanaged[Cdecl]<void*> RecRenderEvent;
    internal static delegate* unmanaged[Cdecl]<void*, float*, int, int, double*, void> RecAudio; // 音 (小数・本数ぶん交互)・長さ・本数・左の 2 乗の和を足す先
    internal static delegate* unmanaged[Cdecl]<void*, int*, void> RecInfo;
    internal static delegate* unmanaged[Cdecl]<void*, byte*, int, int> RecPeek;
    internal static delegate* unmanaged[Cdecl]<void*, int, int> RecStop;
    // 試合のリプレイの控え (match_replay.cpp)
    internal static delegate* unmanaged[Cdecl]<void*> MrNew;
    internal static delegate* unmanaged[Cdecl]<void*, void> MrFree;
    internal static delegate* unmanaged[Cdecl]<void*, float, int, int, int, int, float*, byte*, int> MrAdd; // 時刻・舞台・印・閉じた区画・人数・位置・状態
    internal static delegate* unmanaged[Cdecl]<void*, float> MrDuration;
    internal static delegate* unmanaged[Cdecl]<void*, float, int, float*, byte*, int*, int> MrAt;
    internal static delegate* unmanaged[Cdecl]<void*, float, int, byte*, void> MrFlags;
    internal static delegate* unmanaged[Cdecl]<void*, float, float> MrMeetEnd;
    internal static delegate* unmanaged[Cdecl]<void*, int, float*, int> MrArea;
    internal static delegate* unmanaged[Cdecl]<void*, float, float*, void> MrFightAdd;
    internal static delegate* unmanaged[Cdecl]<void*, float, float*, int> MrFightAt;
    internal static delegate* unmanaged[Cdecl]<byte*, int, int, void> MrPaint;
    // 床の地図を船の絵から決める (入出力は床マスクと同じ詰めたビット)
    internal static delegate* unmanaged[Cdecl]<int, int, double, byte*, byte*, byte*, byte*, byte*, byte*, byte*, byte*, int> FloorDecide;
    internal static delegate* unmanaged[Cdecl]<byte*, int, int, int, int, int, int, byte*, byte*, void> FloorChunkBits;
    internal static delegate* unmanaged[Cdecl]<byte*, int, int, float*, int, void> FloorFillPoly;
    internal static delegate* unmanaged[Cdecl]<byte*, int, int, double, int, int, double, byte*, void> FloorGridBits;

    // 部品が読めたか。偽なら Plugin.Load が mod ごと起動しない
    internal static bool Loaded
    {
        get
        {
            if (!_tried) Load();
            return _loaded;
        }
    }


    private static void Load()
    {
        _tried = true;
        try
        {
            using var stream = typeof(MrpNative).Assembly.GetManifestResourceStream("MoreRolesPlus.Native." + FileName);
            if (stream == null) { Status = $"not embedded {FileName}"; return; }
            var bytes = new byte[stream.Length];
            for (int n = 0; n < bytes.Length;)
            {
                int r = stream.Read(bytes, n, bytes.Length - n);
                if (r <= 0) { Status = $"short read {FileName}"; return; }
                n += r;
            }
            string name = Path.GetFileNameWithoutExtension(FileName) + "-" + Convert.ToHexString(SHA256.HashData(bytes), 0, 8).ToLowerInvariant() + Path.GetExtension(FileName);

            // 置き場は BepInEx の cache。書けない・読めない時は plugins、最後に OS の一時フォルダ
            string path = null;
            IntPtr lib = IntPtr.Zero;
            foreach (string dir in new[] { BepInEx.Paths.CachePath, BepInEx.Paths.PluginPath, Path.GetTempPath() })
            {
                path = Export(bytes, dir, name);
                if (path != null && NativeLibrary.TryLoad(path, out lib)) break;
                lib = IntPtr.Zero;
            }
            if (lib == IntPtr.Zero) { Status = $"load failed {name}"; return; }
            var abi = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(lib, "mrp_abi");
            int got = abi();
            if (got != Abi) { Status = $"abi {got} != {Abi} {path}"; return; }
            _lib = lib;
            Bind(false);
            _loaded = true;
            Status = $"ok abi={got} {path}";
        }
        catch (Exception e)
        {
            Status = $"error {e.GetType().Name}: {e.Message}";
        }
        finally
        {
            Plugin.Logger.LogInfo($"[native] {Status}");
        }
    }

    // 部品ごとの指紋 (native/src/digest.h の DigestId と同じ並び)
    internal static readonly string[] DigestNames =
    {
        "floorRaw", "floorBlur", "floorLips", "waterPixels", "waterSpreadFace", "waterStep",
        "damageStamp", "solidCarve", "waterFace", "pieceCells", "fallRay", "waterCells", "linkScan",
        "waterRaw", "hullClip", "foamDraw", "foamCull", "decompRegions", "decompField", "floorFlood",
        "floorPatch", "floorCutMoved", "liftShape", "waterFill", "faceHeights", "faceCutHoles",
        "frontFill", "fallDraw", "fireStep", "solidFlood", "solidOutside", "wetFilter", "islandCells",
        "waterSpray",
    };
    internal static bool Digest { get; private set; }
    private static bool _asyncBeforeDigest;

    // 指紋を取る間は同期で回す (作業スレッドに預けると 1 フレームに描く枚数がずれて呼ばれ方が変わる)
    internal static void SetDigest(bool on)
    {
        if (!Loaded || on == Digest) return;
        if (on) { _asyncBeforeDigest = Async; Async = false; }
        else Async = _asyncBeforeDigest;
        Digest = on;
        Bind(on);
    }

    internal static void DigestReset() => ((delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(_lib, "mrp_dg_reset"))();

    // 部品の呼び出しの記録 (native/src/capture.h)。指紋を取る版の中で書くので、開く前に SetDigest(true)。
    // perPart = 部品ごとに残す回数・every = 何回に 1 回残すか (0 = 最初の 4 回と 2 の累乗回目・水の刻みのように何千回も呼ばれる部品を間引く)
    internal static bool CaptureOpen(string path, int perPart, int every)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(path + "\0");
        fixed (byte* p = bytes)
            return ((delegate* unmanaged[Cdecl]<byte*, int, int, int>)NativeLibrary.GetExport(_lib, "mrp_cap_open"))(p, perPart, every) != 0;
    }

    // 閉じる。戻り = 書いた呼び出しの数 (開いていなければ -1・途中で閉じていれば -2)。dropped = 書けずに捨てた呼び出しの数
    internal static long CaptureClose(out long dropped)
    {
        long d = 0;
        long n = ((delegate* unmanaged[Cdecl]<long*, long>)NativeLibrary.GetExport(_lib, "mrp_cap_close"))(&d);
        dropped = d;
        return n;
    }

    // 部品ごとに 回数・入力・出力
    internal static ulong[] DigestRead()
    {
        var into = new ulong[DigestNames.Length * 3];
        fixed (ulong* p = into)
        {
            int n = ((delegate* unmanaged[Cdecl]<ulong*, int, int>)NativeLibrary.GetExport(_lib, "mrp_dg_read"))(p, DigestNames.Length);
            if (n != DigestNames.Length) throw new InvalidOperationException($"digest parts {n} != {DigestNames.Length}");
        }
        return into;
    }

    // 関数の番地を引く。dg = 指紋を取る版 (digest.h の mrp_dg_*・演出の部品は指紋を取らない)
    private static void Bind(bool dg)
    {
        FloorRaw = (delegate* unmanaged[Cdecl]<byte*, int, int, float, float, float, float, float, float, int, byte*, byte*, int, int, float, float, float, int, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "floor_raw");
        FloorBlur = (delegate* unmanaged[Cdecl]<byte*, int, ushort*, byte*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "floor_blur");
        FloorLips = (delegate* unmanaged[Cdecl]<byte*, byte*, int, int, float, float, float, float, float, float, int, byte*, byte*, int, int, float, float, float, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "floor_lips");
        WaterPixels = (delegate* unmanaged[Cdecl]<int*, int*, int, int, int, int, float, float, float, float, byte*, int, int, float, float, float, int, byte*, byte*, int, float, float, byte*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "water_pixels");
        WaterSpreadFace = (delegate* unmanaged[Cdecl]<byte*, byte*, int, int, byte*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "water_spread_face");
        WaterStep = (delegate* unmanaged[Cdecl]<void*, int>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "water_step");
        DamageStamp = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "damage_stamp");
        SolidCarve = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "solid_carve");
        WaterFace = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "water_face");
        PieceCells = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "piece_cells");
        FallRay = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "fall_ray");
        WaterCells = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "water_cells");
        LinkScan = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "link_scan");
        WaterRaw = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "water_raw");
        HullClip = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "hull_clip");
        FoamDraw = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "foam_draw");
        FoamCull = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "foam_cull");
        DecompRegions = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "decomp_regions");
        DecompField = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "decomp_field");
        FloorFlood = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "floor_flood");
        FloorPatch = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "floor_patch");
        FloorCutMoved = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "floor_cut_moved");
        LiftShape = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "lift_shape");
        WaterFill = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "water_fill");
        FaceHeights = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "face_heights");
        FaceCutHoles = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "face_cut_holes");
        FrontFill = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "front_fill");
        FallDraw = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "fall_draw");
        FireStep = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "fire_step");
        SolidFlood = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "solid_flood");
        SolidOutside = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "solid_outside");
        WetFilter = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "wet_filter");
        IslandCells = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "island_cells");
        WaterSpray = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, (dg ? "mrp_dg_" : "mrp_") + "water_spray");
        WaveMove = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_wave_move");
        WaveStep = (delegate* unmanaged[Cdecl]<void*, float>)NativeLibrary.GetExport(_lib, "mrp_wave_step");
        CineFrame = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_cine_frame");
        CineLight = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_cine_light");
        CineWarp = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_cine_warp");
        CinePlane = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_cine_plane");
        FilmOpen = (delegate* unmanaged[Cdecl]<byte*, void*, void*>)NativeLibrary.GetExport(_lib, "mrp_film_open");
        FilmNext = (delegate* unmanaged[Cdecl]<void*, byte*, int, double*, int>)NativeLibrary.GetExport(_lib, "mrp_film_next");
        FilmClose = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_film_close");
        FilmAudio = (delegate* unmanaged[Cdecl]<byte*, short*, int, int*, int*, int>)NativeLibrary.GetExport(_lib, "mrp_film_audio");
        MicOpen = (delegate* unmanaged[Cdecl]<int, int, int>)NativeLibrary.GetExport(_lib, "mrp_mic_open");
        MicRead = (delegate* unmanaged[Cdecl]<float*, int, int>)NativeLibrary.GetExport(_lib, "mrp_mic_read");
        MicClose = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(_lib, "mrp_mic_close");
        OpusEncOpen = (delegate* unmanaged[Cdecl]<int, int, void*>)NativeLibrary.GetExport(_lib, "mrp_opus_enc_open");
        OpusEnc = (delegate* unmanaged[Cdecl]<void*, float*, int, byte*, int, int>)NativeLibrary.GetExport(_lib, "mrp_opus_enc");
        OpusEncClose = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_opus_enc_close");
        OpusDecOpen = (delegate* unmanaged[Cdecl]<int, void*>)NativeLibrary.GetExport(_lib, "mrp_opus_dec_open");
        OpusDec = (delegate* unmanaged[Cdecl]<void*, byte*, int, float*, int, int, int>)NativeLibrary.GetExport(_lib, "mrp_opus_dec");
        OpusDecClose = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_opus_dec_close");
        RecStartBuffer = (delegate* unmanaged[Cdecl]<char*, int, int, int, int, int, int, int, int, void*>)NativeLibrary.GetExport(_lib, "mrp_rec_start_buffer");
        RecClip = (delegate* unmanaged[Cdecl]<void*, char*, int, int>)NativeLibrary.GetExport(_lib, "mrp_rec_clip");
        RecClipState = (delegate* unmanaged[Cdecl]<void*, int>)NativeLibrary.GetExport(_lib, "mrp_rec_clip_state");
        RecMark = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_rec_mark");
        SfxInfo = (delegate* unmanaged[Cdecl]<byte*, int, int*, int>)NativeLibrary.GetExport(_lib, "mrp_sfx_info");
        SfxUnpack = (delegate* unmanaged[Cdecl]<byte*, int, float*, int, int, int>)NativeLibrary.GetExport(_lib, "mrp_sfx_unpack_at");
        RecStart = (delegate* unmanaged[Cdecl]<char*, int, int, int, int, int, int, void*>)NativeLibrary.GetExport(_lib, "mrp_rec_start");
        RecTexture = (delegate* unmanaged[Cdecl]<void*, void*, int, void>)NativeLibrary.GetExport(_lib, "mrp_rec_texture");
        RecRenderEvent = (delegate* unmanaged[Cdecl]<void*>)NativeLibrary.GetExport(_lib, "mrp_rec_render_event");
        RecAudio = (delegate* unmanaged[Cdecl]<void*, float*, int, int, double*, void>)NativeLibrary.GetExport(_lib, "mrp_rec_audio");
        RecInfo = (delegate* unmanaged[Cdecl]<void*, int*, void>)NativeLibrary.GetExport(_lib, "mrp_rec_info");
        RecPeek = (delegate* unmanaged[Cdecl]<void*, byte*, int, int>)NativeLibrary.GetExport(_lib, "mrp_rec_peek");
        RecStop = (delegate* unmanaged[Cdecl]<void*, int, int>)NativeLibrary.GetExport(_lib, "mrp_rec_stop");
        MrNew = (delegate* unmanaged[Cdecl]<void*>)NativeLibrary.GetExport(_lib, "mrp_mr_new");
        MrFree = (delegate* unmanaged[Cdecl]<void*, void>)NativeLibrary.GetExport(_lib, "mrp_mr_free");
        MrAdd = (delegate* unmanaged[Cdecl]<void*, float, int, int, int, int, float*, byte*, int>)NativeLibrary.GetExport(_lib, "mrp_mr_add");
        MrDuration = (delegate* unmanaged[Cdecl]<void*, float>)NativeLibrary.GetExport(_lib, "mrp_mr_duration");
        MrAt = (delegate* unmanaged[Cdecl]<void*, float, int, float*, byte*, int*, int>)NativeLibrary.GetExport(_lib, "mrp_mr_at");
        MrFlags = (delegate* unmanaged[Cdecl]<void*, float, int, byte*, void>)NativeLibrary.GetExport(_lib, "mrp_mr_flags");
        MrMeetEnd = (delegate* unmanaged[Cdecl]<void*, float, float>)NativeLibrary.GetExport(_lib, "mrp_mr_meet_end");
        MrArea = (delegate* unmanaged[Cdecl]<void*, int, float*, int>)NativeLibrary.GetExport(_lib, "mrp_mr_area");
        MrFightAdd = (delegate* unmanaged[Cdecl]<void*, float, float*, void>)NativeLibrary.GetExport(_lib, "mrp_mr_fight_add");
        MrFightAt = (delegate* unmanaged[Cdecl]<void*, float, float*, int>)NativeLibrary.GetExport(_lib, "mrp_mr_fight_at");
        MrPaint = (delegate* unmanaged[Cdecl]<byte*, int, int, void>)NativeLibrary.GetExport(_lib, "mrp_mr_paint");
        FloorDecide = (delegate* unmanaged[Cdecl]<int, int, double, byte*, byte*, byte*, byte*, byte*, byte*, byte*, byte*, int>)NativeLibrary.GetExport(_lib, "mrp_floor_decide");
        FloorChunkBits = (delegate* unmanaged[Cdecl]<byte*, int, int, int, int, int, int, byte*, byte*, void>)NativeLibrary.GetExport(_lib, "mrp_floor_chunk_bits");
        FloorFillPoly = (delegate* unmanaged[Cdecl]<byte*, int, int, float*, int, void>)NativeLibrary.GetExport(_lib, "mrp_floor_fill_poly");
        FloorGridBits = (delegate* unmanaged[Cdecl]<byte*, int, int, double, int, int, double, byte*, void>)NativeLibrary.GetExport(_lib, "mrp_floor_grid_bits");
    }

#if !ANDROID
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
#endif

    // mod を起動しなかったことを本人に知らせる (PC は Windows の通知窓・Android はログだけ)
    internal static void ShowMissing()
    {
#if !ANDROID
        try
        {
            MessageBoxW(IntPtr.Zero,
                "C++ の部品を読み込めなかったので、More Roles Plus を起動しませんでした (本編はそのまま遊べます)。\n" +
                "ウイルス対策ソフトが BepInEx-MRP\\cache の MrpNative-*.dll を隔離していないか確認してください。\n\n" +
                "More Roles Plus was not started because its native component could not be loaded.\n\n" + Status,
                "More Roles Plus", 0x10 | 0x40000); // MB_ICONERROR | MB_TOPMOST
        }
        catch { }
#endif
    }

    // 中身が同じ物が既にあればそれを使い、無ければ一時名で書いてから置き換える (書きかけを読ませない)。
    // 同じ場所の古い版は消す (別の AU が掴んでいる物は消えないので残す)
    private static string Export(byte[] bytes, string dir, string name)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, name);
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            {
                string tmp = path + "." + Environment.ProcessId + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, path, true);
            }
            string prefix = Path.GetFileNameWithoutExtension(FileName) + "-";
            foreach (string old in Directory.GetFiles(dir, prefix + "*" + Path.GetExtension(FileName)))
            {
                if (Path.GetFileName(old) == name) continue;
                try { File.Delete(old); } catch { }
            }
            return path;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogWarning($"[native] cannot write under {dir}: {e.Message}");
            return null;
        }
    }
}
