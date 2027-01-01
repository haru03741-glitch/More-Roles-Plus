using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の、階と階のつなぎ目 (階段・客室層への口・はしご)。
// 上の階・下の階・客室層は離して置いてあり、座標はつながっていない。別の階を指す矢印は、一番近道になるつなぎ目を指す
internal static class SkyWays
{
    internal struct Way { public Vector2 In, Out; public int From, To, Rung; } // Rung = はしごの番号 (-1 = 歩いて越える)

    internal const int Upper = 0, Lower = 1, Guest = 2;
    private const float Step = 0.3f;     // 線から手前と先へ、これだけ離れた所を点にする
    private const float ClimbCost = 3f;  // はしご 1 回にかかる時間を、歩く長さに直した物
    private static readonly List<Way> Ways = new();
    private static float _split, _guest;

    internal static IReadOnlyList<Way> All => Ways;

    internal static int DeckOf(float y) => y > _split ? Upper : y > _guest ? Lower : Guest;

    // 間取りを読み終えた後。lower = 下の階の原点の y (客室層はその下にある)
    internal static void Begin(float split, float lower) { Ways.Clear(); _split = split; _guest = lower - 1f; }

    internal static void Clear() => Ways.Clear();

    // 階段: 上の階の側と下の階の側の、線をはさんだ 2 点
    internal static void Add(Vector2 a, Vector2 b, int rung = -1)
    {
        int da = DeckOf(a.y), db = DeckOf(b.y);
        Ways.Add(new Way { In = a, Out = b, From = da, To = db, Rung = rung });
        Ways.Add(new Way { In = b, Out = a, From = db, To = da, Rung = rung });
    }

    internal static void AddLine(float x, float near, float far) => Add(FxMath.V2(x, near - Step), FxMath.V2(x, far + Step));

    internal static bool Usable(in Way w) =>
        (w.Rung < 0 || !SkyLadders.IsShut(w.Rung)) && !SkyGates.IsClosed(w.In.x, w.In.y) && !SkyGates.IsClosed(w.Out.x, w.Out.y);

    // from から to へ行く時に、最初に通るつなぎ目 (同じ階か、道が無ければ false)
    internal static bool Next(Vector2 from, Vector2 to, out Way way)
    {
        way = default;
        int a = DeckOf(from.y), b = DeckOf(to.y);
        if (a == b) return false;
        float best = float.MaxValue;
        for (int i = 0; i < Ways.Count; i++)
        {
            var w = Ways[i];
            if (w.From != a || !Usable(w)) continue;
            float near = Far(from, w.In) + (w.Rung < 0 ? 0f : ClimbCost);
            if (near >= best) continue;
            float rest = w.To == b ? Far(w.Out, to) : Second(w, to, b);
            if (near + rest >= best) continue;
            best = near + rest;
            way = w;
        }
        return best < float.MaxValue;
    }

    private static float Second(in Way first, Vector2 to, int deck)
    {
        float best = float.MaxValue;
        for (int i = 0; i < Ways.Count; i++)
        {
            var w = Ways[i];
            if (w.From != first.To || w.To != deck || !Usable(w)) continue;
            best = FxMath.Min(best, Far(first.Out, w.In) + Far(w.Out, to));
        }
        return best;
    }

    private static float Far(Vector2 a, Vector2 b)
    {
        float dx = a.x - b.x, dy = a.y - b.y;
        return FxMath.Sqrt(dx * dx + dy * dy);
    }

    // 矢印の指す所
    internal static Vector3 PointTo(Vector3 target)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || Ways.Count == 0) return target;
        return Next(lp.GetTruePosition(), target, out var w) ? FxMath.V3(w.In.x, w.In.y, target.z) : target;
    }
}
