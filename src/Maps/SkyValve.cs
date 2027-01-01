using System;
using System.Collections.Generic;
using AmongUs.Data;
using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 大釜の暴走を止める画面。赤い輪を押さえている間だけ弁が開く。下の階の大釜と上の階の湯気抜きが同時に押さえられると収まる。
// 本編の原子炉の画面 (手形) をそのまま開き、中の絵だけを替える。押した・離したの通信と、収まった後に閉じる所は本編のまま。
// 2 か所のどちらが押さえられているかは、本編が全員へ配っている値から灯りで見せる
internal static class SkyValve
{
    private const float HalfW = 2.52f, HalfH = 2.3f;
    private const float WheelX = -0.78f, WheelY = -0.42f, WheelR = 1.2f, DialX = 1.52f, DialY = 0.95f, LampX = 1.07f, LampY = -0.72f, LampGap = 0.8f;
    private const float Swing = 130f, TurnSpeed = 95f, TurnMax = 150f, FullSec = 60f;

    private static readonly List<Sprite> Art = new();
    private static ReactorMinigame _game;
    private static Transform _root, _wheel, _needle;
    private static readonly SpriteRenderer[] On = new SpriteRenderer[2], Off = new SpriteRenderer[2];
    private static TMPro.TextMeshPro _say;
    private static AudioSource _hiss;
    private static float _turn, _press, _age;
    private static int _said;
    private static bool _caught;
    internal static int Opened; // 計器

    // 本編の画面の Begin の直後
    internal static void Dress(ReactorMinigame g)
    {
        // コントローラーでは動かせないので、本編の画面のまま出す
        if (!SkySabotage.On || ActiveInputManager.currentControlType == ActiveInputManager.InputType.Joystick || !UiAssets.TextProto) return;
        Drop();
        if (Art.Count == 0)
            foreach (var n in new[] { "mado", "rin", "haru", "aoi", "akai" })
                Art.Add(ButtonIcons.Decode("MapArt", "ath_nao_m_" + n, 100f, n == "haru" ? FxMath.V2(0.5f, 22f / 92f) : FxMath.V2(0.5f, 0.5f)));
        foreach (var a in Art) if (!a) return;
        var t = g.transform;
        float size = t.localScale.x < 0.05f ? 1f : 1f / t.localScale.x;
        for (int i = 0; i < t.childCount; i++)
        {
            var c = t.GetChild(i);
            bool close = c.name.Contains("close", StringComparison.OrdinalIgnoreCase);
            if (close && c.GetComponent<SpriteRenderer>())
            {
                var was = c.localScale;
                c.localScale = FxMath.V3(was.x * size, was.y * size, 1f);
                c.localPosition = FxMath.V3((-HalfW - 0.34f) * size, (HalfH - 0.3f) * size, c.localPosition.z);
            }
            else if (close && c.TryGetComponent<BoxCollider2D>(out var box) && box.size.x < 10f)
            {
                // 窓の上を押した時に閉じないための当たりを、窓の形に合わせる
                c.localPosition = FxMath.V3(0f, 0f, 1f);
                c.localScale = Vector3.one;
                box.offset = FxMath.V2(0f, 0f);
                box.size = FxMath.V2(HalfW * 2f * size, HalfH * 2f * size);
            }
            else if (!close) Hide(c); // 本編の画面が毎フレーム書き込む部品なので、消さずに見えなくするだけ
        }
        if (t.TryGetComponent<SpriteRenderer>(out var own)) own.enabled = false;
        var root = new GameObject("SkyValve") { layer = g.gameObject.layer };
        _root = root.transform;
        _root.SetParent(t, false);
        _root.localScale = FxMath.V3(size, size, 1f);
        Put("mado", Art[0], 0f, 0f, 0f);
        _wheel = Put("rin", Art[1], WheelX, WheelY, -2f).transform;
        _needle = Put("haru", Art[2], DialX, DialY, -2f).transform;
        for (int i = 0; i < 2; i++)
        {
            float y = LampY - LampGap * i;
            On[i] = Put("aoi", Art[3], LampX, y, -2f);
            Off[i] = Put("akai", Art[4], LampX, y, -2f);
            Word(new Text(i == 0 ? "Sky.Valve.Up" : "Sky.Valve.Down"), 1.78f, y, 0.9f, 0.4f, 1.5f);
        }
        _say = Word("", -0.84f, 1.8f, 2.6f, 0.4f, 1.9f);
        _hiss = root.AddComponent<AudioSource>();
        _hiss.clip = Hearing.Clip("ath_gk_jouki");
        _hiss.loop = true;
        _hiss.playOnAwake = false;
        _hiss.spatialBlend = 0f;
        _hiss.volume = 0f;
        _hiss.Play();
        _game = g;
        _turn = _press = _age = 0f;
        _said = -1;
        _caught = false;
        Opened++;
    }

    private static void Hide(Transform t)
    {
        foreach (var r in t.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
        foreach (var c in t.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;
    }

    private static SpriteRenderer Put(string name, Sprite pic, float x, float y, float z)
    {
        var go = new GameObject(name) { layer = _root.gameObject.layer };
        go.transform.SetParent(_root, false);
        go.transform.localPosition = FxMath.V3(x, y, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = pic;
        return sr;
    }

    private static TMPro.TextMeshPro Word(string text, float x, float y, float w, float h, float size)
    {
        var tmp = UnityEngine.Object.Instantiate(UiAssets.TextProto, _root);
        tmp.gameObject.layer = _root.gameObject.layer;
        tmp.gameObject.SetActive(true);
        tmp.transform.localPosition = FxMath.V3(x, y, -3f);
        tmp.transform.localScale = Vector3.one;
        tmp.rectTransform.sizeDelta = FxMath.V2(w, h);
        tmp.enableAutoSizing = true;
        tmp.fontSizeMin = 0.7f;
        tmp.fontSizeMax = size;
        tmp.margin = default;
        tmp.alignment = TMPro.TextAlignmentOptions.Center;
        tmp.color = FxMath.Rgba(0.16f, 0.08f, 0.05f);
        tmp.outlineWidth = 0f;
        tmp.text = text;
        return tmp;
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (_game is null) return;
        if (!_game || !_root) { Drop(); return; }
        float dt = FxMath.Min(Time.deltaTime, 0.05f);
        bool live = _game.amClosing == Minigame.CloseState.None && !TimeRewind.Playing;
        OneFinger.Read(true);
        bool held = live && OneFinger.Held;
        if (held && OneFinger.Down)
        {
            var cam = Camera.main;
            var at = OneFinger.Pos;
            var p = cam ? _root.InverseTransformPoint(cam.ScreenToWorldPoint(FxMath.V3(at.x, at.y))) : FxMath.V3(9f, 9f);
            float dx = p.x - WheelX, dy = p.y - WheelY;
            _caught = dx * dx + dy * dy < WheelR * WheelR;
        }
        if (!held) _caught = false;
        Set(_caught, live, dt);
    }

    private static void Set(bool hold, bool live, float dt)
    {
        if (live && _game.isButtonDown != hold) _game.ButtonDown(); // 本編の押した・離した (1 回ごとに入れ替わる)
        _age += dt;
        _press += ((hold ? 1f : 0f) - _press) * (1f - FxMath.Exp(-dt * 12f));
        float goal = hold ? TurnMax : 0f;
        _turn = _turn < goal ? FxMath.Min(goal, _turn + TurnSpeed * dt) : FxMath.Max(goal, _turn - TurnSpeed * 1.6f * dt);
        _wheel.localRotation = FxMath.RotZ(-_turn);
        float s = 1f - 0.03f * _press;
        _wheel.localScale = FxMath.V3(s, s, 1f);
        SkySabotage.Look(out bool up, out bool down, out float left);
        float heat = up && down ? 0.12f : 0.72f + 0.28f * (1f - FxMath.Clamp01(left / FullSec));
        float shake = heat > 0.72f ? FxMath.Sin(_age * 53f) * 2.2f * heat : 0f;
        _needle.localRotation = FxMath.RotZ(Swing - 2f * Swing * heat + shake);
        On[0].enabled = up;
        Off[0].enabled = !up;
        On[1].enabled = down;
        Off[1].enabled = !down;
        int say = up && down ? 2 : hold ? 1 : 0;
        if (say != _said)
        {
            _said = say;
            _say.text = new Text(say == 2 ? "Sky.Valve.Done" : say == 1 ? "Sky.Valve.Wait" : "Sky.Valve.Hold");
        }
        _hiss.volume = 0.5f * _press * DataManager.Settings.Audio.SfxVolume;
    }

    private static void Drop()
    {
        if (_hiss) _hiss.Stop();
        _hiss = null;
        _game = null;
        _root = _wheel = _needle = null;
        _say = null;
    }

    internal static void Clear()
    {
        Drop();
        foreach (var sp in Art) SkyMeeting.Drop(sp);
        Art.Clear();
    }

    internal static string Describe() => $"valve opened={Opened} live={(_game is null ? 0 : 1)} turn={_turn:0} press={_press:0.00} said={_said}";
}

[HarmonyPatch(typeof(ReactorMinigame), nameof(ReactorMinigame.Begin))]
internal static class SkyValvePatch
{
    public static void Postfix(ReactorMinigame __instance) => SkyValve.Dress(__instance);
}
