# EqDual — instrucciones para Claude

App de bandeja en C# (.NET 10, WPF) que sirve de interfaz para Equalizer APO.
Plan, fases y arquitectura: `docs/PLAN.md` (mantenerlo al día al cerrar cada tarea de una fase).

## Idioma
- Respuestas, commits, comentarios de código y documentación en **español**.
- Identificadores de código (clases, métodos, variables) en inglés.

## Flujo de git
- Commits **directos a `main`**: sin ramas ni PRs.
- Mensaje: título corto en español (imperativo o descriptivo) y, si hace falta, detalle debajo.
- **Sin líneas de coautoría ni de atribución** en los commits.
- Commits pequeños y con sentido propio; no mezclar cambios no relacionados.
- Al cerrar una fase: tag `vX.Y.0` y release en GitHub.

## Antes de cada push (obligatorio)
1. `dotnet build EqDual.slnx` y `dotnet test EqDual.slnx` en verde.
   El hook de git `.githooks/pre-push` (que llama a `scripts/pre-push-check.ps1`) lo comprueba y
   **bloquea el push** si hay cambios sin commitear, no compila o falla un test. Commit y push van
   en comandos separados. Compilar el proyecto activa el hook en cualquier clon
   (`core.hooksPath = .githooks`); antes del primer push en un clon nuevo, comprobarlo con
   `git config --get core.hooksPath`.
   **Nunca** usar `git push --no-verify` ni desactivar el hook para saltarse la comprobación.
2. **Review del diff** con `/code-review` (nivel `medium`) sobre lo que se va a subir.
3. Resumirle al usuario los hallazgos y lo que se corrigió antes de hacer push.
   Si un hallazgo no se corrige, decir por qué.

## Política de tests: pocos y útiles
La suite debe mantenerse corta: se prefiere no tener un test a tener uno redundante.

- **Sí** se testea lógica pura con riesgo real de errores: generación de `active.txt`,
  compensación de preamp, resolución de perfiles por `.exe`, curva del ChatMix, lectura y escritura de settings.
- **No** se testean: interfaz WPF, envoltorios finos sobre APIs de Windows (se verifican a mano con el usuario),
  getters y setters, constructores triviales ni lo que ya garantiza el compilador.
- **Un test por comportamiento**, no por método. Casos parecidos van juntos en un `[Theory]`
  con `[InlineData]` en lugar de varios tests casi iguales.
- Antes de añadir un test, preguntarse: *¿detectaría un bug que ni la compilación ni la prueba manual
  detectarían?* Si la respuesta es no, no se añade.
- Sin mocks elaborados: si algo necesita mucho andamiaje para testearse, se separa la lógica pura
  y se testea solo esa parte.
- La suite completa debe correr en **menos de ~5 s**.
- Al cerrar cada fase: revisar la suite y **borrar** tests redundantes u obsoletos.

## Código
- Lógica en `EqDual.Core` (sin dependencias de WPF); interfaz y bandeja en `EqDual.App`.
- Priorizar bajo consumo: todo por eventos (nada de sondeos periódicos), liberar la ventana al cerrarla.
- Escrituras en `config\eqdual\` siempre atómicas (archivo temporal + reemplazo).
- Las APIs no documentadas de Windows (`IPolicyConfig`) quedan aisladas en una sola clase.

## Entorno
- `config.txt` de Equalizer APO solo contiene `Include: eqdual\active.txt`; la app escribe en
  `C:\Program Files\EqualizerAPO\config\eqdual\` (el usuario tiene permiso de escritura, sin admin).
- Si `dotnet` no aparece en el PATH de la sesión, recargar el PATH desde el registro (Machine + User).
