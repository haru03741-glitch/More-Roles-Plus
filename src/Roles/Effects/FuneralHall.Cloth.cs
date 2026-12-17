using MoreRolesPlus.Fx;

namespace MoreRolesPlus.Roles;

// 幕の布の動き (見た目だけ・全員の端末で同じ式。爆風の着く時刻は各端末が損傷を受け取った時から数える)。
//   胴: 体に押されている所は体についていき、離れると重さで垂れ下がりへ戻る。隣の点と張りでつながり、揺れが布を伝わる。
//   裾: 胴に遅れてついていき、少し振り返す (下ほど裾に寄せて描く)。
//   持ち上がり: 煽られた裾は重さで落ち、床で小さく弾んで止まる。速い動きほど空気に止められる。
//   爆風: 爆心から布の点までの距離ぶん遅れて着く (端から順に煽られる)。着いた後に少し吸い戻され、しばらくはためく。
internal static partial class FuneralHall
{
    private const float WaveSpeed = 12f;      // 爆風が布に着く速さ (単位/秒)
    private const float GustKick = 5.5f;      // 布の点に与える速さ (単位/秒・爆心のすぐ脇)
    private const float SuckAt = 0.22f, SuckBy = 0.3f; // 着いてから吸い戻されるまでの秒と、その強さ (押しの割合)
    private const float Flutter = 0.9f;       // はためく長さ (秒)
    private const float FlutterBy = 30f, FlutterLift = 10f; // はためきの強さ (横・持ち上げ)
    private const float MaxSwing = 0.45f, MaxLiftOfH = 0.55f; // 横へ振れる上限・裾が上がる上限 (布の高さに対して)

    // 1 tick 進める。動きの大きさ (止まったかの目安) を返す
    private static float Step(Veil v, float dt)
    {
        int n = v.Along;
        if (n > AccA.Length) n = AccA.Length;
        // 隣との張りは、この tick に書き換える前の形で読む
        // 張りには布の中の摩擦 (隣との速さの差を止める) も付ける: 無いと隣どうしが逆に振れる細かい揺れがいつまでも残る。
        // 止める力 (重さの戻りの減衰・空気・布の中の摩擦) は速さを割る形で入れる: 足し引きで入れると速いほど行き過ぎて発散する
        for (int i = 0; i < n; i++)
        {
            float lap = 0f, llap = 0f, nv = 0f, nlv = 0f;
            if (i > 0) { lap += v.Off[i - 1] - v.Off[i]; llap += v.Lift[i - 1] - v.Lift[i]; nv += v.Vel[i - 1]; nlv += v.LiftVel[i - 1]; }
            if (i < n - 1) { lap += v.Off[i + 1] - v.Off[i]; llap += v.Lift[i + 1] - v.Lift[i]; nv += v.Vel[i + 1]; nlv += v.LiftVel[i + 1]; }
            AccA[i] = Couple * lap + CoupleDamp * nv;
            AccB[i] = Couple * llap + CoupleDamp * nlv;
        }
        float maxOff = MaxSwing, maxLift = v.H * MaxLiftOfH;
        float energy = 0f;
        for (int i = 0; i < n; i++)
        {
            float links = (i > 0 ? 1f : 0f) + (i < n - 1 ? 1f : 0f);
            float tg = v.Tgt[i];
            float k = Hang + (Spring - Hang) * FxMath.Clamp01(FxMath.Abs(tg) * 25f);
            float vel = v.Vel[i];
            float c = 0.8f * FxMath.Sqrt(k) + Drag2 * FxMath.Abs(vel) + CoupleDamp * links;
            vel = (vel + (k * (tg - v.Off[i]) + AccA[i]) * dt) / (1f + c * dt);
            float off = v.Off[i] + vel * dt;
            if (off > maxOff) { off = maxOff; if (vel > 0f) vel = 0f; }
            else if (off < -maxOff) { off = -maxOff; if (vel < 0f) vel = 0f; }
            v.Vel[i] = vel; v.Off[i] = off;

            float lt = v.LiftTgt[i], lift = v.Lift[i], lv = v.LiftVel[i];
            float pull = lt > 0f ? Spring * (lt - lift) : 0f;
            float down = lift > 0f ? Fall + LiftHang * lift : 0f;
            float lc = (lt > 0f ? 8.4f : 3.5f) + Drag2 * FxMath.Abs(lv) + CoupleDamp * links;
            lv = (lv + (pull - down + AccB[i]) * dt) / (1f + lc * dt);
            lift += lv * dt;
            if (lift < 0f) { lift = 0f; lv = lv < -0.3f ? -lv * Flop : 0f; }
            else if (lift > maxLift) { lift = maxLift; if (lv > 0f) lv = 0f; }
            v.Lift[i] = lift; v.LiftVel[i] = lv;

            float hv = v.HemVel[i];
            hv += (HemK * (off - v.Hem[i]) - HemD * hv) * dt;
            float hem = v.Hem[i] + hv * dt, hemMax = maxOff * 1.2f;
            if (hem > hemMax) { hem = hemMax; if (hv > 0f) hv = 0f; }
            else if (hem < -hemMax) { hem = -hemMax; if (hv < 0f) hv = 0f; }
            v.HemVel[i] = hv; v.Hem[i] = hem;
            float hlv = v.HemLiftVel[i];
            hlv += (HemK * (lift - v.HemLift[i]) - HemD * hlv) * dt;
            float hl = v.HemLift[i] + hlv * dt;
            if (hl < 0f) { hl = 0f; if (hlv < 0f) hlv = 0f; }
            else if (hl > maxLift * 1.1f) { hl = maxLift * 1.1f; if (hlv > 0f) hlv = 0f; }
            v.HemLift[i] = hl; v.HemLiftVel[i] = hlv;

            energy += FxMath.Abs(off) + FxMath.Abs(vel) * 0.1f + lift + FxMath.Abs(lv) * 0.1f
                + FxMath.Abs(v.Hem[i]) + FxMath.Abs(hv) * 0.1f + hl + FxMath.Abs(hlv) * 0.1f;
        }
        return energy;
    }

    // 止まった布を垂れ下がりの形へそろえる
    private static void Rest(Veil v)
    {
        for (int i = 0; i < v.Along; i++)
        {
            v.Off[i] = 0f; v.Vel[i] = 0f; v.Lift[i] = 0f; v.LiftVel[i] = 0f;
            v.Hem[i] = 0f; v.HemVel[i] = 0f; v.HemLift[i] = 0f; v.HemLiftVel[i] = 0f;
        }
    }

    // 布の点 i の位置 (船か会場の座標)
    private static void ClothPoint(Veil v, int i, out float px, out float py)
    {
        if (v.Across) { px = v.X + v.Left + i * (v.W / (v.Along - 1)); py = v.Y; }
        else { px = v.X; py = v.Y + v.Bottom + i * (v.H / (v.Along - 1)); }
    }

    // 爆風を布に預ける (着くのは距離ぶん後)。blast = 爆発 (吸い戻しとはためきがある)・偽 = 押し
    private static void AddGust(Veil v, float cx, float cy, float reach, float strength, ushort seed, bool blast)
    {
        if (v.GustN == MaxGusts)
        {
            for (int k = 1; k < MaxGusts; k++)
            {
                v.GustX[k - 1] = v.GustX[k]; v.GustY[k - 1] = v.GustY[k]; v.GustK[k - 1] = v.GustK[k];
                v.GustT[k - 1] = v.GustT[k]; v.GustR[k - 1] = v.GustR[k]; v.GustSeed[k - 1] = v.GustSeed[k]; v.GustBlast[k - 1] = v.GustBlast[k];
            }
            v.GustN--;
        }
        int g = v.GustN++;
        v.GustX[g] = cx; v.GustY[g] = cy; v.GustK[g] = strength; v.GustR[g] = reach;
        v.GustT[g] = UnityEngine.Time.time; v.GustSeed[g] = seed; v.GustBlast[g] = blast;
    }

    // 預かった爆風を、着いた点へ与える。まだ残っていれば真
    private static bool Blow(Veil v, float now, float dt)
    {
        if (v.Drop > 0f || v.Shown < 1f) { v.GustN = 0; return false; }
        int n = v.Along;
        // 前に見た時刻から今までに着いた点だけを押す (呼ばれる間隔によらず 1 回ずつ)
        float prev = v.BlowAt;
        v.BlowAt = now;
        for (int g = 0; g < v.GustN; g++)
        {
            float age = now - v.GustT[g], was = prev - v.GustT[g], reach = v.GustR[g], cx = v.GustX[g], cy = v.GustY[g], s0 = v.GustSeed[g] * 0.37f;
            bool blast = v.GustBlast[g];
            float last = 0f;
            for (int i = 0; i < n; i++)
            {
                ClothPoint(v, i, out float px, out float py);
                float dx = px - cx, dy = py - cy, d = FxMath.Sqrt(dx * dx + dy * dy);
                if (d >= reach) continue;
                float arrive = d / WaveSpeed;
                if (arrive > last) last = arrive;
                float local = age - arrive;
                if (local < 0f) continue;
                float k = v.GustK[g] * (1f - d / reach);
                k *= k;
                // 同じ爆発なら全員の端末で同じ揺れ。点ごとのばらつきは隣と滑らかにつながる
                k *= 0.85f + 0.3f * FxMath.Sin(i * 0.5f + s0);
                // 横へ押す向き: 正面の幕は爆心から離れる横向き (真正面の爆発は横へ分かれない)、横の幕は幕の面から離れる向き
                float side = v.Across ? (dx >= 0f ? 1f : -1f) * FxMath.Min(1f, FxMath.Abs(dx) / 0.6f) : (v.X - cx >= 0f ? 1f : -1f);
                if (was < arrive)
                {
                    v.Vel[i] += side * GustKick * k;
                    if (v.Across) v.LiftVel[i] += GustKick * 1.3f * k;
                }
                else if (blast && was < arrive + SuckAt && local >= SuckAt)
                    v.Vel[i] -= side * GustKick * SuckBy * k;
                if (blast && local < Flutter)
                {
                    float fade = 1f - local / Flutter;
                    fade *= fade;
                    float t = age + s0;
                    float nz = FxMath.Sin(i * 0.6f + t * 19f) * FxMath.Sin(i * 0.21f - t * 7.3f + 1.7f * s0);
                    v.Vel[i] += nz * FlutterBy * k * fade * dt;
                    if (v.Across && nz > 0f) v.LiftVel[i] += nz * FlutterLift * k * fade * dt;
                }
            }
            if (age > last + (blast ? Flutter : SuckAt) + dt)
            {
                for (int k = g + 1; k < v.GustN; k++)
                {
                    v.GustX[k - 1] = v.GustX[k]; v.GustY[k - 1] = v.GustY[k]; v.GustK[k - 1] = v.GustK[k];
                    v.GustT[k - 1] = v.GustT[k]; v.GustR[k - 1] = v.GustR[k]; v.GustSeed[k - 1] = v.GustSeed[k]; v.GustBlast[k - 1] = v.GustBlast[k];
                }
                v.GustN--;
                g--;
            }
        }
        return v.GustN > 0;
    }

    // 正面の幕の襞の明るさ: 裾が寄った所は暗く、伸びた所は少し明るく、向こうへ煽られた所は暗い
    private static void Folds(Veil v, float dx)
    {
        int n = v.Along;
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            float a = v.Hem[i > 0 ? i - 1 : i], b = v.Hem[i < n - 1 ? i + 1 : i];
            float span = (i > 0 && i < n - 1 ? 2f : 1f) * dx;
            float comp = (b - a) / span;
            float f = 1f + 0.9f * FxMath.Clamp(comp, -0.6f, 0.25f) - 0.5f * FxMath.Min(0.5f, v.HemLift[i]);
            f = FxMath.Clamp(f, 0.5f, 1.12f);
            if (FxMath.Abs(f - 1f) < 0.01f) f = 1f;
            else any = true;
            v.Fold[i] = f;
        }
        v.Folded = any;
    }
}
