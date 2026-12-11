# Unity プロジェクト(PICO 4 Ultra 向け)

Unity Hub の「Add」でこの `unity/` フォルダーを開く。

| 項目 | 内容 |
|---|---|
| Unity | 6000.3.30f1(Android Build Support が必要) |
| 描画 | URP 17.3 / Vulkan / Linear |
| PICO SDK | PICO Unity Integration SDK 3.4.0(`Packages/manifest.json` から git で取得) |
| ハンド操作 | XR Interaction Toolkit 3.7 + XR Hands 1.10 |
| メインのシーン | `Assets/_Project/Scenes/WindowPrototype.unity` |

## 最初にやること

音声認識(Whisper)のモデルは 141 MB あり GitHub に置けないので、自分で入れる。

1. <https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin> をダウンロードする。
2. `unity/Assets/StreamingAssets/Whisper/ggml-base.bin` に置く。

入れなくてもプロジェクトは開けるが、音声入力は動かない。

## 注意

- シーンとプレハブは `Assets/_Project/Scripts/Editor/WindowPrototypeBuilder.cs` がコードから作っている。
  シーンを手で編集しても、作り直すと消える。変えるときはこのスクリプトを直す。
- `Library/`・`Temp/`・`Logs/`・`UserSettings/`・`Builds/` はコミットしない(このフォルダーの `.gitignore` で除外済み)。
- Mac の画面を PICO に映す機能の Mac 側は `../mac/` にある。
- キャラクターは `Assets/NspireCharacter/` にある。呼び出し方は、同じ場所の `IMPORT_GUIDE.md` の早見表を参照。
