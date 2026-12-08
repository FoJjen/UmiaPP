using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Entreprenad.AI.RitningsStyckning.Modeller;

/// <summary>Hur ritningssidan lästes av.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Avlasningsmetod>))]
public enum Avlasningsmetod
{
    /// <summary>Sökbar CAD-text lästes direkt ur PDF:en.</summary>
    Vektor,

    /// <summary>Sidan saknade textlager och analyserades som bild.</summary>
    VisionFallback,

    /// <summary>Materialet lästes direkt ur en IFC-modell, utan språkmodell.</summary>
    Ifc
}

/// <summary>Typ av material, styr vilken regel som tillämpas.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MaterialTyp>))]
public enum MaterialTyp
{
    /// <summary>Rak kanal eller rör, mängd anges som längd.</summary>
    RakKanal,

    /// <summary>Avstick från en huvudkanal.</summary>
    Avstick,

    /// <summary>Böj.</summary>
    Bojd,

    /// <summary>Komponent såsom don, spjäll eller ljuddämpare.</summary>
    Komponent,

    /// <summary>Skarvdetalj, t.ex. nippel mellan två rör.</summary>
    Skarvdetalj,

    /// <summary>Övrigt material.</summary>
    Ovrigt
}

/// <summary>En rad i styckningslistan.</summary>
public sealed class MaterialRad
{
    /// <summary>Materialtyp.</summary>
    [Description("Materialtyp: RakKanal, Avstick, Bojd, Komponent, Skarvdetalj eller Ovrigt.")]
    public MaterialTyp Typ { get; set; }

    /// <summary>Benämning, t.ex. Spirorör eller T-rör.</summary>
    [Description("Benämning som den står på ritningen eller en kort beskrivning.")]
    public string Benamning { get; set; } = string.Empty;

    /// <summary>Huvuddimension i mm.</summary>
    [Description("Huvuddimension i mm, t.ex. 315 för Ø315. Null om den inte kan läsas.")]
    public double? Dimension1 { get; set; }

    /// <summary>Andra dimension i mm, för avstick är det avstickets dimension.</summary>
    [Description("Andra dimension i mm. För avstick: avstickets dimension. Annars null.")]
    public double? Dimension2 { get; set; }

    /// <summary>Antal eller längd, se <see cref="Enhet"/>.</summary>
    [Description("Antal i st eller längd i m. Raka kanaler anges som uppmätt längd utan spill.")]
    public double Mangd { get; set; }

    /// <summary>Enhet: st, m eller mm.</summary>
    [Description("Enhet: st, m eller mm.")]
    public string Enhet { get; set; } = "st";

    /// <summary>Beskrivning av den regel som regelmotorn tillämpade. Tom före regeltillämpning.</summary>
    [Description("Lämnas tom. Fylls i av regelmotorn.")]
    public string TillampadRegel { get; set; } = string.Empty;

    /// <summary>Var uppgiften kommer ifrån, t.ex. Vektortext, Vision eller Regelmotor.</summary>
    [Description("Källa för uppgiften, t.ex. textmärkning på ritningen eller bildtolkning.")]
    public string Kalla { get; set; } = string.Empty;

    /// <summary>Säkerhet i avläsningen, 0–1.</summary>
    [Description("Säkerhet i avläsningen mellan 0 och 1.")]
    public double Sakerhet { get; set; } = 1;

    /// <summary>Ritning eller plan som raden hör till när materialet är uppdelat ritningsvis. Tom annars.</summary>
    [Description("Lämnas tom. Sätts vid avläsning av IFC-modeller.")]
    public string Ritning { get; set; } = string.Empty;

    /// <summary>Skapar en fristående kopia av raden.</summary>
    public MaterialRad Klona() => (MaterialRad)MemberwiseClone();
}

/// <summary>Styckningslista för en ritningssida.</summary>
public sealed class StyckningsListaResultat
{
    /// <summary>Ritningsnummer enligt namnrutan.</summary>
    [Description("Ritningsnummer enligt namnrutan, tom sträng om det inte kan läsas.")]
    public string Ritningsnummer { get; set; } = string.Empty;

    /// <summary>Ritningens skala, t.ex. 1:50.</summary>
    [Description("Skala, t.ex. 1:50, tom sträng om den inte kan läsas.")]
    public string Skala { get; set; } = string.Empty;

    /// <summary>Hur sidan lästes av.</summary>
    public Avlasningsmetod Avlasningsmetod { get; set; }

    /// <summary>Materialrader.</summary>
    public List<MaterialRad> MaterialRader { get; set; } = [];

    /// <summary>Avläsningar som en människa behöver kontrollera.</summary>
    [Description("Allt som är otydligt, saknas eller behöver kontrolleras manuellt.")]
    public List<string> OsakraAvlasningar { get; set; } = [];

    /// <summary>Sant när regelmotorn har räknat om listan.</summary>
    [Description("Lämnas false. Sätts av regelmotorn.")]
    public bool ReglerTillampade { get; set; }
}

/// <summary>Ett textstycke på ritningen med position i PDF-punkter (origo nere till vänster).</summary>
/// <param name="Text">Texten.</param>
/// <param name="X">Vänsterkant.</param>
/// <param name="Y">Nederkant.</param>
/// <param name="Bredd">Bredd.</param>
/// <param name="Hojd">Höjd.</param>
public sealed record RitningsTextElement(string Text, double X, double Y, double Bredd, double Hojd);

/// <summary>Text och koordinater som lästs ur en sida med sökbar CAD-text.</summary>
public sealed class RitningsSidData
{
    /// <summary>Sidnummer, 1-baserat.</summary>
    public int Sidnummer { get; set; }

    /// <summary>Sidans bredd i PDF-punkter.</summary>
    public double SidBredd { get; set; }

    /// <summary>Sidans höjd i PDF-punkter.</summary>
    public double SidHojd { get; set; }

    /// <summary>Alla ord på sidan med koordinater.</summary>
    public List<RitningsTextElement> TextElement { get; set; } = [];
}

/// <summary>En text på ritningen och hur många gånger den förekommer.</summary>
/// <param name="Text">Texten.</param>
/// <param name="Antal">Antal förekomster på sidan.</param>
public sealed record RitningsTextAntal(string Text, int Antal);

/// <summary>
/// Sidans texter grupperade med antal. En CAD-ritning har ofta tusentals ord men få unika,
/// så sammandraget ryms i ett modellanrop där den råa ordlistan inte gör det.
/// </summary>
public sealed class RitningsTextSammandrag
{
    /// <summary>Sidnummer, 1-baserat.</summary>
    public int Sidnummer { get; init; }

    /// <summary>Antal ord på sidan.</summary>
    public int AntalOrd { get; init; }

    /// <summary>Antal olika texter på sidan.</summary>
    public int AntalUnikaTexter { get; init; }

    /// <summary>Sant om inte alla unika texter fick plats. Texter med siffror prioriteras.</summary>
    public bool Avkortad { get; init; }

    /// <summary>Texterna med antal, de med siffror först och därefter efter antal.</summary>
    public List<RitningsTextAntal> Texter { get; init; } = [];

    /// <summary>Skapar sammandraget ur en avläst sida.</summary>
    /// <param name="sida">Avläst sida.</param>
    /// <param name="maxUnikaTexter">Högsta antal unika texter som tas med.</param>
    public static RitningsTextSammandrag Fran(RitningsSidData sida, int maxUnikaTexter)
    {
        ArgumentNullException.ThrowIfNull(sida);
        var grupper = sida.TextElement
            .Where(element => !string.IsNullOrWhiteSpace(element.Text))
            .GroupBy(element => element.Text.Trim(), StringComparer.Ordinal)
            .Select(grupp => new RitningsTextAntal(grupp.Key, grupp.Count()))
            .OrderByDescending(text => text.Text.Any(char.IsDigit))
            .ThenByDescending(text => text.Antal)
            .ThenBy(text => text.Text, StringComparer.Ordinal)
            .ToList();
        return new RitningsTextSammandrag
        {
            Sidnummer = sida.Sidnummer,
            AntalOrd = sida.TextElement.Count,
            AntalUnikaTexter = grupper.Count,
            Avkortad = grupper.Count > maxUnikaTexter,
            Texter = grupper.Take(Math.Max(0, maxUnikaTexter)).ToList()
        };
    }

    /// <summary>Texterna på en rad, t.ex. "Ø160 ×23; TD1 ×4", avkortat till en högsta längd.</summary>
    public string SomText(int maxTecken)
    {
        var text = string.Join("; ", Texter.Select(t => t.Antal > 1 ? $"{t.Text} ×{t.Antal}" : t.Text));
        return text.Length <= maxTecken ? text : text[..maxTecken] + " …";
    }
}

/// <summary>Resultat från den hybrida PDF-läsaren. Vid bildanalys är <see cref="VisionResultat"/> satt, annars bara <see cref="SidData"/>.</summary>
public sealed class RitningsAvlasning
{
    /// <summary>Vilken metod som användes.</summary>
    public Avlasningsmetod Metod { get; init; }

    /// <summary>Text och koordinater när sidan har textlager.</summary>
    public RitningsSidData? SidData { get; init; }

    /// <summary>Råa materialrader från bildanalysen när textlager saknas.</summary>
    public StyckningsListaResultat? VisionResultat { get; init; }
}

/// <summary>Ett uppdrag till projektchefen.</summary>
public sealed class StyckningsUppdrag
{
    /// <summary>Sökväg till PDF-ritningen eller till en IFC-modell (.ifc).</summary>
    public required string PdfSokvag { get; init; }

    /// <summary>Sidnummer, 1-baserat. Används inte för IFC-filer.</summary>
    public int Sidnummer { get; init; } = 1;

    /// <summary>Användarens fria instruktioner, t.ex. ändrade regler.</summary>
    public string Instruktioner { get; init; } = string.Empty;

    /// <summary>Regler att utgå ifrån. Null ger modulens standardregler.</summary>
    public StyckningsRegler? Regler { get; init; }

    /// <summary>
    /// PDF-ritningar som en IFC-modell kontrolleras mot. Varje ritning kopplas till ett plan i modellen,
    /// materialet läggs på rätt ritning och antalet littera jämförs. Används inte för PDF-uppdrag.
    /// </summary>
    public IReadOnlyList<string> KontrollRitningar { get; init; } = [];

    /// <summary>
    /// Analysera sidan som bild även när den har sökbar text. Textlagret innehåller inga kanallängder,
    /// så längder kan bara uppskattas ur bilden. Texterna skickas med som stöd för dimensioner och märkningar.
    /// </summary>
    public bool AnvandBildanalys { get; init; }
}

/// <summary>Projektchefens svar till appen.</summary>
public sealed class StyckningsSvar
{
    /// <summary>Sammanfattning i text.</summary>
    public required string Sammanfattning { get; init; }

    /// <summary>Den strukturerade styckningslistan.</summary>
    public required StyckningsListaResultat Resultat { get; init; }

    /// <summary>De regler som faktiskt användes, efter eventuella ändringar från instruktionerna.</summary>
    public required StyckningsRegler TillampadeRegler { get; init; }

    /// <summary>Avvikelser som den deterministiska kontrollen hittade. Tom när allt följer reglerna.</summary>
    public required IReadOnlyList<string> Regelavvikelser { get; init; }

    /// <summary>Vad PDF-läsaren faktiskt läste, t.ex. antal ord i textlagret.</summary>
    public string Avlasningsinfo { get; init; } = string.Empty;
}
