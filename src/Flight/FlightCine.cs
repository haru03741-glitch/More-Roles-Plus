using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 台本どおりの映像の進行役。カメラと船の姿勢は軌道の表を C++ が当てる。ここは表の後ろに付いた台本の出来事
// (敵機を船の枠へ出す・消す・爆発させる・弾を出す) を、表の時刻に合わせて実行する。
// 軌道の種類 2 = 置き物 (相手 = 形の番号・行 = 姿勢 7 + 大きさ 3 + 見えるか)。C++ は読み飛ばし、ここが毎フレーム当てる。
// 曲がって伸びる物の芯 = 'MRPC'・本数 → 本ごとに (始まりのコマ・コマ数・点の数・太さ) とコマごとの点。点の間に根の節を並べる。
// 点が 22 を超える本は点ごとに太さも持ち (位置 3 + 太さ)、節でなく 1 本のつながった網で描く (船に巻き付く根。曲がりがきつく、節では切れ目が出る)。
// 台本の出来事 = 'MRPX'・個数 → 個数 × (時刻・種類・船の枠・数値 7 つ)。
//   種類 1 = 出す (位置 3・向き 4) / 2 = 消す / 3 = 爆発させて消す / 4 = 弾 (出た所 3・速度 3・寿命)。枠 -1 = 見ている人の船
//   種類 5 = 霧の値 (濃さ・掛かり始める距離・掛かり切るまでの距離・街の霞む距離・1 なら前の値から補わずに切り替える・
//            地面に溜まる霧の濃さ・その厚み)。値の間は時刻で補う
//   種類 6 = 街の停電の前線を化物の巣から広げる (始まりの半径・速さ・端に届いてから暗いままの秒・戻る秒)
//   種類 7 = 広がっている停電を終える (灯が戻り切るまでの秒)
//   種類 8 = 音 (番号・大きさ)。途中から流す時は鳴らさない (噴射の大きさと出力だけは、その時刻までの最後の値を引き継ぐ)
//   種類 9 = 画面の演出 (種類・強さ・立ち上がりの秒・保つ秒・消える秒)。種類 0 = 真ん中から外へ流れるぼけ / 1 = レンズの色ずれ /
//            2 = 白飛び / 3 = 上下の黒い帯 / 4 = 周りの暗がり / 5 = 色を抜く。同じ種類が重なる間は強い方
//   種類 10 = 根が路面を割る (場所 3・進む向き 3・強さ)。途中から流す時は出さない
//   種類 11 = 地面の揺れの値 (巣のまわりの震え・波の前線の半径・波の強さ・カメラの揺れ・1 なら切り替える)。値の間は時刻で補う
//   種類 12 = 地面を叩いた一撃 (カメラの突き上げの強さ)。途中から流す時は出さない
//   種類 13 = 幕が焼け落ちていく値 (焼け始めの高さ・焼け落ちた半径・ほつれる縁の幅・1 なら切り替える)。値の間は時刻で補う
//   種類 15 = 雨の値 (降り方 0..1・雨音の大きさ 0..1・1 なら切り替える)。値の間は時刻で補う。値の無い表は雨を決めない
//   種類 16 = 幕が液から固まる (固まり始めるまでの秒・布になり切るまでの秒・垂れ始める高さ・布の明るさ (0 = そのまま))。この時刻から垂れ始め、それまで幕は見えない
//   種類 17 = 真ん中の遺影の頭が振れる (大きさ)
//   種類 18 = 化物の体 (後ろへ退いた距離・高さのずれ・向きのずれ (度)・反り・光の強さ 0..1 で負なら描かない・1 なら切り替える・口の開き 0..1 (花が全開になる))。値の間は時刻で補う
//   種類 19 = 空間が溶けて無くなる (巣から溶け始めが届いた半径・溶け切るまでの幅 (負 = 外から巣へ向かって溶け、半径より内側の島が残る)・空の抜け 0..1・幕の流れ落ち (1 で巣の高さまで・それより大きいとさらに下まで)・1 なら切り替える)。値の間は時刻で補う
//   種類 20 = 化物の花のしなり (全体の反り (ラジアン・正 = 背の側へ)・左右の差・上下の差・波の大きさ)。値の間は時刻で補う
//   種類 21 = 電波塔が折れて倒れる (曲がった角 (ラジアン)・折れ目より上の溶け 0..1・下の溶け 0..1・倒れる向き (度・+x から +z へ)・折れ目の高さ)。値の間は時刻で補う。
//            戦いの間に塔がもう倒れていれば、倒れた姿のまま溶けの値だけを使い、枠の欄が 21 の出来事 (塔に当たる音や破片) は起こさない
//   種類 14 = 化物が吠える (技の番号: 戦いで技が出た時と同じ衝撃波・突風・雲の放電を出す)。途中から流す時は出さない
//   種類 23 = 太い根が船体を締める (場所 3・船体から外への向き 3・強さ): 火花と剥がれた欠片。途中から流す時は出さない
//   種類 24 = 光の柱が街の棟を折る (当たる所 3・撃った所 3)。当たる所に一番近い棟が、撃った向きへ崩れる。途中から流す時は出さない
//   種類 22 = 見ている人の船が内側から弾ける (爆発の大きさ)。船の形は消え、燃える破片と火の玉が残る
internal static class FlightCine
{
    private struct Act { public float T; public int Kind, Slot, Model; public float A, B, C, D, E, F, G; }
    private const int Stride = 40;
    private static Act[] _acts = Array.Empty<Act>();
    private static int _next;
    // 自分が出した枠 (片付ける時にだけ触る)
    private static uint _mine;
    private static int _shotFrame;
    // 置き物の軌道 (表の中の行の始まり)。前に当てた値を覚えて、変わらない間は Unity の物に触らない
    private struct Prop { public int Model, At; public float Px, Py, Pz, Sx; public bool Vis, Sent; }
    private static Prop[] _props = Array.Empty<Prop>();
    private static byte[] _data;
    // 根の芯 (出ているコマだけを持つ)。節の置き物は TrackProps 番から、1 本に CurveSegs 個まで
    // Body = 化物の体に付ける幹 (表の 'MRPB'): A = 付け根・D = 付け根から出る向き (描く姿の手元の軸 = 右・上・前・場面の単位・船を掴む太い幹は使わない)
    private struct Curve { public int Start, Frames, Points, At, Props; public float Radius, Ax, Ay, Az, Dx, Dy, Dz; public bool Shown, Body; public RootTube Tube; }
    private static Curve[] _curves = Array.Empty<Curve>();
    private static readonly float[] _pts = new float[RootTube.MaxPoints * 4];
    // このフレームに描いた化物の位置と向き (Arena が体を置いた時に入れ、幹を置いたら使い終える)
    private static bool _drawn;
    private static float _dpx, _dpy, _dpz, _dqx, _dqy, _dqz, _dqw;
    private const int TrackProps = 12, CurveSegs = 21, MaxCurves = 16, MaxSegCurves = 8; // 節で描く根は 8 本まで (置き物の枠の数)
    private static int Comps(int points) => points > CurveSegs + 1 ? 4 : 3;
    private static int _frames;
    private static float _rate;
    // 見ている人の船の軌道 (表の中の行の始まりと 1 コマの長さ)。噴射の音をカメラとの位置で変えるのに読む
    private static int _shipAt = -1, _shipStride;
    private const int CamAt = 36, CamStride = 9 * 4;
    private static int _jetFrame = -1;
    private static float _jetF = -1f;
    // 霧の値 (時刻の順)。_fogAt = 今の時刻より前の最後の値の番号
    private struct FogKey { public float T, K, Start, Range, Dist, Low, LowH; public bool Cut; }
    private static FogKey[] _fog = Array.Empty<FogKey>();
    // 地面の揺れの値 (時刻の順)
    private struct QuakeKey { public float T, Tremor, RingR, RingA, Cam; public bool Cut; }
    private static QuakeKey[] _quake = Array.Empty<QuakeKey>();
    private static int _quakeAt;
    // 幕が焼け落ちていく値 (時刻の順)
    private struct BurnKey { public float T, Y, R, Band; public bool Cut; }
    private static BurnKey[] _burn = Array.Empty<BurnKey>();
    private static int _burnAt;
    // 雨の値 (時刻の順)
    private struct RainKey { public float T, K, Snd; public bool Cut; }
    private static RainKey[] _rain = Array.Empty<RainKey>();
    private static int _rainAt;
    // 化物の体と、溶けていく空間の値 (時刻の順)。5 つか 6 つの値と、切り替えの印
    private struct Key5 { public float T, A, B, C, D, E, F; public bool Cut; }
    private static Key5[] _body = Array.Empty<Key5>(), _melt = Array.Empty<Key5>(), _bloom = Array.Empty<Key5>(), _tower = Array.Empty<Key5>();
    private static int _bodyAt, _meltAt, _bloomAt, _towerAt;
    private const int TowerOnly = 21;
    private static readonly int _bloomId = Shader.PropertyToID("_MrpBloom");
    private static Vector4 _bloomV;
    // 化物の体を動かしている間の値 (Arena が描く位置へ足す)
    internal static bool BodyOn { get; private set; }
    internal static bool BodyGone => BodyLight < 0f;
    internal static float BodyBack, BodyUp, BodyYaw, BodyRear, BodyJaw, BodyLight = 1f;
    // 幕が液から固まる (垂れ始める時刻・固まり始めるまでの秒・布になり切るまでの秒・垂れ始める高さ)。高さ 0 = 初めから布
    private static float _pourT, _pourSet, _pourEnd, _pourTop, _pourDim = 1f;
    // 画面の演出 (時刻の順)。時刻だけで値が決まるので、途中から流しても止めても同じ絵になる
    private struct FxKey { public float T, Peak, Up, Hold, Down; public int Ch; }
    private static FxKey[] _fx = Array.Empty<FxKey>();
    private static readonly float[] _fxNow = new float[FlightPost.FxChannels];
    private static int _fogAt;
    internal static bool On { get; private set; }
    // 映像を流している (2 本を続けて流す間の、1 本目が終わって 2 本目が始まるまでの暗いコマも含む)
    internal static bool Rolling => On || FlightCineChain.On;
    internal static int Count => _acts.Length;
    // 表の長さ (秒)
    internal static float Length => _rate > 0f ? (_frames - 1) / _rate : 0f;

    internal static bool Load(byte[] data)
    {
        Ctl(0, 0f);
        _acts = Array.Empty<Act>();
        _props = Array.Empty<Prop>();
        FreeTubes();
        _curves = Array.Empty<Curve>();
        _fog = Array.Empty<FogKey>();
        _fx = Array.Empty<FxKey>();
        _quake = Array.Empty<QuakeKey>();
        _burn = Array.Empty<BurnKey>();
        _rain = Array.Empty<RainKey>();
        _body = _melt = _bloom = _tower = Array.Empty<Key5>();
        _pourTop = 0f;
        _data = null;
        if (!Arena.CineLoad(data)) return false;
        _data = data;
        _acts = Parse(data);
        return true;
    }

    // 表の頭と軌道を飛ばして、後ろの台本の出来事を読む (表の中身は C++ が読み込みの時に確かめてある)
    private static Act[] Parse(byte[] d)
    {
        int frames = BitConverter.ToInt32(d, 12), tracks = BitConverter.ToInt32(d, 16), events = BitConverter.ToInt32(d, 20);
        long at = 24;
        _frames = frames;
        _rate = BitConverter.ToSingle(d, 8);
        var props = new System.Collections.Generic.List<Prop>();
        _shipAt = -1;
        for (int i = 0; i < tracks; i++)
        {
            int kind = BitConverter.ToInt32(d, (int)at), extra = BitConverter.ToInt32(d, (int)at + 8);
            if (kind == 1 && BitConverter.ToInt32(d, (int)at + 4) == -1 && _shipAt < 0) { _shipAt = (int)at + 12; _shipStride = (7 + extra) * 4; }
            if (kind == 2 && extra == 4 && props.Count < TrackProps) props.Add(new Prop { Model = BitConverter.ToInt32(d, (int)at + 4), At = (int)at + 12 });
            at += 12 + (long)frames * (7 + extra) * 4;
        }
        // カメラの軌道は表の頭にあり、足す数値は 2 つ (画角・カットの頭)。違う形の表では噴射の値を出さない
        if (tracks < 1 || BitConverter.ToInt32(d, 24) != 0 || BitConverter.ToInt32(d, 32) != 2) _shipAt = -1;
        _props = props.ToArray();
        at += (long)events * 8;
        if (at + 8 > d.Length || BitConverter.ToUInt32(d, (int)at) != 0x5850524Du) return Array.Empty<Act>();
        int n = BitConverter.ToInt32(d, (int)at + 4);
        at += 8;
        if (n < 0 || n > 4096 || at + (long)n * Stride > d.Length) return Array.Empty<Act>();
        var acts = new Act[n];
        var fog = new System.Collections.Generic.List<FogKey>();
        var fx = new System.Collections.Generic.List<FxKey>();
        var quake = new System.Collections.Generic.List<QuakeKey>();
        var burn = new System.Collections.Generic.List<BurnKey>();
        var rain = new System.Collections.Generic.List<RainKey>();
        var body = new System.Collections.Generic.List<Key5>();
        var melt = new System.Collections.Generic.List<Key5>();
        var bloom = new System.Collections.Generic.List<Key5>();
        var tower = new System.Collections.Generic.List<Key5>();
        float last = float.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            int o = (int)at + i * Stride;
            float F(int k) => BitConverter.ToSingle(d, o + 12 + k * 4);
            acts[i] = new Act { T = BitConverter.ToSingle(d, o), Kind = BitConverter.ToInt32(d, o + 4), Slot = BitConverter.ToInt32(d, o + 8), Model = ModelBank.Drone, A = F(0), B = F(1), C = F(2), D = F(3), E = F(4), F = F(5), G = F(6) };
            // 敵機を出す出来事の枠の欄が 16 以上なら、上の桁が型の番号 (型 × 16 + 枠)
            if (acts[i].Kind == 1 && acts[i].Slot >= 16) { acts[i].Model = acts[i].Slot >> 4; acts[i].Slot &= 15; }
            // 時刻の順に並んでいない台本は使わない (途中から再生する時に、どこまで済んだかを番号 1 つで持つため)
            if (!(acts[i].T >= last)) return Array.Empty<Act>();
            last = acts[i].T;
            if (acts[i].Kind == 9 && acts[i].A >= 0f && acts[i].A < FlightPost.FxChannels) fx.Add(new FxKey { T = acts[i].T, Ch = (int)acts[i].A, Peak = Math.Clamp(acts[i].B, 0f, 2f), Up = Math.Max(acts[i].C, 0f), Hold = Math.Max(acts[i].D, 0f), Down = Math.Max(acts[i].E, 0f) });
            if (acts[i].Kind == 5) fog.Add(new FogKey { T = acts[i].T, K = acts[i].A, Start = acts[i].B, Range = acts[i].C, Dist = acts[i].D, Cut = acts[i].E > 0.5f, Low = Math.Clamp(acts[i].F, 0f, 2f), LowH = Math.Max(acts[i].G, 1f) });
            if (acts[i].Kind == 11) quake.Add(new QuakeKey { T = acts[i].T, Tremor = Math.Clamp(acts[i].A, 0f, 12f), RingR = Math.Max(acts[i].B, 0f), RingA = Math.Clamp(acts[i].C, 0f, 30f), Cam = Math.Clamp(acts[i].D, 0f, 3f), Cut = acts[i].E > 0.5f });
            if (acts[i].Kind == 13) burn.Add(new BurnKey { T = acts[i].T, Y = acts[i].A, R = Math.Max(acts[i].B, 0f), Band = Math.Max(acts[i].C, 0f), Cut = acts[i].D > 0.5f });
            if (acts[i].Kind == 16) { _pourT = acts[i].T; _pourSet = Math.Max(acts[i].A, 0f); _pourEnd = Math.Max(acts[i].B, 0f); _pourTop = Math.Max(acts[i].C, 0f); _pourDim = acts[i].D > 0f ? Math.Min(acts[i].D, 1f) : 1f; }
            if (acts[i].Kind == 15) rain.Add(new RainKey { T = acts[i].T, K = Math.Clamp(acts[i].A, 0f, 1f), Snd = Math.Clamp(acts[i].B, 0f, 1f), Cut = acts[i].C > 0.5f });
            if (acts[i].Kind == 18) body.Add(new Key5 { T = acts[i].T, A = acts[i].A, B = acts[i].B, C = acts[i].C, D = acts[i].D, E = acts[i].E, F = Math.Clamp(acts[i].G, 0f, 1f), Cut = acts[i].F > 0.5f });
            if (acts[i].Kind == 20) bloom.Add(new Key5 { T = acts[i].T, A = Math.Clamp(acts[i].A, -1.5f, 2f), B = Math.Clamp(acts[i].B, -1.5f, 1.5f), C = Math.Clamp(acts[i].C, -1.5f, 1.5f), D = Math.Clamp(acts[i].D, 0f, 0.5f), Cut = acts[i].F > 0.5f });
            if (acts[i].Kind == 21) tower.Add(new Key5 { T = acts[i].T, A = Math.Clamp(acts[i].A, 0f, 2.2f), B = Math.Clamp(acts[i].B, 0f, 1f), C = Math.Clamp(acts[i].C, 0f, 1f), D = acts[i].D, E = Math.Max(acts[i].E, 1f) });
            if (acts[i].Kind == 19) melt.Add(new Key5 { T = acts[i].T, A = acts[i].A, B = acts[i].B < 0f ? Math.Min(acts[i].B, -1f) : Math.Max(acts[i].B, 1f), C = Math.Clamp(acts[i].C, 0f, 1f), D = Math.Clamp(acts[i].D, 0f, 12f), Cut = acts[i].E > 0.5f });
        }
        _burn = burn.ToArray();
        _rain = rain.ToArray();
        _body = body.ToArray();
        _melt = melt.ToArray();
        _bloom = bloom.ToArray();
        _tower = tower.ToArray();
        _quake = quake.ToArray();
        _fog = fog.ToArray();
        _fx = fx.ToArray();
        at += (long)n * Stride;
        if (at + 8 <= d.Length && BitConverter.ToUInt32(d, (int)at) == 0x4350524Du)
        {
            int cn = BitConverter.ToInt32(d, (int)at + 4);
            at += 8;
            var cs = new System.Collections.Generic.List<Curve>();
            int segs = 0;
            for (int i = 0; i < cn && i < MaxCurves && at + 16 <= d.Length; i++)
            {
                var c = new Curve { Start = BitConverter.ToInt32(d, (int)at), Frames = BitConverter.ToInt32(d, (int)at + 4), Points = BitConverter.ToInt32(d, (int)at + 8), Radius = Math.Max(BitConverter.ToSingle(d, (int)at + 12), 1e-3f), At = (int)at + 16 };
                long size = (long)c.Frames * c.Points * Comps(c.Points) * 4;
                if (c.Start < 0 || c.Frames < 1 || c.Points < 2 || c.Points > RootTube.MaxPoints || at + 16 + size > d.Length) break;
                if (c.Points <= CurveSegs + 1) { if (segs >= MaxSegCurves) break; c.Props = TrackProps + segs++ * CurveSegs; }
                cs.Add(c);
                at += 16 + size;
            }
            _curves = cs.ToArray();
            // 体に付ける幹: 本ごとに付け根と出る向き (体の手元の軸)
            if (at + 8 <= d.Length && BitConverter.ToUInt32(d, (int)at) == 0x4250524Du)
            {
                int bn = BitConverter.ToInt32(d, (int)at + 4);
                at += 8;
                for (int i = 0; i < bn && i < _curves.Length && at + 24 <= d.Length; i++, at += 24)
                {
                    ref Curve c = ref _curves[i];
                    c.Body = true;
                    c.Ax = BitConverter.ToSingle(d, (int)at); c.Ay = BitConverter.ToSingle(d, (int)at + 4); c.Az = BitConverter.ToSingle(d, (int)at + 8);
                    c.Dx = BitConverter.ToSingle(d, (int)at + 12); c.Dy = BitConverter.ToSingle(d, (int)at + 16); c.Dz = BitConverter.ToSingle(d, (int)at + 20);
                }
            }
        }
        return acts;
    }

    // 映像の間は、船内の環境音 (2D の自分がいる部屋の機械の音) を止める。3D の間も 2D の船は裏で動いていて、
    // その音が全部のカットの後ろで鳴り続ける
    // 止めたい側が 3 つある (1 = 映像・2 = 隠れる段の目が開いている間・4 = 化物になった始まり) ので、全部が戻すまで止めておく
    private static int _ambienceOff;
    internal static void Ambience(bool on, int who = 1)
    {
        int next = on ? _ambienceOff & ~who : _ambienceOff | who;
        if (next == _ambienceOff) return;
        var sm = SoundManager.Instance;
        if (!sm) return;
        bool same = (next == 0) == (_ambienceOff == 0);
        _ambienceOff = next;
        if (!same) sm.ChangeAmbienceVolume(on ? AmongUs.Data.DataManager.Settings.Audio.AmbienceVolume : 0f);
    }

    // op: 0 = やめる / 1 = t から再生 / 2 = t で止めて見せ続ける / 3 = 止める・続ける / ほか = 今の時刻を聞くだけ
    internal static float Ctl(int op, float t)
    {
        if (op == 0) { Clear(); return Arena.CineCtl(0, 0f); }
        float now = Arena.CineCtl(op, t);
        if ((op == 1 || op == 2) && now >= 0f)
        {
            On = true;
            Ambience(false);
            Arena.CineHideAim = true;
            Arena.CineFar(true);
            Seek(t);
        }
        return now;
    }

    // 時刻 t の時点で出ているはずの敵機だけを出し直す (途中から流す・止めて見る)
    private static void Seek(float t)
    {
        Span<int> last = stackalloc int[FlightNative.MaxShips];
        last.Fill(-1);
        int i = 0;
        float engine = 0f, boost = 0f;
        for (; i < _acts.Length && _acts[i].T <= t; i++)
        {
            ref Act a = ref _acts[i];
            if (a.Kind == 8 && (int)a.A == 14) engine = a.B;
            if (a.Kind == 8 && (int)a.A == 15) boost = a.B;
            if (a.Kind >= 1 && a.Kind <= 3 && a.Slot > 0 && a.Slot < last.Length) last[a.Slot] = a.Kind == 1 ? i : -1;
        }
        _next = i;
        FlightSound.CineBegin(engine, Math.Clamp(boost, 0f, 1f));
        _jetFrame = -1;
        Pose(t);
        // 停電の前線は、最後に始まった物を今の時刻まで進めた所から
        bool front = false;
        for (int k = i - 1; k >= 0 && !front; k--)
            if (_acts[k].Kind == 6) { Front(ref _acts[k], t); front = true; }
            else if (_acts[k].Kind == 7) { FrontEnd(k, t); front = true; }
        if (!front && _frontOn) { _frontOn = false; MonsterFx.CineFrontOff(); }
        for (int s = 1; s < last.Length; s++)
        {
            if (last[s] >= 0) Spawn(ref _acts[last[s]]);
            else Remove(s, false);
        }
    }

    private static void Spawn(ref Act a)
    {
        if (a.Slot <= 0 || a.Slot >= FlightNative.MaxShips) return;
        Remove(a.Slot, false);
        if (Arena.CineSpawn(a.Slot, a.Model, new Vector3(a.A, a.B, a.C), new Quaternion(a.D, a.E, a.F, a.G))) _mine |= 1u << a.Slot;
    }

    private static bool _frontOn;
    private static void Front(ref Act a, float t) { _frontOn = true; MonsterFx.CineFront(t - a.T, a.A, a.B, a.C, a.D); }

    // 前線は、終える時刻に届いていた所で止める (その前に始まった前線の半径と速さから)
    private static void FrontEnd(int at, float t)
    {
        float r = 0f;
        for (int k = at - 1; k >= 0; k--)
            if (_acts[k].Kind == 6) { r = _acts[k].A + _acts[k].B * (_acts[at].T - _acts[k].T); break; }
        _frontOn = true;
        MonsterFx.CineFrontEnd(t - _acts[at].T, r, _acts[at].A);
    }

    private static void Remove(int slot, bool explode)
    {
        if (slot <= 0 || slot >= FlightNative.MaxShips || (_mine & (1u << slot)) == 0) return;
        Arena.CineRemove(slot, explode);
        _mine &= ~(1u << slot);
    }

    internal static void Tick()
    {
        if (!On) return;
        float t = Arena.CineCtl(-1, 0f);
        // 最後まで流れた (C++ が再生を終えた)
        if (t < 0f) { Clear(); return; }
        Pose(t);
        while (_next < _acts.Length && _acts[_next].T <= t)
        {
            ref Act a = ref _acts[_next++];
            if (a.Slot == TowerOnly && a.Kind is (8 or 10 or 12) && FlightCity.TowerDown) continue;
            if (a.Kind == 1) Spawn(ref a);
            else if (a.Kind == 2 || a.Kind == 3) Remove(a.Slot, a.Kind == 3);
            else if (a.Kind == 4)
            {
                if (a.Slot > 0 && (_mine & (1u << a.Slot)) == 0) continue;
                Arena.CineBolt(a.Slot, new Vector3(a.A, a.B, a.C), new Vector3(a.D, a.E, a.F), a.G);
                // 砲声は 1 フレームに 1 回 (同じフレームに何発出ても重ねない)
                int f = Time.frameCount;
                if (f != _shotFrame) { _shotFrame = f; FlightSound.Fire(false, a.Slot < 0 ? 1f : 0.45f, a.Slot >= 0); }
            }
            else if (a.Kind == 6) Front(ref a, t);
            else if (a.Kind == 7) FrontEnd(_next - 1, t);
            else if (a.Kind == 8) FlightSound.Cue((int)a.A, a.B);
            else if (a.Kind == 10) Arena.CineRip(a.A, a.B, a.C, a.D, a.E, a.F, a.G);
            else if (a.Kind == 23) Arena.CineGrip(a.A, a.B, a.C, a.D, a.E, a.F, a.G);
            else if (a.Kind == 12) MonsterQuake.Kick(Math.Clamp(a.A, 0f, 3f));
            else if (a.Kind == 14) MonsterFx.CineRoar((int)a.A);
            else if (a.Kind == 17) MournPhotos.Sway(Math.Clamp(a.A, 0f, 2f));
            else if (a.Kind == 24) Topple(new Vector3(a.A, a.B, a.C), new Vector3(a.D, a.E, a.F));
            else if (a.Kind == 22) Arena.CineBurstLocal(Math.Clamp(a.A, 0.2f, 4f));
        }
    }

    // 映像の街だけを崩す (場面を出ると無傷の街へ戻るので、後の戦いの街には残らない)
    private static void Topple(Vector3 hit, Vector3 from)
    {
        int k = FlightCity.Nearest(hit, 60f);
        if (k >= 0) FlightCity.Damage(k, 1e6f, hit, from);
    }

    private static void Clear()
    {
        if (!On) return;
        On = false;
        Ambience(true);
        // 続けて流す 2 本の間は、船の音を映像の無音のまま持つ (操縦の音へ戻すと、場面を入れ替える長い 1 コマの間エンジンが鳴る)
        FlightSound.CineEngine = FlightCineChain.On ? 0f : -1f;
        FlightSound.CineBoost = 0f;
        Arena.CineHideAim = false;
        Arena.CineFar(false);
        if (_fog.Length > 0) FlightCity.Fog(0f);
        MonsterQuake.CineOff();
        FlightPost.FxClear();
        Arena.CineClothBurn(0f, 0f, 0f);
        Arena.CineClothPour(0f, 0f, 0f);
        MonsterWeather.CineRain(-1f);
        FlightSound.CineRain = 0f;
        EndBodyAndMelt();
        for (int s = 1; s < FlightNative.MaxShips; s++) Remove(s, false);
        for (int i = 0; i < _props.Length; i++) { Arena.CinePropHide(i); _props[i].Sent = false; }
        for (int c = 0; c < _curves.Length; c++) HideCurve(c);
        _drawn = false;
    }

    private static void HideCurve(int c)
    {
        if (!_curves[c].Shown) return;
        _curves[c].Shown = false;
        if (_curves[c].Tube != null) { _curves[c].Tube.Hide(); return; }
        for (int i = 0; i < CurveSegs; i++) Arena.CinePropHide(_curves[c].Props + i);
    }

    private static void FreeTubes()
    {
        for (int c = 0; c < _curves.Length; c++) { _curves[c].Tube?.Free(); _curves[c].Tube = null; }
    }

    // 根: 芯の点の間に節を 1 つずつ置く (付け根は太く、先へ細る)。節の形は縦 (y) に長さ 1
    private static void PoseCurves(float f)
    {
        byte[] d = _data;
        float[] pt = _pts;
        for (int c = 0; c < _curves.Length; c++)
        {
            ref Curve cv = ref _curves[c];
            float lf = f - cv.Start;
            if (lf < 0f || lf > cv.Frames - 1) { HideCurve(c); continue; }
            cv.Shown = true;
            int i0 = Math.Min((int)lf, Math.Max(cv.Frames - 2, 0));
            float u = cv.Frames > 1 ? lf - i0 : 0f;
            int comps = Comps(cv.Points), row = cv.Points * comps * 4;
            int a = cv.At + i0 * row, b = cv.Frames > 1 ? a + row : a;
            for (int k = 0; k < cv.Points * comps; k++)
            {
                float x = BitConverter.ToSingle(d, a + k * 4);
                pt[k] = x + (BitConverter.ToSingle(d, b + k * 4) - x) * u;
            }
            if (comps == 4)
            {
                if (cv.Body && _drawn) AttachTube(ref cv, pt);
                (cv.Tube ??= new RootTube()).Pose(pt, cv.Points, cv.Radius);
                continue;
            }
            if (cv.Body && _drawn) Attach(ref cv, pt);
            float x0 = pt[0], y0 = pt[1], z0 = pt[2];
            int last = (cv.Points - 1) * 3;
            float tx = pt[last], ty = pt[last + 1], tz = pt[last + 2];
            for (int k = 0; k < cv.Points - 1; k++)
            {
                float x1 = pt[k * 3 + 3], y1 = pt[k * 3 + 4], z1 = pt[k * 3 + 5];
                float dx = x1 - x0, dy = y1 - y0, dz = z1 - z0;
                float len = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                int h = cv.Props + k;
                if (len < 0.01f) Arena.CinePropHide(h);
                else
                {
                    // 縦 (0,1,0) を節の向きへ回す向き
                    float nx = dx / len, ny = dy / len, nz = dz / len;
                    float qx = nz, qz = -nx, qw = 1f + ny;
                    float qn = MathF.Sqrt(qx * qx + qz * qz + qw * qw);
                    var q = qn < 1e-4f ? new Quaternion(1f, 0f, 0f, 0f) : new Quaternion(qx / qn, 0f, qz / qn, qw / qn);
                    // 先は尖らせる (切り株のような丸い端にしない): 節の真ん中から先の点までの距離が太さの 5 倍より近い所を細らせる
                    float mx = (x0 + x1) * 0.5f - tx, my = (y0 + y1) * 0.5f - ty, mz = (z0 + z1) * 0.5f - tz;
                    float toTip = MathF.Sqrt(mx * mx + my * my + mz * mz) / (cv.Radius * 5f);
                    float r = cv.Radius * (1.3f - 0.8f * k / (cv.Points - 1)) * (toTip >= 1f ? 1f : 0.1f + 0.9f * MathF.Sqrt(toTip));
                    Arena.CinePropSet(h, ModelBank.RootSeg, true, new Vector3(x0, y0, z0), q, new Vector3(r, len, r));
                }
                x0 = x1; y0 = y1; z0 = z1;
            }
        }
        _drawn = false;
    }

    // 時刻 t に体に付ける幹を出しているか (化物の模型の幹を隠す)。船を掴む太い幹は、模型の幹の脇から別に生えるので数えない
    internal static bool TrunkAt(float t)
    {
        if (!On || t < 0f) return false;
        float f = Math.Min(t, Length) * _rate;
        for (int c = 0; c < _curves.Length; c++)
            if (_curves[c].Body && Comps(_curves[c].Points) == 3 && f >= _curves[c].Start && f <= _curves[c].Start + _curves[c].Frames - 1) return true;
        return false;
    }

    // 体に付ける幹の付け根を、このフレームに描いた化物の体へ合わせる。台本は体の動きを式で真似て幹を計算しているが、
    // 描く姿には揺れ・震え・ばねの反りが足され、体の値も描く時の物と台本の時刻とで少しずれる。
    // 付け根と次の点は体に固定し (体が回れば根元も一緒に回る)、そのずれを先へ 4 点かけて抜く
    private static void Attach(ref Curve cv, float[] pt)
    {
        Rot(cv.Ax, cv.Ay, cv.Az, out float ax, out float ay, out float az);
        ax += _dpx; ay += _dpy; az += _dpz;
        float ex = ax - pt[0], ey = ay - pt[1], ez = az - pt[2];
        float sx = pt[3] - pt[0], sy = pt[4] - pt[1], sz = pt[5] - pt[2];
        float seg = MathF.Sqrt(sx * sx + sy * sy + sz * sz);
        Rot(cv.Dx, cv.Dy, cv.Dz, out float dx, out float dy, out float dz);
        pt[0] = ax; pt[1] = ay; pt[2] = az;
        pt[3] = ax + dx * seg; pt[4] = ay + dy * seg; pt[5] = az + dz * seg;
        for (int k = 2; k < cv.Points && k < 6; k++)
        {
            float w = 1f - (k - 1) * 0.25f;
            w *= w;
            pt[k * 3] += ex * w; pt[k * 3 + 1] += ey * w; pt[k * 3 + 2] += ez * w;
        }
    }

    // 船を掴む太い幹の付け根も描いた体へ合わせ、ずれを花の下をくぐる間に抜く (先の点は船に巻いているので動かさない)。
    // 付け根は模型の幹の正面。模型の幹は体が反っても立ったままなので、体の縦の軸の向きだけで回す
    private const int TubeEase = 10;
    private static void AttachTube(ref Curve cv, float[] pt)
    {
        Rot(0f, 0f, 1f, out float fx, out _, out float fz);
        float fl = MathF.Max(MathF.Sqrt(fx * fx + fz * fz), 1e-4f);
        fx /= fl; fz /= fl;
        float ex = cv.Ax * fz + cv.Az * fx + _dpx - pt[0], ey = cv.Ay + _dpy - pt[1], ez = cv.Az * fz - cv.Ax * fx + _dpz - pt[2];
        for (int k = 0; k < cv.Points && k < TubeEase; k++)
        {
            float w = 1f - (float)k / TubeEase;
            w *= w;
            pt[k * 4] += ex * w; pt[k * 4 + 1] += ey * w; pt[k * 4 + 2] += ez * w;
        }
    }

    // 描いた化物の向きで、体の手元の向き (x, y, z) を回す
    private static void Rot(float x, float y, float z, out float ox, out float oy, out float oz)
    {
        float tx = 2f * (_dqy * z - _dqz * y), ty = 2f * (_dqz * x - _dqx * z), tz = 2f * (_dqx * y - _dqy * x);
        ox = x + _dqw * tx + (_dqy * tz - _dqz * ty);
        oy = y + _dqw * ty + (_dqz * tx - _dqx * tz);
        oz = z + _dqw * tz + (_dqx * ty - _dqy * tx);
    }

    // Arena が化物の描く姿を決めた (幹の付け根をここへ合わせる)
    internal static void BodyDrawn(float px, float py, float pz, float qx, float qy, float qz, float qw)
    {
        _dpx = px; _dpy = py; _dpz = pz; _dqx = qx; _dqy = qy; _dqz = qz; _dqw = qw;
        _drawn = true;
    }

    // 体の値をこのフレームの映像の時刻へ (C++ が時刻を進めた後・化物を置く前に呼ぶ。前のフレームの値のままだと、
    // 速く飛ぶ間は体が幹より 1 コマ遅れて描かれる)
    internal static void PoseBodyNow()
    {
        if (!On || _body.Length == 0) return;
        float t = Arena.CineCtl(-1, 0f);
        if (t >= 0f) PoseBody(t);
    }

    // 霧を時刻 t の値へ (次の値が切り替えの印つきなら、そこまで今の値のまま)
    private static void PoseFog(float t)
    {
        int n = _fog.Length;
        if (n == 0) return;
        if (_fogAt >= n || _fog[_fogAt].T > t) _fogAt = 0;
        while (_fogAt + 1 < n && _fog[_fogAt + 1].T <= t) _fogAt++;
        ref FogKey a = ref _fog[_fogAt];
        if (a.T > t) { FlightCity.Fog(0f); return; }
        if (_fogAt + 1 >= n || _fog[_fogAt + 1].Cut) { FlightCity.Fog(a.K, a.Start, a.Range, a.Dist, a.Low, a.LowH); return; }
        ref FogKey b = ref _fog[_fogAt + 1];
        float u = b.T > a.T ? (t - a.T) / (b.T - a.T) : 1f;
        FlightCity.Fog(a.K + (b.K - a.K) * u, a.Start + (b.Start - a.Start) * u, a.Range + (b.Range - a.Range) * u, a.Dist + (b.Dist - a.Dist) * u,
            a.Low + (b.Low - a.Low) * u, a.LowH + (b.LowH - a.LowH) * u);
    }

    // 地面の揺れを時刻 t の値へ (霧と同じ補い方)
    private static void PoseQuake(float t)
    {
        int n = _quake.Length;
        if (n == 0) return;
        if (_quakeAt >= n || _quake[_quakeAt].T > t) _quakeAt = 0;
        while (_quakeAt + 1 < n && _quake[_quakeAt + 1].T <= t) _quakeAt++;
        ref QuakeKey a = ref _quake[_quakeAt];
        if (a.T > t) { MonsterQuake.CineOff(); return; }
        if (_quakeAt + 1 >= n || _quake[_quakeAt + 1].Cut) { MonsterQuake.Cine(a.Tremor, a.RingR, a.RingA, a.Cam); return; }
        ref QuakeKey b = ref _quake[_quakeAt + 1];
        float u = b.T > a.T ? (t - a.T) / (b.T - a.T) : 1f;
        MonsterQuake.Cine(a.Tremor + (b.Tremor - a.Tremor) * u, a.RingR + (b.RingR - a.RingR) * u, a.RingA + (b.RingA - a.RingA) * u, a.Cam + (b.Cam - a.Cam) * u);
    }

    // 幕の焼け落ちを時刻 t の値へ (霧と同じ補い方)。値が無い表と、最初の値より前は焼けていない
    private static void PoseBurn(float t)
    {
        int n = _burn.Length;
        if (n == 0) return;
        if (_burnAt >= n || _burn[_burnAt].T > t) _burnAt = 0;
        while (_burnAt + 1 < n && _burn[_burnAt + 1].T <= t) _burnAt++;
        ref BurnKey a = ref _burn[_burnAt];
        if (a.T > t) { Arena.CineClothBurn(0f, 0f, 0f); return; }
        if (_burnAt + 1 >= n || _burn[_burnAt + 1].Cut) { Arena.CineClothBurn(a.Y, a.R, a.Band); return; }
        ref BurnKey b = ref _burn[_burnAt + 1];
        float u = b.T > a.T ? (t - a.T) / (b.T - a.T) : 1f;
        Arena.CineClothBurn(a.Y + (b.Y - a.Y) * u, a.R + (b.R - a.R) * u, a.Band + (b.Band - a.Band) * u);
    }

    // 雨を時刻 t の値へ (霧と同じ補い方)。最初の値より前は降っていない
    private static void PoseRain(float t)
    {
        int n = _rain.Length;
        if (n == 0) return;
        if (_rainAt >= n || _rain[_rainAt].T > t) _rainAt = 0;
        while (_rainAt + 1 < n && _rain[_rainAt + 1].T <= t) _rainAt++;
        ref RainKey a = ref _rain[_rainAt];
        float k = a.K, snd = a.Snd;
        if (a.T > t) k = snd = 0f;
        else if (_rainAt + 1 < n && !_rain[_rainAt + 1].Cut)
        {
            ref RainKey b = ref _rain[_rainAt + 1];
            float u = b.T > a.T ? (t - a.T) / (b.T - a.T) : 1f;
            k += (b.K - k) * u; snd += (b.Snd - snd) * u;
        }
        MonsterWeather.CineRain(k);
        FlightSound.CineRain = snd;
    }

    // 5 つの値を時刻 t へ (霧と同じ補い方)。最初の値より前なら偽
    private static bool At(Key5[] k, ref int at, float t, out Key5 v)
    {
        v = default;
        int n = k.Length;
        if (n == 0) return false;
        if (at >= n || k[at].T > t) at = 0;
        while (at + 1 < n && k[at + 1].T <= t) at++;
        v = k[at];
        if (v.T > t) return false;
        if (at + 1 >= n || k[at + 1].Cut) return true;
        ref Key5 b = ref k[at + 1];
        float u = b.T > v.T ? (t - v.T) / (b.T - v.T) : 1f;
        v.A += (b.A - v.A) * u; v.B += (b.B - v.B) * u; v.C += (b.C - v.C) * u; v.D += (b.D - v.D) * u; v.E += (b.E - v.E) * u; v.F += (b.F - v.F) * u;
        return true;
    }

    private static void PoseBody(float t)
    {
        BodyOn = At(_body, ref _bodyAt, t, out Key5 v);
        if (!BodyOn) return;
        BodyBack = v.A; BodyUp = v.B; BodyYaw = v.C; BodyRear = v.D; BodyLight = v.E; BodyJaw = v.F;
    }

    private static void PoseMelt(float t)
    {
        if (_melt.Length == 0) return;
        if (At(_melt, ref _meltAt, t, out Key5 v)) FlightCity.Melt(v.A, v.B, v.C, v.D, t);
        else FlightCity.Melt(0f, 0f, 0f, 0f, 0f);
    }

    private static void PoseBloom(float t)
    {
        if (_bloom.Length == 0) return;
        At(_bloom, ref _bloomAt, t, out Key5 v);
        Bloom(v.A, v.B, v.C, v.D);
    }
    private static void Bloom(float fold, float yaw, float pitch, float wave)
    {
        if (fold == _bloomV.x && yaw == _bloomV.y && pitch == _bloomV.z && wave == _bloomV.w) return;
        _bloomV.x = fold; _bloomV.y = yaw; _bloomV.z = pitch; _bloomV.w = wave;
        Shader.SetGlobalVector(_bloomId, _bloomV);
    }

    private static void PoseTower(float t)
    {
        if (_tower.Length == 0) return;
        if (At(_tower, ref _towerAt, t, out Key5 v)) FlightCity.TowerFall(v.A, v.B, v.C, v.D, v.E);
        else FlightCity.TowerReset();
    }

    private static void EndBodyAndMelt()
    {
        Bloom(0f, 0f, 0f, 0f);
        FlightCity.TowerReset();
        BodyOn = false;
        BodyLight = 1f;
        BodyJaw = 0f;
        FlightCity.Melt(0f, 0f, 0f, 0f, 0f);
    }

    // 画面の演出を時刻 t の値へ (立ち上がり → 保つ → 消える)
    private static void PoseFx(float t)
    {
        if (_fx.Length == 0) return;
        float[] v = _fxNow;
        for (int c = 0; c < v.Length; c++) v[c] = 0f;
        for (int i = 0; i < _fx.Length; i++)
        {
            ref FxKey k = ref _fx[i];
            float u = t - k.T;
            if (u < 0f) break;
            float e = u < k.Up ? u / k.Up : u < k.Up + k.Hold ? 1f : k.Down > 0f ? 1f - (u - k.Up - k.Hold) / k.Down : 0f;
            if (e <= 0f) continue;
            // なだらかに立ち上がって消える
            e = e * e * (3f - 2f * e) * k.Peak;
            if (e > v[k.Ch]) v[k.Ch] = e;
        }
        FlightPost.FxSet(v);
    }

    // 噴射の音へ渡す値: カメラから船までの距離・近づく速さ・船のどちら側から見ているか。表の前後のコマから出すので、
    // カットでカメラが飛んでも速さは跳ねない (カットの頭をまたぐコマの組は使わない)
    private static void PoseJet(float f)
    {
        byte[] d = _data;
        if (_shipAt < 0 || _frames < 2 || CamAt + _frames * CamStride > d.Length) return;
        int i = Math.Min((int)f, _frames - 1);
        bool CutHead(int k) => BitConverter.ToSingle(d, CamAt + k * CamStride + 32) > 0.5f;
        // 前に見たコマから今のコマまでにカットの頭があったか (途中から流した直後・巻き戻しも切り替えに数える)
        bool cut = _jetFrame < 0 || i < _jetFrame || i - _jetFrame > 12;
        for (int k = Math.Max(_jetFrame + 1, i - 12); !cut && k <= i; k++) cut = CutHead(k);
        _jetFrame = i;
        // 同じカットの中の隣のコマ (次のコマがカットの頭か表の終わりなら、前のコマと組む)
        int a = i, b = i + 1;
        if (b >= _frames || CutHead(b)) { b = i; a = i - 1; if (a < 0 || CutHead(i)) a = i; }
        float Dist(int k, out float dx, out float dy, out float dz)
        {
            int c = CamAt + k * CamStride, s = _shipAt + k * _shipStride;
            dx = BitConverter.ToSingle(d, c) - BitConverter.ToSingle(d, s);
            dy = BitConverter.ToSingle(d, c + 4) - BitConverter.ToSingle(d, s + 4);
            dz = BitConverter.ToSingle(d, c + 8) - BitConverter.ToSingle(d, s + 8);
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        float da = Dist(a, out _, out _, out _), db = Dist(b, out float bx, out float by, out float bz);
        float u = a == b ? 0f : Math.Clamp(f - a, 0f, 1f);
        float dist = da + (db - da) * u;
        // 止めて見せている間 (コマが進まない) は高さを変えない
        float closing = f != _jetF ? (da - db) * _rate : 0f;
        _jetF = f;
        // 船首の向き (船の手元の +z を向きで回した物) と、船からカメラへの方向
        int q = _shipAt + b * _shipStride + 12;
        float qx = BitConverter.ToSingle(d, q), qy = BitConverter.ToSingle(d, q + 4), qz = BitConverter.ToSingle(d, q + 8), qw = BitConverter.ToSingle(d, q + 12);
        float fx = 2f * (qx * qz + qw * qy), fy = 2f * (qy * qz - qw * qx), fz = 1f - 2f * (qx * qx + qy * qy);
        float side = db > 1e-3f ? Math.Clamp((fx * bx + fy * by + fz * bz) / db, -1f, 1f) : -1f;
        FlightSound.CineJet(dist, closing, side, cut);
    }

    // 置き物を時刻 t の姿勢へ (前後のコマの間を補う)
    private const int PropStride = 11 * 4;
    private static void Pose(float t)
    {
        if (_data == null || _frames < 2) return;
        PoseFog(t);
        PoseFx(t);
        PoseQuake(t);
        PoseBurn(t);
        PoseRain(t);
        PoseBody(t);
        PoseMelt(t);
        PoseBloom(t);
        PoseTower(t);
        float f = Math.Clamp(t * _rate, 0f, _frames - 1);
        PoseJet(f);
        PoseCurves(f);
        int i0 = Math.Min((int)f, _frames - 2);
        float u = f - i0;
        byte[] d = _data;
        for (int k = 0; k < _props.Length; k++)
        {
            ref Prop pr = ref _props[k];
            int a = pr.At + i0 * PropStride, b = a + PropStride;
            float A(int j) => BitConverter.ToSingle(d, a + j * 4);
            float L(int j) { float x = BitConverter.ToSingle(d, a + j * 4); return x + (BitConverter.ToSingle(d, b + j * 4) - x) * u; }
            bool vis = A(10) > 0.5f;
            float px = L(0), py = L(1), pz = L(2), sx = L(7);
            if (pr.Sent && vis == pr.Vis && (!vis || (px == pr.Px && py == pr.Py && pz == pr.Pz && sx == pr.Sx))) continue;
            pr.Sent = true; pr.Vis = vis; pr.Px = px; pr.Py = py; pr.Pz = pz; pr.Sx = sx;
            if (!vis) { Arena.CinePropHide(k); continue; }
            // 向きは近い側どうしを足して長さを揃える (書き出しが前のコマと同じ側に揃えてある)
            float qx = L(3), qy = L(4), qz = L(5), qw = L(6);
            float n = MathF.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
            if (n < 1e-6f) { qx = qy = qz = 0f; qw = 1f; n = 1f; }
            Arena.CinePropSet(k, pr.Model, true, new Vector3(px, py, pz), new Quaternion(qx / n, qy / n, qz / n, qw / n), new Vector3(sx, L(8), L(9)));
        }
        // 幕の材質は初めて幕を置いた時にできるので、置いた後に書く (先に書くと、最初の 1 コマだけ出来上がった幕が見える)
        if (_pourTop > 0f)
        {
            if (t < _pourT + _pourEnd) Arena.CineClothPour(Math.Max(t - _pourT, 0f), _pourSet, _pourTop, _pourDim);
            else Arena.CineClothPour(0f, 0f, 0f, _pourDim);
        }
    }

    // 3D の場面を出た (船の物は場面ごと消えている)
    internal static void Reset()
    {
        On = false;
        Ambience(true);
        FlightSound.CineEngine = -1f;
        FlightSound.CineBoost = 0f;
        _mine = 0;
        _next = 0;
        _fogAt = 0;
        _quakeAt = 0;
        _burnAt = 0;
        _rainAt = 0;
        _bodyAt = _meltAt = _bloomAt = _towerAt = 0;
        _frontOn = false;
        if (_fog.Length > 0) FlightCity.Fog(0f);
        MonsterQuake.CineOff();
        FlightPost.FxClear();
        Arena.CineClothBurn(0f, 0f, 0f);
        Arena.CineClothPour(0f, 0f, 0f);
        MonsterWeather.CineRain(-1f);
        FlightSound.CineRain = 0f;
        EndBodyAndMelt();
        Arena.CineHideAim = false;
        Arena.CinePropForget();
        for (int i = 0; i < _props.Length; i++) _props[i].Sent = false;
        for (int c = 0; c < _curves.Length; c++) _curves[c].Shown = false;
        FreeTubes();
        _drawn = false;
    }
}
