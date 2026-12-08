using System.Text.Json;
using Entreprenad.AI.RitningsStyckning.Konfiguration;
using Entreprenad.AI.RitningsStyckning.Modeller;
using GitHub.Copilot;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.GitHub.Copilot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Entreprenad.AI.RitningsStyckning.Agenter;

/// <summary>Inloggningsstatus hos GitHub Copilot.</summary>
/// <param name="Inloggad">Sant när ett konto med Copilot är inloggat.</param>
/// <param name="Anvandare">GitHub-användarnamn.</param>
/// <param name="Meddelande">Statusmeddelande från Copilot.</param>
/// <param name="Modeller">Modell-ID:n som kontot har tillgång till. Tom om listan inte kunde hämtas.</param>
public sealed record CopilotInloggningsstatus(bool Inloggad, string? Anvandare, string? Meddelande, IReadOnlyList<string> Modeller);

/// <summary>
/// Leverantör som kör agenterna genom GitHub Copilot med användarens Copilot-licens.
/// Copilot-körmiljön följer med i bygget och startas som en lokal process.
/// </summary>
/// <remarks>
/// Copilot är i grunden en kodagent med egna verktyg för filer och kommandon. Här begränsas varje
/// session till enbart modulens egna verktyg, så agenten kan varken läsa filer eller köra kommandon.
/// </remarks>
public sealed class GitHubCopilotAgentLeverantor : IAgentLeverantor, IAsyncDisposable
{
    private readonly EntreprenadAiOptions _options;
    private readonly List<IAsyncDisposable> _agenter = [];
    private readonly SemaphoreSlim _startLas = new(1, 1);
    private CopilotClient? _klient;
    private string? _arbetsmapp;
    private bool _startad;

    /// <summary>Skapar leverantören.</summary>
    public GitHubCopilotAgentLeverantor(IOptions<EntreprenadAiOptions> options) => _options = options.Value;

    /// <summary>Startar Copilot och hämtar inloggningsstatus och tillgängliga modeller.</summary>
    public async Task<CopilotInloggningsstatus> HamtaInloggningsstatusAsync(CancellationToken cancellationToken = default)
    {
        var klient = await StartaAsync(cancellationToken);
        var status = await klient.GetAuthStatusAsync(cancellationToken);
        if (!status.IsAuthenticated)
            return new CopilotInloggningsstatus(false, status.Login, status.StatusMessage, []);

        // Statusen säger bara att en token eller inloggning finns. Att Copilot godkänner den
        // visar sig först vid ett riktigt anrop, så modellistan hämtas som kontroll.
        try
        {
            var modeller = (await klient.ListModelsAsync(cancellationToken)).Select(modell => modell.Id).ToList();
            return new CopilotInloggningsstatus(true, status.Login, status.StatusMessage, modeller);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new CopilotInloggningsstatus(false, status.Login, $"Copilot godkände inte inloggningen: {ex.Message}", []);
        }
    }

    /// <inheritdoc />
    public async Task KontrolleraAsync(CancellationToken cancellationToken)
    {
        var status = await HamtaInloggningsstatusAsync(cancellationToken);
        if (!status.Inloggad)
            throw new InvalidOperationException(
                "Inte inloggad på GitHub Copilot. Kontrollera att token är en fine-grained token med behörigheten \"Copilot Requests\", " +
                "att den inte har gått ut och att kontot har en Copilot-licens. Alternativt: installera Copilot CLI och logga in med \"copilot login\"." +
                (string.IsNullOrWhiteSpace(status.Meddelande) ? string.Empty : $" ({status.Meddelande})"));
    }

    /// <inheritdoc />
    public AIAgent SkapaAgent(string namn, string beskrivning, string instruktioner, IList<AITool> verktyg) =>
        Skapa(namn, beskrivning, instruktioner, verktyg, _options.RegelModell);

    /// <inheritdoc />
    public async Task<StyckningsListaResultat> AnalyseraBilderAsync(IList<ChatMessage> meddelanden, CancellationToken cancellationToken)
    {
        await KontrolleraAsync(cancellationToken);
        var schema = AIJsonUtilities.CreateJsonSchema(typeof(StyckningsListaResultat)).GetRawText();
        var instruktioner =
            string.Join("\n", meddelanden.Where(m => m.Role == ChatRole.System).Select(m => m.Text)) +
            "\nSvara med enbart ett JSON-objekt enligt detta schema, utan annan text och utan kodblock:\n" + schema;
        var agent = Skapa("BildanalysAgent", "Läser av ritningsbilder.", instruktioner, [], _options.VisionModell);

        var svar = await agent.RunAsync(meddelanden.Where(m => m.Role != ChatRole.System).ToList(), null, null, cancellationToken);
        return TolkaJson(svar.Text);
    }

    /// <summary>Tolkar modellens textsvar som en styckningslista. Copilot har inget stöd för tvingad strukturerad utdata.</summary>
    public static StyckningsListaResultat TolkaJson(string? text)
    {
        var start = text?.IndexOf('{') ?? -1;
        var slut = text?.LastIndexOf('}') ?? -1;
        if (start >= 0 && slut > start)
        {
            try
            {
                var resultat = JsonSerializer.Deserialize<StyckningsListaResultat>(text!.AsSpan(start, slut - start + 1), AIJsonUtilities.DefaultOptions);
                if (resultat is not null)
                    return resultat;
            }
            catch (JsonException)
            {
            }
        }
        throw new InvalidOperationException("Bildanalysen gav inget tolkningsbart svar.");
    }

    private AIAgent Skapa(string namn, string beskrivning, string instruktioner, IList<AITool> verktyg, string? modell)
    {
        var funktioner = verktyg.OfType<AIFunction>().ToList();
        // En tom lista kan tolkas som "ingen begränsning". Listan hålls därför aldrig tom,
        // så att Copilots inbyggda fil- och kommandoverktyg alltid är avstängda.
        if (funktioner.Count == 0)
            funktioner.Add(AIFunctionFactory.Create(() => "Ingen åtgärd.", "ingen_atgard", "Gör ingenting. Ska inte anropas."));

        var config = new SessionConfig
        {
            SystemMessage = new SystemMessageConfig { Mode = SystemMessageMode.Replace, Content = instruktioner },
            Tools = [.. funktioner],
            AvailableTools = [.. funktioner.Select(funktion => funktion.Name)],
            // Godkänner anrop utan fråga. Det är säkert eftersom bara modulens egna verktyg är tillgängliga.
            OnPermissionRequest = PermissionHandler.ApproveAll
        };
        if (!string.IsNullOrWhiteSpace(modell))
            config.Model = modell;

        var agent = new GitHubCopilotAgent(HamtaKlient(), config, false, null, namn, beskrivning);
        _agenter.Add(agent);
        return agent;
    }

    private CopilotClient HamtaKlient()
    {
        if (_klient is not null)
            return _klient;

        // Tom arbetsmapp så att Copilot inte ser något annat än det som skickas i uppdraget.
        _arbetsmapp = Directory.CreateTempSubdirectory("UmiaPP-copilot-").FullName;
        var klientOptions = new CopilotClientOptions { WorkingDirectory = _arbetsmapp };
        if (!string.IsNullOrWhiteSpace(_options.GitHubToken))
            klientOptions.GitHubToken = _options.GitHubToken;
        return _klient = new CopilotClient(klientOptions);
    }

    private async Task<CopilotClient> StartaAsync(CancellationToken cancellationToken)
    {
        await _startLas.WaitAsync(cancellationToken);
        try
        {
            var klient = HamtaKlient();
            if (!_startad)
            {
                await klient.StartAsync(cancellationToken);
                _startad = true;
            }
            return klient;
        }
        finally
        {
            _startLas.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var agent in _agenter)
            await agent.DisposeAsync();
        _agenter.Clear();
        if (_klient is not null)
            await _klient.DisposeAsync();
        _klient = null;
        if (_arbetsmapp is not null && Directory.Exists(_arbetsmapp))
        {
            try { Directory.Delete(_arbetsmapp, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _startLas.Dispose();
    }
}
