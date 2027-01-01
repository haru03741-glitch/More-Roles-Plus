using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 格納庫の階段の上に見えている、上の階の床の切れ端 (昇降口のまわりのコの字)。
// 替えたスケルドの同じ所を戦いの始まりに 1 回だけ写し、描いてある無地の床板に重ねる。床の柄・壁の線・床に置いた物が、
// 上がりきった時に見える床とそのままつながる。写せなかった時は無地の床板のまま
internal static partial class Hangar
{
    // 切れ端の範囲 (穴の北の縁の真ん中から)・昇降口の枠の下に隠れる内側の縁。縁の線を残すため、描いてある床板より少し内側
    private const float SlabHalf = 1.105f, SlabUp = 0.435f, SlabDown = 1.70f, SlabInner = 0.7f, SlabInnerTop = 0.04f;
    private const float SlabGap = 0.08f, SlabFront = 0.03f; // 床の端から下の階の当たりまで: 左右・奥の縁
    private const float UpperPpu = 160f;
    private const int UpperW = (int)(SlabHalf * 2f * UpperPpu), UpperH = (int)((SlabUp + SlabDown) * UpperPpu);
    private const int PropLayer = 12;
    private const float EdgeWide = 0.34f, EdgeLong = 0.95f, EdgeMin = 0.05f; // 食堂の側で、船の絵に被られる角: 上の端の幅・下へ細くなりきる長さ・細くなりきった幅

    // 昇降口を置く前に呼ぶ (置いた後だと、閉じた昇降口まで写る)
    private static void UpperTake()
    {
        UpperClear();
        var main = Camera.main;
        if (!main || !ShipSwap.Swapped) return;
        var go = new GameObject("MrpHangarUpperCam") { hideFlags = HideFlags.HideAndDontSave };
        // 部屋の絵はステンシルで描かれるので、ステンシル付きの深度 (24) が要る
        var rt = RenderTexture.GetTemporary(UpperW, UpperH, 24, RenderTextureFormat.ARGB32);
        var before = RenderTexture.active;
        try
        {
            var cam = go.AddComponent<Camera>();
            cam.CopyFrom(main);
            cam.enabled = false;
            cam.cullingMask = 1 << ShipLayer | 1 << PropLayer; // 人・視界の影・灯りは写さない
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.orthographicSize = UpperH / UpperPpu * 0.5f;
            cam.targetTexture = rt;
            cam.aspect = UpperW / (float)UpperH;
            foreach (var s in Stairs)
            {
                go.transform.position = FxMath.V3(s.HoleX, s.MapY + (SlabUp - SlabDown) * 0.5f, main.transform.position.z);
                cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(UpperW, UpperH, TextureFormat.RGBA32, false) { name = "MrpHangarUpper", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                tex.ReadPixels(new Rect(0f, 0f, UpperW, UpperH), 0, 0, false);
                RenderTexture.active = before;
                if (s == Stairs[1]) EdgeTake(s, tex);
                Punch(tex);
                s.UpperTex = tex;
                s.UpperArt = Sprite.Create(tex, new Rect(0f, 0f, UpperW, UpperH), FxMath.V2(0.5f, SlabDown / (SlabUp + SlabDown)), UpperPpu, 0, SpriteMeshType.FullRect);
                s.UpperArt.hideFlags = HideFlags.HideAndDontSave;
            }
            cam.targetTexture = null;
        }
        finally
        {
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(rt);
            Object.Destroy(go);
        }
    }

    // 食堂の側の角は船の絵とも重なる (船の絵にも無地の床板が、船の丸みに沿った弧の形で描かれている)。
    // 船より手前に置くと段の端にいる人にも被るので、弧の形だけを別の 1 枚に抜く
    private static void EdgeTake(Stair s, Texture2D whole)
    {
        int w = (int)(EdgeWide * UpperPpu), h = (int)(EdgeLong * UpperPpu), low = UpperH - h;
        bool right = F < 0f; // 反転した船から写した絵では、船の側は右
        var px = whole.GetPixels32();
        var cut = new Color32[w * h];
        for (int y = 0; y < h; y++)
        {
            float k = (y + 0.5f) / h, wide = (EdgeMin + (EdgeWide - EdgeMin) * k * FxMath.Sqrt(k)) * UpperPpu;
            for (int x = 0; x < w; x++)
            {
                var c = px[(low + y) * UpperW + (right ? UpperW - w + x : x)];
                c.a = (right ? w - x : x + 1) <= wide ? (byte)255 : (byte)0;
                cut[y * w + x] = c;
            }
        }
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { name = "MrpHangarUpperEdge", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
        tex.SetPixels32(cut);
        tex.Apply(false, true);
        float left = right ? UpperW - w : 0f;
        s.EdgeTex = tex;
        s.UpperEdge = Sprite.Create(tex, new Rect(0f, 0f, w, h), FxMath.V2((UpperW * 0.5f - left) / w, (SlabDown * UpperPpu - low) / h), UpperPpu, 0, SpriteMeshType.FullRect);
        s.UpperEdge.hideFlags = HideFlags.HideAndDontSave;
    }

    // 穴と、その南の胴の所を抜く (そこは段の絵が見える)
    private static void Punch(Texture2D tex)
    {
        var px = tex.GetPixels32();
        int x0 = (int)((SlabHalf - SlabInner) * UpperPpu), x1 = UpperW - x0, y1 = (int)((SlabDown + SlabInnerTop) * UpperPpu);
        for (int y = 0; y < UpperH; y++)
            for (int x = 0; x < UpperW; x++)
            {
                int i = y * UpperW + x;
                var c = px[i];
                c.a = y < y1 && x >= x0 && x < x1 ? (byte)0 : (byte)255;
                px[i] = c;
            }
        tex.SetPixels32(px);
        tex.Apply(false, true);
    }

    // 床の切れ端と昇降口の奥行き: 奥の壁ぎわの物より手前・段にいる人より奥 (その物の絵には無地の床板が一緒に描かれているので、奥に置くと重ねた床に被る)
    private static float UpperZ(Stair s) => (Cy + s.Top + BodyLift) / 1000f;

    // 部屋は最後に丸ごと裏返されるので、反転した船から写した絵は先に裏返しておく
    private static void UpperPut(Stair s, Transform root, Material mat)
    {
        if (!s.UpperArt) return;
        var sr = Put(root, "MrpHangarUpperFloor", s.UpperArt, s.X, s.Top, UpperZ(s), ShipLayer, mat);
        sr.flipX = F < 0f;
        Lit.Add(sr);
        if (!s.UpperEdge) return;
        var edge = Put(root, "MrpHangarUpperEdge", s.UpperEdge, s.X, s.Top, (Cy + SillY - 0.05f + BodyLift) / 1000f, ShipLayer, mat);
        edge.flipX = F < 0f;
        Lit.Add(edge);
    }

    private static void UpperClear()
    {
        foreach (var s in Stairs)
        {
            if (s.UpperArt) Object.Destroy(s.UpperArt);
            if (s.UpperEdge) Object.Destroy(s.UpperEdge);
            if (s.UpperTex) Object.Destroy(s.UpperTex);
            if (s.EdgeTex) Object.Destroy(s.EdgeTex);
            s.UpperArt = s.UpperEdge = null;
            s.UpperTex = s.EdgeTex = null;
        }
    }
}
