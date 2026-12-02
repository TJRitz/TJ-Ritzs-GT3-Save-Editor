using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TJGT3SaveEditor.Core;

public sealed class CatalogCar
{
    public required string Name { get; init; }
    public required string Label { get; init; }
    public required ulong CodeHash { get; init; }
    public required IReadOnlyList<Gt3Region> Regions { get; init; }
    public bool Hidden { get; init; }
    public string Manufacturer { get; init; } = "";
    public ulong? VariantCodeHash { get; init; }

    public bool ValidIn(Gt3Region region) => Regions.Contains(region);

    /// <summary>Hidden in a region. The Diablo is a normal prize car in
    /// NTSC-J even though it is hidden in NTSC-U.</summary>
    public bool HiddenIn(Gt3Region region) =>
        Hidden && !(Label == "diablo_gt_00" && region == Gt3Region.NtscJ);
}

public sealed class CarCatalog
{
    private readonly Dictionary<ulong, CatalogCar> _byCode = new();

    public IReadOnlyList<CatalogCar> Cars { get; }

    private CarCatalog(List<CatalogCar> cars)
    {
        Cars = cars;
        foreach (var car in cars)
        {
            _byCode[car.CodeHash] = car;
            if (car.VariantCodeHash is ulong variant) _byCode[variant] = car;
        }
    }

    public CatalogCar? Find(ulong codeHash) => _byCode.TryGetValue(codeHash, out var car) ? car : null;

    public string NameFor(ulong codeHash) =>
        Find(codeHash)?.Name ?? $"Unknown car (0x{codeHash:X16})";

    public IReadOnlyList<CatalogCar> ForRegion(Gt3Region region) =>
        Cars.Where(c => c.ValidIn(region)).ToList();

    private sealed class CatalogDto
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("label")] public string Label { get; set; } = "";
        [JsonPropertyName("codeHash")] public string CodeHash { get; set; } = "";
        [JsonPropertyName("regions")] public List<string> Regions { get; set; } = new();
        [JsonPropertyName("hidden")] public bool Hidden { get; set; }
        [JsonPropertyName("manufacturer")] public string Manufacturer { get; set; } = "";
        [JsonPropertyName("variantCodeHash")] public string? VariantCodeHash { get; set; }
    }

    internal static ulong ParseHash(string text)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return Convert.ToUInt64(text[2..], 16);
        return ulong.Parse(text);
    }

    internal static Gt3Region ParseRegion(string text) => text.Trim().ToUpperInvariant() switch
    {
        "NTSC-U" or "NTSCU" or "US" or "NA" => Gt3Region.NtscU,
        "PAL" or "EU" or "EUR" => Gt3Region.Pal,
        "NTSC-J" or "NTSCJ" or "JP" or "JPN" => Gt3Region.NtscJ,
        _ => Gt3Region.Unknown
    };

    private static List<CatalogCar> Map(List<CatalogDto> dtos) => dtos.Select(d => new CatalogCar
    {
        Name = d.Name,
        Label = d.Label,
        CodeHash = ParseHash(d.CodeHash),
        Regions = d.Regions.Select(ParseRegion).Where(r => r != Gt3Region.Unknown).Distinct().ToList(),
        Hidden = d.Hidden,
        Manufacturer = d.Manufacturer,
        VariantCodeHash = string.IsNullOrWhiteSpace(d.VariantCodeHash) ? null : ParseHash(d.VariantCodeHash)
    }).ToList();

    public static CarCatalog LoadEmbedded()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("TJGT3SaveEditor.Core.Data.car-catalog.json")
            ?? throw new InvalidOperationException("Embedded car catalog is missing.");
        var dtos = JsonSerializer.Deserialize<List<CatalogDto>>(stream) ?? new List<CatalogDto>();
        return new CarCatalog(Map(dtos));
    }

    public static CarCatalog FromJson(string json)
    {
        var dtos = JsonSerializer.Deserialize<List<CatalogDto>>(json) ?? new List<CatalogDto>();
        return new CarCatalog(Map(dtos));
    }
}

/// <summary>Stock 516-byte car records used by Add All Cars, keyed by Code hash.</summary>
public sealed class CarTemplates
{
    private readonly Dictionary<ulong, CarRecord> _byCode = new();
    private readonly Dictionary<ulong, string> _sources = new();

    public int Count => _byCode.Count;

    public bool TryGet(ulong codeHash, out CarRecord record)
    {
        if (_byCode.TryGetValue(codeHash, out var found))
        {
            record = found.Clone();
            return true;
        }
        record = null!;
        return false;
    }

    public string? SourceFor(ulong codeHash) => _sources.TryGetValue(codeHash, out var s) ? s : null;

    private sealed class TemplateDto
    {
        [JsonPropertyName("codeHash")] public string CodeHash { get; set; } = "";
        [JsonPropertyName("recordBase64")] public string RecordBase64 { get; set; } = "";
        [JsonPropertyName("source")] public string Source { get; set; } = "";
    }

    public static CarTemplates LoadEmbedded()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream("TJGT3SaveEditor.Core.Data.car-templates.json")
            ?? throw new InvalidOperationException("Embedded car templates are missing.");
        var dtos = JsonSerializer.Deserialize<List<TemplateDto>>(stream) ?? new List<TemplateDto>();
        var templates = new CarTemplates();
        foreach (var dto in dtos)
        {
            var hash = CarCatalog.ParseHash(dto.CodeHash);
            var record = CarRecord.FromBytes(Convert.FromBase64String(dto.RecordBase64));
            if (record.Code != hash)
                throw new InvalidOperationException($"Template hash mismatch for 0x{hash:X16}.");
            templates._byCode[hash] = record;
            templates._sources[hash] = dto.Source;
        }
        return templates;
    }

    public static CarTemplates FromJson(string json)
    {
        var dtos = JsonSerializer.Deserialize<List<TemplateDto>>(json) ?? new List<TemplateDto>();
        var templates = new CarTemplates();
        foreach (var dto in dtos)
        {
            var hash = CarCatalog.ParseHash(dto.CodeHash);
            var record = CarRecord.FromBytes(Convert.FromBase64String(dto.RecordBase64));
            if (record.Code != hash)
                throw new InvalidOperationException($"Template hash mismatch for 0x{hash:X16}.");
            templates._byCode[hash] = record;
            templates._sources[hash] = dto.Source;
        }
        return templates;
    }
}
