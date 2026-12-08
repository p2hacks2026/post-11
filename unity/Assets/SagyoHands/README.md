# SagyoHands — ハンドトラッキング用の手 (2種類)

| 種類 | フォルダ | 見た目 |
|---|---|---|
| アバター風 | `Avatar/` | VRChat アバターのような肌色の手。マテリアル3種 + 袖口 |
| 透明ホワイト | `Ghost/` | システム標準の手のような、ふちが白く光る半透明の手 |

`Core/` は両方に共通で**必須**。`Avatar/` と `Ghost/` は使うほうだけ入れれば動きます（両方でも可）。
本番プロジェクトへの入れ方は `IMPORT_GUIDE.md`（Claude Code 向け手順書）を参照。

- 必要なもの: URP、`com.unity.xr.hands`（1.10.0 で確認）、XR Hands にデータを流す SDK（PICO / Quest / OpenXR）
- XR Hands の HandVisualizer サンプルは不要（手モデルは生成済みアセットとして同梱）

## 使い方
1. `SagyoHands` フォルダ（または `Core` + 使う種類）を `Assets` に入れる
2. メニュー **Tools > Sagyo Hands > シーンに手を追加 (アバター風)** または **(透明ホワイト)**
   - XR Origin の Camera Offset の下にプレハブを配置（別の種類が置いてあれば入れ替え）
   - XR Hands サンプルの Hand Visualizer のメッシュ／デバッグ関節表示をオフ
3. 実機で確認

メニューを使わない場合は `Avatar/Prefabs/AvatarHands.prefab` か `Ghost/Prefabs/GhostHands.prefab` を
XR Origin の Camera Offset の下に置くだけです。

## アバター風の見た目 (`Avatar/Materials`)
`HandMesh` のマテリアルを差し替えます。
| マテリアル | 見た目 |
|---|---|
| `HandSkin_VRC`（標準） | やわらかい影＋細い茶色の輪郭線。lilToon の肌設定に近い |
| `HandSkin_Line` | ベタ塗り＋太めの黒い輪郭線 |
| `HandSkin_Soft` | 輪郭線なし・色白・爪の色あり |

袖口がいらないときは各手の `Cuff` を無効に（色は `HandCuff`）。

## 透明ホワイトの見た目 (`Ghost/Materials/HandGhost_White`)
- 中の色 / ふちの色（アルファが濃さ）、ふちの鋭さ・広さ、全体の濃さを調整可能
- 手首は自動でフェードアウト。指が重なっても内側の面は透けません

## AvatarHandDriver の設定（両種類共通）
- **Match Real Bone Lengths** … オフ（標準）: 関節の回転だけを流し、モデルの指の長さを保つ。
  オン: 実際の手の骨の長さに合わせる。つまむ位置を正確に合わせたいときはオン
- **Hide When Untracked** … 手を見失ったら非表示
- **Hand Scale** / **Tracking Space**（空なら XR Origin の Camera Offset）

## 形を変えたいとき
`Core/Editor/AvatarHandBuilder.cs` 冒頭の数値を変えて **Tools > Sagyo Hands > 手モデルを再生成**
（このときだけ XR Hands の HandVisualizer サンプルが必要）。
