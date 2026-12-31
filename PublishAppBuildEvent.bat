rem Post-publish packaging, parameters passed from csproj:
rem   %1 = version ($(Version)), %2 = publish output dir ($(PublishDir)),
rem   %3 = optional package name prefix (default PLCSimulator),
rem   %4 = optional "keep-runtimes" to skip non-Windows runtimes cleanup,
rem   %5 = optional "no-arch" to omit the -win-x64 suffix in the zip name

rem keep PUBLISH_DIR etc. local to this script, no leaking into MSBuild env
setlocal

where 7z >nul 2>nul
if errorlevel 1 (
    echo [PublishAppBuildEvent] 7z not found in PATH, skip zip packaging
    exit /b 0
)

rem version comes from csproj <Version> passed as %1; skip zip packaging if absent
if "%~1"=="" (
    echo [PublishAppBuildEvent] Version not passed, skip zip packaging
    exit /b 0
)

if "%~2"=="" (
    echo [PublishAppBuildEvent] PublishDir not passed, skip
    exit /b 0
)

set PUBLISH_DIR=%~2
if "%PUBLISH_DIR:~-1%"=="\" set PUBLISH_DIR=%PUBLISH_DIR:~0,-1%
pushd "%PUBLISH_DIR%"
if errorlevel 1 (
    echo [PublishAppBuildEvent] Publish dir not found: %PUBLISH_DIR%
    exit /b 0
)

rem clean debug symbols and non-Windows runtime assets before zipping
del *.pdb 2>nul
if /i "%~4"=="keep-runtimes" goto skip_runtimes
if exist ".\runtimes" (
    cd .\runtimes
    rd /s /q linux-arm 2>nul
    rd /s /q linux-arm64 2>nul
    rd /s /q linux-x64 2>nul
    rd /s /q osx-arm64 2>nul
    rd /s /q osx-x64 2>nul
    rd /s /q unix 2>nul
    cd ..
)
:skip_runtimes

set "PublishPkgDir=..\.."
set "PKG_NAME=%~3"
if "%PKG_NAME%"=="" set "PKG_NAME=PLCSimulator"
set "ZIP_NAME=%PKG_NAME%-v%~1-win-x64.zip"
if /i "%~5"=="no-arch" set "ZIP_NAME=%PKG_NAME%-v%~1.zip"
if exist "%PublishPkgDir%\%ZIP_NAME%" del "%PublishPkgDir%\%ZIP_NAME%"
7z a -tzip -mx=9 "%PublishPkgDir%\%ZIP_NAME%" *

popd
exit /b 0
