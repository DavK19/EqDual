using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using EqDual.Core;
using EqDual.Core.Foreground;
using Microsoft.Win32;

namespace EqDual.App;

/// <summary>
/// Ventana principal. Se crea al abrirla y se descarta al cerrarla (la app sigue en la bandeja):
/// mientras está cerrada no ocupa memoria de interfaz.
/// </summary>
public partial class MainWindow : Window
{
    private const string Automatic = "Automático (según la app)";

    private readonly AppHost _host;
    private readonly Action _openSettings, _openLog, _openPresets;
    private bool _updating;

    /// <summary>Fila de la lista de reglas: cambiar el preset en la lista lo guarda al momento.</summary>
    public sealed class RuleRow(AppHost host, AppRule rule, IReadOnlyList<string> presets) : INotifyPropertyChanged
    {
        private string _preset = rule.Preset;
        public string Exe => rule.Exe;
        public string DisplayName => rule.DisplayName;
        public IReadOnlyList<string> Presets { get; } = presets.Contains(rule.Preset) ? presets : [.. presets, rule.Preset];

        public string Preset
        {
            get => _preset;
            set
            {
                if (value is null || value == _preset) return;
                _preset = value;
                host.AssignRule(new ForegroundApp(Exe, DisplayName), value);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Preset)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private sealed record RecentItem(ForegroundApp App)
    {
        public string Label => $"{App.DisplayName} ({App.Exe})";
    }

    public MainWindow(AppHost host, Action openSettings, Action openLog, Action openPresets)
    {
        _host = host;
        _openSettings = openSettings;
        _openLog = openLog;
        _openPresets = openPresets;
        InitializeComponent();
        LoadOptions();
        RefreshLists();
        UpdateState(host.State);
        // Al volver a la ventana se refrescan las listas (pudo cambiar algo desde la bandeja o en los archivos)
        Activated += (_, _) => RefreshLists();
    }

    /// <summary>Refleja el estado actual (audífono, preset, ChatMix).</summary>
    public void UpdateState(AppState s)
    {
        _updating = true;
        try
        {
            HeadphoneText.Text = s.Headphone is null ? "Sin audífono conectado" : s.Headphone.Profile.Name;
            var origen = s.IsManual ? "fijado a mano" : s.App is null ? "por defecto" : $"por {s.App.DisplayName}";
            PresetText.Text = $"Preset activo: {s.UsePreset} ({origen})";
            PresetCombo.SelectedItem = s.IsManual ? s.UsePreset : Automatic;
            // Mientras se arrastra, los estados que llegan con retraso harían saltar el control hacia atrás
            if (!ChatMixSlider.IsMouseCaptureWithin) ChatMixSlider.Value = s.ChatMix;
            ChatMixText.Text = TrayIcon.ChatMixText(s.ChatMix);
        }
        finally
        {
            _updating = false;
        }
    }

    private void RefreshLists()
    {
        _updating = true;
        try
        {
            var presets = _host.UsePresets;
            var state = _host.State;

            PresetCombo.ItemsSource = new[] { Automatic }.Concat(presets).ToList();
            PresetCombo.SelectedItem = state.IsManual ? state.UsePreset : Automatic;

            var keepAdd = AddPresetCombo.SelectedItem as string;
            AddPresetCombo.ItemsSource = presets;
            AddPresetCombo.SelectedItem = keepAdd is not null && presets.Contains(keepAdd) ? keepAdd : presets.FirstOrDefault();

            var rules = _host.Rules;
            RulesList.ItemsSource = rules.Select(r => new RuleRow(_host, r, presets)).ToList();
            NoRulesText.Visibility = rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // Apps recientes que aún no tienen regla
            var withRule = rules.Select(r => r.Exe).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var keepRecent = (RecentCombo.SelectedItem as RecentItem)?.App.Exe;
            var recent = _host.RecentApps.Where(a => !withRule.Contains(a.Exe)).Select(a => new RecentItem(a)).ToList();
            RecentCombo.ItemsSource = recent;
            RecentCombo.SelectedItem = recent.FirstOrDefault(r => r.App.Exe == keepRecent) ?? recent.FirstOrDefault();

            var keepDefault = DefaultPresetCombo.SelectedItem as string ?? _host.Options.DefaultUsePreset;
            DefaultPresetCombo.ItemsSource = presets;
            DefaultPresetCombo.SelectedItem = presets.Contains(keepDefault) ? keepDefault : presets.FirstOrDefault();
        }
        finally
        {
            _updating = false;
        }
    }

    private void LoadOptions()
    {
        var o = _host.Options;
        KeepLastCheck.IsChecked = o.KeepLastWhenNoRule;
        SwitchDevicesCheck.IsChecked = o.SwitchDefaultDevices;
        ChatProcessesBox.Text = string.Join(", ", o.ChatProcesses);
        StepSlider.Value = Math.Clamp(o.ChatMixStep, 1, 50); // mismo rango que settings.json
        StepText.Text = $"{(int)StepSlider.Value}";
        OsdCheck.IsChecked = o.ShowChatMixOsd;
        HotkeysText.Text = string.Join("\n", _host.Hotkeys.Select(h => $"{HotkeyLabel(h.Key),-14} {string.Join(", ", h.Value)}"));

        var state = Autostart.State;
        AutostartCheck.IsChecked = state == AutostartState.On;
        AutostartCheck.IsEnabled = state != AutostartState.OtherCopy;
        AutostartCheck.Content = state == AutostartState.OtherCopy ? "Iniciar con Windows (registrada otra copia)" : "Iniciar con Windows";
    }

    private static string HotkeyLabel(string action) => action switch
    {
        "ChatMixGame" => "Más juego",
        "ChatMixChat" => "Más chat",
        "ChatMixCenter" => "Centrar",
        _ => action,
    };

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || PresetCombo.SelectedItem is not string p) return;
        _host.SetManualPreset(p == Automatic ? null : p);
    }

    private void ChatMixSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating) _host.SetChatMix((int)e.NewValue);
    }

    private void Center_Click(object sender, RoutedEventArgs e) => _host.SetChatMix(0);
    private void OpenPresets_Click(object sender, RoutedEventArgs e) => _openPresets();
    private void OpenSettings_Click(object sender, RoutedEventArgs e) => _openSettings();
    private void OpenLog_Click(object sender, RoutedEventArgs e) => _openLog();

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        if (RecentCombo.SelectedItem is not RecentItem item || AddPresetCombo.SelectedItem is not string preset) return;
        _host.AssignRule(item.App, preset);
        RefreshLists();
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        if (AddPresetCombo.SelectedItem is not string preset) return;
        var dialog = new OpenFileDialog { Filter = "Programas (*.exe)|*.exe", Title = "Elegir el programa de la regla" };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        _host.AssignRule(new ForegroundApp(Path.GetFileName(path), ForegroundWatcher.DisplayNameFor(path)), preset);
        RefreshLists();
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not RuleRow row) return;
        _host.AssignRule(new ForegroundApp(row.Exe, row.DisplayName), null);
        RefreshLists();
    }

    private void StepSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (StepText is not null) StepText.Text = $"{(int)e.NewValue}";
    }

    private void AutostartCheck_Click(object sender, RoutedEventArgs e) => Autostart.Set(AutostartCheck.IsChecked == true);

    private void SaveOptions_Click(object sender, RoutedEventArgs e)
    {
        var chat = ChatProcessesBox.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p : p + ".exe")
            .ToList();
        var saved = _host.SaveOptions(new AppOptions(
            DefaultPresetCombo.SelectedItem as string ?? _host.Options.DefaultUsePreset,
            KeepLastCheck.IsChecked == true,
            SwitchDevicesCheck.IsChecked == true,
            chat,
            (int)StepSlider.Value,
            OsdCheck.IsChecked == true));
        LoadOptions();
        SavedText.Text = saved
            ? $"Guardado a las {DateTime.Now:HH:mm:ss}"
            : "No se pudo guardar settings.json: los cambios valen hasta cerrar EqDual (detalles en el registro)";
    }
}
