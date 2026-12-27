using System;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 夕焼けの海がある船 (ファングル) で、浸水した水に海の色をなじませる。升ごとの「海への近さ」を絵にして水のシェーダへ渡す。
// 見た目だけで、水の計算には使わない
internal static class SeaGlow
{
    private const float Reach = 5.5f;          // 海からこの距離で照り返しが無くなる (単位)
    private static readonly Color Sunset = new(243f / 255f, 187f / 255f, 84f / 255f, 1f); // 本編の海の絵の色
    private static readonly int TexId = Shader.PropertyToID("_MrpSeaTex"), RectId = Shader.PropertyToID("_MrpSeaRect"), ColId = Shader.PropertyToID("_MrpSeaCol");
    private static Texture2D _tex;
    private static Vector4 _rect;
    internal static float Strength = 1f;

    // 水の升ができた時 (船ごとに 1 回)
    internal static void Build(byte[] sea, int w, int h, float ox, float oy, float cell, bool any)
    {
        if (_tex) UnityEngine.Object.Destroy(_tex);
        _tex = null;
        if (!any || sea == null) { Shader.SetGlobalVector(ColId, FxMath.V4(0f, 0f, 0f, 0f)); return; }
        // 升の間の道のり (縦横 5・斜め 7) を 2 回の走査で測る。海の外側も海として扱う
        var d = new int[w * h];
        const int Far = 1 << 20;
        for (int i = 0; i < d.Length; i++) d[i] = sea[i] != 0 ? 0 : Far;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int k = y * w + x, v = d[k];
            if (x > 0) v = Math.Min(v, d[k - 1] + 5);
            if (y > 0) { v = Math.Min(v, d[k - w] + 5); if (x > 0) v = Math.Min(v, d[k - w - 1] + 7); if (x < w - 1) v = Math.Min(v, d[k - w + 1] + 7); }
            d[k] = v;
        }
        for (int y = h - 1; y >= 0; y--)
        for (int x = w - 1; x >= 0; x--)
        {
            int k = y * w + x, v = d[k];
            if (x < w - 1) v = Math.Min(v, d[k + 1] + 5);
            if (y < h - 1) { v = Math.Min(v, d[k + w] + 5); if (x < w - 1) v = Math.Min(v, d[k + w + 1] + 7); if (x > 0) v = Math.Min(v, d[k + w - 1] + 7); }
            d[k] = v;
        }
        var px = new byte[w * h * 4];
        float per = 255f * cell / 5f / Reach;
        for (int k = 0; k < d.Length; k++) px[k * 4] = (byte)Math.Clamp(255f - (d[k] - 5) * per, 0f, 255f);
        _tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { name = "MrpSea", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontUnloadUnusedAsset };
        _tex.LoadRawTextureData(px);
        _tex.Apply(false, true);
        _rect = FxMath.V4(ox, oy, 1f / (w * cell), 1f / (h * cell));
        Bind();
    }

    // シェーダへ渡す (預けた船の地形を戻した後も)
    internal static void Bind()
    {
        if (!_tex) { Shader.SetGlobalVector(ColId, FxMath.V4(0f, 0f, 0f, 0f)); return; }
        Shader.SetGlobalTexture(TexId, _tex);
        Shader.SetGlobalVector(RectId, _rect);
        Shader.SetGlobalVector(ColId, FxMath.V4(Sunset.r, Sunset.g, Sunset.b, Strength));
    }
}
