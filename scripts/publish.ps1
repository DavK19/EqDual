# Compila EqDual en Release y lo instala en una carpeta fija del usuario (sin admin).
# Uso:  powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 [-Destino <carpeta>]
# Si la app instalada estaba abierta, la cierra para actualizarla y la vuelve a abrir.
#
# Con -Release <carpeta> arma el exe para un release de GitHub y no instala nada: autocontenido (trae .NET,
# ~66 MB) para que funcione en cualquier PC sin instalar el runtime. Para uso propio basta el liviano.
param(
    [string]$Destino = (Join-Path $env:LOCALAPPDATA 'Programs\EqDual'),
    [string]$Release
)
$ErrorActionPreference = 'Stop'

$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$raiz = (Resolve-Path "$PSScriptRoot\..").Path

if ($Release) {
    $Release = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Release).TrimEnd('\')
    $instalacion = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destino).TrimEnd('\')
    if ($Release -eq $instalacion) { throw 'La carpeta del release no puede ser la de instalacion' }
    Write-Host "Armando el exe autocontenido en $Release ..."
    # En una carpeta temporal y solo se copia el exe: restos de otras compilaciones no llegan al release
    $temporal = Join-Path ([IO.Path]::GetTempPath()) ("EqDual-release-" + [guid]::NewGuid())
    try {
        & dotnet publish (Join-Path $raiz 'src\EqDual.App\EqDual.App.csproj') -c Release -r win-x64 `
            --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true -p:DebugType=embedded -o $temporal -v q
        if ($LASTEXITCODE -ne 0) { throw 'dotnet publish fallo' }
        New-Item -ItemType Directory -Force $Release | Out-Null
        Copy-Item (Join-Path $temporal 'EqDual.exe') $Release -Force
    }
    finally {
        Remove-Item $temporal -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Listo: $(Join-Path $Release 'EqDual.exe')"
    return
}
# Ruta absoluta y sin barra final, para poder compararla con la ruta del proceso abierto
# (relativa a la carpeta actual de PowerShell, no a la del proceso .NET)
$Destino = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destino).TrimEnd('\')
$exe = Join-Path $Destino 'EqDual.exe'

# Solo se cierra la copia instalada (no una que se este ejecutando desde la carpeta de desarrollo)
$abierta = @(Get-Process EqDual -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
if ($abierta) {
    Write-Host 'Cerrando la copia instalada para actualizarla...'
    # Cierre ordenado (la app restaura los volumenes del ChatMix al salir); a la fuerza solo si no responde
    $salir = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting('Local\EqDual.Exit', [ref]$salir)) {
        [void]$salir.Set()
        $salir.Dispose()
        $abierta | Wait-Process -Timeout 5 -ErrorAction SilentlyContinue
    }
    # Variable aparte: $abierta se usa al final para decidir si se vuelve a abrir
    $sinCerrar = @($abierta | Where-Object { -not $_.HasExited })
    if ($sinCerrar) {
        Write-Host 'No respondio: se cierra a la fuerza'
        $sinCerrar | Stop-Process -Force
        $sinCerrar | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
    }
}

try {
    Write-Host "Publicando en $Destino ..."
    # Ejecutable unico, dependiente del runtime (.NET 10 Desktop Runtime) y con ReadyToRun para arrancar
    # mas rapido. Se publica en una carpeta temporal y luego se copia: asi no quedan restos de versiones
    # anteriores (las .dll sueltas de antes) y una publicacion fallida no deja la instalacion a medias
    $temporal = Join-Path ([IO.Path]::GetTempPath()) ("EqDual-publish-" + [guid]::NewGuid())
    try {
        & dotnet publish (Join-Path $raiz 'src\EqDual.App\EqDual.App.csproj') -c Release -r win-x64 `
            --self-contained false -p:PublishReadyToRun=true -p:PublishSingleFile=true `
            -p:DebugType=embedded -o $temporal -v q
        if ($LASTEXITCODE -ne 0) { throw 'dotnet publish fallo' }
        New-Item -ItemType Directory -Force $Destino | Out-Null
        # Solo se borran los archivos que dejaban las versiones de varios archivos (no toca nada ajeno)
        Get-ChildItem $Destino -File | Where-Object { $_.Name -match '^(EqDual.*|H\..*|NAudio\..*|System\..*)\.(dll|pdb|json)$' } |
            Remove-Item -Force
        Copy-Item (Join-Path $temporal '*') $Destino -Force
    }
    finally {
        Remove-Item $temporal -Recurse -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Listo: $exe"
}
finally {
    # Aunque la publicacion falle, la app que estaba abierta vuelve a abrirse (la version anterior)
    if ($abierta -and (Test-Path $exe)) {
        Write-Host 'Abriendo EqDual de nuevo...'
        Start-Process $exe
    }
}
