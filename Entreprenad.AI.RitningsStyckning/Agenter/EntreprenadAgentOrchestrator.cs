using System.ComponentModel;
using Entreprenad.AI.RitningsStyckning.Ifc;
using Entreprenad.AI.RitningsStyckning.Konfiguration;
using Entreprenad.AI.RitningsStyckning.Modeller;
using Entreprenad.AI.RitningsStyckning.Pdf;
using Entreprenad.AI.RitningsStyckning.Regler;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Entreprenad.AI.RitningsStyckning.Agenter;

/// <summary>
/// Hierarkisk agentuppsättning: ProjektchefAgent tar emot uppdraget och styr RitningsAgent,
/// som läser ritningen och kör regelmotorn via C#-verktyg.
/// </summary>
/// <remarks>
/// Den strukturerade listan hämtas från verktygsanropen och inte ur modellens text.
/// Regelmotorn körs alltid i C# innan svaret lämnas, även om en agent hoppar över steget.
/// </remarks>
public sealed class EntreprenadAgentOrchestrator
{
    /// <summary>Namn på specialistagenten.</summary>
    public const string RitningsAgentNamn = "RitningsAgent";

    /// <summary>Namn på den styrande agenten.</summary>
    public const string ProjektchefAgentNamn = "ProjektchefAgent";

    private const string RitningsAgentInstruktioner =
        """
        Du är RitningsAgent, specialist på att mängda ventilations- och VVS-material från ritningar.
        Arbeta i den här ordningen:
        1. Om instruktionerna ändrar regler (gräns för sadelavstick, spill, rörlängd, skarvar), anropa satt_regler med de nya värdena.
        2. Anropa las_ritning.
           - Metod Ifc: materialet är uppmätt direkt ur IFC-modellen. Anropa inte registrera_material, gå till steg 3.
           - Metod VisionFallback: materialet är redan avläst, gå till steg 3.
           - Metod Vektor: du får alla texter på ritningen, grupperade med antal förekomster. Listan är hela ritningens text.
             Tolka texterna till materialrader och anropa registrera_material. Ge aldrig upp: registrera allt som går att utläsa.
             Texterna ger dimensioner, märkningar och komponenter men inte uppmätta kanallängder. Ange bara längd som står utskriven.
             Poster som bara kan räknas via antal märkningar ska ha låg säkerhet och beskrivas i osäkra avläsningar.
        3. Anropa tillampa_regler. Räkna aldrig spill, skarvar eller avstickstyp själv.
        Avstick: Dimension1 är huvudkanalen och Dimension2 avsticket. Gissa aldrig värden som inte står på ritningen.
        Svara kort på svenska med vad som lästes av och vad som behöver kontrolleras manuellt.
        """;

    private const string ProjektchefInstruktioner =
        """
        Du är ProjektchefAgent och ansvarar för att användaren får en korrekt styckningslista.
        1. Anropa delegera_till_ritningsagent med användarens instruktioner ordagrant.
        2. Anropa validera_regler. Finns avvikelser, delegera en gång till med en tydlig rättelse och validera igen.
        3. Svara på svenska med en kort sammanfattning: ritning, avläsningsmetod, vilka regler som gällde,
           huvudposterna i listan och allt som kräver manuell kontroll.
        Hitta inte på mängder. Använd bara siffror från verktygens svar.
        """;

    private readonly IAgentLeverantor _leverantor;
    private readonly RitningsPdfParser _parser;
    private readonly RitningsIfcParser _ifcParser;
    private readonly StyckningsRegelMotor _regelMotor;
    private readonly EntreprenadAiOptions _options;

    /// <summary>Skapar orkestreraren.</summary>
    /// <param name="leverantor">Leverantören som skapar båda agenterna.</param>
    /// <param name="parser">PDF-läsaren.</param>
    /// <param name="ifcParser">IFC-läsaren.</param>
    /// <param name="regelMotor">Regelmotorn.</param>
    /// <param name="options">Modulens inställningar.</param>
    public EntreprenadAgentOrchestrator(
        IAgentLeverantor leverantor,
        RitningsPdfParser parser,
        RitningsIfcParser ifcParser,
        StyckningsRegelMotor regelMotor,
        IOptions<EntreprenadAiOptions> options)
    {
        _leverantor = leverantor;
        _parser = parser;
        _ifcParser = ifcParser;
        _regelMotor = regelMotor;
        _options = options.Value;
    }

    /// <summary>
    /// Låter ProjektchefAgent genomföra uppdraget och returnerar sammanfattning och strukturerad lista.
    /// </summary>
    /// <param name="uppdrag">PDF eller IFC-fil, sida, instruktioner och eventuella egna regler.</param>
    /// <param name="cancellationToken">Avbrottstoken.</param>
    /// <exception cref="FileNotFoundException">Om ritningsfilen saknas.</exception>
    public async Task<StyckningsSvar> KorProjektchefAsync(StyckningsUppdrag uppdrag, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uppdrag);
        if (!File.Exists(uppdrag.PdfSokvag))
            throw new FileNotFoundException("Ritningsfilen hittades inte.", uppdrag.PdfSokvag);
        ArgumentOutOfRangeException.ThrowIfLessThan(uppdrag.Sidnummer, 1);

        var regler = (uppdrag.Regler ?? _options.StandardRegler).Klona();
        regler.Kontrollera();
        var korning = new Korning(uppdrag, regler);
        await _leverantor.KontrolleraAsync(cancellationToken);
        var ritningsAgent = SkapaRitningsAgent(korning);
        var projektchef = SkapaProjektchefAgent(ritningsAgent, korning);

        var kalla = RitningsIfcParser.ArIfcFil(uppdrag.PdfSokvag)
            ? $"IFC-modellen \"{Path.GetFileName(uppdrag.PdfSokvag)}\""
            : $"ritningen \"{Path.GetFileName(uppdrag.PdfSokvag)}\", sida {uppdrag.Sidnummer}";
        var svar = await projektchef.RunAsync(
            $"Stycka ut materialet från {kalla}.\n" +
            $"Användarens instruktioner: {(string.IsNullOrWhiteSpace(uppdrag.Instruktioner) ? "Inga, använd standardreglerna." : uppdrag.Instruktioner)}",
            null,
            null,
            cancellationToken);

        var resultat = korning.Resultat;
        if (resultat is null && korning.RaResultat is not null)
            resultat = _regelMotor.TillampaRegler(korning.RaResultat, korning.Regler);
        resultat ??= new StyckningsListaResultat
        {
            OsakraAvlasningar = { "Ritningen lästes aldrig av. Kontrollera manuellt." }
        };

        return new StyckningsSvar
        {
            Sammanfattning = svar.Text,
            Resultat = resultat,
            TillampadeRegler = korning.Regler,
            Regelavvikelser = _regelMotor.Validera(resultat, korning.Regler),
            Avlasningsinfo = korning.Avlasningsinfo
        };
    }

    private AIAgent SkapaRitningsAgent(Korning korning)
    {
        var verktyg = new RitningsVerktyg(korning, _parser, _ifcParser, _regelMotor, _options.MaxTextElementTillAgent);
        return _leverantor.SkapaAgent(
            RitningsAgentNamn,
            "Läser PDF-ritningar och IFC-modeller och tar fram styckningslistor med regelmotorn.",
            RitningsAgentInstruktioner,
            [
                AIFunctionFactory.Create(verktyg.SattRegler, "satt_regler", "Ändrar styckningsreglerna. Ange bara de värden som ska ändras."),
                AIFunctionFactory.Create(verktyg.LasRitningAsync, "las_ritning", "Läser uppdragets ritning: PDF som vektortext eller via bildanalys, IFC direkt ur modellen."),
                AIFunctionFactory.Create(verktyg.RegistreraMaterial, "registrera_material", "Registrerar materialrader som tolkats ur vektortext."),
                AIFunctionFactory.Create(verktyg.TillampaRegler, "tillampa_regler", "Kör regelmotorn på avläst material och returnerar den färdiga listan.")
            ]);
    }

    private AIAgent SkapaProjektchefAgent(AIAgent ritningsAgent, Korning korning)
    {
        var verktyg = new ProjektchefVerktyg(korning, ritningsAgent, _regelMotor);
        return _leverantor.SkapaAgent(
            ProjektchefAgentNamn,
            "Tar emot uppdrag, styr RitningsAgent och kontrollerar resultatet.",
            ProjektchefInstruktioner,
            [
                AIFunctionFactory.Create(verktyg.DelegeraTillRitningsAgentAsync, "delegera_till_ritningsagent", "Låter RitningsAgent läsa ritningen och ta fram styckningslistan."),
                AIFunctionFactory.Create(verktyg.ValideraRegler, "validera_regler", "Kontrollerar deterministiskt att listan följer gällande regler.")
            ]);
    }

    /// <summary>Tillstånd för ett uppdrag. PDF och sida ligger här så att modellen inte kan peka ut andra filer.</summary>
    private sealed class Korning(StyckningsUppdrag uppdrag, StyckningsRegler regler)
    {
        public StyckningsUppdrag Uppdrag { get; } = uppdrag;
        public StyckningsRegler Regler { get; set; } = regler;
        public StyckningsListaResultat? RaResultat { get; set; }
        public StyckningsListaResultat? Resultat { get; set; }
        public string Avlasningsinfo { get; set; } = string.Empty;
    }

    private sealed record LasRitningSvar(string Metod, string NastaSteg, StyckningsListaResultat? AvlastMaterial, RitningsTextSammandrag? Texter);

    private sealed record DelegeringsSvar(string RitningsAgentensSvar, StyckningsListaResultat? Resultat);

    private sealed class RitningsVerktyg(Korning korning, RitningsPdfParser parser, RitningsIfcParser ifcParser, StyckningsRegelMotor regelMotor, int maxTextElement)
    {
        private bool ArIfc => RitningsIfcParser.ArIfcFil(korning.Uppdrag.PdfSokvag);

        /// <summary>Läser första sidans textlager i varje kontrollritning och jämför mot IFC-modellen.</summary>
        private string KontrolleraMotRitningar(IfcAvlasning ifc)
        {
            var ritningar = new List<KontrollRitning>();
            foreach (var sokvag in korning.Uppdrag.KontrollRitningar)
            {
                var namn = Path.GetFileNameWithoutExtension(sokvag);
                try
                {
                    ritningar.Add(new KontrollRitning(namn, parser.LasVektortext(sokvag, 1)));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ifc.Resultat.OsakraAvlasningar.Add($"Ritning {namn} kunde inte läsas: {ex.Message}");
                }
            }

            return IfcRitningsKontroll.Kontrollera(ifc, ritningar);
        }

        public StyckningsRegler SattRegler(
            [Description("Avstick med större dimension än detta i mm blir sadelavstick, övriga T-rör.")] double? sadelavstickOverDimensionMm = null,
            [Description("Spillpåslag på raka kanaler i procent.")] double? spillPaslagProcent = null,
            [Description("Standardlängd per rör i mm.")] double? standardRorlangdMm = null,
            [Description("Om skarvdetaljer ska beräknas.")] bool? beraknaSkarvdetaljer = null)
        {
            var nya = korning.Regler.Klona();
            nya.SadelavstickOverDimensionMm = sadelavstickOverDimensionMm ?? nya.SadelavstickOverDimensionMm;
            nya.SpillPaslagProcent = spillPaslagProcent ?? nya.SpillPaslagProcent;
            nya.StandardRorlangdMm = standardRorlangdMm ?? nya.StandardRorlangdMm;
            nya.BeraknaSkarvdetaljer = beraknaSkarvdetaljer ?? nya.BeraknaSkarvdetaljer;
            nya.Kontrollera();
            korning.Regler = nya;
            korning.Resultat = null;
            return nya;
        }

        public async Task<LasRitningSvar> LasRitningAsync(CancellationToken cancellationToken)
        {
            if (ArIfc)
            {
                var ifc = await Task.Run(() => ifcParser.LasFil(korning.Uppdrag.PdfSokvag), cancellationToken);
                var info = ifc.Info;
                if (korning.Uppdrag.KontrollRitningar.Count > 0)
                    info += ". " + await Task.Run(() => KontrolleraMotRitningar(ifc), cancellationToken);
                korning.RaResultat = ifc.Resultat;
                korning.Resultat = null;
                korning.Avlasningsinfo = info;
                return new LasRitningSvar(nameof(Avlasningsmetod.Ifc), "Materialet är uppmätt ur IFC-modellen. Anropa tillampa_regler.", ifc.Resultat, null);
            }

            var avlasning = await parser.LasSidaAsync(
                korning.Uppdrag.PdfSokvag,
                korning.Uppdrag.Sidnummer,
                korning.Uppdrag.Instruktioner,
                korning.Uppdrag.AnvandBildanalys,
                cancellationToken);
            korning.Resultat = null;
            var text = avlasning.SidData is null ? null : RitningsTextSammandrag.Fran(avlasning.SidData, maxTextElement);
            korning.Avlasningsinfo = text is null
                ? string.Empty
                : $"Textlager: {text.AntalOrd} ord, {text.AntalUnikaTexter} unika texter" + (text.Avkortad ? $" (de {text.Texter.Count} viktigaste skickades till agenten)" : string.Empty);

            if (avlasning.VisionResultat is not null)
            {
                korning.RaResultat = avlasning.VisionResultat;
                return new LasRitningSvar(nameof(Avlasningsmetod.VisionFallback), "Anropa tillampa_regler.", avlasning.VisionResultat, null);
            }

            var nastaSteg = "Tolka texterna till materialrader och anropa registrera_material, därefter tillampa_regler.";
            if (text!.Avkortad)
                nastaSteg += " Texter utan siffror med få förekomster har utelämnats. Alla texter med siffror finns med.";
            return new LasRitningSvar(nameof(Avlasningsmetod.Vektor), nastaSteg, null, text);
        }

        public string RegistreraMaterial(
            [Description("Materialrader tolkade ur ritningens text.")] List<MaterialRad> rader,
            [Description("Ritningsnummer enligt namnrutan.")] string? ritningsnummer = null,
            [Description("Skala, t.ex. 1:50.")] string? skala = null,
            [Description("Avläsningar som behöver kontrolleras manuellt.")] List<string>? osakraAvlasningar = null)
        {
            if (ArIfc)
                return "Uppdraget är en IFC-modell och materialet är redan uppmätt. Inget registrerades. Anropa tillampa_regler.";

            foreach (var rad in rader)
            {
                rad.TillampadRegel = string.Empty;
                if (string.IsNullOrWhiteSpace(rad.Kalla))
                    rad.Kalla = "Vektortext";
            }
            korning.RaResultat = new StyckningsListaResultat
            {
                Ritningsnummer = ritningsnummer ?? string.Empty,
                Skala = skala ?? string.Empty,
                Avlasningsmetod = Avlasningsmetod.Vektor,
                MaterialRader = rader,
                OsakraAvlasningar = osakraAvlasningar ?? []
            };
            korning.Resultat = null;
            return $"{rader.Count} rader registrerade. Anropa tillampa_regler.";
        }

        public StyckningsListaResultat TillampaRegler()
        {
            if (korning.RaResultat is null)
                throw new InvalidOperationException("Inget material är avläst. Anropa las_ritning först.");
            korning.Resultat = regelMotor.TillampaRegler(korning.RaResultat, korning.Regler);
            return korning.Resultat;
        }
    }

    private sealed class ProjektchefVerktyg(Korning korning, AIAgent ritningsAgent, StyckningsRegelMotor regelMotor)
    {
        public async Task<DelegeringsSvar> DelegeraTillRitningsAgentAsync(
            [Description("Användarens instruktioner och eventuella rättelser till RitningsAgent.")] string instruktioner,
            CancellationToken cancellationToken)
        {
            var svar = await ritningsAgent.RunAsync(
                $"Ta fram styckningslistan för uppdragets ritning.\nInstruktioner: {instruktioner}",
                null,
                null,
                cancellationToken);
            return new DelegeringsSvar(svar.Text, korning.Resultat);
        }

        public IReadOnlyList<string> ValideraRegler()
        {
            if (korning.Resultat is null)
                return ["Ingen färdig styckningslista finns. RitningsAgent har inte kört regelmotorn."];
            var avvikelser = regelMotor.Validera(korning.Resultat, korning.Regler);
            return avvikelser.Count == 0 ? ["Inga avvikelser."] : avvikelser;
        }
    }
}
