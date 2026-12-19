using System.Windows.Controls;
using System.Windows.Media;
using EqDual.Core.Audio;
using H.NotifyIcon;

namespace EqDual.App;

/// <summary>Icono de la bandeja: muestra el audífono activo y el menú de la app.</summary>
internal sealed class TrayIcon : IDisposable
{
    private static readonly Brush Activo = Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B)));
    private static readonly Brush Inactivo = Freeze(new SolidColorBrush(Color.FromRgb(0x6B, 0x6B, 0x6B)));

    private readonly TaskbarIcon _icon;
    private readonly GeneratedIconSource _iconSource;
    private readonly MenuItem _estado;

    public TrayIcon(Action openSettings, Action openLog, Action exit)
    {
        _estado = new MenuItem { IsEnabled = false };
        var menu = new ContextMenu();
        menu.Items.Add(_estado);
        menu.Items.Add(new Separator());
        var autostart = new MenuItem { Header = "Iniciar con Windows", IsCheckable = true };
        menu.Opened += (_, _) => // se lee al abrir el menú para reflejar cambios externos
        {
            var state = Autostart.State;
            autostart.IsChecked = state == AutostartState.On;
            autostart.IsEnabled = state != AutostartState.OtherCopy;
            autostart.Header = state == AutostartState.OtherCopy
                ? "Iniciar con Windows (registrada otra copia)"
                : "Iniciar con Windows";
        };
        autostart.Click += (_, _) => Autostart.Set(autostart.IsChecked);
        menu.Items.Add(autostart);
        menu.Items.Add(Item("Abrir configuración (settings.json)", openSettings));
        menu.Items.Add(Item("Abrir registro", openLog));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Salir", exit));

        _iconSource = new GeneratedIconSource
        {
            Text = "EQ",
            Foreground = Brushes.White,
            Background = Inactivo,
            FontWeight = System.Windows.FontWeights.Bold,
            CornerRadius = new System.Windows.CornerRadius(4),
        };

        _icon = new TaskbarIcon
        {
            IconSource = _iconSource,
            ContextMenu = menu,
            ToolTipText = "EqDual",
        };
        _icon.ForceCreate(enablesEfficiencyMode: false);
    }

    public void Update(HeadphoneMatch? match)
    {
        var texto = match is null ? "Sin audífono conectado" : $"Audífono: {match.Profile.Name}";
        _estado.Header = texto;
        _icon.ToolTipText = $"EqDual — {texto}";
        _iconSource.Background = match is null ? Inactivo : Activo;
    }

    public void Dispose() => _icon.Dispose();

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
