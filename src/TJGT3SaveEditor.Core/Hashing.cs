namespace TJGT3SaveEditor.Core;

/// <summary>Standard CRC-32 (IEEE 802.3, reflected) as used by GT3 saves.</summary>
public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}

/// <summary>
/// GT3's label string hash: seed = sum of label bytes (uint16), then for each
/// byte hash = rotl64(hash, 7) + byte. Car and part codes are these hashes.
/// </summary>
public static class Gt3Hash
{
    public static ulong Compute(string label)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(label);
        ushort sum = 0;
        foreach (byte b in bytes) sum = (ushort)(sum + b);
        ulong hash = sum;
        foreach (byte b in bytes)
            hash = ((hash << 7) | (hash >> 57)) + b;
        return hash;
    }
}
