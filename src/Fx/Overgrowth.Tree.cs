using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// 呑まれきった体のまわりを太い根がねじり上がり、1 本の木になって枝を広げる (MRP/OvergrowTree)。
// 板は 2 枚: 幹の芯より奥の半分を体の後ろに、手前の半分を体の手前に置く。使い手は進み (0〜1) を渡すだけで、0 に戻せば消える
internal static partial class Overgrowth
{
    private const float TreeW = 4.25f, TreeH = 5.1875f, TreePivotX = 0.38803f, TreePivotY = 0.40768f;
    private const float TreeScale = 1.4f;       // 体に対する木の大きさ (体を根元に呑み込み、見上げる高さになる)
    private const float TreeDx = -0.46f * (TreeScale - 1f), TreeDy = 0.75f * (TreeScale - 1f); // 大きくした分、幹の芯を体の真ん中に、裾を体の足元に留める
    private static Sprite _treeCell;
    private static readonly int SideId = Shader.PropertyToID("_Side"), RiseId = Shader.PropertyToID("_Rise");

    private sealed class Tree
    {
        public readonly GameObject[] Go = new GameObject[2];
        public readonly SpriteRenderer[] Sr = new SpriteRenderer[2];
        public readonly Material[] Mat = new Material[2];
        public float Sent = -1f;
        public bool On, Left;                       // 板に書いた見え方と向き
    }

    // 木の進み。体が根に呑まれていない・絵がまだ読めていない時は何もしない
    internal static void Rise(byte id, float t)
    {
        var v = Find(id);
        if (v == null || v.WitherLen > 0f) return;
        t = FxMath.Clamp01(t);
        if (t <= 0f) { Fell(v); return; }
        if (v.Tree == null && !Plant(v)) return;
        if (FxMath.Abs(t - v.Tree.Sent) < 0.0008f) return;
        v.Tree.Sent = t;
        for (int i = 0; i < 2; i++) if (v.Tree.Mat[i]) v.Tree.Mat[i].SetFloat(RiseId, t * 1.04f);
    }

    private static bool Plant(Vine v)
    {
        var proto = MrpBundle.OvergrowMaterials[2];
        if (!proto || !v.Body) return false;
        if (!_treeCell)
        {
            var tex = Texture2D.whiteTexture;
            _treeCell = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), FxMath.V2(TreePivotX, TreePivotY), tex.width, 0, SpriteMeshType.FullRect);
            _treeCell.hideFlags = HideFlags.HideAndDontSave;
        }
        var tree = new Tree { Left = v.Left };
        for (int i = 0; i < 2; i++)
        {
            var go = new GameObject("MrpOvergrowthTree") { layer = v.Body.gameObject.layer };
            var t = go.transform;
            t.SetParent(v.Body.transform, false);
            t.localPosition = At(v.Left, i);
            t.localScale = FxMath.V3(TreeW * TreeScale, TreeH * TreeScale, 1f);
            var mat = new Material(proto) { hideFlags = HideFlags.HideAndDontSave };
            mat.SetFloat(SideId, i);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = _treeCell;
            sr.sortingOrder = v.Body.sortingOrder;
            sr.maskInteraction = v.Body.maskInteraction;
            sr.sharedMaterial = mat;
            sr.flipX = v.Left;
            sr.enabled = false;
            tree.Go[i] = go;
            tree.Sr[i] = sr;
            tree.Mat[i] = mat;
        }
        v.Tree = tree;
        return true;
    }

    private static Vector3 At(bool left, int side) => FxMath.V3(left ? -TreeDx : TreeDx, TreeDy, side == 0 ? -FrontZ : FrontZ - 0.0002f);

    private static void Fell(Vine v)
    {
        if (v.Tree == null) return;
        for (int i = 0; i < 2; i++)
        {
            if (v.Tree.Go[i]) Object.Destroy(v.Tree.Go[i]);
            if (v.Tree.Mat[i]) Object.Destroy(v.Tree.Mat[i]);
        }
        v.Tree = null;
    }

    // 体の向きと見え方に合わせる (変わった時だけ)
    private static void TickTree(Vine v, bool on)
    {
        var tree = v.Tree;
        if (tree.On == on && tree.Left == v.Left) return;
        tree.On = on;
        tree.Left = v.Left;
        for (int i = 0; i < 2; i++)
        {
            if (!tree.Sr[i]) continue;
            tree.Sr[i].enabled = on;
            tree.Sr[i].flipX = v.Left;
            tree.Go[i].transform.localPosition = At(v.Left, i);
        }
    }
}
