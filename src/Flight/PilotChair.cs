using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 戦いの間、席の人の体を航行の部屋の操縦席に座らせる (全員の端末で・見た目だけ)。
// 本当の位置は椅子の手前の床に置き、体の絵だけを椅子の上へずらす。両手は舵輪を握り、船が曲がると握ったまま回る。
// 体は船の加速と傾きに合わせて前後へ揺れ、椅子に押し付けられる。引き下ろされる時は PullFree がここから引き継ぐ
internal static class PilotChair
{
    internal const string Clip = "seated";

    // 左右反転していないスケルドの座標 (前 = +x)。腰を乗せる所・体の本当の位置 (椅子の手前の床・足元)・舵輪の 2 つの握り
    private const float HipX = 18.08f, HipY = -4.69f, FloorX = 17.95f, FloorY = -5.28f;
    private const float GripX = 18.515f, GripFarY = -4.31f, GripNearY = -4.64f;
    private const float HipPx = -6f, HipPy = 64f; // 座った絵の腰 (絵の原点から・x は前が +・y は下が +)
    private const float HopFor = 0.42f, HopH = 0.32f;
    private const float Ppu = 100f;

    private static int _who = -1;
    private static float _at, _fromX, _fromY, _frame;
    private static Transform _far, _near;
    private static float _handMul = 1f, _handK, _letGo = -1f;
    private static bool _pulled;

    // 体を今、椅子へずらして見せている分 (引き下ろしの始めの位置)
    internal static float OffX { get; private set; }
    internal static float OffY { get; private set; }

    // スケルド以外のマップでは、置いたスケルドの複製の中の同じ所
    internal static Vector2 Floor => new(FloorX * ShipMotion.Nose + SkeldCopy.Ox, FloorY + SkeldCopy.Oy);

    // 席の人が替わった (全員の端末で)。-1 = 空いた
    internal static void Sit(int pid)
    {
        if (_who == pid) return;
        Leave();
        _who = pid;
        _pulled = false;
        _letGo = -1f;
        _at = Time.time;
        OffX = OffY = 0f;
        _frame = 2f;
        var pc = pid >= 0 ? PortKit.ById((byte)pid) : null;
        if (!pc) return;
        Vector3 p = pc.transform.position;
        _fromX = p.x;
        _fromY = p.y;
        Hearing.At("seat_grab", pc, 6f, 0.45f, pitch: 0.9f);
    }

    internal static void Leave()
    {
        if (_who >= 0)
        {
            // 手を離された体が椅子へ戻る途中なら、それもやめる (戻り終わると、誰もいない席の座り姿を流し続ける)
            PullFree.Drop((byte)_who);
            if (CrewFlip.ClipOf((byte)_who) == Clip) CrewFlip.Stop((byte)_who);
        }
        _who = -1;
        OffX = OffY = 0f;
        Scrap(ref _far);
        Scrap(ref _near);
    }

    private static void Scrap(ref Transform t)
    {
        if (t)
        {
            var sr = t.GetComponent<SpriteRenderer>();
            var m = sr ? sr.sharedMaterial : null;
            if (m && m != FxHands.PlayerMat()) Object.Destroy(m);
            Object.Destroy(t.gameObject);
        }
        t = null;
    }

    // 毎フレーム (CrewFlip が絵を書く前)
    internal static void LateTick()
    {
        if (_who < 0) return;
        try { TickCore(); }
        catch (System.Exception e)
        {
            Plugin.Logger.LogError($"[PilotChair] {e}");
            _who = -1;
            _far = _near = null;
        }
    }

    private static void TickCore()
    {
        if (!Battle.Active) { Leave(); return; }
        var pc = PortKit.ById((byte)_who);
        if (!pc || MeetingHud.Instance || RewindPlayback.Active) { ShowHands(false); return; }
        byte id = (byte)_who;
        float now = Time.time, nose = ShipMotion.Nose;
        if (PullFree.Holds(id))
        {
            _pulled = true;
            Hands(pc, now, nose, PullFree.Effort(id, out _, out _, out float peel) && peel > LetGoAt);
            return;
        }
        if (CrewFlip.ClipOf(id) != Clip)
        {
            // ほかの演出が体を使っている間は待つ
            if (CrewFlip.IsPlaying(id) || !CrewFlip.Play(pc, Clip)) { ShowHands(false); return; }
            CrewFlip.Face(id, nose < 0f);
            if (_pulled) { _pulled = false; _letGo = -1f; }
        }
        if (!CrewFlip.Rest(id, out var rest, out float k)) return;
        float px = k / Ppu;
        // 腰が座面に来るように、原点からずらす
        float tx = HipX * nose + SkeldCopy.Ox - nose * HipPx * px - rest.x, ty = HipY + SkeldCopy.Oy + HipPy * px - rest.y;
        float u = FxMath.Clamp01((now - _at) / HopFor), e = u * u * (3f - 2f * u);
        // 座る時: いた所から椅子へ跳び乗る (体の本当の位置はもう椅子の手前に来ている)
        float sx = (_fromX - pc.transform.position.x) * (1f - e) + tx * e, sy = (_fromY - pc.transform.position.y) * (1f - e) + ty * e + HopH * FxMath.Sin(FxMath.PI * u);
        OffX = tx;
        OffY = ty;
        // 船の動き: 加速で背もたれへ押し付けられ、減速と衝撃で前へのめる
        float push = -ShipMotion.X * nose, want = FxMath.Clamp(2f + push * 3.4f, 0f, 4f);
        _frame += (want - _frame) * FxMath.Min(1f, Time.deltaTime * 9f);
        CrewFlip.Pose(id, (int)(_frame + 0.5f));
        float shake = ShipMotion.Shake * 0.02f;
        CrewFlip.Shift(id, sx + shake * FxMath.Sin(now * 57f), sy + shake * FxMath.Sin(now * 43f + 1f), 0f);
        Hands(pc, now, nose, u < 0.75f);
    }

    internal const float LetGoAt = 0.3f; // 引き出された進みがここを越えると、手が舵輪から離れる

    // 舵輪を握る両手。船が曲がると、2 つの握りが輪の上を回る
    private static void Hands(PlayerControl pc, float now, float nose, bool off)
    {
        if (off)
        {
            if (_letGo < 0f) _letGo = now;
            if (now - _letGo > 0.1f || !_near) { ShowHands(false); return; }
        }
        else _letGo = -1f;
        if (!_near || !_far)
        {
            Scrap(ref _far);
            Scrap(ref _near);
            if (!Make(pc)) return;
        }
        bool shown = pc.Visible;
        ShowHands(shown);
        if (!shown) return;
        float turn = FxMath.Clamp(ShipMotion.Y, -1.2f, 1.2f) * 0.13f;
        float slip = off ? (now - _letGo) / 0.1f : 0f;
        Vector3 b = pc.transform.position;
        float ox = SkeldCopy.Ox, oy = SkeldCopy.Oy;
        Put(_far, GripX * nose + ox - nose * (0.02f + 0.16f * slip) + nose * turn * 0.25f, GripFarY + oy - turn * 0.55f, b.z - 0.0005f, nose);
        Put(_near, GripX * nose + ox - nose * (0.16f * slip) - nose * turn * 0.25f, GripNearY + oy - turn, b.z - 0.0006f, nose);
    }

    private static void Put(Transform t, float x, float y, float z, float nose)
    {
        t.position = FxMath.V3(x, y, z);
        t.localScale = FxMath.V3((nose < 0f ? -_handK : _handK) * _handMul, _handK * _handMul, 1f);
    }

    private static bool _handsOn;
    private static void ShowHands(bool on)
    {
        if (!_near || !_far || _handsOn == on) return;
        _handsOn = on;
        _near.gameObject.SetActive(on);
        _far.gameObject.SetActive(on);
    }

    private static bool Make(PlayerControl pc)
    {
        if (!CrewFlip.Rest(pc.PlayerId, out _, out float k)) return false;
        _far = PullFree.NewFist("MrpHelmFar", pc);
        _near = PullFree.NewFist("MrpHelmNear", pc);
        if (!_far || !_near) return false;
        _handMul = _near.localScale.x;
        _handK = k * 0.92f;
        _handsOn = true;
        return true;
    }

    internal static string Stat() => $"chair(who={_who} frame={_frame:0.0} off={OffX:0.00},{OffY:0.00} hands={_handsOn})";
}
