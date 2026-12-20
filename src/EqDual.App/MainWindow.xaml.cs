using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using EqDual.Core;
using EqDual.Core.ChatMix;
using EqDual.Core.Settings;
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

    /// <summary>Muestra de color en Apariencia.</summary>
    public sealed record Swatch(string Name, string Hex, Brush Brush, Visibility RingVisibility);

    private static readonly (string Value, string Label)[] ThemeOptions =
        [("Dark", "Oscuro"), ("Light", "Claro"), ("System", "Según Windows")];

    private static readonly (string Value, string Label)[] AnimationOptions =
        [("System", "Según Windows"), ("Always", "Siempre"), ("Never", "Nunca")];

    private bool _animate;
    private readonly List<ChannelModel> _channels;
    private readonly System.Windows.Threading.DispatcherTimer _mixerTimer;
    private bool _mixerLoading;

    public MainWindow(AppHost host, Action openSettings, Action openLog, Action openPresets)
    {
        _host = host;
        _openSettings = openSettings;
        _openLog = openLog;
        _openPresets = openPresets;
        InitializeComponent();
        _channels =
        [
            new(host, MixerChannel.Game, "Juego", Color.FromRgb(0xF2, 0x99, 0x4A)),
            new(host, MixerChannel.Chat, "Chat", Color.FromRgb(0x5B, 0x9B, 0xFF)),
            new(host, MixerChannel.Media, "Media", Color.FromRgb(0x4F, 0xD1, 0xC5)),
        ];
        ChannelList.ItemsSource = _channels;
        // Mientras el mezclador está a la vista se refresca cada pocos segundos (apps que se cierran, cambios
        // hechos en el mezclador de Windows); con la ventana cerrada no hay ningún temporizador
        _mixerTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _mixerTimer.Tick += (_, _) => RefreshMixer();
        host.MixerChanged += OnMixerChanged;
        Closed += (_, _) =>
        {
            _mixerTimer.Stop();
            host.MixerChanged -= OnMixerChanged;
        };
        SourceInitialized += (_, _) => UiTheme.ApplyTitleBar(this, _host.Appearance);
        ThemeCombo.ItemsSource = ThemeOptions.Select(o => o.Label).ToList();
        AnimationsCombo.ItemsSource = AnimationOptions.Select(o => o.Label).ToList();
        ApplyAppearance(host.Appearance);
        NavList.SelectedIndex = 0;
        LoadOptions();
        RefreshLists();
        UpdateState(host.State);
        // Al volver a la ventana se refrescan las listas (pudo cambiar algo desde la bandeja o en los archivos)
        Activated += (_, _) =>
        {
            RefreshLists();
            RefreshMixer();
        };
    }

    /// <summary>Refleja el estado actual (audífono, preset, ChatMix).</summary>
    public void UpdateState(AppState s)
    {
        _updating = true;
        try
        {
            SideHeadphone.Text = s.Headphone?.Profile.Name ?? "Sin audífono";
            SideStatus.Text = s.Headphone is null ? "○ Desconectado" : $"● Conectado · {s.Headphone.Output.Name}";
            SideStatus.SetResourceReference(ForegroundProperty,
                s.Headphone is null ? "TextFillColorSecondaryBrush" : "EqAccentBrush");
            var origen = s.IsManual ? "fijado a mano" : s.App is null ? "por defecto" : $"por {s.App.DisplayName}";
            PresetText.Text = $"Volumen de cada canal y de cada app. Preset activo: {s.UsePreset} ({origen}).";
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

    private void OnMixerChanged() => Dispatcher.BeginInvoke(RefreshMixer);

    /// <summary>Lee las apps que suenan y las reparte en los canales.</summary>
    private async void RefreshMixer()
    {
        if (_mixerLoading || MixerPage.Visibility != Visibility.Visible || !IsVisible) return;
        _mixerLoading = true;
        try
        {
            var apps = await _host.GetMixerAppsAsync();
            foreach (var channel in _channels)
            {
                channel.UpdateFromService(_host.ChannelVolumes[channel.Channel]);
                channel.Sync(apps.Where(a => a.Channel == channel.Channel), a => new AppRowModel(_host, a, RefreshMixer));
            }
        }
        catch (Exception ex)
        {
            EqDual.Core.Util.Log.Error($"No se pudo leer el mezclador: {ex.Message}");
        }
        finally
        {
            _mixerLoading = false;
        }
    }

    /// <summary>Aplica tema, color de resalte y animaciones, y refleja la selección en Apariencia.</summary>
    public void ApplyAppearance(Appearance look)
    {
        UiTheme.Apply(this, look);
        UiTheme.ApplyTitleBar(this, look);
        _animate = UiTheme.AnimationsOn(look);
        var accent = AppIcon.Parse(look.AccentColor);
        LogoImage.Source = new DrawingImage(AppIcon.Create(accent, connected: true, small: false));
        // Icono de la barra de título y del botón en la barra de tareas, en el color de resalte
        Icon = AppIcon.ToImage(AppIcon.RenderIco(accent, true, 16, 24, 32, 48, 64, 256));

        _updating = true;
        try
        {
            var swatches = UiTheme.Palette.Select(p => new Swatch(p.Name, p.Hex, new SolidColorBrush(AppIcon.Parse(p.Hex)),
                string.Equals(p.Hex, look.AccentColor, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Hidden)).ToList();
            SwatchList.ItemsSource = swatches;
            AccentNameText.Text = swatches.FirstOrDefault(w => w.RingVisibility == Visibility.Visible)?.Name ?? look.AccentColor;
            ThemeCombo.SelectedIndex = Array.FindIndex(ThemeOptions, o => o.Value == look.Theme);
            AnimationsCombo.SelectedIndex = Array.FindIndex(AnimationOptions, o => o.Value == look.Animations);
        }
        finally
        {
            _updating = false;
        }
    }

    private void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string hex) _host.SaveAppearance(_host.Appearance with { AccentColor = hex });
    }

    private void Appearance_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ThemeCombo.SelectedIndex < 0 || AnimationsCombo.SelectedIndex < 0) return;
        _host.SaveAppearance(_host.Appearance with
        {
            Theme = ThemeOptions[ThemeCombo.SelectedIndex].Value,
            Animations = AnimationOptions[AnimationsCombo.SelectedIndex].Value,
        });
    }

    private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Tag guarda el icono: la página se elige por la posición en la barra lateral
        string[] pages = [nameof(MixerPage), nameof(RulesPage), nameof(OptionsPage)];
        if (NavList.SelectedIndex is var i && (i < 0 || i >= pages.Length)) return;
        var name = pages[NavList.SelectedIndex];
        foreach (FrameworkElement page in Pages.Children)
        {
            var show = page.Name == name;
            page.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && _animate) AnimateIn(page);
        }
        if (name == nameof(MixerPage))
        {
            _mixerTimer.Start();
            RefreshMixer();
        }
        else _mixerTimer.Stop();
    }

    /// <summary>Entrada breve de la página: fundido y un pequeño desplazamiento hacia arriba.</summary>
    private static void AnimateIn(FrameworkElement page)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var move = new TranslateTransform(0, 10);
        page.RenderTransform = move;
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(250)) { EasingFunction = ease });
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
