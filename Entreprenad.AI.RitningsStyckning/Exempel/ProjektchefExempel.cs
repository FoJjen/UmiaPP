using Entreprenad.AI.RitningsStyckning.Agenter;
using Entreprenad.AI.RitningsStyckning.Konfiguration;
using Entreprenad.AI.RitningsStyckning.Modeller;
using Microsoft.Extensions.DependencyInjection;

namespace Entreprenad.AI.RitningsStyckning.Exempel;

/// <summary>
/// Visar hur huvudprogrammet registrerar modulen och anropar ProjektchefAgent
/// med en PDF-fil och en regelprompt.
/// </summary>
public static class ProjektchefExempel
{
    /// <summary>Kör ett uppdrag och returnerar svaret till UI:t.</summary>
    /// <param name="pdfSokvag">Sökväg till ritningen.</param>
    /// <param name="apiNyckel">API-nyckel, t.ex. från appens inställningar.</param>
    /// <param name="cancellationToken">Avbrottstoken.</param>
    public static async Task<StyckningsSvar> KorAsync(string pdfSokvag, string apiNyckel, CancellationToken cancellationToken = default)
    {
        var services = new ServiceCollection();
        services.AddEntreprenadAiModule(options =>
        {
            options.ApiNyckel = apiNyckel;
            options.RegelModell = "gpt-4o-mini";
            options.VisionModell = "gpt-4o";
        });
        // Med appsettings.json: services.AddEntreprenadAiModule(configuration);

        await using var provider = services.BuildServiceProvider();
        var orkestrerare = provider.GetRequiredService<EntreprenadAgentOrchestrator>();

        var svar = await orkestrerare.KorProjektchefAsync(
            new StyckningsUppdrag
            {
                PdfSokvag = pdfSokvag,
                Sidnummer = 1,
                Instruktioner = "Alla stick över 315 ska utföras med sadelavstick och under ska det vara T-rör. Räkna 12 % spill."
            },
            cancellationToken);

        // svar.Sammanfattning visas som text, svar.Resultat.MaterialRader binds till en tabell
        // och svar.Resultat.OsakraAvlasningar samt svar.Regelavvikelser visas för manuell kontroll.
        return svar;
    }
}
