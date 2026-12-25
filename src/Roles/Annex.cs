using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles;

// マップの外に置く別の空間と、そこへつながる幕の入り口。
//   - ホストが部屋の入り口 (Door) の一覧と空間の種類を全員へ配る。開いている間、入り口には幕が掛かる。
//   - 幕を外から内へ歩いて越えた人は、その tick に空間の同じ向きの口 (Mouth) へ移る。
//     自分の体とカメラを同じだけずらすので、歩きは止まらず画面も切り替わらない (中の視界の狭まりも少しかけてならす)。
//   - 空間の口を内から外へ越えると、入った入り口の外へ戻る。閉じる時は中の全員を入った入り口の内側へ戻す。
// 位置は各自の端末が自分で動かす (Teleport)。誰がどの入り口から入ったかだけを全員へ配る。
// 空間の形と絵は使い手が Venue で渡す。開けるのは同時に 1 種類で、同じ形の部屋をいくつか並べて、入り口ごとに別の部屋へつなげる
internal static partial class Annex
{
    // 向き: その口を越えて入る時に歩く向き。0 = 北 (+y)・1 = 東 (+x)・2 = 南・3 = 西
    internal struct Door
    {
        public float X, Y, Half;
        public byte Dir;
        public byte Room;   // つながる先の部屋 (Venue.Rooms の添字)
        public byte Alt;    // 同じ向きの口が 2 つ以上ある空間で、何番目の口か (0 から)
        public byte Group;  // どの部屋の入り口か (中から出る時、同じ組の入り口へだけ出す)
    }

    internal sealed class Venue
    {
        public float X, Y;                       // 空間の中心
        public float HalfW, HalfH;               // 外枠 (幽霊がここを出たら戻す・損傷を断る範囲)
        public float FloorW, FloorH;             // 歩ける床の広さ (水位を量から出す・0 = 水を入れない)
        public Door[] Mouths = new Door[4];      // 口。添字 = Dir + 4 × Alt (MouthOf)。同じ向きの口が 2 つ要る空間は 8 つにする
        // 同じ形の部屋を並べる時の、1 つ目からのずれ (1 つ目は 0,0)。どの入り口がどの部屋へつながるかは Door.Room
        public Vector2[] Rooms = { default };
        public float Vision = 1f;                // 中にいる間の視界の倍率
        public System.Action<Transform, List<Door>> Build; // 空間の絵と当たり判定・入り口の幕を root の下へ作る
        public System.Action Opened;             // 開いた時 (全員の端末で・絵ができた後)
        public System.Action Closed;             // 閉じた時 (全員の端末で)
        public System.Action<float, float> View; // 開いている間、自分の足元を数 tick ごとに渡す (見る側で変わる物の切り替え用)
        public bool Builds;                      // 中の床に仕掛け壁と設計台を立てられる
        public System.Func<float, float, bool> BuildAt; // その点 (世界) に立てられるか。null = 4 つの口の線が囲む四角の中
        public System.Func<Vector4> BuildRect;   // 設計図に映す四角 (世界の左・下・右・上)。null = 4 つの口の線
        public bool HoldsCritical;               // 開いている間、時間切れで負けるサボタージュを起こさせない
        // 開く時と閉じる時に絵を動かす長さ (秒・0 = すぐ)。開ききるまでは誰も越えられない。
        // 閉じる時は、始めてから CloseReturn 秒で中の人を戻し、CloseSeconds 秒で絵を片付ける (中の人は空間が消える所を、外の人は幕が外れる所を見る)
        public float OpenSeconds, CloseSeconds, CloseReturn;
        public System.Action<float, bool> Reveal; // 絵の出かた (0 = 無い 〜 1 = 出きった)・閉じている途中か。開く間と閉じる間は毎 tick
        public System.Action<float, float> Frame; // 絵がある間は毎 tick (自分の足元)。布など、人に合わせて動く物を進める
        // 誰かが入り口を越えた (全員の端末で): その人・入り口の番号 (使い手が運んだ人は OwnerDoor)・入ったか・自分か
        public System.Action<byte, byte, bool, bool> Passed;
        // 空間が開いている間の損傷 (全員の端末で同じ順に)。空間の外 (船) の物も渡す (入り口の幕が爆風や水に反応する)。
        // 地形の地図は空間に届かないので、空間の中の反応は使い手が持つ
        public System.Action<ResolvedDamage> Damaged;
        // 船の地形の絵 (爆発の粒・煙・水漏れなど) を空間の中に出す時の奥行き (NaN = 出さない)。
        // 船の絵の奥行きは最寄りの部屋の絵から決まり、空間の床の絵より奥になって隠れるので、空間が自分の床の手前を渡す
        public float FrontZ = float.NaN;
        // 自分が歩かずに移る時 (置かれる・閉じて戻される)、今の画面を溶かして暗くし、液が引いて移った先を見せる (手元の画面だけ・ScreenMelt)
        public bool Cut;
        // 画面を溶かして移る時に手元で鳴らす音 (中へ移る・外へ戻る)。null = 鳴らさない
        public string CutIn, CutOut;
        // 歩いて幕を越える時も溶かす。偽なら幕の向こうへそのまま歩いて入る (同じ向きの口へ出られない時だけは溶かす)
        public bool WalkCut;
        // 使い手が置いた人 (OwnerDoor) を外へ出す時も、元の所でなく 1 つ目の入り口の外へ出す (閉じた時も)
        public bool OwnerExit;
        public bool ExitOnly;                    // 入り口は出る時にだけ使う (外から越えても入らない)
        public float ExitStep = OutStep;         // 外へ戻す時に置く所 (入り口の線の外へこれだけ)
        public SystemTypes Place;                // 部屋の名前 (AnnexPlaces の番号・None なら名前なし)
        public System.Func<Vector2> Stack;       // 船の真下・真上に重なる空間なら、船の点を空間の同じ所へ移すずれ (幽霊が階を抜けて行き来する)。null = 重ならない
        public System.Func<Vector2, Vector2> OnMap; // 中の点を地図に置く船の位置 (空間が地図に描いてある時)。null = つながる入り口の部屋に置く
    }

    internal const byte OwnerDoor = 255; // 入り口を通らずに置かれた人 (使い手が運んだ人)

    private const float CrossReach = 1.0f;   // 幕の線からこの距離の中で越えた時だけ通す (ベントで出た人を通さない)
    private const float EdgeInset = 0.25f;   // 口の端からこの内側へ寄せる (壁にめり込まない)
    private const float BackStep = 0.7f;     // 閉じた時に戻す所 (入り口の内側へこれだけ)
    private const float ClearBody = 0.12f;   // 体の芯がこれだけ収まれば、そのまま置く (扉の枠に肩が掛かるだけではずらさない)
    private const float ClearStep = 0.2f, ClearDeep = 0.4f; // 置く所が壁の中の時に、線に沿ってずらす幅と、線から離す幅
    private const float OutStep = 0.12f;     // 出る時に置く所 (入り口の線の外へこれだけ)
    private const int StrandedEvery = 32;
    private const int ViewEvery = 3;
    private const float PassGap = 0.35f;     // 越えた後、次に越えられるまでの秒
    private const float HoldDepth = 0.03f;   // 押し戻す時に線から離す幅
    private const float ReturnMelt = 0.5f;   // 閉じて戻される時の溶ける秒 (空間はもう溶けて暗い)
    private const int PlaceWaitFrames = 10;  // 置く前に画面を写せるまで待つ上限
    private const float ShotLead = 0.15f;    // 閉じて戻す前、これだけ早く画面を写し始める
    private static float _lastPass;
    private static int _viewTick;

    private static readonly Dictionary<byte, Venue> Kinds = new();
    private static readonly List<Door> Doors = new();
    private static readonly Dictionary<byte, byte> Inside = new(); // 中にいる人 → 入った入り口
    private static readonly Dictionary<byte, byte> Fell = new(); // 倒れた時にいた空間の入り口 (死体をどの部屋に数え、どこへ出すか。幽霊の出入りでは変わらない)
    private static readonly float[] Prev = new float[MaxDoors];
    private const int MaxAlt = 2;            // 同じ向きの口の最大の数
    private static readonly float[] PrevMouth = new float[4 * MaxAlt];

    private static Venue _venue;
    private static GameObject _root;
    private static object _match;
    private static bool _open, _localIn, _everOpened;
    // 絵の段階: 開いている途中 → 開いた → 閉じている途中 (判定はもう閉じていて、絵と中の人だけが残る)
    private enum Phase : byte { None, Opening, Open, Closing }
    private static Phase _phase;
    private static float _phaseT;
    private static bool _returned, _frameFailed;
    private static byte _localDoor;
    private static int _localRoom;
    private static float _backX, _backY;
    private static int _stranded;
    private static bool _placePending;
    private static float _placeX, _placeY;
    private static int _placeFrame;

    internal static bool Open => _open;
    // 絵がまだ残っている (閉じている途中も含む)。次を開けるのは片付いた後
    internal static bool Busy => _phase != Phase.None;
    internal static bool LocalInside => _localIn;
    internal static int LocalRoom => _localIn ? _localRoom : -1; // 自分がいる部屋 (Venue.Rooms の添字・外なら -1)
    internal const int MaxDoors = 32;
    // 中にいる間の視界の倍率。入る・出る時は VisionEase 秒かけて移す (幕を越えた tick に光の輪が跳ばない)
    internal static float LocalVision
    {
        get
        {
            // 中にいるまま試合が終わった時の値を、次の試合へ持ち越さない
            if (_visGen != GameClock.ShipGen) { _visGen = GameClock.ShipGen; _visFrom = _visTo = 1f; }
            float to = _localIn && _venue != null ? _venue.Vision : 1f;
            if (to != _visTo || _visFrom != _visTo)
            {
                float now = Time.time;
                if (to != _visTo) { _visFrom = EasedVision(now); _visTo = to; _visAt = now; }
                else if (now - _visAt >= VisionEase) _visFrom = _visTo;
            }
            float v = _visFrom == _visTo ? _visTo : EasedVision(Time.time);
            return _localIn ? v * SightMul : v;
        }
    }
    // 視界の倍率を掛ける必要があるか (中にいる・出た後に戻している途中)
    internal static bool VisionActive => _localIn || _visFrom != _visTo || _visTo != 1f;
    private const float VisionEase = 0.45f;
    private static float _visFrom = 1f, _visTo = 1f, _visAt = -10f;
    private static int _visGen = -1;

    private static float EasedVision(float now)
    {
        float k = FxMath.Clamp01((now - _visAt) / VisionEase);
        k = k * k * (3f - 2f * k);
        return _visFrom + (_visTo - _visFrom) * k;
    }
    internal static float SightMul = 1f; // 中の人に空間の全体を見せる間だけ、使い手が広げる
    internal static IReadOnlyList<Door> OpenDoors => Doors;
    internal static bool IsInside(byte id) => Inside.ContainsKey(id);
    internal static bool HoldsCritical => _open && _venue.HoldsCritical;
    public static int Passes; // 計器: 自分が幕を越えた回数

    internal static void Register(byte kind, Venue venue)
    {
        Kinds[kind] = venue;
        foreach (var o in venue.Rooms) _areaMinY = FxMath.Min(_areaMinY, venue.Y + o.y - venue.HalfH);
    }
    private static float _areaMinY = float.MaxValue; // どの空間の置き場もこれより上 (船の上の点を 1 回の比較で外す)

    // 船の地形の絵をその点に出す時の奥行き (空間の置き場の中だけ真)。毎フレームの経路からも呼ばれる
    internal static bool FrontZAt(float x, float y, out float z)
    {
        z = 0f;
        if (y < _areaMinY) return false;
        foreach (var v in Kinds.Values)
            if (!float.IsNaN(v.FrontZ) && InAnyRoom(v, x, y, 0f)) { z = v.FrontZ; return true; }
        return false;
    }

    // 今開いている (閉じている途中も含む) 空間 (無ければ null)
    internal static Venue Current => _phase != Phase.None ? _venue : null;

    // 点がその空間のどの部屋の中か (外なら -1)
    internal static int RoomAt(Venue v, float x, float y)
    {
        for (int i = 0; i < v.Rooms.Length; i++) if (InRoom(v, i, x, y, 0f)) return i;
        return -1;
    }

    // 向き dir の口を越えて入る時に歩く向き
    internal static void Into(byte dir, out float x, out float y)
    {
        x = dir == 1 ? 1f : dir == 3 ? -1f : 0f;
        y = dir == 0 ? 1f : dir == 2 ? -1f : 0f;
    }

    // その点が開いている空間の中か (損傷の依頼を断る・置く能力を止める)
    internal static bool Covers(float x, float y) => _phase != Phase.None && InAnyRoom(_venue, x, y, 0f);

    // その点が、どれかの空間の置き場の中か (開いているかに関わらず形だけで決める = 損傷の列を当てる時に端末で割れない)
    internal static bool InArea(float x, float y)
    {
        if (y < _areaMinY) return false;
        foreach (var v in Kinds.Values) if (InAnyRoom(v, x, y, 0f)) return true;
        return false;
    }

    // 損傷の列の全部 (全員の端末で同じ順に・TerrainSync.AfterApply から)。開いていなければ何もしない
    internal static void Damaged(in ResolvedDamage r)
    {
        if (_phase is Phase.None || _venue?.Damaged == null) return;
        try { _venue.Damaged(r); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Annex.Damaged: {e}"); }
    }

    // 空間の中で受ける損傷の種類 (爆発・押し・火・放水)。壁を叩く物は断る (空間の壁は線で持っていない)
    internal static bool Takes(DamageKind k) => k is DamageKind.Explosion or DamageKind.Push or DamageKind.Water || k.IsFire() || (k == DamageKind.Flood && AnnexPool.On);

    private static bool InRoom(Venue v, int room, float x, float y, float margin)
    {
        var o = v.Rooms[room];
        return FxMath.Abs(x - v.X - o.x) <= v.HalfW + margin && FxMath.Abs(y - v.Y - o.y) <= v.HalfH + margin;
    }

    private static bool InAnyRoom(Venue v, float x, float y, float margin)
    {
        for (int i = 0; i < v.Rooms.Length; i++) if (InRoom(v, i, x, y, margin)) return true;
        return false;
    }

    // 部屋 room の、向き dir の口
    internal static int MouthOf(in Door d) => d.Dir + 4 * d.Alt;

    // 入り口 d がつながる口
    internal static Door Mouth(Venue v, in Door d) => Mouth(v, d.Room, MouthOf(d));

    // 部屋 room の、添字 dir の口
    internal static Door Mouth(Venue v, int room, int dir)
    {
        var m = v.Mouths[dir];
        var o = v.Rooms[room];
        m.X += o.x; m.Y += o.y;
        m.Room = (byte)room;
        return m;
    }

    internal static string Describe()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"place[{AnnexPlaces.Describe()}] water[{AnnexWater.Describe()} art {AnnexWaterArt.Describe()}] open={_open} phase={_phase} localIn={_localIn} room={LocalRoom} door={_localDoor} passes={Passes} doors={Doors.Count} pending={_placePending} melt[{ScreenMelt.Describe()}]");
        foreach (var d in Doors) sb.Append($" [{d.X:F2},{d.Y:F2} dir={d.Dir}/{d.Alt} half={d.Half:F2} room={d.Room} group={d.Group}]");
        foreach (var kv in Inside) sb.Append($" in:{kv.Key}@{kv.Value}");
        return sb.ToString();
    }

    private static string DescribeRooms()
    {
        var n = new int[_venue.Rooms.Length];
        foreach (var d in Doors) n[d.Room]++;
        return $"rooms={string.Join("/", n)}";
    }

    private static void Ensure()
    {
        if (ReferenceEquals(_match, RoleState.Match)) return;
        _match = RoleState.Match;
        var life = RoleState.Match;
        life.OnRelease(() =>
        {
            Shut(true, true);
            _match = null;
        });
        Events<MeetingStartEvent>.Subscribe(_ => Shut(true, true), life, owner: "Annex.Meeting");
    }

    // ---- 開く・閉じる (ホストが決めて全員へ) ----

    private static readonly RemoteCall<(byte kind, Door[] doors)> OpenCall = new("Annex.Open", Route.HostToAll,
        (w, v) =>
        {
            w.Write(v.kind);
            w.Write((byte)v.doors.Length);
            foreach (var d in v.doors) { w.Write(d.X); w.Write(d.Y); w.Write(d.Half); w.Write(d.Dir); w.Write(d.Room); w.Write(d.Alt); w.Write(d.Group); }
        },
        r =>
        {
            byte kind = r.ReadByte();
            int n = r.ReadByte();
            var doors = new Door[n];
            for (int i = 0; i < n; i++) doors[i] = new Door { X = r.ReadSingle(), Y = r.ReadSingle(), Half = r.ReadSingle(), Dir = r.ReadByte(), Room = r.ReadByte(), Alt = r.ReadByte(), Group = r.ReadByte() };
            return (kind, doors);
        },
        (_, v) => Raise(v.kind, v.doors));

    private static readonly RemoteCall<byte> ShutCall = new("Annex.Shut", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => { Shut(true, v == 1); if (v == 2) ReturnNow(); });

    internal static bool HostOpen(byte kind, List<Door> doors)
    {
        if (!AmongUsClient.Instance.AmHost || Busy || doors.Count == 0 || doors.Count > Prev.Length || !Kinds.ContainsKey(kind)) return false;
        var arr = doors.ToArray();
        OpenCall.Send((kind, arr));
        Raise(kind, arr);
        return true;
    }

    // 全員の端末が同じ合図 (戦いの始まりなど) から自分で開く時の口。電文は出さない
    internal static bool LocalOpen(byte kind, Door[] doors)
    {
        Raise(kind, doors);
        return _open && _venue == Kinds[kind];
    }

    // LocalOpen で開いた空間を、この端末だけですぐ片付ける (中の人は動かさない)
    internal static void LocalShut(byte kind)
    {
        if (_phase != Phase.None && Kinds.TryGetValue(kind, out var v) && _venue == v) Shut(false, true);
    }

    // instant = 絵を動かさずにすぐ片付ける (画面がすぐ別の物へ切り替わる時)
    internal static void HostShut(bool instant = false)
    {
        if (!AmongUsClient.Instance.AmHost || !_open) return;
        ShutCall.Send((byte)(instant ? 1 : 0));
        Shut(true, instant);
    }

    // 中の人をすぐ元の所へ戻し、幕だけは閉じる動きで片付ける (中の人の画面は使い手が覆っている時)
    internal static void HostShutReturning()
    {
        if (!AmongUsClient.Instance.AmHost || !_open) return;
        ShutCall.Send(2);
        Shut(true, false);
        ReturnNow();
    }

    private static void ReturnNow()
    {
        if (_phase == Phase.Closing && !_returned) BringBack(_venue);
    }

    // 少し待ってから閉じる (中で起きた事を見せ終えてから)。待つ間に会議・別の道で閉じればそのまま。
    // 閉じるのはホストだが、待つ間にホストが抜けても新しいホストが閉じられるよう、時刻は全員の端末で持つ
    private static float _shutAt = -1f;

    internal static void ShutAfter(float seconds)
    {
        if (!_open) return;
        if (_shutAt < 0f) _shutAt = Time.time + seconds;
    }

    private static void Raise(byte kind, Door[] doors)
    {
        // 空間の種類は受け手の端末でも登録されている必要がある (使い手の役職がその端末でまだ作られていなくても開けるように)
        FuneralHall.Register();
        if (!Kinds.TryGetValue(kind, out var venue) || !ShipStatus.Instance || doors.Length > Prev.Length) return;
        foreach (var d in doors)
            if (d.Dir > 3 || MouthOf(d) >= venue.Mouths.Length || d.Room >= venue.Rooms.Length || !float.IsFinite(d.X) || !float.IsFinite(d.Y) || !(d.Half > 0f && d.Half < 20f)) return;
        Shut(true, true);
        Ensure();
        _venue = venue;
        Doors.Clear();
        Doors.AddRange(doors);
        FindShipRooms();
        Inside.Clear(); Fell.Clear();
        AnnexWater.Reset();
        _open = true;
        _shutAt = -1f;
        _everOpened = true;
        SightMul = 1f;
        _localIn = false;
        _localRoom = 0;
        _floorPending = false;
        _returned = false;
        _frameFailed = false;
        _placePending = false;
        _root = FxRoot.New("MrpAnnex");
        RoleState.Match.Bind(_root);
        venue.Build?.Invoke(_root.transform, Doors);
        if (venue.Place != AnnexPlaces.None)
            foreach (var o in venue.Rooms)
                AnnexPlaces.Add(venue.Place, _root.transform, venue.OnMap != null, new Rect(venue.X + o.x - venue.HalfW, venue.Y + o.y - venue.HalfH, venue.HalfW * 2f, venue.HalfH * 2f));
        _phase = venue.OpenSeconds > 0f ? Phase.Opening : Phase.Open;
        _phaseT = Time.time;
        Show(venue, _phase == Phase.Opening ? 0f : 1f, false);
        var lp = PlayerControl.LocalPlayer;
        Vector2 foot = lp ? lp.GetTruePosition() : default;
        for (int i = 0; i < Doors.Count; i++) Prev[i] = Depth(Doors[i], foot.x, foot.y);
        Plugin.Logger.LogInfo($"[Annex] open kind={kind} doors={Doors.Count} {DescribeRooms()}");
        try { venue.Opened?.Invoke(); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Annex.Opened: {e}"); }
        foreach (var kv in Early)
            if (kv.Value.door == OwnerDoor && Time.time - kv.Value.at < EarlyKeep) Note(kv.Key, OwnerDoor, true);
        Early.Clear();
    }

    // 閉じる。back = 中の人と死体を入った入り口の内側へ戻す・instant = 絵を動かさずにすぐ片付ける
    private static void Shut(bool back, bool instant)
    {
        if (_phase == Phase.None) return;
        if (!instant && _venue.CloseSeconds > 0f)
        {
            if (_phase == Phase.Closing) return;
            // 判定は今閉じる。絵と中の人は、閉じる動きが済むまで残す
            float shown = _phase == Phase.Opening ? FxMath.Clamp01((Time.time - _phaseT) / _venue.OpenSeconds) : 1f;
            _open = false;
            _phase = Phase.Closing;
            _phaseT = Time.time - (1f - shown) * _venue.CloseSeconds;
            _returned = !back;
            Plugin.Logger.LogInfo("[Annex] closing");
            return;
        }
        Finish(back && !_returned);
    }

    private static void BringBack(Venue venue)
    {
        if (_localIn && PlayerControl.LocalPlayer) Reconcile(PlayerControl.LocalPlayer); // 閉じるのと同じ頃に外へ飛んだ人は戻さない
        _returned = true;
        if (_localIn) Return(false);
        MoveBodiesOut(venue);
    }

    private static void Finish(bool back)
    {
        _open = false;
        _shutAt = -1f;
        _phase = Phase.None;
        var venue = _venue;
        if (back) BringBack(venue);
        _localIn = false;
        _placePending = false;
        ScreenMelt.Release();
        Inside.Clear(); Fell.Clear();
        if (_root) { AnnexPlaces.Remove(_root.transform); Object.Destroy(_root); }
        _root = null;
        Doors.Clear();
        AnnexWater.Reset();
        AnnexWaterArt.Clear();
        AnnexPool.Clear();
        AnnexFire.Clear();
        Plugin.Logger.LogInfo("[Annex] shut");
        try { venue?.Closed?.Invoke(); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Annex.Closed: {e}"); }
    }

    private static void Show(Venue venue, float t, bool closing)
    {
        try { venue.Reveal?.Invoke(t, closing); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Annex.Reveal: {e}"); }
    }

    // 開く・閉じる動きを進める。偽 = 片付いた
    private static bool TickPhase()
    {
        float now = Time.time;
        if (_phase == Phase.Opening)
        {
            float t = (now - _phaseT) / _venue.OpenSeconds;
            if (t >= 1f) { t = 1f; _phase = Phase.Open; }
            Show(_venue, t, false);
        }
        else if (_phase == Phase.Closing)
        {
            float e = now - _phaseT;
            if (!_returned && _localIn && _venue.Cut && e >= _venue.CloseReturn - ShotLead) ScreenMelt.Request();
            if (!_returned && e >= _venue.CloseReturn) BringBack(_venue);
            if (e >= _venue.CloseSeconds) { Finish(!_returned); return false; }
            Show(_venue, 1f - e / _venue.CloseSeconds, true);
        }
        return true;
    }

    // ---- 通る ----

    private static readonly RemoteCall<(byte door, bool into)> PassCall = new("Annex.Pass", Route.Anyone,
        (w, v) => { w.Write(v.door); w.Write(v.into); },
        r => (r.ReadByte(), r.ReadBoolean()),
        (sender, v) => { if (sender) Note(sender.PlayerId, v.door, v.into); });

    // 誰かが倒れた (全員の端末で)
    internal static void NoteDeath(byte id)
    {
        if (_phase == Phase.None) return;
        if (Inside.TryGetValue(id, out byte door)) Fell[id] = door;
        else Fell.Remove(id);
    }

    private const float EarlyKeep = 3f;
    private static readonly Dictionary<byte, (byte door, float at)> Early = new();

    private static void Note(byte id, byte door, bool into)
    {
        if (!_open)
        {
            // 空間を各自で開き直す時 (会議の後など) は、早い人の知らせが自分の開き直しより先に届く。開いた時に数える
            if (into) Early[id] = (door, Time.time); else Early.Remove(id);
            return;
        }
        if (into) Inside[id] = door;
        else Inside.Remove(id);
        var lp = PlayerControl.LocalPlayer;
        try { _venue.Passed?.Invoke(id, door, into, lp && lp.PlayerId == id); }
        catch (System.Exception e) { Plugin.Logger.LogError($"Annex.Passed: {e}"); }
    }

    // 入り口の線からの深さ (内側が正) と、線に沿ったずれ
    private static float Depth(in Door d, float x, float y) => d.Dir switch
    {
        0 => y - d.Y,
        1 => x - d.X,
        2 => d.Y - y,
        _ => d.X - x,
    };

    private static float Along(in Door d, float x, float y) => (d.Dir & 1) == 0 ? x - d.X : y - d.Y;

    // 入り口の線から見た点の位置 (線に沿う量・入る向きへの深さ)。対の口の同じ所へ写す時に使う (越える時と同じ計算)
    internal static void LineOf(in Door d, float x, float y, out float along, out float depth)
    {
        along = Along(d, x, y);
        depth = Depth(d, x, y);
    }

    internal static Vector2 OnLine(in Door d, float along, float depth)
    {
        Point(d, along, depth, out float x, out float y);
        return FxMath.V2(x, y);
    }

    // 線に沿って along・内側へ depth の点
    private static void Point(in Door d, float along, float depth, out float x, out float y)
    {
        x = d.X; y = d.Y;
        if ((d.Dir & 1) == 0) { x += along; y += d.Dir == 0 ? depth : -depth; }
        else { y += along; x += d.Dir == 1 ? depth : -depth; }
    }

    // FixedUpdate (Teleport.Tick より前)
    internal static void Tick()
    {
        AnnexWalls.Tick();
        if (_phase == Phase.None)
        {
            if (_everOpened && ++_stranded >= StrandedEvery) { _stranded = 0; Stranded(); }
            return;
        }
        var lp = PlayerControl.LocalPlayer;
        if (!lp || MeetingHud.Instance || RewindPlayback.Active) return;
        if (_phase == Phase.Closing || FollowOff || !Haunted(lp)) Reconcile(lp); // 憑いている間の印は Follow が合わせる
        if (_shutAt >= 0f && Time.time >= _shutAt) { _shutAt = -1f; HostShut(); }
        if (_phase != Phase.Open && !TickPhase()) return;
        AnnexWater.Step(_venue, Doors, _phase == Phase.Closing, Time.fixedDeltaTime);
        Vector2 foot = lp.GetTruePosition();
        try
        {
            var eye = Eye(lp, foot);
            _venue.Frame?.Invoke(eye.x, eye.y);
            if (++_viewTick >= ViewEvery) { _viewTick = 0; _venue.View?.Invoke(eye.x, eye.y); }
        }
        catch (System.Exception e)
        {
            // 絵の側が壊れても、越える・閉じるの判定は止めない (同じ例外で毎 tick 書かない)
            if (!_frameFailed) Plugin.Logger.LogError($"Annex.Frame: {e}");
            _frameFailed = true;
        }
        if (_placePending && (ScreenMelt.Captured || Time.frameCount - _placeFrame > PlaceWaitFrames))
        {
            _placePending = false;
            Place(_placeX, _placeY);
            return;
        }
        if (_phase == Phase.Closing) return;
        if (TickFloor(lp, foot) || Follow(lp) || Impostor.RocketLauncher.Carries(lp.PlayerId)) return; // 掴まれて飛んでいる人は、運ぶ側が口を越えさせる
        // 開ききるまでは越えさせない (幕が降りる前に通った人は、そのまま本物の部屋へ入る)
        bool pass = _phase == Phase.Open;
        if (!_localIn)
        {
            if (_venue.ExitOnly) return;
            for (int i = 0; i < Doors.Count; i++)
            {
                var d = Doors[i];
                float now = Depth(d, foot.x, foot.y), was = Prev[i];
                if (pass && was < 0f && now >= 0f && was > -CrossReach && now < CrossReach && FxMath.Abs(Along(d, foot.x, foot.y)) <= d.Half + EdgeInset)
                {
                    // 移せない tick は線の手前へ押し戻す (幕の内側の本物の部屋へ素通りさせない)
                    if (!CanShift() || (_venue.WalkCut && NeedShot())) { PushBack(d, foot, now, -HoldDepth); return; }
                    Enter((byte)i, d, foot, now);
                    return;
                }
                Prev[i] = now;
            }
            return;
        }
        var v = _venue;
        // 幽霊は壁を抜けるので、外枠を出たら戻す
        if (!InRoom(v, _localRoom, foot.x, foot.y, 0f))
        {
            if (Remote.HasBudget()) Return(true);
            return;
        }
        for (int k = 0; k < v.Mouths.Length; k++)
        {
            var m = Mouth(v, _localRoom, k);
            float now = Depth(m, foot.x, foot.y), was = PrevMouth[k];
            if (was >= 0f && now < 0f && now > -CrossReach && FxMath.Abs(Along(m, foot.x, foot.y)) <= m.Half + EdgeInset)
            {
                int exit = ExitDoor(k);
                bool cut = _venue.WalkCut || exit < 0 || MouthOf(Doors[exit]) != k;
                if (!CanShift() || (cut && NeedShot())) { PushBack(m, foot, now, HoldDepth); return; }
                Leave(k, m, foot, now, exit, cut);
                return;
            }
            PrevMouth[k] = now;
        }
    }

    // 電文の予算があり、前に越えてから間が空いているか (線の上で往復されても、位置の電文を 1 人の上限より多く出さない)。
    // 画面の切り替えの最中も越えさせない (見えないまま引き返して、もう一度切り替わらない)
    private static bool CanShift() => Remote.HasBudget() && Time.time - _lastPass >= PassGap && !(_venue.Cut && ScreenMelt.Playing);

    // 画面を溶かす空間で、移る直前の画面をまだ写していない。越えた tick は写し始めて線の手前で 1 コマ待たせ、写せてから移す
    // (写し始められなかった時は待たない: 溶かさずに移る)
    private static bool NeedShot()
    {
        if (!_venue.Cut || !ScreenMelt.Available || ScreenMelt.Captured) return false;
        ScreenMelt.Request();
        return ScreenMelt.Shooting;
    }

    private static void Cut(bool into, float melt = ScreenMelt.MeltSeconds)
    {
        if (_venue == null || !_venue.Cut) return;
        if (!ScreenMelt.Play(melt)) { Plugin.Logger.LogInfo($"[Annex] cut skipped ({ScreenMelt.Describe()})"); return; }
        string snd = into ? _venue.CutIn : _venue.CutOut;
        if (snd != null) Hearing.Self(snd, 0.6f);
    }

    // 足元を線から depth の所へ戻して止める (手元だけ。位置はいつもの同期で伝わる)
    private static void PushBack(in Door d, Vector2 foot, float now, float depth)
    {
        var lp = PlayerControl.LocalPlayer;
        float back = depth - now, dx = 0f, dy = 0f;
        switch (d.Dir)
        {
            case 0: dy = back; break;
            case 1: dx = back; break;
            case 2: dy = -back; break;
            default: dx = -back; break;
        }
        var root = lp.transform.position;
        lp.transform.position = FxMath.V3(root.x + dx, root.y + dy, root.z);
        if (lp.MyPhysics && lp.MyPhysics.body) lp.MyPhysics.body.velocity = Vector2.zero;
        // 見る側で切り替える物 (幕の影) は越えた足元で先に切り替わっていることがあるので、戻した足元で合わせ直す
        // (合わせないと、移る直前に止める画面に幕の向こうの部屋が映る)
        Look(foot.x + dx, foot.y + dy);
    }

    // 見る側で切り替える物 (幕の影) を足元 (x, y) に合わせる。移った tick にすぐ合わせないと、
    // 次に View を回すまでの数 tick、影の線が前の側の向きのまま残って、移った先が影に沈む
    private static void Look(float x, float y)
    {
        _viewTick = 0;
        try { _venue.View?.Invoke(x, y); }
        catch (System.Exception e) { if (!_frameFailed) Plugin.Logger.LogError($"Annex.View: {e}"); _frameFailed = true; }
    }

    // 空間の中にいる人を地図などの船の座標で置く時の位置 = 空間へつながる入り口の部屋 (入り口の真ん中。地図に描いてある空間ならその絵の上)。
    // 空間はマップの外にあるので、そのままでは地図の印が地図の外へ出る
    internal static bool MapPoint(out Vector2 at)
    {
        at = default;
        if (!_localIn || Doors.Count == 0) return false;
        if (_venue?.OnMap != null) { at = _venue.OnMap(PlayerControl.LocalPlayer.GetTruePosition()); return true; }
        byte group = _localDoor < Doors.Count ? Doors[_localDoor].Group : Doors[0].Group;
        return DoorsMid(group, _localRoom, out at);
    }

    // 誰か (自分も) が空間の中にいれば、その人を地図に置く船の位置
    internal static bool MapPoint(byte id, out Vector2 at)
    {
        at = default;
        if (!Inside.TryGetValue(id, out byte door) || Doors.Count == 0) return false;
        if (_venue?.OnMap != null)
            foreach (var p in PlayerControl.AllPlayerControls)
                if (p && p.PlayerId == id) { at = _venue.OnMap(p.GetTruePosition()); return true; }
        var d = door < Doors.Count ? Doors[door] : Doors[0];
        return DoorsMid(d.Group, d.Room, out at);
    }

    // 空間の中の点 (死体など) を地図に置く船の位置。空間の外の点なら false
    internal static bool MapPointAt(Vector2 p, out Vector2 at)
    {
        at = default;
        if (Doors.Count == 0 || !InArea(p.x, p.y)) return false;
        int room = _venue != null ? RoomAt(_venue, p.x, p.y) : -1;
        if (room >= 0 && _venue.OnMap != null) { at = _venue.OnMap(p); return true; }
        foreach (var d in Doors)
            if (room < 0 || d.Room == room) return DoorsMid(d.Group, d.Room, out at);
        return DoorsMid(Doors[0].Group, Doors[0].Room, out at);
    }

    // 入り口ごとの、つながる船の部屋 (開いた時に決める)。地図に描いてある空間は自分の人数を持つので使わない
    private static readonly List<SystemTypes> ShipRooms = new();
    private const float RoomProbe = 0.35f;

    private static void FindShipRooms()
    {
        ShipRooms.Clear();
        if (_venue.OnMap != null) return;
        foreach (var d in Doors)
        {
            Point(d, 0f, RoomProbe, out float x, out float y);
            var room = TerrainDamage.RoomAt(FxMath.V2(x, y));
            ShipRooms.Add(room ? room.RoomId : AnnexPlaces.None);
        }
    }

    internal static bool CountsInRooms => _phase != Phase.None && ShipRooms.Count > 0;

    // 空間の中の点にいる人・死体を、船のどの部屋の人数に数えるか (入った入り口の部屋・置かれた人はその会場へつながる部屋)
    internal static bool RoomOf(byte id, Vector2 p, out SystemTypes room, bool body = false)
    {
        room = AnnexPlaces.None;
        int hall = CountsInRooms ? RoomAt(_venue, p.x, p.y) : -1;
        if (hall < 0) return false;
        int group = (body ? Fell : Inside).TryGetValue(id, out byte door) && door < Doors.Count ? Doors[door].Group : -1;
        for (int pass = group < 0 ? 1 : 0; pass < 2; pass++)
            for (int i = 0; i < ShipRooms.Count; i++)
            {
                if (ShipRooms[i] == AnnexPlaces.None || (pass == 0 ? Doors[i].Group != group : Doors[i].Room != hall)) continue;
                room = ShipRooms[i];
                return true;
            }
        return false;
    }

    private static bool DoorsMid(byte group, int room, out Vector2 at)
    {
        at = default;
        float sx = 0f, sy = 0f;
        int n = 0;
        foreach (var d in Doors)
        {
            if (d.Group != group || d.Room != room) continue;
            sx += d.X; sy += d.Y; n++;
        }
        if (n == 0) return false;
        at = FxMath.V2(sx / n, sy / n);
        return true;
    }

    // 屋外の部屋の縁は曲がっていて、入り口の線の上でも岩や壁の中のことがある。その時は線の同じ側で、線に沿って近い順に歩ける所へずらす
    private static bool Clear(in Door d, ref float x, ref float y)
    {
        if (!SolidMap.Valid || StandSpot.Open(FxMath.V2(x, y), ClearBody)) return false;
        float along = Along(d, x, y), depth = Depth(d, x, y), side = depth < 0f ? -1f : 1f;
        for (int deep = 0; deep < 4; deep++)
            for (float o = 0f; o <= d.Half * 2f; o += ClearStep)
                for (int s = -1; s <= 1; s += 2)
                {
                    float a = along + o * s;
                    if (a < -d.Half || a > d.Half) continue;
                    Point(d, a, depth + side * deep * ClearDeep, out float tx, out float ty);
                    if (!StandSpot.Open(FxMath.V2(tx, ty))) continue;
                    x = tx; y = ty;
                    return true;
                }
        return false;
    }

    private static void Enter(byte index, in Door d, Vector2 foot, float depth)
    {
        _lastPass = Time.time;
        var m = Mouth(_venue, d);
        float along = FxMath.Clamp(Along(d, foot.x, foot.y), -(m.Half - EdgeInset), m.Half - EdgeInset);
        Point(m, along, depth, out float tx, out float ty);
        _backX = foot.x; _backY = foot.y;
        _localIn = true;
        _localDoor = index;
        _localRoom = d.Room;
        Shift(foot, tx, ty);
        if (_venue.WalkCut) Cut(true);
        Look(tx, ty);
        for (int k = 0; k < _venue.Mouths.Length; k++) PrevMouth[k] = Depth(Mouth(_venue, _localRoom, k), tx, ty);
        Announce(index, true);
        Passes++;
    }

    // 口 mouth から出る時の入り口: 同じ向きの入り口へ出る。入った入り口がその向きならそこ、無ければ入った入り口 (無ければ -1)。
    // 別の組の入り口 (離れた部屋) へは出さない
    private static int ExitDoor(int mouth)
    {
        int index = -1;
        byte group = _localDoor < Doors.Count ? Doors[_localDoor].Group : (byte)0;
        if (_localDoor < Doors.Count && MouthOf(Doors[_localDoor]) == mouth) index = _localDoor;
        else
            for (int i = 0; i < Doors.Count; i++)
                if (MouthOf(Doors[i]) == mouth && Doors[i].Group == group && Doors[i].Room == _localRoom) { index = i; break; }
        if (index < 0 && _localDoor < Doors.Count) index = _localDoor;
        return index;
    }

    // cut = 画面を溶かして移す (向きの違う入り口へ出る時は歩きがつながらないので、WalkCut でなくても溶かす)
    private static void Leave(int mouth, in Door m, Vector2 foot, float depth, int index, bool cut)
    {
        if (index < 0) { Return(true); return; }
        _lastPass = Time.time;
        var d = Doors[index];
        float tx, ty;
        if (MouthOf(d) == mouth)
        {
            float along = FxMath.Clamp(Along(m, foot.x, foot.y), -(d.Half - EdgeInset), d.Half - EdgeInset);
            Point(d, along, depth, out tx, out ty);
        }
        else Point(d, 0f, -OutStep, out tx, out ty);
        float ox = tx, oy = ty;
        // 大きくずれた時は歩きがつながらないので、画面を切り替える
        if (Clear(d, ref tx, ref ty) && (tx - ox) * (tx - ox) + (ty - oy) * (ty - oy) > 0.25f) cut = true;
        _localIn = false;
        Shift(foot, tx, ty);
        if (cut) Cut(false);
        Look(tx, ty);
        for (int i = 0; i < Doors.Count; i++) Prev[i] = Depth(Doors[i], tx, ty);
        Announce((byte)index, false); // 出た入り口の番号 (受け手は出たことだけを見る)
        Passes++;
    }

    // 入り口を通らずに中へ置く (使い手が運ぶ人。閉じると元の所へ戻る)。
    // 画面を溶かす空間では、今の画面を写せてから置く (開いた tick に呼ばれると、まだ写していない)
    internal static void LocalPlace(float x, float y)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!_open || !lp || _localIn) return;
        if (NeedShot())
        {
            _placePending = true;
            _placeX = x; _placeY = y;
            _placeFrame = Time.frameCount;
            return;
        }
        Place(x, y);
    }

    private static void Place(float x, float y)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!_open || !lp || _localIn) return;
        Vector2 foot = lp.GetTruePosition();
        _backX = foot.x; _backY = foot.y;
        _localIn = true;
        _localDoor = OwnerDoor;
        _localRoom = 0;
        Shift(foot, x, y);
        SnapCamera();
        Cut(true);
        for (int k = 0; k < _venue.Mouths.Length; k++) PrevMouth[k] = Depth(Mouth(_venue, 0, k), x, y);
        Announce(OwnerDoor, true);
    }

    // 使い手が決めた所から外へ出す (口の線を越えるのを待たない)
    internal static void LocalLeave()
    {
        if (!_open || !_localIn) return;
        _lastPass = Time.time;
        Return(true);
        Passes++;
    }

    // 外へ戻す。outside = 入り口の外 (自分で出た時)・偽 = 入り口の内側 (閉じた時)
    private static void Return(bool outside)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp) { _localIn = false; return; }
        float tx = _backX, ty = _backY;
        int door = _localDoor < Doors.Count ? _localDoor : _venue.OwnerExit && Doors.Count > 0 ? 0 : -1;
        if (_venue.OwnerExit) outside = true;
        if (door >= 0)
        {
            var d = Doors[door];
            // 同じ入り口へ何人も戻るので、番号で横にずらす
            float spread = FxMath.Clamp(((lp.PlayerId % 5) - 2) * 0.3f, -(d.Half - EdgeInset), d.Half - EdgeInset);
            Point(d, spread, outside ? -_venue.ExitStep : BackStep, out tx, out ty);
            Clear(d, ref tx, ref ty);
        }
        _localIn = false;
        Shift(lp.GetTruePosition(), tx, ty);
        SnapCamera();
        Cut(false, outside ? ScreenMelt.MeltSeconds : ReturnMelt);
        for (int i = 0; i < Doors.Count; i++) Prev[i] = Depth(Doors[i], tx, ty);
        if (_open) Announce(_localDoor, false);
    }

    private static void Announce(byte door, bool into)
    {
        var lp = PlayerControl.LocalPlayer;
        Note(lp.PlayerId, door, into);
        if (AmongUsClient.Instance.NetworkMode != NetworkModes.FreePlay) PassCall.Send((door, into));
    }

    // 足元を (tx, ty) へ。体とカメラを同じだけずらす
    private static void Shift(Vector2 foot, float tx, float ty)
    {
        var lp = PlayerControl.LocalPlayer;
        var root = lp.transform.position;
        float dx = tx - foot.x, dy = ty - foot.y;
        Teleport.Self(FxMath.V2(root.x + dx, root.y + dy));
        var hud = Vanilla.Hud;
        if (hud && hud.PlayerCam)
        {
            // 本編のカメラは自分の持つ中心 (centerPosition) を相手へ寄せて、そこから置き場所を決める。中心ごとずらさないと元の所から流れてくる
            var cam = hud.PlayerCam;
            var center = cam.centerPosition;
            cam.centerPosition = FxMath.V2(center.x + dx, center.y + dy);
            var ct = cam.transform;
            var cp = ct.position;
            ct.position = FxMath.V3(cp.x + dx, cp.y + dy, cp.z);
        }
    }

    private static void SnapCamera()
    {
        var hud = Vanilla.Hud;
        if (hud && hud.PlayerCam) hud.PlayerCam.SnapToTarget();
    }

    // 「中にいる」の印と、実際の位置を合わせる。能力・棺・生き返りなどは印を知らずに位置だけを動かすので、ここでまとめて見る。
    //   外へ飛んだ: 外枠から一気に離れている (歩き・幽霊の飛行は 1 tick でここまで離れない)。引き戻さずに印だけを下ろす
    //   中へ運ばれた: 掴まれて幕をくぐった人など。中の人として扱い、口から出られるようにし、閉じる時も戻す
    private const float JumpGap = 4f;

    private static void Reconcile(PlayerControl lp)
    {
        if (_placePending || _returned) return;
        Vector2 foot = lp.GetTruePosition();
        if (_localIn)
        {
            if (InAnyRoom(_venue, foot.x, foot.y, JumpGap)) return;
            _localIn = false;
            _lastPass = Time.time;
            for (int i = 0; i < Doors.Count; i++) Prev[i] = Depth(Doors[i], foot.x, foot.y);
            SnapCamera();
            Look(foot.x, foot.y);
            if (_open) Announce(_localDoor, false);
            Plugin.Logger.LogInfo("[Annex] jumped out");
            return;
        }
        if (lp.Data == null) return; // 壁を抜けて外から来た幽霊も中の人として扱う (口から元のマップへ出られる)
        int room = RoomAt(_venue, foot.x, foot.y);
        if (room < 0) return;
        int door = Doors.FindIndex(d => d.Room == room);
        if (door < 0) return;
        _localIn = true;
        _localRoom = room;
        _localDoor = (byte)door;
        _lastPass = Time.time;
        _backX = Doors[door].X; _backY = Doors[door].Y;
        for (int k = 0; k < _venue.Mouths.Length; k++) PrevMouth[k] = Depth(Mouth(_venue, room, k), foot.x, foot.y);
        SnapCamera();
        Look(foot.x, foot.y);
        if (_open) Announce(_localDoor, true);
        Plugin.Logger.LogInfo("[Annex] carried in");
    }

    // 閉じた後も空間の辺りに残っていたら (時戻しなど別の道で運ばれた)、入る前の所へ戻す
    private static void Stranded()
    {
        var lp = PlayerControl.LocalPlayer;
        if (_venue == null || !lp || !ShipStatus.Instance || MeetingHud.Instance || RewindPlayback.Active) return;
        Vector2 foot = lp.GetTruePosition();
        if (!InAnyRoom(_venue, foot.x, foot.y, 4f)) return;
        if (!Remote.HasBudget()) return;
        Shift(foot, _backX, _backY);
        SnapCamera();
    }

    // 中に残った死体を、その人が入った入り口の内側 (人を外へ出す空間では外側) へ出す (全員の端末で同じ所)
    private static void MoveBodiesOut(Venue v)
    {
        if (v == null || Doors.Count == 0) return;
        foreach (var body in Object.FindObjectsOfType<DeadBody>())
        {
            if (!body) continue;
            var p = body.transform.position;
            if (!InAnyRoom(v, p.x, p.y, 0f)) continue;
            byte id = body.ParentId;
            var d = Fell.TryGetValue(id, out byte door) && door < Doors.Count ? Doors[door] : Doors[0];
            float spread = FxMath.Clamp(((id % 5) - 2) * 0.3f, -(d.Half - EdgeInset), d.Half - EdgeInset);
            Point(d, spread, v.OwnerExit ? -v.ExitStep : BackStep + 0.3f, out float tx, out float ty);
            Clear(d, ref tx, ref ty);
            body.transform.position = FxMath.V3(tx, ty, ty / 1000f);
        }
    }

    // ---- 部屋の入り口を割り出す ----

    private const float Cell = 0.25f;
    private const float MinDoorWidth = 0.6f;
    private static readonly List<(float x, float y, byte dir)> Edge = new();
    private static readonly List<int> Group = new();

    private static readonly System.Comparison<int> ByX = (a, b) => Edge[a].x.CompareTo(Edge[b].x), ByY = (a, b) => Edge[a].y.CompareTo(Edge[b].y);
    private const int TableLayer = 1 << 12; // 机・緊急ボタンの台 (ShipAndObjectsMask に入っていない)
    private const float BodyFit = 0.2f, BodyReach = 0.25f; // 体の大きさと、線の手前と奥で体が収まるかを見る所

    // 縁のその点を、体ごと越えられるか。歩ける所の地図は壁の線しか知らず、柵の内側や岩の絵の中にも床が残るので、当たり判定で確かめる
    private static bool Crossable((float x, float y, byte dir) e)
    {
        bool flat = (e.dir & 1) == 0;
        for (int k = -1; k <= 1; k++)
            if (!Fits(FxMath.V2(flat ? e.x : e.x + k * BodyReach, flat ? e.y + k * BodyReach : e.y))) return false;
        return true;
    }

    // 閉じた扉は開く物なので、塞がっているうちに入れない
    private static bool Fits(Vector2 at)
    {
        foreach (var c in Physics2D.OverlapCircleAll(at, BodyFit, Constants.ShipAndObjectsMask | TableLayer))
            if (c && !c.isTrigger && !c.GetComponentInParent<OpenableDoor>()) return false;
        return true;
    }

    // 部屋の範囲の縁のうち、歩いて越えられる所をまとめて入り口にする (Dir = 部屋へ入る向き)
    internal static void FindDoors(PlainShipRoom room, List<Door> into)
    {
        into.Clear();
        if (!room || !room.roomArea || !SolidMap.Ensure()) return;
        var area = room.roomArea;
        var b = area.bounds;
        float x0 = FxMath.Floor((b.min.x - 0.5f) / Cell) * Cell + Cell * 0.5f, y0 = FxMath.Floor((b.min.y - 0.5f) / Cell) * Cell + Cell * 0.5f;
        int w = (int)((b.max.x + 0.5f - x0) / Cell) + 1, h = (int)((b.max.y + 0.5f - y0) / Cell) + 1;
        // 0 = 歩けない・1 = 部屋の中の床・2 = 部屋の外の床
        var kind = new byte[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float x = x0 + i * Cell, y = y0 + j * Cell;
                if (SolidMap.Solid(x, y)) continue;
                kind[j * w + i] = area.OverlapPoint(FxMath.V2(x, y)) ? (byte)1 : (byte)2;
            }
        Edge.Clear();
        for (int j = 1; j < h - 1; j++)
            for (int i = 1; i < w - 1; i++)
            {
                if (kind[j * w + i] != 2) continue;
                float x = x0 + i * Cell, y = y0 + j * Cell;
                // 外の床の升から見て、隣が中の床ならそこが境
                if (kind[(j + 1) * w + i] == 1) Edge.Add((x, y + Cell * 0.5f, 0));
                if (kind[j * w + i + 1] == 1) Edge.Add((x + Cell * 0.5f, y, 1));
                if (kind[(j - 1) * w + i] == 1) Edge.Add((x, y - Cell * 0.5f, 2));
                if (kind[j * w + i - 1] == 1) Edge.Add((x - Cell * 0.5f, y, 3));
            }
        // 同じ向きで、線に沿って隣り合う境を 1 つの入り口にまとめる
        var used = new bool[Edge.Count];
        for (int s = 0; s < Edge.Count; s++)
        {
            if (used[s]) continue;
            Group.Clear();
            Group.Add(s);
            used[s] = true;
            for (int g = 0; g < Group.Count; g++)
            {
                var a = Edge[Group[g]];
                for (int t = 0; t < Edge.Count; t++)
                {
                    if (used[t] || Edge[t].dir != a.dir) continue;
                    float dx = FxMath.Abs(Edge[t].x - a.x), dy = FxMath.Abs(Edge[t].y - a.y);
                    bool horizontal = (a.dir & 1) == 0;
                    if (horizontal ? dx <= Cell * 1.01f && dy <= Cell * 2.01f : dy <= Cell * 1.01f && dx <= Cell * 2.01f)
                    {
                        used[t] = true;
                        Group.Add(t);
                    }
                }
            }
            float minA = float.MaxValue, maxA = float.MinValue, sumN = 0f;
            int count = 0;
            byte dir = Edge[s].dir;
            // 入り口は、体の通る所とその両隣 (壁際の升は体が壁に掛かる) まで。通る所が無ければ入り口ではない
            // 当たり判定は重いので、両端から内側へ最初に通れる所だけを探す
            Group.Sort((dir & 1) == 0 ? ByX : ByY);
            int first = 0, last = Group.Count - 1;
            while (first <= last && !Crossable(Edge[Group[first]])) first++;
            if (first > last) continue;
            while (last > first && !Crossable(Edge[Group[last]])) last--;
            float passA = (dir & 1) == 0 ? Edge[Group[first]].x : Edge[Group[first]].y;
            float passB = (dir & 1) == 0 ? Edge[Group[last]].x : Edge[Group[last]].y;
            foreach (int g in Group)
            {
                var e = Edge[g];
                float at = (dir & 1) == 0 ? e.x : e.y;
                if (at < passA - Cell * 1.01f || at > passB + Cell * 1.01f) continue;
                float al = (dir & 1) == 0 ? e.x : e.y, nm = (dir & 1) == 0 ? e.y : e.x;
                if (al < minA) minA = al;
                if (al > maxA) maxA = al;
                sumN += nm;
                count++;
            }
            float width = maxA - minA + Cell;
            if (width < MinDoorWidth) continue;
            float mid = (minA + maxA) * 0.5f, line = sumN / count;
            into.Add((dir & 1) == 0
                ? new Door { X = mid, Y = line, Half = width * 0.5f, Dir = dir }
                : new Door { X = line, Y = mid, Half = width * 0.5f, Dir = dir });
        }
    }
}

// 地図: 空間の中にいる間、自分の印と追跡者の点を空間へつながる部屋 (地図に描いてある空間ならその絵の上) に置く (本編は毎 tick 足元の位置から置き直す)
[HarmonyLib.HarmonyPatch(typeof(MapBehaviour), nameof(MapBehaviour.FixedUpdate))]
internal static class AnnexMapPatch
{
    public static void Postfix(MapBehaviour __instance)
    {
        if (!Annex.Busy || __instance is null || !ShipStatus.Instance) return;
        var ship = ShipStatus.Instance;
        float scale = ship.MapScale > 0f ? ship.MapScale : 1f;
        float sign = ship.transform.localScale.x < 0f ? -1f : 1f;   // 反転マップは x を返す
        if (Annex.LocalInside && __instance.HerePoint && Annex.MapPoint(out var at)) Put(__instance.HerePoint.transform, at, scale, sign);
        // 本編の追跡者が追っている人の点 (本編が毎 tick その人の位置から置き直す)
        var dot = __instance.TrackedHerePoint;
        if (!dot || !dot.gameObject.activeSelf) return;
        var tr = dot.transform;
        var p = tr.localPosition;
        if (Annex.MapPointAt(FxMath.V2(p.x * scale * sign, p.y * scale), out at)) Put(tr, at, scale, sign);
    }

    private static void Put(Transform t, Vector2 at, float scale, float sign) =>
        t.localPosition = FxMath.V3(at.x / (scale * sign), at.y / scale, t.localPosition.z);
}

// 会議の間の地図は、本編が会議の始まりに覚えた「それまでいた所」に印を置く。空間の中にいた人はその場所の地図の点へ直して覚えさせる
[HarmonyLib.HarmonyPatch(typeof(MapBehaviour), nameof(MapBehaviour.SetPreMeetingPosition))]
internal static class AnnexPreMeetingPatch
{
    public static void Prefix(ref Vector3 preMeetingPosition)
    {
        if (Annex.MapPointAt(FxMath.V2(preMeetingPosition.x, preMeetingPosition.y), out var at)) preMeetingPosition = FxMath.V3(at.x, at.y, preMeetingPosition.z);
    }
}
