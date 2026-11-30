# apply_real_photos.ps1
# Procesa las fotos reales aprobadas a 1024x1024 optimizadas, respalda las muestras y archiva la bandeja.
param(
    [string]$ManifestPath = "$PSScriptRoot\real_photos_batch1.json",
    [switch]$ArchiveInbox
)

$ErrorActionPreference = "Stop"

$scriptDir = $PSScriptRoot
$webDir = Split-Path -Parent $scriptDir
$fotosDir = Join-Path $webDir "fotos"
$publicDir = Join-Path $webDir "public\productos"
$backupDir = Join-Path $fotosDir "_backup_muestras"
$procesadasDir = Join-Path $fotosDir "_procesadas"
$descartadasDir = Join-Path $fotosDir "_descartadas"

if (-not (Test-Path $backupDir)) { New-Item -ItemType Directory -Path $backupDir | Out-Null }

Write-Host "Compilando ProductPhotoProcessor.cs..." -ForegroundColor Cyan
Add-Type -Path (Join-Path $scriptDir "ProductPhotoProcessor.cs") -ReferencedAssemblies System.Drawing

$items = Get-Content $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
Write-Host "Procesando $($items.Count) fotos reales..." -ForegroundColor Yellow

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$usedFiles = @{}
$backedUp = 0
$processed = 0

foreach ($item in $items) {
    $srcPath = Join-Path $fotosDir $item.file
    if (-not (Test-Path $srcPath)) {
        $altSrc = Join-Path $procesadasDir $item.file
        if (Test-Path $altSrc) {
            $srcPath = $altSrc
        } else {
            throw "No se encontro el archivo fuente: $($item.file)"
        }
    }

    $destPath = Join-Path $publicDir "$($item.slug).jpg"

    # Backup original sample once
    if (Test-Path $destPath) {
        $bakPath = Join-Path $backupDir "$($item.slug).jpg"
        if (-not (Test-Path $bakPath)) {
            Copy-Item $destPath $bakPath
            $backedUp++
        }
    }

    [ProductPhotoProcessor]::ProcessPhoto(
        $srcPath,
        $destPath,
        $item.mode,
        [double]$item.p1,
        [double]$item.p2,
        [double]$item.brightness,
        86
    )

    if ($item.PSObject.Properties.Name -contains "alsoCopyTo" -and $item.alsoCopyTo) {
        $aliasPath = Join-Path $publicDir "$($item.alsoCopyTo).jpg"
        if (Test-Path $aliasPath) {
            $aliasBak = Join-Path $backupDir "$($item.alsoCopyTo).jpg"
            if (-not (Test-Path $aliasBak)) {
                Copy-Item $aliasPath $aliasBak
                $backedUp++
            }
        }
        Copy-Item $destPath $aliasPath -Force
    }

    $usedFiles[$item.file] = $true
    $processed++
    if ($processed % 15 -eq 0 -or $processed -eq $items.Count) {
        Write-Host "[$processed/$($items.Count)] Procesados ($($sw.ElapsedMilliseconds) ms)" -ForegroundColor Gray
    }
}

if ($ArchiveInbox) {
    if (-not (Test-Path $procesadasDir)) { New-Item -ItemType Directory -Path $procesadasDir | Out-Null }
    if (-not (Test-Path $descartadasDir)) { New-Item -ItemType Directory -Path $descartadasDir | Out-Null }

    $inboxFiles = Get-ChildItem $fotosDir -File -Filter "*.jpg"
    $movedUsed = 0
    $movedDiscarded = 0
    foreach ($f in $inboxFiles) {
        if ($usedFiles.ContainsKey($f.Name)) {
            Move-Item $f.FullName (Join-Path $procesadasDir $f.Name) -Force
            $movedUsed++
        } else {
            Move-Item $f.FullName (Join-Path $descartadasDir $f.Name) -Force
            $movedDiscarded++
        }
    }
    Write-Host "Bandeja archivada: $movedUsed en fotos/_procesadas, $movedDiscarded en fotos/_descartadas." -ForegroundColor Cyan
}

$sw.Stop()
Write-Host "Listo! $processed fotos procesadas ($backedUp muestras respaldadas) en $([math]::Round($sw.Elapsed.TotalSeconds, 2))s." -ForegroundColor Green
