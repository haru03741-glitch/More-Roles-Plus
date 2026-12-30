using System;

namespace MoreRolesPlus;

// 毎フレーム順に呼ぶ処理の一覧。1 つが例外を出しても、後ろの処理 (能力・ボタン・RPC の送信など) は止めずに続ける
internal sealed class Steps
{
    private const int LogEvery = 3000; // 同じ処理が出し続ける時は、最初の 1 回とこの回数ごとにだけログに書く

    private readonly string _name;
    private readonly Action[] _all;
    private readonly int[] _failed;

    internal Steps(string name, params Action[] all)
    {
        _name = name;
        _all = all;
        _failed = new int[all.Length];
    }

    internal void Run()
    {
        var all = _all;
        int i = 0;
        while (i < all.Length)
        {
            try
            {
                for (; i < all.Length; i++) all[i]();
            }
            catch (Exception e)
            {
                Failed(i, e);
                i++;
            }
        }
    }

    private void Failed(int i, Exception e)
    {
        int n = _failed[i]++;
        if (n % LogEvery != 0) return;
        var m = _all[i].Method;
        Plugin.Logger.LogError($"{_name}: {m.DeclaringType?.Name}.{m.Name} failed (x{n + 1}): {e}");
    }
}
