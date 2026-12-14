using UnityEngine;

namespace MoreRolesPlus.Fx;

// 船が大きく揺れて傾く (自分の画面だけの見た目)。世界のカメラを傾けて細かく震わせ、灯りをちらつかせ、立っている人をよろけさせる。
// 位置・当たり・通信には触らない。使い手は長さを渡すだけ (役職から切り離した部品・今の使い手 = 儀式が成った後の映像)
internal static class ShipLurch
{
    private const float MaxTilt = 2.6f;       // 傾きの大きさ (度)
    private const float BlackZ = -60f;        // HUD の字より奥・世界より手前

    private static float _from, _len, _gloom = 1f, _power = 1f;
    private static bool _on, _tilted, _shake;
    private static FollowerCamera _follow;
    private static GameObject _dark;
    private static SpriteRenderer _darkSr;
    private static Sprite _white;
    private static int _cue;
    private static int _shipGen;

    internal static bool On => _on;

    // skip = 揺れ始めからこの秒を過ぎた所から始める (seconds は残りの長さ・負なら、その秒だけ静かに待ってから揺れ始める)。gloom = 灯りの落ち方 (1 = 大きくちらつく)。power = 細かい震えの強さ
    internal static void Begin(float seconds, float skip = 0f, float gloom = 1f, float power = 1f)
    {
        Stop();
        var hud = Vanilla.Hud;
        if (!hud || !hud.PlayerCam || seconds <= 0f) return;
        _follow = hud.PlayerCam;
        _from = Time.time - skip;
        _len = seconds + skip;
        _cue = 0;
        _gloom = gloom;
        _power = power;
        _shake = AmongUs.Data.DataManager.Settings.Gameplay.ScreenShake; // 画面の揺れを切っている人には傾けない
        _shipGen = Terrain.GameClock.ShipGen;
        _dark = Roles.FxRoot.NewHud("MrpShipLurchDark");
        if (_dark)
        {
            _dark.transform.localPosition = FxMath.V3(0f, 0f, BlackZ);
            _darkSr = _dark.AddComponent<SpriteRenderer>();
            if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpShipLurchWhite");
            _darkSr.sprite = _white;
            _darkSr.color = FxMath.Rgba(0f, 0f, 0f, 0f);
            float h = hud.UICamera ? hud.UICamera.orthographicSize * 2f : 6f, aspect = hud.UICamera ? hud.UICamera.aspect : 1.78f;
            var b = _white.bounds.size;
            _dark.transform.localScale = FxMath.V3((h * aspect + 1f) / b.x, (h + 1f) / b.y, 1f);
        }
        _on = true;
    }

    internal static void Stop()
    {
        if (!_on && !_tilted) return;
        _on = false;
        if (_tilted && _follow) _follow.transform.localRotation = Quaternion.identity;
        _tilted = false;
        if (_dark) Object.Destroy(_dark);
        _dark = null;
        _darkSr = null;
    }

    // 揺れの強さ (0〜1): 細かい震え → 1.2 秒から大きな傾き → 終わりまで強いまま (終わりは次の場面が覆う)
    private static float Force(float t)
    {
        float a = 0.22f * FxMath.Clamp01(t / 0.5f);
        float k = FxMath.Clamp01((t - 1.0f) / 0.7f);
        return a + 0.78f * k * k * (3f - 2f * k);
    }

    // 毎フレーム (本編のカメラが人に付いた後)
    internal static void Tick()
    {
        if (!_on) return;
        float t = Time.time - _from;
        if (t >= _len || !_follow || MeetingHud.Instance || _shipGen != Terrain.GameClock.ShipGen) { Stop(); return; }
        float f = Force(t);
        if (_shake)
        {
            // 大きく傾いては反対へ揺り戻す (2 つの周期を重ねて、同じ揺れを繰り返さない)。細かい震えは傾きに足す
            float deg = f * MaxTilt * (0.75f * FxMath.Sin(t * 2.3f + 0.4f) + 0.25f * FxMath.Sin(t * 5.1f)) + f * 0.12f * FxMath.Sin(t * 71f);
            var tf = _follow.transform;
            tf.localRotation = FxMath.RotZ(deg);
            _tilted = true;
            var p = tf.position;
            tf.position = FxMath.V3(p.x + f * _power * 0.05f * FxMath.Sin(t * 83f), p.y + f * _power * 0.04f * FxMath.Sin(t * 97f + 1.3f), p.z);
        }
        if (_darkSr)
        {
            // 灯り: 不規則に落ちかけては戻る。終わりの 1 秒は戻りきらない
            float n = FxMath.Sin(t * 31f) * FxMath.Sin(t * 13.7f + 2f) + 0.4f * FxMath.Sin(t * 57f);
            float a = n > 0.35f ? 0.55f * f : 0.12f * f;
            a = FxMath.Max(a, 0.5f * FxMath.Clamp01((t - _len + 1f) / 1f));
            _darkSr.color = FxMath.Rgba(0f, 0f, 0f, a * _gloom);
        }
        Cues(t);
    }

    private static void Cues(float t)
    {
        if (_cue == 0 && t > 0.25f) { _cue = 1; Hearing.Self("hull_groan", 0.7f); Hearing.Self("abyss_quake", 0.5f); }
        else if (_cue == 1 && t > 1.15f) { _cue = 2; Hearing.Self("hull_slam_1", 0.75f); Stagger(); }
        else if (_cue == 2 && t > 2.7f) { _cue = 3; Hearing.Self("hull_groan", 0.8f, 0.82f); Hearing.Self("hull_slam_2", 0.7f, 0.9f); }
    }

    // 立っている人がよろけ、しゃがんで踏ん張る (全身を描き替えた姿)。ほかの演出で体を使っている人は、そちらのまま
    private static void Stagger()
    {
        var all = PlayerControl.AllPlayerControls;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p && p.Data != null && !p.Data.IsDead && !CrewFlip.IsPlaying(p.PlayerId)) CrewFlip.Play(p, "brace");
        }
    }
}
