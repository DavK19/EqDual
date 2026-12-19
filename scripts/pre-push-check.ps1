# Comprobacion antes de cada push (la llama el hook de git .githooks/pre-push).
# Bloquea el push (exit 1) si hay cambios sin commitear, si se sube una rama que no es HEAD,
# si no compila o si falla algun test.
# Git pasa por stdin una linea por ref: "<ref local> <sha local> <ref remota> <sha remota>".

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

# 1. Solo se puede comprobar el codigo de HEAD: cualquier rama que se suba debe apuntar ahi
#    (los tags y los borrados de ramas no se comprueban)
$head = (& git rev-parse HEAD 2>$null)
$entrada = if ([Console]::IsInputRedirected) { [Console]::In.ReadToEnd() } else { '' }
foreach ($linea in ($entrada -split "`n" | Where-Object { $_.Trim() })) {
    $campos = $linea.Trim() -split '\s+'
    $refLocal, $shaLocal, $refRemota = $campos[0], $campos[1], $campos[2]
    $esBorrado = $shaLocal -match '^0+$'
    if (-not $esBorrado -and $refRemota -notlike 'refs/tags/*' -and $shaLocal -ne $head) {
        Stop-Push "la comprobacion: '$refLocal' no es el HEAD actual; haz checkout de esa rama antes del push" @()
    }
}

# 2. Se compila lo que hay en disco, pero el push sube lo commiteado: ambos deben coincidir
#    (2>$null: los avisos de git, como el de CRLF, no cuentan como cambios)
$pendientes = & git status --porcelain 2>$null
if ($LASTEXITCODE -ne 0) { Stop-Push 'git status' @() }
if ($pendientes) { Stop-Push 'la comprobacion: hay cambios sin commitear (commitea o descarta antes del push)' $pendientes }

# 3. Compilar y testear (si no se encuentra dotnet, se bloquea en vez de darlo por bueno)
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { Stop-Push 'la comprobacion: no se encontro dotnet en el PATH' @() }

Write-Host 'pre-push: compilando...'
$out = & dotnet build EqDual.slnx -c Release -v q 2>&1
if ($LASTEXITCODE -ne 0) { Stop-Push 'la compilacion' $out }

Write-Host 'pre-push: corriendo tests...'
$out = & dotnet test EqDual.slnx -c Release --no-build -v q 2>&1
if ($LASTEXITCODE -ne 0) { Stop-Push 'algun test' $out }

Write-Host 'pre-push: OK'
exit 0
