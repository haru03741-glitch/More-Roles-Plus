# 役職・設定の足し方

## AI の利用について

More Roles Plus の開発では AI をどんどん使うことを推奨しています。目標は楽しいものを作ることなので、そのための道具は問いません。

ただし、ライセンスには気をつけてください。More Roles Plus は GPL-3.0 で配布しているので、AI が書いたコードでも、次のものが混ざっていないかを送る前に確かめてください。

- プロプライエタリなコード (公開されていても、再利用を許可していないものを含みます)
- AGPL のコード
- そのほか、GPL-3.0 と合わないライセンスのコードや、ライセンスが分からないコード

AI に既存のコードを参考にさせたり移植させたりした時は、元のリポジトリとライセンスを自分で確かめ、下の「他の mod から移植する時」のとおりに出どころを書いてください。

## 役職を 1 つ足す

`src/Roles/` の下 (クルーなら `Crew/`、インポスターなら `Impostor/`、第三陣営なら `Neutral/`) に、`RoleBase` を継承したクラスのファイルを 1 つ置きます。
登録の作業は要りません。起動時にクラスが見つかり、次のものが付きます。

- ゲーム設定の画面の「役職」タブに、その役職の行 (「人数」「出現率」) と、名前を押すと開く細かい設定
- 下に書いた `static readonly` の設定項目の行
- 試合開始時の割り当て (ホストが同じ陣営の人から選んで全員に配る)
- イントロの役職名と説明、自分の名前の上の役職名、タスク欄の先頭の説明
- 会議の名札の役職名 (自分の分。設定で、死んだ後は全員分・インポスター同士の分も)

```csharp
using MoreRolesPlus.Options;

namespace MoreRolesPlus.Roles.Crew;

public sealed class Lighter : RoleBase
{
    public override Team Team => Team.Crew;          // Crew / Impostor / Neutral
    public override string Color => "#EEE5BE";       // 役職の色
    public override Text Name => new("Lighter.Name");     // 文は Resources/Lang の表に書く (下の「画面に出す文」)
    public override Text Blurb => new("Lighter.Blurb");

    // 設定項目 (全員共通の値なので static readonly)。設定画面に宣言の順で並ぶ
    public static readonly FloatOpt VisionMultiplier = new("Lighter.VisionMultiplier", 1.5f, 1f, 3f, 0.25f, "x");

    // 試合中の処理
    public override void ModifyVision(ref float radius) => radius *= VisionMultiplier;
}
```

見本は `src/Roles/Crew/Lighter.cs`、第三陣営は `src/Roles/Neutral/Jester.cs` (追放されたら一人勝ち)・`src/Roles/Neutral/Survivor.cs` (生きていれば一緒に勝つ) です。

### 役職クラスで書けるもの

| 書くもの | 意味 |
|---|---|
| `Team` | 陣営。割り当てる相手と、設定画面でどの陣営の見出しの下に並ぶかが決まる |
| `Color` | 役職の色 (`"#RRGGBB"`) |
| `Name` / `Blurb` | 役職名とイントロの一行説明。`new("クラス名.Name")` のように文の鍵で書く |
| `Description` | タスク欄の先頭に出す説明 (既定は `Blurb`) |
| `Reading` | 名前の読み (ひらがな)。名前に漢字がある時に書くと、設定画面の検索でかなでも見つかる |
| `IsKiller` | 第三陣営でキルする役職なら `true` (下の「第三陣営の勝ち方」) |
| `CanKill` | インポスター以外でキルボタンを使えるか (既定は `IsKiller` と同じ。クルーの役職でキルさせる時も `true`) |
| `BaseRole` | 本編のどの役職の上に乗るか (既定はクルー / インポスター。ベントを使うなら `RoleTypes.Engineer` など) |
| `MaxCount` | 設定画面の「人数」の上限 (既定 15) |
| `Id` | 保存と同期に使う名前 (既定はクラス名。変えると保存済みの設定値が引き継がれない) |

値を返す問い合わせは、次のメソッドを上書きして書きます。

| メソッド | 呼ばれる時 |
|---|---|
| `OnAssigned()` | 役職が割り当てられた直後 (全員の端末) |
| `AlsoWins(GameResult result)` | 誰かの勝ちで試合が終わる時に、自分も一緒に勝つなら `true` を返す (ホストの端末) |
| `ModifyVision(ref float radius)` | 視界の広さを計算する時 |
| `ModifyKillCooldown(ref float seconds)` | キルの待ち時間を決める時 (自分の端末と、キルの依頼を確かめるホストの端末。設定値だけから決める) |
| `OnFixedUpdate()` | 本編の FixedUpdate ごと (全員の端末・1 回の間隔は `Time.fixedDeltaTime`)。`[LocalOnly]` を付けると持ち主の端末だけ、`[HostOnly]` を付けるとホストの端末だけで呼ばれる。会議中も死んだ後も呼ばれる |
| `NameMark(PlayerControl seen)` | 自分の画面で、`seen` の名前のすぐ後ろに足す文字を返す (`null` で何も足さない)。試合中の名前と会議の名札の両方に出る。持ち主の端末で 0.25 秒ごとに呼ばれ、文字が変わった時だけ書き直す |

`OnFixedUpdate` と `NameMark` は上書きした役職の分だけ呼ばれるので、書いていない役職が重くなることはありません。`OnFixedUpdate` の中で毎回 `Vector2` の計算や `Mathf` を使うとゴミが出て重くなるので、要る時だけにしてください。

```csharp
// 印を付けた相手の名前の後ろに ★ を出す
public override string NameMark(PlayerControl seen) => seen.PlayerId == _marked ? "<color=#FF4040>★</color>" : null;
```

### 試合で起きた事に反応する

引数がイベント 1 つのメソッドを書くと、その役職が付いている間呼ばれます (名前は自由・`private` でよい)。どれも全員の端末で起きます。

```csharp
// 自分が追放されたら一人勝ち (道化)
[OnlyMine]
private void OnExiled(PlayerExiledEvent e) => GameEnd.Win(this);
```

| イベント | 起きる時 |
|---|---|
| `PlayerMurderedEvent` | 誰かが倒された (`Killer` / `Target`) |
| `PlayerExiledEvent` | 会議で追放された (`Player`) |
| `MeetingStartEvent` | 会議が始まった |
| `MeetingEndEvent` | 会議が終わって歩けるようになった (`Exiled` = 追放された人、いなければ `null`) |
| `GameEndEvent` | 試合が終わった (`Result`) |
| `MeetingCalledEvent` | 死体の通報か緊急ボタンで会議が呼ばれた (`Reporter` = 呼んだ人 / `Body` = 通報された人、緊急ボタンなら `null`)。会議の画面が出る前 |
| `TaskCompletedEvent` | 誰かがタスクを 1 つ終えた (`Player` / `TaskId`) |
| `VentEnteredEvent` / `VentExitedEvent` | 誰かがベントに入った / 出た (`Player` / `VentId`) |

- `[OnlyMine]`: 自分についての出来事の時だけ (倒されたのが自分・追放されたのが自分・会議を呼んだのが自分・タスクを終えたのが自分・ベントに出入りしたのが自分)
- `[LocalOnly]`: 役職の持ち主の端末でだけ (画面の表示など)
- `[HostOnly]`: ホストの端末でだけ (判定など)
- `[Priority(n)]`: 同じイベントの中で先に呼ぶ (大きいほど先)

役職が外れる時 (試合の終わり・配り直し) に、購読は自動で外れます。役職の中で作った GameObject は `Lifespan.Bind(obj)` に渡しておくと一緒に消え、後片付けの処理は `Lifespan.OnRelease(() => ...)` に書けます。
役職の外から試合中だけ受けたい時は `Events<MeetingStartEvent>.Subscribe(e => ..., RoleState.Match)` と書けます。

インスタンスは試合ごと・プレイヤーごとに作られます。`Player` / `PlayerId` / `IsLocal` で持ち主が分かり、残り回数のような状態は普通のフィールドに置けます。
ほかの役職の情報は `RoleState.Of(player)` (その人の役職、無ければ `null`) と `RoleState.Local` (自分の役職) で引けます。

### 第三陣営の勝ち方

第三陣営 (`Team.Neutral`) の役職が誰かに付いている試合では、勝ち負けを More Roles Plus が決めます (いない試合は本編のまま)。

- **一人勝ち**: 条件を満たした時に `GameEnd.Win(this)` を呼ぶと、その人だけの勝ちで試合が終わります。呼んで効くのはホストの端末だけなので、全員の端末で起きるイベントからそのまま呼んで構いません。
- **相乗り**: `AlsoWins` で `true` を返すと、誰が勝った時でも一緒に勝ちます (`result.Team` に勝った陣営、`result.Role` に勝った役職)。
- **キル役** (`IsKiller => true`): 生きている間は、インポスターの人数勝ちもクルーの全滅勝ちも起きません。インポスターが全滅し、キル役が 1 種類だけ残り、ほかの生存者がその人数以下になった時 (1 人なら最後の 1 対 1) に、その役職の全員の勝ちになります。
- 第三陣営のタスクは偽のタスクで、クルーのタスク勝利には数えません。

インポスター以外のキル (`CanKill => true`) は本編のキルボタンをそのまま使います。押すとホストに依頼が届き、ホストが生存・距離・待ち時間を確かめてから全員の画面で倒します。

足りないイベントが要る時は `src/Roles/Events/RoleEvents.cs` にイベントの型と、本編側から `Events<型>.Run(...)` を呼ぶパッチを足します。値を返す問い合わせなら `RoleBase` に仮想メソッドを足し、パッチを `src/Roles/RoleHooks.cs` に書きます。

## 設定項目の種類

| 型 | 書き方 | 値 |
|---|---|---|
| `BoolOpt` | `new("鍵", true)` | `bool` |
| `IntOpt` | `new("鍵", 既定, 最小, 最大, 刻み = 1, "単位")` | `int` |
| `FloatOpt` | `new("鍵", 既定, 最小, 最大, 刻み, "単位")` | `float` |
| `ChoiceOpt` | `new("鍵", 既定の番号, new Text("鍵A"), new Text("鍵B"))` | 選ばれた番号 |

どれもそのまま値として使えます (`if (CanVent)` / `radius *= VisionMultiplier`)。
番号を振る必要はありません。保存と同期の名前は「役職の Id.フィールド名」で付きます。画面に出る名前の鍵も同じ形 (`Lighter.VisionMultiplier`) にそろえてください。

## 役職以外の設定を足す

`static class` に `[Settings]` を付けると、その中の設定項目が並びます。`Tab.General` なら「MRP 全般」タブに見出し付きで、`Tab.Crew` / `Tab.Impostor` / `Tab.Neutral` なら「役職」タブのその陣営の見出しのすぐ下に並びます。

```csharp
[Settings(Tab.General, "RoleSettings.Title")]
public static class RoleSettings
{
    public static readonly BoolOpt Enabled = new("RoleSettings.Enabled", true);
}
```

## 画面に出す文

画面に出す文はコードに直接書かず、`Resources/Lang/Japanese.dat` と `Resources/Lang/English.dat` に「鍵: 文」で書きます。コードは鍵だけを持ちます。

```
# ── ライター (Lighter) ──
Lighter.Name: ライター
Lighter.Blurb: 広い視界で船を見張ろう
Lighter.VisionMultiplier: 視界の倍率
```

- 鍵は「クラス名.メンバー名」(`Lighter.Name`・`Lighter.VisionMultiplier`)。メソッドの中の文は「クラス名.英語の要約」(`HostActions.MeetingCalled`)。
- **新しい鍵は 2 つのファイルの両方に、同じ鍵で足します**。片方に無い鍵は英語の文が出て、両方に無い鍵は画面に鍵がそのまま出ます。
- 名前や数字を入れる所は `{name}` のように書き、コードで `new Text("AfkGuard.IsAFK").With("name", name)` と値を渡します。値に `Text` を渡すと、その時の言語の文になります。
- 本編から取った名前など、表を通さずにそのまま出す文は `Text.Raw(文字列)`。
- 改行は `\n`。
- 遊ぶ人はゲームのフォルダの `MRP_Language/` にある同じ形のファイルで、どの文でも書き換えられます (本編の文は `Vanilla/` の中)。鍵を変えると、その文を書き換えていた人の書き換えが効かなくなるので、一度出した鍵は変えないでください。

## 設定値の保存と同期

- ホストが設定画面を閉じた時に、値を `BepInEx-MRP/config/MoreRolesPlus.options.txt` へ保存し、全員へ送ります。
- 部屋に入ってきた人には、版の確認が済んだ時点でホストが値を送ります。
- 全員が同じ版の More Roles Plus を入れていないと、ホストは試合を始められません (入っていない人・版が違う人の名前がチャットに出ます)。

## 端末どうしで情報を送る

役職や機能のクラスに `RemoteCall<T>` を `static readonly` で置けば使えます。起動時に集めて名前順に番号を振るので、番号表を書き換える必要はありません。

```csharp
private static readonly RemoteCall<byte> Mark = new("MyRole.Mark", Route.HostToAll,
    (w, playerId) => w.Write(playerId),   // 書き方
    r => r.ReadByte(),                     // 読み方
    (sender, playerId) => { /* 受け取った端末でする事 */ });

Mark.Send(target.PlayerId);   // 送る (自分の端末では実行されないので、手元に効かせる処理は送る側で呼ぶ)
```

- 名前は `役職Id.何をするか` のように、ほかと重ならないものにしてください。
- `Route` は誰から誰へ送るものか: `HostToAll` (ホストから客へ・ほかから来た物は捨てる) / `ToHost` (ホストへの依頼・ホスト自身が送るとその場で実行) / `Anyone`。
- 続けて送る物は `using (Remote.Batch()) { A.Send(..); B.Send(..); }` で 1 通にまとまり、順番どおりに届きます。
- 1 通は数百バイトまでに収めてください (公式サーバーでも遊べるように)。

## 試す

開発者登録で次のコマンドが使えます。

- `giverole <役職Id> [番号]`: その人 (省略で自分) にその役職を付けて全員に配る。ホストかフリープレイで (例: `giverole Sheriff`)
- `forcewin <crew|imp|役職Id>` / `winner`: その勝ちで試合を終わらせる / 最後の結果を見る
- `endcheck [番号...]`: 今の生き残りで勝者が決まるかを見るだけ (番号の人をキル役として数える)
- `roles`: 登録された役職・今の割り当て・自分の視界とキルの待ち時間
- `opt [Id.項目 [番号]]`: 設定項目を見る / 変える

## TownOfHost 系で役職を書いていた人へ

TownOfHost 系はホストだけが入れる mod なので、ホストが全員の画面を作って送るための仕組みがたくさんあります。More Roles Plus は全員が入れる mod なので、それぞれの端末が自分の画面を作ります。そのため、次の物は要りません。

- 役職の登録 (`CustomRoles` への追加・`SimpleRoleInfo.Create`・設定の ID の帯)。クラスを置くだけで登録されます
- 翻訳の仕組みを自分で用意すること。文は `Resources/Lang` の表に書き、コードでは `new Text("鍵")` と書きます (上の「画面に出す文」)
- 一人ずつ違うゲーム設定を送る `ApplyGameOptions` と、名前の書き換え (`NotifyRoles`)
- 本編のボタン (シェイプシフトやファントム) を能力ボタンとして借りる工夫。独自のボタンを出せます

いちばん大きな違いは、**処理が全員の端末で動く**ことです。TownOfHost 系の役職の処理はホストの端末でだけ動きますが、More Roles Plus のイベントは全員の端末で起きます。勝ちやキルのような判定は `[HostOnly]`、自分の画面だけの表示は `[LocalOnly]` を付けて分けてください。

| TownOfHost 系 | More Roles Plus |
|---|---|
| `SimpleRoleInfo.Create(...)` / `CustomRoles` / 設定の ID | 要りません (`RoleBase` を継いだクラスを置くだけ) |
| `CustomRoleTypes` | `Team` |
| RoleInfo の色 | `Color` |
| `() => RoleTypes.Engineer` | `BaseRole => RoleTypes.Engineer` |
| `SetupOptionItem` と `OptionItem` | `static readonly` の `BoolOpt` / `IntOpt` / `FloatOpt` / `ChoiceOpt` |
| `GetString("...")` | `new Text("鍵")` (文は `Resources/Lang/*.dat`) |
| `ApplyGameOptions` (視界・キルの待ち時間) | `ModifyVision` / `ModifyKillCooldown` |
| `CreateSender` / `ReceiveRPC` | `RemoteCall<T>` (上の「端末どうしで情報を送る」) |
| `OnFixedUpdate(PlayerControl)` | `OnFixedUpdate()` (要るなら `[HostOnly]` / `[LocalOnly]`) |
| `OnStartMeeting` | `MeetingStartEvent` |
| `AfterMeetingTasks` | `MeetingEndEvent` |
| `OnReportDeadBody(reporter, target)` | `MeetingCalledEvent` (`Reporter` / `Body`) |
| `OnCompleteTask` | `TaskCompletedEvent` (自分の分だけなら `[OnlyMine]`) |
| `OnEnterVent` | `VentEnteredEvent` (入るのを止めることはできません) |
| `OnMurderPlayerAsTarget` / `OnMurderPlayerAsKiller` | `PlayerMurderedEvent` (`[OnlyMine]` で倒されたのが自分の時だけ) |
| `OnExileWrapUp` | `PlayerExiledEvent` / `MeetingEndEvent` (`Exiled`) |
| `GetMark` / `GetLowerText` / `GetProgressText` / `GetSuffix` | `NameMark(seen)` (自分の画面で `seen` の名前の後ろに出す文字だけを返す) |
| `OverrideAbilityButton` / `GetAbilityButtonText` / `IUsePhantomButton` | `OnAssigned` の中で `AddAbility(new Ability(...))` |
| `IKiller` / `CanUseKillButton` | `CanKill` (第三陣営でキルするなら `IsKiller`) |
| `CheckWinner` / `IAdditionalWinner` | `GameEnd.Win(this)` / `AlsoWins` |
| `Is(player)` | `player.PlayerId == PlayerId` (ほかの人の役職は `RoleState.Of(player)`) |

キルを防ぐ (`OnCheckMurderAsTarget`) と、票を差し替える (`CheckVoteAsVoter`) にあたる物はまだありません。要る役職を作る時に、`RoleBase` の問い合わせとして足してください (上の「足りないイベントが要る時は」)。

## 移植の決まり (必ず守る)

他の mod から役職を移す時と、役職の操作を作る時は、次を守ってください。どれかを満たさない役職は完成にしません。

1. 元の mod から**絶対に**後退させない。元の役職の説明と動きを確かめ、同じことが同じ手間でできるようにします。元が自動で起きる物 (止まっていると透明になる、など) をボタン式に変えないでください。変えてよいのはこの mod の地形や他の役職との絡みを足す改良,その他面白さを増す改良のみです
2. スマホだけ劣化させない。PC でできることは、スマホでも同じだけできるようにします。PC でマウスで狙う能力は、スマホでも射撃スティック (`src/UI/FireStick.cs`) で狙いを定めてから撃てるようにします。スマホだけ「歩いた向きへ撃つ」「倒した瞬間に撃つ」のような簡略版にしないでください。
3. 似た役職は同じ操作にする。狙って撃つ・投げる役職は次の操作にそろえます。手本は `TriggerHappy` (機関銃)・`Kunoichi`・`Nova` です。
   - PC: 右クリックを押している間だけ構え、離すとしまう。構えている間に左クリックで撃つ・投げる。押し始めがボタンやパネルの上なら何もしない。
   - スマホ: ボタンで構える。画面の右半分に出る射撃スティックを倒して狙い、指を離すと撃つ・投げる。中心へ戻してから離せば撃たない。
4. PC でマウスで操作する能力は、右下にボタンを出さない。`Ability` に `PcMouse = true` を付けると、PC ではボタンが並ばず、待ち時間と残りの回数が体の横に出ます。スマホではボタンが出ます。キーボードの割り当てキーはそのまま効きます。
5. ボタンを増やしすぎない。自動で済むことは自動に、マウスやスティックの操作で済むことは操作にして、右下に並ぶボタンは本当に押す物だけにします。
6. 構えた物・手に持った物は全員に見せる。持ち主の画面にしか出ない構えは、ほかの人から何をしているか分かりません。透明な間とベントの中は見せないでください。
7. 場に出す物と攻撃は、刀・弾・爆発などに反応する場の物 (`src/Roles/Bodies/`) に登録し、サムライのような頑丈な役職でも受け方が決まるようにします。
8. 画像と音は他の mod の物を使わないでください。
9. ゲーム内の説明 (`Resources/Lang`) には、PC とスマホの両方の操作を書きます。

## 他の mod から移植する時

ライセンスが GPL-3.0 と合うか確かめ、移植したファイルの先頭に `// Ported from <リポジトリの URL> <ファイル> (<ライセンス>)` を書き、[CREDITS.md](CREDITS.md) に相手の名前と取ったものを足してください。
