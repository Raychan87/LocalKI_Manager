@echo off
chcp 65001 >nul
rem Baut Local_KI_Manager.exe (eigenstaendig, ohne installierte .NET-Laufzeit lauffaehig)
rem und legt sie nach LokalKI\Local_KI_Manager. Braucht einmalig das .NET 10 SDK und Internet (NuGet).
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul || (
  echo Das .NET 10 SDK fehlt: https://dotnet.microsoft.com/download/dotnet/10.0
  pause
  exit /b 1
)
echo Beende einen laufenden Local KI Manager ...
taskkill /im Local_KI_Manager.exe /f >nul 2>nul
taskkill /im LokalKI-Tray.exe /f >nul 2>nul
echo Baue ...
dotnet publish LokalKI.Tray.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none ^
  -o "%~dp0bin\publish"
if errorlevel 1 (
  echo.
  echo FEHLER beim Bauen. Bitte die Meldungen oben an Claude schicken.
  pause
  exit /b 1
)
copy /y "%~dp0bin\publish\Local_KI_Manager.exe" "%~dp0..\Local_KI_Manager.exe" >nul
rem alte exe vom frueheren Namen entfernen (Autostart und Desktop-Verknuepfung zieht das Programm selbst um)
if exist "%~dp0..\LokalKI-Tray.exe" del /q "%~dp0..\LokalKI-Tray.exe"
if exist "%~dp0bin\publish\LokalKI-Tray.exe" del /q "%~dp0bin\publish\LokalKI-Tray.exe"
echo.
echo Fertig: %~dp0..\Local_KI_Manager.exe
start "" "%~dp0..\Local_KI_Manager.exe"
pause
