#pragma once
#include <math.h>
#include <stdint.h>

// 3D の艦隊戦のシム (src/Flight の C# と形を揃える)。Unity を呼ばない。座標は Unity と同じ左手系 (y が上・z が前)。
// 四元数は (x, y, z, w)・掛け算と回し方は Unity の Quaternion と同じ式。
// C# は試合ごとに mrp_flt_create で世界を 1 つ作り、フレームに 1 回 mrp_flt_frame を呼ぶ。確保は create の 1 回だけ

namespace flt
{
const int MaxShips = 8;
const int MaxBolts = 1024;
const int MaxModels = 8;
const int MaxSpheres = 160;
const int MaxMarkers = 32;
const int MaxEvents = 128;
const int MaxSnaps = 12;
const int MaxParams = 128;
const int MaxParticles = 2048;
const int MaxDust = 320;
const float RainFall = 9.0f;      // 雨粒の落ちる速さ (m/秒)
const int MaxParts = 48;   // 船 1 隻の動く部品 (翼・舵・噴射口の首振り・姿勢制御の噴射など)
const int MaxScars = 4;    // 船 1 隻の撃たれた跡 (シェーダの配列 = MaxShips * MaxScars)
const int MaxDents = 6;    // 船 1 隻の壁で潰れた面 (シェーダの配列 = PartShips * MaxDents * 2・潰れるのは番号 0..1 の船だけ)
const int MaxCracks = 12;  // ビルの壁に入ったひび (シェーダの配列 = MaxCracks * 2)
const int MaxFrags = 24;   // ちぎれて飛ぶ燃える破片
const int PartShips = 2;   // 部品を動かす船の数 (番号 0..1)。シェーダの配列の長さ = PartShips * MaxParts * 2

// 調整の値 (C# の FlightParams.Names と同じ並び)。名前の付いた数をここに直書きしない
enum Param
{
    PCruise, PBoost, PBrake, PSpeedResp,
    PPitchRate, PYawRate, PRollRate, PTurnResp, PBankMax, PBankResp,
    PBoostMax, PBoostDrain, PBoostRegen, PBoostDelay,
    PBoltSpeed, PBoltLife, PBoltInterval, PBoltLen, PBoltWidth, PBoltDamage,
    PCamDist, PCamHeight, PCamLag, PCamLook, PCamSteer, PFov, PFovBoost, PFovResp,
    PArena, PArenaTurn,
    PDodgeTime, PDodgeSide, PDodgeCool,
    PShakeHit, PShakeHurt, PShakeDecay, PInterpDelay, PExtrapMax,
    PUTurnTime, PUTurnCool, PConverge,
    PDustCell, PDustStreak, PDustAlpha,
    PChargeTime, PChargeDelay, PChargeDamage, PChargeScale, PChargeRecover, PGrazeDist, PTailDist, PTailCone,
    PFlameLen, PFlameWidth, PFlameGlow, PExhRate, PExhSpeed, PExhLife, PIgniteShake, PRcsRate, PRcsSpeed,
    PBankDamp, PPitchLean, PIdleSway, PCamTurn, PDodgeYaw, PDodgeEase, PJoltHit, PJoltFreq, PJoltDamp, PKickBoost, PKickCharge, PUTurnCamBack, PKnock,
    PTimeScale, PFloorY, PFloorMargin, PDustRed, PEnemyWarm,
    PCrashSpeed, PCrashDamage, PCrashBounce, PScrapeDamage, PScrapeDrag, PScrapeTurn,
    PGroundY, PCarTime,
    PAnchorTurn, PAnchorPitch, PAnchorPitchMax, PAnchorPitchDown,
    PCrashFriction, PCrashSpin,
    PGrip, PBoostTurn, PTurnBleed, PAnchorAccel, PAnchorLag, PAnchorBank,
    PCamTilt, PShakeK, PMist,
    PAnchorAim, PAnchorAimResp, PAnchorCam,
    PStrikeLaunch, PStrikeSpin, PStrikeStop, PStrikeStagger, PStrikeCrash, PStrikeCam,
    PBoltBldMul, PSmokeLook,
    PRamLaunch, PRamDrag, PRamTime,
    ParamCount
};

// 印 (Blender の空のオブジェクトから)。kind = 砲口・噴射口・区画の中心
// 砲台の砲口 (id = 砲身の番号・本編の武器庫の砲台と同じく 1 発ずつ交互に撃つ)・ゴミを捨てる口 (向き = 捨てる向き)・姿勢制御の噴射口 (乗る部品の値 = 噴く強さ)
enum MarkerKind { MkMuzzle = 1, MkEngine = 2, MkSector = 3, MkTurret = 4, MkHatch = 5, MkRcs = 6 };

// 出来事 (C# へ返す)
// EvFire の c = 1 は溜め撃ち・EvGraze = 回避の最中に敵の弾がすぐ横を抜けた (溜めが満ちる)
// EvIgnite = 加速の点火 (a = 船)
// EvWhiz = 他の船の弾が聞く所のすぐ脇を抜けた (a = 撃った船・xyz = 一番近づいた点・f = その距離)。弾ごとに 1 回
// EvBuilding = 弾や船がビルに当たった (a = 当てた船 (-1 = 船の外の弾)・b = 棟の番号・c = 0x10000 自分の弾・0x20000 船がぶつかった・0x40000 化物の光の柱 (f = 当てていた秒)・0x80000 崩れた塊が隣の棟を打った (a = -1)・f = 削った量)
// EvScrape = 自分の船がビルを擦った/ぶつかった (a = 船・c = 1 正面からぶつかった・f = 強さ 0..1)
// EvAbyss = 根を張った化物の技の瞬間 (a = 船・c = 0 溜め始め・1 柱が出た・2 噛んだ・3 傷んで段が上がった)。音を鳴らす合図 (どの画面でも同じ値から出る)
enum EventKind { EvFire = 1, EvHit = 2, EvBoltEnd = 3, EvDodge = 4, EvUTurn = 5, EvGraze = 6, EvIgnite = 7, EvBuilding = 8, EvScrape = 9, EvGround = 10, EvAbyss = 11, EvDent = 12, EvCrack = 13, EvRubble = 14, EvCine = 15, EvBoom = 16, EvWhiz = 17 };

// 街の当たり (flight_city.cpp が作って持ち、場面の間だけ World が借りる)。軸に沿った箱を区画の升に入れた表
// 向きの付いた箱: mn/mx は (pv を軸に rc/rs だけ回した) 箱の向きの座標。軸に沿った箱は rc = 1・rs = 0・pv = 0
// 箱の向きの座標 = (c (x - pv.x) + s (z - pv.z), y, -s (x - pv.x) + c (z - pv.z))
struct CityBox { float mn[3], mx[3]; int32_t bld; float rc, rs; float pv[2]; int32_t pad; }; // bld = 棟の番号 (-1 = 壊れない物: 塔・高架)
inline void CityToBox(const CityBox& b, float x, float z, float& lx, float& lz)
{
    float dx = x - b.pv[0], dz = z - b.pv[1];
    lx = b.rc * dx + b.rs * dz; lz = -b.rs * dx + b.rc * dz;
}
struct CityCol
{
    float org[2], cell;           // 升の原点 (x, z) と一辺
    int32_t nx, nz;               // 升の数
    float top;                    // 一番高い箱の上 (これより上は比べない)
    const CityBox* box; int32_t boxN;
    const int32_t* start;         // 升 (j * nx + i) の箱の並びの始め (nx * nz + 1 個)
    const int32_t* item;          // 箱の番号
    // 川の水面 (地面より wetDip 低い)。升 (j * wetNx + i) が 1 なら水の上 (橋の上は 0)。wet = null なら水は無い
    const uint8_t* wet; int32_t wetNx, wetNz;
    float wetOrg[2], wetCell, wetDip;
};
inline bool CityWet(const CityCol* c, float x, float z)
{
    if (!c || !c->wet) return false;
    int i = (int)floorf((x - c->wetOrg[0]) / c->wetCell), j = (int)floorf((z - c->wetOrg[1]) / c->wetCell);
    return i >= 0 && j >= 0 && i < c->wetNx && j < c->wetNz && c->wet[j * c->wetNx + i];
}

// 街を帯に切る線。x = ±(SeamX0 + SeamW k)・z = ±(SeamZ0 + SeamW k) (k = 0..SeamBands-1)。
// 帯の番号は真ん中が 0・外へ ±1..±SeamBands。真ん中の升は化物の巣 (半径 380) を割らず、電波塔 (x 243..517・z 423..697) は
// 升 (x の帯 0, z の帯 +1) に丸ごと入る (塔の網目は割らない)。
// 升 (x の帯, z の帯) のうち番号が ±LiftR までの物は上下にも動く
const float SeamX0 = 540.0f, SeamZ0 = 400.0f, SeamW = 400.0f;
const int SeamBands = 11;
const int LiftR = 4;
inline int SeamBand(float v, float c0)
{
    float a = fabsf(v) - c0;
    if (a < 0) return 0;
    int k = (int)floorf(a / SeamW) + 1;
    if (k > SeamBands) k = SeamBands;
    return v < 0 ? -k : k;
}

struct Sphere { float c[3]; float r; int32_t sector; };
struct Marker { int32_t kind, id; float p[3]; float d[3]; };

// 動く部品の信号 (Part.w の並び)。値は -1..1 (加速・減速・撃った揺れは 0..1)
// 砲台の向き (横・縦)・砲身ごとの撃った揺れ (0..1)・ゴミの口の開き (0..1) は船の中の出来事 (本編の船のタスク) から C# が決める (Ship.aux)
enum Signal { SgPitch, SgYaw, SgRoll, SgBank, SgBoost, SgBrake, SgFire, SgDodge, SgOne, SgAimYaw, SgAimPitch, SgShotA, SgShotB, SgHatch, SgCount };
// Ship.aux の並び (mrp_flt_aux の which)
enum Aux { AxAimYaw, AxAimPitch, AxHatch, AxRear, AxTrunk, AuxCount }; // AxRear = 根を張った化物の体を反らす角度 (度・大技の構え)・AxTrunk = 1 で幹の印の部品を隠す
// 動き方: 軸の周りに回す (度)・軸の点を中心に大きさを変える (0..1)・軸の向きへずらす
enum PartMode { PmRotate = 0, PmScale = 1, PmSlide = 2 };
// 動き方の上の桁: 4 = 強い流れの中ではためく (化物の花びら・Ship.flutter の度で細かく揺れる)・
// 4..23 ビット = 揺れ (PartXfs)・24..31 ビット = ばねで追う時の減衰比 × 100 (0 = ばねを使わず resp の速さで寄るだけ。
// ばねの部品は resp が固有の角振動数 (rad/秒) になり、目標が跳ぶと行き過ぎてから揺れて収まる = 重い肉の揺り返し)
const int PmFlutter = 4;
// 8 = 根を張った化物の幹と地を這う根 (体の下で縦を保つ部品)。映像で体が地面を離れる間は隠し、映像が体に付けて動かす幹に任せる (Ship.aux[AxTrunk])
const int PmTrunk = 8;

// 動く部品 (Blender の書き出しから)。値 = 信号の重み付きの和を lo..hi に切り、resp の速さで追う (0 = すぐ)。
// spin は値に足す一定の回り (度/秒・回り続けるアンテナなど)。parent は先に並ぶ部品の番号 (-1 = 船体) で、親の動きに乗る
struct Part
{
    int32_t mode, parent;
    float pivot[3], axis[3];
    float w[SgCount];
    float lo, hi, resp, spin;
};

struct Model
{
    Sphere sph[MaxSpheres];
    Marker mk[MaxMarkers];
    Part part[MaxParts];
    int32_t mkPart[MaxMarkers]; // 印が乗る部品 (-1 = 船体)。翼の先の砲口は翼と一緒に動く
    int32_t sphN, mkN, partN;
    float bound; // 全部の球を包む球の半径 (粗い当たりの前に見る)
    float drawK; // 形のファイルに対する大きさの倍率 (当たり・印・部品の軸はこの倍率で持ち、シェーダへ渡す部品の動きと跡は形のファイルの大きさへ戻す)
};

struct Snap { double t; float p[3], v[3], q[4]; };

struct Ship
{
    float p[3], v[3], q[4];
    float speed, bank, pitchV, yawV, rollV;
    float boost, boostWait, fireCd;
    float dodgeT, dodgeCd; int32_t dodgeDir;
    float uturnT, uturnCd; float uturnQ0[4];
    float charge, chargeWait;    // 溜め撃ち (撃たずにいると 0→1 に溜まる・撃つと 0 から待ち直し)
    int32_t firePrev, grazed, tailed; // 撃つの前の刻みの押下・この回避で溜めが満ちたか・後ろに敵が付いているか
    int32_t chargeBurst;         // 次の刻みで溜めが満ちた光をはじけさせる
    float hp, hpMax;
    int32_t alive, model, team, remote, muzzleNext;
    Snap snap[MaxSnaps]; int32_t snapN;
    float drawP[3], drawQ[4];
    float sig[SgCount];          // 部品を動かす信号 (刻みごと)
    float partV[MaxParts];       // 部品の今の値 (信号を追った後)
    float firePulse;             // 撃った揺れ (撃つと 1・すぐ減る)
    float aux[AuxCount];         // 船の中から決める部品の目標 (砲台の向き・ゴミの口)
    float shotPulse[2];          // 砲台の砲身ごとの撃った揺れ
    float prevQ[4]; int32_t prevInit; // 遠くの船の回る速さを向きの差から出す
    float cineThr;               // 映像の表が決める噴射の強さ (0..1・0 で火が消える)。cineThrOn が 0 なら速さの信号から決める
    int32_t cineThrOn;
    float thr, ignite, exhAcc, boostPrev; // 噴射の出力 (0..1・目で見る値)・加速の点火の光 (1→0)・噴射の粒の端数・前の刻みの加速の信号
    float bankV, lean, leanV;    // 描く姿の傾きの速さ・機首の上下の寄せ (機体の慣性をばねで追う)
    float jolt[3], joltV[3];     // 被弾・溜め撃ち・点火で受けた回りの揺れ (船の中の軸 x/y/z・描く姿だけ)
    float idleT, brakePrev;
    float poseQ[4];              // 刻みの時点の描く向き (drawQ はこれを刻みの余りの分だけ進めた物)
    float knock[3], knockV[3];   // 被弾で押された描く位置のずれ (世界の向き・描く姿だけ)
    float mzAge, mzBig;          // 主砲を撃ってからの時間 (砲口の閃光)・溜め撃ちなら 1
    uint32_t mzSeed;             // 撃つごとに変わる閃光の形の種
    float tzAge[2];              // 砲台の砲身ごとの撃ってからの時間
    float bumpV[3];              // ビルや化物の体にぶつかって跳ね返る速さ (世界の向き・すぐ減る)
    float bodyT, bodyFxT;        // 化物の体に触れてからの残り (0 より大きい間は触れ続けている扱い)・次に擦れる火花と音を出すまでの残り
    float scrapeT;               // 擦った火花と削れの出来事の間隔
    float touchT;                // ビルに触れてからの残り (0 より大きい間は触れ続けている扱い・新しくぶつかったとしない)
    float slideHitT;             // 動く街に当たってからの残り (0 より大きい間は、動く街の傷を重ねない)
    // 撃たれた跡 (船の中の位置・半径・熱 1→0)。煙と火 (化物は傷から漏れる光と血) はここから出て、シェーダが焦げ跡を描く
    float scarP[MaxScars][3], scarR[MaxScars], scarHeat[MaxScars];
    int32_t scarN, scarNext;
    // 壁で潰れた所 (形の座標の接触点・船体へ押し込む向き・欠けた所の横の広がり・潰れた体積と深さ・他の人へ送った深さ)。
    // シェーダが面より外へ出た船体を面まで押し戻し、潰れた面の陰と剥げた塗装を描く
    float dentP[MaxDents][3], dentA[MaxDents][3], dentR[MaxDents], dentV[MaxDents], dentD[MaxDents], dentSent[MaxDents];
    int32_t dentN;
    float smokeT;
    float abyssV, abyssEmit;     // 化物の光の柱の技の値 (遠くの化物は状態の刻みをなめらかに追う)・粒を出す間隔の残り
    float abyssLen;              // 光の柱が今届いている長さ (ビルに当たるとそこで止まる)・abyssBurn = 棟を焼く削りの溜まり
    float abyssBurn;
    float abyssBlast;            // 柱の当たり所の大きな崩れ (爆ぜ) までの残り
    float abyssHit;              // 柱が物に当たり続けている秒 (0 = 当たっていない・当たり始めの爆ぜを 1 回だけ出す)
    float rear, rearV, jawPrev, beamPrev, chargePrev; int32_t snapped, stagePrev; // 根を張った化物の描く姿: のけぞり (度)・前の刻みの顎と柱・噛んだ突き出しを出したか
    int32_t anchored;            // 根を張って動かない (向きだけ回る)
    float anchorYaw, anchorPitch; // 根を張った形の向き (ラジアン)
    float driveV[3];             // 根を抜いて動く速さ (世界の向き・化物の突進。0 = その場)
    float lagYaw, lagYawV, lagPitch, lagPitchV; // 根を張った形の描く体が狙いに遅れて付いてくる分 (ラジアン・ばね)
    float slipV[3];              // 曲がった後も残る横滑りの速さ (世界の向き・横の摩擦で減る)
    float cruiseK;               // 曲がっている間の巡航の速さの割合 (減速の見た目を出さない基準)
    float partW[MaxParts];       // ばねで追う部品の値の速さ
    // 根を張った化物の体の動きの合図 (その瞬間に 1・すぐ減る)。どれも状態で届く技の値・顎・耐久の変わり目から各自の画面で立てる:
    // 柱を吐いた反動・噛んだ瞬間・柱を吐き終えた後のしおれ・撃たれた怯み・段が上がった時の咆哮
    float recoilP, snapP, spentP, flinchP, roarP;
    float hpPrev;
    float flutter;               // 花びらのはためきの大きさ (度・柱と反動と咆哮で強まる)
    float pull, pullV;           // 描く体の前後のずれ (形の大きさに対する割合・溜めで身を引き、柱の間は踏ん張る)
    float abyssPeak;             // この柱の伸びの山 (伸びが山から下がり始めたら、縮まずに細く薄れて消える)
    // 消えた柱の通り道に残る煙 (柱が出ている間の付け根・向き・長さを控え、消えてから漂わせる)
    float trailP[3], trailD[3], trailL, trailAge;
    int32_t chargeSide;          // 溜めで首を傾ける向き (±1・溜めのたびに替わる)
    // 化物の技で吹き飛ばされる: 当たった瞬間は震えて止まり (strikeT)、その後に押し出しと回りが入る
    float strikeT, strikeK, strikeV[3]; // 押し出しまでの残り・強さ・押し出す速さ (世界の向き)
    // 吹き飛ばされた機体のきりもみ (描く姿だけ・船の中の軸): 向きのずれ・角速度・勢いのまま回り続ける残り。ragOn = 0 なら出していない
    float ragQ[4], ragW[3], ragT; int32_t ragOn;
    float ramT;                  // 突進にはね飛ばされて宙を飛んでいる残り (勢いがすぐには減らず、ビルで跳ねる・自分の船だけ)
    int32_t ramNext;             // 次の押し出しは突進のはね飛ばし
    float stagger;               // 舵が効きにくい残り (横転で立て直せる)
    float thrownT;               // 吹き飛ばされている残り (この間にビルへ当たった傷は軽い)
    float trailAcc;              // 回っている間に散る火花の端数
};

// kind 0 = 戦いの弾・1 = 砲台が小惑星を撃つ光線 (船に当たらず、届いた所で小惑星が砕ける)
// size = 見た目と当たりの太さの倍率 (溜め撃ちは大きい)
struct Bolt { float p[3], v[3]; float age, life; int32_t owner, alive, mine; float dmg; int32_t kind; float size; int32_t whiz; };

struct Event { int32_t kind, a, b, c; float x, y, z, f; };

// 火花・炎・煙・欠片。kind 0 = 丸いにじみ・1 = 速さの向きに伸びる筋・2 = 岩・3 = ゴミ・4 = 噴射のガス (丸いにじみ・カメラのすぐ前で薄くする)・5 = 裂けた外板の破片・6 = 抜けた羽根・
// 7 = 光を受ける煙と灰 (色 = 煙の色 × 隠す量。その場の光の向きで陰が付く)。2・3・5・6 は世界の中で回る立体 (箱と薄い板) として描く。
// 色は乗算済み (rgb = 光・a = 後ろを隠す量)
// g = 重力の加速度 (0 = 浮く粒・重さのある欠片は Gravity で落ちて路面で跳ねる)
struct Particle { float p[3], v[3]; float age, life, s0, s1, drag, g; uint8_t c0[4], c1[4]; int32_t kind, alive; };
const float Gravity = 9.8f; // 場面の 1 = 1 m

// 一瞬だけ周りを照らす光 (砲口の閃光・当たり・爆発)。ship >= 0 なら船の中の位置 lp に付いて動く。key が同じ光は置き換える (-1 = 置き換えない)
const int MaxLights = 8;
const int MaxLateBooms = 8;
const int OutLights = 4; // シェーダへ渡す数 (明るい順)
struct FlashLight { float p[3], lp[3], c[3]; float r, age, life; int32_t ship, alive, key; };

// 崩れていくビル (土煙と落ちる欠片を出し続ける)・燃えているビルの火元 (煙と火の粉)
const int MaxRuins = 8;
const int MaxBurns = 20;
// 崩れている棟。tp = 折れて倒れる棟の動き (mrp_flt_city_topple の out と同じ並び・topple = 0 なら足元から沈む)
struct Ruin { float c[3], half[2], H, age, fallT; int32_t alive, topple; float tp[9]; };
struct Burn { float p[3], n[3], age, life; int32_t bld, alive; }; // life = 燃え尽きる秒 (0 = 棟が崩れるまで)

// 崩れて塊に割れたビルの塊 (向きのある箱の剛体)。state 0 = まだ建っている (動かない・支えを調べる)・1 = 動く・
// 2 = 止まった (動かない当たりとして残る)・3 = 消えた (撃たれて砕けた所)
const int MaxChunks = 1536;
struct Chunk
{
    float p[3], q[4], v[3], w[3], h[3];  // 位置・向き・速さ・角速度・半分の大きさ (塊の中の軸)
    float p0[3], rc, rs;                 // 割れた時の位置と向き (窓の uv をここから出す)
    float invM, invI[3];                 // 重さと回りにくさの逆数 (塊の中の軸)
    float vs, ground, unsup, still;      // 窓の縦の倍率・地面の高さ・支え無しの秒・止まっている秒
    int32_t state, shatter, below, nb[4], bld;
    uint8_t col[4];                      // 棟の頂点の色 (窓の作り)
    uint8_t faces;                       // 外に面した面のビット (-x +x -y +y -z +z の順に 1 2 4 8 16 32)・64 = 細かい欠片 (色 = col)・128 = 鉄筋
    uint8_t seed[3];                     // 割れ口の形の種 (外れた塊は内側の面の側を数枚の面で欠いて描く)
};
// 塊に割れた棟 1 つ (撃たれた所・倒れる向き・層の高さ・塊の範囲)
const int MaxShatters = 32; // 1 棟が落ち着くまで 40 秒ほどかかるので、柱で続けて崩しても足りる数
struct Shatter { float hit[3], dir[2], layerH, age, c[2]; int32_t bld, c0, c1, alive, started, splitLeft, bitsLeft; }; // splitLeft = まだ割ってよい回数・bitsLeft = まだまいてよい細かい欠片の数
// 撃たれて燃えている車 (ビルの火元とは別の枠・古い物から火が収まって焦げた殻だけになる)
const int MaxCarFires = 12;
// 化物が電気を吸う時の放電 (前線の屋上から化物へ・溜めの間は冠のまわり) と、前線で弾ける変電設備の閃光
const int MaxSagArcs = 10;
const int MaxSagFlashes = 8;
struct SagArc { float age, life; float a[3]; uint32_t seed; int32_t kind; };  // a = 始まりの点 (屋上・kind 1 は目からのずれ)
struct SagFlash { float age, life; float p[3]; uint32_t seed; };
struct CarFire { float p[3], age; int32_t alive; };
// 船がぶつかった壁のひび (当たった点・壁の外向きの法線・広がる半径・強さ 0..1)。棟が崩れるとシェーダが描かなくなる
struct Crack { float p[3], n[3], r, k, born; int32_t bld, seed, alive; };
// 船からちぎれて飛ぶ破片 (同じ動きの欠片の粒を 1 つ出し、ここは後ろに煙と火を引くだけ)。model 1 = 化物 (光と血を引く)
struct Frag { float p[3], v[3]; float age, life, drag, emitT; int32_t alive, model; };

// 船に付かない光の柱 (映像など。化物の技の柱と同じ殻で描く)。置いた側が消すまで出続ける。r = 外の光の半径
const int MaxFreeBeams = 2; // C# の MaxFx は 1 本 532 枚で枠を取る
struct FreeBeam { float p[3], d[3], len, r; int32_t on; };

// 花の弾幕 (散る花びらと細い光の筋)。位置と向きは C# が毎フレーム閉じた式から出して渡し、当たりも C# が同じ値で決める。
// ここは受け取った物を描くだけ (花びら = 中の筋で折った板 2 枚・筋 = 細い殻 2 層)
const int MaxPetals = 640, PetalStride = 12; // 位置 3・向き (四元数) 4・長さの半分・幅の割合・折れ (ラジアン)・自分で光る割合・色の番号
const int MaxRays = 64, RayStride = 10;      // 出どころ 3・向き 3・長さ・半径・明るさ 0..1・色の番号
const int RayQuads = 33;                     // 筋 1 本の板の数 (C# の MaxFx の枠もこの数で取る)

struct World
{
    float prm[MaxParams];
    Ship ship[MaxShips];
    Bolt bolt[MaxBolts];
    Model model[MaxModels];
    Event ev[MaxEvents];
    int32_t evN, boltNext, shipN;
    double time;
    float acc;
    float camP[3], camQ[4], camFov, shake, shakeT;
    float camF[3], camU[3];         // カメラの台の向き (船の向きを遅れて追う・曲がると船の横顔が見える)
    uint32_t rng;
    int32_t camInit;
    int32_t latchDodge, latchUTurn; // 押した瞬間の入力 (刻みが回るまで持つ)
    float ear[3]; int32_t earOn;    // 聞く所 (カメラ)。弾がすぐ脇を抜けた出来事に使う
    float view[6];                  // 確かめ用の視点 (yaw・pitch 度・距離・見る点 xyz = 船の中)。距離 0 = 普段の追うカメラ
    Particle part[MaxParticles];
    int32_t partNext;
    float dust[MaxDust][3];
    FlashLight light[MaxLights];
    const CityCol* city;            // 街の当たり (無い場面は null)
    int32_t bodyShip;               // 船がぶつかる化物の番号 + 1 (0 = 体に当たりを持たない場面)
    // 街の帯のずれと升の上下 (描く側と同じ値・添字 = 帯 + 12・升 = (z の帯 + 4) × 9 + (x の帯 + 4))。V = その速さ。slideOn = どれかが 0 でない
    float slideRow[24], slideCol[24], slideLift[81], slideRowV[24], slideColV[24], slideLiftV[81];
    uint8_t slideRise[81];           // 升が上がっている最中だった (止まった瞬間の土煙に使う)
    float slideFxAcc;               // 動く街の土煙を出す間隔の端数
    int32_t slideOn;
    Ruin ruin[MaxRuins];
    Burn burn[MaxBurns];
    int32_t burnNext;
    Chunk chunk[MaxChunks];
    int32_t chunkN, chunkDirty;     // 使った塊の数・このフレームに動いた塊があるか (頂点を書き直す)
    Shatter shatter[MaxShatters];
    float rubbleT;                  // 塊が落ちた音の出来事の間隔
    int32_t splitN;                 // この刻みに割った塊の数 (上限で間引く)
    int32_t debrisBldEv;            // この刻みに塊が隣の棟を削った出来事の数 (上限で間引く)
    float debrisMs;                 // 確かめ用: 最後の刻みの塊の物理の時間
    float debrisAcc;                // 塊の物理は 30 Hz で回す (刻みを溜める)
    int32_t dirtyLo, dirtyHi;       // このフレームに頂点を書き直す塊の範囲 [lo, hi) (変わった塊だけを上げる)
    uint8_t dirty[MaxChunks];       // 塊ごとの印 (範囲の中でも、変わった塊だけを書く)
    uint32_t debrisId;              // 場面ごとの番号 (形の控えが前の場面の物でないか)
    int32_t cornerN;                // 角を控えた塊の数 (動かない塊の角は作った時と割った時だけ控える)
    CarFire carFire[MaxCarFires];
    int32_t carFireNext;
    Frag frag[MaxFrags];
    int32_t fragNext;
    Crack crack[MaxCracks];
    int32_t crackNext;
    float fxScale;                  // 見た目だけの粒の数の倍率 (端末ごと・当たりや同期には関わらない)
    // 化物が電気を吸う前線 (C# の MonsterFx が毎フレーム渡す): 巣の xz・放電の出る前線の半径・放電の強さ・溜めの強さ・閃光の出る前線の半径・閃光の強さ・
    // カメラの所の地面の揺れ (0..3)
    float sag[8];
    // 化物の力が起こす風の場 (C# の MonsterWeather が毎フレーム渡す・場面の座標)。WindAt がこの値から場所ごとの風を出す:
    // 0,1 = 巣の xz・2 = 巣を回る渦の速さ (m/秒・山の所)・3 = 渦が一番速い半径・4 = 巣へ吸い込む (負) / 吹き出す (正) 速さ・
    // 5 = 外へ走る突風の前線の半径 (0 = 無し)・6 = 突風の速さ・7 = 前線の幅・8 = 巣のまわりの吹き下ろしの速さ・9 = 乱れ (0..1)・
    // 10 = 霧雨 (0..1)・11 = 風の速さの上限 (0 = 風なし)
    float wx[12];
    float windAcc[3];               // 見た目の風の流れの積み (霧と塵を場ごと流す・自分の船の所の風を積む)
    float rainAcc;                  // 霧雨の落ちた量の積み
    float quakeT;                 // 地面の揺れの時計 (揺れの形を時刻から作る)
    SagArc sagArc[MaxSagArcs];
    SagFlash sagFlash[MaxSagFlashes];
    float sagArcAcc, sagCrownAcc, sagFlashAcc;
    float camSide;                  // 根を張った化物が柱を溜めて吐く間、カメラが横へ回り込んでいる量 (-1..1)
    // 自分の船が吹き飛ばされた時のカメラ: 押された向きへの揺り戻し・傾き・船を追う遅れ (残り秒)
    float camKick[3], camKickV[3], camRoll, camRollV, camLoose;
    float camRam;                   // 突進にはね飛ばされた船そのものを見ている割合 (0..1)
    // 台本どおりの映像: 軌道の表 (カメラと船の姿勢を決まった刻みで並べた物) を読んで動かす。表は World が写しを持つ
    uint8_t* cine; int32_t cineLen;
    int32_t cineOn;                 // 0 = 無し / 1 = 再生 / 2 = 止めて同じ時刻を見せ続ける
    float cineT, cinePrevT;         // 今の時刻と、出来事を出し終えた時刻 (秒)
    int32_t cineCam, cineShip;      // このフレームに表のカメラを使ったか・表が動かしている船の番号のビット (0 = 無し)
    float cineCamP[3], cineCamQ[4], cineFov;
    FreeBeam freeBeam[MaxFreeBeams];
    float petal[MaxPetals * PetalStride], ray[MaxRays * RayStride];
    int32_t petalN, rayN;
    double fragBurstAt;             // 爆発が尾を引く破片を最後に出した時刻 (続けて起きる爆発で破片と煙の枠を埋めない)
    // 爆発の後に遅れて続く小さな爆発 (弾薬や燃料に火が回る)。at = 起きる時刻
    struct { float p[3], v[3]; double at; float sc; int32_t alive; } lateBoom[MaxLateBooms];
    float wreckV[3]; double wreckAt; // 直前に落ちた船の速さ (その船の爆発の火と煙が少し流れる)
    float rainCamP[3], rainCamV[3]; int32_t rainCamOk; // 映像のカメラの前のフレームの位置と速さ (雨の筋の向き)
};

// 塊の細かさ (端末の粒の倍率 0.3..1)。塊の動きは端末ごとの見た目なので、余裕の小さい端末は層を厚くして塊の枠と割れる回数を減らす
inline float DebrisDetail(const World* w) { return w->fxScale < 0.3f ? 0.3f : (w->fxScale > 1.0f ? 1.0f : w->fxScale); }
inline int ChunkCap(const World* w) { return (int)(MaxChunks * DebrisDetail(w)); }

// 塊 [lo, hi) の頂点を次のフレームに書き直す
inline void MarkChunks(World* w, int lo, int hi)
{
    if (lo < w->dirtyLo) w->dirtyLo = lo;
    if (hi > w->dirtyHi) w->dirtyHi = hi;
    for (int i = lo; i < hi; i++) w->dirty[i] = 1;
    w->chunkDirty = 1;
}

// 自分の船の入力 (-1..1)
struct Input
{
    float pitch, yaw, roll;
    int32_t fire, boost, brake, dodge, uturn;
};

#pragma pack(push, 4)
struct FrameArgs
{
    World* w;
    float dt;
    int32_t local;          // 自分が操る船の番号 (-1 = 見ているだけ)
    Input in;
    double now;             // 試合の時刻 (遠くの船の補間に使う)
    // 出力 (C# の固定の配列)
    float* shipOut;         // 船ごとに 8 個 = 位置 3・四元数 4・見えるか 1
    float* camOut;          // 位置 3・四元数 4・視野角 1
    uint8_t* boltVerts;     // 弾の頂点 (BoltStride バイトずつ・1 発 4 頂点)
    int32_t boltCap;        // 書ける発数
    int32_t boltPrev;       // 前のフレームに書いた発数 (それより後ろを潰す)
    int32_t boltN;          // 書いた発数
    Event* evOut;           // 出来事
    int32_t evCap, evN;
    float* hud;             // 速さ・加速の残り・耐久・回避の待ち・宙返りの待ち・揺れ・溜め・後ろに付かれた・噴射の出力・姿勢制御の噴射の強さ・根を張った化物が体を回す強さ (11 個)
    int32_t steps;          // 回した固定刻みの数
    uint8_t* fxVerts;       // 火花・炎・煙・塵の頂点 (弾と同じ形・1 枚 4 頂点)
    int32_t fxCap, fxPrev, fxN;
    float* partOut;         // 部品の動き (PartShips 隻 × MaxParts 個 × 8 = 四元数 4・ずれ 3・大きさ 1)。シェーダの配列へそのまま
    float* lightOut;        // 照らす光 OutLights 個 × 8 = 位置 3・届く距離 1・色 × 明るさ 3・0。シェーダの配列へそのまま
};
#pragma pack(pop)

const int BoltStride = 24; // 位置 float3 + 色 unorm8x4 + uv float2
}
