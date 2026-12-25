using System;
using System.Collections.Generic;
using System.IO;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 全員に全画面で流す映像 (儀式が成った後・化物が退いた後・化物が勝った後) の共通の部品: 今流しているか・画面を覆う黒・全員で押して飛ばす・表の読み込み。
// 同時に流れる映像は 1 つだけ
internal static class FilmKit
{
    // ホストの返事が来ない時に客が待つ秒。ホストが突然落ちると、替わりが決まるまで 10 秒ほどかかる (回線や端末でさらに延びる)。
    // 先に片付けると、新しいホストが続きを進められない
    internal const float HostLostSec = 18f;

    // 全員が見ている間 (誰も動けず、倒されず、会議も終わりの判定も起きない)
    internal static bool On => RiteFilm.On || RetreatFilm.On || DefeatFilm.On || VoyageFilm.On;
    // 3D の中にいるのが映像のためか (自分からは出られない・位置の電文を送らない)
    internal static bool HoldsArena => RiteFilm.HoldsArena || RetreatFilm.HoldsArena || DefeatFilm.HoldsArena || VoyageFilm.HoldsArena;

    // ---- 画面を覆う黒 (0 = 片付ける) ----
    private static GameObject _black;
    private static SpriteRenderer _blackSr;
    private static Sprite _white;
    private static float _blackA = -1f;

    internal static void Black(float a)
    {
        a = FxMath.Clamp01(a);
        _open = -1f;
        if (a == _blackA && (a <= 0f || _blackSr)) return;
        _blackA = a;
        if (a <= 0f)
        {
            if (_black) UnityEngine.Object.Destroy(_black);
            _black = null;
            _blackSr = null;
            return;
        }
        if (!_black)
        {
            var hud = Vanilla.Hud;
            _black = FxRoot.NewHud("MrpFilmBlack");
            if (!_black) return;
            _black.transform.localPosition = FxMath.V3(0f, 0f, -400f);
            _blackSr = _black.AddComponent<SpriteRenderer>();
            if (!_white) _white = FxSprites.Rect(4, 4, (_, _) => 1f, "MrpFilmWhite");
            _blackSr.sprite = _white;
            _blackSr.sortingOrder = 31000;
            float h = hud.UICamera ? hud.UICamera.orthographicSize * 2f : 6f, aspect = hud.UICamera ? hud.UICamera.aspect : 1.78f;
            var b = _white.bounds.size;
            _black.transform.localScale = FxMath.V3((h * aspect + 1f) / b.x, (h + 1f) / b.y, 1f);
        }
        _blackSr.color = FxMath.Rgba(0f, 0f, 0f, a);
    }

    // 黒を外す: 覆っていたら、いきなり消さずに明けていく (戻った先の船内が急に明るくならないように)
    private const float OpenSec = 0.7f;
    private static float _open = -1f, _openFrom;
    internal static void Open()
    {
        if (_blackA <= 0f || !_blackSr) { Black(0f); return; }
        _openFrom = _blackA;
        _open = 0f;
    }

    // 毎フレーム
    internal static void Tick()
    {
        if (_open < 0f) return;
        float t = _open + Math.Min(Time.unscaledDeltaTime, 0.05f), k = Math.Min(t / OpenSec, 1f);
        Black(_openFrom * (1f - k * k * (3f - 2f * k)));
        if (k < 1f && _blackSr) _open = t;
    }

    // ---- 表 ----
    internal static byte[] Table(string name)
    {
        using Stream s = typeof(FilmKit).Assembly.GetManifestResourceStream($"MoreRolesPlus.Resources.Cinema.{name}.mrpa");
        if (s == null) return null;
        var d = new byte[s.Length];
        for (int n = 0; n < d.Length;)
        {
            int k = s.Read(d, n, d.Length - n);
            if (k <= 0) return null;
            n += k;
        }
        return d;
    }

    // ---- 人数 (ダミーと切断した人は数えない・死んだ人と囚われの人は数える) ----
    internal static bool Counts(PlayerControl p) => p && !p.isDummy && p.Data != null && !p.Data.Disconnected;

    internal static int CountPeople(HashSet<byte> among)
    {
        int n = 0;
        foreach (var p in PlayerControl.AllPlayerControls) if (Counts(p) && (among == null || among.Contains(p.PlayerId))) n++;
        return n;
    }

    // ---- 飛ばす: 半数以上が押したら、全員の端末で onAll を呼ぶ (席を外した人が 1 人いても飛ばせるように) ----
    private static int SkipNeed(int people) => System.Math.Max(1, (people + 1) / 2);
    private static readonly RemoteCall<byte> VoteAsk = new("Film.Vote", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => HostVote(s, v), perSecond: 2);
    // 飛ばすと決めた人数 (n / 見ている人の数)。半数に届いたら cut = 全員が映像を終える
    private static readonly RemoteCall<(byte n, byte all, bool cut)> VoteCall = new("Film.Votes", Route.HostToAll,
        (w, m) => { w.Write(m.n); w.Write(m.all); w.Write(m.cut); }, r => (r.ReadByte(), r.ReadByte(), r.ReadBoolean()), (_, m) => OnVotes(m.n, m.all, m.cut));
    private static readonly HashSet<byte> Votes = new();
    private static readonly HashSet<byte> Blind = new(); // ホスト: 映像の 3D に入れなかった人 (見ていないので、人数に入れない)
    private static bool _blind;
    private static byte _votes, _voters;
    private static bool _voted, _solo;
    private static Action _onAll;
    private static TextMeshPro _skipText;
    private static int _skipKey = -1;

    internal static string VoteStat => $"votes={_votes}/{_voters}";

    // solo = 自分の端末だけで流している (練習戦)。1 人で飛ばせる
    internal static void VoteBegin(Action onAll, bool solo = false)
    {
        _solo = solo;
        Votes.Clear();
        Blind.Clear();
        _blind = false;
        _votes = 0;
        _voters = solo ? (byte)1 : (byte)CountPeople(null);
        _voted = false;
        _onAll = onAll;
        ClearNotices();
    }

    // 直前まで出ていた知らせの字を片付ける (HUD を隠しても左下に残り、映像の頭に重なる)
    internal static void ClearNotices()
    {
        var hud = Vanilla.Hud;
        if (!hud || !hud.Notifier) return;
        var list = hud.Notifier.activeMessages;
        if (list == null) return;
        // 壊れた時に本編が一覧から自分で外す
        for (int i = list.Count - 1; i >= 0; i--)
            if (list[i]) UnityEngine.Object.Destroy(list[i].gameObject);
    }

    internal static void VoteEnd()
    {
        _onAll = null;
        HideSkip();
    }

    // 毎フレーム。watching = 映像を見ている (船の中が見えている間は本編のボタンと重なるので出さない)
    internal static void VoteTick(bool watching)
    {
        if (_onAll == null) return;
        HostRecount();
        if (_onAll == null) return; // 数え直して揃った: 映像はもう終わっている
        if (!watching) { HideSkip(); return; }
        if (!_voted && Pressed())
        {
            if (_solo) { var go = _onAll; VoteEnd(); go(); return; }
            _voted = true;
            VoteAsk.Send(0);
        }
        // 人数か自分の押した印が変わった時だけ作り直す
        int key = _votes | _voters << 8 | (_voted ? 1 << 16 : 0);
        if (key == _skipKey && _skipText) return;
        _skipKey = key;
        if (!_skipText) _skipText = FlightHud.Caption("MrpFilmSkip");
        if (_skipText) _skipText.text = new Text(_voted ? "RiteFilm.Skipping" : OperatingSystem.IsAndroid() ? "RiteFilm.SkipTouch" : "RiteFilm.Skip").With("n", _votes).With("max", SkipNeed(_voters)).ToString();
    }

    private static bool Pressed()
    {
        var chat = Vanilla.Chat;
        if ((chat && chat.IsOpenOrOpening) || UI.TextField.Typing) return false;
        if (!OperatingSystem.IsAndroid()) return Input.GetKeyDown(KeyCode.Space);
        for (int i = 0; i < Input.touchCount; i++) if (Input.GetTouch(i).phase == TouchPhase.Began) return true;
        return false;
    }

    // 映像の 3D に入れなかった端末: 飛ばす字を出せないので、見ている人の数から外してもらう
    internal static void VoteWithout()
    {
        if (_voted || _solo || _onAll == null) return;
        _voted = _blind = true;
        VoteAsk.Send(1);
    }

    internal static void TestVote()
    {
        _voted = true;
        VoteAsk.Send(0);
    }

    // ホスト: 押していない人が抜けると、押した人が半数に届いていても次の 1 票が来ないので、人数が変わったら数え直す
    private static float _recountAt;
    private static void HostRecount()
    {
        if (_solo || !AmongUsClient.Instance || !AmongUsClient.Instance.AmHost) return;
        if (Votes.Count + Blind.Count == 0 || Time.time < _recountAt) return;
        _recountAt = Time.time + 0.5f;
        if (CountPeople(null) - CountPeople(Blind) != _voters) HostCount();
    }

    // ホストが替わった: 飛ばすと決めた人の控えは前のホストにしか無いので、押してある人が新しいホストへ送り直す
    internal static void OnHostChanged()
    {
        if (On && _voted && _onAll != null && !_solo) VoteAsk.Send(_blind ? (byte)1 : (byte)0);
    }

    private static void HostVote(PlayerControl s, byte kind)
    {
        if (!On || _onAll == null || _solo || !Counts(s)) return;
        (kind == 1 ? Blind : Votes).Add(s.PlayerId);
        HostCount();
    }

    private static void HostCount()
    {
        int all = CountPeople(null) - CountPeople(Blind), n = CountPeople(Votes);
        bool cut = n >= SkipNeed(all);
        VoteCall.Send(((byte)n, (byte)all, cut));
        OnVotes((byte)n, (byte)all, cut);
    }

    private static void OnVotes(byte n, byte all, bool cut)
    {
        if (!On || _onAll == null || _solo) return;
        _votes = n;
        _voters = all;
        if (!cut) return;
        var go = _onAll;
        VoteEnd();
        go();
    }

    private static void HideSkip()
    {
        if (_skipKey < 0) return;
        _skipKey = -1;
        if (_skipText) UnityEngine.Object.Destroy(_skipText.transform.parent.gameObject);
        _skipText = null;
    }
}
