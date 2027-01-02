using System;
using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Maps;

// 飛行船アサナシオス号の会議で、全員が同じ地図に書き込む (船内モニター)。ここは書いた物・通信・呼び出しの決まりだけを持ち、画面は SkyMonitor、船の言葉は SkyVoice。
//   - 生きている人は、歩いた道を線で書き、印 (！・罰点・？・集合の旗) を置く。書いた物は体の色で出て、全員の画面で書いているそばから伸びる。
//   - 顔ぶれを押すと、船がその人に「会議の前はどちらに」と尋ねる。何も書かず話していない人には、船が自分から尋ねる。答えたか・覚えていないか・返事が無いかは全員に見える。
//   - インポスターは 1 回の会議に 2 つまで、ほかの人の字として書くか、ほかの人の書いた物を消せる。しばらくすると、書き換えがあったことだけを船が知らせる。
//   - 集合の旗だけは次の会議まで残り、試合中の地図にも出る。
// 受け手は全員が同じ決まりで確かめる。同じ人の知らせは順に届くので、数の上限も全員で同じに働く
internal static class SkyChart
{
    internal const byte Line = 0, Alert = 1, Cross = 2, Ask = 3, Flag = 4, Here = 5; // 書いた物の種類 (Here = 「ここにいた」の自分の印)
    private const int Kinds = 6, MaxPoints = 160, MaxItems = 12, Chunk = 40;
    internal const int Rewrites = 2, AsksEach = 2;
    private const float Grain = 128f;          // 座標の細かさ (頁の左下からの距離 x 128)
    private const float SendSec = 0.25f, AnswerSec = 25f, TellSec = 15f;
    private const float ShipFirst = 25f, ShipNext = 22f;
    private const int ShipMax = 3;
    private const byte Self = 255;

    internal enum Reply : byte { None, Asked, Wrote, Forgot, Silent }

    internal sealed class Ink
    {
        public byte Author, Id, As, Page, Kind; // As = 誰の字として見せるか
        public bool Done;
        public readonly List<Vector2> At = new(); // 頁の左下からの位置
        public GameObject Go;
        public LineRenderer Edge, Body;
        public Transform Tip;
    }

    internal static readonly List<Ink> All = new();
    private static readonly Reply[] Replies = new Reply[256];
    private static readonly float[] Due = new float[256];
    private static readonly byte[] Spent = new byte[256], Asked = new byte[256];
    private static readonly bool[] Spoke = new bool[256];
    // 答えた回数と、尋ねた人の画面で見えていた回数。尋ねる知らせと答えは別の人から届くので、着く順が端末ごとに入れ替わる。
    // 尋ねた時より後の答えだけを返事と数えると、どの順で着いても同じ所に落ち着く
    private static readonly byte[] Answers = new byte[256], Before = new byte[256];
    private static int _meeting;      // 今の会議 (本編の画面の番号・0 = 会議の外)
    private static float _clock;      // 会議で動けるようになってからの秒
    private static float _tell = -1f; // 書き換えを船が知らせる時
    private static bool _told;
    private static int _shipAsks;
    private static float _shipAt;
    private static byte _next;
    private static Ink _mine;         // 書いている途中の線
    private static int _sent;
    private static float _sendAt;
    internal static int Dropped;
    internal static int Changed;      // 顔ぶれの状態が変わるたびに増える (画面が見比べる)

    private static readonly RemoteCall<(byte As, byte Id, byte Page, bool Done, Vector2[] At)> InkCall = new("Chart.Ink", Route.Anyone,
        (w, v) =>
        {
            w.Write(v.As); w.Write(v.Id); w.Write(v.Page); w.Write(v.Done); w.Write((byte)v.At.Length);
            foreach (var p in v.At) Put(w, p);
        },
        r =>
        {
            byte a = r.ReadByte(), id = r.ReadByte(), page = r.ReadByte();
            bool done = r.ReadBoolean();
            var at = new Vector2[Math.Min(r.ReadByte(), (byte)Chunk)];
            for (int i = 0; i < at.Length; i++) at[i] = Get(r);
            return (a, id, page, done, at);
        }, (p, v) => TakeInk(p, v.As, v.Id, v.Page, v.Done, v.At), Delivery.Queued, 12);

    private static readonly RemoteCall<(byte As, byte Id, byte Page, byte Kind, Vector2 At)> MarkCall = new("Chart.Mark", Route.Anyone,
        (w, v) => { w.Write(v.As); w.Write(v.Id); w.Write(v.Page); w.Write(v.Kind); Put(w, v.At); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), Get(r)), (p, v) => TakeMark(p, v.As, v.Id, v.Page, v.Kind, v.At), Delivery.Queued);

    private static readonly RemoteCall<(byte Author, byte Id)> EraseCall = new("Chart.Erase", Route.Anyone,
        (w, v) => { w.Write(v.Author); w.Write(v.Id); }, r => (r.ReadByte(), r.ReadByte()), (p, v) => TakeErase(p, v.Author, v.Id), Delivery.Queued);

    private static readonly RemoteCall<(byte Who, bool Ship, byte Seen)> AskCall = new("Chart.Ask", Route.Anyone,
        (w, v) => { w.Write(v.Who); w.Write(v.Ship); w.Write(v.Seen); }, r => (r.ReadByte(), r.ReadBoolean(), r.ReadByte()), (p, v) => TakeAsk(p, v.Who, v.Ship, v.Seen), Delivery.Queued);

    private static readonly RemoteCall<byte> ForgotCall = new("Chart.Forgot", Route.Anyone, (w, v) => w.Write(v), r => r.ReadByte(), (p, _) => TakeForgot(p), Delivery.Queued);

    private static void Put(Hazel.MessageWriter w, Vector2 p) { w.Write((ushort)FxMath.Clamp(p.x * Grain + 0.5f, 0f, 65535f)); w.Write((ushort)FxMath.Clamp(p.y * Grain + 0.5f, 0f, 65535f)); }
    private static Vector2 Get(Hazel.MessageReader r) { float x = r.ReadUInt16() / Grain; return FxMath.V2(x, r.ReadUInt16() / Grain); }

    // ---- いつ使えるか ----

    internal static bool Enabled => Athanasios.On && SkyMap.Ready && MapSettings.SkyChart.Value > 0;
    private static bool CanRewrite => MapSettings.SkyChart.Value > 1;

    // 会議の画面が替わったら、前の会議の分を消す。知らせが自分の Tick より先に届くことがあるので、受け取る前にも呼ぶ
    private static bool Sync()
    {
        var hud = MeetingHud.Instance;
        int now = hud && Enabled ? hud.GetInstanceID() : 0;
        if (now != _meeting)
        {
            bool ended = now == 0;
            _meeting = now;
            Wipe(ended);
            SkyMonitor.OnMeeting(!ended);
        }
        return now != 0;
    }

    // 会議の始まりは全部、終わりは集合の旗を残して消す
    private static void Wipe(bool flags)
    {
        for (int i = All.Count - 1; i >= 0; i--)
            if (!flags || All[i].Kind != Flag) Remove(i);
        Array.Clear(Replies, 0, Replies.Length);
        Array.Clear(Spent, 0, Spent.Length);
        Array.Clear(Asked, 0, Asked.Length);
        Array.Clear(Spoke, 0, Spoke.Length);
        Array.Clear(Answers, 0, Answers.Length);
        Array.Clear(Before, 0, Before.Length);
        _clock = 0f;
        _tell = -1f;
        _told = false;
        _shipAsks = 0;
        _shipAt = ShipFirst;
        _mine = null;
        Changed++;
    }

    // 船を閉じる時
    internal static void Clear()
    {
        _meeting = 0;
        Wipe(false);
        SkyMonitor.Clear();
        SkyVoice.Clear();
    }

    private static bool Voting(MeetingHud hud) => hud.state is MeetingHud.MeetingStates.Discussion or MeetingHud.MeetingStates.NotVoted or MeetingHud.MeetingStates.Voted;

    // 自分が書けるか (会議の始まりの動きの間と、結果が出た後は書けない)
    internal static bool CanWrite => _meeting != 0 && MeetingHud.Instance && Voting(MeetingHud.Instance) && PortKit.Alive(PlayerControl.LocalPlayer);

    private static bool From(PlayerControl p) { if (Sync() && PortKit.Alive(p)) return true; Dropped++; return false; }

    internal static Reply Of(byte id) => Replies[id];
    internal static int AsksLeft => PlayerControl.LocalPlayer ? Math.Max(0, AsksEach - Asked[PlayerControl.LocalPlayer.PlayerId]) : 0;
    internal static int RewritesLeft => MayRewrite(PlayerControl.LocalPlayer) ? Rewrites - Spent[PlayerControl.LocalPlayer.PlayerId] : 0;
    internal static bool LocalRewriter => CanRewrite && PortKit.IsImpostor(PlayerControl.LocalPlayer);
    private static bool MayRewrite(PlayerControl p) => CanRewrite && PortKit.IsImpostor(p) && Spent[p.PlayerId] < Rewrites;
    private static PlayerControl Body(byte id) => GameData.Instance ? GameData.Instance.GetPlayerById(id)?.Object : null;

    // ---- 受け取る (自分の分も同じ道を通す) ----

    private static Ink Find(byte author, byte id)
    {
        for (int i = All.Count - 1; i >= 0; i--) if (All[i].Author == author && All[i].Id == id) return All[i];
        return null;
    }

    // 新しく書き始めた物。ほかの人の字なら、権利を 1 つ使う
    private static Ink Start(PlayerControl p, byte who, byte id, byte page, byte kind)
    {
        byte author = p.PlayerId;
        if (page >= SkyMap.PageCount) return null;
        if (who == Self || who == author) who = author;
        else if (!MayRewrite(p) || !PortKit.Alive(Body(who))) return null;
        else Rewrote(author);
        int n = 0, old = -1;
        for (int i = All.Count - 1; i >= 0; i--) if (All[i].Author == author && All[i].As == author) { n++; old = i; }
        // なりすましは別に数える (本人の物が消えると、誰が書いたかが分かってしまう)
        if (who == author && n >= MaxItems) Remove(old); // 一番古い物から消える
        var ink = new Ink { Author = author, Id = id, As = who, Page = page, Kind = kind };
        All.Add(ink);
        return ink;
    }

    private static void Rewrote(byte author)
    {
        Spent[author]++;
        if (!_told && _tell < 0f) _tell = _clock + TellSec;
        Changed++;
    }

    private static void TakeInk(PlayerControl p, byte who, byte id, byte page, bool done, Vector2[] at)
    {
        if (!p || !Sync()) return;
        var ink = Find(p.PlayerId, id);
        // 書いている途中で倒れた人の続きは受け取る (本人の画面と同じ所まで伸ばして終える)。書き始めるのは生きている人だけ
        if (ink == null && !From(p)) return;
        if (ink == null) ink = at.Length > 0 ? Start(p, who, id, page, Line) : null;
        if (ink == null || ink.Done || ink.Kind != Line) { Dropped++; return; }
        foreach (var q in at) if (ink.At.Count < MaxPoints) ink.At.Add(q);
        ink.Done = done;
        SkyMonitor.Draw(ink);
        if (done) Answered(ink.As);
    }

    private static void TakeMark(PlayerControl p, byte who, byte id, byte page, byte kind, Vector2 at)
    {
        if (!From(p) || kind == Line || kind >= Kinds || Find(p.PlayerId, id) != null) { Dropped++; return; }
        var ink = Start(p, who, id, page, kind);
        if (ink == null) { Dropped++; return; }
        ink.At.Add(at);
        ink.Done = true;
        SkyMonitor.Draw(ink);
        if (kind == Flag) SkyVoice.Say(new Text("Sky.Voice.Flag").With("place", SkyMap.PlaceOn(page, at)).ToString());
        else Answered(ink.As);
    }

    private static void TakeErase(PlayerControl p, byte author, byte id)
    {
        if (!From(p)) return;
        int i = All.Count - 1;
        while (i >= 0 && (All[i].Author != author || All[i].Id != id)) i--;
        if (i < 0) return;
        if (author != p.PlayerId)
        {
            if (!MayRewrite(p)) { Dropped++; return; }
            Rewrote(p.PlayerId);
        }
        Remove(i);
    }

    private static void TakeAsk(PlayerControl p, byte who, bool ship, byte seen)
    {
        if (!Sync()) return;
        var to = Body(who);
        if (!PortKit.Alive(to) || Replies[who] == Reply.Asked) return;
        if (ship)
        {
            if (!Rpc.FromHost(p)) { Dropped++; return; }
            _shipAsks++;
            _shipAt = _clock + ShipNext;
        }
        else
        {
            if (!PortKit.Alive(p) || p.PlayerId == who || Asked[p.PlayerId] >= AsksEach) { Dropped++; return; }
            Asked[p.PlayerId]++;
            _shipAt = FxMath.Max(_shipAt, _clock + ShipNext); // 人が尋ねた直後に、船が重ねて尋ねない
        }
        if (Answers[who] > seen) return; // 入れ違いに答えが先に届いている
        Before[who] = seen;
        Replies[who] = Reply.Asked;
        Due[who] = _clock + AnswerSec;
        Changed++;
        SkyVoice.Say(ship ? new Text("Sky.Voice.AskShip").With("name", NameOf(to)).ToString() : new Text("Sky.Voice.Ask").With("name", NameOf(to)).With("by", NameOf(p)).ToString(), true);
        if (to.AmOwner) SkyMonitor.Called();
    }

    private static void TakeForgot(PlayerControl p)
    {
        if (!From(p) || Replies[p.PlayerId] == Reply.Forgot) return;
        if (Answers[p.PlayerId] < 255) Answers[p.PlayerId]++;
        Replies[p.PlayerId] = Reply.Forgot;
        Changed++;
        SkyVoice.Say(new Text("Sky.Voice.Forgot").With("name", NameOf(p)).ToString());
    }

    // 書いた物の持ち主 (見せかけの持ち主) が答えたことにする。なりすましかどうかは、ここから漏らさない
    private static void Answered(byte who)
    {
        if (Answers[who] < 255) Answers[who]++;
        bool called = Replies[who] is Reply.Asked or Reply.Silent;
        if (called && Answers[who] <= Before[who]) return; // 尋ねられる前の答えが、遅れて届いた
        if (Replies[who] == Reply.Wrote) return;
        Replies[who] = Reply.Wrote;
        Changed++;
        if (called) SkyVoice.Say(new Text("Sky.Voice.Wrote").With("name", NameOf(Body(who))).ToString());
    }

    internal static string NameOf(PlayerControl p) => p && p.Data != null ? p.Data.PlayerName : "?";

    private static void Remove(int i)
    {
        SkyMonitor.Erase(All[i]);
        if (_mine == All[i]) _mine = null;
        All.RemoveAt(i);
    }

    // ---- 自分が書く ----

    private static byte NextId() => ++_next;

    internal static bool BeginLine(byte who, int page, Vector2 at)
    {
        if (!CanWrite || who != Self && RewritesLeft <= 0) return false;
        _mine = Start(PlayerControl.LocalPlayer, who, NextId(), (byte)page, Line);
        if (_mine == null) return false;
        _mine.At.Add(at);
        _sent = 0;
        _sendAt = Time.unscaledTime + SendSec;
        return true;
    }

    internal static bool Writing => _mine != null;
    internal static int WritingPage => _mine?.Page ?? -1;

    // 書いている線を伸ばす。点の間が近すぎる分は足さない
    internal static void Extend(Vector2 at, float step)
    {
        if (_mine == null) return;
        if (!CanWrite || _mine.At.Count >= MaxPoints) { EndLine(); return; }
        var last = _mine.At[^1];
        float dx = at.x - last.x, dy = at.y - last.y;
        if (dx * dx + dy * dy < step * step) return;
        _mine.At.Add(at);
        SkyMonitor.Draw(_mine);
    }

    internal static void EndLine()
    {
        if (_mine == null) return;
        var ink = _mine;
        ink.Done = true;
        SendLine(ink);
        _mine = null;
        SkyMonitor.Draw(ink);
        Answered(ink.As);
    }

    private static void SendLine(Ink ink)
    {
        byte who = ink.As == ink.Author ? Self : ink.As;
        do
        {
            int n = Math.Min(Chunk, ink.At.Count - _sent);
            var part = ink.At.GetRange(_sent, n).ToArray();
            _sent += n;
            InkCall.Send((who, ink.Id, ink.Page, ink.Done && _sent >= ink.At.Count, part));
        }
        while (_sent < ink.At.Count);
        _sendAt = Time.unscaledTime + SendSec;
    }

    internal static void Place(byte who, int page, byte kind, Vector2 at)
    {
        if (!CanWrite || who != Self && RewritesLeft <= 0) return;
        byte id = NextId();
        MarkCall.Send((who, id, (byte)page, kind, at));
        TakeMark(PlayerControl.LocalPlayer, who, id, (byte)page, kind, at);
    }

    internal static void EraseAt(Ink ink)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!CanWrite || ink.Author != lp.PlayerId && RewritesLeft <= 0) return;
        var key = (ink.Author, ink.Id);
        EraseCall.Send(key);
        TakeErase(lp, key.Author, key.Id);
    }

    internal static bool CanAsk(byte who)
    {
        var lp = PlayerControl.LocalPlayer;
        return CanWrite && AsksLeft > 0 && lp.PlayerId != who && Replies[who] != Reply.Asked && PortKit.Alive(Body(who));
    }

    internal static void AskFor(byte who)
    {
        if (!CanAsk(who)) return;
        byte seen = Answers[who];
        AskCall.Send((who, false, seen));
        TakeAsk(PlayerControl.LocalPlayer, who, false, seen);
    }

    internal static void Forget()
    {
        if (!CanWrite) return;
        ForgotCall.Send(0);
        TakeForgot(PlayerControl.LocalPlayer);
    }

    // ---- 毎 FixedUpdate ----

    internal static void Tick()
    {
        if (_meeting == 0 && !MeetingHud.Instance) return;
        if (!Sync()) return;
        var hud = MeetingHud.Instance;
        if (_mine != null && !CanWrite) EndLine(); // 書いている途中で投票が締め切られた・倒れた
        if (_mine != null && Time.unscaledTime >= _sendAt && _mine.At.Count > _sent) SendLine(_mine);
        if (!Voting(hud)) return;
        float was = _clock;
        _clock += Time.fixedDeltaTime;
        if (was < 2f && _clock >= 2f) SkyVoice.Say(new Text("Sky.Voice.Open").ToString());
        if (_tell >= 0f && _clock >= _tell)
        {
            _tell = -1f;
            _told = true;
            SkyVoice.Say(new Text("Sky.Voice.Rewritten").ToString(), true);
        }
        for (int i = 0; i < Replies.Length; i++)
        {
            if (Replies[i] != Reply.Asked || _clock < Due[i]) continue;
            var p = Body((byte)i);
            Replies[i] = PortKit.Alive(p) ? Reply.Silent : Reply.None;
            Changed++;
            if (Replies[i] == Reply.Silent) SkyVoice.Say(new Text("Sky.Voice.Silent").With("name", NameOf(p)).ToString());
        }
        if (_clock >= _shipAt && _shipAsks < ShipMax && AmongUsClient.Instance && AmongUsClient.Instance.AmHost) ShipAsk();
    }

    // ホスト: 何も書かず、話してもいない人を 1 人選んで船が尋ねる
    private static void ShipAsk()
    {
        _shipAt = _clock + 5f;
        var quiet = new List<byte>();
        foreach (var p in PlayerControl.AllPlayerControls)
        {
            if (!PortKit.Alive(p) || p.isDummy && !AskBots || Spoke[p.PlayerId] || Replies[p.PlayerId] != Reply.None) continue;
            quiet.Add(p.PlayerId);
        }
        foreach (var k in Replies) if (k == Reply.Asked) return; // 前の人の返事を待つ
        if (quiet.Count == 0) return;
        byte who = quiet[FxMath.Range(0, quiet.Count)];
        byte seen = Answers[who];
        AskCall.Send((who, true, seen));
        TakeAsk(PlayerControl.LocalPlayer, who, true, seen);
    }

    internal static bool AskBots; // 確かめ用: ボットにも船が尋ねる

    internal static void OnChat(PlayerControl p)
    {
        if (p && _meeting != 0) Spoke[p.PlayerId] = true;
    }

    // ---- 確かめ用: dev `chart` ----

    internal static string Command(string args)
    {
        var a = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string cmd = a.Length > 0 ? a[0] : "";
        float F(int i) => float.Parse(a[i], System.Globalization.CultureInfo.InvariantCulture);
        byte B(int i) => byte.Parse(a[i]);
        switch (cmd)
        {
            case "line" when a.Length >= 8: // line <番号|me> <誰の字|255> <頁> x1 y1 x2 y2 …
            case "mark" when a.Length >= 7: // mark <番号|me> <誰の字|255> <頁> <種類> x y
            {
                var p = a[1] == "me" ? PlayerControl.LocalPlayer : Body(B(1));
                if (!p) return "ERR chart no player";
                if (cmd == "mark")
                {
                    if (p.AmOwner) Place(B(2), B(3), B(4), FxMath.V2(F(5), F(6)));
                    else { byte id = NextId(); MarkCall.SendAs(p, (B(2), id, B(3), B(4), FxMath.V2(F(5), F(6)))); TakeMark(p, B(2), id, B(3), B(4), FxMath.V2(F(5), F(6))); }
                    break;
                }
                var at = new List<Vector2>();
                for (int i = 4; i + 3 < a.Length; i += 2)
                    for (int k = i == 4 ? 0 : 1; k <= 8; k++) at.Add(FxMath.V2(F(i) + (F(i + 2) - F(i)) * k / 8f, F(i + 1) + (F(i + 3) - F(i + 1)) * k / 8f));
                if (p.AmOwner)
                {
                    if (!BeginLine(B(2), B(3), at[0])) return "ERR chart refused " + Stats();
                    for (int i = 1; i < at.Count; i++) Extend(at[i], 0.001f);
                    EndLine();
                }
                else
                {
                    byte id = NextId();
                    var v = (B(2), id, B(3), true, at.GetRange(0, Math.Min(at.Count, Chunk)).ToArray());
                    InkCall.SendAs(p, v);
                    TakeInk(p, v.Item1, v.Item2, v.Item3, v.Item4, v.Item5);
                }
                break;
            }
            case "ask" when a.Length >= 2: AskFor(B(1)); break;
            case "ship" when a.Length >= 2: { byte seen = a.Length > 2 ? B(2) : Answers[B(1)]; AskCall.Send((B(1), true, seen)); TakeAsk(PlayerControl.LocalPlayer, B(1), true, seen); } break;
            case "askbots": AskBots = !AskBots; break;
            case "forget": Forget(); break;
            case "erase" when a.Length >= 2: { int i = int.Parse(a[1]); if (i < All.Count) EraseAt(All[i]); break; }
            default: if (cmd.Length > 0) { string r = SkyMonitor.Command(a); if (r != null) return r; } break;
        }
        return "OK chart " + Stats();
    }

    private static string Stats()
    {
        var sb = new System.Text.StringBuilder($"on={Enabled} meeting={_meeting != 0} clock={_clock:0.0} write={CanWrite} items={All.Count} dropped={Dropped} asks={AsksLeft} rewrites={RewritesLeft} shipAsks={_shipAsks} shipAt={_shipAt:0} tell={_tell:0} told={_told} {SkyMonitor.Describe()} replies=");
        for (int i = 0; i < Replies.Length; i++) if (Replies[i] != Reply.None) sb.Append($"{i}:{Replies[i]} ");
        foreach (var k in All) { float h = 0f; foreach (var q in k.At) h = h * 31f % 997f + (int)(q.x * Grain + 0.5f) + (int)(q.y * Grain + 0.5f) * 3; sb.Append($"[{k.Author}.{k.Id} as{k.As} p{k.Page} k{k.Kind} n{k.At.Count} {(k.Done ? "done" : "…")} h{h:0}]"); }
        return sb.ToString();
    }
}

[HarmonyPatch(typeof(ChatController), nameof(ChatController.AddChat))]
internal static class SkyChartChatPatch
{
    public static void Postfix([HarmonyArgument(0)] PlayerControl sourcePlayer) => SkyChart.OnChat(sourcePlayer);
}
