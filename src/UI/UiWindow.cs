// Based on https://github.com/Dolly1016/Nebula-Public NebulaPluginNova/Modules/MetaScreen.cs (GPL-3.0)
using System;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.UI;

// 画面の真ん中に出す窓。後ろに暗い幕を敷き、幕は画面全体の押下を受け止める (下の HUD やロビーへ押しが抜けない)。
// 幕を押すか × で閉じる。中身は Body (UiScreen) で作り直す。同時に開くのは 1 枚だけ。
internal sealed class UiWindow
{
    private const int UiLayer = 5;
    // 本編の Esc の画面・試合の情報 (-900) より手前 (押した所がそちらへ届かないように)
    private const float Z = -950f;

    public static UiWindow Current { get; private set; }

    public readonly GameObject Root;
    public readonly UiScreen Body;
    public readonly Vector2 Size;
    private readonly UiScreen _chrome;
    private Action _onClose;

    public static bool IsOpen => Current != null && Current.Root;

    private UiWindow(GameObject root, Vector2 size)
    {
        Root = root;
        Size = size;
        var chrome = Widget.Node("Chrome", root.transform, UiLayer);
        _chrome = new UiScreen(chrome.transform);
        var body = Widget.Node("Body", root.transform, UiLayer);
        body.transform.localPosition = new Vector3(0f, 0f, -0.5f);
        Body = new UiScreen(body.transform) { MaxWidth = size.x - 0.3f, BaseOrder = 10 };
    }

    // 開く。onClose は閉じた時に 1 回 (幕・×・Close のどれでも)
    // task = 本編の作業画面の型: 幕で暗くしない・板を敷かない (枠は中身の絵が持つ)・下から滑り込み下へ消える・左上の外に本編の丸い ×・開け閉めの音
    public static UiWindow Open(string name, Vector2 size, Action onClose = null, bool task = false)
    {
        Current?.Close();
        var hud = Vanilla.Hud;
        var parent = hud ? hud.transform : Camera.main ? Camera.main.transform : null;
        if (!parent || !UiAssets.Box) return null;
        var root = Widget.Node("MrpWindow_" + name, parent, UiLayer);
        root.transform.localPosition = new Vector3(0f, 0f, Z);
        // 窓をひとまとまりで HUD やロビーの絵より前に描く
        var group = root.AddComponent<UnityEngine.Rendering.SortingGroup>();
        group.sortingOrder = 500;
        var w = new UiWindow(root, size) { _onClose = onClose };
        w.BuildChrome(task);
        if (task)
        {
            w._task = true;
            w._slideAt = Time.unscaledTime;
            root.transform.localPosition = Fx.FxMath.V3(0f, SlideFrom, Z);
            PlayTask(true);
        }
        Current = w;
        ScrollView.FrontChanged();
        return w;
    }

    // ---- 本編の作業画面の型 ----

    private const float SlideFrom = -8f, SlideSec = 0.25f; // 本編 (Minigame) と同じ下からの距離と秒
    private bool _task;
    private float _slideAt;
    private static readonly System.Collections.Generic.List<UiWindow> Leaving = new();

    // 滑って消え終えた時に 1 回 (中身の絵の後片付けはここで。Close の時に捨てると、消える途中で絵が抜ける)
    public Action OnGone;

    private static void Slide(UiWindow w, bool closing)
    {
        float t = Fx.FxMath.Clamp01((Time.unscaledTime - w._slideAt) / SlideSec);
        if (closing) t = 1f - t;
        w.Root.transform.localPosition = Fx.FxMath.V3(0f, SlideFrom * (1f - t * t * (3f - 2f * t)), Z);
    }

    private static AudioClip _taskOpen, _taskClose;

    // 開け閉めの音は、本編の作業画面が持っている物
    private static void PlayTask(bool open)
    {
        if (!_taskOpen)
        {
            var ship = ShipStatus.Instance;
            if (!ship || ship.ShortTasks == null) return;
            foreach (var task in ship.ShortTasks)
            {
                var m = task ? task.MinigamePrefab : null;
                if (!m || !m.OpenSound) continue;
                _taskOpen = m.OpenSound;
                _taskClose = m.CloseSound;
                break;
            }
        }
        var clip = open ? _taskOpen : _taskClose;
        if (clip && SoundManager.Instance) SoundManager.Instance.PlaySound(clip, false, 1f, null);
    }

    // 本編の丸い × (左上の外)。絵は本編の会話の窓が持っている物
    private GameObject TaskClose(Transform t)
    {
        var hud = Vanilla.Hud;
        var proto = hud && hud.Dialogue ? hud.Dialogue.transform.Find("CloseButton") : null;
        var ps = proto ? proto.GetComponent<SpriteRenderer>() : null;
        if (!ps || !ps.sprite) return null;
        var go = Widget.Node("CloseButton", t, UiLayer);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = ps.sprite;
        sr.sharedMaterial = ps.sharedMaterial;
        go.AddComponent<BoxCollider2D>().size = Fx.FxMath.V2(1.1f, 1.1f); // 指でも押せる広さ
        var pb = go.AddComponent<PassiveButton>();
        pb.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
        pb.OnMouseOver = new UnityEvent();
        pb.OnMouseOut = new UnityEvent();
        pb.OnClick.AddListener(CloseAction);
        go.transform.localScale = Fx.FxMath.V3(0.75f, 0.75f, 1f);
        go.transform.localPosition = Fx.FxMath.V3(-Size.x / 2f - 0.25f, Size.y / 2f - 0.3f, -1f);
        return go;
    }

    private void BuildChrome(bool task)
    {
        var ctx = new BuildCtx(new System.Collections.Generic.List<int>(), UiLayer);
        var t = _chrome.Root;

        // 幕: 画面全体を覆う暗い板 + 当たり判定。押すと閉じる
        var shade = Widget.Node("Shade", t, UiLayer);
        shade.transform.localPosition = new Vector3(0f, 0f, 1f);
        var sr = shade.AddComponent<SpriteRenderer>();
        sr.sprite = UiAssets.Blank;
        sr.color = new Color(0f, 0f, 0f, task ? 0f : 0.6f);
        sr.sortingOrder = -2;
        var b = sr.sprite.bounds.size;
        shade.transform.localScale = new Vector3(40f / b.x, 40f / b.y, 1f);
        shade.AddComponent<BoxCollider2D>().size = new Vector2(b.x, b.y);
        var pb = shade.AddComponent<PassiveButton>();
        pb.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
        pb.OnMouseOver = new UnityEvent();
        pb.OnMouseOut = new UnityEvent();
        pb.OnClick.AddListener(CloseAction);
        if (task)
        {
            // 窓の中で掴んだ物を外まで引いて離しても閉じないように、押し始めた時だけ見る
            pb.OnDown = true;
            pb.OnUp = false;
        }

        // 型板 (stencil) を画面全体で 0 に戻す (板の範囲だけでは、欄の続きが板の下へはみ出して見える)。本編のスクロール欄 (ショップ・チャット) の切り抜きは型板に 200 を書いて
        // そのまま残すので、上に重ねた窓のスクロール欄の SpriteMask (1 以上で通す) が欄の外でも通ってしまう (実測)
        if (!task) StencilClear(t, new Vector2(40f, 40f));

        // 窓の板 (押下を受け止めるだけ。押しても閉じない)
        var panel = Widget.Node("Panel", t, UiLayer);
        panel.transform.localPosition = new Vector3(0f, 0f, 0.5f);
        var ps = panel.AddComponent<SpriteRenderer>();
        ps.sprite = UiAssets.Box;
        ps.drawMode = SpriteDrawMode.Sliced;
        ps.size = Size;
        ps.color = new Color(0.75f, 0.75f, 0.75f, task ? 0f : 1f);
        ps.sortingOrder = -1;
        panel.AddComponent<BoxCollider2D>().size = Size;
        var guard = panel.AddComponent<PassiveButton>();
        guard.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
        guard.OnMouseOver = new UnityEvent();
        guard.OnMouseOut = new UnityEvent();

        // ×
        var close = task ? TaskClose(t) : null;
        bool own = !close;
        if (own) close = new Button(new Label("×", 2.6f) { TextAlign = TMPro.TextAlignmentOptions.Center }, () => Current?.Close())
        {
            Size = new Vector2(0.55f, 0.55f),
        }.Build(t, ctx, 1f, out _);
        if (own) close.transform.localPosition = new Vector3(-Size.x / 2f - 0.05f, Size.y / 2f + 0.05f, -1f);
        UiScreen.Order(close.transform, 1);
        _closeSlots = ctx.Slots;
        // 本編の「重なった画面」に入れる: Esc (コントローラーの戻る) で × が押され、本編の画面は開かない
        var cm = ControllerManager.Instance;
        var back = close.GetComponent<PassiveButton>();
        if (cm && back)
        {
            _overlay = Root.name;
            cm.OpenOverlayMenu(_overlay, back, back, new Il2CppSystem.Collections.Generic.List<UiElement>());
        }
    }

    private static Material _stencilClear;
    private static bool _stencilWarned;

    private static void StencilClear(Transform parent, Vector2 size)
    {
        if (!_stencilClear)
        {
            // 本編の切り抜きの材質 (Unlit/MaskShader) で、書く値を 0・比べ方を「いつも」にした物
            var shader = Shader.Find("Unlit/MaskShader");
            if (!shader)
            {
                if (!_stencilWarned) Plugin.Logger.LogWarning("window stencil clear: Unlit/MaskShader not found");
                _stencilWarned = true;
                return;
            }
            _stencilClear = new Material(shader) { name = "MrpStencilClear", hideFlags = HideFlags.DontUnloadUnusedAsset };
            _stencilClear.SetFloat("_MaskLayer", 0f);
            _stencilClear.SetFloat("_MaskComp", 8f);
        }
        var go = Widget.Node("StencilClear", parent, UiLayer);
        go.transform.localPosition = new Vector3(0f, 0f, 0.9f);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = UiAssets.Blank;
        sr.sharedMaterial = _stencilClear;
        sr.color = new Color(1f, 1f, 1f, 0f);
        sr.sortingOrder = -3;
        var b = sr.sprite.bounds.size;
        go.transform.localScale = new Vector3(size.x / b.x, size.y / b.y, 1f);
    }

    private System.Collections.Generic.List<int> _closeSlots;

    private static UnityAction _closeAction;
    private static UnityAction CloseAction => _closeAction ??= (UnityAction)(() => Current?.Close());

    // 場面が変わって窓が消えた時に、借りた番号と参照を手放す (毎フレーム・窓が無い時は何もしない)
    public static void Tick()
    {
        if (Current != null && !Current.Root) Current.Close();
        if (Current != null && Current._slideAt > 0f)
        {
            Slide(Current, false);
            if (Time.unscaledTime - Current._slideAt >= SlideSec) Current._slideAt = 0f;
        }
        for (int i = Leaving.Count - 1; i >= 0; i--)
        {
            var w = Leaving[i];
            if (w.Root && Time.unscaledTime - w._slideAt < SlideSec) { Slide(w, true); continue; }
            Leaving.RemoveAt(i);
            if (w.Root) Object.Destroy(w.Root);
            w.Gone();
        }
    }

    private void Gone()
    {
        var cb = OnGone;
        OnGone = null;
        cb?.Invoke();
    }

    private static int _closedFrame = -1;

    // この Esc は窓のための物か (窓が開いている・同じフレームで窓が閉じた)。本編の画面が Esc で閉じる前に聞く
    public static bool EscapeTaken() =>
        (IsOpen || _closedFrame == Time.frameCount) && Input.GetKeyDown(KeyCode.Escape);

    private string _overlay; // 本編の重なった画面に入れた名前 (窓が場面ごと消えた後も外せるように控える)

    public void Close()
    {
        if (Current == this) Current = null;
        _closedFrame = Time.frameCount;
        if (_overlay != null)
        {
            var cm = ControllerManager.Instance;
            if (cm) cm.CloseOverlayMenu(_overlay);
            _overlay = null;
        }
        bool leave = _task && Root;
        if (!leave) { Body.Clear(); _chrome.Clear(); }
        if (_closeSlots != null) UiActions.Release(_closeSlots);
        if (Root)
        {
            // 窓の中に置いた本編の部品 (検索欄など) に指が乗ったまま捨てると、本編のボタンの管理役が捨てた物へ「外れた」を送り続ける
            if (PassiveButtonManager.InstanceExists)
            {
                var pm = PassiveButtonManager.Instance;
                var over = pm.currentOver;
                if (over && over.transform.IsChildOf(Root.transform)) pm.currentOver = null;
            }
            if (leave)
            {
                // 消えていく間は押せない (幕も、下の HUD への押しを止めない)
                foreach (var c in Root.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;
                // 入ってくる途中で閉じたら、今の高さから戻る
                float now = Time.unscaledTime, left = _slideAt > 0f ? Fx.FxMath.Clamp01((now - _slideAt) / SlideSec) : 1f;
                _slideAt = now - (1f - left) * SlideSec;
                Leaving.Add(this);
                PlayTask(false);
            }
            else Object.Destroy(Root);
        }
        ScrollView.FrontChanged();
        var cb = _onClose;
        _onClose = null;
        cb?.Invoke();
        if (!leave) Gone();
    }
}
