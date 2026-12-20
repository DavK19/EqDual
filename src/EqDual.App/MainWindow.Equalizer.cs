using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EqDual.Core.Presets;
using Microsoft.Win32;

namespace EqDual.App;

/// <summary>
/// Banda editable de la tabla del Ecualizador. Los textos se interpretan al salir del campo (o con Enter); un valor
/// que no se entiende vuelve al anterior.
/// </summary>
internal sealed class BandModel : Observable
{
    private readonly Action<BandModel> _changed;
    private ParametricFilter _filter;
    private bool _selected;

    public BandModel(int number, ParametricFilter filter, Action<BandModel> changed)
    {
        Number = number;
        _filter = filter;
        _changed = changed;
    }

    public int Number { get; }
    public ParametricFilter Filter => _filter;

    private static readonly IReadOnlyList<string> Types = ["Pico", "Graves (estante)", "Agudos (estante)"];
    public IReadOnlyList<string> TypeNames => Types; // de instancia: el enlace de WPF no ve las estáticas

    public int TypeIndex
    {
        get => _filter.Type switch { FilterType.LowShelf => 1, FilterType.HighShelf => 2, _ => 0 };
        set => Update(_filter with { Type = value switch { 1 => FilterType.LowShelf, 2 => FilterType.HighShelf, _ => FilterType.Peak } });
    }

    public string Frequency
    {
        get => _filter.FrequencyHz.ToString("0.##", CultureInfo.CurrentCulture);
        set
        {
            if (TryParse(value, out var v)) Update(_filter with { FrequencyHz = Math.Clamp(v, 20, 20000) });
            else Raise();
        }
    }

    public string Gain
    {
        get => _filter.GainDb.ToString("0.0", CultureInfo.CurrentCulture);
        set
        {
            if (TryParse(value, out var v)) Update(_filter with { GainDb = Math.Clamp(Math.Round(v, 1), -24, 24) });
            else Raise();
        }
    }

    public string Q
    {
        get => _filter.Q.ToString("0.00", CultureInfo.CurrentCulture);
        set
        {
            if (TryParse(value, out var v)) Update(_filter with { Q = Math.Clamp(v, 0.1, 10) });
            else Raise();
        }
    }

    public bool Enabled
    {
        get => _filter.Enabled;
        set => Update(_filter with { Enabled = value });
    }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            Raise();
        }
    }

    /// <summary>Cambio desde la curva (arrastrar o rueda): sin avisar de vuelta.</summary>
    public void SetFromCurve(ParametricFilter filter)
    {
        _filter = filter;
        Raise(nameof(Frequency));
        Raise(nameof(Gain));
        Raise(nameof(Q));
    }

    private void Update(ParametricFilter filter)
    {
        if (filter == _filter) return;
        _filter = filter;
        Raise(nameof(TypeIndex));
        Raise(nameof(Frequency));
        Raise(nameof(Gain));
        Raise(nameof(Q));
        Raise(nameof(Enabled));
        _changed(this);
    }

    // Acepta coma o punto decimal, sin importar el idioma de Windows
    private static bool TryParse(string text, out double value) =>
        double.TryParse(text.Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);
}

/// <summary>Página Ecualizador: editar presets de uso y la corrección de cada audífono, oyendo los cambios al momento.</summary>
public partial class MainWindow
{
    private readonly List<BandModel> _bands = [];
    private string? _eqItem; // preset o audífono que se edita
    private ParametricPreset _eqOriginal = new(0, []);
    private bool _eqDirty;
    private bool _eqLoading;
    private System.Windows.Threading.DispatcherTimer? _eqPreviewTimer;

    private bool _eqIsCorrection; // pestaña del elemento abierto (al cambiar de pestaña, el RadioButton ya cambió)
    private bool TabIsCorrection => EqCorrectionTab.IsChecked == true;
    private bool EqReadOnly => _eqOriginal.Other.Count > 0 || (!_eqIsCorrection && _eqItem == PresetLibrary.Flat);

    /// <summary>Al cerrar la app: sin preguntar por cambios sin guardar (se descartan).</summary>
    internal bool CloseWithoutAsking { get; set; }

    private void InitEqualizer()
    {
        EqCurve.BandSelected += SelectBand;
        EqCurve.BandEdited += (i, f) =>
        {
            if (i >= _bands.Count) return;
            _bands[i].SetFromCurve(f);
            OnBandsChanged();
        };
        EqCurve.AddRequested += (freq, gain) => AddBand(new ParametricFilter(FilterType.Peak, Math.Round(freq), Math.Round(gain, 1), 1.0));
        // La vista previa se escribe un instante después del último cambio (arrastrar genera muchos seguidos)
        _eqPreviewTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _eqPreviewTimer.Tick += (_, _) =>
        {
            _eqPreviewTimer.Stop();
            SendPreview();
        };
        Closing += (_, e) =>
        {
            if (!_eqDirty || CloseWithoutAsking) return;
            var answer = MessageBox.Show(this, $"¿Guardar los cambios en «{_eqItem}»?", "Ecualizador",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) e.Cancel = true;
            else if (answer == MessageBoxResult.Yes && !SaveEq()) e.Cancel = true;
        };
        Closed += (_, _) => EndPreview();
    }

    private void ApplyCurveColors()
    {
        EqCurve.Accent = (Brush)FindResource("EqAccentBrush");
        EqCurve.GridBrush = (Brush)FindResource("EqDividerBrush");
        EqCurve.ZeroBrush = (Brush)FindResource("EqBorderBrush");
        EqCurve.LabelBrush = (Brush)FindResource("EqTextDimBrush");
        EqCurve.HandleFill = (Brush)FindResource("EqCardBrush");
        EqCurve.TextBrush = (Brush)FindResource("EqTextBrush");
        EqCurve.InvalidateVisual();
        HpCurve.Accent = EqCurve.Accent;
        HpCurve.GridBrush = EqCurve.GridBrush;
        HpCurve.ZeroBrush = EqCurve.ZeroBrush;
        HpCurve.LabelBrush = EqCurve.LabelBrush;
        HpCurve.InvalidateVisual();
    }

    /// <summary>Al entrar a la página: la lista según la pestaña (conserva lo elegido).</summary>
    private void LoadEqualizer(string? select = null)
    {
        ApplyCurveColors();
        _eqLoading = true;
        try
        {
            var items = TabIsCorrection ? _host.Headphones.Select(h => h.Name).ToList() : _host.UsePresets.ToList();
            EqListTitle.Text = TabIsCorrection ? "Audífonos" : "Presets";
            EqListButtons.Visibility = TabIsCorrection ? Visibility.Collapsed : Visibility.Visible;
            EqSaveAsButton.Visibility = TabIsCorrection ? Visibility.Collapsed : Visibility.Visible;
            EqList.ItemsSource = items.Select(i => new ListBoxItem { Content = i, Tag = i, ContextMenu = EqItemMenu(i) }).ToList();
            var target = select ?? _eqPendingSelect ?? _eqItem ?? (TabIsCorrection ? _host.State.Headphone?.Profile.Name : _host.State.UsePreset);
            EqList.SelectedItem = EqList.Items.Cast<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == target)
                ?? EqList.Items.Cast<ListBoxItem>().FirstOrDefault();
        }
        finally
        {
            _eqLoading = false;
            _eqPendingSelect = null;
        }
        var selected = (EqList.SelectedItem as ListBoxItem)?.Tag as string;
        // Con cambios sin guardar en el mismo elemento (p. ej. al borrar otro preset) no se relee: se perderían
        if (_eqDirty && selected == _eqItem && TabIsCorrection == _eqIsCorrection) return;
        OpenEqItem(selected);
    }

    private ContextMenu? EqItemMenu(string item)
    {
        if (TabIsCorrection || PresetLibrary.IsBuiltIn(item)) return null;
        var delete = new MenuItem { Header = "Borrar preset" };
        delete.Click += (_, _) => DeletePreset(item);
        return new ContextMenu { Items = { delete } };
    }

    private void EqTab_Checked(object sender, RoutedEventArgs e)
    {
        if (EqList is null || !IsLoaded || _eqLoading) return;
        if (!ConfirmLeaveEq())
        {
            // No se pudo guardar: se vuelve a la pestaña del elemento abierto, con sus cambios
            _eqLoading = true;
            (_eqIsCorrection ? EqCorrectionTab : EqUseTab).IsChecked = true;
            _eqLoading = false;
            return;
        }
        DiscardPreviewItem();
        LoadEqualizer();
    }

    /// <summary>Termina la vista previa del elemento abierto y lo olvida (antes de cambiar de pestaña).</summary>
    private void DiscardPreviewItem()
    {
        EndPreview();
        _eqItem = null;
    }

    private void EqList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_eqLoading || EqList.SelectedItem is not ListBoxItem { Tag: string item } || item == _eqItem) return;
        if (!ConfirmLeaveEq())
        {
            _eqLoading = true;
            EqList.SelectedItem = EqList.Items.Cast<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == _eqItem);
            _eqLoading = false;
            return;
        }
        OpenEqItem(item);
    }

    /// <summary>Con cambios sin guardar, pregunta si guardarlos (si no, se descartan). Devuelve si se puede seguir.</summary>
    private bool ConfirmLeaveEq()
    {
        if (!_eqDirty) return true;
        var answer = MessageBox.Show(this, $"¿Guardar los cambios en «{_eqItem}»?", "Ecualizador",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) return SaveEq();
        DiscardEq();
        return true;
    }

    /// <summary>Abre el Ecualizador en la corrección de un audífono (botón «Editar» de Audífonos).</summary>
    internal void ShowEqualizerFor(string headphone)
    {
        _eqLoading = true;
        EqCorrectionTab.IsChecked = true;
        _eqLoading = false;
        if (_eqDirty && !(_eqIsCorrection && _eqItem == headphone) && !ConfirmLeaveEq())
        {
            _eqLoading = true;
            (_eqIsCorrection ? EqCorrectionTab : EqUseTab).IsChecked = true;
            _eqLoading = false;
            return;
        }
        if (!(_eqIsCorrection && _eqItem == headphone)) DiscardPreviewItem();
        _eqPendingSelect = headphone;
        NavList.SelectedIndex = 1; // Ecualizador (carga la lista con la pestaña ya elegida)
    }

    private string? _eqPendingSelect;

    /// <summary>Al ir a otra página: guardar o descartar lo editado y volver a oír lo guardado.</summary>
    private void LeaveEqualizer()
    {
        if (_eqItem is null) return;
        // Si no se pudo guardar, lo editado se conserva (y se sigue oyendo) hasta volver a la página
        if (!ConfirmLeaveEq()) return;
        EqCompareCheck.IsChecked = false;
        EqCurve.ComparingFlat = false;
        EndPreview();
    }

    private void OpenEqItem(string? item)
    {
        EndPreview();
        _eqItem = item;
        _eqIsCorrection = TabIsCorrection;
        _eqOriginal = item is null ? new ParametricPreset(0, [])
            : _eqIsCorrection ? _host.ReadCorrection(item) : _host.ReadUsePreset(item);
        EqCompareCheck.IsChecked = false;
        SetBands(_eqOriginal.Filters);
        SetDirty(false);
        EqTitle.Text = item is not null && _eqIsCorrection
            && _host.Headphones.FirstOrDefault(h => h.Name == item) is { } hp ? $"{item} · {hp.ActiveVariant().Name}" : item ?? "";
        EqMessage.Text = _eqOriginal.Other.Count > 0
            ? "Este archivo tiene líneas que el editor no maneja (GraphicEQ, Channel…): edítalo con el editor de Equalizer APO para no perderlas."
            : EqReadOnly ? "Plano no se edita: crea un preset nuevo para tus ajustes." : "";
        EqCurve.ReadOnly = EqReadOnly;
        EqBands.IsEnabled = !EqReadOnly && item is not null;
        EqAddBandButton.IsEnabled = !EqReadOnly && item is not null;
        EqCompareCheck.IsEnabled = item is not null;
    }

    private void SetBands(IReadOnlyList<ParametricFilter> filters, int select = -1)
    {
        _bands.Clear();
        for (var i = 0; i < filters.Count; i++) _bands.Add(new BandModel(i + 1, filters[i], _ => OnBandsChanged()));
        EqBands.ItemsSource = null;
        EqBands.ItemsSource = _bands;
        SelectBand(select);
        UpdateCurve();
    }

    private void SelectBand(int index)
    {
        EqCurve.SelectedIndex = index;
        for (var i = 0; i < _bands.Count; i++) _bands[i].IsSelected = i == index;
        EqCurve.InvalidateVisual();
    }

    private ParametricPreset CurrentPreset()
    {
        var filters = _bands.Select(b => b.Filter).ToList();
        // En la corrección el preamp va en el propio archivo (como en AutoEq): el justo para no saturar. En los
        // presets de uso lo calcula EqDual al aplicarlos (active.txt), así que no se escribe
        // (si el archivo traía un preamp propio, se respeta)
        var preamp = _eqIsCorrection ? PresetLibrary.PreampCompensation(new ParametricPreset(0, filters).PeakGainDb()) : _eqOriginal.PreampDb;
        return new ParametricPreset(preamp, filters, comments: _eqOriginal.Comments);
    }

    private void OnBandsChanged()
    {
        SetDirty(true);
        UpdateCurve();
        _eqPreviewTimer?.Stop();
        _eqPreviewTimer?.Start();
    }

    private void UpdateCurve()
    {
        var preset = CurrentPreset();
        EqCurve.SetFilters(preset.Filters);
        var compensation = _eqIsCorrection ? preset.PreampDb : PresetLibrary.PreampCompensation(preset.PeakGainDb());
        EqPreampText.Text = compensation == 0 ? "Preamp 0 dB" : $"Preamp {compensation.ToString("0.0", CultureInfo.CurrentCulture)} dB (automático)";
    }

    private void SetDirty(bool dirty)
    {
        _eqDirty = dirty;
        EqDirtyText.Text = dirty ? "  · editado" : "";
        EqSaveButton.IsEnabled = dirty && !EqReadOnly;
        EqDiscardButton.IsEnabled = dirty;
        EqSaveAsButton.IsEnabled = _eqItem is not null && _eqOriginal.Other.Count == 0;
    }

    /// <summary>Lo que se oye ahora: lo editado o, con «Comparar con Plano», sin este EQ.</summary>
    private void SendPreview()
    {
        if (_eqItem is null || (!_eqDirty && EqCompareCheck.IsChecked != true)) return;
        var preset = EqCompareCheck.IsChecked == true ? new ParametricPreset(0, []) : CurrentPreset();
        if (_eqIsCorrection) _host.PreviewCorrection(_eqItem, preset);
        else _host.PreviewUsePreset(preset);
    }

    private void EndPreview()
    {
        _eqPreviewTimer?.Stop();
        _host.PreviewUsePreset(null);
        if (_eqItem is not null) _host.PreviewCorrection(_eqItem, null);
    }

    private void EqCompare_Click(object sender, RoutedEventArgs e)
    {
        EqCurve.ComparingFlat = EqCompareCheck.IsChecked == true;
        EqCurve.InvalidateVisual();
        if (EqCompareCheck.IsChecked == true || _eqDirty) SendPreview();
        else EndPreview();
    }

    private void AddBand(ParametricFilter filter)
    {
        if (EqReadOnly || _eqItem is null) return;
        var filters = _bands.Select(b => b.Filter).Append(filter).ToList();
        SetBands(filters, filters.Count - 1);
        OnBandsChanged();
    }

    private void EqAddBand_Click(object sender, RoutedEventArgs e) => AddBand(new ParametricFilter(FilterType.Peak, 1000, 0, 1.0));

    private void EqRemoveBand_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BandModel band) return;
        SetBands(_bands.Where(b => b != band).Select(b => b.Filter).ToList());
        OnBandsChanged();
    }

    private void EqBandRow_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BandModel band) SelectBand(_bands.IndexOf(band));
    }

    /// <summary>Enter en un campo de la tabla: aplica el valor sin tener que salir del campo.</summary>
    private void EqBandBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) (sender as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }

    private void EqDiscard_Click(object sender, RoutedEventArgs e) => DiscardEq();

    private void DiscardEq()
    {
        EndPreview();
        EqCompareCheck.IsChecked = false;
        EqCurve.ComparingFlat = false;
        SetBands(_eqOriginal.Filters);
        SetDirty(false);
    }

    private void EqSave_Click(object sender, RoutedEventArgs e) => SaveEq();

    private bool SaveEq()
    {
        if (_eqItem is null || EqReadOnly) return true;
        var preset = CurrentPreset();
        var error = _eqIsCorrection ? _host.SaveCorrection(_eqItem, preset) : _host.SaveUsePreset(_eqItem, preset);
        if (error is not null)
        {
            EqMessage.Text = error;
            return false;
        }
        _eqOriginal = preset;
        EqCompareCheck.IsChecked = false;
        EqCurve.ComparingFlat = false;
        SetDirty(false);
        EqMessage.Text = $"Guardado a las {DateTime.Now:HH:mm:ss}";
        return true;
    }

    private void EqSaveAs_Click(object sender, RoutedEventArgs e)
    {
        var name = InputDialog.Ask(this, "Guardar como", "Nombre del preset nuevo", _eqItem is null ? "" : $"{_eqItem} (mío)",
            _host.ValidateNewPresetName);
        if (name is null) return;
        var error = _host.SaveUsePreset(name, CurrentPreset());
        if (error is not null)
        {
            EqMessage.Text = error;
            return;
        }
        SetDirty(false); // lo editado quedó en el preset nuevo; el original no cambia
        _eqItem = null;
        LoadEqualizer(name.Trim());
    }

    private void EqNew_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmLeaveEq()) return;
        var name = InputDialog.Ask(this, "Nuevo preset", "Nombre del preset", "Mi preset", _host.ValidateNewPresetName);
        if (name is null) return;
        var error = _host.SaveUsePreset(name, new ParametricPreset(0, [], comments: ["Preset propio"]));
        if (error is not null)
        {
            EqMessage.Text = error;
            return;
        }
        _eqItem = null;
        LoadEqualizer(name.Trim());
    }

    private void EqImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Preset de EQ (*.txt)|*.txt", Title = "Importar preset (Equalizer APO o AutoEq)" };
        if (dialog.ShowDialog(this) != true) return;
        ParametricPreset imported;
        try
        {
            imported = ParametricPreset.Parse(File.ReadAllText(dialog.FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EqMessage.Text = $"No se pudo leer: {ex.Message}";
            return;
        }
        if (imported.Filters.Count == 0)
        {
            EqMessage.Text = "Ese archivo no tiene bandas de EQ que EqDual entienda (líneas «Filter: ON PK Fc …»).";
            return;
        }
        if (!ConfirmLeaveEq()) return;
        // Nombre del archivo; si ya existe, se numera
        var baseName = Path.GetFileNameWithoutExtension(dialog.FileName).Trim();
        var name = baseName;
        for (var n = 2; _host.ValidateNewPresetName(name) is not null && n < 100; n++) name = $"{baseName} ({n})";
        if (_host.ValidateNewPresetName(name) is { } invalid)
        {
            EqMessage.Text = invalid;
            return;
        }
        // Un preset de uso va encima de la corrección: el preamp del archivo no se usa (EqDual lo calcula)
        var error = _host.SaveUsePreset(name, new ParametricPreset(0, imported.Filters, comments: [$"Importado de {Path.GetFileName(dialog.FileName)}"]));
        if (error is not null)
        {
            EqMessage.Text = error;
            return;
        }
        _eqItem = null;
        LoadEqualizer(name);
    }

    private void DeletePreset(string name)
    {
        var rules = _host.RulesUsing(name);
        var detail = rules > 0 ? $" Lo usan {rules} regla(s): pasarán al preset por defecto." : "";
        if (MessageBox.Show(this, $"¿Borrar el preset «{name}»?{detail}", "Borrar preset",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (name == _eqItem)
        {
            EndPreview();
            SetDirty(false);
            _eqItem = null;
        }
        if (_host.DeleteUsePreset(name) is { } error) EqMessage.Text = error;
        LoadEqualizer();
    }
}
