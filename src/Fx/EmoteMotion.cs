using UnityEngine;

namespace MoreRolesPlus.Fx;

// 全身で動くエモート (跳ねる・踊る・宙返り・座るなど) の原画の表と、その姿の書き方。
// 体は本編の連番 (歩く・はしご・ベント・入室) から姿を 1 枚ずつ選んで止め、服・帽子・バイザーも本編のその連番に合わせる (着せ替えを付けたまま踊る)。
// その上に、足元を軸にした沈み・伸び・傾きと、体の真ん中を軸にした回転を重ねる。手は体に付いて動く。
// 立ち絵と歩きの絵には足元の影が描き込まれていて跳ぶと一緒に浮くので、ここで使うのは影の無い姿だけにし、影は床に別に置く。
// 表は「この時刻にこの姿」の並びで、間は種類ごとの緩急で補う。体の絵は補わず、次の原画まで同じ絵のまま (本編の連番と同じ描き方)
internal static partial class EmoteArt
{
    // 体の絵 = 連番 × 100 + コマ。入室の連番は、着地の弾みで帽子が浮くコマと、入室の光が服に残るコマ (30 より前) を避けて選ぶ
    private const int SpawnBase = 100, VentBase = 200, ClimbBase = 300;
    private const int Stand = SpawnBase + 51, Squat = SpawnBase + 49, Dip = SpawnBase + 50, Sit = SpawnBase + 33, Low = SpawnBase + 39;
    private const int LeanBack = SpawnBase + 36, FarBack = SpawnBase + 38, Lie = SpawnBase + 41, Slide = SpawnBase + 46;
    private const int Crouch = VentBase, Leap = VentBase + 1, Tuck = VentBase + 3;
    private const int BackA = ClimbBase + 4, BackB = ClimbBase + 10, BackUp = ClimbBase + 1, BackUp2 = ClimbBase + 9;

    private static readonly int[] ClipLen = { 0, 54, 7, 13 }; // 連番ごとのコマの数 (本編は 24 コマ/秒の等間隔)

    // 絵の足元が立ち絵の足元からどれだけずれているか (絵の単位・右向き)。本編のコマごとに原点が違う分を打ち消す
    private static Vector2 FootOf(int f) => f switch
    {
        Stand => new(0.825f, -0.49f),
        Squat => new(0.845f, -0.49f),
        Dip => new(0.825f, -0.49f),
        Sit => new(-0.665f, 0.29f),
        Low => new(-0.625f, 0.34f),
        LeanBack => new(-0.76f, 0.43f),
        FarBack => new(-0.825f, 0.46f),
        Lie => new(-0.02f, 0.93f),
        Slide => new(0.50f, 0.52f),
        Crouch => new(0f, 0.03f),
        Leap => new(0f, 0.50f),
        Tuck => new(0f, 0.66f),
        BackUp => new(0f, -0.565f),
        BackA => new(0f, -0.565f),
        BackB => new(0f, -0.555f),
        BackUp2 => new(0f, -0.555f),
        _ => default,
    };

    // 絵の頭が立ち絵の頭からどれだけずれているか (絵の単位・右向き)。試合の人は本編が頭に帽子を合わせるが、見本の人の体には頭の印が無いので、これで合わせる
    private static Vector2 HeadOf(int f) => f switch
    {
        Stand or Dip => new(0.83f, -0.555f),
        Squat => new(0.87f, -0.58f),
        Sit => new(-0.80f, 0.17f),
        Low => new(-0.73f, -0.03f),
        LeanBack => new(-1.035f, 0.28f),
        FarBack => new(-1.155f, 0.285f),
        Lie => new(-0.56f, 0.77f),
        Slide => new(0.28f, 0.63f),
        Crouch => new(-0.145f, -0.16f),
        Leap => new(-0.125f, 0.265f),
        Tuck => new(-0.10f, 0.35f),
        BackA or BackB or BackUp or BackUp2 => new(0f, -0.12f),
        _ => default,
    };

    private enum Ease : byte { Soft, Out, In, Snap }

    // 手の形と置き場 (体の中心からの世界の長さ。X は体の外側が正・向きは手首を軸に外側へ正)
    private readonly struct Hp
    {
        public readonly sbyte Art;
        public readonly float X, Y, Rot;
        public Hp(int art, float x, float y, float rot) { Art = (sbyte)art; X = x; Y = y; Rot = rot; }
    }

    private readonly struct Key
    {
        public readonly float T, X, Y, Lean, Sx, Sy, Spin;
        public readonly int Frame;
        public readonly sbyte Turn;
        public readonly Ease E;       // この原画へ来る時の緩急
        public readonly Hp A, B;      // A = 前の手・B = 後ろの手

        public Key(float t, int frame, Hp a, Hp b, float x = 0f, float y = 0f, float lean = 0f, float sx = 1f, float sy = 1f, float spin = 0f, int turn = 1, Ease e = Ease.Soft)
        {
            T = t; Frame = frame; A = a; B = b; X = x; Y = y; Lean = lean; Sx = sx; Sy = sy; Spin = spin; Turn = (sbyte)turn; E = e;
        }
    }

    private readonly struct Cue
    {
        public readonly float T, Vol;
        public readonly string Clip;
        public Cue(float t, string clip, float vol) { T = t; Clip = clip; Vol = vol; }
    }

    private sealed class Move
    {
        public float Loop = -1f;      // 0 以上 = 終わったらこの時刻へ戻って、動くまで続ける
        public float Shadow = 0.5f;   // 床の影の幅 (世界の長さ)
        public Key[] Keys;
        public Cue[] Cues;
        public float End => Keys[^1].T;
    }

    // よく使う手。腰の横・胸の前・肩・頭の上・頭の上で開く・後ろへ振る
    private static Hp Hip => new(Fist, 0.36f, -0.20f, -30f);
    private static Hp Chest => new(Fist, 0.21f, -0.17f, 24f);
    private static Hp Shoulder => new(Fist, 0.37f, 0.0f, -14f);
    private static Hp High => new(Fist, 0.34f, 0.30f, -8f);
    private static Hp Wide => new(Open, 0.37f, 0.14f, -32f);
    private static Hp Raise => new(Open, 0.30f, 0.26f, -8f);
    private static Hp Swing => new(Fist, 0.33f, -0.20f, -60f);
    private static Hp Floor => new(Open, 0.34f, -0.24f, -76f);
    private static Hp Lap => new(Fist, 0.26f, -0.16f, -60f);
    private static Hp Flap => new(Open, 0.34f, -0.02f, -54f);
    private static Hp FlapLow => new(Open, 0.32f, -0.13f, -88f);

    private const string Push = "noise_emote_push", Land1 = "noise_emote_land_1", Land2 = "noise_emote_land_2";
    private const string Swish1 = "noise_emote_swish_1", Swish2 = "noise_emote_swish_2", Rustle = "noise_emote_rustle";

    private static Move _cheer, _jump, _bounce, _dance, _pump, _spin, _cossack, _glide, _flip, _sit, _break;

    // 確認用: 原画の表を作り直す
    internal static void Forget() => _cheer = _jump = _bounce = _dance = _pump = _spin = _cossack = _glide = _flip = _sit = _break = null;

    private static Move MoveOf(byte kind) => kind switch
    {
        Cheer => _cheer ??= MakeCheer(),
        Jump => _jump ??= MakeJump(),
        Bounce => _bounce ??= MakeBounce(),
        Dance => _dance ??= MakeDance(),
        FistPump => _pump ??= MakePump(),
        SpinDance => _spin ??= MakeSpin(),
        Cossack => _cossack ??= MakeCossack(),
        Glide => _glide ??= MakeGlide(),
        Backflip => _flip ??= MakeFlip(),
        SitDown => _sit ??= MakeSit(),
        BreakDance => _break ??= MakeBreak(),
        _ => null,
    };

    // 跳ねる: しゃがんで溜める → 伸び上がる → 頂点で膝を抱える → 着地で沈む。2 回目は高く、両手を頭の上へ
    private static Move MakeJump() => new()
    {
        Keys = new[]
        {
            new Key(0f, Stand, Hip, Hip),
            new Key(0.13f, Squat, Swing, Swing, sx: 1.10f, sy: 0.84f, e: Ease.Out),
            new Key(0.19f, Leap, Shoulder, Shoulder, y: 0.06f, sx: 0.92f, sy: 1.12f, e: Ease.In),
            new Key(0.36f, Tuck, Shoulder, Shoulder, y: 0.27f, e: Ease.Out),
            new Key(0.50f, Leap, Flap, Flap, y: 0.05f, sx: 0.95f, sy: 1.08f, e: Ease.In),
            new Key(0.55f, Squat, Swing, Swing, sx: 1.14f, sy: 0.78f, e: Ease.Snap),
            new Key(0.68f, Squat, Swing, Swing, sx: 1.16f, sy: 0.76f),
            new Key(0.75f, Leap, High, High, y: 0.09f, sx: 0.90f, sy: 1.15f, e: Ease.In),
            new Key(0.98f, Tuck, Raise, Raise, y: 0.44f, lean: 4f, e: Ease.Out),
            new Key(1.20f, Leap, Wide, Wide, y: 0.06f, sx: 0.94f, sy: 1.10f, e: Ease.In),
            new Key(1.25f, Squat, Floor, Floor, sx: 1.18f, sy: 0.74f, e: Ease.Snap),
            new Key(1.38f, Dip, Hip, Hip, sx: 0.98f, sy: 1.04f, e: Ease.Out),
            new Key(1.60f, Stand, Hip, Hip),
        },
        Cues = new[] { new Cue(0.15f, Push, 0.4f), new Cue(0.53f, Land1, 0.55f), new Cue(0.71f, Push, 0.4f), new Cue(1.23f, Land2, 0.65f) },
    };

    // 応援: 両手を頭の上で左右に振りながら、軽く 4 回弾む
    private static Move MakeCheer()
    {
        const int n = 4;
        const float beat = 0.38f;
        var keys = new Key[n * 3 + 2];
        var cues = new Cue[n];
        keys[0] = new Key(0f, Stand, Hip, Hip);
        for (int i = 0; i < n; i++)
        {
            float t = 0.1f + i * beat, side = i % 2 == 0 ? 1f : -1f;
            var fore = new Hp(Open, 0.34f + 0.06f * side, 0.30f, -14f - 20f * side);
            var rear = new Hp(Open, 0.34f - 0.06f * side, 0.30f, -14f + 20f * side);
            keys[i * 3 + 1] = new Key(t, Squat, Raise, Raise, sx: 1.08f, sy: 0.88f, e: Ease.In);
            keys[i * 3 + 2] = new Key(t + 0.08f, Leap, fore, rear, y: 0.05f, lean: -4f * side, sx: 0.95f, sy: 1.08f, e: Ease.Out);
            keys[i * 3 + 3] = new Key(t + 0.21f, Tuck, fore, rear, y: 0.15f, lean: -7f * side, e: Ease.Out);
            cues[i] = new Cue(t + 0.06f, i % 2 == 0 ? Swish1 : Swish2, 0.3f);
        }
        keys[^1] = new Key(0.1f + n * beat + 0.1f, Stand, Hip, Hip);
        return new Move { Keys = keys, Cues = cues };
    }

    // ぴょんぴょん: 低く速く 6 回。左右へ傾きを替え、開いた手をぱたぱたさせる
    private static Move MakeBounce()
    {
        const int n = 6;
        const float beat = 0.25f;
        var keys = new Key[n * 3 + 1];
        var cues = new Cue[n];
        for (int i = 0; i < n; i++)
        {
            float t = i * beat, side = i % 2 == 0 ? 1f : -1f;
            keys[i * 3] = new Key(t, Squat, FlapLow, FlapLow, x: -0.03f * side, sx: 1.10f, sy: 0.84f, e: Ease.In);
            keys[i * 3 + 1] = new Key(t + 0.06f, Leap, Flap, Flap, y: 0.05f, lean: 4f * side, sx: 0.94f, sy: 1.08f, e: Ease.Out);
            keys[i * 3 + 2] = new Key(t + 0.15f, Tuck, Flap, Flap, x: 0.03f * side, y: 0.16f, lean: 7f * side, e: Ease.Out);
            cues[i] = new Cue(t + beat - 0.02f, i % 2 == 0 ? Land1 : Land2, 0.38f);
        }
        keys[^1] = new Key(n * beat + 0.08f, Stand, Hip, Hip);
        return new Move { Keys = keys, Cues = cues };
    }

    // ダンス: 1 拍ごとに腰を左右へ送り、拍の頭で沈む。拳を交互に突き上げ、4 拍目で背中を見せて両手を上げる
    private static Move MakeDance() => new()
    {
        Loop = 0f,
        Keys = new[]
        {
            new Key(0f, Squat, Chest, Hip, x: 0.05f, lean: -5f, sx: 1.07f, sy: 0.90f, e: Ease.In),
            new Key(0.22f, Stand, High, Hip, x: 0.08f, lean: -9f, sx: 0.97f, sy: 1.05f, e: Ease.Out),
            new Key(0.46f, Squat, Hip, Chest, x: -0.05f, lean: 5f, sx: 1.07f, sy: 0.90f, e: Ease.In),
            new Key(0.68f, Stand, Hip, High, x: -0.08f, lean: 9f, sx: 0.97f, sy: 1.05f, e: Ease.Out),
            new Key(0.92f, Squat, Chest, Chest, x: 0.04f, lean: -4f, sx: 1.08f, sy: 0.88f, e: Ease.In),
            new Key(1.08f, Stand, Shoulder, Shoulder, x: 0.05f, lean: -7f, sx: 0.97f, sy: 1.04f, e: Ease.Out),
            new Key(1.22f, Squat, Chest, Chest, x: -0.02f, lean: 3f, sx: 1.06f, sy: 0.90f, e: Ease.In),
            new Key(1.32f, Stand, Shoulder, Shoulder, sx: 0.55f, sy: 1.04f, e: Ease.In),
            new Key(1.38f, BackA, Shoulder, Shoulder, lean: 5f, sx: 0.90f, sy: 1.02f, e: Ease.Snap),
            new Key(1.56f, BackB, Shoulder, Shoulder, lean: -5f, e: Ease.Snap),
            new Key(1.74f, Stand, Shoulder, Shoulder, sx: 0.55f, sy: 1.04f, e: Ease.Snap),
            new Key(1.84f, Squat, Chest, Hip, x: 0.05f, lean: -5f, sx: 1.07f, sy: 0.90f, e: Ease.Out),
        },
        Cues = new[] { new Cue(0.02f, Land1, 0.22f), new Cue(0.18f, Swish1, 0.22f), new Cue(0.48f, Land2, 0.22f), new Cue(0.64f, Swish2, 0.22f), new Cue(0.94f, Land1, 0.22f), new Cue(1.34f, Swish1, 0.28f) },
    };

    // ガッツポーズ: 前かがみで拳を引いて溜め、2 回引き下ろし、跳び上がって突き上げる
    private static Move MakePump() => new()
    {
        Keys = new[]
        {
            new Key(0f, Stand, Hip, Hip),
            new Key(0.14f, Dip, High, Hip, lean: 4f, sx: 0.97f, sy: 1.04f, e: Ease.Out),
            new Key(0.24f, Squat, Chest, Hip, lean: -9f, sx: 1.08f, sy: 0.88f, e: Ease.In),
            new Key(0.40f, Dip, High, Hip, lean: 3f, sx: 0.97f, sy: 1.04f, e: Ease.Out),
            new Key(0.50f, Squat, Chest, Hip, lean: -12f, sx: 1.12f, sy: 0.82f, e: Ease.In),
            new Key(0.66f, Squat, Lap, Swing, lean: -13f, sx: 1.14f, sy: 0.80f),
            new Key(0.73f, Leap, High, Swing, y: 0.08f, lean: 4f, sx: 0.90f, sy: 1.16f, e: Ease.In),
            new Key(0.94f, Tuck, new Hp(Fist, 0.26f, 0.40f, 0f), Hip, y: 0.34f, lean: 9f, e: Ease.Out),
            new Key(1.12f, Leap, High, Hip, y: 0.05f, lean: 3f, sx: 0.95f, sy: 1.08f, e: Ease.In),
            new Key(1.17f, Squat, High, Hip, sx: 1.14f, sy: 0.78f, e: Ease.Snap),
            new Key(1.30f, Stand, High, Hip, lean: 4f, e: Ease.Out),
            new Key(1.55f, Stand, High, Hip, lean: 4f),
            new Key(1.70f, Stand, Hip, Hip),
        },
        Cues = new[] { new Cue(0.20f, Swish1, 0.3f), new Cue(0.46f, Swish2, 0.35f), new Cue(0.70f, Push, 0.45f), new Cue(1.15f, Land2, 0.6f) },
    };

    // くるくる: 左右へ 2 歩、背中を通って 2 回転し、両手を上げて決める
    private static Move MakeSpin() => new()
    {
        Loop = 0f,
        Keys = new[]
        {
            new Key(0f, Squat, Hip, Chest, x: 0.06f, lean: -6f, sx: 1.06f, sy: 0.90f, e: Ease.In),
            new Key(0.20f, Stand, Wide, Chest, x: 0.09f, lean: -8f, sx: 0.98f, sy: 1.04f, e: Ease.Out),
            new Key(0.42f, Squat, Chest, Hip, x: -0.06f, lean: 6f, sx: 1.06f, sy: 0.90f, e: Ease.In),
            new Key(0.62f, Stand, Chest, Wide, x: -0.09f, lean: 8f, sx: 0.98f, sy: 1.04f, e: Ease.Out),
            new Key(0.84f, Squat, Chest, Chest, lean: -6f, sx: 1.12f, sy: 0.82f, e: Ease.Soft),
            new Key(0.92f, Stand, Chest, Chest, y: 0.04f, sx: 0.60f, sy: 1.10f, e: Ease.In),
            new Key(0.97f, BackUp2, Chest, Chest, y: 0.05f, sx: 0.90f, sy: 1.08f, e: Ease.Snap),
            new Key(1.04f, Stand, Chest, Chest, y: 0.06f, sx: 0.60f, sy: 1.10f, turn: -1, e: Ease.Snap),
            new Key(1.09f, Stand, Chest, Chest, y: 0.06f, sx: 0.92f, sy: 1.08f, turn: -1, e: Ease.Snap),
            new Key(1.16f, Stand, Chest, Chest, y: 0.05f, sx: 0.60f, sy: 1.10f, e: Ease.Snap),
            new Key(1.21f, BackUp, Chest, Chest, y: 0.04f, sx: 0.90f, sy: 1.08f, e: Ease.Snap),
            new Key(1.29f, Stand, Chest, Chest, y: 0.02f, sx: 0.60f, sy: 1.08f, turn: -1, e: Ease.Snap),
            new Key(1.35f, Squat, Wide, Wide, sx: 1.12f, sy: 0.84f, e: Ease.Snap),
            new Key(1.48f, Stand, Raise, Raise, lean: 5f, sx: 0.96f, sy: 1.07f, e: Ease.Out),
            new Key(1.72f, Stand, Raise, Raise, lean: 6f),
            new Key(1.84f, Squat, Hip, Chest, x: 0.06f, lean: -6f, sx: 1.06f, sy: 0.90f, e: Ease.In),
        },
        Cues = new[] { new Cue(0.02f, Land1, 0.22f), new Cue(0.44f, Land2, 0.22f), new Cue(0.90f, Swish1, 0.32f), new Cue(1.14f, Swish2, 0.32f), new Cue(1.34f, Land1, 0.34f) },
    };

    // コサック: 腕を組んで深くしゃがみ、跳ねるたびに足を前へ蹴り出す。2 回ごとに向きを返す
    private static Move MakeCossack()
    {
        const int kicks = 8;
        const float beat = 0.30f;
        var fold = new Hp(Fist, 0.13f, -0.24f, 62f);
        var foldB = new Hp(Fist, 0.13f, -0.19f, 62f);
        var keys = new Key[kicks * 3 + 1];
        var cues = new Cue[kicks];
        for (int i = 0; i < kicks; i++)
        {
            float t = i * beat;
            int turn = i / 2 % 2 == 0 ? 1 : -1;
            float lean = i % 2 == 0 ? 2f : 7f;
            keys[i * 3] = new Key(t, Squat, fold, foldB, sx: 1.12f, sy: 0.80f, turn: turn, e: Ease.In);
            keys[i * 3 + 1] = new Key(t + 0.07f, Low, fold, foldB, x: -0.02f, y: 0.07f, lean: lean, sy: 1.04f, turn: turn, e: Ease.Out);
            keys[i * 3 + 2] = new Key(t + 0.18f, i % 2 == 0 ? Low : LeanBack, fold, foldB, x: -0.03f, y: 0.09f, lean: lean + 2f, turn: turn, e: Ease.Out);
            cues[i] = new Cue(t + 0.02f, i % 2 == 0 ? Land1 : Land2, 0.26f);
        }
        keys[^1] = new Key(kicks * beat, Squat, fold, foldB, sx: 1.12f, sy: 0.80f, e: Ease.In);
        return new Move { Loop = 0f, Keys = keys, Cues = cues };
    }

    // ムーンウォーク: 前を向いたまま後ろへ滑り、くるりと返して元の所へ滑って戻る
    private static Move MakeGlide()
    {
        var hat = new Hp(Fist, 0.18f, 0.26f, 24f);
        const float reach = 0.42f;
        return new Move
        {
            Loop = 0f,
            Keys = new[]
            {
                new Key(0f, Stand, hat, Hip, x: reach, lean: -4f, sy: 1.02f, e: Ease.Soft),
                new Key(0.22f, Dip, hat, Hip, x: reach * 0.55f, lean: -8f, sy: 0.97f, e: Ease.In),
                new Key(0.44f, Stand, hat, Swing, x: reach * 0.1f, lean: -4f, sy: 1.02f, e: Ease.Soft),
                new Key(0.66f, Dip, hat, Hip, x: -reach * 0.4f, lean: -8f, sy: 0.97f, e: Ease.Soft),
                new Key(0.90f, Stand, hat, Swing, x: -reach, lean: -3f, sy: 1.02f, e: Ease.Out),
                new Key(1.02f, Squat, Chest, Chest, x: -reach, sx: 1.10f, sy: 0.84f, e: Ease.Soft),
                new Key(1.10f, Stand, Chest, Chest, x: -reach, y: 0.03f, sx: 0.58f, sy: 1.10f, e: Ease.In),
                new Key(1.15f, BackUp, Chest, Chest, x: -reach, y: 0.03f, sx: 0.90f, sy: 1.06f, e: Ease.Snap),
                new Key(1.24f, Stand, Chest, Chest, x: -reach, y: 0.01f, sx: 0.58f, sy: 1.08f, turn: -1, e: Ease.Snap),
                new Key(1.30f, Dip, hat, Hip, x: -reach, lean: 6f, sy: 0.96f, turn: -1, e: Ease.Snap),
                new Key(1.42f, Stand, hat, Hip, x: -reach, lean: 4f, sy: 1.02f, turn: -1, e: Ease.Out),
                new Key(1.64f, Dip, hat, Hip, x: -reach * 0.55f, lean: 8f, sy: 0.97f, turn: -1, e: Ease.In),
                new Key(1.86f, Stand, hat, Swing, x: -reach * 0.1f, lean: 4f, sy: 1.02f, turn: -1),
                new Key(2.08f, Dip, hat, Hip, x: reach * 0.4f, lean: 8f, sy: 0.97f, turn: -1),
                new Key(2.32f, Stand, hat, Swing, x: reach, lean: 3f, sy: 1.02f, turn: -1, e: Ease.Out),
                new Key(2.44f, Squat, Chest, Chest, x: reach, sx: 1.10f, sy: 0.84f, turn: -1),
                new Key(2.52f, Stand, Chest, Chest, x: reach, y: 0.03f, sx: 0.58f, sy: 1.10f, turn: -1, e: Ease.In),
                new Key(2.57f, BackUp2, Chest, Chest, x: reach, y: 0.03f, sx: 0.90f, sy: 1.06f, e: Ease.Snap),
                new Key(2.66f, Stand, Chest, Chest, x: reach, y: 0.01f, sx: 0.58f, sy: 1.08f, e: Ease.Snap),
                new Key(2.72f, Dip, hat, Hip, x: reach, lean: -6f, sy: 0.96f, e: Ease.Snap),
                new Key(2.84f, Stand, hat, Hip, x: reach, lean: -4f, sy: 1.02f, e: Ease.Out),
            },
            Cues = new[] { new Cue(0.10f, Rustle, 0.3f), new Cue(0.54f, Rustle, 0.3f), new Cue(1.08f, Swish1, 0.3f), new Cue(1.52f, Rustle, 0.3f), new Cue(1.96f, Rustle, 0.3f), new Cue(2.50f, Swish2, 0.3f) },
        };
    }

    // 宙返り: 深く溜めて跳び、膝を抱えて後ろへ 1 回転。着地で大きく沈んで、両手を開いて決める
    private static Move MakeFlip() => new()
    {
        Keys = new[]
        {
            new Key(0f, Stand, Hip, Hip),
            new Key(0.12f, Stand, Raise, Raise, lean: 3f, sx: 0.97f, sy: 1.05f, e: Ease.Out),
            new Key(0.32f, Squat, Swing, Swing, lean: -8f, sx: 1.18f, sy: 0.74f),
            new Key(0.39f, Leap, High, High, y: 0.10f, lean: 6f, sx: 0.88f, sy: 1.18f, e: Ease.In),
            new Key(0.48f, Tuck, Lap, Lap, x: -0.02f, y: 0.36f, spin: 60f, e: Ease.Out),
            new Key(0.64f, Tuck, Lap, Lap, x: -0.05f, y: 0.56f, spin: 190f, e: Ease.Out),
            new Key(0.80f, Tuck, Lap, Lap, x: -0.08f, y: 0.34f, spin: 318f, e: Ease.In),
            new Key(0.88f, Leap, Flap, Flap, x: -0.09f, y: 0.08f, sx: 0.94f, sy: 1.10f, spin: 360f, e: Ease.In),
            new Key(0.93f, Squat, Floor, Floor, x: -0.09f, lean: -6f, sx: 1.20f, sy: 0.72f, spin: 360f, e: Ease.Snap),
            new Key(1.12f, Squat, Floor, Floor, x: -0.09f, lean: -5f, sx: 1.14f, sy: 0.78f, spin: 360f),
            new Key(1.26f, Stand, Raise, Raise, x: -0.08f, lean: 5f, sx: 0.95f, sy: 1.07f, spin: 360f, e: Ease.Out),
            new Key(1.66f, Stand, Raise, Raise, x: -0.07f, lean: 5f, spin: 360f),
            new Key(1.85f, Stand, Hip, Hip, spin: 360f),
        },
        Cues = new[] { new Cue(0.35f, Push, 0.5f), new Cue(0.50f, Swish1, 0.4f), new Cue(0.91f, Land2, 0.75f), new Cue(1.18f, Rustle, 0.3f) },
    };

    // 座る: 腰を落として足を前へ投げ出す。息に合わせてわずかに上下し、時々後ろへもたれる。動くまで続く
    private static Move MakeSit() => new()
    {
        Loop = 0.62f,
        Shadow = 0.6f,
        Keys = new[]
        {
            new Key(0f, Stand, Hip, Hip),
            new Key(0.16f, Squat, Swing, Swing, lean: -5f, sx: 1.08f, sy: 0.86f),
            new Key(0.28f, LeanBack, Floor, Floor, y: 0.05f, lean: 2f, e: Ease.Out),
            new Key(0.38f, Low, Floor, Floor, sx: 1.08f, sy: 0.88f, e: Ease.In),
            new Key(0.50f, Sit, Lap, Lap, sx: 0.98f, sy: 1.02f, e: Ease.Out),
            new Key(0.62f, Sit, Lap, Lap),
            new Key(1.72f, Sit, Lap, Lap, sx: 1.015f, sy: 0.975f),
            new Key(2.82f, Sit, Lap, Lap),
            new Key(3.92f, Sit, Lap, Lap, sx: 1.015f, sy: 0.975f),
            new Key(5.02f, Sit, Lap, Lap),
            new Key(5.24f, LeanBack, Floor, Floor, x: -0.01f, e: Ease.Out),
            new Key(6.20f, LeanBack, Floor, Floor, x: -0.01f, lean: 2f, sy: 0.985f),
            new Key(7.20f, LeanBack, Floor, Floor, x: -0.01f),
            new Key(7.42f, Sit, Lap, Lap, sx: 1.01f, sy: 0.98f, e: Ease.Out),
            new Key(7.80f, Sit, Lap, Lap),
        },
        Cues = new[] { new Cue(0.10f, Rustle, 0.3f), new Cue(0.36f, Land1, 0.4f), new Cue(5.06f, Rustle, 0.2f) },
    };

    // ブレイクダンス: 床へ滑り込み、背中で 2 回転。足を振り上げて跳ね起きる
    private static Move MakeBreak() => new()
    {
        Loop = 0f,
        Shadow = 0.62f,
        Keys = new[]
        {
            new Key(0f, Squat, Chest, Hip, x: 0.05f, lean: -6f, sx: 1.08f, sy: 0.88f, e: Ease.In),
            new Key(0.18f, Stand, High, Hip, x: 0.07f, lean: -8f, sx: 0.97f, sy: 1.05f, e: Ease.Out),
            new Key(0.36f, Squat, Hip, Chest, x: -0.05f, lean: 6f, sx: 1.08f, sy: 0.88f, e: Ease.In),
            new Key(0.54f, Stand, Hip, High, x: -0.07f, lean: 8f, sx: 0.97f, sy: 1.05f, e: Ease.Out),
            new Key(0.70f, Squat, Floor, Floor, sx: 1.14f, sy: 0.80f, e: Ease.In),
            new Key(0.78f, Slide, Floor, Floor, y: 0.05f, lean: 6f, e: Ease.Out),
            new Key(0.88f, Lie, Chest, Chest, y: 0f, e: Ease.In),
            new Key(1.56f, Lie, Chest, Chest, y: 0.02f, spin: 720f, e: Ease.Soft),
            new Key(1.66f, Lie, Floor, Floor, lean: 10f, sx: 0.96f, sy: 1.02f, spin: 720f, e: Ease.Out),
            new Key(1.74f, Slide, Floor, Floor, y: 0.10f, lean: 4f, spin: 720f, e: Ease.In),
            new Key(1.88f, Tuck, Wide, Wide, y: 0.24f, spin: 720f, e: Ease.Out),
            new Key(2.00f, Leap, Wide, Wide, y: 0.05f, sx: 0.95f, sy: 1.08f, spin: 720f, e: Ease.In),
            new Key(2.05f, Squat, Wide, Wide, sx: 1.16f, sy: 0.76f, spin: 720f, e: Ease.Snap),
            new Key(2.20f, Stand, Raise, Chest, lean: 5f, sx: 0.96f, sy: 1.06f, spin: 720f, e: Ease.Out),
            new Key(2.42f, Stand, Raise, Chest, lean: 5f, spin: 720f),
            new Key(2.56f, Squat, Chest, Hip, x: 0.05f, lean: -6f, sx: 1.08f, sy: 0.88f, spin: 720f, e: Ease.In),
        },
        Cues = new[] { new Cue(0.02f, Land1, 0.22f), new Cue(0.38f, Land2, 0.22f), new Cue(0.84f, Land1, 0.34f), new Cue(0.96f, Swish1, 0.3f), new Cue(1.26f, Swish2, 0.3f), new Cue(1.72f, Push, 0.34f), new Cue(2.03f, Land2, 0.45f) },
    };

    // ---- 体を動かす ----

    internal static int Probe;                // 確認用: この絵に固定する
    private const float HubUp = 0.33f;        // 回る軸 (体の真ん中) の足元からの高さ
    private const float ShadowZ = 0.0008f;    // 影は体のすぐ後ろ
    private static Sprite _shadowSprite;

    // 体を動かす支度。体の絵・服のアニメ (見本の人には無い) と、足元の位置を引く
    private static bool BeginBody(Show s, PlayerControl pc, CosmeticsLayer cos)
    {
        s.Body = s.Root.Find("BodyForms");
        s.Cosmetics = cos;
        s.Cos = cos ? cos.transform : null;
        if (!s.Body && !s.Cos) return false;
        if (s.Body) { s.Bp = s.Body.localPosition; s.Bs = s.Body.localScale; }
        if (s.Cos) { s.Cp = s.Cos.localPosition; s.Cs = s.Cos.localScale; }
        var form = cos ? cos.currentBodySprite : null;
        var body = form != null ? form.BodySprite : null;
        // 立ち絵の足元 (絵の原点から 0.99 下) が根の中のどこか
        if (body)
        {
            var bt = body.transform;
            float rs = FxMath.Abs(s.Root.lossyScale.y);
            s.Unit = rs > 0.001f ? FxMath.Abs(bt.lossyScale.y) / rs : 1f;
            var at = s.Root.InverseTransformPoint(bt.position);
            s.FootX = at.x;
            s.FootY = at.y - 0.99f * s.Unit;
        }
        else
        {
            s.Unit = 0.5f;
            s.FootX = 0f;
            s.FootY = -0.52f;
        }
        s.Hop = true;
        if (MoveOf(s.Kind) == null || !body) return true;
        // 着せ替え画面の見本の人は歩きなどの連番を持っていないので、自分の体の物を借りて同じ体の絵に流す
        var owner = pc ? pc : PlayerControl.LocalPlayer;
        var anims = owner && owner.MyPhysics ? owner.MyPhysics.Animations : null;
        var g = anims ? anims.group : null;
        var anim = pc ? g?.SpriteAnimator : PreviewAnim(body.gameObject);
        // 馬や長い体など、影の無い姿の連番が別の形の体では、絵は替えずに動きだけ付ける
        if (g != null && anim && g.SpawnAnim && g.EnterVentAnim && g.ClimbUpAnim && cos.CurrentBodyType == PlayerBodyTypes.Normal)
        {
            if (pc) s.Phys = pc.MyPhysics.Pointer;
            s.Anims = anims;
            s.Anim = anim;
            s.SkinAnim = cos.skin ? cos.skin.animator : null;
            NewShadow(s);
        }
        return true;
    }

    // 見本の人の体の絵を流す部品。無ければ付ける (見本は画面ごとに作り直されるので、付けたままでよい)
    private static PowerTools.SpriteAnim PreviewAnim(GameObject body)
    {
        var have = body.GetComponent<PowerTools.SpriteAnim>();
        if (have) return have;
        if (!body.GetComponent<Animator>()) body.AddComponent<Animator>();
        return body.AddComponent<PowerTools.SpriteAnim>();
    }

    // この人の歩き・止まりのアニメをこちらが決めている (本編に決め直させない)
    internal static bool Drives(System.IntPtr physics)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Phys == physics && Live[i].Frame >= 0) return true;
        return false;
    }

    internal static bool Any => Live.Count > 0;

    // 全身のエモートを出しているか
    internal static bool Dancing(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id && MoveOf(Live[i].Kind) != null) return true;
        return false;
    }

    // 体の絵を f に替える。連番が替わる時だけ流し直し、同じ連番の中では時刻だけを書く
    private static void SetFrame(Show s, int f)
    {
        if (s.Frame == f || !s.Anim) return;
        int clip = f / 100, was = s.Frame < 0 ? 0 : s.Frame / 100;
        s.Frame = f;
        var skin = s.Cosmetics.skin;
        if (clip != was)
        {
            var g = s.Anims.group;
            s.Anim.Play(clip == 1 ? g.SpawnAnim : clip == 2 ? g.EnterVentAnim : g.ClimbUpAnim, 1f);
            s.Anim.Paused = true;
            if (clip == 3)
            {
                s.Front = HeadWear.Take(s.Cosmetics);
                TurnBack(s.Cosmetics);
            }
            else
            {
                if (was == 3) FaceFront(s);
                if (skin)
                {
                    if (clip == 1) skin.SetSpawn(s.Flip, 0f);
                    else skin.SetEnterVent(s.Flip);
                }
            }
            if (s.SkinAnim) s.SkinAnim.Paused = true;
        }
        float t = (f % 100 + 0.5f) / ClipLen[clip];
        s.Anim.SetNormalizedTime(t);
        if (s.SkinAnim) s.SkinAnim.SetNormalizedTime(t);
        if (s.Preview) WearOnHead(s, HeadOf(f));
    }

    // 見本の人の帽子とバイザーを、絵の頭の所へずらす (足した分だけを差し替える)
    private static void WearOnHead(Show s, Vector2 head)
    {
        float k = s.Unit / (FxMath.Abs(s.Cs.y) > 0.01f ? FxMath.Abs(s.Cs.y) : 1f);
        float x = head.x * k * (s.Flip ? -1f : 1f), y = head.y * k;
        var cos = s.Cosmetics;
        Nudge(cos.hat ? cos.hat.transform : null, x - s.HeadX, y - s.HeadY);
        Nudge(cos.visor ? cos.visor.transform : null, x - s.HeadX, y - s.HeadY);
        s.HeadX = x;
        s.HeadY = y;
    }

    private static void Nudge(Transform t, float x, float y)
    {
        if (!t) return;
        var p = t.localPosition;
        t.localPosition = FxMath.V3(p.x + x, p.y + y, p.z);
    }

    // 帽子とバイザーを背中の姿から正面へ。ほかの演出が着せ替えを隠している間は触らず、その演出が終わる時の描き直しに任せる。
    // 背中を向けている間に姿が替わっていたら、覚えた絵は前の姿の物なので、本編の戻し方で読み直す
    private static void FaceFront(Show s)
    {
        if (!s.Preview && CosmeticsHold.Others(s.Id, CosmeticsHold.By.None)) return;
        if (s.Front == null || !s.Front.Put(s.Cosmetics)) s.Cosmetics.SetHatAndVisorIdle(s.Cosmetics.ColorId);
    }

    // 前を向いている時の帽子とバイザーの絵と置き方。背中の姿から戻す時に書き戻す
    // (本編の戻し方は絵を読み直すので、回るたびに帽子が数コマ消え、遅れて届いた正面の絵が次の背中の姿に乗る)
    private sealed class HeadWear
    {
        private readonly SpriteRenderer[] _sr = new SpriteRenderer[3];
        private readonly Sprite[] _art = new Sprite[3];
        private readonly bool[] _on = new bool[3];
        private readonly Vector3[] _at = new Vector3[3];
        private int _node = -1;
        private float _hatZ, _visorZ; // はしごの姿は帽子とバイザーの根の奥行きも替える

        private System.IntPtr _hatId, _visorId;

        internal static System.IntPtr HatOf(CosmeticsLayer cos)
        {
            var hat = cos && cos.hat ? cos.hat.Hat : null;
            return hat ? hat.Pointer : System.IntPtr.Zero;
        }

        internal static System.IntPtr VisorOf(CosmeticsLayer cos)
        {
            var visor = cos && cos.visor ? cos.visor.visorData : null;
            return visor ? visor.Pointer : System.IntPtr.Zero;
        }

        internal static HeadWear Take(CosmeticsLayer cos)
        {
            var w = new HeadWear { _hatId = HatOf(cos), _visorId = VisorOf(cos) };
            var hat = cos.hat;
            if (hat)
            {
                w._hatZ = hat.transform.localPosition.z;
                w.Note(0, hat.FrontLayer);
                w.Note(1, hat.BackLayer);
                if (hat.SpriteSyncNode) w._node = hat.SpriteSyncNode.NodeId;
            }
            if (cos.visor)
            {
                w._visorZ = cos.visor.transform.localPosition.z;
                w.Note(2, cos.visor.Image);
            }
            return w;
        }

        private void Note(int i, SpriteRenderer sr)
        {
            if (!sr) return;
            _sr[i] = sr;
            _art[i] = sr.sprite;
            _on[i] = sr.enabled;
            _at[i] = sr.transform.localPosition;
        }

        private static void Depth(Transform t, float z)
        {
            var p = t.localPosition;
            t.localPosition = FxMath.V3(p.x, p.y, z);
        }

        // 覚えた時と同じ物を着けていれば書き戻す
        internal bool Put(CosmeticsLayer cos)
        {
            if (HatOf(cos) != _hatId || VisorOf(cos) != _visorId) return false;
            for (int i = 0; i < 3; i++)
            {
                if (!_sr[i]) continue;
                _sr[i].sprite = _art[i];
                _sr[i].enabled = _on[i];
                _sr[i].transform.localPosition = _at[i];
            }
            if (cos.visor) Depth(cos.visor.transform, _visorZ);
            var hat = cos.hat;
            if (!hat) return true;
            Depth(hat.transform, _hatZ);
            if (_node >= 0 && hat.SpriteSyncNode) hat.SpriteSyncNode.NodeId = _node;
            Menu.MrpCosmetics.OnClimb(hat, false);
            return true;
        }
    }

    // 服・帽子・バイザーを背中から見た絵に。読み込みの終わっていない物に頼むと本編が例外を出すので、その間は正面の絵のまま
    private static void TurnBack(CosmeticsLayer cos)
    {
        if (cos.skin) cos.skin.SetClimb(false);
        var hat = cos.hat;
        if (hat && hat.Hat && hat.viewAsset != null && hat.IsLoaded) hat.SetClimbAnim();
        var visor = cos.visor;
        if (visor && visor.visorData && visor.viewAsset != null && visor.IsLoaded) visor.SetClimbAnim(PlayerBodyTypes.Normal);
    }

    private static void ReleaseFrame(Show s)
    {
        if (s.Shadow) Object.Destroy(s.Shadow);
        s.Shadow = null;
        if (!s.Anim || s.Frame < 0) return;
        bool back = s.Frame / 100 == 3;
        s.Frame = -1;
        s.Phys = System.IntPtr.Zero;
        s.Anim.Paused = false;
        if (s.SkinAnim) s.SkinAnim.Paused = false;
        if (!s.Pc && !s.Preview || !s.Cosmetics) return;
        if (back) FaceFront(s);
        s.Front = null;
        if (s.Preview)
        {
            WearOnHead(s, default);
            var g = s.Anims ? s.Anims.group : null;
            if (g != null && g.IdleAnim) s.Anim.Play(g.IdleAnim, 1f);
            s.Cosmetics.AnimateSkinIdle();
            return;
        }
        // 死んだ・ベントやはしごへ入った人の体は、本編がもうその動きを流している
        if (!Alive(s.Pc) || s.Pc.inVent || s.Pc.walkingToVent || s.Pc.onLadder || s.Pc.inMovingPlat) return;
        s.Anims.PlayIdleAnimation();
        s.Cosmetics.AnimateSkinIdle();
    }

    private static float EaseOf(Ease e, float u) => e switch
    {
        Ease.Out => 1f - (1f - u) * (1f - u),
        Ease.In => u * u,
        Ease.Snap => 1f - (1f - u) * (1f - u) * (1f - u) * (1f - u),
        _ => u * u * (3f - 2f * u),
    };

    // 原画の表から t 秒の姿を書く
    private static void ApplyMove(Show s, Move m, float t, float alpha)
    {
        float at = Wrap(m, t, out int round);
        var keys = m.Keys;
        int i = 0;
        while (i < keys.Length - 2 && at >= keys[i + 1].T) i++;
        ref readonly Key a = ref keys[i];
        ref readonly Key b = ref keys[i + 1];
        float span = b.T - a.T, raw = span > 0f ? FxMath.Clamp01((at - a.T) / span) : 1f, u = EaseOf(b.E, raw);

        // 絵は次の原画の姿へ早めに移る (動き出しで形が先に変わり、位置が後から付いてくる)
        ref readonly Key f = ref raw >= 0.5f ? ref b : ref a;
        SetFrame(s, Probe > 0 ? Probe : f.Frame);
        bool art = s.Frame >= 0;
        float x = a.X + (b.X - a.X) * u, y = a.Y + (b.Y - a.Y) * u;
        float lean = a.Lean + (b.Lean - a.Lean) * u, spin = a.Spin + (b.Spin - a.Spin) * u;
        float sx = a.Sx + (b.Sx - a.Sx) * u, sy = a.Sy + (b.Sy - a.Sy) * u;
        if (s.Hop) Place(s, x, y, lean, spin, sx, sy, f.Turn, art ? FootOf(f.Frame) : default);

        // 背中の絵には手も描かれている
        float ha = art && s.Frame / 100 == 3 ? 0f : alpha;
        Limb(s, s.At, s.Ac, s.Ar, ref s.Asp, a.A, b.A, u, raw, 1f, ha);
        Limb(s, s.Bt, s.Bc, s.Br, ref s.Bsp, a.B, b.B, u, raw, -1f, ha);

        if (s.Shadow)
        {
            float k = m.Shadow * (1f - 0.45f * FxMath.Clamp01(y / 0.6f)) * s.Inv / 3.2f; // 影の絵は高さ 1・幅 3.2
            s.ShadowT.localPosition = FxMath.V3(s.FootX + x * (s.Flip ? -1f : 1f) * s.Inv, s.FootY + 0.03f * s.Inv, ShadowZ * s.Inv);
            s.ShadowT.localScale = FxMath.V3(k, k, 1f);
        }

        // 音は通り過ぎた拍だけ。コマ落ちで何拍も越えた時は最後の 1 つ
        var cues = m.Cues;
        int next = round * cues.Length;
        for (int c = 0; c < cues.Length; c++) if (at >= cues[c].T) next = round * cues.Length + c + 1;
        if (next > s.Cue && s.Hold < 0f)
        {
            bool first = s.Cue < 0 && next > 1; // 途中から合わせて踊り始めた時は、過ぎた拍を鳴らさない
            s.Cue = next;
            if (!first && next > 0)
            {
                ref readonly Cue q = ref cues[(next - 1) % cues.Length];
                if (at - q.T < 0.2f) Sound(s, q.Clip, q.Vol, 6.5f, 3.8f);
            }
        }
    }

    // 回るエモートの今の周と、その中の時刻
    private static float Wrap(Move m, float t, out int round)
    {
        round = 0;
        float end = m.End;
        if (t < end) return t;
        if (m.Loop < 0f) return end;
        float len = end - m.Loop;
        round = 1 + (int)((t - end) / len);
        return m.Loop + FxMath.Repeat(t - end, len);
    }

    // 体と着せ替えの根を、足元を軸に縮め・傾け、体の真ん中を軸に回して置く
    private static void Place(Show s, float x, float y, float lean, float spin, float sx, float sy, int turn, Vector2 foot)
    {
        float side = s.Flip ? -1f : 1f;
        float r1 = lean * side * turn * FxMath.Deg2Rad, r2 = spin * side * FxMath.Deg2Rad;
        s.Kx = sx * turn;
        s.Ky = sy;
        s.C1 = FxMath.Cos(r1); s.S1 = FxMath.Sin(r1);
        s.C2 = FxMath.Cos(r2); s.S2 = FxMath.Sin(r2);
        s.Ox = x * side * s.Inv;
        s.Oy = y * s.Inv;
        s.Ang = (lean * turn + spin) * side;
        var rot = FxMath.RotZ(s.Ang);
        float fx = foot.x * side * s.Unit, fy = foot.y * s.Unit;
        if (s.Body)
        {
            Carry(s, s.Bp.x - fx, s.Bp.y - fy, out float px, out float py);
            s.Body.localPosition = FxMath.V3(px, py, s.Bp.z);
            s.Body.localRotation = rot;
            s.Body.localScale = FxMath.V3(s.Bs.x * s.Kx, s.Bs.y * s.Ky, s.Bs.z);
        }
        if (s.Cos)
        {
            Carry(s, s.Cp.x - fx, s.Cp.y - fy, out float px, out float py);
            s.Cos.localPosition = FxMath.V3(px, py, s.Cp.z);
            s.Cos.localRotation = rot;
            s.Cos.localScale = FxMath.V3(s.Cs.x * s.Kx, s.Cs.y * s.Ky, s.Cs.z);
        }
    }

    // 根の中の点を、今の体の縮み・傾き・回転・ずれに乗せる
    private static void Carry(Show s, float x, float y, out float px, out float py)
    {
        float vx = (x - s.FootX) * s.Kx, vy = (y - s.FootY) * s.Ky;
        float hub = HubUp * s.Inv;
        float wx = s.C1 * vx - s.S1 * vy, wy = s.S1 * vx + s.C1 * vy - hub;
        px = s.FootX + s.C2 * wx - s.S2 * wy + s.Ox;
        py = s.FootY + hub + s.S2 * wx + s.C2 * wy + s.Oy;
    }

    private static void Limb(Show s, Transform tf, Transform art, SpriteRenderer sr, ref int cur, in Hp a, in Hp b, float u, float raw, float side, float alpha)
    {
        if (!tf) return;
        int sprite = raw >= 0.5f ? b.Art : a.Art;
        if (cur != sprite)
        {
            cur = sprite;
            sr.sprite = Sprites[sprite];
            art.localPosition = FxMath.V3(Wrists[sprite].x, Wrists[sprite].y, 0f);
        }
        float face = s.Flip ? -side : side;
        float hx = (a.X + (b.X - a.X) * u) * face * s.Inv, hy = (a.Y + (b.Y - a.Y) * u) * s.Inv, rot = a.Rot + (b.Rot - a.Rot) * u;
        float px = hx, py = hy, ang = 0f;
        float mirror = face;
        if (s.Hop)
        {
            Carry(s, hx, hy, out px, out py);
            ang = s.Ang;
            if (s.Kx < 0f) mirror = -mirror;
        }
        tf.localPosition = FxMath.V3(px, py, HandZ * s.Inv);
        tf.localRotation = FxMath.RotZ((mirror < 0f ? -rot : rot) + ang);
        float k = (sprite == Fist ? FistSize : HandSize) * s.Inv;
        tf.localScale = FxMath.V3(mirror < 0f ? -k : k, k, 1f);
        sr.color = FxMath.Rgba(1f, 1f, 1f, alpha);
    }

    private static void NewShadow(Show s)
    {
        if (!_shadowSprite) _shadowSprite = FxSprites.Rect(64, 20, (x, y) => FxMath.Clamp01((1f - FxMath.Sqrt(x * x * 4f + y * y * 4f)) / 0.14f), "MrpEmoteShadow");
        s.Shadow = new GameObject("MrpEmoteShadow") { layer = s.Root.gameObject.layer };
        s.ShadowT = s.Shadow.transform;
        s.ShadowT.SetParent(s.Root, false);
        var sr = s.Shadow.AddComponent<SpriteRenderer>();
        sr.sprite = _shadowSprite;
        sr.color = FxMath.Rgba(0f, 0f, 0f, 0.35f);
    }
}

// 踊っている間は、本編が速さから歩き・止まりの絵を決め直さないようにする
[HarmonyLib.HarmonyPatch(typeof(PlayerPhysics), nameof(PlayerPhysics.HandleAnimation))]
internal static class EmoteAnimationPatch
{
    public static bool Prefix(PlayerPhysics __instance) => !EmoteArt.Any || !EmoteArt.Drives(__instance.Pointer);
}
