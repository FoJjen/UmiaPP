using Entreprenad.AI.RitningsStyckning.Agenter;
using Entreprenad.AI.RitningsStyckning.Konfiguration;
using Entreprenad.AI.RitningsStyckning.Modeller;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig;

namespace Entreprenad.AI.RitningsStyckning.Pdf;

/// <summary>En delbild av en renderad ritning, i pixlar.</summary>
/// <param name="Rad">Rad, 1-baserad uppifrån.</param>
/// <param name="Kolumn">Kolumn, 1-baserad från vänster.</param>
/// <param name="X">Vänsterkant.</param>
/// <param name="Y">Överkant.</param>
/// <param name="Bredd">Bredd.</param>
/// <param name="Hojd">Höjd.</param>
public readonly record struct Delbildsruta(int Rad, int Kolumn, int X, int Y, int Bredd, int Hojd);

/// <summary>
/// Hybrid PDF-läsare. Läser sökbar CAD-text med koordinater när sidan har textlager
/// och faller annars tillbaka på bildanalys med en modell som har bildstöd.
/// </summary>
public sealed class RitningsPdfParser
{
    private const string VisionSystemprompt =
        """
        Du är en erfaren ventilations- och VVS-kalkylator som mängdar material från ritningar.
        Läs av kanaler, rör, böjar, avstick och komponenter (don, spjäll, ljuddämpare med mera).
        - Raka kanaler: Typ RakKanal, Dimension1 i mm, Mangd som uppmätt längd i m utan spill. Använd ritningens skala.
        - Avstick: Typ Avstick, Dimension1 är huvudkanalens dimension och Dimension2 avstickets dimension, Mangd i st.
          Välj inte själv mellan T-rör och sadelavstick, det avgör regelmotorn.
        - Lägg inte till skarvdetaljer eller spill, det räknas ut efteråt.
        - Sätt Sakerhet mellan 0 och 1 för varje rad och beskriv allt otydligt i OsakraAvlasningar.
        - Gissa aldrig. Det som inte går att läsa ska stå i OsakraAvlasningar i stället för i materiallistan.
        """;

    private readonly Func<IList<ChatMessage>, CancellationToken, Task<StyckningsListaResultat>> _bildanalys;
    private readonly EntreprenadAiOptions _options;

    /// <summary>Skapar läsaren med en chattklient för bildanalys.</summary>
    /// <param name="visionKlientFabrik">Hämtar klienten för bildanalys. Anropas först när en sida saknar textlager.</param>
    /// <param name="options">Modulens inställningar.</param>
    public RitningsPdfParser(Func<IChatClient> visionKlientFabrik, IOptions<EntreprenadAiOptions> options)
    {
        _bildanalys = (meddelanden, cancellationToken) =>
            ChatClientAgentLeverantor.AnalyseraMedKlientAsync(visionKlientFabrik(), meddelanden, cancellationToken);
        _options = options.Value;
    }

    /// <summary>Skapar läsaren med en leverantör som sköter bildanalysen.</summary>
    /// <param name="leverantor">Leverantören. Används först när en sida saknar textlager.</param>
    /// <param name="options">Modulens inställningar.</param>
    public RitningsPdfParser(IAgentLeverantor leverantor, IOptions<EntreprenadAiOptions> options)
    {
        _bildanalys = leverantor.AnalyseraBilderAsync;
        _options = options.Value;
    }

    /// <summary>
    /// Läser en sida. Har sidan fler tecken sökbar text än tröskeln returneras text och koordinater,
    /// annars renderas sidan och analyseras som bild.
    /// </summary>
    /// <param name="pdfSokvag">Sökväg till PDF-filen.</param>
    /// <param name="sidnummer">Sidnummer, 1-baserat.</param>
    /// <param name="instruktioner">Användarens instruktioner som skickas med till bildanalysen.</param>
    /// <param name="tvingaBildanalys">Analysera som bild även när sidan har textlager.</param>
    /// <param name="cancellationToken">Avbrottstoken.</param>
    public async Task<RitningsAvlasning> LasSidaAsync(
        string pdfSokvag,
        int sidnummer,
        string? instruktioner = null,
        bool tvingaBildanalys = false,
        CancellationToken cancellationToken = default)
    {
        var sidData = LasVektortext(pdfSokvag, sidnummer);
        var harText = sidData.TextElement.Sum(element => element.Text.Length) > _options.MinstaAntalTeckenForVektor;
        if (harText && !tvingaBildanalys)
            return new RitningsAvlasning { Metod = Avlasningsmetod.Vektor, SidData = sidData };

        // Finns textlager skickas texterna med som stöd, så att dimensioner och märkningar inte behöver läsas ur pixlar.
        var ledtradar = harText ? RitningsTextSammandrag.Fran(sidData, _options.MaxTextElementTillAgent).SomText(6000) : null;
        var visionResultat = await AnalyseraMedVisionAsync(pdfSokvag, sidnummer, instruktioner, ledtradar, cancellationToken);
        return new RitningsAvlasning { Metod = Avlasningsmetod.VisionFallback, SidData = sidData, VisionResultat = visionResultat };
    }

    /// <summary>Läser alla ord på sidan med koordinater i PDF-punkter.</summary>
    /// <exception cref="FileNotFoundException">Om filen saknas.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Om sidnumret ligger utanför dokumentet.</exception>
    public RitningsSidData LasVektortext(string pdfSokvag, int sidnummer)
    {
        if (!File.Exists(pdfSokvag))
            throw new FileNotFoundException("PDF-filen hittades inte.", pdfSokvag);

        using var dokument = PdfDocument.Open(pdfSokvag);
        if (sidnummer < 1 || sidnummer > dokument.NumberOfPages)
            throw new ArgumentOutOfRangeException(nameof(sidnummer), $"Sidnumret måste vara mellan 1 och {dokument.NumberOfPages}.");

        var sida = dokument.GetPage(sidnummer);
        return new RitningsSidData
        {
            Sidnummer = sidnummer,
            SidBredd = Math.Round(sida.Width, 1),
            SidHojd = Math.Round(sida.Height, 1),
            TextElement = sida.GetWords()
                .Select(ord => new RitningsTextElement(
                    ord.Text,
                    Math.Round(ord.BoundingBox.Left, 1),
                    Math.Round(ord.BoundingBox.Bottom, 1),
                    Math.Round(ord.BoundingBox.Width, 1),
                    Math.Round(ord.BoundingBox.Height, 1)))
                .ToList()
        };
    }

    /// <summary>
    /// Renderar sidan till PNG, delar upp stora bilder i överlappande delbilder och låter
    /// bildmodellen returnera en rå styckningslista som strukturerad utdata.
    /// </summary>
    /// <exception cref="InvalidOperationException">Om modellen inte ger ett tolkningsbart svar.</exception>
    public async Task<StyckningsListaResultat> AnalyseraMedVisionAsync(
        string pdfSokvag,
        int sidnummer,
        string? instruktioner = null,
        string? textLedtradar = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(pdfSokvag))
            throw new FileNotFoundException("PDF-filen hittades inte.", pdfSokvag);

        var bilder = await Task.Run(() => RenderaBilder(pdfSokvag, sidnummer), cancellationToken);
        var innehall = new List<AIContent>
        {
            new TextContent(
                "Mängda ritningen nedan." +
                (bilder.Count > 1
                    ? " Första bilden är en översikt, därefter följer överlappande delbilder i full upplösning. Räkna inte samma objekt två gånger i överlappen."
                    : string.Empty) +
                (string.IsNullOrWhiteSpace(instruktioner) ? string.Empty : $"\nAnvändarens instruktioner: {instruktioner}") +
                (string.IsNullOrWhiteSpace(textLedtradar) ? string.Empty : $"\nSökbar text på ritningen (text ×antal). Använd den för exakta dimensioner och märkningar: {textLedtradar}"))
        };
        foreach (var (etikett, png) in bilder)
        {
            innehall.Add(new TextContent(etikett));
            innehall.Add(new DataContent(png, "image/png"));
        }

        var meddelanden = new List<ChatMessage>
        {
            new(ChatRole.System, VisionSystemprompt),
            new(ChatRole.User, innehall)
        };
        var resultat = await _bildanalys(meddelanden, cancellationToken);

        resultat.Avlasningsmetod = Avlasningsmetod.VisionFallback;
        resultat.ReglerTillampade = false;
        foreach (var rad in resultat.MaterialRader)
        {
            rad.TillampadRegel = string.Empty;
            if (string.IsNullOrWhiteSpace(rad.Kalla))
                rad.Kalla = "Vision";
        }
        if (bilder.Count > 1)
            resultat.OsakraAvlasningar.Add("Ritningen analyserades i överlappande delbilder. Kontrollera att inget räknats dubbelt eller tappats i skarvarna.");

        return resultat;
    }

    /// <summary>
    /// Beräknar rutor för delbilder. En bild som ryms inom <paramref name="maxSida"/> ger en enda ruta.
    /// Större bilder delas i ett rutnät där varje ruta är högst <paramref name="maxSida"/> och grannar överlappar.
    /// </summary>
    public static IReadOnlyList<Delbildsruta> BeraknaDelbildsRutor(int bredd, int hojd, int maxSida, double overlapp)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bredd, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(hojd, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSida, 1);
        if (!(overlapp >= 0 && overlapp < 0.5))
            throw new ArgumentOutOfRangeException(nameof(overlapp), "Överlappet måste vara minst 0 och mindre än 0,5.");

        if (bredd <= maxSida && hojd <= maxSida)
            return [new Delbildsruta(1, 1, 0, 0, bredd, hojd)];

        var (kolumner, rutBredd) = DelaAxel(bredd, maxSida, overlapp);
        var (rader, rutHojd) = DelaAxel(hojd, maxSida, overlapp);
        var rutor = new List<Delbildsruta>(kolumner * rader);
        for (var rad = 0; rad < rader; rad++)
        {
            for (var kolumn = 0; kolumn < kolumner; kolumn++)
            {
                var x = kolumner == 1 ? 0 : (int)Math.Round(kolumn * (bredd - rutBredd) / (double)(kolumner - 1));
                var y = rader == 1 ? 0 : (int)Math.Round(rad * (hojd - rutHojd) / (double)(rader - 1));
                rutor.Add(new Delbildsruta(rad + 1, kolumn + 1, x, y, rutBredd, rutHojd));
            }
        }

        return rutor;
    }

    private static (int Antal, int Storlek) DelaAxel(int langd, int maxSida, double overlapp)
    {
        if (langd <= maxSida)
            return (1, langd);
        var antal = (int)Math.Ceiling(langd / (maxSida * (1 - overlapp)));
        var storlek = Math.Min(maxSida, (int)Math.Ceiling(langd / (double)antal * (1 + overlapp)));
        return (antal, storlek);
    }

    private List<(string Etikett, byte[] Png)> RenderaBilder(string pdfSokvag, int sidnummer)
    {
        var pdf = File.ReadAllBytes(pdfSokvag);
        using var bitmap = Conversion.ToImage(pdf, sidnummer - 1, null, new RenderOptions(Dpi: _options.RenderDpi));
        var rutor = BeraknaDelbildsRutor(bitmap.Width, bitmap.Height, _options.MaxBildsidaPx, _options.DelbildsOverlapp);
        if (rutor.Count == 1)
            return [("Hela ritningen:", Koda(bitmap))];

        var bilder = new List<(string Etikett, byte[] Png)>(rutor.Count + 1);
        var skala = _options.MaxBildsidaPx / (double)Math.Max(bitmap.Width, bitmap.Height);
        var oversiktInfo = new SKImageInfo(
            Math.Max(1, (int)(bitmap.Width * skala)),
            Math.Max(1, (int)(bitmap.Height * skala)));
        using (var oversikt = bitmap.Resize(oversiktInfo, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
        {
            if (oversikt is not null)
                bilder.Add(("Översikt över hela ritningen (nedskalad):", Koda(oversikt)));
        }

        var rader = rutor.Max(ruta => ruta.Rad);
        var kolumner = rutor.Max(ruta => ruta.Kolumn);
        foreach (var ruta in rutor)
        {
            using var delbild = new SKBitmap();
            if (!bitmap.ExtractSubset(delbild, SKRectI.Create(ruta.X, ruta.Y, ruta.Bredd, ruta.Hojd)))
                throw new InvalidOperationException("Ritningen kunde inte delas upp i delbilder.");
            bilder.Add(($"Delbild rad {ruta.Rad} av {rader}, kolumn {ruta.Kolumn} av {kolumner}:", Koda(delbild)));
        }

        return bilder;
    }

    private static byte[] Koda(SKBitmap bitmap)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Ritningen kunde inte kodas som PNG.");
        return data.ToArray();
    }
}
