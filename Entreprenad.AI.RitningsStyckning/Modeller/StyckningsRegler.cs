namespace Entreprenad.AI.RitningsStyckning.Modeller;

/// <summary>
/// Regler som styr hur avlästa ritningsdata räknas om till en styckningslista.
/// Värdena kan ändras från UI eller av agenten utifrån användarens fria text.
/// </summary>
public sealed class StyckningsRegler
{
    /// <summary>Avstick med större dimension än detta (mm) blir sadelavstick, övriga T-rör.</summary>
    public double SadelavstickOverDimensionMm { get; set; } = 315;

    /// <summary>Påslag för spill på raka kanaler, i procent.</summary>
    public double SpillPaslagProcent { get; set; } = 10;

    /// <summary>Standardlängd per rör i mm, används för att räkna skarvar.</summary>
    public double StandardRorlangdMm { get; set; } = 3000;

    /// <summary>Anger om skarvdetaljer ska beräknas automatiskt för raka kanaler.</summary>
    public bool BeraknaSkarvdetaljer { get; set; } = true;

    /// <summary>Benämning på den skarvdetalj som läggs till. Rör skarvas med nipplar.</summary>
    public string SkarvBenamning { get; set; } = "Nippel";

    /// <summary>Benämning för avstick över gränsen.</summary>
    public string SadelavstickBenamning { get; set; } = "Sadelavstick";

    /// <summary>Benämning för avstick på eller under gränsen.</summary>
    public string TRorBenamning { get; set; } = "T-rör";

    /// <summary>Rader med lägre säkerhet (0–1) än detta listas för manuell kontroll.</summary>
    public double MinstaSakerhet { get; set; } = 0.7;

    /// <summary>Skapar en fristående kopia av reglerna.</summary>
    public StyckningsRegler Klona() => (StyckningsRegler)MemberwiseClone();

    /// <summary>Kontrollerar att reglerna är rimliga och kastar annars <see cref="ArgumentException"/>.</summary>
    public void Kontrollera()
    {
        if (!double.IsFinite(SadelavstickOverDimensionMm) || SadelavstickOverDimensionMm <= 0)
            throw new ArgumentException("Gränsen för sadelavstick måste vara större än 0 mm.");
        if (!double.IsFinite(SpillPaslagProcent) || SpillPaslagProcent < 0 || SpillPaslagProcent > 100)
            throw new ArgumentException("Spillpåslaget måste vara mellan 0 och 100 %.");
        if (!double.IsFinite(StandardRorlangdMm) || StandardRorlangdMm <= 0)
            throw new ArgumentException("Standardlängden per rör måste vara större än 0 mm.");
        if (!double.IsFinite(MinstaSakerhet) || MinstaSakerhet < 0 || MinstaSakerhet > 1)
            throw new ArgumentException("Minsta säkerhet måste vara mellan 0 och 1.");
    }
}
