# Inspire 相談ループの接続仕様 v1

Unity（PICO 4 Ultra / Unity Editor）と、このPCの推論ゲートウェイ（`pc-inference/`）をつなぐ契約。
両側はこの文書だけを共通の前提にする。変えるときは CTO が先にこの文書を直す。

## 1. 体験の流れ

1. 相談ボタンを手（Editor ではマウスかキー）で選ぶ。Unity は定型文「どうしたの？」をその場で表示する。PC の応答は待たない。
2. 本人が声で悩みを話す。PC が話し終わりを確定し、文字起こしと判定を返す。
3. 判定が「終了」なら、Unity は表示を閉じて待機に戻る。「継続」なら返信を1つ作って表示し、次の発話を待つ。「空」なら直前の文を表示したまま次の発話を待つ。
4. 手で閉じる・30秒話さない・接続が切れたときも待機に戻る。閉じたあとに届いた結果は表示しない。

## 2. 経路・同意・データ

- ゲートウェイは `127.0.0.1:8765` だけで待ち受ける。LAN には公開しない。
  PICO は USB の `adb reverse tcp:8765 tcp:8765` で、端末内の `127.0.0.1:8765` からつなぐ。
- Unity は、本人が「マイクを使う」と「相談中の音声をこのPCへ送る」の両方を許可した場合だけ音声を送る。
  送るのは相談パネルを開いている間だけ。ボタンを押す前の音声は取らない。
- 音声・文字起こし・返信の本文は、どちらの側もディスク・ログ・Git に書かない。
  計測ログは ID・時刻・文字数だけを持つ。セッション終了でメモリ上の会話も捨て、LLM のキャッシュを指示文と手本の固定部分だけに戻す。
- PC は相談終了時に、WebSocket の終了を待たせず、固定部分の下ごしらえを行う。失敗時は間隔を空けて最大3回やり直す。すべて失敗したら `models.llm` を `false` にし、次の生成の前に下ごしらえを再試行する。会話の状態を消せるまで新しい生成は止める。ゲートウェイを再起動すると、llama-server も終了し、そのプロセスのメモリが解放される。

## 3. 接続

- `GET /health` → `{"status": "ok" | "loading", "models": {"vad": bool, "asr": bool, "llm": bool}}`。
  3つとも true のときだけ `ok`。
- WebSocket `ws://127.0.0.1:8765/v1/consult`。1回の相談（ボタンを押してから閉じるまで）に1本使う。
  接続が切れたら、ゲートウェイはその相談の音声・ジョブ・会話をすべて捨てる。
- テキストフレームは UTF-8 の JSON で、`type` を必ず持つ。
- バイナリフレームは音声。PCM 16 bit little-endian・モノラル・16000 Hz。長さは任意（推奨 512 サンプル）。
  `ready` を受け取る前の音声を Unity は送らない（必要ならバッファーして `ready` 後に送る）。
  音声の時刻 `audio_ms` は、この接続で届いたサンプルの累計 ÷ 16。

## 4. Unity → PC

| type | 項目 | 意味 |
|---|---|---|
| `hello` | `v`=1, `session_id`, `consent`={`mic`: true, `send_to_pc`: true}, `sample_rate`=16000, `work_context`（省略可・200字以内） | 接続直後に1回。consent がそろわなければ `error`(`consent_required`) を返して切る |
| `transcribe` | `job_id`, `turn_id`, `utterance_ids`（文字列の配列）, `deadline_ms` | 指定した発話の音声を時刻順につないで文字起こしし、判定する |
| `generate` | `job_id`, `turn_id`, `deadline_ms`, `context`={`work_context`, `history`, `utterance`} | 返信を1つ作る。`history` は `{role: "assistant"|"user", text}` の古い順、最大6件 |
| `cancel` | `job_id` | ジョブを取り消す。取り消したジョブの結果は返さない |
| `displayed` | `job_id`, `turn_id`, `received_to_displayed_ms`, `rtt_ms` | 計測用。結果を受け取ってから画面が変わるまで（Unity の時計）と、直近の `ping` で測った往復時間（未計測なら 0）。返信の表示と、終了で閉じたときに送る |
| `ping` | `client_ms` | 往復時間の計測。相談の開始時と、以後10秒ごと |
| `bye` | `reason`: `user_closed` / `user_ended` / `no_response` / `error` | 閉じる直前に送る。送らずに切れても同じ扱い。閉じると決めた時点で送信待ちの音声は捨て、`displayed`・`bye` だけを順に送ってから切る |

- `session_id` は相談ごとの新しい GUID、`job_id` はセッション内で一意な文字列、`turn_id` は 1 から始まる整数。いずれも Unity が決める。
- `deadline_ms` は要求を送ってからの残り時間。既定は `transcribe` 3000、`generate` 5000。

## 5. PC → Unity

| type | 項目 | 意味 |
|---|---|---|
| `ready` | `session_id`, `server_ms` | `hello` を受理した |
| `speech_start` | `utterance_id`, `audio_ms` | 発話が始まった |
| `utterance_final` | `utterance_id`, `start_audio_ms`, `end_audio_ms` | 話し終わりを確定した |
| `transcript` | `job_id`, `turn_id`, `text`, `intent`, `timings` | 文字起こしと判定。`intent` は `end` / `continue` / `empty` |
| `reply` | `job_id`, `turn_id`, `text`, `fallback`, `timings` | 返信。`fallback` は定型文に差し替えたとき true |
| `error` | `job_id`（省略可）, `code`, `message` | `consent_required` / `bad_request` / `unknown_utterance` / `deadline_exceeded` / `model_unavailable` / `internal` |
| `pong` | `client_ms`, `server_ms` | `ping` への応答 |

- `utterance_id` はゲートウェイが決める（`u1`, `u2`, …）。
- 期限を過ぎたジョブは中止し、`error`(`deadline_exceeded`) を返す。結果は返さない。
- `timings` の値はミリ秒。ゲートウェイの単調時計で、`ready` を送った時刻を 0 とする。
  - `transcript.timings`: `speech_end`（最後の発話の終端サンプルを含む音声フレームを、ゲートウェイが受け取った時刻。
    Unity がバッファーした音声をまとめて送っても、音声の時刻ではなく受信時刻で数える）, `vad_end`（区間の終わりを検出）, `final`（`utterance_final` を送った）, `asr_start`, `asr_end`, `sent`
  - `reply.timings`: `llm_start`, `llm_end`, `sent`, `prompt_chars`（指示文と手本の固定部分を除いた字数）, `reply_chars`

## 6. 話し終わりの判定（PC）

- Silero VAD（sherpa-onnx 2.0.3、窓 512 サンプル、threshold 0.5、最小無音 0.2 秒、最小発話 0.15 秒、最大 25 秒）で区間を作る。
- 区間が終わってから 0.5 秒、次の発話が始まらなければ `utterance_final` を送る。
- 区間が終わった時点で文字起こしを先に始める。その末尾が続きそうな言葉（「けど」「が」「で」「て」「から」「し」「とか」「えっと」「あの」、読点で終わる など）なら、確定を区間の終わりから 1.2 秒まで延ばす。
  0.5 秒の時点で先行の文字起こしが終わっていなければ、終わるまで（区間の終わりから最長 1.2 秒）確定を待ち、その結果で決める。
- 確定前に次の発話が始まれば、同じ発話として続ける。確定後に始まった発話は新しい `utterance_id` になる。

## 7. 判定（PC）

- `end`: 本人がはっきり終える発話だけ。例「解決した」「もう大丈夫」「一旦自分で考えたい」「自分で考えてみる」「特に困ってない」「今は困っていません」「大丈夫です」「ありがとう、もういいよ」。
  先頭のつなぎ言葉（「えっと」「うん」など）と、前後の「ありがとう」「ありがとうございます」は除いてから判定する（例「えっと、解決した。ありがとう」は `end`）。
- `continue` は、逆接や迷い・困りごとが続く発話を含む、`end` と `empty` 以外の発話。「えー」「うーん」「あの」などのつなぎ言葉や感嘆詞だけの発話も含む。
- `empty` は、空白、句読点・記号、制御・書式文字などの Unicode 分類 C を除くと何も残らない発話。

## 8. 返信（PC）

- LFM2.5-1.2B-JP-202606 公式 Q4_K_M を llama.cpp（`llama-server`、CPU）で動かす。temperature 0、上限60トークン、改行で生成を止める。
- 気さくな話し相手として、やわらかい日本語の1〜2文で返す。質問には自分の考えで答え、確かめられないことは分からないと伝える。相手が迷ったり困ったりしているときや話題が分からないときは、話に出たことを手がかりに1つ聞き返す。答えの押しつけ、説教、本人のふり、発話の繰り返しは避ける。
- 入力は役割付きのチャットメッセージ。指示、手本6往復、古い順の履歴、今の発話の順に渡す。作業の文脈があれば、改行を空白に置き換えたうえで先頭200字を「（いまの作業：…）」として今の発話の前に1行だけ付ける。
- 指示と手本を除いて計600字まで。今の発話は末尾100字までとし、履歴は古い方から削る。履歴の途中で切る場合は末尾側を残す。
- 出力は最初の改行までを使い、先頭の名札（「相手：」「あなた：」「AI：」「アシスタント：」「本人：」「ユーザー：」「相談相手：」）を除く。名札を照合するときだけ NFKC 正規化し、前後の空白を除く。文末（「。」「？」「！」「?」「!」）で数えて最大2文にする。80字を超えたら、80字以内の最後の文末まで使う。
- 生成がトークン上限に達したら、最後の文末より後ろを捨てる。文末がなければ定型文を返す。
- 返信から空白・句読点・記号と Unicode の分類 C の文字（制御・書式文字など）を除くと何も残らない場合は、定型文を返す。
- 発話からも空白・句読点・記号と Unicode の分類 C の文字（制御・書式文字など）を除く。何も残らなければ、§7 の `empty` として扱う。
- 80字以内に文末がなく切り詰められない場合、2〜80字に収まらない場合、返信と発話からそれぞれ上記の文字を除くと一致する場合、またはモデルのエラーでは、`fallback: true` で定型文「うん、もう少し聞かせて？」を返す。

## 9. Unity の状態

| 状態 | 入る条件 | 表示 | 出る条件 |
|---|---|---|---|
| 待機 | 起動時、閉じたとき | 相談ボタン | ボタン → 声かけ |
| 声かけ | ボタン | 「どうしたの？」（即時）、接続・マイク開始 | `ready` → 聞き取り |
| 聞き取り | `ready`、返信の表示後、`empty` の後 | 直前の文 ＋「聞いています」 | `utterance_final` → 文字起こし |
| 文字起こし | `utterance_final` | ＋「考えています」 | `end` → 終了、`empty` → 新しい文を表示せず、直前の文を保って聞き取りへ、`continue` → 生成 |
| 生成 | `continue` | ＋「考えています」 | `reply` → 返信を表示して次のターンの聞き取り |
| 終了 | `end`、閉じる操作、無応答、切断 | 閉じる | `bye` を送り、接続・マイクを止め、会話を捨てて待機 |

- 閉じる操作は、どの状態でもパネルの閉じるボタン（Editor では Esc キー）で行える。
- 聞き取りで 30 秒 `speech_start` がなければ無応答として閉じる。
- 文字起こし・生成の途中で `speech_start` が来たら、実行中のジョブを `cancel` し、聞き取りに戻る。
  次の `utterance_final` では、前の発話と新しい発話の ID をまとめて `transcribe` する（同じターンのまま）。
- 現在の `session_id`・`turn_id`・`job_id` と一致しない結果は表示しない。
- Unity 側でも期限（`deadline_ms` ＋ 500 ms）を見張る。過ぎたら「ごめん、うまく返せなかった。もう一度話してみて？」を出して聞き取りに戻る。
- 接続できないときは「PCに接続できません」を表示し、閉じる操作を残す。
- マイクがない・録音の権限を拒否された・録音を始められないときは、`bye`（`error`）を送って会話を捨て、「マイクを使えません」を表示し、閉じる操作を残す。
- 相談の部品（コンポーネントや GameObject）が無効になったときは、閉じる操作と同じく `bye`（`user_closed`）を送り、マイクと接続を止めて待機に戻す。
- 推論の呼び出しは Unity の1つの境界（`IConsultInference`）にまとめる。今回は PC 接続の実装だけを作り、PICO 単体の実装は後で差し替える。

## 10. 計測

- ゲートウェイは、ターンごとに1行の JSON を `local_only/metrics/consult-YYYYMMDD.jsonl`（本体のチェックアウト側）に追記する。
  項目は `session_id`, `turn_id`, `intent`, `fallback`, `speech_end`, `vad_end`, `final`, `asr_start`, `asr_end`, `llm_start`, `llm_end`, `sent`,
  `rtt_ms`（`displayed` の値）, `received_to_displayed_ms`, `displayed_est`（`sent` ＋ `rtt_ms` の半分 ＋ `received_to_displayed_ms`）, `total_ms`（`displayed_est` − `speech_end`）, `prompt_chars`, `reply_chars`。
- 目標は `total_ms` が 3000 以下。終了の判定で閉じたターンも同じ式で記録する。
- Unity はターンごとの内訳を Console（PICO では logcat）に1行で出す。本文は出さない。
