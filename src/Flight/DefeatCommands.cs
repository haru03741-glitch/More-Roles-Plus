using System;

namespace MoreRolesPlus.Flight;

// 化物が勝った後の映像の確認用コマンド
internal static class DefeatCommands
{
    public static void Register()
    {
        Bridge.TestBridge.Register("defeat", "[play [brief]|stop|seen <番号>] 化物が勝った後の映像をこの端末だけで流す (試合は終えない)・stop = やめる・seen = 見た記録を書き換える・引数なし = 状態", (args, reply) =>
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
                case "seen":
                    if (a.Length > 1 && int.TryParse(a[1], out int v)) Plugin.DefeatFilmSeen.Value = v;
                    reply($"OK seen={Plugin.DefeatFilmSeen.Value}");
                    return;
            }
            reply("ERR usage: defeat [play [brief]|stop|seen <n>]");
        });
    }
}
