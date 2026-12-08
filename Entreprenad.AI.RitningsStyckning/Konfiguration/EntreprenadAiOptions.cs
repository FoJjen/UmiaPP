using Entreprenad.AI.RitningsStyckning.Modeller;

namespace Entreprenad.AI.RitningsStyckning.Konfiguration;

/// <summary>
/// Inställningar för modulen. Binds från konfigurationssektionen <see cref="Sektionsnamn"/>
/// eller sätts i kod från appens egna inställningar.
/// </summary>
public sealed class EntreprenadAiOptions
{
    /// <summary>Namn på konfigurationssektionen i appsettings.json.</summary>
    public const string Sektionsnamn = "EntreprenadAi";

    /// <summary>Vilken tjänst som kör modellerna.</summary>
    public AiLeverantor Leverantor { get; set; } = AiLeverantor.OpenAiKompatibel;

    /// <summary>
    /// GitHub-token för <see cref="AiLeverantor.GitHubCopilot"/>. Lämnas tom för att använda
    /// en befintlig inloggning från Copilot CLI eller GitHub CLI på datorn.
    /// </summary>
    public string GitHubToken { get; set; } = string.Empty;

    /// <summary>API-nyckel (egen nyckel/BYOK eller nyckel till Azure AI Foundry).</summary>
    public string ApiNyckel { get; set; } = string.Empty;

    /// <summary>
    /// Loggar in med det arbetskonto som är inloggat i Windows (Microsoft Entra ID) i stället för API-nyckel.
    /// Kräver att <see cref="Endpoint"/> pekar på en Azure OpenAI- eller Azure AI Foundry-resurs där kontot har behörighet.
    /// </summary>
    public bool AnvandWindowsInloggning { get; set; }

    /// <summary>Entra-klientorganisation (tenant) vid Windows-inloggning. Lämnas tom för kontots egen.</summary>
    public string? TenantId { get; set; }

    /// <summary>
    /// OpenAI-kompatibel endpoint. Lämnas tom för OpenAI. För Azure AI Foundry anges
    /// resursens v1-adress, t.ex. https://min-resurs.openai.azure.com/openai/v1/.
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>Snabb och billig modell för regelhantering och agenternas resonemang.</summary>
    public string RegelModell { get; set; } = "gpt-4o-mini";

    /// <summary>Modell med bildstöd för analys av skannade ritningar.</summary>
    public string VisionModell { get; set; } = "gpt-4o";

    /// <summary>Regler som används när uppdraget inte anger egna.</summary>
    public StyckningsRegler StandardRegler { get; set; } = new();

    /// <summary>Minsta antal tecken sökbar text för att sidan ska läsas som vektor-PDF.</summary>
    public int MinstaAntalTeckenForVektor { get; set; } = 50;

    /// <summary>Upplösning vid rendering av skannade sidor.</summary>
    public int RenderDpi { get; set; } = 250;

    /// <summary>Största sida i pixlar innan bilden delas upp i delbilder.</summary>
    public int MaxBildsidaPx { get; set; } = 2500;

    /// <summary>Överlapp mellan delbilder som andel av delbildens sida.</summary>
    public double DelbildsOverlapp { get; set; } = 0.15;

    /// <summary>Högsta antal textelement som skickas till agenten från en vektorsida.</summary>
    public int MaxTextElementTillAgent { get; set; } = 1500;
}

/// <summary>Tjänst som kör modellerna.</summary>
public enum AiLeverantor
{
    /// <summary>OpenAI, Azure OpenAI eller Azure AI Foundry, med API-nyckel eller Windows-inloggning.</summary>
    OpenAiKompatibel,

    /// <summary>GitHub Copilot med användarens Copilot-licens. För modellnamn gäller Copilots modell-ID:n; tomt ger standardmodellen.</summary>
    GitHubCopilot
}

/// <summary>Nycklar för modulens två chattklienter i DI-containern.</summary>
public static class EntreprenadAiNycklar
{
    /// <summary>Klient för regelhantering och agenter.</summary>
    public const string Regel = "EntreprenadAi.Regel";

    /// <summary>Klient för bildanalys.</summary>
    public const string Vision = "EntreprenadAi.Vision";
}
