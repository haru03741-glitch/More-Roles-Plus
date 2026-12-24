using System;
using System.Collections.Generic;
using UnityEngine;

namespace MoreRolesPlus.Menu;

// 体の手前と奥に 1 枚ずつ絵を重ねる着せ替え (胴の「弔いのドレス」と頭の「弔いのヴェール」)。
// 胴と頭は別々の描画物の組 (頭は胴より手前・奥の絵も胴の奥の絵より体の側)。両方を着た時は、頭を
// 「胴に隠れる所を抜いた絵」に替える (胴の上に重ねても、一緒に描いた時と同じ前後になる)。
// 体の絵は本編のまま (色も姿勢も本編が描く)。本編の帽子 (手前と奥の 2 枚) と同じ形で、体の今のコマと同じ姿勢・同じ原点の絵を
// 体の描画物の子に 2 枚置く。絵は 1 枚のアトラス (左半分 = 絵・右半分 = 同じ並びの印) をコマごとに切って使い、
// 体を塗るシェーダ (MRP/PlayerGradient の _Rai = 5) で描く: 絵はそのままの色・印の所だけその人の色。
// CPU が毎フレームするのは、体のコマが替わっていないかの確認・前後 (z)・向き・濃さだけで、値は変わった時だけ書く。
// 止まっている時は風で揺れるループのコマ (表の <コマ>~NN) を時刻で回す (コマが替わった時だけ絵を差し替える)
internal static partial class MrpBodySkin
{
    // 重ねる絵の物 → 絵。頭は胴に何を着ているかで替える
    private static LayerArt LayerArtOf(MrpCosmetics.Item item, MrpCosmetics.Item body) => item?.Id switch
    {
        MrpCosmetics.MournDressId => MournDress,
        MrpCosmetics.SamuraiId => SamuraiSash,
        MrpCosmetics.MournVeilId => body?.Id == MrpCosmetics.MournDressId ? MournVeilOn : MournVeil,
        _ => null,
    };

    internal sealed class LayerArt
    {
        public readonly string Atlas;
        private readonly int _h;
        private readonly float _ppu;
        private readonly (string Name, int Layer, int X, int Y, int W, int H, float Px, float Py)[] _cells;
        private readonly Dictionary<IntPtr, ((Sprite Front, Sprite Back) Art, (Sprite Front, Sprite Back)[] Loop)> _of = new();     // 本編の体の絵 → 手前と奥の絵
        private Dictionary<string, (Sprite Front, Sprite Back)> _byName;
        // 風で揺れるループ (表の名前 <コマ>~01, ~02 …)。本編の体が 1 枚の絵のまま止まっている時 (idle) に、時刻でコマを回す
        private Dictionary<string, (Sprite Front, Sprite Back)[]> _loops;
        private readonly List<Sprite> _made = new();     // 切り出した絵の全部 (捨てる時はこれを捨てる。表から外れた絵も漏らさない)
        public const float LoopFps = 6f;
        private Texture2D _tex;
        private bool _failed;

        public LayerArt(string atlas, int h, float ppu, (string, int, int, int, int, int, float, float)[] cells)
        {
            Atlas = atlas;
            _h = h;
            _ppu = ppu;
            _cells = cells;
        }

        // 本編の体のコマに合う手前と奥の絵 (無いコマはどちらも null)。loop = 風で揺れるループ (無ければ null・[0] は front/back と同じ)
        public void For(Sprite body, out Sprite front, out Sprite back, out (Sprite Front, Sprite Back)[] loop)
        {
            front = back = null;
            loop = null;
            if (!body) return;
            var ptr = body.Pointer;
            if (_of.TryGetValue(ptr, out var hit))
            {
                // シーンの切り替えで絵が捨てられていたら作り直す
                if (Alive(hit.Art.Front) && Alive(hit.Art.Back) && LoopAlive(hit.Loop)) { front = hit.Art.Front; back = hit.Art.Back; loop = hit.Loop; return; }
                Forget();
            }
            var name = body.name ?? "";
            var got = Lookup(name);
            if (!Alive(got.Front) || !Alive(got.Back))
            {
                Forget();
                got = Lookup(name);
                // 作り直しても絵が生きていないなら諦める (毎フレーム大きな絵を読み直さない)
                if (!Alive(got.Front) || !Alive(got.Back)) { _failed = true; _byName = null; _loops = null; got = default; }
            }
            if (_loops != null && got.Front is not null) _loops.TryGetValue(name, out loop);
            if (_of.Count > 512) _of.Clear();
            _of[ptr] = (got, loop);
            front = got.Front;
            back = got.Back;
        }

        // 立ち姿の絵 (専用の絵が無い姿勢の間、頭に付けて動かす)
        public void Standing(out Sprite front, out Sprite back)
        {
            var got = Lookup("idle");
            if (!Alive(got.Front) || !Alive(got.Back)) got = default; // 捨てられていたら、次に立った時の作り直しに任せる
            front = got.Front;
            back = got.Back;
        }

        // 絵が無い (null) のは正しい。捨てられた絵 (中身の無い参照) だけを外れとみなす
        private static bool Alive(Sprite s) => ReferenceEquals(s, null) || s;

        private static bool LoopAlive((Sprite Front, Sprite Back)[] loop)
        {
            if (loop == null) return true;
            foreach (var c in loop) if (!Alive(c.Front) || !Alive(c.Back)) return false;
            return true;
        }

        private (Sprite Front, Sprite Back) Lookup(string n)
        {
            var map = Sprites();
            if (map == null) return default;
            if (!map.TryGetValue(n, out var got) && SuitAlias.TryGetValue(n, out var alias)) map.TryGetValue(alias, out got);
            return got;
        }

        // 部屋に入り直した: 絵のアドレスは使い回されるので、コマの対応を作り直す
        public void Reset() => _of.Clear();

        private void Forget()
        {
            Plugin.Logger.LogInfo($"cosmetic layer art {Atlas} lost, rebuilding (tex alive={(bool)_tex})");
            foreach (var sp in _made) if (sp) UnityEngine.Object.Destroy(sp);
            _made.Clear();
            if (_tex) UnityEngine.Object.Destroy(_tex);
            _tex = null;
            _byName = null;
            _loops = null;
            _of.Clear();
        }

        private Dictionary<string, (Sprite Front, Sprite Back)> Sprites()
        {
            if (_byName != null || _failed) return _byName;
            var sheet = Roles.ButtonIcons.Decode("Cosmetics", Atlas, 100f, new Vector2(0.5f, 0.5f));
            if (!sheet) { _failed = true; return null; }
            var tex = sheet.texture;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            // 本編のアセットには同じコマが大文字小文字だけ違う名前でもある (Climbup / climbUp)
            _byName = new Dictionary<string, (Sprite Front, Sprite Back)>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in _cells)
            {
                // 表の y は画像の上から。原点は本編のコマの原点と同じ所 (切り出しの中の割合)
                var sp = Sprite.Create(tex, new Rect(c.X, _h - c.Y - c.H, c.W, c.H), new Vector2(c.Px, c.Py), _ppu, 0, SpriteMeshType.FullRect);
                sp.name = (c.Layer == 0 ? "MrpLayerF_" : "MrpLayerB_") + c.Name;
                // 静的な表からしか指さない絵は、シーンの切り替えの後片付けで捨てられる (使っていない物とみなされる)
                sp.hideFlags = HideFlags.HideAndDontSave;
                _made.Add(sp);
                _byName.TryGetValue(c.Name, out var pair);
                if (c.Layer == 0) pair.Front = sp; else pair.Back = sp;
                _byName[c.Name] = pair;
            }
            // 風のループ: <コマ>~NN を <コマ> の後ろに番号順に並べる (番号の抜けたループは使わない)
            _loops = null;
            var phases = new List<string>();
            foreach (var key in _byName.Keys) if (key.IndexOf('~') > 0) phases.Add(key);
            foreach (var key in phases)
            {
                var pair = _byName[key];
                _byName.Remove(key);
                int cut = key.IndexOf('~');
                var bare = key.Substring(0, cut);
                if (!int.TryParse(key.Substring(cut + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int ix) || ix < 1 || ix > 63 || !_byName.TryGetValue(bare, out var first)) continue;
                _loops ??= new Dictionary<string, (Sprite Front, Sprite Back)[]>(StringComparer.OrdinalIgnoreCase);
                if (!_loops.TryGetValue(bare, out var loop)) loop = new[] { first };
                if (loop.Length <= ix) Array.Resize(ref loop, ix + 1);
                loop[ix] = pair;
                _loops[bare] = loop;
            }
            if (_loops != null)
                foreach (var key in new List<string>(_loops.Keys))
                {
                    var loop = _loops[key];
                    for (int i = 1; i < loop.Length; i++)
                        if (loop[i].Front is null && loop[i].Back is null) { _loops.Remove(key); break; }
                }
            tex.hideFlags = HideFlags.HideAndDontSave;
            _tex = tex;
            // 読み込みに使った全体の絵は要らない (テクスチャは切り出した絵が使う)
            UnityEngine.Object.Destroy(sheet);
            return _byName;
        }
    }

    private sealed class LayerView
    {
        public GameObject FGo, BGo;
        public Transform FT, BT;
        public SpriteRenderer F, B;
        public Material M;
        public Sprite FS, BS;
        public LayerArt Art;
        public (Sprite Front, Sprite Back)[] Loop;
        public int LoopIx = -1;
        public float LoopSeed;
        public Transform BodyT;
        public IntPtr BodyPtr, BodyMat, Sprite;
        public int Color = -1, Order = int.MinValue, SortLayer;
        public bool Ready, Shown, Flip, Placed;
        public float OffX, OffY;         // 体の原点からのずらし (姿勢の連番の間、立ち姿の絵を頭の位置に合わせる分)
        public Color Tint = new(-1f, -1f, -1f, -1f), BodyColor;
        public float Outline = -1f, CheckAt, ZF = float.NaN, ZB = float.NaN;
        public bool NameRaised;
    }

    // 帽子 (HatParent) ごとの胴の組と頭の組
    private static readonly Dictionary<IntPtr, LayerView> BodyLayerViews = new(), HeadLayerViews = new();
    private static readonly int OutlineId = Shader.PropertyToID("_Outline");
    private static readonly int OutlineColorId = Shader.PropertyToID("_OutlineColor");
    private static readonly int BodyColorId = Shader.PropertyToID("_BodyColor");
    private static readonly int BackColorId = Shader.PropertyToID("_BackColor");
    private static readonly int VisorColorId = Shader.PropertyToID("_VisorColor");

    private static void LayersHide(LayerView lv)
    {
        if (!lv.Shown) return;
        lv.Shown = false;
        if (lv.F) lv.F.enabled = false;
        if (lv.B) lv.B.enabled = false;
    }

    private static void LayersOff(Dictionary<IntPtr, LayerView> views, HatParent hp, CosmeticsLayer layer)
    {
        if (views.Count == 0) return;
        if (!views.TryGetValue(hp.Pointer, out var lv)) return;
        LayersHide(lv);
        if (!lv.NameRaised) return;
        // 脱いだ: 名前の高さを本編の決め方 (帽子があれば 1.0・無ければ 0.8) へ戻す
        lv.NameRaised = false;
        if (!layer) return;
        var hat = layer.hat ? layer.hat.Hat : null;
        bool hasHat = hat != null && hat.ProdId != CosmeticsLayer.EMPTY_HAT_ID;
        layer.SetNamePosition(new Vector3(0f, hasHat ? 1f : 0.8f, -0.5f));
    }

    // 頭巾と冠は本編の頭より高いので、帽子をかぶっていない時の名前の高さ (0.8) だと名前に重なる。帽子をかぶった時の高さ (1.0) へ上げる
    private static void RaiseName(LayerView lv, CosmeticsLayer layer)
    {
        var nt = layer.nameText;
        if (!nt) return;
        var holder = nt.transform.parent;
        if (!holder || holder.localPosition.y >= 0.99f) return;
        layer.SetNamePosition(new Vector3(0f, 1f, -0.5f));
        lv.NameRaised = true;
    }

    private static void LayersForget(HatParent hp)
    {
        LayersForget(BodyLayerViews, hp);
        LayersForget(HeadLayerViews, hp);
    }

    private static void LayersForget(Dictionary<IntPtr, LayerView> views, HatParent hp)
    {
        if (!views.TryGetValue(hp.Pointer, out var lv)) return;
        views.Remove(hp.Pointer);
        if (lv.FGo) UnityEngine.Object.Destroy(lv.FGo);
        if (lv.BGo) UnityEngine.Object.Destroy(lv.BGo);
        if (lv.M) UnityEngine.Object.Destroy(lv.M);
    }

    // 胴と頭の組が同じフレームに読む体の値 (1 度だけ読んで両方へ渡す。On = 描いてよい)
    private struct BodyFrame
    {
        public bool On, Flip;
        public SpriteRenderer Body;
        public Sprite Sprite;
        public IntPtr SpritePtr, BodyPtr, MatPtr;
        public Material Mat;
        public int Color;
        public float Z;
        public Color Tint;

        public static BodyFrame Read(CosmeticsLayer layer, SpriteRenderer body, bool show)
        {
            var bf = new BodyFrame { Body = body };
            if (!show || !body || !body.enabled) return bf;
            bf.On = true;
            bf.Sprite = body.sprite;
            bf.SpritePtr = bf.Sprite is not null ? bf.Sprite.Pointer : IntPtr.Zero;
            bf.BodyPtr = body.Pointer;
            bf.Mat = body.sharedMaterial;
            bf.MatPtr = bf.Mat is not null ? bf.Mat.Pointer : IntPtr.Zero;
            bf.Color = layer.ColorId;
            bf.Flip = layer.FlipX;
            bf.Z = body.transform.position.z;
            bf.Tint = body.color;
            return bf;
        }
    }

    // head = 頭の組 (胴の組より手前に置き、名前を帽子の高さへ上げる)
    private static void Layers(Dictionary<IntPtr, LayerView> views, HatParent hp, CosmeticsLayer layer, LayerArt art, in BodyFrame bf, float bodyZ, bool head)
    {
        var body = bf.Body;
        if (!views.TryGetValue(hp.Pointer, out var lv))
        {
            // 風のループの位相を人ごとにずらす (並んで立っても同じ揺れ方にしない)。胴と頭は同じ位相 (一緒に描いた時と同じ揺れ)
            views[hp.Pointer] = lv = new LayerView { LoopSeed = (int)((hp.Pointer.ToInt64() >> 4) % 997) * 0.618f };
        }
        // 絵が替わった (胴を着た・脱いだので頭の絵を替えた) ら、今のコマから選び直す
        if (lv.Art != art) { lv.Art = art; lv.Sprite = IntPtr.Zero; }
        if (!bf.On) { LayersHide(lv); return; }

        // 0.1 秒ごとの確認: 絵と描画物が捨てられていないか (シーンの切り替え)・重ね順の段・名前の高さ
        float now = Time.unscaledTime;
        bool tick = now >= lv.CheckAt;
        if (tick)
        {
            lv.CheckAt = now + 0.1f;
            if (lv.FS is not null && !lv.FS || lv.BS is not null && !lv.BS) lv.Sprite = IntPtr.Zero;
            if (lv.Ready && (!lv.F || !lv.B || !lv.M)) lv.Ready = false;
        }

        // 体のコマが替わったら、そのコマの絵へ (絵の無いコマ = キルの絵・幽霊など では出さない)
        var sp = bf.Sprite;
        var ptr = bf.SpritePtr;
        bool swap = ptr != lv.Sprite;
        if (swap)
        {
            lv.Sprite = ptr;
            art.For(sp, out lv.FS, out lv.BS, out lv.Loop);
            lv.LoopIx = -1;
            // 頭の物は、専用の絵が無い姿勢の連番 (身を縮める・棺に入る・根に引かれるなど) の間も消さない。
            // 本編の帽子と同じに、立ち姿の絵を連番の頭の位置へ付けて動かす (胴の物は、本編の服と同じに隠す)
            float ox = 0f, oy = 0f;
            if (head && lv.FS is null && lv.BS is null && Fx.CrewFlip.HeadMove(bf.BodyPtr, out ox, out oy))
                (art == MournVeilOn ? MournVeil : art).Standing(out lv.FS, out lv.BS); // 胴の物は隠れているので、抜いていない絵にする
            if (ox != lv.OffX || oy != lv.OffY) { lv.OffX = ox; lv.OffY = oy; lv.Placed = false; }
        }
        // 風のループ: 位相のコマが替わった時だけ絵を差し替える (毎秒 LoopFps 回)
        bool phase = false;
        if (lv.Loop != null)
        {
            int ix = (int)((now * LayerArt.LoopFps + lv.LoopSeed) % lv.Loop.Length);
            if (ix != lv.LoopIx)
            {
                lv.LoopIx = ix;
                (lv.FS, lv.BS) = lv.Loop[ix];
                phase = true;
            }
        }
        if (lv.FS is null && lv.BS is null) { LayersHide(lv); return; }

        // 描画物は体の描画物の子 (体と同じ原点・同じ大きさ)。体の描画物が替わったら付け替える
        var bodyPtr = bf.BodyPtr;
        if (!lv.Ready || bodyPtr != lv.BodyPtr)
        {
            lv.BodyT = body.transform;
            if (!lv.F) lv.F = NewLayer("MrpBodyLayerF", body, out lv.FGo, out lv.FT);
            else lv.FT.SetParent(lv.BodyT, false);
            if (!lv.B) lv.B = NewLayer("MrpBodyLayerB", body, out lv.BGo, out lv.BT);
            else lv.BT.SetParent(lv.BodyT, false);
            lv.BodyPtr = bodyPtr;
            lv.BodyMat = IntPtr.Zero;
            lv.Order = int.MinValue;
            lv.ZF = lv.ZB = float.NaN;
            lv.Shown = false;
            lv.Placed = false;
            lv.Ready = true;
            swap = true;
            tick = true;
        }
        if (swap || phase)
        {
            lv.F.sprite = lv.FS;
            lv.B.sprite = lv.BS;
        }

        // 材質は体の材質の写し (その人の色・会議の札の切り抜きの番号を引き継ぐ)。体の材質か色が替わったら写し直す
        var bm = bf.Mat;
        var bmPtr = bf.MatPtr;
        int color = bf.Color;
        bool rebuild = bmPtr != lv.BodyMat || color != lv.Color;
        if (!rebuild && tick && bm is not null)
        {
            // 同じ材質のまま色だけ書き換えられること (2 色塗りの見本など) と、的の縁取りは 0.1 秒ごとに見る
            var bc = bm.GetColor(BodyColorId);
            var was = lv.BodyColor;
            if (bc.r != was.r || bc.g != was.g || bc.b != was.b) rebuild = true;
            else SyncOutline(lv, bm);
        }
        if (rebuild)
        {
            if (!LayerMaterial(lv, bm, color)) { LayersHide(lv); return; }
            lv.BodyMat = bmPtr;
            lv.Color = color;
        }

        bool flip = bf.Flip;
        if (!lv.Placed || flip != lv.Flip)
        {
            lv.Flip = flip;
            lv.Placed = true;
            lv.F.flipX = flip;
            lv.B.flipX = flip;
            float x = flip ? -lv.OffX : lv.OffX;
            var at = lv.FT.localPosition;
            lv.FT.localPosition = new Vector3(x, lv.OffY, at.z);
            at = lv.BT.localPosition;
            lv.BT.localPosition = new Vector3(x, lv.OffY, at.z);
        }
        // 手前の絵は体と本編のスキンのすぐ手前 (本編の帽子とバイザーより奥)・奥の絵は体のすぐ奥。
        // 頭の組は胴の組の手前 (手前の絵は 1.5 倍離す・奥の絵は半分の所)。
        // 奥は体そのものの奥行きから測る (bodyZ は体とスキンの手前の方。会議の札ではスキンが体より 0.001 手前にあり、
        // そこから測ると奥の絵が体の手前へ出て顔を隠す)。体からの差が変わった時だけ書く
        float bz = bf.Z;
        float df = bodyZ - Math.Max(0.0000005f, Math.Abs(bodyZ) * 0.0000005f) * (head ? 1.5f : 1f) - bz;
        float db = Math.Max(0.000002f, Math.Abs(bz) * 0.000002f) * (head ? 0.5f : 1f);
        if (df != lv.ZF || db != lv.ZB)
        {
            lv.ZF = df;
            lv.ZB = db;
            var p = lv.FT.position;
            lv.FT.position = new Vector3(p.x, p.y, bz + df);
            p = lv.BT.position;
            lv.BT.position = new Vector3(p.x, p.y, bz + db);
        }

        var tint = bf.Tint;
        var lt = lv.Tint;
        if (tint.r != lt.r || tint.g != lt.g || tint.b != lt.b || tint.a != lt.a) { lv.Tint = tint; lv.F.color = tint; lv.B.color = tint; }
        if (tick)
        {
            if (head) RaiseName(lv, layer);
            int order = body.sortingOrder, sl = body.sortingLayerID;
            if (order != lv.Order || sl != lv.SortLayer)
            {
                lv.Order = order;
                lv.SortLayer = sl;
                lv.F.sortingLayerID = sl; lv.F.sortingOrder = order;
                lv.B.sortingLayerID = sl; lv.B.sortingOrder = order;
            }
        }
        if (!lv.Shown) { lv.Shown = true; lv.F.enabled = true; lv.B.enabled = true; }
    }

    private static SpriteRenderer NewLayer(string name, SpriteRenderer body, out GameObject go, out Transform t)
    {
        go = new GameObject(name) { layer = body.gameObject.layer };
        t = go.transform;
        t.SetParent(body.transform, false);
        var r = go.AddComponent<SpriteRenderer>();
        r.enabled = false;
        r.maskInteraction = body.maskInteraction;
        return r;
    }

    // 体の材質を写して、絵をそのままの色で出す読み方 (_Rai = 5) にする。体が本編の人形のシェーダでも 2 色塗りのシェーダでもない時
    // (着せ替えの店の見本など) は、本編の色の表から色を入れる。写し直す時は同じ材質へ写す
    // (倒れる演出などが体の子の描画物を材質ごと写していることがあり、捨てるとその写しの絵が壊れる)
    private static bool LayerMaterial(LayerView lv, Material bm, int color)
    {
        var grad = Fx.MrpBundle.PlayerGradientShader;
        if (!grad || !bm) return false;
        var m = lv.M;
        if (m)
        {
            m.shader = bm.shader;
            m.CopyPropertiesFromMaterial(bm);
        }
        else
        {
            m = new Material(bm) { name = "MrpBodyLayer" };
            lv.M = m;
        }
        lv.F.sharedMaterial = m;
        lv.B.sharedMaterial = m;
        if (m.shader != grad)
        {
            try { CustomColors.ApplyGradient(lv.F, color, solid: true); }
            catch (Exception e) { Plugin.Logger.LogWarning($"cosmetic layer material: {e.Message}"); }
        }
        if (m.shader != grad)
        {
            m.shader = grad;
            var pc = Palette.PlayerColors;
            var sc = Palette.ShadowColors;
            if (color >= 0 && color < pc.Length && color < sc.Length)
            {
                m.SetColor(BodyColorId, pc[color]);
                m.SetColor(BackColorId, sc[color]);
                m.SetColor("_BodyColor2", pc[color]);
                m.SetColor("_BackColor2", sc[color]);
            }
            m.SetColor(VisorColorId, Palette.VisorColor);
        }
        m.SetFloat(RaiId, 5f);
        m.SetFloat(RaiSeedId, SeedOf(color));
        lv.BodyColor = bm.HasProperty(BodyColorId) ? bm.GetColor(BodyColorId) : default;
        lv.Outline = -1f;
        SyncOutline(lv, bm);
        return true;
    }

    // キルなどの的の縁取りは体の材質に書かれる。体が服に隠れても見えるように、同じ値を服の材質にも書く
    private static void SyncOutline(LayerView lv, Material bm)
    {
        if (!bm.HasProperty(OutlineId)) return;
        float o = bm.GetFloat(OutlineId);
        if (o == lv.Outline) return;
        lv.Outline = o;
        lv.M.SetFloat(OutlineId, o);
        if (o > 0f && bm.HasProperty(OutlineColorId)) lv.M.SetColor(OutlineColorId, bm.GetColor(OutlineColorId));
    }

    // 今見えている重ねる絵 (体を写して描く演出が、本編の帽子や服と一緒に写す)。Head = 頭の物 (帽子と同じ扱い)・Back = 体の奥の絵
    internal static List<(SpriteRenderer R, bool Head, bool Back)> Worn(CosmeticsLayer cos)
    {
        var list = new List<(SpriteRenderer, bool, bool)>();
        if (!cos || !cos.hat) return list;
        var key = cos.hat.Pointer;
        if (BodyLayerViews.TryGetValue(key, out var b)) Add(b, false);
        if (HeadLayerViews.TryGetValue(key, out var h)) Add(h, true);
        return list;

        void Add(LayerView lv, bool head)
        {
            if (!lv.Shown) return;
            if (lv.B && lv.B.sprite) list.Add((lv.B, head, true));
            if (lv.F && lv.F.sprite) list.Add((lv.F, head, false));
        }
    }

    internal static string DescribeLayers()
    {
        int n = 0;
        var sb = new System.Text.StringBuilder();
        foreach (var lv in HeadAndBodyViews())
        {
            if (!lv.Shown || !lv.F || !lv.B) continue;
            n++;
            if (n > 4) continue;
            var body = lv.FT.parent ? lv.FT.parent.GetComponent<SpriteRenderer>() : null;
            sb.Append($" [{(lv.FS ? lv.FS.name : "-")} order={lv.Order}/{lv.B.sortingOrder} card={(body ? CardLayer(body) : -9f)} z={(body ? body.transform.position.z : 0f):F6}/{lv.FT.position.z:F6}/{lv.BT.position.z:F6} sh={(lv.M && lv.M.shader ? lv.M.shader.name : "-")}]");
        }
        return $"bodylayers={n}{sb}";
    }

    private static IEnumerable<LayerView> HeadAndBodyViews()
    {
        foreach (var lv in BodyLayerViews.Values) yield return lv;
        foreach (var lv in HeadLayerViews.Values) yield return lv;
    }
}
