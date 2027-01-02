using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using AmongUs.Data;
using BepInEx.Configuration;
using MoreRolesPlus.Fx;
using MoreRolesPlus.UI;
using UnityEngine;

namespace MoreRolesPlus.Menu;

// ログインボーナス (すごろく)。期間の間、メインメニューへ来た日ごとに提灯が 1 つ灯り、コマが 1 マス進む。止まったマスの着せ替えがもらえる。
// どこまで進んだか・何をもらったかは MRP のサーバーが決めて記録する (日付もサーバーの日本時間)。ここは聞いて見せるだけ。
// サーバーにつながらない間は進まず、後で聞き直す。もらった物の控えを端末に置き、つながらない時も自分は着られる。
// ほかの人が着てよいかも、フレンドコードのハッシュでサーバーに聞く
internal static class LoginBonus
{
    private const int Goal = 9;

    // 弔いのヴェールセット = ヴェールとドレス。マスと日付の決まりはサーバーの設定と揃える
    private sealed record Prize(int Square, string Icon, string Name, string When, string[] Skins);
    private static readonly Prize[] AllPrizes =
    {
        new(1, "notice_duel_samurai", "LoginBonus.Samurai", "LoginBonus.SamuraiSub", new[] { MrpCosmetics.SamuraiId }),
        new(Goal, "notice_duel_veil", "LoginBonus.Veil", "LoginBonus.VeilSub", new[] { MrpCosmetics.MournVeilId, MrpCosmetics.MournDressId }),
    };

    // 提灯の真ん中と、コマが乗る上の縁までの高さ (bonus_board.jpg の px。絵の台本が書き出す数と同じ)
    private static readonly Vector2[] Spots =
    {
        new(120, 300), new(238, 330), new(356, 345), new(474, 335), new(592, 305), new(710, 280), new(828, 285), new(946, 315), new(1110, 300),
    };
    private const float StandUp = 47f, StandUpGoal = 68f, LitW = 164f, LitWGoal = 240f;
    private const float StepDelay = 0.7f, StepSec = 0.34f, HopHigh = 0.32f, CrewHigh = 0.62f;

    private const float RetryNet = 60f, RetryNone = 600f, WaitCode = 25f; // 秒: 答えが無い時・サーバーに口が無い時・フレンドコードを待つ長さ
    private const float OwnerKeep = 300f;

    private static ConfigEntry<string> _state, _got;
    private static readonly HashSet<string> Got = new();
    private static bool _busy, _force;
    private static DateTime _day;          // サーバーに聞いた日 (端末の日付。替わったら聞き直す)
    private static string _sentCode;       // サーバーに伝えたフレンドコードのハッシュ
    private static float _nextAsk, _menuAt = -1f;
    private static string _event = "", _error = "";
    private static int _square = -1;       // サーバーの答え (-1 = まだ)

    private static int _from, _to, _shown;
    private static bool _walking;
    private static readonly SpriteRenderer[] Lit = new SpriteRenderer[Goal];
    private static Transform _crew;
    private static Vector3 _crewOffset;

    internal static void Bind(ConfigFile cfg)
    {
        _state = cfg.Bind("LoginBonus", "Shown", "", "ログインボーナスの窓で見た所まで (催しの名前:マス)");
        _got = cfg.Bind("LoginBonus", "Items", "", "ログインボーナスでもらった着せ替えの控え (正しい記録は MRP のサーバー)");
        SetGot(_got.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static void SetGot(IEnumerable<string> ids)
    {
        Got.Clear();
        foreach (string id in ids) if (Gives(id)) Got.Add(id);
        string s = string.Join(",", Got);
        if (_got.Value != s) _got.Value = s;
    }

    // もらった着せ替えか (自分)
    internal static bool Has(string skin) => Got.Contains(skin);

    // ログインボーナスで配っている着せ替えか
    internal static bool Gives(string skin)
    {
        foreach (var p in AllPrizes) if (Array.IndexOf(p.Skins, skin) >= 0) return true;
        return false;
    }

    private static int Shown
    {
        get
        {
            string[] p = _state.Value.Split(':');
            return p.Length == 2 && p[0] == _event && int.TryParse(p[1], out int n) ? Math.Clamp(n, 0, Goal) : 0;
        }
        set => _state.Value = _event + ":" + value;
    }

    // ---- ほかの人が着てよいか ----
    private static readonly Dictionary<string, (HashSet<string> Skins, float Until)> Owners = new(); // フレンドコード → もらった物 (null = 聞けなかった)
    private static readonly HashSet<string> Asking = new();
    private static readonly List<string> AskNext = new();
    private static float _askAt;

    // null = まだ分からない (サーバーに聞いている)。サーバーに聞けない時は、見えなくならないように信じる
    internal static bool? OwnedBy(string friendCode, string skin)
    {
        if (!Gives(skin)) return false;
        if (string.IsNullOrEmpty(friendCode)) return null;
        string fc = Normal(friendCode);
        if (Owners.TryGetValue(fc, out var o) && Time.realtimeSinceStartup < o.Until) return o.Skins == null || o.Skins.Contains(skin);
        if (Asking.Add(fc)) { AskNext.Add(fc); if (AskNext.Count == 1) _askAt = Time.realtimeSinceStartup + 0.3f; }
        return null;
    }

    private static string Normal(string friendCode) => friendCode.Trim().Replace(':', '#').ToLowerInvariant();
    private static string Hash(string fc) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("mrp-bonus:" + fc))).ToLowerInvariant();

    // 同じ頃に入った人の分は 1 回にまとめて聞く
    private static void AskOwners()
    {
        if (AskNext.Count == 0 || Time.realtimeSinceStartup < _askAt) return;
        var codes = AskNext.ToArray();
        AskNext.Clear();
        Net.MrpAccount.BonusOwners(Array.ConvertAll(codes, Hash), (v, error) =>
        {
            float until = Time.realtimeSinceStartup + OwnerKeep;
            foreach (string fc in codes)
            {
                HashSet<string> skins = null;
                if (v is { } x && x.TryGetProperty("owners", out var all) && all.TryGetProperty(Hash(fc), out var list))
                {
                    skins = new HashSet<string>();
                    foreach (var id in list.EnumerateArray()) skins.Add(id.GetString() ?? "");
                }
                Owners[fc] = (skins, until);
                Asking.Remove(fc);
            }
            if (error != null) Plugin.Logger.LogInfo($"[bonus] owners: {error}");
        });
    }

    // ---- サーバーに聞く ----
    private static void AskServer()
    {
        if (_busy || !MenuSkin.InMenu() || Net.JoinLink.Waiting || LaunchFilm.On) return;
        float now = Time.realtimeSinceStartup;
        if (_menuAt < 0f) _menuAt = now;
        if (now < _nextAsk) return;
        string code = Dev.DevUsers.LocalFriendCode;
        string fc = string.IsNullOrEmpty(code) ? null : Hash(Normal(code));
        if (_day == DateTime.Now.Date && (fc == null || fc == _sentCode)) { _nextAsk = now + 1f; return; }
        // ログインが済むまで少し待つ (フレンドコードが無いと、ほかの人の画面で着て見えない)
        if (fc == null && now - _menuAt < WaitCode) { _nextAsk = now + 1f; return; }
        _busy = true;
        var day = DateTime.Now.Date;
        Net.MrpAccount.ClaimBonus(fc, (v, error) =>
        {
            _busy = false;
            _error = error ?? "";
            if (v is not { } x)
            {
                _nextAsk = Time.realtimeSinceStartup + (error is "not_found" or "http_404" ? RetryNone : RetryNet);
                Plugin.Logger.LogInfo($"[bonus] claim: {error}");
                return;
            }
            _day = day;
            _sentCode = fc;
            _event = x.GetProperty("event").GetString() ?? "";
            _square = Math.Clamp(x.GetProperty("square").GetInt32(), 0, Goal);
            var ids = new List<string>();
            foreach (var id in x.GetProperty("skins").EnumerateArray()) ids.Add(id.GetString() ?? "");
            SetGot(ids);
            Plugin.Logger.LogInfo($"[bonus] {_event} {x.GetProperty("today").GetString()} square={_square} shown={Shown}");
        });
    }

    // 札 (お知らせとこの窓で共通)
    internal static PictureWindow.Item[] Prizes()
    {
        var list = new PictureWindow.Item[AllPrizes.Length];
        for (int i = 0; i < list.Length; i++)
        {
            var p = AllPrizes[i];
            list[i] = new(p.Icon, new Text(Array.TrueForAll(p.Skins, Has) ? "LoginBonus.Got" : p.When), new Text(p.Name));
        }
        return list;
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (_walking) { Walk(); return; }
        AskOwners();
        AskServer();
        if (_square < 0 || !_force && _square <= Shown) return;
        // 映像とお知らせが先。招待のリンクから開いた時は、部屋から戻った後に出す
        if (LaunchNotice.Pending || ModNews.Pending || Net.JoinLink.Waiting || !PictureWindow.CanOpen()) return;
        int from = Math.Min(Shown, _square);
        _force = false;
        Shown = _square;
        Show(from, _square);
    }

    private static void Show(int from, int to)
    {
        if (!PictureWindow.Open("Bonus", "bonus_board", Prizes(), Closed)) return;
        var sizer = PictureWindow.Sizer;
        PictureWindow.Label(sizer, new Text("LoginBonus.Title"), PictureWindow.At(56f, 52f, -1f), 3.6f, 2.6f, Ink);
        PictureWindow.Label(sizer, new Text("LoginBonus.Until"), PictureWindow.At(58f, 100f, -1f), 3.6f, 1.3f, Ink);
        for (int i = 0; i < Goal; i++)
        {
            var art = PictureWindow.Load("bonus_lit_" + (i + 1), "png");
            var sr = PictureWindow.Picture("Lit", sizer, art, 0f);
            float k = (i == Goal - 1 ? LitWGoal : LitW) / 1280f * PictureWindow.ScreenW / art.bounds.size.x;
            sr.transform.localScale = FxMath.V3(k, k, 1f);
            sr.transform.localPosition = PictureWindow.At(Spots[i].x, Spots[i].y, -0.2f);
            sr.color = FxMath.Rgba(1f, 1f, 1f, i < from ? 1f : 0f);
            Lit[i] = sr;
        }
        int c = DataManager.Player.Customization.Color;
        var colors = Palette.PlayerColors;
        var crew = CrewArt.Place(sizer, 0, colors[c >= 0 && c < colors.Length ? c : 0], Vector3.zero, CrewHigh, sizer.gameObject.layer, 0);
        _crew = crew ? crew.transform : null;
        _crewOffset = _crew ? _crew.localPosition : Vector3.zero;
        _from = from;
        _to = to;
        _shown = from;
        _walking = to > from;
        Stand(from, 0f);
    }

    private static readonly Color Ink = new(1f, 0.93f, 0.8f, 1f); // 行灯の明かりの色

    private static Vector3 Spot(int square)
    {
        // 0 = まだ始めていない (1 マス目の左の外)
        var s = square > 0 ? Spots[square - 1] : FxMath.V2(Spots[0].x - 118f, Spots[0].y);
        return PictureWindow.At(s.x, s.y - (square == Goal ? StandUpGoal : StandUp), -0.6f);
    }

    // square のマスから次のマスへ k (0〜1) だけ跳んだ所
    private static void Stand(int square, float k)
    {
        if (!_crew) return;
        var a = Spot(square);
        if (k > 0f)
        {
            var b = Spot(square + 1);
            a = FxMath.V3(a.x + (b.x - a.x) * k, a.y + (b.y - a.y) * k + 4f * HopHigh * k * (1f - k), a.z);
        }
        _crew.localPosition = FxMath.V3(a.x + _crewOffset.x, a.y + _crewOffset.y, a.z);
    }

    private static void Walk()
    {
        if (!PictureWindow.On) { _walking = false; return; }
        float t = (PictureWindow.Age - StepDelay) / StepSec;
        if (t < 0f) return;
        int done = Math.Min((int)t, _to - _from);
        while (_shown < _from + done)
        {
            _shown++;
            Lit[_shown - 1].color = Color.white;
            // 賞品のマスは鈴の音をはっきり、ほかは控えめに
            bool prize = Array.Exists(AllPrizes, p => p.Square == _shown);
            if (prize || _shown == _to) Hearing.Self("hall_orin", prize ? 0.7f : 0.35f);
        }
        if (_shown >= _to) { _walking = false; Stand(_to, 0f); return; }
        Stand(_shown, t - (int)t);
    }

    private static void Closed()
    {
        _walking = false;
        _crew = null;
        Array.Clear(Lit);
    }

    static LoginBonus()
    {
        Bridge.TestBridge.Register("bonus", "[show | reset | sync | owner <フレンドコード>] ログインボーナス: 状態 / 窓を出す / 見た所を忘れる / サーバーに聞き直す / その人がもらった物", (args, reply) =>
        {
            string[] a = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (a.Length > 0 ? a[0] : "")
            {
                case "show": _force = true; break;
                case "reset": _state.Value = ""; break;
                case "sync": _day = default; _nextAsk = 0f; Owners.Clear(); break;
                case "owner" when a.Length > 1:
                    foreach (var p in AllPrizes) foreach (string id in p.Skins) reply($"OWNER {id} {OwnedBy(a[1], id)?.ToString() ?? "asking"}");
                    break;
            }
            reply($"OK bonus square={_square} shown='{_state.Value}' got='{_got.Value}' code={(_sentCode != null ? "sent" : "none")} busy={_busy} error='{_error}' on={PictureWindow.On} walking={_walking}");
        });
    }
}
