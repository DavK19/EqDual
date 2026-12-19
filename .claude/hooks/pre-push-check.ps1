# Hook PreToolUse de Claude Code: antes de cualquier "git push", compila y corre los tests.
# Si algo falla, sale con codigo 2 y el push se bloquea (el motivo llega a Claude por stderr).
$ErrorActionPreference = 'Stop'

$payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
$cmd = "$($payload.tool_input.command)"
# Solo el subcomando real: "git push", "git -C ruta push", "cd x && git push"...
# (no "git commit -m 'pre-push'", ni "git stash push", ni "git log --grep push")
$esPush = '(^|[;&|\r\n(]\s*)git(\s+(-[Cc]\s+\S+|--?[\w-]+(=\S+)?))*\s+push(\s|$)'
if ($cmd -notmatch $esPush) { exit 0 }

# A partir de aqui los fallos se detectan por $LASTEXITCODE: en PowerShell 5.1, con 'Stop',
# la salida de error de dotnet se convertiria en excepcion (exit 1 en vez de 2 = no bloquea)
$ErrorActionPreference = 'Continue'

# El proceso de Claude puede no tener dotnet en el PATH si se instalo despues: se recarga
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

$root = if ($env:CLAUDE_PROJECT_DIR) { $env:CLAUDE_PROJECT_DIR } else { (Resolve-Path "$PSScriptRoot\..\..").Path }
Set-Location $root

function Stop-Push($etapa, $salida) {
    [Console]::Error.WriteLine("Push bloqueado: fallo $etapa.`n" + (($salida | Select-Object -Last 40) -join "`n"))
    exit 2
}

# Se compila lo que hay en disco, pero el push sube lo commiteado: ambos deben coincidir
$pendientes = & git status --porcelain 2>&1
if ($pendientes) { Stop-Push 'la comprobacion: hay cambios sin commitear (commitea o descarta antes del push)' $pendientes }

$out = & dotnet build EqDual.slnx -c Release -v q 2>&1
if ($LASTEXITCODE -ne 0) { Stop-Push 'la compilacion' $out }

$out = & dotnet test EqDual.slnx -c Release --no-build -v q 2>&1
if ($LASTEXITCODE -ne 0) { Stop-Push 'algun test' $out }

exit 0
