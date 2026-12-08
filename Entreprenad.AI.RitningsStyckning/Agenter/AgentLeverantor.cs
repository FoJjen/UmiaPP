using Entreprenad.AI.RitningsStyckning.Modeller;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Entreprenad.AI.RitningsStyckning.Agenter;

/// <summary>
/// Det som skiljer leverantörerna åt: hur en agent skapas och hur ritningsbilder analyseras.
/// Regelmotor, PDF-läsning och agenternas verktyg är desamma oavsett leverantör.
/// </summary>
public interface IAgentLeverantor
{
    /// <summary>Kontrollerar att leverantören går att använda, t.ex. att användaren är inloggad.</summary>
    Task KontrolleraAsync(CancellationToken cancellationToken);

    /// <summary>Skapar en agent med givna instruktioner och C#-verktyg.</summary>
    AIAgent SkapaAgent(string namn, string beskrivning, string instruktioner, IList<AITool> verktyg);

    /// <summary>Analyserar ritningsbilder och returnerar en rå styckningslista.</summary>
    /// <param name="meddelanden">Systemprompt och ett användarmeddelande med text och bilder.</param>
    /// <param name="cancellationToken">Avbrottstoken.</param>
    Task<StyckningsListaResultat> AnalyseraBilderAsync(IList<ChatMessage> meddelanden, CancellationToken cancellationToken);
}

/// <summary>Leverantör för OpenAI-kompatibla tjänster (OpenAI, Azure OpenAI, Azure AI Foundry) via <see cref="IChatClient"/>.</summary>
public sealed class ChatClientAgentLeverantor : IAgentLeverantor
{
    private readonly Func<IChatClient> _regelKlientFabrik;
    private readonly Func<IChatClient> _visionKlientFabrik;

    /// <summary>Skapar leverantören.</summary>
    /// <param name="regelKlientFabrik">Hämtar klienten som driver agenterna.</param>
    /// <param name="visionKlientFabrik">Hämtar klienten för bildanalys.</param>
    public ChatClientAgentLeverantor(Func<IChatClient> regelKlientFabrik, Func<IChatClient> visionKlientFabrik)
    {
        _regelKlientFabrik = regelKlientFabrik;
        _visionKlientFabrik = visionKlientFabrik;
    }

    /// <inheritdoc />
    public Task KontrolleraAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public AIAgent SkapaAgent(string namn, string beskrivning, string instruktioner, IList<AITool> verktyg) =>
        _regelKlientFabrik().AsAIAgent(instructions: instruktioner, name: namn, description: beskrivning, tools: verktyg);

    /// <inheritdoc />
    public Task<StyckningsListaResultat> AnalyseraBilderAsync(IList<ChatMessage> meddelanden, CancellationToken cancellationToken) =>
        AnalyseraMedKlientAsync(_visionKlientFabrik(), meddelanden, cancellationToken);

    /// <summary>Bildanalys med strukturerad utdata (Structured Outputs).</summary>
    internal static async Task<StyckningsListaResultat> AnalyseraMedKlientAsync(
        IChatClient klient,
        IList<ChatMessage> meddelanden,
        CancellationToken cancellationToken)
    {
        var svar = await klient.GetResponseAsync<StyckningsListaResultat>(meddelanden, cancellationToken: cancellationToken);
        if (!svar.TryGetResult(out var resultat) || resultat is null)
            throw new InvalidOperationException("Bildanalysen gav inget tolkningsbart svar.");
        return resultat;
    }
}
