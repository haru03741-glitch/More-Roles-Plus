using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// 化物の遺影に写す人: 渡された人の立ち絵 (着せ替え込み) を横 1 列に並べて 1 枚の絵に焼き、FlightToon の材質 19 (遺影の写真) へ渡す。
// 写真の番号 0 (真ん中の大きな遺影) が並びの先頭の人になる。渡していない間は、シェーダが誰でもない人を描く。
// 本編の Unity は Camera.Render が削られているので、遠くに置いた立ち絵を有効にしたカメラに写させる。
// 帽子などの絵は遅れて読み込まれるので、しばらく写し続けてから立ち絵とカメラを捨てる (絵は残る)。
// 戦いが終わって 3D からも出たら、自分で絵を手放す
internal static class MournPhotos
{
    internal const int Max = 6;
    private const int CellW = 384, CellH = 320;    // 1 人の升 (画素)。写真が使うのは真ん中だけで、横の余りは大きな帽子が隣の人に掛からないための余白
    private const float ShootSec = 6f;             // 写し続ける秒 (帽子などの絵が読み込まれるまで)
    private const int Layer = 31;                  // 本編が使っていない層 (他のカメラに写らず、他の物も写さない)
    private const float FrameH = 1.12f;            // 升の縦に入る高さ (体の高さ = 1)
    private const float FrameMid = 0.78f;          // 升の真ん中の高さ (足元 = 0)。足は額の下へ切れ、上に帽子の分を空ける
    private const float FrameRight = 0.04f;        // 顔の飾りは体より右へ出るので、その分だけ右へ寄せる
    private static readonly Vector3 Studio = new(-700f, 700f, 0f);

    private static readonly int TexId = Shader.PropertyToID("_MrpMournTex"), NumId = Shader.PropertyToID("_MrpMournN");
    private static RenderTexture _rt;
    private static GameObject _root;
    private static Camera _cam;
    private static int _n, _bornFrame;
    private static float _until;
    private static bool _on, _shooting, _published, _pinned;

    internal static string Stat() => $"on={(_on ? 1 : 0)} n={_n} shooting={(_shooting ? 1 : 0)} shown={(_published ? 1 : 0)}";

    // ids = 写す人 (先頭が真ん中の大きな遺影)。pin = 戦いの外でも持ち続ける (確かめ用)
    internal static void Show(List<byte> ids, bool pin = false)
    {
        Clear();
        if (ids == null || ids.Count == 0) return;
        try
        {
            _on = true;
            _pinned = pin;
            if (!Build(ids)) Clear();
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"mourn photos: {e}");
            Clear();
        }
    }

    internal static void Clear()
    {
        if (!_on) return;
        _on = _pinned = false;
        Shader.SetGlobalFloat(NumId, 0f);
        _published = false;
        StopShoot();
        _n = 0;
        if (!_rt) { _rt = null; return; }
        _rt.Release();
        Object.Destroy(_rt);
        _rt = null;
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (!_on) return;
        if (!_pinned && !Battle.Active && !Arena.Active) { Clear(); return; }
        if (!_shooting) return;
        // 写すカメラが 1 コマ描いてから見せる (描く前の絵の中身は決まっていない)
        if (!_published && Time.frameCount > _bornFrame + 1)
        {
            _published = true;
            Shader.SetGlobalTexture(TexId, _rt);
            Shader.SetGlobalFloat(NumId, _n);
        }
        if (_published && Time.unscaledTime >= _until) StopShoot();
    }

    private static void StopShoot()
    {
        _shooting = false;
        if (_cam) { _cam.enabled = false; _cam.targetTexture = null; }
        _cam = null;
        if (_root) Object.Destroy(_root);
        _root = null;
    }

    private static bool Build(List<byte> ids)
    {
        var proto = Menu.ReplayStage.Proto();
        if (!proto) return false;
        _root = new GameObject("MrpMournStudio") { hideFlags = HideFlags.DontUnloadUnusedAsset };
        _root.transform.position = Studio;
        float pitch = FrameH * CellW / CellH;
        for (int i = 0; i < ids.Count && _n < Max; i++)
        {
            var p = Roles.PortKit.ById(ids[i]);
            if (!p || p.Data == null) continue;
            if (Pose(proto, p.Data.DefaultOutfit, _n * pitch)) _n++;
        }
        if (_n == 0) return false;

        // 小さい遺影は遠くで数十画素にしかならないので、縮めた絵 (ミップ) も一緒に持つ
        var d = new RenderTextureDescriptor(CellW * _n, CellH, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.None);
        // 設定の口を通さずに値へ書く (スマホ版の本編は RenderTexture の同じ名前の口を持っていない)
        d._flags |= RenderTextureCreationFlags.MipMap | RenderTextureCreationFlags.AutoGenerateMips;
        _rt = new RenderTexture(d) { name = "MrpMourn", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
        if (!_rt.Create()) return false;

        var go = new GameObject("MrpMournCam");
        go.transform.SetParent(_root.transform, false);
        go.transform.localPosition = new Vector3((_n - 1) * 0.5f * pitch + FrameRight, FrameMid, -20f);
        _cam = go.AddComponent<Camera>();
        _cam.orthographic = true;
        _cam.orthographicSize = FrameH * 0.5f;
        _cam.nearClipPlane = 0.1f;
        _cam.farClipPlane = 40f;
        _cam.cullingMask = 1 << Layer;
        _cam.clearFlags = CameraClearFlags.SolidColor;
        _cam.backgroundColor = FxMath.Rgba(0f, 0f, 0f, 0f);
        _cam.allowHDR = false;
        _cam.allowMSAA = false;
        _cam.depth = -50f;
        _cam.targetTexture = _rt;
        _bornFrame = Time.frameCount;
        _until = Time.unscaledTime + ShootSec;
        _shooting = true;
        return true;
    }

    // 1 人を立たせる: 体の高さを 1・足元を y = 0・体の真ん中を x に揃える
    private static bool Pose(PoolablePlayer proto, NetworkedPlayerInfo.PlayerOutfit worn, float x)
    {
        if (worn == null) return false;
        var pp = Object.Instantiate(proto, _root.transform);
        pp.transform.localPosition = new Vector3(x, 0f, 0f);
        var o = new NetworkedPlayerInfo.PlayerOutfit
        {
            PlayerName = "",
            ColorId = worn.ColorId,
            HatId = worn.HatId,
            VisorId = worn.VisorId,
            SkinId = worn.SkinId,
            PetId = "",
            NamePlateId = "",
        };
        // 複製したばかりの立ち絵は体の絵の初期化 (本編は最初の Start で行う) が済んでおらず、スキンを着せる所で落ちる
        if (pp.cosmetics) pp.cosmetics.EnsureInitialized(PlayerBodyTypes.Normal);
        pp.UpdateFromPlayerOutfit(o, PlayerMaterial.MaskType.None, false, false);
        pp.ToggleName(false);
        pp.TogglePet(false);
        foreach (var part in pp.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = Layer;
        var body = pp.cosmetics && pp.cosmetics.currentBodySprite != null ? pp.cosmetics.currentBodySprite.BodySprite : null;
        float h = body && body.sprite ? body.bounds.size.y : 0f;
        if (h <= 0.01f) { Object.Destroy(pp.gameObject); return false; }
        var s = pp.transform.localScale;
        pp.transform.localScale = new Vector3(s.x / h, s.y / h, s.z);
        var b = body.bounds;
        var at = pp.transform.position;
        float px = Studio.x + x, py = Studio.y;
        pp.transform.position = new Vector3(at.x + px - b.center.x, at.y + py - b.min.y, Studio.z);
        return true;
    }
}
