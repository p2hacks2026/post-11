# Noto Sans JP

相談ウィンドウの日本語表示に使用するフォントです。

## 出どころ

- リポジトリ: <https://github.com/google/fonts>
- ディレクトリ: <https://github.com/google/fonts/tree/66a36c8c94b1a5d992ee4e7f392fccfe4945767c/ofl/notosansjp>
- コミット: `66a36c8c94b1a5d992ee4e7f392fccfe4945767c`（2026-03-25、`ofl/notosansjp` 最新）
- 取得日: 2026-12-09
- 検証済み GitHub blob SHA:
  - `NotoSansJP[wght].ttf`（9,589,900 bytes）: `cdd8f083c1f5928ff3361f8cda4d3fc9462cbe89`
  - `OFL.txt`: `1c9f43281b8f216c5461fe9ac729afbade7724e4`

## ライセンス

SIL Open Font License 1.1（同梱の `OFL.txt` を参照）。

## Unity での利用

`Assets/_Project/Scripts/Editor/ConsultFontUtility.cs` により、本フォントをソースとした TextMesh Pro 動的フォントアセット（`NotoSansJP-Dynamic.asset`、`AtlasPopulationMode.Dynamic`、`sourceFontFile` 保持）を生成し、相談ウィンドウのテキスト表示に割り当てています。
