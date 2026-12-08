#!/bin/zsh
# PICO でいま見えている画面(左目の中央)を Mac のウィンドウに映す。USB ケーブルでつないだ状態でダブルクリックする。
# 終了するには「PICO」ウィンドウを閉じる(または q キー)。うまく終わらないときはこのターミナルで Ctrl+C。
#
# 仕組み: PICO 内蔵の画面録画(screenrecord)の映像をそのまま流して ffplay で表示する。
#         scrcpy は PICO 4 Ultra では VR の映像を拾えず真っ黒になるので使わない。
# 遅延対策: 流れてくる映像には時刻が付いていないので、ffplay は既定で「毎秒 25 コマ」として再生してしまう。
#           実際はもっと多くのコマが届くため、再生が追いつかず遅れがどんどん溜まる。
#           -framerate を実際より大きくして「届いたコマをすぐ表示する」ようにしている。
ADB=/Applications/Unity/Hub/Editor/6000.3.30f1/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb
FFPLAY=/opt/homebrew/bin/ffplay

while true; do
  start=$(date +%s)
  # screenrecord は 1 回 3 分までなので、切れたらつなぎ直す。
  "$ADB" exec-out screenrecord --output-format=h264 --size 2160x1080 --bit-rate 8000000 --time-limit 180 - 2>/dev/null |
    "$FFPLAY" -loglevel error -f h264 -framerate 120 -probesize 32 -analyzeduration 0 \
      -sync video -fflags nobuffer -flags low_delay -framedrop \
      -vf "crop=800:600:140:240" -x 1200 -y 900 -window_title "PICO" -autoexit -
  elapsed=$(( $(date +%s) - start ))

  if [ $elapsed -lt 4 ]; then
    # すぐ終わった = PICO の画面が消えている(かぶっていない)か、つながっていない。少し待ってやり直す。
    echo "PICO の映像を取得できません。ヘッドセットをかぶって(USB でつないで)ください。再試行します…"
    sleep 2
  elif [ $elapsed -lt 170 ]; then
    # 3 分より早く終わった = ウィンドウを閉じた。
    break
  fi
done
