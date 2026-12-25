using System;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Rendering;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の場面。本編の画面の上に遠近のカメラで宇宙を描き、入っている間は本編の HUD と歩く操作を預かる。
// 出る時 (自分で抜ける・会議・試合の終わり・船が消えた) は必ず全部を戻す。
// 計算は全部 C++ (FlightNative.Frame) で、C# はフレームに 1 回それを呼び、出てきた姿勢を Transform へ、弾の頂点をメッシュへ書くだけ。
// 物は本編のカメラに映らないよう層 30 に置き、さらに船から遠い場所 (Origin) の子にする
internal static unsafe class Arena
{
    internal const int Layer = 30;
    private const float OriginX = 20000f;
    private static readonly Vector3 Origin = new(OriginX, 0f, 0f);
    internal static Vector3 OriginPos => Origin;
    private const int MaxEvents = 128;

    internal static bool Active { get; private set; }
    private static int _exitFrame = -10;
    // 3D の場面がマウスとキーを使っている (出た直後のフレームも含む・Esc で出た同じ押下を本編のメニューが拾わないように)。
    // 役職や地形の入力はこれが真の間は読まない
    internal static bool TakesInput => Active || Time.frameCount - _exitFrame <= 1;
    internal static string Stats = "";
    // 確かめ用の視点 (yaw・pitch・距離・見る点 = 船の中の座標)。カメラは C++ が決める (炎や粒の板を同じカメラへ向けるため)
    internal static void SetView(float yaw, float pitch, float dist, float x, float y, float z)
    {
        if (_world == IntPtr.Zero) return;
        float* v = stackalloc float[6];
        v[0] = yaw; v[1] = pitch; v[2] = dist; v[3] = x; v[4] = y; v[5] = z;
        FlightNative.View(_world, v);
    }

    // 台本どおりの映像 (カメラと船の軌道の表を C++ が読んで動かす)。表は場面ごとに読み直す
    internal static bool CineLoad(byte[] data)
    {
        if (_world == IntPtr.Zero || data == null || data.Length == 0) return false;
        fixed (byte* p = data) return FlightNative.CineLoad(_world, p, data.Length) != 0;
    }
    // op: 0 = やめる / 1 = t から再生 / 2 = t で止めて見せ続ける / 3 = 止める・続ける。返り = 今の時刻 (負 = 流していない)
    internal static float CineCtl(int op, float t) => _world == IntPtr.Zero ? -1f : FlightNative.CineCtl(_world, op, t);
    internal static int CineLastEvent = -2;
    // 映像の間は照準を出さない
    internal static bool CineHideAim;

    // 映像の役者 (敵機) を船の枠へ出す。動かすのは軌道の表で、耐久は台本が壊すまで減らない大きさにする
    internal static bool CineSpawn(int slot, int model, Vector3 p, Quaternion q)
    {
        if (!Active || slot < 0 || slot >= FlightNative.MaxShips || slot == _local || SlotPid[slot] >= 0) return false;
        // 空いている枠にだけ出す (的や他の人の船が入っている枠は触らない)
        if (ShipT[slot] is not null || ModelBank.Get(model) == null) return false;
        Spawn(slot, model, p, q, 1e9f, model is ModelBank.Dropship or ModelBank.DropshipWreck ? 0 : 1); // 小さな船は味方 (噴射の色が敵の赤紫にならない)
        return true;
    }

    internal static void CineRemove(int slot, bool explode)
    {
        if (!Active || slot < 0 || slot >= FlightNative.MaxShips || slot == _local || ShipT[slot] is null) return;
        if (explode) Sink(slot);
        else FlightNative.Despawn(_world, slot);
        UnityEngine.Object.Destroy(ShipT[slot].gameObject);
        ShipT[slot] = null;
        ShipR[slot] = null;
    }

    // 映像の置き物 (幕・光の柱など)。枠ごとに 1 つ、初めて見せる時に作り、場面を出る時にまとめて消える
    // 鯨幕の布の揺れ: 大きさ・波の細かさ・合わせ目から揺れ切るまでの距離・速さ
    private static readonly Vector4 GateCloth = new(60f, 1f, 1100f, 2.5f);
    private static Material _clothMat;

    // 布として揺らす形のための材質 (揺れの値は材質に持たせる。描き手ごとの値の入れ物はベクトルを受けられない端末がある)
    private static Material ClothMat()
    {
        if (_clothMat) return _clothMat;
        _clothMat = new Material(MrpBundle.FlightMaterials[0]) { hideFlags = HideFlags.HideAndDontSave };
        _clothMat.EnableKeyword("MRP_CLOTH");
        _clothMat.SetVector(_clothId, GateCloth);
        _clothBurn = default;
        _clothPour = default;
        _clothDim = 1f;
        return _clothMat;
    }
    // 幕が焼け落ちていく: 焼け始めの高さ (形の縦)・焼け落ちた半径・ほつれる縁の幅 (0 = 焼けていない)
    private static Vector4 _clothBurn;
    internal static void CineClothBurn(float y, float r, float band)
    {
        if (!_clothMat) return;
        // 値が変わった時だけ材質へ書く (焼け始める前と焼け切った後は毎フレーム同じ値が来る)
        var v = new Vector4(y, r, band, 0f);
        if (v == _clothBurn) return;
        _clothBurn = v;
        _clothMat.SetVector(_clothBurnId, v);
    }
    // 幕が液から固まっていく: 垂れ始めてからの秒・固まり始める秒・垂れ始める高さ (形の縦)。高さ 0 = 液ではない (普段の布)
    private static Vector4 _clothPour;
    private static float _clothDim = 1f;
    private static readonly int _clothDimId = Shader.PropertyToID("_ClothDim");
    internal static void CineClothPour(float t, float set, float top, float dim = 1f)
    {
        if (!_clothMat) return;
        if (dim != _clothDim) { _clothDim = dim; _clothMat.SetFloat(_clothDimId, dim); }
        var v = top > 0f ? new Vector4(t, set, top, 1f) : default;
        if (v == _clothPour) return;
        _clothPour = v;
        _clothMat.SetVector(_clothPourId, v);
    }
    internal const int CineProps = 180;
    private static readonly Transform[] CinePropT = new Transform[CineProps];
    private static readonly bool[] CinePropOn = new bool[CineProps];
    // 光の柱を出している枠 (形の物を持たず、戦いの柱と同じ描き方へ毎フレーム渡す)
    private static readonly bool[] CinePropBeam = new bool[CineProps];
    // 柱の枠を使っている置き物の番号 (-1 = 空き)。枠が埋まっている間に出た柱は描かない
    private static readonly int[] BeamOwner = MakeBeamOwner();
    private static int[] MakeBeamOwner() { var a = new int[FlightNative.MaxFreeBeams]; for (int i = 0; i < a.Length; i++) a[i] = -1; return a; }
    private static int BeamSlot(int h, bool take)
    {
        int free = -1;
        for (int i = 0; i < BeamOwner.Length; i++)
        {
            if (BeamOwner[i] == h) return i;
            if (BeamOwner[i] < 0 && free < 0) free = i;
        }
        if (take && free >= 0) BeamOwner[free] = h;
        return take ? free : -1;
    }

    internal static void CinePropSet(int h, int model, bool vis, Vector3 p, Quaternion q, Vector3 s)
    {
        if (!Active || !_root || h < 0 || h >= CineProps) return;
        if (model == ModelBank.Pillar)
        {
            // 置き物の縦の軸が柱の向き・縦の大きさが長さ・横の大きさが太さ
            if (!vis) { CinePropHide(h); return; }
            float* bp = stackalloc float[3] { p.x, p.y, p.z };
            float* bd = stackalloc float[3] { 2f * (q.x * q.y - q.w * q.z), 1f - 2f * (q.x * q.x + q.z * q.z), 2f * (q.y * q.z + q.w * q.x) };
            int slot = BeamSlot(h, true);
            if (slot < 0) return;
            FlightNative.FreeBeam(_world, slot, bp, bd, s.y, s.x);
            CinePropBeam[h] = true;
            return;
        }
        var t = CinePropT[h];
        if (t is null)
        {
            if (!vis) return;
            var m = ModelBank.GetProp(model);
            if (m == null) return;
            var go = CineObject("MrpFlightCineProp" + h, m.Mesh,
                model == ModelBank.Gate ? ClothMat() : model == ModelBank.GateView ? MrpBundle.FlightMaterials[12] : model == ModelBank.GateCity ? MrpBundle.FlightMaterials[13] : MrpBundle.FlightMaterials[0]);
            CinePropT[h] = t = go.transform;
            CinePropOn[h] = true;
        }
        if (CinePropOn[h] != vis) { CinePropOn[h] = vis; t.gameObject.SetActive(vis); }
        if (!vis) return;
        t.localPosition = p;
        t.localRotation = q;
        t.localScale = s;
    }

    // 船の形の材質で描く物を場面の親の下に置く
    private static GameObject CineObject(string name, Mesh mesh, Material mat)
    {
        var go = new GameObject(name) { layer = Layer };
        go.transform.SetParent(_root.transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        _mpb.SetFloat(_shieldId, 0f);
        _mpb.SetFloat(_partBaseId, -1f);
        _mpb.SetFloat(_scarBaseId, -1f);
        _mpb.SetFloat(_dentBaseId, -1f);
        _mpb.SetFloat(_mirageId, 0f);
        _mpb.SetFloat(_riteId, 0f);
        mr.SetPropertyBlock(_mpb);
        return go;
    }

    // 映像の根の網を置く (場面が無ければ null)
    internal static GameObject CineRoot(Mesh mesh) => Active && _root ? CineObject("MrpFlightCineRoot", mesh, MrpBundle.FlightMaterials[0]) : null;

    internal static void CinePropHide(int h)
    {
        if (h < 0 || h >= CineProps) return;
        if (CinePropBeam[h])
        {
            CinePropBeam[h] = false;
            int slot = BeamSlot(h, false);
            if (slot < 0) return;
            BeamOwner[slot] = -1;
            if (_world != IntPtr.Zero) FlightNative.FreeBeam(_world, slot, null, null, 0f, 0f);
            return;
        }
        if (CinePropT[h] is null || !CinePropOn[h]) return;
        CinePropOn[h] = false;
        CinePropT[h].gameObject.SetActive(false);
    }

    // 場面を出た (置き物は場面の親ごと消える)
    // 映像の間だけ果てまで描く (宇宙いっぱいに張った幕は、端が画素より小さくなる遠さまで延びている)
    private const float FarBattle = 6000f, FarCine = 4.0e6f;
    internal static void CineFar(bool on)
    {
        if (_cam) _cam.farClipPlane = on ? FarCine : FarBattle;
    }

    internal static void CinePropForget()
    {
        for (int i = 0; i < CineProps; i++)
        {
            CinePropT[i] = null; CinePropOn[i] = false; CinePropBeam[i] = false;
        }
        for (int i = 0; i < BeamOwner.Length; i++)
        {
            if (BeamOwner[i] >= 0 && _world != IntPtr.Zero) FlightNative.FreeBeam(_world, i, null, null, 0f, 0f);
            BeamOwner[i] = -1;
        }
    }

    // 映像: 化物の描く姿だけを動かす (シムの中の体は巣に根を張ったまま)。退く向き = 場面の奥 (+z)
    private static bool _trunkHid;
    private static void CineBody(float* o, int k)
    {
        // 霧か幕の向こうへ退ききった後は描かない
        if (FlightCine.BodyGone)
        {
            // 体の出していた花粉や煙も、ここで絶える
            if (o[7] > 0.5f) FlightNative.Despawn(_world, k);
            o[7] = 0f;
            return;
        }
        o[1] += FlightCine.BodyUp;
        o[2] += FlightCine.BodyBack;
        // 世界の縦の軸で回す: (0, s, 0, c) × 今の向き
        float h = FlightCine.BodyYaw * (MathF.PI / 360f), s = MathF.Sin(h), c = MathF.Cos(h);
        float x = o[3], y = o[4], z = o[5], w = o[6];
        o[3] = c * x + s * z; o[4] = c * y + s * w; o[5] = c * z - s * x; o[6] = c * w - s * y;
        FlightCine.BodyDrawn(o[0], o[1], o[2], o[3], o[4], o[5], o[6]);
    }

    // 映像の弾 (見た目だけ・傷は付けない)。owner < 0 = 自分の船
    // 映像: 根が路面を割る所 (剥がれた舗装の塊と土煙・見た目だけ)
    internal static void CineRip(float px, float py, float pz, float dx, float dy, float dz, float k)
    {
        if (!Active || _world == IntPtr.Zero) return;
        float* pp = stackalloc float[3] { px, py, pz };
        float* dd = stackalloc float[3] { dx, dy, dz };
        FlightNative.GroundRip(_world, pp, dd, k);
    }

    // 太い根が船体を締める: 火花と剥がれた欠片
    internal static void CineGrip(float px, float py, float pz, float dx, float dy, float dz, float k)
    {
        if (!Active || _world == IntPtr.Zero) return;
        float* pp = stackalloc float[3] { px, py, pz };
        float* dd = stackalloc float[3] { dx, dy, dz };
        FlightNative.HullGrip(_world, pp, dd, k);
    }

    internal static void CineBolt(int owner, Vector3 p, Vector3 v, float life)
    {
        if (!Active) return;
        float* pp = stackalloc float[3] { p.x, p.y, p.z };
        float* vv = stackalloc float[3] { v.x, v.y, v.z };
        FlightNative.Bolt(_world, owner < 0 ? _local : owner, pp, vv, life, 0f);
    }

    private static IntPtr _world;
    internal static IntPtr World => _world;
    private static GameObject _root;
    private static Camera _cam;
    private static Transform _camT, _skyT, _ret1, _ret2, _gaugeBack, _gaugeFill, _coolBack, _coolFill, _foeMark, _pressBack, _pressFill, _pressTick1, _pressTick2;
    private static SpriteRenderer _pressFillR;
    private static int _pressStage = -2; // 押した長さの棒: -1 隠す / 0 噛む / 1 柱 / 2 薙ぎ払い
    private static SpriteRenderer _gaugeFillR, _coolFillR, _ret1R, _ret2R;
    private static bool _foeShown; // 化物の人の画面で、相手の船に付ける印を出しているか
    private static int _retTint, _coolState = -1; // 照準の色 (RetColors の添字)・柱の待ちの棒 (-1 隠す / 0 待ち / 1 出せる)
    private static int _gaugeState = -1; // 大技のゲージの見た目: -1 隠す / 0 溜めている / 1 満ちた
    private static MeshRenderer _skyR;
    private static readonly Transform[] ShipT = new Transform[FlightNative.MaxShips];
    private static readonly MeshRenderer[] ShipR = new MeshRenderer[FlightNative.MaxShips];
    // シールドの光 (スケルドだけ・0 = 消えている・1 = 点いている)。ShipTasks.ShieldOn へ寄せる
    private static readonly float[] Shield = new float[FlightNative.MaxShips];
    private static int _shieldId;
    // 化物の周りの棺の高まり (0..1): 技 (光の柱) の値が立つと一気に上がり、収まるとゆっくり戻る。
    // 柱の値は全員の画面に届いている (自分の化物 = Monster.Tongue・ほかの人の化物 = RemoteMonster) ので、棺は誰の画面でも同じ時に開く。
    // 技の無い間も時々ひとりでに半ばまで高まる (各自の時計・見た目だけ)
    private static readonly float[] Rite = new float[FlightNative.MaxShips];
    private static readonly float[] RiteBeam = new float[FlightNative.MaxShips];
    private static readonly float[] RiteNext = new float[FlightNative.MaxShips];
    private static readonly float[] RiteRaw = new float[FlightNative.MaxShips];
    private static readonly float[] RiteBeamAt = new float[FlightNative.MaxShips];
    private static int _riteId;
    private static int _clothId, _clothBurnId, _clothPourId;
    private static readonly float[] Hp = new float[FlightNative.MaxShips];
    private static readonly int[] ShipModel = new int[FlightNative.MaxShips];
    private static MaterialPropertyBlock _mpb;
    private static Mesh _boltMesh, _fxMesh;
    private static byte* _boltBuf, _fxBuf;
    private static int _fxPrev;
    private static float* _shipOut, _camOut, _hud;
    private static FlightNative.Event* _ev;
    private static int _boltPrev, _shipN, _local, _hits, _kills, _grazes, _bigShots;
    private static float _fov, _statT, _retNear = 60f, _retFar = 120f;
    private static int _idleFrames;
    private static float FxClamp01(float v) => v < 0 ? 0 : (v > 1 ? 1 : v);
    private static bool _hudHidden;
    private static bool _hudWaitLogged;
    private static int _partBaseId, _partsId;
    // 動く部品の姿 (C++ がこの il2cpp の配列の中身へ直接書き、フレームに 1 回シェーダの global の配列へ渡す)
    private static Il2CppStructArray<Vector4> _partArr;
    private static float* _partPtr;
    // 一瞬だけ照らす光 (砲口の閃光・当たり・爆発)。部品と同じく C++ が中身へ直接書く
    private static Il2CppStructArray<Vector4> _lightArr;
    private static float* _lightPtr;
    private static Il2CppStructArray<Vector4> _scarArr;
    private static float* _scarPtr;
    private static int _scarsId, _scarBaseId, _mirageId;
    // ぶつかったへこみ (船ごと) と壁のひび (街に 1 組)。C++ が変わった時だけ書き換え、シェーダへ渡す
    private static Il2CppStructArray<Vector4> _dentArr, _crackArr;
    private static float* _dentPtr, _crackPtr;
    private static int _dentsId, _dentBaseId, _cracksId, _crackNId, _detailId;
    private static int _lightsId;

    // 確かめ用: 自分の船 (スケルド) と的の船を n 隻出して入る
    // 戦う場所: 0 = 宇宙・1 = 夜の街 (飛ぶ範囲の下に街が広がる)
    internal static int Stage = 1;

    // 通信: 船の番号 → 操縦している人の PlayerId (-1 = 自分か的)。番号は端末ごとに違う
    private static readonly int[] SlotPid = MakeSlotPid();
    private static int[] MakeSlotPid() { var a = new int[FlightNative.MaxShips]; for (int i = 0; i < a.Length; i++) a[i] = -1; return a; }
    // 自分の船の形とチーム (確かめ用の flight as で替える)
    internal static int LocalModel, LocalTeam;
    private static double _respawnAt = -1;
    internal static float MaxHp(int model) => Battle.Fighting ? Battle.MaxHp(model) : model == 0 ? 100f : 160f;
    internal static float LocalHp => Active ? Hp[_local] : 0f;

    internal static string Enter(int targets)
    {
        if (Active) return "already";
        OuterCity.Stop(); // 街は 1 つしか持てない
        CityLens.Close(null); // ロビーの格納庫の下の街
        Fx.MapMelt.ReleaseCity();
        if (!FlightNative.Ready()) return "native not ready";
        if (!MrpBundle.FlightReady || !MrpBundle.FlightMaterials[0]) return "materials not loaded";
        var skeld = ModelBank.Get(0);
        var dummy = ModelBank.Get(1);
        if (skeld == null || dummy == null) return "models not loaded";

        _world = FlightNative.Create((uint)Environment.TickCount);
        _detailId = Shader.PropertyToID("_MrpFltDetail");
        if (_world == IntPtr.Zero) return "create failed";
        FlightQuality.Enter();
        ApplyQuality();
        bool city = Stage >= 1 && MrpBundle.FlightMaterials[4] && MrpBundle.FlightMaterials[6];
        FlightParams.Values[FlightParams.Find("floorY")] = city ? FlightCity.FloorY : -1e6f;
        FlightParams.Values[FlightParams.Find("floorMargin")] = city ? FlightCity.FloorMargin : 70f;
        FlightParams.Values[FlightParams.Find("groundY")] = city ? FlightCity.Ground : -1e6f;
        FlightParams.Values[FlightParams.Find("dustRed")] = city ? 1f : 0f;
        FlightParams.Values[FlightParams.Find("enemyWarm")] = city ? 1f : 0f;
        FlightParams.Values[FlightParams.Find("dustAlpha")] = city ? FlightCity.DustAlpha : 0.8f;
        FlightWire.RefreshHz();
        FlightParams.Values[FlightParams.Find("interpDelay")] = FlightWire.InterpDelay;
        FlightView.Apply();
        PushParams();
        ShipTasks.Begin();
        Register(0, skeld);
        Register(1, dummy);
        var drone = ModelBank.Get(ModelBank.Drone);
        if (drone != null) Register(ModelBank.Drone, drone);
        // 映像の小さな船 (乗り込んでスケルドまで逃げる映像だけが出す)
        if (Battle.Voyaging)
            foreach (int m in new[] { ModelBank.Dropship, ModelBank.DropshipWreck })
            {
                var ds = ModelBank.Get(m);
                if (ds != null) Register(m, ds);
            }
        Alloc();
        Build();
        if (city && !FlightCity.Build(_root.transform, Layer, 20261118u, _world, Stage == 2)) city = false;
        ApplyStage(city);
        FlightPost.Begin(_cam);

        _shipN = 0;
        _local = 0;
        for (int i = 0; i < SlotPid.Length; i++) SlotPid[i] = -1;
        if (LocalModel < 0 || LocalModel >= ModelBank.Piloted) LocalModel = 0;
        Spawn(0, LocalModel, LocalSpawnPos, LocalSpawnRot, MaxHp(LocalModel), LocalTeam);
        _respawnAt = -1;
        FlightWire.OnEnter();
        FlightWire.NoteSpawn();
        var rnd = new System.Random(Environment.TickCount);
        for (int i = 0; i < targets && i + 1 < FlightNative.MaxShips; i++)
        {
            // 的はこちらへ向かって来る列 (正面から撃てば当たる)
            var p = i == 0 ? TargetAt ?? new Vector3(0, 0, 200) : new Vector3((float)(rnd.NextDouble() - 0.5) * 40, (float)(rnd.NextDouble() - 0.5) * 20, 200 + i * 160);
            Spawn(i + 1, 1, p, Quaternion.Euler(0, 180f, 0), 160);
        }
        HideHud(true);
        Active = true;
        _hits = _kills = _grazes = _bigShots = 0;
        Plugin.Logger.LogInfo($"flight: enter targets={targets}");
        MrpBundle.WantBossSkin(1, true);
        return "ok";
    }

    // 入る途中で失敗した時にも呼ぶので、Active に関わらず作った物を全部片付ける (何度呼んでもよい)
    internal static void Exit()
    {
        bool was = Active;
        Active = false;
        if (was) _exitFrame = Time.frameCount;
        if (was) FlightWire.OnExit();
        FlightQuality.Exit(was);
        BattleRewind.ArenaExit();
        Rites.Reset();
        Bloom.Reset();
        Lunge.OnArenaExit();
        Awaken.Stop();
        FlightCine.Reset();
        Spar.OnArenaExit();
        FlightTouch.Reset();
        FlightGear.Reset();
        for (int i = 0; i < SlotPid.Length; i++) SlotPid[i] = -1;
        _respawnAt = -1;
        FlightPost.End();
        MrpBundle.WantBossSkin(1, false);
        _bossHidden = false;
        Shader.SetGlobalVector(_bossId, Vector4.zero);
        Shader.SetGlobalVector(_chargeId, Vector4.zero);
        _chargeC = _chargeE = 0f; _chargeSentC = _chargeSentE = -1f;
        if (_root) UnityEngine.Object.Destroy(_root);
        _root = null;
        if (_clothMat) UnityEngine.Object.Destroy(_clothMat);
        _clothMat = null;
        if (_boltMesh) UnityEngine.Object.Destroy(_boltMesh);
        _boltMesh = null;
        if (_fxMesh) UnityEngine.Object.Destroy(_fxMesh);
        _fxMesh = null;
        MonsterWeather.Reset(_world);
        FlightCity.Unlend(_world);
        if (_world != IntPtr.Zero) FlightNative.Destroy(_world);
        _world = IntPtr.Zero;
        FlightCity.Clear();
        _holdOn = false;
        Free();
        HideHud(false);
        _hudWaitLogged = false;
        for (int k = 0; k < ShipT.Length; k++) { ShipT[k] = null; ShipR[k] = null; }
        _shipN = 0;
        FlightSound.Stop();
        Array.Fill(PassDist, -1f);
        Array.Clear(PassClosing);
        Array.Clear(PassWait);
        MonsterFx.Reset();
        // 確かめ用の巣 (flight nest) で決めた値を残さない (戦いは入るたびに決め直し、出る時に Battle が戻す)
        if (!Battle.Active) { MonsterScale = 1f; MonsterAnchored = false; SpawnAt = null; SpawnRot = null; }
        if (was) Plugin.Logger.LogInfo("flight: exit");
    }

    // 確かめ用: 的 1 から自分の船へ、横に side だけずれて抜ける弾を撃つ (間に合う距離から・回避の確かめ)
    internal static bool DebugShoot(float side)
    {
        if (!Active || _world == IntPtr.Zero) return false;
        float* o = stackalloc float[10];
        FlightNative.Get(_world, _local, o);
        var p = new Vector3(o[0], o[1], o[2]);
        var v = new Vector3(o[3], o[4], o[5]);
        var q = new Quaternion(o[6], o[7], o[8], o[9]);
        Vector3 fwd = q * Vector3.forward, right = q * Vector3.right;
        float bs = FlightParams.Values[FlightParams.Find("boltSpeed")];
        // 船と同じ速さで流れる弾にすると、船から見て真っすぐ後ろへ抜ける (横のずれ = side)
        var from = p + fwd * 160f + right * side;
        var vel = v - fwd * bs;
        float* pp = stackalloc float[3] { from.x, from.y, from.z };
        float* vv = stackalloc float[3] { vel.x, vel.y, vel.z };
        FlightNative.Bolt(_world, _shipN > 1 ? 1 : 0, pp, vv, 1.5f, FlightParams.Values[FlightParams.Find("boltDamage")]);
        return true;
    }

    // 確かめ用: 的 1 を自分の真後ろ (dist) へ置き直し、同じ向きで追わせる
    internal static bool DebugTail(float dist)
    {
        if (!Active || _world == IntPtr.Zero || _shipN < 2) return false;
        float* o = stackalloc float[10];
        FlightNative.Get(_world, _local, o);
        var p = new Vector3(o[0], o[1], o[2]);
        var q = new Quaternion(o[6], o[7], o[8], o[9]);
        float* pp = stackalloc float[3];
        var at = p - q * Vector3.forward * dist;
        pp[0] = at.x; pp[1] = at.y; pp[2] = at.z;
        float* qq = stackalloc float[4] { q.x, q.y, q.z, q.w };
        NativeSpawn(1, ShipModel[1], 1, 0, pp, qq, Hp[1] > 0 ? Hp[1] : 160f);
        return true;
    }

    // 確かめ用: 自分の船を (x, y, z) に向き (yaw・pitch 度) で置き直す
    internal static bool DebugPlace(Vector3 p, float yaw, float pitch)
    {
        if (!Active || _world == IntPtr.Zero) return false;
        // 絵の物 (GameObject) は今の物を使い続け、シムの船だけを置き直す
        var q = Quaternion.Euler(pitch, yaw, 0f);
        float* pp = stackalloc float[3] { p.x, p.y, p.z };
        float* qq = stackalloc float[4] { q.x, q.y, q.z, q.w };
        NativeSpawn(_local, LocalModel, LocalTeam, 0, pp, qq, MaxHp(LocalModel));
        Hp[_local] = MaxHp(LocalModel);
        return true;
    }

    // 確かめ用: 自分の船を毎フレーム同じ所へ置き直す (止めたカメラで街を撮る)
    private static bool _holdOn;
    private static Vector3 _holdP;
    private static float _holdYaw, _holdPitch, _holdFireCd;

    internal static void DebugHold(bool on, Vector3 p, float yaw, float pitch)
    {
        _holdOn = on; _holdP = p; _holdYaw = yaw; _holdPitch = pitch;
    }

    // 映像: 見ている人の船が内側から弾ける (大きな破片が燃えながら散り、爆発の火の玉と煙・船の形と噴射は消える)。場面を出る時に船ごと片付く
    internal static bool CineBurstLocal(float power)
    {
        if (!Active || _world == IntPtr.Zero || ShipT[_local] is null) return false;
        float* so = _shipOut + _local * 8;
        FlightNative.Wreck(_world, _local);
        FlightNative.Explode(_world, so, power);
        FlightSound.Boom(power, 0f, so[0], so[1], so[2]);
        // 噴射の炎と光も消す (戦いで自分の船が落ちた時と同じく、船を場面から外す)
        FlightNative.Despawn(_world, _local);
        ShipT[_local].gameObject.SetActive(false);
        return true;
    }

    internal static bool DebugExplode()
    {
        if (!Active || _world == IntPtr.Zero) return false;
        float* so = _shipOut + _local * 8;
        var q = new Quaternion(so[3], so[4], so[5], so[6]);
        var p = new Vector3(so[0], so[1], so[2]) + q * new Vector3(0f, 0f, 90f);
        float* pp = stackalloc float[3] { p.x, p.y, p.z };
        FlightNative.Explode(_world, pp, 1.4f);
        return true;
    }

    // 化物の光の色・届く半径・霞の散乱・照り・照らす強さ (入る時と確かめ用の上書きの時)。大きさは化物の描く倍率に合わせる
    internal static Vector4 BossFx = new(0.2f, 90f, 1f, 0.8f);
    internal static Vector4 BossColor = new(1f, 0.5f, 0.58f, 420f);
    private static readonly int _bossId = Shader.PropertyToID("_MrpFltBoss");
    private static bool _cityStage;
    private static readonly int _cruiseIdx = FlightParams.Find("cruise");

    internal static void BossLook()
    {
        float k = DrawScale(1);
        FlightPost.BossScale = k;
        Shader.SetGlobalVector("_MrpFltBossCol", new Vector4(BossColor.x, BossColor.y, BossColor.z, BossColor.w * k));
        // 宇宙には光を散らす霞が無いので、散乱は夜の街だけ
        Shader.SetGlobalVector("_MrpFltBossFx", new Vector4(_cityStage ? BossFx.x : 0f, BossFx.y * k, BossFx.z, BossFx.w));
    }

    // 確かめ用: 画面の仕上げを作り直す (入切・描く解像度を変えた時)
    internal static void RebuildPost()
    {
        if (!Active || !_cam) return;
        FlightPost.End();
        FlightPost.Begin(_cam);
    }

    // 見え方の設定を変えた時: 枠線と中央の印を作り直す
    internal static void RefreshGuide()
    {
        if (Active && _cam) FlightView.BuildGuide(_cam, Layer, _fov);
    }

    internal static void PushParams()
    {
        if (_world == IntPtr.Zero) return;
        fixed (float* v = FlightParams.Values) FlightNative.Params(_world, v, FlightParams.Values.Length);
    }

    private static void Register(int id, ModelBank.Model m)
    {
        fixed (FlightNative.Sphere* s = m.Spheres)
        fixed (FlightNative.Marker* k = m.Markers)
            FlightNative.Model(_world, id, s, m.Spheres.Length, k, m.Markers.Length);
        if (m.Parts.Length > 0)
            fixed (FlightNative.Part* pp = m.Parts)
            fixed (int* mp = m.MarkerPart)
                FlightNative.Parts(_world, id, pp, m.Parts.Length, mp, m.MarkerPart.Length);
        float k2 = DrawScale(id);
        if (k2 != 1f) FlightNative.ModelScale(_world, id, k2);
    }

    // 形 id を描く大きさの倍率 (当たりと印は C++ が同じ倍率で持つ)
    // 戦いの間は 3D の外にいる人 (ホストが技や当たりを確かめる) も戦いの倍率で数える
    internal static float DrawScale(int model) => model == 1 ? (Battle.Active ? Battle.MonsterScale : MonsterScale) : 1f;

    private static void Spawn(int idx, int model, Vector3 p, Quaternion q, float hp, int team = -1, bool remote = false)
    {
        float* pp = stackalloc float[3] { p.x, p.y, p.z };
        float* qq = stackalloc float[4] { q.x, q.y, q.z, q.w };
        NativeSpawn(idx, model, team >= 0 ? team : (model == 0 ? 0 : 1), remote ? 1 : 0, pp, qq, hp);
        Hp[idx] = hp;
        ShipModel[idx] = model;
        if (idx >= _shipN) _shipN = idx + 1;
        var go = new GameObject("MrpFlightShip" + idx) { layer = Layer };
        go.transform.SetParent(_root.transform, false);
        go.AddComponent<MeshFilter>().sharedMesh = ModelBank.Get(model).Mesh;
        var mr = go.AddComponent<MeshRenderer>();
        // 化物は 2 つ目の材質で同じ形をもう 1 度描き、姿をかげろうのように揺らがせる
        if (model == 1 && MrpBundle.FlightMaterials[9])
        {
            var mats = new Il2CppReferenceArray<Material>((long)2);
            mats[0] = MrpBundle.FlightMaterials[0];
            mats[1] = MrpBundle.FlightMaterials[9];
            mr.sharedMaterials = mats;
        }
        else mr.sharedMaterial = MrpBundle.FlightMaterials[0];
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        float ds = DrawScale(model);
        if (ds != 1f) go.transform.localScale = new Vector3(ds, ds, ds);
        ShipT[idx] = go.transform;
        ShipR[idx] = mr;
        // 化物の肌の地図を付け終えるまでは描かない (付く前は真っ白な花が 0.2 秒ほど見える)
        if (model == 1 && !MrpBundle.BossSkinSettled) { mr.enabled = false; _bossHidden = true; }
        Shield[idx] = model == 0 && ShipTasks.ShieldOn ? 1f : 0f;
        Rite[idx] = RiteRaw[idx] = RiteBeam[idx] = 0;
        RiteNext[idx] = Time.time + 8f + idx * 1.7f;
        SetBlock(idx);
    }

    private static void Alloc()
    {
        _boltBuf = (byte*)NativeMemory.AllocZeroed((nuint)(FlightNative.MaxBolts * 4 * FlightNative.BoltStride));
        _fxBuf = (byte*)NativeMemory.AllocZeroed((nuint)(FlightNative.MaxFx * 4 * FlightNative.BoltStride));
        _fxPrev = 0;
        _shipOut = (float*)NativeMemory.AllocZeroed((nuint)(FlightNative.MaxShips * 8 * 4));
        _camOut = (float*)NativeMemory.AllocZeroed(8 * 4);
        _hud = (float*)NativeMemory.AllocZeroed(11 * 4);
        _ev = (FlightNative.Event*)NativeMemory.AllocZeroed((nuint)(MaxEvents * sizeof(FlightNative.Event)));
        _boltPrev = 0;
    }

    private static void Free()
    {
        NativeMemory.Free(_boltBuf); _boltBuf = null;
        NativeMemory.Free(_fxBuf); _fxBuf = null;
        NativeMemory.Free(_shipOut); _shipOut = null;
        NativeMemory.Free(_camOut); _camOut = null;
        NativeMemory.Free(_hud); _hud = null;
        NativeMemory.Free(_ev); _ev = null;
    }

    private static void Build()
    {
        _root = new GameObject("MrpFlightArena") { layer = Layer };
        _root.transform.position = Origin;
        _shieldId = Shader.PropertyToID("_Shield");
        _partBaseId = Shader.PropertyToID("_PartBase");
        _partsId = Shader.PropertyToID("_MrpFltParts");
        _lightsId = Shader.PropertyToID("_MrpFltLights");
        _scarsId = Shader.PropertyToID("_MrpFltScars");
        _scarBaseId = Shader.PropertyToID("_ScarBase");
        _mirageId = Shader.PropertyToID("_Mirage");
        _riteId = Shader.PropertyToID("_Rite");
        _clothId = Shader.PropertyToID("_Cloth");
        _clothBurnId = Shader.PropertyToID("_ClothBurn");
        _clothPourId = Shader.PropertyToID("_ClothPour");
        _riteActId = Shader.PropertyToID("_RiteAct");
        _riteGo = null; _riteR = null; _riteShown = 0; _riteAct = default;
        if (_monsterWide) { var mm = ModelBank.Get(1); if (mm != null && mm.Mesh) mm.Mesh.bounds = mm.Rest; }
        _monsterWide = false;
        Shader.SetGlobalVector(_riteActId, Vector4.zero);
        _dentsId = Shader.PropertyToID("_MrpFltDents");
        _dentBaseId = Shader.PropertyToID("_DentBase");
        _cracksId = Shader.PropertyToID("_MrpCityCracks");
        _crackNId = Shader.PropertyToID("_MrpCityCrackN");
        Shader.SetGlobalVector(Shader.PropertyToID("_MrpFltOrg"), new Vector4(OriginX, 0f, 0f, 0f));
        _mpb ??= new MaterialPropertyBlock();
        PartArray();

        var camGo = new GameObject("MrpFlightCam") { layer = Layer };
        camGo.transform.SetParent(_root.transform, false);
        _cam = camGo.AddComponent<Camera>();
        _cam.cullingMask = 1 << Layer;
        _cam.clearFlags = CameraClearFlags.SolidColor;
        _cam.backgroundColor = Color.black;
        _cam.orthographic = false;
        _cam.nearClipPlane = 0.5f;
        _cam.farClipPlane = FarBattle;
        _cam.fieldOfView = _fov = FlightParams.Values[FlightParams.Find("fov")];
        var main = Camera.main;
        _cam.depth = (main ? main.depth : 0) + 10;
        _camT = camGo.transform;
        FlightView.BuildGuide(_cam, Layer, _fov);

        // 宇宙の背景 = カメラと一緒に動く内向きの球
        var sky = new GameObject("MrpFlightSky") { layer = Layer };
        sky.transform.SetParent(_root.transform, false);
        sky.transform.localScale = Vector3.one * 4000f;
        sky.AddComponent<MeshFilter>().sharedMesh = SkyMesh();
        var smr = sky.AddComponent<MeshRenderer>();
        smr.sharedMaterial = MrpBundle.FlightMaterials[2];
        _skyR = smr;
        smr.shadowCastingMode = ShadowCastingMode.Off;
        _skyT = sky.transform;

        // 光弾 = 1 枚の動的メッシュ (C++ が頂点を書く)
        var bolt = new GameObject("MrpFlightBolts") { layer = Layer };
        bolt.transform.SetParent(_root.transform, false);
        _boltMesh = BoltMesh();
        bolt.AddComponent<MeshFilter>().sharedMesh = _boltMesh;
        var bmr = bolt.AddComponent<MeshRenderer>();
        bmr.sharedMaterial = MrpBundle.FlightMaterials[1];
        bmr.shadowCastingMode = ShadowCastingMode.Off;

        // 火花・炎・煙・塵 = もう 1 枚の動的メッシュ (C++ が頂点を書く)
        var fxo = new GameObject("MrpFlightFx") { layer = Layer };
        fxo.transform.SetParent(_root.transform, false);
        _fxMesh = QuadMesh("MrpFlightFx", _fxBuf, FlightNative.MaxFx);
        fxo.AddComponent<MeshFilter>().sharedMesh = _fxMesh;
        var fmr = fxo.AddComponent<MeshRenderer>();
        fmr.sharedMaterial = MrpBundle.FlightMaterials[3];
        fmr.shadowCastingMode = ShadowCastingMode.Off;

        // 照準 (機首の先の 2 つの枠)
        float conv = FlightParams.Values[FlightParams.Find("converge")];
        _retNear = conv * 0.5f;
        _retFar = conv;
        // 席の船 = 手前に輪・奥に点。化物の人 = 途中に白菊・狙いの先に遺影の額 (狙われた船が額に収まる)
        bool abyssArt = LocalModel == 1;
        _ret1 = Reticle("MrpFlightReticle1", 2.2f, abyssArt ? "flt_ret_abyss_far" : "flt_ret_ship_near", out _ret1R, !abyssArt);
        _ret2 = Reticle("MrpFlightReticle2", 3.2f, abyssArt ? "flt_ret_abyss_near" : "flt_ret_ship_far", out _ret2R, !abyssArt);
        _retTint = 0; _retSeek = false;
        // 席の船の溜め撃ち: 溜まるにつれて外から手前の輪へ締まってくる輪
        _retCharge = Reticle("MrpFlightReticleCharge", 2.2f, "flt_ret_ship_charge", out _retChargeR);
        // 手前の輪の子にして、位置・向き・またたきを一緒にする (毎フレーム置き直さない)
        _retCharge.SetParent(_ret1, false);
        _retCharge.gameObject.SetActive(false);
        _chargeK = -1;
        // 化物の人の画面: 遠くて小さい相手の船に付ける印 (内向きの山形を赤で小さく)
        // 色は船の噴射と同じ水色 (街・花びら・照準の赤や緑と混ざらない)。暗い影を 1 枚敷いて、明るい柱や花びらの上でも読めるようにする
        _foeMark = Reticle("MrpFlightFoeMark", 1f, "flt_ret_foe", out _foeR);
        _foeR.color = FoeColor;
        _foeCol = FoeColor;
        _foeR.sortingOrder = 98;
        _foeFull = _foeR.sprite;
        // 画面の外にいる時の矢印 = 同じ絵の山形 1 つ (下向き) を切り出して、船のいる向きへ回す
        if (!_foeArrow && _foeFull) _foeArrow = Sprite.Create(_foeFull.texture, new Rect(96f, 176f, 64f, 64f), new Vector2(0.5f, 0.5f), RetPpu, 0, SpriteMeshType.FullRect);
        if (_foeArrow) _foeArrow.hideFlags |= HideFlags.HideAndDontSave;
        var foeShade = new GameObject("MrpFlightFoeShade") { layer = Layer };
        foeShade.transform.SetParent(_foeMark, false);
        foeShade.transform.localPosition = new Vector3(0.06f, -0.06f, 0f);
        _foeShadeR = foeShade.AddComponent<SpriteRenderer>();
        _foeShadeR.sprite = _foeFull;
        _foeShadeR.color = new Color32(0, 0, 0, 170);
        _foeShadeR.sortingOrder = 97;
        _foeMark.gameObject.SetActive(false);
        _foeShown = false;
        _foeEdge = false;
        _foeAspect = Screen.height > 0 ? Screen.width / (float)Screen.height : 16f / 9f;
        _coolBack = Bar("MrpFlightBeamCoolBack", new Color32(0, 0, 0, 200), 99, out _);
        _coolFill = Bar("MrpFlightBeamCool", new Color32(245, 248, 255, 255), 100, out _coolFillR);
        _coolState = -1;
        _coolBack.gameObject.SetActive(false);
        _coolFill.gameObject.SetActive(false);
        // 攻撃のボタンを押している長さ: 照準の上に 3 段の目盛り (噛む・柱・薙ぎ払い)
        _pressBack = Bar("MrpFlightPressBack", new Color32(0, 0, 0, 190), 99, out _);
        _pressFill = Bar("MrpFlightPress", new Color32(255, 196, 70, 255), 100, out _pressFillR);
        _pressTick1 = Bar("MrpFlightPressTick1", new Color32(20, 20, 24, 255), 101, out _);
        _pressTick2 = Bar("MrpFlightPressTick2", new Color32(20, 20, 24, 255), 101, out _);
        _pressStage = -2;
        SetPress(-1);
        _retDark = false; _drainT = 0f; _dummyBeamT = -1f;
        _gaugeBack = Bar("MrpFlightRiteGaugeBack", new Color32(0, 0, 0, 200), 99, out _);
        _gaugeFill = Bar("MrpFlightRiteGauge", new Color32(120, 255, 170, 230), 100, out _gaugeFillR);
        _gaugeState = -1;
        _bossK = -1; BossDist = -1f; _aimOk = AimLineOk = false;
        _gaugeBack.gameObject.SetActive(false);
        _gaugeFill.gameObject.SetActive(false);

        MrpBundle.FlightMaterials[0].SetFloat("_Outline", 0.0052f);
    }

    // 場所ごとの光と空: 宇宙 = 恒星の白い光と青い縁の照り返し・夜の街 = 弱い月明かりと下の街明かりの赤
    private static void ApplyStage(bool city)
    {
        _cityStage = city;
        BossLook();
        _skyR.sharedMaterial = MrpBundle.FlightMaterials[city ? 6 : 2];
        StageLight(city);
    }

    // 場所ごとの光の値 (シェーダ全体の値)
    internal static void StageLight(bool city)
    {
        if (city)
        {
            Shader.SetGlobalVector("_MrpFltLight", new Vector4(0.3f, 0.6f, -0.45f, 1f));
            Shader.SetGlobalVector("_MrpFltSky", FlightCity.Sky);
            Shader.SetGlobalVector("_MrpFltRim", FlightCity.Rim);
            Shader.SetGlobalVector("_MrpFltAmb", new Vector4(0.6f, 0.46f, 0.52f, 1f));
        }
        else
        {
            Shader.SetGlobalVector("_MrpFltLight", new Vector4(-0.45f, 0.7f, 0.35f, 1f));
            Shader.SetGlobalVector("_MrpFltSky", new Vector4(0.02f, 0.03f, 0.07f, 1600f));
            Shader.SetGlobalVector("_MrpFltRim", new Vector4(0.35f, 0.55f, 1f, 0.28f));
            Shader.SetGlobalVector("_MrpFltAmb", new Vector4(1f, 1f, 1f, 1f));
        }
    }

    private static Mesh _skyMesh;
    private static Transform _retCharge;
    private static SpriteRenderer _retChargeR;
    private static int _chargeK = -1; // 溜めの輪の濃さ (16 段・-1 = 隠している)
    private static bool _retWide; // 照準を化物の遠い照準の大きさにしている
    private static int _bossK = -1; // 化物の船の番号 (前のフレーム)

    internal static Mesh SkyMesh()
    {
        if (_skyMesh) return _skyMesh;
        const int lat = 16, lon = 32;
        var v = new Vector3[(lat + 1) * (lon + 1)];
        var t = new int[lat * lon * 6];
        int n = 0;
        for (int i = 0; i <= lat; i++)
        {
            float a = Mathf.PI * i / lat;
            for (int j = 0; j <= lon; j++)
            {
                float b = 2 * Mathf.PI * j / lon;
                v[n++] = new Vector3(Mathf.Sin(a) * Mathf.Cos(b), Mathf.Cos(a), Mathf.Sin(a) * Mathf.Sin(b));
            }
        }
        n = 0;
        for (int i = 0; i < lat; i++)
            for (int j = 0; j < lon; j++)
            {
                int a = i * (lon + 1) + j, b = a + lon + 1;
                t[n++] = a; t[n++] = b; t[n++] = a + 1;
                t[n++] = a + 1; t[n++] = b; t[n++] = b + 1;
            }
        _skyMesh = new Mesh { name = "MrpFlightSky", vertices = v, triangles = t };
        _skyMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
        _skyMesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        return _skyMesh;
    }

    private static Mesh BoltMesh() => QuadMesh("MrpFlightBolts", _boltBuf, FlightNative.MaxBolts);

    // 1 枚 4 頂点の板を quads 枚並べた動的メッシュ (位置・色・uv の 24 バイト)。頂点は buf から毎フレーム書く
    private static Mesh QuadMesh(string name, byte* buf, int quads)
    {
        int vn = quads * 4, inN = quads * 6;
        var mesh = new Mesh { name = name };
        mesh.MarkDynamic();
        var attrs = new Il2CppStructArray<VertexAttributeDescriptor>((long)3);
        attrs[0] = new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0);
        attrs[1] = new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4, 0);
        attrs[2] = new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 0);
        mesh.SetVertexBufferParamsFromArray(vn, attrs);
        mesh.InternalSetVertexBufferData(0, (IntPtr)buf, 0, 0, vn, FlightNative.BoltStride, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
        var idx = new int[inN];
        for (int i = 0; i < quads; i++)
        {
            int v = i * 4, k = i * 6;
            idx[k] = v; idx[k + 1] = v + 1; idx[k + 2] = v + 2;
            idx[k + 3] = v; idx[k + 4] = v + 2; idx[k + 5] = v + 3;
        }
        mesh.triangles = idx;
        // 弾は場のどこにでも出るので、場全体を囲う範囲にしておく (毎フレーム範囲を計り直さない)
        mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 8000f);
        mesh.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        return mesh;
    }

    // 大技のゲージ: 遠い照準の枠のすぐ上に細い棒 (下は近い照準の枠が来る)。溜まる間は淡く、満ちると照準と同じ色。大きさは照準と同じく距離で広げる
    private static void PlaceGauge(Vector3 ret, float k, Quaternion cq)
    {
        float g = Rites.Gauge;
        SetGauge(g >= 1f ? 1 : 0);
        // 向きの軸は四元数から自分で出す (Unity の演算を呼ばない)
        float x = cq.x, y = cq.y, z = cq.z, w = cq.w;
        var right = new Vector3(1f - 2f * (y * y + z * z), 2f * (x * y + w * z), 2f * (x * z - w * y));
        var up = new Vector3(2f * (x * y - w * z), 1f - 2f * (x * x + z * z), 2f * (y * z + w * x));
        var back = new Vector3(-2f * (x * z + w * y), -2f * (y * z - w * x), -(1f - 2f * (x * x + y * y)));
        const float W = 11f, H = 1.1f, Above = 8.2f; // 枠 (3.2 倍の 64px 絵 = 一辺 12.8) の上端から少し上
        var c = ret + up * (Above * k);
        _gaugeBack.localPosition = c;
        _gaugeBack.localRotation = cq;
        _gaugeBack.localScale = new Vector3(W * k, H * k, 1f);
        _gaugeFill.localPosition = c - right * (W * k * (1f - g) * 0.5f) + back * (0.02f * k);
        _gaugeFill.localRotation = cq;
        _gaugeFill.localScale = new Vector3(W * k * Math.Max(g, 0.001f), H * k, 1f);
        // 柱をまた出せるまでの棒: 近い照準の枠のすぐ下 (待ちの間だけ出す)
        float b = Monster.BeamCool;
        SetCool(b >= 1f ? -1 : 0);
        if (b < 1f)
        {
            const float W2 = 8f, H2 = 0.8f, Below = 8.0f;
            var c2 = ret - up * (Below * k);
            _coolBack.localPosition = c2;
            _coolBack.localRotation = cq;
            _coolBack.localScale = new Vector3(W2 * k, H2 * k, 1f);
            _coolFill.localPosition = c2 - right * (W2 * k * (1f - b) * 0.5f) + back * (0.02f * k);
            _coolFill.localRotation = cq;
            _coolFill.localScale = new Vector3(W2 * k * Math.Max(b, 0.001f), H2 * k, 1f);
        }
        float pm = Monster.PressMeter;
        SetPress(pm < 0f ? -1 : pm >= 0.999f ? 2 : pm >= 1f / 3f ? 1 : 0);
        if (pm >= 0f)
        {
            const float W3 = 14f, H3 = 1.5f, Above3 = 10.8f; // 大技のゲージ (8.2) の上
            var c3 = ret + up * (Above3 * k);
            _pressBack.localPosition = c3;
            _pressBack.localRotation = cq;
            _pressBack.localScale = new Vector3(W3 * k, H3 * k, 1f);
            _pressFill.localPosition = c3 - right * (W3 * k * (1f - pm) * 0.5f) + back * (0.02f * k);
            _pressFill.localRotation = cq;
            _pressFill.localScale = new Vector3(W3 * k * Math.Max(pm, 0.001f), H3 * k, 1f);
            for (int i = 0; i < 2; i++)
            {
                var t = i == 0 ? _pressTick1 : _pressTick2;
                t.localPosition = c3 + right * (W3 * k * ((i + 1) / 3f - 0.5f)) + back * (0.04f * k);
                t.localRotation = cq;
                t.localScale = new Vector3(0.35f * k, H3 * k * 1.4f, 1f);
            }
        }
    }

    // 押した長さの棒の段 (色は照準の色と同じ並び: 噛む = 琥珀・柱 = 赤・薙ぎ払い = 白)
    private static void SetPress(int stage)
    {
        if (stage == _pressStage || !_pressFill) return;
        bool show = stage >= 0;
        if (show != _pressStage >= 0)
        {
            _pressBack.gameObject.SetActive(show);
            _pressFill.gameObject.SetActive(show);
            _pressTick1.gameObject.SetActive(show);
            _pressTick2.gameObject.SetActive(show);
        }
        if (show) _pressFillR.color = RetColors[stage == 0 ? 1 : stage == 1 ? 2 : 3];
        _pressStage = stage;
    }

    private static void SetCool(int state)
    {
        if (state == _coolState || !_coolFill) return;
        bool show = state >= 0;
        _coolBack.gameObject.SetActive(show);
        _coolFill.gameObject.SetActive(show);
        _coolState = state;
    }

    // 照準の色: 0 普段 (緑)・1 今押せば噛める (琥珀)・2 柱の線上に船がいる (赤)・3 技が当たった (白)・4 遠くて弾が効きにくい (薄い緑)・5 短押しで花の弾幕が出る (花の色)
    private static readonly Color32[] RetColors =
    {
        new(120, 255, 170, 230), new(255, 196, 70, 240), new(255, 96, 80, 240), new(255, 255, 255, 255), new(120, 255, 170, 90), new(255, 186, 214, 240),
    };
    private static void SetRetTint(int tint)
    {
        if (tint == _retTint || _ret1R is null) return;
        _retTint = tint;
        _ret1R.color = RetColors[tint];
        _ret2R.color = RetColors[tint];
    }

    private static void SetGauge(int state)
    {
        if (state == _gaugeState || !_gaugeFill) return;
        bool show = state >= 0;
        if (show != (_gaugeState >= 0))
        {
            _gaugeBack.gameObject.SetActive(show);
            _gaugeFill.gameObject.SetActive(show);
        }
        if (show) _gaugeFillR.color = state == 1 ? new Color32(120, 255, 170, 230) : new Color32(245, 248, 255, 255);
        _gaugeState = state;
    }

    private static Sprite _white;
    // 1 × 1 の板 (色は SpriteRenderer で付ける)
    private static Transform Bar(string name, Color32 col, int order, out SpriteRenderer sr)
    {
        if (!_white)
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var px = new Color32[16];
            for (int i = 0; i < 16; i++) px[i] = new Color32(255, 255, 255, 255);
            tex.SetPixels32(px);
            tex.Apply(false, true);
            tex.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            _white = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f, 0, SpriteMeshType.FullRect);
            _white.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        }
        var go = new GameObject(name) { layer = Layer };
        go.transform.SetParent(_root.transform, false);
        sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = _white;
        sr.color = col;
        sr.sortingOrder = order;
        return go.transform;
    }

    // 相手の船の印: 画面の中での大きさ・画面の外の矢印の大きさ・矢印を置く縁 (上下は耐久の棒に重ならない所)
    // 相手の印: カメラから相手への線の上・照準より少し奥。画面の外や後ろにいる間は、その向きの縁に矢印を出す。
    // edgeOnly = 画面の中に見えている間は出さない (船から見た化物は大きいので、見失った時の矢印だけ)
    // edgeY = 縁の矢印を置く上下の限り (下に札や案内がある場面では狭める)
    private static void PlaceFoeMark(bool foe, float ex, float ey, float ez, Vector3 cp, Quaternion cq, bool edgeOnly, Color32 color, float edgeY = 0f)
    {
        if (edgeY <= 0f) edgeY = FoeEdgeY;
        if (Awaken.On) foe = false;
        if (foe && (_foeCol.r != color.r || _foeCol.g != color.g || _foeCol.b != color.b)) { _foeCol = color; _foeR.color = color; }
        if (foe)
        {
            float vx = ex - cp.x, vy = ey - cp.y, vz = ez - cp.z;
            float cfx = 2f * (cq.x * cq.z + cq.w * cq.y), cfy = 2f * (cq.y * cq.z - cq.w * cq.x), cfz = 1f - 2f * (cq.x * cq.x + cq.y * cq.y);
            float vl = MathF.Sqrt(vx * vx + vy * vy + vz * vz);
            foe = vl > 1f;
            if (foe)
            {
                // カメラの右・上の軸と、画面の中での位置 (−1..1)
                float crx = 1f - 2f * (cq.y * cq.y + cq.z * cq.z), cry = 2f * (cq.x * cq.y + cq.w * cq.z), crz = 2f * (cq.x * cq.z - cq.w * cq.y);
                float cux = 2f * (cq.x * cq.y - cq.w * cq.z), cuy = 1f - 2f * (cq.x * cq.x + cq.z * cq.z), cuz = 2f * (cq.y * cq.z + cq.w * cq.x);
                float dz = vx * cfx + vy * cfy + vz * cfz, dx = vx * crx + vy * cry + vz * crz, dy = vx * cux + vy * cuy + vz * cuz;
                float th = MathF.Tan(_fov * 0.008726646f), tw = th * _foeAspect;
                float fd = RetNear + 3f, fs = fd / 120f;
                float nx = dz > 1f ? dx / (dz * tw) : 9f, ny = dz > 1f ? dy / (dz * th) : 9f;
                bool edge = nx > FoeEdgeX || nx < -FoeEdgeX || ny > edgeY || ny < -edgeY;
                if (edge != _foeEdge)
                {
                    _foeEdge = edge;
                    _foeR.sprite = edge ? _foeArrow : _foeFull;
                    _foeShadeR.sprite = _foeR.sprite;
                }
                if (!edge && edgeOnly) foe = false;
                else if (!edge)
                {
                    float fk = fd / vl;
                    _foeMark.localPosition = new Vector3(cp.x + vx * fk, cp.y + vy * fk, cp.z + vz * fk);
                    _foeMark.localRotation = cq;
                    _foeMark.localScale = Vector3.one * (FoeScale * fs);
                }
                else
                {
                    // 画面の外・後ろ: 船のいる向き (画面の上での向き) の縁に矢印を置き、ゆっくり脈を打たせる
                    float ax = dx / tw, ay = dy / th;
                    float al = MathF.Sqrt(ax * ax + ay * ay);
                    if (al < 1e-4f) { ax = 0f; ay = -1f; al = 1f; }
                    ax /= al; ay /= al;
                    float kx = MathF.Abs(ax) > 1e-4f ? FoeEdgeX / MathF.Abs(ax) : 1e9f, ky = MathF.Abs(ay) > 1e-4f ? edgeY / MathF.Abs(ay) : 1e9f;
                    float ek = kx < ky ? kx : ky;
                    float lx = ax * ek * tw * fd, ly = ay * ek * th * fd;
                    _foeMark.localPosition = new Vector3(cp.x + crx * lx + cux * ly + cfx * fd, cp.y + cry * lx + cuy * ly + cfy * fd, cp.z + crz * lx + cuz * ly + cfz * fd);
                    // 切り出した山形は下向き → 船の向きへ回す (カメラの向きに、前の軸まわりの回転を掛ける)
                    float ha = (MathF.Atan2(ay * th, ax * tw) + 1.5707964f) * 0.5f;
                    float hs = MathF.Sin(ha), hc = MathF.Cos(ha);
                    _foeMark.localRotation = new Quaternion(cq.x * hc + cq.y * hs, cq.y * hc - cq.x * hs, cq.z * hc + cq.w * hs, cq.w * hc - cq.z * hs);
                    _foeT += Time.deltaTime;
                    float pulse = 1f + 0.18f * MathF.Sin(_foeT * 7f);
                    _foeMark.localScale = Vector3.one * (FoeArrowScale * fs * pulse);
                }
            }
        }
        if (foe != _foeShown) { _foeShown = foe; _foeMark.gameObject.SetActive(foe); }
    }

    internal static float FoeScale = 3.4f, FoeArrowScale = 7f, FoeEdgeX = 0.9f, FoeEdgeY = 0.7f;
    private static readonly Color32 FoeColor = new(120, 225, 255, 245);
    private static Color32 _foeCol;
    private static readonly Color32 GlowColor = new(255, 176, 70, 245);
    private static readonly Color32 MarkColor = new(240, 232, 255, 250); // 会議の間に自分で付けた印
    private static bool _retSeek;
    private static readonly Color32 ThreatColor = new(255, 120, 90, 245); // 船から見た化物のいる向き
    private static SpriteRenderer _foeR, _foeShadeR;
    private static Sprite _foeFull, _foeArrow;
    private static bool _foeEdge;
    private static float _foeAspect = 16f / 9f, _foeT;
    // 化物の人の照準が指している地面の点 (空を指している間は Ok = false)
    internal static bool AimGroundOk;
    internal static float AimGroundX, AimGroundZ;
    private const float RetNear = 30f; // 化物の照準を置く、カメラからの距離 (近くの切り捨て 0.5 より十分先・化物の体より手前)
    // カメラから p への線の上で、カメラから d の所
    private static Vector3 OnSight(Vector3 p, Vector3 cam, float d)
    {
        var v = p - cam;
        float l = v.magnitude;
        return l < 1e-3f ? p : cam + v * (d / l);
    }

    private static void PlaceReticle(Transform t, Vector3 p, float scale)
    {
        t.localPosition = p;
        t.localScale = Vector3.one * scale;
    }

    // 照準の絵 (256px)。輪の直径が前の枠 (一辺 4) より少し大きくなる大きさで読む
    private const float RetPpu = 44f;
    private static Transform Reticle(string name, float scale, string art, out SpriteRenderer sr, bool shade = false)
    {
        var go = new GameObject(name) { layer = Layer };
        go.transform.SetParent(_root.transform, false);
        go.transform.localScale = Vector3.one * scale;
        sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = Roles.ButtonIcons.Load(art, RetPpu, new Vector2(0.5f, 0.5f));
        sr.color = RetColors[0];
        sr.sortingOrder = 100;
        if (shade)
        {
            // 明るい花びらの上でも線が読めるように、暗い影を敷く
            var sg = new GameObject("Shade") { layer = Layer };
            sg.transform.SetParent(go.transform, false);
            sg.transform.localPosition = new Vector3(0.05f, -0.05f, 0.02f);
            var ss = sg.AddComponent<SpriteRenderer>();
            ss.sprite = sr.sprite;
            ss.color = new Color32(20, 0, 4, 150);
            ss.sortingOrder = 99;
        }
        return go.transform;
    }

    internal static void HudReshown() => _hudHidden = false;

    // 本編が HUD を出し直したのと同じフレームで隠し直す
    internal static void RehideHud()
    {
        if (!Active) return;
        _hudHidden = false;
        HideHud(true);
    }

    // 化物の人の画面の見え方 (V で切り替え): 0 = 砲台 (冠の上の後ろから、狙う先の街と船を見る)・1 = 目 (柱頭の目から見る)。
    // C++ のカメラを元に、ここで置き直す。切り替えは少しの間で滑らかに移る
    internal static int MonsterView => FlightQuality.MonsterView?.Value == 1 ? 1 : 0;
    internal static bool ChaseBot; // 確かめ用: 練習戦の相手の船を追うカメラ
    internal static float MonsterViewShownAt = -99f; // 切り替えた時刻 (画面に見え方の名前を少し出す)
    internal static float TurretLift = 900f;  // 砲台: 化物の根元からの高さ (照準の線が自分の花びらの上を通る)
    internal static float TurretBack = 300f;  // 砲台: 化物の根元から後ろへの距離
    internal static float TurretSide = 1300f; // 砲台: 右へずらす距離 (肩越し・高さ 1500 の花が狙う先をふさがない)
    internal static float TurretLook = 1.0f;  // 砲台: 狙いの線の上の、柱の届く所のこの割合の点を見る
    // 目: 噛む点からの高さと後ろへの距離 (形の倍率の前)。普段は自分の顎が画面の下を縁取る所 (動く時の酔い止めの枠にもなる)。
    // 柱・口・突進で体が大きく動く間は、顎が前をふさぐので少し前の上へ出る
    internal static float EyeUp = 48f, EyeBack = 72f, EyeUpMove = 60f, EyeBackMove = 50f;
    private static float _eyeMove;
    private static bool _mvInit;
    private static Vector3 _mvP, _ncpSlow;
    private static Quaternion _mvQ;
    private static void MonsterViewCam(float dt)
    {
        if (Input.GetKeyDown(KeyCode.V) && !FlightGear.MenuOpen && !Awaken.On) ToggleMonsterView();
        float* g = stackalloc float[10];
        FlightNative.Get(_world, _local, g);
        var p = new Vector3(g[0], g[1], g[2]);
        var af = new Quaternion(g[6], g[7], g[8], g[9]) * Vector3.forward;
        var hf = new Vector3(af.x, 0f, af.z);
        hf = hf.sqrMagnitude > 1e-6f ? hf.normalized : Vector3.forward;
        var ncp = new Vector3(_camOut[0], _camOut[1], _camOut[2]);
        Vector3 want, look;
        if (ChaseBot && Spar.BotState(out float bx, out float by, out float bz, out float bvx, out float bvy, out float bvz))
        {
            // 確かめ用: 練習戦の相手の船の後ろの上から、船の進む先を見る (避ける側から見た技と音)
            var bp = new Vector3(bx, by, bz);
            var bv = new Vector3(bvx, bvy, bvz);
            var bf = bv.sqrMagnitude > 1e-4f ? bv.normalized : Vector3.forward;
            want = bp - bf * 62f + Vector3.up * 16f;
            look = bp + bf * 220f;
        }
        else if (MonsterView == 1)
        {
            // 目: 噛む口の少し上の後ろ (顎と花びらが視界をふさがない所)
            float* b = stackalloc float[3];
            Vector3 eye = FlightNative.AbyssBite(_world, _local, b) != 0 ? new Vector3(b[0], b[1], b[2]) : p + Vector3.up * (124f * MonsterScale);
            float k = MonsterScale;
            bool moving = Monster.Tongue > 0.01f || Monster.Jaw > 0.1f || Lunge.Now is Lunge.Step.Lock or Lunge.Step.Dash or Lunge.Step.Land;
            _eyeMove = _mvInit ? _eyeMove + ((moving ? 1f : 0f) - _eyeMove) * (1f - MathF.Exp((moving ? -14f : -3f) * dt)) : 0f;
            want = eye + Vector3.up * ((EyeUp + (EyeUpMove - EyeUp) * _eyeMove) * k) - hf * ((EyeBack + (EyeBackMove - EyeBack) * _eyeMove) * k);
            look = want + af * 400f;
        }
        else
        {
            // C++ のカメラは真上に近い高さから見下ろす (狙う先が自分の花びらに隠れる)。根元の後ろの上から、狙う先へ向けて置く
            var hr = new Vector3(hf.z, 0f, -hf.x);
            want = p + Vector3.up * TurretLift - hf * TurretBack + hr * TurretSide;
            look = p + af * (Monster.AimRange * TurretLook);
        }
        // 突進の溜め: 止まる所の輪が見えるよう、見る先を地面へ下ろす (目の視点は酔わないよう控えめに)。飛び出すと前へ戻る
        if (Lunge.Drawing && Lunge.LookAt(out float lx, out float ly, out float lz))
        {
            var ld = new Vector3(lx, ly, lz) - want;
            var cur = look - want;
            float lk = Lunge.LookK * (MonsterView == 1 ? 0.45f : 0.8f);
            look = want + cur.normalized * (1f - lk) + ld.normalized * lk;
        }
        // C++ のカメラの速い揺れ (当たりの突き上げ・地面の揺れ) だけを取り出して乗せる (ゆっくりした動きは捨てる)
        // 突進の間は C++ のカメラごと大きく動くので、揺れとしては拾わない (根を張る時の沈みは Lunge が出す)
        if (!_mvInit || Lunge.Now is Lunge.Step.Dash or Lunge.Step.Land) _ncpSlow = ncp;
        _ncpSlow = Vector3.Lerp(_ncpSlow, ncp, 1f - MathF.Exp(-4f * dt));
        var shake = ncp - _ncpSlow;
        // 化物が向きを変えると C++ のカメラは大きく回るので、その分は揺れとして拾わない (揺れは数十までの小さな物)
        if (shake.sqrMagnitude > 30f * 30f) shake = shake.normalized * 30f;
        var wq = Quaternion.LookRotation(look - want, Vector3.up);
        if (!_mvInit) { _mvP = want; _mvQ = wq; _mvInit = true; }
        // 突進の頭でカメラが置いていかれ、体が画面の先へ飛び出す
        float kp = 1f - MathF.Exp((Lunge.Moving && MonsterView == 0 ? -5f : -18f) * dt);
        _mvP = Vector3.Lerp(_mvP, want, kp);
        _mvQ = NLerp(_mvQ, wq, 1f - MathF.Exp((Lunge.Busy ? -6f : -14f) * dt));
        float fxK = FlightParams.Get("shakeK");
        Vector3 camP = _mvP;
        Quaternion camQ = _mvQ;
        if (Awaken.On)
        {
            float* bite = stackalloc float[3];
            Vector3 core = FlightNative.AbyssBite(_world, _local, bite) != 0 ? new Vector3(bite[0], bite[1], bite[2]) : p + Vector3.up * (124f * MonsterScale);
            Awaken.Cam(ref camP, ref camQ, core, hf);
            _camOut[7] += Awaken.FovAdd * fxK;
        }
        var outP = camP + shake;
        outP.y += Lunge.CamDip * fxK;
        _camOut[7] += Lunge.FovAdd * fxK;
        _camOut[0] = outP.x; _camOut[1] = outP.y; _camOut[2] = outP.z;
        _camOut[3] = camQ.x; _camOut[4] = camQ.y; _camOut[5] = camQ.z; _camOut[6] = camQ.w;
    }

    // 四元数の補間 (Quaternion.Slerp は Android の本編の libunity に無い呼び出しなので自前で・小さな角度の追従用)
    private static Quaternion NLerp(Quaternion a, Quaternion b, float t)
    {
        float d = a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
        float sb = d < 0f ? -t : t, sa = 1f - t;
        float x = a.x * sa + b.x * sb, y = a.y * sa + b.y * sb, z = a.z * sa + b.z * sb, w = a.w * sa + b.w * sb;
        float l = MathF.Sqrt(x * x + y * y + z * z + w * w);
        return l > 1e-6f ? new Quaternion(x / l, y / l, z / l, w / l) : b;
    }

    internal static void ToggleMonsterView()
    {
        if (FlightQuality.MonsterView == null) return;
        FlightQuality.MonsterView.Value = MonsterView ^ 1;
        MonsterViewShownAt = Time.time;
    }

    // 3D に入る前から HUD を隠しておく (映像の頭)。3D に入ればそのまま引き継ぎ、出る時に戻る。入らずに終わる時は偽で戻す
    internal static void HoldHud(bool hide)
    {
        if (!Active) HideHud(hide);
    }

    private static void HideHud(bool hide)
    {
        var hud = Vanilla.Hud;
        if (!hud)
        {
            // 3D の途中で試合が終わった・部屋を出た: HUD ごと消えている。印を残すと、次の試合の HUD を隠さなくなる
            if (!hide) { _hudHidden = false; HiddenExtra.Clear(); Shrunk.Clear(); _roomName = null; }
            return;
        }
        if (hide && !_hudHidden)
        {
            // 本編の SetHudActive(bool) は自分の役職を読む。試合が始まった直後は役職がまだ無く、本編の中で落ちる
            // (Android で入った瞬間に実測)。役職が付くまで毎フレーム試す (Tick)
            var lp = PlayerControl.LocalPlayer;
            if (!lp || lp.Data == null || !lp.Data.Role)
            {
                if (!_hudWaitLogged) { _hudWaitLogged = true; Plugin.Logger.LogInfo("flight: hud hide waits for role"); }
                return;
            }
            SetHud(hud, false);
            // SetHudActive は役職のボタンだけを隠す。タスクの欄と右上の段 (設定・チャット・友達) も 3D の間は隠す (キーは効く)
            // 化物と戦う席の人はタスクの棒と一覧を残す (化物の耐久と目当てをそこへ出す = FlightHijack)
            if (!Battle.LocalSeated) HideExtra(hud.TaskStuff ? hud.TaskStuff.transform : null, hud);
            HideExtra(hud.SettingsButton ? hud.SettingsButton.transform.parent : null, hud);
            HideExtra(hud.Chat ? hud.Chat.chatButton ? hud.Chat.chatButton.transform : null : null, hud);
            HideExtra(hud.transform.Find("Friends List Button"), hud);
            // ロビーで練習している間: 部屋の情報と開始のボタンも隠す (撃つクリックで押してしまわないように)
            if (LobbyBehaviour.Instance)
            {
                Shrink(Vanilla.LobbyInfo ? Vanilla.LobbyInfo.transform : null);
                Shrink(Vanilla.StartManager ? Vanilla.StartManager.transform : null);
            }
            // 右下の段も段ごと隠す (ベントの中では、本編が「使用」を毎回出し直す)
            HideExtra(hud.UseButton ? hud.UseButton.transform.parent : null, hud);
            // 下の真ん中の部屋の名前は、出し入れを本編のコルーチンが受け持つので、物ごと止めずに字だけを見せない
            _roomName = hud.roomTracker ? hud.roomTracker.text : null;
            if (_roomName) _roomName.enabled = false;
            _hudHidden = true;
            FlightHijack.HudHidden();
        }
        else if (!hide)
        {
            // 本編が HUD を出し直した直後 (_hudHidden が下りている) に出ても、隠した段は必ず戻す
            foreach (var go in HiddenExtra) if (go) go.SetActive(true);
            HiddenExtra.Clear();
            foreach (var (t, size) in Shrunk) if (t) t.localScale = size;
            Shrunk.Clear();
            if (_roomName) _roomName.enabled = true;
            _roomName = null;
            if (!_hudHidden) return;
            _hudHidden = false;
            if (!MeetingHud.Instance && PlayerControl.LocalPlayer) SetHud(hud, true);
        }
    }

    // 3D の出入りは会議明けではないので、能力の待ち時間を始めから数え直さず、効いている効果も切らない (地図の開け閉めと同じ扱い)
    private static void SetHud(HudManager hud, bool on)
    {
        bool was = Roles.ModButton.InMapToggle;
        Roles.ModButton.InMapToggle = true;
        try { hud.SetHudActive(on); }
        finally { Roles.ModButton.InMapToggle = was; }
    }

    private static TMPro.TextMeshPro _roomName;
    private static readonly System.Collections.Generic.List<GameObject> HiddenExtra = new();
    // ロビーの物は大きさを 0 にして隠す (物ごと止めると、始まりの秒読みまで止まる)
    private static readonly System.Collections.Generic.List<(Transform t, Vector3 size)> Shrunk = new();
    private static void Shrink(Transform t)
    {
        if (!t || t.localScale.x == 0f) return;
        Shrunk.Add((t, t.localScale));
        t.localScale = Vector3.zero;
    }

    private static void HideExtra(Transform t, HudManager hud)
    {
        if (!t || t == hud.transform || !t.gameObject.activeSelf) return;
        t.gameObject.SetActive(false);
        if (!HiddenExtra.Contains(t.gameObject)) HiddenExtra.Add(t.gameObject);
    }

    // 毎フレーム (Update)。入っていなければ何もしない
    private static readonly int PiAim = FlightParams.Find("anchorAim"), PiAimResp = FlightParams.Find("anchorAimResp"),
        PiPitchRate = FlightParams.Find("anchorPitch"), PiPitchUp = FlightParams.Find("anchorPitchMax"), PiPitchDown = FlightParams.Find("anchorPitchDown");

    // 根を張った化物の上下: マウスの上下の位置 (-1..1) を狙う角度にし、今の角度との差から回る速さの入力へ直す。
    // 中心へ戻せば正面へ戻る。技 (柱の重さ・大技の構え) は回る速さの入力を変えるので、その前に直す
    private static void AimToRate(ref FlightNative.Input input)
    {
        var v = FlightParams.Values;
        if (v[PiAim] < 0.5f || v[PiPitchRate] <= 0f) return;
        float* o = stackalloc float[10];
        FlightNative.Get(_world, _local, o);
        float qx = o[6], qy = o[7], qz = o[8], qw = o[9];
        float fy = 2f * (qy * qz - qw * qx); // 前向きの上の成分
        float now = MathF.Asin(Math.Clamp(fy, -1f, 1f)) * (180f / MathF.PI);
        float p = Math.Clamp(input.Pitch, -1f, 1f);
        float target = p >= 0f ? p * v[PiPitchUp] : p * v[PiPitchDown];
        input.Pitch = Math.Clamp((target - now) * v[PiAimResp] / v[PiPitchRate], -1f, 1f);
    }

    internal static void Tick()
    {
        if (!Active) return;
        if ((MeetingHud.Instance && !BattleMeeting.Keeps3D) || !(Spar.Lesson ? Spar.InPlace : ShipStatus.Instance) || !PlayerControl.LocalPlayer || _world == IntPtr.Zero) { Exit(); return; }
        if (!_hudHidden) HideHud(true);
        if (BattleRewind.HoldArena()) return; // 時が戻る間は止めて、録った絵の逆再生を見せる
        BattleReplay.Tick();
        BattleRewind.TickPilot();
        FlightGear.Tick();
        Awaken.Tick();
        var input = FlightInput.Read(out bool leave);
        if (leave && !Battle.LocksLeave) { Exit(); return; }
        if (leave) FlightGear.Press(); // 自分では出られない間の Esc は、普段と同じく設定
        FlightQuality.Tick(Health.LastModMs, FlightCine.On);
        CabinView.Steer(ref input);
        if (MonsterRooted && LocalModel == 1) AimToRate(ref input);
        if (Awaken.On) input = default; // 化物になった始まりの間: 体は演出が動かす
        else Monster.TickLocal(_world, _local, LocalModel, ref input, Time.deltaTime);
        Hide.TickShip(_world, Time.deltaTime);
        FlightCity.SlideToNative(_world, Time.deltaTime);
        if (Spar.On)
        {
            Spar.Tick(_world, Time.deltaTime);
            if (!Active) return; // 練習戦が終わって出た
        }

        ShipTasks.Tick(_world, _shipN, ShipModel, Time.time);
        if (_holdOn)
        {
            DebugPlace(_holdP, _holdYaw, _holdPitch);
            // 置き直すとシムの船が出し直しになり、撃つ間隔の待ちも 0 に戻る (毎フレーム撃ってしまう)。普段の間隔に間引く
            _holdFireCd -= Time.deltaTime;
            if (input.Fire != 0)
            {
                if (_holdFireCd > 0f) input.Fire = 0;
                else _holdFireCd = FlightParams.Get("boltInterval");
            }
        }
        if (_respawnAt > 0 && FlightWire.Mono() >= _respawnAt) RespawnLocal();
        var a = new FlightNative.FrameArgs
        {
            World = _world,
            Dt = Time.deltaTime,
            Local = _local,
            In = input,
            Now = FlightWire.Mono(),
            ShipOut = _shipOut,
            CamOut = _camOut,
            BoltVerts = _boltBuf,
            BoltCap = FlightNative.MaxBolts,
            BoltPrev = _boltPrev,
            EvOut = _ev,
            EvCap = MaxEvents,
            Hud = _hud,
            FxVerts = _fxBuf,
            FxCap = FlightNative.MaxFx,
            FxPrev = _fxPrev,
            PartOut = _partPtr,
            LightOut = _lightPtr,
        };
        if (_dummyBeamT >= 0f) DummyBeam(Time.deltaTime);
        // 化物の大技の反り (どの画面でも大技の経過時間から)。化物の番号は前のフレームの描く所で見つけた物
        if (_bossK >= 0) FlightNative.Aux(_world, _bossK, FlightNative.AuxRear, FlightCine.BodyOn ? FlightCine.BodyRear : Awaken.On ? Awaken.Rear : Rites.BodyRear + Lunge.BodyRear);
        if (_bossK >= 0 && FlightCine.BodyOn) FlightNative.Aux(_world, _bossK, FlightNative.AuxHatch, FlightCine.BodyJaw);
        else if (_bossK >= 0 && Awaken.On) FlightNative.Aux(_world, _bossK, FlightNative.AuxHatch, Awaken.Jaw);
        // 映像が体に付けた幹を出している間は、模型の幹と地を這う根を隠す。C++ がこの刻みで進める時刻で決める
        // (前のフレームに置いた幹で決めると、出し始めのコマに両方の幹が写る)
        if (_bossK >= 0)
        {
            bool trunk = FlightCine.TrunkAt(CineCtl(-1, 0f) + a.Dt);
            if (trunk || _trunkHid) FlightNative.Aux(_world, _bossK, FlightNative.AuxTrunk, trunk ? 1f : 0f);
            _trunkHid = trunk;
        }
        Bloom.Tick(_world);
        FlightNative.Frame(&a);
        FlightCine.PoseBodyNow();
        if (_partPtr != null) Shader.SetGlobalVectorArray(_partsId, _partArr);
        if (_lightPtr != null)
        {
            // シムの座標は場面の原点 (Origin) から測っているので、シェーダの世界の座標へずらす
            for (int k = 0; k < FlightNative.OutLights; k++) _lightPtr[k * 8] += OriginX;
            FlightCars.WriteSlots(_lightPtr, LocalShipPos);
            Shader.SetGlobalVectorArray(_lightsId, _lightArr);
        }
        // 撃たれた跡 (焦げと裂け目) は変わった時だけ渡す
        // 撃たれた跡・潰れ・ひびは変わった物だけ渡す (1 回の呼び出しで 3 つとも見る)
        int marks = FlightNative.Marks(_world, _scarPtr, _dentPtr, _crackPtr);
        if ((marks & 1) != 0) Shader.SetGlobalVectorArray(_scarsId, _scarArr);
        if ((marks & 2) != 0)
        {
            Shader.SetGlobalVectorArray(_dentsId, _dentArr);
            // 潰れの無い船はシェーダが潰れを計算しない (_DentBase = -1)
            for (int k = 0; k < FlightNative.PartShips && k < _shipN; k++) SetBlock(k);
        }
        if ((marks & 4) != 0) PushCracks();
        if (a.Steps == 0) _idleFrames++;

        for (int k = 0; k < _shipN; k++)
        {
            var t = ShipT[k];
            // 船の物は 3D の場面を出る時にまとめて壊して表も空にするので、間は null の比較で足りる (Unity の生存確認は毎フレームの interop)
            if (t is null) continue;
            float* o = _shipOut + k * 8;
            if (FlightCine.BodyOn && ShipModel[k] == 1) CineBody(o, k);
            bool vis = o[7] > 0.5f;
            if (t.gameObject.activeSelf != vis) t.gameObject.SetActive(vis);
            if (!vis) continue;
            t.localPosition = new Vector3(o[0], o[1], o[2]);
            t.localRotation = new Quaternion(o[3], o[4], o[5], o[6]);
        }
        if (MonsterRooted && LocalModel == 1) MonsterViewCam(Time.deltaTime);
        else _mvInit = false;
        var cp = new Vector3(_camOut[0], _camOut[1], _camOut[2]);
        var cq = new Quaternion(_camOut[3], _camOut[4], _camOut[5], _camOut[6]);
        if (BattleSeat.Tug(out float tugBack, out float tugRoll, out float tugPitch))
        {
            cp -= cq * Vector3.forward * tugBack;
            cq *= Quaternion.Euler(tugPitch, 0f, tugRoll);
        }
        // 振り返る: 首を横へ振ってから 3D のカメラを止めると、下で描かれている 2D の船内が見える
        if (CabinView.Yaw > 0f) cq *= Quaternion.Euler(0f, CabinView.Yaw, 0f);
        if (_cam.enabled == CabinView.Back) { _cam.enabled = !CabinView.Back; FlightPost.Present(_cam.enabled); }
        _camT.localPosition = cp;
        _camT.localRotation = cq;
        _skyT.localPosition = cp;
        // 聞く所 = カメラ (音の左右・ドップラー効果・弾の風切り)
        FlightSound.Ear(_camOut[0], _camOut[1], _camOut[2], _camOut[3], _camOut[4], _camOut[5], _camOut[6], Time.deltaTime);
        FlightNative.Ear(_world, _camOut);
        if (Mathf.Abs(_camOut[7] - _fov) > 0.05f) { _fov = _camOut[7]; _cam.fieldOfView = _fov; FlightView.SetFov(_fov); }
        // 化物の光 (花の冠の真ん中): 街と船を照らし、霞に散り、光の筋の元になる。化物がいない・見えない時は消す
        {
            var boss = new Vector4(0f, 0f, 0f, 0f);
            int bossK = -1;
            for (int k = 0; k < _shipN; k++)
            {
                if (ShipModel[k] != 1 || ShipT[k] is null) continue;
                float* o = _shipOut + k * 8;
                if (o[7] < 0.5f) continue;
                // ゆっくり息づく (光の強さが 1 割ほど上下する)
                boss = new Vector4(o[0], o[1], o[2], 0.92f + 0.08f * (float)Math.Sin(Time.time * 0.7));
                bossK = k;
                break;
            }
            float fdt = Time.deltaTime;
            _bossK = bossK;
            MonsterFx.Tick(fdt, bossK >= 0, boss.x + OriginX, boss.z);
            // 地面と空気の揺れ (柱を出しているかと柱の線は、どの画面でも描いている柱から)
            float* seg = stackalloc float[8];
            bool beamOn = bossK >= 0 && FlightNative.AbyssSeg(_world, bossK, seg) != 0;
            if (bossK >= 0)
            {
                // 回る速さは当たりの向きから (描く姿は息づきや体の遅れで揺れている)
                float* bs = stackalloc float[10];
                FlightNative.Get(_world, bossK, bs);
                MonsterQuake.Tick(fdt, true, boss.x, boss.y, boss.z, bs[6], bs[7], bs[8], bs[9], _camOut[0], _camOut[1], _camOut[2], FlightCity.Ground, beamOn, OriginX);
            }
            else MonsterQuake.Tick(fdt, false, 0f, 0f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 0f, false, 0f);
            // 空と風 (街の場面だけ・巣の位置は化物が見えない間も前の値のまま)
            if (_cityStage) MonsterWeather.Tick(_world, fdt, bossK >= 0, boss.x, boss.z, OriginX, FlightParams.Values[_cruiseIdx]);
            // 柱のまわりの熱い空気の半径 (化物の柱は外の光の半径 40 に対して 260)。化物の柱が無ければ、船に付かない柱の分
            float hot = 260f * FlightPost.BossScale;
            bool hazeOn = beamOn;
            if (!hazeOn && FlightNative.FreeBeamSeg(_world, seg) != 0) { hazeOn = true; hot = seg[7] * 6.5f; }
            FlightPost.SetBeam(hazeOn, seg, hot);
            // 前線の放電と閃光は C++ が描く (場面の座標で渡す)・8 つ目はカメラの地面の揺れ
            float* sag = stackalloc float[8];
            sag[0] = boss.x; sag[1] = boss.z; sag[2] = MonsterFx.ArcR; sag[3] = MonsterFx.Arc;
            sag[4] = MonsterFx.Charge; sag[5] = MonsterFx.FlashR; sag[6] = MonsterFx.Flash; sag[7] = MonsterQuake.Camera;
            FlightNative.Sag(_world, sag);
            boss.w *= MonsterFx.Light;
            if (FlightCine.BodyOn) boss.w *= FlightCine.BodyLight;
            // 映像の霧に沈んでいる間は、化物の光も霧の向こう (光で居場所が見えない)
            if (bossK >= 0)
            {
                float cx = _camOut[0] - boss.x, cy = _camOut[1] - boss.y, cz = _camOut[2] - boss.z;
                float veil = FlightCity.VeilAt(MathF.Sqrt(cx * cx + cy * cy + cz * cz));
                if (veil > 0f) boss.w *= 1f - veil;
            }
            float bdist = -1f;
            if (bossK >= 0 && _local >= 0)
            {
                float* lo = _shipOut + _local * 8;
                float dx = lo[0] - boss.x, dy = lo[1] - boss.y, dz = lo[2] - boss.z;
                bdist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            BossDist = bossK == _local ? -1f : bdist;
            _bossX = boss.x; _bossY = boss.y; _bossZ = boss.z;
            FlightSound.TickMonster(fdt, bdist, bossK == _local);
            // 停電の前線が自分の船の所を通る間は、船の電気も吸われて照準がまたたく (席の画面だけ)
            if (bossK >= 0 && bossK != _local && _local >= 0)
            {
                float* lo = _shipOut + _local * 8;
                float ex = lo[0] - boss.x, ez = lo[2] - boss.z;
                if (MonsterFx.FrontAt(MathF.Sqrt(ex * ex + ez * ez)))
                {
                    // 映像の間は台本が鳴らす (船に乗っていないカットでも、軌道の上の船の位置だけで鳴ってしまう)
                    if (_drainT <= 0f && !FlightCine.Rolling) FlightSound.Drain();
                    _drainT = 1.3f;
                }
            }
            TickDrain(fdt);
            FlightPost.SunWorld = boss;
            boss.x += OriginX;
            Shader.SetGlobalVector(_bossId, boss);
            if (FlightPost.On) FlightPost.Tick(_camOut[0], _camOut[1], _camOut[2], _camOut[3], _camOut[4], _camOut[5], _camOut[6], _fov);
            if (FlightPost.On && (FlightPost.Blur || FlightCine.On))
            {
                FlightPost.Blur = FlightCine.On && FlightPost.BlurInCine && FlightQuality.MotionBlur.Value;
                uint live = 0;
                for (int k = 0; k < _shipN; k++) if (ShipT[k] is not null) live |= 1u << k;
                FlightPost.TickBlur(_camOut, _fov, _shipOut, live, _local, fdt);
            }
        }

        // 照準: 機首の先 (見た目の傾きを除いた向き) に 2 つ。カメラへ向ける
        {
            float* o = _shipOut + _local * 8;
            var sp = new Vector3(o[0], o[1], o[2]);
            var sq = new Quaternion(o[3], o[4], o[5], o[6]);
            var fwd = sq * Vector3.forward;
            if (MonsterRooted && LocalModel == 1)
            {
                // 根を張った化物: 体は上下を向かないので、照準は狙い (向きの値) の先・柱の届く所に置く。遠いので近い船の照準と同じ大きさに見えるよう広げる
                float* g = stackalloc float[10];
                FlightNative.Get(_world, _local, g);
                fwd = new Quaternion(g[6], g[7], g[8], g[9]) * Vector3.forward;
                // 狙う点は化物の体の向こうにあって体に隠れるので、カメラからその点への線の上でカメラのすぐ前に置く (見える大きさは船の照準と同じ)
                float r = Monster.AimRange;
                var aimAt = sp + fwd * r;
                var near = OnSight(aimAt, cp, RetNear);
                _aimOk = false;
                AimCam = cp; AimAt = aimAt; AimSkip = (sp - cp).magnitude; AimLineOk = true;
                // 照準の下の街 (カメラから照準を通る線が地面に当たる所) = 画面で照準が重なって見える街区
                {
                    float gy = aimAt.y - cp.y;
                    AimGroundOk = gy < -1f;
                    if (AimGroundOk)
                    {
                        float gt = (FlightCity.Ground - cp.y) / gy;
                        AimGroundX = cp.x + (aimAt.x - cp.x) * gt; AimGroundZ = cp.z + (aimAt.z - cp.z) * gt;
                    }
                }
                PlaceReticle(_ret1, OnSight(sp + fwd * (r * 0.55f), cp, RetNear + 2f), 2.2f * (RetNear + 2f) / 120f);
                PlaceReticle(_ret2, near, 3.2f * RetNear / 120f);
                _retWide = true;
                // 船を探している間は、狙う枠だけを残す (大技のゲージと途中の印は使わない)
                bool seek = Hide.Hidden && Battle.LocalIsAbyss;
                if (seek != _retSeek) { _retSeek = seek; _ret1R.enabled = !seek; }
                if (seek || Awaken.On) { SetGauge(-1); SetCool(-1); SetPress(-1); } else PlaceGauge(near, RetNear / 120f, cq);
                SetRetTint(Monster.AimTint);
                // 相手の船の印: カメラから船への線の上・照準より少し奥。カメラの後ろにいる間は出さない
                // 探している間は、光る所が画面の外にある時だけ縁に矢印を出す (街の上に印を重ねると、船に照準が合っているように見える)
                // 会議の間は探せず、案内の字も消えているので出さない
                if (seek)
                {
                    float gx = 0f, gy = 0f, gz = 0f;
                    // 自分で付けた印がある間は、そちらを出す (会議が明けて印の方を向いたら、案内の字に重なるので消す)
                    if (HideMark.Has && (HideMark.Open || !HideMark.Facing)) PlaceFoeMark(true, HideMark.X, HideMark.Y, HideMark.Z, cp, cq, false, MarkColor, 0.5f);
                    else
                    {
                        bool glow = !MeetingHud.Instance && !HideMark.Has && Hide.GlowAt(out gx, out gy, out gz);
                        PlaceFoeMark(glow, gx, gy, gz, cp, cq, true, GlowColor, 0.5f);
                    }
                }
                else PlaceFoeMark(Monster.FoePos(out float ex, out float ey, out float ez), ex, ey, ez, cp, cq, false, FoeColor);
            }
            else
            {
                _ret1.localPosition = sp + fwd * _retNear;
                _ret2.localPosition = sp + fwd * _retFar;
                _aimX = o[0] + fwd.x * _retFar; _aimY = o[1] + fwd.y * _retFar; _aimZ = o[2] + fwd.z * _retFar;
                _aimOk = true;
                // 船の練習戦: 化物を画面の外へ見失った時に、いる向きの縁へ矢印を出す (技の予告は化物の体に出るので、見えていないと避けられない)
                if (Spar.Pilot)
                {
                    var np = Spar.MonsterPos;
                    PlaceFoeMark(true, np.x, np.y + 110f * MonsterScale, np.z, cp, cq, true, ThreatColor);
                }
                else if (_foeShown) { _foeShown = false; _foeMark.gameObject.SetActive(false); }
                // 化物と戦う船: 遠くて弾が効きにくい間は照準が薄い (近づくほど削れる)
                if (Battle.Fighting && _bossK >= 0 && _bossK != _local)
                {
                    float* bo = _shipOut + _bossK * 8;
                    float rx = bo[0] - o[0], ry = bo[1] - o[1], rz = bo[2] - o[2];
                    // 通信が落ちている間は、この合図 (照準の補助) を出さない
                    SetRetTint(!BattleComms.Down && !Lunge.Open && rx * rx + ry * ry + rz * rz > Battle.RangeDim * Battle.RangeDim ? 4 : 0);
                }
                else SetRetTint(0);
                // 溜めの輪: 溜まるほど濃く、手前の輪の大きさへ締まる。満ちたら白
                float ch = _hud[6];
                // 遠くて弾が効きにくい間は、輪も照準と同じく薄くする (薄い照準の合図を白い輪で消さない)
                int ck = ch < 0.04f ? -1 : (ch >= 1f ? 16 : (int)(ch * 15f)) + (_retTint == 4 ? 32 : 0);
                if (ck != _chargeK)
                {
                    if (ck < 0 != _chargeK < 0) _retCharge.gameObject.SetActive(ck >= 0);
                    if (ck >= 0)
                    {
                        int lv = ck & 31;
                        int al = lv >= 16 ? 255 : 40 + lv * 12;
                        if (ck >= 32) al = al * 90 / 255;
                        _retChargeR.color = lv >= 16 ? new Color32(255, 255, 255, (byte)al) : new Color32(120, 255, 170, (byte)al);
                        _retCharge.localScale = Vector3.one * (1f + 0.8f * (1f - lv / 16f));
                    }
                    _chargeK = ck;
                }
                if (_retWide)
                {
                    _retWide = false;
                    SetGauge(-1);
                    SetCool(-1);
                    SetPress(-1);
                    if (_foeShown) { _foeShown = false; _foeMark.gameObject.SetActive(false); }
                    _ret1.localScale = Vector3.one * 2.2f;
                    _ret2.localScale = Vector3.one * 3.2f;
                }
            }
            _ret1.localRotation = cq;
            _ret2.localRotation = cq;
        }

        int upload = Math.Max(a.BoltN, _boltPrev);
        if (upload > 0)
            _boltMesh.InternalSetVertexBufferData(0, (IntPtr)_boltBuf, 0, 0, upload * 4, FlightNative.BoltStride,
                MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds);
        _boltPrev = a.BoltN;
        int fxUp = Math.Max(a.FxN, _fxPrev);
        if (fxUp > 0)
            _fxMesh.InternalSetVertexBufferData(0, (IntPtr)_fxBuf, 0, 0, fxUp * 4, FlightNative.BoltStride,
                MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds);
        _fxPrev = a.FxN;

        HandleEvents(a.EvN);
        // 練習戦は手元だけ (自分の船の状態を配らない)
        if (_respawnAt < 0 && !Spar.On && !FilmKit.HoldsArena && FlightWire.SendDue)
        {
            float* so = stackalloc float[10];
            FlightNative.Get(_world, _local, so);
            FlightWire.SendState(new Vector3(so[0], so[1], so[2]), new Vector3(so[3], so[4], so[5]), new Quaternion(so[6], so[7], so[8], so[9]), LocalModel, LocalTeam, FlightNative.GetDodge(_world, _local));
        }
        float frameDt = Time.deltaTime;
        TickPass(frameDt);
        FlightSound.Tick(frameDt, _hud[8], _hud[9], LocalModel == 1 && MonsterRooted ? _hud[10] : -1f);
        FlightSound.TickScrape(frameDt);
        FlightCity.Tick(frameDt);
        FlightCity.Props(_camOut[0], _camOut[2]);
        Rites.Tick();
        TickShipValues();
        FlightCine.Tick();

        _statT += Time.deltaTime;
        if (_statT > 0.5f)
        {
            _statT = 0;
            FlightView.CheckAspect(_cam, Layer, _fov);
            float* lo = _shipOut + _local * 8;
            Stats = $"ship=({lo[0]:0.0},{lo[1]:0.0},{lo[2]:0.0}) q=({lo[3]:0.000},{lo[4]:0.000},{lo[5]:0.000},{lo[6]:0.000}) speed={_hud[0]:0} boost={_hud[1]:0.00} hp={_hud[2]:0.00} bolts={a.BoltN} steps={a.Steps} idle={_idleFrames} hits={_hits} kills={_kills} charge={_hud[6]:0.00} tailed={_hud[7]:0} grazes={_grazes} big={_bigShots} otherShots={_otherShots} hullSounds={_hullSounds} passSounds={_passSounds} cam={cp} fov={_fov:0} light0={(_lightPtr != null ? $"{_lightPtr[3]:0.0}/{_lightPtr[4]:0.00},{_lightPtr[5]:0.00}" : "none")}";
        }
    }

    private static int _hullSounds, _passSounds; // 船体に当たった音・すれ違いの音を鳴らした数 (確かめ用)
    private static int _bldSounds, _otherShots; // _otherShots = 他の船の砲声を鳴らした数 (確かめ用)

    // 自分の船の速さと向き (場面の座標)
    // 自分の船の所と向き (時戻しの控え)
    internal static bool LocalMotionPose(out Vector3 p, out Quaternion q)
    {
        p = default;
        q = Quaternion.identity;
        if (!Active || _shipOut == null || _local < 0) return false;
        float* o = _shipOut + _local * 8;
        if (o[7] <= 0.5f) return false;
        p = new Vector3(o[0], o[1], o[2]);
        q = new Quaternion(o[3], o[4], o[5], o[6]);
        return true;
    }

    // 化物の人の画面で、照準の輪に重なって見える線 (カメラから輪を通る)。体より手前は飛ばす
    internal static IntPtr WorldPtr => _world; // 確認用
    private static Vector3 AimCam, AimAt;
    private static float AimSkip;
    private static bool AimLineOk;
    internal static bool AimLine(out Vector3 from, out Vector3 dir)
    {
        from = dir = default;
        if (!Active || !AimLineOk) return false;
        var d = AimAt - AimCam;
        float l = d.magnitude;
        if (l < 1f) return false;
        dir = d / l;
        from = AimCam + dir * AimSkip;
        return true;
    }

    internal static bool LocalMotion(out Vector3 v, out Quaternion q)
    {
        v = default; q = default;
        if (!Active || _world == IntPtr.Zero) return false;
        float* o = stackalloc float[10];
        FlightNative.Get(_world, _local, o);
        v = new Vector3(o[3], o[4], o[5]);
        q = new Quaternion(o[6], o[7], o[8], o[9]);
        return true;
    }

    // ---- 席の人の画面の知らせ (FlightReact) が読む値 ----
    internal static float BoostLeft => _hud == null ? 0f : _hud[1];
    internal static float DodgeWait => _hud == null ? 0f : _hud[3]; // かわすの待ちの残り (1→0)
    internal static float BossDist { get; private set; } = -1f;      // 相手の化物までの距離 (いなければ負)
    private static float _bossX, _bossY, _bossZ, _aimX, _aimY, _aimZ;
    private static bool _aimOk;

    // カメラの右・上・前の軸で見た点 (場面の座標)
    private static void InView(float x, float y, float z, out float r, out float u, out float f)
    {
        float vx = x - _camOut[0], vy = y - _camOut[1], vz = z - _camOut[2], a = _camOut[3], b = _camOut[4], c = _camOut[5], w = _camOut[6];
        r = vx * (1f - 2f * (b * b + c * c)) + vy * 2f * (a * b + w * c) + vz * 2f * (a * c - w * b);
        u = vx * 2f * (a * b - w * c) + vy * (1f - 2f * (a * a + c * c)) + vz * 2f * (b * c + w * a);
        f = vx * 2f * (a * c + w * b) + vy * 2f * (b * c - w * a) + vz * (1f - 2f * (a * a + b * b));
    }

    // 奥の照準の画面の中での位置 (−1..1)。画面の外なら偽
    internal static bool AimOnScreen(out float nx, out float ny)
    {
        nx = ny = 0f;
        if (!_aimOk || _retDark || _camOut == null) return false;
        InView(_aimX, _aimY, _aimZ, out float r, out float u, out float f);
        if (f < 1f) return false;
        float th = MathF.Tan(_fov * 0.008726646f);
        nx = r / (f * th * _foeAspect); ny = u / (f * th);
        return MathF.Abs(nx) < 0.95f && MathF.Abs(ny) < 0.95f;
    }

    // 化物のいる向き (画面の上での角度・ラジアン)。正面にいる時は上から、後ろなら下からとして見せる
    internal static bool BossAngle(out float ang)
    {
        ang = 0f;
        if (BossDist <= 0f || _camOut == null) return false;
        InView(_bossX, _bossY, _bossZ, out float r, out float u, out float f);
        ang = MathF.Atan2(u + f * 0.6f, r);
        return true;
    }

    // 世界の水平の向きが、画面の右側か
    internal static bool ScreenRight(float dx, float dz)
    {
        if (_camOut == null) return true;
        InView(_camOut[0] + dx, _camOut[1], _camOut[2] + dz, out float r, out _, out _);
        return r >= 0f;
    }

    // 自分の船の前の向き (確かめ用)
    internal static Vector3 LocalShipForward
    {
        get
        {
            if (_shipOut == null || _local < 0) return Vector3.forward;
            float* lo = _shipOut + _local * 8;
            return new Quaternion(lo[3], lo[4], lo[5], lo[6]) * Vector3.forward;
        }
    }

    // 自分の船の位置 (場面の中・シムと同じ座標)
    // 毎フレーム読む所向け (Vector3 を作らない)
    internal static bool LocalShipXyz(out float x, out float y, out float z)
    {
        x = y = z = 0f;
        if (_shipOut == null || _local < 0) return false;
        float* lo = _shipOut + _local * 8;
        x = lo[0]; y = lo[1]; z = lo[2];
        return true;
    }

    internal static Vector3 LocalShipPos
    {
        get
        {
            if (_shipOut == null || _local < 0) return Vector3.zero;
            float* lo = _shipOut + _local * 8;
            return new Vector3(lo[0], lo[1], lo[2]);
        }
    }

    private static Vector3 LocalSpawnPos => SpawnAt ?? (LocalTeam == 0 ? new Vector3(0, 0, -260) : new Vector3(0, 0, 260));
    private static Quaternion LocalSpawnRot => SpawnRot ?? (LocalTeam == 0 ? Quaternion.identity : Quaternion.Euler(0, 180f, 0));
    // 戦いが決める自分の出る所 (null = 確かめ用の既定)
    internal static Vector3? SpawnAt;
    internal static Vector3? TargetAt; // 確かめ用: 1 つ目の的 (化物) を出す所
    internal static Quaternion? SpawnRot;

    // 化物 (形 1) の大きさの倍率と、根を張って動かないか (街の戦い)。Enter の前に決める
    internal static float MonsterScale = 1f;
    internal static bool MonsterAnchored;
    // 化物が根を張っているか (戦いの間は 3D の外にいるホストも根を張った寸法で確かめる)
    internal static bool MonsterRooted => MonsterAnchored || Battle.Active;

    // 船を出す (C++)。化物を根付かせる時は出すたびに付け直す (出すと C++ の船の欄は消える)
    private static void NativeSpawn(int idx, int model, int team, int remote, float* p, float* q, float hp)
    {
        FlightNative.Spawn(_world, idx, model, team, remote, p, q, hp);
        if (model == 1 && MonsterAnchored) FlightNative.Anchor(_world, idx, 1);
    }

    internal static bool SlotIs(int slot, int pid) => Active && slot >= 0 && slot < SlotPid.Length && SlotPid[slot] == pid && ShipT[slot] is not null;

    // 遠くの操縦者 pid の船を出す (同じ形で既にあれば出し直す)。番号を返す (空きが無ければ -1)
    internal static int RemoteSlot(int pid, int model, int team, Vector3 p, Quaternion q)
    {
        // 映像の場面に、まだ前の 3D にいる人の船や化物を混ぜない
        if (!Active || _world == IntPtr.Zero || FilmKit.HoldsArena) return -1;
        float* pp = stackalloc float[3] { p.x, p.y, p.z };
        float* qq = stackalloc float[4] { q.x, q.y, q.z, q.w };
        for (int k = 0; k < SlotPid.Length; k++)
        {
            if (SlotPid[k] != pid) continue;
            if (ShipT[k] is not null && ShipModel[k] == model)
            {
                NativeSpawn(k, model, team, 1, pp, qq, MaxHp(model));
                Hp[k] = MaxHp(model);
                return k;
            }
            RemoteGone(k);
        }
        for (int k = 0; k < FlightNative.MaxShips; k++)
        {
            if (k == _local || ShipT[k] is not null) continue;
            Spawn(k, model, p, q, MaxHp(model), team, true);
            SlotPid[k] = pid;
            Plugin.Logger.LogInfo($"flight: remote pilot {pid} -> ship {k} model={model} team={team}");
            return k;
        }
        return -1;
    }

    internal static void RemoteSnap(int slot, double t, Vector3 p, Vector3 v, Quaternion q)
    {
        float* pp = stackalloc float[3] { p.x, p.y, p.z };
        float* vv = stackalloc float[3] { v.x, v.y, v.z };
        float* qq = stackalloc float[4] { q.x, q.y, q.z, q.w };
        FlightNative.Snap(_world, slot, t, pp, vv, qq);
    }

    // 遠くの化物の顎と舌 (部品を動かすだけ)
    internal static void RemoteMonster(int slot, float jaw, float tongue)
    {
        if (!Active || _world == IntPtr.Zero) return;
        FlightNative.Aux(_world, slot, FlightNative.AuxHatch, jaw);
        FlightNative.Aux(_world, slot, FlightNative.AuxAimPitch, tongue);
        if ((uint)slot < (uint)RiteBeam.Length) { RiteBeam[slot] = tongue; RiteBeamAt[slot] = Time.time; }
    }

    // 化物の技が当たった船 (pid = 受けた人・from = 化物の人): 当たった側が裂け、化物から離れる向きへ押されて揺れる。
    // push = 自分の船を本当に押し出す (受けた本人の画面だけ)
    // ram = 突進にはね飛ばされた (突進の線の外へ飛び、きりもみになる)
    internal static void StrikeImpact(int pid, int from, float power, bool push, int kind, bool ram = false)
    {
        if (!Active || _world == IntPtr.Zero) return;
        var lp = PlayerControl.LocalPlayer;
        int me = lp ? lp.PlayerId : -1;
        int ts = pid == me ? _local : SlotOf(pid), fs = from == me ? _local : SlotOf(from);
        if (ts < 0 || fs < 0 || ts == fs) return;
        float* a = _shipOut + ts * 8, b = _shipOut + fs * 8;
        float dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
        float l = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (l < 1e-3f) return;
        float* d = stackalloc float[3] { dx / l, dy / l, dz / l };
        // 1 = 自分の船を押し出す・2 = 押し出さないが自分の船 (画面が揺れて傾く)
        if (ram) RamDir(a, d);
        if (ram && pid == me) FlightReact.NoteRam();
        FlightNative.Breach(_world, ts, d, power, (push ? 1 : pid == me ? 2 : 0) | (ram ? 4 : 0));
        // 技ごとの船体の音: 船に乗る人には中で聞く音・ほかの人 (化物の人) には当たった所から届くこもった音
        FlightSound.Struck(kind, power > 1f ? 1f : 0.6f + 0.4f * power, pid == me, push, a[0], a[1], a[2]);
    }

    internal static bool DebugHurt(int slot, string op, float v, bool push)
    {
        if (!Active || _world == IntPtr.Zero || slot < 0 || slot >= _shipN || ShipT[slot] is null) return false;
        if (op == "hp") { Hp[slot] = MaxHp(ShipModel[slot]) * v; FlightNative.Hp(_world, slot, Hp[slot]); return true; }
        if (op == "wreck") { Sink(slot); return true; }
        if (op == "scars")
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < FlightNative.MaxScars && _scarPtr != null; i++) { float* q = _scarPtr + (slot * FlightNative.MaxScars + i) * 4; sb.Append($" ({q[0]:0.0},{q[1]:0.0},{q[2]:0.0},{q[3]:0.00})"); }
            Plugin.Logger.LogInfo("flight scars" + sb);
            return true;
        }
        if (op == "dents")
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < FlightNative.MaxDents && _dentPtr != null && slot < FlightNative.PartShips; i++) { float* q = _dentPtr + (slot * FlightNative.MaxDents + i) * 8; if (q[3] > 0f) sb.Append($" p=({q[0]:0.0},{q[1]:0.0},{q[2]:0.0}) R={q[3]:0.0} a=({q[4]:0.00},{q[5]:0.00},{q[6]:0.00}) d={q[7]:0.00}"); }
            for (int i = 0; i < FlightNative.MaxCracks && _crackPtr != null; i++) { float* q = _crackPtr + i * 8; if (q[3] > 0f) sb.Append($" crack=({q[0]:0},{q[1]:0},{q[2]:0}) R={q[3]:0.0} n=({q[4]:0.0},{q[5]:0.0},{q[6]:0.0}) w={q[7]:0.00}"); }
            Plugin.Logger.LogInfo("flight dents" + sb);
            return true;
        }
        // 押す向き = 他の船からこの船へ (他に船が無ければ船の後ろへ)
        float* a = _shipOut + slot * 8;
        int other = slot == _local ? (_shipN > 1 ? (_local == 0 ? 1 : 0) : -1) : _local;
        float dx = 0, dy = 0, dz = -1;
        if (other >= 0) { float* b = _shipOut + other * 8; dx = a[0] - b[0]; dy = a[1] - b[1]; dz = a[2] - b[2]; }
        float l = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (l < 1e-3f) { dx = 0; dy = 0; dz = -1; l = 1; }
        float* d = stackalloc float[3] { dx / l, dy / l, dz / l };
        FlightNative.Breach(_world, slot, d, v, push ? 1 : 0);
        return true;
    }

    // 遠くの操縦者 pid の船の番号 (無ければ -1)
    internal static int SlotOf(int pid)
    {
        if (!Active || pid < 0) return -1;
        for (int k = 0; k < SlotPid.Length; k++) if (SlotPid[k] == pid && ShipT[k] is not null) return k;
        return -1;
    }

    // 番号 slot の船の今の状態 (位置 3・速さ 3・向き 4 を s へ)。無い・落ちた船は false
    internal static bool SlotState(int slot, float* s)
    {
        if (!Active || _world == IntPtr.Zero || slot < 0 || slot >= FlightNative.MaxShips || ShipT[slot] is null || Hp[slot] <= 0) return false;
        FlightNative.Get(_world, slot, s);
        return true;
    }

    internal static void RemoteDodge(int slot, float signedT)
    {
        if (!Active || Hp[slot] <= 0) return;
        FlightNative.SetDodge(_world, slot, signedT);
    }

    internal static void RemoteFire(int slot, bool big)
    {
        if (!Active || Hp[slot] <= 0) return;
        FlightNative.Fire(_world, slot, big ? 1 : 0);
    }

    internal static void RemoteHp(int slot, float hp)
    {
        bool was = Hp[slot] > 0;
        Hp[slot] = hp;
        FlightNative.Hp(_world, slot, hp);
        if (was && hp <= 0) Sink(slot);
    }

    internal static void RemoteGone(int slot)
    {
        if (slot < 0 || slot >= SlotPid.Length) return;
        SlotPid[slot] = -1;
        if (_world != IntPtr.Zero) FlightNative.Despawn(_world, slot);
        if (ShipT[slot] is not null) UnityEngine.Object.Destroy(ShipT[slot].gameObject);
        ShipT[slot] = null;
        ShipR[slot] = null;
    }

    // ホストが配った自分の耐久
    internal static void LocalHpFromHost(float hp)
    {
        if (!Active || _respawnAt > 0) return;
        Hp[_local] = hp;
        FlightNative.Hp(_world, _local, hp);
        if (hp > 0) return;
        Sink(_local);
        // 化物との戦いでは落ちたら戦いが終わる (出し直さない)
        if (!Battle.Fighting && !RetreatFilm.On) _respawnAt = FlightWire.Mono() + FlightWire.RespawnSec;
    }

    // 落ちた船の真ん中で爆発させてから消す (閃光の陰で消えるので途切れが見えない)
    private static void Sink(int slot)
    {
        // 化物は力尽きても倒れない (そのまま退く映像へ続く・練習戦では動きを止めて残る)
        if (ShipModel[slot] == 1 && (Battle.Fighting || RetreatFilm.On)) return;
        float* so = _shipOut + slot * 8;
        FlightNative.Wreck(_world, slot);
        FlightNative.Explode(_world, so, ShipModel[slot] == 0 ? 1.2f : 2.0f);
        FlightNative.Despawn(_world, slot);
    }

    private static void RespawnLocal()
    {
        _respawnAt = -1;
        var p = LocalSpawnPos;
        var q = LocalSpawnRot;
        float* pp = stackalloc float[3] { p.x, p.y, p.z };
        float* qq = stackalloc float[4] { q.x, q.y, q.z, q.w };
        NativeSpawn(_local, LocalModel, LocalTeam, 0, pp, qq, MaxHp(LocalModel));
        Hp[_local] = MaxHp(LocalModel);
        FlightWire.NoteSpawn();
    }

    // 練習戦: 自分の船の番号・自分 (化物) の耐久を手元で決める・相手の船が技を受けて裂ける
    internal static int LocalSlot => _local;
    internal static void SparLocalHp(float hp)
    {
        if (!Active || _world == IntPtr.Zero) return;
        Hp[_local] = hp;
        FlightNative.Hp(_world, _local, hp);
        if (hp <= 0) Sink(_local);
    }
    // 自分の船が横転でかわしている最中か (横転の待ちの残りから読む: 待ちは横転の始めに満ち、横転はその頭の dodgeTime 秒)
    internal static bool LocalDodging
    {
        get
        {
            if (!Active || _hud == null) return false;
            float cool = FlightParams.Get("dodgeCool");
            return cool > 0f && _hud[3] > 1f - FlightParams.Get("dodgeTime") / cool;
        }
    }

    // 船側の練習戦: 自分の船が相手の化物 (番号 from) の技を受けた。化物から離れる向きへ裂けて揺れ、push なら本当に押し出される
    internal static void SparStruck(int from, float power, bool push, int kind, bool ram = false)
    {
        if (!Active || _world == IntPtr.Zero || from < 0 || from == _local || ShipT[from] is null) return;
        float* a = _shipOut + _local * 8, b = _shipOut + from * 8;
        float dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
        float l = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (l < 1e-3f) return;
        float* d = stackalloc float[3] { dx / l, dy / l, dz / l };
        if (ram) RamDir(a, d);
        if (ram) FlightReact.NoteRam();
        FlightNative.Breach(_world, _local, d, power, (push ? 1 : 2) | (ram ? 4 : 0));
        FlightSound.Struck(kind, power > 1f ? 1f : 0.6f + 0.4f * power, true, push);
    }

    private static void RamDir(float* ship, float* d)
    {
        if (Lunge.ThrowDir(ship[0], ship[1], ship[2], out float x, out float y, out float z)) { d[0] = x; d[1] = y; d[2] = z; }
    }

    internal static void SparImpact(int slot, float power, int kind, bool ram = false)
    {
        if (!Active || _world == IntPtr.Zero || slot < 0 || slot == _local || ShipT[slot] is null) return;
        float* a = _shipOut + slot * 8, b = _shipOut + _local * 8;
        float dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
        float l = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (l < 1e-3f) return;
        float* d = stackalloc float[3] { dx / l, dy / l, dz / l };
        if (ram) RamDir(a, d);
        FlightNative.Breach(_world, slot, d, power, ram ? 4 : 0);
        FlightSound.Struck(kind, power > 1f ? 1f : 0.6f + 0.4f * power, false, false, a[0], a[1], a[2]);
    }

    internal static float SlotHp(int slot) => slot >= 0 && slot < Hp.Length ? Hp[slot] : 0f;

    internal static string SlotPos(int slot)
    {
        if (_shipOut == null || slot < 0 || slot >= FlightNative.MaxShips) return "-";
        float* o = _shipOut + slot * 8;
        return $"({o[0]:0},{o[1]:0},{o[2]:0})";
    }

    // 見ている所 (カメラ) からの距離
    // カメラの場面の位置 (前のフレームの値)
    internal static bool CamXyz(out float x, out float y, out float z)
    {
        x = y = z = 0f;
        if (_camOut == null) return false;
        x = _camOut[0]; y = _camOut[1]; z = _camOut[2];
        return true;
    }

    private static float CamDist(float x, float y, float z)
    {
        float dx = x - _camOut[0], dy = y - _camOut[1], dz = z - _camOut[2];
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    // 他の機体がカメラのすぐ横を抜ける音と、映像の間の噴射の音の大きさ。
    // 抜けた = 近づいていた機体が 110 より内側で離れ始めた (速さ 160 以上)。カメラが切り替わったフレームは数えない
    private static readonly float[] PassDist = new float[FlightNative.MaxShips];
    private static readonly float[] PassWait = new float[FlightNative.MaxShips];
    private static readonly bool[] PassClosing = new bool[FlightNative.MaxShips];
    private static float _passCx, _passCy, _passCz, _nearRate;
    internal static float NearJetReach = 900f, NearJetLevel = 0.6f; // 他の船の噴射が聞こえる距離と大きさ
    private static void TickPass(float dt)
    {
        if (dt <= 1e-5f) return;
        float cx = _camOut[0], cy = _camOut[1], cz = _camOut[2];
        float jx = cx - _passCx, jy = cy - _passCy, jz = cz - _passCz;
        bool cut = jx * jx + jy * jy + jz * jz > 150f * 150f;
        _passCx = cx; _passCy = cy; _passCz = cz;
        int near = -1;
        float nearD = NearJetReach, nearRate = 0f;
        for (int s = 0; s < FlightNative.MaxShips; s++)
        {
            if (PassWait[s] > 0f) PassWait[s] -= dt;
            if (s == _local || ShipT[s] is null) { PassDist[s] = -1f; continue; }
            float* o = _shipOut + s * 8;
            float d = CamDist(o[0], o[1], o[2]);
            float prev = PassDist[s];
            PassDist[s] = d;
            if (cut || prev < 0f) { PassClosing[s] = false; continue; }
            float rate = (d - prev) / dt;
            if (d < nearD && ShipModel[s] != 1 && o[7] > 0.5f) { near = s; nearD = d; nearRate = rate; }
            if (rate < -160f) PassClosing[s] = true;
            else if (rate > 160f && PassClosing[s])
            {
                PassClosing[s] = false;
                // 映像の間は台本が、一番近づく時刻に山を合わせた音を鳴らす
                if (d < 110f && PassWait[s] <= 0f && !FlightCine.On) { PassWait[s] = 1.2f; FlightSound.Flyby(1f - 0.6f * d / 110f); _passSounds++; }
            }
        }
        // 一番近い他の船の噴射 (映像の間は台本が鳴らす)。向き = 船首がカメラを向いているほど 1・左右 = カメラの右の側なら正
        if (near >= 0 && !FlightCine.On)
        {
            float* o = _shipOut + near * 8;
            float dx = cx - o[0], dy = cy - o[1], dz = cz - o[2], inv = nearD > 1e-3f ? 1f / nearD : 0f;
            float qx = o[3], qy = o[4], qz = o[5], qw = o[6];
            float fx = 2f * (qx * qz + qw * qy), fy = 2f * (qy * qz - qw * qx), fz = 1f - 2f * (qx * qx + qy * qy);
            float cqx = _camOut[3], cqy = _camOut[4], cqz = _camOut[5], cqw = _camOut[6];
            float rx = 1f - 2f * (cqy * cqy + cqz * cqz), ry = 2f * (cqx * cqy + cqw * cqz), rz = 2f * (cqx * cqz - cqw * cqy);
            float pan = -(dx * rx + dy * ry + dz * rz) * inv * 0.8f * Math.Clamp((nearD - 6f) / 44f, 0f, 1f);
            _nearRate += (nearRate - _nearRate) * (1f - MathF.Exp(-dt * 12f));
            FlightSound.NearJet(NearJetLevel, nearD, -_nearRate, (fx * dx + fy * dy + fz * dz) * inv, pan);
        }
        else { FlightSound.NearJet(0f, 0f, 0f, 0f, 0f); _nearRate = 0f; }
        float g = 1f;
        if (FlightCine.On && _local >= 0)
        {
            float* lo = _shipOut + _local * 8;
            g = Math.Clamp(1.2f - CamDist(lo[0], lo[1], lo[2]) / 380f, 0f, 1f);
        }
        FlightSound.EngineGain = g;
    }

    private static void HandleEvents(int n)
    {
        // 主砲は砲口ごとに出来事が来るので、音は船ごとに 1 フレーム 1 回
        int fired = 0;
        _bldSounds = 0;
        for (int i = 0; i < n; i++)
        {
            var e = _ev[i];
            if (e.Kind == (int)FlightNative.Ev.Fire && e.A >= 0 && e.A < 30 && (fired & (1 << e.A)) == 0)
            {
                fired |= 1 << e.A;
                if (e.A == _local) FlightWire.NoteFire(e.C == 1);
                float vol = 1f;
                if (e.A != _local)
                {
                    // 他の船の砲声は離れるほど小さく (400 で聞こえなくなる)。根を張った大きな化物の人は、巣のまわりを飛ぶ船の砲声が届く
                    float* lo = _shipOut + _local * 8;
                    float dx = e.X - lo[0], dy = e.Y - lo[1], dz = e.Z - lo[2];
                    float d = (float)System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    vol = 0.6f * (1f - d / (LocalModel == 1 && MonsterRooted ? 1600f : 400f));
                }
                if (vol > 0.02f)
                {
                    if (e.A == _local) FlightSound.Fire(e.C == 1, vol);
                    else { FlightSound.Fire(e.C == 1, vol, false, e.X, e.Y, e.Z); _otherShots++; }
                }
            }
            if (e.Kind == (int)FlightNative.Ev.Abyss) { MonsterFx.OnAbyss(e.C); FlightSound.Abyss(e.C, new Vector3(e.X, e.Y, e.Z), LocalShipPos, e.A == _local); continue; }
            if (e.Kind == (int)FlightNative.Ev.Graze) { if (e.A == _local) _grazes++; continue; }
            if (e.Kind == (int)FlightNative.Ev.Whiz) { FlightSound.Whiz(e.X, e.Y, e.Z, 1f - e.F / 48f, true); continue; }
            if (e.Kind == (int)FlightNative.Ev.Cine) { CineLastEvent = e.A; continue; }
            // 船が爆ぜた (F = 大きさ・C の 1 = 遅れて続く小さな爆発でない)。小さな爆発 (被弾・車・ビル) はそれぞれの音が鳴る
            if (e.Kind == (int)FlightNative.Ev.Boom)
            {
                if (e.C == 1 && e.F >= 0.9f) FlightSound.Boom(e.F, CamDist(e.X, e.Y, e.Z), e.X, e.Y, e.Z);
                continue;
            }
            // 自分の船のへこみと、ぶつけた壁のひび: 戦いの間は 3D にいる他の人の画面にも出す
            if (e.Kind == (int)FlightNative.Ev.Dent) { if (e.A == _local && Battle.Active) Battle.NoteDent(new Vector3(e.X, e.Y, e.Z), UnpackDir(e.B), e.F); continue; }
            if (e.Kind == (int)FlightNative.Ev.Crack) { if (Battle.Active) Battle.NoteCrack(new Vector3(e.X, e.Y, e.Z), UnpackDir(e.B), e.F, e.A, e.C); continue; }
            // 映像の間は鳴らさない: 船の速さは台本の軌道から決まり、操縦していなくても (カットの頭・衝撃で押し戻された時など)
            // 巡航を越えるたびに点火の出来事が出る。映像の噴射の音は台本が鳴らす
            if (e.Kind == (int)FlightNative.Ev.Ignite) { if (e.A == _local && !FlightCine.Rolling) FlightSound.Ignite(); continue; }
            // 崩れたビルの塊が地面や下の階を打った (F = 強さ 0..1.5)
            if (e.Kind == (int)FlightNative.Ev.Rubble) { FlightCity.OnRubble(e.X, e.Y, e.Z, e.F); continue; }
            if (e.Kind == (int)FlightNative.Ev.Scrape)
            {
                if (e.A == _local) { if (e.C == 1) FlightSound.Crash(e.F); else FlightSound.Scrape(e.F); }
                continue;
            }
            if (e.Kind == (int)FlightNative.Ev.Building)
            {
                // 戦いの間は自分の弾と自分の船の削りだけをホストへ送り、燃える/崩れるはホストが配る (全員の街を揃える)。
                // 一人で飛ぶ時はその場で削る
                // 撃った船 (e.A) から当たった所への向きと当たった高さで、高い棟の折れる高さと倒れる向きが決まる
                // (戦いの間に他人の弾の出来事では何も作らない)
                // 崩れた塊が隣の棟を打った削り (0x80000) は塊の動きが画面ごとに違うので、席の人 (いなければ化物の人) の画面だけが送る
                bool debris = (e.C & 0x80000) != 0;
                bool mineBld = (e.C & 0x10000) != 0 || ((e.C & 0x20000) != 0 && e.A == _local)
                    || (debris && (Battle.LocalSeated || (Battle.SeatPid < 0 && Battle.LocalIsAbyss)));
                // 退けた後の映像の間も戦いの街のまま (同期しない削りを作らない)
                if ((!Battle.Active && !RetreatFilm.On) || mineBld)
                {
                    // 光の柱は当てていた秒で届く (削る速さは棟の大きさで決まる)
                    float dmg = (e.C & 0x40000) != 0 ? e.F * FlightCity.BeamRate(e.B) : e.F;
                    float* so = _shipOut + Math.Clamp(e.A, 0, FlightNative.MaxShips - 1) * 8;
                    var hit = new Vector3(e.X, e.Y, e.Z);
                    // 塊の打ちには撃った所が無い (倒れる向きは棟の真ん中から決まる)
                    var from = debris ? hit : new Vector3(so[0], so[1], so[2]);
                    if (Battle.Active)
                    {
                        FlightCity.HitCode(e.B, hit, from, out byte hh, out byte hd);
                        CitySync.Note(e.B, dmg, hh, hd);
                    }
                    else FlightCity.Damage(e.B, dmg, hit, from);
                }
                // 船がぶつかった削れ (0x20000) は擦れ/衝突の音が鳴るので、弾の当たりだけ鳴らす (1 フレームに 2 つまで)
                if ((e.C & 0xA0000) != 0 || _bldSounds >= 2) continue;
                float* lo = _shipOut + _local * 8;
                float dx = e.X - lo[0], dy = e.Y - lo[1], dz = e.Z - lo[2];
                float d = (float)System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
                float vol = 1f - d / 700f;
                if (vol > 0.03f) { FlightSound.BuildingHit(vol, e.X, e.Y, e.Z); _bldSounds++; }
                continue;
            }
            if (e.Kind == (int)FlightNative.Ev.Ground)
            {
                // 路面に当たった: 車なら燃やす (今は自分の画面だけで決める・通信の段でホストが持つ形にする)。路面だけなら軽い砕けの音・
                // 川面 (C の 2) なら水の音 (車は無い)
                if ((e.C & 2) != 0)
                {
                    if (_bldSounds >= 2) continue;
                    float* lw = _shipOut + _local * 8;
                    float wx = e.X - lw[0], wy = e.Y - lw[1], wz = e.Z - lw[2];
                    float wv = 0.7f * (1f - (float)System.Math.Sqrt(wx * wx + wy * wy + wz * wz) / 650f);
                    if (wv > 0.03f) { FlightSound.Splash(wv, e.X, e.Y, e.Z); _bldSounds++; }
                    continue;
                }
                var at = new Vector3(e.X, e.Y, e.Z);
                // 車は高さがあるので、浅い角度の弾は路面に落ちる手前で車体を抜ける。撃った船の方へ戻って車体の高さも見る
                float* sh = _shipOut + (e.A >= 0 && e.A < FlightNative.MaxShips ? e.A : _local) * 8;
                if (FlightCity.Active && FlightCars.Hit(at, sh[0], sh[1], sh[2])) continue;
                if ((e.C & 1) != 0) FlightCars.Burst(at, 45f);
                if (_bldSounds >= 2) continue;
                float* lo = _shipOut + _local * 8;
                float dx = e.X - lo[0], dy = e.Y - lo[1], dz = e.Z - lo[2];
                float vol = 0.6f * (1f - (float)System.Math.Sqrt(dx * dx + dy * dy + dz * dz) / 600f);
                if (vol > 0.03f) { FlightSound.BuildingHit(vol, e.X, e.Y, e.Z); _bldSounds++; }
                continue;
            }
            if (e.Kind == (int)FlightNative.Ev.Fire) { if (e.C == 1 && e.A == _local) _bigShots++; continue; }
            if (e.Kind != (int)FlightNative.Ev.Hit) continue;
            int target = e.B;
            if (e.A >= 0 && target >= 0 && target < FlightNative.MaxShips && ShipModel[target] != 1)
            {
                // 船体に当たった音: 見ている人の乗る船ならそのまま (映像の間はカメラからの距離で絞る)、他の船は離れるほど小さく
                bool own = target == _local;
                float hv = own && !FlightCine.On ? 1f : (own ? 1.15f : 0.9f) * (1f - CamDist(e.X, e.Y, e.Z) / (own ? 700f : 420f));
                if (hv > 0.04f && FlightSound.HullHit(hv > 1f ? 1f : hv, own, e.X, e.Y, e.Z)) _hullSounds++;
            }
            // 化物の体に弾が当たった音 (どの画面でも・カメラから離れるほど小さく)
            if (e.A >= 0 && target >= 0 && target < FlightNative.MaxShips && ShipModel[target] == 1)
            {
                float mv = 1.1f * (1f - CamDist(e.X, e.Y, e.Z) / 2600f);
                if (mv > 0.04f) FlightSound.MonsterHit(mv > 1f ? 1f : mv, e.X, e.Y, e.Z, target == _local);
            }
            bool mine = (e.C & 0x10000) != 0;
            if (target < 0 || target >= FlightNative.MaxShips) continue;
            if (e.A < 0 && target == _local) FlightReact.NoteCrash();
            // 弾が化物に当たった印 (口と目 = 弱点は色を替える)
            if (mine && ShipModel[target] == 1) FlightReact.NoteHit((e.C & 0xFFFF) is 1 or 2);
            // 自分の船がビルにぶつかった傷 (撃った船が無い)。戦いの間の船体の耐久はホストが持つので、席の人が送る
            if (e.A < 0 && target == _local && Battle.LocalSeated)
            {
                Battle.NoteCrash(e.F, e.C & 0xFF);
                continue;
            }
            // 遠くの操縦者が絡む当たり: 自分の弾ならホストへ知らせる。耐久はホストが配る (手元では減らさない)
            int shooterPid = e.A >= 0 && e.A < FlightNative.MaxShips ? SlotPid[e.A] : -1;
            if (SlotPid[target] >= 0)
            {
                // 船側の練習戦の相手の化物: 手元で傷を数える (何も送らない)
                if (Spar.Pilot && SlotPid[target] == Spar.BotPid) { if (mine) { _hits++; Spar.PilotHit(e.F, e.C & 0xFFFF); } continue; }
                if (mine) { _hits++; FlightWire.NoteHit(SlotPid[target], e.F, e.C & 0xFFFF); }
                continue;
            }
            if (target == _local && shooterPid >= 0) continue;
            // 的 (操縦者のいない船) との当たりはその場で耐久を減らす
            if (mine || e.A == _local || target == _local)
            {
                _hits++;
                Hp[target] -= e.F;
                FlightNative.Hp(_world, target, Hp[target]);
                if (Hp[target] <= 0 && target != _local)
                {
                    // 落ちた船の真ん中で爆発させてから消す (閃光の陰で消えるので途切れが見えない)
                    float* so = _shipOut + target * 8;
                    FlightNative.Wreck(_world, target);
                    FlightNative.Explode(_world, so, ShipModel[target] == 0 ? 1.2f : 2.0f);
                    FlightNative.Despawn(_world, target);
                    _kills++;
                }
            }
        }
    }

    // 確かめ用: 自分が船の時に、的の化物に柱を 1 本撃たせる (遠くの化物の柱と同じ道 = 顎と柱の値を渡す)。
    // 化物の手元と同じ時間割: 溜め 0.9 秒 → 伸び 0.35 秒 → 1.4 秒出して → 0.6 秒で薄れ → 0.45 秒で目の光が消える
    private static float _dummyBeamT = -1f;
    internal static bool DebugDummyBeam()
    {
        if (!Active || LocalModel == 1) return false;
        _dummyBeamT = 0f;
        return true;
    }

    private static void DummyBeam(float dt)
    {
        float t = _dummyBeamT += dt;
        const float t1 = Monster.ChargeSec, t2 = t1 + 0.35f, t3 = t2 + 1.4f, t4 = t3 + 0.6f, t5 = t4 + 0.45f;
        float v;
        if (t < t1) { float e = t / t1; v = 0.3f * e * e; }
        else if (t < t2) { float e = 1f - (t - t1) / (t2 - t1); v = 0.3f + 0.7f * (1f - e * e); }
        else if (t < t3) v = 1f;
        else if (t < t4) { float e = (t - t3) / (t4 - t3); v = 0.3f + 0.7f * (1f - e * e); }
        else if (t < t5) v = 0.3f * (1f - (t - t4) / (t5 - t4));
        else { v = 0f; _dummyBeamT = -1f; }
        for (int k = 0; k < _shipN; k++)
            if (k != _local && ShipModel[k] == 1 && ShipT[k] is not null)
            {
                FlightNative.Aux(_world, k, FlightNative.AuxAimPitch, v);
                FlightNative.Aux(_world, k, FlightNative.AuxHatch, v > 0f ? 0.6f : 0f);
                RiteBeam[k] = v; RiteBeamAt[k] = Time.time;
            }
    }

    private static float _drainT, _drainClock, _commsClock;
    internal static int CommsBlinks; // 確かめ用: 通信が落ちて照準が途切れた回数
    private static bool _retDark;

    // 吸われている間: 照準が不揃いに消えたり点いたりし、終わりに近いほど点いている時間が長い
    private static void TickDrain(float dt)
    {
        bool dark = false;
        if (_drainT > 0f)
        {
            _drainT -= dt;
            _drainClock += dt;
            float slot = MathF.Floor(_drainClock * 17f);
            float h = (float)((Math.Sin(slot * 12.9898) * 43758.5453) % 1.0);
            if (h < 0f) h += 1f;
            dark = _drainT > 0f && h < 0.25f + 0.45f * Math.Min(_drainT / 1.3f, 1f);
        }
        // 通信が落ちている間: 照準がときどき途切れる (吸われる時よりまばら)
        if (!dark && BattleComms.Down)
        {
            _commsClock += dt;
            float slot = MathF.Floor(_commsClock * 9f);
            float h = (float)((Math.Sin(slot * 78.233) * 43758.5453) % 1.0);
            if (h < 0f) h += 1f;
            dark = h < 0.18f;
        }
        if (CineHideAim || Awaken.On) dark = true;
        if (dark == _retDark || _ret1 is null) return;
        _retDark = dark;
        if (dark && BattleComms.Down) CommsBlinks++;
        _ret1.gameObject.SetActive(!dark);
        _ret2.gameObject.SetActive(!dark);
    }

    private static bool _bossHidden;

    private static void TickShipValues()
    {
        float dt = Time.deltaTime, now = Time.time;
        if (_bossHidden && MrpBundle.BossSkinSettled)
        {
            _bossHidden = false;
            for (int k = 0; k < _shipN; k++)
                if (ShipModel[k] == 1 && ShipR[k]) ShipR[k].enabled = true;
        }
        for (int k = 0; k < _shipN; k++)
        {
            // 変わる物が無い船は managed の比較だけで抜ける (Unity の物の生存確認は interop)
            float sh = ShipModel[k] == 0 && ShipTasks.ShieldOn ? 1f : 0f;
            // 棺の高まりは 1/48 刻みで渡す (動いている間も毎フレームは値を送り直さない)
            float rite = ShipModel[k] == 1 ? MathF.Round(NextRite(k, dt, now) * 48f) / 48f : 0f;
            if (Shield[k] == sh && Rite[k] == rite) continue;
            Rite[k] = rite;
            if (!ShipR[k]) continue;
            // 点く時は本編の光と同じくらいで (約 0.6 秒)・消える時は少し速く
            Shield[k] = sh > Shield[k] ? Math.Min(sh, Shield[k] + dt * 1.7f) : Math.Max(sh, Shield[k] - dt * 3f);
            SetBlock(k);
        }
        // 溜めの光は 1 フレームに 1 回だけ進める (化物が何体いても・居なくなった時は 0 へ戻る)
        ChargeGlow(_chargeIn, dt);
        _chargeIn = 0f;
    }

    // 花びらを流れ込む溜めの光と、柱の間の付け根の熱をシェーダへ渡す (x = 溜まり・y = 柱の伸び)。
    // 溜めているのは値が 0 から上がって柱が出るまでの間だけ (吐き終えて閉じる間は光を流さない)。
    // ほかの人の化物の値は 8 Hz で届くので、ならしてから 1/64 刻みで渡す (変わらない間は送り直さない)。
    // シェーダへ渡す値は 1 つなので、化物が複数いる時は一番進んでいる柱の値を使う (_chargeIn = このフレームの最大)
    private static float _chargeIn;
    private static readonly int _chargeId = Shader.PropertyToID("_MrpFltCharge");
    private static float _chargeC, _chargeE, _chargeSentC = -1f, _chargeSentE = -1f;
    private static bool _chargeRising;
    private static void ChargeGlow(float beam, float dt)
    {
        float e = Math.Clamp((beam - 0.3f) / 0.7f, 0f, 1f);
        if (beam < 0.02f) _chargeRising = true;
        else if (e > 0f) _chargeRising = false;
        float c = _chargeRising ? Math.Clamp(beam / 0.3f, 0f, 1f) : 0f;
        float k = Math.Min(1f, dt * 18f);
        _chargeC += (c - _chargeC) * k;
        _chargeE += (e - _chargeE) * k;
        float qc = MathF.Round(_chargeC * 64f) / 64f, qe = MathF.Round(_chargeE * 64f) / 64f;
        if (qc == _chargeSentC && qe == _chargeSentE) return;
        _chargeSentC = qc; _chargeSentE = qe;
        Shader.SetGlobalVector(_chargeId, new Vector4(qc, qe, 0f, 0f));
    }

    // 棺の高まりの次の値。柱の値 (溜め 0..0.3・伸び 0.3..1) が立つと 0.35 秒で 1 へ、無くなると 2.8 秒かけて 0 へ。
    // 技の無い間は 9〜15 秒ごとに 0.6 まで上がって戻る
    private static float NextRite(int k, float dt, float now)
    {
        // ほかの人の化物の値が 1 秒届かなければ柱は消えた物とする (途切れたまま棺が開きっぱなしにならない)
        float beam = k == _local ? Monster.Tongue : (now - RiteBeamAt[k] < 1f ? RiteBeam[k] : 0f);
        if (beam > _chargeIn) _chargeIn = beam;
        float target = beam > 0.02f ? 1f : 0f;
        if (target == 0f && now >= RiteNext[k])
        {
            if (now < RiteNext[k] + 1.6f) target = 0.6f;
            else RiteNext[k] = now + 9f + (k * 2.3f + now * 0.37f) % 6f;
        }
        // 技の間と直後はひとりでに高まらない
        if (beam > 0.02f) RiteNext[k] = now + 9f;
        float r = RiteRaw[k];
        r = r < target ? Math.Min(target, r + dt / 0.35f) : Math.Max(target, r - dt / 2.8f);
        RiteRaw[k] = r;
        return r;
    }

    // 船ごとの値 (シールドの光・動く部品の配列の始まり) は同じ塊で渡す (片方だけ入れると他方が消える)
    private static void SetBlock(int k)
    {
        if (!ShipR[k]) return;
        _mpb.SetFloat(_shieldId, Shield[k]);
        _mpb.SetFloat(_partBaseId, _partPtr != null && k < FlightNative.PartShips ? k * FlightNative.MaxParts * 2 : -1f);
        _mpb.SetFloat(_scarBaseId, _scarPtr != null ? k * FlightNative.MaxScars : -1f);
        _mpb.SetFloat(_dentBaseId, HasCrush(k) ? k * FlightNative.MaxDents * 2 : -1f);
        // 化物は姿が定まらない (かげろうの揺れ・残像・気配の膜をシェーダが描く)
        _mpb.SetFloat(_mirageId, ShipModel[k] == 1 ? 1f : 0f);
        _mpb.SetFloat(_riteId, Rite[k]);
        ShipR[k].SetPropertyBlock(_mpb);
    }

    // 化物の大技 (Rites) の値をシェーダへ: 狙いの世界の位置 xyz・w = 種類 × 100 + 始まってからの秒 (0 = 無し)。
    // 化物の形 (棺) と、根・幕・白菊の別の形 (rite.mrpm・巣の地面に置く) の両方が同じ値を読む。化物は場に 1 体なので全体の値で渡す
    // (描き手ごとの値の SetVector は Android の本編に無い)
    private static Vector4 _riteAct;
    private static int _riteActId;
    private static GameObject _riteGo;
    private static MeshRenderer _riteR;
    private static int _riteShown;
    private static bool _monsterWide;
    internal static void SetRite(int kind, Vector3 target, Vector3 origin, float elapsed)
    {
        // 毎フレーム呼ばれるので Unity の構造体の作り方と比べ方 (interop) を使わず、欄へ直接書く
        Vector4 act;
        act.x = kind == 0 ? 0f : Origin.x + target.x;
        act.y = kind == 0 ? 0f : Origin.y + target.y;
        act.z = kind == 0 ? 0f : Origin.z + target.z;
        act.w = kind == 0 ? 0f : kind * 100f + Math.Min(elapsed, 99f);
        if (kind != 0 || act.x != _riteAct.x || act.y != _riteAct.y || act.z != _riteAct.z || act.w != _riteAct.w)
        {
            _riteAct = act;
            if (_riteActId != 0) Shader.SetGlobalVector(_riteActId, act);
        }
        if (!Active || !_root) return;
        // 納棺と葬列は棺が化物から遠くへ飛ぶので、その間だけ化物の描く範囲を場の広さにする
        bool wide = kind == Rites.Encoffin || kind == Rites.Procession;
        if (wide != _monsterWide)
        {
            _monsterWide = wide;
            var mm = ModelBank.Get(1);
            if (mm != null && mm.Mesh) mm.Mesh.bounds = wide ? mm.Wide : mm.Rest;
        }
        // 根と幕と白菊の形は大技の間だけ描く (化物の位置は根を張って動かないので、始まりに 1 回置く)
        bool props = kind == Rites.Roots || kind == Rites.Curtain;
        if (props && !_riteGo)
        {
            var m = ModelBank.GetRite();
            if (m != null)
            {
                _riteGo = new GameObject("MrpFlightRite") { layer = Layer };
                _riteGo.transform.SetParent(_root.transform, false);
                _riteGo.AddComponent<MeshFilter>().sharedMesh = m.Mesh;
                _riteR = _riteGo.AddComponent<MeshRenderer>();
                _riteR.sharedMaterial = MrpBundle.FlightMaterials[0];
                _riteR.shadowCastingMode = ShadowCastingMode.Off;
                _riteR.receiveShadows = false;
                _riteR.enabled = false;
            }
        }
        if (!_riteR) return;
        int shown = props ? kind : 0;
        if (shown == _riteShown) return;
        _riteShown = shown;
        _riteR.enabled = shown != 0;
        if (shown == 0) return;
        _riteGo.transform.localPosition = new Vector3(origin.x, FlightCity.Ground, origin.z);
        // 値は変わらないので出す時に 1 回だけ (描き手は渡した中身を写して持つ)
        _mpb.SetFloat(_shieldId, 0f);
        _mpb.SetFloat(_partBaseId, -1f);
        _mpb.SetFloat(_scarBaseId, -1f);
        _mpb.SetFloat(_dentBaseId, -1f);
        _mpb.SetFloat(_mirageId, 0f);
        _mpb.SetFloat(_riteId, 0f);
        _riteR.SetPropertyBlock(_mpb);
    }

    // il2cpp の配列の中身の始まりを、添字で書いた値を読み返して確かめる (合わなければ部品は動かさない)
    private static void PartArray()
    {
        int n = FlightNative.PartShips * FlightNative.MaxParts * 2;
        if (_partArr == null || _partArr.Length != n)
        {
            _partArr = new Il2CppStructArray<Vector4>((long)n);
            _partPtr = null;
            var probe = new Vector4(1.5f, -2.25f, 3.125f, 7f);
            _partArr[1] = probe;
            float* p = (float*)(IL2CPP.Il2CppObjectBaseToPtrNotNull(_partArr) + 4 * IntPtr.Size);
            if (p[4] == probe.x && p[5] == probe.y && p[6] == probe.z && p[7] == probe.w) _partPtr = p;
            else Plugin.Logger.LogError("flight: part array layout mismatch (parts stay still)");
        }
        // 動かない形 (四元数 0,0,0,1・大きさ 1) で埋める
        for (int i = 0; i < n; i += 2)
        {
            _partArr[i] = new Vector4(0, 0, 0, 1);
            _partArr[i + 1] = new Vector4(0, 0, 0, 1);
        }
        Shader.SetGlobalVectorArray(_partsId, _partArr);
        LightArray();
        ScarArray();
        _dentArr = ZeroArray(_dentArr, FlightNative.PartShips * FlightNative.MaxDents * 2, ref _dentPtr, "dent");
        Shader.SetGlobalVectorArray(_dentsId, _dentArr);
        _crackArr = ZeroArray(_crackArr, FlightNative.MaxCracks * 2, ref _crackPtr, "crack");
        PushCracks();
    }

    // il2cpp の Vector4 の配列を作って 0 で埋め、中身の始まりを確かめる (合わなければ ptr = null で描かない)
    private static Il2CppStructArray<Vector4> ZeroArray(Il2CppStructArray<Vector4> arr, int n, ref float* ptr, string what)
    {
        if (arr == null || arr.Length != n)
        {
            arr = new Il2CppStructArray<Vector4>((long)n);
            ptr = null;
            var probe = new Vector4(1.5f, -2.25f, 3.125f, 7f);
            arr[1] = probe;
            float* p = (float*)(IL2CPP.Il2CppObjectBaseToPtrNotNull(arr) + 4 * IntPtr.Size);
            if (p[4] == probe.x && p[5] == probe.y && p[6] == probe.z && p[7] == probe.w) ptr = p;
            else Plugin.Logger.LogError($"flight: {what} array layout mismatch");
        }
        for (int i = 0; i < n; i++) arr[i] = Vector4.zero;
        return arr;
    }

    internal static void ApplyQuality()
    {
        if (_world != IntPtr.Zero) FlightNative.FxScale(_world, FlightQuality.FxScale);
        Shader.SetGlobalFloat(_detailId, FlightQuality.Detail);
        FlightCity.PickShader();
        FlightPost.ApplyMat();
    }

    // 確かめ用: 壁の点 at (法線 n) のまわりにひびを nc 個並べ、自分の船の前の方に向きの違う潰れを nd 個置く (重さの最悪の形を作る)
    internal static string DebugMarks(int nc, int nd, Vector3 at, Vector3 n)
    {
        if (!Active || _world == IntPtr.Zero || _local < 0) return "not active";
        var t = Vector3.Cross(n, Vector3.up).normalized;
        for (int i = 0; i < nc; i++)
        {
            int gx = i % 4 - 2, gy = i / 4 - 1;
            RemoteCrack(at + t * (gx * 14f) + Vector3.up * (gy * 14f), n, 60f, FlightCity.Nearest(at, 200f), 1000 + i * 37);
        }
        float* p = stackalloc float[3];
        float* a = stackalloc float[3];
        for (int i = 0; i < nd && _local < FlightNative.PartShips; i++)
        {
            float ang = (i - (nd - 1) * 0.5f) * 0.45f;
            p[0] = MathF.Sin(ang) * 14f; p[1] = 1f; p[2] = 20f + MathF.Cos(ang) * 1.5f;
            a[0] = -MathF.Sin(ang); a[1] = 0f; a[2] = -MathF.Cos(ang);
            FlightNative.AddDent(_world, _local, p, a, 40f);
        }
        return null;
    }

    // 船 k に壁で潰れた所があるか (潰れるのは番号 0..PartShips-1 の船だけ)
    private static bool HasCrush(int k)
    {
        if (_dentPtr == null || k < 0 || k >= FlightNative.PartShips) return false;
        for (int i = 0; i < FlightNative.MaxDents; i++) if (_dentPtr[(k * FlightNative.MaxDents + i) * 8 + 3] > 0f) return true;
        return false;
    }

    // ひびの配列と、シェーダが回す数 (後ろの空きは回さない) を渡す
    private static void PushCracks()
    {
        int last = 0;
        if (_crackPtr != null)
            for (int i = 0; i < FlightNative.MaxCracks; i++) if (_crackPtr[i * 8 + 3] > 0f) last = i + 1;
        Shader.SetGlobalFloat(_crackNId, last);
        Shader.SetGlobalVectorArray(_cracksId, _crackArr);
    }

    // 他の人の船のへこみ・他の人がぶつけた壁のひび (届いた電文から)
    internal static void RemoteDent(int pid, Vector3 lp, Vector3 dir, float vol)
    {
        if (!Active || _world == IntPtr.Zero) return;
        int slot = SlotOf(pid);
        if (slot < 0 || slot == _local || slot >= FlightNative.PartShips) return;
        float* p = stackalloc float[3] { lp.x, lp.y, lp.z };
        float* a = stackalloc float[3] { dir.x, dir.y, dir.z };
        FlightNative.AddDent(_world, slot, p, a, vol);
    }

    internal static void RemoteCrack(Vector3 at, Vector3 n, float impact, int bld, int seed)
    {
        if (!Active || _world == IntPtr.Zero) return;
        float* p = stackalloc float[3] { at.x, at.y, at.z };
        float* q = stackalloc float[3] { n.x, n.y, n.z };
        FlightNative.AddCrack(_world, p, q, impact, bld, seed);
    }

    private static Vector3 UnpackDir(int v) => new((sbyte)(v & 0xFF) / 127f, (sbyte)((v >> 8) & 0xFF) / 127f, (sbyte)((v >> 16) & 0xFF) / 127f);

    private static void ScarArray()
    {
        int n = FlightNative.MaxShips * FlightNative.MaxScars;
        if (_scarArr == null || _scarArr.Length != n)
        {
            _scarArr = new Il2CppStructArray<Vector4>((long)n);
            _scarPtr = null;
            var probe = new Vector4(1.5f, -2.25f, 3.125f, 7f);
            _scarArr[1] = probe;
            float* p = (float*)(IL2CPP.Il2CppObjectBaseToPtrNotNull(_scarArr) + 4 * IntPtr.Size);
            if (p[4] == probe.x && p[5] == probe.y && p[6] == probe.z && p[7] == probe.w) _scarPtr = p;
            else Plugin.Logger.LogError("flight: scar array layout mismatch (no hull scars)");
        }
        // 跡の無い形 (半径 0)
        for (int i = 0; i < n; i++) _scarArr[i] = Vector4.zero;
        Shader.SetGlobalVectorArray(_scarsId, _scarArr);
    }

    private static void LightArray()
    {
        int n = FlightNative.OutLights * 2;
        if (_lightArr == null || _lightArr.Length != n)
        {
            _lightArr = new Il2CppStructArray<Vector4>((long)n);
            _lightPtr = null;
            var probe = new Vector4(1.5f, -2.25f, 3.125f, 7f);
            _lightArr[1] = probe;
            float* p = (float*)(IL2CPP.Il2CppObjectBaseToPtrNotNull(_lightArr) + 4 * IntPtr.Size);
            if (p[4] == probe.x && p[5] == probe.y && p[6] == probe.z && p[7] == probe.w) _lightPtr = p;
            else Plugin.Logger.LogError("flight: light array layout mismatch (no flash lighting)");
        }
        // 光の無い形 (届く距離 1・色 0)
        for (int i = 0; i < n; i += 2)
        {
            _lightArr[i] = new Vector4(0, 0, 0, 1);
            _lightArr[i + 1] = Vector4.zero;
        }
        Shader.SetGlobalVectorArray(_lightsId, _lightArr);
    }
}

// 本編は試合の始まりの紹介が終わる時などに HUD を出し直す。3D の場面の間に出し直されたら、次のフレームでまた隠す
[HarmonyLib.HarmonyPatch(typeof(HudManager), nameof(HudManager.SetHudActive), typeof(PlayerControl), typeof(RoleBehaviour), typeof(bool))]
internal static class FlightHudReshowPatch
{
    public static void Postfix(bool isActive)
    {
        if (isActive && (Arena.Active || FilmKit.On)) Arena.HudReshown(); // 映像の頭 (3D に入る前) も隠している
    }
}
