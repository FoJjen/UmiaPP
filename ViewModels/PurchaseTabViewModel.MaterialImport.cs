using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using Entreprenad.AI.RitningsStyckning.Modeller;
using UmiaPP.Models;
using UmiaPP.Services;
using UmiaPP.Views;

namespace UmiaPP.ViewModels;

public partial class PurchaseTabViewModel
{
    private const string DuctCategory = "Kanaler";
    private const string DetailCategory = "Kanal-detaljer";
    private const string ComponentCategory = "Sakvara/Don";
    private const string MaterialImportTitle = "Lägg till i Inköp";

    // Separate from the Bluebeam memory, whose values are source categories rather than list categories.
    private readonly PurchaseCategoryMemory _materialCategoryMemory = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UmiaPP", "purchase-material-category-memory.json"));

    /// <summary>
    /// Adds a take-off list from the drawing take-off tab as a purchase list, using the same
    /// categories and article layout as imported lists. Unrecognized articles are confirmed by the user.
    /// </summary>
    /// <returns>True when the list was saved.</returns>
    public async Task<bool> ImportMaterialListAsync(string listName, string source, IReadOnlyList<MaterialRad> material)
    {
        if (IsListsBusy) return false;
        if (material.Count == 0)
        {
            _dialogService.ShowMessage("Det finns inga materialrader att lägga till.", MaterialImportTitle);
            return false;
        }

        var name = string.IsNullOrWhiteSpace(listName) ? Path.GetFileNameWithoutExtension(source) : listName.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = "Ritningsstyckning";

        IsListsBusy = true;
        try
        {
            var project = Project;
            var matches = Drawings.Where(d => string.Equals(SheetKey(d.DrawingNumber), name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(SheetKey(d.SheetTitle), name, StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
            if (matches.Length > 1) throw new InvalidOperationException($"Flera listor matchar {name}. Byt namn innan listan läggs till.");
            var existing = matches.SingleOrDefault();
            if (existing != null && _unreadableLists.Contains(existing))
                throw new InvalidOperationException($"Kan inte ersätta den oläsbara listan {name}.");

            var mapped = material.Select(MapMaterial).ToList();
            var remembered = LoadMaterialCategoryMemory();
            var choices = new Dictionary<string, string>(StringComparer.Ordinal);
            var unknown = mapped.Where(row => row.Category == null && !remembered.ContainsKey(row.Type))
                .Select(row => row.Type).Distinct(StringComparer.Ordinal).ToList();
            if (unknown.Count > 0)
            {
                var categories = new[] { DuctCategory, DetailCategory, ComponentCategory, "Övrigt" }
                    .Concat(_listRows.Values.SelectMany(rows => rows).Select(row => row.Category))
                    .Where(category => !string.IsNullOrWhiteSpace(category))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var dialog = new PurchaseCategoryDialog(unknown, categories) { Owner = Application.Current?.MainWindow };
                if (dialog.ShowDialog() != true) return false;
                foreach (var selection in dialog.Selections) choices[selection.Key] = selection.Value;
            }

            var imported = new List<PurchaseArticle>();
            foreach (var row in mapped)
            {
                var article = new PurchaseArticle
                {
                    Category = row.Category ?? (choices.TryGetValue(row.Type, out var chosen) ? chosen : remembered[row.Type]),
                    Type = row.Type,
                    Dimension = row.Dimension,
                    Quantity = row.Quantity,
                    Unit = row.Unit
                };
                var same = imported.FirstOrDefault(other => Key(other) == Key(article));
                if (same == null) imported.Add(article);
                else same.Quantity += article.Quantity;
            }

            var oldRows = existing == null ? new List<PurchaseArticle>() : LoadListRows(existing);
            if (existing != null && !_dialogService.Confirm(
                    $"Listan {name} finns redan under Inköp. Vill du ersätta dess importerade rader med styckningslistan?\n\n" +
                    "Manuella rader behålls. Produktkod och Leverantör behålls på artiklar med samma kategori, typ, dimension och enhet.",
                    MaterialImportTitle))
                return false;

            var importedOld = oldRows.Where(row => !row.IsManual).GroupBy(Key).ToDictionary(group => group.Key, group => group.First());
            foreach (var row in imported)
            {
                if (!importedOld.TryGetValue(Key(row), out var old)) continue;
                row.RowId = old.RowId;
                row.ProductCode = old.ProductCode;
                row.Supplier = old.Supplier;
            }
            imported.AddRange(oldRows.Where(row => row.IsManual));

            var drawing = existing ?? new Drawing { ProjectId = project.Id, DrawingNumber = name, SheetTitle = name };
            var saved = Snapshot(drawing, imported);
            saved.PurchaseImportSource = source;
            saved.Date = DateTime.Today;
            await _listSaveLock.WaitAsync();
            try { await _dataService.Projects.SavePurchaseListsAsync(project.Id, [saved]); }
            finally { _listSaveLock.Release(); }

            RememberMaterialCategories(choices);
            if (!ReferenceEquals(project, Project)) return true;
            if (existing != null) { Drawings.Remove(existing); _listRows.Remove(existing); }
            Drawings.Add(saved);
            _listRows[saved] = imported;
            SelectedDrawing = saved;
            ListStatus = $"{name}: {imported.Count} artikelrader tillagda från ritningsstyckningen.";
            return true;
        }
        catch (Exception ex)
        {
            _dialogService.ShowError(ex.Message, MaterialImportTitle);
            return false;
        }
        finally { IsListsBusy = false; }
    }

    /// <summary>Maps a take-off row to the purchase list layout. Category is null when it is not known.</summary>
    private static (string? Category, string Type, string Dimension, double Quantity, string Unit) MapMaterial(MaterialRad row)
    {
        var name = string.IsNullOrWhiteSpace(row.Benamning) ? "Utan benämning" : row.Benamning.Trim();
        var quantity = double.IsFinite(row.Mangd) && row.Mangd > 0 ? row.Mangd : 0;
        var unit = string.IsNullOrWhiteSpace(row.Enhet) ? "st" : row.Enhet.Trim();
        var first = FormatDimension(row.Dimension1);
        var second = FormatDimension(row.Dimension2);

        // "Ø200" or "600x300" for a cross-section, "400-250" for two connection sizes.
        var section = first.Length == 0 ? string.Empty : second.Length == 0 ? $"Ø{first}" : $"{first}x{second}";
        var connections = first.Length == 0 ? string.Empty : second.Length == 0 || second == first ? $"Ø{first}" : $"{first}-{second}";

        (string? Category, string Type, string Dimension) mapped = row.Typ switch
        {
            MaterialTyp.RakKanal => (DuctCategory,
                second.Length == 0 && !name.Contains("flex", StringComparison.OrdinalIgnoreCase) ? "Raka ventilationskanaler" : name,
                section.Length == 0 ? "Ospecificerad dim" : section),
            MaterialTyp.Skarvdetalj => (DuctCategory, name, section),
            MaterialTyp.Avstick => (DetailCategory, name, connections.Length == 0 ? "-" : connections),
            MaterialTyp.Bojd => (DetailCategory, name, section.Length == 0 ? "-" : section),
            MaterialTyp.Komponent => (ComponentCategory, name, first),
            _ when name.StartsWith("Dimensionsförändring", StringComparison.OrdinalIgnoreCase)
                => (DetailCategory, name, connections.Length == 0 ? "-" : connections),
            _ when name.StartsWith("Ändlock", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Påstick", StringComparison.OrdinalIgnoreCase)
                => (DetailCategory, name, section.Length == 0 ? "-" : section),
            _ => (null, name, connections)
        };
        return (mapped.Category, mapped.Type, mapped.Dimension, quantity, unit);
    }

    private static string FormatDimension(double? dimension) =>
        dimension is double value && double.IsFinite(value) && value > 0
            ? value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;

    private Dictionary<string, string> LoadMaterialCategoryMemory()
    {
        try
        {
            return _materialCategoryMemory.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _dialogService.ShowError($"Sparade kategorival kunde inte läsas. Du får välja kategori på nytt.\n{ex.Message}", MaterialImportTitle);
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private void RememberMaterialCategories(IReadOnlyDictionary<string, string> choices)
    {
        try
        {
            _materialCategoryMemory.SaveChoices(choices);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _dialogService.ShowMessage($"Listan sparades, men kategorivalen kunde inte sparas till nästa gång.\n{ex.Message}", MaterialImportTitle);
        }
    }
}
