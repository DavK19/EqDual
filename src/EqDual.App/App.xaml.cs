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

            var tray = new TrayIcon(
                openSettings: () => OpenInShell(store.FilePath),
                openLog: () => OpenInShell(Log.FilePath),
                exit: Shutdown);
            _tray = tray;

            _host = new AppHost(settings);
            _host.CurrentChanged += match => Dispatcher.BeginInvoke(() => tray.Update(match));
            _host.Start();
            tray.Update(_host.Current);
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
        _singleInstance?.Dispose();
        Log.Info("EqDual cerrado");
        base.OnExit(e);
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
