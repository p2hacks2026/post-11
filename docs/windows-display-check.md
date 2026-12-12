# Windows の画面共有を PICO で確認する

Inspire では、Windows が認識している画面を1枚ずつ PICO に表示します。ノート PC の内蔵画面だけなら1窓、内蔵画面と HDMI モニターを「拡張」で使う場合は2窓が期待結果です。

## PC 画面追従ブランチでデモする

`feat/pc-screen-camera-follow` には、PICO の PC 画面追従と、Windows 送信アプリのソフトウェアエンコードへの自動切り替えが入っています。デモではこのブランチから両方をビルドします。

```powershell
git fetch origin
git switch feat/pc-screen-camera-follow
git pull --ff-only origin feat/pc-screen-camera-follow
```

ブランチの更新が成功したら、[送信アプリを用意する](#送信アプリを用意する) と [PICO に APK を入れる](#pico-に-apk-を入れる) に進みます。PICO で Inspire を開き、画面共有が始まったら「設定 → 開発者 → PC の画面を追従」を「入」にします。HDMI を拡張した状態で、2枚の映像が更新され、頭を向けた方向についてくることを確認してください。

Windows 送信アプリと PICO 用 APK は別々の成果物です。別のブランチの APK を使う場合も、画面共有の通信仕様が同じなら修正版の Windows 送信アプリと組み合わせられます。Windows 側を別のブランチでビルドし直す場合は、そのブランチにもエンコードの修正を取り込みます。同じ作業フォルダーで `build.bat` を実行すると、出力先の `windows/KomariWinLink/publish/KomariWinLink.exe` は現在のソースで上書きされます。

## GPU エンコードの修正版をソースから試す

Windows のリポジトリのルートで、修正コードが入っているブランチに切り替えます。PICO の確認には、前回使った `00dc930` の APK を使えます。

```powershell
git fetch origin
git switch fix/windows-encoder-fallback
```

以下の手順で USB 接続とビルドを済ませ、「2. 内蔵画面から順に試す」の HDMI 接続済みのケースを確認してください。

## 1. 確認に使う版と USB 接続をそろえる

1. チームで確認に使う `KomariWinLink.exe` と PICO 用 APK の組み合わせをそろえます。それぞれのビルド元コミットか配布ファイル名を記録してください。既に起動している KomariWinLink は終了してから、新しい版を起動します。
2. Windows に Android SDK Platform-Tools を入れ、`adb.exe` があるフォルダーを `PATH` に追加します。PowerShell を開き直し、`Get-Command adb.exe` で見つかることを確認します。KomariWinLink の検索先は標準の Android SDK フォルダーと `PATH` です。 [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools)
3. PICO の USB デバッグを有効にし、データ通信対応の USB ケーブルで PC につなぎます。PICO に許可ダイアログが出たら承認します。PowerShell で `adb devices -l` を実行し、USB 接続の PICO が `device` と表示されることを確認します。

### PowerShell で接続先を指定する

Wi-Fi ADB や別の Android 端末が一覧にある場合、接続先の指定が必要です。KomariWinLink は端末指定なしで `adb reverse` を呼び、その失敗理由をコンソールに表示しません。同じ PowerShell で次を実行し、そこから送信アプリを起動すると、KomariWinLink が呼ぶ ADB も USB 側の PICO を選びます。 [ADB の端末指定](https://developer.android.com/tools/adb#directingcommands)

```powershell
adb devices -l
# 一覧の左端に出た USB 接続の PICO のシリアルに置き換える
$picoSerial = 'USB側のPICOのシリアル'
$env:ANDROID_SERIAL = $picoSerial
adb -s $picoSerial get-state
```

`get-state` の期待結果は `device` です。以下のコマンドも、この PowerShell で実行します。

### 送信アプリを用意する

送信アプリをビルドするには、.NET 11 SDK を用意し、リポジトリのルートで次を実行します。 [Windows 版の準備](https://github.com/p2hacks2026/post-11/blob/main/windows/README.md)

```powershell
.\windows\KomariWinLink\build.bat
```

### PICO に APK を入れる

APK を自分で用意する場合は、Unity で `unity` を開き、`KomariAR → Build → Build APK` を実行します。ビルド後、リポジトリのルートで次を実行します。 [Unity プロジェクトの準備](https://github.com/p2hacks2026/post-11/blob/main/unity/README.md)

```powershell
adb -s $picoSerial install -r .\unity\Builds\KomariAR-WindowPrototype.apk
```

`INSTALL_FAILED_UPDATE_INCOMPATIBLE` が出て署名が異なると表示されたら、既存アプリと同じ署名の APK を使ってください。別の PC で作った APK など、署名が異なる版を使う場合は、PICO 上の既存の Inspire をアンインストールしてから入れ直します。**アンインストールすると、その PICO に保存されているアプリデータが消えます。** データを消してよい場合だけ実行してください。 [Android アプリの署名と更新](https://developer.android.com/studio/publish/app-signing)

## 2. 内蔵画面から順に試す

送信アプリは、接続先を設定した PowerShell で、リポジトリのルートから起動します。

```powershell
.\windows\Windowsの画面をPICOに映す.bat
```

各ケースで、送信アプリの黒い画面に `PICO connected` が出たあと、画面 ID ごとに `display … sending …` が出るかを見ます。このログは送信開始を示します。**成功と判断するには、20秒以上にわたって再起動が繰り返されず、PICO を装着して対象の窓すべての映像が更新されることを確認してください。** 画面ごとにマウスやウィンドウを動かすと、映像が止まっているか分かります。

| ケース | 操作 | 期待結果 |
| --- | --- | --- |
| ノート PC の内蔵画面のみ | 外部画面を外すか、`Win + P` で「PC 画面のみ」を選びます。送信アプリを起動し、PICO で Inspire を開きます。 | 内蔵画面の窓が1枚出ます。PC 上でウィンドウを動かすと、PICO の映像も更新されます。 |
| HDMI 接続済みで起動 | HDMI をつなぎ、`Win + P` で「拡張」を選びます。「設定 → システム → ディスプレイ」で、画面1と画面2を確認してから、送信アプリと Inspire を起動します。 | 内蔵画面と HDMI の映像が、別々の窓として2枚出ます。PC のウィンドウを画面間で移動すると、PICO でも対応する窓に映ります。 |
| 起動中に HDMI を追加 | 内蔵画面が PICO に映っている状態で HDMI をつなぎ、「拡張」を選びます。 | 接続したまま2枚目が現れ、2枚とも映像が更新されます。送信アプリは画面構成を約2秒ごとに確認します。 |

PICO の画面共有の窓は、メイン画面を基準に左右へ離れて並びます。正面に1枚しか見えない場合は左右を見回し、PICO の「設定 → 接続」で「表示中」の枚数を確認してください。「閉じたもの」がある場合は「閉じたディスプレイを出し直す」で戻せます。

HDMI なしで2枚を試す場合は、Windows の Virtual Driver Control で仮想モニターを1枚追加し、「拡張」を選びます。Windows のディスプレイ設定に2枚が出たら、HDMI のケースと同じ方法で確認できます。 [仮想モニターの導入手順](https://github.com/p2hacks2026/post-11/blob/main/windows/README.md#vr-の中に拡張ディスプレイを増やす)

## 3. 止まった箇所を確認する

送信アプリを起動したまま ADB を実行する場合は、別の PowerShell で `$picoSerial` に同じ USB 側のシリアルを設定してください。

| 観察結果 | 次に確認すること |
| --- | --- |
| Windows のディスプレイ設定に2枚目がない | Windows で HDMI または仮想モニターを認識できるか確認します。 |
| `adb devices` の一覧が空、または `offline` | PICO の USB デバッグ、ケーブルと USB ポートを確認し、つなぎ直します。 |
| `adb devices` に `unauthorized` が出る | PICO 内で USB デバッグの許可ダイアログを承認します。 |
| `adb devices` に PICO が `device` と出るが、`PICO connected` が出ない | Inspire を開いていることを確認します。`adb -s $picoSerial reverse --list` で両端が `tcp:47800` の行を確認します。行がなければ `adb -s $picoSerial reverse tcp:47800 tcp:47800` を実行し、Inspire を開き直します。 |
| `could not listen on port 47800` が出る | 以前起動した送信アプリが残っていないか確認し、閉じてから使いたい版を起動します。 |
| `PICO connected` のあとに `could not start sending` が出る | 画面の取り込みまたはエンコードの初期化に失敗しています。エラー全文、画面番号、解像度を共有してください。 |
| `display … sending` のあとに `encoder failed` → `restarting` が繰り返される | 送信開始後のエンコード失敗です。`00dc930` では Intel Iris Xe で `ProcessOutput` の `E_UNEXPECTED` が報告されています。エラー、画面 ID、エンコーダー名、何秒ごとに繰り返すかを共有してください。 |
| 送信開始後にエラーが繰り返されず、PICO に窓が足りない、黒い、または止まる | PICO の「設定 → 接続」に表示された枚数と、窓ごとの映像の状態を記録してください。スクリーンショットが黒い場合は、PICO を装着して確認します。 |

ソフトウェアへ自動で切り替える修正版を確認するときは、GPU で失敗した画面で `restarting with software encoding` → `sending … (software)` と進むことを確認します。そのあと、2窓とも映像が更新され続ければ成功です。

## 4. 結果をメンバーに共有する

同じ書式で、成功した PC と失敗した PC の両方の結果を残してください。ログに載る端末のシリアル番号は伏せて構いません。

```text
Windows のバージョン、GPU、グラフィックスドライバーのバージョン
KomariWinLink と PICO 用 APK の確認用コミット、または配布ファイル名
試したケース（内蔵のみ・HDMI 接続済み・起動後に HDMI・仮想）
Windows の画面数と解像度
adb devices の状態（device・unauthorized・offline・一覧が空）と tcp:47800 の転送の有無
KomariWinLink のログ（画面 ID、エンコーダー名、エラーと再起動の有無）
PICO の窓の枚数と状態（表示・黒画面・停止・窓なし・未確認）
操作順と、何をした直後に結果が変わったか
```
