using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EqDual.Core;
using EqDual.Core.ChatMix;
using EqDual.Core.Foreground;
using EqDual.Core.Util;

namespace EqDual.App;

internal abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Tarjeta de un canal del mezclador: su volumen y las apps que suenan en él.</summary>
internal sealed class ChannelModel : Observable
{
    private readonly AppHost _host;
    private int _volume;
    private DateTime _lastUserChange;

    public ChannelModel(AppHost host, MixerChannel channel, string name, Color color)
    {
        _host = host;
        Channel = channel;
        Name = name;
        Brush = Freeze(new SolidColorBrush(color));
        _volume = host.ChannelVolumes[channel];
    }

    public MixerChannel Channel { get; }
    public string Name { get; }
    public Brush Brush { get; }
    public ObservableCollection<AppRowModel> Apps { get; } = [];
    public Visibility EmptyVisibility => Apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public string VolumeText => $"{_volume} %";

    private bool _isDropTarget;

    /// <summary>Se está arrastrando una app encima (la tarjeta se resalta con el color del canal).</summary>
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set
        {
            if (value == _isDropTarget) return;
            _isDropTarget = value;
            Raise();
        }
    }

    public void Add(AppRowModel row)
    {
        Apps.Add(row);
        Raise(nameof(EmptyVisibility));
    }

    /// <summary>Quita la app (por ejecutable: tras un refresco puede ser otra instancia de la fila).</summary>
    public void RemoveExe(string exe)
    {
        if (Apps.FirstOrDefault(a => a.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) is { } row && Apps.Remove(row))
            Raise(nameof(EmptyVisibility));
    }

    public int Volume
    {
        get => _volume;
        set
        {
            if (value == _volume) return;
            _volume = value;
            _lastUserChange = DateTime.UtcNow;
            _host.SetChannelVolume(Channel, value);
            Raise();
            Raise(nameof(VolumeText));
        }
    }

    /// <summary>Pone las apps de este canal: actualiza las que ya están (sin pisar un slider que se está moviendo).</summary>
    public void Sync(IEnumerable<MixerApp> apps, Func<MixerApp, AppRowModel> create)
    {
        var wanted = apps.ToList();
        for (var i = Apps.Count - 1; i >= 0; i--)
            if (!wanted.Any(a => a.Exe.Equals(Apps[i].Exe, StringComparison.OrdinalIgnoreCase))) Apps.RemoveAt(i);
        foreach (var app in wanted)
        {
            var row = Apps.FirstOrDefault(r => r.Exe.Equals(app.Exe, StringComparison.OrdinalIgnoreCase));
            if (row is null) Apps.Add(create(app));
            else row.UpdateFromService(app.Volume);
        }
        Raise(nameof(EmptyVisibility));
    }

    public void UpdateFromService(int volume)
    {
        if (DateTime.UtcNow - _lastUserChange < TimeSpan.FromSeconds(2) || volume == _volume) return;
        _volume = volume;
        Raise(nameof(Volume));
        Raise(nameof(VolumeText));
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}

/// <summary>Una app en el mezclador: icono, nombre y su volumen propio.</summary>
internal sealed class AppRowModel : Observable
{
    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly AppHost _host;
    private int _volume;
    private DateTime _lastUserChange;

    public AppRowModel(AppHost host, MixerApp app, Action refresh)
    {
        _host = host;
        Exe = app.Exe;
        _volume = (int)Math.Round(app.Volume * 100);
        var path = ProcessInfo.ExePath((uint)app.ProcessId);
        Name = path is null ? Exe : ForegroundWatcher.DisplayNameFor(path, (uint)app.ProcessId);
        Icon = path is null ? null : IconFor(path);

        // Clic derecho: mover de canal (alternativa a arrastrar el bloque)
        Menu = new ContextMenu();
        foreach (var (channel, label) in new[] { (MixerChannel.Game, "Juego"), (MixerChannel.Chat, "Chat"), (MixerChannel.Media, "Media") })
        {
            var item = new MenuItem { Header = $"Mover a {label}", Tag = channel };
            item.Click += (_, _) =>
            {
                host.MoveAppToChannel(Exe, channel);
                refresh();
            };
            Menu.Items.Add(item);
        }
        SetChannel(app.Channel);
    }

    /// <summary>Canal actual: deshabilita su opción en el menú.</summary>
    public void SetChannel(MixerChannel channel)
    {
        foreach (MenuItem item in Menu.Items) item.IsEnabled = (MixerChannel)item.Tag != channel;
    }

    public string Exe { get; }
    public string Name { get; }
    public ImageSource? Icon { get; }
    public ContextMenu Menu { get; }
    public string VolumeText => $"{_volume} %";

    public int Volume
    {
        get => _volume;
        set
        {
            if (value == _volume) return;
            _volume = value;
            _lastUserChange = DateTime.UtcNow;
            _host.SetAppVolume(Exe, value);
            Raise();
            Raise(nameof(VolumeText));
        }
    }

    public void UpdateFromService(float volume)
    {
        var v = (int)Math.Round(volume * 100);
        if (DateTime.UtcNow - _lastUserChange < TimeSpan.FromSeconds(2) || v == _volume) return;
        _volume = v;
        Raise(nameof(Volume));
        Raise(nameof(VolumeText));
    }

    private static ImageSource? IconFor(string path)
    {
        if (IconCache.TryGetValue(path, out var cached)) return cached;
        ImageSource? image = null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is not null)
            {
                image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
            }
        }
        catch (Exception)
        {
            // Sin acceso al ejecutable (procesos protegidos): se muestra sin icono
        }
        return IconCache[path] = image;
    }
}

