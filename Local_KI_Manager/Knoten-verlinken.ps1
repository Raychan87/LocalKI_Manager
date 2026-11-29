# Knoten-verlinken.ps1 – verbindet eigene ComfyUI-Knoten aus comfy-mcp\custom_nodes mit ComfyUI.
# Die echten Dateien liegen in comfy-mcp\custom_nodes (im Git-Repo), in ComfyUI\ComfyUI\custom_nodes
# steht nur eine Verknüpfung (Junction). ComfyUI merkt keinen Unterschied.
# Einmal nach dem Kopieren/Klonen ausführen; mehrfach ausführen schadet nicht.

$Root   = Split-Path -Parent $PSScriptRoot
$Quelle = Join-Path $Root 'comfy-mcp\custom_nodes'
$Ziel   = Join-Path $Root 'ComfyUI\ComfyUI\custom_nodes'
Add-Type -AssemblyName Microsoft.VisualBasic

if (-not (Test-Path $Ziel)) { Write-Host "  ComfyUI fehlt: $Ziel" -ForegroundColor Red; exit 1 }

foreach ($k in Get-ChildItem $Quelle -Directory) {
    $link = Join-Path $Ziel $k.Name
    $item = Get-Item $link -Force -ErrorAction SilentlyContinue
    if ($item -and $item.LinkType -eq 'Junction') {
        if ($item.Target -contains $k.FullName -or "$($item.Target)" -eq $k.FullName) {
            Write-Host "  $($k.Name): ist schon verknüpft." -ForegroundColor Green
            continue
        }
        $item.Delete()   # Junction auf alten Ort: nur die Verknüpfung entfernen
    }
    elseif ($item) {
        # Echter Ordner (alte Version oder Kopie): in den Papierkorb, die Dateien stehen ja in comfy-mcp
        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($link, 'OnlyErrorDialogs', 'SendToRecycleBin')
        Write-Host "  $($k.Name): alter Ordner liegt im Papierkorb." -ForegroundColor Yellow
    }
    New-Item -ItemType Junction -Path $link -Target $k.FullName | Out-Null
    Write-Host "  $($k.Name): verknüpft -> $($k.FullName)" -ForegroundColor Green
}
