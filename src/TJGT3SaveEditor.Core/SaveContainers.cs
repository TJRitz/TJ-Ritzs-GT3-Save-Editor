namespace TJGT3SaveEditor.Core;

public static class BackupHelper
{
    /// <summary>Copies the file to a timestamped .bak sibling. Returns the backup path.</summary>
    public static string BackupFile(string path)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string candidate = $"{path}.bak-{stamp}";
        int suffix = 1;
        while (File.Exists(candidate))
            candidate = $"{path}.bak-{stamp}-{suffix++}";
        File.Copy(path, candidate);
        return candidate;
    }

    /// <summary>
    /// Writes via a temp file in the same directory, then renames over the
    /// original — a crash mid-write never leaves a half-written save/card.
    /// </summary>
    public static void WriteAtomic(string path, byte[] data)
    {
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full) ?? ".";
        string temp = Path.Combine(dir, Path.GetFileName(full) + ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

/// <summary>One openable GT3 save inside some container (file, folder, .psu, card image).</summary>
public abstract class SaveLocation
{
    public abstract string DisplayName { get; }
    public abstract Gt3Region RegionHint { get; }
    public string? LastBackupPath { get; protected set; }

    public abstract byte[] ReadGameData();

    /// <summary>Writes edited game data back, after taking a timestamped backup.</summary>
    public abstract void WriteGameData(byte[] data);
}

public sealed class RawFileLocation : SaveLocation
{
    private readonly string _path;

    public RawFileLocation(string path) => _path = path;

    public override string DisplayName => Path.GetFileName(_path);

    public override Gt3Region RegionHint
    {
        get
        {
            var fromName = Gt3RegionInfo.FromFolderName(Path.GetFileName(_path));
            if (fromName != Gt3Region.Unknown) return fromName;
            return Gt3RegionInfo.FromFolderName(Path.GetFileName(Path.GetDirectoryName(_path) ?? ""));
        }
    }

    public override byte[] ReadGameData() => File.ReadAllBytes(_path);

    public override void WriteGameData(byte[] data)
    {
        LastBackupPath = BackupHelper.BackupFile(_path);
        BackupHelper.WriteAtomic(_path, data);
    }
}

public sealed class FolderFileLocation : SaveLocation
{
    private readonly string _gameDataPath;
    private readonly Gt3Region _region;

    public FolderFileLocation(string gameDataPath, Gt3Region region)
    {
        _gameDataPath = gameDataPath;
        _region = region;
    }

    public override string DisplayName => $"{Gt3RegionInfo.FolderName(_region)} (folder)";
    public override Gt3Region RegionHint => _region;
    public override byte[] ReadGameData() => File.ReadAllBytes(_gameDataPath);

    public override void WriteGameData(byte[] data)
    {
        LastBackupPath = BackupHelper.BackupFile(_gameDataPath);
        BackupHelper.WriteAtomic(_gameDataPath, data);
    }
}

public sealed class PsuLocation : SaveLocation
{
    private readonly string _path;
    private readonly PsuFile _psu;
    private readonly int _fileEntryIndex;

    public PsuLocation(string path)
    {
        _path = path;
        _psu = PsuFile.Parse(File.ReadAllBytes(path));
        _fileEntryIndex = _psu.FindGameDataEntry();
        if (_fileEntryIndex < 0)
            throw new Gt3FormatException("This .psu does not contain a GT3 GAMEDATA file.");
    }

    public override string DisplayName => $"{Path.GetFileName(_path)} ({_psu.DirectoryName})";
    public override Gt3Region RegionHint => Gt3RegionInfo.FromFolderName(_psu.DirectoryName);
    public override byte[] ReadGameData() => _psu.GetFileData(_fileEntryIndex);

    public override void WriteGameData(byte[] data)
    {
        LastBackupPath = BackupHelper.BackupFile(_path);
        _psu.ReplaceFileData(_fileEntryIndex, data);
        BackupHelper.WriteAtomic(_path, _psu.Serialize());
    }
}

public sealed class Ps2CardLocation : SaveLocation
{
    private readonly string _path;
    private readonly string _directoryName;

    public Ps2CardLocation(string path, string directoryName)
    {
        _path = path;
        _directoryName = directoryName;
    }

    public override string DisplayName => $"{Path.GetFileName(_path)} → {_directoryName}";
    public override Gt3Region RegionHint => Gt3RegionInfo.FromFolderName(_directoryName);

    /// <summary>Free space on the card, for display before writing.</summary>
    public long FreeBytes => Ps2CardImage.Parse(File.ReadAllBytes(_path)).FreeBytes;

    public override byte[] ReadGameData()
    {
        var card = Ps2CardImage.Parse(File.ReadAllBytes(_path));
        return card.ReadFile(_directoryName, _directoryName);
    }

    public override void WriteGameData(byte[] data)
    {
        var card = Ps2CardImage.Parse(File.ReadAllBytes(_path));
        var newImage = card.ReplaceFile(_directoryName, _directoryName, data);
        LastBackupPath = BackupHelper.BackupFile(_path);
        BackupHelper.WriteAtomic(_path, newImage);
    }
}

public static class SaveLoader
{
    private static readonly string[] RegionFolders =
    {
        "BASCUS-97102GAMEDATA", "BESCES-50294GAMEDATA", "BISCPS-15009GAMEDATA"
    };

    /// <summary>Finds every GT3 save location inside a file or folder path.</summary>
    public static IReadOnlyList<SaveLocation> FindLocations(string path)
    {
        if (Directory.Exists(path)) return FindInFolder(path);
        if (!File.Exists(path)) throw new Gt3FormatException($"Path not found: {path}");

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".psu") return new SaveLocation[] { new PsuLocation(path) };
        if (ext == ".ps2" || ext == ".mcd" || LooksLikeCardImage(path)) return FindInCard(path);
        return new SaveLocation[] { new RawFileLocation(path) };
    }

    private static bool LooksLikeCardImage(string path)
    {
        using var fs = File.OpenRead(path);
        if (fs.Length < 28) return false;
        var magic = new byte[28];
        fs.ReadExactly(magic);
        return System.Text.Encoding.ASCII.GetString(magic).StartsWith("Sony PS2 Memory Card Format");
    }

    private static IReadOnlyList<SaveLocation> FindInCard(string path)
    {
        var card = Ps2CardImage.Parse(File.ReadAllBytes(path));
        var locations = new List<SaveLocation>();
        foreach (var dir in card.ListRootDirectories())
        {
            if (RegionFolders.Contains(dir, StringComparer.OrdinalIgnoreCase))
                locations.Add(new Ps2CardLocation(path, dir));
        }
        if (locations.Count == 0)
            throw new Gt3FormatException("No GT3 save folder (BASCUS/BESCES/BISCPS GAMEDATA) was found on this memory card.");
        return locations;
    }

    private static IReadOnlyList<SaveLocation> FindInFolder(string path)
    {
        var locations = new List<SaveLocation>();

        void TryAdd(string folder)
        {
            var region = Gt3RegionInfo.FromFolderName(Path.GetFileName(folder));
            if (region == Gt3Region.Unknown) return;
            var expected = Path.Combine(folder, Gt3RegionInfo.FolderName(region));
            if (File.Exists(expected))
            {
                locations.Add(new FolderFileLocation(expected, region));
                return;
            }
            // Case-insensitive fallback: any file whose name matches the folder.
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (string.Equals(Path.GetFileName(file), Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase))
                {
                    locations.Add(new FolderFileLocation(file, region));
                    return;
                }
            }
        }

        TryAdd(path);
        foreach (var sub in Directory.EnumerateDirectories(path))
            TryAdd(sub);

        if (locations.Count == 0)
            throw new Gt3FormatException("No GT3 save folder (BASCUS/BESCES/BISCPS GAMEDATA) was found in this folder.");
        return locations;
    }
}
