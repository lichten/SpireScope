# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build & Run

```powershell
dotnet build                                  # ソリューション全体
dotnet run --project SpireScope               # セーブデータビューア
dotnet run --project card-type-extractor      # カードメタデータ再生成（要ゲームDLL）
```

テスト・lint コマンドは設定されていない（Mac 版のみ `swift test` あり、下記）。

### Mac 版（macos/ — SwiftUI アプリ）

Windows 版とは別に、純 Swift の macOS ビューアが `macos/` にある（SwiftPM のみ、Xcode プロジェクトなし）。
データ層（`SpireScopeCore`）は StS2Shared の C# サービス群を Swift へ移植したもので、
リソース JSON は `macos/Scripts/sync-resources.sh` が `StS2Shared/Resources` の最新 `v*` を
`Sources/SpireScopeCore/Resources/data/` へコピーして git 管理・アプリ同梱する。

```bash
cd macos
swift build                 # ビルド
swift test                  # テスト（C# 実装とのゴールデンテスト含む）
swift run SpireScopeApp     # 起動（開発用）
Scripts/make-app.sh         # out/SpireScope.app を生成（署名 ID は自動選択、下記）
Scripts/run-app.sh          # make-app.sh → 起動中の旧プロセスを終了 → .app を起動
```

- **初回アセット抽出**（画像・ローカライズ）: `dotnet run --project ctex-to-png -- setup`。
  Steam の Mac 版 STS2（pck は `SlayTheSpire2.app/Contents/Resources/Slay the Spire 2.pck`、
  ファイル名にスペースあり）を SteamLocator が自動検出し、
  `~/Library/Application Support/SpireScope/assets/v{version}/` へ Windows 配布モードと同一レイアウトで抽出する
  （`AssetLocator.DistributionAssetsRoot` の macOS 分岐）。アプリの `AssetStore` がここを読む。
- **セーブ**: `~/Library/Application Support/SlayTheSpire2/steam/{steamId}/profile1/saves/current_run.save`
  （Windows と同一構造の平文 JSON）。`SaveWatcher` が親ディレクトリを kqueue 監視して自動リロード。
- **ゲーム更新時**: Windows 側で card-type-extractor を回して `Resources/v{new}/` をコミット後、
  Mac で `Scripts/sync-resources.sh` を再実行してコミット。アセットは `-- setup` を再実行。
- **ゴールデンテスト**: `Tests/SpireScopeCoreTests/Fixtures/golden.json` は C# 実装
  （CardDatabaseService / DescriptionFormatter、および `monsters` キーに MonsterCombatService /
  MonsterMovePatternService）の全 ID ダンプ。C# 側の判定ロジックや
  リソースのバージョンを変えたら、StS2Shared を参照する一時コンソールで再生成して差し替えること。
- **移植対応表**: `CardDatabase.swift` ← CardDatabaseService、`OverviewBuilder.swift` ←
  Form1.RefreshCombinedOverview ＋ DeckOverviewForm.BuildKeywordGroups/IsDisposable、
  `CharacterMechanics.swift` / `DescriptionFormatter.swift` / `PotionOddsService` ← 同名 C#。
  `SpireScopeCapture`（下記）← StS2Capture.Core、`TierScores.swift`＋`TierScoreModel.swift` ← TierScoreService、
  `MonsterCombat.swift` ← MonsterCombatService、`MovePattern.swift` ← MonsterMovePatternService
  （敵情報の展開表示。UI は `MonsterPatternView.swift` ← Windows 版 `Rendering/MonsterPatternRenderer.cs`）。
  **C# 側の分類ロジックを変更したら Swift 側も追従させる**（二重メンテ）。
- **ライブキャプチャ（`Sources/SpireScopeCapture/`）**: StS2Capture.Core の移植。WGC → ScreenCaptureKit
  （`SCScreenshotManager`、macOS 14+）、Windows.Media.Ocr → Vision に置き換え、認識アルゴリズム
  （固定スロット＋HSV ヒストグラム＋枠色分類＋エンシェント OCR）は同一。要点:
  - **較正定数は `SlotLayout.swift` の `RecognitionConstants` に集約**（Windows 版 16:9 実測値と同値。
    C# 側のスロット座標・しきい値を変えたらここも追従させる）。スロット矩形の切り捨て演算は
    C# `(int)` と一致させてあり、`GeometryTests` が固定値で回帰検証する。
  - **TCC（画面収録）は署名済み `.app` に付与される**。キャプチャの動作検証は `swift run` ではなく
    `Scripts/make-app.sh` → `out/SpireScope.app` で行う（`swift run` だとターミナルに権限が付く）。
    再許可が要るときは `tccutil reset ScreenCapture com.lichtenlab.spirescope`。
    ad-hoc 署名は指定要件が cdhash になり、リビルドのたびに要再許可になる（システム設定では許可済みに
    見えるのに効かない）。そのため `make-app.sh` は `CODESIGN_IDENTITY` → Keychain のコード署名用証明書
    （自動検出）→ ad-hoc の順で署名 ID を選ぶ。ad-hoc から切り替えた直後は上記 `tccutil reset` を一度行う。
  - **ヘッドレス較正 CLI**: `swift run capture-verify <frame.png> [--client x,y,w,h] [--crops dir]`。
    アプリの「フレームを保存」か Windows 版 `STS2_DUMP_DIR` のダンプ PNG に対して TCC 権限なしで
    認識を検証できる。ゴールデンテストは `Tests/SpireScopeCaptureTests/Fixtures/`（README 参照）。
  - **ポーション画像**: `AssetExtractor.ExtractViewerAssets` が `images/potions_png/` を抽出する
    （Mac のショップ・ポーション認識と表示が読む）。旧セットアップ済み環境は `-- setup` 再実行が必要
    （未抽出だと UI に警告を出しレリックのみで動作する）。
  - ティアスコアのキャッシュ（`~/Library/Application Support/SpireScope/tier_scores_cache.json`）と
    埋め込みスナップショットは Windows 版と同一 JSON 形式（`sync-resources.sh` がスナップショットをコピー）。

## Tools Setup / ゲーム更新時のクリーン展開チェックリスト（git 管理外）

`tools/` ディレクトリは未追跡。ゲームの `.pck` からアセットを展開する。**ゲーム更新のたびに
下記を 1〜5 の順で全部回す**（`tools/extracted` を作り直すと、後段の生成物もすべて消えるため）。

```powershell
# 1. PCKExplorer でゲームアセットを展開（約 1.8 GB）
$pck = "C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2\SlayTheSpire2.pck"
.\tools\GodotPCKExplorer\GodotPCKExplorer.Console.exe -e $pck .\tools\extracted

# 2. メタデータ抽出
dotnet run --project card-type-extractor

# 3. .ctex → PNG（無引数＝カードポートレート）
dotnet run --project ctex-to-png
dotnet run --project ctex-to-png -- relics
dotnet run --project ctex-to-png -- events
dotnet run --project ctex-to-png -- ancients
dotnet run --project ctex-to-png -- potions

# 4. card_images.json は 3 の出力をスキャンして作るので extractor をもう一度回す
dotnet run --project card-type-extractor

# 5. モンスター画像（Spine → PNG/GIF）→ tools/extracted/images/monsters/
dotnet run --project ctex-to-png -- monsters
```

### Mac で回す場合（Windows 不要）

PCKExplorer の代わりに `ctex-to-png -- dump-pck`（`PckReader` で全エントリを `res://` 相対で書き出す）を使う。
extractor は macOS では既定で `~/Library/Application Support/Steam/.../SlayTheSpire2.app/Contents/Resources/data_sts2_macos_arm64/sts2.dll`
を読む（マネージド IL は Windows 版と同一。`release_info.json` は DLL の一つ上にある）。`dotnet` は `~/.dotnet` にある。

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet run --project ctex-to-png -- dump-pck tools/extracted     # 1. 全展開（約 2 GB）
dotnet run --project card-type-extractor                         # 2.
dotnet run --project ctex-to-png                                 # 3.
for m in relics events ancients potions; do dotnet run --project ctex-to-png -- $m; done
dotnet run --project card-type-extractor                         # 4.
dotnet run --project ctex-to-png -- monsters                     # 5.（Web サイト MemomemoSts2 用。任意）
```

続けて Mac 版へ反映する: `macos/Scripts/sync-resources.sh` → `golden.json` 再生成 → `swift test` →
`dotnet run --project ctex-to-png -- setup`（下記「Mac 版」節を参照）。
新キャラクターが追加されたときは、card-type-extractor の `characterPoolMap` / `potionPoolMap` / `charClasses`
（キャラ名のハードコード 3 か所）に追記すること（v0.113.0 の Fool で実施）。

展開後は `tools/extracted/` に以下が生成される：

- `localization/{eng,jpn,deu,...}/*.json` — ゲーム全テキスト
- `images/events/`, `images/card_portraits_png/` — 画像ファイル（`.png.import` + `.ctex`）

画像は BC7 圧縮テクスチャ（`.ctex`）で、ctex-to-png が PNG 変換してキャッシュする。

### 手順 5 の注意（過去に踏んだ罠）

- `images/monsters/{id}.png` `{id}.gif` は **`ctex-to-png -- monsters` の生成物**（`MonsterGifGenerator`。
  旧 StS2SiteBuilder の `GenerateMonsterGifs` を移設）。出力先が `tools/extracted/images/monsters/`
  ＝ 展開先の中なので、**クリーン展開で必ず消える**。展開後は必ず再実行すること。
- `AssetLocator` は `tools/extracted` が見つからないと**配布用アセットキャッシュ
  （`%LocalAppData%\SpireScope\assets\v*`）へ黙ってフォールバックする**（v0.109.0 で Web サイトの
  モンスター画像が全欠落した事故の原因）。対策として `monsters` サブコマンドは
  `AssetLocator.HasDevExtracted()`（walk-up のみ）でガードし、リポジトリの `tools/extracted` が
  無ければ hard fail する。ログ末尾の `Generated monsters ... -> <パス>` が本リポジトリ配下かで検証できる。
- 生成された PNG は **Web サイト（別リポジトリ `MemomemoSts2`＝`slaythespire2.lichtenlab.com`。旧 site3）が
  直接参照**している。Docker マウントは廃止済みで、普通のファイルアクセスで読む:
  MemomemoSts2 の `scripts/link-images.sh` が `web/img/{cards,relics,events,ancients,potions,monsters}` を
  本リポジトリの `tools/extracted/images/{card_portraits_png,relics_png,events_png,ancients_png,potions_png,monsters}`
  へシンボリックリンクし、本番へは `deploy.sh --images` が同じ対応で rsync する。
  JSON は `StS2Shared/Resources/<ver>/` を `php craft sts2/import` が直接読む（本番はサーバーが本リポジトリを sparse clone）。
  本リポジトリの場所は MemomemoSts2 の `.env` の `SPIRESCOPE_DIR`（省略時は隣の `../SpireScope`）。
  **これらのディレクトリ名・レイアウトを変えたら MemomemoSts2 側（`link-images.sh` / `deploy.sh` / `Importer`）も追従させる。**
  取り込み時に `web/img/monsters` の欠落を検出して警告する。

## Architecture

本リポジトリは .NET 10 / Windows Forms のデスクトップアプリ群で、Slay the Spire 2 のゲームデータを参照・閲覧する。

### プロジェクト構成

| プロジェクト | 役割 |
|---|---|
| `StS2Shared` | 全アプリが参照する共有ライブラリ（サービス・メカニクス定義） |
| `StS2Shared.Assets` | `.pck` 読み取り（`PckReader`/`CtexDecoder`）と配布セットアップの抽出エンジン（`AssetExtractor`/`AssetSetup`/`SteamLocator`/`LocTextDeriver`） |
| `StS2Shared.Spine` | Spine 描画の共有ライブラリ（`SpineLoader`/`SpineRenderer`/`CreatureVisual`。`IAssetSource` でディスク/pck 両対応、`MonsterPngRenderer`）。ctex-to-png（monsters）と配布セットアップが共用 |
| `SpireScope` | セーブデータビューア（デッキ・レリック・敵情報・HP変動・ポーション確率・ライブキャプチャ） |
| `StS2Capture.Core` | ライブ画面キャプチャ（WGC）と画面認識（カード選択/ショップ/エンシェント。固定矩形＋HSV 照合、OCR はエンシェントのみ） |
| `StS2Capture` | キャプチャ検証用の単体アプリ（試験用） |
| `StS2SiteBuilder` | 成果物インベントリ CLI（ソリューション生成物を実スキャンして `out/artifacts.html` を出力） |
| `card-type-extractor` | ゲーム DLL の IL を解析してカードメタデータ JSON を生成するCLIツール |
| `ctex-to-png` | `.ctex`→PNG 変換 CLI（relics/events/ancients/potions/monsters ほか、extract-pck / dump-pck / setup サブコマンドあり） |
| `SpineRuntime` | spine-csharp の pure C# ランタイム（データ構造のみ、描画なし） |

### StS2Shared — 共有ライブラリ

`StS2Shared` は全アプリが `ProjectReference` で参照する。埋め込みリソースとして以下を保持する：

**`Resources/*.json`（手動管理 or card-type-extractor 生成）**
- `card_database.json` — カード・レリックの EN/JP 表示名。ローカライズの `{ID}.title` から card-type-extractor がバージョンフォルダ（`Resources/{version}/`）へ生成
- `card_descriptions.json` — カードの EN/JP 説明文（生テキスト＝`[gold]`タグや`{Var}`テンプレート保持）。ローカライズの `{ID}.description` から生成。`GetDescription` とシナジー判定の読み元（cards.json 埋め込みから移行）
- `card_types.json`, `card_costs.json`, `card_rarities.json`, `card_characters.json` — ゲーム DLL から抽出
- `character_colors.json` — キャラクター（`IRONCLAD` 等）の色。各 `CharacterModel`（`Models.Characters`）の Color プロパティと
  `Helpers.StsColors` から抽出。`name`/`nameColor`（識別色 red/green/blue/purple/orange の hex）と UI パレット
  （`mapDrawingColor`/`dialogueColor`/`energyOutlineColor`/`targetingLineColor`）を持つ。`CharacterColorService` が読む
- `card_star_costs.json` — スターコストを持つカードの ID リスト（`get_CanonicalStarCost > 0` または `get_HasStarCostX` が true のもの）
- `card_upgraded_costs.json` — アップグレードでコストが変わるカードのみ収録（`OnUpgrade` の `EnergyCost.UpgradeBy/To` から抽出）。`CardDatabaseService.GetUpgradedCost(Value)` で参照
- `card_upgraded_keywords.json` — アップグレードでキーワード集合が基本（`card_keywords.json`）と変わるカードのみ収録（ID → アップグレード後キーワード配列）。`OnUpgrade` 内の `RemoveKeyword`/`AddKeyword(CardKeyword)` を IL 走査で拾い、基本集合 − Remove + Add で算出（例: `CARD.HOTFIX`/`CARD.SYNCHRONIZE` は廃棄が外れて `[]`）。`CardDatabaseService.IsExhaustKeyword(id, upgraded)` / `IsEtherealKeyword(id, upgraded)` が参照し、Toys のキャラクター概観「プレイすると消滅する」グループでアップグレード後の消滅判定に使う
- `card_stats.json` — カードのキャノニカル変数（ダメージ・ブロック値など）
- `card_images.json` — カード ID → 画像のソース相対パス（`card_portraits_png/` 基準、例 `silent/abrasive.png`）。
  extractor が実ファイルをスキャンして生成。`Services/CardImageService.cs` で参照し、画像解決を一元化。
  `{char}/beta/` の絵は**同名の本画像が無いときだけ**フォールバックで採る（開発中キャラ＝v0.113.0 の Fool は
  全カードの絵が `fool/beta/` にしか無い）。ctex-to-png（無引数）・`AssetExtractor`（配布セットアップ）も同規則で変換する
  注: スキャン元の `card_portraits_png/` は `ctex-to-png`（無引数）が生成するため、`tools/extracted` をクリーン展開した直後は
  まだ存在せず本ファイルがスキップされる。**クリーン展開時は extractor → `ctex-to-png`（無引数）→ extractor 再実行**の順で回す
- `relic_images.json` — レリック ID（接頭辞なし大文字、例 `AKABEKO`）→ 画像のソース相対パス（`relics_png/` 基準、例 `akabeko.png`・`beta/belt_buckle.png`）。
  extractor が `tools/extracted/images/relics/` の `.png.import` をスキャンして生成（`beta/` 含む）。`Services/RelicImageService.cs` で参照。
  PNG 実体は `dotnet run --project ctex-to-png -- relics` で `.ctex` を変換し `tools/extracted/images/relics_png/` に生成する
- `event_images.json` — イベント ID（接頭辞なし大文字、例 `ABYSSAL_BATHS`）→ 画像のソース相対パス（`events_png/` 基準、例 `abyssal_baths.png`）。
  extractor が `tools/extracted/images/events/` ルートの `.png.import`（主画像のみ）をスキャンして生成。`Services/EventImageService.cs` で参照。
  PNG 実体は `dotnet run --project ctex-to-png -- events` で `.ctex` を変換し `tools/extracted/images/events_png/` に生成する
- `ancient_images.json` — Ancient ID（接頭辞なし大文字、例 `OROBAS`）→ 画像のソース相対パス（`ancients_png/` 基準、`_placeholder` 付き、例 `orobas_placeholder.png`）。
  extractor が `tools/extracted/images/ancients/` の `*_placeholder.png.import` をスキャンして生成（汎用フォールバックの `under_construction` は除外、画像未提供の `NEOW`/`TEZCATARA` は未収録）。`Services/AncientImageService.cs` で参照。
  PNG 実体は `dotnet run --project ctex-to-png -- ancients` で `.ctex` を変換し `tools/extracted/images/ancients_png/` に生成する
- `card_related.json` — カードがホバー表示する関連カード（DLL の `get_ExtraHoverTips`、カードのみにフィルタ）。例: `CARD.ACCURACY` → `[CARD.SHIV]`。`GetRelatedCards` / `GetCreatedByCards`（逆引き）で参照
- `card_tags.json` — カード ID → タグ名の配列（タグの無いカードは未収録）。現状のタグは `Tarot` のみ（22 枚＝大アルカナ）。
  根拠は静的クラス `Entities.Cards.TarotCards` の `get_All`（`ModelDb.Card<T>()` の総称引数）で、
  神話化（`MythicFormPower.BeforeHandDraw`）がランダム生成に使う集合そのもの（extractor が呼び出しの有無を検証し、崩れたら警告）。
  `Tarot` は `CardTag` enum ではなく `HoverTips.StaticHoverTip` のツールチップ定数なので、カード個別のタグからは引けない。
  「喜び」（`CARD.JOY`）と「ザ・ショット」（`CARD.THE_SHOT`）は `TarotCards.All` に無く**非該当**。
  StS2Shared に読むサービスは無く、Web サイト（MemomemoSts2）の取り込みが参照する
- `keyword_dev_notes.json` — DLL 隣の `sts2.xml`（v0.107.1 から公開される .NET XML ドキュメント）の `<summary>` を抽出した開発者ノート。
  `{接頭辞}.{ID}` → 英語 summary（`<see cref>` は短縮クラス名に解決）。接頭辞は `AFFLICTION`/`ENCHANTMENT`（→ `CamelToUpperSnake` した ID、ローカライズ ID と一致）、
  `POWER`（同上）、`ENUM.{EnumType}.{Field}`（`Core.Entities.Cards.*` のフィールドのみ。`Mock*`/`Deprecated*`・ネスト型は除外）。
  個別カード/レリックは sts2.xml のドキュメント化が僅少なため対象外（`card_database` 等の IL 抽出は置き換えない）。
  `KeywordDatabaseService` が読み、`KeywordEntry.DevNoteEn`（Affliction/Enchantment エントリに付与）と
  `GetPowerNotes()`/`GetEnumNotes()`（ローカライズの無い Power/enum のメモ専用 `DevNote` エントリ）で公開

**ポーション系 JSON（card-type-extractor 生成、`Resources/{version}/`）**
- ポーションはカード・レリックと同一の IL パターンで DLL に格納される。extractor は名前空間 `MegaCrit.Sts2.Core.Models.Potions`
  のクラスを直接列挙し（`Mock*` / `Deprecated*` 除外）、各 ID は接頭辞なし大文字（例 `FIRE_POTION`、ローカライズの `potions.json` キーと一致）。
- `potion_rarities.json` — ポーション専用 enum `MegaCrit.Sts2.Core.Entities.Potions.PotionRarity`（`Common`/`Uncommon`/`Rare`/`Event`/`Token`/`Potency`、
  カード・レリックの共有 `Rarity` enum とは別物）を `get_Rarity` の `ldc.i4 + ret` から引く。enum 駆動のため Title case に正規化して出力
- `potion_stats.json` — `.ctor` のフィールド代入（`stfld` / `set_Xxx`）と `get_CanonicalVars`（`newobj XxxVar`）から得たキャノニカル変数（card/relic と同ロジック）
- `potion_characters.json` — `*PotionPool`（`SharedPotionPool` / 各キャラ / `EventPotionPool` / `TokenPotionPool`）の `GenerateAllPotions` / `GetUnlockedPotions` IL を
  generic `Add<T>()` と `newobj` 双方から走査し、プール由来の出所を `Shared` / キャラ名 / `Event` / `Token` で付与（優先順 Shared > Event > Token > 各キャラ）。
  注: 現バージョンではキャラ専用プールは空で標準ポーションは全て `Shared`。どのプールにも属さない特殊・生成系ポーションは未収録（将来プールが埋まれば自動で拾う）
- `potion_images.json` — ポーション ID（例 `FIRE_POTION`）→ 画像のソース相対パス（`potions_png/` 基準、例 `fire_potion.png`）。
  extractor が `tools/extracted/images/potions/` の `.png.import` をスキャンして生成。ルート直下を優先し、
  無ければサブフォルダを探索する（v0.109.0 で本体画像が `large/` へ移動したため。値は `large/fire_potion.png` 形式）。
  PNG 実体は `dotnet run --project ctex-to-png -- potions` で `.ctex` を変換し `tools/extracted/images/potions_png/` に生成する
- `potion_database.json` — ポーションの EN/JP 表示名（`POTION.` 接頭辞）。ローカライズの `{ID}.title` から生成
- `potion_descriptions.json` — ポーションの EN/JP 説明文（生テキスト＝タグ・`{Var}` 保持）。ローカライズの `{ID}.description` から生成
- `potion_descriptions_resolved.json` — `{Var}` を `potion_stats.json` の値で実数解決（色タグ保持）。`relic_descriptions_resolved.json` と同方式

**モンスター戦闘 JSON（card-type-extractor 生成、`Resources/{version}/`）**
- `monster_combat.json` — モンスターの HP・ムーブ・インテント種別・ダメージ/ブロック値・開始パワー。
  各 `Models.Monsters` クラスの IL から抽出する（spirecodex.com/encounter 相当のデータ）。
  - HP: `get_MinInitialHp`/`get_MaxInitialHp`（`AscensionHelper.GetValueIfAscension(level, asc, base)` の呼び出し直前の ldc.i4 列で base=末尾・asc=中間、または単一 ldc=base。
    呼び出し後の補正項（ドレッドモードの `+ IsDread ? n : 0`）は見ない）
  - ムーブ: `GenerateMoveStateMachine()` の `new MoveState("X_MOVE", Cb, new 〇〇Intent(dmg[,hits]), ...)`。
    `ldstr` の id から `_MOVE` と連番（`THRASH2`・`TACKLE_3`・`JAB_MOVE_2`＝同じ技の 2 個目以降のステート）を剥がす
    （`MonsterMoveGraph.MoveId`。ローカライズ `monsters.json` の `{ID}.moves.{KEY}` と一致。ゲームの図鑑
    `GenerateBestiaryMoveList` も連番付きを重複として扱う）。
    インテント種別は MoveState ctor 引数の `newobj`（Single/MultiAttackIntent→ATTACK, Buff/Defend/Debuff/Stun…）
  - ダメージ/連撃: attack intent ctor 引数（getter or リテラル）。ブロック/付与パワー: ムーブ本体（async → 入れ子 `<Cb>d__N.MoveNext`）の `GainBlock` / `PowerCmd.Apply<Power>`
  - 開始パワー: `AfterAddedToRoom`（async）の `PowerCmd.Apply<Power>` 総称引数
  - 動的値（`Func`/計算式）はフィールド省略（欠損）で出力しページ側フォールバック。`MonsterCombatService` が読む
- `monster_move_graph.json` — モンスターの行動遷移グラフ（どの技の次に何を使うか）。`GenerateMoveStateMachine()` の IL を
  抽象実行（スタック＋ローカル変数。前方分岐は合流点でマージ）して復元する。実装は `card-type-extractor/MonsterMoveGraph.cs`。
  - `states`: `{ステートID: {type, …}}`。`move`（`move`＝`monster_combat.json` のムーブ id、`next`＝次のステート、
    `mustPerformOnce`）／`random`（`RandomBranchState`。`branches[]` に `weight`・`repeat`＝`MoveRepeatType`
    〔`CanRepeatForever`/`CanRepeatXTimes`＋`maxRepeats`/`CannotRepeat`/`UseOnlyOnce`〕・`cooldown`）／
    `conditional`（`ConditionalBranchState`。上から順に最初に真の分岐。`conditionHint`＝条件ラムダが参照するメンバー名など）
  - `initial`: 初手の候補。エンカウンターが個体ごとに変える場合は `when` 付きで複数（例 `kin_follower` の `Index=0`）
  - `unreachable`: 初手から辿れないステート（スタン・復活など、パワーや `SetMoveImmediate` で外から設定される行動。未使用の残骸も含む）
  - `externalTransitions`: モンスター自身が `SetMoveImmediate`/`ForceCurrentState` を呼ぶ（フェーズ移行あり）
  - `hiddenInBestiary`: `ShouldShowMoveInBestiary` がゲーム内図鑑で隠す技、`inherits`: ステートマシンを持たない派生（親の id）
  - 条件ラムダ・非定数の重みは中身を解釈せず「ヒント文字列」で出す（`conditionHint`/`weightHint`/`when`）。
    その意味は下の `monster_move_patterns.json` の `labels` で注記する。**ゲーム更新でヒント文字列が変わったら `labels` のキーも追従させる**
    （extractor は警告しない。MemomemoSts2 側は未注記の条件を「条件付き」と表示する）
  - 調査用: `-- --dump-il <型名> [メソッド名正規表現]`（入れ子型を含む IL 逆アセンブル）、`-- --find-callers <メンバー名正規表現>`
  - `MonsterMovePatternService` が読み、表示用の「流れ」（初手から辿った行・分岐の選択肢・特殊な状況の行）に並べ替える
    （アプリの敵情報が使用）。Web サイト（MemomemoSts2）の取り込みも参照し、同じ並べ替えを `services/MovePattern.php` が行う。
    **並べ方・文言を変えるときは C#・Swift（`MovePattern.swift`）・PHP の 3 実装を揃える**（Swift はゴールデンテストで検証）
- `monster_move_patterns.json`（**手動管理**・バージョン非依存 = `Resources/` 直下）— 行動パターンの手動注記。モンスター id ごとに
  `patternEn`/`patternJa`（自然文の補足。`MonsterCombatService.GetMovePattern` が読む）、
  `labels`（`monster_move_graph.json` のヒント文字列 → `{ja,en}` の文言）、
  `triggers`（`unreachable` のステート → それが起きる条件 `{ja,en}`）、`ignore`（表示しない未使用ステート）、
  `moveNames`（ゲームのローカライズに技名が無いムーブ。図鑑で隠される内部ムーブなど。公式名が別キーにあるものは
  `{"loc": "FOGMOG.moves.SWIPE"}` でそのキーを指し、読む側が `monsters.json` の `{loc}.title` を引く＝**公式テキストは写さない**
  （本ファイルは自作テキストとして配布ビルドにも埋め込むため）。無いものは独自訳の `{ja,en}`。`MonsterCombatService.GetMoveName` と MemomemoSts2 の取り込みがローカライズの次に参照）を持つ。
  遷移そのものは自動抽出なので、ここに書くのは条件の意味とステートマシン外のフェーズ移行だけ

**ローカライゼーション JSON（バージョン管理 = `Resources/{version}/localization/{eng,jpn}/`）**
- `relics` / `card_keywords` / `afflictions` / `enchantments` / `encounters` / `acts` / `events` / `ancients` / `potions` / `rest_site_ui` / `monsters` / `intents` / `powers` の各 `.json`。
  `tools/extracted` はゲーム更新時に内容が変わるため、card-type-extractor が抽出時に各バージョンフォルダへ**生のままコピー**して版を固定する。
  読み込みは各サービス（`KeywordDatabaseService` / `EncounterDatabaseService` / `AncientDatabaseService` / `CardDatabaseService` / `RestSiteOptionService`）が
  `ResourceResolver.ResolveVersioned(asm, "localization.{lang}.{file}.json")` で最新版を解決する。
  （`rest_site_ui.json` の `OPTION_{ID}.name` は焚き火選択肢の EN/JP 名。`RestSiteOptionService` がラン履歴の `rest_site_choices` 生 ID を日本語名へ解決）
  （`cards.json` はバージョン管理の `card_descriptions.json` / `card_database.json` に移行済み）

**主要サービス**

| ファイル | 役割 |
|---|---|
| `Services/CardDatabaseService.cs` | カード名・説明・コスト・タイプ・シナジー判定。`_regentStarSpend` 等の HashSet はクラス初期化時に一括計算される |
| `Services/EncounterDatabaseService.cs` | エンカウンター・アクト名の EN/JP ルックアップ |
| `Services/MonsterCombatService.cs` | モンスター戦闘データ（`monster_combat.json`）＋行動パターン（`monster_move_patterns.json`）。ムーブ名/インテント名/パワー名/説明は `monsters`/`intents`/`powers` ローカライズから解決。派生モンスターは親の技一覧・技名で補う |
| `Services/MonsterMovePatternService.cs` | 行動パターンの表示用整形（`monster_move_graph.json`＋`monster_move_patterns.json` の `labels`/`triggers`/`ignore`）。敵情報の展開表示が使う |
| `Services/DescriptionFormatter.cs` | `[gold]...[/gold]` 等の BBタグと `{Var:format}` テンプレートを除去・解決 |
| `Services/PotionOddsService.cs` | 次戦闘のポーション報酬ドロップ確率。セーブの `players[].odds.potion_reward_odds_value`（＝現在の実確率そのもの）から算出。エリート +12.5%、White Beast Statue で確定100%。根拠は `docs/potion-drop-odds.md` |
| `CharacterMechanics.cs` | キャラクター × メカニクスのフィルタ定義（`Func<string, bool>` の配列）。Toys のキャラクター概観が参照 |

### データの流れ（共通パターン）

ローカライゼーションデータの読み込みは全サービスで同じパターン：
1. `Assembly.GetExecutingAssembly().GetManifestResourceNames()` でリソース名を検索
2. `GetManifestResourceStream()` でストリームを取得して `JsonDocument.Parse()`
3. `key.EndsWith(suffix)` によるマッチングを使用（LogicalName 付き埋め込みを含む）

バージョン別フォルダ（`Resources/v{version}/`）の JSON は全バージョンが埋め込まれるため、
`Services/ResourceResolver.cs` の `ResolveVersioned()` で `.Resources.v*` のうち**最大バージョン**を選ぶ。
これにより複数バージョン間および同名ローカライズ埋め込み（例 `card_keywords.json`）との衝突を回避する。

### card-type-extractor — メタデータ生成ツール

ゲームの `sts2.dll` の IL を `System.Reflection.Metadata` で直接解析する。

検出対象：
- カードコンストラクタの `ldc.i4` シーケンス → コスト・タイプ・レアリティ
- `get_HasStarCostX` が `ldc.i4.1 + ret`（2バイト）→ X スターコスト
- `get_CanonicalStarCost` が正の整数を返す → 固定スターコスト（1★・2★ 等）
- `get_CanonicalVars` → ダメージ・ブロックのデフォルト値

出力先はすべて `StS2Shared/Resources/`。extractor 実行後に `StS2Shared` を再ビルドすることで埋め込みリソースが更新される。

### 配布モード（一般ユーザー向け self-contained 配布）

開発モードとは別に、ビルド済み exe を GitHub Releases で配布する（詳細設計は `docs/distribution-plan.md`）。

- **アセット解決の 2 段構え**（`StS2Shared/Services/AssetLocator.cs`）:
  開発モード＝exe から親を遡って `tools/extracted` を探す → 配布モード＝
  `%LocalAppData%\SpireScope\assets\v{version}`（最新バージョン）を使う。どちらも無ければ未セットアップ。
- **初回セットアップ**: `SetupWizardForm` → `AssetSetup.RunSetup`（`_staging` へ抽出し成功時のみ
  `v{version}` へ原子 Move）→ `AssetExtractor.ExtractViewerAssets`（カード/レリック/エンチャント/
  ローカライズ/派生テキストの抽出＋**モンスター画像は pck 直読みで Spine レンダリング**して
  `images/monsters/{id}.png` を生成）。
- **配布 publish**: `-p:ExcludeGameText=true` でゲームテキスト埋め込みを除外し、
  `ResourceResolver.OpenText` が「埋め込み → 外部（抽出済みファイル）」の 2 段で解決する。
  タグ `v*` を push すると `.github/workflows/release.yml` が単一 exe を Releases に添付する。
- **注意点（過去に踏んだ罠）**:
  - セットアップ実行中は最終 `v{version}` が未存在。**外部解決（`OpenText`/`AssetLocator`）に頼る
    処理をセットアップ経路に置かない**（例: モンスター ID は `MonsterDatabaseService` ではなく
    pck 直列挙で得る）。
  - 認識器などのアセットディレクトリ参照は**遅延解決**にする（構築時に一度だけ解決すると、
    初回セットアップ完了後もプロセス中は未設定のままになり再起動が必要になる）。

### SpireScope — セーブデータビューア

進行中ランのセーブを読み、デッキ・レリックを表示する。サイドのボタンで複数のサブ概観ウィンドウを開く
（いずれも `DeckOverviewForm` を再利用。カード/レリックは Bitmap に動的描画し、クリックで外部リンクを開く）。
ほかに敵情報（`EncounterOverviewForm`。遭遇済み・次のボスの先読みハイライト＋モンスター画像。行クリックで
その場に展開し、モンスターごとの HP・技・行動パターンを `Rendering/MonsterPatternRenderer` が描く。
未遭遇の出現予定ボスは最初から展開。名前クリックは外部リンク）、HP変動グラフ、
ポーション報酬ドロップ確率（`PotionOddsService`。サイドパネル常時表示、`docs/potion-drop-odds.md`）、
ライブ画面キャプチャ（StS2Capture.Core、`docs/SpireScope-LiveCapture.md`）、初回セットアップウィザードを持つ。
ライブキャプチャの検出結果には spire-codex.com のティアスコアを併記する
（`TierScoreService`。公開 API＋キャッシュ＋埋め込みスナップショットの3段、`docs/SpireScope-TierScores.md`）。
ファイル監視の自動リロードにより、セーブ更新でこれらの表示は自動更新される。

**ライブキャプチャ表示の 2 系統**
- メイン画面右側は `CaptureResultView`（コードオンリー UserControl）。検出したカード/レリック/ポーションを
  画像タイル＋名前＋Tier バッジで表示し、クリックで URL テンプレートのリンクを開く。検出対象外の画面に
  切り替わっても最後の検出を保持し「（前回の検出）」注記を付ける。
- 生の検出リスト（確信度・認識器・距離列）とキャプチャ画像プレビューは `CaptureDiagnosticsForm`
  （サイドボタン「キャプチャ診断」）に分離。性能確認用の診断 UI。
- `CaptureLoop` と Preview Bitmap の所有権は `Form1`。`ApplyResult` が両ビューへ fan-out する
  （診断フォームには非表示中も Preview 参照を毎回差し替える＝破棄済み Bitmap の描画防止）。
  signature 差分抑制・ティア更新/言語切替時の再適用も `Form1` に一本化。

**キャラクター概観（`btnCharacterOverview` → `EnableCharacterMode()`）**
- 1つの `DeckOverviewForm` で5キャラ分を扱う統合フォーム。上部のドロップダウンで「自動（セーブ）」＋5キャラを選択
  （`SetCurrentCharacter` がランのキャラに追従）。
- デッキを**キーワードグループ**で分類して表示（`BuildKeywordGroups` → `ComposeImageKeyword`）。グループ構成は：
  1. キャラ固有メカニクス群（`CharacterMechanics.MechanicsFor(label)` の `Func<string,bool>` フィルタ。カード・レリック両方を振り分け）
  2. **ブロック関連**（`CardDatabaseService.IsBlockGiver`。カードのみのクロス集計グループ）
  3. **プレイすると消滅する**（Power・廃棄・幽体・消滅付与エンチャント＝`IsDisposable`。旧「デッキ枚数理論値」フォームの統合先）
  4. **その他**（どのグループにも属さない残り）
- ブロック関連・消滅グループは**クロス集計**で、メカニクス群と重複するカードをそのまま重複表示する。
  ただし該当カードは `assignedCards` に登録し「その他」からは除外する（重複の二重カウント回避）。
- グループ見出しのカウントは `FormatCardCount`（`N枚中M枚(P%)`）。上部の統計バーは `BuildCharacterStats`。

### ctex-to-png — monsters（モンスター GIF/PNG 生成）

`dotnet run --project ctex-to-png -- monsters` で実行（`MonsterGifGenerator`。
旧 StS2SiteBuilder の `GenerateMonsterGifs` を移設したもの）。

- `monster_names.json` の各モンスター **ID 単位**で
  `tools/extracted/scenes/creature_visuals/{id}.tscn`（モデル→リグ・スキン・アニメ・modulate の権威的マッピング）を
  解決し、idle アニメーションの GIF（192×192、10fps）と PNG を `{id}.gif`/`{id}.png` として
  `tools/extracted/images/monsters/` に自動生成・キャッシュする。
  - `.tscn` は `SpineSprite`（`{rig}_skel_data.tres` 参照 + `preview_skin`/`preview_animation`/`modulate`）か、
    静的 `Sprite2D`（`images/monsters/*_placeholder.png` 等）か、`visible=false`（画像なし）のいずれか。
    `CreatureVisual.cs`（`CreatureVisualParser`）が解析し、`SpineRenderer.Render` がスキン・ティント指定で描画する。
  - これにより**フォルダ名 ≠ ID のリグ**（例 `flyconid`→`flying_mushrooms`、`mysterious_knight`→`flail_knight`＋緑 tint）や、
    **1 リグをスキンで分けるモンスター**（`bowlbug_rock`=skin`rock`/`bowlbug_silk`=skin`web`、`battle_friend_v1/2/3` など）も
    正しい ID 名で画像化される（旧来のフォルダ単位描画では欠落していた）。
  - `crusher`/`rocket` など `visible=false` の内部サブモンスターは画像を生成しない（正当な無画像）。
  - `.tscn` が無い ID は `animations/monsters/{id}/` のフォルダにフォールバックして従来通り描画する。
- キャッシュ済みは入力（`.tscn`／解決先 `.skel.import`／静的 `.ctex`）より GIF/PNG が新しければスキップ。

エンカウンター→モンスターの対応 `encounter_monsters.json`、モンスターの EN/JA 名 `monster_names.json`、
Act→イベントの対応 `event_acts.json`、Act→エンカウンターの対応 `encounter_acts.json` は、
card-type-extractor が DLL のモデルクラス
（`Models.Encounters` / `Models.Monsters` / `Models.Acts`）とローカライズから
バージョンフォルダ（`Resources/{version}/`）へ生成する（`ResourceResolver` で最新を解決）。
`encounter_acts.json` は各 Act クラスの `GenerateAllEncounters()`（ジェネリック `Add<EncounterType>()`）から
アクト別の戦闘エンカウンターを収集し、ID サフィックスで階層分け（`weak`/`normal`/`elite`/`boss`）、
ボス出現順（`get_BossDiscoveryOrder`）を `bossOrder` として持つ。`event_acts.json` と同形式の配列。
`Services/EncounterActService.cs`（`EventActService` のエンカウンター版）で読む。
モンスターは**モデル粒度**の ID 空間（例 `bowlbug_rock`）で、`monster_names` と `encounter_monsters` で共通。
画像は ID をそのまま使うため、Spine フォルダがある ID のみ画像化される。
Spine レンダリングには `StS2Shared.Spine`（`SpineLoader`/`SpineRenderer`/`CreatureVisual`、
`DiskAssetSource` 経由）と `SpineRuntime` プロジェクト（spine-csharp の pure C# ランタイム）を使用する。

### StS2SiteBuilder — 成果物インベントリ CLI

`dotnet run --project StS2SiteBuilder` で `StS2SiteBuilder/out/artifacts.html` を出力する
（`--out <パス>` で変更可。gitignore 対象）。かつては静的サイトジェネレータだったが、
生成サイトの廃止に伴い、ソリューション成果物の全体像を把握するレポートツールへ転換した（サイト生成コードは git 履歴参照）。

- **依存プロジェクトなし**（`AssetLocator` も不使用）。自分の位置から `repoRoot` を計算する
  純粋なディスクスキャナで、`%LocalAppData%` フォールバック罠を構造的に回避する。
- `ArtifactCatalog.cs` — 成果物グループの静的メタデータ（生成元・コマンド・出力先・参照元）。
  **生成コマンドや参照元が変わったらここも更新する。**
- `ArtifactInventory.cs` — 実ファイルスキャン：`Resources/v*/` のバージョン × ファイル presence
  マトリクス（最新版はサイズ・件数つき）、手動管理 JSON、`tools/extracted/images/` の実数と
  `*_images.json` / `monster_names.json` 由来の期待数・欠落一覧。`tools/extracted` 不在時は
  バナーを出して画像セクションを優雅にスキップする。

### ローカライゼーションの構造（ancients.json）

Ancient NPC のデータは `tools/extracted/localization/{eng,jpn}/ancients.json` に格納され、キー構造は：
```
{ANCIENT_ID}.talk.{CHARACTER}.{PAGE}.{MODE}  — 会話テキスト
{ANCIENT_ID}.pages.{PAGE}.description        — ページ説明
{ANCIENT_ID}.pages.{PAGE}.options.{OPT}.title/description  — 選択肢
```

カード授与は `OPTION_POOL_*` 系のキーで表現される（例: `OROBAS.pages.INITIAL.options.OPTION_POOL_3_LOCKED`）。

Ancient の DLL 由来メタデータは card-type-extractor が 2 ファイルに生成する（`Resources/{version}/`）：
- `ancient_options.json` — 各 Ancient の提示プール（レリック/カード。`{ANCIENT_ID}` → `{プール名}` → ID 配列）。
  Ancient クラス（`Models.Events` の Darv/Neow/.../Vakuu）の `get_*Option(s)` IL から `CollectGenericArgRefs` で抽出。`AncientOptionService` が読む。
- `ancient_acts.json` — 各 Ancient の登場アクト（`{ANCIENT_ID}` → `{ "act": 1|2|3 }`）。
  `ActModel.get_AllAncients` から `CollectGenericArgRefs` で抽出（Act1=Neow / Act2=Orobas・Pael・Tezcatara / Act3=Nonupeipe・Tanx・Vakuu）。
  Darv・TheArchitect はどのアクトの AllAncients にも無い特殊扱いで未収録（参照側は null=「その他」）。`AncientActService` が読む。
  コスト・出現重みは DLL に無いため非対象。
  （`AncientEventModel.get_AnyCharacterDialogueBlacklist` は出現可否ではなく汎用ダイアログ選択用フラグ＝抽出対象外）
