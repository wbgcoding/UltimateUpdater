using System.Buffers.Binary;

namespace UltimateUpdater.Services.Startup;

internal static class StartupApprovedCodec
{
    private const int ValueLength = 12;
    private const int FileTimeOffset = 4;

    /// <summary>
    /// A missing or malformed value is treated as enabled. Reading never changes the original bytes.
    /// </summary>
    internal static bool IsEnabled(ReadOnlySpan<byte> value) =>
        value.Length != ValueLength || (value[0] & 1) == 0;

    /// <summary>Creates a replacement value when the user explicitly toggles an entry.</summary>
    internal static byte[] Encode(bool enabled, DateTime utcNow)
    {
        var value = new byte[ValueLength];
        value[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
            BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(FileTimeOffset), utcNow.ToFileTimeUtc());

        return value;
    }
}
