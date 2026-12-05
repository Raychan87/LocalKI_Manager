@echo off
chcp 65001 >nul
setlocal
set "PY=%~dp0..\Tools\ComfyUI\python_embeded\python.exe"
set "PBN=%~dp0custom_nodes\comfyui-paint-by-numbers"
if "%~1"=="" (
  echo Bilder einfach auf diese Datei ziehen.
  echo.
  echo Mit Optionen in der Eingabeaufforderung:
  echo   paint-by-numbers.bat bild.png --colors 24 --detail very_fine
  echo   paint-by-numbers.bat bild.png --palette "%PBN%\palettes\acrylic-24-example.json"
  echo   paint-by-numbers.bat bild.png --paper A3 --orientation landscape --lines off
  echo Papier: A5, A4, A3   Ausrichtung: auto, portrait ^(hoch^), landscape ^(quer^)
  echo Detail: coarse, medium, fine, very_fine ^(auch grob, mittel, fein, sehr-fein^)   Farben: Standard 20
  pause
  exit /b
)
"%PY%" -I "%PBN%\paint_by_numbers.py" %*
pause
