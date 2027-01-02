@echo off
setlocal
cd /d "%~dp0"

if not exist "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineersModSDK\Tools\xWMAEncode.exe" (
    echo ERROR: xWMAEncode.exe not found.
    pause
    exit /b 1
)

for %%F in (*.wav) do (
    if exist "%%F" (
        echo Converting: %%F
        "C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineersModSDK\Tools\xWMAEncode.exe" -b 32000 "%%F" "%%~nF.xwm"

        if errorlevel 1 (
            echo ERROR: %%F
        ) else (
            echo SUCCESS: %%~nF.xwm
        )
    )
)

echo.
echo Finished.
pause