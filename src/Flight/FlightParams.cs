using System.Globalization;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の調整の値。並びは C++ の flt::Param と同じ (足す時は両方の最後に足す)。
// 単位: 速さ = 単位/秒・角速度 = 度/秒・時間 = 秒・応答 = 1/秒 (大きいほど早く追いつく)
internal static class FlightParams
{
    internal static readonly (string Name, float Value)[] Table =
    {
        ("cruise", 42f), ("boost", 88f), ("brake", 18f), ("speedResp", 2.6f),
        ("pitchRate", 95f), ("yawRate", 80f), ("rollRate", 220f), ("turnResp", 9f), ("bankMax", 55f), ("bankResp", 7f),
        ("boostMax", 1f), ("boostDrain", 0.42f), ("boostRegen", 0.3f), ("boostDelay", 0.6f),
        ("boltSpeed", 260f), ("boltLife", 1.5f), ("boltInterval", 0.11f), ("boltLen", 12f), ("boltWidth", 0.7f), ("boltDamage", 4f),
        ("camDist", 62f), ("camHeight", 21f), ("camLag", 7.5f), ("camLook", 95f), ("camSteer", 9f), ("fov", 62f), ("fovBoost", 14f), ("fovResp", 5f),
        ("arena", 900f), ("arenaTurn", 2.5f),
        ("dodgeTime", 0.42f), ("dodgeSide", 9f), ("dodgeCool", 1.1f),
        ("shakeHit", 0.12f), ("shakeHurt", 0.9f), ("shakeDecay", 7f), ("interpDelay", 0.12f), ("extrapMax", 0.35f),
        ("uturnTime", 1.25f), ("uturnCool", 2.5f), ("converge", 120f),
        ("dustCell", 180f), ("dustStreak", 0.06f), ("dustAlpha", 0.8f),
        ("chargeTime", 1.1f), ("chargeDelay", 0.35f), ("chargeDamage", 48f), ("chargeScale", 4.5f), ("chargeRecover", 0.4f),
        ("grazeDist", 10f), ("tailDist", 200f), ("tailCone", 0.75f),
        ("flameLen", 30f), ("flameWidth", 2.9f), ("flameGlow", 1.25f), ("exhRate", 34f), ("exhSpeed", 55f), ("exhLife", 0.7f), ("igniteShake", 0.35f), ("rcsRate", 45f), ("rcsSpeed", 22f),
        ("bankDamp", 1f), ("pitchLean", 9f), ("idleSway", 0.6f), ("camTurn", 6f), ("dodgeYaw", 14f), ("dodgeEase", 2.4f),
        ("joltHit", 2.2f), ("joltFreq", 13f), ("joltDamp", 0.9f), ("kickBoost", 1.6f), ("kickCharge", 2.8f), ("uturnCamBack", 0.35f), ("knock", 25f),
        ("timeScale", 1f), // 確かめ用: 時間の速さ (0.1 = 10 倍遅く)
        ("floorY", -1e6f), ("floorMargin", 70f), ("dustRed", 0f), ("enemyWarm", 0f), // 飛べる高さの下限 (場所が決める・-1e6 = 無し)・引き起こしを始める高さ・塵の色 (0 = 青白い宇宙・1 = 赤い街の明かり)・敵の弾を琥珀色に (赤い街の上で読めるように)
        ("crashSpeed", 26f), ("crashDamage", 22f), ("crashBounce", 0.15f), ("scrapeDamage", 2f), ("scrapeDrag", 2.5f), ("scrapeTurn", 70f), // ビル: 壁へ向かう速さがこれを超えると正面衝突・その削れ (全速の正面・速さの 2 乗で減る)・跳ね返り係数 (壁に垂直な速さに掛ける)・擦る削れ (毎秒)・擦る減速・機首が壁に沿う速さ (度/秒)
        ("groundY", -1e6f), // 弾が止まる地面の高さ (街の場面だけ・-1e6 = 無し)
        ("carTime", 1f), // 確かめ用: 夜の街の車の時計の速さ (シムは読まない)
        ("anchorTurn", 34f), ("anchorPitch", 24f), ("anchorPitchMax", 75f), // 根を張った形 (街の化物): 左右に回る速さ・照準の上下の速さ (度/秒)・照準の上向きの上限 (度)
        ("anchorPitchDown", 30f), // 根を張った形の照準の下向きの上限 (度・体は上下を向かず照準と柱だけが向く)
        ("crashFriction", 0.55f), ("crashSpin", 1f), // ビルにぶつかった時の摩擦係数 (斜めに当たると壁に沿う速さが減る)・当たり所で船の向きが回る強さ (0 = 回らない)
        ("grip", 7f), ("boostTurn", 0.8f), ("turnBleed", 0.1f), // 横滑りが機首の向きへ揃う速さ (1/秒・0 = 滑らない)・全開の加速の時の曲がる速さの倍率・全開で曲がった時に落ちる速さの割合
        ("anchorAccel", 70f), ("anchorLag", 0.12f), ("anchorBank", 9f), // 根を張った形: 回る速さが変わる速さの上限 (度/秒²・0 = なし)・体が狙いに遅れる秒・回る向きへ傾く角度 (度)
        ("camTilt", 1f), ("shakeK", 1f), // カメラが船の横転に合わせて傾く割合 (0 = 地平線を水平に保つ)・カメラの揺れの倍率 (端末ごとの見え方の設定が上書きする)
        ("mist", 0f), // 街の低い所に漂う霧の塊の濃さ (0 = 出さない・街の場面と加速の演出の強さが決める)
        // 根を張った形の上下: 1 = マウスの上下の位置がそのまま狙う角度 (中心で正面へ戻る)・0 = 位置が回る速さ (戻らず上限まで回り切る)・
        // 狙う角度へ寄る速さ (1/秒)・カメラの台が上下の狙いに付いて回る割合 (1 = 体の前と上に全部付く)
        ("anchorAim", 1f), ("anchorAimResp", 3f), ("anchorCam", 0.4f),
        // 化物の技で吹き飛ばされる: 押し出す速さ (強さ 1 あたり・動く距離 = これ / 5)・機体が回る速さ (rad/秒)・当たった瞬間に震えて止まる秒・
        // 舵が効きにくい秒 (強さ 1 あたり・横転で立て直せる)・吹き飛ばされている間のビルの傷の割合・カメラの揺り戻しと傾きの倍率
        ("strikeLaunch", 560f), ("strikeSpin", 11f), ("strikeStop", 0.09f), ("strikeStagger", 0.6f), ("strikeCrash", 0.35f), ("strikeCam", 1f),
        // 船の普段の弾がビルを削る割合 (溜め撃ちは 1 のまま)
        ("boltBldMul", 0.25f),
        // 煙・土煙・火の玉の描き方 (1 = 流体シミュレーションを焼いた連番・0 = 前の球の描き方。確かめの見比べ用)
        ("smokeLook", 1f),
        // 突進にはね飛ばされる: 飛ばす速さ (強さ 1 あたり)・勢いが減る割合 (1/秒・小さいほど遠くへ飛ぶ)・宙を飛んでいる秒 (横転で早く立て直せる)
        ("ramLaunch", 640f), ("ramDrag", 1.9f), ("ramTime", 1.1f),
    };

    internal static readonly float[] Values = MakeValues();

    private static float[] MakeValues()
    {
        var v = new float[128]; // flight.h の MaxParams と同じ長さ
        for (int i = 0; i < Table.Length; i++) v[i] = Table[i].Value;
        return v;
    }

    internal static int Find(string name)
    {
        for (int i = 0; i < Table.Length; i++)
            if (Table[i].Name == name) return i;
        return -1;
    }

    internal static float Get(string name)
    {
        int i = Find(name);
        return i < 0 ? 0f : Values[i];
    }

    internal static bool Set(string name, string value)
    {
        int i = Find(name);
        if (i < 0 || !float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) return false;
        Values[i] = f;
        return true;
    }

    internal static string Dump()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < Table.Length; i++) sb.Append(Table[i].Name).Append('=').Append(Values[i].ToString("0.###", CultureInfo.InvariantCulture)).Append(' ');
        return sb.ToString();
    }
}
