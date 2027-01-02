using System;
using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Fx;

// 全身を 1 コマずつ描き替える動き (本編の変身やキルの絵と同じ作り)。
// 本人の体の絵そのものを、本編のアニメが絵を書いた後 (LateUpdate) に連番の絵へ書き換える。24 コマ/秒。
// 体の描画物は 1 つのままなので、色・向き・大きさ・前後・帽子との重なりは本編のまま。やめれば次のフレームに本編の絵へ戻る。
// 絵は 2 通り: 本編が持っている絵を名前で読む (Vanilla)・同梱の格子の絵 (Own。本編の体の絵と同じ細かさで描く)。
// 帽子とバイザーは絵ごとの頭の動きに合わせて追わせる (足した分だけを差し替えるので、他の演出が覚えた位置を汚さない)。
// 服は立ち姿の形なので流している間は隠す。頭の無い絵 (NaN) では着せ替えを全部隠す。
// 出している人がいない間は Unity に触らない。着せ替えの位置は絵が変わるコマでだけ書く。
internal static partial class CrewFlip
{
    private const float Fps = 24f;
    private const float Ppu = 100f;               // 本編の体の絵と同じ (1 単位 = 100 px)
    private const float VanillaFeet = 103f;       // 本編の立ち絵 (idle) の原点から縁の下の端まで (px)

    private sealed class Clip
    {
        public string Name, Prefix;               // Prefix = 本編の絵の名前の頭 (null = 同梱の絵)
        public int W, H, Cols, Rows, Loop;
        public float FeetX, FeetY;                // 同梱の絵の足元 (升の中の px・上から)
        public ushort[] Nums;
        public byte[] Seq;
        public float[] Ax, Ay;                    // 絵ごとの頭の動き (右向きの時・単位)。null = 着せ替えを隠したまま
        public float Ox, Oy;                      // 本編の絵の原点を立ち絵の足元へ合わせるずらし (右向きの時・絵の単位)
        public float[] Oxs;                       // 絵ごとの横のずらし (吹き飛ぶ連番をその場の動きにする)。null = Ox だけ
        public bool Mirror;                       // 左を向いて描かれた本編の絵 (撃たれる被害者など): 左右を返して流す
        public bool Cut;                          // 体から離れた塊 (キルの化け物の手など) を読んだ時に消す
        public Sprite[] Sprites;
        public bool Under;                        // 後ろの層 (運んでいる物より奥に置く手など) の絵も持つ (同梱の絵だけ)
        public Sprite[] UnderSprites;
        public bool Searched;

        // 本編の別の場面の絵 (キルの被害者など) は原点が立ち絵と違う所にあるので、そのまま差すと体が元の場所からずれる
        public static Clip Vanilla(string name, string prefix, ushort[] nums, float ox, float oy, int loop, byte[] seq, float[] ax, float[] ay,
            bool mirror = false, float[] offx = null, bool cut = false) =>
            new() { Name = name, Prefix = prefix, Nums = nums, Ox = ox, Oy = oy, Loop = loop, Seq = seq, Ax = ax, Ay = ay, Mirror = mirror, Oxs = offx, Cut = cut };

        // ax/ay = 絵ごとの頭の動き (省くと流している間は着せ替えを隠す)
        public static Clip Own(string name, int w, int h, int cols, int rows, float feetX, float feetY, int loop, byte[] seq, float[] ax = null, float[] ay = null, bool under = false) =>
            new() { Name = name, W = w, H = h, Cols = cols, Rows = rows, FeetX = feetX, FeetY = feetY, Loop = loop, Seq = seq, Ax = ax, Ay = ay, Under = under };
    }

    private sealed class Show
    {
        public PlayerControl Pc;
        public byte Id;
        public Clip C;
        public float Start, Until;                // Until = この時刻で終える (0 = 連番が終われば終える・回る連番は Stop まで)
        public Transform Cos;
        public SpriteRenderer Body, Skin;
        public int Cur = -1, Last;
        public bool Flip, CosHidden, SkinHidden;
        public float Rate = 1f;                   // 逆に流す時: 連番を seconds の間に流しきる速さ (0 = 前へ流す)
        public bool Fallen;                       // 倒れる流し方: 着せ替えは消さずに体から落とし、流している間に死んだら今の絵を死体にする
        public float K = 1f, Cx, Cy;              // 絵の 1 単位が着せ替えの親の何単位か・着せ替えに今足している分
        public float Bx, By;                      // 体の絵の位置に今足している分 (足元合わせ)
        public SpriteRenderer Under;              // 後ろの層 (体の子・本人の色で塗る)
        public int UnderColor;                    // 後ろの層を塗った色
        public float UnderZ = float.NaN;          // 後ろの層を置く世界の奥行き (NaN = 体のすぐ奥)
        public float Lift;                        // 体と着せ替えを持ち上げる高さ (絵の単位・宙に浮かせて運ぶ時)
        public bool Ghost;                        // 幽霊の体 (死んでいるのが当たり前)
        public int Held = -1;                     // 0 以上 = 時間で進めず、この絵で止める (使い手が毎フレーム選ぶ)
        public float BodyPar, CosPar, BodyParZ = 1f, CosParZ = 1f; // 体の絵と着せ替えの親の世界の倍率 (ずらす時に 1 回測る・Z は奥行き)
        public float Sx, Sy, Sz;                  // 体と着せ替えを今ずらしている分 (世界の単位)
        public float Bsx, Bsy, Bsz, Csx, Csy, Csz; // そのうち体の絵・着せ替えの位置に足し終えた分 (それぞれの親の単位)
        public Transform Names;                   // 名前の札 (体をずらしている間は一緒に動かす)
        public float Nsx, Nsy, NamesPar, Sn;
        public sbyte Face = -1;                   // 向かせる向き (-1 = 本編の向きのまま・0 = 右・1 = 左)。歩く向きと逆を向いたまま下がる姿に
    }

    private static readonly List<Show> Live = new();
    private static int _shipGen = -1, _searchGen = -1;
    internal static int Played, Refused, NoArt;

    internal static bool IsPlaying(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id) return true;
        return false;
    }

    // 流している連番の名前 (流していなければ null)
    internal static bool HidesCosmetics(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id && Live[i].CosHidden) return true;
        return false;
    }

    internal static string ClipOf(byte id)
    {
        for (int i = 0; i < Live.Count; i++) if (Live[i].Id == id) return Live[i].C.Name;
        return null;
    }

    // seconds = 出しておく長さ (0 = 連番が終わるまで。回る連番は Stop まで)。
    // fallen = 倒れる流し方 (服と、頭の無い絵へ移る時の帽子・バイザーを周りへ落とす。流している間に死んだら倒れた姿のまま死体になる)
    // reverse = 終わりのコマから始めのコマへ、seconds の間に流しきる (倒れた姿から起き上がる)。回る連番には使わない
    // ghost = 幽霊の体の絵を描き替える (幽霊の画面にだけ見える。死んでいても止めない)
    // from = 連番をこのコマ (24fps の番号) から流し始める
    internal static bool Play(PlayerControl pc, string name, float seconds = 0f, bool fallen = false, bool reverse = false, bool ghost = false, int from = 0)
    {
        Clip c = Find(name);
        if (!pc || c == null || pc.Data == null || pc.Data.IsDead != ghost || pc.inVent || pc.cosmetics == null) { Refused++; return false; }
        if (!Load(c)) { NoArt++; return false; }
        byte id = pc.PlayerId;
        // 体や着せ替えを別の演出が動かしている・隠している間は始めない (隠す/出すの取り合いになる)
        // エモートは譲る (下の ReleaseBody で終わる)
        if (Terrain.CrewBrace.Posed(id) || Terrain.CrewGrip.Flying(id) || Roles.DuelTumble.Posing(id)
            || Roles.DuelShade.On(id) || Roles.ImpostorMaw.HidesCosmetics(id) || Roles.Neutral.RaccoonCarryFx.IsLifted(id) || Roles.RocketCannon.Posing(id)) { Refused++; return false; }
        var cos = pc.cosmetics;
        var body = cos.currentBodySprite != null ? cos.currentBodySprite.BodySprite : null;
        if (!body) { Refused++; return false; }
        Stop(id);
        Roles.SamuraiBlade.ReleaseBody(id);
        if (Live.Count == 0) _shipGen = Terrain.GameClock.ShipGen;

        var s = new Show { Pc = pc, Id = id, C = c, Start = Time.time, Body = body, Cos = cos.transform, Fallen = fallen, Ghost = ghost };
        s.Until = seconds > 0f ? s.Start + seconds : 0f;
        if (from > 0) s.Start -= from / Fps;
        if (reverse) s.Rate = seconds > 0f ? -c.Seq.Length / (Fps * seconds) : -1f;
        s.Skin = cos.skin ? cos.skin.layer : null;
        // 頭の動きは絵の単位 (100 px = 1) なので、着せ替えの親の単位へ直す (体の絵は縮めて置かれている)
        float ps = s.Cos.parent ? s.Cos.parent.lossyScale.x : 1f;
        s.K = ps > 0.001f ? body.transform.lossyScale.x / ps : 1f;
        s.Flip = body.flipX;
        if (c.Under)
        {
            s.Under = NewUnder(pc, body);
            s.UnderColor = cos.ColorId;
        }
        Live.Add(s);
        Played++;
        Hide(s);
        Frame(s, reverse ? Tick(s, s.Start) : from);
        Feet(s);
        body.sprite = c.Sprites[s.Cur];
        if (c.Mirror) body.flipX = !s.Flip;
        return true;
    }

    // 後ろの層: 体と同じ原点・大きさ・向きで重なる別の描画物 (奥行きだけ UnderAt で決める)
    private static SpriteRenderer NewUnder(PlayerControl pc, SpriteRenderer body)
    {
        var go = new GameObject("MrpFlipUnder") { layer = body.gameObject.layer };
        go.transform.SetParent(body.transform, false);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sharedMaterial = body.sharedMaterial;
        int color = pc.CurrentOutfit != null ? pc.CurrentOutfit.ColorId : pc.Data.DefaultOutfit.ColorId;
        if (color >= 0 && color < Palette.PlayerColors.Length) PlayerMaterial.SetColors(color, sr);
        sr.enabled = false;
        return sr;
    }

    // 後ろの層を置く世界の奥行き (運んでいる人の体より少し奥など)。毎フレーム呼んでよい
    internal static void UnderAt(byte id, float z)
    {
        foreach (var s in Live) if (s.Id == id) s.UnderZ = z;
    }

    // 流している間、歩く向きに関わらずこの向きを向かせる (本編が歩く向きへ返した後に毎フレーム書き戻す)
    internal static void Face(byte id, bool left)
    {
        foreach (var s in Live) if (s.Id == id) s.Face = (sbyte)(left ? 1 : 0);
    }

    // この体の描画物に流している絵の、立ち姿の頭からの動き (体の描画物の中の位置・右向きの時)。流していない・頭の無い絵なら false
    internal static bool HeadMove(IntPtr body, out float x, out float y)
    {
        x = y = 0f;
        foreach (var s in Live)
        {
            if (s.Cur < 0 || s.CosHidden || s.C.Ax == null || !s.Body || s.Body.Pointer != body) continue;
            float ax = s.C.Ax[s.Cur];
            if (float.IsNaN(ax)) return false;
            // 体の絵は足元を合わせるために動かしてあるので、その分を引く (Feet と同じ値)
            x = ax - (s.C.Oxs != null ? s.C.Oxs[s.Cur] : s.C.Ox);
            y = s.C.Ay[s.Cur] - s.C.Oy;
            return true;
        }
        return false;
    }

    // 流している間、体と帽子をこの高さ (絵の単位) だけ持ち上げる。毎フレーム呼んでよい (変わった時だけ書く)
    internal static void Lift(byte id, float y)
    {
        foreach (var s in Live)
            if (s.Id == id && s.Lift != y)
            {
                s.Lift = y;
                Feet(s);
                if (s.Cur >= 0) Head(s, s.Cur);
            }
    }

    // 流している連番を時間で進めず、この絵で止める (使い手が引き具合などで絵を選ぶ時。毎フレーム呼んでよい)
    internal static void Pose(byte id, int frame)
    {
        foreach (var s in Live)
            if (s.Id == id && frame >= 0 && frame < s.C.Sprites.Length)
            {
                s.Held = frame;
                if (frame != s.Cur) Set(s, frame);
            }
    }

    // 流している間、体と着せ替えと名前の札を本当の位置からこれだけ (世界の単位) ずらして見せる。毎フレーム呼んでよい。
    // names = 名前の札だけさらに持ち上げる高さ (体を寄せ合って札が重なる時)
    internal static void Shift(byte id, float x, float y, float z, float names = 0f)
    {
        foreach (var s in Live)
            if (s.Id == id && (s.Sx != x || s.Sy != y || s.Sz != z || s.Sn != names))
            {
                s.Sx = x;
                s.Sy = y;
                s.Sz = z;
                s.Sn = names;
                Slide(s);
            }
    }

    // 流している人の体の絵の原点 (ずらしと足元合わせを除いた世界の位置) と、絵の 1 単位が世界の何単位か
    internal static bool Rest(byte id, out Vector3 at, out float scale)
    {
        foreach (var s in Live)
            if (s.Id == id && s.Body)
            {
                var t = s.Body.transform;
                var p = t.position;
                Measure(s);
                float par = s.BodyPar;
                scale = FxMath.Abs(t.localScale.y) * par;
                at = FxMath.V3(p.x - (s.Bx + s.Bsx) * par, p.y - (s.By + s.Bsy) * par, p.z - s.Bsz * s.BodyParZ);
                return true;
            }
        at = default;
        scale = 0f;
        return false;
    }

    private static void Measure(Show s)
    {
        if (s.BodyPar > 0f) return;
        var b = s.Body ? s.Body.transform.parent : null;
        var c = s.Cos ? s.Cos.parent : null;
        s.BodyPar = b ? FxMath.Abs(b.lossyScale.y) : 1f;
        s.CosPar = c ? FxMath.Abs(c.lossyScale.y) : 1f;
        if (s.BodyPar < 0.001f) s.BodyPar = 1f;
        s.BodyParZ = b ? FxMath.Abs(b.lossyScale.z) : 1f;
        s.CosParZ = c ? FxMath.Abs(c.lossyScale.z) : 1f;
        if (s.BodyParZ < 0.001f) s.BodyParZ = 1f;
        if (s.CosParZ < 0.001f) s.CosParZ = 1f;
        var root = s.Pc ? s.Pc.transform : null;
        s.Names = root ? root.Find("Names") : null;
        s.NamesPar = root ? FxMath.Abs(root.lossyScale.y) : 1f;
        if (s.NamesPar < 0.001f) s.NamesPar = 1f;
        if (s.CosPar < 0.001f) s.CosPar = 1f;
    }

    // ずらしの分を、体の絵と着せ替えのそれぞれの親の単位で足し直す
    private static void Slide(Show s)
    {
        Measure(s);
        if (s.Body)
        {
            var t = s.Body.transform;
            float par = s.BodyPar;
            var p = t.localPosition;
            float x = s.Sx / par, y = s.Sy / par, z = s.Sz / s.BodyParZ;
            t.localPosition = FxMath.V3(p.x + x - s.Bsx, p.y + y - s.Bsy, p.z + z - s.Bsz);
            s.Bsx = x;
            s.Bsy = y;
            s.Bsz = z;
        }
        if (s.Cos)
        {
            float par = s.CosPar;
            var p = s.Cos.localPosition;
            float x = s.Sx / par, y = s.Sy / par, z = s.Sz / s.CosParZ;
            s.Cos.localPosition = FxMath.V3(p.x + x - s.Csx, p.y + y - s.Csy, p.z + z - s.Csz);
            s.Csx = x;
            s.Csy = y;
            s.Csz = z;
        }
        if (s.Names)
        {
            var p = s.Names.localPosition;
            float x = s.Sx / s.NamesPar, y = (s.Sy + s.Sn) / s.NamesPar;
            s.Names.localPosition = FxMath.V3(p.x + x - s.Nsx, p.y + y - s.Nsy, p.z);
            s.Nsx = x;
            s.Nsy = y;
        }
    }

    internal static void Stop(byte id)
    {
        for (int i = Live.Count - 1; i >= 0; i--)
            if (Live[i].Id == id)
            {
                End(Live[i]);
                Live.RemoveAt(i);
            }
    }

    internal static void ClearAll()
    {
        for (int i = 0; i < Live.Count; i++) End(Live[i]);
        Live.Clear();
    }

    internal static void Tick()
    {
        if (Live.Count == 0) return;
        if (_shipGen != Terrain.GameClock.ShipGen || MeetingHud.Instance || Roles.RewindPlayback.Active)
        {
            ClearAll();
            return;
        }
        float now = Time.time;
        for (int i = Live.Count - 1; i >= 0; i--)
        {
            var s = Live[i];
            int tick = Tick(s, now);
            bool done = s.Until > 0f ? now >= s.Until : s.Rate < 0f ? tick <= 0 && now > s.Start : s.C.Loop < 0 && tick >= s.C.Seq.Length;
            if (done || !s.Pc || !s.Body || s.Pc.Data == null || s.Pc.Data.IsDead != s.Ghost || s.Pc.Data.Disconnected || s.Pc.inVent)
            {
                End(s);
                Live.RemoveAt(i);
                continue;
            }
            if (!s.Pc.Visible)
            {
                // 見えない所から出てくる時に本編が着せ替えを出し直すので、次のコマで決め直す
                s.CosHidden = false;
                s.Cur = -1;
                continue;
            }
            // 倒れる流し方は始めた時の向きのまま (動けない人でも他人の画面では位置の補正で本編が向きを変えることがあり、
            // 伏せた姿と死体が倒れた時と逆を向く)。LateTick で体の向きを書き戻す
            // 左右を返して流す絵では体の向きを書き換えているので、本来の向きは着せ替えから読む
            bool flip = s.Face >= 0 ? s.Face == 1 : s.C.Mirror ? s.Pc.cosmetics.FlipX : s.Body.flipX;
            if (!s.Fallen && flip != s.Flip)
            {
                s.Flip = flip;
                s.Cur = -1;
                Feet(s);
            }
            Frame(s, tick);
        }
    }

    // 本編のアニメが体の絵を書いた後に上書きする (毎フレーム書き直されるので毎フレーム)
    internal static void LateTick()
    {
        for (int i = 0; i < Live.Count; i++)
        {
            var s = Live[i];
            if (s.Cur < 0 || !s.Body) continue;
            // 帽子を出し直すと (頭の無い絵が終わった時・他の演出が終わった時・本編の描き直し) 服も一緒に出るので、描く直前に隠す
            Hide(s);
            s.Body.sprite = s.C.Sprites[s.Cur];
            if (s.Under) LayUnder(s);
            if (s.Face >= 0)
            {
                // 着せ替え (帽子・バイザー・服) も同じ向きへ。本編は歩く向きが変わった時に返すので、違う時だけ書く
                bool left = s.Face == 1;
                if (s.Pc.cosmetics.FlipX != left) s.Pc.cosmetics.SetFlipX(left);
                // 左を向いて描かれた絵は体の絵だけ逆に返す
                bool bodyLeft = s.C.Mirror ? !left : left;
                if (s.Body.flipX != bodyLeft) s.Body.flipX = bodyLeft;
                continue;
            }
            bool want = s.C.Mirror ? !s.Flip : s.Flip;
            if ((s.Fallen || s.C.Mirror) && s.Body.flipX != want) s.Body.flipX = want;
        }
    }

    private static void LayUnder(Show s)
    {
        var u = s.Under;
        bool on = s.Body.enabled && s.Pc.Visible && !float.IsNaN(s.UnderZ);
        if (u.enabled != on) u.enabled = on;
        if (!on) return;
        u.sprite = s.C.UnderSprites[s.Cur];
        bool left = s.Face >= 0 ? s.Face == 1 : s.Body.flipX;
        if (u.flipX != left) u.flipX = left;
        u.color = s.Body.color;
        var p = u.transform.position;
        if (p.z != s.UnderZ) u.transform.position = FxMath.V3(p.x, p.y, s.UnderZ);
    }

    // 今流すコマの番号 (逆に流す時は終わりから数える)
    private static int Tick(Show s, float now)
    {
        if (s.Rate > 0f) return (int)((now - s.Start) * Fps);
        int back = (int)((now - s.Start) * Fps * -s.Rate);
        int t = s.C.Seq.Length - 1 - back;
        return t < 0 ? 0 : t;
    }

    private static void Frame(Show s, int tick)
    {
        var seq = s.C.Seq;
        int n = seq.Length;
        if (tick >= n) tick = s.C.Loop >= 0 && s.C.Loop < n ? s.C.Loop + (tick - n) % (n - s.C.Loop) : n - 1;
        int f = s.Held >= 0 ? s.Held : seq[tick];
        if (f != s.Cur) Set(s, f);
    }

    private static void Set(Show s, int f)
    {
        s.Cur = s.Last = f;
        // 流している間に姿が替わったら、後ろの層も今の色へ
        if (s.Under && s.Pc && s.Pc.cosmetics && s.Pc.cosmetics.ColorId != s.UnderColor)
        {
            s.UnderColor = s.Pc.cosmetics.ColorId;
            PlayerMaterial.SetColors(s.UnderColor, s.Under);
        }
        Head(s, f);
        if (s.C.Oxs != null) Feet(s);
    }

    // 帽子とバイザーを絵の頭に追わせる。頭の無い絵では着せ替えを隠す
    private static void Head(Show s, int f)
    {
        var c = s.C;
        float ax = c.Ax != null ? c.Ax[f] : float.NaN;
        bool hide = float.IsNaN(ax);
        if (hide != s.CosHidden)
        {
            // 倒れる流し方では、消す前に今の場所から帽子とバイザーを落とす
            if (hide && s.Fallen) FallenCorpse.ShedCosmetics(s.Pc, true, false);
            s.CosHidden = hide;
            if (hide || !CosmeticsHold.Others(s.Id, CosmeticsHold.By.Flip)) s.Pc.cosmetics.SetBodyCosmeticsVisible(!hide);
        }
        if (hide || !s.Cos) return;
        float tx = (s.Flip ? -ax : ax) * s.K, ty = (c.Ay[f] + s.Lift) * s.K;
        if (tx == s.Cx && ty == s.Cy) return;
        var p = s.Cos.localPosition;
        s.Cos.localPosition = FxMath.V3(p.x + tx - s.Cx, p.y + ty - s.Cy, p.z);
        s.Cx = tx;
        s.Cy = ty;
    }

    // 体の絵を足元合わせの分だけ動かす (左右が反転すると原点の左右も反転する)。
    // 足した分だけを差し替えるので、同時に体を動かす他の演出 (チキンの震えなど) の分は消さない
    private static void Feet(Show s)
    {
        var c = s.C;
        float ox = c.Oxs != null && s.Cur >= 0 ? c.Oxs[s.Cur] : c.Ox;
        if (!s.Body || (ox == 0f && c.Oy == 0f && s.Lift == 0f && s.Bx == 0f && s.By == 0f)) return;
        var t = s.Body.transform;
        var l = t.localScale;
        float tx = (s.Flip ? -ox : ox) * l.x, ty = (c.Oy + s.Lift) * l.y;
        if (tx == s.Bx && ty == s.By) return;
        var p = t.localPosition;
        t.localPosition = FxMath.V3(p.x + tx - s.Bx, p.y + ty - s.By, p.z);
        s.Bx = tx;
        s.By = ty;
    }

    // 服は立ち姿の形なので隠す。本編が出し直したら隠し直す (歩きの絵への切り替え・見えない所から出てきた時)
    private static void Hide(Show s)
    {
        if (s.Skin && s.Skin.enabled)
        {
            // 倒れる流し方では、服は体から外れて落ちる
            if (s.Fallen && !s.SkinHidden) FallenCorpse.ShedCosmetics(s.Pc, false, true);
            s.Skin.enabled = false;
            s.SkinHidden = true;
        }
    }

    // ほかの演出がこのコマの後の方で着せ替えを出し直した: 流している人の服をすぐ隠し直す (次のコマまで待つと、立ち姿の服が 1 コマ見える)
    internal static void KeepSkinHidden(byte id)
    {
        foreach (var s in Live) if (s.Id == id && s.Cur >= 0) Hide(s);
    }

    private static void End(Show s)
    {
        // 根に呑まれている途中で死んだ: 姿勢と帽子の位置を戻す前に、今の姿をヘドロへ渡す
        if (!s.Ghost && s.Pc && s.Pc.Data != null && s.Pc.Data.IsDead && Overgrowth.Has(s.Id) && !MeetingHud.Instance) Overgrowth.Died(s.Id);
        if (s.Under)
        {
            // 色を書いた時に複製された材質は描画物を消しても残るので一緒に消す (体の材質は消さない)
            var m = s.Under.sharedMaterial;
            if (m && (!s.Body || m != s.Body.sharedMaterial)) UnityEngine.Object.Destroy(m);
            UnityEngine.Object.Destroy(s.Under.gameObject);
        }
        if (s.Fallen)
        {
            // 流している間に死んだ: 今の姿のまま死体になる。生きていれば落ちた物は少し待って消える
            if (s.Pc && s.Pc.Data != null && s.Pc.Data.IsDead && !Roles.Captive.Is(s.Id) && s.Body) FallenCorpse.Corpse(s.Pc, s.C.Sprites[s.Last], s.Body, s.C.Mirror ? !s.Flip : s.Flip);
            else FallenCorpse.Ended(s.Id);
        }
        if (s.Sx != 0f || s.Sy != 0f || s.Sz != 0f || s.Sn != 0f)
        {
            s.Sx = s.Sy = s.Sz = s.Sn = 0f;
            Slide(s);
        }
        if (s.Cos && (s.Cx != 0f || s.Cy != 0f))
        {
            var p = s.Cos.localPosition;
            s.Cos.localPosition = FxMath.V3(p.x - s.Cx, p.y - s.Cy, p.z);
            s.Cx = s.Cy = 0f;
        }
        // 死体を写した後で戻す (死体は倒れた絵を差していた時の位置に置く)
        if (s.Body && (s.Bx != 0f || s.By != 0f))
        {
            var t = s.Body.transform;
            var p = t.localPosition;
            t.localPosition = FxMath.V3(p.x - s.Bx, p.y - s.By, p.z);
            s.Bx = s.By = 0f;
        }
        if (!s.Pc || s.Pc.cosmetics == null) return;
        // 向きを止めていた体を本編の向きへ戻す
        if ((s.Fallen || s.C.Mirror) && s.Body) s.Body.flipX = s.Pc.cosmetics.FlipX;
        // ベントの中などで本編が隠している人と、別の演出が着せ替えを隠している人は出さない (それぞれ終わる時に戻る)
        bool show = s.Pc.Visible;
        bool free = show && !CosmeticsHold.Others(s.Id, CosmeticsHold.By.Flip);
        if (s.SkinHidden && s.Skin) s.Skin.enabled = free;
        if (s.CosHidden && free) s.Pc.cosmetics.SetBodyCosmeticsVisible(true);
    }

    private static Clip Find(string name)
    {
        for (int i = 0; i < Clips.Length; i++) if (Clips[i].Name == name) return Clips[i];
        return null;
    }

    // 絵を先に読んでおく (初めて動く瞬間に読むと止まる)
    internal static void Warm(string name)
    {
        foreach (var c in Clips)
            if (c.Name == name && c.Prefix == null && !(c.Sprites != null && c.Sprites.Length > 0 && c.Sprites[0]))
                Preload.Image("Icons", "crewflip_" + name, () => Load(c));
    }

    // 連番の 1 枚と、その置き方 (体を複製した絵に同じ姿勢を取らせる使い手)。(ox, oy) = 足元合わせ・(ax, ay) = 頭の動き (NaN = 頭の無い絵)・mirror = 左を向いて描かれた絵
    internal static bool Art(string name, int i, out Sprite sp, out float ox, out float oy, out float ax, out float ay, out bool mirror)
    {
        sp = null;
        ox = oy = ax = ay = 0f;
        mirror = false;
        var c = Find(name);
        if (c == null || !Load(c) || i < 0 || i >= c.Sprites.Length) return false;
        sp = c.Sprites[i];
        ox = c.Oxs != null ? c.Oxs[i] : c.Ox;
        oy = c.Oy;
        ax = c.Ax != null ? c.Ax[i] : float.NaN;
        ay = c.Ay != null ? c.Ay[i] : 0f;
        mirror = c.Mirror;
        return sp;
    }

    private static bool Load(Clip c)
    {
        if (c.Sprites != null && c.Sprites.Length > 0 && c.Sprites[0]) return true;
        if (c.Prefix == null)
        {
            // 絵の原点を本編の立ち絵と同じ所 (足元の VanillaFeet 上・左右は足元の点) に置いて切り分ける
            var sheet = Roles.ButtonIcons.Load("crewflip_" + c.Name, Ppu, FxMath.V2(0.5f, 0.5f));
            if (!sheet) return false;
            var tex = sheet.texture;
            var pivot = FxMath.V2(c.FeetX / c.W, (c.H - c.FeetY + VanillaFeet) / c.H);
            var list = new Sprite[c.Cols * c.Rows];
            for (int i = 0; i < list.Length; i++)
            {
                list[i] = Sprite.Create(tex, new Rect(i % c.Cols * c.W, (c.Rows - 1 - i / c.Cols) * c.H, c.W, c.H), pivot, Ppu, 0, SpriteMeshType.FullRect);
                list[i].hideFlags = HideFlags.HideAndDontSave;
            }
            if (c.Under)
            {
                var back = Roles.ButtonIcons.Load("crewflip_" + c.Name + "_under", Ppu, FxMath.V2(0.5f, 0.5f));
                if (!back) return false;
                var ul = new Sprite[list.Length];
                for (int i = 0; i < ul.Length; i++)
                {
                    ul[i] = Sprite.Create(back.texture, new Rect(i % c.Cols * c.W, (c.Rows - 1 - i / c.Cols) * c.H, c.W, c.H), pivot, Ppu, 0, SpriteMeshType.FullRect);
                    ul[i].hideFlags = HideFlags.HideAndDontSave;
                }
                c.UnderSprites = ul;
            }
            c.Sprites = list;
            return true;
        }
        // 本編の絵は読み込まれている物の中から名前で探す (試合ごとに 1 回まで。見つからなければ次の試合で探し直す)
        int gen = Terrain.GameClock.ShipGen;
        if (_searchGen != gen)
        {
            _searchGen = gen;
            for (int i = 0; i < Clips.Length; i++) Clips[i].Searched = false;
        }
        if (c.Searched) return false;
        c.Searched = true;
        var found = new Sprite[c.Nums.Length];
        int n = 0, len = c.Prefix.Length + 4;
        foreach (var o in Resources.FindObjectsOfTypeAll(Il2CppInterop.Runtime.Il2CppType.Of<Sprite>()))
        {
            var sp = o.TryCast<Sprite>();
            if (!sp) continue;
            string nm = sp.name;
            if (nm == null || nm.Length != len || !nm.StartsWith(c.Prefix, StringComparison.Ordinal)) continue;
            if (!int.TryParse(nm.AsSpan(c.Prefix.Length), out int k)) continue;
            int at = Array.IndexOf(c.Nums, (ushort)k);
            if (at < 0 || found[at]) continue;
            found[at] = sp;
            n++;
        }
        if (n < found.Length)
        {
            Plugin.Logger.LogWarning($"CrewFlip: {c.Name} art not found ({n}/{found.Length})");
            return false;
        }
        if (c.Cut)
            for (int i = 0; i < found.Length; i++) found[i] = CutLoose(found[i]);
        c.Sprites = found;
        return true;
    }

    // 絵の中でいちばん大きい塊 (体) だけを残した写しを作る (離れた塊が無ければ元の絵のまま)。
    // 本編の絵は読めない作りなので GPU で写して読み戻す。読むのは試合ごとに 1 回だけ
    private static Sprite CutLoose(Sprite sp)
    {
        var tex = sp.texture;
        var tr = sp.textureRect;
        int w = Math.Max(1, (int)tr.width), h = Math.Max(1, (int)tr.height);
        var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
        var prev = RenderTexture.active;
        Texture2D copy;
        try
        {
            if (!TexCopy.Blit(tex, rt)) return sp;
            RenderTexture.active = rt;
            copy = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = tex.filterMode };
            copy.ReadPixels(new Rect(tr.x, tr.y, w, h), 0, 0);
        }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
        }
        var px = copy.GetPixels32();
        int n = w * h;
        var lab = new int[n];
        var sizes = new List<int> { 0 };
        var stack = new Stack<int>();
        for (int i = 0; i < n; i++)
        {
            if (lab[i] != 0 || px[i].a == 0) continue;
            int id = sizes.Count, size = 0;
            lab[i] = id;
            stack.Push(i);
            while (stack.Count > 0)
            {
                int k = stack.Pop();
                size++;
                int x = k % w, y = k / w;
                if (x > 0 && lab[k - 1] == 0 && px[k - 1].a != 0) { lab[k - 1] = id; stack.Push(k - 1); }
                if (x < w - 1 && lab[k + 1] == 0 && px[k + 1].a != 0) { lab[k + 1] = id; stack.Push(k + 1); }
                if (y > 0 && lab[k - w] == 0 && px[k - w].a != 0) { lab[k - w] = id; stack.Push(k - w); }
                if (y < h - 1 && lab[k + w] == 0 && px[k + w].a != 0) { lab[k + w] = id; stack.Push(k + w); }
            }
            sizes.Add(size);
        }
        if (sizes.Count <= 2)
        {
            UnityEngine.Object.Destroy(copy);
            return sp;
        }
        int keep = 1;
        for (int i = 2; i < sizes.Count; i++) if (sizes[i] > sizes[keep]) keep = i;
        for (int i = 0; i < n; i++) if (lab[i] != keep) px[i] = default;
        copy.SetPixels32(px);
        copy.Apply(false, true);
        // 原点は元の絵と同じ px (切り出しの枠は元の絵の枠と同じ)
        var pivot = FxMath.V2(sp.pivot.x / w, sp.pivot.y / h);
        var made = Sprite.Create(copy, new Rect(0, 0, w, h), pivot, sp.pixelsPerUnit, 0, SpriteMeshType.FullRect);
        made.hideFlags = HideFlags.HideAndDontSave;
        made.name = sp.name;
        return made;
    }

    internal static string Names()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < Clips.Length; i++) sb.Append(i > 0 ? "," : "").Append(Clips[i].Name);
        return sb.ToString();
    }

    internal static string Describe() => $"live={Live.Count} played={Played} refused={Refused} noart={NoArt} clips={Names()}";
}

[HarmonyLib.HarmonyPatch(typeof(ModManager), nameof(ModManager.LateUpdate))]
internal static class CrewFlipLatePatch
{
    public static void Postfix()
    {
        PullFree.LateTick();
        Flight.PilotChair.LateTick();
        CrewFlip.LateTick();
        Overgrowth.LateTick();
        Roles.CoffinArt.LateTick();
        Roles.SiteRoots.LateTick();
        DrownFx.LateTick();
        Terrain.WaterWade.LateTick();
        Terrain.BodyCover.LateTick();
    }
}
