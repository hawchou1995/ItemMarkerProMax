using System.Buffers.Binary;
using System.IO.Compression;

namespace Hikaria.ItemMarker.Framework;

/// <summary>Result of <see cref="IconAlphaContentProbe.MeasureVisibleBounds"/>.</summary>
public enum IconAlphaContentStatus
{
    /// <summary>The alpha channel was decoded and at least one pixel reached the threshold.</summary>
    Measured,

    /// <summary>The image decoded, but every sampled pixel is below the threshold (a fully transparent icon).</summary>
    NoVisiblePixels,

    /// <summary>The PNG variant is not decoded here (bit depth, colour type or interlacing), so no claim is made.</summary>
    Unsupported,

    /// <summary>The payload is not a readable PNG (bad signature, bad chunk lengths, failing zlib stream, filters).</summary>
    Damaged
}

/// <summary>Bounding box of the visible (alpha >= threshold) content of one PNG canvas, in pixels.</summary>
/// <remarks>
/// The box is inclusive on both ends and always refers to the canvas the payload itself declares, so a caller can
/// compare it against the decoded texture without a second decode.
/// </remarks>
public readonly struct IconAlphaVisibleBounds
{
    public IconAlphaVisibleBounds(int canvasWidth, int canvasHeight, int minX, int minY, int maxX, int maxY)
    {
        CanvasWidth = canvasWidth;
        CanvasHeight = canvasHeight;
        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
    }

    public int CanvasWidth { get; }
    public int CanvasHeight { get; }
    public int MinX { get; }
    public int MinY { get; }
    public int MaxX { get; }
    public int MaxY { get; }

    /// <summary>Width of the visible content in pixels; <c>0</c> when the image has no visible pixel.</summary>
    public int Width => IsEmpty ? 0 : MaxX - MinX + 1;

    /// <summary>Height of the visible content in pixels; <c>0</c> when the image has no visible pixel.</summary>
    public int Height => IsEmpty ? 0 : MaxY - MinY + 1;

    /// <summary>True when the box holds no pixel, i.e. the image is fully transparent.</summary>
    public bool IsEmpty => MaxX < MinX || MaxY < MinY;
}

/// <summary>
/// Measures the visible (opaque) content of one PNG payload without decoding it into a texture.
/// </summary>
/// <remarks>
/// Why this exists: the loader normalises every custom icon by its canvas (<see cref="IconSpriteGeometry"/>), so two
/// icons with the same 256 px canvas but different transparent margins still render at different visible sizes. The
/// shipped Minecraft item icons are exactly that case - the tool/ammo/medical PNGs share one canvas and one
/// pixels-per-unit but their content boxes are 224x224, 224x208 and 224x176, which is what the user sees at ~2 m.
/// This probe reports that content box so the loader can give every icon the same visible size.
/// <para>
/// Scope: 8-bit non-interlaced PNGs with a real alpha channel (<c>colorType 6</c> RGBA and <c>colorType 4</c> grey +
/// alpha) are decoded row by row (the five PNG scanline filters) and only the alpha byte is inspected. A PNG without an
/// alpha channel (<c>colorType 0</c> / <c>2</c>) and without a <c>tRNS</c> colour-key chunk is fully opaque, which is
/// provably its visible content, so it is reported as the whole canvas. A <c>tRNS</c> chunk (a colour key for
/// <c>colorType 0</c> / <c>2</c>, palette transparency for <c>colorType 3</c>) is <em>not</em> decoded: such a payload is
/// reported as <see cref="IconAlphaContentStatus.Unsupported"/> instead of assuming the canvas is opaque, because
/// assuming it would overestimate the visible box. Palette images, 16-bit images and interlaced images are reported the
/// same way. The caller then keeps the canvas-only normalisation. Damaged payloads are reported, never thrown.
/// </para>
/// <para>
/// Cost: one pass over the compressed stream per PNG, i.e. once per sprite the loader creates (group load or live
/// group switch). Nothing is cached per frame, nothing is written, and the PNG bytes on disk are only read.
/// </para>
/// Deliberately free of UnityEngine types so the headless verification project can link and exercise it.
/// </remarks>
public static class IconAlphaContentProbe
{
    /// <summary>
    /// Alpha value from which a pixel counts as visible. The shipped icon set uses a binary alpha channel (0 or 255),
    /// so every threshold between 1 and 254 reports the same box for it; 128 is the usual half-transparent cut and
    /// keeps a soft antialiased fringe from inflating the box.
    /// </summary>
    public const byte DefaultAlphaThreshold = 128;

    /// <summary>
    /// Largest canvas (in pixels) that is scanned. A bigger image is reported as unsupported instead of allocating a
    /// row buffer plus the inflated payload for it; no shipped icon comes close (they are 128x128 or 256x256).
    /// </summary>
    public const int MaximumScannedPixels = 4096 * 4096;

    private static ReadOnlySpan<byte> PngSignature => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>Measures the visible content box with <see cref="DefaultAlphaThreshold"/>.</summary>
    public static IconAlphaContentStatus MeasureVisibleBounds(byte[] png, out IconAlphaVisibleBounds bounds)
        => MeasureVisibleBounds(png, DefaultAlphaThreshold, out bounds);

    /// <summary>
    /// Measures the visible content box of <paramref name="png"/> using <paramref name="alphaThreshold"/>; never throws
    /// and never allocates a texture.
    /// </summary>
    public static IconAlphaContentStatus MeasureVisibleBounds(byte[] png, byte alphaThreshold, out IconAlphaVisibleBounds bounds)
    {
        bounds = default;
        if (png == null || png.Length < 8 + 25)
            return IconAlphaContentStatus.Damaged;

        if (!png.AsSpan(0, 8).SequenceEqual(PngSignature))
            return IconAlphaContentStatus.Damaged;

        int width = 0;
        int height = 0;
        int bitDepth = 0;
        int colorType = -1;
        bool headerSeen = false;
        bool transparencyChunkSeen = false;
        using var compressed = new MemoryStream();

        int offset = 8;
        while (offset + 8 <= png.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset, 4));
            if (length < 0 || offset + 12 + length > png.Length)
                return IconAlphaContentStatus.Damaged;

            int dataStart = offset + 8;
            if (!headerSeen)
            {
                if (length != 13 || !IsChunkType(png, offset + 4, 'I', 'H', 'D', 'R'))
                    return IconAlphaContentStatus.Damaged;

                width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataStart, 4));
                height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataStart + 4, 4));
                bitDepth = png[dataStart + 8];
                colorType = png[dataStart + 9];
                int compressionMethod = png[dataStart + 10];
                int filterMethod = png[dataStart + 11];
                int interlaceMethod = png[dataStart + 12];
                if (compressionMethod != 0 || filterMethod != 0 || interlaceMethod != 0)
                    return IconAlphaContentStatus.Unsupported;

                headerSeen = true;
            }
            else if (IsChunkType(png, offset + 4, 'I', 'D', 'A', 'T'))
            {
                compressed.Write(png, dataStart, length);
            }
            else if (IsChunkType(png, offset + 4, 't', 'R', 'N', 'S'))
            {
                // A colour key / palette transparency. It is not decoded here, so the payload is reported as unsupported
                // instead of being treated as opaque.
                transparencyChunkSeen = true;
            }
            else if (IsChunkType(png, offset + 4, 'I', 'E', 'N', 'D'))
            {
                break;
            }

            offset += 12 + length;
        }

        if (!headerSeen || width <= 0 || height <= 0)
            return IconAlphaContentStatus.Damaged;

        if ((long)width * height > MaximumScannedPixels)
            return IconAlphaContentStatus.Unsupported;

        if (bitDepth != 8)
            return IconAlphaContentStatus.Unsupported;

        int alphaOffset;
        int bytesPerPixel;
        switch (colorType)
        {
            case 6: // truecolour with alpha
                bytesPerPixel = 4;
                alphaOffset = 3;
                break;
            case 4: // greyscale with alpha
                bytesPerPixel = 2;
                alphaOffset = 1;
                break;
            case 0: // greyscale, no alpha channel
            case 2: // truecolour, no alpha channel
                // Without a tRNS colour key every pixel of these colour types is opaque, so the whole canvas is visible.
                // With one, transparency comes from a colour key that is not decoded here: report unsupported rather than
                // assume the canvas is opaque, which would overestimate the visible box.
                if (transparencyChunkSeen)
                    return IconAlphaContentStatus.Unsupported;

                bounds = new IconAlphaVisibleBounds(width, height, 0, 0, width - 1, height - 1);
                return IconAlphaContentStatus.Measured;
            default:
                // Palette transparency lives in an optional tRNS chunk that is intentionally not decoded here.
                return IconAlphaContentStatus.Unsupported;
        }

        if (compressed.Length == 0)
            return IconAlphaContentStatus.Damaged;

        long stride = (long)width * bytesPerPixel;
        long rawLength = (long)height * (1 + stride);
        byte[] raw = new byte[rawLength];
        try
        {
            compressed.Position = 0;
            using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
            int filled = 0;
            while (filled < raw.Length)
            {
                int read = inflater.Read(raw, filled, raw.Length - filled);
                if (read <= 0)
                    return IconAlphaContentStatus.Damaged;

                filled += read;
            }
        }
        catch (Exception)
        {
            // A truncated or corrupted deflate stream is a damaged icon, not a crash: the loader keeps the canvas
            // normalisation for it.
            return IconAlphaContentStatus.Damaged;
        }

        var previous = new byte[stride];
        var current = new byte[stride];
        int minX = int.MaxValue;
        int minY = int.MaxValue;
        int maxX = -1;
        int maxY = -1;

        int rowStart = 0;
        for (int y = 0; y < height; y++)
        {
            int filter = raw[rowStart];
            int source = rowStart + 1;
            if (!Unfilter((byte)filter, raw, source, current, previous, bytesPerPixel))
                return IconAlphaContentStatus.Damaged;

            for (int x = 0; x < width; x++)
            {
                if (current[x * bytesPerPixel + alphaOffset] < alphaThreshold)
                    continue;

                if (x < minX)
                    minX = x;
                if (x > maxX)
                    maxX = x;
                if (y < minY)
                    minY = y;
                maxY = y;
            }

            // The row that was just decoded becomes the "up" row of the next scanline.
            var swap = previous;
            previous = current;
            current = swap;
            rowStart += 1 + (int)stride;
        }

        if (maxX < 0)
        {
            // A fully transparent icon: the canvas is known, the box is empty. The caller keeps the canvas normalisation.
            bounds = new IconAlphaVisibleBounds(width, height, 0, 0, -1, -1);
            return IconAlphaContentStatus.NoVisiblePixels;
        }

        bounds = new IconAlphaVisibleBounds(width, height, minX, minY, maxX, maxY);
        return IconAlphaContentStatus.Measured;
    }

    private static bool Unfilter(byte filter, byte[] raw, int source, byte[] current, byte[] previous, int bytesPerPixel)
    {
        int stride = current.Length;
        switch (filter)
        {
            case 0: // None
                Array.Copy(raw, source, current, 0, stride);
                return true;
            case 1: // Sub
                for (int i = 0; i < stride; i++)
                    current[i] = (byte)(raw[source + i] + (i >= bytesPerPixel ? current[i - bytesPerPixel] : 0));
                return true;
            case 2: // Up
                for (int i = 0; i < stride; i++)
                    current[i] = (byte)(raw[source + i] + previous[i]);
                return true;
            case 3: // Average
                for (int i = 0; i < stride; i++)
                {
                    int left = i >= bytesPerPixel ? current[i - bytesPerPixel] : 0;
                    current[i] = (byte)(raw[source + i] + ((left + previous[i]) >> 1));
                }

                return true;
            case 4: // Paeth
                for (int i = 0; i < stride; i++)
                {
                    int left = i >= bytesPerPixel ? current[i - bytesPerPixel] : 0;
                    int upLeft = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
                    current[i] = (byte)(raw[source + i] + Paeth(left, previous[i], upLeft));
                }

                return true;
            default:
                return false;
        }
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        int estimate = left + up - upLeft;
        int distanceLeft = Math.Abs(estimate - left);
        int distanceUp = Math.Abs(estimate - up);
        int distanceUpLeft = Math.Abs(estimate - upLeft);
        if (distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft)
            return left;
        return distanceUp <= distanceUpLeft ? up : upLeft;
    }

    private static bool IsChunkType(byte[] png, int index, char a, char b, char c, char d)
        => png[index] == (byte)a && png[index + 1] == (byte)b && png[index + 2] == (byte)c && png[index + 3] == (byte)d;
}
