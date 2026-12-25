using UnityEngine;

namespace MoreRolesPlus.Flight;

// 3D の間の右上の歯車。本編の右上の段は 3D の間は隠すので、歯車だけを写して普段と同じ場所に出す (画質をその場で見比べて変えられるように)。
// 設定画面を開いている間は操縦の入力を止める (FlightInput / FlightTouch が MenuOpen を見る)。戦い自体は止まらない
internal static class FlightGear
{
    private static GameObject _gear;
    private static PassiveButton _button;
    private static OptionsMenuBehaviour _menu;
    private static bool _open, _shown;
    private static int _frame = -1;

    internal static void Opened(OptionsMenuBehaviour menu)
    {
        _menu = menu;
        _open = true;
        _frame = -1;
    }

    // 本編の設定画面が開いている。閉じている間は本編に触らない (毎フレーム読まれる)
    internal static bool MenuOpen
    {
        get
        {
            if (!_open) return false;
            int f = Time.frameCount;
            if (f == _frame) return true;
            _frame = f;
            return _open = _menu && _menu.IsOpen;
        }
    }

    // 毎フレーム (Arena.Tick)。映像と会議の間は出さない
    internal static void Tick()
    {
        bool want = !FilmKit.On && !Awaken.On && !MeetingHud.Instance;
        if (want && !_gear) Build();
        if (!_gear || want == _shown) return;
        _shown = want;
        _gear.SetActive(want);
    }

    private static void Build()
    {
        var hud = Vanilla.Hud;
        if (!hud || !hud.SettingsButton) return;
        _gear = Roles.FxRoot.CloneHud(hud.SettingsButton);
        if (!_gear) return;
        _gear.name = "MrpFlightGear";
        // 3D の間の Esc は席を離れるキーなので、キーの札は写さない
        var hint = _gear.transform.Find("MrpKeyHint");
        if (hint) Object.Destroy(hint.gameObject);
        _button = _gear.GetComponent<PassiveButton>();
        _gear.SetActive(true);
        _shown = true;
    }

    internal static void Press()
    {
        if (_shown && _button) _button.OnClick.Invoke();
    }

    // 歯車を押すクリックで弾を撃たないように (撃っている時だけ、隅にいるかを見てから本編に聞く)
    internal static bool Covers(float mx, float my, float w, float h)
    {
        if (!_shown || mx < w * 0.75f || my < h * 0.8f || !_button) return false;
        var over = PassiveButtonManager.Instance ? PassiveButtonManager.Instance.currentOver : null;
        return over && over.Pointer == _button.Pointer;
    }

    // 3D を出た時 (Arena.Exit)
    internal static void Reset()
    {
        if (_gear) Object.Destroy(_gear);
        _gear = null;
        _button = null;
        _shown = false;
    }

    internal static string Stat() => $"gear={(_shown ? 1 : 0)} menu={(MenuOpen ? 1 : 0)}";
}
