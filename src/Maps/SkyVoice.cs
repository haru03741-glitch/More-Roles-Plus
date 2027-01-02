using System.Collections.Generic;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の船内放送。船が会議の画面に 1 行ずつ話す (字が順に出て、しばらく残って消える)。
// 続けて届いた言葉は順番に話す。モニターを開いている間は画面の下、閉じている間は会議の題名の所に出す
internal static class SkyVoice
{
    private const float PerLetter = 0.045f, HoldSec = 3.2f, FadeSec = 0.3f, InSec = 0.18f;
    private const float W = 6.3f, H = 0.46f;
    private const int MaxWait = 4;

    private static readonly List<(string Line, bool Bell)> Queue = new();
    private static GameObject _go;
    private static SpriteRenderer _plate, _edge;
    private static TextMeshPro _text, _name;
    private static float _t = -1f, _len;
    private static int _shown;
    private static bool _bell; // 今の言葉が、呼ぶ言葉か
    internal static string Last = "";
    internal static int Said;

    // bell = 呼び鈴を鳴らしてから話す (誰かを呼ぶ時など、目を向けてほしい物)
    internal static void Say(string line, bool bell = false)
    {
        if (string.IsNullOrEmpty(line) || !MeetingHud.Instance) return;
        if (Queue.Count >= MaxWait) Queue.RemoveAt(0);
        // 誰かを呼ぶ言葉は、ほかの言葉より先に話す
        int at = Queue.Count;
        while (bell && at > 0 && !Queue[at - 1].Bell) at--;
        Queue.Insert(at, (line, bell));
        if (bell && _t >= 0f && !_bell) _t = FxMath.Max(_t, InSec + _len + HoldSec);
    }

    internal static void Clear()
    {
        Queue.Clear();
        if (_go) Object.Destroy(_go);
        _go = null;
        _t = -1f;
    }

    private static bool Build(MeetingHud meeting)
    {
        var src = meeting.TimerText;
        if (!src) return false;
        _go = new GameObject("MrpSkyVoice") { layer = 5 };
        _go.transform.SetParent(meeting.transform.parent, false);
        _edge = SkyMonitor.Quad(_go.transform, "Edge", FxMath.Rgba(0.82f, 0.62f, 0.27f, 1f), W + 0.05f, H + 0.05f, 0.02f);
        _plate = SkyMonitor.Quad(_go.transform, "Plate", FxMath.Rgba(0.1f, 0.06f, 0.06f, 1f), W, H, 0.01f);
        _name = FlightHud.Label(src, _go.transform, FxMath.V3(-W * 0.5f + 0.62f, 0f, -0.01f), 1.1f, H, 1.15f, TextAlignmentOptions.Center);
        _name.text = new Text("Sky.Voice.Name").ToString();
        _name.color = FxMath.Rgba(0.95f, 0.78f, 0.42f);
        _text = FlightHud.Label(src, _go.transform, FxMath.V3(0.6f, 0f, -0.01f), W - 1.4f, H, 1.55f, TextAlignmentOptions.Left);
        _text.enableAutoSizing = true;
        _text.fontSizeMin = 0.9f;
        _text.fontSizeMax = 1.55f;
        _text.enableWordWrapping = true;
        return true;
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (_t < 0f && Queue.Count == 0) return;
        var hud = MeetingHud.Instance;
        if (!hud) { Clear(); return; }
        if (_t < 0f)
        {
            if (!_go && !Build(hud)) { Queue.Clear(); return; }
            var (line, bell) = Queue[0];
            Queue.RemoveAt(0);
            Last = line;
            _bell = bell;
            Said++;
            _text.text = line;
            _text.maxVisibleCharacters = _shown = 0;
            _len = line.Length * PerLetter;
            _t = 0f;
            _go.SetActive(true);
            if (bell) PortSound.Play("ath_gk_beru", null, 0.3f);
        }
        _t += Time.unscaledDeltaTime;
        float end = InSec + _len + HoldSec;
        if (Queue.Count > 0) end -= HoldSec * 0.5f; // 次が待っている時は早めに替わる
        if (_t >= end + FadeSec) { _t = -1f; if (_go) _go.SetActive(false); return; }
        if (!_go) { _t = -1f; return; }
        var chat = Vanilla.Chat;
        bool hide = chat && chat.IsOpenOrOpening;
        float a = hide ? 0f : FxMath.Min(FxMath.Clamp01(_t / InSec), FxMath.Clamp01((end + FadeSec - _t) / FadeSec));
        var at = SkyMonitor.IsOpen ? SkyMonitor.VoiceAt : FxMath.V3(-1.1f, 2.18f, -22f);
        float drop = (1f - FxMath.Clamp01(_t / InSec)) * 0.12f;
        _go.transform.localPosition = FxMath.V3(at.x, at.y - drop, at.z);
        _plate.color = FxMath.Rgba(0.1f, 0.06f, 0.06f, 0.94f * a);
        _edge.color = FxMath.Rgba(0.82f, 0.62f, 0.27f, a);
        _text.alpha = _name.alpha = a;
        int n = (int)((_t - InSec) / PerLetter);
        if (n < 0) n = 0;
        if (n != _shown && n <= Last.Length + 1) _text.maxVisibleCharacters = _shown = n;
    }
}
