using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Entreprenad.AI.RitningsStyckning.Agenter;
using Entreprenad.AI.RitningsStyckning.Konfiguration;
using Entreprenad.AI.RitningsStyckning.Modeller;
using Microsoft.Extensions.DependencyInjection;
using UmiaPP.Services;

namespace UmiaPP.ViewModels;

public enum DrawingAiLoginMode
{
    Windows,
    ApiKey,
    Copilot
}

public partial class DrawingAiTabViewModel : ObservableObject
{
    private readonly IDialogService _dialogService;
    private readonly ILocalizationService _settingsService;
    private (string Rule, string Vision) _openAiModels;
    private (string Rule, string Vision) _copilotModels;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private string _pdfPath = string.Empty;

    [ObservableProperty]
    private int _pageNumber = 1;

    [ObservableProperty]
    private string _instructions = string.Empty;

    [ObservableProperty]
    private bool _useImageAnalysis;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseWindowsLogin), nameof(UseApiKey), nameof(UseGitHubCopilot), nameof(UseOpenAiCompatible))]
    private DrawingAiLoginMode _mode;

    [ObservableProperty]
    private string _endpoint = string.Empty;

    [ObservableProperty]
    private string _ruleModel = string.Empty;

    [ObservableProperty]
    private string _visionModel = string.Empty;

    [ObservableProperty]
    private bool _hasStoredApiKey;

    [ObservableProperty]
    private bool _hasStoredGitHubToken;

    [ObservableProperty]
    private string _copilotStatus = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _status = "Välj en PDF-ritning eller IFC-modell och klicka på Stycka ritning.";

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _readMethod = string.Empty;

    public bool UseWindowsLogin
    {
        get => Mode == DrawingAiLoginMode.Windows;
        set { if (value) Mode = DrawingAiLoginMode.Windows; }
    }

    public bool UseApiKey
    {
        get => Mode == DrawingAiLoginMode.ApiKey;
        set { if (value) Mode = DrawingAiLoginMode.ApiKey; }
    }

    public bool UseGitHubCopilot
    {
        get => Mode == DrawingAiLoginMode.Copilot;
        set { if (value) Mode = DrawingAiLoginMode.Copilot; }
    }

    public bool UseOpenAiCompatible => Mode != DrawingAiLoginMode.Copilot;

    /// <summary>Ny API-nyckel från lösenordsfältet. Tom betyder att den sparade nyckeln behålls.</summary>
    public string NewApiKey { get; set; } = string.Empty;

    /// <summary>Ny GitHub-token från lösenordsfältet. Tom betyder att den sparade behålls.</summary>
    public string NewGitHubToken { get; set; } = string.Empty;

    // Copilot och OpenAI-kompatibla tjänster har olika modellnamn, så fälten byter innehåll med valet.
    partial void OnModeChanged(DrawingAiLoginMode oldValue, DrawingAiLoginMode newValue)
    {
        var wasCopilot = oldValue == DrawingAiLoginMode.Copilot;
        if (wasCopilot == (newValue == DrawingAiLoginMode.Copilot))
            return;
        if (wasCopilot)
        {
            _copilotModels = (RuleModel, VisionModel);
            (RuleModel, VisionModel) = _openAiModels;
        }
        else
        {
            _openAiModels = (RuleModel, VisionModel);
            (RuleModel, VisionModel) = _copilotModels;
        }
    }

    public ObservableCollection<MaterialRad> Rows { get; } = [];
    public ObservableCollection<string> Remarks { get; } = [];

    /// <summary>PDF-ritningar som en IFC-modell kontrolleras mot och delas upp på.</summary>
    public ObservableCollection<string> ControlDrawings { get; } = [];

    /// <summary>Lägger till en styckningslista under Inköp: listnamn, källfil och rader. Sätts av projektvyn.</summary>
    public Func<string, string, IReadOnlyList<MaterialRad>, Task<bool>>? PurchaseImporter { get; set; }

    private string _lastListName = string.Empty;
    private string _lastSource = string.Empty;

    public DrawingAiTabViewModel(IDialogService dialogService, ILocalizationService settingsService)
    {
        _dialogService = dialogService;
        _settingsService = settingsService;

        var settings = _settingsService.LoadSettings().DrawingAi ?? new DrawingAiSettings();
        _mode = settings.UseGitHubCopilot ? DrawingAiLoginMode.Copilot
            : settings.UseWindowsLogin ? DrawingAiLoginMode.Windows
            : DrawingAiLoginMode.ApiKey;
        _endpoint = settings.Endpoint;
        _openAiModels = (settings.RuleModel, settings.VisionModel);
        _copilotModels = (settings.CopilotRuleModel, settings.CopilotVisionModel);
        (_ruleModel, _visionModel) = _mode == DrawingAiLoginMode.Copilot ? _copilotModels : _openAiModels;
        _hasStoredApiKey = !string.IsNullOrEmpty(settings.ProtectedApiKey);
        _hasStoredGitHubToken = !string.IsNullOrEmpty(settings.ProtectedGitHubToken);
    }

    [RelayCommand]
    private void BrowsePdf()
    {
        var path = _dialogService.OpenFileDialog(
            "Ritningar (*.pdf;*.ifc)|*.pdf;*.ifc|PDF-ritningar (*.pdf)|*.pdf|IFC-modeller (*.ifc)|*.ifc",
            "Välj ritning");
        if (!string.IsNullOrEmpty(path))
            PdfPath = path;
    }

    [RelayCommand]
    private void AddControlDrawing()
    {
        var path = _dialogService.OpenFileDialog("PDF-ritningar (*.pdf)|*.pdf", "Lägg till ritning för kontroll");
        if (!string.IsNullOrEmpty(path) && !ControlDrawings.Contains(path, StringComparer.OrdinalIgnoreCase))
            ControlDrawings.Add(path);
    }

    [RelayCommand]
    private void ClearControlDrawings() => ControlDrawings.Clear();

    [RelayCommand]
    private void SaveConnection()
    {
        SaveSettings();
        Status = "Anslutningen är sparad.";
    }

    [RelayCommand]
    private async Task CheckCopilotLoginAsync()
    {
        var settings = SaveSettings();
        CopilotStatus = "Kontrollerar inloggningen…";
        try
        {
            var status = await Task.Run(async () =>
            {
                var services = new ServiceCollection();
                services.AddEntreprenadAiModule(options => Configure(options, settings));
                await using var provider = services.BuildServiceProvider();
                return await ((GitHubCopilotAgentLeverantor)provider.GetRequiredService<IAgentLeverantor>()).HamtaInloggningsstatusAsync();
            });
            CopilotStatus = status.Inloggad
                ? (string.IsNullOrWhiteSpace(status.Anvandare) ? "Inloggad." : $"Inloggad som {status.Anvandare}.") +
                  (status.Modeller.Count > 0 ? $" Tillgängliga modeller: {string.Join(", ", status.Modeller)}" : " Inga modeller är tillgängliga för kontot.")
                : "Inte inloggad. " + (string.IsNullOrWhiteSpace(status.Meddelande) || status.Meddelande == "Not authenticated"
                    ? "Ange en GitHub-token med behörigheten Copilot Requests, eller logga in med Copilot CLI."
                    : status.Meddelande);
        }
        catch (Exception ex)
        {
            CopilotStatus = $"Kontrollen misslyckades: {ex.Message}";
        }
    }

    private static void Configure(EntreprenadAiOptions options, DrawingAiSettings settings)
    {
        options.Leverantor = settings.UseGitHubCopilot ? AiLeverantor.GitHubCopilot : AiLeverantor.OpenAiKompatibel;
        options.GitHubToken = Unprotect(settings.ProtectedGitHubToken);
        options.AnvandWindowsInloggning = settings.UseWindowsLogin;
        options.Endpoint = string.IsNullOrWhiteSpace(settings.Endpoint) ? null : settings.Endpoint.Trim();
        options.ApiNyckel = Unprotect(settings.ProtectedApiKey);
        options.RegelModell = (settings.UseGitHubCopilot ? settings.CopilotRuleModel : settings.RuleModel).Trim();
        options.VisionModell = (settings.UseGitHubCopilot ? settings.CopilotVisionModel : settings.VisionModel).Trim();
    }

    private bool CanRun() => !string.IsNullOrWhiteSpace(PdfPath);

    [RelayCommand(CanExecute = nameof(CanRun), IncludeCancelCommand = true)]
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(PdfPath))
        {
            _dialogService.ShowError("Ritningsfilen hittades inte.", "Ritningsstyckning");
            return;
        }
        if (PageNumber < 1)
        {
            _dialogService.ShowError("Sidnumret måste vara 1 eller större.", "Ritningsstyckning");
            return;
        }

        var settings = SaveSettings();
        IsBusy = true;
        Status = "Läser ritningen och tar fram styckningslistan…";
        try
        {
            var uppdrag = new StyckningsUppdrag
            {
                PdfSokvag = PdfPath,
                Sidnummer = PageNumber,
                Instruktioner = Instructions,
                AnvandBildanalys = UseImageAnalysis,
                KontrollRitningar = ControlDrawings.ToList()
            };
            var svar = await Task.Run(async () =>
            {
                var services = new ServiceCollection();
                services.AddEntreprenadAiModule(options => Configure(options, settings));
                await using var provider = services.BuildServiceProvider();
                return await provider.GetRequiredService<EntreprenadAgentOrchestrator>().KorProjektchefAsync(uppdrag, cancellationToken);
            }, cancellationToken);

            Summary = svar.Sammanfattning;
            ReadMethod = $"Ritning: {(string.IsNullOrWhiteSpace(svar.Resultat.Ritningsnummer) ? "–" : svar.Resultat.Ritningsnummer)}   " +
                         $"Skala: {(string.IsNullOrWhiteSpace(svar.Resultat.Skala) ? "–" : svar.Resultat.Skala)}   " +
                         $"Avläsning: {svar.Resultat.Avlasningsmetod switch { Avlasningsmetod.Vektor => "Vektor", Avlasningsmetod.Ifc => "IFC-modell", _ => "Bildanalys" }}" +
                         (string.IsNullOrEmpty(svar.Avlasningsinfo) ? string.Empty : $"   {svar.Avlasningsinfo}");
            Rows.Clear();
            foreach (var rad in svar.Resultat.MaterialRader)
                Rows.Add(rad);
            _lastListName = svar.Resultat.Ritningsnummer;
            _lastSource = Path.GetFileName(uppdrag.PdfSokvag);
            AddToPurchaseCommand.NotifyCanExecuteChanged();
            Remarks.Clear();
            foreach (var avvikelse in svar.Regelavvikelser)
                Remarks.Add($"Regelavvikelse: {avvikelse}");
            foreach (var osaker in svar.Resultat.OsakraAvlasningar)
                Remarks.Add(osaker);
            Status = $"{Rows.Count} materialrader, {Remarks.Count} punkter att kontrollera manuellt.";
        }
        catch (OperationCanceledException)
        {
            Status = "Styckningen avbröts.";
        }
        catch (Exception ex)
        {
            Status = "Styckningen misslyckades.";
            _dialogService.ShowError($"Ritningen kunde inte styckas: {ex.Message}", "Ritningsstyckning");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanAddToPurchase() => Rows.Count > 0;

    [RelayCommand(CanExecute = nameof(CanAddToPurchase))]
    private async Task AddToPurchaseAsync()
    {
        if (PurchaseImporter == null)
        {
            _dialogService.ShowError("Kopplingen till Inköp saknas.", "Ritningsstyckning");
            return;
        }

        // En lista per ritning, så att materialet kan avropas ritningsvis. Rader utan ritning följer källans namn.
        var lists = Rows.GroupBy(rad => string.IsNullOrWhiteSpace(rad.Ritning) ? _lastListName : rad.Ritning.Trim()).ToList();
        var added = 0;
        foreach (var list in lists)
        {
            if (!await PurchaseImporter(list.Key, _lastSource, list.ToList()))
                break;
            added++;
        }

        if (added > 0)
            Status = added == lists.Count
                ? $"Styckningslistan är tillagd under Inköp: {added} {(added == 1 ? "lista" : "listor")}, {Rows.Count} materialrader."
                : $"{added} av {lists.Count} listor lades till under Inköp.";
    }

    private DrawingAiSettings SaveSettings()
    {
        var all = _settingsService.LoadSettings();
        var settings = all.DrawingAi ??= new DrawingAiSettings();
        if (UseGitHubCopilot)
            _copilotModels = (RuleModel ?? string.Empty, VisionModel ?? string.Empty);
        else
            _openAiModels = (RuleModel ?? string.Empty, VisionModel ?? string.Empty);
        settings.UseWindowsLogin = UseWindowsLogin;
        settings.UseGitHubCopilot = UseGitHubCopilot;
        settings.Endpoint = Endpoint ?? string.Empty;
        (settings.RuleModel, settings.VisionModel) = _openAiModels;
        (settings.CopilotRuleModel, settings.CopilotVisionModel) = _copilotModels;
        if (!string.IsNullOrEmpty(NewApiKey))
            settings.ProtectedApiKey = Protect(NewApiKey);
        if (!string.IsNullOrEmpty(NewGitHubToken))
            settings.ProtectedGitHubToken = Protect(NewGitHubToken);
        _settingsService.SaveSettings(all);
        HasStoredGitHubToken = !string.IsNullOrEmpty(settings.ProtectedGitHubToken);
        HasStoredApiKey = !string.IsNullOrEmpty(settings.ProtectedApiKey);
        return settings;
    }

    // API-nyckeln krypteras med Windows DPAPI för den inloggade användaren och sparas aldrig i klartext.
    private static string Protect(string value) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

    private static string Unprotect(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            throw new InvalidOperationException("Den sparade nyckeln eller token kunde inte läsas. Ange den på nytt.", ex);
        }
    }
}
