using System.Collections.Generic;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 試合の途中で船をスケルドへ替えている間、元のマップの上に残っている物 (死体・役職が置いた物の絵) を隠す。
// 元のマップの船は隠れるが、船の子でない物はそのままの座標に残り、スケルドの同じ座標に見えて、通報したり触れたりできてしまう。
// - 替えた船が届いた時: 船の子でない物を隠す。
// - 元の船へ戻した時: 隠した物を出す。替えている間に会議があれば、その会議で消えるはずだった死体は出さない。
//   替えている間に出た死体は、スケルドと一緒に消す (元のマップの同じ座標には何も無い)。
// 置いた物の働き (爆発で壊れる・触れる・聞く) は、持ち主の役職が ShipSwap.Active を見て止める
internal static class HomeThings
{
    private static readonly List<GameObject> Hidden = new();
    private static readonly List<GameObject> Bodies = new();
    private static bool _away, _met;

    internal static void Leave()
    {
        Drop();
        _away = true;
        foreach (var b in Object.FindObjectsOfType<DeadBody>())
        {
            if (!b) continue;
            b.gameObject.SetActive(false);
            Bodies.Add(b.gameObject);
        }
        foreach (var t in FxRoot.WorldObjs)
        {
            if (!t || t.parent) continue; // 船の子は船ごと隠れている・人の子は人と一緒に動く
            var go = t.gameObject;
            if (!go.activeSelf) continue;
            go.SetActive(false);
            Hidden.Add(go);
        }
        if (Bodies.Count + Hidden.Count > 0) Plugin.Logger.LogInfo($"[HomeThings] hidden bodies={Bodies.Count} things={Hidden.Count}");
    }

    // FixedUpdate (ShipSwap から)
    internal static void Tick()
    {
        if (_away && !_met && MeetingHud.Instance) _met = true;
    }

    internal static void Back()
    {
        if (!_away) return;
        int gone = 0;
        foreach (var b in Object.FindObjectsOfType<DeadBody>())
        {
            if (!b) continue;
            PortKit.RemoveBody(b);
            gone++;
        }
        foreach (var go in Bodies)
        {
            if (!go) continue;
            if (_met) Object.Destroy(go);
            else go.SetActive(true);
        }
        foreach (var go in Hidden) if (go) go.SetActive(true);
        if (gone + Bodies.Count + Hidden.Count > 0) Plugin.Logger.LogInfo($"[HomeThings] back bodies={Bodies.Count} met={_met} left behind={gone} things={Hidden.Count}");
        Drop();
    }

    // 替えたまま試合が終わった (物は場面ごと消える)
    internal static void Drop()
    {
        Bodies.Clear();
        Hidden.Clear();
        _away = _met = false;
    }
}
