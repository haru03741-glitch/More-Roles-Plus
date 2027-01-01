using System;
using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 格納庫の床の発着口 (小さな船が下から入ってくる大扉) と、手前の甲板の観測窓。どちらも戸が左右へ滑って開き、船底の厚みと下の街が見える。
// 戦いでは開いたまま。ロビーでは操作盤のレバーで誰でも開け閉めできる: 押した人 → ホスト → 全員。
// 閉じた大扉の上は歩ける。開く時は柵がせり上がって囲むので、誰かが乗っている間は開かない
internal static partial class Hangar
{
    private const int Doors = 0, Panes = 1, ShutterN = 2;
    private const float RailSec = 0.6f, DoorSec = 4.2f, PaneSec = 1.7f;
    private const float LeafZ = 0.6f, WellZ = 0.7f; // 床の絵と、部屋の外の闇より奥へ順に: 戸・口の中 (船底の壁)・街
    private const float UseX = 1.05f, UseUp = 0.35f, UseDown = 1.15f; // 操作盤に手が届く所 (盤の足元から)
    private const float HostSlack = 0.8f;           // ホストが見る位置は遅れているので、届く範囲に足す
    private const float RailGap = 0.1f, GuardGap = 0.24f, GuardSouth = 0.1f; // 扉の縁から柵・当たりまで (手前側は、階段の上の床との間を通れるよう柵ぎりぎり)
    private const int GuideN = 12;

    private sealed class Shutter
    {
        public SpriteRenderer A, B;
        public float AX, BX, Y, Slide, Sec, T;      // T = 0 閉・1 開 (柵の上がり下がりを含む)
        public float Open => Smooth(this == Shut[Doors] ? (T * DoorSec - RailSec) / (DoorSec - RailSec) : T);
    }
    private static readonly Shutter[] Shut = { new() { Sec = DoorSec, Slide = 6.35f }, new() { Sec = PaneSec, Slide = 3.55f } };
    private static byte _shutMask;                   // 開けてある戸と船の後ろの蓋 (LidBit)。ロビー・全員同じ
    private static Sprite _dockArt, _wellArt, _wellGlowArt, _railArt;
    private static Sprite[] _leaves, _shuts, _rails;
    private static readonly SpriteRenderer[] RailNS = new SpriteRenderer[2], RailWE = new SpriteRenderer[2], Signal = new SpriteRenderer[2];
    private static readonly SpriteRenderer[] Guide = new SpriteRenderer[GuideN];
    private static SpriteRenderer _cityGlow, _wellGlow;
    private static GameObject _guard;
    private static float _railShown = -1f;
    private static bool _dockDark;                   // 灯りを全部消し終えた
    private static long _askedAt;

    private static float Smooth(float k) { k = FxMath.Clamp(k, 0f, 1f); return k * k * (3f - 2f * k); }

    private static Sprite DockArt() => _dockArt ? _dockArt : _dockArt = ButtonIcons.Decode("MapArt", "hangar_dock", Ppu, new Vector2(0f, 1f));
    private static Sprite WellArt() => _wellArt ? _wellArt : _wellArt = ButtonIcons.Decode("MapArt", "hangar_well", Ppu, new Vector2(0f, 1f));
    private static Sprite WellGlowArt() => _wellGlowArt ? _wellGlowArt : _wellGlowArt = ButtonIcons.Decode("MapArt", "hangar_glow_well", Ppu / 4f, new Vector2(PivotX, PivotY));
    private static Sprite RailArt() => _railArt ? _railArt : _railArt = ButtonIcons.Decode("MapArt", "hangar_rail", Ppu, new Vector2(0f, 0.1f));
    private static Sprite[] LeafArt() => Strip(ref _leaves, "hangar_leaf", 2);
    private static Sprite[] ShutArt() => Strip(ref _shuts, "hangar_shut", 2);
    private static Sprite[] SideArt() => Strip(ref _rails, "hangar_rail_side", RailFrames);

    // 横に n 個並んだ絵を切り分ける (基準点 = 左下)
    private static Sprite[] Strip(ref Sprite[] have, string name, int n)
    {
        if (have != null && have[0]) return have;
        var sheet = ButtonIcons.Decode("MapArt", name, Ppu, new Vector2(0.5f, 0.5f));
        if (!sheet) return null;
        var list = new Sprite[n];
        int w = sheet.texture.width / n;
        for (int i = 0; i < n; i++) list[i] = Cut(sheet.texture, w * i, 0f, w, sheet.texture.height, Vector2.zero);
        return have = list;
    }

    private static void DockWarm()
    {
        Preload.Image("MapArt", "hangar_dock", () => DockArt());
        Preload.Image("MapArt", "hangar_well", () => WellArt());
        Preload.Image("MapArt", "hangar_glow_well", () => WellGlowArt());
        Preload.Image("MapArt", "hangar_leaf", () => LeafArt());
        Preload.Image("MapArt", "hangar_shut", () => ShutArt());
        Preload.Image("MapArt", "hangar_rail", () => RailArt());
        Preload.Image("MapArt", "hangar_rail_side", () => SideArt());
    }

    private static bool DockReady => _dockArt && _wellArt && _wellGlowArt && _railArt && _leaves != null && _shuts != null && _rails != null;

    private static void DockBuild(Transform root, Material mat, byte open)
    {
        Lit.Add(Put(root, "MrpHangarDock", DockArt(), ViewX0, DockTop, FloorZ, ShipLayer, mat));
        Lit.Add(Put(root, "MrpHangarWell", WellArt(), ViewX0, DockTop, FloorZ + WellZ, ShipLayer, mat));
        Pair(root, mat, Shut[Doors], LeafArt(), LeafX, LeafY);
        Pair(root, mat, Shut[Panes], ShutArt(), ShutX, ShutY);
        for (int i = 0; i < 2; i++)
        {
            float y = i == 0 ? WellY1 + RailGap : WellY0 - RailGap;
            RailNS[i] = Put(root, "MrpHangarRail", RailArt(), RailX, y, (Cy + y + BodyLift) / 1000f, ShipLayer, mat);
            // 左右の柵は、そばの人より手前
            float x = i == 0 ? SideX : SideX + WellX1 - WellX0 + RailGap * 2f;
            RailWE[i] = Put(root, "MrpHangarRail", SideArt()?[0], x, SideY, (Cy + WellY0 - RailGap + BodyLift) / 1000f, ShipLayer, mat);
            Lit.Add(RailNS[i]);
            Lit.Add(RailWE[i]);
            Signal[i] = Light(root, HatchX + (i == 0 ? -5.55f : 5.55f), WellY1 + 1.25f + 1.17f, 1.5f); // 柵と重ならない、船の側
        }
        for (int i = 0; i < GuideN; i++) Guide[i] = Light(root, i % 2 == 0 ? WellX0 + 1.03f : WellX1 - 1.03f, WellY1 - 3.35f - i / 2 * 0.62f, 0.9f);
        _wellGlow = Put(root, "MrpHangarGlow", WellGlowArt(), 0f, 0f, GlowZ, 0, null);
        _wellGlow.sortingOrder = GlowOrder;
        _wellGlow.color = Color.clear;
        _cityGlow = Light(root, (WellX0 + WellX1) * 0.5f, (WellY0 + WellY1) * 0.5f - 0.6f, 15f);
        // 開いた口を囲む当たり
        _guard = FxRoot.New("MrpAnnexBoundary", ShipLayer, root);
        float x0 = WellX0 - GuardGap, x1 = WellX1 + GuardGap, y0 = WellY0 - GuardSouth, y1 = WellY1 + GuardGap;
        Edge(_guard, x0, y0, x1, y0, x1, y1, x0, y1, x0, y0);
        _railShown = -1f;
        for (int i = 0; i < ShutterN; i++) { Shut[i].T = (open >> i & 1) != 0 ? 1f : 0f; Pose(i); }
    }

    private static void Pair(Transform root, Material mat, Shutter s, Sprite[] art, float x, float y)
    {
        float half = art != null && art[0] ? art[0].rect.width / Ppu : 0f;
        s.AX = Cx + x; s.BX = Cx + x + half; s.Y = Cy + y;
        s.A = Put(root, "MrpHangarLeaf", art?[0], x, y, FloorZ + LeafZ, ShipLayer, mat);
        s.B = Put(root, "MrpHangarLeaf", art?[1], x + half, y, FloorZ + LeafZ, ShipLayer, mat);
        Lit.Add(s.A);
        Lit.Add(s.B);
    }

    private static void DockClear()
    {
        foreach (var s in Shut) { s.A = s.B = null; s.T = 0f; }
        RailNS[0] = RailNS[1] = RailWE[0] = RailWE[1] = Signal[0] = Signal[1] = _cityGlow = _wellGlow = null;
        _guard = null;
        _railShown = -1f;
        _dockDark = false;
        System.Array.Clear(Guide, 0, GuideN);
    }

    // 下から吹き上げる風の強さ
    internal static float Draught => Shut[Doors].Open;

    // 戸の隙間から外が見えているか
    private static bool AnyOpen => Shut[Doors].T * DoorSec > RailSec || Shut[Panes].T > 0f;

    private static void Pose(int i)
    {
        var s = Shut[i];
        if (!s.A || !s.B) return;
        float d = s.Open * s.Slide, z = FloorZ + LeafZ;
        s.A.transform.position = FxMath.V3(s.AX - d, s.Y, z);
        s.B.transform.position = FxMath.V3(s.BX + d, s.Y, z);
        bool full = s.T >= 1f;
        if (s.A.enabled == full) s.A.enabled = s.B.enabled = !full;
        if (i != Doors) return;
        float k = Smooth(s.T * DoorSec / RailSec);
        if (_guard && _guard.activeSelf != s.T > 0f) _guard.SetActive(s.T > 0f);
        if (k == _railShown) return;
        _railShown = k;
        int f = (int)(k * RailFrames + 0.5f) - 1;
        for (int r = 0; r < 2; r++)
        {
            if (RailNS[r]) { RailNS[r].enabled = k > 0f; RailNS[r].transform.localScale = FxMath.V3(1f, k, 1f); }
            if (!RailWE[r]) continue;
            RailWE[r].enabled = f >= 0;
            if (f >= 0 && SideArt() is { } art) RailWE[r].sprite = art[f];
        }
    }

    // 毎フレーム (ロビー): 決まった形へ戸を動かす
    private static void DockTick(float dt)
    {
        for (int i = 0; i < ShutterN; i++)
        {
            var s = Shut[i];
            float to = (_shutMask >> i & 1) != 0 ? 1f : 0f;
            if (s.T == to) continue;
            s.T = to > s.T ? FxMath.Min(1f, s.T + dt / s.Sec) : FxMath.Max(0f, s.T - dt / s.Sec);
            Pose(i);
        }
        if (Shut[Doors].T > 0f && _lobbyTick % 3 == 0) KeepOut();
    }

    // 柵の内に取り残された自分を、いちばん近い縁の外へ出す (押した時に乗っていた人・同じ瞬間に踏み込んだ人)
    private static void KeepOut()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || Teleport.Pending) return;
        Vector2 f = lp.GetTruePosition();
        float x = f.x - Cx, y = f.y - Cy;
        if (!OnDoors(x, y)) return;
        float l = x - WellX0, r = WellX1 - x, d = y - WellY0, u = WellY1 - y, m = FxMath.Min(FxMath.Min(l, r), FxMath.Min(d, u)), off = GuardGap + 0.3f;
        if (m == u) y = WellY1 + off;
        else if (m == d) y = WellY0 - GuardSouth - 0.27f;
        else if (m == l) x = WellX0 - off;
        else x = WellX1 + off;
        Teleport.Self(new Vector2(Cx + x, Cy + y + BodyLift));
    }

    private static bool OnDoors(float x, float y) => x > WellX0 - GuardGap && x < WellX1 + GuardGap && y > WellY0 - GuardGap && y < WellY1 + GuardGap;

    private static bool SomeoneOnDoors()
    {
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || p.Data == null || p.Data.Disconnected) continue;
            var f = p.GetTruePosition();
            if (OnDoors(f.x - Cx, f.y - Cy)) return true;
        }
        return false;
    }

    // 誘導の灯りが手前から奥へ流れる・動いている間は信号が回る・開いた口から街の赤い明かりが差す
    private static void DockGlimmer(float now)
    {
        var s = Shut[Doors];
        float open = s.Open;
        if (s.T <= 0f && _dockDark) return;
        _dockDark = s.T <= 0f;
        for (int i = 0; i < GuideN; i++)
        {
            if (!Guide[i]) continue;
            float p = now * 1.1f + i / 2 / 6f, w = 1f - (p - System.MathF.Floor(p));
            Guide[i].color = FxMath.Rgba(0.45f, 0.92f, 1f, open * (0.12f + 0.75f * w * w * w));
        }
        bool moving = s.T > 0f && s.T < 1f;
        for (int i = 0; i < 2; i++)
        {
            if (!Signal[i]) continue;
            float w = FxMath.Sin(now * 7f + i * 3.14159f);
            Signal[i].color = moving ? FxMath.Rgba(1f, 0.5f, 0.12f, 0.2f + 0.75f * FxMath.Max(0f, w)) : FxMath.Rgba(1f, 0.25f, 0.14f, 0.4f * open);
        }
        if (_wellGlow) _wellGlow.color = FxMath.Rgba(1f, 1f, 1f, open);
        if (_cityGlow) _cityGlow.color = FxMath.Rgba(1f, 0.16f, 0.08f, open * (0.075f + 0.012f * FxMath.Sin(now * 0.8f)));
    }

    // ---- 操作盤 ----

    // 同じ版の人どうしだけの部屋の状態。ホストが代わっても、全員が同じ値を持っているのでそのまま続く
    private static readonly RemoteCall<byte> LeverCall = new("Hangar.Lever", Route.ToHost, (w, v) => w.Write(v), r => r.ReadByte(), HostLever, perSecond: 4);
    private static readonly RemoteCall<byte> ShutterCall = new("Hangar.Shutters", Route.HostToAll, (w, v) => w.Write(v), r => r.ReadByte(), (_, m) => SetShutters(m, false));

    private static bool Reaches(PlayerControl p, int i, float slack)
    {
        ref readonly var c = ref Things[Lever(i)];
        var f = p.GetTruePosition();
        float x = f.x - Cx - (c.X0 + c.X1) * 0.5f, y = f.y - Cy - c.Y0;
        return FxMath.Abs(x) < UseX + slack && y < UseUp + slack && y > -UseDown - slack;
    }

    private static readonly int[] _levers = { -1, -1 };
    private static int Lever(int i)
    {
        if (_levers[i] < 0) _levers[i] = System.Array.FindIndex(Things, t => t.Name == (i == Doors ? "ctlDoor" : "ctlPane"));
        return _levers[i];
    }

    // 自分が使える操作盤 (無ければ -1)。ShutterN 以上 = 蓋のカード読み取り機
    internal static int LeverNear()
    {
        if (!_lobbyRoot || _lobbyShow < 1f) return -1;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || !lp.CanMove) return -1;
        for (int i = 0; i < ShutterN; i++) if (Reaches(lp, i, 0f)) return i;
        int k = ReaderNear(lp);
        return k < 0 ? -1 : ShutterN + k;
    }

    internal static void Pull(int i)
    {
        long now = Environment.TickCount64;
        if (i < 0 || now - _askedAt < 400) return;
        _askedAt = now;
        if (i >= ShutterN) { UseReader(i - ShutterN); return; }
        if (i == Doors && (_shutMask & 1) == 0 && SomeoneOnDoors())
        {
            Hearing.Self("station_up", 0.5f, 0.6f);
            PortKit.Notice(new Text("Hangar.DoorBlocked"));
            return;
        }
        Hearing.Self("hangar_lever", 0.7f);
        LeverCall.Send((byte)i);
    }

    private static void HostLever(PlayerControl who, byte i)
    {
        if (!who || i >= ShutterN || !_lobbyRoot || !Reaches(who, i, HostSlack)) return;
        var s = Shut[i];
        if (s.T != ((_shutMask >> i & 1) != 0 ? 1f : 0f)) return; // 動いている間と、動き出す直前 (同じ瞬間に 2 人が引いた時) は受け付けない
        if (i == Doors && (_shutMask & 1) == 0 && SomeoneOnDoors()) return;
        byte m = (byte)(_shutMask ^ 1 << i);
        ShutterCall.Send(m);
        SetShutters(m, true);
    }

    // 後から入った同じ版の人へ (設定と一緒に送る)
    internal static void SendShutters(int clientId)
    {
        if (_shutMask != 0 && LobbyBehaviour.Instance) ShutterCall.Send(_shutMask, clientId);
    }

    private static void SetShutters(byte mask, bool _)
    {
        if (ShipStatus.Instance) return;
        int diff = mask ^ _shutMask;
        _shutMask = mask;
        if (!_lobbyRoot) return;
        if ((diff & 1) != 0) DockSound(Doors, (mask & 1) != 0);
        if ((diff & 2) != 0) DockSound(Panes, (mask & 2) != 0);
    }

    private static void DockSound(int i, bool open)
    {
        if (i == Doors) Hearing.At(open ? "hangar_dock_open" : "hangar_dock_close", Cx + (WellX0 + WellX1) * 0.5f, Cy + (WellY0 + WellY1) * 0.5f, 18f, 0.95f);
        else Hearing.At("hangar_pane", Cx + (PaneX0 + PaneX1) * 0.5f, Cy + PaneY0, 12f, 0.7f, pitch: open ? 1f : 0.92f);
    }

    internal static string DockDescribe() => $"mask={_shutMask} doors={Shut[Doors].T:0.00} panes={Shut[Panes].T:0.00} guard={(bool)_guard && _guard.activeSelf} rail={_railShown:0.00} near={LeverNear()} blocked={(_lobbyRoot ? SomeoneOnDoors() : false)}";

    // ---- 使用ボタン: 操作盤の前では、本編の狙いが無い時だけ点けて受け取る ----
    private static readonly int PercentId = Shader.PropertyToID("_Percent");
    private static bool _useLit, _lightNow, _darkNow;
    private static float _percentWas;

    internal static bool UseTarget(ref IUsable target)
    {
        _lightNow = _darkNow = false;
        if (!_lobbyRoot && !_useLit) return true;
        // ペットを連れていると、そばのペットが本編の狙いになる。操作盤の前では操作盤を先にする
        if (target != null && IsPet(target) && LeverNear() >= 0) target = null;
        bool on = target == null && LeverNear() >= 0;
        if (on && _useLit) return false;            // 点けたまま
        if (on) _lightNow = true;
        else if (_useLit) { _useLit = false; _darkNow = target == null; }
        return true;
    }

    internal static void PetToggle(ref IUsable target, ref bool petNear)
    {
        if (!_lobbyRoot || !petNear || target != null && !IsPet(target) || LeverNear() < 0) return;
        target = null;
        petNear = false;
    }

    private static bool IsPet(IUsable u)
    {
        try { return u.TryCast<PetBehaviour>() != null; }
        catch { return false; }
    }

    // 部屋を抜けた: 次の部屋へ前の部屋の戸の状態を持ち込まない
    internal static void ForgetRoom() => _shutMask = 0;

    internal static void UseTargetDone(UseButton b)
    {
        if (!_lightNow && !_darkNow || !b) return;
        var mat = b.graphic ? b.graphic.material : null;
        if (_lightNow)
        {
            b.SetEnabled();
            if (mat) { _percentWas = mat.GetFloat(PercentId); mat.SetFloat(PercentId, 0f); }
            _useLit = true;
        }
        else if (mat) mat.SetFloat(PercentId, _percentWas);
        _lightNow = _darkNow = false;
    }

    internal static bool UseClick(UseButton b)
    {
        if (!_useLit || !b || !b.isActiveAndEnabled || b.currentTarget != null) return false;
        int i = LeverNear();
        if (i < 0) return false;
        Pull(i);
        return true;
    }
}

[HarmonyPatch(typeof(UseButton), nameof(UseButton.SetTarget))]
internal static class HangarUseTargetPatch
{
    public static bool Prefix(ref IUsable target) => Hangar.UseTarget(ref target);
    public static void Postfix(UseButton __instance) => Hangar.UseTargetDone(__instance);
}

[HarmonyPatch(typeof(UseButton), nameof(UseButton.DoClick))]
internal static class HangarUseClickPatch
{
    public static bool Prefix(UseButton __instance) => !Hangar.UseClick(__instance);
}

// 操作盤の前では、使用ボタンをペットのボタンに替えさせない (引数 = 狙い・ペットを連れているか・ペットがそばにいるか)
[HarmonyPatch(typeof(HudManager), nameof(HudManager.ToggleUseAndPetButton))]
internal static class HangarPetTogglePatch
{
    public static void Prefix(ref IUsable __0, ref bool __2) => Hangar.PetToggle(ref __0, ref __2);
}
