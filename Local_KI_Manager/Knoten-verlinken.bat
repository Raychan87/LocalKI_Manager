@echo off
chcp 65001 >nul
rem Verbindet comfy-mcp\custom_nodes mit ComfyUI (Junction). Einmal nach dem Kopieren/Klonen ausfuehren.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Knoten-verlinken.ps1"
pause
