using System.Globalization;
using System.Text.RegularExpressions;
using Entreprenad.AI.RitningsStyckning.Modeller;

namespace Entreprenad.AI.RitningsStyckning.Ifc;

/// <summary>En PDF-ritning som IFC-modellen kontrolleras mot.</summary>
/// <param name="Namn">Ritningens namn, normalt filnamnet utan ändelse.</param>
/// <param name="Sida">Ritningens textlager med koordinater.</param>
public sealed record KontrollRitning(string Namn, RitningsSidData Sida);

/// <summary>
/// Kopplar materialet från en IFC-modell till PDF-ritningar och kontrollerar komponenternas antal.
/// Allt görs deterministiskt ur ritningarnas textlager, utan språkmodell.
/// </summary>
/// <remarks>
/// En ritning kopplas till ett våningsplan när planets namn (t.ex. "Plan 1") står i ritningens text.
/// Uppdelningen förutsätter en ritning per plan. Kontrollen jämför littera som står utskrivna
/// med dimension på ritningen, t.ex. "FD1-100" eller "2xTD1-200", mot komponenterna på planet.
/// </remarks>
public static class IfcRitningsKontroll
{
    private static readonly Regex LitteraMonster =
        new(@"^(?:(\d{1,3})\s*X)?([A-ZÅÄÖ]{1,5}\d{1,4})-", RegexOptions.CultureInvariant);

    /// <summary>
    /// Flyttar varje plans material till planets ritning och lägger avvikelser mellan modell och ritning
    /// bland de osäkra avläsningarna.
    /// </summary>
    /// <param name="avlasning">IFC-avläsningen. Radernas ritning och listan med osäkra avläsningar ändras.</param>
    /// <param name="ritningar">Ritningarna att kontrollera mot.</param>
    /// <returns>En kort sammanfattning av kontrollen.</returns>
    public static string Kontrollera(IfcAvlasning avlasning, IReadOnlyList<KontrollRitning> ritningar)
    {
        ArgumentNullException.ThrowIfNull(avlasning);
        ArgumentNullException.ThrowIfNull(ritningar);
        var rader = avlasning.Resultat.MaterialRader;
        var osakra = avlasning.Resultat.OsakraAvlasningar;

        var ritningarPerPlan = new Dictionary<string, List<KontrollRitning>>(StringComparer.OrdinalIgnoreCase);
        foreach (var ritning in ritningar)
        {
            var plan = HittaPlan(ritning.Sida, avlasning.Planer);
            if (plan is null)
            {
                osakra.Add($"Ritning {ritning.Namn} kunde inte kopplas till ett plan i IFC-modellen. Inget entydigt plannamn hittades i ritningens text.");
                continue;
            }

            if (!ritningarPerPlan.TryGetValue(plan, out var lista))
                ritningarPerPlan[plan] = lista = [];
            lista.Add(ritning);
        }

        var stammer = 0;
        var avviker = 0;
        var planMedMaterial = rader.Select(rad => rad.Ritning)
            .Concat(avlasning.Komponenter.Select(komponent => komponent.Plan))
            .Where(plan => !string.IsNullOrWhiteSpace(plan))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var plan in planMedMaterial)
        {
            if (!ritningarPerPlan.TryGetValue(plan, out var planRitningar))
            {
                osakra.Add($"{plan} har ingen ritning bland de valda. Materialet ligger kvar under planets namn.");
                continue;
            }

            if (planRitningar.Count > 1)
            {
                osakra.Add($"{plan} har flera ritningar ({string.Join(", ", planRitningar.Select(ritning => ritning.Namn))}). " +
                    "Materialet kunde inte delas upp mellan dem och ligger kvar under planets namn.");
                continue;
            }

            var planRitning = planRitningar[0];
            foreach (var rad in rader.Where(rad => string.Equals(rad.Ritning, plan, StringComparison.OrdinalIgnoreCase)))
                rad.Ritning = planRitning.Namn;

            var komponenter = avlasning.Komponenter.Where(komponent => string.Equals(komponent.Plan, plan, StringComparison.OrdinalIgnoreCase)).ToList();
            var iModell = komponenter.Where(komponent => komponent.Littera.Length > 0)
                .GroupBy(komponent => komponent.Littera, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grupp => grupp.Key, grupp => grupp.Count(), StringComparer.OrdinalIgnoreCase);
            var paRitning = RaknaLittera(planRitning.Sida, avlasning.Systemkoder);
            foreach (var littera in iModell.Keys.Union(paRitning.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            {
                var antalModell = iModell.GetValueOrDefault(littera);
                var antalRitning = paRitning.GetValueOrDefault(littera);
                if (antalModell == antalRitning)
                {
                    stammer++;
                    continue;
                }

                avviker++;
                osakra.Add(antalRitning == 0
                    ? $"{planRitning.Namn}: {littera} finns {antalModell} st i IFC-modellen men står inte i ritningens text."
                    : antalModell == 0
                        ? $"{planRitning.Namn}: {littera} står {antalRitning} st i ritningens text men finns inte i IFC-modellen på {plan}."
                        : $"{planRitning.Namn}: {littera} finns {antalModell} st i IFC-modellen men {antalRitning} st i ritningens text.");
            }

            var utanLittera = komponenter.Where(komponent => komponent.Littera.Length == 0).Select(komponent => komponent.Namn).ToList();
            if (utanLittera.Count > 0)
                osakra.Add($"{planRitning.Namn}: {utanLittera.Count} komponenter saknar littera i IFC-modellen och kunde inte kontrolleras: {string.Join(", ", utanLittera.Distinct())}.");
        }

        var utanPlan = rader.Count(rad => string.IsNullOrWhiteSpace(rad.Ritning));
        if (utanPlan > 0)
            osakra.Add($"{utanPlan} materialrader saknar våningsplan i IFC-modellen och ligger inte på någon ritning.");

        return $"Kontroll mot {ritningar.Count} ritningar: {stammer} littera stämmer, {avviker} avviker";
    }

    /// <summary>Planet vars namn står i ritningens text, eller null om inget eller flera plan hittas.</summary>
    private static string? HittaPlan(RitningsSidData sida, IReadOnlyList<string> planer)
    {
        var planPerNamn = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var plan in planer)
            planPerNamn.TryAdd(Normalisera(plan), plan);

        var traffar = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in sida.TextElement)
        {
            var text = Normalisera(element.Text);
            if (text.Length == 0)
                continue;
            if (planPerNamn.TryGetValue(text, out var direkt))
            {
                traffar.Add(direkt);
                continue;
            }

            // Plannamn i två ord, t.ex. "PLAN" följt av "1": prova orden närmast.
            if (!planPerNamn.Keys.Any(namn => namn.Length > text.Length && namn.StartsWith(text, StringComparison.Ordinal)))
                continue;
            foreach (var granne in sida.TextElement.Where(annat => !ReferenceEquals(annat, element)).OrderBy(annat => Avstand(element, annat)).Take(4))
            {
                if (planPerNamn.TryGetValue(text + Normalisera(granne.Text), out var plan))
                    traffar.Add(plan);
            }
        }

        return traffar.Count == 1 ? traffar.First() : null;
    }

    /// <summary>Antal per littera i ritningens text. Kanalmärkningar, som börjar med en systemkod, räknas inte.</summary>
    private static Dictionary<string, int> RaknaLittera(RitningsSidData sida, IReadOnlyList<string> systemkoder)
    {
        var antal = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in sida.TextElement)
        {
            var traff = LitteraMonster.Match(element.Text.Trim().ToUpperInvariant());
            if (!traff.Success)
                continue;
            var littera = traff.Groups[2].Value;
            if (systemkoder.Contains(littera.TrimEnd("0123456789".ToCharArray()), StringComparer.OrdinalIgnoreCase))
                continue;
            var multiplikator = traff.Groups[1].Success ? int.Parse(traff.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
            antal[littera] = antal.GetValueOrDefault(littera) + multiplikator;
        }

        return antal;
    }

    private static string Normalisera(string text) =>
        new(text.Where(tecken => !char.IsWhiteSpace(tecken)).Select(char.ToUpperInvariant).ToArray());

    private static double Avstand(RitningsTextElement a, RitningsTextElement b)
    {
        var dx = a.X + a.Bredd / 2 - (b.X + b.Bredd / 2);
        var dy = a.Y + a.Hojd / 2 - (b.Y + b.Hojd / 2);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
