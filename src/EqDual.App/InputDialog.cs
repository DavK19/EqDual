using System.Windows;
using System.Windows.Controls;

namespace EqDual.App;

/// <summary>Diálogo simple para pedir un texto (nombre de un preset), con validación antes de aceptar.</summary>
internal sealed class InputDialog : Window
{
    private readonly TextBox _box;
    private readonly TextBlock _error;
    private readonly Func<string, string?> _validate;

    private InputDialog(MainWindow owner, string title, string label, string initial, Func<string, string?> validate)
    {
        _validate = validate;
        Owner = owner;
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "EqBgBrush");
        SetResourceReference(ForegroundProperty, "EqTextBrush");
        Resources.MergedDictionaries.Add(owner.Resources); // mismos colores y estilos que la ventana

        _box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 0) };
        _error = new TextBlock { Foreground = System.Windows.Media.Brushes.Orange, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        var ok = new Button { Content = "Aceptar", IsDefault = true, MinWidth = 90 };
        ok.SetResourceReference(StyleProperty, "AccentButtonStyle");
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Cancelar", IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(_box);
        panel.Children.Add(_error);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) =>
        {
            _box.Focus();
            _box.SelectAll();
        };
        SourceInitialized += (_, _) => UiTheme.ApplyTitleBar(this, owner.Appearance);
    }

    private void Accept()
    {
        if (_validate(_box.Text) is { } error)
        {
            _error.Text = error;
            return;
        }
        DialogResult = true;
    }

    /// <summary>Pide un texto; devuelve <c>null</c> si se cancela.</summary>
    public static string? Ask(MainWindow owner, string title, string label, string initial, Func<string, string?> validate)
    {
        var dialog = new InputDialog(owner, title, label, initial, validate);
        return dialog.ShowDialog() == true ? dialog._box.Text.Trim() : null;
    }
}
