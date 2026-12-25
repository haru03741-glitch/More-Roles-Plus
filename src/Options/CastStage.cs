using System;
using System.Collections.Generic;
using MoreRolesPlus.Commands;
using MoreRolesPlus.Roles;
using MoreRolesPlus.UI;
using TMPro;
using UnityEngine;

namespace MoreRolesPlus.Options;

// 「配役」の頁の上の段: 今の設定で 1 回配ってみた結果を、役職の色のクルーを並べて見せる。
// 本番と同じ配り方 (AssignPlan) を手元で何度も回し、最後の 1 回を並べ、役職ごとの実際に出る割合も出す
// (出現率が同じでも、人数や一緒に出ない組で実際に出る割合は変わる)。部屋の人には何も送らない。
internal sealed class CastStage
{
    public const float H = 1.62f;
    internal const int Standing = 5;           // CrewArt の立っているポーズ
    private const int Runs = 600;              // 試す回数 (割合の誤差は 2% ほど)
    private const int MaxSeats = 16;           // 並べる人数の上限 (それより多い分は数だけ)
    private const float SettleSeconds = 0.35f; // 値を変えてから配り直すまで (つまみを引いている間は回さない)
    private const float HeadH = 0.36f;
    private static readonly Color SubText = new(0.78f, 0.8f, 0.86f, 1f);
    private static readonly Color Back = new(0.075f, 0.08f, 0.1f, 1f), Floor = new(0.13f, 0.14f, 0.17f, 1f);
    private static readonly Color CrewColor = new(0.55f, 0.85f, 1f), ImpostorColor = new(1f, 0.35f, 0.35f);

    private readonly float _w;
    private int _players;                      // 0 = まだ決めていない (今の部屋の人数)
    private bool _picked;                      // 人数を手で選んだ (選ぶまでは部屋の人数に合わせる)
    private AssignPlan.SimResult _res;
    private Text _error;
    private int _runs = Runs;
    private Holder _holder;
    private float _dealAt = -1f;               // この時刻に配り直す (負 = 予定なし)

    public Action<Registry.Section> OnPick;    // 並んだ人を押した
    public Action OnDealt;                     // 配り直した (割合が変わった)

    public CastStage(float width) { _w = width; }

    public Widget Build()
    {
        if (_res == null) Run();
        return _holder = new Holder(new Vector2(_w, H), View(true));
    }

    public void Forget()
    {
        _holder = null;
        _res = null;
        _dealAt = -1f;
    }

    // 値が変わった: 少し待ってから配り直す
    public void Touch() => _dealAt = Time.unscaledTime + SettleSeconds;

    public void Tick()
    {
        if (_dealAt < 0f || Time.unscaledTime < _dealAt) return;
        _dealAt = -1f;
        if (_holder?.Screen != null && _holder.Screen.Alive) Deal();
    }

    public void Deal()
    {
        Run();
        if (_holder?.Screen != null && _holder.Screen.Alive) _holder.Screen.Set(View(true));
        OnDealt?.Invoke();
    }

    public void Step(int d)
    {
        _picked = true;
        _players = Math.Clamp(_players + d, 4, Crowded.MaxPlayers);
        Deal();
    }

    private void Run()
    {
        if (!_picked) _players = TeamSizes.PlayerCount() is var now && now >= 4 ? now : 10; // 人が集まる前は 10 人で試す
        _runs = Runs;
        _res = InfoCommands.RunSim(ref _players, ref _runs, out _, out _, out _error);
    }

    // その役職が 1 人以上出た試合の割合 (0〜100)。試せない時と役職でない物は負
    public int PercentOf(Assignable a)
    {
        if (_res == null || a == null) return -1;
        if (a is RoleBase r)
        {
            int i = Registry.Roles.IndexOf(r);
            return i < 0 || r.AssignedOnDeath ? -1 : (int)Math.Round(100.0 * _res.RoleRuns[i] / _runs);
        }
        return -1;
    }

    private Widget View(bool animate)
    {
        var stage = new Layers(_w, H);
        stage.Add(new Plate(new Spacer(0f, 0f)) { Width = _w, Padding = new Vector2(0f, H / 2f), Radius = 0.1f, Color = Back }, 0f, 0f);
        stage.Add(new Label(new Text("CastStage.Title"), 1.45f) { Bold = true, NoWrap = true }, 0.14f, 0.09f);
        const float btn = 0.28f;
        var tools = new Stack(true,
            new Button("-", () => Step(-1), 1.3f) { Size = new Vector2(btn, btn), Padding = Vector2.zero, Repeat = 0.15f },
            new Label(new Text("RoleDictionary.Players").With("n", _players), 1.35f) { Bold = true, Width = 0.62f, NoWrap = true, TextAlign = TextAlignmentOptions.Center },
            new Button("+", () => Step(1), 1.3f) { Size = new Vector2(btn, btn), Padding = Vector2.zero, Repeat = 0.15f },
            new Spacer(0.06f, 0.1f),
            new Button(new Label(new Text("CastStage.Again"), 1.25f) { Bold = true, NoWrap = true, TextAlign = TextAlignmentOptions.Center }, Deal)
                { Size = new Vector2(0f, btn), Padding = new Vector2(0.12f, 0.02f), Color = new Color(0.55f, 0.9f, 0.6f) }) { Gap = 0.05f };
        stage.Add(tools, 0.12f, 0.06f, true);
        if (_res == null)
        {
            stage.Add(new Label(_error, 1.4f) { Color = SubText, Width = _w - 0.4f, TextAlign = TextAlignmentOptions.Center }, 0.2f, 0.75f);
            return stage;
        }

        var seats = Seats();
        int shown = Math.Min(seats.Count, MaxSeats), rows = shown > 8 ? 2 : 1, perRow = (shown + rows - 1) / rows;
        float area = H - HeadH - 0.06f, rowH = area / rows, cellW = Math.Min((_w - 0.2f) / perRow, 1.15f);
        for (int i = 0; i < shown; i++)
        {
            int row = i / perRow, inRow = Math.Min(perRow, shown - row * perRow);
            float x = (_w - inRow * cellW) / 2f + (i % perRow) * cellW;
            stage.Add(new SeatView(seats[i], new Vector2(cellW, rowH), rows == 1 ? 0.62f : 0.36f, animate ? i * 0.03f : -1f, OnPick), x, HeadH + row * rowH);
        }
        if (seats.Count > shown)
            stage.Add(new Label(new Text("CastStage.More").With("n", seats.Count - shown), 1.1f) { Color = SubText, NoWrap = true }, 2.6f, 0.13f);
        return stage;
    }

    // ---- 並べる人 ----

    private struct Seat
    {
        public Registry.Section Sec;
        public string Name, Addons;
        public Color Color;
        public int Side;
    }

    // 最後に試した 1 回の配役を、インポスター → マッドメイト → 第三陣営 → クルー の順に
    private List<Seat> Seats()
    {
        var list = new List<Seat>();
        for (int i = 0; i < _res.Players; i++)
        {
            var pick = _res.Example?.Find(p => p.PlayerId == i);
            var seat = new Seat { Addons = "" };
            if (pick != null && pick.RoleIndex >= 0)
            {
                var r = Registry.Roles[pick.RoleIndex];
                var team = pick.Madden ? Team.Madmate : r.Team;
                seat.Sec = RoleBrowser.Find(r.Id);
                seat.Name = r.Name;
                seat.Color = RoleDisplay.ParseColor(r.Color);
                seat.Side = team switch { Team.Impostor => 0, Team.Madmate => 1, Team.Neutral => 2, _ => 3 };
            }
            else
            {
                bool imp = _res.ExampleImpostor[i];
                seat.Name = InfoCommands.TeamName(imp ? Team.Impostor : Team.Crew);
                seat.Color = imp ? ImpostorColor : CrewColor;
                seat.Side = imp ? 0 : 3;
            }
            if (pick != null)
                foreach (int ad in pick.Addons) seat.Addons += (seat.Addons.Length > 0 ? " " : "") + "+" + Registry.Addons[ad].ColoredName;
            list.Add(seat);
        }
        // 同じ陣営の中は配った順のまま (List.Sort は順を保たない)
        var sorted = new List<Seat>();
        for (int side = 0; side < 4; side++)
            foreach (var s in list) if (s.Side == side) sorted.Add(s);
        return sorted;
    }

    // 1 人分: 役職の色のクルーと名前。押すとその役職の設定へ・当てるとアドオンも分かる
    private sealed class SeatView : Widget
    {
        private readonly Seat _s;
        private readonly Vector2 _size;
        private readonly float _crewH, _delay;
        private readonly Action<Registry.Section> _pick;

        public SeatView(Seat s, Vector2 size, float crewH, float delay, Action<Registry.Section> pick)
        {
            _s = s;
            _size = size;
            _crewH = crewH;
            _delay = delay;
            _pick = pick;
        }

        public override GameObject Build(Transform parent, BuildCtx ctx, float maxWidth, out Vector2 size)
        {
            size = _size;
            var go = Node("Seat", parent, ctx.Layer);
            const float nameH = 0.17f;
            float feet = -_size.y / 2f + nameH + 0.02f;
            // 足元の影
            var shade = Node(UiScreen.BackName, go.transform, ctx.Layer).AddComponent<SpriteRenderer>();
            shade.sprite = UiAssets.Circle;
            shade.color = Floor;
            shade.transform.localScale = new Vector3(_crewH * 0.95f, _crewH * 0.22f, 1f);
            shade.transform.localPosition = new Vector3(0f, feet + _crewH * 0.05f, 0f);

            var body = Node("Body", go.transform, ctx.Layer);
            body.transform.localPosition = new Vector3(0f, feet + _crewH / 2f, -0.02f);
            var pose = CrewArt.Pose(Standing);
            var mat = pose ? CrewArt.Material(_s.Color) : null;
            Widget art = mat ? new Picture(pose, _crewH, _crewH) { Fit = true, Material = mat }
                : _s.Sec != null && RoleArt.Of(_s.Sec.Role) is { } icon && icon ? new Picture(icon, _crewH, _crewH) { Fit = true } : null;
            art?.Build(body.transform, ctx, _crewH, out _);

            string mark = _s.Addons.Length > 0 ? "<color=#C79BFF>+</color>" : "";
            var name = new Label(_s.Name + mark, 1.05f) { Bold = true, NoWrap = true, Width = _size.x - 0.04f, MinFontSize = 0.6f, TextAlign = TextAlignmentOptions.Center, Color = Color.Lerp(_s.Color, Color.white, 0.2f) };
            name.Build(go.transform, ctx, _size.x, out _).transform.localPosition = new Vector3(0f, -_size.y / 2f + nameH / 2f, -0.02f);

            var hit = new HitArea(new Vector2(_size.x, _size.y), () => { if (_s.Sec != null) { Tooltip.Hide(); _pick?.Invoke(_s.Sec); } })
            {
                OnHover = () =>
                {
                    if (!body) return;
                    UiFx.Pop(body.transform, 0.12f);
                    if (_s.Addons.Length > 0) Tooltip.Show(name.Built ? name.Built.transform : go.transform, $"{_s.Name}  {_s.Addons}");
                },
                OnUnhover = Tooltip.Hide,
            };
            hit.Build(go.transform, ctx, _size.x, out _).transform.localPosition = new Vector3(0f, 0f, -0.05f);

            // 1 人ずつ上から降りて立つ
            if (_delay >= 0f)
            {
                var home = body.transform.localPosition;
                float total = _delay + 0.16f, delay = _delay;
                var bt = body.transform;
                UiFx.Play(bt, UiFx.ChannelMove, total, p =>
                {
                    float q = Math.Clamp((p * total - delay) / 0.16f, 0f, 1f);
                    float s = q <= 0f ? 0f : 1f;
                    bt.localScale = new Vector3(s, s, 1f);
                    bt.localPosition = new Vector3(home.x, home.y + 0.22f * (1f - q * q), home.z);
                });
            }
            return go;
        }
    }

    // 試験用
    internal string Dump()
    {
        if (_res == null) return $"stage error={_error}";
        var sb = new System.Text.StringBuilder($"stage players={_players} runs={_runs} seats:");
        foreach (var s in Seats()) sb.Append(' ').Append(s.Sec?.Role?.Id ?? "-");
        return sb.ToString();
    }
}
