using System.Collections.Generic;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 体が粒になって消える (魔界に飲まれて乗り遅れた人)。体は下から上へ薄れていき、薄れた所から黒い灰と
// 赤く燃え残った粒が剥がれて、上へ吸い上げられながら散る。体の姿は本編の透け (SetPhantomRoleAlpha) で薄くし、最後に消す
internal static class AshFade
{
    private const int Flecks = 70;

    private sealed class Fleck
    {
        public SpriteRenderer Sr;
        public Vector2 P, V;
        public float Born, Life, Size, Spin;
        public bool Ember;
    }

    private static Sprite _dot;

    internal static void Play(PlayerControl p, float seconds)
    {
        if (!p) return;
        if (!_dot) _dot = FxSprites.Rect(32, 32, FxSprites.Soft, "MrpAshFleck");
        var root = FxRoot.Get();
        Vector2 feet = p.GetTruePosition();
        var center = feet + new Vector2(0f, 0.42f);
        float z = (feet.y + 0.3636f) / 1000f - 0.0004f;
        var rnd = new System.Random(p.PlayerId * 7919 + (int)(Time.time * 10f));
        var flecks = new List<Fleck>(Flecks);
        float start = Time.time;
        for (int i = 0; i < Flecks; i++)
        {
            var go = FxRoot.New("MrpAsh", 0, root);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = _dot;
            bool ember = rnd.NextDouble() < 0.28;
            // 体の形 (縦長の楕円) の中に置く。下の粒ほど先に剥がれる
            float u = (float)rnd.NextDouble() * 2f - 1f, v = (float)rnd.NextDouble() * 2f - 1f;
            var at = center + new Vector2(u * 0.32f, v * 0.48f);
            float born = start + seconds * 0.8f * (v * 0.5f + 0.5f) + (float)rnd.NextDouble() * 0.12f;
            sr.color = ember ? new Color(1f, 0.32f, 0.12f, 0f) : new Color(0.09f, 0.07f, 0.07f, 0f);
            go.transform.position = new Vector3(at.x, at.y, z);
            float size = ember ? 0.035f + (float)rnd.NextDouble() * 0.03f : 0.05f + (float)rnd.NextDouble() * 0.06f;
            go.transform.localScale = new Vector3(size, size, 1f);
            flecks.Add(new Fleck
            {
                Sr = sr, P = at, Born = born, Life = 1.1f + (float)rnd.NextDouble() * 0.9f, Size = size, Ember = ember,
                V = new Vector2(((float)rnd.NextDouble() - 0.5f) * 0.6f, 0.5f + (float)rnd.NextDouble() * 0.9f),
                Spin = (float)rnd.NextDouble() * 6.28f,
            });
        }
        Hearing.At("burn_sizzle", feet.x, feet.y, 7f, 0.6f);
        UchuKit.EveryFrame(() =>
        {
            float now = Time.time, dt = Time.deltaTime;
            float k = Mathf.Clamp01((now - start) / seconds);
            // 体を透かしていく。倒れたら (遅くても崩れ終えて 2 秒後に) 透けを戻す
            // (幽霊の見え方は本編に任せる・倒れずに済んだ人を透けたまま残さない)
            bool done = k >= 1f && (!PortKit.Alive(p) || now - start > seconds + 2f);
            if (p && p.cosmetics) p.cosmetics.SetPhantomRoleAlpha(done ? 1f : 1f - k);
            if (done && p && PortKit.Alive(p) && !Flight.Voyage.On) p.Visible = true;
            bool any = false;
            foreach (var f in flecks)
            {
                if (!f.Sr) continue;
                float t = now - f.Born;
                if (t < 0f) { any = true; continue; }
                float a = t < 0.15f ? t / 0.15f : 1f - Mathf.Clamp01((t - 0.15f) / f.Life);
                if (a <= 0f && t > 0.15f) { Object.Destroy(f.Sr.gameObject); f.Sr = null; continue; }
                any = true;
                // 上へ吸い上げられ、横に揺れる
                f.Spin += dt * 3f;
                f.V += new Vector2(Mathf.Sin(f.Spin) * 0.6f * dt, 0.9f * dt);
                f.P += f.V * dt;
                var c = f.Sr.color;
                c.a = a * (f.Ember ? 1f : 0.85f);
                f.Sr.color = c;
                f.Sr.transform.position = new Vector3(f.P.x, f.P.y, f.Sr.transform.position.z);
                float s = f.Size * (f.Ember ? 1f : 1f - 0.5f * Mathf.Clamp01(t / f.Life));
                f.Sr.transform.localScale = new Vector3(s, s, 1f);
            }
            return any || !done;
        });
    }
}
