@echo off
REM =============================================================
REM  墨阅 InkReader — 构建安装包（版本号唯一真源：Directory.Build.props）
REM  前置：安装 Inno Setup 6（https://jrsoftware.org/isdl.php）
REM  发布 SOP：
REM    1. 在 work/release-vX.Y.Z 分支更新 Directory.Build.props 的 <Version>（X.Y.Z）与 CHANGELOG.md（[Unreleased] → [vX.Y.Z]）
REM    2. 运行 tools\verify.bat 输出 ALL GREEN 且工作树干净
REM    3. 走 GitHub PR 合入 main，切回 main 同步后创建 tag：git tag -a vX.Y.Z
REM    4. 运行 installer\build-installer.bat 生成安装包并验证安装/启动/卸载
REM =============================================================
setlocal
cd /d "%~dp0.."

for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "([xml](Get-Content 'Directory.Build.props')).Project.PropertyGroup.Version"`) do set APP_VER=%%v
if "%APP_VER%"=="" (
    echo [错误] 无法从 Directory.Build.props 读取版本号。
    goto :fail
)
echo 目标版本：%APP_VER%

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
%ISCC% /DMyAppVersion=%APP_VER% installer\setup.iss
if errorlevel 1 goto :fail

echo.
echo 完成：artifacts\installer\InkReader-Setup-%APP_VER%.exe
exit /b 0

:fail
echo 构建失败。
exit /b 1
