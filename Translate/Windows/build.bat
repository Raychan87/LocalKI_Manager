@echo off
chcp 65001 >nul
rem Baut Local_KI_Translate.exe (eigenstaendig, ohne installierte .NET-Laufzeit lauffaehig)
rem und legt sie direkt in den LokalKI-Ordner (zwei Ebenen hoeher). Braucht einmalig das .NET 10 SDK und Internet (NuGet).
rem Die exe laeuft auch allein (z. B. auf dem Notebook): die Einstellungen liegen in %APPDATA%\Local_KI_Translate.
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul || (
  echo Das .NET 10 SDK fehlt: https://dotnet.microsoft.com/download/dotnet/10.0
  pause
  exit /b 1
)
echo Beende einen laufenden Local KI Translate ...
taskkill /im Local_KI_Translate.exe /f >nul 2>nul
echo Baue ...
dotnet publish Local_KI_Translate.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none ^
  -o "%~dp0bin\publish"
if errorlevel 1 (
  echo.
  echo FEHLER beim Bauen. Bitte die Meldungen oben an Claude schicken.
  pause
  exit /b 1
)
copy /y "%~dp0bin\publish\Local_KI_Translate.exe" "%~dp0..\..\Local_KI_Translate.exe" >nul
echo.
echo Fertig: %~dp0..\..\Local_KI_Translate.exe
start "" "%~dp0..\..\Local_KI_Translate.exe"
pause
