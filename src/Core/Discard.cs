using UnityEngine;

namespace MoreRolesPlus.Core;

// 絵のある物を親から外す時の決まり: 外す前に必ず隠す。出したまま外すと、Unity は元の親の並びに「絵が動いたら知らせる」印を残す。
// 捨てた後にその印が読まれると、ゲームごと落ちる (UnityPlayer の SpriteRendererTransformChangedJob / MeshRenderer::DispatchUpdate)
internal static class Discard
{
    // 画面の部品をその場で並びから外して捨てる (Destroy は遅れて効くので、同じフレームに作り直す物と混ざらないように先に親から外す)
    internal static void Now(GameObject go)
    {
        if (!go) return;
        go.SetActive(false);
        go.transform.SetParent(null, false);
        Object.Destroy(go);
    }

    // 出ている物を、見えている所と大きさのまま別の親へ移す (移した先でいずれ捨てる物)
    internal static void Move(Transform t, Transform parent)
    {
        var go = t.gameObject;
        bool shown = go.activeSelf;
        if (shown) go.SetActive(false);
        t.SetParent(parent, true);
        if (shown) go.SetActive(true);
    }
}
