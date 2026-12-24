using System;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 根を張った化物の大技 (弔いの儀)。段ごとに 1 つ (段 3 は席の船の遠さで 2 つから選ぶ)・化物の人が R で出す。
//   1 根の葬列: 根が地の下を這って舗装を割りながら狙いへ進み、狙いの真下から根の束が突き上がる。這った跡に白菊が咲き残る。
//   2 鯨幕:     白黒の幕が空から垂れて狙いの周りを四角く仕切り、少しずつ狭まる。上へ抜けるか、閉じる前に外へ。
//   3 納棺:     周りの棺が狙いへ飛んで四方に立ち並び、寄って隙間を閉じ、上に蓋の棺が下りる。閉じた時に中にいると口へ運ばれる。
//   4 葬列:     棺が一列に並び、狙いを通って行進する。
// 形は全員の画面で「種類・狙い・受け取ってからの秒」だけから決まる (化物の人は送った時から・ほかの人は受け取った時から数える)。
// 予告の長さ (1.6〜2.2 秒) が電文の遅れを吸う。当たりは席の人が自分の画面で決め、ホストへ申告する (Battle.RiteHit)。
// 下の時間割と寸法はシェーダ (FlightShip.cginc の RITE_*) と同じ値
internal static unsafe class Rites
{
    internal const int Roots = 1, Curtain = 2, Encoffin = 3, Procession = 4;

    // 時間割 (秒)
    internal const float RootCrawl = 2.2f, RootRise = 0.35f, RootHold = 1.3f, RootFall = 1.0f;
    internal const float CurFall = 1.6f, CurClose = 4.0f, CurHold = 0.8f, CurLift = 1.2f;
    internal const float CofGather = 2.0f, CofClose = 1.8f, CofSeal = 0.7f, CofReturn = 1.6f;
    internal const float ProForm = 1.8f, ProCharge = 2.6f, ProReturn = 1.8f;
    internal static float Total(int k) => k switch
    {
        Roots => RootCrawl + RootRise + RootHold + RootFall,
        Curtain => CurFall + CurClose + CurHold + CurLift,
        Encoffin => CofGather + CofClose + CofSeal + CofReturn,
        Procession => ProForm + ProCharge + ProReturn,
        _ => 0f,
    };

    // 寸法 (場面の単位)
    // 根の束: 根ごとの付け根のずれ (狙いの真下から)・太さ。上へ行くほど束の真ん中へ寄る (先は付け根のずれの 0.35 倍)
    internal static readonly float[] RootOx = { 0f, 180f, -145f, -80f, 125f, 250f, -235f };
    internal static readonly float[] RootOz = { 0f, 50f, 125f, -190f, -155f, -80f, -25f };
    internal static readonly float[] RootR = { 68f, 48f, 52f, 44f, 50f, 38f, 40f };
    internal const float RootOver = 220f;       // 狙いの高さより上へ伸びる分
    internal const float CurHalf0 = 560f, CurHalf1 = 170f, CurOver = 260f; // 幕の四角の半分の幅 (始め → 終わり)・狙いより上の幕の上端
    internal const float CofHalf0 = 700f, CofHalf1 = 330f, CofHalfH = 130f; // 棺の四方の半分の幅・閉じた時の高さの半分
    internal const float ProGap = 140f, ProWide = 90f, ProOver = 900f, ProRise = 300f; // 葬列の 2 列の棺の前後の間・左右の間・狙いの先へ行く分・出だしの高さ (化物の中心から)
    private const float ShipR = 22f, ShipHalfH = 13f, ProThick = 31f; // 船の横と上下の半分・棺の列の上下の半分 (厚みと揺れ)

    // 傷と待ち (ホストが使う)
    internal static float Dmg(int k) => k switch { Roots => 28f, Curtain => 18f, Encoffin => 55f, Procession => 32f, _ => 0f };
    internal static float Wait = 13f;
    // 当たりうる一番早い秒 (形が席に届く前の申告をホストが断る)
    internal static float Earliest(int k) => k switch
    {
        Roots => RootCrawl,
        Curtain => CurFall,
        Encoffin => CofGather + CofClose,
        Procession => ProForm,
        _ => 0f,
    };
    // 段で出せる種類 (段が上がるほど増える)
    internal static bool StageAllows(int stage, int k) => k switch
    {
        Roots => true,
        Curtain => stage >= 1,
        Encoffin or Procession => stage >= 2,
        _ => false,
    };
    // 狙いから当たりうる一番遠い所 (ホストの確かめ・余裕は呼ぶ側が足す)
    internal static float Reach(int k) => k switch
    {
        Roots => 360f,
        Curtain => CurHalf0 * 1.42f + CurOver + 300f, // 四角の角 (半分の幅 × √2) と、狙いより上下の高さの差
        Encoffin => CofHalf1 + 60f,
        Procession => 1e9f, // 列は化物から狙いの先まで伸びるので、狙いからの距離では確かめない
        _ => 0f,
    };

    // 今の儀 (全員の画面で 1 つまで)
    internal static int Kind { get; private set; }
    private static double _at;
    private static Vector3 _target, _origin; // 狙いと、始まった時の化物の中心 (場面の座標 = 飛ぶ場の中心から)
    private static bool _hitSent;
    private static double _ready, _readyFrom = -1; // 次に出せる時刻・その待ちが始まった時刻 (= 前に出した時刻・ゲージの 0)
    internal static int Casts, HitsSent; // 確認用
    internal static Vector3 Target => _target;
    internal static bool Press; // 確かめ用・練習戦の自動の化物: 出せる時だけ出す (待ちは守る)
    internal static float Elapsed => Kind == 0 ? 0f : (float)(FlightWire.Mono() - _at);

    // 化物の手元の体の動き (構えで反り、放つ時に前へ打ち下ろす)。体の向きは状態で全員に届く
    private static double _castAt = -1;

    // 大技のゲージ (0..1・1 で出せる)。時間で溜まり、攻撃を当てると少し早まる (Feed)
    internal static float Gauge
    {
        get
        {
            if (Kind != 0) return 0f;
            double now = FlightWire.Mono(), span = _ready - _readyFrom;
            return _readyFrom < 0 || span <= 1e-3 ? 1f : (float)Math.Clamp((now - _readyFrom) / span, 0.0, 1.0);
        }
    }
    // 攻撃が当たった時: 待ちを sec 秒縮める。ホストは前の大技から Wait × 0.68 より早い物を断るので、Wait × 0.72 より前へは寄せない
    internal static void Feed(float sec)
    {
        if (_readyFrom < 0 || Kind != 0) return;
        _ready = Math.Max(_readyFrom + Wait * 0.72f, _ready - sec);
    }

    // 時戻し: 次に出せるまでの残り秒
    internal static float WaitLeft
    {
        get => _readyFrom < 0 ? 0f : (float)Math.Max(0.0, _ready - FlightWire.Mono());
        set
        {
            double now = FlightWire.Mono();
            _ready = now + value;
            _readyFrom = value <= 0f ? -1 : _ready - Math.Max(Wait, value);
        }
    }

    internal static string Stat() => $"rite={Kind} t={Elapsed:0.00} casts={Casts} hits={HitsSent} ready={Math.Max(0, _ready - FlightWire.Mono()):0.0}";

    internal static void Reset()
    {
        Kind = 0;
        _hitSent = false;
        _ready = 0;
        _readyFrom = -1;
        _castAt = -1;
        _turn = 0;
        Press = false;
        Arena.SetRite(0, default, default, 0f);
    }

    // 段が上がるほど出せる大技が増える (段 1 根・段 2 + 鯨幕・段 3 + 納棺か葬列)。R を押すたびに新しい段の物から順に回す。
    // 段 3 の棺の技は席の船が近ければ納棺・遠ければ葬列
    private static int _turn;
    private static int StageKind(int stage, float seatDist)
    {
        int n = Math.Clamp(stage, 0, 2) + 1;
        int pick = n - 1 - (_turn++ % n); // 新しい段 → 古い段
        return pick switch
        {
            0 => Roots,
            1 => Curtain,
            _ => seatDist < 900f * Math.Max(1f, Arena.DrawScale(1) * 0.5f) ? Encoffin : Procession,
        };
    }

    // 化物の人の手元 (Monster.TickLocal から・技の入力の前)。右クリック (R も) で出す。force = 確かめ用 (種類を選んで待ちを無視)
    internal static int Force;
    // 大技のボタンが押されたか (船を探している間は、棟を崩すのに使う)
    internal static bool TakePress()
    {
        bool press = Press;
        Press = false;
        return press || (!FlightTouch.Wanted && Input.GetMouseButtonDown(1)) || Input.GetKeyDown(KeyCode.R);
    }

    internal static void TickCaster(IntPtr world, int local, ref FlightNative.Input input, bool flinched)
    {
        double now = FlightWire.Mono();
        int force = Force;
        Force = 0;
        // キーは出せる時だけ読む (Input は interop)
        bool press = Press;
        Press = false;
        bool key = force > 0 || (Kind == 0 && now >= _ready && !flinched && (press || (!Spar.Pilot && ((!FlightTouch.Wanted && Input.GetMouseButtonDown(1)) || Input.GetKeyDown(KeyCode.R)))));
        if (key && Kind == 0 && !flinched && !Lunge.Busy && Arena.MonsterRooted)
        {
            float* m = stackalloc float[10];
            FlightNative.Get(world, local, m);
            var me = V3(m[0], m[1], m[2]);
            Vector3 tgt;
            if (SeatPos(out var sp)) tgt = sp;
            else
            {
                // 席がいない (確かめ用の巣) 時は化物の前 1600 (巣の縁 520 の外)
                float qx = m[6], qy = m[7], qz = m[8], qw = m[9];
                float fx = 2f * (qx * qz + qw * qy), fz = 1f - 2f * (qx * qx + qy * qy);
                float l = MathF.Sqrt(fx * fx + fz * fz);
                if (l < 1e-4f) { fx = 0f; fz = 1f; l = 1f; }
                tgt = V3(me.x + fx / l * 1600f, me.y, me.z + fz / l * 1600f);
            }
            if (tgt.y < FlightCity.Ground + 60f) tgt.y = FlightCity.Ground + 60f;
            float dx = tgt.x - me.x, dz = tgt.z - me.z;
            int kind = force > 0 ? force : StageKind(Battle.MonsterStage, MathF.Sqrt(dx * dx + dz * dz));
            _ready = now + Wait * (Battle.MonsterStage >= 2 ? 0.85f : 1f);
            _readyFrom = now;
            _castAt = now;
            Casts++;
            Battle.SendRite((byte)kind, tgt);
            Begin(kind, tgt, me);
        }
        Steer(now, ref input);
    }

    // 構えから隙の終わりまでの秒 (この間は口を開けたまま・柱と噛みつきは出ない = 大技の後の撃ち返しの機会)
    private const float OpenSec = 3.4f;
    // 体の動き: 0..0.45 秒 反る・0.45..0.8 秒 前へ打ち下ろす・その後 1 秒で戻る (BodyRear)。その間は向きが重く、照準は止める
    private static void Steer(double now, ref FlightNative.Input input)
    {
        if (_castAt < 0) return;
        float t = (float)(now - _castAt);
        if (t < 0.8f) { input.Pitch = 0f; input.Yaw *= 0.2f; }
        else if (t < 1.8f) { input.Pitch *= 0.3f; input.Yaw *= 0.3f; }
        else if (t >= OpenSec) _castAt = -1;
    }

    // 化物の体を反らす角度 (度・正 = 反る)。体は上下を向かないので、構えの反りと打ち下ろしは描く姿にだけ足す。
    // 大技の経過時間から出すので、受けた画面でも同じ動きになる
    internal static float BodyRear
    {
        get
        {
            if (Kind == 0) return 0f;
            float t = Elapsed;
            if (t < 0.45f) { float e = t / 0.45f; return 12f * (1f - (1f - e) * (1f - e)); }
            if (t < 0.8f) { float e = (t - 0.45f) / 0.35f; return 12f - 20f * e * e; }
            if (t < 1.8f) { float e = (t - 0.8f) / 1f; return -8f * (1f - e) * (1f - e); }
            return 0f;
        }
    }

    // 大技の構えから隙の終わりまで (Monster が柱と噛みつきを止める)
    internal static bool Casting => _castAt >= 0;

    internal static float JawFloor
    {
        get
        {
            if (_castAt < 0) return 0f;
            float t = (float)(FlightWire.Mono() - _castAt);
            return t < 0.15f ? t / 0.15f : t < OpenSec ? 1f : 0f;
        }
    }

    // 儀を始める (化物の人は送った時・ほかの人は受け取った時)。origin = 化物の中心 (分からなければ受け手が自分の画面から取る)
    internal static void Begin(int kind, Vector3 target, Vector3? origin = null)
    {
        if (kind < Roots || kind > Procession) return;
        // 出たばかりの儀を出し直さない (同じ電文が続けて届いても形と音を重ねない)
        if (Kind != 0 && Elapsed < 1f) return;
        if (origin is { } o) _origin = o;
        else if (!MonsterPos(out _origin)) return;
        Kind = kind;
        _at = FlightWire.Mono();
        _target = target;
        _hitSent = false;
        _cue = 0;
        FlightSound.Rite(kind, 0, target, Arena.LocalShipPos);
        MonsterFx.OnRite(0);
        Push();
    }

    // 毎フレーム (Arena.Tick)。シェーダの値を進め、席の人なら当たりを見る
    private static int _cue;
    internal static void Tick()
    {
        if (Kind == 0) return;
        float t = Elapsed;
        if (t >= Total(Kind)) { Kind = 0; Arena.SetRite(0, default, default, 0f); Push(); return; }
        Push();
        Cues(t);
        Crush(t);
        if (!_hitSent && Battle.LocalSeated && Arena.LocalModel == 0 && Touches(t))
        {
            _hitSent = true;
            HitsSent++;
            Battle.SendRiteHit((byte)Kind);
        }
    }

    private static void Push()
    {
        Arena.SetRite(Kind, _target, _origin, Elapsed);
        // 鯨幕の間だけ、幕を押す自分の船の世界の位置を渡す (それ以外は 0 で押さない)
        bool cur = Kind == Curtain;
        if (cur || _shipPushed)
        {
            if (_shipId == 0) _shipId = Shader.PropertyToID("_MrpRiteShip");
            Vector4 v;
            var o = Arena.OriginPos;
            var sp = Arena.LocalShipPos;
            v.x = o.x + sp.x; v.y = o.y + sp.y; v.z = o.z + sp.z; v.w = cur && Arena.LocalModel == 0 ? 48f : 0f;
            Shader.SetGlobalVector(_shipId, v);
            _shipPushed = cur;
        }
    }
    private static int _shipId;
    private static bool _shipPushed;

    // 音の合図 (始まりは Begin)。1 = 突き上げ / 幕が下りきる / 閉じる / 列が走り出す
    private static void Cues(float t)
    {
        int c = Kind switch
        {
            Roots => t >= RootCrawl ? 1 : 0,
            Curtain => t >= CurFall ? 1 : 0,
            Encoffin => t >= CofGather + CofClose ? 1 : 0,
            Procession => t >= ProForm ? 1 : 0,
            _ => 0,
        };
        if (c == _cue) return;
        _cue = c;
        if (c > 0) { FlightSound.Rite(Kind, c, _target, Arena.LocalShipPos); MonsterFx.OnRite(c); }
    }

    // 硬く重い物 (根・棺) が通った棟を崩す (シェーダの形と同じ式・0.15 秒ごと)。幕は布なので棟を壊さない
    private static double _crushAt;
    private static void Crush(float t)
    {
        if (!FlightCity.CrushOwner) return;
        double now = FlightWire.Mono();
        if (now < _crushAt) return;
        _crushAt = now + 0.15;
        float g = FlightCity.Ground;
        switch (Kind)
        {
            case Roots:
            {
                if (t < RootCrawl || t > RootCrawl + RootRise + RootHold) return;
                float e = Math.Min(1f, (t - RootCrawl) / RootRise);
                e = 1f - (1f - e) * (1f - e);
                for (int i = 0; i < RootOx.Length; i++)
                {
                    float Hf = _target.y - g + RootOver + 40f * Frac(i * 0.37f);
                    float ax = _target.x + RootOx[i], az = _target.z + RootOz[i];
                    float dx = -RootOx[i] * 0.65f, dy = Hf, dz = -RootOz[i] * 0.65f;
                    float Ld = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                    dx /= Ld; dy /= Ld; dz /= Ld;
                    float xx = dy, xy = -dx, xl = MathF.Sqrt(xx * xx + xy * xy);
                    if (xl < 1e-4f) { xx = 1f; xy = 0f; xl = 1f; }
                    xx /= xl; xy /= xl;
                    float bowK = 70f + 50f * MathF.Sin(i * 2.1f);
                    Vector3 prev = default; bool have = false;
                    for (int j = 0; j <= 5; j++)
                    {
                        float sj = j / 5f;
                        float al = sj * Ld - (1f - e) * Ld * 1.05f;
                        if (al < 0f) continue;
                        float bw = MathF.Sin(sj * MathF.PI) * bowK;
                        var q = V3(ax + dx * al + xx * bw, g + dy * al + xy * bw, az + dz * al);
                        if (have) FlightCity.CrushCapsule(prev, q, RootR[i] * 1.3f, _origin);
                        prev = q; have = true;
                    }
                }
                return;
            }
            case Encoffin:
            {
                float te = CofGather + CofClose;
                if (t < CofGather * 0.4f || t > te + CofSeal) return;
                Frame(out float ux, out float uz);
                float c = Math.Clamp((t - CofGather) / CofClose, 0f, 1f);
                c = c * c * (3f - 2f * c);
                float h = CofHalf0 + (CofHalf1 - CofHalf0) * c;
                const float wall = 46f, half = 132f; // 立った棺の厚みの半分 (38 × 2.2 / 2 + 余裕)・高さの半分 (120 × 2.2 / 2)
                float ylo = _target.y - half, yhi = _target.y + half;
                // 四方の壁: 向き u の 2 枚 (a = ±h) と v の 2 枚 (b = ±h)
                for (int s = -1; s <= 1; s += 2)
                {
                    FlightCity.CrushBox(V3(_target.x + ux * h * s, 0f, _target.z + uz * h * s), ux, uz, wall, h + wall, ylo, yhi, _origin);
                    FlightCity.CrushBox(V3(_target.x - uz * h * s, 0f, _target.z + ux * h * s), ux, uz, h + wall, wall, ylo, yhi, _origin);
                }
                // 蓋が下りて封じる時: 閉じた箱の中で蓋の高さを超える棟も押し潰す
                if (t >= te - 0.2f) FlightCity.CrushBox(V3(_target.x, 0f, _target.z), ux, uz, h, h, _target.y + CofHalfH - 30f, 1e6f, _origin);
                return;
            }
            case Procession:
            {
                if (t < ProForm || t > ProForm + ProCharge) return;
                ProLine(t, out var head, out var tail);
                FlightCity.CrushCapsule(tail, head, ProWide * 0.5f + 70f, _origin);
                return;
            }
        }
    }

    // 席の人の船が儀に触れたか (シェーダの形と同じ式)
    private static bool Touches(float t) => Arena.LocalShipXyz(out float sx, out float sy, out float sz) && TouchesAt(V3(sx, sy, sz), t);

    // 場面の位置 p の船が儀に触れるか
    internal static bool TouchesAt(Vector3 p, float t)
    {
        float g = FlightCity.Ground;
        switch (Kind)
        {
            case Roots:
            {
                if (t < RootCrawl || t > RootCrawl + RootRise + RootHold) return false;
                float e = Math.Min(1f, (t - RootCrawl) / RootRise);
                e = 1f - (1f - e) * (1f - e);
                // シェーダと同じ根の線 (付け根 → 束の真ん中へ寄る先・弓なりの曲がり・地の下から押し上がる) を 6 点で辿る
                for (int i = 0; i < RootOx.Length; i++)
                {
                    float Hf = _target.y - g + RootOver + 40f * Frac(i * 0.37f);
                    float ax = _target.x + RootOx[i], az = _target.z + RootOz[i];
                    float dx = -RootOx[i] * 0.65f, dy = Hf, dz = -RootOz[i] * 0.65f;
                    float Ld = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                    dx /= Ld; dy /= Ld; dz /= Ld;
                    // X = D × (0,0,1) (シェーダの弓なりの向き)
                    float xx = dy, xy = -dx, xl = MathF.Sqrt(xx * xx + xy * xy);
                    if (xl < 1e-4f) { xx = 1f; xy = 0f; xl = 1f; }
                    xx /= xl; xy /= xl;
                    float bowK = 70f + 50f * MathF.Sin(i * 2.1f);
                    float px = 0f, py = 0f, pz = 0f;
                    bool have = false;
                    for (int j = 0; j <= 5; j++)
                    {
                        float sj = j / 5f;
                        float al = sj * Ld - (1f - e) * Ld * 1.05f;
                        if (al < 0f) continue;
                        float bw = MathF.Sin(sj * MathF.PI) * bowK;
                        float qx = ax + dx * al + xx * bw, qy = g + dy * al + xy * bw, qz = az + dz * al;
                        if (have && SegDist2(p, px, py, pz, qx, qy, qz) < Sq(RootR[i] + ShipR)) return true;
                        px = qx; py = qy; pz = qz; have = true;
                    }
                }
                return false;
            }
            case Curtain:
            {
                if (t < CurFall || t > CurFall + CurClose + CurHold) return false;
                float h = CurtainHalf(t), top = _target.y + CurOver;
                if (p.y > top || p.y < g) return false;
                Frame(out float ux, out float uz);
                float rx = p.x - _target.x, rz = p.z - _target.z;
                float a = rx * ux + rz * uz, b = -rx * uz + rz * ux;
                float r = 30f + ShipR; // 布の波の分 (幕は船の手前 48 まで船に押されて逃げるので、これで触れて見える)
                // 壁 4 枚 (向き a = ±h・b = ±h)
                if (MathF.Abs(MathF.Abs(a) - h) < r && MathF.Abs(b) < h + r) return true;
                if (MathF.Abs(MathF.Abs(b) - h) < r && MathF.Abs(a) < h + r) return true;
                return false;
            }
            case Encoffin:
            {
                // 閉じた瞬間 (蓋が下りきる) に中にいるか
                float ts = CofGather + CofClose;
                if (t < ts || t > ts + CofSeal) return false;
                Frame(out float ux, out float uz);
                float rx = p.x - _target.x, rz = p.z - _target.z;
                float a = rx * ux + rz * uz, b = -rx * uz + rz * ux;
                return MathF.Abs(a) < CofHalf1 + 20f && MathF.Abs(b) < CofHalf1 + 20f && MathF.Abs(p.y - _target.y) < CofHalfH + 20f;
            }
            case Procession:
            {
                if (t < ProForm || t > ProForm + ProCharge) return false;
                ProLine(t, out var head, out var tail);
                // 棺の 2 列 (横に広く、上下は薄い)。列の線に垂直なずれを、横と上下に分けて見る
                float ux = head.x - tail.x, uy = head.y - tail.y, uz = head.z - tail.z, l2 = ux * ux + uy * uy + uz * uz;
                float u = l2 > 1e-4f ? Math.Clamp(((p.x - tail.x) * ux + (p.y - tail.y) * uy + (p.z - tail.z) * uz) / l2, 0f, 1f) : 0f;
                float dx = p.x - tail.x - ux * u, dy = p.y - tail.y - uy * u, dz = p.z - tail.z - uz * u;
                float l = MathF.Sqrt(l2), h = MathF.Sqrt(ux * ux + uz * uz);
                float up = h > 1e-3f ? (dy * h - (dx * ux + dz * uz) * uy / h) / l : dy;
                return MathF.Abs(up) < ProThick + ShipHalfH && dx * dx + dy * dy + dz * dz - up * up < Sq(ProWide * 0.5f + 30f + ShipR);
            }
        }
        return false;
    }

    // 幕の四角の半分の幅 (閉じ始めから滑らかに)
    internal static float CurtainHalf(float t)
    {
        float u = Math.Clamp((t - CurFall) / CurClose, 0f, 1f);
        u = u * u * (3f - 2f * u);
        return CurHalf0 + (CurHalf1 - CurHalf0) * u;
    }

    // 四角の向き = 化物から狙いへの水平の向き (幕の 1 枚が化物の方を向く)
    private static void Frame(out float ux, out float uz)
    {
        ux = _target.x - _origin.x; uz = _target.z - _origin.z;
        float l = MathF.Sqrt(ux * ux + uz * uz);
        if (l < 1e-3f) { ux = 0f; uz = 1f; } else { ux /= l; uz /= l; }
    }

    // 葬列の頭と尾 (走っている間)
    private static void ProLine(float t, out Vector3 head, out Vector3 tail)
    {
        var s = V3(_origin.x, _origin.y + ProRise, _origin.z);
        float dx = _target.x - s.x, dy = _target.y - s.y, dz = _target.z - s.z;
        float L = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (L < 1e-3f) { dx = 0f; dy = 0f; dz = 1f; L = 1f; }
        dx /= L; dy /= L; dz /= L;
        float u = Math.Clamp((t - ProForm) / ProCharge, 0f, 1f);
        float run = (L + ProOver) * (u * u * (3f - 2f * u));
        float tl = Math.Max(0f, run - ProGap * 21f);
        head = V3(s.x + dx * run, s.y + dy * run, s.z + dz * run);
        tail = V3(s.x + dx * tl, s.y + dy * tl, s.z + dz * tl);
    }

    private static float Sq(float v) => v * v;
    // Unity の構造体の作り方は interop を通るので、欄へ直接書く (大技の間は毎フレーム通る)
    private static Vector3 V3(float x, float y, float z) { Vector3 v; v.x = x; v.y = y; v.z = z; return v; }
    private static float Frac(float v) => v - MathF.Floor(v);

    private static float SegDist2(Vector3 p, float ax, float ay, float az, float bx, float by, float bz)
    {
        float dx = bx - ax, dy = by - ay, dz = bz - az;
        float l2 = dx * dx + dy * dy + dz * dz;
        float u = l2 > 1e-6f ? ((p.x - ax) * dx + (p.y - ay) * dy + (p.z - az) * dz) / l2 : 0f;
        u = u < 0f ? 0f : u > 1f ? 1f : u;
        float cx = ax + dx * u - p.x, cy = ay + dy * u - p.y, cz = az + dz * u - p.z;
        return cx * cx + cy * cy + cz * cz;
    }

    private static bool SeatPos(out Vector3 p)
    {
        p = default;
        if (!Battle.Fighting) return false;
        int slot = Spar.On ? Spar.ShipSlot : Arena.SlotOf(Battle.SeatPid);
        float* s = stackalloc float[10];
        if (slot < 0 || !Arena.SlotState(slot, s)) return false;
        p = V3(s[0], s[1], s[2]);
        return true;
    }

    // 化物の中心 (自分が化物なら自分の船・ほかは化物の人の船)
    private static bool MonsterPos(out Vector3 p)
    {
        p = default;
        if (Arena.LocalModel == 1) { p = Arena.LocalShipPos; return true; }
        int slot = Spar.Pilot ? Spar.Slot : Battle.Active ? Arena.SlotOf(Battle.AbyssId) : -1;
        float* s = stackalloc float[10];
        if (slot < 0 || !Arena.SlotState(slot, s)) return false;
        p = V3(s[0], s[1], s[2]);
        return true;
    }
}
