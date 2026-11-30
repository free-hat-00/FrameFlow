using ImageMagick;
using FrameFlow.Core.Models;

namespace FrameFlow.Core.Services;

/// <summary>
/// Builds an animation from an ordered sequence of still images
/// (PNG/JPG/BMP), one frame per file, all with the same delay.
/// </summary>
public sealed class ImageSequenceImporter : IImageSequenceImporter
{
    private static readonly string[] SupportedExtensions = { ".png", ".jpg", ".jpeg", ".bmp" };

    public async Task<AnimatedDocument> ImportAsync(IEnumerable<string> files, int delayMs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (delayMs < 0)
            throw new ArgumentOutOfRangeException(nameof(delayMs), "Delay must not be negative.");

        var fileList = files.ToList();
        if (fileList.Count == 0)
            throw new ArgumentException("No files provided.", nameof(files));

        return await Task.Run(() => ImportInternal(fileList, delayMs, ct), ct).ConfigureAwait(false);
    }

    private static AnimatedDocument ImportInternal(List<string> files, int delayMs, CancellationToken ct)
    {
        var doc = new AnimatedDocument
        {
            Format = AnimationFormat.Gif,
            LoopCount = 0, // infinite
        };

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();

            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (!SupportedExtensions.Contains(ext))
                throw new NotSupportedException($"Unsupported image file: '{file}'. Expected PNG, JPG or BMP.");
            if (!File.Exists(file))
                throw new FileNotFoundException("Image file not found.", file);

            var image = new MagickImage(file);
            if (doc.Frames.Count == 0)
            {
                doc.Width = image.Width;
                doc.Height = image.Height;
            }
            else if (image.Width != doc.Width || image.Height != doc.Height)
            {
                // Animations need uniform frame sizes; scale to the first frame.
                image.Resize(new MagickGeometry(doc.Width, doc.Height) { IgnoreAspectRatio = true });
            }

            doc.AddFrame(new AnimatedFrame(image, delayMs));
        }

        return doc;
    }
}
