using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 映像を 2 本続けて流す進行役。1 本目の終わりで画面を暗くし、暗いコマが出ている間に場面を入れ替えて、2 本目を明けながら流す。
// 場面の入れ替え (宇宙 → 街など) は 1 フレーム引っ掛かるので、暗いコマの裏に隠す。
// 2 本目の終わりも同じように暗くし、暗いコマの次のフレームで done を呼ぶ (3D を出て船内へ戻る、など)。
internal static class FlightCineChain
{
    private const float FadeOut = 0.15f, FadeIn = 0.4f, EndFade = 0.5f;
    private static byte[] _second;
    private static Func<bool> _swap;
    private static Action _done;
    // 0 = 流していない / 1 = 1 本目 / 2 = 暗いコマを出した (次のフレームで入れ替える) / 3 = 2 本目 (頭は明け・終わりは暗く) / 4 = 暗いコマを出した (次のフレームで done)
    private static int _phase;
    private static float _len, _fade, _exposure, _sent;
    internal static bool On => _phase != 0;

    // first を今の場面で流し、終わったら swap で場面を入れ替えて second を流す。done は second が終わって暗くなった後に 1 回 (無ければ暗くせずに操作へ返す)
    internal static bool Start(byte[] first, byte[] second, Func<bool> swap, Action done = null)
    {
        Stop();
        if (!Arena.Active || !FlightCine.Load(first)) return false;
        if (FlightCine.Ctl(1, 0f) < 0f) { FlightCine.Ctl(0, 0f); return false; }
        _second = second;
        _swap = swap;
        _done = done;
        _len = FlightCine.Length;
        _exposure = _sent = FlightPost.Exposure;
        _phase = 1;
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
    }

    private static void Dim(float k)
    {
        float e = _exposure * k;
        if (e == _sent) return;
        _sent = e;
        FlightPost.Exposure = e;
        FlightPost.ApplyLook();
    }

    // 毎フレーム (Arena.Tick の後)
    internal static void Tick()
    {
        if (_phase == 0) return;
        if (!Arena.Active) { Stop(); return; }
        if (_phase == 1)
        {
            float t = FlightCine.On ? FlightCine.Ctl(-1, 0f) : -1f;
            float left = t < 0f ? 0f : _len - t;
            // 最後のコマの手前で暗くし切る (流れ終わると操作のカメラへ戻るので、その前に)
            if (left > 0.04f) { Dim(Math.Clamp(left / FadeOut, 0f, 1f)); return; }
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
            if (!ok || !Arena.Active || !FlightCine.Load(second) || FlightCine.Ctl(1, 0f) < 0f) { Stop(); return; }
            _fade = 0f;
            _len = FlightCine.Length;
            _phase = 3;
            return;
        }
        if (_phase == 3)
        {
            _fade += Time.unscaledDeltaTime;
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
        done?.Invoke();
    }
}
