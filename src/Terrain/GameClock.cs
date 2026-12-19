using System;

namespace MoreRolesPlus.Terrain;

// 試合の刻み (毎秒 Hz 回)。ホストが壊した結果に押し、全員が同じ刻みで水の計算を始めるために使う。
// 刻み = 自分の時計 (試合の船が出てからの実時間) + Offset。最初のホストは Offset = 0。
// 客は届いた刻みから Offset を見積もる: 届いた時の自分の時計との差のうち一番大きいもの (= 通信の遅れが一番少なかった時)。
// 実際のホストの刻みより少し遅れた値になる (遅れる側に外れる方が安全)。
// 客がホストを引き継いだ時も同じ Offset のまま刻みを押すので、全員が最初のホストの数え方を使い続ける。
// 実時間 (Environment.TickCount64) で数えるので、アプリが裏に回っても止まらない。
//
// 試合の船の見張りもここ 1 か所でする (ShipGen / ShipAlive)。ShipStatus.Instance はフリープレイを抜けた後も
// 壊れた船を指したまま残ることがあり (実測: 抜けてロビーへ行っても水の計算が回り続けた)、参照の比較だけでは消えたことに気づけない。
// 生きているかの確かめ (Unity の bool) は重いので AliveCheckMs ごと。消えた船と同じ場所に次の船が作られても (アドレスの使い回し)
// 世代番号は進むので、各所は ShipGen を比べればよい
internal static class GameClock
{
    public const int Hz = 30;
    private const long AliveCheckMs = 250;

    private static IntPtr _ship, _dead;
    private static long _aliveCheckedMs;
    private static long _startMs;
    private static int _offset;
    private static bool _known;

    // 確認用: 届いた刻みの数と、Offset を一番最近広げた量・壊れた船の参照に気づいた回数
    internal static int Observed { get; private set; }
    internal static int LastRaise { get; private set; }
    internal static int StaleShips { get; private set; }

    // 船が替わる・消えるたびに 1 進む番号と、今の試合の船があるか (各所の片付けの合図)
    internal static int ShipGen { get; private set; }
    // 地形の船 (本編の「今の船」) が替わるたびに 1 進む番号。試合の途中で船を替えた時 (ShipSwap) は ShipGen は進めず、
    // こちらだけ進む (地形は今の船で作り直し、役職・演出・戦いは試合の船のまま続ける)
    internal static int TerrainGen { get; private set; }
    private static int _terrainGens;   // 配った地形の世代の数 (元の船へ戻して前の世代を使い直しても、次の船には新しい番号を配る)
    private static long _keepTerrainUntilMs; // 元の船へ戻した直後: 「今の船」が一瞬空になっても地形の世代を進めない
    private static IntPtr _terrainShip, _hold;
    private static ShipStatus _holdShip;
    private static long _holdCheckedMs;

    // 試合の途中で船を替えている間、試合の船として見る元の船 (null = 本編の「今の船」をそのまま見る)
    internal static void HoldShip(ShipStatus home)
    {
        _holdShip = home;
        _hold = ReferenceEquals(home, null) ? IntPtr.Zero : home.Pointer;
    }
    internal static bool ShipAlive => _ship != IntPtr.Zero;

    // 元の船へ戻した (TerrainPark が地形を書き戻した): 地形の世代を預けた時の番号へ戻す (各部品が作り直さない)。
    // 替えた船が消える時に「今の船」が一瞬空になるので、その間は世代を進めない
    internal static void RestoreTerrain(ShipStatus ship, int gen)
    {
        _terrainShip = ReferenceEquals(ship, null) ? IntPtr.Zero : ship.Pointer;
        TerrainGen = gen;
        _keepTerrainUntilMs = Environment.TickCount64 + 6000;
    }

    // 今の試合の船の寿命。船が消えた・替わった時 (ShipGen が進む時) に切れる。船が無い時は切れた寿命を返す (付けた物はすぐ片付く)。
    // 船の上に作った物・船の物に付けた購読はここへ付ければ、各所で ShipGen を見張らなくてよい
    internal static Lifespan Ship
    {
        get
        {
            Ensure();
            return _shipLife ??= NewShipLife();
        }
    }
    private static Lifespan _shipLife;

    private static Lifespan NewShipLife()
    {
        var life = new Lifespan();
        if (_ship == IntPtr.Zero) life.Release();
        return life;
    }

    private static int Local
    {
        get
        {
            Ensure();
            return (int)((Environment.TickCount64 - _startMs) * Hz / 1000);
        }
    }

    // 今の試合の刻み (見積もり)。部品の指紋を取る間は止める (刻みの番号と出来事の刻みを起動のたびに同じにする。
    // 刻みは TerrainStep.Advance で数を決めて進める・指紋を止めた後は時刻が戻るので船を読み直す)
    public static int Now => Native.MrpNative.Digest ? DigestNow : Local + _offset;
    private const int DigestNow = 1 << 20;

    // 今の刻みの中の進み (0〜1)。刻みで動く物の絵を 1 刻み前と今の間で補間する
    public static float Frac => Native.MrpNative.Digest ? 0f : (int)((Environment.TickCount64 - _startMs) * Hz % 1000) / 1000f;

    // ホスト・一人: 結果に押す刻み
    public static ushort Stamp => unchecked((ushort)Now);

    // 客: 届いた結果の刻みで Offset を見積もり直す
    public static void Observe(ushort tick)
    {
        int local = Local;
        int full = _known ? Expand(tick) : tick;
        int off = full - local;
        Observed++;
        if (!_known) { _offset = off; _known = true; LastRaise = 0; return; }
        if (off > _offset) { LastRaise = off - _offset; _offset = off; }
    }

    // 16 ビットの刻みを、今の見積もりに一番近い 32 ビットの刻みへ戻す (36 分で一周するため)
    public static int Expand(ushort tick)
    {
        int now = Now;
        return now + (short)(tick - unchecked((ushort)now));
    }

    // 毎フレーム (船を見る各所より先に): 船が替わった瞬間から数え始める (最初に読まれた時からでは遅れる)
    public static void Tick() => Ensure();

    private static void Ensure()
    {
        var ship = ShipStatus.Instance;
        IntPtr sp = ReferenceEquals(ship, null) ? IntPtr.Zero : ship.Pointer;
        if (sp != _terrainShip && !(sp == IntPtr.Zero && Environment.TickCount64 < _keepTerrainUntilMs))
        {
            _terrainShip = sp;
            TerrainGen = ++_terrainGens;
        }
        // 船を替えている間は元の船を試合の船として見る (隠しているだけで生きている)。
        // 替えたまま試合が終わって元の船が消えたら手放す (握ったままだと次の試合で ShipGen が進まない)
        if (_hold != IntPtr.Zero)
        {
            long nowMs = Environment.TickCount64;
            if (nowMs - _holdCheckedMs >= AliveCheckMs)
            {
                _holdCheckedMs = nowMs;
                if (!_holdShip) HoldShip(null);
            }
        }
        if (_hold != IntPtr.Zero)
        {
            if (_hold == _ship) return;
            sp = _hold;
        }
        if (sp != IntPtr.Zero && (sp == _ship || sp == _dead))
        {
            long now = Environment.TickCount64;
            if (now - _aliveCheckedMs >= AliveCheckMs)
            {
                _aliveCheckedMs = now;
                bool alive = ship;
                if (sp == _ship && !alive) { _dead = sp; StaleShips++; }
                else if (sp == _dead && alive) _dead = IntPtr.Zero; // 消えた船と同じ場所に作られた次の船
            }
            if (sp == _dead) sp = IntPtr.Zero;
        }
        if (sp == _ship) return;
        _ship = sp;
        ShipGen++;
        _startMs = Environment.TickCount64;
        _offset = 0;
        _known = false;
        Observed = 0;
        LastRaise = 0;
        // 切れた時の処理が時計や Ship を読んでも新しい船の値になるよう、全部書き換えてから切る
        var old = _shipLife;
        _shipLife = null;
        old?.Release();
    }

    internal static string Describe() => $"tick={Now} offset={_offset} known={_known} observed={Observed} raise={LastRaise} shipGen={ShipGen} terrainGen={TerrainGen} hold={_hold != IntPtr.Zero} alive={ShipAlive} stale={StaleShips}";
}
