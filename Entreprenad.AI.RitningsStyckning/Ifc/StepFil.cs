using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Entreprenad.AI.RitningsStyckning.Ifc;

/// <summary>Referens till en annan post i filen, t.ex. #42.</summary>
internal readonly record struct StepRef(int Id);

/// <summary>Uppräkningsvärde, t.ex. BEND för .BEND.</summary>
internal sealed record StepEnum(string Namn);

/// <summary>En post i en STEP-fil: #id=TYP(argument);</summary>
internal sealed class StepPost(int id, string typ, List<object?> argument)
{
    /// <summary>Postens nummer.</summary>
    public int Id { get; } = id;

    /// <summary>Entitetstyp med versaler, t.ex. IFCFLOWSEGMENT.</summary>
    public string Typ { get; } = typ;

    /// <summary>Argumenten: null, string, double, <see cref="StepRef"/>, <see cref="StepEnum"/> eller en lista av dessa.</summary>
    public IReadOnlyList<object?> Argument { get; } = argument;

    /// <summary>Argumentet på angiven plats, eller null om platsen saknas.</summary>
    public object? this[int index] => index >= 0 && index < Argument.Count ? Argument[index] : null;

    /// <summary>Textargument, eller null.</summary>
    public string? Text(int index) => this[index] as string;

    /// <summary>Talargument, eller null.</summary>
    public double? Tal(int index) => this[index] as double?;

    /// <summary>Referensargument, eller null.</summary>
    public StepRef? Ref(int index) => this[index] as StepRef?;

    /// <summary>Listargument, eller en tom lista.</summary>
    public IReadOnlyList<object?> Lista(int index) => this[index] as List<object?> ?? [];

    /// <summary>Sista argumentet om det är ett uppräkningsvärde, t.ex. PredefinedType.</summary>
    public string? SistaEnum => Argument.Count > 0 && Argument[Argument.Count - 1] is StepEnum varde ? varde.Namn : null;
}

/// <summary>
/// Minimal läsare för STEP-filer (ISO-10303-21), formatet som IFC-filer lagras i.
/// Läser alla poster i DATA-sektionen utan att känna till IFC-schemat.
/// </summary>
internal sealed class StepFil
{
    private readonly Dictionary<int, StepPost> _poster = [];
    private readonly Dictionary<string, List<StepPost>> _perTyp = new(StringComparer.Ordinal);

    /// <summary>Schemat enligt filhuvudet, t.ex. IFC2X3 eller IFC4.</summary>
    public string Schema { get; private set; } = string.Empty;

    /// <summary>Läser en fil.</summary>
    /// <exception cref="InvalidDataException">Om filen inte är en giltig STEP-fil.</exception>
    public static StepFil Las(string sokvag)
    {
        var fil = new StepFil();
        fil.Tolka(File.ReadAllText(sokvag, Encoding.Latin1));
        return fil;
    }

    /// <summary>Posten som referensen pekar på, eller null.</summary>
    public StepPost? Hamta(StepRef? referens) =>
        referens is StepRef r && _poster.TryGetValue(r.Id, out var post) ? post : null;

    /// <summary>Posten som argumentet pekar på om det är en referens, annars null.</summary>
    public StepPost? Hamta(object? argument) => Hamta(argument as StepRef?);

    /// <summary>Alla poster av en entitetstyp, i filens ordning.</summary>
    public IReadOnlyList<StepPost> AvTyp(string typ) => _perTyp.TryGetValue(typ, out var lista) ? lista : [];

    private void Tolka(string text)
    {
        var huvudSlut = text.IndexOf("ENDSEC;", StringComparison.Ordinal);
        var dataStart = huvudSlut < 0 ? -1 : text.IndexOf("DATA;", huvudSlut, StringComparison.Ordinal);
        if (text.IndexOf("ISO-10303-21", StringComparison.Ordinal) is < 0 or > 16 || dataStart < 0)
            throw new InvalidDataException("Filen är inte en giltig IFC-fil (STEP, ISO-10303-21).");

        var schema = Regex.Match(text[..huvudSlut], @"FILE_SCHEMA\s*\(\s*\(\s*'([^']*)'");
        Schema = schema.Success ? schema.Groups[1].Value : string.Empty;

        var lasare = new Lasare(text, dataStart + "DATA;".Length);
        while (lasare.NastaPost() is { } post)
        {
            _poster[post.Id] = post;
            if (!_perTyp.TryGetValue(post.Typ, out var lista))
                _perTyp[post.Typ] = lista = [];
            lista.Add(post);
        }
    }

    private sealed class Lasare(string text, int start)
    {
        private int _pos = start;

        private char Tecken => _pos < text.Length ? text[_pos] : '\0';

        public StepPost? NastaPost()
        {
            while (true)
            {
                HoppaOverBlanktecken();
                if (Tecken != '#')
                    return null; // ENDSEC eller filslut.
                _pos++;
                var id = LasHeltal();
                HoppaOverBlanktecken();
                Forvanta('=');
                HoppaOverBlanktecken();
                if (Tecken == '(')
                {
                    // Sammansatta poster används inte av IFC-läsaren.
                    HoppaTillPostslut();
                    continue;
                }

                var typ = LasNamn();
                HoppaOverBlanktecken();
                var argument = LasLista();
                HoppaOverBlanktecken();
                Forvanta(';');
                return new StepPost(id, typ, argument);
            }
        }

        private List<object?> LasLista()
        {
            Forvanta('(');
            var lista = new List<object?>();
            while (true)
            {
                HoppaOverBlanktecken();
                if (Tecken == ')')
                {
                    _pos++;
                    return lista;
                }

                lista.Add(LasVarde());
                HoppaOverBlanktecken();
                if (Tecken == ',')
                    _pos++;
                else if (Tecken != ')')
                    throw Fel("',' eller ')' förväntades");
            }
        }

        private object? LasVarde()
        {
            var tecken = Tecken;
            switch (tecken)
            {
                case '$':
                case '*':
                    _pos++;
                    return null;
                case '#':
                    _pos++;
                    return new StepRef(LasHeltal());
                case '\'':
                    return Avkoda(LasStrang());
                case '(':
                    return LasLista();
                case '"':
                    var slut = text.IndexOf('"', _pos + 1);
                    if (slut < 0)
                        throw Fel("binärt värde saknar avslutning");
                    var binart = text[(_pos + 1)..slut];
                    _pos = slut + 1;
                    return binart;
            }

            if (tecken == '.' && _pos + 1 < text.Length && char.IsLetter(text[_pos + 1]))
            {
                _pos++;
                var namn = LasNamn();
                Forvanta('.');
                return new StepEnum(namn);
            }

            if (char.IsDigit(tecken) || tecken is '-' or '+' or '.')
            {
                var borjan = _pos;
                while (char.IsDigit(Tecken) || Tecken is '-' or '+' or '.' or 'E' or 'e')
                    _pos++;
                if (!double.TryParse(text.AsSpan(borjan, _pos - borjan), NumberStyles.Float, CultureInfo.InvariantCulture, out var tal))
                    throw Fel("ogiltigt tal");
                return tal;
            }

            if (char.IsLetter(tecken))
            {
                // Typat värde, t.ex. IFCLENGTHMEASURE(12.5). Typnamnet behövs inte.
                LasNamn();
                HoppaOverBlanktecken();
                var inre = LasLista();
                return inre.Count == 1 ? inre[0] : inre;
            }

            throw Fel($"oväntat tecken '{tecken}'");
        }

        private string LasStrang()
        {
            _pos++;
            var resultat = new StringBuilder();
            while (true)
            {
                var slut = text.IndexOf('\'', _pos);
                if (slut < 0)
                    throw Fel("text saknar avslutande apostrof");
                resultat.Append(text, _pos, slut - _pos);
                _pos = slut + 1;
                if (Tecken != '\'')
                    return resultat.ToString();
                resultat.Append('\'');
                _pos++;
            }
        }

        private int LasHeltal()
        {
            var borjan = _pos;
            while (char.IsDigit(Tecken))
                _pos++;
            if (_pos == borjan)
                throw Fel("postnummer förväntades");
            return int.Parse(text.AsSpan(borjan, _pos - borjan), CultureInfo.InvariantCulture);
        }

        private string LasNamn()
        {
            var borjan = _pos;
            while (char.IsLetterOrDigit(Tecken) || Tecken == '_')
                _pos++;
            if (_pos == borjan)
                throw Fel("namn förväntades");
            return text[borjan.._pos].ToUpperInvariant();
        }

        private void HoppaOverBlanktecken()
        {
            while (_pos < text.Length)
            {
                if (char.IsWhiteSpace(text[_pos]))
                {
                    _pos++;
                }
                else if (text[_pos] == '/' && _pos + 1 < text.Length && text[_pos + 1] == '*')
                {
                    var slut = text.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                    _pos = slut < 0 ? text.Length : slut + 2;
                }
                else
                {
                    return;
                }
            }
        }

        private void HoppaTillPostslut()
        {
            while (_pos < text.Length)
            {
                if (text[_pos] == '\'')
                {
                    LasStrang();
                }
                else if (text[_pos++] == ';')
                {
                    return;
                }
            }
        }

        private void Forvanta(char tecken)
        {
            if (Tecken != tecken)
                throw Fel($"'{tecken}' förväntades");
            _pos++;
        }

        private InvalidDataException Fel(string meddelande) =>
            new($"IFC-filen kunde inte tolkas vid tecken {_pos}: {meddelande}.");

        /// <summary>Avkodar STEP-kodade tecken, t.ex. \X\E4 för ä och \X2\00E4\X0\.</summary>
        private static string Avkoda(string ra)
        {
            if (!ra.Contains('\\'))
                return ra;

            var resultat = new StringBuilder(ra.Length);
            var i = 0;
            while (i < ra.Length)
            {
                var kod = i + 1 < ra.Length ? ra[i + 1] : '\0';
                if (ra[i] != '\\' || kod == '\0')
                {
                    resultat.Append(ra[i++]);
                }
                else if (kod == '\\')
                {
                    resultat.Append('\\');
                    i += 2;
                }
                else if (kod == 'S' && i + 3 < ra.Length && ra[i + 2] == '\\')
                {
                    resultat.Append((char)(ra[i + 3] + 128));
                    i += 4;
                }
                else if (kod == 'X' && i + 4 < ra.Length && ra[i + 2] == '\\' && Hex(ra, i + 3, 2) is int latin)
                {
                    resultat.Append((char)latin);
                    i += 5;
                }
                else if (kod == 'X' && i + 3 < ra.Length && (ra[i + 2] is '2' or '4') && ra[i + 3] == '\\')
                {
                    var bredd = ra[i + 2] == '2' ? 4 : 8;
                    var slut = ra.IndexOf("\\X0\\", i + 4, StringComparison.Ordinal);
                    var gruppSlut = slut < 0 ? ra.Length : slut;
                    for (var j = i + 4; j + bredd <= gruppSlut; j += bredd)
                    {
                        if (Hex(ra, j, bredd) is not int kodpunkt)
                            continue;
                        if (bredd == 4)
                            resultat.Append((char)kodpunkt);
                        else if (kodpunkt is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF))
                            resultat.Append(char.ConvertFromUtf32(kodpunkt));
                    }
                    i = slut < 0 ? ra.Length : slut + 4;
                }
                else if (kod == 'P' && i + 3 < ra.Length && ra[i + 3] == '\\')
                {
                    i += 4; // Teckentabellsdirektiv, t.ex. \PA\.
                }
                else
                {
                    resultat.Append(ra[i++]);
                }
            }

            return resultat.ToString();
        }

        private static int? Hex(string text, int start, int langd) =>
            int.TryParse(text.AsSpan(start, langd), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var varde) ? varde : null;
    }
}
