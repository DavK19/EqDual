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
    private int _mixerGeneration;
    private bool _dragging;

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
        ApplySidebar(host.SidebarCollapsed);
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
            var statusBrush = s.Headphone is null ? "EqTextDimBrush" : "EqAccentBrush";
            SideStatus.SetResourceReference(ForegroundProperty, statusBrush);
            HeadphoneDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, statusBrush);
            HeadphoneCard.ToolTip = s.Headphone is null ? "Sin audífono conectado" : $"{s.Headphone.Profile.Name}\n{s.Headphone.Output.Name}";

            // Con más de un audífono conectado se elige el activo en la tarjeta
            var several = s.Connected.Count > 1;
            HeadphoneCombo.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
            SideHeadphone.Visibility = several ? Visibility.Collapsed : Visibility.Visible;
            if (several)
            {
                var names = s.Connected.Select(m => m.Profile.Name).ToList();
                if (HeadphoneCombo.ItemsSource is not List<string> current || !current.SequenceEqual(names))
                    HeadphoneCombo.ItemsSource = names;
                HeadphoneCombo.SelectedItem = s.Headphone?.Profile.Name;
            }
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
        PresetNoticesCheck.IsChecked = o.PresetNotices;
        HeadphoneNoticesCheck.IsChecked = o.HeadphoneNotices;
        HeadphonesList.ItemsSource = _host.Headphones;
        NoticeCornerCombo.ItemsSource ??= CornerOptions.Select(c => c.Label).ToList();
        NoticeCornerCombo.SelectedIndex = Math.Max(0, Array.FindIndex(CornerOptions, c => c.Value == o.NoticeCorner));
        UpdateUnmuteButton();
        HotkeysText.Text = string.Join("\n", _host.Hotkeys.Select(h => $"{HotkeyLabel(h.Key),-14} {string.Join(", ", h.Value)}"));

        var state = Autostart.State;
        AutostartCheck.IsChecked = state == AutostartState.On;
        AutostartCheck.IsEnabled = state != AutostartState.OtherCopy;
        AutostartCheck.Content = state == AutostartState.OtherCopy ? "Iniciar con Windows (registrada otra copia)" : "Iniciar con Windows";
    }

    private void HeadphoneCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && HeadphoneCombo.SelectedItem is string name) _host.SetActiveHeadphone(name);
    }

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        var collapsed = !_host.SidebarCollapsed;
        _host.SidebarCollapsed = collapsed;
        ApplySidebar(collapsed);
    }

    /// <summary>Barra lateral completa (220 px) o minimizada a solo iconos.</summary>
    private void ApplySidebar(bool collapsed)
    {
        SidebarColumn.Width = new GridLength(collapsed ? 68 : 220);
        Resources["EqNavLabels"] = collapsed ? Visibility.Collapsed : Visibility.Visible;
        LogoImage.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        HeadphoneFull.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        HeadphoneDot.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        HeadphoneCard.Padding = new Thickness(collapsed ? 6 : 12, 12, collapsed ? 6 : 12, 12);
        CollapseIcon.Data = Geometry.Parse(collapsed ? "M9 6l6 6-6 6" : "M15 6l-6 6 6 6");
        CollapseButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        System.Windows.Automation.AutomationProperties.SetName(CollapseButton, collapsed ? "Expandir barra lateral" : "Minimizar barra lateral");
        foreach (ListBoxItem item in NavList.Items) item.ToolTip = collapsed ? item.Content : null;
    }

    private void OnMixerChanged() => Dispatcher.BeginInvoke(RefreshMixer);

    /// <summary>Lee las apps que suenan y las reparte en los canales.</summary>
    private async void RefreshMixer()
    {
        if (_mixerLoading || _dragging || MixerPage.Visibility != Visibility.Visible || !IsVisible) return;
        _mixerLoading = true;
        try
        {
            var generation = _mixerGeneration;
            var apps = await _host.GetMixerAppsAsync();
            // La vista cambió mientras tanto (se movió una app) o hay un arrastre en curso: se descarta
            if (generation != _mixerGeneration || _dragging) return;
            foreach (var channel in _channels)
            {
                channel.UpdateFromService(_host.ChannelVolumes[channel.Channel]);
                channel.Sync(apps.Where(a => a.Channel == channel.Channel), a => new AppRowModel(_host, a, MoveRow));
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

    // --- Arrastrar bloques de app entre canales ---

    private const string DragFormat = "EqDual.AppRow";
    private Point _dragStart;
    private AppRowModel? _dragRow;
    private System.Windows.Controls.Primitives.Popup? _dragGhost;

    private void AppBlock_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragRow = (sender as FrameworkElement)?.DataContext as AppRowModel;
    }

    private void AppBlock_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) => _dragRow = null;

    private void AppBlock_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // Solo arrastra el bloque que se presionó, y mientras el botón siga abajo desde entonces
        if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) _dragRow = null;
        if (_dragRow is null || (sender as FrameworkElement)?.DataContext != _dragRow) return;
        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var row = _dragRow;
        _dragRow = null;
        var block = (sender as FrameworkElement)?.Parent is FrameworkElement panel ? panel.Parent as FrameworkElement : null;
        if (block is not null) block.Opacity = 0.4;
        ShowGhost(row);
        // DoDragDrop sigue procesando mensajes: ningún refresco (temporizador o sesión nueva) a mitad del arrastre
        _dragging = true;
        _mixerTimer.Stop();
        var source = (UIElement)sender;
        GiveFeedbackEventHandler follow = (_, _) => MoveGhost(); // también fuera de las tarjetas
        source.GiveFeedback += follow;
        try
        {
            DragDrop.DoDragDrop(source, new DataObject(DragFormat, row), DragDropEffects.Move);
        }
        finally
        {
            source.GiveFeedback -= follow;
            _dragging = false;
            if (MixerPage.Visibility == Visibility.Visible)
            {
                _mixerTimer.Start();
                RefreshMixer();
            }
            if (block is not null) block.Opacity = 1;
            HideGhost();
            foreach (var channel in _channels) channel.IsDropTarget = false;
        }
    }

    private void Channel_DragOver(object sender, DragEventArgs e)
    {
        var target = (sender as FrameworkElement)?.DataContext as ChannelModel;
        var row = e.Data.GetData(DragFormat) as AppRowModel;
        var valid = target is not null && row is not null && !target.Apps.Any(a => a.Exe == row.Exe);
        e.Effects = valid ? DragDropEffects.Move : DragDropEffects.None;
        foreach (var channel in _channels) channel.IsDropTarget = valid && channel == target;
        MoveGhost();
        e.Handled = true;
    }

    private void Channel_DragLeave(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ChannelModel channel) channel.IsDropTarget = false;
    }

    private void Channel_Drop(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ChannelModel target
            || e.Data.GetData(DragFormat) is not AppRowModel row || target.Apps.Any(a => a.Exe == row.Exe)) return;
        MoveRow(row, target.Channel);
        e.Handled = true;
    }

    /// <summary>
    /// Mueve una app de canal (al soltarla o desde el menú): al momento en la vista, sin esperar a releer las
    /// sesiones, y se guarda. Una lectura del mezclador empezada antes traería el canal viejo: se descarta.
    /// </summary>
    private void MoveRow(AppRowModel row, MixerChannel channel)
    {
        _mixerGeneration++;
        foreach (var c in _channels) c.RemoveExe(row.Exe);
        _channels.First(c => c.Channel == channel).Add(row);
        _host.MoveAppToChannel(row.Exe, channel);
        row.SetChannel(channel);
    }

    /// <summary>Bloque fantasma que sigue al puntero mientras se arrastra.</summary>
    private void ShowGhost(AppRowModel row)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (row.Icon is not null) content.Children.Add(new Image { Source = row.Icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) });
        content.Children.Add(new TextBlock { Text = row.Name, FontSize = 13, Foreground = (Brush)FindResource("EqTextBrush") });
        var chip = new Border
        {
            Child = content,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("EqSelectedBrush"),
            BorderBrush = (Brush)FindResource("EqAccentBrush"),
            BorderThickness = new Thickness(1),
            Opacity = 0.95,
            IsHitTestVisible = false,
        };
        _dragGhost = new System.Windows.Controls.Primitives.Popup
        {
            Child = chip,
            AllowsTransparency = true,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Absolute,
            IsHitTestVisible = false,
        };
        MoveGhost();
        _dragGhost.IsOpen = true;
    }

    private void MoveGhost()
    {
        if (_dragGhost is null || !GetCursorPos(out var p)) return;
        // El popup se ubica en píxeles de pantalla convertidos a unidades WPF
        var source = PresentationSource.FromVisual(this);
        var m = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var pt = m.Transform(new Point(p.X, p.Y));
        _dragGhost.HorizontalOffset = pt.X + 12;
        _dragGhost.VerticalOffset = pt.Y + 8;
    }

    private void HideGhost()
    {
        if (_dragGhost is not null) _dragGhost.IsOpen = false;
        _dragGhost = null;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct CursorPoint { public int X, Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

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
        // Mover apps de canal en el Mezclador cambia la lista de chat: se relee para que Guardar no la revierta
        if (name == nameof(OptionsPage)) ChatProcessesBox.Text = string.Join(", ", _host.Options.ChatProcesses);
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
        UpdateChatMixFill();
        if (!_updating) _host.SetChatMix((int)e.NewValue);
    }

    private void ChatMixTrack_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateChatMixFill();

    private static readonly Brush ChatColor = new SolidColorBrush(Color.FromRgb(0x5B, 0x9B, 0xFF));
    private static readonly Brush GameColor = new SolidColorBrush(Color.FromRgb(0xF2, 0x99, 0x4A));

    /// <summary>Relleno desde el centro hasta el botón: azul hacia el chat, naranja hacia el juego.</summary>
    private void UpdateChatMixFill()
    {
        if (ChatMixTrack is null || ChatMixFill is null) return;
        const double thumb = 8; // medio botón: el recorrido del slider deja ese margen en cada extremo
        var width = ChatMixTrack.ActualWidth;
        if (width <= thumb * 2) return;
        var value = ChatMixSlider.Value;
        var center = width / 2;
        var x = thumb + (width - thumb * 2) * (value + 100) / 200;
        ChatMixFill.Margin = new Thickness(Math.Min(center, x), 0, 0, 0);
        ChatMixFill.Width = Math.Abs(x - center);
        ChatMixFill.Background = value < 0 ? ChatColor : GameColor;
        if (value == 0) ChatMixSlider.SetResourceReference(ForegroundProperty, "EqTextBrush");
        else ChatMixSlider.Foreground = value < 0 ? ChatColor : GameColor;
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

    /// <summary>Abre Opciones en la tarjeta de Audífonos (desde «Configurar» del aviso de audífono nuevo).</summary>
    /// <param name="name">Audífono configurado desde el aviso.</param>
    /// <param name="added">Si se acaba de agregar (falso si ya estaba: no se muestra la nota).</param>
    public void ShowHeadphones(string name, bool added)
    {
        NavList.SelectedItem = NavOptions;
        HeadphonesList.ItemsSource = _host.Headphones;
        NewHeadphoneHint.Visibility = added ? Visibility.Visible : Visibility.Collapsed;
        NewHeadphoneHint.Text = $"«{name}» se agregó con una corrección vacía: suena igual que antes. Para que reciba la EQ, " +
            "Equalizer APO debe estar instalado en esa salida (Configurator de Equalizer APO). Su corrección se podrá editar aquí en la próxima versión.";
        // Tras mostrarse la página: desplazarse hasta la tarjeta
        Dispatcher.BeginInvoke(() => HeadphonesCard.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static readonly (string Value, string Label)[] CornerOptions =
        [("BottomRight", "Abajo a la derecha"), ("BottomLeft", "Abajo a la izquierda")];

    private void UpdateUnmuteButton()
    {
        var muted = _host.MutedNoticeCount;
        UnmuteButton.Content = muted == 0 ? "Ninguna app silenciada" : $"Volver a avisar en {muted} app{(muted == 1 ? "" : "s")} silenciada{(muted == 1 ? "" : "s")}";
        UnmuteButton.IsEnabled = muted > 0;
    }

    private void Unmute_Click(object sender, RoutedEventArgs e)
    {
        _host.MuteNotices(null);
        UpdateUnmuteButton();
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
            OsdCheck.IsChecked == true,
            PresetNoticesCheck.IsChecked == true,
            CornerOptions[Math.Max(0, NoticeCornerCombo.SelectedIndex)].Value,
            HeadphoneNoticesCheck.IsChecked == true));
        LoadOptions();
        SavedText.Text = saved
            ? $"Guardado a las {DateTime.Now:HH:mm:ss}"
            : "No se pudo guardar settings.json: los cambios valen hasta cerrar EqDual (detalles en el registro)";
    }
}
