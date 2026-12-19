# Compila EqDual en Release y lo instala en una carpeta fija del usuario (sin admin).
# Uso:  powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 [-Destino <carpeta>]
# Si la app instalada estaba abierta, la cierra para actualizarla y la vuelve a abrir.
param(
    [string]$Destino = (Join-Path $env:LOCALAPPDATA 'Programs\EqDual')
)
$ErrorActionPreference = 'Stop'

$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$raiz = (Resolve-Path "$PSScriptRoot\..").Path
$exe = Join-Path $Destino 'EqDual.exe'

# Solo se cierra la copia instalada (no una que se este ejecutando desde la carpeta de desarrollo)
$abierta = @(Get-Process EqDual -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
if ($abierta) {
    Write-Host 'Cerrando la copia instalada para actualizarla...'
    $abierta | Stop-Process -Force
    $abierta | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}

Write-Host "Publicando en $Destino ..."
# Dependiente del runtime (.NET 10 Desktop Runtime) y con ReadyToRun para arrancar mas rapido
& dotnet publish (Join-Path $raiz 'src\EqDual.App\EqDual.App.csproj') -c Release -r win-x64 `
    --self-contained false -p:PublishReadyToRun=true -o $Destino -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish fallo' }

if ($abierta) {
    Write-Host 'Abriendo la version nueva...'
    Start-Process $exe
}
Write-Host "Listo: $exe"
