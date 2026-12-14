using MoreRolesPlus.Roles;
using MoreRolesPlus.Rules;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物を落とした直後の会議。3D に残った 2 人が晴れていく空を見終えたころに、落とした操縦者の名前で緊急会議を開く
//   (生贄が戻り、誰が化物だったかを皆が話せる所。ボタンの回数は使わない)
// 待っている間にほかの会議が開いたら、それで済んだことにする。戦いの間の会議の途中で落とした時は、閉じるのを待ってから開く。
// 予定は全員の端末が持ち、開くのはその時のホストだけ (途中でホストが替わっても開く)
internal static class BattleAftermath
{
    private const double Breath = 0.8; // 2D へ戻ってから会議までの間
    private static double _at = -1;
    private static byte _caller = 255;
    private static bool _during;       // 落とした時に戦いの間の会議が続いていた
    internal static string Last = "-"; // 確認用

    // 会議の無い試合では開かない
    internal static bool Wanted => !GameRules.NoMeetings && !SuddenDeath.Active;

    internal static void Plan(int pilot, double wait)
    {
        _caller = pilot < 0 ? (byte)255 : (byte)pilot;
        _during = MeetingHud.Instance;
        _at = FlightWire.Mono() + wait + Breath;
        Last = "planned";
    }

    internal static void Cancel(string why)
    {
        if (_at < 0) return;
        _at = -1;
        Last = why;
        Plugin.Logger.LogInfo($"battle aftermath: {why}");
    }

    internal static void Tick()
    {
        if (_at < 0) return;
        if (!ShipStatus.Instance || Battle.Active) { Cancel("gone"); return; }
        double now = FlightWire.Mono();
        if (MeetingHud.Instance || ExileController.Instance)
        {
            if (!_during) { Cancel("other meeting"); return; }
            _at = System.Math.Max(_at, now + 1.5);
            return;
        }
        _during = false;
        if (now < _at) return;
        var c = AmongUsClient.Instance;
        // ホスト以外は、会議が届くまで少し待ってから予定を下ろす (その間にホストが替わったら自分が開く)
        if (!c || !c.AmHost) { if (now > _at + 5.0) Cancel("not host"); return; }
        if (!Wanted || GameEnd.Decided) { Cancel("no meeting"); return; }
        var by = PortKit.ById(_caller);
        if (!PortKit.Alive(by)) by = PlayerControl.LocalPlayer;
        if (!PortKit.Alive(by))
            foreach (var p in PlayerControl.AllPlayerControls)
                if (PortKit.Alive(p)) { by = p; break; }
        _at = -1;
        if (!by) return;
        Last = $"called by {by.PlayerId}";
        Plugin.Logger.LogInfo($"battle aftermath: meeting {Last}");
        MeetingRoomManager.Instance.AssignSelf(by, null);
        var hud = Vanilla.Hud;
        if (hud) hud.OpenMeetingRoom(by);
        by.RpcStartMeeting(null);
    }
}
