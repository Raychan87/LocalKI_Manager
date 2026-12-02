@echo off
chcp 65001 >nul
rem Freigestellte Sticker (PNG mit Transparenz) auf diese Datei ziehen -> WEBM (Telegram), GIF, WebP.
rem Optionen: --motion bounce / wiggle / pulse / float  --duration 2  --formats webm,gif,webp
set "PY=%~dp0..\Tools\ComfyUI\python_embeded\python.exe"
if "%~1"=="" (
  echo Freigestellte Sticker ^(PNG mit Transparenz^) einfach auf diese Datei ziehen.
  echo In der Eingabeaufforderung: animate-sticker.bat bild.png --motion wiggle --duration 2
  echo Bewegungen: bounce ^(huepfen^), wiggle ^(wackeln^), pulse ^(pulsieren^), float ^(schweben^)
  pause
  exit /b
)
"%PY%" -I "%~dp0sticker_animation.py" %*
pause
