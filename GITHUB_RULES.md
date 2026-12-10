# GitHub 運用ルール

このリポジトリに適用する。親ルール: [CLAUDE.md](CLAUDE.md)。

---

## 1. ブランチ

- `main` は常にリリース可能に保つ。変更は `main` から切った**短命なトピックブランチ**で行い、PR で戻す。
- `develop` / `release` ブランチは作らない。リリースはタグ（`v1.2.0`）で管理する。

**ブランチ名:** `<type>/<issue番号>-<内容を表す英語kebab-case>`

```
feat/123-google-oauth-login    fix/456-token-refresh-race
refactor/audio-engine-split    chore/bump-deps
```

`<type>` は §2 のコミット type と同じ語彙。Issue がなければ番号を省略してよい。

### PR を積み上げない

PR の base は常に `main` にする。前の PR のブランチを base にした PR（Stacked Diffs）は出さない。
複数の機能を集めてから `main` に入れる統合ブランチも作らない。

積み上げると、手前を Squash merge（§5）した後に後続を rebase して付け替えることになり、force push が要る。
force push は禁止している（[AI_OPERATIONS_POLICY.md](AI_OPERATIONS_POLICY.md) §3）。
またマージは人の明示指示でしか行わないため、手前が入るまで積み上げが伸び続ける。
実際に Unity 側の積み上げ（#38〜#41、#51〜#54、#56〜#59 など）は1本もマージされず、#61 にまとめて `main` に入れた。
PC 側の積み上げも #63 にまとめた。

前の PR に依存する変更は、次の順で進める。

1. 前の PR のマージを待つ間は、前のブランチから新しいブランチを切って作業してよい。PR はまだ出さない
2. 前の PR が `main` に入ったら、`git fetch` の後 `git merge origin/main` で `main` を取り込む。
   rebase も force push も要らない。衝突したら、`main` 側（前の PR の最終版）を土台に自分の変更を残して解消する
3. base を `main` にして PR を出す。Squash merge なので、取り込みのマージコミットは `main` に残らない

---

## 2. コミット

### 形式

```
<type>: <日本語の一言>

<なぜこの変更が必要か>

<トレーラ>
```

| type | 意味 | | type | 意味 |
|---|---|---|---|---|
| `feat` | 機能追加 | | `docs` | ドキュメントのみ |
| `fix` | バグ修正 | | `style` | 整形のみ |
| `refactor` | 挙動を変えない改善 | | `test` | テスト |
| `perf` | 性能改善 | | `build`/`ci`/`chore` | ビルド・CI・雑務 |

**破壊的変更**は type の後に `!` を付け（`feat!:`）、フッタに `BREAKING CHANGE: <説明>` を書く。**両方**必要。

### 要約行

- 日本語で、「〜を追加」「〜を修正」のような体言止めの**一言**にする（20字程度）
- **scope は付けない**（`docs(claude):` のような括弧は使わない）
- 末尾に句点を付けない
- ファイル名を要約にしない（`auth.ts を更新` は何も説明していない）

### 本文

- **「なぜ」を書く。「何を」は差分が語る。** 何が問題で、この変更で利用者に何が起きるようになるか。
- 1行72字で折り返す。性能改善を主張するなら測定値を添える。

### 1コミット1論理変更

バグ修正と性能改善、整形とロジック変更を混ぜない。
**各コミットの時点でビルドが通る**ようにする（`git bisect` を壊さないため）。

### トレーラ

| トレーラ | 用途 |
|---|---|
| `Refs: #123` / `Closes: #123` | 関連 Issue / この変更で閉じる Issue |
| `Fixes: <短縮SHA> ("<要約行>")` | 過去コミットのバグを直す場合。デグレの起点を追跡可能にする |
| `Assisted-by: Claude Code (<model-id>)` | **AI が生成に関与したコミットに必ず付ける**（Linux カーネルの規約） |
| `BREAKING CHANGE: <説明>` | 破壊的変更 |

```
fix: 復帰直後のログアウトを修正

更新タイマーを発行時刻から数えていたため、スリープから戻ると
期限切れのトークンで動き、ログアウトしていた。期限時刻から数える。

Fixes: a1b2c3d4e5f6 ("feat: トークンの自動更新を追加")
Closes: #456
Assisted-by: Claude Code (claude-sonnet-5-5)
```

---

## 3. プルリクエスト

### サイズ

**1 PR ＝ 1機能**を基準にする。人が1回の確認手順で確かめられ、壊れたら丸ごと戻せる単位にする。

Google の基準（100行程度が適正、1000行は過大）は、人が全行を読むレビューを前提にしている。
このリポジトリは人の承認を必須にせず、AI のセルフレビューと人の動作確認で品質を担保する（§4）。
そのため行数ではなく、確かめられる単位で区切る。

**製品コードが 2,000 行を超えたら、PR の説明に「分けなかった理由」を書く。** 分割は強制しない。
理由のない 2,000 行超の PR は、大きすぎるという理由だけで差し戻してよい。分けるときも積み上げない（§1）。

行数は**製品コード**（アプリとして動く手書きのコード）の追加＋削除で数える。次は数えない。

- Unity エディタが書き出すファイル: `.unity` `.prefab` `.asset` `.meta` `.mat` `.inputactions`、`unity/ProjectSettings/`
- 外部から取り込んだもの: `unity/Assets/Samples/`、`unity/Assets/TextMesh Pro/`、`unity/Assets/TutorialInfo/`、ロックファイル
- テスト（`Tests/`、`tests/`）と文書（`.md`）
- 移動しただけのファイル（git がリネームとして検出するもの）

次のコマンドの `insertions` と `deletions` の合計が製品コードの行数になる（bash・PowerShell 共通。先に `git fetch` する）。

```
git diff --shortstat origin/main... -- . ':!*.unity' ':!*.prefab' ':!*.asset' ':!*.meta' ':!*.mat' ':!*.inputactions' ':!*.md' ':!*Tests/*' ':!*tests/*' ':!*.lock' ':!*lock.json' ':!unity/ProjectSettings' ':!unity/Assets/Samples' ':!unity/Assets/TextMesh Pro' ':!unity/Assets/TutorialInfo'
```

大きな PR は、中のコミットを1論理変更ずつに分ける（§2）。レビューはコミット単位で読める。

分割の指針: 既存コードのリファクタリングと機能追加は分ける。不要コードの削除も混ぜず別 PR にする。
この PR で書いたコードの整理（[CLAUDE.md](CLAUDE.md) §2）は同じ PR でよい。差分は `main` との差なので、整理しても行数はほとんど増えない。

### タイトルと説明

- **タイトルはコミットの要約行と同じ `<type>: <日本語の一言>`**（Squash 時にそのままコミットメッセージになるため）
  - 例: `feat: 頬杖の検出を追加`
- 説明は [PULL_REQUEST_TEMPLATE.md](PULL_REQUEST_TEMPLATE.md) に従う。
  **なぜ / 何を / 人が確認する手順 / 見てほしい点**を必ず書く
- 作業中は **Draft PR** で出す

### 出す前のセルフチェック

- [ ] `main` の最新を取り込み、衝突を解消した
- [ ] ビルド／型チェック／lint が通る
- [ ] `/code-review`（Codex は `/review`）を実行し、指摘と対応を PR に書いた
- [ ] 差分を通読し、デバッグ出力・コメントアウト・秘密情報が残っていない
- [ ] 変更箇所のリファクタリングを済ませた（[CLAUDE.md](CLAUDE.md) §2）
- [ ] 仕様・ドキュメントへの影響を同じ PR で更新した
- [ ] 製品コードが 2,000 行を超えたら、分けなかった理由を PR に書いた（§3）

---

## 4. レビュー

**人の承認は必須にしない。** 品質は必須チェック（§5）と AI のセルフレビューで担保し、マージは人が行う。
Claude は PR を出す前にセルフレビューし、指摘と対応を報告する。

### 合格基準（Google の Standard of Code Review）

> 完璧でなくとも、**システム全体のコードの健全性を確実に改善するなら承認する。**

完璧を求めない。「より良いコード」があるだけで「完璧なコード」は存在しない。
ブロックしてよいのは、そのままマージするとコードの健全性が**下がる**場合だけ。

意見が割れたときの優先順位:
1. **技術的事実とデータ** > 個人の意見
2. スタイルは**スタイルガイド**、規定がなければ**既存コードの慣習**に従う
3. 妥当な選択肢が複数あり作者が妥当性を示したなら、**作者の選択を尊重する**

Claude が指摘し、人が根拠を示して反論した／同じ指示を繰り返した場合は、**人の判断に従う**。

### コメントの書き方

- **人ではなくコードに向けて書く** — ❌「なぜスレッドを使ったの？」→ ✅「この並行処理は性能上の利点がない割に複雑さを増やしている」
- **理由を書く。** 解決策を出しすぎず、問題の指摘に留める判断も持つ
- **コードが読めないとき、コメントでの説明で済ませない。** コード自体を読みやすく直す

### 重要度ラベル（必須）

| 接頭辞 | 意味 |
|---|---|
| `Blocking:` | 直るまで承認できない |
| `Question:` | 意図を知りたい。回答次第で判断 |
| `Suggestion:` | 提案。採用は任意だが返答はほしい |
| `Nit:` | 些細。**承認は妨げない** |
| `FYI:` | 情報共有のみ。**対応不要** |

---

## 5. マージと保護設定

### マージ方法

- **Squash and merge のみ**（ルールセットとリポジトリ設定で強制）。`main` を「1変更1コミット」に保つ。
  コミットメッセージは PR タイトル（§2 の形式）＋説明の要点にする。
  GitHub が並べる `* fix typo` の羅列をそのまま残さない。
- マージ後のブランチは自動で削除される。

### ルールセット（`protect-main`）

`main` は GitHub のルールセットで保護する。正は GitHub 側の設定で、以下は要約。

- PR 必須。人の承認数は 0
- 必須チェック: `checks`（下記 CI）
- force push・ブランチ削除の禁止。管理者も例外にしない

### CI

- `checks` ワークフロー（`.github/workflows/checks.yml`）が、PR と `main` への push で次を確認する:
  Unity の `.meta` の過不足、50MB を超えるファイル、秘密情報（gitleaks）
- Unity のコンパイル・テストは未導入。導入するときは `main` への push 後に実行し、PR を待たせない
- **CI の失敗は根本原因を直す。** 警告の無効化・握りつぶしは不可。
- 秘密情報は GitHub Secrets に置き、ログに出力しない。

---

## 6. Issue

- **バグ**: 再現手順 / 期待する挙動 / 実際の挙動 / 環境
- **要望**: 解決したい課題から書く。解決策から書き始めない
- ラベルで種別（`bug` / `feature` / `refactor` / `docs`）を管理する
- PR の `Closes: #123` で閉じる。Issue のない小さな変更は PR だけでよい

---

## 7. Claude Code 運用

- コミット・プッシュ・PR 作成は確認なしで行ってよい（[AI_OPERATIONS_POLICY.md](AI_OPERATIONS_POLICY.md) §2）。
- **マージは、ユーザーの明示的な指示があるときだけ。**
- `main` にいる状態で変更を求められたら、**先にブランチを切る**。
- PR 作成には `gh` CLI を使う。
- PR 説明には **人が行う動作検証の手順**を必ず書く（[CLAUDE.md](CLAUDE.md) §3）。
- 大きな変更は、**実装したセッションとは別のセッション／サブエージェントでレビューさせる**。
  自分が書いたコードには判断が甘くなるため、差分だけを見る新しいコンテキストが有効。

---

## 8. 新規リポジトリのセットアップ

1. `main` を作成し、`README.md` と `.gitignore` を置く
2. [PULL_REQUEST_TEMPLATE.md](PULL_REQUEST_TEMPLATE.md) を `.github/pull_request_template.md` にコピー
3. `.github/workflows/` に CI（lint / 型チェック / ビルド）を追加
4. §5 のルールセットを設定
5. プロジェクト固有の規約だけを `CLAUDE.md` に書く（共通ルールは継承されるので**重複させない**）
6. 依存の初期選定は [CLAUDE.md](CLAUDE.md) §5 に従う（安定版の最新。実際に調べてから決める）

---

## 出典

[Linux: Submitting patches](https://docs.kernel.org/process/submitting-patches.html) /
[Google: Standard of Code Review](https://google.github.io/eng-practices/review/reviewer/standard.html) /
[Google: Code Review Comments](https://google.github.io/eng-practices/review/reviewer/comments.html) /
[Google: Small CLs](https://google.github.io/eng-practices/review/developer/small-cls.html) /
[メルカリ: レビュープロセスの統制](https://engineering.mercari.com/blog/entry/20211213-8f5f5a5aee/) /
[Anthropic: Best practices for Claude Code](https://code.claude.com/docs/en/best-practices) /
[Conventional Commits v1.0.0](https://www.conventionalcommits.org/en/v1.0.0/)
