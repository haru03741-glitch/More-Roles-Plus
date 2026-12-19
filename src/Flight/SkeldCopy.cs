using System.Collections.Generic;
using MoreRolesPlus.Fx;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Flight;

// スケルド以外のマップで化物と戦う時の舞台 = 本編のスケルドの船を、今の試合の中へ飾りとして置いた物。
// - 深淵のいる試合が始まったら、スケルドの船 (本編の ShipPrefabs[0]) を裏で読み込んでおく (戦いの時に読むと 0.5 秒ほど止まる)。
// - 置く時は親を止めたまま複製し、船の管理の部品 (ShipStatus) と、それを前提に動く部品を外してから起こす。
//   本物の船と番号が重なる物 (通気口・管理の台・カメラ) は外し、タスクの台は番号を本物と重ならない所へずらす。
// - 元のマップが左右反転していれば複製も同じく反転させる (戦いの部品はスケルドの座標 × 船の向きで置き場を決めるので)。
// - 試合が終わったら手放す (読んだ船は手放すまで残る)。
internal static class SkeldCopy
{
    private const int SkeldMap = 0;
    internal const int ConsoleIdBase = 200; // 複製のタスクの台の番号 (本物の船の台は 200 未満)

    private static AsyncOperationHandle<GameObject> _op;
    private static bool _loading;
    private static GameObject _root;
    private static Vector2 _offset;
    private static readonly List<PlainShipRoom> RoomList = new();

    private static bool _placed;
    private static int _placeCount;
    private static int _shipGenOf = -1;
    private static readonly List<PlainShipRoom> ShipRooms = new();

    // 置いた複製 (無ければ null)
    internal static GameObject Root => _root;
    internal static bool Placed => _placed;
    // 複製の原点 (スケルドの座標 (0,0) がこの世界の座標に来る)。置いていなければ 0 (本物のスケルドの座標のまま)
    internal static Vector2 Offset => _placed ? _offset : Vector2.zero;
    internal static float Ox => _placed ? _offset.x : 0f;
    internal static float Oy => _placed ? _offset.y : 0f;
    // 舞台が替わったか (船が作り直された・複製を置いた/片付けた) を比べる番号
    internal static int StageKey => (Terrain.GameClock.ShipGen << 12) ^ _placeCount;

    // 戦いの舞台の部屋: 複製を置いていれば複製の部屋、無ければ本物の船の部屋
    internal static List<PlainShipRoom> StageRooms
    {
        get
        {
            if (_placed) return RoomList;
            // 船ができるたびに読み直す (毎フレーム呼ばれるので、船の作り直しの番号だけで比べる)
            int gen = Terrain.GameClock.ShipGen;
            if (gen != _shipGenOf)
            {
                _shipGenOf = gen;
                ShipRooms.Clear();
                var ship = ShipStatus.Instance;
                if (ship) foreach (var r in ship.AllRooms) if (r) ShipRooms.Add(r);
            }
            return ShipRooms;
        }
    }

    internal static PlainShipRoom StageRoom(SystemTypes room)
    {
        foreach (var r in StageRooms) if (r && r.RoomId == room && r.roomArea) return r;
        return null;
    }

    // スケルド (と反転したスケルド) では複製を使わない
    internal static bool Needed
    {
        get
        {
            int map = Rules.MapRules.MapId;
            return map is not (0 or 3);
        }
    }

    internal static bool Ready => _loading && _op.IsDone && _op.Status == AsyncOperationStatus.Succeeded && _op.Result;

    // FixedUpdate (RulesHooks.Tick): 深淵のいる試合なら読み込みを始め、試合が終わったら手放す
    internal static void Tick()
    {
        if (!ShipStatus.Instance)
        {
            if (_loading || _root) Release();
            return;
        }
        if (_loading || !Needed || !Roles.Impostor.Abyss.AnyInMatch) return;
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        if (prefabs == null || prefabs.Count <= SkeldMap) return;
        _op = prefabs[SkeldMap].LoadAssetAsync<GameObject>();
        _loading = true;
        Plugin.Logger.LogInfo("[SkeldCopy] loading the Skeld for the battle stage");
    }

    // 複製を offset に置く (全員の端末で同じ値で呼ぶ)。読み込みが済んでいなければ、ここで待つ
    internal static bool Place(Vector2 offset)
    {
        if (_root) Clear();
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        if (prefabs == null || prefabs.Count <= SkeldMap || !ShipStatus.Instance) return false;
        if (!_loading)
        {
            _op = prefabs[SkeldMap].LoadAssetAsync<GameObject>();
            _loading = true;
        }
        var src = _op.IsDone ? _op.Result : _op.WaitForCompletion();
        if (!src) return false;
        var holder = new GameObject("MrpSkeldCopy");
        holder.SetActive(false);
        holder.transform.position = new Vector3(offset.x, offset.y, 0f);
        // 元のマップの向きに合わせる (反転していれば x を裏返す)
        if (ShipStatus.Instance.transform.lossyScale.x < 0f) holder.transform.localScale = new Vector3(-1f, 1f, 1f);
        var go = Object.Instantiate(src, holder.transform);
        var ss = go.GetComponent<ShipStatus>();
        _spawnLocal = ss ? ss.InitialSpawnCenter : new Vector2(-0.72f, 0.62f);
        _spawnRadius = ss && ss.SpawnRadius > 0f ? ss.SpawnRadius : 1.55f;
        int stripped = Strip(go);
        holder.SetActive(true);
        _root = holder;
        _offset = offset;
        _placed = true;
        _placeCount++;
        _spawnWorld = go.transform.TransformPoint(_spawnLocal);
        RoomList.Clear();
        foreach (var r in go.GetComponentsInChildren<PlainShipRoom>(true)) if (r) RoomList.Add(r);
        Plugin.Logger.LogInfo($"[SkeldCopy] placed at {offset.x:0.#},{offset.y:0.#} rooms={RoomList.Count} stripped={stripped}");
        return true;
    }

    // 船の管理の部品と、本物の船と番号が重なって押せてしまう部品を外す。タスクの台は番号をずらして残す
    private static int Strip(GameObject go)
    {
        int n = 0;
        foreach (var ss in go.GetComponentsInChildren<ShipStatus>(true)) { Object.DestroyImmediate(ss); n++; }
        foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (!mb) continue;
            string tn = mb.GetIl2CppType().Name;
            // 環境音は ShipStatus を毎フレーム読む・通気口と管理の台とカメラは本物の船と番号が重なる
            if (tn.Contains("AmbientSound") || tn is "Vent" or "VentCleaningConsole" or "SystemConsole" or "MapConsole" or "SurvCamera")
            {
                Object.DestroyImmediate(mb);
                n++;
            }
        }
        // 部屋の環境音は起きた時に本編の音の仕組みへ音量の問い合わせを登録し、片付けた後も毎フレーム問われて落ちる。
        // 起こす前に音を外して登録させない (戦いの間は元のマップの環境音のまま)
        foreach (var r in go.GetComponentsInChildren<SkeldShipRoom>(true)) if (r) r.AmbientSound = null;
        int id = ConsoleIdBase;
        foreach (var c in go.GetComponentsInChildren<Console>(true)) if (c) c.ConsoleId = id++;
        return n;
    }

    // ---- 戦いの間だけ舞台へ移る (スケルド以外のマップ) ----

    // マップごとの複製の原点 (0 Skeld・1 Mira・2 Polus・3 dlekS・4 Airship・5 Fungle)。
    // 会場はマップの北の外なので南の外へ置く。部屋の絵から 24 より離し、位置の同期 (±150)・地形の電文 (±128) の内側に収める
    private static readonly Vector2[] OffsetByMap =
    {
        Vector2.zero, new(0f, -90f), new(0f, -90f), Vector2.zero, new(0f, -90f), new(0f, -90f),
    };

    internal static Vector2 OffsetFor(int map) => map >= 0 && map < OffsetByMap.Length ? OffsetByMap[map] : OffsetByMap[1];

    // 戦いの舞台の中の、スケルドの座標 (反転していない座標) の所。複製を置く前のホストも同じ値を出せる
    internal static Vector2 StagePoint(Vector2 skeld)
    {
        var o = Needed ? OffsetFor(Rules.MapRules.MapId) : Vector2.zero;
        return new Vector2(skeld.x * ShipMotion.Nose + o.x, skeld.y + o.y);
    }

    private static Vector2 _spawnLocal, _spawnWorld;
    private static float _spawnRadius;
    private static Vector3 _home;
    private static bool _away;
    private static readonly Dictionary<byte, Vector3> BotHome = new();
    private const float BodyLift = 0.3636f; // 体の根は足元よりこれだけ上

    internal static bool Away => _away;

    // 戦いが始まった (全員の端末で)。複製を置き、自分の元の所を控えて舞台へ移る。深淵は抜け殻の所 (husk = 足元) へ
    internal static void OnBattleStart(byte abyss, Vector2 husk)
    {
        if (!Needed || !Place(OffsetFor(Rules.MapRules.MapId))) return;
        var lp = PlayerControl.LocalPlayer;
        if (lp)
        {
            _home = lp.transform.position;
            _away = true;
            Vector2 foot = lp.PlayerId == abyss ? husk : SpawnFoot(lp.PlayerId);
            Net.Teleport.Self(foot + new Vector2(0f, BodyLift));
        }
        // ホストが動かすダミーとボットは、ホストが運ぶ
        var c = AmongUsClient.Instance;
        BotHome.Clear();
        if (!c || !c.AmHost) return;
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!p || p.AmOwner || !(p.isDummy || Dev.Dummy.Owns(p))) continue;
            BotHome[p.PlayerId] = p.transform.position;
            Vector2 foot = p.PlayerId == abyss ? husk : SpawnFoot(p.PlayerId);
            p.NetTransform.RpcSnapTo(foot + new Vector2(0f, BodyLift));
        }
    }

    // 食堂の湧く所の輪 (本編の湧き方と同じく、番号で輪の上に並べる)
    private static Vector2 SpawnFoot(byte id)
    {
        float a = id / 15f * Mathf.PI * 2f;
        var p = _spawnWorld + new Vector2(FxMath.Cos(a), FxMath.Sin(a)) * _spawnRadius;
        if (Terrain.StandSpot.TryNear(p, 1.5f, out var q)) p = q;
        return p;
    }

    // 戦いが終わって元のマップへ戻る (全員の端末で)。自分は元の所へ (塞がれていればそばの歩ける所へ)。複製は片付ける
    internal static void ReturnHome()
    {
        if (!_away) return;
        _away = false;
        var lp = PlayerControl.LocalPlayer;
        if (lp) Net.Teleport.Self(Open(_home));
        var c = AmongUsClient.Instance;
        if (c && c.AmHost)
            foreach (var kv in BotHome)
            {
                var p = Roles.PortKit.ById(kv.Key);
                if (p) p.NetTransform.RpcSnapTo(Open(kv.Value));
            }
        BotHome.Clear();
        Clear();
    }

    private static Vector2 Open(Vector3 root)
    {
        var foot = new Vector2(root.x, root.y - BodyLift);
        if (Terrain.SolidMap.Valid && !Terrain.StandSpot.Open(foot) && Terrain.StandSpot.TryNear(foot, 1.5f, out var q)) foot = q;
        return foot + new Vector2(0f, BodyLift);
    }

    // 複製の中の点か (部屋の外の廊下も含めた船の範囲)
    internal static bool Contains(Vector2 p)
    {
        if (!_root) return false;
        foreach (var r in RoomList) if (r && r.roomArea && r.roomArea.OverlapPoint(p)) return true;
        return false;
    }

    // 置いた複製を片付ける (読んだ船は持ったまま)
    internal static void Clear()
    {
        // エンジンの音はアニメーションの合図で鳴り、本編の音の仕組みへ距離の問い合わせを登録する。
        // 消した後も問われて落ちるので、消す前に同じ音を止める (スケルドの音は元のマップでは鳴っていない)
        var sm = SoundManager.Instance;
        if (_root && sm)
            foreach (var e in _root.GetComponentsInChildren<EngineBehaviour>(true))
            {
                if (!e) continue;
                if (e.ElectricSound) sm.StopSound(e.ElectricSound);
                if (e.SteamSound) sm.StopSound(e.SteamSound);
            }
        if (_root) Object.Destroy(_root);
        _root = null;
        _placed = false;
        _placeCount++;
        RoomList.Clear();
    }

    private static void Release()
    {
        Clear();
        _away = false;
        BotHome.Clear();
        _loading = false;
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        if (prefabs != null && prefabs.Count > SkeldMap && prefabs[SkeldMap].IsValid()) prefabs[SkeldMap].ReleaseAsset();
        Plugin.Logger.LogInfo("[SkeldCopy] released the Skeld");
    }
}
