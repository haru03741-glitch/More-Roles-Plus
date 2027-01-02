// Ported from https://github.com/ykundesu/SuperNewRoles SuperNewRoles/Roles/Impostor/RocketLauncher.cs, Roles/Ability/RocketLauncherAbility.cs,
// CustomObject/RocketLauncherProjectile.cs, CustomObject/RocketLauncherHeldPlayer.cs (GPL-3.0)
using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;
using UnityEngine;

namespace MoreRolesPlus.Roles.Impostor;

// ロケットランチャー (インポスター): 「装填」で近くのクルーを掴み (その人は動けない)、「発射」で向いている方へ撃ち出す。
// 撃たれた人は壁 (設定で人) に当たると爆発し、周りの人ごと死ぬ。会議が始まると掴んでいる・飛んでいる人は死ぬ。
// PC の発射は左クリック (発射のボタンを押しに行くとマウスが下へ動き、狙いが必ず下になるため)・スマホはボタン。
// サムライは大砲の中では斬れず、中で刀を振ると振り払える。爆発では死なずに体力が減って吹き飛び、立ち合いになる
public sealed class RocketLauncher : RoleBase
{
    public override Team BaseTeam => Team.Impostor;
    public override string Color => "#FF1919";
    public override Text Name => new("RocketLauncher.Name");
    public override string Reading => "ろけっとらんちゃー";
    public override Text Blurb => new("RocketLauncher.Blurb");
    public override string Origin => "SNR";
    public override HelpSection[] HelpSections => new HelpSection[] { new("RocketLauncher.Load", "snr_grab"), new("RocketLauncher.Shot", "snr_rocket") };

    public static readonly FloatOpt LaunchCooldown = new("RocketLauncher.Cooldown", 30f, 2.5f, 60f, 2.5f, "s");
    public static readonly BoolOpt CollideWithPlayers = new("RocketLauncher.CollideWithPlayers", true);
    public static readonly BoolOpt KillImpostors = new("RocketLauncher.KillImpostors", false);
    public static readonly FloatOpt ExplosionRange = new("RocketLauncher.ExplosionRange", 0.75f, 0.25f, 2f, 0.25f, "x");
    public static readonly FloatOpt LaunchSpeed = new("RocketLauncher.LaunchSpeed", 1.5f, 0.5f, 3f, 0.25f, "x");
    public static readonly FloatOpt WallBlastSize = new("RocketLauncher.WallBlastSize", 2f, 0.5f, 3f, 0.25f);
    public static readonly IntOpt WallBlastPower = new("RocketLauncher.WallBlastPower", 100, 0, 100, 10, "%");
    public static readonly BoolOpt LimitLoadedTime = new("RocketLauncher.LimitLoadedTime", false);
    public static readonly FloatOpt LoadedTimeLimit = new("RocketLauncher.LoadedTimeLimit", 10f, 2.5f, 60f, 2.5f, "s") { When = () => LimitLoadedTime };
    public static readonly BoolOpt CanUseNormalKill = new("RocketLauncher.CanUseNormalKill", true);

    // 撃たれた人がぶつかった所で地形ごと爆発する (音・土煙・瓦礫・壁の穴は地形の仕組みが出す。閃光と煙の輪と揺れは RocketCannon.Impact)
    private static float BlastRadius => System.Math.Clamp(WallBlastSize, 0.5f, Terrain.TerrainPermit.MaxRadius);
    public override Terrain.TerrainPermit TerrainPermit => Terrain.TerrainPermit.None.WithBlast(BlastRadius);

    private const float BaseSpeed = 7.5f;
    private static float Speed => BaseSpeed * System.Math.Clamp(LaunchSpeed, 0.5f, 3f);
    // 飛べる長さ。地形の爆発は撃った人から一定の距離までしか通らないので、その手前で止める
    private const float MaxTravel = 18f;
    private const float PlayerRadius = 0.1f;

    // 掴まれている・飛んでいる人 (全員の端末で同じ)。動けない
    internal static readonly HashSet<byte> Held = new();

    private byte _held = 255;
    private float _heldFor;
    private bool _flying;
    private byte _shot = 255;
    private Vector2 _pos, _dir;
    private float _life;
    private bool _exploded;
    private Ability _load;

    private bool Busy => _held != 255 || _flying;
    internal bool Loaded => Busy; // 人を掴んでいるか、撃った人が飛んでいる

    // サムライ: 大砲の中で振り払うまでの振りの数 (溜め切った居合なら 1 回)・爆発で減る体力
    private const int BreakFreeSwings = 4;
    private const int ToughBlastDamage = 50;
    private int _swings;
    private byte _escaped = 255;   // 振り払った人 (少しの間、その人への発射の知らせが遅れて届いても飛ばさない)
    private float _escapedAt;

    private static bool Tough(PlayerControl p) => Duel.Tough(p);

    // 自分の端末のロケットランチャー (PC の左クリックの発射を毎フレーム見る)
    private static RocketLauncher _mine;

    public override void OnAssigned()
    {
        _load = AddAbility(new Ability(new Text("RocketLauncher.Load"), "snr_grab")
        {
            Target = AbilityTarget.Player,
            Cooldown = () => LaunchCooldown,
            CanTarget = (u, t) => (!IsLocal || !Busy) && !PortKit.InHands(u) && !PortKit.IsImpostor(t) && !Flight.Battle.Fixed(t) && !Abyss.Kneels(t) && !PortKit.InHands(t),
            OnUsed = (user, target) => Grab(user, target.PlayerId),
        });
        if (System.OperatingSystem.IsAndroid())
            AddAbility(new Ability(new Text("RocketLauncher.Shot"), "snr_rocket")
            {
                CooldownAtStart = false,
                Usable = () => _held != 255 && !_flying, // 掴んでいない間はボタンを暗くする
                OnUse = TryShoot,
            });
        else if (IsLocal) _mine = this;
        Lifespan.OnRelease(() =>
        {
            if (_mine == this) _mine = null;
            if (_held != 255) Release(_held);
            if (_shot != 255) { Release(_shot); GunSound.StopFly(); }
            RocketCannon.Drop(this);
        });
    }

    // 掴まれているか、撃ち出されて飛んでいる人 (位置は毎 tick この役職が決める)
    internal static bool Carries(byte id) => Held.Count > 0 && Held.Contains(id);

    private Vector2 HoldPosition()
    {
        // 大砲が出ていれば、装填の動き (持ち上げて砲口へ押し込む) と筒の中の位置はそちらが決める
        var cannon = RocketCannon.For(this);
        if (cannon != null && cannon.HoldPosition(out var at)) return at;
        bool left = Player.cosmetics && Player.cosmetics.FlipX;
        return (Vector2)Player.transform.position + new Vector2(left ? -0.45f : 0.45f, 0.25f);
    }

    // 狙いの向き: PC はマウスの方・スマホは最後に歩いた向き
    internal static Vector2? TestAim; // 試験用: 狙いの向きを固定する (bridge の rlaim)

    // ボット (ホストが動かすダミー) の狙いの向き。ボットの頭が決める
    internal Vector2 BotAim = Vector2.right;
    internal byte HeldId => _held;
    internal bool Flying => _flying;

    // ボット: 掴んでいれば dir の向きへ撃つ
    internal bool BotShoot(Vector2 dir)
    {
        BotAim = dir;
        return IsBot && TryShoot();
    }

    private Vector2 AimDir()
    {
        if (IsBot) return BotAim;
        if (TestAim is { } fixedAim) return fixedAim;
        if (System.OperatingSystem.IsAndroid() || !Camera.main) return ShotKit.Facing;
        Vector2 mouse = Camera.main.ScreenToWorldPoint(Input.mousePosition);
        Vector2 from = Player.transform.position;
        float dx = mouse.x - from.x, dy = mouse.y - from.y, d = System.MathF.Sqrt(dx * dx + dy * dy);
        return d < 0.01f ? ShotKit.Facing : new Vector2(dx / d, dy / d);
    }

    private bool TryShoot()
    {
        if (_held == 255 || _flying || !Player.CanMove) return false;
        Shoot();
        return true;
    }

    // 試験用: 左クリックと同じ道で撃つ (bridge の rlaim fire)
    internal static bool ShootForTest() => _mine != null && _mine.TryShoot();

    // 毎フレーム (Plugin.Update): PC は掴んでいる間の左クリックで発射。押し始めがボタン・パネルの上なら撃たない
    internal static void LocalTick()
    {
        var rl = _mine;
        if (rl == null || rl._held == 255 || !Input.GetMouseButtonDown(0)) return;
        if (PassiveButtonManager.InstanceExists && PassiveButtonManager.Instance.currentOver is { } over && over && !over.GetComponent<PlayerControl>()) return;
        if (MeetingHud.Instance || Minigame.Instance) return;
        rl.TryShoot();
    }

    // 時戻し: 掴んでいた人・飛ばした人は元の所へ戻っているので放す
    public override void OnRewound()
    {
        if (_flying) { Release(_shot); _flying = false; _shot = 255; GunSound.StopFly(); }
        if (_held == 255) return;
        Release(_held);
        _held = 255;
        RocketCannon.Drop(this);
    }

    private void Shoot()
    {
        Vector2 dir = AimDir();
        var cannon = RocketCannon.For(this);
        Vector2 start = cannon != null ? cannon.Muzzle(dir) : HoldPosition() + new Vector2(0f, -0.4f);
        var m = (_held, start, dir);
        ShotCall.SendAs(Player, m);
        StartShot(Player, m.Item1, m.Item2, m.Item3);
        if (!CanUseNormalKill) return;
        Player.SetKillTimer(GameOptionsManager.Instance.CurrentGameOptions.GetFloat(AmongUs.GameOptions.FloatOptionNames.KillCooldown));
        Dev.DummyBrain.HoldKill(Player);
    }

    private static void Grab(PlayerControl user, byte target)
    {
        if (RoleState.Of(user) is not RocketLauncher rl) return;
        var t = PortKit.ById(target);
        if (!PortKit.Alive(t)) return;
        if (rl._held != 255 && rl._held != target) Release(rl._held);
        rl._held = target;
        rl._heldFor = 0f;
        rl._swings = 0;
        Held.Add(target);
        RocketCannon.Load(rl, user, t);
        if (t.MyPhysics && t.MyPhysics.body) t.MyPhysics.body.velocity = Vector2.zero;
    }

    private static void Release(byte id)
    {
        Held.Remove(id);
        var t = PortKit.ById(id);
        if (t && t.NetTransform) t.NetTransform.enabled = true;
        // 掴まれている間は撃つ人の横へ動かすだけなので、壁際や家具の際で放されると当たりの中に残る。自分の体なら空いた所へ出す
        if (t && t.AmOwner)
        {
            Vector2 root = t.transform.position;
            var to = Terrain.StandSpot.ForRoot(t, root);
            if (to.x != root.x || to.y != root.y) Teleport.Self(to);
        }
    }

    private static void MoveTo(PlayerControl p, Vector2 at)
    {
        if (!p) return;
        p.transform.position = new Vector3(at.x, at.y, at.y / 1000f);
        if (p.MyPhysics && p.MyPhysics.body) p.MyPhysics.body.velocity = Vector2.zero;
    }

    public override void OnFixedUpdate()
    {
        if (!PortKit.Alive(Player))
        {
            if (_held != 255) { Release(_held); _held = 255; }
            if (_flying) { Release(_shot); _flying = false; _shot = 255; GunSound.StopFly(); }
            RocketCannon.Drop(this);
            return;
        }
        if (Driven)
        {
            if (IsLocal) ShotKit.Track();
            // 撃つ人の画面だけ、筒を狙いの方へ向ける
            if (_held != 255 && RocketCannon.For(this) is { } c)
            {
                var a = AimDir();
                c.Aim(System.MathF.Atan2(a.y, a.x) * (180f / System.MathF.PI));
            }
        }
        if (_held != 255)
        {
            var t = PortKit.ById(_held);
            if (!PortKit.Alive(t) || Flight.Battle.Fixed(t) || Abyss.Kneels(t) || Flight.Battle.Fixed(Player)) { Release(_held); _held = 255; RocketCannon.Drop(this); }
            else if (!MeetingHud.Instance)
            {
                MoveTo(t, HoldPosition());
                _heldFor += Time.fixedDeltaTime;
                if (Driven && LimitLoadedTime && _heldFor >= LoadedTimeLimit) Shoot();
            }
        }
        if (_flying && !RewindPlayback.Active) Fly();
        if (IsLocal)
        {
            if (!CanUseNormalKill || Busy) UchuKit.HideKillButton();
        }
    }

    // 全員の端末で飛ばす。当たりの判定は撃った人の端末でする
    private void Fly()
    {
        var t = PortKit.ById(_shot);
        if (!PortKit.Alive(t))
        {
            Release(_shot);
            _flying = false;
            _shot = 255;
            GunSound.StopFly();
            return;
        }
        float dt = Time.fixedDeltaTime;
        _life += dt;
        Vector2 step = _dir * Speed * dt;
        // 別の空間の口を越えた (どの端末も同じ所で越える)
        if (Annex.Crosses(_pos, _dir, Speed * dt, out float gate, out var shift)) _pos += shift + _dir * (gate + 0.02f) - step;
        Vector2 next = _pos + step;
        bool hit = false, wallHit = false;
        Vector2 at = next, wallPoint = next;
        if (Driven && !_exploded)
        {
            // 壁と物と家具 (層 12 は本編のマスクに入っていない) だけを、トリガーを飛ばして見る。
            // 人の層を入れると、飛ばしている本人の体に当たる
            float look = Speed * dt + 0.3f;
            float d = ShotKit.WallDistance(_pos, _dir, look, Constants.ShipAndObjectsMask | (1 << 12));
            if (d < look)
            {
                hit = wallHit = true;
                wallPoint = _pos + _dir * d;
                Plugin.Logger.LogInfo($"rocket launcher: hit wall at {wallPoint.x:0.00},{wallPoint.y:0.00}");
                at = wallPoint - _dir * 0.55f;
            }
            else if (CollideWithPlayers)
            {
                foreach (var p in PlayerControl.AllPlayerControls)
                {
                    if (!PortKit.Alive(p) || p == t || p.PlayerId == PlayerId || p.inVent || !p.Visible) continue; // 透明な人の所で弾けると居場所が分かる
                    if (Vector2.Distance(next, p.GetTruePosition()) <= PlayerRadius + 0.3f) { hit = true; break; }
                }
                // ドッペルゲンガーの分身にも人と同じく当たる (全員の端末で同じ位置)
                if (!hit && Crew.DoppelPuppet.Any)
                    foreach (var m in Crew.DoppelPuppet.Each)
                        if (Vector2.Distance(next, m.True) <= PlayerRadius + 0.3f) { hit = true; break; }
            }
            if (_life * Speed >= MaxTravel) hit = true;
        }
        _pos = hit ? at : next;
        MoveTo(t, _pos);
        if (!hit) GunSound.Fly(t);
        if (hit)
        {
            _exploded = true;
            var victims = Victims(t, _pos);
            ExplodeCall.SendAs(Player, (_pos, victims));
            Explode(Player, _pos, victims);
            // 壁に当たったら壁の上で、飛んできた向きへ涙形に抜ける爆発 (壁の奥まで壊れる)。人に当たった・止まった時は円
            var res = Terrain.TerrainApi.Blast(wallHit ? wallPoint : _pos, BlastRadius, wallHit ? _dir : Vector2.zero, wallHit ? WallBlastPower / 100f : 0f, Player);
            if (!res.Ok) Plugin.Logger.LogInfo($"rocket launcher: terrain blast refused ({res.Why})");
        }
    }

    private List<byte> Victims(PlayerControl launched, Vector2 at)
    {
        var list = new List<byte>();
        if (PortKit.Alive(launched)) list.Add(launched.PlayerId);
        float range = ExplosionRange * 2f;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!PortKit.Alive(p) || p == launched || p.inVent || p.PlayerId == PlayerId) continue;
            if (!KillImpostors && PortKit.IsImpostor(p)) continue;
            if (!Annex.Within(at, p.GetTruePosition(), range)) continue;
            list.Add(p.PlayerId);
        }
        return list;
    }

    // 会議が始まったら、掴んでいる人・飛んでいる人はその場で死ぬ
    // 持ち主の端末 (ボットならホスト) で
    private void OnMeeting(MeetingStartEvent e)
    {
        if (!Driven) return;
        byte id = _held != 255 ? _held : _flying ? _shot : (byte)255;
        if (id == 255) return;
        var t = PortKit.ById(id);
        // サムライは死なずにその場で離される
        if (Tough(t))
        {
            EscapeCall.SendAs(Player, (PlayerId, id));
            Escape(Player, id);
            return;
        }
        var m = ((Vector2)(t ? t.transform.position : Player.transform.position), new List<byte> { id });
        ExplodeCall.SendAs(Player, m);
        Explode(Player, m.Item1, m.Item2);
    }

    private static readonly RemoteCall<(byte target, Vector2 start, Vector2 dir)> ShotCall = new("RocketLauncher.Shot", Route.Anyone,
        (w, m) => { w.Write(m.target); w.Write(m.start.x); w.Write(m.start.y); w.Write(m.dir.x); w.Write(m.dir.y); },
        r => (r.ReadByte(), new Vector2(r.ReadSingle(), r.ReadSingle()), new Vector2(r.ReadSingle(), r.ReadSingle())),
        (sender, m) => StartShot(sender, m.target, m.start, m.dir));

    private static readonly RemoteCall<(Vector2 at, List<byte> victims)> ExplodeCall = new("RocketLauncher.Explode", Route.Anyone,
        (w, m) =>
        {
            w.Write(m.at.x); w.Write(m.at.y);
            w.WritePacked(m.victims.Count);
            foreach (var v in m.victims) w.Write(v);
        },
        r =>
        {
            var at = new Vector2(r.ReadSingle(), r.ReadSingle());
            int n = r.ReadPackedInt32();
            var list = new List<byte>();
            for (int i = 0; i < n && i <= byte.MaxValue; i++) list.Add(r.ReadByte());
            return (at, list);
        },
        (sender, m) => Explode(sender, m.at, m.victims));

    private static void StartShot(PlayerControl user, byte target, Vector2 start, Vector2 dir)
    {
        if (RoleState.Of(user) is not RocketLauncher rl) return;
        if (target == rl._escaped && Time.time - rl._escapedAt < 2f) return;
        rl._held = 255;
        rl._shot = target;
        rl._flying = true;
        rl._exploded = false;
        rl._pos = start;
        rl._dir = dir;
        rl._life = 0f;
        Held.Add(target);
        RocketCannon.For(rl)?.Fire(dir);
        Plugin.Logger.LogInfo($"rocket launcher: shot from {start.x:0.00},{start.y:0.00} to {dir.x:0.00},{dir.y:0.00}");
        MoveTo(PortKit.ById(target), start);
    }

    private float _blastAt = -9f; // 全員の端末: 最後に爆発した時刻 (爆発で倒す本編のキルで撃った人を動かさないため)

    // 全員の端末: id の人を大砲に詰めている人 (いなければ null)
    internal static PlayerControl CannonOf(byte id)
    {
        if (!Held.Contains(id)) return null;
        foreach (var p in PlayerControl.AllPlayerControls)
            if (RoleState.Of(p) is RocketLauncher rl && rl._held == id) return p;
        return null;
    }

    // 爆発から少しの間 (本編のキルが全員に届くまで) に起きたその人のキルは、離れた所からのキル
    internal static bool RangedKill(PlayerControl p) => RoleState.Of(p) is RocketLauncher rl && Time.time - rl._blastAt < 1.5f;

    private static void Explode(PlayerControl user, Vector2 at, List<byte> victims)
    {
        if (RoleState.Of(user) is not RocketLauncher rl) return;
        rl._blastAt = Time.time;
        bool flew = rl._shot != 255;
        foreach (var id in new[] { rl._held, rl._shot })
            if (id != 255)
            {
                MoveTo(PortKit.ById(id), at);
                Release(id);
            }
        rl._held = rl._shot = 255;
        rl._flying = false;
        // 撃つ前に終わった (会議で掴んでいた人が死んだ) 時は大砲ごと片付ける。撃った後は大砲が自分で沈む
        if (flew)
        {
            RocketCannon.For(rl)?.Landed();
            RocketCannon.Impact(at, BlastRadius);
        }
        else RocketCannon.Drop(rl);
        if (!AmongUsClient.Instance.AmHost) return;
        _exploding = true;
        try
        {
            foreach (var id in victims)
            {
                var v = PortKit.ById(id);
                if (!PortKit.Alive(v) || !PortKit.Alive(user)) continue;
                // サムライは一撃では死なない: 体力が減って吹き飛び、撃った人と立ち合いになる。0 になったら倒れる
                if (Tough(v))
                {
                    Duel.HostSmash(user, v, ToughBlastDamage, vanish: (bool)MeetingHud.Instance || ExileController.Instance);
                    continue;
                }
                PortKit.HostKillAnytime(user, v, PortKit.Harm.Blast); // 会議の始まりに掴んだ人を爆発させる時は会議の中の倒し方
            }
            // ドッペルゲンガーの分身も人と同じく巻き込まれる (本物が分身の所で倒れる)
            if (flew && PortKit.Alive(user)) Crew.Doppelganger.HostStrikeArea(user, at, BlastRadius);
        }
        finally { _exploding = false; }
    }

    // 普通のキルは設定で止める・掴んでいる / 飛ばしている間は止める
    [HostOnly]
    private void OnKill(BeforeMurderEvent e)
    {
        if (!e.Killer || e.Killer.PlayerId != PlayerId || e.Killer == e.Target) return;
        if (_exploding) return;
        if (!CanUseNormalKill) e.Cancel("rocket launcher cannot kill normally");
    }

    private static bool _exploding;

    // ホスト: 大砲に詰められたサムライが刀を振った (strong = 溜め切った居合)。数が溜まったら振り払う
    internal static void HostStruggle(byte id, bool strong)
    {
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (RoleState.Of(p) is not RocketLauncher rl || rl._held != id) continue;
            if (!strong && ++rl._swings < BreakFreeSwings) return;
            EscapeCall.Send((p.PlayerId, id));
            Escape(p, id);
            return;
        }
    }

    // 全員の端末: 掴まれていた人が大砲から抜けた (振り払った・会議)
    private static void Escape(PlayerControl user, byte target)
    {
        if (RoleState.Of(user) is not RocketLauncher rl) return;
        rl._escaped = target;
        rl._escapedAt = Time.time;
        if (rl._held == target)
        {
            Release(target);
            rl._held = 255;
            RocketCannon.Shatter(rl, user);
        }
        else if (rl._flying && rl._shot == target)
        {
            // 抜けた知らせより先に発射が届いていた端末は、飛んでいる途中で止める
            Release(target);
            rl._shot = 255;
            rl._flying = false;
            RocketCannon.Drop(rl);
            GunSound.StopFly();
            GunSound.Escape(user);
        }
        Plugin.Logger.LogInfo($"rocket launcher: {target} broke free");
    }

    private static readonly RemoteCall<(byte user, byte target)> EscapeCall = new("RocketLauncher.Escape", Route.Anyone,
        (w, m) => { w.Write(m.user); w.Write(m.target); }, r => (r.ReadByte(), r.ReadByte()),
        (sender, m) => { if (Rpc.By(sender, m.user)) Escape(PortKit.ById(m.user), m.target); });
}
