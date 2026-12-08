using System.Globalization;
using Entreprenad.AI.RitningsStyckning.Modeller;

namespace Entreprenad.AI.RitningsStyckning.Regler;

/// <summary>
/// Deterministisk regelmotor. All klassificering och alla beräkningar görs här i C#,
/// aldrig av språkmodellen, så att samma indata alltid ger samma styckningslista.
/// </summary>
public sealed class StyckningsRegelMotor
{
    /// <summary>Källa som sätts på rader som regelmotorn själv skapar.</summary>
    public const string RegelmotorKalla = "Regelmotor";

    private static readonly CultureInfo Sv = CultureInfo.GetCultureInfo("sv-SE");

    /// <summary>
    /// Räknar om en rå avläsning till en färdig styckningslista: klassificerar avstick,
    /// lägger på spill på raka kanaler, beräknar skarvdetaljer och listar osäkra rader.
    /// </summary>
    /// <param name="raResultat">Avläsningen utan tillämpade regler. Ändras inte.</param>
    /// <param name="regler">Regler att tillämpa.</param>
    /// <returns>En ny lista med <see cref="StyckningsListaResultat.ReglerTillampade"/> satt.</returns>
    /// <exception cref="InvalidOperationException">Om reglerna redan har tillämpats på listan.</exception>
    public StyckningsListaResultat TillampaRegler(StyckningsListaResultat raResultat, StyckningsRegler regler)
    {
        ArgumentNullException.ThrowIfNull(raResultat);
        ArgumentNullException.ThrowIfNull(regler);
        regler.Kontrollera();
        if (raResultat.ReglerTillampade)
            throw new InvalidOperationException("Reglerna är redan tillämpade på listan. Utgå från den råa avläsningen.");

        var resultat = new StyckningsListaResultat
        {
            Ritningsnummer = raResultat.Ritningsnummer,
            Skala = raResultat.Skala,
            Avlasningsmetod = raResultat.Avlasningsmetod,
            OsakraAvlasningar = [.. raResultat.OsakraAvlasningar],
            ReglerTillampade = true
        };
        var skarvar = new SortedDictionary<(string Ritning, double Dimension), (int Antal, double Sakerhet)>();

        foreach (var ra in raResultat.MaterialRader)
        {
            var rad = ra.Klona();
            if (!double.IsFinite(rad.Sakerhet))
                rad.Sakerhet = 0;
            rad.Sakerhet = Math.Clamp(rad.Sakerhet, 0, 1);

            if (rad.Typ == MaterialTyp.Skarvdetalj && regler.BeraknaSkarvdetaljer)
            {
                resultat.OsakraAvlasningar.Add($"Avläst skarvdetalj \"{Beskriv(rad)}\" har ersatts av beräknade skarvdetaljer.");
                continue;
            }

            if (rad.Typ == MaterialTyp.Avstick)
                KlassificeraAvstick(rad, regler, resultat);
            else if (rad.Typ == MaterialTyp.RakKanal)
                BeraknaRakKanal(rad, regler, resultat, skarvar);

            if (rad.Sakerhet < regler.MinstaSakerhet)
                resultat.OsakraAvlasningar.Add($"Låg säkerhet ({rad.Sakerhet.ToString("0.00", Sv)}) för \"{Beskriv(rad)}\".");
            resultat.MaterialRader.Add(rad);
        }

        foreach (var (nyckel, skarv) in skarvar)
        {
            if (skarv.Antal == 0)
                continue;
            resultat.MaterialRader.Add(new MaterialRad
            {
                Typ = MaterialTyp.Skarvdetalj,
                Benamning = regler.SkarvBenamning,
                Ritning = nyckel.Ritning,
                Dimension1 = nyckel.Dimension,
                Mangd = skarv.Antal,
                Enhet = "st",
                TillampadRegel = $"En skarv per påbörjad rörlängd {Tal(regler.StandardRorlangdMm)} mm utöver den första, per kanalsträcka",
                Kalla = RegelmotorKalla,
                Sakerhet = skarv.Sakerhet
            });
        }

        return resultat;
    }

    /// <summary>
    /// Kontrollerar att en färdig lista följer reglerna.
    /// </summary>
    /// <returns>En beskrivning per avvikelse. Tom lista när allt stämmer.</returns>
    public IReadOnlyList<string> Validera(StyckningsListaResultat resultat, StyckningsRegler regler)
    {
        ArgumentNullException.ThrowIfNull(resultat);
        ArgumentNullException.ThrowIfNull(regler);
        var avvikelser = new List<string>();
        if (!resultat.ReglerTillampade)
            avvikelser.Add("Regelmotorn har inte körts på listan.");

        foreach (var rad in resultat.MaterialRader)
        {
            if (rad.Typ == MaterialTyp.Avstick && (rad.Dimension2 ?? rad.Dimension1) is double dimension)
            {
                var forvantad = dimension > regler.SadelavstickOverDimensionMm ? regler.SadelavstickBenamning : regler.TRorBenamning;
                if (!string.Equals(rad.Benamning, forvantad, StringComparison.Ordinal))
                    avvikelser.Add($"Avstick Ø{Tal(dimension)} heter \"{rad.Benamning}\" men ska vara \"{forvantad}\".");
            }
            else if (rad.Typ == MaterialTyp.RakKanal && string.IsNullOrWhiteSpace(rad.TillampadRegel))
            {
                avvikelser.Add($"Rak kanal \"{Beskriv(rad)}\" saknar spillpåslag.");
            }
        }

        return avvikelser;
    }

    private static void KlassificeraAvstick(MaterialRad rad, StyckningsRegler regler, StyckningsListaResultat resultat)
    {
        if ((rad.Dimension2 ?? rad.Dimension1) is not double dimension || !double.IsFinite(dimension) || dimension <= 0)
        {
            rad.TillampadRegel = "Ingen regel tillämpad: avstickets dimension saknas";
            resultat.OsakraAvlasningar.Add($"Avstick \"{Beskriv(rad)}\" saknar dimension och kunde inte klassificeras.");
            return;
        }

        var sadel = dimension > regler.SadelavstickOverDimensionMm;
        rad.Benamning = sadel ? regler.SadelavstickBenamning : regler.TRorBenamning;
        rad.TillampadRegel = sadel
            ? $"Avstick Ø{Tal(dimension)} > {Tal(regler.SadelavstickOverDimensionMm)} mm ger {regler.SadelavstickBenamning}"
            : $"Avstick Ø{Tal(dimension)} <= {Tal(regler.SadelavstickOverDimensionMm)} mm ger {regler.TRorBenamning}";
    }

    private static void BeraknaRakKanal(
        MaterialRad rad,
        StyckningsRegler regler,
        StyckningsListaResultat resultat,
        SortedDictionary<(string Ritning, double Dimension), (int Antal, double Sakerhet)> skarvar)
    {
        double? meter = rad.Enhet.Trim().ToLowerInvariant() switch
        {
            "m" => rad.Mangd,
            "mm" => rad.Mangd / 1000,
            _ => null
        };
        if (meter is not double uppmatt || !double.IsFinite(uppmatt) || uppmatt <= 0)
        {
            rad.TillampadRegel = "Ingen regel tillämpad: längd saknas";
            resultat.OsakraAvlasningar.Add($"Rak kanal \"{Beskriv(rad)}\" saknar längd i m eller mm.");
            return;
        }

        rad.Mangd = Math.Round(uppmatt * (1 + regler.SpillPaslagProcent / 100), 2, MidpointRounding.AwayFromZero);
        rad.Enhet = "m";
        rad.TillampadRegel = $"Spillpåslag {Tal(regler.SpillPaslagProcent)} % på uppmätt längd {Tal(uppmatt)} m";

        if (!regler.BeraknaSkarvdetaljer)
            return;
        if (rad.Dimension1 is not double dimension)
        {
            resultat.OsakraAvlasningar.Add($"Rak kanal \"{Beskriv(rad)}\" saknar dimension, skarvdetaljer kunde inte beräknas.");
            return;
        }

        // Skarvar räknas på uppmätt längd; spillet är kapspill och ger inga extra skarvar.
        var antalRor = (int)Math.Ceiling(uppmatt * 1000 / regler.StandardRorlangdMm - 1e-9);
        var antalSkarvar = Math.Max(0, antalRor - 1);
        var nyckel = (rad.Ritning ?? string.Empty, dimension);
        skarvar[nyckel] = skarvar.TryGetValue(nyckel, out var tidigare)
            ? (tidigare.Antal + antalSkarvar, Math.Min(tidigare.Sakerhet, rad.Sakerhet))
            : (antalSkarvar, rad.Sakerhet);
    }

    private static string Beskriv(MaterialRad rad)
    {
        var namn = string.IsNullOrWhiteSpace(rad.Benamning) ? rad.Typ.ToString() : rad.Benamning;
        return rad.Dimension1 is double dimension ? $"{namn} Ø{Tal(dimension)}" : namn;
    }

    private static string Tal(double varde) => varde.ToString("0.##", Sv);
}
