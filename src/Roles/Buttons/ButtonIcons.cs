using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 能力ボタンの絵 (Resources/Icons/*.png を DLL に埋め込んだ物)。
// 1 回読んだら起動中は持ち続ける (ボタンを作り直すたびに読まない)
internal static class ButtonIcons
{
    private const float PixelsPerUnit = 172f; // 220 px の絵が 1.28 単位 (本編の能力ボタンの絵の枠と同じ大きさ)
    private const int FinePx = 330;           // 1.5 倍の細かさで入れた能力ボタンの絵の幅 (画面での大きさは 220 px の絵と同じにする)
    private static readonly Dictionary<string, Sprite> Cache = new();

    public static Sprite Get(string name) => Load(name, PixelsPerUnit, new Vector2(0.5f, 0.5f));

    // 一覧やカードに小さく出す時の同じ絵 (縮小用の段を持つ。持たない絵を 1/5 以下に縮めると縁がギザギザになる)
    public static Sprite Small(string name)
    {
        string key = name + "|small";
        if (Cache.TryGetValue(key, out var cached) && cached) return cached;
        var sp = Decode("Icons", name, PixelsPerUnit, new Vector2(0.5f, 0.5f), mips: true);
        if (sp) Cache[key] = sp;
        return sp;
    }

    // その絵が入っているか (無くても誤りを書かない・差し替え前の仮の絵を選ぶ時に)
    public static bool Has(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceInfo($"MoreRolesPlus.Resources.Icons.{name}.png") != null;

    // 横に n 枚並んだ絵 (アニメーションのコマ) を切り分ける。無ければ null
    public static Sprite[] Frames(string name, int n, float pixelsPerUnit, int rows = 1)
    {
        if (!Has(name)) return null;
        var sheet = Load(name, pixelsPerUnit, new Vector2(0.5f, 0.5f));
        if (!sheet) return null;
        var tex = sheet.texture;
        int cols = n / rows, w = tex.width / cols, h = tex.height / rows;
        var list = new Sprite[n];
        for (int i = 0; i < n; i++)
        {
            int cx = i % cols, cy = rows - 1 - i / cols;
            list[i] = Sprite.Create(tex, new Rect(cx * w, cy * h, w, h), new Vector2(0.5f, 0.5f), pixelsPerUnit, 0, SpriteMeshType.FullRect);
            list[i].hideFlags = HideFlags.HideAndDontSave;
        }
        return list;
    }

    // 同じ置き場の絵を、大きさ (1 単位あたりの px) と原点を指定して読む (演出の絵用。同じ絵を別の大きさ・原点でも持てる)
    public static Sprite Load(string name, float pixelsPerUnit, Vector2 pivot)
    {
        string key = pixelsPerUnit == PixelsPerUnit && pivot.x == 0.5f && pivot.y == 0.5f ? name : $"{name}|{pixelsPerUnit}|{pivot.x}|{pivot.y}";
        if (Cache.TryGetValue(key, out var cached) && cached) return cached;
        var sp = Decode("Icons", name, pixelsPerUnit, pivot);
        if (sp) Cache[key] = sp;
        return sp;
    }

    // 使う前に読んでおいた大きな絵 (次の Decode が受け取る)。使わずに終わったら DropWarm で捨てる
    private static readonly Dictionary<string, Sprite> Warmed = new();

    internal static string Res(string folder, string name, string ext) => $"MoreRolesPlus.Resources.{folder}.{name}.{ext}";
    internal static bool IsWarm(string res) => Warmed.ContainsKey(res);

    internal static void Warm(string folder, string name, float pixelsPerUnit, Vector2 pivot, string ext)
    {
        string res = Res(folder, name, ext);
        if (Warmed.ContainsKey(res)) return;
        var sp = Decode(folder, name, pixelsPerUnit, pivot, ext, true);
        if (sp) Warmed[res] = sp;
    }

    internal static void DropWarm()
    {
        foreach (var sp in Warmed.Values)
        {
            if (!sp) continue;
            Object.Destroy(sp.texture);
            Object.Destroy(sp);
        }
        Warmed.Clear();
        Fx.PackedArt.Drop();
    }

    internal static int WarmCount => Warmed.Count;

    // Resources/<folder>/<name>.<ext> (PNG か JPEG) を読む (持ち続けるかは呼ぶ側が決める)
    public static Sprite Decode(string folder, string name, float pixelsPerUnit, Vector2 pivot, string ext = "png", bool pack = false, bool mips = false)
    {
        string res = $"MoreRolesPlus.Resources.{folder}.{name}.{ext}";
        if (Warmed.Count > 0 && Warmed.Remove(res, out var warm))
        {
            if (warm && warm.pixelsPerUnit == pixelsPerUnit) return warm;
            if (warm) { Object.Destroy(warm.texture); Object.Destroy(warm); }
        }
        if (pack && !mips && Fx.PackedArt.Take(res) is { } packed)
        {
            packed.name = "MrpIcon_" + name;
            return Whole(packed, name, pixelsPerUnit, pivot);
        }
        if (Fx.Preload.Take(res) is { } ready) return FromPixels(ready, name, pixelsPerUnit, pivot);
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        if (s == null) { Plugin.Logger.LogError($"icon missing: {res}"); return null; }
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var sp = FromBytes(ms.ToArray(), name, pixelsPerUnit, pivot, pack, mips);
        if (!sp) Plugin.Logger.LogError($"icon decode failed: {name}");
        return sp;
    }

    // PNG か JPEG の中身から絵を作る (読めなければ null)
    // pack = GPU の圧縮形式で持つ (マップの床のような大きな絵。メモリが 1/4〜1/8。縦横が 4 の倍数の絵だけ)
    public static Sprite FromBytes(byte[] bytes, string name, float pixelsPerUnit, Vector2 pivot, bool pack = false, bool mips = false)
    {
        // (long) 必須: net10 (Android) では int が nint のポインタ受けコンストラクタに解決され、壊れた配列になる
        var data = new Il2CppStructArray<byte>((long)bytes.Length);
        // 1 バイトずつの添字は 1 回ごとに interop を通る (挿絵の大きな PNG で目立つ) ので中身へ直接写す
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, Il2Array.Data(data), bytes.Length);
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, mips) { name = "MrpIcon_" + name, wrapMode = TextureWrapMode.Clamp };
        // 読み込んだら CPU 側のピクセルは捨てる (描くだけなので要らない)
        if (!tex.LoadImage(data, !pack))
        {
            Object.Destroy(tex);
            return null;
        }
        if (pack)
        {
            tex.Compress(true);
            tex.Apply(false, true);
        }
        return Whole(tex, name, pixelsPerUnit, pivot);
    }

    // 裏で展開してある中身から (転送だけ)
    private static Sprite FromPixels(Fx.Preload.Item it, string name, float pixelsPerUnit, Vector2 pivot)
    {
        var tex = new Texture2D(it.W, it.H, TextureFormat.RGBA32, false) { name = "MrpIcon_" + name, wrapMode = TextureWrapMode.Clamp };
        tex.LoadRawTextureData(it.P, it.W * it.H * 4);
        tex.Apply(false, true);
        Fx.Preload.Free(it);
        return Whole(tex, name, pixelsPerUnit, pivot);
    }

    private static Sprite Whole(Texture2D tex, string name, float pixelsPerUnit, Vector2 pivot)
    {
        tex.hideFlags = HideFlags.HideAndDontSave;
        if (tex.width == FinePx && pixelsPerUnit == PixelsPerUnit) pixelsPerUnit *= FinePx / 220f;
        // 読み出し不可のテクスチャは Tight の形を作れないので FullRect
        var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), pivot, pixelsPerUnit, 0, SpriteMeshType.FullRect);
        sp.name = name;
        sp.hideFlags = HideFlags.HideAndDontSave;
        return sp;
    }
}
