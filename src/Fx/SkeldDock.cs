using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Roles;
using MoreRolesPlus.Terrain;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using NQ = System.Numerics.Quaternion;
using NV = System.Numerics.Vector3;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// エアシップの展望デッキの外へ、助けに来たスケルドが横付けする (乗り込みの間だけ・自分の画面だけの見た目)。
// 右下の空から船体を傾けて滑り込み、止まるとハッチが開いて、船体の陰から渡し板が甲板へ伸びる。
// 乗る人は自分で板を下り、船体の中の乗船口 (EntryRoom) へ歩いて入る。板の先は本編の床の外なので、本人の端末だけが当たりを切って通す (Cross)。
// 中へ入るほど自分の画面の船体が透け、着くまで乗船口の中が見える。外にいる人の画面では船体に隠れたまま。
// 時間が来ると外扉を閉じ、船体を元どおり見せてから、板を引き込み、下へ離れて加速して去る。暗くなった所で次の映像へ渡す (Holding)。
// 船は 3D の戦いと同じ形を、2D の画面と同じ範囲だけを写す平行投影のカメラで描き、透けた絵としてエアシップの手前に重ねる
// (どれだけ寄っても粗くならず、傾きと部品の動きがそのまま出る)。座標は反転していないエアシップの物で持ち、置く時に船の向きへ合わせる
internal static class SkeldDock
{
    // ---- 置き場 (反転していないエアシップの座標) ----
    private const float PlankX = -13.9f;                       // 本編の甲板の板の真ん中
    // 形の 1 単位が 2D の何単位か。形はマップのスケルドと同じ寸法なので 1 = 実寸 (全長 約 43)。中の乗船口も実寸なので、部屋と船の比がマップと揃う
    private const float PerModel = 1f, Big = PerModel / 0.55f;
    // 停まった時の船の原点。乗船口の外扉 (形の座標で後ろへ 12.23・格納庫の左隣) が板の真上に、そこの船体の上の縁 (原点から 7.6) が板の先に来る所
    private const float DockX = PlankX - 12.23f * PerModel, DockY = -17.35f - 7.6f * PerModel;
    private const float SeeFrom = -16.4f, SeeTo = -18.7f;      // 足がこの間を下りるほど、自分の画面の船体が透ける
    private const float LaneTop = -16.5f, LaneHalf = 0.34f;    // ここから下は本編の床の外 (当たりを切って板の幅の中だけを歩かせる)
    private const float BoardY = -17.7f;                       // 船の通り口へ入った所 (乗った扱いになる)
    private const float OnPlankY = -15.35f;                    // 締め切りの時にここより下なら渡り切らせる
    private const float RoomY = -17.95f - EntryRoom.TunnelEnd; // 乗船口の原点 (奥の通り口の端が板の先に来る)
    private const float InsideY = RoomY + EntryRoom.North - 0.18f;               // 外扉の内側
    private const float BackZ = 0.85f, RoomZ = 0.7f;           // 透けた時に部屋の奥へ敷く船体・部屋の床
    private static readonly Vector2 Inside = new(-13.7f, -13.2f); // 甲板へ出る口の内側
    private static readonly Vector2[] Path = { new(-13.7f, -14.3f), new(PlankX, -15.6f), new(PlankX, InsideY - 0.2f), new(PlankX, RoomY + EntryRoom.North - 1.3f) };
    private const float ZShip = -0.9f, ZPlank = 0.9f, ZJet = -0.88f, ZShade = 1.2f;
    // ---- 時刻 ----
    internal const float ReadySec = 7.4f;                      // 現れ始めてから渡れるようになるまで
    private const float WaitSec = 0.9f, ComeSec = 4.6f, HatchSec = 0.9f, PlankAt = 6.1f, PlankSec = 1.1f;
    private const float LeaveSec = 6.0f, PullSec = 0.95f, PullAt = 0.9f, SealSec = 0.75f, CloseAt = 0.95f, CloseSec = 0.8f, ShutAt = 1.45f, BurnAt = 2.5f, GoAt = 3.3f;
    // 停まっている間は制動を強く掛けたままにして、背の太陽電池の翼を機首の側へたたむ (渡し板と展望デッキに掛からない)
    private const float BrakeFold = 5.6f; // 動く角度に上限のある部品だけに掛ける倍率
    // ---- カメラ ----
    private const float Elev = 0.6187f;                        // 見下ろす角度 (本編の絵の床の縮み 0.58)
    private static readonly float SinE = MathF.Sin(Elev), CosE = MathF.Cos(Elev);
    private const float Back = 120f;
    private static readonly Vector3 Berth = new(0f, 3000f, 0f); // 街から離れた空に置く

    private enum Phase { Off, Come, Leave }
    private static Phase _phase;
    private static double _t0; // 乗れるようになる時刻 (Voyage) と同じ実時間で数える (読み込みで画面が止まっても、板が掛かる前に人が渡らない)
    private static float _holdUntil;
    private static bool _hold;
    private static int _gen, _cue;
    private static float _m = 1f;                              // 船の向き (反転 = -1)
    private static GameObject _stage, _quad, _back, _set;
    private static Transform _shipT, _camT, _quadT, _backT;
    private static float _see, _seeSent; // 自分の画面で船体が透けている割合
    private static Il2CppStructArray<Color32> _tint;
    private static bool _room, _in;      // 乗船口を置いた・自分が中へ入った
    private static Camera _cam;
    private static Material _hullMat, _quadMat;
    private static Mesh _quadMesh;
    private static RenderTexture _rt;
    private static int _sw, _sh, _rtLevel;
    private static float _rtScale;
    private static bool _drawing;
    private static SpriteRenderer _plank, _shade;
    private static readonly List<SpriteRenderer> Jets = new();
    private static AudioSource _snd;
    private static float _sndVol;
    private static Sprite _plankSp, _soft;
    private static Sprite[] _jetSp;
    private static Il2CppStructArray<Vector4> _parts;
    private static NQ[] _q;
    private static NV[] _p;
    private static float[] _w;
    private static int _partsId, _bossId, _bossFxId;
    private static float _x, _y, _roll, _pitch, _power, _hatch, _brake;

    internal static bool On => _phase != Phase.Off;
    internal static bool Holding => _hold;
    private static ShipStatus Ship => ShipStatus.Instance;

    // 離れていく演出の長さ (ホストが次へ進む時刻に使うので、マップの種類だけで決める)
    internal static float Length(ShipStatus ship) => Voyage.IsAirship(ship) ? LeaveSec : 0f;

    internal static void Warm()
    {
        if (!Voyage.IsAirship(Ship) || _plankSp && _jetSp != null) return;
        Preload.Image("MapArt", "skeld_gangway", null);
        for (int i = 0; i < 4; i++) Preload.Image("MapArt", "skeld_jet_" + i, null);
        Preload.Step(() => Load());
    }

    private static bool Load()
    {
        if (_plankSp && _jetSp != null) return true;
        _plankSp = ButtonIcons.Decode("MapArt", "skeld_gangway", 250f, new Vector2(0.5f, 1f));
        var jets = new Sprite[4];
        for (int i = 0; i < 4; i++)
            if (!(jets[i] = ButtonIcons.Decode("MapArt", "skeld_jet_" + i, 100f, new Vector2(1f, 0.5f)))) return false;
        _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpDockShade");
        _jetSp = jets;
        return _plankSp;
    }

    // ---- 現れる ----
    internal static void Begin()
    {
        Stop();
        if (!Voyage.IsAirship(Ship)) return;
        _want = true;
        _t0 = FlightWire.Mono();
        Start();
    }

    // 3D の素材がまだ読めていない端末では、読めるまで試し直す (始まりの時刻は変えない)
    private static bool _want;
    private static float _retryAt;
    private static void Start()
    {
        _retryAt = Time.time + 1f;
        if (!Load()) return;
        if (!Build()) { Clear(); return; }
        _phase = Phase.Come;
        _cue = 0;
        Plugin.Logger.LogInfo($"skeld dock: come rt={_rt.width}x{_rt.height} mirror={_m < 0f}");
    }

    private static bool Build()
    {
        var model = ModelBank.Get(0);
        if (model == null || !MrpBundle.FlightReady || !MrpBundle.FlightMaterials[0]) { Plugin.Logger.LogWarning("skeld dock: 3D model not ready"); return false; }
        _gen = GameClock.TerrainGen;
        _m = Side;
        _partsId = Shader.PropertyToID("_MrpFltParts");
        _bossId = Shader.PropertyToID("_MrpFltBoss");
        _bossFxId = Shader.PropertyToID("_MrpFltBossFx");
        int layer = Arena.Layer;
        _stage = new GameObject("MrpSkeldDockStage") { layer = layer };
        _stage.transform.position = Arena.OriginPos + Berth;
        Arena.StageLight(true);
        Shader.SetGlobalVector(Shader.PropertyToID("_MrpFltOrg"), new Vector4(Arena.OriginPos.x, 0f, 0f, 0f));
        // 縁取りは透けの値を持たないので描かない (手前の部品の縁が船体に穴を開ける)
        _hullMat = new Material(MrpBundle.FlightMaterials[0]) { name = "MrpSkeldDockHull", hideFlags = HideFlags.HideAndDontSave };
        _hullMat.SetFloat("_Outline", 0f);
        _hullMat.SetFloat("_PartBase", 0f);
        var ship = new GameObject("MrpSkeldDockShip") { layer = layer };
        _shipT = ship.transform;
        _shipT.SetParent(_stage.transform, false);
        ship.AddComponent<MeshFilter>().sharedMesh = model.Mesh;
        ship.AddComponent<MeshRenderer>().sharedMaterial = _hullMat;
        int n = model.Parts.Length;
        _q = new NQ[n]; _p = new NV[n]; _w = new float[n];
        _parts = new Il2CppStructArray<Vector4>((long)(FlightNative.PartShips * FlightNative.MaxParts * 2));
        for (int i = 0; i < _parts.Length; i++) _parts[i] = new Vector4(0f, 0f, 0f, 1f);

        var camGo = new GameObject("MrpSkeldDockCam") { layer = layer };
        _camT = camGo.transform;
        _camT.SetParent(_stage.transform, false);
        // 左舷 (乗船口のある側) が画面の上・機首が画面の左 (エアシップと同じ向きに飛ぶ)。左舷を奥にすると機首は右に写るので、板で左右を裏返す
        _camT.localRotation = Quaternion.LookRotation(new Vector3(-CosE, -SinE, 0f), new Vector3(-SinE, CosE, 0f));
        _cam = camGo.AddComponent<Camera>();
        _cam.cullingMask = 1 << layer;
        _cam.clearFlags = CameraClearFlags.SolidColor;
        _cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
        _cam.orthographic = true;
        _cam.nearClipPlane = 1f;
        _cam.farClipPlane = Back * 2f;
        _cam.depth = -90f; // 視界の影の写しを作るカメラより先に描く (後だと、カメラが動いた時に影の中の船だけ 1 コマ遅れてずれる)
        _cam.enabled = _drawing = false;

        _set = FxRoot.New("MrpSkeldDock");
        _set.transform.position = Vector3.zero;
        _quadMesh = Quad("MrpSkeldDockQuad");
        _tint = new Il2CppStructArray<Color32>((long)4);
        // 部屋の絵と同じ材質 (視界の影の中では、マップの絵と同じように暗く写る)
        var room = FuneralHall.ShipRoomMaterial();
        _quadMat = room ? new Material(room) : new Material(Shader.Find("Sprites/Default"));
        _quadMat.name = "MrpSkeldDock"; _quadMat.hideFlags = HideFlags.HideAndDontSave;
        _quad = FxRoot.New("MrpSkeldDockView", 9, _set.transform);
        _quad.AddComponent<MeshFilter>().sharedMesh = _quadMesh;
        _quad.AddComponent<MeshRenderer>().sharedMaterial = _quadMat;
        _quadT = _quad.transform;
        _quad.SetActive(false);
        // 透けた時に部屋の奥へ敷く、同じ絵の船体 (透けない)
        _backMesh = Quad("MrpSkeldDockBack");
        _back = FxRoot.New("MrpSkeldDockBack", 9, _set.transform);
        _back.AddComponent<MeshFilter>().sharedMesh = _backMesh;
        _back.AddComponent<MeshRenderer>().sharedMaterial = _quadMat;
        _backT = _back.transform;
        _back.SetActive(false);
        _see = 0f;
        _seeSent = 0f;
        _room = _in = _sealed = false;

        _shade = Sprite("MrpSkeldDockShade", _soft, room, ZShade);
        _shade.color = FxMath.Rgba(0f, 0f, 0f, 0f);
        _plank = Sprite("MrpSkeldDockPlank", _plankSp, room, ZPlank);
        _plank.enabled = false;
        for (int i = 0; i < 3; i++)
        {
            var j = Sprite("MrpSkeldDockJet", _jetSp[0], null, ZJet);
            j.enabled = false;
            Jets.Add(j);
        }
        return MakeTarget();
    }

    private static Mesh _backMesh;

    // 画面いっぱいに広げる 1 枚の板 (透けない白)
    private static Mesh Quad(string name)
    {
        var white = new Color32(255, 255, 255, 255);
        var m = new Mesh { name = name };
        m.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f) };
        m.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
        m.colors32 = new[] { white, white, white, white };
        m.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        m.bounds = new Bounds(Vector3.zero, new Vector3(4f, 4f, 4f));
        return m;
    }

    private static void Tint(float a)
    {
        var c = new Color32(255, 255, 255, (byte)(a * 255f + 0.5f));
        for (int i = 0; i < 4; i++) _tint[i] = c;
        _quadMesh.colors32 = _tint;
    }

    private static SpriteRenderer Sprite(string name, Sprite sp, Material mat, float z)
    {
        var go = FxRoot.New(name, 9, _set.transform);
        go.transform.position = FxMath.V3(0f, 0f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        if (mat) sr.sharedMaterial = mat;
        return sr;
    }

    private static bool MakeTarget()
    {
        _sw = Screen.width; _sh = Screen.height;
        _rtLevel = FlightQuality.OuterMsaa;
        _rtScale = FlightQuality.OuterScale;
        float k = FxMath.Clamp(_rtScale * 1.5f, 0.5f, 1f);
        var old = _rt;
        _rt = FlightPost.MakeRt("MrpSkeldDockRt", Math.Max(16, (int)(_sw * k)), Math.Max(16, (int)(_sh * k)), GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.D24_UNorm_S8_UInt, Math.Max(2, _rtLevel));
        if (_cam) _cam.targetTexture = _rt;
        if (_quadMat) _quadMat.mainTexture = _rt;
        if (old) { old.Release(); Object.Destroy(old); }
        return _rt;
    }

    // ---- 離れる ----
    internal static void Leave()
    {
        _want = false;
        // 途中から見た端末 (形の読み込みが間に合わなかった) でも、停まった所から始める
        if (_phase == Phase.Off)
        {
            if (!Voyage.IsAirship(Ship) || !Load() || !Build()) { Clear(); Hold(); return; }
        }
        _phase = Phase.Leave;
        _t0 = FlightWire.Mono();
        _cue = 0;
        if (Minigame.Instance) Minigame.Instance.Close();
        if (Vanilla.Chat is { } chat && chat.IsOpenOrOpening) chat.ForceClosed();
        if (MapBehaviour.Instance && MapBehaviour.Instance.IsOpen) MapBehaviour.Instance.Close();
        _sealed = false;
        var me = PlayerControl.LocalPlayer;
        // 通り口で立ち止まっていた人も、その場で止める (当たりを戻した後に船の外へ歩かせない)
        if (me && (_in || Voyage.IsBoarded(me.PlayerId)))
        {
            me.moveable = false;
            if (me.MyPhysics) me.MyPhysics.body.velocity = FxMath.V2(0f, 0f);
        }
        ReleaseLane(me);
        Arena.HoldHud(true);
        FilmKit.ClearNotices();
        Look(DockX - 0.6f, DockY + 5.4f, 3.1f, 1.3f);
        Plugin.Logger.LogInfo("skeld dock: leave");
    }

    // 自分が乗った: 部屋の全体と、船の横を流れていく街が一緒に見える所までカメラを引く
    internal static void Watch()
    {
        if (_phase != Phase.Come) return;
        Look(PlankX - 5.2f, RoomY + 2.4f, 3f, 2f);
        // 視界の影は元の画角のまま描かれ、引いた画面では絵がずれて二重に写るので外す
        DropshipLift.Frame(0f);
        _hood = true;
    }

    private static void Look(float x, float y, float zoom, float sec)
    {
        if (CameraLean.On) CameraLean.Aim(_m * x, y, zoom, sec);
        else CameraLean.Begin(_m * x, y, zoom, sec);
    }

    // ---- 毎フレーム (本編のカメラが人に付いた後) ----
    private static float Ease(float k) { k = FxMath.Clamp01(k); return k * k * (3f - 2f * k); }

    internal static void LateTick(float dt)
    {
        if (_hold)
        {
            if (VoyageFilm.On) _hold = false;
            else if (Time.time >= _holdUntil || !Ship) { _hold = false; FilmKit.Black(0f); Arena.HoldHud(false); }
        }
        if (_want && _phase == Phase.Off && Time.time >= _retryAt) { if (Ship && !Arena.Active) Start(); else _want = false; }
        if (_phase == Phase.Off) return;
        if (!Ship || !_stage || !_set || _gen != GameClock.TerrainGen || Arena.Active) { Stop(); return; }
        float t = (float)(FlightWire.Mono() - _t0);
        Cues(t);
        if (_phase == Phase.Come) Come(t); else Go(t);
        if (_phase == Phase.Off) return;
        See(t);
        Pose(t);
        Draw();
    }

    // 右下から滑り込み、機首を上げて止まる
    private static void Come(float t)
    {
        float k = FxMath.Clamp01((t - WaitSec) / ComeSec), r = 1f - k;
        float far = r * r * r;
        float idle = Ease((t - WaitSec - ComeSec) / 1.5f);
        _x = DockX + 34f * Big * far;
        _y = DockY - 15f * Big * r * r * r * (0.35f + 0.65f * r) + 0.035f * idle * FxMath.Sin(t * 1.1f);
        // 寄せる間は船体を手前へ傾け、最後に起こす
        _roll = -16f * r * Ease(k * 5f) + 0.25f * idle * FxMath.Sin(t * 0.9f);
        _pitch = 7f * r * r;
        _power = 0.12f + 0.75f * r * r + 0.35f * Bump(k, 0.62f, 0.3f);
        _brake = Ease(k * 1.5f - 0.35f);
        _hatch = Ease((t - WaitSec - ComeSec - 0.15f) / HatchSec);
        Plank(Ease((t - PlankAt) / PlankSec));
        Shade(Ease(k * 1.4f - 0.4f));
    }

    private static void Go(float t)
    {
        DropshipLift.Frame(t / 0.7f);
        float down = Ease((t - BurnAt) / 1.6f), g = FxMath.Max(0f, t - GoAt), run = (2.4f * g * g + 1.5f * g * g * g) * Big;
        _x = DockX - run;
        _y = DockY - (2.6f * down + 0.35f * g * g) * Big;
        _roll = -13f * Ease((t - BurnAt - 0.2f) / 1.3f);
        _pitch = -5f * Ease(g / 0.9f);
        _power = 0.12f + 0.4f * Ease((t - BurnAt) / 0.5f) + 0.5f * Ease(g / 0.5f);
        _brake = 1f - Ease((t - GoAt) / 1.1f);
        _hatch = 1f - Ease((t - ShutAt) / 0.8f);
        // 中の人から見て: 外扉が閉まり、船体が元どおりになってから離れる
        EntryRoom.SetHatch(1f - Ease(t / SealSec));
        if (!_sealed && t >= CloseAt + CloseSec)
        {
            _sealed = true;
            foreach (var p in PlayerControl.AllPlayerControls) if (p && Voyage.IsBoarded(p.PlayerId)) p.Visible = false;
            if (_room) { _room = false; EntryRoom.Remove(); }
        }
        Plank(1f - Ease((t - PullAt) / PullSec));
        Shade(1f - down);
        if (t > LeaveSec - 0.55f) FilmKit.Black((t - (LeaveSec - 0.55f)) / 0.5f);
        if (t >= LeaveSec) { Clear(); Hold(); Plugin.Logger.LogInfo("skeld dock: end"); }
    }

    private static void Hold()
    {
        FilmKit.Black(1f);
        _hold = true;
        _holdUntil = Time.time + 6f;
    }

    private static float Bump(float t, float a, float len)
    {
        float k = (t - a) / len;
        return k <= 0f || k >= 1f ? 0f : FxMath.Sin(k * MathF.PI);
    }

    // 渡し板: 船体の陰から甲板へ滑り出る (船の絵の奥・本編の板の手前)
    private static void Plank(float k)
    {
        bool on = k > 0.001f;
        if (_plank.enabled != on) _plank.enabled = on;
        if (!on) return;
        _plank.transform.position = FxMath.V3(_m * PlankX, -18.45f + 2.95f * k + (_y - DockY) * 0.5f / Big, ZPlank);
        _plank.transform.localScale = FxMath.V3(1f, 1f, 1f);
    }

    // エアシップの船体へ落ちる影
    private static void Shade(float k)
    {
        _shade.color = FxMath.Rgba(0f, 0f, 0f, 0.5f * k);
        _shade.transform.position = FxMath.V3(_m * (_x + 3.6f * Big), _y + 4.4f * Big, ZShade); // 船体の左の端 (その先は空) へ掛からない広さ
        _shade.transform.localScale = FxMath.V3(23f * Big, 8f * Big, 1f);
    }

    // ---- 動く部品と噴射 ----
    private static unsafe void Pose(float t)
    {
        var parts = ModelBank.Get(0).Parts;
        // 回るアンテナは、停まっている間は渡し板の前を横切らない向きで止める
        float dish = 20f + (_phase == Phase.Come ? -110f * (1f - Ease(t / (WaitSec + ComeSec))) : 40f * Ease((t - GoAt) / 2f));
        for (int i = 0; i < parts.Length; i++)
        {
            ref var d = ref parts[i];
            // 信号: 転 = 傾きの動き・加速・制動・常に 1・ハッチ
            float v = d.W[2] * (_roll / 30f) + d.W[4] * FxMath.Clamp01(_power) * (1f - _brake) + d.W[5] * _brake * (d.Hi < 1000f ? BrakeFold : 1f) + d.W[8] + d.W[13] * _hatch;
            v = FxMath.Clamp(v, d.Lo, d.Hi) + (d.Spin != 0f ? dish : 0f);
            NV pv = new(d.Px, d.Py, d.Pz), ax = new(d.Ax, d.Ay, d.Az), o;
            NQ q = NQ.Identity;
            float w = 1f;
            switch (d.Mode & 3)
            {
                case 0: q = NQ.CreateFromAxisAngle(NV.Normalize(ax), v * (MathF.PI / 180f)); o = pv - NV.Transform(pv, q); break;
                case 1: w = FxMath.Clamp01(v); o = pv * (1f - w); break;
                default: o = ax * v; break;
            }
            if (d.Parent >= 0 && d.Parent < i)
            {
                o = NV.Transform(o * _w[d.Parent], _q[d.Parent]) + _p[d.Parent];
                q = _q[d.Parent] * q;
                w *= _w[d.Parent];
            }
            _q[i] = q; _p[i] = o; _w[i] = w;
            _parts[i * 2] = FxMath.V4(q.X, q.Y, q.Z, q.W);
            _parts[i * 2 + 1] = FxMath.V4(o.X, o.Y, o.Z, w);
        }
        // 噴射口 3 つ (形の座標 → 画面: 後ろ = 右・左舷と上 = 上)
        int frame = (int)(t / 0.06f);
        for (int i = 0; i < 3; i++)
        {
            float px = i == 0 ? -7.3f : i == 1 ? 6.6f : -0.4f, py = i == 2 ? 0.2f : -0.8f, pz = i == 2 ? 21.7f : 26.9f;
            var j = Jets[i];
            bool on = _power > 0.05f;
            if (j.enabled != on) j.enabled = on;
            if (!on) continue;
            float flick = 0.9f + 0.1f * FxMath.Sin(t * 57f + i * 2f), c = MathF.Cos(_roll * (MathF.PI / 180f)), s = -MathF.Sin(_roll * (MathF.PI / 180f));
            float rx = px * c - py * s, ry = px * s + py * c;
            j.sprite = _jetSp[(frame + i) & 3];
            j.color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01(_power * 1.5f));
            j.transform.position = FxMath.V3(_m * (_x + pz * PerModel), _y + (CosE * ry - SinE * rx) * PerModel, i == 0 ? ZShip + 0.05f : ZShip - 0.02f);
            j.transform.localScale = FxMath.V3(-_m * (0.25f + 1.1f * _power) * flick * Big, (0.75f + 0.35f * _power) * Big, 1f);
        }
        if (_snd)
        {
            _snd.volume = _sndVol * FxMath.Clamp01(_power);
            _snd.pitch = 0.6f + 0.4f * _power;
        }
    }

    // 2D の画面と同じ範囲を 3D の側で写す。船が画面に入っていない間は描かない
    private static void Draw()
    {
        var main = Camera.main;
        if (!main) return;
        if (Screen.width != _sw || Screen.height != _sh || FlightQuality.OuterMsaa != _rtLevel || FlightQuality.OuterScale != _rtScale)
            if (!MakeTarget()) { Stop(); return; } // 描き先の無いカメラは画面へ直接描いてしまう
        var c = main.transform.position;
        float half = main.orthographicSize * 1.04f, hw = half * _sw / _sh; // 画面の揺れの分だけ広く
        float cx = _m * c.x;
        bool see = !MeetingHud.Instance && FxMath.Abs(cx - _x) < hw + 17f * Big && FxMath.Abs(c.y - _y) < half + 10f * Big;
        if (see != _drawing)
        {
            _drawing = see;
            _cam.enabled = see;
            _quad.SetActive(see && _see < 1f);
            _back.SetActive(see && _see > 0f);
        }
        if (!see) return;
        float ux = (cx - _x) / PerModel, uy = (c.y - _y) / PerModel;
        // 画面の右 = 船の後ろ (-z)・画面の上 = (-sin, cos, 0)・奥 = (-cos, -sin, 0)
        var eye = FxMath.V3(CosE * Back - SinE * uy, CosE * uy + SinE * Back, -ux);
        _camT.localPosition = eye;
        _cam.orthographicSize = half / PerModel;
        _shipT.localRotation = Quaternion.Euler(-_pitch, 0f, -_roll);
        _quadT.position = FxMath.V3(c.x, c.y, ZShip);
        _quadT.localScale = FxMath.V3(-_m * hw * 2f, half * 2f, 1f);
        if (_see != _seeSent)
        {
            if ((_see >= 1f) != (_seeSent >= 1f)) _quad.SetActive(_see < 1f);
            if ((_see > 0f) != (_seeSent > 0f)) _back.SetActive(_see > 0f);
            _seeSent = _see;
            Tint(1f - _see);
        }
        if (_see > 0f)
        {
            _backT.position = FxMath.V3(c.x, c.y, BackZ);
            _backT.localScale = FxMath.V3(-_m * hw * 2f, half * 2f, 1f);
        }
        // 船体の透けの値は「化物の光より奥か」で決まる。光の強さをほぼ 0 にして目の位置に置くと、船体だけが 1 になる
        var o = Arena.OriginPos;
        Shader.SetGlobalVector(_bossId, FxMath.V4(o.x + Berth.x + eye.x, o.y + Berth.y + eye.y, o.z + Berth.z + eye.z, 1e-5f));
        Shader.SetGlobalVector(_bossFxId, FxMath.V4(0f, 0.01f, 0f, 0f));
        Shader.SetGlobalVectorArray(_partsId, _parts);
    }

    // ---- 決まった時刻に 1 回だけ起きる事 ----
    private static void Cues(float t)
    {
        for (; ; )
        {
            float at = _phase == Phase.Come
                ? _cue switch { 0 => WaitSec, 1 => WaitSec + ComeSec * 0.55f, 2 => WaitSec + ComeSec + 0.1f, 3 => PlankAt, 4 => PlankAt + PlankSec - 0.05f, _ => float.MaxValue }
                : _cue switch { 0 => 0f, 1 => SealSec - 0.05f, 2 => BurnAt, 3 => GoAt, _ => float.MaxValue };
            if (t < at) return;
            Cue(_cue++);
        }
    }

    private static void Cue(int n)
    {
        float x = _m * PlankX, y = -17f;
        if (_phase == Phase.Come)
        {
            switch (n)
            {
                case 0: Sound(); Hearing.At("noise_flt_pass_2", x, y, 26f, 0.8f, pitch: 0.8f); break;
                case 1: Hearing.At("noise_steam", x, y, 18f, 0.4f, pitch: 0.75f); break;
                case 2: Hearing.At("noise_flt_gate_open", x, y, 18f, 0.6f, pitch: 0.9f); break;
                case 3: Hearing.At("noise_gat_lower", x, y, 18f, 0.8f, pitch: 0.8f); break;
                case 4: Hearing.At("grip_stop", x, y, 18f, 0.9f, pitch: 1.05f); break;
            }
            return;
        }
        switch (n)
        {
            case 0: Hearing.Self("noise_flt_gate_open", 0.55f, 0.95f); break;
            case 1: Hearing.Self("grip_stop", 0.8f, 0.95f); Hearing.Self("noise_gat_raise", 0.6f, 0.8f); EntryRoom.Vent(); break;
            case 2: Hearing.Self("noise_steam", 0.45f, 0.8f); Hearing.Self("noise_flt_ignite", 0.8f, 0.8f); break;
            case 3: Hearing.Self("flight_bank_1", 0.8f); Look(DockX - 9f * Big, DockY + 2f, 3.3f, 2.4f); break;
        }
    }

    private static void Sound()
    {
        var clip = Hearing.Clip("noise_flt_jet_rear");
        if (!clip) return;
        _set.transform.position = Vector3.zero;
        _snd = _set.AddComponent<AudioSource>();
        _snd.clip = clip;
        _snd.loop = true;
        _snd.spatialBlend = 0f;
        _snd.volume = 0f;
        _sndVol = 0.4f * AmongUs.Data.DataManager.Settings.Audio.SfxVolume;
        _snd.Play();
    }

    // ---- 船体が透ける (自分の画面だけ) ----
    private static bool _sealed, _hood;

    private static void See(float t)
    {
        var lp = PlayerControl.LocalPlayer;
        float see = 0f;
        if (lp && !_sealed)
        {
            // 足が板の先へ下りるほど透ける。船体の外 (甲板・ほかの部屋) からは見えない
            var at = lp.GetTruePosition();
            if (FxMath.Abs(_m * at.x - PlankX) < EntryRoom.HalfW + 0.7f && at.y > RoomY - 1f) see = Ease((SeeFrom - at.y) / (SeeFrom - SeeTo));
        }
        if (_phase == Phase.Leave) see *= 1f - Ease((t - CloseAt) / CloseSec);
        else if (!ReadyNow) see = 0f;
        _see = see;
        if (see > 0f && !_room)
        {
            _room = true;
            EntryRoom.Dock(_m * PlankX, RoomY, RoomZ, _m < 0f);
            if (_phase == Phase.Leave) EntryRoom.SetHatch(0f);
        }
        if (_room) EntryRoom.Show(see);
    }

    // 渡し板が掛かっていて、まだ離れ始めていない
    private static bool ReadyNow => _phase == Phase.Come && FlightWire.Mono() - _t0 >= ReadySec;

    // ---- 乗る人 ----
    // 矢印の先 (渡し板の入り口)
    internal static Vector2 Goal => new(Side * PlankX, -15.6f);

    // 今の船の向き (船を出せていない端末でも使う)
    private static float Side => Ship && Ship.transform.lossyScale.x < 0f ? -1f : 1f;

    private static bool InLane(Vector2 foot, float top) => FxMath.Abs(foot.x - Side * PlankX) < 0.75f && foot.y < top && foot.y > InsideY - 0.3f;

    // 乗船口の中か、その手前の通り口まで来ている
    internal static bool Aboard(PlayerControl p)
    {
        var at = p.GetTruePosition();
        return at.y < BoardY && at.y > RoomY - 0.6f && FxMath.Abs(at.x - Side * PlankX) < EntryRoom.HalfW + 0.3f;
    }

    // 締め切りの時に、板の上にいる (後は自動で渡り切らせる)。ホストが動かすダミーは甲板にいれば乗せる
    internal static bool OnPlank(PlayerControl p) => Aboard(p) || InLane(p.GetTruePosition(), OnPlankY);

    private static bool _lane, _laneWas; // 自分が板の先を歩いている間 (当たりを切っている)・元の当たり

    // 自分で板を下る (FixedUpdate)。本編の床は板の途中で終わるので、その先は当たりを切り、板と通り口の幅から出さない
    private static void Cross()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || !Voyage.CanBoard(lp) || _in || !ReadyNow) { ReleaseLane(lp); return; }
        foreach (var w in Walkers) if (w.P == lp) return;
        var foot = lp.GetTruePosition();
        if (foot.y < InsideY)
        {
            if (!InLane(foot, LaneTop)) { ReleaseLane(lp); return; }
            // 中へ入った: 当たりを戻し、部屋の壁に任せる (外扉の線は中からは越えられない)
            _in = true;
            ReleaseLane(lp);
            return;
        }
        if (!InLane(foot, LaneTop)) { ReleaseLane(lp); return; }
        if (!_lane)
        {
            _lane = true;
            _laneWas = lp.Collider && lp.Collider.enabled;
            if (_laneWas) lp.Collider.enabled = false;
        }
        float mid = _m * PlankX, dx = foot.x - mid, over = dx > LaneHalf ? dx - LaneHalf : dx < -LaneHalf ? dx + LaneHalf : 0f;
        // 乗った扱いになった後は、板へ戻らせない
        float up = Voyage.IsBoarded(lp.PlayerId) && foot.y > BoardY ? foot.y - BoardY : 0f;
        if (over == 0f && up == 0f) return;
        var at = lp.transform.position;
        lp.transform.position = FxMath.V3(at.x - over, at.y - up, at.z);
    }

    private static void ReleaseLane(PlayerControl lp)
    {
        if (!_lane) return;
        _lane = false;
        if (_laneWas && lp && lp.Collider) lp.Collider.enabled = true;
    }

    // 締め切りの間際に板の上にいた人とダミーは、ここから自動で中まで歩かせる
    private sealed class Walker { public PlayerControl P; public int At; public float Until, Fast; public bool Mine, Solid; }
    private static readonly List<Walker> Walkers = new();

    internal static void Embark(PlayerControl p, bool hurry)
    {
        if (!p) return;
        if (_phase == Phase.Off) // 船を出せなかった端末: 何も無い空へは歩かせず、甲板で待たせる
        {
            p.Visible = false;
            if (p.AmOwner) p.moveable = false;
            return;
        }
        if (Aboard(p) && !p.isDummy) return;
        var w = new Walker { P = p, Until = Time.time + 5f, Mine = p.AmOwner, Fast = hurry ? 2f : 1.25f };
        if (w.Mine)
        {
            if (p == PlayerControl.LocalPlayer) { ReleaseLane(p); _in = true; p.moveable = false; }
            w.Solid = p.Collider && p.Collider.enabled;
            if (w.Solid) p.Collider.enabled = false;
            // もう口より下にいる人は、口へ戻らずに先へ進む
            float y = p.GetTruePosition().y;
            while (w.At < Path.Length - 1 && y < Path[w.At].y) w.At++;
        }
        Walkers.Add(w);
    }

    // FixedUpdate
    internal static void Walk()
    {
        if (_phase == Phase.Off && Walkers.Count == 0) return;
        if (_phase == Phase.Come) Cross();
        if (_room) EntryRoom.Live(Time.time, _phase == Phase.Leave ? 1f : 0f);
        for (int i = Walkers.Count - 1; i >= 0; i--)
        {
            var w = Walkers[i];
            if (!w.P || w.P.Data == null || w.P.Data.IsDead) { Release(w); Walkers.RemoveAt(i); continue; }
            if (!w.Mine || !w.P.MyPhysics) { if (Time.time > w.Until) Walkers.RemoveAt(i); continue; }
            var pos = w.P.GetTruePosition();
            var to = Path[w.At];
            bool last = w.At == Path.Length - 1;
            // 着いた所で重ならないよう、番号で散らす
            float gx = _m * to.x + (last ? (w.P.PlayerId % 5 - 2) * 0.5f : 0f), gy = to.y - (last ? w.P.PlayerId / 5 % 3 * 0.45f : 0f);
            float dx = gx - pos.x, dy = gy - pos.y, d = FxMath.Sqrt(dx * dx + dy * dy);
            if (d < 0.12f && !last) { w.At++; continue; }
            if (d < 0.08f || Time.time > w.Until)
            {
                Release(w);
                if (w.P == PlayerControl.LocalPlayer && _phase == Phase.Come) w.P.moveable = true;
                Walkers.RemoveAt(i);
                continue;
            }
            float v = w.P.MyPhysics.TrueSpeed * w.Fast / d;
            w.P.MyPhysics.body.velocity = FxMath.V2(dx * v, dy * v);
        }
    }

    // 乗り込みが終わった: 当たりを戻し、船の中にいた自分の物を甲板へ返す (戦いの後に戻る所にもなる)
    internal static void Land()
    {
        foreach (var w in Walkers) Release(w);
        Walkers.Clear();
        ReleaseLane(PlayerControl.LocalPlayer);
        _in = false;
        if (!Voyage.IsAirship(Ship)) return; // 船がもう無い (部屋を出た) 時は動かさない
        float m = Side;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || !p.AmOwner || p.GetTruePosition().y > LaneTop + 0.2f || !OnPlank(p)) continue;
            var at = FxMath.V2(m * Inside.x + (p.PlayerId % 3 - 1) * 0.25f, Inside.y);
            if (p == PlayerControl.LocalPlayer) Net.Teleport.Self(at);
            else if (p.NetTransform) p.NetTransform.RpcSnapTo(at);
        }
    }

    private static void Release(Walker w)
    {
        if (!w.Mine || !w.P) return;
        if (w.P.MyPhysics) w.P.MyPhysics.body.velocity = FxMath.V2(0f, 0f);
        if (w.Solid && w.P.Collider) w.P.Collider.enabled = true;
    }

    // ---- 片付け ----
    internal static void Stop()
    {
        bool shown = _phase == Phase.Leave || _hold;
        _hold = _want = false;
        Clear();
        if (shown) { FilmKit.Black(0f); Arena.HoldHud(false); }
    }

    private static void Clear()
    {
        if (_phase == Phase.Off && !_stage && !_set) return;
        if (_phase != Phase.Off) CameraLean.Stop();
        if (_phase == Phase.Leave || _hood) DropshipLift.Unframe();
        _hood = false;
        _phase = Phase.Off;
        if (_cam) _cam.targetTexture = null;
        if (_stage) Object.Destroy(_stage);
        if (_set) Object.Destroy(_set);
        if (_rt) { _rt.Release(); Object.Destroy(_rt); }
        if (_quadMesh) Object.Destroy(_quadMesh);
        if (_quadMat) Object.Destroy(_quadMat);
        if (_hullMat) Object.Destroy(_hullMat);
        if (_backMesh) Object.Destroy(_backMesh);
        _backMesh = null;
        if (_room) EntryRoom.Remove();
        _room = _in = false;
        ReleaseLane(PlayerControl.LocalPlayer);
        _stage = _set = _quad = _back = null;
        _shipT = _camT = _quadT = _backT = null;
        _cam = null;
        _rt = null;
        _quadMesh = null;
        _quadMat = _hullMat = null;
        _plank = _shade = null;
        _snd = null;
        Jets.Clear();
        _drawing = false;
        if (!Arena.Active && _bossId != 0) Shader.SetGlobalVector(_bossId, Vector4.zero);
    }

    internal static string Stat() => $"phase={_phase} t={(On ? FlightWire.Mono() - _t0 : 0):0.0} at=({_x:0.0},{_y:0.0}) drawing={_drawing} hatch={_hatch:0.00} power={_power:0.00} walkers={Walkers.Count} hold={_hold} see={_see:0.00} in={_in} lane={_lane} room={EntryRoom.Describe()}";
}
