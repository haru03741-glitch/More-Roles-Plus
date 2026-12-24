using MoreRolesPlus.Fx;

namespace MoreRolesPlus.Flight;

// 儀式か乗り込みが始まったら、この後の映像と戦いで初めて使う音・絵・3D の形を、少しずつ先に読んでおく
// (使う瞬間に読むと、映像の始まりや最初の一鳴きで画面が止まる)。起動中 1 回だけ (読んだ物は持ち続ける)
internal static class BattleWarm
{
    private static bool _done;

    // 早く使う順
    private static readonly string[] Sounds =
    {
        "hall_orin", "station_up", "ship_lurch_creak", "abyss_quake", "battle_hull_creak",
        // 映像 (3D に入った瞬間から鳴る物が先)
        "abyss_presence", "flight_turn_loop", "abyss_body", "abyss_turn", "flight_bank_1", "flight_bank_2", "abyss_bite", "abyss_bite_m",
        "abyss_quake_m", "grip_stop", "retreat_look",
        // 隠れる段
        "hide_siren_up", "hide_alarm", "hide_siren_down", "hide_caught", "hide_lid", "hide_breath", "rite_roots_burst", "rite_orin",
        // 戦い
        "abyss_charge", "abyss_beam", "abyss_beam_arc", "abyss_rage", "abyss_cut", "abyss_flinch", "hull_groan", "grip_lift", "grip_slide", "bloom_higan",
        "bloom_kiku", "bloom_sange", "rite_roots_crawl", "rite_curtain_fall", "rite_curtain_close", "rite_coffin_gather",
        "rite_coffin_seal", "rite_procession_form", "rite_procession_march", "retreat_call",
    };

    internal static void Begin()
    {
        if (_done) return;
        _done = true;
        if (ShipSwap.Needed)
        {
            MapMelt.Warm();
            DropshipLift.Warm();
            Hangar.Warm();
            SkeldDock.Warm();
            Preload.Step(MapEngines.Warm); // 噴射の絵は DropshipLift と同じ物も使うので、そちらが受け取ってから頼む
        }
        for (int i = 0; i < 5; i++) Preload.Sound(Sounds[i]);
        CrewFlip.Warm("brace");
        HideShow.Warm();
        ModelBank.Warm(0);
        ModelBank.Warm(1);
        ModelBank.Warm(ModelBank.Drone);
        ModelBank.WarmRite();
        if (ShipSwap.Needed)
        {
            for (int m = ModelBank.Dropship; m < ModelBank.Count; m++) ModelBank.Warm(m);
        }
        for (int i = 5; i < Sounds.Length; i++) Preload.Sound(Sounds[i]);
    }
}
