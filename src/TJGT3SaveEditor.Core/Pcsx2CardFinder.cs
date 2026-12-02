namespace TJGT3SaveEditor.Core;

public sealed record Pcsx2CardCandidate(
    string Path,
    bool IsFolderCard,
    long SizeBytes,
    DateTime LastWriteUtc,
    bool HasGt3Save,
    string Note);

/// <summary>
/// Locates PCSX2 memory cards in the places PCSX2 keeps them, so a first-time
/// user does not have to hunt through folders: Documents\PCSX2\memcards,
/// the PCSX2.ini-configured card folder when present, and common install
/// folders. Both .ps2/.mcd images and folder cards are returned.
/// </summary>
public static class Pcsx2CardFinder
{
    public static IReadOnlyList<string> SearchFolders()
    {
        var folders = new List<string>();
        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && !folders.Contains(path, StringComparer.OrdinalIgnoreCase))
                folders.Add(path);
        }

        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrEmpty(documents))
        {
            Add(Path.Combine(documents, "PCSX2", "memcards"));
            // PCSX2.ini can point the card folder elsewhere; honor it when readable.
            Add(ReadIniCardFolder(Path.Combine(documents, "PCSX2", "inis", "PCSX2.ini")));
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            Add(Path.Combine(userProfile, "Documents", "PCSX2", "memcards"));
            Add(Path.Combine(userProfile, "PCSX2", "memcards"));
        }

        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PCSX2", "memcards"));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "PCSX2", "memcards"));
        Add(@"C:\PCSX2\memcards");
        return folders;
    }

    private static string? ReadIniCardFolder(string iniPath)
    {
        try
        {
            if (!File.Exists(iniPath)) return null;
            foreach (var line in File.ReadLines(iniPath))
            {
                var trimmed = line.Trim();
                if (!trimmed.Contains("memcards", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = trimmed.IndexOf('=');
                if (eq < 0) continue;
                var value = trimmed[(eq + 1)..].Trim().Trim('"');
                if (value.Contains("memcards", StringComparison.OrdinalIgnoreCase))
                    return value;
            }
        }
        catch
        {
            // Best effort only; the standard folders are still searched.
        }
        return null;
    }

    public static IReadOnlyList<Pcsx2CardCandidate> FindCards()
    {
        var candidates = new List<Pcsx2CardCandidate>();
        foreach (var folder in SearchFolders())
        {
            if (!Directory.Exists(folder)) continue;

            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext != ".ps2" && ext != ".mcd") continue;
                var info = new FileInfo(file);
                candidates.Add(new Pcsx2CardCandidate(
                    file, false, info.Length, info.LastWriteTimeUtc,
                    HasGt3(file), "Memory card image"));
            }

            foreach (var dir in Directory.EnumerateDirectories(folder))
            {
                var info = new DirectoryInfo(dir);
                long size = 0;
                try { size = info.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
                catch { /* size is cosmetic */ }
                candidates.Add(new Pcsx2CardCandidate(
                    dir, true, size, info.LastWriteTimeUtc,
                    HasGt3(dir), "Folder memory card"));
            }
        }
        return candidates.OrderByDescending(c => c.HasGt3Save).ThenByDescending(c => c.LastWriteUtc).ToList();
    }

    private static bool HasGt3(string path)
    {
        try
        {
            return SaveLoader.FindLocations(path).Count > 0;
        }
        catch
        {
            return false;
        }
    }
}
