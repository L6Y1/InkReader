@echo off
REM =============================================================
REM  墨阅 InkReader v1.0 — 构建安装包
REM  前置：安装 Inno Setup 6（https://jrsoftware.org/isdl.php）
REM  用法：双击本文件，或  build-installer.bat
REM =============================================================
setlocal
cd /d "%~dp0.."

echo [1/2] 发布自包含单文件...
dotnet publish src\InkReader.App -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:PublishReadyToRun=true -o artifacts\publish
if errorlevel 1 goto :fail

echo [2/2] 编译安装包（需要 Inno Setup 6）...
set ISCC="C:\Program Files (x86)\Inno Setup 6\iscc.exe"
if not exist %ISCC% set ISCC="C:\Program Files\Inno Setup 6\iscc.exe"
if not exist %ISCC% (
    echo [错误] 未找到 Inno Setup 6，请先安装： https://jrsoftware.org/isdl.php
    goto :fail
)
%ISCC% installer\setup.iss
if errorlevel 1 goto :fail

echo.
echo 完成：artifacts\installer\InkReader-Setup-1.0.0.exe
exit /b 0

:fail
echo 构建失败。
exit /b 1
