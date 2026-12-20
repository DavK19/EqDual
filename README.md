# EqDual

Interfaz ligera para **Equalizer APO** en Windows: corrección automática por audífono,
presets por aplicación y ChatMix (Discord ↔ juego) sin dispositivos virtuales ni latencia.

> Estado: en desarrollo (Fase 5 en curso: 5.1 y 5.2 cerradas; siguiente: 5.3 Editor de EQ y audífonos). Ver el [plan de implementación](docs/PLAN.md).

## Requisitos

- Windows 10/11
- [Equalizer APO](https://sourceforge.net/projects/equalizerapo/) instalado en los audífonos a usar
- .NET 10 SDK (para compilar)

## Compilar

Una vez por clon, activar el hook que compila y corre los tests antes de cada push:

```powershell
git config core.hooksPath .githooks
```

```powershell
dotnet build EqDual.slnx
dotnet test EqDual.slnx
dotnet run --project src/EqDual.App
```

## Instalar en el PC

Requiere el [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (viene incluido con el SDK).

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1
```

Instala en `%LocalAppData%\Programs\EqDual` (si ya estaba abierta, la actualiza y la reabre).
Después, en el menú de la bandeja: **Iniciar con Windows**.

## Estructura

```
src/EqDual.Core         Lógica: dispositivos, perfiles, config de APO, ChatMix
src/EqDual.App          Interfaz WPF + bandeja
tests/EqDual.Core.Tests Tests de la lógica
docs/PLAN.md            Plan y hoja de ruta
```
