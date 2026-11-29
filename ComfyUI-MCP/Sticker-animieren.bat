@echo off
chcp 65001 >nul
rem Freigestellte Sticker (PNG mit Transparenz) auf diese Datei ziehen -> WEBM (Telegram), GIF, WebP.
rem Optionen: --art huepfen / wackeln / pulsieren / schweben  --dauer 2  --formate webm,gif,webp
set "PY=%~dp0..\Tools\ComfyUI\python_embeded\python.exe"
if "%~1"=="" (
  echo Freigestellte Sticker ^(PNG mit Transparenz^) einfach auf diese Datei ziehen.
  echo In der Eingabeaufforderung: Sticker-animieren.bat bild.png --art wackeln --dauer 2
  pause
  exit /b
)
"%PY%" -I "%~dp0sticker_animation.py" %*
pause
