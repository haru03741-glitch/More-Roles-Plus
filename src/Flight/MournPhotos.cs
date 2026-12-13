using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// 化物の遺影に写す人: 渡された人の立ち絵を 2 段で写真にし、FlightToon の材質 19 (遺影の写真) へ渡す。
// 1 段目 = 立ち絵を塗り分けのまま撮る (横に人・縦に 体 / 後ろの帽子 / 前の着せ替え の 3 段)。2 段目 = MRP/MournPrint が白黒の写真に現像する。
// 顔は空っぽの穴になるので、顔の飾り (バイザーの着せ替え) は写さない。
// 写真の番号 0 (真ん中の大きな遺影) が並びの先頭の人になる。渡していない間は、シェーダが誰でもない人を描く。
// 本編の Unity は Camera.Render が削られているので、遠くに置いた立ち絵を有効にしたカメラに写させる。
// 帽子などの絵は遅れて読み込まれるので、しばらく撮り続けてから立ち絵とカメラを捨てる (写真は残る)。
// 戦いが終わって 3D からも出たら、自分で写真を手放す
internal static class MournPhotos
{
    internal const int Max = 7;                    // 木になった人 + 生贄 6 人
    private const int CellW = 384, CellH = 320;    // 撮る絵の 1 人の升 (画素)。写真が使うのは真ん中だけで、横の余りは大きな帽子が隣の人に掛からないための余白
    private const int Rows = 3;                    // 撮る絵の段 (体・後ろの帽子・前の着せ替え)
    private const int PhotoW = 304, PhotoH = 384;  // 現像した写真 1 枚 (画素)
    private const float ShootSec = 6f;             // 撮り続ける秒 (帽子などの絵が読み込まれるまで)
    private const int Layer = 31;                  // 本編が使っていない層 (他のカメラに写らず、他の物も写さない)
    private const float FrameH = 1f;               // 升の縦に入る高さ (体の高さ = 1)
    private const float FrameMid = 0.8f;           // 升の真ん中の高さ (足元 = 0)。足は額の下へ切れ、上に帽子の分を空ける
    private const float FrameRight = 0.07f;        // 顔は体の右へ寄っているので、その分だけ右を見る
    private const float RowGap = 6f;               // 段ごとの写しを離す高さ
    private const float Dressing = -60f;           // 立ち絵そのものを置く高さ。写すのは部品ごとの写し
    private static readonly float[] PrintAt = { 0f, 1.5f, ShootSec }; // 現像する時刻。1 枚の手間が大きいので、毎コマは描かない
    private static readonly Vector3 Studio = new(-700f, 700f, 0f);

    private static readonly int TexId = Shader.PropertyToID("_MrpMournTex"), NumId = Shader.PropertyToID("_MrpMournN"), RawId = Shader.PropertyToID("_MrpMournRaw"),
        CellsId = Shader.PropertyToID("_MrpMournCells"), LumId = Shader.PropertyToID("_MrpMournLum"), SwayId = Shader.PropertyToID("_MrpMournSway"),
        BodyColorId = Shader.PropertyToID("_BodyColor"), BackColorId = Shader.PropertyToID("_BackColor"), VisorColorId = Shader.PropertyToID("_VisorColor");

    private struct Part { public SpriteRenderer Src, Copy; public float Up; }
    private static readonly List<Part> Parts = new();
    private static readonly Vector4[] Lum = new Vector4[8];
    private static RenderTexture _raw, _rt;
    private static GameObject _root;
    private static readonly Camera[] Cams = new Camera[Rows];
    private static Camera _printCam;
    private static Material _maskMat;
    private static Sprite _white;
    private static int _n, _bornFrame, _prints, _printFrame;
    private static float _born, _nextSync;
    private static bool _on, _shooting, _published, _pinned, _printing;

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
        Drop(ref _rt);
    }

    private static void Drop(ref RenderTexture rt)
    {
        if (rt) { rt.Release(); Object.Destroy(rt); }
        rt = null;
    }

    // 真ん中の写真の頭が振れる (化物が技を出した時)。k = 大きさ
    private static float _swayAt = -1f, _swayK;
    internal static void Sway(float k)
    {
        if (!_on) return;
        _swayAt = Time.time;
        _swayK = k;
    }

    private static void TickSway()
    {
        if (_swayAt < 0f) return;
        float t = Time.time - _swayAt;
        bool over = t is < 0f or > 2.2f;
        float a = over ? 0f : _swayK * MathF.Min(t / 0.05f, 1f) * MathF.Exp(-t / 0.55f);
        Shader.SetGlobalVector(SwayId, new Vector4(a, 0.35f * MathF.Sin(t * 19f), 0f, 0f));
        if (over) _swayAt = -1f;
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (!_on) return;
        if (!_pinned && !Battle.Active && !Arena.Active) { Clear(); return; }
        TickSway();
        if (!_shooting) return;
        // 撮っている途中で場面が替わると、撮影台ごと先に消えている
        if (!_printCam) { if (_published) StopShoot(); else Clear(); return; }
        if (_printing && Time.frameCount > _printFrame) { _printing = false; _printCam.enabled = false; }
        // 現像したカメラが 1 コマ描いてから見せる (描く前の絵の中身は決まっていない)
        if (!_published && _prints > 0 && Time.frameCount > _printFrame + 1)
        {
            _published = true;
            Shader.SetGlobalTexture(TexId, _rt);
            Shader.SetGlobalFloat(NumId, _n);
        }
        float t = Time.unscaledTime - _born;
        if (t >= _nextSync) { _nextSync = t + 0.1f; Sync(); }
        if (_prints >= PrintAt.Length) { if (Time.frameCount > _printFrame + 1) StopShoot(); return; }
        if (t < PrintAt[_prints] || Time.frameCount <= _bornFrame + 1) return;
        _prints++;
        _printFrame = Time.frameCount;
        _printing = true;
        _printCam.enabled = true;
    }

    private static void StopShoot()
    {
        _shooting = false;
        Parts.Clear();
        for (int i = 0; i < Rows; i++)
        {
            if (Cams[i]) { Cams[i].enabled = false; Cams[i].targetTexture = null; }
            Cams[i] = null;
        }
        if (_printCam) { _printCam.enabled = false; _printCam.targetTexture = null; }
        _printCam = null;
        if (_root) Object.Destroy(_root);
        _root = null;
        if (_maskMat) Object.Destroy(_maskMat);
        _maskMat = null;
        Drop(ref _raw);
    }

    private static bool Build(List<byte> ids)
    {
        var proto = Menu.ReplayStage.Proto();
        var print = Fx.MrpBundle.FlightMaterials[14];
        var skin = Fx.FxHands.PlayerMat();
        if (!proto || !print || !skin) return false;
        // 体は色でなく塗り分けのまま撮る (現像の時に、顔と線と体の地を見分けるため)
        _maskMat = new Material(skin) { name = "MrpMournMask", hideFlags = HideFlags.HideAndDontSave };
        _maskMat.SetColor(BodyColorId, FxMath.Rgba(1f, 0f, 0f, 1f));
        _maskMat.SetColor(BackColorId, FxMath.Rgba(0f, 0f, 1f, 1f));
        _maskMat.SetColor(VisorColorId, FxMath.Rgba(0f, 1f, 0f, 1f));
        _root = new GameObject("MrpMournStudio") { hideFlags = HideFlags.DontUnloadUnusedAsset };
        _root.transform.position = Studio;
        float pitch = FrameH * CellW / CellH;
        Parts.Clear();
        for (int i = 0; i < ids.Count && _n < Max; i++)
        {
            var p = Roles.PortKit.ById(ids[i]);
            if (!p || p.Data == null) continue;
            if (Pose(proto, p.Data.DefaultOutfit, _n * pitch)) _n++;
        }
        if (_n == 0) return false;

        _raw = MakeRt("MrpMournRaw", CellW * _n, CellH * Rows);
        // 小さい遺影は遠くで数十画素にしかならないので、縮めた絵 (ミップ) も一緒に持つ
        _rt = MakeRt("MrpMourn", PhotoW * _n, PhotoH);
        if (!_raw || !_rt) return false;

        // 段ごとに別のカメラで撮る (1 つのカメラで続けて撮ると、額の外の足元や高い帽子が隣の段に写り込む)
        for (int i = 0; i < Rows; i++)
        {
            Cams[i] = MakeCam("MrpMournCam", new Vector3((_n - 1) * 0.5f * pitch + FrameRight, FrameMid + i * RowGap, -20f), FrameH * 0.5f, _raw, -53f + i);
            Cams[i].rect = new Rect(0f, i / (float)Rows, 1f, 1f / Rows);
            Cams[i].enabled = true;
        }
        // 現像: 写真の並びと同じ形の板を 1 枚、別の所に置いて 2 つ目のカメラで撮る
        var at = new Vector3(0f, 60f, 0f);
        _printCam = MakeCam("MrpMournPrintCam", new Vector3(at.x, at.y, -20f), 0.5f, _rt, -49f);
        if (!_white)
        {
            var tex = Texture2D.whiteTexture;
            _white = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), tex.width, 0, SpriteMeshType.FullRect);
            _white.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        }
        var board = new GameObject("MrpMournPrint") { layer = Layer };
        board.transform.SetParent(_root.transform, false);
        board.transform.localPosition = at;
        board.transform.localScale = new Vector3((float)PhotoW * _n / PhotoH, 1f, 1f);
        var sr = board.AddComponent<SpriteRenderer>();
        sr.sprite = _white;
        sr.sharedMaterial = print;

        Shader.SetGlobalTexture(RawId, _raw);
        Shader.SetGlobalFloat(CellsId, _n);
        Shader.SetGlobalVectorArray(LumId, Lum);
        Shader.SetGlobalVector(SwayId, Vector4.zero);
        _swayAt = -1f;
        _prints = 0;
        _printing = false;
        _nextSync = 0f;
        _bornFrame = _printFrame = Time.frameCount;
        _born = Time.unscaledTime;
        _shooting = true;
        Sync();
        return true;
    }

    private static RenderTexture MakeRt(string name, int w, int h)
    {
        var d = new RenderTextureDescriptor(w, h, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.None);
        // 設定の口を通さずに値へ書く (スマホ版の本編は RenderTexture の同じ名前の口を持っていない)
        d._flags |= RenderTextureCreationFlags.MipMap | RenderTextureCreationFlags.AutoGenerateMips;
        var rt = new RenderTexture(d) { name = name, hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
        if (rt.Create()) return rt;
        Object.Destroy(rt);
        return null;
    }

    private static Camera MakeCam(string name, Vector3 at, float half, RenderTexture rt, float depth)
    {
        var go = new GameObject(name);
        go.transform.SetParent(_root.transform, false);
        go.transform.localPosition = at;
        var cam = go.AddComponent<Camera>();
        cam.enabled = false;
        cam.orthographic = true;
        cam.orthographicSize = half;
        cam.nearClipPlane = 0.1f;
        cam.farClipPlane = 40f;
        cam.cullingMask = 1 << Layer;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = FxMath.Rgba(0f, 0f, 0f, 0f);
        cam.allowHDR = false;
        cam.allowMSAA = false;
        cam.depth = depth;
        cam.targetTexture = rt;
        return cam;
    }

    // 立ち絵の部品 1 つを、撮る段に並べる写しにする
    private static void Copy(SpriteRenderer src, int row, int order)
    {
        if (!src) return;
        var go = new GameObject("MrpMournPart") { layer = Layer };
        go.transform.SetParent(_root.transform, false);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sortingOrder = order;
        if (row == 0) sr.sharedMaterial = _maskMat;
        Parts.Add(new Part { Src = src, Copy = sr, Up = row * RowGap - Dressing });
    }

    // 着せ替えの絵は遅れて入るので、写しを合わせ直す
    private static void Sync()
    {
        foreach (var p in Parts)
        {
            if (!p.Src || !p.Copy) continue;
            bool show = p.Src.enabled && p.Src.sprite;
            p.Copy.enabled = show;
            if (!show) continue;
            p.Copy.sprite = p.Src.sprite;
            p.Copy.flipX = p.Src.flipX;
            if (p.Copy.sharedMaterial != _maskMat) p.Copy.sharedMaterial = p.Src.sharedMaterial;
            var from = p.Src.transform;
            var at = from.position;
            p.Copy.transform.position = new Vector3(at.x, at.y + p.Up, Studio.z);
            p.Copy.transform.localScale = from.lossyScale;
        }
    }

    // 1 人を立たせる: 体の高さを 1・足元を y = 0・体の真ん中を x に揃える
    private static bool Pose(PoolablePlayer proto, NetworkedPlayerInfo.PlayerOutfit worn, float x)
    {
        if (worn == null) return false;
        var pp = Object.Instantiate(proto, _root.transform);
        pp.transform.localPosition = new Vector3(x, Dressing, 0f);
        var o = new NetworkedPlayerInfo.PlayerOutfit
        {
            PlayerName = "",
            ColorId = worn.ColorId,
            HatId = worn.HatId,
            VisorId = "",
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
        float px = Studio.x + x, py = Studio.y + Dressing;
        pp.transform.position = new Vector3(at.x + px - b.center.x, at.y + py - b.min.y, Studio.z);
        var cos = pp.cosmetics;
        Copy(body, 0, 0);
        if (cos.hat) Copy(cos.hat.BackLayer, 1, 0);
        if (cos.skin) Copy(cos.skin.layer, 2, 0);
        if (cos.hat) Copy(cos.hat.FrontLayer, 2, 1);
        Lum[_n] = new Vector4(LumOf(Palette.PlayerColors, worn.ColorId), LumOf(Palette.ShadowColors, worn.ColorId), 0f, 0f);
        return true;
    }

    private static float LumOf(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Color32> colors, int id)
    {
        if (colors == null || id < 0 || id >= colors.Length) return 0.4f;
        var c = colors[id];
        return (c.r * 0.3f + c.g * 0.59f + c.b * 0.11f) / 255f;
    }
}
