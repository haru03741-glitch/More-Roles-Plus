using System;
using System.Collections.Generic;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Roles;
using UnityEngine;

namespace MoreRolesPlus.Flight;

// 化物が勝った後 (時間切れ・船体が尽きた) の映像。戦いが終わった瞬間から全員に流し、終わってから試合を終える。
//   船の中: 灯りが落ち、部屋の入り口に鯨幕が下り、赤い逆光の中で全員がうずくまって手を合わせ、根と花に呑まれて木になる (DefeatShip)
//   船の外: 赤い街の中のスケルドが、継ぎ目から噴き出す根と白菊に包まれて内側から弾ける (表の振り付け)
// 3D にいた人 (席の人・化物の本人) は暗転して船の中へ戻ってから見る。まだ見ていない人が 1 人でもいれば全部、全員が見ていれば短い版。
// 試合を終えるのは映像の後で、その時のホストが終える (どの端末も終える時刻を持つので、途中でホストが替わっても残らない)
internal static class DefeatFilm
{
    private const byte Version = 1;              // 映像を作り直したら上げる (見た人にも、もう一度全部流す)
    private const float CoverSec = 0.35f;        // 3D にいた人の画面が暗くなるまで
    private const float FullShip = 7.0f, BriefShip = 2.6f;   // 船の中の長さ
    private const float FullOut = 4.9f, BriefOut = 2.9f;     // 船の外の長さ (表の長さ + 終わりの暗転・表が終われば、そこから暗転だけを残す)
    private const float CutSec = 0.3f;           // 船の中から外へ移る暗転
    private const float FullDark = 2.0f, BriefDark = 1.0f;   // 弾けた後の暗転 (勝利画面の前)
    private const float ClaimWait = 1.5f;        // ホストが替わった時、与した人の名乗り直しが届くのを待つ

    internal static bool On { get; private set; }
    private static byte _abyss = 255;
    private static bool _brief, _solo, _fromArena, _left, _outside, _outDone, _ended;
    private static double _start, _endAt, _hostReadyAt;
    private static int _shipGen;

    private static float ShipLen => _brief ? BriefShip : FullShip;
    private static float OutLen => _brief ? BriefOut : FullOut;
    private static float DarkLen => _brief ? BriefDark : FullDark;
    internal static float Total(bool brief) => CoverSec + (brief ? BriefShip + CutSec + BriefOut + BriefDark : FullShip + CutSec + FullOut + FullDark);

    // 3D の中にいるのが映像のためか (自分からは出られない・位置の電文を送らない)
    internal static bool HoldsArena => On && _outside && !_outDone;
    // 抜け殻の人か (映像の間は船に残った体を木のまま保つ)
    internal static bool Of(byte id) => On && _abyss == id;
    // 会議や時戻しの途中・3D の絵が無い端末では流さない
    private static bool Wanted => !MeetingHud.Instance && ShipStatus.Instance && ShipStatus.Instance.Type == ShipStatus.MapType.Ship;

    // ---- 見た記録 (戦いが始まった時に、見た映像の番号をホストへ届ける) ----
    private static readonly HashSet<byte> Seen = new();
    private static readonly RemoteCall<byte> SeenAsk = new("DefeatFilm.Seen", Route.ToHost,
        (w, v) => w.Write(v), r => r.ReadByte(), (s, v) => { if (s && v >= Version) Seen.Add(s.PlayerId); }, perSecond: 2);

    internal static void ReportSeen()
    {
        if (AmongUsClient.Instance && AmongUsClient.Instance.AmHost) Seen.Clear();
        SeenAsk.Send((byte)Math.Clamp(Plugin.DefeatFilmSeen.Value, 0, 255));
    }

    // ホスト: 戦いの終わりに配る値 (0 = 全部・1 = 短い版・2 = 流さずにすぐ終える)。ホストが流せない時 (会議の途中) は誰にも流さない
    internal const byte None = 2;
    internal static byte HostWho() => !Wanted ? None : FilmKit.CountPeople(Seen) >= FilmKit.CountPeople(null) ? (byte)1 : (byte)0;

    // ---- 全員: 戦いの終わりから ----
    // 練習戦で化物に負けた: 自分の端末だけで流す (試合は終えない)
    internal static bool Practice(bool? brief = null) => Begin(255, brief ?? Plugin.DefeatFilmSeen.Value >= Version, solo: true);

    internal static bool Begin(byte abyss, bool brief, bool solo = false)
    {
        Stop();
        var lp = PlayerControl.LocalPlayer;
        if (!Wanted || !lp) return false;
        On = true;
        _abyss = abyss;
        _brief = brief;
        _solo = solo;
        _fromArena = Arena.Active;
        _left = !_fromArena;
        _outside = _outDone = _ended = false;
        _shipGen = Terrain.GameClock.ShipGen;
        _start = FlightWire.Mono();
        _endAt = _start + Total(brief);
        _hostReadyAt = 0;
        if (Minigame.Instance) Minigame.Instance.Close();
        if (Vanilla.Chat is { } chat && chat.IsOpenOrOpening) chat.ForceClosed();
        if (MapBehaviour.Instance && MapBehaviour.Instance.IsOpen) MapBehaviour.Instance.Close();
        if (!_fromArena) Arena.HoldHud(true);
        // 外の場面の化物は戦いの時の姿 (肌と遺影) のまま出す。戦いの終わりで手放した肌を、映像の間は持っておく
        if (abyss != 255) Battle.ShowMourned(abyss, pin: true);
        MrpBundle.WantBossSkin(16, true);
        FilmKit.VoteBegin(Skip, solo: solo);
        Plugin.Logger.LogInfo($"[DefeatFilm] begin abyss={abyss} brief={brief} arena={_fromArena} solo={solo}");
        return true;
    }

    // どの道で終わっても呼ぶ
    internal static void Stop()
    {
        if (!On) return;
        On = false;
        FlightCineChain.Stop();
        if (_outside && !_outDone) Battle.LeaveFilm();
        if (!_left) Battle.LeaveForFilm();
        DefeatShip.Stop();
        Arena.HoldHud(false);
        FilmKit.Black(0f);
        FilmKit.VoteEnd();
        MrpBundle.WantBossSkin(16, false);
        MournPhotos.Clear();
        _abyss = 255;
        Plugin.Logger.LogInfo("[DefeatFilm] end");
    }

    internal static void Tick()
    {
        if (!On) return;
        var lp = PlayerControl.LocalPlayer;
        if (!ShipStatus.Instance || _shipGen != Terrain.GameClock.ShipGen || !lp) { Stop(); return; }
        double now = FlightWire.Mono();
        float t = (float)(now - _start);
        HostTick(now);
        if (now >= _endAt + (_solo ? 0.0 : FilmKit.HostLostSec)) { Stop(); return; } // 終わりが届かない時の備え (勝利画面へ移れば先に片付く)
        // 3D にいた人: 暗くしてから船の中へ戻る
        if (!_left)
        {
            FilmKit.Black(t / (CoverSec * 0.8f));
            if (t < CoverSec) return;
            Battle.LeaveForFilm();
            _left = true;
            Arena.HoldHud(true);
        }
        float s = t - CoverSec;
        if (s < ShipLen)
        {
            // 船の中: 頭で暗転から明ける (3D から戻った人だけ)
            if (_fromArena) FilmKit.Black(1f - s / 0.4f);
            DefeatShip.Tick(s / ShipLen, _brief, _abyss);
        }
        else if (!_outside)
        {
            // 船の中から外へ: 暗くしてから 3D の場面へ入る
            float c = (s - ShipLen) / CutSec;
            FilmKit.Black(c);
            if (c >= 1f) GoOutside();
        }
        else if (_outside && !_outDone && !FlightCineChain.On) OutDone(false); // 3D を途中で出された
        if (_outDone) FilmKit.Black(1f);
        FilmKit.VoteTick(true);
    }

    private static void GoOutside()
    {
        _outside = true;
        DefeatShip.Stop();
        byte[] table = FilmKit.Table(_brief ? "defeat_brief" : "defeat");
        string r = table == null ? "no table" : Battle.EnterFilm(false, true);
        if (r == "ok")
        {
            CitySync.ApplyAll();
            MonsterWeather.ForceStage = 2; // 戦いの終わりの空 (渦と夕暮れ) から続ける
            if (FlightCineChain.One(table, () => OutDone(true))) { FilmKit.Black(0f); return; }
            r = "cine";
        }
        // 3D に入れない端末・表がまだ無い: 暗いまま終わりを待つ
        Plugin.Logger.LogWarning($"[DefeatFilm] outside failed {r}");
        OutDone(false);
    }

    // whole = 外の場面を最後まで流した (見た記録を付ける)
    private static void OutDone(bool whole)
    {
        if (_outDone) return;
        _outDone = true;
        if (_outside) Battle.LeaveFilm();
        FilmKit.Black(1f);
        // 弾けた後の暗転だけを残して終える (表が早く終わっても、遅れても、ここから数える)
        double at = FlightWire.Mono() + DarkLen;
        if (at < _endAt) _endAt = at;
        if (whole && !_brief && !_solo && Plugin.DefeatFilmSeen.Value < Version) Plugin.DefeatFilmSeen.Value = Version;
    }

    // 全員が飛ばした: 暗くして、すぐ終える (見た記録は付けない)
    private static void Skip()
    {
        Plugin.Logger.LogInfo("[DefeatFilm] skipped by all");
        FlightCineChain.Stop();
        DefeatShip.Stop();
        if (_outside && !_outDone) Battle.LeaveFilm();
        _outside = _outDone = true;
        FilmKit.Black(1f);
        _endAt = FlightWire.Mono() + 0.4;
    }

    // ---- ホスト: 映像の後に化物の勝ちで終える ----
    private static void HostTick(double now)
    {
        var c = AmongUsClient.Instance;
        if (_solo || _ended || !c || !c.AmHost || now < _endAt || now < _hostReadyAt) return;
        _ended = true;
        Plugin.Logger.LogInfo("[DefeatFilm] host ends the game");
        GameEnd.WinBySabotage(BattlePledge.MonsterResult());
    }

    // ホストが替わった (全員の端末で)。新しいホストは、与した人の名乗り直しが届いてから終える
    internal static void OnHostChanged()
    {
        if (!On || _solo) return;
        _hostReadyAt = FlightWire.Mono() + ClaimWait;
    }

    internal static string Stat() => $"on={On} brief={_brief} solo={_solo} arena={_fromArena} left={_left} out={_outside}/{_outDone} t={(On ? FlightWire.Mono() - _start : 0):0.0} endIn={(On ? _endAt - FlightWire.Mono() : 0):0.0} {FilmKit.VoteStat}";
}
