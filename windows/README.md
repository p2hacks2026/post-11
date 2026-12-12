# Windows 側のアプリ(KomariWinLink)

Windows の主ディスプレイを PICO のアプリに送る。PICO には PC の画面が窓として映り、PC のマウスとキーボードでそのまま操作できる。Windows 10 2004 以降(手元では Windows 11 を想定)。

1. [.NET 11 SDK](https://dotnet.microsoft.com/download) を入れ、`KomariWinLink/build.bat` を実行して `KomariWinLink/publish/KomariWinLink.exe` を作る。
2. [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools)(adb)を入れ、PATH を通す。
3. `Windowsの画面をPICOに映す.bat` をダブルクリックする。黒いウィンドウに状態が出る。
4. PICO を USB でつなぎ、PICO でアプリを起動する。

通信は Mac 版(`mac/KomariMacLink`)と同じ規格で、PICO 側は同じ処理で受け取る。

## まだ無いもの

- 仮想ディスプレイの追加(PICO の「+ Display」)。Windows では間接ディスプレイドライバー(IddCx)が必要で、別に作る
- PICO 側の手でのクリック。PC のマウスとキーボードで操作する
- Wi-Fi でのつなぎ方。USB だけ
- Windows 10 では、取り込み中を示す黄色い枠が画面の縁に出る(Windows 11 では出さない)

## 仕組み

- 取り込み: Windows Graphics Capture。マウスカーソルも映す
- 縮小と色の変換: Direct3D 11 のビデオプロセッサー(GPU)。幅 1920 を超える画面は縮めて送る
- エンコード: Media Foundation の H.264 エンコーダー。GPU のものを先に試し、使えなければソフトウェアのものにする
- 依存: [Vortice.Direct3D11 / Vortice.MediaFoundation](https://github.com/amerkoleci/Vortice.Windows)(MIT)
