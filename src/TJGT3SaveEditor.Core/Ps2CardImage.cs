using System.Buffers.Binary;
using System.Text;

namespace TJGT3SaveEditor.Core;

/// <summary>
/// PS2 memory-card image (PCSX2 .ps2/.mcd) reader/writer implementing the
/// public-domain file-system layout documented by Ross Ridge (mymc):
/// superblock geometry, double-indirect FAT, 512-byte directory entries.
/// Supports images with or without per-page ECC spare areas. Replacing a
/// file frees its old cluster chain, allocates a new one, and updates the
/// FAT and directory entry; every other byte of the card is preserved.
/// </summary>
public sealed class Ps2CardImage
{
    private const ushort ModeFile = 0x0010;
    private const ushort ModeDirectory = 0x0020;
    private const ushort ModeExists = 0x8000;
    private const uint FatAllocated = 0x80000000;
    private const uint FatEnd = 0xFFFFFFFF;
    private const uint FatFree = 0x7FFFFFFF; // Sony's free-cluster marker

    private readonly byte[] _image;
    private readonly int _pageLen;
    private readonly int _pagesPerCluster;
    private readonly int _pagesPerBlock;
    private readonly int _clustersPerCard;
    private readonly int _allocOffset;
    private readonly int _allocEnd;
    private readonly int _rootDirCluster;
    private readonly int[] _ifcList;
    private readonly HashSet<int> _badBlocks;
    private readonly int _spareLen; // 0 or 16

    private int ClusterSize => _pageLen * _pagesPerCluster;
    private int EntriesPerFatCluster => ClusterSize / 4;

    private readonly Dictionary<int, byte[]> _dirtyClusters = new(); // absolute cluster -> data
    private readonly Dictionary<int, byte[]> _fatClusterCache = new(); // absolute FAT cluster -> data

    private Ps2CardImage(byte[] image)
    {
        _image = image;
        if (image.Length < 512)
            throw new Gt3FormatException("Memory card image is too small.");
        var magic = Encoding.ASCII.GetString(image, 0, 28);
        if (!magic.StartsWith("Sony PS2 Memory Card Format"))
            throw new Gt3FormatException("This file is not a PS2 memory card image (bad superblock magic).");

        _pageLen = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(0x28, 2));
        _pagesPerCluster = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(0x2A, 2));
        _pagesPerBlock = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(0x2C, 2));
        _clustersPerCard = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x30, 4)));
        _allocOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x34, 4)));
        _allocEnd = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x38, 4)));
        _rootDirCluster = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x3C, 4)));

        if (_pageLen is not (512 or 1024) || _pagesPerCluster < 1 || _clustersPerCard < 1)
            throw new Gt3FormatException("Memory card geometry in the superblock looks invalid.");

        _ifcList = new int[32];
        for (int i = 0; i < 32; i++)
        {
            uint ifc = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x50 + i * 4, 4));
            _ifcList[i] = ifc == 0xFFFFFFFF ? -1 : checked((int)ifc);
        }

        _badBlocks = new HashSet<int>();
        for (int i = 0; i < 32; i++)
        {
            int block = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(0xD0 + i * 4, 4));
            if (block >= 0) _badBlocks.Add(block);
        }

        long totalPages = (long)_clustersPerCard * _pagesPerCluster;
        if (image.Length == totalPages * _pageLen) _spareLen = 0;
        else if (image.Length == totalPages * (_pageLen + 16)) _spareLen = 16;
        else throw new Gt3FormatException($"Memory card image size {image.Length} does not match its superblock geometry.");
    }

    public static Ps2CardImage Parse(byte[] image) => new((byte[])image.Clone());

    // ---- Low-level page/cluster access ----

    private byte[] ReadPage(int pageIndex)
    {
        int offset = pageIndex * (_pageLen + _spareLen);
        return _image.AsSpan(offset, _pageLen).ToArray();
    }

    private byte[] ReadCluster(int absoluteCluster)
    {
        if (_dirtyClusters.TryGetValue(absoluteCluster, out var dirty))
            return (byte[])dirty.Clone();
        if (_fatClusterCache.TryGetValue(absoluteCluster, out var fat))
            return (byte[])fat.Clone();
        var data = new byte[ClusterSize];
        for (int p = 0; p < _pagesPerCluster; p++)
            ReadPage(absoluteCluster * _pagesPerCluster + p).CopyTo(data.AsSpan(p * _pageLen, _pageLen));
        return data;
    }

    private void WriteCluster(int absoluteCluster, byte[] data)
    {
        if (data.Length != ClusterSize) throw new ArgumentException("Cluster data has wrong length.");
        _dirtyClusters[absoluteCluster] = (byte[])data.Clone();
    }

    // ---- FAT ----

    private (int FatCluster, int EntryOffset) LocateFatEntry(int relativeIndex)
    {
        int perCluster = EntriesPerFatCluster;
        int indirectIndex = relativeIndex / perCluster;
        int dblIndex = indirectIndex / perCluster;
        if (dblIndex >= _ifcList.Length)
            throw new Gt3FormatException("FAT index out of range.");
        int indirectCluster = _ifcList[dblIndex];
        var indirect = ReadCluster(indirectCluster);
        int fatCluster = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(indirect.AsSpan((indirectIndex % perCluster) * 4, 4)));
        return (fatCluster, (relativeIndex % perCluster) * 4);
    }

    private uint GetFatEntry(int relativeIndex)
    {
        var (fatCluster, offset) = LocateFatEntry(relativeIndex);
        if (!_fatClusterCache.TryGetValue(fatCluster, out var data))
        {
            data = ReadCluster(fatCluster);
            _fatClusterCache[fatCluster] = data;
        }
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
    }

    private void SetFatEntry(int relativeIndex, uint value)
    {
        var (fatCluster, offset) = LocateFatEntry(relativeIndex);
        if (!_fatClusterCache.TryGetValue(fatCluster, out var data))
        {
            data = ReadCluster(fatCluster);
            _fatClusterCache[fatCluster] = data;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), value);
    }

    private List<int> ReadChain(int relativeStart)
    {
        var chain = new List<int>();
        var seen = new HashSet<int>();
        int current = relativeStart;
        while (true)
        {
            if (current < 0 || current >= _allocEnd)
                throw new Gt3FormatException("Cluster chain runs outside the allocatable area.");
            if (!seen.Add(current))
                throw new Gt3FormatException("Cluster chain loops — the card image looks corrupt.");
            chain.Add(current);
            uint entry = GetFatEntry(current);
            if (entry == FatEnd) break;
            if ((entry & FatAllocated) == 0)
                throw new Gt3FormatException("Cluster chain hits a free cluster — the card image looks corrupt.");
            current = checked((int)(entry & 0x7FFFFFFF));
        }
        return chain;
    }

    private byte[] ReadChainData(int relativeStart)
    {
        var chain = ReadChain(relativeStart);
        var data = new byte[chain.Count * ClusterSize];
        for (int i = 0; i < chain.Count; i++)
            ReadCluster(_allocOffset + chain[i]).CopyTo(data.AsSpan(i * ClusterSize, ClusterSize));
        return data;
    }

    // ---- Directories ----

    private sealed class DirEntry
    {
        public required ushort Mode { get; init; }
        public required uint Length { get; init; }
        public required uint Cluster { get; init; }
        public required string Name { get; init; }
        public required int IndexInParent { get; init; }
        public bool Exists => (Mode & ModeExists) != 0;
        public bool IsDirectory => (Mode & ModeDirectory) != 0;
        public bool IsFile => (Mode & ModeFile) != 0;
    }

    private static string ReadEntryName(ReadOnlySpan<byte> entry)
    {
        int end = 0x40;
        while (end < 0x40 + 32 && entry[end] != 0) end++;
        return Encoding.ASCII.GetString(entry.Slice(0x40, end - 0x40));
    }

    private List<DirEntry> ReadDirectory(int relativeStart, int entryCount)
    {
        var data = ReadChainData(relativeStart);
        var entries = new List<DirEntry>();
        int maxEntries = data.Length / 512;
        int count = entryCount > 0 ? Math.Min(entryCount, maxEntries) : maxEntries;
        for (int i = 0; i < count; i++)
        {
            var span = data.AsSpan(i * 512, 512);
            entries.Add(new DirEntry
            {
                Mode = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(0, 2)),
                Length = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4, 4)),
                Cluster = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(0x10, 4)),
                Name = ReadEntryName(span),
                IndexInParent = i
            });
        }
        return entries;
    }

    private List<DirEntry> ReadRootDirectory()
    {
        // Root entry count lives in the first root entry's length field.
        var firstCluster = ReadCluster(_allocOffset + _rootDirCluster);
        int count = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(firstCluster.AsSpan(4, 4)));
        return ReadDirectory(_rootDirCluster, count);
    }

    public IReadOnlyList<string> ListRootDirectories() =>
        ReadRootDirectory().Where(e => e.Exists && e.IsDirectory && e.Name != "." && e.Name != "..")
            .Select(e => e.Name).ToList();

    /// <summary>File names inside a named save folder on the card.</summary>
    public IReadOnlyList<string> ListFiles(string directoryName) =>
        OpenDirectory(directoryName).Entries.Where(e => e.Exists && e.IsFile).Select(e => e.Name).ToList();

    private (DirEntry Dir, List<DirEntry> Entries) OpenDirectory(string directoryName)
    {
        var root = ReadRootDirectory();
        var dir = root.FirstOrDefault(e => e.Exists && e.IsDirectory &&
            string.Equals(e.Name, directoryName, StringComparison.OrdinalIgnoreCase))
            ?? throw new Gt3FormatException($"Save folder '{directoryName}' was not found on this memory card.");
        var entries = ReadDirectory(checked((int)dir.Cluster), checked((int)dir.Length));
        return (dir, entries);
    }

    public byte[] ReadFile(string directoryName, string fileName)
    {
        var (_, entries) = OpenDirectory(directoryName);
        var file = entries.FirstOrDefault(e => e.Exists && e.IsFile &&
            string.Equals(e.Name, fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new Gt3FormatException($"File '{fileName}' was not found in save folder '{directoryName}'.");
        if (file.Length == 0) return Array.Empty<byte>();
        var data = ReadChainData(checked((int)file.Cluster));
        return data.AsSpan(0, checked((int)file.Length)).ToArray();
    }

    // ---- Writing ----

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

    private bool ClusterInBadBlock(int relativeIndex)
    {
        int block = (_allocOffset + relativeIndex) * _pagesPerCluster / _pagesPerBlock;
        return _badBlocks.Contains(block);
    }

    /// <summary>Free clusters available for allocation (excludes bad blocks).</summary>
    public int FreeClusterCount
    {
        get
        {
            int free = 0;
            for (int rel = 0; rel < _allocEnd; rel++)
            {
                if (ClusterInBadBlock(rel)) continue;
                if ((GetFatEntry(rel) & FatAllocated) == 0) free++;
            }
            return free;
        }
    }

    public long FreeBytes => (long)FreeClusterCount * ClusterSize;

    /// <summary>
    /// Replaces a file's contents and returns the new card image. Capacity
    /// is checked before anything changes; the old chain is reused first,
    /// then the lowest free clusters; surplus clusters are freed with the
    /// Sony free marker (0x7FFFFFFF). The directory entry is updated last.
    /// </summary>
    public byte[] ReplaceFile(string directoryName, string fileName, byte[] newData)
    {
        var (dir, entries) = OpenDirectory(directoryName);
        var file = entries.FirstOrDefault(e => e.Exists && e.IsFile &&
            string.Equals(e.Name, fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new Gt3FormatException($"File '{fileName}' was not found in save folder '{directoryName}'.");

        int needed = newData.Length == 0 ? 0 : (newData.Length + ClusterSize - 1) / ClusterSize;
        var oldChain = file.Length > 0 && file.Cluster != FatEnd
            ? ReadChain(checked((int)file.Cluster))
            : new List<int>();

        // Capacity check before mutating anything.
        int available = oldChain.Count + FreeClusterCount;
        if (needed > available)
            throw new Gt3FormatException(
                $"Not enough free space on this memory card: the edited save needs {needed * ClusterSize:N0} bytes but only {available * ClusterSize:N0} bytes are available. Free up space or use a card with more room.");

        // Choose the new chain: old clusters first, then lowest free ones.
        var allocated = new List<int>();
        foreach (int rel in oldChain)
        {
            if (allocated.Count >= needed) break;
            allocated.Add(rel);
        }
        for (int rel = 0; rel < _allocEnd && allocated.Count < needed; rel++)
        {
            if (allocated.Contains(rel)) continue;
            if (ClusterInBadBlock(rel)) continue;
            if ((GetFatEntry(rel) & FatAllocated) != 0) continue;
            allocated.Add(rel);
        }
        // Free surplus old clusters with the Sony free marker.
        foreach (int rel in oldChain)
            if (!allocated.Contains(rel))
                SetFatEntry(rel, FatFree);

        for (int i = 0; i < allocated.Count; i++)
        {
            uint next = i + 1 < allocated.Count ? FatAllocated | (uint)allocated[i + 1] : FatEnd;
            SetFatEntry(allocated[i], next);
            var chunk = new byte[ClusterSize];
            int srcOffset = i * ClusterSize;
            int count = Math.Min(ClusterSize, newData.Length - srcOffset);
            if (count > 0) newData.AsSpan(srcOffset, count).CopyTo(chunk);
            WriteCluster(_allocOffset + allocated[i], chunk);
        }

        // Update the directory entry (length, first cluster, modified time).
        var dirData = ReadChainData(checked((int)dir.Cluster));
        int entryOffset = file.IndexInParent * 512;
        BinaryPrimitives.WriteUInt32LittleEndian(dirData.AsSpan(entryOffset + 4, 4), checked((uint)newData.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(dirData.AsSpan(entryOffset + 0x10, 4),
            allocated.Count > 0 ? (uint)allocated[0] : FatEnd);
        NowTimestamp().CopyTo(dirData.AsSpan(entryOffset + 0x18, 8));

        var dirChain = ReadChain(checked((int)dir.Cluster));
        for (int i = 0; i < dirChain.Count; i++)
        {
            var chunk = dirData.AsSpan(i * ClusterSize, ClusterSize).ToArray();
            WriteCluster(_allocOffset + dirChain[i], chunk);
        }

        return BuildImage();
    }

    private byte[] BuildImage()
    {
        var output = (byte[])_image.Clone();
        // FAT clusters first (they live in the cache), then data clusters.
        foreach (var (cluster, data) in _fatClusterCache)
            WriteClusterToImage(output, cluster, data);
        foreach (var (cluster, data) in _dirtyClusters)
            WriteClusterToImage(output, cluster, data);
        return output;
    }

    private void WriteClusterToImage(byte[] image, int absoluteCluster, byte[] data)
    {
        for (int p = 0; p < _pagesPerCluster; p++)
        {
            int pageIndex = absoluteCluster * _pagesPerCluster + p;
            int offset = pageIndex * (_pageLen + _spareLen);
            var page = data.AsSpan(p * _pageLen, _pageLen);
            page.CopyTo(image.AsSpan(offset, _pageLen));
            if (_spareLen == 16)
            {
                var ecc = Ps2Ecc.ComputePageEcc(page);
                ecc.CopyTo(image.AsSpan(offset + _pageLen, 12));
                // Spare bytes 12-15 are unused: keep the card's own values.
            }
        }
    }
}

/// <summary>
/// PS2 memory-card page ECC (Hamming code verified against real card
/// images): each 512-byte page splits into four 128-byte chunks; each chunk
/// gets 3 ECC bytes (column parity, line parity 0, line parity 1) stored in
/// order at spare offsets 0-11. An all-zero chunk yields 0x77, 0x7F, 0x7F.
/// The emulated PS2 card driver verifies this ECC on every read, so every
/// page written into a raw (528-byte page) image must carry fresh ECC.
/// </summary>
public static class Ps2Ecc
{
    public static byte[] ComputePageEcc(ReadOnlySpan<byte> page)
    {
        if (page.Length != 512) throw new ArgumentException("ECC is defined for 512-byte pages.");
        var ecc = new byte[12];
        for (int chunk = 0; chunk < 4; chunk++)
        {
            var (c, l0, l1) = ComputeChunkEcc(page.Slice(chunk * 128, 128));
            ecc[chunk * 3] = c;
            ecc[chunk * 3 + 1] = l0;
            ecc[chunk * 3 + 2] = l1;
        }
        return ecc;
    }

    private static (byte Column, byte Line0, byte Line1) ComputeChunkEcc(ReadOnlySpan<byte> chunk)
    {
        // Column parity: for selector s in {0,1,2}, even-group parity covers
        // chunk bits whose bit-position has bit s clear, odd-group the rest.
        int e0 = 0, e1 = 0, e2 = 0, o0 = 0, o1 = 0, o2 = 0;
        int line0 = 0x7F, line1 = 0x7F;
        for (int i = 0; i < 128; i++)
        {
            byte v = chunk[i];
            for (int j = 0; j < 8; j++)
            {
                if (((v >> j) & 1) == 0) continue;
                if ((j & 1) == 0) e0 ^= 1; else o0 ^= 1;
                if ((j & 2) == 0) e1 ^= 1; else o1 ^= 1;
                if ((j & 4) == 0) e2 ^= 1; else o2 ^= 1;
            }
            // Line parity: bytes with odd bit-parity contribute their index.
            if ((System.Numerics.BitOperations.PopCount(v) & 1) != 0)
            {
                line0 ^= (~i) & 0x7F;
                line1 ^= i;
            }
        }
        byte column = (byte)(0x77 ^ (e0 | (e1 << 1) | (e2 << 2) | (o0 << 4) | (o1 << 5) | (o2 << 6)));
        return (column, (byte)line0, (byte)line1);
    }
}
