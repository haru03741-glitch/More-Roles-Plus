using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using MoreRolesPlus.Flight;
using MoreRolesPlus.Native;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MoreRolesPlus.Menu;

// 試合のリプレイ。試合中は全員の位置・生死・ベントの中か・会議中かを 0.2 秒ごとに控え、キル・通報・追放を出来事として控える
// (この端末に見えていた物を手元に控えるだけで、通信はしない)。位置の列は C++ の部品が持つ (match_replay.cpp)。
// 化物との戦いで船を替えている間は、替えた船の上の位置をそのまま控え (舞台 1)、3D の戦いの様子 (耐久・残り時間・操縦席・船と化物の位置) も一緒に残す。
// 試合が終わったら前の試合として残し、終わりの画面の「リプレイ」かロビーの /replay で、地図の上に全員を動かして見せる。
// 再生・止める・最初へ・10 秒戻す/進める・速さ (×1〜×8)・逆向き・つまみで好きな時刻へ。キーは Space = 再生/止める・← → = 5 秒。
// 地図の絵は試合の始めに本編の地図 (MapPrefab の Background) を写し取っておく (船が消えた後も見せるため)
internal static unsafe class MatchReplay
{
    private const float SampleEvery = 0.2f;

    internal const byte FDead = 1, FVent = 2, FGone = 4, FVoted = 8; // 会議で投票を済ませた

    internal enum EvKind : byte { Kill, Meeting, Exile, Votes, Fight, Seat, FightEnd }

    internal sealed class Ev
    {
        public float T;
        public EvKind Kind;
        public byte A = 255, B = 255; // キル = 倒した人・倒された人 / 会議 = 開いた人・通報された死体 (255 = 緊急ボタン) / 追放 = 追放された人
                                     // 戦い = 化物になった人 / 操縦席 = 着いた人・離れた人 / 戦いの終わり = 化物になった人・理由 (Battle.EndReason)
        public byte Stage; // どの船の上か
        public Vector2 Where;
        public List<(byte Voter, byte Target)> Votes; // 投票の結果 (Votes の時だけ・A = 追放された人)
        public bool Tie;
    }

    internal sealed class Chat
    {
        public float T;
        public byte Who;
        public string Text;
    }

    internal sealed class Player
    {
        public byte Id;
        public string Name;
        public int ColorId;
        public Color Color;
        public string HatId = "", VisorId = "", SkinId = "", PetId = "";
        public string Role;   // 試合の終わりの役職 (色付き)
        public bool Won;
    }

    // 地図の絵 1 枚。地図の中の座標 = 世界の座標 * K
    internal sealed class Sheet
    {
        public Sprite Art;
        public string Name;  // MOD の中の絵 (見る時に読む)。本編の地図は試合の間に写すので null
        public float Ppu;
        public Rect Rect;    // 絵が覆う範囲 (地図の中の座標)
        public Vector2 K = Vector2.one;
        public Color Color = Color.white;
        public bool Painted;
    }

    // 人が歩いた船。0 = 試合の船・1 = 化物との戦いの間だけ替えた船
    internal sealed class Board
    {
        public int MapId = -1;
        public bool Sky;     // 飛行船アサナシオス号 (本編の船の絵は使わず、絵だけの船を組む)
        public Vector3 ShipPos, ShipScale = Vector3.one;
        public readonly List<Sheet> Sheets = new();
    }

    // 3D の戦いのある時刻の様子 (並びは match_replay.cpp の mrp_mr_fight_add と同じ)
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal struct Fight
    {
        public float Hull, HullMax, Monster, MonsterMax, Left, Seat, Abyss, Marks;
        public Vector3 Ship, Beast;
        public float ShipYaw, BeastYaw;
        public const int KnowsShip = 1, KnowsBeast = 2, Hiding = 4;
        public readonly bool Has(int mark) => ((int)Marks & mark) != 0;
    }

    internal sealed class Record
    {
        public readonly List<Player> Players = new();
        public readonly Dictionary<byte, int> Index = new();
        public readonly List<Ev> Events = new();
        public readonly List<Chat> Chats = new();
        public readonly Board[] Boards = { new(), null };
        public float Start;
        public string Winners;
        public int CamMask = -1;
        public Vector2 BodyOffset = new(0f, 0.45f); // 体の絵の中心 - 足元 (GetTruePosition)
        public float BodyHeight = 0.9f;             // 体の絵の高さ (世界の単位)
        public int Count;                           // 控えの数
        private void* _track = MrpNative.MrNew();

        public float Duration => MrpNative.MrDuration(_track);

        public void Add(float t, int stage, bool meeting, int gates, float[] xy, byte[] f, int n)
        {
            fixed (float* p = xy) fixed (byte* q = f) Count = MrpNative.MrAdd(_track, t, stage, meeting ? 1 : 0, gates, n, p, q);
        }

        public void Add(float t, Fight f) => MrpNative.MrFightAdd(_track, t, (float*)&f);

        public bool FightAt(float t, out Fight f)
        {
            Fight v = default;
            bool on = MrpNative.MrFightAt(_track, t, (float*)&v) != 0;
            f = v;
            return on;
        }

        // 時刻 t の姿を s へ
        public bool At(float t, Shot s)
        {
            int n = Players.Count;
            if (s.F.Length < n) { s.F = new byte[n]; s.Xyv = new float[n * 4]; }
            int* head = stackalloc int[4];
            int ok;
            fixed (float* p = s.Xyv) fixed (byte* q = s.F) ok = MrpNative.MrAt(_track, t, n, p, q, head);
            if (ok == 0) return false;
            s.Stage = head[0];
            s.Meeting = head[1] != 0;
            s.Gates = head[2];
            return true;
        }

        public void FlagsAt(float t, byte[] f)
        {
            fixed (byte* q = f) MrpNative.MrFlags(_track, t, f.Length, q);
        }

        public float MeetEnd(float from) => MrpNative.MrMeetEnd(_track, from);

        public bool Area(int stage, out Rect area)
        {
            float* v = stackalloc float[4];
            bool any = MrpNative.MrArea(_track, stage, v) != 0;
            area = any ? Rect.MinMaxRect(v[0], v[1], v[2], v[3]) : default;
            return any;
        }

        // 倒れてから会議が始まるまで、その船の床に残っているか
        public bool Lies(Ev kill, float t, int stage)
        {
            if (kill.Stage != stage) return false;
            foreach (var m in Events)
            {
                if (m.T > t) break;
                if (m.Kind == EvKind.Meeting && m.T >= kill.T) return false;
            }
            return true;
        }

        public void Free()
        {
            foreach (var b in Boards)
                if (b != null)
                    foreach (var s in b.Sheets)
                    {
                        if (!s.Art) continue;
                        if (s.Art.texture) Object.Destroy(s.Art.texture);
                        Object.Destroy(s.Art);
                        s.Art = null;
                    }
            if (_track != null) MrpNative.MrFree(_track);
            _track = null; // 部品は null を受けると「控えなし」を返す
        }
    }

    // ある時刻の全員の姿 (見る側が 1 つ持って使い回す)
    internal sealed class Shot
    {
        public float[] Xyv = Array.Empty<float>(); // 人ごとの x, y, 速さ x, 速さ y
        public byte[] F = Array.Empty<byte>();
        public int Stage, Gates;
        public bool Meeting;
    }

    private static Record _rec;
    private static float _nextSample;
    // 前の控え (船を替える間と、いなくなった人は、最後にいた所に留める)
    private static float[] _xy = new float[32];
    private static byte[] _f = new byte[16];
    private static int _stage;
    private static float _settled; // 替えた船に全員が移り終えたのを見た時刻 (0 = まだ)
    private static bool _fight;
    private static int _seat, _abyss;

    internal static Record Last { get; private set; }

    // ── 記録 ──

    internal static void Begin()
    {
        var ship = ShipStatus.Instance;
        var data = GameData.Instance;
        _rec?.Free();
        _rec = null;
        if (!ship || !data) return;
        var r = new Record { Start = Time.time };
        _stage = 0;
        _settled = 0f;
        _fight = false;
        _seat = -1;
        Array.Clear(_xy);
        AddPlayers(r, data);
        try { CaptureStage(ship, r); }
        catch (Exception e) { Plugin.Logger.LogWarning($"replay stage: {e.Message}"); }
        try { CaptureMap(ship, r.Boards[0]); }
        catch (Exception e) { Plugin.Logger.LogWarning($"replay map: {e.Message}"); }
        _rec = r;
        _nextSample = 0f;
        Sample(true);
    }

    // 始めにいた人と、途中から入った人 (前の控えでは「いない」になる)
    private static void AddPlayers(Record r, GameData data)
    {
        foreach (var p in data.AllPlayers)
        {
            if (p == null || r.Index.ContainsKey(p.PlayerId)) continue;
            int color = p.DefaultOutfit != null ? p.DefaultOutfit.ColorId : 0;
            r.Index[p.PlayerId] = r.Players.Count;
            r.Players.Add(new Player
            {
                Id = p.PlayerId,
                Name = p.DefaultOutfit != null ? p.DefaultOutfit.PlayerName : p.PlayerName,
                ColorId = color,
                HatId = p.DefaultOutfit?.HatId ?? "",
                VisorId = p.DefaultOutfit?.VisorId ?? "",
                SkinId = p.DefaultOutfit?.SkinId ?? "",
                PetId = p.DefaultOutfit?.PetId ?? "",
                Color = color >= 0 && color < Palette.PlayerColors.Length ? (Color)Palette.PlayerColors[color] : Color.white,
            });
        }
    }

    private static void CaptureBoard(ShipStatus ship, Board b, int map)
    {
        b.MapId = map;
        b.ShipPos = ship.transform.position;
        b.ShipScale = ship.transform.localScale;
    }

    // 本物の船で見せるための控え: どの船か・船の根の置き方 (左右反転)・カメラに映す層・体の絵の大きさと足元からのずれ・歩きのアニメ
    internal static AnimationClip RunClip, IdleClip, GhostClip;

    private static void CaptureStage(ShipStatus ship, Record r)
    {
        CaptureBoard(ship, r.Boards[0], GameOptionsManager.Instance?.CurrentGameOptions != null ? GameOptionsManager.Instance.CurrentGameOptions.MapId : -1);
        r.Boards[0].Sky = Maps.Athanasios.On;
        var cam = Camera.main;
        if (cam) r.CamMask = cam.cullingMask;
        var lp = PlayerControl.LocalPlayer;
        var body = lp && lp.cosmetics && lp.cosmetics.currentBodySprite != null ? lp.cosmetics.currentBodySprite.BodySprite : null;
        if (body && body.sprite)
        {
            var b = body.bounds;
            r.BodyOffset = (Vector2)b.center - lp.GetTruePosition();
            r.BodyHeight = Mathf.Max(0.3f, b.size.y);
        }
        var g = lp && lp.MyPhysics && lp.MyPhysics.Animations != null ? lp.MyPhysics.Animations.group : null;
        if (g != null)
        {
            if (g.RunAnim) RunClip = g.RunAnim;
            if (g.IdleAnim) IdleClip = g.IdleAnim;
            if (g.GhostIdleAnim) GhostClip = g.GhostIdleAnim;
            Plugin.Logger.LogInfo($"[replay] body anim on body={(g.SpriteAnimator && body && g.SpriteAnimator.gameObject == body.gameObject)} offset={r.BodyOffset} h={r.BodyHeight:0.00} map={r.Boards[0].MapId} sky={r.Boards[0].Sky} mask={r.CamMask}");
        }
        if (GameManager.Instance && GameManager.Instance.deadBodyPrefab != null && GameManager.Instance.deadBodyPrefab.Length > 0)
            BodyPrefab = GameManager.Instance.deadBodyPrefab[0];
    }

    internal static DeadBody BodyPrefab;

    private static void CaptureMap(ShipStatus ship, Board board)
    {
        if (board.Sky)
        {
            var all = new List<(string Art, float Ppu, float X, float Y)>();
            Maps.SkyMap.Sheets(all);
            foreach (var (art, ppu, x, y) in all) board.Sheets.Add(new Sheet { Name = art, Ppu = ppu, Rect = new Rect(x, y, 0f, 0f) });
            return;
        }
        var prefab = ship.MapPrefab;
        if (!prefab) return;
        var bg = prefab.transform.Find("Background");
        var sr = bg ? bg.GetComponent<SpriteRenderer>() : null;
        if (!sr || !sr.sprite) return;
        var parent = prefab.HerePoint ? prefab.HerePoint.transform.parent : prefab.transform;
        var s = sr.sprite;
        var b = s.bounds;
        var toParent = parent.worldToLocalMatrix * bg.localToWorldMatrix;
        Vector3 c0 = toParent.MultiplyPoint3x4(b.min), c1 = toParent.MultiplyPoint3x4(b.max);
        float scale = ship.MapScale > 0f ? ship.MapScale : 1f;
        var sheet = new Sheet { Color = sr.color, K = new Vector2(Mathf.Sign(ship.transform.localScale.x) / scale, 1f / scale) };
        sheet.Rect = Rect.MinMaxRect(Math.Min(c0.x, c1.x), Math.Min(c0.y, c1.y), Math.Max(c0.x, c1.x), Math.Max(c0.y, c1.y));
        sheet.Art = Copy(s); // 本編の地図の資源は船と一緒に片付けられることがあるので、自前の絵へ写す
        if (sheet.Art) board.Sheets.Add(sheet);
    }

    // 絵の中身を読める自前の絵へ写す
    private static Sprite Copy(Sprite s)
    {
        var tex = s.texture;
        var tr = s.textureRect;
        var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
        var prev = RenderTexture.active;
        try
        {
            if (!TexCopy.Blit(tex, rt)) return null;
            RenderTexture.active = rt;
            int w = Mathf.Max(1, (int)tr.width), h = Mathf.Max(1, (int)tr.height);
            var copy = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            copy.ReadPixels(new Rect(tr.x, tr.y, w, h), 0, 0);
            copy.Apply(false, false);
            var made = Sprite.Create(copy, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
            made.hideFlags = HideFlags.HideAndDontSave;
            return made;
        }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
        }
    }

    // 本編の地図の絵は部屋の形 (赤) だけで、色と縁は材質が付ける。見る時に 1 回だけ、部屋の塗りと縁の色に描き直す
    internal static void Paint(Record r)
    {
        foreach (var b in r.Boards)
            if (b != null)
                foreach (var s in b.Sheets) Paint(s);
    }

    private static void Paint(Sheet s)
    {
        if (s.Painted) return;
        s.Painted = true;
        if (!s.Art && s.Name != null)
        {
            var src = Roles.ButtonIcons.Decode("MapArt", s.Name, s.Ppu, Vector2.zero, pack: true);
            if (!src) return;
            s.Art = Copy(src);
            s.Rect = new Rect(s.Rect.x, s.Rect.y, src.texture.width / s.Ppu, src.texture.height / s.Ppu);
            Object.Destroy(src.texture);
            Object.Destroy(src);
        }
        var tex = s.Art ? s.Art.texture : null;
        if (!tex) return;
        var px = tex.GetRawTextureData(); // RGBA32
        MrpNative.MrPaint((byte*)Il2Array.Data(px), tex.width, tex.height);
        tex.LoadRawTextureData(Il2Array.Data(px), px.Length);
        tex.Apply(false, false);
        s.Color = Color.white;
    }

    // 今いる船 (0 = 試合の船・1 = 替えた船)。替えている途中と戻った直後は -1 (人の位置がまだ揃っていない)
    private static int StageNow(Record r, float now)
    {
        if (!ShipSwap.Active) { _settled = 0f; return now < ShipSwap.SettleAt ? -1 : 0; }
        if (!ShipSwap.Settled) return -1;
        if (_settled == 0f)
        {
            _settled = now;
            if (r.Boards[1] == null)
            {
                var b = r.Boards[1] = new Board();
                try
                {
                    CaptureBoard(ShipStatus.Instance, b, 0);
                    CaptureMap(ShipStatus.Instance, b);
                }
                catch (Exception e) { Plugin.Logger.LogWarning($"replay battle ship: {e.Message}"); }
            }
        }
        return now - _settled < SettleSec ? -1 : 1;
    }

    private const float SettleSec = 0.6f;

    private static void Sample(bool force)
    {
        var r = _rec;
        if (r == null) return;
        float now = Time.time;
        if (!force && now < _nextSample) return;
        _nextSample = now + SampleEvery;
        var data = GameData.Instance;
        if (data && data.AllPlayers.Count > r.Players.Count) AddPlayers(r, data);
        int n = r.Players.Count;
        if (_f.Length < n) { Array.Resize(ref _f, n + 8); Array.Resize(ref _xy, _f.Length * 2); }
        int stage = StageNow(r, now);
        bool hold = stage < 0 && r.Count > 0;
        if (stage >= 0) _stage = stage;
        var hud = MeetingHud.Instance;
        for (int i = 0; i < n; i++) _f[i] = FGone;
        if (data)
            foreach (var info in data.AllPlayers)
            {
                if (info == null || info.Disconnected || !r.Index.TryGetValue(info.PlayerId, out int i)) continue;
                var pc = info.Object;
                if (!pc) continue;
                if (!hold)
                {
                    // マップの外の空間 (会場) の中の人は、つながる入り口の部屋に置く (地図の外へ出さない)
                    if (!Roles.Annex.MapPoint(info.PlayerId, out var pos)) pos = pc.GetTruePosition();
                    _xy[i * 2] = pos.x;
                    _xy[i * 2 + 1] = pos.y;
                }
                byte f = 0;
                if (info.IsDead) f |= FDead;
                if (pc.inVent) f |= FVent;
                if (hud)
                {
                    try { if (hud.DidVote(info.PlayerId)) f |= FVoted; } catch { }
                }
                _f[i] = f;
            }
        float t = now - r.Start;
        r.Add(t, _stage, hud || ExileController.Instance, r.Boards[0].Sky ? Maps.SkyGates.Shuts : 0, _xy, _f, n);
        SampleFight(r, t);
    }

    // 3D の戦い。どの端末も、ホストが配った耐久と操縦者の状態を受けているので、3D に入っていない人の記録にも残る
    private static void SampleFight(Record r, float t)
    {
        bool on = Battle.Active;
        if (!on && !_fight) return;
        if (on && !_fight)
        {
            _abyss = Battle.AbyssId;
            _seat = -1;
            Note(r, t, EvKind.Fight, (byte)_abyss);
        }
        int seat = on ? Battle.SeatPid : -1;
        if (seat != _seat && on)
        {
            // 席を譲った時は、着いた人だけを出す
            if (seat >= 0) Note(r, t, EvKind.Seat, (byte)seat, 1);
            else Note(r, t, EvKind.Seat, (byte)_seat, 0);
        }
        _seat = seat;
        _fight = on;
        if (!on)
        {
            Note(r, t, EvKind.FightEnd, (byte)_abyss, Enum.TryParse<Battle.EndReason>(Battle.LastEnd, out var why) ? (byte)why : (byte)Battle.EndReason.Aborted);
            return;
        }
        var f = new Fight
        {
            Hull = Battle.HullHp, HullMax = Battle.MaxHp(0), Monster = Battle.MonsterHp, MonsterMax = Battle.MaxHp(1),
            Left = Battle.Left, Seat = seat, Abyss = _abyss,
        };
        int marks = Hide.Hidden ? Fight.Hiding : 0;
        if (Where(seat, out f.Ship, out f.ShipYaw)) marks |= Fight.KnowsShip;
        else if (Hide.ShipPose(out var sp, out _, out var sq, out _)) { f.Ship = sp; f.ShipYaw = Yaw(sq); marks |= Fight.KnowsShip; }
        if (Where(_abyss, out f.Beast, out f.BeastYaw)) marks |= Fight.KnowsBeast;
        f.Marks = marks;
        r.Add(t, f);
    }

    private static void Note(Record r, float t, EvKind kind, byte a, byte b = 255) => r.Events.Add(new Ev { T = t, Kind = kind, A = a, B = b, Stage = (byte)_stage });

    // 3D の中のその人の船 (化物) の位置と向き
    private static bool Where(int pid, out Vector3 at, out float yaw)
    {
        at = default;
        yaw = 0f;
        if (pid < 0) return false;
        var lp = PlayerControl.LocalPlayer;
        if (lp && lp.PlayerId == pid)
        {
            if (!Arena.Active) return false;
            at = Arena.LocalShipPos;
            var f = Arena.LocalShipForward;
            yaw = MathF.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            return true;
        }
        if (!FlightWire.PilotPos(pid, out at, out var q)) return false;
        yaw = Yaw(q);
        return true;
    }

    private static float Yaw(Quaternion q) => MathF.Atan2(2f * (q.x * q.z + q.w * q.y), 1f - 2f * (q.x * q.x + q.y * q.y)) * Mathf.Rad2Deg;

    internal static void OnKill(PlayerControl killer, PlayerControl target)
    {
        var r = _rec;
        if (r == null || !target) return;
        bool self = !killer || killer.PlayerId == target.PlayerId;
        var where = target.GetTruePosition();
        // 船を替えている途中 (Sample と同じ) は、最後にいた所で倒れたことにする
        if (StageNow(r, Time.time) < 0 && r.Index.TryGetValue(target.PlayerId, out int at)) where = new Vector2(_xy[at * 2], _xy[at * 2 + 1]);
        else if (Roles.Annex.MapPointAt(where, out var mapAt)) where = mapAt; // マップの外の空間 (会場) で倒れた人は、つながる入り口の部屋に
        r.Events.Add(new Ev { T = Time.time - r.Start, Kind = EvKind.Kill, A = self ? (byte)255 : killer.PlayerId, B = target.PlayerId, Where = where, Stage = (byte)_stage });
    }

    internal static void OnMeeting(PlayerControl reporter, NetworkedPlayerInfo body)
    {
        var r = _rec;
        if (r == null || !reporter) return;
        r.Events.Add(new Ev { T = Time.time - r.Start, Kind = EvKind.Meeting, A = reporter.PlayerId, B = body != null ? body.PlayerId : (byte)255 });
    }

    internal static void OnExiled(PlayerControl p)
    {
        var r = _rec;
        if (r == null || !p || !MeetingHud.Instance && !ExileController.Instance) return;
        r.Events.Add(new Ev { T = Time.time - r.Start, Kind = EvKind.Exile, A = p.PlayerId });
    }

    internal static void OnVotes(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<MeetingHud.VoterState> states, NetworkedPlayerInfo exiled, bool tie)
    {
        var r = _rec;
        if (r == null) return;
        var list = new List<(byte, byte)>();
        if (states != null)
            foreach (var v in states) list.Add((v.VoterId, v.VotedForId));
        Sample(true);
        r.Events.Add(new Ev { T = Time.time - r.Start, Kind = EvKind.Votes, A = exiled != null ? exiled.PlayerId : (byte)255, Votes = list, Tie = tie });
    }

    internal static void OnChat(PlayerControl who, string text)
    {
        var r = _rec;
        if (r == null || !who || string.IsNullOrEmpty(text)) return;
        if (r.Chats.Count >= 2000) return;
        r.Chats.Add(new Chat { T = Time.time - r.Start, Who = who.PlayerId, Text = text });
    }

    // 試合の終わり (役職がまだ残っている間)。役職と勝ち負けを付けて前の試合として残す
    internal static void NoteResult(byte pid, string role, bool won)
    {
        var r = _rec;
        if (r == null || !r.Index.TryGetValue(pid, out int i)) return;
        r.Players[i].Role = role;
        r.Players[i].Won = won;
    }

    internal static void Finish(string winners)
    {
        var r = _rec;
        if (r == null) return;
        Sample(true);
        r.Winners = winners;
        _rec = null;
        if (r.Count < 2) { r.Free(); return; }
        Last?.Free();
        Last = r;
        Plugin.Logger.LogInfo($"[replay] saved {r.Players.Count} players, {r.Count} samples, {r.Events.Count} events, {r.Duration:0.0}s, maps={r.Boards[0].Sheets.Count}+{(r.Boards[1] != null ? r.Boards[1].Sheets.Count : 0)}");
    }

    internal static void Tick()
    {
        if (_rec != null)
        {
            if (!ShipStatus.Instance) { if (!AmongUsClient.Instance || AmongUsClient.Instance.GameState != InnerNet.InnerNetClient.GameStates.Ended) { _rec.Free(); _rec = null; } }
            else Sample(false);
        }
        ReplayView.Tick();
        ReplayStage.Tick();
    }

    // チャットの /replay
    internal static string Command(string _)
    {
        if (ShipStatus.Instance && AmongUsClient.Instance && AmongUsClient.Instance.GameState == InnerNet.InnerNetClient.GameStates.Started)
            return new Text("Replay.NotNow");
        if (Last == null) return new Text("Replay.None");
        return ReplayStage.Open() || ReplayView.Open() ? new Text("Replay.Opened") : new Text("Replay.None");
    }

    // 終わりの画面の右上に「リプレイ」のボタンを置く
    internal static void EndButton(EndGameManager egm)
    {
        if (Last == null || !egm) return;
        var cam = Camera.main;
        if (!cam) return;
        float h = cam.orthographicSize, w = h * cam.aspect;
        var c = cam.transform.position;
        var node = new GameObject("MrpReplayButton") { layer = 5 };
        node.transform.SetParent(egm.transform, false);
        node.transform.position = new Vector3(c.x + w - 1.1f, c.y + h - 1.05f, -20f);
        var screen = new UiScreen(node.transform) { BaseOrder = 200 };
        screen.Set(new Button(new Label(new Text("Replay.Button"), 1.8f) { TextAlign = TextAlignmentOptions.Center, Bold = true }, () => { if (!ReplayStage.Open()) ReplayView.Open(); })
        {
            Size = new Vector2(1.9f, 0.5f),
        });
    }
}

// 試合の始め (イントロの後) から記録する
[HarmonyPatch(typeof(HudManager), nameof(HudManager.OnGameStart))]
internal static class MatchReplayStartPatch
{
    public static void Postfix()
    {
        try { MatchReplay.Begin(); }
        catch (Exception e) { Plugin.Logger.LogError($"replay start: {e}"); }
    }
}

[HarmonyPatch(typeof(MeetingHud), nameof(MeetingHud.VotingComplete))]
internal static class MatchReplayVotesPatch
{
    public static void Postfix([HarmonyArgument(0)] Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<MeetingHud.VoterState> states,
        [HarmonyArgument(1)] NetworkedPlayerInfo exiled, [HarmonyArgument(2)] bool tie)
    {
        try { MatchReplay.OnVotes(states, exiled, tie); }
        catch (Exception e) { Plugin.Logger.LogError($"replay votes: {e}"); }
    }
}

[HarmonyPatch(typeof(ChatController), nameof(ChatController.AddChat))]
internal static class MatchReplayChatPatch
{
    public static void Postfix([HarmonyArgument(0)] PlayerControl sourcePlayer, [HarmonyArgument(1)] string chatText)
    {
        try { MatchReplay.OnChat(sourcePlayer, chatText); }
        catch (Exception e) { Plugin.Logger.LogError($"replay chat: {e}"); }
    }
}

[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.StartMeeting))]
internal static class MatchReplayMeetingPatch
{
    public static void Prefix(PlayerControl __instance, [HarmonyArgument(0)] NetworkedPlayerInfo target)
    {
        try { MatchReplay.OnMeeting(__instance, target); }
        catch (Exception e) { Plugin.Logger.LogError($"replay meeting: {e}"); }
    }
}

// 2 つの見せ方 (船の上・地図の上) で同じ言葉にする所
internal static class ReplayText
{
    internal static string Clock(float s)
    {
        int v = Mathf.Max(0, Mathf.FloorToInt(s));
        return $"{v / 60}:{v % 60:00}";
    }

    internal static string Name(MatchReplay.Record r, int id)
    {
        if (id is < 0 or >= 255 || r == null || !r.Index.TryGetValue((byte)id, out int i)) return "?";
        var p = r.Players[i];
        return $"<color=#{ColorUtility.ToHtmlStringRGB(Lift(p.Color))}>{p.Name}</color>";
    }

    // 暗い色の名前を黒い地の上でも読めるように明るくする
    private static Color Lift(Color c)
    {
        float light = c.r * 0.3f + c.g * 0.59f + c.b * 0.11f; // 目に見える明るさ (青は値が大きくても暗い)
        return light < 0.35f ? Color.Lerp(c, Color.white, 0.45f) : c;
    }

    internal static string Describe(MatchReplay.Record r, MatchReplay.Ev e)
    {
        string a = Name(r, e.A), b = Name(r, e.B);
        return e.Kind switch
        {
            MatchReplay.EvKind.Kill when e.A == 255 => new Text("Replay.EvDied").With("victim", b),
            MatchReplay.EvKind.Kill => new Text("Replay.EvKill").With("killer", a).With("victim", b),
            MatchReplay.EvKind.Meeting when e.B == 255 => new Text("Replay.EvButton").With("who", a),
            MatchReplay.EvKind.Meeting => new Text("Replay.EvReport").With("who", a).With("victim", b),
            MatchReplay.EvKind.Votes when e.A == 255 => new Text(e.Tie ? "Replay.EvTie" : "Replay.EvNoExile"),
            MatchReplay.EvKind.Votes => new Text("Replay.EvVotedOut").With("who", a),
            MatchReplay.EvKind.Fight => new Text("Replay.EvFight").With("who", a),
            MatchReplay.EvKind.Seat => new Text(e.B != 0 ? "Replay.EvSeat" : "Replay.EvSeatLeft").With("who", a),
            MatchReplay.EvKind.FightEnd => new Text((Battle.EndReason)e.B switch
            {
                Battle.EndReason.MonsterDown => "Replay.EvRepelled",
                Battle.EndReason.Timeout or Battle.EndReason.HullDestroyed => "Replay.EvFightLost",
                _ => "Replay.EvFightOver",
            }),
            _ => new Text("Replay.EvExile").With("who", a),
        };
    }
}

// 地図の上に記録を動かして見せる窓
internal static class ReplayView
{
    private const float MapW = 6.6f, MapH = 3.75f, SideW = 2.85f, Dot = 0.2f;
    private static readonly float[] Speeds = { 1f, 2f, 4f, 8f };

    private static MatchReplay.Record _r;
    private static float _t;
    private static bool _playing, _reverse;
    private static int _speed;

    private static Transform _canvas;
    // 地図 1 枚の置き方: 世界の座標 * K * Fit + At = 窓の中の座標
    private struct Place { public int Stage; public Rect World; public Vector2 K, At; public float Fit; public GameObject Art; }
    private static readonly List<Place> _places = new();
    private static readonly MatchReplay.Shot _shot = new();
    private static Transform[] _dots;
    private static SpriteRenderer[][] _dotSr;
    private static TextMeshPro[] _names;
    private static Transform[] _bodies;
    private static Slider _slider;
    private static TextMeshPro _time, _log, _playLabel, _speedLabel, _dirLabel, _status;
    private static string _logShown;

    private static bool IsOpen => UiWindow.Current != null && UiWindow.Current.Root && UiWindow.Current.Root.name == "MrpWindow_Replay";

    internal static bool Open()
    {
        var r = MatchReplay.Last;
        if (r == null) return false;
        var w = UiWindow.Open("Replay", new Vector2(10f, 5.7f), () => { _canvas = null; _r = null; });
        if (w == null) return false;
        _r = r;
        try { MatchReplay.Paint(r); }
        catch (Exception e) { Plugin.Logger.LogWarning($"replay paint: {e.Message}"); }
        _t = 0f;
        _playing = true;
        _reverse = false;
        _speed = 0;
        Build();
        return true;
    }

    private static void Build()
    {
        var w = UiWindow.Current;
        var r = _r;
        if (w == null || r == null) return;
        _logShown = null;
        var title = new Label(new Text("Replay.Title"), 2.2f) { MenuFont = true, Bold = true };
        var status = new Label("", 1.3f) { Width = 5.5f, TextAlign = TextAlignmentOptions.Right };
        var log = new Label("", 1.05f) { Width = SideW, TextAlign = TextAlignmentOptions.TopLeft };
        var canvas = new Canvas();
        _slider = new Slider(9.3f, 0f, v => { if (_r != null) { _t = v * _r.Duration; ShowFrame(); } return v; });
        var time = new Label("", 1.3f) { Width = 1.45f, TextAlign = TextAlignmentOptions.Right };
        var play = new Label("", 1.25f) { TextAlign = TextAlignmentOptions.Center, Width = 0.8f };
        var speed = new Label("", 1.25f) { TextAlign = TextAlignmentOptions.Center, Width = 0.8f };
        var dir = new Label("", 1.25f) { TextAlign = TextAlignmentOptions.Center, Width = 0.8f };
        Button B(Widget content, Action a, float wd = 0.92f) => new(content, a) { Size = new Vector2(wd, 0.42f), Padding = new Vector2(0.04f, 0.04f) };
        Label L(string key) => new(new Text(key), 1.25f) { TextAlign = TextAlignmentOptions.Center, Width = 0.84f, MinFontSize = 0.9f };

        var col = new Stack(false) { Gap = 0.08f, Width = 9.6f };
        col.Add(new Stack(true, title, new Spacer(0.3f, 0.1f), status) { Gap = 0.1f });
        col.Add(new Stack(true, canvas, new Box(log) { Size = new Vector2(SideW + 0.15f, MapH), Padding = new Vector2(0.07f, 0.07f) }) { Gap = 0.12f });
        col.Add(_slider);
        col.Add(new Stack(true,
            B(L("Replay.First"), () => { _t = 0f; ShowFrame(); }),
            B(L("Replay.PrevEvent"), () => JumpEvent(-1)),
            B(L("Replay.Back10"), () => Seek(-10f)),
            B(play, () => { if (_t >= _r.Duration && !_reverse) _t = 0f; _playing = !_playing; ShowFrame(); }),
            B(L("Replay.Fwd10"), () => Seek(10f)),
            B(L("Replay.NextEvent"), () => JumpEvent(1)),
            B(speed, () => { _speed = (_speed + 1) % Speeds.Length; ShowFrame(); }),
            B(dir, () => { _reverse = !_reverse; _playing = true; ShowFrame(); }),
            time) { Gap = 0.06f });
        w.Body.Set(col);
        _time = time.Built;
        _log = log.Built;
        _playLabel = play.Built;
        _speedLabel = speed.Built;
        _dirLabel = dir.Built;
        _status = status.Built;
        if (_log) _log.rectTransform.sizeDelta = new Vector2(SideW, MapH - 0.2f);
        ShowFrame();
    }

    private static void Seek(float dt)
    {
        if (_r == null) return;
        _t = Mathf.Clamp(_t + dt, 0f, _r.Duration);
        ShowFrame();
    }

    private static void JumpEvent(int dir)
    {
        if (_r == null) return;
        var evs = _r.Events;
        if (dir > 0)
        {
            foreach (var e in evs) if (e.T > _t + 0.6f) { _t = Mathf.Max(0f, e.T - 1.5f); ShowFrame(); return; }
            _t = _r.Duration;
        }
        else
        {
            for (int i = evs.Count - 1; i >= 0; i--) if (evs[i].T - 1.5f < _t - 0.6f) { _t = Mathf.Max(0f, evs[i].T - 1.5f); ShowFrame(); return; }
            _t = 0f;
        }
        ShowFrame();
    }

    internal static void Tick()
    {
        if (_r == null) return;
        if (!IsOpen || !_canvas) { _r = null; _canvas = null; return; }
        if (Input.GetKeyDown(KeyCode.Space)) _playing = !_playing;
        if (Input.GetKeyDown(KeyCode.LeftArrow)) _t -= 5f;
        if (Input.GetKeyDown(KeyCode.RightArrow)) _t += 5f;
        if (_playing) _t += Time.deltaTime * Speeds[_speed] * (_reverse ? -1f : 1f);
        if (_t >= _r.Duration && !_reverse) { _t = _r.Duration; _playing = false; }
        if (_t <= 0f && _reverse) { _t = 0f; _playing = false; }
        _t = Mathf.Clamp(_t, 0f, _r.Duration);
        ShowFrame();
    }

    private static void ShowFrame()
    {
        var r = _r;
        if (r == null || !_canvas) return;
        float t = _t;
        if (!r.At(t, _shot)) return;
        int stage = _shot.Stage;
        foreach (var p in _places) if (p.Art && p.Art.activeSelf != (p.Stage == stage)) p.Art.SetActive(p.Stage == stage);
        for (int i = 0; i < r.Players.Count; i++)
        {
            var dot = _dots[i];
            if (!dot) continue;
            byte f = _shot.F[i];
            bool gone = (f & MatchReplay.FGone) != 0;
            dot.gameObject.SetActive(!gone);
            if (gone) continue;
            var at = Put(stage, _shot.Xyv[i * 4], _shot.Xyv[i * 4 + 1]);
            dot.localPosition = new Vector3(at.x, at.y, -0.05f - i * 0.001f);
            bool dead = (f & MatchReplay.FDead) != 0, vent = (f & MatchReplay.FVent) != 0;
            float a = dead ? 0.35f : vent ? 0.55f : 1f;
            foreach (var sr in _dotSr[i]) { var c = sr.color; c.a = a; sr.color = c; }
            if (_names[i]) _names[i].alpha = dead ? 0.45f : 1f;
        }

        // 死体: キルから次の会議まで
        var sb = new StringBuilder();
        int shownLines = 0;
        for (int i = 0; i < _bodies.Length; i++) if (_bodies[i]) _bodies[i].gameObject.SetActive(false);
        var lines = new List<string>();
        foreach (var e in r.Events)
        {
            if (e.T > t) break;
            lines.Add($"<color=#BBBBBB>{ReplayText.Clock(e.T)}</color> {ReplayText.Describe(r, e)}");
            if (e.Kind != MatchReplay.EvKind.Kill || !r.Index.TryGetValue(e.B, out int bi) || !_bodies[bi]) continue;
            if (!r.Lies(e, t, stage)) continue;
            _bodies[bi].gameObject.SetActive(true);
            var at = Put(stage, e.Where.x, e.Where.y);
            _bodies[bi].localPosition = new Vector3(at.x, at.y, -0.03f);
        }
        for (int i = Mathf.Max(0, lines.Count - 13); i < lines.Count; i++) { sb.Append(lines[i]).Append('\n'); shownLines++; }
        if (shownLines == 0) sb.Append(new Text("Replay.NoEvents").ToString());
        string log = sb.ToString();
        if (_log && log != _logShown) { _log.text = log; _logShown = log; }

        if (_time) _time.text = $"{ReplayText.Clock(t)} / {ReplayText.Clock(r.Duration)}";
        if (_playLabel) _playLabel.text = _playing ? new Text("Replay.Pause") : new Text("Replay.Play");
        if (_speedLabel) _speedLabel.text = $"×{Speeds[_speed]:0}";
        if (_dirLabel) _dirLabel.text = _reverse ? new Text("Replay.Backward") : new Text("Replay.Forward");
        if (_status) _status.text = _shot.Meeting ? new Text("Replay.InMeeting").ToString() : r.FightAt(t, out _) ? new Text("Replay.Fight").ToString() : "";
        _slider?.Show(r.Duration > 0f ? t / r.Duration : 0f);
    }

    // 世界の点 → 窓の中の点。階ごとに地図が分かれている船では、その点を含む (無ければ一番近い) 地図の上へ
    private static Vector2 Put(int stage, float x, float y)
    {
        int best = -1;
        float near = float.MaxValue;
        for (int i = 0; i < _places.Count; i++)
        {
            var p = _places[i];
            if (p.Stage != stage) continue;
            float dx = Math.Max(0f, Math.Max(p.World.xMin - x, x - p.World.xMax)), dy = Math.Max(0f, Math.Max(p.World.yMin - y, y - p.World.yMax));
            float d = dx * dx + dy * dy;
            if (d < near) { near = d; best = i; }
        }
        if (best < 0) return Vector2.zero;
        var q = _places[best];
        return new Vector2(x * q.K.x * q.Fit + q.At.x, y * q.K.y * q.Fit + q.At.y);
    }

    // 地図と人の印
    private sealed class Canvas : Widget
    {
        public override GameObject Build(Transform parent, BuildCtx ctx, float maxWidth, out Vector2 size)
        {
            var r = _r;
            var go = Node("ReplayCanvas", parent, ctx.Layer);
            size = new Vector2(MapW, MapH);
            _canvas = go.transform;

            // 下敷き
            var back = Node("Back", go.transform, ctx.Layer).AddComponent<SpriteRenderer>();
            back.sprite = UiAssets.Blank;
            back.color = new Color(0.05f, 0.06f, 0.09f, 1f);
            var bb = UiAssets.Blank ? UiAssets.Blank.bounds.size : Vector3.one;
            back.transform.localScale = new Vector3(MapW / bb.x, MapH / bb.y, 1f);

            _places.Clear();
            for (int s = 0; s < r.Boards.Length; s++) if (r.Boards[s] != null) Lay(r, s, go.transform, ctx);

            // 死体の印 (×)
            int n = r.Players.Count;
            _bodies = new Transform[n];
            var bodies = Node("Bodies", go.transform, ctx.Layer);
            for (int i = 0; i < n; i++)
            {
                var x = new Label("×", 2.4f) { Color = new Color(1f, 0.25f, 0.25f, 1f), Bold = true, TextAlign = TextAlignmentOptions.Center, NoWrap = true }
                    .Build(bodies.transform, ctx, 1f, out _);
                x.SetActive(false);
                _bodies[i] = x.transform;
            }

            // 人の印 = 色の丸 (黒い縁) と名前
            _dots = new Transform[n];
            _dotSr = new SpriteRenderer[n][];
            _names = new TextMeshPro[n];
            var dots = Node("Dots", go.transform, ctx.Layer);
            var circle = UiAssets.Circle;
            for (int i = 0; i < n; i++)
            {
                var p = r.Players[i];
                var d = Node("P" + p.Id, dots.transform, ctx.Layer).transform;
                var rim = Slider.Disc(d, "Rim", circle, Dot, Color.black, ctx.Layer);
                var face = Slider.Disc(rim.transform, "Face", circle, 0.78f, p.Color, ctx.Layer);
                var nameLabel = new Label(p.Name, 0.9f) { Color = Color.white, NoWrap = true, TextAlign = TextAlignmentOptions.Center, Outline = 0.2f };
                var ng = nameLabel.Build(d, ctx, 2f, out _);
                ng.transform.localPosition = new Vector3(0f, Dot * 0.9f, -0.02f);
                if (nameLabel.Built) { nameLabel.Built.outlineWidth = 0.25f; nameLabel.Built.outlineColor = Color.black; }
                _dots[i] = d;
                _dotSr[i] = new[] { rim, face };
                _names[i] = nameLabel.Built;
            }
            return go;
        }

        // 1 つの船の地図を並べる。階の分かれた船は、上の階 (町と温泉) を左・下の階を右・客室層をその間の下に置く
        private static void Lay(MatchReplay.Record r, int stage, Transform parent, BuildCtx ctx)
        {
            var board = r.Boards[stage];
            var sheets = board.Sheets.FindAll(s => s.Art);
            if (sheets.Count == 0)
            {
                // 絵が無ければ記録した位置の広がり
                if (!r.Area(stage, out var all)) all = new Rect(-1f, -1f, 2f, 2f);
                Add(stage, null, new Rect(all.x - 1f, all.y - 1f, all.width + 2f, all.height + 2f), Vector2.one, new Rect(0f, 0f, MapW, MapH), parent, ctx);
                return;
            }
            if (!board.Sky || sheets.Count < 4)
            {
                foreach (var s in sheets) Add(stage, s, s.Rect, s.K, new Rect(0f, 0f, MapW, MapH), parent, ctx);
                return;
            }
            Rect a = sheets[0].Rect, b = sheets[1].Rect;
            var upper = Rect.MinMaxRect(Math.Min(a.xMin, b.xMin), Math.Min(a.yMin, b.yMin), Math.Max(a.xMax, b.xMax), Math.Max(a.yMax, b.yMax));
            const float Half = MapW / 2f, Low = 1.1f;
            var left = new Rect(-Half / 2f, Low / 2f, Half, MapH - Low);
            Add(stage, sheets[0], upper, Vector2.one, left, parent, ctx);
            Add(stage, sheets[1], upper, Vector2.one, left, parent, ctx);
            Add(stage, sheets[2], sheets[2].Rect, Vector2.one, new Rect(Half / 2f, Low / 2f, Half, MapH - Low), parent, ctx);
            Add(stage, sheets[3], sheets[3].Rect, Vector2.one, new Rect(0f, (Low - MapH) / 2f, MapW, Low), parent, ctx);
        }

        // area (地図の中の座標) が box (x, y = 真ん中) に収まる大きさで、地図 1 枚を置く
        private static void Add(int stage, MatchReplay.Sheet s, Rect area, Vector2 k, Rect box, Transform parent, BuildCtx ctx)
        {
            float fit = Math.Min((box.width - 0.1f) / area.width, (box.height - 0.1f) / area.height);
            var at = new Vector2(box.x - area.center.x * fit, box.y - area.center.y * fit);
            var own = s != null ? s.Rect : area;
            float x0 = own.xMin / k.x, x1 = own.xMax / k.x;
            var p = new Place { Stage = stage, K = k, Fit = fit, At = at, World = Rect.MinMaxRect(Math.Min(x0, x1), own.yMin / k.y, Math.Max(x0, x1), own.yMax / k.y) };
            if (s != null)
            {
                var map = Node("Map", parent, ctx.Layer).AddComponent<SpriteRenderer>();
                map.sprite = s.Art;
                map.color = s.Color;
                var ms = s.Art.bounds.size;
                map.transform.localScale = new Vector3(own.width * fit / ms.x, own.height * fit / ms.y, 1f);
                map.transform.localPosition = new Vector3(own.center.x * fit + at.x, own.center.y * fit + at.y, -0.01f);
                p.Art = map.gameObject;
            }
            _places.Add(p);
        }
    }
}
