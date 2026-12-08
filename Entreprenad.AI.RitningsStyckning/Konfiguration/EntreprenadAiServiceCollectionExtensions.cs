using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using Azure.Identity;
using Azure.Identity.Broker;
using Entreprenad.AI.RitningsStyckning.Agenter;
using Entreprenad.AI.RitningsStyckning.Ifc;
using Entreprenad.AI.RitningsStyckning.Pdf;
using Entreprenad.AI.RitningsStyckning.Regler;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenAI;

namespace Entreprenad.AI.RitningsStyckning.Konfiguration;

/// <summary>Registrering av modulen i appens DI-container.</summary>
public static class EntreprenadAiServiceCollectionExtensions
{
    private const string EntraScope = "https://cognitiveservices.azure.com/.default";

    /// <summary>
    /// Registrerar modulen med inställningar från konfigurationssektionen
    /// <see cref="EntreprenadAiOptions.Sektionsnamn"/>, t.ex. i appsettings.json.
    /// </summary>
    public static IServiceCollection AddEntreprenadAiModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.Configure<EntreprenadAiOptions>(configuration.GetSection(EntreprenadAiOptions.Sektionsnamn));
        return LaggTillTjanster(services);
    }

    /// <summary>Registrerar modulen med inställningar som sätts i kod, t.ex. från appens egna inställningar.</summary>
    public static IServiceCollection AddEntreprenadAiModule(this IServiceCollection services, Action<EntreprenadAiOptions> konfigurera)
    {
        ArgumentNullException.ThrowIfNull(konfigurera);
        services.Configure(konfigurera);
        return LaggTillTjanster(services);
    }

    private static IServiceCollection LaggTillTjanster(IServiceCollection services)
    {
        // TryAdd gör att appen kan registrera egna klienter (t.ex. Azure eller en testklient) före anropet.
        services.TryAddKeyedSingleton<IChatClient>(EntreprenadAiNycklar.Regel, (provider, _) =>
            SkapaKlient(provider.GetRequiredService<IOptions<EntreprenadAiOptions>>().Value, options => options.RegelModell));
        services.TryAddKeyedSingleton<IChatClient>(EntreprenadAiNycklar.Vision, (provider, _) =>
            SkapaKlient(provider.GetRequiredService<IOptions<EntreprenadAiOptions>>().Value, options => options.VisionModell));

        services.TryAddSingleton<IAgentLeverantor>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<EntreprenadAiOptions>>();
            return options.Value.Leverantor == AiLeverantor.GitHubCopilot
                ? new GitHubCopilotAgentLeverantor(options)
                : new ChatClientAgentLeverantor(
                    () => provider.GetRequiredKeyedService<IChatClient>(EntreprenadAiNycklar.Regel),
                    () => provider.GetRequiredKeyedService<IChatClient>(EntreprenadAiNycklar.Vision));
        });
        services.TryAddSingleton<StyckningsRegelMotor>();
        services.TryAddSingleton(provider => new RitningsPdfParser(
            provider.GetRequiredService<IAgentLeverantor>(),
            provider.GetRequiredService<IOptions<EntreprenadAiOptions>>()));
        services.TryAddSingleton<RitningsIfcParser>();
        services.TryAddSingleton(provider => new EntreprenadAgentOrchestrator(
            provider.GetRequiredService<IAgentLeverantor>(),
            provider.GetRequiredService<RitningsPdfParser>(),
            provider.GetRequiredService<RitningsIfcParser>(),
            provider.GetRequiredService<StyckningsRegelMotor>(),
            provider.GetRequiredService<IOptions<EntreprenadAiOptions>>()));
        return services;
    }

    private static IChatClient SkapaKlient(EntreprenadAiOptions options, Func<EntreprenadAiOptions, string> valjModell)
    {
        var modell = valjModell(options);
        if (string.IsNullOrWhiteSpace(modell))
            throw new InvalidOperationException("Modellnamn saknas i inställningarna för Entreprenad AI.");

        var klientOptions = new OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(options.Endpoint))
            klientOptions.Endpoint = new Uri(options.Endpoint);

        if (options.AnvandWindowsInloggning)
        {
            if (string.IsNullOrWhiteSpace(options.Endpoint))
                throw new InvalidOperationException("Endpoint saknas. Inloggning med Windows-kontot kräver adressen till en Azure OpenAI- eller Azure AI Foundry-resurs.");

            // Windows kontohanterare (WAM) återanvänder det konto som redan är inloggat på datorn.
            var inloggningsOptions = new InteractiveBrowserCredentialBrokerOptions(Process.GetCurrentProcess().MainWindowHandle)
            {
                UseDefaultBrokerAccount = true
            };
            if (!string.IsNullOrWhiteSpace(options.TenantId))
                inloggningsOptions.TenantId = options.TenantId;
#pragma warning disable OPENAI001 // Konstruktorn med autentiseringspolicy är märkt som experimentell.
            return new OpenAIClient(new BearerTokenPolicy(new InteractiveBrowserCredential(inloggningsOptions), EntraScope), klientOptions)
                .GetChatClient(modell)
                .AsIChatClient();
#pragma warning restore OPENAI001
        }

        if (string.IsNullOrWhiteSpace(options.ApiNyckel))
            throw new InvalidOperationException($"API-nyckel saknas. Ange {EntreprenadAiOptions.Sektionsnamn}:{nameof(EntreprenadAiOptions.ApiNyckel)}.");
        return new OpenAIClient(new ApiKeyCredential(options.ApiNyckel), klientOptions)
            .GetChatClient(modell)
            .AsIChatClient();
    }
}
