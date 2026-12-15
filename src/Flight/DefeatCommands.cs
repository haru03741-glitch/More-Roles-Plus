using System;

namespace MoreRolesPlus.Flight;

// 化物が勝った後の映像の確認用コマンド
internal static class DefeatCommands
{
    public static void Register()
    {
        Bridge.TestBridge.Register("defeat", "[play [brief]|stop|seen <番号>|bounds [形]] 化物が勝った後の映像をこの端末だけで流す (試合は終えない)・stop = やめる・seen = 見た記録を書き換える・bounds = 3D の形の外枠・引数なし = 状態", (args, reply) =>
        {
            var a = args.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) { reply($"OK {DefeatFilm.Stat()} {DefeatShip.Stat()}"); return; }
            switch (a[0])
            {
                case "play":
                    bool ok = DefeatFilm.Practice(a.Length > 1 && a[1] == "brief");
                    reply((ok ? "OK " : "ERR refused ") + DefeatFilm.Stat());
                    return;
                case "stop":
                    DefeatFilm.Stop();
                    reply("OK " + DefeatFilm.Stat());
                    return;
                case "bounds":
                    // 形の外枠 (映像の台本が船の表面に物を置く時の寸法)。p<番号> = 映像の置き物
                    string id = a.Length > 1 ? a[1] : "0";
                    var model = id.StartsWith('p') && int.TryParse(id[1..], out int pm) ? ModelBank.GetProp(pm) : int.TryParse(id, out int sm) ? ModelBank.Get(sm) : null;
                    reply(model == null ? "ERR none" : $"OK min={model.Min} max={model.Max}");
                    return;
                case "seen":
                    if (a.Length > 1 && int.TryParse(a[1], out int v)) Plugin.DefeatFilmSeen.Value = v;
                    reply($"OK seen={Plugin.DefeatFilmSeen.Value}");
                    return;
            }
            reply("ERR usage: defeat [play [brief]|stop|seen <n>]");
        });
    }
}
