using System.Windows;
using EqDual.Core;
using EqDual.Core.Notices;
using EqDual.Core.Util;

namespace EqDual.App;

/// <summary>
/// Aviso de preset al abrir un juego: permite cambiar el preset solo esta vez, guardarlo como regla o silenciar los
/// avisos de esa app. Hay uno solo: un aviso nuevo reemplaza al anterior.
/// </summary>
public sealed partial class PresetToast : ToastWindow
{
    private readonly AppHost _host;
    private PresetNotice? _notice;

    private sealed record PresetItem(string Name, string Label)
    {
        public override string ToString() => Label;
    }

    internal PresetToast(AppHost host)
    {
        _host = host;
        InitializeComponent();
    }

    internal void ShowNotice(PresetNotice notice, string corner, string accentHex, bool animate)
    {
        _notice = notice;
        SetAccent(accentHex);

        var isNew = notice.Kind == PresetNoticeKind.NewGame;
        AppName.Text = notice.App.DisplayName;
        NewBadge.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
        Subtitle.Text = isNew ? $"Sin regla · suena con «{notice.Preset}»" : "Regla guardada · preset aplicado";
        SaveButton.Content = isNew ? "Guardar para este juego" : "Cambiar la regla";
        MuteButton.Content = isNew ? "No avisar para este juego" : "No avisar para esta app";

        var icon = ProcessInfo.ExePath(notice.App.ProcessId) is { } path ? AppRowModel.IconFor(path) : null;
        AppImage.Source = icon;
        AppInitial.Text = icon is null && notice.App.DisplayName.Length > 0 ? notice.App.DisplayName[..1].ToUpperInvariant() : "";

        var defaultPreset = _host.Options.DefaultUsePreset;
        var items = _host.UsePresets
            .Select(p => new PresetItem(p, p == defaultPreset ? $"{p} (por defecto)" : p))
            .ToList();
        PresetCombo.ItemsSource = items;
        PresetCombo.SelectedItem = items.FirstOrDefault(i => i.Name == notice.Preset) ?? items.FirstOrDefault();

        ShowToast(Card, corner, TimeSpan.FromSeconds(isNew ? 10 : 6), animate);
    }

    protected override bool KeepOpen => PresetCombo.IsDropDownOpen;

    protected override void OnCountdown(TimeSpan left, TimeSpan total)
    {
        CountdownScale.ScaleX = total.TotalMilliseconds > 0 ? left.TotalMilliseconds / total.TotalMilliseconds : 0;
        CountdownText.Text = $"Se cierra en {Math.Ceiling(left.TotalSeconds)} s";
    }

    protected override void OnDismissing() => PresetCombo.IsDropDownOpen = false;

    private string? SelectedPreset => (PresetCombo.SelectedItem as PresetItem)?.Name;

    private void Once_Click(object sender, RoutedEventArgs e)
    {
        if (_notice is not null && SelectedPreset is { } preset && preset != _notice.Preset)
            _host.ApplyPresetOnce(_notice.App, preset);
        Dismiss();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_notice is not null && SelectedPreset is { } preset) _host.AssignRule(_notice.App, preset);
        Dismiss();
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (_notice is not null) _host.MuteNotices(_notice.App.Exe);
        Dismiss();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Dismiss();
}
