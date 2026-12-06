using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;

namespace MoreRolesPlus.Core;

// BepInEx が今書いているログファイルの道筋。LogOutput.log を書けない時 (ほかの道具が開いたままの時など) は LogOutput.log.1 などへ書くので決め打ちしない
internal static class BepLogPath
{
    public static string Current
    {
        get
        {
            try
            {
                var disk = BepInEx.Logging.Logger.Listeners.OfType<DiskLogListener>().FirstOrDefault();
                TextWriter w = disk?.LogWriter;
                // 書き手は TextWriter.Synchronized で包まれているので、中の StreamWriter を取り出す
                if (w != null && w is not StreamWriter)
                    w = w.GetType().GetField("_out", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(w) as TextWriter ?? w;
                if (w is StreamWriter { BaseStream: FileStream fs }) return fs.Name;
            }
            catch { }
            return Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log");
        }
    }

    // 溜まっている分を書き出す (読む直前に呼ぶ)
    public static void Flush()
    {
        try { BepInEx.Logging.Logger.Listeners.OfType<DiskLogListener>().FirstOrDefault()?.LogWriter?.Flush(); }
        catch { }
    }
}
