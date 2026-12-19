using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// スケルド以外のマップで化物と戦う間だけ、試合の船を本物のスケルドへ替える。
// - ホストが「替える」を配ってから、本編のスケルドの船 (ShipPrefabs[0]) を作って全員へ配る (AmongUsClient.Spawn)。
//   客は船の番号 (SpawnId) から同じ船を読み込み、本編の「今の船」(ShipStatus.Instance) は全員の端末で新しい船に替わる。
//   通気口・タスクの台・サボタージュ・地図・ドア・地形は、本編のスケルドのまま動く。
// - 元の船は消さずに隠す (SetActive(false))。同じ所 (0,0) に重なるので、隠さないと両方の壁が重なる。
// - 戻す時は、ホストが「戻す」を配ってから替えた船を消す (Despawn)。全員が元の船を起こして「今の船」を元に戻す。
// - 試合の見張り (GameClock) は替えている間も元の船を試合の船として見る (役職・演出・戦いの寿命を切らない)。
// - 深淵のいる試合が始まったら、スケルドの船を裏で読み込んでおく (戦いの時に読むと 0.5 秒ほど止まる)。
internal static class ShipSwap
{
    private const int SkeldMap = 0;
    private const float BodyLift = 0.3636f; // 体の根は足元よりこれだけ上

    private static AsyncOperationHandle<GameObject> _op;
    private static bool _loading;

    private static ShipStatus _home;     // 元の船 (隠している間)
    private static ShipStatus _swapped;  // 替えた船
    private static bool _pending;        // 「替える」を受けて、船が届くのを待っている
    private static int _swaps;           // 替えた・戻した回数 (地形の作り直しの鍵)
    private static ShipStatus _restore;  // 戻した元の船 (替えた船が消える時に本編が「今の船」を空にしたら戻し直す)
    private static float _restoreUntil;

    private static Vector3 _home3;       // 自分の元の所 (体の根)
    private static bool _away;
    private static readonly Dictionary<byte, Vector3> BotHome = new();
    private static Vector2 _spawnFoot;   // 替えた船の湧く所 (足元)
    private static float _spawnRadius = 1.55f;

    // 船を替えている (「替える」を受けてから「戻す」まで)
    internal static bool Active => _home != null;
    // 替えている間の元の船 (試合の船)。替えていなければ null
    internal static ShipStatus Home => _home;
    internal static int Swaps => _swaps;
    internal static bool Away => _away;

    // スケルドでは替えない (本編の反転したスケルドは部屋の座標が違うので、本物のスケルドへ替える)
    internal static bool Needed => Rules.MapRules.MapId != SkeldMap;

    // ---- 電文 ----
    // 元の船の番号を載せる (客の端末で替えた船が先に届いても、元の船を取り違えない)
    private static readonly RemoteCall<uint> BeginCall = new("Swap.Begin", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadUInt32(), (_, v) => OnBegin(v));
    private static readonly RemoteCall<byte> EndCall = new("Swap.End", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadByte(), (_, v) => OnEnd());

    private static int _matchGen = -1;

    // FixedUpdate (RulesHooks.Tick): 深淵のいる試合ならスケルドを裏で読み込む・替えた船が届いたら元の船を隠す・試合が終わったら手放す
    internal static void Tick()
    {
        // 試合が替わったら前の試合の替えた状態は捨てる
        if (_matchGen != Terrain.GameClock.ShipGen)
        {
            _matchGen = Terrain.GameClock.ShipGen;
            _pending = false;
            _moveWhenArrived = false;
            _returnWhenEnded = false;
            _away = false;
            BotHome.Clear();
            Staged.Clear();
        }
        if (_pending) Arrive();
        if (_restore && Time.time < _restoreUntil)
        {
            if (!ShipStatus.Instance) ShipStatus.Instance = _restore;
        }
        else _restore = null;
        if (!ShipStatus.Instance && !_home)
        {
            if (_loading) Release();
            return;
        }
        if (_loading || !Needed || !Roles.Impostor.Abyss.AnyInMatch) return;
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        if (prefabs == null || prefabs.Count <= SkeldMap) return;
        _op = prefabs[SkeldMap].LoadAssetAsync<GameObject>();
        _loading = true;
        Plugin.Logger.LogInfo("[ShipSwap] loading the Skeld for the battle");
    }

    // ホスト: 試合の船をスケルドへ替える。替えた (または替える必要が無い) なら真
    internal static bool HostBegin()
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || !Needed) return true;
        if (Active) return true;
        var prefabs = c.ShipPrefabs;
        if (prefabs == null || prefabs.Count <= SkeldMap || !ShipStatus.Instance) return false;
        if (!_loading)
        {
            _op = prefabs[SkeldMap].LoadAssetAsync<GameObject>();
            _loading = true;
        }
        var src = _op.IsDone ? _op.Result : _op.WaitForCompletion();
        if (!src) return false;
        uint homeNet = ShipStatus.Instance.NetId;
        BeginCall.Send(homeNet);
        OnBegin(homeNet);
        var ship = Object.Instantiate(src).GetComponent<ShipStatus>();
        c.Spawn(ship, -2, InnerNet.SpawnFlags.None);
        Arrive();
        return true;
    }

    // 全員: 「替える」を受けた。元の船 (番号で探す) を覚え、次に届く船を待つ
    private static void OnBegin(uint homeNet)
    {
        if (Active) return;
        _home = null;
        foreach (var ss in Object.FindObjectsOfType<ShipStatus>(true))
            if (ss && ss.NetId == homeNet) { _home = ss; break; }
        if (!_home) _home = ShipStatus.Instance;
        if (!_home) return;
        _pending = true;
        _swaps++;
        Terrain.GameClock.HoldShip(_home);
        Plugin.Logger.LogInfo($"[ShipSwap] begin home={(_home ? _home.name : "-")}");
    }

    // 替えた船が届いたか (本編の「今の船」が元の船でなくなった)
    private static void Arrive()
    {
        var now = ShipStatus.Instance;
        if (!_pending || !now || !_home || now.Pointer == _home.Pointer) return;
        _pending = false;
        _swapped = now;
        Unlight(_home);
        _home.gameObject.SetActive(false);
        _spawnFoot = now.InitialSpawnCenter;
        _spawnRadius = now.SpawnRadius > 0f ? now.SpawnRadius : 1.55f;
        _swaps++;
        Terrain.GameClock.Tick(); // 絵の根 (FxRoot) を替えた船の下に作らせる
        StageCaskets();
        Plugin.Logger.LogInfo($"[ShipSwap] arrived {now.name} net={now.NetId}");
        // 届く前に始まった戦いの移動 (届いてから運ぶ)
        if (_moveWhenArrived) MoveIn();
    }

    // ホスト: 元の船へ戻す
    internal static void HostEnd()
    {
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost || !Active) return;
        var swapped = _swapped;
        EndCall.Send(0);
        OnEnd();
        if (swapped)
        {
            c.Despawn(swapped);
            Object.Destroy(swapped.gameObject);
        }
    }

    // 全員: 「戻す」を受けた。元の船を起こし、「今の船」を戻す (替えた船はホストの Despawn で消える)
    private static void OnEnd()
    {
        if (!Active) return;
        var home = _home;
        if (_swapped)
        {
            Unlight(_swapped);
            _swapped.gameObject.SetActive(false);
        }
        if (home)
        {
            home.gameObject.SetActive(true);
            ShipStatus.Instance = home;
            _restore = home;
            _restoreUntil = Time.time + 5f;
        }
        _home = null;
        _swapped = null;
        _pending = false;
        _moveWhenArrived = false;
        _swaps++;
        Terrain.GameClock.HoldShip(null);
        Terrain.GameClock.Tick();
        UnstageCaskets();
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) SiteRoots.HostRebind();
        // 映像が先に終わって「戻す」を待っていた客は、船が戻ってから元の所へ
        if (_returnWhenEnded) { _returnWhenEnded = false; GoBack(); }
        Plugin.Logger.LogInfo("[ShipSwap] end");
    }

    // 隠す船の通気口の光を消す (本編は近くの通気口を光らせたまま覚えていて、隠した後も毎フレーム光らせようとして落ちる)
    private static void Unlight(ShipStatus ship)
    {
        if (!ship || ship.AllVents == null) return;
        foreach (var v in ship.AllVents) if (v) v.SetOutline(false, false);
    }

    // ---- 戦いの間の居場所 ----

    private static byte _abyss;
    private static Vector2 _husk;
    private static bool _moveWhenArrived;

    // 戦いが始まった (全員の端末で)。自分の元の所を控えてスケルドの食堂へ移る。深淵は抜け殻の所 (husk = 足元) へ
    internal static void OnBattleStart(byte abyss, Vector2 husk)
    {
        if (!Needed) return;
        _abyss = abyss;
        _husk = husk;
        var lp = PlayerControl.LocalPlayer;
        if (lp && !_away)
        {
            _home3 = lp.transform.position;
            _away = true;
        }
        // ホストが動かすダミーの元の所は全員が控える (戦いの途中でホストが替わっても、新しいホストが戻せる)
        BotHome.Clear();
        foreach (var p in PlayerControl.AllPlayerControls)
            if (p && p.isDummy) BotHome[p.PlayerId] = p.transform.position;
        if (_swapped) MoveIn();
        else _moveWhenArrived = true;
    }

    private static void MoveIn()
    {
        _moveWhenArrived = false;
        var lp = PlayerControl.LocalPlayer;
        if (lp && _away) Teleport.Self((lp.PlayerId == _abyss ? _husk : SpawnFoot(lp.PlayerId)) + new Vector2(0f, BodyLift));
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return;
        foreach (var kv in BotHome)
        {
            var p = PortKit.ById(kv.Key);
            if (p) p.NetTransform.RpcSnapTo((kv.Key == _abyss ? _husk : SpawnFoot(kv.Key)) + new Vector2(0f, BodyLift));
        }
    }

    // 食堂の湧く所の輪 (本編の湧き方と同じく、番号で輪の上に並べる)
    private static Vector2 SpawnFoot(byte id)
    {
        float a = id / 15f * Mathf.PI * 2f;
        return _spawnFoot + new Vector2(FxMath.Cos(a), FxMath.Sin(a)) * _spawnRadius;
    }

    // 戦いが終わって元のマップへ戻る (全員の端末で)。ホストは船を戻してから、全員が元の所へ (塞がれていればそばの歩ける所へ)。
    // 客は「戻す」が届いて船が戻ってから動く (退く映像がホストより先に終わった客が、スケルドの中を元のマップの座標で歩かない)
    internal static void ReturnHome()
    {
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostEnd();
        if (Active) { _returnWhenEnded = true; return; }
        GoBack();
    }

    private static bool _returnWhenEnded;

    // 戦いの間に元のマップの所へ立たせ直された (棺から戻った囚われの人)。元の所へ運び直さない
    internal static void Placed() => _away = false;

    private static void GoBack()
    {
        if (!_away) return;
        _away = false;
        var lp = PlayerControl.LocalPlayer;
        if (lp) Teleport.Self(_home3);
        var c = AmongUsClient.Instance;
        if (c && c.AmHost)
            foreach (var kv in BotHome)
            {
                var p = PortKit.ById(kv.Key);
                if (p) p.NetTransform.RpcSnapTo(kv.Value);
            }
        BotHome.Clear();
    }

    // ---- 棺 (囚われの人の場) ----
    // 戦いの間は、元のマップの棺を囚われの人ごとスケルドの部屋へ運ぶ。置き場は表から、囚われた人の番号の小さい順に
    // (戦いの途中で明かされた場は明かされた順に) 選ぶ。どちらの順も全員の端末で同じ
    // 反転していないスケルドの座標 (反転して出た時は x を裏返す)。どこも部屋の中の開けた床 (12-19 実機の歩ける所の地図で確かめた)
    private static readonly Vector2[] CasketSpots =
    {
        new(-8.1f, -3.65f),  // 医務室
        new(-4.2f, -11.0f),  // 倉庫
        new(-7.5f, -9.0f),   // 電気室
        new(4.6f, -10.0f),   // 管理室
        new(-13.3f, -4.4f),  // セキュリティ
        new(9.5f, -12.7f),   // シールド
        new(9.6f, 2.4f),     // 武器庫
        new(4.1f, -15.9f),   // 通信室
        new(5.9f, -3.4f),    // 酸素
    };
    private static float _flipX = 1f;
    private static readonly Dictionary<byte, Vector2> Staged = new();
    private static readonly List<(byte id, Vector2 at)> SiteBuf = new();

    // その場の今の置き場 (船を替えていなければ元の所)
    internal static Vector2 Site(byte id, Vector2 home)
    {
        if (!_swapped) return home;
        if (Staged.TryGetValue(id, out var at)) return at;
        at = CasketSpots[Staged.Count % CasketSpots.Length];
        foreach (var spot in CasketSpots)
            if (!Staged.ContainsValue(new Vector2(spot.x * _flipX, spot.y))) { at = spot; break; }
        at.x *= _flipX;
        Staged[id] = at;
        return at;
    }

    private static void StageCaskets()
    {
        Staged.Clear();
        // 反転したスケルドは操縦室が左にある (部屋の範囲は本編の値なので全員の端末で同じ)
        var nav = StageRoom(SystemTypes.Nav);
        _flipX = nav && nav.roomArea.bounds.center.x < 0f ? -1f : 1f;
        Captive.HomeSites(SiteBuf);
        SiteBuf.Sort((a, b) => a.id.CompareTo(b.id));
        foreach (var (id, home) in SiteBuf)
        {
            var at = Site(id, home);
            CoffinArt.Move(id, at);
            Plugin.Logger.LogInfo($"[ShipSwap] casket {id} {home.x:0.##},{home.y:0.##} -> {at.x:0.##},{at.y:0.##} flip={_flipX}");
        }
    }

    private static void UnstageCaskets()
    {
        Staged.Clear();
        Captive.HomeSites(SiteBuf);
        foreach (var (id, home) in SiteBuf) CoffinArt.Move(id, home);
    }

    // ---- 部屋 (戦いの部品が引く) ----

    private static int _roomsKey = int.MinValue;
    private static readonly List<PlainShipRoom> Rooms = new();

    // 今の船の部屋 (替えている間はスケルドの部屋)。毎フレーム呼ばれるので、船の世代と替えた回数で読み直す
    internal static List<PlainShipRoom> StageRooms
    {
        get
        {
            int key = (Terrain.GameClock.ShipGen << 12) ^ _swaps;
            if (key != _roomsKey)
            {
                _roomsKey = key;
                Rooms.Clear();
                var ship = ShipStatus.Instance;
                if (ship) foreach (var r in ship.AllRooms) if (r) Rooms.Add(r);
            }
            return Rooms;
        }
    }

    internal static int StageKey => (Terrain.GameClock.ShipGen << 12) ^ _swaps;

    internal static PlainShipRoom StageRoom(SystemTypes room)
    {
        foreach (var r in StageRooms) if (r && r.RoomId == room && r.roomArea) return r;
        return null;
    }

    private static void Release()
    {
        _loading = false;
        _away = false;
        BotHome.Clear();
        _home = null;
        _swapped = null;
        _pending = false;
        _moveWhenArrived = false;
        Terrain.GameClock.HoldShip(null);
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        if (prefabs != null && prefabs.Count > SkeldMap && prefabs[SkeldMap].IsValid()) prefabs[SkeldMap].ReleaseAsset();
        Plugin.Logger.LogInfo("[ShipSwap] released the Skeld");
    }
}
