using UnityEngine;

namespace MoreRolesPlus;

// 絵を RenderTexture の全面へそのまま写す (読めない作りの本編の絵を、読み戻せる形にする時に使う)。
// 2026.12.1 のスマホ版の libunity には Graphics.Blit の ICall が無いので、Android は本編の複写のシェーダで全面の四角を描く
internal static class TexCopy
{
#if ANDROID
    private static Material _mat;
    private static bool _looked;
#endif

    // 写せなかった時は false (dst の中身は決まらない)
    public static bool Blit(Texture src, RenderTexture dst)
    {
#if ANDROID
        if (!_looked)
        {
            _looked = true;
            var sh = Shader.Find("Hidden/BlitCopy");
            if (sh) _mat = new Material(sh) { name = "MrpTexCopy", hideFlags = HideFlags.HideAndDontSave };
            else Plugin.Logger.LogWarning("TexCopy: no Hidden/BlitCopy");
        }
        if (!_mat) return false;
        var prev = RenderTexture.active;
        RenderTexture.active = dst;
        _mat.mainTexture = src;
        _mat.SetPass(0);
        GL.PushMatrix();
        GL.LoadOrtho();
        GL.Begin(GL.QUADS);
        GL.TexCoord3(0f, 0f, 0f); GL.Vertex3(0f, 0f, 0f);
        GL.TexCoord3(0f, 1f, 0f); GL.Vertex3(0f, 1f, 0f);
        GL.TexCoord3(1f, 1f, 0f); GL.Vertex3(1f, 1f, 0f);
        GL.TexCoord3(1f, 0f, 0f); GL.Vertex3(1f, 0f, 0f);
        GL.End();
        GL.PopMatrix();
        RenderTexture.active = prev;
        return true;
#else
        Graphics.Blit(src, dst);
        return true;
#endif
    }
}
