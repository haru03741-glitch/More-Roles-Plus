using System;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// 地形を壊す時の結果。Ok = 使えた (空振り・断られた時は false で Why に理由)
public readonly struct TerrainResult
{
    public readonly bool Ok;
    public readonly string Why;

    private TerrainResult(bool ok, string why)
    {
        Ok = ok;
        Why = why;
    }

    internal static TerrainResult Done(string what) => new(true, what);
    internal static TerrainResult Fail(string why) => new(false, why);
}

// 役職・機能から地形を壊す入口。同期 (ホストが決めて全員へ配る)・音・粉塵・水漏れ・家具・瓦礫はここから先で全部付く。
// 自分 (LocalPlayer) が壊す物は、その人の役職の TerrainPermit で使えるかを確かめる (客の依頼はホストも同じ判定で確かめる)。
// World〜 はプレイヤーでない壊れ方 (マップの出来事・時間で崩れる等)。ホストと一人の時だけ起こせる。
// 壊れた後に何かしたい時は TerrainBrokenEvent を受ける。
public static class TerrainApi
{
    // マップの出来事などプレイヤーでない破壊の PlayerId
    public const byte World = ResolvedDamage.NoActor;

    public static TerrainPermit LocalPermit
    {
        get
        {
            var lp = PlayerControl.LocalPlayer;
            return lp ? TerrainPermits.Of(lp.PlayerId) : TerrainPermit.None;
        }
    }

    // 向いている方向の壁をハンマーで叩く (振る動きの後に当たる)。force 0..1 = 振りの強さ。aim = 向きの指定 (null = 歩いている向き)
    public static TerrainResult Hammer(float force = 0.5f, Vector2? aim = null)
    {
        if (!Local(TerrainUse.Hammer, 0f, out var lp, out string why)) return TerrainResult.Fail(why);
        string res = HammerSwing.Swing(force, out bool ok, aim);
        if (!ok) return TerrainResult.Fail(res);
        TerrainPermits.Mark(lp.PlayerId, TerrainUse.Hammer);
        return TerrainResult.Done(res);
    }

    // 離れた所の壁を銃弾で削る。from から dir の向きの壁を削る (叩く手も一撃の音も出さない)。from は自分から許可の HitReach 以内。force 0..1
    // by = ボット (ホストが動かすダミー) の代わりに壊す時のそのダミー (null = 自分)
    public static TerrainResult Shoot(Vector2 from, Vector2 dir, float force = 0.3f, PlayerControl by = null)
    {
        if (!Local(TerrainUse.Hammer, 0f, by, out var lp, out string why)) return TerrainResult.Fail(why);
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        string res = Send(new DamageEvent(DamageKind.Gunfire, from, dir.normalized, 0f, Math.Clamp(force, 0f, 1f), Seed()), lp, out bool ok);
        if (!ok) return TerrainResult.Fail(res);
        TerrainPermits.Mark(lp.PlayerId, TerrainUse.Hammer);
        return TerrainResult.Done(res);
    }

    // 足元に爆弾を置く (導火線の後に爆発)
    public static TerrainResult Bomb(float radius)
    {
        if (!Local(TerrainUse.Bomb, radius, out var lp, out string why)) return TerrainResult.Fail(why);
        string res = BombFuse.Place(radius, out bool ok);
        if (!ok) return TerrainResult.Fail(res);
        TerrainPermits.Mark(lp.PlayerId, TerrainUse.Bomb);
        return TerrainResult.Done(res);
    }

    // その場で爆発させる (ロケット・自爆など)。pos は自分から MaxBlastDistance 以内。
    // dir と force (0..1) を付けると、その向きへ伸びた涙形に抜ける (0 = 円)
    public static TerrainResult Blast(Vector2 pos, float radius, Vector2 dir = default, float force = 0f, PlayerControl by = null)
    {
        if (!Local(TerrainUse.Blast, radius, by, out var lp, out string why)) return TerrainResult.Fail(why);
        Vector2 me = lp.GetTruePosition();
        float dx = pos.x - me.x, dy = pos.y - me.y;
        if (dx * dx + dy * dy > TerrainSync.MaxBlastDistance * TerrainSync.MaxBlastDistance)
            return TerrainResult.Fail(new Text("TerrainApi.TooFarAway"));
        string res = Send(new DamageEvent(DamageKind.Explosion, pos, dir, radius, Math.Clamp(force, 0f, 1f), Seed()), lp, out bool ok);
        if (!ok) return TerrainResult.Fail(res);
        TerrainPermits.Mark(lp.PlayerId, TerrainUse.Blast);
        return TerrainResult.Done(res);
    }

    // プレイヤーでない爆発 (ホストと一人の時だけ)
    public static TerrainResult WorldBlast(Vector2 pos, float radius, Vector2 dir = default, float force = 0f)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        radius = Math.Clamp(radius, 0.1f, TerrainPermit.MaxRadius);
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Explosion, pos, dir, radius, Math.Clamp(force, 0f, 1f), Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // プレイヤーでない打撃 (from から dir の向きの壁を叩く。ホストと一人の時だけ)
    public static TerrainResult WorldHit(Vector2 from, Vector2 dir, float force = 0.5f)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Blunt, from, dir.normalized, 0f, Math.Clamp(force, 0f, 1f), Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // 炎に焼かれ続けた壁 (from から dir の向きの壁の耐久を 1 削る。ホストと一人の時だけ)
    public static TerrainResult WorldBurn(Vector2 from, Vector2 dir)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Burn, from, dir.normalized, 0f, 0.5f, Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // 船がひしんで床にひびが走る (at から dir の向きへ長さ length・force 0..1 = 太さ。ホストと一人の時だけ)
    public static TerrainResult WorldStrain(Vector2 at, Vector2 dir, float length, float force)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Strain, at, dir.normalized, Math.Clamp(length, 0.3f, 7.9f), Math.Clamp(force, 0f, 1f), Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // ひしんだ壁が割れる (from から dir の向きの壁の耐久を削る。ホストと一人の時だけ)
    public static TerrainResult WorldBuckle(Vector2 from, Vector2 dir, float force = 0.5f)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Buckle, from, dir.normalized, 0f, Math.Clamp(force, 0f, 1f), Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // 押し (ロケットの反動・衝撃波など): 壁は壊さず、pos から dir の向きへ length までの扇形の水と小物を押す。
    // force 0..1 = 強さ。pos は自分から MaxBlastDistance 以内
    public static TerrainResult Push(Vector2 pos, Vector2 dir, float length, float force = 1f)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || lp.Data == null || lp.Data.IsDead) return TerrainResult.Fail(new Text("TerrainApi.OnlyWhileAlive"));
        if (!GameClock.ShipAlive) return TerrainResult.Fail(new Text("TerrainApi.OnlyDuringAGame"));
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        Vector2 me = lp.GetTruePosition();
        float dx = pos.x - me.x, dy = pos.y - me.y;
        if (dx * dx + dy * dy > TerrainSync.MaxBlastDistance * TerrainSync.MaxBlastDistance)
            return TerrainResult.Fail(new Text("TerrainApi.TooFarAway"));
        length = Math.Clamp(length, 0.1f, TerrainSync.MaxPushReach);
        string res = TerrainSync.Request(new DamageEvent(DamageKind.Push, pos, dir.normalized, length, Math.Clamp(force, 0f, 1f), Seed()), out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // プレイヤーでない押し (ホストと一人の時だけ)
    public static TerrainResult WorldPush(Vector2 pos, Vector2 dir, float length, float force = 1f)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        length = Math.Clamp(length, 0.1f, TerrainSync.MaxPushReach);
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Push, pos, dir.normalized, length, Math.Clamp(force, 0f, 1f), Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // 火を付ける (火炎瓶・火炎放射など): pos の半径 radius の床に熱を足す。heat 0..1 = 強さ (1 = 金属の床の塗装まで一瞬燃える)。
    // 燃え広がるかは床の材質次第 (木・草・油・配線はよく燃え、金属の床は燃えない)
    public static TerrainResult Ignite(Vector2 pos, float radius, float heat = 1f) => Fire(DamageKind.Ignite, pos, radius, heat);

    // 油をまく: pos の半径 radius の床を油にする (amount 0..1)。火が付くとよく燃え、水を掛けると噴き上がる
    public static TerrainResult Spill(Vector2 pos, float radius, float amount = 1f) => Fire(DamageKind.Spill, pos, radius, amount);

    // 放水 (消火・水を使う役職など): pos から dir の側へ、水漏れと同じ量の水をしばらく噴き出す。壁は壊さない
    public static TerrainResult Water(Vector2 pos, Vector2 dir)
    {
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        if (!Local(TerrainUse.Water, 0f, out var lp, out string why)) return TerrainResult.Fail(why);
        Vector2 me = lp.GetTruePosition();
        float dx = pos.x - me.x, dy = pos.y - me.y;
        if (dx * dx + dy * dy > TerrainSync.MaxBlastDistance * TerrainSync.MaxBlastDistance)
            return TerrainResult.Fail(new Text("TerrainApi.TooFarAway"));
        string res = TerrainSync.Request(new DamageEvent(DamageKind.Water, pos, dir.normalized, 0f, 0f, Seed()), out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // 壁の中の配管を裂く: 壁の面の pos から dir (部屋の側) へ、水漏れと同じ量の水をしばらく噴き出す。壁は壊さない (配管の絵が出る)
    public static TerrainResult BurstPipe(Vector2 pos, Vector2 dir)
    {
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        if (!Local(TerrainUse.Water, 0f, out var lp, out string why)) return TerrainResult.Fail(why);
        Vector2 me = lp.GetTruePosition();
        float dx = pos.x - me.x, dy = pos.y - me.y;
        if (dx * dx + dy * dy > TerrainSync.MaxBlastDistance * TerrainSync.MaxBlastDistance)
            return TerrainResult.Fail(new Text("TerrainApi.TooFarAway"));
        string res = TerrainSync.Request(new DamageEvent(DamageKind.Water, pos, dir.normalized, 0f, 1f, Seed()), out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // プレイヤーでない放水 (ホストと一人の時だけ・水の仕掛けなど)
    public static TerrainResult WorldWater(Vector2 pos, Vector2 dir)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Water, pos, dir.normalized, 0f, 0f, Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // 浸水 (水を満たす役職・練習など): pos の床へ seconds 秒のあいだ水を入れ続ける。rate 0..1 = 入れる速さ
    // (1 = 1 秒に深さ 1 単位の水を約 60 升ぶん)。壁は壊さない
    public static TerrainResult Flood(Vector2 pos, float seconds, float rate = 0.5f)
    {
        if (!Local(TerrainUse.Water, 0f, out var lp, out string why)) return TerrainResult.Fail(why);
        Vector2 me = lp.GetTruePosition();
        float dx = pos.x - me.x, dy = pos.y - me.y;
        if (dx * dx + dy * dy > TerrainSync.MaxBlastDistance * TerrainSync.MaxBlastDistance)
            return TerrainResult.Fail(new Text("TerrainApi.TooFarAway"));
        float size = Math.Clamp(seconds / 10f, 0.1f, TerrainSync.MaxFloodSize);
        string res = TerrainSync.Request(new DamageEvent(DamageKind.Flood, pos, Vector2.right, size, Math.Clamp(rate, 0f, 1f), Seed()), out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // プレイヤーでない浸水 (ホストと一人の時だけ・船の穴やマップの出来事)。seconds = 0 で試合の終わりまで
    public static TerrainResult WorldFlood(Vector2 pos, float seconds, float rate = 0.5f)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        float size = seconds <= 0f ? 0f : Math.Clamp(seconds / 10f, 0.1f, TerrainSync.MaxFloodSize);
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Flood, pos, Vector2.right, size, Math.Clamp(rate, 0f, 1f), Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // 仕掛け壁を立てる: pos を真ん中に dir の向きへ長さ length の壁 (横 = dir が左右・縦 = dir が上下・斜めも可)。
    // 端が壁に当たればそこで止まり、人・扉・通気口・端末に掛かる所には立たない。歩き・視界・水を止め、ハンマーと爆発で壊れる
    public static TerrainResult Wall(Vector2 pos, Vector2 dir, float length = TrickWall.DefaultLength)
    {
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        length = Math.Clamp(length, 0.1f, TerrainPermit.MaxWallLength);
        if (!Local(TerrainUse.Wall, length, out var lp, out string why)) return TerrainResult.Fail(why);
        Vector2 me = lp.GetTruePosition();
        float dx = pos.x - me.x, dy = pos.y - me.y;
        if (dx * dx + dy * dy > TerrainSync.MaxBlastDistance * TerrainSync.MaxBlastDistance)
            return TerrainResult.Fail(new Text("TerrainApi.TooFarAway"));
        string res = TerrainSync.Request(new DamageEvent(DamageKind.Wall, pos, dir.normalized, length, 0f, Seed()), out bool ok);
        if (!ok) return TerrainResult.Fail(res);
        TerrainPermits.Mark(lp.PlayerId, TerrainUse.Wall);
        return TerrainResult.Done(res);
    }

    // 人に掛かる所にも立てる仕掛け壁 (許可の WallPush が要る)。掛かった人は立った時に横へ押し出される
    public static TerrainResult PushWall(Vector2 pos, Vector2 dir, float length)
    {
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        length = Math.Clamp(length, 0.1f, TerrainPermit.MaxWallLength);
        if (!Local(TerrainUse.Wall, length, out var lp, out string why)) return TerrainResult.Fail(why);
        if (!TerrainPermits.Of(lp.PlayerId).WallPush) return TerrainResult.Fail(new Text("TerrainApi.YourRoleCantDoThat"));
        Vector2 me = lp.GetTruePosition();
        float dx = pos.x - me.x, dy = pos.y - me.y;
        if (dx * dx + dy * dy > TerrainSync.MaxBlastDistance * TerrainSync.MaxBlastDistance)
            return TerrainResult.Fail(new Text("TerrainApi.TooFarAway"));
        string res = TerrainSync.Request(new DamageEvent(DamageKind.Wall, pos, dir.normalized, length, 1f, Seed()), out bool ok);
        if (!ok) return TerrainResult.Fail(res);
        TerrainPermits.Mark(lp.PlayerId, TerrainUse.Wall);
        return TerrainResult.Done(res);
    }

    // pos にある仕掛け壁を物ごと崩す (ホストと一人の時だけ・時間切れなど)。length = 壁の長さ (煙の広がり)
    public static TerrainResult WorldCrumble(Vector2 pos, float length)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Crumble, pos, Vector2.up, length, 0f, Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // プレイヤーでない仕掛け壁 (ホストと一人の時だけ・マップの出来事など)
    public static TerrainResult WorldWall(Vector2 pos, Vector2 dir, float length = TrickWall.DefaultLength)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        if (dir.sqrMagnitude < 1e-6f) return TerrainResult.Fail("no direction");
        length = Math.Clamp(length, 0.1f, TerrainPermit.MaxWallLength);
        string res = TerrainSync.RequestAs(new DamageEvent(DamageKind.Wall, pos, dir.normalized, length, 0f, Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    private static TerrainResult Fire(DamageKind kind, Vector2 pos, float radius, float force)
    {
        radius = Math.Clamp(radius, 0.1f, TerrainSync.MaxFireRadius);
        if (!Local(TerrainUse.Fire, radius, out var lp, out string why)) return TerrainResult.Fail(why);
        Vector2 me = lp.GetTruePosition();
        float dx = pos.x - me.x, dy = pos.y - me.y;
        if (dx * dx + dy * dy > TerrainSync.MaxBlastDistance * TerrainSync.MaxBlastDistance)
            return TerrainResult.Fail(new Text("TerrainApi.TooFarAway"));
        string res = TerrainSync.Request(new DamageEvent(kind, pos, Vector2.zero, radius, Math.Clamp(force, 0f, 1f), Seed()), out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    // プレイヤーでない火と油 (ホストと一人の時だけ・燃える仕掛けなど)
    public static TerrainResult WorldIgnite(Vector2 pos, float radius, float heat = 1f) => WorldFire(DamageKind.Ignite, pos, radius, heat);
    public static TerrainResult WorldSpill(Vector2 pos, float radius, float amount = 1f) => WorldFire(DamageKind.Spill, pos, radius, amount);

    private static TerrainResult WorldFire(DamageKind kind, Vector2 pos, float radius, float force)
    {
        if (TerrainSync.IsGuest()) return TerrainResult.Fail("host only");
        radius = Math.Clamp(radius, 0.1f, TerrainSync.MaxFireRadius);
        string res = TerrainSync.RequestAs(new DamageEvent(kind, pos, Vector2.zero, radius, Math.Clamp(force, 0f, 1f), Seed()), World, out bool ok);
        return ok ? TerrainResult.Done(res) : TerrainResult.Fail(res);
    }

    private static bool Local(TerrainUse use, float radius, out PlayerControl lp, out string why) => Local(use, radius, null, out lp, out why);

    private static bool Local(TerrainUse use, float radius, PlayerControl by, out PlayerControl lp, out string why)
    {
        lp = by && !by.AmOwner && Dev.Dummy.Owns(by) ? by : PlayerControl.LocalPlayer;
        // 自分でも自分の動かすダミーでもない人の名前では壊さない
        if (by && lp != by && !by.AmOwner) { why = new Text("TerrainApi.YourRoleCantDoThat"); return false; }
        why = null;
        if (!lp || lp.Data == null || lp.Data.IsDead) { why = new Text("TerrainApi.OnlyWhileAlive"); return false; }
        if (!GameClock.ShipAlive) { why = new Text("TerrainApi.OnlyDuringAGame"); return false; }
        string bad = TerrainPermits.Check(lp.PlayerId, use, radius, host: false);
        if (bad == null) return true;
        why = bad == "cooling down" ? new Text("TerrainApi.NotReadyYet") : new Text("TerrainApi.YourRoleCantDoThat");
        Plugin.Logger.LogDebug($"terrain {use} refused locally: {bad}");
        return false;
    }

    // 自分の依頼はふつうに・ボットの分はホストがそのダミーの名前で決める
    private static string Send(in DamageEvent e, PlayerControl actor, out bool ok) =>
        actor.AmOwner ? TerrainSync.Request(e, out ok) : TerrainSync.RequestAs(e, actor.PlayerId, out ok);

    private static ushort Seed() => (ushort)Environment.TickCount;
}
