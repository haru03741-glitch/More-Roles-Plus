using System.Collections.Generic;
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
        int stripped = Strip(go);
        holder.SetActive(true);
        _root = holder;
        _offset = offset;
        _placed = true;
        _placeCount++;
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
        int id = ConsoleIdBase;
        foreach (var c in go.GetComponentsInChildren<Console>(true)) if (c) c.ConsoleId = id++;
        return n;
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
        if (_root) Object.Destroy(_root);
        _root = null;
        _placed = false;
        _placeCount++;
        RoomList.Clear();
    }

    private static void Release()
    {
        Clear();
        _loading = false;
        var prefabs = AmongUsClient.Instance ? AmongUsClient.Instance.ShipPrefabs : null;
        if (prefabs != null && prefabs.Count > SkeldMap && prefabs[SkeldMap].IsValid()) prefabs[SkeldMap].ReleaseAsset();
        Plugin.Logger.LogInfo("[SkeldCopy] released the Skeld");
    }
}
