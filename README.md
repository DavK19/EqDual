# EqDual

Interfaz ligera para **Equalizer APO** en Windows, pensada para reemplazar el ecualizador de SteelSeries GG/Sonar
sin dispositivos virtuales ni latencia:

- **Corrección automática por audífono**: al conectar unos audífonos se aplica su EQ (con variantes como «Neutra» o
  «Más graves») y, si quieres, pasan a ser la salida y el micrófono predeterminados de Windows.
- **Presets según la app en primer plano**: por ejemplo «Pasos» al jugar y «Música» en Spotify, sumados encima de
  la corrección del audífono.
- **Ecualizador** con curva en vivo: los cambios se oyen al momento. Correcciones medidas para miles de audífonos
  desde [AutoEq](https://github.com/jaakkopasanen/AutoEq).
- **ChatMix**: balance entre Discord y el resto con una perilla o atajo de teclado, más un mezclador por app.
- Avisos al abrir un juego nuevo o conectar audífonos nuevos, e indicador en pantalla.

## Instalar

1. Instala [Equalizer APO](https://sourceforge.net/projects/equalizerapo/) (gratis). Al instalarlo te pide elegir
   las salidas de audio: **marca la de tus audífonos** y reinicia Windows.
2. Descarga `EqDual.exe` de la [última versión](../../releases/latest) y ábrelo. No hace falta instalar nada más.
   - Windows puede mostrar «Windows protegió su PC» porque el exe no está firmado: **Más información → Ejecutar de
     todas formas**.
3. Se abre un asistente que, en orden:
   - copia EqDual a tu carpeta de programas (`%LocalAppData%\Programs\EqDual`), para que puedas borrar la descarga;
   - prepara Equalizer APO para EqDual (Windows pide permiso de administrador una sola vez; tu configuración anterior
     de Equalizer APO queda guardada como copia);
   - te deja marcar tus audífonos y elegir si EqDual arranca con Windows.

EqDual queda en la bandeja del sistema (junto al reloj): clic para abrir la ventana, clic derecho para el menú.
El asistente se puede volver a abrir desde ese menú.

### Si algo no suena

- **La EQ no cambia nada**: Equalizer APO tiene que estar instalado en esa salida. La página Audífonos lo avisa; se
  arregla con «Asistente de configuración…» → abrir el selector de salidas de Equalizer APO, y reiniciando.
- **Todo suena a estática**: suele ser el DAC o la tarjeta USB, no la EQ. Desconectarlo y volver a conectarlo lo arregla.
- El registro está en `%LocalAppData%\EqDual\eqdual.log` (menú de la bandeja → «Abrir registro»).

## Desarrollo

Requiere el .NET 10 SDK. Una vez por clon, activar el hook que compila y corre los tests antes de cada push:

```powershell
git config core.hooksPath .githooks
dotnet build EqDual.slnx
dotnet test EqDual.slnx
dotnet run --project src/EqDual.App
```

Instalar la versión local (exe liviano, necesita el .NET 10 Desktop Runtime; si EqDual estaba abierto lo actualiza):

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1
```

Exe autocontenido para un release (trae .NET, ~66 MB):

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish.ps1 -Release <carpeta>
```

```
src/EqDual.Core         Lógica: dispositivos, perfiles, config de APO, presets, ChatMix, AutoEq
src/EqDual.App          Interfaz WPF, bandeja y asistente
tests/EqDual.Core.Tests Tests de la lógica
docs/PLAN.md            Plan, decisiones y hoja de ruta
```
