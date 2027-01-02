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
//   - 書く所は 2 枚。記録 (会議の前の経路) は、次の会議で「前回」として見返せる。作戦 (これからの行き先・見張り・集合) は、次の会議まで試合中の地図にも出る。
//   - インポスターは、ほかの人の字として書く・ほかの人の書いた物を消す・動かす、ができる。会議の間は 2 つまで、試合中は会議を呼べる 5 か所のモニターの前で何度でも。
//     書き換えは、それぞれの人がその頁から目を離した時に画面へ出る。船は知らせず、会議の画面には何も残らない。
//     消した所と動かす前の所は、会議を呼べる 5 か所のモニターでだけ汚れて見える。元の中身や誰の字かは分からず、書いた本人が消した時も同じ汚れになる。
//   - 自分の字の物には「自分の字ではない」の印を付けられる。本当かどうかは誰にも分からない (インポスターも嘘で付けられる)。
// 受け手は全員が同じ決まりで確かめる。同じ人の知らせは順に届くので、数の上限も全員で同じに働く
internal static class SkyChart
{
    internal const byte Line = 0, Alert = 1, Cross = 2, Ask = 3, Flag = 4, Here = 5; // 書いた物の種類 (Here = 「ここにいた」の自分の印)
    private const int Kinds = 6, MaxPoints = 160, MaxItems = 12, Chunk = 40;
    internal const int Rewrites = 2, AsksEach = 2;
    internal const int Now = 0, Plan = 1, Last = 2; // 見る板: 今回の記録・作戦・前回の記録
    private const byte PlanBit = 1, HallBit = 2;
    private const int MaxForged = 24, MaxScars = 48;
    private const float ScarGap = 1.5f;  // これより近い汚れは 1 つにまとめる
    private const float HallGap = 1.5f; // モニターの前で 1 つ書き換えてから、次を書き換えられるまで
    private const float Grain = 128f;          // 座標の細かさ (頁の左下からの距離 x 128)
    private const float SendSec = 0.25f, AnswerSec = 25f;
    private const float ShipFirst = 25f, ShipNext = 22f;
    private const int ShipMax = 3;
    private const byte Self = 255;

    internal enum Reply : byte { None, Asked, Wrote, Forgot, Silent }

    internal sealed class Ink
    {
        public byte Author, Id, As, Page, Kind; // As = 誰の字として見せるか
        public byte Era;                          // 何回目の会議の物か
        public bool Plan, Done, Denied;           // Denied = 字の持ち主が「自分の字ではない」と言っている
        public readonly List<Vector2> At = new(); // 頁の左下からの位置
        // ここから下は自分の画面だけの物。Stale = 書き換えを、目を離すまで画面に出していない・Gone = その間に消えた・Scar = モニターの前でだけ見える汚れ・Was = まだ画面に出ている、動かす前の位置
        public bool Stale, Gone, Scar;
        public List<Vector2> Was;
        public bool Forged => As != Author;
        public GameObject Go;
        public LineRenderer Edge, Body;
        public Transform Tip;
    }

    internal static readonly List<Ink> All = new();
    internal static readonly List<Ink> Ghosts = new(), Scars = new(); // 消えたのにまだ画面にある物・モニターの前でだけ見える汚れ (どちらも自分の画面だけ)
    private static readonly Reply[] Replies = new Reply[256];
    private static readonly float[] Due = new float[256];
    private static readonly byte[] Spent = new byte[256], Asked = new byte[256];
    private static readonly bool[] Spoke = new bool[256];
    // 答えた回数と、尋ねた人の画面で見えていた回数。尋ねる知らせと答えは別の人から届くので、着く順が端末ごとに入れ替わる。
    // 尋ねた時より後の答えだけを返事と数えると、どの順で着いても同じ所に落ち着く
    private static readonly byte[] Answers = new byte[256], Before = new byte[256];
    // 書いた知らせより先に着いた、別の人からの「消す」「動かす」「否認」。書いた物が届いて書き終わった時に当てる
    private static readonly List<(byte Author, byte Id, Action<Ink> Do)> Early = new();
    private static int _meeting;      // 今の会議 (本編の画面の番号・0 = 会議の外)
    private static float _clock;      // 会議で動けるようになってからの秒
    private static byte _era;         // 何回目の会議か
    private static float _hallNext;   // モニターの前で次に書き換えられる時刻
    private static int _shipAsks;
    private static float _shipAt;
    private static byte _next;
    private static Ink _mine;         // 書いている途中の線
    private static int _sent;
    private static float _sendAt;
    internal static int Dropped;
    internal static int Changed;      // 顔ぶれの状態が変わるたびに増える (画面が見比べる)

    private static readonly RemoteCall<(byte As, byte Id, byte Page, byte Bits, byte Era, bool Done, Vector2[] At)> InkCall = new("Chart.Ink", Route.Anyone,
        (w, v) =>
        {
            w.Write(v.As); w.Write(v.Id); w.Write(v.Page); w.Write(v.Bits); w.Write(v.Era); w.Write(v.Done); w.Write((byte)v.At.Length);
            foreach (var p in v.At) Put(w, p);
        },
        r =>
        {
            byte a = r.ReadByte(), id = r.ReadByte(), page = r.ReadByte(), bits = r.ReadByte(), era = r.ReadByte();
            bool done = r.ReadBoolean();
            var at = new Vector2[Math.Min(r.ReadByte(), (byte)Chunk)];
            for (int i = 0; i < at.Length; i++) at[i] = Get(r);
            return (a, id, page, bits, era, done, at);
        }, (p, v) => TakeInk(p, v.As, v.Id, v.Page, v.Bits, v.Era, v.Done, v.At), Delivery.Queued, 12);

    private static readonly RemoteCall<(byte As, byte Id, byte Page, byte Bits, byte Era, byte Kind, Vector2 At)> MarkCall = new("Chart.Mark", Route.Anyone,
        (w, v) => { w.Write(v.As); w.Write(v.Id); w.Write(v.Page); w.Write(v.Bits); w.Write(v.Era); w.Write(v.Kind); Put(w, v.At); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte(), Get(r)), (p, v) => TakeMark(p, v.As, v.Id, v.Page, v.Bits, v.Era, v.Kind, v.At), Delivery.Queued);

    private static readonly RemoteCall<(byte Author, byte Id, bool Hall)> EraseCall = new("Chart.Erase", Route.Anyone,
        (w, v) => { w.Write(v.Author); w.Write(v.Id); w.Write(v.Hall); }, r => (r.ReadByte(), r.ReadByte(), r.ReadBoolean()), (p, v) => TakeErase(p, v.Author, v.Id, v.Hall), Delivery.Queued);

    // Hazel に short の書き手は無い (int の 4 バイトになる) ので、読み手の ReadInt16 と合わせて 2 バイトで書く。
    // 動かした分だけを送る (2 人が同時に動かしても、着く順に関わらず同じ所に落ち着く)
    private static readonly RemoteCall<(byte Author, byte Id, bool Hall, short X, short Y)> MoveCall = new("Chart.Move", Route.Anyone,
        (w, v) => { w.Write(v.Author); w.Write(v.Id); w.Write(v.Hall); w.Write((ushort)v.X); w.Write((ushort)v.Y); },
        r => (r.ReadByte(), r.ReadByte(), r.ReadBoolean(), r.ReadInt16(), r.ReadInt16()), (p, v) => TakeMove(p, v.Author, v.Id, v.Hall, v.X, v.Y), Delivery.Queued);

    private static readonly RemoteCall<(byte Author, byte Id, bool On)> DenyCall = new("Chart.Deny", Route.Anyone,
        (w, v) => { w.Write(v.Author); w.Write(v.Id); w.Write(v.On); }, r => (r.ReadByte(), r.ReadByte(), r.ReadBoolean()), (p, v) => TakeDeny(p, v.Author, v.Id, v.On), Delivery.Queued);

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
            if (_mine != null) EndLine(); // モニターの前で書いている途中で会議が始まった
            bool ended = now == 0;
            _meeting = now;
            Turn(ended);
            SkyMonitor.OnMeeting(!ended);
        }
        return now != 0;
    }

    // 会議の始まりで 1 つ進める。終わりには前の会議までの物を消す (今回の記録は「前回」に、作戦は試合中の地図に残る)
    private static void Turn(bool ended)
    {
        if (ended) Drop(_era);
        else _era++;
        Reset();
        SkyMonitor.Redraw(); // 薄さが変わる
    }

    private static void Drop(int before)
    {
        for (int i = All.Count - 1; i >= 0; i--) if (All[i].Era < before) Remove(i);
        Early.Clear();
        foreach (var k in Ghosts) SkyMonitor.Erase(k);
        Ghosts.Clear();
        for (int i = Scars.Count - 1; i >= 0; i--)
        {
            if (Scars[i].Era >= before) continue;
            SkyMonitor.Erase(Scars[i]);
            Scars.RemoveAt(i);
        }
    }

    private static void Reset()
    {
        Array.Clear(Replies, 0, Replies.Length);
        Array.Clear(Spent, 0, Spent.Length);
        Array.Clear(Asked, 0, Asked.Length);
        Array.Clear(Spoke, 0, Spoke.Length);
        Array.Clear(Answers, 0, Answers.Length);
        Array.Clear(Before, 0, Before.Length);
        _clock = 0f;
        _shipAsks = 0;
        _shipAt = ShipFirst;
        _mine = null;
        Changed++;
    }

    // 船を閉じる時
    internal static void Clear()
    {
        _meeting = 0;
        Drop(int.MaxValue);
        Reset();
        _era = 0;
        SkyMonitor.Clear();
        SkyVoice.Clear();
    }

    private static bool Voting(MeetingHud hud) => hud.state is MeetingHud.MeetingStates.Discussion or MeetingHud.MeetingStates.NotVoted or MeetingHud.MeetingStates.Voted;

    // 自分が書けるか (会議の始まりの動きの間と、結果が出た後は書けない)
    internal static bool CanWrite => _meeting != 0 && MeetingHud.Instance && Voting(MeetingHud.Instance) && PortKit.Alive(PlayerControl.LocalPlayer);

    // 生きているかは送る側だけが確かめる (CanWrite)。受け手が確かめると、倒れた知らせと入れ違った時に、捨てる端末と受け取る端末に分かれる
    private static bool From(PlayerControl p) { if (Sync() && p) return true; Dropped++; return false; }

    internal static Reply Of(byte id) => Replies[id];
    internal static int AsksLeft => PlayerControl.LocalPlayer ? Math.Max(0, AsksEach - Asked[PlayerControl.LocalPlayer.PlayerId]) : 0;
    internal static bool LocalRewriter => CanRewrite && PortKit.IsImpostor(PlayerControl.LocalPlayer);
    // 会議を呼べる 5 か所のモニターの前で書き換えられるか (試合中・回数に限り無し)
    private static bool HallHand => _meeting == 0 && _era > 0 && SkyMonitor.InHall && LocalRewriter && PortKit.Alive(PlayerControl.LocalPlayer);
    internal static bool HallReady => HallHand && Time.unscaledTime >= _hallNext;
    // 書き換えの残り (モニターの前では数えない)
    internal static int RewritesLeft => _meeting == 0 ? HallReady ? 1 : 0 : LocalRewriter ? Math.Max(0, Rewrites - Spent[PlayerControl.LocalPlayer.PlayerId]) : 0;
    private static bool MayRewrite(PlayerControl p, bool hall) => CanRewrite && PortKit.IsImpostor(p) && (hall || Spent[p.PlayerId] < Rewrites);
    // 何かに手を付けられるか (会議で書く・モニターの前で書き換える)
    internal static bool CanTouch => CanWrite || HallHand;
    internal static bool InMeeting => _meeting != 0;
    internal static int Era => _era;
    internal static int BoardOf(Ink k) => k.Plan ? Plan : _meeting != 0 && k.Era == _era ? Now : Last;
    // 前の会議の作戦 (書いた人が新しく書くまで、薄く残る)
    internal static bool Old(Ink k) => k.Plan && _meeting != 0 && k.Era < _era;
    private static byte Bits(int board) => (byte)((board == Plan ? PlanBit : 0) | (_meeting == 0 ? HallBit : 0));
    private static byte EraOn(int board) => (byte)(board == Last && _meeting != 0 ? Math.Max(0, _era - 1) : _era);
    private static PlayerControl Body(byte id) => GameData.Instance ? GameData.Instance.GetPlayerById(id)?.Object : null;

    // ---- 受け取る (自分の分も同じ道を通す) ----

    private static Ink Find(byte author, byte id)
    {
        for (int i = All.Count - 1; i >= 0; i--) if (All[i].Author == author && All[i].Id == id) return All[i];
        return null;
    }

    // モニターの前での書き換えは、届くまでの間に会議が始まったり本人が倒れたりしても受け取る (端末ごとに食い違わないように)
    private static bool Ready(PlayerControl p, bool hall)
    {
        if (!hall) return From(p);
        Sync();
        if (p && Enabled) return true;
        Dropped++;
        return false;
    }

    // 新しく書き始めた物。ほかの人の字なら、権利を 1 つ使う
    private static Ink Start(PlayerControl p, byte who, byte id, byte page, byte kind, byte bits, byte era)
    {
        byte author = p.PlayerId;
        bool plan = (bits & PlanBit) != 0, hall = (bits & HallBit) != 0;
        if (page >= SkyMap.PageCount) return null;
        if (who == Self) who = author;
        if (who != author)
        {
            if (!MayRewrite(p, hall)) return null;
            Rewrote(author, hall);
        }
        else if (hall) return null; // 試合中に、自分の字で書き足すことはできない
        else if (plan)
            for (int i = All.Count - 1; i >= 0; i--) if (All[i].Plan && All[i].As == author && All[i].Era < era) Remove(i); // 新しい作戦を書き始めたら、前の分は下げる
        var ink = new Ink { Author = author, Id = id, As = who, Page = page, Kind = kind, Plan = plan, Era = era };
        ink.Stale = ink.Forged && !LocalRewriter;
        All.Add(ink);
        return ink;
    }

    private static void Wait(byte author, byte id, Action<Ink> act) { if (Early.Count < 64) Early.Add((author, id, act)); }

    private static void Arrived(Ink ink)
    {
        for (int i = 0; i < Early.Count && All.Contains(ink);)
        {
            var e = Early[i];
            if (e.Author != ink.Author || e.Id != ink.Id) { i++; continue; }
            Early.RemoveAt(i);
            e.Do(ink);
        }
    }

    private static void Rewrote(byte author, bool hall)
    {
        if (!hall) Spent[author]++;
        else if (PlayerControl.LocalPlayer && PlayerControl.LocalPlayer.PlayerId == author) _hallNext = Time.unscaledTime + HallGap;
        Changed++;
    }

    private static void TakeInk(PlayerControl p, byte who, byte id, byte page, byte bits, byte era, bool done, Vector2[] at)
    {
        bool hall = (bits & HallBit) != 0;
        if (!p || !Sync() && !hall) return;
        var ink = Find(p.PlayerId, id);
        // 書いている途中で倒れた人の続きは受け取る (本人の画面と同じ所まで伸ばして終える)。書き始められるのは会議の間とモニターの前だけ
        if (ink == null && !Ready(p, hall)) return;
        if (ink == null) ink = at.Length > 0 ? Start(p, who, id, page, Line, bits, era) : null;
        if (ink == null || ink.Done || ink.Kind != Line) { Dropped++; return; }
        foreach (var q in at) if (ink.At.Count < MaxPoints) ink.At.Add(q);
        ink.Done = done;
        SkyMonitor.Draw(ink);
        if (!done) return;
        Answered(ink);
        Arrived(ink);
    }

    private static void TakeMark(PlayerControl p, byte who, byte id, byte page, byte bits, byte era, byte kind, Vector2 at)
    {
        if (!Ready(p, (bits & HallBit) != 0)) return;
        if (kind == Line || kind >= Kinds || Find(p.PlayerId, id) != null) { Dropped++; return; }
        var ink = Start(p, who, id, page, kind, bits, era);
        if (ink == null) { Dropped++; return; }
        ink.At.Add(at);
        ink.Done = true;
        SkyMonitor.Draw(ink);
        if (kind == Flag && !ink.Forged) SkyVoice.Say(new Text("Sky.Voice.Flag").With("place", SkyMap.PlaceOn(page, at)).ToString());
        Answered(ink);
        Arrived(ink);
    }

    // 書いた本人と、その字の持ち主は消せる。ほかの人が消すのは書き換え
    private static void TakeErase(PlayerControl p, byte author, byte id, bool hall)
    {
        if (!Ready(p, hall)) return;
        var ink = Find(author, id);
        bool own = author == p.PlayerId;
        if (ink == null && own) return; // 同じ人の知らせは順に届くので、もう消えている
        if (ink == null || !ink.Done && !own)
        {
            bool may = MayRewrite(p, hall);
            if (may) Rewrote(p.PlayerId, hall);
            byte by = p.PlayerId;
            Wait(author, id, k => { if (may || k.As == by) Vanish(k, k.As != by, true); });
            return;
        }
        bool mine = ink.As == p.PlayerId;
        if (!mine && !own)
        {
            if (!MayRewrite(p, hall)) { Dropped++; return; }
            Rewrote(p.PlayerId, hall);
        }
        Vanish(ink, !mine, mine || !own);
    }

    // hidden = こっそり消す: 見ている人の画面からは、目を離した時に消える
    // scar = 汚れを残す (自分の偽物を片付けた時は残さない。残すと、作って消すのを繰り返してほかの汚れを押し出せる)
    private static void Vanish(Ink ink, bool hidden, bool scar)
    {
        int i = All.IndexOf(ink);
        if (i < 0) return;
        if (scar) Scar(ink);
        if (!hidden || LocalRewriter || !ink.Go) { Remove(i); return; }
        ink.Gone = ink.Stale = true;
        All.RemoveAt(i);
        Ghosts.Add(ink);
        Changed++;
    }

    private static void TakeMove(PlayerControl p, byte author, byte id, bool hall, short x, short y)
    {
        if (!Ready(p, hall)) return;
        if (!MayRewrite(p, hall)) { Dropped++; return; }
        Rewrote(p.PlayerId, hall);
        var ink = Find(author, id);
        if (ink == null || !ink.Done) Wait(author, id, k => Slide(k, x, y, author != p.PlayerId));
        else Slide(ink, x, y, author != p.PlayerId);
    }

    private static void Slide(Ink ink, short x, short y, bool scar)
    {
        // 汚れは最初にあった所の 1 つだけ
        foreach (var k in Scars) if (k.Author == ink.Author && k.Id == ink.Id) scar = false;
        if (scar) Scar(ink);
        if (!LocalRewriter) { ink.Was ??= new List<Vector2>(ink.At); ink.Stale = true; }
        for (int i = 0; i < ink.At.Count; i++) ink.At[i] = FxMath.V2(ink.At[i].x + x / Grain, ink.At[i].y + y / Grain);
        if (LocalRewriter) SkyMonitor.Renew(ink);
    }

    private static void TakeDeny(PlayerControl p, byte author, byte id, bool on)
    {
        if (!From(p)) return;
        var ink = Find(author, id);
        if (ink == null || !ink.Done) { Wait(author, id, k => { if (k.As == p.PlayerId) { k.Denied = on; SkyMonitor.ShowDenied(k); } }); return; }
        if (ink.As != p.PlayerId || ink.Denied == on) return;
        ink.Denied = on;
        SkyMonitor.ShowDenied(ink);
        if (on) SkyVoice.Say(new Text("Sky.Voice.Denied").With("name", NameOf(p)).ToString(), true);
    }

    // 消した所・動かす前の所の汚れ。元の形は残さず、真ん中の 1 点だけを覚える
    private static void Scar(Ink k)
    {
        var at = k.At[k.At.Count / 2];
        foreach (var q in Scars)
        {
            float dx = q.At[0].x - at.x, dy = q.At[0].y - at.y;
            if (q.Page == k.Page && q.Plan == k.Plan && q.Era == k.Era && dx * dx + dy * dy < ScarGap * ScarGap) return;
        }
        if (Scars.Count >= MaxScars) { SkyMonitor.Erase(Scars[0]); Scars.RemoveAt(0); }
        var scar = new Ink { Author = k.Author, Id = k.Id, As = k.As, Page = k.Page, Kind = k.Kind, Plan = k.Plan, Era = k.Era, Done = true, Scar = true, Stale = !LocalRewriter };
        scar.At.Add(at);
        Scars.Add(scar);
        SkyMonitor.Draw(scar);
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

    // 書いた人が答えたことにする。なりすました物は数えない (画面に出る前に、返事の字で気づかれる)
    private static void Answered(Ink ink)
    {
        if (ink.Forged || ink.Plan || _meeting == 0) return;
        byte who = ink.Author;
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

    // 使っていない番号 (モニターの前での書き換えは何度でもできるので、ひと回りすることがある)
    private static byte NextId()
    {
        byte me = PlayerControl.LocalPlayer.PlayerId;
        for (int i = 0; i < 256; i++) if (Find(me, ++_next) == null) break;
        return _next;
    }

    // その板に、その人の字で書けるか
    internal static bool CanStart(byte who, int board)
    {
        if (who == Self) return CanWrite && board != Last;
        if (!CanTouch || RewritesLeft <= 0) return false;
        int n = 0;
        foreach (var k in All) if (k.Forged && k.Author == PlayerControl.LocalPlayer.PlayerId) n++;
        return n < MaxForged;
    }

    // 1 枚に書ける数を超えたら、自分の一番古い物を消す。消すことも送る (数えるのは書いた本人だけ)
    private static void Room(int board)
    {
        var lp = PlayerControl.LocalPlayer;
        int n = 0;
        Ink old = null;
        for (int i = All.Count - 1; i >= 0; i--)
            if (All[i].Author == lp.PlayerId && !All[i].Forged && All[i].Era == _era && All[i].Plan == (board == Plan)) { n++; old = All[i]; }
        if (n >= MaxItems) EraseAt(old);
    }

    internal static bool BeginLine(byte who, int board, int page, Vector2 at)
    {
        if (!CanStart(who, board)) return false;
        if (who == Self) Room(board);
        _mineBits = Bits(board);
        _mine = Start(PlayerControl.LocalPlayer, who, NextId(), (byte)page, Line, _mineBits, EraOn(board));
        if (_mine == null) return false;
        _mine.At.Add(at);
        _sent = 0;
        _sendAt = Time.unscaledTime + SendSec;
        return true;
    }

    private static byte _mineBits;
    internal static bool Writing => _mine != null;
    internal static int WritingPage => _mine?.Page ?? -1;

    // 書いている線を伸ばす。点の間が近すぎる分は足さない
    internal static void Extend(Vector2 at, float step)
    {
        if (_mine == null) return;
        if (!CanTouch || _mine.At.Count >= MaxPoints) { EndLine(); return; }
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
        Answered(ink);
    }

    private static void SendLine(Ink ink)
    {
        byte who = ink.As == ink.Author ? Self : ink.As;
        do
        {
            int n = Math.Min(Chunk, ink.At.Count - _sent);
            var part = ink.At.GetRange(_sent, n).ToArray();
            _sent += n;
            InkCall.Send((who, ink.Id, ink.Page, _mineBits, ink.Era, ink.Done && _sent >= ink.At.Count, part));
        }
        while (_sent < ink.At.Count);
        _sendAt = Time.unscaledTime + SendSec;
    }

    internal static void Place(byte who, int board, int page, byte kind, Vector2 at)
    {
        if (!CanStart(who, board)) return;
        if (who == Self) Room(board);
        byte id = NextId(), bits = Bits(board), era = EraOn(board);
        MarkCall.Send((who, id, (byte)page, bits, era, kind, at));
        TakeMark(PlayerControl.LocalPlayer, who, id, (byte)page, bits, era, kind, at);
    }

    // 自分の書いた物・自分の字の物は、いつでも消せる。それ以外は書き換えの権利が要る
    internal static bool CanErase(Ink k)
    {
        byte me = PlayerControl.LocalPlayer.PlayerId;
        return k.Done && CanTouch && (k.As == me ? CanWrite && BoardOf(k) != Last : _meeting != 0 && k.Author == me || RewritesLeft > 0);
    }

    internal static void EraseAt(Ink ink)
    {
        if (!CanErase(ink)) return;
        bool hall = _meeting == 0;
        byte author = ink.Author, id = ink.Id;
        EraseCall.Send((author, id, hall));
        TakeErase(PlayerControl.LocalPlayer, author, id, hall);
    }

    internal static bool CanMove(Ink k) => k.Done && LocalRewriter && CanTouch && RewritesLeft > 0;

    internal static void Shift(Ink ink, Vector2 by)
    {
        if (!CanMove(ink)) return;
        // 頁の左下より外へは出さない (位置は 0 から上だけを送れる)
        foreach (var q in ink.At) { if (q.x + by.x < 0f) by.x = -q.x; if (q.y + by.y < 0f) by.y = -q.y; }
        short x = (short)FxMath.Clamp(by.x * Grain, -32000f, 32000f), y = (short)FxMath.Clamp(by.y * Grain, -32000f, 32000f);
        if (x == 0 && y == 0) return;
        bool hall = _meeting == 0;
        MoveCall.Send((ink.Author, ink.Id, hall, x, y));
        TakeMove(PlayerControl.LocalPlayer, ink.Author, ink.Id, hall, x, y);
    }

    internal static bool CanDeny(Ink k) => CanWrite && k.Done && k.As == PlayerControl.LocalPlayer.PlayerId;

    internal static void Deny(Ink ink)
    {
        if (!CanDeny(ink)) return;
        bool on = !ink.Denied;
        DenyCall.Send((ink.Author, ink.Id, on));
        TakeDeny(PlayerControl.LocalPlayer, ink.Author, ink.Id, on);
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
        if (_meeting == 0 && !MeetingHud.Instance)
        {
            if (_mine == null) return;
            if (!CanTouch) EndLine();
            else if (Time.unscaledTime >= _sendAt && _mine.At.Count > _sent) SendLine(_mine);
            return;
        }
        if (!Sync()) return;
        var hud = MeetingHud.Instance;
        if (_mine != null && !CanWrite) EndLine(); // 書いている途中で投票が締め切られた・倒れた
        if (_mine != null && Time.unscaledTime >= _sendAt && _mine.At.Count > _sent) SendLine(_mine);
        if (!Voting(hud)) return;
        float was = _clock;
        _clock += Time.fixedDeltaTime;
        if (was < 2f && _clock >= 2f) SkyVoice.Say(new Text(_era > 1 && CanRewrite ? "Sky.Voice.OpenLast" : "Sky.Voice.Open").ToString()); // 書き換えがあってもなくても同じ言葉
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
            case "line" when a.Length >= 8: // line <番号|me> <誰の字|255> <頁> x1 y1 x2 y2 … (板は board で選ぶ)
            case "mark" when a.Length >= 7: // mark <番号|me> <誰の字|255> <頁> <種類> x y
            {
                var p = a[1] == "me" ? PlayerControl.LocalPlayer : Body(B(1));
                if (!p) return "ERR chart no player";
                if (cmd == "mark")
                {
                    int board = SkyMonitor.Board;
                    if (p.AmOwner) Place(B(2), board, B(3), B(4), FxMath.V2(F(5), F(6)));
                    else { byte id = NextId(); MarkCall.SendAs(p, (B(2), id, B(3), Bits(board), EraOn(board), B(4), FxMath.V2(F(5), F(6)))); TakeMark(p, B(2), id, B(3), Bits(board), EraOn(board), B(4), FxMath.V2(F(5), F(6))); }
                    break;
                }
                var at = new List<Vector2>();
                for (int i = 4; i + 3 < a.Length; i += 2)
                    for (int k = i == 4 ? 0 : 1; k <= 8; k++) at.Add(FxMath.V2(F(i) + (F(i + 2) - F(i)) * k / 8f, F(i + 1) + (F(i + 3) - F(i + 1)) * k / 8f));
                if (p.AmOwner)
                {
                    if (!BeginLine(B(2), SkyMonitor.Board, B(3), at[0])) return "ERR chart refused " + Stats();
                    for (int i = 1; i < at.Count; i++) Extend(at[i], 0.001f);
                    EndLine();
                }
                else
                {
                    byte id = NextId();
                    byte bits = Bits(SkyMonitor.Board), era = EraOn(SkyMonitor.Board);
                    var pts = at.GetRange(0, Math.Min(at.Count, Chunk)).ToArray();
                    InkCall.SendAs(p, (B(2), id, B(3), bits, era, true, pts));
                    TakeInk(p, B(2), id, B(3), bits, era, true, pts);
                }
                break;
            }
            case "ask" when a.Length >= 2: AskFor(B(1)); break;
            case "ship" when a.Length >= 2: { byte seen = a.Length > 2 ? B(2) : Answers[B(1)]; AskCall.Send((B(1), true, seen)); TakeAsk(PlayerControl.LocalPlayer, B(1), true, seen); } break;
            case "askbots": AskBots = !AskBots; break;
            case "forget": Forget(); break;
            case "erase" when a.Length >= 2: { int i = int.Parse(a[1]); if (i < All.Count) EraseAt(All[i]); break; }
            case "move" when a.Length >= 4: { int i = int.Parse(a[1]); if (i < All.Count) Shift(All[i], FxMath.V2(F(2), F(3))); break; }
            case "eraseid" when a.Length >= 3: EraseCall.Send((B(1), B(2), _meeting == 0)); TakeErase(PlayerControl.LocalPlayer, B(1), B(2), _meeting == 0); break; // まだ届いていない物を消す (届く順の入れ替わりの確かめ)
            case "deny" when a.Length >= 2: { int i = int.Parse(a[1]); if (i < All.Count) Deny(All[i]); break; }
            default: if (cmd.Length > 0) { string r = SkyMonitor.Command(a); if (r != null) return r; } break;
        }
        return "OK chart " + Stats();
    }

    private static string Stats()
    {
        var sb = new System.Text.StringBuilder($"on={Enabled} meeting={_meeting != 0} clock={_clock:0.0} write={CanWrite} items={All.Count} dropped={Dropped} asks={AsksLeft} rewrites={RewritesLeft} shipAsks={_shipAsks} shipAt={_shipAt:0} era={_era} ghosts={Ghosts.Count} scars={Scars.Count} early={Early.Count} {SkyMonitor.Describe()} replies=");
        for (int i = 0; i < Replies.Length; i++) if (Replies[i] != Reply.None) sb.Append($"{i}:{Replies[i]} ");
        foreach (var k in All) { float h = 0f; foreach (var q in k.At) h = h * 31f % 997f + (int)(q.x * Grain + 0.5f) + (int)(q.y * Grain + 0.5f) * 3; sb.Append($"[{k.Author}.{k.Id} as{k.As} p{k.Page} k{k.Kind} n{k.At.Count} {(k.Done ? "done" : "…")} h{h:0} b{BoardOf(k)} e{k.Era}{(k.Denied ? " denied" : "")}]"); }
        sb.Append(" wait=");
        foreach (var k in All) if (k.Stale) sb.Append($"{k.Author}.{k.Id} ");
        return sb.ToString();
    }
}

[HarmonyPatch(typeof(ChatController), nameof(ChatController.AddChat))]
internal static class SkyChartChatPatch
{
    public static void Postfix([HarmonyArgument(0)] PlayerControl sourcePlayer) => SkyChart.OnChat(sourcePlayer);
}
