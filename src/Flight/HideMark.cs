using System;
using MoreRolesPlus.Fx;

namespace MoreRolesPlus.Flight;

// 船を探している間に会議が開いた時、化物の人が街に付けておく印。会議の間は探せないので、見回して次に照らす所を 1 つ決める。
// 会議が明けると、化物はひとりでに印の方へ向き直り (自分で向きを動かせばすぐ手に戻る)、最初の「照らす」は一番短い合図で目が開く。
// 印は自分の端末だけの物で、何も送らない。船の手がかりも足さない
internal static class HideMark
{
    private const float Near = 250f, Far = 1900f;            // 塔から印までの近さと遠さの限り
    private const float LockSec = 6f, Free = 0.25f, Gain = 4f; // 向き直りを続ける秒・これだけ自分で動かしたら手に戻す・向き直る強さ

    internal static bool Has { get; private set; }
    internal static float X { get; private set; }
    internal static float Z { get; private set; }
    internal static float Y => FlightCity.Ground + 60f;

    // 印の方へ向き直っている途中か / 印の方を向いているか (画面の案内が読む)
    internal static bool Turning => _steer && !Facing;
    internal static bool Facing { get; private set; }

    // 会議の間で、印を付けられるか (スマホのボタンもこの間だけ出す)
    internal static bool Open => Battle.LocalIsAbyss && Hide.Hidden && MeetingHud.Instance;

    private static bool _held = true, _meeting, _steer, _steerNew;
    private static float _steerEnd, _yaw0;

    internal static void Clear()
    {
        Has = _meeting = _steer = _steerNew = Facing = false;
        _held = true;
    }

    // 会議の間の毎フレーム (Hide.FlowerTick から)。yaw = 化物の向き
    internal static void TickMeeting(bool fire, float yaw)
    {
        // 会議が始まった時に押したままだった分は数えない
        if (!_meeting) { _meeting = true; _held = true; _steer = false; }
        if (fire && !_held) Put(yaw);
        _held = fire;
    }

    private static void Put(float yaw)
    {
        // 照準が空を指している時は、向いている方の街に付ける
        float x = MathF.Sin(yaw) * 900f, z = MathF.Cos(yaw) * 900f;
        if (Arena.AimGroundOk) { x = Arena.AimGroundX; z = Arena.AimGroundZ; }
        float r = MathF.Sqrt(x * x + z * z);
        if (r < 1f) return;
        float k = Math.Clamp(r, Near, Far) / r;
        X = x * k; Z = z * k;
        Has = true;
        Hearing.Self("casket_tap", 0.6f);
    }

    // 会議が明けた後の毎フレーム: 印の方へ向き直る。入力の左右だけを書き換える
    internal static void Steer(ref FlightNative.Input input, float yaw)
    {
        if (_meeting)
        {
            _meeting = false;
            _steer = _steerNew = Has;
            _steerEnd = UnityEngine.Time.time + LockSec;
        }
        float d = MathF.Atan2(X, Z) - yaw;
        Facing = Has && MathF.Cos(d) > 0.985f;
        if (!_steer) return;
        // 自分で動かしたかは、向き直り始めた時の手の位置と比べる (PC のマウスは真ん中に無いことがある)
        if (_steerNew) { _steerNew = false; _yaw0 = input.Yaw; }
        if (!Has || UnityEngine.Time.time > _steerEnd || MathF.Abs(input.Yaw - _yaw0) > Free) { _steer = false; return; }
        input.Yaw = Math.Clamp(MathF.Atan2(MathF.Sin(d), MathF.Cos(d)) * Gain, -1f, 1f);
    }

    // 印を付けてから最初に目を閉じた時・棟を崩した時: 役目を終える
    internal static void Spend() { Has = _steer = Facing = false; }

    // 確認用
    internal static string Stat() => $"mark has={Has} at={X:0},{Z:0} open={Open} steer={_steer}";

    // 会議の画面の代わりに出る 1 行 (BattleMeeting の「船内で会議中」の下)
    internal static string Line => new Text(Has ? "Hide.MarkSet" : FlightTouch.Wanted ? "Hide.MarkAskTouch" : "Hide.MarkAsk");
}
