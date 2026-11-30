using FrameFlow.Core.Models;

namespace FrameFlow.Core.Services;

/// <summary>
/// Detects an animation format from file content (magic bytes) with a
/// fallback to the file extension.
/// </summary>
public static class FormatDetection
{
    /// <summary>
    /// Detects the format by reading the file header: GIF magic, PNG
    /// signature plus an acTL chunk (APNG), or RIFF/WEBP. Falls back to
    /// <see cref="FromExtension"/> when the file cannot be read or the
    /// header is unrecognized. A static PNG (no acTL) is
    /// <see cref="AnimationFormat.Unknown"/> — it is not an animation.
    /// </summary>
    public static AnimationFormat Detect(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return AnimationFormat.Unknown;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[12];
            int read = stream.Read(header);

            if (read >= 3 && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F')
                return AnimationFormat.Gif;

            if (read >= 12
                && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
                && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
            {
                // PNG signature; APNG carries an acTL chunk before the first IDAT.
                return ContainsAcTl(stream) ? AnimationFormat.Apng : AnimationFormat.Unknown;
            }

            if (read >= 12
                && header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F'
                && header[8] == (byte)'W' && header[9] == (byte)'E' && header[10] == (byte)'B' && header[11] == (byte)'P')
                return AnimationFormat.WebP;
        }
        catch (IOException)
        {
            // Fall through to the extension.
        }
        catch (UnauthorizedAccessException)
        {
            // Fall through to the extension.
        }

        return FromExtension(Path.GetExtension(path));
    }

    public static AnimationFormat FromExtension(string ext)
    {
        if (string.IsNullOrWhiteSpace(ext))
            return AnimationFormat.Unknown;

        return ext.Trim().ToLowerInvariant() switch
        {
            ".gif" => AnimationFormat.Gif,
            ".png" or ".apng" => AnimationFormat.Apng,
            ".webp" => AnimationFormat.WebP,
            _ => AnimationFormat.Unknown,
        };
    }

    private static bool ContainsAcTl(FileStream stream)
    {
        // acTL appears in the header area, well before the first IDAT chunk.
        const int maxScan = 64 * 1024;
        var buffer = new byte[maxScan];
        int read = stream.Read(buffer, 0, maxScan);
        ReadOnlySpan<byte> needle = new byte[] { (byte)'a', (byte)'c', (byte)'T', (byte)'L' };
        return buffer.AsSpan(0, read).IndexOf(needle) >= 0;
    }
}
