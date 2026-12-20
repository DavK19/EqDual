using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EqDual.Core;
using EqDual.Core.Apo;
using EqDual.Core.Audio;
using EqDual.Core.Settings;
using EqDual.Core.Util;

namespace EqDual.App;

/// <summary>
/// Asistente de primer arranque: dejar Equalizer APO listo para EqDual, marcar los audífonos conectados y elegir
/// si arranca con Windows. Se abre solo la primera vez (o si APO deja de estar listo) y desde la bandeja.
/// </summary>
internal sealed class SetupWindow : Window
{
    private const string ApoDownloadUrl = "https://sourceforge.net/projects/equalizerapo/";

    private readonly AppHost _host;
    private readonly TextBlock _apoStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel _apoButtons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel _devices = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _devicesHint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _selectorButton = new() { Content = "Abrir el selector de salidas de Equalizer APO", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _autostart = new() { Content = "Iniciar EqDual con Windows (en la bandeja, sin abrir la ventana)" };
    private ApoCheck _apo = ApoInstallation.Check();
    private bool _busy;

    public SetupWindow(AppHost host, Appearance look)
    {
        _host = host;
        Title = "Configurar EqDual";
        Width = 660;
        MinWidth = 520;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        UiTheme.Apply(this, look);
        SetResourceReference(BackgroundProperty, "EqBgBrush");
        SetResourceReference(ForegroundProperty, "EqTextBrush");
        Icon = AppIcon.ToImage(AppIcon.RenderIco(AppIcon.Parse(look.AccentColor), true, 16, 24, 32, 48, 64, 256));
        SourceInitialized += (_, _) => UiTheme.ApplyTitleBar(this, look);

        var title = new TextBlock { Text = "Bienvenido a EqDual", FontSize = 24, FontWeight = FontWeights.SemiBold };
        var subtitle = Dim(new TextBlock
        {
            Text = "Tres pasos para que la EQ de tus audífonos y los presets por app funcionen. Todo se puede cambiar después.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 18),
        });

        var installStatus = Dim(new TextBlock
        {
            Text = "EqDual se está ejecutando desde donde lo descargaste. Para que arranque con Windows aunque borres ese " +
                   $"archivo, cópialo a tu carpeta de programas ({SelfInstall.InstallDirectory}); se vuelve a abrir desde ahí.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        });
        var installButton = new Button { Content = "Instalar en mi usuario", Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        installButton.SetResourceReference(StyleProperty, "AccentButtonStyle");
        installButton.Click += (_, _) =>
        {
            // Primero la ventana principal: puede preguntar por cambios sin guardar (y cancelarse)
            var app = (App)Application.Current;
            if (!app.CloseMainWindow()) return;
            if (SelfInstall.CopyAndStart() is { } error) installStatus.Text = error;
            else app.Shutdown(); // la copia nueva espera a que esta suelte la instancia única
        };
        var installCard = Card("Antes de empezar", installStatus, installButton);
        installCard.Visibility = SelfInstall.ShouldOffer ? Visibility.Visible : Visibility.Collapsed;

        var apoCard = Card("1. Equalizer APO", _apoStatus, _apoButtons);
        _selectorButton.Click += (_, _) => OpenSelector();
        var devicesCard = Card("2. Tus audífonos", _devicesHint, _devices, _selectorButton);
        _autostart.IsChecked = Autostart.State != AutostartState.Off;
        var startCard = Card("3. Arranque", _autostart);

        var done = new Button { Content = "Listo", MinWidth = 120, IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        done.SetResourceReference(StyleProperty, "AccentButtonStyle");
        done.Click += (_, _) => Finish();

        var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        foreach (var child in new UIElement[] { title, subtitle, installCard, apoCard, devicesCard, startCard, done }) panel.Children.Add(child);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        host.StateChanged += OnStateChanged;
        Closed += (_, _) => host.StateChanged -= OnStateChanged;
        Activated += (_, _) => Refresh(recheck: true); // al volver de instalar APO o del selector
        Refresh(recheck: false);
    }

    private void OnStateChanged(AppState _) => Dispatcher.BeginInvoke(() => Refresh(recheck: false)); // audífonos conectados o agregados

    private Border Card(string header, params UIElement[] content)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = header, FontSize = 16, FontWeight = FontWeights.SemiBold });
        foreach (var c in content) stack.Children.Add(c);
        var card = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 12), BorderThickness = new Thickness(1), Child = stack };
        card.SetResourceReference(Border.BackgroundProperty, "EqCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "EqBorderBrush");
        return card;
    }

    private static T Dim<T>(T element) where T : FrameworkElement
    {
        element.SetResourceReference(TextBlock.ForegroundProperty, "EqTextDimBrush");
        return element;
    }

    private Button ApoButton(string text, Action action, bool accent = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), IsEnabled = !_busy };
        if (accent) b.SetResourceReference(StyleProperty, "AccentButtonStyle");
        b.Click += (_, _) => action();
        return b;
    }

    private void Refresh(bool recheck)
    {
        if (_busy) return;
        if (recheck) _apo = ApoInstallation.Check();

        // Paso 1
        _apoButtons.Children.Clear();
        switch (_apo.Status)
        {
            case ApoStatus.NotInstalled:
                _apoStatus.Text = "EqDual aplica la EQ a través de Equalizer APO (gratis), que todavía no está instalado. " +
                    "Al instalarlo te pide elegir las salidas: marca la de tus audífonos. Después hay que reiniciar Windows.";
                _apoButtons.Children.Add(ApoButton("Descargar Equalizer APO", () => OpenUrl(ApoDownloadUrl), accent: true));
                _apoButtons.Children.Add(ApoButton("Volver a comprobar", () => Refresh(recheck: true)));
                break;
            case ApoStatus.NotPrepared:
                _apoStatus.Text = $"{_apo.Problem} Hay que crear su carpeta y darle permiso de escritura: Windows pide " +
                    "permiso de administrador una sola vez. La configuración anterior de Equalizer APO se guarda como copia.";
                _apoButtons.Children.Add(ApoButton("Preparar", Prepare, accent: true));
                break;
            default:
                _apoStatus.Text = "✓ Listo: Equalizer APO está instalado y carga la configuración de EqDual.";
                break;
        }
        _apoButtons.Visibility = _apoButtons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Paso 2: salidas conectadas (sin las virtuales, que no son audífonos)
        _devices.Children.Clear();
        var outputs = _host.GetAudioDevices()
            .Where(d => d.Flow == DeviceFlow.Playback && !d.Enumerator.Equals("ROOT", StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.FormFactor is FormFactor.Headphones or FormFactor.Headset ? 0 : 1)
            .ThenBy(d => d.Name)
            .ToList();
        var connected = _host.ConnectedHeadphones;
        var missingApo = false;
        foreach (var output in outputs)
        {
            var profile = connected.FirstOrDefault(m => m.Output.Id == output.Id)?.Profile;
            var hasApo = _apo.Status == ApoStatus.NotInstalled || ApoInstallation.IsInstalledOnDevice(output.Id);
            missingApo |= profile is not null && !hasApo && _apo.Status != ApoStatus.NotInstalled;
            _devices.Children.Add(DeviceRow(output, profile, hasApo));
        }
        if (outputs.Count == 0) _devices.Children.Add(Dim(new TextBlock { Text = "No hay salidas de audio conectadas." }));
        _devicesHint.Text = "Marca las salidas que son audífonos. Cada uno tiene su propia corrección, que después puedes buscar " +
            "en AutoEq o editar en la página Audífonos. Si tienes otros que no están conectados ahora, EqDual te avisa al conectarlos.";
        Dim(_devicesHint);
        _selectorButton.Visibility = missingApo && _apo.DeviceSelectorPath is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private Grid DeviceRow(AudioDevice output, HeadphoneProfile? profile, bool hasApo)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = output.Name, TextWrapping = TextWrapping.Wrap });
        var detail = profile is null ? "" : $"Configurado como «{profile.Name}»";
        if (profile is not null && !hasApo)
            detail += " · falta instalar Equalizer APO en esta salida (selector de abajo y reiniciar)";
        if (detail.Length > 0)
        {
            var d = new TextBlock { Text = detail, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            if (profile is not null && !hasApo) d.Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0x99, 0x4A));
            else Dim(d);
            text.Children.Add(d);
        }
        grid.Children.Add(text);
        if (profile is null)
        {
            var add = new Button { Content = "Es mi audífono", Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            add.Click += (_, _) =>
            {
                _host.AddHeadphone(output);
                Refresh(recheck: false);
            };
            Grid.SetColumn(add, 1);
            grid.Children.Add(add);
        }
        return grid;
    }

    private async void Prepare()
    {
        _busy = true;
        _apoButtons.Children.Clear();
        _apoStatus.Text = "Esperando el permiso de Windows…";
        var error = await ApoSetup.PrepareAsync(_apo);
        _busy = false;
        _apo = ApoInstallation.Check();
        if (error is null && _apo is { Status: ApoStatus.Ready, EqDualDirectory: { } dir }) _host.ApoPrepared(dir);
        Refresh(recheck: false);
        if (error is not null) _apoStatus.Text = $"{error} {_apoStatus.Text}";
    }

    private void OpenSelector()
    {
        if (_apo.DeviceSelectorPath is not { } path) return;
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error($"No se pudo abrir el selector de Equalizer APO: {ex.Message}");
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error($"No se pudo abrir {url}: {ex.Message}");
        }
    }

    private void Finish()
    {
        Autostart.Set(_autostart.IsChecked == true);
        _host.CompleteSetup();
        Close();
    }
}
