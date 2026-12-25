using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物を退けた後の映像。戦いが終わった瞬間から全員に全画面で流す: 最後の一撃の後、化物は倒れずに吠え切り、背を向けて退いていく。
// 街と空は外側から溶け、化物の足元の島だけが星の中に残る。左右から鯨幕が引かれ、閉じる間際に振り返る。幕も流れ落ちると、元の宇宙に船だけが残る。
// 3D にいた人はそのまま、船の中にいた人は暗転して 3D へ入る (戦いで壊れた街は同じ壊れ方で出す)。
// まだ見ていない人が 1 人でもいれば全部、全員が見ていれば短い版。終わると船の中へ戻り、囚われの人が棺から出てくる (ホストが戻す)
internal static class RetreatFilm
{
    private const byte Version = 8;             // 映像を作り直したら上げる (見た人にも、もう一度全部流す)
    private const float FullLen = 30.63f, BriefLen = 12.07f; // 表の長さ (全部・短い版)
    private const float CoverSec = 0.35f;       // 船の中の人の画面が暗くなるまで (3D にいた人もこの時刻に場面を替える)
    private const float Margin = 1.4f;          // 場面の読み込みの遅れと、3D から戻って明けるまで

    internal static bool On { get; private set; }
    private static byte _abyss = 255;
    private static bool _brief, _entered, _staged, _left, _inside;
    private static double _start, _end;
    private static int _shipGen;

    internal static bool HoldsArena => On && _entered && !_left;
    // 船の中へ戻るまでの秒
    internal static float Total(bool brief) => CoverSec + (brief ? BriefLen : FullLen) + Margin;
    // 会議や時戻しの途中・3D の絵が無い端末では流さない
    internal static bool Wanted => !MeetingHud.Instance && ShipStatus.Instance && ShipStatus.Instance.Type == ShipStatus.MapType.Ship;

    // ---- 見た記録 (戦いが始まった時に、見た映像の番号をホストへ届ける) ----
    private static readonly HashSet<byte> Seen = new();
    private static readonly RemoteCall<byte> SeenAsk = new("RetreatFilm.Seen", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => { if (s && v >= Version) Seen.Add(s.PlayerId); }, perSecond: 2);

    internal static void ReportSeen()
    {
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) Seen.Clear();
        SeenAsk.Send((byte)Math.Clamp(Plugin.RetreatFilmSeen.Value, 0, 255));
    }

    // 抜け殻の人か (映像の間は船に残った体を木のまま保つ)
    internal static bool Of(byte id) => On && _abyss == id;

    // ホスト: 全員が見ているので短い版にするか
    internal static bool HostBrief => FilmKit.CountPeople(Seen) >= FilmKit.CountPeople(null);

    // ---- 全員: 戦いの終わりから ----
    // 練習戦で化物を退けた: 自分の端末だけで流す
    internal static bool Practice() => Begin(255, Plugin.RetreatFilmSeen.Value >= Version);

    internal static bool Begin(byte abyss, bool brief)
    {
        Stop();
        var lp = PlayerControl.LocalPlayer;
        if (!Wanted || !lp) return false;
        On = true;
        _abyss = abyss;
        _brief = brief;
        _entered = _staged = _left = false;
        _inside = Arena.Active;
        _shipGen = Terrain.GameClock.ShipGen;
        _start = FlightWire.Mono();
        _end = _start + Total(brief);
        if (Minigame.Instance) Minigame.Instance.Close();
        if (Vanilla.Chat is { } chat && chat.IsOpenOrOpening) chat.ForceClosed();
        if (MapBehaviour.Instance && MapBehaviour.Instance.IsOpen) MapBehaviour.Instance.Close();
        if (abyss != 255) Battle.ShowMourned(abyss, pin: true);
        MrpBundle.WantBossSkin(8, true);
        if (!_inside) Arena.HoldHud(true);
        FilmKit.VoteBegin(Skip, solo: abyss == 255);
        Plugin.Logger.LogInfo($"[RetreatFilm] begin abyss={abyss} brief={brief} inside={_inside}");
        return true;
    }

    // どの道で終わっても呼ぶ
    internal static void Stop()
    {
        if (!On) return;
        On = false;
        FlightCineChain.Stop();
        Leave();
        Arena.HoldHud(false);
        FilmKit.Black(0f);
        FilmKit.VoteEnd();
        MrpBundle.WantBossSkin(8, false);
        MournPhotos.Clear();
        byte abyss = _abyss;
        _abyss = 255;
        Plugin.Logger.LogInfo("[RetreatFilm] end");
        if (abyss != 255 && ShipStatus.Instance && _shipGen == Terrain.GameClock.ShipGen) Roles.Impostor.Abyss.Retreated(abyss);
    }

    private static void Leave()
    {
        if (_staged && !_left) Battle.LeaveFilm();
        else if (!_staged) Battle.LeaveForFilm(); // 場面を替える前に終わった: 戦いの 3D に残っている人を船の中へ戻す
        _left = true;
    }

    // 自分の端末の映像を、少なくともあと sec 秒は終えない
    internal static void HoldEnd(float sec)
    {
        if (On) _end = System.Math.Max(_end, FlightWire.Mono() + sec);
    }

    internal static void Tick()
    {
        if (!On) return;
        var lp = PlayerControl.LocalPlayer;
        if (!ShipStatus.Instance || _shipGen != Terrain.GameClock.ShipGen || !lp || MeetingHud.Instance) { Stop(); return; }
        double now = FlightWire.Mono();
        float t = (float)(now - _start);
        if (now >= _end) { Stop(); return; }
        if (!_entered)
        {
            if (!_inside) FilmKit.Black(t / (CoverSec * 0.8f));
            if (t >= CoverSec) Enter();
        }
        else if (!_left && !FlightCineChain.On) { Back(false); FilmKit.VoteWithout(); } // 3D を途中で出された: 取り残さず船の中へ
        FilmKit.VoteTick(_entered && !_left);
    }

    private static void Enter()
    {
        _entered = true;
        FilmKit.Black(1f);
        byte[] table = FilmKit.Table(_brief ? "retreat_brief" : "retreat");
        Battle.LeaveForFilm();
        _staged = true;
        string r = table == null ? "no table" : Battle.EnterFilm(false, true);
        if (r == "ok")
        {
            CitySync.ApplyAll();
            MonsterWeather.ForceStage = 2; // 戦いの終わりの空 (渦と夕暮れ) から続ける
            if (FlightCineChain.One(table, () => Back(true))) { FilmKit.Black(0f); return; }
            r = "cine";
        }
        // 3D に入れない端末: 暗いまま待たせず、船の中で終わりを待つ
        Plugin.Logger.LogWarning($"[RetreatFilm] stage failed {r}");
        Leave();
        FilmKit.Black(0f);
        FilmKit.VoteWithout();
    }

    private static void Back(bool whole)
    {
        Leave();
        if (whole && !_brief && Plugin.RetreatFilmSeen.Value < Version) Plugin.RetreatFilmSeen.Value = Version;
    }

    // 全員が飛ばした: 暗くして船の中へ戻る (見た記録は付けない)
    private static void Skip()
    {
        Plugin.Logger.LogInfo("[RetreatFilm] skipped by all");
        FlightCineChain.Stop();
        _entered = true;
        Leave();
        FilmKit.Black(1f);
        _end = FlightWire.Mono() + 0.4;
        BattleAftermath.Hurry(_end);
    }

    internal static string Stat() => $"on={On} brief={_brief} entered={_entered} left={_left} inside={_inside} t={(On ? FlightWire.Mono() - _start : 0):0.0} {FilmKit.VoteStat}";
}
