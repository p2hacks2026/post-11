# Git LFS の使い方

このリポジトリでは、大きなファイルを共有するために Git LFS を使います。Git にはファイル本体への参照が記録され、本体は LFS の保存先に置かれます。メンバーは各自の環境に Git LFS を導入してください。

## 初回セットアップ

1. [Git LFS 公式サイト](https://git-lfs.com/) の手順に従い、使用する OS に Git LFS をインストールします。
2. ターミナルで次を実行します。通常、この設定は各自の環境で一度だけ必要です。

   ```bash
   git lfs install
   git lfs version
   ```

3. リポジトリを clone します。すでに clone 済みの場合や、ファイルの代わりに小さなテキストが表示される場合は、リポジトリ内で次を実行して本体を取得します。

   ```bash
   git lfs pull
   ```

以降は通常どおり `git pull`、`git add`、`git commit`、`git push` を使えます。LFS のファイルを含む push や pull には、LFS の保存先へのアクセス権とネットワーク接続が必要です。

## 大きなファイルを追加するとき

追加する前に、対象が LFS の追跡設定に含まれているか確認します。

```bash
git lfs track
```

対象が含まれていなければ、チームで共有したいファイルのパスまたは拡張子を指定して登録します。次は拡張子を指定する例です。

```bash
git lfs track "*.psd"
git add .gitattributes
git add path/to/file.psd
git lfs ls-files
git commit -m "Add large file with Git LFS"
git push
```

`.gitattributes` は追跡ルールをメンバー間で共有するため、対象ファイルと一緒にコミットしてください。実際のパスや拡張子は対象に合わせて置き換えます。`git lfs ls-files` で対象が表示されることを確認してください。

すでに通常の Git ファイルとしてコミット済みのものは、追跡ルールを追加しただけでは過去の履歴から移動されません。履歴の書き換えが必要になる場合は、実施前にチームで相談してください。

## 現在の設定について

この文書の作成時点では、リポジトリに共有済みの `.gitattributes` と LFS 管理ファイルは確認できませんでした。別ブランチに設定がある場合はその変更を取り込み、対象を `git lfs track` と `git lfs ls-files` で確認してください。
