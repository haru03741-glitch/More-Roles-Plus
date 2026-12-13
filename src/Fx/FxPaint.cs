using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// 描画物に付けた材質の持ち主をはっきりさせる。
// PlayerMaterial.SetColors は描画物の材質を複製してから塗るので、付けた元の材質は誰にも使われずに残り、
// 描画物を消しても複製は消えない。塗った後に Own を呼べば、以後に消すのは返り値の 1 つだけで済む
internal static class FxPaint
{
    // was = 塗る前に付けた、自分で作った材質 (複製に替わっていれば消す)。返り値 = 今の材質
    internal static Material Own(Renderer r, Material was)
    {
        var now = r ? r.sharedMaterial : null;
        if (!now) return was;
        if (was && was.Pointer != now.Pointer) Object.Destroy(was);
        return now;
    }
}
