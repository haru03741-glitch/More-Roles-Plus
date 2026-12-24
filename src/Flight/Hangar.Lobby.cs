using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// ロビー (本編の小さな船の中) を、格納庫に停まっている船にする。後ろの蓋に近づくと渡し板になって下り、そのまま歩いて格納庫へ出られる。
// 船は本編のロビーの絵のまま動かさず、格納庫の方を船に合わせて置く (大きさは同じ)。場面の切り替えも読み込みの画面も無い。
// 床の発着口と観測窓の外は、裏で組んだ 3D の夜の街 (スマホは星空のまま)。
// 絵と当たりは自分の端末だけで作る。蓋には電文が要らない:「誰かが口のそばか外にいる」で開くので、どの端末でも同じように開く。発着口と窓の戸は操作盤で動かす (Hangar.Dock)。
// MOD なしのホストの部屋では何もしない (その部屋では外を歩けない人がいる)
internal static partial class Hangar
{
    // 本編のロビーの寸法 (世界の座標): 後ろの蓋の絵の真ん中・敷居の高さ
    private const float RearX = 0.03f, RearY = -2.24f, LobbySillX = 0.035f, LobbySillY = -3.58f;
    // 後ろの蓋の絵 (dropship_rear 668×375) の中の、開く板 (画素・左上から)
    private const int RearW = 668, RearH = 375, DoorL = 88, DoorR = 581, DoorT = 133, DoorB = 321;
    private const float LobbyFloorZ = 12f;          // 船の絵 (11) より奥
    private const float LobbyFade = 0.9f;           // 星空から格納庫へ替わる長さ
    private const float NearDoor = -0.25f;          // ここより手前 (足元) に人が来たら蓋を開ける
    // 街: 船の絵と同じ縮尺 (3D の小さな船の幅 15.92 ÷ ロビーの船の幅 12.31)・見下ろす場所と高さ・現れる長さ
    private const float CityUnit = 1.293f, CityFov = 34f, CityX = 200f, CityY = 150f, CityZ = -500f, CityShow = 2.2f;
    private const float SinE = 0.58f;
    private static readonly float CosE = FxMath.Sqrt(1f - SinE * SinE);
    private static readonly bool CityHere = !System.OperatingSystem.IsAndroid();
    private static readonly object CityOwner = new();

    private static LobbyBehaviour _lobby;
    private static GameObject _lobbyRoot;
    private static float _lobbyShow, _lobbyT;       // 格納庫の現れ具合・蓋が下り始めてからの秒
    private static bool _lobbyOpen, _lobbyWarm, _lobbyOut;
    private static SpriteRenderer _panel, _lobbyRamp;
    private static SpriteRenderer[] _rearParts;
    private static GameObject _cityQuad;
    private static Material _cityMat;
    private static float _cityT;
    private static int _lobbyTick;

    // 毎フレーム (本編のカメラが人に付いた後)
    internal static void LobbyTick(float dt)
    {
        if (!Core.Season.LobbyInHangar) return;
        var lobby = LobbyBehaviour.Instance;
        if (!lobby || ShipStatus.Instance)
        {
            if (_lobbyRoot || _lobbyWarm) LobbyEnd();
            return;
        }
        if (_lobby != lobby) { if (_lobbyWarm) LobbyEnd(); _lobby = lobby; }
        if (!_lobbyRoot)
        {
            var c = AmongUsClient.Instance;
            if (!c || !(c.AmHost || VersionCheck.HostSame) || !PlayerControl.LocalPlayer) return;
            if (!_lobbyWarm) { _lobbyWarm = true; LobbyWarm(); return; }
            if (!_base || _things == null || !_glowArt || !_inArt || !DockReady || !EntryRoom.Ready) return;
            LobbyBuild();
        }
        if (_lobbyShow < 1f)
        {
            _lobbyShow = FxMath.Min(1f, _lobbyShow + dt / LobbyFade);
            foreach (var s in Lit) if (s) s.color = FxMath.Rgba(1f, 1f, 1f, _lobbyShow);
            foreach (var s in Voids) if (s) s.color = FxMath.Rgba(0f, 0f, 0f, _lobbyShow);
            if (_glow) _glow.color = FxMath.Rgba(1f, 1f, 1f, _lobbyShow);
            EntryRoom.Show(_lobbyShow);
        }
        _lobbyTick++;
        if (_lobbyTick % 6 == 0) LobbyLook();
        if (_lobbyTick % 3 == 0 && _lobbyShow >= 1f) Glimmer(Time.time);
        HangarSound.Tick(Time.time, _lobbyOut, Cx, Cy, 1f);
        LobbyLid(dt);
        DockTick(dt);
        LobbyCity(dt);
    }

    private static void LobbyWarm()
    {
        Preload.Image("MapArt", "hangar_base", () => Base());
        Preload.Image("MapArt", "hangar_props", () => Cuts());
        StairWarm();
        EntryRoom.Warm();
        DockWarm();
        Preload.Image("MapArt", "hangar_glow", () => GlowArt());
        Preload.Image("MapArt", "hangar_hatch_in", () => InArt());
        Preload.Image("MapArt", "dropship_rear", null);
        HangarSound.Warm();
        MrpBundle.WantHull();
    }

    private static void LobbyBuild()
    {
        F = 1f;
        Cx = LobbySillX - HatchX;
        Cy = LobbySillY - SillY;
        FloorZ = LobbyFloorZ;
        _lobbyRoot = FxRoot.New("MrpLobbyHangar", 0, _lobby.transform);
        Lit.Clear();
        Voids.Clear();
        Room(_lobbyRoot.transform, null, _shutMask);
        Walls(_lobbyRoot.transform, false);
        _lobbyShow = _lobbyT = _cityT = 0f;
        _lobbyOpen = _lobbyOut = false;
        foreach (var s in Lit) if (s) s.color = Color.clear;
        foreach (var s in Voids) if (s) s.color = Color.clear;
        if (_glow) _glow.color = Color.clear;
        EntryRoom.Show(0f);
        // 停まっている船なので、噴射の炎は消す
        foreach (string n in new[] { "RightEngine", "LeftEngine" })
        {
            var e = _lobby.transform.Find(n);
            if (e) e.gameObject.SetActive(false);
        }
        HangarSound.LobbyFloors(_lobby, Cx, Cy);
        // 船の中は本編のロビーのままなので、名前が出るのは降りた先の床だけ
        static Rect Here(Rect r) => new(r.position + Origin, r.size);
        Roles.AnnexPlaces.Add(Roles.AnnexPlaces.Entry, _lobbyRoot.transform, false, Here(EntryArea));
        Roles.AnnexPlaces.Add(Roles.AnnexPlaces.Hangar, _lobbyRoot.transform, false, Here(DeckArea), Here(AisleArea), Here(new Rect(DownX - StairHalf, AlcoveS, StairX - DownX + StairHalf * 2f, B - AlcoveS)));
        Plugin.Logger.LogInfo($"[Hangar] lobby built at=({Cx:0.00},{Cy:0.00})");
    }

    private static void LobbyEnd()
    {
        CityLens.Close(CityOwner);
        Roles.AnnexPlaces.Remove(_lobbyRoot ? _lobbyRoot.transform : null);
        if (_lobbyRoot) Object.Destroy(_lobbyRoot);
        _lobbyRoot = null;
        _cityQuad = null;
        _panel = _lobbyRamp = null;
        _rearParts = null;
        _lobby = null;
        _lobbyWarm = _lobbyOpen = _lobbyOut = false;
        HangarSound.Stop();
        _shutMask = 0;
        if (!_open) { DockClear(); Lit.Clear(); Voids.Clear(); _glow = _core = null; }
    }

    // 誰かが口のそばか外にいるか・自分が船の外にいるか
    private static void LobbyLook()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        var me = lp.GetTruePosition();
        _lobbyOut = me.y < LobbySillY + 0.2f || me.x > LobbySillX + 3.2f;
        if (_lobbyOpen || _lobbyShow < 1f) return;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p) continue;
            var f = p.GetTruePosition();
            if (f.y > NearDoor || FxMath.Abs(f.x - LobbySillX) > HatchHalf + 0.6f) continue;
            LobbyOpenLid(f.y < LobbySillY);
            return;
        }
    }

    // 後ろの蓋の絵を、動かない枠と倒れる板に分けて置き直す。already = 着いた時にはもう誰かが外にいる (下りた形で始める)
    private static void LobbyOpenLid(bool already)
    {
        var bg = _lobby.transform.Find("Background");
        var rear = bg ? bg.Find("dropship_rear") : null;
        var src = rear ? rear.GetComponent<SpriteRenderer>() : null;
        var art = ButtonIcons.Decode("MapArt", "dropship_rear", 100f, new Vector2(0.5f, 0.5f));
        if (!src || !art) { _lobbyOpen = true; _lobbyT = -1f; Plugin.Logger.LogWarning("[Hangar] lobby lid not found"); return; }
        _lobbyOpen = true;
        _lobbyT = already ? 60f : 0f;
        src.enabled = false;
        var root = _lobbyRoot.transform;
        float front = (LobbySillY + BodyLift) / 1000f - 0.00002f; // 口の中の人より手前・外へ出た人より奥
        _rearParts = new[]
        {
            Piece(root, art.texture, 0, 0, RearW, DoorT, front),
            Piece(root, art.texture, 0, DoorT, DoorL, DoorB - DoorT, front),
            Piece(root, art.texture, DoorR, DoorT, RearW - DoorR, DoorB - DoorT, front),
            Piece(root, art.texture, 0, DoorB, RearW, RearH - DoorB, 10.9f),
        };
        _panel = Piece(root, art.texture, DoorL, DoorT, DoorR - DoorL, DoorB - DoorT, front - 0.00001f);
        _lobbyRamp = Put(root, "MrpHangarRamp", InArt(), HatchX, SillY, 10.8f, ShipLayer, null); // 視界の外の写しにも写る層
        _lobbyRamp.enabled = false;
        if (!already) Hearing.Self("hangar_hatch", 0.75f);
        LobbyPose();
    }

    // 絵の一部を、元の絵と同じ所に置く (基準点は下の縁の真ん中 = 蝶番)
    private static SpriteRenderer Piece(Transform root, Texture2D tex, int x, int y, int w, int h, float z)
    {
        var sp = Sprite.Create(tex, new Rect(x, RearH - y - h, w, h), new Vector2(0.5f, 0f), 100f, 0, SpriteMeshType.FullRect);
        sp.hideFlags = HideFlags.HideAndDontSave;
        var go = FxRoot.New("MrpLobbyRear", 0, root);
        go.transform.position = FxMath.V3(RearX + (x + w * 0.5f - RearW * 0.5f) / 100f, RearY + (RearH * 0.5f - y - h) / 100f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        return sr;
    }

    private static void LobbyLid(float dt)
    {
        if (!_lobbyOpen || _lobbyT < 0f) return;
        _lobbyT += dt;
        LobbyPose();
    }

    private static void LobbyPose()
    {
        float k = FxMath.Clamp(_lobbyT / HatchSec, 0f, 1f);
        k = k * k * (3f - 2f * k);
        PoseLid(_panel, _lobbyRamp, k);
        if (k < 0.96f) return;
        // 船の縁の当たりを、口の所だけ外へ開ける
        var edge = _lobby.GetComponent<EdgeCollider2D>();
        if (edge)
        {
            var old = edge.points;
            var off = edge.offset;
            int n = old.Length;
            // 元の並び = 右下 → 左下 → 左 → 奥 → 右 → 右下。右下から左下への辺を外して、両端を敷居まで延ばす
            var pts = new Il2CppStructArray<Vector2>((long)(n + 1));
            pts[0] = FxMath.V2(LobbySillX - HatchHalf + 0.1f - off.x, LobbySillY - off.y);
            for (int i = 1; i < n; i++) pts[i] = old[i];
            pts[n] = FxMath.V2(LobbySillX + HatchHalf - 0.1f - off.x, LobbySillY - off.y);
            edge.points = pts;
        }
        PoseLid(_panel, _lobbyRamp, 1f);
        _lobbyT = -1f;
    }

    // ---- 発着口の下の街 ----
    private static void LobbyCity(float dt)
    {
        if (!CityHere || _lobbyShow < 1f || !FlightQuality.OuterOn || Arena.Active)
        {
            if (_cityQuad) LobbyCityOff();
            return;
        }
        if (!_lobbyOpen)
        {
            // 外へ出た時に見えているように、蓋が開く前から裏で組んでおく
            if (MrpBundle.FlightReady && !CityLens.On) FlightCity.Prepare();
            return;
        }
        var cam = Camera.main;
        if (!cam) return;
        if (!_cityQuad)
        {
            if (CityLens.On || !MrpBundle.HullMaterials[2] || !CityLens.Ready) return;
            if (!CityLens.Open(CityOwner, CityFov)) { _cityT = -1f; return; }
            _cityQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _cityQuad.name = "MrpLobbyCity";
            Object.Destroy(_cityQuad.GetComponent<Collider>());
            _cityQuad.transform.SetParent(_lobbyRoot.transform, true);
            _cityQuad.transform.position = FxMath.V3(Cx + (L + SplitX) * 0.5f, Cy + (WellY1 + PaneY0) * 0.5f, FloorZ + 1f);
            _cityQuad.transform.localScale = FxMath.V3(SplitX - L + 0.4f, WellY1 - PaneY0 + 0.4f, 1f);
            _cityMat = new Material(MrpBundle.HullMaterials[2]) { name = "MrpLobbyCity", hideFlags = HideFlags.HideAndDontSave };
            _cityMat.SetVector("_Front", new Vector4(Cx + SplitX, Cx + L, 0f, 0f));
            _cityQuad.GetComponent<MeshRenderer>().sharedMaterial = _cityMat;
            _cityT = 0f;
            Plugin.Logger.LogInfo($"[Hangar] lobby city open in {CityLens.BuildMs:0}ms");
        }
        if (!ReferenceEquals(CityLens.Owner, CityOwner)) { LobbyCityOff(); return; }
        bool seen = AnyOpen && MouthInView(cam);
        if (_cityT < 1f && seen) _cityT = FxMath.Min(1f, _cityT + dt / CityShow);
        _cityMat.SetFloat("_Show", _cityT);
        if (AnyOpen) FlightCity.Tick(dt); // どちらも閉じている間は街を動かさない
        if (CityLens.Draw(seen, dt) || !_cityMat.GetTexture("_MainTex")) _cityMat.SetTexture("_MainTex", CityLens.Target);
        if (!seen) return;
        // 2D の床の面と、3D の発着口の高さの面が、同じ大きさで重なる置き方
        var c = cam.transform.position;
        float d = cam.orthographicSize * CityUnit / System.MathF.Tan(CityFov * 0.5f * FxMath.Deg2Rad);
        float gx = CityX + c.x * CityUnit, gz = CityZ + c.y * CityUnit / SinE;
        CityLens.Aim(FxMath.V3(gx, CityY + SinE * d, gz - CosE * d), LobbyView);
    }

    private static readonly Quaternion LobbyView = Quaternion.LookRotation(new Vector3(0f, -SinE, CosE), new Vector3(0f, CosE, SinE));

    private static void LobbyCityOff()
    {
        CityLens.Close(CityOwner);
        if (_cityQuad) Object.Destroy(_cityQuad);
        _cityQuad = null;
        if (_cityMat) Object.Destroy(_cityMat);
        _cityMat = null;
    }

    internal static string LobbyDescribe() => $"root={(bool)_lobbyRoot} show={_lobbyShow:0.00} open={_lobbyOpen} lid={_lobbyT:0.00} out={_lobbyOut} city={(bool)_cityQuad}:{_cityT:0.00} at=({Cx:0.00},{Cy:0.00}) dock[{DockDescribe()}]";
}
