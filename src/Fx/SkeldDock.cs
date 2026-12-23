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
// 乗る人は板を下って船体の向こうへ消える (Walk・本人の端末が動かし、位置は普段の移動と同じ道で全員に届く)。
// 時間が来ると板を引き込み、ハッチを閉じ、下へ離れてから加速して去る。暗くなった所で次の映像へ渡す (Holding)。
// 船は 3D の戦いと同じ形を、2D の画面と同じ範囲だけを写す平行投影のカメラで描き、透けた絵としてエアシップの手前に重ねる
// (どれだけ寄っても粗くならず、傾きと部品の動きがそのまま出る)。座標は反転していないエアシップの物で持ち、置く時に船の向きへ合わせる
internal static class SkeldDock
{
    // ---- 置き場 (反転していないエアシップの座標) ----
    private const float PlankX = -13.9f;                       // 本編の甲板の板の真ん中
    private const float DockX = -11.75f, DockY = -22.6f;       // 停まった時の船の原点
    private const float HideY = -17.35f;                       // 乗る人の足がここより下 = 船体の陰
    private static readonly Vector2 Inside = new(-13.7f, -13.2f); // 甲板へ出る口の内側
    private static readonly Vector2[] Path = { new(-13.7f, -14.3f), new(PlankX, -15.6f), new(PlankX, -17.9f) };
    private const float PerModel = 0.55f;                      // 形の 1 単位が 2D の何単位か (全長 約 26)
    private const float ZShip = -0.6f, ZPlank = 0.9f, ZJet = -0.58f, ZShade = 1.2f;
    // ---- 時刻 ----
    internal const float ReadySec = 7.4f;                      // 現れ始めてから渡れるようになるまで
    private const float WaitSec = 0.9f, ComeSec = 4.6f, HatchSec = 0.9f, PlankAt = 6.1f, PlankSec = 1.1f;
    private const float LeaveSec = 5.0f, PullSec = 0.95f, ShutAt = 0.55f, BurnAt = 1.5f, GoAt = 2.3f;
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
    private static GameObject _stage, _quad, _set;
    private static Transform _shipT, _camT, _quadT;
    private static Camera _cam;
    private static Material _hullMat, _quadMat;
    private static Mesh _quadMesh;
    private static RenderTexture _rt;
    private static int _sw, _sh, _rtLevel;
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
    private static float _x, _y, _roll, _pitch, _power, _hatch;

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
        _m = Ship.transform.lossyScale.x < 0f ? -1f : 1f;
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
        // 右舷 (ハッチの側) が画面の上・機首が画面の左
        _camT.localRotation = Quaternion.LookRotation(new Vector3(CosE, -SinE, 0f), new Vector3(SinE, CosE, 0f));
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
        _quadMesh = new Mesh { name = "MrpSkeldDockQuad" };
        _quadMesh.vertices = new[] { new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f) };
        _quadMesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
        _quadMesh.colors32 = new[] { new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255), new Color32(255, 255, 255, 255) };
        _quadMesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        _quadMesh.bounds = new Bounds(Vector3.zero, new Vector3(4f, 4f, 4f));
        // 部屋の絵と同じ材質 (視界の影の中では、マップの絵と同じように暗く写る)
        var room = FuneralHall.ShipRoomMaterial();
        _quadMat = room ? new Material(room) : new Material(Shader.Find("Sprites/Default"));
        _quadMat.name = "MrpSkeldDock"; _quadMat.hideFlags = HideFlags.HideAndDontSave;
        _quad = FxRoot.New("MrpSkeldDockView", 9, _set.transform);
        _quad.AddComponent<MeshFilter>().sharedMesh = _quadMesh;
        _quad.AddComponent<MeshRenderer>().sharedMaterial = _quadMat;
        _quadT = _quad.transform;
        _quad.SetActive(false);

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
        float k = FxMath.Clamp(FlightQuality.OuterScale * 1.5f, 0.5f, 1f);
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
        // 板を引き込む前に、まだ歩いている人は船の中にいた事にする
        foreach (var w in Walkers) w.Until = 0f;
        Arena.HoldHud(true);
        FilmKit.ClearNotices();
        Look(DockX, DockY + 4.6f, 2.5f, 1.3f);
        Plugin.Logger.LogInfo("skeld dock: leave");
    }

    // 自分が乗った: 船が見える所までカメラを引く
    internal static void Watch()
    {
        if (_phase == Phase.Come) Look(PlankX + 0.6f, -18.6f, 2.1f, 1.8f);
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
        Pose(t);
        Draw();
    }

    // 右下から滑り込み、機首を上げて止まる
    private static void Come(float t)
    {
        float k = FxMath.Clamp01((t - WaitSec) / ComeSec), r = 1f - k;
        float far = r * r * r;
        float idle = Ease((t - WaitSec - ComeSec) / 1.5f);
        _x = DockX + 34f * far;
        _y = DockY - 15f * r * r * r * (0.35f + 0.65f * r) + 0.035f * idle * FxMath.Sin(t * 1.1f);
        // 寄せる間は船体を手前へ傾け、最後に起こす
        _roll = -16f * r * Ease(k * 5f) + 0.25f * idle * FxMath.Sin(t * 0.9f);
        _pitch = 7f * r * r;
        _power = 0.12f + 0.75f * r * r + 0.35f * Bump(k, 0.62f, 0.3f);
        _hatch = Ease((t - WaitSec - ComeSec - 0.15f) / HatchSec);
        Plank(Ease((t - PlankAt) / PlankSec));
        Shade(Ease(k * 1.4f - 0.4f));
    }

    private static void Go(float t)
    {
        DropshipLift.Frame(t / 0.7f);
        float down = Ease((t - BurnAt) / 1.6f), g = FxMath.Max(0f, t - GoAt), run = 2.4f * g * g + 1.5f * g * g * g;
        _x = DockX - run;
        _y = DockY - 2.6f * down - 0.35f * g * g;
        _roll = -13f * Ease((t - BurnAt - 0.2f) / 1.3f);
        _pitch = -5f * Ease(g / 0.9f);
        _power = 0.12f + 0.4f * Ease((t - BurnAt) / 0.5f) + 0.5f * Ease(g / 0.5f);
        _hatch = 1f - Ease((t - ShutAt) / 0.8f);
        Plank(1f - Ease(t / PullSec));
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
        _plank.transform.position = FxMath.V3(_m * PlankX, -18.45f + 2.95f * k + (_y - DockY) * 0.5f, ZPlank);
        _plank.transform.localScale = FxMath.V3(1f, 1f, 1f);
    }

    // エアシップの船体へ落ちる影
    private static void Shade(float k)
    {
        _shade.color = FxMath.Rgba(0f, 0f, 0f, 0.5f * k);
        _shade.transform.position = FxMath.V3(_m * (_x + 3.6f), _y + 4.4f, ZShade); // 船体の左の端 (その先は空) へ掛からない広さ
        _shade.transform.localScale = FxMath.V3(23f, 8f, 1f);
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
            // 信号: 転 = 傾きの動き・加速・常に 1・ハッチ
            float v = d.W[2] * (_roll / -30f) + d.W[4] * FxMath.Clamp01(_power) + d.W[8] + d.W[13] * _hatch;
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
        // 噴射口 3 つ (形の座標 → 画面: 後ろ = 右・右舷と上 = 上)
        int frame = (int)(t / 0.06f);
        for (int i = 0; i < 3; i++)
        {
            float px = i == 0 ? -7.3f : i == 1 ? 6.6f : -0.4f, py = i == 2 ? 0.2f : -0.8f, pz = i == 2 ? 21.7f : 26.9f;
            var j = Jets[i];
            bool on = _power > 0.05f;
            if (j.enabled != on) j.enabled = on;
            if (!on) continue;
            float flick = 0.9f + 0.1f * FxMath.Sin(t * 57f + i * 2f), c = MathF.Cos(_roll * (MathF.PI / 180f)), s = MathF.Sin(_roll * (MathF.PI / 180f));
            float rx = px * c - py * s, ry = px * s + py * c;
            j.sprite = _jetSp[(frame + i) & 3];
            j.color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01(_power * 1.5f));
            j.transform.position = FxMath.V3(_m * (_x + pz * PerModel), _y + (SinE * rx + CosE * ry) * PerModel, i == 1 ? ZShip + 0.05f : ZShip - 0.02f);
            j.transform.localScale = FxMath.V3(-_m * (0.25f + 1.1f * _power) * flick, 0.75f + 0.35f * _power, 1f);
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
        if (Screen.width != _sw || Screen.height != _sh || FlightQuality.OuterMsaa != _rtLevel)
            if (!MakeTarget()) { Stop(); return; } // 描き先の無いカメラは画面へ直接描いてしまう
        var c = main.transform.position;
        float half = main.orthographicSize * 1.04f, hw = half * _sw / _sh; // 画面の揺れの分だけ広く
        float cx = _m * c.x;
        bool see = !MeetingHud.Instance && FxMath.Abs(cx - _x) < hw + 17f && FxMath.Abs(c.y - _y) < half + 10f;
        if (see != _drawing)
        {
            _drawing = see;
            _cam.enabled = see;
            _quad.SetActive(see);
        }
        if (!see) return;
        float ux = (cx - _x) / PerModel, uy = (c.y - _y) / PerModel;
        // 画面の右 = 船の後ろ (-z)・画面の上 = (sin, cos, 0)・奥 = (cos, -sin, 0)
        var eye = FxMath.V3(SinE * uy - CosE * Back, CosE * uy + SinE * Back, -ux);
        _camT.localPosition = eye;
        _cam.orthographicSize = half / PerModel;
        _shipT.localRotation = Quaternion.Euler(-_pitch, 0f, _roll);
        _quadT.position = FxMath.V3(c.x, c.y, ZShip);
        _quadT.localScale = FxMath.V3(_m * hw * 2f, half * 2f, 1f);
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
                : _cue switch { 0 => 0f, 1 => ShutAt + 0.75f, 2 => BurnAt, 3 => GoAt, _ => float.MaxValue };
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
            case 0: Hearing.Self("noise_gat_raise", 0.8f, 0.8f); break;
            case 1: Hearing.Self("grip_stop", 0.8f, 0.95f); break;
            case 2: Hearing.Self("noise_steam", 0.45f, 0.8f); Hearing.Self("noise_flt_ignite", 0.8f, 0.8f); break;
            case 3: Hearing.Self("flight_bank_1", 0.8f); Look(DockX - 9f, DockY + 1f, 2.7f, 2.4f); break;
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

    // ---- 乗る人が板を下る ----
    private sealed class Walker { public PlayerControl P; public int At; public float Until; public float Fast; public bool Mine, Solid; }
    private static readonly List<Walker> Walkers = new();

    internal static void Embark(PlayerControl p, bool hurry)
    {
        if (!p) return;
        if (_phase == Phase.Off) { p.Visible = false; return; } // 船を出せなかった端末: 何も無い空へは歩かせない
        var w = new Walker { P = p, Until = Time.time + 7f, Mine = p.AmOwner, Fast = hurry ? 2f : 1.25f };
        if (w.Mine)
        {
            // 板は本編の床の外にある: 歩く間だけ当たりを切る
            w.Solid = p.Collider && p.Collider.enabled;
            if (w.Solid) p.Collider.enabled = false;
            // もう口より下にいる人は、口へ戻らずに先へ進む
            if (p.transform.position.y < -14.3f) w.At = 1;
        }
        Walkers.Add(w);
    }

    // FixedUpdate
    internal static void Walk()
    {
        for (int i = Walkers.Count - 1; i >= 0; i--)
        {
            var w = Walkers[i];
            if (!w.P || w.P.Data == null || w.P.Data.IsDead) { Release(w); Walkers.RemoveAt(i); continue; }
            var pos = w.P.transform.position;
            // 船体の陰に入った (届くのが遅れて着かない人も、少し後に消す)
            if (pos.y < HideY || Time.time > w.Until)
            {
                if (w.P.Visible) w.P.Visible = false;
                if (w.Mine && w.P.MyPhysics) w.P.MyPhysics.body.velocity = FxMath.V2(0f, 0f);
                continue;
            }
            if (!w.Mine || !w.P.MyPhysics) continue;
            var to = Path[w.At];
            float dx = _m * to.x - pos.x, dy = to.y - pos.y, d = FxMath.Sqrt(dx * dx + dy * dy);
            if (d < 0.12f && w.At < Path.Length - 1) { w.At++; continue; }
            float v = d < 0.05f ? 0f : w.P.MyPhysics.TrueSpeed * w.Fast / d;
            w.P.MyPhysics.body.velocity = FxMath.V2(dx * v, dy * v);
        }
    }

    // 乗り込みが終わった: 当たりを戻し、板の先にいる人を甲板へ返す (戦いの後に戻る所にもなる)
    internal static void Land()
    {
        foreach (var w in Walkers) Release(w);
        Walkers.Clear();
    }

    private static void Release(Walker w)
    {
        if (!w.Mine || !w.P) return;
        if (w.P.MyPhysics) w.P.MyPhysics.body.velocity = FxMath.V2(0f, 0f);
        if (w.Solid && w.P.Collider) w.P.Collider.enabled = true;
        if (!Voyage.IsAirship(Ship) || w.P.transform.position.y > -13.9f) return; // 船がもう無い (部屋を出た) 時は動かさない
        var at = FxMath.V2(_m * Inside.x, Inside.y);
        if (w.P == PlayerControl.LocalPlayer) Net.Teleport.Self(at);
        else if (w.P.NetTransform) w.P.NetTransform.RpcSnapTo(at);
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
        if (_phase == Phase.Leave) DropshipLift.Unframe();
        _phase = Phase.Off;
        if (_cam) _cam.targetTexture = null;
        if (_stage) Object.Destroy(_stage);
        if (_set) Object.Destroy(_set);
        if (_rt) { _rt.Release(); Object.Destroy(_rt); }
        if (_quadMesh) Object.Destroy(_quadMesh);
        if (_quadMat) Object.Destroy(_quadMat);
        if (_hullMat) Object.Destroy(_hullMat);
        _stage = _set = _quad = null;
        _shipT = _camT = _quadT = null;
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

    internal static string Stat() => $"phase={_phase} t={(On ? FlightWire.Mono() - _t0 : 0):0.0} at=({_x:0.0},{_y:0.0}) drawing={_drawing} hatch={_hatch:0.00} power={_power:0.00} walkers={Walkers.Count} hold={_hold}";
}
