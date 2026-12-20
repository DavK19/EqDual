using System.Diagnostics;
using System.IO;
using System.Windows;
using EqDual.Core;
using EqDual.Core.Settings;
using EqDual.Core.Util;

namespace EqDual.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private AppHost? _host;
    private TrayIcon? _tray;
    private MessageWindow? _messages;
    private MainWindow? _window;
    private ChatMixOsd? _osd;
    private PresetToast? _toast;
    private HeadphoneToast? _headphoneToast;
    private EventWaitHandle? _exitSignal;
    private RegisteredWaitHandle? _exitWait;
    private EventWaitHandle? _openSignal;
    private RegisteredWaitHandle? _openWait;
    private Action? _openWindow;
    private bool _openRequested;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Herramienta de desarrollo: genera el .ico del ejecutable a partir del mismo dibujo (ver docs)
        if (e.Args is ["--write-icon", var iconPath])
        {
            File.WriteAllBytes(iconPath, AppIcon.RenderIco(AppIcon.Parse(Appearance.DefaultAccent), true, 16, 24, 32, 48, 64, 256));
            Shutdown();
            return;
        }

        // Copia elevada que lanza el asistente para preparar Equalizer APO (ver ApoSetup): hace eso y termina
        if (e.Args is ["--prepare-apo", var configDir, var sid])
        {
            Shutdown(ApoSetup.RunElevatedPart(configDir, sid));
            return;
        }

        // Una sola instancia: si ya hay una corriendo, se le pide que abra su ventana y esta se cierra
        _singleInstance = new Mutex(true, @"Local\EqDual", out var isFirst);
        // Recién copiada por «Instalar en mi usuario»: la copia anterior está cerrándose, se espera a que suelte
        if (!isFirst && e.Args is [SelfInstall.AfterInstallArg])
        {
            try
            {
                // Generoso: al salir restaura volúmenes y escribe la config de APO
                isFirst = _singleInstance.WaitOne(TimeSpan.FromSeconds(60));
            }
            catch (AbandonedMutexException)
            {
                isFirst = true; // la anterior terminó sin soltarlo: igual es nuestro
            }
            if (!isFirst)
            {
                MessageBox.Show("La copia anterior de EqDual no terminó de cerrarse. Ciérrala desde la bandeja y vuelve a abrir EqDual.",
                    "EqDual", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }
        }
        if (!isFirst)
        {
            if (EventWaitHandle.TryOpenExisting(@"Local\EqDual.Open", out var open))
                using (open)
                {
                    // Windows solo deja pasar al frente la ventana de otro proceso si quien tiene el foco lo permite
                    AllowSetForegroundWindow(-1);
                    open.Set();
                }
            Shutdown();
            return;
        }

        // Abrir EqDual.exe con la app ya corriendo (menú Inicio, acceso directo) abre la ventana. Se escucha
        // desde ya: si llega mientras arranca, se abre al terminar de arrancar
        _openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\EqDual.Open");
        _openWait = ThreadPool.RegisterWaitForSingleObject(_openSignal, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_openWindow is null) _openRequested = true;
            else _openWindow();
        }), null, Timeout.Infinite, executeOnlyOnce: false);

        // Señal de cierre ordenado (la usa scripts/publish.ps1 al actualizar): así se restauran los volúmenes
        _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\EqDual.Exit");
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitSignal,
            (_, _) => Dispatcher.BeginInvoke(() => Shutdown()), null, Timeout.Infinite, executeOnlyOnce: true);

        // Dibujo por software: la interfaz es simple, y con aceleración por GPU WPF carga el driver gráfico en el
        // proceso, que reserva decenas de MB (unos 75 MB con AMD) aunque la app esté en reposo en la bandeja
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error($"Error no controlado: {args.Exception}");
            args.Handled = true;
        };

        Log.Info($"EqDual {typeof(App).Assembly.GetName().Version} iniciando");
        try
        {
            var store = SettingsStore.Default;
            var settings = store.Load();
            // La carpeta de EqDual va dentro de la config que usa Equalizer APO (según su registro): si se instaló
            // o se movió a otra, se sigue a esa aunque quede la vieja
            var apo = EqDual.Core.Apo.ApoInstallation.Check();
            if (apo.EqDualDirectory is { } apoDir && !string.Equals(apoDir, settings.ApoEqDualDirectory, StringComparison.OrdinalIgnoreCase))
            {
                settings.ApoEqDualDirectory = apoDir;
                store.TryUpdate(s => s.ApoEqDualDirectory = apoDir);
                Log.Info($"Carpeta de EqDual en Equalizer APO: {apoDir}");
            }

            // Se crea en el hilo de la interfaz: el detector de primer plano necesita su bucle de mensajes
            var host = new AppHost(settings, store);
            _host = host;
            // Tema Fluent desde el arranque: los estilos de las ventanas se resuelven al crearlas
            ThemeMode = UiTheme.IsDark(host.Appearance) ? ThemeMode.Dark : ThemeMode.Light;

            var messages = new MessageWindow();
            _messages = messages;
            var tray = new TrayIcon(host, messages,
                openWindow: () => OpenWindow(host, store),
                showOsd: () => ShowOsd(host),
                openSettings: () => OpenInShell(store.FilePath),
                openLog: () => OpenInShell(Log.FilePath),
                openPresets: () => OpenInShell(host.UsePresetsDirectory),
                openSetup: () => ShowSetup(host),
                exit: () =>
                {
                    if (CloseMainWindow()) Shutdown();
                });
            _tray = tray;

            host.StateChanged += state => Dispatcher.BeginInvoke(() =>
            {
                tray.Update(state);
                _window?.UpdateState(state);
            });
            host.AppearanceChanged += look => Dispatcher.BeginInvoke(() =>
            {
                tray.SetAccent(look.AccentColor);
                _window?.ApplyAppearance(look);
            });
            host.PresetNoticeRaised += notice => Dispatcher.BeginInvoke(() =>
            {
                var look = host.Appearance;
                _toast ??= new PresetToast(host);
                _toast.ShowNotice(notice, host.Options.NoticeCorner, look.AccentColor, UiTheme.AnimationsOn(look));
            });
            host.HeadphoneNoticeRaised += notice => Dispatcher.BeginInvoke(() =>
            {
                var look = host.Appearance;
                _headphoneToast ??= new HeadphoneToast(host, (name, added) =>
                {
                    OpenWindow(host, store);
                    _window?.ShowHeadphones(name, added);
                });
                _headphoneToast.ShowNotice(notice, host.Options.NoticeCorner, look.AccentColor, UiTheme.AnimationsOn(look));
            });
            host.Start();
            tray.Update(host.State);
            RegisterHotkeys(messages, host, settings, () => ShowOsd(host));

            _openWindow = () => OpenWindow(host, store);
            // Primer arranque (o Equalizer APO sin preparar): el asistente; si no, lo de siempre
            if (apo.Status != EqDual.Core.Apo.ApoStatus.Ready || (!host.SetupDone && host.Headphones.Count == 0))
                ShowSetup(host, openWindowAfter: !host.SetupDone || _openRequested); // si no, solo quedaría la bandeja
            else if (_openRequested) _openWindow();

            // El arranque (enumerar salidas y sesiones de audio, leer archivos) deja basura que el GC, en reposo,
            // tardaría mucho en recoger (en equipos con muchos núcleos su umbral es alto): se recoge una vez
            var cleanup = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            cleanup.Tick += (_, _) =>
            {
                cleanup.Stop();
                ReleaseMemory();
            };
            cleanup.Start();
        }
        catch (Exception ex)
        {
            // Sin esto la app quedaría viva sin icono y bloqueando nuevas instancias
            Log.Error($"Fallo al iniciar: {ex}");
            MessageBox.Show($"EqDual no pudo iniciar:\n{ex.Message}\n\nDetalles en {Log.FilePath}",
                "EqDual", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private SetupWindow? _setup;
    private bool _exiting;

    /// <summary>
    /// Cierra la ventana principal antes de salir: puede preguntar por cambios sin guardar del Ecualizador.
    /// Devuelve <c>false</c> si el usuario canceló.
    /// </summary>
    internal bool CloseMainWindow()
    {
        _window?.Close();
        return _window is null;
    }

    /// <summary>Abre (o trae al frente) el asistente de primer arranque.</summary>
    private void ShowSetup(AppHost host, bool openWindowAfter = false)
    {
        if (_setup is not null)
        {
            _setup.Activate();
            return;
        }
        _setup = new SetupWindow(host, host.Appearance);
        _setup.Closed += (_, _) =>
        {
            _setup = null;
            // Después de que termine lo que lo cerró: al salir, WPF cierra las ventanas antes de OnExit, y entonces
            // esto ya no corre o ve _exiting
            if (openWindowAfter) Dispatcher.BeginInvoke(() =>
            {
                if (!_exiting) _openWindow?.Invoke();
            });
        };
        _setup.Show();
        _setup.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true; // cerrar el asistente al salir no debe abrir la ventana
        _setup?.Close();
        // La ventana se cierra antes de liberar el host: así termina la vista previa del Ecualizador
        if (_window is not null)
        {
            _window.CloseWithoutAsking = true;
            _window.Close();
        }
        _host?.Dispose();
        _osd?.Close();
        _toast?.Close();
        _headphoneToast?.Close();
        _tray?.Dispose();
        _messages?.Dispose();
        _exitWait?.Unregister(null);
        _openWait?.Unregister(null);
        _openSignal?.Dispose();
        _exitSignal?.Dispose();
        _singleInstance?.Dispose();
        if (_host is not null) Log.Info("EqDual cerrado"); // la segunda instancia (que solo avisa) no escribe nada
        base.OnExit(e);
    }

    /// <summary>Abre la ventana principal (o la trae al frente). Al cerrarla se descarta.</summary>
    private void OpenWindow(AppHost host, SettingsStore store)
    {
        if (_window is null)
        {
            _window = new MainWindow(host,
                openSettings: () => OpenInShell(store.FilePath),
                openLog: () => OpenInShell(Log.FilePath),
                openPresets: () => OpenInShell(host.UsePresetsDirectory));
            _window.Closed += (_, _) =>
            {
                _window = null;
                ReleaseMemory();
            };
            _window.Show();
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>
    /// Se recoge la memoria que ya no se usa y se devuelven a Windows sus páginas. Es puntual (tras arrancar y
    /// al cerrar la ventana), así que el coste no importa.
    /// </summary>
    private static void ReleaseMemory()
    {
        Current.Dispatcher.BeginInvoke(() =>
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
            EmptyWorkingSet(Process.GetCurrentProcess().Handle);
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    private void ShowOsd(AppHost host)
    {
        if (!host.Options.ShowChatMixOsd) return;
        _osd ??= new ChatMixOsd();
        _osd.ShowValue(host.State.ChatMix);
    }

    private static void RegisterHotkeys(MessageWindow messages, AppHost host, AppSettings settings, Action showOsd)
    {
        var actions = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase)
        {
            ["ChatMixGame"] = () => { host.NudgeChatMix(1); showOsd(); },
            ["ChatMixChat"] = () => { host.NudgeChatMix(-1); showOsd(); },
            ["ChatMixCenter"] = () => { host.SetChatMix(0); showOsd(); },
        };
        foreach (var (action, combos) in settings.Hotkeys)
        {
            if (!actions.TryGetValue(action, out var run))
            {
                Log.Error($"Acción de atajo desconocida en settings.json: '{action}'");
                continue;
            }
            foreach (var combo in combos) messages.RegisterHotkey(combo, run);
        }
    }

    private static void OpenInShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo abrir {path}: {ex.Message}");
        }
    }
}
