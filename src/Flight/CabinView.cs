using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// 席の人が背後に気付くための 2 つ:
//   人影 = 席の後ろに見通しのある人が、操縦席のガラスに鏡のように映る (位置・遠近・歩く動きは本物のまま・色と着せ替えと名前は出さない)
//   振り返る = S か中ボタンを押している間、船内 (2D) が見える。視界の影も停電も本編のまま。その間は撃てず、舵も離れて船はまっすぐ飛ぶ
// 2D の場面は 3D のカメラの下で描かれ続けているので、振り返る時は 3D のカメラを止めるだけでよい
internal static class CabinView
{
    internal static float Reach = 7f;          // 映る距離 (通路の奥から歩いてくる姿が小さく見える)
    private const float NearAlpha = 0.46f, FarAlpha = 0.2f;
    private const int Max = 5;                 // 同時に映る人数
    private const float TurnSec = 0.16f;       // 首を回す秒 (3D のカメラを横へ振ってから切り替える)
    private const float TurnDeg = 78f;

    internal static float ForcedT;             // 確かめ用: 残り秒の間は振り返っている
    internal static bool TouchHeld;            // スマホの「振り返る」を押している (FlightTouch)
    private static float _turn;                // 0 = 前・1 = 後ろ
    internal static bool Back => _turn >= 1f;  // 船内を見ている

    private static bool Can => Battle.LocalSeated && Arena.Active && !BattleMeeting.On;

    // 3D の入力を読んだ直後 (毎フレーム)。席の人でなければ何もしない
    internal static void Steer(ref FlightNative.Input input)
    {
        float dt = Time.deltaTime;
        if (ForcedT > 0f) ForcedT -= dt;
        bool want = Can && (ForcedT > 0f || TouchHeld || Input.GetKey(KeyCode.S) || (!FlightTouch.Wanted && Input.GetMouseButton(2)));
        if (!want && _turn <= 0f) return;
        if (want && _turn <= 0f) Hearing.Self("cabin_turn", 0.5f); // 椅子が軋んで服がこすれる
        _turn = FxMath.MoveTowards(_turn, want ? 1f : 0f, dt / TurnSec);
        if (!want) return;
        input.Fire = 0;
        input.Boost = 0;
        input.Dodge = 0;
        input.Yaw = input.Pitch = input.Roll = 0f;
    }

    // 首を回している間、3D のカメラの向きに掛ける横の振り (度)
    internal static float Yaw => _turn <= 0f ? 0f : TurnDeg * _turn * _turn;

    internal static void Reset()
    {
        _turn = 0f;
        ForcedT = 0f;
        TouchHeld = false;
        for (int i = 0; i < Max; i++)
        {
            if (Figures[i].Go) Object.Destroy(Figures[i].Go);
            Figures[i] = new Figure();
        }
        _shown = 0;
        if (_mat) Object.Destroy(_mat);
        _mat = null;
    }

    // ---- ガラスに映る人影 ----

    private sealed class Figure
    {
        public int Pid = -1;
        public GameObject Go;
        public SpriteRenderer Sr;
        public System.IntPtr Frame;            // 今の絵 (替わった時だけ書く)
        public float Alpha, Want, Foot;        // 濃さ・目標の濃さ・絵の足元までの高さ
        public int AlphaK = -1;
        public bool Flip;
        public Vector2 At;                     // 最後に見えた所 (見えなくなったら、そこで薄れる)
        public float HeardAt = -10f;           // 後ろに来た足音を鳴らした時刻
    }
    private const float StepsGap = 6f;         // 同じ人の足音を鳴らし直すまで

    // 鏡の形: 席から後ろへ Glass だけ奥に鏡があるとして、後ろの距離で割って小さくする。映る場所は照準に重ならない左下寄り
    private const float Glass = 1.15f, SizeK = 2.05f, SideK = 1.5f, FloorK = 2.0f, Horizon = -0.95f, CenterX = -3.1f;

    private static readonly Figure[] Figures = { new(), new(), new(), new(), new() };
    private static Material _mat;
    private static int _shown;                 // 映っている人数 (0 なら毎フレームの仕事をしない)
    private static readonly int BodyCol = Shader.PropertyToID("_BodyColor"), BackCol = Shader.PropertyToID("_BackColor"), VisorCol = Shader.PropertyToID("_VisorColor");

    // 0.1 秒ごと: 席から見通せる人を選ぶ
    internal static void Scan()
    {
        foreach (var f in Figures) f.Want = 0f;
        if (!Can) return;
        var lp = PlayerControl.LocalPlayer;
        Vector2 me = lp.GetTruePosition();
        float nose = ShipMotion.Nose;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || p.PlayerId == lp.PlayerId || !PortKit.Alive(p) || p.inVent || !p.Visible || RewindVanilla.IsInvisible(p.PlayerId)) continue;
            Vector2 at = p.GetTruePosition();
            float back = (me.x - at.x) * nose, d = Vector2.Distance(me, at);
            // 席より前 (操縦盤の側) の人は映らない
            if (d > Reach || back < -0.7f || PhysicsHelpers.AnythingBetween(me, at, Constants.ShipAndObjectsMask, false)) continue;
            var f = Slot(p.PlayerId);
            if (f == null) continue;
            // 映り始めた人の足音 (背後の鉄の床・席の人の手元だけ)
            if (f.Alpha <= 0f && Time.time - f.HeardAt > StepsGap) { f.HeardAt = Time.time; Hearing.At("cabin_steps", p, Reach + 2f, 0.5f); }
            f.Want = FarAlpha + (NearAlpha - FarAlpha) * (1f - Mathf.Clamp01((d - 1f) / (Reach - 1f)));
            if (_shown == 0) _shown = 1;
        }
    }

    private static Figure Slot(int pid)
    {
        Figure free = null;
        foreach (var f in Figures)
        {
            if (f.Pid == pid) return f;
            if (f.Pid < 0) free ??= f;
        }
        if (free != null) free.Pid = pid;
        return free;
    }

    // 毎フレーム (Battle.Tick から)
    internal static void Draw()
    {
        if (_shown == 0) return;
        bool on = Can && !Back;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        Vector2 me = lp.GetTruePosition();
        float dt = Time.deltaTime, nose = ShipMotion.Nose;
        int n = 0;
        foreach (var f in Figures)
        {
            if (f.Pid < 0) continue;
            f.Alpha = FxMath.MoveTowards(f.Alpha, on ? f.Want : 0f, dt * (on ? 1.2f : 6f));
            if (f.Alpha <= 0f && f.Want <= 0f)
            {
                f.Pid = -1;
                if (f.Go && f.Go.activeSelf) f.Go.SetActive(false);
                continue;
            }
            n++;
            Place(f, me, nose);
        }
        _shown = n;
    }

    private static void Place(Figure f, Vector2 me, float nose)
    {
        var p = PortKit.ById((byte)f.Pid);
        var cos = p ? p.cosmetics : null;
        var body = cos && cos.currentBodySprite != null ? cos.currentBodySprite.BodySprite : null;
        // 姿を消している・薄れている人は映らない
        if (!body || !body.enabled || body.color.a < 0.5f) { f.Want = 0f; f.Alpha = FxMath.Min(f.Alpha, 0.01f); if (!f.Go) return; }
        if (!body) return;
        var sp = Menu.MrpBodySkin.Plain(body.sprite); // 装甲の形で誰か分からないように
        if (!sp || (!f.Go && !Build(f, body))) { f.Want = 0f; return; }
        if (!f.Go.activeSelf) f.Go.SetActive(true);
        if (f.Frame != sp.Pointer)
        {
            f.Frame = sp.Pointer;
            f.Sr.sprite = sp;
            f.Foot = sp.bounds.min.y;
        }
        if (f.Want > 0f) f.At = p.GetTruePosition();
        // 後ろへの距離と、船首を向いた時の左への距離
        float back = FxMath.Max(0f, (me.x - f.At.x) * nose), left = (f.At.y - me.y) * nose;
        float k = 1f / (Glass + back), size = SizeK * k;
        float x = CenterX - left * SideK * k, y = Horizon - FloorK * k - f.Foot * size;
        // 鏡なので、船首へ向かって歩いてくる人はこちらを向いて見える。左右の向きは、席から見た横の動きに合わせる
        bool flip = body.flipX;
        f.Go.transform.localPosition = FxMath.V3(x, y, -60f + back * 0.1f);
        f.Go.transform.localScale = FxMath.V3(flip ? -size : size, size, 1f);
        int a = (int)(f.Alpha * 100f);
        if (a == f.AlphaK) return;
        f.AlphaK = a;
        f.Sr.color = FxMath.Rgba(1f, 1f, 1f, f.Alpha);
    }

    private static bool Build(Figure f, SpriteRenderer body)
    {
        var mat = FxHands.PlayerMat(); // 着せ替えの材質 (光る縁など) を写さない
        if (!mat) mat = body.sharedMaterial;
        if (!mat) return false;
        if (!_mat)
        {
            _mat = new Material(mat) { name = "MrpCabinShadow", hideFlags = HideFlags.HideAndDontSave };
            _mat.SetFloat(Shader.PropertyToID("_Outline"), 0f); // 本編がキルの相手に付ける縁を写さない
            _mat.SetColor(BodyCol, FxMath.Rgba(0.62f, 0.5f, 0.5f, 1f));
            _mat.SetColor(BackCol, FxMath.Rgba(0.34f, 0.26f, 0.28f, 1f));
            _mat.SetColor(VisorCol, FxMath.Rgba(0.9f, 0.72f, 0.7f, 1f));
        }
        f.Go = FxRoot.NewHud("MrpCabinShadow", 5);
        if (!f.Go) return false;
        f.Frame = System.IntPtr.Zero;
        f.AlphaK = -1;
        f.Sr = f.Go.AddComponent<SpriteRenderer>();
        f.Sr.sharedMaterial = _mat;
        f.Sr.sortingOrder = 31000;
        return true;
    }

    internal static string Stat()
    {
        var sb = new System.Text.StringBuilder($"cabin(turn={_turn:0.00} n={_shown}");
        foreach (var f in Figures) if (f.Pid >= 0) sb.Append($" {f.Pid}:{f.Alpha:0.00}/{f.Want:0.00}");
        return sb.Append(')').ToString();
    }
}
