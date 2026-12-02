using System.Buffers.Binary;

namespace TJGT3SaveEditor.Core;

/// <summary>
/// One 516-byte garage car record. The raw bytes are preserved exactly;
/// typed accessors read/write into them so unknown fields survive untouched.
/// Layout: Code/Color/Type (3×u64), 27 part codes (u64), 69 settings (i32).
/// </summary>
public sealed class CarRecord
{
    private readonly byte[] _raw;

    public CarRecord(byte[] raw)
    {
        if (raw.Length != Gt3Layout.CarSize)
            throw new Gt3FormatException($"Car record must be {Gt3Layout.CarSize} bytes, got {raw.Length}.");
        _raw = (byte[])raw.Clone();
    }

    public static CarRecord FromBytes(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != Gt3Layout.CarSize)
            throw new Gt3FormatException($"Car record must be {Gt3Layout.CarSize} bytes, got {raw.Length}.");
        return new CarRecord(raw.ToArray());
    }

    public CarRecord Clone() => new(_raw);

    public byte[] ToBytes() => (byte[])_raw.Clone();

    public ulong Code
    {
        get => BinaryPrimitives.ReadUInt64LittleEndian(_raw.AsSpan(0, 8));
        set => BinaryPrimitives.WriteUInt64LittleEndian(_raw.AsSpan(0, 8), value);
    }

    public ulong Color
    {
        get => BinaryPrimitives.ReadUInt64LittleEndian(_raw.AsSpan(8, 8));
        set => BinaryPrimitives.WriteUInt64LittleEndian(_raw.AsSpan(8, 8), value);
    }

    public ulong Type
    {
        get => BinaryPrimitives.ReadUInt64LittleEndian(_raw.AsSpan(16, 8));
        set => BinaryPrimitives.WriteUInt64LittleEndian(_raw.AsSpan(16, 8), value);
    }

    public ulong GetPart(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Gt3Layout.CarPartCount);
        return BinaryPrimitives.ReadUInt64LittleEndian(_raw.AsSpan(24 + index * 8, 8));
    }

    public void SetPart(int index, ulong value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Gt3Layout.CarPartCount);
        BinaryPrimitives.WriteUInt64LittleEndian(_raw.AsSpan(24 + index * 8, 8), value);
    }

    public int GetSetting(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Gt3Layout.CarSettingCount);
        return BinaryPrimitives.ReadInt32LittleEndian(_raw.AsSpan(24 + Gt3Layout.CarPartCount * 8 + index * 4, 4));
    }

    public void SetSetting(int index, int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Gt3Layout.CarSettingCount);
        BinaryPrimitives.WriteInt32LittleEndian(_raw.AsSpan(24 + Gt3Layout.CarPartCount * 8 + index * 4, 4), value);
    }

    public int PowerModifier => GetSetting(Gt3Layout.SettingPowerModifier);
    public int TravelMeter => GetSetting(Gt3Layout.SettingTravelMeter);

    public bool BytesEqual(CarRecord other) => _raw.AsSpan().SequenceEqual(other._raw);
}
