@echo off
chcp 65001 >nul
setlocal
set "PY=%~dp0..\ComfyUI\python_embeded\python.exe"
set "MNZ=%~dp0..\ComfyUI\ComfyUI\custom_nodes\comfyui-malen-nach-zahlen"
if "%~1"=="" (
  echo Bilder einfach auf diese Datei ziehen.
  echo.
  echo Mit Optionen in der Eingabeaufforderung:
  echo   Malen-nach-Zahlen.bat bild.png --farben 24 --detail sehr-fein
  echo   Malen-nach-Zahlen.bat bild.png --palette "%MNZ%\paletten\acryl-24-beispiel.json"
  echo Detail: grob, mittel, fein, sehr-fein   Farben: Standard 20
  pause
  exit /b
)
"%PY%" -I "%MNZ%\malen_nach_zahlen.py" %*
pause
