using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の、上下の階をつなぐはしご。
//   使う・届く・待ち時間・全員への知らせは本編のはしご (Ladder と RpcClimbLadder) のまま。本編の動きは 2 つの端の間をまっすぐ歩かせる
//   だけで、離して置いた 2 つの階の間は渡れないので、登り降りの動きだけを各端末がここで進める。
//   下りる = 手すりの間を抜けて穴へ沈む → 下の階の天井の口から現れて、壁のはしごを下りる。上りはその逆。
//   体が隠れる所は、その場所の床の絵と同じ絵を体の手前に重ねて作る。どちらも人が立てない所なので、ほかの人は隠れない
internal static class SkyLadders
{
    private const float HoleDeep = 0.62f, HoleHalf = 0.5f, FaceH = 1.45f; // 穴の奥行きと半幅・下の階の壁の高さ
    private const float BodyLift = 0.3636f;
    private const float SinkTo = 1.3f, RiseTo = 1.6f;       // 体がすっかり隠れる深さ・高さ
    private const float StepSec = 0.2f, SinkSec = 0.55f, FallSec = 0.75f; // 乗り口と穴の間・穴の中・壁のはしご
    private const float FadeSec = 0.12f, OpenSec = 0.2f;    // 階が替わる所で自分の画面を暗くする
    private const float VeilZ = 20f;                        // HUD のどの部品よりも奥
    private const float PatchDown = 1.6f, PatchUp = 1.7f, PatchHalf = 0.7f;
    private const float ArtPpu = 100f, ArtW = 160f, ArtH = 240f;
    private const float RungSec = 0.19f, RungRange = 7f, RungVol = 0.4f;
    private const float Thrown = 0.6f;                      // 自分が置いた所からこれだけ離れていたら、ほかの処理 (会議・能力) が動かした
    private const int Ana = 0, Mae = 1, Tesuri = 2, Hashigo = 3, Waku = 4;

    private sealed class Rung
    {
        public float X, Hole, Top, Foot, Wall; // 穴の手前の縁・上の乗り口・下の乗り口・下の壁
        public Ladder Upper, Lower;
        public SpriteRenderer Lid;
        public bool Shut;
        public float LidT;
        public float UpperZ, LowerZ; // 登り降りの間の体の奥行き
    }

    private sealed class Climber
    {
        public PlayerControl Pc;
        public Rung At;
        public bool Down, Moved;
        public float T, X0, Y0, LastX, LastY, NextRung;
    }

    private static readonly List<Rung> Rungs = new();
    private static readonly List<Climber> Live = new();
    private static ShipStatus _ship;
    private static GameObject _root;
    private static Il2CppReferenceArray<Ladder> _was;
    private static Sprite _sheet, _black;
    private static SpriteRenderer _veil;

    // 床の絵から、その範囲と重なる分を切り出す (x0, y0 は切り出した絵の左下の角に替わる)
    internal delegate Sprite Floor(ref float x0, ref float y0, float x1, float y1);
    internal static int Climbs, Broken; // 計器: 登り降りした回数・途中で止めた回数

    // ---- 下りた先の区画が閉じている間のふた (SkyGates) ----

    private const float LidSec = 0.9f;
    private static Sprite[] _lidArt;

    internal static void BuildLids(Sprite[] art, Material mat)
    {
        _lidArt = art;
        foreach (var r in Rungs)
            r.Lid = Put(_root, "LadderLid", null, r.X, r.Hole, Athanasios.FrontZ - 0.001f, mat);
    }

    internal static void Lid(int i, bool shut, bool now)
    {
        if (i >= Rungs.Count) return;
        var r = Rungs[i];
        r.Shut = shut;
        if (now) r.LidT = shut ? 1f : 0f;
        // 使える物の一覧は当たりから集まるので、当たりごと消すと乗れなくなる
        if (r.Upper) r.Upper.gameObject.SetActive(!shut);
        if (r.Lower) r.Lower.gameObject.SetActive(!shut);
        ShowLid(r);
    }

    internal static bool IsShut(int i) => i < Rungs.Count && Rungs[i].Shut;

    internal static void AddWays()
    {
        for (int i = 0; i < Rungs.Count; i++) SkyWays.Add(FxMath.V2(Rungs[i].X, Rungs[i].Top), FxMath.V2(Rungs[i].X, Rungs[i].Foot), i);
    }

    internal static void TickLids()
    {
        foreach (var r in Rungs)
        {
            float to = r.Shut ? 1f : 0f;
            if (r.LidT == to) continue;
            float step = Time.fixedDeltaTime / LidSec;
            r.LidT = r.Shut ? FxMath.Min(1f, r.LidT + step) : FxMath.Max(0f, r.LidT - step);
            ShowLid(r);
        }
    }

    private static void ShowLid(Rung r)
    {
        if (!r.Lid || _lidArt == null) return;
        r.Lid.sprite = r.LidT <= 0f ? null : _lidArt[(int)(r.LidT * (_lidArt.Length - 1) + 0.5f)];
    }

    // E <番号> <x> <穴の手前の縁> <上の乗り口> <下の乗り口> <下の壁>
    internal static void Add(float x, float hole, float top, float foot, float wall) =>
        Rungs.Add(new Rung { X = x, Hole = hole, Top = top, Foot = foot, Wall = wall });

    // 間取りを読み終えた後
    internal static void Begin(GameObject root, ShipStatus ship, Material mat, Floor floor)
    {
        if (Rungs.Count == 0) return;
        _sheet = ButtonIcons.Decode("MapArt", "ath_hashigo", ArtPpu, FxMath.V2(0f, 0f));
        Material lit = null; // 近づいた時に縁が光る材質
        foreach (var c in ship.GetComponentsInChildren<SystemConsole>(true))
            if (c && c.Image && c.Image.sharedMaterial) { lit = c.Image.sharedMaterial; break; }
        var all = new Il2CppReferenceArray<Ladder>((long)(Rungs.Count * 2));
        for (int i = 0; i < Rungs.Count; i++)
        {
            var r = Rungs[i];
            float upper = (r.Hole + BodyLift) / 1000f, lower = (r.Wall + FaceH + PatchUp + BodyLift) / 1000f;
            r.UpperZ = upper + 0.0004f;
            r.LowerZ = lower + 0.0006f;
            Cover(root, floor, r.X, r.Hole - PatchDown, r.Hole, upper, mat);
            Cover(root, floor, r.X, r.Wall + FaceH, r.Wall + FaceH + PatchUp, lower, mat);
            Piece(root, Ana, r.X, r.Hole - 0.2f, Athanasios.FrontZ, mat);
            Piece(root, Mae, r.X, r.Hole - 0.2f, upper - 0.00002f, mat);
            var bars = Piece(root, Tesuri, r.X, r.Hole - 0.2f, upper + 0.0007f, lit ? lit : mat);
            var steps = Piece(root, Hashigo, r.X, r.Wall - 0.3f, lower + 0.0012f, lit ? lit : mat);
            Piece(root, Waku, r.X, r.Wall - 0.3f, lower - 0.00002f, mat);
            r.Upper = Make(root, (byte)(i * 2), true, r.X, r.Top, bars);
            r.Lower = Make(root, (byte)(i * 2 + 1), false, r.X, r.Foot, steps);
            r.Upper.Destination = r.Lower;
            r.Lower.Destination = r.Upper;
            all[i * 2] = r.Upper;
            all[i * 2 + 1] = r.Lower;
        }
        _ship = ship;
        _root = root;
        _was = ship.Ladders;
        ship.Ladders = all;
    }

    private static Ladder Make(GameObject root, byte id, bool top, float x, float y, SpriteRenderer art)
    {
        var go = new GameObject("SkyLadder" + id) { layer = LayerMask.NameToLayer("ShortObjects") };
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3(x, y, 0f);
        var hit = go.AddComponent<CircleCollider2D>();
        hit.isTrigger = true;
        hit.radius = 0.4f;
        var l = go.AddComponent<Ladder>();
        l.Id = id;
        l.IsTop = top;
        l.Image = art;
        l.SpotArea = art;
        return l;
    }

    // 床の絵が無い所 (船の外の真っ黒な所) は黒い板で隠し、絵のある分だけをその手前に重ねる
    private static void Cover(GameObject root, Floor floor, float x, float y0, float y1, float z, Material mat)
    {
        if (!_black)
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            for (int i = 0; i < 16; i++) tex.SetPixel(i & 3, i >> 2, Color.black);
            tex.Apply();
            _black = Sprite.Create(tex, new Rect(0f, 0f, 4f, 4f), FxMath.V2(0f, 0f), 4f, 0, SpriteMeshType.FullRect);
        }
        Put(root, "LadderDark", _black, x - PatchHalf, y0, z + 0.00001f, mat).transform.localScale = FxMath.V3(PatchHalf * 2f, y1 - y0, 1f);
        float left = x - PatchHalf, low = y0;
        var sp = floor(ref left, ref low, x + PatchHalf, y1);
        if (sp) Put(root, "LadderCover", sp, left, low, z, mat);
    }

    private static SpriteRenderer Piece(GameObject root, int k, float x, float y, float z, Material mat)
    {
        if (!_sheet) return Put(root, "Ladder" + k, null, x, y, z, mat);
        var sp = Sprite.Create(_sheet.texture, new Rect(k * ArtW, 0f, ArtW, ArtH), FxMath.V2(0.5f, 0f), ArtPpu, 0, SpriteMeshType.FullRect);
        return Put(root, "Ladder" + k, sp, x, y, z, mat);
    }

    private static SpriteRenderer Put(GameObject root, string name, Sprite sp, float x, float y, float z, Material mat)
    {
        var go = new GameObject(name) { layer = root.layer };
        go.transform.SetParent(root.transform, false);
        go.transform.position = FxMath.V3(x, y, z);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = sp;
        if (mat) sr.sharedMaterial = mat;
        return sr;
    }

    private static Rung Of(Ladder l)
    {
        if (_was == null && !_ship || !l) return null;
        foreach (var r in Rungs)
            if (r.Upper && r.Upper.Pointer == l.Pointer || r.Lower && r.Lower.Pointer == l.Pointer) return r;
        return null;
    }

    // 新しい知らせか (遅れて届いた古い物は使わない)
    internal static bool Fresh(PlayerPhysics body, byte sid)
    {
        byte ahead = (byte)(sid - body.lastClimbLadderSid);
        if (ahead == 0 || ahead > 127) return false;
        body.lastClimbLadderSid = sid;
        return true;
    }

    // 体をこちらで動かす間の形にする (Free で戻す)
    internal static void Seize(PlayerControl pc)
    {
        pc.MyPhysics.ResetMoveState(true);
        pc.onLadder = true;
        pc.moveable = false;
        if (pc.Collider) pc.Collider.enabled = false;
        if (pc.NetTransform) pc.NetTransform.SetPaused(true);
    }

    // 本編のはしごの知らせを受けた時 (全員の端末)。false = この船のはしごではない
    internal static bool Take(PlayerPhysics body, Ladder from, byte sid)
    {
        if (!Athanasios.On) return false;
        var r = Of(from);
        if (r == null) return false;
        if (!Fresh(body, sid)) return true;
        var pc = body.myPlayer;
        if (!pc || pc.Data == null) return true;
        Drop(pc);
        Seize(pc);
        body.StartClimb(from.IsTop);
        var p = pc.transform.position;
        Live.Add(new Climber { Pc = pc, At = r, Down = from.IsTop, X0 = p.x, Y0 = p.y, LastX = p.x, LastY = p.y });
        from.SetDestinationCooldown();
        Climbs++;
        return true;
    }

    // PlayerPhysics.LateUpdate の後 (本編が奥行きを足元の y から決めた後に、ここの位置と奥行きを書く)
    internal static void Step(PlayerPhysics body)
    {
        if (Live.Count == 0 || !body) return;
        for (int i = 0; i < Live.Count; i++)
        {
            var c = Live[i];
            if (!c.Pc || c.Pc.MyPhysics != body) continue;
            if (!Move(c, body)) Live.RemoveAt(i);
            return;
        }
    }

    private static bool Move(Climber c, PlayerPhysics body)
    {
        var pc = c.Pc;
        var now = pc.transform.position;
        if (!Athanasios.On || !pc.onLadder || Mathf.Abs(now.x - c.LastX) + Mathf.Abs(now.y - c.LastY) > Thrown)
        {
            Broken++;
            Free(pc);
            return false;
        }
        c.T += Time.deltaTime;
        var r = c.At;
        const float total = StepSec + SinkSec + FallSec;
        bool mine = pc == PlayerControl.LocalPlayer;
        float turn = c.Down ? StepSec + SinkSec : FallSec; // 階が替わる時刻
        if (mine) Veil(c.T < turn ? 1f - (turn - c.T) / FadeSec : 1f - (c.T - turn) / OpenSec);
        if (c.T >= total)
        {
            float end = (c.Down ? r.Foot : r.Top) + BodyLift;
            pc.transform.position = FxMath.V3(r.X, end, end / 1000f);
            Free(pc);
            if (mine) Teleport.Self(FxMath.V2(r.X, end)); // 途中から見ていた人や、知らせを取りこぼした人の画面も合わせる
            return false;
        }
        // 上の階での進み (0 = 乗り口・1 = 穴の中) と、下の階での進み (0 = 天井の上・1 = 足元)
        bool upper = c.Down ? c.T < turn : c.T >= turn;
        float x, foot, z;
        if (upper)
        {
            float s = c.Down ? c.T : total - c.T, inside = r.Hole + HoleDeep * 0.5f;
            if (s < StepSec)
            {
                float u = Ease(s / StepSec), sx = c.Down ? c.X0 : r.X, sy = c.Down ? c.Y0 - BodyLift : r.Top;
                x = sx + (r.X - sx) * u;
                foot = sy + (inside - sy) * u;
                z = u < 0.5f ? (foot + BodyLift) / 1000f : r.UpperZ;
            }
            else
            {
                x = r.X;
                foot = inside - SinkTo * ((s - StepSec) / SinkSec);
                z = r.UpperZ;
            }
        }
        else
        {
            float u = c.Down ? (c.T - turn) / FallSec : 1f - c.T / FallSec;
            x = r.X;
            if (!c.Down && c.T < 0.12f) x = c.X0 + (r.X - c.X0) * (c.T / 0.12f);
            foot = r.Wall - 0.12f + RiseTo * (1f - u);
            z = r.LowerZ;
        }
        if (mine && !c.Moved && c.T >= turn)
        {
            c.Moved = true;
            Athanasios.MoveCamera(0f, foot + BodyLift - now.y);
        }
        if (c.T >= c.NextRung)
        {
            c.NextRung += RungSec;
            Hearing.At("hangar_step_" + (1 + (int)FxMath.Range(0f, 3.99f)), x, foot, RungRange, RungVol, pc, pitch: FxMath.Range(1.15f, 1.3f));
        }
        c.LastX = x;
        c.LastY = foot + BodyLift;
        pc.transform.position = FxMath.V3(c.LastX, c.LastY, z);
        if (mine) Light(pc, Look(c, FxMath.V2(x, foot)).y - foot);
        if (body.body) body.body.velocity = Vector2.zero;
        return true;
    }

    private static float Ease(float u) => u * u * (3f - 2f * u);

    // 階が替わる一瞬、景色だけを暗くする板 (操作ボタンは隠さない)。濃さは登り降りの進みだけで決まる
    internal static void Veil(float a)
    {
        if (a <= 0f)
        {
            if (_veil && _veil.enabled) _veil.enabled = false;
            return;
        }
        var hud = Vanilla.Hud;
        if (!hud || !hud.UICamera || !_black) return;
        if (!_veil)
        {
            var go = new GameObject("MrpLadderVeil") { layer = hud.gameObject.layer };
            go.transform.SetParent(hud.transform, false);
            _veil = go.AddComponent<SpriteRenderer>();
            _veil.sprite = _black;
        }
        float h = hud.UICamera.orthographicSize * 2f + 1f, w = h * hud.UICamera.aspect + 1f;
        _veil.transform.localPosition = FxMath.V3(-w * 0.5f, -h * 0.5f, VeilZ);
        _veil.transform.localScale = FxMath.V3(w, h, 1f);
        _veil.color = new Color(1f, 1f, 1f, a < 1f ? a : 1f);
        _veil.enabled = true;
    }

    internal static void Free(PlayerControl pc)
    {
        if (!pc) return;
        pc.onLadder = false;
        pc.moveable = true;
        if (pc.Collider) pc.Collider.enabled = true;
        if (pc == PlayerControl.LocalPlayer)
        {
            Light(pc, 0f);
            Veil(0f);
        }
        if (pc.NetTransform) pc.NetTransform.SetPaused(false);
        if (pc.MyPhysics) pc.MyPhysics.ResetAnimState();
    }

    // 登り降りをやめさせ、近い方の端に立たせる。会議が始まる時と倒される時 (隠れた所に死体が残らないように)
    internal static void Drop(PlayerControl pc)
    {
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var c = Live[i];
            if (c.Pc && pc && c.Pc != pc) continue;
            Live.RemoveAt(i);
            if (!c.Pc) continue;
            Broken++;
            bool below = c.LastY < (c.At.Hole + c.At.Wall) * 0.5f;
            float y = (below ? c.At.Foot : c.At.Top) + BodyLift;
            c.Pc.transform.position = FxMath.V3(c.At.X, y, y / 1000f);
            Free(c.Pc);
            if (c.Pc != PlayerControl.LocalPlayer) continue;
            if (!c.Moved && below != (c.Y0 < (c.At.Hole + c.At.Wall) * 0.5f)) Athanasios.MoveCamera(0f, y - c.LastY);
        }
    }

    internal static void Clear()
    {
        Drop(null);
        if (_ship) _ship.Ladders = _was;
        _ship = null;
        _was = null;
        Rungs.Clear();
        Scrap(ref _sheet);
        Scrap(ref _black);
        if (_veil) UnityEngine.Object.Destroy(_veil.gameObject);
        _veil = null;
    }

    private static void Scrap(ref Sprite s)
    {
        if (s)
        {
            var tex = s.texture;
            UnityEngine.Object.Destroy(s);
            if (tex) UnityEngine.Object.Destroy(tex);
        }
        s = null;
    }

    // 自分が登り降りしている間、周りを見る所。体は穴の中や天井の上へ動くが、目は穴の口とはしごの前に残す
    // (体に付いて行くと、手前の家の屋根が開いたり、壁の向こうの部屋が見えたりする)
    internal static bool Eye(ref Vector2 foot)
    {
        if (Live.Count == 0) return false;
        foreach (var c in Live)
        {
            if (c.Pc != PlayerControl.LocalPlayer) continue;
            foot = Look(c, foot);
            return true;
        }
        return false;
    }

    private static Vector2 Look(Climber c, Vector2 foot)
    {
        var r = c.At;
        float y = foot.y;
        if (y > (r.Hole + r.Wall) * 0.5f) { if (y < r.Hole + HoleDeep) y = r.Hole + HoleDeep; }
        else if (y > r.Wall - 0.12f) y = r.Wall - 0.12f;
        return FxMath.V2(foot.x, y);
    }

    private static void Light(PlayerControl pc, float up)
    {
        var l = pc.lightSource;
        if (!l) return;
        var at = pc.Collider.offset;
        l.transform.localPosition = FxMath.V3(at.x, at.y + up, l.transform.localPosition.z);
    }

    internal static string Describe() => $"ladders={Rungs.Count} climbs={Climbs} broken={Broken} climbing={Live.Count}";
}

[HarmonyPatch(typeof(PlayerPhysics))]
internal static class SkyLadderBodyPatch
{
    [HarmonyPatch(nameof(PlayerPhysics.ClimbLadder)), HarmonyPrefix]
    public static bool Climb(PlayerPhysics __instance, [HarmonyArgument(0)] Ladder source, [HarmonyArgument(1)] byte climbLadderSid) =>
        !SkyLadders.Take(__instance, source, climbLadderSid) && !SkyGears.Take(__instance, source, climbLadderSid);

    [HarmonyPatch(nameof(PlayerPhysics.LateUpdate)), HarmonyPostfix]
    public static void Late(PlayerPhysics __instance)
    {
        SkyLadders.Step(__instance);
        SkyGears.Step(__instance);
    }
}

[HarmonyPatch(typeof(PlayerControl))]
internal static class SkyLadderStopPatch
{
    [HarmonyPatch(nameof(PlayerControl.MurderPlayer)), HarmonyPrefix]
    public static void Murder(PlayerControl __instance, [HarmonyArgument(0)] PlayerControl target)
    {
        if (!target) return;
        SkyEcho.OnKill(__instance, target);
        SkyLadders.Drop(target);
        SkyGears.Drop(target);
    }

    [HarmonyPatch(nameof(PlayerControl.StartMeeting)), HarmonyPrefix]
    public static void Meeting()
    {
        SkyLadders.Drop(null);
        SkyGears.OnMeeting();
        SkyEcho.OnMeeting();
    }
}
