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

### 大きな変更は積み上げて出す（Stacked Diffs）

1つの大きな変更は、依存関係のある複数の小さな PR に分割する。
メルカリの事例では最大 PR が 40% 縮小し、レビュー期間が 7% 短縮された。

```
main ─ feat/123-a-schema ─ feat/123-b-repository ─ feat/123-c-handler
```

各 PR の base は1つ前のブランチにし、PR 説明に依存関係を書く。
手前がマージされたら後続を rebase して base を `main` に付け替える。
（頻繁な rebase を伴うため、単独の実装者が作業する場合に限る）

---

## 2. コミット

### 形式（Conventional Commits）

```
<type>(<scope>): <要約>

<なぜこの変更が必要か>

<トレーラ>
```

| type | 意味 | | type | 意味 |
|---|---|---|---|---|
| `feat` | 機能追加 | | `docs` | ドキュメントのみ |
| `fix` | バグ修正 | | `style` | 整形のみ |
| `refactor` | 挙動を変えない改善 | | `test` | テスト |
| `perf` | 性能改善 | | `build`/`ci`/`chore` | ビルド・CI・雑務 |

`scope` は変更範囲を表す名詞（任意）: `fix(auth):`
**破壊的変更**は type の後に `!` を付け（`feat(api)!:`）、フッタに `BREAKING CHANGE: <説明>` を書く。**両方**必要。

### 要約行

- **命令形**で書く（`fix token refresh race`。`fixed` / `fixes` / `token refresh fix` は不可）
- 接頭辞込みで **72字以内**、末尾にピリオドを付けない
- ファイル名を要約にしない（`update auth.ts` は何も説明していない）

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
fix(auth): resume session before the refresh timer fires

The refresh timer was scheduled from the token's issued-at time, so a
suspended tab woke up with an already-expired token and logged the user
out. Schedule from expires-at and clamp the delay to 5s minimum so a
clock skew cannot cause a busy loop.

Fixes: a1b2c3d4e5f6 ("feat(auth): add silent token refresh")
Closes: #456
Assisted-by: Claude Code (claude-opus-5)
```

---

## 3. プルリクエスト

### サイズ

Google の基準では **100行程度が適正、1000行は過大**。実務上は
**400行超で分割を検討し、600行超は原則分割する**（自動生成ファイルは除外可、その旨を明記）。
小さい PR はレビューが速く・丁寧になり、バグが入りにくい。
**大きすぎるという理由だけで差し戻してよい。**

分割の指針: リファクタリングと機能追加は分ける。不要コードの削除も混ぜず別 PR にする。

### タイトルと説明

- **タイトルは `<type>(<scope>): <日本語の要約>`**（Squash 時にそのままコミットメッセージになるため）
  - type は §2 と同じ語彙。scope は省略してよい
  - 要約は「〜を追加」「〜を修正」のような体言止めで、20字程度
  - 例: `feat(gesture): 頬杖の検出を追加`
- 説明は [PULL_REQUEST_TEMPLATE.md](PULL_REQUEST_TEMPLATE.md) に従う。
  **なぜ / 何を / 人が確認する手順 / 見てほしい点**を必ず書く
- 作業中は **Draft PR** で出す

### 出す前のセルフチェック

- [ ] `main` の最新を取り込み、衝突を解消した
- [ ] ビルド／型チェック／lint が通る
- [ ] 差分を通読し、デバッグ出力・コメントアウト・秘密情報が残っていない
- [ ] 変更箇所のリファクタリングを済ませた（[CLAUDE.md](CLAUDE.md) §2）
- [ ] 仕様・ドキュメントへの影響を同じ PR で更新した
- [ ] 400行超なら、分割できないか検討した

---

## 4. レビュー

**承認者は人。Claude は PR を出す前にセルフレビューし、指摘と対応を報告する。**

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

- **Squash and merge を既定**とし、`main` を「1変更1コミット」に保つ。
  コミットメッセージは PR タイトル（Conventional Commits 形式）＋説明の要点にする。
  GitHub が並べる `* fix typo` の羅列をそのまま残さない。
- 各コミットを個別に revert / bisect したい場合のみ **Rebase and merge**。Merge commit は使わない。
- **マージ後はブランチを削除する。**

### Branch Protection（`main` に設定）

| 設定 | 値 |
|---|---|
| Require a pull request before merging | ✅ |
| Require approvals | 1（**人の承認**。単独開発なら外してよいが、PR を出してセルフレビュー後にマージする運用は守る） |
| Dismiss stale approvals when new commits are pushed | ✅ |
| Require status checks to pass | ✅（lint / 型チェック / ビルド） |
| Require branches to be up to date before merging | ✅ |
| Require linear history | ✅ |
| Include administrators | ✅ |
| Allow force pushes / deletions | ❌ |

### CI

- PR に対して **lint / 型チェック / ビルド**を自動実行する。テストはプロジェクトに存在する場合のみ。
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
4. §5 の Branch Protection を設定
5. プロジェクト固有の規約だけを `CLAUDE.md` に書く（共通ルールは継承されるので**重複させない**）
6. 依存の初期選定は [CLAUDE.md](CLAUDE.md) §5 に従う（安定版の最新。実際に調べてから決める）

---

## 出典

[Linux: Submitting patches](https://docs.kernel.org/process/submitting-patches.html) /
[Google: Standard of Code Review](https://google.github.io/eng-practices/review/reviewer/standard.html) /
[Google: Code Review Comments](https://google.github.io/eng-practices/review/reviewer/comments.html) /
[Google: Small CLs](https://google.github.io/eng-practices/review/developer/small-cls.html) /
[メルカリ: Stacking手法のケーススタディ](https://engineering.mercari.com/blog/entry/20231209-git-branch-strategy-stacked-diffs-case-study/) /
[メルカリ: レビュープロセスの統制](https://engineering.mercari.com/blog/entry/20211213-8f5f5a5aee/) /
[Anthropic: Best practices for Claude Code](https://code.claude.com/docs/en/best-practices) /
[Conventional Commits v1.0.0](https://www.conventionalcommits.org/en/v1.0.0/)
