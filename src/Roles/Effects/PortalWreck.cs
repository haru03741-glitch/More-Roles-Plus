using MoreRolesPlus.Fx;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// ポータルの装置が壊れる: 台座が 4 つに割れ、足 3 つが根元から外れ、レンズが 2 つに割れて飛ぶ (刀なら真っ二つ)。
// 絵は立体の装置を割って描いた物で、片ごとに「元の姿 → 転がる → 床に落ち着く」の連番。
// 飛ぶ・跳ねる・水に沈む・壁で止まる・残る時間は BodyWreck がやる
internal static class PortalWreck
{
    private const float Ppu = 150f;
    private const int Frames = 12, CutFrames = 6;
    private const int Big = 4;                  // 台座の片の数 (大きい枠の絵)。残りの足とレンズは小さい枠の絵
    private const string BigArt = "portal_wreck", SmallArt = "portal_wreck_small", CutArt = "portal_wreck_cut";
    private const float BodyLift = 0.3636f;     // 人の奥行きは体の y/1000 で、体は足元よりこれだけ上
    private const float Gravity = 9f;           // BodyWreck と同じ (落ちるまでにコマを使い切る)

    // 片の元の場所 (台座の真ん中の床の点から・画面の長さ)・元の高さ・床に落ち着いた時の絵の原点の高さ・飛ぶ速さの倍率・上への速さ
    private readonly struct Piece
    {
        public readonly float X, Y, H, Lift, Out, Up, Shadow;
        public Piece(float x, float y, float h, float lift, float outward, float up, float shadow)
        {
            X = x; Y = y; H = h; Lift = lift; Out = outward; Up = up; Shadow = shadow;
        }
    }

    private static readonly Piece[] Broken =
    {
        // 台座
        new(0.259f, 0.180f, 0.090f, 0.128f, 0.75f, 1.5f, 0.42f),
        new(-0.244f, 0.187f, 0.090f, 0.121f, 0.8f, 1.8f, 0.42f),
        new(-0.289f, -0.130f, 0.090f, 0.140f, 0.7f, 1.3f, 0.45f),
        new(0.239f, -0.119f, 0.090f, 0.135f, 0.65f, 1.2f, 0.45f),
        // 足
        new(-0.703f, 0.034f, 0.102f, 0.113f, 1.35f, 2.0f, 0.24f),
        new(0.707f, 0.034f, 0.102f, 0.102f, 1.5f, 2.3f, 0.24f),
        new(0f, -0.408f, 0.102f, 0.141f, 1.2f, 1.7f, 0.24f),
        // レンズ
        new(0.022f, 0.141f, 0.103f, 0.013f, 0.9f, 2.9f, 0.16f),
        new(-0.018f, 0.093f, 0.103f, 0.013f, 1.1f, 2.5f, 0.16f),
    };

    private static readonly Piece[] Halves =
    {
        new(-0.190f, 0.107f, 0.102f, 0.147f, 0.55f, 1.0f, 0.75f),
        new(0.190f, -0.202f, 0.102f, 0.172f, 0.55f, 0.8f, 0.75f),
    };

    private static Sprite[] _big, _small, _halves;

    // 装置が使えるようになった時に読んでおく (壊れた瞬間に読むと引っかかる)
    internal static void Prewarm()
    {
        _big ??= ButtonIcons.Frames(BigArt, Big * Frames, Ppu, Big);
        _small ??= ButtonIcons.Frames(SmallArt, (Broken.Length - Big) * Frames, Ppu, Broken.Length - Big);
        _halves ??= ButtonIcons.Frames(CutArt, Halves.Length * CutFrames, Ppu, Halves.Length);
    }

    // 絵の展開だけを裏で頼む (役職が付いた時)
    internal static void Preload()
    {
        var mid = FxMath.V2(0.5f, 0.5f);
        Fx.Preload.Icon(BigArt, Ppu, mid);
        Fx.Preload.Icon(SmallArt, Ppu, mid);
        Fx.Preload.Icon(CutArt, Ppu, mid);
    }

    // (x, y) = 台座の真ん中の床の点・(ax, ay) = 破片が飛ぶ向き (0 = 真ん中から外へ弾けるだけ)
    internal static bool Spawn(float x, float y, float ax, float ay, WreckFate fate)
    {
        Prewarm();
        bool cut = fate == WreckFate.Cut;
        var pieces = cut ? Halves : Broken;
        if (cut ? _halves == null : _big == null || _small == null) return false;
        int last = (cut ? CutFrames : Frames) - 1;
        float al = FxMath.Sqrt(ax * ax + ay * ay);
        if (al > 1e-3f) { ax /= al; ay /= al; }
        var parts = new WreckPart[pieces.Length];
        for (int i = 0; i < pieces.Length; i++)
        {
            var p = pieces[i];
            float len = FxMath.Max(FxMath.Sqrt(p.X * p.X + p.Y * p.Y), 0.05f);
            float speed = p.Out * FxMath.Range(0.8f, 1.2f), push = cut ? 0.25f : 0.7f * p.Out;
            float up = p.Up * FxMath.Range(0.85f, 1.15f), h = FxMath.Max(p.H - p.Lift, 0.01f);
            // 落ちるまでの秒。この間に転がるコマを使い切る
            float air = (up + FxMath.Sqrt(up * up + 2f * Gravity * h)) / Gravity;
            var art = cut ? _halves : i < Big ? _big : _small;
            int row = (cut || i < Big ? i : i - Big) * (last + 1);
            parts[i] = new WreckPart
            {
                Look = (int yaw, bool landed, float age, out bool flip) =>
                {
                    flip = false;
                    int f = landed ? last : (int)(age / air * last);
                    return art[row + (f < 0 ? 0 : f > last ? last : f)];
                },
                Lift = p.Lift,
                X = x + p.X, Y = y + p.Y,
                H = h, Vh = up,
                Vx = p.X / len * speed + ax * push,
                Vy = (p.Y / len * speed + ay * push) * 0.6f, // 奥行きは画面で縮む
                Shadow = p.Shadow,
                Depth = BodyLift,
                Splash = i == 0 ? 1f : cut || i < Big ? 0.4f : 0f, // 水の上では、しぶきと音を片の数だけ重ねない
                Charred = fate == WreckFate.Burn,
                Sparks = cut || i < Big,
                Smoke = cut ? i == 0 : i == 0 || i == 2,
            };
        }
        return BodyWreck.Add(fate, null, "ubiq_drone_splash", parts) != null;
    }
}
