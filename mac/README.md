# Mac 側のアプリ(KomariMacLink)

Mac の画面を PICO のアプリに送り、仮想ディスプレイを増やす。macOS 14 以降。

1. `KomariMacLink/build.sh` を実行して `KomariMacLink.app` を作る(Xcode のコマンドラインツールが必要)。
2. `Macの画面をPICOに映す.command` をダブルクリックする。メニューバーに「PICO」と出る。
3. 初回は macOS の「画面収録」と「アクセシビリティ」を許可し、もう一度 2 を行う。
4. PICO を USB でつなぐか同じ Wi-Fi に入れ、PICO でアプリを起動する。

`PICOの画面を映す.command` は逆向きで、PICO で見えている画面を Mac に映す(adb と ffplay が必要)。

仮想ディスプレイは macOS の非公開 API(CGVirtualDisplay)を使っている。
