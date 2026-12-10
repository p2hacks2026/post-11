#!/bin/zsh
# この Mac の画面を PICO(KomariAR アプリ)に送る KomariMacLink を起動する。ダブルクリックで実行。
# 起動するとメニューバーに「PICO」と出る。終了はそのメニューの Quit。
# 初回は macOS の「画面収録」と「アクセシビリティ」の許可が必要(許可したあと、もう一度これを実行する)。
# PICO とは USB でつなぐか、同じ Wi-Fi に入れておく。
APP="$(dirname "$0")/KomariMacLink/KomariMacLink.app"
if [ ! -d "$APP" ]; then
  echo "KomariMacLink.app がありません。KomariMacLink/build.sh を実行してください。"
  exit 1
fi
pkill -x KomariMacLink 2>/dev/null
sleep 0.5
open "$APP"
echo "KomariMacLink を起動しました。メニューバーの「PICO」で状態を確認できます。"
