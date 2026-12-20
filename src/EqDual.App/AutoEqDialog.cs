using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EqDual.Core;
using EqDual.Core.Presets;

namespace EqDual.App;

/// <summary>
/// Buscar la corrección de un audífono en AutoEq y agregarla como variante. Busca mientras se escribe; la lista
/// completa se descarga la primera vez (después queda guardada).
/// </summary>
internal sealed class AutoEqDialog : Window
{
    private readonly AppHost _host;
    private readonly string _headphone;
    private readonly TextBox _query;
    private readonly ListBox _results;
    private readonly TextBlock _status;
    private readonly TextBox _variantName;
    private readonly Button _use;
    private readonly DispatcherTimer _debounce;
    private CancellationTokenSource? _searching;
    private CancellationTokenSource? _downloading; // aparte: escribir en la búsqueda no debe cancelar la descarga
    private bool _nameEdited;

    private AutoEqDialog(MainWindow owner, AppHost host, string headphone)
    {
        _host = host;
        _headphone = headphone;
        Owner = owner;
        Title = $"Buscar en AutoEq · {headphone}";
        Width = 520;
        Height = 560;
        MinWidth = 420;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "EqBgBrush");
        SetResourceReference(ForegroundProperty, "EqTextBrush");
        Resources.MergedDictionaries.Add(owner.Resources);

        _query = new TextBox { Text = headphone };
        _query.TextChanged += (_, _) =>
        {
            _debounce!.Stop();
            _debounce.Start();
        };
        _results = new ListBox { Margin = new Thickness(0, 10, 0, 0), BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
        _results.ItemTemplate = ResultTemplate();
        _results.SelectionChanged += (_, _) => OnSelected();
        _results.MouseDoubleClick += (_, _) => Use();
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        _status.SetResourceReference(ForegroundProperty, "EqTextDimBrush");
        _variantName = new TextBox { Margin = new Thickness(0, 4, 0, 0) };
        _variantName.TextChanged += (_, _) => _nameEdited = _variantName.IsKeyboardFocused || _nameEdited;
        _use = new Button { Content = "Agregar variante", IsDefault = true, IsEnabled = false, MinWidth = 140 };
        _use.SetResourceReference(StyleProperty, "AccentButtonStyle");
        _use.Click += (_, _) => Use();
        var cancel = new Button { Content = "Cerrar", IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = "Modelo del audífono" });
        top.Children.Add(_query);
        top.Children.Add(_status);
        var bottom = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        bottom.Children.Add(new TextBlock { Text = "Nombre de la variante" });
        bottom.Children.Add(_variantName);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_use);
        buttons.Children.Add(cancel);
        bottom.Children.Add(buttons);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(_results);
        Content = root;

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await SearchAsync();
        };
        Loaded += async (_, _) =>
        {
            _query.Focus();
            _query.SelectAll();
            _debounce.Stop(); // el texto inicial ya disparó el temporizador
            await SearchAsync();
        };
        Closed += (_, _) =>
        {
            _debounce.Stop();
            _searching?.Cancel();
            _downloading?.Cancel();
            _host.ReleaseAutoEqIndex();
        };
        SourceInitialized += (_, _) => UiTheme.ApplyTitleBar(this, owner.Appearance);
    }

    private static DataTemplate ResultTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(MarginProperty, new Thickness(4, 4, 4, 4));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(AutoEqEntry.Name)));
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        var source = new FrameworkElementFactory(typeof(TextBlock));
        source.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(AutoEqEntry.SourceLabel)) { StringFormat = "Medido por {0}" });
        source.SetValue(TextBlock.FontSizeProperty, 12.0);
        source.SetResourceReference(TextBlock.ForegroundProperty, "EqTextDimBrush");
        panel.AppendChild(name);
        panel.AppendChild(source);
        return new DataTemplate { VisualTree = panel };
    }

    private async Task SearchAsync()
    {
        _searching?.Cancel();
        var cts = _searching = new CancellationTokenSource();
        var query = _query.Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            _results.ItemsSource = null;
            _status.Text = "Escribe la marca y el modelo, por ejemplo «Truthear Gate».";
            return;
        }
        _status.Text = "Buscando…";
        try
        {
            var (results, error) = await _host.SearchAutoEqAsync(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            _results.ItemsSource = results;
            _status.Text = error ?? (results.Count == 0
                ? "No hay resultados: prueba con menos palabras o solo el modelo."
                : $"{results.Count}{(results.Count == 50 ? "+" : "")} resultados. Si hay varias mediciones, oratory1990 y crinacle suelen ser las más fiables.");
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnSelected()
    {
        _use.IsEnabled = _results.SelectedItem is AutoEqEntry;
        if (_results.SelectedItem is AutoEqEntry e && !_nameEdited) _variantName.Text = $"AutoEq ({e.Source})";
    }

    private async void Use()
    {
        if (_results.SelectedItem is not AutoEqEntry entry || !_use.IsEnabled) return;
        if (_host.ValidateVariantName(_headphone, _variantName.Text) is { } invalid)
        {
            _status.Text = invalid;
            return;
        }
        _use.IsEnabled = false;
        _query.IsEnabled = false;
        _results.IsEnabled = false;
        _debounce.Stop();
        _searching?.Cancel();
        _status.Text = $"Descargando la corrección de {entry.Name}…";
        var cts = _downloading = new CancellationTokenSource();
        try
        {
            var error = await _host.AddAutoEqVariantAsync(_headphone, entry, _variantName.Text, cts.Token);
            if (error is null)
            {
                DialogResult = true;
                return;
            }
            _status.Text = error;
        }
        catch (OperationCanceledException)
        {
            return; // solo al cerrar la ventana
        }
        _use.IsEnabled = true;
        _query.IsEnabled = true;
        _results.IsEnabled = true;
    }

    /// <summary>Abre la búsqueda; devuelve si se agregó una variante.</summary>
    public static bool Show(MainWindow owner, AppHost host, string headphone) =>
        new AutoEqDialog(owner, host, headphone).ShowDialog() == true;
}
