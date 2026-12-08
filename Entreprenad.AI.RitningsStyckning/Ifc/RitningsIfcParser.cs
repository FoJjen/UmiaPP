using System.Globalization;
using Entreprenad.AI.RitningsStyckning.Modeller;

namespace Entreprenad.AI.RitningsStyckning.Ifc;

/// <summary>En komponent i IFC-modellen, används för kontroll mot ritningarnas littera.</summary>
/// <param name="Plan">Våningsplanet komponenten ligger på, tom om det saknas.</param>
/// <param name="Littera">Littera enligt typen, t.ex. FD1. Tom om den saknas.</param>
/// <param name="Namn">Benämningen i styckningslistan.</param>
public sealed record IfcKomponent(string Plan, string Littera, string Namn);

/// <summary>Resultat från IFC-läsaren.</summary>
/// <param name="Resultat">Rå styckningslista utan tillämpade regler. Radernas ritning är planets namn.</param>
/// <param name="Info">Kort beskrivning av vad som lästes ur modellen.</param>
/// <param name="Komponenter">Alla komponenter, en post per förekomst.</param>
/// <param name="Planer">Namnen på modellens våningsplan.</param>
/// <param name="Systemkoder">Systemens kortkoder, t.ex. T och F. Kanalmärkningar på ritningar börjar med dem.</param>
public sealed record IfcAvlasning(
    StyckningsListaResultat Resultat,
    string Info,
    IReadOnlyList<IfcKomponent> Komponenter,
    IReadOnlyList<string> Planer,
    IReadOnlyList<string> Systemkoder);

/// <summary>
/// Läser material direkt ur en IFC-modell (.ifc). Avläsningen är deterministisk och använder ingen språkmodell.
/// </summary>
/// <remarks>
/// Kanaler och detaljer mäts ur geometrin: varje del är ett öppet skal där de fria kantslingorna är
/// anslutningsändarna. Det fungerar även när exporten saknar egenskaper (property sets), vilket är
/// fallet för MagiCAD-exporter i IFC2X3. Komponenter räknas per typnamn.
/// </remarks>
public sealed class RitningsIfcParser
{
    /// <summary>Källa på rader som är uppmätta ur modellens geometri.</summary>
    public const string KallaGeometri = "IFC-geometri";

    /// <summary>Källa på rader som är räknade per typ i modellen.</summary>
    public const string KallaTyp = "IFC-typ";

    private static readonly CultureInfo Sv = CultureInfo.GetCultureInfo("sv-SE");
    private static readonly double[] StandardVinklar = [15, 30, 45, 60, 90];

    private static readonly string[] SegmentTyper = ["IFCFLOWSEGMENT", "IFCDUCTSEGMENT", "IFCPIPESEGMENT"];
    private static readonly string[] DetaljTyper = ["IFCFLOWFITTING", "IFCDUCTFITTING", "IFCPIPEFITTING"];

    private static readonly string[] KomponentTyper =
    [
        "IFCFLOWTERMINAL", "IFCAIRTERMINAL", "IFCSANITARYTERMINAL",
        "IFCFLOWCONTROLLER", "IFCDAMPER", "IFCVALVE", "IFCAIRTERMINALBOX",
        "IFCFLOWTREATMENTDEVICE", "IFCDUCTSILENCER", "IFCFILTER",
        "IFCFLOWMOVINGDEVICE", "IFCFAN", "IFCPUMP",
        "IFCENERGYCONVERSIONDEVICE", "IFCUNITARYEQUIPMENT", "IFCCOIL", "IFCAIRTOAIRHEATRECOVERY",
        "IFCFLOWSTORAGEDEVICE", "IFCTANK",
        "IFCBUILDINGELEMENTPROXY"
    ];

    private static readonly Dictionary<string, string> Oversattningar = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bend"] = "Böj",
        ["T-branch"] = "Avstick",
        ["Reducer/Expander"] = "Dimensionsförändring",
        ["Plug"] = "Ändlock",
        ["Outlet"] = "Påstick"
    };

    /// <summary>Sant om sökvägen pekar på en IFC-fil.</summary>
    public static bool ArIfcFil(string sokvag) =>
        string.Equals(Path.GetExtension(sokvag), ".ifc", StringComparison.OrdinalIgnoreCase);

    /// <summary>Läser en IFC-fil till en rå styckningslista. Regelmotorn körs inte här.</summary>
    /// <param name="ifcSokvag">Sökväg till IFC-filen.</param>
    /// <exception cref="FileNotFoundException">Om filen saknas.</exception>
    /// <exception cref="InvalidDataException">Om filen inte går att tolka som IFC.</exception>
    public IfcAvlasning LasFil(string ifcSokvag)
    {
        if (!File.Exists(ifcSokvag))
            throw new FileNotFoundException("IFC-filen hittades inte.", ifcSokvag);

        var fil = StepFil.Las(ifcSokvag);
        var resultat = new StyckningsListaResultat
        {
            Ritningsnummer = Path.GetFileNameWithoutExtension(ifcSokvag),
            Avlasningsmetod = Avlasningsmetod.Ifc
        };

        var lasning = new Lasning(fil, LangdenhetMm(fil, resultat.OsakraAvlasningar), resultat.OsakraAvlasningar);
        foreach (var post in SegmentTyper.SelectMany(fil.AvTyp))
            lasning.LasSegment(post);
        foreach (var post in DetaljTyper.SelectMany(fil.AvTyp))
            lasning.LasDetalj(post);
        foreach (var post in KomponentTyper.SelectMany(fil.AvTyp))
            lasning.LasKomponent(post);
        lasning.LasIsolering();
        lasning.Avsluta();

        resultat.MaterialRader.AddRange(lasning.Segment
            .OrderBy(rad => rad.Ritning, StringComparer.Ordinal)
            .ThenBy(rad => rad.Benamning, StringComparer.Ordinal)
            .ThenBy(rad => rad.Dimension1 ?? double.MaxValue)
            .ThenBy(rad => rad.Dimension2 ?? 0)
            .ThenByDescending(rad => rad.Mangd));
        resultat.MaterialRader.AddRange(lasning.Ovriga
            .OrderBy(rad => rad.Ritning, StringComparer.Ordinal)
            .ThenBy(rad => rad.Typ)
            .ThenBy(rad => rad.Benamning, StringComparer.Ordinal)
            .ThenBy(rad => rad.Dimension1 ?? double.MaxValue)
            .ThenBy(rad => rad.Dimension2 ?? 0));

        var schema = string.IsNullOrWhiteSpace(fil.Schema) ? string.Empty : $" ({fil.Schema})";
        var info = $"IFC-modell{schema}: {lasning.AntalSegment} kanalsegment, {lasning.AntalDetaljer} detaljer, {lasning.AntalKomponenter} komponenter";
        var planer = fil.AvTyp("IFCBUILDINGSTOREY")
            .Select(vaning => Forsta(vaning.Text(2), vaning.Text(7)))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var systemkoder = fil.AvTyp("IFCSYSTEM")
            .Select(system => Forsta(system.Text(3)))
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new IfcAvlasning(resultat, info, lasning.Komponenter, planer, systemkoder);
    }

    /// <summary>Antal mm per längdenhet enligt projektets enhetstilldelning.</summary>
    private static double LangdenhetMm(StepFil fil, List<string> osakra)
    {
        foreach (var projekt in fil.AvTyp("IFCPROJECT"))
        {
            foreach (var enhetRef in fil.Hamta(projekt.Ref(8))?.Lista(0) ?? [])
            {
                var enhet = fil.Hamta(enhetRef);
                if (enhet?[1] is StepEnum { Namn: "LENGTHUNIT" } && EnhetMm(fil, enhet) is double mm)
                    return mm;
            }
        }

        osakra.Add("Längdenheten kunde inte läsas ur IFC-filen. Millimeter har antagits.");
        return 1;
    }

    private static double? EnhetMm(StepFil fil, StepPost enhet)
    {
        if (enhet.Typ == "IFCSIUNIT")
        {
            return (enhet[2] as StepEnum)?.Namn switch
            {
                null => 1000,
                "MILLI" => 1,
                "CENTI" => 10,
                "DECI" => 100,
                _ => null
            };
        }

        // T.ex. tum eller fot: IFCCONVERSIONBASEDUNIT pekar på ett mätvärde i en SI-enhet.
        if (enhet.Typ == "IFCCONVERSIONBASEDUNIT" && fil.Hamta(enhet.Ref(3)) is { } matvarde &&
            matvarde.Tal(0) is double faktor && fil.Hamta(matvarde.Ref(1)) is { Typ: "IFCSIUNIT" } bas &&
            EnhetMm(fil, bas) is double basMm)
            return faktor * basMm;

        return null;
    }

    private static Dictionary<int, StepPost> TyperPerObjekt(StepFil fil)
    {
        var typer = new Dictionary<int, StepPost>();
        foreach (var relation in fil.AvTyp("IFCRELDEFINESBYTYPE"))
        {
            if (fil.Hamta(relation.Ref(5)) is not { } typ)
                continue;
            foreach (var objekt in relation.Lista(4))
            {
                if (objekt is StepRef referens)
                    typer[referens.Id] = typ;
            }
        }

        return typer;
    }

    /// <summary>Våningsplanets namn per objekt, enligt modellens rumsliga struktur.</summary>
    private static Dictionary<int, string> PlanPerObjekt(StepFil fil)
    {
        var plan = new Dictionary<int, string>();
        foreach (var relation in fil.AvTyp("IFCRELCONTAINEDINSPATIALSTRUCTURE"))
        {
            if (fil.Hamta(relation.Ref(5)) is not { Typ: "IFCBUILDINGSTOREY" } vaning ||
                Forsta(vaning.Text(2), vaning.Text(7)) is not { } namn)
                continue;
            foreach (var objekt in relation.Lista(4))
            {
                if (objekt is StepRef referens)
                    plan[referens.Id] = namn;
            }
        }

        return plan;
    }

    private static string? Forsta(params string?[] kandidater) =>
        kandidater.FirstOrDefault(kandidat => !string.IsNullOrWhiteSpace(kandidat))?.Trim();

    private static string Sammansatt(params string?[] delar) =>
        string.Join(" ", delar.Where(del => !string.IsNullOrWhiteSpace(del)).Select(del => del!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));

    private static string MedSerie(string namn, string? serie) =>
        string.IsNullOrWhiteSpace(serie) ? namn : $"{namn} – {serie.Trim()}";

    private static double Avrunda(double mm) => Math.Round(mm, MidpointRounding.AwayFromZero);

    private static double Standardvinkel(double vinkel)
    {
        foreach (var standard in StandardVinklar)
        {
            if (Math.Abs(vinkel - standard) <= 1)
                return standard;
        }

        return Math.Round(vinkel, MidpointRounding.AwayFromZero);
    }

    private static bool SammaTvarsnitt(Oppning a, Oppning b) =>
        a.Form == b.Form && Math.Abs(a.Matt1 - b.Matt1) <= 0.5 && Math.Abs(a.Matt2 - b.Matt2) <= 0.5;

    /// <summary>Tillstånd för en avläsning av en fil.</summary>
    private sealed class Lasning(StepFil fil, double mm, List<string> osakra)
    {
        private readonly Dictionary<int, StepPost> _typer = TyperPerObjekt(fil);
        private readonly Dictionary<int, string> _plan = PlanPerObjekt(fil);
        private readonly Dictionary<int, (double? Dim1, double? Dim2, double? LangdM)> _matt = [];
        private readonly Dictionary<(string, MaterialTyp, string, double?, double?, string), MaterialRad> _grupper = [];
        private int _omatbaraSegment;
        private int _okandaTvarsnitt;
        private int _flexSegment;
        private int _osakraDetaljer;
        private int _isoleringIStyck;
        private int _okoppladIsolering;

        /// <summary>Raka kanaler, summerade per benämning och dimension.</summary>
        public List<MaterialRad> Segment { get; } = [];

        /// <summary>Antal kanalsegment i modellen, före summering.</summary>
        public int AntalSegment { get; private set; }

        /// <summary>Detaljer, komponenter och isolering, summerade per benämning och dimension.</summary>
        public List<MaterialRad> Ovriga { get; } = [];

        public int AntalDetaljer { get; private set; }

        public int AntalKomponenter { get; private set; }

        /// <summary>Alla komponenter med plan och littera, en post per förekomst.</summary>
        public List<IfcKomponent> Komponenter { get; } = [];

        private string Plan(int objektId) => _plan.GetValueOrDefault(objektId, string.Empty);

        public void LasSegment(StepPost post)
        {
            var typ = _typer.GetValueOrDefault(post.Id);
            var rad = new MaterialRad
            {
                Typ = MaterialTyp.RakKanal,
                Benamning = Forsta(typ?.Text(2), post.Text(2), post.Text(3)) ?? "Kanal",
                Ritning = Plan(post.Id),
                Enhet = "m",
                Kalla = KallaGeometri
            };

            var oppningar = IfcGeometri.HittaOppningar(fil, post, mm);
            if (oppningar.Count == 2 && SammaTvarsnitt(oppningar[0], oppningar[1]))
            {
                rad.Mangd = Math.Round((oppningar[1].Centrum - oppningar[0].Centrum).Langd / 1000, 3, MidpointRounding.AwayFromZero);
                if (oppningar[0].Form == OppningsForm.Okand)
                {
                    rad.Sakerhet = 0.5;
                    _okandaTvarsnitt++;
                }
                else
                {
                    rad.Dimension1 = Avrunda(oppningar[0].Matt1);
                    if (oppningar[0].Form == OppningsForm.Rektangular)
                        rad.Dimension2 = Avrunda(oppningar[0].Matt2);
                }

                if ((typ?.SistaEnum ?? post.SistaEnum) == "FLEXIBLESEGMENT")
                {
                    rad.Sakerhet = Math.Min(rad.Sakerhet, 0.7);
                    _flexSegment++;
                }
            }
            else
            {
                rad.Sakerhet = 0;
                _omatbaraSegment++;
            }

            _matt[post.Id] = (rad.Dimension1, rad.Dimension2, rad.Mangd > 0 ? rad.Mangd : null);
            AntalSegment++;
            var befintlig = Segment.FirstOrDefault(annan =>
                annan.Ritning == rad.Ritning &&
                annan.Benamning == rad.Benamning && annan.Dimension1 == rad.Dimension1 && annan.Dimension2 == rad.Dimension2);
            if (befintlig is null)
            {
                Segment.Add(rad);
            }
            else
            {
                befintlig.Mangd += rad.Mangd;
                befintlig.Sakerhet = Math.Min(befintlig.Sakerhet, rad.Sakerhet);
            }
        }

        public void LasDetalj(StepPost post)
        {
            AntalDetaljer++;
            var typ = _typer.GetValueOrDefault(post.Id);
            var slag = typ?.SistaEnum ?? post.SistaEnum;
            var serie = typ?.Text(2);
            var oppningar = IfcGeometri.HittaOppningar(fil, post, mm);
            var rad = new MaterialRad { Mangd = 1, Enhet = "st", Kalla = KallaGeometri, Ritning = Plan(post.Id) };

            switch (slag)
            {
                case "BEND":
                    rad.Typ = MaterialTyp.Bojd;
                    var vinkel = oppningar.Count == 2 ? IfcGeometri.VinkelMellan(oppningar[0], oppningar[1]) : 0;
                    if (vinkel >= 1)
                    {
                        rad.Benamning = MedSerie($"Böj {Standardvinkel(vinkel).ToString("0.#", Sv)}°", serie);
                    }
                    else
                    {
                        rad.Benamning = MedSerie("Böj", serie);
                        rad.Sakerhet = 0.5;
                    }

                    if (oppningar.Count > 0)
                        SattTvarsnitt(rad, oppningar[0]);
                    break;

                case "JUNCTION":
                    // Benämningen sätts av regelmotorn till T-rör eller sadelavstick utifrån Dimension2.
                    rad.Typ = MaterialTyp.Avstick;
                    rad.Benamning = "Avstick";
                    if (!MatAvstick(oppningar, rad))
                    {
                        rad.Sakerhet = 0.5;
                        if (oppningar.Count > 0)
                        {
                            rad.Dimension1 = Matt(oppningar[0], rad);
                            rad.Dimension2 = Matt(oppningar[^1], rad);
                        }
                    }
                    break;

                case "TRANSITION":
                    rad.Typ = MaterialTyp.Ovrigt;
                    rad.Benamning = MedSerie("Dimensionsförändring", serie);
                    if (oppningar.Count == 2)
                    {
                        rad.Dimension1 = Matt(oppningar[0], rad);
                        rad.Dimension2 = Matt(oppningar[1], rad);
                    }
                    else
                    {
                        rad.Sakerhet = 0.5;
                    }
                    break;

                default:
                    rad.Typ = MaterialTyp.Ovrigt;
                    var beskrivning = Forsta(post.Text(3), post.Text(2));
                    rad.Benamning = MedSerie(
                        beskrivning is null ? slag ?? "Kanaldetalj" : Oversattningar.GetValueOrDefault(beskrivning, beskrivning),
                        serie);
                    if (oppningar.Count > 0)
                        SattTvarsnitt(rad, oppningar[0]);
                    else
                        rad.Kalla = KallaTyp;
                    break;
            }

            if (rad.Sakerhet < 1)
                _osakraDetaljer++;
            _matt[post.Id] = (rad.Dimension1, rad.Dimension2, null);
            LaggTill(rad);
        }

        public void LasKomponent(StepPost post)
        {
            AntalKomponenter++;
            var typ = _typer.GetValueOrDefault(post.Id);

            // Typens beskrivning är littera (t.ex. FD1) och typens namn produkten (t.ex. GPDB-160-C).
            var namn = typ is not null ? Sammansatt(typ.Text(3), typ.Text(2)) : Sammansatt(post.Text(2), post.Text(3));
            if (namn.Length == 0)
                namn = Forsta(post.Text(3), post.Text(2)) ?? post.Typ;
            Komponenter.Add(new IfcKomponent(Plan(post.Id), typ?.Text(3)?.Trim() ?? string.Empty, namn));
            LaggTill(new MaterialRad { Typ = MaterialTyp.Komponent, Benamning = namn, Mangd = 1, Enhet = "st", Kalla = KallaTyp, Ritning = Plan(post.Id) });
        }

        /// <summary>Isolering räknas på den kanal eller detalj som den är kopplad till i modellen.</summary>
        public void LasIsolering()
        {
            var kopplade = new HashSet<int>();
            foreach (var relation in fil.AvTyp("IFCRELCOVERSBLDGELEMENTS"))
            {
                foreach (var argument in relation.Lista(5))
                {
                    if (fil.Hamta(argument) is not { Typ: "IFCCOVERING" } isolering || !ArIsolering(isolering) || !kopplade.Add(isolering.Id))
                        continue;

                    var typ = _typer.GetValueOrDefault(isolering.Id);
                    var rad = new MaterialRad
                    {
                        Typ = MaterialTyp.Ovrigt,
                        Benamning = Sammansatt("Isolering", typ?.Text(3), typ?.Text(2)),
                        Ritning = relation.Ref(4) is StepRef buren && Plan(buren.Id).Length > 0 ? Plan(buren.Id) : Plan(isolering.Id),
                        Mangd = 1,
                        Enhet = "st",
                        Kalla = KallaTyp
                    };
                    if (relation.Ref(4) is StepRef barare && _matt.TryGetValue(barare.Id, out var matt))
                    {
                        rad.Dimension1 = matt.Dim1;
                        rad.Dimension2 = matt.Dim2;
                        if (matt.LangdM is double langd)
                        {
                            rad.Mangd = langd;
                            rad.Enhet = "m";
                            rad.Kalla = KallaGeometri;
                        }
                    }

                    if (rad.Enhet == "st")
                        _isoleringIStyck++;
                    LaggTill(rad);
                }
            }

            _okoppladIsolering = fil.AvTyp("IFCCOVERING").Count(ArIsolering) - kopplade.Count;
        }

        /// <summary>Avrundar summerade längder och lägger till samlade anmärkningar.</summary>
        public void Avsluta()
        {
            foreach (var rad in Segment.Concat(Ovriga).Where(rad => rad.Enhet == "m"))
                rad.Mangd = Math.Round(rad.Mangd, 3, MidpointRounding.AwayFromZero);

            if (Segment.Count == 0 && Ovriga.Count == 0)
                osakra.Add("IFC-filen innehåller inga kanaler, rör eller komponenter som kunde läsas.");
            if (_omatbaraSegment > 0)
                osakra.Add($"{_omatbaraSegment} kanalsegment har en geometri som inte kunde mätas. Längd och dimension saknas på de raderna.");
            if (_okandaTvarsnitt > 0)
                osakra.Add($"{_okandaTvarsnitt} kanalsegment har ett tvärsnitt som varken är runt eller rektangulärt. Dimension saknas på de raderna.");
            if (_flexSegment > 0)
                osakra.Add($"{_flexSegment} flexkanaler är mätta som rak sträcka mellan ändarna. Verklig längd kan vara större.");
            if (_osakraDetaljer > 0)
                osakra.Add($"{_osakraDetaljer} detaljer har en geometri som inte kunde tolkas säkert. Kontrollera dimensionerna på rader med låg säkerhet.");
            if (_isoleringIStyck > 0)
                osakra.Add($"{_isoleringIStyck} isoleringar sitter på detaljer eller komponenter och anges i antal, inte i längd.");
            if (_okoppladIsolering > 0)
                osakra.Add($"{_okoppladIsolering} isoleringar saknar koppling till en kanal i modellen och är inte medräknade.");
        }

        private static bool ArIsolering(StepPost isolering) => isolering.SistaEnum == "INSULATION";

        /// <summary>Öppningens huvudmått i hela mm. Okänd form sänker radens säkerhet.</summary>
        private static double Matt(Oppning oppning, MaterialRad rad)
        {
            if (oppning.Form == OppningsForm.Okand)
                rad.Sakerhet = Math.Min(rad.Sakerhet, 0.5);
            return Avrunda(oppning.Matt1);
        }

        private static void SattTvarsnitt(MaterialRad rad, Oppning oppning)
        {
            rad.Dimension1 = Matt(oppning, rad);
            if (oppning.Form == OppningsForm.Rektangular)
                rad.Dimension2 = Avrunda(oppning.Matt2);
        }

        /// <summary>Sant när öppningens kant följer mantelytan på en rund kanal i stället för att ligga i ett plan.</summary>
        private static bool ArSadel(Oppning oppning) => oppning.Djup > Math.Max(0.5, 0.005 * oppning.Matt1);

        /// <summary>
        /// Mäter ett avstick. Grenen känns igen på sin sadelformade kant mot huvudkanalen. Finns genomloppets
        /// ändar i geometrin (T-rör) ger de huvuddimensionen. Annars (påstick) räknas den ur sadelkantens djup:
        /// en gren med radie r på en kanal med radie R ger djupet s = R − √(R² − r²), alltså 2R = (s² + r²) / s.
        /// </summary>
        /// <returns>Falskt om geometrin inte följer något av de kända mönstren.</returns>
        private static bool MatAvstick(List<Oppning> oppningar, MaterialRad rad)
        {
            var sadlar = oppningar.Where(ArSadel).ToList();
            var plana = oppningar.Where(oppning => !ArSadel(oppning)).ToList();

            if (sadlar.Count == 1 && sadlar[0].Form == OppningsForm.Rund)
            {
                var sadel = sadlar[0];

                // Grenens fria ände har samma dimension och riktning som sadelkanten.
                var grenande = plana.FirstOrDefault(oppning =>
                    oppning.Form == OppningsForm.Rund &&
                    Math.Abs(oppning.Matt1 - sadel.Matt1) <= 0.5 &&
                    IfcGeometri.VinkelMellan(oppning, sadel) <= 5);
                var genomlopp = plana.Where(oppning => !ReferenceEquals(oppning, grenande)).ToList();

                rad.Dimension2 = Avrunda(sadel.Matt1);
                var radie = sadel.Matt1 / 2;
                rad.Dimension1 = genomlopp.Count > 0
                    ? genomlopp.Max(oppning => Matt(oppning, rad))
                    : Avrunda((sadel.Djup * sadel.Djup + radie * radie) / sadel.Djup);
                return true;
            }

            if (sadlar.Count == 0 && plana.Count == 3)
            {
                var (genomlopp1, genomlopp2, gren) = DelaAvstick(plana);
                rad.Dimension1 = Math.Max(Matt(genomlopp1, rad), Matt(genomlopp2, rad));
                rad.Dimension2 = Matt(gren, rad);
                return true;
            }

            return false;
        }

        /// <summary>Genomloppet är de två öppningar vars plan är mest parallella, den tredje är grenen.</summary>
        private static (Oppning Genomlopp1, Oppning Genomlopp2, Oppning Gren) DelaAvstick(List<Oppning> oppningar)
        {
            var bast = (A: 0, B: 1, Gren: 2);
            var minstaVinkel = double.MaxValue;
            foreach (var (a, b, gren) in new[] { (0, 1, 2), (0, 2, 1), (1, 2, 0) })
            {
                var vinkel = IfcGeometri.VinkelMellan(oppningar[a], oppningar[b]);
                if (vinkel < minstaVinkel - 1e-6)
                {
                    minstaVinkel = vinkel;
                    bast = (a, b, gren);
                }
            }

            return (oppningar[bast.A], oppningar[bast.B], oppningar[bast.Gren]);
        }

        private void LaggTill(MaterialRad rad)
        {
            var nyckel = (rad.Ritning, rad.Typ, rad.Benamning, rad.Dimension1, rad.Dimension2, rad.Enhet);
            if (_grupper.TryGetValue(nyckel, out var befintlig))
            {
                befintlig.Mangd += rad.Mangd;
                befintlig.Sakerhet = Math.Min(befintlig.Sakerhet, rad.Sakerhet);
            }
            else
            {
                _grupper[nyckel] = rad;
                Ovriga.Add(rad);
            }
        }
    }
}
