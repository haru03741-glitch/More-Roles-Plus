using System;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 映像を 2 本続けて流す進行役。1 本目の終わりで画面を暗くし、暗いコマが出ている間に場面を入れ替えて、2 本目を明けながら流す。
// 場面の入れ替え (宇宙 → 街など) は 1 フレーム引っ掛かるので、暗いコマの裏に隠す。
// 2 本目の終わりも同じように暗くし、暗いコマの次のフレームで done を呼ぶ (3D を出て船内へ戻る、など)。
// done の後は、戻った先の画面を黒い板で覆ってから明ける (暗いコマからいきなり船内が出ないように)。
internal static class FlightCineChain
{
    private const float FadeOut = 0.15f, FadeIn = 0.4f, EndFade = 0.5f, BackHold = 0.12f, BackFade = 0.6f;
    private static byte[] _second;
    private static Func<bool> _swap;
    private static Action _done;
    // 0 = 流していない / 1 = 1 本目 / 2 = 暗いコマを出した (次のフレームで入れ替える) / 3 = 2 本目 (頭は明け・終わりは暗く) / 4 = 暗いコマを出した (次のフレームで done)
    private static int _phase;
    private static float _len, _fade, _exposure, _sent;
    private static float _from2, _end2, _openFor, _openT; // 2 本目を流し始める秒・終える秒 (0 = 終わりまで)・1 本目の頭の明け
    // 戻った先を覆う黒い板 (3D の外なので、3D の露出では暗くできない)
    private static GameObject _veil;
    private static SpriteRenderer _veilR;
    private static Sprite _black;
    private static float _veilT;
    private static bool _veilOn;
    internal static bool On => _phase != 0;

    // first を今の場面で流し、終わったら swap で場面を入れ替えて second を流す。done は second が終わって暗くなった後に 1 回 (無ければ暗くせずに操作へ返す)
    // firstEnd / secondFrom / secondEnd = 表の途中で切る・途中から流す (0 = 頭から終わりまで)。fadeIn = 1 本目の頭を暗い所から明ける秒
    internal static bool Start(byte[] first, byte[] second, Func<bool> swap, Action done = null, float firstEnd = 0f, float secondFrom = 0f, float secondEnd = 0f, float fadeIn = 0f)
    {
        Stop();
        if (!Arena.Active || !FlightCine.Load(first)) return false;
        if (FlightCine.Ctl(1, 0f) < 0f) { FlightCine.Ctl(0, 0f); return false; }
        _second = second;
        _swap = swap;
        _done = done;
        _len = firstEnd > 0f ? Math.Min(firstEnd, FlightCine.Length) : FlightCine.Length;
        _from2 = secondFrom;
        _end2 = secondEnd;
        _openFor = fadeIn;
        _openT = 0f;
        _exposure = _sent = FlightPost.Exposure;
        _phase = 1;
        if (fadeIn > 0f) Dim(0f);
        return true;
    }

    // 1 本だけ流す: 暗い所から明け、終わりで暗くなってから done を 1 回呼ぶ
    internal static bool One(byte[] table, Action done)
    {
        Stop();
        if (!Arena.Active || !FlightCine.Load(table)) return false;
        if (FlightCine.Ctl(1, 0f) < 0f) { FlightCine.Ctl(0, 0f); return false; }
        _done = done;
        _len = FlightCine.Length;
        _fade = 0f;
        _exposure = _sent = FlightPost.Exposure;
        _phase = 3;
        Dim(0f);
        return true;
    }

    internal static void Stop()
    {
        if (_phase == 0) return;
        _phase = 0;
        _second = null;
        _swap = null;
        _done = null;
        Dim(1f);
        // 映像が先に終わっていたら、持っていた無音を操縦の音へ返す
        if (!FlightCine.On) FlightSound.CineEngine = -1f;
    }

    private static void Dim(float k)
    {
        float e = _exposure * k;
        if (e == _sent) return;
        _sent = e;
        FlightPost.Exposure = e;
        FlightPost.ApplyLook();
    }

    private static void VeilBegin()
    {
        VeilEnd();
        _veil = FxRoot.NewHud("MrpCineVeil", 5);
        if (!_veil) return;
        _veil.transform.localPosition = FxMath.V3(0f, 0f, -80f);
        _veilR = _veil.AddComponent<SpriteRenderer>();
        if (!_black) _black = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpCineBlack");
        _veilR.sprite = _black;
        _veilR.sortingOrder = 600;
        _veilR.color = FxMath.Rgba(0f, 0f, 0f, 1f);
        // HUD のカメラの縦の半分は 3。少し大きめに覆う
        float aspect = Screen.height > 0 ? Screen.width / (float)Screen.height : 16f / 9f;
        var b = _black.bounds.size;
        _veil.transform.localScale = FxMath.V3(6.4f * aspect / b.x, 6.4f / b.y, 1f);
        _veilT = 0f;
        _veilOn = true;
    }

    private static void VeilEnd()
    {
        if (_veil) UnityEngine.Object.Destroy(_veil);
        _veil = null;
        _veilR = null;
        _veilOn = false;
    }

    // 毎フレーム (Arena.Tick の後)
    internal static void Tick()
    {
        if (_veilOn)
        {
            // 戻る時の片付けで 1 フレームが長くなっても、明けを飛ばさない
            _veilT += Math.Min(Time.unscaledDeltaTime, 0.05f);
            float k = Math.Clamp((_veilT - BackHold) / BackFade, 0f, 1f);
            // 板は HUD の子なので、ロビーへ戻るなどで先に消えていることがある
            if (k >= 1f || !_veilR) VeilEnd();
            else _veilR.color = FxMath.Rgba(0f, 0f, 0f, 1f - k * k * (3f - 2f * k));
        }
        if (_phase == 0) return;
        if (!Arena.Active) { Stop(); return; }
        if (_phase == 1)
        {
            float t = FlightCine.On ? FlightCine.Ctl(-1, 0f) : -1f;
            float left = t < 0f ? 0f : _len - t;
            // 最後のコマの手前で暗くし切る (流れ終わると操作のカメラへ戻るので、その前に)
            if (left > 0.04f)
            {
                if (_openT < _openFor) _openT += Math.Min(Time.unscaledDeltaTime, 0.05f);
                float lit = _openFor > 0f ? Math.Clamp(_openT / _openFor, 0f, 1f) : 1f;
                Dim(Math.Min(lit, Math.Clamp(left / FadeOut, 0f, 1f)));
                return;
            }
            Dim(0f);
            _phase = 2;
            return;
        }
        if (_phase == 2)
        {
            byte[] second = _second;
            Func<bool> swap = _swap;
            FlightCine.Ctl(0, 0f);
            // 入れ替えが途中で落ちても、暗いまま毎フレーム入れ替えをやり直さない
            bool ok = false;
            try { ok = swap != null && swap(); }
            catch (Exception e) { Plugin.Logger.LogError($"flight cine chain: {e}"); }
            if (!ok || !Arena.Active || !FlightCine.Load(second) || FlightCine.Ctl(1, _from2) < 0f) { Stop(); return; }
            _fade = 0f;
            _len = _end2 > 0f ? Math.Min(_end2, FlightCine.Length) : FlightCine.Length;
            _phase = 3;
            return;
        }
        if (_phase == 3)
        {
            _fade += Math.Min(Time.unscaledDeltaTime, 0.05f);
            float open = Math.Clamp(_fade / FadeIn, 0f, 1f);
            if (_done == null)
            {
                Dim(open);
                if (_fade >= FadeIn) Stop();
                return;
            }
            float t = FlightCine.On ? FlightCine.Ctl(-1, 0f) : -1f;
            float left = t < 0f ? 0f : _len - t;
            if (left > 0.04f) { Dim(Math.Min(open, Math.Clamp(left / EndFade, 0f, 1f))); return; }
            Dim(0f);
            _phase = 4;
            return;
        }
        // 暗いコマが出た後: 映像を片付けて明るさを戻してから、呼んだ側へ返す
        Action done = _done;
        FlightCine.Ctl(0, 0f);
        Stop();
        VeilBegin();
        try { done?.Invoke(); }
        catch (Exception e) { Plugin.Logger.LogError($"flight cine chain done: {e}"); }
    }
}
