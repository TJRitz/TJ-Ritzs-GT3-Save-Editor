using System.Buffers.Binary;
using System.Text;

namespace TJGT3SaveEditor.Core;

/// <summary>
/// EMS/uLaunchELF .psu container: a sequence of 512-byte directory entries.
/// The first entry is the save directory, followed by "." and ".." entries,
/// then one entry per file, each file entry followed by its data padded to a
/// 1024-byte boundary. Entry bytes are preserved verbatim; only the length
/// field of a replaced file changes.
/// </summary>
public sealed class PsuFile
{
    public const int EntrySize = 512;
    public const int DataAlignment = 1024;
    private const ushort ModeFile = 0x0010;
    private const ushort ModeDirectory = 0x0020;

    private sealed class Entry
    {
        public required byte[] Raw { get; init; }
        public required string Name { get; init; }
        public required ushort Mode { get; init; }
        public required uint Length { get; set; }
        public byte[]? Data { get; set; }
        public bool IsFile => (Mode & ModeFile) != 0 && Name != "." && Name != "..";
    }

    private readonly List<Entry> _entries = new();
    private readonly int _nameOffset;
    private readonly byte[] _original;
    private bool _dirty;

    public string DirectoryName => _entries.Count > 0 ? _entries[0].Name : "";

    private PsuFile(int nameOffset, byte[] original)
    {
        _nameOffset = nameOffset;
        _original = original;
    }

    private static string ReadName(byte[] entry, int offset)
    {
        int end = offset;
        while (end < offset + 32 && end < entry.Length && entry[end] != 0) end++;
        return Encoding.ASCII.GetString(entry, offset, end - offset);
    }

    private static int DetectNameOffset(byte[] data)
    {
        // PSU entries in the wild carry the name at 0x40 (card-style) or 28
        // (sceMcTblGetDir-style). The second entry is "." — use it as the tell.
        foreach (int candidate in new[] { 0x40, 28, 0x20 })
        {
            if (data.Length >= EntrySize * 2)
            {
                var second = data.AsSpan(EntrySize, EntrySize).ToArray();
                if (ReadName(second, candidate) == ".") return candidate;
            }
        }
        // Fallback: whichever offset makes the first entry printable.
        foreach (int candidate in new[] { 0x40, 28, 0x20 })
        {
            var name = ReadName(data.AsSpan(0, EntrySize).ToArray(), candidate);
            if (name.Length > 0 && name.All(c => c >= 32 && c < 127)) return candidate;
        }
        throw new Gt3FormatException("Could not recognize this .psu file's entry layout.");
    }

    public static PsuFile Parse(byte[] data)
    {
        if (data.Length < EntrySize || data.Length % EntrySize != 0)
            throw new Gt3FormatException("This .psu file has an invalid size (must be a multiple of 512).");

        int nameOffset = DetectNameOffset(data);
        var psu = new PsuFile(nameOffset, (byte[])data.Clone());
        int offset = 0;
        while (offset + EntrySize <= data.Length)
        {
            var raw = data.AsSpan(offset, EntrySize).ToArray();
            offset += EntrySize;
            var entry = new Entry
            {
                Raw = raw,
                Name = ReadName(raw, nameOffset),
                Mode = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(0, 2)),
                Length = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4, 4))
            };
            if (entry.IsFile)
            {
                int length = checked((int)entry.Length);
                if (offset + length > data.Length)
                    throw new Gt3FormatException($"File '{entry.Name}' in this .psu runs past the end of the file.");
                entry.Data = data.AsSpan(offset, length).ToArray();
                int padded = (length + DataAlignment - 1) / DataAlignment * DataAlignment;
                offset += padded;
            }
            psu._entries.Add(entry);
        }
        if (psu._entries.Count == 0)
            throw new Gt3FormatException("This .psu contains no entries.");
        if ((psu._entries[0].Mode & ModeDirectory) == 0)
            throw new Gt3FormatException("This .psu does not start with a save-directory entry.");
        return psu;
    }

    public int FindGameDataEntry()
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if (!e.IsFile) continue;
            if (string.Equals(e.Name, DirectoryName, StringComparison.OrdinalIgnoreCase)) return i;
            if (Gt3RegionInfo.FromFolderName(e.Name) != Gt3Region.Unknown) return i;
        }
        return -1;
    }

    public byte[] GetFileData(int entryIndex)
    {
        var entry = _entries[entryIndex];
        return entry.Data is null ? Array.Empty<byte>() : (byte[])entry.Data.Clone();
    }

    public byte[] GetFileDataByName(string name)
    {
        var entry = _entries.FirstOrDefault(e => e.IsFile &&
            string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new Gt3FormatException($"File '{name}' was not found in this .psu.");
        return entry.Data is null ? Array.Empty<byte>() : (byte[])entry.Data.Clone();
    }

    public void ReplaceFileData(int entryIndex, byte[] data)
    {
        var entry = _entries[entryIndex];
        entry.Data = (byte[])data.Clone();
        entry.Length = checked((uint)data.Length);
        _replacedIndex = entryIndex;
        _dirty = true;
    }

    private int _replacedIndex = -1;

    private static byte[] NowTimestamp()
    {
        var now = DateTime.UtcNow.AddHours(9); // card timestamps are JST (+9)
        var ts = new byte[8];
        ts[1] = (byte)now.Second;
        ts[2] = (byte)now.Minute;
        ts[3] = (byte)now.Hour;
        ts[4] = (byte)now.Day;
        ts[5] = (byte)now.Month;
        BinaryPrimitives.WriteUInt16LittleEndian(ts.AsSpan(6, 2), (ushort)now.Year);
        return ts;
    }

    public byte[] Serialize()
    {
        if (!_dirty) return (byte[])_original.Clone();
        using var ms = new MemoryStream();
        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            var raw = (byte[])entry.Raw.Clone();
            if (entry.IsFile)
                BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4, 4), entry.Length);
            if (i == _replacedIndex)
                NowTimestamp().CopyTo(raw.AsSpan(0x18, 8));
            ms.Write(raw);
            if (entry.IsFile)
            {
                var data = entry.Data ?? Array.Empty<byte>();
                ms.Write(data);
                int padded = (data.Length + DataAlignment - 1) / DataAlignment * DataAlignment;
                for (int pad = data.Length; pad < padded; pad++) ms.WriteByte(0);
            }
        }
        return ms.ToArray();
    }

    public IReadOnlyList<string> FileNames =>
        _entries.Where(e => e.IsFile).Select(e => e.Name).ToList();
}
