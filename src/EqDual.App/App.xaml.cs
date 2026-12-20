using System.Diagnostics;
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
    private EventWaitHandle? _exitSignal;
    private RegisteredWaitHandle? _exitWait;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Una sola instancia: si ya hay una corriendo, esta se cierra sin hacer nada
        _singleInstance = new Mutex(true, @"Local\EqDual", out var isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        // Señal de cierre ordenado (la usa scripts/publish.ps1 al actualizar): así se restauran los volúmenes
        _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\EqDual.Exit");
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitSignal,
            (_, _) => Dispatcher.BeginInvoke(() => Shutdown()), null, Timeout.Infinite, executeOnlyOnce: true);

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

            // Se crea en el hilo de la interfaz: el detector de primer plano necesita su bucle de mensajes
            var host = new AppHost(settings, store);
            _host = host;

            var messages = new MessageWindow();
            _messages = messages;
            var tray = new TrayIcon(host, messages,
                openSettings: () => OpenInShell(store.FilePath),
                openLog: () => OpenInShell(Log.FilePath),
                openPresets: () => OpenInShell(host.UsePresetsDirectory),
                exit: Shutdown);
            _tray = tray;

            host.StateChanged += state => Dispatcher.BeginInvoke(() => tray.Update(state));
            host.Start();
            tray.Update(host.State);
            RegisterHotkeys(messages, host, settings);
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

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        _tray?.Dispose();
        _messages?.Dispose();
        _exitWait?.Unregister(null);
        _exitSignal?.Dispose();
        _singleInstance?.Dispose();
        Log.Info("EqDual cerrado");
        base.OnExit(e);
    }

    private static void RegisterHotkeys(MessageWindow messages, AppHost host, AppSettings settings)
    {
        var actions = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase)
        {
            ["ChatMixGame"] = () => host.NudgeChatMix(1),
            ["ChatMixChat"] = () => host.NudgeChatMix(-1),
            ["ChatMixCenter"] = () => host.SetChatMix(0),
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
