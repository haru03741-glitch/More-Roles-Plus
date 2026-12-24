using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;
using Op = MoreRolesPlus.Roles.CasketWork.Op;

namespace MoreRolesPlus.UI;

// 棺を開ける作業の窓 (枠・× の位置・出方と消え方は本編の作業画面と同じ)。
//   根 = 先を掴んで引くと、巻いている所から順に剥がれる。手が先へ行き過ぎると張り詰め、そのまま引くとちぎれて大きな音が出る (速いが居場所がばれる)
//        剥がれる早さ・張り・ちぎれる条件はここで決め、しなり・ぶつかり・絵は RootRig が受け持つ
//   釘 = 押している間かなてこに力が掛かり、針が帯に入った所で離すと浮く (帯の芯なら 1 回で抜ける)。外すと打ち戻る。
//        側ごとに次に抜ける釘が決まっていて、その釘だけ時々小さく震える。ほかの釘は帯が細い。中から叩かれると光って帯が広がる
//   蓋 = 押さえている間ずれていく (進みはホストが数える)
// 絵は立体で描いた物 (casket_*.png)。描いた場面の座標 (棺の長手 x・奥行き y・高さ z) から窓の位置へ Pos で直す
internal static unsafe class CasketWindow
{
    private const float K = 885.714f / 200f;                   // 場面の 1 = 窓の何単位
    private const float Sin = 0.898794f, Cos = 0.438371f;      // 見下ろす角度 64 度
    private const float LidTop = CasketRoots.LidTop, Ppu = 200f;
    private const float W = 6.5f, H = 4.64f;
    private const int Segs = RootRig.Main;
    private static readonly float[] NailX = { -0.44f, -0.28f, -0.10f, 0.12f, 0.27f, 0.44f };
    private static readonly float[] NailY = { -0.21f, 0.205f, -0.21f, -0.21f, 0.205f, -0.21f };
    private static readonly bool[] NailBack = { false, true, false, false, true, false };

    private const float PeelSec = 2.0f;        // 音を立てずに 1 本を剥がしきる秒
    private const float Slack = 0.3f, SnapAt = 1.05f, SnapHold = 0.16f;
    private const float SweepSec = 0.85f;      // 針が端から端まで動く秒
    private const float BandLoose = 0.24f, BandTight = 0.1f, TapWiden = 1.7f, Core = 0.4f;
    private const float PlateY = 1.993f;       // 枠の上の、案内の字を出す暗い窓
    private const float GaugeY = -1.86f, GaugeW = 893f / Ppu * 0.72f;

    private sealed class Strand
    {
        public float[] Px, Py;                 // 巻いている道筋 (付け根 → 先・窓の座標)
        public float Len, S = 1f;              // 道筋の長さ・まだ巻いている割合
        public float Strain, Hot;              // 張り具合・張り詰めている秒
        public bool Out;                       // 済んだ
        public float OutAt;                    // 済んだ時刻
    }

    private static UiWindow _w;
    private static Transform _t, _lid;
    private static readonly Strand[] _roots = new Strand[CasketWork.Roots];
    private static RootRig _rig;
    private static Mesh _rigMesh, _markMesh;
    private static Il2CppStructArray<Vector3> _rigV, _markV;
    private static Il2CppStructArray<Vector2> _rigUv;
    private static Il2CppStructArray<Color32> _rigC, _markC;
    private static Il2CppStructArray<int> _rigI;
    private static bool _drawn;                // 止まった姿を描き終えた (毎フレーム描き直さない)
    private static int _carry = -1;            // 剥がし終えた根を、指を離すまで持っている
    private static readonly SpriteRenderer[] _nails = new SpriteRenderer[CasketWork.Nails];
    private static readonly SpriteRenderer[] _glows = new SpriteRenderer[CasketWork.Nails];
    private static readonly int[] _nailLook = new int[CasketWork.Nails]; // 今出している姿 (-1 = 動いている最中・9 = 抜けた)
    private static Sprite _soft;
    private static SpriteRenderer _pry, _gauge, _band, _core, _needle, _bodySr, _fly;
    private static TextMeshPro _hint, _mate;
    private static string _hintShown, _mateShown;
    private static int _pairShown;             // 相手の字を作った時の組み合わせ (側と 2 人の番号)
    private static Material _rootMat, _bodyMat;
    private static Sprite[] _nailF, _pryF, _pryB;
    private static Sprite _nailOut;
    private static byte _site = 255;
    private static int _grab = -1, _nail = -1;
    private static float _power, _dir, _bandAt, _wait, _creakAt, _lidShown, _nextLidSound, _openAt, _denied = -9f;
    private static float _flyAt = -9f, _flyX, _flyY;
    private static bool _pushing, _was;
    private static float _pushAt;
    private static int _done;                  // 手元で済ませた手順 (確かめ用)
    private static uint _seed = 77;

    // 確かめ用: 置いた指 (残り秒・始まり → 終わり)
    private static float _tT, _tLen, _tHold, _tx0, _ty0, _tx1, _ty1;
    private static int _testNail = -1;
    private static float _autoGap = -1f, _autoT;    // 自動で最後まで開ける (手順の間の秒・負 = しない)

    internal static bool Open => _w != null && _w.Root && UiWindow.Current == _w;
    internal static byte Site => Open ? _site : (byte)255;

    private static Vector2 Pos(float x, float y, float z) => FxMath.V2(x * K, ((y + 0.005f) * Sin + (z - 0.12f) * Cos) * K);

    internal static bool Show(byte site)
    {
        if (Open) return true;
        _w = UiWindow.Open("Casket", FxMath.V2(W, H), OnClosed, task: true);
        if (_w == null) return false;
        _site = site;
        _t = _w.Root.transform;
        _grab = _nail = _carry = -1;
        _wait = _power = 0f;
        _pushing = _was = false;
        _hintShown = _mateShown = null;
        _openAt = Time.time;
        _done = 0;
        _tT = 0f;
        _testNail = -1;
        _autoGap = -1f;
        var s = CasketWork.Find(site);
        _lidShown = s?.Lid ?? 0f;
        Build(site, s);
        MoveSpeed.Add("Casket", 0f, 9999f);
        var lp = PlayerControl.LocalPlayer;
        if (lp && lp.MyPhysics && lp.MyPhysics.body) lp.MyPhysics.body.velocity = Vector2.zero;
        return true;
    }

    internal static void Close()
    {
        if (Open) _w.Close();
    }

    private static void OnClosed()
    {
        MoveSpeed.Remove("Casket");
        byte site = _site;
        _site = 255;
        // 絵は、窓が下へ滑って消え終えてから捨てる
        Mesh rig = _rigMesh, marks = _markMesh;
        var mat = _bodyMat;
        if (_w != null) _w.OnGone = () =>
        {
            if (rig) Object.Destroy(rig);
            if (marks) Object.Destroy(marks);
            if (mat) Object.Destroy(mat);
        };
        _w = null;
        if (site != 255) CasketWork.Send(site, Op.Leave);
        System.Array.Clear(_roots, 0, _roots.Length);
        _rigMesh = _markMesh = null;
        _rig = null;
        _rigV = _markV = null;
        _rigUv = null;
        _rigC = _markC = null;
        _rigI = null;
        _bodyMat = null;
        _fly = null;
    }

    // ---- 作る ----

    private static Sprite Pic(string name, float px = 0.5f, float py = 0.5f) => ButtonIcons.Load(name, Ppu, FxMath.V2(px, py));

    private static Sprite[] Strip(string name, int n, float px, float py)
    {
        var tex = Pic(name).texture;
        int w = tex.width / n, h = tex.height;
        var a = new Sprite[n];
        for (int i = 0; i < n; i++)
        {
            a[i] = Sprite.Create(tex, new Rect(i * w, 0, w, h), FxMath.V2(px, py), Ppu, 0, SpriteMeshType.FullRect);
            a[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return a;
    }

    private static Sprite Soft() => _soft ? _soft : _soft = FxSprites.Rect(64, 64, FxSprites.Soft, "MrpCasketGlow");

    private static SpriteRenderer Put(string name, Transform parent, Sprite sp, Vector2 at, int order, float scale = 1f)
    {
        var go = Widget.Node(name, parent, 5);
        go.transform.localPosition = FxMath.V3(at.x, at.y, -order * 0.01f);
        go.transform.localScale = FxMath.V3(scale, scale, 1f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        sr.sortingOrder = order;
        return sr;
    }

    private static void Build(byte site, CasketWork.State s)
    {
        if (_nailF == null || !_nailF[0])
        {
            _nailF = Strip("casket_nail", 7, 0.5f, 0.3788f);
            _pryF = Strip("casket_pryf", 7, 0.7318f, 0.8079f);
            _pryB = Strip("casket_pryb", 7, 0.7318f, 0.0902f);
            _nailOut = Pic("casket_nail_out", 0.5f, 0.5952f);
        }
        var zero = FxMath.V2(0f, 0f);
        Put("Bg", _t, Pic("casket_bg"), zero, 1);
        var p = PortKit.ById(site);
        int col = p && p.Data != null ? p.Data.DefaultOutfit.ColorId : -1;
        BuildBody(col);
        _lid = Widget.Node("Lid", _t, 5).transform;
        Put("LidArt", _lid, Pic("casket_lid"), zero, 4);
        for (int i = 0; i < CasketWork.Nails; i++)
        {
            var at = Pos(NailX[i], NailY[i], LidTop);
            Put("Hole", _lid, _nailF[6], at, 5);
            _nails[i] = Put("Nail", _lid, _nailF[0], at, 6);
            // 中から漏れる明かり (叩かれている間だけ)
            _glows[i] = Put("Glow", _lid, Soft(), at, 7, 0.95f);
            _glows[i].enabled = false;
            _nailLook[i] = -1;
        }
        var bloom = Put("Bloom", _t, Pic("casket_bloom"), zero, 3);
        if (col >= 0 && col < Palette.PlayerColors.Length) bloom.color = (Color)Palette.PlayerColors[col];
        _pry = Put("Pry", _lid, _pryF[0], zero, 8);
        _pry.enabled = false;
        BuildRoots(s);
        Put("Frame", _t, Pic("casket_frame"), zero, 30);
        var g = FxMath.V2(0f, GaugeY);
        _gauge = Put("Gauge", _t, Pic("casket_gauge"), g, 20, 0.72f);
        _band = Put("Band", _t, Pic("casket_band"), g, 21);
        _core = Put("Core", _t, Pic("casket_band"), g, 22);
        _core.color = FxMath.Rgba(1f, 0.78f, 0.35f, 1f);
        _needle = Put("Needle", _t, Pic("casket_needle"), g, 23, 0.72f);
        ShowGauge(false);
        BuildText();
    }

    private static void BuildText()
    {
        _hint = _mate = null;
        var hud = Vanilla.Hud;
        var src = hud && hud.TaskPanel ? hud.TaskPanel.taskText : null;
        if (!src) return;
        _hint = Flight.FlightHud.Label(src, _t, FxMath.V3(0f, PlateY, -0.4f), 4.1f, 0.3f, 1.6f, TextAlignmentOptions.Center);
        _mate = Flight.FlightHud.Label(src, _t, FxMath.V3(0f, PlateY - 0.085f, -0.4f), 4.1f, 0.2f, 1.1f, TextAlignmentOptions.Center);
        foreach (var t in new[] { _hint, _mate })
        {
            t.sortingOrder = 40;
            t.outlineWidth = 0f;
            t.fontStyle = FontStyles.Normal;
            t.enableAutoSizing = true; // 枠の窓に収まる大きさまで縮める (言語で長さが違う)
            t.fontSizeMin = 0.7f;
        }
        _hint.fontSizeMax = 1.7f;
        _mate.fontSizeMax = 1.1f;
        _hint.color = FxMath.Rgba(0.93f, 0.97f, 0.94f, 1f);
        _mate.color = FxMath.Rgba(0.62f, 0.8f, 0.7f, 1f);
    }

    // 蓋の下に横たわる囚われの人 (本編の体の絵)
    private static void BuildBody(int color)
    {
        _bodySr = null;
        var lp = PlayerControl.LocalPlayer;
        var body = lp && lp.cosmetics && lp.cosmetics.currentBodySprite != null ? lp.cosmetics.currentBodySprite.BodySprite : null;
        if (!body || !body.sprite || color < 0 || color >= Palette.PlayerColors.Length) return;
        var sp = Menu.MrpBodySkin.Plain(body.sprite);
        var b = sp.bounds;
        var c = b.center;
        float size = FxMath.Min(1.3f / FxMath.Max(b.size.x, 0.1f), 2.6f / FxMath.Max(b.size.y, 0.1f));
        _bodySr = Put("Inside", _t, sp, FxMath.V2(0.35f - c.y * size, 0.16f + c.x * size), 2, size);
        var plain = FxHands.PlayerMat(); // 自分が着ている全身の着せ替えの材質を写さない
        _bodyMat = new Material(plain ? plain : body.sharedMaterial) { hideFlags = HideFlags.HideAndDontSave };
        _bodyMat.SetFloat(Shader.PropertyToID("_Outline"), 0f);
        _bodySr.sharedMaterial = _bodyMat;
        PlayerMaterial.SetColors(color, _bodySr);
        var used = _bodySr.sharedMaterial;
        if (used && used.Pointer != _bodyMat.Pointer) { Object.Destroy(_bodyMat); _bodyMat = used; } // 色付けが写しを作った時は、そちらを片付ける
        _bodySr.transform.localEulerAngles = FxMath.V3(0f, 0f, -90f);
    }

    private static void BuildRoots(CasketWork.State s)
    {
        _rig = new RootRig(CasketWork.Roots, CasketRoots.Elevation, K, CasketRoots.HalfX, CasketRoots.HalfY, LidTop, 7 + _site) { ClipX = W / 2f - 0.03f, ClipY = H / 2f - 0.03f };
        for (int i = 0; i < CasketWork.Roots; i++) _rig.Build(i, CasketRoots.Path(i), 0.033f, 0.017f, s != null && s.RootGone(i));
        _rig.Grow();
        for (int i = 0; i < CasketWork.Roots; i++)
        {
            var r = _roots[i] = new Strand { Px = new float[Segs + 1], Py = new float[Segs + 1], Out = s != null && s.RootGone(i), OutAt = -9f };
            for (int k = 0; k <= Segs; k++)
            {
                _rig.Path(i, k, out r.Px[k], out r.Py[k]);
                if (k > 0) r.Len += Dist(r.Px[k] - r.Px[k - 1], r.Py[k] - r.Py[k - 1]);
            }
        }
        if (!_rootMat) _rootMat = new Material(Shader.Find("Sprites/Default")) { hideFlags = HideFlags.HideAndDontSave, mainTexture = Pic("casket_bark").texture };
        int n = _rig.V.Length / 2, m = _rig.MarkV.Length / 2;
        _rigV = new Il2CppStructArray<Vector3>((long)n);
        _rigUv = new Il2CppStructArray<Vector2>((long)n);
        _rigC = new Il2CppStructArray<Color32>((long)n);
        _rigI = new Il2CppStructArray<int>((long)_rig.Idx.Length);
        _markV = new Il2CppStructArray<Vector3>((long)m);
        _markC = new Il2CppStructArray<Color32>((long)m);
        var uv = new Il2CppStructArray<Vector2>((long)m);
        var idx = new Il2CppStructArray<int>((long)_rig.MarkIdx.Length);
        _rigMesh = Net("Roots", _t, 10);
        _markMesh = Net("Marks", _lid, 5);
        _rig.Draw();
        for (int k = 0; k < m; k++) uv[k] = FxMath.V2(_rig.MarkUv[k * 2], _rig.MarkUv[k * 2 + 1]);
        for (int k = 0; k < idx.Length; k++) idx[k] = _rig.MarkIdx[k];
        Upload();
        _markMesh.uv = uv;
        _markMesh.triangles = idx;
        _drawn = false;
    }

    private static Mesh Net(string name, Transform parent, int order)
    {
        var go = Widget.Node(name, parent, 5);
        go.transform.localPosition = FxMath.V3(0f, 0f, -order * 0.01f);
        var mesh = new Mesh { name = "MrpCasket" + name, hideFlags = HideFlags.HideAndDontSave };
        mesh.MarkDynamic();
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = _rootMat;
        mr.sortingOrder = order;
        return mesh;
    }

    private static void Write(float[] from, byte[] tint, Il2CppStructArray<Vector3> v, Il2CppStructArray<Color32> c)
    {
        int n = from.Length / 2, head = 4 * System.IntPtr.Size;
        float* vp = (float*)((byte*)v.Pointer + head);
        fixed (float* f = from)
            for (int k = 0; k < n; k++) { vp[k * 3] = f[k * 2]; vp[k * 3 + 1] = f[k * 2 + 1]; }
        fixed (byte* t = tint) System.Buffer.MemoryCopy(t, (byte*)c.Pointer + head, tint.Length, tint.Length);
    }

    // 計算した形を網目へ写す (絵の座標・並び・跡は、変わった時だけ)
    private static void Upload()
    {
        int head = 4 * System.IntPtr.Size;
        Write(_rig.V, _rig.C, _rigV, _rigC);
        _rigMesh.vertices = _rigV;
        _rigMesh.colors32 = _rigC;
        if (_rig.UvNew)
        {
            _rig.UvNew = false;
            fixed (float* u = _rig.Uv) System.Buffer.MemoryCopy(u, (byte*)_rigUv.Pointer + head, _rig.Uv.Length * 4L, _rig.Uv.Length * 4L);
            _rigMesh.uv = _rigUv;
        }
        if (_rig.IdxNew)
        {
            _rig.IdxNew = false;
            fixed (int* t = _rig.Idx) System.Buffer.MemoryCopy(t, (byte*)_rigI.Pointer + head, _rig.Idx.Length * 4L, _rig.Idx.Length * 4L);
            _rigMesh.triangles = _rigI;
        }
        if (!_rig.MarkNew) return;
        _rig.MarkNew = false;
        Write(_rig.MarkV, _rig.MarkC, _markV, _markC);
        _markMesh.vertices = _markV;
        _markMesh.colors32 = _markC;
    }

    private static float Dist(float x, float y) => FxMath.Sqrt(x * x + y * y);

    private static void At(Strand r, float s, out float x, out float y)
    {
        float u = FxMath.Clamp01(s) * Segs;
        int a = System.Math.Min((int)u, Segs - 1);
        float f = u - a;
        x = r.Px[a] + (r.Px[a + 1] - r.Px[a]) * f;
        y = r.Py[a] + (r.Py[a + 1] - r.Py[a]) * f;
    }

    // ---- 毎フレーム ----

    internal static void Tick()
    {
        if (!Open) return;
        var s = CasketWork.Find(_site);
        var lp = PlayerControl.LocalPlayer;
        if (!Flight.Battle.Active || MeetingHud.Instance || !PortKit.Alive(lp)) { Close(); return; }
        float dt = FxMath.Min(Time.deltaTime, 0.05f), now = Time.time;
        // 手が席を取れなかった (2 人とも埋まっていた・離れた)
        if (now - _openAt > 1.5f && (s == null || !s.Has(lp.PlayerId))) { Close(); return; }
        if (_autoGap >= 0f) TickAuto(s, SideOf(s, lp.PlayerId), dt);
        bool down = Point(dt, out float mx, out float my);
        bool press = down && !_was, up = !down && _was;
        _was = down;
        if (_wait > 0f) _wait -= dt;
        int mine = SideOf(s, lp.PlayerId); // 0・1 = 自分の側・-1 = 両方
        TickRoots(s, mine, press, down, mx, my, dt, now);
        DrawNails(s, now);
        TickNails(s, mine, press, down, up, mx, my, dt, now);
        TickFly(now);
        TickLid(s, down, mx, my, dt, now);
        TickHint(s, mine, now);
    }

    private static int SideOf(CasketWork.State s, byte me)
    {
        if (s == null || s.A == 255 || s.B == 255) return -1;
        return s.A == me ? 0 : 1;
    }

    // 指の位置 (窓の座標)。PC = 左ボタン・スマホ = 窓を開いてから触れた 1 本
    private static bool Point(float dt, out float x, out float y)
    {
        if (_tT > 0f)
        {
            _tT -= dt;
            float k = 1f - FxMath.Clamp01((_tT - _tHold) / _tLen);
            x = _tx0 + (_tx1 - _tx0) * k;
            y = _ty0 + (_ty1 - _ty0) * k;
            return _tT > 0f;
        }
        x = y = 0f;
        var hud = Vanilla.Hud;
        var cam = hud ? hud.UICamera : null;
        if (!cam) return false;
        OneFinger.Read(_grab >= 0 || _carry >= 0 || _nail >= 0);
        var v = _t.InverseTransformPoint(cam.ScreenToWorldPoint(OneFinger.Pos));
        x = v.x;
        y = v.y;
        return OneFinger.Held;
    }

    // ---- 根 ----

    private static void TickRoots(CasketWork.State s, int mine, bool press, bool down, float mx, float my, float dt, float now)
    {
        if (press && _nail < 0 && now > _openAt + 0.15f) Grab(mine, mx, my);
        if (!down)
        {
            if (_grab >= 0) _rig.Drop(_grab);
            if (_carry >= 0) _rig.Drop(_carry);
            _grab = _carry = -1;
        }
        for (int i = 0; i < _roots.Length; i++)
        {
            var r = _roots[i];
            // ほかの人が済ませた・生え直した
            bool gone = s != null && s.RootGone(i);
            if (gone && !r.Out) Finish(i, false, now);
            else if (!gone && r.Out && now - r.OutAt > 1.5f && _rig.R[i].Gone)
            {
                r.Out = false;
                r.S = 1f;
                r.Strain = r.Hot = 0f;
                _rig.Sprout(i);
            }
            if (r.Out) continue;
            if (_grab == i) { Pull(i, r, mx, my, dt, now); if (r.Out) continue; }
            else if (r.S < 1f || r.Strain > 0f)
            {
                // 離すと少しずつ巻き戻る
                r.Strain = FxMath.MoveTowards(r.Strain, 0f, dt * 3f);
                r.Hot = 0f;
                r.S = FxMath.Min(1f, r.S + dt * 0.12f);
            }
            else continue;
            var g = _rig.R[i];
            g.S = r.S;
            g.Strain = r.Strain;
            g.Crack = FxMath.Clamp01(r.Hot / SnapHold);
            g.Awake = true;
        }
        if (_carry >= 0) _rig.Hold(_carry, mx, my);
        bool busy = _rig.Busy;
        if (!busy && _drawn) return;
        _rig.Step(dt);
        _rig.Draw();
        Upload();
        _drawn = !busy;
    }

    private static void Grab(int mine, float mx, float my)
    {
        float best = 0.5f;
        for (int i = 0; i < _roots.Length; i++)
        {
            var r = _roots[i];
            if (r.Out || _rig.R[i].Grow < 1f || (mine >= 0 && i / 2 != mine)) continue;
            // 掴めるのは先の側だけ (床へ垂れている所から、蓋の縁を越えた少し先まで)
            for (int k = Segs * 2 / 3; k <= Segs && r.S > 0.95f; k++)
            {
                float d = Dist(r.Px[k] - mx, r.Py[k] - my);
                if (d < best) { best = d; _grab = i; }
            }
            _rig.Tip(i, out float hx, out float hy);
            float h = Dist(hx - mx, hy - my);
            if (h < best) { best = h; _grab = i; }
        }
        if (_grab >= 0) Hearing.Self("casket_creep_1", 0.35f, 1.1f);
    }

    private static void Pull(int i, Strand r, float mx, float my, float dt, float now)
    {
        At(r, r.S, out float bx, out float by);
        float free = (1f - r.S) * r.Len + Slack, d = Dist(mx - bx, my - by), over = d - free;
        if (over > 0f) r.S -= FxMath.Min(1f / PeelSec, over * 2.2f) * dt;
        r.Strain += (FxMath.Clamp01(over / SnapAt) - r.Strain) * FxMath.Min(1f, dt * 14f);
        r.Hot = over > SnapAt ? r.Hot + dt : 0f;
        _rig.Hold(i, mx, my);
        if (over > 0.05f && now >= _creakAt)
        {
            _creakAt = now + 0.75f - 0.3f * r.Strain;
            Hearing.Self((int)(now * 3f) % 2 == 0 ? "casket_creep_1" : "casket_creep_2", 0.25f + 0.4f * r.Strain, 0.85f + 0.4f * r.Strain);
        }
        if (r.Hot >= SnapHold)
        {
            Finish(i, true, now);
            Hearing.Self("casket_snap", 0.9f);
            Step(Op.Snap, i);
        }
        else if (r.S <= 0.08f)
        {
            Finish(i, false, now);
            Hearing.Self("casket_peel", 0.6f);
            Step(Op.Peel, i);
        }
    }

    private static void Finish(int i, bool torn, float now)
    {
        var r = _roots[i];
        r.Out = true;
        r.OutAt = now;
        if (torn) _rig.Tear(i);
        else _rig.Free(i);
        if (_grab != i) return;
        _grab = -1;
        _carry = i;
    }

    private static void Step(Op op, int arg)
    {
        _done++;
        CasketWork.Send(_site, op, (byte)arg);
    }

    // ---- 釘 ----

    private static float BandHalf(CasketWork.State s, int n)
    {
        bool loose = s.Loose(n / 3) == n;
        return (loose ? BandLoose * (s.Tapped ? TapWiden : 1f) : BandTight) * 0.5f;
    }

    private static void DrawNails(CasketWork.State s, float now)
    {
        for (int i = 0; i < CasketWork.Nails; i++)
        {
            int st = s?.Nail[i] ?? 0;
            var sr = _nails[i];
            bool vis = st < CasketWork.NailOut;
            if (sr.enabled != vis) { sr.enabled = vis; if (!vis) Fly(i); }
            if (!vis) { if (_nailLook[i] != 9) { _nailLook[i] = 9; _glows[i].enabled = false; } continue; }
            // 次に抜ける釘は時々小さく震える。中から叩かれている間は光って大きく震える
            bool loose = s != null && s.SideOpen(i / 3) && s.Loose(i / 3) == i;
            bool lit = loose && s.Tapped;
            float beat = now * 0.45f + i * 0.31f;
            beat -= (int)beat;
            float j = lit ? 0.022f : loose && beat < 0.12f ? 0.012f : 0f;
            // 止まっている釘は書き直さない
            int look = j > 0f || _nail == i ? -1 : st;
            if (look >= 0 && _nailLook[i] == look) continue;
            _nailLook[i] = look;
            int f = st == 0 ? 0 : 3;
            if (_nail == i) f = System.Math.Min(f + (int)(_power * 2.4f), 5);
            sr.sprite = _nailF[f];
            var at = Pos(NailX[i], NailY[i], LidTop);
            sr.transform.localPosition = FxMath.V3(at.x + (j > 0f ? FxMath.Sin(now * 90f) * j : 0f), at.y, -0.06f);
            sr.color = lit ? FxMath.Rgba(1f, 0.86f, 0.5f, 1f) : FxMath.Rgba(1f, 1f, 1f, 1f);
            if (_glows[i].enabled != lit) _glows[i].enabled = lit;
            if (lit) _glows[i].color = FxMath.Rgba(1f, 0.72f, 0.3f, 0.62f + 0.3f * FxMath.Sin(now * 14f));
            float big = lit ? 1.18f + 0.1f * FxMath.Sin(now * 14f) : 1f;
            sr.transform.localScale = FxMath.V3(big, big, 1f);
        }
    }

    private static void TickNails(CasketWork.State s, int mine, bool press, bool down, bool up, float mx, float my, float dt, float now)
    {
        if (s == null) return;
        if (press && _grab < 0 && _carry < 0 && _nail < 0 && _wait <= 0f && now > _openAt + 0.15f) StartPry(s, mine, mx, my, now);
        if (_nail < 0) return;
        if (s.Nail[_nail] >= CasketWork.NailOut) { EndPry(); return; }
        _power += _dir * dt / SweepSec;
        if (_power >= 1f) { _power = 1f; _dir = -1f; }
        else if (_power <= 0f) { _power = 0f; _dir = 1f; }
        float half = BandHalf(s, _nail), off = System.Math.Abs(_power - _bandAt);
        int pf = System.Math.Min(6, (int)(_power * 6.99f));
        _pry.sprite = NailBack[_nail] ? _pryB[pf] : _pryF[pf];
        float x0 = -GaugeW * 0.465f, span = GaugeW * 0.93f;
        _needle.transform.localPosition = FxMath.V3(x0 + span * _power, GaugeY, -0.23f);
        Span(_band, x0 + span * _bandAt, span * half * 2f);
        Span(_core, x0 + span * _bandAt, span * half * 2f * Core);
        // 確かめ用: 帯の芯に入ったら離す
        if (_testNail == _nail && off < half * Core * 0.6f) { _tT = 0f; _testNail = -1; up = true; down = false; }
        if (down && !up) return;
        int n = _nail;
        if (off <= half)
        {
            bool free = off <= half * Core || s.Nail[n] == 1;
            Hearing.Self(free ? "casket_pull" : "casket_rise", 0.6f);
            Step(free ? Op.NailFree : Op.NailUp, n);
            _wait = 0.15f;
        }
        else
        {
            Hearing.Self("casket_slip", 0.6f);
            Step(Op.NailSlip, n);
            _wait = 0.45f;
        }
        EndPry();
    }

    private static void StartPry(CasketWork.State s, int mine, float mx, float my, float now)
    {
        float best = 0.34f;
        int hit = -1;
        for (int i = 0; i < CasketWork.Nails; i++)
        {
            if (s.Nail[i] >= CasketWork.NailOut || (mine >= 0 && i / 3 != mine)) continue;
            var p = Pos(NailX[i], NailY[i], LidTop);
            float d = Dist(p.x - mx, p.y - my);
            if (d < best) { best = d; hit = i; }
        }
        if (hit < 0) return;
        if (!s.SideOpen(hit / 3)) { _denied = now; return; }
        _nail = hit;
        _power = 0f;
        _dir = 1f;
        _seed = _seed * 1664525u + 1013904223u + (uint)Time.frameCount;
        _bandAt = 0.42f + 0.42f * ((_seed >> 8) / 16777216f);
        var at = Pos(NailX[hit], NailY[hit], LidTop);
        _pry.transform.localPosition = FxMath.V3(at.x, at.y, -0.08f);
        _pry.enabled = true;
        ShowGauge(true);
        Hearing.Self("casket_pry", 0.4f);
    }

    private static void EndPry()
    {
        _nail = -1;
        _pry.enabled = false;
        ShowGauge(false);
    }

    private static void Span(SpriteRenderer sr, float x, float w)
    {
        sr.transform.localPosition = FxMath.V3(x, GaugeY, -sr.sortingOrder * 0.01f);
        sr.transform.localScale = FxMath.V3(w / (185f / Ppu), 0.72f, 1f);
    }

    private static void ShowGauge(bool on) => _gauge.enabled = _band.enabled = _core.enabled = _needle.enabled = on;

    // 抜けた釘が跳ねて落ちる (短い間だけの物なので、窓の中の 1 枚を使い回す)
    private static void Fly(int i)
    {
        if (Time.time - _openAt < 0.3f) return;
        if (!_fly) _fly = Put("NailOut", _t, _nailOut, FxMath.V2(0f, 0f), 16);
        var at = Pos(NailX[i], NailY[i], LidTop);
        _flyX = at.x;
        _flyY = at.y;
        _flyAt = Time.time;
        _fly.enabled = true;
    }

    private static void TickFly(float now)
    {
        if (!_fly || !_fly.enabled) return;
        float t = now - _flyAt;
        if (t > 0.8f) { _fly.enabled = false; return; }
        _fly.transform.localPosition = FxMath.V3(_flyX + 0.9f * t, _flyY + 2.6f * t - 6.5f * t * t, -0.16f);
        _fly.transform.localEulerAngles = FxMath.V3(0f, 0f, -620f * t);
        _fly.color = FxMath.Rgba(1f, 1f, 1f, FxMath.Clamp01((0.8f - t) * 4f));
    }

    // ---- 蓋 ----

    private static void TickLid(CasketWork.State s, bool down, float mx, float my, float dt, float now)
    {
        bool ready = s != null && s.Ready;
        bool push = ready && down && System.Math.Abs(mx) < 2.7f && System.Math.Abs(my) < 1.9f;
        if (push != _pushing || (push && now >= _pushAt))
        {
            _pushing = push;
            _pushAt = now + CasketWork.PushEvery;
            CasketWork.Send(_site, push ? Op.Push : Op.Release);
        }
        float goal = s?.Lid ?? 0f;
        // 押している間は、次の知らせが届くまで手元でも少し進める
        if (push) goal = FxMath.Min(1f, goal + 0.02f);
        bool moving = goal > _lidShown + 0.002f;
        _lidShown += (goal - _lidShown) * FxMath.Min(1f, dt * 5f);
        float k = _lidShown, j = push ? FxMath.Sin(now * 47f) * 0.008f : 0f;
        _lid.localPosition = FxMath.V3(-0.6f * k + j, -1.2f * k, 0f);
        _lid.localEulerAngles = FxMath.V3(0f, 0f, 5f * k);
        if (push && moving && now >= _nextLidSound)
        {
            _nextLidSound = now + 1.35f;
            Hearing.Self("casket_lid", 0.5f, 0.95f + 0.1f * k);
        }
    }

    // ---- 案内の字 ----

    private static void TickHint(CasketWork.State s, int mine, float now)
    {
        if (!_hint) return;
        string h;
        if (s != null && s.Ready) h = "Casket.Hint.Lid";
        else if (now - _denied < 1.6f) h = "Casket.Hint.Locked";
        else
        {
            bool open = s != null && (mine >= 0 ? s.SideOpen(mine) : (s.SideOpen(0) && !s.SideDone(0)) || (s.SideOpen(1) && !s.SideDone(1)));
            bool waits = s != null && mine >= 0 && s.SideDone(mine);
            h = waits ? "Casket.Hint.Wait" : open || _nail >= 0 ? "Casket.Hint.Nail" : "Casket.Hint.Root";
        }
        if (h != _hintShown) { _hintShown = h; _hint.text = new Text(h); }
        int pair = s == null || mine < 0 ? -1 : mine << 16 | s.A << 8 | s.B;
        if (pair == _pairShown && _mateShown != null) return;
        _pairShown = pair;
        string m = "";
        if (s != null && mine >= 0)
        {
            var o = PortKit.ById(mine == 0 ? s.B : s.A);
            if (o && o.Data != null) m = new Text(mine == 0 ? "Casket.Mate.Left" : "Casket.Mate.Right").With("name", o.Data.PlayerName);
            else _pairShown = -2; // 相手の情報がまだ届いていない → 次のコマでもう一度
        }
        if (m == _mateShown) return;
        _mateShown = m;
        _mate.text = m;
        bool two = m.Length > 0;
        _hint.fontSizeMax = two ? 1.3f : 1.7f;
        _hint.transform.localPosition = FxMath.V3(0f, two ? PlateY + 0.065f : PlateY, -0.4f);
    }

    // ---- 外からの知らせ ----

    // 棺が開いた (席はホストが片付けている)
    internal static void Opened(byte site)
    {
        if (!Open || site != _site) return;
        _site = 255;
        _w.Close();
    }

    // 船の揺れで手が離れた
    internal static void Shaken(byte site)
    {
        if (!Open || site != _site) return;
        _site = 255;
        _w.Close();
        PortKit.Notice(new Text("Casket.Shaken"));
    }

    // ---- 確かめ用 ----

    internal static string Describe() =>
        !Open ? "closed" : $"open site={_site} done={_done} grab={_grab} nail={_nail} power={_power:0.00} band={_bandAt:0.00} push={_pushing} lid={_lidShown:0.00} roots={string.Join("/", System.Array.ConvertAll(new[] { 0, 1, 2, 3 }, i => _rig.Describe(i)))}";

    // 先を掴んで付け根の向こうまで sec 秒で引く (短い秒ほどちぎれる)
    internal static bool TestRoot(int i, float sec)
    {
        if (!Open || i < 0 || i >= _roots.Length || _roots[i].Out) return false;
        var r = _roots[i];
        _rig.Tip(i, out _tx0, out _ty0);
        float ex = r.Px[0] - _tx0, ey = r.Py[0] - _ty0, l = Dist(ex, ey);
        _tx1 = r.Px[0] + ex / l * (r.Len + 0.5f);
        _ty1 = r.Py[0] + ey / l * (r.Len + 0.5f);
        _tT = _tLen = sec;
        _tHold = 0f;
        return true;
    }

    // 根の先を掴んで、窓のその位置まで sec 秒で動かし、hold 秒持ってから離す (隣の根をまたぐ・途中で離す・戻す、の確かめ用)
    internal static bool TestDrag(int i, float x, float y, float sec, float hold)
    {
        if (!Open || i < 0 || i >= _roots.Length || _roots[i].Out) return false;
        _rig.Tip(i, out _tx0, out _ty0);
        _tx1 = x;
        _ty1 = y;
        _tLen = sec;
        _tT = sec + hold;
        _tHold = hold;
        return true;
    }

    // 釘を押して帯の芯で離す (sec を渡すと、その秒だけ押して離す)
    internal static bool TestNail(int i, float sec)
    {
        if (!Open || i < 0 || i >= CasketWork.Nails) return false;
        var at = Pos(NailX[i], NailY[i], LidTop);
        _tx0 = _tx1 = at.x;
        _ty0 = _ty1 = at.y;
        _testNail = sec > 0f ? -1 : i;
        _tT = _tLen = sec > 0f ? sec : 6f;
        _tHold = 0f;
        return true;
    }

    internal static bool TestAuto(float gap)
    {
        if (!Open) return false;
        _autoGap = gap;
        _autoT = 0f;
        return true;
    }

    private static void TickAuto(CasketWork.State s, int mine, float dt)
    {
        if (s == null || _tT > 0f || _nail >= 0 || (_autoT += dt) < _autoGap) return;
        _autoT = 0f;
        if (s.Ready) { TestHold(CasketWork.LidSec + 2f); return; }
        for (int side = 0; side < 2; side++)
        {
            if ((mine >= 0 && side != mine) || s.SideDone(side)) continue;
            if (!s.RootGone(side * 2)) TestRoot(side * 2, 2.6f);
            else if (!s.RootGone(side * 2 + 1)) TestRoot(side * 2 + 1, 2.6f);
            else TestNail(s.Loose(side), 0f);
            return;
        }
    }

    internal static bool TestHold(float sec)
    {
        if (!Open) return false;
        _tx0 = _tx1 = _ty0 = _ty1 = 0f;
        _tT = _tLen = sec;
        _tHold = 0f;
        return true;
    }
}
