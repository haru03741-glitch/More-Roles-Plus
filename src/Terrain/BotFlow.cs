using System.Collections.Generic;
using MoreRolesPlus.Dev;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Terrain;

// ホストが動かすボットの体に、船外への吸い出しと水の流れを掛ける (人の体では CrewPull・CrewGrip・CrewSwim が本人の端末でする事)。
// 角につかまる連打はしないので、強い流れに逆らえなければ口まで運ばれ、縁にしがみついて助けを待つ所から先は人と同じ道を通る
internal static class BotFlow
{
    private sealed class State
    {
        public CrewSwim.State Swim;
        public float RetryAt;                // しがみつきを断られた後、次に頼むまで
        public float PushUntil, ImmuneUntil; // 引き戻された直後: 中へ押される間・流されない間
        public Vector2 Push;
    }

    private static readonly Dictionary<byte, State> All = new();
    internal static bool Any => All.Count > 0;

    internal static bool Swimming(byte id) => All.TryGetValue(id, out var s) && s.Swim.Swim;

    // 引き戻された (CrewGrip.OnRescued): push の速さで中へ押され、immune 秒の間は流されない
    internal static void Rescued(byte id, Vector2 push, float pushTime, float immune)
    {
        var s = Of(id);
        s.Push = push;
        s.PushUntil = Time.time + pushTime;
        s.ImmuneUntil = Time.time + immune;
    }

    private static object _match;
    private static float _walk; // 素の歩く速さ (試合ごと)

    private static State Of(byte id)
    {
        if (!ReferenceEquals(_match, RoleState.Match))
        {
            _match = RoleState.Match;
            RoleState.Match.OnRelease(() => { All.Clear(); _match = null; _walk = 0f; });
        }
        if (!All.TryGetValue(id, out var s)) All[id] = s = new State();
        return s;
    }

    // 物理の刻みごと (CrewPull から・ホストだけ)。flow = 船のどこかに流れか水がある
    internal static void Physics(PlayerPhysics physics, PlayerControl pc, bool flow)
    {
        byte id = pc.PlayerId;
        // 体の速さを別の所が決めている間は触らない
        if (pc == DummyPilot.Possessed || DuelBot.Has(id) || DuelTumble.HostMoves(pc) || Rescue.Carried(id)) { All.Remove(id); return; }
        var body = physics.body;
        if (CrewGrip.Clinging(id))
        {
            body.velocity = CrewGrip.HoldVelocity(id, pc.GetTruePosition());
            Of(id);
            return;
        }
        float now = Time.time;
        // 引き戻された直後は、穴がふさがって流れが止まっていても中へ押す
        if (All.TryGetValue(id, out var saved) && now < saved.PushUntil && PortKit.Alive(pc)) { body.velocity = saved.Push; return; }
        if (!flow || pc.Data == null || pc.Data.IsDead || !pc.CanMove || pc.inVent || pc.onLadder || pc.inMovingPlat || BotRules.Held(pc))
        {
            // 流れが止まった: 付けた速さを残さない
            if (All.Remove(id)) body.velocity = Dummy.WalkVelocity(id);
            return;
        }
        var s = Of(id);
        var pos = pc.GetTruePosition();
        Vector2 v = Dummy.WalkVelocity(id);
        if (now < s.ImmuneUntil) { s.Swim = default; body.velocity = v; return; }
        bool steady = CrewTraits.Steady(id, pos);
        // 流れの強さは素の歩く速さが基準 (足を止める・速める効果が掛かっていない時に読む)
        if (_walk <= 0f && !MoveSpeed.Any) _walk = physics.TrueSpeed;
        float speed = _walk > 0f ? _walk : physics.TrueSpeed;
        if (Decompression.PullAt(pos, out var dir, out float mul, out int dist) && !steady)
        {
            s.Swim = default;
            if (CrewTraits.Has(id, CrewTraits.Trait.Hardy)) mul *= 0.5f;
            if (now >= s.RetryAt && CrewGrip.AtMouth(pos, mul, dist))
            {
                s.RetryAt = now + 1f;
                CrewGrip.BotOut(pc, dir);
                body.velocity = FxMath.V2(0f, 0f);
                return;
            }
            float k = mul * speed;
            body.velocity = FxMath.V2(v.x + dir.x * k, v.y + dir.y * k);
            return;
        }
        if (!CrewSwim.Wet) { s.Swim = default; body.velocity = v; return; }
        float d = WaterSim.CurrentAt(pos, out float cx, out float cy);
        body.velocity = CrewSwim.Step(ref s.Swim, v, d, cx, cy, speed,
            CrewTraits.Has(id, CrewTraits.Trait.Skim), steady, CrewTraits.Has(id, CrewTraits.Trait.Fin));
    }
}
