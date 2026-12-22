rem Post-publish packaging, parameters passed from csproj:
rem   %1 = version ($(Version)), %2 = publish output dir ($(PublishDir))

rem keep PUBLISH_DIR etc. local to this script, no leaking into MSBuild env
setlocal

where 7z >nul 2>nul
if errorlevel 1 (
    echo [PublishBuildEvent] 7z not found in PATH, skip zip packaging
    exit /b 0
)

rem version comes from csproj <Version> passed as %1; skip zip packaging if absent
if "%~1"=="" (
    echo [PublishBuildEvent] Version not passed, skip zip packaging
    exit /b 0
)

if "%~2"=="" (
    echo [PublishBuildEvent] PublishDir not passed, skip
    exit /b 0
)

set PUBLISH_DIR=%~2
if "%PUBLISH_DIR:~-1%"=="\" set PUBLISH_DIR=%PUBLISH_DIR:~0,-1%
pushd "%PUBLISH_DIR%"
if errorlevel 1 (
    echo [PublishBuildEvent] Publish dir not found: %PUBLISH_DIR%
    exit /b 0
)

rem clean debug symbols and non-Windows runtime assets before zipping
del *.pdb
cd .\runtimes
rd /s /q linux-arm
rd /s /q linux-arm64
rd /s /q linux-x64
rd /s /q osx-arm64
rd /s /q osx-x64
rd /s /q unix
cd ..

set "PublishPkgDir=..\.."
set "ZIP_NAME=PLCSimulator-v%~1-win-x64.zip"
if exist "%PublishPkgDir%\%ZIP_NAME%" del "%PublishPkgDir%\%ZIP_NAME%"
7z a -tzip -mx=9 "%PublishPkgDir%\%ZIP_NAME%" *

popd
exit /b 0
