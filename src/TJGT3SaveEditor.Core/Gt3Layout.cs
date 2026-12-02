namespace TJGT3SaveEditor.Core;

/// <summary>
/// Proven GT3 raw game-data layout facts. Offsets are absolute file offsets.
/// Sources: GT3 save-format research (Dec 2026), cross-checked against real
/// sample saves. All integers are little-endian.
/// </summary>
public static class Gt3Layout
{
    public const int HeaderSize = 64;
    public const int EndOfSaveOffset = 4;
    public const int Crc32Offset = 12;

    public const int DaysOffset = 64;
    public const int RacesOffset = 68;
    public const int WinsOffset = 76;
    public const int CreditsOffset = 80;      // int64
    public const int PrizeMoneyOffset = 88;   // int64
    public const int MileageOffset = 96;      // int32, display value = raw / 500
    public const int CarCountOffset = 112;
    public const int CarsSkipsOffset = 116;
    public const int CarsSkipSize = 68;
    public const int TrophiesOffset = 240;
    public const int BonusCarsOffset = 252;
    public const int LanguageOffset = 264;
    public const int GtcMoneyFlagOffset = 364;

    public const int FirstCarOffset = 368;
    public const int CarSize = 516;
    public const int MaxCars = 200;
    public const int CarInfoCount = 3;        // Code, Color, Type (8 bytes each)
    public const int CarPartCount = 27;       // 8 bytes each
    public const int CarSettingCount = 69;    // 4 bytes each

    public const int LicenseCount = 6;        // B, A, IB, IA, S, R
    public const int TestsPerLicense = 8;
    public const int LicenseTestCount = LicenseCount * TestsPerLicense; // 48
    public const int LicenseRecordSize = 340; // medal int32 at record start

    public const long MaxCreditsDisplay = 99_999_999;

    // Setting indexes used by the editor UI.
    public const int SettingPowerModifier = 50;
    public const int SettingTravelMeter = 59;
    public const int SettingDirtyness = 62;

    public static readonly string[] PartNames =
    {
        "Brakes", "Brake Controller", "Chassis", "Engine", "Drivetrain & VCD",
        "Transmission", "Suspension", "LSD", "Front Tyres", "Rear Tyres",
        "Unknown", "Weight Reduction", "Body & Downforce", "Polish", "Balance",
        "Displacement", "ECU", "N/A Tune", "Turbo Tune", "Flywheel",
        "Clutch", "Shaft", "Muffler", "Intercooler", "ASM", "TCS", "Wheels"
    };

    public static readonly string[] SettingNames =
    {
        "R Gear", "1 Gear", "2 Gear", "3 Gear", "4 Gear", "5 Gear", "6 Gear",
        "7 Gear", "Final Drive", "Auto Gear", "VCD", "Front Brakes",
        "Rear Brakes", "Front DF", "Rear DF", "Turbo 1", "Turbo 2", "Turbo 3",
        "Turbo 4", "Turbo 5", "Turbo 6", "Front Camber", "Rear Camber",
        "Front Height", "Rear Height", "Front Toe", "Rear Toe", "Front Springs",
        "Rear Springs", "Front Grip", "Rear Grip", "Front Bound 1",
        "Front Bound 2", "Front Rebound 1", "Front Rebound 2", "Rear Bound 1",
        "Rear Bound 2", "Rear Rebound 1", "Rear Rebound 2", "Front Stabilizer",
        "Rear Stabilizer", "Front LSD Init", "Rear LSD Init", "Front LSD Accel",
        "Rear LSD Accel", "Front LSD Decel", "Rear LSD Decel", "Final Drive",
        "TCS", "Unknown", "Power Modifier", "ASM", "Driver A/MT", "Driver ASM",
        "Driver TCS", "Unknown", "Fittment 1", "Fittment 2", "Fittment 3",
        "Travel Meter", "Oil 1", "Oil 2", "Dirtyness", "Unknown", "Unknown",
        "Unknown", "Unknown", "Unknown", "Unknown"
    };

    public static readonly string[] LicenseNames = { "B", "A", "IB", "IA", "S", "R" };
}

public enum Gt3Region
{
    Unknown = 0,
    NtscU,
    Pal,
    NtscJ
}

public static class Gt3RegionInfo
{
    public static string FolderName(Gt3Region region) => region switch
    {
        Gt3Region.NtscU => "BASCUS-97102GAMEDATA",
        Gt3Region.Pal => "BESCES-50294GAMEDATA",
        Gt3Region.NtscJ => "BISCPS-15009GAMEDATA",
        _ => ""
    };

    public static string DisplayName(Gt3Region region) => region switch
    {
        Gt3Region.NtscU => "NTSC-U (North America)",
        Gt3Region.Pal => "PAL (Europe)",
        Gt3Region.NtscJ => "NTSC-J (Japan)",
        _ => "Unknown region"
    };

    public static Gt3Region FromFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Gt3Region.Unknown;
        var n = name.Trim().ToUpperInvariant();
        if (n.StartsWith("BASCUS-97102")) return Gt3Region.NtscU;
        if (n.StartsWith("BESCES-50294")) return Gt3Region.Pal;
        if (n.StartsWith("BISCPS-15009")) return Gt3Region.NtscJ;
        return Gt3Region.Unknown;
    }

    /// <summary>Maps the LOGICAL (de-inverted) language byte to a region.
    /// Stored bytes are XOR 0xFF: stored 0xFF=JA, 0xFE=EN-US, 0xFD=EN-GB,
    /// 0xFC=FR, 0xFB=DE, 0xFA=IT, 0xF9=ES.</summary>
    public static Gt3Region FromLanguageByte(byte logicalValue) => logicalValue switch
    {
        0x00 => Gt3Region.NtscJ, // Japanese
        0x01 => Gt3Region.NtscU, // English (US)
        0x02 => Gt3Region.Pal,   // English (GB)
        0x03 => Gt3Region.Pal,   // French
        0x04 => Gt3Region.Pal,   // German
        0x05 => Gt3Region.Pal,   // Italian
        0x06 => Gt3Region.Pal,   // Spanish
        _ => Gt3Region.Unknown
    };
}

/// <summary>License medal values in LOGICAL (de-inverted) space.
/// Stored bytes are XOR 0xFF: stored Gold=FFFFFFFF, Silver=FEFFFFFF,
/// Bronze=FDFFFFFF, None=00000000.</summary>
public enum LicenseMedal
{
    None = -1,
    Bronze = 2,
    Silver = 1,
    Gold = 0
}

public sealed class Gt3FormatException : Exception
{
    public Gt3FormatException(string message) : base(message) { }
}
