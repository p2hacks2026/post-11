@echo off
rem この PC の画面を PICO(KomariAR アプリ)に送る KomariWinLink を起動する。ダブルクリックで実行。
rem 終了はこのウィンドウで Ctrl+C を押すか、ウィンドウを閉じる。
rem PICO とは USB でつなぐ(adb が必要)。
chcp 65001 > nul
set "EXE=%~dp0KomariWinLink\publish\KomariWinLink.exe"
if not exist "%EXE%" (
  echo KomariWinLink.exe がありません。KomariWinLink\build.bat を実行してください。
  pause
  exit /b 1
)
"%EXE%"
pause
