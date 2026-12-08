# Inspire Consult (`com.inspire.consult`)

Unity 6000.3 向けの音声相談ループ UPM パッケージです（仕様: `docs/consult-protocol.md` v1）。
PICO SDK や XR Interaction Toolkit などの XR 依存は持たず、公開メソッド（`OpenConsult()` / `CloseConsult()` / `GrantConsent()` / `RevokeConsent()`）と World Space uGUI プレハブ経由で組み込めます。

## 主な構成

- `Runtime/Protocol/`: 契約 §4・§5 のメッセージ型と JSON シリアライザー（`type` 先読みディスパッチ）
- `Runtime/Core/`: Unity 非依存の純粋 C# 状態機械（`ConsultStateMachine`）、時計（`IConsultClock`）、計測（`ConsultTurnMetrics`）
- `Runtime/Inference/`: 推論境界 `IConsultInference`、`PcGatewayInference`（`ClientWebSocket`）、`FakeConsultInference`
- `Runtime/Audio/`: `IAudioCapture`、`MicrophoneCapture`（16 kHz / mono / 16-bit PCM、Android `RECORD_AUDIO` 権限対応）、`WavFileCapture`
- `Runtime/UI/`・`Runtime/Prefabs/`: `ConsultPanelView`（`ConsultPanel.prefab`）・`ConsultButtonView`（`ConsultButton.prefab`）
- `Runtime/ConsultController.cs`・`Runtime/ConsultDebugInput.cs`: ランタイム統合と Editor デバッグ入力（Space / Esc）
- `Tests/Editor/`: EditMode テスト（状態機械・メッセージ往復・音声ユーティリティ）

## 組み込み手順（概要）

1. このパッケージはチームの Unity プロジェクトの `unity/Packages/com.inspire.consult` に置いてあり、Unity が埋め込みパッケージとして自動で読み込みます。`Packages/manifest.json` の編集は要りません。別のプロジェクトで使う場合だけ、`manifest.json` に `file:` 参照で追加します。
2. `Runtime/Prefabs/ConsultButton.prefab` と `Runtime/Prefabs/ConsultPanel.prefab` をシーンに配置し、`ConsultController` に割り当てます。
3. 日本語表示用の `TMP_FontAsset`（例: Noto Sans JP 動的フォントアセット）を `ConsultController` の `Override Font` に設定します（パッケージにはフォントを同梱しません）。
4. XR 操作（レイ / ハンド）から `ConsultButton` / `ConsultPanel` の uGUI `Button` を押せるよう、組み込み先で `TrackedDeviceGraphicRaycaster` 等を追加するか、`ConsultController.OpenConsult()` / `CloseConsult()` を直接呼び出します。
5. Android（PICO 4 Ultra）実機では `RECORD_AUDIO` 権限、USB 経由の `adb reverse tcp:8765 tcp:8765`、および `127.0.0.1` への平文 WebSocket（`ws://`）許可を設定します。
