using System.Windows;
using System.Windows.Controls;

namespace UmiaPP.Views;

/// <summary>Asks which purchase category each unrecognized article belongs to.</summary>
public sealed class PurchaseCategoryDialog : Window
{
    private readonly List<(string Article, ComboBox Box)> _rows = [];
    private readonly Dictionary<string, string> _selections = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Selections => _selections;

    public PurchaseCategoryDialog(IReadOnlyList<string> articles, IReadOnlyList<string> categories)
    {
        Title = "Välj kategori";
        Width = 600;
        MinWidth = 440;
        MaxHeight = 640;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new DockPanel { Margin = new Thickness(16) };
        var explanation = new TextBlock
        {
            Text = "Följande artiklar kunde inte placeras i en kategori automatiskt. " +
                "Välj en kategori i listan eller skriv en egen. Valen sparas och används nästa gång samma artikel läggs till.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        DockPanel.SetDock(explanation, Dock.Top);
        panel.Children.Add(explanation);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var ok = new Button { Content = "Lägg till", MinWidth = 100, IsDefault = true };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        ok.Click += Ok_Click;
        var cancel = new Button { Content = "Avbryt", MinWidth = 90, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.SetResourceReference(StyleProperty, "SecondaryButton");
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        foreach (var article in articles)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = grid.RowDefinitions.Count - 1;
            var label = new TextBlock
            {
                Text = article,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 4, 12, 4)
            };
            var box = new ComboBox
            {
                ItemsSource = categories,
                IsEditable = true,
                Margin = new Thickness(0, 4, 0, 4)
            };
            Grid.SetRow(label, row);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            grid.Children.Add(label);
            grid.Children.Add(box);
            _rows.Add((article, box));
        }

        panel.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = panel;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        _selections.Clear();
        foreach (var (article, box) in _rows)
        {
            var category = box.Text?.Trim();
            if (string.IsNullOrEmpty(category))
            {
                MessageBox.Show(this, $"Välj en kategori för \"{article}\".", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                box.Focus();
                return;
            }

            _selections[article] = category;
        }

        DialogResult = true;
    }
}
