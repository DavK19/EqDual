using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EqDual.Core.Audio;
using EqDual.Core.Presets;
using EqDual.Core.Settings;

namespace EqDual.App;

/// <summary>Página Audífonos: nombre propio, salida y micrófono de cada audífono, y su corrección.</summary>
public partial class MainWindow
{
    private sealed record HeadphoneRow(HeadphoneProfile Profile, string WindowsName, string State, Brush StateBrush)
    {
        public string Name => Profile.Name;
    }

    private sealed record DeviceItem(AudioDevice? Device, string Label, string? Pattern)
    {
        public override string ToString() => Label;
    }

    private bool _loadingHeadphones;

    /// <summary>Relee la lista y el detalle (conserva el audífono elegido y no pisa lo que se está escribiendo).</summary>
    private void LoadHeadphones(string? select = null)
    {
        _loadingHeadphones = true;
        try
        {
            var connected = _host.ConnectedHeadphones;
            var accent = (Brush)FindResource("EqAccentBrush");
            var dim = (Brush)FindResource("EqTextDimBrush");
            var rows = _host.Headphones.Select(h =>
            {
                var match = connected.FirstOrDefault(m => m.Profile.Name == h.Name);
                return match is null
                    ? new HeadphoneRow(h, $"Reconoce «{h.DevicePattern}»", "○ Desconectado", dim)
                    : new HeadphoneRow(h, match.Output.DisplayName, "● Conectado", accent);
            }).ToList();
            var current = select ?? (HeadphoneListBox.SelectedItem as HeadphoneRow)?.Name;
            HeadphoneListBox.ItemsSource = rows;
            HeadphoneListBox.SelectedItem = rows.FirstOrDefault(r => r.Name == current) ?? rows.FirstOrDefault();
            NoHeadphonesText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            HeadphoneDetail.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            ShowHeadphoneDetail();
        }
        finally
        {
            _loadingHeadphones = false;
        }
    }

    private void HeadphoneListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingHeadphones) return;
        NewHeadphoneHint.Visibility = Visibility.Collapsed;
        HpError.Visibility = Visibility.Collapsed;
        _loadingHeadphones = true;
        try
        {
            ShowHeadphoneDetail();
        }
        finally
        {
            _loadingHeadphones = false;
        }
    }

    private void ShowHeadphoneDetail()
    {
        if (HeadphoneListBox.SelectedItem is not HeadphoneRow row) return;
        var profile = row.Profile;
        var match = _host.ConnectedHeadphones.FirstOrDefault(m => m.Profile.Name == profile.Name);
        if (!HpNameBox.IsKeyboardFocused) HpNameBox.Text = profile.Name;
        HpWindowsText.Text = match is null
            ? $"Desconectado · se reconoce por «{profile.DevicePattern}» en el nombre de Windows"
            : $"En Windows: {match.Output.DisplayName} · ● Conectado";
        // Sin APO en la salida la corrección no suena, aunque todo lo demás esté bien
        if (match is not null && !EqDual.Core.Apo.ApoInstallation.IsInstalledOnDevice(match.Output.Id))
            HpWindowsText.Text += " · ⚠ Equalizer APO no está instalado en esta salida: ábrelo desde «Asistente de configuración…» en la bandeja";

        var devices = _host.GetAudioDevices();
        // Salida: las conectadas; si está desconectado, su patrón actual como primera opción
        // Las salidas de otros audífonos no se ofrecen: dos en la misma salida sumarían sus correcciones
        var taken = _host.ConnectedHeadphones.Where(m => m.Profile.Name != profile.Name).Select(m => m.Output.Id).ToHashSet();
        var outputs = devices.Where(d => d.Flow == DeviceFlow.Playback && !taken.Contains(d.Id))
            .Select(d => new DeviceItem(d, d.Name, HeadphoneSelector.PatternFor(d))).ToList();
        DeviceItem? selectedOutput = match is null ? null : outputs.FirstOrDefault(o => o.Device!.Id == match.Output.Id);
        if (selectedOutput is null)
        {
            selectedOutput = new DeviceItem(null, $"«{profile.DevicePattern}» (desconectado)", profile.DevicePattern);
            outputs.Insert(0, selectedOutput);
        }
        HpOutputCombo.ItemsSource = outputs;
        HpOutputCombo.SelectedItem = selectedOutput;

        // Micrófono: automático (el del mismo aparato) o uno elegido
        var auto = new DeviceItem(null, match?.Microphone is { } m ? $"Automático ({m.Name})" : "Automático (el del mismo aparato)", null);
        var mics = new List<DeviceItem> { auto };
        // Se guarda el id: dos micrófonos genéricos pueden llamarse igual
        mics.AddRange(devices.Where(d => d.Flow == DeviceFlow.Recording).Select(d => new DeviceItem(d, d.Name, d.Id)));
        var selectedMic = profile.MicrophonePattern is { } micPattern
            ? mics.FirstOrDefault(i => i.Pattern == micPattern) ?? AddMissing(mics, micPattern)
            : auto;
        HpMicCombo.ItemsSource = mics;
        HpMicCombo.SelectedItem = selectedMic;

        ShowVariants(profile);
    }

    // ---- Variantes de la corrección ----

    private void ShowVariants(HeadphoneProfile profile)
    {
        var active = profile.ActiveVariant();
        HpVariants.Children.Clear();
        foreach (var v in profile.AllVariants())
        {
            var chip = new RadioButton
            {
                Content = v.Name,
                GroupName = "HpVariants",
                IsChecked = v == active,
                Style = (Style)FindResource("Chip"),
                ToolTip = v.File,
            };
            var name = v.Name;
            chip.Click += (_, _) => SetVariant(profile.Name, name);
            var remove = new MenuItem { Header = "Quitar variante", IsEnabled = profile.AllVariants().Count > 1 };
            remove.Click += (_, _) => RemoveVariant(profile.Name, name);
            chip.ContextMenu = new ContextMenu { Items = { remove } };
            HpVariants.Children.Add(chip);
        }
        var add = new Button { Content = "+ Variante", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 8) };
        add.Click += (_, _) => AddVariantMenu(profile, add);
        HpVariants.Children.Add(add);

        var correction = _host.ReadCorrection(profile.Name);
        HpCurve.SetFilters(correction.Filters);
        HpCorrectionText.Text = correction.Other.Count > 0
            ? $"Variante activa: «{active.Name}» ({active.File}). Tiene líneas que EqDual no dibuja (GraphicEQ, Channel…)."
            : correction.Filters.Count == 0
                ? $"Variante activa: «{active.Name}», todavía sin bandas. Busca la de tu modelo en AutoEq o pulsa Editar."
                : $"Variante activa: «{active.Name}». Al conectar este audífono se aplica sola.";
    }

    /// <summary>
    /// Antes de cambiar las variantes de un audífono: si su corrección quedó editada sin guardar en el Ecualizador,
    /// guardarla o descartarla ahora (después apuntaría al archivo de otra variante). Devuelve si se puede seguir.
    /// </summary>
    private bool ReleaseCorrectionEdits(string headphone)
    {
        if (!_eqIsCorrection || _eqItem != headphone) return true;
        if (!ConfirmLeaveEq()) return false;
        EndPreview();
        return true;
    }

    private void SetVariant(string headphone, string variant)
    {
        if (!ReleaseCorrectionEdits(headphone))
        {
            LoadHeadphones(headphone); // vuelve a marcar la variante activa
            return;
        }
        var error = _host.SetActiveVariant(headphone, variant);
        LoadHeadphones(headphone);
        ShowHpError(error);
    }

    private void RemoveVariant(string headphone, string variant)
    {
        if (MessageBox.Show(this, $"¿Quitar la variante «{variant}»? Su archivo se conserva en la carpeta correction.",
                "Quitar variante", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!ReleaseCorrectionEdits(headphone)) return;
        var error = _host.RemoveVariant(headphone, variant);
        LoadHeadphones(headphone);
        ShowHpError(error);
    }

    /// <summary>Variantes de partida: copia de la activa, con o sin un ajuste suave encima.</summary>
    private void AddVariantMenu(HeadphoneProfile profile, Button anchor)
    {
        var active = profile.ActiveVariant().Name;
        (string Label, string Name, ParametricFilter? Extra)[] templates =
        [
            ($"Copia de «{active}»", $"{active} (copia)", null),
            ("Más graves (+4 dB bajo 105 Hz)", "Más graves", new ParametricFilter(FilterType.LowShelf, 105, 4, 0.71)),
            ("Menos graves (−3 dB bajo 105 Hz)", "Menos graves", new ParametricFilter(FilterType.LowShelf, 105, -3, 0.71)),
            ("Más brillo (+2 dB sobre 8 kHz)", "Más brillo", new ParametricFilter(FilterType.HighShelf, 8000, 2, 0.71)),
        ];
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var t in templates)
        {
            var item = new MenuItem { Header = t.Label };
            item.Click += (_, _) => AddVariant(profile.Name, t.Name, t.Extra);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void AddVariant(string headphone, string suggested, ParametricFilter? extra)
    {
        var name = InputDialog.Ask(this, "Variante nueva", "Nombre de la variante", suggested, n => _host.ValidateVariantName(headphone, n));
        if (name is null || !ReleaseCorrectionEdits(headphone)) return;
        var current = _host.ReadCorrection(headphone);
        if (current.Other.Count > 0)
        {
            ShowHpError("La corrección activa tiene líneas que EqDual no maneja (GraphicEQ, Channel…): no se puede copiar sin perderlas.");
            return;
        }
        var filters = extra is null ? current.Filters : current.Filters.Append(extra).ToList();
        // El preamp se recalcula para la curva nueva (como en AutoEq: el justo para no saturar)
        var preamp = PresetLibrary.PreampCompensation(new ParametricPreset(0, filters).PeakGainDb());
        var error = _host.AddVariant(headphone, name, new ParametricPreset(preamp, filters, comments: current.Comments));
        LoadHeadphones(headphone);
        ShowHpError(error);
    }

    private void HpAutoEq_Click(object sender, RoutedEventArgs e)
    {
        if (HeadphoneListBox.SelectedItem is not HeadphoneRow row || !ReleaseCorrectionEdits(row.Profile.Name)) return;
        if (AutoEqDialog.Show(this, _host, row.Profile.Name)) LoadHeadphones(row.Profile.Name);
    }

    private void HpEditCorrection_Click(object sender, RoutedEventArgs e)
    {
        if (HeadphoneListBox.SelectedItem is HeadphoneRow row) ShowEqualizerFor(row.Profile.Name);
    }

    private void ShowHpError(string? error)
    {
        HpError.Text = error ?? "";
        HpError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static DeviceItem AddMissing(List<DeviceItem> mics, string pattern)
    {
        var label = pattern.StartsWith('{') ? "Micrófono elegido (desconectado)" : $"{pattern} (desconectado)";
        var item = new DeviceItem(null, label, pattern);
        mics.Add(item);
        return item;
    }

    private void SaveHeadphone(string? name = null, string? pattern = null, string? micPattern = null, bool micChanged = false)
    {
        if (HeadphoneListBox.SelectedItem is not HeadphoneRow row) return;
        var p = row.Profile;
        var newName = name ?? p.Name;
        var error = _host.UpdateHeadphone(p.Name, newName, pattern ?? p.DevicePattern, micChanged ? micPattern : p.MicrophonePattern);
        HpError.Text = error ?? "";
        HpError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        if (error is not null)
        {
            HpNameBox.Text = p.Name;
            return;
        }
        LoadHeadphones(newName.Trim());
    }

    private void HpNameBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (HeadphoneListBox.SelectedItem is HeadphoneRow row && HpNameBox.Text.Trim() != row.Name) SaveHeadphone(name: HpNameBox.Text);
    }

    private void HpNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && HeadphoneListBox.SelectedItem is HeadphoneRow row && HpNameBox.Text.Trim() != row.Name)
            SaveHeadphone(name: HpNameBox.Text);
        else if (e.Key == Key.Escape && HeadphoneListBox.SelectedItem is HeadphoneRow current) HpNameBox.Text = current.Name;
    }

    private void HpOutputCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingHeadphones || HpOutputCombo.SelectedItem is not DeviceItem { Device: not null, Pattern: { } pattern }) return;
        SaveHeadphone(pattern: pattern);
    }

    private void HpMicCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingHeadphones || HpMicCombo.SelectedItem is not DeviceItem item) return;
        if (item.Device is null && item.Pattern is not null) return; // micrófono desconectado: se deja como está
        SaveHeadphone(micPattern: item.Pattern, micChanged: true);
    }

    private void RemoveHeadphone_Click(object sender, RoutedEventArgs e)
    {
        if (HeadphoneListBox.SelectedItem is not HeadphoneRow row) return;
        var answer = MessageBox.Show(this,
            $"¿Quitar «{row.Name}»? Deja de recibir su corrección y de usarse como salida predeterminada. " +
            "Su archivo de corrección se conserva.", "Quitar audífono", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _host.RemoveHeadphone(row.Name);
        LoadHeadphones();
    }

    /// <summary>«+ Agregar audífono»: menú con las salidas conectadas que no son de ningún audífono.</summary>
    private void AddHeadphone_Click(object sender, RoutedEventArgs e)
    {
        var known = _host.ConnectedHeadphones.Select(m => m.Output.Id).ToHashSet();
        var candidates = _host.GetAudioDevices()
            .Where(d => d.Flow == DeviceFlow.Playback && !known.Contains(d.Id) && d.FormFactor != FormFactor.DigitalAudioDisplay)
            .ToList();
        var menu = new ContextMenu { PlacementTarget = AddHeadphoneButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (candidates.Count == 0)
            menu.Items.Add(new MenuItem { Header = "No hay otras salidas conectadas", IsEnabled = false });
        foreach (var device in candidates)
        {
            var item = new MenuItem { Header = device.Name };
            item.Click += (_, _) =>
            {
                var (profile, added) = _host.AddHeadphone(device);
                ShowHeadphones(profile.Name, added);
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>Abre Audífonos con ese audífono elegido (desde «Configurar» del aviso o «Agregar audífono»).</summary>
    /// <param name="added">Si se acaba de agregar: se explica que su corrección empieza vacía.</param>
    public void ShowHeadphones(string name, bool added)
    {
        NavList.SelectedItem = NavHeadphones;
        LoadHeadphones(name);
        NewHeadphoneHint.Visibility = added ? Visibility.Visible : Visibility.Collapsed;
        NewHeadphoneHint.Text = $"«{name}» se agregó con una corrección vacía: suena igual que antes. Para que reciba la EQ, " +
            "Equalizer APO debe estar instalado en esa salida (Configurator de Equalizer APO).";
    }
}
