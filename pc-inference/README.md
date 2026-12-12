# Inspire PC 推論ゲートウェイ

Unity の相談ループに、音声区間検出、文字起こし、判定、返信を提供します。通信仕様は [相談ループの接続仕様](../docs/consult-protocol.md) に従います。ゲートウェイは `127.0.0.1:8765`、内部の llama-server は `127.0.0.1:8090` で待ち受けます。

## Windows で起動する

リポジトリのルートから PowerShell で実行します。`INSPIRE_LOCAL_ONLY` を指定すると、そのフォルダーのツール、モデル、固定 WAV を使います。省略時は Git の共通ディレクトリの親にある `local_only` を使います。

```powershell
$assetRoot = if ($env:INSPIRE_LOCAL_ONLY) {
    $env:INSPIRE_LOCAL_ONLY
} else {
    Join-Path (Split-Path (git rev-parse --path-format=absolute --git-common-dir)) 'local_only'
}
Set-Location pc-inference
& "$assetRoot/llm/tools/uv.exe" sync --locked --python "$assetRoot/llm/tools/python-3.13.18/python.exe"
./Start-Gateway.ps1
```

別の PowerShell で `Invoke-RestMethod http://127.0.0.1:8765/health` を実行します。ウォームアップ中は `loading` です。VAD、ASR、LLM がすべて `true` になると `ok` が返ります。`loading` が続く場合は、起動側のエラー表示と `local_only/llm` のモデル配置を確認します。起動したターミナルで Ctrl+C を押すと両方のサーバーが終了します。

## PICO を USB でつなぐ

1. PICO の USB デバッグを有効にして PC につなぎ、端末側でデバッグを許可します。
2. `pc-inference` で `./Start-Gateway.ps1 -AdbReverse` を実行します。スクリプトが `adb reverse tcp:8765 tcp:8765` を設定し、起動中は消えていないかを3秒ごとに確認して張り直します。
3. `/health` が `ok` になったら PICO のアプリでマイクと PC への送信を許可し、相談を開きます。声をかけると返信が表示され、明確に辞退するとパネルが閉じることを確認します。
4. 「考えています」の間に話し始め、先の結果が表示されず、新しい発話を含む返信が表示されることを確認します。

`adb.exe` は PATH から探し、見つからなければ Unity 6000.3.30f1 の Android SDK を使います。ゲートウェイを起動したまま張り直しだけを始める場合は、別の PowerShell で `./Keep-AdbReverse.ps1` を実行します。Ctrl+C で止まります。

ウォームアップ後も、次の生成を試して `/health` の `models.llm` が `false` のままなら、ゲートウェイを再起動します。

## 単体テストと固定 WAV で確認する

`pc-inference` から実行します。単体テストはスタブを使います。固定 WAV の確認は `/health` が `ok` になってから実行します。

規則が `empty` または `end` を返すと、その時点で判定を確定します。「終了」や「Finish」は規則で `end` になります。規則が `continue` を返した場合は、同じ接続で直前に作った返信と今の発話を LLM に渡します。両候補の先頭トークンの確率を比べ、`end` がしきい値以上なら相談を閉じます。LLM が準備中、失敗、または時間切れの場合は規則の `continue` を使います。

LLM による終了判定は `INSPIRE_INTENT_LLM=on` が既定です。規則だけで判定するには起動前に PowerShell で `$env:INSPIRE_INTENT_LLM = 'off'` を設定します。LLM 判定が 3 回連続で失敗または時間切れになると、60 秒間は規則だけで判定します。

しきい値 0.999877 を決めた架空の 309 件では、規則に LLM を加えて拾えた終了は 0 件で、誤終了は継続すべき 156 件中 4 件増えました。モデルを差し替えたら `tools/eval_intent.py ../local_only/eval/intent-new-model.json --intents-only` でしきい値を調整し、別のケースで効果を再評価します。しきい値の既定は `inspire_gateway/models.py` の `DEFAULT_INTENT_END_THRESHOLD` で、環境変数 `INSPIRE_INTENT_END_THRESHOLD` で替えられます（下の「LLM を切り替える」）。

llama-server は `--parallel 2 -c 8192` で起動します。各スロットの文脈長は 4096 トークンです。返信・整理にはスロット 0、終了判定にはスロット 1 を指定します。終了判定の固定指示をスロット 1 に準備し、各回の入力はその後ろに置きます。指示と判定時間の上限は `inspire_gateway/models.py` の定数で調整できます。

```powershell
./.venv/Scripts/python.exe -m pytest -q
./.venv/Scripts/python.exe tools/wav_client.py
```

### 終了判定の制約

時間切れではゲートウェイ側の要求だけが取り消され、llama-server 側の処理は残ることがあるため、失敗が続いた場合は回路遮断で後続の LLM 判定を止めます。

クライアントは `local_only/fixtures/cases.json` のケースを実時間で再生します。連結ケースでは素材端のデジタル無音をメモリ上で除き、指定の `gap_ms` を挟みます。全ケースが期待どおりなら終了コードは 0、相違があれば 1 です。辞退ケースでは `end` が返り、返信の文字数は空欄になります。`--show-text` を指定すると、固定 WAV の文字起こしと返信がコンソールに表示されます。

## LLM を切り替える

環境変数を設定せずに起動すると、CPU 用の llama-server と LFM2.5-1.2B-JP を使います。GPU 用のビルドやほかのモデルを使うときは、起動前に PowerShell で次の環境変数を設定します。パスは絶対パスか、`local_only/llm` からの相対パスで指定します。

| 環境変数 | 内容 | 既定 |
| --- | --- | --- |
| `INSPIRE_LLM_SERVER` | llama-server の実行ファイル | `bin/llama/llama-server.exe` |
| `INSPIRE_LLM_MODEL` | GGUF のモデル | `models/LFM2.5-1.2B-JP-202606-Q4_K_M.gguf` |
| `INSPIRE_LLM_THREADS` | CPU のスレッド数（`-t`） | `4` |
| `INSPIRE_LLM_GPU_LAYERS` | GPU に載せる層の数（`-ngl`）。すべて載せるなら `99` | `0` |
| `INSPIRE_INTENT_END_THRESHOLD` | 終了判定のしきい値（0 より大きく 1 以下） | `0.999877` |

たとえば、Vulkan 版の llama.cpp を `local_only/llm/bin/llama-vulkan` に置いた場合は、次のように起動します。

```powershell
$env:INSPIRE_LLM_SERVER = 'bin/llama-vulkan/llama-server.exe'
$env:INSPIRE_LLM_MODEL = 'models/<モデル>.gguf'
$env:INSPIRE_LLM_GPU_LAYERS = '99'
$env:INSPIRE_INTENT_LLM = 'off'
./Start-Gateway.ps1 -AdbReverse
```

返信と終了判定の指示は ChatML（`<|im_start|>`）の形式で組み立てるため、ほかのチャット形式のモデルは起動後の準備で失敗します。終了判定のしきい値は LFM2.5-1.2B-JP で決めた値です。ほかのモデルでは `INSPIRE_INTENT_LLM` を `off` にするか、`tools/eval_intent.py` でしきい値を決め直して `INSPIRE_INTENT_END_THRESHOLD` に設定します。評価のコマンド（`eval_replies.py` の評価用サーバー、`eval_intent.py`）も、同じ環境変数で選んだ llama-server とモデルを使います。

## Web 検索を使う

相談の返事を送った後に、検索用の LLM が発言ごとに「調べるか」「画像が役立つか」と検索語を決め、[Exa](https://exa.ai/) の検索と短い答えを同時に受け取ります。PICO は出典のページを最大2枚、該当箇所に印を付けてスクロールした状態で開き、画像が役立つときは画像と図のページも出します。相談ウィンドウには「Agent が Web を検索しています」と、終わったら短い答えを出します（仕様は [§14](../docs/consult-protocol.md)）。会話の返事を優先するため、検索は返事の後に裏で行い、検索用の llama-server は低い優先度で動かします。返事から結果が届くまでは、この PC（CPU のみ）で約3〜4秒です。

1回の検索で Exa の検索（約0.007ドル）と答え（約0.005ドル）を使います。無料枠（毎月10ドル）では月に約800回です。

1. Exa のアカウントを作り、API キーを発行します。支払い方法を登録しなければ、毎月の無料枠だけを使い、使い切ると翌月まで検索が止まります（課金はされません）。
2. API キーを Windows のユーザー環境変数 `EXA_API_KEY` に入れます。キーはコマンドの履歴に残らないよう、入力で渡します。ゲートウェイは起動し直さなくても新しいキーを読みます（ゲートウェイを起動した PowerShell に `EXA_API_KEY` がすでにあった場合は、そちらを使い続けるので起動し直してください）。

   ```powershell
   $k = Read-Host 'Exa API key'
   [Environment]::SetEnvironmentVariable('EXA_API_KEY', $k, 'User')
   Remove-Variable k
   ```

3. 検索用のモデル（既定は `local_only/llm/models/Qwen3.5-4B-Q4_K_M.gguf`）を置きます。モデルがなければ、ゲートウェイは Web 検索なしで起動します。

API キーを `.env` やソースコード、`local_only` 以外のファイルに書かないでください。リポジトリの秘密情報の検査（gitleaks）は、`EXA_API_KEY` に値を直接書いた行を止めます。`/health` の `web_search` で、キーがあるか（`key`）と検索用の LLM の準備（`llm`）を確かめられます。キーの値は返しません。

| 環境変数 | 内容 | 既定 |
| --- | --- | --- |
| `INSPIRE_WEB_SEARCH` | `off` で Web 検索を止める（検索用の llama-server も起動しない） | `on` |
| `INSPIRE_SEARCH_LLM_MODEL` | 検索用の GGUF のモデル（ChatML 形式のチャットモデル） | `models/Qwen3.5-4B-Q4_K_M.gguf` |
| `INSPIRE_SEARCH_LLM_THREADS` | 検索用の CPU のスレッド数 | `4` |
| `INSPIRE_SEARCH_LLM_GPU_LAYERS` | 検索用で GPU に載せる層の数 | `0` |
| `INSPIRE_SEARCH_MAX_PER_HOUR` | 1時間に検索する上限の回数（無料枠を守るため） | `30` |

検索用の llama-server は `127.0.0.1:8091` で待ち受け、`INSPIRE_LLM_SERVER` と同じ実行ファイルを使います。PC では `http://127.0.0.1:8765/search/<search_id>` で、検索ごとの画像ページ（答え・図表・画像・出典）を確認できます。

## 画面から作業を読み取る

PICO に映している Windows・Mac の画面から、画像認識のモデル（LFM3-VL-2B）が約1分ごとに「どのアプリで何を扱っているか」を1文で読み取り、作業コンテキストに足します（仕様は [§15](../docs/consult-protocol.md)）。作業の流れを残すための機能で、リアルタイムには追いません。読み取った文は「議論」にだけ使い、目的や論点には入れません。PICO は起動時の同意があるときだけ画面を送ります。

1. 画像認識のモデル `LFM3-VL-2B-Q4_K_M.gguf` と `mmproj-LFM3-VL-2B-F16.gguf`（画像をモデルが読める形にする部品）を `local_only/llm/models` に置きます。どちらかがなければ、ゲートウェイはこの機能なしで起動します。
2. 普段どおり `./Start-Gateway.ps1 -AdbReverse` で起動します。`/health` の `screen_context` で、画像用の LLM の準備（`llm`）を確かめられます。
3. 読み取った文は `http://127.0.0.1:8765/context` の発言の一覧に「画面」として出ます。

画像用の llama-server は `127.0.0.1:8092` で待ち受け、返事や検索を邪魔しないよう最も低い優先度で動きます。CPU だけだと1枚に十数秒かかる見込みです（未計測）。画像はメモリにだけ置き、読み取ったら捨てます。

| 環境変数 | 内容 | 既定 |
| --- | --- | --- |
| `INSPIRE_SCREEN_CONTEXT` | `0` か `off` で止める（画像用の llama-server も起動しない） | 有効 |
| `INSPIRE_VISION_LLM_MODEL` | 画像用の GGUF のモデル | `models/LFM3-VL-2B-Q4_K_M.gguf` |
| `INSPIRE_VISION_LLM_MMPROJ` | 画像用の mmproj | `models/mmproj-LFM3-VL-2B-F16.gguf` |
| `INSPIRE_VISION_LLM_THREADS` | 画像用の CPU のスレッド数 | `4` |
| `INSPIRE_VISION_LLM_GPU_LAYERS` | 画像用で GPU に載せる層の数 | `0` |

## 計測ログを読む

表示完了の通知ごとに `local_only/metrics/consult-YYYYMMDD.jsonl` に1行追記します。`total_ms` は最後の発話の終端から表示までの推定値です。内訳は `final − speech_end` が発話確定まで、`asr_end − asr_start` が文字起こし、`llm_end − llm_start` が生成です。ASR は発話確定前から走るため、確定までの時間と重なります。

発話終端時刻 `speech_end` には、発話の最後のサンプルを含む WebSocket フレームの受信時刻を使います。Unity でバッファーした音声をまとめて送っても、ゲートウェイの受信時計で計測します。

クライアントは `ping` と `pong` で往復時間を測り、直近の値を `displayed.rtt_ms` で返します。`displayed_est` は結果送信時刻に往復時間の半分と表示処理時間を足した値です。固定 WAV クライアントでは表示処理時間を 0 ms とします。

### 性能を計測するときは Unity とビルドを終了する

同じ PC で Unity Editor、Android ビルド、シェーダーコンパイルが動くと、推論に使える CPU とメモリが減り、返信が遅くなります。計測前に次のコマンドを実行し、該当プロセスがなければ固定 WAV を再生します。CPU 使用率と空きメモリも記録します。

```powershell
Get-Process -Name 'clang++','Unity','UnityShaderCompiler' -ErrorAction SilentlyContinue
```

生成は temperature 0、上限60トークンで、最初の改行で止めます。起動時と相談終了時に、指示文と会話例だけを llama-server のスロットに読み込ませます。各ターンはその固定部分を再利用します。スロット外の RAM キャッシュは無効にしています。`INSPIRE_LLM_BENCHMARK=1` を指定すると、終了理由と生成時間などの計測値をコンソールに出します。

## 架空の会話で返信を評価する

`pc-inference` で次を実行します。本番と同じ引数を `llama_args(8092)` から取得し、評価専用のサーバーを起動します。26件の会話について、各ターンの判定、返信、定型文への切り替え、生成時間、トークン数を JSON で保存します。保存先はゲートウェイと同じ `local_only` の `eval/` です。`INSPIRE_LOCAL_ONLY` を指定した場合は、その配下の `eval/` に保存します。途中で失敗した場合は、終了時にそこまでの結果と失敗したケースのエラーを保存します。

```powershell
@'
import socket
import subprocess
import sys
from inspire_gateway.__main__ import llama_args

with socket.socket() as probe:
    probe.bind(("127.0.0.1", 8092))
server = subprocess.Popen(llama_args(8092), stdin=subprocess.DEVNULL,
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                          creationflags=subprocess.CREATE_NO_WINDOW)
try:
    status = subprocess.call([sys.executable, "tools/eval_replies.py", "http://127.0.0.1:8092"])
finally:
    if server.poll() is None:
        server.terminate()
    server.wait()
raise SystemExit(status)
'@ | ./.venv/Scripts/python.exe -
```

## 相談のデバッグ画面を開く

PowerShell で `./Start-Gateway.ps1 -DebugMode` を実行し、PC のブラウザーで
[相談デバッグ](http://127.0.0.1:8765/debug) を開きます。PICO を USB でつなぐ場合は
`-AdbReverse` も指定します。文字起こし、返事に使った入力、モデルの生出力と返事を
最大200ターン分、PC のメモリに保持します。記録は相談が閉じても残り、
ゲートウェイを終了するか、`/debug` または `/context` の「消去」で消えます。

## 作業コンテキストを確認する

PICO の設定画面からも、USB 接続で作業コンテキストを確認・編集できます。
ゲートウェイを `-AdbReverse` 付きで起動すると、PICO は `/v1/context` の WebSocket で接続します。

ゲートウェイを起動し、PC で [作業コンテキスト](http://127.0.0.1:8765/context) を開きます。聞き取りの状態、作業メモ、未整理・整理済みの発言を確認できます。作業メモを編集して保存するか、「今すぐ整理」で未整理の発言を反映します。編集している間にメモが更新されると、保存は断られます。編集中の内容は残るので、もう一度「保存」を押すと上書きし、「編集をやめる」で最新の内容を表示します。「消去」はメモと発言、聞き取り中・待機中の音声、デバッグ記録を消します。相談の返信はターンごとにその時点のメモを読むため、消去後のターンはメモが空ならメモなしで生成します。進行中の相談の返事は継続します。

`/v1/listen` で受け取った独り言の文字起こしと、相談で本人が続けて話した文字起こし、PICO が表示したモデルの返信を整理します。自動整理の契機は60秒の周期と、最後の相談が閉じてから10秒後です。10秒以内に開き直すと、閉じたことによる予約を取り消します。周期が先に来て相談が開いていなければ、その時点で整理します。相談中は聞き取り側の新しい文字起こしと整理を保留します。

目的・現在の論点・アイデア・未解決の課題は、句点・感嘆符・疑問符・改行で区切った文と照合します。NFKC で正規化し、大小文字の区別と空白・句読点・記号を除いた後、4文字以上かつ項目長の半分以上が連続して一致する項目を残します。一致には、CJK 統合漢字・カタカナの文字（「ー」を除く）・英数字のいずれかが必要です。一致部分を含む文と項目で、「ない」「不要」「やめる」などの否定表現の有無が同じ場合に採用します。目的と現在の論点は本人の発言と照合し、アイデアと未解決の課題は AI の発言も照合に使います。

コンテキスト付きの架空ケースと整理も評価するには、上の評価コマンドの `eval_replies.py` に `--with-context` を追加します。

## データの扱い

音声、文字起こし、会話の文脈、返信はメモリに置きます。相談中は次のターンの文字起こし要求を受けた時点で、それより前の発話の音声と認識結果を破棄します。相談終了時には待機中の相談の文字起こしを取り消し、セッション固有のデータを破棄します。作業コンテキストと、そのために記録した発言はゲートウェイ終了時に消えます。

Web 検索で PC の外（Exa）へ送るのは検索語と、答えの書き方の固定の指示だけです。検索語、答え、結果ページはメモリにだけ置き（直近20件）、ゲートウェイ終了時に消えます。

終了時に実行中のネイティブ ASR があれば、その1件だけはメモリ上で処理を終えてから入力と結果を破棄します。切断後の送信や、ディスクやログへの本文の出力は行いません。永続化するのは相談・ターンの ID、判定、定型文への切り替え有無、時刻、文字数です。
