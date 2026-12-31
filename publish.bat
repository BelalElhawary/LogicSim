@echo off
rem Builds LogicSim and updates the installed copy on D:. Your projects live in
rem %APPDATA%\LogicSim and are not touched. "publish.bat nopause" does not wait for a key.
setlocal
set "APP=D:\LogicSim-Publish"

powershell -NoProfile -Command "if (Get-Process LogicSim -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq '%APP%\LogicSim.exe' }) { exit 1 }"
if errorlevel 1 (
    echo LogicSim is running. Close it, then run this again.
    goto :fail
)

dotnet publish "%~dp0LogicSim\LogicSim.csproj" -c Release -r win-x64 --self-contained -o "%APP%"
if errorlevel 1 goto :fail

powershell -NoProfile -Command "$s = (New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath('Desktop') + '\LogicSim.lnk'); $s.TargetPath = '%APP%\LogicSim.exe'; $s.WorkingDirectory = '%APP%'; $s.IconLocation = '%APP%\LogicSim.exe,0'; $s.Description = 'LogicSim'; $s.Save()"
if errorlevel 1 goto :fail

echo.
echo Updated %APP% and the desktop shortcut.
if /i not "%~1"=="nopause" pause
exit /b 0

:fail
echo.
echo Publish failed.
if /i not "%~1"=="nopause" pause
exit /b 1
