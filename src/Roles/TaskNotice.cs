using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// 本編のタスク一覧の上 (役職の説明のすぐ下) に足す知らせの行。本編のサボタージュの「〇〇を直せ」の行と同じ所に、同じ作り
// (一覧の中の ImportantTextTask) で並ぶので、本編が一覧を組み立てる時にそのまま出る (自前の板を描かない・毎フレームの処理を増やさない)。
// 使い手ごとに 1 つ作り、毎フレーム Set / Keep で出す・隠す。字が変わった時と出し入れの時だけ組み直す。並びは作った順。
internal sealed class TaskNotice
{
    // 3D の席の人の一覧の乗っ取り (FlightHijack) が、この行を本物のタスクの行と分けるための印 (TMP の link。見た目は変わらない)
    internal const string Mark = "<link=\"mrpn\">";
    private const int CheckEvery = 30; // 本編がタスクを配り直して行が外れていないかを見る間隔 (フレーム)

    private static readonly List<TaskNotice> Live = new();
    private static readonly StringBuilder Sb = new();
    private static ImportantTextTask _task;
    private static int _checkAt;

    private readonly string _hex;
    private bool _on;
    private string _text;

    public TaskNotice(Lifespan life, Color color)
    {
        _hex = Hex(color);
        Live.Add(this);
        life.OnRelease(() =>
        {
            Live.Remove(this);
            if (_on) Flush();
        });
    }

    // 字はそのままで、出すか隠すかだけ
    public void Keep(bool on)
    {
        if (on != _on)
        {
            _on = on;
            Flush();
            return;
        }
        if (on) Check();
    }

    // on = 出すか・text = 字 (改行で複数の行)
    public void Set(bool on, string text = null)
    {
        if (on == _on && (!on || text == _text))
        {
            if (on) Check();
            return;
        }
        _on = on;
        if (on) _text = text;
        Flush();
    }

    // 本編はタスクを配り直す時に一覧の物を全部壊すので、時々入っているかを見て入れ直す
    private static void Check()
    {
        int f = Time.frameCount;
        if (f < _checkAt) return;
        _checkAt = f + CheckEvery;
        var p = PlayerControl.LocalPlayer;
        if (!_task || p && p.myTasks != null && !p.myTasks.Contains(_task.Cast<PlayerTask>())) Flush();
    }

    // 本編がタスクを配り直す前: 一覧から外しておく (入れたままだと一緒に壊される)
    internal static void Detach(PlayerControl p)
    {
        if (_task && p && p.myTasks != null) p.myTasks.Remove(_task.Cast<PlayerTask>());
    }

    // 配り直した後・役職の説明を入れ直した後: 出ている行があれば入れ直す
    internal static void Reattach() => Flush();

    private static void Flush()
    {
        var p = PlayerControl.LocalPlayer;
        if (!p || p.myTasks == null) return;
        Sb.Clear();
        foreach (var n in Live)
        {
            if (!n._on || string.IsNullOrEmpty(n._text)) continue;
            foreach (var line in n._text.Split('\n'))
            {
                if (line.Length == 0) continue;
                if (Sb.Length > 0) Sb.Append('\n');
                Sb.Append(Mark).Append("<color=").Append(n._hex).Append('>').Append(line).Append("</color></link>");
            }
        }
        if (Sb.Length == 0)
        {
            if (_task) p.myTasks.Remove(_task.Cast<PlayerTask>());
            Redraw();
            return;
        }
        if (!_task)
        {
            var go = new GameObject("MrpTaskNotice");
            go.transform.SetParent(p.transform, false);
            _task = go.AddComponent<ImportantTextTask>();
        }
        _task.Text = Sb.ToString();
        var t = _task.Cast<PlayerTask>();
        if (!p.myTasks.Contains(t))
        {
            // 役職の説明の行があればその下 (本編のサボタージュの行と同じく一覧の頭の方)
            int at = p.myTasks.Count > 0 && RoleDisplay.IsTaskHeader(p.myTasks[0]) ? 1 : 0;
            p.myTasks.Insert(at, t);
        }
        Redraw();
    }

    // 本編に一覧をすぐ書き直させる
    private static void Redraw()
    {
        var hud = Vanilla.Hud;
        if (hud) hud.taskDirtyTimer = 1f;
    }

    private static string Hex(Color c)
    {
        static int B(float v) => (int)(Mathf.Clamp01(v) * 255f + 0.5f);
        return $"#{B(c.r):X2}{B(c.g):X2}{B(c.b):X2}";
    }
}
