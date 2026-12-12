@echo off
rem KomariWinLink.exe を作る(.NET 11 SDK が必要)。できた exe は publish\ に入る。
rem ランタイムごと 1 つの exe にまとめるので、動かす PC に .NET は要らない。
chcp 65001 > nul
cd /d "%~dp0"
dotnet publish KomariWinLink.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
if errorlevel 1 (
  echo ビルドに失敗しました。.NET 11 SDK が入っているか確認してください。
  pause
  exit /b 1
)
echo publish\KomariWinLink.exe を作りました。
