# クレジット

[README に戻る](./README.md)

## クレジット

本プロジェクトは、オープンソースコミュニティおよび先人たちの素晴らしい成果の上に成り立っています。移植元・参考元の MOD や、使用しているライブラリと素材を作り、公開してくださった皆さんに心より感謝申し上げます。

### 🔹 移植・参考にした Mod

* **[Nebula on the Ship](https://github.com/Dolly1016/Nebula-Public) (Dolly1016、GPL-3.0)**  
  incremental GC を実行時に切る仕組み、演出中に GC を先に回す考え方、mod の通信を 1 つの番号にまとめて名前で振り分ける仕組み、試合の出来事を寿命付きで受け取る仕組み、ダミープレイヤーを出す手順、自分で作った色を人ごとの色の表で全員に見せる考え方、会議中の地図に自分だけのメモ (人の印と線) を書く機能、本編の地図の上に層を作って押し・なぞりを受ける仕組み (フォートレスメイカーの設計図)、スクリーンショットのキー、本編の絵で組む自前の画面の部品 (窓・スクロールする欄・ボタン)、役職のカードの一覧と細かい頁の設定画面、設定画面の板の下の操作の案内 (TownOfHost_L を経由して取り込み)、役職辞典の窓と配役の見込み、コメット・ドッペルゲンガー・スカーレット・妖狐の役職、ホスフォラスとユビキタスの役職 (SNR を経由して取り込み)、クノイチ・アンカー・プロキシの処理の一部 (UchuAddon を経由して取り込み)
* **[ExtremeRoles](https://github.com/yukieiji/ExtremeRoles) (yukieiji、GPL-3.0)**  
  ダミープレイヤーを出す手順、設定の項目の名前が変わっても前の値を引き継ぐ仕組み、シャーマン・マジシャン・パン屋の役職とアドオンのバイザー (UchuAddon を経由して取り込み)
* **[Super New Roles](https://github.com/ykundesu/SuperNewRoles) (ykundesu、GPL-3.0)**  
  試合の出来事を配る仕組み (配っている最中の受け手の追加・削除の扱い)、公式サーバーに全員導入の mod として部屋を登録する方法、機器 (アドミン・カメラ・バイタル) を使えなくする方法、前の試合で外れた人ほど役職やインポスターに当たりやすくする配り方、Airship 以外のマップでも Airship の湧き場所選びの画面を出す方法、部屋を立てたらコードをコピーする機能、役職ごとに一緒に出ない役職を選ぶ設定、SNR から移した役職 (シェリフ・マッドメイト・メイヤー・霊媒師・ベイティング・ジャッカルとサイドキック・ジャッカルフレンズ・ヴァルチャー・アーソニスト・ナイスゲッサーとイビルゲッサー・カモフラージャー・突き落と師・ロケットランチャー・リモコン・ユビキタス・ホスフォラス・トリガーハッピー・マッシュルーマー・ラバーズ、ゲッサーの役職を選ぶ画面の作り)。移した役職の能力ボタンの絵 (`Resources/Icons/snr_*.png`) は MRP で作り直した物です。マグロ・クノイチの役職、アムネシアの発想、ノヴァの元になった波動砲の役職は UchuAddon を経由して取り込んでいます
* **[Reactor](https://github.com/NuclearPowered/Reactor) (NuclearPowered、LGPL-3.0)**  
  公式サーバーかどうかの判定 (接続先のアドレスで見る)
* **[Town of Us Mira](https://github.com/AU-Avengers/TOU-Mira) (AU-Avengers、GPL-3.0)**  
  試合の途中で本編の役職を付け直す方法、試合の終わりから自動でロビーへ戻る機能 ([AutoRejoin](https://github.com/Maxi0fc/AutoRejoin) 由来)、危ない mod の一覧 (入ってきた人の mod を照らし合わせる)、会議のスキップの札を無くす設定、本編の保存ファイルを mod 用に分ける方法、クールダウンの残り 10 秒からの小数の表示、本編の細かい調整 (医務室のスキャンを同時にする・スキャンの前に台へ歩かない・作業中にクールダウンを止める・見えない所のベントの出入りを隠す・ほかの人のペットの見え方)、生存者の役職、アドオンのエゴイスト (UchuAddon を経由して取り込み)
* **[Town of Us Reactivated](https://github.com/eDonnes124/Town-Of-Us-R) (eDonnes124、GPL-3.0)**  
  名前の横にタスクの進み具合を出す機能
* **[End K not](https://github.com/waffle-ful/Aeterna-End-K-not) (waffle-ful、GPL-3.0)**  
  起動の高速化 (`patcher/` のほぼ全体・パッチ適用の高速化)、演出中にゲーム側の GC も先に回す実装、設定画面の検索の一致判定、設定画面の字のフォントを本編のフォントと組み合わせる作り、起動直後のアカウント表示の停止、Unity のメモリの使い方を起動の設定で整える仕組み、開発用の道具 (実機テストの操作口・重さの測り方・起動の時間ログ・AssetBundle の焼き方・Android で使えない API の照合)、Android の起動アプリへの改良 (同梱した mod と interop を変わった時だけ入れ直す仕組み・アプリの中に残す記録 (落ちる直前のログ・固まった時のスタック)・ログの共有・起動アプリの中での itch.io のログインとログイン情報の暗号化保存・起動アプリの画面)、Android 版の実行基盤に手を入れる道具 (`tools/AndroidDotnetPatch`・`tools/InteropWbPatch`)、演出用の部品 (毎フレームの算術・プレイヤーの色で塗る手・シェーダを Windows 用と Android 用の AssetBundle に焼いて読む構成)、ポータルの見た目 (行き先の景色を映す窓と床の装置)、更新ボタンのリリースの読み方 (プレリリースも含めて最新の 1 件を読む)、コンソール窓を触ってもゲームが固まらないようにする仕組み (書き込みを別のスレッドへ移す・選択を自動で外す)、毎フレーム書き換える文字に、作り置きの文字列を渡す仕組み、ゲームの場所を自動で探す PC 版のインストーラーの作り
* **[Endless Host Roles](https://github.com/Gurge44/EndlessHostRoles) (Gurge44、GPL-3.0) / [TownOfHost-K](https://github.com/KYMario/TownOfHost-K) (KYMario、GPL-3.0) / [Town Of Host](https://github.com/tukasa0001/TownOfHost) (tukasa0001、GPL-3.0)**  
  ロゴ演出の短縮、設定画面にタブを足す方法、ファイルから字のフォントを作る方法、タグの付いたリリースに DLL を添付して配る流れ、公式サーバーに mod の部屋として名乗る方法、BAN 一覧とホワイトリスト (入室時の照合・BAN した人の記録)、チャットの荒らし対策 (禁止語・開始の催促)、設定画面の検索欄 (チャットの入力欄を複製する方法)、設定を見る画面の並び、ホストのキー操作 (廃村・会議・開始の数えを飛ばす・ロビーで Enter で開始)、チャットコマンドの種類と名前、マウスのホイールで視野を広げる機能、チャットのコマンドの補完と貼り付け、チャットで前に送った文を呼び戻す機能、開始の数えの長さと取りやめ、VIP 一覧、端末ごとの設定を本編の設定画面に並べる方法、チャットの暗い色、試合の終わりの画面に全員の役職を並べる機能、ログをまとめて保存するコマンド、試合中の放置の検知、試合の終わりから自動でロビーへ戻る機能と切れた部屋へ入り直す仕組み ([AutoRejoin](https://github.com/Maxi0fc/AutoRejoin) 由来)、ゲッサーの役職を選ぶ画面 (会議の上に出す小さい端末・陣営のタブ・選んでからもう一度押して決める)、メインメニューの更新ボタン (リリースの DLL をダウンロードし、今の DLL を .bak に改名して置き換え、次の起動で消す方法・本編の確認窓に 2 つのボタンを並べる方法)、耳打ち、観戦、ポータルメーカーの動き (2 つ置くと近づいた人が行き来する)、文のファイル (言語ごとの .dat) を書き換えてゲームの文を変える仕組み、部屋の人数ごとにインポスターと第三陣営の数を決める機能、試合のルール (ランダムスポーンの部屋の座標・機器を使えなくする機能・タスクの無効化・ジップラインの制限・はしごからの落下・Airship の動く床を止める機能・会議の後のドアのリセット・Airship の電気室の壁・停電の配電盤の制限とスイッチの判定・サボタージュの無効化とクールダウン・ランダムマップ・マップごとのキル待ちと歩く速さ・会議の無効・タスク勝利の無効・全員ベント)
* **[CrowdedMod](https://github.com/CrowdedMods/CrowdedMod) (andry08 & CrowdedMods、MIT・ライセンス文は [licenses/CrowdedMod-MIT.txt](licenses/CrowdedMod-MIT.txt)) / [NikoCat233 の CrowdedMod](https://github.com/NikoCat233/CrowdedMod) (Reactor 無しで動く形、MIT) / [Endless Host Roles](https://github.com/Gurge44/EndlessHostRoles) (Gurge44、GPL-3.0)**  
  15 人を超える部屋 (部屋の作成画面の定員、会議の名札・変身の相手選び・バイタルのページ送り、Mira HQ のドアのログ)
* **[The Other Roles](https://github.com/TheOtherRolesAU/TheOtherRoles) (TheOtherRolesAU、GPL-3.0)**  
  試合の終わりの画面に全員の役職を並べる機能、試合中に F1 で設定を見る機能、会議の名札にボタンを足す方法、ゲッサーの役職を選ぶ画面 (会議の名札の部品で役職のボタンを並べる方法)、16 人以上の部屋で本編の色の表を伸ばす方法、ポータルメーカーの役職 (発想は K3ndo、作りは Gendelo と Mallöris)、会議でスキップできなくする設定と投票しなかった人を自分への票にする設定、幽霊の時に見る情報を端末ごとに切る設定、死んだインポスターのサボタージュを止める設定、前の試合の最初の犠牲者に付ける盾、停電中の監視カメラの暗視、ライターの役職。シェリフ・メイヤー・アーソニスト・ラバーズ・霊媒師・ジャッカルとサイドキック (発想は Dhalucard)・ヴァルチャー・カモフラージャー (発想は Ottomated)・ゲッサー・ベイティングの役職は SNR を経由して取り込んでいます。ウィッチの役職は UchuAddon を経由して取り込んでいます
* **[TheOtherRoles-GM](https://github.com/yukinogatari/TheOtherRoles-GM) (yukinogatari、GPL-3.0)**  
  ネコカボチャ・シリアルキラーの役職と、アドオンのウォッチャー (UchuAddon を経由して取り込み)、マッドメイトの役職 (作りは tomarai・SNR を経由して取り込み)
* **[TheEpicRoles](https://github.com/LaicosVK/TheEpicRoles) (LaicosVK ほか、GPL-3.0)**  
  前の試合の最初の犠牲者に付ける盾の発想 (The Other Roles を経由して取り込み)
* **[Jester](https://github.com/Maartii/Jester) (Maartii)**  
  ジェスターの役職
* **[MiraAPI](https://github.com/All-Of-Us-Mods/MiraAPI) (All-Of-Us-Mods、LGPL-2.1)**  
  サボタージュの画面の点滅と警報音を端末ごとに切る機能、右下のボタンの大きさを端末ごとに変える機能、会議の票の重みを票 1 つずつ結果に並べて配る方法、会議の名札の ✓ と ✗ の並びに役職の能力のボタンを足す方法、本編の変身の画面を人を選ぶ画面に使う方法、能力の効果の残りをボタンに出す方法、本編のキーボードの割り当ての画面に mod の操作を足す方法
* **[Vanilla Enhancements](https://github.com/xChipseq/VanillaEnhancements) (xChipseq、GPL-3.0)**  
  会議の画面の暗い色
* **[TownOfNext](https://github.com/TownOfNext/TownOfNext) (KARPED1EM ほか、GPL-3.0)**  
  チャットの文字数の上限を広げる方法
* **[TownOfPlus](https://github.com/tugaru1975/TownOfPlus) (tugaru1975、GPL-3.0) / [TownOfHost_Y](https://github.com/Yumenopai/TownOfHost_Y) (Yumenopai、GPL-3.0)**  
  マウスのホイールで視野を広げる機能、設定画面にタブを足す方法とオートプシーの役職 (TownOfHost_Y)
* **[MoreGamemodes](https://github.com/Rabek009/MoreGamemodes) (Rabek009、GPL-3.0)**  
  試合の途中で抜けた後の参加の待ち時間を消す方法
* **[TownOfHost-Pko](https://github.com/satokazoku/TownOfHost-Pko) (satokazoku ほか、GPL-3.0)**  
  前の試合にいた人を続けて入れない仕組み
* **[Town of Host: Enhanced](https://github.com/EnhancedNetwork/TownofHost-Enhanced) (The Enhanced Network、GPL-3.0)**  
  BAN 一覧・ホワイトリストで使うプレイヤー ID の要約の取り方、試合のルール (ジップラインと胞子の無効化・除染の時間・Airship の電気室の壁を変える設定・サボタージュの制限時間と無効化・マップの出やすさ・会議の無効)
* **[LotusContinued](https://github.com/Lotus-AU/LotusContinued) (Lotus-AU、GPL-3.0)**  
  入室ホワイトリスト、フォントをファイルから作る方法
* **[UchuAddon](https://github.com/TeamUchuaddon/UchuAddon) (TeamUchuAddon 制作)**  
  アルケミスト・ポラリス・ソナー・わら人形・エクリプス・プロキシ・モニター・ボイジャー・アンカーの役職、ノヴァの役職の案 (UchuAddon では SNR が元) と、アドオンのインビジブル・チキン
* **[TownOfHost-hamo](https://github.com/rar006/TownOfHost-hamo) (rar006、GPL-3.0)**  
  共同制作者の haru の mod。守護者・フェイクジェスター・ヌル・ラクーンの役職
* **[TownOfHost_L](https://github.com/haru03741-glitch/TownOfHost_L) (haru03741-glitch ほか、GPL-3.0)**  
  設定画面の分け方 (あそび方・役職・ルール・プリセットの札)、持ち味ごとに並べる役職のカード、出る役職だけの一覧、カードを詰めて並べる表示、ON/OFF のチェックボックス、ほかの窓を見ている間はフレーム数を落とす機能、使っていないメモリを Windows へ返す機能、Unity の作業用スレッドを減らす設定
* **[Town of Us](https://github.com/slushiegoose/Town-Of-Us)** (slushiegoose)  
  メイヤーとアーソニストの役職 (The Other Roles と SNR を経由して取り込み)
* **[Sheriff Mod](https://github.com/Woodi-dev/Among-Us-Sheriff-Mod)** (Woodi-dev)  
  シェリフの役職 (The Other Roles と SNR を経由して取り込み)
* **Among-Us-Love-Couple-Mod** (Woodi-dev・公開は終了)  
  ラバーズの役職 (The Other Roles と SNR を経由して取り込み)

### 🔹 主要オープンソースプロジェクト
* **BepInEx** ([BepInEx Team](https://github.com/BepInEx/BepInEx)) - LGPL-2.1 License  
  Unity/Il2Cpp ゲーム向けのプラグインフレームワークおよびローダー。
* **Il2CppInterop** ([BepInEx Team](https://github.com/BepInEx/Il2CppInterop)) - LGPL-3.0 License  
  Il2Cpp C++ コードと C# (.NET) 間の相互運用ライブラリ。
* **[FusionCore](https://github.com/All-Of-Us-Mods/FusionCore) (XtraCube / All-Of-Us-Mods、GPL-3.0)**  
  Android の起動アプリ (`Android/Launcher/`)。FusionCore の名前と見た目を変えて APK にしたもので、コードの大部分は FusionCore のものです。起動の入口の部品 (`fusionApp/src/main/jni/main/`) は [libmain.so](https://github.com/springmusk026/libmain.so) (springmusk026) が元です。同梱しているライブラリは [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) に載せています
* **[AndroidUtilities / AuthFix](https://github.com/All-Of-Us-Mods/AndroidUtilities) (All-Of-Us-Mods、Starlight 用)**  
  Android 版で itch.io のキーを使って EOS にログインする方法、広告の初期化を止める方法
* **[Starlight](https://github.com/All-Of-Us-Mods/starlight-releases) (All-Of-Us-Mods)**  
  Android の起動アプリに mod と interop を同梱して入れる作り、起動アプリから itch.io の OAuth でログインする作り

### 🔹 システム・ランタイム・コンポーネント
* **.NET Runtime & Base Class Libraries** ([Microsoft Corporation](https://dotnet.microsoft.com/)) - MIT License
* **Opus** ([Xiph.Org Foundation ほか](https://github.com/xiph/opus)) - BSD-3-Clause License (ボイスチャットの声の圧縮)
* **OpenSSL** ([The OpenSSL Project](https://www.openssl.org/)) - Apache-2.0 License
* **Dobby Instruction Relocation Engine** ([jmpews](https://github.com/jmpews/Dobby)) - Apache-2.0 License
* **Android Jetpack / AndroidX Libraries** ([Google LLC](https://developer.android.com/jetpack/androidx)) - Apache-2.0 License
* **Kotlin Standard Library** ([JetBrains s.r.o.](https://kotlinlang.org/)) - Apache-2.0 License
* **Material Components for Android** ([Google LLC](https://github.com/material-components/material-components-android)) - Apache-2.0 License

### 🔹 フォント・効果音

* **[Mochiy Pop One](https://github.com/fontdasu/Mochiypop) (The MochiyPop Project Authors、SIL Open Font License 1.1)**  
  設定画面の文字のフォント。使う字だけに削って同梱しています (ライセンス文は [Resources/Fonts/OFL.txt](Resources/Fonts/OFL.txt))
* **[OtoLogic](https://otologic.jp/) ([CC BY 4.0](https://creativecommons.org/licenses/by/4.0/))**  
  クロノリバースの演出で鳴る時計の秒針の音。「Clock-Second_Hand04」から 1 打ずつ切り出し、少し低くして低音と響きを重ねています (切り出した音は [tools/sounds/clock_tick_otologic.wav](tools/sounds/clock_tick_otologic.wav))
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  クロノリバースの演出で鳴る音。JakobGille・Jeln Pueskas (教会と塔の時計の機械)、Clagnar・weyhingj (歯車・ラチェット)、Crinkem・NachtmahrTV・slag777・PrrLl・bendavisdrumguy (金属のきしみ・唸り・弓で擦ったシンバル)、camel7695・JensZygar・ZoshP (タムタム・ゴング・鐘)、Breviceps (機械の足音)、daalvinz (合唱)、olver (ハープ)、Justjooning (羽ばたき) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  サムライの刀の音。ethanchase7744・Scottrex05・Hano_van_Dalen・lucabia・Q.K. (刀を抜く・納める・鍔の音)、lmbubec・nekoninja・qubodup・Nomagician・Danjocross・velcronator (刃と風切り)、chungkury・d00121058・kibibu・KVV_Audio (刃と刃がぶつかる・擦れる)、perspektywa_tn・melle_teich・NearTheAtmoshphere・Joshua_van_Zyl・Johnny2810・brandondelehoy・JonasTisell・saturdaysoundguy (布が裂ける・服が擦れる)、j_p_higgins・getwecked・thatonecode・unfa・ElevatorFan2020・221Beimesche・bevibeldesign・ccen18・LukaCafuka・SpliceSound・Wigglesworth (氷とガラスが割れる・破片が落ちる)、michael_grinnell・JoelAudio・The_Chemical_Workshop・cb9382・gecop・weaveofkev・YouMightLikeThis (放電と火花・電気のうなり)、Robo9418 (金属のきしみ) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  トリガーハッピーの機関銃とロケットランチャーの大砲の音。rob762x51 (機関銃の連射)、Legand569・Artninja・qubodup・SamsterBirdies (銃の金具と装填)、aust_paul・morganpurkis・Artmasterrich (跳弾)、GrayJoy (薬莢)、kyles・ThabzMalik (重い蓋と留め金)、SamsterBirdies (大砲の発射)、Nox_Sound・kmyers1316・JeffPearson (金属を叩く)、17nflores2・StevenJMUK・Robo9418 (金属が裂ける・きしむ)、craigsmith・xkeril (爆発と破片) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  エクリプスの隕石とノヴァの光線の音。humanoide9000・Miulew (隕石が空を切る音)、NearTheAtmoshphere・LookIMadeAThing (火の玉と炎)、xkeril (落ちる瓦礫)、Artninja (金具)、cb9382・ironcross32 (放電のパチパチ)、SamsterBirdies・craigsmith (キャノンの破裂と爆発) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  3D の艦隊戦の砲声・被弾・爆発・風切り・地鳴り・噴射・咆哮の音。qubodup・ajhartman42295・InMotionAudio・SamsterBirdies (機関砲・重機関銃・大砲の発砲)、craigsmith・pushkin・Nox_Sound・JavierZumer・Richard27 (鉄に当たる弾・重い鉄の打撃・降る破片)、craigsmith・Robo9418・magnuswaker・xkeril (爆発と落ちる瓦礫)、mrspivey・Roshambo40 (戦闘機が抜ける音)、klangfabrik・FreqMan・TRP (戦闘機が頭上で旋回する音)、weaveofkev・follytowers・Kinoton・craigsmith・kyles (溶接の火花・高圧の放電・変圧器の唸り)、brunoboselli (抜ける圧)、finiteresource・qubodup (小さなプロペラ機)、j0rd4nkzf・squashy555・HYPERBLOODHELL (強い風)、Qvantor・florianreichelt・Sadiquecat・Evan_McLoud・saturdaysoundguy (脇を抜ける物・棒を振る風切り)、Bertsz・Logicogonist (地鳴りと地滑り)、PostProdDog (引きずるコンクリートと石の扉)、Department64・phonoflora (木と綱の軋み)、Briarheart02・ALLANZ10D・lolamadeus (崩れる瓦礫と岩)、Bini_trns・Aurelon・Sheyvan (裂ける幹と砕ける石)、StoneyJ・Technicus・qubodup・ikbenraar・minian89・Qvantor (戦闘機のエンジンとアフターバーナー・操縦席の中)、hnhnh・LookIMadeAThing・NearTheAtmoshphere (吹き上がる火)、perspektywa_tn・Robo9418 (裂ける布)、Bidone・schots・craigsmith・RebekahDay (ライオン・虎・熊・象・鯨の声)、craigsmith・Cultureshock007 (大きな羽ばたきと重い布)、felix.blume・qubodup (ロケットの打ち上げ)、loganzsound・TRP (近い落雷) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  化物との戦いで操縦席から人を引き下ろす音。brandondelehoy・JonasTisell (服が擦れる)、phonoflora (綱のきしみ)、KVV_Audio (金属の擦れ)、perspektywa_tn (布が裂ける)、Nox_Sound・kyles (金属の床に落ちる) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  化物との戦いで船内がきしみ、床が割れる音。getwecked・Aurelon (割れる音)、17nflores2・StevenJMUK・Robo9418 (金属が裂ける・きしむ)、phonoflora (綱と船のきしみ)、rosshutton・Nox_Sound・kyles (鉄板と金具の鳴り)、Richard27 (降る破片)、Kinoton (火花) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  納棺師の葬儀の会場と、化物との戦いの船内の音。s-light・inoshirodesign (鉢を打つ音)、ahill86・IENBA・niittymaa (粘る液)、Wigglesworth・brandondelehoy・JonasTisell・perspektywa_tn (布が落ちる・擦れる・裂ける)、Jofae (植物を引き抜く)、j0rd4nkzf (床を滑る体)、Walter_Odington・KVV_Audio (船体と金属のきしみ)、qubodup (警報のブザー)、Housed1J (椅子のきしみ)、nate_asdfg (鉄の床の足音)、FOSSarts・OBXJohn (換気扇が止まる・照明が点く) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  化物の攻撃・船体を打つ音・棺へ引き込まれる音・根を断つ音・体が崩れる音・窓のヘドロ・儀式が成った時の映像の音。上の欄の作者の録音に加えて、Gammelsmurfen778・GreatNate98 (骨が折れる・砕ける)、ProductionNow・ThefitzyG (肉を裂く・潰れる)、sillygrizzlies・breiti・1urker (粘る液と肉)、KieranKeegan・Duisterwho (枝と木が折れる)、JohnsonBrandEditing・Aerny・carlsburgh (木槌と机を叩く)、NahuelMartinez (石の扉を擦る)、nikerk・LPA134 (鉄の箱と金属を打つ)、modusmogulus・GO_s0unds123・Daleonfire・DylanTheFish (弾が抜ける)、jokallset・pryanic・el_boss (プラズマ切断・放電)、ImAFoley・surrey_film (ロケットの噴射・アフターバーナー)、Autobot8299・DanJFilms (油圧)、whalesofjupiter・fthgurdy・Aquafeniz・bbrocer (花びらと紙のはためき)、03Thib (氷)、jzielke011・bitkar (雨) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  スケルドの格納庫の音。SoftDistortionFX・Oilcan03・nate_asdfg (鉄の床と格子を歩く足音)、DanJFilms・Autobot8299 (油圧の扉)、kyles・Nox_Sound (留め金と鉄の当たり)、brunoboselli (蒸気)、Robo9418 (金属のきしみ)、blaukreuz・gis_sweden・kyles (船の機関室と変圧器の唸り)、phonoflora (綱と船のきしみ)、ThabzMalik (窓のシャッター)、j0rd4nkzf (吹き上げる風) の録音を切り出して重ねています
* **[Poly Haven](https://polyhaven.com/) と [ambientCG](https://ambientcg.com/) の写真測量の材質 (CC0)**  
  3D の艦隊戦で崩れたビルの瓦礫と塊の表面。Poly Haven の「concrete_debris」と ambientCG の「Concrete044D」の色・法線・粗さ・くぼみ・高さの地図を、それぞれ 2 枚に詰め直して使っています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  サムライと姿なき深淵の映像の効果音。サムライの刀の音 (上の項目の録音) に、Qat (刀を納める音)、funkymuskrat・chungkury・kibibu・d00121058 (刃と刃がぶつかる音)、KVV_Audio・Hano_van_Dalen (刃が擦れる音)、Robo9418・craigsmith (爆発と落ちる瓦礫・布が裂ける音・金属のきしみ)、Joshua_van_Zyl (布が裂ける音)、hnhnh (炎) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  飛行船アサナシオス号の水音・足音・汽笛。nathanvladimirovic・bone666138 (フェリーの汽笛)、SamsterBirdies (霧笛)、Fercraft64 (機関車の警笛)、Nox_Sound・Brikaro・craigsmith (滝)、bassimat・guanescape・craigsmith (噴き上がる湯)、Peter_Hopes (注ぐ湯)、kyles・lolamadeus (湯の川)、hoshisato (水車)、PappaBert (桶)、Romeo_Kaleikau (鹿威し)、doctorphil・RutgerMuller・xkeril・Bia12・TheSpiderWriter・lolamadeus (板・畳・石・玉石・絨毯の足音)、ryansitz (湯の中を歩く音) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  飛行船アサナシオス号の停電の音。kyles (大きな開閉器・変圧器の唸り)、robotjay (古い電話のベル)、felix.blume (柱時計) の録音を切り出して響きを付けています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  ポータルと、ハンマーを振る・壁が壊れる・爆発・家具がぶつかる・火が付く・外壁に穴が開く音。CHallSmith・dslrguide・LPA134・ldezem・rosshutton・JeffPearson・kyles・ThabzMalik (鉄板と金具の打撃)、17nflores2 (裂ける金属)、Richard27・xkeril (降る破片)、Sheyvan・Briarheart02・lolamadeus・PostProdDog (石と砂利)、Fission9・TheLittleCrow・LampEight・modusmogulus・PappaBert・JohnsonBrandEditing・Duisterwho・Aurelon (木の板が落ちる・当たる・折れる)、craigsmith・Robo9418・SamsterBirdies (爆発)、Kinoton (高電圧の火花)、kyles (変圧器の唸り)、brunoboselli (噴き出す空気)、velcronator・Sadiquecat・Danjocross (剣や竿が空を切る音)、saturdaysoundguy・squashy555 (服の擦れと風鳴り)、TRP (雷)、LookIMadeAThing・FunWithSound (炎とたき火) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  役職の能力と死体の音。LeMudCrab・acidsnowflake (拳銃)、FableVision_Studios・rsellick (歯の鳴り・粘着テープ)、ani_music (鎖)、brandondelehoy・JonasTisell・saturdaysoundguy・toefur・trettfilms・DylanTheFish (服の擦れ・倒れる体)、qubodup・lmbubec・Danjocross・florianreichelt・SoundBiterSFX (刃と風切り)、ventousawins・inoshirodesign・Qvantor・bendavisdrumguy (コップ・鉢・シンバルの響き)、LukaCafuka・atlaslives (ガラスと器)、MathewHenry・sgossner (弦)、bassmosphere・fennelliott・Masgame (リレー・キーとボタン)、applauseav・LilMati (油の跳ねる音・たき火)、pushkin・Artninja・NearTheAtmoshphere・Quezthepoet (当たる弾・金具・火の玉・落ちる隕石)、clement.bernardeau・KolbyRFX・calebrankin (油と水)、dhallcomposer・Jofae・nicoproson (土と砂)、ProductionNow・GreatNate98・1urker・IENBA・niittymaa・ahill86 (肉と骨・粘る音)、ldezem・JakobGille・audiojacked (工具と箱・樹脂の殻)、RutgerMuller (掃除機・急ブレーキ)、_stubb (ストロボ)、Sadiquecat・qubodup・finiteresource (ドローン・時計)、satanicupsman・Rvgerxini・pryanic・Autobot8299・CHallSmith (ノヴァの充電・蛍光灯・放電・油圧・鉄板)、spectral9・s-light・FOSSarts・life_interconnected (グラス・鉢・音叉・時計)、khenshom・camdenavenue (布・足音)、nataliegonzalez19 (油)、squashy555 (トーストをかじる音)、cb9382 (電気のはぜる音)、jasonlee3071 (モーター)、j_p_higgins・thatonecode・LPA134 (割れる氷・鉄を叩く音) の録音を切り出して重ねています
* **[Freesound](https://freesound.org/) の録音 (CC0)**  
  葬儀の場と化物の体、火と水、身ぶり、艦隊戦の街の音。jonopodmore・dnewtonjr (木魚・仏具の鈴)、PappaBert・Romeo_Kaleikau・Aerny・Fission9・LampEight・Nox_Sound (木の打音と板・足音)、Department64・PostProdDog・Bini_trns (木と綱と石のきしみ)、schots・Breviceps (動物の息と唸り・泡立つ泥)、TheMinkman・Bertsz・ALLANZ10D・Logicogonist・Briarheart02・lolamadeus・Sheyvan (地震・崩れる岩・砂利)、PatrickLieberkind・timgormly (止まる機械)、elonen・craigsmith・brachern・SukritSen・Nakhas (導火線・マッチ・暖炉・湯気)、Vrymaa・xkeril・baidonovan・nate_asdfg (拍手・靴・鉄の床の足音)、giddster・Anthousai・perspektywa_tn・Wigglesworth・TRP (発泡材・布・旗)、222abc (回るモーター)、LookIMadeAThing (炎)、felix.blume・ImAFoley・surrey_film・StoneyJ (ロケットとジェット)、follytowers・weaveofkev・kyles (放電と変圧器)、JeffPearson・dslrguide・17nflores2・StevenJMUK・Richard27・KVV_Audio・Hano_van_Dalen・JavierZumer・rsellick (鉄の打撃・裂け・擦れ)、brunoboselli (抜ける圧)、stwime・mpuffenbarger (木の打音・手の当たる音)、29chaza (薪の火)、Peter_Hopes・ewijah・Phil25・serøutōnin--deprivəd (水)、mikewest・ForBrighterWorld24・valeulloam97・nikkolaus (手回しのサイレン・クラクション・アラーム) の録音を切り出して重ねています
* **[Versilian Studios](https://versilian-studios.com/) の楽器の録音 (CC0)・MuseScore_General (MIT)・GeneralUser GS**  
  サムライと姿なき深淵の映像の曲と、飛行船アサナシオス号に流れる曲で鳴る楽器の音。弦・金管・オルガン・ピアノ・打楽器は「VSCO 2: Community Edition」と「Versilian Community Sample Library」、三味線・尺八・箏・合唱・太鼓は MuseScore_General、ドラムとギターは S. Christian Collins さんの GeneralUser GS です。曲は自作です

※ライセンスの全文および各著作権通知の詳細は [THIRD-PARTY-NOTICES.md](./THIRD-PARTY-NOTICES.md) をご覧ください。
