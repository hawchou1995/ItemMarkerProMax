using System.Buffers.Binary;

namespace Hikaria.ItemMarker.Framework;

/// <summary>
/// Minimal PNG header probe. The runtime accepts any decodable image, so a wrong size or a renamed non-PNG only
/// shows up as a silently stretched marker; reading the IHDR up front lets the loader warn (or skip) instead.
/// </summary>
public static class PngProbe
{
    public const int ExpectedWidth = 256;
    public const int ExpectedHeight = 256;
    /// <summary>Size of the nine upstream root icons; they are the default fallback pool and are never re-drawn.</summary>
    public const int UpstreamIconSize = 128;

    private static ReadOnlySpan<byte> Signature => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>True when the payload starts with the PNG signature and carries a readable IHDR block.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> bytes, out int width, out int height)
    {
        width = 0;
        height = 0;

        // 8-byte signature + 4-byte length + "IHDR" + 8-byte width/height
        if (bytes.Length < 24)
            return false;

        if (!bytes.Slice(0, 8).SequenceEqual(Signature))
            return false;

        if (bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R')
            return false;

        width = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(20, 4));
        return width > 0 && height > 0;
    }

    public static bool IsDefaultSize(int width, int height) => width == ExpectedWidth && height == ExpectedHeight;

    public static bool IsUpstreamSize(int width, int height) => width == UpstreamIconSize && height == UpstreamIconSize;

    public static bool IsSquare(int width, int height) => width > 0 && width == height;

    public static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

    /// <summary>Human-readable size diagnostic used by the loader warnings.</summary>
    public static string DescribeSize(int width, int height)
    {
        var notes = new List<string>();
        if (!IsSquare(width, height))
            notes.Add("not square");
        if (!IsPowerOfTwo(width) || !IsPowerOfTwo(height))
            notes.Add("not a power of two");
        notes.Add($"expected {ExpectedWidth}x{ExpectedHeight}");
        return $"{width}x{height} ({string.Join(", ", notes)})";
    }
}
