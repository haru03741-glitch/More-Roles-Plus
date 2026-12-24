using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Terrain;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// マップが魔界の赤い街へ変わり果てる見た目 (スケルド以外のマップで儀式が成った後の乗り込みの間)。
// マップは赤い街の高い棟の屋上になる: 床は屋上のコンクリート、壁の面はビルの壁、壁の上は笠木。
// 建物の外 (宇宙・空・崖・海) は、足元の遥か下に広がる 3D の夜の街そのもの (戦いの街を見下ろすカメラで描き、歩けば奥行きの分だけずれて見える)。
// 溶ける順は小さな船から遠い所 (マップの外側) から近い所へ。境目は焼けた縁のように赤く光り、手前の家具は溶ける時に薄れて消える。
// マップの形 (床・壁の面・建物の外) は床の地図から 1 回だけ読み、分け方は作業スレッドで作る。毎フレームはシェーダの進みとカメラの置き場だけ。
// 当たり判定と通信には触らない (自分の画面だけ)
internal static class MapMelt
{
    private static readonly float Ppu = OperatingSystem.IsAndroid() ? 16f : 24f; // 形の地図の画素/単位
    private const int Sq = 128, SqPerFrame = 6;  // 床の地図を読む四角 (画素) と 1 フレームに読む数
    private const float Margin = 4f;             // 部屋の外の余白 (世界の単位)
    private const float SkyMargin = 10f, SkyOut = 40f; // エアシップ: 溶ける形を作る余白と、その外へ板を広げる幅 (引いたカメラでも空の端が出ない)
    private const float Ledge = 0.45f;           // 床と壁の面のまわりの、建物の外のうち笠木 (壁の上) にする幅
    private const int VoidMin = 400;             // 床でも面でもない所のかたまりのうち、これより狭い物は机の上の物の穴 (建物の中)
    private const int MeltW = 256;               // 溶ける時刻の地図の横の画素
    private const float Edge = 0.045f;           // 溶けきるまでの時間の幅 (全体の長さに対する割合)
    private const float MinZ = 0.3f;             // 家具と人 (z ≈ 0) より奥
    private const float RoofW = 6f, RoofD = 4.5f, FacadeW = 4f; // タイルの周期 (Blender の台本と同じ)
    // 足元の街: 2D の 1 単位が 3D の何単位か・画角・屋上が街のいちばん高い棟よりどれだけ上か・見下ろす角度 (本編の絵と同じ縮み 0.58)
    internal static float PerUnit = 2.2f, Fov = 34f, Clear = 150f;
    internal static Vector2 Vantage = new(-500f, -1700f); // 中心街の南の中層の街区 (北に塔の並ぶ中心街が見える)
    private const float SinE = 0.58f;
    // エアシップ: 船は機首 (画面の左・反転なら右) へ飛び続けているので、足元の街が後ろへ流れていく。
    // 街が見え始めてから CruiseUp 秒かけて巡航の速さへ (3D の単位/秒)。始まりの所は、進みきっても街の端が出ないように進む向きの逆へ寄せる
    internal static float Cruise = 150f;
    private const float CruiseFrom = 1900f, CruiseTo = -2900f, CruiseUp = 6f;
    private static float _fly, _flySpeed, _flyDir;
    private static readonly float CosE = MathF.Sqrt(1f - SinE * SinE);

    private static readonly float StandGap = OperatingSystem.IsAndroid() ? 6.2f : 4.8f; // 行灯と供花の間隔 (ゆらす格子)
    private const float StandSec = 0.9f;          // 前線が足元を過ぎてから立ちきるまで
    private const float StandLag = 0.25f;         // 前線が過ぎてから立ち始めるまで

    private sealed class Stand { public GameObject Go; public SpriteRenderer Sr, Glow; public float At; public bool Lantern; public float Shown = -1f; }
    private static readonly List<Stand> Stands = new();
    private static Sprite _glow;
    private static GameObject _standRoot; // 世界の縮尺 1 (船が反転・拡大されていても立つ物を歪めない)

    // 視界の外の写し: 本編は視界の外に「人を除いたマップの絵」(影のカメラが船の層を描いた物) を重ねるので、
    // 板はそこに写らない。影のカメラにだけ写る層に、溶けた後の見た目を粗く焼いた絵を置き、溶けの進みで透け具合を書き換える
    private static readonly float TwinPpu = OperatingSystem.IsAndroid() ? 6f : 8f;
    private const float TwinSec = 0.2f;
    private const int ShadowOnlyLayer = 10;
    private static GameObject _twinGo;
    private static Texture2D _twinTex;
    private static byte[] _twinPx;
    private static float[] _twinAt;
    private static Sprite _twinSprite;
    private static float _twinLast; // 写しのいちばん遅く溶ける所 (溶けきったら書き換えを止める)
    private static int _twinW, _twinH;
    private static byte[] _roofPx, _facadePx;

    private static readonly object Owner = new();
    private static int _stage = -1;
    private static int _w, _h, _next;
    private static float _x0, _y0;
    private static byte[] _floor, _face, _sq, _sqFace;
    private static Task<(byte[] px, byte[] melt, int mh, List<(float x, float y, float at)> stands, float[] at)> _work;
    private static Texture2D _maskTex, _meltTex;
    private static Material _mat;
    private static GameObject _go;
    private static Mesh _mesh;
    private static Bounds _b;
    private static Vector2 _keep;
    private static Rect _keepRect;
    private static bool _outside, _noCity;
    private static float _start, _dur, _z, _plane;
    private static int _gen, _tId;
    private static Texture2D _roof, _facade;
    // 溶けた所の家具と小物 (描き物・元の色・溶ける時刻・書き終えた)。止める時に元の色へ戻す
    private sealed class Prop
    {
        public SpriteRenderer Sr; public Color C; public float At; public bool Done, Started, WasOn;
        public Material Mat, Melt;
    }
    private const float PropSec = 1.8f;   // 物が溶けて床へ引くまで (葬儀場が溶ける時と同じくらい)
    private static Material _propMat;
    private static int _propNext;         // Props は溶け始める順。ここより前は始まっている
    private static readonly List<Prop> Melting = new();
    private static readonly List<(MeshRenderer r, float at)> Meshes = new();
    private static readonly List<MeshRenderer> Hidden = new();
    private static int _meltId = -1;
    private static float _soundAt;
    private static readonly List<Prop> Props = new();
    private static float[] _atLow;
    private static int _atW, _atH;

    internal static bool On => _stage >= 0;
    private static float _clearAt = -1f, _clearSec; // 船のために残していた所が魔界へ替わり始めた時刻 (負 = まだ) と、替わり切るまでの長さ
    private static bool _padOn;                      // 船の足元を屋上の床にする (船の絵があるマップだけ)
    private static float _padX0, _padY0, _padX1, _padY1;
    internal static float Hold = -1f; // 確かめ用: 進みをこの値で止める (負 = 止めない)
    internal static float Progress => _stage < 0 ? 0f : Hold >= 0f ? Hold : FxMath.Clamp01((Time.time - _start) / _dur);

    // keep = 最後に溶ける所 (小さな船)・seconds = 溶けきるまで・outside = 部屋の絵の奥 (窓の外の空) だけを変える (エアシップ: 船ごと魔界へ呼ばれる)
    internal static void Begin(Vector2 keep, float seconds, bool outside = false)
    {
        Stop();
        var ship = ShipStatus.Instance;
        if (!ship || ship.AllRooms == null || !FloorMask.Active) return;
        bool any = false;
        Bounds b = default;
        _keepRect = new Rect(keep.x, keep.y, 0f, 0f);
        foreach (var r in ship.AllRooms)
        {
            if (!r || !r.roomArea) continue;
            var rb = r.roomArea.bounds;
            if (!any) { b = rb; any = true; } else b.Encapsulate(rb);
            // 乗り込む部屋 (小さな船) は最後まで溶かさない
            // (エアシップは空だけが替わり、部屋は溶けないので残す所は無い)
            if (!outside && r.roomArea.OverlapPoint(keep)) _keepRect = new Rect(rb.min.x, rb.min.y, rb.size.x, rb.size.y);
        }
        if (!any) return;
        // 船の絵は部屋の外へはみ出した所 (屋根・噴射機) も残す
        _padOn = !outside && DropshipLift.Hull(out _hull);
        if (_padOn)
        {
            var hull = _hull;
            _padX0 = hull.min.x; _padY0 = hull.min.y; _padX1 = hull.max.x; _padY1 = hull.max.y;
            b.Encapsulate(hull);
            var k = _keepRect;
            float kx = Math.Min(k.xMin, hull.min.x), ky = Math.Min(k.yMin, hull.min.y);
            _keepRect = new Rect(kx, ky, Math.Max(k.xMax, hull.max.x) - kx, Math.Max(k.yMax, hull.max.y) - ky);
        }
        b.Expand((outside ? SkyMargin : Margin) * 2f);
        _b = b;
        _w = (int)MathF.Ceiling(b.size.x * Ppu / Sq) * Sq;
        _h = (int)MathF.Ceiling(b.size.y * Ppu / Sq) * Sq;
        _x0 = b.min.x;
        _y0 = b.min.y;
        _floor = new byte[_w * _h];
        _face = new byte[_w * _h];
        _keep = keep;
        _outside = outside;
        _fly = _flySpeed = 0f;
        _flyDir = ship.transform.lossyScale.x < 0f ? 1f : -1f;
        _noCity = false;
        _start = Time.time;
        _dur = Math.Max(1f, seconds);
        _next = 0;
        _gen = GameClock.TerrainGen;
        _stage = 0;
        MrpBundle.WantHull();
        if (MrpBundle.FlightReady) FlightCity.Prepare();
    }

    internal static void Stop()
    {
        foreach (var p in Props)
        {
            // 写しの材質は描画物が先に消えていても捨てる (船ごと消えた時も残さない)
            if (p.Sr && p.Started)
            {
                p.Sr.color = p.C;
                if (p.Melt) p.Sr.sharedMaterial = p.Mat;
                p.Sr.enabled = p.WasOn;
            }
            if (p.Melt) Object.Destroy(p.Melt);
            p.Melt = null;
        }
        ClearClouds();
        ClearSnow();
        foreach (var r in Hidden) if (r) r.enabled = true;
        Hidden.Clear();
        Meshes.Clear();
        Props.Clear();
        Melting.Clear();
        _propNext = 0;
        if (_propMat) Object.Destroy(_propMat);
        _propMat = null;
        Stands.Clear();
        CityLens.Close(Owner);
        if (_go) Object.Destroy(_go);
        if (_around) Object.Destroy(_around);
        if (_aroundMesh) Object.Destroy(_aroundMesh);
        if (_aroundMat) Object.Destroy(_aroundMat);
        _around = null;
        _aroundMesh = null;
        _aroundMat = null;
        if (_standRoot) Object.Destroy(_standRoot);
        _standRoot = null;
        if (_twinSprite) Object.Destroy(_twinSprite);
        _twinSprite = null;
        if (_twinGo) Object.Destroy(_twinGo);
        if (_twinTex) Object.Destroy(_twinTex);
        _twinGo = null;
        _twinTex = null;
        _twinPx = null;
        _twinAt = null;
        if (_maskTex) Object.Destroy(_maskTex);
        if (_meltTex) Object.Destroy(_meltTex);
        if (_mat) Object.Destroy(_mat);
        _go = null;
        _maskTex = _meltTex = null;
        _mat = null;
        _floor = _face = null;
        _work = null;
        _atLow = null;
        _stage = -1;
        _clearAt = -1f;
        _cam = null;
    }

    // 3D の場面へ入る時: 街を手放す (以後、建物の外は黒い空のまま)
    internal static void ReleaseCity()
    {
        if (!On) return;
        _noCity = true;
        CityLens.Close(Owner);
        if (_mat) _mat.SetTexture("_City", Texture2D.blackTexture);
        if (_aroundMat) _aroundMat.SetTexture("_City", Texture2D.blackTexture);
    }

    // 船の絵が手前へ移った (飛び立つ演出の頭): 船のために残していた床と物を、まわりから船の真下へ向かって
    // seconds (蓋が閉まり切るまで) の間に全部魔界へ替える。船が離れた時には、停まっていた所も赤い屋上になっている。
    // 溶ける時刻の地図を作り直す (もう溶けた所 = 0・残っていた所 = 0.24〜0.92・船の真下に近いほど遅い)
    internal static unsafe void ClearShip(Vector2 center, float seconds)
    {
        if (_stage != 3 || _clearAt >= 0f || _outside || _atLow == null) return;
        _clearAt = Time.time;
        _clearSec = Math.Max(0.5f, seconds);
        float ww = _w / Ppu, hh = _h / Ppu, cx = center.x, cy = center.y;
        float reach = 1f;
        for (int i = 0; i < _atLow.Length; i++)
        {
            if (_atLow[i] < 0.995f) continue;
            float dx = _x0 + (i % _atW + 0.5f) / _atW * ww - cx, dy = _y0 + (i / _atW + 0.5f) / _atH * hh - cy;
            reach = Math.Max(reach, MathF.Sqrt(dx * dx + dy * dy));
        }
        _padX = cx; _padY = cy; _padReach = reach;
        bool r8 = _meltTex.format == TextureFormat.R8;
        int step = r8 ? 1 : 4;
        var px = new byte[_atLow.Length * step];
        for (int i = 0; i < _atLow.Length; i++)
        {
            byte v = 0;
            if (_atLow[i] >= 0.995f)
            {
                float wx = _x0 + (i % _atW + 0.5f) / _atW * ww, wy = _y0 + (i / _atW + 0.5f) / _atH * hh;
                v = (byte)(255f * (0.24f + 0.68f * Inward(wx, wy)));
            }
            for (int k = 0; k < step; k++) px[i * step + k] = v;
        }
        var tex = new Texture2D(_atW, _atH, _meltTex.format, false) { name = "MrpMakaiSwallow", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        fixed (byte* p = px) tex.LoadRawTextureData((IntPtr)p, px.Length);
        tex.Apply(false, true);
        Object.Destroy(_meltTex);
        _meltTex = tex;
        _mat.SetTexture("_Melt", tex);
        Surround();
        MeltLate();
    }
    private static Bounds _hull;
    private static float _padX, _padY, _padReach;

    // 残していた所の外側 0 → 船の真下 1 (ゆらぎ付き)
    private static float Inward(float wx, float wy)
    {
        float dx = wx - _padX, dy = wy - _padY, nz = Noise(wx * 0.55f, wy * 0.55f) - 0.5f;
        return FxMath.Clamp01(1f - MathF.Sqrt(dx * dx + dy * dy) / _padReach + 0.25f * nz);
    }

    private static void MeltLate()
    {
        // 船の所に残っていた物 (箱・燃料の口) も、前線が届いた時に溶ける
        var late = new List<Prop>();
        foreach (var pr in ShipStatus.Instance.GetComponentsInChildren<SpriteRenderer>(false))
        {
            if (!pr || !pr.enabled || !pr.sprite || pr.transform.position.z >= _z) continue;
            var c = pr.bounds.center;
            if (AtLow(c.x, c.y) < 0.995f || !InMask(c.x, c.y) || pr.transform.IsChildOf(_standRoot.transform)) continue;
            if (Roles.FxRoot.Current && pr.transform.IsChildOf(Roles.FxRoot.Current)) continue;
            late.Add(new Prop { Sr = pr, C = pr.color, At = 1f + (0.04f + 0.68f * Inward(c.x, c.y)) / 0.795f * _clearSec / _dur });
        }
        // 同じ奥行きの網目 (ファングルの砂浜の縁など) は板の手前に出ることがある。まわりはもう溶けているので、前線が半ばを過ぎた所で消す
        var own = _go.GetComponent<MeshRenderer>();
        foreach (var mr in ShipStatus.Instance.GetComponentsInChildren<MeshRenderer>(false))
        {
            if (!mr || !mr.enabled || mr == own || mr.transform.position.z >= _z + 0.01f || !MapMesh(mr) || mr.transform.IsChildOf(_standRoot.transform)) continue;
            for (int i = Meshes.Count - 1; i >= 0; i--) if (Meshes[i].r == mr) Meshes.RemoveAt(i);
            Meshes.Add((mr, 1f + 0.45f * _clearSec / _dur));
        }
        late.Sort((a, b) => a.At.CompareTo(b.At));
        Props.AddRange(late);
    }

    // 船を追うカメラがマップの外へ出ても街が続くように、板のまわりを足元の街だけの額縁で囲む
    private static void Surround()
    {
        const float Out = 46f;
        float ww = _w / Ppu, hh = _h / Ppu, x0 = _x0 - Out, x1 = _x0 + ww + Out, y0 = _y0 - Out, y1 = _y0 + hh + Out;
        _aroundMat = new Material(_mat) { name = "MrpMakaiAround", hideFlags = HideFlags.HideAndDontSave };
        _aroundMat.SetTexture("_Melt", Texture2D.blackTexture);
        _aroundMat.SetTexture("_Mask", Texture2D.blackTexture);
        _aroundMat.SetFloat("_Outside", 1f);
        _aroundMat.SetFloat(_tId, 1f);
        _aroundMesh = new Mesh { name = "MrpMakaiAround", hideFlags = HideFlags.HideAndDontSave };
        var v = new Vector3[16];
        var tri = new int[24];
        void Box(int i, float ax, float ay, float bx, float by)
        {
            v[i * 4] = new Vector3(ax, ay, 0f); v[i * 4 + 1] = new Vector3(bx, ay, 0f); v[i * 4 + 2] = new Vector3(bx, by, 0f); v[i * 4 + 3] = new Vector3(ax, by, 0f);
            int o = i * 6, b = i * 4;
            tri[o] = b; tri[o + 1] = b + 2; tri[o + 2] = b + 1; tri[o + 3] = b; tri[o + 4] = b + 3; tri[o + 5] = b + 2;
        }
        Box(0, x0, _y0 + hh, x1, y1);
        Box(1, x0, y0, x1, _y0);
        Box(2, x0, _y0, _x0, _y0 + hh);
        Box(3, _x0 + ww, _y0, x1, _y0 + hh);
        _aroundMesh.vertices = v;
        _aroundMesh.triangles = tri;
        _around = new GameObject("MrpMapMeltAround");
        _around.transform.SetParent(_standRoot.transform, false);
        _around.transform.position = new Vector3(0f, 0f, _z);
        _around.AddComponent<MeshFilter>().sharedMesh = _aroundMesh;
        var mr = _around.AddComponent<MeshRenderer>();
        var main = _go.GetComponent<MeshRenderer>();
        mr.sharedMaterial = _aroundMat;
        mr.sortingLayerID = main.sortingLayerID;
        mr.sortingOrder = main.sortingOrder;
    }
    private static GameObject _around;
    private static Mesh _aroundMesh;
    private static Material _aroundMat;

    private static bool InMask(float x, float y) => x > _x0 && y > _y0 && x < _x0 + _w / Ppu && y < _y0 + _h / Ppu;

    // FixedUpdate (Voyage から): 形を読む段を進める
    internal static void Tick()
    {
        if (_stage < 0) return;
        if (_gen != GameClock.TerrainGen || !ShipStatus.Instance) { Stop(); return; }
        if (_stage < 3) Bake();
    }

    // 毎フレーム (本編のカメラが人に付いた後)
    internal static void LateTick(float dt)
    {
        if (_stage != 3) return;
        // 船が消えた (部屋を出た・試合が終わった) か、地形が作り直された: 街のカメラごと片付ける
        if (!_go || _gen != GameClock.TerrainGen) { Stop(); return; }
        float t = Progress;
        if (_clearAt < 0f) { _mat.SetFloat(_tId, t); MeltProps(t); }
        else
        {
            float s = Time.time - _clearAt;
            _mat.SetFloat(_tId, 0.2f + 0.795f * FxMath.Clamp01(s / _clearSec));
            t = 1f + s / _dur; // ここから先は残していた所の時刻 (網目・行灯も同じ時計で進める)
            MeltProps(t);
        }
        TintClouds(t);
        TintSnow(t);
        for (int i = Meshes.Count - 1; i >= 0; i--)
        {
            var (r, at) = Meshes[i];
            if (t < at) continue;
            if (r) r.enabled = false;
            Meshes.RemoveAt(i);
            Hidden.Add(r);
        }
        RiseStands(t);
        _twinWait -= dt;
        if (_twinWait <= 0f) { _twinWait = TwinSec; TickTwin(t); }
        if (!_cam) _cam = Camera.main;
        if (!_cam) return;
        if (!CityLens.On && !_noCity && !Arena.Active && CityLens.Ready) OpenCity();
        if (!ReferenceEquals(CityLens.Owner, Owner)) return;
        bool want = !MeetingHud.Instance && t > 0.01f;
        if (CityLens.Draw(want, dt)) { _mat.SetTexture("_City", CityLens.Target); if (_aroundMat) _aroundMat.SetTexture("_City", CityLens.Target); }
        if (!want) return;
        FlightCity.Tick(FxMath.Min(dt, 0.05f));
        if (_outside) Fly(FxMath.Min(dt, 0.05f));
        Aim(_cam);
    }
    private static Camera _cam;
    private static float _twinWait;

    // ---- 形を読む ----
    private static void Bake()
    {
        switch (_stage)
        {
            case 0:
                // 床の地図と壁の面を四角ごとに読む (隣の四角と端の画素を重ねるので n = Sq + 1 で読み、最後の画素は捨てる)
                int n = Sq + 1, sqW = _w / Sq, sqH = _h / Sq;
                if (_sq == null || _sq.Length != n * n) { _sq = new byte[n * n]; _sqFace = new byte[n * n]; }
                for (int k = 0; k < SqPerFrame && _next < sqW * sqH; k++, _next++)
                {
                    int ax = _next % sqW, ay = _next / sqW;
                    float x = _x0 + ax * Sq / Ppu, y = _y0 + ay * Sq / Ppu, size = Sq / Ppu;
                    FloorMask.Fill(x, y, size, n, _sq);
                    bool face = FloorMask.FaceHeights(x, y, size, n, _sqFace);
                    for (int j = 0; j < Sq; j++)
                    {
                        int at = (ay * Sq + j) * _w + ax * Sq;
                        Buffer.BlockCopy(_sq, j * n, _floor, at, Sq);
                        if (face) Buffer.BlockCopy(_sqFace, j * n, _face, at, Sq);
                        else for (int i = 0; i < Sq; i++) _face[at + i] = 255;
                    }
                }
                if (_next < sqW * sqH) return;
                if (_padOn) Pad();
                // 分け方は作業スレッドで (配列だけを読む)
                byte[] fl = _floor, fa = _face;
                int w = _w, h = _h;
                float x0 = _x0, y0 = _y0, ppu = Ppu;
                // 作業スレッドからは本編の型 (Vector2・Rect の読み取り) に触らないので、数だけを渡す
                if (!LoadTiles()) { Stop(); return; }
                var tw = new Twin { Roof = _roofPx, Facade = _facadePx, Rw = _roof.width, Rh = _roof.height, Fw = _facade.width, Fh = _facade.height, Outside = _outside };
                float kx = _keep.x, ky = _keep.y, k0 = _keepRect.xMin, k1 = _keepRect.yMin, k2 = _keepRect.xMax, k3 = _keepRect.yMax;
                _work = Task.Run(() =>
                {
                    var r = Classify(fl, fa, w, h, x0, y0, ppu, kx, ky, k0, k1, k2, k3);
                    tw.Paint(r.px, r.at, r.mh, w, h, x0, y0, ppu);
                    return r;
                });
                _twin = tw;
                _stage = 1;
                return;
            case 1:
                if (!_work.IsCompleted) return;
                if (_work.IsFaulted) { Plugin.Logger.LogError($"map melt: {_work.Exception?.InnerException?.Message}"); Stop(); return; }
                _stage = 2;
                return;
            case 2:
                if (!MrpBundle.HullMaterials[3]) return; // 素材の読み込みを待つ
                if (!Build(_work.Result)) { Stop(); return; }
                _work = null;
                _floor = _face = null;
                _stage = 3;
                return;
        }
    }

    // 画素ごとに: R = 床・G = 壁の面の中の高さ・B = 壁の面・A = 建物の中。溶ける時刻の地図も作る
    private static (byte[] px, byte[] melt, int mh, List<(float x, float y, float at)> stands, float[] at) Classify(byte[] floor, byte[] face, int w, int h, float x0, float y0, float ppu, float keepX, float keepY, float kx0, float ky0, float kx1, float ky1)
    {
        int n = w * h;
        var comp = new int[n];
        var big = new List<bool> { false };
        var stack = new Stack<int>();
        // 床でも面でもない所のかたまり: 画角の端に触れるか VoidMin より広い物 = 建物の外の候補
        for (int i = 0; i < n; i++)
        {
            if (face[i] != 255 || floor[i] >= 128 || comp[i] != 0) continue;
            int id = big.Count, size = 0;
            bool edge = false;
            comp[i] = id;
            stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), x = p % w, y = p / w;
                size++;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) edge = true;
                if (x > 0) Spread(p - 1, id);
                if (x < w - 1) Spread(p + 1, id);
                if (y > 0) Spread(p - w, id);
                if (y < h - 1) Spread(p + w, id);
            }
            big.Add(edge || size >= VoidMin);
        }
        void Spread(int j, int id)
        {
            if (face[j] == 255 && floor[j] < 128 && comp[j] == 0) { comp[j] = id; stack.Push(j); }
        }
        // 面のかたまり: 建物の外か画角の端に触れる物だけが壁 (触れない物は床に立つ机などの面 = 笠木と同じ塊にする)
        var wallOf = new List<bool>(big);
        for (int i = 0; i < n; i++)
        {
            if (face[i] > FloorMask.FaceTop || comp[i] != 0) continue;
            int id = wallOf.Count;
            bool touches = false;
            comp[i] = id;
            stack.Push(i);
            while (stack.Count > 0)
            {
                int p = stack.Pop(), x = p % w, y = p / w;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) touches = true;
                if (x > 0) Visit(p - 1, id, ref touches);
                if (x < w - 1) Visit(p + 1, id, ref touches);
                if (y > 0) Visit(p - w, id, ref touches);
                if (y < h - 1) Visit(p + w, id, ref touches);
            }
            wallOf.Add(touches);
        }
        void Visit(int j, int id, ref bool touches)
        {
            byte f = face[j];
            if (f <= FloorMask.FaceTop) { if (comp[j] == 0) { comp[j] = id; stack.Push(j); } }
            else if (f == 255 && floor[j] < 128 && comp[j] > 0 && comp[j] < big.Count && big[comp[j]]) touches = true;
        }

        var px = new byte[n * 4];
        var solid = new bool[n];
        // 壁の面: 列ごとに床の真上から続く面の画素の並びを見つけ、並びの中の高さを 0..1 に (下 = 床の線・上 = 面の上端)
        for (int x = 0; x < w; x++)
        {
            int y = 0;
            while (y < h)
            {
                int i0 = y * w + x;
                byte f = face[i0];
                if (f > FloorMask.FaceTop) { y++; continue; }
                int ys = y, top = f;
                while (y < h)
                {
                    byte g = face[y * w + x];
                    if (g > FloorMask.FaceTop || g + 2 < top) break;
                    if (g > top) top = g;
                    y++;
                }
                top = Math.Max(1, top);
                for (int j = ys; j < y; j++)
                {
                    int i = j * w + x;
                    solid[i] = true;
                    px[i * 4 + 1] = (byte)Math.Min(255, face[i] * 255 / top);
                    px[i * 4 + 2] = (byte)(wallOf[comp[i]] ? 255 : 128); // 128 = 床に立つ机などの側面

                }
            }
        }
        for (int i = 0; i < n; i++)
        {
            px[i * 4] = floor[i];
            if (floor[i] >= 128) solid[i] = true;
            else if (face[i] == 255 && comp[i] > 0 && comp[i] < big.Count && !big[comp[i]]) solid[i] = true; // 机の上の物の穴
        }
        // 床と面のまわり Ledge の幅を笠木に (建物の外のうち、建物に近い所)
        int reach = Math.Max(1, (int)MathF.Round(Ledge * ppu));
        var dist = new short[n];
        var q = new Queue<int>();
        for (int i = 0; i < n; i++)
        {
            if (solid[i]) { dist[i] = 0; q.Enqueue(i); }
            else dist[i] = short.MaxValue;
        }
        while (q.Count > 0)
        {
            int p = q.Dequeue(), d = dist[p] + 1;
            if (d > reach) continue;
            int x = p % w, y = p / w;
            if (x > 0 && dist[p - 1] > d) { dist[p - 1] = (short)d; q.Enqueue(p - 1); }
            if (x < w - 1 && dist[p + 1] > d) { dist[p + 1] = (short)d; q.Enqueue(p + 1); }
            if (y > 0 && dist[p - w] > d) { dist[p - w] = (short)d; q.Enqueue(p - w); }
            if (y < h - 1 && dist[p + w] > d) { dist[p + w] = (short)d; q.Enqueue(p + w); }
        }
        for (int i = 0; i < n; i++) px[i * 4 + 3] = (byte)(dist[i] <= reach ? 255 : 0);

        // 溶ける時刻 (0〜1): 船から遠いほど早い・ゆらぎ付き
        float ww = w / ppu, hh = h / ppu;
        int mh = Math.Max(16, (int)(MeltW * hh / ww));
        var at = new float[MeltW * mh];
        float maxD = 1e-3f;
        foreach (var (cx, cy) in new[] { (x0, y0), (x0 + ww, y0), (x0, y0 + hh), (x0 + ww, y0 + hh) })
            maxD = Math.Max(maxD, MathF.Sqrt((cx - keepX) * (cx - keepX) + (cy - keepY) * (cy - keepY)));
        for (int y = 0; y < mh; y++)
            for (int x = 0; x < MeltW; x++)
            {
                float wx = x0 + (x + 0.5f) / MeltW * ww, wy = y0 + (y + 0.5f) / mh * hh;
                float d = MathF.Sqrt((wx - keepX) * (wx - keepX) + (wy - keepY) * (wy - keepY)) / maxD;
                float nz = Noise(wx * 0.18f, wy * 0.18f) * 0.65f + Noise(wx * 0.55f + 13f, wy * 0.55f - 7f) * 0.35f;
                float a0 = FxMath.Clamp01(0.04f + 0.86f * (1f - d) + 0.16f * (nz - 0.5f));
                // 乗り込む部屋のまわり 0.6 は溶けない (前線が部屋の縁で止まる)
                float ox = MathF.Max(kx0 - wx, wx - kx1), oy = MathF.Max(ky0 - wy, wy - ky1);
                if (kx1 > kx0 && ox < 0.6f && oy < 0.6f) a0 = 1f;
                at[y * MeltW + x] = a0;
            }
        var melt = new byte[MeltW * mh];
        for (int i = 0; i < melt.Length; i++) melt[i] = (byte)(at[i] * 255f);

        // 前線の後に床から立ち上がる行灯と供花: ゆらした格子の点のうち、まわりが広く床の所 (壁や机にめり込ませない)
        var stands = new List<(float x, float y, float at)>();
        bool Floor(float wx, float wy)
        {
            int ix = (int)((wx - x0) * ppu), iy = (int)((wy - y0) * ppu);
            return ix >= 0 && iy >= 0 && ix < w && iy < h && floor[iy * w + ix] >= 250 && face[iy * w + ix] > FloorMask.FaceTop;
        }
        int gi = 0;
        for (float gy = y0 + StandGap * 0.5f; gy < y0 + hh; gy += StandGap)
            for (float gx = x0 + StandGap * 0.5f; gx < x0 + ww; gx += StandGap, gi++)
            {
                float sx = gx + (Hash(gi, 3) - 0.5f) * StandGap * 0.6f, sy = gy + (Hash(gi, 7) - 0.5f) * StandGap * 0.6f;
                bool ok = Floor(sx, sy);
                for (int k = 0; ok && k < 8; k++)
                {
                    float an = k * MathF.PI / 4f;
                    ok = Floor(sx + MathF.Cos(an) * 0.42f, sy + MathF.Sin(an) * 0.3f + 0.12f);
                }
                if (!ok) continue;
                // 船の部屋 (最後に溶ける所) の真ん中には立てない
                if ((sx - keepX) * (sx - keepX) + (sy - keepY) * (sy - keepY) < 2.5f * 2.5f) continue;
                int mx = Math.Clamp((int)((sx - x0) / ww * MeltW), 0, MeltW - 1), my = Math.Clamp((int)((sy - y0) / hh * mh), 0, mh - 1);
                stands.Add((sx, sy, at[my * MeltW + mx] * (Hash(gi, 11) < 0.55f ? 1f : -1f)));
            }
        return (px, melt, mh, stands, at);
    }

    // ---- 板を作る ----
    private static unsafe bool Build((byte[] px, byte[] melt, int mh, List<(float x, float y, float at)> stands, float[] at) r)
    {
        var ship = ShipStatus.Instance;
        if (!ship || !LoadTiles()) return false;
        _atLow = r.at;
        _atW = MeltW;
        _atH = r.mh;
        _maskTex = new Texture2D(_w, _h, TextureFormat.RGBA32, false) { name = "MrpMakaiMask", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        fixed (byte* p = r.px) _maskTex.LoadRawTextureData((IntPtr)p, r.px.Length);
        _maskTex.Apply(false, true);
        // 溶ける時刻は R で引く (R8 が無い端末は RGBA32 に同じ値を並べる)
        bool r8 = SystemInfo.SupportsTextureFormat(TextureFormat.R8);
        byte[] melt = r.melt;
        if (!r8)
        {
            melt = new byte[r.melt.Length * 4];
            for (int i = 0; i < r.melt.Length; i++) melt[i * 4] = melt[i * 4 + 1] = melt[i * 4 + 2] = melt[i * 4 + 3] = r.melt[i];
        }
        _meltTex = new Texture2D(MeltW, r.mh, r8 ? TextureFormat.R8 : TextureFormat.RGBA32, false) { name = "MrpMakaiMelt", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        fixed (byte* p = melt) _meltTex.LoadRawTextureData((IntPtr)p, melt.Length);
        _meltTex.Apply(false, true);

        _mat = new Material(MrpBundle.HullMaterials[3]) { name = "MrpMakaiGround", hideFlags = HideFlags.HideAndDontSave };

        _tId = Shader.PropertyToID("_T");
        float ww = _w / Ppu, hh = _h / Ppu;
        _mat.SetTexture("_Mask", _maskTex);
        _mat.SetTexture("_Melt", _meltTex);
        _mat.SetTexture("_Roof", _roof);
        _mat.SetTexture("_Facade", _facade);
        _mat.SetTexture("_City", Texture2D.blackTexture);
        _mat.SetVector("_MaskRect", new Vector4(_x0, _y0, 1f / ww, 1f / hh));
        _mat.SetVector("_Tile", new Vector4(RoofW, RoofD, FacadeW, 0f));
        _mat.SetFloat("_Edge", Edge);
        _mat.SetFloat("_Outside", _outside ? 1f : 0f);
        var room = Roles.FuneralHall.ShipRoomMaterial();
        if (room)
            foreach (var key in new[] { "_MaskLayer", "_MaskComp", "_StencilPass" })
                if (room.HasProperty(key) && _mat.HasProperty(key)) _mat.SetFloat(key, room.GetFloat(key));

        _mesh ??= new Mesh { name = "MrpMakaiQuad", hideFlags = HideFlags.HideAndDontSave, vertices = new[] { new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f), new Vector3(0f, 1f, 0f) }, triangles = new[] { 0, 2, 1, 0, 3, 2 } };
        _go = new GameObject("MrpMapMelt");
        _go.transform.SetParent(ship.transform, true);
        _go.AddComponent<MeshFilter>().sharedMesh = _mesh;
        var mr = _go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _mat;
        // 敷いた絵より手前の描き物 (家具・小物・手前の壁) も、その場所が溶ける時に薄れて消える
        _z = _outside ? BackZ(ship, out var sample) : FrontZ(ship, out sample);
        if (sample) { mr.sortingLayerID = sample.sortingLayerID; mr.sortingOrder = sample.sortingOrder; }
        // 船が左右反転していても、板は世界の座標で敷く (親の縮尺を打ち消して、世界で +ww × +hh にする)
        var ls = ship.transform.lossyScale;
        float sx = Math.Abs(ls.x) < 0.01f ? 1f : ls.x, sy = Math.Abs(ls.y) < 0.01f ? 1f : ls.y;
        float ext = _outside ? SkyOut : 0f;
        _go.transform.localScale = new Vector3((ww + ext * 2f) / sx, (hh + ext * 2f) / sy, 1f);
        _go.transform.position = new Vector3(_x0 - ext, _y0 - ext, _z);
        Props.Clear();
        if (!_outside)
            foreach (var pr in ship.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (!pr || !pr.sprite || pr.transform.position.z >= _z) continue;
                var c = pr.bounds.center;
                float pat = AtLow(c.x, c.y);
                if (pat >= 0.995f) continue; // 乗り込む部屋の物は溶かさない
                Props.Add(new Prop { Sr = pr, C = pr.color, At = pat });
            }
        if (_outside) FindClouds(ship);
        _snow = ship.Type == ShipStatus.MapType.Pb ? Object.FindObjectOfType<SnowManager>() : null;
        _snowMat = null;
        // 手前の網目 (マップの外周の崖など): 範囲のうちいちばん早く溶ける所で消す (絵の部品でないので溶ける材質を掛けられない)
        Meshes.Clear();
        if (!_outside)
            foreach (var mr2 in ship.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!mr2 || mr2 == mr || !mr2.enabled || mr2.transform.position.z >= _z || !MapMesh(mr2)) continue;
                var bb = mr2.bounds;
                float first = 1f;
                for (int gx = 0; gx <= 8; gx++)
                    for (int gy = 0; gy <= 8; gy++)
                        first = Math.Min(first, AtLow(bb.min.x + bb.size.x * gx / 8f, bb.min.y + bb.size.y * gy / 8f));
                Meshes.Add((mr2, first + Edge * 0.5f));
            }
        Props.Sort((a, b) => a.At.CompareTo(b.At));
        _propNext = 0;
        _soundAt = 0f;
        Melting.Clear();
        if (MrpBundle.HullMaterials[4])
        {
            _propMat = new Material(MrpBundle.HullMaterials[4]) { name = "MrpPropMelt", hideFlags = HideFlags.HideAndDontSave };
            if (room)
                foreach (var key in new[] { "_MaskLayer", "_MaskComp", "_StencilPass" })
                    if (room.HasProperty(key) && _propMat.HasProperty(key)) _propMat.SetFloat(key, room.GetFloat(key));
            _meltId = Shader.PropertyToID("_Melt");
        }
        MakeStands(r.stands);
        MakeTwin(ship.transform);
        Plugin.Logger.LogInfo($"map melt: ship scale=({ls.x:0.##},{ls.y:0.##}) quad=({_go.transform.position.x:0.0},{_go.transform.position.y:0.0}) size=({ww:0.0},{hh:0.0}) {_w}x{_h} ppu={Ppu} stands={Stands.Count} z={_z:0.00} props={Props.Count} outside={_outside} baked in {(Time.time - _start) * 1000f:0}ms");
        return true;
    }

    // 影の層に敷く写しの色と溶ける時刻 (作業スレッドで塗る・配列と数だけを使う)
    private sealed class Twin
    {
        public byte[] Roof, Facade, Px;
        public float[] At;
        public int Rw, Rh, Fw, Fh, W, H;
        public bool Outside;

        public void Paint(byte[] mask, float[] at, int mh, int w, int h, float x0, float y0, float ppu)
        {
            float ww = w / ppu, hh = h / ppu;
            W = Math.Max(8, (int)(ww * TwinPpu));
            H = Math.Max(8, (int)(hh * TwinPpu));
            Px = new byte[W * H * 4];
            At = new float[W * H];
            for (int j = 0; j < H; j++)
                for (int i = 0; i < W; i++)
                {
                    float wx = x0 + (i + 0.5f) / TwinPpu, wy = y0 + (j + 0.5f) / TwinPpu;
                    int mx = Math.Min(w - 1, (int)((wx - x0) * ppu)), my = Math.Min(h - 1, (int)((wy - y0) * ppu));
                    int mi = (my * w + mx) * 4, o = (j * W + i) * 4;
                    byte fl = mask[mi], g = mask[mi + 1], face = mask[mi + 2], solid = mask[mi + 3];
                    int ru = Mod((int)(wx / RoofW * Rw), Rw), rv = Mod((int)(wy / RoofD * Rh), Rh), ri = (rv * Rw + ru) * 4;
                    float r = Roof[ri], gg = Roof[ri + 1], b = Roof[ri + 2], k = 1f;
                    if (solid < 128 || Outside) { r = 34f; gg = 5f; b = 7f; } // 建物の外 = 足元の街 (暗い赤)。エアシップは窓の外の空だけ
                    else if (fl >= 128) { }                                     // 屋上の床
                    else if (face >= 192)
                    {
                        int fu = Mod((int)(wx / FacadeW * Fw), Fw), fv = Math.Min(Fh - 1, g * Fh / 256), fi = (fv * Fw + fu) * 4;
                        r = Facade[fi]; gg = Facade[fi + 1]; b = Facade[fi + 2];
                    }
                    else k = face >= 64 ? 0.35f : 0.62f;                       // 机の側面・壁や机の上
                    Px[o] = (byte)(r * k); Px[o + 1] = (byte)(gg * k); Px[o + 2] = (byte)(b * k); Px[o + 3] = 0;
                    int ax = (int)((wx - x0) / ww * MeltW), ay = (int)((wy - y0) / hh * mh);
                    At[j * W + i] = ax < 0 || ay < 0 || ax >= MeltW || ay >= mh ? 1f : at[ay * MeltW + ax];
                }
        }
    }
    private static Twin _twin;

    private static void MakeTwin(Transform ship)
    {
        _twinW = _twin.W;
        _twinH = _twin.H;
        _twinPx = _twin.Px;
        _twinAt = _twin.At;
        _twin = null;
        _twinTex = new Texture2D(_twinW, _twinH, TextureFormat.RGBA32, false) { name = "MrpMakaiTwin", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        _twinGo = new GameObject("MrpMapMeltShadowTwin") { layer = ShadowOnlyLayer };
        _twinGo.transform.SetParent(ship, false);
        var ls = ship.lossyScale;
        _twinGo.transform.localScale = new Vector3(1f / (Math.Abs(ls.x) < 0.01f ? 1f : ls.x), 1f / (Math.Abs(ls.y) < 0.01f ? 1f : ls.y), 1f);
        _twinGo.transform.position = new Vector3(_x0, _y0, _z);
        var sr = _twinGo.AddComponent<SpriteRenderer>();
        sr.sprite = _twinSprite = Sprite.Create(_twinTex, new Rect(0, 0, _twinW, _twinH), Vector2.zero, TwinPpu, 0, SpriteMeshType.FullRect);
        _twinLast = 0f;
        foreach (var a in _twinAt) _twinLast = Math.Max(_twinLast, a);
        _twinWait = 0f;
    }

    private static unsafe void TickTwin(float t)
    {
        if (!_twinTex || _twinPx == null) return;
        bool last = t >= _twinLast + Edge;
        for (int i = 0; i < _twinAt.Length; i++)
        {
            float a = (t - _twinAt[i]) / Edge;
            _twinPx[i * 4 + 3] = (byte)(a <= 0f ? 0 : a >= 1f ? 255 : (int)(a * 255f));
        }
        fixed (byte* p = _twinPx) _twinTex.LoadRawTextureData((IntPtr)p, _twinPx.Length);
        _twinTex.Apply(false, false);
        if (last) _twinPx = null; // 溶けきった: もう書き換えない
    }

    private static int Mod(int a, int m) { int r = a % m; return r < 0 ? r + m : r; }

    // 船の足元 (元の絵では崖や空のこともある) を、船より少し広い角の丸い屋上の床にする。船が離れた後に穴が見えないように
    private static void Pad()
    {
        float cx = (_padX0 + _padX1) * 0.5f, cy = (_padY0 + _padY1) * 0.5f, rx = (_padX1 - _padX0) * 0.5f + 0.3f, ry = (_padY1 - _padY0) * 0.5f + 0.3f;
        int i0 = Math.Max(0, (int)((cx - rx - _x0) * Ppu)), i1 = Math.Min(_w - 1, (int)((cx + rx - _x0) * Ppu));
        int j0 = Math.Max(0, (int)((cy - ry - _y0) * Ppu)), j1 = Math.Min(_h - 1, (int)((cy + ry - _y0) * Ppu));
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                float ex = (_x0 + (i + 0.5f) / Ppu - cx) / rx, ey = (_y0 + (j + 0.5f) / Ppu - cy) / ry;
                ex *= ex; ey *= ey;
                if (ex * ex * ex + ey * ey * ey > 1f) continue;
                _floor[j * _w + i] = 255;
                _face[j * _w + i] = 255;
            }
    }

    // 本編のマップの網目か (層 9 = 地形・層 0 = ミラHQの原子炉の光など)。自分たちが描いた物は除く
    private static bool MapMesh(MeshRenderer r)
    {
        int layer = r.gameObject.layer;
        if (layer != 9 && (layer != 0 || r.name.StartsWith("Mrp", StringComparison.Ordinal))) return false;
        return !Roles.FxRoot.Current || !r.transform.IsChildOf(Roles.FxRoot.Current);
    }

    private static float AtLow(float x, float y)
    {
        if (_atLow == null) return 1f;
        float ww = _w / Ppu, hh = _h / Ppu;
        int px = (int)((x - _x0) / ww * _atW), py = (int)((y - _y0) / hh * _atH);
        if (px < 0 || py < 0 || px >= _atW || py >= _atH) return 1f;
        return _atLow[py * _atW + px];
    }

    private static void MakeStands(List<(float x, float y, float at)> plan)
    {
        Stands.Clear();
        if (_outside) return;
        var room = Roles.FuneralHall.ShipRoomMaterial();
        var ship = _go.transform.parent;
        _standRoot = new GameObject("MrpMapMeltStands");
        _standRoot.transform.SetParent(ship, false);
        var ls = ship.lossyScale;
        _standRoot.transform.localScale = new Vector3(1f / (Math.Abs(ls.x) < 0.01f ? 1f : ls.x), 1f / (Math.Abs(ls.y) < 0.01f ? 1f : ls.y), 1f);
        _glow ??= FxSprites.Rect(64, 40, (u, v) =>
        {
            float dx = u * 2f, dy = v * 2f, d = FxMath.Clamp01(1f - MathF.Sqrt(dx * dx + dy * dy));
            return d * d * (3f - 2f * d);
        }, "MrpMakaiLanternPool");
        int max = OperatingSystem.IsAndroid() ? 28 : 48;
        foreach (var p in plan)
        {
            if (Stands.Count >= max) break;
            bool lantern = p.at >= 0f;
            var sp = Roles.FuneralHall.StandSprite(lantern);
            if (!sp) continue;
            var go = new GameObject("MrpMapMeltStand") { layer = 9 };
            go.transform.SetParent(_standRoot.transform, false);
            go.transform.position = FxMath.V3(p.x, p.y, (p.y + Roles.FuneralHall.BodyLiftOf) / 1000f);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sp;
            if (room) sr.sharedMaterial = room;
            sr.enabled = false;
            SpriteRenderer glow = null;
            if (lantern)
            {
                // 足元の床へ落ちる行灯の明かり (床の層のすぐ手前・人より奥)
                var g = new GameObject("MrpMapMeltLanternPool") { layer = 9 };
                g.transform.SetParent(go.transform, false);
                g.transform.position = FxMath.V3(p.x, p.y + 0.05f, _z - 0.02f);
                g.transform.localScale = FxMath.V3(3.4f, 2.4f, 1f);
                glow = g.AddComponent<SpriteRenderer>();
                glow.sprite = _glow;
                glow.color = FxMath.Rgba(1f, 0.3f, 0.12f, 0f);
                glow.enabled = false;
            }
            Stands.Add(new Stand { Go = go, Sr = sr, Glow = glow, At = MathF.Abs(p.at), Lantern = lantern });
        }
        // 毎フレームの並びを奥行きの順に保つ必要は無い (立つ時刻で間引く)
    }

    // 前線が足元を過ぎてから、濡れた染みの色で床から押し上がり、乾いて元の色になる
    private static void RiseStands(float t)
    {
        for (int i = 0; i < Stands.Count; i++)
        {
            var st = Stands[i];
            float k = FxMath.Clamp01(((t - st.At - Edge * 0.6f) * _dur - StandLag) / StandSec);
            if (k == st.Shown || !st.Sr) continue;
            st.Shown = k;
            bool on = k > 0f;
            if (st.Sr.enabled != on) { st.Sr.enabled = on; if (st.Glow) st.Glow.enabled = on; }
            if (!on) continue;
            float up = 1f - (1f - k) * (1f - k) * (1f - k);
            st.Go.transform.localScale = FxMath.V3(1f, 0.04f + 0.96f * up, 1f);
            float d = FxMath.Clamp01((k - 0.35f) / 0.65f);
            st.Sr.color = FxMath.Rgba(0.3f + 0.7f * d, 0.09f + 0.91f * d, 0.08f + 0.92f * d, FxMath.Clamp01(k * 3f));
            if (st.Glow)
            {
                st.Glow.color = FxMath.Rgba(1f, 0.3f, 0.12f, 0.32f * d);
                st.Glow.transform.localScale = FxMath.V3(3.4f, 2.4f / FxMath.Max(0.04f, 0.04f + 0.96f * up), 1f);
            }
        }
    }

    // 前線が足元に届いた物から、葬儀場が溶ける時と同じ流れで溶かす (上から沈んで床で広がり、黒赤い液になって床へ引く)。
    // 溶けている間の物だけを毎フレーム書く
    private static void MeltProps(float t)
    {
        while (_propNext < Props.Count && Props[_propNext].At <= t)
        {
            var p = Props[_propNext++];
            if (!p.Sr) continue;
            p.Started = true;
            p.WasOn = p.Sr.enabled;
            if (_propMat && p.Sr.sprite)
            {
                p.Mat = p.Sr.sharedMaterial;
                // 絵が図集のどこにあるか (uv の四角)
                var uv = p.Sr.sprite.uv;
                float u0 = 1f, v0 = 1f, u1 = 0f, v1 = 0f;
                for (int k = 0; k < uv.Length; k++)
                {
                    var q = uv[k];
                    if (q.x < u0) u0 = q.x; if (q.x > u1) u1 = q.x;
                    if (q.y < v0) v0 = q.y; if (q.y > v1) v1 = q.y;
                }
                // 物ごとに材質の写しを持たせる (描画物ごとの値の入れ物を使うと、戻した時に絵の部品の絵の指定まで消えて白くなる)
                p.Melt = new Material(_propMat) { hideFlags = HideFlags.HideAndDontSave };
                p.Melt.SetFloat("_U0", u0); p.Melt.SetFloat("_V0", v0); p.Melt.SetFloat("_U1", u1); p.Melt.SetFloat("_V1", v1);
                p.Melt.SetFloat("_Seed", Hash(_propNext, 5) * 7f);
                p.Melt.SetFloat(_meltId, 0f);
                p.Sr.sharedMaterial = p.Melt;
            }
            Melting.Add(p);
            // 葬儀場が溶ける時と同じ音を、溶け始めた物の所で (近くで続けて溶ける時は間を空ける)
            float now = t * _dur;
            if (now >= _soundAt && p.Sr)
            {
                var b = p.Sr.bounds;
                float size = FxMath.Clamp01(b.size.x * b.size.y / 3f);
                if (Hearing.At("hall_melt", b.center.x, b.center.y, 7f, 0.25f + 0.4f * size, pitch: 0.86f + 0.24f * Hash(_propNext, 9)))
                    _soundAt = now + 0.35f;
            }
        }
        for (int i = Melting.Count - 1; i >= 0; i--)
        {
            var p = Melting[i];
            if (!p.Sr) { if (p.Melt) Object.Destroy(p.Melt); p.Melt = null; Melting.RemoveAt(i); continue; }
            float m = FxMath.Clamp01((t - p.At) * _dur / PropSec);
            if (p.Melt) p.Melt.SetFloat(_meltId, m);
            else
            {
                // 溶ける材質が無い時だけ: 焼ける色を通って薄れる
                var c = p.C;
                c.a *= 1f - m;
                p.Sr.color = c;
            }
            if (m >= 1f) { p.Sr.enabled = false; p.Done = true; Melting.RemoveAt(i); }
        }
    }

    // ---- 手前を流れる雲 (エアシップ) ----
    // 空が魔界へ替わるにつれて、白い雲が赤黒い煙の色へ染まって薄くなる
    private static readonly List<(MeshRenderer r, Material was, Material mine, Color c)> Clouds = new();
    private static float _cloudShown;

    private static void FindClouds(ShipStatus ship)
    {
        ClearClouds();
        foreach (var g in ship.GetComponentsInChildren<CloudGenerator>(true))
        {
            var r = g ? g.GetComponent<MeshRenderer>() : null;
            if (!r || !r.sharedMaterial || r.transform.position.z >= _z) continue;
            // 本編の雲の材質は色を変えられないので、同じ絵を色の付けられる材質で描く
            var was = r.sharedMaterial;
            var mine = new Material(Shader.Find("Sprites/Default")) { name = "MrpMeltCloud", mainTexture = was.mainTexture, renderQueue = was.renderQueue, hideFlags = HideFlags.HideAndDontSave };
            r.sharedMaterial = mine;
            Clouds.Add((r, was, mine, new Color(1f, 1f, 1f, 1f)));
        }
        _cloudShown = -1f;
        Plugin.Logger.LogInfo($"map melt: clouds={Clouds.Count}");
    }

    private static void TintClouds(float t)
    {
        if (Clouds.Count == 0) return;
        float k = FxMath.Clamp01(t / 0.6f);
        if (FxMath.Abs(k - _cloudShown) < 0.01f) return;
        _cloudShown = k;
        foreach (var (r, _, mine, c) in Clouds)
            if (r) mine.color = FxMath.Rgba(c.r * (1f - 0.72f * k), c.g * (1f - 0.93f * k), c.b * (1f - 0.92f * k), c.a * (1f - 0.35f * k));
    }

    // ---- 降る雪 (ポーラス) ----
    // 赤い街へ替わるにつれて、雪が火葬の灰の色へ褪せていく。本編は建物の出入りに合わせて濃さだけを書くので、色だけを替える
    private static SnowManager _snow;
    private static Material _snowMat;
    private static Color _snowWas;

    private static void TintSnow(float t)
    {
        if (!_snow) return;
        if (!_snowMat)
        {
            var r = _snow.rend;
            if (!r) return;
            _snowMat = r.material; // 本編も同じ写しへ書く
            _snowWas = _snowMat.color;
        }
        float k = FxMath.Clamp01((t - 0.1f) / 0.6f);
        var c = _snowMat.color;
        float want = 1f - 0.58f * k;
        if (FxMath.Abs(c.r - want) < 0.004f) return;
        _snowMat.color = FxMath.Rgba(want, 1f - 0.65f * k, 1f - 0.65f * k, c.a);
    }

    private static void ClearSnow()
    {
        if (_snowMat)
        {
            var c = _snowMat.color;
            _snowMat.color = FxMath.Rgba(_snowWas.r, _snowWas.g, _snowWas.b, c.a);
        }
        _snow = null;
        _snowMat = null;
    }

    private static void ClearClouds()
    {
        foreach (var (r, was, mine, _) in Clouds)
        {
            if (r) r.sharedMaterial = was;
            if (mine) Object.Destroy(mine);
        }
        Clouds.Clear();
    }

    // ---- 足元の街 ----
    private static void OpenCity()
    {
        if (!CityLens.Open(Owner, Fov)) { _noCity = true; return; }
        Replane();
        _mat.SetTexture("_City", CityLens.Target);
        Plugin.Logger.LogInfo($"map melt: city open in {CityLens.BuildMs:0}ms plane={_plane:0} rt={CityLens.Target.width}x{CityLens.Target.height}");
    }

    internal static void Replane()
    {
        if (!ReferenceEquals(CityLens.Owner, Owner)) return;
        // 屋上の高さ: マップの真下とそのまわりの棟より上 (棟が床を突き抜けて見えないように)
        float x0 = Vantage.x + _b.min.x * PerUnit - 40f, x1 = Vantage.x + _b.max.x * PerUnit + 40f;
        if (_outside) { x0 = FxMath.Min(CruiseTo, -CruiseFrom) - 200f; x1 = -x0; } // 通り道の全部の棟より上を飛ぶ (途中で高さが変わらない)
        float z0 = Vantage.y + _b.min.y * PerUnit / SinE - 40f, z1 = Vantage.y + _b.max.y * PerUnit / SinE + 40f;
        _plane = FlightCity.TopIn(x0, z0, x1, z1) + Clear;
    }

    private static readonly Quaternion View = Quaternion.LookRotation(new Vector3(0f, -SinE, CosE), new Vector3(0f, CosE, SinE));

    private static void Fly(float dt)
    {
        _flySpeed = FxMath.MoveTowards(_flySpeed, Cruise, Cruise / CruiseUp * dt);
        _fly = FxMath.Min(CruiseFrom - CruiseTo, _fly + _flySpeed * dt);
    }

    // 2D の画面の真ん中の床の点の、3D の屋上の面での場所から、画角の分だけ下がった所に置く (屋上の面は 2D と同じ大きさで写る)
    private static void Aim(Camera main)
    {
        var c = main.transform.position;
        float half = main.orthographicSize;
        float d = half * PerUnit / MathF.Tan(Fov * 0.5f * FxMath.Deg2Rad);
        float gx = (_outside ? -_flyDir * CruiseFrom + _flyDir * _fly : Vantage.x) + c.x * PerUnit, gz = Vantage.y + c.y * PerUnit / SinE;
        CityLens.Aim(FxMath.V3(gx, _plane + SinE * d, gz - CosE * d), View);
    }

    // ---- 置き場と素材 ----
    // 部屋の絵 (床と壁) のいちばん手前より少し手前 (マップごとに違う: スケルド 7〜8・ポーラス 2〜3)
    private static float FrontZ(ShipStatus ship, out SpriteRenderer sample)
    {
        float z = float.MaxValue;
        sample = null;
        foreach (var r in ship.AllRooms)
        {
            if (!r) continue;
            foreach (var sr in r.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (!sr || !sr.sprite || sr.gameObject.layer != 9) continue;
                var bs = sr.bounds.size;
                if (bs.x * bs.y < 4f) continue; // 小物でなく部屋の絵
                float zz = sr.transform.position.z;
                if (zz > MinZ && zz < z) { z = zz; sample = sr; }
            }
        }
        return z == float.MaxValue ? 5.5f : Math.Max(MinZ, z - 0.1f);
    }

    // 船体の外側の絵 (部屋の絵よりずっと奥にある) のいちばん奥より少し奥・空の遠い雲より手前
    private static float BackZ(ShipStatus ship, out SpriteRenderer sample)
    {
        float far = 60f;
        foreach (var g in ship.GetComponentsInChildren<CloudGenerator>(true))
            if (g && g.transform.position.z > 20f) far = FxMath.Min(far, g.transform.position.z);
        float z = float.MinValue;
        sample = null;
        foreach (var sr in ship.GetComponentsInChildren<SpriteRenderer>(true))
        {
            if (!sr || !sr.sprite || sr.gameObject.layer != 9) continue;
            float at = sr.transform.position.z;
            if (at <= z || at >= far - 1f) continue;
            var bs = sr.bounds.size;
            if (bs.x * bs.y < 4f) continue;
            z = at;
            sample = sr;
        }
        return z == float.MinValue ? 20f : FxMath.Min(z + 0.3f, far - 0.5f);
    }

    private static bool LoadTiles()
    {
        if (!_roof || _roofPx == null) _roof = Load("makai_roof", out _roofPx);
        if (!_facade || _facadePx == null) _facade = Load("makai_facade", out _facadePx);
        return _roof && _facade;
    }

    // 溶けた後の屋上と壁の絵を先に展開しておく
    internal static void Warm()
    {
        if (_roof && _facade) return;
        Preload.Image("MapArt", "makai_roof", null);
        Preload.Image("MapArt", "makai_facade", null);
        Preload.Step(() => LoadTiles());
    }

    // px = 同じ絵の中身 (RGBA・下の行から)
    private static unsafe Texture2D Load(string name, out byte[] px)
    {
        px = null;
        string res = "MoreRolesPlus.Resources.MapArt." + name + ".png";
        Texture2D tex;
        if (Preload.Take(res) is { } it)
        {
            px = new byte[it.W * it.H * 4];
            System.Runtime.InteropServices.Marshal.Copy(it.P, px, 0, px.Length);
            tex = new Texture2D(it.W, it.H, TextureFormat.RGBA32, false) { name = "MrpMakai_" + name, hideFlags = HideFlags.HideAndDontSave };
            tex.LoadRawTextureData(it.P, px.Length);
            tex.Apply(false, true);
            Preload.Free(it);
        }
        else
        {
            using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
            if (s == null) { Plugin.Logger.LogError($"map melt: {name}.png missing"); return null; }
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var bytes = ms.ToArray();
            var data = new Il2CppStructArray<byte>((long)bytes.Length);
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, Il2Array.Data(data), bytes.Length);
            tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "MrpMakai_" + name, hideFlags = HideFlags.HideAndDontSave };
            if (!tex.LoadImage(data, false)) { Object.Destroy(tex); return null; }
            var pix = tex.GetPixels32();
            px = new byte[tex.width * tex.height * 4];
            System.Runtime.InteropServices.Marshal.Copy(Il2Array.Data(pix), px, 0, px.Length);
        }
        tex.wrapMode = TextureWrapMode.Repeat;
        tex.filterMode = FilterMode.Bilinear;
        return tex;
    }

    private static float Hash(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return (h ^ (h >> 16)) / 4294967295f;
    }

    private static float Noise(float x, float y)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Hash(x0, y0), b = Hash(x0 + 1, y0), c = Hash(x0, y0 + 1), d = Hash(x0 + 1, y0 + 1);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    internal static string Stat() => On ? $"melt stage={_stage} t={Progress:0.00} {_w}x{_h} city={(ReferenceEquals(CityLens.Owner, Owner) ? "on" : _noCity ? "off" : "wait")} plane={_plane:0} props={Props.Count}" : "melt off";
}
