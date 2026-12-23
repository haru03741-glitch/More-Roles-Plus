using System;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace MoreRolesPlus.Boot;

// CPU とメモリを軽くする (PC だけ)。
// ・ほかの窓を見ている時はフレームの数を 30 に落とす (窓に戻ると元に戻る。ゲームの進み・通信はそのまま)
// ・読み込みの時に触っただけで使っていないメモリを Windows へ返す (Discord などと同じやり方)。
//   返した分が後でいる時は Windows がすぐ戻すので、試合中は避け、止まっても困らない時だけ:
//   起動してメニューが落ち着いた時 / 試合が終わってロビーやメニューに戻った時 / 窓を裏に回して 30 秒 (試合の外)
internal static class Lightweight
{
    public const int Cap = 30;
    internal static ConfigEntry<bool> SaveCpu, TrimMemory;

    private static int _saved = -1;
    internal static bool Capped => _saved >= 0; // 裏の窓なので 30fps に落としている間
    private static float _dueAt = -1, _unfocusedSince = -1;
    private static bool _wasInMatch, _bootTrimmed, _bgTrimmed;

    private static bool InMatch => AmongUsClient.Instance && AmongUsClient.Instance.IsGameStarted;

    private static void Tick()
    {
        if (OperatingSystem.IsAndroid()) return;
        bool focused = Zoom.GameWindowInFront();
        float now = Time.realtimeSinceStartup;

        // 裏では 30fps
        bool want = SaveCpu != null && SaveCpu.Value && !focused;
        if (want && _saved < 0)
        {
            int cur = Application.targetFrameRate;
            if (cur <= 0 || cur > Cap) { _saved = cur; Application.targetFrameRate = Cap; }
        }
        else if (!want && _saved >= 0)
        {
            if (Application.targetFrameRate == Cap) Application.targetFrameRate = _saved;
            _saved = -1;
        }

        // 使っていないメモリを返す
        if (TrimMemory == null || !TrimMemory.Value) return;
        bool inMatch = InMatch;
        if (!_bootTrimmed && now > 20f && !inMatch) { _bootTrimmed = true; Schedule(now, 0); }
        if (_wasInMatch && !inMatch) Schedule(now, 8f);
        _wasInMatch = inMatch;
        if (focused) { _unfocusedSince = -1; _bgTrimmed = false; }
        else
        {
            if (_unfocusedSince < 0) _unfocusedSince = now;
            if (!_bgTrimmed && now - _unfocusedSince > 30f && !inMatch) { _bgTrimmed = true; Schedule(now, 0); }
        }
        if (_dueAt < 0 || now < _dueAt) return;
        _dueAt = -1;
        if (inMatch) return;
        Trim();
    }

    private static void Schedule(float now, float delay)
    {
        float at = now + delay;
        if (_dueAt < 0 || at < _dueAt) _dueAt = at;
    }

    internal static void Trim()
    {
        if (OperatingSystem.IsAndroid()) return;
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, false, true);
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch { }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr h);

    [HarmonyPatch(typeof(ModManager), nameof(ModManager.LateUpdate))]
    private static class DrivePatch
    {
        private static void Postfix()
        {
            try { Tick(); } catch { }
        }
    }
}
