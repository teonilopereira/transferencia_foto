# Genera el .exe autónomo en "publish" y, si Inno Setup está instalado, el instalador en "dist".
# Uso (desde la carpeta del proyecto):  powershell -ExecutionPolicy Bypass -File installer\build.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish src/Transferencia.App -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish --nologo
if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación.' }
Remove-Item publish\*.xml -ErrorAction SilentlyContinue

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Host 'Listo: publish\Transferencia.exe (versión portable).'
    Write-Host 'Para generar el instalador hace falta Inno Setup 6 (winget install JRSoftware.InnoSetup).'
    exit 0
}

& $iscc installer\Transferencia.iss
if ($LASTEXITCODE -ne 0) { throw 'Falló la creación del instalador.' }
Write-Host 'Listo: el instalador está en la carpeta dist.'
