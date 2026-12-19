# Comprobacion antes de cada push (la llama el hook de git .githooks/pre-push).
# Bloquea el push (exit 1) si hay cambios sin commitear, si no compila o si falla algun test.
# Se puede ejecutar a mano: powershell -File scripts/pre-push-check.ps1

# Los fallos se detectan por $LASTEXITCODE: en PowerShell 5.1, con 'Stop', la salida de error
# de dotnet se convertiria en excepcion
$ErrorActionPreference = 'Continue'

# El proceso que llama puede no tener dotnet en el PATH si se instalo despues: se recarga
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

Set-Location (Resolve-Path "$PSScriptRoot\..").Path

function Stop-Push($etapa, $salida) {
    [Console]::Error.WriteLine("Push bloqueado: fallo $etapa.`n" + (($salida | Select-Object -Last 40) -join "`n"))
    exit 1
}

# Se compila lo que hay en disco, pero el push sube lo commiteado: ambos deben coincidir
$pendientes = & git status --porcelain 2>&1
if ($pendientes) { Stop-Push 'la comprobacion: hay cambios sin commitear (commitea o descarta antes del push)' $pendientes }

Write-Host 'pre-push: compilando...'
$out = & dotnet build EqDual.slnx -c Release -v q 2>&1
if ($LASTEXITCODE -ne 0) { Stop-Push 'la compilacion' $out }

Write-Host 'pre-push: corriendo tests...'
$out = & dotnet test EqDual.slnx -c Release --no-build -v q 2>&1
if ($LASTEXITCODE -ne 0) { Stop-Push 'algun test' $out }

Write-Host 'pre-push: OK'
exit 0
