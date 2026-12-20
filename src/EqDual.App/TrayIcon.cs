using System.Windows.Controls;
using System.Windows.Media;
using EqDual.Core;
using H.NotifyIcon;

namespace EqDual.App;

/// <summary>Icono de la bandeja: muestra el audífono y el preset activos, y el menú de la app.</summary>
internal sealed class TrayIcon : IDisposable
{
    private static readonly Brush Activo = Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B)));
    private static readonly Brush Inactivo = Freeze(new SolidColorBrush(Color.FromRgb(0x6B, 0x6B, 0x6B)));

    private readonly AppHost _host;
    private readonly TaskbarIcon _icon;
    private readonly GeneratedIconSource _iconSource;
    private readonly MenuItem _estadoAudifono;
    private readonly MenuItem _estadoPreset;
    private readonly MenuItem _presetMenu;
    private readonly MenuItem _asignarMenu;

    public TrayIcon(AppHost host, Action openSettings, Action openLog, Action openPresets, Action exit)
    {
        _host = host;
        _estadoAudifono = new MenuItem { IsEnabled = false };
        _estadoPreset = new MenuItem { IsEnabled = false };
        _presetMenu = new MenuItem { Header = "Preset" };
        _asignarMenu = new MenuItem();

        var autostart = new MenuItem { Header = "Iniciar con Windows", IsCheckable = true };
        autostart.Click += (_, _) => Autostart.Set(autostart.IsChecked);

        var menu = new ContextMenu();
        menu.Items.Add(_estadoAudifono);
        menu.Items.Add(_estadoPreset);
        menu.Items.Add(new Separator());
        menu.Items.Add(_presetMenu);
        menu.Items.Add(_asignarMenu);
        menu.Items.Add(new Separator());
        menu.Items.Add(autostart);
        menu.Items.Add(Item("Abrir carpeta de presets", openPresets));
        menu.Items.Add(Item("Abrir configuración (settings.json)", openSettings));
        menu.Items.Add(Item("Abrir registro", openLog));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Salir", exit));

        // Los submenús se reconstruyen al abrir: así reflejan presets nuevos y cambios externos
        menu.Opened += (_, _) =>
        {
            var state = Autostart.State;
            autostart.IsChecked = state == AutostartState.On;
            autostart.IsEnabled = state != AutostartState.OtherCopy;
            autostart.Header = state == AutostartState.OtherCopy
                ? "Iniciar con Windows (registrada otra copia)"
                : "Iniciar con Windows";
            BuildPresetMenus(_host.State);
        };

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

    public void Update(AppState s)
    {
        var audifono = s.Headphone is null ? "Sin audífono conectado" : $"Audífono: {s.Headphone.Profile.Name}";
        var origen = s.IsManual ? "fijado a mano" : s.App?.DisplayName;
        var preset = $"Preset: {s.UsePreset}{(origen is null ? "" : $" ({origen})")}";
        _estadoAudifono.Header = audifono;
        _estadoPreset.Header = preset;
        _icon.ToolTipText = $"EqDual\n{audifono}\n{preset}";
        _iconSource.Background = s.Headphone is null ? Inactivo : Activo;
    }

    private void BuildPresetMenus(AppState s)
    {
        var presets = _host.UsePresets;

        // Preset: automático o fijado a mano
        _presetMenu.Items.Clear();
        _presetMenu.Items.Add(Check("Automático (según la app)", !s.IsManual, () => _host.SetManualPreset(null)));
        _presetMenu.Items.Add(new Separator());
        foreach (var p in presets)
            _presetMenu.Items.Add(Check(p, s.IsManual && s.UsePreset == p, () => _host.SetManualPreset(p)));

        // Asignar una regla a la última app usada (al abrir la bandeja, la app activa es el escritorio)
        _asignarMenu.Items.Clear();
        if (s.LastApp is not { } app)
        {
            _asignarMenu.Header = "Asignar preset a la app actual";
            _asignarMenu.IsEnabled = false;
            return;
        }
        _asignarMenu.Header = $"Asignar preset a {app.DisplayName}";
        _asignarMenu.ToolTip = app.Exe; // el ejecutable exacto, por si dos apps se llaman parecido
        _asignarMenu.IsEnabled = true;
        var regla = _host.RuleFor(app.Exe);
        foreach (var p in presets)
            _asignarMenu.Items.Add(Check(p, regla == p, () => _host.AssignRule(app, p)));
        _asignarMenu.Items.Add(new Separator());
        var quitar = Item("Quitar regla (usar el preset por defecto)", () => _host.AssignRule(app, null));
        quitar.IsEnabled = regla is not null;
        _asignarMenu.Items.Add(quitar);
    }

    public void Dispose() => _icon.Dispose();

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static MenuItem Check(string header, bool isChecked, Action action)
    {
        var item = Item(header, action);
        item.IsChecked = isChecked;
        return item;
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }
}
