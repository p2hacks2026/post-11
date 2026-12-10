# SagyoHands を本番 Unity プロジェクトに入れる手順 (Claude Code 向け)

ユーザーは「使うと決めた種類だけ」を本番に入れる方針。**最初にどの種類を入れるかをユーザーに確認すること。**

## 入れるものの選び方
| ユーザーの選択 | コピーするもの |
|---|---|
| アバター風だけ | `Core/` + `Avatar/` |
| 透明ホワイトだけ | `Core/` + `Ghost/` |
| 両方 | `Core/` + `Avatar/` + `Ghost/` |

アバター風でマテリアルを1種類に絞る場合、`Avatar/Materials` の不要な `HandSkin_*.mat` は消してよい。
ただし `Avatar/Prefabs` が参照しているのは `HandSkin_VRC` と `HandCuff` なので、別のものを標準にするなら
プレハブの `HandMesh` のマテリアル参照を差し替えてから消す。

## コピーのルール (重要)
- **`.meta` ファイルを必ず一緒にコピーする**（フォルダの `.meta` も）。プレハブ → メッシュ / マテリアル / スクリプト、
  マテリアル → シェーダーの参照は GUID なので、`.meta` が欠けると参照が切れてピンクや Missing になる。
- コピー先は `Assets/` 以下ならどこでもよい。ただし **`Core/Editor/AvatarHandBuilder.cs` の位置関係
  （`<ルート>/Core/Editor/`、同じ `<ルート>` の下に `Avatar/` `Ghost/`）は崩さない**。メニューがこの相対位置でアセットを探す。
- 原本: `/Users/kiki/Desktop/古瀬美術館/Sagyo_Unity/SagyoHands`（`.meta` 込み）。
  テスト用コピー: `/Users/kiki/Desktop/Unity/Test1/My project (1)/Assets/SagyoHands`。
  ユーザーが Test1 側でマテリアルの色などを調整している可能性があるので、どちらを正とするか確認する。

## 本番プロジェクト側の前提
- URP（シェーダーは URP 専用。Built-in / HDRP では動かない）
- `com.unity.xr.hands`（1.10.0 で確認）。asmdef `Sagyo.Hands` が `Unity.XR.Hands` と `Unity.XR.CoreUtils` を参照
- XR Hands に手のデータを流すプロバイダー（PICO Integration SDK は `PXR_HandSubsystem` で対応。
  PICO の場合は Project Settings の PICO 設定でハンドトラッキングを有効にする）
- XR Hands の HandVisualizer サンプルは不要

## シーンへの組み込み
1. Unity でコンパイルが通るのを確認
2. `Tools > Sagyo Hands > シーンに手を追加 (アバター風 / 透明ホワイト)` を実行
   （バッチ実行なら `Sagyo.Hands.EditorTools.AvatarHandBuilder.AddAvatarToScene` / `AddGhostToScene`）
   - XR Origin の Camera Offset の下にプレハブを置く
   - 型名が `HandVisualizer` のコンポーネントの `m_DrawMeshes` / `m_DebugDrawJoints` をオフにする
3. 他に手を描画しているもの（XRI のハンドビジュアル、PICO SDK の手プレハブ等）があれば二重表示になるので無効化する

## 仕組みの要点 (変更するときの注意)
- `AvatarHandDriver` は `XRHandSubsystem.updatedHands` を購読し、手首に rootPose、各関節に
  「親関節から見た回転」を入れる。位置は入れない（`matchRealBoneLengths` がオンのときだけ入れる）。
- ボーンは XR Hands サンプルのリグそのまま（名前の末尾が XRHandJointID 名、軸は XR Hands の関節と同じ）。
  Blender を通すとボーン軸が変わって追従が崩れるので、メッシュ整形は `AvatarHandBuilder`（Unity 側）で行っている。
- 透明ホワイトのシェーダーは「深度だけ先に書くパス (`SRPDefaultUnlit`) → 色パス (`UniversalForward`)」の2パス。
  パスを消したり順番を変えると、指が重なったときに内側が透けて見える。
- 頂点カラー: R = 爪マスク（アバター風）、G = 手首フェード（透明ホワイト）。

## 検証状況 (2026-12-08 時点)
- 確認済み: Unity 6000.3.30f1 + URP 17.3 + XR Hands 1.10.0 でコンパイル・生成・描画（開いた手 / 握った手 / 手のひら）
- **未確認: 実機 (PICO) でのトラッキング追従**。本番に入れる前後で、手首の向き・指の曲がる向き・左右が正しいかを実機で確認すること
