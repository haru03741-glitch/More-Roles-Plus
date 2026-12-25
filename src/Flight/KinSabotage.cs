using System;
using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;
using UnityEngine.Events;

namespace MoreRolesPlus.Flight;

// 眷属のサボタージュの入口: 本編のサボタージュのボタンと地図をそのまま使う。
//   眷属 (役職はクルー) にも戦いの間だけ本編のサボタージュのボタンを出し、押すとインポスターと同じ赤い地図を開く。
//   地図では本編のサボタージュ (停電・通信・ドアなど) を隠し、根の侵食 (部屋ごと) と窓のヘドロ (航行の部屋) のボタンを置く。
//   ボタンは本編の部屋のボタンの複製なので、待ちの塗り・押し方 (マウス・タッチ・パッド) は本編と同じ。
//   押しても、その場では何も起きない: 次に化物の技が席の船に当たった時に起きる (BattleBlight)。押し直すと取り消し、別のを押すと付け替え。
internal static class KinSabotage
{
    private static readonly int PercentId = Shader.PropertyToID("_Percent");
    private const float PairGap = 0.35f;   // 本編の地図で 1 つの部屋に 2 つ並ぶボタンの、真ん中からの間 (地図の座標)
    private const float LabelGap = 0.37f;  // 本編のボタンは部屋の名前のこれだけ下 (食堂・通信室・電気室で測った)
    private const float NavInward = 0.15f; // 航行の部屋の 2 つの並びを船の内側へ寄せる量

    // スケルドの地図の部屋の名前の物の名前
    private static string LabelOf(SystemTypes room) => room switch
    {
        SystemTypes.Electrical => "Electric",
        SystemTypes.UpperEngine => "LEngine",
        SystemTypes.LowerEngine => "REngine",
        _ => room.ToString(),
    };

    private static MapBehaviour _map;      // 作った地図 (地図が作り直されたら作り直す)
    private static GameObject _layer;
    private sealed class Btn
    {
        public GameObject Go;
        public Transform T;
        public Material Mat;     // 札ごとに複製した本編の材質 (待ちの塗り)
        public ButtonBehavior Bb;
        public byte Kind, Room;
        public float Pct = -1f;  // 最後に書いた塗り (変わった時だけ書く)
        public float ScaleX;     // 最後に書いた横の大きさ (向きと脈を含む)
    }
    private static readonly System.Collections.Generic.List<Btn> Buttons = new();
    private static float _lastPress = -9f;
    private static bool _open, _shown;
    private static Vector3 _baseScale = Vector3.one;
    internal static string Last = "-";

    // この人の画面に眷属のサボタージュを出すか (眷属と、化物に与した人。与したインポスターは本編のサボタージュの地図のまま)
    internal static bool Wants(PlayerControl p) =>
        Battle.Active && p && p.AmOwner && BattlePledge.LocalCanBlight && !PortKit.IsImpostor(p) && !MeetingHud.Instance && !Arena.Active;

    internal static bool WantsLocal => Wants(PlayerControl.LocalPlayer);

    // 0.1 秒ごと (戦いの間): 出す・隠すが変わった時だけ本編のボタンを切り替える (HUD の出し直しは SetHudActive の後で合わせる)
    internal static void Tick()
    {
        bool want = WantsLocal;
        if (want == _shown) return;
        _shown = want;
        var hud = Vanilla.Hud;
        if (!hud || !hud.SabotageButton) return;
        var map = MapBehaviour.Instance;
        hud.SabotageButton.ToggleVisible(want && !(map && map.IsOpen));
        if (!want) Close(true);
    }

    // 戦いが終わった・船が替わった
    internal static void Drop()
    {
        Close(true);
        if (!_shown) return;
        _shown = false;
        var hud = Vanilla.Hud;
        var lp = PlayerControl.LocalPlayer;
        if (hud && hud.SabotageButton && !PortKit.IsImpostor(lp)) hud.SabotageButton.ToggleVisible(false);
    }

    internal static void OnSabotageMap(MapBehaviour map)
    {
        if (!WantsLocal) { Close(); return; }
        try
        {
            if (!Build(map)) return;
            if (map.infectedOverlay) map.infectedOverlay.gameObject.SetActive(false);
            _layer.SetActive(true);
            _open = true;
            Refresh();
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError($"kin sabotage map: {e}");
            Close();
        }
    }

    // mapToo = 使えなくなった (戦いが終わった・会議)。地図を閉じた時や普通の地図へ替えた時は、札だけを片付ける
    internal static void Close(bool mapToo = false)
    {
        bool was = _open && mapToo;
        _open = false;
        if (_layer) _layer.SetActive(false);
        // 札だけを消すと、使えないサボタージュの赤い地図が開いたまま残る (戦いが終わった・棺から戻った)
        var map = was ? MapBehaviour.Instance : null;
        if (map && map.IsOpen) map.Close();
    }

    private static bool Build(MapBehaviour map)
    {
        var ship = ShipStatus.Instance;
        var overlay = map.infectedOverlay;
        if (!ship || !overlay || !map.HerePoint || overlay.rooms == null) return false;
        if (_layer && _map == map) return true;
        if (_layer) UnityEngine.Object.Destroy(_layer);
        foreach (var b in Buttons) if (b.Mat) UnityEngine.Object.Destroy(b.Mat);
        Buttons.Clear();
        _map = map;
        // 手本 = 本編の部屋のサボタージュのボタン (原子炉・停電など)。待ちの塗りの材質と押し方ごと写す
        SpriteRenderer proto = null;
        foreach (var r in overlay.rooms)
            if (r && r.special) { proto = r.special; break; }
        if (!proto) return false;
        _layer = new GameObject("MrpKinSabotage") { layer = overlay.gameObject.layer };
        var lt = _layer.transform;
        lt.SetParent(overlay.transform.parent, false);
        lt.localPosition = overlay.transform.localPosition;
        lt.localRotation = overlay.transform.localRotation;
        lt.localScale = overlay.transform.localScale;
        var here = map.HerePoint.transform.parent;   // 地図の座標 = 船の座標 / MapScale (反転マップは x を返す)
        float scale = ship.MapScale > 0f ? ship.MapScale : 1f;
        float sign = ship.transform.localScale.x < 0f ? -1f : 1f;
        float lz = lt.InverseTransformPoint(proto.transform.position).z;   // 手前後ろは本編のボタンと同じ
        Vector3 At(Vector2 w, float dx)
        {
            var p = lt.InverseTransformPoint(here.TransformPoint(FxMath.V3(w.x / (scale * sign), w.y / scale, 0f)));
            return FxMath.V3(p.x + dx, p.y, lz);
        }
        // 絵は本編のボタンと同じ 0.65 単位 (130 px の絵を 200 px/単位で)
        var creepIcon = ButtonIcons.Load("abyss_kin_map_creep", 200f, FxMath.V2(0.5f, 0.5f));
        var sludgeIcon = ButtonIcons.Load("abyss_kin_map_sludge", 200f, FxMath.V2(0.5f, 0.5f));
        var names = map.transform.Find("RoomNames (1)");
        foreach (var room in BattleBlight.CreepRooms)
        {
            // 置き場 = 本編と同じく部屋の名前のすぐ下。名前が見つからなければ根の芯が出る所
            // (部屋の範囲は船の外の宙まで含むので、範囲の真ん中は地図の外になる部屋がある)
            Vector3 at;
            var label = names ? names.Find(LabelOf(room)) : null;
            if (label)
            {
                var p = lt.InverseTransformPoint(label.position);
                at = FxMath.V3(p.x, p.y - LabelGap, lz);
            }
            else if (BattleBlight.SpotOf(room, out var c)) at = At(c, 0f);
            else continue;
            // 航行の部屋は根とヘドロを横に並べる (本編の電気室のドアと停電の並びと同じ間)。
            // 部屋が細く、名前の真下に並べると外側のボタンが部屋からはみ出すので、並びを船の内側 (地図の真ん中の側) へ寄せる
            bool nav = room == SystemTypes.Nav;
            if (nav) at.x -= Mathf.Sign(at.x) * NavInward;
            Add(proto, creepIcon, BattleBlight.Creep, (byte)room, nav ? at + FxMath.V3(-PairGap, 0f, 0f) : at);
            if (nav) Add(proto, sludgeIcon, BattleBlight.Sludge, 255, at + FxMath.V3(PairGap, 0f, 0f));
        }
        _baseScale = Buttons.Count > 0 ? Buttons[0].T.localScale : Vector3.one;
        _baseScale.x = FxMath.Abs(_baseScale.x);
        Last = $"built {Buttons.Count}";
        return Buttons.Count > 0;
    }

    private static void Add(SpriteRenderer proto, Sprite icon, byte kind, byte room, Vector3 local)
    {
        // 層は本編の地図の重ね (InfectedOverlay) と同じ置き方なので、手本の大きさ (反転を打ち消す負の x を含む) をそのまま使う
        var go = UnityEngine.Object.Instantiate(proto.gameObject, _layer.transform, false);
        go.name = kind == BattleBlight.Sludge ? "sludge" : "creep_" + (SystemTypes)room;
        go.transform.localScale = proto.transform.localScale;
        go.transform.localPosition = local;
        go.transform.localRotation = Quaternion.identity;
        var sr = go.GetComponent<SpriteRenderer>();
        Material mat = null;
        if (sr && icon) sr.sprite = icon;
        if (sr) sr.sharedMaterial = mat = new Material(proto.sharedMaterial);
        var bb = go.GetComponent<ButtonBehavior>();
        if (bb)
        {
            // 手本の押した時の処理 (本編のサボタージュ) は外して付け直す
            bb.OnClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            byte k = kind, r = room;
            bb.OnClick.AddListener((UnityAction)(() => Press(k, r)));
        }
        go.SetActive(true);
        Buttons.Add(new Btn { Go = go, T = go.transform, Mat = mat, Bb = bb, Kind = kind, Room = room });
    }

    // 押した (本編の押し方から・確かめ用のコマンドからも)
    internal static void Press(byte kind, byte room)
    {
        if (!_open || !WantsLocal) return;
        if (Fill(kind) > 0f) { Last = "busy"; return; }
        // 連打は 0.3 秒に 1 回まで (ホストが受け取る本数の上限より少なく・手元とホストの仕掛けを食い違わせない)
        if (Time.time - _lastPress < 0.3f) { Last = "fast"; return; }
        _lastPress = Time.time;
        BattleBlight.KinPress(kind, room);
        Last = $"press {kind} {(SystemTypes)room}";
        Refresh();
    }

    // 待ちの塗り: 0 = 押せる / 1 = 押せない。待ちは化物と眷属で共用 (起きるたびに数え直す)・同じ種類が起きている間も押せない
    private static float Fill(byte kind)
    {
        if (kind == BattleBlight.Creep ? BattleBlight.CreepOn : BattleBlight.SludgeOn) return 1f;
        float left = BattleBlight.LocalReadyAt - Time.time;
        return left <= 0f ? 0f : FxMath.Clamp01(left / FxMath.Max(1f, BattleBlight.Cooldown));
    }

    // 毎フレーム (地図を開いている間だけ)
    internal static void Frame()
    {
        if (!_open) return;
        var map = MapBehaviour.Instance;
        if (!_layer || !map || !map.IsOpen) { Close(); return; }
        if (!WantsLocal) { Close(true); return; }
        Refresh();
    }

    // 開いている間の毎フレーム: 塗りは値が変わった時だけ・大きさは向きか脈が変わった時だけ書く
    private static void Refresh()
    {
        float creep = Fill(BattleBlight.Creep), sludge = Fill(BattleBlight.Sludge);
        byte ak = BattleBlight.ArmedKind, ar = BattleBlight.ArmedRoom;
        // 地図は試合によって左右を鏡に映す (MapFlip)。裏向きの絵は本編のボタンの材質では描かれないので、いつも表を向ける
        var ls = _layer.transform.lossyScale;
        float face = ls.x * ls.y < 0f ? -1f : 1f;
        // 仕掛けた札は脈打たせる (次に化物の技が当たるまで)
        float pulse = 1f + 0.12f * (0.5f + 0.5f * FxMath.Sin(Time.time * 6f));
        for (int i = 0; i < Buttons.Count; i++)
        {
            var b = Buttons[i];
            if (!b.Go) continue;
            float pct = b.Kind == BattleBlight.Creep ? creep : sludge;
            if (b.Mat && FxMath.Abs(pct - b.Pct) > 0.002f) { b.Mat.SetFloat(PercentId, pct); b.Pct = pct; }
            bool armed = ak == b.Kind && (b.Kind == BattleBlight.Sludge || ar == b.Room);
            float k = armed ? pulse : 1f;
            float sx = _baseScale.x * k * face;
            if (sx == b.ScaleX) continue;
            b.ScaleX = sx;
            b.T.localScale = FxMath.V3(sx, _baseScale.y * k, _baseScale.z);
        }
    }

    // 確かめ用: 地図を開く (本編のボタンを押したのと同じ)・地図のボタンを押す (本編の押し方と同じ処理)
    internal static bool DebugOpen()
    {
        var hud = Vanilla.Hud;
        if (!hud || !hud.SabotageButton) return false;
        hud.SabotageButton.DoClick();
        return true;
    }

    internal static bool DebugPress(byte kind, byte room)
    {
        foreach (var b in Buttons)
        {
            if (b.Kind != kind || (kind == BattleBlight.Creep && b.Room != room) || !b.Go) continue;
            if (!b.Bb) return false;
            b.Bb.OnClick.Invoke();
            return true;
        }
        return false;
    }

    internal static string Stat()
    {
        var hud = Vanilla.Hud;
        bool btn = hud && hud.SabotageButton && hud.SabotageButton.gameObject.activeSelf;
        var map = MapBehaviour.Instance;
        bool vanillaOverlay = map && map.infectedOverlay && map.infectedOverlay.gameObject.activeSelf;
        return $"kinsab(wants={WantsLocal} button={btn} open={_open} overlay={vanillaOverlay} buttons={Buttons.Count} creepFill={Fill(BattleBlight.Creep):0.00} sludgeFill={Fill(BattleBlight.Sludge):0.00} last={Last})";
    }
}

// 眷属が本編のサボタージュのボタンを押した: インポスターと同じ地図を開く (本編は役職がインポスターでないと開かない)
[HarmonyPatch(typeof(SabotageButton), nameof(SabotageButton.DoClick))]
internal static class KinSabotageClickPatch
{
    public static bool Prefix()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!KinSabotage.Wants(lp)) return true;
        if (!lp.inVent) Vanilla.Hud?.ToggleMapVisible(new MapOptions { Mode = MapOptions.Modes.Sabotage, AllowMovementWhileMapOpen = true });
        return false;
    }
}

[HarmonyPatch(typeof(MapBehaviour))]
internal static class KinSabotageMapPatch
{

    [HarmonyPatch(nameof(MapBehaviour.ShowSabotageMap)), HarmonyPostfix]
    public static void Sabotage(MapBehaviour __instance) => KinSabotage.OnSabotageMap(__instance);

    [HarmonyPatch(nameof(MapBehaviour.ShowNormalMap)), HarmonyPostfix]
    public static void Normal() => KinSabotage.Close();

    [HarmonyPatch(nameof(MapBehaviour.Close)), HarmonyPostfix]
    public static void Closed() => KinSabotage.Close();
}

// 右上の地図ボタンと地図のキーも、インポスターと同じくサボタージュの地図で開く
[HarmonyPatch(typeof(HudManager), nameof(HudManager.ToggleMapVisible))]
internal static class KinSabotageToggleMapPatch
{
    public static void Prefix(MapOptions options)
    {
        if (options != null && options.Mode == MapOptions.Modes.Normal && KinSabotage.WantsLocal)
        {
            options.Mode = MapOptions.Modes.Sabotage;
            options.AllowMovementWhileMapOpen = true;
        }
    }
}
