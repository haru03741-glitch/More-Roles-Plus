using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船の動く絵 (湯・はずみ車・湯気・星空・停電の灯り・ベントのふた) が使う時計。
// ふだんは試合の時間どおりに進み、時戻しの逆再生の間は、戻している時刻に合わせて逆へ進む。
// 戻し終わると、戻した所からまた前へ進む
internal static class SkyClock
{
    private const float Start = 1000f; // 逆へ進んでも負にならないよう、余裕を持って始める

    private static float _now = Start, _from;
    private static long _fromMs;

    internal static float Now => _now;
    internal static bool Back { get; private set; }

    internal static void Begin(GameObject root)
    {
        _now = Start;
        Back = false;
        RewindPlayback.AddClock(root, Seek, End);
    }

    // 試合の外で絵だけを見せる時 (時戻しには載せない)
    internal static void Show()
    {
        _now = Start;
        Back = false;
    }

    // Athanasios.Tick から (FixedUpdate)
    internal static void Tick() => Tick(Time.fixedDeltaTime);

    internal static void Tick(float dt)
    {
        if (!Back) _now += dt;
    }

    private static void Seek(long at)
    {
        if (!Back)
        {
            Back = true;
            _fromMs = at;
            _from = _now;
        }
        _now = _from + (at - _fromMs) / 1000f;
    }

    private static void End() => Back = false;
}
