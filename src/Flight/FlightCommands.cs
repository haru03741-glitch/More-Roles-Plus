using System;
using System.Globalization;
using MoreRolesPlus.Bridge;

namespace MoreRolesPlus.Flight;

// 3D の艦隊戦の確かめ用の命令 (bridge)
internal static class FlightCommands
{
    private const int HiddenLayer = 27; // どのカメラも写さない層 (show の確かめ用)

    internal static void Register()
    {
        TestBridge.Register("flight", "[enter [的の数] | exit | stat | as <形> <チーム> | net [hz <n> | loop <欠ける%> <遅れms> | loop off] | set <名前> <値> | boom | params | view <yaw> <pitch> <距離> [見る点 x y z] | input <pitch> <yaw> <roll> <fire> <boost> <brake> <秒> | dodge <-1|1> | uturn | shoot [横のずれ] | tail [距離] | ship [weapon|hatch|shields|rpcweapon|rpchatch|rpcshields]] 3D の艦隊戦に一人で入る (開発用)", (line, reply) =>
        {
            string[] args = line.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            string sub = args.Length > 0 ? args[0] : "stat";
            switch (sub)
            {
                case "enter":
                    {
                        int n = args.Length > 1 && int.TryParse(args[1], out int t) ? t : 3;
                        // enter [的の数] [city|space|town] (town = 焼いた街・川と橋のある街並み)
                        if (args.Length > 2) Arena.Stage = args[2] == "space" ? 0 : (args[2] == "town" ? 2 : 1);
                        string r;
                        try { r = Arena.Enter(n); }
                        catch (System.Exception e) { Plugin.Logger.LogError($"flight enter: {e}"); Arena.Exit(); r = e.GetType().Name + ": " + e.Message; }
                        reply(r == "ok" ? "OK flight enter" : "ERR flight " + r);
                        return;
                    }
                case "fog":
                    {
                        // fog <0..1> [霞む距離]: 確かめ用。映像の霧の濃さを手で決める
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        FlightCity.FogDist = G(2, FlightCity.FogDist);
                        FlightCity.Fog(G(1, 0f));
                        reply($"OK flight fog {G(1, 0f)} dist={FlightCity.FogDist}");
                        return;
                    }
                case "nest":
                    {
                        // nest gate: 宇宙の幕の奥に化物を置いて入る (化物の側から見た映像の場面)
                        if (args.Length > 1 && args[1] == "gate") { string gr = Battle.EnterGateNest(); reply(gr == "ok" ? "OK flight nest gate" : "ERR flight " + gr); return; }
                        // nest [0|1] [大きさ] [巣の高さ] [巣の半径]: 戦いと同じ夜の街の巣に一人で入る (1 = 自分が化物・0 = 自分はスケルドで化物は的)
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        Battle.MonsterScale = G(2, Battle.MonsterScale);
                        Battle.NestPos = new UnityEngine.Vector3(0f, G(3, Battle.NestPos.y), 0f);
                        Battle.NestRadius = G(4, Battle.NestRadius);
                        string r = Battle.DebugNest(args.Length > 1 && args[1] == "0" ? 0 : 1);
                        reply(r.StartsWith("ok") ? "OK flight nest " + r : "ERR flight " + r);
                        return;
                    }
                case "spar":
                    {
                        // spar [腕前 0..1] [秒]: 化物の練習戦 (自動で飛ぶスケルドと戦う・何も送らない) / spar off / spar stat / spar auto <0|1> (化物も自動 = 釣り合いを測る)
                        string op = args.Length > 1 ? args[1] : "";
                        if (op == "off") { Spar.Stop(); reply("OK flight spar off"); return; }
                        if (op == "stat") { reply("OK flight spar " + Spar.Stat() + " | " + Monster.Stat() + " " + Rites.Stat() + " " + Bloom.Stat() + " " + Lunge.Stat()); return; }
                        if (op == "hp" && args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float shp)) { Spar.DebugMonsterHp(shp); reply($"OK flight spar hp stage={Spar.Stage}"); return; }
                        if (op == "final") { Spar.EnterFinal(FlightWire.Mono()); reply($"OK flight spar final={(Spar.Final ? 1 : 0)}"); return; }
                        if (op == "grip")
                        {
                            // spar grip [lift <bx> <bz> | row <z の帯> <量> | col <x の帯> <量>]: 街を掴む技を照準なしで出す / 引数なしで今の値
                            if (args.Length < 4) { reply("OK flight spar " + CityGrip.Stat() + " " + FlightCity.SlideInfo()); return; }
                            int.TryParse(args[3], out int ga);
                            int gb = 0; float gv = 0f;
                            if (args.Length > 4) { int.TryParse(args[4], out gb); float.TryParse(args[4], NumberStyles.Float, CultureInfo.InvariantCulture, out gv); }
                            string gr = CityGrip.Debug(args[2], ga, gb, gv);
                            reply(gr == null ? "OK flight spar grip " + CityGrip.Stat() : "ERR flight spar grip " + gr);
                            return;
                        }
                        // spar ship [化物の腕前 0..1] [秒] [auto]: 船の練習戦 (自分がスケルドを操り、自動の化物と戦う・auto = 自分の船も自動で飛ばして測る)
                        if (op == "ship")
                        {
                            if (args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float msk)) Spar.MonsterSkill = Math.Clamp(msk, 0f, 1f);
                            Spar.Duration = args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float psd) ? psd : 0f;
                            Spar.PilotAuto = args.Length > 4 && args[4] == "auto";
                            string pr = Spar.Start(true);
                            reply(pr == null ? $"OK flight spar ship monster={Spar.MonsterSkill:0.00} auto={(Spar.PilotAuto ? 1 : 0)}" : "ERR flight " + pr);
                            return;
                        }
                        // spar lunge [秒]: 突進のボタンをその秒だけ押す / spar autolunge <0|1>: 自動の化物が突進を使うか
                        if (op == "lunge") { if (args.Length > 2) { if (!float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float lh)) { reply("ERR flight spar lunge [sec]"); return; } Lunge.Press(lh); } reply("OK flight spar " + Lunge.Stat() + $" pos=({Spar.MonsterPos.x:0},{Spar.MonsterPos.z:0})"); return; }
                        if (op == "autolunge") { Spar.AutoLunge = args.Length > 2 && args[2] == "1"; reply($"OK flight spar autolunge={(Spar.AutoLunge ? 1 : 0)}"); return; }
                        if (op == "slip") { Spar.SlipBeam = args.Length > 2 && args[2] == "1"; reply($"OK flight spar slip={(Spar.SlipBeam ? 1 : 0)}"); return; }
                        if (op == "human") { Spar.HumanDodge = args.Length > 2 && args[2] == "1"; reply($"OK flight spar human={(Spar.HumanDodge ? 1 : 0)}"); return; }
                        if (op == "chase") { Arena.ChaseBot = args.Length > 2 && args[2] == "1"; reply($"OK flight spar chase={(Arena.ChaseBot ? 1 : 0)}"); return; }
                        if (op == "snd") { reply("OK flight spar " + FlightSound.VoiceStat()); return; }
                        if (op == "autobloom") { Spar.AutoBloom = args.Length > 2 && args[2] == "1"; reply($"OK flight spar autobloom={(Spar.AutoBloom ? 1 : 0)}"); return; }
                        if (op == "trace") { Spar.Trace = !Spar.Trace; reply($"OK flight spar trace={Spar.Trace}"); return; }
                        if (op == "auto") { Spar.Auto = args.Length > 2 && args[2] is "1" or "2"; Spar.AimOnly = args.Length > 2 && args[2] == "2"; reply($"OK flight spar auto={(Spar.Auto ? 1 : 0)}"); return; }
                        if (float.TryParse(op, NumberStyles.Float, CultureInfo.InvariantCulture, out float sk)) Spar.Skill = Math.Clamp(sk, 0f, 1f);
                        Spar.Duration = args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float sd) ? sd : 0f;
                        string r = Spar.Start();
                        reply(r == null ? $"OK flight spar skill={Spar.Skill:0.00}" : "ERR flight " + r);
                        return;
                    }
                case "place":
                    {
                        // place <x> <y> <z> [yaw] [pitch]: 自分の船を置き直す (街を近くから見る確かめ用)
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        reply(Arena.DebugPlace(new UnityEngine.Vector3(G(1, 0), G(2, 0), G(3, 0)), G(4, 0), G(5, 0)) ? "OK flight place" : "ERR flight not active");
                        return;
                    }
                case "body":
                    // body: 自分の船が化物の体に触れているか・真ん中からの距離・見えている体までの隙間 (確かめ用)
                    reply("OK flight body " + Monster.BodyStat());
                    return;
                case "hold":
                    {
                        // hold <x> <y> <z> [yaw] [pitch] | hold off: 確かめ用。自分の船を毎フレームそこへ置き直す
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        bool on = !(args.Length > 1 && args[1] == "off");
                        Arena.DebugHold(on, new UnityEngine.Vector3(G(1, 0), G(2, 0), G(3, 0)), G(4, 0), G(5, 0));
                        reply("OK flight hold " + (on ? "on" : "off"));
                        return;
                    }
                case "hurt":
                    {
                        // hurt <番号> breach [強さ] [押す 0|1] | hp <割合> | wreck: 確かめ用。船が裂ける・傷んで煙を引く・散る様子
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        int slot = args.Length > 1 && int.TryParse(args[1], out int hs) ? hs : 0;
                        string op = args.Length > 2 ? args[2] : "breach";
                        reply(Arena.DebugHurt(slot, op, G(3, 1f), G(4, 0f) > 0.5f) ? $"OK flight hurt {slot} {op}" : "ERR flight hurt");
                        return;
                    }
                case "alarm":
                    // 確かめ用: 夜の街の警報 (明かりの明滅とサイレン) を今すぐ
                    FlightCity.StartAlarm(args.Length > 1 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float sec) ? sec : 5.5f);
                    reply(FlightCity.Active ? "OK flight alarm" : "ERR flight no city");
                    return;
                case "cars":
                    {
                        // cars mark [半径]: 船の真下の周りで、式が「いる」と見ている車に緑の印 / cars hit <x> <z> <横の位置> [前後の幅]: その辺りの車線の車を 1 台撃ったことにする (街の座標)
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        string op = args.Length > 1 ? args[1] : "stat";
                        if (!FlightCity.Active) { reply("ERR flight no city"); return; }
                        if (op == "mark") { reply($"OK flight cars marked={FlightCars.Mark(G(2, 120f))}"); return; }
                        if (op == "hit") { reply(FlightCars.DebugHit(G(2, 0f), G(3, 0f), G(4, 0f), G(5, 30f)) ? $"OK flight cars hit at {FlightCars.LastBurn.x:0.0} {FlightCars.LastBurn.z:0.0}" : "ERR flight cars none"); return; }
                        reply($"OK flight cars burned={FlightCars.Burned}");
                        return;
                    }
                case "as":
                    {
                        // as <形 0=スケルド 1=化物> <チーム 0|1>: 次に入る時の自分の船 (2 窓で別のチームとして入る確かめ用)
                        Arena.LocalModel = args.Length > 1 && int.TryParse(args[1], out int am) ? am : 0;
                        Arena.LocalTeam = args.Length > 2 && int.TryParse(args[2], out int at) ? at & 1 : 0;
                        reply($"OK flight as model={Arena.LocalModel} team={Arena.LocalTeam}");
                        return;
                    }
                case "net":
                    {
                        // net: 通信の状態 / net hz <n> (0 = 鯖で決める) / net loop <欠ける%> <遅れms> [揺れms] / net loop off
                        string op = args.Length > 1 ? args[1] : "stat";
                        if (op == "hz" && args.Length > 2 && int.TryParse(args[2], out int hz))
                        {
                            FlightWire.HzOverride = Math.Clamp(hz, 0, 60);
                            FlightWire.RefreshHz();
                            FlightParams.Values[FlightParams.Find("interpDelay")] = FlightWire.InterpDelay;
                            Arena.PushParams();
                        }
                        else if (op == "loop" && args.Length > 2 && args[2] == "off") FlightWire.LoopOff();
                        else if (op == "loop")
                        {
                            FlightWire.LoopLossPct = args.Length > 2 && int.TryParse(args[2], out int lp) ? lp : 0;
                            FlightWire.LoopDelayMs = args.Length > 3 && int.TryParse(args[3], out int ld) ? ld : 80;
                            FlightWire.LoopJitterMs = args.Length > 4 && int.TryParse(args[4], out int lj) ? lj : 30;
                            FlightWire.LoopOn = true;
                        }
                        reply("OK flight net " + FlightWire.Stat());
                        return;
                    }
                case "hull":
                    {
                        // hull: 船内の揺れとひずみの状態 / hull hit <区画 (-1 = 任せる)> <量> (ホスト) / hull jolt <dx> <dy> <強さ> / hull push <x> <y> / hull scale <倍率>
                        string op = args.Length > 1 ? args[1] : "stat";
                        float H(int i, float d) => args.Length > i && float.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : d;
                        if (op == "hit") HullStress.Hit((int)H(2, -1f), H(3, 20f));
                        else if (op == "jolt") ShipMotion.Jolt(H(2, 1f), H(3, 0f), H(4, 0.8f));
                        else if (op == "push") ShipMotion.DebugPush(H(2, 0f), H(3, 1f));
                        else if (op == "scale") HullStress.Scale = H(2, 1f);
                        else if (op == "outer") { OuterCity.Enabled = H(2, 1f) > 0.5f; if (!OuterCity.Enabled) OuterCity.Stop(); }
                        reply($"OK flight hull {OuterCity.Stat()} {ShipSway.Stat()} {HullStress.Stat()} {Terrain.StrainCracks.Stat()}");
                        return;
                    }
                case "battle":
                    {
                        // battle start [PlayerId] (ホスト・省略は自分) | sit | stand | touch | open | bite | tongue | end | set <dur|stun|hull|monster|reach|blast|mouth|eye|spit|bite|bitereach|bitewait|tongue|tonguewait|pull> <値> | stat
                        string op = args.Length > 1 ? args[1] : "stat";
                        if (op == "start")
                        {
                            var who = args.Length > 2 && byte.TryParse(args[2], out byte pid) ? Roles.PortKit.ById(pid) : PlayerControl.LocalPlayer;
                            string why = Battle.HostStart(who);
                            reply(why == null ? "OK flight battle " + Battle.Stat() : "ERR flight battle " + why);
                            return;
                        }
                        // pull = 自分が席の人を掴む/離す・pull <番号> <0|1> = その人に掴ませる・seat <番号> = その人を席に着かせる (ホスト)
                        if (op == "pull" && args.Length > 3 && byte.TryParse(args[2], out byte pullBy)) BattleSeat.DebugPull(pullBy, args[3] == "1");
                        else if (op == "pull") BattleSeat.Toggle();
                        else if (op == "seat" && args.Length > 2 && int.TryParse(args[2], out int seatBy)) Battle.DebugSeat(seatBy);
                        else if (op == "sit" || op == "stand" || op == "touch") Battle.DebugAsk(op == "sit" ? (byte)0 : op == "stand" ? (byte)1 : (byte)2);
                        // 化物の技を押す: open (口を開いたまま) | bite (閉じて噛む) | tongue (舌を 1 回)
                        // 席の時戻しの人が T を長押しする: hold <秒>
                        else if (op == "hold" && args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float holdSec)) BattleRewind.ForceHold = holdSec;
                        else if (op == "open") Monster.ForceHold = true;
                        else if (op == "bite") Monster.ForceHold = false;
                        else if (op == "tongue") Monster.ForceTongue = true;
                        // 自分が船の時: 的の化物に柱を撃たせる (席の画面の確かめ用)
                        // 化物の画面の見え方を替える (V と同じ)
                        else if (op == "view") Arena.ToggleMonsterView();
                        // 席の画面のタスクの棒に出す化物の耐久を決め打ちにする: bar <0..1> (負で本物の値へ戻す)
                        else if (op == "bar" && args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float barHp)) FlightHijack.DebugHp = barHp;
                        else if (op == "dummybeam") { if (!Arena.DebugDummyBeam()) { reply("ERR flight battle dummybeam (enter as a ship first)"); return; } }
                        // 攻撃のボタンを押す (本物の押下と同じ道): attack <秒> (0.1 = 噛みつき・1 = 柱・3 = 薙ぎ払い)
                        else if (op == "attack" && args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float asec)) Monster.PressAttack(asec);
                        // 化物の耐久を減らす (ホスト・段を変える): mhurt <量>
                        else if (op == "mhurt" && args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float mh))
                        { if (!FlightWire.HostHurtMonster((byte)Battle.AbyssId, mh)) { reply("ERR flight battle mhurt"); return; } }
                        // 大技を 1 回: rite <1 根の葬列 | 2 鯨幕 | 3 納棺 | 4 葬列> (待ちを無視)
                        else if (op == "rite" && args.Length > 2 && int.TryParse(args[2], out int rk) && rk is >= 1 and <= 4) Rites.Force = rk;
                        // 花の弾幕を 1 回: bloom <1 散華 | 2 彼岸花 | 3 白菊の献花> (待ちを無視)
                        else if (op == "bloom" && args.Length > 2 && int.TryParse(args[2], out int bk) && bk is >= 1 and <= 3) Bloom.Force = bk;
                        // 受け持ちを強くする (ホスト): station <0 砲 | 1 足 | 2 盾>
                        else if (op == "station" && args.Length > 2 && int.TryParse(args[2], out int stk)) BattleStations.DebugBoost(stk);
                        // 席の人の画面: 振り返る秒 lookback <秒>
                        else if (op == "lookback" && args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float lbs)) CabinView.ForcedT = lbs;
                        // 眷属の取引: kin [offer <番号> | yes <番号> | no <番号> | accept | decline] (offer/yes/no はホスト・yes/no はダミーの答え・accept/decline は自分のボタン)
                        else if (op == "kin")
                        {
                            string ko = args.Length > 2 ? args[2] : "";
                            var kp = args.Length > 3 && byte.TryParse(args[3], out byte kid) ? Roles.PortKit.ById(kid) : null;
                            if (ko == "offer" && kp) BattleKin.HostOfferTo(kp);
                            else if (ko is "yes" or "no" && kp) BattleKin.DebugAnswer(kp, ko == "yes");
                            else if (ko is "accept" or "decline") BattleKin.DebugPress(ko == "accept");
                            reply("OK flight battle kin " + BattleKin.Stat());
                            return;
                        }
                        // 与する/己の道: pledge [side <番号> | yes | no] (side はホスト・ダミーが与する / yes・no は自分の窓のボタン)
                        else if (op == "pledge")
                        {
                            string po = args.Length > 2 ? args[2] : "";
                            if (po == "side" && args.Length > 3 && byte.TryParse(args[3], out byte pid2)) BattlePledge.DebugSide(Roles.PortKit.ById(pid2));
                            else if (po is "yes" or "no") BattlePledge.DebugPress(po == "yes");
                            reply("OK flight battle pledge " + BattlePledge.Stat());
                            return;
                        }
                        // 根の侵食と窓のヘドロ: blight [creep <部屋> | sludge | work <番号> <1 ヘドロ|2 根> 0|1 | toggle <1|2> | map | arm <部屋> | armsludge | hit]
                        //   (creep/sludge/work/hit はホスト・toggle は自分の拭く/断つボタン・map は本編のサボタージュのボタンを押す・arm/armsludge は開いた地図のボタンを押す)
                        else if (op == "blight")
                        {
                            string bo = args.Length > 2 ? args[2] : "";
                            if (bo == "creep" && args.Length > 3 && System.Enum.TryParse<SystemTypes>(args[3], true, out var cr)) BattleBlight.HostForce(cr);
                            else if (bo == "sludge") BattleBlight.HostForceSludge();
                            else if (bo == "work" && args.Length > 5 && byte.TryParse(args[3], out byte bw) && byte.TryParse(args[4], out byte bk2)) BattleBlight.DebugWork(Roles.PortKit.ById(bw), bk2, args[5] == "1");
                            else if (bo == "toggle" && args.Length > 3 && byte.TryParse(args[3], out byte tk)) BattleBlight.DebugToggle(tk);
                            else if (bo == "map") KinSabotage.DebugOpen();
                            else if (bo == "armsludge") KinSabotage.DebugPress(BattleBlight.Sludge, 255);
                            else if (bo == "arm" && args.Length > 3 && System.Enum.TryParse<SystemTypes>(args[3], true, out var ar)) KinSabotage.DebugPress(BattleBlight.Creep, (byte)ar);
                            else if (bo == "hit") BattleBlight.HostOnHit();
                            reply("OK flight battle " + BattleBlight.Stat() + " " + KinSabotage.Stat() + " " + BattleComms.Stat() + " " + BlightArt.Stat());
                            return;
                        }
                        // 終える (ホスト): end [down | timeout] (省くと打ち切り・down = 化物を退けた・timeout = 時間切れ = 化物の勝ち)
                        else if (op == "end") Battle.HostEnd(args.Length > 2 && args[2] == "down" ? Battle.EndReason.MonsterDown : args.Length > 2 && args[2] == "timeout" ? Battle.EndReason.Timeout : Battle.EndReason.Aborted);
                        else if (op == "set" && args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float bv))
                        {
                            switch (args[2])
                            {
                                case "dur": Battle.DurationSec = bv; break;
                                case "idle": BattleSeat.IdleSec = bv; break;
                                case "pullneed": BattleSeat.Need = (int)bv; break;
                                case "drain": Battle.EmptyDrain = bv; break;
                                case "votesec": BattleMeeting.VoteSec = bv; break;
                                case "meetings": BattleMeeting.Max = (int)bv; break;
                                case "stun": Battle.StunSec = bv; break;
                                case "hull": Battle.HullMax = bv; break;
                                case "monster": Battle.MonsterBase = bv; break;
                                case "grace": Battle.KillGraceMax = bv; break;
                                case "boostsec": BattleStations.BoostSec = bv; break;
                                case "finalsec": Battle.FinalSec = bv; break;
                                case "reach": Battle.TouchReach = bv; break;
                                case "blast": Battle.BlastEvery = bv; break;
                                case "mouth": Battle.MouthMul = bv; break;
                                case "eye": Battle.EyeMul = bv; break;
                                case "spit": Battle.SpitMul = bv; break;
                                case "bite": Monster.BiteDmg = bv; break;
                                case "bitereach": Monster.BiteReach = bv; break;
                                case "bitewait": Monster.BiteWait = bv; break;
                                case "tongue": Monster.TongueDmg = bv; break;
                                case "lunge": Lunge.Enabled = bv > 0f; break;
                                case "lungespeed": Lunge.Speed = bv; break;
                                case "lungefar": Lunge.Far = bv; break;
                                case "lungelock": Lunge.LockSec = bv; break;
                                case "lungeland": Lunge.LandSec = bv; break;
                                case "lungewait": Lunge.Wait = bv; break;
                                case "lungedmg": Lunge.Dmg = bv; break;
                                case "lungeopen": Lunge.OpenMul = bv; break;
                                case "bloomwait": Bloom.Wait = bv; break;
                                case "sange": Bloom.SangeDmg = bv; break;
                                case "higan": Bloom.HiganDmg = bv; break;
                                case "kiku": Bloom.KikuDmg = bv; break;
                                case "rangefull": Battle.RangeFull = bv; break;
                                case "rangefar": Battle.RangeFar = System.Math.Max(bv, Battle.RangeFull + 1f); break;
                                case "rangemul": Battle.RangeFarMul = bv; break;
                                case "tonguewait": Monster.TongueWait = bv; break;
                                case "beamturn": Monster.BeamTurnK = bv; break;
                                case "chargeturn": Monster.ChargeTurnK = bv; break;
                                case "chargelock": Monster.ChargeLock = bv; break;
                                case "pull": Monster.PullSpeed = bv; break;
                                case "blight": BattleBlight.AutoChance = bv; break;
                                case "blightcd": BattleBlight.Cooldown = bv; break;
                                case "cutsec": BattleBlight.CutSec = bv; break;
                                case "camlift": Arena.TurretLift = bv; break;
                                case "camlook": Arena.TurretLook = bv; break;
                                case "camback": Arena.TurretBack = bv; break;
                                case "camside": Arena.TurretSide = bv; break;
                                case "eyeup": Arena.EyeUp = bv; break;
                                case "eyeback": Arena.EyeBack = bv; break;
                                default: reply("ERR flight battle set " + args[2]); return;
                            }
                        }
                        reply("OK flight battle " + Battle.Stat() + " city:" + CitySync.Stat());
                        return;
                    }
                case "city":
                    {
                        // city cut <0|1>: 確かめ用。次に入る焼いた街を切る線で割るか (0 = 割らない街と見比べる)
                        // city row <z の帯 -11..11> <x へのずれ> [速さ] / city col <x の帯> <z へのずれ> [速さ]: 帯をずらす (真ん中の帯 0 は動かない)
                        // city lift <x の帯 -4..4> <z の帯 -4..4> <高さ> [速さ]: 升を上下させる (負 = 沈む・真ん中の升は動かない) / city reset: 全部を元へ / city: 今の値
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        string op = args.Length > 1 ? args[1] : "";
                        if (op == "cut" && args.Length > 2 && FlightCity.SetCut(args[2] != "0")) { reply($"OK flight city cut {args[2]}"); return; }
                        if ((op == "row" || op == "col") && args.Length > 3 && FlightCity.SlideBand(op == "row", (int)G(2, 0), G(3, 0), G(4, 0))) { reply($"OK flight city {op} {FlightCity.SlideInfo()}"); return; }
                        if (op == "lift" && args.Length > 4 && FlightCity.SlideLift((int)G(2, 0), (int)G(3, 0), G(4, 0), G(5, 0))) { reply($"OK flight city lift {FlightCity.SlideInfo()}"); return; }
                        if (op == "reset" && FlightCity.Active) { FlightCity.SlideReset(); reply("OK flight city reset"); return; }
                        if (op == "" && FlightCity.Active) { reply($"OK flight city {FlightCity.SlideInfo()}"); return; }
                        reply("ERR flight city cut <0|1> | row <band> <dx> [speed] | col <band> <dz> [speed] | lift <bx> <bz> <h> [speed] | reset");
                        return;
                    }
                case "exit":
                    Arena.Exit();
                    reply("OK flight exit");
                    return;
                case "stat":
                    reply($"OK flight active={Arena.Active} {Arena.Stats}");
                    return;
                case "quake":
                    // 確かめ用: 前に読んでからの揺れの一番大きい値 (カメラ・地面の波・震え・殻)
                    reply($"OK flight quake {MonsterQuake.TakeInfo()}");
                    return;
                case "weather":
                    {
                        // 確かめ用: weather = 今の空と風 / weather <0|1|2> = 段を固定 / weather auto = 耐久から / weather down = 倒した時の晴れ間 /
                        // weather abyss <0..3> = 技の出来事 / weather rite <cue> <種類> = 大技の出来事
                        string w = args.Length > 1 ? args[1] : "";
                        if (w == "auto") MonsterWeather.ForceStage = -1;
                        else if (w == "abyss" && args.Length > 2 && int.TryParse(args[2], out int ak)) MonsterWeather.OnAbyss(ak);
                        else if (w == "rite" && args.Length > 3 && int.TryParse(args[2], out int rc) && int.TryParse(args[3], out int rk)) MonsterWeather.OnRite(rc, rk);
                        else if (w.Length > 0 && int.TryParse(w, NumberStyles.Integer, CultureInfo.InvariantCulture, out int st)) MonsterWeather.ForceStage = Math.Clamp(st, 0, 2);
                        reply($"OK flight weather {MonsterWeather.Info()}");
                        return;
                    }
                case "kw":
                    // kw <名前> <0|1>: 確かめ用。シェーダの使い分け (MRP_SOLID・MRP_LITE) を手で替えて見比べる
                    if (args.Length < 3) { reply("ERR flight kw <名前> <0|1>"); return; }
                    if (args[2] == "1") UnityEngine.Shader.EnableKeyword(args[1]); else UnityEngine.Shader.DisableKeyword(args[1]);
                    reply("OK flight kw");
                    return;
                case "show":
                    {
                        // show <名前の正規表現> <0|1>: 確かめ用。3D の描画物を名前で消す・戻す (重さの切り分け) / 引数なしで名前ごとの数と頂点の数
                        var count = new System.Collections.Generic.SortedDictionary<string, (int n, int on, int verts)>();
                        var re = args.Length > 2 ? new System.Text.RegularExpressions.Regex(args[1]) : null;
                        foreach (var r in UnityEngine.Object.FindObjectsOfType<UnityEngine.MeshRenderer>(true))
                        {
                            if (!r || (r.gameObject.layer != Arena.Layer && r.gameObject.layer != HiddenLayer)) continue;
                            string rn = r.gameObject.name;
                            if (re != null) { if (re.IsMatch(rn)) r.gameObject.layer = args[2] == "0" ? HiddenLayer : Arena.Layer; continue; }
                            var mf = r.GetComponent<UnityEngine.MeshFilter>();
                            int vc = mf && mf.sharedMesh ? mf.sharedMesh.vertexCount : 0;
                            string key = System.Text.RegularExpressions.Regex.Replace(rn, "[0-9]+", "#");
                            count.TryGetValue(key, out var c0);
                            bool vis = r.enabled && r.gameObject.activeInHierarchy; // Android には isVisible が無い
                            count[key] = (c0.n + 1, c0.on + (vis ? 1 : 0), c0.verts + (vis ? vc : 0));
                        }
                        var ssb = new System.Text.StringBuilder("OK flight show");
                        foreach (var kv in count) ssb.Append($" {kv.Key}={kv.Value.on}/{kv.Value.n}:{kv.Value.verts}");
                        reply(ssb.ToString());
                        return;
                    }
                case "props":
                    {
                        // props: 街の小物の種類ごとの最初の 1 つの位置 (街灯・街路樹・自販機・ベンチ・公園の灯と木・車)。近くで撮る確かめ用
                        var f = FlightCity.PropFirst;
                        reply($"OK flight props lamp={f[0].x:0},{f[0].y:0} tree={f[1].x:0},{f[1].y:0} vend={f[2].x:0},{f[2].y:0} bench={f[3].x:0},{f[3].y:0} park={f[4].x:0},{f[4].y:0} car={f[5].x:0},{f[5].y:0}");
                        return;
                    }
                case "skyline":
                    {
                        // skyline [刻み] [輪の数]: 確かめ用。化物の巣からの距離の輪ごとの、立っている棟の上の高さの最大
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        reply($"OK flight skyline nest={Battle.NestPos.y:0}{FlightCity.Skyline(Battle.NestPos.x, Battle.NestPos.z, G(1, 200), (int)G(2, 16))}");
                        return;
                    }
                case "mourn":
                    {
                        // mourn [<番号> ...] | sway <大きさ> | off: 確かめ用。化物の遺影に写す人を手で決める (先頭 = 真ん中の大きな遺影)
                        if (args.Length > 2 && args[1] == "sway") MournPhotos.Sway(float.Parse(args[2], CultureInfo.InvariantCulture));
                        else if (args.Length > 1)
                        {
                            var ids = new System.Collections.Generic.List<byte>();
                            for (int i = 1; i < args.Length; i++) if (byte.TryParse(args[i], out byte id)) ids.Add(id);
                            if (ids.Count == 0) MournPhotos.Clear(); else MournPhotos.Show(ids, pin: true);
                        }
                        reply("OK flight mourn " + MournPhotos.Stat());
                        return;
                    }
                case "film":
                    {
                        // film [stat] | start <深淵の番号> [full|brief] (ホスト・儀式を通さずに映像を始める) | vote (自分が飛ばすを押す) | seen <番号> (見た記録を書き換える) | gap <秒> (木になる絵と花の間の暗い間・全員の端末で同じにする)
                        string op = args.Length > 1 ? args[1] : "stat";
                        if (op == "start" && args.Length > 2 && byte.TryParse(args[2], out byte who))
                        {
                            var p = Roles.PortKit.ById(who);
                            string no = p ? RiteFilm.HostBegin(p, p.GetTruePosition(), args.Length > 3 ? (args[3] == "brief" ? 1 : 0) : -1) : "no player";
                            reply(no == null ? "OK flight film start" : "ERR flight film " + no);
                            return;
                        }
                        if (op == "vote") FilmKit.TestVote();
                        if (op == "seen" && args.Length > 2 && int.TryParse(args[2], out int sv)) Plugin.RiteFilmSeen.Value = Plugin.RetreatFilmSeen.Value = sv;
                        if (op == "gap" && args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float gap)) RiteFilm.Gap = Math.Clamp(gap, 0f, 6f);
                        reply("OK flight film " + RiteFilm.Stat() + " | retreat " + RetreatFilm.Stat());
                        return;
                    }
                case "tower":
                    {
                        // 確かめ用: tower down | up (戦いの間に電波塔が倒れた事にする・戻す)
                        if (args.Length > 1) FlightCity.SetTowerDown(args[1] == "down");
                        reply($"OK flight tower down={FlightCity.TowerDown}");
                        return;
                    }
                case "cine":
                    {
                        // 確かめ用: cine load <軌道の表のファイル> | play [秒] | seek <秒> (止めてその時刻を見せる) | pause (止める・続ける) | stop | stat
                        string op = args.Length > 1 ? args[1] : "stat";
                        float T(int k) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 0f;
                        if (op == "load")
                        {
                            string path = args.Length > 2 ? string.Join(" ", args, 2, args.Length - 2) : "";
                            if (!System.IO.File.Exists(path)) { reply("ERR flight cine no file"); return; }
                            reply(FlightCine.Load(System.IO.File.ReadAllBytes(path)) ? $"OK flight cine load acts={FlightCine.Count}" : "ERR flight cine bad table");
                            return;
                        }
                        if (op == "chain")
                        {
                            // chain <1 本目の表>|<2 本目の表>[|exit]: 今の場面で 1 本目を流し、暗いコマの間に夜の街の巣へ入れ替えて 2 本目を流す。exit を付けると終わりに暗くして 3D を出る
                            string[] two = (args.Length > 2 ? string.Join(" ", args, 2, args.Length - 2) : "").Split('|');
                            if (two.Length < 2 || !System.IO.File.Exists(two[0]) || !System.IO.File.Exists(two[1])) { reply("ERR flight cine no file"); return; }
                            bool ok = FlightCineChain.Start(System.IO.File.ReadAllBytes(two[0]), System.IO.File.ReadAllBytes(two[1]), () => Battle.DebugNest(0).StartsWith("ok"), two.Length > 2 && two[2] == "exit" ? Arena.Exit : null);
                            reply(ok ? "OK flight cine chain" : "ERR flight cine chain");
                            return;
                        }
                        if (op == "stop") FlightCineChain.Stop();
                        float now = op == "play" ? FlightCine.Ctl(1, T(2)) : op == "seek" ? FlightCine.Ctl(2, T(2)) : op == "pause" ? FlightCine.Ctl(3, 0f) : op == "stop" ? FlightCine.Ctl(0, 0f) : FlightCine.Ctl(-1, 0f);
                        reply($"OK flight cine {op} t={now.ToString("0.000", CultureInfo.InvariantCulture)} ev={Arena.CineLastEvent} {FlightSound.LoopStat()}");
                        return;
                    }
                case "view":
                    {
                        // view <yaw> <pitch> <距離> [見る点 x y z (船の中の座標)] (距離 0 = 普段のカメラへ戻す・負 = 船の向きに付けず場面の軸で見る)
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        Arena.SetView(G(1, 0), G(2, 20), G(3, 0), G(4, 0), G(5, 0), G(6, 0));
                        reply($"OK flight view {G(1, 0)} {G(2, 20)} {G(3, 0)}");
                        return;
                    }
                case "bdmg":
                    {
                        // bdmg <削る量> [x y z] [撃った所 x y z]: 確かめ用。点 (省略は自分の船の 150 前) に一番近い立っている棟を削る。
                        // 撃った所 (省略は自分の船) から点への向きへ、高い棟は倒れる
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        var at = args.Length > 4 ? new UnityEngine.Vector3(G(2, 0), G(3, 0), G(4, 0)) : Arena.LocalShipPos + Arena.LocalShipForward * 150f;
                        int k = FlightCity.Nearest(at, 400f);
                        if (k < 0) { reply("ERR flight no building"); return; }
                        // 戦いの間は本物の弾と同じくホストへ送る (崩れはホストが配る)
                        bool changed = false;
                        var from = args.Length > 7 ? new UnityEngine.Vector3(G(5, 0), G(6, 0), G(7, 0)) : Arena.LocalShipPos;
                        if (Battle.Active) { FlightCity.HitCode(k, at, from, out byte hh, out byte hd); CitySync.Note(k, G(1, 50), hh, hd); }
                        else changed = FlightCity.Damage(k, G(1, 50), at, from);
                        reply($"OK flight bdmg bld={k} changed={changed} collapsed={FlightCity.Collapsed} box={FlightCity.BoxText(k)}");
                        return;
                    }
                case "debris":
                    {
                        // debris: 確かめ用。塊の物理の最後の刻みの ms・動く塊・使った塊・建ったままの塊
                        var d = new float[4];
                        if (!FlightCity.DebrisStat(d)) { reply("ERR flight no world"); return; }
                        reply($"OK flight debris ms={d[0]:0.00} active={d[1]:0} chunks={d[2]:0} standing={d[3]:0}");
                        return;
                    }
                case "cclock":
                    // cclock <速さ>: 確かめ用。崩れの時計の速さ (0.1 = 10 倍ゆっくり)
                    FlightCity.SetClockScale(args.Length > 1 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float ck) ? ck : 1f);
                    reply("OK flight cclock");
                    return;
                case "quality":
                    {
                        // quality [stat] | <倍率 0.1〜1 | auto> | level <0 自動 | 1〜5> | set <画素の段 1〜5> <粒の段 1〜5> | guess <RAM> <VRAM> <コア> <幅> <高さ> <スマホ 0|1>:
                        // 確かめ用。倍率 = 見た目だけの粒の数を上書き・level = 設定の段・set = 自動の今の段・guess = その性能の端末の始めの段
                        int I(int k) => args.Length > k && int.TryParse(args[k], out int iv) ? iv : 0;
                        string qop = args.Length > 1 ? args[1] : "stat";
                        if (qop == "bench") { FlightBench.Redo(); reply("OK flight quality " + FlightBench.Stat()); return; }
                        if (qop == "level") FlightQuality.DebugLevel(I(2));
                        else if (qop == "set") FlightQuality.DebugAuto(I(2), I(3));
                        else if (qop == "guess")
                        {
                            FlightQuality.Guess(I(2), I(3), I(4), I(5) * (long)I(6), I(7) != 0, out int gg, out int gc);
                            reply($"OK flight quality guess {gg + 1}/{gc + 1}");
                            return;
                        }
                        if (qop is "stat" or "level" or "set") { reply("OK flight quality " + FlightQuality.Stat() + " | " + FlightPost.Info); return; }
                        FlightQuality.Override = args.Length > 1 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float qv) ? qv : -1f;
                        Arena.ApplyQuality();
                        reply($"OK flight quality fx={FlightQuality.FxScale:0.00}");
                        return;
                    }
                case "post":
                    {
                        // post [on|off] [scale <倍率|auto>] [<名前> <値> ...]: 確かめ用。画面の仕上げを切り替え・値を上書きする
                        // (名前 = thr knee bloom exp shaft sharp・階調の圧縮の tone tonea toned tonemax tonemid toneexp tonewhite・写真の材質の mat matamb matspec matdust matnrm matwhite matfill matscale matsky・焔の向きの光 matkey matkeyk matkeyx matkeyy matkeyz・熾火の光 matember・粗い層の凹凸 matmacro・映像の動きのぼけの blur shutter blurmax blurdepth・化物の光の scatter core spec light radius・筋の slen srad)。on/off と scale は作り直す
                        bool rebuild = false;
                        for (int k = 1; k < args.Length; k++)
                        {
                            string n = args[k];
                            if (n == "on" || n == "off") { FlightPost.Enabled = n == "on"; rebuild = true; continue; }
                            if (k + 1 >= args.Length) break;
                            bool ok = float.TryParse(args[k + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float f);
                            k++;
                            if (!ok && n != "scale") continue;
                            switch (n)
                            {
                                case "scale": FlightPost.Override = ok ? f : -1f; rebuild = true; break;
                                case "msaa": FlightPost.MsaaOverride = (int)f; rebuild = true; break;
                                case "aa": FlightPost.EdgeSoft = f > 0.5f; break;
                                case "thr": FlightPost.Threshold = f; break;
                                case "knee": FlightPost.Knee = f; break;
                                case "bloom": FlightPost.Bloom = f; break;
                                case "exp": FlightPost.Exposure = f; break;
                                case "shaft": FlightPost.ShaftK = f; break;
                                case "sharp": FlightPost.Sharpen = f; break;
                                case "scatter": Arena.BossFx.x = f; break;
                                case "core": Arena.BossFx.y = f; break;
                                case "spec": Arena.BossFx.z = f; break;
                                case "light": Arena.BossFx.w = f; break;
                                case "radius": Arena.BossColor.w = f; break;
                                case "slen": FlightPost.ShaftLen = f; break;
                                case "srad": FlightPost.ShaftRadius = f; break;
                                case "blur": FlightPost.BlurInCine = f > 0.5f; break;
                                case "shutter": FlightPost.Shutter = f; break;
                                case "blurmax": FlightPost.BlurMax = f; break;
                                case "blurdepth": FlightPost.BlurDepth = f; break;
                                case "tone": FlightPost.Tone = f > 0.5f; break;
                                case "tonea": FlightPost.ToneContrast = f; break;
                                case "toned": FlightPost.ToneShoulder = f; break;
                                case "tonemax": FlightPost.ToneMax = f; break;
                                case "tonemid": FlightPost.ToneMid = f; break;
                                case "toneexp": FlightPost.ToneExposure = f; break;
                                case "tonewhite": FlightPost.ToneWhite = f; break;
                                case "mat": FlightPost.MatK.w = f; break;
                                case "matamb": FlightPost.MatK.x = f; break;
                                case "matspec": FlightPost.MatK.y = f; break;
                                case "matdust": FlightPost.MatK.z = f; break;
                                case "matnrm": FlightPost.MatK2.x = f; break;
                                case "matwhite": FlightPost.MatK2.y = f; break;
                                case "matfill": FlightPost.MatK2.z = f; break;
                                case "matscale": FlightPost.MatK2.w = f; break;
                                case "matsky": FlightPost.MatK3.x = f; break;
                                case "matkey": FlightPost.MatK3.y = f; break;
                                case "matember": FlightPost.MatK3.z = f; break;
                                case "matmacro": FlightPost.MatK3.w = f; break;
                                case "matkeyk": FlightPost.MatKey.w = f; break;
                                case "matkeyx": FlightPost.MatKey.x = f; break;
                                case "matkeyy": FlightPost.MatKey.y = f; break;
                                case "matkeyz": FlightPost.MatKey.z = f; break;
                            }
                        }
                        if (rebuild) Arena.RebuildPost();
                        FlightPost.ApplyMat();
                        FlightPost.ApplyTone();
                        FlightPost.ApplyLook();
                        Arena.BossLook();
                        reply($"OK flight post on={FlightPost.On} {FlightPost.Info} thr={FlightPost.Threshold} knee={FlightPost.Knee} bloom={FlightPost.Bloom} exp={FlightPost.Exposure} shaft={FlightPost.ShaftK} sharp={FlightPost.Sharpen} boss={Arena.BossFx} r={Arena.BossColor.w} {FlightPost.LookText()}");
                        return;
                    }
                case "marks":
                    {
                        // marks <ひびの数> <潰れの数> [x y z nx ny nz]: 確かめ用。重さを測るため、壁の点のまわりにひびを並べ、
                        // 自分の船の前の方に向きの違う潰れを置く
                        float G(int k, float d) => args.Length > k && float.TryParse(args[k], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : d;
                        int nc = (int)G(1, 12), nd = (int)G(2, 6);
                        string r = Arena.DebugMarks(nc, nd, new UnityEngine.Vector3(G(3, 547), G(4, -189), G(5, 59)), new UnityEngine.Vector3(G(6, -1), G(7, 0), G(8, 0)));
                        reply(r == null ? "OK flight marks" : "ERR flight " + r);
                        return;
                    }
                case "boom":
                    // 確かめ用: 自分の船の前に爆発を出す
                    reply(Arena.DebugExplode() ? "OK flight boom" : "ERR flight not active");
                    return;
                case "params":
                    reply("OK " + FlightParams.Dump());
                    return;
                case "set":
                    if (args.Length < 3 || !FlightParams.Set(args[1], args[2])) { reply("ERR flight set <name> <value>"); return; }
                    Arena.PushParams();
                    reply($"OK flight {args[1]}={args[2]}");
                    return;
                case "input":
                    {
                        if (args.Length < 8) { reply("ERR flight input <pitch> <yaw> <roll> <fire> <boost> <brake> <sec> [dodge]"); return; }
                        float F(int k) => float.Parse(args[k], CultureInfo.InvariantCulture);
                        FlightInput.Forced = new FlightNative.Input { Pitch = F(1), Yaw = F(2), Roll = F(3), Fire = (int)F(4), Boost = (int)F(5), Brake = (int)F(6), Dodge = args.Length > 8 ? (int)F(8) : 0 };
                        FlightInput.ForcedT = F(7);
                        reply("OK flight input");
                        return;
                    }
                case "touch":
                    {
                        // flight touch on|off|stat|syn <x> <y> <ボタンの印 (1=主 2=二 4=三 8=四 16=立つ)> <秒>
                        string ts = args.Length > 1 ? args[1] : "stat";
                        if (ts == "on" || ts == "off") FlightTouch.ForceShow = ts == "on";
                        else if (ts == "syn")
                        {
                            if (args.Length < 6) { reply("ERR flight touch syn <x> <y> <buttons> <sec>"); return; }
                            float G(int k) => float.Parse(args[k], CultureInfo.InvariantCulture);
                            FlightTouch.SynStick = new UnityEngine.Vector2(G(2), G(3));
                            FlightTouch.SynButtons = (int)G(4);
                            FlightTouch.SynT = G(5);
                            FlightTouch.SynStart = true;
                        }
                        reply("OK flight " + FlightTouch.Stat() + $" force={(FlightTouch.ForceShow ? 1 : 0)} " + FlightGear.Stat());
                        return;
                    }
                case "dodge":
                    FlightInput.Forced.Dodge = args.Length > 1 && args[1] == "-1" ? -1 : 1;
                    if (FlightInput.ForcedT <= 0) FlightInput.ForcedT = 0.05f;
                    reply("OK flight dodge");
                    return;
                case "uturn":
                    FlightInput.Forced.UTurn = 1;
                    if (FlightInput.ForcedT <= 0) FlightInput.ForcedT = 0.05f;
                    reply("OK flight uturn");
                    return;
                case "shoot":
                    {
                        float side = args.Length > 1 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float sd) ? sd : 6f;
                        reply(Arena.DebugShoot(side) ? $"OK flight shoot {side}" : "ERR flight not active");
                        return;
                    }
                case "tail":
                    {
                        float d = args.Length > 1 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dd) ? dd : 90f;
                        reply(Arena.DebugTail(d) ? $"OK flight tail {d}" : "ERR flight no target");
                        return;
                    }
                case "ship":
                    {
                        // ship [weapon|hatch|shields|rpcweapon|rpchatch|rpcshields]: 本編の船の外の見た目 (砲台・ゴミの口・シールドの光) の位置を出し、指定があれば本編の動きを起こす
                        var ss = ShipStatus.Instance;
                        if (!ss) { reply("ERR flight no ship"); return; }
                        string what = args.Length > 1 ? args[1] : "";
                        if (what == "weapon") ss.FireWeapon();
                        else if (what == "hatch") ss.OpenHatch();
                        else if (what == "shields") ss.StartShields();
                        // rpc*: タスクを終えた時と同じ本編の電文で全員に見た目を出させる (他の窓の 3D で確かめる)
                        else if (what == "rpcweapon") PlayerControl.LocalPlayer.RpcPlayAnimation((byte)TaskTypes.ClearAsteroids);
                        else if (what == "rpchatch") PlayerControl.LocalPlayer.RpcPlayAnimation((byte)TaskTypes.EmptyGarbage);
                        else if (what == "rpcshields") PlayerControl.LocalPlayer.RpcPlayAnimation((byte)TaskTypes.PrimeShields);
                        var sb = new System.Text.StringBuilder("OK flight ship");
                        void Put(string name, UnityEngine.Component c)
                        {
                            if (!c) { sb.Append(' ').Append(name).Append("=none"); return; }
                            var p = c.transform.position;
                            sb.Append(' ').Append(name).Append('=').Append(p.x.ToString("F2", CultureInfo.InvariantCulture)).Append(',').Append(p.y.ToString("F2", CultureInfo.InvariantCulture));
                            var sr = c.GetComponent<UnityEngine.SpriteRenderer>();
                            if (sr && sr.sprite) { var b = sr.bounds; sb.Append("[").Append(b.min.x.ToString("F2", CultureInfo.InvariantCulture)).Append(',').Append(b.min.y.ToString("F2", CultureInfo.InvariantCulture)).Append("..").Append(b.max.x.ToString("F2", CultureInfo.InvariantCulture)).Append(',').Append(b.max.y.ToString("F2", CultureInfo.InvariantCulture)).Append(' ').Append(sr.sprite.name).Append(']'); }
                        }
                        Put("weapons", ss.WeaponsImage);
                        Put("hatch", ss.Hatch);
                        Put("hatchfx", ss.HatchParticles);
                        Put("border", ss.ShieldBorder);
                        var si = ss.ShieldsImages;
                        int sn = si == null ? 0 : si.Length;
                        sb.Append(" shields=").Append(sn);
                        for (int i = 0; i < sn; i++) Put("s" + i, si[i]);
                        reply(sb.ToString());
                        return;
                    }
            }
            reply("ERR flight unknown " + sub);
        });
    }
}
