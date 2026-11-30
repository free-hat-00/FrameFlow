namespace FrameFlow.AWS;

/// <summary>
/// Builds shareable URLs for S3 objects. This is a pure string operation —
/// no CloudFront API call is made — so the service only needs
/// <see cref="AwsSettings"/> (the CloudFront client from
/// <see cref="AwsServiceFactory.CreateCloudFront"/> is available for future
/// operations such as invalidations, but URL building does not need it).
/// </summary>
public class CloudFrontService : ICloudFrontService
{
    private readonly AwsSettings _settings;

    public CloudFrontService(AwsSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
    }

    /// <inheritdoc/>
    public string GetShareableUrl(string s3Key)
    {
        if (string.IsNullOrWhiteSpace(s3Key))
            throw new ArgumentException("Provide the S3 object key to share.", nameof(s3Key));

        // Escape each path segment so keys with spaces or special
        // characters stay valid URLs, while '/' separators are preserved.
        var key = string.Join("/",
            s3Key.Trim().TrimStart('/').Split('/').Select(Uri.EscapeDataString));

        if (!string.IsNullOrWhiteSpace(_settings.CloudFrontDomain))
        {
            var domain = _settings.CloudFrontDomain.Trim().TrimEnd('/');
            return $"https://{domain}/{key}";
        }

        if (string.IsNullOrWhiteSpace(_settings.S3Bucket))
        {
            throw new AwsServiceException(
                "No S3 bucket is set. Add your bucket name in FrameFlow's AWS settings first.");
        }

        // Region comes from settings (default us-east-2, per contracts), so
        // with default settings this is exactly
        // https://{bucket}.s3.us-east-2.amazonaws.com/{key}.
        var region = _settings.Region.Trim();
        return $"https://{_settings.S3Bucket.Trim()}.s3.{region}.amazonaws.com/{key}";
    }
}
