using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using EqDual.Core;
using H.NotifyIcon;

namespace EqDual.App;

/// <summary>Icono de la bandeja: muestra el audífono y el preset activos, y el menú de la app.</summary>
internal sealed class TrayIcon : IDisposable
{

    private readonly AppHost _host;
    private readonly TaskbarIcon _icon;
    private Color _accent;
    private bool? _iconConnected;
    private readonly MenuItem _estadoAudifono;
    private readonly MenuItem _estadoPreset;
    private readonly MenuItem _presetMenu;
    private readonly MenuItem _asignarMenu;
    private readonly MenuItem _chatMixLabel;
    private readonly Slider _chatMixSlider;
    private readonly MessageWindow _messages;
    private readonly DispatcherTimer _hoverTimer;
    private bool _updatingSlider;
    private int _wheelRemainder;

    private readonly Action _showOsd;

    public TrayIcon(AppHost host, MessageWindow messages, Action openWindow, Action showOsd,
        Action openSettings, Action openLog, Action openPresets, Action openSetup, Action exit)
    {
        _showOsd = showOsd;
        _host = host;
        _messages = messages;
        _estadoAudifono = new MenuItem { IsEnabled = false };
        _estadoPreset = new MenuItem { IsEnabled = false };
        _presetMenu = new MenuItem { Header = "Preset" };
        _asignarMenu = new MenuItem();

        var autostart = new MenuItem { Header = "Iniciar con Windows", IsCheckable = true };
        autostart.Click += (_, _) => Autostart.Set(autostart.IsChecked);

        // ChatMix: slider dentro del menú (también responde a la rueda del mouse)
        _chatMixLabel = new MenuItem { IsEnabled = false };
        _chatMixSlider = new Slider
        {
            Minimum = -100, Maximum = 100, TickFrequency = 10, IsSnapToTickEnabled = true,
            Width = 180, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        _chatMixSlider.ValueChanged += (_, e) =>
        {
            if (!_updatingSlider) _host.SetChatMix((int)e.NewValue);
        };
        _chatMixSlider.MouseWheel += (_, e) =>
        {
            AddWheel(e.Delta); // rueda arriba = más juego
            e.Handled = true;
        };
        var sliderRow = new DockPanel();
        sliderRow.Children.Add(Label("Chat", Dock.Left));
        sliderRow.Children.Add(Label("Juego", Dock.Right));
        sliderRow.Children.Add(_chatMixSlider);
        var chatMixRow = new MenuItem { Header = sliderRow, StaysOpenOnClick = true };
        var centrar = Item("Centrar ChatMix", () => _host.SetChatMix(0));
        centrar.StaysOpenOnClick = true;

        var menu = new ContextMenu();
        var abrir = Item("Abrir EqDual", openWindow);
        abrir.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(abrir);
        menu.Items.Add(new Separator());
        menu.Items.Add(_estadoAudifono);
        menu.Items.Add(_estadoPreset);
        menu.Items.Add(new Separator());
        menu.Items.Add(_chatMixLabel);
        menu.Items.Add(chatMixRow);
        menu.Items.Add(centrar);
        menu.Items.Add(new Separator());
        menu.Items.Add(_presetMenu);
        menu.Items.Add(_asignarMenu);
        menu.Items.Add(new Separator());
        menu.Items.Add(autostart);
        menu.Items.Add(Item("Asistente de configuración…", openSetup));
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

        _accent = AppIcon.Parse(host.Appearance.AccentColor);
        _icon = new TaskbarIcon
        {
            ContextMenu = menu,
            ToolTipText = "EqDual",
        };
        SetIcon(connected: false);
        _icon.ForceCreate(enablesEfficiencyMode: false);
        _icon.TrayLeftMouseDoubleClick += (_, _) => openWindow();

        // Rueda sobre el icono: Raw Input solo mientras el puntero está encima (fuera de ahí, cero eventos)
        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _hoverTimer.Tick += (_, _) =>
        {
            if (IsCursorOverIcon()) return;
            _hoverTimer.Stop();
            _messages.SetRawInput(false);
            _wheelRemainder = 0;
        };
        _icon.TrayMouseMove += (_, _) =>
        {
            if (_hoverTimer.IsEnabled) return;
            _messages.SetRawInput(true);
            _hoverTimer.Start();
        };
        _messages.MouseWheel += OnWheelOverIcon;
    }

    private void OnWheelOverIcon(int delta)
    {
        // Sobre el icono no se ve ningún slider: el indicador en pantalla muestra el valor
        if (IsCursorOverIcon() && AddWheel(delta)) _showOsd();
    }

    /// <summary>Acumula la rueda y mueve el ChatMix por pasos completos. Devuelve si se movió.</summary>
    private bool AddWheel(int delta)
    {
        // Ruedas de alta resolución y touchpads mandan fracciones de 120: se acumulan hasta completar un paso
        _wheelRemainder += delta;
        var steps = _wheelRemainder / 120;
        if (steps == 0) return false;
        _wheelRemainder -= steps * 120;
        _host.NudgeChatMix(steps);
        return true;
    }

    private bool IsCursorOverIcon()
    {
        var id = new NotifyIconIdentifier { Size = (uint)Marshal.SizeOf<NotifyIconIdentifier>(), Guid = _icon.Id };
        return Shell_NotifyIconGetRect(ref id, out var r) == 0
            && GetCursorPos(out var p)
            && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
    }

    /// <summary>"Juego +30 (chat al 70 %)" / "equilibrado" / "Chat +30 (juego al 70 %)".</summary>
    internal static string ChatMixText(int v) => v switch
    {
        0 => "equilibrado",
        > 0 => $"Juego +{v} (chat al {100 - v} %)",
        _ => $"Chat +{-v} (juego al {100 + v} %)",
    };

    public void Update(AppState s)
    {
        var audifono = s.Headphone is null ? "Sin audífono conectado" : $"Audífono: {s.Headphone.Profile.Name}";
        var origen = s.IsManual ? "fijado a mano" : s.App?.DisplayName;
        var preset = $"Preset: {s.UsePreset}{(origen is null ? "" : $" ({origen})")}";
        var chatMix = $"ChatMix: {ChatMixText(s.ChatMix)}";
        _estadoAudifono.Header = audifono;
        // Con varios audífonos conectados, el estado pasa a ser un submenú para elegir el activo
        _estadoAudifono.Items.Clear();
        _estadoAudifono.IsEnabled = s.Connected.Count > 1;
        if (s.Connected.Count > 1)
            foreach (var m in s.Connected)
            {
                var name = m.Profile.Name;
                _estadoAudifono.Items.Add(Check(name, s.Headphone?.Profile.Name == name, () => _host.SetActiveHeadphone(name)));
            }
        _estadoPreset.Header = preset;
        _chatMixLabel.Header = chatMix;
        _updatingSlider = true;
        if (!_chatMixSlider.IsMouseCaptureWithin) _chatMixSlider.Value = s.ChatMix; // no saltar mientras se arrastra
        _updatingSlider = false;
        _icon.ToolTipText = $"EqDual\n{audifono}\n{preset}\n{chatMix}";
        SetIcon(s.Headphone is not null);
    }

    /// <summary>Cambia el color de resalte del icono.</summary>
    public void SetAccent(string hex)
    {
        _accent = AppIcon.Parse(hex);
        var connected = _iconConnected ?? false;
        _iconConnected = null;
        SetIcon(connected);
    }

    private void SetIcon(bool connected)
    {
        if (_iconConnected == connected) return; // regenerar el icono en cada cambio de preset no hace falta
        _iconConnected = connected;
        var old = _icon.Icon;
        using (var ico = new System.IO.MemoryStream(AppIcon.RenderIco(_accent, connected, IconSize())))
            _icon.UpdateIcon(new System.Drawing.Icon(ico));
        old?.Dispose();
    }

    /// <summary>Tamaño de los iconos de la bandeja según el escalado de pantalla (16 px al 100 %).</summary>
    private static int IconSize() => (int)Math.Round(16 * GetDpiForSystem() / 96.0);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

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

    public void Dispose()
    {
        _hoverTimer.Stop();
        _icon.Dispose();
    }

    private static TextBlock Label(string text, Dock dock)
    {
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(label, dock);
        return label;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        public uint Size;
        public IntPtr Hwnd;
        public uint Id;
        public Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier id, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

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

}
