using System.Buffers.Binary;
using System.Text;
using TJGT3SaveEditor.Core;

// TJ Ritz's GT3 Save Editor — harness tests.
// Usage: dotnet run --project tests/TJGT3SaveEditor.Tests [-- <samples-dir>]
// Samples dir may contain raw GAMEDATA payloads (*.bin / *.sav raw) and
// .psu files extracted by tools/extract_samples.py. Synthetic tests always run.

int passed = 0, failed = 0;
void Check(string name, bool condition, string detail = "")
{
    if (condition) { passed++; Console.WriteLine($"PASS {name}"); }
    else { failed++; Console.WriteLine($"FAIL {name} {detail}"); }
}
void CheckThrows(string name, Action action)
{
    try { action(); Check(name, false, "(no exception)"); }
    catch { Check(name, true); }
}

// ---------- Hash + CRC ----------
Check("crc32 vector", Crc32.Compute(Encoding.ASCII.GetBytes("123456789")) == 0xCBF43926u);

var catalog = CarCatalog.LoadEmbedded();
Check("catalog loaded", catalog.Cars.Count >= 190, $"count={catalog.Cars.Count}");
int hashMismatches = catalog.Cars.Count(c => Gt3Hash.Compute(c.Label) != c.CodeHash);
Check("catalog hashes match algorithm", hashMismatches == 0, $"mismatches={hashMismatches}");
foreach (var region in new[] { Gt3Region.NtscU, Gt3Region.Pal, Gt3Region.NtscJ })
{
    int count = catalog.ForRegion(region).Count;
    Check($"catalog region {region} sane", count is >= 170 and <= 210, $"count={count}");
}
var diablo = catalog.Cars.FirstOrDefault(c => c.Label == "diablo_gt_00");
Check("diablo NTSC-only", diablo is not null && diablo.ValidIn(Gt3Region.NtscU) && !diablo.ValidIn(Gt3Region.Pal));
Check("diablo normal in NTSC-J", diablo is not null && !diablo.HiddenIn(Gt3Region.NtscJ) && diablo.HiddenIn(Gt3Region.NtscU));

var templates = CarTemplates.LoadEmbedded();
Console.WriteLine($"INFO templates embedded: {templates.Count}");
Check("templates embedded >= 190", templates.Count >= 190, $"count={templates.Count}");
{
    int badCode = 0;
    foreach (var car in catalog.Cars)
        if (templates.TryGet(car.CodeHash, out var rec) && rec.Code != car.CodeHash) badCode++;
    Check("template codes match catalog", badCode == 0, $"bad={badCode}");
    var ntscMissing = catalog.ForRegion(Gt3Region.NtscU)
        .Where(c => !templates.TryGet(c.CodeHash, out _)).Select(c => c.Name).ToList();
    Console.WriteLine($"INFO NTSC-U without template: {string.Join("; ", ntscMissing)}");
}

// ---------- Synthetic save ----------
byte[] BuildSyntheticSave(int carCount, int skipCount, long credits, byte logicalLanguage, IEnumerable<ulong>? carCodes = null)
{
    int restLength = skipCount * Gt3Layout.CarsSkipSize
        + Gt3Layout.LicenseTestCount * Gt3Layout.LicenseRecordSize
        + 364 * 4 + 8192;
    int payloadLength = (Gt3Layout.FirstCarOffset - Gt3Layout.HeaderSize) + carCount * Gt3Layout.CarSize + restLength;
    var logical = new byte[Gt3Layout.HeaderSize + payloadLength];
    BinaryPrimitives.WriteInt32LittleEndian(logical.AsSpan(Gt3Layout.EndOfSaveOffset, 4), payloadLength);
    BinaryPrimitives.WriteInt32LittleEndian(logical.AsSpan(Gt3Layout.DaysOffset, 4), 42);
    BinaryPrimitives.WriteInt32LittleEndian(logical.AsSpan(Gt3Layout.RacesOffset, 4), 10);
    BinaryPrimitives.WriteInt32LittleEndian(logical.AsSpan(Gt3Layout.WinsOffset, 4), 7);
    BinaryPrimitives.WriteInt64LittleEndian(logical.AsSpan(Gt3Layout.CreditsOffset, 8), credits);
    BinaryPrimitives.WriteInt32LittleEndian(logical.AsSpan(Gt3Layout.CarCountOffset, 4), carCount);
    BinaryPrimitives.WriteInt32LittleEndian(logical.AsSpan(Gt3Layout.CarsSkipsOffset, 4), skipCount);
    logical[Gt3Layout.LanguageOffset] = logicalLanguage;

    var codes = (carCodes ?? Enumerable.Empty<ulong>()).ToList();
    for (int i = 0; i < carCount; i++)
    {
        var rec = new byte[Gt3Layout.CarSize];
        ulong code = i < codes.Count ? codes[i] : 0xABC0000000000000UL + (ulong)i;
        BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(0, 8), code);
        BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(8, 8), 0x1111222233334444UL);
        BinaryPrimitives.WriteInt32LittleEndian(rec.AsSpan(24 + 27 * 8 + Gt3Layout.SettingPowerModifier * 4, 4), 1000);
        rec.CopyTo(logical.AsSpan(Gt3Layout.FirstCarOffset + i * Gt3Layout.CarSize, Gt3Layout.CarSize));
    }
    // License medals: test 0 Gold(0), test 1 Silver(1), test 2 Bronze(2), rest None(-1).
    int licenseStart = Gt3Layout.FirstCarOffset + carCount * Gt3Layout.CarSize + skipCount * Gt3Layout.CarsSkipSize;
    for (int t = 0; t < Gt3Layout.LicenseTestCount; t++)
    {
        int medal = t switch { 0 => 0, 1 => 1, 2 => 2, _ => -1 };
        BinaryPrimitives.WriteInt32LittleEndian(logical.AsSpan(licenseStart + t * Gt3Layout.LicenseRecordSize, 4), medal);
    }
    // Distinctive skip-record bytes to prove preservation.
    int skipsStart = Gt3Layout.FirstCarOffset + carCount * Gt3Layout.CarSize;
    for (int s = 0; s < skipCount; s++)
        logical[skipsStart + s * Gt3Layout.CarsSkipSize] = (byte)(0xA0 + s);

    var stored = new byte[logical.Length];
    logical.AsSpan(0, Gt3Layout.HeaderSize).CopyTo(stored);
    for (int i = Gt3Layout.HeaderSize; i < logical.Length; i++)
        stored[i] = (byte)(logical[i] ^ 0xFF);
    uint crc = Crc32.Compute(stored.AsSpan(Gt3Layout.HeaderSize, payloadLength));
    BinaryPrimitives.WriteUInt32LittleEndian(stored.AsSpan(Gt3Layout.Crc32Offset, 4), crc);
    return stored;
}

var firstCars = catalog.ForRegion(Gt3Region.NtscU).Take(2).Select(c => c.CodeHash).ToList();
var synthetic = BuildSyntheticSave(carCount: 2, skipCount: 3, credits: 12345, logicalLanguage: 1, firstCars);
var doc = Gt3SaveDocument.Parse(synthetic);
Check("synthetic parse region", doc.Region == Gt3Region.NtscU, doc.Region.ToString());
Check("synthetic parse crc", doc.CrcValid);
Check("synthetic parse credits", doc.Credits == 12345, doc.Credits.ToString());
Check("synthetic parse cars", doc.CarCount == 2 && doc.Cars[0].Code == firstCars[0]);
Check("synthetic medals", doc.GetMedal(0) == LicenseMedal.Gold && doc.GetMedal(1) == LicenseMedal.Silver &&
      doc.GetMedal(2) == LicenseMedal.Bronze && doc.GetMedal(3) == LicenseMedal.None);
Check("untouched round-trip byte-identical", doc.Serialize().AsSpan().SequenceEqual(synthetic));

doc.MaxCredits();
doc.GoldAllLicenses();
doc.VerifySerialized();
var reparsed = Gt3SaveDocument.Parse(doc.Serialize());
Check("credits edit verifies", reparsed.Credits == 99_999_999 && reparsed.CrcValid);
Check("gold licenses verify", reparsed.MedalCounts().Gold == 48);
Check("skip records preserved", reparsed.Serialize().Length == doc.Serialize().Length && reparsed.SkipCount == 3);

// Add All with synthetic templates for a subset of the catalog.
var subset = catalog.ForRegion(Gt3Region.NtscU).Take(12).ToList();
var templateJson = new StringBuilder("[");
for (int i = 0; i < subset.Count; i++)
{
    var rec = new byte[Gt3Layout.CarSize];
    BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(0, 8), subset[i].CodeHash);
    BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(8, 8), 0x2222333344445555UL);
    BinaryPrimitives.WriteInt32LittleEndian(rec.AsSpan(24 + 27 * 8 + Gt3Layout.SettingPowerModifier * 4, 4), 1000);
    if (i > 0) templateJson.Append(',');
    templateJson.Append($"{{\"codeHash\":\"0x{subset[i].CodeHash:X16}\",\"recordBase64\":\"{Convert.ToBase64String(rec)}\",\"source\":\"synthetic-test\"}}");
}
templateJson.Append(']');
var synthTemplates = CarTemplates.FromJson(templateJson.ToString());

var doc2 = Gt3SaveDocument.Parse(BuildSyntheticSave(2, 3, 500, 1, firstCars));
var preview = doc2.PreviewAddAll(catalog, synthTemplates);
Check("addall preview owned", preview.AlreadyOwned.Count == 2, preview.AlreadyOwned.Count.ToString());
Check("addall preview will-add", preview.WillAdd.Count == 10, preview.WillAdd.Count.ToString());
Check("addall preview missing templates", preview.MissingTemplate.Count == catalog.ForRegion(Gt3Region.NtscU).Count - 12,
    preview.MissingTemplate.Count.ToString());
var addResult = doc2.AddAllCars(catalog, synthTemplates);
doc2.VerifySerialized();
var doc2Re = Gt3SaveDocument.Parse(doc2.Serialize());
Check("addall applies + verifies", doc2Re.CarCount == 12 && doc2Re.CrcValid);
Check("addall codes region-valid", doc2Re.Cars.All(c => catalog.Find(c.Code)?.ValidIn(Gt3Region.NtscU) == true));
Check("addall idempotent preview", doc2Re.PreviewAddAll(catalog, synthTemplates).WillAdd.Count == 0);

// Cap behavior: 199 cars + add-all subset -> only 1 slot.
var doc3 = Gt3SaveDocument.Parse(BuildSyntheticSave(199, 0, 0, 1));
var capPreview = doc3.PreviewAddAll(catalog, synthTemplates);
Check("cap preview", capPreview.WillAdd.Count == 1 && capPreview.SkippedForCap.Count == 11,
    $"willAdd={capPreview.WillAdd.Count} cap={capPreview.SkippedForCap.Count}");

// Duplicate/delete/export/import.
var doc4 = Gt3SaveDocument.Parse(BuildSyntheticSave(2, 1, 0, 1, firstCars));
doc4.DuplicateCar(0);
Check("duplicate", doc4.CarCount == 3 && doc4.Cars[1].BytesEqual(doc4.Cars[0]));
var exported = doc4.ExportCar(2);
doc4.DeleteCar(0);
Check("delete", doc4.CarCount == 2);
doc4.ImportCar(exported);
Check("import", doc4.CarCount == 3 && doc4.Cars[2].BytesEqual(CarRecord.FromBytes(exported)));
doc4.VerifySerialized();
CheckThrows("import bad length throws", () => doc4.ImportCar(new byte[100]));
CheckThrows("parse garbage throws", () => Gt3SaveDocument.Parse(new byte[100]));
CheckThrows("parse truncated throws", () => Gt3SaveDocument.Parse(synthetic.AsSpan(0, 400).ToArray()));

// PAL region + language.
var palDoc = Gt3SaveDocument.Parse(BuildSyntheticSave(1, 0, 0, 2));
Check("pal language region", palDoc.Region == Gt3Region.Pal);
Check("pal catalog excludes diablo", catalog.ForRegion(Gt3Region.Pal).All(c => c.Label != "diablo_gt_00"));

// ---------- PSU ----------
byte[] BuildSyntheticPsu(byte[] gameData)
{
    using var ms = new MemoryStream();
    byte[] Entry(string name, ushort mode, uint length)
    {
        var e = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(0, 2), mode);
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(4, 4), length);
        Encoding.ASCII.GetBytes(name).CopyTo(e.AsSpan(0x40, name.Length));
        return e;
    }
    ms.Write(Entry("BASCUS-97102GAMEDATA", 0x8020, 5));
    ms.Write(Entry(".", 0x8020, 0));
    ms.Write(Entry("..", 0x8020, 0));
    ms.Write(Entry("BASCUS-97102GAMEDATA", 0x8010, (uint)gameData.Length));
    ms.Write(gameData);
    int padded = (gameData.Length + 1023) / 1024 * 1024;
    for (int i = gameData.Length; i < padded; i++) ms.WriteByte(0);
    var icon = Encoding.ASCII.GetBytes("icon-sys-dummy");
    ms.Write(Entry("icon.sys", 0x8010, (uint)icon.Length));
    ms.Write(icon);
    for (int i = icon.Length; i < 1024; i++) ms.WriteByte(0);
    return ms.ToArray();
}

var psuBytes = BuildSyntheticPsu(synthetic);
var psu = PsuFile.Parse(psuBytes);
Check("psu parse dir", psu.DirectoryName == "BASCUS-97102GAMEDATA");
int gdIndex = psu.FindGameDataEntry();
Check("psu find gamedata", gdIndex >= 0 && psu.GetFileData(gdIndex).AsSpan().SequenceEqual(synthetic));
Check("psu untouched round-trip", psu.Serialize().AsSpan().SequenceEqual(psuBytes));
var editedDoc = Gt3SaveDocument.Parse(synthetic);
editedDoc.MaxCredits();
psu.ReplaceFileData(gdIndex, editedDoc.Serialize());
var psuRe = PsuFile.Parse(psu.Serialize());
var psuDoc = Gt3SaveDocument.Parse(psuRe.GetFileData(psuRe.FindGameDataEntry()));
Check("psu replace verifies", psuDoc.Credits == 99_999_999 && psuDoc.CrcValid);

// ---------- PS2 card (synthetic) ----------
byte[] BuildSyntheticCard(byte[] gameData)
{
    const int pageLen = 512, pagesPerCluster = 2, clusterSize = 1024;
    const int clustersPerCard = 8192, allocOffset = 64, allocEnd = 8128;
    var image = new byte[clustersPerCard * clusterSize];

    void WriteCluster(int abs, byte[] data) => data.CopyTo(image.AsSpan(abs * clusterSize, clusterSize));
    byte[] Entry(string name, ushort mode, uint length, uint cluster, uint dirEntry = 0)
    {
        var e = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(0, 2), mode);
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(4, 4), length);
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(0x10, 4), cluster);
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(0x14, 4), dirEntry);
        Encoding.ASCII.GetBytes(name).CopyTo(e.AsSpan(0x40, name.Length));
        return e;
    }

    // Superblock (page 0).
    var sb = new byte[512];
    Encoding.ASCII.GetBytes("Sony PS2 Memory Card Format ").AsSpan().CopyTo(sb);
    Encoding.ASCII.GetBytes("1.2.0.0").CopyTo(sb.AsSpan(0x1C, 7));
    BinaryPrimitives.WriteUInt16LittleEndian(sb.AsSpan(0x28, 2), pageLen);
    BinaryPrimitives.WriteUInt16LittleEndian(sb.AsSpan(0x2A, 2), pagesPerCluster);
    BinaryPrimitives.WriteUInt16LittleEndian(sb.AsSpan(0x2C, 2), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0x30, 4), clustersPerCard);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0x34, 4), allocOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0x38, 4), allocEnd);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0x3C, 4), 0);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0x40, 4), 1023);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0x44, 4), 1022);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0x50, 4), 16); // ifc_list[0]
    for (int i = 1; i < 32; i++) BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0x50 + i * 4, 4), 0xFFFFFFFF);
    for (int i = 0; i < 32; i++) BinaryPrimitives.WriteInt32LittleEndian(sb.AsSpan(0xD0 + i * 4, 4), -1);
    sb[0x150] = 2; sb[0x151] = 0x52;
    sb.CopyTo(image.AsSpan(0, 512));

    // FAT: indirect cluster 16 -> FAT clusters 17..48 (32 clusters = 8192 entries).
    var indirect = new byte[clusterSize];
    for (int i = 0; i < 32; i++)
        BinaryPrimitives.WriteUInt32LittleEndian(indirect.AsSpan(i * 4, 4), (uint)(17 + i));
    WriteCluster(16, indirect);

    var fat = new uint[8192];
    void SetChain(params int[] rels)
    {
        for (int i = 0; i < rels.Length; i++)
            fat[rels[i]] = i + 1 < rels.Length ? 0x80000000u | (uint)rels[i + 1] : 0xFFFFFFFFu;
    }
    // Relative clusters: 0=root dir, 1=GT3 dir, 2..=GAMEDATA, then icon.sys.
    int gdClusters = (gameData.Length + clusterSize - 1) / clusterSize;
    var gdRels = Enumerable.Range(2, gdClusters).ToArray();
    int iconRel = 2 + gdClusters;
    SetChain(0);
    SetChain(1);
    SetChain(gdRels);
    SetChain(iconRel);
    for (int fc = 0; fc < 32; fc++)
    {
        var data = new byte[clusterSize];
        for (int e = 0; e < 256; e++)
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(e * 4, 4), fat[fc * 256 + e]);
        WriteCluster(17 + fc, data);
    }

    // Root directory (relative 0): ".", "..", GT3 dir. Third entry needs a
    // second cluster; place overflow clusters after the file data.
    int rootSecond = iconRel + 1;
    int dirSecond = iconRel + 2;
    var root = new byte[clusterSize];
    Entry(".", 0x8023, 3, 0).CopyTo(root.AsSpan(0, 512));
    Entry("..", 0x8020, 0, 0).CopyTo(root.AsSpan(512, 512));
    WriteCluster(allocOffset + 0, root);
    var root2 = new byte[clusterSize];
    Entry("BASCUS-97102GAMEDATA", 0x8023, 4, 1).CopyTo(root2.AsSpan(0, 512));
    fat[0] = 0x80000000u | (uint)rootSecond;
    fat[rootSecond] = 0xFFFFFFFFu;
    var fat0 = new byte[clusterSize];
    for (int e = 0; e < 256; e++) BinaryPrimitives.WriteUInt32LittleEndian(fat0.AsSpan(e * 4, 4), fat[e]);
    WriteCluster(17, fat0);
    WriteCluster(allocOffset + rootSecond, root2);

    // GT3 directory (relative 1): ".", "..", GAMEDATA, icon.sys -> 2 clusters.
    fat[1] = 0x80000000u | (uint)dirSecond;
    fat[dirSecond] = 0xFFFFFFFFu;
    for (int e = 0; e < 256; e++) BinaryPrimitives.WriteUInt32LittleEndian(fat0.AsSpan(e * 4, 4), fat[e]);
    WriteCluster(17, fat0);
    var dir1 = new byte[clusterSize];
    Entry(".", 0x8023, 0, 0, 2).CopyTo(dir1.AsSpan(0, 512));
    Entry("..", 0x8020, 0, 0).CopyTo(dir1.AsSpan(512, 512));
    WriteCluster(allocOffset + 1, dir1);
    var dir2 = new byte[clusterSize];
    Entry("BASCUS-97102GAMEDATA", 0x8013, (uint)gameData.Length, 2).CopyTo(dir2.AsSpan(0, 512));
    Entry("icon.sys", 0x8013, 14, (uint)iconRel).CopyTo(dir2.AsSpan(512, 512));
    WriteCluster(allocOffset + dirSecond, dir2);

    for (int i = 0; i < gdClusters; i++)
    {
        var chunk = new byte[clusterSize];
        int count = Math.Min(clusterSize, gameData.Length - i * clusterSize);
        gameData.AsSpan(i * clusterSize, count).CopyTo(chunk);
        WriteCluster(allocOffset + gdRels[i], chunk);
    }
    var iconData = new byte[clusterSize];
    Encoding.ASCII.GetBytes("icon-sys-dummy").AsSpan().CopyTo(iconData);
    WriteCluster(allocOffset + iconRel, iconData);
    return image;
}

var cardBytes = BuildSyntheticCard(synthetic);
var card = Ps2CardImage.Parse(cardBytes);
Check("card list dirs", card.ListRootDirectories().Contains("BASCUS-97102GAMEDATA"));
Check("card read gamedata", card.ReadFile("BASCUS-97102GAMEDATA", "BASCUS-97102GAMEDATA").AsSpan().SequenceEqual(synthetic));

// Grow the save via Add All (synthetic templates), write back, re-read.
var growDoc = Gt3SaveDocument.Parse(synthetic);
growDoc.AddAllCars(catalog, synthTemplates);
var grown = growDoc.Serialize();
var newCardBytes = card.ReplaceFile("BASCUS-97102GAMEDATA", "BASCUS-97102GAMEDATA", grown);
var card2 = Ps2CardImage.Parse(newCardBytes);
Check("card replace grow readback", card2.ReadFile("BASCUS-97102GAMEDATA", "BASCUS-97102GAMEDATA").AsSpan().SequenceEqual(grown));
Check("card icon intact", Encoding.ASCII.GetString(card2.ReadFile("BASCUS-97102GAMEDATA", "icon.sys")) == "icon-sys-dummy");
var grownDoc = Gt3SaveDocument.Parse(card2.ReadFile("BASCUS-97102GAMEDATA", "BASCUS-97102GAMEDATA"));
Check("card grown save valid", grownDoc.CarCount == 12 && grownDoc.CrcValid);
// Shrink back.
var shrunkBytes = card2.ReplaceFile("BASCUS-97102GAMEDATA", "BASCUS-97102GAMEDATA", synthetic);
var card3 = Ps2CardImage.Parse(shrunkBytes);
Check("card replace shrink readback", card3.ReadFile("BASCUS-97102GAMEDATA", "BASCUS-97102GAMEDATA").AsSpan().SequenceEqual(synthetic));

// ECC self-consistency.
var zeroPage = new byte[512];
var zeroEcc = Ps2Ecc.ComputePageEcc(zeroPage);
Check("ecc zero page", Enumerable.Range(0, 4).All(c => zeroEcc[c * 3] == 0x77 && zeroEcc[c * 3 + 1] == 0x7F && zeroEcc[c * 3 + 2] == 0x7F),
    string.Join(" ", zeroEcc.Select(b => b.ToString("X2"))));
var onePage = new byte[512];
onePage[0] = 0x01;
var ecc = Ps2Ecc.ComputePageEcc(onePage);
Check("ecc single bit", ecc[0] == 0x70 && ecc[1] == 0x00 && ecc[2] == 0x7F, $"{ecc[0]:X2} {ecc[1]:X2} {ecc[2]:X2}");

// ---------- Real container fixtures (optional) ----------
string? fixturesDir = Environment.GetEnvironmentVariable("GT3_FIXTURES")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "workspace", "gt3-editor-research", "containers", "fixtures");
if (Directory.Exists(fixturesDir))
{
    Console.WriteLine($"INFO fixtures dir: {fixturesDir}");
    string mc02 = Path.Combine(fixturesDir, "mc02.ps2");
    if (File.Exists(mc02))
    {
        var fxImg = File.ReadAllBytes(mc02);
        // ECC: every programmed page of this real fxCard must reproduce its stored ECC.
        int pages = fxImg.Length / 528, programmed = 0, mismatches = 0;
        for (int p = 0; p < pages; p++)
        {
            var page = fxImg.AsSpan(p * 528, 512);
            bool erased = true;
            foreach (byte b in page) if (b != 0xFF) { erased = false; break; }
            if (erased) continue;
            programmed++;
            var fxEcc = Ps2Ecc.ComputePageEcc(page);
            if (!fxEcc.AsSpan().SequenceEqual(fxImg.AsSpan(p * 528 + 512, 12))) mismatches++;
        }
        Check("fixture mc02 fxEcc all programmed pages", mismatches == 0, $"programmed={programmed} mismatches={mismatches}");

        Check("fixture mc02 empty root", Ps2CardImage.Parse(fxImg).ListRootDirectories().Count == 0);
    }
    string mc01Path = Path.Combine(fixturesDir, "mc01.ps2");
    if (File.Exists(mc01Path))
    {
        var fxImg1 = File.ReadAllBytes(mc01Path);
        int CountEccMismatches(byte[] image)
        {
            int mism = 0;
            for (int pg = 0; pg < image.Length / 528; pg++)
            {
                var page = image.AsSpan(pg * 528, 512);
                bool erased = true;
                foreach (byte b in page) if (b != 0xFF) { erased = false; break; }
                if (erased) continue;
                if (!Ps2Ecc.ComputePageEcc(page).AsSpan().SequenceEqual(image.AsSpan(pg * 528 + 512, 12))) mism++;
            }
            return mism;
        }
        int mismBefore = CountEccMismatches(fxImg1);
        var fxCard = Ps2CardImage.Parse(fxImg1);
        var dirs = fxCard.ListRootDirectories();
        Check("fixture mc01 dirs", dirs.Count > 0, string.Join(",", dirs));
        Console.WriteLine($"INFO mc01 freeBytes={fxCard.FreeBytes:N0} eccMismatchesBefore={mismBefore}");
        var firstDir = dirs[0];
        var files = fxCard.ListFiles(firstDir);
        if (files.Count > 0)
        {
            var targetName = files[0];
            var original = fxCard.ReadFile(firstDir, targetName);
            var sibling = files.Count > 1 ? fxCard.ReadFile(firstDir, files[1]) : null;
            var fxGrown = new byte[original.Length + 92_880];
            original.CopyTo(fxGrown, 0);
            for (int i = original.Length; i < fxGrown.Length; i++) fxGrown[i] = (byte)(i % 251);
            var fxNewImg = fxCard.ReplaceFile(firstDir, targetName, fxGrown);
            var fxCard2 = Ps2CardImage.Parse(fxNewImg);
            Check("fixture mc01 grow readback", fxCard2.ReadFile(firstDir, targetName).AsSpan().SequenceEqual(fxGrown));
            if (sibling is not null)
                Check("fixture mc01 sibling intact", fxCard2.ReadFile(firstDir, files[1]).AsSpan().SequenceEqual(sibling));
            int mismAfter = CountEccMismatches(fxNewImg);
            Check("fixture mc01 edited ecc no worse", mismAfter <= mismBefore, $"before={mismBefore} after={mismAfter}");
            var fxCard3 = Ps2CardImage.Parse(fxImg1);
            bool threw = false;
            try { fxCard3.ReplaceFile(firstDir, targetName, new byte[64 * 1024 * 1024]); }
            catch (Gt3FormatException) { threw = true; }
            Check("fixture mc01 card-full throws", threw && fxCard3.ReadFile(firstDir, targetName).AsSpan().SequenceEqual(original));
        }
    }
    string psuPath = Path.Combine(fixturesDir, "BESCES-50501REZ.fxPsu");
    string mc01 = Path.Combine(fixturesDir, "mc01.ps2");
    if (File.Exists(psuPath))
    {
        var fxPsuBytes = File.ReadAllBytes(psuPath);
        var fxPsu = PsuFile.Parse(fxPsuBytes);
        Check("fixture fxPsu round-trip", fxPsu.Serialize().AsSpan().SequenceEqual(fxPsuBytes));
        if (File.Exists(mc01))
        {
            var fxCard = Ps2CardImage.Parse(File.ReadAllBytes(mc01));
            var dirName = fxPsu.DirectoryName;
            bool crossOk = true; int compared = 0;
            foreach (var name in fxPsu.FileNames)
            {
                try
                {
                    var fromCard = fxCard.ReadFile(dirName, name);
                    int idx = fxPsu.FileNames.ToList().IndexOf(name);
                    // Compare via entry order: find entry index by name.
                    var fromPsu = fxPsu.GetFileDataByName(name);
                    compared++;
                    if (!fromCard.AsSpan().SequenceEqual(fromPsu)) crossOk = false;
                }
                catch (Gt3FormatException) { crossOk = false; }
            }
            Check("fixture fxPsu == fxCard payloads", crossOk && compared > 0, $"compared={compared}");
        }
    }
}
else
{
    Console.WriteLine("INFO no fixtures dir; container fixture tests skipped.");
}

// ---------- Real samples (optional) ----------
string? samplesDir = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("GT3_SAMPLES");
if (!string.IsNullOrEmpty(samplesDir) && Directory.Exists(samplesDir))
{
    Console.WriteLine($"INFO samples dir: {samplesDir}");
    foreach (var file in Directory.EnumerateFiles(samplesDir, "*", SearchOption.AllDirectories))
    {
        if (file.Contains("/templates/", StringComparison.Ordinal)) continue; // harvested car records, not saves
        var ext = Path.GetExtension(file).ToLowerInvariant();
        try
        {
            if (ext == ".psu")
            {
                var p = PsuFile.Parse(File.ReadAllBytes(file));
                Check($"sample psu round-trip {Path.GetFileName(file)}", p.Serialize().AsSpan().SequenceEqual(File.ReadAllBytes(file)));
                int idx = p.FindGameDataEntry();
                if (idx >= 0)
                {
                    var d = Gt3SaveDocument.Parse(p.GetFileData(idx), Gt3RegionInfo.FromFolderName(p.DirectoryName));
                    Check($"sample psu save parse {Path.GetFileName(file)}", d.CrcValid, $"cars={d.CarCount} region={d.Region}");
                    var prev = d.PreviewAddAll(catalog, templates);
                    Console.WriteLine($"INFO {Path.GetFileName(file)}: region={d.Region} cars={d.CarCount} addAll willAdd={prev.WillAdd.Count} owned={prev.AlreadyOwned.Count} missingTpl={prev.MissingTemplate.Count} cap={prev.SkippedForCap.Count}");
                    d.AddAllCars(catalog, templates);
                    d.VerifySerialized();
                    Check($"sample psu addall verifies {Path.GetFileName(file)}", true);
                }
            }
            else if (ext == ".bin" || ext == ".sav" || ext == ".gamedata" || file.Contains("GAMEDATA", StringComparison.OrdinalIgnoreCase))
            {
                var bytes = File.ReadAllBytes(file);
                var d = Gt3SaveDocument.Parse(bytes);
                Check($"sample raw round-trip {Path.GetFileName(file)}", d.Serialize().AsSpan().SequenceEqual(bytes));
                if (d.CrcValid)
                    Check($"sample raw crc {Path.GetFileName(file)}", true, $"cars={d.CarCount} region={d.Region} credits={d.Credits}");
                else
                    Console.WriteLine($"INFO {Path.GetFileName(file)}: stored CRC does not validate (bad-CRC sample; editor warns on open, edits rewrite CRC) cars={d.CarCount} region={d.Region}");
                var prev = d.PreviewAddAll(catalog, templates);
                Console.WriteLine($"INFO {Path.GetFileName(file)}: region={d.Region} cars={d.CarCount} credits={d.Credits} medals={d.MedalCounts()} addAll willAdd={prev.WillAdd.Count} owned={prev.AlreadyOwned.Count} missingTpl={prev.MissingTemplate.Count} cap={prev.SkippedForCap.Count}");
                d.AddAllCars(catalog, templates);
                d.MaxCredits();
                d.GoldAllLicenses();
                d.VerifySerialized();
                var re = Gt3SaveDocument.Parse(d.Serialize());
                Check($"sample raw edits verify {Path.GetFileName(file)}", re.CrcValid && re.Credits == 99_999_999 && re.MedalCounts().Gold == 48);
            }
        }
        catch (Exception ex)
        {
            Check($"sample {Path.GetFileName(file)}", false, ex.Message);
        }
    }
}
else
{
    Console.WriteLine("INFO no samples dir given; synthetic tests only.");
}

Console.WriteLine($"RESULT: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
