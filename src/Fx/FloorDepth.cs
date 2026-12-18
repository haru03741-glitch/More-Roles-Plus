using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 床の上に置いた厚みのある絵 (床を這う根・ポータルの台座) を、人と画素ごとに前後させる材質 (MRP/FloorDepth) を配る。
// 絵の奥行きは画素ごとの「床の上の位置」から人と同じ決め方で出すので、絵の奥に立つ人の足は絵に隠れ、手前の人は絵の上に出る。
// 材質はバンドルが読めるまで null (その間は Sprites/Default のまま描く)。
internal static class FloorDepth
{
    private static readonly Dictionary<string, Material> Sheets = new();

    internal static bool Ready => MrpBundle.FloorDepthMaterial;

    // Resources/Icons/<sheet>_h.png (高さの絵・灰色 = 床からの高さ / 0.5 単位) を持つ絵の材質。絵ごとに 1 つを全部の絵で共有する
    internal static Material ForSheet(string sheet)
    {
        if (Sheets.TryGetValue(sheet, out var m) && m) return m;
        var src = MrpBundle.FloorDepthMaterial;
        if (!src) return null;
        var tex = LoadLinear("MoreRolesPlus.Resources.Icons." + sheet + "_h.png", sheet + "_h");
        if (!tex) return null;
        m = Make(src, "MrpFloorDepth_" + sheet, tex, 0.5f, 0f, 0.5f);
        Sheets[sheet] = m;
        return m;
    }

    // 奥行きの絵を渡して作る材質 (絵 1 つごとに水位などを変える物)。scale / bias は奥行きの絵の R の読み方、hScale は G の読み方
    internal static Material Make(Material src, string name, Texture2D depth, float scale, float bias, float hScale)
    {
        var m = new Material(src) { name = name };
        m.SetTexture("_DepthTex", depth);
        m.SetFloat("_DScale", scale);
        m.SetFloat("_DBias", bias);
        m.SetFloat("_HScale", hScale);
        m.hideFlags |= HideFlags.HideAndDontSave;
        return m;
    }

    // 色の変換をしないテクスチャ (値をそのまま読む)
    internal static Texture2D Linear(int w, int h, string name)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        tex.hideFlags |= HideFlags.HideAndDontSave;
        return tex;
    }

    private static Texture2D LoadLinear(string res, string name)
    {
        using Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        if (s == null) { Plugin.Logger.LogError($"floor depth missing: {res}"); return null; }
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        byte[] bytes = ms.ToArray();
        // (long) 必須: net10 (Android) では int が nint のポインタ受けコンストラクタに解決される
        var data = new Il2CppStructArray<byte>((long)bytes.Length);
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, Il2Array.Data(data), bytes.Length);
        var tex = Linear(2, 2, name);
        if (!tex.LoadImage(data, true))
        {
            Object.Destroy(tex);
            Plugin.Logger.LogError($"floor depth decode failed: {res}");
            return null;
        }
        return tex;
    }
}
