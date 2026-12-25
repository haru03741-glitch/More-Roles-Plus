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
    private static ShipStatus _ambientShip; // 環境音を鳴らし直す船
    private static float _ambientAt;
    private static ShipStatus _restore;  // 戻した元の船 (替えた船が消える時に本編が「今の船」を空にしたら戻し直す)
    private static float _restoreUntil;

    private static Vector3 _home3;       // 自分の元の所 (体の根)
    private static bool _away;
    private static readonly Dictionary<byte, Vector3> BotHome = new();
    private static Vector2 _spawnFoot;   // 替えた船の湧く所 (足元)
    private static float _spawnRadius = 1.55f;

    // 船を替えている (「替える」を受けてから「戻す」まで)
    internal static bool Active => _home != null;
    // 替えた船が届いていて、今の船がスケルド
    internal static bool Swapped => _home != null && _swapped;
    // 替えている間の元の船 (試合の船)。替えていなければ null
    internal static ShipStatus Home => _home;
    internal static int Swaps => _swaps;
    // 戻した後、ほかの人の位置が元のマップの物に揃うまでの時刻
    internal static float SettleAt { get; private set; }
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
            _away = false;
            VeilOff();
            _snap = false;
            BotHome.Clear();
            Staged.Clear();
            Terrain.TerrainPark.Drop();
            Hangar.End();
        }
        if (_pending) Arrive();
        VeilTick();
        Hangar.Tick();
        HomeThings.Tick();
        if (_ambientShip && Time.time >= _ambientAt)
        {
            foreach (var a in _ambientShip.GetComponentsInChildren<AmbientSoundPlayer>(true))
                if (a && a.isActiveAndEnabled) a.Start();
            // 壁で遮られる音 (ポーラスの掘削機など) と、決まった床の上だけの音 (屋外・溶岩) は別の部品が鳴らしている
            foreach (var a in _ambientShip.GetComponentsInChildren<RaycastAmbientSoundPlayer>(true))
                if (a && a.isActiveAndEnabled) a.Start();
            foreach (var a in _ambientShip.GetComponentsInChildren<TagAmbientSoundPlayer>(true))
                if (a && a.isActiveAndEnabled) a.Start();
            Plugin.Logger.LogInfo("[ShipSwap] ambient sounds restarted");
            _ambientShip = null;
        }
        if (_restore && Time.time < _restoreUntil)
        {
            if (!ShipStatus.Instance) ShipStatus.Instance = _restore;
            if (_homeMap && !MapBehaviour.Instance) MapBehaviour.Instance = _homeMap;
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
        Terrain.TerrainSync.FlushAll(); // 元の船で決めた破壊は、客が船を替える前に届ける
        Remote.FlushToAll();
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
        _restore = null; // 前に戻した時の見張りが残っていても、替えた船の上へ元の地図を差し戻さない
        _swaps++;
        Terrain.GameClock.HoldShip(_home);
        Terrain.TerrainPark.Park(_home); // 元の船の地形を預ける (替えた船が今の船になると各部品が捨てるので、その前に)
        Plugin.Logger.LogInfo($"[ShipSwap] begin home={(_home ? _home.name : "-")}");
    }

    // 替えた船が届いたか (本編の「今の船」が元の船でなくなった)
    private static void Arrive()
    {
        var now = ShipStatus.Instance;
        if (!_pending || !now || !_home || now.Pointer == _home.Pointer) return;
        _pending = false;
        _swapped = now;
        // 左右反転は船の Start で掛かるので、作った直後のホストではまだ掛かっていない。人を置く前に掛ける (Start がもう一度呼んでも二重には掛からない)
        MapFlip.Apply(now);
        // 着せ替えの絵の控えは船ごとで、本編は試合の始めにしか読み込まない。空のままだと、キルの演出と会議の名札が途中で落ちる
        if (now.CosmeticsCache != null) now.StartCoroutine(now.CosmeticsCache.PopulateFromPlayers());
        SetAsideMap();
        Unlight(_home);
        _home.gameObject.SetActive(false);
        // 湧く所は反転していない向きで控える (届いた時に掛けた反転で、湧く所も裏返っている)
        _spawnFoot = now.InitialSpawnCenter;
        if (now.transform.localScale.x < 0f) _spawnFoot.x = -_spawnFoot.x;
        _spawnRadius = now.SpawnRadius > 0f ? now.SpawnRadius : 1.55f;
        _swaps++;
        Terrain.GameClock.Tick(); // 絵の根 (FxRoot) を替えた船の下に作らせる
        BattleTasks.Refresh();
        HomeThings.Leave();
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
        Terrain.TerrainSync.FlushAll(); // 替えた船で決めた破壊は、客が元の船へ戻る前に届ける
        Remote.FlushToAll();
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
        LeaveVent();
        if (Minigame.Instance) Minigame.Instance.Close(); // スケルドの台の画面 (監視カメラ・タスクなど) を開いたまま元のマップへ戻さない
        Hangar.End();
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
            if (_swapped) RestoreMap(); // 替えた船が届く前に戻る時は、地図も替わっていない
            SettleAt = Time.time + 2f;
            _restore = home;
            _restoreUntil = Time.time + 5f;
        }
        _home = null;
        _swapped = null;
        _pending = false;
        _moveWhenArrived = false;
        _swaps++;
        Terrain.GameClock.HoldShip(null);
        if (home)
        {
            Terrain.TerrainPark.Restore(home);
            // 替えた船ができた時に本編が全部の音を止めたので、元の船の環境音を鳴らし直す (替えた船が消える時に同じ名前の音を止めるので、消えた後に)
            _ambientShip = home;
            _ambientAt = Time.time + 1f;
        }
        else Terrain.TerrainPark.Drop();
        Terrain.GameClock.Tick();
        HomeThings.Back();
        BattleTasks.OnHome();
        BattleTasks.Refresh();
        Roles.TimeRewind.Clear(); // スケルドの上の位置を、元のマップで巻き戻さない
        UnstageCaskets();
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) SiteRoots.HostRebind();
        // 客は船が戻ったこの時に元の所へ。映像がまだ流れている端末でも、終わって船の中へ戻った時に元のマップの違う所に立っていないよう、ここで移す
        GoBack();
        Plugin.Logger.LogInfo("[ShipSwap] end");
    }

    // 替えた船のベントの中にいる人を、船がまだある間に出す (入ったまま戻ると、元の船の同じ番号のベントの中にいる扱いになる)
    private static void LeaveVent()
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || !lp.inVent || !lp.MyPhysics) return;
        int vent = TimeRewind.VentOf(lp);
        if (vent >= 0) lp.MyPhysics.RpcExitVent(vent);
    }

    // 本編の地図は初めて開いた時の船の絵で 1 度だけ作られ、船が替わっても使い回される。
    // 元の船の地図 (会議のメモの書き込みごと) は脇へ置いて、替えた船では新しく作らせ、戻る時に入れ替える
    private static MapBehaviour _homeMap;

    private static void SetAsideMap()
    {
        var map = MapBehaviour.Instance;
        _homeMap = map ? map : null;
        if (!map) return;
        if (map.IsOpen) map.Close();
        map.gameObject.SetActive(false);
        MapBehaviour.Instance = null;
    }

    private static void RestoreMap()
    {
        var map = MapBehaviour.Instance;
        if (map && (!_homeMap || map.Pointer != _homeMap.Pointer))
        {
            if (map.IsOpen) map.Close();
            Object.Destroy(map.gameObject);
        }
        MapBehaviour.Instance = _homeMap;
    }

    // 隠す船の通気口の光を消す (本編は近くの通気口を光らせたまま覚えていて、隠した後も毎フレーム光らせようとして落ちる)
    private static void Unlight(ShipStatus ship)
    {
        if (ship && ship.AllVents != null)
            foreach (var v in ship.AllVents) if (v) v.SetOutline(false, false);
        // 本編は「そばにある物」の一覧から、離れた物の光を消した後で外す。動けない間 (映像・暗転) は見直されないので、
        // 船ごと消えた通気口が残り、その後ずっと毎フレーム落ちて、使う物の見直しが止まる。船が替わる時に一覧ごと空にする
        var lp = PlayerControl.LocalPlayer;
        if (!lp) return;
        lp.itemsInRange?.Clear();
        lp.newItemsInRange?.Clear();
        lp.closest = null;
    }

    // ---- 戦いの間の居場所 ----

    private static byte _abyss;
    private static Vector2 _husk;
    private static bool _moveWhenArrived;
    // 替えた船が届き、全員が移り終えた
    internal static bool Settled => _swapped && !_pending && !_moveWhenArrived;

    // 戦いが始まった (全員の端末で)。自分の元の所を控えてスケルドへ移る (小さな船で来たマップでは格納庫・エアシップでは乗船口)。深淵は抜け殻の所 (husk = 足元) へ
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
        if (_swapped) { MoveIn(); return; }
        _moveWhenArrived = true;
        // 船が届いて移り終えるまでは暗いまま待つ (替えたスケルドの中で、元のマップの座標に立っている所を見せない)。
        // 深淵はもう 3D の中にいるので、暗くしない
        if (lp && lp.PlayerId != abyss) VeilOn();
    }

    private const float VeilMax = 8f, VeilFade = 0.35f; // 船が届かない時に諦めるまで・移った後に明けるまで
    private static bool _veil;
    private static float _veilAt; // 明け始める時刻
    private static bool _snap;    // 自分を遠くへ移した: 体が着いてからカメラを合わせる (合わせないと、元の所から流れてくる)
    private static Vector2 _snapTo;
    private static float _snapBy;

    private static void VeilOn(float hold = VeilMax)
    {
        _veil = true;
        _veilAt = Time.time + hold;
        FilmKit.Black(1f);
    }

    private static void Jump(Vector2 to)
    {
        Teleport.Self(to);
        _snap = true;
        _snapTo = to;
        _snapBy = Time.time + 1f;
    }

    private static void SnapTick()
    {
        if (!_snap) return;
        var lp = PlayerControl.LocalPlayer;
        if (!lp) { _snap = false; return; }
        // 送信の空きを待っていてまだ飛んでいない・飛んだ直後で体の位置がまだ替わっていない
        Vector2 at = lp.transform.position;
        if (Time.time < _snapBy && (Teleport.Pending || Vector2.Distance(at, _snapTo) > 1f)) return;
        _snap = false;
        Watch.PlaceCam(lp);
    }

    private static void VeilTick()
    {
        SnapTick();
        if (!_veil) return;
        if (_snap) { _veilAt = Mathf.Max(_veilAt, Time.time); return; } // まだ着いていない
        float k = 1f - (Time.time - _veilAt) / VeilFade;
        FilmKit.Black(k);
        if (k <= 0f) _veil = false;
    }

    private static void VeilOff()
    {
        if (!_veil) return;
        _veil = false;
        FilmKit.Black(0f);
    }

    private static void MoveIn()
    {
        _moveWhenArrived = false;
        var lp = PlayerControl.LocalPlayer;
        bool walks = _away && Hangar.StartsHere(lp);
        if (Hangar.Used) Hangar.Begin(walks);
        if (walks) _veil = false; // 格納庫が着いた時の明転を受け持つ
        else if (lp && lp.PlayerId != _abyss) VeilOn(0.1f);
        if (lp && _away) Jump((lp.PlayerId == _abyss ? Husk() : walks ? Hangar.SpawnFoot(lp.PlayerId) : SpawnFoot(lp.PlayerId)) + new Vector2(0f, BodyLift));
        var c = AmongUsClient.Instance;
        if (!c || !c.AmHost) return;
        foreach (var kv in BotHome)
        {
            var p = PortKit.ById(kv.Key);
            if (p) p.NetTransform.RpcSnapTo((kv.Key == _abyss ? Husk() : SpawnFoot(kv.Key)) + new Vector2(0f, BodyLift));
        }
    }

    // 今の船の向き (反転していれば -1)。戻した後にも呼ばれるので、読むたびに見る
    internal static float FlipX => _swapped && _swapped.transform.localScale.x < 0f ? -1f : 1f;

    // 抜け殻の足元 (配られた値は反転していない向き)
    private static Vector2 Husk() => new(_husk.x * FlipX, _husk.y);

    // 食堂の湧く所の輪 (本編の湧き方と同じく、番号で輪の上に並べる)
    private static Vector2 SpawnFoot(byte id)
    {
        float a = id / 15f * Mathf.PI * 2f;
        var at = _spawnFoot + new Vector2(FxMath.Cos(a), FxMath.Sin(a)) * _spawnRadius;
        at.x *= FlipX;
        return at;
    }

    // 戦いが終わって元のマップへ戻る (全員の端末で)。ホストは船を戻してから、全員が元の所へ (塞がれていればそばの歩ける所へ)。
    // 客は「戻す」が届いて船が戻ってから動く (退く映像がホストより先に終わった客が、スケルドの中を元のマップの座標で歩かない)
    internal static void ReturnHome()
    {
        if (!Active && !_away) return; // スケルドの試合・映像の間にもう戻った
        // 船が戻って、元の所に着くまで暗くする (船の無い所や、カメラが遠くから流れてくる所を見せない)
        VeilOn();
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) HostEnd();
        if (!Active) GoBack();
    }

    // 囚われの人が棺から戻った (全員の端末で・home = 元のマップの棺の所)。
    // 船を替えている間は運んだ先の棺のそばに立ち、元のマップへ戻る時は元の棺の所へ。替えていなければ戻った所のまま
    internal static void Freed(byte id, Vector2 home)
    {
        var lp = PlayerControl.LocalPlayer;
        bool mine = lp && lp.PlayerId == id;
        if (!Active)
        {
            if (mine) _away = false;
            return;
        }
        if (mine && _away) _home3 = new Vector3(home.x, home.y, _home3.z);
        if (BotHome.ContainsKey(id)) BotHome[id] = home;
    }

    private static void GoBack()
    {
        if (!_away) return;
        _away = false;
        var lp = PlayerControl.LocalPlayer;
        if (lp) Jump(_home3);
        if (_veil) VeilOn(0.1f); // 暗くして待っていた: 着いてから明ける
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
    private static readonly Dictionary<byte, Vector2> Staged = new();
    private static readonly List<(byte id, Vector2 at)> SiteBuf = new();

    // その場の今の置き場 (船を替えていなければ元の所)。表の座標で控え、読むたびに今の船の向きで裏返す。
    // 元の船と替えた船で向きの持ち方が変わらないよう、控えは反転していない座標にする
    internal static Vector2 Site(byte id, Vector2 home)
    {
        if (!_swapped) return home;
        if (!Staged.TryGetValue(id, out var at))
        {
            at = CasketSpots[Staged.Count % CasketSpots.Length];
            foreach (var spot in CasketSpots)
                if (!Staged.ContainsValue(spot)) { at = spot; break; }
            Staged[id] = at;
        }
        at.x *= FlipX;
        return at;
    }

    private static void StageCaskets()
    {
        Staged.Clear();
        Captive.HomeSites(SiteBuf);
        SiteBuf.Sort((a, b) => a.id.CompareTo(b.id));
        foreach (var (id, home) in SiteBuf)
        {
            var at = Site(id, home);
            CoffinArt.Move(id, at);
            Plugin.Logger.LogInfo($"[ShipSwap] casket {id} {home.x:0.##},{home.y:0.##} -> {at.x:0.##},{at.y:0.##}");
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
        VeilOff();
        BotHome.Clear();
        _home = null;
        _swapped = null;
        _pending = false;
        _moveWhenArrived = false;
        Hangar.End();
        Terrain.GameClock.HoldShip(null);
        Terrain.TerrainPark.Drop();
        HomeThings.Drop();
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        if (prefabs != null && prefabs.Count > SkeldMap && prefabs[SkeldMap].IsValid()) prefabs[SkeldMap].ReleaseAsset();
        Plugin.Logger.LogInfo("[ShipSwap] released the Skeld");
    }
}
