@echo off
cd /d "%~dp0"
dotnet publish -c Release -r win-x64 --self-contained -o publish || goto koniec
"%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" installer.iss
:koniec
pause
