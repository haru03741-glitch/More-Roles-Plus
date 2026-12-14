using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// 席の人が背後に気付くための 2 つ:
//   人影 = 席のそばに人がいる間、操縦席のガラスにその人の影が映る (動きと左右は本物のまま・色と着せ替えと名前は出さない)
//   振り返る = S か中ボタンを押している間、船内 (2D) が見える。視界の影も停電も本編のまま。その間は撃てず、舵も離れて船はまっすぐ飛ぶ
// 2D の場面は 3D のカメラの下で描かれ続けているので、振り返る時は 3D のカメラを止めるだけでよい
internal static class CabinView
{
    internal static float Reach = 3.2f;        // 人影が映り始める距離
    private const float Full = 1.1f;           // 一番濃く映る距離
    private const float MaxAlpha = 0.42f;
    private const float TurnSec = 0.16f;       // 首を回す秒 (3D のカメラを横へ振ってから切り替える)
    private const float TurnDeg = 78f;

    internal static float ForcedT;             // 確かめ用: 残り秒の間は振り返っている
    private static float _turn;                // 0 = 前・1 = 後ろ
    internal static bool Back => _turn >= 1f;  // 船内を見ている

    private static bool Can => Battle.LocalSeated && Arena.Active && !BattleMeeting.On;

    // 3D の入力を読んだ直後 (毎フレーム)。席の人でなければ何もしない
    internal static void Steer(ref FlightNative.Input input)
    {
        float dt = Time.deltaTime;
        if (ForcedT > 0f) ForcedT -= dt;
        bool want = Can && (ForcedT > 0f || Input.GetKey(KeyCode.S) || Input.GetMouseButton(2));
        if (!want && _turn <= 0f) return;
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
        _who = -1;
        _alpha = 0f;
        if (_shadow) Object.Destroy(_shadow);
        _shadow = null;
        _sr = null;
        if (_mat) Object.Destroy(_mat);
        _mat = null;
    }

    // ---- ガラスに映る人影 ----

    private static GameObject _shadow;
    private static SpriteRenderer _sr;
    private static Material _mat;
    private static int _who = -1;              // 映っている人
    private static float _alpha, _want, _x;
    private static int _alphaK = -1;            // 色に書いた濃さ (0.01 刻み)
    private static Sprite _frame;
    private static readonly int BodyCol = Shader.PropertyToID("_BodyColor"), BackCol = Shader.PropertyToID("_BackColor"), VisorCol = Shader.PropertyToID("_VisorColor");

    // 0.1 秒ごと: 席に一番近い人を選ぶ
    internal static void Scan()
    {
        _want = 0f;
        if (!Can) return;
        var lp = PlayerControl.LocalPlayer;
        Vector2 me = lp.GetTruePosition();
        float best = Reach;
        int who = -1;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || p.PlayerId == lp.PlayerId || !PortKit.Alive(p) || p.inVent || RewindVanilla.IsInvisible(p.PlayerId)) continue;
            Vector2 at = p.GetTruePosition();
            float d = Vector2.Distance(me, at);
            if (d >= best || PhysicsHelpers.AnythingBetween(me, at, Constants.ShipAndObjectsMask, false)) continue;
            best = d;
            who = p.PlayerId;
        }
        if (who < 0) return;
        // 濃く映っている人から別の人へは、薄れてから替わる
        if (who != _who && _alpha > 0.02f) return;
        _who = who;
        _want = MaxAlpha * (1f - Mathf.Clamp01((best - Full) / (Reach - Full)));
    }

    // 毎フレーム (Battle.Tick から)
    internal static void Draw()
    {
        bool on = Can && !Back;
        if (!on && _alpha <= 0f) return;
        _alpha = FxMath.MoveTowards(_alpha, on ? _want : 0f, Time.deltaTime * (on ? 0.9f : 6f));
        if (_alpha <= 0.004f)
        {
            _alpha = 0f;
            if (_shadow && _shadow.activeSelf) _shadow.SetActive(false);
            return;
        }
        var p = _who >= 0 ? PortKit.ById((byte)_who) : null;
        var cos = p ? p.cosmetics : null;
        var body = cos && cos.currentBodySprite != null ? cos.currentBodySprite.BodySprite : null;
        if (!body || !body.sprite) { _want = 0f; return; }
        if (!_shadow && !Build(body)) { _want = 0f; return; }
        if (!_shadow.activeSelf) _shadow.SetActive(true);
        var frame = body.sprite;
        if (_frame is null || _frame.Pointer != frame.Pointer) { _frame = frame; _sr.sprite = frame; }
        Vector2 me = PlayerControl.LocalPlayer.GetTruePosition(), at = p.GetTruePosition();
        // 船首を向いて座っているので、マップの上側にいる人は左・下側にいる人は右のガラスに映る (反転したマップでは逆)。照準に重ならないよう真ん中は空ける
        float up = Mathf.Clamp((at.y - me.y) / 1.5f, -1f, 1f) * ShipMotion.Nose;
        float to = up > 0f ? -(2.1f + 0.9f * up) : 2.1f - 0.9f * up;
        _x = _alpha < 0.03f ? to : Mathf.Lerp(_x, to, 1f - Mathf.Exp(-6f * Time.deltaTime));
        float near = _alpha / MaxAlpha;
        float size = 1.15f + 0.75f * near;
        _shadow.transform.localPosition = new Vector3(_x, -1.75f + 0.25f * near, -60f);
        _shadow.transform.localScale = new Vector3(body.flipX ? -size : size, size, 1f);
        int k = (int)(_alpha * 100f);
        if (k == _alphaK) return;
        _alphaK = k;
        var c = new Color(0.62f, 0.5f, 0.5f, _alpha);
        _mat.SetColor(BodyCol, c);
        _mat.SetColor(BackCol, new Color(0.34f, 0.26f, 0.28f, _alpha));
        _mat.SetColor(VisorCol, new Color(0.9f, 0.72f, 0.7f, _alpha));
        _sr.color = new Color(1f, 1f, 1f, _alpha);
    }

    private static bool Build(SpriteRenderer body)
    {
        _shadow = FxRoot.NewHud("MrpCabinShadow", 5);
        if (!_shadow || !body.sharedMaterial) return false;
        _mat = new Material(body.sharedMaterial) { name = "MrpCabinShadow", hideFlags = HideFlags.HideAndDontSave };
        _mat.SetFloat(Shader.PropertyToID("_Outline"), 0f); // 本編がキルの相手に付ける縁を写さない
        _frame = null;
        _alphaK = -1;
        _sr = _shadow.AddComponent<SpriteRenderer>();
        _sr.sharedMaterial = _mat;
        _sr.sortingOrder = 31000;
        return true;
    }

    internal static string Stat() => $"cabin(turn={_turn:0.00} who={_who} a={_alpha:0.00}/{_want:0.00})";
}
