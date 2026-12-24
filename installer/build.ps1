# Genera el .exe autónomo en "publish" y, si Inno Setup está instalado, el instalador en "dist".
# Uso (desde la carpeta del proyecto):  powershell -ExecutionPolicy Bypass -File installer\build.ps1
#
# Firma (opcional): si existen las variables SIGN_PFX_PATH (certificado .pfx de firma de código)
# y SIGN_PFX_PASSWORD, se firman el .exe y el instalador con signtool. Sin ellas no se firma nada.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Sign-File([string]$file) {
    if (-not $env:SIGN_PFX_PATH) { return }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw 'Hay certificado pero no se encontró signtool.exe (Windows SDK).' }
    & $signtool.FullName sign /f $env:SIGN_PFX_PATH /p $env:SIGN_PFX_PASSWORD /fd SHA256 `
        /tr http://timestamp.digicert.com /td SHA256 /d 'Transferencia de fotos' $file
    if ($LASTEXITCODE -ne 0) { throw "Falló la firma de $file" }
    Write-Host "Firmado: $file"
}

if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish src/Transferencia.App -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish --nologo
if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación.' }
Remove-Item publish\*.xml -ErrorAction SilentlyContinue
Sign-File (Join-Path $root 'publish\Transferencia.exe')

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
Get-ChildItem dist\*.exe | ForEach-Object { Sign-File $_.FullName }
Write-Host 'Listo: el instalador está en la carpeta dist.'
