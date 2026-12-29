@echo off
setlocal

set "GIT_BASH="
for /f "delims=" %%G in ('where git 2^>nul') do (
    if not defined GIT_BASH (
        if exist "%%~dpG..\bin\bash.exe" set "GIT_BASH=%%~dpG..\bin\bash.exe"
    )
    if not defined GIT_BASH (
        if exist "%%~dpG..\..\bin\bash.exe" set "GIT_BASH=%%~dpG..\..\bin\bash.exe"
    )
)

if not defined GIT_BASH if exist "C:\Program Files\Git\bin\bash.exe" set "GIT_BASH=C:\Program Files\Git\bin\bash.exe"
if not defined GIT_BASH if exist "C:\Program Files (x86)\Git\bin\bash.exe" set "GIT_BASH=C:\Program Files (x86)\Git\bin\bash.exe"
if not defined GIT_BASH if defined LOCALAPPDATA if exist "%LOCALAPPDATA%\Programs\Git\bin\bash.exe" set "GIT_BASH=%LOCALAPPDATA%\Programs\Git\bin\bash.exe"

if not defined GIT_BASH (
    echo [ERROR] Git bash.exe not found. Please install Git for Windows.
    exit /b 1
)

"%GIT_BASH%" "%~dp0verify.sh" %*
exit /b %ERRORLEVEL%
