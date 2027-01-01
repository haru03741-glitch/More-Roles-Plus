using System;
using System.Diagnostics;
using System.Globalization;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Bridge;

// 自前の画面の部品 (src/UI) の確認用コマンド
internal static class UiCommands
{
    private static ScrollView _view;
    private static int _clicks;

    public static void Register()
    {
        TestBridge.Register("tree", "<名前> [深さ=3] 名前の GameObject (最初に見つかった物) の子の一覧と位置 (画面の割合)", (args, reply) =>
        {
            var a = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) { reply("ERR tree <名前> [深さ]"); return; }
            int depth = a.Length > 1 && int.TryParse(a[1], out int d) ? d : 3;
            a[0] = a[0].Replace('+', ' '); // 空白のある名前は + で
            var go = GameObject.Find(a[0]);
            if (!go)
                foreach (var t in UnityEngine.Object.FindObjectsOfType<Transform>())
                    if (t.name == a[0]) { go = t.gameObject; break; }
            if (!go) { reply($"ERR tree {a[0]} not found"); return; }
            var cam = Camera.main;
            void Walk(Transform t, int lv)
            {
                var vp = cam ? cam.WorldToViewportPoint(t.position) : Vector3.zero;
                string comps = "";
                foreach (var c in t.GetComponents<Component>()) if (c && c is not Transform) comps += c.GetIl2CppType().Name + ",";
                var sr = t.GetComponent<SpriteRenderer>();
                if (sr) comps += $"order={sr.sortingOrder}{(sr.enabled ? "" : "(disabled)")} sprite={(sr.sprite ? sr.sprite.name : "-")},";
                reply($"TREE {new string(' ', lv * 2)}{t.name} {(t.gameObject.activeInHierarchy ? "" : "(off) ")}vp=({vp.x:0.000},{vp.y:0.000}) z={t.position.z * 1000f:0.00}/1000 [{comps.TrimEnd(',')}]");
                if (lv >= depth) return;
                for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), lv + 1);
            }
            Walk(go.transform, 0);
            reply("OK tree");
        });

        TestBridge.Register("uibtn", "<字> [n] 自前の画面のボタンを字で探して n 番目 (上から) を押す (窓が開いていれば窓の中だけ)", (args, reply) =>
        {
            var a = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) { reply("ERR uibtn <字> [n]"); return; }
            int n = a.Length > 1 && int.TryParse(a[1], out int v) ? v : 0;
            var found = Buttons(a[0]);
            if (n < 0 || n >= found.Count) { reply($"ERR uibtn {a[0]} {n}/{found.Count}"); return; }
            found[n].OnClick.Invoke();
            reply($"OK uibtn {a[0]} {n}/{found.Count}");
        });

        TestBridge.Register("watch", "[<番号> | self | next | duel | floor] 幽霊の観戦: 状態 / その人を見る / 自分に戻る / 次の人のボタン / 戦いを見るのボタン (人が押したのと同じ道)", (args, reply) =>
        {
            var a = args.Trim();
            if (a == "next" || a == "duel" || a == "floor")
            {
                var b = a == "next" ? Roles.Watch.NextButton : a == "floor" ? Roles.Watch.FloorPress : Roles.Watch.DuelButton;
                if (b == null) { reply("ERR watch: no button (not a ghost?)"); return; }
                b.Press(KeyCode.None);
            }
            else if (a == "self") Roles.Watch.SetTarget(255);
            else if (byte.TryParse(a, out byte id)) Roles.Watch.SetTarget(id);
            reply(Roles.Watch.Describe());
        });

        TestBridge.Register("tip","[<n> | out <n> | click <n>] 項目の説明の「?」の n 番目に当てる・外す・押す (画面に出ている物を上から数える)", (args, reply) =>
        {
            var a = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string op = a.Length > 0 && !int.TryParse(a[0], out _) ? a[0] : "over";
            int n = int.TryParse(a.Length > 0 ? a[^1] : "0", out int v) ? v : 0;
            var found = Buttons("?");
            if (n < 0 || n >= found.Count) { reply($"ERR tip {n}/{found.Count}"); return; }
            if (op == "out") found[n].OnMouseOut.Invoke();
            else if (op == "click") found[n].OnClick.Invoke();
            else found[n].OnMouseOver.Invoke();
            var tip = GameObject.Find("Tooltip");
            reply($"OK tip {op} {n}/{found.Count} shown={(tip ? tip.transform.position.ToString() : "-")}");
        });

        TestBridge.Register("uiwin", "[open <カード数> | rebuild <カード数> | scroll <0〜1> | close | info] 部品の試作の窓 (カードの縦並び・スクロール欄)。作るのにかかった ms を返す", (args, reply) =>
        {
            var a = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string op = a.Length > 0 ? a[0] : "info";
            int n = a.Length > 1 && int.TryParse(a[1], out int v) ? v : 20;
            switch (op)
            {
                case "open":
                {
                    var sw = Stopwatch.StartNew();
                    var w = UiWindow.Open("Test", new Vector2(8f, 4.6f), () => _view = null);
                    if (w == null) { reply("ERR uiwin not ready " + UiAssets.Diag()); return; }
                    _view = new ScrollView(new Vector2(5f, 3.6f), Cards(n)) { Tag = "uiwin" };
                    var body = new Stack(false,
                        new Label("部品の試作", 2.4f) { Bold = true, MenuFont = true, Color = new Color(1f, 0.85f, 0.3f) },
                        new Stack(true, _view, new Label("右の欄", 1.6f) { Width = 2.4f }) { Gap = 0.2f })
                    { Gap = 0.1f };
                    w.Body.Set(body);
                    reply($"OK uiwin open ms={sw.Elapsed.TotalMilliseconds:0.0} slots={UiActions.Census()}");
                    return;
                }
                case "rebuild":
                {
                    if (_view == null) { reply("ERR uiwin not open"); return; }
                    var sw = Stopwatch.StartNew();
                    _view.SetContent(Cards(n));
                    reply($"OK uiwin rebuild ms={sw.Elapsed.TotalMilliseconds:0.0} slots={UiActions.Census()}");
                    return;
                }
                case "scroll":
                {
                    if (_view?.Scroller == null) { reply("ERR uiwin not open"); return; }
                    float p = a.Length > 1 && float.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 1f;
                    _view.Scroller.ScrollPercentY(p);
                    reply($"OK uiwin scroll y={_view.Scroller.Inner.localPosition.y:0.00}");
                    return;
                }
                case "stencil":
                {
                    float id = a.Length > 1 && float.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float f1) ? f1 : 1f;
                    float comp = a.Length > 2 && float.TryParse(a[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float f2) ? f2 : 4f;
                    reply("OK uiwin stencil " + UiAssets.DebugStencil(id, comp));
                    return;
                }
                case "click":
                case "hover":
                {
                    if (_view?.Inner == null || !_view.Inner.Alive) { reply("ERR uiwin not open"); return; }
                    var bs = _view.Inner.Root.GetComponentsInChildren<PassiveButton>();
                    if (n < 0 || n >= bs.Length) { reply($"ERR uiwin {op} {n}/{bs.Length}"); return; }
                    if (op == "click") bs[n].OnClick.Invoke();
                    else bs[n].OnMouseOver.Invoke();
                    var back = bs[n].transform.Find("Back")?.GetComponent<SpriteRenderer>();
                    reply($"OK uiwin {op} {n} clicks={_clicks} back={(back ? back.color.ToString() : "-")}");
                    return;
                }
                case "close":
                    UiWindow.Current?.Close();
                    reply($"OK uiwin close slots={UiActions.Census()}");
                    return;
                default:
                    reply($"OK uiwin {UiAssets.Diag()} open={UiWindow.IsOpen} clicks={_clicks} slots={UiActions.Census()}");
                    return;
            }
        });
    }

    // 字が text のボタン (有効な物だけ・上から順)。窓が開いている間は窓の中の物だけ (奥の物は本物のマウスでは当たらない)
    private static System.Collections.Generic.List<PassiveButton> Buttons(string text)
    {
        var found = new System.Collections.Generic.List<PassiveButton>();
        foreach (var b in UnityEngine.Object.FindObjectsOfType<PassiveButton>())
        {
            if (!b || !b.isActiveAndEnabled) continue;
            var t = b.GetComponentInChildren<TMPro.TextMeshPro>();
            if (!t || t.text != text) continue;
            if (UiWindow.IsOpen && !InWindow(b.transform)) continue;
            found.Add(b);
        }
        found.Sort((x, y) => y.transform.position.y.CompareTo(x.transform.position.y));
        return found;
    }

    private static bool InWindow(Transform t)
    {
        for (var p = t; p; p = p.parent)
        {
            var g = p.GetComponent<UnityEngine.Rendering.SortingGroup>();
            if (g && g.sortingOrder >= 500) return true;
        }
        return false;
    }

    private static Widget Cards(int n)
    {
        var col = new Stack(false) { Gap = 0.08f, Width = 4.8f };
        for (int i = 0; i < n; i++)
        {
            int k = i;
            var c = i % 3 == 0 ? new Color(0.45f, 0.45f, 0.45f) : i % 3 == 1 ? Color.white : new Color(1f, 0.85f, 0.2f);
            col.Add(new Button(new Stack(false,
                    new Label($"カード {i + 1}", 2.0f) { Bold = true, MenuFont = true, Color = new Color(0.4f, 0.85f, 1f) },
                    new Label("説明の1行目。長い時は折り返してカードが高くなるかを見るための文です。", 1.2f) { Width = 4.4f }) { Gap = 0.02f, Width = 4.5f },
                () => { _clicks++; Plugin.Logger.LogInfo($"uiwin click {k}"); })
            { Size = new Vector2(4.8f, 0f), Color = c, MinSize = new Vector2(4.8f, 0.5f) });
        }
        return col;
    }
}
