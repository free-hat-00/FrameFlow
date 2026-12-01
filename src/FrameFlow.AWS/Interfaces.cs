namespace FrameFlow.AWS;

/// <summary>
/// Bedrock image services (Stability AI models, us-east-2 only).
/// PNG in / PNG out. Model IDs come from <see cref="AwsSettings"/>.
/// </summary>
public interface IBedrockService
{
    /// <summary>Removes the background from a PNG image. Returns PNG bytes.</summary>
    Task<byte[]> RemoveBackgroundAsync(byte[] pngBytes, CancellationToken ct = default);

    /// <summary>
    /// Upscales a PNG image by <paramref name="scale"/> (2 or 4).
    /// Returns PNG bytes at exactly <paramref name="scale"/>x the input size.
    /// </summary>
    Task<byte[]> UpscaleAsync(byte[] pngBytes, int scale /* 2 or 4 */, CancellationToken ct = default);

    /// <summary>
    /// Repaints the white area of <paramref name="maskPngBytes"/> in
    /// <paramref name="pngBytes"/> (white = repaint, black = keep), guided by
    /// <paramref name="prompt"/> describing what to put there. An empty
    /// prompt is allowed (the model fills the area from context). Returns PNG
    /// bytes. NOTE: the project's IAM policy v4 does not currently allow the
    /// inpaint model, so calls may fail with AccessDenied until the policy
    /// grants bedrock:InvokeModel for it.
    /// </summary>
    Task<byte[]> InpaintAsync(byte[] pngBytes, byte[] maskPngBytes, string prompt, CancellationToken ct = default);
}

/// <summary>Rekognition label / object detection (us-east-2 only).</summary>
public interface IRekognitionService
{
    Task<IReadOnlyList<DetectedLabel>> DetectLabelsAsync(byte[] imageBytes, CancellationToken ct = default);
    Task<IReadOnlyList<DetectedObject>> DetectObjectsAsync(byte[] imageBytes, CancellationToken ct = default);
}

/// <summary>S3 object storage (us-east-2 only).</summary>
public interface IS3Service
{
    Task<IReadOnlyList<S3ObjectInfo>> ListAsync(string prefix, CancellationToken ct = default);

    /// <summary>
    /// Uploads <paramref name="data"/> to <paramref name="key"/> with the given
    /// content type. <paramref name="metadata"/> is stored as S3 user metadata
    /// (x-amz-meta-*); pass Rekognition tags there, e.g.
    /// <c>new Dictionary&lt;string, string&gt; { ["rekognition-tags"] = "cat,sofa" }</c>.
    /// </summary>
    Task UploadAsync(string key, Stream data, string contentType, IDictionary<string, string>? metadata, CancellationToken ct = default);

    /// <summary>
    /// Downloads <paramref name="key"/> into a self-contained, seekable
    /// <see cref="MemoryStream"/> (positioned at 0). The caller owns and
    /// disposes the returned stream.
    /// </summary>
    Task<Stream> DownloadAsync(string key, CancellationToken ct = default);
}

/// <summary>Builds shareable URLs for S3 objects, via CloudFront when configured.</summary>
public interface ICloudFrontService
{
    /// <summary>
    /// Returns <c>https://{CloudFrontDomain}/{key}</c> when a CloudFront domain
    /// is set, otherwise the S3 URL
    /// <c>https://{bucket}.s3.us-east-2.amazonaws.com/{key}</c>.
    /// </summary>
    string GetShareableUrl(string s3Key);
}

/// <summary>A label detected in an image, with a 0-100 confidence score.</summary>
public record DetectedLabel(string Name, float Confidence);

/// <summary>
/// An object detected in an image. <see cref="Left"/>, <see cref="Top"/>,
/// <see cref="Width"/> and <see cref="Height"/> are fractions of the image
/// dimensions (0-1), as returned by Rekognition bounding boxes.
/// </summary>
public record DetectedObject(string Name, float Confidence, float Left, float Top, float Width, float Height);

/// <summary>An object stored in S3.</summary>
public record S3ObjectInfo(string Key, long Size, DateTime LastModified);
