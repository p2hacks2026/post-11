# Windows 側のアプリ(KomariWinLink)

Windows のモニターをすべて PICO のアプリに送る。PICO には PC の画面が 1 枚ずつ窓として映り、PC のマウスとキーボードでそのまま操作できる。Windows 10 2004 以降(手元では Windows 11 を想定)。

1. [.NET 11 SDK](https://dotnet.microsoft.com/download) を入れ、`KomariWinLink/build.bat` を実行して `KomariWinLink/publish/KomariWinLink.exe` を作る。
2. [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools)(adb)を入れ、PATH を通す。
3. `Windowsの画面をPICOに映す.bat` をダブルクリックする。黒いウィンドウに状態が出る。
4. PICO を USB でつなぎ、PICO でアプリを起動する。

通信は Mac 版(`mac/KomariMacLink`)と同じ規格で、PICO 側は同じ処理で受け取る。

## VR の中に拡張ディスプレイを増やす

Windows に仮想のモニターを足すと、それも VR に窓として出る。Windows からは本物のモニターに見えるので、マウスで画面の端を越えて移ったり、ウィンドウを持っていったりできる。

仮想のモニターには [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver)(MIT、署名済み)を使う。このリポジトリには含めず、各自で入れる。

1. [Releases](https://github.com/VirtualDrivers/Virtual-Display-Driver/releases) から `VirtualDriverControl-<版>-x64.exe` を落として起動する(管理者の許可が求められる)。
2. Virtual Driver Control でドライバーを入れ、表示する枚数を選ぶ。
3. Windows の「設定 > システム > ディスプレイ」で、増えたモニターの並び(左右・上下)と解像度を決める。
4. KomariWinLink は 2 秒ごとにモニターの増減を見ているので、つないだままでも VR に窓が増える。

VR の窓は Windows の並び(左から右)の順に、メインのディスプレイを正面にして並ぶ。

## まだ無いもの

- PICO からのモニターの追加・削除(PICO の「+ Display」)。上の Virtual Driver Control で増減する
- PICO 側の手でのクリック。PC のマウスとキーボードで操作する
- Wi-Fi でのつなぎ方。USB だけ
- Windows 10 では、取り込み中を示す黄色い枠が画面の縁に出る(Windows 11 では出さない)

## 仕組み

- 取り込み: Windows Graphics Capture。モニター 1 枚ごとに取り込み、マウスカーソルも映す
- 縮小と色の変換: Direct3D 11 のビデオプロセッサー(GPU)。幅 1920 を超える画面は縮めて送る
- エンコード: Media Foundation の H.264 エンコーダー。GPU のものを先に試し、使えなければソフトウェアのものにする。GPU によっては同時に使える数に上限がある。上限に当たったときにソフトウェアへ切り替わるかは GPU 次第で、確かめていない(切り替わらなければ、そのモニターは数秒おきに作り直しを試す)
- 依存: [Vortice.Direct3D11 / Vortice.MediaFoundation](https://github.com/amerkoleci/Vortice.Windows)(MIT)
