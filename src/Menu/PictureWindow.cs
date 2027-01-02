using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Menu;

// メインメニューに出す、絵の大きい窓 (起動時のお知らせ LaunchNotice・ログインボーナス LoginBonus)。
// 本編のお知らせ (AnnouncementPopUp) の枠の複製から一覧と本文を外し、上に一枚絵、下に札 (絵・小さい字・名前) を並べる。
// 本編のお知らせの中身と保存データには触らない。同時に開くのは 1 枚だけ
internal static class PictureWindow
{
    // Icon = Resources/Cinema の札の絵・Sub = 名前の上の小さい字・Name = 名前
    internal readonly record struct Item(string Icon, Text Sub, Text Name);

    // 枠の絵の中で、画面に当たる所 (Sizer の中の単位)
    internal const float ScreenX = -0.054f, ScreenY = 0.001f, ScreenW = 8.34f, ScreenH = 4.476f;
    private const float ItemTop = -1.17f, ItemLeft = -3.95f, ItemStep = 4.05f, TileW = 1.7f;
    private const float TextX = 1.75f, SubY = -1.46f, NameY = -1.78f, TextW = 2.2f;
    private const float ItemDelay = 0.3f, ItemGap = 0.12f, ItemIn = 0.25f;

    private static readonly Color Ground = new(0.051f, 0.027f, 0.039f, 1f), SubColor = new(0.86f, 0.62f, 0.57f, 1f);

    private static MainMenuManager _menu;
    private static GameObject _root;
    private static TextMeshPro _proto;
    private static Action _closed;
    private static float _openAt;
    private static bool _moving;
    private static Sprite _white;
    private static UnityAction _onClose;
    private static readonly List<Sprite> Art = new();
    private static readonly List<Transform> Rows = new();
    private static readonly List<SpriteRenderer> Tiles = new();
    private static readonly List<TextMeshPro> Labels = new();

    internal static bool On => _root;
    internal static Transform Sizer { get; private set; }
    internal static float Age => Time.unscaledTime - _openAt;

    // 今出してよいか。本編の窓 (お知らせ・切断・ログインなど) や更新の知らせが出ている間は、閉じるまで待つ
    internal static bool CanOpen()
    {
        if (_root is not null || LaunchFilm.Pending || !MenuSkin.InMenu()) return false;
        if (!_menu) _menu = Object.FindObjectOfType<MainMenuManager>();
        return _menu && _menu.finishStartup && _menu.announcementPopUp && !_menu.announcementPopUp.gameObject.activeInHierarchy && !ModUpdate.PopupOn && !HomeScreen.Covered();
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (_root is null) return;
        if (!_root || Input.GetKeyDown(KeyCode.Escape)) { Close(); return; }
        if (_moving) Move();
    }

    internal static bool Open(string name, string picture, Item[] items, Action closed = null)
    {
        if (!CanOpen()) return false;
        try
        {
            Build(name, picture, items);
            _closed = closed;
            return true;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"[window] {name}: {e}");
            Close();
            return false;
        }
    }

    private static void Build(string name, string picture, Item[] items)
    {
        Lang.Refresh();
        var src = _menu.announcementPopUp;
        // 非表示の親の下で複製して部品を外す (本編のお知らせの処理を 1 度も動かさない)
        var holder = new GameObject("MrpWindowHolder");
        holder.SetActive(false);
        TextMeshPro proto;
        Transform sizer;
        try
        {
            var go = Object.Instantiate(src.gameObject, holder.transform);
            _root = go;
            go.name = "MrpPicture" + name;
            foreach (var c in go.GetComponents<MonoBehaviour>()) Object.DestroyImmediate(c);
            sizer = go.transform.Find("Sizer");
            var title = sizer.Find("Header/Title_Text");
            foreach (var t in title.GetComponents<TextTranslatorTMP>()) Object.DestroyImmediate(t);
            proto = title.GetComponent<TextMeshPro>();
            foreach (string path in new[] { "AnnouncementBody", "AnnouncementList", "ConsoleHUDObjects", "Background/WhiteColor", "Background/Border" })
            {
                var t = sizer.Find(path);
                if (t) Object.DestroyImmediate(t.gameObject);
            }
            go.SetActive(true);
            go.AddComponent<TransitionOpen>();
            go.transform.SetParent(src.transform.parent, false);
            go.transform.localPosition = src.transform.localPosition;
        }
        finally { Object.Destroy(holder); }

        var close = sizer.Find("Header/CloseButton").GetComponent<PassiveButton>();
        _onClose ??= (UnityAction)Close;
        ClientOptions.SetClick(close, _onClose);

        if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpWindowWhite");
        var ground = Picture("Ground", sizer, _white, 0.5f);
        ground.color = Ground;
        ground.transform.localPosition = FxMath.V3(ScreenX, ScreenY, 0.5f);
        ground.transform.localScale = FxMath.V3(ScreenW, ScreenH, 1f);

        _proto = proto;
        var art = Load(picture, "jpg");
        var pic = Picture("Picture", sizer, art, 0f);
        float k = ScreenW / art.bounds.size.x;
        pic.transform.localScale = FxMath.V3(k, k, 1f);
        pic.transform.localPosition = FxMath.V3(ScreenX, ScreenY + (ScreenH - art.bounds.size.y * k) / 2f, 0f);

        for (int i = 0; i < items.Length; i++)
        {
            var it = items[i];
            var row = new GameObject("Item" + i) { layer = sizer.gameObject.layer };
            row.transform.SetParent(sizer, false);
            row.transform.localPosition = FxMath.V3(ItemLeft + i * ItemStep, 0f, -1f);
            var icon = Load(it.Icon, "png");
            var tile = Picture("Tile", row.transform, icon, 0f);
            float s = TileW / icon.bounds.size.x;
            tile.transform.localScale = FxMath.V3(s, s, 1f);
            tile.transform.localPosition = FxMath.V3(TileW / 2f, ItemTop - icon.bounds.size.y * s / 2f, 0f);
            Rows.Add(row.transform);
            Tiles.Add(tile);
            Labels.Add(Label(row.transform, it.Sub, FxMath.V3(TextX, SubY, -0.5f), TextW, 1.15f, SubColor));
            Labels.Add(Label(row.transform, it.Name, FxMath.V3(TextX, NameY, -0.5f), TextW, 2.1f, Color.white));
        }
        proto.gameObject.SetActive(false);
        Sizer = sizer;
        _openAt = Time.unscaledTime;
        _moving = true;
        Move();
        // 本編の「重なった画面」に入れる: コントローラーの戻るで × が押される
        if (ControllerManager.Instance) ControllerManager.Instance.OpenOverlayMenu(_root.name, close, close, new Il2CppSystem.Collections.Generic.List<UiElement>());
        Plugin.Logger.LogInfo($"[window] open {name}");
    }

    // 窓を閉じる時に絵も手放す
    internal static Sprite Load(string name, string ext)
    {
        var sp = ButtonIcons.Decode("Cinema", name, 100f, FxMath.V2(0.5f, 0.5f), ext) ?? throw new InvalidOperationException("no picture " + name);
        Art.Add(sp);
        return sp;
    }

    internal static SpriteRenderer Picture(string name, Transform parent, Sprite sprite, float z)
    {
        var go = new GameObject(name) { layer = parent.gameObject.layer };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = FxMath.V3(0f, 0f, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        return sr;
    }

    internal static TextMeshPro Label(Transform parent, Text text, Vector3 at, float width, float size, Color color)
    {
        var t = Object.Instantiate(_proto.gameObject, parent).GetComponent<TextMeshPro>();
        t.gameObject.SetActive(true);
        t.name = "Label";
        t.transform.localScale = Vector3.one;
        t.rectTransform.pivot = FxMath.V2(0f, 0.5f);
        t.rectTransform.sizeDelta = FxMath.V2(width, 0.4f);
        t.transform.localPosition = at;
        t.margin = Vector4.zero;
        t.alignment = TextAlignmentOptions.Left;
        t.enableWordWrapping = false;
        // 長い言語は枠に入るまで縮める
        t.enableAutoSizing = true;
        if (!Lang.IsJapanese) size *= 1.35f; // 英字の書体は細くて小さく見える
        t.fontSizeMax = size;
        t.fontSizeMin = size * 0.5f;
        t.color = color;
        t.text = text.ToString();
        return t;
    }

    // 一枚絵の中の位置 (幅 1280 の px・左上が原点) → 窓の中の位置
    internal static Vector3 At(float px, float py, float z) =>
        FxMath.V3(ScreenX + (px / 1280f - 0.5f) * ScreenW, ScreenY + ScreenH / 2f - py / 1280f * ScreenW, z);

    // 札は 1 枚ずつ左から滑り込む
    private static void Move()
    {
        float t = Time.unscaledTime - _openAt - ItemDelay;
        _moving = false;
        for (int i = 0; i < Rows.Count; i++)
        {
            float k = FxMath.Clamp01((t - i * ItemGap) / ItemIn);
            if (k < 1f) _moving = true;
            float e = 1f - (1f - k) * (1f - k) * (1f - k);
            Rows[i].localPosition = FxMath.V3(ItemLeft + i * ItemStep - (1f - e) * 0.35f, 0f, -1f);
            Tiles[i].color = FxMath.Rgba(1f, 1f, 1f, e);
            Labels[i * 2].alpha = e;
            Labels[i * 2 + 1].alpha = e;
        }
    }

    internal static void Close()
    {
        if (_root)
        {
            if (ControllerManager.Instance) ControllerManager.Instance.CloseOverlayMenu(_root.name);
            Object.Destroy(_root);
        }
        _root = null;
        Sizer = null;
        _proto = null;
        Rows.Clear();
        Tiles.Clear();
        Labels.Clear();
        foreach (var sp in Art)
        {
            if (!sp) continue;
            Object.Destroy(sp.texture);
            Object.Destroy(sp);
        }
        Art.Clear();
        var cb = _closed;
        _closed = null;
        cb?.Invoke();
    }
}
