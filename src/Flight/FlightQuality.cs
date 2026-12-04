using System;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の見た目の細かさ (端末ごと)。変えてよいのは見た目だけの粒の数と、崩れたビルの塊の細かさ (塊の動きはもともと端末ごと) だけで、
// 当たり・潰れ・ひび・同期は全端末で同じにする
// (席が PC・化物の人がスマホでも同じ傷が出るように)。
// Android (スマホ・Android アプリとして動く Chromebook) は C++ の部品が arm64 で、CPU と描画の余裕が PC より小さいので粒を減らす。
// 確かめ用に bridge の flight quality <倍率> で上書きできる
internal static class FlightQuality
{
    internal static float Override = -1f;

    internal static float FxScale => Override > 0f ? Math.Min(Override, 1f) : (OperatingSystem.IsAndroid() ? 0.55f : 1f);

    // シェーダの細かさ (1 = ひびの枝・同心のひび・潰れのしわの傾きまで描く・0 = 省く)。粒の倍率が 0.8 未満なら省く
    internal static float Detail => FxScale >= 0.8f ? 1f : 0f;
}
