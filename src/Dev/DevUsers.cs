using System;
using System.Collections.Generic;

namespace MoreRolesPlus.Dev;

// 開発者の名簿。中身は DevUsers.Local.cs (リポジトリに入れない) が PopulateCodes で詰める。
// 無いビルドでは名簿は空で、誰も開発者にならない。
// 開発者かどうかは必ず「自分のフレンドコードが名簿にあるか」で決める (名簿が空でないこと自体では開かない)。
internal static partial class DevUsers
{
    static partial void PopulateCodes(HashSet<string> codes);
    // 持ち主を決めた着せ替え (着せ替えの名前 → 着てよい人のフレンドコード)
    static partial void PopulateSkinOwners(Dictionary<string, HashSet<string>> owners);

    private static readonly HashSet<string> Codes;
    private static readonly Dictionary<string, HashSet<string>> SkinOwners = new();
    private static bool _resolved, _amDev;

    static DevUsers()
    {
        Codes = new(StringComparer.OrdinalIgnoreCase);
        PopulateCodes(Codes);
        PopulateSkinOwners(SkinOwners);
    }

    // その人がこの着せ替えを着てよいか。名簿に無い着せ替えは誰も着られない
    public static bool OwnsSkin(string skinId, string friendCode)
        => !string.IsNullOrEmpty(friendCode) && SkinOwners.TryGetValue(skinId, out var set) && set.Contains(friendCode.Replace(':', '#'));

    public static bool AmSkinOwner(string skinId)
    {
        if (SkinOwners.Count == 0) return false;
        string fc = LocalFriendCode;
        return OwnsSkin(skinId, fc);
    }

    // 名簿が空のビルドで毎フレームの確認をすぐ終えるためだけに使う (開発者かどうかの判定には使わない)
    public static bool HasList => Codes.Count > 0;
    public static bool IsResolved => _resolved;

    public static bool IsDev(string friendCode)
        => !string.IsNullOrEmpty(friendCode) && Codes.Contains(friendCode.Replace(':', '#'));

    public static string LocalFriendCode
        => EOSManager.InstanceExists ? EOSManager.Instance.FriendCode : null;

    // 自分が開発者か。フレンドコードはログイン後に決まるので、空の間は毎回引き、決まったら覚える
    // (読むたびにゲーム側の文字列が複製されるので、決まった後は読まない)
    public static bool AmDev
    {
        get
        {
            if (_resolved || Codes.Count == 0) return _amDev;
            string fc = LocalFriendCode;
            if (string.IsNullOrEmpty(fc)) return false;
            _resolved = true;
            _amDev = IsDev(fc);
            Plugin.Logger.LogInfo($"dev: {(_amDev ? "on" : "off")}");
            return _amDev;
        }
    }
}
