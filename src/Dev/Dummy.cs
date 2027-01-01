// Ported from https://github.com/Dolly1016/Nebula-Public NebulaPluginNova/Utilities/AmongUsUtil.cs (GPL-3.0)
// and https://github.com/yukieiji/ExtremeRoles ExtremeRoles/Helper/GameSystem.cs SpawnDummyPlayer (GPL-3.0)
using System;
using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Fx;
using UnityEngine;

namespace MoreRolesPlus.Dev;

// 本編のフリープレイと同じ作りのダミー (中の人のいないプレイヤー)。
// ホストが本編の Spawn で出すので、ローカルの部屋とカスタムサーバーの部屋では他の人にも見える。
// 公式サーバーでは出さない。
internal static class Dummy
{
    public static PlayerControl Spawn(int index, string name = null)
    {
        var lp = PlayerControl.LocalPlayer;
        var pc = UnityEngine.Object.Instantiate(AmongUsClient.Instance.PlayerPrefab);
        byte id = pc.PlayerId = (byte)GameData.Instance.GetAvailableId();
        pc.isDummy = true;
        var data = GameData.Instance.AddDummy(pc);

        // 見た目 (色だけ・帽子などは無し)
        int color = id % Palette.PlayerColors.Length;
        pc.SetName(name ?? $"Dummy {id}");
        pc.SetColor(color);
        pc.SetHat(CosmeticsLayer.EMPTY_HAT_ID, color);
        pc.SetVisor(CosmeticsLayer.EMPTY_VISOR_ID, color);
        pc.SetSkin(CosmeticsLayer.EMPTY_SKIN_ID, color);
        pc.SetPet(CosmeticsLayer.EMPTY_PET_ID, color);
        // 名札とレベルが未設定のままだと不完全なプレイヤーとして隠される (本編のダミーは空文字と 0)
        data.DefaultOutfit.NamePlateId = "";
        data.PlayerLevel = 0;

        AmongUsClient.Instance.Spawn(data, -2, InnerNet.SpawnFlags.None);
        AmongUsClient.Instance.Spawn(pc, -2, InnerNet.SpawnFlags.None);
        data.RpcSetTasks(new byte[0]);
        // 位置の送り手をホストにする。サーバーと客には持ち主なし (-2) のまま見えているので、ホストの手元だけ書き換える
        // (送り手がいないと、届かない位置の更新を待って原点へ戻される)。本編が -2 へ戻すことがあるので Tick で見張る。
        // 本編の DummyBehaviour (フリープレイ用) は位置の同期を毎フレーム止めるので使わない (Adopt で止める)
        pc.NetTransform.OwnerId = AmongUsClient.Instance.ClientId;
        Adopt(pc);
        // 重ならないように自分の右へ並べる
        pc.NetTransform.SnapTo(new Vector2(lp.transform.position.x + 0.9f * (index + 1), lp.transform.position.y));
        return pc;
    }

    // ホストが位置を送っているダミー
    private static readonly List<PlayerControl> Owned = new();
    internal static List<PlayerControl> All => Owned;

    // Owned の番号 (役職が毎フレーム「ボットか」を引くので、ゲームの物に触らずに読める形でも持つ)
    private static readonly List<byte> OwnedIds = new();
    private static readonly bool[] OwnedMark = new bool[256];

    // この端末 (ホスト) が代わりに動かしているダミーか。役職の「持ち主の端末でする事」をダミーの分もここでする
    internal static bool OwnsId(byte id) => OwnedMark[id];
    internal static bool Owns(PlayerControl p) => OwnedIds.Count > 0 && p && OwnedMark[p.PlayerId];

    private static void Forget(int i)
    {
        OwnedMark[OwnedIds[i]] = false;
        OwnedIds.RemoveAt(i);
        Owned.RemoveAt(i);
    }

    private static void ForgetAll()
    {
        foreach (var id in OwnedIds) OwnedMark[id] = false;
        OwnedIds.Clear();
        Owned.Clear();
    }

    // ダミーを消す (ホストのロビー・試合の前だけ。試合中に消すと役職と勝ち負けの数えが崩れる)
    public static void Remove(PlayerControl pc)
    {
        var client = AmongUsClient.Instance;
        if (!pc || !client || !client.AmHost || ShipStatus.Instance) return;
        StopWalk(pc);
        if (DummyPilot.Possessed == pc || DummyPilot.Voter == pc) DummyPilot.Reset();
        int at = Owned.IndexOf(pc);
        if (at >= 0) Forget(at);
        var data = pc.Data;
        byte id = pc.PlayerId;
        client.Despawn(pc);
        if (data) client.Despawn(data);
        if (GameData.Instance) GameData.Instance.RemovePlayer(id);
        // 送り出すだけでは送った側 (ホスト) の手元に体が残り、一覧の中で情報の無い人になって本編の処理が NRE になる
        if (!pc) return;
        PlayerControl.AllPlayerControls.Remove(pc);
        UnityEngine.Object.Destroy(pc.gameObject);
        if (data && (!GameData.Instance || data.gameObject != GameData.Instance.gameObject)) UnityEngine.Object.Destroy(data.gameObject);
    }

    // 歩かせている途中のダミー (経路の点を順にたどる)
    private sealed class Walk
    {
        public PlayerControl Pc;
        public float[] Xs, Ys;
        public int Next;
        public long CheckMs;   // 詰まりを確かめる時刻
        public float CheckD;   // その時の次の点までの距離
        public float LastD = float.MaxValue; // 前のフレームの次の点までの距離
        public float Vx, Vy;   // 今歩いている速さ (水や吸い出しの流れは物理の刻みで BotFlow がこれに足す)
    }
    private static readonly Dictionary<byte, Walk> Walking = new();
    private static readonly HashSet<byte> Stuck = new();
    private const long StuckMs = 1500;

    public static void WalkTo(PlayerControl pc, float x, float y) => WalkPath(pc, new[] { x }, new[] { y });

    public static void WalkPath(PlayerControl pc, float[] xs, float[] ys)
    {
        Stuck.Remove(pc.PlayerId);
        Walking[pc.PlayerId] = new Walk { Pc = pc, Xs = xs, Ys = ys, CheckMs = Environment.TickCount64 + StuckMs, CheckD = float.MaxValue };
    }

    public static void StopWalk(PlayerControl pc)
    {
        if (Walking.Remove(pc.PlayerId) && pc && pc.MyPhysics) pc.MyPhysics.body.velocity = FxMath.V2(0f, 0f);
    }

    // 本人の意思で動けない間か (ロケットランチャーに掴まれた・リモコンで操られている・瀕死・助け出しで運ばれている・時が戻っている)。
    // CanMove が止まるのはその人を持つ端末だけで、持ち主のいないボットでは真のままなので、考える前にここを見る
    public static bool Held(byte id) =>
        Roles.TimeRewind.Playing || Roles.Impostor.RocketLauncher.Held.Contains(id) || Roles.Impostor.RemoteController.Controlled.Contains(id)
        || Roles.TerrainDeath.IsDoomed(id) || Roles.Rescue.Carried(id);

    public static bool IsWalking(byte id) => Walking.ContainsKey(id);

    internal static Vector2 WalkVelocity(byte id) => Walking.TryGetValue(id, out var w) ? FxMath.V2(w.Vx, w.Vy) : FxMath.V2(0f, 0f);

    // 前の歩きが進まずに止まったか (読んだら消える)
    public static bool TakeStuck(byte id) => Stuck.Remove(id);

    // ---- 本物のプレイヤーと同じ行動 (ホストの端末で本編/MRP の同じ判定を通す) ----

    // 断った理由を返す (本編のキルは判定の結果が返らないので、送ったら null)
    public static string Kill(PlayerControl dummy, PlayerControl target)
    {
        if (!dummy || dummy.Data == null || dummy.Data.IsDead) return "dead";
        if (Rules.VanillaTweaks.Shielded(target)) return "shield"; // 人は押す側で止まる (KillButtonClickPatch)
        if (Roles.KillAbility.UsesFor(dummy)) return Roles.KillAbility.TryKill(dummy, target);
        if (!dummy.Data.Role || !dummy.Data.Role.IsImpostor) return "role";
        dummy.CmdCheckMurder(target);
        return null;
    }

    // 死体の通報 (body = null で緊急会議)
    public static void Report(PlayerControl dummy, NetworkedPlayerInfo body) => dummy.CmdReportDeadBody(body);

    // 投票 (253 = スキップ)
    public static void Vote(PlayerControl dummy, byte target)
    {
        var hud = MeetingHud.Instance;
        if (hud) hud.CmdCastVote(dummy.PlayerId, target);
    }

    private static long _adoptMs;

    public static void Tick()
    {
        var client = AmongUsClient.Instance;
        if (!client || !client.AmHost)
        {
            if (Owned.Count > 0 || Walking.Count > 0) { DummyPilot.Reset(); ForgetAll(); Walking.Clear(); Stuck.Clear(); }
            return;
        }
        long now = Environment.TickCount64;
        // ホストが替わったら、前のホストが出したダミーの位置を引き継ぐ (フリープレイの本編のダミーは触らない)
        if (now >= _adoptMs && GameData.Instance && client.NetworkMode == NetworkModes.OnlineGame)
        {
            _adoptMs = now + 2000;
            foreach (var p in PlayerControl.AllPlayerControls)
                if (p && p.isDummy && !Owned.Contains(p)) Adopt(p);
        }
        if (Owned.Count == 0) return;
        int me = client.ClientId;
        for (int i = Owned.Count - 1; i >= 0; i--)
        {
            var pc = Owned[i];
            if (!pc) { Forget(i); continue; }
            var nt = pc.NetTransform;
            if (nt.OwnerId != me) nt.OwnerId = me;
            if (!nt.enabled) nt.enabled = true;
            if (Maps.Athanasios.On) Maps.Athanasios.Carry(pc); // 操られて階段を越えた時など
        }
        DummyPilot.Tick();
        if (Walking.Count == 0) return;
        List<byte> done = null;
        foreach (var (id, w) in Walking)
        {
            var pc = w.Pc;
            if (!pc || pc.Data == null || pc.Data.IsDead || !pc.MyPhysics) { (done ??= new()).Add(id); continue; }
            var body = pc.MyPhysics.body;
            w.Vx = w.Vy = 0f;
            if (!pc.CanMove) { body.velocity = FxMath.V2(0f, 0f); continue; }
            var pos = pc.GetTruePosition();
            float dx = w.Xs[w.Next] - pos.x, dy = w.Ys[w.Next] - pos.y, dist = MathF.Sqrt(dx * dx + dy * dy);
            // 点のいちばん近くまで行ってから次へ曲がる (手前で曲がると角の内側へ切れ込んで壁に引っ掛かる)
            bool there = dist < 0.04f || (dist < 0.15f && dist > w.LastD - 0.001f);
            w.LastD = dist;
            if (there)
            {
                if (++w.Next >= w.Xs.Length)
                {
                    body.velocity = FxMath.V2(0f, 0f);
                    (done ??= new()).Add(id);
                    continue;
                }
                w.CheckD = w.LastD = float.MaxValue;
                dx = w.Xs[w.Next] - pos.x; dy = w.Ys[w.Next] - pos.y; dist = MathF.Sqrt(dx * dx + dy * dy);
            }
            if (now >= w.CheckMs)
            {
                // 1.5 秒で 0.2 も近づいていなければ詰まった (閉じた扉・人・壊れて変わった壁)
                if (w.CheckD - dist < 0.2f)
                {
                    body.velocity = FxMath.V2(0f, 0f);
                    Stuck.Add(id);
                    (done ??= new()).Add(id);
                    continue;
                }
                w.CheckMs = now + StuckMs;
                w.CheckD = dist;
            }
            float speed = pc.MyPhysics.TrueSpeed / MathF.Max(dist, 0.001f);
            w.Vx = dx * speed; w.Vy = dy * speed;
            body.velocity = FxMath.V2(w.Vx, w.Vy);
        }
        if (done != null) foreach (var id in done) Walking.Remove(id);
    }

    private static void Adopt(PlayerControl pc)
    {
        var db = pc.GetComponent<DummyBehaviour>();
        if (db) db.enabled = false;
        Owned.Add(pc);
        OwnedIds.Add(pc.PlayerId);
        OwnedMark[pc.PlayerId] = true;
    }
}

[HarmonyPatch]
internal static class DummyPatches
{
    // 客の側: 本編は中の人のいない (ClientId が負の) プレイヤーの情報を受け取っても一覧へ入れない。
    // 体は名前や色を最初に一覧から読むので、体が動き出す前に足しておく。
    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.Start)), HarmonyPrefix]
    public static void RegisterRemoteDummy(PlayerControl __instance)
    {
        var client = AmongUsClient.Instance;
        var gd = GameData.Instance;
        if (!client || client.AmHost || !gd || !__instance) return;
        // ホストが消したダミーの情報は、客の一覧に壊れたまま残る (同じ番号で出し直したダミーを足せなくなる)
        var have = gd.GetPlayerById(__instance.PlayerId);
        if (have != null && have) return;
        foreach (var o in client.allObjects.allObjects)
        {
            var info = o ? o.TryCast<NetworkedPlayerInfo>() : null;
            if (!info || info.PlayerId != __instance.PlayerId || info.ClientId >= 0) continue;
            if (have != null) gd.AllPlayers.Remove(have);
            gd.AllPlayers.Add(info);
            _sawRemoteDummy = true;
            // 本編はダミーの印が無いと名札を「???」に伏せる (ホストの端末では Spawn の前に付けている)
            __instance.isDummy = true;
            return;
        }
    }

    private static bool _sawRemoteDummy; // この端末がホストのダミーを受け取ったことがある (無ければ一覧を見ない)

    // 客の側: ホストがロビーで消したダミーの情報 (壊れた物) を一覧から外す。ロビーの人数の表示と、試合の始めの本編の処理が数えないように
    internal static void DropStaleInfos()
    {
        if (!_sawRemoteDummy) return;
        var client = AmongUsClient.Instance;
        var gd = GameData.Instance;
        if (!client || client.AmHost || !gd || ShipStatus.Instance) return;
        var list = gd.AllPlayers;
        for (int i = list.Count - 1; i >= 0; i--)
            if (!list[i]) list.RemoveAt(i);
    }

    // 本編は名札をこの情報から書き直さないので、ここで 1 回書く
    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.Start)), HarmonyPostfix]
    public static void NameRemoteDummy(PlayerControl __instance)
    {
        if (!AmongUsClient.Instance || AmongUsClient.Instance.AmHost || !__instance) return;
        var info = __instance.Data;
        if (info != null && info.ClientId < 0)
        {
            __instance.SetName(info.PlayerName);
            // 試合中に出したダミーは、ホストの手元で付けた本編の役職が種類 (RoleType) だけ届き、役職の中身が作られない。
            // 本編のタスクの組み立てなど役職を読む処理が落ちるので、届いている種類で作る
            if (!info.Role && RoleManager.Instance && ShipStatus.Instance)
            {
                RoleManager.Instance.SetRole(__instance, info.RoleType);
                Plugin.Logger.LogInfo($"dummy {__instance.PlayerId}: base role {info.RoleType} (late)");
            }
        }
        if (EarlyTasks.Count > 0 && EarlyTasks.Remove(__instance.PlayerId, out var tasks))
        {
            __instance.SetTasks(tasks);
            Plugin.Logger.LogInfo($"tasks: {__instance.PlayerId} (late)");
        }
        Roles.RoleAssigner.OnPlayerStarted(__instance);
    }

    // 客の側: ホストはダミーを出したすぐ後にタスクを配る。体が動き出す前 (まだ一覧に無い) に届くと本編のタスクの組み立て
    // (コルーチン CoSetTasks) が自分の情報を引けずに落ちるので、動き出すまで取っておいて Start の後に組み立て直す
    private static readonly Dictionary<byte, Il2CppSystem.Collections.Generic.List<NetworkedPlayerInfo.TaskInfo>> EarlyTasks = new();

    // 取っておいたら true (呼んだ側は本編の組み立てを走らせない)
    internal static bool HoldEarlyTasks(PlayerControl pc, Il2CppSystem.Collections.Generic.List<NetworkedPlayerInfo.TaskInfo> tasks)
    {
        var client = AmongUsClient.Instance;
        var gd = GameData.Instance;
        if (!client || client.AmHost || !gd || !pc || tasks == null) return false;
        var info = gd.GetPlayerById(pc.PlayerId);
        if (info != null && info) return false;
        EarlyTasks[pc.PlayerId] = tasks;
        return true;
    }

    [HarmonyPatch(typeof(LobbyBehaviour), nameof(LobbyBehaviour.Start)), HarmonyPostfix]
    public static void ForgetEarlyTasks() => EarlyTasks.Clear();
}
