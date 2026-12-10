using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 映像を 2 本続けて流す進行役。1 本目の終わりで画面を暗くし、暗いコマが出ている間に場面を入れ替えて、2 本目を明けながら流す。
// 場面の入れ替え (宇宙 → 街など) は 1 フレーム引っ掛かるので、暗いコマの裏に隠す。
internal static class FlightCineChain
{
    private const float FadeOut = 0.15f, FadeIn = 0.4f;
    private static byte[] _second;
    private static Func<bool> _swap;
    // 0 = 流していない / 1 = 1 本目 / 2 = 暗いコマを出した (次のフレームで入れ替える) / 3 = 2 本目の明け
    private static int _phase;
    private static float _len, _fade, _exposure, _sent;
    internal static bool On => _phase != 0;

    // first を今の場面で流し、終わったら swap で場面を入れ替えて second を流す
    internal static bool Start(byte[] first, byte[] second, Func<bool> swap)
    {
        Stop();
        if (!Arena.Active || !FlightCine.Load(first) || FlightCine.Ctl(1, 0f) < 0f) return false;
        _second = second;
        _swap = swap;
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
            if (swap == null || !swap() || !Arena.Active || !FlightCine.Load(second) || FlightCine.Ctl(1, 0f) < 0f) { Stop(); return; }
            _fade = 0f;
            _phase = 3;
            return;
        }
        _fade += Time.unscaledDeltaTime;
        Dim(Math.Clamp(_fade / FadeIn, 0f, 1f));
        if (_fade >= FadeIn) Stop();
    }
}
