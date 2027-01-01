using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Fx;

// 根と花に呑まれている途中で死んだ体が、内側から緩んでヘドロへ崩れる (MRP/OvergrowMelt)。
// 始めのコマは死ぬ直前に見えていた姿 (その人の色・その時の育ち具合) と同じで、体も顔もそのまま流れて溜まりになる。
// 溜まりは本編の死体の描画物が持つ (FallenCorpse が写しから移す) ので、通報・会議で消える・運ばれるは本編の死体のまま。
internal static partial class Overgrowth
{
    private const float RotFrom = 0.03f;        // これより育っていなければ、普通の死体のまま
    private const float StillAt = 8.2f;         // 泡も止まり、書き換えをやめる秒
    private const float GhostAt = 2.3f;         // 幽霊が現れるまで (ほぼ崩れきった所)

    private sealed class Rot
    {
        public byte Id;
        public SpriteRenderer Sr;
        public Material Mat;                    // 今の材質 (死体が消えた時に一緒に消す)
        public PlayerControl Pc;
        public float Start;
        public bool Done, Hid;
    }

    private static readonly List<Rot> Rots = new();
    private static readonly int SecId = Shader.PropertyToID("_Sec"), SeedId = Shader.PropertyToID("_Seed");
    internal static int Rotted;

    internal static bool Rotting(byte id)
    {
        for (int i = 0; i < Rots.Count; i++) if (Rots[i].Id == id && Rots[i].Sr) return true;
        return false;
    }

    // この描画物はヘドロの板か (絵が体の形をしていないので、体の絵を型に使う処理は避ける)
    internal static bool IsSludge(SpriteRenderer sr)
    {
        if (Rots.Count == 0 || !sr) return false;
        for (int i = 0; i < Rots.Count; i++) if (Rots[i].Sr && Rots[i].Sr.Pointer == sr.Pointer) return true;
        return false;
    }

    // 呑まれている途中で死んだ (全員の端末で・死んだフレームのうちに)。体の絵が片付けられる前に、今の姿を写して崩し始める
    internal static void Died(byte id)
    {
        var v = Find(id);
        if (v == null) return;
        var proto = MrpBundle.OvergrowMaterials[1];
        // 逆再生が姿を片付けている時は崩さない
        if (Roles.RewindPlayback.Active || !proto || v.Shown < RotFrom || !v.Pose || !v.Pc || v.Size.x == 0f) { Remove(v); return; }
        var mat = new Material(proto) { hideFlags = HideFlags.HideAndDontSave };
        mat.SetVector(CellId, CellVec());
        // 引かれている最中なら、板は根のある所に置き、体は引き出されて見えていた姿・場所・向きのまま崩し始める
        var at = v.At;
        if (v.Pinned && v.T && v.Drawn)
        {
            var root = v.T.position;
            float dir = v.Left ? -1f : 1f;
            SetBody(mat, v.Drawn, (at.x - root.x) / v.Size.x * dir, (at.y - root.y) / v.Size.y, v.DrawnLeft != v.Left);
            mat.SetFloat(SkinId, v.SentSkin);
            at = FxMath.V3(root.x, root.y, at.z);
        }
        else SetBody(mat, v.Pose);
        mat.SetFloat(GrowId, v.Shown);
        mat.SetFloat(SecId, 0f);
        mat.SetFloat(SeedId, id * 0.137f % 1f);
        CopyTwoTone(v.Body, mat);
        var size = FxMath.V3(v.Size.x * CellW, v.Size.y * CellH, 1f);
        var sr = FallenCorpse.Sludge(v.Pc, Cell(), mat, at, size, v.Left, v.Body ? v.Body.sortingOrder : 0);
        if (!sr)
        {
            // 斬られて飛ぶ・二つに分かれる体は別の絵が担う: 根だけがその場に残って崩れる
            Object.Destroy(mat);
            if (v.Go && v.Sr.enabled) Tear(v); else Remove(v);
            return;
        }
        Veil(v);
        Rots.Add(new Rot { Id = id, Pc = v.Pc, Sr = sr, Start = Time.time });
        Rotted++;
        // 死んだ人を音の主にすると幽霊にしか聞こえないので、場所だけの音にする
        Hearing.At("rot_collapse", v.At.x, v.At.y, 9f, 0.9f);
    }

    private static readonly int TwoId = Shader.PropertyToID("_Two");

    // 2 色塗りの人は、塗りの境目と 2 色目も引き継ぐ
    private static void CopyTwoTone(SpriteRenderer body, Material to)
    {
        var m = body ? body.sharedMaterial : null;
        if (!m || m.shader != MrpBundle.PlayerGradientShader) return;
        to.SetFloat(TwoId, 1f);
        to.SetColor("_BodyColor2", m.GetColor("_BodyColor2"));
        to.SetColor("_BackColor2", m.GetColor("_BackColor2"));
        to.SetVector("_GradRect", new Vector4(m.GetFloat("_GradX0"), m.GetFloat("_GradY0"), m.GetFloat("_GradSX"), m.GetFloat("_GradSY")));
        to.SetVector("_GradW", new Vector4(m.GetFloat("_GradWX"), m.GetFloat("_GradWY"), m.GetFloat("_GradW0"), 1f)); // w = 2 色塗りの印 (塗り方を戻す時に見る)
        to.SetVector("_GradEdge", new Vector4(m.GetFloat("_GradPos"), m.GetFloat("_GradSoft"), 0f, 0f));
    }

    // 誰の物か分からない塗り方にする (on) / 戻す。1 色目は呼ぶ側が塗る
    internal static void Plain(SpriteRenderer sr, bool on)
    {
        var m = sr ? sr.sharedMaterial : null;
        if (m && m.HasProperty(TwoId)) m.SetFloat(TwoId, on ? 0f : m.GetVector("_GradW").w > 0.5f ? 1f : 0f);
    }

    private const float VeilFor = 0.5f;

    // 生きている間は帽子などの上を根が覆っていた。溜まりの板は帽子より奥なので、今の重ね絵をその場の手前に残して溶け込ませ、
    // 倒れた瞬間に帽子が根の上へ飛び出さないようにする
    private static void Veil(Vine v)
    {
        var root = Roles.FxRoot.Get();
        if (!v.Go || !v.Sr.enabled || !root) { Remove(v); return; }
        Fell(v);
        Core.Discard.Move(v.T, root);
        v.Torn = v.Veil = true;
        v.TornAt = Time.time;
    }

    // 写しから本編の死体の描画物へ移った
    internal static void Moved(SpriteRenderer from, SpriteRenderer to)
    {
        for (int i = 0; i < Rots.Count; i++)
            if (Rots[i].Sr && Rots[i].Sr.Pointer == from.Pointer) { Rots[i].Sr = to; return; }
    }

    private static void TickRot()
    {
        if (Rots.Count == 0 || Roles.RewindPlayback.Active) return;
        float now = Time.time;
        for (int i = Rots.Count - 1; i >= 0; i--)
        {
            var r = Rots[i];
            if (!r.Sr)
            {
                if (r.Mat) Object.Destroy(r.Mat);
                Rots.RemoveAt(i);
                continue;
            }
            if (r.Done) continue;
            float t = now - r.Start;
            if (r.Pc) Ghost(r, t);
            if (t >= StillAt) { t = StillAt; r.Done = true; }
            // 色を塗り直すと材質が複製されて付け替わるので、毎回たどる
            var m = r.Sr.sharedMaterial;
            if (!m) continue;
            r.Mat = m;
            m.SetFloat(SecId, t);
        }
    }

    // 死んだ人の幽霊 (本人と幽霊の画面にだけ見える) は、体が崩れきるまで出さない (崩れる体の真上に立って隠すため)
    private static void Ghost(Rot r, float t)
    {
        if (t < GhostAt && r.Pc.Data != null && r.Pc.Data.IsDead && !MeetingHud.Instance)
        {
            // 本編は幽霊が見える画面で毎回見えるように書き戻すので、その後で隠し直す
            if (r.Pc.Visible) { r.Pc.Visible = false; r.Hid = true; }
            return;
        }
        var lp = PlayerControl.LocalPlayer;
        if (r.Hid && lp && lp.Data != null && (lp.Data.IsDead || r.Pc.Data is { IsDead: false })) r.Pc.Visible = true;
        r.Pc = null;
    }

    internal static string DescribeRot() => $"rot live={Rots.Count} total={Rotted}";
}
