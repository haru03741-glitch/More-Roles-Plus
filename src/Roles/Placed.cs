using System;
using System.Collections.Generic;

namespace MoreRolesPlus.Roles;

// 置いた物をいつまで残すか
internal enum PlacedStay : byte
{
    WithRole, // 置いた人のその役職が外れると消える (時戻しで役職ごと戻ると、また出る)
    Match,    // 置いた人の役職が替わっても、試合の終わりまで残る
}

// 役職がマップに置いた物 1 つ。いつ出していつ片付けるかは全部ここが決め、役職は出し方と片付け方だけを渡す:
//   Placed.Put(this, PlacedStay.WithRole, show: () => ..., hide: () => ...);
// 置いた知らせを受けた所 (全員の端末) で呼ぶ。端末ごとに同じ物を持つので、ホストが替わっても配り直さなくてよい。
//   置いた時            show
//   役職が外れた        WithRole なら hide・Match なら何もしない
//   役職ごと時を戻した  外れて隠れていた WithRole の物を show
//   置く前へ時を戻した  出ていれば hide、続けて undone (役職の側の数や一覧を戻す)
//   次の会議の終わり    wake (渡した時だけ・1 回だけ)。置いた人の役職が替わっていても呼ぶ
//   木戸が閉まった      at を渡した物が戸の向こうなら hide、続けて lost (役職の側の数や一覧を戻し、回数を返す)。渡さない物は残る
//   試合の終わり        一覧を空にする (場面の物はもう消えているので、Match の物の hide は呼ばない)
// 役職の数・ボタン・地図のピンのように役職と一緒に終わる物は Lifespan で片付ける
internal sealed class Placed
{
    private static readonly List<Placed> All = new();
    private static object _match;

    private readonly Assignable _role;
    private readonly PlacedStay _stay;
    private readonly Action _show, _hide, _undone;
    private Action _wake; // 起きるまでの間だけ持つ
    private bool _shown;

    private readonly UnityEngine.Vector2? _at;
    private readonly Action _lost;

    private Placed(Assignable role, PlacedStay stay, Action show, Action hide, Action wake, Action undone, UnityEngine.Vector2? at, Action lost)
    {
        _at = at;
        _lost = lost;
        _role = role;
        _stay = stay;
        _show = show;
        _hide = hide;
        _wake = wake;
        _undone = undone;
    }

    internal static void Put(Assignable role, PlacedStay stay, Action show, Action hide, Action wake = null, Action undone = null,
        UnityEngine.Vector2? at = null, Action lost = null)
    {
        Watch();
        var p = new Placed(role, stay, show, hide, wake, undone, at, lost);
        All.Add(p);
        Rewind.Undo(_ => p.Undo());
        p.Show();
    }

    // その役職が置いた物に、まだ起きていない物があるか
    internal static bool AnyAsleep(Assignable role)
    {
        foreach (var p in All) if (p._wake != null && p._role == role) return true;
        return false;
    }

    // 時戻しで同じ役職の実体が付け直された (役職の寿命は新しい物に替わっている)
    internal static void Reattached(Assignable role)
    {
        for (int i = 0; i < All.Count; i++)
            if (All[i]._role == role && All[i]._stay == PlacedStay.WithRole) All[i].Show();
    }

    private void Show()
    {
        if (_shown) return;
        _shown = true;
        Call(_show);
        if (_stay == PlacedStay.WithRole) _role.Lifespan.OnRelease(Hide);
    }

    private void Hide()
    {
        if (!_shown) return;
        _shown = false;
        Call(_hide);
    }

    private void Undo()
    {
        All.Remove(this);
        _wake = null;
        Hide();
        Call(_undone);
    }

    private static void SweepShut()
    {
        for (int i = All.Count - 1; i >= 0; i--)
        {
            var p = All[i];
            if (p._at is not { } at || !Maps.SkyGates.Shut(at.x, at.y)) continue;
            All.RemoveAt(i);
            p._wake = null;
            p.Hide();
            Call(p._lost);
        }
    }

    private static void Watch()
    {
        var match = RoleState.Match;
        if (ReferenceEquals(_match, match)) return;
        _match = match;
        Events<MeetingEndEvent>.Subscribe(_ => WakeAll(), match, owner: "Placed");
        Events<GatesShutEvent>.Subscribe(_ => SweepShut(), match, owner: "Placed");
        match.OnRelease(() => { All.Clear(); _match = null; });
    }

    private static void WakeAll()
    {
        for (int i = 0; i < All.Count; i++)
        {
            var wake = All[i]._wake;
            All[i]._wake = null;
            Call(wake);
        }
    }

    // 1 つの物の失敗で、ほかの物の後始末を止めない
    private static void Call(Action a)
    {
        try { a?.Invoke(); }
        catch (Exception e) { Plugin.Logger.LogError($"placed: {e}"); }
    }
}
