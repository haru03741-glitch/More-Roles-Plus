using UnityEngine;
using AmongUs.GameOptions;
using System.Linq;
using MoreRolesPlus.Options;
using MoreRolesPlus.Roles;

namespace MoreRolesPlus.Bridge;

// 役職・設定の確認用コマンド
internal static class RoleCommands
{
    public static void Register()
    {
        TestBridge.Register("vroles", "本編の役職の名前・説明・能力ボタンの文と絵 (今の言語で)", (_, reply) =>
        {
            var rm = RoleManager.Instance;
            if (!rm || rm.AllRoles == null || !TranslationController.InstanceExists) { reply("ERR vroles not ready"); return; }
            var tc = TranslationController.Instance;
            var sb = new System.Text.StringBuilder("OK vroles");
            foreach (var r in rm.AllRoles)
            {
                if (!r) continue;
                var ab = r.Ability;
                sb.Append($"\n[{r.Role}] team={r.TeamType} vent={r.CanVent} kill={r.CanUseKillButton} name={r.NiceName} | med={tc.GetString(r.BlurbNameMed)} | long={tc.GetString(r.BlurbNameLong)}");
                if (ab != null) sb.Append($" | ability={tc.GetString(ab.Text)} img={(ab.Image ? ab.Image.name : "-")} img2={(ab.SecondImage ? ab.SecondImage.name : "-")}");
            }
            reply(sb.ToString());
        });

        TestBridge.Register("vstr", "<鍵の一部> 本編の文のうち鍵にその語を含む物を、今の言語と控えの言語 (英語) で", (args, reply) =>
        {
            if (!TranslationController.InstanceExists) { reply("ERR vstr not ready"); return; }
            var tc = TranslationController.Instance;
            string q = args.Trim();
            var sb = new System.Text.StringBuilder("OK vstr");
            foreach (var lang in new[] { tc.currentLanguage, tc.fallbackLanguage })
            {
                if (lang == null || lang.AllStrings == null) continue;
                sb.Append($"\n== {lang.languageID}");
                foreach (var kv in lang.AllStrings)
                    if (kv.Key.Contains(q, System.StringComparison.OrdinalIgnoreCase))
                        sb.Append('\n').Append(kv.Key).Append(" = ").Append(kv.Value.Replace("\n", "\\n"));
            }
            reply(sb.ToString());
        });

        TestBridge.Register("tmpsprite", "TMP の絵の既定の素材とシェーダがあるか", (_, reply) =>
        {
            var def = TMPro.TMP_Settings.defaultSpriteAsset;
            var sh = UnityEngine.Shader.Find("TextMeshPro/Sprite");
            string defInfo = def ? $"{def.name} mat={(def.material ? def.material.name + "/" + def.material.shader.name : "-")} tex={(def.spriteSheet ? def.spriteSheet.name : "-")}" : "-";
            reply($"OK tmpsprite default={defInfo} find={(sh ? sh.name : "-")}");
        });

        TestBridge.Register("picker", "[open | type <語> | press <役職Id> | tab <crew|imp|neu> | close] 会議の役職を選ぶ画面 (ゲッサーの画面) を開いて操作し、並んでいる役職を返す (open は選んでも誰も撃たない)", (args, reply) =>
        {
            var a = args.Trim().Split(' ', 2, System.StringSplitOptions.RemoveEmptyEntries);
            string cmd = a.Length > 0 ? a[0] : "", rest = a.Length > 1 ? a[1] : "";
            switch (cmd)
            {
                case "open":
                    if (!RolePicker.Open(r => Plugin.Logger.LogInfo($"picker picked {r.Id}"))) { reply("ERR picker open (会議中だけ・既に開いている)"); return; }
                    break;
                case "type":
                    if (!RolePicker.TestType(rest)) { reply("ERR picker type (検索欄が無い)"); return; }
                    break;
                case "press":
                    if (!RolePicker.TestPress(rest)) { reply($"ERR picker press {rest} (並んでいない)"); return; }
                    break;
                case "tab":
                    RolePicker.TestTab(rest.StartsWith("imp") ? Team.Impostor : rest.StartsWith("neu") ? Team.Neutral : Team.Crew);
                    break;
                case "close":
                    RolePicker.Close();
                    break;
            }
            reply($"OK picker {RolePicker.Dump()}");
        });

        TestBridge.Register("th", "[fire <角度°> <秒> | stick on|off] 自分のトリガーハッピーの状態 / その向きへ秒の間撃った扱い (射撃スティックを倒したのと同じ道) / スマホの射撃スティックを PC でも出す (左ボタンで触る)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (a.Length >= 3 && a[0] == "fire" && float.TryParse(a[1], System.Globalization.NumberStyles.Float, inv, out float deg) && float.TryParse(a[2], System.Globalization.NumberStyles.Float, inv, out float sec))
                UI.FireStick.Synth(deg, sec);
            else if (a.Length >= 2 && a[0] == "stick") UI.FireStick.ForceShow = a[1] == "on";
            var lp = PlayerControl.LocalPlayer;
            reply(Roles.RoleState.Of(lp) is Roles.Impostor.TriggerHappy th ? $"OK th {th.Describe()} stick={UI.FireStick.ForceShow} held={UI.FireStick.Held} holes={Roles.GatlingFx.HoleCount}" : "ERR th: not a trigger happy");
        });

        TestBridge.Register("bodies", "場に置かれた物 (ドローン等) の一覧: 種類・位置・残りの耐久・この端末が決めるか・当てた数・反応の無かった数", (_, reply) => reply($"OK {Roles.Bodies.Describe()}"));

        TestBridge.Register("strike", "<slash|blunt|bullet|blast|heat|water> <x> <y> [半径=0.5] [強さ=1] [切断力=1] その場の物に一撃を当てる (斬は横向きの刃を半径の長さで振った扱い)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var st = System.Globalization.NumberStyles.Float;
            if (a.Length < 3 || !System.Enum.TryParse(a[0], true, out Roles.StrikeElement e) || !float.TryParse(a[1], st, inv, out float x) || !float.TryParse(a[2], st, inv, out float y))
            { reply("ERR strike <slash|blunt|bullet|blast|heat|water> <x> <y> [半径] [強さ] [切断力]"); return; }
            float r = a.Length > 3 && float.TryParse(a[3], st, inv, out float rr) ? rr : 0.5f;
            float pw = a.Length > 4 && float.TryParse(a[4], st, inv, out float pp) ? pp : 1f;
            int edge = a.Length > 5 && int.TryParse(a[5], out int ed) ? ed : 1;
            Roles.Bodies.Test(e, x, y, r, pw, edge);
            reply($"OK strike {e} {Roles.Bodies.Describe()}");
        });

        TestBridge.Register("tharm", "<番号> [on|off] その人のトリガーハッピーに機関銃を構えさせる (この端末の見た目と状態だけ・練習の相手に居合を当てて機関銃が切れるかを見る)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length < 1 || !byte.TryParse(a[0], out byte id) || Roles.PortKit.ById(id) is not { } p) { reply("ERR tharm <番号> [on|off]"); return; }
            bool on = a.Length < 2 || a[1] != "off";
            reply(Roles.Impostor.TriggerHappy.ArmForTest(p, on) ? $"OK tharm {id} {on}" : "ERR tharm: not a trigger happy");
        });

        TestBridge.Register("sfx", "<名前> 埋め込みの効果音を読んで鳴らす (詰めた音が戻せるかの確かめ)・長さ・本数・速さ", (args, reply) =>
        {
            var c = Roles.PortSound.Get(args.Trim());
            if (!c) { reply("ERR sfx: not found"); return; }
            Roles.PortSound.Play(args.Trim(), null);
            reply($"OK sfx {c.name} len={c.length:0.000}s ch={c.channels} hz={c.frequency} samples={c.samples}");
        });
        TestBridge.Register("hearing","場所のある効果音 (Hearing) の鳴らした数・鳴らさなかった数・最後の音", (_, reply) => reply($"OK hearing {Fx.Hearing.Describe()}"));
        TestBridge.Register("gunsnd","機関銃と大砲の効果音の鳴らした数と最後の音", (_, reply) => reply($"OK gunsnd {Roles.GunSound.Describe()}"));

        TestBridge.Register("rlaim", "<角度° | off | fire> ロケットランチャーの狙いの向きを固定する (0 = 右・90 = 上) / 詰めていれば撃つ (左クリックと同じ道)", (args, reply) =>
        {
            string a = args.Trim();
            if (a == "off" || a.Length == 0) { Roles.Impostor.RocketLauncher.TestAim = null; reply("OK rlaim off"); return; }
            if (a == "fire") { reply(Roles.Impostor.RocketLauncher.ShootForTest() ? "OK rlaim fire" : "ERR rlaim fire: nothing loaded"); return; }
            if (!float.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float deg)) { reply("ERR rlaim <deg>"); return; }
            float r = deg * System.MathF.PI / 180f;
            Roles.Impostor.RocketLauncher.TestAim = new UnityEngine.Vector2(System.MathF.Cos(r), System.MathF.Sin(r));
            reply($"OK rlaim {deg}");
        });

        TestBridge.Register("sense", "[dizzy | pull | carry <秒>] 受けた本人の画面の感覚: 状態 / めまい (役職の入れ替え) / 紫に閉じる (ボイジャーに倒された) / 担がれている間の狭まりと揺れ (秒の間・歩いている扱い)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length >= 1 && a[0] == "dizzy") Roles.SenseFx.Dizzy();
            else if (a.Length >= 1 && a[0] == "pull") Roles.SenseFx.Pulled();
            else if (a.Length >= 2 && a[0] == "carry" && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sec))
            {
                float until = UnityEngine.Time.time + sec;
                Roles.UchuKit.Every(() => { if (UnityEngine.Time.time >= until) return false; Roles.SenseFx.Carried(true); return true; });
            }
            reply("OK sense " + Roles.SenseFx.Describe());
        });

        TestBridge.Register("spirit", "[mist | breath | off] ポラリスの幻視のもや (いちばん近い死体から自分へ) / シャーマンの白い息 (自分) を全員に出す / やめる / 引数なし = 状態", (args, reply) =>
        {
            var lp = PlayerControl.LocalPlayer;
            string a = args.Trim();
            if (a == "mist")
            {
                var body = PortKit.NearestBody(lp.GetTruePosition(), 3f);
                if (!body) { reply("ERR spirit mist: no body within 3"); return; }
                Roles.SpiritFx.LocalMist(lp, body);
            }
            else if (a == "breath") Roles.SpiritFx.LocalBreath(lp);
            else if (a == "off") Roles.SpiritFx.LocalStop(lp);
            else if (a == "room")
            {
                // 自分がシャーマンの時: 降霊術を使える部屋の真ん中 (tp で入ってから ability で本当に使う)
                if (RoleState.Local is not Roles.Crew.Shaman sh || !sh.Room || !sh.Room.roomArea) { reply("ERR spirit room: not Shaman or no room"); return; }
                var c = sh.Room.roomArea.bounds.center;
                reply($"OK spirit room {sh.Room.RoomId} {c.x:0.00} {c.y:0.00}");
                return;
            }
            reply("OK spirit " + Roles.SpiritFx.Describe());
        });

        TestBridge.Register("visor", "[open | close] アドオンのバイザーの充電とアドミンで開いているか / 普通のマップを本編の地図のボタンと同じ道で開く / 閉じる", (args, reply) =>
        {
            var a = args.Trim();
            if (a == "open") Roles.UchuKit.OpenMap();
            else if (a == "close" && MapBehaviour.Instance) MapBehaviour.Instance.Close();
            var v = Roles.Addons.Visor.Local;
            var map = MapBehaviour.Instance;
            bool open = map && map.IsOpen;
            bool admin = open && map.countOverlay && map.countOverlay.gameObject.activeSelf;
            reply(v == null
                ? $"OK visor none mapOpen={open} admin={admin}"
                : $"OK visor charge={v.Charge:0.0} adminOpen={v.AdminOpen} mapOpen={open} admin={admin}");
        });

        TestBridge.Register("skfit","シリアルキラーの時間切れを今起こす (自分がシリアルキラーの時・発作で倒れて死ぬ)", (args, reply) =>
        {
            if (RoleState.Local is not Roles.Impostor.SerialKiller sk) { reply("ERR skfit: not SerialKiller"); return; }
            sk.FitForTest();
            reply("OK skfit");
        });

        TestBridge.Register("chicken", "omen =チキンの当たりを今引いた時と同じ (震えて倒れる・自分にアドオンのチキンが付いている時) / sweat = 無事に通った時の冷や汗 (自分) / vanim <clip> = 本編のかくれんぼの鬼の動き (HnSSeekerSpawnInGameAnim 等・IntroPrefab の名前) を自分に流す", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var lp = PlayerControl.LocalPlayer;
            if (!lp) { reply("ERR chicken no player"); return; }
            if (a.Length == 1 && a[0] == "omen")
            {
                var c = System.Linq.Enumerable.FirstOrDefault(System.Linq.Enumerable.OfType<Roles.Addons.ChickenMod>(RoleState.AddonsOf(lp.PlayerId)));
                if (c == null) { reply("ERR chicken omen: not ChickenMod"); return; }
                c.OmenForTest();
                reply("OK chicken omen");
                return;
            }
            if (a.Length == 1 && a[0] == "sweat") { Roles.ChickenFx.Sweat(lp); reply("OK chicken sweat"); return; }
            if (a.Length == 2 && a[0] == "vanim")
            {
                var hud = Vanilla.Hud;
                var intro = hud ? hud.IntroPrefab : null;
                if (!intro) { reply("ERR chicken vanim no IntroPrefab"); return; }
                var prop = typeof(IntroCutscene).GetProperty(a[1]);
                var clip = prop?.GetValue(intro) as AnimationClip;
                if (!clip) { reply("ERR chicken vanim no clip " + a[1]); return; }
                lp.AnimateCustom(clip);
                reply($"OK chicken vanim {a[1]} len={clip.length:0.00}");
                return;
            }
            reply("ERR chicken omen|sweat|vanim <clip>");
        });

        TestBridge.Register("nova", "aim <角度° | off> ノヴァの撃つ向きを固定する (0 = 右・90 = 上。マウスや向きの設定より先に効く) / stance = 右クリックと同じ (構える・しまう) / fire = 左クリックと同じ (構えていれば溜めずに撃つ) / charge <秒> = 左クリックをその秒だけ押して離す / mash <番号> <回数> = 光線と押し合っているサムライの連打をホストで足す / ear <dx> <dy> | off = 音を聞く位置を自分からずらす / snd = 音の状態", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 1 && a[0] == "stance") { reply("OK nova stance " + Roles.Impostor.Nova.StanceForTest()); return; }
            if (a.Length >= 2 && a[0] == "ear")
            {
                if (a[1] == "off") { Roles.NovaFx.EarShift = false; reply("OK nova ear off"); return; }
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                if (a.Length < 3 || !float.TryParse(a[1], System.Globalization.NumberStyles.Float, ci, out float ex) || !float.TryParse(a[2], System.Globalization.NumberStyles.Float, ci, out float ey)) { reply("ERR nova ear <dx> <dy> | off"); return; }
                Roles.NovaFx.EarShiftX = ex; Roles.NovaFx.EarShiftY = ey; Roles.NovaFx.EarShift = true;
                reply($"OK nova ear {ex} {ey}"); return;
            }
            if (a.Length == 1 && a[0] == "snd") { reply("OK nova snd " + Roles.NovaFx.SoundState()); return; }
            if (a.Length == 1 && a[0] == "fire") { reply("OK nova fire " + Roles.Impostor.Nova.FireForTest()); return; }
            if (a.Length == 3 && a[0] == "mash" && byte.TryParse(a[1], out byte msam) && int.TryParse(a[2], out int mn)) { reply($"OK nova mash {Roles.Impostor.Nova.HostBeamMash(msam, mn)}"); return; }
            if (a.Length == 2 && a[0] == "charge" && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sec)) { reply("OK nova charge " + Roles.Impostor.Nova.ChargeForTest(sec)); return; }
            if (a.Length < 2 || a[0] != "aim") { reply("ERR nova aim <deg|off>"); return; }
            if (a[1] == "off") { Roles.Impostor.Nova.TestAngle = null; reply("OK nova aim off"); return; }
            if (!float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float deg)) { reply("ERR nova aim <deg>"); return; }
            Roles.Impostor.Nova.TestAngle = deg;
            reply($"OK nova aim {deg}");
        });

        TestBridge.Register("kunoichi", "aim <角度° | off | at <番号>> クノイチの投げる向きを固定する (0 = 右・at = その人の方へ)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length < 2 || a[0] != "aim") { reply("ERR kunoichi aim <deg|off|at n>"); return; }
            if (a[1] == "off") { Roles.Impostor.Kunoichi.TestAngle = null; reply("OK kunoichi aim off"); return; }
            if (a[1] == "at" && a.Length >= 3 && byte.TryParse(a[2], out byte id))
            {
                var t = Roles.PortKit.ById(id);
                var me = PlayerControl.LocalPlayer;
                if (!t || !me) { reply("ERR kunoichi aim at: no player"); return; }
                Vector2 d = t.GetTruePosition() - me.GetTruePosition();
                Roles.Impostor.Kunoichi.TestAngle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            }
            else if (float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float deg)) Roles.Impostor.Kunoichi.TestAngle = deg;
            else { reply("ERR kunoichi aim <deg|off|at n>"); return; }
            reply($"OK kunoichi aim {Roles.Impostor.Kunoichi.TestAngle:0.0}");
        });

        TestBridge.Register("fxat", "<画面x> <画面y> 画面のその点 (左上が原点の画素) に重なっている有効な SpriteRenderer を並べる (名前・親・絵・色・材質)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var cam = Camera.main;
            if (a.Length < 2 || !cam || !float.TryParse(a[0], out float sx) || !float.TryParse(a[1], out float sy)) { reply("ERR fxat <x> <y>"); return; }
            var w = cam.ScreenToWorldPoint(new Vector3(sx, Screen.height - sy, 0f));
            var sb = new System.Text.StringBuilder($"OK fxat world=({w.x:0.00},{w.y:0.00}) screen={Screen.width}x{Screen.height}");
            foreach (var r in Object.FindObjectsOfType<SpriteRenderer>())
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                var b = r.bounds;
                if (w.x < b.min.x || w.x > b.max.x || w.y < b.min.y || w.y > b.max.y) continue;
                var par = r.transform.parent;
                var c = r.color;
                sb.Append($"\n{r.name} <-{(par ? par.name : "-")} <- {(par && par.parent ? par.parent.name : "-")} sprite={(r.sprite ? r.sprite.name : "-")} mat={(r.sharedMaterial ? r.sharedMaterial.name : "-")} col=({c.r:0.00},{c.g:0.00},{c.b:0.00},{c.a:0.00}) z={r.transform.position.z:0.0000} size=({b.size.x:0.0},{b.size.y:0.0})");
            }
            reply(sb.ToString());
        });

        TestBridge.Register("drone", "[fly <x> <y> | stop | shut <部屋> | idle <番号> <x> <y> | wreck <break|cut|burn|douse> <x> <y> [fly|idle] [向き 0〜15] [角度] | wrecks] 自分のユビキタスのドローンの状態 / 操作の入力を (x, y) (-1〜1) に置き換える / 置き換えをやめる / その部屋のドアを本編の道で閉める (ホストだけ・SystemTypes の名前) / その人の止まったドローンをこの端末だけに置く", (args, reply) =>
        {
            var ia = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (ia.Length >= 4 && ia[0] == "idle" && byte.TryParse(ia[1], out byte iid)
                && float.TryParse(ia[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ix)
                && float.TryParse(ia[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float iy))
            {
                reply(Roles.Crew.Ubiquitous.DevIdle(Roles.PortKit.ById(iid), new UnityEngine.Vector2(ix, iy)) ? $"OK drone idle {iid}" : "ERR drone idle: not a ubiquitous");
                return;
            }
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            // wreck <break|cut|burn|douse> <x> <y> [fly|idle] [向きの番号] [斬った線の法線の角度]: この端末だけに残骸を出す
            if (a.Length >= 4 && a[0] == "wreck" && System.Enum.TryParse(a[1], true, out Roles.WreckFate wf)
                && float.TryParse(a[2], System.Globalization.NumberStyles.Float, inv, out float wx)
                && float.TryParse(a[3], System.Globalization.NumberStyles.Float, inv, out float wy))
            {
                bool fly = a.Length < 5 || a[4] != "idle";
                int wyaw = a.Length >= 6 && int.TryParse(a[5], out int yv) ? yv : 12;
                float wang = a.Length >= 7 && float.TryParse(a[6], System.Globalization.NumberStyles.Float, inv, out float av) ? av : 0f;
                Roles.Crew.Ubiquitous.DevWreck(wf, new Vector2(wx, wy), fly, wyaw, wang);
                reply($"OK drone wreck {Roles.BodyWreck.Describe()}");
                return;
            }
            if (a.Length >= 1 && a[0] == "wrecks") { reply($"OK {Roles.BodyWreck.Describe()}"); return; }
            if (a.Length >= 2 && a[0] == "shut")
            {
                if (!ShipStatus.Instance || !System.Enum.TryParse(a[1], out SystemTypes room)) { reply("ERR drone shut"); return; }
                ShipStatus.Instance.RpcCloseDoorsOfType(room);
                var at = new System.Text.StringBuilder();
                foreach (var d in ShipStatus.Instance.AllDoors)
                {
                    if (!d) continue;
                    Vector2 p = d.transform.position;
                    at.Append($" {d.Room}{(d.IsOpen ? "" : "*")}({p.x.ToString("F2", inv)},{p.y.ToString("F2", inv)})");
                }
                reply($"OK drone shut {room} doors={ShipStatus.Instance.AllDoors.Length}{at}");
                return;
            }
            if (RoleState.Local is not Roles.Crew.Ubiquitous u) { reply("ERR drone not Ubiquitous"); return; }
            if (a.Length >= 3 && a[0] == "fly" && float.TryParse(a[1], System.Globalization.NumberStyles.Float, inv, out float x)
                && float.TryParse(a[2], System.Globalization.NumberStyles.Float, inv, out float y))
                Roles.Crew.Ubiquitous.DevInput = new Vector2(x, y);
            else if (a.Length >= 1 && a[0] == "stop") Roles.Crew.Ubiquitous.DevInput = null;
            reply("OK drone " + u.Describe());
        });

        TestBridge.Register("doppel", "[go <x> <y> | of <番号>] 自分のドッペルゲンガーの分身の位置 / 地図のその点を押した扱いで分身を歩かせる (無ければ出す) / この端末に見えている番号の人の分身", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (a.Length >= 2 && a[0] == "of" && byte.TryParse(a[1], out byte id))
            {
                var p = Roles.Crew.DoppelPuppet.Of(id);
                reply(p == null ? $"OK doppel of {id} none" : $"OK doppel of {id} at={p.True.x.ToString("F2", inv)},{p.True.y.ToString("F2", inv)}");
                return;
            }
            if (RoleState.Local is not Roles.Crew.Doppelganger d) { reply("ERR doppel not Doppelganger"); return; }
            if (a.Length >= 3 && a[0] == "go"
                && float.TryParse(a[1], System.Globalization.NumberStyles.Float, inv, out float x)
                && float.TryParse(a[2], System.Globalization.NumberStyles.Float, inv, out float y))
            {
                d.Command(new UnityEngine.Vector2(x, y));
                reply($"OK doppel go {x.ToString(inv)} {y.ToString(inv)}");
                return;
            }
            var m = Roles.Crew.DoppelPuppet.Of(d.PlayerId);
            reply(m == null ? "OK doppel none" : $"OK doppel at={m.True.x.ToString("F2", inv)},{m.True.y.ToString("F2", inv)}");
        });

        TestBridge.Register("roles", "登録された役職と、今の割り当て", (_, reply) =>
        {
            string reg = string.Join(" ", Registry.Roles.Select(r => $"{r.Id}({r.Team},{r.Chance.Value}%x{r.Count.Value})"));
            string now = string.Join(" ", RoleState.All.Select(r => $"{r.PlayerId}={r.Id}"));
            string addons = string.Join(" ", Registry.Addons.Select(a => $"{a.Id}({a.Chance.Value}%x{a.Count.Value})"));
            string addonNow = string.Join(" ", RoleState.AllAddons.Select(a => $"{a.PlayerId}=+{a.Id}"));
            string extra = "";
            var lp = PlayerControl.LocalPlayer;
            if (lp && ShipStatus.Instance && lp.Data != null)
                extra = $" vision={ShipStatus.Instance.CalculateLightRadius(lp.Data):0.###} killcd={GameOptionsManager.Instance.CurrentGameOptions.GetFloat(AmongUs.GameOptions.FloatOptionNames.KillCooldown):0.#}/{GameManager.Instance.LogicOptions.GetKillCooldown():0.#}";
            reply($"OK roles reg=[{reg}] assigned=[{now}] addons=[{addons}] addonsNow=[{addonNow}] local={RoleState.Local?.Id ?? "-"} fp={Registry.Fingerprint:X8}{extra}");
        });

        TestBridge.Register("rewindfx", "[white | z <奥行き>] 時が戻った時の全員の画面の演出だけを出す (white = 全画面の発動の演出の直後の形) / 画面の板の奥行きを変える (HUD の中・既定 10)", (args, reply) =>
        {
            var p = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2 && p[0] == "z")
                RewindWorldFx.RootZ = float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
            else RewindWorldFx.Play(p.Length >= 1 && p[0] == "white");
            var hud = Vanilla.Hud;
            string z = hud && hud.FullScreen ? hud.FullScreen.transform.localPosition.z.ToString("0.###") : "-";
            string kill = hud && hud.KillButton ? hud.KillButton.transform.localPosition.z.ToString("0.###") : "-";
            string use = hud && hud.UseButton ? hud.UseButton.transform.position.z.ToString("0.###") : "-";
            reply($"OK rewindfx playing={RewindWorldFx.Playing} rootZ={RewindWorldFx.RootZ} fullScreenZ={z} killZ={kill} useWorldZ={use}");
        });
        TestBridge.Register("rewindpose", "時戻しの逆再生で動かす全員の姿の状態 (控えの数・動かしている人・流している絵の種類・向き・アニメの時間)", (args, reply) =>
            reply($"OK rewindpose {RewindPlayback.Probe()}"));
        TestBridge.Register("rewindsnd", "時戻しの逆再生で鳴らす音の状態 (控えた数・並べた数・鳴っている声の pitch と再生位置。位置が呼ぶたびに減っていれば逆に鳴っている)", (args, reply) =>
            reply($"OK rewindsnd recorded={RewindSounds.Recorded} {RewindSounds.Last} voices=[{RewindSounds.Probe()}]"));
        TestBridge.Register("rewind", "[ask [押してからの ms] [戻す秒数 (0 = 設定の上限)] | force <秒> | doors <部屋 (SystemTypes)> | check <0|1> | print | charge <0〜1|off>] 時戻しの記録の状態 / 時戻しのボタンと同じ依頼を出す / ホストが役職を見ずに秒数だけ戻す / 部屋の扉を閉める (ホスト) / 地形の記録に指紋を付けて読み戻しの直後に比べる (自分の手元だけ) / 壁の今の姿の指紋 / 溜めの演出を値を決めて出す", (args, reply) =>
        {
            var p = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2 && p[0] == "charge")
            {
                RewindChargeFx.TestCharge = float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float cv) ? cv : -1f;
                reply($"OK rewind charge {RewindChargeFx.TestCharge:0.00} showing={RewindChargeFx.Showing}");
                return;
            }
            if (p.Length >= 2 && p[0] == "check") Terrain.TerrainRewind.SelfCheck = p[1] == "1";
            if (p.Length >= 1 && p[0] == "print") { reply($"OK rewind print {Terrain.TerrainUndo.Print()}"); return; }
            if (p.Length >= 2 && p[0] == "doors")
            {
                if (!ShipStatus.Instance || !System.Enum.TryParse<SystemTypes>(p[1], out var room)) { reply("ERR rewind doors"); return; }
                ShipStatus.Instance.RpcCloseDoorsOfType(room);
            }
            if (p.Length >= 1 && p[0] == "ask" && !TimeRewind.Ask(p.Length >= 2 && int.TryParse(p[1], out int el) ? el : 0, p.Length >= 3 && int.TryParse(p[2], out int askSec) ? askSec : 0)) { reply($"ERR rewind ask {TimeRewind.Probe()}"); return; }
            if (p.Length >= 2 && p[0] == "force" && float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sec))
            {
                if (!TimeRewind.HostForce(sec)) { reply($"ERR rewind force {TimeRewind.Probe()}"); return; }
            }
            int closed = 0;
            if (ShipStatus.Instance)
                foreach (var d in ShipStatus.Instance.AllDoors)
                    if (d && !d.IsOpen) closed++;
            reply($"OK rewind {TimeRewind.Probe()} {Flight.BattleRewind.Stat()} closedDoors={closed} | terrain {Terrain.TerrainRewind.Probe()} | walls {Terrain.TerrainUndo.Probe()} digest={Terrain.TerrainDigest.Running:x8}");
        });

        TestBridge.Register("portal", "[x y | go <0|1> | use] 自分のポータルメーカーの状態 / (x, y) に置く (ボタンの待ち時間は使わない) / 装置の上へ移る / 本編の使用ボタンを押す", (args, reply) =>
        {
            if (RoleState.Local is not Roles.Crew.PortalMaker pm) { reply("ERR portal not PortalMaker"); return; }
            var p = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2 && p[0] == "go" && int.TryParse(p[1], out int gi))
            {
                if (!pm.GoForTest(gi)) { reply($"ERR portal go {pm.Describe()}"); return; }
            }
            else if (p.Length >= 1 && p[0] == "use")
            {
                var hud = Vanilla.Hud;
                if (!hud || !hud.UseButton) { reply("ERR portal no use button"); return; }
                hud.UseButton.DoClick();
            }
            else if (p.Length >= 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)
                              && float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y))
            {
                if (!pm.PlaceForTest(x, y)) { reply($"ERR portal refused {pm.Describe()}"); return; }
            }
            var h = Vanilla.Hud;
            reply($"OK portal {pm.Describe()} art={PortalArt.LiveCount} use={(h && h.UseButton ? h.UseButton.isActiveAndEnabled : false)} pet={(h && h.PetButton ? h.PetButton.isActiveAndEnabled : false)}");
        });

        TestBridge.Register("samurai", "[unlock [番号] | ultreset [番号] | tongue [番号 | slow <倍>] | door [list | cut <添字> [角度] | mend <添字>] | leaps | leap <dx> <dy> | sheathe | draw | dash <dx> <dy> | pad on|off | swipe <a0> <a1> <秒> [溜めの秒] | thrust <角度> [溜めの秒] | of <番号> | slow <倍> | show <a0> <掃引角> <秒> [居合の溜め 0〜1] [居合の段 1〜4] | hitfx <番号> <威力> [ko] | clash <番号> <番号> [lock] | clashwin <秒> | mash <回数>] 自分のサムライの状態 / ホストで道を決めた扱いにする (必殺技が撃てる) / 必殺技をもう一度撃てるように / 舌の一撃の状態・番号のインポスターがキルボタンを押した扱い / 扉の一覧・ホストで扉を斬る/戻す / 跳べる組と跳んだ記録 / その向きへ跳ぶ (跳べる所が無ければ ERR) / 納刀 / 振らずに抜いた状態にする (この端末だけ) / 踏み込み / スマホのボタンを PC でも出す / a0 度から a1 度へ秒でなぞった扱いにする (納刀中は居合・溜めの秒だけ押したまま待ってから) / 角度の向きへ外へ押し出した扱いにする (突き) / 番号の人のサムライの状態 / 抜刀・振りの動きを倍の時間に伸ばす (1 = 元) / 他人から届いた一振りと同じ再生を自分の刀で (当たりは無し・溜めを付けると居合) / 番号の人に立ち合いの当たりの見た目を出す (自分が斬った扱い) / ホストで二人のサムライを弾き合わせる (lock = すぐ鍔迫り合い) / ホストが斬りを待つ秒を伸ばす (0 = 既定) / 鍔迫り合いの連打を足す", (args, reply) =>
        {
            var p = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (p.Length >= 2 && p[0] == "of" && byte.TryParse(p[1], out byte oid))
            {
                if (RoleState.Of(oid) is not Roles.Neutral.Samurai os) { reply("ERR samurai not Samurai"); return; }
                reply($"OK samurai {os.Probe()}");
                return;
            }
            if (p.Length >= 2 && p[0] == "drawof" && byte.TryParse(p[1], out byte drid))
            {
                // drawof <番号> = その人のサムライに刀を抜かせる (ホスト・練習の相手)
                if (RoleState.Of(drid) is not Roles.Neutral.Samurai dr) { reply("ERR samurai not Samurai"); return; }
                dr.BotDraw();
                reply($"OK samurai drawof {dr.Probe()}");
                return;
            }
            if (p.Length >= 2 && p[0] == "sheatheof" && byte.TryParse(p[1], out byte shid))
            {
                // sheatheof <番号> = その人のサムライにボットと同じ道で納刀させる (ホスト)
                if (RoleState.Of(shid) is not Roles.Neutral.Samurai sh) { reply("ERR samurai not Samurai"); return; }
                sh.BotSheathe();
                reply($"OK samurai sheatheof {sh.Probe()}");
                return;
            }
            if (p.Length >= 5 && p[0] == "stroke" && byte.TryParse(p[1], out byte sid))
            {
                // stroke <番号> <a0> <掃引角> <秒> [溜め 0〜1・2 = 必殺技まで] = その人のサムライにボットと同じ道で一振りさせる (ホスト)
                if (RoleState.Of(sid) is not Roles.Neutral.Samurai ss) { reply("ERR samurai not Samurai"); return; }
                float charge = p.Length >= 6 ? float.Parse(p[5], inv) : 0f;
                ss.BotStroke(float.Parse(p[2], inv), float.Parse(p[3], inv), float.Parse(p[4], inv), charge);
                reply($"OK samurai stroke {ss.Probe()}");
                return;
            }
            if (p.Length >= 1 && (p[0] == "unlock" || p[0] == "ultreset"))
            {
                // unlock [番号] = ホストで道を決めた扱いにする (必殺技が撃てる) / ultreset [番号] = 必殺技をもう一度撃てるように戻す
                var us = p.Length >= 2 && byte.TryParse(p[1], out byte uid) ? RoleState.Of(uid) as Roles.Neutral.Samurai : RoleState.Local as Roles.Neutral.Samurai;
                if (us == null) { reply("ERR samurai not Samurai"); return; }
                if (!(p[0] == "unlock" ? us.UnlockForTest() : us.ResetUltForTest())) { reply("ERR samurai (host only)"); return; }
                reply($"OK samurai {p[0]} {us.Probe()}");
                return;
            }
            if (p.Length >= 1 && p[0] == "rift")
            {
                // rift [cut <x> <y> <角度> [段] | here <角度> [段] | clear | tune <幅> <ずれ幅に掛ける値> [溝の半幅] [両端の細る長さ]] 空間の裂け目の一覧 / ホストで線を作る / 全部消す / せん断の見え方をその場で変える
                var fl = System.Globalization.NumberStyles.Float;
                if (p.Length >= 5 && p[1] == "cut" && float.TryParse(p[2], fl, inv, out float rx) && float.TryParse(p[3], fl, inv, out float ry) && float.TryParse(p[4], fl, inv, out float rd))
                {
                    int rt = p.Length >= 6 && int.TryParse(p[5], out int rti) ? rti : 3;
                    if (!SpaceRifts.ForTest(rx, ry, rd, rt)) { reply("ERR samurai rift (host only)"); return; }
                }
                else if (p.Length >= 3 && p[1] == "here" && float.TryParse(p[2], fl, inv, out float hd) && PlayerControl.LocalPlayer)
                {
                    int rt = p.Length >= 4 && int.TryParse(p[3], out int rti) ? rti : 3;
                    var hp = PlayerControl.LocalPlayer.GetTruePosition();
                    if (!SpaceRifts.ForTest(hp.x, hp.y, hd, rt)) { reply("ERR samurai rift (host only)"); return; }
                }
                else if (p.Length >= 2 && p[1] == "clear" && !SpaceRifts.ClearForTest()) { reply("ERR samurai rift (host only)"); return; }
                else if (p.Length >= 4 && p[1] == "tune" && float.TryParse(p[2], fl, inv, out float tw) && float.TryParse(p[3], fl, inv, out float ts))
                    RiftView.Tune(tw, ts, p.Length >= 5 && float.TryParse(p[4], fl, inv, out float tg) ? tg : 0f, p.Length >= 6 && float.TryParse(p[5], fl, inv, out float tt) ? tt : 1f);
                reply($"OK samurai rift {SpaceRifts.Describe()} art[{RiftArt.Describe()}] view[{RiftView.Describe()}]");
                return;
            }
            if (p.Length >= 1 && p[0] == "tongue")
            {
                // tongue [<番号>] 舌の一撃の状態 / その人 (サムライと立ち合っているインポスター) がキルボタンを押した扱い (ホスト)
                if (p.Length >= 3 && p[1] == "slow" && float.TryParse(p[2], System.Globalization.NumberStyles.Float, inv, out float tsl)) ImpostorMaw.Slow = System.Math.Max(tsl, 0.1f);
                else if (p.Length >= 2 && byte.TryParse(p[1], out byte tid) && !DuelTongue.ForTest(tid)) { reply($"ERR samurai tongue (host only / not dueling a samurai / cooling down) {DuelTongue.Describe()}"); return; }
                reply($"OK samurai tongue {DuelTongue.Describe()}");
                return;
            }
            if (p.Length >= 1 && p[0] == "door")
            {
                // door [list | cut <添字> [角度] | mend <添字>] 扉の一覧 / ホストで扉を斬った扱い / 戻す
                if (p.Length >= 3 && (p[1] == "cut" || p[1] == "mend") && int.TryParse(p[2], out int di))
                {
                    float deg = p.Length >= 4 && float.TryParse(p[3], System.Globalization.NumberStyles.Float, inv, out float dd) ? dd : 90f;
                    if (!CutDoors.ForTest(di, p[1] == "cut", deg)) { reply("ERR samurai door (host only / bad index)"); return; }
                }
                reply($"OK samurai door {CutDoors.Describe()} {(p.Length >= 2 && p[1] == "list" ? CutDoors.List() : "")}");
                return;
            }
            if (p.Length >= 2 && p[0] == "slow" && float.TryParse(p[1], System.Globalization.NumberStyles.Float, inv, out float slow))
            {
                SamuraiBlade.SlowMo = System.Math.Clamp(slow, 0.1f, 20f);
                reply($"OK samurai slow={SamuraiBlade.SlowMo}");
                return;
            }
            if (p.Length >= 3 && p[0] == "hitfx" && byte.TryParse(p[1], out byte hid) && int.TryParse(p[2], out int hdmg))
            {
                var ht = GameData.Instance ? GameData.Instance.GetPlayerById(hid)?.Object : null;
                if (!ht) { reply("ERR samurai hitfx no player"); return; }
                DuelHitFx.Burst(ht, PlayerControl.LocalPlayer, hdmg, p.Length >= 4 && p[3] == "ko");
                reply($"OK samurai hitfx {hid} {hdmg}");
                return;
            }
            if (p.Length >= 3 && p[0] == "clash" && byte.TryParse(p[1], out byte ca) && byte.TryParse(p[2], out byte cb))
            {
                if (!Roles.Neutral.Samurai.ClashForTest(ca, cb, p.Length >= 4 && p[3] == "lock")) { reply("ERR samurai clash (host only / both must be Samurai)"); return; }
                reply($"OK samurai clash {Roles.Neutral.Samurai.DescribeClash()}");
                return;
            }
            if (p.Length >= 2 && p[0] == "clashwin" && float.TryParse(p[1], System.Globalization.NumberStyles.Float, inv, out float cw))
            {
                Roles.Neutral.Samurai.TestWindow = cw;
                reply($"OK samurai clashwin={cw}");
                return;
            }
            if (RoleState.Local is not Roles.Neutral.Samurai sm) { reply("ERR samurai not Samurai"); return; }
            if (p.Length >= 1 && p[0] == "sheathe")
            {
                if (!sm.SheatheForTest()) { reply($"ERR samurai sheathe {sm.Probe()}"); return; }
            }
            else if (p.Length >= 1 && p[0] == "draw") sm.DrawForTest();
            else if (p.Length >= 1 && p[0] == "leaps")
            {
                reply($"OK samurai leaps {Roles.Neutral.Samurai.DescribeLeap()}");
                return;
            }
            else if (p.Length >= 3 && p[0] == "leap"
                     && float.TryParse(p[1], System.Globalization.NumberStyles.Float, inv, out float lx)
                     && float.TryParse(p[2], System.Globalization.NumberStyles.Float, inv, out float ly))
            {
                bool ok = sm.LeapForTest(lx, ly);
                reply($"{(ok ? "OK" : "ERR")} samurai leap {Roles.Neutral.Samurai.DescribeLeap()}");
                return;
            }
            else if (p.Length >= 3 && p[0] == "dash"
                     && float.TryParse(p[1], System.Globalization.NumberStyles.Float, inv, out float ddx)
                     && float.TryParse(p[2], System.Globalization.NumberStyles.Float, inv, out float ddy))
            {
                if (!sm.DashForTest(ddx, ddy)) { reply($"ERR samurai dash {sm.Probe()}"); return; }
            }
            else if (p.Length >= 2 && p[0] == "pad") UI.SamuraiPad.ForceShow = p[1] == "on";
            else if (p.Length >= 1 && p[0] == "watch")
            {
                if (p.Length >= 2) HitWatch.On = p[1] == "on";
                reply($"OK samurai {HitWatch.Describe()}");
                return;
            }
            else if (p.Length >= 2 && p[0] == "mash" && int.TryParse(p[1], out int mn)) sm.MashForTest(mn);
            else if (p.Length >= 2 && p[0] == "key") { reply($"OK samurai key {sm.KeyForTest(p[1])} swipe[{SwipeInput.Describe()}]"); return; }
            else if (p.Length >= 4 && p[0] == "show"
                     && float.TryParse(p[1], System.Globalization.NumberStyles.Float, inv, out float s0)
                     && float.TryParse(p[2], System.Globalization.NumberStyles.Float, inv, out float sw)
                     && float.TryParse(p[3], System.Globalization.NumberStyles.Float, inv, out float ss))
            {
                float pow = -1f;
                if (p.Length >= 5) float.TryParse(p[4], System.Globalization.NumberStyles.Float, inv, out pow);
                int tier = 0;
                if (p.Length >= 6) int.TryParse(p[5], out tier);
                sm.ShowForTest(s0, sw, ss, pow, tier);
            }
            else if (p.Length >= 2 && p[0] == "thrust"
                     && float.TryParse(p[1], System.Globalization.NumberStyles.Float, inv, out float ta))
            {
                float hold = 0f;
                if (p.Length >= 3) float.TryParse(p[2], System.Globalization.NumberStyles.Float, inv, out hold);
                if (!sm.ThrustForTest(ta, hold)) { reply($"ERR samurai thrust not armed {sm.Probe()} swipe[{SwipeInput.Describe()}]"); return; }
            }
            else if (p.Length >= 4 && p[0] == "swipe"
                     && float.TryParse(p[1], System.Globalization.NumberStyles.Float, inv, out float a0)
                     && float.TryParse(p[2], System.Globalization.NumberStyles.Float, inv, out float a1)
                     && float.TryParse(p[3], System.Globalization.NumberStyles.Float, inv, out float secs))
            {
                float hold = 0f;
                if (p.Length >= 5) float.TryParse(p[4], System.Globalization.NumberStyles.Float, inv, out hold);
                if (!sm.SwipeForTest(a0, a1, secs, hold, p.Length >= 6 && p[5] == "ease")) { reply($"ERR samurai swipe not armed {sm.Probe()} swipe[{SwipeInput.Describe()}]"); return; }
            }
            reply($"OK samurai {sm.Probe()} swipe[{SwipeInput.Describe()} disarm={sm.Disarm}] padTaps={UI.SamuraiPad.Taps}");
        });

        TestBridge.Register("dodge", "[go | pad on|off | safe <秒>] 立ち合いの回避の状態 / 回避する (キーを押したのと同じ) / スマホの回避のボタンを PC でも出す / ホストの無敵の秒を伸ばす (0 = 既定)", (args, reply) =>
        {
            var p = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 1 && p[0] == "go" && !DuelDodge.ForTest()) { reply($"ERR dodge {DuelDodge.Describe()}"); return; }
            if (p.Length >= 2 && p[0] == "pad") DodgePad.ForceShow = p[1] == "on";
            if (p.Length >= 2 && p[0] == "safe") float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out DuelDodge.TestSafe);
            reply($"OK dodge {DuelDodge.Describe()} duel[{Duel.Describe()}]");
        });

        TestBridge.Register("bot", "[samurai|impostor] [1〜9] | off | mash <番号> | rush <番号> | (空 = 状態) チャットの /bot と同じに練習の相手を出す / 止める / サムライのボットを寄って振り回すだけにする / 後ろへ踏み込んで斬るだけにする (もう一度で戻す)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length >= 2 && a[0] == "mash" && byte.TryParse(a[1], out byte mid))
            {
                reply(DuelBot.TestMash(mid) ? $"OK bot mash {mid} | {DuelBot.Describe()}" : $"ERR bot mash {mid}: not a samurai bot");
                return;
            }
            if (a.Length >= 2 && a[0] == "rush" && byte.TryParse(a[1], out byte rid))
            {
                reply(DuelBot.TestRush(rid) ? $"OK bot rush {rid} | {DuelBot.Describe()}" : $"ERR bot rush {rid}: not a samurai bot");
                return;
            }
            string r = string.IsNullOrWhiteSpace(args) ? "" : Commands.HostActions.Bot(args.Trim());
            reply($"OK bot {r} | {DuelBot.Describe()}");
        });

        TestBridge.Register("duelhud", "[show <自分> <相手> | sub <0|1> <番号> | join <番号> <番号> | dmg <当てた人> <当たった人> <量> | spare <番号|255> | hit <0|1 (1 = 自分が当てた)> <残りの体力> | ko | intro | lock on | push <0〜1> | lockend <1 勝ち|2 負け|0 引き分け>] 立ち合いの HUD を当事者でなくても出す / ホストで二人を組にする / ホストで体力を減らす (組にもする) / 当たった扱い / K.O. を出す / 入りの幕をもう一度 / 鍔迫り合いの見た目だけ / 押し合いの割合 / 決着の題字", (args, reply) =>
        {
            var p = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 3 && p[0] == "show" && byte.TryParse(p[1], out byte me) && byte.TryParse(p[2], out byte opp)) UI.DuelHud.TestShow(me, opp);
            else if (p.Length >= 3 && p[0] == "hit" && int.TryParse(p[2], out int hp)) UI.DuelHud.TestHit(p[1] == "1", hp);
            else if (p.Length >= 3 && p[0] == "sub" && int.TryParse(p[1], out int sj) && byte.TryParse(p[2], out byte sid)) UI.DuelHud.TestSub(sj, sid);
            else if (p.Length >= 2 && p[0] == "spare" && byte.TryParse(p[1], out byte sp)) Roles.Neutral.Samurai.TestSpared = sp;
            else if (p.Length >= 3 && p[0] == "join" && byte.TryParse(p[1], out byte ja) && byte.TryParse(p[2], out byte jb)) Duel.HostJoin(ja, jb);
            else if (p.Length >= 4 && p[0] == "dmg" && byte.TryParse(p[1], out byte da) && byte.TryParse(p[2], out byte dt) && int.TryParse(p[3], out int dd)) Duel.HostDamage(da, dt, dd);
            else if (p.Length >= 1 && p[0] == "ko") UI.DuelHud.TestKo();
            else if (p.Length >= 1 && p[0] == "intro") UI.DuelHud.TestIntro();
            else if (p.Length >= 2 && p[0] == "lock") UI.DuelHud.ShowLock(p[1] == "on");
            else if (p.Length >= 2 && p[0] == "push" && float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float k)) UI.DuelHud.TestPush(k);
            else if (p.Length >= 2 && p[0] == "lockend" && int.TryParse(p[1], out int r)) UI.DuelHud.EndLock(r);
            reply($"OK duelhud {UI.DuelHud.Describe()} {UI.DuelHud.DescribeKi()} {UI.DuelHud.DescribeFx()} {UI.DuelHud.DescribeBar()} duel[{Duel.Describe()}] shade[{DuelShade.Describe()}] gloom[{DuelGloom.Describe()}]");
        });

        TestBridge.Register("architect", "[use | of <番号> ... | place x y | simuse <番号> <台|255> | smash <台> <叩いた人> <回数> | x y | here | check x y | fly | visit x y | land | go <番号> | open | close | draw x1 y1 x2 y2 ... | pipe x y] 自分の構築士の状態 / 自分 (構築士でない人) が足元の設計台を使う / 番号の人の構築士を相手にする / この端末だけで台を置く / 番号の人が台を使った (255 = やめた) と届いた扱い / 台が叩かれた (3 回目で壊れる) と届いた扱い /(x, y) に設計台を置く (待ち時間は使わない) / 足元に能力ボタンと同じ決まりで置く / 床の点 (x, y) に置けるか / 設計図を開かずに自分の端末だけでドローンを飛ばす・行き先を足す・降ろす / 設計台の手前へ移る / 設計図を開く・閉じる / 点の列をなぞった扱いにする (ゲージを使い壁を立てる) / (x, y) を軽く押した扱いにする (近くの壁の配管を裂く)", (args, reply) =>
        {
            var p = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            // use = 自分 (構築士でない人) が足元の設計台を使う。of <番号> ... = ほかの人の構築士を相手にする
            if (p.Length >= 1 && p[0] == "use")
            {
                bool used = Roles.Impostor.Architect.UseForTest();
                reply($"{(used ? "OK" : "ERR")} architect use plan={ArchitectPlan.Describe()}");
                return;
            }
            Roles.Impostor.Architect ar;
            if (p.Length >= 2 && p[0] == "of" && byte.TryParse(p[1], out byte oid))
            {
                ar = RoleState.Of(oid) as Roles.Impostor.Architect;
                if (ar == null) { reply($"ERR architect {oid} not Architect"); return; }
                p = p[2..];
            }
            else if (RoleState.Local is Roles.Impostor.Architect mine) ar = mine;
            else { reply("ERR architect not Architect"); return; }
            if (p.Length >= 3 && p[0] == "place")
            {
                if (!ar.PlaceLocalForTest(float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture)))
                { reply($"ERR architect place {ar.Describe()}"); return; }
            }
            else if (p.Length >= 3 && p[0] == "simuse" && byte.TryParse(p[1], out byte uid) && byte.TryParse(p[2], out byte ud))
            {
                if (!ar.SimUseForTest(uid, ud)) { reply($"ERR architect simuse {ar.Describe()}"); return; }
            }
            else if (p.Length >= 4 && p[0] == "smash" && byte.TryParse(p[1], out byte sd) && byte.TryParse(p[2], out byte sh) && byte.TryParse(p[3], out byte sn))
            {
                if (!ar.SmashForTest(sd, sh, sn)) { reply($"ERR architect smash {ar.Describe()}"); return; }
            }
            else if (p.Length >= 2 && p[0] == "go" && int.TryParse(p[1], out int gi))
            {
                if (!ar.GoForTest(gi)) { reply($"ERR architect go {ar.Describe()}"); return; }
            }
            else if (p.Length >= 3 && p[0] == "check")
            {
                string why = Roles.Impostor.Architect.CheckForTest(float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture));
                reply($"OK architect check {why ?? "ok"}");
                return;
            }
            else if (p.Length >= 1 && p[0] == "fly")
            {
                if (!ar.FlyForTest()) { reply($"ERR architect fly {ar.Describe()}"); return; }
            }
            else if (p.Length >= 3 && p[0] == "visit")
            {
                if (!ar.VisitForTest(float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture)))
                { reply($"ERR architect visit {ar.Describe()}"); return; }
            }
            else if (p.Length >= 1 && p[0] == "land") ar.LandForTest();
            else if (p.Length >= 1 && p[0] == "here")
            {
                if (!ar.HereForTest()) { reply($"ERR architect here {ar.Describe()}"); return; }
            }
            else if (p.Length >= 1 && p[0] == "open")
            {
                if (!ar.OpenForTest()) { reply($"ERR architect open {ar.Describe()}"); return; }
            }
            else if (p.Length >= 1 && p[0] == "close") ArchitectPlan.Close();
            else if (p.Length >= 3 && p[0] == "pipe")
            {
                bool ok = ar.Burst(new UnityEngine.Vector2(float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture)));
                reply($"{(ok ? "OK" : "ERR")} architect pipe {ar.Describe()}");
                return;
            }
            else if (p.Length >= 5 && p[0] == "draw")
            {
                var pts = new System.Collections.Generic.List<UnityEngine.Vector2>();
                for (int i = 1; i + 1 < p.Length; i += 2)
                    pts.Add(new UnityEngine.Vector2(float.Parse(p[i], System.Globalization.CultureInfo.InvariantCulture), float.Parse(p[i + 1], System.Globalization.CultureInfo.InvariantCulture)));
                float used = ar.DrawForTest(pts);
                reply($"OK architect drew {used:0.00} {ar.Describe()}");
                return;
            }
            else if (p.Length >= 2 && float.TryParse(p[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)
                              && float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float y))
            {
                if (!ar.PlaceForTest(x, y)) { reply($"ERR architect refused {ar.Describe()}"); return; }
            }
            reply($"OK architect {ar.Describe()} art={ArchitectDeskArt.LiveCount} desk0=[{ArchitectDeskArt.Probe()}]");
        });

        TestBridge.Register("endcheck", "[番号...] 生き残りの数で勝者が決まるかを見るだけ (終わらせない)。番号の人をキル役として数える", (args, reply) =>
        {
            if (!GameData.Instance) { reply("ERR endcheck not in game"); return; }
            GameEnd.TestKillers.Clear();
            foreach (var t in args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
                if (byte.TryParse(t, out byte pid)) GameEnd.TestKillers.Add(pid);
            var r = GameEnd.Decide(out var reason, out string info, true);
            GameEnd.TestKillers.Clear();
            string res = r == null ? "none" : $"team={r.Team?.ToString() ?? "-"} role={r.Role?.Id ?? (r.Winners.Count > 0 && r.Team == null ? "test" : "-")} winners=[{string.Join(",", r.Winners)}] reason={reason}";
            reply($"OK endcheck {info} -> {res}");
        });

        TestBridge.Register("captive", "[free <番号> | take <囚える人> <相手>] 囚われの人の一覧 (囚えた人・場所・明かされたか) / ホストが戻す・囚える", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length >= 2 && a[0] == "free" && byte.TryParse(a[1], out byte fid)) Captive.HostFree(fid);
            else if (a.Length >= 3 && a[0] == "take" && byte.TryParse(a[1], out byte by) && byte.TryParse(a[2], out byte tid))
                Captive.HostTake(PortKit.ById(by), PortKit.ById(tid));
            reply($"OK captive {Captive.Describe()}");
        });

        TestBridge.Register("abyss", "[peel <深淵> <引き剥がす人> [毎秒の連打] | cut <断つ人> <場の人>] 深淵の儀式の状態 / ホストがその人を引き剥がす側へ入れて連打させる (同じ番号なら深淵が引き返す・0 で外す)・場を断つ側へ入れる", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length >= 3 && a[0] == "peel" && byte.TryParse(a[1], out byte aid) && byte.TryParse(a[2], out byte pid))
                Roles.Impostor.Abyss.HostTestPeel(aid, pid, a.Length >= 4 && float.TryParse(a[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rate) ? rate : 7f);
            else if (a.Length >= 3 && a[0] == "cut" && byte.TryParse(a[1], out byte cid) && byte.TryParse(a[2], out byte sid))
                CasketWork.HostBot(cid, sid);
            reply($"OK abyss {Roles.Impostor.Abyss.Describe()}");
        });

        TestBridge.Register("roots", "[cut <番号> <部屋> <太い根 0..3> | field <部屋> [x y] | field wither | open | swing <太い根> [外す] | auto [打つ間の秒] | close | use | show] 囚われの場から這い出した根の状態 / ホストがその人に太い根を 1 本断たせる (部屋は SystemTypes の名前)・そばの根の断つ窓を開く・窓で太い根の切り込みを振り抜く (外す = 切り込みの外を振る)・自動で全部断つ・閉じる・自分のそばの台が使えるか・ホストがまだの場を今すぐ明かす", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length >= 4 && a[0] == "cut" && byte.TryParse(a[1], out byte cid) && System.Enum.TryParse<SystemTypes>(a[2], true, out var room) && int.TryParse(a[3], out int tap))
                Roles.SiteRoots.DebugSever(PortKit.ById(cid), room, tap);
            else if (a.Length >= 1 && a[0] == "open") { if (!Roles.SiteRoots.DebugOpen()) { reply("ERR no roots nearby"); return; } }
            else if (a.Length >= 2 && a[0] == "swing" && int.TryParse(a[1], out int sw)) { if (!UI.RootCutWindow.TestSwing(sw, a.Length >= 3)) { reply("ERR window closed"); return; } }
            else if (a.Length >= 1 && a[0] == "auto") { if (!UI.RootCutWindow.TestAuto(a.Length >= 2 && float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float gap) ? gap : 0.45f)) { reply("ERR window closed"); return; } }
            else if (a.Length >= 1 && a[0] == "close") UI.RootCutWindow.Close();
            else if (a.Length >= 1 && a[0] == "show") Captive.HostShowSites();
            else if (a.Length >= 2 && a[0] == "field" && a[1] == "wither") Roles.SiteRoots.DebugFieldWither();
            else if (a.Length >= 2 && a[0] == "field" && System.Enum.TryParse<SystemTypes>(a[1], true, out var froom))
            {
                // 部屋の芯の所 (x y を省くと自分の足元) に根を生やす。見た目だけ
                var at = PlayerControl.LocalPlayer ? (Vector2)PlayerControl.LocalPlayer.GetTruePosition() : Vector2.zero;
                if (a.Length >= 4 && float.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fx)
                    && float.TryParse(a[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fy)) at = new Vector2(fx, fy);
                reply("OK " + Roles.SiteRoots.DebugField(froom, at));
                return;
            }
            else if (a.Length >= 1 && a[0] == "use" && ShipStatus.Instance && PlayerControl.LocalPlayer)
            {
                // 自分のそば (2.5 以内) の台ごとに、本編の CanUse の答え (根のパッチを通った後)
                var lp = PlayerControl.LocalPlayer;
                var sb = new System.Text.StringBuilder();
                foreach (var c in ShipStatus.Instance.AllConsoles)
                {
                    if (!c || (c.transform.position - lp.transform.position).sqrMagnitude > 6.25f) continue;
                    c.CanUse(lp.Data, out bool can, out bool could);
                    sb.Append($" [{c.Room} {string.Join("/", c.TaskTypes)} can={can} could={could}]");
                }
                reply($"OK roots use{sb}");
                return;
            }
            reply($"OK {Roles.SiteRoots.Stat()} {UI.RootCutWindow.Describe()}");
        });

        TestBridge.Register("casket", "[open <場の人> | root <番号> <秒> | drag <番号> <x> <y> <秒> [持つ秒] | nail <番号> [秒] | hold <秒> | auto [手順の間の秒] | tap [場の人] | shake | close] 棺の作業の窓: 開く・根を引く (短い秒ほどちぎれる)・根の先を窓のその位置まで動かして離す・釘 (秒なしは帯の芯で離す)・蓋を押さえる・中から叩く", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            float N(int k, float def) => a.Length > k && float.TryParse(a[k], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : def;
            bool ok = true;
            if (a.Length > 0)
                switch (a[0])
                {
                    case "open": ok = UI.CasketWindow.Show((byte)N(1, 255f)); if (ok) CasketWork.Send((byte)N(1, 255f), CasketWork.Op.Join); break;
                    case "root": ok = UI.CasketWindow.TestRoot((int)N(1, -1f), N(2, 2.6f)); break;
                    case "drag": ok = UI.CasketWindow.TestDrag((int)N(1, -1f), N(2, 0f), N(3, 0f), N(4, 1.5f), N(5, 0.5f)); break;
                    case "nail": ok = UI.CasketWindow.TestNail((int)N(1, -1f), N(2, 0f)); break;
                    case "hold": ok = UI.CasketWindow.TestHold(N(1, 9f)); break;
                    case "auto": ok = UI.CasketWindow.TestAuto(N(1, 0.4f)); break;
                    case "tap": CasketWork.DebugTap((byte)N(1, PlayerControl.LocalPlayer.PlayerId)); break;
                    case "shake": ok = CasketWork.HostShake(out _); break;
                    case "close": UI.CasketWindow.Close(); break;
                }
            reply($"{(ok ? "OK" : "ERR")} casket {CasketWork.Describe()}");
        });

        TestBridge.Register("offer", "[test kin|pledge [秒] | yes | no | close | reopen | stop] 化物の問いの窓: 戦いの外で窓だけを出す・答えの札を押す・× で閉じる・「答える」で開き直す・試しの問いを消す", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            bool ok = true;
            if (a.Length > 0)
                switch (a[0])
                {
                    case "test":
                        UI.OfferWindow.TestStart(a.Length > 1 ? a[1] : "kin", a.Length > 2 && float.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sec) ? sec : 20f);
                        break;
                    case "yes": case "no": ok = UI.OfferWindow.DebugPress(a[0] == "yes"); break;
                    case "close": UI.OfferWindow.DebugClose(); break;
                    case "reopen": ok = UI.OfferWindow.DebugReopen(); break;
                    case "stop": UI.OfferWindow.TestStop(); break;
                }
            reply($"{(ok ? "OK" : "ERR")} offer {UI.OfferWindow.Stat()}");
        });

        TestBridge.Register("tug", "[毎秒の連打] 綱引きの画面が出ている間、自分の端末で毎秒この回数だけ押したことにする (0 で止める・引数なしで今の状態)", (args, reply) =>
        {
            if (float.TryParse(args.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r)) UI.TugHud.TestRate = r;
            reply($"OK tug open={UI.TugHud.Open} rate={UI.TugHud.TestRate}");
        });

        TestBridge.Register("annex", "[doors | open | shut | place | lip on|off | react | bloom <0〜1> | style <0|1>] 別の空間の状態 / style = 葬儀の会場の設え (0 = 和室・1 = 現代の斎場) / doors = 全部の部屋の入り口を割り出して並べる / open = 自分のいる部屋に幕を掛けて会場を開く / shut = 閉じる / place = 自分を祭壇の前へ / lip = 口の際の水を出す・出さない / react = 会場の火と幕の焦げ・濡れ / bloom = 会場の灯りを儀式の進みの所へ (この端末だけ・0.5 を越えると赤い灯り)", (args, reply) =>
        {
            if (args.Trim() == "doors")
            {
                var sb = new System.Text.StringBuilder();
                var list = new System.Collections.Generic.List<Annex.Door>();
                long took = 0;
                foreach (var room in ShipStatus.Instance.AllRooms)
                {
                    if (!room || !room.roomArea) continue;
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    Annex.FindDoors(room, list);
                    took += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                    var b = room.roomArea.bounds;
                    sb.Append($" | DOORS {room.RoomId} ({b.min.x:F1},{b.min.y:F1})-({b.max.x:F1},{b.max.y:F1})");
                    foreach (var d in list)
                    {
                        // SOLID = 口の真ん中のすぐ外が歩けない (出る時に近くへずらす口)
                        bool open = Terrain.StandSpot.Open(Annex.OnLine(d, 0f, -0.12f));
                        sb.Append($" [{d.X:F2},{d.Y:F2} dir={d.Dir} w={d.Half * 2f:F2}{(open ? "" : " SOLID")}]");
                    }
                }
                reply($"OK annex doors ms={took * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1}{sb}");
                return;
            }
            if (args.StartsWith("style ") && byte.TryParse(args[6..].Trim(), out byte hallStyle))
            {
                Roles.Impostor.Abyss.HostTestStyle(hallStyle);
                reply($"OK annex style {hallStyle}");
                return;
            }
            if (args.Trim() == "open")
            {
                // 儀式を通さずに、自分のいる部屋の入り口へ幕を掛けて会場を開く (出入りの確かめ用)
                FuneralHall.Register();
                var list = new System.Collections.Generic.List<Annex.Door>();
                Annex.FindDoors(Terrain.TerrainDamage.RoomAt(PlayerControl.LocalPlayer.GetTruePosition()), list);
                Annex.HostOpen(FuneralHall.Kind, list);
            }
            else if (args.Trim() == "lip off" || args.Trim() == "lip on") AnnexWater.LipOff = args.Trim() == "lip off";
            else if (args.Trim() == "shut") Annex.HostShut();
            else if (args.Trim().StartsWith("bloom "))
            {
                // 儀式を通さずに、会場の灯りを儀式の進み (0〜1) の所へ (この端末だけ)
                if (!float.TryParse(args.Trim()[6..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float bloom)) { reply("ERR annex bloom <0〜1>"); return; }
                if (!Annex.Open) { reply("ERR annex bloom: 会場が開いていない (annex open が先)"); return; }
                FuneralHall.SetBloom(bloom);
                reply($"OK annex bloom {Fx.FxMath.Clamp01(bloom):F2}");
                return;
            }
            else if (args.Trim() == "place") Annex.LocalPlace(FuneralHall.RiteX, FuneralHall.RiteY);
            if (args.Trim() == "react") { reply($"OK annex react fire[{AnnexFire.Describe()}] veils{FuneralHall.DescribeVeils()}"); return; }
            reply($"OK annex {Annex.Describe()}");
        });

        TestBridge.Register("winner", "最後に配られた試合の結果", (_, reply) =>
        {
            var r = GameEnd.Last;
            reply(r == null ? "OK winner none" : $"OK winner team={r.Team?.ToString() ?? "-"} role={r.Role?.Id ?? "-"} winners=[{string.Join(",", r.Winners)}] localWon={GameEnd.LocalWon} cached={EndGameResult.CachedWinners?.Count ?? -1}");
        });

        TestBridge.Register("gameflags", "試合の終わりに関わる本編の状態と、止めた終わりの数", (_, reply) =>
        {
            var gm = GameManager.Instance;
            reply($"OK gameflags check={(gm ? gm.ShouldCheckForGameEnd : false)} started={(gm ? gm.GameHasStarted : false)} state={AmongUsClient.Instance.GameState} blocked={GameEnd.Blocked} total={GameData.Instance?.TotalTasks} done={GameData.Instance?.CompletedTasks}");
        });

        TestBridge.Register("meeting", "自分が緊急会議を開く", (_, reply) =>
        {
            var lp = PlayerControl.LocalPlayer;
            if (!lp || !ShipStatus.Instance) { reply("ERR meeting not in game"); return; }
            lp.CmdReportDeadBody(null);
            reply("OK meeting");
        });

        TestBridge.Register("lantern", "[reveal] ホスフォラスのランタンの状態 (倒れた・水で消えた・火で点いた数と、1 つずつの状態) / reveal = 会議を待たずに全員に見せる (この端末だけ)", (args, reply) =>
        {
            if (args.Trim() == "reveal") Roles.Crew.Phosphorus.RevealForTest();
            reply($"OK lantern {Roles.Crew.Phosphorus.Describe()}");
        });

        TestBridge.Register("guessfx", "[番号] ゲッサーの撃ち抜く演出をこの端末だけで出す (倒さない) / 引数なしで状態", (args, reply) =>
        {
            if (byte.TryParse(args.Trim(), out byte id)) Roles.GuessShotFx.Begin(id);
            reply($"OK guessfx {Roles.GuessShotFx.Describe()}");
        });

        TestBridge.Register("meetingtags", "会議の名札ごとの役職名の有無と位置", (_, reply) =>
        {
            var hud = MeetingHud.Instance;
            if (!hud) { reply("ERR meetingtags no meeting"); return; }
            var sb = new System.Text.StringBuilder();
            foreach (var pva in hud.playerStates)
            {
                var tag = pva.NameText.transform.parent.Find("MrpMeetingRole");
                var n = pva.NameText.transform;
                sb.Append($" [{pva.name} name={n.localPosition.x:0.##},{n.localPosition.y:0.##} s={n.localScale.x:0.##} tag={(tag ? $"{tag.localPosition.x:0.##},{tag.localPosition.y:0.##} act={tag.gameObject.activeInHierarchy}" : "-")}]");
            }
            reply($"OK meetingtags{sb}");
        });

        TestBridge.Register("vote", "<番号|skip> 会議で投票する", (args, reply) =>
        {
            var hud = MeetingHud.Instance;
            if (!hud) { reply("ERR vote no meeting"); return; }
            byte target = args.Trim() == "skip" ? (byte)253 : byte.Parse(args.Trim());
            hud.CmdCastVote(PlayerControl.LocalPlayer.PlayerId, Rules.MeetingVotes.SuspectIndex(hud, target));
            reply($"OK vote {target}");
        });

        TestBridge.Register("meetvote", "<番号|skip> 会議画面の確定ボタンを押したのと同じ (乗り移り中ならダミーの票になる)", (args, reply) =>
        {
            var hud = MeetingHud.Instance;
            if (!hud) { reply("ERR meetvote no meeting"); return; }
            byte target = args.Trim() == "skip" ? (byte)253 : byte.Parse(args.Trim());
            // 確定ボタンと同じ入口 (PlayerVoteArea.VoteForMe) から押す
            PlayerVoteArea area = target == 253 ? hud.SkipVoteButton : null;
            foreach (var pva in hud.playerStates) if (pva && pva.PlayerId.Value == target) area = pva;
            if (!area) { reply("ERR meetvote no such area"); return; }
            area.VoteForMe();
            reply($"OK meetvote {target}");
        });

        TestBridge.Register("proceed", "会議の投票結果の画面で「進む」を押す", (_, reply) =>
        {
            var hud = MeetingHud.Instance;
            if (!hud) { reply("ERR proceed no meeting"); return; }
            if (!hud.ProceedButton || !hud.ProceedButton.gameObject.activeInHierarchy) { reply("ERR proceed button not shown"); return; }
            hud.ProceedButton.OnClick.Invoke();
            reply("OK proceed");
        });

        TestBridge.Register("killbtn", "[0|1] キルボタンの状態 (表示・狙い・待ち時間)。1 で押す", (args, reply) =>
        {
            var hud = Vanilla.Hud;
            var lp = PlayerControl.LocalPlayer;
            if (!hud || !hud.KillButton || !lp) { reply("ERR killbtn no hud"); return; }
            var b = hud.KillButton;
            string state() => $"shown={b.isActiveAndEnabled} target={(b.currentTarget ? b.currentTarget.PlayerId : -1)} cooling={b.isCoolingDown} timer={lp.killTimer:0.#} canUse={lp.Data?.Role?.CanUseKillButton}";
            if (args.Trim() == "1")
            {
                string before = state();
                b.DoClick();
                reply($"OK killbtn pressed before=[{before}]");
            }
            else reply($"OK killbtn {state()}");
        });

        TestBridge.Register("exile", "<番号> その人に本編の追放の処理 (Exiled) を走らせる。自分の端末だけ", (args, reply) =>
        {
            var p = byte.TryParse(args.Trim(), out byte pid) && GameData.Instance ? GameData.Instance.GetPlayerById(pid)?.Object : null;
            if (!p) { reply($"ERR exile no player {args}"); return; }
            p.Exiled();
            reply($"OK exile {pid}");
        });

        TestBridge.Register("tasks", "自分のタスク欄の中身", (_, reply) =>
        {
            var lp = PlayerControl.LocalPlayer;
            if (!lp || lp.myTasks == null) { reply("ERR tasks"); return; }
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < lp.myTasks.Count && i < 4; i++)
            {
                var t = lp.myTasks[i];
                sb.Append('[').Append(t ? t.name : "null");
                var it = t ? t.TryCast<ImportantTextTask>() : null;
                if (it != null) sb.Append(':').Append(it.Text.Replace('\n', '/'));
                sb.Append(']');
            }
            reply($"OK tasks n={lp.myTasks.Count} total={GameData.Instance?.TotalTasks} done={GameData.Instance?.CompletedTasks} {sb}");
        });

        TestBridge.Register("settingcode", "copy | paste | show  設定のコードをコピー / 貼ってある物を読む / 貼ってある物の中身", (args, reply) =>
        {
            string a = args.Trim();
            if (a == "copy") reply($"OK settingcode {SettingCode.Copy()} len={UnityEngine.GUIUtility.systemCopyBuffer.Length}");
            else if (a == "paste") reply($"OK settingcode {SettingCode.Paste()}");
            else reply($"OK settingcode {(SettingCode.Decode(UnityEngine.GUIUtility.systemCopyBuffer) ?? "(not a code)").Replace('\n', '|')}");
        });

        TestBridge.Register("fresh", "[key...] ホストが直前に変えた印を付ける (受け取った時と同じ・key 無し = 外す)", (args, reply) =>
        {
            var list = new System.Collections.Generic.List<Opt>();
            foreach (var k in args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))
                if (Registry.TryGet(k, out var o)) list.Add(o);
            SettingNotice.MarkFresh(list);
            reply($"OK fresh {SettingNotice.FreshCount}");
        });

        TestBridge.Register("optinput", "<key> <字|esc> 設定画面に並んだ行の値の欄をダブルクリックして字を打ち Enter (全角も可)", (args, reply) =>
        {
            var a = args.Split(' ', 2, System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length < 2) { reply("ERR optinput <key> <text>"); return; }
            reply("OK optinput " + OptEditor.TestInput(a[0], a[1], a[1] == "esc"));
        });

        TestBridge.Register("opt", "<key> [番号] [sync] 設定項目を見る / 番号で変える (sync = 全員へ送る・例 opt Lighter.Chance 10 sync)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0)
            {
                reply("OK opts " + string.Join(" ", Registry.All.Select(o => $"{o.Key}={o.Display()}")));
                return;
            }
            if (!Registry.TryGet(a[0], out var opt)) { reply($"ERR opt unknown key {a[0]}"); return; }
            if (a.Length > 1 && int.TryParse(a[1], out int i)) opt.SetIndex(i);
            if (a.Length > 2 && a[2] == "sync")
            {
                PresetLabel.Recheck(); // 設定画面を閉じた時と同じく、プリセットのままかを見直してから送る
                Net.OptionSync.SendAll();
            }
            reply($"OK opt {opt.Key} index={opt.Index}/{opt.Count} value={opt.Display()}");
        });

        TestBridge.Register("editsettings", "ロビーでゲーム設定の画面を開く (ホストのみ)", (_, reply) =>
        {
            var gsm = Vanilla.StartManager;
            if (!gsm) { reply("ERR editsettings no lobby"); return; }
            gsm.ClickEdit();
            reply("OK editsettings");
        });

        TestBridge.Register("settab", "<番号> 開いている設定画面のタブを切り替える (1=本編のゲーム設定・3〜=MRP)", (args, reply) =>
        {
            if (!GameSettingMenu.Instance) { reply("ERR settab menu not open"); return; }
            if (!int.TryParse(args.Trim(), out int n)) { reply("ERR settab number"); return; }
            GameSettingMenu.Instance.ChangeTab(n, false);
            reply($"OK settab {n}");
        });


        TestBridge.Register("clickcat", "<番号> 設定画面の左の列のボタンを押す (0=プリセット 1=ゲーム 2=全般 3=クルー 4=インポスター 5=マッドメイト 6=第三陣営 7=アドオン 8=ゴースト 9=モードとマップ 10=今回の配役)", (args, reply) =>
        {
            if (!int.TryParse(args.Trim(), out int c)) { reply("ERR clickcat number"); return; }
            reply($"OK clickcat {SettingsMenu.ClickCat(c)}");
        });

        TestBridge.Register("clicktab", "<MRPタブ番号 0〜> MRP のタブのボタンを押す", (args, reply) =>
        {
            if (!int.TryParse(args.Trim(), out int p)) { reply("ERR clicktab number"); return; }
            reply($"OK clicktab {SettingsMenu.ClickTabButton(p)}");
        });

        TestBridge.Register("viewsettings", "[タブ 0=概要 1=役職 2=MRP] [件数] ロビーの設定を見る画面を開いてタブのボタンを押し、並んだ文字を返す (客でも可)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            int tab = a.Length > 0 && int.TryParse(a[0], out int t) ? t : 2;
            int max = a.Length > 1 && int.TryParse(a[1], out int m) ? m : 12;
            reply($"OK viewsettings {LobbyView.Open(tab, max)}");
        });


        TestBridge.Register("genpage", "[jump <n> | reset | undo | rebuild] 設定画面の全般の頁 (節の目次へ飛ぶ・すべて初期値に戻す・元に戻す) を操作して、節の並びを返す (* = 初期値から変えた項目あり)", (args, reply) =>
            reply("OK genpage " + SettingsPages.Command(SettingsPages.General, args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))));
        TestBridge.Register("gamepage", "[map <MapId> | chip <行 0=バリエーション 1=モード> <札の番号 0〜> | imp | jump <n> | reset | undo | rebuild] 設定画面のゲームの頁を操作して、節の並びを返す (imp = インポスターと第三陣営の人数)", (args, reply) =>
            reply("OK gamepage " + SettingsPages.Command(SettingsPages.Game, args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))));
        TestBridge.Register("rolepage", "[q <語> | team <-1〜3> | only | toggle <Id> | view <0|1> | jump <n> | players <±n> | hover <Id> | open <Id> | scroll <0〜1> | bulk <0|1|2 (2 = 元に戻す)> | reset (開いている役職を初期値へ) | rebuild] 設定画面の役職タブ (カードの頁) を操作して、並んでいるカードを返す", (args, reply) =>
            reply("OK rolepage " + RolePage.Command(args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))));

        TestBridge.Register("dict", "[open [役職Id] | close | q <語> | team <-1〜3> | only | toggle <Id> | view <0|1> | jump <n> | players <±n> | hover <Id> | scroll <0〜1> | rebuild | button [click|ensure|look <高さ> <y>|state <Inactive|Active|Selected>]] 役職辞典の窓を開いて操作し、並んでいるカードを返す (button = 右上の辞典のボタン)", (args, reply) =>
            reply("OK dict " + Menu.RoleDictionary.Command(args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries))));

        TestBridge.Register("uitree", "<chat|menu|page|gametab|cam|map|GameObject のパス> [深さ=3] 画面の部品の階層 (位置・大きさ・部品の種類・有効か)", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) { reply("ERR uitree target"); return; }
            // 名前に空白のあるパス ("Scroll Stuff" など) も通す: 最後が数なら深さ、残りをつないでパス
            bool hasDepth = a.Length > 1 && int.TryParse(a[^1], out _);
            int depth = hasDepth ? int.Parse(a[^1]) : 3;
            string path = string.Join(' ', a, 0, hasDepth ? a.Length - 1 : a.Length);
            var root = UiTarget(path);
            if (!root) { reply($"ERR uitree not found: {path}"); return; }
            var sb = new System.Text.StringBuilder();
            void Walk(UnityEngine.Transform t, int level)
            {
                var p = t.localPosition; var s = t.localScale;
                sb.Append('\n').Append(' ', level * 2).Append(t.gameObject.activeSelf ? "" : "(off) ").Append(t.name)
                  .Append($" pos=({p.x:0.###},{p.y:0.###},{p.z:0.###}) scale=({s.x:0.###},{s.y:0.###})");
                foreach (var c in t.GetComponents<UnityEngine.Component>())
                {
                    if (c == null || c.TryCast<UnityEngine.Transform>() != null) continue;
                    sb.Append(' ').Append(c.GetIl2CppType().Name);
                    var sr = c.TryCast<UnityEngine.SpriteRenderer>();
                    if (sr != null) sb.Append($"[size={sr.size.x:0.##}x{sr.size.y:0.##} sprite={(sr.sprite ? sr.sprite.name : "-")} order={sr.sortingOrder}]");
                    var tmp = c.TryCast<TMPro.TextMeshPro>();
                    if (tmp != null) sb.Append($"[\"{tmp.text}\" fs={tmp.fontSize:0.##}]");
                    var bc = c.TryCast<UnityEngine.BoxCollider2D>();
                    if (bc != null) sb.Append($"[box={bc.size.x:0.##}x{bc.size.y:0.##}]");
                }
                if (level >= depth) return;
                for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), level + 1);
            }
            Walk(root, 0);
            reply("OK uitree" + sb);
        });

        TestBridge.Register("uilook", "<A> <B> [深さ=3] 2 つの部品の見た目の違い (色・絵・字の大きさ/色/書体・大きさ・有効か。位置と文字は比べない)。A/B は uitree と同じ名前か gametab:header:<N> / gametab:row:<N> / <名前>:<子の名前>", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (a.Length < 2) { reply("ERR uilook <A> <B>"); return; }
            var ta = UiTarget(a[0]);
            var tb = UiTarget(a[1]);
            if (!ta || !tb) { reply($"ERR uilook not found: {(!ta ? a[0] : a[1])}"); return; }
            int depth = a.Length > 2 && int.TryParse(a[2], out int d) ? d : 3;
            var diffs = new System.Collections.Generic.List<string>();
            UiLook.Compare(ta, tb, "", depth, diffs);
            reply($"OK uilook diffs={diffs.Count}" + (diffs.Count > 0 ? "\n" + string.Join("\n", diffs) : ""));
        });

        TestBridge.Register("excl", "<役職Id> <n|all|none> 一緒に出ない役職を、候補の先頭から n 個だけ選んだ状態にする (相手の側も揃える)。値の欄の要約を返す", (args, reply) =>
        {
            var a = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var me = a.Length > 0 ? Registry.Roles.Find(r => r.Id == a[0]) as RoleBase : null;
            if (me?.Excluded == null || a.Length < 2) { reply("ERR excl <役職Id> <n|all|none>"); return; }
            var cands = Registry.Roles.FindAll(r => r != me && r is RoleBase rb && rb.Excluded != null);
            int n = a[1] == "all" ? cands.Count : a[1] == "none" ? 0 : int.TryParse(a[1], out int v) ? v : 0;
            for (int i = 0; i < cands.Count; i++)
            {
                var other = (RoleBase)cands[i];
                me.Excluded.Set(other.Order, i < n);
                other.Excluded.Set(me.Order, i < n);
            }
            reply($"OK excl {me.Id} {System.Math.Min(n, cands.Count)}/{cands.Count} display={me.Excluded.Display()}");
        });

        TestBridge.Register("closesettings", "設定画面を閉じる", (_, reply) =>
        {
            if (!GameSettingMenu.Instance) { reply("ERR closesettings menu not open"); return; }
            GameSettingMenu.Instance.Close();
            reply("OK closesettings");
        });

        TestBridge.Register("spectre", "[eat <皿の番号> | bite] スペクターの皿の一覧 (位置・空か) / その皿の食べる画面を開く / いちばん左の残っているお揚げをかじる", (args, reply) =>
        {
            var p = args.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            var all = MoreRolesPlus.Roles.Neutral.SpectreDishes.All;
            if (p.Length >= 2 && p[0] == "eat" && int.TryParse(p[1], out int id) && id >= 0 && id < all.Count)
            {
                MoreRolesPlus.Roles.Neutral.SpectreMinigame.Open(id, null);
                reply($"OK spectre eat {id} open={MoreRolesPlus.Roles.Neutral.SpectreMinigame.IsOpen}");
                return;
            }
            if (p.Length >= 1 && p[0] == "bite") { reply($"OK spectre bite {MoreRolesPlus.Roles.Neutral.SpectreMinigame.BiteFirst()}"); return; }
            var sb = new System.Text.StringBuilder($"OK spectre dishes={all.Count}");
            foreach (var d in all) sb.Append($"\n{d.Id} {TestBridge.F(d.At.x)} {TestBridge.F(d.At.y)} ate={d.Ate}");
            reply(sb.ToString());
        });
    }

    // 画面の部品の名前 (uitree / uilook)。「名前:子の名前」は子を名前で、gametab:header:N / gametab:row:N はゲーム設定のタブの N 番目の見出し / 行
    private static UnityEngine.Transform UiTarget(string name)
    {
        int colon = name.IndexOf(':');
        if (colon > 0)
        {
            var parent = UiTarget(name[..colon]);
            if (!parent) return null;
            string rest = name[(colon + 1)..];
            if (name.StartsWith("gametab:header:") || name.StartsWith("gametab:row:"))
            {
                bool header = name.StartsWith("gametab:header:");
                var tab = GameSettingMenu.Instance.GameSettingsTab;
                if (!int.TryParse(rest[(rest.IndexOf(':') + 1)..], out int n) || !tab.settingsContainer) return null;
                var c = tab.settingsContainer;
                for (int i = 0; i < c.childCount; i++)
                {
                    var t = c.GetChild(i);
                    bool hit = header ? t.GetComponent<CategoryHeaderMasked>() != null : t.GetComponent<OptionBehaviour>() != null;
                    if (hit && n-- == 0) return t;
                }
                return null;
            }
            return UiLook.FindDeep(parent, rest);
        }
        return name switch
        {
            "chat" => Vanilla.Chat is { } chat ? chat.freeChatField?.transform : null,
            "menu" => GameSettingMenu.Instance ? GameSettingMenu.Instance.transform : null,
            "page" => SettingsMenu.OpenPage(),
            "gametab" => GameSettingMenu.Instance && GameSettingMenu.Instance.GameSettingsTab ? GameSettingMenu.Instance.GameSettingsTab.transform : null,
            "cam" => UnityEngine.Camera.main ? UnityEngine.Camera.main.transform : null,
            "map" => MapBehaviour.Instance ? MapBehaviour.Instance.transform : null,
            _ => UnityEngine.GameObject.Find(name)?.transform,
        };
    }
}
