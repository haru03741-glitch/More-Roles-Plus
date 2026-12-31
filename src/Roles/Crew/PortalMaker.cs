// Based on https://github.com/TheOtherRolesAU/TheOtherRoles@b782da4 TheOtherRoles/Objects/Portal.cs (ポータルメーカーの役職・GPL-3.0)
// Based on https://github.com/Gurge44/EndlessHostRoles@ce23f0d Roles/Standard/Crewmate/Miscellaneous/PortalMaker.cs (2 つ置くと近づいた人が行き来する動き・GPL-3.0)
using System;
using System.Collections.Generic;
using HarmonyLib;
using MoreRolesPlus.Fx;
using MoreRolesPlus.Net;
using MoreRolesPlus.Options;
using MoreRolesPlus.Terrain;
using UnityEngine;

namespace MoreRolesPlus.Roles.Crew;

// クルー: ボタンでポータルを 2 か所に置くと、生きている人なら誰でも装置の上で使用ボタンを押してその間を行き来できる。
// 置き終わった後にもう一度押すと 2 つとも消え、置き直せる (設定で切れる)
public sealed partial class PortalMaker : RoleBase
{
    public override Team BaseTeam => Team.Crew;
    public override string Color => "#45D9C9";
    public override Text Name => new("PortalMaker.Name");
    public override string Reading => "ぽーたるめーかー";
    public override Text Blurb => new("PortalMaker.Blurb");
    public override string Origin => "TOR";
    public override HelpSection[] HelpSections => new HelpSection[] { new("PortalMaker.Portal", "portal") };

    public static readonly FloatOpt PlaceCooldown = new("PortalMaker.PlaceCooldown", 30f, 1f, 60f, 1f, "s");
    public static readonly BoolOpt CanRemove = new("PortalMaker.CanRemove", true);
    // 原作 TOR: ポータルを使った後の待ち時間 (誰が使っても) / 通った人のログの形 / 持ち主はどこからでも飛べる
    public static readonly FloatOpt UseCooldown = new("PortalMaker.UseCooldown", 30f, 1f, 60f, 1f, "s");
    public static readonly BoolOpt LogOnlyColors = new("PortalMaker.LogOnlyColors", true);
    public static readonly BoolOpt LogShowsTime = new("PortalMaker.LogShowsTime", true);
    public static readonly BoolOpt CanPortalFromAnywhere = new("PortalMaker.CanPortalFromAnywhere", true);

    private const float MinGap = 4f;     // 2 つ目は 1 つ目からこれだけ離して置く
    // 足元が台座の真ん中からこの楕円 (横・縦の半径) に入ると使用ボタンで通れる (台座の上に乗っている間)
    private const float UseRx = 0.75f, UseRy = 0.45f;
    private const float FixtureClear = 0.7f; // ベント・端末・扉・はしごからこれだけ離して置く (装置の幅の半分 + 少し)
    private const float Body = 0.2f;     // 着く所に要る体の半径
    private const float ArriveMax = 1.5f; // 行き先がふさがれていたら、ここまで離れた床を探す
    private const int ShipLayer = 9, FurnitureLayer = 12;
    // 細い円を滑らせる確かめで、始点で既に触れている壁 (距離 0 の当たり) は数えない。壁の当たり判定は部屋ごとに 1 つで、
    // 壁際の点から出すと向きによらず全部が始点で当たり、どこへも行けなくなる (間の壁は歩ける所の地図の線の確かめが見る)
    private const float TouchSlack = 0.02f;
    private const int ArrivePhysics = 24; // 着く所を探す 1 回で物理に問い合わせる上限 (1 フレームに固めない)
    private const long PassGapMs = 400;  // 通った直後に押しが重なっても (クリックとキーが同じ時など) 2 回飛ばない

    // 置いた (持ち主 → 全員)。受け手は送り主がポータルメーカーか・数と間隔の決まりを自分で確かめる
    private static readonly RemoteCall<Vector2> MarkCall = new("PortalMaker.Mark", Route.Anyone,
        (w, v) => { w.Write(v.x); w.Write(v.y); }, r => FxMath.V2(r.ReadSingle(), r.ReadSingle()),
        (sender, v) => Of(sender)?.TryAdd(v.x, v.y), perSecond: 4);

    private static readonly RemoteCall<byte> ClearCall = new("PortalMaker.Clear", Route.Anyone,
        (w, _) => w.Write((byte)0), r => r.ReadByte(),
        (sender, _) => { if (CanRemove) Of(sender)?.ClearMarks(); }, perSecond: 4);

    // 誰かが通った (通った人 → 全員)。値 = どのポータルメーカーのポータルか。光と音だけ (位置は本編の同期で届く)
    private static readonly RemoteCall<byte> PassCall = new("PortalMaker.Pass", Route.Anyone,
        (w, id) => w.Write(id), r => r.ReadByte(), (sender, id) => { var pm = RoleState.Of(id) as PortalMaker; pm?.ShowPass(); pm?.LogPass(sender); }, perSecond: 8);

    // 装置をハンマーで叩いた (叩いた人 → ホスト)。値 = どのポータルメーカーの装置か。回数はホストだけが数える
    private static readonly RemoteCall<byte> HitCall = new("PortalMaker.Hit", Route.ToHost,
        (w, id) => w.Write(id), r => r.ReadByte(), (sender, id) => (RoleState.Of(id) as PortalMaker)?.HostHit(sender));

    // 叩かれた回数 (ホスト → 全員)。値 = ポータルメーカー | 叩いた人 << 8 | 回数 << 16 | ハンマーでない << 24 | 壊れ方 (WreckFate) << 25 | (当たった装置の番号 + 1) << 27 (0 = 叩いた人に近い方)。3 回目で壊れる
    private static readonly RemoteCall<int> HitsCall = new("PortalMaker.Hits", Route.HostToAll,
        (w, v) => w.Write(v), r => r.ReadInt32(),
        (_, v) => (RoleState.Of((byte)v) as PortalMaker)?.ShowHit((byte)(v >> 8), (v >> 16) & 0xFF, ((v >> 24) & 1) == 0, (WreckFate)((v >> 25) & 3), ((v >> 27) & 3) - 1));

    private const int HammerHits = 3;
    private const float MachineR = 0.5f;       // ハンマーが当たる装置の大きさ (円)
    private const float HammerSlack = 1f;      // ホストが叩いた人の位置を確かめる時の遅れの分
    private static readonly List<PortalMaker> Active = new();
    private int _hits;                         // 今の組が叩かれた回数 (数えるのはホスト・全員が控えて、ホストが替わっても続きから数える)

    private readonly float[] _x = new float[2], _y = new float[2];
    private readonly PortalArt.Handle[] _art = new PortalArt.Handle[2];
    private int _count;
    private bool _live;     // 会議が終わって 2 つとも有効になった (置いた直後は持ち主にだけ見え、誰も通れない)
    private bool _linked;
    private readonly Ability[] _to = new Ability[2]; // 持ち主がどこからでも飛ぶボタン
    private readonly List<PassEntry> _log = new();   // 前の会議から今までに通った人
    private struct PassEntry { public string Name; public long At; }
    private static long _useReadyAt;  // この端末で次にポータルを使える時刻 (原作の使用ボタンの待ち時間)
    private static bool _useLit;    // この端末の使用ボタンをポータルのために点けているか
    private static bool _lightAfter, _unlightAfter;
    private static float _percentBefore = 1f; // 点ける前のボタンの待ち時間の暗幕 (消す時に戻す)
    private static readonly int PercentId = Shader.PropertyToID("_Percent");
    private static long _passedAt;  // この端末の自分が最後に通った時刻
    private static string _lastUse = "-"; // 最後に押した結果 (確かめ用)
    private static int _relit;            // 使用ボタンを点けた回数 (確かめ用)

    internal int MarkCount => _count;

    // 時戻し: 置いたポータル (数・位置) と叩かれた回数。置く・外すは全員の端末に届いているので全員が自分の記録から戻す
    internal override int RewindFloats => 7;
    internal override void SaveRewind(Span<float> into)
    {
        into[0] = _count;
        into[1] = _x[0]; into[2] = _y[0];
        into[3] = _x[1]; into[4] = _y[1];
        into[5] = _hits;
        into[6] = _live ? 1f : 0f;
    }

    internal override void LoadRewind(ReadOnlySpan<float> from)
    {
        int n = Math.Clamp((int)from[0], 0, 2);
        bool live = from[6] > 0f;
        bool same = n == _count && live == _live;
        for (int i = 0; same && i < n; i++) same = _x[i] == from[1 + i * 2] && _y[i] == from[2 + i * 2];
        if (!same)
        {
            ClearMarks();
            for (int i = 0; i < n; i++) TryAdd(from[1 + i * 2], from[2 + i * 2]);
            if (live) Activate();
        }
        _hits = (int)from[5];
    }

    public override void OnAssigned()
    {
        Active.Add(this);
        PortalMachineArt.Prewarm();
        PortalWreck.Preload();
        AddAbility(new Ability(new Text("PortalMaker.Portal"), "portal")
        {
            Cooldown = () => PlaceCooldown,
            OnUse = Use,
            // 2 つ置いた後のこのボタンは片付け (OnUse)
            Place = new PlaceSpec
            {
                When = () => _count < 2,
                Ghost = PortalArt.MachineSprite,
                GhostOffset = new Vector2(0f, PortalArt.MachineRise),
                ArtBox = new Vector4(-PortalMachineArt.PadR - 0.04f, PortalMachineArt.PadR + 0.04f, PortalArt.MachineRise - 0.4f, PortalArt.GateTop),
                Radius = PortalMachineArt.PadR,
                Check = (feet, at) => Placement.Why(feet, at, PortalMachineArt.PadR) ?? TooClose(at),
                OnPlace = at =>
                {
                    if (!TryAdd(at.x, at.y)) return false;
                    MarkCall.Send(at);
                    return true;
                },
            },
        });
        // 原作: 持ち主は、置いた 2 つのどちらへもどこからでも飛べる (使用ボタンの待ち時間は誰が使っても共通)
        for (int i = 0; i < 2; i++)
        {
            int k = i;
            _to[i] = AddAbility(new Ability(new Text(i == 0 ? "PortalMaker.ToFirst" : "PortalMaker.ToSecond"), "portal")
            {
                Cooldown = () => UseCooldown,
                Usable = () => _live && CanPortalFromAnywhere && Environment.TickCount64 >= _useReadyAt,
                OnUse = () => GoAnywhere(k),
            });
        }
        _useReadyAt = Environment.TickCount64 + (long)(UseCooldown * 1000f);
        Lifespan.OnRelease(() =>
        {
            Active.Remove(this);
            for (int i = 0; i < 2; i++) { PortalArt.Remove(_art[i]); _art[i] = null; }
            if (_live) PortalLinks.HostSet(PlayerId, false, 0f, 0f, 0f, 0f);
            _live = _linked = false;
            _count = 0;
            _log.Clear();
            DropBodies();
        });
    }

    private static PortalMaker Of(PlayerControl sender) => sender == null ? null : RoleState.Of(sender.PlayerId) as PortalMaker;

    // 2 つ置いた後: 片付ける (置く時は Place の OnPlace)
    private bool Use()
    {
        if (_count < 2 || !CanRemove) return false;
        ClearMarks();
        ClearCall.Send(0);
        return true;
    }

    // 1 つ目に近すぎる (受け手も同じ幅で断るので、置けない所として赤で見せる)
    private string TooClose(Vector2 at)
    {
        if (_count != 1) return null;
        float dx = at.x - _x[0], dy = at.y - _y[0];
        return dx * dx + dy * dy < MinGap * MinGap ? "too close" : null;
    }

    private bool TryAdd(float x, float y)
    {
        if (_count >= 2 || !float.IsFinite(x) || !float.IsFinite(y)) return false;
        if (_count == 1)
        {
            float dx = x - _x[0], dy = y - _y[0];
            if (dx * dx + dy * dy < MinGap * MinGap) return false;
        }
        _x[_count] = x;
        _y[_count] = y;
        // 置いた直後は持ち主にだけ見える。他の人には会議が終わって有効になってから出す (原作 meetingEndsUpdate)
        _art[_count] = IsLocal ? PortalArt.Open(x, y) : null;
        _count++;
        if (_count == 2)
        {
            _hits = 0;
            if (_art[0] != null && _art[1] != null) { PortalArt.Link(_art[0], _art[1]); _linked = true; }
        }
        return true;
    }

    // 2 つ揃っていて会議が終わった: 全員に見せて、通れる・叩ける・壊せるようにする
    private void Activate()
    {
        if (_live || _count < 2) return;
        _live = true;
        PortalWreck.Prewarm();
        for (int i = 0; i < 2; i++)
        {
            if (_art[i] == null) _art[i] = PortalArt.Open(_x[i], _y[i]);
            AddBody(i);
        }
        if (!_linked) { PortalArt.Link(_art[0], _art[1]); _linked = true; }
        PortalLinks.HostSet(PlayerId, true, _x[0], _y[0], _x[1], _y[1]);
    }

    private void OnMeetingEnd(MeetingEndEvent e)
    {
        Activate();
        _log.Clear();
        _useReadyAt = Environment.TickCount64 + (long)(UseCooldown * 1000f);
    }

    // 木戸の向こうになった方だけを、一番近い戸の前へ運び出す (有効なポータルは有効なまま)。
    // 運ぶ先は当たり判定で探すので、ホストが決めて配る。もう片方に近すぎる時は組ごと片付ける
    [HostOnly]
    private void OnGatesShut(GatesShutEvent e)
    {
        for (int i = 0; i < _count; i++)
        {
            if (!Maps.SkyGates.Shut(_x[i], _y[i])) continue;
            var to = Maps.SkyGates.Carry(FxMath.V2(_x[i], _y[i]));
            float dx = _count == 2 ? to.x - _x[1 - i] : MinGap, dy = _count == 2 ? to.y - _y[1 - i] : 0f;
            int which = Maps.SkyGates.Shut(to.x, to.y) || dx * dx + dy * dy < MinGap * MinGap ? BothGone : i;
            CarryCall.Send((PlayerId, (byte)which, to.x, to.y));
            Carried(which, to.x, to.y);
            if (which == BothGone) return;
        }
    }

    private const int BothGone = 255;
    private static readonly RemoteCall<(byte Id, byte Which, float X, float Y)> CarryCall = new("PortalMaker.Carry", Route.HostToAll,
        (w, m) => { w.Write(m.Id); w.Write(m.Which); w.Write(m.X); w.Write(m.Y); }, r => (r.ReadByte(), r.ReadByte(), r.ReadSingle(), r.ReadSingle()),
        (_, m) => (RoleState.Of(m.Id) as PortalMaker)?.Carried(m.Which, m.X, m.Y));

    // 全員: 運ばれた所で開き直す
    private void Carried(int which, float x, float y)
    {
        int n = _count, hits = _hits;
        bool live = _live;
        if (which != BothGone && which >= n) return;
        float x0 = which == 0 ? x : _x[0], y0 = which == 0 ? y : _y[0], x1 = which == 1 ? x : _x[1], y1 = which == 1 ? y : _y[1];
        ClearMarks();
        if (which != BothGone)
        {
            TryAdd(x0, y0);
            if (n == 2) TryAdd(x1, y1);
            if (live) Activate();
            _hits = hits;
        }
        if (!IsLocal) return;
        if (which == BothGone) Maps.SkyGates.GiveBack(Abilities[0], 1);
        else PortKit.Notice(new Text("Sky.Gates.Portal").ToString());
    }

    private static readonly int[] LightColors = { 3, 4, 5, 7, 10, 11, 13, 14, 17 };

    // 誰かがポータルを通った (全員の端末で)。会議で持ち主に見せる記録 (原作 tpLogEntry)。死んでいる人は記録しない
    private void LogPass(PlayerControl who)
    {
        if (!PortKit.Alive(who)) return;
        string name;
        if (global::MoreRolesPlus.Roles.Impostor.Camouflager.IsCamouflaging) name = new Text("PortalMaker.LogCamo").ToString();
        else if (LogOnlyColors)
        {
            int c = who.Data.DefaultOutfit.ColorId;
            name = new Text(Array.IndexOf(LightColors, c) >= 0 ? "PortalMaker.LogLight" : "PortalMaker.LogDark").ToString();
        }
        else name = who.Data.PlayerName;
        if (_log.Count >= 64) return;
        var entry = new PassEntry { Name = name, At = Environment.TickCount64 };
        _log.Add(entry);
        Rewind.Undo(_ => _log.Remove(entry));
    }

    // 会議の始め: 持ち主 (と死んでいる人) に、前の会議から今までに通った人を知らせる
    private void OnMeetingStart(MeetingStartEvent e)
    {
        var lp = PlayerControl.LocalPlayer;
        if (_log.Count == 0 || !lp || !PortKit.Alive(Player) || !(IsLocal || Captive.TrueGhost(lp))) { _log.Clear(); return; }
        var sb = new System.Text.StringBuilder(new Text("PortalMaker.LogHeader").ToString());
        long now = Environment.TickCount64;
        foreach (var en in _log)
        {
            sb.Append('\n');
            if (LogShowsTime) sb.Append(new Text("PortalMaker.LogAgo").With("n", (int)((now - en.At) / 1000)).ToString()).Append(' ');
            sb.Append(new Text("PortalMaker.LogLine").With("who", en.Name).ToString());
        }
        _log.Clear();
        string msg = sb.ToString();
        PortKit.After(1.5f, () => PortKit.Notice(msg));
    }

    private void ClearMarks()
    {
        _hits = 0;
        for (int i = 0; i < 2; i++) { PortalArt.Close(_art[i]); _art[i] = null; }
        if (_live) PortalLinks.HostSet(PlayerId, false, 0f, 0f, 0f, 0f);
        _live = _linked = false;
        _count = 0;
        DropBodies();
    }

    private void ShowPass()
    {
        if (!_live) return;
        PortalArt.Pass(_x[0], _y[0]);
        PortalArt.Pass(_x[1], _y[1]);
    }

    // 本編が使用ボタンの狙いを決める時 (自分の端末の FixedUpdate ごと)。本編の狙いが無く自分が装置の上にいればボタンを点ける。
    // 本編は狙いが無いと毎回ボタンを消すので、点いている間は本編の処理を飛ばす (毎フレーム点け直さない)
    internal static bool BeforeUseTarget(ref IUsable target)
    {
        _lightAfter = _unlightAfter = false;
        if (Active.Count == 0 && !_useLit) return true;
        // ペットを連れていると、そばのペット (なでる) が本編の狙いになって装置が使えなくなる。装置の上ならペットより装置を先にする
        if (target != null && IsPet(target) && FindUse(out _, out _)) target = null;
        bool on = target == null && Environment.TickCount64 >= _useReadyAt && FindUse(out _, out _);
        if (!on)
        {
            _unlightAfter = _useLit;
            _useLit = false;
            return true;
        }
        if (_useLit) return false;
        _lightAfter = true; // 本編に一度「狙いなし」の絵へ戻させてから点ける
        return true;
    }

    internal static void BeforePetToggle(ref IUsable target, ref bool petNear)
    {
        if (Active.Count == 0 || !petNear) return;
        if (target != null && !IsPet(target)) return;
        if (!FindUse(out _, out _)) return;
        target = null;
        petNear = false;
    }

    private static bool IsPet(IUsable u)
    {
        try { return u.TryCast<PetBehaviour>() != null; }
        catch { return false; }
    }

    internal static void AfterUseTarget(UseButton b)
    {
        if (_unlightAfter)
        {
            _unlightAfter = false;
            // 本編の狙いに替わった時は本編が自分で暗幕を決めている
            if (b.currentTarget == null && b.graphic) b.graphic.material.SetFloat(PercentId, _percentBefore);
            return;
        }
        if (!_lightAfter) return;
        _lightAfter = false;
        b.SetEnabled();
        // 本編は端末を狙う時に暗幕を端末の待ち時間 (ふつう 0) にする。狙いなしのままだと 1 で、色が戻っても暗く見える
        if (b.graphic)
        {
            var mat = b.graphic.material;
            _percentBefore = mat.GetFloat(PercentId);
            mat.SetFloat(PercentId, 0f);
        }
        _useLit = true;
        _relit++;
    }

    // 使用ボタンが押された (クリックでもキーでも)。装置の上なら反対側へ飛んで本編の処理は止める
    internal static bool HandleUse(UseButton b)
    {
        if (!_useLit || !b || !b.isActiveAndEnabled || b.currentTarget != null) return false;
        if (!FindUse(out var pm, out int near)) return false;
        long now = Environment.TickCount64;
        if (now - _passedAt < PassGapMs || now < _useReadyAt) return true;
        pm.Pass(near, now);
        return true;
    }

    // 自分が乗っている装置 (いちばん近い 1 つ)。死んでいる・動けない・ベントやはしごの中なら無し
    private static bool FindUse(out PortalMaker pm, out int near)
    {
        pm = null; near = -1;
        var lp = PlayerControl.LocalPlayer;
        if (!lp || Flight.ShipSwap.Active) return false; // ポータルは元のマップに残っている
        Vector2 me = lp.GetTruePosition();
        float best = 1f;
        foreach (var p in Active)
        {
            if (!p._live) continue;
            for (int i = 0; i < 2; i++)
            {
                float dx = (me.x - p._x[i]) / UseRx, dy = (me.y - p._y[i] - PortalArt.MachineRise) / UseRy, d = dx * dx + dy * dy;
                if (d > best) continue;
                best = d; pm = p; near = i;
            }
        }
        if (pm == null) return false;
        return lp.Data != null && !lp.Data.IsDead && lp.CanMove && !lp.inVent && !lp.inMovingPlat && !lp.onLadder;
    }

    private void Pass(int near, long now)
    {
        var lp = PlayerControl.LocalPlayer;
        Vector2 me = lp.GetTruePosition();
        int to = 1 - near;
        // 化物との戦いでスケルドへ船を替えている間は、ポータルは元のマップに残っている
        if (Flight.ShipSwap.Active) { Refuse("away", near); return; }
        // 壁 (後から立った仕掛け壁・閉じた扉も) の向こうからは入れない。行き先が埋まっていれば飛ばない
        if (!CanEnter(me.x, me.y, _x[near], _y[near])) { Refuse("wall", near); return; }
        if (!FindArrival(_x[to], _y[to], out float tx, out float ty)) { Refuse($"blocked ({_arriveWhy})", near); return; }
        Warp(lp, tx, ty);
        _passedAt = now;
        _lastUse = $"pass {near}->{to} at=({tx:0.00},{ty:0.00})";
        ShowPass();
        LogPass(lp);
        PassCall.Send(PlayerId);
        StartUseCooldown(-1);
    }

    // 持ち主がどこからでも飛ぶ (原作 canPortalFromAnywhere): 足元の場所によらず行き先 k のポータルへ
    private bool GoAnywhere(int k)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!_live || !CanPortalFromAnywhere || !lp || lp.inVent || lp.inMovingPlat || lp.onLadder || Flight.ShipSwap.Active) return false;
        if (!FindArrival(_x[k], _y[k], out float tx, out float ty)) { Refuse($"blocked ({_arriveWhy})", k); return false; }
        Warp(lp, tx, ty);
        _passedAt = Environment.TickCount64;
        _lastUse = $"anywhere ->{k} at=({tx:0.00},{ty:0.00})";
        ShowPass();
        LogPass(lp);
        PassCall.Send(PlayerId);
        StartUseCooldown(k);
        return true;
    }

    // 使った後の待ち時間 (原作: 使用ボタンも「どこからでも」のボタンも同じ待ち時間になる)。押したボタン自身は能力の仕組みが始める
    private static void StartUseCooldown(int except)
    {
        long before = _useReadyAt;
        Rewind.Undo(shift => _useReadyAt = before + shift);
        _useReadyAt = Environment.TickCount64 + (long)(UseCooldown * 1000f);
        foreach (var p in Active)
        {
            if (!p.IsLocal) continue;
            for (int i = 0; i < 2; i++)
                if (i != except && p._to[i] != null && p._to[i].Button != null) p._to[i].Button.StartCooldown();
        }
    }

    private void Refuse(string why, int near)
    {
        _lastUse = $"refused {why} from={near}";
        Hearing.Self("portal_refuse", 0.5f);
        Plugin.Logger.LogInfo($"[PortalMaker] use refused: {why} from p{near}");
    }

    // 自分の足元を (tx, ty) へ移す (自分の位置は自分で動かす)
    private static void Warp(PlayerControl lp, float tx, float ty)
    {
        Vector2 me = lp.GetTruePosition();
        var root = lp.transform.position;
        Teleport.Self(FxMath.V2(tx + (root.x - me.x), ty + (root.y - me.y)));
    }

    // ベント・端末・扉・はしごの上には置かない (着いた人がそれに重なり、ベントは出入りのたびに飛ばされる)
    internal static bool NearFixture(Vector2 at) => Placement.NearFixture(at, FixtureClear);

    // 足元からポータルまでの間に、歩けない所 (壁・仕掛け壁) も船の層の当たり判定 (閉じた扉) も無いか
    private static bool CanEnter(float fx, float fy, float px, float py)
    {
        if (!LineOpen(fx, fy, px, py, false)) return false;
        float dx = px - fx, dy = py - fy, len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 0.05f) return true;
        // 線の判定は短い区間だと壁の継ぎ目を素通りするので、細い円を滑らせる
        foreach (var hit in Physics2D.CircleCastAll(FxMath.V2(fx, fy), 0.1f, FxMath.V2(dx / len, dy / len), len, 1 << ShipLayer))
            if (hit.collider && !hit.collider.isTrigger && hit.distance > TouchSlack) return false;
        return true;
    }

    // 行き先のポータルの近くで、体が収まり、ポータルから壁を越えずに届く所 (ポータルに近い順)。
    // 置いた後に仕掛け壁・瓦礫・扉などで埋まっていたら、同じ側の空いた床へずらす
    private static bool FindArrival(float mx, float my, out float ax, out float ay)
    {
        ax = mx; ay = my;
        if (!Ground.Valid) return true;
        _physicsLeft = ArrivePhysics;
        _arriveWhy = "-";
        if (Arrivable(mx, my, mx, my)) return true;
        for (int ring = 1; ring * ArriveStep <= ArriveMax; ring++)
        {
            float r = ring * ArriveStep;
            for (int k = 0; k < ArriveDirs; k++)
            {
                float cx = mx + r * DirX[k], cy = my + r * DirY[k];
                if (!Arrivable(mx, my, cx, cy)) continue;
                ax = cx; ay = cy;
                return true;
            }
            if (_physicsLeft <= 0) return false;
        }
        return false;
    }

    private static int _physicsLeft;
    private const float ArriveStep = 0.125f;
    private const int ArriveDirs = 16;
    private static readonly float[] DirX = MakeDirs(true), DirY = MakeDirs(false);

    private static float[] MakeDirs(bool cos)
    {
        var a = new float[ArriveDirs];
        for (int k = 0; k < ArriveDirs; k++) a[k] = cos ? MathF.Cos(k * MathF.PI * 2f / ArriveDirs) : MathF.Sin(k * MathF.PI * 2f / ArriveDirs);
        return a;
    }

    private static string _arriveWhy = "-"; // ポータルの真上に着けなかった理由 (断った時のログ用)

    private static bool Arrivable(float mx, float my, float cx, float cy)
    {
        bool center = cx == mx && cy == my;
        if (Ground.Solid(cx, cy) || Ground.SealedAt(cx, cy)) return No(center, "solid");
        if (Ground.Solid(cx - Body, cy) || Ground.Solid(cx + Body, cy) || Ground.Solid(cx, cy - Body) || Ground.Solid(cx, cy + Body)) return No(center, "narrow");
        // ポータルが壁に埋まっていても、その壁を抜けた先の床なら着いてよい (出た後にまた壁を越えるのはだめ)
        if (!LineOpen(mx, my, cx, cy, true)) return No(center, "line");
        // 地図に載らない物 (大きな瓦礫・閉じた扉・家具) にめり込まないか・ポータルからそこまでの間に閉じた扉が無いか
        if (_physicsLeft-- <= 0) return No(true, "budget");
        foreach (var col in Physics2D.OverlapCircleAll(FxMath.V2(cx, cy), Body, (1 << ShipLayer) | (1 << FurnitureLayer)))
            if (col && !col.isTrigger) return No(true, "overlap " + col.name);
        float dx = cx - mx, dy = cy - my, len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 0.05f) return true;
        foreach (var hit in Physics2D.CircleCastAll(FxMath.V2(mx, my), 0.1f, FxMath.V2(dx / len, dy / len), len, 1 << ShipLayer))
            if (hit.collider && !hit.collider.isTrigger && hit.distance > TouchSlack) return No(true, "cast " + hit.collider.name);
        return true;
    }

    private static bool No(bool center, string why)
    {
        if (center) _arriveWhy = why;
        return false;
    }

    // a から b まで歩ける所が続くか (1/32 刻み)。skipLead = 始めの歩けない所は数えない (壁に埋まったポータルから出る時)
    private static bool LineOpen(float ax, float ay, float bx, float by, bool skipLead)
    {
        if (!Ground.Valid) return true;
        float dx = bx - ax, dy = by - ay;
        int n = (int)(MathF.Sqrt(dx * dx + dy * dy) * 32f) + 1;
        bool lead = skipLead;
        for (int i = 0; i <= n; i++)
        {
            float t = i / (float)n;
            if (Ground.Solid(ax + dx * t, ay + dy * t))
            {
                if (!lead) return false;
            }
            else lead = false;
        }
        return !lead;
    }

    // 爆発が装置に掛かると壊れて 2 つとも閉じる (置き直せる)。地形の結果と同じ順に全員の端末へ届くので、全員が同じ所で壊す
    private void OnTerrainBroken(TerrainBrokenEvent e)
    {
        if (!_live || e.Kind != DamageKind.Explosion || e.Radius <= 0f || Flight.ShipSwap.Active) return;
        Vector2 c = e.Position;
        float r = e.Radius + PortalArt.MachineW * 0.5f;
        for (int i = 0; i < _count; i++)
        {
            float dx = _x[i] - c.x, dy = _y[i] + PortalArt.MachineRise - c.y;
            if (dx * dx + dy * dy > r * r) continue;
            Break(i, dx, dy, WreckFate.Break);
            return;
        }
    }

    // 足元 at から aim の左右 60° 以内で、maxDist までに届く装置のいちばん近い当たり (face = 当たる点・toward = 打つ面の向き)
    internal static bool HammerTarget(Vector2 at, Vector2 aim, float maxDist, out byte owner, out Vector2 face, out Vector2 toward)
    {
        owner = 0; face = toward = default;
        if (Flight.ShipSwap.Active) return false;
        float best = float.MaxValue;
        foreach (var pm in Active)
        {
            if (!pm._live) continue;
            for (int i = 0; i < pm._count; i++)
            {
                float dx = pm._x[i] - at.x, dy = pm._y[i] + PortalArt.MachineRise - at.y;
                float len = MathF.Sqrt(dx * dx + dy * dy);
                if (len < 1e-3f) continue;
                float gap = len - MachineR;
                if (gap > maxDist || gap >= best || (dx * aim.x + dy * aim.y) < 0.5f * len) continue;
                // 斜めの壁の向こうの装置は叩けない
                if (!LineOpen(at.x, at.y, at.x + dx / len * MathF.Max(0f, gap), at.y + dy / len * MathF.Max(0f, gap), false)) continue;
                best = gap;
                owner = pm.PlayerId;
                float nx = dx / len, ny = dy / len, edge = MathF.Max(0f, gap);
                face = FxMath.V2(at.x + nx * edge, at.y + ny * edge);
                toward = FxMath.V2(nx, ny);
            }
        }
        return best < float.MaxValue;
    }

    internal static void SendHammer(byte owner) => HitCall.Send(owner);

    // ホスト: 叩いた人が本当に装置のそばにいれば 1 回と数えて全員へ配る
    private void HostHit(PlayerControl sender)
    {
        if (!_live || !sender || sender.Data == null || sender.Data.IsDead || !GameClock.ShipAlive || MeetingHud.Instance) return;
        Vector2 p = sender.GetTruePosition();
        float reach = DamageProfile.Of(DamageKind.Blunt).Reach + MachineR + HammerSlack;
        float d = NearestMachine(p.x, p.y, out int k);
        if (d > reach) return;
        float dx = _x[k] - p.x, dy = _y[k] + PortalArt.MachineRise - p.y, edge = MathF.Max(0f, d - MachineR) / MathF.Max(1e-3f, d);
        if (!LineOpen(p.x, p.y, p.x + dx * edge, p.y + dy * edge, false)) return;
        // ハンマーを持っている人だけ・ハンマーの待ち時間ごとに 1 回 (続けて送られても数えない)
        if (TerrainPermits.TryUse(sender.PlayerId, TerrainUse.Hammer, 0f, host: true) != null) return;
        _hits++;
        int v = PlayerId | sender.PlayerId << 8 | _hits << 16;
        HitsCall.Send(v);
        ShowHit(sender.PlayerId, _hits);
    }

    // 全員: 叩かれた (他の人の振りはここで見せる)。3 回目で壊れる
    private void ShowHit(byte hitter, int hits, bool hammer = true, WreckFate fate = WreckFate.Break, int which = -1)
    {
        if (!_live) return;
        _hits = hits;
        var pc = GameData.Instance ? GameData.Instance.GetPlayerById(hitter) : null;
        var obj = pc != null ? pc.Object : null;
        int k = which >= 0 && which < _count ? which : 0;
        float ax = 0f, ay = 0f; // 破片が飛ぶ向き (壊した人から離れる向き)
        if (obj)
        {
            Vector2 p = obj.GetTruePosition();
            float d = NearestMachine(p.x, p.y, out k);
            if (which >= 0 && which < _count) k = which;
            ax = _x[k] - p.x; ay = _y[k] + PortalArt.MachineRise - p.y;
            var lp = PlayerControl.LocalPlayer;
            if (hammer && (!lp || lp.PlayerId != hitter) && obj.Visible)
            {
                float dx = _x[k] - p.x, dy = _y[k] + PortalArt.MachineRise - p.y, len = MathF.Max(1e-3f, MathF.Sqrt(dx * dx + dy * dy));
                float edge = MathF.Max(0f, len - MachineR);
                HammerSwing.PlayOther(FxMath.V2(p.x + dx / len * edge, p.y + dy / len * edge), FxMath.V2(dx / len, dy / len), GatlingFx.ShownColor(obj));
            }
        }
        if (hits >= HammerHits) { Break(k, ax, ay, fate); return; }
        PortalArt.Crack(_art[k]);
    }

    private float NearestMachine(float px, float py, out int which)
    {
        which = 0;
        float best = float.MaxValue;
        for (int i = 0; i < _count; i++)
        {
            float dx = _x[i] - px, dy = _y[i] + PortalArt.MachineRise - py, d = MathF.Sqrt(dx * dx + dy * dy);
            if (d < best) { best = d; which = i; }
        }
        return best;
    }

    // hit = 壊された方の装置・(ax, ay) = 破片が飛ぶ向き。もう片方は、つながりが切れた反動で自分から弾ける
    private void Break(int hit, float ax, float ay, WreckFate fate)
    {
        _hits = 0;
        for (int i = 0; i < 2; i++) { PortalArt.Break(_art[i], i == hit ? fate : WreckFate.Break, i == hit ? ax : 0f, i == hit ? ay : 0f); _art[i] = null; }
        if (_live) PortalLinks.HostSet(PlayerId, false, 0f, 0f, 0f, 0f);
        _live = _linked = false;
        _count = 0;
        DropBodies();
    }

    // 誰かが倒された: 窓に倒れた直後の死体を映さないよう、絵の側で死体を拾い直す
    private void OnMurdered(PlayerMurderedEvent e) => PortalArt.WatchBodies();

    internal string Describe()
    {
        var sb = new System.Text.StringBuilder($"count={_count} live={_live} lit={_useLit} relit={_relit} last={_lastUse}");
        for (int i = 0; i < _count; i++) sb.Append($" p{i}=({_x[i]:0.00},{_y[i]:0.00})");
        return sb.ToString();
    }

    // テスト用: 自分の端末で (x, y) に置いた扱いにして全員へ配る
    internal bool PlaceForTest(float x, float y)
    {
        if (!TryAdd(x, y)) return false;
        MarkCall.Send(FxMath.V2(x, y));
        return true;
    }

    // テスト用: 自分の足元を装置 i の上 (置いた所) へ移す
    internal bool GoForTest(int i)
    {
        var lp = PlayerControl.LocalPlayer;
        if (!lp || i < 0 || i >= _count) return false;
        Warp(lp, _x[i], _y[i]);
        return true;
    }
}

[HarmonyPatch(typeof(UseButton), nameof(UseButton.SetTarget))]
internal static class PortalUseTargetPatch
{
    public static bool Prefix(ref IUsable target) => PortalMaker.BeforeUseTarget(ref target);
    public static void Postfix(UseButton __instance) => PortalMaker.AfterUseTarget(__instance);
}

[HarmonyPatch(typeof(UseButton), nameof(UseButton.DoClick))]
internal static class PortalUseClickPatch
{
    public static bool Prefix(UseButton __instance) => !PortalMaker.HandleUse(__instance);
}

// ペットを連れていると、本編はそばのペットを狙って使用ボタンをペットのボタンに替える。
// 自分が装置の上にいる間はペットを狙わせない (使用ボタンのまま装置を使える)
[HarmonyPatch(typeof(HudManager), nameof(HudManager.ToggleUseAndPetButton))]
internal static class PortalPetTogglePatch
{
    // 引数: 狙い・ペットを連れているか・ペットがそばにいるか (ゲームの記録で確かめた並び)
    public static void Prefix(ref IUsable __0, ref bool __2) => PortalMaker.BeforePetToggle(ref __0, ref __2);
}
