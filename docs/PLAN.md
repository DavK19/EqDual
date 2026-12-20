# EqDual — Plan de implementación

App de escritorio ligera para Windows que funciona como interfaz de **Equalizer APO** y
reemplaza a SteelSeries GG/Sonar en lo que respecta a presets de audio.

## Objetivos

- **Ligera**: residente en la bandeja con ~25–40 MB de RAM; sin sondeos periódicos (todo por eventos).
- **Sin latencia añadida**: no usa dispositivos virtuales; el audio sigue yendo directo al audífono
  y Equalizer APO lo procesa como hoy.
- **Reemplaza** la tarea programada `AudioAutoSwitch` y el script `auto-switch.ps1`.

## Stack

| Pieza | Elección | Motivo |
|---|---|---|
| Lenguaje / runtime | C# · .NET 10 (LTS) | Librerías maduras para audio de Windows, compila rápido |
| Interfaz | WPF | Nativa de Windows, sin navegador embebido |
| Audio | [NAudio](https://github.com/naudio/NAudio) (`NAudio.Wasapi`) | Dispositivos, notificaciones y volumen por app |
| Dispositivo predeterminado | Interfaz COM `IPolicyConfig` (no documentada, la misma que usan AudioDeviceCmdlets/SoundSwitch) | Windows no ofrece API pública para esto |
| Bandeja | [H.NotifyIcon.Wpf](https://github.com/HavenDV/H.NotifyIcon) | Icono y menú de bandeja para WPF |
| Tests | xUnit | Lógica pura (generación de config, reglas de perfiles, ChatMix) |
| Persistencia | JSON en `%AppData%\EqDual\settings.json` | Simple y fácil de respaldar |

## Arquitectura

```
EqDual.App (WPF)                 EqDual.Core (lógica, sin UI)
─────────────────                ─────────────────────────────────────────
TrayIcon / menú        ──────►   AppHost (orquesta servicios y estado)
MainWindow (se crea             ├─ DeviceService        dispositivos + notificaciones + cambiar predeterminado
  al abrir y se destruye        ├─ ForegroundWatcher    SetWinEventHook(EVENT_SYSTEM_FOREGROUND) → nombre del .exe
  al cerrar → libera RAM)       ├─ ProfileResolver      .exe activo → preset de uso
Hotkeys (RegisterHotKey)        ├─ ApoConfigWriter      genera eqdual\active.txt (escritura atómica)
Autostart (HKCU\...\Run)        ├─ ChatMixService       volumen por proceso: Discord ↔ resto
                                ├─ PresetLibrary        lee presets de corrección y de uso
                                └─ SettingsStore        JSON
```

### Cómo se aplica la EQ: dos capas

1. **Corrección del audífono** (AutoEq, siempre activa): depende del dispositivo conectado.
2. **Preset de uso** (Plano, Pasos, Música, Voces, Películas…): depende de la app en primer plano.

`config.txt` de Equalizer APO queda fijo con una sola línea que incluye el archivo que genera la app:

```
Include: eqdual\active.txt
```

y la app reescribe `active.txt` cuando cambia algo, por ejemplo:

```
# Generado por EqDual — no editar a mano
Device: UGREEN
Include: correction\TruthearGate.txt
Device: Arctis Nova 5
Include: correction\ArctisNova5.txt
Device: UGREEN;Arctis Nova 5
Preamp: -3.5 dB          # compensación automática del preset de uso
Include: use\Pasos.txt
Device: all
```

- **Compensación de ganancia**: el preamp extra se calcula a partir del mayor realce del preset de uso,
  para evitar saturación (distorsión) al apilar las dos capas.
- **Permisos**: `C:\Program Files\EqualizerAPO\config\eqdual\` recibe permiso de escritura para el usuario
  **una sola vez** (requiere admin en ese momento). Después la app nunca vuelve a pedir admin.
- **Escritura atómica**: se escribe un archivo temporal y se reemplaza, para que APO nunca lea un archivo a medias.

### Perfiles por app

- Regla: `nombre.exe` → preset de uso. Ejemplos: `cs2.exe` → Pasos, `chrome.exe` → Música.
- **Perfil por defecto** cuando la app activa no tiene regla (configurable: "Plano" o "mantener el último").
- Se ignoran la propia app, el escritorio y la barra de tareas, para no cambiar el preset al hacer alt-tab
  o abrir el menú Inicio.
- Antirrebote de ~300 ms para evitar cambios en ráfaga.
- Limitación conocida (opción A): el preset afecta a todo lo que suena en ese momento; si juegas con YouTube
  de fondo, YouTube también suena con el preset del juego. La EQ simultánea queda para la opción C (v2+).

### ChatMix (opción B)

- Slider de -100 (todo chat) a +100 (todo juego); en 0 ambos al 100 %.
- **Lado chat**: procesos configurables, por defecto `Discord.exe`.
- **Lado juego**: el resto de sesiones de audio del dispositivo activo.
- Se aplica también a sesiones nuevas (cuando un proceso empieza a sonar).
- Atajos globales para mover el slider (por ejemplo Ctrl+Alt+← / →).
- Al cerrar la app se restauran los volúmenes al 100 %.

## Fases y versiones

Cada fase termina con un tag `vX.Y.0` y un release en GitHub.

### Fase 0 — Base del proyecto · `v0.0.x`
- [x] Repo privado, solución (`Core`, `App`, `Tests`), configuración común.
- [x] CI con GitHub Actions: compilar y correr tests en cada push.
- [x] **Prueba de concepto crítica** (2026-12-19): APO **recarga en caliente** al reemplazar
      `eqdual\active.txt` (escritura atómica: archivo temporal + reemplazo, como usuario sin admin).
      Verificado de oído con un `Preamp: -25 dB` temporal. No hace falta tocar `config.txt`.
- [x] Configuración inicial aplicada a mano en este PC (una vez, admin): `eqdual\` con permiso de
      modificación para el usuario, `correction\` con los presets, `config.txt` → `Include: eqdual\active.txt`
      (respaldo en `config.txt.pre-eqdual`).
- [ ] Convertir esa configuración inicial en un script/acción de la app para el segundo PC
      (y desactivar `EnableTrace` de APO, activado durante la prueba).

### Fase 1 — Núcleo: dispositivos y EQ base · `v0.1.0`
- [x] `DeviceService`: listar, detectar conexión/desconexión por eventos, cambiar salida y micrófono predeterminados.
- [x] Reglas dispositivo → audífono (patrones `UGREEN`, `Arctis Nova 5`) en settings.
- [x] `ApoConfigBuilder` + escritura atómica de `active.txt` con la capa de corrección.
- [x] Icono de bandeja con estado (verde/gris + audífono activo en el tooltip y el menú) y salir.
- [x] Verificado con el usuario (2026-12-19): cambio IEMs ↔ Nova 5 en ambas direcciones con la tarea
      `AudioAutoSwitch` detenida. Reposo: ~68 MB (Debug), sin consumo de CPU entre eventos.
- [x] Arranque con Windows (adelantado de la Fase 4): opción en el menú de la bandeja (`HKCU\...\Run`).
- [x] `scripts/publish.ps1`: instala en `%LocalAppData%\Programs\EqDual` (Release, ReadyToRun, ~4 MB).
- [x] Migración: tarea `AudioAutoSwitch` eliminada (2026-12-19). La carpeta del script anterior queda como respaldo.
- [x] Confirmado tras reiniciar (2026-12-19): la app arranca sola → tag `v0.1.0`.

### Fase 2 — Perfiles por app · `v0.2.0`
- [x] `ForegroundWatcher` (SetWinEventHook fuera de proceso) + `ProfileResolver`.
- [x] Presets de uso iniciales: Plano, Pasos, Música, Voces, Películas (solo se crean si faltan).
- [x] Compensación automática de preamp (respuesta real de los biquads) y recálculo al editar un preset.
- [x] Menú de bandeja: preset actual, forzar uno a mano y "Asignar preset a <última app>".
- [x] Verificado con el usuario (2026-12-19): cambio instantáneo, manual y por regla, sin cortes.
      APO carga bien los presets con tilde (`Música.txt`).
- [x] Nombre visible de las apps (descripción del .exe; apps de la Store vía su ventana real).
- [x] Cerrada como `v0.2.0` (2026-12-19).

### Fase 3 — ChatMix · `v0.3.0`
- [x] `ChatMixService` (volumen por proceso; respeta el nivel propio de cada app en el mezclador y lo restaura al cerrar).
- [x] Slider en el menú de la bandeja (con rueda), rueda sobre el icono (Raw Input solo mientras el puntero
      está encima) y atajos globales configurables (`RegisterHotKey`, sin hooks).
- [x] Perilla del teclado (Yunzii AL80): Ctrl+girar = ChatMix, Ctrl+pulsar = centrar; sin Ctrl sigue
      siendo el volumen. Verificado con el usuario (2026-12-19).
- [x] Volumen base por app guardado en disco (`chatmix-volumes.json`) para no acumular atenuación
      entre reinicios; cierre ordenado al actualizar (`Local\EqDual.Exit`).
- [x] Cerrada como `v0.3.0` (2026-12-19).
- [x] Indicador en pantalla (OSD) al cambiar el ChatMix dentro de un juego → hecho en la Fase 4.
- [ ] Idea: leer la rueda física de ChatMix de los Nova 5 (protocolo USB/HID, sin Sonar) → investigar.

### Fase 4 — Interfaz y pulido · `v0.4.0`
- [x] Ventana principal (tema Fluent): Inicio (estado, preset, ChatMix), Reglas por app (editar, quitar,
      agregar desde apps recientes o buscando el .exe) y Opciones. Se descarta al cerrarla.
- [x] Indicador en pantalla del ChatMix (sin tomar el foco ni recibir clics).
- [x] Abrir EqDual.exe con la app ya corriendo abre su ventana.
- [x] Indicador verificado en juego por el usuario sin perder el foco (2026-12-19).
- [x] Cerrada como `v0.4.0` (2026-12-19). El aspecto de la ventana y del indicador se rediseña en la Fase 5.
- [x] Arranque con Windows (`HKCU\...\Run`) — hecho en la Fase 1.
- [x] Publicación: ejecutable único (4,1 MB), dependiente del runtime (.NET 10 Desktop Runtime), con ReadyToRun.
- [x] RAM medida (2026-12-19, AMD + 16 núcleos):

      | Situación | En uso (working set) | Privada |
      |---|---|---|
      | Reposo (30 s tras arrancar) | ~9 MB | ~25 MB |
      | Ventana abierta | ~96 MB | ~50 MB |
      | Tras cerrar la ventana | ~17 MB | ~51 MB |

      Hallazgos: con aceleración por GPU, WPF cargaba el driver gráfico y reservaba ~75 MB en reposo
      → dibujo por software (`RenderMode.SoftwareOnly`). El GC no corría nunca en reposo → una
      recolección puntual 10 s después de arrancar y al cerrar la ventana.

### Fase 5 — Ampliación
Todo lo adicional, al estilo de SteelSeries Sonar (pedido del usuario, 2026-12-19). Diseño acordado en un canvas
(Mezclador, Editor de EQ, Audífonos, Primer arranque, Indicador, Aviso de preset, Aviso de audífono nuevo,
Icono, Opciones). Decisiones: barra lateral, tema oscuro, **color de resalte elegible por el usuario** (verde por
defecto), **icono «Ecualizador»** (tres bandas unidas por la curva, en el color de resalte, también en la bandeja),
animaciones suaves que respetan «reducir movimiento».

Entregas propuestas (cada una cierra con su versión):

#### 5.1 — Nueva interfaz · `v0.5.0`
- [x] Ventana nueva con barra lateral, tema oscuro/claro, color de resalte y animaciones. Con el dibujo por
      software (Fase 4), animaciones cortas y solo con la ventana abierta; medir CPU. El indicador y los avisos
      sobre un juego no se animan (o solo un fundido breve).
- [x] Icono nuevo (`.ico` del ejecutable y bandeja, refinado a 16 px) en el color de resalte. «Sin audífono» no
      depende del color: icono atenuado y tachado, para distinguirlo con cualquier resalte (incluso uno gris).
- [x] **Mezclador**: canales Juego / Chat / Media con volumen por app y el ChatMix arriba (el slider fija el
      nivel propio de la app y el ChatMix atenúa encima). Hasta la 5.5 hay un solo preset activo a la vez: el
      Mezclador muestra ese preset, no uno por canal (el preset por canal llega con la EQ simultánea).
- [x] Indicador del ChatMix rediseñado y pantalla de Opciones (apariencia y avisos).
- [x] Extras pedidos durante la entrega: bloques de apps arrastrables entre canales, elegir el audífono activo
      cuando hay varios conectados (ventana y bandeja; la elección se olvida al desconectarlo), barra lateral
      minimizable, ChatMix como barra de balance con marca central y nombres de apps de la Store desde su paquete.
      Medido en reposo con la ventana cerrada: ~21 MB de memoria activa y 0 % de CPU.

#### 5.2 — Avisos · `v0.6.0`
- [x] **Aviso de preset al abrir una app** (juego configurado o nuevo), con el icono del `.exe`: cambiar solo esta
      vez o guardar como regla; temporal, desactivable por app o del todo, en la esquina elegida, sin quitar el foco.
      Sale **una vez por inicio del proceso** (nuevo PID de ese exe), no en cada cambio de foco ni al alternar con Alt+Tab.
- [x] **Aviso de audífono nuevo** (USB o Bluetooth): en Bluetooth la salida estéreo (no la de manos libres);
      «Configurar» abre Audífonos con ese dispositivo elegido. Antes, medir qué tipo (form factor) informan los
      dispositivos reales (CM720, dongle Arctis, Bluetooth): muchos USB dicen «Speakers». Si el filtro no es fiable,
      avisar por toda salida nueva excepto pantallas (HDMI/DisplayPort), con «No es un audífono» para silenciarla.
- [x] Decisiones de la entrega: el aviso de preset es solo para juegos (nunca chat, música, navegadores ni sistema,
      aunque tengan regla); un juego nuevo se detecta por ventana sin bordes que cubre el monitor; no avisa de apps
      ya abiertas al iniciar EqDual. Medido: CM720 y Arctis informan «audífonos» por USB, pantallas «audio de
      pantalla» por HDAUDIO y lo virtual (Sonar, Steam) por ROOT, así que se avisa por salidas externas (USB o
      Bluetooth estéreo) que no sean pantallas, una vez por aparato y por sesión. «Configurar» registra el audífono
      con corrección vacía y lo deja activo (el editor completo llega en la 5.3). En Bluetooth, el micrófono de manos
      libres nunca se pone como predeterminado. El micrófono de audífonos con nombre genérico se elige a mano en la 5.3.

#### 5.3 — Editor de EQ y audífonos · `v0.7.0`
- [x] **Editor de EQ**: bandas con la curva en vivo, preamp automático, comparar con Plano y presets de uso propios.
      Página Ecualizador con pestañas «Presets de uso» / «EQ del audífono»: arrastrar puntos (rueda = Q, doble clic
      agrega), tabla de bandas, nuevo / guardar como / importar (.txt de APO o AutoEq) / borrar los propios. Lo
      editado se oye al momento desde archivos aparte (`preview-use.txt`, `preview-correction.txt`) incluidos en
      `active.txt`, sin tocar el guardado hasta Guardar. Los archivos con líneas que el editor no sabe escribir
      (GraphicEQ, Channel…) se abren solo para ver. Los presets incluidos se editan pero no se borran (se recrearían).
- [x] **Renombrar audífonos** desde la pantalla Audífonos: el nombre visible es propio (p. ej. «Truthear Gate»)
      y se muestra aparte el nombre que da Windows al dispositivo (p. ej. «UGREEN CM720»), que es el que se usa
      para reconocerlo. El nombre se ve en la ventana, la bandeja, el indicador y los avisos. También se elige la
      salida y el micrófono (guardado por id: resuelve los de nombre genérico), y `active.txt` usa el GUID de la
      salida conectada además del patrón.
- [x] **EQ por audífono editable con variantes** (Neutra, Más graves…) y búsqueda de su corrección en AutoEq.
      Variantes en el perfil (`Variants`; la activa es `CorrectionPreset`), archivos nuevos en `correction\variantes\`.
      AutoEq: se descarga `results/INDEX.md` del repositorio público (caché de una semana en la carpeta de settings)
      y el `ParametricEQ.txt` de la medición elegida.

#### 5.4 — Para cualquier PC · `v0.8.0`
- [x] **Primer arranque guiado**: detectar Equalizer APO, preparar carpeta y permisos (un aviso de administrador),
      elegir y nombrar audífonos. Audífonos configurables desde la app (nada fijo en el código).
      Asistente (`SetupWindow`) que se abre la primera vez, si APO deja de estar listo o desde la bandeja. APO se
      detecta por su registro (`HKLM\SOFTWARE\EqualizerAPO`) y por salida (su CLSID en `FxProperties`). «Preparar»
      relanza el exe elevado con `--prepare-apo`: crea `config\eqdual` con permiso de modificación para el usuario
      y deja `config.txt` en `Include: eqdual\active.txt` (copia del anterior en `config.txt.antes-de-eqdual*`).
- [x] **Release para terceros** (un amigo del usuario, con otro teclado y audífonos).
      Decidido: el repo pasa a **público** y el release lleva **un exe autocontenido** (trae .NET, ~66 MB, funciona
      sin instalar el runtime): `scripts/publish.ps1 -Release <carpeta>`. Para uso propio sigue el exe liviano.
      El asistente ofrece «Instalar en mi usuario» (copia el exe a `%LocalAppData%\Programs\EqDual`) para que el
      arranque con Windows no dependa de la descarga. El correo de autor del historial se reescribió al privado de
      GitHub (2026-12-20). README orientado a quien lo instala.

### v1.0 — Primer release público
Adelantada por decisión del usuario (2026-12-20): con la 5.4 cerrada, la 1.0 es el release para que lo pruebe un
amigo. La 5.5 (EQ simultánea) pasa a «después de v1».
- [x] Release `v1.0.0` con el exe autocontenido y el repo público.
- [ ] Validación: una semana de uso real (propio y del amigo) sin incidencias; lo que aparezca va en `v1.0.x`.
  - `v1.0.1`: el aviso de juego nuevo esperaba solo ~15 s a que el juego pasara a pantalla completa; los que se
    abren desde un launcher (Zenless Zone Zero desde HoYoPlay) tardan más. Ahora espera ~90 s. Riesgo aceptado: una
    app sin regla que entre a pantalla completa en ese tiempo (un video, una presentación) puede recibir el aviso.

### Después de v1 — EQ simultánea (antes 5.5)
- [ ] **EQ distinta por canal al mismo tiempo** con dispositivos virtuales (opción C; medir latencia antes).
- [ ] **Buscar e importar presets de uso** desde fuentes externas.

## Ideas para después de v1

- Importar presets personalizados propios de SteelSeries GG.
- Micrófono: EQ y supresión de ruido (RNNoise como plugin VST en APO).
- Audio espacial con HeSuVi.
- Opción C: EQ simultánea juego/chat con dispositivos virtuales (evaluar latencia real antes).
  Junto con ella: **buscar e importar presets de uso ya armados desde fuentes externas** dentro de la app
  (pedido del usuario, 2026-12-19). Falta investigar qué fuentes hay con formato APO y licencia usable
  (comunidades de Equalizer APO/Peace, repos de GitHub, squig.link...), y cómo combinarlas con varios
  presets activos a la vez.
- Exportar e importar la configuración.

## Fuentes de presets

- **AutoEq** — `github.com/jaakkopasanen/AutoEq`: miles de correcciones en formato APO (de aquí salen los actuales).
- Mediciones: oratory1990, Rtings, Crinacle, bases de datos de squig.link.
- Presets de uso: propios, definidos como capas sobre la corrección.

## Pruebas

- **Automáticas (xUnit)**: generación de `active.txt`, compensación de preamp, resolución de perfiles,
  curva del ChatMix, lectura y escritura de settings.
- **Manuales** (lista de verificación por release): cambiar de audífono, alt-tab entre juego y navegador,
  ChatMix con Discord en llamada, reinicio del PC, desconexión en caliente.

## Riesgos

| Riesgo | Mitigación |
|---|---|
| APO no recarga al cambiar un archivo incluido | Prueba en Fase 0; alternativa: actualizar la fecha de `config.txt` |
| `IPolicyConfig` es una API no documentada | Es estable desde Windows 7 y la usa medio ecosistema; aislada en una sola clase |
| Juegos con anti-cheat y hooks | Solo se usa `SetWinEventHook` fuera de proceso (no inyecta nada en el juego) |
| Cambios de preset audibles (clic) | Antirrebote; APO aplica la nueva config sin cortes en la mayoría de casos — verificar |
