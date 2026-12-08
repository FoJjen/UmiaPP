namespace Entreprenad.AI.RitningsStyckning.Ifc;

/// <summary>Punkt eller riktning i rummet, i mm för punkter.</summary>
internal readonly record struct Vektor3(double X, double Y, double Z)
{
    public double Langd => Math.Sqrt(X * X + Y * Y + Z * Z);

    public static Vektor3 operator +(Vektor3 a, Vektor3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static Vektor3 operator -(Vektor3 a, Vektor3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Vektor3 operator *(Vektor3 a, double faktor) => new(a.X * faktor, a.Y * faktor, a.Z * faktor);

    public static double Skalar(Vektor3 a, Vektor3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    public static Vektor3 Kryss(Vektor3 a, Vektor3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    public Vektor3 Normerad() => Langd > 1e-12 ? this * (1 / Langd) : this;
}

/// <summary>Affin transformation: tre axlar (som får vara skalade) och ett origo.</summary>
internal readonly record struct Transform(Vektor3 X, Vektor3 Y, Vektor3 Z, Vektor3 Origo)
{
    public static Transform Identitet { get; } = new(new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), default);

    public Vektor3 Punkt(Vektor3 p) => Origo + X * p.X + Y * p.Y + Z * p.Z;

    private Vektor3 Riktning(Vektor3 v) => X * v.X + Y * v.Y + Z * v.Z;

    /// <summary>Sammansatt transformation där <paramref name="inre"/> tillämpas först.</summary>
    public Transform Efter(Transform inre) =>
        new(Riktning(inre.X), Riktning(inre.Y), Riktning(inre.Z), Punkt(inre.Origo));
}

/// <summary>Formen på en öppning i en kanaldel.</summary>
internal enum OppningsForm
{
    Rund,
    Rektangular,
    Okand
}

/// <summary>
/// En öppen ände på en kanaldel. <paramref name="Matt1"/> är diametern för runda öppningar
/// och längsta sidan för rektangulära, <paramref name="Matt2"/> är kortaste sidan (0 för runda).
/// <paramref name="Djup"/> är kantens utsträckning längs normalen: 0 för en plan ände och större än 0
/// när kanten följer mantelytan på en rund kanal (sadelanslutning).
/// </summary>
internal sealed record Oppning(OppningsForm Form, double Matt1, double Matt2, Vektor3 Centrum, Vektor3 Normal, double Djup);

/// <summary>
/// Läser ytmodeller ur IFC-geometrin och hittar delarnas öppningar. En kanaldel exporteras som ett
/// öppet skal, och varje fri kantslinga i skalet är en anslutningsände.
/// </summary>
internal static class IfcGeometri
{
    private const int MaxDjup = 16;
    private const double SvetsToleransMm = 0.01;

    private static readonly HashSet<string> EjKroppar =
        new(StringComparer.OrdinalIgnoreCase) { "Axis", "Box", "FootPrint", "Annotation", "Clearance", "CoG" };

    /// <summary>Hittar öppningarna i en produkts kroppsgeometri.</summary>
    /// <param name="fil">IFC-filen.</param>
    /// <param name="produkt">Produkten, t.ex. en IFCFLOWSEGMENT.</param>
    /// <param name="mmPerEnhet">Antal mm per längdenhet i filen.</param>
    public static List<Oppning> HittaOppningar(StepFil fil, StepPost produkt, double mmPerEnhet)
    {
        var ytor = new List<List<Vektor3>>();
        foreach (var argument in fil.Hamta(produkt.Ref(6))?.Lista(2) ?? [])
        {
            var representation = fil.Hamta(argument);
            if (representation is null || (representation.Text(1) is string identifierare && EjKroppar.Contains(identifierare)))
                continue;
            foreach (var objekt in representation.Lista(3))
                SamlaYtor(fil, fil.Hamta(objekt), Transform.Identitet, mmPerEnhet, ytor, 0);
        }

        return Oppningar(ytor);
    }

    /// <summary>Vinkeln i grader mellan två öppningars plan, 0–90.</summary>
    public static double VinkelMellan(Oppning a, Oppning b)
    {
        var cosinus = Math.Abs(Vektor3.Skalar(a.Normal.Normerad(), b.Normal.Normerad()));
        return Math.Acos(Math.Clamp(cosinus, 0, 1)) * 180 / Math.PI;
    }

    private static void SamlaYtor(StepFil fil, StepPost? post, Transform transform, double mm, List<List<Vektor3>> ytor, int djup)
    {
        if (post is null || djup > MaxDjup)
            return;

        switch (post.Typ)
        {
            case "IFCMAPPEDITEM":
            {
                var karta = fil.Hamta(post.Ref(0));
                var mappad = fil.Hamta(karta?.Ref(1));
                if (karta is null || mappad is null)
                    return;
                var inre = transform
                    .Efter(Operator(fil, fil.Hamta(post.Ref(1)), mm))
                    .Efter(Placering(fil, fil.Hamta(karta.Ref(0)), mm));
                foreach (var objekt in mappad.Lista(3))
                    SamlaYtor(fil, fil.Hamta(objekt), inre, mm, ytor, djup + 1);
                break;
            }
            case "IFCSHELLBASEDSURFACEMODEL":
            case "IFCFACEBASEDSURFACEMODEL":
            case "IFCOPENSHELL":
            case "IFCCLOSEDSHELL":
            case "IFCCONNECTEDFACESET":
                foreach (var del in post.Lista(0))
                    SamlaYtor(fil, fil.Hamta(del), transform, mm, ytor, djup + 1);
                break;
            case "IFCFACETEDBREP":
            case "IFCFACETEDBREPWITHVOIDS":
                SamlaYtor(fil, fil.Hamta(post.Ref(0)), transform, mm, ytor, djup + 1);
                break;
            case "IFCFACE":
                foreach (var grans in post.Lista(0))
                {
                    var slinga = fil.Hamta(fil.Hamta(grans)?.Ref(0));
                    if (slinga?.Typ != "IFCPOLYLOOP")
                        continue;
                    var punkter = new List<Vektor3>();
                    foreach (var punktRef in slinga.Lista(0))
                    {
                        if (Punkt(fil.Hamta(punktRef), mm) is Vektor3 punkt)
                            punkter.Add(transform.Punkt(punkt));
                    }
                    if (punkter.Count >= 3)
                        ytor.Add(punkter);
                }
                break;
        }
    }

    private static Vektor3? Punkt(StepPost? post, double mm) =>
        Koordinater(post) is Vektor3 punkt ? punkt * mm : null;

    private static Vektor3? Koordinater(StepPost? post)
    {
        var varden = post?.Lista(0);
        if (varden is null || varden.Count < 2 || varden[0] is not double x || varden[1] is not double y)
            return null;
        return new Vektor3(x, y, varden.Count > 2 && varden[2] is double z ? z : 0);
    }

    private static Transform Placering(StepFil fil, StepPost? post, double mm)
    {
        if (post?.Typ != "IFCAXIS2PLACEMENT3D")
            return Transform.Identitet;
        var z = (Koordinater(fil.Hamta(post.Ref(1))) ?? new Vektor3(0, 0, 1)).Normerad();
        var x = Vinkelrat(Koordinater(fil.Hamta(post.Ref(2))) ?? new Vektor3(1, 0, 0), z);
        return new Transform(x, Vektor3.Kryss(z, x), z, Punkt(fil.Hamta(post.Ref(0)), mm) ?? default);
    }

    private static Transform Operator(StepFil fil, StepPost? post, double mm)
    {
        if (post is null || !post.Typ.StartsWith("IFCCARTESIANTRANSFORMATIONOPERATOR3D", StringComparison.Ordinal))
            return Transform.Identitet;
        var x = (Koordinater(fil.Hamta(post.Ref(0))) ?? new Vektor3(1, 0, 0)).Normerad();
        var y = Vinkelrat(Koordinater(fil.Hamta(post.Ref(1))) ?? new Vektor3(0, 1, 0), x);
        var z = Koordinater(fil.Hamta(post.Ref(4)))?.Normerad() ?? Vektor3.Kryss(x, y);
        var skala1 = post.Tal(3) ?? 1;
        var skala2 = post.Tal(5) ?? skala1;
        var skala3 = post.Tal(6) ?? skala1;
        return new Transform(x * skala1, y * skala2, z * skala3, Punkt(fil.Hamta(post.Ref(2)), mm) ?? default);
    }

    /// <summary>Den del av <paramref name="riktning"/> som är vinkelrät mot <paramref name="axel"/>, normerad.</summary>
    private static Vektor3 Vinkelrat(Vektor3 riktning, Vektor3 axel)
    {
        foreach (var kandidat in new Vektor3[] { riktning, new(1, 0, 0), new(0, 1, 0), new(0, 0, 1) })
        {
            var vinkelrat = kandidat - axel * Vektor3.Skalar(kandidat, axel);
            if (vinkelrat.Langd > 1e-6)
                return vinkelrat.Normerad();
        }

        return new Vektor3(1, 0, 0);
    }

    /// <summary>Hittar fria kantslingor: kanter som bara tillhör en yta bildar öppningarnas omkrets.</summary>
    internal static List<Oppning> Oppningar(List<List<Vektor3>> ytor)
    {
        var index = new Dictionary<(long, long, long), int>();
        var punkter = new List<Vektor3>();
        var kanter = new Dictionary<(int, int), int>();
        var ordning = new List<(int A, int B)>();

        int Id(Vektor3 p)
        {
            var nyckel = ((long)Math.Round(p.X / SvetsToleransMm), (long)Math.Round(p.Y / SvetsToleransMm), (long)Math.Round(p.Z / SvetsToleransMm));
            if (!index.TryGetValue(nyckel, out var id))
            {
                index[nyckel] = id = punkter.Count;
                punkter.Add(p);
            }
            return id;
        }

        foreach (var yta in ytor)
        {
            var ids = yta.Select(Id).ToList();
            for (var i = 0; i < ids.Count; i++)
            {
                var a = ids[i];
                var b = ids[(i + 1) % ids.Count];
                if (a == b)
                    continue;
                var kant = Kant(a, b);
                if (kanter.TryGetValue(kant, out var antal))
                {
                    kanter[kant] = antal + 1;
                }
                else
                {
                    kanter[kant] = 1;
                    ordning.Add(kant);
                }
            }
        }

        var fria = ordning.Where(kant => kanter[kant] == 1).ToList();
        var grannar = new Dictionary<int, List<int>>();
        foreach (var (a, b) in fria)
        {
            LaggTillGranne(grannar, a, b);
            LaggTillGranne(grannar, b, a);
        }

        var anvanda = new HashSet<(int, int)>();
        var oppningar = new List<Oppning>();
        foreach (var start in fria)
        {
            if (!anvanda.Add(start))
                continue;
            var slinga = new List<int> { start.A, start.B };
            var aktuell = start.B;
            var sluten = false;
            while (true)
            {
                var nasta = -1;
                foreach (var granne in grannar[aktuell])
                {
                    if (anvanda.Add(Kant(aktuell, granne)))
                    {
                        nasta = granne;
                        break;
                    }
                }

                if (nasta < 0)
                    break;
                if (nasta == start.A)
                {
                    sluten = true;
                    break;
                }

                slinga.Add(nasta);
                aktuell = nasta;
            }

            if (sluten && slinga.Count >= 3)
                oppningar.Add(Klassificera(slinga.Select(i => punkter[i]).ToList()));
        }

        return oppningar
            .OrderByDescending(o => o.Matt1)
            .ThenBy(o => o.Centrum.X)
            .ThenBy(o => o.Centrum.Y)
            .ThenBy(o => o.Centrum.Z)
            .ToList();
    }

    private static (int A, int B) Kant(int a, int b) => a < b ? (a, b) : (b, a);

    private static void LaggTillGranne(Dictionary<int, List<int>> grannar, int fran, int till)
    {
        if (!grannar.TryGetValue(fran, out var lista))
            grannar[fran] = lista = [];
        lista.Add(till);
    }

    private static Oppning Klassificera(List<Vektor3> punkter)
    {
        var centrum = default(Vektor3);
        foreach (var punkt in punkter)
            centrum += punkt;
        centrum *= 1.0 / punkter.Count;

        var normal = default(Vektor3);
        for (var i = 0; i < punkter.Count; i++)
            normal += Vektor3.Kryss(punkter[i] - centrum, punkter[(i + 1) % punkter.Count] - centrum);
        normal = normal.Normerad();

        // Radien mäts vinkelrätt mot normalen, så att även en sadelformad kant runt en rund gren blir en cirkel.
        var radier = new List<double>(punkter.Count);
        var lagst = double.MaxValue;
        var hogst = double.MinValue;
        foreach (var punkt in punkter)
        {
            var franCentrum = punkt - centrum;
            var hojd = Vektor3.Skalar(franCentrum, normal);
            radier.Add((franCentrum - normal * hojd).Langd);
            lagst = Math.Min(lagst, hojd);
            hogst = Math.Max(hogst, hojd);
        }

        var djup = hogst - lagst;
        var medel = radier.Average();
        if (punkter.Count >= 6 && radier.Max() - radier.Min() <= 0.02 * medel + 0.05)
            return new Oppning(OppningsForm.Rund, 2 * medel, 0, centrum, normal, djup);

        var horn = new List<Vektor3>();
        for (var i = 0; i < punkter.Count; i++)
        {
            var in1 = punkter[i] - punkter[(i - 1 + punkter.Count) % punkter.Count];
            var ut = punkter[(i + 1) % punkter.Count] - punkter[i];
            if (Vektor3.Kryss(in1, ut).Langd > 1e-3 * in1.Langd * ut.Langd)
                horn.Add(punkter[i]);
        }

        if (horn.Count == 4)
        {
            var sida1 = horn[1] - horn[0];
            var sida2 = horn[2] - horn[1];
            var a = sida1.Langd;
            var b = sida2.Langd;
            var ratVinkel = Math.Abs(Vektor3.Skalar(sida1, sida2)) <= 0.02 * a * b;
            var parallell = Math.Abs((horn[3] - horn[2]).Langd - a) <= 0.02 * a + 0.05 && Math.Abs((horn[0] - horn[3]).Langd - b) <= 0.02 * b + 0.05;
            if (ratVinkel && parallell)
                return new Oppning(OppningsForm.Rektangular, Math.Max(a, b), Math.Min(a, b), centrum, normal, djup);
        }

        return new Oppning(OppningsForm.Okand, 2 * medel, 0, centrum, normal, djup);
    }
}
