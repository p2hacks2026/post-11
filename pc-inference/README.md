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
2. `pc-inference` で `./Start-Gateway.ps1 -AdbReverse` を実行します。スクリプトが `adb reverse tcp:8765 tcp:8765` を設定します。
3. `/health` が `ok` になったら PICO のアプリでマイクと PC への送信を許可し、相談を開きます。声をかけると返信が表示され、明確に辞退するとパネルが閉じることを確認します。
4. 「考えています」の間に話し始め、先の結果が表示されず、新しい発話を含む返信が表示されることを確認します。

`adb.exe` は PATH から探し、見つからなければ Unity 6000.3.30f1 の Android SDK を使います。USB をつなぎ直した場合は転送設定を確認します。

ウォームアップ後も、次の生成を試して `/health` の `models.llm` が `false` のままなら、ゲートウェイを再起動します。

## 単体テストと固定 WAV で確認する

`pc-inference` から実行します。単体テストはスタブを使います。固定 WAV の確認は `/health` が `ok` になってから実行します。

```powershell
./.venv/Scripts/python.exe -m pytest -q
./.venv/Scripts/python.exe tools/wav_client.py
```

クライアントは `local_only/fixtures/cases.json` のケースを実時間で再生します。連結ケースでは素材端のデジタル無音をメモリ上で除き、指定の `gap_ms` を挟みます。全ケースが期待どおりなら終了コードは 0、相違があれば 1 です。辞退ケースでは `end` が返り、返信の文字数は空欄になります。`--show-text` を指定すると、固定 WAV の文字起こしと返信がコンソールに表示されます。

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

## データの扱い

音声、文字起こし、会話の文脈、返信は推論に使う間だけメモリに置きます。次のターンの文字起こし要求を受けた時点で、それより前の発話の音声と認識結果を破棄します。相談終了時には待機中の文字起こしを取り消し、セッションデータを破棄します。

終了時に実行中のネイティブ ASR があれば、その1件だけはメモリ上で処理を終えてから入力と結果を破棄します。切断後の送信や、ディスクやログへの本文の出力は行いません。永続化するのは相談・ターンの ID、判定、定型文への切り替え有無、時刻、文字数です。
