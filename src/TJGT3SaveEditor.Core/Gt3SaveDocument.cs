using System.Buffers.Binary;

namespace TJGT3SaveEditor.Core;

public sealed record AddAllResult(
    IReadOnlyList<CatalogCar> Added,
    IReadOnlyList<CatalogCar> AlreadyOwned,
    IReadOnlyList<CatalogCar> MissingTemplate,
    IReadOnlyList<CatalogCar> SkippedForCap);

public sealed record AddAllPreview(
    IReadOnlyList<CatalogCar> WillAdd,
    IReadOnlyList<CatalogCar> AlreadyOwned,
    IReadOnlyList<CatalogCar> MissingTemplate,
    IReadOnlyList<CatalogCar> SkippedForCap);

/// <summary>
/// A parsed GT3 raw game-data file. The 64-byte header is plain; the payload
/// after it is stored byte-inverted (XOR 0xFF) and CRC32 covers the stored
/// (inverted) payload. This class works in logical (de-inverted) space.
/// The file is held as three parts: prefix (header + pre-garage fields),
/// garage car records, and the rest (cars-skips records, licenses, events,
/// arcade — preserved byte-for-byte except for license medals the user
/// edits). Inserting/removing cars rebuilds the file around the untouched
/// rest, then fixes END_OF_SAVE, CAR_COUNT and CRC32. An unedited document
/// serializes to the exact original bytes.
/// </summary>
public sealed class Gt3SaveDocument
{
    private readonly byte[] _original;
    private readonly byte[] _prefix; // 368 bytes: header + pre-garage
    private readonly List<CarRecord> _cars;
    private readonly byte[] _rest;   // skips + licenses + events + ... to payload end
    private readonly byte[] _tail;   // any bytes beyond 64 + END_OF_SAVE
    private bool _dirty;

    public Gt3Region Region { get; }
    public Gt3Region LanguageRegion { get; }
    public bool RegionMismatch { get; }
    public bool CrcValid { get; }
    public uint StoredCrc { get; }
    public uint ComputedCrc { get; }
    public int SkipCount { get; }
    public bool IsDirty => _dirty;

    public IReadOnlyList<CarRecord> Cars => _cars;
    public int CarCount => _cars.Count;

    private Gt3SaveDocument(
        byte[] original, byte[] prefix, List<CarRecord> cars, byte[] rest, byte[] tail,
        Gt3Region region, Gt3Region languageRegion, bool crcValid, uint storedCrc, uint computedCrc, int skipCount)
    {
        _original = original;
        _prefix = prefix;
        _cars = cars;
        _rest = rest;
        _tail = tail;
        Region = region;
        LanguageRegion = languageRegion;
        RegionMismatch = region != Gt3Region.Unknown && languageRegion != Gt3Region.Unknown && region != languageRegion;
        CrcValid = crcValid;
        StoredCrc = storedCrc;
        ComputedCrc = computedCrc;
        SkipCount = skipCount;
    }

    public static Gt3SaveDocument Parse(byte[] data, Gt3Region regionHint = Gt3Region.Unknown)
    {
        if (data.Length < Gt3Layout.FirstCarOffset)
            throw new Gt3FormatException($"File is too small to be GT3 game data ({data.Length} bytes).");

        int endOfSave = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(Gt3Layout.EndOfSaveOffset, 4));
        if (endOfSave < Gt3Layout.FirstCarOffset - Gt3Layout.HeaderSize)
            throw new Gt3FormatException("END_OF_SAVE is too small — this does not look like GT3 game data.");
        long payloadEnd = (long)Gt3Layout.HeaderSize + endOfSave;
        if (payloadEnd > data.Length)
            throw new Gt3FormatException("END_OF_SAVE runs past the end of the file — the save looks truncated.");

        // CRC covers the stored (inverted) payload; verify before de-inverting.
        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(Gt3Layout.Crc32Offset, 4));
        uint computedCrc = Crc32.Compute(data.AsSpan(Gt3Layout.HeaderSize, endOfSave));

        // De-invert the payload into logical space. Header stays plain.
        var logical = new byte[Gt3Layout.HeaderSize + endOfSave];
        data.AsSpan(0, Gt3Layout.HeaderSize).CopyTo(logical);
        for (int i = 0; i < endOfSave; i++)
            logical[Gt3Layout.HeaderSize + i] = (byte)(data[Gt3Layout.HeaderSize + i] ^ 0xFF);

        int carCount = BinaryPrimitives.ReadInt32LittleEndian(logical.AsSpan(Gt3Layout.CarCountOffset, 4));
        int skipCount = BinaryPrimitives.ReadInt32LittleEndian(logical.AsSpan(Gt3Layout.CarsSkipsOffset, 4));
        if (carCount < 0 || carCount > Gt3Layout.MaxCars)
            throw new Gt3FormatException($"Car count {carCount} is outside the valid range 0–{Gt3Layout.MaxCars}.");
        if (skipCount < 0 || skipCount > 10000)
            throw new Gt3FormatException($"Cars-skips count {skipCount} looks invalid.");

        long garageEnd = Gt3Layout.FirstCarOffset + (long)carCount * Gt3Layout.CarSize;
        long skipsEnd = garageEnd + (long)skipCount * Gt3Layout.CarsSkipSize;
        long licenseEnd = skipsEnd + (long)Gt3Layout.LicenseTestCount * Gt3Layout.LicenseRecordSize;
        if (skipsEnd > payloadEnd)
            throw new Gt3FormatException("Garage/skips run past the end of the save payload.");
        if (licenseEnd > payloadEnd)
            throw new Gt3FormatException("License block runs past the end of the save payload — structure check failed.");

        var prefix = logical.AsSpan(0, Gt3Layout.FirstCarOffset).ToArray();
        var cars = new List<CarRecord>(carCount);
        for (int i = 0; i < carCount; i++)
        {
            int offset = Gt3Layout.FirstCarOffset + i * Gt3Layout.CarSize;
            cars.Add(CarRecord.FromBytes(logical.AsSpan(offset, Gt3Layout.CarSize)));
        }
        var rest = logical.AsSpan((int)garageEnd, (int)(payloadEnd - garageEnd)).ToArray();
        var tail = data.AsSpan((int)payloadEnd).ToArray();

        var languageRegion = Gt3RegionInfo.FromLanguageByte(logical[Gt3Layout.LanguageOffset]);
        var region = regionHint != Gt3Region.Unknown ? regionHint : languageRegion;

        return new Gt3SaveDocument(
            (byte[])data.Clone(), prefix, cars, rest, tail,
            region, languageRegion, storedCrc == computedCrc, storedCrc, computedCrc, skipCount);
    }

    // ---- Scalar fields (stored in the prefix) ----

    private int GetInt(int offset) => BinaryPrimitives.ReadInt32LittleEndian(_prefix.AsSpan(offset, 4));
    private long GetLong(int offset) => BinaryPrimitives.ReadInt64LittleEndian(_prefix.AsSpan(offset, 8));

    private void SetInt(int offset, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(_prefix.AsSpan(offset, 4), value);
        _dirty = true;
    }

    private void SetLong(int offset, long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(_prefix.AsSpan(offset, 8), value);
        _dirty = true;
    }

    public int Days => GetInt(Gt3Layout.DaysOffset);
    public int Races => GetInt(Gt3Layout.RacesOffset);
    public int Wins => GetInt(Gt3Layout.WinsOffset);
    public long Credits => GetLong(Gt3Layout.CreditsOffset);
    public long PrizeMoney => GetLong(Gt3Layout.PrizeMoneyOffset);
    public int MileageRaw => GetInt(Gt3Layout.MileageOffset);
    public int Trophies => GetInt(Gt3Layout.TrophiesOffset);
    public int BonusCars => GetInt(Gt3Layout.BonusCarsOffset);
    public byte Language => _prefix[Gt3Layout.LanguageOffset];

    public void SetCredits(long credits)
    {
        if (credits < 0) throw new Gt3FormatException("Credits cannot be negative.");
        SetLong(Gt3Layout.CreditsOffset, credits);
    }

    public void MaxCredits() => SetCredits(Gt3Layout.MaxCreditsDisplay);

    // ---- Licenses ----

    private int LicenseOffset(int testIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(testIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(testIndex, Gt3Layout.LicenseTestCount);
        return SkipCount * Gt3Layout.CarsSkipSize + testIndex * Gt3Layout.LicenseRecordSize;
    }

    public LicenseMedal GetMedal(int testIndex)
    {
        int value = BinaryPrimitives.ReadInt32LittleEndian(_rest.AsSpan(LicenseOffset(testIndex), 4));
        return value switch
        {
            -1 => LicenseMedal.None,
            2 => LicenseMedal.Bronze,
            1 => LicenseMedal.Silver,
            0 => LicenseMedal.Gold,
            _ => LicenseMedal.None
        };
    }

    public int GetMedalRaw(int testIndex) =>
        BinaryPrimitives.ReadInt32LittleEndian(_rest.AsSpan(LicenseOffset(testIndex), 4));

    public void SetMedal(int testIndex, LicenseMedal medal)
    {
        BinaryPrimitives.WriteInt32LittleEndian(_rest.AsSpan(LicenseOffset(testIndex), 4), (int)medal);
        _dirty = true;
    }

    public void GoldAllLicenses()
    {
        for (int i = 0; i < Gt3Layout.LicenseTestCount; i++)
            BinaryPrimitives.WriteInt32LittleEndian(_rest.AsSpan(LicenseOffset(i), 4), (int)LicenseMedal.Gold);
        _dirty = true;
    }

    public (int Gold, int Silver, int Bronze, int None) MedalCounts()
    {
        int gold = 0, silver = 0, bronze = 0, none = 0;
        for (int i = 0; i < Gt3Layout.LicenseTestCount; i++)
        {
            switch (GetMedal(i))
            {
                case LicenseMedal.Gold: gold++; break;
                case LicenseMedal.Silver: silver++; break;
                case LicenseMedal.Bronze: bronze++; break;
                default: none++; break;
            }
        }
        return (gold, silver, bronze, none);
    }

    // ---- Garage operations ----

    public void DeleteCar(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _cars.Count);
        _cars.RemoveAt(index);
        _dirty = true;
    }

    public void DuplicateCar(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _cars.Count);
        if (_cars.Count >= Gt3Layout.MaxCars)
            throw new Gt3FormatException($"The garage is full ({Gt3Layout.MaxCars} cars).");
        _cars.Insert(index + 1, _cars[index].Clone());
        _dirty = true;
    }

    public byte[] ExportCar(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _cars.Count);
        return _cars[index].ToBytes();
    }

    public void ImportCar(byte[] recordBytes)
    {
        var record = CarRecord.FromBytes(recordBytes);
        if (_cars.Count >= Gt3Layout.MaxCars)
            throw new Gt3FormatException($"The garage is full ({Gt3Layout.MaxCars} cars).");
        _cars.Add(record);
        _dirty = true;
    }

    public AddAllPreview PreviewAddAll(CarCatalog catalog, CarTemplates templates, bool includeHidden = true)
    {
        if (Region == Gt3Region.Unknown)
            throw new Gt3FormatException("This save's region could not be determined, so the editor cannot pick a region-correct car list.");

        var owned = new HashSet<ulong>(_cars.Select(c => c.Code));
        var willAdd = new List<CatalogCar>();
        var alreadyOwned = new List<CatalogCar>();
        var missingTemplate = new List<CatalogCar>();
        var skippedForCap = new List<CatalogCar>();
        int slots = Gt3Layout.MaxCars - _cars.Count;

        foreach (var car in catalog.ForRegion(Region))
        {
            if (!includeHidden && car.HiddenIn(Region)) continue;
            bool owns = owned.Contains(car.CodeHash) ||
                        (car.VariantCodeHash is ulong variant && owned.Contains(variant));
            if (owns)
            {
                alreadyOwned.Add(car);
                continue;
            }
            if (!templates.TryGet(car.CodeHash, out _))
            {
                missingTemplate.Add(car);
                continue;
            }
            if (slots <= 0)
            {
                skippedForCap.Add(car);
                continue;
            }
            willAdd.Add(car);
            slots--;
        }
        return new AddAllPreview(willAdd, alreadyOwned, missingTemplate, skippedForCap);
    }

    public AddAllResult AddAllCars(CarCatalog catalog, CarTemplates templates, bool includeHidden = true)
    {
        var preview = PreviewAddAll(catalog, templates, includeHidden);
        foreach (var car in preview.WillAdd)
        {
            if (!templates.TryGet(car.CodeHash, out var record))
                throw new InvalidOperationException($"Template vanished for {car.Name}.");
            _cars.Add(record);
        }
        if (preview.WillAdd.Count > 0) _dirty = true;
        return new AddAllResult(preview.WillAdd, preview.AlreadyOwned, preview.MissingTemplate, preview.SkippedForCap);
    }

    // ---- Serialization ----

    public byte[] Serialize()
    {
        if (!_dirty) return (byte[])_original.Clone();

        int payloadLength = (Gt3Layout.FirstCarOffset - Gt3Layout.HeaderSize)
            + _cars.Count * Gt3Layout.CarSize + _rest.Length;
        var output = new byte[Gt3Layout.HeaderSize + payloadLength + _tail.Length];

        // Header (plain) from the prefix; payload assembled in logical space.
        _prefix.AsSpan(0, Gt3Layout.HeaderSize).CopyTo(output.AsSpan(0, Gt3Layout.HeaderSize));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(Gt3Layout.EndOfSaveOffset, 4), payloadLength);

        var logicalPayload = new byte[payloadLength];
        _prefix.AsSpan(Gt3Layout.HeaderSize, Gt3Layout.FirstCarOffset - Gt3Layout.HeaderSize)
            .CopyTo(logicalPayload.AsSpan(0, Gt3Layout.FirstCarOffset - Gt3Layout.HeaderSize));
        BinaryPrimitives.WriteInt32LittleEndian(
            logicalPayload.AsSpan(Gt3Layout.CarCountOffset - Gt3Layout.HeaderSize, 4), _cars.Count);

        int offset = Gt3Layout.FirstCarOffset - Gt3Layout.HeaderSize;
        foreach (var car in _cars)
        {
            car.ToBytes().CopyTo(logicalPayload.AsSpan(offset, Gt3Layout.CarSize));
            offset += Gt3Layout.CarSize;
        }
        _rest.CopyTo(logicalPayload.AsSpan(offset, _rest.Length));

        // Store inverted; CRC covers the stored payload.
        for (int i = 0; i < payloadLength; i++)
            output[Gt3Layout.HeaderSize + i] = (byte)(logicalPayload[i] ^ 0xFF);
        _tail.CopyTo(output.AsSpan(Gt3Layout.HeaderSize + payloadLength, _tail.Length));

        uint crc = Crc32.Compute(output.AsSpan(Gt3Layout.HeaderSize, payloadLength));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(Gt3Layout.Crc32Offset, 4), crc);
        return output;
    }

    /// <summary>Re-parse serialized bytes and verify structure + CRC. Throws on failure.</summary>
    public void VerifySerialized()
    {
        var bytes = Serialize();
        var reparsed = Parse(bytes, Region);
        if (!reparsed.CrcValid)
            throw new Gt3FormatException("Internal verification failed: rebuilt save has a bad CRC.");
        if (reparsed.CarCount != CarCount)
            throw new Gt3FormatException("Internal verification failed: car count changed on rebuild.");
        for (int i = 0; i < CarCount; i++)
        {
            if (!_cars[i].BytesEqual(reparsed._cars[i]))
                throw new Gt3FormatException($"Internal verification failed: car {i} changed on rebuild.");
        }
        if (reparsed.Credits != Credits)
            throw new Gt3FormatException("Internal verification failed: credits changed on rebuild.");
        for (int i = 0; i < Gt3Layout.LicenseTestCount; i++)
        {
            if (reparsed.GetMedalRaw(i) != GetMedalRaw(i))
                throw new Gt3FormatException($"Internal verification failed: license test {i} changed on rebuild.");
        }
    }
}
