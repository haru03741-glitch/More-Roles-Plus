using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// アサナシオス号の外 = 雲の海と、手前を流れる雲。どちらも船の絵より奥にあり、船体の外側だけから見える。
// あわせて、いま映している階の絵だけを出す (3 つの階は縦に並べて置いてあるので、船体の下へ別の階の絵がはみ出さないように)。
// どちらも自分の画面だけの物で、時計がずれても遊びには関わらない
internal static class SkyOutside
{
    internal const int Upper = 0, Lower = 1, Guest = 2, All = 3; // All = 監視カメラを見ている間 (別の階が写る)
    private const float TileW = 24f, TileH = 14f; // 雲の海 1 枚の大きさ (四方の端がつながる絵)
    private const float SeaZ = 5.6f, CloudZ = 5.4f;
    private const float SeaSpeed = 0.55f, CloudSpeed = 1.5f; // 船は右へ進むので、雲は左へ流れる
    private const float SeaFollow = 0.4f, CloudFollow = 0.2f; // 遠い物ほどカメラについて来る
    private const float LapW = 44f, LapH = 22f; // 流れる雲はこの範囲を回り続ける
    private const float UpperEdge = 6.5f, GuestEdge = -36.7f; // カメラの高さがここを境に、別の階を映している

    private static readonly GameObject[] Decks = new GameObject[3];
    private static readonly List<(Transform At, float X, float Y, float Speed)> Clouds = new();
    private static Transform _sea;
    private static GameObject _sky;
    private static int _deck = -1;

    internal static void Begin(GameObject root)
    {
        for (int i = 0; i < Decks.Length; i++)
        {
            Decks[i] = new GameObject("Deck" + i) { layer = root.layer };
            Decks[i].transform.SetParent(root.transform, false);
        }
        _deck = -1;
    }

    // 絵の名前 (ath_U… / ath_P… / ath_L… / ath_G…) や階の字から、入れる階を決める
    internal static GameObject For(string sheet)
    {
        char c = sheet.Length > 4 ? sheet[4] : sheet[0];
        return Decks[c == 'L' ? Lower : c == 'G' ? Guest : Upper];
    }

    // 空の絵 (舵を取る画面の窓の外にも使う)
    internal static Texture2D Sea { get; private set; }

    internal static void BuildSky(GameObject root, Material mat)
    {
        var sea = Load("ath_sora", "jpg");
        if (!sea) return;
        sea.wrapMode = TextureWrapMode.Repeat;
        Sea = sea;
        _sky = new GameObject("Sky") { layer = root.layer };
        _sky.transform.SetParent(root.transform, false);
        var sr = Add("Sea", sea, sea.width / TileW, mat);
        sr.drawMode = SpriteDrawMode.Tiled;
        sr.size = new Vector2(TileW * 4f, TileH * 4f);
        _sea = sr.transform;
        for (int k = 0; k < 3; k++)
        {
            var tex = Load("ath_kumo" + k, "png");
            if (!tex) continue;
            for (int i = 0; i < 3; i++)
            {
                var c = Add("Cloud", tex, 64f, mat);
                float size = 0.7f + 0.3f * ((k + i * 2) % 3);
                c.transform.localScale = new Vector3(size, size, 1f);
                Clouds.Add((c.transform, (k * 3 + i) * LapW / 9f, (k * 5 + i * 8) % 11 * 2f, CloudSpeed * (0.8f + 0.2f * size)));
            }
        }
    }

    private static Texture2D Load(string name, string ext)
    {
        var s = ButtonIcons.Decode("MapArt", name, 64f, FxMath.V2(0.5f, 0.5f), ext, true);
        return s ? Athanasios.Keep(s) : null;
    }

    private static SpriteRenderer Add(string name, Texture2D tex, float ppu, Material mat)
    {
        var go = new GameObject(name) { layer = _sky.layer };
        go.transform.SetParent(_sky.transform, false);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), FxMath.V2(0.5f, 0.5f), ppu, 0, SpriteMeshType.FullRect);
        if (mat) sr.sharedMaterial = mat;
        return sr;
    }

    // FixedUpdate の終わり (階を移る時は、体とカメラを動かした後)
    internal static void Tick()
    {
        var hud = Vanilla.Hud;
        if (!hud || !hud.PlayerCam) return;
        var eye = hud.PlayerCam.transform.position;
        See(eye.x, eye.y, SkyDark.Drift);
    }

    // カメラが (x, y) にある時の姿。t = 雲が流れてきた秒。置き場は船の根からの位置 (試合の船の根は原点にある)
    internal static void See(float x, float y, float t)
    {
        int deck = SkyDevices.Watching ? All : DeckOf(y);
        bool peek = _peek >= 0 && Time.time < _peekUntil;
        if (!peek) _peek = -1;
        if (deck != _deck || _peek != _peekShown)
        {
            _deck = deck;
            _peekShown = _peek;
            for (int i = 0; i < Decks.Length; i++) if (Decks[i]) Decks[i].SetActive(deck == All || i == deck || i == _peek);
            if (_sky) _sky.SetActive(deck != Guest);
        }
        if (!_sea || deck == Guest) return;
        _sea.localPosition = FxMath.V3(Near(x * SeaFollow - t * SeaSpeed, x, TileW), Near(y * SeaFollow, y, TileH), SeaZ);
        foreach (var c in Clouds)
            c.At.localPosition = FxMath.V3(Near(c.X + x * CloudFollow - t * c.Speed, x, LapW), Near(c.Y + y * CloudFollow, y, LapH), CloudZ);
    }

    private static int DeckOf(float y) => y > UpperEdge ? Upper : y > GuestEdge ? Lower : Guest;

    private const float PeekSec = 0.5f;
    private static int _peek = -1, _peekShown = -1; // 別のカメラ (ポータルの窓) が今映している階
    private static float _peekUntil;

    // 別のカメラが高さ y を映す直前に呼ぶ: その階の絵も出しておく (呼ばれなくなって少しすると消す)
    internal static void Peek(float y)
    {
        if (!Athanasios.On) return;
        int deck = DeckOf(y);
        if (deck == _deck || _deck == All) return;
        _peek = deck;
        _peekUntil = Time.time + PeekSec;
        if (_peekShown == deck) return;
        if (_peekShown >= 0 && _peekShown != _deck && Decks[_peekShown]) Decks[_peekShown].SetActive(false);
        _peekShown = deck;
        if (Decks[deck]) Decks[deck].SetActive(true);
    }

    // 2 つの高さが別の階か
    internal static bool Apart(float a, float b) => Athanasios.On && DeckOf(a) != DeckOf(b);

    // 同じ間隔で並ぶ物のうち、カメラに一番近い所
    private static float Near(float at, float eye, float step) => at + Mathf.Round((eye - at) / step) * step;

    internal static void Clear()
    {
        Sea = null;
        Clouds.Clear();
        _sea = null;
        _sky = null;
        _deck = _peek = _peekShown = -1;
        for (int i = 0; i < Decks.Length; i++) Decks[i] = null;
    }

    internal static string Describe() => $"deck={_deck} sky={(_sky ? Clouds.Count : -1)}";
}
